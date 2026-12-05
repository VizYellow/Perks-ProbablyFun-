using System;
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
    ///     这正是「第一个（公司增强的）物品失败，之后全部失败」的形状。
    ///
    /// 所以这里在**所有物品创建的唯一收口** `Directory&lt;GameItem&gt;.Create(string)` 上挂一个
    /// Finalizer：只记录日志 + 吞掉异常，并回一个原版的空壳物品（`ItemDirectory.CreateEmptyItem`，
    /// 与 `DirectoryMaster.Item` 找不到 identifier 时的兜底完全一致），让调用方继续往下走。
    ///
    /// ⚠ 「待玩家日志确认」（owner 2026-11-24 允许的兜底口径）：我们目前**没有**证据证明
    ///   是哪一个 hook 抛的，所以这里不猜嫌疑人，只保证「一个 hook 抛错不会带崩整条物品加载链」。
    ///   玩家下一次反馈时，日志里会出现
    ///     `物品加载兜底：创建 xxx 时抛异常…` + 完整堆栈，就能直接定位到具体那一条。
    ///   注意：如果崩点不在「创建物品」而在 UI 遍历，这条兜底覆盖不到 —— 那种情况日志里不会有
    ///   这一行，需要另外的 `Could not find GameItem identifier` / `TypeInitializationException` 行。
    ///
    /// ⚠ 2026-11-25 巡查组整改（两条，均已改）：
    ///   ① **日志要打全**：原先只打 `GetType().Name + Message + StackTrace`，遇到
    ///      `TypeInitializationException` 只能看到「The type initializer for 'X' threw an exception.」
    ///      这层外壳 —— 真正的内层异常（`InnerException`）全丢了，等于白挂（这条兜底存在的唯一
    ///      意义就是定位嫌疑人）。现在改成 `Debug.LogError` + `__exception.ToString()`：
    ///      `ToString()` 带内层异常链 + 完整堆栈。
    ///   ② **挂载改成懒挂**：原先用 `[HarmonyPatch]` 属性块，会被 ModLoader 在 `Init` 之前统一
    ///      `PatchAll` 扫到 —— 只要这个目标在当前游戏版本里签名变了/不存在，`PatchAll` 就抛异常，
    ///      **整个 mod 被判 running=False**（项目里已有的教训，见 JacksonNegociatedValuePatch
    ///      与 BetterBroker 的注）。现在和自家别的补丁统一口径：`Install()` 里手动 `Harmony.Patch`，
    ///      失败只警告这一条，其它钩子照常工作。由 `Plugin.OnEnable` 调用。
    /// </summary>
    internal static class ItemLoadGuard
    {
        private static bool _installed;
        private static bool _attempted;

        /// <summary>
        /// #22 诊断用（2026-11-27）：这一局到底有哪些 identifier 走了兜底、其中哪些是**容器**
        /// （玩家报「CAPACITY EXPANSION 对 XUXU 三容器失效、停用本 mod 即恢复」，最大嫌疑就是容器创建
        /// 抛异常被我们吞掉、回了空壳 ⇒ 容量初始化整段丢失）。这里只**记录不改变行为**，
        /// 等玩家日志里出现 `物品加载兜底[容器]` 就能定死是哪三个容器。
        /// </summary>
        private static readonly System.Collections.Generic.List<string> _shells = new System.Collections.Generic.List<string>();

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
                var harmony = new Harmony(Plugin.ModId + ".itemloadguard");
                harmony.Patch(target, finalizer: new HarmonyMethod(
                    typeof(ItemLoadGuard).GetMethod(nameof(Finalizer),
                        BindingFlags.Static | BindingFlags.NonPublic)));
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 物品加载兜底：已挂（Directory<GameItem>.Create(string)）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 物品加载兜底：挂载失败（不影响其它功能）" + e);
            }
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
                // 模组容器的命名习惯（只用来判断「别回空壳」）：
                //   有意的取舍 —— **漏判的代价是僵尸容器（严重）**，误判的代价只是让异常上抛、丢这一件的 #11 兜底，
                //   所以宁可多判。
                if (id.StartsWith("be_", StringComparison.Ordinal)) return true;
                for (int i = 0; i < ContainerIdSuffixes.Length; i++)
                {
                    if (id.EndsWith(ContainerIdSuffixes[i], StringComparison.Ordinal)) return true;
                }

                if (ex == null) return false;

                // ⚠ 2026-11-27 审计指出的缺口：以前只有 `StackTrace` 为空才退回 `ToString()`。
                //   但 `TypeInitializationException` 的 StackTrace **非空**（只有"类型初始化"那一层帧），
                //   真正的容器帧藏在 `InnerException` 链里 → 会漏判 → 容器又回空壳 → 僵尸容器复现。
                //   所以这里**始终**把 `ex.ToString()`（含 InnerException 链 + 完整堆栈）纳入检查，
                //   两份文本都搜一遍。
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

        // Harmony 2 的 Finalizer：返回 null = 吞掉异常；返回原异常 = 继续上抛。
        private static Exception Finalizer(Exception __exception, string identifier, ref GameItem __result)
        {
            if (__exception == null) return null;
            try
            {
                // ⚠ 必须 `ToString()`（带 InnerException 链 + 完整堆栈），不能只打 Message：
                //   `TypeInitializationException` 的 Message 只有「The type initializer for 'X' threw
                //   an exception.」这一句外壳，真正抛在哪、谁抛的全在内层异常里。
                Debug.LogError(Plugin.LogTag + " 物品加载兜底：创建 " + (identifier ?? "(null)")
                               + " 时抛异常，已吞掉并回空壳物品（调用方继续往下走）\n" + __exception.ToString());
            }
            catch { }

            // ⚠ 2026-11-27（#22 大容量容器 × XUXU 三容器失效）——**容器类绝不能回空壳**。
            //   根因（审计已反编译 CapacityExpansionOfficial + BrewingExpansion 核实）：
            //     XUXU 的三个容器工厂（`be_multi_storage` / `be_xuxu_mini_storage` / `be_compact_smuggler_bay`，
            //     BrewingExpansion Definition.cs:55-107）会一次性建 grid + SetShape + 内格 + contentWindow + CONTAINER_TAG；
            //     我们回的空壳（ItemDirectory.CreateEmptyItem）有 id 但**没有 grid/窗口/标签** ⇒
            //     CAPACITY EXPANSION 的 `SetShape` Prefix（ResizePatch → Capacity.ClampAndCheck 查 grids 表）与
            //     `IdentifiedItemPatch`（→ Capacity.Ensure 查 plans 表）都**查不到** → 静默跳过、无法补救。
            //   而「停用本 mod 即恢复」说明：没有我们这层 Finalizer 时，异常会自然上抛，游戏存档加载有
            //   per-item 容错（跳过/重试）；我们的空壳反而让调用方以为「创建成功」→ 不再重试 → 僵尸容器。
            //   所以：容器类**原样上抛**（`return __exception`），非容器仍回空壳（保住 #11 的兜底）。
            if (LooksLikeContainerFailure(__exception, identifier))
            {
                Debug.LogError(Plugin.LogTag + " 物品加载兜底[容器]：创建 " + (identifier ?? "(null)")
                               + " 抛异常，**交还原版/游戏容错**（不回空壳，避免僵尸容器）\n"
                               + __exception.ToString());
                return __exception;
            }

            // 回原版同款空壳物品，保证调用方拿到的不是 null（= 不会在下一行 NRE 再炸一次）。
            try
            {
                if (__result == null) __result = ItemDirectory.CreateEmptyItem(identifier);
            }
            catch { }

            // ---- #22 诊断（只记录，不改行为）：这件是不是容器？容量相关字段能不能读出来？ ----
            try
            {
                string id = identifier ?? "(null)";
                bool container = false;
                string tagInfo = "";
                try
                {
                    if (__result != null)
                    {
                        container = __result.IsTag("CONTAINER_TAG") || __result.IsTag("STORAGE_TAG");
                        tagInfo = " type=" + __result.GetType().Name + " ident=" + __result.identifier
                                  + " CONTAINER_TAG=" + __result.IsTag("CONTAINER_TAG")
                                  + " STORAGE_TAG=" + __result.IsTag("STORAGE_TAG");
                    }
                }
                catch { }
                if (container)
                {
                    // 容器类单独一个标记前缀，方便玩家日志里直接 grep
                    Debug.LogError(Plugin.LogTag + " 物品加载兜底[容器]：" + id
                                   + " 走兜底回了空壳 —— 若它是 XUXU/其它模组的容器，容量初始化会整段丢失"
                                   + tagInfo);
                }
                if (!_shells.Contains(id)) _shells.Add(id);
                Debug.LogError(Plugin.LogTag + " 物品加载兜底[汇总]：本局已回 " + _shells.Count
                               + " 个空壳物品：" + string.Join("、", _shells.ToArray()));
            }
            catch { }
            return null;
        }
    }
}
