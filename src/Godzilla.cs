using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 哥斯拉（-4，绿）：
    ///   · 每天一次，食用核废料令你可以执行额外 3 次夜间行动；
    ///   · 每周一，企业废弃物管理员会携带 1 罐核废料上门（买下 1 罐倒贴 100）；
    ///   · 不会错过顾客 + 第二天显示「你因为核废料精神抖擞，额外接待一名顾客。」
    ///
    /// 原版口径（已反编译核实）：
    ///   · 夜间行动次数 = `PlayerStore.visitLeftTonight`：闭店 `StoreShutterButton.EndAndClose()`
    ///     里直接置 1（StoreShutterButton.cs:217），每次出门回来 `EmporiumEntry.OnArriveStore()` 里 -1。
    ///     所以**闭店前**吃必须在 EndAndClose 之后再补，否则会被 1 覆盖。
    ///   · 「出门过夜」的代价：`healthData.wentToAfterhoursLastNight`
    ///       → 次日顾客数 -1（`StoreClientManager.GetNormalCustomerCount()` 末尾的 num--）
    ///       → 次日夜志一条「没睡好」（`PlayerStore.HandleAfterhourDebuff()`）
    ///   · 周一 = `StoreStation.Instance.dayCounter % 7 == 1`。
    ///   · 核废料 = `nuclear_waste`；企业废弃物管理员 = `name_corporate_waste_manager`。
    ///
    /// 所有「今天吃过没 / 送过没 / 待补次数 / 精神抖擞生效日」都写进存档 mod data，
    /// 存档读档（SL）之后状态不会丢，也不会重复吃、重复送。
    /// </summary>
    internal static class Godzilla
    {
        internal const string WasteId = "nuclear_waste";

        /// <summary>额外夜间行动次数。</summary>
        internal const int ExtraVisits = 3;

        /// <summary>周一：dayCounter % 7 == 1。</summary>
        private const int MondayMod = 1;

        /// <summary>买下 1 罐的倒贴钱。</summary>
        private const int WasteBounty = 100;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkGodzilla);

        // ---------------- 右键菜单 ----------------
        internal static RichTextElement EatButton;
        internal const string EatButtonName = "nodeButtonEatWaste";
        internal const string ButtonTextKey = "dsp_godzilla_menu";

        // ---------------- 存档键 ----------------
        private const string EatenDayKey = "dsp_godzilla_eaten_day";
        private const string EnergizedDayKey = "dsp_godzilla_energized_day";
        private const string DeliveredDayKey = "dsp_godzilla_delivered_day";
        private const string PendingBonusKey = "dsp_godzilla_pending_bonus";
        /// <summary>周一上门那位企业废弃物管理员的 client id（也是"他还在不在队里"的判据）。</summary>
        internal const string DeliveryClientId = "dsp_godzilla_waste_delivery";
        /// <summary>「今天已经从他那罐核废料里拿过倒贴钱」——防止存读档后重复派人。</summary>
        private const string BoughtDayKey = "dsp_godzilla_bought_day";

        // ---------------- 运行期缓存 ----------------
        private static int _eatenDay = -1;
        private static int _energizedDay = -1;
        private static int _deliveredDay = -1;
        private static bool _pendingBonus;

        internal static void ResetSession()
        {
            _eatenDay = -1;
            _energizedDay = -1;
            _deliveredDay = -1;
            _pendingBonus = false;
        }

        private static int GetInt(string key, int fallback)
        {
            try { return ModData.GetInt(key, fallback); }
            catch { return fallback; }
        }

        private static void SetInt(string key, int value)
        {
            try { ModData.SetInt(key, value); } catch { }
        }

        private static int Today()
        {
            var station = StoreStation.Instance;
            return station != null ? station.dayCounter : -1;
        }

        internal static bool EatenToday => Today() >= 0 && GetInt(EatenDayKey, _eatenDay) == Today();

        private static bool HasPendingBonus
        {
            get { return _pendingBonus || GetInt(PendingBonusKey, 0) == 1; }
        }

        private static void ClearPendingBonus()
        {
            _pendingBonus = false;
            SetInt(PendingBonusKey, 0);
        }

        // ---------------- 吃核废料 ----------------

        internal static bool CanEat(GameItem item)
        {
            if (!Active || item == null) return false;
            try
            {
                if (item.identifier != WasteId) return false;
                // ⚠ 2026-12-07 玩家「晴天雨后」：哥斯拉可以直接吃**商人还没卖给玩家**的核废料桶
                //   （那个卖废料的商人来自别的 mod）。
                //   原因：这里以前只判 identifier，没判归属；而吃掉会 `Destroy()` 物品
                //   ⇒ 等于从商人货架上白蹭一次「今晚 +行动次数」。
                //   修法：要求「物品本身 + 它所在的容器链」都属于玩家（和本 mod 其它交互一致，
                //   如魅惑菇拖拽、烟草税加价都用同一口径）。商人柜台/货架上的桶因此吃不到了。
                return GeneralHelper.IsItemEffectivelyOwned(item);
            }
            catch { return false; }
        }

        /// <summary>
        /// 双击核废料直接吃（不依赖右键菜单）。
        ///
        /// 玩家反馈（2026-11-11，赤血殿堂）：「跟【自动分类储物箱】冲突，【哥斯拉】特性吃不了核废料。」
        /// 核实：整理类 mod（`Smart Inventory Arrange`，`SmartInventoryArrange.Mono.dll`）
        /// 在 `ItemContextHandler.OnEventInit` 的 Postfix 里调 `NativeSmartMenu.TryOpen`，
        /// 它的 `Open()` 会把右键菜单那个 `GridPixelElement` **整个换掉**（要求"原生五行整理格"，
        /// 然后 `Restore()` 重建自己的格子和按钮）。我们的「吃核废料」行挂在原来那个格子上，
        /// 被换走后菜单里就没有这一行 → 玩家吃不了。
        /// 所以补一条**不经过右键菜单**的路：双击核废料即吃（和右键那行走同一套 `EatFromMenu`）。
        /// </summary>
        [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), "DoubleClickAction")]
        internal static class DoubleClickEatPatch
        {
            private static bool Prefix(GameItem newItem)
            {
                try
                {
                    if (!CanEat(newItem)) return true;
                    if (newItem.contentWindow != null) return true;   // 有窗口的物品照常双击打开
                    EatFromMenu(newItem);
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 哥斯拉：双击吃核废料失败 " + e.Message);
                    return true;
                }
            }
        }

        internal static void EatFromMenu(GameItem item)
        {
            if (!CanEat(item)) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || StoreStation.Instance == null) return;

                if (EatenToday)
                {
                    StoreUIManager.Instance?.Notify(Txt.Get("dsp_godzilla_already"));
                    return;
                }

                try { item.Destroy(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 哥斯拉：销毁核废料失败 " + e.Message); }

                int day = Today();
                _eatenDay = day;
                _energizedDay = day + 1;
                SetInt(EatenDayKey, day);
                SetInt(EnergizedDayKey, day + 1);
                ClearPendingBonus();

                if (store.storeState == PlayerStore.StoreState.CLOSED)
                {
                    store.visitLeftTonight += ExtraVisits;
                    try { CompatOccultVisits.NoteVisitBonus("哥斯拉吃核废料"); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：吃掉核废料，今晚行动次数 +" + ExtraVisits
                              + " → " + store.visitLeftTonight);
                }
                else
                {
                    _pendingBonus = true;
                    SetInt(PendingBonusKey, 1);
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：吃掉核废料，等闭店/入睡时补 +" + ExtraVisits + " 次行动");
                }

                StoreUIManager.Instance?.Notify(Txt.Get("dsp_godzilla_eaten"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉：吃核废料失败 " + e.Message);
            }
        }

        /// <summary>把待补的 3 次夜间行动补上（幂等）。</summary>
        internal static void ApplyPendingBonus(string reason)
        {
            if (!Active || !HasPendingBonus) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                ClearPendingBonus();
                store.visitLeftTonight += ExtraVisits;
                try { CompatOccultVisits.NoteVisitBonus("哥斯拉补夜间行动"); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：补上夜间行动 +" + ExtraVisits + "（" + reason + "）→ "
                          + store.visitLeftTonight);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉：补夜间行动失败 " + e.Message);
            }
        }

        // ---------------- 挂钩：闭店 / 入睡 ----------------
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.EndAndClose))]
        internal static class EndAndClosePatch
        {
            private static void Postfix() { ApplyPendingBonus("闭店"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            private static void Postfix() { ApplyPendingBonus("入睡"); }
        }

        // ---------------- 次日：额外一名顾客 + 不流失 ----------------
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class ExtraCustomerPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    var station = StoreStation.Instance;
                    if (station == null) return;
                    if (GetInt(EnergizedDayKey, _energizedDay) != station.dayCounter) return;

                    __result += 1;                     // 精神抖擞：额外接待一名顾客
                    int bonus = 1;

                    if (!StartingPerk.IsShortSleeper()
                        && PlayerStore.Instance.healthData.wentToAfterhoursLastNight)
                    {
                        __result += 1;                 // 不流失：补回出门过夜扣掉的那 1 个
                        bonus++;
                    }

                    SetInt(EnergizedDayKey, 0);
                    _energizedDay = -1;
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：昨夜吃过核废料，今日顾客数 +" + bonus
                              + "（精神抖擞 +1，不流失 +" + (bonus - 1) + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 哥斯拉：顾客数判定失败 " + e.Message);
                }
            }
        }

        /// <summary>晨报：写「精神抖擞，额外接待一名顾客」；原版要写「没睡好」时顶掉它。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleAfterhourDebuff))]
        internal static class EnergizedPatch
        {
            private static bool Prefix()
            {
                if (!Active) return true;
                try
                {
                    var station = StoreStation.Instance;
                    if (station == null) return true;
                    // HandleAfterhourDebuff 在吃核废料的那天夜里跑，生效日是次日
                    if (GetInt(EnergizedDayKey, _energizedDay) != station.dayCounter + 1) return true;

                    PlayerStore.Instance.AddNightLog(Txt.Get("dsp_godzilla_energized"), "6a8f4a");

                    bool vanillaWouldLog = !StartingPerk.IsShortSleeper()
                        && PlayerStore.Instance.healthData.wentToAfterhoursLastNight;
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：晨报写入「精神抖擞，额外接待一名顾客」（顶掉原版 debuff="
                              + vanillaWouldLog + "）");
                    return !vanillaWouldLog;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 哥斯拉：精神抖擞判定失败 " + e.Message);
                    return true;
                }
            }
        }

        // ---------------- 周一送货 ----------------
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class MondayDeliveryPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                var station = StoreStation.Instance;
                if (station == null || DayMath.WeekdayOf(station.dayCounter) != MondayMod) return;
                TryDeliverIfMonday();
                EnsureMondayCourier("每日确认");
            }
        }

        /// <summary>周一（幂等）：让企业废弃物管理员真的上门。</summary>
        internal static void TryDeliverIfMonday()
        {
            try
            {
                if (!Active) return;
                var station = StoreStation.Instance;
                if (station == null || DayMath.WeekdayOf(station.dayCounter) != MondayMod) return;

                if (GetInt(DeliveredDayKey, _deliveredDay) == station.dayCounter) return;
                if (!TryDeliver()) return;

                PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_godzilla_delivery"), "8f8a6a");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉：周一送货失败 " + e.Message);
            }
        }

        internal static bool TryDeliver()
        {
            var store = PlayerStore.Instance;
            var station = StoreStation.Instance;
            if (store == null || station == null) return false;
            if (GetInt(DeliveredDayKey, _deliveredDay) == station.dayCounter) return true;

            try
            {
                var client = BuildDeliveryClient();
                if (client == null || store.storeClientManager == null) throw new Exception("客户端或经理未就绪");

                // Insert(0)：保证他排在当天顾客之前，下一个就轮到他
                store.storeClientManager.AddNextClient(client);
                _deliveredDay = station.dayCounter;
                SetInt(DeliveredDayKey, _deliveredDay);
                DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：周一，企业废弃物管理员排到队首（队列 "
                          + store.storeClientManager.GetClientStack().Count + " 人）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉：上门客户建立失败，改为柜台结算（" + e.Message + "）");
                try
                {
                    if (store.TryAddDirectSellingItemToTable(WasteId, isOwend: true))
                    {
                        store.ModCash(WasteBounty);
                        try { SetInt(BoughtDayKey, station.dayCounter); } catch { }
                        _deliveredDay = station.dayCounter;
                        SetInt(DeliveredDayKey, _deliveredDay);
                        DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：柜台 +1 罐核废料，信用点 +" + WasteBounty);
                        return true;
                    }
                }
                catch (Exception e2)
                {
                    Debug.LogWarning(Plugin.LogTag + " 哥斯拉：柜台结算也失败 " + e2.Message);
                }
                return false;
            }
        }

        /// <summary>那位企业废弃物管理员现在还在不在（队首队列 / 正在接待的那个）。</summary>
        private static bool CourierPresent()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;

                try
                {
                    var cur = store.currentClientInstance != null
                        ? store.currentClientInstance.GetClientBlueprint() : null;
                    if (cur != null && cur.identifier == DeliveryClientId) return true;
                }
                catch { }

                try
                {
                    var stack = store.storeClientManager != null ? store.storeClientManager.GetClientStack() : null;
                    if (stack != null)
                    {
                        foreach (var c in stack)
                        {
                            if (c != null && c.identifier == DeliveryClientId) return true;
                        }
                    }
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// owner 反馈：「哥斯拉存读档后周一的污染处理人无了」。
        ///
        /// 原因：那位上门的人是**我们自己临时造的 StoreClient**（identifier 没进原版的 client 名册），
        /// 队列 `clientStack` 存读档时按 id 重建 —— 重建不出来他就没了；
        /// 而我们早在排队那一刻就把 `DeliveredDayKey` 标成"今天已送"，于是这一天再也不会补派。
        ///
        /// 修法：把「已送」的判断从"标记"改成"**人真的还在**"：
        ///   周一 && 今天没买过 && 队里/柜台前找不到他 → 清掉标记重新派一次（幂等）。
        /// </summary>
        internal static void EnsureMondayCourier(string reason)
        {
            if (!Active) return;
            try
            {
                var station = StoreStation.Instance;
                if (station == null || DayMath.WeekdayOf(station.dayCounter) != MondayMod) return;
                if (GetInt(BoughtDayKey, -1) == station.dayCounter) return;   // 今天已经拿过货了
                if (CourierPresent()) return;                                  // 他还在，别重复派

                bool wasMarked = GetInt(DeliveredDayKey, _deliveredDay) == station.dayCounter;
                _deliveredDay = -1;
                SetInt(DeliveredDayKey, 0);
                if (TryDeliver())
                {
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：企业废弃物管理员重新上门（" + reason
                              + (wasMarked ? "，之前标记过但人丢了" : "") + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 哥斯拉：补派管理员失败 " + e.Message); }
        }

        private static StoreClient BuildDeliveryClient()
        {
            var client = new StoreClient();
            client.identifier = DeliveryClientId;
            client.displayName = Loc.Table("ClientName", "name_corporate_waste_manager", "Corporate Waste Manager");
            client.spriteName = SpriteDict.GetRandomLowerLevelSpriteName();
            StoreClientFactionSetup.InitLowerLevelCitizen(client);
            client.clientIntent = StoreClient.ClientIntent.DIALOGUE;

            var accept = new Dialogue().SetText("PLAYER", Txt.Get("dsp_godzilla_visit_buy"));
            var offer = new Dialogue().SetText(client.displayName, Txt.Get("dsp_godzilla_visit_offer"));
            offer.AddChoice(DirectoryMaster.Item(WasteId), "", "", accept, delegate
            {
                try
                {
                    if (PlayerStore.Instance.TryAddDirectSellingItemToTable(WasteId, isOwend: true))
                    {
                        PlayerStore.Instance.ModCash(WasteBounty);
                        try { SetInt(BoughtDayKey, Today()); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：买下 1 罐核废料，倒贴 " + WasteBounty + " 信用点");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 哥斯拉：交货结算失败 " + e.Message);
                }
                try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
            });

            client.mainDialogue
                .SetText(client.displayName, Txt.Get("dsp_godzilla_visit_line"))
                .SetNextDialogue(offer);

            client.CompleteClientCreation();
            return client;
        }

        [HarmonyPatch(typeof(StoreClientInstance), nameof(StoreClientInstance.CreateClientInstance))]
        internal static class ClientArrivedPatch
        {
            private static void Postfix(StoreClient storeClient, StoreClientInstance __result)
            {
                try
                {
                    if (storeClient == null || __result == null) return;
                    if (!storeClient.identifier.StartsWith("dsp_godzilla", StringComparison.Ordinal)) return;
                    DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：企业废弃物管理员已经到柜台了（" + storeClient.identifier + "）");
                }
                catch { }
            }
        }

        // ---------------- 读档 ----------------

        /// <summary>
        /// 读档后调用。SL 会重建运行期状态，所以这里：
        ///   · 把存档里的状态读回来（吃过 / 送过 / 待补 / 精神抖擞日）；
        ///   · 如果「吃过了但次数还没补」且已经闭店 → 立刻补上，别让 SL 把 +3 吃掉；
        ///   · 补一次周一送货（幂等）。
        /// </summary>
        internal static void OnGameLoaded()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                _eatenDay = GetInt(EatenDayKey, -1);
                _energizedDay = GetInt(EnergizedDayKey, -1);
                _deliveredDay = GetInt(DeliveredDayKey, -1);
                _pendingBonus = GetInt(PendingBonusKey, 0) == 1;

                DiagSwitch.Log(Plugin.LogTag + " 哥斯拉：读档 day=" + Today()
                          + " 吃过=" + _eatenDay + "（今天吃过=" + EatenToday + "）"
                          + " 待补次数=" + _pendingBonus
                          + " 精神抖擞日=" + _energizedDay
                          + " 夜间行动余=" + store.visitLeftTonight
                          + " 店状态=" + store.storeState);

                if (_pendingBonus && store.storeState == PlayerStore.StoreState.CLOSED)
                {
                    ApplyPendingBonus("读档补");
                }

                TryDeliverIfMonday();
                EnsureMondayCourier("读档补派");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉：读档处理失败 " + e.Message);
            }
        }
    }
}
