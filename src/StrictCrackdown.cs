using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 严厉追查（+1，红）：不再出现腐败警察。赃物热度消退速度减半。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 盘查员的"人格"由 `StoreClientList.CreateInspectionClient(int personality, bool fromShowcase)` 决定：
    ///       0 = 常规督查、1 = 可疑的盘查员（对话里会出现「提出贿赂」= 腐败）、2 = 懒惰督查。
    ///     只有 personality == 1 才会出现贿赂选项（见 PerkPatches 心照不宣的实现注释）。
    ///   · 赃物热度：`StolenHelper.UpdateStolenItem(item)` 每晚执行，
    ///     热度 = 标签 `STOLEN_VALUE_INT`，基础衰减 18，
    ///     按违禁等级递减：LOW -2 / MID -4 / HIGH -6 / CRITICAL -8（即衰减 16/14/12/10）。
    ///     归零时清掉 `STOLEN_TAG`，赃物"洗白"。
    ///
    /// 惩罚减半的做法：不能直接改原版方法体，所以 Prefix 记下衰减前的热度，
    /// Postfix 按"原版衰减量的一半"回算目标热度；如果原版这一晚把赃物洗白了，
    /// 而减半后本该还没洗完，就把 `STOLEN_TAG` 和热度补回去。
    ///
    /// 与「心照不宣」（盘查永远是腐败督查）语义相反 → 互相排斥。
    /// </summary>
    internal static class StrictCrackdown
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkStrictCrackdown);

        /// <summary>原版的热度标签。</summary>
        private const string HeatTag = "STOLEN_VALUE_INT";

        /// <summary>原版的赃物标签。</summary>
        private const string StolenTag = "STOLEN_TAG";

        // ---------------------------------------------------------------- 不再出现腐败警察

        [HarmonyPatch(typeof(StoreClientList), "CreateInspectionClient")]
        internal static class NoCorruptInspectorPatch
        {
            private static void Prefix(ref int personality)
            {
                if (!Active) return;
                if (personality != 1) return;      // 1 = 可疑的盘查员（可贿赂 = 腐败）
                personality = 0;                   // 改成常规督查
                DiagSwitch.Log(Plugin.LogTag + " 严厉追查：本次盘查改为常规督查（不出现腐败督查）");
            }
        }

        // ---------------------------------------------------------------- 赃物热度消退减半

        private static GameItem _current;
        private static int _beforeHeat;

        [HarmonyPatch(typeof(StolenHelper), nameof(StolenHelper.UpdateStolenItem))]
        internal static class HeatDecayPatch
        {
            private static void Prefix(GameItem __0)
            {
                if (!Active || __0 == null) return;
                try
                {
                    _current = __0;
                    _beforeHeat = __0.GetTagReadonly(HeatTag).GetInt();
                }
                catch (Exception e)
                {
                    _current = null;
                    Debug.LogWarning(Plugin.LogTag + " 严厉追查：读热度失败 " + e.Message);
                }
            }

            private static void Postfix(GameItem __0)
            {
                if (!Active || __0 == null || __0 != _current) return;
                _current = null;
                try
                {
                    bool stillStolen = __0.IsTag(StolenTag);
                    int after = stillStolen ? __0.GetTagReadonly(HeatTag).GetInt() : 0;
                    int decay = _beforeHeat - after;
                    if (decay <= 0) return;

                    int half = decay / 2;
                    // 玩家 2026-11-16 报：「赃物热度减的很慢，而且始终剩 1」。
                    // 原因：原版一晚可能只退 1 点（热度已经很低时），`decay/2` 取整就是 0 →
                    // 我们把热度按「减半」写回原值，还顺手把 `STOLEN_TAG` 补回来，
                    // 于是永远卡在 1、洗不白。这里让「减半后不足 1 点」的那一晚交还原版（正常洗白）。
                    if (half <= 0) return;
                    int target = _beforeHeat - half;
                    if (target <= 0) return;

                    if (!stillStolen)
                    {
                        __0.EnableTag(StolenTag);
                    }
                    __0.ModifyTag(HeatTag, delegate (TagState state)
                    {
                        state.Enable().SetInt(target);
                    });

                    DiagSwitch.Log(Plugin.LogTag + " 严厉追查：" + __0.identifier + " 热度 " + _beforeHeat
                              + " → 原版 " + after + "，减半后 " + target
                              + "（本晚只退 " + half + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 严厉追查：回算热度失败 " + e.Message);
                }
            }
        }
    }
}
