using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 第五共和国（1，红，送 1 点）—— 2026-11-21 国家特质设计稿「韩国」。
    ///
    /// owner 原文（照抄）：
    ///   第五共和国 The 5th Republic 1
    ///   每周都会出现“治安部预算增加”事件。出现“治安部预算增加”事件的当天一定会有突击检查。
    ///
    /// 反编译核实：
    ///   · 「治安部预算增加」= `sec_budget_increase`（`OperationListSec.BudgetIncrease()`，OperationListSec.cs:98；
    ///     StoreOperationManager.cs:34 也把它列进 operationBlueprints）。激活用
    ///     `StoreStation.Instance.storeEventManager.ActivateEvent(OperationListSec.BudgetIncrease(), force: true)`
    ///     （StoreEventManager.cs:176）。
    ///   · 「突击检查」= 治安部**检查员客户**：`StoreClientList.CreateInspectionClient(personality)`
    ///     （StoreClientList.cs:2776，`clientIntent = INSPECTION`，非可辞退、不可逮捕），
    ///     原版自己也是这么排的（`StoreClientManager.HandleInspectionClient()`，:717-745 → `AddClient(...)`）。
    ///
    /// ⛔ 2026-11-23 修掉的真 bug（玩家 Kaen 报「治安部预算增加后一开门就失败（遭栽赃）」）：
    ///   旧实现用的是 `PlayerStore.SetupWaitingClient("sec")` —— 那个 id 走的是
    ///   `StoreClientListMorning.CreateSecLeader()`（:26-44），它的对话末尾直接
    ///   `PlayerStore.Instance.ExecuteGameOver("sec")`，是 **SEC_IMMEDIATE_ARREST 那条 -100 声望的枪决队**，
    ///   不是检查。于是每周那天一开门就必死（玩家看到的就是「遭栽赃」），和声望/调查进度都无关。
    ///   现在改成排一名检查员（跟原版检查同一条路），并做当天去重。
    /// </summary>
    internal static class FifthRepublic
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFifthRepublic);

        private const string InspectionDayKey = "dsp_fifth_republic_inspection_day";
        private const string InspectorIdentifier = "securityInspector";

        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; } catch { return 0; } }
        }

        private static bool IsWeeklyDay() => Active && Today > 0 && Today % 7 == 0;

        /// <summary>每周这天：激活「治安部预算增加」事件 + 当天排一名治安部检查员（突击检查）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!IsWeeklyDay()) return;
                ActivateBudgetEvent();
                QueueInspection();
            }
        }

        private static void ActivateBudgetEvent()
        {
            try
            {
                var mgr = StoreStation.Instance != null ? StoreStation.Instance.storeEventManager : null;
                if (mgr == null) return;
                if (mgr.IsEventActive("sec_budget_increase")) return;
                mgr.ActivateEvent(OperationListSec.BudgetIncrease(), force: true);
                Debug.Log(Plugin.LogTag + " 第五共和国：本周激活「治安部预算增加」事件");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 第五共和国：激活事件失败 " + e.Message);
            }
        }

        /// <summary>
        /// 诊断（不改行为）：开门时如果治安部已经在 -100 档，原版 `OnLateShutterOpen` 会自己排枪决队
        /// （`SEC_IMMEDIATE_ARREST` → `SetupWaitingClient("sec")`）。那条是**原版机制**，
        /// 玩家再报「开门就失败」时，日志里这一行能把它和我们的突击检查区分开。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnLateShutterOpen))]
        internal static class ShutterDiagnosticPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    if (!StoreReputation.IsPerkUnlocked("SEC_IMMEDIATE_ARREST")) return;
                    Debug.Log(Plugin.LogTag + " 第五共和国：治安部已在 -100 档（SEC_IMMEDIATE_ARREST），"
                              + "这次开门的枪决队是原版机制，不是本模组的突击检查");
                }
                catch { }
            }
        }

        /// <summary>当天排一名治安部检查员（突击检查）。一天只排一次，已有检查员就不重复排。</summary>
        private static void QueueInspection()
        {
            try
            {
                // 「美丽新世界」的仁爱部根本不检查 → 两个特质同时选时以美丽新世界为准
                if (NewWorld.Active) return;

                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (mgr == null) return;

                int today = Today;
                if (ModData.GetInt(InspectionDayKey, -1) == today) return;   // 今天已经排过

                if (mgr.clientStack != null)
                {
                    foreach (var c in mgr.clientStack)
                    {
                        if (c != null && c.identifier == InspectorIdentifier) { ModData.SetInt(InspectionDayKey, today); return; }
                    }
                }

                int personality = 0;
                try { personality = store.secData != null ? store.secData.GetInspectorPersonality() : 0; } catch { }

                mgr.AddClient(StoreClientList.CreateInspectionClient(personality));
                ModData.SetInt(InspectionDayKey, today);
                Debug.Log(Plugin.LogTag + " 第五共和国：治安部预算增加日，排入突击检查（检查员 personality=" + personality + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 第五共和国：排检查员失败 " + e.Message);
            }
        }
    }
}
