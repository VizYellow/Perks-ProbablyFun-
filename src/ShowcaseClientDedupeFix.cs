using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 原版 bug：展示柜一次吸引来的多个客户可能**撞同一个 identifier**，被
    /// `StoreClientManager.ClientGenCheck` 的去重逻辑删掉，于是「扩建展柜之后橱窗客人反而少来一个」。
    ///
    /// 完整因果（反编译核实，`_dump\game_now\_global\`）：
    ///   ① `PlayerStore.GetShowcaseTypeVisitorCount()`：扩建展柜 = 档位 +1/+2
    ///      （`ShowcaseI/II` 各 +1），档位 = 一次能同时招待几个「品类」。
    ///   ② `ShowcaseHelper.GetDisplayCaseType()`：取价值最高的 N 个品类（N = ①）。
    ///   ③ `ShowcaseHelper.CreateClientByStockType(type)` 按品类挑客户 id，可是**同族品类共享同一个池
    ///      且池里常常只有一个 id**：
    ///        WEAPON | ARMOR | AMMUNITION → t1WeaponClientIds   = { "scavenger" }
    ///                                    → t2WeaponClientIds   = { "selfDefenseEnthusiast" }
    ///                                    → t3WeaponClientIds   = { "privateSecurityContractor" }
    ///        SUBSTANCE                   → t1SubstanceClientIds = { "desperateAddict" }
    ///        MATERIAL | MODULE | ENERGY_CELL | TOOL → 高价值时固定 "lowerInventor"
    ///      ⇒ 展示柜里同时摆武器 + 护甲 + 弹药（三个品类、三个访客档）时，
    ///        三次都返回 "scavenger"，得到**三个同 id 的客户**。
    ///   ④ `StoreClientManager.ClientGenCheck()`（`StoreClientManager.cs:188` 每次生成完调用）
    ///      用 `HashSet<string> seenIdentifiers` 把同 identifier 的第 2、3…个客户
    ///      `<color=yellow>Removed duplicate client` 直接删掉 ⇒ **净少 2 个客人**。
    ///      （装修只是把开局吸引力顶到 400（250 + RENOVATION1 的 150），更容易落到固定单 id 分支，
    ///        提高了撞 id 概率；它不是独立原因。）
    ///
    /// 修法（只动「展示柜吸引来的」客户，完全不碰原版其它去重规则）：
    ///   `ClientGenCheck` 的 **Prefix** 里，把重复的展示柜客户（判据 `attractedType != null`，
    ///   该字段只有 `ShowcaseHelper.HandleDisplayCase()` 会给）临时改成唯一 identifier，
    ///   让 HashSet 认不出重复；**Postfix** 立刻还原成真 id。
    ///   这样三个同族客户都保留下来，且之后所有按 identifier 查表的逻辑（显示名、对话、冷却记账）
    ///   看到的仍是原 id。
    ///
    /// ⚠ 只在**真的出现重复**时才动手（无重复时零开销、零行为改变）；每次动手打一行日志。
    /// </summary>
    internal static class ShowcaseClientDedupeFix
    {
        private const string TempPrefix = "__dsp_dup_";

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.ClientGenCheck))]
        internal static class KeepDuplicateShowcaseClientsPatch
        {
            /// <summary>本帧被临时改名的客户（Postfix 用来还原）。</summary>
            private static readonly List<KeyValuePair<StoreClient, string>> _renamed =
                new List<KeyValuePair<StoreClient, string>>();

            private static void Prefix(StoreClientManager __instance)
            {
                _renamed.Clear();
                try
                {
                    var stack = __instance != null ? __instance.clientStack : null;
                    if (stack == null || stack.Count == 0) return;

                    // 先收集「非展示柜客户」已经占用的 id（这些必须维持原版去重，我们不动）
                    var taken = new HashSet<string>();
                    for (int i = 0; i < stack.Count; i++)
                    {
                        var c = stack[i];
                        if (c == null || string.IsNullOrEmpty(c.identifier)) continue;
                        if (IsShowcaseClient(c)) continue;
                        taken.Add(c.identifier);
                    }

                    // 再扫展示柜客户：同 id 的第 2 个及以后 → 临时改名（保留队列里的每一位）
                    int dup = 0;
                    for (int i = 0; i < stack.Count; i++)
                    {
                        var c = stack[i];
                        if (c == null || string.IsNullOrEmpty(c.identifier)) continue;
                        if (!IsShowcaseClient(c)) continue;
                        if (taken.Contains(c.identifier))
                        {
                            string realId = c.identifier;
                            c.identifier = TempPrefix + dup + "_" + realId;
                            _renamed.Add(new KeyValuePair<StoreClient, string>(c, realId));
                            dup++;
                        }
                        else
                        {
                            taken.Add(c.identifier);
                        }
                    }

                    if (dup > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 展示柜客人去重修复：保留 " + dup
                                       + " 个撞 id 的橱窗客户（原版会把它们删掉）");
                    }
                }
                catch (Exception e)
                {
                    _renamed.Clear();
                    DiagSwitch.Warn(Plugin.LogTag + " 展示柜客人去重修复：Prefix 失败 " + e.Message);
                }
            }

            private static void Postfix()
            {
                try
                {
                    // 立刻还原真 id（必须在原方法体已经跑完去重之后）
                    for (int i = 0; i < _renamed.Count; i++)
                    {
                        var pair = _renamed[i];
                        if (pair.Key != null) pair.Key.identifier = pair.Value;
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 展示柜客人去重修复：还原 id 失败 " + e.Message);
                }
                finally
                {
                    _renamed.Clear();
                }
            }

            /// <summary>是不是「展示柜吸引来的」客户：`attractedType` 只有 HandleDisplayCase 会写。</summary>
            private static bool IsShowcaseClient(StoreClient c)
            {
                try { return c != null && !string.IsNullOrEmpty(c.attractedType); }
                catch { return false; }
            }
        }
    }
}