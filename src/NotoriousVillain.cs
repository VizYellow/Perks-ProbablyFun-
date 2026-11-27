using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 知名恶棍（owner 定稿：界面显示 **-1**（花 1 点），但必须是**红特质**）：
    ///   注册口径 cost = 1 + type = NEGATIVE —— 显示 -1，框是红的，且它自己算进「中性/负面」。
    ///   「开局时每个中性或负面特质使你额外获得 30 信用点。本特质被视为负面特质。」
    ///
    /// 统计口径：新游戏里选中的所有特质（原版 + 本模组），凡 type 不是 POSITIVE 的，每个 +30。
    /// 本特质自身是 NEGATIVE，所以它自己也算一份。
    ///
    /// ⚠ 2026-11-15 修（玩家 伊尔果）：「伪人：机械飞升」的预设带「治安部声望 -15」这类负面特质，
    /// 别的 mod 的预设能吃知名恶棍的钱、它不能。根因：我们只在 `OnNewGameStarted` 里数
    /// `NewGameData.startingPerks`，而别的 mod 往运行列表里补预设特质可能**晚于**这个时点。
    /// 修法：
    ///   ① 统计优先用「运行时生效列表」`PlayerStore.startingPerks`（所有 mod 最终都加到这里），
    ///     空了才回退 `NewGameData.startingPerks`；
    ///   ② 改成「按已发过的人数补差」——开门时再算一次，只补发新增的那几个（幂等，不会重复发）。
    /// </summary>
    internal static class NotoriousVillain
    {
        internal const int CreditPerPerk = 35;   // owner 2026-11-27 加强：30 → 35（历史：40 → 30 → 35）

        private const string GrantedKey = "dsp_villain_granted_n";
        private static int _grantedN = -1;   // 内存缓存（新开档时 ResetSession 清掉）

        /// <summary>
        /// 这个特质在这一局里算不算生效。
        /// ⚠ 2026-11-16：不能只看 `PlayerStore.startingPerks`（`ModHelper.IsStartingPerkActive` 就只看它）——
        /// 玩家 648324476 报了「选了 74 个天赋、18 个中性/负面却一分钱没拿到」，那种情况下
        /// 运行时列表还没把选中的特质全填进去（或压根还没建好）→ `Has()` 恒 false →
        /// GrantAtStart 在门口就 return 了，连日志都没有。
        /// 现在两边都看：运行时列表**或** `NewGameData` 里出现就算生效。
        /// </summary>
        internal static bool Active
        {
            get
            {
                try { if (StartingOptions.Has(StartingOptions.PerkNotoriousVillain)) return true; } catch { }
                try
                {
                    var data = NewGameData.Instance;
                    var list = data != null ? data.startingPerks : null;
                    if (list != null)
                    {
                        foreach (var p in list)
                        {
                            if (p != null && p.id == StartingOptions.PerkNotoriousVillain) return true;
                        }
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>
        /// 数一下这一局选中的中性/负面特质有几个（含本特质）。
        ///
        /// ⚠ 2026-11-16 修（玩家 648324476：「开局选了 74 个天赋，11 中立 7 负面（含知名恶棍），
        /// 一分钱没收到，应该 18×30 = 540」）：以前**只取一个列表** ——
        /// `PlayerStore.startingPerks` 非空就用它，空了才回退 `NewGameData.startingPerks`。
        /// 但装了别的 mod / 一次选很多特质时，两份列表内容可能不一样：运行时那份也许只有
        /// 原版真正实例化过的几个（甚至只剩 POSITIVE），数出来就是 0 或很少 →
        /// 打一条「没数到中性/负面特质，跳过」→ 一分不给。
        /// 现在改成**两个列表取并集**（按 id 去重，任一处判为非 POSITIVE 就算），并打出明细便于排查。
        /// </summary>
        internal static int CountNeutralOrNegative()
        {
            try
            {
                var seen = new HashSet<string>();
                var counted = new List<string>();
                CountFrom(PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null, seen, counted);
                CountFrom(NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null, seen, counted);

                if (counted.Count > 0)
                {
                    Debug.Log(Plugin.LogTag + " 知名恶棍：中性/负面特质 " + counted.Count + " 个 ["
                              + string.Join(",", counted.ToArray()) + "]");
                }
                return counted.Count;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 知名恶棍：统计特质失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>从一份列表里收集「非 POSITIVE」的特质 id（POSITIVE 不收；已收过的跳过）。</summary>
        private static void CountFrom(List<StartingPerk> src, HashSet<string> seen, List<string> into)
        {
            if (src == null) return;
            foreach (var perk in src)
            {
                if (perk == null || string.IsNullOrEmpty(perk.id)) continue;
                if (perk.type == StartingPerk.StartingPerkType.POSITIVE) continue;
                if (!seen.Add(perk.id)) continue;
                into.Add(perk.id);
            }
        }

        internal static void ResetSession()
        {
            _grantedN = -1;
        }

        /// <summary>
        /// 把「当前中性/负面特质数」对应的信用点发下去，但**只补发差额**——
        /// 开新档/读档/开门/局中拿到新负面特质时都能安全重调，绝不重复发。
        /// </summary>
        internal static void GrantAtStart()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                int n = CountNeutralOrNegative();
                if (n <= 0)
                {
                    Debug.Log(Plugin.LogTag + " 知名恶棍：没数到中性/负面特质，跳过");
                    return;
                }

                int granted = 0;
                try { granted = ModData.GetInt(GrantedKey, 0); } catch { }
                if (_grantedN > granted) granted = _grantedN;   // 同一会话里内存记录比存档新
                if (n <= granted) return;                        // 已经发过这么多，不用补

                int bonus = (n - granted) * CreditPerPerk;
                store.playerCash += bonus;
                _grantedN = n;
                try { ModData.SetInt(GrantedKey, n); } catch { }
                Debug.Log(Plugin.LogTag + " 知名恶棍：中性/负面特质 " + n + " 个（已发过 " + granted
                          + "）→ 补发 " + bonus + " 信用点，现在 " + store.playerCash);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 知名恶棍：发信用点失败 " + e.Message);
            }
        }

        /// <summary>调试用：列出这一局选中的特质及其类型。</summary>
        internal static List<string> Describe()
        {
            var list = new List<string>();
            try
            {
                var data = NewGameData.Instance;
                if (data?.startingPerks == null) return list;
                foreach (var perk in data.startingPerks)
                {
                    if (perk == null) continue;
                    list.Add(perk.id + ":" + perk.type);
                }
            }
            catch { }
            return list;
        }
    }
}
