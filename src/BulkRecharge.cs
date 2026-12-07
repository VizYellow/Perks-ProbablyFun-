using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 多充多送（-3 点，绿）：在王尔德的人脉网络中每花费一点信用点就获得一点王尔德的恩惠。
    /// （owner 2026-12-05 设计稿）
    ///
    /// 实现：王尔德网络里买东西的唯一扣款点 = `WildNetworkUI.OnUseClicked()`
    /// （WildNetworkUI.cs:560-585，**private** ⇒ 懒挂 + AccessTools.Method 字面量名，
    /// 扫描器放行；同时避开 WildNetworkUI 静态构造在加载期被触发的风险）：
    ///   · 恩惠先抵、不足部分扣信用点 `playerCash -= num`；
    ///   · Prefix 记购买前 playerCash，Postfix 算「实际花的信用点」，1:1 返王尔德恩惠；
    ///   · 用恩惠付掉的部分不返（恩惠换恩惠 = 无意义，spec 说的是「信用点」）；
    ///   · 免费解锁（EnsureUnlocks 之类）不花钱 → 返 0，天然幂等；
    ///   · 王尔德配给站（WildRation）只花恩惠不花信用点 → 不触发。
    /// </summary>
    internal static class BulkRecharge
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBulkRecharge);

        private static int _cashBefore;
        private static bool _loggedFirstCall;

        /// <summary>由 DeferredPatches 在读档 / 开门 / 新局时调用（幂等）。</summary>
        internal static bool EnsureInstalled(string reason)
        {
            // ⚠ 2026-12-07：改成**属性式静态挂载**（见文件末尾 OnUseClickedPatch）。
            //   原来这里在运行时用 AccessTools 找方法再 Patch，玩家实测「选了特质、花了信用点、
            //   诊断模式开着，一行日志都没有」⇒ 运行时那条路根本没生效（找不到方法或懒挂链没跑到）。
            //   属性补丁跟全库 431 个补丁走同一条 PatchAll 路，构建期有 harmony-gate 校验，
            //   不再依赖 DeferredPatches 的调用时机。
            return true;
        }
        private static HarmonyMethod Har(string name)
        {
            return new HarmonyMethod(typeof(BulkRecharge).GetMethod(name,
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
        }

        internal static void BuyPrefix()
        {
            var store = PlayerStore.Instance;
            _cashBefore = store != null ? store.playerCash : 0;
            // 2026-12-07 诊断（一次性）：玩家确认「全花信用点、诊断模式开着、却一行日志都没有」，
            // 这只能说明补丁没跑或 Active=false。这里在**每个会话第一次**被调到时打一行，把
            // 「补丁动了没」与「特质激活没」一次钉死（之后不再打，不刷屏）。
            if (!_loggedFirstCall)
            {
                _loggedFirstCall = true;
                Debug.Log(Plugin.LogTag + " 多充多送：买升级前 Cash=" + _cashBefore
                          + " Active=" + Active + "（本行每会话只打一次，用来判断补丁有没有跑）");
            }
        }

        internal static void BuyPostfix()
        {
            try
            {
                if (!Active) return;
                var store = PlayerStore.Instance;
                if (store == null) return;

                int spent = _cashBefore - store.playerCash;
                if (spent <= 0)
                {
                    // 2026-12-07 诊断：旧版这里**静默 return**，于是「全用恩惠付」和「补丁根本没跑」
                    // 在日志里长得一模一样，谁都没法判断。事件级（只在买网络升级那一下），无条件打一行。
                    Debug.Log(Plugin.LogTag + " 多充多送：本次没花信用点（全恩惠付/免费，现恩惠 "
                              + store.wildFavor + "），按设计不返还");
                    return;
                }

                store.wildFavor += spent;
                // 2026-12-07 玩家两次反馈「多充多送没效果」：这条**故意不走 DiagSwitch**，
                // 它是事件级（只有真买了网络升级才打一行），留着可以一次定死「补丁有没有触发」。
                Debug.Log(Plugin.LogTag + " 多充多送：王尔德网络消费 " + spent
                          + " 信用点 → 恩惠 +" + spent + "（现 " + store.wildFavor + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 多充多送：返恩惠失败 " + e.Message);
            }
        }
    }

    /// <summary>
    /// 多充多送：`WildNetworkUI.OnUseClicked`（购买网络升级的唯一入口）上的属性补丁。
    /// Prefix 记购买前现金，Postfix 按「实际花掉的信用点」1:1 返还王尔德恩惠。
    /// </summary>
    [HarmonyPatch(typeof(WildNetworkUI), "OnUseClicked")]
    internal static class BulkRechargeOnUsePatch
    {
        private static void Prefix() { BulkRecharge.BuyPrefix(); }
        private static void Postfix() { BulkRecharge.BuyPostfix(); }
    }
}
