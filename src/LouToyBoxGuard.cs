using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 卢（`wanted5`）的玩具箱 / 结局保护。
    ///
    /// 玩家 Hua_28328（2026-11-17）：「报亭特性会自动销毁隔夜的报纸，然而我存档里的卢在她玩具箱里
    /// 放了份报纸给我锁坏结局了」；owner 追问：「卢的玩具箱里为什么会有报纸？不应该有啊」。
    ///
    /// 根因（反编译核实）：
    ///   · 卢 = `wanted5`（`StoreClientListWanted.cs:499-517`），她的 `onItemBought` 会把买过的
    ///     **每一件** 物品记进 `storeClientData.louBoughtItemIds`；
    ///   · 玩具箱完全是按这份列表造的（`LouToyBoxHelper.cs:57-58`）：
    ///       louBoughtItemIds 非空 → **整份取代** DEFAULT_TOYS（老虎钳/焊枪/电击器/菜刀）；
    ///   · 结局判定读的也是同一份列表（`Outcome.cs:57-58`）。
    ///   所以只要卢从玩家手里买过一份报纸，箱子里就只剩报纸、炸弹做不成 → 结局被锁到坏线。
    ///
    /// 我们的「报亭」特质是唯一能让顾客收报纸的东西，因此这条锅在我们身上。
    /// 这里做两件事：
    ///   1. （已在新报亭里做）不给卢卖报纸 —— 见 `NewspaperStand.PaperWantedPatch`；
    ///   2. （本文件）**修复已经坏掉的存档**：造箱子之前把列表里的报纸清掉，
    ///      清干净后原版会自动回落到 DEFAULT_TOYS，剧情就能照原样推进。
    /// </summary>
    internal static class LouToyBoxGuard
    {
        private const string PaperId = "newspaper";
        private static int _scrubbed;

        /// <summary>把卢的购买列表里「报纸」这一类清掉（幂等）。返回清掉的条数。</summary>
        private static int ScrubPapers()
        {
            try
            {
                var store = PlayerStore.Instance;
                var data = store != null ? store.storeClientData : null;
                var list = data != null ? data.louBoughtItemIds : null;
                if (list == null || list.Count == 0) return 0;
                int removed = 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    string id = null;
                    try { id = list[i]; } catch { }
                    if (string.IsNullOrEmpty(id)) continue;
                    // 我们的报纸 id 就是 `newspaper`；顺手把带「报纸」字样的变体也清掉，
                    // 免得以后有人给报纸起了新 id 又踩一次。
                    if (id == PaperId || id.IndexOf("newspaper", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        list.RemoveAt(i);
                        removed++;
                    }
                }
                if (removed > 0)
                {
                    _scrubbed += removed;
                    DiagSwitch.Warn(Plugin.LogTag + " 报亭：卢的购买记录里混进了 " + removed
                                     + " 份报纸，已清掉（玩具箱会回落到默认玩具，结局不再被顶掉）");
                }
                return removed;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报亭：清理卢购买记录失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>造玩具箱之前清一次（`LouToyBoxHelper.CreateToyBox`）。</summary>
        [HarmonyPatch(typeof(LouToyBoxHelper), "CreateToyBox")]
        internal static class ToyBoxCreatePatch
        {
            private static void Prefix() => ScrubPapers();
        }

        /// <summary>
        /// 诊断（2026-11-24，玩家「150歲的維尼」：「這模組會導致劇情人物盧取走箱子要送禮物時卡住，
        /// 盧沒有拿出禮物也無法按任何交易按鈕無反應，就直接卡住。」）
        ///
        /// 剧情这条链（反编译 `LouToyBoxHelper.cs:53-140`）：
        ///   · `CreateToyBox()`：拿 `evidence_box` 当容器，内容 = `storeClientData.louBoughtItemIds`
        ///     （为空时回落 `DEFAULT_TOYS`），逐件 `TryAcceptAll`，放不下的 `DestroyIfUnplaced`，
        ///     最后把**实际放进去的件数**写进 `LOU_TOY_COUNT_INT`；
        ///   · `CollectBox()`（卢来收箱子 → 给奖励那一步）：把 `LOU_TOY_COUNT_INT` 和 `LOU_TOY_TAG`
        ///     实际子物件数比较，再结合 `OPENED_TAG` 返回 `Outcome`，**剧情分支就是按这个 Outcome 走的**。
        /// 所以「卡住、什么都没拿出来」只有三类原因，全靠日志区分：
        ///   ① `louBoughtItemIds` 里混了放不进去的 id（会被 DestroyIfUnplaced）→ 实际件数 < 记录件数；
        ///   ② 箱子没成功放到柜台上（`isLouBoxNotPlaced`）→ CollectBox 走 Untouched；
        ///   ③ 箱子里的物件被别的系统搬走/吃掉 → 件数对不上。
        /// </summary>
        [HarmonyPatch(typeof(LouToyBoxHelper), "CreateToyBox")]
        internal static class ToyBoxDiagPatch
        {
            private static void Prefix()
            {
                try
                {
                    var data = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientData : null;
                    var list = data != null ? data.louBoughtItemIds : null;
                    string ids = (list == null || list.Count == 0) ? "（空，用默认玩具）" : string.Join("、", list.ToArray());
                    DiagSwitch.Log(Plugin.LogTag + " 卢玩具箱诊断[造箱前]：louBoughtItemIds 共 "
                              + (list != null ? list.Count : 0) + " 件 → " + ids);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 卢玩具箱诊断：造箱前日志失败 " + e.Message); }
            }

            private static void Postfix(GameItem __result)
            {
                try
                {
                    if (__result == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 卢玩具箱诊断[造箱后]：CreateToyBox 返回 null");
                        return;
                    }
                    int placed = -1;
                    try { placed = __result.GetTagReadonly("LOU_TOY_COUNT_INT").GetInt(); } catch { }
                    int actual = 0;
                    var ids = new List<string>();
                    try
                    {
                        foreach (var it in GraphUtils.FindChildrenType(__result,
                                     (GameItem x) => x.IsTag("LOU_TOY_TAG"), (GameItem _) => true))
                        {
                            actual++;
                            if (it != null) ids.Add(it.identifier);
                        }
                    }
                    catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 卢玩具箱诊断[造箱后]：记录件数=" + placed + "，实际 LOU_TOY_TAG 子物件="
                              + actual + "（" + string.Join("、", ids.ToArray()) + "）");
                    if (placed != actual)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 卢玩具箱诊断：⚠ 记录件数(" + placed + ") ≠ 实际子物件(" + actual
                                         + ")，卢来收箱子时按记录件数判定，会出现「什么都没拿出来」");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 卢玩具箱诊断：造箱后日志失败 " + e.Message); }
            }
        }

        /// <summary>诊断：卢来收箱子（给奖励）那一步到底判成了哪个 Outcome。</summary>
        [HarmonyPatch(typeof(LouToyBoxHelper), nameof(LouToyBoxHelper.CollectBox))]
        internal static class CollectBoxDiagPatch
        {
            private static void Postfix(ref LouToyBoxHelper.Outcome __result)
            {
                try
                {
                    var store = PlayerStore.Instance;
                    var data = store != null ? store.storeClientData : null;
                    GameItem box = null;
                    try
                    {
                        box = EmporiumEntry.Instance.GetAllItems()
                                .Find((GameItem item) => item != null && item.IsTag("LOU_TOY_BOX_TAG"));
                    }
                    catch { }
                    int recorded = -1, actual = 0;
                    bool opened = false;
                    if (box != null)
                    {
                        try { recorded = box.GetTagReadonly("LOU_TOY_COUNT_INT").GetInt(); } catch { }
                        try
                        {
                            actual = GraphUtils.FindChildrenType(box,
                                (GameItem x) => x.IsTag("LOU_TOY_TAG"), (GameItem _) => true).Count;
                        }
                        catch { }
                        try { opened = box.IsTag("OPENED_TAG"); } catch { }
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 卢玩具箱诊断[收箱]：结果=" + __result
                              + "，箱子" + (box != null ? "在" : "不在（已收走）")
                              + "，记录件数=" + recorded + "，实际=" + actual + "，开过=" + opened
                              + "，isLouBoxNotPlaced=" + (data != null && data.isLouBoxNotPlaced));
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 卢玩具箱诊断：收箱日志失败 " + e.Message); }
            }
        }


        /// <summary>读档/开门时也扫一次，让已经躺着的坏档不必等到造箱子才修。</summary>
        internal static void Sweep(string reason)
        {
            int n = ScrubPapers();
            if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 报亭：读档巡检清掉卢购买记录里的 " + n + " 份报告（" + reason + "）");
        }

        internal static int ScrubbedTotal => _scrubbed;
    }
}
