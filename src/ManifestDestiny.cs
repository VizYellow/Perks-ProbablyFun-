using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 昭昭天命（-2，绿，花 2 点）—— 2026-11-21 国家特质设计稿「美国」。
    ///
    /// owner 原文（照抄）：
    ///   昭昭天命 Manifest Destiny -2
    ///   获得和天数相等的幸运，至多50。初始获得所有甜食各一份。
    ///
    /// 反编译核实：
    ///   · 幸运 = `PlayerStore.Instance.healthData.luck`（HealthData.cs:54 `public int luck`；
    ///     彩票 / 刮刮乐 / 幸运液体都读 `HealthData.GetLuck()`）。本特质的贡献 = min(dayCounter, 50)：
    ///     每天 +1，第 50 天封顶。用 ModData 记「已经加了多少」做幂等增量（换天 / 读档 / 开局都会对账），
    ///     特质被移除（心灵重编程器）时目标归 0，把之前加的扣回 —— 与礼拜日「蒙福 ±7」同款口径。
    ///   · ModData 是 PlayerStore.modData（PlayerStore.cs:48 的公开字段，随存档序列化），
    ///     新开一局 PlayerStore 重建 → 自动归零，不存在跨局残留。
    ///   · 甜食 = 游戏里 5 种 TREAT 类型（FoodItemDirectory.cs 里 SetGameItemType("TREAT")）：
    ///     beis_icecream（冰淇淋）/ soda_red（汽水）/ energy_drink（能量饮料）/
    ///     cat_bar（猫咪巧克力棒）/ li_eat_snackbar（轻食能量棒）。
    /// </summary>
    internal static class ManifestDestiny
    {
        private const int LuckCap = 50;
        private const string AppliedKey = "dsp_manifest_destiny_luck";

        private static readonly string[] TreatIds =
        {
            "beis_icecream", "soda_red", "energy_drink", "cat_bar", "li_eat_snackbar"
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkManifestDestiny);

        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; } catch { return 0; } }
        }

        /// <summary>把幸运按「天数（封顶 50）」对账到当前值；特质失效时目标为 0（扣回）。</summary>
        internal static void Reconcile(string reason)
        {
            try
            {
                // 下限夹 0：装修（Renovation）现在不再把 dayCounter 压成负数（2026-12-09 重做，
                // 第一周 = 第 1..7 天），这里保留 Mathf.Max(0, …) 是纯防御 ——
                // 万一别的特质/存档把天数写成负数，幸运也不会被倒扣。
                int target = Active ? Mathf.Max(0, Mathf.Min(Today, LuckCap)) : 0;
                int applied = ModData.GetInt(AppliedKey, 0);
                if (target == applied) return;

                var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                if (hd == null) return;

                hd.luck += target - applied;
                ModData.SetInt(AppliedKey, target);
                DiagSwitch.Log(Plugin.LogTag + " 昭昭天命：" + reason + "，幸运按天数 " + applied + " → " + target
                          + "（当前 " + hd.luck + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 昭昭天命：调幸运失败 " + e.Message);
            }
        }

        /// <summary>开局发所有甜食各一份（5 种）。</summary>
        internal static void GrantTreats()
        {
            if (!Active) return;
            try
            {
                int made = 0;
                foreach (var id in TreatIds)
                {
                    try
                    {
                        var item = ItemSpawner.Spawn(id);
                        if (item == null)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 昭昭天命：造不出甜食 " + id);
                            continue;
                        }
                        // ⚠ 同 §60：`MoveItemToInventory` 是 void，只有 `parentInventory != null` 才算真放下。
                        try { ModHelper.MoveItemToInventory(item); } catch { }
                        if (item.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(item); } catch { } }
                        if (item.parentInventory != null)
                        {
                            made++;
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 昭昭天命：甜食 " + id + " 没放进任何容器（仓库满？），已销毁");
                            try { item.Destroy(); } catch { }
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 昭昭天命：发甜食 " + id + " 失败 " + e.Message);
                    }
                }
                DiagSwitch.Log(Plugin.LogTag + " 昭昭天命：开局发了 " + made + " 种甜食");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 昭昭天命：发甜食失败 " + e.Message);
            }
        }

        /// <summary>换天时对账（每天 +1 幸运，封顶 50）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { Reconcile("换天"); }
        }
    }
}
