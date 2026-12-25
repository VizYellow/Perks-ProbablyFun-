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
        internal const string DiscountFeatureId = "dspJacksonCollegeDiscount";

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

        /// <summary>特质自带的基础额外件数（不受升级影响）。</summary>
        private const int BaseExtraCount = 1;

        /// <summary>
        /// 劣质模组「多出来」的件数。
        /// 2026-12-18 玩家反馈：「出售的劣质模组也没有额外增加几件」——
        /// 以前未解锁 JACKSON1/2 时这里返回 0，等于特质对绝大多数玩家**完全没有数量效果**。
        /// 现在口径：基础 1 件 + 每级杰克逊投资 +1 件 + 每档库存 +1 件
        /// （投资 JACKSON1/2 各一级，库存档位 1→2→3 各一级；最多 5 件）。
        /// </summary>
        private static int ExtraCount()
        {
            int count = BaseExtraCount;
            try
            {
                int inv = JacksonInvestment();
                if (inv >= 10) count++;      // JACKSON1
                if (inv >= 30) count++;      // JACKSON2（累加到 30）
            }
            catch { }
            int tier = JacksonStockTier();
            if (tier >= 2) count++;
            if (tier >= 3) count++;
            return count;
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
        /// Postfix 里：① 先补几件劣质模组（放在原版库存之后，免得挤掉他的贵货）；② 再给桌面上的非自有劣质模组挂折扣。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.PlaceInventorInventory))]
        internal static class JunkModulePatch
        {
            /// <summary>补 N 件劣质模组（N = 基础 1 + 杰克逊升级档位）。只在原版库存摆完之后调用。</summary>
            private static void AddExtraJunkModules()
            {
                // 原版要求 day >= 10 才出模组，我们跟随同一门槛（不提前给）
                var station = StoreStation.Instance;
                if (station == null || station.dayCounter < 10) return;

                int extra = ExtraCount();
                if (extra <= 0) return;

                // 2026-12-18：改成**确定性**每趟多摆 N 件（以前是 N 次 15% 投骰，
                //   未升级时 N=0 ⇒ 数量效果整个不存在；升级后也经常一件都不出）。
                int added = 0;
                for (int i = 0; i < extra; i++)
                {
                    // 交替给两种劣质模组
                    string id = JunkModuleIds[(i + station.dayCounter) % JunkModuleIds.Length];
                    try
                    {
                        if (PlayerStore.Instance.TryAddDirectSellingItemToTable(id)) added++;
                        else DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：劣质模组 " + id
                                             + " 没摆上柜台（柜台满？第 " + (i + 1) + "/" + extra + " 件）");
                    }
                    catch (Exception e)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：补劣质模组失败 " + id + " " + e.Message);
                    }
                }
                DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：劣质模组额外 " + added + "/" + extra
                               + " 件（基础 " + BaseExtraCount + " + 升级，杰克逊投资 "
                               + JacksonInvestment() + "，库存档 " + JacksonStockTier() + "）");
            }

            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;

                    // ① 补件（在 Postfix 里做，保证原版库存优先占位）
                    try { AddExtraJunkModules(); }
                    catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：补充劣质模组失败 " + e.Message); }

                    // ② 给桌上（客户区/柜台）的非自有劣质模组挂 -20% 折扣特征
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
            /// 给一件「杰克逊卖给我们」的劣质模组挂 -20% 折扣；已经挂过（用我们自己的 feature id 判）就跳过。
            /// 返回 true = 本次新挂上了。
            ///
            /// ⚠ 2026-12-18：不能再沿用原版 `Discount()` 的 identifier "discount" 做判重 ——
            ///   `ItemFeatureList.Discount()` 的 identifier 固定是 "discount"，而 `GameItem.AddItemFeature`
            ///   遇到同名 identifier 会**直接忽略**。只要这件货已经带任何 discount 特征
            ///   （例如 `clientBlueprint.buyPriceModifier` 的 `Discount()` / 经销商友情价），我们的 -20%
            ///   就会静默丢失。现在换成独立 identifier（category 也独立，避免干扰别人用
            ///   `FindItemFeatureByCategory("discount")` 的判重），价格链照常按 Market 阶段相加。
            /// </summary>
            internal static bool applyDiscount(GameItem item)
            {
                if (item == null) return false;
                try
                {
                    if (item.IsAlreadyContainFeatureWithId(DiscountFeatureId)) return false;
                    ItemFeature f = ItemFeatureList.Discount(-ModuleDiscount);
                    if (f == null) return false;
                    f.identifier = DiscountFeatureId;
                    f.category = DiscountFeatureId;
                    // 同 Discount()：双设 pre/actual（未暴露读 pre、暴露后读 actual）
                    f.SetPreExposedValueMod(-ModuleDiscount);
                    f.SetValueModifier(-ModuleDiscount);
                    item.AddItemFeature(f);
                    return true;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 杰克逊大专：挂折扣失败 "
                                    + (item.identifier ?? "?") + " " + e.Message);
                    return false;
                }
            }

            private static List<GameItem> CollectJunkModules()
            {
                var list = new List<GameItem>();
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return list;
                    // ⚠⚠ 2026-12-18 玩家反馈（「敏锐嗅觉没有成功打折 / 杰克逊大专没有使…劣质模组打折」）：
                    //   这里以前把**自有**的劣质模组也扫进来挂 -20% —— 那等于玩家卖给杰克逊的货也被打折，
                    //   和特质文案「他卖的（出售的）劣质模组打折」相反。现在只收**非自有**（我方要买的那批）。
                    //   （2026-12-16 狗篮子报「只给我这边降价」时，旧代码只扫自有；正确修法从来不是把自有
                    //    也加进来，而是只保留非自有 —— 上一版两边都扫属于过度修正。）
                    var nonOwned = entry.GetAllNonOwnedItem();
                    var seen = new HashSet<GameItem>();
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
                    // 只给「杰克逊卖给我们」的非自有货打折（自有货是我们卖出去的，打折只会让玩家吃亏）
                    bool owned = true;
                    try { owned = GeneralHelper.IsItemOwned(gameItem); } catch { }
                    if (owned) return;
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

        /// <summary>
        /// 把场上所有物品上的杰克逊大专劣质模组折扣特征摘干净（特质被摘除时用；不看 Active）。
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
                        item.RemoveItemFeatureByID(DiscountFeatureId);
                        scanned++;
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 杰克逊大专：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的劣质模组折扣特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 杰克逊大专：摘除场上劣质模组折扣特征失败 " + e.Message);
            }
        }
    }
}
