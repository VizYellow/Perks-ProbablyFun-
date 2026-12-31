using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 疯狂星期四（-1，绿，花 1 点）—— owner 2026-12-26 重做稿，替换掉旧的「信托基金 / 信托基金：每周四 +50 信用点」：
    ///   疯狂星期四 -1
    ///   配给站总是在周三遭窃。
    ///   每周四，食物窃贼、扒手和小偷会前来销赃。
    ///
    /// 原版口径（反编译核实，0.46D / 2026-12-22 dump）：
    ///   · 星期 = `dayCounter % 7`，**0=周日、1=周一 … 3=周三、4=周四**（StoreCalendar.GetDayOfWeek）；
    ///     `PlayerStore.BeginDay()` 先 `StoreStation.StartDay()`（dayCounter++）再跑各 OnNewDay；
    ///     「装修」会把 dayCounter 压到负数，所以一律走 `DayMath.WeekdayOf`。
    ///   · 三类窃贼 = `StoreClientList.CreateFoodThief()`（identifier `foodThief`）、
    ///     `CreatePettyThief()`（`pettyThief`）、`CreateThief()`（`thief`）；都是 FACTION_BLACK_MARKET、
    ///     clientIntent = SELL（来店里卖东西 = 销赃），工厂自带赃物生成（isStolen:true）。
    ///     「心照不宣」的窃贼概率补丁认的也是这三个工厂，互不冲突。
    ///   · 配给站遭窃的原版事件 = `AfterhourEvents` 的 `commissary_burglary`
    ///     （VanillaAfterhourEvents.cs:90-97，locationId = "commissary"，durationDays = 1，
    ///     效果文案「库存减少」；原版只在食物窃贼成交时由 `RemoveCommissaryStock()` 顺手触发）。
    ///     这里直接在周三让这个事件挂到配给站上（`AfterhourEvents.Start("commissary_burglary", 1)`），
    ///     并照原版 `RemoveCommissaryStock` 的口径把配给站库存每类扣 1 件 —— 「总是在周三遭窃」。
    /// </summary>
    internal static class CrazyThursday
    {
        internal const string PerkId = "dsp_crazy_thursday";

        /// <summary>周三（dayCounter%7 == 3）。</summary>
        internal const int Wednesday = 3;

        /// <summary>周四（dayCounter%7 == 4）。</summary>
        internal const int Thursday = 4;

        /// <summary>每周四来销赃的三名窃贼（工厂名，见 StoreClientList）。</summary>
        private static readonly string[] ThiefIds = { "foodThief", "pettyThief", "thief" };

        private const string BurglaryEventId = "commissary_burglary";
        private const string BurglaryDayKey = "dsp_crazy_thursday_burglary_day";
        private const string ThursdayDayKey = "dsp_crazy_thursday_thieves_day";
        private const string ThursdayDoneKey = "dsp_crazy_thursday_thieves_done_day";

        internal static bool Active => StartingOptions.Has(PerkId);

        private static int Today => StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;

        // ---------------------------------------------------------------- 换天：周三遭窃 / 周四三名窃贼

        /// <summary>
        /// 挂在 `PlayerStore.BeginDay` 的 Postfix（换天时 dayCounter 已经 ++）：
        ///   · 周三：配给站遭窃（事件 + 扣库存）；
        ///   · 周四：把三名窃贼排进**明天**的队列 —— 不，直接记一个标记，等开门 `GenerateClient` 时塞进队尾。
        ///     为什么不在 BeginDay 直接 AddClient：`clientStack` 是 `[ES3NonSerializable]`，换天那刻还没开门，
        ///     队列里的东西会在读档/开门前被丢掉；而且原版 `GenerateClient` 开头只 `isAugSpawnHandledToday = false`，
        ///     不会清 clientStack。放 GenerateClient 的 Postfix 最稳（和「游击据点」同一套做法）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { OnNewDay(); }
        }

        internal static void OnNewDay()
        {
            if (!Active) return;
            try
            {
                int today = Today;
                if (today < 0) return;
                int weekday = DayMath.WeekdayOf(today);

                if (weekday == Wednesday) BurglaryOnWednesday(today);
                else if (weekday == Thursday) MarkThursdayThieves(today);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：换天处理失败 " + e.Message);
            }
        }

        /// <summary>周三：配给站遭窃 —— 挂原版 `commissary_burglary` 事件 + 按原版口径每类库存 -1。</summary>
        private static void BurglaryOnWednesday(int today)
        {
            try
            {
                if (ModData.GetInt(BurglaryDayKey, -1) == today) return;   // 当天幂等

                // 原版事件：配给站挂上「入室盗窃 / 库存减少」，durationDays = 1（只当天）。
                bool started = false;
                try { started = AfterhourEvents.Start(BurglaryEventId, 1); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：启动配给站遭窃事件失败 " + e.Message); }

                int stolen = RemoveOnePerType();

                ModData.SetInt(BurglaryDayKey, today);
                DiagSwitch.Log(Plugin.LogTag + " 疯狂星期四：周三配给站遭窃（事件=" + started
                          + "，库存共扣 " + stolen + " 件，第 " + today + " 天）");
                try
                {
                    PlayerStore.Instance?.AddNightLog(Txt.Fmt("dsp_crazy_thursday_burglary_log", stolen), "9c3738");
                }
                catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：周三配给站遭窃处理失败 " + e.Message);
            }
        }

        /// <summary>
        /// 照原版 `StoreClientList.RemoveCommissaryStock()`（StoreClientList.cs:2556-2577）的口径：
        /// 配给站每种有库存的货扣 1 件（不低于 0）。原版是遍历柜台上的配给站商品去扣；
        /// 这里周三直接按 `commissaryData.commissaryItemDatas` 每类扣 1 件（不看柜台，玩家没把货摆出来也照偷）。
        /// </summary>
        private static int RemoveOnePerType()
        {
            int n = 0;
            try
            {
                var store = PlayerStore.Instance;
                var data = store != null ? store.commissaryData : null;
                var list = data != null ? data.commissaryItemDatas : null;
                if (list == null) return 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var d = list[i];
                    if (d == null || d.StockCount <= 0) continue;
                    // 2026-12-31：献血/兑换两行不是真商品（mainType BLOOD），别把它们的 StockCount 扣成 0，
                    // 否则第二天配给站里这两行点不动（玩家报「献血天赋有问题」）。
                    if (d.mainType == BloodDonor.CommissaryType) continue;
                    d.StockCount--;
                    n++;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：扣配给站库存失败 " + e.Message);
            }
            return n;
        }

        /// <summary>周四：记下「今天该来三名窃贼」——真正塞队列在开门 `GenerateClient` 的 Postfix。</summary>
        private static void MarkThursdayThieves(int today)
        {
            if (ModData.GetInt(ThursdayDayKey, -1) == today) return;
            ModData.SetInt(ThursdayDayKey, today);
            DiagSwitch.Log(Plugin.LogTag + " 疯狂星期四：周四，今天食物窃贼/扒手/小偷会来销赃（第 " + today + " 天）");
        }

        // ---------------------------------------------------------------- 周四：开门把三名窃贼排进队列

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GenerateClient))]
        internal static class GenerateClientPatch
        {
            private static void Postfix(StoreClientManager __instance) { AddThursdayThieves(__instance, "开门生成"); }
        }

        internal static void AddThursdayThieves(StoreClientManager mgr, string reason)
        {
            if (!Active) return;
            try
            {
                int today = Today;
                if (today < 0) return;
                if (DayMath.WeekdayOf(today) != Thursday) return;
                if (ModData.GetInt(ThursdayDayKey, -1) != today) return;   // BeginDay 没跑过（读档/局中拿到）就不硬塞

                if (mgr == null)
                {
                    var store0 = PlayerStore.Instance;
                    mgr = store0 != null ? store0.storeClientManager : null;
                }
                if (mgr == null) return;

                // 当天已经塞过（读档/重开再开门）→ 不再重复
                if (ModData.GetInt(ThursdayDoneKey, -1) == today) return;

                int ok = 0;
                foreach (var id in ThiefIds)
                {
                    try
                    {
                        StoreClient c = null;
                        switch (id)
                        {
                            case "foodThief": c = StoreClientList.CreateFoodThief(); break;
                            case "pettyThief": c = StoreClientList.CreatePettyThief(); break;
                            case "thief": c = StoreClientList.CreateThief(); break;
                        }
                        if (c == null) continue;
                        try { c.sourceModId = Plugin.ModId; } catch { }
                        mgr.AddClient(c);
                        ok++;
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：排 " + id + " 失败 " + e.Message); }
                }
                if (ok > 0)
                {
                    ModData.SetInt(ThursdayDoneKey, today);
                    DiagSwitch.Log(Plugin.LogTag + " 疯狂星期四：周四三名窃贼已排进队列（" + ok + "/3，"
                              + reason + "，第 " + today + " 天）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 疯狂星期四：排周四窃贼失败 " + e.Message);
            }
        }
    }
}
