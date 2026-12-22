using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 洗钱（`dsp_money_laundering`，-1 点）—— **owner 2026-11-30 重做版**。
    ///
    /// owner 稿（现行为，简中原文）：
    ///   在夜间服务中花费信用点会消除等额犯罪嫌疑度。作为一项夜间服务，你可以花费15信用点（随时间增加）来获得两倍的王尔德的恩惠。
    ///
    /// 数值（owner 2026-11-30 定稿）：**初始 15，每 2 天 +1，封顶 999**。
    ///
    /// ## 与旧版的本质区别（重做的原因）
    /// 旧版把自己做成「开局 +210 现金 / +2100 债务 + 一条自建还债夜间服务」，那 2100 **不是原版的债务**
    /// —— 它存在我们自己的 ModData 键里，跟原版债务系统（房贷/高利贷/学前贷）毫无交集，
    /// 玩家在债务界面看不到、原版催收也碰不到。owner 定性：「整个做错掉了」。
    ///
    /// 新版**取消虚构债务**，只保留 owner 稿子里真正要的三件事：
    ///   ① 一条夜间服务「洗钱」；
    ///   ② 花 `cost` 信用点 → 得 `cost × 2` 的王尔德恩惠；
    ///   ③ 消除 `cost` 的犯罪嫌疑度（`SecData.crimeAmount`，走 `DebtSuspicion.ReduceSuspicion`）。
    ///
    /// ## 为什么不复用原版债务字段
    /// 房贷那套 `PlayerStore.isPayingMortgage` / `IsPropertyPaid`（PlayerStore.cs:376-382）
    /// 还完时会走 `OnMortgagePaidOff()`（:4005-4011）：
    ///     isPayingMortgage = false;
    ///     IsPropertyPaid = true;      // ← 白拿店铺
    ///     OnStoreOwned();             // ← 还有这一句
    /// 且 `isPayingMortgage = true` 还会挡住买房入口（:3957）并让原版按周没收货抵债（:2346）。
    /// 洗钱本质是「洗白罪证」，不是「买店铺」，所以**不碰原版房贷字段**。
    ///
    /// ## 服务价格为什么由我们自己每日刷新
    /// 原版 `StoreService.cost` 只在两处变动：难度倍率（StoreService.cs:214-216）与
    /// 网络升级 `cost += 100`（NetworkUpgradeList.cs:201/:224）—— **没有逐日递增机制**。
    /// 所以「随时间加价」由我们在 `BeginDay` 里按 `dayCounter` 重算。
    /// </summary>
    internal static class MoneyLaundering
    {
        /// <summary>初始价格（第 1 天）。</summary>
        internal const int BaseCost = 15;
        /// <summary>每 N 天涨 1 点。</summary>
        internal const int StepDays = 2;
        /// <summary>价格封顶（防长局后期异常）。</summary>
        internal const int MaxCost = 999;
        /// <summary>恩惠倍率：花 cost 得 cost × 这个数。</summary>
        internal const int FavorMultiplier = 2;

        internal const string ServiceId = "DSP_MONEY_LAUNDER";

        /// <summary>旧版的自建债务键 —— 重做后不再使用，只用于清场（见 <see cref="CleanupLegacyDebt"/>）。</summary>
        private const string LegacyDebtKey = "dsp_ml_debt";
        /// <summary>旧版的一次性发放标记，一并清掉，避免老档迁移分支继续跑。</summary>
        private const string LegacyGrantedKey = "dsp_ml_granted";
        /// <summary>「旧版债务已废弃」提示只弹一次。</summary>
        private const string LegacyNoticeKey = "dsp_ml_legacy_notice";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMoneyLaundering);

        /// <summary>当前天数（服务价格按它算）。</summary>
        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 1; } catch { return 1; } }
        }

        /// <summary>
        /// 当前该收多少：第 1 天 = <see cref="BaseCost"/>，之后每 <see cref="StepDays"/> 天 +1，封顶 <see cref="MaxCost"/>。
        /// 例：第 1~2 天 15、第 3~4 天 16、第 5~6 天 17 …
        /// </summary>
        internal static int CurrentCost
        {
            get
            {
                int day = Today;
                if (day < 1) day = 1;
                int steps = (day - 1) / StepDays;
                int cost = BaseCost + steps;
                if (cost > MaxCost) cost = MaxCost;
                if (cost < 1) cost = 1;
                return cost;
            }
        }

        // ---------------------------------------------------------------- 旧版清场

        /// <summary>
        /// 开局 / 单发派发（心灵重编程器）入口 —— **名字沿用旧版**，否则 `StartingOptions.cs:783/:883`
        /// 两处调用点会编译不过。
        ///
        /// 新版**不再发钱、不再生成债务**（owner 2026-11-30 重做：取消虚构债务账本），
        /// 这里只做两件事：清掉旧版残留的虚构债务、把夜间服务挂上。
        /// </summary>
        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            try
            {
                CleanupLegacyDebt(reason);
                EnsureSetup(reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 洗钱：开局初始化失败 " + e.Message);
            }
        }

        /// <summary>
        /// 清掉旧版留下的虚构债务与标记（幂等）。
        ///
        /// 为什么要给提示：玩家升级后会发现「我欠的钱不见了」，不加提示会以为是 bug。
        /// 提示走夜间报告（`PlayerStore.AddNightLog`），每次进游戏最多弹一次。
        /// </summary>
        internal static void CleanupLegacyDebt(string reason)
        {
            try
            {
                int legacyDebt = 0;
                try { legacyDebt = ModData.GetInt(LegacyDebtKey, 0); } catch { }
                bool legacyGranted = false;
                try { legacyGranted = ModData.GetBool(LegacyGrantedKey, false); } catch { }
                if (legacyDebt <= 0 && !legacyGranted) return;

                try { ModData.SetInt(LegacyDebtKey, 0); } catch { }
                try { ModData.SetBool(LegacyGrantedKey, false); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 洗钱：已清理旧版虚构债务 " + legacyDebt
                          + "（重做为纯夜间服务，不再有债务账本，" + reason + "）");

                if (legacyDebt > 0 && ModData.GetBool(LegacyNoticeKey, false) == false)
                {
                    try { ModData.SetBool(LegacyNoticeKey, true); } catch { }
                    try
                    {
                        PlayerStore.Instance?.AddNightLog(
                            Txt.Get("dsp_money_laundering_legacy_notice"), "cc7755");
                    }
                    catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 洗钱：清理旧版债务失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 夜间服务

        /// <summary>把「洗钱」服务挂进夜间服务表（照 Vendetta 专业人士的写法，幂等），价格按天数刷新。</summary>
        internal static void EnsureSetup(string reason)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                // 2026-12-22 TR-02：特质被摘掉（心灵重编程器 / 负面事件）后，`storeService` 是存档字段，
                // 这一行会跟着存档走；原版 EndNight 对 `unlocked && isUsing` 无条件扣钱，效果侧却被
                // `!Active` 挡住 ⇒ 玩家勾着这行就白扣钱。照 `UndergroundTradeService.cs:136-149` /
                // `StablePartnershipToggle.cs:156-169` 的口径：没这个特质就把本模块的行收掉。
                // 幂等（找不到就直接 return）、按 id 精确匹配（不碰别家的行）。
                if (!Active)
                {
                    int removed = 0;
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var row = services[i];
                        if (row == null || row.id != ServiceId) continue;
                        try { services.RemoveAt(i); removed++; } catch { }
                    }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 洗钱：特质已不在，收掉「洗钱」夜间服务 " + removed
                                  + " 行（" + reason + "）");
                    return;
                }

                StoreService svc = null;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }

                int cost = CurrentCost;

                if (svc == null)
                {
                    services.Add(new StoreService
                    {
                        id = ServiceId,
                        // 复用特质自己的文案键（CSV 只有 name / description 两键）
                        displayName = Txt.Get("dsp_money_laundering_name"),
                        description = "",
                        cost = cost,
                        unlocked = true,
                        introduced = true,
                        isUsing = false,
                        isMandatory = false,
                        // 夜间服务面板的 ⓘ 走 LocHelper.GetLocalizedUI(tooltipKey)
                        // （`EndOfDayUIManager.cs:219-223`），查的是游戏 UI 表、不含本 mod 的 CSV 键；
                        // 填 dsp_* 键只会让玩家看到裸键名 → 留空，219 行有 IsNullOrEmpty 守卫，不画 ⓘ。
                        tooltip = "",
                    });
                }
                else
                {
                    if (!svc.unlocked) svc.unlocked = true;
                    // 老存档里这行可能被填过 dsp_* 键（会在 ⓘ 里显示裸键名）→ 清掉，幂等
                    if (!string.IsNullOrEmpty(svc.tooltip)) svc.tooltip = "";
                    if (svc.cost != cost)
                    {
                        int before = svc.cost;
                        svc.cost = cost;
                        DiagSwitch.Log(Plugin.LogTag + " 洗钱：服务价格 " + before + " → " + cost
                                  + "（第 " + Today + " 天，每 " + StepDays + " 天 +1，" + reason + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 洗钱：挂服务失败 " + e.Message);
            }
        }

        /// <summary>
        /// 夜间结算：服务被勾选时，原版已扣过 `playerCash -= item.cost`
        /// （`PlayerStore.EndNight` :1730-1742），这里补做效果：
        ///   · 王尔德恩惠 += cost × 2；
        ///   · 犯罪嫌疑度 -= cost（`DebtSuspicion.ReduceSuspicion`，B1 等额分摊，总额 = min(cost, 合计)）。
        /// **不再改任何债务字段**（旧版的虚构债务已废）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightLaunderPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;

                    // 2026-12-09 owner 新规格：
                    //   1) 洗钱服务本身（勾选时）：花 cost 得两倍王尔德恩惠；
                    //   2) 所有夜间服务花掉的信用点：每一条罪证各减那么多（不是总额分摊，
                    //      也不只算洗钱这一条）。所以「没勾选洗钱服务」时不能提前 return。
                    var svc = StoreService.FindServiceByID(ServiceId);
                    bool ownUsing = svc != null && svc.unlocked && svc.isUsing;
                    int paid = ownUsing ? Math.Max(0, svc.cost) : 0;

                    int favor = 0;
                    if (paid > 0)
                    {
                        favor = paid * FavorMultiplier;
                        store.wildFavor += favor;
                    }

                    // 今晚所有 unlocked && isUsing 服务的费用合计（原版 EndNight 已逐项扣过钱）
                    int totalNight = 0;
                    try
                    {
                        var all = store.storeService;
                        if (all != null)
                        {
                            for (int i = 0; i < all.Count; i++)
                            {
                                var s = all[i];
                                if (s == null || !s.unlocked || !s.isUsing) continue;
                                if (s.cost > 0) totalNight += s.cost;
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 洗钱：统计夜间服务合计失败 " + e.Message);
                        totalNight = 0;
                    }

                    int reduced = 0;
                    if (totalNight > 0)
                    {
                        reduced = DebtSuspicion.ReduceSuspicionEach(
                            totalNight, "洗钱（夜间服务合计 " + totalNight + "）");
                    }

                    // 事件级可见日志：玩家反馈「洗钱没效果」时靠这一行判断
                    if (paid > 0 || reduced > 0)
                    {
                        Debug.Log(Plugin.LogTag + " 洗钱：本笔服务 " + paid + " -> 王尔德恩惠 +" + favor
                                  + "（现 " + store.wildFavor + "）；夜间服务合计 " + totalNight
                                  + " 信用点 -> 每条罪证各减 " + totalNight + "（合计减 " + reduced + "）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 洗钱：夜间结算失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 每天开门：先清旧版虚构债务（读档进入的老档也要清 + 弹一次提示），
        /// 再确认服务存在、价格按天数刷新（读档后服务表会重建，照 Vendetta 口径）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                // CleanupLegacyDebt 本身幂等：键是 0/false 就直接 return，提示有 dsp_ml_legacy_notice 挡着只弹一次
                try { CleanupLegacyDebt("每日刷新"); } catch { }
                try { EnsureSetup("每日刷新"); } catch { }
            }
        }
    }
}
