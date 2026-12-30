using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>消息灵通（-1，绿）：你可以得知次日的事件。</summary>
    internal static class ForeKnowledge
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkForeKnowledge);

        /// <summary>本回合已经写过夜间报告了吗（同一天只写一次，避免两个触发点重复）。</summary>
        private static int _loggedDay = -1;

        /// <summary>「自带 IsKnown 的预告类事件」最多往前看几天（事件扩展的预告纸条能给到好几天后）。</summary>
        private const int KnownHorizon = 7;

        /// <summary>跨局复位：新开局 dayCounter 归位，别让上一局记过的天号误拦这一局的夜报。</summary>
        internal static void ResetSession() { _loggedDay = -1; }

        /// <summary>
        /// 入睡时把「明天开始的事件」写进夜间报告。
        /// 原版 StoreEventManager.futurEventsDay 是倒计时，每个 StartDay 先 -1，再激活 &lt;=0 的；
        /// 所以此刻 ==1 的事件就是明天开局会激活的那批。夜间报告在次日开局界面显示。
        /// </summary>
        internal static void OnSleep()
        {
            if (!Active) return;
            try
            {
                // 同一天只写一次：OnGoingSleepLate 与 StoreEventManager.OnDayEnd 两个触发点都可能抢到
                int dayNow = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                if (dayNow >= 0 && dayNow == _loggedDay) return;
                _loggedDay = dayNow;
                var store = PlayerStore.Instance;
                var mgr = StoreStation.Instance?.storeEventManager;
                if (store == null || mgr == null) return;

                // owner 反馈：
                //   ① 只报 days == 1 太窄，价格类事件（negociationDatas）从来没被提醒过；
                //   ② 只写"明天"会造成"看到报告时事件已经发生"的误会。
                // 所以现在把**已排期事件**都列出来，带倒计时，并给价格事件加标记。
                //
                // 2026-11-14 owner 定稿（玩家「loulau」报「消息灵通把和价格无关的事件也算进去了」）：
                // **只报 price 事件（negociationDatas 非空）**，非价格的（cruiseShipDocked 之类纯剧情/加顾客的）
                // 一律不列。选 A 方案。
                //
                // 2026-11-13 重构（owner「让事件正常抽取但是迟一天执行 / 抽原版的也按这个机制」）：
                // 原版普通事件 / 彩票 / 证物库 / 事件扩展的独立事件，都靠 `DelayActivationPatch`
                // 把「当天现抽」改成「先排队、明天执行」，于是它们都会出现在 futurEvents 里——
                // 这里只读队列就够了，不再需要夜间预抽 + 次日跳抽那一套（已删）。

                var names = new List<string>();
                // #108 去重索引：与 `ordered` 一一对应（同下标 = 同一个事件），存的是「不含倒计时的键」
                var keys = new List<string>();
                var future = mgr.futurEvents;
                var days = mgr.futurEventsDay;
                if (future != null && days != null)
                {
                    int n = Mathf.Min(future.Count, days.Count);
                    var ordered = new List<KeyValuePair<int, string>>();
                    for (int i = 0; i < n; i++)
                    {
                        var e = future[i];
                        if (e == null) continue;
                        int d = days[i];

                        // 玩家反馈「昨天啥提示都没有，今天已经有涨价事件了」：只报 d==2 太窄，
                        // d==1 的那批（明天一开局就生效）反而被滤掉了。现在把 d<=2 都报，
                        // 并在条目里标出倒计时，避免二次误解。
                        //
                        // ⚠ 2026-11-13 玩家「卡卡西icc」报「消息灵通没办法预知事件扩展的事件」——
                        // 事件扩展（空间站事件拓展 3833966506）的「预告纸条」走
                        // `QueueFuturEvent(ev, delay, IsKnown: true)`（NativeExtras.cs:190），delay 常常 >2 天，
                        // 被这里的 d<=2 过滤掉了。**自带 IsKnown 的事件本来就是「提前告知」的设定**，
                        // 所以对它们放宽到 KnownHorizon 天（按真实倒计时显示）。
                        bool known = false;
                        try { known = e.IsKnown; } catch { }
                        if (known)
                        {
                            if (d < 1 || d > KnownHorizon) continue;
                        }
                        else if (d < 1 || d > 2) continue;

                        bool price = e.negociationDatas != null && e.negociationDatas.Count > 0;
                        // owner 2026-11-14 定稿：只报和价格有关的事件，非价格的不列。
                        if (!price) continue;

                        // 价格变动事件常常没有 displayName/newsName（未公布），
                        // 以前这里直接 continue 掉 —— 这就是"价格变动的事件没有提醒"的真正原因。
                        string name = !string.IsNullOrEmpty(e.displayName) ? e.displayName
                                    : !string.IsNullOrEmpty(e.newsName) ? e.newsName
                                    : price ? Txt.Get("dsp_foreknowledge_price_name")
                                    : e.identifier;
                        if (string.IsNullOrEmpty(name)) continue;

                        string when = Txt.Get("dsp_foreknowledge_when_tomorrow") + (d > 1 ? "（" + d + " 天后）" : "");

                        // 价格事件把具体涨跌念出来（原版 GetEventPriceEffect 的格式：+30% 矿石\n-15% 废金属）
                        string detail = "";
                        if (price)
                        {
                            try
                            {
                                detail = (e.GetEventPriceEffect() ?? "").Replace("\n", "、").Trim();
                                while (detail.EndsWith("、")) detail = detail.Substring(0, detail.Length - 1);
                            }
                            catch { detail = ""; }
                        }

                        string entry = name + "（" + when
                                     + (price ? "·" + Txt.Get("dsp_foreknowledge_price_tag")
                                                + (detail.Length > 0 ? "：" + detail : "") : "")
                                     + "）";
                        // ⚠ 2026-12-03 #108（工坊玩家 Szara：「Some situations cause the Well Informed
                        //   Scheduled Events to show twice」）：
                        //   以前去重键是 `entry` 本身，而 `entry` 里**带了倒计时 `d`**（「明天」/「N 天后」）。
                        //   同一个事件在 `futurEvents` / `futurEventsDay` 里以不同 `d` 入队两次
                        //   （例如事件扩展的预告纸条 + 原版排期各塞了一份），两个字符串就不一样
                        //   ⇒ `Contains` 认不出 ⇒ 夜里报两遍。
                        //
                        //   改成用「**不含 d 的事件主键**」去重：identifier（没有就退化成 name）+ 价格明细。
                        //   同一个键只保留**倒计时最小**的那一条（最早的排期才是玩家该看到的）。
                        string key = (!string.IsNullOrEmpty(e.identifier) ? e.identifier : name)
                                     + "|" + detail;

                        int dupAt = keys.IndexOf(key);
                        if (dupAt >= 0)
                        {
                            // 同一事件已在表里：只在「这次的排期更早」时替换成更早的那条
                            if (d < ordered[dupAt].Key)
                            {
                                ordered[dupAt] = new KeyValuePair<int, string>(d, entry);
                            }
                            continue;
                        }
                        keys.Add(key);
                        ordered.Add(new KeyValuePair<int, string>(d, entry));
                    }
                    // 按天数排序（最近的排前面）
                    ordered.Sort(delegate (KeyValuePair<int, string> a, KeyValuePair<int, string> b) { return a.Key.CompareTo(b.Key); });
                    names.Clear();
                    foreach (var kv in ordered) names.Add(kv.Value);
                }

                // 所有「当天现抽」的事件都由 DelayActivationPatch 统一延迟到明天并标已知，
                // 所以这里只需要读队列（futurEvents）就能覆盖原版 + 事件扩展的全部可预知事件。
                LogEventDiagnostic(mgr);

                if (names.Count == 0)
                {
                    store.AddNightLog(Txt.Get("dsp_foreknowledge_none"));
                    DiagSwitch.Log(Plugin.LogTag + " 消息灵通：明天没有排期事件");
                    return;
                }
                string list = string.Join("、", names);
                store.AddNightLog(Txt.Get("dsp_foreknowledge_log").Replace("X", list));
                DiagSwitch.Log(Plugin.LogTag + " 消息灵通：明天的事件 " + list);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 消息灵通：读取次日事件失败 " + e.Message);
            }
        }

        /// <summary>
        /// 事件诊断：一行日志说清「现在在跑什么、队列里排了什么、彩票解锁没有」。
        /// 玩家反馈「原版事件也不触发」时，这一行能直接分辨是
        /// ① 游戏/别的 mod 根本没生成事件，还是 ② 生成了但消息灵通没读到。
        /// </summary>
        private static void LogEventDiagnostic(StoreEventManager mgr)
        {
            try
            {
                if (mgr == null) return;

                var actives = new List<string>();
                var running = mgr.GetActiveEvents();
                if (running != null)
                {
                    foreach (var e in running)
                    {
                        if (e == null) continue;
                        actives.Add((string.IsNullOrEmpty(e.identifier) ? "?" : e.identifier)
                                    + (e.IsKnown ? "" : "(未公开)"));
                    }
                }

                var future = new List<string>();
                if (mgr.futurEvents != null && mgr.futurEventsDay != null)
                {
                    int n = Mathf.Min(mgr.futurEvents.Count, mgr.futurEventsDay.Count);
                    for (int i = 0; i < n; i++)
                    {
                        var e = mgr.futurEvents[i];
                        if (e == null) continue;
                        future.Add((string.IsNullOrEmpty(e.identifier) ? "?" : e.identifier)
                                   + ":" + mgr.futurEventsDay[i]);
                    }
                }

                bool lottery = false;
                try { lottery = LotteryHelper.IsLotteryUnlocked(); } catch { }

                int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                DiagSwitch.Log(Plugin.LogTag + " 事件诊断：第 " + day + " 天 进行中=[" + string.Join(", ", actives.ToArray())
                          + "] 队列=[" + string.Join(", ", future.ToArray())
                          + "] 彩票解锁=" + lottery + " 事件数=" + mgr.GetEventCounter());
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 事件诊断失败 " + e.Message);
            }
        }

        /// <summary>
        /// 消息灵通：日程面板（第 N 天那一排）把事件**提前一天**显示出来。
        ///
        /// 反编译核实（_dump\game\_global）：
        ///   · `AdvCalendarUIManager.OpenUI()` → 每一列调
        ///     `storeEventManager.GetActiveEventOnDay(day)`，默认参数 excludeUnknown = true，
        ///     所以 `IsKnown == false` 的事件（价格变动/短缺这类未公布事件）**根本不会进面板** ——
        ///     这正是「怎么价格变动的事件没有提醒」的原因。
        ///   · 面板每格由 `CalendarEventElement.SetEvent()` 画，形状按
        ///     `GetEventDayType(storeEvent, dayNumber)` 取（FirstDay = 开花头、middle = 中间、LastDay = 收尾），
        ///     `startDay` 是 `QueueFuturEvent` 时算好的真实开局日。
        ///
        /// 所以这里只做一件事：**把本来看不到的事件补进它自己那一天**
        /// （不看 IsKnown），日期绝不提前 —— 之前是"提前一天显示"，玩家反馈
        /// 连交租日都提前一天亮，但房东并没有来（事件其实没发生）。
        /// 事件仍然按它真实的 startDay..endDay 落格，所以原版的画法就是对的，
        /// 不需要再改 CalendarEventElement。
        /// </summary>
        /// <summary>
        /// 补充触发点：有些日程（尤其价格类）是在 `StoreEventManager.OnDayEnd` 里才排进 futurEvents 的，
        /// 只在 OnGoingSleepLate 读一次会漏。这里日结完再跑一遍（OnSleep 内部同日只写一次）。
        /// </summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.OnDayEnd))]
        internal static class OnDayEndPatch
        {
            private static void Postfix()
            {
                try { OnSleep(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 消息灵通：日结后补报失败 " + e.Message); }
            }
        }
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.GetActiveEventOnDay))]
        internal static class GetActiveEventOnDayPatch
        {
            private static void Postfix(int day, ref List<StoreEvent> __result)
            {
                if (!Active) return;
                try
                {
                    if (__result == null) __result = new List<StoreEvent>();
                    var station = StoreStation.Instance;
                    var mgr = station?.storeEventManager;
                    if (mgr == null || mgr.futurEvents == null || mgr.futurEventsDay == null) return;

                    // 读档/开局瞬间 dayCounter 还没就位时不要碰日历（反馈 Behold the Robes：加载时日历乱掉）
                    int today = station.dayCounter;
                    if (today < 1) return;
                    if (PlayerStore.Instance == null) return;

                    // ⚠ owner 2026-11-12：「第三天就看到第六天的事件了」——
                    // 这里**只补到今天（+ 装了「消息灵通」时补到明天）**，绝不把几天后的未公布事件提前亮出来。
                    // 以前是 today-7 ~ today+21 全补，等于把未来一整周的事件都剧透给所有玩家，
                    // 既让「消息灵通」失去意义，也把事件惊喜抹掉了。
                    int horizon = Active ? today + 1 : today;
                    if (day < today || day > horizon) return;

                    int count = Mathf.Min(mgr.futurEvents.Count, mgr.futurEventsDay.Count);
                    for (int i = 0; i < count; i++)
                    {
                        var storeEvent = mgr.futurEvents[i];
                        if (storeEvent == null) continue;
                        if (storeEvent.eventType == StoreEvent.EventType.COSMETIC) continue;

                        // ⚠ 2026-11-21 修（玩家 Jason Q 报「消息灵通 + 粗心的导师：明天事件在日历显示、
                        // 到第二天又消失了」）：粗心的导师把 `StartingPerk.IsUnsubscribed()` 强制为 true，
                        // 原版 `GetActiveEventOnDay`（StoreEventManager.cs:572）据此把非 INNATE 事件从日历滤掉；
                        // 但这里补预览时没查这个开关 → 同一条事件昨天（预览）亮着、今天（真实）被藏。
                        // 补上原版同款过滤：粗心导师激活时，非 INNATE 事件连预览也不补，日历口径一致。
                        // （消息灵通的夜间报告是另一条通道，不受此影响，预告能力不丢。）
                        if (StartingPerk.IsUnsubscribed() && storeEvent.eventType != StoreEvent.EventType.INNATE) continue;

                        int offset = mgr.futurEventsDay[i];
                        // 0 = 今天正在跑的（当日开始的事件），也要补：原版 excludeUnknown 会把未公布的价格事件
                        // 在「今天」这一列也滤掉，玩家就会觉得「明明发生了却没提醒」。负数是已过期的，跳过。
                        if (offset < 0) continue;

                        int startDay = today + offset;
                        int endDay = startDay + Mathf.Max(1, storeEvent.totalDuration) - 1;

                        // 只补「这一天真的是这个事件的日子」，不再往前挪一天
                        if (day < startDay || day > endDay) continue;
                        if (__result.Contains(storeEvent)) continue;
                        __result.Add(storeEvent);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 消息灵通：日程面板补预览失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 让「当天现抽、当场激活」的事件**迟一天执行**（owner 2026-11-13：「让事件正常抽取但是迟一天执行」
        /// + 「抽原版的也按这个机制」）。
        ///
        /// 原版普通事件（`HandleNewEventNormale`）、彩票（`HandleLotteryEvent`）、证物库失窃、装饰事件，
        /// 以及事件扩展（空间站事件拓展 3833966506）的独立事件，都是 `OnDayStart` 当天现抽、当场
        /// `ActivateEvent(ev)` —— 昨晚夜报写好的那一刻它们还不存在，提前一晚预知在原理上做不到。
        /// 但只要把它们改成「抽完先进队列、明天再执行」，就会在队列里躺一整天，当晚夜报就能读到、写进「明天」。
        ///
        /// 做法：拦 `StoreEventManager.ActivateEvent` 的 Prefix ——
        ///   · `force == true`（新闻/调试这类强制的）→ 放行，不动；
        ///   · 队列到期被 drain 的那次（`HandleFuturEvent` 里事件此刻还挂在 futurEvents 里）→ 放行，防止无限推迟；
        ///   · 其余（当天现抽）→ `QueueFuturEvent(ev.CreateAndAddSlip(1), 1, true)` 改明天执行 + 标已知 + 给一张情报纸条，
        ///     返回 false。
        ///
        /// 所以**替代**了原来的「夜间预抽 + 次日跳过原版抽签 + 彩票/证物库手工补」那一整套（PreRollTomorrow /
        /// SkipVanillaRollPatch / AddGuaranteedTomorrow 已删）：现在所有当天抽的事件都统一走这一条延迟。
        /// </summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.ActivateEvent))]
        internal static class DelayActivationPatch
        {
            /// <summary>当前已排队的事件里，有没有同一个（按引用或 identifier）。</summary>
            private static bool AlreadyQueued(StoreEventManager mgr, StoreEvent ev)
            {
                try
                {
                    if (mgr == null || mgr.futurEvents == null || ev == null) return false;
                    string id = ev.identifier;
                    for (int i = 0; i < mgr.futurEvents.Count; i++)
                    {
                        var q = mgr.futurEvents[i];
                        if (q == null) continue;
                        if (ReferenceEquals(q, ev)) return true;
                        if (!string.IsNullOrEmpty(id) && q.identifier == id) return true;
                    }
                }
                catch { }
                return false;
            }

            /// <summary>这个事件是不是已经在跑（按引用或 identifier）。</summary>
            private static bool AlreadyActive(StoreEventManager mgr, StoreEvent ev)
            {
                try
                {
                    if (mgr == null || ev == null) return false;
                    var actives = mgr.GetActiveEvents();
                    if (actives == null) return false;
                    string id = ev.identifier;
                    for (int i = 0; i < actives.Count; i++)
                    {
                        var a = actives[i];
                        if (a == null) continue;
                        if (ReferenceEquals(a, ev)) return true;
                        if (!string.IsNullOrEmpty(id) && a.identifier == id) return true;
                    }
                }
                catch { }
                return false;
            }

            private static bool Prefix(StoreEventManager __instance, StoreEvent storeEvent, bool force)
            {
                if (!Active) return true;
                if (storeEvent == null || __instance == null) return true;
                if (force) return true;   // 强制激活（新闻 / 调试）不延迟
                try
                {
                    // ⚠ 2026-11-14 玩家「GER-Tirpitz」报：消息灵通「一天弹四十个纸条、都与价格波动无关、
                    //   还影响报纸内容」。根因有两层：
                    //   ① **只该延迟「当天现抽」的随机事件**（NORMALE / THREAT）。`INNATE` 是**排期事件**
                    //      （交租日 / 房贷还款 / 卡特尔来访 —— `AdvCalendarUIManager:163/181/203` 在日历刷新时
                    //      反复 `ActivateEvent`），把它们也推迟一天，等于把交租日/还款日挪走；而且日历每重绘
                    //      一次就再来一遍 → 纸条刷屏。
                    //   ② `StoreEvent.CreateAndAddSlip(timer)` 不是「返回一张纸条」，它是
                    //      **`PlayerStore.AddDirectSellingItemToTable(CreateSlip(timer))` + `return this`**
                    //      （`StoreEvent.cs`）——每调用一次就**往柜台塞一张实体纸条**。
                    //      同一个事件被反复激活时，我们就反复塞纸条。
                    //   所以现在：① 只延迟 NORMALE/THREAT；② 排队里已有同 identifier（不只是同一实例）
                    //   → 放行；③ 已经在跑（原版会走 `ExtendActiveEvent` 延长期限）→ 放行，绝不再塞第二张。
                    if (storeEvent.eventType != StoreEvent.EventType.NORMALE
                        && storeEvent.eventType != StoreEvent.EventType.THREAT)
                    {
                        return true;
                    }
                    if (AlreadyQueued(__instance, storeEvent)) return true;
                    if (AlreadyActive(__instance, storeEvent)) return true;

                    // 队列到期 drain：此刻它还挂在 futurEvents 里（HandleFuturEvent 先 Activate 再 Remove）
                    if (__instance.futurEvents != null && __instance.futurEvents.Contains(storeEvent)) return true;

                    // 情报纸条 timer=1：今天这张纸写「明天开始」，今晚 -1 后变成「今天开始」，事件当天才显示正确
                    StoreEvent withSlip = storeEvent;
                    try { withSlip = storeEvent.CreateAndAddSlip(1); } catch { }
                    __instance.QueueFuturEvent(withSlip, 1, true);

                    string id = storeEvent.identifier ?? "?";
                    DiagSwitch.Log(Plugin.LogTag + " 消息灵通：事件「" + id + "」改为明天执行（今晚夜报可预知）");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 消息灵通：延迟事件执行失败，按原样今天执行 " + e.Message);
                    return true;
                }
            }
        }

    }

    /// <summary>
    /// 羊群效应（0，中性；代码里沿用旧名 Speculator）：事件带来的每条价格修正**幅度固定增强 10 个百分点**
    /// （不是 ×1.05，也不是原来的 ×1.5）。
    /// `NegociationData.value` 是含符号的百分比整数（-20% 表示压价 20 个百分点）：
    ///   · 正向修正 +10（+20 → +30，涨价更涨）；
    ///   · 负向修正 -10（-20 → -30，降价更降）—— **不能**对负数也 +10，否则降价被削弱甚至翻成正数
    ///     （owner 2026-12-30 报：「羊群效应 +10% 怎么把负的也变成 +10% 了」；旧实现 -20 → -10，
    ///     叠迟滞市场首日减半时 -15 → -7 → +3 直接变涨）；
    ///   · value == 0 的条目本来就不是「价格修正」（原版事件也不产生 0 值条目），保持 0。
    /// 与迟滞市场的联动见 `LaggingMarket.Restore`（那里按 halved±10 / full±10 的口径还原，
    /// 并兼容旧口径的 halved+10 / full+10 存档）。
    /// </summary>
    internal static class Speculator
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSpeculator);

        /// <summary>每条价格修正幅度增加的百分点数（按原符号放大）。</summary>
        internal const int StepPercent = 10;

        /// <summary>把一条价格修正的幅度增加 step 个百分点：正数 +step、负数 -step；0 保持 0。</summary>
        internal static int AddStep(int value)
        {
            return AddStep(value, StepPercent);
        }

        /// <summary>按指定步长放大（旧档兼容/迟滞市场还原会传旧步长 5 或当前步长）。</summary>
        internal static int AddStep(int value, int step)
        {
            if (value == 0) return 0;
            return value > 0 ? value + step : value - step;
        }

        /// <summary>已经放大过的事件实例（同一实例只放大一次，防止重复激活越翻越大）。</summary>
        private static readonly HashSet<StoreEvent> _scaled = new HashSet<StoreEvent>();

        internal static void ResetSession()
        {
            _scaled.Clear();
        }

        /// <summary>局中获得羊群效应时，对当前还在跑、且从未加过 +10 的事件补一次（幂等靠 _scaled）。</summary>
        internal static void ApplyLateScale(string reason)
        {
            try
            {
                var mgr = StoreStation.Instance != null ? StoreStation.Instance.storeEventManager : null;
                var events = mgr != null ? mgr.GetActiveEvents() : null;
                if (events == null) return;
                int n = 0;
                foreach (var ev in events)
                {
                    if (ev == null || !_scaled.Add(ev)) continue;
                    var datas = ev.negociationDatas;
                    if (datas == null || datas.Count == 0) continue;
                    for (int i = 0; i < datas.Count; i++)
                    {
                        var d = datas[i];
                        if (d == null || d.value == 0) continue;
                        d.value = AddStep(d.value);
                    }
                    n++;
                }
                if (n > 0)
                {
                    // 2026-12-21 复查 R2：周中才拿到羊群效应时，已贴事件特征的物品还是旧快照
                    // （成交价读 ItemFeature，展示价实时读 negociationDatas）→ 改完事件数值后必须重贴。
                    try { Trait34.ReattachStoreEventFeatures("羊群效应迟到"); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 羊群效应：迟到补 +" + StepPercent + " 个百分点 " + n + " 个在跑事件（" + reason + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 羊群效应：迟到补加失败 " + e.Message); }
        }

        /// <summary>
        /// 摘除回滚（心灵重编程器 / 保护性失忆）：把已经加到当前激活事件上的 10 个百分点收回。
        ///
        /// ⚠ 不能判 `Active`：调用时特质已经被移出 `startingPerks`，`Active == false`。
        /// ⚠ 不能按 `_scaled` 决定减谁：读档会 `ResetSession()` 清空 `_scaled`，但存档里的 active event
        ///   数值仍是「已经 +10 过」的；此刻只看 `_scaled` 会一条都不减。
        ///   所以按 `GetActiveEvents()` 逐条、对每条非 0 的 value 做 AddStep 的**逆运算**
        ///   （正数 -10、负数 +10；与 ActivateEventPatch / ApplyLateScale 的按符号放大互逆；0 保持 0）。
        /// </summary>
        internal static void RemoveStepFromActiveEvents(string reason)
        {
            try
            {
                var mgr = StoreStation.Instance != null ? StoreStation.Instance.storeEventManager : null;
                var events = mgr != null ? mgr.GetActiveEvents() : null;
                if (events == null) return;

                int n = 0;
                int changed = 0;
                for (int i = 0; i < events.Count; i++)
                {
                    var ev = events[i];
                    if (ev == null) continue;
                    var datas = ev.negociationDatas;
                    if (datas == null || datas.Count == 0) continue;

                    int evChanged = 0;
                    for (int j = 0; j < datas.Count; j++)
                    {
                        var d = datas[j];
                        if (d == null || d.value == 0) continue;   // 0 不是价格修正：没加过，也不该减
                        d.value = d.value > 0 ? d.value - StepPercent : d.value + StepPercent;
                        evChanged++;
                    }
                    if (evChanged > 0) { changed += evChanged; n++; }
                }

                // 清掉「已经放大过」的标记：以后若重新拿到羊群效应，ApplyLateScale 才会再给这些事件补 +10。
                // （上面已经把当前 active 的全部事件都减过；不按 _scaled 过滤，理由见方法头。）
                _scaled.Clear();

                if (changed > 0)
                {
                    // 数值变了，物品身上贴死的事件特征仍是旧快照 → 必须重贴（否则实价还带着 +10）。
                    try { Trait34.ReattachStoreEventFeatures(reason); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 羊群效应：" + reason + "，从 " + n + " 个在跑事件收回 "
                              + changed + " 条 +" + StepPercent + " 个百分点");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 羊群效应：摘除回滚失败 " + e.Message); }
        }

        /// <summary>
        /// 事件激活时把价格影响数值（NegociationData.value，单位是百分点、含符号）按符号放大 10。
        /// 该数值是事件价格修正的唯一来源（CommissaryData / GetEventPriceEffect 都实时读它），
        /// 所以这里加完后，结算与报纸显示会一起变。
        /// </summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.ActivateEvent))]
        internal static class ActivateEventPatch
        {
            // 2026-12-21 复查 R5：Trait34.ActivateEventPatch 的 Postfix（默认 Normal=400）要读改完后的
            // negociationDatas 重贴物品特征 —— 这里必须排在它前面（Priority.First=800 先执行）。
            [HarmonyPriority(Priority.First)]
            private static void Postfix(StoreEvent storeEvent)
            {
                if (!Active || storeEvent == null) return;
                try
                {
                    if (!_scaled.Add(storeEvent)) return;

                    var datas = storeEvent.negociationDatas;
                    if (datas == null || datas.Count == 0) return;

                    int changed = 0;
                    for (int i = 0; i < datas.Count; i++)
                    {
                        var data = datas[i];
                        if (data == null || data.value == 0) continue;   // 0 不是价格修正：不把「没修正」变成 +5%
                        data.value = AddStep(data.value);
                        changed++;
                    }
                    if (changed > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 羊群效应：" + storeEvent.identifier + " 的 " + changed
                                  + " 条价格影响各 +" + StepPercent + " 个百分点");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 羊群效应：给事件价格修正 +" + StepPercent + " 失败 " + e.Message);
                }
            }
        }
    }

    /// <summary>琳琅满目（-1，红）：顾客会更多提出偏门要求。</summary>
    internal static class PickyCustomers
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPickyCustomers);

        /// <summary>客人提出额外要求的概率（%）—— owner 定稿：总概率 20%。</summary>
        private const int ExtraDemandChance = 20;

        /// <summary>一条「额外要求」：能应用就返回描述，不适用返回 null。</summary>
        private delegate string Demand(StoreClient c);

        /// <summary>候选池。顺序无关，应用时随机打乱后取第一条「适用」的。</summary>
        private static readonly Demand[] Pool =
        {
            Variety, NoContraband, NoHazardWater, OnlyTreats,
            NoLuxury, BlacklistType, BlacklistId, NarrowToType,
            ChemGrade, SingleItemOnly, NoHaggle,
        };

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.PickClient))]
        internal static class PickClientPatch
        {
            private static void Postfix(ref StoreClient __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    if (!RNG.Roll(ExtraDemandChance)) return;
                    var client = __result;
                    var order = Shuffled();
                    foreach (var demand in order)
                    {
                        string desc = null;
                        try { desc = demand(client); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 琳琅满目：应用要求失败 " + e.Message); }
                        if (string.IsNullOrEmpty(desc)) continue;
                        DiagSwitch.Log(Plugin.LogTag + " 琳琅满目：" + client.identifier + " → " + desc);
                        return;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 琳琅满目：改顾客要求失败 " + e.Message);
                }
            }
        }

        private static Demand[] Shuffled()
        {
            var list = new Demand[Pool.Length];
            Array.Copy(Pool, list, Pool.Length);
            for (int i = list.Length - 1; i > 0; i--)
            {
                int j = RNG.GetRandomIntExculsive(0, i + 1);
                var tmp = list[i]; list[i] = list[j]; list[j] = tmp;
            }
            return list;
        }

        // ---------------------------------------------------------------- 基础判定

        private static bool IsBuying(StoreClient c)
        {
            return c.clientIntent == StoreClient.ClientIntent.BUY
                || c.clientIntent == StoreClient.ClientIntent.SELLNBUY;
        }

        private static bool IsSelling(StoreClient c)
        {
            return c.clientIntent == StoreClient.ClientIntent.SELL
                || c.clientIntent == StoreClient.ClientIntent.SELLNBUY;
        }

        private static List<string> BuyTags(StoreClient c)
        {
            if (c.clientBuyingTagList == null) return null;
            return c.clientBuyingTagList;
        }

        /// <summary>要求原本很宽（什么都收 / 收很多类）—— 只有这种客人才值得「收窄」。</summary>
        private static bool IsBroadWant(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null) return false;
            if (tags.Contains("ALL_TYPE") || tags.Contains("ALL_TYPE_EXCEPT_CONTRABAND")) return true;
            return tags.Count > 2;
        }

        // ---------------------------------------------------------------- 各条要求

        private static string Variety(StoreClient c)
        {
            if (!IsBuying(c) || c.isRequireVariety) return null;
            c.SetVariety();
            return "要求多种多样";
        }

        private static string NoContraband(StoreClient c)
        {
            if (!IsBuying(c) || c.noAcceptingContraband) return null;
            c.noAcceptingContraband = true;
            return "不收违禁品";
        }

        private static string NoHazardWater(StoreClient c)
        {
            if (c.refusesHazardousWaterLabel) return null;
            c.refusesHazardousWaterLabel = true;
            return "不碰危险水";
        }

        private static string OnlyTreats(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null || !IsBuying(c) || !IsBroadWant(c)) return null;
            if (tags.Count == 1 && tags[0] == "TREAT") return null;
            tags.Clear();
            tags.Add("TREAT");
            return "只想要零食";
        }

        /// <summary>
        /// 拒收奢侈品：原版 `IsRefusingLuxuryItem` 的前置是「顾客收 WATER + 不是游客 + 不是上层区」。
        /// 所以只在**原本就是 ALL_TYPE 的宽买家**身上补一个 WATER —— 这样不会把宽买家变成只买水
        /// （`IsClientBuyingThisItem` 里 ALL_TYPE 直接放行），只会让他拒收 LUXURY_ITEM。
        /// </summary>
        private static string NoLuxury(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null || !IsBuying(c)) return null;
            if (!tags.Contains("ALL_TYPE")) return null;          // 只对宽买家下手，避免收窄需求
            if (tags.Contains("WATER")) return null;              // 已经收水就会被判定，不重复
            try
            {
                if (c.IsFaction("FACTION_TOURIST") || c.IsFaction("FACTION_UPPER_LEVEL")) return null;
            }
            catch { return null; }
            tags.Add("WATER");
            return "拒收奢侈品";
        }

        /// <summary>不收某一大类：往 clientBlackTagList 里补一个「他本来收、但你没卖的那个大类」以外的种类。</summary>
        private static readonly string[] BlacklistTypes =
        {
            "FOOD", "NARCOTIC", "DOCUMENT", "MEDICAL", "ALCOHOL", "BREVAGE", "LUXURY_ITEM",
        };

        private static string BlacklistType(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null || !IsBuying(c)) return null;
            if (c.clientBlackTagList == null) c.clientBlackTagList = new List<string>();
            foreach (var type in BlacklistTypes)
            {
                if (c.clientBlackTagList.Contains(type)) continue;
                if (tags.Contains(type)) continue;                 // 别把他唯一的购买品类禁掉
                c.clientBlackTagList.Add(type);
                return "不收「" + type + "」类商品";
            }
            return null;
        }

        /// <summary>偏偏不收某件：往 clientBlackIdList 里补一个具体 id。</summary>
        private static readonly string[] BlacklistIds =
        {
            "newspaper", "nutrifruit", "red_beer", "common_ore", "dream_cap",
        };

        private static string BlacklistId(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null || !IsBuying(c)) return null;
            if (c.clientBlackIdList == null) c.clientBlackIdList = new List<string>();
            var wants = c.clientBuyingIdList;
            foreach (var id in BlacklistIds)
            {
                if (c.clientBlackIdList.Contains(id)) continue;
                if (wants != null && wants.Contains(id)) continue;  // 别禁掉他点名的东西
                if (tags.Contains("ALL_TYPE") || tags.Contains("ALL_TYPE_EXCEPT_CONTRABAND")
                    || tags.Count > 0)
                {
                    c.clientBlackIdList.Add(id);
                    return "偏偏不收「" + id + "」";
                }
            }
            return null;
        }

        /// <summary>只收某一类：把宽买家收窄到单一品类。</summary>
        private static readonly string[] NarrowTypes = { "FOOD", "NARCOTIC", "MEDICAL", "WATER", "ALCOHOL" };

        private static string NarrowToType(StoreClient c)
        {
            var tags = BuyTags(c);
            if (tags == null || !IsBuying(c) || !IsBroadWant(c)) return null;
            string type = NarrowTypes[RNG.GetRandomIntExculsive(0, NarrowTypes.Length)];
            tags.Clear();
            tags.Add(type);
            return "只收「" + type + "」类";
        }

        /// <summary>化学等级门槛：2 会拒 cut_product，3 再拒 street_standard（原版 WillAcceptNarcotic）。</summary>
        private static string ChemGrade(StoreClient c)
        {
            if (!IsBuying(c)) return null;
            if (c.acceptedChemicalProductGrade >= 2) return null;
            int grade = RNG.Roll(50) ? 3 : 2;
            c.acceptedChemicalProductGrade = grade;
            return "化学制品等级要求极高（门槛 " + grade + "）";
        }

        /// <summary>只能买一件：玩家从该顾客后仓多选时只允许一件（只在顾客有货可卖时）。</summary>
        private static string SingleItemOnly(StoreClient c)
        {
            if (!IsSelling(c) || c.isMultiBuyDisabled) return null;
            c.isMultiBuyDisabled = true;
            return "只卖一件给你";
        }

        /// <summary>不许讲价：BargainUIManager 里 alwaysRejectBadBargain 会让砍价必被拒。</summary>
        private static string NoHaggle(StoreClient c)
        {
            if (!IsBuying(c) && !IsSelling(c)) return null;
            if (c.alwaysRejectBadBargain) return null;
            c.alwaysRejectBadBargain = true;
            return "不许讲价";
        }
    }

    /// <summary>店大欺客（+2，红）：呼叫顾客却未达成交易时，失去 1 声望（清单 L312）。</summary>
    internal static class HarshBargain
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHarshBargain);

        private const int Penalty = 1;   // 清单 L312（2026-12-20 最终权威）：未成交叫走扣 1 声望

        /// <summary>最近一次真正成交过的顾客（原版 OnItemTraded 只在买卖成交时调用）。</summary>
        private static StoreClient _traded;

        /// <summary>最近一次已经扣过声望的顾客，避免同一位被扣两次。</summary>
        private static StoreClient _punished;

        internal static void ResetSession()
        {
            _traded = null;
            _punished = null;
        }

        /// <summary>
        /// 2026-12-26 玩家 Repulse：报亭右键「出售」报纸直接 `ModCash`，不走原版 `SellItem` /
        /// `CompleteBusiness` / `OnItemTraded`。这里把它按「成交」记给店大欺客 —— 否则卖完报纸
        /// 再把顾客叫走会被当成「没成交」，扣 1 声望。
        /// </summary>
        internal static void NoteSale(StoreClient client)
        {
            if (!Active || client == null) return;
            _traded = client;
        }

        /// <summary>任意一笔买卖成交（卖东西给客人 / 从客人手里买东西）都算「交易过」。</summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        internal static class OnItemTradedPatch
        {
            private static void Postfix(StoreClient storeClient)
            {
                if (storeClient == null) return;
                _traded = storeClient;
            }
        }

        /// <summary>
        /// 任何「这单生意算成交」的路径都要记下来。
        ///
        /// 原来只挂了 `StoreReputation.OnItemTraded`，但买卖/服务不止走那一条
        /// → `_traded` 没更新 → 玩家明明成交了、叫走时照样被扣 2 点声望，
        /// 表现成「任何顾客没交易就赶走都会掉声望」（玩家 2026-11-11，就叫蓝毛）。
        /// `StoreClient.CompleteBusiness` 是原版所有成交路径都会打的那个标记。
        /// </summary>
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.CompleteBusiness))]
        internal static class CompleteBusinessPatch
        {
            private static void Postfix(StoreClient __instance)
            {
                if (__instance != null) _traded = __instance;
            }
        }

        /// <summary>叫下一位 / 把当前顾客打发走（店铺铃、打发按钮）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryPlayerDismissCurrentClient))]
        internal static class PlayerDismissPatch
        {
            private static void Prefix()
            {
                if (!Active) return;
                try { Punish("叫走了没成交的顾客"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 店大欺客：叫走判定失败 " + e.Message); }
            }
        }

        private static void Punish(string reason)
        {
            var instance = PlayerStore.Instance;
            if (instance == null || instance.currentClientInstance == null) return;

            // HARSHBARGAIN_NARROWED：只有「营业中、把可打发的顾客叫走」才算。
            // 闭店流程/夜间自动叫走、以及剧情客户（dismissable=false）都不扣。
            if (instance.storeState != PlayerStore.StoreState.OPEN)
            {
                return;
            }
            if (!instance.IsClientDimissable())
            {
                return;
            }

            var client = instance.currentClientInstance.GetClientBlueprint();
            if (client == null) return;

            // HARSHBARGAIN_INTENT：只算「来买卖的顾客」。
            // 服务（鉴定/枪匠/租赁/收购/盘查/剧情…）这些就算被叫走，也没有「没成交」这回事，
            // 玩家看到的就是「任何顾客没交易都会掉声望」（2026-11-11 反馈）。
            var intent = client.clientIntent;
            if (intent != StoreClient.ClientIntent.BUY
                && intent != StoreClient.ClientIntent.SELL
                && intent != StoreClient.ClientIntent.SELLNBUY)
            {
                return;
            }

            // 诊断用：这两条 return 以前是静默的，"会不会闭店+叫走重复扣"没法从日志判断，
            // 现在每次判定都留一行（含原因和顾客 id）
            if (client == _traded)
            {
                DiagSwitch.Log(Plugin.LogTag + " 店大欺客：" + reason + " → " + client.identifier
                          + " 已成交过，不扣声望");
                return;
            }
            if (client == _punished)
            {
                DiagSwitch.Log(Plugin.LogTag + " 店大欺客：" + reason + " → " + client.identifier
                          + " 本次已经扣过，跳过（防重复）");
                return;
            }
            _punished = client;

            StoreReputation.ModCurrentClientReputation(-Penalty);
            DiagSwitch.Log(Plugin.LogTag + " 店大欺客：" + reason + " → " + client.identifier
                      + " 所在声望池 -" + Penalty);
        }
    }
}
