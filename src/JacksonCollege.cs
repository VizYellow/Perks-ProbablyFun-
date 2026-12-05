using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 杰克逊大专（-1，花 1 点，绿）：owner 2026-12-05 设计稿
    ///   「杰克逊的供货商加价减半，电池和电流转换器不会加价。
    ///     杰克逊出售的劣质模组更多且打折20%。
    ///     劣质模组多的量受王尔德人脉网络里杰克逊博士相关升级的影响。」
    ///
    /// 反编译核实的原版机制：
    ///   ① 供货商加价 = `Difficulty.Rules.inventorMarkup`（Difficulty.cs:223/267/311/355 = 0 / 15 / 50 / 100），
    ///      由 `ItemFeatureList.InventorMarkup()` 做成一个 Market 阶段的临时特征贴到物品上
    ///      （`valueStage = Market`、`SetPreExposedValueMod(inventorMarkup)`）。
    ///      贴它的是杰克逊库存的生成回调 `StoreClientList.cs:458-...` 里的
    ///      `storeClient.onItemAddedToWeighted`（对象进客户区那一刻）。
    ///      ⇒ 本特质的「加价减半」= 把这个特征的值从 `inventorMarkup` 改成 `inventorMarkup / 2`。
    ///   ② 电池 / 电流转换器**不加价**：同一处回调里，按物品 id / 类型跳过、不贴特征。
    ///      电池 id：`battery_ext100` / `battery_dis100` / `sbattery100` / `battery_hyp`
    ///      （MiscItemDirectory.cs:158/197/...，都过 `PowerHelper.InitPowerSourceItem` ⇒ 带 `POWER_SOURCE` 标签或类型）；
    ///      电流转换器 id = `current_converter`（MiscItemDirectory.cs:212），
    ///      由 `CurrentConverterHelper.InitCurrentConverter` 打上自己的标签。
    ///      ⇒ 判定用**类型/标签**而不是 id 白名单（mod 加的同类电池也能吃到）。
    ///   ③ 劣质模组（`system_module_corrupt` / `system_module_ruined`）更多：
    ///      原版在 `PlaceInventorInventory` 里是 `RNG.Roll(15)` ×2（corrupt）+ `RNG.Roll(15)`（ruined）
    ///      （StoreClientList.cs:1795/1811/1815，且要求 `dayCounter >= 10`）。
    ///      ⇒ 多出来的量按「杰克逊博士相关升级」加成：`StoreClientData.GetDrJacksonInvestmentBonus()`
    ///      （JACKSON1 → +10、JACKSON2 → +20，NetworkUpgradeList.cs:442/449）
    ///      与 `CurrentConverterHelper.GetJacksonStockCount()`（1 → 2 → 3，随 JACKSON1/JACKSON2）
    ///      两者各加一次概率/常量，见下方 `ExtraRollBonus()` 与 `ExtraCount()`。
    ///   ④ 劣质模组打折 20%：贴 `ItemFeatureList.Discount(-20)`（FeatureType.TemporaryBuying、Market 阶段）。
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

        // ---------------------------------------------------------------- 判定

        /// <summary>电池：原版所有电池都走 `PowerHelper.InitPowerSourceItem`（带 power_source 标签）。</summary>
        private static bool IsBattery(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (item.IsGameItemType("POWER_SOURCE")) return true;
                if (item.IsTag("power_source_item_energy")) return true;
                // 兜底按 id（mod 加的电池可能换标签）
                string id = item.identifier;
                return !string.IsNullOrEmpty(id) && id.IndexOf("battery", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        /// <summary>电流转换器：原版唯一 id `current_converter`，类型/标签都由 InitCurrentConverter 打。</summary>
        private static bool IsCurrentConverter(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (string.Equals(item.identifier, "current_converter", StringComparison.Ordinal)) return true;
                return item.IsGameItemType("CURRENT_CONVERTER");
            }
            catch { return false; }
        }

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

        // ---------------------------------------------------------------- ① 加价减半 + ② 免加价 + ④ 打折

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

                    // ② 电池 / 电流转换器：直接不贴（加价为 0）
                    if (IsBattery(__instance) || IsCurrentConverter(__instance))
                    {
                        itemFeature.SetPreExposedValueMod(0);
                        itemFeature.SetValueModifier(0);
                        DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：免加价 —— " + __instance.identifier);
                        return;
                    }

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
                        if (item == null) continue;
                        try
                        {
                            ItemFeature f = ItemFeatureList.Discount(-ModuleDiscount);
                            if (f != null)
                            {
                                // 同 Discount()：双设 pre/actual（项目铁律，单设 GetFakeValueModifier 会不生效）
                                f.SetPreExposedValueMod(-ModuleDiscount);
                                f.SetValueModifier(-ModuleDiscount);
                                item.AddItemFeature(f);
                                n++;
                            }
                        }
                        catch { }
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

            private static List<GameItem> CollectJunkModules()
            {
                var list = new List<GameItem>();
                try
                {
                    var all = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.GetAllOwnedItems() : null;
                    if (all == null) return list;
                    foreach (var item in all)
                        if (IsJunkModule(item)) list.Add(item);
                }
                catch { }
                return list;
            }
        }
    }
}
