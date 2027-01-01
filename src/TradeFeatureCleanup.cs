using System;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 玩家**买入**一件货之后，把本模组挂在它身上的「交易临时加/减价」特征摘掉。
    ///
    /// ⚠ 为什么需要（2026-12-16 深审 B1/B2 系统性排查结论）：
    ///
    ///   本模组有 7 个模块把「本场交易的加价/让价」挂在物品上，用的都是
    ///   `ItemFeature.FeatureType.TemporaryBuying`（买入方向）/
    ///   `TemporarySelling`（卖出方向）：
    ///       Byproduct 尾货 / DoubleMinded / OpeningBonus / SharedCigarette /
    ///       ThousandMiles / JacksonCollege 劣质模组折扣 / Vampire（另有 Vanessa 的友情价）
    ///
    ///   它们的**重算时机**都只有三个：①摆上客户区（`OnAddedToClientArea`）
    ///   ②摆上内柜台（`onSlotAddItemEndFunc`）③换客户（`GetNextClient`/`SetupWaitingClient`）。
    ///   而「玩家在柜台上**买走**一件」不触发其中任何一个 ⇒ 特征跟着物品进背包。
    ///
    ///   原版**不会**替我们清：反编译核实
    ///     · `EmporiumEntry.RemoveTemporaryClientFeatureFromItems()`（离店清理）
    ///       只 `RemoveAll(featureType == ClientTemporary)`，**不碰 `TemporaryBuying`**；
    ///     · `PlayerStore.BuyItem(GameItem)`（单件买主路径，PlayerStore.cs:2868）只调
    ///       `RemoveFeatureRelatedToEvent()`（只清 `Event`）+ `ItemFeatureList.RemovePerfumeFeatures`；
    ///     · 只有 `AcceptBarter()`（换货）会调 `RemoveFeatureTemporaryBuying()`。
    ///   所以不补这一刀，买走的东西会**永久**带着「-20% / ±5% / +8%」这类偏差，
    ///   玩家以后再卖给谁都是错价 —— 表现为「这件东西价格坏了」。
    ///
    /// 口径：
    ///   · 只摘**我们自己**的 id（白名单），绝不调原版 `RemoveFeatureTemporaryBuying()` ——
    ///     那是「按类型全清」，会连原版自己的装备损耗/事件折扣一起抹掉；
    ///   · Vanessa 的 `premiumBuy` / `discount` **不动**：原版 `ItemFeatureList.PremiumBuy`
    ///     用的是 `ClientTemporary`，原版自己会清，不属于本类（注释见 Vanessa.cs:491/517）。
    /// </summary>
    internal static class TradeFeatureCleanup
    {
        /// <summary>
        /// 本模组所有「交易临时价差」特征的 id（买了就摘）。
        /// 用字面量而不是引用各模块的私有常量（它们大多是 `private const`，
        /// 为这一处把它们改成 internal 会动 6 个文件、增加冲突面；这里注明出处即可）。
        /// </summary>
        private static readonly string[] OurIds =
        {
            "dspByproductWholesalePrice",   // Byproduct.FeatureWholesale（尾货 -20%，副业供货商）
            "dspDoubleMindedBuy",           // DoubleMinded.FeatureBuy
            "dspDoubleMindedSell",          // DoubleMinded.FeatureSell
            "dspOpeningBonusBuy",           // OpeningBonus.FeatureBuy
            "dspOpeningBonusSell",          // OpeningBonus.FeatureSell
            "dspShareCigBuyBonus",          // SharedCigarette.FeatureBuy
            "dspShareCigSellBonus",         // SharedCigarette.FeatureSell
            "dspThousandMilesBuy",          // ThousandMiles.FeatureBuy
            "dspThousandMilesSell",         // ThousandMiles.FeatureSell
            "dspJacksonCollegeDiscount",    // JacksonCollege.DiscountFeatureId（劣质模组 -20%）
            "dspVampireBuy",                // Vampire.FeatureBuy
            "dspVampireSell",               // Vampire.FeatureSell
            "dspKickMonkeyBuy",             // RehabKickMonkey.FeatureBuy
            "dspKickMonkeySell",            // RehabKickMonkey.FeatureSell
        };

        /// <summary>摘掉一件物品上属于本模组的交易临时价差特征（幂等）。</summary>
        internal static void Strip(GameItem item)
        {
            if (item == null) return;
            for (int i = 0; i < OurIds.Length; i++)
            {
                string id = OurIds[i];
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    if (item.FindItemFeatureByID(id) != null) item.RemoveItemFeatureByID(id);
                }
                catch { }
            }
            // 0.9.1058：Byproduct 会把「尾货」特征也挂到容器内每件子件上（0.9.1056 起）。
            // 买走整箱时只摘顶层那件不够 —— 子件上的 -20% 会永久留在背包里
            // （WillNever 2027-01-01 反馈）。这里连同所有子件一起摘。
            try
            {
                var kids = item.FindAllChildItems();
                if (kids != null)
                {
                    for (int k = 0; k < kids.Count; k++)
                    {
                        if (kids[k] == null) continue;
                        for (int i = 0; i < OurIds.Length; i++)
                        {
                            string id = OurIds[i];
                            if (string.IsNullOrEmpty(id)) continue;
                            try
                            {
                                if (kids[k].FindItemFeatureByID(id) != null) kids[k].RemoveItemFeatureByID(id);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// `PlayerStore.BuyItem(GameItem)` —— 玩家从柜台上买走一件的那一刻。
        /// 与 Vanessa 的 `BuyItemTrackPatch` 挂在同一个方法上，Harmony 允许多个 Postfix 共存。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyItem))]
        internal static class BuyStripPatch
        {
            private static void Postfix(GameItem item) { Strip(item); }
        }

        /// <summary>
        /// `PlayerStore.BuyAllItemFromTable` / 「接受批发」全买：原版 `AcceptBarter` 会清
        /// `TemporaryBuying`，但全买这条路径不一定经过它，这里补一刀，保证「离开柜台时是干净的」。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyAllItemFromTable))]
        internal static class BuyAllStripPatch
        {
            private static void Postfix()
            {
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return;
                    var back = entry.backInvinvElement;
                    StripInventory(back);
                }
                catch { }
            }

            private static void StripInventory(GameInventory inv)
            {
                if (inv == null) return;
                try
                {
                    var kids = GraphUtils.FindAllChildrenType<GameItem>(inv);
                    if (kids == null) return;
                    for (int i = 0; i < kids.Count; i++) Strip(kids[i]);
                }
                catch { }
                try
                {
                    var direct = inv.childItems;
                    if (direct == null) return;
                    for (int i = 0; i < direct.Count; i++) Strip(direct[i]);
                }
                catch { }
            }
        }
    }
}
