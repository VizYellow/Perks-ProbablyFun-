using System;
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

        /// <summary>开局/局中「一次性发放」标记（2026-12-21 审查 P2-4：旧实现无幂等键，心灵重编程器移除再装可重复拿）。</summary>
        private const string GrantedKey = "dsp_zero_cost_granted";

        internal static void Setup()
        {
            // 幂等：新开局 / 雄星壮志 / 心灵重编程器都会走到这里 —— 同一存档只发一次。
            if (ModData.GetBool(GrantedKey, false)) return;
            // ① 150 点犯罪嫌疑度
            try
            {
                var sec = PlayerStore.Instance?.secData;
                if (sec != null)
                {
                    sec.CommitCrime(CrimeId, CrimeSuspicion);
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

            // ② 一批赃物
            foreach (var (id, count) in Loot)
            {
                GrantStolen(id, count);
            }
            ModData.SetBool(GrantedKey, true);
        }

        private static void GrantStolen(string itemId, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var item = ModHelper.SpawnItem(itemId);
                if (item == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 零元购：生成失败 " + itemId);
                    continue;
                }
                StolenHelper.InitStolenItem(item, StolenHeat);
                ModHelper.MoveItemToInventory(item);
                if (item.parentInventory == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 零元购：赃物没放进去 " + itemId);
                }
            }
            DiagSwitch.Log(Plugin.LogTag + " 零元购：发放赃物 " + itemId + " ×" + count);
        }
    }
}


