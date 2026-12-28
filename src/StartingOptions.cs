using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 开局专精「经销商」+ 7 个开局特质。
    /// 注册时机：OnEnable()（ModLoader 在 Harmony.PatchAll 之后调用）。
    /// 专精发货：游戏在 NewGameData.HandleInitialItem 里回调我们传进去的 onStart。
    /// 特质效果：游戏不认我们的 id，效果自己实现，判定用 ModHelper.IsStartingPerkActive()。
    /// </summary>
    public static class StartingOptions
    {
        // ---------------- 专精：经销商 ----------------
        public const string ScenarioId = "dsp_distributor_start";

        // 经销商开局信用点 = 600（owner 2026-12-09 新稿：与原版新档基准 600 一致。
        // MODDED 开局不会走原版 startType 的现金逻辑，所以这里直接写最终值）
        private const int StartingCash = 600;
        /// <summary>原版开局现金（反编译 `PlayerStore.StartNewGame()` 里 `playerCash = 600`，PlayerStore.cs:821）。</summary>
        internal const int VanillaStartingCash = 600;
        /// <summary>
        /// 王尔德恩惠 = 400（owner 2026-12-09 新稿恢复这一条；2026-11-29 曾按旧设计稿删掉）。
        /// </summary>
        internal const int StarterWildFavor = 400;

        // 2026-12-20 清单（最终权威）：自媒体商家只保留「额外四位独特供货商电话 / 职业解锁给电话 /
        //   储藏区 / 400 王尔德恩惠」。转盘里原有的「展示柜扩建 I」不在清单内 → 删掉；
        //   2026-12-18 已删四大供货商解锁（BREWER / CHEMIST / PHARMA / MINER）。
        //   老存档里已经解锁的升级不回收（state 保持 2），只影响新开局。
        private static readonly string[] UnlockedUpgrades =
        {
            // 空：清单未列的「展示柜扩建 I」已于 2026-12-20 移除。
        };

        // 冶炼「一些废金属」的具体数量：6 份
        private static readonly int SmeltingScrapCount = 6;

        // ---------------- 特质 ----------------
        /// <summary>原版「索耶的伙计」——会接管垃圾桶/清洁相关的事，和「建在垃圾场」冲突（与「没有垃圾」已不互斥）。</summary>
        private const string SawyerCrewPerkId = "sawyer_crew";

        /// <summary>存档 mod data：本局是否选中了「经销商」专精。</summary>
        private const string ScenarioFlagKey = "dsp_scenario_active";

        public const string PerkWanderlust = "dsp_wanderlust";            // 漫游癖 0
        public const string PerkSmelting = "dsp_smelting";                // 冶炼 -1
        public const string PerkEcommerce = "dsp_ecommerce";              // 电商 0
        public const string PerkOnDump = "dsp_built_on_dump";             // 建在垃圾场上 0
        public const string PerkTacit = "dsp_tacit_understanding";        // 心照不宣 0
        public const string PerkNoTrash = "dsp_no_trash";                 // 没有垃圾 0
        public const string PerkFormerAssistant = "dsp_former_assistant"; // 前助理 -1
        public const string PerkPhoneFrugal = "dsp_phone_frugal";         // 高昂话费 0
        public const string PerkPresbyopia = "dsp_presbyopia";            // 老花眼 +1
        public const string PerkZeroCost = "dsp_zero_cost";                // 零元购 -1（绿框）
        public const string PerkShawshank = "dsp_shawshank";               // 肖申克的救赎 -1（绿）
        public const string PerkWallExpansion = "dsp_wall_expansion";      // 墙洞扩建 -1（绿，只把墙洞变 4×4）
        /// <summary>原版特质「无订阅」的 id（StartingPerkList.UNSUBSCRIBED）——它让报纸根本不上门。</summary>
        internal const string VanillaUnsubscribedId = "unsubscribed";
        /// <summary>原版「配给站拒之门外」（禁止进入配给站）。</summary>
        internal const string VanillaBannedCommissaryId = "banned_commissary";

        public const string PerkNewspaperRecipe = "dsp_newspaper_recipe";  // 报纸指南 0
        public const string PerkShareCigarette = "dsp_share_cigarette";    // 有烟同享 0
        public const string PerkNoQuestions = "dsp_no_questions";         // 莫问来路 0
        public const string PerkMortgage = "dsp_mortgage";                // 房贷 0
        public const string PerkWildFavor = "dsp_wild_favor";              // 王尔德的人情 1
        public const string PerkSelfBuilt = "dsp_self_built";              // 自建房 -3（中性）
        public const string PerkCellar = "dsp_cellar";                     // 窖藏 1
        public const string PerkStablePartnership = "dsp_stable_partnership"; // 稳定合作 0（中性）
        public const string PerkBetterBroker = "dsp_better_broker";        // 负责的掮客 -1（绿）
        public const string PerkNotoriousVillain = "dsp_notorious_villain"; // 知名恶棍 -1（红）
        public const string PerkCyberpsychosis = "dsp_cyberpsychosis";      // 赛博精神病 0（+3 槽位）
        public const string PerkSnackAddiction = "dsp_snack_addiction";     // 零食成瘾 1（红）
        public const string PerkOpeningBonus = "dsp_opening_bonus";         // 开门红 0（7% 交易奖励逐日递减）
        public const string PerkByproduct = "dsp_byproduct";             // 厂商副业 0（绿，成交后厂商再带相似物品来一次）
        public const string PerkWildLover = "dsp_wild_lover";
        public const string PerkForeKnowledge = "dsp_foreknowledge";
        public const string PerkSpeculator = "dsp_speculator";
        public const string PerkPickyCustomers = "dsp_picky_customers";
        public const string PerkHarshBargain = "dsp_harsh_bargain";
        public const string PerkSilvertongue = "dsp_silvertongue";          // 油嘴滑舌 -1（绿）
        public const string PerkMeetingRoom = "dsp_meeting_room";          // 碰头房 +1（红，主物品栏少两行）
        /// <summary>细致收纳 -1（绿）：主物品栏 24×10 → 25×11（owner 设计稿原文，2026-12-14 调整）。</summary>
        public const string PerkHugeStorage = "dsp_huge_storage";
        public const string PerkRatInfestation = "dsp_rat_infestation";     // 鼠患 +1（红，每天垃圾桶里堆老鼠屎）
        public const string PerkColdShop = "dsp_cold_shop";                 // 冷品店 -2（破旧冰箱+冰镇啤酒冰淇淋）
        /// <summary>生鲜（-1，POSITIVE 绿框；清单 L42-43，2026-12-20 新增）：所有食物可入冰箱；非加工鱼/肉/蔬果冷藏 +15%。</summary>
        public const string PerkFreshProduce = "dsp_fresh_produce";
        public const string PerkGodzilla = "dsp_godzilla";                  // 哥斯拉 -4（吃核废料换夜间行动）
        public const string PerkStrictCrackdown = "dsp_strict_crackdown";    // 严厉追查 +2（红，无腐败警+热度减半；owner 2026-11-26 由 +1 调为 +2）
        public const string PerkNeverEmptyHanded = "dsp_never_empty_handed"; // 贼不走空 -1（绿，空手而归 +15）
        public const string PerkPatienceLimit = "dsp_patience_limit";        // 耐心有限 +1（红，顾客只留 1 分钟）
        public const string PerkHeroHistory = "dsp_hero_history";            // 英雄史观 -1（绿，剧情人物双倍声望）
        public const string PerkGatheringStorm = "dsp_gathering_storm";       // 风云际会 0（通缉犯概率翻倍）
        public const string PerkFormerGeologist = "dsp_former_geologist";     // 前地质学家 0（绿，尝一口看成分）
        public const string PerkFruitBattery = "dsp_fruit_battery";           // 水果电池 -1（绿，营养果当电池）
        public const string PerkProhibition = "dsp_prohibition";           // 禁酒令 0（所有酒水 = 中级违禁品）
        public const string PerkTobaccoTax = "dsp_tobacco_tax";            // 烟草税 0（香烟 +50% 零售，加价部分抽 90% 税 → 玩家只拿加价的 10%）
        /// <summary>卷烟 0（绿，owner 2026-12-22）：填料草 + 报纸 → 赝品烟（土制 -50% / 简易自制），出售这种烟记 ENDANGERMENT（见 RollCigarette.cs）。</summary>
        public const string PerkRollCigarette = "dsp_roll_cigarette";
        public const string PerkForger = "dsp_forger";
        public const string PerkRenovate = "dsp_renovate";
        public const string PerkBloodDonor = "dsp_blood_donor";            // 献血者 0（绿，右键血袋换血袋）
        public const string PerkForceOpen = "dsp_force_open";              // 暴力破拆 0（绿，切割机/撬棍强行开箱）
        public const string PerkVendetta = "dsp_vendetta";                 // 仇家 +1（红，不带武器不能夜间行动）
        public const string PerkGuerrillaOutpost = "dsp_guerrilla_outpost";         // 游击据点 -1（绿：每天打烊前一名革命军；革命军声望>20 时奥丁成交后策划 2~4 天后的事件并告知）
        public const string PerkKeenNose = "dsp_keen_nose";                                 // 敏锐嗅觉 -1（绿）
        public const string PerkLaggingMarket = "dsp_lagging_market";                       // 迟滞市场 -1（绿）
        public const string PerkMoneyLaundering = "dsp_money_laundering";                   // 洗钱 -2（花 2 点）
        public const string PerkScavDrone = "dsp_scav_drone";               // 拾荒无人机 -1（绿，夜间多两只手、垃圾变少）
        public const string PerkHydroQuestion = "dsp_hydro_question"; // 水管水培 -2（绿，水管上种 2~6 株、忽略矿物质浓度，开局送 2 颗填料草种子）
        // 酒精畅通 0（中性，2026-11-21 设计稿新增）：管道水的大部分杂质被淀粉/酒精取代（两者都算污染）
        public const string PerkAlcoholSmooth = "dsp_hydro_alcohol_smooth";
        // 80天环游地球 0（2026-11-21 设计稿改名，原「宇宙真理」）：第 80 天开局 + 1000 信用点 + 15 全派系声望 + 一周重放事件
        public const string PerkAroundWorld80 = "dsp_around_world_80";
        // 万能液体 -1（绿，花 1 点，2026-11-21 国家特质设计稿「俄罗斯」）：
        // 努特加可以当螺丝刀/等离子切割机/剪线钳/模组提取器用，开局送一瓶努特加
        public const string PerkUniversalLiquid = "dsp_universal_liquid";
        // 成龙 0（中性，2026-11-21 国家特质设计稿「中国」）：
        // 垃圾（JUNK）拼合成近战武器；电话铃声换成亚洲主题旋律（等 owner 资产）
        public const string PerkJackieChan = "dsp_jackie_chan";
        // 美丽新世界 2（绿，花 2 点，2026-11-21 国家特质设计稿「英国」）：
        // 治安部改名仁爱部 + 全新 10 档声望奖惩，且不再「检查」（见 NewWorld.cs）
        public const string PerkNewWorld = "dsp_new_world";
        // 啤酒馆演说家 -1（绿，花 1 点，2026-11-21 国家特质设计稿「德国」）：
        // 初始一箱红魔鬼啤酒，每卖出一瓶红魔鬼啤酒给买家派系 +0.1 声望
        public const string PerkBeerHallOrator = "dsp_beer_hall_orator";
        // 昭昭天命 -2（绿，花 2 点，2026-11-21 国家特质设计稿「美国」）：
        // 幸运=天数（封顶50），初始所有甜食各一份
        public const string PerkManifestDestiny = "dsp_manifest_destiny";
        // 第三新东京市 3（红，送 3 点，2026-11-21 国家特质设计稿「日本」）：
        // 第三新东京市：房租 +50%、房价翻倍、初始枪械霓虹灯牌；送 2 点（owner 2026-11-27 由 +3 削弱为 +2）
        public const string PerkTokyo3 = "dsp_tokyo_3";
        // 摇摆 -1（绿，花 1 点，2026-11-21 国家特质设计稿「法国」）：
        // 奇数日和女性交易 +5% 交易奖励，偶数日改为和男性
        public const string PerkDoubleMinded = "dsp_double_minded";
        // 狂战士 0（中性，2026-11-21 国家特质设计稿「北欧」）：
        // owner 2026-12-25 重做：服用麻醉品或酒精 → 次日开始在随机一个可用的夜间地点醒来；轻伤不阻碍行动
        public const string PerkBerserker = "dsp_berserker";
        // 吸血鬼 1（红，送 1 点，2026-11-21 国家特质设计稿「罗马尼亚」）：
        // 定期吸血袋否则 -8% 交易惩罚；吸蓝血得舌灿莲花直到再次饥渴；与舌灿莲花互斥；开局送血袋
        public const string PerkVampire = "dsp_vampire";
        // 第五共和国 1（红，送 1 点，2026-11-21 国家特质设计稿「韩国」）：
        // 每周出现「治安部预算增加」事件 + 当天突击检查
        public const string PerkFifthRepublic = "dsp_fifth_republic";
        // 9-ELEVEn -2（绿，花 2 点，2026-11-21 国家特质设计稿「中东」）：
        // 用举报卢的资金买自动售货机+售水机；她不久后回来算账
        public const string PerkNineEleven = "dsp_nine_eleven";
        public const string PerkWatermelonMerge = "dsp_watermelon_merge"; // 合成大西瓜 0（绿，两个同级同类作物合成更大的）
        public const string PerkNewspaperStand = "dsp_newspaper_stand";   // 报亭 -1（绿，夜间服务送报纸 + 卖报纸）
        public const string PerkPoetAdmirer = "dsp_poet_admirer";         // 诗人仰慕者 0（绿，仰慕者纸条变 50 信用点奢侈品 + 爱情诗）
        public const string PerkMagicianPiper = "dsp_magician_piper";     // 魔笛手 -2（绿，每带一只老鼠多拾荒一次；暗格带喂食机+屠宰机）
        public const string PerkCarelessTutor = "dsp_careless_tutor";     // 粗心的导师 1（负面：收不到报纸、事件不上日历）

        public const string PerkCrazyThursday = "dsp_crazy_thursday";        // 疯狂星期四 -1（绿：周三配给站必遭窃；周四食物窃贼/扒手/小偷来销赃）
        public const string PerkSnakeOil = "dsp_snake_oil";                 // 蛇油 0（绿，开局 20 瓶淀粉级梦尘）
        public const string PerkCharmMushroom = "dsp_charm_mushroom";        // 魅惑菇 0（蘑菇算食物）
        public const string PerkJaneSmith = "dsp_jane_smith";                // 张娟 +1（红，所有人名字变张伟/张娟）
        public const string PerkMutualChoice = "dsp_mutual_choice";          // 双向选择 0（绿，未成交顾客离店→队列+1）
        public const string PerkUnlicensed = "dsp_unlicensed";              // 无证经营 +1（红，贸易委员会首周就上门）
        public const string PerkWaterVending = "dsp_water_vending";          // 自动售水机 -2（绿，开局自带售水机 + 3 个 2L 塑料瓶，base 瓶装满 2L 水）
        public const string PerkLuckySupply = "dsp_lucky_supply";
        // 王尔德的配给站 0（绿）：配给券 1:1 换成「王尔德的恩惠」，配给站改用恩惠购物（owner 2026-11-14）
        public const string PerkWildRation = "dsp_wild_ration";
        // 污点证人 0（绿）：击杀改造体或有效举报后，调查进度 -10（owner 2026-11-25 拍板；一次性结算，不叠）
        public const string PerkTaintedWitness = "dsp_tainted_witness";
        // 随叫随到 -1（绿）：所有联系人立刻上门 + 联系人冷却 -1 天（owner 2026-11-25；2026-11-26 改为正面/绿）
        public const string PerkSummonAnytime = "dsp_summon_anytime";

        // ---- #34（owner 2026-11-28）----
        /// <summary>囤货居奇：事件的价格修正只在对你有利时生效（cost=3，绿/花点；owner 2026-12-20 削弱为 -4，2026-12-21 中午再调为 -3）。</summary>
        public const string PerkCornerMarket = "dsp_corner_market";
        /// <summary>人力成本：人脉网络 + 夜间服务要付的钱 +35%（cost=3，花 3 点，绿）。</summary>
        public const string PerkLaborCost = "dsp_labor_cost";
        /// <summary>装修：开局第一周普通顾客不上门、房东不收租、基础吸引力 +100（cost=2，绿/花点）。</summary>
        public const string PerkRenovation = "dsp_renovation";

        /// <summary>
        /// 瘾君子（0 点，NEUTRAL 黄；owner 2026-11-27 定框色）：点数不低于 -3 也能开局；
        /// 每欠 1 点就从**原版**成瘾池随机送 1 个成瘾特质（同一档开局定死，读档不重摇）。
        /// </summary>
        public const string PerkAddict = "dsp_addict";
        // ---- 纪念特质（owner 2026-11-12）----
        public const string PerkThousandMiles = "dsp_thousand_miles";            // 千千静听 -2（绿，放音乐时 +5% 交易奖励）
        public const string PerkOneForTenThousand = "dsp_one_for_ten_thousand";  // 万众一心 0（黄，所有派系声望同步变化）
        public const string PerkStartrak = "dsp_startrak";                       // 「星」际迷航 3（绿，-3 槽位，开局随机一套强力特质，与所有特质互斥）
        public const string PerkStarCrossed = "dsp_star_crossed";
        public const string PerkTheyreMillions = "dsp_theyre_millions";        // 百万大军 -3（黄，改造体数量翻倍、击杀奖励减半、次日起一周狂潮；owner 2026-11-27 由 -2 削弱到 -3）
        // ---- 设计稿 v7（owner 2026-11-11）----
        public const string PerkHawaiiTraining = "dsp_hawaii_training";   // 夏威夷之旅 -1（绿，开局随机 3 个特质，显示点数之和 -2）
        public const string PerkPaidTraining = "dsp_paid_training";       // 付费深造 2（绿：槽位 +3、648 债务按周还）            // 幸运补给 0（绿，乔治奥每周带幸运药水上门）
        public const string PerkParishPriest = "dsp_parish_priest";         // 街区神父 -2（绿：开局 +15 下层区声望；礼拜日额外 13 位客人，其中 1 名改造体）
        public const string PerkCareerAdvice = "dsp_career_advice";        // 生涯咨询服务 +1（绿：初始特性槽位 -1，因赞助商广告显示为正面）
        public const string PerkNoManSky = "dsp_no_man_sky";               // 无人深空 3（红：每天 -2 普通顾客）
        public const string PerkPorcelainDoll = "dsp_porcelain_doll";      // 瓷娃娃 3（红：出门重伤、受伤时交易 -5%）
        public const string PerkMissionCovers = "dsp_mission_covers";      // 碟中谍 2（黄：收尾人/销毁罪证减价减效、调查进度保留）
        public const string PerkCivicDuty = "dsp_civic_duty";              // 公民义务 2（红：杀改造体无奖励、放走罚 100）
        public const string PerkBulkRecharge = "dsp_bulk_recharge";        // 多充多送 -2（绿：王尔德网络消费返一半恩惠）
        public const string PerkJacksonCollege = "dsp_jackson_college";
        public const string PerkRationBranch = "dsp_ration_branch";       // 配给站分站 -1（绿：送货员八折卖补给 / 回收员七折收食物）    // 杰克逊大专 -1（绿：杰克逊加价减半、电池/转换器免加价、劣质模组更多更便宜）

        // ---- owner 2026-12-17 两条新特质 ----
        /// <summary>洁癖：界面显示 +1（送 1 点）⇒ cost = -1，POSITIVE 绿框。与**所有** NEGATIVE 起始特质互斥（动态同步，见 Mysophobia.cs）。</summary>
        public const string PerkMysophobia = "dsp_mysophobia";
        /// <summary>低息贷款：界面显示 -1（花 1 点）⇒ cost = 1，POSITIVE 绿框。现金下限 -500 + 负余额 10% 日利息（见 LowInterestLoan.cs）。</summary>
        public const string PerkLowInterestLoan = "dsp_low_interest_loan";

        // ---- owner 2026-12-20 三条新特质 ----
        /// <summary>戒赌：0 点（NEUTRAL 黄框）。移除彩票内容，幸运 +5，初始特性槽位上限 +1（见 QuitGambling.cs）。</summary>
        public const string PerkQuitGambling = "dsp_quit_gambling";
        /// <summary>策展人：-1（花 1 点，POSITIVE 绿框）。展示柜 +1 行 1 列；灯牌/展示柜顾客预算与货物 +25%（见 Curator.cs）。</summary>
        public const string PerkCurator = "dsp_curator";
        /// <summary>康复 Kick the Monkey：-1（花 1 点，POSITIVE 绿框）。每移除一个负面特质 +100 王尔德恩惠 +1% 交易奖励，最多 5%（见 RehabKickMonkey.cs）。</summary>
        public const string PerkKickTheMonkey = "dsp_kick_the_monkey";

        // ---- owner 2026-12-21 中午定稿：新特质「特权」 ----
        /// <summary>特权：-3（花 3 点，POSITIVE 绿框）。开局 +15 上层区/治安部声望；每点上层区声望房租/购房费用 -0.33%（1/300），每点治安部声望证据/调查进度获得 -0.33%（见 Privilege.cs；2026-12-21 晚削弱）。</summary>
        public const string PerkPrivilege = "dsp_privilege";

        // ---- owner 2026-12-24 两条新特质 ----
        /// <summary>骨折：+1（送 1 点，NEGATIVE 红框）→ cost = -1。无法进行夜间活动，14 天后移除（见 Fracture.cs）。</summary>
        public const string PerkFracture = "dsp_fracture";
        /// <summary>保护性失忆：-1（花 1 点，POSITIVE 绿框）→ cost = 1。每天 5% 起、逐日 +1%，命中移除自己与列表中下一个（见 ProtectiveAmnesia.cs）。</summary>
        public const string PerkProtectiveAmnesia = "dsp_protective_amnesia";

        // ---- owner 2026-12-25 两条新特质 ----
        /// <summary>流水线：-2（花 2 点，POSITIVE 绿框）→ cost = 2。开局 1 个破旧的储物协调器 + 3 对破旧的进料斗 / 出料斗（见 Pipeline.cs）。</summary>
        public const string PerkPipeline = "dsp_pipeline";
        /// <summary>故障机器（The Defect）：-1（花 1 点，POSITIVE 绿框）→ cost = 1。开局破旧的自学习质量 / 效率 / 性能模组各一件（见 DefectMachine.cs）。</summary>
        public const string PerkDefectMachine = "dsp_the_defect";

        public static readonly string[] PerkIds =
        {
            PerkHawaiiTraining, PerkPaidTraining,
            PerkWanderlust, PerkSmelting, PerkEcommerce, PerkOnDump,
            PerkTacit, PerkNoTrash, PerkFormerAssistant, PerkPhoneFrugal, PerkPresbyopia,
            PerkZeroCost, PerkWallExpansion, PerkShawshank, PerkNewspaperRecipe,
            PerkShareCigarette, PerkNoQuestions, PerkMortgage, PerkWildFavor, PerkSelfBuilt, PerkCellar,
            PerkStablePartnership, PerkBetterBroker, PerkNotoriousVillain, PerkCyberpsychosis, PerkSnackAddiction,
            PerkOpeningBonus, PerkByproduct, PerkWildLover,
            PerkForeKnowledge, PerkSpeculator, PerkPickyCustomers, PerkHarshBargain,
            PerkSilvertongue, PerkMeetingRoom, PerkHugeStorage, PerkRatInfestation, PerkColdShop, PerkFreshProduce, PerkGodzilla,
            PerkStrictCrackdown, PerkNeverEmptyHanded, PerkPatienceLimit,
            PerkHeroHistory, PerkGatheringStorm, PerkFormerGeologist, PerkFruitBattery,
            PerkProhibition, PerkTobaccoTax, PerkBloodDonor, PerkForceOpen, PerkVendetta,
            PerkGuerrillaOutpost,
            PerkScavDrone, PerkCrazyThursday, PerkNewspaperStand, PerkWatermelonMerge, PerkHydroQuestion, PerkPoetAdmirer, PerkMagicianPiper, PerkCarelessTutor, PerkSnakeOil, PerkCharmMushroom, PerkJaneSmith,
            PerkAlcoholSmooth,
            PerkAroundWorld80,
            PerkUniversalLiquid,
            PerkBeerHallOrator,
            PerkManifestDestiny,
            PerkTokyo3,
            PerkDoubleMinded,
            PerkBerserker,
            PerkVampire,
            PerkFifthRepublic,
            PerkNineEleven,
            PerkNewWorld,
            PerkJackieChan,
            PerkMutualChoice, PerkUnlicensed, PerkWaterVending, PerkLuckySupply, PerkWildRation,
            PerkTaintedWitness,
            PerkSummonAnytime,
            PerkCornerMarket, PerkLaborCost, PerkRenovation,
            PerkAddict,
            PerkKeenNose,
            PerkLaggingMarket,
            PerkMoneyLaundering,
            PerkNoManSky, PerkPorcelainDoll, PerkMissionCovers, PerkCivicDuty, PerkBulkRecharge, PerkJacksonCollege, PerkRationBranch,
            // owner 2026-12-17：洁癖（+1 送点，绿）/ 低息贷款（-1 花点，绿）
            PerkMysophobia, PerkLowInterestLoan,
            // owner 2026-12-20：戒赌（0）/ 策展人（-1）/ 康复 Kick the Monkey（-1）
            PerkQuitGambling, PerkCurator, PerkKickTheMonkey,
            // owner 2026-12-21：特权（-3，绿）
            PerkPrivilege,
            // owner 2026-12-24：骨折（+1，红）/ 保护性失忆（-1，绿）
            PerkFracture, PerkProtectiveAmnesia,
            // owner 2026-12-25：流水线（-2，绿）/ 故障机器（-1，绿）
            PerkPipeline, PerkDefectMachine,
            // owner 2026-11-12：两个纪念特质解封（千千静听 2 绿 / 万众一心 0 黄）
            PerkThousandMiles, PerkOneForTenThousand,
            // 3 星纪念：「星」际迷航（与所有特质互斥，开局随机一套强力特质）
            PerkStartrak,
            // 4 星纪念：雄星壮志（仅一贫如洗可选，每周 +100 与一个随机特质，共 5 周）
            PerkStarCrossed,
            // 5 星纪念：百万大军（改造体出现后一周的改造体狂潮）
            PerkTheyreMillions,
            // 街区神父（owner 2026-12-26，替换掉礼拜日）/ 生涯咨询服务（owner 设计稿 2026-11-19）
            PerkParishPriest, PerkCareerAdvice,
            // owner 2026-12-22：卷烟（0，绿）
            PerkRollCigarette,
            // owner 2026-12-27：造赝师（-2，绿）/ 翻新（-1，绿）
            PerkForger,
            PerkRenovate
        };

        /// <summary>
        /// ⚠ 这里有两个坑，都必须堵住（2026-11-10 / 2026-11-23 两次「整个模组不加载」的事故）：
        ///
        /// ① **不许让 `PlayerStore.Instance` 发生在初始化早期**：它是个 getter，`instance == null` 时会直接
        ///    `new PlayerStore()`。而 `PlayerStore` 的构造会牵到 `WaterFeatureHelper` 等静态构造 → 若我们是在
        ///    那些 cctor / 物品目录（`*ItemDirectory`）初始化过程里被调到的，就会重入 → TypeInitializationException
        ///    → Harmony `PatchAll` 抛异常 → **模组不加载**，还会连带物品目录初始化失败（玩家报「存档里机器和武器没了」）。
        ///    所以先用 `AccessTools.StaticFieldRefAccess` 读 `PlayerStore.instance` 这个**私有静态字段**，为 null
        ///    就说明还没建好 → 直接当「没选这个特质」，**绝不触发构造**。
        ///    （读的是游戏自己的已知类型 + 已知字段名，不是运行时未知类型，扫描器不会判 reflection-external。）
        /// ② 万一还是抛了（存档半残等），兜住并只警告一次，绝不把异常放出去。
        /// </summary>
        public static bool Has(string perkId)
        {
            if (!PlayerStoreReady()) return false;
            try
            {
                return ModHelper.IsStartingPerkActive(perkId);
            }
            catch (Exception e)
            {
                if (!_hasWarned)
                {
                    _hasWarned = true;
                    // 存档未就绪期的一次性提示：预期内，走诊断门控（默认静默）
                    DiagSwitch.Warn(" 特质开关读取失败（多半是存档还没就绪），"
                                                + "按『未选』处理：" + e.GetType().Name + " " + e.Message);
                }
                return false;
            }
        }

        private static bool _hasWarned;
        private static bool _storeFieldTried;
        private static System.Reflection.FieldInfo _storeField;

        /// <summary>`PlayerStore.instance != null`（只读私有静态字段，不触发构造）。</summary>
        private static bool PlayerStoreReady()
        {
            try
            {
                if (!_storeFieldTried)
                {
                    _storeFieldTried = true;
                    _storeField = HarmonyLib.AccessTools.Field(typeof(PlayerStore), "instance");
                }
                if (_storeField == null) return true;   // 反射失败就当就绪，退回老行为
                return _storeField.GetValue(null) != null;
            }
            catch { return true; }
        }

        /// <summary>本存档里实际生效的 dsp 特质个数（诊断用：排查"点了却没生效"类反馈）。</summary>
        public static int ActivePerkCount()
        {
            int n = 0;
            try
            {
                foreach (var id in PerkIds) if (Has(id)) n++;
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 本存档里实际生效的 dsp 特质 id 列表（逗号分隔，诊断用）。
        /// 2026-12-21：Superbigyam「没选散光却放大镜只见背景」——以后一行日志就能看出
        /// startingPerks 里到底有没有 dsp_presbyopia（以及是哪个随机特质送进来的）。
        /// </summary>
        public static string ActivePerkIds()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var id in PerkIds)
                {
                    if (!Has(id)) continue;
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(id);
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>当前这一局是不是「经销商」开局（额外四位供货商 / 职业电话 / 储藏区都用它判活）。</summary>
        public static bool IsDistributorScenario()
        {
            try
            {
                // 运行时优先读 PlayerStore.startScenarioId（存档里就有，和专精选择一致）；
                // ModHelper.IsStartingScenario 读的是 NewGameData，开局界面之后可能为空，
                // 那样"第一次打电话送免费样品"就拦不住了。
                var store = PlayerStore.Instance;
                if (store != null && !string.IsNullOrEmpty(store.startScenarioId))
                {
                    return store.startScenarioId == ScenarioId;
                }
                return ModHelper.IsStartingScenario(ScenarioId) || ScenarioActive;
            }
            catch { return false; }
        }

        // ---------------- 注册 ----------------

        public static void Register()
        {
            var modId = Plugin.ModId;

            ModHelper.AddStartingScenario(
                modId,
                ScenarioId,
                title: () => Txt.Get("dsp_distributor_name"),
                description: () => Txt.Get("dsp_distributor_description"),
                // 「初始拥有」列四行（清单 L330-336）：额外四位供货商电话 / 职业电话 / 储藏区 / 400 恩惠
                startWith: new Func<string>[]
                {
                    () => Txt.Get("dsp_distributor_supplies_1"),
                    () => Txt.Get("dsp_distributor_supplies_2"),
                    () => Txt.Get("dsp_distributor_supplies_4"),
                    () => Txt.Get("dsp_distributor_supplies_5"),
                },
                onStart: OnScenarioStart,
                iconKey: IconKey("dsp_distributor_icon"),
                tag: () => Txt.Get("dsp_distributor_tag"),
                tagTone: StartingScenario.TagTone.Positive,
                skipIntro: false,
                comingSoon: false);

            // ---------------- 第二条专精：开箱者（设计稿）
            // 注意：不要复用 ScenarioActive（那个 bool 的语义是「这局是经销商」，
            // EnsureUnlocks() 里两处 if (ScenarioActive) 会顺带解锁经销商的东西）。
            // 开箱者只认 PlayerStore.startScenarioId，见 CrackerScenario.IsCurrent()。
            ModHelper.AddStartingScenario(
                modId,
                CrackerScenario.ScenarioId,
                title: () => Txt.Get("dsp_cracker_name"),
                description: () => Txt.Get("dsp_cracker_description"),
                startWith: new Func<string>[]
                {
                    () => Txt.Get("dsp_cracker_supplies_1"),
                    () => Txt.Get("dsp_cracker_supplies_2"),
                    () => Txt.Get("dsp_cracker_supplies_3"),
                    () => Txt.Get("dsp_cracker_supplies_4"),
                    () => Txt.Get("dsp_cracker_supplies_5"),
                    () => Txt.Get("dsp_cracker_supplies_6"),
                },
                onStart: CrackerScenario.OnStart,
                iconKey: IconKey("dsp_cracker_icon"),
                tag: () => Txt.Get("dsp_cracker_tag"),
                tagTone: StartingScenario.TagTone.Positive,
                // owner 2026-11-11：此专精无法游玩开场部分（和原版「销赃人」一样）
                skipIntro: true,
                comingSoon: false);

            // 点数口径（实测校正过）：
            //   `cost` 是「消耗的点数」——正数 = 花点（好处，绿框 POSITIVE），负数 = 送点（坏处，红框 NEGATIVE）。
            //   界面显示的是 `-cost`（老花眼 cost=+1 → 显示「-1 特性点数」，冶炼 cost=-1 → 显示「+1」）。
            //   所以本模组的取值 = 设计稿里写的数字取反：
            //     冶炼 -1 / 没有垃圾 -1 / 前助理 -1  → cost = +1（花 1 点，绿）
            //     老花眼 +1                          → cost = -1（送 1 点，红）
            AddPerk(PerkWanderlust, 0, StartingPerk.StartingPerkType.POSITIVE);   // 设计稿 0，绿框
            AddPerk(PerkSmelting, 2, StartingPerk.StartingPerkType.POSITIVE);      // 设计稿 -2（2026-11-18 以稿为准，原 -1）
            AddPerk(PerkEcommerce, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 2026-12-11 owner：两条「垃圾」类特质之间仍然互斥（都改垃圾桶用途，同时选会让同一个桶承载两套语义）。
            // 「垃圾管道」**不再**排原版「索耶的伙计」（sawyer_crew）：当初排它是因为我们无条件拦截清桶、
            // 与索耶那套清洁/垃圾桶逻辑抢；现在「走私垃圾桶」的清桶拦截改成**可选**，
            // 冲突前提消失，索耶照常上门、清洁服务照常可用。
            // owner 2026-12-11 定稿 D：**全部解除**——「垃圾管道」不与任何特质互斥。
            AddPerk(PerkOnDump, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 心照不宣（盘查更频繁）与「莫问来路」（永不盘查）、「严厉追查」（永不腐败）语义相反，互斥
            AddPerk(PerkTacit, 0, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { PerkNoQuestions, PerkStrictCrackdown });
            // owner 2026-12-11 定稿 D：**全部解除**——「走私垃圾桶 -2」不与任何特质互斥。
            AddPerk(PerkNoTrash, 2, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-11-11：改为 -2（界面显示 -2），绿框
            AddPerk(PerkFormerAssistant, 1, StartingPerk.StartingPerkType.POSITIVE);   // 设计稿 -1
            // 心疼话费靠电话服务加成，稳定合作屏蔽了经销商电话下单 → 二者互斥
            AddPerk(PerkPhoneFrugal, 1, StartingPerk.StartingPerkType.NEUTRAL,   // 设计稿 -1（2026-11-18 以稿为准，原 0）
                new[] { PerkStablePartnership });
            // 散光：owner 清单写「散光 1」= 界面显示 +1（红框、送 1 点）→ cost = -1
            AddPerk(PerkPresbyopia, -1, StartingPerk.StartingPerkType.NEGATIVE);
            AddPerk(PerkZeroCost, 1, StartingPerk.StartingPerkType.NEUTRAL);    // 设计稿 -1，中性框
            // 墙洞扩建与肖申克的救赎效果重叠（后者包含前者）→ 互斥，两边都写
            AddPerk(PerkWallExpansion, 1, StartingPerk.StartingPerkType.POSITIVE,
                new[] { PerkShawshank });   // 墙洞扩建 -1
            AddPerk(PerkShawshank, 1, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { PerkWallExpansion });   // 设计稿 -1
            AddPerk(PerkShareCigarette, 0, StartingPerk.StartingPerkType.POSITIVE);   // 设计稿 0，绿框
            // 卷烟：owner 2026-12-22 逐字需求（cost 0 / 绿）。与「有烟同享」不互斥：一个产烟、一个散烟。
            AddPerk(PerkRollCigarette, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 造赝师：-2，绿（owner 2026-12-27）
            AddPerk(PerkForger, 2, StartingPerk.StartingPerkType.POSITIVE);
            AddPerk(PerkRenovate, 1, StartingPerk.StartingPerkType.POSITIVE);
            AddPerk(PerkNoQuestions, 0, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { PerkTacit });
            // 房贷（背着贷款）与「自建房」（没房租）互斥
            // 设计稿改为 -1（花 1 点、绿框）——原来写的是 0
            // owner 2026-11-16：「改为 +3 点数」——界面显示 +3，即 cost = -3（本模组 cost 取反）；
            // 框色仍为中性（橙/黄），互斥关系不变（房贷 ↔ 自建房）。
            AddPerk(PerkMortgage, -3, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { PerkSelfBuilt, "prime_real_estate", "bad_lease" });   // owner 2026-11-26：房贷 ↔ 自建房 / 高昂房租(bad_lease) / 黄金地段(prime_real_estate)
            AddPerk(PerkWildFavor, 1, StartingPerk.StartingPerkType.POSITIVE);   // 显示 -1（花 1 点，绿框）
            // 自建房：清单 L8「自建房 -3（黄）」→ 中性框（橙/黄）、花 3 点（cost = 3）。
            // owner 2026-12-05：自建房 ↔ 房贷 / 第三新东京市 互斥
            //   —— 自建房本来就不交房租，第三新东京市的效果是「按难度缩放租金」，
            //   两者同时选等于让租金缩放落空。
            AddPerk(PerkSelfBuilt, 3, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { PerkMortgage, PerkTokyo3 });
            AddPerk(PerkCellar, 1, StartingPerk.StartingPerkType.POSITIVE);   // 显示 -1（花 1 点，绿框）
            // 报纸指南：报纸当助熔剂/酵母/食物。无订阅会让报纸根本不上门、报亭会把报纸卖掉 → 三者互斥
            AddPerk(PerkNewspaperRecipe, 0, StartingPerk.StartingPerkType.POSITIVE,   // owner 2026-11-14：降为 0 费、绿框
                // owner 2026-11-16：报纸指南 与 报亭 不再互斥（一个把报纸当材料，一个靠卖报纸，互不冲突）
            new[] { VanillaUnsubscribedId, PerkCarelessTutor },
                description: () => Txt.Get(PerkNewspaperRecipe + "_description")
                    .Replace("X", PlantGeneticsHelper.RankLabel(NewspaperRecipe.TasteRank)));
            // 稳定合作：0 点、中性（设计稿改过，见 verify-all 表；与高昂话费互斥）
            AddPerk(PerkStablePartnership, 1, StartingPerk.StartingPerkType.NEUTRAL,   // 设计稿 -1（2026-11-18 以稿为准，原 0）
                new[] { PerkPhoneFrugal });
            // 更好的掮客：设计稿 1 → 按 -1 口径，cost = 1（花 1 点，绿框 POSITIVE）
            AddPerk(PerkBetterBroker, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 知名恶棍：owner 定稿 = 界面显示 -1（花 1 点），但**必须是红特质**。
            //   cost = 1 → 显示 -1；type = NEGATIVE → 红框、且自己也算进「中性/负面」里。
            AddPerk(PerkNotoriousVillain, 1, StartingPerk.StartingPerkType.NEGATIVE);    // 设计稿「-1（红）」= 花 1 点 + 红框（显示 -1），效果仍按负面特质计
            // 赛博精神病：0 点中性，加 3 个槽位（照原版「奇人异士」colorful_character 的 maxSlot = 3）
            AddPerk(PerkCyberpsychosis, 0, StartingPerk.StartingPerkType.NEUTRAL, extraPerkSlots: 3);
            // 零食成瘾：设计稿 1 → cost = 1、红框（和散光同一档）
            // 零食成瘾：owner 清单写「零食成瘾 1」= 界面显示 +1（红框、送 1 点）→ cost = -1
            AddPerk(PerkSnackAddiction, -1, StartingPerk.StartingPerkType.NEGATIVE,
                new[] { PerkAddict });   // 与瘾君子互斥（owner 2026-11-28 双向写）
            // 开门红：0 点但 owner 指定绿特质 → cost 0 + POSITIVE（绿框、显示 0）
            AddPerk(PerkOpeningBonus, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 副产品：owner 清单写「-1」= 界面显示 -1、绿框（花 1 点）
            AddPerk(PerkByproduct, 0, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-11-12：-1 → 0（绿）
            // 王尔德的线人：0 点、绿特质
            AddPerk(PerkWildLover, 0, StartingPerk.StartingPerkType.POSITIVE);

            AddPerk(PerkForeKnowledge, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 羊群效应（原「投机者」）：0 点，中性黄；owner 2026-12-21 中午定稿由 -1 降为 0。
            AddPerk(PerkSpeculator, 0, StartingPerk.StartingPerkType.NEUTRAL);
        // 报亭：卖报纸。无订阅 → 没有报纸可卖；报纸指南 → 报纸另有用途（互斥，两边都写）
        AddPerk(PerkNewspaperStand, 1, StartingPerk.StartingPerkType.POSITIVE,
            new[] { VanillaUnsubscribedId, PerkCarelessTutor });   // 设计稿 v5：-1（黄）；2026-11-16 起不再与「报纸指南」互斥
        // owner 2026-11-16：合成大西瓜 与 水果电池 不再互斥（两个一起用没有矛盾）
        AddPerk(PerkWatermelonMerge, 0, StartingPerk.StartingPerkType.POSITIVE);  // 设计稿 v5：0（绿）
        // 水管水培：-1（绿，花 1 点）—— 水管上种植物 + 开局每种种子各 2 个
        // 水管水培：-2（绿，花 2 点）—— 水管（faucet）解锁后在纸条上种 2 株（改造后最多 6 株）、忽略矿物质浓度、不用电
        AddPerk(PerkHydroQuestion, 2, StartingPerk.StartingPerkType.POSITIVE);   // 设计稿 -2（owner 2026-11-27；种植数 2→6、忽略矿物质、开局 2 颗填料草种子）
        // 酒精畅通 0（中性）：管道水杂质被淀粉/酒精取代（2026-11-21 设计稿新增）
        AddPerk(PerkAlcoholSmooth, 0, StartingPerk.StartingPerkType.NEUTRAL);
        // 80天环游地球 0（中性）：第 80 天开局、1000 信用点、全派系 +15、一周重放事件
        // 80天环游地球 0（中性）：从第 80 天开局、补发前 80 天事件
        // owner 2026-12-05：与「装修」互斥 —— 80 天局直接从第 80 天开局，装修的「第一周」
        //   （第 1..7 天）在这一局里永远走不到（2026-12-09 装修已改成不改天数，
        //   但两者语义仍互斥：一个跳过前 80 天，一个只在开局 7 天内有意义）。
        AddPerk(PerkAroundWorld80, 0, StartingPerk.StartingPerkType.NEUTRAL,
            new[] { PerkRenovation });
        // 万能液体 -1（绿，花 1 点）：努特加可以当螺丝刀/等离子切割机/剪线钳/模组提取器用，开局送一瓶
        AddPerk(PerkUniversalLiquid, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 啤酒馆演说家 -1（绿，花 1 点）：初始一箱红魔鬼啤酒；每卖出一件带 ALCOHOL 标签的酒，给买家派系 +0.2 声望
        AddPerk(PerkBeerHallOrator, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 昭昭天命 -2（绿，花 2 点）：幸运=天数（封顶50），初始所有甜食各一份
        AddPerk(PerkManifestDestiny, 2, StartingPerk.StartingPerkType.POSITIVE);
        // 第三新东京市 3（红，送 3 点）：房租 +50%、房价翻倍、初始奢侈品灯牌
        // 第三新东京市 3（红，送 3 点）：房租 +50%、房价翻倍、初始奢侈品灯牌
        // owner 2026-12-05：与「装修」互斥 —— 装修是「第一周房东不收租」，Tokyo3 是「房租 +50%」，
        //   不收租的周里这半倍加价完全落空，两者都在租金轴上且互相抵消。
        AddPerk(PerkTokyo3, -2, StartingPerk.StartingPerkType.NEGATIVE,
            new[] { PerkRenovation });   // owner 2026-11-27：送点 +3 → +2（削弱）
        // 摇摆 -1（绿，花 1 点）：奇数日和女性交易 +5% 交易奖励，偶数日改为和男性
        AddPerk(PerkDoubleMinded, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 狂战士 0（中性）：服用麻醉品/酒精 → 次日随机夜间地点醒来，轻伤不阻碍行动
        AddPerk(PerkBerserker, 0, StartingPerk.StartingPerkType.NEUTRAL);
        // 吸血鬼 1（红，送 1 点）：定期吸血袋否则 -8% 交易惩罚；吸蓝血得**开门红**（owner 2026-11-30 新稿，
        // 旧版是原版舌灿莲花 diplomatic 且与吸血鬼互斥——新稿换掉奖励后互斥前提消失，故不再列 diplomatic）
        AddPerk(PerkVampire, -1, StartingPerk.StartingPerkType.NEGATIVE,
            new[] { PerkAddict });   // 与瘾君子互斥（owner 2026-11-28 双向写）
        // 第五共和国 1（红，送 1 点）：每周「治安部预算增加」事件 + 当天突击检查
        AddPerk(PerkFifthRepublic, -1, StartingPerk.StartingPerkType.NEGATIVE);
        // 9-ELEVEn -2（绿，花 2 点）：用举报卢的资金买自动售货机+售水机；她不久后回来算账
        AddPerk(PerkNineEleven, 2, StartingPerk.StartingPerkType.POSITIVE);
        // 成龙 0（中性）：垃圾拼合成近战武器
        AddPerk(PerkJackieChan, 0, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-11-26：应为**正面（绿）**，不是负面红
        // 美丽新世界 2（设计稿写 2 = 送 2 点，红框、界面显示 +2）：
        // 治安部改名仁爱部 + 全新 10 档声望奖惩 + 不再检查
        AddPerk(PerkNewWorld, -2, StartingPerk.StartingPerkType.NEGATIVE);
        // 诗人仰慕者：0（绿）—— 秘密仰慕者的纸条变成 50 信用点奢侈品，正文换成知名爱情诗选句
        AddPerk(PerkPoetAdmirer, 0, StartingPerk.StartingPerkType.POSITIVE);
        // 魔笛手：-2（绿，POSITIVE，owner 2026-12-22 定稿）—— 每携带一只老鼠进垃圾场，多一次拾荒（最多 5 次）；
        // 垃圾场暗格可加装喂食器，解锁时带一对亚成年老鼠（一公一母）。
        AddPerk(PerkMagicianPiper, 2, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-12-22：-2 定稿（绿）
        // 粗心的导师：1 点（负面，收 1 点）—— 收不到报纸、事件不上日历，夜间服务订购报纸可移除
        AddPerk(PerkCarelessTutor, -1, StartingPerk.StartingPerkType.NEGATIVE,
            new[] { PerkNewspaperStand, PerkNewspaperRecipe });   // 没有报纸 → 报亭没得卖、报纸指南没得烧（owner 2026-11-15）
            AddPerk(PerkPickyCustomers, -1, StartingPerk.StartingPerkType.NEGATIVE);
            AddPerk(PerkUnlicensed, -1, StartingPerk.StartingPerkType.NEGATIVE);   // 无证经营 +1
            AddPerk(PerkWaterVending, 2, StartingPerk.StartingPerkType.POSITIVE);    // 自动售水机（界面显示 -2，绿框＝收益）
            AddPerk(PerkLuckySupply, 1, StartingPerk.StartingPerkType.POSITIVE);     // 设计稿 -1（2026-11-18 以稿为准，原 0），绿框
            AddPerk(PerkHarshBargain, -2, StartingPerk.StartingPerkType.NEGATIVE);
            // 油嘴滑舌：-1 绿（讲价成功率 +，讲价声望损失减半）
            // 不再与吸血鬼互斥（owner 2026-11-27）：吸血鬼吸蓝血给的是**原版**舌灿莲花 `diplomatic`，
            // 油嘴滑舌是另一张牌，两者没有互斥理由；原 `new[] { PerkVampire }` 是「舌灿莲花误映射」的连带错误。
            AddPerk(PerkSilvertongue, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 碰头房（低檐矮筑）：+2 红（主物品栏减少两行）
            // ⚠ owner 2026-12-16：再与原版两个「减格子」特质互斥（极简主义者 minimalist → 20×10、
            //   苦修 ascetic → 16×10，EmporiumEntry.SetSmallInv 里写死）——都改主物品栏尺寸，不能同拿。
            AddPerk(PerkMeetingRoom, -2, StartingPerk.StartingPerkType.NEGATIVE,
                new[] { PerkHugeStorage, "minimalist", "ascetic" });
            // 细致收纳：-1（界面显示 -1 = 玩家付 1 点，绿框）。owner 设计稿原文（2026-12-14 调整）：
            //   「细致收纳 -1 / 主物品栏的尺寸从24×10增大为25×11。」
            // 与「碰头房」及原版减格子特质双向互斥：都改主物品栏尺寸，同时拿着就会互相覆盖。
            AddPerk(PerkHugeStorage, 1, StartingPerk.StartingPerkType.POSITIVE,
                new[] { PerkMeetingRoom, "minimalist", "ascetic" });
            // 鼠患：+1 红（每天垃圾桶里堆老鼠屎）
            AddPerk(PerkRatInfestation, -1, StartingPerk.StartingPerkType.NEGATIVE);
            // 冷品店：-1 绿（破旧冰箱 + 5 瓶冰镇红魔鬼啤酒 + 1 盒冷冻贝氏香草冰淇淋）
            AddPerk(PerkColdShop, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 生鲜：-1 绿（清单 L42-43）：所有食物可入冰箱；非加工鱼/肉/蔬果冷藏 +15%（见 FreshProduce.cs）
            AddPerk(PerkFreshProduce, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 哥斯拉：-3 绿（吃核废料 → 额外 3 次夜间行动，等同短眠者不流失顾客）
            AddPerk(PerkGodzilla, 3, StartingPerk.StartingPerkType.POSITIVE);
            // 严厉追查：+2 红（不再出现腐败警察 + 赃物热度消退减半；与心照不宣互斥）
            // ⚠ owner 2026-11-26：由 +1 调为 +2 —— cost 从 -1 改成 -2（界面显示 = -cost = +2，框色仍 NEGATIVE 红）
            AddPerk(PerkStrictCrackdown, -2, StartingPerk.StartingPerkType.NEGATIVE,
                new[] { PerkTacit });

            // 贼不走空：-1 绿（空手离开地点得 15 信用点）
            AddPerk(PerkNeverEmptyHanded, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 耐心有限：+1 红（顾客只停留一分钟）
            AddPerk(PerkPatienceLimit, -1, StartingPerk.StartingPerkType.NEGATIVE);
            // 英雄史观：-1 绿（和剧情人物交易双倍声望）
            AddPerk(PerkHeroHistory, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 风云际会：0 中性（通缉犯概率翻倍）
            AddPerk(PerkGatheringStorm, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 前地质学家：0 点、绿特质（owner 指定（绿））
            AddPerk(PerkFormerGeologist, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 水果电池：-1 绿（营养果当电池）
            // owner 2026-11-16：不再和「合成大西瓜」互斥
            AddPerk(PerkFruitBattery, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 禁酒令：0 中性（所有酒水被视为中级违禁品）
            AddPerk(PerkProhibition, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 烟草税：0 中性（香烟 +50% 零售，加价部分抽 90% 税）
            AddPerk(PerkTobaccoTax, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 献血站：0 点、绿特质（配给站里献血/血袋换 40 食品券额度，第二天少一个顾客）
            // 与「被配给站拒之门外」（原版 banned_commissary）互斥 —— 献血的入口全在配给站里，
            // 被禁入就完全用不了（owner 2026-11-23）。原版选特质界面双向查 incompatiblePerks
            // （NewGamePerksUI.cs:217-221 / SlotView.cs:217-221 / PerkHoverTooltip.cs:204-208），
            // 只在我们这边声明即可双向拦截；和「王尔德的配给站」同一条口径（见下面 PerkWildRation）。
            AddPerk(PerkBloodDonor, 0, StartingPerk.StartingPerkType.POSITIVE,
                new[] { VanillaBannedCommissaryId });
            // 暴力破拆：0 点、绿特质（切割工具/撬棍强行开物资箱）
            AddPerk(PerkForceOpen, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 仇家：+1 红（不带武器不能夜间行动，可雇"专业人士"移除）
            AddPerk(PerkVendetta, -1, StartingPerk.StartingPerkType.NEGATIVE);
            // 革命军的影响：0 点、绿特质（革命军声望 > 20 时，奥丁交易后透露三天内策划的事件）
            AddPerk(PerkGuerrillaOutpost, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 敏锐嗅觉 -1（绿，花 1 点）：每个生效事件 +2% 交易奖励；开局半瓶「同步」神经活性香水（剩 3 次）
        AddPerk(PerkKeenNose, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 迟滞市场 -1（绿，花 1 点）：事件多持续一天；事件首日只产生一半效果（次日恢复）
        AddPerk(PerkLaggingMarket, 1, StartingPerk.StartingPerkType.POSITIVE);
        // 洗钱 -2（花 2 点）：开局 +210 信用点 +2100 债务；每次还债消等额罪证 +300 王尔德恩惠
        AddPerk(PerkMoneyLaundering, 1, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-12-09: 洗钱改为 -1
            // owner 2026-11-12 解封：千千静听 2 绿（播放音乐时 +5% 交易奖励）；
            // 万众一心 0 黄（所有派系声望同幅变化，中性色）
            AddPerk(PerkThousandMiles, 2, StartingPerk.StartingPerkType.POSITIVE);
            AddPerk(PerkOneForTenThousand, 0, StartingPerk.StartingPerkType.NEUTRAL);
            // 「星」际迷航 3 绿：显示 -3，槽位 -3（extraPerkSlots: -3 → StartingPerk.maxSlot，
            // 选特质界面用 maxSlot 加总限制可选个数，见 NewGamePerksUI.cs:245 / PerkUIController.cs:156），
            // 和**其他所有特质**互斥（我们的 68 个 + 原版 48 个都塞进 incompatiblePerks）。
            AddPerk(PerkStartrak, 3, StartingPerk.StartingPerkType.POSITIVE,
                incompatible: StartrakIncompatibles(), extraPerkSlots: -3);
            // 雄星壮志 -4（显示 -4）：仅「一贫如洗」（StartType.ROCK_BOTTOM）开局时可选，
            // 门控在 StarCrossed.AvailabilityPatch（挂 StartingPerkList.InitStartingPerk）。
            AddPerk(PerkStarCrossed, 4, StartingPerk.StartingPerkType.POSITIVE);
            // 百万大军 -3（显示 -3，黄/中性）：改造体出现后一周的改造体狂潮（owner 2026-11-27 由 -2 削弱到 -3）
            AddPerk(PerkTheyreMillions, 3, StartingPerk.StartingPerkType.NEUTRAL);
            // 拾荒无人机：-1 绿（夜间行动多两只手，拾荒垃圾概率下降）
            AddPerk(PerkScavDrone, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 疯狂星期四：-1 绿（周三配给站必遭窃；周四食物窃贼/扒手/小偷来销赃）—— 替换掉旧的信托基金
            AddPerk(PerkCrazyThursday, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 蛇油：0 点、绿特质（开局 20 瓶淀粉级梦尘）
            AddPerk(PerkSnakeOil, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 魅惑菇：0 中性（蘑菇具有食物属性）
            AddPerk(PerkCharmMushroom, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 王尔德的配给站：0 点绿（配给券 1:1 换成王尔德恩惠，配给站改扣恩惠）
            AddPerk(PerkWildRation, 0, StartingPerk.StartingPerkType.POSITIVE,
            new[] { VanillaBannedCommissaryId });   // 配给站被禁 → 配给站用不了（owner 2026-11-15）
            // 污点证人：0 点、绿框（owner 2026-11-25 拍板）。效果由 TaintedWitness 懒挂的
            // 两个 Postfix 实现（击杀改造体 / 有效举报 → 调查进度 -10，一次性结算不叠加）
            AddPerk(PerkTaintedWitness, 0, StartingPerk.StartingPerkType.POSITIVE);
            // 随叫随到：-1 绿框（owner 2026-11-25；2026-11-26 owner 明确改为正面/绿）。效果由 SummonAnytime 懒挂的两个补丁实现
            // （联系人冷却 -1 天 / 叫了立刻上门，有顾客时先赶走并播「别挡道。」）
            // owner 2026-12-08：与原版新特质「供货商人脉」（supplier_connection）互斥
            //   （两者都在「供货商/联系人来访」这条线上，同时选等于双份）。原版那条定义里没有
            //   incompatiblePerks，反方向由 SpecPerkExclusion.EnsureSummonAnytimeExclusion 运行期补上。
            AddPerk(PerkSummonAnytime, 1, StartingPerk.StartingPerkType.POSITIVE,
                new[] { SpecPerkExclusion.SupplierConnectionId });   // owner 2026-11-26：应为**正面（绿）**，不是负面红

            // ---- #34（owner 2026-11-28）----
            // 囤货居奇：cost=3（花 3 点）→ 界面显示 -3，绿（owner 2026-12-20：削弱为 -4；2026-12-21 中午：再调为 -3）
            AddPerk(PerkCornerMarket, 3, StartingPerk.StartingPerkType.POSITIVE);
            // 人力成本：负面特质、给 3 点 ⇒ cost=-3 + NEGATIVE → 界面显示 +3，红（owner 2026-12-05：-2 → +3；2026-12-07 纠偏：是「送 3 点的负面特质」，不是「花 3 点的正面特质」，绝对值别反）
            AddPerk(PerkLaborCost, -3, StartingPerk.StartingPerkType.NEGATIVE);
            // 装修：cost=2（花 2 点）→ 界面显示 -2，绿
            AddPerk(PerkRenovation, 2, StartingPerk.StartingPerkType.POSITIVE);
            // 瘾君子：cost=0、owner 2026-11-27 定稿「黄色中性特质」→ NEUTRAL（0 点）
            // 瘾君子 0（中性）：与「所有成瘾特质」互斥（owner 2026-11-28 口径 a：只挡选特质界面，局内发放照旧）
            AddPerk(PerkAddict, 0, StartingPerk.StartingPerkType.NEUTRAL,
                new[] { "nicotine_addiction", "alcohol_addiction", "narcotic_addiction", "gambling_addiction",
                         PerkSnackAddiction, PerkVampire });
            // 张娟 / Jane Smith：+1 红（所有人名字都变成张伟/张娟）
            AddPerk(PerkJaneSmith, -1, StartingPerk.StartingPerkType.NEGATIVE);
            // 双向选择：-1 绿（未成交顾客离店 → 队列补一名顾客，每天一次）
            AddPerk(PerkMutualChoice, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 夏威夷之旅：-1 绿（开局随机 3 个特质，显示点数之和 -2；不额外给槽、不抽互斥）
            AddPerk(PerkHawaiiTraining, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 付费深造：**从玩家这里送 2 点**（界面显示「+2 特性点数」，绿框）
            // owner 2026-11-11：「付费深造 是+2」——设计稿数字 2 = 界面显示的数字，
            // 而界面显示的是 `-cost`，所以这里 cost 必须是 -2（type 仍为 POSITIVE = 绿框，
            // 对应文案里那句「由于赞助商的广告，本特质显示为正面特质」）。
            // 代价仍然在别处：槽位 +3、开局 648 信用点债务、每周还 100。
            AddPerk(PerkPaidTraining, -1, StartingPerk.StartingPerkType.POSITIVE,   // 设计稿 +1（2026-11-18 以稿为准，原 +2）
                incompatible: null, description: null, extraPerkSlots: 3);
            // 街区神父：-2（绿）—— 开局 +15 下层区声望；礼拜日额外 13 位客人（其中 1 名改造体）
            AddPerk(PerkParishPriest, 2, StartingPerk.StartingPerkType.POSITIVE);
            // 生涯咨询服务：+1（绿）—— 初始特性槽位上限 -1（「专业的咨询师替你排除了职业生涯的一切岔路」），
            // 因赞助商广告而显示为正面。效果由 extraPerkSlots: -1 实现（2026-11-20 定稿，原为无效果纯玩笑）。
            AddPerk(PerkCareerAdvice, -1, StartingPerk.StartingPerkType.POSITIVE, extraPerkSlots: -1);
            // ── 以下 5 条：owner 2026-12-05 设计稿（点数符号已翻转，正负面维持原判）──
            // 无人深空 -3（红）：每天减少 2 名普通顾客。
            // ⚠ owner 2026-12-14：点数由 +2 上调为 **+3**（cost 从 -2 改成 -3；界面显示 = -cost = +3，框色仍 NEGATIVE 红）。
            //   效果不变（仍是每天 -2 名普通顾客），CSV 文案不用改。
            AddPerk(PerkNoManSky, -3, StartingPerk.StartingPerkType.NEGATIVE);
            // 瓷娃娃 -3（红）：出门时会受到重伤；受伤时交易价格 5% 不利。
            // ⚠ owner 2026-12-05：与「残疾」（maimed）、「退行性骨关节炎」（degenerative_osteoarthritis）互斥
            //   —— 三者都动伤口/行动力（瓷娃娃每次出门 +5 伤，另两个一个禁止拾荒、一个逐周扣次数）。
            //   UI 的互斥判定双向（NewGamePerksUI.cs:217/:221），这里声明一次即可两边都挡。
            AddPerk(PerkPorcelainDoll, -3, StartingPerk.StartingPerkType.NEGATIVE,
                incompatible: new[] { "maimed", "degenerative_osteoarthritis" });
            // 碟中谍 +2（红，送 2 点）：收尾人/销毁罪证价格与效果减半；受调查时每天调查进度额外 +1。
            // ⚠ owner 2026-12-07 定稿：碟中谍就是**送 2 点的中性黄框**（cost=-2 + NEUTRAL，界面显示 +2、黄）。
            //   中途按「送点=代价」的通则改成 NEGATIVE（红框）是错的，owner 已明确纠正回 NEUTRAL。
            AddPerk(PerkMissionCovers, -2, StartingPerk.StartingPerkType.NEUTRAL);
            // 公民义务 -2（红）：杀改造体不给信用点/治安部声望；放走罚 100 信用点。
            AddPerk(PerkCivicDuty, -2, StartingPerk.StartingPerkType.NEGATIVE);
            // 多充多送 3（绿）：王尔德网络每花 1 信用点 +1 恩惠。
            AddPerk(PerkBulkRecharge, 2, StartingPerk.StartingPerkType.POSITIVE);   // owner 2026-12-08 削弱：-3 → -2（返还改一半）
            // 杰克逊大专 1（绿，花 1 点）：杰克逊供货商加价减半；电池/电流转换器免加价；
            // 劣质模组更多（多的量随杰克逊相关网络升级增长）且打折 20%。
            AddPerk(PerkJacksonCollege, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 配给站分站 -1（绿，花 1 点）：周一送货员以八折卖出大量食品饮料（优先扣配给券余额），
            // 周日回收员以七折回收食物。
            AddPerk(PerkRationBranch, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 洁癖：owner 设计稿「+1」= 界面显示 +1（送 1 点）→ cost = -1（本模组 cost 取反）；
            // type = POSITIVE 绿框。互斥不写死：负面特质是动态集合（含其它 mod 的），
            // 由 Mysophobia.SyncIncompatibles 在特质界面重建时整表同步（见 Mysophobia.cs 头注释）。
            AddPerk(PerkMysophobia, -1, StartingPerk.StartingPerkType.POSITIVE);
            // 低息贷款：-1（花 1 点、绿框）→ cost = 1。现金下限 -500 + 负余额 10% 日利息（见 LowInterestLoan.cs）。
            AddPerk(PerkLowInterestLoan, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 戒赌：0 点（中性黄框）；清单 L242 只写「移除彩票内容 / 幸运 +5」→ 不再加槽位。
            // 与「赌博成瘾」（原版 gambling_addiction）互斥（owner 2026-12-20）：本侧先声明，
            // 原版定义那侧在注册末尾由 QuitGambling.EnsureVanillaExclusion() 运行期补上（照 Addict 的写法）。
            AddPerk(PerkQuitGambling, 0, StartingPerk.StartingPerkType.NEUTRAL,
                incompatible: new[] { "gambling_addiction" });
            // 策展人：-1（花 1 点、绿框）→ cost = 1。展示柜 +1×1 格；灯牌/展示柜顾客预算与货物 +25%（见 Curator.cs）。
            AddPerk(PerkCurator, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 康复 Kick the Monkey：-1（花 1 点、绿框）→ cost = 1。每移除一个负面特质 +100 王尔德恩惠 +1% 交易奖励（最多 5%）。
            AddPerk(PerkKickTheMonkey, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 特权：-3（花 3 点、绿框）→ cost = 3。开局 +30 上层区 / +30 治安部声望；声望按每点 -0.33% 折房租/购房费
            // 与证据/调查进度获得（见 Privilege.cs；只用运行时读取口，没有持久改 rentValue）。
            AddPerk(PerkPrivilege, 3, StartingPerk.StartingPerkType.POSITIVE);
            // 骨折：+1（红，送 1 点）→ cost = -1；无法夜间活动，满 14 天后移除。
            // 描述 provider 现算：激活时走 dsp_fracture_days_description（{0}=剩余天数），否则静态文案。
            AddPerk(PerkFracture, -1, StartingPerk.StartingPerkType.NEGATIVE,
                description: () => Fracture.Describe());
            // 保护性失忆：-1（绿，花 1 点）→ cost = 1；每天 5% + 已过天数 × 1% 移除自己与列表中下一个。
            AddPerk(PerkProtectiveAmnesia, 1, StartingPerk.StartingPerkType.POSITIVE);
            // 流水线：-2（绿，花 2 点）→ cost = 2；开局 1 个破旧储物协调器 + 3 对破旧进料斗 / 出料斗。
            AddPerk(PerkPipeline, 2, StartingPerk.StartingPerkType.POSITIVE);
            // 故障机器：-1（绿，花 1 点）→ cost = 1；开局破旧的自学习质量 / 效率 / 性能模组各一件。
            AddPerk(PerkDefectMachine, 1, StartingPerk.StartingPerkType.POSITIVE);
            Speculator.ResetSession();
            HarshBargain.ResetSession();
            Silvertongue.ResetSession();
            Godzilla.ResetSession();
            PatienceLimit.ResetSession();
            HeroHistory.ResetSession();

            // 瘾君子 ↔ 原版四种成瘾的双向互斥（owner 2026-11-28 口径 a）：原版注册表运行期补 incompatiblePerks
            Addict.EnsureVanillaExclusion();
            // 戒赌 ↔ 原版「赌博成瘾(gambling_addiction)」双向互斥（owner 2026-12-20）：原版定义那侧运行期补 incompatiblePerks
            QuitGambling.EnsureVanillaExclusion();
            // 随叫随到 ↔ 原版「供货商人脉(supplier_connection)」双向互斥（owner 2026-12-08）
            SpecPerkExclusion.EnsureSummonAnytimeExclusion("注册时");
            // 洁癖 ↔ 所有 NEGATIVE 起始特质：注册时先同步一次（此时其它 mod 可能还没加载，
            // 负面集合可能不全；界面重建的 Prefix 会再补一次完整同步，见 Mysophobia.cs）
            Mysophobia.SyncIncompatibles("注册时");
            DiagSwitch.Log(Plugin.LogTag + " registered scenarios " + ScenarioId + " / " + CrackerScenario.ScenarioId + " + " + PerkIds.Length + " perks");
        }

        private static void AddPerk(string id, int cost, StartingPerk.StartingPerkType type, string[] incompatible = null,
            Func<string> description = null, int extraPerkSlots = 0)
        {
            ModHelper.AddStartingPerk(
                Plugin.ModId,
                id,
                cost,
                type,
                name: () => Txt.Get(id + "_name"),
                description: description ?? (() => Txt.Get(id + "_description")),
                iconKey: TraitIcons.UsesVanillaIcon(id) ? null : IconKey(id),
                incompatiblePerks: incompatible,
                extraPerkSlots: extraPerkSlots,
                // 心灵重编程器：本 mod 的特质也要能在局内增删。
                // MindReprogrammerCompat 负责把它们补进原版那份「只含原版」的可选列表，
                // 并在拿到时补跑一次性开局效果。
                mindEditable: true);
        }

        /// <summary>iconKey 格式 "modId:spriteKey"，spriteKey 对应 Textures/Items/&lt;key&gt;.png。</summary>
        public static string IconKey(string spriteKey) => Plugin.ModId + ":" + spriteKey;

        /// <summary>
        /// 「星」际迷航「和其他所有特质互斥」的清单：我们自己的 PerkIds（去掉它自己）+ 原版 0.46D 的 48 个。
        /// 原版 id 取自反编译 `StartingPerkList`（见 _notes\18-原版特质英文名.txt）；游戏以后加新特质的话
        /// 这里不会自动包含，但不影响「我们这边互斥」的核心语义。
        /// </summary>
        private static string[] StartrakIncompatibles()
        {
            var list = new List<string>();
            foreach (var id in PerkIds) if (id != PerkStartrak) list.Add(id);
            list.AddRange(VanillaPerkIds);
            return list.ToArray();
        }

        internal static readonly string[] VanillaPerkIds =
        {
            "alert", "diplomatic", "intimidating", "vending", "well_connected", "working_pipes",
            "aug_menace", "colorful_character", "handy", "lucky", "makeshift_reactor", "model_citizen",
            "proficient_scavenger", "revolution_sympathizer", "saving", "sawyer_crew", "secret_admirer",
            "short_sleeper", "sycophant", "tapehead", "tinkerer", "welfare_program", "wild_favorite",
            "careful_scavenger", "hoarder", "prime_real_estate",
            "agoraphobia", "alcohol_addiction", "bad_lease", "banned_commissary", "convict",
            "degenerative_osteoarthritis", "gambling_addiction", "illiterate", "narcotic_addiction",
            "nicotine_addiction", "side_street", "unlucky", "wild_bad_side",
            "blabbermouth", "blackmail", "known_snitch", "maimed", "minimalist", "public_enemy",
            "awful_negotiator", "sentinel", "ascetic",
        };

        // ---------------- 专精开局 ----------------

        private static void OnScenarioStart()
        {
            DiagSwitch.Log(Plugin.LogTag + " scenario onStart: " + ScenarioId);
            try
            {
                try { ModData.SetBool(ScenarioFlagKey, true); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 写专精标记失败 " + e.Message); }
                // 1) 初始解锁五家厂家
                //    必须走 NetworkUpgrade.Unlock()：它才会执行 NetworkUpgradeList.UnlockActions 里的副作用
                //    （发货卡进加权表、电话联系人变成 Introduction、展示柜加格…）。
                //    单纯 state = 2 只是"看起来已解锁"，实际效果全丢。
                //    另外 PlayerStore 的 networkUpgrade 字典可能在开局之后被重新初始化回 state=1，
                //    所以真正的落地点是 EnsureUnlocks()（开局 / 读档 / 每天开门都会再确认一次）。
                EnsureUnlocks();

                // 1.5) 初始信用点：现在就是原版基准 600（owner 2026-12-09 新稿；
                //      旧稿曾是 200。这里仍用加减法，保持「知名恶棍」等后置发钱的相对关系不变）
                try
                {
                    var cashStore = PlayerStore.Instance;
                    if (cashStore != null)
                    {
                        // ⚠ 2026-11-28：改成**加减法**（原版开局基准 600，PlayerStore.cs:821）。
                        // 绝对值赋值会把「知名恶棍」在 StartNewGame 后置提前发的钱抹掉。
                        cashStore.playerCash += StartingCash - VanillaStartingCash;
                        DiagSwitch.Log(Plugin.LogTag + " 经销商：初始信用点 = " + cashStore.playerCash);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商：设置初始信用点失败 " + e.Message); }

                // 1.6) 王尔德恩惠 400（owner 2026-12-09 新稿：这一条恢复）
                try
                {
                    var favorStore = PlayerStore.Instance;
                    if (favorStore != null)
                    {
                        favorStore.wildFavor += StarterWildFavor;
                        DiagSwitch.Log(Plugin.LogTag + " 经销商：王尔德恩惠 +" + StarterWildFavor
                                   + "（现 " + favorStore.wildFavor + "）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商：发放王尔德恩惠失败 " + e.Message); }
                // 2) 额外设备「储藏区」一件（owner 2026-12-18：不再附带四家样品）
                //    开局这一刻场景可能还没建好 → 内部有守卫，没发成会在第一次开门时补发。
                GrantDistributorStorageBay("开局");
                if (Has(PerkWaterVending)) WaterVending.Ensure("开局");   // 自动售水机
            }
            catch (Exception e)
            {
                Debug.LogError(Plugin.LogTag + " scenario onStart failed: " + e);
            }
        }

        /// <summary>新游戏开始（选别的专精但带我们的特质时也要生效）。</summary>
        public static void OnNewGame(string scenarioId)
        {
            try
            {
                // 跨局静态缓存复位（2026-11-13 审查：新局 dayCounter 归位，若撞上上一局记过的天号，
                // 这些「按天缓存」的静态字段会误判为「今天已经做过」）
                ForeKnowledge.ResetSession();
                NewspaperStand.ResetSessionCache();
                // 随叫随到：「在途商人」是静态引用 + 天号，新局若不复位，上一局记的天号可能撞上本局同一天
                SummonAnytime.ResetSummonState();

                // 夏威夷之旅：**第一件事**就把三个随机特质塞进列表 —— 这样下面的 Has(...) 发放逻辑
                // 和原版 StartingPerkContent.HandleNewGamePerk 都能看到它们（幂等，靠 mod data 标记防重复）。
                HawaiiTraining.InjectIfNeeded("OnNewGameStarted");
                // 「星」际迷航：同样必须在下面的 Has(...) 发放块**之前**注入，
                // 这样抽到我们自己的特质时它们的开局效果会照常跑；抽到原版特质时由原版
                // StartingPerkContent.HandleNewGamePerk* 接住（也在这之后）。
                Startrak.InjectIfNeeded("OnNewGameStarted");
                // 特权：开局 +30 上层区 / +30 治安部声望（Raw；ModData 幂等，只发一次）。
                // 放在随机注入之后（它们可能把我们自己的特质加进列表），此时 Has() 已能正确判活；
                // 越早越好，避免后面别的特征抛异常时漏发。
                Privilege.OnNewGame("开局");
                // 街区神父：开局按当时的下层区声望结算当天的王尔德恩惠（ModData 按天幂等）。
                ParishPriest.DailyFavor("开局");
                if (Has(PerkSmelting)) GrantSmeltingKit();
                EnsureUnlocks();          // 含电商的市场委托解锁
                Ecommerce.SetupAtStart(); // 电商：开局就在委托板上放一个
                if (Has(PerkNoTrash)) ConvertTrashcanToSmugglerBay();
                if (Has(PerkOnDump))
                {
                    // 建在垃圾场上：新开档先把上一局残留的货架/地面记账清掉，再挂回调与轮询
                    BuiltOnDump.ResetSession("新开档");
                    BuiltOnDump.EnsureHook();
                }
                if (Has(PerkFormerAssistant)) FormerAssistant.Setup();
                if (Has(PerkZeroCost)) ZeroCostShopping.Setup();
                // 开门红：钉住「从哪天开始算 7%」（owner 2026-11-30：拿到的那天才从满值衰减）。
                // 老档没有这个键时 OpeninBonus.StartDay 会退回「按开局第 1 天算」，与旧行为一致。
                if (Has(PerkOpeningBonus)) OpeningBonus.MarkStart("开局");
                if (Has(PerkShawshank) || Has(PerkWallExpansion)) Shawshank.Setup();
                // owner 定稿（v6）：没有垃圾不再发背包 —— 效果只保留「垃圾桶=走私暗格 / 自行打扫 / 仍可交易」
                if (Has(PerkNoQuestions)) NewPerks.ApplyCleanSlate();
                if (Has(PerkMortgage)) NewPerks.ApplyMortgage();
                if (Has(PerkWildFavor)) NewPerks.GrantWildFavor();
                if (Has(PerkSelfBuilt)) NewPerks.ApplySelfBuilt();
                // 天然酒窖：不再给物品，全部效果由 NaturalCellar 的 Harmony 钩子实现
                // （发酵 -1 天 + 成品直接陈化 3 天）
                if (NotoriousVillain.Active) NotoriousVillain.GrantAtStart("OnNewGame 补差");
                if (Has(PerkSnackAddiction)) SnackAddiction.SetupAtStart();
                if (Has(PerkColdShop)) ColdShop.Setup();
                // 新加的五个轻特质
                if (Has(PerkSnakeOil)) SnakeOil.OnNewGame();          // 蛇油：20 瓶淀粉级梦尘
            // 80天环游地球：第 80 天开局 + 1000 信用点 + 全派系 +15 + 排一周事件
            if (Has(PerkAroundWorld80)) AroundTheWorld80.ApplyAtNewGame();
            // 骨折 / 保护性失忆：必须放在 80 天环游地球之后记开始日 —— 它会把 dayCounter 拨到 80，
            // 若先记成开局第 1 天，倒计时会直接过期、失忆概率直接封顶。此时 dayCounter 已是本局真正起始日。
            if (Has(PerkFracture)) Fracture.MarkStart("开局");
            if (Has(PerkProtectiveAmnesia)) ProtectiveAmnesia.MarkStart("开局");
            // 流水线 / 故障机器：开局发设备（内部按「已发件数」幂等；放不下会在开门/换天补发）
            if (Has(PerkPipeline)) Pipeline.GrantAtStart("开局");
            if (Has(PerkDefectMachine)) DefectMachine.GrantAtStart("开局");
            // 万能液体：开局送一瓶努特加（并把工具用法并进去）
            if (Has(PerkUniversalLiquid)) UniversalLiquid.GrantAtStart();
            // 敏锐嗅觉：开局半瓶「同步」神经活性香水（用过两次、剩三次）
            if (Has(PerkKeenNose)) KeenNose.GrantAtStart("开局");
            // 造赝师：开局入鉴定委员会 + 相关物品（证书 / 指南 / 放大镜 / 材料与工具）
            if (Has(PerkForger)) Forger.GrantAtStart("开局");
            if (Has(PerkRenovate)) Renovate.GrantAtStart("开局");
            // 洗钱：开局 +210 现金、+2100 债务（ModData 账本，幂等）
            if (Has(PerkMoneyLaundering)) MoneyLaundering.GrantAtStart("开局");
            // 啤酒馆演说家：开局送一箱红魔鬼啤酒
            if (Has(PerkBeerHallOrator)) BeerHallOrator.GrantAtStart();
            // 昭昭天命：幸运按天数对账 + 开局发所有甜食
            if (Has(PerkManifestDestiny)) { ManifestDestiny.Reconcile("开局"); ManifestDestiny.GrantTreats(); }
            // 瘾君子：按「欠的点数」从原版成瘾池补成瘾（同档只发一次，结果写进 startingPerks 随档走）
            if (Has(PerkAddict)) Addict.ApplyAtNewGame("开局");
            // 第三新东京市：房租 ×1.5 对账 + 开局发奢侈品灯牌
            if (Has(PerkTokyo3)) { Tokyo3.EnsureRentScaled("开局"); Tokyo3.GrantSign(); }
            // 吸血鬼：开局发一个血袋
            if (Has(PerkVampire)) Vampire.GrantAtStart();
            // 9-ELEVEn：开局发自动售货机 + 售水机 + 设卢的状态
            if (Has(PerkNineEleven)) NineEleven.Ensure("开局");
            // 美丽新世界：开局把仁爱部那 10 档换上去（治安部改名 + 新奖惩 + 不检查）。
            // ⚠ 2026-11-23 bug：**无条件调** —— 没选这个特质的档也要靠它把 `NewWorld.ActiveCached`
            //   刷成 false 并把派系名/档位还原；原来的 `if (Has(...))` 会让上一个档的改名漏到下一个新档。
            NewWorld.Ensure("开局");
            HydroQuestion.OnSaveSessionStart("新开档");   // 一局最多尝试建一张纸条（复位不依赖特质时机）
            if (Has(PerkHydroQuestion)) HydroQuestion.EnsureSeeds();   // 水管水培：开局 2 颗填料草种子（owner 2026-11-27）
            if (Has(PerkHydroQuestion)) HydroQuestion.EnsureSlotsAtStart("新开档");   // 水管水培：开局就发说明书（之后不再补发）
            // 拾荒无人机：夜间多两个口袋 —— 特质此刻一定已生效，判一次就定（新局走这里，读档走 OnGameLoadedLate）
            ScavDronePockets.OnGameReady();
                // 拾荒无人机 / 疯狂星期四 / 魅惑菇 / 张娟 都是纯 Harmony 钩子，无需开局发货
                if (Has(PerkRatInfestation)) RatInfestation.EnsureSetup();
            // 仇家：夜间服务里挂「专业人士」（花钱移除特质）
            if (Has(PerkVendetta)) Vendetta.EnsureSetup();
            // 禁酒令：把已经在手上的酒补成中级违禁品（老存档兼容；新造的酒由 SetGameItemType 后置接住）
            if (Has(PerkProhibition)) Prohibition.SweepOwned("开局");
                // 哥斯拉：新游戏第一天就可能是周一，那天 BeginDay 早于 OnNewGame，
                // 所以这里补一次周一送货（内部有"当天已送过"的幂等判断）
                if (Has(PerkGodzilla)) Godzilla.TryDeliverIfMonday();
                // 雄星壮志：同样的时序 —— 新开局第一天就是周一，而 `PlayerStore.BeginDay`
                // 只从第二天起（EndOfDayUIManager.cs:265）才被调，所以第 1 周的发放会整个漏掉
                // （玩家 2026-11-13 实测：新档 day=4 时日志里一次「雄星壮志」都没有）。
                // Tick 内部有 day%7==1 + LastDay 防重复 + WeekKey 计数，从这里补调是幂等的。
                StarCrossed.Tick("新开局");
                // 百万大军：新档清掉「今天已塞改造体」的内存标记（同一进程里开新档时复用静态字段）
                TheyreMillions.ResetSession();
                Vanessa.ResetSession();
                NotoriousVillain.ResetSession();
                WildRation.ResetSession();   // 2026-11-29 P1：静态对账快照换档必须清零，否则跨档虚假 delta 污染恩惠
            if (Has(PerkMeetingRoom)) MeetingRoom.Apply();
                if (Has(PerkHugeStorage)) HugeStorage.Apply();
                if (Has(PerkQuitGambling)) QuitGambling.OnNewGame("开局");
                if (Has(PerkCurator)) Curator.OnNewGame();
                TrashcanText.Refresh();

                DiagSwitch.Log(Plugin.LogTag + " OnNewGame scenario=" + scenarioId
                          + " perks=[" + string.Join(",", ActivePerks()) + "]");
            }
            catch (Exception e)
            {
                Debug.LogError(Plugin.LogTag + " OnNewGame failed: " + e);
            }
        }

        /// <summary>
        /// 把「某一个特质」的一次性开局效果单独跑一遍 —— 给「雄星壮志」每周发放随机特质用。
        /// 内容就是 `OnNewGame` 里那串 `if (Has(X)) …` 逐条搬过来，只是按 id 派发、不跑与特质无关的
        /// 全局逻辑（EnsureUnlocks / Ecommerce 那些不带 Has 判断的调用留在 OnNewGame 里）。
        /// 纯 Harmony 钩子的特质（千千静听 / 万众一心 / 消息灵通 / 油嘴滑舌 …）这里不需要做什么，
        /// 挂上列表后钩子立刻生效。
        /// </summary>
        internal static void ApplySinglePerkStartEffect(string perkId, string reason = "雄星壮志")
        {
            if (string.IsNullOrEmpty(perkId)) return;
            try
            {
                switch (perkId)
                {
                    case PerkSmelting: GrantSmeltingKit(); break;
                    case PerkNoTrash: ConvertTrashcanToSmugglerBay(); NoTrashFilter.EnsureHook(); UndergroundTradeService.EnsureSetup(reason); break;
                    case PerkOnDump: BuiltOnDump.EnsureHook(); break;
                    case PerkFormerAssistant: FormerAssistant.Setup(); break;
                    case PerkZeroCost: ZeroCostShopping.Setup(); break;
                    case PerkShawshank:
                    case PerkWallExpansion: Shawshank.Setup(); break;
                    case PerkNoQuestions: NewPerks.ApplyCleanSlate(); break;
                    // 2026-12-07（工坊玩家「无无」：「雄星壮志选了索耶的伙计后，清洁服务变免费，
                    //   但地下交易清单没有送来」）：
                    //   原版「索耶的伙计」的效果分两处、而且**只有一处能周中生效**：
                    //     ① 清洁服务免费 —— `StoreService.cs:246/253` 纯看 `IsSawyerCrew()`，
                    //        特性在列表里就生效 ⇒ 周中拿到**自动**就免费（玩家看到的就是这个）。
                    //     ② 地下交易所解锁 —— 原版有两条路：`StoreClientManager.cs:795`
                    //        `HandleSawyerCrewClient` 要求 `dayCounter == 1 && !skipIntro`（**只有开局**），
                    //        以及 `:816` `HandleAlwayClient` 的 `dayCounter == 25`（**任何人都行**，
                    //        但只在第 25 天那一刻判定一次）。
                    //   ⇒ 周中拿到索耶时，①已过第 1 天、②若已过第 25 天也补不上，
                    //     玩家就只拿到免费清洁、没有地下交易。
                    //   这里补一次：特性生效且交易所还没解锁 → 直接 unlocked（不依赖天数）。
                    case SawyerCrewPerkId:
                        // 2026-12-29 owner：「雄星壮志拿到索耶的伙计没有正确地在次日触发索耶来访事件」——
                        //   不再直接解锁地下交易所，而是登记「次日索耶来访」（vanilla HandleSawyerCrewClient 只认
                        //   dayCounter == 1 && !skipIntro，周中拿到永远来不了）。次日 GenerateClient 末尾
                        //   SawyerVisitPatch 用原版 CreateJanitorUndergroundExchangeIntroductionFence 补上这场来访；
                        //   来访对话结束原版动作自己解锁交易所并发 exchange_directive（与开局索耶的伙计完全一致）。
                        ScheduleSawyerVisit(reason);
                        break;
                    case PerkMortgage: NewPerks.ApplyMortgage(); break;
                    case PerkCarelessTutor: CarelessTutor.EnsureService(); break;   // 2026-12-25 复核 L-3：周中拿到/再拿到时立刻把服务行挂回来
                    case PerkWildFavor: NewPerks.GrantWildFavor(); break;
                    case PerkSelfBuilt: NewPerks.ApplySelfBuilt(); break;
                    case PerkNotoriousVillain: NotoriousVillain.GrantAtStart("单发派发"); break;
                    case PerkSnackAddiction: SnackAddiction.SetupAtStart(); break;
                    case PerkColdShop: ColdShop.Setup(); break;
                    case PerkSnakeOil: SnakeOil.OnNewGame(); break;
                    case PerkHydroQuestion:
                        HydroQuestion.OnSaveSessionStart("雄星壮志发放");
                        HydroQuestion.EnsureSeeds();
                        HydroQuestion.EnsureSlotsAtStart("局中获得特质");
                        break;
                    // 电商：SetupAtStart 只塞委托，市场服务（MARKETPLACE_REQUESTS）本身不在这里解锁；
                    // 开局路径 OnNewGame 是「先 EnsureUnlocks 再 SetupAtStart」，局中拿到（#98）走本函数，
                    // 少了这一行就要玩家自己去买王哥的服务。EnsureUnlocks 幂等（state==2 / day>=0 跳过）。
                    // 局中拿到电商（雄星壮志 / 心灵重编程器）时，除了开局白送的那个，还要立刻补上
                    // 「当日额外委托」——否则当天不生效，要等到下一个偶数日。两个函数都幂等。
                    case PerkEcommerce: EnsureUnlocks(); Ecommerce.SetupAtStart(); Ecommerce.AddDailyRequest(); break;
                    // 自动售水机：它的开局发放挂在 OnScenarioStart（经销商/开箱者）里、不在 OnNewGame 那串
                    // Has 分支中，周中拿到必须自己补一次（Ensure 幂等，场景没建好会下次开门补）。
                    case PerkWaterVending: WaterVending.Ensure("雄星壮志发放"); break;
                    case PerkStablePartnership: StablePartnershipToggle.EnsureSetup(reason); break;
                    // 瘾君子（owner 2026-11-28 口径：只在开局生效一次）—— 局中经雄星壮志/心灵重编程器拿到也不发，故意不写 case，落 default 无操作
                    case PerkNewspaperStand: NewspaperStand.EnsureSetup(); break;
                    case PerkRatInfestation: RatInfestation.EnsureSetup(); break;
                    case PerkVendetta: Vendetta.EnsureSetup(); break;
                    case PerkProhibition: Prohibition.SweepOwned("雄星壮志发放"); break;
                    case PerkUniversalLiquid: UniversalLiquid.GrantAtStart(); break;
                    case PerkKeenNose: KeenNose.GrantAtStart(reason); break;
                    case PerkMoneyLaundering: MoneyLaundering.GrantAtStart(reason); MoneyLaundering.EnsureSetup(reason); break;   // GrantedKey 幂等，局中重编程器再拿也不会重复发
                    case PerkBeerHallOrator: BeerHallOrator.GrantAtStart(); break;
                    case PerkManifestDestiny: ManifestDestiny.Reconcile(reason); ManifestDestiny.GrantTreats(); break;
                    case PerkTokyo3: Tokyo3.EnsureRentScaled(reason); Tokyo3.GrantSign(); break;
                    case PerkVampire: Vampire.GrantAtStart(); break;
                    case PerkNineEleven: NineEleven.Ensure(reason); break;
                    case PerkNewWorld: NewWorld.Ensure(reason); break;
                    case PerkTheyreMillions: TheyreMillions.StartFrenzyNow(reason); break;   // owner 2026-11-28：周中拿到就立刻开潮 + 立刻排梵妮莎
                    case PerkGodzilla: Godzilla.TryDeliverIfMonday(); break;
                    case PerkSpeculator: Speculator.ApplyLateScale("单发派发"); break;
                    case PerkMeetingRoom: MeetingRoom.Apply(); break;
                    case PerkHugeStorage: HugeStorage.Apply(); break;
                    case PerkQuitGambling: QuitGambling.OnNewGame(reason); break;
                    case PerkCurator: Curator.Ensure("单发派发"); break;
                    case PerkKickTheMonkey: RehabKickMonkey.RefreshAfterLoad("局中获得"); break;
                    // 特权：局中经雄星壮志/心灵重编程器拿到时同样补发 +30/+30（ModData 幂等；房租/房价/证据等
                    // 被动折扣是读取时按当前声望实时算的，无需额外切换）。
                    case PerkPrivilege: Privilege.OnNewGame(reason); break;
                    // 骨折 / 保护性失忆：局中经雄星壮志 / 心灵重编程器拿到时，从拿到当天起算（覆盖旧值）。
                    case PerkFracture: Fracture.MarkStart(reason); break;
                    case PerkProtectiveAmnesia: ProtectiveAmnesia.MarkStart(reason); break;
                    // 流水线 / 故障机器：局中经雄星壮志 / 心灵重编程器拿到时同样补发（幂等）。
                    case PerkPipeline: Pipeline.GrantAtStart(reason); break;
                    case PerkDefectMachine: DefectMachine.GrantAtStart(reason); break;
                    case PerkScavDrone: ScavDronePockets.OnGameReady(); break;
                    // 街区神父：周中拿到时补一次当天的每日恩惠（按天幂等）。
                    case PerkParishPriest: ParishPriest.DailyFavor(reason); break;
                    // 造赝师：周中拿到时同样入会并发相关物品（ModData 幂等）。
                    case PerkForger: Forger.GrantAtStart(reason); break;
                    case PerkRenovate: Renovate.GrantAtStart(reason); break;
                    // 囤货居奇：效果本身是纯钩子（挂上即生效），但成交价读的是**贴在物品上的** Event 特征，
                    // 而补贴只在读档 / 事件激活时做（Trait34.cs:458 / :467）。周中拿到时，当前已激活的事件
                    // 对已在架商品没有特征 ⇒ 面板价对、成交价没吃满（#42 A 类）。这里补一次全店重贴（幂等）。
                    case PerkCornerMarket: Trait34.ReattachStoreEventFeatures(reason); break;
                    default:
                        // 其余都是运行期钩子 / 纯数值特质，挂上列表即生效
                        DiagSwitch.Log(Plugin.LogTag + " " + reason + "：特质 " + perkId + " 无需一次性开局动作（钩子类）");
                        break;
                }
                DiagSwitch.Log(Plugin.LogTag + " " + reason + "：已单独执行 " + perkId + " 的开局效果");

                // 店里界面还没就绪时，发物品那几条会静默返回（`ColdShop.Setup` 的 `inv == null` 直接 return）。
                // 玩家 2026-11-13 复现：周中拿到冷品店，柜台/物品栏一件东西都没发出来。
                // 这里挂一个「等店就绪再补跑一次」的延迟重试，只对**幂等**的那几条生效。
                if (StoreReadyRetry.Contains(perkId) && !IsStoreReady())
                {
                    DspRunner.Run(RetryWhenStoreReady(perkId));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：执行 " + perkId + " 的开局效果失败 " + e);
            }
        }

        /// <summary>
        /// 可以安全重跑的开局发放（**必须幂等**：内部有自己的「已发过」判据）。
        /// ⚠ 别往里加「每跑一次就现造一件物品」又没有幂等标记的 —— 重试会凭空多发货。
        /// （2026-12-22 债 TR-03 之后 `GrantSmeltingKit()` 已有 `dsp_smelting_kit_granted` 标记，
        ///   重跑理论上安全；但「周中拿冶炼时店没建好 → 补发」是另一条债，本次不动这个名单。）
        /// </summary>
        private static readonly HashSet<string> StoreReadyRetry = new HashSet<string>
        {
            PerkColdShop, PerkWaterVending, PerkNewspaperStand, PerkRatInfestation,
            PerkVendetta, PerkScavDrone, PerkHydroQuestion,
        };

        private static bool IsStoreReady()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                return entry != null && entry.invElement != null;
            }
            catch { return false; }
        }

        /// <summary>等店内界面就绪（最多 10 秒）再补跑一次开局发放；超时就记一条警告收工。</summary>
        private static System.Collections.IEnumerator RetryWhenStoreReady(string perkId)
        {
            var wait = new WaitForSeconds(0.5f);
            for (int i = 0; i < 20; i++)
            {
                yield return wait;
                if (!IsStoreReady()) continue;
                DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：" + perkId + " 店内界面已就绪，补跑开局发放（第 " + (i + 1) + " 次探测）");
                ApplySinglePerkStartEffect(perkId);
                yield break;
            }
            DiagSwitch.Warn(Plugin.LogTag + " 雄星壮志：" + perkId + " 等了 10 秒店内界面仍未就绪，放弃补发");
        }

        // ---------------- 特质：电商 ----------------
        // 2026-11-29 冗余清查：UnlockMarketplaceRequests() 已删（EnsureUnlocks :1061-1073 已有同逻辑的幂等版）

        // ---------------- 特质：没有垃圾 ----------------

        /// <summary>
        /// 没有垃圾：把垃圾桶改造成走私暗格。
        /// owner 2026-11-11 定稿文案：「垃圾桶被改造为走私暗格且不再被清洁服务清理。
        /// 你仍然可以将物品在闭店前放到柜台外以使其被捡走。」
        /// → 「不再被清洁服务清理」由 `PerkPatches.NoTrashClearTrashPatch` 拦 `PlayerStore.ClearTrash()`
        ///   实现；清洁服务本身、索耶剧情、原版夜间地下交易都保持原样（不再自己开服务、不再改台词）。
        /// </summary>
        /// <summary>
        /// 幂等入口：把「垃圾桶 = 走私暗格」这套属性重新挂到**当前这一只**垃圾桶上。
        /// 开门 / 读档各调一次（见 `Plugin.HandleShutterOpened` 与读档回调里的注释）。
        ///
        /// 为什么必须反复调：`ContainerHelper.InitSmugglerBay` 是把属性挂在**库存实例**上的，
        /// 而垃圾桶物件在读档 / 换场景时会被重建（`EmporiumEntry.AddAlwayItems()`，`EmporiumEntry.cs:1126`），
        /// 新库存是全新实例、没有任何暗格属性。原来只在开局与发牌时改造一次，
        /// 结果就是「读档之后桶不再是暗格」。
        ///
        /// ⚠ 2026-12-14 更正一处我先前写错的判断：`InitSmugglerBay` 里确实有一次
        ///   `Delegate.Combine(mayInventoryAddItemFunc, 新闭包)`，但我们在**紧接着的一行**
        ///   就把该字段置空，所以委托链**不会**无限增长（不是泄漏）。
        ///   真正该防的是「同一只桶被重复改造」这种无谓开销与重复日志，因此加实例守卫：
        ///   当前库存和上次改造过的**是同一个实例**就直接返回；读档重建后实例不同，自然会重挂一次。
        /// </summary>
        private static GameInventory _convertedInv;

        internal static void RestoreSmugglerBay(string reason)
        {
            try
            {
                if (!Has(PerkNoTrash)) return;

                var entry = EmporiumEntry.Instance;
                var live = TrashInv.Live(entry);
                if (live != null && ReferenceEquals(live, _convertedInv))
                {
                    // 这一只桶已经改造过 —— 只补刷新一下过滤（原版可能把它顶掉），不必重跑改造
                    NoTrashFilter.EnsureHook();
                    NoTrashDiscard.Ensure();   // 2026-12-25：「丢弃」格（窗口重包 / 接管）
                    return;
                }

                ConvertTrashcanToSmugglerBay();

                var after = TrashInv.Live(entry);
                if (after != null) _convertedInv = after;
                NoTrashFilter.EnsureHook();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 没有垃圾：重挂走私暗格失败（" + reason + "）" + e.Message);
            }
        }

        /// <summary>
        /// 保证垃圾桶的**贴图刷新回调**仍在。
        /// 原版 `MiscItemDirectory.Trashcan()` 把
        /// `onSlotAddItemEndFunc` / `onSlotRemoveItemEndFunc` 赋成
        /// `SpriteHelper.UpdateTrashcanSprite(gridInv, trashcan)`（按容量换 trashcan0/25/50/75/100）。
        /// 这两个是 `GameInventoryFunc` 上的**属性（赋值型）**，一旦被清空，桶的外观就再也不更新。
        /// 这里只在**确实为空**时补挂（不抢原版/别的 mod 已挂的回调），并且是赋值而非 Combine，不会叠加。
        /// </summary>
        private static void EnsureTrashSpriteRefresh(GameInventory inv, GameItem trashcan)
        {
            try
            {
                var grid = inv as GameGridInventory;
                if (grid == null || trashcan == null) return;

                if (inv.onSlotAddItemEndFunc == null)
                {
                    inv.onSlotAddItemEndFunc = delegate { SpriteHelper.UpdateTrashcanSprite(grid, trashcan); };
                }
                if (inv.onSlotRemoveItemEndFunc == null)
                {
                    inv.onSlotRemoveItemEndFunc = delegate { SpriteHelper.UpdateTrashcanSprite(grid, trashcan); };
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 没有垃圾：补挂垃圾桶贴图刷新失败 " + e.Message);
            }
        }

        private static void ConvertTrashcanToSmugglerBay()
        {
            var entry = EmporiumEntry.Instance;

            // ⚠ 2026-12-14 玩家「無垢」排查结论（反编译已复核）：不要用 `entry.trashcanInvElement`。
            //   它是**只在造桶那一刻写一次**的缓存（唯一写入点 `MiscItemDirectory.cs:997`），
            //   而垃圾桶物件在读档 / 换场景时会被重建（`EmporiumEntry.AddAlwayItems()`，
            //   `EmporiumEntry.cs:1126`）。缓存指向上一局的旧库存，
            //   于是「改造走私暗格」会被挂到一个**已经没人用的旧库存**上 ——
            //   新桶压根没被改造：不隐藏、照常被盘查、照常被清洁服务清空。
            //   统一走 `TrashInv.Live`（活引用优先、缓存兜底），见 TrashInv.cs。
            var liveInv = TrashInv.Live(entry);
            if (entry == null || entry.trashcan == null || liveInv == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 没有垃圾：找不到垃圾桶，跳过改造");
                return;
            }
            try
            {
                ContainerHelper.InitSmugglerBay(liveInv, entry.trashcan);
                NoTrashDiscard.Ensure();   // 2026-12-25：右边 5 列 ×（行数−2）的「丢弃&交易」格（2026-12-27 4→5 列）

                // ⚠ 玩家反馈（2026-11-11，233）：「选了没有垃圾之后，地下交易所的夜间交易失效了。」
                // 原版地下交易是**按垃圾桶内容物**结算的（exchangeManager.HandleExchange →
                // requiredItemId 对垃圾桶里的东西匹配），而 InitSmugglerBay 给这个格子挂的是
                // 「只收已拥有物品」的 add 过滤，并且通常还会收紧 take/move 行为 →
                // 交易中间态（未拥有的货、被搬来搬去的件）就被挡在门外。
                // 这里把这几个回调还原成「放行」，其它走私暗格属性（隐藏、不进盘查）保持不变。
                try
                {
                    liveInv.mayInventoryAddItemFunc = null;        // 谁都能放（包括未拥有的交易货）
                    liveInv.mayInventoryRemoveItemFunc = null;     // 谁都能拿（交易要能搬走）
                    liveInv.maxSlotAddItemFunc = null;

                    // ⚠ 2026-12-14 审计：**这里不能清贴图刷新回调**。
                    //   原版 `MiscItemDirectory.Trashcan()` 给桶的库存挂了
                    //     `onSlotAddItemEndFunc` / `onSlotRemoveItemEndFunc`
                    //       = `SpriteHelper.UpdateTrashcanSprite(gridInv, trashcan)`
                    //   （这两个是 `GameInventoryFunc` 上的**属性，赋值型**，见 GameInventoryFunc.cs:20/28），
                    //   作用是把桶的贴图按容量换成 trashcan0/25/50/75/100。
                    //   以前这里连坐把 `onSlotAddItemEndFunc` 一并置空了（2026-11-11 修地下交易时顺手写的），
                    //   可它跟「交易要能搬走」毫无关系 —— 后果是**桶的外观从此不再随内容变化**，
                    //   玩家看到的像是「扔进去没反应」，极端情况下被当成「垃圾桶没了」。
                    //   现在只清判定类回调（add/remove/maxSlot），贴图回调原样保留；
                    //   万一已经被旧版本清掉过，这里补挂回去。
                    EnsureTrashSpriteRefresh(liveInv, entry.trashcan);

                    DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：垃圾桶保留地下交易所需的存取语义（放行 add/remove，保留贴图刷新）");
                }
                catch (Exception e2)
                {
                    Debug.LogWarning(Plugin.LogTag + " 没有垃圾：还原垃圾桶存取语义失败 " + e2.Message);
                }

                DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：垃圾桶已改造为走私暗格");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 没有垃圾：改造失败 " + e.Message);
            }
        }

        // ---------------- 网络升级解锁（幂等） ----------------

        /// <summary>
        /// 把本模组需要的网络升级真正解锁掉。可重复调用：
        ///   · state 已经是 2 的跳过（Unlock() 会触发副作用，重复调用可能重复加卡）
        ///   · 电商顺带补 marketplaceUnlockedDay（只设 state 的话它还是 -1，市场委托的日程会算错）
        /// 调用点：开局、读档、每天开门（因为 PlayerStore.networkUpgrade 可能被重新初始化）。
        /// </summary>
        public static void EnsureUnlocks()
        {
            var store = PlayerStore.Instance;
            if (store?.networkUpgrade == null) return;

            if (ScenarioActive)
            {
                foreach (var id in UnlockedUpgrades)
                {
                    if (store.networkUpgrade.TryGetValue(id, out var up) && up != null)
                    {
                        if (up.state == 2) continue;
                        up.Unlock();
                        DiagSwitch.Log(Plugin.LogTag + " 解锁 " + id + " (state=" + up.state + ")");
                    }
                    else
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " network upgrade not found: " + id);
                    }
                }
            }

            // 2026-12-09 新稿：经销商额外四位供货商（屠夫/李北文/13区卡特尔/乔治奥）。
            //   注册电话联系人 + 电话对话 + 送货客户；同时负责「开局两位随机冷却并排到队首」。
            //   幂等，读档/每天开门都会再确认一次（PhoneClientDict 可能被重建）。
            if (ScenarioActive) DistributorSuppliers.EnsureRegistered("EnsureUnlocks");

            // 2026-12-10 新稿：解锁王尔德人脉网络里的行业项 → 获得对应卖家的电话
            //   （owner 逐条定稿：退休农夫/胡安/退休枪匠/可疑的农场主/退休水产养殖户/
            //     废料拆解工/退休酿酒师/卖水者；水产养殖II 与超科技走私、植物基因不给）
            //   次日达、6 天冷却；幂等，读档/每天开门都会再确认。
            if (ScenarioActive) DistributorJobPhones.EnsureRegistered("EnsureUnlocks");

            if (Has(PerkEcommerce) && store.networkUpgrade.TryGetValue("MARKETPLACE_REQUESTS", out var mp) && mp != null)
            {
                if (mp.state != 2)
                {
                    mp.Unlock();
                    DiagSwitch.Log(Plugin.LogTag + " 电商：解锁 MARKETPLACE_REQUESTS (state=" + mp.state + ")");
                }
                if (store.marketplaceUnlockedDay < 0 && StoreStation.Instance != null)
                {
                    store.marketplaceUnlockedDay = StoreStation.Instance.dayCounter;
                    DiagSwitch.Log(Plugin.LogTag + " 电商：marketplaceUnlockedDay = " + store.marketplaceUnlockedDay);
                }
            }
        }

        /// <summary>本局是否用了「经销商」专精（记在存档 mod data 里，读档也能判断）。</summary>
        public static bool ScenarioActive
        {
            get
            {
                try { return ModData.GetBool(ScenarioFlagKey, false); }
                catch { return false; }
            }
        }

        public static List<string> ActivePerks()
        {
            var list = new List<string>();
            foreach (var id in PerkIds)
            {
                try { if (Has(id)) list.Add(id); } catch { }
            }
            return list;
        }

        // ---------------- 特质：索耶的伙计 ----------------

        /// <summary>
        /// 2026-12-29 owner：「雄星壮志拿到索耶的伙计没有正确地在次日触发索耶来访事件」。
        /// 原版「索耶的伙计」的地下交易所介绍只有两条入口、都绑死开局日：
        ///   · `StoreClientManager.HandleSawyerCrewClient` —— `dayCounter == 1 && !skipIntro`（索耶的伙计）；
        ///   · `HandleAlwayClient` —— `dayCounter == 25`（任何人都行）。
        /// 周中（雄星壮志 / 心灵重编程器）拿到 sawyer_crew 时 day1 早过了 → 原版永不安排索耶来访。
        /// （旧版本这里直接置 `isExchangeUnlocked = true` 补解锁，但那样玩家只拿到功能、没看到索耶来访的
        ///  剧情事件；owner 要的是次日一场原版来访。）
        /// 现在：登记 pending 日期（当前天 + 1，写 ModData 随档）→ 次日在 `HandleSawyerCrewClient` Postfix
        /// 用原版 `StoreClientListStory.CreateJanitorUndergroundExchangeIntroductionFence()` 把索耶加进当天队列；
        /// 对话结束时原版 SetEndAction 自己解锁交易所并发 exchange_directive。
        /// 索耶已死 / 交易所已解锁 / 已无 sawyer_crew → 清掉 pending，不补来访（同原版守卫）。
        /// </summary>
        private const string SawyerVisitDayKey = "dsp_sawyer_crew_visit_day";

        internal static void ScheduleSawyerVisit(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                var station = StoreStation.Instance;
                if (store == null || station == null) return;
                int day = station.dayCounter;
                if (day <= 0) return;
                if (store.exchangeManager != null && store.exchangeManager.isExchangeUnlocked)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：" + reason + " → 交易所已解锁，无需安排来访");
                    return;
                }
                try
                {
                    if (store.storeClientData != null && store.storeClientData.isSawyerDead)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：" + reason + " → 索耶已死，不安排来访");
                        return;
                    }
                }
                catch { }
                ModData.SetInt(SawyerVisitDayKey, day + 1);
                DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：" + reason + " → 已登记次日（第 " + (day + 1) + " 天）索耶来访事件");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 索耶的伙计：登记次日来访失败 " + e.Message);
            }
        }

        /// <summary>兼容旧调用（其它地方若还引用）：只补交易所解锁。</summary>
        internal static void GrantUndergroundExchange(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.exchangeManager == null) return;
                if (store.exchangeManager.isExchangeUnlocked) return;
                store.exchangeManager.isExchangeUnlocked = true;
                DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：" + reason + " → 地下交易所已解锁（直接补）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 索耶的伙计：补解锁地下交易所失败 " + e.Message);
            }
        }

        [HarmonyLib.HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleSawyerCrewClient))]
        internal static class SawyerVisitPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                try
                {
                    if (__instance == null) return;
                    int want = -1;
                    try { want = ModData.GetInt(SawyerVisitDayKey, -1); } catch { }
                    if (want <= 0) return;
                    var store = PlayerStore.Instance;
                    var station = StoreStation.Instance;
                    if (store == null || station == null) return;
                    int day = station.dayCounter;
                    if (day < want) return;               // 还没到次日
                    // 到了（或读档时已过）：先清 pending，再决定是否补来访
                    try { ModData.SetInt(SawyerVisitDayKey, -1); } catch { }
                    if (day != want)
                    {
                        // 已经过了那天（例如读档后 day 已前进很久）：仍补一次，不丢 owner 要的来访
                    }
                    if (!StartingPerk.IsSawyerCrew())
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：待补来访时特质已不在 → 取消");
                        return;
                    }
                    try
                    {
                        if (store.storeClientData != null && store.storeClientData.isSawyerDead)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：索耶已死 → 取消来访");
                            return;
                        }
                    }
                    catch { }
                    if (store.exchangeManager != null && store.exchangeManager.isExchangeUnlocked)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：交易所已解锁 → 不再补来访");
                        return;
                    }
                    __instance.AddClient(StoreClientListStory.CreateJanitorUndergroundExchangeIntroductionFence());
                    DiagSwitch.Log(Plugin.LogTag + " 索耶的伙计：第 " + day + " 天补上原版索耶来访事件（地下交易所介绍）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 索耶的伙计：补来访事件失败 " + e.Message);
                }
            }
        }

        // ---------------- 特质：冶炼 ----------------

        /// <summary>
        /// 2026-12-22 债 TR-03：冶炼装备的「本档已发过」标记（mod data，随档走，写法同
        /// `ColdShop.IceCreamGrantedKey`）。
        ///
        /// 以前这里没有判重 —— `GrantSmeltingKit` 每被调一次就现造一整套，而心灵重编程器
        /// （`MindReprogrammerCompat.cs:216-232`）和雄星壮志（`StarCrossed.cs:404`）都会在
        /// **周中再派发一次同一特质的效果**：`ApplySinglePerkStartEffect` → `case PerkSmelting`
        /// → 这里 → 于是「心灵重编程器摘掉冶炼、再装回来」= 白送第二套高炉 + 模组。
        /// </summary>
        private const string SmeltingKitGrantedKey = "dsp_smelting_kit_granted";

        /// <summary>
        /// 找「本版之前已经发出去的那套」装备，给没有 `SmeltingKitGrantedKey` 的老存档补标记用。
        ///
        /// 签名 = 「熔炉 + 卡死的 `system_module_ruined` 子件」：三块损坏模组被
        /// `ModuleHelper.SetModuleStuck` 卡死（要模组提取器才能卸），正常玩法拆不下来，
        /// 所以这个组合是这套装备独有的。扫描口径同 `ColdShop.HasFridge`（全店
        /// `GetAllItems()`，含后仓 / 地面 / 展示柜）+ `BloodDonor.FindRedeemableBloodBag`
        /// （把 `GetAllItems()` 扫不到的随身三个口袋 / 背包也纳入）。
        /// 只认「是不是这套」用，不发东西。
        /// </summary>
        private static GameItem FindGrantedSmeltingFurnace()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return null;

                var all = new List<GameItem>();
                try
                {
                    foreach (var it in entry.GetAllItems()) if (it != null) all.Add(it);
                }
                catch { }
                try
                {
                    if (entry.afterhourPocketSlotInvLeft != null)
                        all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvLeft));
                    if (entry.afterhourPocketSlotInvRight != null)
                        all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvRight));
                    if (entry.afterhourPocketSlotInvBackpack != null)
                        all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvBackpack));
                }
                catch { }

                var seen = new HashSet<GameItem>();
                foreach (var it in all)
                {
                    if (it == null || it.identifier != "furnace") continue;
                    if (!seen.Add(it)) continue;
                    var ruined = GraphUtils.FindChildType<GameItem>(it,
                        c => c != null && c.identifier == "system_module_ruined");
                    if (ruined != null) return it;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 冶炼：一个破旧熔炉 + 一个正常的高炉模组 + 一个卡死的损坏模组（质量 -60，需要模组提取器才能卸下）+ 废金属。
        /// 质量扣减来自那个损坏模组，不是高炉模组本身。
        ///
        /// 幂等（2026-12-22 债 TR-03）：一档只发一套，靠 `SmeltingKitGrantedKey`；
        /// 改之前每调一次就再造一整套，「摘掉特质再装回来」会白送第二套。
        /// </summary>
        private static void GrantSmeltingKit()
        {
            // ① 已发过就整支跳过，一件都不补。
            //    ⚠ 取舍：**故意不做「只补缺失件」** —— 高炉模组是可拆的（模组提取器），
            //    补齐它就会造出「拆模组卖钱 → 摘特质 → 装回来再补一个」的刷钱循环，
            //    比重复发整套更糟。损坏模组本来卡死拆不下来，玩家也确实不会缺那三块。
            bool already;
            try { already = ModData.GetBool(SmeltingKitGrantedKey, false); } catch { already = false; }
            if (already)
            {
                DiagSwitch.Log(Plugin.LogTag + " 冶炼：本档已发过冶炼装备，跳过（摘掉再装回来不重复发放）");
                return;
            }

            // ② 老存档（本版之前发的，没有这个键）：按装备签名认领，补写标记后同样跳过 ——
            //    否则升级后第一次摘掉/装回还是白送一套。
            var existing = FindGrantedSmeltingFurnace();
            if (existing != null)
            {
                try { ModData.SetBool(SmeltingKitGrantedKey, true); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 冶炼：店里/随身已有这套装备（" + existing.identifier
                          + "，带卡死损坏模组），认定为已发过并补写标记");
                return;
            }

            var furnace = ModHelper.SpawnItem("furnace");
            if (furnace == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " furnace spawn failed");
                return;
            }
            ItemFeatureHelper.SetShabby(furnace);

            // 1) 高炉模组：正常质量
            var blast = ModHelper.SpawnItem("furnace_module_blast");
            if (blast != null) GraphUtils.TryAcceptAll(furnace, blast);
            else DiagSwitch.Warn(Plugin.LogTag + " furnace_module_blast spawn failed");

            // 2) 三个卡死的损坏模组，平摊 -60：-17 / -21 / -22（合计 -60，每个都不是整数十）
            //    三个都卡死（各自需要模组提取器才能卸下），TEMP 也压成各自份额，保证真的生效。
            int[] ruinedQualityShares = { -17, -21, -22 };
            foreach (var share in ruinedQualityShares)
            {
                var ruinedMod = ModHelper.SpawnItem("system_module_ruined");
                if (ruinedMod == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " system_module_ruined spawn failed");
                    continue;
                }
                GraphUtils.TryAcceptAll(furnace, ruinedMod);
                ModuleHelper.SetModuleStuck(ruinedMod);
                ApplyRuinedModuleQuality(ruinedMod, share, furnace);
            }

            // 3) 全部塞完后统一重算一次整机加成（避免单块重算被后面的重置冲掉）
            try
            {
                var anyRuined = GraphUtils.FindChildType<GameItem>(furnace,
                    i => i != null && i.identifier == "system_module_ruined");
                var modInv = anyRuined?.parentInventory;
                if (modInv != null)
                {
                    ModuleEffectHelper.ComputeAllModuleTempStat(modInv.childItems);
                    foreach (var m in modInv.childItems)
                    {
                        if (m == null || m.identifier != "system_module_ruined") continue;
                        int q = m.GetTagReadonly(ModuleHelper.BONUS_PERCENTAGE_QUALITY_INT).GetInt();
                        int qq = q;
                        m.ModifyTag(ModuleHelper.TEMP_PERCENTAGE_QUALITY_INT, state => state.Enable().SetInt(qq));
                    }
                    ModuleHelper.ComputeModuleEffect(modInv, anyRuined, furnace);
                    ModuleHelper.ApplyBasicModuleEffect(modInv, anyRuined, furnace);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 冶炼：重算整机加成失败 " + e.Message);
            }

            // 3) 说明书（熔炉自己的"系统说明"，原版 MachineFurnace.CreateNote()）
            try
            {
                var note = MachineFurnace.CreateNote();
                if (note != null)
                {
                    var tmp = GraphUtils.TryAcceptAll(furnace, note);
                    DiagSwitch.Log(Plugin.LogTag + " 冶炼：熔炉说明书已放入" + (note.parentInventory != null ? "" : "（未放入，槽位异常）"));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 冶炼：放说明书失败 " + e.Message);
            }

            // 4) 电池（energy_credit：100 电量，每次熔炼约 8，够用十几次）
            var battery = ModHelper.SpawnItem("energy_credit");
            if (battery != null)
            {
                GraphUtils.TryAcceptAll(furnace, battery);
                DiagSwitch.Log(Plugin.LogTag + " 冶炼：熔炉电池已放入"
                          + (battery.parentInventory != null ? "" : "（未放入，电池槽异常）"));
            }
            else DiagSwitch.Warn(Plugin.LogTag + " energy_credit spawn failed");

            Grant(furnace);

            // 放不进主物品栏就别留孤儿（§60：`MoveItemToInventory` 是 void，只有 parentInventory != null
            // 才算真放下）：销毁、**不置标记**，留给下一次（开门 / 重发）整份重来。
            if (furnace.parentInventory == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 冶炼：熔炉放不进主物品栏，本次作废（销毁孤儿，不置已发标记，稍后可重试）");
                try { furnace.Destroy(); } catch { }
                return;
            }

            // ③ 真到手了才置标记：此后心灵重编程器 / 雄星壮志 / 读档重跑都不会再造第二套。
            try { ModData.SetBool(SmeltingKitGrantedKey, true); } catch { }

            // 废金属优先塞进熔炉自己的进料窗（玩家 2026-11-11，Zakastra：
            // 「make the scrap metal spawn inside the furnace, the same way distributor goods
            //   spawn inside their module」——开局物品太多时柜台/后仓挤爆会吞掉东西）。
            // 熔炉放不下的部分才退回物品栏，绝不丢。
            if (SmeltingScrapCount > 0)
            {
                int placed = 0;
                for (int i = 0; i < SmeltingScrapCount; i++)
                {
                    var scrap = ModHelper.SpawnItem("scrap_metal");
                    if (scrap == null) break;
                    // TryAcceptAll 返回「没放进去的数量」：0 = 成功
                    if (GraphUtils.TryAcceptAll(furnace, scrap) == 0) { placed++; continue; }
                    try { scrap.Destroy(); } catch { }
                    break;
                }
                int rest = SmeltingScrapCount - placed;
                if (rest > 0) Grant("scrap_metal", rest);
                DiagSwitch.Log(Plugin.LogTag + " 冶炼：废金属 " + placed + " 块放进熔炉"
                          + (rest > 0 ? "，" + rest + " 块退回物品栏（熔炉放不下）" : ""));
            }
            else DiagSwitch.Warn(Plugin.LogTag + " 冶炼：废金属数量未定（SmeltingScrapCount=0），本次不发放");
        }

        /// <summary>
        /// 给一块卡死的损坏模组设定质量份额，并把 TEMP（真正生效的值）也压成同一个数，
        /// 然后重算整机加成。每块模块单独调用，最后再统一重算一次。
        /// </summary>
        private static void ApplyRuinedModuleQuality(GameItem module, int quality, GameItem furnace)
        {
            try
            {
                module.ModifyTag(ModuleHelper.BONUS_PERCENTAGE_QUALITY_INT, state => state.Enable().SetInt(quality));
                module.ModifyTag(ModuleHelper.TEMP_PERCENTAGE_QUALITY_INT, state => state.Enable().SetInt(quality));

                var moduleInv = module.parentInventory;
                if (moduleInv != null)
                {
                    ModuleHelper.ComputeModuleEffect(moduleInv, module, furnace);
                    ModuleHelper.ApplyBasicModuleEffect(moduleInv, module, furnace);
                }
                DiagSwitch.Log(Plugin.LogTag + " 冶炼：损坏模组质量 " + quality + "%（已卡死）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 冶炼：设置损坏模组质量失败 " + e.Message);
            }
        }

        /// <summary>储藏区是否已经发放（mod data，1 = 已发）。沿用旧键名：老存档里它已被置 1，避免重复发第二件。</summary>
        private const string SamplesDoneKey = "dsp_dist_samples_done";

        /// <summary>「额外设备：储藏区」用的物品 id（原版 10×10 那种，双击打开的窗口标题就是「储藏区」）。</summary>
        private const string StorageBayId = "storage_bay";

        /// <summary>
        /// 开局发「额外设备：储藏区」——只造一件储藏区放进主物品栏。
        ///
        /// 2026-12-18 owner：「专精自媒体不再提供四大供货商的解锁（啤酒、梦尘、粉针、矿石供货商）」。
        /// 以前这里还会把四家的免费样品（红魔鬼啤酒箱 / 6 支粉针 / 8 份梦尘 / 8 块铁矿石）装进箱子；
        /// 那批样品和「开局解锁四家厂家」是同一份 2026-12-09 旧稿，现随解锁一起去掉。
        /// 储藏区本身仍是「初始拥有」第 4 项，这里只负责把它发到手。
        ///
        /// 开局那一刻场景可能还没建好 → 没发成会在第一次开门时补发
        /// （Plugin.HandleShutterOpened 每次开门都会再调一次）。
        /// </summary>
        internal static void GrantDistributorStorageBay(string reason)
        {
            try
            {
                if (!ScenarioActive && !IsDistributorScenario()) return;
                int done;
                try { done = ModData.GetInt(SamplesDoneKey, 0); } catch { done = 0; }
                if (done == 1) return;

                var bay = DirectoryMaster.Item(StorageBayId);
                if (bay == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商：造不出储藏区（" + StorageBayId + "）");
                    return;
                }

                Grant(bay);          // 储藏区本身进主物品栏，和其它开局物品同一套
                if (bay.parentInventory == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商：储藏区放不进主物品栏，这次没发成（下次开门再试）");
                    try { bay.Destroy(); } catch { }   // 别留一件没有归属的箱子
                    return;
                }

                try { ModData.SetInt(SamplesDoneKey, 1); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 经销商：储藏区（" + StorageBayId + "）已放进主物品栏（" + reason + "）——双击就能打开");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商：发储藏区失败 " + e.Message); }
        }

        private static void Grant(string itemId, int count = 1)
        {
            for (int i = 0; i < count; i++) Grant(ModHelper.SpawnItem(itemId));
        }

        // 2026-11-29 冗余清查：GrantOptional() 已删（全仓库零调用）

        private static void Grant(GameItem item)
        {
            if (item == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " SpawnItem returned null");
                return;
            }
            ModHelper.MoveItemToInventory(item);
            if (item.parentInventory == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " starting item could not be placed: " + item.identifier);
            }
        }
    }
}


























