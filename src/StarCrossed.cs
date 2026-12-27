using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 雄星壮志 Star-crossed（-4，绿）—— owner 2026-11-14 规格（改自 2026-11-12 版）：
    ///   「每周开始时，获得 **200** 信用点和一个随机特质，持续 **4 周**。
    ///     会依次获得特质点数为 **0 至 -3** 点的特质。」
    /// （旧规格是 100 信用点 / 5 周 / +1 至 -3；2026-11-14 owner 一起改掉了。）
    /// owner 2026-11-12 后续：「不再仅一贫如洗可选」→ 原来的 `StartType.ROCK_BOTTOM` 门控**已移除**，
    /// 这个特质现在和别的特质一样，任何开局都能选。
    ///
    /// 每周发放：`PlayerStore.BeginDay` Postfix，周一（`dayCounter % 7 == 1`，和哥斯拉送货 / 卡特尔来访同一判定）
    /// 发第 1~4 周的东西：+200 信用点 + 一个**点数匹配**的随机特质（0 / -1 / -2 / -3）。
    /// 点数口径与游戏一致：`PerkUIController` 里是 `currentPerkPoint += perk.cost`、界面显示 `-cost`，
    /// 所以「点数 0」= `cost = 0`，「点数 -3」= `cost = 3`。
    ///
    /// 发到手的特质要**真的生效**（owner 反复强调过这点）：
    ///   · 我们的特质 → 调 `StartingOptions.ApplySinglePerkStartEffect(id)`（把 OnNewGame 里那串
    ///     `if (Has(X)) …` 里对应的一条拿出来单独跑）；
    ///   · 原版特质 → 用「临时列表重放」：把 `PlayerStore.startingPerks` 临时换成只含这一个特质的列表，
    ///     调原版 `StartingPerkContent.HandleNewGamePerkBeforeItems()` / `HandleNewGamePerk()`，
    ///     再换回来。原版那两段本来就是「按当前列表里有哪些特质」挨个结算，所以只跑这一件、不会重复给别的。
    /// </summary>
    internal static class StarCrossed
    {
        internal const string PerkId = "dsp_star_crossed";

        /// <summary>每周一开始，一共 4 周；值是「界面显示的点数」（0 / -1 / -2 / -3）。</summary>
        private static readonly int[] ShownPoints = { 0, -1, -2, -3 };

        private const int CashPerWeek = 200;
        private const int MondayMod = 1;

        private const string WeekKey = "dsp_star_crossed_week";      // 已经发到第几周
        private const string LastDayKey = "dsp_star_crossed_lastday"; // 最后一次发放的天数（防同日重复）

        internal static bool Active => StartingOptions.Has(PerkId);

        // 注：owner 2026-11-12 后续「不再仅一贫如洗可选」→ 原来的可选性门控（挂
        // StartingPerkList.InitStartingPerk 按 StartType.ROCK_BOTTOM 增删）已整段删除。
        // 现在它和别的特质一样，任何开局都能选；这里只保留每周发钱 + 发特质。

        // ---------------------------------------------------------------- 每周发放

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class WeeklyPatch
        {
            private static void Postfix() { Tick("换天"); }
        }

        internal static void Tick(string reason)
        {
            try
            {
                if (!Active) return;
                var store = PlayerStore.Instance;
                var station = StoreStation.Instance;
                if (store == null || station == null) return;

                int day = station.dayCounter;
                if (DayMath.WeekdayOf(day) != MondayMod) return;         // 只在周一（每周开始）触发

                int week = 0;
                try { week = ModData.GetInt(WeekKey, 0); } catch { }
                if (week >= ShownPoints.Length) return;

                int last = -1;
                try { last = ModData.GetInt(LastDayKey, -1); } catch { }
                if (last == day) return;                  // 同一天只发一次

                store.playerCash += CashPerWeek;

                int shown = ShownPoints[week];
                var candidates = PickCandidates(shown);

                // owner 2026-12-05：改成**三选一弹窗** —— 玩家选定后才真正发放，然后才推进周次。
                // 记账（LastDayKey / WeekKey）必须放在**确认回调里**，否则玩家还没选就把这一周记掉了。
                int thisDay = day;
                int thisWeek = week;
                Action<StartingPerk> onPick = delegate (StartingPerk picked)
                {
                    try
                    {
                        if (picked != null) GrantRuntime(picked);

                        try { ModData.SetInt(LastDayKey, thisDay); } catch { }
                        try { ModData.SetInt(WeekKey, thisWeek + 1); } catch { }

                        // 2026-12-07 修复（玩家：选了电商，当天退出重进特质没了、也不能补选）：
                        // 反编译核实游戏只有两个落盘点 —— 新档 `InitialSave()`（EmporiumEntry.cs:396）
                        // 和打烊 `OnEndDayButtonClick`（EndOfDayUIManager.cs:267 `BeginDay()` → :279 `SaveGame()`）。
                        // 三选一是 `BeginDay` 的 Postfix 里打开的，而这次 BeginDay 的存档发生在**玩家确认之前**，
                        // 所以确认时的 `startingPerks.Add` 与周次记录都只是内存改动；当天中途关游戏（不睡觉、
                        // 不触发下一次打烊存档）就直接丢。读档时 `BeginDay` 也不会重跑，于是三选一不再补弹。
                        // 这里确认后主动走游戏自己的 `SaveGame()`，把「特质 + 周次/上次发放日 + 已发钱 +
                        // 特质一次性效果」一起写进当前槽。
                        //
                        // 取舍：`SaveGame()` 会编码全部背包并写槽文件（与打烊存档同一条 path），主线程可能有一次
                        // 轻微卡顿；每周最多一次、且只在玩家真的选到特质时调用（跳过 / 无候选的同步路径后面本来
                        // 就有打烊存档兜底），相对「特质白丢」可以接受。存盘失败也只记日志：特质仍在本局内存里，
                        // 下一次正常存档会带上。
                        if (picked != null && store != null)
                        {
                            try { store.SaveGame(); }
                            catch (Exception e)
                            {
                                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：确认后即时存档失败（不影响本局，"
                                                 + "下次正常存档会补上）：" + e.Message);
                            }
                        }

                        DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：第 " + (thisWeek + 1) + "/" + ShownPoints.Length
                                  + " 周（" + reason + "，第 " + thisDay + " 天）→ +" + CashPerWeek + " 信用点，点数 "
                                  + shown + " → " + (picked != null ? picked.id : "（跳过）")
                                  + "，现金 " + store.playerCash);

                        string text = Txt.Get("dsp_star_crossed_week");
                        if (string.IsNullOrEmpty(text) || text == "dsp_star_crossed_week")
                            text = "雄星壮志：第 {0} 周，+{1} 信用点，获得 {2}";
                        text = text.Replace("{0}", (thisWeek + 1).ToString())
                                   .Replace("{1}", CashPerWeek.ToString())
                                   .Replace("{2}", picked != null ? PerkName(picked.id) : "（跳过）");
                        StoreUIManager.Instance?.Notify(text);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 雄星壮志：发放收尾失败 " + e.Message);
                    }
                };

                if (candidates == null || candidates.Count == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：点数 " + shown + " 没有符合条件的候选，本周只发钱");
                    onPick(null);
                }
                else
                {
                    string title = Txt.Get("dsp_star_crossed_pick_title");
                    if (string.IsNullOrEmpty(title) || title == "dsp_star_crossed_pick_title")
                        title = "雄星壮志：第 {0} 周 —— 选择一个特质";
                    title = title.Replace("{0}", (week + 1).ToString());
                    // 三选一：钱已经发了，特质等玩家选
                    PerkChooser.Open(title, candidates, onPick);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：每周发放失败 " + e.Message);
            }
        }

        private static string PerkName(string id)
        {
            string name = id;
            try
            {
                // 原版特质没有 `dsp_*_name` 这套键，走 `GetLocalizedDisplayName()` 两种都能拿到真名
                // （反编译 StartingPerk.cs:99-111：原版 PerkTable 的 perk_<id>_name，我们走 nameProvider）。
                // 查定义走 PerkDefs.Find：`StartingPerk.GetPerkById` 只搜当前存档已选中的特质，取不到名字。
                StartingPerk p = PerkDefs.Find(id);
                if (p != null)
                {
                    string n = p.GetLocalizedDisplayName();
                    if (!string.IsNullOrEmpty(n)) name = n;
                }
            }
            catch { }
            return name;
        }

        /// <summary>
        /// **永远不能被抽到的清单** —— 这些特质的效果只存在于「选特质界面」那一刻，或者只对开局有意义，
        /// 周中塞给玩家等于空抽 / 误导：
        ///   · `dsp_startrak`：与所有特质互斥、且要在开局注入 10 个；
        ///   · `dsp_star_crossed`：自己；
        ///   · `dsp_hawaii_training`：开局注入 3 个随机特质，周中给不触发；
        ///   · `dsp_paid_training`：卖点是「槽位 +3 / 648 债务」，都是开局结算，周中给会把描述变成假话；
        ///   · `dsp_cyberpsychosis`：效果是「开局把自身换成随机 1 点负面特质」，周中给无从替换；
        ///   · `colorful_character`（奇人异士）：只加**选特质界面**的槽位上限（`maxSlot = 3`），
        ///     周中给既不加槽位、也赶不上「知名恶棍」的开局统计（那是 OnNewGame 里一次性算的）。
        ///     注意它放进「星」际迷航的候选池是有意义的（那边是开局注入，能喂知名恶棍），两处规则不同。
        /// 想再加/去掉谁，改这一个集合即可。
        /// </summary>
        // 白名单制度（owner 2026-11-28）：只抽「运行期有效」的特质，开局一次性的一律不抽。
        //   · 自研运行期有效 86 个（有 Active/Has 钩子或单发 case）；原版 48 里运行期有效 29 个。
        //     2026-12-02 补 3 个（#94 审计定性为「漏加」，三者都是纯 Has 钩子、无开局注册依赖）：
        //       `dsp_corner_market`（Trait34.cs:31/117/309）、`dsp_phone_frugal`（PhoneFrugal.cs:62/249）、
        //       `dsp_tacit_understanding`（PerkPatches.cs:58）。
        //   · 排除（兜底仍走 NeverGrant / StartOnlyPerks 过滤）：StartOnlyPerks 4 个 + 原版开局一次性 20 个 + dsp_addict（开局一次性口径）。
        internal static readonly HashSet<string> AmbitionWhitelist = new HashSet<string>
        {
            "dsp_beer_hall_orator", "dsp_berserker", "dsp_better_broker", "dsp_blood_donor", "dsp_built_on_dump", "dsp_bulk_recharge", "dsp_byproduct",
            "dsp_careless_tutor", "dsp_cellar", "dsp_charm_mushroom", "dsp_cold_shop", "dsp_corner_market", "dsp_curator", "dsp_double_minded",
            "dsp_ecommerce",
            "dsp_fifth_republic", "dsp_force_open", "dsp_foreknowledge", "dsp_former_assistant", "dsp_former_geologist", "dsp_fracture", "dsp_protective_amnesia", "dsp_fruit_battery",
            "dsp_pipeline", "dsp_the_defect",
            "dsp_fresh_produce", "dsp_gathering_storm", "dsp_godzilla", "dsp_harsh_bargain", "dsp_hawaii_training", "dsp_hero_history",
            "dsp_huge_storage", "dsp_hydro_alcohol_smooth",
            "dsp_hydro_question", "dsp_jackson_college", "dsp_jackie_chan", "dsp_jane_smith", "dsp_keen_nose", "dsp_kick_the_monkey", "dsp_labor_cost", "dsp_lagging_market", "dsp_low_interest_loan", "dsp_lucky_supply",
            "dsp_magician_piper", "dsp_manifest_destiny", "dsp_meeting_room", "dsp_money_laundering", "dsp_mortgage", "dsp_mutual_choice",
            "dsp_never_empty_handed", "dsp_new_world", "dsp_newspaper_recipe", "dsp_newspaper_stand", "dsp_nine_eleven", "dsp_no_questions",
            "dsp_no_trash", "dsp_notorious_villain", "dsp_one_for_ten_thousand", "dsp_opening_bonus", "dsp_patience_limit",
            "dsp_phone_frugal", "dsp_ration_branch", "dsp_picky_customers",
            "dsp_poet_admirer", "dsp_privilege", "dsp_prohibition", "dsp_quit_gambling", "dsp_rat_infestation", "dsp_forger", "dsp_renovate", "dsp_guerrilla_outpost", "dsp_roll_cigarette", "dsp_scav_drone", "dsp_self_built",
            "dsp_share_cigarette", "dsp_shawshank", "dsp_silvertongue", "dsp_smelting", "dsp_snack_addiction", "dsp_snake_oil",
            "dsp_speculator", "dsp_stable_partnership", "dsp_strict_crackdown", "dsp_summon_anytime", "dsp_parish_priest",
            "dsp_tacit_understanding", "dsp_tainted_witness",
            "dsp_theyre_millions", "dsp_thousand_miles", "dsp_tobacco_tax", "dsp_tokyo_3", "dsp_crazy_thursday", "dsp_universal_liquid",
            "dsp_unlicensed", "dsp_vampire", "dsp_vendetta", "dsp_wall_expansion", "dsp_wanderlust", "dsp_water_vending",
            "dsp_watermelon_merge", "dsp_wild_favor", "dsp_wild_lover", "dsp_wild_ration", "dsp_zero_cost",
            "agoraphobia", "alcohol_addiction", "alert", "ascetic", "awful_negotiator", "banned_commissary",
            "blabbermouth", "blackmail", "careful_scavenger", "diplomatic", "hoarder", "illiterate",
            "intimidating", "lucky", "maimed", "minimalist", "narcotic_addiction", "nicotine_addiction",
            "proficient_scavenger", "sawyer_crew", "secret_admirer", "sentinel", "short_sleeper", "side_street",
            "tinkerer", "unlucky", "welfare_program", "wild_bad_side", "wild_favorite",
        };

        private static readonly HashSet<string> NeverGrant =
            new HashSet<string>
            {
                PerkId,
                Startrak.PerkId,
                StartingOptions.PerkHawaiiTraining,
                StartingOptions.PerkPaidTraining,
                StartingOptions.PerkCyberpsychosis,
                "colorful_character",
            };

        /// <summary>
        /// **按当前进度动态排除**：这些特质在玩家已经做过某些事之后就毫无意义了。
        ///   · 管道畅通（`working_pipes`）：效果只是解锁 `GUTTERFLOW_TAP` 与 `RUSTWATER_TAP` 两个水龙头
        ///     （反编译 `StartingPerkContent.cs:102-106`）—— 玩家已经点过至少一级水管（任一被解锁）之后再给就是空抽。
        /// 以后 owner 要给别的特质加条件，照这个 switch 往下加即可。
        /// </summary>
        private static bool ExcludedByProgress(string id)
        {
            try
            {
                switch (id)
                {
                    case "working_pipes":
                        if (NetworkUpgrade.IsUnlocked("GUTTERFLOW_TAP")) return true;
                        if (NetworkUpgrade.IsUnlocked("RUSTWATER_TAP")) return true;
                        return false;
                    default:
                        return false;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 按「显示点数」抽出**最多 3 个候选**（owner 2026-12-05：改成三选一）。
        /// 过滤口径与原版一致：cost == -shown、不在黑名单、不因进度失效、不重复、不互斥。
        /// 池里不足 3 个就给几个（最少 1 个）。
        /// </summary>
        private static List<StartingPerk> PickCandidates(int shown)
        {
            try
            {
                int wantCost = -shown;
                var active = new List<string>();
                try
                {
                    if (PlayerStore.Instance != null && PlayerStore.Instance.startingPerks != null)
                    {
                        foreach (var p in PlayerStore.Instance.startingPerks)
                            if (p != null && p.id != null) active.Add(p.id);
                    }
                }
                catch { }

                var pool = new List<StartingPerk>();
                var skipped = new List<string>();
                var startOnly = new List<string>();
                try
                {
                    var all = StartingPerkList.AllPerkDefinitionsWithMods();
                    if (all != null)
                    {
                        foreach (var d in all)
                        {
                            if (d == null || string.IsNullOrEmpty(d.id)) continue;
                            if (d.cost != wantCost) continue;
                            if (active.Contains(d.id)) continue;
                            // 2026-11-29 加固：白名单按 id 判有同 id 冲击理论窗口（第三方复用 dsp_* id 原版 RegisterModPerk 不挡），
                            // 这里补一道 source 过滤——只认原版(source=null) + 本 mod 的定义，和赛博那道同款
                            if (d.source != null && d.source != Plugin.ModId) { skipped.Add(d.id); continue; }
                            if (!AmbitionWhitelist.Contains(d.id)) { skipped.Add(d.id); continue; }   // 白名单优先（owner 2026-11-28）：不在白名单=不抽，记到 skipped 日志
                            if (NeverGrant.Contains(d.id)) continue;
                            // owner 2026-11-24：「雄星壮志抽到 mod 新增的开局生效的特质无法生效…
                            // 不允许抽到这一类效果」。开局一次性发货的（StartOnlyPerks）不进池。
                            if (StartOnlyPerks.Contains(d.id)) { startOnly.Add(d.id); continue; }
                            if (ExcludedByProgress(d.id)) { skipped.Add(d.id); continue; }
                            if (Conflicts(d, active)) continue;
                            pool.Add(d);
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 雄星壮志：候选池构建失败 " + e.Message); }

                if (skipped.Count > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：点数 " + shown + " 的候选里，"
                              + string.Join("、", skipped.ToArray()) + " 因当前进度失效被排除");
                }

                if (startOnly.Count > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：点数 " + shown + " 的候选里，"
                              + string.Join("、", startOnly.ToArray())
                              + " 是「开局一次性生效」特质（中途抽到无法生效）被排除");
                }

                if (pool.Count == 0) return null;

                // 打乱后取前 3 个（三选一）。池 <= 3 时全给。
                var picks = new List<StartingPerk>();
                var shuffled = new List<StartingPerk>(pool);
                for (int i = shuffled.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    var t = shuffled[i]; shuffled[i] = shuffled[j]; shuffled[j] = t;
                }
                for (int i = 0; i < shuffled.Count && picks.Count < 3; i++) picks.Add(shuffled[i]);
                return picks;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：抽取失败 " + e.Message);
                return null;
            }
        }

        private static bool Conflicts(StartingPerk p, List<string> others)
        {
            try
            {
                if (p == null || others == null || others.Count == 0) return false;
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

        /// <summary>
        /// 真正把特质挂上身，并把它的一次性效果跑一遍（owner 要求「抽到部分特质要能局内生效」）：
        ///   · 我们的特质 → `StartingOptions.ApplySinglePerkStartEffect(id)`，
        ///     就是把 OnNewGame 里那串 `if (Has(X)) …` 按 id 单独跑一遍（发物品 / 改房贷 / 解锁等）；
        ///     纯 Harmony 钩子的特质挂上列表就立刻生效。
        ///   · 原版特质 → 「临时列表重放」：把 `startingPerks` 临时换成只含这一个特质的列表，
        ///     调原版 `HandleNewGamePerkBeforeItems()`（囤积癖堆垃圾）+ `HandleNewGamePerk()`
        ///     （存款 / 房租 / 各派系声望 / 磁带迷磁带 / 售货机 / 水龙头 / 黄金地段 / 拐杖 …），再换回来。
        ///     这两段本来就是「按当前列表有哪些特质」逐个结算，所以只跑这一件、不会重复给别的。
        ///   · 额外补一处：低保户的 `InitWelfareProgram()` 原版是在 `NewGameData` 里叫的（不在那两段里），
        ///     周中拿到要自己补一次（内部有 `isStampIntroduced` 幂等保护）。
        /// </summary>
        private static void GrantRuntime(StartingPerk def)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.startingPerks == null) return;

                // 2026-11-29 保险丝：白名单（AmbitionWhitelist, Pick :231）正常时永远不触发；
                // 只防未来白名单漏更/手滑 —— 非 dsp_ 且不在原版 48 id 里的候选一律拒发
                string guardId = def != null ? (def.id ?? "") : "";
                if (!guardId.StartsWith("dsp_", StringComparison.Ordinal)
                    && System.Array.IndexOf(StartingOptions.VanillaPerkIds, guardId) < 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 雄星壮志：候选 " + guardId
                                   + " 不在白名单却到达发放口，已拦截（第三方/未知特质不发放）");
                    return;
                }

                if (!store.startingPerks.Contains(def)) store.startingPerks.Add(def);

                string id = def.id ?? "";
                if (id.StartsWith("dsp_", StringComparison.Ordinal))
                {
                    // 我们自己的特质：走显式派发
                    StartingOptions.ApplySinglePerkStartEffect(id);
                }
                else
                {
                    // 原版特质：临时列表重放原版那两段结算（只含这一个特质 → 不会重复给别的）
                    var saved = store.startingPerks;
                    try
                    {
                        var temp = new List<StartingPerk> { def };
                        store.startingPerks = temp;
                        try { StartingPerkContent.HandleNewGamePerkBeforeItems(); } catch { }
                        try { StartingPerkContent.HandleNewGamePerk(); } catch { }
                    }
                    finally
                    {
                        store.startingPerks = saved;
                    }
                }

                // 低保户：开局那套「邮票指南 + 导师便条 + 放大镜」由 NewGameData 单独发，周中要补
                if (id == "welfare_program")
                {
                    try { StartingPerkContent.InitWelfareProgram(); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 雄星壮志：初始化低保户失败 " + e.Message); }
                }

                DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：已发放 " + id + " 并执行其一次性效果");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：发放 " + (def != null ? def.id : "?") + " 失败 " + e);
            }
        }
    }
}
