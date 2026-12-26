using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 游击据点（-1，绿，花 1 点）—— owner 2026-12-26 重做稿（替换掉旧的「革命军的影响」）：
    ///   游击据点 -1（绿）
    ///   每天打烊前都会有一名革命军前来交易。
    ///   如果革命军声望高于20，奥丁会在交易后策划一起二至四天后发生的事件并告知你。
    ///
    /// 实现（沿用旧 RevolutionaryInfluence 的反编译结论）：
    ///   · 「每天打烊前都会有一名革命军前来交易」：`StoreClientManager.GenerateClient` 的 Postfix ——
    ///     每天开门生成完当天的顾客队列后，往**队尾**追加一名 `StoreClientListRev.CreateRevolutionaryBuyer()`
    ///     （革命军买家，来店里买武器/弹药/医疗品）→ 他永远是当天最后一位、也就是打烊前到的那名革命军。
    ///     每天只塞一次（ModData `dsp_guerrilla_outpost_spawn_day`）；队列里已有革命军就不再重复。
    ///     ⚠ 不挂 `StoreShutterButton.CloseShutter`：那时玩家已按打烊，非空队列会弹确认面板，
    ///     确认后 `EndDay()` 直接 `DismissClientStack()` 把刚排的人清掉 —— 革命军永远做不成买卖。
    ///   · 「革命军声望高于 20」：`StoreReputation.GetRevReputation() > 20`（不是 ≥）。
    ///   · 「奥丁会在交易后策划一起二至四天后发生的事件并告知你」：
    ///     成交点挂 `StoreClient.CompleteBusiness` 与 `PlayerStore.SellItem`（两条路都覆盖），
    ///     当笔客户是奥丁（wanted4 / wanted4Normal）时：`QueueFuturEvent(ev, DaysAhead, true)`，
    ///     DaysAhead = RNG.GetRandomInt(2, 4)（2~4 天）；事件从原版 `OperationListRev` 四个行动里挑
    ///     （遵守原版 revPower 门槛与冷却）；同时发一张情报纸条（`PreBuiltItemHelper.CreatePaperWithText`）。
    /// </summary>
    internal static class GuerrillaOutpost
    {
        /// <summary>owner 2026-12-26：革命军声望「高于 20」才触发（21 起）。</summary>
        internal const int MinReputation = 20;

        /// <summary>事件发生在交易后 2~4 天（含端点，owner 2026-12-26）。</summary>
        internal const int DaysMin = 2;
        internal const int DaysMax = 4;

        private const string SpawnDayKey = "dsp_guerrilla_outpost_spawn_day";
        private const string EventDayKey = "dsp_guerrilla_outpost_event_day";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkGuerrillaOutpost);

        private static int Today => StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;

        // ---------------------------------------------------------------- 每天打烊前：一名革命军

        /// <summary>每天生成完当天队列后，把革命军追加到队尾（当天最后一位）。</summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GenerateClient))]
        internal static class GenerateClientPatch
        {
            private static void Postfix(StoreClientManager __instance) { EnsureDailyRevolutionary(__instance, "开门生成"); }
        }

        internal static void EnsureDailyRevolutionary(StoreClientManager mgr, string reason)
        {
            if (!Active) return;
            try
            {
                int today = Today;
                if (today < 0) return;
                if (ModData.GetInt(SpawnDayKey, -1) == today) return;   // 今天已经来过

                if (mgr == null)
                {
                    var store0 = PlayerStore.Instance;
                    mgr = store0 != null ? store0.storeClientManager : null;
                }
                if (mgr == null) return;

                // 队列里已经有革命军了（例如玩家自己叫来的）→ 不重复
                try
                {
                    if (mgr.clientStack != null)
                    {
                        foreach (var c in mgr.clientStack)
                        {
                            if (c != null && c.clientFaction == StoreReputation.FACTION_REVOLUTION)
                            {
                                ModData.SetInt(SpawnDayKey, today);
                                return;
                            }
                        }
                    }
                }
                catch { }

                var client = StoreClientListRev.CreateRevolutionaryBuyer();
                if (client == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 游击据点：革命军生成失败（" + reason + "）");
                    return;
                }
                mgr.AddClient(client);
                ModData.SetInt(SpawnDayKey, today);
                DiagSwitch.Log(Plugin.LogTag + " 游击据点：打烊前最后一位革命军已排在队尾（" + client.identifier
                          + "，" + reason + "，第 " + today + " 天）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 游击据点：排革命军失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 奥丁成交后：策划 2~4 天后的事件

        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.CompleteBusiness))]
        internal static class BusinessCompletePatch
        {
            private static void Postfix(StoreClient __instance) { Relay(__instance); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]
        internal static class SellItemPatch
        {
            private static void Postfix()
            {
                try
                {
                    var inst = PlayerStore.Instance;
                    if (inst == null) return;
                    var ci = inst.currentClientInstance;
                    var bp = ci != null ? ci.GetClientBlueprint() : null;
                    if (bp != null) Relay(bp);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 游击据点：卖货后判定失败 " + e.Message);
                }
            }
        }

        private static bool IsOdin(StoreClient client)
        {
            if (client == null) return false;
            try
            {
                if (client.identifier == "wanted4" || client.identifier == "wanted4Normal") return true;
                return client.wantedPosterId == "wanted4";
            }
            catch { return false; }
        }

        /// <summary>2026-12-26 玩家 Repulse：报亭右键「出售」报纸不走 SellItem / CompleteBusiness，补记成交。</summary>
        internal static void NoteSale(StoreClient client) { Relay(client); }

        private static void Relay(StoreClient client)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (!IsOdin(client)) return;

                int today = Today;
                if (today < 0) return;
                if (ModData.GetInt(EventDayKey, 0) == today) return;   // 一天只策划一次

                int rep = StoreReputation.GetRevReputation();
                if (rep <= MinReputation)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 游击据点：革命军声望 " + rep + " <= " + MinReputation
                              + "，奥丁不策划事件（要「高于 " + MinReputation + "」）");
                    return;
                }

                var mgr = StoreStation.Instance != null ? StoreStation.Instance.storeEventManager : null;
                if (mgr == null) return;

                int days = RNG.GetRandomInt(DaysMin, DaysMax);   // 2~4 天（含端点）
                var ev = CreateRevolutionEvent(mgr);
                bool created = ev != null;
                if (created)
                {
                    try { mgr.QueueFuturEvent(ev, days, true); }   // IsKnown=true：日历上会画出来
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 游击据点：排事件失败 " + e.Message);
                        return;
                    }
                }
                else
                {
                    // 行动全在冷却/条件不满足 → 退回到「揭示已排的革命军事件」
                    ev = FindScheduledRevolutionEvent(mgr);
                    if (ev == null)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 游击据点：没有可排的革命军行动，也没有已排的");
                        return;
                    }
                    try { ev.IsKnown = true; }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 游击据点：标记事件可见失败 " + e.Message);
                        return;
                    }
                }

                ModData.SetInt(EventDayKey, today);

                string eventName = "";
                try { eventName = ev.GetDisplayName(); } catch { }
                if (string.IsNullOrEmpty(eventName)) eventName = ev.newsName ?? "?";

                GiveSlip(eventName);

                DiagSwitch.Log(Plugin.LogTag + " 游击据点：奥丁" + (created ? "策划并告知" : "透露已排的")
                          + "事件「" + eventName + "」（代号 " + (ev.identifier ?? "?")
                          + "，革命军声望 " + rep + "，第 " + (today + days) + " 天）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 游击据点：失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 事件工厂（沿用旧 RevolutionaryInfluence 的实现）

        private static bool MeetsPowerRequirement(string id, int revPower)
        {
            switch (id)
            {
                case "rev_mobilization_secret": return revPower <= 25;
                case "rev_raid_upper_level": return revPower >= 15;
                case "raid_security": return revPower >= 25;
                case "rev_mobilization": return revPower >= 50;
                default: return false;
            }
        }

        private static readonly string[] RevEventIds =
        {
            "rev_mobilization_secret",
            "rev_mobilization",
            "rev_raid_upper_level",
            "raid_security",
        };

        private static StoreEvent CreateRevolutionEvent(StoreEventManager mgr)
        {
            try
            {
                var station = StoreStation.Instance;
                var opMgr = station != null ? station.storeOperationManager : null;

                if (opMgr != null && !opMgr.CanFactionQueueOperation(StoreReputation.FACTION_REVOLUTION))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 游击据点：已经有一条革命军行动在排/在跑，改为只透露那条");
                    return null;
                }

                int power = opMgr != null ? opMgr.revPower : 0;

                var pool = new List<string>();
                foreach (var id in RevEventIds)
                {
                    if (!MeetsPowerRequirement(id, power)) continue;
                    bool onCooldown = false;
                    try { onCooldown = mgr.IsEventOnCooldown(id); } catch { }
                    if (!onCooldown) pool.Add(id);
                }
                if (pool.Count == 0) return null;

                string pick = pool[RNG.GetRandomInt(0, pool.Count - 1)];
                StoreEvent ev = null;
                switch (pick)
                {
                    case "rev_mobilization_secret": ev = OperationListRev.MobilizationSecret(); break;
                    case "rev_mobilization": ev = OperationListRev.Mobilization(); break;
                    case "rev_raid_upper_level": ev = OperationListRev.RaidUpperLevel(); break;
                    case "raid_security": ev = OperationListRev.RaidSecurity(); break;
                }
                if (ev != null)
                    DiagSwitch.Log(Plugin.LogTag + " 游击据点：新建革命军行动 " + pick);
                return ev;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 游击据点：造事件失败 " + e.Message);
                return null;
            }
        }

        private static StoreEvent FindScheduledRevolutionEvent(StoreEventManager mgr)
        {
            try
            {
                var events = mgr.futurEvents;
                var days = mgr.futurEventsDay;
                if (events == null || days == null) return null;

                int n = Math.Min(events.Count, days.Count);
                for (int i = 0; i < n; i++)
                {
                    var ev = events[i];
                    if (ev == null) continue;
                    if (days[i] < 0 || days[i] > DaysMax) continue;
                    if (!IsRevolutionEvent(ev)) continue;
                    if (ev.IsKnown) continue;
                    return ev;
                }
                return null;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 游击据点：查找已排事件失败 " + e.Message);
                return null;
            }
        }

        private static bool IsRevolutionEvent(StoreEvent ev)
        {
            try
            {
                if (!string.IsNullOrEmpty(ev.sourceFaction)
                    && ev.sourceFaction == StoreReputation.FACTION_REVOLUTION) return true;
                return ev.isFactionOperation
                       && !string.IsNullOrEmpty(ev.identifier)
                       && ev.identifier.ToLowerInvariant().Contains("rev");
            }
            catch { return false; }
        }

        private static void GiveSlip(string eventName)
        {
            try
            {
                var slip = PreBuiltItemHelper.CreatePaperWithText(
                    Txt.Fmt("dsp_guerrilla_outpost_slip_body", eventName),
                    Txt.Get("dsp_guerrilla_outpost_slip_title"));
                if (slip == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 游击据点：纸条没造出来");
                    return;
                }

                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null && GraphUtils.TryAcceptAll(inv, slip) == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 游击据点：情报纸条已放进物品栏");
                    return;
                }

                var store = PlayerStore.Instance;
                if (store != null && store.TryAddDirectSellingItemToTable(slip, true))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 游击据点：情报纸条已放上柜台");
                    return;
                }

                DiagSwitch.Warn(Plugin.LogTag + " 游击据点：纸条没地方放（物品栏和柜台都满）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 游击据点：发纸条失败 " + e.Message);
            }
        }
    }
}
