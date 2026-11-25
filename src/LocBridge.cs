using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 让原版 UI 也能读到本 mod 的文案。
    ///
    /// 原版夜间服务面板的悬停提示是这样取的（EndOfDayUIManager.cs:219-224）：
    ///   `TabletUI.InfoIcon(..., () => LocHelper.GetLocalizedUI(storeService.tooltip))`
    /// 而 `LocHelper.GetLocalizedUI` 只查 Unity 本地化表（本体自带的那几张），
    /// 查不到就显示 "Translation Error"。所以 `StoreService.tooltip` 里填本 mod 的 key
    /// 以前是禁的（RatInfestation.cs / Venetta 都把 tooltip 留空）。
    ///
    /// 这里给 `LocHelper.GetLocalizedUI` 打个前缀：key 以 `dsp_` 开头且我们 CSV 里确实有
    /// 这个词条，就直接返回我们的译文并跳过原版；其它 key 一律原样放行。
    /// </summary>
    internal static class LocBridge
    {
        /// <summary>
        /// 原版有些界面（典型：**记忆重编器**的悬停 tooltip `MindReprogrammerHelper+PerkHoverTooltip`）
        /// 取特质名/描述走的是游戏自己的 `PerkTable`：`LocHelper.GetLocalizedPerkTable("perk_" + id + "_name")`。
        /// 那张表只有原版特质，我们通过 `ModHelper.AddStartingPerk(name, description, …)` 注册的特质不在里面
        /// → 界面上直接显示 `Translation Error 'perk_dsp_xxx_name' in PerkTable`（2026-11-23 玩家截图）。
        ///
        /// 这里把 `perk_dsp_*` 的 key 转到我们 CSV：
        ///   `perk_dsp_jackie_chan_name` → `dsp_jackie_chan_name`
        ///   `perk_dsp_jackie_chan_desc` → `dsp_jackie_chan_description`
        /// 查不到就原样放行（保持原版行为）。
        /// </summary>
        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetLocalizedPerkTable),
            new[] { typeof(string), typeof(object[]) })]
        internal static class PerkTablePatch
        {
            private const string PerkKeyPrefix = "perk_";

            private static bool Prefix(string key, ref string __result)
            {
                try
                {
                    if (string.IsNullOrEmpty(key)) return true;
                    if (!key.StartsWith(PerkKeyPrefix + "dsp_", StringComparison.Ordinal)) return true;

                    string ourKey = key.Substring(PerkKeyPrefix.Length);
                    if (ourKey.EndsWith("_desc", StringComparison.Ordinal))
                        ourKey = ourKey.Substring(0, ourKey.Length - "_desc".Length) + "_description";

                    string value = Txt.Get(ourKey);
                    if (string.IsNullOrEmpty(value) || value == ourKey) return true;
                    __result = value;
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetLocalizedUI),
            new[] { typeof(string), typeof(object[]) })]
        internal static class ModKeyPatch
        {
            private static bool Prefix(string key, ref string __result)
            {
                try
                {
                    if (string.IsNullOrEmpty(key)) return true;
                    if (!key.StartsWith("dsp_", StringComparison.Ordinal)) return true;

                    var value = Txt.Get(key);
                    if (string.IsNullOrEmpty(value) || value == key) return true;   // 没这个词条 → 交回原版
                    __result = value;
                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }
    }
}
