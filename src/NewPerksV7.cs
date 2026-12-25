using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 夏威夷之旅（-1 绿，owner 设计稿 v7；文案 2026-11-12 定稿）：
    ///   「开局时获得3个随机特质，它们的特性点数总和为-2。在夏威夷学的东西并不只有好的。」
    ///
    /// owner 2026-11-11 补充口径：
    ///   · 候选只要**技能类和缺陷类** —— 效果作用于玩家自身能力/钱包的；
    ///     不收作用在世界或物品上的（点名排除：建在垃圾场上、禁酒令、魅惑菇）；红黄绿都行；
    ///   · **不算槽位**（不额外给槽，占用本体已有的槽位结算）；
    ///   · 时点 = 开局（选完特质、`StartNewGame` 之前塞进列表）；
    ///   · **不能抽互斥组合**（候选之间、以及和玩家已选的特质之间都不能互斥）。
    ///
    /// 实现方式照抄 `Cyberpsychosis`：Prefix `PlayerStore.StartNewGame`，
    /// 此时 `NewGameData.Instance.startingPerks` 就是玩家选好的那份，
    /// 直接往里 `Add` 三个 → 引擎后半段消费列表时就会把它们一起生效。
    /// </summary>
    internal static class HawaiiTraining
    {
        internal const int PickCount = 3;
        /// <summary>三个特质**显示点数**之和。</summary>
        internal const int TargetShownSum = -2;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHawaiiTraining);

        /// <summary>
        /// 候选池：只收「技能 / 缺陷」类。
        /// 排除（写在这里免得以后又被加回来）：`dsp_built_on_dump`（建在垃圾场上，改的是店/垃圾桶）、
        /// `dsp_prohibition`（全球酒水判定）、`dsp_charm_mushroom`（物品标签）、
        /// `dsp_ecommerce`/`dsp_stable_partnership`/`dsp_lucky_supply`（改的是市场与别人上门）、
        /// `dsp_gathering_storm`/`dsp_tacit_understanding`（改的是通缉犯/盘查这些世界规则）、
        /// `dsp_self_built`（改的是房产与服务费，属于店铺而不是本人）。
        /// </summary>
        private static readonly string[] Pool =
        {
            // -1 / 收益型（技能）
            "dsp_smelting", "dsp_former_assistant", "dsp_cellar", "dsp_newspaper_recipe", "dsp_wild_favor",
            "dsp_wall_expansion", "dsp_better_broker", "dsp_foreknowledge",
            "dsp_silvertongue", "dsp_hero_history", "dsp_never_empty_handed", "dsp_fruit_battery",
            "dsp_scav_drone", "dsp_trust_fund", "dsp_speculator", "dsp_newspaper_stand", "dsp_mutual_choice",
            // 0
            "dsp_byproduct",          // owner 2026-11-12：-1 → 0（绿）
            "dsp_snake_oil", "dsp_watermelon_merge", "dsp_revolutionary_influence", "dsp_blood_donor",
            "dsp_tobacco_tax", "dsp_poet_admirer", "dsp_force_open", "dsp_wanderlust", "dsp_wild_lover",
            "dsp_phone_frugal", "dsp_share_cigarette", "dsp_no_questions", "dsp_cyberpsychosis",
            "dsp_opening_bonus", "dsp_former_geologist", "dsp_magician_piper",
            // 缺陷
            "dsp_presbyopia", "dsp_snack_addiction", "dsp_picky_customers", "dsp_unlicensed",
            "dsp_strict_crackdown", "dsp_rat_infestation", "dsp_careless_tutor", "dsp_vendetta",
            "dsp_patience_limit", "dsp_harsh_bargain", "dsp_meeting_room", "dsp_jane_smith",
            "dsp_notorious_villain", "dsp_zero_cost", "dsp_mortgage",
            // 大件技能（点数高，靠组合凑 -2）
            "dsp_godzilla", "dsp_no_trash", "dsp_water_vending", "dsp_cold_shop", "dsp_hydro_question",
        };

        // ⚠ 必须是 **Postfix**，不能是 Prefix —— 玩家反馈（2026-11-11，澈伊）：
        //    「夏威夷培训不生效，开局后没有替换」。
        // 反编译依据：PlayerStore.StartNewGame（PlayerStore.cs:844）在**方法体内部**才执行
        //    startingPerks = NewGameData.Instance.startingPerks;
        // 而 StartingOptions.Has() → ModHelper.IsStartingPerkActive() 要求
        //    PlayerStore.Instance.startingPerks != null 才算激活（ModHelper.cs:438-445）。
        // 所以 Prefix 阶段 Active 永远是 false → 直接 return，三个特质一个都没加。
        // 改成 Postfix：此时列表已经挂好，而且仍然早于 StartingPerkContent.HandleNewGamePerk*
        //（EmporiumEntry 里的调用顺序：StartNewGame → HandleNewGamePerkBeforeItems → AddStartingItem →
        //  HandleSkipIntro → HandleNewGamePerk → InitialSave），加进去的特质能正常生效并落盘。
        /// <summary>
        /// 「注入点」：把一个存档标记 + 双入口调用，保证无论哪个时机先到都能拿到正确的特质列表。
        /// owner 2026-11-11 复测仍报「没修好」，所以不再赌单一钩子的时序：
        ///   ① PlayerStore.StartNewGame 的 Postfix（列表刚绑定完）；
        ///   ② ModHook.OnNewGameStarted（StartingOptions.OnNewGame 的第一行，玩家选好的特质一定已生效，
        ///      而且早于我们自己的发放逻辑和原版 HandleNewGamePerk）。
        /// 两处都走同一个幂等入口，靠 mod data 标记 dsp_hawaii_injected 防重复。
        /// </summary>
        internal static void InjectIfNeeded(string reason)
        {
            try
            {
                // ⚠ 照抄「赛博精神病」（Cyberpsychosis.BeforeRunStarts，实测可用）的取列表方式：
                //   开局那一刻要看的是**开局界面那份 NewGameData.Instance.startingPerks**，
                //   而不是 PlayerStore.Instance.startingPerks —— 后者要到 StartNewGame 方法体
                //   中段（PlayerStore.cs:844）才赋值，Prefix 阶段还是空的。
                // （赛博精神病能生效、我们之前不生效，差的就是这一条；也因此千万不能用
                //   StartingOptions.Has() 当开关，它读的正是 PlayerStore 那份。）
                List<StartingPerk> list = null;
                try { list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null; } catch { }
                if (list == null || list.Count == 0)
                {
                    try { list = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null; } catch { }
                }
                if (list == null || list.Count == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 两份 startingPerks 都拿不到，跳过");
                    return;
                }

                bool hasSelf = false;
                string ids0 = "";
                foreach (var p in list)
                {
                    if (p == null) continue;
                    ids0 += p.id + " ";
                    if (p.id == StartingOptions.PerkHawaiiTraining) hasSelf = true;
                }
                if (!hasSelf)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 本局没选这个特质（" + ids0.Trim() + "）");
                    return;
                }
                int done = 0;
                try { done = ModData.GetInt(InjectedKey, 0); } catch { }
                if (done == 1)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 已经注入过了，跳过");
                    return;
                }

                var chosen = new List<string>();
                foreach (var p in list) if (p != null && !string.IsNullOrEmpty(p.id)) chosen.Add(p.id);

                var picked = Pick(list, chosen);
                if (picked == null || picked.Count == 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 没抽到合法组合（候选不够 / 全互斥）");
                    return;
                }
                foreach (var p in picked) if (!list.Contains(p)) list.Add(p);
                try { ModData.SetInt(InjectedKey, 1); } catch { }

                string ids = "";
                foreach (var p in picked) ids += p.id + " ";
                DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 开局额外获得 " + picked.Count
                          + " 个特质 → " + ids.Trim() + "（原列表：" + ids0.Trim() + " → 现在 " + list.Count + " 个）");

                // 记进存档：开门时用游戏内通知把这三条告诉玩家（不然只有日志里有，玩家一脸懵）
                try { ModData.Set(PickedKey, ids.Trim()); } catch { }
                try { ModData.SetInt(AnnounceKey, 1); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 注入失败 " + e);
            }
        }

        private const string InjectedKey = "dsp_hawaii_injected";
        /// <summary>抽到的三个特质 id（空格分隔），给开门通知用。</summary>
        private const string PickedKey = "dsp_hawaii_picked";
        private const string AnnounceKey = "dsp_hawaii_announce";

        /// <summary>
        /// 开门兜底：如果这个存档选了「夏威夷之旅」却一直没注入成功（玩家反馈 0.9.46x：
        /// 「应该是根本没出特质」），就在开门这天补注入。
        ///
        /// 为什么这个时点最可靠：`PlayerStore.startingPerks` 一定已经从存档里读好了，
        /// `StartingOptions.Has()` 也一定准确。缺点是「一次性发放」类特质的效果不会重跑
        ///（它们在开局那一刻已经跑完），但绝大多数特质是运行时 Harmony 钩子，注入后立刻生效。
        /// </summary>
        internal static void EnsureInjectedAtDay(string reason)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkHawaiiTraining))
                {
                    return;
                }
                int done = 0;
                try { done = ModData.GetInt(InjectedKey, 0); } catch { }
                if (done == 1) return;

                DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 存档选了特质但没有注入记录，现在补注入");
                InjectIfNeeded(reason + "-兜底");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：[" + reason + "] 兜底注入失败 " + e.Message); }
        }

        /// <summary>
        /// 开门时把「夏威夷之旅送你哪 3 个特质」用游戏内通知告诉玩家（每个存档只弹一次）。
        /// 玩家反馈（2026-11-11，Eagle-Six）：「开始后也只有夏威夷之旅，我开出啥随机特质都不知道」。
        /// </summary>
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
                        string k = id + "_name";
                        string v = Txt.Get(k);
                        if (!string.IsNullOrEmpty(v) && v != k) name = v;
                    }
                    catch { }
                    names += (names.Length > 0 ? "、" : "") + name;
                }

                try
                {
                    string text = Txt.Get("dsp_hawaii_announce");
                    if (string.IsNullOrEmpty(text) || text == "dsp_hawaii_announce")
                        text = "夏威夷之旅：获得 {0}";
                    text = text.Replace("{0}", names);
                    StoreUIManager.Instance?.Notify(text);
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：已通知玩家获得 " + names + "（" + reason + "）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：通知失败 " + e.Message); }

                try { ModData.SetInt(AnnounceKey, 0); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：通知流程失败 " + e.Message); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class StartNewGamePatch
        {
            // 与「赛博精神病」同样的时点：Prefix 里就地改开局界面那份列表。
            private static void Prefix()
            {
                try { InjectIfNeeded("Prefix"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：Prefix 注入异常 " + e.Message); }
            }

            private static void Postfix()
            {
                try { InjectIfNeeded("Postfix"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 夏威夷之旅：Postfix 注入异常 " + e.Message); }
            }
        }

        /// <summary>随机凑三个「显示点数之和 = -2」且互不互斥的特质。</summary>
        /// <summary>
        /// 「**选点前置**」表：候选特质 → 它必须在 `chosen` 里已存在，才允许被夏威夷抽中。
        ///
        /// ⚠ 这是**前置**，语义与 `Conflicts` 的**互斥**相反，别混：
        ///   · 原版特质面板没有「前置」概念（`StartingPerk` 只有 `incompatiblePerks`）；
        ///     「诗人仰慕者」的前置是我们自己实现的（`PoetAdmirer.IsLocked / LockedBy / OnSlotClicked`，
        ///     PoetAdmirer.cs:114-196：没选原版《秘密仰慕者》`secret_admirer` 时，面板直接锁住不可选）。
        ///   · 而夏威夷的 `Pick()` 早先只判 `StartOnlyPerks` / 定义查不到 / `Conflicts`，
        ///     **绕过了面板那道锁** → owner 2026-11-26 报「没有仰慕者特质，却靠『夏威夷』抽到了诗人仰慕者」。
        /// 目前全仓只有这一条（`grep 'Active && StartingOptions.Has|=> Active && Has'` 只命中 PoetAdmirer.cs:39）；
        /// 以后若再加「面板锁住型」特质，往这张表补一行即可（并同步确认它的 IsLocked 补丁点）。
        /// </summary>
        private static readonly Dictionary<string, string> Prerequisites = new Dictionary<string, string>
        {
            { StartingOptions.PerkPoetAdmirer, PoetAdmirer.AdmirerPerkId },   // dsp_poet_admirer → secret_admirer
        };

        private static List<StartingPerk> Pick(List<StartingPerk> already, List<string> chosen)
        {
            try
            {
                var cand = new List<StartingPerk>();
                // ⚠ 玩家反馈（2026-11-14）：「夏威夷只会随机 mod 内的特质」—— 以前池子只有
                //   我们自己的 `Pool`（全是 dsp_*）。这里把原版 48 个（StartingOptions.VanillaPerkIds）
                //   也并进来，变成「原版 + mod 全量」一起抽，再按下面的互斥 / 点数之和过滤。
                var poolIds = new List<string>(Pool);
                foreach (var vid in StartingOptions.VanillaPerkIds)
                    if (!string.IsNullOrEmpty(vid) && !poolIds.Contains(vid)) poolIds.Add(vid);
                // owner 2026-11-24：「夏威夷、雄心壮志抽到 mod 新增的开局生效的特质的话，好像无法生效。
                // 包括获得 300 元赃物、高炉、80 天环游世界。」→「**不允许抽到这一类效果**」。
                // 开局一次性发货的特质（见 StartOnlyPerks）中途给到玩家等于空气，直接不进候选池。
                var skippedStartOnly = new List<string>();
                var skippedPrereq = new List<string>();
                foreach (var id in poolIds)
                {
                    if (chosen.Contains(id)) continue;          // 玩家已经选了
                    if (StartOnlyPerks.Contains(id)) { skippedStartOnly.Add(id); continue; }
                    // 查定义统一走 PerkDefs.Find（原版 + 本 mod）：之前用
                    // `StartingPerk.GetPerkById` → `AllPerkDefinitions()`（只有原版），
                    // 我们自己的 dsp_* 全都查不到，只能按 PoolCost 硬造（type 恒 POSITIVE、互斥信息丢失）。
                    // 2026-11-13 审查后：**查不到就跳过这个候选**，不再硬造 —— 候选少一个不影响抽取，
                    // 塞假定义进去反而会显示成「0 点 / 错误框色」。
                    StartingPerk p = PerkDefs.Find(id);
                    if (p == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 夏威夷之旅：特质 " + id
                                         + " 在定义表里查不到（原版 + mod 都查了）→ 从候选池跳过");
                        continue;
                    }
                    // 「选点前置」不满足 → 跳过（见 Prerequisites；这是前置、不是互斥）
                    if (Prerequisites.TryGetValue(id, out string need) && !chosen.Contains(need))
                    {
                        skippedPrereq.Add(id + "（需 " + need + "）");
                        continue;
                    }
                    if (Conflicts(p, chosen)) continue;         // 和已选特质互斥
                    cand.Add(p);
                }
                if (cand.Count < PickCount)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 夏威夷之旅：候选只有 " + cand.Count + " 个（需要 " + PickCount
                                     + " 个），放弃抽取");
                    return null;
                }
                if (skippedPrereq.Count > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：候选池因「选点前置」不满足跳过 "
                              + skippedPrereq.Count + " 个：" + string.Join("、", skippedPrereq.ToArray()));
                }
                if (skippedStartOnly.Count > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 夏威夷之旅：候选池跳过 " + skippedStartOnly.Count
                              + " 个「开局一次性生效」特质（抽到也无法生效）："
                              + string.Join("、", skippedStartOnly.ConvertAll(StartOnlyPerks.Describe).ToArray()));
                }

                // 目标：Σ cost = 2（因为显示值 = -cost，显示之和 -2）
                int targetCost = -TargetShownSum;

                for (int attempt = 0; attempt < 800; attempt++)
                {
                    var a = cand[UnityEngine.Random.Range(0, cand.Count)];
                    var b = cand[UnityEngine.Random.Range(0, cand.Count)];
                    var c = cand[UnityEngine.Random.Range(0, cand.Count)];
                    if (ReferenceEquals(a, b) || ReferenceEquals(a, c) || ReferenceEquals(b, c)) continue;
                    // 玩家反馈（2026-11-13，可爱的星星雨）：「随机出来的两个特性可能是重复的」——
                    // 同一 id 解析出两个不同实例时 ReferenceEquals 拦不住，这里再按 id 兜一遍。
                    if (a.id == b.id || a.id == c.id || b.id == c.id) continue;
                    if (a.cost + b.cost + c.cost != targetCost) continue;

                    var triple = new List<StartingPerk> { a, b, c };
                    var ids = new List<string> { a.id, b.id, c.id };
                    if (Conflicts(a, ids) || Conflicts(b, ids) || Conflicts(c, ids)) continue;
                    return triple;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 夏威夷培训：800 次都没抽到点数之和 = " + TargetShownSum + " 的组合");
                return null;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 夏威夷培训：候选池构建失败 " + e.Message);
                return null;
            }
        }

        /// <summary>这个特质和这批 id 里任何一个是否互斥（双向都查）。</summary>
        private static bool Conflicts(StartingPerk p, List<string> others)
        {
            try
            {
                if (p == null) return true;
                // ⚠ 玩家「未有归期」（2026-11-19）：「那个夏威夷随机特性还是会随到互斥的特性」。
                //   根因：反向检查（对方声明排斥我）原来被套在 `if (p.incompatiblePerks != null)` 里面，
                //   候选自己没有互斥列表时，反向那一半整段被跳过 —— 例如 `maimed` 声明排斥
                //   `proficient_scavenger` / `careful_scavenger` / `degenerative_osteoarthritis`，
                //   但球在候选那边看（候选列表为 null）就永远判「不冲突」，于是照样抽出来。
                //   现在两个方向各自独立跑。
                if (p.incompatiblePerks != null)
                {
                    foreach (var o in others)
                    {
                        if (string.IsNullOrEmpty(o) || o == p.id) continue;
                        if (p.incompatiblePerks.Contains(o)) return true;
                    }
                }
                foreach (var o in others)
                {
                    if (string.IsNullOrEmpty(o) || o == p.id) continue;
                    StartingPerk other = PerkDefs.Find(o);
                    if (other != null && other.incompatiblePerks != null && other.incompatiblePerks.Contains(p.id)) return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>
    /// 付费深造（2 绿，owner 设计稿 v7）：
    ///   「初始特性槽位上限增加 3 个。开局获得 648 信用点债务。由于赞助商的广告，本特质显示为正面特质。」
    ///
    /// owner 2026-11-11：债务**按周还**；与「赛博精神病」的 +3 槽位**叠加**；
    /// 「显示为正面」= 绿框 + 显示 -2（`cost = 2` + `POSITIVE`，槽位由 `extraPerkSlots` 给）。
    ///
    /// owner 2026-11-12 定案（玩家反馈「648 债务到底体现在哪，看不到欠钱」）：
    ///   「做成无法取消的夜间服务，每周一显示并扣款100，第七次只扣48。」
    ///
    /// 为什么不用原版按揭那套（`isPayingMortgage` / `mortgageWeeklyPayment`）：
    ///   原版的「债务」只有店铺按揭一种语义，它的终点写死是 `OnMortgagePaidOff()` → `IsPropertyPaid = true`
    ///   → 房契 + `ExecuteGameOver("buyout_mortgage")`（`StoreClientList.cs:3035-3058`），
    ///   而且收债 NPC `loan_shark_collect` 是 `dismissable = false`、付不出就 `Repo()` 抽货。
    ///   648 挂过去 = 还完直接通关、和「房贷」特质抢同一批字段。
    ///
    /// 现在的做法（全部借原版夜间服务那套，不碰按揭字段）：
    ///   · 往 `PlayerStore.storeService` 里放一条 `DSP_PAID_TRAINING_DEBT`，`isMandatory = true`
    ///     → `EndOfDayUIManager.BuildServiceRow` 会强制 `isUsing = true` 且复选框不可点（`:198-215`）
    ///     → 这就是「无法取消」；
    ///   · **只在周一**（`dayCounter % 7 == 1`，和「哥斯拉」周一送货同一判定）`unlocked = true`，
    ///     平时 `unlocked = false` → `InitUI` 只给 `unlocked` 的服务建行（`:179-186`）→ 平时不显示；
    ///   · 金额写进 `cost`，行程右侧直接显示 100 / 48；扣款由原版 `PlayerStore.EndNight` 的服务循环
    ///     （`:1710-1721` 的 `playerCash -= item.cost`）完成，我们只记账，不重复扣；
    ///   · 7 期：100×6 + 48 = 648（`Math.Min(100, 648 - 已还)`）。
    /// </summary>
    internal static class PaidTraining
    {
        internal const int DebtTotal = 648;   // owner 2026-11-12：首期 48 + 之后每期 100 × 6 = 648
        internal const int WeeklyPay = 100;
        internal const int FirstPay = 48;     // owner 2026-11-12：「付费服务第一天-48，后面每次100」

        /// <summary>周一：`dayCounter % 7 == 1`（和哥斯拉周一送货、卡特尔来访同一判定）。</summary>
        private const int MondayMod = 1;

        internal const string ServiceId = "DSP_PAID_TRAINING_DEBT";
        private const string ServiceNameKey = "dsp_service_paid_training";
        private const string ServiceTooltipKey = "dsp_service_paid_training_tooltip";

        private const string PaidKey = "dsp_paid_training_paid";
        private const string LastPayKey = "dsp_paid_training_last_day";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPaidTraining);

        /// <summary>
        /// 这一期该扣多少：**首期 48，之后每期 100**（48 + 100×6 = 648）。
        /// owner 2026-11-12：「付费服务第一天-48，后面每次100」——注意是**第一次**只扣 48，
        /// 最后一期仍然是 100（和 0.9.487/0.9.488 那版「最后一期 48」正好反过来）。
        /// </summary>
        private static int CurrentInstallment(out int paid)
        {
            paid = ModData.GetInt(PaidKey, 0);
            if (paid < 0) paid = 0;
            if (paid > DebtTotal) paid = DebtTotal;
            if (paid == 0) return Math.Min(FirstPay, DebtTotal);
            return Math.Min(WeeklyPay, DebtTotal - paid);
        }

        /// <summary>幂等：缺就补一条，然后按「是不是周一 / 还完没有」刷新显示与金额。</summary>
        internal static void Refresh(string reason)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return;

                // 2026-12-25 摘除回滚（审计 removal-audit）：特质被心灵重编程器 / 保护性失忆摘掉后，
                // 这一行只是 `unlocked = false` 藏起来，仍留在 storeService 存档里（还带着 isMandatory = true）。
                // 这里在 !Active 时把整行删掉；故意放在取 StoreStation 之前，场景没就绪也能收干净。
                if (!Active)
                {
                    bool removed = false;
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var s = services[i];
                        if (s != null && s.id == ServiceId) { services.RemoveAt(i); removed = true; }
                    }
                    if (removed)
                        DiagSwitch.Log(Plugin.LogTag + " 付费深造：特质已不在，存档里的隐藏债务行已移除");
                    return;
                }

                var station = StoreStation.Instance;
                if (station == null) return;

                StoreService svc = null;
                foreach (var s in services)
                {
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }
                if (svc == null)
                {
                    svc = new StoreService
                    {
                        id = ServiceId,
                        displayName = Txt.Get(ServiceNameKey),
                        tooltip = ServiceTooltipKey,
                    };
                    services.Add(svc);
                }

                int paid, pay = CurrentInstallment(out paid);
                bool done = paid >= DebtTotal;
                bool monday = DayMath.WeekdayOf(station.dayCounter) == MondayMod;
                int left = Math.Max(0, DebtTotal - paid);

                // 名字后面直接挂「还剩多少」：owner 2026-11-12 定稿显示成「学前贷:648」
                // （数字与语言无关，所以不分语种写死冒号）
                svc.displayName = Txt.Get(ServiceNameKey) + (done ? "" : ":" + left);

                svc.isMandatory = true;      // 不可取消
                svc.cost = pay;              // 这一期照扣（owner 2026-11-13：现金不够就扣成负数）
                svc.totalCooldown = 0;
                svc.currentCooldown = 0;
                svc.unlocked = Active && monday && !done;   // 只在周一出现
                svc.isUsing = svc.unlocked;                 // 非周一不扣
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 付费深造：刷新服务失败 " + e.Message); }
        }

        /// <summary>
        /// 2026-12-01 #91（玩家五行：「付费深造好像导致第一天无法跳过了，无法存档，一直在重复第一天」）：
        ///
        /// 原版 `EndOfDayUIManager.RefreshUI`（EndOfDayUIManager.cs:104-130）算的是
        /// 「所有 unlocked 且 isUsing 的服务 cost 之和」(`num`)，`endDayButton.SetInteractable(num &lt;= cash)`。
        /// 以前这里只在「**去掉我们这条**其它服务都付得起」时才放行 —— 于是
        /// 「其它服务也付不起」时按钮仍然禁用 ⇒ 结不了账 ⇒ 卡在第一天、也无法存档。
        ///
        /// owner 口径：**一律放行**，但只把我们自己这条封顶到现金（见 `ClampOwnCostToCash`），
        /// 不让玩家因为我们的服务凭空背上负债；其它服务的扣款照旧由原版负责。
        /// </summary>
        private static AccessTools.FieldRef<EndOfDayUIManager, TabletButton> _endDayButton;

        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.RefreshUI))]
        internal static class EndOfDayRefreshPatch
        {
            private static void Postfix(EndOfDayUIManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    var services = PlayerStore.Instance?.storeService;
                    if (services == null) return;
                    int total = 0, ours = 0;
                    bool hasOurs = false;
                    foreach (var s in services)
                    {
                        if (s == null || !s.unlocked || !s.isUsing) continue;
                        if (s.id == ServiceId) { hasOurs = true; ours = s.cost; }
                        total += s.cost;
                    }
                    // ⚠ 2026-12-02 #91：以前这里是 `|| ours <= 0` 提前返回 —— 第一次刷新把
                    //   `s.cost` 封顶到 0 后，下一次 `RefreshUI`（`OnToggled` 会触发，
                    //   `EndOfDayUIManager.cs:233-239`）就走这个 return，按钮交回原版判定，
                    //   现金 0 且还有其它服务时按钮会**再次变灰**，又卡住结账。
                    //   现在只要「我们这条已解锁且在选用中」就一律放行。
                    if (!hasOurs) return;

                    // ⚠ 2026-12-08 玩家反馈「有学前贷时取消部分夜间服务，合计金额会等于当前现金」：
                    //   以前这里会**改写服务费用**（`s.cost = min(原价, 现金-其它)`），于是
                    //   合计 == 其它 + (现金-其它) == 现金 —— 恒等式，取消任何一项都会重新算一遍。
                    //   现在只**读**、不写：按钮照旧放行（#91 不回归），费用保持原值，
                    //   现金不够时按原版规则扣（owner 2026-11-13 口径：扣成负数）。
                    int cash = PlayerStore.Instance.playerCash;
                    int payable = ClampOwnCostToCash(services, cash);

                    if (_endDayButton == null)
                        _endDayButton = AccessTools.FieldRefAccess<EndOfDayUIManager, TabletButton>("endDayButton");
                    var btn = _endDayButton(__instance);
                    if (btn != null)
                    {
                        btn.SetInteractable(true);      // owner 2026-12-01：一律放行，绝不再卡住结账
                        DiagSwitch.Log(Plugin.LogTag + " 付费深造：现金 " + cash + "，服务总额 " + total
                                  + "（我们这条 " + ours + "，现金可付 " + payable + "）→ 放行「结束营业」");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 付费深造：放行结束营业失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 把我们这条服务这一期的 cost 封顶到「扣掉其它已选服务后剩下的现金」，返回封顶后的值。
        ///
        /// ⚠ 只动 `ServiceId` 这一条，其它服务一毛钱都不碰（owner 2026-12-01 明确要求）。
        ///
        /// ⚠ 2026-12-02 #91 返工：以前按**总现金**封顶是错的。
        ///   原版 `PlayerStore.EndNight`（`PlayerStore.cs:1710-1721`）按 `storeService` 列表顺序
        ///   逐条 `playerCash -= item.cost`，而我们的服务是 `Refresh` 里后追加的（:462-469）⇒
        ///   轮到我们时现金已经被前面的服务扣过。例：现金 100、我们 100、其它 100 →
        ///   我们没被削 → 其它先扣 100 → 现金 0 → 再扣我们 100 → **-100**。
        ///   现在改成「现金 − 其它已选服务之和」，才真正满足 owner 的「不因我们负债」。
        ///   （其它服务若排在我们后面，这里也一并预留 —— 保守方向是少扣我们，不会多扣。）
        ///
        /// `Refresh` 每次换天都会把 `svc.cost = pay` 重算回来，所以这里改是安全的、不会固化。
        /// </summary>
        private static int ClampOwnCostToCash(System.Collections.Generic.List<StoreService> services, int cash)
        {
            if (services == null) return 0;
            int safeCash = Math.Max(0, cash);

            int others = 0;
            for (int i = 0; i < services.Count; i++)
            {
                var s = services[i];
                if (s == null || s.id == ServiceId) continue;
                if (!s.unlocked || !s.isUsing) continue;
                others += Math.Max(0, s.cost);
            }
            int available = Math.Max(0, safeCash - others);

            for (int i = 0; i < services.Count; i++)
            {
                var s = services[i];
                if (s == null || s.id != ServiceId) continue;
                if (!s.unlocked || !s.isUsing) return 0;
                int original = Math.Max(0, s.cost);
                // ⚠ 只算「现金最多能付多少」，**绝不写回 s.cost**（见调用点注释）
                int payable = Math.Min(original, available);
                DiagSwitch.Log(Plugin.LogTag + " 付费深造：现金 " + safeCash + " 扣掉其它服务 " + others
                          + " 后可用 " + available + "（本期原价 " + original
                          + "，可付 " + payable + "）——不改写费用，按原版规则扣");
                return payable;
            }
            return 0;
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { Refresh("换天"); }
        }

        /// <summary>夜里那张「结束营业」表每次打开都重刷一次，免得跨天之后状态没跟上。</summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class EndOfDayInitPatch
        {
            private static void Prefix() { Refresh("夜间服务表"); }
        }

        /// <summary>
        /// 2026-12-22 线上反馈「学前贷好像失效了」（MOONLIGHT，0.9.955）排查结论：
        ///
        /// ① 审查排除了「被 0.9.951 之后的改动盖掉」——`git log -- src/NewPerksV7.cs`
        ///    此文件最后一次改动是 0.9.945 的 d2059e2，0.9.951~0.956 没有任何提交碰过它。
        /// ② 审查排除了「BeginDay 在 storeService 重建之前跑」——`PlayerStore.StartNewGame()`
        ///    （PlayerStore.cs:879-939）和 `PlayerStore.LoadGame()`（PlayerStore.cs:1145-1274）
        ///    都**不会**调用 `BeginDay()`；`BeginDay()` 唯一的调用点是
        ///    `EndOfDayUIManager.OnEndDayButtonClick`（EndOfDayUIManager.cs:265），也就是
        ///    「睡过一晚」之后才会跑。因此**开局当天 / 读档当天**，`Refresh` 完全依赖
        ///    当晚第一次打开结算面板时的 `EndOfDayInitPatch`（上面这个 Prefix）——
        ///    如果那一次因为任何原因没补上（`PlayerStore.Instance`/`StoreStation.Instance`
        ///    尚未就绪、面板从没打开过就读盘退出、读档发生在非首次打开面板的中间态等），
        ///    这一周就会一直看不到这一行、也就不会被 `EndNightPatch` 记账——
        ///    这与玩家反馈的「好像失效了」最吻合，但只在特定时序下复现，日志没有报错
        ///    （`Refresh` 的 catch 只在真正抛异常时才打印，静默跳过不算异常）。
        /// ③ 修法：不再只赌 `BeginDay` + `InitUI` 这两个时机，照 owner 口径在更多生命周期点
        ///    补挂 `Refresh`，让它在「开局 / 读档 / 夜间面板任何一次刷新」都能自愈。
        ///    `Refresh` 本身是幂等的（见上面的函数注释），多挂几个点不会重复记账或重复建行。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class StartNewGamePatch
        {
            private static void Postfix() { Refresh("开局"); }
        }

        /// <summary>读档完成后立刻补一次，不用等玩家当晚打开结算面板。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.LoadGame))]
        internal static class LoadGamePatch
        {
            private static void Postfix() { Refresh("读档"); }
        }

        /// <summary>
        /// `EndOfDayUIManager.RefreshUI()`（EndOfDayUIManager.cs:102-131）不止在 `InitUI` 末尾调一次——
        /// 玩家勾/取消别的夜间服务会经 `OnToggled`（:233-239）单独再调一次。这里在它前面也补一次
        /// `Refresh`，保证哪怕前面几个点都没赶上，玩家只要碰一下面板也能把这一行、金额重新钉对。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.RefreshUI))]
        internal static class RefreshUiEnsurePatch
        {
            private static void Prefix() { Refresh("夜间面板刷新"); }
        }

        // ---------------------------------------------------------------- 记账
        private static bool _chargedTonight;
        /// <summary>今晚这条服务实际被扣了多少（= 现金封顶后的 cost，见 ClampToCash）。</summary>
        private static int _chargedAmount;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            /// <summary>原版服务循环就在 EndNight 里扣钱，先记住今晚这条服务会不会被扣。</summary>
            private static void Prefix()
            {
                _chargedTonight = false;
                _chargedAmount = 0;
                try
                {
                    if (!Active) return;
                    var services = PlayerStore.Instance?.storeService;
                    if (services == null) return;
                    foreach (var s in services)
                    {
                        if (s == null || s.id != ServiceId) continue;
                        // 只认「实际会被扣的钱」：原版 `playerCash -= item.cost` 扣的就是 cost。
                        // cost 已在 EndOfDayRefreshPatch → ClampOwnCostToCash 里封顶到现金，
                        // 所以这里读到多少就是玩家实际付出多少（记账不会多记）。
                        _chargedAmount = s.unlocked && s.isUsing ? Math.Max(0, s.cost) : 0;
                        _chargedTonight = _chargedAmount > 0;
                        return;
                    }
                }
                catch { }
            }

            private static void Postfix()
            {
                if (!_chargedTonight) return;
                _chargedTonight = false;
                try
                {
                    var station = StoreStation.Instance;
                    var store = PlayerStore.Instance;
                    if (station == null) return;

                    int today = station.dayCounter;
                    if (ModData.GetInt(LastPayKey, -1) == today) return;   // 同一晚只记一次账

                    int paid, _ = CurrentInstallment(out paid);
                    int pay = _chargedAmount;
                    _chargedAmount = 0;
                    if (pay <= 0) return;

                    ModData.SetInt(LastPayKey, today);
                    ModData.SetInt(PaidKey, paid + pay);
                    DiagSwitch.Log(Plugin.LogTag + " 付费深造：周一还款 -" + pay + "（累计 " + (paid + pay) + "/" + DebtTotal
                              + "，剩 " + Math.Max(0, DebtTotal - paid - pay) + "）"
                              + (store != null ? "，现金 " + store.playerCash : ""));
                    if (paid + pay >= DebtTotal)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 付费深造：648 已还清，夜间服务行之后不再出现");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 付费深造：记账失败 " + e.Message); }
            }
        }
    }
}
