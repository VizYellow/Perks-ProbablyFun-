using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「报纸指南」：让报纸**真的能放进熔炉投料口**。
    ///
    /// 玩家 摸鱼王大懵新（2026-11-15）：「报纸指南上面说可以当作助熔剂，但是无法放进熔炉里」。
    ///
    /// 根因（反编译 `MachineFurnace.cs:18-29`）：熔炉投料口是**建机器时写死的一个 lambda**：
    ///   `itemInventoryLeft.mayInventoryAddItemFunc = (item, _) => IsOwned(item) &amp;&amp; (junk/有模块) || id ∈
    ///      {scrap_metal, common_ore, flux_agent, advanced_flux_agent}`;
    /// 报纸 `newspaper` 不在白名单里 → 根本放不进去 → 我们那条「出锭时把投料格里的报纸当助熔剂消耗掉」
    /// 的纯度补丁永远没有触发机会，等于整个特性是死的。
    ///
    /// 修法：`MachineFurnace.Furnace()` 后置里找到投料口（窗口里面积最大的 `GameGridInventory`），
    /// 把它的 `mayInventoryAddItemFunc` **包一层**（不是 Combine —— 谓词走多播时只有最后一个的返回值有效）：
    ///   报纸且已拥有 → 放行；其余一律交回原版判定。
    /// </summary>
    internal static class NewspaperFurnace
    {
        internal const string NewspaperId = "newspaper";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNewspaperRecipe);

        [HarmonyPatch(typeof(MachineFurnace), nameof(MachineFurnace.Furnace))]
        internal static class FurnaceAcceptsNewspaperPatch
        {
            private static void Postfix(GameItem __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    var win = __result.contentWindow;
                    if (win == null) return;

                    GameGridInventory input = null;
                    int found = 0;
                    foreach (var g in GraphUtils.FindAllChildrenType<GameGridInventory>(win))
                    {
                        if (g == null) continue;
                        found++;
                        if (input == null) input = g;
                    }
                    if (input == null) return;
                    if (found > 1)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 报纸指南：熔炉窗口里有 " + found
                                         + " 个 GameGridInventory，取第一个当投料口");
                    }

                    var original = input.mayInventoryAddItemFunc;
                    // 已经包过就不重复包（同一次会话里 Furnace() 可能被调用多次）
                    if (original != null && original.Target != null
                        && original.Target.GetType() == typeof(NewspaperFurnace)) return;

                    input.mayInventoryAddItemFunc = (item, inv) =>
                    {
                        try
                        {
                            if (item != null && item.identifier == NewspaperId
                                && GeneralHelper.IsItemOwned(item))
                            {
                                return true;   // 报纸可以当助熔剂投进去
                            }
                        }
                        catch { }
                        return original != null && original(item, inv);
                    };
                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：熔炉投料口已允许放入报纸（" + __result.identifier + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报纸指南：放开熔炉投料判定失败 " + e.Message);
                }
            }
        }
    }
}
