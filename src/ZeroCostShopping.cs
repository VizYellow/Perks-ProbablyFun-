using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 零元购（0 点）：
    ///   ① 开局获得 150 点犯罪嫌疑度（真的写进 SecData 的销赃记录）
    ///   ② 初始拥有一批赃物（面值约 300 信用点，全部带 STOLEN_TAG）
    ///
    /// 相关原版接口：
    ///   · SecData.CommitCrime(string crimeID, int amount) —— 记罪（FENCING = 非法持有赃物）
    ///   · StolenHelper.InitStolenItem(item, forcedHeat)   —— 打赃物标记（forcedHeat 是"热度"）
    ///   · GetTotalTraffickingCrimes() = 四类走私 + 销赃的金额合计，≥50 才会开始排盘查
    /// </summary>
    internal static class ZeroCostShopping
    {
        private const int CrimeSuspicion = 150;
        private const string CrimeId = "FENCING";        // 非法持有（赃物）
        private const int StolenHeat = 50;               // 赃物热度（STOLEN_VALUE_INT）

        // 面值合计 300，四个品类各来一点：
        //   奢侈品 neuroactive_perfume 150
        //   酒     nudka                85
        //   日用品 toilet_paper 25 + toothpaste 15 = 40
        //   食物   galaxy_blend         25
        private static readonly (string id, int count)[] Loot =
        {
            ("neuroactive_perfume", 1),   // 奢侈品：神经活性香水 150
            ("nudka", 1),                 // 酒：私酿 85
            ("toilet_paper", 1),          // 日用品：卫生纸 25
            ("toothpaste", 1),            // 日用品：牙膏 15
            ("galaxy_blend", 1),          // 食物：银河拼配咖啡 25
        };

        /// <summary>全部发完的一次性标记（2026-12-21 审查 P2-4 加的幂等键）。</summary>
        private const string GrantedKey = "dsp_zero_cost_granted";
        /// <summary>记罪只做一次：部分发放失败后重试时不重复 CommitCrime。</summary>
        private const string CrimeKey = "dsp_zero_cost_crime_given";
        /// <summary>每件赃物一个键：重试时只补没放下的那几件，不会把已放下的再发一遍。</summary>
        private const string LootKeyPrefix = "dsp_zero_cost_loot_";
        /// <summary>有一次发放没放完 → 每天开门再试（只由我们自己置位，老存档不会被误补发）。</summary>
        private const string PendingKey = "dsp_zero_cost_pending";

        internal static void Setup()
        {
            try
            {
                // 幂等：新开局 / 雄星壮志 / 心灵重编程器 / 每日补发都会走到这里 —— 同一存档全发完就不再发。
                if (ModData.GetBool(GrantedKey, false)) return;

                // ① 150 点犯罪嫌疑度（只记一次）
                if (!ModData.GetBool(CrimeKey, false))
                {
                    try
                    {
                        var sec = PlayerStore.Instance?.secData;
                        if (sec != null)
                        {
                            sec.CommitCrime(CrimeId, CrimeSuspicion);
                            ModData.SetBool(CrimeKey, true);
                            DiagSwitch.Log(Plugin.LogTag + " 零元购：记入 " + CrimeId + " " + CrimeSuspicion
                                      + "（当前走私/销赃合计 " + sec.GetTotalTraffickingCrimes() + "）");
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 零元购：secData 为空，记罪失败");
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 零元购：记罪失败 " + e.Message);
                    }
                }

                // ② 一批赃物：逐件记发放标记；放不下就销毁孤儿（不留没宿主的空气物品），等下次重试。
                int index = 0;
                int failed = 0;
                for (int li = 0; li < Loot.Length; li++)
                {
                    var (id, count) = Loot[li];
                    for (int c = 0; c < count; c++)
                    {
                        string key = LootKeyPrefix + index;
                        index++;
                        if (ModData.GetBool(key, false)) continue;
                        if (GrantStolen(id)) ModData.SetBool(key, true);
                        else failed++;
                    }
                }

                if (failed == 0)
                {
                    ModData.SetBool(GrantedKey, true);
                    ModData.SetBool(PendingKey, false);
                }
                else
                {
                    ModData.SetBool(PendingKey, true);
                    DiagSwitch.Log(Plugin.LogTag + " 零元购：还有 " + failed
                              + " 件赃物没放下（已销毁孤儿），下次开门再补");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 零元购：发放失败 " + e.Message);
            }
        }

        /// <summary>造一件赃物并试着放下。只有「真放下」（parentInventory != null）才算成功。</summary>
        private static bool GrantStolen(string itemId)
        {
            var item = ModHelper.SpawnItem(itemId);
            if (item == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 零元购：生成失败 " + itemId);
                return false;
            }
            try { StolenHelper.InitStolenItem(item, StolenHeat); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 零元购：打赃物标记失败 " + itemId + " " + e.Message); }

            string where = null;

            // ① 主物品栏（原版官方入口）
            try { ModHelper.MoveItemToInventory(item); } catch { }
            if (item.parentInventory != null) where = "物品栏";

            // ② 商店自己的容器（和 BeerHallOrator.GrantAtStart 同一套三级兜底）
            if (where == null)
            {
                try { GraphUtils.EmporiumTryAdd(item); } catch { }
                if (item.parentInventory != null) where = "商店容器";
            }

            if (where != null)
            {
                DiagSwitch.Log(Plugin.LogTag + " 零元购：发放赃物 " + itemId + "（" + where + "）");
                return true;
            }

            // 都放不下 → 销毁孤儿（造出来没宿主 = 空气，还会被 GetAllItems 扫到）
            try { item.Destroy(); } catch { }
            DiagSwitch.Warn(Plugin.LogTag + " 零元购：赃物 " + itemId + " 放不进物品栏/商店容器，已销毁，下次重试");
            return false;
        }

        /// <summary>上次没放完（开局物品栏没就绪 / 满了）→ 每天开门再试一次；幂等靠上面那几个键。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayRetryPatch
        {
            private static void Postfix()
            {
                if (!ModData.GetBool(PendingKey, false)) return;
                if (!StartingOptions.Has(StartingOptions.PerkZeroCost)) return;
                Setup();
            }
        }
    }
}
