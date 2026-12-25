using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 粗心的导师（1 点，负面）：导师忘了给你买报纸。
    ///
    /// 效果（按设计稿）：
    ///   · 你**不会收到报纸**；
    ///   · 事件仍然照常生效，但**不在日历/报纸里显示** —— 原版就是这个开关：
    ///     `StoreEvent.isHiddenFromNewsPaper`，`NewsUIManager.PopulateUI()`（NewsUIManager.cs:113）
    ///     会 `activeEvents.RemoveAll(e =&gt; e.isHiddenFromNewsPaper)` 把它们滤掉；
    ///     原版 `EventListInnate` 那些隐藏事件也是这么标的。
    ///   · 夜间服务里可以「订购报纸」来移除这个特质（沿用 鼠患/仇家 那套：`StartingPerk.RemovePerk`）。
    ///
    /// 「收不到报纸」的实现：原版每天的报纸走 `EmporiumEntry.AddStartingItem()`（EmporiumEntry.cs:1113-1119）
    /// 那条链路里的 devMode 分支之外，其余投递发生在读档/开局流程里；这里对 `MiscItemDirectory`
    /// 造出来的 newspaper 做**投递端**拦截不现实，所以拦「柜台投递报纸」这件事：
    /// `PlayerStore.AddDirectSellingItemToTable` 的 Prefix 里把 identifier == "newspaper" 的投递丢掉
    /// （`NewspaperDeliveryPatch`，只拦这一条，不动别的报纸来源）。
    /// </summary>
    internal static class CarelessTutor
    {
        internal const string ServiceId = "DSP_NEWSPAPER_SUBSCRIPTION";
        internal const int ServiceCost = 200;   // 一次买断价（同仇家「专业人士」的模式，不是按天收费）

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkCarelessTutor);

        /// <summary>事件不进日历/报纸：所有新建的 StoreEvent 都打上隐藏标记。</summary>
        [HarmonyPatch(typeof(StoreEvent), MethodType.Constructor)]
        internal static class HideEventPatch
        {
            private static void Postfix(StoreEvent __instance)
            {
                try
                {
                    if (Active && __instance != null) __instance.isHiddenFromNewsPaper = true;
                }
                catch { }
            }
        }

        /// <summary>
        /// 「不在日历中显示」的正主：原版日历（AdvCalendarUIManager:141 → StoreEventManager.GetActiveEventOnDay
        /// / GetFuturEventOnDay，StoreEventManager.cs:572 / :584）只认 `StartingPerk.IsUnsubscribed()` 这个开关
        /// （原版「未订阅」特质）；`isHiddenFromNewsPaper` 只有报纸界面（NewsUIManager.cs:113）读，
        /// 所以光给事件打那个标记，日历照样显示（2026-11-20 玩家报「第 2 天日历仍显示日用品过剩」）。
        /// 这里让 IsUnsubscribed 在本特质激活时也返回 true：
        ///   · 日历：非 INNATE 事件（日用品过剩这类 NORMALE）不再显示，INNATE（房租/房贷/卡特尔）照常；
        ///   · 报纸投递：StoreShutterButton.cs:111 的 `!IsUnsubscribed()` 也会挡住，和 NoNewspaperPatch 一致。
        /// 反编译核实：原版 IsUnsubscribed 全工程只被这 3 处消费，没有别的副作用。
        /// </summary>
        [HarmonyPatch(typeof(StartingPerk), nameof(StartingPerk.IsUnsubscribed))]
        internal static class HideFromCalendarPatch
        {
            private static void Postfix(ref bool __result)
            {
                try { if (Active) __result = true; } catch { }
            }
        }

        /// <summary>夜间服务：订购报纸（花钱把特质移除，顺带给你几份报纸）。</summary>
        internal static void EnsureService()
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return;
                if (!Active)
                {
                    // 2026-12-25 审计：特质被摘（保护性失忆 / 心灵重编程器）后，这一行还留在
                    // 存档的 storeService 里、勾着的话原版每晚照扣 200（而 HandleSubscription
                    // 开头 !Active 直接 return，什么都不做）→ 收掉。
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var old = services[i];
                        if (old == null || old.id != ServiceId) continue;
                        try { services.RemoveAt(i); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 粗心的导师：特质已不在，收掉「订购报纸」夜间服务行");
                    }
                    return;
                }
                foreach (var s in services)
                {
                    if (s == null || s.id != ServiceId) continue;
                    // 老存档里已经挂过这行服务（可能还是旧价 60）：把价格钉到当前口径，
                    // 和鼠患「捕鼠人」/ 仇家「专业人士」的做法一致，否则改名改价对老档不生效。
                    if (s.cost != ServiceCost)
                    {
                        int old = s.cost;
                        s.cost = ServiceCost;
                        DiagSwitch.Log(Plugin.LogTag + " 粗心的导师：订购报纸价格 " + old + " → " + ServiceCost);
                    }
                    return;
                }
                if (services.Count == 0) return;
                services.Add(new StoreService
                {
                    id = ServiceId,
                    displayName = Txt.Get("dsp_service_newspaper_subscription"),
                    cost = ServiceCost,
                    unlocked = true,
                    isUsing = false,
                    isMandatory = false,
                    tooltip = "",
                });
                DiagSwitch.Log(Plugin.LogTag + " 粗心的导师：夜间服务挂上「订购报纸」（" + ServiceCost + " 信用点，订了就移除本特质）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 粗心的导师：挂服务失败 " + e.Message);
            }
        }

        /// <summary>每晚结算：买了「订购报纸」就把特质移除并补几份报纸。</summary>
        internal static void HandleSubscription()
        {
            if (!Active) return;
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return;
                StoreService svc = null;
                foreach (var s in services)
                {
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }
                if (svc == null || !svc.isUsing) return;

                // 费用已由原版 EndNight 循环收过，这里只负责"干活"——一次买断，买完把服务摘掉
                try { StartingPerk.RemovePerk(StartingOptions.PerkCarelessTutor); } catch { }
                svc.isUsing = false;
                services.Remove(svc);
                DiagSwitch.Log(Plugin.LogTag + " 粗心的导师：已订购报纸（一次买断 " + ServiceCost + " 信用点），特质移除");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 粗心的导师：订购结算失败 " + e.Message);
            }
        }

        /// <summary>
        /// 「不会收到报纸」的正主找到了：日报是在 **开卷帘门** 时投递的 ——
        /// `StoreShutterButton.OnShutterDoorOpenMorning()`（StoreShutterButton.cs:108-123）里
        /// `PlayerStore.Instance.AddDirectSellingItemToTable("newspaper", isOwend: true)`；
        /// 前面的 `isNewspaperUnlocked`（第 8 天解锁）与 `StartingPerk.IsUnsubscribed()` 就是原版门控。
        /// 所以我们只拦这一条投递：特质开着时丢掉 identifier == "newspaper" 的柜台投递，
        /// 别的商品照旧。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.AddDirectSellingItemToTable),
            new[] { typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class NoNewspaperPatch
        {
            private static bool Prefix(string identifier)
            {
                try
                {
                    if (!Active) return true;
                    if (identifier == "newspaper")
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 粗心的导师：今天的报纸没送到（拦下柜台投递）");
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                try
                {
                    EnsureService();
                    HandleSubscription();   // 兜一层：夜间服务若在 EndNight 之前被重置，第二天开店也能结算
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            private static void Postfix()
            {
                try { HandleSubscription(); }
                catch { }
            }
        }
    }
}
