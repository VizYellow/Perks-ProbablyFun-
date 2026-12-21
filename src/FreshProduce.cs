using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 生鲜（-1，绿；清单 L42-43，2026-12-20 新增）：
    ///   ① 所有食物可以被放入冰箱；
    ///   ② 非加工的鱼、肉和蔬果类食物受到 15% 冷藏加价。
    ///
    /// 原版口径（反编译核实）：
    ///   · 冰箱分区接收物品的统一闸门是 `MachineFridge.MayZoneAcceptItem(item)`（冷藏区/冷冻区共用），
    ///     原版只收液体容器、饮料/水、冰淇淋、nudka；食物大多被拒。
    ///   · 冰箱循环里只有 `MachineFridge.IsChillable(item)` 为真的物品才会被 `ChillItem` 打上
    ///     `chilled` 词条（冷藏 +20）。要让「非加工鱼/肉/蔬果」真的进入冷藏状态，必须把这类
    ///     食物也纳入 IsChillable（否则它们只能放进格子，永远拿不到冷藏效果）。
    ///   · `chilled` 词条是平值 +20（`MachineFridge.CreateChilledFeature`），没有百分比字段；
    ///     所以 15% 冷藏加价在 `GameItem.GetNegociatedValue` / `GameItem.GetCurrentValue` 两个
    ///     价格出口上做 Postfix（与 TobaccoTax 同一套深度守卫），且只对带 `chilled` 的生鲜生效。
    ///
    /// 「非加工」判据：有 MEAT_FOOD_TAG / MEAT_TYPE_TAG（鱼、肉），或蔬果 id / 可食用作物标签；
    /// 同时排除 PROCESSED_FOOD 类型、CANNED_FOOD_TAG、cooked 标签。
    /// </summary>
    internal static class FreshProduce
    {
        private const int ColdMarkupPercent = 15;

        /// <summary>原版作物类食品 id（HydroponicDirectory / 收获物；只有本身是 FOOD 时才算）。</summary>
        private static readonly HashSet<string> ProduceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 2026-12-21 复查 F-01：Bloomberry 的收获物 id 是 wine_berry（PlantList.HarvestBloomberry → wine_berry），
            // 不是 bloomberry；glowberry 全库不存在、hydroreed 的收获物是 hydroreed_filter（非 FOOD）。
            // 表里其它非 FOOD id 会被 IsGameItemType("FOOD") 挡掉，留着无副作用。
            "nutrifruit", "meal_cap", "dream_cap", "nightmare_cap",
            "wine_berry", "fillerweed", "coffee_bean",
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFreshProduce);

        /// <summary>鱼/肉：原版 MEAT_FOOD_TAG 或 MEAT_TYPE_TAG 有值（鱼肉的 MEAT_TYPE_TAG = "FISH"）。</summary>
        private static bool IsFishOrMeat(GameItem item)
        {
            try
            {
                if (item.IsTag("MEAT_FOOD_TAG")) return true;
                if (!string.IsNullOrEmpty(item.GetTagReadonly("MEAT_TYPE_TAG").GetString())) return true;
            }
            catch { }
            return false;
        }

        private static bool IsProduce(GameItem item)
        {
            try
            {
                if (item.IsTag("PLANT_EDIBLE_PRODUCE_TAG")) return true;
                string id = item.identifier;
                if (!string.IsNullOrEmpty(id) && ProduceIds.Contains(id)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>是不是「非加工的鱼、肉或蔬果类食物」（只有在 trait 生效时才会被调用）。</summary>
        internal static bool IsFreshCategory(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (!item.IsGameItemType("FOOD")) return false;
                if (item.IsGameItemType("PROCESSED_FOOD")) return false;
                if (item.IsTag("CANNED_FOOD_TAG")) return false;
                if (item.IsTag("cooked")) return false;
                return IsFishOrMeat(item) || IsProduce(item);
            }
            catch { return false; }
        }

        private static bool IsChilled(GameItem item)
        {
            try
            {
                if (item.FindItemFeatureByID("chilled") != null) return true;
                return item.IsTag("CHILLED_KEPT_COLD_TAG");
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- ① 所有食物可入冰箱
        // 原版 MayZoneAcceptItem 还会要求「已拥有」、拒绝 MACHINE/STORAGE 和 wine_bottle；
        // 这里只在原版返回 false 时补一个「是 FOOD → 可以放」。
        // ⚠ 2026-12-21 复查 LC-4：旧实现只判 FOOD，绕过了原版的所有权 / MACHINE / STORAGE /
        //   wine_bottle 限制（注释说「不绕过」但实际绕过）。这里把原版前四条判据逐条补回来。
        [HarmonyPatch(typeof(MachineFridge), nameof(MachineFridge.MayZoneAcceptItem))]
        internal static class AcceptAllFoodPatch
        {
            private static void Postfix(GameItem item, ref bool __result)
            {
                try
                {
                    if (__result || !Active || item == null) return;
                    if (!item.IsGameItemType("FOOD")) return;
                    if (!GeneralHelper.IsItemOwned(item)) return;              // 原版 :262-265
                    if (item.IsGameItemType("MACHINE")) return;                // 原版 :266-269
                    if (item.IsGameItemType("STORAGE")) return;                // 原版 :270-273
                    if (item.identifier == "wine_bottle") return;              // 原版 :274-277
                    __result = true;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- ①' 生鲜可进入冷藏（取得 chilled）
        // 只把「非加工鱼/肉/蔬果」加入 IsChillable，保证 15% 冷藏加价有实际的冷藏状态可挂。
        [HarmonyPatch(typeof(MachineFridge), nameof(MachineFridge.IsChillable))]
        internal static class FreshChillablePatch
        {
            private static void Postfix(GameItem item, ref bool __result)
            {
                try
                {
                    if (__result || !Active) return;
                    if (IsFreshCategory(item)) __result = true;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- ② 15% 冷藏加价
        // ⚠ 两个价格出口会互相递归（GetNegociatedValue → GetCurrentValue 等），必须用共享深度守卫，
        //   只在最外层加一次；否则同一件东西会被反复 ×1.15（与 TobaccoTax 的教训相同）。
        private static int _priceDepth;

        private static void EnterPrice() { _priceDepth++; }

        private static bool IsTopLevelPrice() { return _priceDepth == 1; }

        private static long AddColdMarkup(long value)
        {
            if (value <= 0) return value;
            return value + (long)Math.Round(value * ColdMarkupPercent / 100.0, MidpointRounding.AwayFromZero);
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        internal static class NegotiatedValuePatch
        {
            private static void Prefix() { EnterPrice(); }

            private static void Postfix(GameItem __instance, ref long __result)
            {
                try
                {
                    if (!IsTopLevelPrice()) return;
                    if (!Active || __instance == null) return;
                    if (!IsFreshCategory(__instance) || !IsChilled(__instance)) return;
                    __result = AddColdMarkup(__result);
                }
                catch { }
            }

            private static void Finalizer()
            {
                if (_priceDepth > 0) _priceDepth--;
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        internal static class CurrentValuePatch
        {
            private static void Prefix() { EnterPrice(); }

            private static void Postfix(GameItem __instance, ref long __result)
            {
                try
                {
                    if (!IsTopLevelPrice()) return;
                    if (!Active || __instance == null) return;
                    if (!IsFreshCategory(__instance) || !IsChilled(__instance)) return;
                    __result = AddColdMarkup(__result);
                }
                catch { }
            }

            private static void Finalizer()
            {
                if (_priceDepth > 0) _priceDepth--;
            }
        }
    }
}
