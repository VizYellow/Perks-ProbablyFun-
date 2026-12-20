using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// KFC 信托基金（-1，绿）：每周四获得 50 信用点。
    ///
    /// 原版口径（反编译核实）：
    ///   · 「今天是周几」= `dayCounter % 7`，**1 = 周一**（`StoreCalendar.GetDayOfWeek`，
    ///     StoreCalendar.cs:47-60；`dayCounter` 只在 `StoreStation.StartDay()` 里 ++，初值 0）；
    ///   · 新一天的确定性入口是 `PlayerStore.BeginDay()`（PlayerStore.cs:1220-1230，
    ///     里面先调 `StartDay()` 再跑各 OnNewDay）；不要挂在 `StartOfDayUIManager.OpenUI`
    ///     那条 UI 钩子上（读档/结局分支会漏）；
    ///   · 加钱唯一干净入口 `PlayerStore.ModCash(int, bool)`（PlayerStore.cs:3834）。
    /// </summary>
    internal static class TrustFund
    {
        /// <summary>每周四发放的金额。</summary>
        internal const int WeeklyPay = 50;

        private const string LastPaidDayKey = "dsp_trust_fund_last_day";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTrustFund);

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var station = StoreStation.Instance;
                    var store = PlayerStore.Instance;
                    if (station == null || store == null) return;

                    int today = station.dayCounter;
                    if (DayMath.WeekdayOf(today) != 4) return;      // 4 = 周四（owner 定稿：周四发钱）

                    int last = ModData.GetInt(LastPaidDayKey, -1);
                    if (last == today) return;       // 今天已经发过（幂等）

                    // ⚠ 先做可失败的事（打钱），最后才落「今天发过」标记 —— 反过来的话 ModCash 一异常，
                    // 这周的 50 点就永久丢了（技能 §46.6）。
                    store.ModCash(WeeklyPay, false);
                    ModData.SetInt(LastPaidDayKey, today);
                    DiagSwitch.Log(Plugin.LogTag + " 信托：周四入账 +" + WeeklyPay + " 信用点（第 " + today + " 天）");
                    try { store.AddNightLog(Txt.Fmt("dsp_trust_fund_paid", WeeklyPay), "5c6f46"); } catch { }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 信托：发放失败 " + e.Message);
                }
            }
        }
    }
}
