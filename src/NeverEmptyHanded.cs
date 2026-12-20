using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 贼不走空（-1，绿）：**离开夜间地点时，左/右口袋里至少有一个是空的**，就发 15 信用点。
    ///
    /// 口径（owner 2026-11-27 定稿，方向 1）：
    ///   · **不看这一趟有没有收获**，也不数物品件数 —— 旧实现按「身上容器件数变多」判，
    ///     玩家把战利品全塞背包时会被判成「满载而归」，反而不发；
    ///   · **背包格不算口袋**（`afterhourPocketSlotInvBackpack` 不计入，也不看它空不空）；
    ///   · 只数：左手口袋 `afterhourPocketSlotInvLeft`、右手口袋 `afterhourPocketSlotInvRight`，
    ///     以及本模组「拾荒无人机」的额外口袋 #3/#4；
    ///   · `_traveled` 仍然保留：**只有真的到达过夜间地点**才算「出过门」
    ///     （防止「只是开门看地图又回来」白拿 15）；置位在 `OnArrivedAtLocation`、结算后复位。
    /// </summary>
    internal static class NeverEmptyHanded
    {
        private const int Reward = 15;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNeverEmptyHanded);

        /// <summary>
        /// 是否真的触发过一次**真实出行**（到达了某个夜间地点）。
        ///
        /// ⚠ 2026-11-14 修「离开店铺也能得钱（偷自家钱）」：置位点放在
        /// `ModHook.OnAfterhourArriveLate`（真过了 `Travel()` 的 guard 并黑屏到达地点之后），
        /// 不再放 `MapUIManager.Travel` 的 Postfix —— 后者在原方法提前 return 时也会跑。
        /// </summary>
        private static bool _traveled;

        /// <summary>读档 / 换局时清掉「本趟出过门」标记（2026-12-21 审查 P2-2：静态标记跨档残留会白给 +15）。</summary>
        internal static void ResetSession() { _traveled = false; }

        /// <summary>新开局也清一次（OnNewGameStarted 回调，签名 Action&lt;string&gt;）。</summary>
        internal static void ResetOnNewGame(string scenarioId) { _traveled = false; }

        /// <summary>
        /// 到达夜间地点：**只置位 `_traveled`**（这趟算「出过门」）。
        /// 2026-11-27 起不再记件数快照（旧行为的「收获判定」已整体删除）。
        /// </summary>
        internal static void OnArrivedAtLocation(string locationId)
        {
            if (!Active) return;
            try
            {
                _traveled = true;
                DiagSwitch.Log(Plugin.LogTag + " 贼不走空：已到达 " + locationId + "（回店时按空口袋判定）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 贼不走空：到达处理失败 " + e.Message);
            }
        }

        /// <summary>回店结算：真的出过门 + 左/右口袋（或无人机 #3/#4）至少一个空 → +15。</summary>
        internal static void OnReturnedStore()
        {
            if (!Active) return;
            try
            {
                if (!_traveled)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 贼不走空：这一趟没有出发到任何夜间地点（只是出门就回来），不发奖励");
                    return;
                }
                _traveled = false;

                int pockets = PocketCount();
                int used = UsedPocketCount();
                if (pockets <= 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 贼不走空：没有可用的夜间口袋，不触发");
                    return;
                }
                if (used >= pockets)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 贼不走空：口袋全满（" + used + "/" + pockets + "），不触发");
                    return;
                }

                var store = PlayerStore.Instance;
                if (store == null) return;
                store.ModCash(Reward);
                try { store.AddNightLog(Txt.Get("dsp_never_empty_log"), "8f8a6a"); } catch { }
                StoreUIManager.Instance?.Notify(Txt.Get("dsp_never_empty_notify"));
                DiagSwitch.Log(Plugin.LogTag + " 贼不走空：回店时有空口袋（空 " + (pockets - used) + "/" + pockets
                          + "，背包格不计），+" + Reward + " 信用点");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 贼不走空：结算失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 口袋

        /// <summary>当前有几个「夜间口袋」：左/右口袋（基础 2 个）+ 拾荒无人机 #3/#4。**不含背包格。**</summary>
        private static int PocketCount()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return 0;
            int n = 0;
            if (entry.afterhourPocketSlotInvLeft != null) n++;
            if (entry.afterhourPocketSlotInvRight != null) n++;
            if (ScavDronePockets.Active)
            {
                if (ScavDronePockets.ExtraPocket3 != null) n++;
                if (ScavDronePockets.ExtraPocket4 != null) n++;
            }
            return n;
        }

        /// <summary>已经被占用的口袋数（同样只看左/右口袋 + 无人机 #3/#4）。</summary>
        private static int UsedPocketCount()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return 0;
            int n = 0;
            if (Filled(entry.afterhourPocketSlotInvLeft)) n++;
            if (Filled(entry.afterhourPocketSlotInvRight)) n++;
            if (ScavDronePockets.Active)
            {
                if (Filled(ScavDronePockets.ExtraPocket3)) n++;
                if (Filled(ScavDronePockets.ExtraPocket4)) n++;
            }
            return n;
        }

        private static bool Filled(GameSlotInventory slot)
        {
            try { return slot != null && slot.childItem != null; }
            catch { return false; }
        }
    }
}