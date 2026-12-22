using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 物品加载兜底（玩家 大鸟JOHN，2026-11-24）：
    ///   「显示公司增强的物品无法加载出来，后面所有物品都无法加载」。
    ///
    /// 分析（反编译核实）：
    ///   · `DirectoryMaster.Item(id)` → `DirectoryMaster.Create<GameItem>(id)` →
    ///     `Directory&lt;GameItem&gt;.Create(string)` → 具体目录的工厂 lambda。
    ///   · `Directory.Create` **完全不 catch**（Directory.cs:24-38）：工厂里任何一个异常
    ///     （包括物品类的 `TypeInitializationException`、别的 mod 在工厂上的 Prefix/Postfix 抛错）
    ///     都会原样抛给调用方。
    ///   · 而「从存档载入 / 物品总览 / 商店补货」这类批量创建循环都写在**同一个**方法里，
    ///     一件物品抛异常 → 循环中断 → 后面的物品一件都创建不出来。
    ///
    /// 所以在**所有物品创建的唯一收口** `Directory&lt;GameItem&gt;.Create(string)` 上挂一个
    /// Finalizer：只记录日志 + 吞掉异常，并回一个原版的空壳物品（`ItemDirectory.CreateEmptyItem`，
    /// 与 `DirectoryMaster.Item` 找不到 identifier 时的兜底完全一致），让调用方继续往下走。
    ///
    /// ⚠ 2026-12-22 owner（玩家反馈「日志两三分钟十几个 G，重复开头是 dsp 物品加载兜底，不断创建+堆栈」）：
    ///   旧的 Finalizer 每次异常都 `Debug.LogError(__exception.ToString())`（带内层链与完整堆栈），
    ///   容器分支还会再打一次；只要某个（第三方）物品工厂持续抛错、而调用方又在循环里反复调 Create，
    ///   日志就会无上限增长（每次几 KB × 每秒几十次）。
    ///   加固（不改兜底语义：非容器仍回空壳、容器仍原样上抛）：
    ///     ① **日志去重**：同一 identifier 只完整打一次（带堆栈）；之后的失败只计数，不再整段打。
    ///     ② **全局限流**：整局最多打 `MaxFullLogsSession` 份完整堆栈；另每 `SummaryInterval` 秒最多
    ///        一条汇总 WARN（失败次数 + 被静默次数 + 正在熔断的 id）。
    ///     ③ **熔断（非容器）**：同一 id 短时间内连续失败达到 `BreakerThreshold` 次后，Prefix 直接回空壳、
    ///        不再调工厂（避免另一个 mod 的工厂在每次失败时还做昂贵/副作用操作）；冷却 2→5→10→20→40→60 秒
    ///        后放行一次探测，成功就复位；**不会永久拉黑，也不丢物品**（成功的那次照常返回真物品）。
    ///
    /// ⚠ 2026-11-25 巡查组整改（两条，均已改）：
    ///   ① **日志要打全**：`Debug.LogError` + `__exception.ToString()`（内层异常链 + 完整堆栈）——只对每个 id 的第一次。
    ///   ② **挂载改成懒挂**：由 `Plugin.OnEnable` 调 `Install()`，失败只警告这一条，不影响 PatchAll。
    /// </summary>
    internal static class ItemLoadGuard
    {
        private static bool _installed;
        private static bool _attempted;

        /// <summary>
        /// #22 诊断用（2026-11-27）：这一局到底有哪些 identifier 走了兜底、其中哪些是**容器**。
        /// 只记录不改变行为。上限保护：最多记 32 个名字（日志汇总只列前几个，避免长字符串）。
        /// </summary>
        private static readonly List<string> _shells = new List<string>();

        // ---------------------------------------------------------------- 2026-12-22 限流/熔断状态

        private sealed class FailState
        {
            public int Count;               // 本局失败总次数
            public int Consecutive;         // 连续失败（成功即清零）
            public bool LoggedFull;         // 是否已经完整打过一次堆栈
            public float LastLogAt;         // 上次为这个 id 打详细日志的时间
            public int BreakerLevel;        // 0=未熔断；>=1 表示已开闸的档位
            public float BreakerUntil;      // 熔断截止（realtimeSinceStartup）；到点后放行一次探测
            public int Skipped;             // Prefix 短路次数（未真正调用工厂）
            public bool Container;          // 最近一次失败是容器类（这类原样上抛，不熔断）
        }

        private const int MaxTrackedIds = 128;       // 超过后新 id 归入 _overflow（只计数，不再全量记录）
        private const int MaxFullLogsSession = 32;   // 整局最多完整堆栈份数
        private const int BreakerThreshold = 3;      // 连续失败几次后熔断
        private const int ShellListMax = 16;         // 汇总里最多列几个 id
        private const float SummaryInterval = 60f;   // 汇总 WARN 最短间隔（秒）

        private static readonly float[] BreakerCooldown = { 2f, 5f, 10f, 20f, 40f, 60f };

        private static readonly Dictionary<string, FailState> _states = new Dictionary<string, FailState>();
        private static FailState _overflow;
        private static int _totalFailures;
        private static int _silentSinceSummary;
        private static int _fullLogs;
        private static float _lastSummaryAt = -999f;

        /// <summary>供 Plugin.OnEnable 调用：懒挂（幂等；目标找不到/挂不上只警告这一条）。</summary>
        internal static void Install()
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var target = AccessTools.Method(typeof(global::Directory<GameItem>), "Create",
                    new[] { typeof(string) });
                if (target == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 物品加载兜底：找不到 Directory<GameItem>.Create(string)，跳过");
                    return;
                }
                var harmony = new Harmony(Plugin.HarmonyId);
                harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(ItemLoadGuard).GetMethod(nameof(Prefix),
                        BindingFlags.Static | BindingFlags.NonPublic)),
                    finalizer: new HarmonyMethod(typeof(ItemLoadGuard).GetMethod(nameof(Finalizer),
                        BindingFlags.Static | BindingFlags.NonPublic)));
                _installed = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 物品加载兜底：挂载失败（不影响其它功能）" + e);
            }
        }

        private static FailState FindState(string identifier, bool create)
        {
            try
            {
                string id = identifier ?? "(null)";
                FailState st;
                if (_states.TryGetValue(id, out st)) return st;
                if (!create) return null;
                if (_states.Count >= MaxTrackedIds)
                {
                    if (_overflow == null) _overflow = new FailState();
                    return _overflow;
                }
                st = new FailState();
                _states[id] = st;
                return st;
            }
            catch { return null; }
        }

        /// <summary>
        /// 熔断前缀：某 id 的工厂已经连续失败多次且冷却未到时，直接回空壳（不调工厂、不抛异常）。
        /// 冷却到点后放行一次探测（原方法照常跑）；成功在 Finalizer 里复位，失败在 Finalizer 里升档。
        /// ⚠ 只对**非容器**失败开闸：容器类要原样上抛交给原版容错（见 Finalizer 的说明）。
        /// </summary>
        private static bool Prefix(string identifier, ref GameItem __result)
        {
            try
            {
                var st = FindState(identifier, false);
                if (st == null || st.BreakerUntil <= 0f || st.Container) return true;
                float now = Time.realtimeSinceStartup;
                if (now >= st.BreakerUntil) return true;      // 冷却结束 → 放行一次探测
                __result = ItemDirectory.CreateEmptyItem(identifier);
                st.Skipped++;
                return false;
            }
            catch { return true; }
        }

        /// <summary>
        /// 这个失败是不是「容器初始化」这一类（#22）。判据两条，任一命中即算：
        ///   ① 异常堆栈里出现容器初始化链的帧（`ContainerHelper` / `InitContainerItem` / `InitBackpackItem` /
        ///      `InitSmugglerBay` / `SetShape`）—— 覆盖「工厂里必然是这条路」的情况；
        ///   ② identifier 是已知/明显是容器的（XUXU 三件 `be_*`，或带 `be_` 前缀、`_container` 后缀）。
        /// 只用于**决定要不要把异常上抛**，不改其它逻辑。
        /// </summary>
        private static readonly string[] ContainerStackMarkers =
        {
            "ContainerHelper", "InitContainerItem", "InitBackpackItem", "InitSmugglerBay", "SetShape",
        };

        /// <summary>容器类的 id 后缀（含审计建议放宽的 `_box`/`_bay`/`_storage`/`_smuggler`/`_crate`）。</summary>
        private static readonly string[] ContainerIdSuffixes =
        {
            "_container", "_box", "_bay", "_storage", "_smuggler", "_crate",
        };

        private static readonly string[] ContainerIds =
        {
            // XUXU 烟酒拓展（BrewingExpansion）三件：迷你储存区 / 多功能收纳仓 / 防潮盒
            "be_multi_storage", "be_xuxu_mini_storage", "be_compact_smuggler_bay",
        };

        private static bool LooksLikeContainerFailure(Exception ex, string identifier)
        {
            try
            {
                string id = identifier ?? "";
                for (int i = 0; i < ContainerIds.Length; i++)
                {
                    if (string.Equals(id, ContainerIds[i], StringComparison.Ordinal)) return true;
                }
                if (id.StartsWith("be_", StringComparison.Ordinal)) return true;
                for (int i = 0; i < ContainerIdSuffixes.Length; i++)
                {
                    if (id.EndsWith(ContainerIdSuffixes[i], StringComparison.Ordinal)) return true;
                }

                if (ex == null) return false;

                // ⚠ 2026-11-27 审计指出的缺口：`TypeInitializationException` 的 StackTrace 非空
                //   （只有"类型初始化"那一层帧），真正容器帧藏在 InnerException 链里 → 始终检查 ex.ToString()。
                string stack = "";
                try { stack = ex.StackTrace ?? ""; } catch { }
                string full = "";
                try { full = ex.ToString() ?? ""; } catch { }
                for (int i = 0; i < ContainerStackMarkers.Length; i++)
                {
                    string m = ContainerStackMarkers[i];
                    if (stack.IndexOf(m, StringComparison.Ordinal) >= 0) return true;
                    if (full.IndexOf(m, StringComparison.Ordinal) >= 0) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>用一条限流的 WARN 汇总「被静默的失败」，最多每 60 秒一条。</summary>
        private static void MaybeLogSummary(float now)
        {
            try
            {
                if (now - _lastSummaryAt < SummaryInterval) return;
                if (_silentSinceSummary <= 0 && _totalFailures <= _fullLogs) return;
                _lastSummaryAt = now;
                int breaker = 0;
                string active = "";
                foreach (var kv in _states)
                {
                    if (kv.Value == null || kv.Value.BreakerUntil <= now) continue;
                    breaker++;
                    if (active.Length < 160)
                        active += (active.Length > 0 ? "、" : "") + kv.Key + "×" + kv.Value.Count;
                }
                Debug.LogWarning(Plugin.LogTag + " 物品加载兜底[限流]：本局累计失败 " + _totalFailures
                                 + " 次（完整堆栈只打了 " + _fullLogs + " 份）；最近静默 " + _silentSinceSummary
                                 + " 次。重复的失败不再逐条打印，也不影响兜底结果"
                                 + (breaker > 0 ? "；正在熔断 " + breaker + " 个 id：" + active : "")
                                 + "。若还刷屏请把第一段的完整堆栈发给作者");
                _silentSinceSummary = 0;
            }
            catch { }
        }

        private static string ShellList()
        {
            try
            {
                if (_shells.Count == 0) return "";
                int n = Math.Min(_shells.Count, ShellListMax);
                string s = string.Join("、", _shells.GetRange(0, n).ToArray());
                if (_shells.Count > n) s += "…等 " + _shells.Count + " 个";
                return s;
            }
            catch { return ""; }
        }

        // Harmony 2 的 Finalizer：返回 null = 吞掉异常；返回原异常 = 继续上抛。
        private static Exception Finalizer(Exception __exception, string identifier, ref GameItem __result, bool __runOriginal)
        {
            // Prefix 短路（熔断跳过原方法）时 __result 已是空壳，这里什么都不做。
            if (!__runOriginal) return null;

            var st = FindState(identifier, __exception != null);
            float now = Time.realtimeSinceStartup;

            if (__exception == null)
            {
                // 成功：复位熔断（下次再失败会重新计数）。
                if (st != null)
                {
                    st.Consecutive = 0;
                    st.BreakerLevel = 0;
                    st.BreakerUntil = 0f;
                }
                return null;
            }

            _totalFailures++;
            bool container = LooksLikeContainerFailure(__exception, identifier);
            if (st != null)
            {
                st.Count++;
                st.Consecutive++;
                st.Container = container;

                bool firstForId = !st.LoggedFull && _fullLogs < MaxFullLogsSession && _states.Count <= MaxTrackedIds;
                if (firstForId || (st == _overflow && !_overflow.LoggedFull && _fullLogs < MaxFullLogsSession))
                {
                    // 每个 identifier 只完整打一次堆栈（带 InnerException 链）。
                    st.LoggedFull = true;
                    st.LastLogAt = now;
                    _fullLogs++;
                    try
                    {
                        Debug.LogError(Plugin.LogTag + " 物品加载兜底：创建 " + (identifier ?? "(null)")
                                       + " 时抛异常，已吞掉并回空壳物品（调用方继续往下走）\n" + __exception.ToString());
                    }
                    catch { }
                }
                else
                {
                    _silentSinceSummary++;
                }
            }
            else
            {
                _silentSinceSummary++;
            }

            // ⚠ 2026-11-27（#22 大容量容器 × XUXU 三容器失效）——**容器类绝不能回空壳**：
            //   容器工厂失败时原样上抛（交还原版/游戏的 per-item 容错），非容器仍回空壳。
            //   容器类不开熔断（Prefix 见 st.Container；且这类失败通常只发生在加载/创建时一次）。
            if (container)
            {
                try
                {
                    // 容器类只多打一行「已交还原版」的标记，同样每个 id 只打一次（堆栈在上面已打过一份）。
                    if (st != null && st.Count == 1)
                        Debug.LogError(Plugin.LogTag + " 物品加载兜底[容器]：创建 " + (identifier ?? "(null)")
                                       + " 抛异常，**交还原版/游戏容错**（不回空壳，避免僵尸容器）");
                }
                catch { }
                MaybeLogSummary(now);
                return __exception;
            }

            // 回原版同款空壳物品，保证调用方拿到的不是 null（= 不会在下一行 NRE 再炸一次）。
            try
            {
                if (__result == null) __result = ItemDirectory.CreateEmptyItem(identifier);
            }
            catch { }

            // 非容器 → 连续失败达阈值就熔断一段时间（指数退避；到期自动放行一次探测，成功即复位）。
            try
            {
                if (st != null && st.Consecutive >= BreakerThreshold)
                {
                    int lvl = st.BreakerLevel;
                    if (lvl < 0) lvl = 0;
                    if (lvl >= BreakerCooldown.Length) lvl = BreakerCooldown.Length - 1;
                    st.BreakerLevel = lvl + 1;
                    float cd = BreakerCooldown[lvl];
                    st.BreakerUntil = now + cd;
                    DiagSwitch.Log(Plugin.LogTag + " 物品加载兜底：创建 " + identifier + " 连续失败 " + st.Consecutive
                                   + " 次 → 熔断 " + cd.ToString("F0") + " 秒（期间直接回空壳，不调工厂）");
                }
            }
            catch { }

            // 只记录（不改变行为）：这一局哪些 id 走了空壳兜底。
            try
            {
                if (_shells.Count < ShellListMax * 4)
                {
                    string id = identifier ?? "(null)";
                    if (!_shells.Contains(id)) _shells.Add(id);
                }
            }
            catch { }

            MaybeLogSummary(now);
            return null;
        }
    }
}
