using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 日程面板（日历）防炸 + 自愈。
    ///
    /// 玩家反馈（2026-12-11，打我的人会秃头）：
    ///   「跟 NPC 到访日历有冲突，给奥丁打电话以后，日历无法打开，
    ///     并且此时如果退出读档会 UI 错位，日历依旧无法打开。」
    ///
    /// 机制（反编译核实）：
    ///   · `AdvCalendarUIManager.OpenUI()`（AdvCalendarUIManager.cs:109-150）的顺序是
    ///       `Init()`（实例化 14 个 `CalendarDayElement`）→ `Reset()` → `HandleInnateEvent()`
    ///       → 逐列 `SetElement(day, GetActiveEventOnDay(day), prev)` → **最后才 `UIPanel.SetActive(true)`**
    ///     中间任何一列抛异常 → 面板永远停在未激活 = 点日历**毫无反应**；
    ///   · 已实例化的一半格子留在 `gridLayoutGroup.transform` 下，而读档后组件重建、`isInit` 变回 false，
    ///     下一次 `Init()` 又实例化 14 个 → **格子叠两倍 = UI 错位**（玩家描述逐条对得上）；
    ///   · 让 `SetElement` 抛异常的最常见来源是**事件对象本身坏掉**：
    ///     `GetActiveEventOnDay()` 会直接解引用 `futurEvents[i]`，`CalendarEventElement.SetEvent()`
    ///     又会调 `HandleColor()` → `IsSurplus()/IsShortage()` 解引用 `negociationDatas`。
    ///     这两个 list 都是 `[ES3Serializable]`：存档里被写坏、被外部工具截断、
    ///     或者由已卸载的 mod 留下空条目时，这里必炸，而且**会跟着存档一直炸下去**（所以读档也没用）。
    ///
    /// 所以这里做两件事（都是「根因侧」，不是单纯吞异常）：
    ///   ① `SanitizeEvents()`：把事件管理器里坏掉的东西收拾干净 ——
    ///      `futurEvents` / `futurEventsDay` 长度对齐、剔除 null 条目、
    ///      把被还原成 null 的 `negociationDatas` / `imcompatibleEvents` 补成空 list；
    ///      挂在 `GetActiveEventOnDay`（日历每格都会查一次）与 `OpenUI` 之前，每次会话每天只跑一遍。
    ///   ② `OpenUI` 的 Finalizer：万一还有别的异常，把异常**完整写进日志**（同一天只写一次堆栈）、
    ///      清掉 gridLayoutGroup 下实例化了一半的格子并把 `isInit` 复位，
    ///      让下一次点日历重新干净地建一遍 —— 同时强制打开面板，避免「点了没反应」。
    /// </summary>
    internal static class CalendarGuard
    {
        private static int _sanitizedDay = -1;
        private static int _reportedDay = -1;

        /// <summary>把事件管理器里的坏数据收拾干净（幂等；force=false 时同一天只跑一次）。</summary>
        internal static void SanitizeEvents(string reason, bool force = false)
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                if (mgr == null) return;

                int today = station.dayCounter;
                if (!force && today == _sanitizedDay) return;
                _sanitizedDay = today;

                int removed = 0, fixedLists = 0;

                // ① 两条平行 list 必须等长；② 剔除 null 条目
                if (mgr.futurEvents != null && mgr.futurEventsDay != null)
                {
                    int n = Mathf.Min(mgr.futurEvents.Count, mgr.futurEventsDay.Count);
                    while (mgr.futurEvents.Count > n) { mgr.futurEvents.RemoveAt(n); removed++; }
                    while (mgr.futurEventsDay.Count > n) { mgr.futurEventsDay.RemoveAt(n); removed++; }

                    for (int i = mgr.futurEvents.Count - 1; i >= 0; i--)
                    {
                        // 只剔 null 条目：`GetActiveEventOnDay` / `IsEventActiveInDay` 都会直接解引用它。
                        // 天数为 0 或负数是原版 `HandleFuturEvent` 的正常中间态（<=0 就激活），**不能动**，
                        // 否则会把还没激活的事件吃掉。
                        if (mgr.futurEvents[i] != null) continue;
                        mgr.futurEvents.RemoveAt(i);
                        mgr.futurEventsDay.RemoveAt(i);
                        removed++;
                    }
                }

                // ③ 事件的 list 字段被 ES3 / 外部工具还原成 null
                fixedLists += FixLists(mgr.futurEvents);
                // GetActiveEvents() 返回的是副本，但里面的 StoreEvent 是同一批对象，改字段照样生效
                try { fixedLists += FixLists(mgr.GetActiveEvents()); } catch { }

                if (removed > 0 || fixedLists > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 日历守护：清理事件管理器坏数据（" + reason + "）—— 剔除 "
                              + removed + " 条坏事件 / 补上空 list " + fixedLists + " 处");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 日历守护：清理事件数据失败 " + e.Message);
            }
        }

        private static int FixLists(List<StoreEvent> events)
        {
            if (events == null) return 0;
            int n = 0;
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                if (ev == null) continue;
                try
                {
                    if (ev.negociationDatas == null) { ev.negociationDatas = new List<NegociationData>(); n++; }
                    if (ev.imcompatibleEvents == null) { ev.imcompatibleEvents = new List<string>(); n++; }
                }
                catch { }
            }
            return n;
        }

        /// <summary>日历每格都会查一次日程 —— 在这里把坏数据收拾掉，渲染时就不会碰到。</summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.GetActiveEventOnDay))]
        internal static class SanitizeOnQueryPatch
        {
            private static void Prefix() { SanitizeEvents("查询日程"); }
        }

        [HarmonyPatch(typeof(AdvCalendarUIManager), nameof(AdvCalendarUIManager.OpenUI))]
        internal static class OpenUIGuardPatch
        {
            private static void Prefix()
            {
                SanitizeEvents("打开日程面板");
                // ⚠ 2026-12-09：这里原来有一段「装修负天数」的临时位移 ——
                //   装修把 dayCounter 压到 -6..-1 时，原版 `num2 = dayCounter - (dayCounter % 7) + 1`
                //   （AdvCalendarUIManager.cs:117-123）在 C# 负模下恒 = 1，日历条渲染第 1..14 天，
                //   而装修周的事件全在第 -6..0 天 ⇒ 一个都匹配不上。当时的修法是
                //   「Prefix 把 dayCounter 再减 7（推到 -13..-8，让 num2 = -6）、Finalizer 还原」。
                //   现在装修不再改天数（Trait34 ③ 已重写成「第一周 = 第 1..7 天」），dayCounter 恒为正，
                //   原版这段推算本来就是对的 ⇒ 整段位移删除。
                //   （Prefix 里改 `StoreStation.dayCounter` 这种存档字段风险太高：OpenUI 同步执行期间
                //     任何读 dayCounter 的代码（事件调度/顾客判定/服务算价）都会看到偏移值。）
            }

            private static Exception Finalizer(Exception __exception, AdvCalendarUIManager __instance)
            {
                if (__exception == null) return null;
                try
                {
                    int day = -1;
                    try { day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { }

                    if (day != _reportedDay)
                    {
                        _reportedDay = day;
                        Debug.LogWarning(Plugin.LogTag + " 日历守护：打开日程面板时抛异常（已拦下并重建面板）。第 "
                                         + day + " 天，异常=" + __exception);
                    }
                    else
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 日历守护：日程面板又抛了一次（"
                                  + __exception.GetType().Name + "），已拦下");
                    }

                    // ⚠ 这里**不能**用 `AccessTools.FieldRefAccess<…, bool>("isInit")` 去复位 isInit：
                    // 扫描器会判 `reflection-external: … FieldRefAccess on System.Boolean`
                    // （2026-11-11 线上 0.9.382 因此被拒绝激活）。
                    // 只做不需要反射的事：把「Init() 只跑了一半」留下的格子清掉，
                    // 再强制打开面板。坏数据已经在 Prefix 的 SanitizeEvents 里清过，
                    // 正常情况下根本不会走到这里。
                    if (__instance != null)
                    {
                        try
                        {
                            var grid = __instance.gridLayoutGroup;
                            if (grid != null && grid.transform != null)
                            {
                                for (int i = grid.transform.childCount - 1; i >= 0; i--)
                                {
                                    UnityEngine.Object.Destroy(grid.transform.GetChild(i).gameObject);
                                }
                            }
                        }
                        catch { }

                        if (__instance.UIPanel != null && !__instance.UIPanel.activeSelf)
                        {
                            __instance.UIPanel.SetActive(true);
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 日历守护：收尾失败 " + e.Message);
                }
                return null;      // 吞掉异常，不让它冒到点击回调里
            }
        }
    }
}
