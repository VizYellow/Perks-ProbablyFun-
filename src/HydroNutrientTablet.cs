using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// **营养片改造钩子**（owner 2026-11-27）：让 `nutrient_tablet` 能拖到水管水培的水龙头上，
    /// 每 6 张给「生长速度」加一级（基础 4 → 封顶 12，48 张）。
    ///
    /// 为什么要单独挂：原版营养片**没有任何 target 钩子** —— 反编译里 `NUTRIENT_TABLET` 只出现在
    /// `AmenitiesItemDirectory.cs:9/43/382`（物品定义 + 容器白名单），不存在
    /// `MaterialDirectory.OnNutrientTabletTargetItem` 这类分派方法，所以「用在某物上」必须我们自带。
    ///
    /// 做法（照 `UniversalLiquid` 给努特加挂用法的同一套）：在物品创建的**唯一收口**
    /// `Directory&lt;GameItem&gt;.Create(string)` 上挂 Postfix，凡造出 `nutrient_tablet` 就给它的
    /// `canThisTargetItemFunc` / `onThisTargetItemFunc` 各 Combine 一个常驻委托
    /// （委托本体在 `HydroQuestion` 里，按**实例**去重，重复创建不会叠加）。
    ///
    /// ⚠ 只做「挂委托」，不改任何原版行为：目标不是我们的水龙头 / 没选特质 / 已满级时，委托一律返回 false。
    /// </summary>
    internal static class HydroNutrientTablet
    {
        /// <summary>
        /// 物品创建收口（`PlayerStore.cs:1449` 的 HandleFutureClientQueue 等都走它）。
        /// 只认 `nutrient_tablet` 一个 id，其它物品原样放行。
        /// </summary>
        [HarmonyPatch(typeof(global::Directory<GameItem>), "Create", new[] { typeof(string) })]
        internal static class TabletCreatedPatch
        {
            private static void Postfix(string identifier, ref GameItem __result)
            {
                try
                {
                    if (__result == null) return;
                    // 单片 + 瓶子（owner 2026-11-28：拖瓶子也要能改造）
                    if (!string.Equals(identifier, HydroQuestion.NutrientTabletId, StringComparison.Ordinal)
                        && !string.Equals(identifier, HydroQuestion.NutrientBottleId, StringComparison.Ordinal)) return;
                    HydroQuestion.AttachTabletHooks(__result);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：给营养片挂改造委托失败 " + e.Message);
                }
            }
        }
    }
}
