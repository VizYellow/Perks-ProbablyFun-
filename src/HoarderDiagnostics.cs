using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 诊断：「囤积癖的 3 个杂物堆」在新开局里到底放没放下、放进哪个容器、有没有在后续步骤里被挤掉。
    ///
    /// 玩家反馈（B 站 Zoe，2026-11-24）：「用星际迷航这个特性，有一个走私垃圾桶+冷品店+冶炼+囤积癖的组合，
    /// 进入游戏后囤积癖的三个杂物堆没有刷新在物品栏里。」
    ///
    /// 反编译核对过的事实：
    ///   · 新开局顺序（`EmporiumEntry.cs:388-392`）：
    ///     `StartNewGame()` → `HandleNewGamePerkBeforeItems()`（杂物堆在这一步放）
    ///     → `AddStartingItem()`（我们所有开局发货在这一步）→ `HandleSkipIntro()` → `HandleNewGamePerk()`
    ///   · `PlaceHoarderPiles`（`DebrisHelper.cs:268-306`）把 3 个杂物堆塞进 `EmporiumEntry.invElement`，
    ///     重叠的物品先 `Expel` 再最后 `EmporiumTryAdd` 塞回去，放不下时自己也 `EmporiumTryAdd`。
    ///   · 原版 `hoarder` 定义没有 `incompatiblePerks`（`StartingPerkList.cs:648-656`），
    ///     所以星际迷航的 `SanitizePerkList` 不会把它当冲突删掉。
    ///   · `StartingPerk.IsHoarder()` 读的是 `PlayerStore.startingPerks`，而 `StartNewGame`（PlayerStore.cs:844）
    ///     把 `NewGameData.startingPerks` 整个赋给它 —— 星际迷航在 Prefix 里注入，所以到这里一定看得到。
    ///
    /// 也就是说按代码这条路应该通。那问题只可能出在「放的时候失败」或「放完又被挤掉」，
    /// 所以两边各打一条日志（判据一律看 `parentInventory`，和灯牌那次同一个口径）。
    /// </summary>
    internal static class HoarderDiag
    {
        internal static bool HoarderActive()
        {
            try { return StartingPerk.IsHoarder(); } catch { return false; }
        }

        /// <summary>物品栏里的杂物堆（返回 -1 = 拿不到物品栏）。</summary>
        internal static int CountInInventory(List<string> seen)
        {
            try
            {
                var inv = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.invElement : null;
                if (inv == null) return -1;
                foreach (var it in inv.childItems)
                {
                    if (it == null || it.identifier == null) continue;
                    if (!it.identifier.StartsWith("debris_pile", StringComparison.Ordinal)) continue;
                    if (seen != null) seen.Add(it.identifier);
                }
                return seen != null ? seen.Count : 0;
            }
            catch { return -1; }
        }

        /// <summary>扫全店，把每个杂物堆的宿主容器打出来。返回找到的个数。</summary>
        /// <remarks>
        /// 2026-12-22 PERF-LOG-01：本局只真正扫一次。`GetAllOwnedItems()` 递归扫 10 个库存、
        /// 还要 new List，而 `Report` 会被同一个开局步骤反复触发（多特质 mod 下上百次）。
        /// 标记是**纯内存标量、不复位**：诊断默认关，重启即清；也绝不写存档。
        /// 返回 0 = 这次没扫（不是「一个都没找到」）；唯一调用方 `Report` 不看返回值。
        /// </remarks>
        private static bool _pilesDumped;

        internal static int DumpAllPiles(string tag)
        {
            if (_pilesDumped) return 0;
            // 先置位再扫：扫失败（下面 catch）也不再重试，避免每触发一次就刷一条 WARN
            _pilesDumped = true;
            try
            {
                int found = 0;
                var where = new List<string>();
                foreach (var it in EmporiumEntry.Instance.GetAllOwnedItems())
                {
                    if (it == null || it.identifier == null) continue;
                    if (!it.identifier.StartsWith("debris_pile", StringComparison.Ordinal)) continue;
                    found++;
                    where.Add(it.identifier + " -> "
                              + (it.parentInventory != null ? it.parentInventory.GetType().Name : "无宿主"));
                }
                if (found > 0 || tag != null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 囤积癖诊断[" + tag + "]：全店共找到 " + found
                                     + " 个杂物堆（" + string.Join("；", where.ToArray()) + "）");
                }
                return found;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 囤积癖诊断[" + tag + "]：扫全店失败 " + e.Message);
                return -1;
            }
        }

        internal static void Report(string stage)
        {
            // 2026-12-22 PERF-LOG-01：本方法是 `HandleNewGamePerkBeforeItems` /
            // `HandleNewGamePerk` 的**无条件 Postfix**，多特质 mod 环境下上百次触发。
            // 闸必须在第一行：`DiagSwitch.Log` 是参数先求值再判开关，下面 `HoarderActive()`
            // 要读 PlayerStore.startingPerks、`CountInInventory()` 要遍历主物品栏全格、还要
            // 拼串/Join，最后字符串却被丢掉 —— 全白算。对齐 `Trait34.cs:103` 的写法。
            // 已核对：本方法只读状态（PlayerStore.Instance / startingPerks / invElement.childItems），
            // 不写存档、不改任何字段，所以整段都能安全留在门控之后。
            if (!DiagSwitch.Enabled) return;          // 默认关：玩家侧零输出、零遍历、零分配
            try
            {
                if (PlayerStore.Instance == null) return;
                bool hoarder = HoarderActive();
                var seen = new List<string>();
                int inInv = CountInInventory(seen);
                DiagSwitch.Log("囤积癖诊断[" + stage + "]：hoarder=" + hoarder
                          + "，物品栏里的杂物堆 " + inInv + " 个"
                          + (seen.Count > 0 ? "（" + string.Join("、", seen.ToArray()) + "）" : ""));
                if (hoarder && inInv >= 0 && inInv < 3) DumpAllPiles(stage);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 囤积癖诊断[" + stage + "]：失败 " + e.Message);
            }
        }
    }

    /// <summary>第一步：杂物堆刚放完（原版 `HandleNewGamePerkBeforeItems`）。</summary>
    [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerkBeforeItems))]
    internal static class HoarderPileAfterPlacePatch
    {
        private static void Postfix() { HoarderDiag.Report("放完"); }
    }

    /// <summary>第二步：`AddStartingItem`（我们的开局发货）跑完之后 —— 用来区分「放的时候就没成」
    /// 和「放完被后面的开局发货挤掉」。</summary>
    [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerk))]
    internal static class HoarderPileAfterAllPatch
    {
        private static void Postfix() { HoarderDiag.Report("新开局全部跑完"); }
    }
}
