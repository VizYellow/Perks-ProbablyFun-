using System;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// #72 还款降「犯罪嫌疑度」（owner 口径：所有债务的还款都降 crimeAmount，B1 等额分摊）。
    ///
    /// 概念钉死：调查进度 = SecData.evidenceLevel（0-100）；犯罪嫌疑度 = SecData.crimeAmount（List&lt;int&gt;，
    /// 按 crimeTypes 分项，合计 GetTotalCrimeValue()，SecData.cs:32/:29/:343-350）。本文件只动 crimeAmount。
    ///
    /// 分摊方式（B1 等额，照原版 OnFixerUsed 的"逐项扣、钳 0"思路，但不按比例不打折——owner B1）：
    /// 从第一项开始每项扣 1 点轮转，直到扣满 amount 或全部归零；总额严格等于 min(amount, 合计)。
    /// 这样各项相对均衡、不会出现"某项被扣成负数"、总额可控。
    ///
    /// 调用点四处：
    ///   ① 洗钱 DSP_DEBT_REPAY —— MoneyLaundering.EndNightRepayPatch（改调本方法，不再碰 evidenceLevel）；
    ///   ②③ 原版房贷/高利贷/本 mod 房贷 —— PlayerStore.PayWeeklyMortgage Postfix（本文件，覆盖全部三家）；
    ///   ④ 学前贷 DSP_PAID_TRAINING_DEBT —— PlayerStore.EndNight Postfix 里该服务 isUsing 且 cost>0 时调（本文件）。
    /// ⑤ 注意：洗钱服务也在 EndNight，但 ① 已在自己的 Postfix 处理，EndNight 这里要跳过 DSP_DEBT_REPAY 避免双算。
    /// </summary>
    internal static class DebtSuspicion
    {
        /// <summary>按 B1 等额把 crimeAmount 各项合计降低 amount（总额 = min(amount, 当前合计)），返回实际降低的总额。打一行日志。</summary>
        /// <summary>
        /// 洗钱专用：**每一条**有罪的 `crimeAmount[i]` 各减 `amount`（各自钳到 0），不是总额分摊。
        ///
        /// owner 2026-12-09 口径：「是每一项的罪证都会消除那么多」+「也不是平摊着消除」。
        /// ⚠ 与 <see cref="ReduceSuspicion"/> 的区别：那个是「总额只减 amount、在各条之间轮转分摊」，
        ///   还债那条链在用，**不能动**；洗钱走这一条新方法，别混用。
        /// </summary>
        internal static int ReduceSuspicionEach(int amount, string reason)
        {
            if (amount <= 0) return 0;
            try
            {
                var store = PlayerStore.Instance;
                var sec = store != null ? store.secData : null;
                var list = sec != null ? sec.crimeAmount : null;
                if (list == null || list.Count == 0) return 0;

                int totalBefore = 0;
                for (int i = 0; i < list.Count; i++) totalBefore += Math.Max(0, list[i]);
                if (totalBefore <= 0) return 0;

                int totalAfter = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] > 0)
                    {
                        list[i] -= amount;              // 每条各减 amount
                        if (list[i] < 0) list[i] = 0;   // 钳到 0，不出现负数
                    }
                    totalAfter += Math.Max(0, list[i]);
                }

                int reduced = totalBefore - totalAfter;
                DiagSwitch.Log(reason + "：每条罪证各减 " + amount
                               + "，罪证合计 " + totalBefore + " → " + totalAfter
                               + "（共减 " + reduced + "）");
                return reduced;
            }
            catch (Exception e)
            {
                DiagSwitch.Warn("洗钱：消除罪证失败 " + e.Message);
                return 0;
            }
        }

        internal static int ReduceSuspicion(int amount, string reason)
        {
            if (amount <= 0) return 0;
            try
            {
                var store = PlayerStore.Instance;
                var sec = store != null ? store.secData : null;
                var list = sec != null ? sec.crimeAmount : null;
                if (list == null || list.Count == 0) return 0;

                int totalBefore = 0;
                for (int i = 0; i < list.Count; i++) totalBefore += Math.Max(0, list[i]);
                if (totalBefore <= 0) return 0;

                int budget = Math.Min(amount, totalBefore);
                int remaining = budget;
                // 第一轮每项各扣 1 轮转，直到 budget 用完或全 0；最多 list.Count 轮兜底
                while (remaining > 0)
                {
                    bool anyCut = false;
                    for (int i = 0; i < list.Count && remaining > 0; i++)
                    {
                        if (list[i] > 0)
                        {
                            list[i]--;
                            remaining--;
                            anyCut = true;
                        }
                    }
                    if (!anyCut) break;
                }

                int totalAfter = 0;
                var sb = new StringBuilder();
                for (int i = 0; i < list.Count; i++)
                {
                    totalAfter += Math.Max(0, list[i]);
                    if (sec.crimeTypes != null && i < sec.crimeTypes.Count && list[i] >= 0)
                        sb.Append(sec.crimeTypes[i]).Append('=').Append(list[i]).Append(' ');
                }
                int reduced = totalBefore - totalAfter;
                DiagSwitch.Log(Plugin.LogTag + " 还款降犯罪嫌疑度：" + reason + " 还款 " + amount
                          + "，嫌疑度合计 " + totalBefore + " → " + totalAfter + "（降 " + reduced + "）"
                          + (sb.Length > 0 ? "；分项 " + sb.ToString().Trim() : ""));
                return reduced;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 还款降犯罪嫌疑度失败（" + reason + "）" + e.Message);
                return 0;
            }
        }

        /// <summary>②③ 房贷/高利贷/本 mod 房贷共用的还款点：PayWeeklyMortgage 每次扣 mortgageWeeklyPayment，这里按等额降嫌疑度。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PayWeeklyMortgage))]
        internal static class PayWeeklyMortgagePatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null) return;
                    ReduceSuspicion(__instance.mortgageWeeklyPayment, "还房贷/高利贷 " + __instance.mortgageWeeklyPayment);
                }
                catch { }
            }
        }

        /// <summary>④ 学前贷：EndNight 里 DSP_PAID_TRAINING_DEBT 被勾选且 cost>0 时，按 cost 降嫌疑度。
        /// 跳过 DSP_DEBT_REPAY（洗钱），它在 MoneyLaundering 自己的 Postfix 里处理，避免双算。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPaidTrainingPatch
        {
            private static void Postfix()
            {
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    var svc = StoreService.FindServiceByID("DSP_PAID_TRAINING_DEBT");   // NewPerksV7.PaidTraining.ServiceId
                    if (svc == null || !svc.unlocked || !svc.isUsing || svc.cost <= 0) return;
                    ReduceSuspicion(svc.cost, "学前贷还款 " + svc.cost);
                }
                catch { }
            }
        }
    }
}
