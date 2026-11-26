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
        // ② 人力成本 dsp_labor_cost（cost=-2，红：送 2 点，但「要付的钱 +30%」）
        //
        // 两处「你要付的钱」：
        //   a) 王尔德的人脉网络 = `NetworkUpgrade.GetCost()`（NetworkUpgrade.cs:937-956：
        //      `cost` 或 `RNG.MultiplyAndRound(cost, Difficulty.Rules.upgradePriceMultiplier)`）
        //      ⇒ Postfix ×1.3。
        //   b) 夜间服务 = `PlayerStore.EndNight()` 里的循环（PlayerStore.cs:1710-1722：
        //      `if (item.unlocked && item.isUsing) { … playerCash -= item.cost; RunStats.OnServicePaid(...); }`）
        //      —— 服务表是 `PlayerStore.storeService`（PlayerStore.cs:322）。
        //      ⇒ 在 EndNight 的 Prefix 里把这些服务的 `cost` 临时 ×1.3、Postfix 原样还原
        //        （不写回复值 ⇒ 不会像「直接改 cost 字段」那样反复复合；也不需要记基准价）。
        //      ⚠ `StoreClient.serviceCost` 是**顾客上门服务费**，与本特质无关，这里不碰。
        // =====================================================================================
        internal static bool LaborCostActive => SafeHas(StartingOptions.PerkLaborCost);
        private const float LaborCostMultiplier = 1.3f;

        private static readonly List<int> _savedCosts = new List<int>();
        private static readonly List<StoreService> _savedServices = new List<StoreService>();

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

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class LaborCostNightServicePatch
        {
            private static void Prefix()
            {
                try
                {
                    Clear();
                    if (!LaborCostActive) return;
                    var store = PlayerStore.Instance;
                    var list = store != null ? store.storeService : null;
                    if (list == null) return;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var s = list[i];
                        if (s == null) continue;
                        if (!s.unlocked || !s.isUsing) continue;
                        int before = s.cost;
                        int after = (int)Math.Round(before * LaborCostMultiplier);
                        if (after == before) continue;
                        _savedServices.Add(s);
                        _savedCosts.Add(before);
                        s.cost = after;
                    }
                    if (_savedServices.Count > 0)
                    {
                        Debug.Log(Plugin.LogTag + " 人力成本：夜间服务 " + _savedServices.Count + " 项费用 ×"
                                  + LaborCostMultiplier + "（本晚）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 人力成本：夜间服务加价失败 " + e.Message); }
            }

            private static void Postfix() { Restore(); }

            /// <summary>异常路径也别把价格留在放大状态（EndNight 抛错时 Postfix 仍会跑，这里再兜一次）。</summary>
            private static void Finalizer() { Restore(); }

            private static void Restore()
            {
                try
                {
                    for (int i = 0; i < _savedServices.Count; i++)
                    {
                        var s = _savedServices[i];
                        if (s != null) s.cost = _savedCosts[i];
                    }
                }
                catch { }
                Clear();
            }

            private static void Clear()
            {
                _savedServices.Clear();
                _savedCosts.Clear();
            }
        }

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
