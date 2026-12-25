using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 故障机器（"The Defect"，-1，POSITIVE 绿框，cost = 1）：开局获得破旧的自学习质量、效率、性能模组各一件。
    ///
    /// owner 2026-12-25 原稿：「故障机器 the defect -1：开局获得破旧的自学习质量、效率、性能模组各一件。」
    ///   · 三件模组 id：`system_module_quality` / `system_module_efficiancy` / `system_module_performance`
    ///     （ModuleDirectory.cs:70-72，注意原版把 efficiency 拼成了 efficiancy）；
    ///   · 「自学习」= 原版模组效果 `MODULE_EFFECT_LEARNING_ALGORITHM`（mech_module_effect_learning_algorithm_name），
    ///     入口 `ModuleEffectHelper.AddEffectToModule(item, "MODULE_EFFECT_LEARNING_ALGORITHM")`
    ///     → 它的 onCreateAction 会调 `InitLearningAlgo(item)`：把该模组本来的正向属性折成上限（×2），
    ///     当前加成清零，之后每次使用 +1 直至上限；
    ///   · 「破旧」= `ItemFeatureHelper.SetShabby(item)`。
    ///
    /// 发放：ModHelper.SpawnItem → 加自学习效果 → SetShabby → 放主物品栏（失败依次走商店容器/后仓/垃圾场地面）。
    /// 幂等：ModData 里记「已发件数」（0..3），没放下就销毁该件、停在那一步，开门 / BeginDay 再补。
    /// </summary>
    internal static class DefectMachine
    {
        internal const string PerkId = "dsp_the_defect";
        private const string GrantedKey = "dsp_the_defect_granted";
        private const string LearningEffectId = "MODULE_EFFECT_LEARNING_ALGORITHM";

        private static readonly string[] Ids =
        {
            "system_module_quality",
            "system_module_efficiancy",
            "system_module_performance",
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkDefectMachine);

        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            try
            {
                int given = ModData.GetInt(GrantedKey, 0);
                if (given >= Ids.Length) return;

                for (int i = given; i < Ids.Length; i++)
                {
                    var item = ModHelper.SpawnItem(Ids[i]);
                    if (item == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 故障机器：造不出 " + Ids[i]);
                        break;
                    }

                    // 先加「自学习算法」效果（AddEffectToModule 的 onCreateAction 会把基础加成折成学习上限），
                    // 再打破旧词条。
                    try { ModuleEffectHelper.AddEffectToModule(item, LearningEffectId); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 故障机器：加自学习算法失败 " + e.Message); }
                    try { ItemFeatureHelper.SetShabby(item); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 故障机器：破旧标记失败 " + e.Message); }

                    if (!Place(item))
                    {
                        try { item.Destroy(); } catch { }
                        DiagSwitch.Warn(Plugin.LogTag + " 故障机器：第 " + (i + 1) + " 件（" + Ids[i] + "）放不下，下次再补");
                        break;
                    }
                    given = i + 1;
                    try { ModData.SetInt(GrantedKey, given); } catch { }
                }

                if (given >= Ids.Length)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 故障机器：已发 3 件（破旧 + 自学习 质量/效率/性能模组各一件）（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 故障机器：开局发放失败 " + e.Message);
            }
        }

        /// <summary>放进店里：主物品栏 → 商店容器 → 后仓 → 垃圾场地面。</summary>
        private static bool Place(GameItem item)
        {
            if (item == null) return false;
            try { ModHelper.MoveItemToInventory(item); } catch { }
            if (item.parentInventory != null) return true;
            try { GraphUtils.EmporiumTryAdd(item); } catch { }
            if (item.parentInventory != null) return true;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry != null && entry.backInvinvElement != null && GraphUtils.TryAcceptAll(entry.backInvinvElement, item) == 0)
                    return true;
                if (entry != null && entry.afterhourInventory != null && GraphUtils.TryAcceptAll(entry.afterhourInventory, item) == 0)
                    return true;
            }
            catch { }
            return item.parentInventory != null;
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                GrantAtStart("换天补发");
            }
        }
    }
}
