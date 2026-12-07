using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「星」际迷航 Startrak（3 点，绿）—— owner 2026-11-12 规格：
    ///   「减少 3 个特性槽位。开局时，将获得一套随机强力特质。纪念 2026/11/8 本模组达成 3 星。
    ///    （和其他所有特质互斥）」
    ///
    /// 「一套」的定义（owner 2026-11-12 修 bug 后定稿）：owner 给了 10 组**组合**（按主题分组：
    /// 废品/夜行/开局基建/植物/管道与报纸/存货/声望与事件/委托与账房/人物关系/王尔德线），
    /// 开局时**随机挑其中一整组**、把这组的特质全部发给玩家（不是每组各抽一个混着给）。
    /// 组的选择按专精加权（组权重 = 组内成员权重最大值，见 DistributorBonus / CrackerBonus）。
    ///
    /// 实现要点（照抄「夏威夷之旅」那套已经验证过的注入管线，见 NewPerksV7.cs:141-209）：
    ///   · 注入的是 **NewGameData.Instance.startingPerks**（开局界面那份），不是 PlayerStore 那份
    ///     —— 后者要到 `StartNewGame` 方法体中段才赋值，那时已经晚了；
    ///   · 必须早于 `StartingOptions.OnNewGame` 里的 `Has(...)` 发放块和原版
    ///     `StartingPerkContent.HandleNewGamePerk*`，这样**所有**开局效果都会照常跑：
    ///     我们自己的特质走 OnNewGame 里那些 `if (Has(x))`，原版特质走原版那套
    ///     （短眠者 / 管道畅通 / 简易反应堆 / 索耶的伙计 等全是原版开局结算）。
    ///     这就是 owner「要确认以下所有特质的开局效果要能够正常生效」的落点。
    ///   · 用 ModData 标记防重复注入；读档 / 开门再兜底补一次（幂等）。
    /// </summary>
    internal static class Startrak
    {
        internal const string PerkId = "dsp_startrak";

        private const string InjectedKey = "dsp_startrak_injected";
        private const string PickedKey = "dsp_startrak_picked";
        private const string AnnounceKey = "dsp_startrak_announce";

        /// <summary>
        /// ⚠⚠ 临时调试开关（owner 2026-11-24：「暂时让星际迷航只出囤积癖这一组我测试一下」）⚠⚠
        ///   `ForceGroupForTest = true` 时无视专精权重，固定发第 `ForcedGroupIndex` 组（0 基）。
        ///   现在指向 **5**（第 6 组）：`dsp_no_trash / dsp_cold_shop / dsp_smelting / dsp_zero_cost /
        ///   tapehead / dsp_snake_oil / handy / hoarder` —— 就是 Zoe 报的那套（含囤积癖）。
        ///   测完把 `ForceGroupForTest` 改回 `false` 就行，别删这段（还要用）。
        /// </summary>
        // 用 static readonly 而不是 const：const false 会让测试分支变成「不可达代码」，编译报 CS0162 警告。
        internal static readonly bool ForceGroupForTest = false;   // ← 2026-11-24 测完已关（囤积癖那组实测通过）
        internal const int ForcedGroupIndex = 5;         //    要再测就把上面改回 true，只发第 6 组

        /// <summary>测试模式开着的时候，一加载就吼一嗓子，免得不小心带着它发版。</summary>
        static Startrak()
        {
            try
            {
                if (ForceGroupForTest)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 星际迷航：⚠⚠ 测试模式已开启（固定发第 "
                                     + (ForcedGroupIndex + 1) + " 组），**发布前必须把 ForceGroupForTest 改回 false** ⚠⚠");
                }
            }
            catch { }
        }

        /// <summary>owner 给的 10 组候选（顺序按 owner 原样；组内顺序无意义，抽签用）。</summary>
        private static readonly string[][] Groups =
        {
            new[] { "dsp_no_trash", "intimidating", "dsp_zero_cost", "dsp_gathering_storm",
                    "dsp_tacit_understanding", "dsp_prohibition" },
            new[] { "short_sleeper", "dsp_wanderlust", "proficient_scavenger", "careful_scavenger",
                    "dsp_scav_drone", "dsp_never_empty_handed" },
            new[] { "dsp_self_built", "dsp_godzilla", "makeshift_reactor", "sawyer_crew" },
            new[] { "working_pipes", "dsp_hydro_question", "dsp_fruit_battery", "dsp_watermelon_merge" },
            new[] { "working_pipes", "dsp_newspaper_recipe", "dsp_newspaper_stand", "dsp_smelting",
                    "dsp_cellar", "dsp_prohibition", "alcohol_addiction" },
            new[] { "dsp_no_trash", "dsp_cold_shop", "dsp_smelting", "dsp_zero_cost", "tapehead",
                    "dsp_snake_oil", "handy", "hoarder" },
            new[] { "dsp_notorious_villain", "dsp_gathering_storm", "colorful_character", "dsp_shawshank",
                    "aug_menace", "dsp_speculator", "dsp_zero_cost", "prime_real_estate" },
            new[] { "dsp_phone_frugal", "dsp_byproduct", "dsp_stable_partnership", "dsp_better_broker",
                    "dsp_ecommerce", "dsp_shawshank", "prime_real_estate" },
            new[] { "dsp_charm_mushroom", "well_connected", "model_citizen", "revolution_sympathizer",
                    "sycophant", "wild_favorite", "secret_admirer", "dsp_poet_admirer" },
            new[] { "dsp_wild_lover", "wild_favorite", "dsp_wild_favor", "dsp_foreknowledge",
                    "dsp_speculator", "dsp_mutual_choice", "dsp_silvertongue", "dsp_snake_oil",
                    "saving", "dsp_better_broker" },
        };

        // ---------------------------------------------------------------- 注入

        internal static void InjectIfNeeded(string reason)
        {
            try
            {
                // 开局界面那份优先（同「夏威夷之旅」的取法；PlayerStore 那份是兜底）
                List<StartingPerk> list = null;
                try { list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null; } catch { }
                if (list == null || list.Count == 0)
                {
                    try { list = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null; } catch { }
                }
                if (list == null || list.Count == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 两份 startingPerks 都拿不到，跳过");
                    return;
                }

                bool hasSelf = false;
                string ids0 = "";
                foreach (var p in list)
                {
                    if (p == null) continue;
                    ids0 += p.id + " ";
                    if (p.id == PerkId) hasSelf = true;
                }
                if (!hasSelf)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 本局没选这个特质（" + ids0.Trim() + "）");
                    return;
                }

                int done = 0;
                try { done = ModData.GetInt(InjectedKey, 0); } catch { }
                if (done == 1)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 已经注入过了，跳过");
                    return;
                }

                var picked = Pick(list);
                if (picked == null || picked.Count == 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 星际迷航：[" + reason + "] 一个特质都没抽到，放弃");
                    return;
                }
                // 按 **id** 判重：`StartingPerk` 没重写 Equals，`list.Contains(p)` 是引用比较，
                // 而 `Resolve` 拿到的未必是列表里那一份实例 —— 引用判重可能漏掉同一个特质。
                foreach (var p in picked)
                {
                    bool exists = false;
                    foreach (var x in list)
                    {
                        if (x != null && x.id == p.id) { exists = true; break; }
                    }
                    if (!exists) list.Add(p);
                }
                try { ModData.SetInt(InjectedKey, 1); } catch { }

                string ids = "";
                foreach (var p in picked) ids += p.id + " ";
                DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 开局获得 " + picked.Count + " 个特质 → "
                          + ids.Trim() + "（原列表：" + ids0.Trim() + " → 现在 " + list.Count + " 个）");

                SanitizePerkList(list, reason);
                try { ModData.Set(PickedKey, ids.Trim()); } catch { }
                try { ModData.SetInt(AnnounceKey, 1); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 星际迷航：[" + reason + "] 注入失败 " + e);
            }
        }

        /// <summary>
        /// ⚠ 2026-11-24 实测修的时序 bug（日志证据）：
        ///   `[DSP] 囤积癖诊断[放完]：hoarder=False，物品栏里的杂物堆 0 个`
        ///   `[DSP] 星际迷航：[OnNewGameStarted] 开局获得 8 个特质 → … hoarder`
        ///   `[DSP] 囤积癖诊断[新开局全部跑完]：hoarder=True，物品栏里的杂物堆 0 个`
        /// 说明星际迷航的注入发生在 `OnNewGameStarted`（= `HandleInitialItem` 里），
        /// 而**原版放囤积癖杂物堆的那一步 `HandleNewGamePerkBeforeItems` 在它之前**：
        ///   `StartNewGame()` → `HandleNewGamePerkBeforeItems()`（放杂物堆，`StartingPerk.IsHoarder()`）
        ///   → `AddStartingItem()`（`HandleInitialItem` → `FireOnNewGameStarted` → 我们注入）
        ///   → `HandleNewGamePerk()`
        /// 于是抽到 `hoarder`（以及别的「开局发货」原版特质）时，发货那一步早就跑完了 → 东西凭空消失。
        ///
        /// 修法：在 `HandleNewGamePerkBeforeItems` 上加 Prefix，**排在原版放杂物堆之前**先注入。
        /// `InjectIfNeeded` 是幂等的（ModData 标记），后面 `OnNewGameStarted` 那次会自然变成空操作。
        /// </summary>
        [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerkBeforeItems))]
        internal static class InjectBeforeItemsPatch
        {
            private static void Prefix()
            {
                try { InjectIfNeeded("BeforeItems"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 星际迷航：BeforeItems 注入异常 " + e.Message); }
            }
        }

        /// <summary>
        /// **专精加权**（owner 2026-11-12：「给不同的专精设置对不同的组合的额外权重」）：
        /// 10 个组每组仍然各抽 1 个，但组内候选不再等概率 —— 按下面两张表给「和本专精气味相投」的特质加权重
        /// （表里没列到的按 100 算）。
        ///   · 经销商（供货 / 供应链）：委托与账房（负责的掮客、稳定合作、电商、厂商副业）、
        ///     仓储存货（没有垃圾、冷品店、冶炼、天然酒窖）、运营（话费、幸运补给、信托基金）加权；
        ///   · 开箱者（开箱 / 夜行 / 基建）：零元购、自建房、哥斯拉、冶炼、囤积癖、磁带迷、
        ///     风云际会、拾荒无人机、漫游癖、合成大西瓜、水果电池、简易反应堆加权。
        /// 想调权重就改这两张表（数字是相对权重，100 = 基准）。
        /// </summary>
        private static readonly Dictionary<string, int> DistributorBonus = new Dictionary<string, int>
        {
            { "dsp_better_broker", 300 }, { "dsp_stable_partnership", 300 },
            { "dsp_ecommerce", 300 }, { "dsp_byproduct", 300 },
            { "dsp_no_trash", 200 }, { "dsp_cold_shop", 200 },
            { "dsp_smelting", 200 }, { "dsp_cellar", 200 },
            { "dsp_phone_frugal", 200 },
        };

        private static readonly Dictionary<string, int> CrackerBonus = new Dictionary<string, int>
        {
            { "dsp_zero_cost", 300 }, { "dsp_self_built", 300 }, { "dsp_godzilla", 300 },
            { "dsp_smelting", 300 }, { "hoarder", 300 }, { "tapehead", 300 },
            { "dsp_gathering_storm", 200 }, { "dsp_scav_drone", 200 }, { "dsp_wanderlust", 200 },
            { "dsp_watermelon_merge", 200 }, { "dsp_fruit_battery", 200 }, { "makeshift_reactor", 200 },
        };

        /// <summary>当前专精：0 = 无（其它开局），1 = 经销商，2 = 开箱者。</summary>
        private static int CurrentScenario()
        {
            try
            {
                string id = PlayerStore.Instance != null ? PlayerStore.Instance.startScenarioId : null;
                if (!string.IsNullOrEmpty(id))
                {
                    if (id == StartingOptions.ScenarioId) return 1;
                    if (id == CrackerScenario.ScenarioId) return 2;
                    return 0;
                }
                // 存读档早期 startScenarioId 可能还是空的，退回注册表判断
                try { if (ModHelper.IsStartingScenario(StartingOptions.ScenarioId)) return 1; } catch { }
                try { if (ModHelper.IsStartingScenario(CrackerScenario.ScenarioId)) return 2; } catch { }
            }
            catch { }
            return 0;
        }

        private static int WeightOf(int scenario, string id)
        {
            try
            {
                if (scenario == 1 && DistributorBonus.ContainsKey(id)) return DistributorBonus[id];
                if (scenario == 2 && CrackerBonus.ContainsKey(id)) return CrackerBonus[id];
            }
            catch { }
            return 100;
        }

        /// <summary>
        /// owner 2026-11-12 修 bug：「星际迷航给的这一套天赋和所有我给的天赋组合都不一样」——
        /// 正确口径是**随机挑 owner 给的 10 组里的某一整组**整套发放，而不是每组各抽一个混着给。
        /// 组的选择按专精加权（组权重 = 组内成员权重最大值，见 DistributorBonus / CrackerBonus）。
        /// </summary>
        private static List<StartingPerk> Pick(List<StartingPerk> already)
        {
            // 玩家已经选中的特质也要进「已占用」集合（**排除星际迷航自己**：它声明了与所有特质互斥，
            // 放进来的话双向互斥检查会把每个候选都拒掉 —— 互斥是选特质界面的概念，
            // 注入进同一张表是设计使然）。正常开局里列表只有它自己；老存档 / 别的 mod 改过互斥时，
            // 这一行能防止①重复发放 ②发一个和玩家已有特质互斥的特质。
            var preexisting = new List<string>();
            if (already != null)
            {
                foreach (var p in already)
                    if (p != null && !string.IsNullOrEmpty(p.id) && p.id != PerkId) preexisting.Add(p.id);
            }
            int scenario = CurrentScenario();

            // ① 按专精权重挑一个组
            int total = 0;
            var groupWeights = new int[Groups.Length];
            for (int g = 0; g < Groups.Length; g++)
            {
                groupWeights[g] = GroupWeight(g, scenario);
                total += groupWeights[g];
            }
            int pickIndex = 0;
            if (total > 0)
            {
                int roll = UnityEngine.Random.Range(0, total);
                for (int g = 0; g < Groups.Length; g++)
                {
                    roll -= groupWeights[g];
                    if (roll < 0) { pickIndex = g; break; }
                }
            }

            // ⚠⚠ 临时调试开关（owner 2026-11-24：「暂时让星际迷航只出囤积癖这一组我测试一下」）⚠⚠
            //   设为 true 时**无视专精权重**，固定发第 ForcedGroupIndex 组（0 基，5 = 含 hoarder 的那组）。
            //   owner 测完把这个常量改回 false 即可，其它逻辑不用动。
            if (ForceGroupForTest)
            {
                pickIndex = ForcedGroupIndex;
                DiagSwitch.Log(Plugin.LogTag + " 星际迷航：⚠ 测试模式，固定发第 " + (pickIndex + 1) + " 组（"
                          + string.Join("、", Groups[pickIndex]) + "）");
            }

            DiagSwitch.Log(Plugin.LogTag + " 星际迷航：抽到第 " + (pickIndex + 1) + "/" + Groups.Length
                      + " 组（专精权重 " + groupWeights[pickIndex] + "，组内候选 "
                      + Groups[pickIndex].Length + " 个）→ 整套发放");

            // ② 整组发放：重复 / 缺失的跳过。
            //
            // ⚠ 2026-11-19 改（玩家「未有归期」）：
            //   · 以前这里明说「组内成员之间不互相拦」，结果组里若有两个互相排斥的特质会**一起发**；
            //     现在候选也要和**本组已经收下的**逐个比互斥（`accepted` 累加）。
            //   · 以前去重只看原始 id（`preexisting.Contains(id)`），如果组里写的是别名、
            //     `Resolve` 之后才变成真 id，就可能加出两个一样的。现在统一按 **resolved id** 判重。
            var result = new List<StartingPerk>();
            var accepted = new List<string>(preexisting);
            foreach (var id in Groups[pickIndex])
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (preexisting.Contains(id)) continue;

                StartingPerk p = Resolve(id);
                if (p == null) continue;
                if (p.id == PerkId) continue;                 // 绝不把星际迷航自己再发一遍
                if (accepted.Contains(p.id)) continue;         // 本组已收过同一个（别名映射后的去重）

                if (Conflicts(p, accepted))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：组内 " + id + "（" + p.id
                              + "）与已选/本组已收的特质互斥，跳过");
                    continue;
                }

                result.Add(p);
                accepted.Add(p.id);
            }
            return result;
        }

        /// <summary>组权重 = 组内成员在专精加权表里的最大值（表里没有的按 100）。</summary>
        private static int GroupWeight(int groupIndex, int scenario)
        {
            int w = 100;
            try
            {
                foreach (var id in Groups[groupIndex])
                {
                    int cw = WeightOf(scenario, id);
                    if (cw > w) w = cw;
                }
            }
            catch { }
            return w;
        }

        /// <summary>
        /// 查定义：`PerkDefs.Find`（原版 + 本 mod）。
        ///
        /// ⚠ 玩家 2026-11-13：「星际迷航的特质给的特质会变为绿色并都为 0 点」「显示为 0」。
        /// 原因就在这个方法的旧写法：先 `StartingPerk.GetPerkById`（只搜当前存档已选中的特质 →
        /// 我们自己的 `dsp_*` 一个都查不到），再 `StartingPerkList.AllPerkDefinitions()`
        /// （**只有原版**，不含 mod）→ 于是每个 `dsp_*` 都掉进最后那个 `cost = 0` 的硬造分支，
        /// 界面照 cost 显示「0 特性点数」、按 POSITIVE 画成绿色，可实际效果是按 id 判定的，照常生效，
        /// 所以看着像「显示为 0 但其实不是 0 点」。
        ///
        /// 现在统一走 `PerkDefs.Find`；**查不到就返回 null 跳过这一个**（`Pick` 里对 null 已经 continue）。
        /// 绝不再硬造：`PerkDefs.Find` 覆盖 Perks 表 / AllPerkDefinitionsWithMods / GetPerkById 三路，
        /// 正常开局不可能查不到；真查不到说明定义表本身有问题，宁可少发一个也不塞假定义进存档。
        /// </summary>
        private static StartingPerk Resolve(string id)
        {
            StartingPerk p = PerkDefs.Find(id);
            if (p == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 星际迷航：特质 " + id
                                 + " 在定义表里查不到（原版 + mod 都查了）→ 跳过这一个（不再硬造 0 点定义）");
            }
            return p;
        }

        /// <summary>和已抽的这批是否互斥（双向都查；星际迷航自身除外，见 Pick 里的说明）。</summary>
        /// <summary>
        /// 注入完之后**对整张表做一次收尾清理**（幂等）：
        ///   ① 同一个 id 只留第一次出现的那份 —— 玩家的自选在列表前面，注入的在后面，所以留前=留玩家选的；
        ///   ② 留下与已保留项**双向互斥**的条目（典型：赛博精神病随机到的那件，和星际迷航发的某件互斥）。
        ///
        /// 为什么需要：玩家「未有归期」（2026-11-19）：「如果和精神病一起，也会随机的两个一样的」。
        /// 「赛博精神病」会自己随机换进一个 1 点负面特质（`Cyberpsychosis.RollReplacement`），
        /// 它和「星际迷航」是两个独立的随机发放器，谁先跑另一家都看不见 ——
        /// 所以除了各自挑选时过滤，还得在两次注入之后统一清一遍。
        /// </summary>
        internal static void SanitizePerkList(List<StartingPerk> list, string reason)
        {
            try
            {
                if (list == null || list.Count < 2) return;
                var keptIds = new List<string>();
                int dup = 0, conflict = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null) continue;
                    if (string.IsNullOrEmpty(p.id))
                    {
                        keptIds.Add("");
                        continue;
                    }
                    if (keptIds.Contains(p.id))
                    {
                        list.RemoveAt(i);
                        i--;
                        dup++;
                        continue;
                    }
                    if (p.id != PerkId && Conflicts(p, keptIds))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 星际迷航：清理互相排斥的重复发放 → 移除 " + p.id
                                  + "（" + reason + "）");
                        list.RemoveAt(i);
                        i--;
                        conflict++;
                        continue;
                    }
                    keptIds.Add(p.id);
                }
                if (dup > 0 || conflict > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：特质表清理完成（去重 " + dup + " 个、互斥 " + conflict
                              + " 个，剩 " + list.Count + " 个，" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 星际迷航：特质表清理失败 " + e.Message);
            }
        }

        private static bool Conflicts(StartingPerk p, List<string> others)
        {
            try
            {
                if (p == null) return true;
                if (others == null || others.Count == 0) return false;
                // ⚠ 玩家「未有归期」（2026-11-19）：「那个随机特性还是会随到互斥的特性」。
                //   根因就在这里：反向检查（对方声明排斥我）原来被套在 `if (p.incompatiblePerks != null)` 里面，
                //   于是**候选自己没有互斥列表时，反向检查整段被跳过** —— 例如玩家的 `maimed` 声明排斥
                //   `proficient_scavenger` / `careful_scavenger` / `degenerative_osteoarthritis`，
                //   但球在候选那边看：候选若没有列表就永远判“不冲突”。现在两个方向各自独立跑。
                if (p.incompatiblePerks != null)
                {
                    foreach (var o in others)
                    {
                        if (string.IsNullOrEmpty(o) || o == p.id || o == PerkId) continue;
                        if (p.incompatiblePerks.Contains(o)) return true;
                    }
                }
                foreach (var o in others)
                {
                    if (string.IsNullOrEmpty(o) || o == p.id || o == PerkId) continue;
                    StartingPerk other = PerkDefs.Find(o);
                    if (other != null && other.incompatiblePerks != null && other.incompatiblePerks.Contains(p.id)) return true;
                }
            }
            catch { }
            return false;
        }

        // ---------------------------------------------------------------- 兜底 / 通知

        /// <summary>开门兜底：存档选了特质却没有注入记录（老存档 / 注入时刻没赶上）。</summary>
        internal static void EnsureInjectedAtDay(string reason)
        {
            try
            {
                if (!StartingOptions.Has(PerkId)) return;

                // 老存档修复：旧版把 dsp_* 特质当成「查不到定义」硬造了 cost=0 的假定义塞进存档，
                // 于是局内特质列表显示「0 特性点数」+ 绿色。这里把发出去的那几个 id 逐个换回真定义。
                RepairGrantedDefs(reason);

                int done = 0;
                try { done = ModData.GetInt(InjectedKey, 0); } catch { }
                if (done == 1) return;
                DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 选了特质但没有注入记录，现在补注入");
                InjectIfNeeded(reason + "-兜底");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 星际迷航：[" + reason + "] 兜底失败 " + e.Message); }
        }

        /// <summary>
        /// 把存档里「星际迷航发出去的那几个特质」换回真定义（幂等）。
        ///
        /// 玩家 2026-11-13 报的现象是旧版留下的：`Resolve` 查不到定义就硬造 `cost=0, POSITIVE`，
        /// 这些假定义被写进了存档 → 局内显示「0 特性点数」、画成绿色（实际效果按 id 判定，照常生效，
        /// 所以看着像「显示为 0 但其实不是 0 点」）。新开局不会再产生假定义，老存档靠这里修回来。
        /// </summary>
        internal static void RepairGrantedDefs(string reason)
        {
            try
            {
                string picks = null;
                try { picks = ModData.Get(PickedKey, ""); } catch { }
                if (string.IsNullOrEmpty(picks)) return;

                var store = PlayerStore.Instance;
                var list = store != null ? store.startingPerks : null;
                if (list == null) return;

                int repaired = 0;
                foreach (var raw in picks.Split(' '))
                {
                    if (raw == null) continue;
                    string id = raw.Trim();
                    if (id.Length == 0) continue;
                    var real = PerkDefs.Find(id);
                    if (real == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var cur = list[i];
                        if (cur == null || cur.id != id) continue;
                        if (cur.cost == real.cost && cur.type == real.type && cur.maxSlot == real.maxSlot) continue;
                        list[i] = real;
                        repaired++;
                        DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 修复特质定义 " + id
                                  + "（旧 cost=" + cur.cost + " type=" + cur.type
                                  + " → 真 cost=" + real.cost + " type=" + real.type + "）");
                    }
                }
                if (repaired > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：[" + reason + "] 共修复 " + repaired + " 个特质定义");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 星际迷航：修复特质定义失败 " + e.Message);
            }
        }

        /// <summary>开门时告诉玩家抽到了哪一套（每个存档只弹一次）。</summary>
        internal static void AnnounceIfPending(string reason)
        {
            try
            {
                int pending = 0;
                try { pending = ModData.GetInt(AnnounceKey, 0); } catch { }
                if (pending != 1) return;

                string ids = null;
                try { ids = ModData.Get(PickedKey, ""); } catch { }
                if (string.IsNullOrEmpty(ids))
                {
                    try { ModData.SetInt(AnnounceKey, 0); } catch { }
                    return;
                }

                string names = "";
                foreach (var raw in ids.Split(' '))
                {
                    string id = raw != null ? raw.Trim() : "";
                    if (id.Length == 0) continue;
                    string name = id;
                    try
                    {
                        // ⚠ 原版特质没有 `dsp_*_name` 这套键（Txt.Get 会原样返回 id + "_name"），
                        // 必须走 `GetLocalizedDisplayName()`：原版走 PerkTable 的 perk_<id>_name，
                        // 我们的走 nameProvider → 两种都能拿到真名（反编译 StartingPerk.cs:99-111）。
                        // 查定义走 PerkDefs.Find（GetPerkById 只搜当前存档已选中的，取不到名字）。
                        StartingPerk p = PerkDefs.Find(id);
                        if (p != null)
                        {
                            string n = p.GetLocalizedDisplayName();
                            if (!string.IsNullOrEmpty(n)) name = n;
                        }
                    }
                    catch { }
                    names += (names.Length > 0 ? "、" : "") + name;
                }

                try
                {
                    string text = Txt.Get("dsp_startrak_announce");
                    if (string.IsNullOrEmpty(text) || text == "dsp_startrak_announce")
                        text = "星际迷航：开局获得 {0}";
                    text = text.Replace("{0}", names);
                    StoreUIManager.Instance?.Notify(text);
                    DiagSwitch.Log(Plugin.LogTag + " 星际迷航：已通知玩家获得 " + names + "（" + reason + "）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 星际迷航：通知失败 " + e.Message); }

                try { ModData.SetInt(AnnounceKey, 0); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 星际迷航：通知流程失败 " + e.Message); }
        }
    }
}
