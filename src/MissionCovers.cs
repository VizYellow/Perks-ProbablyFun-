using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 碟中谍（2 点，黄）：收尾人、销毁罪证的价格和效果减半。调查进度不会因犯罪嫌疑度归零而消失。
    /// （owner 2026-12-05 设计稿；2026-12-05 二次修正：收尾人 = 销毁罪证，CRIMINEL_NETWORK 是另一条服务）
    ///
    ///   ① 价格减半：夜间服务「收尾人」= `WILD_FIXER`（StoreService.cs:52），挂
    ///      `PlayerStore.UpdateServiceCost`（PlayerStore.cs:1232）的 **Postfix（Priority.High →
    ///      在「人力成本」的 ×1.3 之后跑）**。原版每晚从 WILD_FIXER_FEE[tier] 重算 ⇒ ×0.5 幂等。
    ///
    ///   ② 效果减半：收尾人就是**销毁罪证**的服务。每次使用会调 `SecData.OnFixerUsed()`
    ///      （SecData.cs:120-138）：按 WILD_FIXER_PERCENT[tier] 百分比 + WILD_FIXER_FLAT[tier] 固定值
    ///      逐项把 `crimeAmount[i]` 减下去。这里 Prefix/Postfix 把**实际减掉的量**减半：
    ///        · Prefix：记每项 crimeAmount 的当前值；
    ///        · 原版跑完后，算出每项被减掉的 delta，把 delta 减半（即只销毁一半罪证），
    ///          写回 `crimeAmount[i] = 原值 − delta/2`。
    ///
    ///   ③ 调查进度保留：治安官结案（缴款/拒缴两条对话，StoreClientListSecurity.cs:70-95）都会调
    ///      `SecData.ResetCrime()`（SecData.cs:264）把 crimeAmount **和 evidenceLevel 一起清零**。
    ///      Prefix 存 evidenceLevel → Postfix 还原 ⇒ 犯罪嫌疑度归零、调查进度保留。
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
                            Debug.Log(Plugin.LogTag + " 碟中谍：收尾人费用 " + s.cost + " → " + v);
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
                    Debug.Log(Plugin.LogTag + " 碟中谍：收尾人销毁效果减半");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 碟中谍：收尾人效果减半失败 " + e.Message);
                }
                _before = null;
            }
        }

        // ---------------------------------------------------------------- ③ 调查进度保留

        [HarmonyPatch(typeof(SecData), nameof(SecData.ResetCrime))]
        internal static class ResetCrimeKeepEvidencePatch
        {
            private static int _savedEvidence;
            private static bool _saving;

            private static void Prefix(SecData __instance)
            {
                _saving = Active;
                if (_saving)
                {
                    try { _savedEvidence = __instance.evidenceLevel; } catch { _savedEvidence = 0; }
                }
            }

            private static void Postfix(SecData __instance)
            {
                if (!_saving) return;
                _saving = false;
                try
                {
                    if (__instance.evidenceLevel != _savedEvidence)
                    {
                        Debug.Log(Plugin.LogTag + " 碟中谍：嫌疑归零结算，调查进度保留 "
                                  + __instance.evidenceLevel + " → " + _savedEvidence);
                        __instance.evidenceLevel = _savedEvidence;
                    }
                }
                catch { }
            }
        }
    }
}
