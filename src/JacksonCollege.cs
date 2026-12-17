using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 杰克逊大专（-1，花 1 点，绿）：owner 2026-12-08 削弱后的定稿
    ///   「杰克逊的供货商加价减半，出售的劣质模组更多且为其打折20%。」
    ///
    /// 削弱内容（owner 2026-12-08）：**删掉「电池 / 电流转换器完全不加价」那一条**，
    ///   现在它们和别的货一样只享受「加价减半」。对应的 `IsBattery` / `IsCurrentConverter`
    ///   判定与免加价分支已整段移除，别再按 id/类型特判。
    ///
    /// 反编译核实的原版机制：
    ///   ① 供货商加价 = `Difficulty.Rules.inventorMarkup`（Difficulty.cs:223/267/311/355 = 0 / 15 / 50 / 100），
    ///      由 `ItemFeatureList.InventorMarkup()` 做成一个 Market 阶段的临时特征贴到物品上
    ///      （`valueStage = Market`、`SetPreExposedValueMod(inventorMarkup)`）。
    ///      贴它的是杰克逊库存的生成回调 `StoreClientList.cs:458-...` 里的
    ///      `storeClient.onItemAddedToWeighted`（对象进客户区那一刻）。
    ///      ⇒ 本特质的「加价减半」= 把这个特征的值从 `inventorMarkup` 改成 `inventorMarkup / 2`。
    ///   ② 劣质模组（`system_module_corrupt` / `system_module_ruined`）更多：
    ///      原版在 `PlaceInventorInventory` 里是 `RNG.Roll(15)` ×2（corrupt）+ `RNG.Roll(15)`（ruined）
    ///      （StoreClientList.cs:1795/1811/1815，且要求 `dayCounter >= 10`）。
    ///      ⇒ 多出来的量按「杰克逊博士相关升级」加成：`StoreClientData.GetDrJacksonInvestmentBonus()`
    ///      （JACKSON1 → +10、JACKSON2 → +20，NetworkUpgradeList.cs:442/449）
    ///      与 `CurrentConverterHelper.GetJacksonStockCount()`（1 → 2 → 3，随 JACKSON1/JACKSON2）
    ///      两者各加一次概率/常量，见下方 `ExtraRollBonus()` 与 `ExtraCount()`。
    ///   ③ 劣质模组打折 20%：贴 `ItemFeatureList.Discount(-20)`（FeatureType.TemporaryBuying、Market 阶段）。
    /// </summary>
    internal static class JacksonCollege
    {
        internal const string PerkId = "dsp_jackson_college";

        internal static bool Active => StartingOptions.Has(PerkId);

        /// <summary>加价折半（原版 inventorMarkup 的百分比 → 一半）。</summary>
        private const float MarkupHalf = 0.5f;

        /// <summary>劣质模组折扣百分比（owner 定稿 20%）。</summary>
        private const int ModuleDiscount = 20;

        /// <summary>劣质模组 id（原版 PlaceInventorInventory 里那三种概率里真正「劣质」的两个）。</summary>
        private static readonly string[] JunkModuleIds = { "system_module_corrupt", "system_module_ruined" };

        private const string JunkModuleTag = "MODULE";   // 兜底：模组类物品的类型

        /// <summary>折扣特征的标识（`ItemFeatureList.Discount()` 内部就是 "discount"，这里用它做幂等判重）。</summary>
        internal const string DiscountFeatureId = "discount";

        // ---------------------------------------------------------------- 判定

        /// <summary>劣质模组：原版那两个 id，或带模组类型但质量档是 corrupt/ruined。</summary>
        private static bool IsJunkModule(GameItem item)
        {
            try
            {
                if (item == null) return false;
                string id = item.identifier;
                if (!string.IsNullOrEmpty(id))
                {
                    for (int i = 0; i < JunkModuleIds.Length; i++)
                        if (string.Equals(id, JunkModuleIds[i], StringComparison.Ordinal)) return true;
                }
                if (item.IsGameItemType(JunkModuleTag))
                {
                    string n = item.name ?? "";
                    if (n.IndexOf("corrupt", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    if (n.IndexOf("ruined", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                return false;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 杰克逊升级加成

        /// <summary>杰克逊博士投资加成（JACKSON1 = +10、JACKSON2 = +20，未解锁为 0）。</summary>
        internal static int JacksonInvestment()
        {
            try { return StoreClientData.GetDrJacksonInvestmentBonus(); } catch { return 0; }
        }

        /// <summary>杰克逊库存档位（未解锁 1 / JACKSON1 后 2 / JACKSON2 后 3）。</summary>
        internal static int JacksonStockTier()
        {
            try { return CurrentConverterHelper.GetJacksonStockCount(); } catch { return 1; }
        }

        /// <summary>
        /// 劣质模组「多出来」的量 = 原版两次 15% 判定各自额外获得的机会。
        /// 口径（owner：多的量受杰克逊相关升级影响）：
        ///   每级投资（JACKSON1/2 各算一级，投资值 30 视为两级）+ 每档库存 +1 次额外投骰。
        /// 未升级时 = 0（与原版完全一致）。
        /// </summary>
        private static int ExtraRolls()
        {
            int levels = 0;
            try
            {
                int inv = JacksonInvestment();
                if (inv >= 10) levels++;      // JACKSON1
                if (inv >= 30) levels++;      // JACKSON2（累加到 30）
            }
            catch { }
            int tier = JacksonStockTier();
            if (tier >= 2) levels++;
            if (tier >= 3) levels++;
            return levels;
        }

        // ---------------------------------------------------------------- ① 加价减半 + ③ 打折

        /// <summary>
        /// 杰克逊库存里「物品进客户区」的那一刻：把原版贴上去的 inventorMarkup 改造。
        /// 原版回调是 `storeClient.onItemAddedToWeighted = delegate(GameItem item){...}`，
        /// 我们只能看到已经贴好的特征 → 用一个挂在 `GameItem.AddItemFeature` 的钩子改写。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.AddItemFeature))]
        internal static class InventorFeaturePatch
        {
            private static void Prefix(GameItem __instance, ref ItemFeature itemFeature)
            {
                try
                {
                    if (!Active || __instance == null || itemFeature == null) return;

                    // 只处理「供货商加价」这个特征（identifier = inventorMarkup）
                    if (!string.Equals(itemFeature.identifier, "inventorMarkup", StringComparison.Ordinal)) return;

                    // ① 其它物品加价减半（原值 ×0.5，向零取整）
                    int orig = itemFeature.GetFakeValueModifier();
                    int half = (int)Math.Round(orig * MarkupHalf);
                    itemFeature.SetPreExposedValueMod(half);
                    itemFeature.SetValueModifier(half);
                    DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：供货商加价 " + orig + "% → " + half + "%"
                                   + "（" + __instance.identifier + "）");
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：改加价失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ③ 劣质模组更多 + ④ 打折

        /// <summary>
        /// 杰克逊库存生成前/后：补充劣质模组的额外判定 + 给上桌的劣质模组挂 -20% 折扣。
        /// 原版 `PlaceInventorInventory(bool isVisitingPlayerStore = false)` 是唯一入口
        /// （StoreClientList.cs:578；进店 / 上门两个分支都走它）。
        /// Prefix 里补概率（在原版之前多塞几件），Postfix 里给桌面上的劣质模组挂折扣。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.PlaceInventorInventory))]
        internal static class JunkModulePatch
        {
            private static void Prefix()
            {
                try
                {
                    if (!Active) return;
                    // 原版要求 day >= 10 才出模组，我们跟随同一门槛（不提前给）
                    var station = StoreStation.Instance;
                    if (station == null || station.dayCounter < 10) return;

                    int rolls = ExtraRolls();
                    if (rolls <= 0) return;

                    // 每次额外判定：15%（与原版同概率），命中就给一件劣质模组
                    int added = 0;
                    for (int i = 0; i < rolls; i++)
                    {
                        if (!RNG.Roll(15)) continue;
                        // 交替给两种劣质模组，命中一次只给一件（和原版同粒度）
                        string id = JunkModuleIds[(i + station.dayCounter) % JunkModuleIds.Length];
                        try
                        {
                            PlayerStore.Instance.AddDirectSellingItemToTable(id);
                            added++;
                        }
                        catch { }
                    }
                    if (added > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：劣质模组额外 " + added + " 件（额外判定 "
                                       + rolls + " 次，杰克逊投资 " + JacksonInvestment() + "，库存档 " + JacksonStockTier() + "）");
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：补充劣质模组失败 " + e.Message);
                }
            }

            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    // 给桌上（客户区/柜台）已有的劣质模组挂 -20% 折扣特征
                    var store = PlayerStore.Instance;
                    if (store == null) return;

                    int n = 0;
                    foreach (var item in CollectJunkModules())
                    {
                        if (applyDiscount(item)) n++;
                    }
                    if (n > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：劣质模组 -" + ModuleDiscount + "% 折扣已挂 "
                                       + n + " 件");
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：挂折扣失败 " + e.Message);
                }
            }

            /// <summary>
            /// 给一件劣质模组挂 -20% 折扣；已经是我们的结果就不重复挂（幂等）。
            /// 返回 true = 本次新挂上了。
            /// </summary>
            internal static bool applyDiscount(GameItem item)
            {
                if (item == null) return false;
                try
                {
                    if (item.IsAlreadyContainFeatureWithId(DiscountFeatureId)) return false;
                    ItemFeature f = ItemFeatureList.Discount(-ModuleDiscount);
                    if (f == null) return false;
                    // 同 Discount()：双设 pre/actual（项目铁律，单设 GetFakeValueModifier 会不生效）
                    f.SetPreExposedValueMod(-ModuleDiscount);
                    f.SetValueModifier(-ModuleDiscount);
                    item.AddItemFeature(f);
                    return true;
                }
                catch { return false; }
            }

            private static List<GameItem> CollectJunkModules()
            {
                var list = new List<GameItem>();
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return list;
                    // ⚠⚠ 2026-12-16 玩家 狗篮子：「大专变成我卖劣质和损坏模组降20%，**他卖的没有降价**」。
                    //   根因：这里原先只扫 `GetAllOwnedItems()`（玩家自有），而「客户/供货商卖给我」的那批货
                    //   是**非自有**（owned=false，进的在非自有侧库存），一件都不会进来
                    //   ⇒ 折扣只落地在「我卖」一侧，等于半条特性。
                    //   改法：自有 ∪ 非自有两边一起收（`GetAllNonOwnedItem` 就是玩家能买的那批）。
                    //   `applyDiscount` 自身幂等（`IsAlreadyContainFeatureWithId`），重复进表不会叠加。
                    var owned = entry.GetAllOwnedItems();
                    var nonOwned = entry.GetAllNonOwnedItem();
                    var seen = new HashSet<GameItem>();
                    AppendJunk(list, seen, owned);
                    AppendJunk(list, seen, nonOwned);
                }
                catch { }
                return list;
            }

            private static void AppendJunk(List<GameItem> list, HashSet<GameItem> seen, List<GameItem> src)
            {
                if (src == null) return;
                for (int i = 0; i < src.Count; i++)
                {
                    var item = src[i];
                    if (item == null) continue;
                    if (!IsJunkModule(item)) continue;
                    if (!seen.Add(item)) continue;
                    list.Add(item);
                }
            }
        }

        /// <summary>
        /// 劣质模组「上柜台那一刻」贴折扣（2026-12-08 玩家 狗篮子：大专的劣质模组没打折）。
        ///
        /// 根因：以前只在 `PlaceInventorInventory` 的 Postfix 里扫 `GetAllOwnedItems()`，
        /// 但杰克逊供货商的货是以**未拥有**状态放到玩家柜台的
        /// （`TryAddDirectSellingItemToTable(GameItem, isOwend=false)` → `GraphUtils.TryAcceptAllOrDestroy(frontInvinvElement, item)`），
        /// 未拥有的物品不在 `GetAllOwnedItems()` 里 ⇒ 一件都扫不到 ⇒ 折扣其实从来没生效过。
        /// 他「前助理叫上门」的猜测只是巧合（两条路径都不生效），真正原因是这个判定口径。
        ///
        /// 改法：挂在 `TryAddDirectSellingItemToTable` 的 GameItem 重载上（原版唯一的下货漏斗，
        /// 字符串重载也走它），按 id 判劣质模组直接贴折扣，**与拥有状态无关**。
        /// ⚠ 该方法有 string / GameItem 两个重载，必须带参数类型，否则 AmbiguousMatch → 整个 mod 不加载。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), "TryAddDirectSellingItemToTable",
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class JunkModuleTableDiscountPatch
        {
            private static void Postfix(GameItem gameItem)
            {
                try
                {
                    if (!Active) return;
                    if (!IsJunkModule(gameItem)) return;
                    if (JunkModulePatch.applyDiscount(gameItem))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：劣质模组上柜台即贴 -" + ModuleDiscount
                                   + "% 折扣（" + gameItem.identifier + "）");
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：上柜台贴折扣失败 " + e.Message);
                }
            }
        }
    }
}
