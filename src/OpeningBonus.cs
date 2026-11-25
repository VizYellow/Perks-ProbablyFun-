using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 开门红（0 点，绿特质）：获得 7% 的交易奖励，每天减少 1%，直到这个效果消失。
    ///
    /// 口径同「前助理」的 +10% 交易奖励：给商品挂一个 Market 阶段的临时 ItemFeature ——
    /// 我们从顾客手里买（商品未拥有 & 意图 SELL/SELLNBUY）就是 −N%（更便宜），
    /// 我们卖给顾客（商品已拥有 & 意图 BUY/SELLNBUY）就是 +N%（卖更多）。
    ///
    /// N = 7 − (dayCounter − 1)：第 1 天 7%、第 2 天 6% … 第 7 天 1%、第 8 天起 0（失效）。
    /// 天数直接读 StoreStation.dayCounter（和房租判定同一个计数器，第 1 天是周一）。
    ///
    /// ⚠ 2026-11-16 修（owner：「开门红的判定和不善议价应该是一样的」+「还是没修」）：
    /// 原版有两处挂特征的入口，**「不善议价」两边都挂**，我们只挂了前面那张柜台：
    ///   · `GameItem.OnAddedToClientArea()`（GameItem.cs:2036）—— **前面柜台**（frontInvinvElement）
    ///       买入侧 GameItem.cs:2044-2053 `!IsItemOwned && (SELL || SELLNBUY)` → AwfulNegotiatorBuyPenalty
    ///   · `GameItem.OnAddedToWeightedArea()`（GameItem.cs:2090）—— **后仓/成交台**（backInvinvElement）
    ///       卖出侧 GameItem.cs:2096-2119 `IsItemOwned && (BUY || SELLNBUY)` → AwfulNegotiatorSellPenalty
    ///                   GameItem.cs:2129-2138 `!IsItemOwned && (SELL || SELLNBUY)` → AwfulNegotiatorBuyPenalty
    /// 而「买卖」面板读的、真正成交的那张台面就是后仓（见 NegociationUIManager.cs:368-387 +
    /// PlayerStore.cs:3076-3090），所以只挂 ClientArea = 真交易里一次都不会生效。
    /// 现在两处都挂，且判定逐字照抄原版（不再用「else 就当卖出」那种松判定）。
    /// </summary>
    internal static class OpeningBonus
    {
        internal const int BaseBonusPercent = 7;
        internal const int DecayPerDay = 1;

        // 本局第几天（1 起）
        private static int CurrentDay
        {
            get
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 1; }
                catch { return 1; }
            }
        }

        /// <summary>今天的交易奖励百分比（0 = 已失效）。</summary>
        internal static int BonusPercent
        {
            get
            {
                int day = CurrentDay;
                if (day < 1) day = 1;
                int bonus = BaseBonusPercent - (day - 1) * DecayPerDay;
                return bonus > 0 ? bonus : 0;
            }
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkOpeningBonus);

        internal const string FeatureBuy = "dspOpeningBonusBuy";
        internal const string FeatureSell = "dspOpeningBonusSell";

        /// <summary>两个入口共用的加法：判定逐字照抄原版「不善议价」的两条分支。</summary>
        internal static void Apply(GameItem item, string from)
        {
            if (item == null || !Active) return;
            try
            {
                var blueprint = PlayerStore.Instance != null && PlayerStore.Instance.currentClientInstance != null
                    ? PlayerStore.Instance.currentClientInstance.GetClientBlueprint()
                    : null;
                if (blueprint == null) return;

                var intent = blueprint.clientIntent;
                bool owned = GeneralHelper.IsItemOwned(item);
                // 原版 GameItem.cs:2044 / 2129
                bool buying = !owned
                              && (intent == StoreClient.ClientIntent.SELL || intent == StoreClient.ClientIntent.SELLNBUY);
                // 原版 GameItem.cs:2096
                bool selling = owned
                               && (intent == StoreClient.ClientIntent.BUY || intent == StoreClient.ClientIntent.SELLNBUY);
                if (!buying && !selling) return;

                int bonus = BonusPercent;
                if (bonus <= 0) return;

                string id = buying ? FeatureBuy : FeatureSell;
                item.RemoveItemFeatureByID(id);

                var feature = new ItemFeature(buying
                    ? ItemFeature.FeatureType.TemporaryBuying
                    : ItemFeature.FeatureType.TemporarySelling);
                feature.identifier = id;
                feature.category = id;
                feature.valueStage = ItemFeature.ValueStage.Market;

                string display = Txt.Get(buying
                        ? "dsp_opening_bonus_bonus_buy"
                        : "dsp_opening_bonus_bonus_sell")
                    .Replace("X", bonus.ToString());
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;
                // ⚠ 双设（技能 §46.1）：`ItemFeature.GetCurrentValueMod()`（ItemFeature.cs:380-399）未暴露时读
                // preExposeValueModifier、被顾客/放大镜**暴露后**改读 valueModifier —— 只设前者折扣会悄悄归零。
                feature.SetPreExposedValueMod(buying ? -bonus : bonus);
                feature.SetValueModifier(buying ? -bonus : bonus);

                item.AddItemFeature(feature);
                Debug.Log(Plugin.LogTag + " 开门红：" + from + " 第 " + CurrentDay + " 天 " + (buying ? "买入 -" : "卖出 +")
                          + bonus + "% → " + item.identifier);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开门红：加交易奖励失败 " + e.Message);
            }
        }

        /// <summary>把我们的两个特征摘掉（物品离开台面时用，不然折扣会跟着物品跑）。</summary>
        internal static void Strip(GameItem item)
        {
            if (item == null) return;
            try { item.RemoveItemFeatureByID(FeatureBuy); } catch { }
            try { item.RemoveItemFeatureByID(FeatureSell); } catch { }
        }

        /// <summary>前面柜台（frontInvinvElement）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class ClientAreaPatch
        {
            private static void Postfix(GameItem __instance) => Apply(__instance, "前面柜台");
        }

        /// <summary>后仓 / 成交台（backInvinvElement）—— 原版「不善议价」在这里也挂一次。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToWeightedArea))]
        internal static class WeightedAreaPatch
        {
            private static void Postfix(GameItem __instance) => Apply(__instance, "后仓");
        }

        /// <summary>离开后仓时摘掉，避免折扣残留（原版清理表里没有 TemporaryBuying 这一档）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnRemovedFromWeightedArea))]
        internal static class WeightedAreaRemovedPatch
        {
            private static void Postfix(GameItem __instance) => Strip(__instance);
        }
    }
}
