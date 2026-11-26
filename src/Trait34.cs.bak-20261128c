using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// #34 三个新特质（owner 2026-11-28 规格）。落点全部在 `D:\psmod\_dump\game_now\_global`（0.46D）核实过。
    /// </summary>
    internal static class Trait34
    {
        // =====================================================================================
        // ① 囤货居奇 dsp_corner_market（cost=3，绿：花 3 点，只吃对我们有利的事件修正）
        //
        // 事件价格修正的唯一数据源 = `StoreEvent.negociationDatas`（`List<NegociationData>`，
        // 每项 itemType + value%，StoreEvent.cs:65）。它被两个地方直接读：
        //   a) 真实价格：`GameItem.GetCurrentValue(...)`（GameItem.cs:1770-1786）
        //      `if (IsTag(item.negociationDatas[i].itemType)) marketMult += item.negociationDatas[i].value;`
        //      （子物品那条在 GameItem.cs:1842-1849，同样吃 negociationDatas）
        //   b) 展示用「事件特征」：`GameItem.AddFeatureRelatedToEvent()`（GameItem.cs:2266-2276）
        //      → `StoreEvent.IsItemAffectedByThisEvent(GameItem)`（StoreEvent.cs:195-206）
        //      → `ItemFeature.CreateAndAddFeatureFromEvent`（ItemFeature.cs:324-340）
        //
        // 口径（owner 钉死：只在「对我们不利」时忽略，判不准就放行）：
        //   本店的立场是**卖方**（货是拿来卖的），所以 value > 0 = 抬价 = 对我们有利，照常吃；
        //   value < 0 = 压价 = 不利 ⇒ 忽略。value == 0 无影响，不掺和。
        //   ⚠ 只在 `GetCurrentValue` 期间把负值条目临时置 0 再还原：不动存档数据、不加倍、
        //     也不会波及 `CommissaryData.cs:179-184`（那是玩家**进货**的价，负值反而对我们有利，
        //     那条路径我们根本不碰 → 正好符合「不利才忽略」）。
        // =====================================================================================
        internal static bool CornerMarketActive => SafeHas(StartingOptions.PerkCornerMarket);

        /// <summary>重入计数：GetCurrentValue 内部还会再调自己（子物品/组合物），只清一次即可。</summary>
        [ThreadStatic] private static int _cornerDepth;
        private static readonly List<KeyValuePair<NegociationData, int>> _cornerSaved
            = new List<KeyValuePair<NegociationData, int>>();

        /// <summary>价格：把负向（压价）的事件修正临时抹掉，算完还原。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        internal static class CornerMarketPricePatch
        {
            private static bool Prefix(GameItem __instance, bool useRetailMarkup, bool withChild, bool includeEvents,
                                       bool forceMarkup, long extraMarketMod, ref long __result)
            {
                if (!includeEvents || __instance == null || _cornerDepth > 0) return true;
                bool active;
                try { active = CornerMarketActive; } catch { return true; }
                if (!active) return true;

                List<StoreEvent> events = null;
                try
                {
                    var station = StoreStation.Instance;
                    if (station != null && station.storeEventManager != null) events = station.storeEventManager.GetActiveEvents();
                }
                catch { events = null; }
                if (events == null || events.Count == 0) return true;

                _cornerDepth++;
                try
                {
                    for (int i = 0; i < events.Count; i++)
                    {
                        var list = events[i] != null ? events[i].negociationDatas : null;
                        if (list == null) continue;
                        for (int j = 0; j < list.Count; j++)
                        {
                            var d = list[j];
                            if (d == null || d.value >= 0) continue;
                            _cornerSaved.Add(new KeyValuePair<NegociationData, int>(d, d.value));
                            d.value = 0;
                        }
                    }
                    __result = __instance.GetCurrentValue(useRetailMarkup, withChild, includeEvents, forceMarkup, extraMarketMod);
                }
                finally
                {
                    for (int i = 0; i < _cornerSaved.Count; i++)
                    {
                        try { _cornerSaved[i].Key.value = _cornerSaved[i].Value; } catch { }
                    }
                    _cornerSaved.Clear();
                    _cornerDepth--;
                }
                return false;
            }
        }

        /// <summary>展示：负向修正不再贴「事件特征」，免得面板上显示一个我们实际不吃的减价。</summary>
        [HarmonyPatch(typeof(StoreEvent), nameof(StoreEvent.IsItemAffectedByThisEvent))]
        internal static class CornerMarketFeaturePatch
        {
            private static void Postfix(StoreEvent __instance, GameItem gameItem, ref bool __result)
            {
                try
                {
                    if (!__result || __instance == null || gameItem == null) return;
                    if (!CornerMarketActive) return;
                    if (CornerSum(__instance, gameItem) >= 0) return;
                    __result = false;
                    Debug.Log(Plugin.LogTag + " 囤货居奇：压价型事件修正不贴特征（" + (gameItem.identifier ?? "?") + "）");
                }
                catch { }
            }
        }

        /// <summary>这件物品在某个事件下吃到的 value 合计（%）。</summary>
        private static int CornerSum(StoreEvent ev, GameItem item)
        {
            int total = 0;
            var list = ev != null ? ev.negociationDatas : null;
            if (list == null || item == null) return 0;
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                if (d == null) continue;
                bool hit;
                try { hit = d.IsNegociationDataAffectItem(item); } catch { hit = false; }
                if (!hit) continue;
                total += d.value;
            }
            return total;
        }

        // =====================================================================================
        // ② 人力成本 dsp_labor_cost（cost=-2）
        //
        // 本特质「要付的钱 +30%」有**两处**标的，本次只覆盖第一处：
        //   a) 【已做】王尔德的人脉网络 = `NetworkUpgrade.GetCost()`
        //      （NetworkUpgrade.cs:937-956：`cost` 或 `RNG.MultiplyAndRound(cost,
        //      Difficulty.Rules.upgradePriceMultiplier)`）⇒ Postfix ×1.3。
        //   b) 【TODO 未覆盖】夜间服务费的加价
        //      候选落点是 `PlayerStore.EndNight()` 里的扣款循环（PlayerStore.cs:1710-1722，
        //      逐项读 `PlayerStore.storeService`（PlayerStore.cs:322）里 `unlocked && isUsing` 的
        //      `item.cost` 并从 playerCash 扣），但**这条还没落地、也没进游戏核实过时序**，
        //      所以现在玩家实际只会在人脉网络上多付 30%，夜间服务仍是原价。
        //      ⚠ 上表也不用 `StoreClient.serviceCost`（那是顾客上门服务费，与本特质无关）。
        // =====================================================================================
        internal static bool LaborCostActive => SafeHas(StartingOptions.PerkLaborCost);
        private const float LaborCostMultiplier = 1.3f;

        [HarmonyPatch(typeof(NetworkUpgrade), nameof(NetworkUpgrade.GetCost))]
        internal static class LaborCostNetworkPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!LaborCostActive || __result <= 0) return;
                    int before = __result;
                    __result = (int)Math.Round(__result * LaborCostMultiplier);
                    Debug.Log(Plugin.LogTag + " 人力成本：人脉网络费用 " + before + " → " + __result);
                }
                catch { }
            }
        }

        // TODO(owner 2026-11-28 拆单)：夜间服务费尚未覆盖 —— 见上方 b)。定位到确切开销点后再补，
        // 在那之前本特质**只**影响人脉网络升级费。补的时候记得：临时改 cost 必须 finally/Postfix 还原，
        // 否则会像「直接写回字段」那样一次比一次贵。

        // =====================================================================================
        // ③ 装修 dsp_renovation（cost=2，绿）：第一周（开局起 7 天）
        //     · 基础吸引力 +100 → `PlayerStore.GetCurrentStoreAttractiveness()`（PlayerStore.cs:2371-2374）；
        //     · 普通顾客不上门   → `StoreClientManager.GetNormalCustomerCount()`（StoreClientManager.cs:1390）；
        //     · 房东不收租       → `PlayerStore.PayRentCheck()`（PlayerStore.cs:1460）整个跳过（不扣、也不进欠租）。
        //    「第一周」按**本档开局第几天**算：首日记进 ModData（`dsp_renovation_start_day`），
        //    窗口 = `dayCounter - start < 7`，跨读档稳定（周中才拿到特质的，就从拿到那天起算 7 天）。
        // =====================================================================================
        internal static bool RenovationActive => SafeHas(StartingOptions.PerkRenovation);
        private const string StartDayKey = "dsp_renovation_start_day";
        private const int WindowDays = 7;
        private const int AttractionBonus = 100;

        /// <summary>开局第一周还在不在（顺带把首日落在 ModData 里，幂等）。</summary>
        internal static bool InFirstWeek()
        {
            try
            {
                if (!RenovationActive) return false;
                var station = StoreStation.Instance;
                if (station == null) return false;
                int today = station.dayCounter;
                if (today < 0) return false;
                int start = -1;
                try { start = ModData.GetInt(StartDayKey, -1); } catch { }
                if (start < 0)
                {
                    start = today;
                    try { ModData.SetInt(StartDayKey, start); } catch { }
                    Debug.Log(Plugin.LogTag + " 装修：第一周从第 " + start + " 天起算（" + WindowDays + " 天）");
                }
                return today - start < WindowDays;
            }
            catch { return false; }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetCurrentStoreAttractiveness))]
        internal static class RenovationAttractionPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!InFirstWeek()) return;
                    __result += AttractionBonus;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class RenovationNoCustomerPatch
        {
            private static bool Prefix(ref int __result)
            {
                try
                {
                    if (!InFirstWeek()) return true;
                    __result = 0;
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PayRentCheck))]
        internal static class RenovationNoRentPatch
        {
            private static bool Prefix()
            {
                try
                {
                    if (!InFirstWeek()) return true;
                    Debug.Log(Plugin.LogTag + " 装修：第一周房东不收租，跳过本次收租");
                    return false;
                }
                catch { return true; }
            }
        }

        // ---- 统一的 SafeHas（读特质时不抛异常）----
        private static bool SafeHas(string perkId)
        {
            try { return StartingOptions.Has(perkId); } catch { return false; }
        }
    }
}
