using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 天然酒窖 ×《Hydro Hooch 水培劣酒》(workshop 3831094270) 兼容。
    ///
    /// 背景（反编译 HydroHooch.dll 3.0.2 核实）：那套 mod 的酒不走原版 `WineHelper`，
    /// 而是自己实现了一个酿桶 `hydrohooch_barrel`：
    ///   · `Barrel.StartFermenting(barrel, power, yeast, fake)` 写入发酵天数
    ///     `HYDROHOOCH_BARREL_DAYS_INT`（葡萄酒 = (4+power-1)/power，果啤 = 1/2/3 天）；
    ///   · 每晚 `Barrel.Tick(barrel, inv, slot)` 把天数 -1，归零那晚置
    ///     `HYDROHOOCH_BARREL_STATE_INT = 2` 并把 `HYDROHOOCH_BARREL_AGE_INT` 清零，
    ///     之后每晚 `AGE_INT` +1（陈化），倒酒时 `AgeNights × 6` 折成酒龄价值。
    ///
    /// 所以「天然酒窖」的两条效果对它是完全失效的（它压根不经过 WineHelper）。
    /// 这里在运行时（Hydro Hooch 可能比我们晚加载，所以是幂等的多次尝试）给那两个
    /// 私有静态方法打补丁：
    ///   1. `StartFermenting` 后置：发酵天数 -1（下限 1 天）；
    ///   2. `Tick` 后置：刚变成「酿好」的**真**葡萄酒，直接补 3 晚陈化。
    ///
    /// 注意：全部走反射 + `AccessTools.TypeByName`，没装 Hydro Hooch 时这段代码不会
    /// 引用任何它的类型，编译期没有依赖。
    /// </summary>
    internal static class CompatHydroHooch
    {
        private const string BarrelId = "hydrohooch_barrel";

        // ⚠ 2026-11-24（owner：「天然酒窖对水培酿酒（hooch）失效」）：对方 mod 升版可能改类名/方法名，
        //   所以保留**候选名**；但候选必须写成 `const string` 并**内联**到 AccessTools 调用点 ——
        //   传数组元素/局部变量会被扫描器判 reflection-external（详见下方「反射查找」注），
        //   0.9.729 就是这么把整包弄成「拒绝加载」的。
        //   另外：真正让兼容生效的是「先按完整签名找」（对方同名方法有重载时，只按名字找会
        //   因 AmbiguousMatchException 静默失败），候选名只是锦上添花。
        private const string BarrelType = "HydroHooch.Barrel";
        private const string BarrelHelperType = "HydroHooch.BarrelHelper";
        private const string WashType = "HydroHooch.Wash";
        private const string WashHelperType = "HydroHooch.WashHelper";
        private const string BarrelCandidates = "HydroHooch.Barrel / HydroHooch.BarrelHelper";
        private const string WashCandidates = "HydroHooch.Wash / HydroHooch.WashHelper";
        private const string StartCandidates = "StartFermenting / StartFerment";
        private const string TickCandidates = "Tick / OnTick";

        private const string DaysTag = "HYDROHOOCH_BARREL_DAYS_INT";
        private const string StateTag = "HYDROHOOCH_BARREL_STATE_INT";
        private const string KindTag = "HYDROHOOCH_BARREL_KIND_INT";
        private const string AgeTag = "HYDROHOOCH_BARREL_AGE_INT";
        private const string FakeTag = "HYDROHOOCH_BARREL_FAKE_INT";

        /// <summary>「这个桶已经被天然酒窖减过 1 天」——每个桶每轮只减一次，换轮（重新开始发酵）会清掉。</summary>
        private const string ShortenedTag = "DSP_HOOCH_CELLAR_SHORTENED_INT";

        // ---------------------------------------------------------------- 草渣酒醪（Wash）
        private const string WashDaysTag = "HYDROHOOCH_WASH_DAYS_INT";
        private const string WashStateTag = "HYDROHOOCH_WASH_STATE_INT";
        private const string WashMarkTag = "DSP_HOOCH_WASH_CELLAR_INT";

        private const int StateDone = 2;
        private const int KindWine = 1;

        private static bool _installed;
        private static bool _warned;

        /// <summary>
        /// 幂等：解析过一次就返回；没装 Hydro Hooch 就静静地跳过（只提示一次）。
        ///
        /// 0.9.729 改动（owner 2026-11-24：「天然酒窖对水培酿酒（hooch）失效」）：
        ///   · 类名/方法名走**候选名**（`BarrelType` / `BarrelHelperType` / `WashType` / `WashHelperType`，
        ///     以及 `StartFermenting` / `StartFerment` / `Tick` / `OnTick`），对方升版改名时仍有机会命中；
        ///     ⚠ 候选必须是 `const` 并内联（见下方「反射查找」注），写变量会被扫描器拒绝加载整包；
        ///   · 先按完整参数签名找（`StartFermenting(GameItem,int,bool,bool)` /
        ///     `Tick(GameItem,GameInventory,SlotMarker)`），再退化到「同名唯一」；
        ///   · 每个方法单独 try/catch 地挂 —— 一条失败不影响其它三条；
        ///   · 找不到时把「对方程序集版本 + 每个候选名」写进 Warning（旧代码只写一句
        ///     「签名变了」，玩家日志里看不出到底找了什么，等于静默失效）；
        ///   · 桶这边即使全挂不上，`NaturalCellar.ForeignBarrelSpeedupPatch` 仍按标签
        ///     `HYDROHOOCH_BARREL_DAYS_INT` / `HYDROHOOCH_WASH_DAYS_INT` 每天 −1 天兜底。
        /// </summary>
        internal static void EnsureInstalled()
        {
            if (_installed) return;
            try
            {
                var barrel = FindBarrelType();
                if (barrel == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：没检测到 Hydro Hooch（候选 "
                                  + BarrelCandidates + " 都不存在），跳过兼容");
                    }
                    return;
                }

                var harmony = new Harmony(Plugin.ModId + ".hydrohooch");
                var barrelStart = FindBarrelStart();
                var barrelTick = FindBarrelTick();

                if (barrelStart == null || barrelTick == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 天然酒窖：Hydro Hooch 方法签名不匹配（待玩家日志确认）——"
                        + "程序集 " + DescribeAssembly(barrel)
                        + "；StartFermenting=" + Describe(barrelStart, StartCandidates)
                        + "；Tick=" + Describe(barrelTick, TickCandidates)
                        + "。本档不接管：「发酵 −1 天」改由标签兜底，成品陈化这一条失效");
                }

                bool any = false;
                if (barrelStart != null)
                {
                    try
                    {
                        harmony.Patch(barrelStart, postfix: new HarmonyMethod(typeof(CompatHydroHooch)
                            .GetMethod(nameof(FasterFermentPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                        any = true;
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：已接管 " + Describe(barrelStart, null));
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 天然酒窖：挂 StartFermenting 失败 " + e.Message); }
                }
                if (barrelTick != null)
                {
                    try
                    {
                        harmony.Patch(barrelTick, postfix: new HarmonyMethod(typeof(CompatHydroHooch)
                            .GetMethod(nameof(AgedOnFinishPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                        any = true;
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：已接管 " + Describe(barrelTick, null));
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 天然酒窖：挂 Tick 失败 " + e.Message); }
                }

                // 草渣酒醪（水壶里的那一档）也要减 1 天 —— 玩家「草渣私酿依然需要两天」就是这里没接管。
                var wash = FindWashType();
                var washStart = wash != null ? FindWashStart() : null;
                var washTick = wash != null ? FindWashTick() : null;
                if (washStart != null && washTick != null)
                {
                    try
                    {
                        harmony.Patch(washStart, postfix: new HarmonyMethod(typeof(CompatHydroHooch)
                            .GetMethod(nameof(WashFasterPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                        harmony.Patch(washTick, postfix: new HarmonyMethod(typeof(CompatHydroHooch)
                            .GetMethod(nameof(WashTickPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                        any = true;
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：已接管 " + Describe(washStart, null)
                                  + " / " + Describe(washTick, null));
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 天然酒窖：挂 Wash 失败 " + e.Message); }
                }
                else
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 天然酒窖：Hydro Hooch 的 Wash 没找到（候选类型 "
                        + WashCandidates + "；StartFermenting="
                        + Describe(washStart, StartCandidates) + "；Tick=" + Describe(washTick, TickCandidates)
                        + "），草渣酒醪这一档不接管（标签兜底仍生效）");
                }

                // 解析过一次就不再重试：类型/方法名在本次游戏进程内不会变，重试只会刷日志 / 重复挂补丁。
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：Hydro Hooch 兼容安装完成（接管 " + (any ? "成功" : "0 条") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 天然酒窖：Hydro Hooch 兼容安装失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 反射查找（⚠ 只许字面量）
        //
        // 2026-11-24 玩家侧事故「mod activation refused」（扫描器 v4，清单 reflection-external）：
        //   0.9.729 把这里改成「候选数组 + 循环」，于是冒出
        //     `AccessTools.TypeByName(变量)`          → "TypeByName with a computed name"
        //     `AccessTools.Method(运行时 Type 变量, …)` → "Method on a computed type"（两条）
        //   扫描器把「运行时才知道的类型/名字」一律当成在反射 System.*/UnityEngine 内部 →
        //   判成 reflection-external；清单里没声明、而且现在声明了也没用 → **整包拒绝加载**。
        //
        //   许可形状（同 CompatBroadcast.cs:54 的注）：
        //     `AccessTools.TypeByName("字面量")`
        //     `AccessTools.Method("类型:方法", new[]{ typeof(…), … })`
        //   传数组元素、传局部 Type 一律算 computed。所以下面每个候选都写成 `const string`
        //   （编译期折叠成 ldstr 字面量），并且**不写循环** —— 一条条展开。
        //
        //   为什么不走 ModReflect 门面：它只放行「游戏本体 + 自己 + 前置依赖」的类型
        //   （ModReflect.cs:84 / :505），Hydro Hooch 不是我们的前置，一调就抛
        //   ModReflectAccessException（OneForTenThousand 那段注释踩过同一个坑）。
        private static Type FindBarrelType()
        {
            Type t = null;
            try { t = AccessTools.TypeByName(BarrelType); } catch { }
            if (t == null) { try { t = AccessTools.TypeByName(BarrelHelperType); } catch { } }
            return t;
        }

        private static Type FindWashType()
        {
            Type t = null;
            try { t = AccessTools.TypeByName(WashType); } catch { }
            if (t == null) { try { t = AccessTools.TypeByName(WashHelperType); } catch { } }
            return t;
        }

        /// <summary>先按完整签名找；找不到再退化为「同名唯一」（对方改了参数也尽量接上）。</summary>
        private static MethodInfo FindBarrelStart()
        {
            MethodInfo m = null;
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":StartFermenting", new[] { typeof(GameItem), typeof(int), typeof(bool), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":StartFermenting", new[] { typeof(GameItem), typeof(int), typeof(bool), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":StartFerment", new[] { typeof(GameItem), typeof(int), typeof(bool), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":StartFerment", new[] { typeof(GameItem), typeof(int), typeof(bool), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":StartFermenting"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":StartFermenting"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":StartFerment"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":StartFerment"); } catch { } }
            return m;
        }

        private static MethodInfo FindBarrelTick()
        {
            MethodInfo m = null;
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":Tick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":Tick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":OnTick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":OnTick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":Tick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":Tick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelType + ":OnTick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(BarrelHelperType + ":OnTick"); } catch { } }
            return m;
        }

        private static MethodInfo FindWashStart()
        {
            MethodInfo m = null;
            if (m == null) { try { m = AccessTools.Method(WashType + ":StartFermenting", new[] { typeof(GameItem), typeof(int), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":StartFermenting", new[] { typeof(GameItem), typeof(int), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":StartFerment", new[] { typeof(GameItem), typeof(int), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":StartFerment", new[] { typeof(GameItem), typeof(int), typeof(bool) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":StartFermenting"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":StartFermenting"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":StartFerment"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":StartFerment"); } catch { } }
            return m;
        }

        private static MethodInfo FindWashTick()
        {
            MethodInfo m = null;
            if (m == null) { try { m = AccessTools.Method(WashType + ":Tick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":Tick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":OnTick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":OnTick", new[] { typeof(GameItem), typeof(GameInventory), typeof(SlotMarker) }); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":Tick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":Tick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashType + ":OnTick"); } catch { } }
            if (m == null) { try { m = AccessTools.Method(WashHelperType + ":OnTick"); } catch { } }
            return m;
        }

        private static string Describe(MethodInfo m, string tried)
        {
            if (m == null)
            {
                return "未找到（候选 " + (tried ?? "?") + "）";
            }
            try
            {
                var ps = m.GetParameters();
                var names = new string[ps.Length];
                for (int i = 0; i < ps.Length; i++) names[i] = ps[i].ParameterType.Name;
                return (m.DeclaringType != null ? m.DeclaringType.FullName : "?") + "." + m.Name
                       + "(" + string.Join(",", names) + ")";
            }
            catch { return m.Name; }
        }

        private static string DescribeAssembly(Type t)
        {
            try
            {
                var n = t.Assembly.GetName();
                return n.Name + " " + n.Version;
            }
            catch { return "?"; }
        }

        // ---------------------------------------------------------------- 发酵 -1 天
        // 目标签名：private static void StartFermenting(GameItem barrel, int power, bool yeast, bool fake)
        private static void FasterFermentPostfix(GameItem barrel)
        {
            if (!NaturalCellar.Active || barrel == null) return;
            try
            {
                if (barrel.identifier != BarrelId) return;
                int days = Get(barrel, DaysTag);
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：木桶开始发酵 " + days + " 天（active=" + NaturalCellar.Active + "）");
                if (days <= 1) return;

                Set(barrel, DaysTag, days - 1);
                Set(barrel, ShortenedTag, 1);
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：水培劣酒发酵 " + days + " 天 → " + (days - 1)
                          + " 天（kind=" + Get(barrel, KindTag) + " 酵母=" + Get(barrel, "HYDROHOOCH_BARREL_YEAST_INT") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 天然酒窖：水培劣酒发酵天数判定失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 成品补 3 晚陈化
        // 目标签名：private static void Tick(GameItem barrel, GameInventory inv, SlotMarker slot)
        private static void AgedOnFinishPostfix(GameItem barrel)
        {
            if (!NaturalCellar.Active || barrel == null) return;
            try
            {
                if (barrel.identifier != BarrelId) return;

                // ① 补治：这桶酒是在补丁装上去之前就开始发酵的（`DAYS_TAG` 还是原值），
                //    这里只补一次（ShortenedTag 打标记），不会把其它酿酒也缩短。
                if (Get(barrel, StateTag) == 1 && Get(barrel, ShortenedTag) == 0)
                {
                    int left = Get(barrel, DaysTag);
                    if (left > 1)
                    {
                        Set(barrel, DaysTag, left - 1);
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：补治水培劣酒发酵 " + left + " 天 → " + (left - 1) + " 天");
                    }
                    Set(barrel, ShortenedTag, 1);
                }

                if (Get(barrel, StateTag) != StateDone) return;
                if (Get(barrel, KindTag) != KindWine) return;   // 只有葡萄酒会陈化
                if (Get(barrel, FakeTag) > 0) return;           // 赝品不陈化
                if (Get(barrel, AgeTag) > 0) return;            // 已经补过 / 已经在陈化

                Set(barrel, AgeTag, NaturalCellar.AgedDays);
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：水培劣酒成品直接陈化 " + NaturalCellar.AgedDays + " 晚");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 天然酒窖：水培劣酒陈化失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 草渣酒醪：发酵 -1 天
        private static void WashFasterPostfix(GameItem jug)
        {
            if (!NaturalCellar.Active || jug == null) return;
            try
            {
                int days = Get(jug, WashDaysTag);
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：草渣酒醪开始发酵 " + days + " 天（active="
                          + NaturalCellar.Active + "，wild=" + Get(jug, "HYDROHOOCH_WASH_WILD_INT") + "）");
                if (days <= 1)
                {
                    Set(jug, WashMarkTag, 1);
                    return;
                }
                Set(jug, WashDaysTag, days - 1);
                Set(jug, WashMarkTag, 1);
                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：草渣酒醪发酵 " + days + " 天 → " + (days - 1) + " 天");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 天然酒窖：草渣酒醪天数判定失败 " + e.Message);
            }
        }

        // 补治：补丁装上之前就开始发酵的酒醪（每壶每轮只减一次）
        private static void WashTickPostfix(GameItem jug)
        {
            if (!NaturalCellar.Active || jug == null) return;
            try
            {
                if (Get(jug, WashStateTag) != 1) return;
                if (Get(jug, WashMarkTag) != 0) return;
                int days = Get(jug, WashDaysTag);
                if (days > 1)
                {
                    Set(jug, WashDaysTag, days - 1);
                    DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：补治草渣酒醪发酵 " + days + " 天 → " + (days - 1) + " 天");
                }
                Set(jug, WashMarkTag, 1);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 天然酒窖：草渣酒醪补治失败 " + e.Message);
            }
        }

        private static int Get(GameItem item, string tag)
        {
            try
            {
                if (!item.IsTag(tag)) return 0;
                return item.GetTagReadonly(tag).GetInt();
            }
            catch { return 0; }
        }

        private static void Set(GameItem item, string tag, int value)
        {
            item.ModifyTag(tag, delegate (TagState s) { s.Enable().SetInt(value); });
        }
    }
}
