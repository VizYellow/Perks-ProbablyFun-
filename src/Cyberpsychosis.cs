using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 赛博精神病（0 点，中性）：
    ///   「初始特性槽位上限增加 3 个。开局时，这一特质会被替换为随机点数为 1 点的负面特质。」
    ///
    /// 槽位这半边照抄原版「奇人异士」（colorful_character）的做法：
    ///   原版那个就是靠 StartingPerk.maxSlot = 3 加槽位的，引擎自己会
    ///   `NewGamePerksUI.MaxPerkCount() = 4 + ΣselectedPerk.maxSlot`；
    ///   mod API 也开了对应参数：ModHelper.AddStartingPerk(..., extraPerkSlots: 3)。
    ///
    /// 替换这半边**踩过两个坑**：
    ///   坑 1（时序）：`PlayerStore.StartNewGame()` 里 `startingPerks = NewGameData.Instance.startingPerks;`
    ///     在方法中段（844 行）才赋值 —— Prefix 那一刻 PlayerStore.startingPerks 还是空表，
    ///     用 StartingOptions.Has() 判会直接判成「没选这个特质」，整个替换被跳过。
    ///   → 现在 Prefix 直接读开局界面那份 NewGameData.startingPerks 自己找 id。
    ///   坑 2（运行时增删特质的正确姿势）：照抄原版「心智重编程器」MindReprogrammerHelper.Apply 的做法 ——
    ///     移除用 `StartingPerk.RemovePerk(id)`，添加用 `PlayerStore.Instance.startingPerks.Add(...)`
    ///     + 复刻 `MindReprogrammerHelper.OnPerkAdded` 里那几个成瘾计数的副作用。
    ///     老存档里已经把「赛博精神病」带进局内的，读档时也走这条路洗掉。
    /// </summary>
    internal static class Cyberpsychosis
    {
        /// <summary>原版「cost = -1 + NEGATIVE」的 13 个特质，从 StartingPerkList.cs 里筛出来的（全量）。</summary>
        internal static readonly string[] OnePointNegativePerks =
        {
            "bad_lease", "convict", "side_street", "nicotine_addiction", "narcotic_addiction",
            "alcohol_addiction", "agoraphobia", "banned_commissary", "gambling_addiction",
            "wild_bad_side", "unlucky", "illiterate", "degenerative_osteoarthritis",
        };

        /// <summary>本次开局已经抽好的替代品（Prefix 抽、Postfix / 读档兜，保证是同一个人）。</summary>
        private static StartingPerk _pending;

        private static bool IsCyber(StartingPerk p) =>
            p != null && string.Equals(p.id, StartingOptions.PerkCyberpsychosis, StringComparison.Ordinal);

        internal static void ResetForNextRun() => _pending = null;

        // ------------------------------------------------------------ 开局

        /// <summary>开局前：在开局界面那份列表里把「赛博精神病」换成随机 1 点负面特质。</summary>
        internal static void BeforeRunStarts()
        {
            _pending = null;
            try
            {
                List<StartingPerk> src = null;
                try { src = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null; } catch { }
                if (src == null || src.Count == 0) return;      // 读档 / 没有开局特质，什么都不用做

                int idx = src.FindIndex(IsCyber);
                if (idx < 0) return;                            // 没选这个特质，或者已经换过了

                var pick = RollReplacement(src);
                if (pick == null) return;

                // ★ #43（owner 2026-11-28）：先把「替换造成的点数差」记给瘾君子 —— 赛博精神病 cost=0
                //   换成 cost=-1 的随机负面会让合计少 1 点，瘾君子若按替换后的合计算就会少发一个成瘾
                //   （界面显示欠 3 点、实际只发 2 个）。瘾君子结算时把这 1 点加回去，按替换前的点数发。
                int costBefore = 0, costAfter = 0;
                try { costBefore = src[idx] != null ? src[idx].cost : 0; } catch { }
                try { costAfter = pick.cost; } catch { }
                try { Addict.NoteReplacementCompensation(costBefore - costAfter, "赛博精神病替换为 " + pick.id); } catch { }

                // 直接原地替换：这样 StartNewGame 后半段（消费 startingPerks 的那一段）读到的就是替代品，
                // 成瘾之类一次性初始化也能正常吃到。
                src[idx] = pick;
                _pending = pick;
                DiagSwitch.Log(Plugin.LogTag + " 赛博精神病：替换为随机 1 点负面特质 " + pick.id
                          + "（槽位 +3 在选特质时已结算）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 赛博精神病：开局前替换失败 " + e);
            }
        }

        /// <summary>StartNewGame 结束后兜一次：PlayerStore 那份列表里要是还留着，用重编程器同款方式换掉。</summary>
        internal static void AfterRunStarts() => SwapInPlayerStore();

        /// <summary>读档后兜一次：老存档里要是把「赛博精神病」带进来了，现场换掉。</summary>
        internal static void OnGameLoaded()
        {
            _pending = null;
            SwapInPlayerStore();
        }

        // ------------------------------------------------------------ 核心：照抄心智重编程器的增删方式

        private static void SwapInPlayerStore()
        {
            try
            {
                List<StartingPerk> ps = null;
                try { ps = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null; } catch { }
                if (ps == null || ps.Count == 0) return;
                if (ps.FindIndex(IsCyber) < 0) return;          // 没有这个特质，收工

                var pick = _pending ?? RollReplacement(ps);
                if (pick == null) return;

                // ★ #43：读档/运行时兜底替换也要记「替换送点」补偿，口径同 BeforeRunStarts()
                int costBefore = 0, costAfter = 0;
                try
                {
                    int idx = ps.FindIndex(IsCyber);
                    if (idx >= 0) costBefore = ps[idx] != null ? ps[idx].cost : 0;
                }
                catch { }
                try { costAfter = pick.cost; } catch { }
                try { Addict.NoteReplacementCompensation(costBefore - costAfter, "赛博精神病运行时替换为 " + pick.id); } catch { }

                // 移除：MindReprogrammerHelper.Apply 里 remove 分支用的是 StartingPerk.RemovePerk(id)
                StartingPerk.RemovePerk(StartingOptions.PerkCyberpsychosis);
                // 添加：add 分支是直接塞进 PlayerStore.Instance.startingPerks，再跑一遍副作用
                if (PlayerStore.Instance.startingPerks.FindIndex(IsCyber) >= 0)
                {
                    // RemovePerk 没删掉（理论上不会），别再往列表里加一个，避免双份
                    DiagSwitch.Warn(Plugin.LogTag + " 赛博精神病：移除旧特质失败，放弃替换");
                    return;
                }
                PlayerStore.Instance.startingPerks.Add(pick);
                ApplyOnPerkAdded(pick.id);

                _pending = pick;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 赛博精神病：运行时替换失败 " + e);
            }
        }

        /// <summary>照抄 MindReprogrammerHelper.OnPerkAdded：只有三个成瘾有额外副作用。</summary>
        private static void ApplyOnPerkAdded(string perkId)
        {
            if (string.IsNullOrEmpty(perkId)) return;
            var health = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
            if (health == null) return;

            if (perkId == "nicotine_addiction") health.daysSinceNicotineConsumption = 0;
            if (perkId == "alcohol_addiction") health.daysSinceAlcoholConsumption = 0;
            if (perkId == "narcotic_addiction")
            {
                health.daysSinceNarcoticConsumption = 0;
                health.daysSinceNarcoticRelief = 999;
            }
        }

        /// <summary>
        /// 抽一个「已经选了的那批」之外的 1 点负面特质（**原版 + 本 mod 一起抽**）。
        ///
        /// ⚠ 玩家反馈（2026-11-14）：「赛博精神病只会随机本体内的特质」—— 以前池子是写死的
        /// 13 个原版 id（`OnePointNegativePerks`），我们自己的 `dsp_*` 1 点负面特质一个都进不来。
        /// 现在直接从 `StartingPerkList.AllPerkDefinitionsWithMods()`（原版 + mod 全量）里
        /// 按「cost == -1 && type == NEGATIVE」筛，和原版「1 点负面」口径完全一致；
        /// 枚举失败才退回下面那张硬编码表兜底。
        /// </summary>
        private static StartingPerk RollReplacement(List<StartingPerk> list)
        {
            var taken = new HashSet<string>();
            foreach (var p in list) if (p != null) taken.Add(p.id);

            var pool = new List<string>();
            try
            {
                var all = StartingPerkList.AllPerkDefinitionsWithMods();
                if (all != null)
                {
                    foreach (var d in all)
                    {
                        if (d == null || string.IsNullOrEmpty(d.id)) continue;
                        // 2026-11-29 来源过滤：只抽「原版(source=null) + 本 mod」的特质，第三方 mod 特质混进池子会污染替换结果
                        // （owner 报「雄星壮志选到其他 mod 特质」，审计定性真凶是这里；反编译核实：原版定义 source=null，
                        //   ModHelper.AddStartingPerk 写 source=modId，StartingPerk.cs:38）
                        if (d.source != null && d.source != Plugin.ModId) continue;
                        if (d.cost != -1) continue;
                        if (d.type != StartingPerk.StartingPerkType.NEGATIVE) continue;
                        if (d.id == StartingOptions.PerkCyberpsychosis) continue;
                        if (taken.Contains(d.id)) continue;
                        if (!pool.Contains(d.id)) pool.Add(d.id);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 赛博精神病：枚举全量特质失败，退回原版硬编码表 " + e.Message);
            }
            if (pool.Count == 0)
            {
                foreach (var id in OnePointNegativePerks) if (!taken.Contains(id)) pool.Add(id);
            }

            // ⚠ 玩家反馈（2026-11-13，可爱的星星雨）：「我都点了肢体残缺，结果还能把退行性关节炎给随机出来」
            //   —— 换特质这条路径以前只看「有没有选过」，不看**互斥**。原版有些 1 点负面特质是成对的
            //   （肢体残缺 ↔ 退行性关节炎 之类），换出来就变成同时挂着两个互相排斥的缺陷。
            //   这里按定义表的 incompatiblePerks 双向筛一遍。
            if (pool.Count > 0) pool = FilterConflicts(pool, taken);

            if (pool.Count == 0)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 赛博精神病：1 点负面特质已经全被选完了（或都和已选特质互斥），保持原样（不再替换）");
                return null;
            }

            string pick = pool[RNG.GetRandomIntExculsive(0, pool.Count)];
            DiagSwitch.Log("赛博精神病：替换池 " + pool.Count + " 个（已按 source 过滤第三方），抽中 " + pick);

            try
            {
                // 池子只收原版 1 点负面特质，所以先查原版定义表；查不到再用 PerkDefs.Find 兜一次
                // 2026-12-11 P0 修复：必须用 **WithMods** 版本，否则字典里没有我们自己的 dsp_* 定义，
                // 「已选特质声明了 incompatiblePerks」这一侧永远读不到（房贷 = dsp_mortgage 就是这么漏的）。
                var all = StartingPerkList.AllPerkDefinitionsWithMods();
                if (all != null)
                {
                    foreach (var p in all)
                    {
                        if (p != null && string.Equals(p.id, pick, StringComparison.Ordinal)) return p;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(Plugin.LogTag + " 赛博精神病：取原版特质定义失败，改用 PerkDefs.Find " + ex.Message);
            }

            // 兜底也走统一查定义；再查不到就**放弃替换**（不放没有 incompatiblePerks 的假定义进去）
            var real = PerkDefs.Find(pick);
            if (real != null) return real;

            DiagSwitch.Warn(Plugin.LogTag + " 赛博精神病：特质 " + pick
                             + " 在定义表里查不到（原版 + mod 都查了）→ 本次不替换");
            return null;
        }

        /// <summary>把和「已选特质」互斥的候选剔掉（双向查定义表的 incompatiblePerks）。</summary>
        private static List<string> FilterConflicts(List<string> pool, HashSet<string> taken)
        {
            var result = new List<string>(pool.Count);
            var defs = new Dictionary<string, StartingPerk>();
            try
            {
                var all = StartingPerkList.AllPerkDefinitions();
                if (all != null)
                {
                    foreach (var d in all)
                    {
                        if (d == null || string.IsNullOrEmpty(d.id)) continue;
                        if (!defs.ContainsKey(d.id)) defs[d.id] = d;
                    }
                }
            }
            catch { }
            try
            {
                // 查定义走 PerkDefs.Find：GetPerkById 只搜当前存档已选（选特质界面时可能是空的）
                var mine = PerkDefs.Find(StartingOptions.PerkCyberpsychosis);
                foreach (var id in pool)
                {
                    bool bad = false;
                    StartingPerk self = null;
                    if (!defs.TryGetValue(id, out self) || self == null) self = PerkDefs.Find(id);
                    if (self != null && self.incompatiblePerks != null)
                    {
                        foreach (var t in taken)
                        {
                            if (string.IsNullOrEmpty(t)) continue;
                            if (self.incompatiblePerks.Contains(t)) { bad = true; break; }
                        }
                    }
                    if (!bad && mine != null && mine.incompatiblePerks != null && mine.incompatiblePerks.Contains(id)) bad = true;
                    if (!bad)
                    {
                        foreach (var t in taken)
                        {
                            if (string.IsNullOrEmpty(t)) continue;
                        StartingPerk other;
                        if (!defs.TryGetValue(t, out other) || other == null) other = PerkDefs.Find(t);
                        if (other == null) continue;
                            if (other.incompatiblePerks != null && other.incompatiblePerks.Contains(id)) { bad = true; break; }
                        }
                    }
                    if (bad)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 赛博精神病：候选 " + id + " 和已选特质互斥，跳过");
                        continue;
                    }
                    result.Add(id);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 赛博精神病：互斥筛选失败，退回不筛 " + e.Message);
                return pool;
            }
            return result.Count > 0 ? result : pool;
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class StartNewGamePatch
        {
            private static void Prefix()
            {
                try { BeforeRunStarts(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 赛博精神病：前缀失败 " + e.Message); }
            }

            private static void Postfix()
            {
                try { AfterRunStarts(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 赛博精神病：后缀失败 " + e.Message); }
            }
        }
    }
}
