using System;
using System.Collections.Generic;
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
                int start = StartDay;
                if (start <= 0) return 0;
                int day = CurrentDay;
                if (day < start) day = start;
                int bonus = BaseBonusPercent - (day - start) * DecayPerDay;
                return bonus > 0 ? bonus : 0;
            }
        }

        /// <summary>
        /// 「从哪天开始算 7%」。
        ///
        /// ⚠ 2026-11-30 owner：**拿到开门红的那天才从 7% 开始衰减**，不是固定按开局第 1 天算。
        ///   原因：吸血鬼吸蓝血也会给开门红，而那可能发生在第 5 天、第 20 天；
        ///   如果仍按 dayCounter-1 算，后拿到的人一进来就是 0%，等于白给。
        ///
        /// 怎么维护这个起点：
        ///   · 开局自带（`StartingOptions` 选了这个特质）→ `MarkStart("开局")`（开局时调）；
        ///   · 吸血鬼吸蓝血授予 / 身上已经有 → `RefreshToFull("蓝血")`（重置回 7%）；
        ///   · 老档没有这个键 → 退回「按开局第 1 天算」，与旧行为一致，不需要迁移。
        /// </summary>
        private const string StartDayKey = "dsp_opening_bonus_start_day";

        private static int StartDay
        {
            get
            {
                int v = 0;
                try { v = ModData.GetInt(StartDayKey, 0); } catch { }
                if (v > 0) return v;
                // 老档 / 没标记：按开局第 1 天算（旧口径）
                return Active ? 1 : 0;
            }
        }

        /// <summary>把衰减起点钉在今天（开局拿到时调）。已经有起点就不覆盖。</summary>
        internal static void MarkStart(string reason)
        {
            try
            {
                int cur = 0;
                try { cur = ModData.GetInt(StartDayKey, 0); } catch { }
                if (cur > 0) return;
                ModData.SetInt(StartDayKey, Math.Max(1, CurrentDay));
                DiagSwitch.Log(Plugin.LogTag + " 开门红：衰减起点 = 第 " + Math.Max(1, CurrentDay) + " 天（" + reason + "）");
            }
            catch { }
        }

        /// <summary>
        /// 重新拿到开门红时把效果**刷回满值 7%**（owner 2026-11-30：
        /// 「如果有了开门红，刷新其效果为 7%」——不叠加，只是把起点重置到今天）。
        /// </summary>
        internal static void RefreshToFull(string reason)
        {
            try
            {
                int today = Math.Max(1, CurrentDay);
                ModData.SetInt(StartDayKey, today);
                // 柜台/物品栏上还挂着旧百分比的特征要重贴
                try { RescanAll(reason); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 开门红：效果刷新回 " + BaseBonusPercent + "%（起点重置到第 " + today + " 天，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开门红：刷新失败 " + e.Message);
            }
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkOpeningBonus);

        internal const string FeatureBuy = "dspOpeningBonusBuy";
        internal const string FeatureSell = "dspOpeningBonusSell";

        /// <summary>
        /// 2026-11-30 owner：「开门红要在效果降为 0 时消失」。
        ///
        /// 之前只让百分比掉到 0，特质**一直留在特质表里**占着一个格子，玩家看不出它已经烧完了。
        /// 现在降到 0 就摘掉（`StartingPerk.RemovePerk`，原版 `StartingPerk.cs:239-249`，
        /// 它只是按 id 从 `PlayerStore.startingPerks` 里移除一项，不做别的）。
        ///
        /// 三个细节：
        ///   · **幂等**：摘过一次后 `Active` 就是 false，`Expire()` 自然不再动作；
        ///   · **不另存标记键**：直接看 `startingPerks` 里还有没有这个 id ——
        ///     这样连老档都能自愈（老档里特质还在、天号已过期的，进游戏就补摘）；
        ///   · **判据用 `BonusPercent`**，和实际加成同源，不会出现「显示没了但还在加」的错位。
        /// </summary>
        internal static void Expire(string reason)
        {
            if (!Active) return;
            try
            {
                if (BonusPercent > 0) return;    // 还有效果，不动

                StartingPerk.RemovePerk(StartingOptions.PerkOpeningBonus);
                StripAll(reason + "：效果归零");
                DiagSwitch.Log(Plugin.LogTag + " 开门红：效果已降到 0（第 " + CurrentDay + " 天），特质移除（" + reason + "）");

                try { PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_opening_bonus_expired"), "5c6f46"); }
                catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开门红：移除特质失败 " + e.Message);
            }
        }

        /// <summary>每天开门对一次：效果为 0 就摘掉特质（读档后也会经由开门这条跑到）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                try { Expire("换天"); } catch { }
            }
        }

        /// <summary>
        /// 把「已经在场上」的货身上的开门红特征按**当前百分比**重贴一遍。
        ///
        /// 为什么要它：特征是在物品**被加进客户区/成交区那一刻**贴上去的（`Apply` 由
        /// `OnAddedToClientArea` / `OnAddedToWeightedArea` 的 Postfix 调），贴完就固定在物品上。
        /// 如果中途百分比变了（吸蓝血刷新回 7%），那些早就摆好的货还挂着旧数字，
        /// 不重贴的话玩家会看到「写着 2% 实际按 7% 算」之类的错位。
        ///
        /// 扫描范围：柜台（前柜/后仓）+ 店内主格，够覆盖所有会成交的货。
        /// </summary>
        private static void RescanAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = 0;
                n += RescanOne(entry.frontInvinvElement);
                n += RescanOne(entry.backInvinvElement);
                n += RescanOne(entry.invElement);
                if (n > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 开门红：已按 " + BonusPercent + "% 重贴 " + n + " 件货（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开门红：重贴失败 " + e.Message);
            }
        }

        private static int RescanOne(GameGridInventory grid)
        {
            if (grid == null) return 0;
            List<GameItem> items = null;
            try { items = GraphUtils.FindAllChildrenType<GameItem>(grid); } catch { items = null; }
            if (items == null) { try { items = grid.childItems; } catch { return 0; } }
            if (items == null) return 0;

            int n = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                try
                {
                    // 先摘旧的（不管还加不加得上，旧数字必须清掉）
                    it.RemoveItemFeatureByID(FeatureBuy);
                    it.RemoveItemFeatureByID(FeatureSell);
                    Apply(it, "重贴");
                    n++;
                }
                catch { }
            }
            return n;
        }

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
                DiagSwitch.Log(Plugin.LogTag + " 开门红：" + from + " 第 " + CurrentDay + " 天 " + (buying ? "买入 -" : "卖出 +")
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

        /// <summary>
        /// 把场上所有物品上的开门红交易奖励特征摘干净（特质被摘除或效果归零时用；不看 Active）。
        /// </summary>
        internal static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int scanned = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                        scanned++;
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 开门红：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的交易奖励特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开门红：摘除场上交易奖励特征失败 " + e.Message);
            }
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
