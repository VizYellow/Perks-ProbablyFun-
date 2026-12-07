using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特性点数符号统一：
    ///   原版两处 UI 用的是两套写法 ——
    ///     · 新游戏选特质页（StartingPerkElement.SetTooltipContent，以及"记忆重编器"里那个
    ///       嵌套的 PerkHoverTooltip）直接拼 perk.cost → cost = 1 显示「1 特性点数」
    ///     · 游戏内特性 tooltip（NewGamePerkTooltip.CostLabel）才加符号 → 显示「-1 特性点数」
    ///       （负数=花点，正数=送点）
    /// 我们的特质 cost=1（花 1 点），于是同一件事在两张界面上一个写 1、一个写 -1。
    /// 这里只把**本 mod 的特质**（id 以 dsp_ 开头）在选特质页按游戏内的写法显示。
    ///
    /// 注：`PerkHoverTooltip` 是 MindReprogrammerHelper 里的私有嵌套类，编译期引用不到，
    /// 所以对它的补丁在 Install() 里用反射动态打（由 Plugin.OnEnable 调用）。
    /// </summary>
    internal static class PerkPointSign
    {
        private static bool _installed;

        private static bool IsOurs(StartingPerk perk)
        {
            try { return perk != null && !string.IsNullOrEmpty(perk.id) && perk.id.StartsWith("dsp_", StringComparison.Ordinal); }
            catch { return false; }
        }

        /// <summary>
        /// 点数符号（不带「特性点数」后缀）：cost>0 → "-N"、cost<0 → "+N"、0 → "0"。
        /// 选特质页的点数**筛选下拉**也按这个口径分档（PerkFilters），改口径只改这里。
        /// </summary>
        internal static string SignedNumber(int cost)
        {
            return cost > 0 ? "-" + cost : (cost < 0 ? "+" + (-cost) : "0");
        }

        private static string Signed(int cost)
        {
            string sign = SignedNumber(cost);
            string points = "特性点数";
            try { points = Loc.Table("PerkTable", "perk_points", "PERK POINTS"); }
            catch { }
            return sign + " " + points;
        }

        private static void Apply(StartingPerk perk)
        {
            if (!IsOurs(perk)) return;
            try
            {
                var ui = PerkUIController.Instance;
                if (ui == null || ui.startingPerkTooltipCost == null) return;
                string text = Signed(perk.cost);
                if (ui.startingPerkTooltipCost.text == text) return;
                ui.startingPerkTooltipCost.text = text;
                DiagSwitch.Log(Plugin.LogTag + " 点数显示统一：" + perk.id + " → " + text);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 点数显示统一失败 " + e.Message);
            }
        }

        // 新游戏选特质页：把 tooltip 内容塞进去的那一刻
        [HarmonyPatch(typeof(StartingPerkElement), nameof(StartingPerkElement.SetTooltipContent))]
        internal static class SetTooltipContentPatch
        {
            private static void Postfix(StartingPerkElement __instance, StartingPerk perk)
            {
                Apply(perk != null ? perk : (__instance != null ? __instance.perk : null));
            }
        }

        // 记忆重编器的悬停 tooltip（私有嵌套类，运行时反射打补丁）
        internal static void Install()
        {
            if (_installed) return;
            try
            {
                // ModReflect.Target 是官方给的"取补丁目标"通道，嵌套类型用 + 写全名。
                // 原来 outer.GetNestedType(...) 再 AccessTools.Method(nested, ...) 是运行时才知道的
                // 类型，扫描器会判 reflection-external（12 月 10 日起直接拒绝加载）。
                var target = ModReflect.Target("MindReprogrammerHelper+PerkHoverTooltip", "OnPointerEnter");

                var postfix = new HarmonyMethod(typeof(PerkPointSign)
                    .GetMethod(nameof(ReprogrammerHoverPostfix), BindingFlags.Static | BindingFlags.NonPublic));
                new Harmony(Plugin.ModId + ".perksign").Patch(target, postfix: postfix);
                _installed = true;         // 只有真的挂上才算完成，失败下次还能重试
                DiagSwitch.Log(Plugin.LogTag + " 点数显示统一：记忆重编器 tooltip 已接管");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 点数显示统一：动态打补丁失败 " + e.Message);
            }
        }

        private static void ReprogrammerHoverPostfix(object __instance)
        {
            try
            {
                if (__instance == null) return;
                Apply(ModReflect.Get(__instance, "perk") as StartingPerk);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 点数显示统一（重编器）失败 " + e.Message);
            }
        }
    }
}
