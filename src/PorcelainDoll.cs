using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 瓷娃娃（3 点，红）：出门时会受到重伤。在受伤时受到 5% 交易惩罚。（owner 2026-12-05 设计稿）
    ///
    ///   ① 出门重伤：`MapUIManager.Travel(location)`（MapUIManager.cs:172，外出黑屏转场的唯一入口，
    ///      配给站 / 垃圾场 / 任何店外地点都走它）Prefix 调原版
    ///      `HealthData.ReceiveMajorWound()`（HealthData.cs:160-167，woundState += 5、不稳定、Notify）。
    ///      每次出门一发重伤；伤口自然恢复走原版 HandleNightlyWound（稳定后 -4/晚）。
    ///   ② 受伤时交易 -5%：`woundState > 0`（受伤中）时，成交价 / 展示价朝**不利于玩家**的方向
    ///      缩 5%（我方买 → ×1.05；我方卖 → ×0.95）。方向判定照 `Trait34.CornerPlayerBuys()`
    ///      的修正口径（SELLNBUY 按物品归属分流）。挂价与敏锐嗅觉同两条（GetNegociatedValue /
    ///      GetCurrentValue），本特质做反向缩放。
    /// </summary>
    internal static class PorcelainDoll
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPorcelainDoll);

        private const float PenaltyPct = 5f;

        // ---------------------------------------------------------------- ① 出门重伤

        [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.Travel))]
        internal static class OutingWoundPatch
        {
            private static void Prefix(AfterhourLocation location)
            {
                if (!Active || location == null) return;
                try
                {
                    HealthData.ReceiveMajorWound();
                    DiagSwitch.Log(Plugin.LogTag + " 瓷娃娃：出门 → 受到重伤（woundState="
                              + PlayerStore.Instance.healthData.woundState + "，目的地 " + location.Id + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 瓷娃娃：出门受伤失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 受伤时交易 -5%

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        internal static class DealPricePatch
        {
            private static void Postfix(ref long __result, GameItem __instance)
            {
                Adjust(ref __result, "实价", __instance);
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        internal static class ShowPricePatch
        {
            private static void Postfix(ref long __result, GameItem __instance)
            {
                Adjust(ref __result, "展示价", __instance);
            }
        }

        private static void Adjust(ref long value, string where, GameItem item)
        {
            try
            {
                if (!Active || value <= 0) return;
                var store = PlayerStore.Instance;
                if (store == null || store.healthData == null) return;
                if (store.healthData.woundState <= 0) return;      // 只在受伤时罚

                bool? buys = PlayerBuys(item);
                if (buys == null) return;                          // 判不出方向 → 不动

                long adjusted = buys.Value
                    ? (long)Math.Round(value * (1.0 + PenaltyPct / 100.0))    // 我方买：多付 5%
                    : (long)Math.Round(value * (1.0 - PenaltyPct / 100.0));   // 我方卖：少收 5%
                if (adjusted < 0) adjusted = 0;
                if (adjusted != value)
                {
                    // ⚠ 每次价格计算都走这里（GetCurrentValue/GetNegociatedValue 被 UI 每帧调用）
                    // ⇒ Enabled 前置，关着诊断时连字符串拼接都不执行（2026-12-07 审核 0.9.815 发现）。
                    if (DiagSwitch.Enabled)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 瓷娃娃：" + where + "（受伤 " + store.healthData.woundState
                                  + "）" + (buys.Value ? "买" : "卖") + "价 " + value + " → " + adjusted);
                    }
                }
                value = adjusted;
            }
            catch { }
        }

        /// <summary>我方在这笔里是买方吗（含 SELLNBUY 按归属分流，同 Trait34.CornerPlayerBuys 修正版）。</summary>
        private static bool? PlayerBuys(GameItem item)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return null;
                var inst = store.currentClientInstance;
                if (inst == null) return null;
                var bp = inst.GetClientBlueprint();
                if (bp == null) return null;
                var intent = bp.clientIntent;
                bool owned = true;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { owned = true; }
                if (intent == StoreClient.ClientIntent.SELL) return !owned ? true : (bool?)null;
                if (intent == StoreClient.ClientIntent.BUY) return owned ? false : (bool?)null;
                if (intent == StoreClient.ClientIntent.SELLNBUY) return owned ? false : true;
                return null;
            }
            catch { return null; }
        }
    }
}
