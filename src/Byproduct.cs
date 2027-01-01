using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 副产品（0 点，绿）：所有厂商在上门时还会随机携带和主营业务相似的物品。
    /// 不购买其额外物品不影响批发。
    ///
    /// 两类上门都覆盖（owner 明确要求「对订购上门卖东西和各个厂家二级的分红都有效」）：
    ///   ① 电话订购 / 稳定合作带来的送货员：StoreClientListSupplier.CreateCourrier*
    ///      它们把主商品通过 PlayerStore.AddDirectSellingItemToTable 摆上柜台
    ///      （brew=FullBeer、mining=common_ore、chemist=dream_dust、pharma=pink_injector）。
    ///   （owner 定稿：**股东分红不覆盖**，只有电话订购 / 稳定合作带来的送货员才有副产品。）
    ///
    /// 注入点选 PlayerStore.TryAddDirectSellingItemToTable(GameItem, …) ——
    /// 字符串重载最终也会汇到这一个（AddDirectSellingItemToTable(string) → TryAdd(string) → TryAdd(GameItem)），
    /// 所以两条路都能命中。用 `_granting` 防止我们自己的补货再次触发。
    ///
    /// 每次上门只带 1 件（大份订单会连摆 2 件主商品，这里按「客户端实例 + 当天」去重）。
    /// 送货员的额外件是「待售」的（未拥有，要花钱买）；分红那件按原版口径算已拥有（白送）。
    /// </summary>
    internal static class Byproduct
    {
        /// <summary>
        /// 副产标记（owner 2026-12-07）：只有「副业带来的那一次买卖」里的物品享受批发价。
        /// `Place` 在摆上柜台之前打上；`WholesaleSettlePatch` 只给带这个标记的件结算批发。
        ///
        /// ⚠ 这是**现行机制**，不是遗留数据 —— `CleanLegacyFeatures()` 里不要清它。
        /// 加它的原因：原版任何 `isOfferWholesale = true` 的客户（屠夫 wanted2、拾荒者、矿工…）
        /// 单件购买都会走 `BuyItem`，以前不区分是谁的货，于是他们自己的商品也被打折。
        /// </summary>
        internal const string ByproductGoodsTag = "DSP_BYPRODUCT_GOODS_TAG";

        // 供应商 key
        private const string Brewer = "brewer";
        private const string Chemist = "chemist";
        private const string Pharma = "pharma";
        private const string Miner = "miner";

        /// <summary>送货员 clientId → 供应商。</summary>
        private static readonly Dictionary<string, string> CourierSuppliers = new Dictionary<string, string>
        {
            { "courrierRedImp", Brewer },
            { "courrierRedImpFree", Brewer },
            { "courrierChem", Chemist },
            { "courrierChemFree", Chemist },
            { "courrierPharma", Pharma },
            { "courrierPharmaFree", Pharma },
            { "courrierMining", Miner },
            { "courrierMiningFree", Miner },
        };

        /// <summary>
        /// 各厂商的副产品池。
        ///   · 酒厂：阴光莓果酿（本体那条掺合成酵母的假酒路径）、空啤酒瓶、合成酵母（wine_yeast_red，违禁 1 级）
        ///   · 化学家：芬太片、氰化物药片（POISON/违禁 2）、无证噬菌体药片（违禁 2）、避孕药
        ///     ⚠ **不放** 普通化学品 / 管制化学品：owner 2026-11-14 更正「阿西什不该出手这两种化学用品，
        ///       因为他收这两个东西」—— 化学家的 `clientBuyingTagList` 里有 `CHEMICAL_SUPPLIES`
        ///       （StoreClientListSupplier.cs:181），这两件是「收购/收货」对象，不该再由他卖给我们。
        ///   · 药商：全部是非违禁医疗品 —— 常见医疗品 / 药膏 / 消毒酒精 / 嗅盐 /
        ///           普通绷带 / 止血绷带 / 外敷绷带 / 合法噬菌体药片 / 血袋 / 手术器械
        ///   · 采矿社：废金属 / 金属锭
        /// </summary>
        private const string CounterfeitWine = "__counterfeit_wine__";   // 需要走 WineHelper 现造，不能按 id 取
        private const string FullBeerCase = "__full_beer__";            // 整箱啤酒：PreBuiltItemHelper.FullBeer() 现造
        private const string BloomberryWine = "__bloomberry_wine__";    // 荧光莓果酿（正品酒）：WineHelper 现造

        private static readonly string[] BrewerPool =
        {
            BloomberryWine,   // 荧光莓果酿（正品，100）
            CounterfeitWine,  // 阴光莓果酿（假酒，44）
            "empty_beer_bottle", // 空啤酒瓶（5）
            "wine_yeast_red",    // 合成酵母（8，违禁）
            "wine_yeast",        // 普通酵母（10）
            FullBeerCase,        // 主业：八瓶装红魔鬼啤酒（145）
            "red_beer",          // 散装红魔鬼啤酒（18）
        };

        private static readonly string[] ChemistPool =
        {
            "fanta_pill", "zyanide_pill", "unlicensed_phagimycin_pill",
            "birth_control_pill",   // 避孕药（设计稿 v5 归化学家，原来错放在药商）
            "dream_dust",        // 主业：梦尘（18）
        };

        private static readonly string[] PharmaPool =
        {
            "common_medical",                                       // 医疗用品
            "bandage_item", "hemostatic_bandage_item", "topical_bandage_item",   // 绷带（三种）
            "phagimycin_pill",                                      // 噬菌体药片（合法）
            "blood_bag",                                            // 血袋
            "blue_blood_bag",                                       // 蓝血（250，奢侈品）
            "black_injector",                                       // 黑针（350，奢侈品）
            "surgery_tool",                                         // 手术器械（200）
            "pink_injector",                                        // 主业：粉色注射器（50）
        };

        private static readonly string[] MinerPool =
        {
            "scrap_metal", "metal_ingot",
            "flux_agent",        // 助熔剂（设计稿 v5 的采矿社货单）
            "common_ore",        // 主业：常见矿石（15）
        };

        /// <summary>
        /// owner 定稿（2026-11-11）：**不要出空啤酒瓶**，除非装了「粗桶劣酿」那个 mod。
        /// 那个 mod 的 id 不固定，所以按 id 里的关键词宽匹配（coarse / barrel / roughbrew）。
        /// </summary>
        private const string BottleId = "empty_beer_bottle";
        private static bool _brewModChecked;
        private static bool _brewModPresent;

        internal static bool CoarseBrewModPresent()
        {
            if (_brewModChecked) return _brewModPresent;
            _brewModChecked = true;
            try
            {
                // ⚠ 不能扫文件系统（读目录/读文件会被扫描器判「读取或写入此机任意位置的文件」，
                //    0.9.390 就是因为这个被拒绝激活）。改为找 Hydro Hooch 自己的类型 ——
                //    和 CompatHydroHooch 用的是同一套探测（`HydroHooch.Barrel`）。
                _brewModPresent = AccessTools.TypeByName(BarrelTypeName) != null;
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业："
                          + ( _brewModPresent
                              ? "检测到《Hydro Hooch 水培劣酒》，副产池保留空啤酒瓶"
                              : "没装《Hydro Hooch 水培劣酒》，副产池里不出空啤酒瓶"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：探测 Hydro Hooch 失败 " + e.Message);
            }
            return _brewModPresent;
        }

        private const string BarrelTypeName = "HydroHooch.Barrel";

        private static string[] WithoutBottle(string[] src)
        {
            var list = new List<string>();
            if (src != null)
            {
                foreach (var id in src)
                {
                    if (id == BottleId) continue;
                    list.Add(id);
                }
            }
            return list.ToArray();
        }

        private static string[] PoolOf(string supplier)
        {
            switch (supplier)
            {
                case Brewer: return CoarseBrewModPresent() ? BrewerPool : WithoutBottle(BrewerPool);
                case Chemist: return ChemistPool;
                case Pharma: return PharmaPool;
                case Miner: return MinerPool;
                default: return null;
            }
        }

        private static bool _granting;
        private static readonly HashSet<string> _served = new HashSet<string>();
        private static int _servedDay = -1;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkByproduct);

        private static int Today
        {
            get
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; }
                catch { return 0; }
            }
        }

        // ---------------------------------------------------------------- 预算制
        //
        // owner 定：副产品走「预算制」——每次上门给一份预算，在预算内随机装几件（**最多 5 件**），
        // 装不下的大件就不带。预算口径用**基础价值（unitValue）**，和界面上的「预估价值」同源。
        //
        // owner 2026-11-14 追加两条：
        //   ① 「同一件不能带两件 x → 就该可以」：允许重复抽同一个 id（见 CreateBatch）；
        //   ② 「化学家的药物质量不再出街头以下」：化学家的药片/梦尘纯度下限抬到**街头标准(60)**。
        //
        //   酒厂 60 / 化学家 60 / 药商 110 / 采矿 50
        //   × RNG(0.6 ~ 1.0)
        //   × 2（大份订单：主商品本来就摆两件）
        //   （股东二级/经销商身份不额外加预算，只在结算时享受 -35% 批发价）
        //
        // 于是：酒商一箱假酒(44)就吃掉大半预算；药商小额件能一次带 2~3 件；
        // 手术器械(200)只在「大份 + 高 roll」时够预算，普通上门不会出现。
        private const int MaxItemsPerVisit = 5;

        /// <summary>价值 ≥ 这个数的算「大件」（手术器械 200 / 蓝血 250 / 黑针 350），只有大份订单才可能带上。</summary>
        private const int LuxuryThreshold = 200;

        /// <summary>大份订单里大件「破例带上」的概率（%）。</summary>
        private const int LuxuryChancePercent = 25;

        /// <summary>
        /// 预算 = 订购档位 × 天数成长（有上限）。
        ///
        ///   单项预算(day) = min(上限, 起始 + 每天成长 × (dayCounter - 1))
        ///   本趟预算      = 单项预算 × (大份 ? 2 : 1)
        ///
        /// owner 反馈「预算低了，大件出不来」：所以给一条随天数上涨的曲线，并各自设上限，
        /// 让 200+ 的大件（手术器械 200 / 蓝血 250 / 黑针 350）到中后期真的能进预算。
        /// </summary>
        // 预算 = 该档**主货总价** × 天数系数（有上限）
        //
        // 主货总价（反编译 StoreClientListSupplier 核对的件数 × 单价）：
        //   红魔鬼酿酒厂  小份 1 箱（空箱1 + 8×红啤酒18 = 145）      大份 2 箱 = 290
        //   下城区化学家  小份 8×梦尘18 = 144                       大份 16× = 288
        //   上层区药商    小份 5×粉针50 = 250                       大份 10× = 500
        //   GP采矿合作社  小份 6×常见矿石15 = 90                     大份 12× = 180
        // 所以「小份档」的基数就是上面的小份总价，大份自动 ×2（和原版件数一致）。
        //
        // ⚠ 2026-12-31 玩家 Runsier：「副业供货商的货值几乎不涨，第 1 天 ~100c、第 50 天 ~110c、第 80 天没变化」；
        //   owner：「应该有点差别，我把数值和数量都拉大，做得明显一点」。
        //   旧口径：第 1 天 60%、每天 +5%、第 19 天封顶 150%（只涨 2.5 倍，且 19 天后完全不动）；
        //   且「预算」只决定**能装下什么**、不直接决定货值，随机抽到的几件常常远低于预算（第 50 天和第 1 天可能都是
        //   一两件便宜货 ⇒ 体感完全不涨）。
        //   0.9.1056 口径：第 1 天 70%，每天 +15%，第 21 天封顶到 370%（约 5.3 倍），件数 5 → 12。
        //   owner 2027-01-01：「不是，这个增长时间太短了」。
        //   0.9.1057 口径（拉长周期）：第 1 天 70%，每天 +4%，第 126 天封顶到 570%（约 8.1 倍）；
        //     第 1 / 30 / 50 / 80 / 100 天约为 70% / 186% / 266% / 386% / 466%，很久都还在涨。
        //   件数上限同步拉长：第 1 天 5 件，每 8 天 +1，第 89 天起最多 16 件。
        private const float StartFactor = 0.7f;
        private const float GrowthPerDay = 0.04f;
        private const float MaxFactor = 5.7f;

        /// <summary>随天数放宽的每趟件数上限：第 1 天 5 件，每 8 天 +1，最多 16 件（第 89 天封顶）。</summary>
        private static int MaxItemsAt(int day)
        {
            if (day < 1) day = 1;
            int n = 5 + (day - 1) / 8;
            if (n > 16) n = 16;
            return n;
        }

        /// <summary>
        /// 预算基数（= 主货小份总价向四家均值「稍微平均」之后的值，owner 要求数值靠拢一点）：
        ///   原始主货价：酒厂 145 / 化学家 144 / 药商 250 / 采矿 90（均值 157）
        ///   取「原值」与「均值」的中点并取整 → 150 / 150 / 205 / 125
        /// 这样四家的额外预算差距从 90~250 收到 125~205，但仍然保留「药商最高、采矿最低」的层次。
        /// </summary>
        private static int BaseTotalOf(string supplier)
        {
            switch (supplier)
            {
                case Brewer: return 150;
                case Chemist: return 150;
                case Pharma: return 205;
                case Miner: return 125;
                default: return 0;
            }
        }

        private static int BudgetOf(string supplier, bool bulk, int day)
        {
            int baseTotal = BaseTotalOf(supplier);
            if (baseTotal <= 0) return 0;
            if (day < 1) day = 1;

            float factor = StartFactor + GrowthPerDay * (day - 1);
            if (factor > MaxFactor) factor = MaxFactor;

            int budget = Mathf.RoundToInt(baseTotal * (bulk ? 2 : 1) * factor);
            budget = ApplyPhoneFrugalBoost(supplier, budget);
            return budget;
        }

        /// <summary>
        /// 「令人心疼的花费 / Painful Phone Bill」的 **预算 +25%** 也作用在副产品这一份预算上
        /// （owner 2026-11-14：「得会加成」）。
        ///
        /// 那条特质原本只挂 `StoreClient.SetBudget` / `SetClientBudget`（送货员自己能花多少钱），
        /// 而副产品预算是我们自己算的，跟它不搭界 —— 于是「电话上门服务预算 +25%」对副产不生效。
        /// 这里按同一条口径补上：
        ///   · 只对**电话叫来的送货员**生效（`PhoneFrugal.IsPhoneSummoned`：`courrier*`，
        ///     且排除 `courrierXxxFree` 免费样品）；
        ///   · 稳定合作（周二/周五自己上门）不是电话叫的 → 不加成；
        ///   · 向上取整，和它 `SetBudget` 那条一致。
        /// </summary>
        private static int ApplyPhoneFrugalBoost(string supplier, int budget)
        {
            if (budget <= 0) return budget;
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return budget;
                var blueprint = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                string courierId = blueprint?.identifier;
                if (!PhoneFrugal.IsPhoneSummoned(courierId)) return budget;

                int boosted = Mathf.CeilToInt(budget * 1.25f);
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：高昂话费 → " + supplier + " 副产预算 "
                          + budget + " → " + boosted + "（电话上门服务 +25%，向上取整）");
                return boosted;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：高昂话费预算加成失败 " + e.Message);
                return budget;
            }
        }

        /// <summary>按 id 造一件（阴光莓果酿要现造）。</summary>
        private static GameItem CreateOne(string id, bool minStreetGrade = false)
        {
            if (id == CounterfeitWine)
            {
                // 阴光莓果酿：本体「假酒」那条路径（掺合成酵母 → WINE_COUNTERFEIT_TAG → FinishCounterfeitWine）
                return WineHelper.CreateFinishedWineForDebug(3, counterfeit: true);
            }
            if (id == BloomberryWine)
            {
                // 荧光莓果酿：本体正常的成品酒。wineScore 决定品质档（1=桶酿 2=家酿 3~4=量产 5=珍藏 ≥6=琼浆玉液），
                // 这里随机 score 1~7，所以同一件「荧光莓果酿」会有不同稀有度。
                return WineHelper.CreateFinishedWineForDebug(UnityEngine.Random.Range(1, 8), counterfeit: false);
            }
            if (id == FullBeerCase)
            {
                // 主产品之一：整箱啤酒（空箱 + 8 瓶红啤酒）
                return PreBuiltItemHelper.FullBeer();
            }

            var item = DirectoryMaster.Item(id);

            RollQuality(item, minStreetGrade);
            return item;
        }

        /// <summary>池内物品的基础价值（unitValue），只在挑货/保底时用来算预算，不参与实际计价。</summary>
        private static readonly Dictionary<string, int> PoolValue = new Dictionary<string, int>
        {
            { CounterfeitWine, 44 }, { FullBeerCase, 145 }, { BloomberryWine, 100 }, { "wine_yeast", 10 },
            { "empty_beer_bottle", 5 }, { "wine_yeast_red", 8 },
            { "fanta_pill", 12 }, { "zyanide_pill", 33 }, { "unlicensed_phagimycin_pill", 5 },
            { "common_medical", 40 },
            { "bandage_item", 8 }, { "hemostatic_bandage_item", 16 }, { "topical_bandage_item", 16 },
            { "phagimycin_pill", 25 }, { "birth_control_pill", 15 }, { "blood_bag", 33 },
            { "blue_blood_bag", 250 }, { "black_injector", 350 }, { "surgery_tool", 200 },
            { "scrap_metal", 10 }, { "metal_ingot", 50 },
            { "red_beer", 18 },
            { "dream_dust", 18 }, { "pink_injector", 50 }, { "common_ore", 15 },
        };

        private static int ValueOf(string id)
        {
            if (PoolValue.TryGetValue(id, out var v)) return v;
            try
            {
                var probe = CreateOne(id);
                if (probe == null) return int.MaxValue;
                int value = (int)probe.unitValue;
                probe.Destroy();
                return value;
            }
            catch { return int.MaxValue; }
        }

        /// <summary>
        /// 按下预算造一批副产品：每次从池子里随机抽一件试装（装不下就不带），最多 3 件；
        /// 一件都装不下时保底带池里最便宜的那件（免得预算 roll 太低这次就没东西）。
        ///
        /// ⚠ 2026-11-14 owner：「同一件不能带两件 x → 就该可以」——
        /// 原先是「抽过的 id 从候选里删掉」，导致每类每趟只能出 1 件；化学家池子只有 5 个便宜 id
        /// （梦尘 18 / 芬太片 12 / 避孕药 15 / 氰化物药片 33 / 无证噬菌体药片 5），
        /// 于是 3 件组最高只能凑到 66（33+18+15），预算 90~450 根本花不完……
        /// 现在**允许重复抽同一个 id**（可以带 2 件、3 件梦尘），上限仍由
        /// 「预算 + 每趟件数」两条管。为防止预算不够时死循环，加了尝试次数上限。
        /// </summary>
        internal static List<GameItem> CreateBatch(string supplier, bool bulk, out int budget)
        {
            budget = 0;
            var result = new List<GameItem>();
            try
            {
                var pool = PoolOf(supplier);
                if (pool == null || pool.Length == 0) return result;

                budget = BudgetOf(supplier, bulk, Today);
                if (budget <= 0) return result;

                int spent = 0;
                bool luxuryUsed = false;
                int attempts = 0;
                int maxItems = MaxItemsAt(Today);
                // 2026-12-31：件数上限随天数放宽后，尝试次数也要跟上，否则抽不到足够的便宜件、预算花不完。
                int maxAttempts = System.Math.Max(40, pool.Length * 8);
                while (result.Count < maxItems && attempts < maxAttempts)
                {
                    attempts++;
                    int idx = RNG.GetRandomIntExculsive(0, pool.Length);
                    string id = pool[idx];

                    int value = ValueOf(id);
                    if (value == int.MaxValue) continue;

                    // 预算装不下就不带（不破预算）
                    if (spent + value > budget) continue;

                    // 装得下的大件（>= LuxuryThreshold）再过一道 25% 判定，每次上门最多 1 件
                    if (value >= LuxuryThreshold)
                    {
                        if (luxuryUsed) continue;
                        if (!RNG.Roll(LuxuryChancePercent)) continue;
                        luxuryUsed = true;
                    }

                    var item = CreateOne(id, supplier == Chemist);
                    if (item == null) continue;
                    result.Add(item);
                    spent += value;
                }

                // 保底：预算一件都装不下 → 带池里最便宜的那件
                if (result.Count == 0)
                {
                    string cheapestId = null;
                    int cheapest = int.MaxValue;
                    foreach (var id in pool)
                    {
                        int value = ValueOf(id);
                        if (value < cheapest) { cheapest = value; cheapestId = id; }
                    }
                    if (cheapestId != null)
                    {
                        var item = CreateOne(cheapestId, supplier == Chemist);
                        if (item != null) { result.Add(item); spent = cheapest; }
                    }
                }

                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 预算 " + budget + "（第 " + Today + " 天，" + (bulk ? "大份" : "小份")
                          + "），实际带走 " + result.Count + " 件 / 价值 " + spent
                          + (supplier == Chemist ? "（化学家纯度下限=街头标准）" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：按预算造货失败（" + supplier + "）" + e.Message);
            }
            return result;
        }

        /// <summary>
        /// 统一质量随机：本体里「有质量分级」的物品都洗一遍。
        ///   金属锭 —— 6 档纯度（INGOT_PURITY_*）
        ///   荧光莓果酿 —— 酒品分数（在 CreateOne 里用 wineScore 处理）
        /// 其余（药片、绷带、啤酒、梦尘、医疗用品、矿石）本体没有质量分级系统，无处可随机。
        ///
        /// ⚠ 注射器**不再洗**（玩家 2026-11-13「太阳」报：免疫宁注射器图标/描述不对）。
        /// 核对原版后确认：`CATEGORY_GENUINE_INJECTOR` 那套真伪/过期/失效系统是**免疫宁**
        /// （`large_purple_injector`）专用的 —— 原版只有 `PreBuiltItemHelper.CreateRandomInjector()`
        /// 会用它（StoreClientList.cs:1337 等），造出来的就是 large_purple_injector。
        /// 我们却把条件滚到 `pink_injector`（奥克西莫）/`black_injector`（黑针）上：
        /// 特性描述引用的是免疫宁的词条、图标也没有配套的 SetExpired/SetCounterfeit 改造，
        /// 于是玩家看到「一件奥克西莫注射器挂着免疫宁真伪的说明」= 图标/描述对不上。
        /// pink/black 注射器在本体里本来就没有质量系统，和药片一样「无处可随机」。
        /// </summary>
        private static void RollQuality(GameItem item, bool minStreetGrade = false)
        {
            if (item == null) return;
            try
            {
                if (item.identifier == "metal_ingot")
                {
                    RollIngotPurity(item);
                    return;
                }
                if (item.IsTag("CHEMICAL_PRODUCT_TAG"))
                {
                    // owner 2026-12-01：化学家的芬太片只出「街头标准」档（60-80），不再出近制药/制药级/实验室纯。
                    bool streetOnly = minStreetGrade && item.identifier == "fanta_pill";
                    RollChemicalPurity(item, minStreetGrade, streetOnly);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：质量随机失败 " + e.Message);
            }
        }

        /// <summary>
        /// 化学制品（梦尘、各类药片）的纯度随机 —— 本体这套分级是按「有效成分占比」算的：
        ///   ≥99 实验室纯 / ≥90 制药级 / ≥80 近制药 / ≥60 街头标准 / ≥45 掺兑级 / ≥30 垃圾级 / 其余 淀粉级
        /// 这里先按权重选一个纯度区间去重组成分，再调 ChemicalProductHelper.GradeProduct 重新判定，
        /// **保证数值纯度（CHEMICAL_PRODUCT_PURITY_TAG）与显示的质量标签完全对得上**。
        ///
        /// ⚠ owner 2026-11-14：「化学家的药物质量不再出街头以下」——
        /// 化学家（`supplier == Chemist`）走 `minStreetGrade = true`：把 <60 的三档（掺兑级 45-60 /
        /// 垃圾级 30-45 / 淀粉级 18-30）**整段剔掉**，只在 街头标准 60-80 / 近制药 80-90 /
        /// 制药级 90-99 / 实验室纯 99-100 里按原权重（30/20/12/3）抽。
        /// 其它厂家（药商等）照旧全档随机。
        /// </summary>
        private static readonly (int min, int max, int weight)[] ChemicalPurityBands =
        {
            (99, 100, 3),    // 实验室纯
            (90, 99, 12),    // 制药级
            (80, 90, 20),    // 近制药
            (60, 80, 30),    // 街头标准
            (45, 60, 20),    // 掺兑级
            (30, 45, 10),    // 垃圾级
            (18, 30, 5),     // 淀粉级
        };

        /// <summary>街头标准档的下界（纯度 60%）—— 化学家的药再差也不会低于这里。</summary>
        private const int StreetGradeFloor = 60;

        /// <param name="streetOnly">
        /// true = 只抽「街头标准」那一档（60-80），芬太片专用（owner 2026-12-01）。
        /// </param>
        private static void RollChemicalPurity(GameItem item, bool minStreetGrade = false, bool streetOnly = false)
        {
            if (streetOnly)
            {
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：芬太片限定街头标准（60-80）");
            }
            int total = 0;
            foreach (var b in ChemicalPurityBands)
            {
                if (streetOnly)
                {
                    if (b.min != StreetGradeFloor) continue;
                }
                else if (minStreetGrade && b.min < StreetGradeFloor) continue;
                total += b.weight;
            }
            if (total <= 0) total = 1;
            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (var band in ChemicalPurityBands)
            {
                if (streetOnly)
                {
                    if (band.min != StreetGradeFloor) continue;
                }
                else if (minStreetGrade && band.min < StreetGradeFloor) continue;
                acc += band.weight;
                if (roll >= acc) continue;

                string activeId = item.GetTagReadonly("ACTIVATE_INGREDIENT_TAG").GetString();
                int volume = ChemicalHelper.GetTotalVolume(item);
                if (volume <= 0 || string.IsNullOrEmpty(activeId)) return;

                ChemFinisherRecipe.SetCompositionByPurity(item, band.min, band.max, volume, activeId);
                ChemicalProductHelper.GradeProduct(item);
                return;
            }
        }

        /// <summary>金属锭纯度随机（越纯越少见）。</summary>
        private static readonly (string id, int weight)[] IngotPurities =
        {
            ("INGOT_PURITY_PERFECT", 5),
            ("INGOT_PURITY_VERY_HIGH", 10),
            ("INGOT_PURITY_HIGH", 20),
            ("INGOT_PURITY_FAIR", 35),
            ("INGOT_PURITY_LOW", 20),
            ("INGOT_PURITY_VERY_LOW", 10),
        };

        private static void RollIngotPurity(GameItem item)
        {
            try
            {
                int total = 0;
                foreach (var entry in IngotPurities) total += entry.weight;
                int roll = UnityEngine.Random.Range(0, total);
                int acc = 0;
                foreach (var entry in IngotPurities)
                {
                    acc += entry.weight;
                    if (roll < acc)
                    {
                        IngotPurityHelper.SetPurity(item, entry.id);
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：金属锭纯度设置失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 批发价：怎么算、为什么这么算
        //
        // 玩家投诉史（每一条都逼着改过一次，别再改回去）：
        //   ① 0.9.336「不购买所有的副产品，它就不会是批发价」—— 原版只有「接受批发」（全买）才打折；
        //   ② 0.9.370「买两箱啤酒的价格是比批发价要贵的」—— 买一部分时按原价，比全买贵；
        //   ③ 0.9.527 之后 LogYin 2026-11-15「选了厂商副业后会导致批发价不生效，拾荒者或别的普通人
        //      来卖东西的都是原价」。
        //
        // ②的解法当时是「把批发价直接烘进逐件价」（给物品打 `DSP_WHOLESALE_PCT_INT` 标记，
        // `GameItem.GetNegociatedValue` 后置降价 + `GetWholesalePrice` 后置把合计改成逐件之和）。
        // 这带来③：**逐件价已经是批发价了**，于是「总计」那一栏（原价合计）和「批发价」那一栏
        // 变成同一个数字 → 玩家看到的就是「批发价不生效、都是原价」。
        // 拾荒者（`StoreClientListSupplier.cs:586-589`：`isOfferWholesale = true`、`wholesaleDiscount = -15~-25`）
        // 和四家送货员（`StoreClientListSupplier.cs:23-24` 等）都会踩到，跟性格无关。
        // 日志实证（owner 0.9.527 实测）：`批发价合计 = 逐件批发价之和 320（原版会再乘一次折扣 → 269；已打标 9/9 件）`
        // —— 界面两栏都是 320，而原版那栏本该是「原价合计 381 / 批发价 320」。
        //
        // 现在（0.9.528 起）改成**显示交还原版、折扣落在结算**：
        //   · 逐件价、总计、批发价三栏全部交回原版算法（行=原价，批发价=原价合计×折扣）→ 折扣一目了然；
        //   · `PlayerStore.BuyItem` 里买「一部分」时，那一件的**结算价**也按批发价
        //     （原版只对「接受批发」整柜打折）→ ①②的承诺仍然成立，且不会双重折扣
        //     （`OnWholesaleClick` 走的是 `OnItemBought`，不经过 `BuyItem`）。
        // 结果：单买、买一部分、全买，三者的**实际付款**都是批发价，而界面上「批发价」那一栏
        // 一定比「总计」低，玩家不会再觉得天赋没生效。
        private const string WholesaleFeatureId = "dspByproductWholesale";   // 老存档遗留，读档时清掉
        private const string WholesalePctTagLegacy = "DSP_WHOLESALE_PCT_INT"; // 同上：旧版打在物品上的标记

        /// <summary>
        /// 这一场的批发折扣（**正数百分比**）；不是副业第二次上门返回 0。
        ///
        /// ⚠ 2026-12-14 owner 追加口径：「小股东升级会让原版的供货商的批发优惠变为 35%，
        ///   我们的厂商副业也要在有相应升级的时候比例变为这个」。
        ///   原版就是这么算的（反编译 `Dividend.cs:67-74` `ShareholderHelper.WholesaleDiscount`）：
        ///     `if (!NetworkUpgrade.IsUnlocked(shareholderId)) return baseDiscount;`
        ///     `return baseDiscount + (-15);`
        ///   也就是「股东升级解锁 → 再减 15 个点」，原版供货商基础 -20 ⇒ -35。
        ///   所以这里不再写死 20，而是**直接调原版那个函数**（`-WholesalePct` 作为 base），
        ///   比例天然与本体一致：没升级 -20%、有对应小股东 -35%。
        ///
        ///   「对应」= 本次供货商那一支：`brewer/miner/chemist/pharma` ↔ `*_SHAREHOLDER`
        ///   （映射见本文件 `CourierSuppliers`，与 `Dividend.cs:35-65` 的 dividends 表同源）。
        ///   客户 id 形如 `dsp_byproduct_visit_<supplier>`，前缀后那段就是供货商键。
        /// </summary>
        private static int CurrentWholesalePct()
        {
            try
            {
                if (!SecondVisitDeal()) return 0;
                int basePct = WholesalePct;                 // 20

                string supplier = DealSupplier();
                if (string.IsNullOrEmpty(supplier)) return basePct;

                string shareholder = supplier.ToUpperInvariant() + "_SHAREHOLDER";
                int discount;
                try
                {
                    // 原版函数：未解锁返回 baseDiscount，已解锁返回 baseDiscount + (-15)
                    discount = ShareholderHelper.WholesaleDiscount(shareholder, -basePct);
                }
                catch
                {
                    // 兜底（原版函数改名/不可用时）：自己按同一口径算
                    discount = NetworkUpgrade.IsUnlocked(shareholder) ? (-basePct - 15) : -basePct;
                }

                int pct = Mathf.Abs(discount);
                if (pct <= 0 || pct >= 100) return basePct;

                {
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：本场批发折扣 -" + pct + "%"
                              + "（供货商 " + supplier + "，股东升级 "
                              + shareholder + (NetworkUpgrade.IsUnlocked(shareholder) ? " 已解锁" : " 未解锁")
                              + "）");
                }
                return pct;
            }
            catch { return WholesalePct; }
        }


        /// <summary>本次副业供货商的键（`brewer/miner/chemist/pharma`），取不到返回 null。</summary>
        private static string DealSupplier()
        {
            try
            {
                var bpId = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()?.identifier;
                if (string.IsNullOrEmpty(bpId)) return null;
                if (!bpId.StartsWith(SecondVisitPrefix, StringComparison.Ordinal)) return null;
                string s = bpId.Substring(SecondVisitPrefix.Length);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
        }

        /// <summary>
        /// owner 定稿：「让厂商总能成交，而不是像原版一样一定要全买才成交。」
        ///
        /// ⚠ 第一版做错了：在 `OnItemBought` 里立刻 `CompleteBusiness()` —— 结果玩家买走第一件后
        /// 这笔生意就被标记完成，剩下的货反而买不了，玩家反馈（2026-11-11，可爱的星星雨）：
        /// 「如果不接收批发就买不了，这不变相变成捆绑销售了吗」。
        ///
        /// 现在改成：**买东西时只记账，等这位厂商离开时**（`DismissCurrentClient` 前缀）
        /// 如果他确实卖给我们过东西、而且还没成交，才替他标记成交。
        /// 这样单件买、买一部分、全买都能正常进行，走的时候也算成交。
        /// </summary>
        private static StoreClient _soldToUs;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnItemBought))]
        internal static class RememberSupplierSalePatch
        {
            private static void Postfix(GameItem gameItem)
            {
                if (!Active) return;
                try
                {
                    // ⚠ 2026-12-16 修回归：判据以前是 `client.isOfferWholesale`，但 owner 2026-12-14 定稿后
                    //   副业客户是 `isOfferWholesale = false`（「本客户没有批发这一个选项」，见
                    //   `CreateSecondVisitClient` 那段注释）⇒ 这个判据对**我们自己的人**恒为假，
                    //   于是「买走一部分也算成交」这条从来没再触发过（厂商离店时不补记成交）。
                    //   现在改成认「这位是不是我们的副业客户」：identifier 前缀 `dsp_byproduct_visit_`；
                    //   再保留 `isOfferWholesale` 作为**原版批发客户**（屠夫/拾荒者…）的兼容分支。
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null) return;
                    bool ours = SecondVisitDeal();
                    if (!ours && !client.isOfferWholesale) return;
                    _soldToUs = client;

                    // 「尾货」折扣只属于**交易区里的那一趟**：玩家把货买进自己口袋之后必须摘掉，
                    // 否则这件东西以后卖给谁都永远带着 -20%（玩家会当成「价格坏了」）。
                    // 原版 `BuyItem()`（单件买这条主路径）只清 `Event` 与香水特征，
                    // **不清** `TemporaryBuying`（`GameItem.RemoveFeatureRelatedToEvent` /
                    // `PlayerStore.BuyItem` 反编译核实）；只有 `BuyAllItemFromTable` / `AcceptBarter`
                    // 会调 `RemoveFeatureTemporaryBuying()`。所以这里补一刀，只摘我们自己的那个 id。
                    if (gameItem != null)
                    {
                        // 0.9.1058：容器内子件也挂着同一个特征（见 ApplyWholesaleRecursive），
                        // 必须连同子件一起摘 —— 只摘顶层那一件的话，整箱买走后子件上的 -20%
                        // 会一直留在玩家背包里（WillNever 2027-01-01 反馈）。
                        StripWholesaleDeep(gameItem);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class CloseDealOnLeavePatch
        {
            private static void Prefix()
            {
                if (!Active) return;
                try
                {
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null || !ReferenceEquals(client, _soldToUs)) return;
                    _soldToUs = null;
                    if (client.isBusinessComplete) return;
                    client.CompleteBusiness();
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：厂商离店时补记成交（买走一部分也算）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 厂商副业：离店补记成交失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 买「一部分」时也按批发价结算。
        ///
        /// 原版 `PlayerStore.BuyItem`（PlayerStore.cs:2656-2669）就三步：
        /// `num = (int)item.GetNegociatedValue()` → `OnItemBought(item, num)` → `playerCash -= num`。
        /// 所以只要在**进入 BuyItem 时**把「这一件正在结算」记下来，让 `GetNegociatedValue` 的后置
        /// 只对**这一件**打折，钱、成交额（`OnItemBought` 里的 `TrackBuyPrice` / `StoreReputation`）、
        /// 界面数字就全都是**折后价**，而且不用复制原版方法体（复制一旦和线上 DLL 有出入就是新 bug）。
        ///
        /// ⚠ 只认「正在结算」这一件：平板上的行/总计/批发价三栏照旧走原版口径，
        /// 否则又会回到「逐件价已经是批发价 → 两栏一样 → 玩家以为天赋没生效」（见上面的投诉史③）。
        /// </summary>
        // ---------------------------------------------------------------- 交易区口径（2026-12-14）

        /// <summary>
        /// 现在是不是「副业第二次上门」这位客户（批发价只对他生效）。
        /// </summary>
        private static bool SecondVisitDeal()
        {
            try
            {
                var bpId = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()?.identifier;
                return !string.IsNullOrEmpty(bpId)
                       && bpId.StartsWith(SecondVisitPrefix, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 「批发价」标签（ItemFeature，2026-12-14）

        /// <summary>
        /// 给交易区里的货挂**「批发价」标签**，价格由该特征修正 -20%。
        ///
        /// ⚠ 2026-12-14 owner 两条口径连起来是这个意思（先「没有批发这一个选项」，再
        ///   「没有批发价这个标签，但价格却降了 20%」）：**面板上要能看到『批发价』这行标签**，
        ///   价格随之 -20%。所以不能只偷偷改价格。
        ///
        /// 本项目的正确做法是 `ItemFeature`（同 摇摆 `DoubleMinded.cs:158-173`、
        ///   前助理 `FormerAssistant.cs:390-397`）：
        ///   · `SetPublicDisplay/SetActualDisplay` → 面板上那行标签文字；
        ///   · `SetPreExposedValueMod` + `SetValueModifier` **双设** -20%
        ///     （只设前者会在「暴露」之后悄悄变回原价，千千静听踩过）；
        ///   · `item.AddItemFeature(feature)` 挂上去。
        /// 价格由特征自己算，显示价与结算价同源（`BuyItem` 取的就是 `GetNegociatedValue`）。
        /// </summary>
        internal const int WholesalePct = 20;

        /// <summary>「批发价」特征的 id（移除/判重都用它）。</summary>
        internal const string FeatureWholesale = "dspByproductWholesalePrice";

        /// <summary>「尾货」特征挂过日志的物品（按 hash 去重）。</summary>
        private static readonly HashSet<int> _loggedFeature =
            new HashSet<int>();

        /// <summary>
        /// 2026-12-31 玩家 Behold the Robes：装在容器里的货（Dr Jojo's Containers 等 mod 把商品塞进箱子/盒子里）
        /// 没有批发价。根因：`ApplyWholesaleFeature` 只给最外层那一件挂「尾货」特征，
        /// 而原版 `GetInheritableClientMarketMod()`（GameItem.cs:2044-2055）只在父件**自己**带
        /// Market 阶段特征时，才把 `GetCurrentValue` 的 `extraMarketMod` 传给子件 ——
        /// 但 `GetNegociatedValue()`（:1863）**根本不继承**父件的 market 修正，只累加本件的特征。
        /// 所以容器一裹，里面每一件的 `GetNegociatedValue` 都是原价。
        /// 修法：递归给容器里**每一件**都挂同一个「尾货」特征（`FindAllChildItems`），
        /// 这样无论买家买的是整箱还是从箱里单拿一件，都读到 -pct。
        /// </summary>
        private static void ApplyWholesaleRecursive(GameItem item)
        {
            if (item == null) return;
            List<GameItem> kids = null;
            try { kids = item.FindAllChildItems(); } catch { kids = null; }
            if (kids != null && kids.Count > 0)
            {
                // 容器：只给**里面每一件**挂，不给容器自己挂。
                // 原因（反编译 GameItem.cs:2044-2055 / 1895-1929）：父件自己的 Market 特征会经
                // `GetInheritableClientMarketMod()` 作为 extraMarketMod 传给子件 —— 父子都挂就 -40%。
                // 只挂子件：整箱买时子件各 -pct 一次；单拿一件出来卖时它自己也带 -pct。两不误。
                try { item.RemoveItemFeatureByID(FeatureWholesale); } catch { }
                for (int i = 0; i < kids.Count; i++)
                {
                    if (kids[i] == null) continue;
                    ApplyWholesaleFeature(kids[i]);
                }
            }
            else
            {
                ApplyWholesaleFeature(item);
            }
        }

        /// <summary>
        /// 把一件物品**连同容器里的所有子件**上的「尾货」特征摘干净（0.9.1058）。
        ///
        /// 0.9.1056 起容器内每件商品也挂同一个特征（见 ApplyWholesaleRecursive），但原版
        /// `PlayerStore.OnItemBought` 只对买走的那一件调 `RemoveFeatureTemporaryBuying()`；
        /// 我们的买入清理以前也只摘了顶层那一件。整箱买走后，子件上的 -20% 就一直留在
        /// 玩家背包里（WillNever 2027-01-01：「container contents … permanently discounted
        /// even in your inventory」）。所以买入清理必须递归到子件。
        /// </summary>
        internal static void StripWholesaleDeep(GameItem item)
        {
            if (item == null) return;
            try { item.RemoveItemFeatureByID(FeatureWholesale); } catch { }
            try
            {
                var kids = item.FindAllChildItems();
                if (kids == null) return;
                for (int i = 0; i < kids.Count; i++)
                {
                    if (kids[i] == null) continue;
                    try { kids[i].RemoveItemFeatureByID(FeatureWholesale); } catch { }
                }
            }
            catch { }
        }

        /// <summary>给一件交易区里的货挂「批发价」标签 + 价格修正（幂等，比例随股东升级变化）。</summary>
        internal static void ApplyWholesaleFeature(GameItem item)
        {
            if (item == null) return;
            try
            {
                item.RemoveItemFeatureByID(FeatureWholesale);

                // 比例：没小股东升级 -20%；对应股东升级解锁后 -35%（与原版 WholesaleDiscount 一致）
                int pct = CurrentWholesalePct();
                if (pct <= 0 || pct >= 100) pct = WholesalePct;

                var feature = new ItemFeature(ItemFeature.FeatureType.TemporaryBuying);
                feature.identifier = FeatureWholesale;
                feature.category = FeatureWholesale;
                feature.valueStage = ItemFeature.ValueStage.Market;

                // 标签文字：owner 2026-12-14 定稿「写尾货，不需要写比例」。
                string display = null;
                try { display = Txt.Get("dsp_byproduct_tail_goods"); } catch { }
                if (string.IsNullOrEmpty(display) || display == "dsp_byproduct_tail_goods")
                {
                    display = "尾货";
                }
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;

                // ⚠ 双设（千千静听教训：只设 preExposed，暴露后只读 valueModifier → 悄悄变回原价）
                feature.SetPreExposedValueMod(-pct);
                feature.SetValueModifier(-pct);

                item.AddItemFeature(feature);

                if (_loggedFeature.Add(item.GetHashCode()))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：交易区物品挂上「批发价」标签 -" + pct
                              + "%：" + (item.identifier ?? "?") + "（显示：" + display + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：挂批发价标签失败（"
                                 + (item != null ? item.identifier : "?") + "）" + e.Message);
            }
        }

        /// <summary>
        /// 把场上所有物品上的「尾货」批发价特征摘干净（特质被摘除时用；不看 Active）。
        /// </summary>
        internal static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int scanned = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureWholesale);
                        scanned++;
                        // 容器内子件也挂了同一个特征（见 ApplyWholesaleRecursive），一起摘
                        try
                        {
                            var kids = item.FindAllChildItems();
                            if (kids != null)
                            {
                                for (int k = 0; k < kids.Count; k++)
                                {
                                    if (kids[k] == null) continue;
                                    kids[k].RemoveItemFeatureByID(FeatureWholesale);
                                }
                            }
                        }
                        catch { }
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的批发价特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：摘除场上批发价特征失败 " + e.Message);
            }
        }

        /// <summary>
        /// 老存档清理：旧版（≤0.9.527）会往物品上挂「批发价」特性 / 打 `DSP_WHOLESALE_PCT_INT` 标记，
        /// 现在这两样都不再参与定价了，但留着是脏数据 → 读档时统一清掉，免得以后有人误读。
        /// </summary>
        internal static void CleanLegacyFeatures()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    try
                    {
                        bool dirty = false;
                        if (item.FindItemFeatureByID(WholesaleFeatureId) != null)
                        {
                            item.RemoveItemFeatureByID(WholesaleFeatureId);
                            dirty = true;
                        }
                        if (item.IsTag(WholesalePctTagLegacy))
                        {
                            item.DisableTag(WholesalePctTagLegacy);
                            dirty = true;
                        }
                        // ⚠ `ByproductGoodsTag` 是现行机制，不是遗留数据 —— 这里**不要**清它。
                        if (dirty) n++;
                    }
                    catch { }
                }
                if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 厂商副业：清掉 " + n + " 件旧版批发价残留（特性/标记）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：清理旧标签失败 " + e.Message);
            }
        }

        /// <summary>
        /// 读档清理（0.9.1058）：0.9.1056/0.9.1057 整箱买走的容器子件上残留了「尾货」特征，
        /// 已进玩家背包/仓库的货会永久 -20%。这里把**已归玩家所有**的物品（含容器子件）上的
        /// 特征摘掉；还在柜台上待售的非自有货保留（它们还在这场交易里）。
        /// 不看 Active：即使特质已被摘掉，旧存档里的残留也该清。
        /// </summary>
        internal static void CleanStuckWholesale(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int n = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        if (item.FindItemFeatureByID(FeatureWholesale) == null) continue;
                        if (!GeneralHelper.IsItemEffectivelyOwned(item)) continue;
                        item.RemoveItemFeatureByID(FeatureWholesale);
                        n++;
                    }
                    catch { }
                }
                if (n > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：[" + reason + "] 摘掉 "
                              + n + " 件已拥有物品上残留的批发价特征");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：清理残留批发价特征失败 " + e.Message);
            }
        }

        /// <summary>按预算把这一趟的副产品摆到柜台上。</summary>
        internal static void Grant(string supplier, bool owned, string reason, bool bulk)
        {
            if (!Active || string.IsNullOrEmpty(supplier)) return;
            if (_granting) return;

            // 货这次真的给出去了（无论走第二次上门、搭车补送、还是排队失败退回），
            // 「还有一趟待补上门」的标记就可以作废了。
            ClearPending(supplier);

            var store = PlayerStore.Instance;
            if (store == null) return;

            int budget;
            var items = CreateBatch(supplier, bulk, out budget);
            if (items == null || items.Count == 0)
            {
                // ⚠ 2026-12-14 玩家：「话费矿石供应商 18 个矿有概率第 2 批货不来」。
                //   这里是「整个第二趟一件货都没造出来」的唯一出口 —— 以前**静默 return**，
                //   玩家只看到「人来了/或者人没来但没货」，日志里一点线索都没有。
                //   现在至少留下真警告（不走诊断开关），能直接区分是「预算/池子抽不出货」
                //   还是「货造出来了但摆不下」。
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：" + supplier + " 这一趟一件货都没造出来"
                                 + "（预算 " + budget + "，" + (bulk ? "大份" : "小份") + "，" + reason
                                 + "）—— 本次不给货");
                return;
            }

            try
            {
                _granting = true;
                // 诊断（玩家 2026-11-12 反馈「梦尘一半被换成别的药」）：把摆货前后柜台上各有多少件、
                // 以及其中梦尘有多少件打出来 —— 这样下次一看日志就知道是我们挤掉了主货，还是本来就没少。
                int beforeCount = CounterCount();
                int beforeDust = CounterCountOf(DreamDustId);
                foreach (var item in items)
                {
                    if (item == null) continue;
                    // 不在这里定价：待售货的批发价在「玩家买它的那一刻」由 `WholesaleSettlePatch` 结算，
                    // 界面照旧显示原价（见上面「批发价：怎么算、为什么这么算」）。
                    Place(item, owned);
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 带来 " + item.identifier
                              + "（价值 " + item.unitValue + "，" + (owned ? "已拥有" : "待售")
                              + "，" + reason + "）");
                }
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：柜台上货 " + beforeCount + " → " + CounterCount()
                          + " 件；其中 " + DreamDustId + " " + beforeDust + " → " + CounterCountOf(DreamDustId)
                          + " 件（我们新增 " + items.Count + " 件，没动过供货商自己的货）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：摆货失败 " + e.Message);
            }
            finally
            {
                _granting = false;
            }
        }

        /// <summary>诊断用：柜台上有多少件货。</summary>
        private const string DreamDustId = "dream_dust";

        private static int CounterCount()
        {
            try
            {
                var front = EmporiumEntry.Instance?.frontInvinvElement;
                return front == null ? -1 : front.childItems.Count;
            }
            catch { return -1; }
        }

        private static int CounterCountOf(string identifier)
        {
            try
            {
                var front = EmporiumEntry.Instance?.frontInvinvElement;
                if (front == null) return -1;
                int n = 0;
                foreach (var it in front.childItems)
                {
                    if (it != null && it.identifier == identifier) n++;
                }
                return n;
            }
            catch { return -1; }
        }

        /// <summary>
        /// 摆一件副产品：**只上柜台**（owner 2026-11-12：柜台放得下，不需要后仓那条路了）。
        ///
        /// 玩家反馈（2026-11-12，长者夸我跑得快)：「厂商副业能不能不替换供货商本来带的东西，直接加在货物后」。
        /// 我们的代码从来没有删过、改过供货商的东西（只在自己的 Postfix 里 append），
        /// 但有一处会让**原版自己**把供货商的货丢掉：`PlayerStore.TryAddDirectSellingItemToTable(string)`
        /// （`PlayerStore.cs:2532-2536`）在柜台 `CanTakeAnything()==false` 时直接
        /// `GraphUtils.ReportUnplaced(identifier, 1, "front counter full, offer skipped")` 并 return ——
        /// 货是**一件一件**摆的（`courrierChem` 的 `SetEndAction` 里 `for 8/16`），
        /// 插进去的几件只要把柜台顶满，后面还没摆的梦尘就会被静默跳过。
        /// 现在第二次上门是**单独一趟、只带副产品**（不再和原版主货抢），所以不需要延后一帧。
        ///
        /// ⚠ 2026-12-14 修正：以前这里写「再也不要往后仓摆待售货」，是因为旧实现把后仓的
        ///   非自有货也算进了「批发价」那一栏（导致批发价虚高）。现在价格只由每件货自己的
        ///   「尾货」特征负责，后仓不再污染价格 —— 所以**前台放不下时可以退后仓**，
        ///   不再把货直接销毁（那正是玩家看到「供货商空手而来」的原因）。
        /// </summary>
        private static void Place(GameItem item, bool owned)
        {
            if (item == null) return;
            // 来源标记：只用来标识「这是副业带来的货」，不再参与打折判定
            try { item.ModifyTag(ByproductGoodsTag, delegate(TagState s) { s.Enable(); }); } catch { }

            var store = PlayerStore.Instance;
            if (store == null) return;
            try
            {
                // ⚠ 2026-12-14 定案（修「拖到交易区只读到其中一件」）：
                //   待售货必须摆进**后仓**（`backInvinvElement`），这是逐件能买到的唯一前提。
                //   反编译链条：
                //     · `NegociationUIManager.ResolveMode`：`case ClientIntent.SELL: return Mode.Selling;`
                //       （无条件，不看别的字段）；
                //     · `Mode.Selling` 的逐件行来自 `GetNonOwnedBackInvItems()`
                //       → `EmporiumEntry.GetBackInvItems()` = `backInvinvElement.childItems`，
                //       再过滤 `!IsItemOwned`；
                //     · 而原版送货员把货摆到**前台**（`StoreClientListSupplier.cs:30-283` 全是
                //       `AddDirectSellingItemToTable(...)` → `frontInvinvElement`）。
                //   ⇒ 原版这类客户**本来就没有逐件行**：前台货不在 Selling 列表里，
                //     只有「接受批发」走 `GetAllNonOwnedItem()`（前+后）能整柜成交 ——
                //     这正是历史投诉「不购买所有的副产品，它就不会是批发价」的机制。
                //   所以我们要「交易区里每件都能单独买、都带尾货标签」，货就得进后仓。
                //   （owner 2026-12-14 已确认口径：所有在交易中的都有批发价标签 + 本客户没有「批发」选项，
                //     后者由 `isOfferWholesale = false` 实现，与后仓摆放是互补的两件事。）
                if (!owned)
                {
                    var back = EmporiumEntry.Instance?.backInvinvElement;
                    if (back != null && back.CanTakeAnything())
                    {
                        store.AddDirectToWeightedTable(item, isOwend: false);
                        bool okBack = false;
                        try { okBack = item.parentInventory != null; } catch { }
                        if (okBack)
                        {
                            ApplyWholesaleRecursive(item);     // 挂「尾货」标签 + 折扣（含容器内子件）
                            LogCounterState(item, owned);
                            return;
                        }
                    }

                    // 后仓满 → 退前台（至少还能整柜成交，不至于空手）
                    var front = EmporiumEntry.Instance?.frontInvinvElement;
                    if (front != null && front.CanTakeAnything()
                        && store.TryAddDirectSellingItemToTable(item, isOwend: false))
                    {
                        bool okFront = false;
                        try { okFront = item.parentInventory != null; } catch { }
                        if (okFront)
                        {
                            ApplyWholesaleRecursive(item);
                            LogCounterState(item, owned);
                            DiagSwitch.Log(Plugin.LogTag + " 厂商副业：后仓满 → " + item.identifier + " 改放前台");
                            return;
                        }
                    }

                    DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：后仓与前台都放不下，这件没摆上（"
                                     + (item != null ? item.identifier : "?") + "）");
                    try { if (item != null) item.Destroy(); } catch { }
                    return;
                }

                // 已拥有的货：进玩家物品栏（不占柜台、也不进后仓）
                bool moved = false;
                try { ModHelper.MoveItemToInventory(item); moved = item != null && item.parentInventory != null; }
                catch { moved = false; }
                if (!moved) { try { if (item != null) item.Destroy(); } catch { } }
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：自有副产品" + (moved ? "改放物品栏 " : "没放下，已回收 ")
                          + (item != null ? item.identifier : "?"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：摆货失败（" + (item != null ? item.identifier : "?") + "）" + e.Message);
            }
        }

        /// <summary>摆完一件后数一遍：柜台 / 后仓各有多少「非自有」货（诊断批发价虚高用）。</summary>
        private static void LogCounterState(GameItem item, bool owned)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int frontNonOwned = 0, backNonOwned = 0;
                foreach (var it in entry.frontInvinvElement.childItems) if (it != null && !GeneralHelper.IsItemOwned(it)) frontNonOwned++;
                foreach (var it in entry.backInvinvElement.childItems) if (it != null && !GeneralHelper.IsItemOwned(it)) backNonOwned++;
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：摆上 " + (item != null ? item.identifier : "?")
                          + "（" + (owned ? "已拥有" : "待售") + "）；柜台非自有 " + frontNonOwned
                          + " 件 / 后仓非自有 " + backNonOwned + " 件（后者也会被算进批发价）");
            }
            catch { }
        }

        // 「搭话费的补送那趟」：等那趟人**到场**时再摆（不是等送客）。
        //
        // 为什么不能用延后一帧：owner 2026-11-12 指出「没有主货了，不用防」——
        // 现在的第二次上门只带副产品，不存在「原版还在摆主货、我们抢格子」这件事。
        // 而延后一帧反而有害：`DismissCurrentClient` 是「currentClientInstance = null →
        // RemoveNotOwnedItemFromTable()」先置空再统一销毁非自有货，延后摆的东西会逃过清理，
        // 变成没人管的幽灵待售货，被 `GetAllNonOwnedItem()` 算进「批发价」→ 玩家看到批发价虚高。
        // 所以：要在客户**在场**的时候摆。补送那趟是原版送货员（对话由原版控制），
        // 我们的补货就挂在 `PlayerStore.GetNextClient()` 的 Postfix —— 那正是「客户走到柜台前」的那一刻。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class ArrivedWithRideAlongPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                if (!Active || string.IsNullOrEmpty(_rideAlongSupplier)) return;
                try
                {
                    var cur = __instance != null ? __instance.currentClientInstance : null;
                    var bp = cur != null ? cur.GetClientBlueprint() : null;
                    if (bp == null) return;
                    // 只在这位厂商真的站到柜台前时才摆：既不能被别的客户触发，
                    // 也不能被**别家**厂商的那趟送货触发（否则会把 A 家的副产摆到 B 家头上）
                    if (!CourierSuppliers.TryGetValue(bp.identifier, out var arriving)) return;
                    if (arriving != _rideAlongSupplier)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 厂商副业：到场的是 " + arriving + "，等的是 "
                                  + _rideAlongSupplier + "，这趟不搭车");
                        return;
                    }

                    string supplier = _rideAlongSupplier;
                    _rideAlongSupplier = null;
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 到场（" + bp.identifier
                              + "），副产搭这一趟摆上柜台");
                    Grant(supplier, owned: false, reason: "搭话费机制的补送趟", bulk: false);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 厂商副业：搭车摆货失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ① 送货员上门

        /// <summary>
        /// 送货车「空手而来」的护栏（2026-12-14 玩家「红魔鬼有时不带任何东西来」）。
        ///
        /// 根因（反编译核实）：`PlayerStore.TryAddDirectSellingItemToTable(string, …)` 一进门就有
        ///   `if (!frontInvinvElement.CanTakeAnything()) { ReportUnplaced(...); return false; }`
        ///   （`PlayerStore.cs:2530-2537`）—— **前台柜台满了就直接返回 false，物品压根不创建**。
        ///   送货员的货正是走这个重载，所以柜台一被占满，红魔鬼就会**空手出现**。
        ///   而「随叫随到」允许连着叫多位送货员，柜台被上一位的货占着的概率大增，于是表现为「有时」。
        ///
        /// 护栏做法：前台确实满了时，**改放到后仓**（`backInvinvElement`）并置为非自有，
        ///   然后跳过原版（返回 false 但结果给 true）。放后仓是安全的，理由有两条：
        ///   · 谈判面板「Selling」本来就只读后仓：`NegociationUIManager.GetNonOwnedBackInvItems()`
        ///     → `EmporiumEntry.GetBackInvItems()` 且过滤 `!IsItemOwned`，所以货照样能摆上桌卖；
