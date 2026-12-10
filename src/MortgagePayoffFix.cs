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

        // ⚠ 2026-12-11 移除：原来这里有一个 `AllowFinalWeekPayoffPatch`
        //   （挂在 `StoreClientList.CreateLoanSharkCollect` 的 Postfix，最后一周现金够就当场结清）。
        //   玩家报「房贷付款日无法开门」就是它引起的：
        //     · 该工厂是 `StoreClientManager.CheckRentDay()` **执行中**被调用的
        //       （`AddClient(CreateLoanSharkCollect())`），此刻正在改 clientStack；
        //     · 里面调的 `OnMortgagePaidOff()` 会翻 `IsPropertyPaid=true` / `isPayingMortgage=false`，
        //       还会跑 `OnStoreOwned()` + `QueueStoreOwnedVisits()`（成就 / 王尔德到访），
        //       正好落在租日排队逻辑中段 ⇒ 与 CheckRentDay 后续分支（:549 的 IsPropertyPaid 分支）
        //       打架，那一天客户队列与早晨流程不一致，卷帘门开门序列被打断。
        //   现在已经删掉，回到原版行为：最后一周只能付本周那 500，不会自动结清。
        //   若仍要「最后一周可一次结清」，正确做法是在对话框建好后**追加选项**，而不是在工厂里动手。

    }
}
