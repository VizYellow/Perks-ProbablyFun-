using System;
using System.Collections.Generic;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特质分类静态表（owner「特性分类v2」2026-12-04 11:45 定稿，288 条 id → 8 组）。
    ///
    ///   · **一个 id 可属多组**：值是 string[]，元素可以是单组名，也可以是「A/B」斜杠合并串
    ///     （两种写法定稿数据里都有，GroupsOf 统一拆开）；
    ///   · 查不到的 id 归「未分类」——第三方 mod 的未知特质天然落这；
    ///   · 来源判定走运行时全集：`StartingPerkList.AllPerkDefinitions()`（原版 48）= 原版，
    ///     `dsp_` 前缀 = 本 mod，其余 = 其它 mod（游戏 RegisterModPerk 不记来源名，拆不出更细）。
    ///
    /// ⚠ 数据由 _notes\perk-categories-final.cs.txt 定稿直接拷入，不要手改；要改分类先改定稿再重包。
    /// </summary>
    internal static class PerkCategories
    {
// 生成自 owner 特性分类v2.txt（2026-12-04 11:45 最终版）。工具：_tools\gen-final-categories.py
// 组名（显示顺序）：
internal static readonly string[] GroupNames =
{
    "旧世界",  // Old World
    "人脉网络",  // Networking
    "声名鹊起",  // Rising Fame
    "精打细算",  // Penny Pinching
    "暗中交易",  // Shady Deals
    "口袋工厂",  // Yourscraft
    "夜勤人",  // Night Shift
    "未分类",  // Misc
};

// id → 组（一个 id 可属多组；查不到归「未分类」）
internal static readonly Dictionary<string, string[]> OfPerk = new Dictionary<string, string[]>
{
    { "agoraphobia", new[] { "夜勤人" } },
    { "alcohol_addiction", new[] { "精打细算" } },
    { "alert", new[] { "精打细算" } },
    { "ascetic", new[] { "精打细算" } },
    { "aug_menace", new[] { "未分类" } },
    { "awful_negotiator", new[] { "精打细算" } },
    { "bad_lease", new[] { "精打细算" } },
    { "banned_commissary", new[] { "夜勤人" } },
    { "blabbermouth", new[] { "声名鹊起" } },
    { "blackmail", new[] { "精打细算/暗中交易" } },
    { "careful_scavenger", new[] { "夜勤人" } },
    { "colorful_character", new[] { "未分类" } },
    { "convict", new[] { "声名鹊起" } },
    { "degenerative_osteoarthritis", new[] { "夜勤人" } },
    { "diplomatic", new[] { "声名鹊起" } },
    { "dsp_addict", new[] { "精打细算" } },
    { "dsp_around_world_80", new[] { "旧世界" } },
    { "dsp_beer_hall_orator", new[] { "旧世界/声名鹊起" } },
    { "dsp_berserker", new[] { "旧世界/夜勤人" } },
    { "dsp_better_broker", new[] { "人脉网络" } },
    { "dsp_blood_donor", new[] { "夜勤人/精打细算" } },
    { "dsp_built_on_dump", new[] { "夜勤人" } },
    { "dsp_byproduct", new[] { "人脉网络/精打细算" } },
    { "dsp_career_advice", new[] { "未分类" } },
    { "dsp_careless_tutor", new[] { "未分类" } },
    { "dsp_cellar", new[] { "口袋工厂" } },
    { "dsp_charm_mushroom", new[] { "口袋工厂" } },
    { "dsp_cold_shop", new[] { "口袋工厂" } },
    { "dsp_corner_market", new[] { "精打细算" } },
    { "dsp_cyberpsychosis", new[] { "未分类" } },
    { "dsp_double_minded", new[] { "精打细算" } },
    { "dsp_ecommerce", new[] { "人脉网络" } },
    { "dsp_fifth_republic", new[] { "旧世界" } },
    { "dsp_force_open", new[] { "口袋工厂" } },
    { "dsp_fresh_produce", new[] { "口袋工厂" } },
    { "dsp_foreknowledge", new[] { "精打细算" } },
    { "dsp_former_assistant", new[] { "人脉网络/精打细算" } },
    { "dsp_former_geologist", new[] { "未分类" } },
    { "dsp_fracture", new[] { "夜勤人" } },
    { "dsp_fruit_battery", new[] { "口袋工厂" } },
    { "dsp_gathering_storm", new[] { "人脉网络" } },
    { "dsp_godzilla", new[] { "旧世界/夜勤人" } },
    { "dsp_harsh_bargain", new[] { "声名鹊起" } },
    { "dsp_hawaii_training", new[] { "旧世界" } },
    { "dsp_hero_history", new[] { "声名鹊起" } },
    { "dsp_hydro_alcohol_smooth", new[] { "口袋工厂" } },
    { "dsp_hydro_question", new[] { "口袋工厂" } },
    { "dsp_jackie_chan", new[] { "旧世界/夜勤人" } },
    { "dsp_jane_smith", new[] { "未分类" } },
    { "dsp_keen_nose", new[] { "精打细算" } },
    { "dsp_labor_cost", new[] { "精打细算" } },
    { "dsp_lagging_market", new[] { "精打细算" } },
    { "dsp_lucky_supply", new[] { "人脉网络" } },
    { "dsp_magician_piper", new[] { "旧世界/夜勤人" } },
    { "dsp_manifest_destiny", new[] { "旧世界/精打细算" } },
    { "dsp_meeting_room", new[] { "精打细算" } },
    { "dsp_huge_storage", new[] { "精打细算" } },
    { "dsp_money_laundering", new[] { "精打细算/暗中交易" } },
    { "dsp_mortgage", new[] { "精打细算" } },
    { "dsp_mutual_choice", new[] { "精打细算" } },
    { "dsp_never_empty_handed", new[] { "精打细算/暗中交易" } },
    { "dsp_new_world", new[] { "旧世界" } },
    { "dsp_newspaper_recipe", new[] { "精打细算", "口袋工厂" } },
    { "dsp_newspaper_stand", new[] { "精打细算", "声名鹊起" } },
    { "dsp_nine_eleven", new[] { "旧世界" } },
    { "dsp_no_questions", new[] { "暗中交易" } },
    { "dsp_no_trash", new[] { "暗中交易" } },
    { "dsp_notorious_villain", new[] { "精打细算" } },
    { "dsp_one_for_ten_thousand", new[] { "声名鹊起" } },
    { "dsp_opening_bonus", new[] { "精打细算" } },
    { "dsp_paid_training", new[] { "精打细算" } },
    { "dsp_patience_limit", new[] { "未分类" } },
    { "dsp_phone_frugal", new[] { "人脉网络/精打细算" } },
    { "dsp_picky_customers", new[] { "精打细算" } },
    { "dsp_pipeline", new[] { "口袋工厂" } },
    { "dsp_poet_admirer", new[] { "人脉网络/精打细算" } },
    { "dsp_presbyopia", new[] { "未分类" } },
    { "dsp_privilege", new[] { "精打细算", "声名鹊起" } },
    { "dsp_prohibition", new[] { "暗中交易/精打细算" } },
    { "dsp_protective_amnesia", new[] { "未分类" } },
    { "dsp_rat_infestation", new[] { "精打细算" } },
    { "dsp_renovation", new[] { "精打细算", "夜勤人", "口袋工厂" } },
    { "dsp_guerrilla_outpost", new[] { "声名鹊起" } },
    { "dsp_roll_cigarette", new[] { "暗中交易" } },
    { "dsp_forger", new[] { "口袋工厂" } },
    { "dsp_renovate", new[] { "口袋工厂" } },
    { "dsp_scav_drone", new[] { "夜勤人" } },
    { "dsp_self_built", new[] { "精打细算" } },
    { "dsp_share_cigarette", new[] { "精打细算", "声名鹊起" } },
    { "dsp_shawshank", new[] { "旧世界/精打细算" } },
    { "dsp_silvertongue", new[] { "精打细算" } },
    { "dsp_smelting", new[] { "口袋工厂" } },
    { "dsp_snack_addiction", new[] { "精打细算" } },
    { "dsp_snake_oil", new[] { "旧世界/精打细算" } },
    { "dsp_speculator", new[] { "精打细算" } },
    { "dsp_stable_partnership", new[] { "人脉网络/精打细算" } },
    { "dsp_star_crossed", new[] { "未分类" } },
    { "dsp_startrak", new[] { "旧世界" } },
    { "dsp_strict_crackdown", new[] { "未分类" } },
    { "dsp_summon_anytime", new[] { "人脉网络" } },
    { "dsp_parish_priest", new[] { "旧世界" } },
    { "dsp_tacit_understanding", new[] { "声名鹊起/暗中交易" } },
    { "dsp_tainted_witness", new[] { "暗中交易" } },
    { "dsp_the_defect", new[] { "口袋工厂" } },
    { "dsp_theyre_millions", new[] { "旧世界" } },
    { "dsp_thousand_miles", new[] { "精打细算" } },
    { "dsp_tobacco_tax", new[] { "暗中交易/精打细算" } },
    { "dsp_tokyo_3", new[] { "旧世界/精打细算" } },
    { "dsp_crazy_thursday", new[] { "精打细算" } },
    { "dsp_universal_liquid", new[] { "口袋工厂" } },
    { "dsp_unlicensed", new[] { "暗中交易/精打细算" } },
    { "dsp_vampire", new[] { "旧世界/精打细算" } },
    { "dsp_vendetta", new[] { "夜勤人" } },
    { "dsp_wall_expansion", new[] { "暗中交易" } },
    { "dsp_wanderlust", new[] { "夜勤人" } },
    { "dsp_water_vending", new[] { "口袋工厂" } },
    { "dsp_watermelon_merge", new[] { "口袋工厂" } },
    { "dsp_wild_favor", new[] { "人脉网络" } },
    { "dsp_wild_lover", new[] { "人脉网络" } },
    { "dsp_wild_ration", new[] { "人脉网络/夜勤人" } },
    { "dsp_zero_cost", new[] { "精打细算/暗中交易" } },
    { "gambling_addiction", new[] { "精打细算" } },
    { "handy", new[] { "口袋工厂" } },
    { "hoarder", new[] { "夜勤人/精打细算" } },
    { "illiterate", new[] { "未分类" } },
    { "intimidating", new[] { "暗中交易" } },
    { "known_snitch", new[] { "声名鹊起" } },
    { "lucky", new[] { "未分类" } },
    { "maimed", new[] { "夜勤人" } },
    { "makeshift_reactor", new[] { "口袋工厂" } },
    { "minimalist", new[] { "精打细算" } },
    { "model_citizen", new[] { "声名鹊起" } },
    { "narcotic_addiction", new[] { "精打细算" } },
    { "nicotine_addiction", new[] { "精打细算" } },
    { "prime_real_estate", new[] { "精打细算" } },
    { "proficient_scavenger", new[] { "夜勤人" } },
    { "public_enemy", new[] { "声名鹊起" } },
    { "revolution_sympathizer", new[] { "声名鹊起" } },
    { "saving", new[] { "精打细算" } },
    { "sawyer_crew", new[] { "人脉网络" } },
    { "secret_admirer", new[] { "人脉网络" } },
    { "sentinel", new[] { "精打细算" } },
    { "short_sleeper", new[] { "夜勤人" } },
    { "side_street", new[] { "精打细算" } },
    { "sycophant", new[] { "声名鹊起" } },
    { "tapehead", new[] { "精打细算" } },
    { "tinkerer", new[] { "口袋工厂" } },
    { "unlucky", new[] { "未分类" } },
    { "vending", new[] { "口袋工厂" } },
    { "welfare_program", new[] { "精打细算" } },
    { "well_connected", new[] { "声名鹊起" } },
    { "wild_bad_side", new[] { "精打细算" } },
    { "wild_favorite", new[] { "人脉网络/精打细算" } },
    { "working_pipes", new[] { "口袋工厂" } },
};

        /// <summary>查不到分类时的兜底组（= GroupNames 里那个「未分类」）。</summary>
        internal const string FallbackGroup = "未分类";

        private static HashSet<string> _vanillaIds;

        /// <summary>原版特质 id 全集（懒加载，缓存 AllPerkDefinitions 的 48 个 id）。</summary>
        internal static HashSet<string> VanillaIds
        {
            get
            {
                if (_vanillaIds == null)
                {
                    _vanillaIds = new HashSet<string>();
                    try
                    {
                        foreach (var p in StartingPerkList.AllPerkDefinitions())
                        {
                            if (p != null && !string.IsNullOrEmpty(p.id)) _vanillaIds.Add(p.id);
                        }
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogWarning(Plugin.LogTag + " 特质分类：取原版特质全集失败（来源判定退回前缀规则）" + e.Message);
                    }
                }
                return _vanillaIds;
            }
        }

        /// <summary>
        /// 这条 id 属于哪些组（多组归属全展开，斜杠合并串也拆开）。
        /// 查不到 → 只含「未分类」。
        /// </summary>
        internal static List<string> GroupsOf(string id)
        {
            var result = new List<string>();
            if (!string.IsNullOrEmpty(id) && OfPerk.TryGetValue(id, out var groups) && groups != null)
            {
                for (int i = 0; i < groups.Length; i++)
                {
                    var g = groups[i];
                    if (string.IsNullOrEmpty(g)) continue;
                    if (g.IndexOf('/') >= 0)
                    {
                        var parts = g.Split('/');
                        for (int j = 0; j < parts.Length; j++)
                        {
                            if (!string.IsNullOrEmpty(parts[j]) && !result.Contains(parts[j])) result.Add(parts[j]);
                        }
                    }
                    else if (!result.Contains(g))
                    {
                        result.Add(g);
                    }
                }
            }
            if (result.Count == 0) result.Add(FallbackGroup);
            return result;
        }

        /// <summary>这条 id 是否属于某个组（多组归属的特质在每个所属组都出现）。</summary>
        internal static bool InGroup(string id, string group)
        {
            if (string.IsNullOrEmpty(group)) return true;
            var groups = GroupsOf(id);
            return groups.Contains(group);
        }

        /// <summary>
        /// 兼容旧调用（PerkTabs.cs:58）：返回**主组**（GroupsOf 的第一个）。
        /// 多组归属的特质按第一个组显示；筛选请用 InGroup/GroupsOf。
        /// </summary>
        internal static string GroupOf(string id)
        {
            var groups = GroupsOf(id);
            return (groups != null && groups.Count > 0) ? groups[0] : FallbackGroup;
        }

        /// <summary>来源档位：0=原版 1=本 mod（dsp_ 前缀） 2=其它 mod。</summary>
        internal static int SourceOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return 2;
            try
            {
                if (VanillaIds.Contains(id)) return 0;      // 运行时全集优先（第三方无前缀 id 不会误判）
            }
            catch { }
            if (id.StartsWith("dsp_", StringComparison.Ordinal)) return 1;
            return 2;
        }
    }
}
