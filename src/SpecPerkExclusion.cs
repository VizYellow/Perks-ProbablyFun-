using System;
using System.Collections.Generic;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 原版新特质 `supplier_connection`（Supplier Connection）与「经销商」开局专精**互斥**。
    ///
    /// owner 2026-12-08：两者都给供货商优惠（原版那个是 cost=2 的正面特质，
    /// 我们经销商开局已经解锁四家厂家、送免费样品）；同时选等于白拿双份优惠，
    /// 所以选了经销商专精时，特质列表里不再出现它。
    ///
    /// 为什么不用 `incompatiblePerks`：那个字段是**特质 ↔ 特质**的
    /// （`StartingPerk.incompatiblePerks`，判定见 `NewGamePerksUI.cs:219/223`），
    /// 而我们的经销商是 `dsp_distributor_start` —— 一个 **scenario**（开局专精），
    /// 原版 `StartType` / scenario 定义里**没有**任何「与某个特质互斥」的字段
    /// （2026-12-08 用 psdec 反编译现游戏的 `StartType` / `StartingPerkList` 核实）。
    /// 所以改成在界面重建那一刻，把这一项从原版用来铺格子的 `sorted` 列表里摘掉：
    /// `NewGamePerksUI.Open` 里是 `sorted.Clear → AddRange(StartingPerkList.Perks) → Sort → Rebuild()`，
    /// 在 `Rebuild` 的 Prefix 动手，格子就按少了这一项来铺，分页/页数也跟着自动对齐。
    ///
    /// ⚠ 只做「选了经销商 → 看不到 supplier_connection」这个方向。
    ///   反方向（先选了 supplier_connection 再想选经销商）原版专精界面没有可挂的互斥字段，
    ///   要做需要另外拦专精选择，属于另一件事。
    /// </summary>
    internal static class SpecPerkExclusion
    {
        internal const string SupplierConnectionId = "supplier_connection";

        [HarmonyPatch(typeof(NewGamePerksUI), "Rebuild")]
        internal static class RemoveSupplierConnectionPatch
        {
            private static void Prefix()
            {
                try
                {
                    if (!StartingOptions.IsDistributorScenario()) return;

                    var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                    if (sorted == null) return;

                    int removed = sorted.RemoveAll(p => p != null
                        && string.Equals(p.id, SupplierConnectionId, StringComparison.Ordinal));
                    if (removed > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 经销商专精：特质列表已排除原版「供货商人脉」（"
                                   + SupplierConnectionId + "，本次移除 " + removed + " 项）");
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商专精：排除 " + SupplierConnectionId + " 失败 " + e.Message);
                }
            }
        }
    }
}