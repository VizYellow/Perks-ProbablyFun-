using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 漫游癖（0 点）：如果闭店时还有至少一名顾客在排队，你可以在夜间活动额外行动一次。
    /// 只要有剩余的夜间行动次数，你就不会流失顾客。
    /// （owner 2026-11-18 定稿，按设计稿；以前只免「当夜第一次」外出）
    ///
    /// 原版机制（已定位）：
    ///   · 「跳过顾客」= 还有顾客排队时确认关店 → StoreShutterButton.CloseShutter() 里 clientStack.Count &gt; 0
    ///     会弹确认框，确认后走 EndAndClose()。所以 EndAndClose 时 clientStack 非空 = 跳过了顾客。
    ///   · 「今晚还能外出几次」= PlayerStore.visitLeftTonight，EndAndClose() 里被设成 1；
    ///     StoreDoor 允许外出的条件是 visitLeftTonight &gt; 0；回店时 EmporiumEntry.OnArriveStore() 里 --。
    ///   · 「外出流失顾客」= StoreClientManager.GetNormalCustomerCount() 里
    ///     healthData.wentToAfterhoursLastNight → -1。
    /// </summary>
    internal static class Wanderlust
    {
        private const string KeySkippedDay = "dsp_wanderlust_skipped_day";
        private const string KeyOutingsDay = "dsp_wanderlust_outings_day";
        private const string KeyOutingsCount = "dsp_wanderlust_outings_count";
        private const string KeyPending = "dsp_wanderlust_pending";   // 1 = 昨夜第一次外出，次日顾客数要补回来

        private static int Today => StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
        private static bool Active => StartingOptions.Has(StartingOptions.PerkWanderlust);

        /// <summary>
        /// 昨晚的"免流客"补偿是否生效中（顾客数已 +1）。
        /// 2026-11-18 起不再限定「第 1 次」：只要最后那次外出回来还剩行动次数，就整夜不扣顾客。
        /// </summary>
        internal static bool FirstOutingCompensated => Active && Get(KeyPending) == 1;

        private static int Get(string key) => ModData.GetInt(key, -1);
        private static void Set(string key, int value) => ModData.SetInt(key, value);

        // ---------------------------------------------------------------- 关店：记录跳过 + 给两次外出
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.EndAndClose))]
        internal static class EndAndClosePatch
        {
            private static void Prefix()
            {
                if (!Active) return;

                // 关店进入今夜：白天的补偿已经用过，清掉标记，等今晚的外出重新判定
                Set(KeyPending, 0);

                var mgr = PlayerStore.Instance?.storeClientManager;
                if (mgr?.clientStack != null && mgr.clientStack.Count > 0)
                {
                    Set(KeySkippedDay, Today);
                    DiagSwitch.Log(Plugin.LogTag + " 漫游癖：关店时跳过了 " + mgr.clientStack.Count + " 名顾客");
                }
            }

            private static void Postfix()
            {
                if (!Active) return;
                if (Get(KeySkippedDay) != Today) return;
                if (PlayerStore.Instance == null) return;

                // owner 口径：漫游癖给的是一次「额外」行动（基础 1 次 + 1 = 2 次），
                // 所以要**累加**而不是赋值 —— 原来写 `= 2` 会把哥斯拉（+3）等其它夜间加成直接覆盖掉。
                PlayerStore.Instance.visitLeftTonight += 1;
                try { CompatOccultVisits.NoteVisitBonus("漫游癖"); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 漫游癖：今晚可外出 " + PlayerStore.Instance.visitLeftTonight + " 次");
            }
        }

        /// <summary>
        /// 2026-12-22 owner：「不再因闭店时仍有顾客而收到二次确认提示。」
        /// 原版 StoreShutterButton.CloseShutter()：clientStack 非空 → ShowConfirmCloseUI() 弹确认。
        /// 漫游癖生效时直接走 EndAndClose()（照旧由上面的 EndAndClosePatch 记录跳客并 +1 夜间行动），
        /// 不再弹那个确认框。
        /// </summary>
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.CloseShutter))]
        internal static class SkipCloseConfirmationPatch
        {
            private static bool Prefix(StoreShutterButton __instance)
            {
                if (!Active || __instance == null) return true;
                try
                {
                    var mgr = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientManager : null;
                    if (mgr == null || mgr.clientStack == null || mgr.clientStack.Count == 0) return true;
                    __instance.EndAndClose();
                    return false;   // 原版 CloseShutter 不再跑（也就不会弹确认框）
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 漫游癖：跳过闭店确认失败 " + e.Message);
                    return true;
                }
            }
        }

        // ---------------------------------------------------------------- 回店：记一次外出
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.OnArriveStore))]
        internal static class ArriveStorePatch
        {
            private static void Postfix(bool fromMap)
            {
                if (!Active || fromMap) return;
                if (Get(KeyOutingsDay) != Today)
                {
                    Set(KeyOutingsDay, Today);
                    Set(KeyOutingsCount, 0);
                }
                int count = Get(KeyOutingsCount) + 1;
                Set(KeyOutingsCount, count);
                // owner 2026-11-18 按设计稿：「只要有剩余的夜间行动次数，你就不会流失顾客」
                //   → 这次外出回来还剩行动次数（visitLeftTonight > 0）就不扣顾客；
                //     把最后一次行动也用掉了才照常扣。原版 `OnArriveStore()` 已经先 -- 过了，
                //     所以这里读到的是"回来之后还剩几次"。
                int left = 0;
                try { left = PlayerStore.Instance != null ? PlayerStore.Instance.visitLeftTonight : 0; } catch { }
                Set(KeyPending, left > 0 ? 1 : 0);
                DiagSwitch.Log(Plugin.LogTag + " 漫游癖：今晚已外出 " + Get(KeyOutingsCount)
                          + " 次，回来还剩 " + left + " 次夜间行动（day=" + Today + "，次日="
                          + (Today + 1) + (left > 0 ? " 补顾客）" : " 照常扣顾客）"));
            }
        }


        // ---------------------------------------------------------------- 夜间报告：别再说"错过了一名顾客"
        // 原版 HandleAfterhourDebuff() 只要 wentToAfterhoursLastNight 就写一条夜间报告，
        // 它不知道我们已经把顾客补回来了，所以这条提示会误导玩家。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleAfterhourDebuff))]
        internal static class NoLateLogPatch
        {
            private static bool Prefix()
            {
                if (!FirstOutingCompensated) return true;
                // 换成一条说实话的夜间报告（原版那条会说"错过了一名顾客"，但它不知道我们补回来了）
                PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_wanderlust_nightlog"));
                DiagSwitch.Log(Plugin.LogTag + " 漫游癖：夜间报告改为不流失顾客");
                return false;
            }
        }
        // ---------------------------------------------------------------- 次日顾客数：第一次外出不流失
        // 做法：查询顾客数期间，临时把 wentToAfterhoursLastNight 置 false，让原版公式根本不扣那 1 点，
        // 查完立刻恢复。比"结果 +1"精确 —— 因为原版末尾有 Mathf.Clamp(num, 0, 6)，
        // 如果基础值本来就是 0，扣 1 会被 clamp 吃掉，这时 +1 反而白送一个顾客。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class FirstOutingNoLossPatch
        {
            [ThreadStatic] private static bool _suppressed;

            private static bool Prefix()
            {
                _suppressed = false;
                if (!FirstOutingCompensated) return true;

                var hd = PlayerStore.Instance?.healthData;
                if (hd == null || !hd.wentToAfterhoursLastNight) return true;

                hd.wentToAfterhoursLastNight = false;
                _suppressed = true;
                return true;
            }

            private static void Postfix(ref int __result)
            {
                if (!_suppressed) return;
                _suppressed = false;

                var hd = PlayerStore.Instance?.healthData;
                if (hd != null) hd.wentToAfterhoursLastNight = true;   // 恢复真实状态

                DiagSwitch.Log(Plugin.LogTag + " 漫游癖：昨晚只外出 1 次，本次顾客数不再扣 1（结果 " + __result + "）");
            }
        }
    }
}






