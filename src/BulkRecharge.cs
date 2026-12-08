using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 多充多送（-2 点，绿）：在王尔德的人脉网络中花费信用点，会获得**一半**的王尔德恩惠。
    /// （owner 2026-12-08 削弱：原为 1:1 全额返还，点数 -3 → -2）
    ///
    /// 实现：挂 **`RunStats.OnWildUpgradeBought(int cashSpent)`**（RunStats.cs:376，public static）。
    ///
    /// 为什么换挂点，而不是原来的 `WildNetworkUI.OnUseClicked`：
    ///   · `OnUseClicked` 是 **private static**。原来靠 DeferredPatches + AccessTools 在运行时找方法，
    ///     后来改成属性补丁 —— 玩家实测「选了特质、全花信用点、诊断模式开着」仍然**一行日志都没有**
    ///     ⇒ 这条链压根没被调到（挂点错了），不是补丁内容错。
    ///   · `OnWildUpgradeBought` 自带参数 `cashSpent` = 「这次实际花掉的信用点」
    ///     （由 WildNetworkUI.cs:569-581 算出：全用恩惠付时为 0），且**只在网络升级购买成功时**调用。
    ///   · 因此不必再「Prefix 记现金 → Postfix 相减」那种跨调用配对（别的消费夹在中间就会算错），
    ///     拿到的是原版自己算好的金额。
    ///
    /// 口径（2026-12-08 起）：返还 = `cashSpent / 2`（整数除，向下取整）。
    ///   恩惠抵扣的部分不返（恩惠换恩惠无意义，设计稿说的是「信用点」）；
    ///   免费解锁 cashSpent=0 → 不返，天然幂等。
    /// </summary>
    internal static class BulkRecharge
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBulkRecharge);

        /// <summary>返还比例：花费的信用点只给一半恩惠（owner 2026-12-08 削弱）。</summary>
        internal const int FavorPercent = 50;

        /// <summary>由 DeferredPatches 在读档 / 开门 / 新局时调用（幂等；现已是属性补丁，这里只留接点）。</summary>
        internal static bool EnsureInstalled(string reason)
        {
            return true;
        }

        /// <summary>网络升级买成之后：按实际花掉的信用点**一半**返还王尔德恩惠。</summary>
        internal static void GrantRefund(int cashSpent)
        {
            try
            {
                if (!Active) return;
                if (cashSpent <= 0) return;              // 全用恩惠付 / 免费解锁

                int favor = cashSpent * FavorPercent / 100;   // 2026-12-08：1:1 → 一半
                if (favor <= 0) return;                        // 只花 1 点时一半=0，不返

                var store = PlayerStore.Instance;
                if (store == null) return;

                store.wildFavor += favor;
                // 事件级（只有真买了网络升级才一行），故意不走 DiagSwitch —— 这句是玩家两次反馈
                // 「多充多送没效果」时唯一能定死「补丁到底有没有跑」的证据。
                Debug.Log(Plugin.LogTag + " 多充多送：王尔德网络消费 " + cashSpent
                          + " 信用点 → 恩惠 +" + favor + "（一半，现 " + store.wildFavor + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 多充多送：返恩惠失败 " + e.Message);
            }
        }
    }

    /// <summary>
    /// 多充多送：`RunStats.OnWildUpgradeBought(int cashSpent)` 上的属性补丁。
    /// 原版顺序（WildNetworkUI.cs:581-588）：扣款/扣恩惠 → OnWildUpgradeBought → Unlock → RefreshAll，
    /// 所以 Postfix 在这里拿到的是「钱已经花掉」的准确时点。
    /// </summary>
    [HarmonyPatch(typeof(RunStats), nameof(RunStats.OnWildUpgradeBought))]
    internal static class BulkRechargeOnWildUpgradeBoughtPatch
    {
        private static void Postfix(int cashSpent)
        {
            BulkRecharge.GrantRefund(cashSpent);
        }
    }
}