///   · 价格口径由货上的「尾货」特征负责（`ApplyWholesaleFeature`），与货在哪一侧无关，
///     所以退到后仓也不会丢折扣。
        /// 后仓也放不下时才交回原版（那时是真的没地方了）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryAddDirectSellingItemToTable),
            new[] { typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class SupplierOverflowPatch
        {
            private static bool Prefix(string identifier, bool isOwend, ref bool __result)
            {
                if (!Active || isOwend) return true;
                if (string.IsNullOrEmpty(identifier)) return true;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    var front = entry != null ? entry.frontInvinvElement : null;
                    if (front != null && front.CanTakeAnything()) return true;   // 前台还有位置 → 走原版

                    var back = entry != null ? entry.backInvinvElement : null;
                    if (back == null) return true;

                    var item = DirectoryMaster.Item(identifier);
                    if (item == null) return true;

                    try { GeneralHelper.SetItemOwned(item, false); } catch { }
                    try { GraphUtils.TryAcceptAll(back, item); } catch { }

                    bool placed = false;
                    try { placed = item.parentInventory != null; } catch { }
                    if (!placed)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：前台与后仓都满了，" + identifier + " 无处可放（交回原版）");
                        return true;
                    }

                    __result = true;
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：前台满 → " + identifier
                              + " 改放后仓（避免送货员空手而来）");
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), "TryAddDirectSellingItemToTable",
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class CourierPatch
        {
            private static void Postfix(GameItem gameItem)
            {
                if (!Active || _granting || gameItem == null) return;

                try
                {
                    // ⚠ 以前这里会给摆上柜台的货打「批发标记」来提前降价 —— 0.9.528 起不再打标记：
                    //   逐件价保持原版，折扣改在**结算**时算（`WholesaleSettlePatch`）。
                    //   否则「总计」和「批发价」两栏会变成同一个数，玩家以为天赋没生效（投诉史③）。

                    // 厂商副业：快递员上门时，顺手把这一趟的副产品也摆出来
                    var instance = PlayerStore.Instance?.currentClientInstance;
                    if (instance == null) return;
                    var blueprint = instance.GetClientBlueprint();
                    var id = blueprint?.identifier;
                    if (string.IsNullOrEmpty(id)) return;
                    if (!CourierSuppliers.TryGetValue(id, out var supplier)) return;

                    // 每个送货员每次上门只带 1 件（大份会连摆 2 件主商品）
                    int day = Today;
                    if (day != _servedDay) { _served.Clear(); _servedDay = day; }
                    string key = day + "#" + id + "#" + instance.GetHashCode();
                    if (!_served.Add(key)) return;

                    // ② 厂商副业（owner 2026-11-12 定稿）：「交易后会携带和主营业务相似的物品**再来一次**」。
                    //    所以这一趟**不摆**额外货，只记下「这位厂商今天来过了」；
                    //    等他这笔生意成交、离开柜台时（`SecondVisitPatch`）再排一次专门的送货上门。
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 上门（" + id
                              + "），副产品等这笔交易结束后再单独来一趟");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 厂商副业：送货员分支失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 交易之后的「第二次上门」
        //
        // owner 2026-11-12 文案定稿：「所有厂商在交易后会携带和主营业务相似的物品再来一次。」
        //   · 触发 = 这位厂商**成交/离开柜台**（`PlayerStore.DismissCurrentClient` 的 Prefix），不是到场就摆；
        //   · 每家每天最多一次（`_secondVisitDone`，按天清空）；
        //   · 身份（displayName / spriteName / 阵营 / 批发折扣）直接从刚走的这位**原样复制**，
        //     不写死任何厂商的贴图或名字；
        //   · 排到**队尾**（`AddClient`）：他刚走，不能立刻插队顶掉已经在排的人；
        //   · 排不进去就退回老做法（延后一帧当场摆货），保证天赋不会因为排队失败而白给。
        private static readonly HashSet<string> _secondVisitDone = new HashSet<string>();
        private static int _secondVisitDay = -1;

        /// <summary>
        /// 读档复位：清掉内存里的「今天已安排过第二次上门」等状态。
        /// 同进程读档不会重建进程，这些静态集合还留着读档前那天的记录 → 读档后同一天里
        /// 某些供应商（尤其每天来得最勤的啤酒厂）会被误判成「今天已安排过」而跳过
        /// （玩家太阳 2026-11-21 报「不重开游戏读档时，厂商副业不对啤酒厂生效」）。
        /// </summary>
        internal static void ResetSession()
        {
            try { _secondVisitDone.Clear(); } catch { }
            _secondVisitDay = -1;
            try { _served.Clear(); } catch { }
            _servedDay = -1;
            _soldToUs = null;
        }

        /// <summary>「矿2 那一天让路给话费补送」用的搭车标记：哪个厂商的副产品要搭下一趟补送。</summary>
        private static string _rideAlongSupplier;
        private static int _rideAlongDay = -1;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class SecondVisitPatch
        {
            private static void Prefix(PlayerStore __instance)
            {
                if (!Active) return;
                try
                {
                    var cur = __instance != null ? __instance.currentClientInstance : null;
                    if (cur == null) return;
                    var bp = cur.GetClientBlueprint();
                    if (bp == null) return;
                    if (!CourierSuppliers.TryGetValue(bp.identifier, out var supplier)) return;

                    // 「交易后」才算：成交过（`isBusinessComplete`）或者真的从我们这儿买走过东西（`_soldToUs`）。
                    bool traded = bp.isBusinessComplete || ReferenceEquals(bp, _soldToUs);
                    if (!traded)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 这趟没成交，不安排第二次上门");
                        return;
                    }

                    // ⚠ owner 2026-11-12：「矿2 的时候，令人心疼的话费的二次来访**优先于**厂商副业」
                    //   也就是这天矿业的补送那趟已经在排队 → 我们不再另开一趟，改搭那趟顺带摆。
                    int today = Today;
                    if (_rideAlongDay != today) { _rideAlongDay = today; _rideAlongSupplier = null; }

                    if (PhoneFrugal.FollowUpPending(bp.identifier))
                    {
                        // 记下「这位厂商的副产品要搭下一趟补送」，并把今天的第二次上门名额用掉，
                        // 免得补送那趟送客时又排一趟（`ArrivedWithRideAlongPatch` 会在人到场时摆货）
                        _rideAlongSupplier = supplier;
                        if (today != _secondVisitDay) { _secondVisitDone.Clear(); _secondVisitDay = today; }
                        _secondVisitDone.Add(supplier);
                        DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier
                                  + " 今天还有一趟话费补送，副产让路、搭那趟，不再单独来一趟");
                        return;
                    }

                    ScheduleSecondVisit(supplier, bp);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 厂商副业：安排第二次上门失败 " + e.Message);
                }
            }
        }

        private static void ScheduleSecondVisit(string supplier, StoreClient src)
        {
            int day = Today;
            if (day != _secondVisitDay) { _secondVisitDone.Clear(); _secondVisitDay = day; }

            if (!_secondVisitDone.Add(supplier))
            {
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 今天已经安排过第二次上门了");
                return;
            }

            StoreClient client = null;
            try { client = CreateSecondVisitClient(supplier, src); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 厂商副业：造第二次上门失败 " + e.Message); }

            bool queued = false;
            try
            {
                var mgr = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientManager : null;
                if (mgr != null && client != null)
                {
                    mgr.AddClient(client);
                    // 复查：`AddClient` 有几条静默失败分支（通缉/黑名单/流行文化）
                    var stack = mgr.GetClientStack();
                    queued = stack != null && stack.Contains(client);
                    if (!queued) { stack?.Insert(0, client); queued = true; }   // 兜底：排到队首
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 厂商副业：排第二次上门失败 " + e.Message); }

            if (queued)
            {
                // 记下「这趟还没到、形象/名字」：原版 `PlayerStore.EndDay()`（PlayerStore.cs:1687
                // `DismissClientStack()`）会在当天结束时把还在排队的人整个丢掉，而 `clientStack` 又不进存档
                // （StoreClientManager.cs:7-8）—— 所以玩家在第二次上门之前就打烊/读档，这趟就没了。
                // 记进 per-save 的 ModData，等下次开门再补排（`EnsurePendingSecondVisits`），
                // 仍然是非自有、仍然走批发价，只是「他没卖出去就再来」。
                PendingSprite(supplier, client != null ? (client.spriteName ?? "") : "");
                PendingName(supplier, client != null ? (client.displayName ?? supplier) : supplier);
                DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 交易结束，安排他再带一批相似物品来一趟");
            }
            else
            {
                // 排队失败 → 当场把货算成玩家的（柜台前这时已经没人了，摆「待售」只会变成幽灵货）
                DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：" + supplier + " 的第二次上门排不进去，改为当场把货给你");
                Grant(supplier, owned: true, reason: "排队失败退回当场给货", bulk: false);
            }
        }

        /// <summary>
        /// 造「第二次上门」的客户。
        ///
        /// ⚠ 0.9.479 第一版是 `new StoreClient()` 手搓的，结果玩家反馈（2026-11-12）：
        ///   「药商回来时来的人错误，应该来其本人而不是随机」。
        /// 原因：手搓的客户 `spriteName` 是空的，而 `StoreClient.GetSprite()`（`StoreClient.cs:865-881`）
        ///   —— `spriteName` 空 + `possibleSprites` 空 → 直接返回 **"default"**（一个通用剪影），
        ///   于是柜台前站的不是刚才那位，而是个「默认人」。
        /// 现在改成：**拿原版这家的送货员模板**（`StoreClientListDict.CreateStoreClient("courrierXxx")`）
        ///   建客户 —— 阵营 / 意图 / 预算 / 批发折扣 / 形象池 全都是原版配好的；
        ///   再把形象和名字换成**刚走的那位**（`GetSprite()` 先强制解析一次，保证拿到真名），
        ///   最后只把 `mainDialogue` 换成我们这一趟（原版那段 endAction 会再送一批主货，必须换掉）。
        /// </summary>
        private static StoreClient CreateSecondVisitClient(string supplier, StoreClient src,
            string overrideSprite = null, string overrideName = null)
        {
            string courierId = PaidCourierOf(supplier);
            StoreClient c = null;
            try
            {
                if (!string.IsNullOrEmpty(courierId))
                    c = StoreClientListDict.CreateStoreClient(courierId);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 厂商副业：取送货员模板失败 " + e.Message); }

            bool fromTemplate = c != null;
            if (!fromTemplate)
            {
                // 模板拿不到 → 退回手搓（功能优先，形象可能不准）
                c = new StoreClient();
                c.displayName = src != null ? src.displayName : supplier;
                c.clientFaction = src != null ? src.clientFaction : "NONE";
                c.isBargainAvailable = false;
                c.clientIntent = StoreClient.ClientIntent.SELL;
                c.isOfferWholesale = true;
                c.wholesaleDiscount = (src != null && src.wholesaleDiscount < 0) ? src.wholesaleDiscount : -20;
                c.isRegularSellDisable = true;
                DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：没拿到 " + courierId + " 的模板，改为手搓第二次上门");
            }

            c.identifier = SecondVisitPrefix + supplier;

            // ⚠ 2026-11-14 owner 报「厂商副业提供的交易不能零散购买，只能全买」。
            //   根因：第二次上门的客户是拿原版送货员模板（courrierXxx）建的，而原版送货员
            //   `isRegularSellDisable = true`（StoreClientListSupplier.cs:25/61/86/128/157/205/237/278）
            //   → 谈判面板里「买下 N 件」按钮被禁用（NegociationUIManager.BuildSelling 的
            //   `primaryButton.SetInteractable(... && !storeClient.isRegularSellDisable ...)`），
            //   只剩「接受批发」= 全买一条路。
            //   修法照搬原版「一件一件卖」的客户模板（StoreClientListStory.CreateInventorIntro）：
            //   · `isRegularSellDisable = false` 重新打开「买下」按钮；
            //   · `isMultiBuyDisabled = true` 让按钮一次只买「选中的那件」。
            //
            // ⚠⚠ 2026-12-16 玩家 ReanSilver 实测（v0.9.931）：「是让全部商人在橱窗外的商品也有买入标签，
            //   强制任何商人一键买入全部商品，……我退休的化学家选择了需要的商品买了后全部东西都被买入了
            //   ……把整个前台的非自有货都并进待买清单，连副业标签都没检查。哪怕你去博士那买东西也强制所有都买」
            //
            //   反编译 `NegociationUIManager.BuildSelling` 后确认**我把字段语义搞反了**：
            //     `List<GameItem> nonOwnedBackInvItems = GetNonOwnedBackInvItems();`   // 后仓全部非自有货
            //     `List<GameItem> list = nonOwnedBackInvItems;`
            //     `if (storeClient.isMultiBuyDisabled && nonOwnedBackInvItems.Count > 1)`
            //         `list = new List<GameItem> { selectedItem ?? nonOwnedBackInvItems[0] };`   // 只留一件
            //   而 `GetNonOwnedBackInvItems()` = `EmporiumEntry.Instance.GetBackInvItems()`
            //   里 `!GeneralHelper.IsItemOwned(item)` 的**全部**。
            //   ⇒ `isMultiBuyDisabled = false` 的真正含义是「页脚合计 = 后仓所有非自有货之和，一次买下全部」，
            //     **不是**「能一件一件买」。以前注释里写的那个理解是错的。
            //
            //   owner 2026-12-14 的原话是「只是不用全买」「能一件一件买」——
            //   达成这一点**恰恰需要 `isMultiBuyDisabled = true`**：
            //     · true  ⇒ `list` 收缩成「你选中的那一件」⇒ 买一件、买 N 次都行，绝不一键全买；
            //     · false ⇒ 一键把后仓所有非自有货全买走（玩家 ReanSilver 的报障原文）。
            //   所以这里改成 true。
            c.isRegularSellDisable = false;
            c.isMultiBuyDisabled = true;

            // ⚠ 2026-12-14 owner 定稿（取代 2026-11-14 那条「批发价不变」的旧口径）：
            //   「应该要是所有的在交易中都有批发价标签，其效果是 -20%，然后本个对象没有批发这一个选项」
            //   ⇒ 这位客户**不再提供「接受批发」**：
            //      · `BuildSelling` 的 `flag = storeClient.isOfferWholesale && …`
            //        （NegociationUIManager.cs:845）为假 ⇒ 不显示「批发价」页脚与「接受批发」按钮；
            //      · `GetWholesalePrice()` 直接返回 -1（PlayerStore.cs:3187）。
            //   折扣改由**逐件价**承担：`WholesaleSettlePricePatch` 对交易区里每一件打 -20%，
            //   所以界面上看到的每一件就是批发价，买一件/买 N 件/全买，价格完全一致，
            //   也不会再出现「批发价那一栏和实际扣款对不上」。
            c.isOfferWholesale = false;

            // 形象 / 名字：优先用刚才那位「本人」；补排（读档后）时用 ModData 里存的 override。
            string srcSprite = !string.IsNullOrEmpty(overrideSprite) ? overrideSprite : ResolveSprite(src);
            if (!string.IsNullOrEmpty(srcSprite)) c.spriteName = srcSprite;
            string srcName = !string.IsNullOrEmpty(overrideName) ? overrideName : (src != null ? src.displayName : null);
            if (!string.IsNullOrEmpty(srcName)) c.displayName = srcName;
            if (src != null && src.possibleSprites != null && src.possibleSprites.Count > 0)
            {
                c.possibleSprites.Clear();
                c.possibleSprites.AddRange(src.possibleSprites);
            }
            DiagSwitch.Log(Plugin.LogTag + " 厂商副业：第二次上门形象——来源 sprite=\"" + (srcSprite ?? "")
                      + "\" name=\"" + (src != null ? src.displayName : "") + "\"，实际 sprite=\""
                      + c.GetSprite() + "\"（" + (fromTemplate ? "原版模板 " + courierId : "手搓") + "）");

            string line = Txt.Get(SecondVisitLineKey + supplier);
            if (string.IsNullOrEmpty(line) || line == SecondVisitLineKey + supplier)
                line = Txt.Get(SecondVisitLineKey);
            if (string.IsNullOrEmpty(line) || line == SecondVisitLineKey) line = "顺路又带了点货过来。";

            // 只留我们这一趟的对白与摆货：原版 mainDialogue 的 endAction 会再摆一批主货。
            // 这段在他**到场开口说话**时就跑，人就在柜台前，直接摆成「待售」让他卖给我们。
            c.mainDialogue = new Dialogue().SetText(c.displayName, line).SetEndAction(delegate
            {
                Grant(supplier, owned: false, reason: "交易后的第二次上门", bulk: false);
            });
            c.allDoneDialogue = new Dialogue()
                .SetText(c.displayName, Txt.Get(SecondVisitDoneKey))
                .SetEndAction(delegate { DialogUIManager.Instance?.CurrentClientLeave(); });

            if (!fromTemplate) c.CompleteClientCreation();
            return c;
        }

        /// <summary>把源的 sprite 强制解析出来（`GetSprite()` 是懒解析，直接读字段可能是空串）。</summary>
        private static string ResolveSprite(StoreClient src)
        {
            if (src == null) return null;
            try
            {
                if (!string.IsNullOrEmpty(src.spriteName)) return src.spriteName;
                var sp = src.GetSprite();
                if (!string.IsNullOrEmpty(sp) && sp != "default") return sp;
            }
            catch { }
            return null;
        }

        /// <summary>供应商 → 原版「付费送货员」的客户 id（Free 那套是免费样品，不能用来当模板）。</summary>
        private static string PaidCourierOf(string supplier)
        {
            switch (supplier)
            {
                case Brewer: return "courrierRedImp";
                case Chemist: return "courrierChem";
                case Pharma: return "courrierPharma";
                case Miner: return "courrierMining";
                default: return null;
            }
        }

        private const string SecondVisitPrefix = "dsp_byproduct_visit_";
        private const string SecondVisitLineKey = "dsp_byproduct_return_";
        private const string SecondVisitDoneKey = "dsp_byproduct_return_done";

        // ---------------------------------------------------------------- 待补的第二次上门
        //
        // 原版 `PlayerStore.EndDay()`（PlayerStore.cs:1687）会 `DismissClientStack()` —— 当天结束时
        // 把还在排队的人整个丢掉；`clientStack` 也不进存档（StoreClientManager.cs:7-8）。
        // 所以「第二次上门」如果在当天结束/读档之前还没轮到，这趟就没了（玩家十恶 2026-11-21 报
        // 「周二/周五供货上门后读档，副业消失」）。
        //
        // 修法：排队成功时把「还没到的这趟 + 形象/名字」记进 per-save 的 ModData，
        // 下次开门（`Plugin.HandleShutterOpened`）或读档（`HandleGameLoaded`）时补排。
        // 货到的那一刻 `Grant` 会清掉标记 —— 所以不会重复补；要是又没轮到，标记还在，下次再补。
        // 补排出来的仍是原版送货员模板 + 原形象，还是非自有、还是批发价买，语义不变。
        private static readonly string[] Suppliers = { Brewer, Chemist, Pharma, Miner };

        private const string PendingSpriteKeyPrefix = "dsp_byproduct_sv_sprite_";
        private const string PendingNameKeyPrefix = "dsp_byproduct_sv_name_";

        private static string PendingSprite(string supplier, string value)
        {
            try { ModData.Set(PendingSpriteKeyPrefix + supplier, value ?? ""); } catch { }
            return value;
        }

        private static string PendingName(string supplier, string value)
        {
            try { ModData.Set(PendingNameKeyPrefix + supplier, value ?? ""); } catch { }
            return value;
        }

        private static void ClearPending(string supplier)
        {
            try { ModData.Set(PendingSpriteKeyPrefix + supplier, ""); } catch { }
            try { ModData.Set(PendingNameKeyPrefix + supplier, ""); } catch { }
        }

        /// <summary>
        /// 开门 / 读档时补排「还没轮到、被换天丢掉」的第二次上门。
        /// 幂等：如果这一趟已经排在队伍里（按 identifier 认），就不再排一次。
        /// </summary>
        internal static void EnsurePendingSecondVisits(string reason)
        {
            if (!Active) return;
            try
            {
                var mgr = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientManager : null;
                if (mgr == null) return;
                var stack = mgr.GetClientStack();

                foreach (var supplier in Suppliers)
                {
                    string sprite = ModData.Get(PendingSpriteKeyPrefix + supplier, "");
                    if (string.IsNullOrEmpty(sprite)) continue;

                    bool already = false;
                    if (stack != null)
                    {
                        foreach (var c in stack)
                        {
                            if (c != null && c.identifier == SecondVisitPrefix + supplier) { already = true; break; }
                        }
                    }
                    if (already) continue;

                    string name = ModData.Get(PendingNameKeyPrefix + supplier, supplier);
                    StoreClient clone = CreateSecondVisitClient(supplier, null, sprite, name);
                    mgr.AddClient(clone);
                    DiagSwitch.Log(Plugin.LogTag + " 厂商副业：" + supplier + " 还有一趟没轮到的第二次上门，"
                              + reason + " 补排（形象 \"" + (clone != null ? clone.spriteName : "") + "\"）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 厂商副业：补排第二次上门失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 第二次上门：可一次买多件
        // owner 2026-12-18 玩家反馈（Lovers0145）：「廠商副業，在第二次進貨時，只能一個一個買。」
        //
        // 上一轮 ff59501 把 isMultiBuyDisabled 设为 true，修好了「全部商人被强制一键买下全部」；
        // 但 NegociationUIManager.BuildSelling 在 true 时只把「选中的那一件（没选中就取第 1 件）」
        // 放进待买列表 —— 想买多件只能一件一件点。
        // 折中口径（不改 isMultiBuyDisabled 的语义，只补第二次上门的客户）：
        //   · **没有点选任何一件**  → 主按钮变成「买下全部 N 件」，一次把本趟后仓里所有非自有货买下；
        //   · **点选了某一件**      → 仍按原版只买那一件（再点一下取消选中即回到全部）。
        private static readonly System.Reflection.FieldInfo _selectedItemField =
            AccessTools.Field(typeof(NegociationUIManager), "selectedItem");
        private static readonly System.Reflection.FieldInfo _primaryButtonField =
            AccessTools.Field(typeof(NegociationUIManager), "primaryButton");
        private static readonly System.Reflection.MethodInfo _getNonOwnedBackInvItemsMethod =
            AccessTools.Method(typeof(NegociationUIManager), "GetNonOwnedBackInvItems");
        private static readonly System.Reflection.MethodInfo _sumNegociatedValueMethod =
            AccessTools.Method(typeof(NegociationUIManager), "SumNegociatedValue", new[] { typeof(List<GameItem>) });

        private static bool IsOurSecondVisit(StoreClient c)
        {
            return c != null && !string.IsNullOrEmpty(c.identifier)
                   && c.identifier.StartsWith(SecondVisitPrefix, StringComparison.Ordinal);
        }

        private static GameItem SelectedItem(NegociationUIManager ui)
        {
            try { return _selectedItemField != null ? _selectedItemField.GetValue(ui) as GameItem : null; }
            catch { return null; }
        }

        private static TabletButton PrimaryButton(NegociationUIManager ui)
        {
            try { return _primaryButtonField != null ? _primaryButtonField.GetValue(ui) as TabletButton : null; }
            catch { return null; }
        }

        private static List<GameItem> NonOwnedBackInv()
        {
            try { return _getNonOwnedBackInvItemsMethod != null ? _getNonOwnedBackInvItemsMethod.Invoke(null, null) as List<GameItem> : null; }
            catch { return null; }
        }

        private static int SumValue(List<GameItem> items)
        {
            try
            {
                if (_sumNegociatedValueMethod == null || items == null) return 0;
                object r = _sumNegociatedValueMethod.Invoke(null, new object[] { items });
                return r is int n ? n : 0;
            }
            catch { return 0; }
        }

        [HarmonyPatch(typeof(NegociationUIManager), "BuildSelling")]
        internal static class BulkSecondVisitBuildPatch
        {
            private static void Postfix(NegociationUIManager __instance, StoreClient storeClient, bool locked)
            {
                try
                {
                    if (__instance == null || storeClient == null) return;
                    if (!IsOurSecondVisit(storeClient) || !storeClient.isMultiBuyDisabled) return;

                    var nonOwned = NonOwnedBackInv();
                    if (nonOwned == null || nonOwned.Count <= 1) return;
                    var selected = SelectedItem(__instance);
                    if (selected != null && nonOwned.Contains(selected)) return;   // 选中某件 → 原版单件

                    var primary = PrimaryButton(__instance);
                    if (primary == null) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    int total = SumValue(nonOwned);
                    primary.SetLabel(LocHelper.GetLocalizedUI("ui_nego_buy_items", nonOwned.Count));
                    primary.SetInteractable(!storeClient.isRegularSellDisable
                                            && total <= store.playerCash && !locked);
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：批量买按钮刷新失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnBuyAllClick))]
        internal static class BulkSecondVisitBuyPatch
        {
            private static bool Prefix(NegociationUIManager __instance)
            {
                try
                {
                    if (__instance == null) return true;
                    var store = PlayerStore.Instance;
                    if (store == null || store.currentClientInstance == null) return true;
                    if (NegociationUIManager.IsTradeLocked()) return true;
                    var storeClient = store.currentClientInstance.GetClientBlueprint();
                    if (!IsOurSecondVisit(storeClient) || !storeClient.isMultiBuyDisabled) return true;
                    if (storeClient.isBusinessComplete || storeClient.isRegularSellDisable) return true;

                    var nonOwned = NonOwnedBackInv();
                    if (nonOwned == null || nonOwned.Count <= 1) return true;
                    var selected = SelectedItem(__instance);
                    if (selected != null && nonOwned.Contains(selected)) return true;   // 原版买选中的一件

                    if (SumValue(nonOwned) > store.playerCash) return true;
                    var tut = TutorialUIManager.Instance;
                    if (tut != null) tut.BuyDealed();
                    __instance.BuyMultipleItem(nonOwned);
                    return false;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 厂商副业：批量买失败 " + e.Message);
                    return true;
                }
            }
        }
    }
}
