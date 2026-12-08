using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 让本 mod 的特质也能被「心灵重编程器」（mind_reprogrammer）后续增删。
    ///
    /// 玩家 池无岸 2026-11-15 报：「这个 mod 的特质不支持后续使用心灵重编程器修改」。
    ///
    /// 原版实现（反编译 `MindReprogrammerHelper`）：
    ///   · `RebuildList()` 遍历 `GetEditablePerks()`；
    ///   · `GetEditablePerks()` 只遍历 **`StartingPerkList.AllPerkDefinitions()`**（**只含原版**）并筛 `mindEditable`；
    ///   · `Apply(item, definition)` 对已激活的调 `StartingPerk.RemovePerk(id)`，否则
    ///     `PlayerStore.Instance.startingPerks.Add(definition)`，随后扣 charge、上冷却。
    ///   · 增删之后 `StartingPerk.IsPerkActive(id)` 就跟着变 —— 我们所有钩子都是
    ///     `StartingOptions.Has(id)` 门控（= `ModHelper.IsStartingPerkActive`），所以
    ///     **摘掉 = 钩子自动失效**，不需要额外回滚。
    ///
    /// 所以这里只做两件事：
    ///   1) `GetEditablePerks` 后置：把本 mod 的特质定义追加进列表（原版那份列表永远看不到 mod 特质）；
    ///   2) `OnPerkAdded` 后置：新拿到一个 dsp_* 特质时，补跑它的一次性开局效果
    ///      （复用 `StartingOptions.ApplySinglePerkStartEffect`，雄星壮志周中发放用的同一套派发）。
    /// </summary>
    internal static class MindReprogrammerCompat
    {
        private const string IdPrefix = "dsp_";

        /// <summary>本 mod 的特质定义（含 mod 那份），只挑 dsp_ 前缀的。</summary>
        private static IEnumerable<StartingPerk> ModPerks()
        {
            List<StartingPerk> all = null;
            try { all = StartingPerkList.AllPerkDefinitionsWithMods(); } catch { }
            if (all == null) yield break;
            foreach (var perk in all)
            {
                if (perk == null || perk.id == null) continue;
                // 2026-11-29 加固：前缀判改为 source 判——第三方 mod 复用 dsp_* id 时
                // 定义表里该 id 的对象是后注册者（source=它的 modId），前缀判会误放行，source 判直接挡掉
                if (perk.source != null && perk.source != Plugin.ModId) continue;
                if (!perk.id.StartsWith(IdPrefix, StringComparison.Ordinal)) continue;
                yield return perk;
            }
        }

        [HarmonyPatch(typeof(MindReprogrammerHelper), nameof(MindReprogrammerHelper.GetEditablePerks))]
        internal static class EditablePerksPatch
        {
            private static void Postfix(ref List<StartingPerk> __result)
            {
                try
                {
                    if (__result == null) __result = new List<StartingPerk>();
                    var seen = new HashSet<string>();
                    foreach (var p in __result)
                        if (p != null && p.id != null) seen.Add(p.id);

                    int added = 0, skipped = 0;
                    var skippedIds = new List<string>();
                    foreach (var perk in ModPerks())
                    {
                        if (!perk.mindEditable) continue;     // 注册时已统一置 true
                        // #44（玩家 Zero-Player 2026-11-28）：开局一次性、周中拿到补不出来的特质不给重编。
                        // 原版这类就是 `mindEditable = false`，被 `GetEditablePerks()` 里的
                        // `if (item.mindEditable)`（_global\MindReprogrammerHelper.cs:187）自然筛掉 ——
                        // 我们注册时统一开了 mindEditable（否则连普通特质都重编不了），所以这里补这道名单。
                        if (StartOnlyPerks.Contains(perk.id))
                        {
                            skipped++;
                            skippedIds.Add(perk.id);
                            continue;
                        }
                        // 2026-12-08 owner：「房贷 / 自建房这种要检查当前有没买房什么的」——
                        // 这一类只在**还没处置店铺产权**时才有意义，见 PropertyStateBlocks。
                        if (PropertyStateBlocks(perk.id))
                        {
                            skipped++;
                            skippedIds.Add(perk.id + "(房产已处置)");
                            continue;
                        }
                        if (seen.Contains(perk.id)) continue;
                        __result.Add(perk);
                        seen.Add(perk.id);
                        added++;
                    }
                    if (skipped > 0)
                    {
                        DiagSwitch.Log("心灵重编程器：跳过 " + skipped + " 个开局一次性特质（"
                                  + string.Join("、", skippedIds.ToArray()) + "），它们周中拿到补不出来");
                    }
                    if (added > 0)
                    {
                        DiagSwitch.Log("心灵重编程器：可选特质里追加了 " + added + " 个本 mod 特质");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：追加特质失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 心灵重编程器里**豁免「星」际迷航（`dsp_startrak`）的互斥关系**。
        ///
        /// 玩家报告（2026-12-08）：「这个星际迷航导致心智重编里面的特性全无法添加……也只有下面
        /// 这三个可以添加，也无法移除星际迷航」。
        ///
        /// 根因链（反编译核实）：
        ///   · 星际迷航注册时把**几乎所有特质**都塞进了自己的 `incompatiblePerks`
        ///     （`StartingOptions.StartrakIncompatibles()`，设计上就是「与其他所有特质互斥」）；
        ///   · 原版 `MindReprogrammerHelper.CanApply()` 会调 `FindIncompatibleActivePerk(definition)`，
        ///     而后者**双向**检查：`definition.incompatiblePerks.Contains(active.id)` 以及
        ///     `active.incompatiblePerks.Contains(definition.id)`；
        ///     玩家身上有星际迷航时，第二个判断对几乎所有候选都成立 ⇒ `CanApply` 恒 false ⇒ 全灰。
        ///   · 同时 `Apply()` 移除已激活特质那条路也被 `CanApply` 挡着 ⇒ 连它自己也卸不掉。
        ///
        /// owner 2026-12-08 拍板（方案 A）：**在重编程器这一侧豁免**——互斥是「开局选特质」的概念，
        /// 局内花重编程器重编不该被一个开局特质一票否决。做法：只在判定期间把星际迷航的
        /// `incompatiblePerks` 临时清空（`finally` 还原），离开这个方法就恢复原样，
        /// 开局选特质界面的互斥行为**完全不受影响**。
        /// </summary>
        internal static class StartrakReprogrammerExemption
        {
            /// <summary>判定期间把星际迷航的互斥表摘掉，返回原表（null = 没动过）。</summary>
            internal static List<string> Suppress()
            {
                try
                {
                    if (!StartingPerk.IsPerkActive(StartingOptions.PerkStartrak)) return null;
                    var defs = StartingPerkList.AllPerkDefinitionsWithMods();
                    if (defs == null) return null;
                    foreach (var p in defs)
                    {
                        if (p == null || !string.Equals(p.id, StartingOptions.PerkStartrak, StringComparison.Ordinal)) continue;
                        if (p.incompatiblePerks == null || p.incompatiblePerks.Count == 0) return null;
                        var saved = p.incompatiblePerks;
                        p.incompatiblePerks = null;
                        return saved;
                    }
                }
                catch { }
                return null;
            }

            /// <summary>还原互斥表。</summary>
            internal static void Restore(List<string> saved)
            {
                if (saved == null) return;
                try
                {
                    var defs = StartingPerkList.AllPerkDefinitionsWithMods();
                    if (defs == null) return;
                    foreach (var p in defs)
                    {
                        if (p == null || !string.Equals(p.id, StartingOptions.PerkStartrak, StringComparison.Ordinal)) continue;
                        if (p.incompatiblePerks == null) p.incompatiblePerks = saved;
                        return;
                    }
                }
                catch { }
            }

            [HarmonyPatch(typeof(MindReprogrammerHelper), "CanApply")]
            internal static class CanApplyExemptionPatch
            {
                private static void Prefix(out List<string> __state) { __state = Suppress(); }
                private static void Postfix(List<string> __state) { Restore(__state); }
            }

            /// <summary>
            /// `GetBlockTooltip` 也读互斥表来写「为什么不能选」的提示；
            /// 判定期间同样豁免，否则界面会显示「与『星』际迷航互斥」而实际可以选。
            /// </summary>
            [HarmonyPatch(typeof(MindReprogrammerHelper), "GetBlockTooltip")]
            internal static class BlockTooltipExemptionPatch
            {
                private static void Prefix(out List<string> __state) { __state = Suppress(); }
                private static void Postfix(List<string> __state) { Restore(__state); }
            }
        }

        /// <summary>
        /// 依赖**房产状态**的特质闸门：这些只在「还没处置店铺产权」时才有意义。
        ///
        /// owner 2026-12-08：「房贷 / 自建房这种要检查当前有没买房什么的」。
        ///   · 房贷 `dsp_mortgage`   —— 已在还贷 / 已买断 ⇒ 再背一次 7000 贷款没有意义（还会把期数重置）；
        ///   · 自建房 `dsp_self_built` —— 同上；它会把 `rentValue` 归零，正在还贷的存档会被搅乱。
        ///
        /// 判据全部用原版 `PlayerStore` 的字段（psdec 反编译核实存在，且我们自己就在读写）：
        ///   `IsPropertyPaid`（买断后为 true）、`isPayingMortgage`（正在还贷）。
        /// 原版那几个房租类特质（`bad_lease` / `prime_real_estate`）**不是** mindEditable，
        /// 根本不会出现在重编程器列表里，不需要额外处理。
        /// </summary>
        private static bool PropertyStateBlocks(string perkId)
        {
            if (string.IsNullOrEmpty(perkId)) return false;
            if (!string.Equals(perkId, StartingOptions.PerkMortgage, StringComparison.Ordinal)
                && !string.Equals(perkId, StartingOptions.PerkSelfBuilt, StringComparison.Ordinal))
            {
                return false;
            }
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                if (store.IsPropertyPaid) return true;        // 已买断（买断本身会结局，保险起见仍挡）
                if (store.isPayingMortgage) return true;      // 正在还房贷
            }
            catch { }
            return false;
        }

        [HarmonyPatch(typeof(MindReprogrammerHelper), "OnPerkAdded")]
        internal static class PerkAddedPatch
        {
            private static void Postfix(string perkId)
            {
                if (string.IsNullOrEmpty(perkId)) return;
                if (!perkId.StartsWith(IdPrefix, StringComparison.Ordinal)) return;
                try
                {
                    DiagSwitch.Log("心灵重编程器：拿到特质 " + perkId + "，补跑它的开局效果");
                    StartingOptions.ApplySinglePerkStartEffect(perkId, "心灵重编程器");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：补跑 " + perkId + " 开局效果失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(MindReprogrammerHelper), "OnPerkRemoved")]
        internal static class PerkRemovedPatch
        {
            private static void Postfix(string perkId)
            {
                if (string.IsNullOrEmpty(perkId)) return;
                if (!perkId.StartsWith(IdPrefix, StringComparison.Ordinal)) return;
                DiagSwitch.Log("心灵重编程器：摘掉特质 " + perkId
                          + "（钩子类立刻失效；一次性发放的物品/改动不会回收）");
            }
        }
    }
}
