using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 革命军的影响（0，绿）：如果革命军声望高于 20，奥丁会在交易后告知
    /// 三天内革命军策划的一起事件——形式是一张纸条，事件同时排进日历。
    ///
    /// 原版口径（反编译核实）：
    ///   · 奥丁 = 通缉犯 `wanted4`（买家版 `wanted4Normal`），派系 FACTION_REVOLUTION
    ///     （StoreClientListWanted.cs:357/410，StoreReputation.cs:59）；
    ///   · 革命军声望 `StoreReputation.GetRevReputation()`（StoreReputation.cs:495）；
    ///   · 「交易结束」没有 ModHook，最稳的注入点是 `PlayerStore.DismissCurrentClient`
    ///     的前缀（PlayerStore.cs:1627，currentClientInstance 在 :1640 才置空）；
    ///   · 纸条物品 = `slip`，写正文用 `PreBuiltItemHelper.CreatePaperWithText(body, title)`
    ///     （PreBuiltItemHelper.cs:104，写的是 SLIP_TITLE / SLIP_BODY 标签，点开走 PaperUIManager）；
    ///   · 预约事件 = `StoreEventManager.QueueFuturEvent(ev, 天数, IsKnown)`
    ///     （StoreEventManager.cs:303）；**IsKnown 必须 true** —— 日历的
    ///     `GetActiveEventOnDay` 默认 `excludeUnknown = true`，否则事件不会画在日历上；
    ///   · 革命军行动事件直接复用原版 `OperationListRev`（MobilizationSecret / Mobilization /
    ///     RaidUpperLevel / RaidSecurity），它们自带 `InitOperation("FACTION_REVOLUTION")`。
    /// </summary>
    internal static class RevolutionaryInfluence
    {
        /// <summary>设计稿：革命军声望「高于 20」才触发。</summary>
        internal const int MinReputation = 20;

        /// <summary>告知的是「三天内」的事件。</summary>
        internal const int DaysAhead = 3;

        private const string DayKey = "dsp_rev_influence_day";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkRevolutionaryInfluence);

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

        // ---------------------------------------------------------------- 交易成交那一刻
        /// <summary>
        /// 挂 `StoreClient.CompleteBusiness()` 而不是 `PlayerStore.DismissCurrentClient()`：
        ///   · 前者是**成交动作本身**（买卖/物物交换成功时由原版调用，见 NegociationUIManager /
        ///     PlayerStore.AcceptBarter），`__instance` 就是要判定的那个客户，不用再去摸
        ///     `currentClientInstance`；
        ///   · 后者在客户离开时才有，且中间任何一步 return 都会让我们漏判（玩家反馈
        ///     「20 好感、交易过，但什么都没发生」的排查点就在这里）。
        /// </summary>
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.CompleteBusiness))]
        internal static class BusinessCompletePatch
        {
            private static void Postfix(StoreClient __instance)
            {
                Relay(__instance);
            }
        }

        /// <summary>
        /// **普通卖货的唯一成交点**：`PlayerStore.SellItem(GameItem)`（PlayerStore.cs:2725-2766）。
        ///
        /// 2026-11-18 玩家「混沌跑男」报：「卖完东西日历上没发生什么」——根因就是我们原来只挂了
        /// `CompleteBusiness`，而玩家卖货这条路根本不调它（见类顶部的反编译清单）。
        /// 这里补上真正的入口：`currentClientInstance.GetClientBlueprint()` 就是要判定的那个客户。
        /// </summary>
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
                    if (bp == null) return;
                    Relay(bp);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 革命军的影响：卖货后判定失败 " + e.Message);
                }
            }
        }

        private static void Relay(StoreClient client)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (!IsOdin(client)) return;

                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                if (today < 0) return;
                if (ModData.GetInt(DayKey, 0) == today) return;   // 一天只给一次

                int rep = StoreReputation.GetRevReputation();
                // owner 设计稿 v6（2026-11-11）：「如果革命军声望**高于** 20」——不是「达到」，
                // 所以 20 本身不触发，21 起才触发。
                if (rep <= MinReputation)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：革命军声望 " + rep + " <= " + MinReputation
                              + "，奥丁什么都不说（描述写的是「高于 " + MinReputation + "」）");
                    return;
                }

                var mgr = StoreStation.Instance != null ? StoreStation.Instance.storeEventManager : null;
                if (mgr == null) return;

                // 设计稿 v5：在奥丁交易结束时**额外创建一个**革命军事件（三天后），
                // 不是揭示已经排好的那种。四个原版工厂里挑一个当前不在冷却的。
                var ev = CreateRevolutionEvent(mgr);
                bool created = ev != null;
                if (created)
                {
                    try { mgr.QueueFuturEvent(ev, DaysAhead, true); }   // IsKnown=true：日历上会画出来
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 革命军的影响：排事件失败 " + e.Message);
                        return;
                    }
                }
                else
                {
                    // 四个都在冷却（罕见）→ 退回到「揭示已排事件」，保证特质不至于什么都给不了
                    ev = FindScheduledRevolutionEvent(mgr);
                    if (ev == null)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：四个行动全在冷却，且没有已排的革命军事件");
                        return;
                    }
                    try { ev.IsKnown = true; }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 革命军的影响：标记事件可见失败 " + e.Message);
                        return;
                    }
                }

                ModData.SetInt(DayKey, today);

                string eventName = "";
                try { eventName = ev.GetDisplayName(); } catch { }
                if (string.IsNullOrEmpty(eventName)) eventName = ev.newsName ?? "?";

                GiveSlip(eventName);

                DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：奥丁" + (created ? "新建并透露" : "透露已排的")
                          + "事件「" + eventName + "」（代号 " + (ev.identifier ?? "?")
                          + "，革命军声望 " + rep + "，第 " + (today + DaysAhead) + " 天）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 革命军的影响：失败 " + e.Message);
            }
        }

        /// <summary>
        /// 该行动在当前的革命军力量下原版允许吗（照抄 `HandleRevolution` 的门槛）。
        /// </summary>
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

        /// <summary>原版四个革命军行动工厂（OperationListRev.cs）。</summary>
        private static readonly string[] RevEventIds =
        {
            "rev_mobilization_secret",
            "rev_mobilization",
            "rev_raid_upper_level",
            "raid_security",
        };

        /// <summary>
        /// 造一个革命军事件（设计稿 v5 的「额外创建一个」）。
        /// 只挑当前**不在冷却**的：`StoreEventManager.QueueFuturEvent` 会顺手 ApplyCooldown，
        /// 同一场行动连排两次日历会叠条目，所以先用 IsEventOnCooldown 过滤。
        /// 全部在冷却时返回 null，由调用方退回「揭示已排事件」。
        /// </summary>
        private static StoreEvent CreateRevolutionEvent(StoreEventManager mgr)
        {
            try
            {
                var station = StoreStation.Instance;
                var opMgr = station != null ? station.storeOperationManager : null;

                // 原版口径（`StoreOperationManager.HandleRevolution`，反编译 StoreOperationManager.cs:100-130）：
                //   ① `CanFactionQueueOperation("FACTION_REVOLUTION")` —— 已经有革命军行动在跑或在排，就不再排；
                //   ② 每个行动有革命军力量（revPower）门槛：
                //        rev_mobilization_secret ≤ 25 / rev_raid_upper_level ≥ 15 /
                //        raid_security ≥ 25 / rev_mobilization ≥ 50。
                // 以前我们只过滤了「冷却」，等于绕过了这两条 —— 玩家反馈（2026-12-11）：
                // 「给奥丁打电话以后日历打不开、读档后 UI 错位」。虽然日历那事另有诈（见 CalendarGuard），
                // 但排进一条原版根本不该出现的行动本身就是错的，先按原版口径收紧。
                if (opMgr != null && !opMgr.CanFactionQueueOperation(StoreReputation.FACTION_REVOLUTION))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：已经有一条革命军行动在排/在跑，改为只透露那条");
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
                {
                    int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：新建革命军行动 " + pick
                              + "（第 " + (today + DaysAhead) + " 天）");
                }
                return ev;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 革命军的影响：造事件失败 " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 在「已排但还没发生」的事件里找一条革命军的、且在 DaysAhead 天之内的。
        /// `futurEvents` 与 `futurEventsDay`（剩余天数）是两条平行 list（StoreEventManager.cs:23/26）。
        /// </summary>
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
                    if (days[i] < 0 || days[i] > DaysAhead) continue;
                    if (!IsRevolutionEvent(ev)) continue;
                    if (ev.IsKnown) continue;      // 已经知道了就不用再告知
                    return ev;
                }
                return null;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 革命军的影响：查找已排事件失败 " + e.Message);
                return null;
            }
        }

        /// <summary>是不是革命军的事件（派系字段优先，退化时按 identifier 里带 rev 判）。</summary>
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

        /// <summary>把情报写成纸条塞进店里的物品栏（塞不下就放柜台，都失败就只排事件）。</summary>
        private static void GiveSlip(string eventName)
        {
            try
            {
                var slip = PreBuiltItemHelper.CreatePaperWithText(
                    Txt.Fmt("dsp_revolutionary_influence_slip_body", eventName),
                    Txt.Get("dsp_revolutionary_influence_slip_title"));
                if (slip == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 革命军的影响：纸条没造出来");
                    return;
                }

                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null && GraphUtils.TryAcceptAll(inv, slip) == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：情报纸条已放进物品栏");
                    return;
                }

                var store = PlayerStore.Instance;
                if (store != null && store.TryAddDirectSellingItemToTable(slip, true))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：情报纸条已放上柜台");
                    return;
                }

                DiagSwitch.Warn(Plugin.LogTag + " 革命军的影响：纸条没地方放（物品栏和柜台都满）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 革命军的影响：发纸条失败 " + e.Message);
            }
        }
    }
}
