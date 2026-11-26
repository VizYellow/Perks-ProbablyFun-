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
        // ③ 装修 dsp_renovation（cost=2）—— owner 2026-11-28 改规格后的版本：
        //    「第一周不会有顾客，房东也不会收租。开局获得店铺翻新I。」
        //    （旧版的「基础吸引力 +100」作废；「普通顾客」也改成「顾客」一个都不来。）
        //
        //    a) 开局从第 **-6** 天起：
        //       官方入口 = `PlayerStore.startingDay`（PlayerStore.cs:188，`[ES3NonSerializable]`，
        //       不是存档字段）→ `StartNewGame()` 里 `StoreStation.Instance.dayCounter = startingDay`
        //       （PlayerStore.cs:806）。我们在 `StartNewGame` 的 Postfix 里把两者都改成 -6；
        //       `StoreStation.dayCounter` 是 `[ES3Serializable]`（StoreStation.cs），所以负数跟着存档走，
        //       读档后仍是同一套（不需要额外的 ModData 标记，跨读档天然稳）。
        //    b) 天数 < 1 时不来顾客：判据就是 `StoreStation.dayCounter < 1`。
        //       拦在 `StoreClientManager.GetNormalCustomerCount()`（StoreClientManager.cs:1390）的 Postfix 里归零
        //       —— 它只喂「随机顾客」那条（StoreClientManager.cs:1346 `HandleNormalClient`）。
        //       非跳过教程的档本来就有一段引导期保护（`!skipIntro && dayCounter <= 13` 直接 return，
        //       StoreClientManager.cs:1371），**会漏的只有 skipIntro 档**（那里只挡 `dayCounter == 1`），
        //       所以这一条正好补上那个洞。
        //    c) 开局获得「店铺翻新I」：原版 `RENOVATION1`
        //       （NetworkUpgradeList.cs:1123 `CreateRenovation1()`，成本常数 RENOVATION1_COST=500，
        //       吸引力常数 RENOVATION_ATTRACTIVENESS=150）。
        //       走 `NetworkUpgrade.Unlock()`（NetworkUpgrade.cs:880-897）：`state = 2` + 跑
        //       `NetworkUpgradeList.UnlockActions["RENOVATION1"]`（NetworkUpgradeList.cs:460-464
        //       `baseStoreAttractiveness += 150`）+ `ModHook.FireOnNetworkUpgradeUnlocked`。
        //       ⚠ 不用 `MarkUnlockedSilently`（NetworkUpgrade.cs:1094-1099）—— 它只写 state、**不跑加成**。
        //    d) 房东不收租：租金日**不是**靠 `dayUntilRent` 触发的 —— `PayRentCheck()` 在全工程没有代码
        //       调用方（只有定义 PlayerStore.cs:1460），真正的开关是
        //       `AdvCalendarUIManager.HandleInnateEvent()` 里的 `PlayerStore.Instance.IsPayingRent()`
        //       （AdvCalendarUIManager.cs:158）再 `dayCounter % 7 == 0` 激活/排队租金日（:161-175）。
        //       从 -6 起算，第一个 `%7==0` 恰好是 **day 0**（第一周最后一天），所以「-6 之后租金日自然还没到」
        //       并**不**成立 ⇒ 必须补这一刀：`IsPayingRent()` 的 Postfix 在 day < 1 时返回 false，
        //       租金日事件既不激活也不入队（真正的扣款入口 `OnRentPaid` 也就不会被走到）。
        //
        // ⚠ 负天数影响面（owner 要求写清；已按 _dump\game_now 全量扫过 `dayCounter % 7` / `/ 7`）：
        //   · 会「坏」但不崩：`StoreCalendar.GetDayOfWeek()`（StoreCalendar.cs:49-61）的 switch 只覆盖 0..6，
        //     负数落 `_ => "Error"` ⇒ 第一周 HUD 会显示 "Error"。本文件用 Postfix 做归一化修文本。
        //   · 周常见（`%7==N` 的商贩/事件、银行分红 Dividend.cs:82、股东分红 ShareholderHelper.cs:82、
        //     彩票 `%7==6`、AfterhourEventDefinition.cs:66 的星期枚举强转）在第一周全部为 false ⇒ 静默不触发。
        //   · `StoreService` 费用用 `dayCounter / 10`、`/ 5`（StoreService.cs:247-267），负数向零截断 ⇒ 略便宜。
        //   · `StoreStation.StartDay()` 的 `dayCounter % 5 == 0`（StoreStation.cs:65）在 day=-5 命中
        //     （负模为 0），会走 `wrongfulReportCount--`，无该计数时为无感。
        //   · 未发现负下标 / 数组越界路径（switch 都带 `_`，取模只做等值比较）。
        //   · 日历条的「周首日」推算（AdvCalendarUIManager.cs:117-120）会错位一周 —— 纯视觉，
        //     owner 2026-11-28 决定只修星期文本、这条接受。
        // =====================================================================================
        internal static bool RenovationActive => SafeHas(StartingOptions.PerkRenovation);

        /// <summary>第一周 = 天数还没到 1（起始日被压到 -6，所以 -6..0 共 7 天）。</summary>
        internal static bool BeforeDayOne()
        {
            try
            {
                if (!RenovationActive) return false;
                var station = StoreStation.Instance;
                return station != null && station.dayCounter < 1;
            }
            catch { return false; }
        }

        private const int RenovationStartDay = -6;
        private const string Renovation1Id = "RENOVATION1";

        /// <summary>开局：起始日压到 -6 + 直接拥有「店铺翻新I」。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class RenovationStartPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null || !RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null) return;

                    __instance.startingDay = RenovationStartDay;
                    station.dayCounter = RenovationStartDay;
                    // 面板上的「还有几天交租 / 还有几天还贷」读的是这两个计数（AdvCalendarUIManager.cs:263-273
                    // → GetFormattedDayDisplay），StartNewGame 原本是 6 / 12（PlayerStore.cs:819-820）。
                    // 起始日整体前移 7 天，这里也 +7，否则第一周会显示「还有 -7 天」这种负数。
                    __instance.dayUntilRent = 6 + 7;
                    __instance.dayUntilLoan = 12 + 7;
                    Debug.Log(Plugin.LogTag + " 装修：起始日压到第 " + RenovationStartDay + " 天（day<1 期间无顾客、无租金）");

                    // 开局送「店铺翻新I」：Unlock() 会跑 baseStoreAttractiveness += 150 的官方加成
                    try
                    {
                        var upgrades = __instance.networkUpgrade;
                        if (upgrades != null && upgrades.TryGetValue(Renovation1Id, out var upgrade) && upgrade != null)
                        {
                            if (!upgrade.IsUnlocked()) upgrade.Unlock();
                            Debug.Log(Plugin.LogTag + " 装修：开局获得「店铺翻新I」（attractiveness +150，state="
                                      + upgrade.state + "）");
                        }
                        else
                        {
                            Debug.LogWarning(Plugin.LogTag + " 装修：网络升级表里找不到 " + Renovation1Id + "，本次没送成");
                        }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 装修：送「店铺翻新I」失败 " + e.Message); }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 装修：起始日调整失败 " + e.Message); }
            }
        }

        /// <summary>day < 1 时普通/随机顾客一个都不生成。</summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class RenovationNoCustomerPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!BeforeDayOne()) return;
                    if (__result == 0) return;
                    int before = __result;
                    __result = 0;
                    Debug.Log(Plugin.LogTag + " 装修：day<1 不生成顾客（" + before + " → 0）");
                }
                catch { }
            }
        }

        /// <summary>day < 1 时不当「该交租的人」，租金日事件不激活也不入队。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.IsPayingRent))]
        internal static class RenovationNoRentPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (!__result) return;
                    if (!BeforeDayOne()) return;
                    __result = false;
                }
                catch { }
            }
        }

        /// <summary>负天数的星期文本归一化：原版 switch 只认 0..6，负数会显示 "Error"。</summary>
        [HarmonyPatch(typeof(StoreCalendar), nameof(StoreCalendar.GetDayOfWeek))]
        internal static class RenovationWeekdayPatch
        {
            private static readonly string[] WeekdayKeys =
            {
                "mech_calendar_sunday",     // 0
                "mech_calendar_monday",     // 1
                "mech_calendar_tuesday",    // 2
                "mech_calendar_wednesday",  // 3
                "mech_calendar_thursday",   // 4
                "mech_calendar_friday",     // 5
                "mech_calendar_saturday",   // 6
            };

            private static void Postfix(ref string __result)
            {
                try
                {
                    if (!RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null || station.dayCounter >= 0) return;
                    int idx = ((station.dayCounter % 7) + 7) % 7;
                    __result = LocHelper.GetLocalizedMechanic(WeekdayKeys[idx]);
                }
                catch { }
            }
        }

        // ---- 统一的 SafeHas（读特质时不抛异常）----
        private static bool SafeHas(string perkId)
        {
            try { return StartingOptions.Has(perkId); } catch { return false; }
        }
    }
}
