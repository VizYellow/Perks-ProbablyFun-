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
