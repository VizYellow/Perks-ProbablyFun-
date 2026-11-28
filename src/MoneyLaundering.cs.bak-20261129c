using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 洗钱（`dsp_money_laundering`，-2 点，owner 2026-11-28 最终版）：
    ///   ① 开局 +210 信用点、+2100 债务（自建 ModData 账本，不滚利息；
    ///      **原版没有可复用的债务余额/还款 API** —— `PlayerStore.GetLoan()`/`PaidLoan()` 是空方法体
    ///      （PlayerStore.cs:2440-2446），`loanValue/dayUntilLoan`（:82/:79）只是高利贷剧情的演示字段、
    ///      由 `LoanPanelUIManager.OpenUI`（:33-46）展示合同，没有还款入口；`StoreUIManager.OpenDebtsUI()`
    ///      （StoreUIManager.cs:629-631）是空方法；`StartingPerkList.DEBT` 只有 id 常量无工厂）。
    ///   ② 「还债」= 夜间服务里挂一条自建服务（照 Vendetta「专业人士」的写法挂 `StoreService`），
    ///      勾选并结束当夜时由原版扣费（`PlayerStore.EndNight` :1730-1742：`playerCash -= item.cost`），
    ///      我们在扣费之后的 Postfix 里按**每次触发**消债：
    ///      · 债务 -= 本次还的金额（服务价格），不低于 0；
    ///      · 消除等额罪证：`secData.evidenceLevel = max(0, evidenceLevel - 本次还的金额)`
    ///        （owner 明确：罪证 = 可用证据数值，SecData.cs:38，不是 crimeAmount 犯罪记录）；
    ///      · 王尔德恩惠 +300（固定值，不是 1:1 也不是 ×40）：`wildFavor += 300`（PlayerStore.cs:62）。
    ///   ③ 服务价格 = 一次还多少：默认 100，超过债务余额时自动降到余额（还清即止，不为负）。
    /// </summary>
    internal static class MoneyLaundering
    {
        internal const int StartCash = 210;
        internal const int StartDebt = 2100;
        internal const int FavorPerRepay = 300;
        internal const int DefaultRepayAmount = 100;

        internal const string ServiceId = "DSP_DEBT_REPAY";
        private const string DebtKey = "dsp_ml_debt";

        /// <summary>
        /// 一次性初始化标记。⚠ 不能拿 DebtKey==0 当「已初始化」判据：
        /// 债务还清后 Debt 会归零，再走 GrantAtStart（真实路径 = 还清后被心灵重编程器删掉再加回，
        /// 走单发派发 :883）会被误判成「没发过」→ 重发 +210 现金/+2100 债务（2026-11-28 全量审计的真 bug）。
        /// 调用点：开局 OnNewGame 一次 + 单发派发（重编程器）；读档/开门不调，读档不会重发。
        /// </summary>
        private const string GrantedKey = "dsp_ml_granted";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMoneyLaundering);

        // ---------------------------------------------------------------- 账本

        internal static int Debt
        {
            get { try { return Math.Max(0, ModData.GetInt(DebtKey, 0)); } catch { return 0; } }
            private set { try { ModData.SetInt(DebtKey, Math.Max(0, value)); } catch { } }
        }

        /// <summary>开局：+210 现金、+2100 债务。幂等靠独立的一次性 bool 键（不能拿 DebtKey==0 判，还清后会归零）。</summary>
        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            try
            {
                // 迁移兜底：0.9.785 已开局但没这个标记的老档，若债务还挂着（DebtKey!=0）就视为已发
                if (ModData.GetInt(DebtKey, 0) != 0 && !ModData.GetBool(GrantedKey, false))
                {
                    try { ModData.SetBool(GrantedKey, true); } catch { }
                    Debug.Log(Plugin.LogTag + " 洗钱：老档迁移——检测到债务 " + ModData.GetInt(DebtKey, 0)
                              + " 且无 granted 标记，记为已发放");
                }
                if (ModData.GetBool(GrantedKey, false)) return;    // 已经初始化过，不重复加
                if (ModData.GetInt(DebtKey, 0) == 0 && !ModData.GetBool(GrantedKey, false))
                {
                    // 无法区分「新档」和「0.9.785 已还清的老档」：前者该发，后者会误发一次（仅局中重编程器路径会走到）
                    Debug.Log(Plugin.LogTag + " 洗钱：（注意：本档 DebtKey=0 且无 granted 标记，"
                              + "若非新档可能是 0.9.785 已还清档的迁移盲区）");
                }
                var store = PlayerStore.Instance;
                if (store == null) return;
                store.playerCash += StartCash;
                Debt = StartDebt;
                ModData.SetBool(GrantedKey, true);
                Debug.Log(Plugin.LogTag + " 洗钱：开局 +" + StartCash + " 信用点，债务 " + StartDebt + "（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 洗钱：开局初始化失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 夜间服务入口

        /// <summary>把「还债」服务挂进夜间服务表（照 Vendetta 专业人士的写法，幂等）。价格随债务余额自动收口。</summary>
        internal static void EnsureSetup(string reason)
        {
            if (!Active) return;
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                StoreService svc = null;
                foreach (var s in services)
                {
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }

                int debt = Debt;
                int cost = Math.Min(DefaultRepayAmount, debt);   // 还清即止，不为负
                if (cost <= 0) cost = 0;                          // 债务清了服务仍挂着但价格 0（不再生效）

                if (svc == null)
                {
                    services.Add(new StoreService
                    {
                        id = ServiceId,
                        // 复用特质自己的文案键，不新增 CSV 键（文案那边只有 name/description 两键）
                        displayName = Txt.Get("dsp_money_laundering_name"),
                        description = "",
                        cost = cost,
                        unlocked = true,
                        introduced = true,
                        isUsing = false,
                        isMandatory = false,
                        tooltip = "dsp_money_laundering_description",
                    });
                    Debug.Log(Plugin.LogTag + " 洗钱：夜间服务挂上「还债」（每次 " + cost + "，当前债务 " + debt + "，" + reason + "）");
                }
                else if (svc.cost != cost)
                {
                    svc.cost = cost;
                    Debug.Log(Plugin.LogTag + " 洗钱：还债价格随债务更新 → " + cost + "（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 洗钱：挂服务失败 " + e.Message);
            }
        }

        /// <summary>
        /// 每次「还债」触发（服务被勾选且结束当夜、原版已扣费之后）：
        /// 债务 -= 本次金额（不低于 0）；罪证（evidenceLevel）-= 等额；王尔德恩惠 +300 固定。
        /// 挂 `PlayerStore.EndNight` 的 Postfix，此时 :1738 的 `playerCash -= item.cost` 已执行。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightRepayPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;

                    var svc = StoreService.FindServiceByID(ServiceId);
                    if (svc == null || !svc.unlocked || !svc.isUsing) return;

                    int paid = svc.cost;
                    if (paid <= 0) return;

                    int debtBefore = Debt;
                    int newDebt = Math.Max(0, debtBefore - paid);
                    Debt = newDebt;

                    int clearedEvidence = Math.Min(paid, Math.Max(0, store.secData != null ? store.secData.evidenceLevel : 0));
                    if (store.secData != null && clearedEvidence > 0)
                    {
                        store.secData.evidenceLevel = Math.Max(0, store.secData.evidenceLevel - paid);
                    }

                    store.wildFavor += FavorPerRepay;

                    Debug.Log(Plugin.LogTag + " 洗钱：还债 " + paid + " 信用点 —— 债务 " + debtBefore + " → " + newDebt
                              + "，消除罪证 " + clearedEvidence + "（evidenceLevel 剩 "
                              + (store.secData != null ? store.secData.evidenceLevel : -1) + "）"
                              + "，王尔德恩惠 +" + FavorPerRepay + "（现 " + store.wildFavor + "）");

                    // 还清后把服务价格收到 0，避免再扣；下次 EnsureSetup 会同步
                    if (newDebt <= 0 && svc.cost > 0)
                    {
                        svc.cost = 0;
                        Debug.Log(Plugin.LogTag + " 洗钱：债务已还清，还债服务价格置 0");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 洗钱：还债结算失败 " + e.Message);
                }
            }
        }

        /// <summary>每天开门再确认一次服务存在且价格跟债务走（读档后服务表重建，照 Vendetta 口径）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try { EnsureSetup("每日确认"); } catch { }
            }
        }
    }
}
