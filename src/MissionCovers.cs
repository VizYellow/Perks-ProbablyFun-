using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 碟中谍（2 点，黄）：收尾人、销毁罪证的价格和效果减半；受调查时每天调查进度额外 +1。
    /// （owner 2026-12-05 设计稿；2026-12-05 二次修正：收尾人 = 销毁罪证，CRIMINEL_NETWORK 是另一条服务；
    ///   2026-12-07 三条口径变更：原「调查进度不会因嫌疑归零而消失」→ **「受调查时每天调查进度额外增加 1 点」**）
    ///
    ///   ① 价格减半：夜间服务「收尾人」= `WILD_FIXER`（StoreService.cs:52），挂
    ///      `PlayerStore.UpdateServiceCost`（PlayerStore.cs:1232）的 **Postfix（Priority.High →
    ///      在「人力成本」的 ×1.35 之后跑）**。原版每晚从 WILD_FIXER_FEE[tier] 重算 ⇒ ×0.5 幂等。
    ///
    ///   ② 效果减半：收尾人就是**销毁罪证**的服务。每次使用会调 `SecData.OnFixerUsed()`
    ///      （SecData.cs:120-138）：按 WILD_FIXER_PERCENT[tier] 百分比 + WILD_FIXER_FLAT[tier] 固定值
    ///      逐项把 `crimeAmount[i]` 减下去。这里 Prefix/Postfix 把**实际减掉的量**减半：
    ///        · Prefix：记每项 crimeAmount 的当前值；
    ///        · 原版跑完后，算出每项被减掉的 delta，把 delta 减半（即只销毁一半罪证），
    ///          写回 `crimeAmount[i] = 原值 − delta/2`。
    ///
    ///   ③ 受调查时每天调查进度 +1：`SecData.OnNewDay()`（SecData.cs:143-215）在
    ///      `totalCrimeValue >= 100`（= 正在被调查）时按罪名总值分档给 `evidenceLevel` 加 2/6/9/12/20/33，
    ///      我们在这个每日增长之后**再加 1 点**（判据与原版一致：债权 ≥ 100、evidenceLevel ≥ 0 且未满 100）。
    ///      ⚠ 原「ResetCrime 保进度」补丁已按新口径删除（两者语义相反）。
    /// </summary>
    internal static class MissionCovers
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMissionCovers);

        private const string FixerId = "WILD_FIXER";

        // ---------------------------------------------------------------- ① 收尾人价格减半

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.UpdateServiceCost))]
        [HarmonyPriority(Priority.High)]   // 必须**晚于**「人力成本」的 ×1.3（默认优先级），合成才稳定
        internal static class ServiceCostPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var services = PlayerStore.Instance?.storeService;
                    if (services == null) return;

                    for (int i = 0; i < services.Count; i++)
                    {
                        var s = services[i];
                        if (s == null || s.id != FixerId) continue;
                        // 每晚 UpdateCost 都从 WILD_FIXER_FEE[tier] 重算 → 这里 ×0.5 幂等
                        int v = (int)Math.Round(s.cost * 0.5f);
                        if (v != s.cost)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 碟中谍：收尾人费用 " + s.cost + " → " + v);
                            s.cost = v;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 碟中谍：收尾人减价失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 收尾人销毁效果减半

        [HarmonyPatch(typeof(SecData), nameof(SecData.OnFixerUsed))]
        internal static class FixerEffectHalfPatch
        {
            private static System.Collections.Generic.List<int> _before;

            private static void Prefix(SecData __instance)
            {
                if (!Active || __instance.crimeAmount == null) { _before = null; return; }
                _before = new System.Collections.Generic.List<int>(__instance.crimeAmount);
            }

            private static void Postfix(SecData __instance)
            {
                if (_before == null || __instance.crimeAmount == null) { _before = null; return; }
                try
                {
                    int n = Math.Min(_before.Count, __instance.crimeAmount.Count);
                    for (int i = 0; i < n; i++)
                    {
                        int orig = _before[i];
                        int now = __instance.crimeAmount[i];
                        int destroyed = orig - now;
                        if (destroyed <= 0) continue;
                        // 只保留一半销毁量：写回 原值 − delta/2
                        int keep = orig - destroyed / 2;
                        if (keep < 0) keep = 0;
                        __instance.crimeAmount[i] = keep;
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 碟中谍：收尾人销毁效果减半");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 碟中谍：收尾人效果减半失败 " + e.Message);
                }
                _before = null;
            }
        }

        // ---------------------------------------------------------------- ③ 受调查时每天调查进度 +1
        //
        // owner 2026-12-07 口径变更：原来是「调查进度不会因嫌疑归零而消失」（保护性），
        //   **现在改成「受调查时每天调查进度额外增加 1 点」**（主动加速 = 代价）。两者互斥，
        //   原来的 `ResetCrime` 保进度补丁已删除。
        //
        // 原版口径（反编译 SecData.cs:143-215 `OnNewDay`）：
        //   `totalCrimeValue >= 100`（= 正在被调查）时按罪名总值分档 `evidenceLevel += 2/6/9/12/20/33`，
        //   再叠 SEC_TRUSTED ×0.5 / SEC_PRIORITY ×1.5 / SEC_WATCHLIST ×1.2 / UL_PETITION ×1.5，
        //   满 100 就 `SendOfficer()`。我们只在这个已有的每日增长之后**再加 1 点**。
        [HarmonyPatch(typeof(SecData), nameof(SecData.OnNewDay))]
        internal static class ExtraEvidencePerDayPatch
        {
            private static void Postfix(SecData __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    // 「受调查」判据与原版完全一致：totalCrimeValue >= 100
                    // （原版 < 100 时既不清算也不增长）
                    if (__instance.GetTotalCrimeValue() < 100) return;
                    if (__instance.evidenceLevel < 0) return;      // 负数 = 原版的「免调查」状态

                    int before = __instance.evidenceLevel;
                    if (before >= 100) return;                     // 已满，原版会自己派治安官

                    __instance.evidenceLevel = before + 1;
                    if (__instance.evidenceLevel >= 100)
                    {
                        __instance.evidenceLevel = 100;
                    }
                    if (DiagSwitch.Enabled)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 碟中谍：受调查，调查进度额外 +1（"
                                       + before + " → " + __instance.evidenceLevel + "）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 碟中谍：调查进度 +1 失败 " + e.Message);
                }
            }
        }
    }
}
