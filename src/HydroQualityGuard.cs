using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 水管水培专属兜底：`ModuleHelper.GetAjustedQuality(null)` 会 NRE。
    ///
    /// 玩家 Typemoon59（2026-11-15）报：水管里种**营养果**，收下的果实掉进主存储格、基因改造失效；
    /// 荧光莓正常。反编译定案：
    ///   · 我们的收获管线 `HydroQuestion.cs` 组 `PlantHarvestContext` 时 `hydroponic = null`（水管没有机器）；
    ///   · 原版 `PlantList.HarvestNutrifruit` 会调 `ModuleHelper.GetAjustedQuality(ctx.hydroponic)`；
    ///   · `ModuleHelper.GetAjustedQuality` 第一行 `machine.GetTagReadonly(...)` → 对 null 必崩；
    ///   · 异常被我们的外层 catch 接住 → 走「回落单件发放」`MoveItemToInventory`（= 主物品栏），
    ///     而且这件物品从没经过 `PlantHarvest.Output` → `RunHarvestHooks` 一次没跑 → 热量/美味是原版值。
    ///   · 荧光莓的 HarvestBloomberry 不碰 `ctx.hydroponic`，所以不触发。
    ///
    /// 修法：`machine == null` 时直接返回 0（原版语义就是「没有机器 = 没有品质加成」）。
    /// 原版 5 个调用点全都传非 null，所以对原版行为零影响。
    /// </summary>
    internal static class HydroQualityGuard
    {
        [HarmonyPatch(typeof(ModuleHelper), nameof(ModuleHelper.GetAjustedQuality))]
        internal static class NullMachinePatch
        {
            private static bool Prefix(GameItem __0, ref int __result)
            {
                if (__0 != null) return true;      // 有机器：原版照跑
                __result = 0;                      // 没机器 = 没有品质加成
                return false;
            }
        }
    }
}
