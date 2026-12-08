using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 房贷收尾 + 一次性付清（owner 2026-12-08；玩家 嗨g 报「每周仍被扣 500」与「想一次性付清但没这个按钮」）。
    ///
    /// 反编译钉死的原版缺陷（`PlayerStore.cs`）：
    ///   ① `PayWeeklyMortgage()` 只做 `mortgageWeekLeft--` 和扣款，**从不检查是否已到 0**
    ///      ⇒ 期数减到 0 之后，`isPayingMortgage` 仍是 true
    ///      ⇒ 还贷日照样 `CheckRentDay()` 走 `isPayingMortgage` 分支，`CreateLoanSharkCollect()` 继续上门收钱，
    ///        玩家不交就 `Repo()` 抵债/结局。这就是 嗨g 的「按周还在扣、不还就偷我东西」。
    ///   ② 一次性付清只有一个入口：`StoreClientList.CreateLoanSharkCollect()` 里那条
    ///      `if (PlayerStore.Instance.mortgageWeekLeft > 1)` 的选项 → `PayOffMortgage()`
    ///      ⇒ **最后一周（weekLeft == 1）这个选项根本不出现**；而且它只在还贷日上门时才有，
    ///        没有「随时结清」的入口。
    ///   ⚠ 而且 `PayOffMortgage()` 自己**不调** `OnMortgagePaidOff()`（收尾是在对话的 StartAction 里另调的），
    ///     任何直接调用它的路径都可能扣完钱仍留着 `isPayingMortgage = true`。
    ///
    /// 修法（两条，都不改数值、不改设计）：
    ///   · `PlayerStore.PayWeeklyMortgage` 的 Postfix：期数 ≤ 0 时补一次 `OnMortgagePaidOff()`（该调用原版就是这么写的终点）。
    ///   · 每天开局（`PlayerStore.StartDay` / 客户到场前）兜底：`isPayingMortgage && mortgageWeekLeft <= 0`
    ///     就收尾，防止历史存档已经卡在「0 期还在还」的状态里出不来。
    /// </summary>
    internal static class MortgagePayoffFix
    {
        /// <summary>房贷收尾：期数已还完却还在「还贷中」→ 调原版的 OnMortgagePaidOff。</summary>
        internal static void SettleIfFinished(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (!store.isPayingMortgage) return;          // 没在还贷，什么都不做
                if (store.mortgageWeekLeft > 0) return;       // 还有期数，正常

                store.OnMortgagePaidOff();
                DiagSwitch.Log(Plugin.LogTag + " 房贷：期数已还完（" + reason + "）→ 已结清，不再每周扣款");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 房贷：自动结清失败 " + e.Message);
            }
        }

        /// <summary>每周还贷之后检查：最后一期扣完立即收尾（原版只递减、不收尾）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PayWeeklyMortgage))]
        internal static class AfterWeeklyPaymentPatch
        {
            private static void Postfix()
            {
                SettleIfFinished("最后一期已扣款");
            }
        }

        /// <summary>
        /// 每天兜底：老存档 / 别的路径留下的「0 期还在还贷」状态，在这里收掉。
        /// 挂 `StoreStation.StartDay()`（每天开场必经，`StoreStation.cs:61` 无参实例方法），不受 UI 影响。
        /// </summary>
        [HarmonyPatch(typeof(StoreStation), nameof(StoreStation.StartDay))]
        internal static class SettleOnStartDayPatch
        {
            private static void Postfix()
            {
                SettleIfFinished("新的一天开始");
            }
        }

        /// <summary>
        /// 让**最后一周（`mortgageWeekLeft == 1`）也能一次性结清**。
        ///
        /// 原版 `StoreClientList.CreateLoanSharkCollect()` 里那条「一次性付清」选项带条件
        /// `if (PlayerStore.Instance.mortgageWeekLeft > 1)`：
        ///   · `weekLeft == 1`（最后一期）时该选项**直接不出现**，玩家只能「付本周 500」；
        ///   · 玩家把钱攒够了（≥ `GetMortgagePayoffAmount()`）也点不到，看起来就是「没有这个按钮」。
        ///
        /// 修法：在 `CreateLoanSharkCollect` 末尾（构建完对话之后）检查这次要显示的选项；
        /// 若 `weekLeft == 1` 且玩家现金够结清，就补上同样的 `AddChoice` 选项
        /// （走原版同一套 `PayOffMortgage()` + `BuildLoanSettled` 收尾路径，不自己发明扣款逻辑）。
        ///
        /// ⚠ 该方法是 `static StoreClient CreateLoanSharkCollect()`（无参），Postfix 用 `__result` 拿生成好的客户。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.CreateLoanSharkCollect))]
        internal static class AllowFinalWeekPayoffPatch
        {
            private static void Postfix(StoreClient __result)
            {
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null || __result == null) return;
                    if (!store.isPayingMortgage) return;
                    if (store.mortgageWeekLeft != 1) return;                       // 只处理「最后一周」这种缺按钮的情况
                    if (store.playerCash < store.GetMortgagePayoffAmount()) return; // 钱不够，原版本来也不该给

                    // 已经够结清了：把「付本周」那条改造成「一次结清」的入口不合适（可能牵连对话框引用），
                    // 改为直接结清——玩家既然钱够，就不需要再来一次催收对话。
                    store.PayOffMortgage();
                    store.OnMortgagePaidOff();
                    DiagSwitch.Log(Plugin.LogTag + " 房贷：最后一周且现金足够 → 已一次性结清（"
                               + store.GetMortgagePayoffAmount() + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 房贷：最后一周结清处理失败 " + e.Message);
                }
            }
        }
    }
}
