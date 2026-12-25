using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 流水线（-2，POSITIVE 绿框，cost = 2）：开局获得 1 个破旧的储物协调器 + 3 对破旧的进料斗 / 出料斗。
    ///
    /// owner 2026-12-25 原稿：「开局获得破旧的仓储管理器和三对破旧的进出料斗。」
    ///   · 「仓储管理器」= 游戏官方中文名「储物协调器」（Storage Coordinator，物品 id `storage_coordinator`，
    ///     FurnitureItemDirectory.cs:20 → MachineStorageCoordinator.StorageCoordinator()）。
    ///   · 进料斗 / 出料斗 = `intake_hopper` / `outlet_hopper`（HopperHelper.cs:18/20）；
    ///     「三对」= 各 3 件（3 个进料斗 + 3 个出料斗），发到主物品栏，不预先连线（玩家自己用进料斗对出料斗「使用」来连）。
    ///   · 「破旧」= 原版词条 shabby：`ItemFeatureHelper.SetShabby(item)`（同 ColdShop / 冶炼套件写法）。
    ///
    /// 发放口径（照 ColdShop / 冶炼套件）：
    ///   · 用 `ModHelper.SpawnItem(id)` 造物品（补 uniqueID / permit，玩家真能持有）；
    ///   · 先 `ModHelper.MoveItemToInventory(item)`（void，看 item.parentInventory 判成没成），
    ///     放不下再 `GraphUtils.EmporiumTryAdd` → 后仓 → 垃圾场地面（ColdShop.GiveToStore 同款三级兜底）；
    ///   · 幂等：ModData 里记「已发件数」（0..7）。没放下就销毁该件并停在那一步，**不重复前一件**；
    ///     开门（Plugin.HandleShutterOpened）与 BeginDay 各补一次，直到发齐。
    /// </summary>
    internal static class Pipeline
    {
        internal const string PerkId = "dsp_pipeline";
        private const string GrantedKey = "dsp_pipeline_granted";
        private const string CoordinatorId = "storage_coordinator";
        private const string IntakeId = "intake_hopper";
        private const string OutletId = "outlet_hopper";
        private const int Pairs = 3;

        // 顺序：协调器 → 3 对料斗（进、出交替）。ModData 的「已发件数」按这个顺序推进。
        private static readonly string[] Ids =
        {
            CoordinatorId,
            IntakeId, OutletId,
            IntakeId, OutletId,
            IntakeId, OutletId,
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPipeline);

        /// <summary>开局（或开门/换天/局中拿到）发一套；幂等，按已发件数续发。</summary>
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
                        DiagSwitch.Warn(Plugin.LogTag + " 流水线：造不出 " + Ids[i]);
                        break;
                    }
                    try { ItemFeatureHelper.SetShabby(item); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 流水线：破旧标记失败 " + e.Message); }

                    if (!Place(item))
                    {
                        try { item.Destroy(); } catch { }
                        DiagSwitch.Warn(Plugin.LogTag + " 流水线：第 " + (i + 1) + " 件（" + Ids[i] + "）放不下，下次再补");
                        break;
                    }
                    given = i + 1;
                    try { ModData.SetInt(GrantedKey, given); } catch { }
                }

                if (given >= Ids.Length)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 流水线：已发 " + Ids.Length + " 件（1 储物协调器 + 3 对进/出料斗，破旧）（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 流水线：开局发放失败 " + e.Message);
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

        /// <summary>换天补发（没发齐时继续）。</summary>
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
