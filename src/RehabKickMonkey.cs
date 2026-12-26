using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 康复 Kick the Monkey（-1，绿框，花 1 点）—— owner 2026-12-20 设计稿。
    ///
    /// 描述原文（不动一字）：
    ///   「每当一个负面特质被移除，获得100点王尔德的恩惠和1%交易奖励（最多5%）。」
    ///
    /// 实现口径：
    ///   · 「负面特质被移除」只认原版 `StartingPerk.RemovePerk(string perkId)`（StartingPerk.cs:268-279）。
    ///     反编译全库的移除入口最终都走它：药物/戒断移除成瘾（ConsumableHelper.cs:71 →
    ///     HealthData.RemoveOneRandomAddiction :645-663、HealthData.OnSleep :251-295）、
    ///     心灵重编程器/侦探的移除分支（MindReprogrammerHelper.Apply :245-280 → RemovePerk）、
    ///     被逮捕后移除勒索（StoreClientListSpec.TriggerBlackmailerCapture :1154-1163）。
    ///     只改 NewGameData.startingPerks 的新档选择页（PerkUIController.cs:163）不是局内移除，不记。
    ///   · owner 2026-12-26 改稿：「每当一个特质被移除，获得100点王尔德的恩惠。如果是负面特质，
    ///     获得1%交易奖励（最多5%）。」→ **任何**特质被移除都给 100 恩惠；只有负面特质才另给 1% 交易奖励。
    ///     被移除者是不是负面特质，以**移除前**那份 `StartingPerk.type == NEGATIVE` 为准。
    ///     前缀在移除前快照此结果、通过 Harmony `__state` 交给后缀；所以别的 mod 的 NEGATIVE
    ///     特质也会计入（游戏原本就按 type 判正/负面，而不是按 cost 的正负）。
    ///     例外：被移除的是「康复」自己 → 只摘交易奖励，不发恩惠（它已经不在了）。
    ///   · 每移除一个符合条件的负面特质：`PlayerStore.Instance.wildFavor += 100`，并把
    ///     「交易奖励百分点」+1（0→1→…→5，超过 5 不再涨，但恩惠仍然每次 +100）。
    ///   · 百分点存进本存档的 ModData（key 见 PercentKey）。`ModHelper.SetModDataInt` 写的是
    ///     `PlayerStore.modData`（PlayerStore.cs:48，读写 :779-785 / ModHelper.cs:1158-1164 / :1216-1229），
    ///     是原生存档里随档走的字段；新开局会 new PlayerStore()（PlayerStore.cs:752）并新建
    ///     modData，因此新档天然从 0 开始，撤回本特质后再经心灵重编程器拿回也会接着原进度。
    ///   · 「交易奖励」照抄本模组「开门红 / 摇摆」：在物品进入客户区/内柜台时挂 Market 阶段的
    ///     TemporaryBuying / TemporarySelling 特征，买入方向 -(百分点)%、卖出方向 +(百分点)%。
    ///     `SetPreExposedValueMod` 与 `SetValueModifier` 双设（ItemFeature.cs:352-367，只设前者会在
    ///     物品被暴露后按 valueModifier 归零）；`isFeatureMatch = true` 沿用原版绿字口径。
    ///     TemporaryBuying 在玩家买走后不会由原版自动清理，所以本文件自带 BuyItem /
    ///     BuyAllItemFromTable 后置清理（同 TradeFeatureCleanup.cs 的既有理由）；离开后仓也摘。
    ///   · 百分点变化发生在店外（例如睡觉时戒断移除成瘾、侦探抓获黑勒）时，立即 RescanAll，把柜台、
    ///     后仓、店内格子上已摆的货按新百分点重贴；换客户（GetNextClient / SetupWaitingClient）时也重贴，
    ///     以免上一单的买卖方向留在下一单。
    ///
    /// 不需要任何 Plugin 钩子：本类内部的 [HarmonyPatch] 会被框架随程序集一起 PatchAll。
    /// 可选：读档完成后调一次 RefreshAfterLoad("读档") 即可（不是必需，进柜台/换客户也会重贴）。
    /// </summary>
    internal static class RehabKickMonkey
    {
        internal const string PerkId = "dsp_kick_the_monkey";
        internal const int FavorPerRemoval = 100;
        internal const int PercentPerRemoval = 1;
        internal const int MaxPercent = 5;

        /// <summary>存档 ModData：已累计的交易奖励百分点（0..5），每移除一个负面特质 +1。</summary>
        internal const string PercentKey = "dsp_kick_the_monkey_percent";

        /// <summary>临时交易价差特征 id；刻意与既有的所有 id 不同（没有复用 OpeningBonus 的两个）。</summary>
        internal const string FeatureBuy = "dspKickMonkeyBuy";
        internal const string FeatureSell = "dspKickMonkeySell";

        internal static bool Active => StartingOptions.Has(PerkId);

        /// <summary>当前附加的交易奖励百分点（0..5）；没选这个特质时调用方不挂特征。</summary>
        internal static int BonusPercent
        {
            get
            {
                int p = 0;
                try { p = ModData.GetInt(PercentKey, 0); } catch { return 0; }
                if (p < 0) p = 0;
                if (p > MaxPercent) p = MaxPercent;
                return p;
            }
        }

        // ---------------------------------------------------------------- 移除事件

        /// <summary>
        /// 挂在 `StartingPerk.RemovePerk(string perkId)`：前缀快照被移除者是不是 NEGATIVE（那时它还在列表里），
        /// 后缀再发奖。目标签名已反编译确认：`public static void RemovePerk(string perkId)`。
        /// </summary>
        [HarmonyPatch(typeof(StartingPerk), nameof(StartingPerk.RemovePerk))]
        internal static class RemovePerkPatch
        {
            private static void Prefix(string perkId, out bool __state)
            {
                __state = false;
                try
                {
                    if (string.IsNullOrEmpty(perkId) || !Active) return;
                    StartingPerk perk = StartingPerk.GetPerkById(perkId);
                    __state = perk != null && perk.type == StartingPerk.StartingPerkType.NEGATIVE;
                }
                catch { __state = false; }
            }

            private static void Postfix(string perkId, bool __state)
            {
                try
                {
                    // 被拿走的就是「康复」自己：不发恩惠，只立刻把货上还挂着的奖励摘掉。
                    if (string.Equals(perkId, PerkId, StringComparison.Ordinal))
                    {
                        if (Active)
                        {
                            StripAll("康复被移除");
                            DiagSwitch.Log(Plugin.LogTag + " 康复：特质被移除，已停止交易奖励（累计 "
                                      + BonusPercent + "% 保留在存档）");
                        }
                        return;
                    }

                    // owner 2026-12-26：任何特质被移除都给 100 恩惠；负面特质才另给 1% 交易奖励。
                    if (Active) OnTraitRemoved(perkId, __state);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 康复：处理特质移除失败 " + e.Message);
                }
            }
        }

        /// <summary>一个特质刚被移除且「康复」仍在生效：+100 王尔德恩惠；若是负面特质再 +1% 交易奖励（封顶 5%）。</summary>
        private static void OnTraitRemoved(string removedPerkId, bool wasNegative)
        {
            if (!Active) return;

            PlayerStore store = PlayerStore.Instance;
            if (store == null) return;

            int before = BonusPercent;
            int after = before;
            if (wasNegative)
            {
                after = before + PercentPerRemoval;
                if (after > MaxPercent) after = MaxPercent;
            }

            // 恩惠是「每次」都给，即使百分点已经到 5 了。
            store.wildFavor += FavorPerRemoval;
            if (after != before) ModData.SetInt(PercentKey, after);

            DiagSwitch.Log(Plugin.LogTag + " 康复：移除" + (wasNegative ? "负面" : "正面/中性") + "特质 " + removedPerkId
                      + " → 王尔德恩惠 +" + FavorPerRemoval + "（现 " + store.wildFavor + "），交易奖励 "
                      + before + "% → " + after + "%（上限 " + MaxPercent + "%）");

            if (after != before) RescanAll("负面特质移除");
        }

        // ---------------------------------------------------------------- 交易奖励特征

        /// <summary>
        /// 给一件物品重贴 / 摘掉本特质的交易价差。判定照抄原版「不善议价」与 OpeningBonus.Apply：
        ///   我方买入 = 物品非自有 && 意图 SELL/SELLNBUY → TemporaryBuying，减百分点（买更便宜）；
        ///   我方卖出 = 物品自有 && 意图 BUY/SELLNBUY → TemporarySelling，加百分点（卖更多）。
        /// 不满足方向（或没选特质/百分点为 0）时把旧特征摘掉，保留其他模块的特征。
        /// </summary>
        internal static void Apply(GameItem item, string from)
        {
            if (item == null) return;
            try
            {
                item.RemoveItemFeatureByID(FeatureBuy);
                item.RemoveItemFeatureByID(FeatureSell);

                if (!Active) return;
                int bonus = BonusPercent;
                if (bonus <= 0) return;

                var blueprint = PlayerStore.Instance != null && PlayerStore.Instance.currentClientInstance != null
                    ? PlayerStore.Instance.currentClientInstance.GetClientBlueprint()
                    : null;
                if (blueprint == null) return;

                var intent = blueprint.clientIntent;
                bool owned = GeneralHelper.IsItemOwned(item);
                bool buying = !owned
                              && (intent == StoreClient.ClientIntent.SELL || intent == StoreClient.ClientIntent.SELLNBUY);
                bool selling = owned
                               && (intent == StoreClient.ClientIntent.BUY || intent == StoreClient.ClientIntent.SELLNBUY);
                if (!buying && !selling) return;

                string id = buying ? FeatureBuy : FeatureSell;
                var feature = new ItemFeature(buying
                    ? ItemFeature.FeatureType.TemporaryBuying
                    : ItemFeature.FeatureType.TemporarySelling);
                feature.identifier = id;
                feature.category = id;
                feature.valueStage = ItemFeature.ValueStage.Market;

                string display = null;
                try { display = Txt.Get("dsp_kick_the_monkey_name"); } catch { }
                if (string.IsNullOrEmpty(display) || display == "dsp_kick_the_monkey_name")
                    display = "Kick the Monkey";
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;
                // 双设：未暴露读 preExposeValueModifier，暴露后读 valueModifier（ItemFeature.cs:352-367）。
                feature.SetPreExposedValueMod(buying ? -bonus : bonus);
                feature.SetValueModifier(buying ? -bonus : bonus);

                item.AddItemFeature(feature);
                DiagSwitch.Log(Plugin.LogTag + " 康复：[" + from + "] " + item.identifier
                          + (buying ? " 买入 -" : " 卖出 +") + bonus + "%");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 康复：重贴交易奖励失败 " + e.Message);
            }
        }

        private static void Strip(GameItem item)
        {
            if (item == null) return;
            try { item.RemoveItemFeatureByID(FeatureBuy); } catch { }
            try { item.RemoveItemFeatureByID(FeatureSell); } catch { }
        }

        private static int RescanOne(GameInventory grid)
        {
            if (grid == null) return 0;
            List<GameItem> items = null;
            try { items = GraphUtils.FindAllChildrenType<GameItem>(grid); } catch { items = null; }
            if (items == null) { try { items = grid.childItems; } catch { return 0; } }
            if (items == null) return 0;

            // 复制一遍再走：Apply 会动 item.itemFeatures，不冒险枚举正在被外部改动的集合。
            var snapshot = new List<GameItem>(items);
            int n = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                var it = snapshot[i];
                if (it == null) continue;
                Apply(it, "重贴");
                n++;
            }
            return n;
        }

        /// <summary>柜台（前柜/后仓）+ 店内主格全部重贴（百分点变化、换客户、读档时用）。</summary>
        private static void RescanAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = RescanOne(entry.frontInvinvElement)
                        + RescanOne(entry.backInvinvElement)
                        + RescanOne(entry.invElement);
                DiagSwitch.Log(Plugin.LogTag + " 康复：[" + reason + "] 重贴 " + n + " 件（"
                          + (Active ? BonusPercent + "%" : "特质未生效，摘除") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 康复：重贴柜台失败 " + e.Message);
            }
        }

        /// <summary>把三处台面上的本特质特征摘干净（特质被移除时用；不看 Active）。</summary>
        private static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = StripGrid(entry.frontInvinvElement)
                        + StripGrid(entry.backInvinvElement)
                        + StripGrid(entry.invElement);
                DiagSwitch.Log(Plugin.LogTag + " 康复：[" + reason + "] 摘掉 " + n + " 件的交易奖励");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 康复：摘除失败 " + e.Message);
            }
        }

        private static int StripGrid(GameInventory grid)
        {
            if (grid == null) return 0;
            List<GameItem> items = null;
            try { items = GraphUtils.FindAllChildrenType<GameItem>(grid); } catch { items = null; }
            if (items == null) { try { items = grid.childItems; } catch { return 0; } }
            if (items == null) return 0;
            int n = 0;
            var snapshot = new List<GameItem>(items);
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (snapshot[i] == null) continue;
                Strip(snapshot[i]);
                n++;
            }
            return n;
        }

        /// <summary>可选 Plugin 读档钩子（HandleGameLoaded 末尾）：读档后按存档里的百分点补/清台面特征。</summary>
        internal static void RefreshAfterLoad(string reason)
        {
            RescanAll(reason ?? "读档");
        }

        // ---------------------------------------------------------------- Harmony 入口

        /// <summary>前柜台：物品摆上客户区那一刻 —— 原版 GameItem.cs:2036-2053。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class ClientAreaPatch
        {
            private static void Postfix(GameItem __instance) { Apply(__instance, "前面柜台"); }
        }

        /// <summary>后仓/成交台：原版 GameItem.cs:2090-2138（不善议价两边都挂，我们也两边都挂）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToWeightedArea))]
        internal static class WeightedAreaPatch
        {
            private static void Postfix(GameItem __instance) { Apply(__instance, "后仓"); }
        }

        /// <summary>离开后仓时摘掉，避免价差跟着物品走。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnRemovedFromWeightedArea))]
        internal static class WeightedAreaRemovedPatch
        {
            private static void Postfix(GameItem __instance) { Strip(__instance); }
        }

        /// <summary>换下一位顾客：把仍在台面上的货按新顾客的买卖方向重贴（同 DoubleMinded 的兜底）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class NextClientPatch
        {
            private static void Postfix() { RescanAll("叫下一位顾客"); }
        }

        /// <summary>早晨客户到场时同样重贴（同 DoubleMinded 的兜底）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SetupWaitingClient))]
        internal static class WaitingClientPatch
        {
            private static void Postfix() { RescanAll("客户到场"); }
        }

        /// <summary>
        /// 玩家从柜台买走一件：原版不会清 TemporaryBuying（见 TradeFeatureCleanup.cs 的说明），
        /// 这里自己清本特质的两个 id，避免价差跟物品进背包。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyItem))]
        internal static class BuyStripPatch
        {
            private static void Postfix(GameItem item) { Strip(item); }
        }

        /// <summary>全买：同理清掉内柜台上剩余物品的本特质特征。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyAllItemFromTable))]
        internal static class BuyAllStripPatch
        {
            private static void Postfix()
            {
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return;
                    StripGrid(entry.backInvinvElement);
                }
                catch { }
            }
        }
    }
}
