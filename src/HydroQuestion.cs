using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 水管水培（-2，绿）：在水管上种 2 株植物，开局给 2 颗随机种子。
    ///
    /// 窗口：做成一件**真物品**（`dsp_hydro_manual`，一张纸条「水管水培之秘诀」），
    ///   窗口 `contentWindow` 挂在这件物品身上（两个种子槽 + 初始 10×12 作物输出斗，`MachineHelper.CreateMachineryWindow`）。
    ///   纸条放在**主储藏区**（`EmporiumEntry.backInvinvElement`，owner 2026-11-19 定稿：不再放档案箱）里，
    ///   储藏区（backInv）由原版存档编码（`backInvJSON = EncodeSaveItem(backInvinvElement)` → `EncodeNodes` BFS），
    ///   于是槽里的种子/产出斗**由游戏自己存**。打开方式：双击纸条、或右键纸条选「打开」，也支持点水管后按热键弹出。
    ///
    /// 生长：每晚 +8（原版水培仪的 `InitProgressTypeMachine(..., 8)`），总量 `GetRequiredProgress(seed)`；
    ///   进度写进种子自己的 `GROWING_TAG / GROWING_PROGRESS / REQUIRED_PROGRESS`，tooltip 与机器内一致。
    ///   水质只影响**健康**、不影响生长速度、不耗电：
    ///     取值 = 当天水龙头真实纯度（`StoreStation.todayRustwaterPurity` / `todayGutterflowPurity`，
    ///     每天 `StartDay()` 重摇，和原版水龙头同一顺序），
    ///     扣血 = 原版 `HydroponicHelper.ApplyContaminantEffect` 的六种污染物分档表。
    ///     ⚠ 矿物的两档（`HandleNutriment` 的 -100/-50）**不模拟**（这条水管没有矿物概念）；
    ///     ⚠ 旧注释里那句「纯度 ≥70 → 收获 +1」owner 2026-11-11 明确**删除**，不要再加回来。
    ///   收成复用水培系统管线（`PlantHarvestContext` + 作物 `onHarvest` / `PlantHarvest.DefaultHarvest`），
    ///   产出进输出斗（只出不进，与原版一致），塞不下才按原版溢出；种子按原版规则消耗/多年生续轮。
    ///   槽内容与输出斗内容由原版存档跟着物品图一起编码（不再依赖 mod data）；mod data 只留发种子计数。
    /// </summary>
    internal static class HydroQuestion
    {
        internal const int SlotCount = 2;      // 开局种子槽数（基础值）

        /// <summary>作物输出区初始尺寸：10 列 × 12 行（原版水培仪是 9×6；owner 2026-12-30 改为 10×12）。</summary>
        private const int OutputWidth = 10;
        private const int OutputHeight = 12;

        // ---- 改造（owner 2026-12-30：输出区改 10×12 开始，每个废金属 +1 列 +1 行，最多 8 个到顶 18×20） ----
        internal const int MaxSeedSlots = 6;         // 种子槽上限（开局 2 + 金属锭每锭 +1 × 4 锭 = 6；电子元件不再给种子槽）
        internal const int MaxOutputLevels = 8;      // 废金属改造级数上限（每份废金属 +1 列 +1 行；8 级 → 18×20）
        internal const int IngotSlotsMax = 4;        // 金属锭轨道：每放 1 个锭 +1 种子槽（owner 2027-01-02 定稿），4 锭 → +4 → 共 6 槽
        internal const int MaxModuleSlots = 4;       // 电子元件轨道：每 3 个元件 +1 个「独立的额外模组槽位」，最多 4 个
        private const int ModuleZoneWidth = 7;       // 原版模组舱宽度（7 格）；额外槽位数 5 格，居中放在这一栏里
        private const int ModuleSlotWidth = 5;       // 每个额外模组槽位 = 独立的一张 1 行 × 5 列网格（横向 1×5 条，和 0.9.1048 认可的总体布局一致）
        private const int ModuleSlotHeight = 1;
        private const string ModuleSlotLabelKey = "dsp_hydro_module_slot_label";
        private const string ModuleLayoutKey = "dsp_hydro_module_layout_v";
        private const int ModuleLayoutVersion = 3;   // 3 = 0.9.1049 起：原版舱 + 每个额外槽位各自独立的 5 格网格
        internal const int FilterMaxCount = 6;       // 滤芯轨道上限：最多投入 6 个
        internal const int FilterDamageReductionPctPer = 15; // 每个滤芯 -15% 污染伤害
        internal const int FilterMinDamagePct = 10;  // 6 个后伤害降到原来的 10%（下限）
        private const string FilterCountKey = "dsp_hydro_filter_count";
        // 原版三种滤芯（owner 2026-12-30：滤芯包括滤芯、芦苇滤芯、高级滤芯）
        private static readonly string[] FilterItemIds = { "water_filter", "hydroreed_filter", "water_filter_adv" };

        private const string OutExtraKey = "dsp_hydro_out_extra";           // 旧键（0.9.1046 之前）：已加输出列数，每级 +2 列，0..12（只用于迁移）
        private const string OutLevelKey = "dsp_hydro_out_level";           // 新键：废金属改造级数 0..8（每级 +1 列 +1 行）
        private const string ElecExtraKey = "dsp_hydro_seed_elec_extra";    // 电子元件已加槽 0..2
        private const string ElecCounterKey = "dsp_hydro_seed_elec";        // 电子元件进度 0..2（满 3 加一槽）
        private const string IngotExtraKey = "dsp_hydro_seed_ingot_extra";  // 金属锭已投锭数 = 已加槽数 0..4（旧档 0.9.1047–0.9.1062 存的是级数 0..2，见迁移）
        private const string IngotUnitsVersionKey = "dsp_hydro_seed_ingot_units_v"; // 1 = 0.9.1063 起「每锭 +1」口径（旧档只迁一次）

        // ---- 生长速度轨道（owner 2026-12-30：上限 40 张，最高速度 8）：基础速度 4，每 10 张 +1，4 级封顶 8 ----
        internal const int NutrientPerLevel = 10;     // 每 10 张加一级
        internal const int SpeedBase = 4;             // 初始生长速度
        internal const int SpeedMaxLevels = 4;        // 4 级（4×10 = 40 张）→ 速度 8
        internal const int NutrientTotal = NutrientPerLevel * SpeedMaxLevels;   // 40（owner：上限 40 个）
        private const string NutrientLevelKey = "dsp_hydro_nutrient_level";     // 已完成级数 0..8
        private const string NutrientCounterKey = "dsp_hydro_nutrient";         // 当前级进度 0..9
        private const string SeedIngotKey = "dsp_hydro_seed_ingots";        // 旧「2 锭一级」进度 0..1；0.9.1063 起只用于旧档迁移，不再写入
        private const string LegacySeedExtraKey = "dsp_hydro_seed_extra";   // 老版「总加槽」键，只用于一次性迁移

        // tooltip 文案键（12 语种 CSV 里都有）：照原版「升级：/ 名称（材料）：已用/总数」形式
        private const string TtUpHeaderKey = "dsp_hydro_tt_upgrade";
        private const string TtUpOutputKey = "dsp_hydro_tt_up_output";
        private const string TtUpSeedsKey = "dsp_hydro_tt_up_seeds";
        private const string TtUpSpeedKey = "dsp_hydro_tt_up_speed";
        private const string TtUpFilterKey = "dsp_hydro_tt_up_filter";
        private const string TtUpModulesKey = "dsp_hydro_tt_up_modules";
        // 0.9.1060：纸条机器自己的悬停行（照第三方「水管水培补丁」v1.1.2 的三行）
        private const string TtWorkSpeedKey = "dsp_hydro_tt_work_speed";       // 作业速度： {0}/天
        private const string TtWorkSpeedUpKey = "dsp_hydro_tt_work_speed_up"; // 作业速度： {0} → {1}/天
        private const string TtYieldKey = "dsp_hydro_tt_yield";               // 产量加成： +{0}%


        internal const string WindowMarker = "DSP_HYDRO_WINDOW";
        private const string GrantedKey = "dsp_hydro_seeds_granted";
        /// <summary>已经真正放进世界的种子颗数（发不满就一直补，见 EnsureSeeds）。</summary>
        private const string MadeCountKey = "dsp_hydro_seeds_made";

        /// <summary>
        /// 开局发的种子（owner 2026-11-27 定稿）：**2 颗填料草**（`fillerweed_seed`），不再随机。
        /// 历史上曾按 `StartingSeeds` 每种各一颗（6 颗）、随后短暂改成随机 2 颗，现固定为填料草 ×2。
        /// </summary>
        private static readonly string[] StartingSeedIds = { "fillerweed_seed", "fillerweed_seed" };
        private const string SeedKeyPrefix = "dsp_hydro_seed_";   // 槽内种子 id
        private const string ProgKeyPrefix = "dsp_hydro_pg_";     // 槽内进度
        private const string RipKeyPrefix = "dsp_hydro_rip_";     // 这一槽刚收过什么（"id|进度"，用来清掉被存档还原回来的旧作物）
        // 2026-11-29 冗余清查：OutKey 常量已删（SaveState/RestoreState 改原生存档后无人再写，老档残值不清）
        private static bool _restored;
        /// <summary>「槽里放的不是种子」这条诊断只打一次（避免每天刷屏）。</summary>
        private static bool _loggedNonSeed;
        /// <summary>「产出区的进料斗/出料斗保留」这条诊断只打一次。</summary>
        private static bool _loggedKeepHopper;
        /// <summary>
        /// 本窗口是不是从**存档里已有的那张说明书**接管来的。
        /// true = 种子与产出斗已经由游戏自己的存档还原好了，**绝不能再跑 mod data 回填**（否则产出翻倍）；
        /// false = 这张纸条是新造的（首次安装 / 从 0.9.319 老档升级），需要拿 mod data 补一次。
        /// </summary>
        private static bool _nativeSave;

        /// <summary>
        /// 开局种子（owner 2026-11-19 最新规格：「初始获得**每种种子各一颗**」）。
        ///
        /// 「每种」= `PlantList` 里全部六种可种植种子（PlantList.cs:5-17 的常量 + :39-83 的注册）：
        ///   nutrifruit_seed / kotton_seed / dream_cap_seed / fillerweed_seed / hydroreed_seed / bloomberry_seed。
        /// 之前是固定发「荧光莓 + 填料草」两颗，现在改成每种一颗（共 6 颗）。
        /// 注意：种子槽开局只有 2 个，多的 4 颗会进物品栏，等改造水管扩槽后再放 —— 这是设计上的预期。
        /// </summary>
        private static readonly string[] StartingSeeds =
        {
            "nutrifruit_seed",   // 营养果
            "kotton_seed",       // 棉草
            "dream_cap_seed",    // 梦帽菇
            "fillerweed_seed",   // 填料草
            "hydroreed_seed",    // 水培苇
            "bloomberry_seed",   // 荧光莓
        };

        private static PixelWindow _window;
        private static GameGridInventory _output;
        private static GameGridInventory _moduleBay;                                // 原版同形的模组舱（独立的 7 格宽网格，随阶段 0/1/2 扩形）
        private static GameGridInventory[] _moduleSlots = new GameGridInventory[MaxModuleSlots];   // 电子元件解锁的额外槽位：每个都是独立的 5 格一行网格
        private static MachineryStack _moduleZoneStack;                             // 「模组」面板里的纵向堆叠：原版舱在上，各独立槽位在下
        private static MachineryPanel[] _moduleSlotBoxes = new MachineryPanel[MaxModuleSlots];    // 每个额外槽位自己的小面板（标题栏 + 外框 + intake）
        private static PixelElement _moduleZoneRoot;                                // 「模组」面板当前内容（新布局是 MachineryStack，旧布局是那格网格）
        private static GameSlotInventory[] _slots = new GameSlotInventory[MaxSeedSlots];

        /// <summary>
        /// </summary>

        /// <summary>
        /// 第 i 个逻辑种子槽在**种子网格里**的落格坐标（`_slots[i]` 是哪个格子）。
        ///
        /// ⚠ 为什么必须存：`_slots[i]` 的下标语义是「第 i 个槽」（`ApplySeedSlots` 的显隐、
        /// `RebindNightCallback` / 存档读写全按这个语义），而我们自己的网格是
        /// `new GridPixelElement(1, MaxSeedSlots + 1)`（`:1739`）⇒ 第 i 个槽本来就在 `(0, i)`。
        /// 但 `Adopt()`（`:1821`）是**接管运行时已有的窗口**，如果第三方重建/套了一层 row，
        /// 我们拿到的 `GridPixelElement` 的 `gridWidth` 可能不是 1，此时「按行优先扫描到的第 i 个槽」
        /// **不等于** `(0, i)` —— 再去 `Attach(slot, 0, i)` 就会把槽塞进别的格子。
        /// 所以扫描时把坐标一起记下来，`ApplySeedSlots` 新建槽时优先用**扫到的**坐标。
        /// </summary>
        private static readonly int[] _slotX = new int[MaxSeedSlots];
        private static readonly int[] _slotY = new int[MaxSeedSlots];

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHydroQuestion);

        // ---------------- 改造（照原版 MaterialDirectory + AnimalCage 的「材料用在机器上」） ----------------

        internal static int SeedSlotCount()
        {
            // 2027-01-02 owner：「现在种子槽位应该是每放一个金属锭就获得一个，而不是每放两个解锁两个。」
            // 种子槽只由金属锭增加；每放 1 个锭 +1 槽，最多 4 个锭 → 2 + 4 = 6 槽。
            int i = Math.Max(0, Math.Min(IngotSlotsMax, ModData.GetInt(IngotExtraKey, 0)));
            return Math.Min(MaxSeedSlots, SlotCount + i);
        }

        /// <summary>电子元件升级次数（= 已获得的「模组槽位」数，0..4）。复用旧键 ElecExtraKey，旧档已升级的电子元件顺延为模组槽位数。</summary>
        internal static int ModuleSlotCount()
        {
            try { return Math.Max(0, Math.Min(MaxModuleSlots, ModData.GetInt(ElecExtraKey, 0))); } catch { return 0; }
        }

        /// <summary>已投入的滤芯数（0..6）。</summary>
        internal static int FilterCount()
        {
            try { return Math.Max(0, Math.Min(FilterMaxCount, ModData.GetInt(FilterCountKey, 0))); } catch { return 0; }
        }

        /// <summary>当前污染伤害倍率：每投入一个滤芯 -15%，下限 10%（6 个时 1-0.9=0.10）。</summary>
        internal static float FilterDamageMultiplier()
        {
            int n = FilterCount();
            float m = 1f - (FilterDamageReductionPctPer / 100f) * n;
            float floor = FilterMinDamagePct / 100f;
            return Math.Max(floor, Math.Min(1f, m));
        }

        /// <summary>当前废金属改造级数（0..8）。旧档从 OutExtraKey（旧：每级 +2 列，0..12）换算为 /2 级并写入新键。</summary>
        private static int OutputLevel()
        {
            try
            {
                int lvl = ModData.GetInt(OutLevelKey, -1);
                if (lvl < 0)
                {
                    int old = 0;
                    try { old = ModData.GetInt(OutExtraKey, 0); } catch { }
                    lvl = Math.Max(0, Math.Min(MaxOutputLevels, old / 2));
                    try { ModData.SetInt(OutLevelKey, lvl); } catch { }
                }
                return Math.Max(0, Math.Min(MaxOutputLevels, lvl));
            }
            catch
            {
                try { return Math.Max(0, Math.Min(MaxOutputLevels, ModData.GetInt(OutExtraKey, 0) / 2)); }
                catch { return 0; }
            }
        }

        internal static int OutputCols()
        {
            return OutputWidth + OutputLevel();
        }

        internal static int OutputRows()
        {
            return OutputHeight + OutputLevel();
        }

        /// <summary>
        /// 特质判定的安全包装：`StartingOptions.Has` → 游戏的 `ModHelper.IsStartingPerkActive`，
        /// 场景/读档瞬间有可能因为 `PlayerStore` 还没就绪而抛（见 BuiltOnDump.Active 的注释）。
        /// 这几个判定会被拖拽 / 悬浮提示高频调用，所以兜一层 catch。
        /// </summary>
        private static bool PerkOn
        {
            get { try { return Active; } catch { return false; } }
        }

        /// <summary>
        /// ⚠ 这三个「还能不能升级」的判定**必须带上特质本身**。
        /// 没选「水管水培」的存档里这三个计数键永远是 0（`0 &lt; 上限` → true），
        /// 于是水龙头会被当成「可以改造」的目标：把电子元件 / 金属锭 / 废金属拖到龙头上，
        /// 游戏会显示「对水龙头使用电子元件（普通）」这类提示，但真撒手时 `On*` 里又因为 `!Active`
        /// 直接返回，什么都没发生 —— 玩家看到的就是「显示能用、其实不能用」的假提示
        /// （玩家 伊尔果 2026-11-20 截图报的就是这条）。
        /// </summary>
        internal static bool CanUpgradeOutput() => PerkOn && OutputLevel() < MaxOutputLevels;
        /// <summary>一件「标准废金属」的基准价（`scrap_metal` 的 unitValue = 10）。</summary>
        private const int ScrapBaseValue = 10;

        /// <summary>单件物品最多折算几份废金属（防止离谱高价物一次加满）。</summary>
        private const int MaxScrapUnitsPerItem = 6;

        /// <summary>把这件「废金属类」物品折算成几份废金属（按价值；不足一份按一份算）。</summary>
        private static int ScrapUnits(GameItem scrap)
        {
            try
            {
                if (scrap == null) return 1;
                long v = scrap.unitValue;
                int n = (int)(v / ScrapBaseValue);
                if (n < 1) n = 1;
                if (n > MaxScrapUnitsPerItem) n = MaxScrapUnitsPerItem;
                return n;
            }
            catch { return 1; }
        }

        internal static bool CanUpgradeModuleSlots() => PerkOn && ModuleSlotCount() < MaxModuleSlots;
        internal static bool CanUpgradeSeedsByIngot() => PerkOn && ModData.GetInt(IngotExtraKey, 0) < IngotSlotsMax;
        internal static bool CanUpgradeFilter() => PerkOn && FilterCount() < FilterMaxCount;

        /// <summary>
        /// 当前生长速度 = 营养片基础（4 + 已完成级数 → 4..8）再叠模组的「性能」加成。
        /// 2026-12-30 玩家反馈（塞了四个神经核心，生长速度还是只有 8）：
        /// 原版 `MachineHydroponic` 走 `ModuleHelper.ApplyBasicModuleEffect`，公式是
        /// base + (base * TOTAL_PERCENTAGE_PERFORMANCE_BONUS_INT / MACHINE_PERFORMANCE_RATIO_INT) / 100，
        /// 比率 2；我们以前只读营养片级数、完全没读模组加成 → 神经核心的性能加成被吞了。
        /// 这里照原版同一条公式叠上去（每夜算速度前 RefreshModuleBonuses 会把汇总刷新）。
        /// </summary>
        internal static int GrowthSpeed()
        {
            return GrowthSpeed(_manual);
        }

        /// <summary>
        /// 2027-01-02 玩家 RUST流风：「水管水培的模组槽里，性能无效但质量有用；改为和水培仪一致」。
        /// 原版水培是**当前这台机器**自己算自己的模组（`GrowOneCycle(machine, ...)` → `OnMachineActioned(machine, moduleGrid)`），
        /// 我们以前的夜间生长只靠静态 `_manual` 刷新/读取：夜间 `_manual` 若为空（或不是正在结算的这张纸条），
        /// 刷新被跳过、`ApplyPerformanceToSpeed` 又因 machine 为 null 直接返回基础速度 → 性能被吞；
        /// 而收获产量那条路（`HarvestCountRefreshPatch`）显式传了机器 → 质量照常生效。
        /// 这里改成与产量路径、与原版同一口径：夜间把正在结算的 `machine` 传进来，先刷新它自己的模组汇总再读。
        /// </summary>
        internal static int GrowthSpeed(GameItem machine)
        {
            try
            {
                if (machine != null) RefreshModuleBonuses(machine);
                else if (_manual != null) RefreshModuleBonuses(_manual);
            }
            catch { }
            return ApplyPerformanceToSpeed(BaseGrowthSpeed(), machine ?? _manual);
        }

        /// <summary>营养片改造给出的基础作业速度（4..8）；不含模组性能加成。</summary>
        private static int BaseGrowthSpeed()
        {
            int level = 0;
            try { level = ModData.GetInt(NutrientLevelKey, 0); } catch { }
            if (level < 0) level = 0;
            if (level > SpeedMaxLevels) level = SpeedMaxLevels;
            return SpeedBase + level;
        }

        /// <summary>原版 `ModuleHelper.ApplyBasicModuleEffect` 的作业速度公式：基础 + 基础×性能加成/比率/100。</summary>
        private static int ApplyPerformanceToSpeed(int baseSpeed, GameItem machine)
        {
            int speed = baseSpeed;
            try
            {
                if (machine != null)
                {
                    int perf = 0, ratio = 2;
                    try { perf = machine.GetTagReadonly("TOTAL_PERCENTAGE_PERFORMANCE_BONUS_INT").GetInt(); } catch { perf = 0; }
                    try { ratio = machine.GetTagReadonly("MACHINE_PERFORMANCE_RATIO_INT").GetInt(); } catch { ratio = 2; }
                    if (ratio <= 0) ratio = 2;
                    if (perf != 0) speed = (int)((float)speed + (float)(speed * perf / ratio) / 100f);
                }
            }
            catch { }
            if (speed < 1) speed = 1;
            return speed;
        }

        /// <summary>
        /// 把模组面板上的性能/品质真的算到纸条机器的标签上（原版模组舱插入回调做的那两步）：
        /// `ModuleEffectHelper.ComputeAllModuleTempStat`（含相邻加成）→ `ModuleHelper.ComputeModuleEffect` 汇总到
        /// `TOTAL_PERCENTAGE_*_BONUS_INT`。原版 `MachineHydroponic` 的 `MACHINE_PERFORMANCE_RATIO_INT` 与
        /// `MACHINE_QUALITY_RATIO_INT` 都是 2；纸条机器以前没有这两个标签 → `ModuleHelper.GetAjustedQuality`
        /// 分母为 0 直接 return 0 → 产量完全不吃品质加成（神经核心 = 品质 +50%，四个上限神经核心应 +100% 产量）。
        /// 每次算速度/产量前调用，也挂在模组格增删回调上；幂等，不改动模组的永久数值。
        /// </summary>
        internal static void RefreshModuleBonuses(GameItem machine = null)
        {
            try
            {
                if (machine == null) machine = _manual;
                if (machine == null) return;
                // 2026-12-30：原版大模组舱和每个额外槽位现在是各自独立的网格，汇总时要把它们里面的模组全部加进来
                var mods = CollectModules();
                // 模组舱/额外槽位的引用都还没接管到（例如夜间 UI 引用被重建）时不要把标签清零：
                // 宁可沿用上一次已写好的汇总，也不要把玩家已经生效的加成抹成 0。
                if (_moduleBay == null && mods.Count == 0) return;
                try { ModuleEffectHelper.ComputeAllModuleTempStat(mods); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组临时属性计算失败 " + e.Message); }
                try { ModuleHelper.ComputeModuleEffect(mods, machine); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组加成汇总失败 " + e.Message); }
                try { machine.ModifyTag("MACHINE_PERFORMANCE_RATIO_INT", st => st.Enable().SetInt(2)); } catch { }
                try { machine.ModifyTag("MACHINE_QUALITY_RATIO_INT", st => st.Enable().SetInt(2)); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：刷新模组加成失败 " + e.Message); }
        }

        /// <summary>营养片用掉的总张数（0..40，用于 `已用/40` 那行）。</summary>
        internal static int NutrientUsed()
        {
            int level = 0, counter = 0;
            try
            {
                level = ModData.GetInt(NutrientLevelKey, 0);
                counter = ModData.GetInt(NutrientCounterKey, 0);
            }
            catch { }
            if (level < 0) level = 0; if (level > SpeedMaxLevels) level = SpeedMaxLevels;
            if (counter < 0) counter = 0; if (counter >= NutrientPerLevel) counter = NutrientPerLevel - 1;
            return Math.Min(NutrientTotal, level * NutrientPerLevel + counter);
        }

        internal static bool CanUpgradeSpeed() => PerkOn && ModData.GetInt(NutrientLevelKey, 0) < SpeedMaxLevels;   // 满 40 张（速度 8）后不再吃片

        /// <summary>营养片改造：**每 10 张 +1 级**（照金属锭/电子元件同一套「材料用在龙头上」；总计 40 张，速度最高 8）。</summary>
        internal static void OnNutrientUsed(GameItem tablet)
        {
            try
            {
                if (!Active || !CanUpgradeSpeed()) return;
                // ⚠ 2026-12-13 P0（水瓶被当营养片吞掉）：这个函数以前**不看来源是什么**就
                //   `ConsumeUpgradeMaterial(tablet)` 销毁。现在只认真正的营养片，
                //   其它任何物品（水瓶/水箱/其它材料）一律不动 —— 双保险，
                //   即使以后有别的调用点误传进来也不会吞玩家东西。
                if (tablet == null) return;
                string tid = null;
                try { tid = tablet.identifier; } catch { return; }
                if (!string.Equals(tid, NutrientTabletId, StringComparison.Ordinal))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：OnNutrientUsed 收到的「" + tid
                                    + "」不是营养片，拒绝消耗");
                    return;
                }
                int n = ModData.GetInt(NutrientCounterKey, 0) + 1;
                if (n >= NutrientPerLevel)
                {
                    int level = Math.Min(SpeedMaxLevels, ModData.GetInt(NutrientLevelKey, 0) + 1);
                    ModData.SetInt(NutrientLevelKey, level);
                    ModData.SetInt(NutrientCounterKey, 0);
                    StartingPerkContent.ConsumeUpgradeMaterial(tablet);
                    PlayUpgradeSound();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：" + NutrientPerLevel + " 张营养片改造 → 生长速度 "
                              + GrowthSpeed() + "（" + (level * NutrientPerLevel) + "/" + NutrientTotal + "）");
                }
                else
                {
                    ModData.SetInt(NutrientCounterKey, n);
                    StartingPerkContent.ConsumeUpgradeMaterial(tablet);
                    PlayUpgradeSound();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：营养片 " + n + "/" + NutrientPerLevel
                              + "（再 " + (NutrientPerLevel - n) + " 张加一级速度，总计 " + NutrientTotal + " 张）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：营养片改造失败 " + e.Message); }
        }

        /// <summary>瓶内营养片总**张数**（按 `unitCount` 叠放累加，不是数格子）。</summary>
        internal static int CountTabletsInBottle(GameItem bottle)
        {
            int total = 0;
            try
            {
                if (bottle == null) return 0;
                var kids = bottle.FindAllChildItems();
                if (kids == null) return 0;
                foreach (var k in kids)
                {
                    if (k == null) continue;
                    if (!string.Equals(k.identifier, NutrientTabletId, StringComparison.Ordinal)) continue;
                    total += Math.Max(1, k.unitCount);
                }
            }
            catch { }
            return total;
        }

        /// <summary>
        /// 从瓶里拿走 <paramref name="want"/> 张，返回实拿张数。
        ///
        /// 2026-12-04（玩家「Viz的大肥鱼」实测）：整瓶路径以前直接 `Destroy()` / 减叠，绕过了原版
        /// `StartingPerkContent.ConsumeUpgradeMaterial`，所以「改装能手」的 20% 免消耗在瓶装路径上
        /// 不触发（单片路径 `OnNutrientUsed` 会经过它）。现在改成**逐张拆出来交给原版消费入口**。
        ///
        /// 依据（反编译核实）：
        ///   · `GameItem.GetSplitItem(1)`（GameItem.cs:1313）**先**把原叠 `unitCount -= 1` 并 `Validate()`，
        ///     **再** `DirectoryMaster.Item(identifier)` 造一张新的、未入栏的 1 张实例返回。所以拆分后
        ///     原叠数量已经扣好，返回的新实例是游离的。
        ///   · `ConsumeUpgradeMaterial`（StartingPerkContent.cs:406）只有 `IsTinkerer() && RNG.Roll(20)`
        ///     （20%）才保留，否则 `Destroy()`。
        ///   · `Destroy()` 只置 `destroyed` 标志（GameItemElement.cs:928-961），**引用不会变成 null**，
        ///     而且 `GameItem` 本来就不是 Unity 对象，`== null` 判不出来；可靠判据是直接读私有字段
        ///     `destroyed`（GameItemElement.cs:57）。
        ///
        /// ⚠ **不能用 `IsDestroyed()` 判**（GameItemElement.cs:954-960）：
        /// <code>
        /// public bool IsDestroyed()
        /// {
        ///     if (!destroyed) return handler == null;
        ///     return true;
        /// }
        /// </code>
        /// null ⇒ `IsDestroyed()` 恒返回 true ⇒ 会把「改装能手保留的那张」误判成已消耗 ⇒ 玩家实际少一张。
        ///
        /// 收进哪个槽都受 `mayInventoryAddItemFunc`/槽位影响，不能保证。改用最稳的还原法：
        ///
        /// 每张都算「已用」（`taken++`）：升级进度看的是用了几张，改装能手只决定材料留不留。
        /// </summary>
        private static int TakeTabletsFromBottle(GameItem bottle, int want)
        {
            int taken = 0;
            try
            {
                if (bottle == null || want <= 0) return 0;
                var kids = bottle.FindAllChildItems();
                if (kids == null) return 0;
                foreach (var k in kids)
                {
                    if (want - taken <= 0) break;
                    if (k == null) continue;
                    if (!string.Equals(k.identifier, NutrientTabletId, StringComparison.Ordinal)) continue;

                    int need = Math.Min(Math.Max(1, k.unitCount), want - taken);
                    for (int i = 0; i < need; i++)
                    {
                        // 「改装能手」按原版同一口径判：保住这张就不扣（进度照算）。
                        // 判据与 StartingPerkContent.ConsumeUpgradeMaterial 内联那句一致：
                        //   if (!StartingPerk.IsTinkerer() || !RNG.Roll(20)) material.Destroy();
                        // 这里自己判、自己扣，不调原版入口，也不用反射读 destroyed 私有字段
                        // —— AccessTools.FieldRefAccess 会被 mod 扫描器判成 reflection-external
                        // （0.9.807 玩家侧「未声明的权限：通过反射访问系统和引擎的内部实现」事故）。
                        bool keep = false;
                        try { keep = StartingPerk.IsTinkerer() && RNG.Roll(20); } catch { keep = false; }
                        if (keep) { taken++; continue; }

                        int remaining = Math.Max(1, k.unitCount);
                        if (remaining > 1)
                        {
                            try { k.unitCount = remaining - 1; k.Validate(); taken++; } catch { }
                        }
                        else
                        {
                            try { k.Destroy(); taken++; } catch { }
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：从瓶里取营养片失败 " + e.Message); }
            return taken;
        }

        /// <summary>
        /// **拖「瓶子」**做生长速度改造（owner 2026-11-28）：
        ///   · 数瓶内总张数（叠放按 `unitCount` 累加）；
        ///   · 每 10 张一级、总上限 80 张（= 8 级 = 速度 12）；
        ///   · **只吃需要的那部分**，超出 80 的留在瓶里；空瓶不销毁；
        ///   · 瓶是空的 → 提示一句（键 `dsp_hydro_bottle_empty`）。
        /// </summary>
        internal static void OnTabletBottleUsed(GameItem bottle)
        {
            try
            {
                if (!Active || bottle == null) return;
                int inBottle = CountTabletsInBottle(bottle);
                if (inBottle <= 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：瓶子里没有营养片（" + bottle.identifier + "）");
                    try
                    {
                        if (StoreUIManager.Instance != null)
                        {
                            string msg = Txt.Get(BottleEmptyKey);
                            if (string.IsNullOrEmpty(msg) || msg == BottleEmptyKey) msg = "瓶子里没有营养片。";
                            StoreUIManager.Instance.Notify(msg);
                        }
                    }
                    catch { }
                    return;
                }

                int used = NutrientUsed();                 // 0..79（level*10 + counter）
                int room = Math.Max(0, NutrientTotal - used);
                if (room <= 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：生长速度已满（" + NutrientTotal + " 张），不再消耗");
                    return;
                }

                int want = Math.Min(inBottle, room);
                int taken = TakeTabletsFromBottle(bottle, want);
                if (taken <= 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：瓶子里的营养片取不出来（" + bottle.identifier + "）");
                    return;
                }

                int nowUsed = used + taken;
                int level = Math.Min(SpeedMaxLevels, nowUsed / NutrientPerLevel);
                int counter = nowUsed - level * NutrientPerLevel;
                try
                {
                    ModData.SetInt(NutrientLevelKey, level);
                    ModData.SetInt(NutrientCounterKey, counter);
                }
                catch { }

                PlayUpgradeSound();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：从瓶子消耗 " + taken + " 张营养片（瓶内原有 " + inBottle
                          + "，剩余留瓶 " + (inBottle - taken) + "）→ 生长速度 " + GrowthSpeed()
                          + "（" + nowUsed + "/" + NutrientTotal + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：瓶子改造失败 " + e.Message); }
        }

        // ---- 营养片「用在龙头上」的委托（原版营养片**没有任何 target 钩子**，所以由我们自己挂，见 HydroNutrientTablet.cs） ----
        private static Func<GameItem, GameItem, bool> _tabletCan;
        private static Action<GameItem, GameItem> _tabletOn;
        private static bool _tabletBuilt;
        private static readonly HashSet<GameItem> _tabletHooked = new HashSet<GameItem>();

        // ---- 目标侧（水龙头/纸条）的升级物资委托：见 EnsureTabletTargetHooks 的说明 ----
        private static Func<GameItem, GameItem, bool> _tabletTargetMay;
        private static Action<GameItem, GameItem> _tabletTargetOn;
        private static bool _tabletTargetBuilt;

        /// <summary>同帧去重：防止「物品自身那侧」与「目标侧」两条路都触发时重复消耗。</summary>
        private static GameItem _lastConsumedTablet;
        private static int _lastConsumedFrame = -1;

        /// <summary>
        /// 给一张营养片挂「可以拖到水龙头上做改造」的三个委托（幂等：按**委托链引用比较**去重）。
        /// 由 `HydroNutrientTablet` 在物品创建时调用；照 UniversalLiquid 给努特加挂用法的那套写法。
        /// </summary>
        internal static void AttachTabletHooks(GameItem tablet)
        {
            try
            {
                if (!PerkOn || tablet == null) return;
                // 单片与**瓶子**都接（瓶子走 OnTabletBottleUsed，按张数折算）
                bool isTablet = string.Equals(tablet.identifier, NutrientTabletId, StringComparison.Ordinal);
                bool isBottle = string.Equals(tablet.identifier, NutrientBottleId, StringComparison.Ordinal);
                if (!isTablet && !isBottle) return;
                // ⚠ 2026-12-22 P2 技术债（DEL-2）：这里原先只有 `if (_tabletHooked.Contains(tablet)) return;`
                //   这一道判重，而 `ResetSession()` 会 `_tabletHooked.Clear()`（:2921 一带）。
                //   读档 / 换天后 `SweepTablets` 再扫到**同一片实例**时，`Contains` 已经放行 ⇒ 旧的
                //   `Delegate.Combine` 再叠一份 ⇒ `onThisTargetItemFunc` 里出现两份 `_tabletOn`
                //   ⇒ 一次拖拽 `ConsumeTablet` 跑两遍，连扣两张营养片。
                //   现在判重下沉到下面的 `AddUnique`（对委托链 `GetInvocationList()` 逐项比较）。
                //   `_tabletCan`/`_tabletOn` 由 `_tabletBuilt` 只建一次、之后从不重新赋值 ⇒ 字段里
                //   始终是**同一个委托实例**（无捕获静态 lambda），`Delegate.Equals` 按「目标 + 方法」
                //   比对必然命中，所以不需要为了可比对把它改成具名方法。
                if (!_tabletBuilt)
                {
                    // 落点放宽（#29 玩家 Boomerl4「营养片放不进去」）：水龙头**和**水培纸条都算改造目标。
                    // 玩家不一定会把营养片拖到水龙头上 —— 纸条才是水培的「机器」，两边都收。
                    _tabletCan = (src, target) =>
                    {
                        try { return PerkOn && CanUpgradeSpeed() && (IsFaucet(target) || IsHydroManual(target)); }
                        catch { return false; }
                    };
                    _tabletOn = (src, target) => ConsumeTablet(src, target);
                    _tabletBuilt = true;
                }
                // ⚠ 2026-11-28（程序审计 · #29 复因）：**必须同时挂 may + can + on 三个**。
                //   游戏的拖拽判定是 `MayTarget(target) && CanTarget(target)`：
                //   `MayTarget` 读 `mayThisTargetItemFunc`（GameItem.cs:1016，BoolReduceOR）、
                //   `CanTarget` 读 `canThisTargetItemFunc`（:1059）。只挂 can 不挂 may 时，
                //   `MayTarget` 恒为 false（哑委托默认值）⇒ `false && can` = false ⇒ **根本拖不到龙头上**。
                //   对照 `UniversalLiquid.Apply`（UniversalLiquid.cs:159-161）给努特加挂的也是这三个。
                tablet.mayThisTargetItemFunc = AddUnique(tablet.mayThisTargetItemFunc, _tabletCan);
                tablet.canThisTargetItemFunc = AddUnique(tablet.canThisTargetItemFunc, _tabletCan);
                tablet.onThisTargetItemFunc = AddUnique(tablet.onThisTargetItemFunc, _tabletOn);
                // 只作「本会话补挂过哪些实例」的记账 + 换档时清理旧存档死引用；**不再是判重依据**。
                _tabletHooked.Add(tablet);
            }
            catch { }
        }

        /// <summary>统一入口：把升级物资「用在」水龙头/纸条上（同帧只吃一次）。</summary>
        private static void ConsumeTablet(GameItem src, GameItem target)
        {
            try
            {
                if (src == null || target == null) return;
                if (!PerkOn) return;
                if (!(IsFaucet(target) || IsHydroManual(target))) return;

                // ⚠⚠ 2026-12-13 P0（玩家 Gwyncerbin / Dr.Kokodayo / FearlessReynald / 沉默乐队 / 科学灰骑士 /
                //   名字都是浮云 / Seraphim 同时报）：「把水瓶拖到水管接水，瓶子直接没了」
                //   「新版本水管会将所有装水容器视为营养片并将其销毁，在生长速度满 80 前无法取水」
                //   「水箱也被没收」。
                //
                //   根因（两个改动叠加）：
                //     ① `EnsureTabletTargetHooks` 给**水龙头/纸条**挂了目标侧委托，而它的 may 判据
                //        `_tabletTargetMay` 只校验「目标是龙头/纸条 + 还没吃满 80 张」，
                //        **没有校验来源是不是营养片** ⇒ 任何东西拖上去都能通过悬停判定；
                //     ② 这里原先只区分「营养片瓶 / 其它」，`else` 分支无条件调 `OnNutrientUsed(src)`，
                //        而 `OnNutrientUsed` 不看来源是什么、直接 `ConsumeUpgradeMaterial(tablet)` 销毁。
                //   于是水瓶 / 水箱 / 任何装水容器（甚至别的材料）一拖上龙头就被当营养片吃掉 ——
                //   玩家连水都接不了。
                //
                //   修法：来源改成**严格白名单**——只认 `nutrient_tablet`（单片）与
                //   `nutrient_tablet_container`（营养片瓶）；其它一律直接 return，什么都不做、不销毁。
                //   这也是这条交互从一开始就该有的判据（营养片/瓶之外没有任何东西属于「改造材料」）。
                string id = null;
                try { id = src.identifier; } catch { return; }
                if (string.Equals(id, NutrientBottleId, StringComparison.Ordinal))
                {
                    // 瓶子：先数瓶内张数，空瓶只提示、绝不销毁
                    OnTabletBottleUsed(src);
                    return;
                }
                if (!string.Equals(id, NutrientTabletId, StringComparison.Ordinal))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：拖上来的「" + id + "」不是营养片/营养片瓶，"
                              + "不是改造材料 → 什么都不做（不销毁）");
                    return;
                }

                // 同帧去重：物品自身那侧与目标侧可能都会被调一次
                if (ReferenceEquals(src, _lastConsumedTablet) && Time.frameCount == _lastConsumedFrame) return;
                _lastConsumedTablet = src;
                _lastConsumedFrame = Time.frameCount;

                OnNutrientUsed(src);              // 单片：老路径不变
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：升级物资使用失败 " + e.Message); }
        }

        /// <summary>
        /// 给**目标**（水龙头 / 水培纸条）挂上「接受升级物资」的三个委托，并幂等补回。
        /// ⚠ 为什么必须补目标侧：「更好的水龙头」会把 `_faucet.onItemTargetThisFunc` 置 null
        ///   （FaucetController.cs:3634），而原版撒手时只调目标侧那个字段 ⇒ 只挂物品自身那侧
        ///   会出现「拖得动、松手没反应、也没提示」——玩家 2026-12-13 报的就是这个。
        /// </summary>
        private static void EnsureTabletTargetHooks(GameItem target)
        {
            if (target == null) return;
            try
            {
                if (!IsFaucet(target) && !IsHydroManual(target)) return;
                if (!PerkOn) return;
                if (!_tabletTargetBuilt)
                {
                    _tabletTargetMay = (src, tgt) =>
                    {
                        try
                        {
                            // ⚠⚠ 2026-12-13 P0 回归（我自己 0.9.889 引入）：
                            //   `GameItem.MayTarget/CanTarget` 的 **AND 链**里包含目标侧委托
                            //   （`flag = flag & obj2 & flag3`，见现装 DLL GameItem.cs:1075/1126），
                            //   所以目标侧返回 false 会**否掉整条判定**，不是「不参与」。
                            //   这里以前对非营养片来源返回 false ⇒ 金属锭 / 废金属 / 种子全部被否掉，
                            //   表现为「拖不上水龙头、也没有提示」（玩家报「不能用金属锭扩容」）。
                            //   现在：非营养片来源一律 **true（放行、不表态）**，交给各自的判据去决定。
                            if (src == null || !PerkOn) return true;
                            if (!(IsFaucet(tgt) || IsHydroManual(tgt))) return true;
                            string id = null;
                            try { id = src.identifier; } catch { return true; }
                            bool ok = string.Equals(id, NutrientTabletId, StringComparison.Ordinal)
                                   || string.Equals(id, NutrientBottleId, StringComparison.Ordinal);
                            // ⚠ 2026-12-13 P0：这里**必须**严格只认营养片/营养片瓶。
                            //   以前只有这一句 `if (!ok) return false;` 之后的 return CanUpgradeSpeed()，
                            //   而它上方那一版漏了 `ok` 判断（见 ConsumeTablet 里的详细说明），
                            //   导致任何物品（水瓶/水箱）拖到龙头上都被放行、随后被当营养片销毁。
                            if (!ok) return true;          // 不是改造材料：放行、不表态
                            return CanUpgradeSpeed();      // 是营养片/瓶：满了才拒绝
                        }
                        catch { return false; }
                    };
                    _tabletTargetOn = (src, tgt) => ConsumeTablet(src, tgt);
                    _tabletTargetBuilt = true;
                }
                target.mayItemTargetThisFunc = AddUnique(target.mayItemTargetThisFunc, _tabletTargetMay);
                target.canItemTargetThisFunc = AddUnique(target.canItemTargetThisFunc, _tabletTargetMay);
                target.onItemTargetThisFunc = AddUnique(target.onItemTargetThisFunc, _tabletTargetOn);
            }
            catch { }
        }

        internal const string NutrientTabletId = "nutrient_tablet";
        // ================= 2026-12-30：模组舱 / 模组槽位 =================
        private static string ModuleBayStageTag = "MODULE_UPGRADE_STAGE_INT";
        private const string ModuleBayShape0 = "10000010001000001110000010001000001"; // 原版 MachineHelper.DEFAULT_MODULE_BAY_CONFIG（7×5，26 格可用）
        private const string ModuleBayShape1 = "10000010000000000000000000001000001"; // 原版 MODULE_BAY_1_CONFIG（7×5，31 格可用）
        private const string ModuleBayShape2 = "00000000000000000000000000000000000"; // 原版扩建二级（7×5 全开，35 格可用）
        private static readonly string[] BaseBayTypes = { "MODULE_TYPE_UNIVERSAL", "MODULE_TYPE_HYDROPONIC" };
private static readonly string[] CropModuleTypes = { "MODULE_TYPE_HYDROPONIC" };   // 额外模组槽位只收作物修改模组（和 0.9.1047 的独立槽位口径一致）

        private static void SetupModuleGrid(GameGridInventory grid, string[] allowedTypes, string role, bool singleModule = false)
        {
            try
            {
                if (grid == null) return;
                ContainerHelper.AllowOnlyTaggedItemsOr(grid, allowedTypes, ownedOnly: true);
                try { grid.SetMachineryStyle(); } catch { }
                try { grid.mayInventoryRemoveItemFunc = null; } catch { }   // 模块被放进槽里后可正常取出（原版模块自己的 mayInventoryRemoveItemFunc 仍生效）
                if (singleModule)
                {
                    // 每个额外槽位只接受一个模组：槽里已有模组时不再接受新物品（5 格一行本来也放不下第二个 1×4/1×5 模组，这里把小模组也一起挡住）
                    try
                    {
                        var prev = grid.mayInventoryAddItemFunc;
                        grid.mayInventoryAddItemFunc = (GameItem it, GameInventory inv) =>
                        {
                            try
                            {
                                // 已经在这个槽里的模组允许在槽内挪位/旋转（不是新插入第二个）
                                if (it != null && ReferenceEquals(it.parentInventory, grid))
                                    return prev == null || prev.InvokeAllReduce(it, inv, InvokeFuncExtensions.BoolReduceOR);
                                if (grid.childItems == null || grid.childItems.Count > 0) return false;
                                return prev == null || prev.InvokeAllReduce(it, inv, InvokeFuncExtensions.BoolReduceOR);
                            }
                            catch { return false; }
                        };
                    }
                    catch { }
                }
                // 2026-12-30：模组的性能/品质加成要像原版模组舱一样，在放入/取出时立刻重算（原版 SetupModuleBay 的回调做的就是这个）
                try
                {
                    grid.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(grid.onSlotAddItemEndFunc,
                        (Action<GameItem, GameInventory, SlotMarker>)((it, inv, slot) => { OnModuleGridChanged(grid); }));
                    grid.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(grid.onSlotRemoveItemEndFunc,
                        (Action<GameItem, GameInventory, SlotMarker>)((it, inv, slot) => { OnModuleGridChanged(grid); }));
                }
                catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：初始化模组格失败(" + role + ") " + e.Message); }
        }

        /// <summary>只有属于当前纸条窗口的模组格（原版舱 / 额外槽位）增删模组时才重算标签，避免工厂解码别的窗口时误改当前机器。</summary>
        private static void OnModuleGridChanged(GameGridInventory grid)
        {
            try
            {
                if (grid == null) return;
                bool ours = ReferenceEquals(grid, _moduleBay);
                if (!ours)
                {
                    for (int i = 0; i < MaxModuleSlots; i++)
                        if (ReferenceEquals(grid, _moduleSlots[i])) { ours = true; break; }
                }
                if (ours) RefreshModuleBonuses();
            }
            catch { }
        }

        private static string ModuleBayShapeForStage(int stage)
        {
            return stage <= 0 ? ModuleBayShape0 : (stage == 1 ? ModuleBayShape1 : ModuleBayShape2);
        }

        private static string ModuleSlotRole(int i) { return "dsp_module_slot_" + i; }

        private static int ModuleSlotIndexOfRole(string role)
        {
            if (string.IsNullOrEmpty(role)) return -1;
            const string prefix = "dsp_module_slot_";
            if (!role.StartsWith(prefix, StringComparison.Ordinal)) return -1;
            int idx;
            if (int.TryParse(role.Substring(prefix.Length), out idx) && idx >= 0 && idx < MaxModuleSlots) return idx;
            return -1;
        }

        private static bool IsModuleItem(GameItem it)
        {
            try
            {
                if (it == null) return false;
                if (it.IsTag("MODULE_TAG")) return true;
                return it.IsGameItemType("MODULE") || it.IsGameItemType("HYDROPONIC_MODULE");
            }
            catch { return false; }
        }

        private static bool IsSeedItem(GameItem it)
        {
            try { return it != null && (it.IsTag("SEED") || it.IsTag("GROWING_TAG")); }
            catch { return false; }
        }

        /// <summary>
        /// 每个额外模组槽位 = **独立的一张** 5 格宽 × 1 行网格（不是原版模组舱那张网格的一部分）。
        /// 只收作物修改模组（MODULE_TYPE_HYDROPONIC），且只允许放一个模组。
        /// </summary>
        private static GameGridInventory NewModuleSlotGrid(int i)
        {
            var g = new GameGridInventory(ModuleSlotWidth, ModuleSlotHeight);
            SetupModuleGrid(g, CropModuleTypes, ModuleSlotRole(i), singleModule: true);
            return g;
        }

        /// <summary>额外槽位自己的小面板：标题栏（「模组槽位」本地化文本）+ 外框 + 独立 intake + 5 格网格。</summary>
        private static MachineryPanel NewModuleSlotPanel(int i, GameGridInventory g)
        {
            string label = null;
            try { label = Txt.Get(ModuleSlotLabelKey); } catch { label = null; }
            if (string.IsNullOrEmpty(label) || label == ModuleSlotLabelKey) label = "Module Slot";
            return MachineHelper.Panel(label, g, ModuleSlotRole(i));
        }

        /// <summary>0.9.1047/1048 旧档解码兼容用的 1×5 竖槽（隐藏）：只在「旧布局存档」的工厂窗口里保留在输出面板之后，
        /// 让旧存档的存储格下标对得上；Adopt 迁移时把里面的模组搬进新的独立 5 格槽位并把这个面板摘掉。</summary>
        private static MachineryPanel NewLegacyCompatStrip(int i)
        {
            var g = new GameGridInventory(1, 5);
            SetupModuleGrid(g, CropModuleTypes, "legacy-compat");
            var p = MachineHelper.Panel("", g, ModuleSlotRole(i));
            try { p.SetHidden(true); } catch { }
            return p;
        }

        private static bool HasNewModuleLayout()
        {
            try { return ModData.GetInt(ModuleLayoutKey, 0) >= ModuleLayoutVersion; } catch { return false; }
        }

        /// <summary>
        /// 0.9.1046 及以前的窗口只有「种子 / 输出」两块面板。0.9.1047 起工厂重建出来的窗口在中间插了模组舱，
        /// SaveManager 按存储格 BFS 下标还原物品 → 老档的产出会落进模组舱、种子槽的工作格会落进产出格/旧槽位格。
        /// 特征：原版模组舱里出现不是模组的东西，或旧独立槽位（隐藏兼容格）里出现不是模组的东西。
        /// 正常的 0.9.1047/1048 存档只有模组会在这两种格里 → 不会误触发。
        /// </summary>
        private static bool LegacyWindowShifted(MachineryPanelRow row)
        {
            try
            {
                var bay = _moduleBay;
                if (bay != null && bay.childItems != null)
                    for (int i = 0; i < bay.childItems.Count; i++)
                        if (!IsModuleItem(bay.childItems[i])) return true;
                for (int i = 0; i < MaxModuleSlots; i++)
                {
                    var g = PanelContent(row, ModuleSlotRole(i)) as GameGridInventory;
                    if (g == null || g.childItems == null) continue;
                    for (int j = 0; j < g.childItems.Count; j++)
                        if (!IsModuleItem(g.childItems[j])) return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 老布局存档的存档下标错位修复（只在 LegacyWindowShifted 为真时跑）：把窗口里的物品按类别重新归位 ——
        /// 模组 → 原版模组舱；种子 → 种子槽（空槽按顺序）；其余（产出）→ 输出斗。全部都只是搬位置，不销毁；
        /// 真放不进去的退回玩家物品栏（ModHelper.MoveItemToInventory）。
        /// </summary>
        private static void RepairLegacyWindowLayout(MachineryPanelRow row)
        {
            try
            {
                if (row == null || _moduleBay == null || _output == null || _slots == null) return;
                if (!LegacyWindowShifted(row)) return;

                var all = new List<GameItem>();
                var seen = new HashSet<GameItem>();
                for (int i = 0; i < _slots.Length; i++)
                {
                    var sl = _slots[i];
                    var c = sl != null ? sl.childItem : null;
                    if (c != null && seen.Add(c)) all.Add(c);
                }
                for (int i = 0; i < MaxModuleSlots; i++)
                {
                    var g = PanelContent(row, ModuleSlotRole(i)) as GameGridInventory;
                    if (g == null || g.childItems == null) continue;
                    for (int j = 0; j < g.childItems.Count; j++) { var it = g.childItems[j]; if (it != null && seen.Add(it)) all.Add(it); }
                }
                if (_moduleBay.childItems != null)
                    for (int j = 0; j < _moduleBay.childItems.Count; j++) { var it = _moduleBay.childItems[j]; if (it != null && seen.Add(it)) all.Add(it); }
                if (_output.childItems != null)
                    for (int j = 0; j < _output.childItems.Count; j++) { var it = _output.childItems[j]; if (it != null && seen.Add(it)) all.Add(it); }
                if (all.Count == 0) return;

                var seeds = new List<GameItem>();
                var modules = new List<GameItem>();
                var others = new List<GameItem>();
                for (int i = 0; i < all.Count; i++)
                {
                    var it = all[i];
                    if (IsModuleItem(it)) modules.Add(it);
                    else if (IsSeedItem(it)) seeds.Add(it);
                    else others.Add(it);
                }

                // 先把这些容器里的东西全部腾出来，否则目标被旧内容占着会放不进去
                for (int i = 0; i < all.Count; i++)
                {
                    try { var p = all[i].parentInventory; if (p != null) p.Expel(all[i]); } catch { }
                }

                var failed = new List<GameItem>();
                for (int j = 0; j < seeds.Count; j++)
                {
                    var seed = seeds[j];
                    bool placed = false;
                    for (int i = 0; i < _slots.Length && !placed; i++)
                    {
                        var sl = _slots[i];
                        if (sl == null || sl.childItem != null) continue;
                        try { placed = GraphUtils.TryAcceptAll(sl, seed) == 0; } catch { placed = false; }
                    }
                    if (!placed) failed.Add(seed);
                }
                for (int j = 0; j < modules.Count; j++)
                {
                    bool placed = false;
                    try { placed = GraphUtils.TryAcceptAll(_moduleBay, modules[j]) == 0; } catch { placed = false; }
                    if (!placed) failed.Add(modules[j]);
                }

                var oldFilter = _output.mayInventoryAddItemFunc;
                try
                {
                    _output.mayInventoryAddItemFunc = (GameItem _a, GameInventory _b) => true;
                    for (int j = 0; j < others.Count; j++)
                    {
                        bool placed = false;
                        try { placed = GraphUtils.TryAcceptAll(_output, others[j]) == 0; } catch { placed = false; }
                        if (!placed) failed.Add(others[j]);
                    }
                }
                finally { try { _output.mayInventoryAddItemFunc = oldFilter; } catch { } }

                for (int j = 0; j < failed.Count; j++) { try { ModHelper.MoveItemToInventory(failed[j]); } catch { } }

                DiagSwitch.Log(Plugin.LogTag + " 水管水培：旧版布局存档 → 按类别归位：种子 " + seeds.Count + "、模组 " + modules.Count
                          + "、产出 " + others.Count + "；退回物品栏 " + failed.Count + " 件");
                try { _window.Validate(); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：旧布局归位失败 " + e.Message); }
        }

        /// <summary>
        /// 2026-12-31：让「模组被使用」这一拍真的发生（原版 `MachineHelper.OnMachineActioned`）。
        ///
        /// 玩家反馈「自学习模组不生效」：学习算法（`MODULE_EFFECT_LEARNING_ALGORITHM`）的加成
        /// 不是常驻的 —— `InitLearningAlgo` 把基础加成清零，只在每次 `onUsedAction` 时 +1
        /// （直到 2 倍上限）。原版水培每晚 `GrowOneCycle` 里会调 `MachineHelper.OnMachineActioned`，
        /// 我们这条自制纸条机器只算了 `ComputeAllModuleTempStat`/`ComputeModuleEffect`，
        /// 从没触发过 `ActivateOnUseAction` ⇒ 学习模组永远停在 0%。
        /// 这里按模组所在网格逐个走原版入口（大模组舱 + 每个额外单格槽），末尾再刷一次汇总。
        /// </summary>
        internal static void ActivateModuleUse(GameItem machine)
        {
            try
            {
                if (!PerkOn || machine == null) return;
                var grids = new List<GameInventory>();
                if (_moduleBay != null) grids.Add(_moduleBay);
                for (int i = 0; i < MaxModuleSlots; i++)
                {
                    var g = _moduleSlots[i];
                    if (g != null) grids.Add(g);
                }
                for (int i = 0; i < grids.Count; i++)
                {
                    try { MachineHelper.OnMachineActioned(machine, grids[i]); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组使用结算失败 " + e.Message); }
                }
                RefreshModuleBonuses(machine);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组使用入口失败 " + e.Message); }
        }

        /// <summary>本水培仪全部模组：原版大模组舱 + 各个独立的额外模组槽位。供收获上下文与原版钩子使用。</summary>
        internal static List<GameItem> CollectModules()
        {            var list = new List<GameItem>();
            try
            {
                var bay = _moduleBay;
                if (bay != null && bay.childItems != null)
                {
                    for (int i = 0; i < bay.childItems.Count; i++)
                    {
                        var it = bay.childItems[i];
                        if (it != null) list.Add(it);
                    }
                }
                for (int s = 0; s < MaxModuleSlots; s++)
                {
                    var g = _moduleSlots[s];
                    if (g == null || g.childItems == null) continue;
                    for (int i = 0; i < g.childItems.Count; i++)
                    {
                        var it = g.childItems[i];
                        if (it != null) list.Add(it);
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>把原版大模组舱的形状同步到它的扩建阶段（0/1/2 级，始终是独立的 7×5 网格；额外槽位不在这张网格里）。</summary>
        private static void ApplyModuleBayShape()
        {
            try
            {
                var bay = _moduleBay;
                if (bay == null) return;
                int stage = 0;
                try { if (_manual != null) stage = _manual.GetTagReadonly(ModuleBayStageTag).GetInt(); } catch { }
                stage = Math.Max(0, Math.Min(2, stage));
                try { bay.SetShape(ModuleBayShapeForStage(stage), ModuleZoneWidth); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组舱 SetShape 失败 " + e.Message); }
                try { bay.Validate(); } catch { }
            }
            catch { }
        }

        /// <summary>模组是否整块都落在原版大模组舱的 5 行形状内（旧 0.9.1048 单网格里的额外行是 y≥5 的）。</summary>
        private static bool ModuleInsideBaseBay(GameItem it)
        {
            try
            {
                var sh = it.modifiedShape;
                if (sh == null) return false;
                return sh.minY >= 0 && sh.minY + sh.height <= 5;
            }
            catch { return false; }
        }

        private static bool TryAcceptModuleIntoSlot(GameGridInventory slot, GameItem it)
        {
            try
            {
                if (slot == null || it == null) return false;
                if (slot.childItems != null && slot.childItems.Count > 0) return false;
                return GraphUtils.TryAcceptAll(slot, it) == 0;
            }
            catch { return false; }
        }

        /// <summary>发现窗口里的模组区引用：新布局的「模组」面板内容是一个纵向 MachineryStack（原版舱 + 各独立槽位）；旧布局是一张网格。</summary>
        private static void DiscoverModuleZone(MachineryPanelRow row)
        {
            _moduleBay = null;
            _moduleZoneStack = null;
            _moduleZoneRoot = null;
            _moduleSlotBoxes = new MachineryPanel[MaxModuleSlots];
            _moduleSlots = new GameGridInventory[MaxModuleSlots];
            try
            {
                if (row == null) return;
                var content = PanelContent(row, "module");
                _moduleZoneRoot = content;
                if (content is MachineryStack)
                {
                    var stack = (MachineryStack)content;
                    _moduleZoneStack = stack;
                    var els = stack.elements;
                    for (int k = 0; k < els.Count; k++)
                    {
                        var el = els[k];
                        if (_moduleBay == null)
                        {
                            var intake = el as MachineryIntake;
                            if (intake != null && intake.content is GameGridInventory)
                            {
                                _moduleBay = (GameGridInventory)intake.content;
                                continue;
                            }
                        }
                        var mp = el as MachineryPanel;
                        if (mp == null) continue;
                        int idx = ModuleSlotIndexOfRole(mp.role);
                        if (idx < 0) continue;
                        PixelElement inner = mp.content;
                        var intake2 = inner as MachineryIntake;
                        if (intake2 != null) inner = intake2.content;
                        var sg = inner as GameGridInventory;
                        if (sg != null) { _moduleSlots[idx] = sg; _moduleSlotBoxes[idx] = mp; }
                    }
                }
                else if (content is MachineryIntake)
                {
                    var mi = (MachineryIntake)content;
                    _moduleBay = mi.content as GameGridInventory;
                }
                else if (content is GameGridInventory)
                {
                    _moduleBay = (GameGridInventory)content;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：识别模组区失败 " + e.Message); }
        }

        /// <summary>把当前窗口的模组区改成新布局：一个「模组」面板里纵向堆叠 —— 上面是原版模组舱（带 intake），下面每个额外槽位是独立的小面板（标题栏 + 外框 + 自己的 5 格网格）。</summary>
        private static void BuildModuleStack(MachineryPanelRow row)
        {
            if (row == null || _moduleBay == null) return;
            int want = Math.Min(MaxModuleSlots, Math.Max(0, ModuleSlotCount()));
            var stack = new MachineryStack(true, 8);
            try { stack.SetAlign(MachineryStack.Align.Center); } catch { }
            stack.Add(new MachineryIntake(_moduleBay));
            var boxes = new MachineryPanel[MaxModuleSlots];
            var grids = new GameGridInventory[MaxModuleSlots];
            for (int i = 0; i < want; i++)
            {
                var g = _moduleSlots[i];
                if (g == null) g = NewModuleSlotGrid(i);
                grids[i] = g;
                var box = NewModuleSlotPanel(i, g);
                boxes[i] = box;
                stack.Add(box);
            }
            var panel = row.GetPanel("module");
            if (panel == null)
            {
                panel = MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_module", "Module"), stack, "module");
                try { row.Add(panel); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：补建模组面板失败 " + e.Message); }
            }
            else
            {
                try { panel.SetContent(stack); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：替换模组面板内容失败 " + e.Message); }
            }
            _moduleZoneStack = stack;
            _moduleZoneRoot = stack;
            for (int i = 0; i < MaxModuleSlots; i++) { _moduleSlots[i] = grids[i]; _moduleSlotBoxes[i] = boxes[i]; }
            try { stack.Validate(); } catch { }
        }

        /// <summary>
        /// 0.9.1047/1048 旧存档的模组区迁移（Adopt 里调用一次）：
        ///  - 旧独立 1×5 竖槽里的模组、旧输出斗里错位的模组、旧 0.9.1048 单网格下方额外行（y≥5）里的模组 → 搬进新的独立 5 格槽位；
        ///  - 原版大模组舱里原本就在 5 行之内的模组保持不动；形状设回原版阶段形状；
        ///  - 摘掉旧的隐藏兼容槽位面板，把「模组」面板内容换成新的纵向堆叠；然后写入布局版本号，之后按新顺序存档。
        /// 只搬模组；非模组留给 RepairLegacyWindowLayout，绝不销毁玩家物品。
        /// </summary>
        private static void MigrateModuleLayout(MachineryPanelRow row)
        {
            try
            {
                if (row == null || _moduleBay == null) return;
                if (PanelContent(row, "module") is MachineryStack) { DiscoverModuleZone(row); return; }
                int want = Math.Min(MaxModuleSlots, Math.Max(0, ModuleSlotCount()));
                var moved = new List<GameItem>();
                var origin = new List<int>();

                // 1) 旧独立槽位（0.9.1047 是显示着的 1×5 竖槽；0.9.1048 是隐藏的兼容格）
                for (int i = 0; i < MaxModuleSlots; i++)
                {
                    var panel = row.GetPanel(ModuleSlotRole(i));
                    if (panel == null) continue;
                    var g = PanelContent(row, ModuleSlotRole(i)) as GameGridInventory;
                    bool stripLeftover = false;
                    if (g != null && g.childItems != null)
                    {
                        var snapshot = new List<GameItem>(g.childItems);
                        for (int j = 0; j < snapshot.Count; j++)
                        {
                            var it = snapshot[j];
                            if (it == null || !IsModuleItem(it)) continue;
                            bool ok = false;
                            try { ok = g.Expel(it); } catch { ok = false; }
                            if (ok) { moved.Add(it); origin.Add(i); }
                        }
                        stripLeftover = g.childItems.Count > 0;   // 还有非模组/搬不动的：面板先保留（隐藏），绝不把物品带出窗口存储
                    }
                    if (stripLeftover)
                    {
                        try { panel.SetHidden(true); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：旧模组槽位 " + i + " 还有 " + g.childItems.Count + " 件未搬走，面板先保留");
                    }
                    else { try { row.Detach(panel); } catch { } }
                }

                // 2) 输出斗里的模组（0.9.1047 最后一条额外槽位在旧下标下会解到输出斗）
                if (_output != null && _output.childItems != null)
                {
                    var snapshot = new List<GameItem>(_output.childItems);
                    for (int j = 0; j < snapshot.Count; j++)
                    {
                        var it = snapshot[j];
                        if (it == null || !IsModuleItem(it)) continue;
                        bool ok = false;
                        try { ok = _output.Expel(it); } catch { ok = false; }
                        if (ok) { moved.Add(it); origin.Add(-1); }
                    }
                }

                // 3) 旧 0.9.1048 单网格：位于下方额外行（y≥5）的模组要挪出来，原版舱 5 行内的保持不动
                if (_moduleBay.childItems != null)
                {
                    var snapshot = new List<GameItem>(_moduleBay.childItems);
                    for (int j = 0; j < snapshot.Count; j++)
                    {
                        var it = snapshot[j];
                        if (it == null || !IsModuleItem(it)) continue;
                        if (ModuleInsideBaseBay(it)) continue;
                        bool ok = false;
                        try { ok = _moduleBay.Expel(it); } catch { ok = false; }
                        if (ok) { moved.Add(it); origin.Add(-1); }
                    }
                }

                // 4) 按当前电子元件进度建独立的 5 格槽位
                for (int i = 0; i < MaxModuleSlots; i++) _moduleSlots[i] = null;
                for (int i = 0; i < want; i++) _moduleSlots[i] = NewModuleSlotGrid(i);

                // 5) 放回：优先放回原来的第 i 个槽位；否则任意空槽；再不行退回原版舱；最后退物品栏
                int inSlots = 0, inBay = 0, inInv = 0;
                for (int k = 0; k < moved.Count; k++)
                {
                    var it = moved[k];
                    int target = origin[k];
                    bool placed = false;
                    if (target >= 0 && target < want) placed = TryAcceptModuleIntoSlot(_moduleSlots[target], it);
                    if (!placed)
                        for (int i = 0; i < want && !placed; i++)
                            placed = TryAcceptModuleIntoSlot(_moduleSlots[i], it);
                    if (placed) { inSlots++; continue; }
                    try { placed = GraphUtils.TryAcceptAll(_moduleBay, it) == 0; } catch { placed = false; }
                    if (placed) { inBay++; continue; }
                    inInv++;
                    try { ModHelper.MoveItemToInventory(it); } catch { }
                }

                // 6) 换成新布局
                BuildModuleStack(row);
                if (_moduleZoneStack != null)
                {
                    try { ModData.SetInt(ModuleLayoutKey, ModuleLayoutVersion); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：模组区迁移到独立槽位布局：额外槽位 " + want + " 个，搬入槽位 " + inSlots
                              + " 件、退回原版舱 " + inBay + " 件、退回物品栏 " + inInv + " 件");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：迁移旧模组区失败 " + e.Message); }
        }

        private static bool StackHasElement(MachineryStack stack, PixelElement el)
        {
            try
            {
                if (stack == null || el == null) return false;
                var els = stack.elements;
                for (int i = 0; i < els.Count; i++) if (ReferenceEquals(els[i], el)) return true;
            }
            catch { }
            return false;
        }

        private static bool WindowItemsMisplaced(MachineryPanelRow row)
        {
            try
            {
                if (_moduleBay != null && _moduleBay.childItems != null)
                    for (int i = 0; i < _moduleBay.childItems.Count; i++)
                        if (!IsModuleItem(_moduleBay.childItems[i])) return true;
                for (int s = 0; s < MaxModuleSlots; s++)
                {
                    var g = _moduleSlots[s];
                    if (g == null || g.childItems == null) continue;
                    for (int i = 0; i < g.childItems.Count; i++)
                        if (!IsModuleItem(g.childItems[i])) return true;
                }
                if (_output != null && _output.childItems != null)
                    for (int i = 0; i < _output.childItems.Count; i++)
                        if (IsModuleItem(_output.childItems[i])) return true;
                if (_slots != null)
                    for (int i = 0; i < _slots.Length; i++)
                    {
                        var sl = _slots[i];
                        if (sl != null && sl.childItem != null && !IsSeedItem(sl.childItem)) return true;
                    }
                return false;
            }
            catch { return false; }
        }

        /// <summary>新布局下的安全网：只在发现物品明显落错格时（例如旧版本残留）按类别挪回：模组 → 槽位/原版舱，产出 → 输出斗，绝不销毁。</summary>
        private static void RepairWindowMisplacement(MachineryPanelRow row)
        {
            try
            {
                if (row == null || _moduleBay == null || _output == null) return;
                if (!WindowItemsMisplaced(row)) return;

                var moved = new List<GameItem>();
                var origin = new List<int>();   // >=0: 来自槽位 s；-2: 来自原版舱；-1: 来自输出斗
                if (_moduleBay.childItems != null)
                {
                    var snapshot = new List<GameItem>(_moduleBay.childItems);
                    for (int j = 0; j < snapshot.Count; j++)
                    {
                        var it = snapshot[j];
                        if (it == null) continue;
                        bool ok = false;
                        try { ok = _moduleBay.Expel(it); } catch { ok = false; }
                        if (ok) { moved.Add(it); origin.Add(-2); }
                    }
                }
                for (int s = 0; s < MaxModuleSlots; s++)
                {
                    var g = _moduleSlots[s];
                    if (g == null || g.childItems == null) continue;
                    var snapshot = new List<GameItem>(g.childItems);
                    for (int j = 0; j < snapshot.Count; j++)
                    {
                        var it = snapshot[j];
                        if (it == null) continue;
                        bool ok = false;
                        try { ok = g.Expel(it); } catch { ok = false; }
                        if (ok) { moved.Add(it); origin.Add(s); }
                    }
                }
                if (_output.childItems != null)
                {
                    var snapshot = new List<GameItem>(_output.childItems);
                    for (int j = 0; j < snapshot.Count; j++)
                    {
                        var it = snapshot[j];
                        if (it == null || !IsModuleItem(it)) continue;
                        bool ok = false;
                        try { ok = _output.Expel(it); } catch { ok = false; }
                        if (ok) { moved.Add(it); origin.Add(-1); }
                    }
                }

                var failed = new List<GameItem>();
                int want = Math.Min(MaxModuleSlots, Math.Max(0, ModuleSlotCount()));
                for (int k = 0; k < moved.Count; k++)
                {
                    var it = moved[k];
                    int from = origin[k];
                    bool placed = false;
                    if (IsSeedItem(it))
                    {
                        // 种子绝不进产出斗：先放回空种子槽（原槽位优先）
                        if (from >= 0 && from < _slots.Length && _slots[from] != null && _slots[from].childItem == null)
                        {
                            try { placed = GraphUtils.TryAcceptAll(_slots[from], it) == 0; } catch { placed = false; }
                        }
                        for (int i = 0; i < _slots.Length && !placed; i++)
                        {
                            var sl = _slots[i];
                            if (sl == null || sl.childItem != null) continue;
                            try { placed = GraphUtils.TryAcceptAll(sl, it) == 0; } catch { placed = false; }
                        }
                    }
                    else if (IsModuleItem(it))
                    {
                        bool crop = false;
                        try { crop = it.IsTag("MODULE_TYPE_HYDROPONIC"); } catch { }
                        if (from == -2)
                        {
                            // 原本就在原版大模组舱里的：先放回原版舱（保持原版舱的模组不被挤到额外槽位）
                            try { placed = GraphUtils.TryAcceptAll(_moduleBay, it) == 0; } catch { placed = false; }
                        }
                        if (!placed && crop && from >= 0 && from < want) placed = TryAcceptModuleIntoSlot(_moduleSlots[from], it);
                        if (!placed && from != -2)
                        {
                            try { placed = GraphUtils.TryAcceptAll(_moduleBay, it) == 0; } catch { placed = false; }
                        }
                        if (!placed && crop)
                            for (int i = 0; i < want && !placed; i++)
                                placed = TryAcceptModuleIntoSlot(_moduleSlots[i], it);
                    }
                    else
                    {
                        var oldFilter = _output.mayInventoryAddItemFunc;
                        try
                        {
                            _output.mayInventoryAddItemFunc = (GameItem _a, GameInventory _b) => true;
                            placed = GraphUtils.TryAcceptAll(_output, it) == 0;
                        }
                        catch { placed = false; }
                        finally { try { _output.mayInventoryAddItemFunc = oldFilter; } catch { } }
                    }
                    if (!placed) failed.Add(it);
                }
                for (int j = 0; j < failed.Count; j++) { try { ModHelper.MoveItemToInventory(failed[j]); } catch { } }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：窗口物品错位 → 已归位，搬动 " + moved.Count + " 件，退回物品栏 " + failed.Count + " 件");
                try { _window.Validate(); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口物品归位失败 " + e.Message); }
        }

        /// <summary>
        /// 按电子元件进度（ModuleSlotCount）同步模组区：原版大模组舱（独立 7×5 网格，按阶段扩形）在上，
        /// 每个额外槽位是独立的 5 格一行网格，各自一个小面板，用纵向堆叠排在原版舱下方、仍在模组栏这一列里。
        /// </summary>
        internal static void ApplyModuleSlots()
        {
            try
            {
                var w = _window;
                if (w == null) return;
                var row = w.childElement as MachineryPanelRow;
                if (row == null) return;
                if (_moduleBay == null) DiscoverModuleZone(row);

                bool legacy = _moduleZoneStack == null;
                if (legacy)
                {
                    if (_moduleBay == null) return;
                    try { RepairLegacyWindowLayout(row); } catch { }   // 0.9.1046 及以前：存档下标错位 → 按类别归位
                    MigrateModuleLayout(row);                           // 0.9.1047/1048 旧模组区 → 独立槽位新布局
                }
                try { ApplyModuleBayShape(); } catch { }                // 只设原版大模组舱的阶段形状（不再合并额外行）

                int want = Math.Min(MaxModuleSlots, Math.Max(0, ModuleSlotCount()));
                if (_moduleZoneStack != null)
                {
                    var stack = _moduleZoneStack;
                    // 升级后补新槽位：每多 3 个电子元件就多一个独立的 5 格槽位小面板
                    for (int i = 0; i < want; i++)
                    {
                        bool missing = _moduleSlots[i] == null || _moduleSlotBoxes[i] == null || !StackHasElement(stack, _moduleSlotBoxes[i]);
                        if (!missing) continue;
                        if (_moduleSlots[i] == null) _moduleSlots[i] = NewModuleSlotGrid(i);
                        var box = NewModuleSlotPanel(i, _moduleSlots[i]);
                        _moduleSlotBoxes[i] = box;
                        try { stack.Add(box); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：添加额外模组槽位失败 " + e.Message); }
                    }
                    // 正常情况下槽位数只增不减；若有超出当前进度的槽位盒子，摘掉（保留网格对象，不销毁物品）
                    for (int i = want; i < MaxModuleSlots; i++)
                    {
                        var box = _moduleSlotBoxes[i];
                        if (box != null && StackHasElement(stack, box)) { try { stack.Detach(box); } catch { } }
                        _moduleSlotBoxes[i] = null;
                        _moduleSlots[i] = null;
                    }
                    try { stack.Validate(); } catch { }
                }
                else
                {
                    // 新结构没建成（迁移失败）：按当前进度创建新的堆叠（不写布局版本号）
                    if (_moduleBay != null) { try { BuildModuleStack(row); } catch { } }
                }

                // 新布局下若仍发现物品落错格，按类别归位（只在确实错位时动手）
                if (_moduleZoneStack != null && _moduleSlots != null)
                {
                    try { RepairWindowMisplacement(row); } catch { }
                }

                try { row.SetColumns(3); } catch { }
                try
                {
                    // 保证视觉顺序始终是 种子 / 模组 / 输出（面板声明顺序可能与显示顺序不同，例如极老窗口补建的模组面板）
                    var panels = row.Panels;
                    int si = -1, mi = -1, oi = -1;
                    for (int i = 0; i < panels.Count; i++)
                    {
                        var rr = panels[i].role;
                        if (rr == "seed") si = i;
                        else if (rr == "module") mi = i;
                        else if (rr == "output") oi = i;
                    }
                    if (si >= 0 && mi >= 0 && oi >= 0) row.SetDisplayOrder(si, mi, oi);
                }
                catch { }
                try { row.Validate(); w.Validate(); } catch { }
                try { RefreshModuleBonuses(); } catch { }   // 读档/旧档迁移后立刻把模组加成汇总到纸条机器
                if (_moduleZoneStack != null && _manual != null)
                {
                    try { ModData.SetInt(ModuleLayoutKey, ModuleLayoutVersion); } catch { }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：同步模组区失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 模组栏高度
        // 2026-12-30 玩家反馈：「模组这个栏位为什么顶的那么长？明明上下没有东西，却占用了层高。」
        // 根因：原版 `MachineryPanelRow.Validate` 会把同一行的三栏（种子 / 模组 / 输出）都撑到行内最高栏
        //   （输出斗 10×12 是最高的那栏）；模组栏内容（原版舱 + 各独立槽位）比它矮，多出来的高度被
        //   `MachineryStack` 分给第一个 `MachineryIntake`（原版模组舱）→ 舱上下变成一大片空透气条纹，
        //   看起来就是「上下没有东西却占了层高」。
        // 修：在本窗口的行 Validate 之后，把「模组」栏按自身内容高度收回（宽度不动，其它栏不动）。
        //   放在 Postfix 里，是因为游戏中每次物品进出都会再调 row.Validate 把高度重新撑开。
        [HarmonyPatch(typeof(MachineryPanelRow), nameof(MachineryPanelRow.Validate))]
        internal static class ModuleColumnNaturalHeightPatch
        {
            private static bool _busy;

            private static void Postfix(MachineryPanelRow __instance)
            {
                if (_busy) return;
                try
                {
                    if (__instance == null || _window == null) return;
                    if (!ReferenceEquals(_window.childElement, __instance)) return;
                    var panel = __instance.GetPanel("module");
                    if (panel == null) return;
                    _busy = true;
                    ShrinkModulePanelToContent(panel);
                }
                catch { }
                finally { _busy = false; }
            }
        }

        /// <summary>把「模组」栏的 requested 高度清零，让 MachineryPanel/Stack/Intake 回到各自的内容高度。</summary>
        private static void ShrinkModulePanelToContent(MachineryPanel panel)
        {
            try
            {
                if (panel == null) return;
                int before = panel.heightPixels;
                var stack = panel.content as MachineryStack;
                if (stack != null)
                {
                    var els = stack.elements;
                    for (int i = 0; i < els.Count; i++)
                    {
                        var el = els[i];
                        if (el == null) continue;
                        if (el is MachineryIntake || el is MachineryPanel)
                            el.ResizePixels(el.widthPixels, 0);
                    }
                    stack.ResizePixels(stack.widthPixels, 0);
                }
                panel.ResizePixels(panel.widthPixels, 0);
                if (before != panel.heightPixels)
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：模组栏按内容高度收回 " + before + " → " + panel.heightPixels);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组栏高度收回失败 " + e.Message); }
        }


        /// <summary>
        /// 营养片**瓶子**（`AmenitiesItemDirectory.NutrientTabletContainer()`：`CreateInventoryWindow(1, 9)`
        /// + `AllowOnlyTaggedItemOwn(..., "NUTRIENT_TABLET")` ⇒ 只装营养片的 1×9 容器）。
        /// owner 2026-11-28：拖瓶子也要能改造（玩家 Dino 实测「片是红的、瓶子反倒是绿的」）。
        /// </summary>
        internal const string NutrientBottleId = "nutrient_tablet_container";

        /// <summary>瓶里没有营养片时的提示（12 语 CSV 键，文件处理出文案）。</summary>
        private const string BottleEmptyKey = "dsp_hydro_bottle_empty";

        /// <summary>
        /// 读档 / 换天兜底：把**现存**的营养片补挂改造委托。
        /// ⚠ #29（玩家 Boomerl4「更新后营养片放不进去」）根因之一：委托只在「物品创建」那一刻挂，
        ///   存档里已有的营养片（或读档后重建的实例）没被覆盖 —— 和 #19 万能液体同一个坑。
        /// </summary>
        /// <summary>扫到一张营养片就补挂委托；返回「这次新挂上的」。</summary>
        private static bool AttachIfTablet(GameItem item, HashSet<GameItem> seen)
        {
            try
            {
                if (item == null) return false;
                if (!string.Equals(item.identifier, NutrientTabletId, StringComparison.Ordinal)
                    && !string.Equals(item.identifier, NutrientBottleId, StringComparison.Ordinal)) return false;
                if (seen != null && !seen.Add(item)) return false;
                if (_tabletHooked.Contains(item)) return false;
                // ⚠ 2026-12-22 DEL-2 配套：判重下沉到 `AddUnique` 后，`_tabletHooked` 清空过再扫到的
                //   同一片实例也会**走到**这里（以前被 :599 的 Contains 挡掉），所以「这次是不是真的
                //   挂上了」不能再看集合，改成看委托链有没有变（`AddUnique` 无改动时原样返回同一对象）。
                var before = item.onThisTargetItemFunc;
                AttachTabletHooks(item);
                return !ReferenceEquals(before, item.onThisTargetItemFunc);
            }
            catch { return false; }
        }

        internal static void SweepTablets(string reason)
        {
            try
            {
                if (!PerkOn) return;
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = 0;
                var seen = new HashSet<GameItem>();

                // ① 店内 10 个容器（`EmporiumEntry.GetAllItems`）
                try
                {
                    foreach (var item in entry.GetAllItems())
                    {
                        if (AttachIfTablet(item, seen)) n++;
                    }
                }
                catch { }

                // ② ⚠ 2026-11-28（#29 真根因，程序审计核实）：`GetAllItems()` **不含随身口袋/背包**
                //    （EmporiumEntry.cs:1405-1449 只扫 10 个店内容器；`MagicianPiper.cs:53-57` 就是
                //    手动把这三个加进去才扫得到）。营养片放随身口袋 → 读档后扫不到 → 拿不到 may/can/on
                //    委托 → `MayTarget && CanTarget` 恒 false → 拖拽红、放不进（玩家「放店内格子上过一天就好」吻合）。
                //    这里照同一写法补上，并 `FindAllChildrenType` 递归（背包里可能还套容器）。
                var containers = new List<GraphNodeStorage>();
                try
                {
                    if (entry.afterhourInventory != null) containers.Add(entry.afterhourInventory);
                    if (entry.afterhourPocketSlotInvLeft != null) containers.Add(entry.afterhourPocketSlotInvLeft);
                    if (entry.afterhourPocketSlotInvRight != null) containers.Add(entry.afterhourPocketSlotInvRight);
                    if (entry.afterhourPocketSlotInvBackpack != null) containers.Add(entry.afterhourPocketSlotInvBackpack);
                }
                catch { }
                foreach (var c in containers)
                {
                    List<GameItem> items = null;
                    try { items = GraphUtils.FindAllChildrenType<GameItem>(c); } catch { }
                    if (items == null) continue;
                    foreach (var it in items)
                    {
                        if (AttachIfTablet(it, seen)) n++;
                    }
                }
                if (n > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：给 " + n + " 张存量营养片补挂了改造委托（" + reason + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：扫描营养片失败 " + e.Message); }
        }

        /// <summary>换天补挂（同 #19：委托不进存档，起床后要重新挂一遍）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class TabletSweepPatch
        {
            private static void Postfix()
            {
                try { if (PerkOn) SweepTablets("换天"); } catch { }
            }
        }

        /// <summary>
        /// 老存档迁移：0.9.511 早期版本只有一个「总加槽」键 `dsp_hydro_seed_extra`（当时的金属锭轨道），
        /// 现在分成了电子元件 / 金属锭两条轨道。两个新键都还是 0 而老键 > 0 时，把老值算进金属锭轨道，
        /// 然后清掉老键（幂等，只迁一次）；进度计数直接归零（少算一点，不会多给）。
        /// </summary>
        internal static void MigrateLegacySeedUpgrades()
        {
            try
            {
                int legacy = ModData.GetInt(LegacySeedExtraKey, 0);
                if (legacy <= 0) return;
                bool fresh = ModData.GetInt(ElecExtraKey, 0) == 0 && ModData.GetInt(IngotExtraKey, 0) == 0;
                if (fresh)
                {
                    // 0.9.1063 起金属锭键存「已投锭数」= 已加槽数（每锭 +1）；老键 legacy 本身就是当时加的槽数，直接沿用。
                    ModData.SetInt(IngotExtraKey, Math.Min(IngotSlotsMax, legacy));
                    ModData.SetInt(IngotUnitsVersionKey, 1);
                }
                ModData.SetInt(LegacySeedExtraKey, 0);
                ModData.SetInt(SeedIngotKey, 0);
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：迁移老改造数据（总加槽 " + legacy + " → 金属锭轨道 "
                          + ModData.GetInt(IngotExtraKey, 0) + " 槽），现在共 " + SeedSlotCount() + " 个种子槽");
            }
            catch { }
        }

        /// <summary>
        /// 0.9.1063 迁移：0.9.1047–0.9.1062 的金属锭轨道是「2 个锭一级、每级 +2 槽」，键里存的是级数 0..2；
        /// owner 2027-01-02 定稿「每放 1 个锭就 +1 槽」（最多 4 锭 = 6 槽）。
        /// 旧档已投入的锭数 = 级数 × 2 + 进度（0..1），换算成新的「已投锭数」，进度清零。
        /// 用版本键保证只迁一次（否则新值 2 会被当成旧级数 2 再翻成 4）。换算后槽数只增不减，不会挤掉已种作物。
        /// </summary>
        internal static void MigrateSeedIngotUnits()
        {
            try
            {
                if (ModData.GetInt(IngotUnitsVersionKey, 0) >= 1) return;
                int level = Math.Max(0, Math.Min(2, ModData.GetInt(IngotExtraKey, 0)));
                int progress = Math.Max(0, Math.Min(1, ModData.GetInt(SeedIngotKey, 0)));
                int used = Math.Min(IngotSlotsMax, level * 2 + progress);
                ModData.SetInt(IngotExtraKey, used);
                ModData.SetInt(SeedIngotKey, 0);
                ModData.SetInt(IngotUnitsVersionKey, 1);
                if (used > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：种子槽旧口径迁移（" + level + " 级 + 进度 " + progress
                              + " → 已投 " + used + " 锭，每锭 +1 槽），现在共 " + SeedSlotCount() + " 个种子槽");
            }
            catch { }
        }

        /// <summary>是不是我们那张说明书纸条（`dsp_hydro_manual`）。</summary>
        internal static bool IsHydroManual(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (ReferenceEquals(item, _manual)) return true;
                return item.identifier == ManualId;
            }
            catch { return false; }
        }

        /// <summary>目标是不是店里的水龙头（我们这条水培挂在它身上，用它当改造对象）。</summary>
        internal static bool IsFaucet(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (ReferenceEquals(item, EmporiumEntry.Instance?.faucet)) return true;
                // ⚠ 读档 / 换场景后 `EmporiumEntry.faucet` 字段会被重新赋值（AddAlwayItems 每次建新实例），
                //   悬停/拖拽传来的可能是槽里那个旧实例，ReferenceEquals 会失配 → 升级项/改造目标「看不到」。
                //   全店只有这一个水龙头，按 identifier 兜底。
                return item.identifier == "faucet";
            }
            catch { return false; }
        }

        /// <summary>废金属改造：每份废金属 +1 输出列 +1 输出行（2026-12-30），到顶 8 级 → 18×20（照 AnimalCage.UpgradeSize → ConsumeUpgradeMaterial + SetShape）。</summary>
        internal static void UpgradeOutput(GameItem scrap)
        {
            try
            {
                if (!Active || !CanUpgradeOutput()) return;
                // ⚠ 2026-12-13 玩家：「用水管水培的废金属压块升级时，会把整个压块视为一个废金属」。
                //   以前这里**按件**一律 +2 列，与物品价值无关；压块（45）比废金属（10）贵 4 倍多，
                //   却同样只 +2 列。改成按**价值折算件数**：unitValue / 废金属基准价。
                int units = ScrapUnits(scrap);
                int lvl = Math.Min(MaxOutputLevels, OutputLevel() + units);
                ModData.SetInt(OutLevelKey, lvl);
                // 旧键若还残留则同步减半以免被旧逻辑误读（同一局内只读新键；仅清旧键避免下次误迁移）
                try { ModData.SetInt(OutExtraKey, lvl * 2); } catch { }
                StartingPerkContent.ConsumeUpgradeMaterial(scrap);
                ApplyOutputShape();
                PlayUpgradeSound();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：废金属改造（" + units + " 件份）→ 输出区 "
                          + OutputCols() + " 列 × " + OutputRows() + " 行");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：废金属改造失败 " + e.Message); }
        }

        /// <summary>金属锭改造：**每放 1 个锭 +1 种子槽**（owner 2027-01-02；最多 4 锭 = 2→6 槽）；已投锭数存 mod data。</summary>
        internal static void OnIngotUsed(GameItem ingot)
        {
            try
            {
                if (!Active || !CanUpgradeSeedsByIngot()) return;
                int used = Math.Min(IngotSlotsMax, ModData.GetInt(IngotExtraKey, 0) + 1);
                ModData.SetInt(IngotExtraKey, used);
                ModData.SetInt(SeedIngotKey, 0);
                StartingPerkContent.ConsumeUpgradeMaterial(ingot);
                ApplySeedSlots();
                PlayUpgradeSound();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：金属锭改造 → 种子槽 +1，共 " + SeedSlotCount() + " 个（已投 " + used + "/" + IngotSlotsMax + " 锭）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：金属锭改造失败 " + e.Message); }
        }

        /// <summary>电子元件改造（owner 2026-11-14 新增轨道）：**每 3 个元件 +1 种子槽**（一共 6 个 = +2 槽）。</summary>
        internal static void OnElectronicsUsed(GameItem part)
        {
            try
            {
                if (!Active || !CanUpgradeModuleSlots()) return;
                int n = ModData.GetInt(ElecCounterKey, 0) + 1;
                if (n >= 3)
                {
                    int extra = Math.Min(MaxModuleSlots, ModData.GetInt(ElecExtraKey, 0) + 1);
                    ModData.SetInt(ElecExtraKey, extra);
                    ModData.SetInt(ElecCounterKey, 0);
                    StartingPerkContent.ConsumeUpgradeMaterial(part);
                    ApplyModuleSlots();
                    PlayUpgradeSound();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：3 电子元件改造 → 模组槽位 " + ModuleSlotCount() + "/" + MaxModuleSlots);
                }
                else
                {
                    ModData.SetInt(ElecCounterKey, n);
                    StartingPerkContent.ConsumeUpgradeMaterial(part);
                    PlayUpgradeSound();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：电子元件 " + n + "/3（再 " + (3 - n) + " 个加 1 个模组槽位）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：电子元件改造失败 " + e.Message); }
        }

        /// <summary>是不是三种可投入的滤芯之一（water_filter / hydroreed_filter / water_filter_adv）。</summary>
        internal static bool IsFilterItem(GameItem item)
        {
            if (item == null) return false;
            try
            {
                string id = item.identifier;
                if (string.IsNullOrEmpty(id)) return false;
                for (int i = 0; i < FilterItemIds.Length; i++)
                    if (string.Equals(id, FilterItemIds[i], StringComparison.Ordinal)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>滤芯能否拖到水龙头（特质在身、目标水龙头、还有次数）。</summary>
        private static bool CanUseFilter(GameItem src, GameItem tgt)
        {
            try
            {
                if (!Active || src == null || tgt == null) return false;
                if (!IsFaucet(tgt)) return false;
                if (!IsFilterItem(src)) return false;
                return CanUpgradeFilter();
            }
            catch { return false; }
        }

        /// <summary>投入一个滤芯：消耗 1 个滤芯道具，滤芯计数 +1（最多 6），每次减 15% 污染伤害。</summary>
        internal static void OnFilterUsed(GameItem filter)
        {
            try
            {
                if (!Active || filter == null || !IsFilterItem(filter)) return;
                if (!CanUpgradeFilter()) return;
                int n = Math.Min(FilterMaxCount, FilterCount() + 1);
                ModData.SetInt(FilterCountKey, n);
                StartingPerkContent.ConsumeUpgradeMaterial(filter);
                PlayUpgradeSound();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：投入滤芯 " + filter.identifier + " → 滤芯 " + n + "/" + FilterMaxCount
                          + "，污染伤害 ×" + FilterDamageMultiplier().ToString("0.00"));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：滤芯改造失败 " + e.Message); }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget), new[] { typeof(GameItem) })]
        internal static class FilterMayTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try { if (!__result && CanUseFilter(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget), new[] { typeof(GameItem) })]
        internal static class FilterCanTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try { if (!__result && CanUseFilter(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target), new[] { typeof(GameItem) })]
        internal static class FilterTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                try
                {
                    if (CanUseFilter(__instance, targetItem)) { OnFilterUsed(__instance); return false; }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：滤芯投入失败 " + e.Message); }
                return true;
            }
        }

        /// <summary>
        /// 改造音效（owner 2026-11-14：「水管水培改造时要有改造的音效」）。
        /// 照原版 `AnimalCage.UpgradeSize`（`AnimalCage.cs:292`）用同一颗 `ratchet`（棘轮声）。
        /// </summary>
        private static void PlayUpgradeSound()
        {
            try { EmporiumAudioPlayer.Instance?.ratchet?.Play(); } catch { }
        }

        /// <summary>
        /// 把输出斗重设到当前改造后的列数/行数，并把因改形/读档而落在新形状外的产物收拢回新格子。
        ///
        /// ⚠ 2026-12-30 玩家 1205243771：「之前水管里的输出槽很多东西都挤压没了。只留了一部分。」
        ///   0.9.1046 把输出斗改成 10×12 起（旧档 dsp_hydro_out_extra /2 迁 dsp_hydro_out_level），
        ///   但原版 `GameGridInventory.SetShape`（_global\GameGridInventory.cs:201-206）只换 inventoryShape
        ///   再 Validate，**不搬也不退**越界物品；存档也不保存形状（范例索引 §2），读档 DecodeNodes 按
        ///   旧 `itemModifiedShape` 直接 `UncheckedAccept`（_global\SaveManager.cs:187；
        ///   _global\GameGridInventory.cs:732-762 不查位置）。于是旧 12 列里第 11/12 列（升过级的
        ///   更靠右）的产物还在 childItems 里，却已落在新形状外 → 界面上看不见、点不到。
        ///   修：只把 `modifiedShape` 越出当前形状的直接子物品 Expel 出来，用 TryAcceptAll 在新网格
        ///   重新找位置；仍放不下（新格子已满）就经 ModHelper.MoveItemToInventory 退回玩家物品栏，
        ///   绝不 Destroy。每次 Apply 都跑，幂等；形状只增时没有越界物品，什么都不动。
        /// </summary>
        private static void ApplyOutputShape()
        {
            try
            {
                if (_output == null) return;
                int w = OutputCols(), h = OutputRows();
                _output.SetShape(w, h);
                ReclaimOutputItemsInsideShape(w, h);
            }
            catch { }
        }

        /// <summary>把输出斗里落在当前形状外的直接子物品重新摆回新形状；摆不下退回玩家物品栏。</summary>
        private static void ReclaimOutputItemsInsideShape(int width, int height)
        {
            try
            {
                if (_output == null || _output.childItems == null || _output.childItems.Count == 0) return;
                var stranded = new List<GameItem>();
                var snapshot = new List<GameItem>(_output.childItems);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var it = snapshot[i];
                    if (it == null) continue;
                    try
                    {
                        var sh = it.modifiedShape;
                        if (sh == null) continue;
                        if (sh.minX >= 0 && sh.minY >= 0 && sh.maxX < width && sh.maxY < height) continue;
                        stranded.Add(it);
                    }
                    catch { }
                }
                if (stranded.Count == 0) return;

                var oldFilter = _output.mayInventoryAddItemFunc;
                int back = 0, toInv = 0, failedExpel = 0;
                try
                {
                    _output.mayInventoryAddItemFunc = (GameItem _a, GameInventory _b) => true;
                    for (int i = 0; i < stranded.Count; i++)
                    {
                        var it = stranded[i];
                        bool expelled = false;
                        try { expelled = _output.Expel(it); } catch { expelled = false; }
                        if (!expelled) { failedExpel++; continue; }
                        bool placed = false;
                        try { placed = GraphUtils.TryAcceptAll(_output, it) == 0; } catch { placed = false; }
                        if (placed) { back++; continue; }
                        toInv++;
                        try { ModHelper.MoveItemToInventory(it); } catch { }
                    }
                }
                finally { try { _output.mayInventoryAddItemFunc = oldFilter; } catch { } }

                if (back + toInv + failedExpel > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：输出斗改形 " + width + "×" + height
                              + " 后，越界产物收回新格子 " + back + " 件，退回物品栏 " + toInv
                              + " 件，搬不动 " + failedExpel + " 件");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：收拢越界产物失败 " + e.Message); }
        }

        // ================= 种子槽：拖拽分发 + 客户需求高亮刷新 =================

        /// <summary>
        /// 拖「一叠种子」到种子槽上时，把**整叠**按每槽一颗分发到所有空种子槽。
        ///
        /// 为什么挂在 `onSlotAddItemEndFunc` 而不是自己写拖拽：
        ///   原版 `ItemMouseDragHandler.EndDrag` 把种子落到**单格库存**上时只会
        ///   `lastInventory.TryInventorySlot(...).TryAcceptOnce()`（ItemMouseDragHandler.cs:608-609），
        ///   单格容量 = 1 ⇒ 只进去一颗，剩下的留在光标上。落点若是纸条物品本身，原版那条
        ///   `lastItem` 循环（:616-631）才会逐颗分发；用户实际更容易落在窗口里的空槽上。
        ///   而 `onSlotAddItemEndFunc` 是原版**所有**放入路径的必经点（GameSlotInventory.cs:521），
        ///   此时拖拽器还处于 `IsDraggingItem`（EndDrag 到 :654 才置 false），所以能拿到
        ///   「正在拖的那一叠」并继续分发 —— 完全复用原版拖拽语义。
        ///
        /// ⚠ 这里不是谓词、允许有副作用；所有筛选谓词（May/Can）都保持只读。
        /// </summary>
        private static readonly Func<GameItem, GameItem, bool> SeedTargetMay = CanSeedTarget;
        private static readonly Action<GameItem, GameItem> SeedTargetOn = OnSeedTargeted;
        private static readonly Action<GameItem, GameInventory, SlotMarker> SeedSlotChanged = OnSeedSlotChanged;

        /// <summary>分发过程会再次触发槽的放入回调 → 防止重入（也防止一次拖拽被反复扫描）。</summary>
        private static bool _distributingSeeds;

        private static Action<GameItem, GameInventory, SlotMarker> AddUnique(
            Action<GameItem, GameInventory, SlotMarker> current,
            Action<GameItem, GameInventory, SlotMarker> add)
        {
            try
            {
                if (current != null)
                {
                    foreach (var d in current.GetInvocationList())
                        if (d.Equals(add)) return current;
                }
            }
            catch { }
            return (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(current, add);
        }

        private static Func<GameItem, GameItem, bool> AddUnique(
            Func<GameItem, GameItem, bool> current,
            Func<GameItem, GameItem, bool> add)
        {
            try
            {
                if (current != null)
                {
                    foreach (var d in current.GetInvocationList())
                        if (d.Equals(add)) return current;
                }
            }
            catch { }
            return (Func<GameItem, GameItem, bool>)Delegate.Combine(current, add);
        }

        private static Action<GameItem, GameItem> AddUnique(
            Action<GameItem, GameItem> current,
            Action<GameItem, GameItem> add)
        {
            try
            {
                if (current != null)
                {
                    foreach (var d in current.GetInvocationList())
                        if (d.Equals(add)) return current;
                }
            }
            catch { }
            return (Action<GameItem, GameItem>)Delegate.Combine(current, add);
        }

        /// <summary>
        /// 给一个种子槽挂上「内容变化」回调（幂等）。
        /// ⚠ `onSlotAddItemEndFunc` / `onSlotRemoveItemEndFunc` 是 `{get;set;}`，只能 Combine + 判重，
        ///   直接赋值会把原版/别的 mod 的回调顶掉。
        /// </summary>
        private static void HookSeedSlot(GameSlotInventory slot)
        {
            if (slot == null) return;
            try
            {
                slot.onSlotAddItemEndFunc = AddUnique(slot.onSlotAddItemEndFunc, SeedSlotChanged);
                slot.onSlotRemoveItemEndFunc = AddUnique(slot.onSlotRemoveItemEndFunc, SeedSlotChanged);
            }
            catch { }
            try { EnsureSeedTargetHooks(slot.childItem); } catch { }
        }

        /// <summary>槽内容变化：补挂目标委托、刷新客户需求高亮、必要时继续分发整叠种子。</summary>
        private static void OnSeedSlotChanged(GameItem item, GameInventory inv, SlotMarker marker)
        {
            try { EnsureSeedTargetHooks(item); } catch { }
            try { DemandHighlightCompat.Evaluate(item); } catch { }

            // 诊断（2026-12-07 owner 报「需求 2 没生效」）：把回调到底有没有进来、
            // 以及拖拽器的三个关键状态打出来，一眼就能定位断在哪一环。
            try
            {
                var dbgSingle = ItemMouseDragHandler.current;
                bool dragging = dbgSingle != null && dbgSingle.IsDraggingItem;
                var dbgSrc = dragging ? dbgSingle.GetCurrentItem() : null;
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：种子落槽 item=" + (item == null ? "null" : item.identifier)
                                 + " count=" + (item == null ? -1 : item.unitCount)
                                 + " 拖拽中=" + dragging
                                 + " source=" + (dbgSrc == null ? "null" : dbgSrc.identifier)
                                 + " sourceCount=" + (dbgSrc == null ? -1 : dbgSrc.unitCount)
                                 + " same=" + (ReferenceEquals(dbgSrc, item))
                                 + " sourceParent=" + (dbgSrc == null || dbgSrc.parentInventory == null ? "null" : "inv")
                                 + " 可分发=" + (dbgSrc != null && IsDistributableSeed(dbgSrc)));
            }
            catch { }

            // 放入这一颗时拖拽还没结束（EndDrag 到 :654 / EndGroupDrag 到 :947 才复位），
            // 从原版拖拽器读「剩下的那几颗」，继续往空槽里放。
            try
            {
                var multi = ItemMultiSelectHandler.current;
                if (multi != null && multi.IsGroupDragging)
                {
                    DistributeSelectedSeeds();
                    return;
                }
            }
            catch { }

            try
            {
                var single = ItemMouseDragHandler.current;
                if (single != null && single.IsDraggingItem)
                {
                    var source = single.GetCurrentItem();
                    // source == item：这一颗就是被整颗拖进来的，没有「剩下的」可分
                    if (source != null && !ReferenceEquals(source, item))
                        DistributeSeedStack(source, "拖拽落槽");
                }
            }
            catch { }
        }

        /// <summary>
        /// 多选拖拽：把选中的每颗（或每叠）种子都分发到空槽。
        /// `selectedItems` 是私有列表且 `EndGroupDrag` 结束时才清空，这里用官方门面 ModReflect 读。
        /// </summary>
        private static void DistributeSelectedSeeds()
        {
            if (_distributingSeeds) return;
            try
            {
                var multi = ItemMultiSelectHandler.current;
                if (multi == null || !multi.IsGroupDragging) return;
                var selected = ModReflect.Get(multi, "selectedItems") as System.Collections.IList;
                if (selected == null) return;
                for (int i = 0; i < selected.Count; i++)
                {
                    var seed = selected[i] as GameItem;
                    if (seed != null && IsDistributableSeed(seed))
                        DistributeSeedStack(seed, "多选拖拽");
                }
            }
            catch { }
        }

        /// <summary>还能不能把这颗（或这一叠）种子分发出去：已拥有、种子、不在我们自己的槽里、还在某个库存里。</summary>
        private static bool IsDistributableSeed(GameItem item)
        {
            try
            {
                if (item == null || item.unitCount < 1) return false;
                if (item.parentInventory == null) return false;
                if (IsOurSeedSlot(item.parentInventory)) return false;
                if (!GeneralHelper.IsItemOwned(item)) return false;
                if (!item.IsTag("SEED") || item.IsTag("CONTAINER_TAG")) return false;
                return true;
            }
            catch { return false; }
        }

        private static bool IsOurSeedSlot(GameInventory inv)
        {
            try
            {
                if (inv == null || _slots == null) return false;
                for (int i = 0; i < _slots.Length; i++)
                    if (ReferenceEquals(_slots[i], inv)) return true;
            }
            catch { }
            return false;
        }

        private static bool IsOpenSeedSlot(GameSlotInventory slot)
        {
            try
            {
                // ⚠ 2026-12-07 owner「水管水培和自动补种的兼容失效了」：
                //   以前这里还要求 `slot.handler.gameObject.activeSelf` —— 那是**视觉可见性**，
                //   会被 `ApplySeedSlots` 在 `show == false`（槽数不足 / 存档多带了槽）时置 false。
                //   槽一旦被藏过，分发循环就永远 `continue` ⇒ 种子补不进空槽，补种随之失效。
                //   空不空是**数据层**的事，不该由「格子现在看不看得见」决定（窗口没开时也要能补）。
                //   保留的判据：槽存在、没有内容物、handler 还活着（死了不能碰）。
                return slot != null && slot.childItem == null
                       && slot.handler != null && slot.handler.gameObject != null;
            }
            catch { return false; }
        }

        private static bool HasEmptySeedSlot()
        {
            try
            {
                if (_slots == null) return false;
                int n = Math.Min(SeedSlotCount(), _slots.Length);
                for (int i = 0; i < n; i++)
                    if (IsOpenSeedSlot(_slots[i])) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 目标是不是「可以接收种子」的水培落点：
    ///   · 我们种子槽里的那颗种子（拖到已有种子上 → 铺到其它空槽）；
    ///   · **水龙头**（owner 2026-12-07：拖到水龙头也算）；
    ///   · 水培纸条（机器的「本体」，拖到机器上也算）。
        ///
        /// ⚠ 目标侧委托只挂在**这三种专属目标**上，不挂纸条以外的任何全局物品 ——
        ///   纸条身上还挂着营养片改造的 source 侧委托，目标侧返回 false 会把那条既有交互
        ///   一并否掉（GameItem.MayTarget 的 flag/flag2 合并语义，GameItem.cs:1010-1040）。
        /// </summary>
        private static bool IsHydroSeedTarget(GameItem target)
        {
            try
            {
                if (target == null) return false;
                if (IsFaucet(target)) return true;                 // 水龙头（owner 2026-12-07）
                if (IsHydroManual(target)) return true;            // 水培纸条（机器本体）
                return target.IsTag("SEED") && IsOurSeedSlot(target.parentInventory);
            }
            catch { return false; }
        }

        /// <summary>MayTarget / CanTarget 的纯谓词：不写任何状态，悬停/整理反复调用也安全。</summary>
        private static bool CanSeedTarget(GameItem source, GameItem target)
        {
            try
            {
                if (!IsHydroSeedTarget(target)) return false;

                if (IsDistributableSeed(source))
                    return HasEmptySeedSlot();

                // ⚠ 目标侧委托返回 false 会参与 `GameItem.MayTarget` 的 AND 链
                //   （GameItem.cs:1010-1040：flag 为 false 就整条否掉），不是「不参与」。
                //   种子是原版「植物分析仪」的合法目标（HydroponicDirectory.cs:167-178），
                //   若这里对所有非种子来源都返回 false，会把「分析仪拖到种子上」一并废掉。
                //   所以：来源自己声明了任何 target 能力时一律放行（其余情况本来就没人能 target 它）。
                return source != null
                       && (source.mayItemTargetItemFunc != null || source.mayThisTargetItemFunc != null
                           || source.canItemTargetItemFunc != null || source.canThisTargetItemFunc != null);
            }
            catch { return false; }
        }

        /// <summary>真正落下时（原版 Target 阶段）才分发。</summary>
        private static void OnSeedTargeted(GameItem source, GameItem target)
        {
            try
            {
                if (IsHydroSeedTarget(target)) DistributeSeedStack(source, "拖到种子槽");
            }
            catch { }
        }

        /// <summary>给种子目标补挂 may + can + on 三个委托（铁律：只挂 can 不挂 may 会完全拖不动）。</summary>
        private static void EnsureSeedTargetHooks(GameItem target)
        {
            try
            {
                if (!IsHydroSeedTarget(target)) return;
                target.mayItemTargetThisFunc = AddUnique(target.mayItemTargetThisFunc, SeedTargetMay);
                target.canItemTargetThisFunc = AddUnique(target.canItemTargetThisFunc, SeedTargetMay);
                target.onItemTargetThisFunc = AddUnique(target.onItemTargetThisFunc, SeedTargetOn);
            }
            catch { }
        }

        /// <summary>
        /// owner 2026-12-07：「不只是到水培机器，是到水龙头也算」。
        /// 水龙头和纸条都是**原版/我们自己的独立物品**，不会经过 `OnSeedSlotChanged`，
        /// 所以必须在「开门 / 窗口打开 / 读到纸条」这些时机主动补挂三种落点委托（幂等）。
        /// </summary>
        internal static void EnsureDropTargets(string reason)
        {
            try
            {
                if (!PerkOn) return;
                EnsureSeedTargetHooks(EmporiumEntry.Instance?.faucet);
                EnsureSeedTargetHooks(_manual);
                EnsureTabletTargetHooks(EmporiumEntry.Instance?.faucet);
                EnsureTabletTargetHooks(_manual);
            }
            catch { }
        }

        // ═══════════════════ 与「更好的水龙头 / Faucet Filter」共存（2026-12） ═══════════════════
        //
        // 玩家 LTFUST 麻瓜：「同时游玩更好的水龙头 + 水管水培时，水管水培的 UI 窗口无法打开、种子无法拖入。」
        //
        // 对方 mod（工坊 3833421581，FaucetFilter.dll，反编译产物在 D:\psmod\_mods_src\betterfaucet）
        // 只碰水龙头这一件物品，但碰得很硬：
        //
        //   FaucetController.cs:1106-1107  _faucet.DisableTag("IS_TOOLTIP_DISABLED_TAG"); _faucet.onLoaded = OnFaucetLoaded;
        //   FaucetController.cs:1377        _faucet.SetContentWindow(pixelWindow);            ← 龙头的窗口归它（UI 那一半的原因）
        //   FaucetController.cs:3632        _faucet.mayItemTargetThisFunc = (s, t) => true;   ← 赋值，不是追加
        //   FaucetController.cs:3633        _faucet.canItemTargetThisFunc = (s, t) => true;   ← 赋值，不是追加
        //   FaucetController.cs:3634        _faucet.onItemTargetThisFunc  = null;             ← 把我们的落点整段清空
        //   （SetupUpgradeTarget()，只在 `_stage == "rust"` 时调；可它在 Build/阶段切换/场景重载时都会重跑）
        //
        // 我们这边「把种子拖到水龙头/纸条上」挂的正是这三个字段（EnsureSeedTargetHooks :948-950），
        // 而原版真正撒手时只调 `targetItem.onItemTargetThisFunc`（GameItem.cs:1091）——
        // 于是：悬停判定被对方恒 true 放行（拖拽看着能放），真放下时那个字段已被置 null
        //   ⇒ **什么都不发生** = 玩家说的「种子拖不进去」。
        //
        // 修法（不抢对方的窗口、不反射对方的程序集、对方没装时行为完全不变）：
        //   ① `GameItem.MayTarget/CanTarget` Prefix —— 每次拖拽判定前幂等补回三个委托
        //      （不能只在开门/开窗补：对方每次重建面板都会再覆盖一遍）；
        //   ② `GameItem.Target` Prefix —— 真正撒手时由我们自己分发种子，不再依赖那个可能被置 null 的字段。
        //
        // UI 那一半（龙头窗口被对方接管 ⇒ 双击龙头的四条接管路径全部让路，见 TapTakenByOther :3037）
        // 属于 owner 已经拍过板的口径（0.9.327 玩家 he1989223 要求「也让他打开更好水龙头的界面」），
        // 这里**不动**，只把落点修好；两边的取舍写进报告交 owner 决定。

        /// <summary>补挂过程中防重入（AddUnique 只读比对，正常不会递归，纯保险）。</summary>
        private static bool _rehookingSeeds;

        /// <summary>
        /// 拖拽判定（`MayTarget` / `CanTarget`）时把种子落点委托**幂等**补回。
        /// 判据先走最便宜的一步（只有水龙头 / 我们的纸条才往下走），再判特质。
        /// </summary>
        internal static void RehookSeedTargets(GameItem target)
        {
            if (_rehookingSeeds || target == null) return;
            try
            {
                if (!IsFaucet(target) && !IsHydroManual(target)) return;   // 常见情形（拖到别的物品）在这里就 return
                if (!PerkOn) return;
                _rehookingSeeds = true;
                try
                {
                    target.mayItemTargetThisFunc = AddUnique(target.mayItemTargetThisFunc, SeedTargetMay);
                    target.canItemTargetThisFunc = AddUnique(target.canItemTargetThisFunc, SeedTargetMay);
                    target.onItemTargetThisFunc = AddUnique(target.onItemTargetThisFunc, SeedTargetOn);
                    // 升级物资也要补：对方每次重建面板都会把 onItemTargetThisFunc 置 null
                    EnsureTabletTargetHooks(target);
                }
                finally { _rehookingSeeds = false; }
            }
            catch { }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget), new[] { typeof(GameItem) })]
        internal static class SeedRehookMayTargetPatch
        {
            private static void Prefix(GameItem targetItem) { RehookSeedTargets(targetItem); }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget), new[] { typeof(GameItem) })]
        internal static class SeedRehookCanTargetPatch
        {
            private static void Prefix(GameItem targetItem) { RehookSeedTargets(targetItem); }
        }

        /// <summary>
        /// 真正撒手：自己把种子分发进空槽，不再指望 `onItemTargetThisFunc` 还挂着我们的回调。
        /// 只在「源 = 可分发种子 且 目标 = 水龙头 / 纸条 / 我们的种子槽」时接管；
        /// 只有**至少放进去一颗**才拦原版（一颗都放不进就照原版走，免得吞掉别人的落点行为）。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target), new[] { typeof(GameItem) })]
        internal static class SeedDropInterceptPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                try
                {
                    if (__instance == null || targetItem == null) return true;
                    if (!IsHydroSeedTarget(targetItem)) return true;
                    if (!PerkOn || !IsDistributableSeed(__instance)) return true;
                    bool onTap = IsFaucet(targetItem);
                    int moved = DistributeSeedStack(__instance, onTap ? "拖到水龙头（落点拦截）" : "拖到水培纸条（落点拦截）");
                    if (moved > 0) return false;
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：种子落点拦截失败 " + e.Message); }
                return true;
            }
        }

        /// <summary>
        /// 从 source 里逐颗取出，放进所有空种子槽（每槽一颗）。
        /// 放不下的自然留在 source 原来的库存里 —— 不 Destroy、不悬空。
        /// 返回实际放进去的颗数。
        /// </summary>
        private static int DistributeSeedStack(GameItem source, string reason)
        {
            if (_distributingSeeds || !IsDistributableSeed(source)) return 0;
            _distributingSeeds = true;
            int moved = 0;
            try
            {
                if (_slots == null) return 0;
                int n = Math.Min(SeedSlotCount(), _slots.Length);
                for (int i = 0; i < n; i++)
                {
                    // 每放一颗都重新判：最后一颗是**整件**放进去的（unitCount 不变、parentInventory 变成槽），
                    // 必须在这里停下，否则会把它从刚放好的槽里再 expel 出来、弹到后面某个空槽里。
                    if (!IsDistributableSeed(source)) break;
                    var slot = _slots[i];
                    if (!IsOpenSeedSlot(slot)) continue;
                    try
                    {
                        int notTaken = GraphUtils.TryAcceptOnce(slot, source, 1);
                        if (notTaken == 0) moved++;
                    }
                    catch { }
                }
            }
            catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 水管水培：种子分发失败 " + e.Message); }
            finally { _distributingSeeds = false; }

            if (moved > 0)
            {
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：种子分发 → " + moved + " 颗放进空种子槽（" + reason + "）");
                // owner 2026-12-07：整叠放完后主动让「客户需求高亮」重画一次。
                // 槽自身的 onSlotAddItemEndFunc 会调 Evaluate(item)，但分发期间 `_distributingSeeds`
                // 会挡掉重入那一路；这里统一补一次，保证边框状态与槽内容一致。
                try { RefreshAllDemandHighlights(reason); } catch { }
            }
            return moved;
        }

        /// <summary>某个槽内容变化后，让「客户需求高亮」立刻重画一次（没装对方 mod 时是空操作）。</summary>
        internal static void RefreshDemandHighlight(GameSlotInventory slot)
        {
            try { DemandHighlightCompat.Evaluate(slot != null ? slot.childItem : null); } catch { }
        }

        /// <summary>所有种子槽都刷新一次（打开窗口 / 读档接管后调）。</summary>
        internal static void RefreshAllDemandHighlights(string reason)
        {
            try
            {
                if (!Active || _slots == null) return;
                int n = Math.Min(SeedSlotCount(), _slots.Length);
                for (int i = 0; i < n; i++) RefreshDemandHighlight(_slots[i]);
            }
            catch { }
        }

        /// <summary>造一个种子槽（只收「已拥有的 SEED」；生长中的不许拿走）。工厂/改造共用一个口径。</summary>
        private static GameSlotInventory CreateSeedSlot()
        {
            var slot = new GameSlotInventory();
            // 2026-11-30 红框根治：裸建槽补原版机械面板样式（SetMachineryStyle + 关 inner）
            try { SlotHighlightFix.StyleLikeVanillaSlot(slot); } catch { }
            try { slot.slotPriorityFunc = (GameItem it, GameInventory inv, SlotMarker mk) => 2; } catch { }
            // 玩家 2026-11-14「水培的格子也是红色的」：自建槽的高亮层会残留（HighlightManager 只清它记录过的节点）。
            // 2026-11-24 根治：`SlotHighlightFix.Clear` 现在会把槽登记进注册表，
            // 之后每次 `HighlightManager.Clear()` 都会被补刀（见 SlotHighlightFix 的类注释）。
            try { SlotHighlightFix.Clear(slot); } catch { }
            try
            {
                slot.mayInventoryAddItemFunc = (GameItem it, GameInventory _) =>
                    it != null && GeneralHelper.IsItemOwned(it)
                    && it.IsTag("SEED") && !it.IsTag("CONTAINER_TAG");
                // ⚠ 这里只能返回 true/false，**不能有副作用**：这个谓词会被 UI 悬停/整理/拖动判定
                //   反复调用，一旦在里面改标签/进度，正在长的作物就会被打回生长前的种子
                //（owner 2026-11-11：「原本植物自己在长的，你的替换使得植物被替换成了生长前的种子」）。
                // ⚠ 2026-11-18（owner：「种子放进槽正常，拿出时消失」）：
                //   这里以前禁止把「已经种了一晚（进度 > 0）」的种子取出 —— 游戏的拖拽会
                //   先从槽里摘下物品、再找落点，被这一步拒掉后物品就**悬空**（parentInventory 为空、
                //   不在任何库存里），玩家看到的就是「消失了」。
                //   原版水培机（`MachineHydroponic`）对进料槽只设**放入**过滤，取出永远放行；
                //   按「除不得已都按原版」的口径，这里改成恒 true。
                slot.mayInventoryRemoveItemFunc = (GameItem it, GameInventory _) => true;
            }
            catch { }
            // owner 2026-12-07：拖进**一叠**种子时，把整叠按 unitCount 分发到所有空种子槽（每槽一颗）。
            // ⚠ `onSlotAddItemEndFunc` 是 `{ get; set; }`（赋值不是追加）⇒ 必须用静态单例委托，
            //   并且先 GetInvocationList 判重，否则每次重建槽都会叠一层。
            HookSeedSlot(slot);
            return slot;
        }

        /// <summary>
        /// 把**所有种子槽**的高亮层复位（幂等、无副作用）。
        ///
        /// 为什么「造槽时清一次」挡不住：原版高亮的生命周期是「谁点亮谁负责关」——
        ///   `GameSlotInventory.HighlightSlot(slot, color, doReplace)`（GameSlotInventory.cs:321-338）
        ///   只有在 `!highlight.image.enabled || doReplace` 时才写色，并把节点**交给调用方记账**；
        ///   `HighlightManager.Try` 固定 `doReplace:false`，框一旦亮着它就既不改色也不记账，
        ///   它的 `Clear()` 永远关不掉这个节点。而拖拽/悬停有 6 处是 `doReplace:true` **且把返回的 List 丢掉**
        ///   （ItemMouseDragHandler / ItemSelectHandler）→ 红框被点亮后没有任何人负责关。
        ///   空槽没有 GameItem，原版悬停检测命中不了它，所以只能在「我们自己知道在刷新」的时刻显式复位。
        /// </summary>
        internal static void ClearSlotHighlights()
        {
            if (!Active || _slots == null) return;
            for (int i = 0; i < _slots.Length; i++) ForceSlotBorderOff(_slots[i]);
            // 诊断（只打一次）：把种子槽每个渲染节点的 sprite/颜色打出来，定位「红框是谁画的」
            try { SlotHighlightFix.DumpAll("水管水培"); } catch { }
        }

        /// <summary>`GameSlotInventory.highlight` 是 private readonly（GameSlotInventory.cs:25），
        /// 字段信息只取一次。</summary>
        private static readonly System.Reflection.FieldInfo HighlightField =
            typeof(GameSlotInventory).GetField("highlight",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        private static bool _loggedBorderOff;

        private static bool _loggedConsumeStack;

        /// <summary>消耗种子失败时打一次完整堆栈（后续只打类型+消息），用来定位 NRE 的具体帧。</summary>
        private static void LogConsumeError(string where, Exception e)
        {
            try
            {
                if (!_loggedConsumeStack)
                {
                    _loggedConsumeStack = true;
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：清空槽位失败（" + where + "）"
                                     + e.GetType().Name + "：" + e.Message + "\n" + e.ToString());
                }
                else
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：清空槽位失败（" + where + "）"
                                     + e.GetType().Name + "：" + e.Message);
                }
            }
            catch { }
        }

        /// <summary>
        /// 把某个种子槽的红框彻底关掉。
        ///
        /// 为什么 `ClearHighlight()` 不够（owner 2026-11-17 截图：「种子输入边框是红色的」）：
        ///   · `GameSlotInventory.ClearHighlight()`（GameSlotInventory.cs:340-343）走的是
        ///     `RenderHandler.current.SetHighlightColor(...)` —— `RenderHandler.current` 为空时直接抛，
        ///     外面包了 try/catch 就静默失败；
        ///   · 而 `HighlightSlot(...)`（GameSlotInventory.cs:321-338）只要
        ///     `!highlight.image.enabled || doReplace` 就重新点亮，拖拽/悬停有 6 处调用点传
        ///     `doReplace:true` 且**把返回的 List 丢掉**，没有任何人负责关掉。
        /// 所以这里照常调一次 `ClearHighlight()`，再直接反射拿那一层 `TreeNodeRender` 把
        /// `image.enabled` 置 false —— 不依赖 `RenderHandler.current`，谁点亮都关得掉。
        /// </summary>
        private static void ForceSlotBorderOff(GameSlotInventory slot)
        {
            if (slot == null) return;
            try { SlotHighlightFix.Clear(slot); } catch { }
            try
            {
                if (HighlightField == null) return;
                var tr = HighlightField.GetValue(slot) as TreeNodeRender;
                if (tr == null || tr.image == null) return;
                if (!tr.image.enabled) return;
                tr.image.enabled = false;
                if (!_loggedBorderOff)
                {
                    _loggedBorderOff = true;
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：种子槽红框已强制关闭（ClearHighlight 关不掉的那种）");
                }
            }
            catch { }
        }

        /// <summary>当前窗口里「种子槽」那块 GridPixelElement。</summary>
        private static GridPixelElement SeedGrid()
        {
            try
            {
                var w = _window;
                if (w == null || w.childElement == null) return null;
                var row = w.childElement as MachineryPanelRow;
                return row != null ? PanelContent(row, "seed") as GridPixelElement : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 按当前改造进度把种子槽补齐/收掉：
        ///   · 需要而没有的格子 → 现造一个 `GameSlotInventory` 并 `Attach` 到空格（空格之前是折叠的）；
        ///   · 存档里多带的槽 → `SetActive(false)` 兜底藏掉。
        /// ⚠ 开局 4 槽的 bug：以前预建满 4 个再 SetActive(false) 藏，某些时序下没藏住；
        ///   现在**只 Attach 该有的数量**，多出来的格子是 null（GridPixelElement 会自动折叠）。
        /// </summary>
        private static void ApplySeedSlots()
        {
            try
            {
                var grid = SeedGrid();
                if (grid == null) return;
                int active = SeedSlotCount();
                for (int i = 0; i < MaxSeedSlots; i++)
                {
                    bool show = i < active;
                    var slot = _slots[i];
                    if (slot != null) HookSeedSlot(slot);   // 读档接管/重建后补挂内容变化回调（幂等）
                    if (show)
                    {
                        if (slot == null)
                        {
                            slot = CreateSeedSlot();
                            // ⚠ 落格坐标优先用「扫描时记下的那个」（`_slotX/_slotY`）。
                            //   自己的网格是 1 列时它就等于 (0, i)，和以前完全一致；
                            //   第三方把网格做成多列时，用 (0, i) 会塞进别的格子（见 `_slotX` 的注释）。
                            //   判断「记过没有」用 `_slotY` 配一个哨兵：建网格/扫描都会填，未填是默认 0 但
                            //   (0,0) 也可能是合法槽位，所以用一个小技巧——只要 `_slots[i]` 曾经被扫描赋过值，
                            //   坐标就是可信的；新建槽（`_slots[i] == null`）时才需要坐标，此时坐标表已由
                            //   BuildWindow 或上一次扫描填好，直接取用即可。
                            int ax = _slotX[i];
                            int ay = _slotY[i];
                            if (!grid.Attach(slot, ax, ay)) continue;   // 格子被占（正常不会）
                            _slots[i] = slot;
                        }
                        try { if (slot.handler != null && slot.handler.gameObject != null) slot.handler.gameObject.SetActive(true); } catch { }
                    }
                    else
                    {
                        try { if (slot != null && slot.handler != null && slot.handler.gameObject != null) slot.handler.gameObject.SetActive(false); } catch { }
                    }
                }
                try { grid.Validate(); } catch { }
                try { if (_window != null) _window.Validate(); } catch { }
                ClearSlotHighlights();   // Validate 不碰 highlight.image → 必须我们自己补一次
                // owner 2026-12-07：客户需求高亮兼容 —— 槽内容/改造进度变了之后，主动让对方重画一次。
                RefreshAllDemandHighlights("ApplySeedSlots");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：调整种子槽失败 " + e.Message); }
            RebindNightCallback("ApplySeedSlots");
        }

        /// <summary>
        /// 把「当前这组槽 + 产出斗」重新绑到纸条的每晚回调上。
        ///
        /// 必须每次槽集合变化都调：回调里存的是**槽列表的拷贝**，用改造（3 电子元件 / 1 金属锭）加出来的
        /// 新槽不在旧拷贝里 —— 不重绑的话新槽永远不结算（玩家会看到「加了槽却种不动」）。
        /// </summary>
        /// <summary>安全读「水管（水龙头）是否解锁」，只用于日志。</summary>
        private static string SafeTapUnlocked()
        {
            try { return EmporiumEntry.IsWaterTapUnlocked() ? "是" : "否"; } catch { return "?"; }
        }

        private static void RebindNightCallback(string reason)
        {
            try
            {
                if (_manual == null || _output == null) return;
                if (!HydroMachineCode.IsNoteMachine(_manual)) return;
                var live = new System.Collections.Generic.List<GameSlotInventory>();
                int n = SeedSlotCount();
                for (int i = 0; i < n; i++)
                {
                    var sl = _slots != null && i < _slots.Length ? _slots[i] : null;
                    if (sl != null) live.Add(sl);
                }
                HydroMachineCode.BindNightCallback(_manual, live, _output);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：重绑每晚回调失败 " + e.Message); }
        }

        /// <summary>
        /// 水龙头/秘诀纸条的 tooltip 上显示改造进度。
        ///
        /// owner 2026-11-14 给了原版「可改造物品」的描述形式（冰箱 / 水瓶打印机的 tooltip）：
        ///     升级：
        ///     储藏（废金属）：0/7
        ///     效率（电子元件（普通））：0/7
        /// 即「空行 → `升级：` 表头 → 每条 `名称（材料名）：已用/总数`」，
        /// 照抄 `CurrentConverterHelper.CreateTooltip`（`CurrentConverterHelper.cs:308-325`）的写法：
        /// 材料名走原版 `item_scrap_metal_name` / `item_metal_ingot_name`（12 语种自带）。
        /// 挂在 `ModHook.OnCreateTooltipLate`（`Plugin.HandleCreateTooltip`）里调。
        /// </summary>
        internal static void AppendTooltipLines(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null) return;
            // ⚠ 用 PerkOn（安全包装）而不是 Active：读档/回主菜单瞬间 PlayerStore.Instance 是 null，
            //   Active 会触发懒加载 new PlayerStore() → NRE，把整个 tooltip 打挂（玩家报「读档后看不到升级项目」）。
            if (!PerkOn) return;

            // ⚠ 只对**水龙头**动 tooltip（升级进度那三行）。
            //   2026-11-24 教训：上一版把「缺水提示」写在了函数最前面、先于任何归属判断，
            //   于是**所有物品**的 tooltip 都带上了「水管水培：…」（玩家截图：牲畜免疫血清也显示这句）。
            //   后来又改成「水龙头 + 纸条都挂」—— owner 2026-11-24 定稿：**白字那条去掉**，
            //   缺水这件事改由纸条自身的描述（`dsp_hydro_manual_desc`）交代，tooltip 不再重复。
            // 0.9.1060：纸条机器 → 悬停显示作业速度 / 产量加成 / 模组加成（原版机器样式）。
            if (HydroMachineCode.IsNoteMachine(item))
            {
                AppendNoteMachineLines(builder, item);
                return;
            }
            if (!IsFaucet(item)) return;
            try
            {
                var color = RenderHandler.ColorPalette.LightCyan;
                builder.AddLine(" ");
                builder.AddLine(Txt.Get(TtUpHeaderKey), ignoreEmpty: true, color: color);
                // 2026-12-30 owner：升满的项目会隐藏。
                // 输出区（废金属）：0..8
                if (OutputLevel() < MaxOutputLevels)
                    builder.AddLine(UpgradeLine(TtUpOutputKey, "item_scrap_metal_name", "Scrap Metal",
                                                OutputLevel(), MaxOutputLevels), ignoreEmpty: true, color: color);
                // 模组槽位（电子元件）：3 个/个，最多 4 个 = 12 个元件
                int elecUsed = ModuleSlotCount() * 3 + ModData.GetInt(ElecCounterKey, 0);
                if (ModuleSlotCount() < MaxModuleSlots)
                    builder.AddLine(UpgradeLine(TtUpModulesKey, "item_common_electronic_name", "Electronic Parts",
                                                elecUsed, MaxModuleSlots * 3), ignoreEmpty: true, color: color);
                // 种子槽（金属锭）：每放 1 个锭 +1 槽，最多 4 个锭；满 6 槽隐藏
                int ingotUsed = Math.Max(0, Math.Min(IngotSlotsMax, ModData.GetInt(IngotExtraKey, 0)));
                if (ingotUsed < IngotSlotsMax)
                    builder.AddLine(UpgradeLine(TtUpSeedsKey, "item_metal_ingot_name", "Metal Ingot",
                                                ingotUsed, IngotSlotsMax), ignoreEmpty: true, color: color);
                // 滤芯（任意三种滤芯）：0..6，每个 -15% 污染伤害
                if (FilterCount() < FilterMaxCount)
                    builder.AddLine(UpgradeLine(TtUpFilterKey, "item_water_filter_name", "Water Filter",
                                                FilterCount(), FilterMaxCount), ignoreEmpty: true, color: color);
                // 生长速度（营养片）：0..40，速度最高 8
                if (NutrientUsed() < NutrientTotal)
                    builder.AddLine(UpgradeLine(TtUpSpeedKey, "item_hydroponic_nutrient_tablet_name", "Nutrient Tablet",
                                                NutrientUsed(), NutrientTotal), ignoreEmpty: true, color: color);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：tooltip 追加失败 " + e.Message); }
        }

        /// <summary>
        /// 0.9.1060（第三方「水管水培补丁」v1.1.2 的功能之一）：给「水管水培之秘诀」纸条补上
        /// 作业速度（基础 4..8 + 模组性能加成，公式同原版 `ApplyBasicModuleEffect`）、
        /// 产量加成（`ModuleHelper.GetAjustedQuality`，质量加成 ÷ 质量系数）和原版的三条模组加成。
        ///
        /// 以前 `CreateMachineryTooltip` 对纸条整段跳过（0.9.931 的 owner 口径「悬停不要作业速度/状态」），
        /// 现在按补丁口径只给这三行，不带机器状态 / 耗电行。
        /// </summary>
        private static void AppendNoteMachineLines(RichTextBuilder builder, GameItem item)
        {
            try
            {
                // 若玩家同时装了第三方「水管水培补丁」(HydroPipeFix)，它也会给纸条加这三行
                //（GetTooltipBasic Postfix）→ 我们不再重复加，免得同一行出现两遍。
                if (HydroPipeFixLoaded()) return;
                try { RefreshModuleBonuses(item); } catch { }
                int baseSpeed = BaseGrowthSpeed();
                int speed = ApplyPerformanceToSpeed(baseSpeed, item);
                builder.AddLine(" ");
                if (speed != baseSpeed)
                {
                    builder.AddLine(Txt.Get(TtWorkSpeedUpKey)
                                        .Replace("{0}", baseSpeed.ToString()).Replace("{1}", speed.ToString()),
                                    ignoreEmpty: true,
                                    speed > baseSpeed ? RenderHandler.ColorPalette.LightGreen : RenderHandler.ColorPalette.LightCyan);
                }
                else
                {
                    builder.AddLine(Txt.Get(TtWorkSpeedKey).Replace("{0}", baseSpeed.ToString()),
                                    ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);
                }

                int quality = 0;
                try { quality = ModuleHelper.GetAjustedQuality(item); } catch { }
                var color = RenderHandler.ColorPalette.None;
                if (quality > 0) color = RenderHandler.ColorPalette.LightGreen;
                else if (quality < 0) color = RenderHandler.ColorPalette.LightRed;
                string signed = (quality >= 0 ? "+" : string.Empty) + quality;
                builder.AddLine(Txt.Get(TtYieldKey).Replace("{0}", signed), ignoreEmpty: true, color);

                try { MachineryHelper.AddTooltipModuleBonus(builder, item); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：纸条 tooltip 追加失败 " + e.Message); }
        }

        /// <summary>0.9.1060：第三方 HydroPipeFix 是否也装着（同进程已加载程序集名）。</summary>
        private static bool HydroPipeFixLoaded()
        {
            try
            {
                var asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    try { if (asms[i] != null && asms[i].GetName().Name == "HydroPipeFix") return true; }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        /// <summary>一条升级进度：`名称（材料名）：已用/总数`（材料名走原版本地化，取不到用英文兜底）。</summary>
        private static string UpgradeLine(string key, string materialKey, string materialFallback, int used, int total)
        {
            string mat = materialFallback;
            try { string v = Loc.Item(materialKey, materialFallback); if (!string.IsNullOrEmpty(v)) mat = v; } catch { }
            return Txt.Get(key).Replace("{0}", mat).Replace("{1}", used.ToString()).Replace("{2}", total.ToString());
        }

        /// <summary>
        /// 读档后水龙头 tooltip（含「升级：」三行）丢失的根因修复。
        ///
        /// 原版水龙头出厂带 `IS_TOOLTIP_DISABLED_TAG`（MiscItemDirectory.cs:1034），
        /// 只有买下「更好的水龙头」（GUTTERFLOW_TAP / RUSTWATER_TAP）那一刻才摘掉
        /// （NetworkUpgradeList.cs:282/291 的解锁回调）。但每次读档 `EmporiumEntry.Start` →
        /// `AddAlwayItems()`（EmporiumEntry.cs:1131）都会重建水龙头、把 tag 打回来，而读档用的
        /// `LoadFaucetUpdate` → `ApplyFaucetState`（EmporiumEntry.cs:487-529）只换贴图/显隐、
        /// 不重摘 tag —— 于是买过 TAP 的存档读档后水龙头 tooltip 整块消失。tooltip 系统见 tag 就
        /// 整块不显示（ItemTooltipHandler.cs:50 → GameItemElement.HasTooltip GameItemElement.cs:963），
        /// `OnCreateTooltipLate` 不触发，我们的 `AppendTooltipLines` 自然也不跑。
        ///
        /// 修法：挂 `ApplyFaucetState` Postfix，只在 `tapUnlocked == true` 时补摘 tag
        /// （和原版解锁回调同口径；没买 TAP 的保持原样）。幂等，不重放 NetworkUpgrade 回调、避免重复执行。
        /// </summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.ApplyFaucetState))]
        internal static class FaucetTooltipTagPatch
        {
            private static void Postfix(EmporiumEntry __instance, bool tapUnlocked)
            {
                try
                {
                    if (!tapUnlocked) return;
                    if (__instance == null || __instance.faucet == null) return;
                    __instance.faucet.DisableTag("IS_TOOLTIP_DISABLED_TAG");
                }
                catch { }
            }
        }

        // ---------------- 改造触发：材料「用在机器上」接到水龙头（照原版 MaterialDirectory 模式） ----------------

        [HarmonyPatch(typeof(MaterialDirectory), nameof(MaterialDirectory.CanIngotTarget))]
        internal static class CanIngotTargetPatch
        {
            private static void Postfix(GameItem source, GameItem target, ref bool __result)
            {
                if (__result) return;
                if (IsFaucet(target) && CanUpgradeSeedsByIngot()) __result = true;
            }
        }

        [HarmonyPatch(typeof(MaterialDirectory), nameof(MaterialDirectory.OnIngotTarget))]
        internal static class OnIngotTargetPatch
        {
            private static bool Prefix(GameItem source, GameItem target)
            {
                // 没选特质就完全别插手：让原版分派照常跑（否则会吞掉原版行为）
                if (PerkOn && IsFaucet(target)) { OnIngotUsed(source); return false; }   // 我们接管，不跑原版分派
                return true;
            }
        }

        [HarmonyPatch(typeof(MaterialDirectory), nameof(MaterialDirectory.CanScrapMetalTargetItem))]
        internal static class CanScrapTargetPatch
        {
            private static void Postfix(GameItem source, GameItem target, ref bool __result)
            {
                if (__result) return;
                if (IsFaucet(target) && CanUpgradeOutput()) __result = true;
            }
        }

        [HarmonyPatch(typeof(MaterialDirectory), nameof(MaterialDirectory.OnScrapMetalTargetItem))]
        internal static class OnScrapTargetPatch
        {
            private static bool Prefix(GameItem source, GameItem target)
            {
                // 没选特质就完全别插手：让原版分派照常跑
                if (PerkOn && IsFaucet(target)) { UpgradeOutput(source); return false; }   // 我们接管，不跑原版分派
                return true;
            }
        }

        // ---- 2026-12-30：原版「模组舱扩建套件」(module_bay_expansion_kit) 对我们的纸条机器扩容 ----
        // 原版套件只接受带 STANDARD_MACHINE_TAG 的机器；纸条是文档机器、故意不带该标签（会被当普通机器显示耗电）。
        // 因此由我们在 GameItem 目标判定上放行：套件 → 本模组纸条（还差 MODULE_UPGRADE_STAGE_INT 可扩）。
        private static bool CanExpandNoteByKit(GameItem kit, GameItem target)
        {
            try
            {
                if (kit == null || target == null) return false;
                if (kit.identifier != "module_bay_expansion_kit") return false;
                if (!IsHydroManual(target)) return false;
                if (!Active) return false;
                int stage = 0;
                try { stage = target.GetTagReadonly("MODULE_UPGRADE_STAGE_INT").GetInt(); } catch { }
                return stage < 2;
            }
            catch { return false; }
        }

        internal static void ExpandNoteModuleBay(GameItem target, GameItem kit)
        {
            try
            {
                if (target == null) return;
                int stage = 0;
                try { stage = target.GetTagReadonly("MODULE_UPGRADE_STAGE_INT").GetInt(); } catch { }
                if (stage >= 2) return;
                int next = stage + 1;
                target.ModifyTag("MODULE_UPGRADE_STAGE_INT", st => st.Enable().SetInt(next));
                var bay = _moduleBay;
                if (bay != null)
                {
                    // 0.9.1049：扩建套件只放大原版大模组舱自己的 7×5 形状；电子元件的额外槽位是另外的独立网格，不受影响
                    try { bay.SetShape(ModuleBayShapeForStage(next), ModuleZoneWidth); bay.Validate(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组舱扩容 SetShape 失败 " + e.Message); }
                }
                try { if (kit != null) StartingPerkContent.ConsumeUpgradeMaterial(kit); } catch { }
                try { if (target != null) target.unitValue += 100L; } catch { }
                try { EmporiumAudioPlayer.Instance?.ratchet?.Play(); } catch { }
                try { if (_moduleZoneStack != null) _moduleZoneStack.Validate(); } catch { }
                try { if (_window != null) _window.Validate(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：模组舱扩建套件 → 模组舱阶段 " + next + "/2");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组舱扩容失败 " + e.Message); }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget), new[] { typeof(GameItem) })]
        internal static class KitMayTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try { if (!__result && CanExpandNoteByKit(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget), new[] { typeof(GameItem) })]
        internal static class KitCanTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try { if (!__result && CanExpandNoteByKit(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target), new[] { typeof(GameItem) })]
        internal static class KitTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                try
                {
                    if (CanExpandNoteByKit(__instance, targetItem)) { ExpandNoteModuleBay(targetItem, __instance); return false; }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：模组舱扩建套件使用失败 " + e.Message); }
                return true;
            }
        }

        // ---- 电子元件（普通）：`MaterialDirectory.Electronic()` 的 onThisTargetItemFunc 走 ModuleHelper，
        //      所以这里挂 ModuleHelper 的两个方法（src\HydroQuestion.cs 顶部有说明）。

        [HarmonyPatch(typeof(ModuleHelper), nameof(ModuleHelper.CanElectronicPartTarget))]
        internal static class CanElectronicsTargetPatch
        {
            private static void Postfix(GameItem electronicPart, GameItem target, ref bool __result)
            {
                if (__result) return;
                if (IsFaucet(target) && CanUpgradeModuleSlots()) __result = true;
            }
        }

        [HarmonyPatch(typeof(ModuleHelper), nameof(ModuleHelper.RestoreModule))]
        internal static class OnElectronicsTargetPatch
        {
            private static bool Prefix(GameItem gameItem, GameItem electronicPart)
            {
                // 电子元件用在龙头上 → 我们接管；原版这一段是「把元件装进模块槽」，对龙头没意义，跳过。
                // 没选特质时必须放行原版逻辑（否则等于替所有人吞掉了原版行为）。
                if (PerkOn && IsFaucet(gameItem)) { OnElectronicsUsed(electronicPart); return false; }
                return true;
            }
        }

        /// <summary>
        /// 「水管升级」白名单 —— **只认显式 id，不扫名字、不按子串**（admin 2026-11-18 定案）。
        ///
        /// 空白的原因：2026-11-18 全盘核对过本机已装的 61 个 mod DLL / 17 个会碰到 StartingPerk 的 mod，
        /// **没有任何一个**自造水龙头升级 id（没有任何一个 mod 出现过 `GUTTERFLOW_TAP` / `RUSTWATER_TAP`
        /// 以外的 TAP 类升级字面量；PerkShop 的 `PerkMirror.cs:125` 也是直接引用原版那两个 id）。
        /// 所以这里先留空；将来真遇到「更好的水龙头」这类用自有 id 的 mod，请把**核对过的那个 id**
        /// 加进来并在这一行写清出处（哪个 mod / 哪行代码 / 它是不是真的水龙头），不要回到子串扫描。
        /// 玩家「豹」2026-11-16 报过的那种冲突，现在由下面第二条路兜住：
        /// 任何 mod 只要调 `NetworkUpgrade.Unlock()`，`OnNetworkUpgradeUnlocked` 会按**效果**接住。
        /// </summary>
        private static readonly string[] ExtraTapUpgradeIds =
        {
            // 例："SOME_MOD_FAUCET_TAP",   // <mod 名>（工坊 id），<文件:行>，效果 = 解锁水龙头
        };

        internal static bool TapUnlocked()
        {
            try { if (EmporiumEntry.IsWaterTapUnlocked()) return true; } catch { }

            for (int i = 0; i < ExtraTapUpgradeIds.Length; i++)
            {
                try
                {
                    if (NetworkUpgrade.IsUnlocked(ExtraTapUpgradeIds[i]))
                    {
                        LogOnce("tap-upgrade:" + ExtraTapUpgradeIds[i],
                                "水管水培：白名单里的水管升级已解锁 " + ExtraTapUpgradeIds[i]);
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        /// <summary>同一条诊断只打一次（避免热路径刷屏）。</summary>
        private static readonly HashSet<string> _loggedOnce = new HashSet<string>();

        private static void LogOnce(string key, string message)
        {
            try
            {
                if (_loggedOnce.Contains(key)) return;
                _loggedOnce.Add(key);
                DiagSwitch.Log(Plugin.LogTag + " " + message);
            }
            catch { }
        }

        /// <summary>
        /// 是不是真正的「?」占位假物品（`ItemDirectory.CreateEmptyItem()` 造的 dummy）。
        /// 反编译核实：那东西是 `new GameItemElement(identifier, "Items/itematlas", "unknown")`
        /// （ItemDirectory.cs:10-13）→ `spritePath == "unknown"`。
        /// 别的 mod 的**真实**物品在读档/开局瞬间 `identifier` 可能暂时为空，但它的 spritePath 是真实贴图，
        /// 不是 "unknown"，所以这里跳过它、不再误伤（2026-11-21 玩家太阳报「Strange Traits 开局加物品不生效」）。
        /// </summary>
        private static bool IsDummyPlaceholder(GameItem it)
        {
            try { return it != null && it.spritePath == "unknown"; }
            catch { return false; }
        }

        /// <summary>
        /// 清掉存档里 identifier 为空（界面上就是「?」占位）的物品。
        ///
        /// 玩家反馈（0.9.319）：开箱者开局会生成两个 "?" 物品，**丢不掉也销毁不掉，读档还在**。
        /// 这些是 `ItemSpawner.Spawn("")` 产生的 dummy；来源已经在 `CrackerScenario.Place` 里拦掉，
        /// 这里负责把已经进过存档的清干净，让受害者不用重开档。
        /// </summary>
        internal static void CleanupDummyItems()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var seen = new System.Collections.Generic.List<GameItem>();
                int killed = 0;
                foreach (var list in new[] {
                    entry.GetAllOwnedItems(isBurglary: false, includeAfterhour: true),
                    entry.GetAllItems() })
                {
                    if (list == null) continue;
                    foreach (var it in list)
                    {
                        if (it == null) continue;
                        string id = null;
                        try { id = it.identifier; } catch { continue; }
                        if (!string.IsNullOrEmpty(id)) continue;
                        // ⚠ 2026-11-21 修（玩家太阳报「Strange Traits 开局加物品不生效」）：
                        //   以前这里把**所有** identifier 为空的店内容器物品都当「?」占位处理 —— 读档/开局瞬间
                        //   别的 mod 的真实物品 id 还没走完工厂重建（暂时为空）时会被误伤（挪进背包/销毁）。
                        //   现在只认真正的占位 dummy（spritePath == "unknown"），真实物品一律跳过。
                        if (!IsDummyPlaceholder(it)) continue;
                        bool dup = false;
                        foreach (var v in seen) if (object.ReferenceEquals(v, it)) { dup = true; break; }
                        if (dup) continue;
                        seen.Add(it);
                    }
                }
                foreach (var it in seen)
                {
                    // ⚠ 2026-11-17 审计 HIGH-1：读档瞬间真实物品（种子/产物/别的 mod 物品）的
                    //   identifier 可能还没走完工厂重建、暂时为空 —— 直接 Destroy 会吞真货。
                    //   这里和窗口路径保持一致：先还进物品栏，放不下才销毁，两种结果都写日志。
                    bool rescued = false;
                    try
                    {
                        ModHelper.MoveItemToInventory(it);
                        rescued = it.parentInventory != null;
                    }
                    catch { }
                    if (rescued)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：店内有一件 identifier 为空的物品，已还进物品栏（不再直接销毁，防止吞种子/产物）");
                        continue;
                    }
                    try
                    {
                        it.Destroy();
                        killed++;
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：identifier 为空的店内物品放进物品栏失败，只能销毁");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 清理空 identifier 物品失败 " + e.GetType().Name + ": " + e.Message); }
                }

                // ⚠ 玩家反馈（2026-11-11，截图）：水培窗口的产出斗里卡着一件显示成「?」的物品，
                //   tooltip 还是别的机器的「淤积的槽位 / 堵塞」—— 它不在店内的容器里，上面两个
                //   `GetAllItems()/GetAllOwnedItems()` 扫不到（窗口挂在档案箱里的纸条身上）。
                //   所以这里额外把**我们自己窗口里**的空 identifier 假物品也清掉。
                try
                {
                    // ⚠ 铁律：这里**绝对不能**调 EnsureWindow()。
                    // 它找不到存档里那张纸条时会「现造一张」，而 CleanupDummyItems 是周期性逻辑
                    //（每次开门/读档后都会跑）。老存档档案箱没就绪时就会一张一张造下去：
                    // 档案箱物品越来越多 → 界面重建越来越慢 → 越来越卡 → 直到闪退。
                    // 所以这里只做「接管已有的」，一张都不许新建。
                    EnsureWindowIfExists();
                    if (_manual != null)
                    {
                        var kids = GraphUtils.FindAllChildrenType<GameItem>(_manual);
                        if (kids != null)
                        {
                            foreach (var it in kids)
                            {
                                if (it == null) continue;
                                string id = null;
                                try { id = it.identifier; } catch { continue; }
                                if (!string.IsNullOrEmpty(id)) continue;
                                if (!IsDummyPlaceholder(it)) continue;   // 同上：只清真正的「?」占位 dummy
                                // ⚠ 2026-11-17（玩家 lockmanX：「水管水培的种子为什么 sl 后被吞了」）：
                                //   以前这里**直接 Destroy**。可读档瞬间窗口里的物品可能还没走完工厂重建，
                                //   identifier 暂时是空的 —— 于是真种子被当成「占位物品」销毁掉了。
                                //   现在改成先还给玩家物品栏，实在放不下才销毁，并且一定写日志。
                                bool rescued = false;
                                try
                                {
                                    ModHelper.MoveItemToInventory(it);
                                    rescued = it.parentInventory != null;
                                }
                                catch { }
                                if (rescued)
                                {
                                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：窗口里有一件 identifier 为空的物品，"
                                                     + "已还给物品栏（不再直接销毁，防止吞种子）");
                                    continue;
                                }
                                try
                                {
                                    it.Destroy();
                                    killed++;
                                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：identifier 为空的物品放进物品栏失败，"
                                                     + "只能销毁（如果这是你的种子，请看这条日志）");
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 清理水培窗口里的占位物品失败 " + e.Message); }

                // ⚠ owner 2026-11-11 定性：截图里产出斗那件「?」+「淤积的槽位 / 堵塞」
                //   是「更好的水龙头（Faucet Filter）」的滤芯/模组，被旧版 `SalvageFromLegacyTap`
                //   当成「我们的旧窗口」搬进来的。那是**有 identifier 的真物品**，上面的空 id 清扫动不了它。
                //   所以这里再补一遍：窗口里既不是种子、也不是我们认识的作物产出的东西，
                //   一律还给玩家的物品栏（产出斗是只出不进的，留在里面玩家拿不出来）。
                try
                {
                    if (_manual != null)
                    {
                        int moved = 0;
                        string[] produce = { "nutrifruit", "meal_cap", "dream_cap", "nightmare_cap", "coffee_bean",
                                             "kotton_fiber", "fillerweed", "bloomberry", "hydroreed", "wine_berry" };
                        var kids2 = GraphUtils.FindAllChildrenType<GameItem>(_manual);
                        if (kids2 != null)
                        {
                            foreach (var it in kids2)
                            {
                                if (it == null) continue;
                                string id = null;
                                try { id = it.identifier; } catch { continue; }
                                if (string.IsNullOrEmpty(id)) continue;
                                bool seed = false, growing = false;
                                try { seed = it.IsTag("SEED"); } catch { }
                                try { growing = it.IsTag("GROWING_TAG"); } catch { }
                                if (seed || growing) continue;
                                // ⚠ owner 2026-11-14：「进料斗就是可以放在产物区啊，原版水培机就是可以，
                                //   这也是进料斗最常用的用途之一」。
                                //   原版 `HopperHelper.MayBypassGridRules` 让斗绕过产出斗「只出不进」的过滤
                                //   （`GameGridInventory.MayHaveValidInventorySlot:806` 命中就直接 return true，
                                //   跳过容器自己的 `mayInventoryAddItemFunc`），所以玩家把**进料斗/出料斗**
                                //   拖进产出区是**有意的正常玩法**：斗会把收成自动搬去它连着的另一端。
                                //   以前的清扫把它当成「别的 mod 混进来的部件」，每天开门 `MoveItemToInventory`
                                //   搬回物品栏 —— 玩家 DeadRus「水管水培每天早上都把放进去的进料斗都吐出来」
                                //   就是这一步干的。斗一律保留，不再动它。
                                bool hopper = false;
                                try
                                {
                                    hopper = it.IsTag("HOPPER_INTAKE_TAG") || it.IsTag("HOPPER_OUTLET_TAG");
                                }
                                catch { }
                                if (hopper)
                                {
                                    if (!_loggedKeepHopper)
                                    {
                                        _loggedKeepHopper = true;
                                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：产出区的进料斗/出料斗保留（" + id
                                                  + "）—— 斗放在产物区是正常用法，不再搬走");
                                    }
                                    continue;
                                }
                                if (Array.IndexOf(produce, id) >= 0) continue;
                                // ⚠ 审计 LOW-1：`produce` 是写死白名单，第三方 mod 的作物产物不在表里
                                //   会被当「外来物」搬出产出斗。加一道：玩家自己拥有的东西一律保留
                                //   （多半是别的 mod 的作物/产物），只有**非拥有**的真·外来部件（例如
                                //   「更好的水龙头」塞进来的滤芯）才搬回物品栏。
                                try { if (GeneralHelper.IsItemOwned(it)) continue; } catch { }
                                int n = 0;
                                try
                                {
                                    try { ModHelper.MoveItemToInventory(it); } catch { }
                                    if (it.parentInventory != null) n = 1;
                                }
                                catch { }
                                if (n > 0)
                                {
                                    moved++;
                                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：产出斗里混进的非作物物品 " + id
                                              + " 已还回物品栏（多半是别的 mod 的水龙头部件）");
                                }
                            }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 清理水培窗口里的外来物品失败 " + e.Message); }

                if (killed > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 已清掉 identifier 为空的占位物品 " + killed + " 件");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 清理占位物品失败 " + e.Message); }
        }

        /// <summary>0.9.314 / 0.9.315-0.9.319 用过的物品 id（只用于清理与迁移，不再注册、不再发放）。</summary>
        private static readonly string[] LegacyItemIds =
        {
            "dsp_hydroponic_rack",   // 0.9.314 的「水培槽」物品
            "dsp_hydro_rack",        // 同上的备用拼写
            "dsp_hydro_device",      // 早期「隐形设备」方案（如果某个存档里真的留了一件）
        };
        // 2026-11-29 冗余清查：LegacyRackId 常量已删（LegacyItemIds[0] 已含同值字符串）

        /// <summary>
        /// 清掉旧方案遗留在存档里的物品（0.9.314 的「水培槽」、早期「隐形设备」）。
        /// owner 明确不要这些物件，而且这些 id 现在已经不注册了，留着就是一坨打不开的垃圾。
        /// 每次读档 / 每天开门扫一遍，扫到就先搬走里面的东西、再销毁本体。
        /// </summary>
        internal static void CleanupLegacyRack()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var victims = new System.Collections.Generic.List<GameItem>();
                CollectVictims(entry.GetAllItems(), victims);
                CollectVictims(entry.GetAllOwnedItems(isBurglary: false, includeAfterhour: true), victims);
                int killed = 0, kept = 0;
                foreach (var it in victims)
                {
                    // 里面可能还长着作物 —— 先搬进纸条，再销毁，别把玩家的东西一起删了。
                    // 窗口建不起来就**这一轮先不删**，等下次读档/开门再来，宁可留着垃圾也别吞东西。
                    bool hasContent = false;
                    try
                    {
                        var cw = it.contentWindow;
                        if (cw != null && !ReferenceEquals(cw, _window) && HasItems(cw)) hasContent = true;
                    }
                    catch { }
                    if (hasContent)
                    {
                        EnsureWindow();
                        if (_window == null) { kept++; continue; }
                        try { SalvageFrom(it.contentWindow, "旧「" + (it.identifier ?? "?") + "」"); }
                        catch { }
                    }
                    try { it.Destroy(); killed++; }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：清遗留水培槽失败 " + e.Message); }
                }
                if (killed > 0) DiagSwitch.Log(Plugin.LogTag + " 水管水培：已清掉旧方案遗留的物品 " + killed + " 件");
                if (kept > 0) DiagSwitch.Warn(Plugin.LogTag + " 水管水培：还有 " + kept + " 件旧物品里有东西没搬走，本轮先不删（窗口没建起来）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：清遗留物品失败 " + e.Message); }
        }

        private static void CollectVictims(System.Collections.Generic.List<GameItem> list, System.Collections.Generic.List<GameItem> into)
        {
            if (list == null) return;
            foreach (var it in list)
            {
                if (it == null) continue;
                string id = "";
                try { id = it.identifier ?? ""; } catch { }
                if (Array.IndexOf(LegacyItemIds, id) < 0) continue;
                bool dup = false;
                foreach (var v in into) if (object.ReferenceEquals(v, it)) { dup = true; break; }
                if (!dup) into.Add(it);
            }
        }

        /// <summary>读不到当天水质时的兜底：原版 `StoreStation.todayRustwaterPurity` 的默认值（9000 = 90%）。</summary>
        private const int DefaultPurity = 9000;

        internal static int TodayPurity()
        {
            try
            {
                var station = StoreStation.Instance;
                if (station == null) return -1;
                if (NetworkUpgrade.IsUnlocked("RUSTWATER_TAP")) return station.todayRustwaterPurity;
                if (NetworkUpgrade.IsUnlocked("GUTTERFLOW_TAP")) return station.todayGutterflowPurity;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// 造物品：必须走 `DirectoryMaster.Item(id)`，跟原版 `PlantHarvestContext.OutputById` 一致。
        /// 用 `ItemSpawner.Spawn` 造出来的实例是「未拥有」的，进作物输出区会显示成问号、
        /// tooltip 变成「(未拥有) bloomberry」—— 就是玩家反馈的荧光莓那事。
        /// </summary>
        private static GameItem MakeItem(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            GameItem item = null;
            try { item = DirectoryMaster.Item(id); } catch { }
            if (item == null)
            {
                try { item = ItemSpawner.Spawn(id); } catch { }
            }
            if (item == null) return null;
            try { ModHelper.SetItemOwnerShip(item, true); } catch { }
            return item;
        }
        /// <summary>
        /// 开局发哪几颗种子：固定 **2 颗填料草**（owner 2026-11-27）。
        /// 不再随机、也不再读 ModData 的选择记录；老档里遗留的 `dsp_hydro_seed_pick` 键不再使用（无害）。
        /// </summary>
        private static string[] StartingSeedsToGrant()
        {
            return StartingSeedIds;
        }

        internal static void EnsureSeeds()
        {
            if (!Active) return;
            try
            {
                if (ModData.GetInt(GrantedKey, 0) == 1) return;

                var seeds = StartingSeedsToGrant();
                if (seeds == null || seeds.Length == 0) return;

                int made = ModData.GetInt(MadeCountKey, 0);
                if (made >= seeds.Length) { ModData.SetInt(GrantedKey, 1); return; }

                int added = 0;
                // owner 2026-11-27 定稿：初始 2 颗填料草种子（固定，不随机）
                for (int i = made; i < seeds.Length; i++)
                {
                    string id = seeds[i];
                    var seed = MakeItem(id);
                    if (seed == null) continue;

                    if (!Place(seed))
                    {
                        try { seed.Destroy(); } catch { }
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：种子 " + id + " 放不进任何容器，下次补发");
                        break;
                    }
                    added++;
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：发放开局种子 " + id + "（"
                              + (made + added) + "/" + seeds.Length + "）");
                }

                if (added > 0) ModData.SetInt(MadeCountKey, made + added);
                if (made + added >= seeds.Length) ModData.SetInt(GrantedKey, 1);
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：开局种子只发出 " + (made + added) + "/"
                              + seeds.Length + "，下次开门继续补");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：发放开局种子失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把一件物品真正放进世界：主物品栏 → 原版回落链（主栏/后仓/柜台）→ 后仓 → 柜台。
        /// 玩家反馈「开局给的种子好像会被吞」——以前只调 `MoveItemToInventory`，
        /// 放不下时它静默失败，我们还照样把「已发放」标记打上，种子就凭空消失了。
        /// </summary>
        private static bool Place(GameItem item)
        {
            if (item == null) return false;
            try
            {
                ModHelper.MoveItemToInventory(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：放主物品栏失败 " + e.Message); }
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry != null) GraphUtils.EmporiumTryAdd(entry.invElement, item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：EmporiumTryAdd 失败 " + e.Message); }
            try
            {
                ModHelper.MoveItemToBackCounter(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：放后仓失败 " + e.Message); }
            try
            {
                ModHelper.MoveItemToFrontCounter(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：放柜台失败 " + e.Message); }
            return false;
        }

        /// <summary>
        /// 每个存档会话（读档 / 新开档）重置「这局是否已经尝试造过纸条」的闸门。
        /// 一个存档只该有一张纸条：一局里最多尝试建 1 次；建不出来（档案箱还没生成、
        /// 或塞不进去）就只打日志，等下一次读档/新开档，不在同一局里反复造。
        /// </summary>
        internal static void OnSaveSessionStart(string reason)
        {
            _spawnCount = 0;
            _lastPassiveTry = -999f;
            DiagSwitch.Log(Plugin.LogTag + " 水管水培：纸条闸门复位（" + reason + "）");
        }

        /// <summary>水管不送，只打诊断。解锁靠原版「沟渠水直供 / 铁锈水直供」。</summary>
        internal static void EnsureTap()
        {
            if (!Active) return;
            try { DiagSwitch.Log(Plugin.LogTag + " 水管水培：开局水管解锁=" + TapUnlocked()); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：检查水管失败 " + e.Message); }
        }

        /// <summary>本局选中的所有特质 id（诊断用，只取有意义的 id、最多 12 个）。</summary>
        private static string PerkList()
        {
            try
            {
                var list = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null;
                if (list == null || list.Count == 0) return "（空）";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < list.Count && i < 12; i++)
                {
                    var pk = list[i];
                    if (pk == null) continue;
                    if (sb.Length > 0) sb.Append(", ");
                    sb.Append(pk.id);
                }
                if (list.Count > 12) sb.Append(", …共 " + list.Count + " 个");
                return sb.ToString();
            }
            catch { return "（读不到）"; }
        }

        /// <summary>
        /// **开局发放**入口（owner 2026-11-20：「改成开局就发，别的发的时机不发了删掉」）。
        ///
        /// 只有这个入口会把 `_createArmed` 立起来 → `EnsureWindow()` 才允许真正新建纸条。
        /// 调用点只有两处，都在 `StartingOptions`：
        ///   · 新开档（`OnNewGame`）
        ///   · 局中拿到这个特质的「开局效果」（`ApplySinglePerkStartEffect`，例如「雄星壮志」随机发、
        ///     或者心灵重编程器增删特质）—— 这也算「第一次拿到这个特质」，和开局同义。
        /// 开门（`Plugin.HandleShutterOpened`）/ 读档（`Plugin.HandleGameLoaded`）继续调
        /// `EnsureSlots()`，那条路径不再新建，只负责把存档里那张纸条认领回来、把窗口接上。
        /// </summary>
        internal static void EnsureSlotsAtStart(string reason)
        {
            DiagSwitch.Log(Plugin.LogTag + " 水管水培：开局发放时机（" + reason + "）→ 本存档第一次发说明书");
            EnsureSlots();
        }

        private static bool IssuedEver()
        {
            try { return ModData.GetBool(ManualIssuedKey, false); } catch { return false; }
        }

        private static void MarkIssued(string reason)
        {
            try
            {
                if (IssuedEver()) return;
                ModData.SetBool(ManualIssuedKey, true);
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：本存档记为「说明书已发」（" + reason + "），之后不再补发");
            }
            catch { }
        }

        /// <summary>建好（或复用）两个种子槽的小窗口。</summary>
        internal static void EnsureSlots()
        {
            if (!Active) return;
            EnsureWindow();
            // 「纸条=机器」：把纸条的机器身份补齐（读档还原出来的纸条也走这里，幂等）
            try
            {
                if (_manual != null)
                {
                    HydroMachineCode.MakeMachine(_manual, "EnsureSlots");
                    if (_manual.onCycleEndSlotItemFunc == null)
                    {
                        var live = new List<GameSlotInventory>();
                        for (int i = 0; i < SeedSlotCount(); i++)
                        {
                            var sl = _slots != null && i < _slots.Length ? _slots[i] : null;
                            if (sl != null) live.Add(sl);
                        }
                        HydroMachineCode.BindNightCallback(_manual, live, _output);
                    }
                }
            }
            catch { }
            try { RefreshRefs(); } catch { }   // 读档/切场景后窗口里的格子可能已被游戏重建
            ClearSlotHighlights();             // 种子槽红框复位（理由见 ClearSlotHighlights）
        }

        /// <summary>
        /// 照抄原版机器建窗口的方式（MachineHydroponic.CreateMachineInventoryWindow 里那一套）：
        /// 每个槽一个 `MachineHelper.Panel`，再交给 `MachineHelper.CreateMachineryWindow` 拼窗口。
        /// 建好之后挂到 faucet 那个 GameItem 的 contentWindow 上 —— 原版
        /// `ItemMouseDoubleClickHandler.OpenContentAction` 就是靠 `item.contentWindow.Show(...)`
        /// 打开机器的，所以点水管会走原版那条路，不用我们自己判点击。
        /// </summary>
        // ---------------------------------------------------------------- 真物品：放在主储藏区里的说明书
        //
        // owner 定稿（v0.9.320）：做**一件真物品**（一张纸条），纸条上写「水管水培之秘诀，没了它你就没法在水管里种植物了」。
        //   · 水培窗口挂在这张纸条身上 —— 纸条所在容器（储藏区 backInvinvElement）由原版存档编码
        //     （`backInvJSON = EncodeSaveItem(backInvinvElement)` → `EncodeNodes` BFS），
        //     于是**槽里的种子/产出斗由游戏自己存**，不再靠 mod data；
        //   · owner 2026-11-19 定稿：纸条**不再放档案箱**（档案箱会被「更好的手册储存区」等 mod 换掉、
        //     且只收 DOCUMENT 类，塞不进去就悬空丢档），改放**主储藏区** `backInvinvElement`。
        internal const string ManualId = "dsp_hydro_manual";
        private const string ManualNameKey = "dsp_hydro_manual_name";
        private const string ManualDescKey = "dsp_hydro_manual_desc";
        private static GameItem _manual;
        private static GameSlotInventory _waterSlot;     // 隐藏水槽（挂在种子网格里的一格，供原版 GetWaterSlot 使用）
        internal static GameSlotInventory OurWaterSlot => _waterSlot;


        /// <summary>
        /// 每晚给水槽换一瓶「当天的水」——和原版水龙头取水完全同一句
        /// （`WaterHelper.cs:155`）：`AddWater(瓶, 1, 整瓶, useRange:true, 今天纯度, 今天纯度)`。
        /// 玩家不需要自己灌水，但水质判定走的就是这瓶水（交给原版 HandleNutriment/HandleContaminant）。
        /// </summary>
        internal static void RefillWaterForVanillaChecks(string reason)
        {
            try
            {
                if (_waterSlot == null) return;
                int purity = TodayPurity();
                int purity2 = purity <= 0 ? DefaultPurity : Math.Min(purity, 10000);

                // 瓶子只造一次：水槽里没有就放一瓶（原版水培机本来就必须有水槽+水）
                var bottle = _waterSlot.childItem;
                if (bottle == null)
                {
                    bottle = DirectoryMaster.Item("large_bottled_water");
                    if (bottle == null) { DiagSwitch.Warn(Plugin.LogTag + " 水管水培：造不出水瓶（" + reason + "）"); return; }
                    try { bottle.EnableTag("CONTAINER_TAG"); } catch { }
                    try { bottle.mayInventoryRemoveItemFunc = (GameItem _i, GameInventory _g) => true; } catch { }
                    if (GraphUtils.TryAcceptAll(_waterSlot, bottle) > 0)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：水瓶放不进隐藏水槽（" + reason + "）");
                        try { bottle.Destroy(); } catch { }
                        return;
                    }
                }

                // 倒空 → 灌当天的水（和原版水龙头同一句，WaterHelper.cs:155）
                try
                {
                    int have = WaterHelper.GetCurrentCapacityML(bottle);
                    if (have > 0) WaterHelper.RemoveMl(bottle, have);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：倒空水瓶失败 " + e.Message); }
                try { WaterHelper.AddWater(bottle, 1, 9999999, useRange: true, purity2, purity2); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：灌水失败 " + e.Message); }
                // 酒精畅通：owner 2026-12-02 起改为在产水源头改各等级水管的杂质分布表
                // （AlcoholSmooth.Apply / WaterPremadeHelper.*ContaminantDistribution），
                // 这句 AddWater 灌出来的水天然就带淀粉/酒精，不用再事后搬一次。
                // 保留这次调用是为了兼容老特质的「配置还没重算」边缘时序（空实现）。
                try { AlcoholSmooth.ReplaceContaminants(bottle); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：补瓶子失败 " + e.Message); }
        }

        /// <summary>工厂造出来（= 读档还原出来）的最后一张纸条。玩家把它塞进我们扫不到的容器时靠它兜底。</summary>
        private static GameItem _factoryLast;
        private static bool _registered;
        // 本次会话已经「现造」过几张说明书。纸条是**一件真物品**，一个存档只该有一张，
        // 而且真正让它进存档的是 `EnsureInStorage`（储藏区没生成 / 放不进就白造）。
        // 所以闸门按「每个存档会话最多尝试 1 次」来定：造不出来就等下一次读档/新开档，
        // 绝不在这局里反复造（玩家反馈 2026-11-11「更新后老存档打开会越来越卡」）。
        private static int _spawnCount;
        private const int SpawnCap = 1;

        /// <summary>
        /// 「这个存档已经发过说明书」——存在**存档内** mod data 里（`ModData` 按存档分区）。
        ///
        /// owner 2026-11-20：「改成开局就发，别的发的时机不发了删掉」。
        /// 落地口径：**本存档只发一次**。
        ///   · 开局（`EnsureSlotsAtStart`）第一次调用就发；
        ///   · 如果那次主物品栏还没就绪、没造出来，之后任意一次 `EnsureWindow` 都会接着补 ——
        ///     但这仍然是「开局那一次发放」，不是「等水管解锁再发」；
        ///   · 一旦发出去（或者本存档里本来就有一张），标记落下，**之后永不重发**，
        ///     玩家自己弄丢/卖掉也不补（这是 owner 明确要的口径）。
        /// </summary>
        private const string ManualIssuedKey = "dsp_hydro_manual_issued";
        /// <summary>
        /// 「这个存档里已经重置过纸条闸门」——存在**存档内** mod data 里（ModData 是按存档分区的）。
        /// 玩家「豹」「凤凡」2026-11-17 报：「说明书纸条只有刚进游戏那次开局会给，
        /// 已经进过游戏再重开档就刷不出来」。
        /// 根因：`_spawnCount` 是进程级静态量，而新开档时的复位调用
        /// （`StartingOptions.cs:563`）包在 `if (Has(PerkHydroQuestion))` 里 ——
        /// 第二次开档时那个时机特质列表还没铺好，`Has` 为假 → 复位没执行 →
        /// 闸门还停在上一个存档的 1，于是这张纸条永远不再生成。
        /// 这里改成用 per-save 标记判断：新存档读到 false 就无条件复位一次。
        /// </summary>
        private const string NoteSessionKey = "dsp_hydro_note_session";

        /// <summary>把说明书物品 id 注册进游戏的 mod 物品目录（存档靠 id 重建它）。</summary>
        internal static void TryRegisterManual()
        {
            if (_registered) return;
            try
            {
                if (DirectoryMaster.GetFactory<GameItem>(ManualId) != null) { _registered = true; return; }
            }
            catch { }
            try
            {
                var dir = UnityEngine.Object.FindObjectOfType<ModItemDirectory>();
                if (dir == null) return;
                dir.Add(ManualId, CreateManual);
                _registered = true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：注册说明书失败 " + e.Message); }
        }

        internal static void OnItemDirectoryInit(ModItemDirectory dir)
        {
            try
            {
                if (dir == null) return;
                if (DirectoryMaster.GetFactory<GameItem>(ManualId) == null) dir.Add(ManualId, CreateManual);
                _registered = true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：目录回调注册失败 " + e.Message); }
        }

        /// <summary>物品工厂：一张写着秘诀的纸条，自带水培窗口。</summary>
        private static GameItem CreateManual()
        {
            var window = BuildWindow(bindAsCurrent: false);   // 工厂建的窗口不许抢 _window
            var item = ItemDirectory.CreateEmptyItem(ManualId);
            try { item.SetContentWindow(window); } catch { }
            try { item.SetSpriteAndShape("Items/items_tool", "postit"); } catch { }
            try { item.name = Txt.Get(ManualNameKey); } catch { item.name = "hydroponics note"; }
            try { item.shortDescription = Txt.Get(ManualDescKey); } catch { }
            // ⚠ 2026-11-17 owner 定稿：
            //   · **不要带 `machinery` 标签**——那是「机器」身份，会让工具提示/机器系统把这张
            //     纸条当成机器来渲染（耗电、模块、状态那些），玩家是能看见的；
            //   · **要带文档标签**——照原版文档物品的写法（`MiscItemDirectory.cs:306-312` 报纸）：
            //       EnableTag("DOCUMENT") + SetGameItemType("DOCUMENT") + EnableTag("IMPORTANT_TAG")
            //     档案箱只收文档类，这也是纸条能安稳待在档案箱里的原因。
            //   存档语义不受影响：`EncodeNodes` 对**任何**物品都会顺着 `contentWindow` 编码子物体
            //   （GameItem.cs:50），所以种子/产出照样跟着这张纸条一起存，不需要机器标签。
            // ⚠ 2026-11-18 owner：**纸条本身就是那台水培机**（机器代码的移植版驱动它），
            //   不再往任何槽里放机器物品。
            try
            {
                HydroMachineCode.MakeMachine(item, "建纸条");
                var slotsFixed = new List<GameSlotInventory>();
                for (int i = 0; i < MaxSeedSlots; i++) { var sl = _slots != null && i < _slots.Length ? _slots[i] : null; if (sl != null) slotsFixed.Add(sl); }
                var outFixed = _output;
                item.onCycleEndSlotItemFunc = (GameItem cur, GameInventory parent, SlotMarker marker) =>
                {
                    try { HydroMachineCode.RunNight(cur, slotsFixed, outFixed, "全局扫描"); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：全局扫描结算异常 " + e.Message); }
                };
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：挂机器回调失败 " + e.Message); }
            try { item.EnableTag("DOCUMENT"); } catch { }
            try { item.SetGameItemType("DOCUMENT"); } catch { }
            try { item.EnableTag("IMPORTANT_TAG"); } catch { }
            item.unitValue = 0L;
            // ⚠ 2026-11-16（玩家 Creation：「放在背景板的小精灵柜子里面，隔天我就多了一个水培文件」）：
            //   纸条被玩家塞进**我们扫不到的容器**（装饰柜之类，不在 dossier / 各库存里）时，
            //   FindExistingManual 会扑空 → 下一局又造一张。工厂是读档时**唯一必经**的入口，
            //   所以在这里留一个引用：同一局里它一定指向存档还原出来的那张。
            _factoryLast = item;
            // ⚠ 不要给这张纸条加任何「拿不动 / 选不中 / 不可取出」的限制：
            //   `InventorySortHelper.CanSort()` 会对每个非锚定子物品检查 `MayRemove()`，
            //   只要有一件返回 false，整个档案箱的「整理」就直接不可用 ——
            //   玩家反馈（0.9.331）：「水培给档案箱塞的纸条疑似导致档案箱无法右键整理内容物」。
            //   所以它就是一个普通文档；档案箱自己的 `onUnloadChildItemFunc` 会把取出的东西送进后仓，
            //   不会丢。
            return item;
        }

        /// <summary>
        /// 照原版 `MachineHydroponic.cs:77`，在**种下去那一刻**给名字加一次「正在生长：」前缀，
        /// 但加之前判重：名字已经带前缀就不再叠。
        ///
        /// 原版只有一处调用点，我们有「首次进槽」和「老档回填」两处，读档/回填会重复调用，
        /// 于是叠成「正在生长：正在生长：正在生长：荧光莓种子」（玩家反馈 2026-11-11）。
        /// 只加这一层判重，其余行为保持 0.9.448 原样 —— 不再动标签、不再动进度。
        /// </summary>
        /// <summary>给「原版机器路径」用的包装（外层类可见性）。</summary>
        internal static void ApplyGrowingPrefixForMachine(GameItem seed) { ApplyGrowingPrefixOnce(seed); }

        private static void ApplyGrowingPrefixOnce(GameItem seed)
        {
            if (seed == null) return;
            try
            {
                string name = seed.name ?? "";
                string tmpl = Loc.Mechanic("mech_hydroponic_growing_prefix", "{0}");
                int brace = tmpl != null ? tmpl.IndexOf("{0}", StringComparison.Ordinal) : -1;
                string head = brace > 0 ? tmpl.Substring(0, brace) : null;
                if (!string.IsNullOrEmpty(head) && name.StartsWith(head, StringComparison.Ordinal)) return;
                seed.name = Loc.Mechanic("mech_hydroponic_growing_prefix", "{0}", name);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：加生长前缀失败 " + e.Message); }
        }

        /// <summary>造窗口（2 个种子槽 + 初始 10×12、最高 18×20 产出斗）。工厂和兜底都用它。</summary>
        /// <summary>
        /// 造一张水培窗口。
        /// ⚠ `bindAsCurrent` 必须能关：`CreateManual()`（存档系统解码纸条时走的工厂）也会调这里，
        /// 而工厂建出来的是一张**空窗口**。以前它无条件把 `_window/_slots/_output` 指过去，
        /// 于是读档后出现「点水龙头是空窗口、点纸条才有内容」两张并存的局面
        /// （玩家「伊尔果」2026-11-17 截图：上面标题「水龙头」全空，下面「水管水培之秘诀」装满产物）。
        /// 现在工厂路径传 false，不许它抢当前引用。
        /// </summary>
        private static PixelWindow BuildWindow(bool bindAsCurrent = true)
        {
            var seedGrid = new GridPixelElement(1, MaxSeedSlots + 1, isCentered: true);   // 种子槽 + 「清空」按钮
            var slots = new GameSlotInventory[MaxSeedSlots];
            // ⚠ 只装**当前该有几个**槽：多出来的格子留空（`childElements[i] == null` → 自动折叠），
            //   改造时再 Attach 补上。以前预建满 4 个再 SetActive(false) 藏，玩家看到开局就是 4 槽（bug）。
            for (int i = 0; i < SeedSlotCount(); i++)
            {
                var slot = CreateSeedSlot();
                slots[i] = slot;
                seedGrid.Attach(slot, 0, i);
                // 建网格时就把坐标表填上（我们自己的网格恒为 1 列 ⇒ 第 i 个槽就在 (0, i)）。
                // 不填的话 `ApplySeedSlots` 会读到 0/0 然后往 (0,0) 塞槽。
                if (i < MaxSeedSlots) { _slotX[i] = 0; _slotY[i] = i; }
            }
            try { seedGrid.Validate(); } catch { }

            var output = new GameGridInventory(OutputCols(), OutputRows());
            try { output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { }

            // 「清空」按钮（玩家 2026-11-11，dakesdealer：「怎么把多年生的植物去掉？希望能在水培界面加一个按键强制清除所有种子」）。
            // owner 2026-11-11 定布局：「种子输入要在右侧，清空按钮在种子槽位下方」
            // → 按钮放进**种子槽那块面板**里、排在 2 个槽位下面（照原版 `AnimalCage.CreateCageWindow()`：
            //   `grid = new GridPixelElement(1, 2, isCentered: true)`，槽在 (0,0)、按钮在 (0,1)）。
            // ⚠ `MachineryButton(text, callback, width, height)` 的后两个参数是**强制像素尺寸**
            //（`forceWidth/forceHeight`）：以前传 6×2 → 按钮被压成 6×2 像素，「清空」两个字根本装不下
            //（owner 截图：「清空键的按钮太小和字不匹配」）。不传就按文字自适应。
            try
            {
                var btn = new MachineryButton(Loc.Mechanic("livestock_feed_dispenser_empty", "Clear"),
                                              () => { try { ClearAllSlots(); } catch { } });
                seedGrid.Attach(btn, 0, MaxSeedSlots, 5, 5);   // 第 MaxSeedSlots 行 = 种子槽下方
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：清空按钮造不出来 " + e.Message); }

            // 水槽：**不挂进任何窗口**（挂进网格就会被渲染出来，owner 截图：种子格下面冒出一个大水瓶）。
            // 它只是原版伤害函数要的「机器水槽」数据容器（`WaterSlotPatch` 让 `GetWaterSlot(纸条)` 返回它），
            // 不需要显示；瓶子也不参与存档 —— 每晚都会倒空重灌。
            try
            {
                _waterSlot = new GameSlotInventory();
                _waterSlot.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                _waterSlot.mayInventoryRemoveItemFunc = (GameItem _1, GameInventory _2) => true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：水槽造不出来 " + e.Message); }

            // 2026-12-30（0.9.1049）：原版大模组舱是**独立的一张 7×5 网格**（按阶段 0/1/2 扩形）；
            // 电子元件解锁的额外槽位每个都是**独立的一张 5 格一行网格**，各自一个小面板，纵向排在原版舱下方。
            // 旧布局存档（0.9.1047/1048）的工厂窗口仍按旧存储顺序搭（含隐藏兼容竖槽），解码后由 Adopt 迁移成新布局。
            var moduleBay = new GameGridInventory(ModuleBayShape0, ModuleZoneWidth);
            SetupModuleGrid(moduleBay, BaseBayTypes, "module");
            bool legacyDecode = !bindAsCurrent && !HasNewModuleLayout() && ModuleSlotCount() > 0;
            var panelList = new List<MachineryPanel>
            {
                // 种子面板里有「槽 + 按钮」，照原版 AnimalCage 的写法**直接**用 MachineryPanel
                new MachineryPanel(Loc.Mechanic("mech_hydroponic_label_seed", "Seeds"), seedGrid, "seed"),
            };
            if (legacyDecode)
            {
                // 旧存储顺序：种子 / 模组舱 / 输出 / 隐藏的旧独立槽位（让旧档的 BFS 存储格下标对得上）
                panelList.Add(MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_module", "Module"), moduleBay, "module"));
                panelList.Add(MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_output", "Harvest"), output, "output"));
                for (int i = 0; i < ModuleSlotCount(); i++) panelList.Add(NewLegacyCompatStrip(i));
            }
            else
            {
                // 新布局：模组面板内容 = 纵向堆叠（原版舱 + 每个额外槽位的独立小面板）
                var stack = new MachineryStack(true, 8);
                try { stack.SetAlign(MachineryStack.Align.Center); } catch { }
                stack.Add(new MachineryIntake(moduleBay));
                for (int i = 0; i < ModuleSlotCount(); i++)
                {
                    var g = NewModuleSlotGrid(i);
                    stack.Add(NewModuleSlotPanel(i, g));
                }
                panelList.Add(MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_module", "Module"), stack, "module"));
                panelList.Add(MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_output", "Harvest"), output, "output"));
            }
            var panels = panelList.ToArray();
            var w = MachineHelper.CreateMachineryWindow(true, panels);
            try
            {
                var row0 = w.childElement as MachineryPanelRow;
                if (row0 != null) row0.SetColumns(3);   // 种子 / 模组分区 / 输出 三列
            }
            catch { }
            try { w.Validate(); } catch { }
            try { w.Hide(); } catch { }

            if (bindAsCurrent)
            {
                _window = w;
                _slots = slots;
                _output = output;
                try { DiscoverModuleZone(w.childElement as MachineryPanelRow); } catch { }
                ApplySeedSlots();   // 改造前多出的槽先隐藏
                ApplyModuleSlots();
            }
            try
            {
                if (w.handler != null && w.handler.gameObject != null) w.handler.gameObject.name = WindowMarker;
            }
            catch { }
            return w;
        }

        /// <summary>把已有的窗口接管进来（读档时工厂已经建好窗口，槽位从面板角色里取）。</summary>
        private static void Adopt(PixelWindow w)
        {
            _window = w;
            _output = null;
            for (int i = 0; i < _slots.Length; i++) _slots[i] = null;
            try
            {
                if (w == null || w.childElement == null) return;
                var row = w.childElement as MachineryPanelRow;
                if (row == null) return;
                var seedGrid = PanelContent(row, "seed") as GridPixelElement;
                if (seedGrid != null)
                {
                    // ⚠ 2026-12-03 #109 第一层修（玩家报「水管水培 + 牧场物语同开，种子过夜后
                    //   悬停不显示信息」）：
                    //   以前写死 `seedGrid.GetElement(0, i)` —— 那个坐标是建立在我们自己
                    //   `GridPixelElement(1, MaxSeedSlots)` 的布局上的。而
                    //     · `GetElement(x, y)` 内部是 `childElements[y * gridWidth + x]`
                    //       （GridPixelElement.cs:392-396），**依赖 `gridWidth`**；
                    //     · `gridWidth` 是 `public readonly int`（GridPixelElement.cs:17），建网格时就定了。
                    //   所以只要第三方 mod 把种子槽的网格做成多列（或改了格子顺序），
                    //   `(0, i)` 算出来的下标就会错位、甚至越界抛异常（被外层 catch 吞掉），
                    //   结果是 `_slots[]` 全为 null ⇒ 后面 `RestoreState` 的 `total` 判据恒为 0
                    //   ⇒ 每次都掉进「重建兜底」⇒ 重建出来的种子丢了别的 mod 挂的委托 ⇒ 悬停不显示信息。
                    //
                    //   现在改成**按行优先遍历整个网格、按出现顺序收集 `GameSlotInventory`**：
                    //   不管 `gridWidth` 是 1 列还是多列、槽在第几格，都能认出来。
                    int got = 0;
                    int gw = Math.Max(1, seedGrid.gridWidth);
                    int gh = seedGrid.gridHeight;    // 也是 public readonly，同 GridPixelElement.cs:18
                    for (int y = 0; y < gh && got < MaxSeedSlots; y++)
                    {
                        for (int x = 0; x < gw && got < MaxSeedSlots; x++)
                        {
                            PixelElement el = null;
                            try { el = seedGrid.GetElement(x, y); } catch { el = null; }
                            var slotEl = el as GameSlotInventory;
                            if (slotEl == null) continue;
                            _slots[got] = slotEl;
                            HookSeedSlot(slotEl); // 读档接管已有槽：补挂内容变化回调 + 种子目标委托
                            _slotX[got] = x;      // ⚠ 连坐标一起记：网格未必是 1 列（见 _slotX 的注释）
                            _slotY[got] = y;
                            got++;
                        }
                    }
                }
                _output = PanelContent(row, "output") as GameGridInventory;

                // 2026-12-30（0.9.1049）：模组区可能是新布局（「模组」面板内容 = 纵向堆叠：原版舱 + 各独立槽位），
                // 也可能是 0.9.1048 及以前的单网格；DiscoverModuleZone 两种都能认。没有模组面板（0.9.1046 及以前）就补建。
                DiscoverModuleZone(row);
                if (_moduleBay == null)
                {
                    // 旧档（0.9.1046 及以前）窗口没有模组面板：补一个原版同形的模组舱面板（下面 ApplyModuleSlots 会换成新布局）
                    _moduleBay = new GameGridInventory(ModuleBayShape0, ModuleZoneWidth);
                    SetupModuleGrid(_moduleBay, BaseBayTypes, "module");
                    try { row.Add(MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_module", "Module"), _moduleBay, "module")); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：旧档补建模组舱失败 " + e.Message); }
                }
                ApplySeedSlots();     // 读档后按改造进度重新显示/隐藏槽
                ApplyOutputShape();   // 读档后按改造进度重设输出列（SetShape 非破坏）
                ApplyModuleSlots();   // 旧布局迁移成独立槽位；按电子元件进度同步各槽位
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：接管窗口失败 " + e.Message); }
        }

        private static PixelElement PanelContent(MachineryPanelRow row, string role)
        {
            var panel = row != null ? row.GetPanel(role) : null;
            if (panel == null) return null;
            var intake = panel.content as MachineryIntake;
            return intake != null ? intake.content : panel.content;
        }

        /// <summary>
        /// 盘查开始前把水培窗口里**种子槽之外**的违禁/赃物挪进后仓，让原版扫描列表能扫到它们
        /// （见 InspectionHookPatch 的说明）。
        ///
        /// ⚠ 口径（2026-11-25 owner 拍板「撤了」后定稿）：**盘查本体完全按原版走，我们不跳过
        ///   任何东西，种子槽照搜** —— 原先那条 `HydroInspectionGuard`「整棵跳过纸条机器」的口径
        ///   比原版宽（原版 `RecursiveInspect` 会遍历机器子节点，`ContrabandHelper.cs:355-374`
        ///   的 `FindChildrenType`），已撤销。本方法只负责两条**安全网**：
        ///     ① 种子/苗**不挪**：位于种子槽子树里的东西一件都不搬（挪走等于毁苗，槽位归属也不该被改）；
        ///     ② 挪走的每件都记下**原容器**，收尾按原位放回，放不回去就退回玩家物品栏
        ///        （见 `OnInspectionEnd` 的收尾闸门 `RescueFromBack`）。
        ///   槽里的东西会不会被原版查到，取决于原版扫不扫得到档案箱 —— 我们不做任何豁免。
        ///
        /// ⚠ 2026-11-24 修复（owner：「懒惰的搜查员被我幸运顶过去后，种子输入里进度为 0 的种子
        ///   会转移到作物输出」）：旧实现按「不在生长中（没有 `GROWING_TAG`）」筛选 ——
        ///   刚种下、还没过夜的种子进度是 0、也**没有** `GROWING_TAG`，于是被当成可搬的散件
        ///   挪进后仓；盘查结束 `OnInspectionEnd` 又统一塞回产出斗 → 种子从种子槽跑进作物输出。
        ///   种子槽是**种植槽**，里面的东西无论进度多少都不允许被我们搬走 ——
        ///   现在按「是否位于种子槽子树」排除（安全网①），并且每个搬走的物件都记下原容器（安全网②）。
        ///   种子槽之外的东西（产出斗里的收成、产出斗里容器内的违禁品…）照旧交给原版盘查。
        /// </summary>
        internal static void OnInspectionStart()
        {
            if (!Active) return;
            try
            {
                EnsureWindow();
                if (_manual == null) return;
                var entry = EmporiumEntry.Instance;
                var back = entry != null ? entry.backInvinvElement : null;
                if (back == null) return;

                var all = GraphUtils.FindAllChildrenType<GameItem>(_manual);
                if (all == null || all.Count == 0) return;
                var snapshot = new System.Collections.Generic.List<GameItem>(all);

                _movedForInspection.Clear();
                int moved = 0, kept = 0;
                foreach (var it in snapshot)
                {
                    if (it == null) continue;
                    // 种子槽（含槽内容器里的东西）永远不搬 —— 盘查不允许改槽位归属。
                    if (IsInSeedSlot(it)) continue;
                    GameInventory origin = null;
                    try { origin = it.parentInventory; } catch { }
                    if (origin == null) continue;
                    bool growing = false;
                    try { growing = it.IsTag("GROWING_TAG"); } catch { }
                    if (growing) continue;
                    bool flaggable = false;
                    try { flaggable = ContrabandHelper.IsFlaggableItem(it); } catch { }
                    if (!flaggable) continue;
                    bool ok = false;
                    try { ok = GraphUtils.TryAcceptAll(back, it) == 0; } catch { ok = false; }
                    if (ok)
                    {
                        moved++;
                        // 每一件被搬走的都要有回程记录；以前只记前 60 件，多出来的会永远留在后仓。
                        _movedForInspection.Add(new InspectionMove { item = it, origin = origin });
                        continue;
                    }
                    kept++;
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：盘查联动没能把 " + it.identifier + " 挪进后仓（后仓满了？）");
                }
                if (moved > 0)
                {
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：盘查联动异常 " + e.Message); }
        }

        /// <summary>
        /// 修复旧存档：产出斗里那些**没带 IS_OWNED_TAG** 的产物补上拥有标记。
        ///
        /// 玩家「君可贱」视频 + 「盖欧露易丝」反馈：产物拖不出来 / 拖出来变空气。
        /// 原因是原版收获管线造的产物不带拥有标记，而拖进玩家容器要过
        /// `GameSlotInventory.MayHaveValidInventorySlot` → `GeneralHelper.MayOwnershipAcceptItem`
        /// （GameSlotInventory.cs:366）：**非拥有物品进不了玩家自己的容器**，拖拽会被弹回；
        /// 侥幸落在非拥有区（柜台等）则会被「野物品」清理掉。
        /// 0.9.608 起新收获会打标记；这里负责把**旧档里已经躺着的**那批也补上。
        /// </summary>
        internal static void RepairProduceOwnership(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureWindow();
                if (_output == null) return;
                var kids = GraphUtils.FindAllChildrenType<GameItem>(_output);
                if (kids == null || kids.Count == 0) return;
                int fixedN = 0;
                foreach (var it in kids)
                {
                    if (it == null) continue;
                    bool owned = false;
                    try { owned = GeneralHelper.IsItemOwned(it); } catch { }
                    if (owned) continue;
                    try { GeneralHelper.SetItemOwned(it, true); fixedN++; } catch { }
                }
                if (fixedN > 0)
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：修复 " + fixedN
                                     + " 件产出的归属（旧档产物没带拥有标记 → 拖出去会被销毁、也不能合成）（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：修复产出归属失败 " + e.Message); }
        }

        /// <summary>盘查前被我们挪进后仓的物件 → 它**原来的容器**（盘查结束后按原位放回）。</summary>
        private sealed class InspectionMove
        {
            internal GameItem item;
            internal GameInventory origin;
        }

        private static readonly System.Collections.Generic.List<InspectionMove> _movedForInspection =
            new System.Collections.Generic.List<InspectionMove>();

        /// <summary>这件东西是不是在某个种子槽子树里（直接躺在槽里、或槽内容器里的东西）——盘查绝不允许碰。</summary>
        private static bool IsInSeedSlot(GameItem item)
        {
            try
            {
                if (item == null || _slots == null) return false;
                GameInventory inv = null;
                try { inv = item.parentInventory; } catch { }
                int guard = 0;
                while (inv != null && guard++ < 32)
                {
                    for (int i = 0; i < _slots.Length; i++)
                    {
                        if (_slots[i] != null && ReferenceEquals(inv, _slots[i])) return true;
                    }
                    GameItem owner = null;
                    try { owner = inv.GetParentItem(); } catch { }
                    if (owner == null) break;
                    inv = owner.parentInventory;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 盘查结束：把挪走的物件放回**它原来所在的容器**（现在只会是产出斗）；被没收/被拿走的不动。
        /// ⚠ 绝不能像旧版那样「统一塞回产出斗」——种子一旦被误搬，就会这样落进作物输出。
        ///
        /// 口径（2026-11-25）：**盘查本体按原版走、我们不跳过任何东西**（见 `OnInspectionStart`）；
        /// 这里只做安全网②：逐件按**原容器**放回，放不回去就兜底退回玩家物品栏，
        /// **绝不允许留在后仓**（否则「一键全卖」会把它一起卖掉）。
        /// </summary>
        internal static void OnInspectionEnd()
        {
            if (!Active || _movedForInspection.Count == 0) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                var back = entry != null ? entry.backInvinvElement : null;
                EnsureWindow();
                int restored = 0, fell = 0, seized = 0, stuck = 0, idx = 0;

                // ⚠ 2026-11-25 巡查组整改（两处，必须）：
                //   ① **逐件独立 try/catch**。旧版整个 foreach 套在同一个 try 里 —— 任何一件抛异常
                //      都会中断整轮，剩下的物件全留在后仓；而「一键全卖」会把后仓的东西一起卖掉
                //      （玩家丢种子/作物）。现在一件失败不影响其它件。
                //   ② 每件走完任何路径都要过「收尾闸门」`RescueFromBack`：失败件兜底退回玩家物品栏，
                //      **绝不允许留在后仓**。
                foreach (var mv in _movedForInspection)
                {
                    idx++;
                    var it = mv != null ? mv.item : null;

                    try
                    {
                        if (it == null) continue;
                        bool stillInBack = false;
                        try { stillInBack = back != null && ReferenceEquals(it.parentInventory, back); } catch { }
                        if (!stillInBack) { seized++; continue; }   // 被没收 / 被拿走的，不碰

                        bool placed = false;
                        var target = mv.origin;
                        if (target != null)
                        {
                            bool isOutput = ReferenceEquals(target, _output);
                            if (isOutput)
                            {
                                // 产出斗平时禁止放入（只出不进），放回时要临时放开。
                                // ⚠ 巡查组整改：**存下原委托**、finally 里原样还原 —— 不要硬编码 false，
                                //   那个字段可能是原版 / 别的 mod 设的（照 WaterVending.cs:247-254 的写法）。
                                var saved = target.mayInventoryAddItemFunc;
                                try
                                {
                                    target.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                                    placed = GraphUtils.TryAcceptAll(target, it) == 0;
                                }
                                catch (Exception e)
                                {
                                    Debug.LogError(Plugin.LogTag + " 水管水培：盘查放回产出斗异常（第 " + idx
                                                   + " 件 " + it.identifier + "）：" + e);
                                }
                                finally
                                {
                                    try { target.mayInventoryAddItemFunc = saved; } catch { }
                                }
                            }
                            else
                            {
                                placed = GraphUtils.TryAcceptAll(target, it) == 0;
                            }
                        }
                        if (placed) { restored++; continue; }
                    }
                    catch (Exception e)
                    {
                        // 这一件自己炸了：别的件照跑（①），这件也必须先从后仓里弄出来（②）。
                        Debug.LogError(Plugin.LogTag + " 水管水培：盘查放回第 " + idx + " 件异常"
                                       + (it != null ? "（" + it.identifier + "）" : "") + "：" + e);
                    }

                    // ② 收尾闸门：不管上面走哪条路失败，这件都不许留在后仓。
                    bool inBack = false;
                    try { inBack = it != null && back != null && ReferenceEquals(it.parentInventory, back); } catch { }
                    if (!inBack) continue;

                    if (RescueFromBack(it, back))
                    {
                        fell++;
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：盘查第 " + idx + " 件没放回原位，已兜底退回物品栏（"
                                  + (it != null ? it.identifier : "?") + "）");
                    }
                    else
                    {
                        stuck++;
                        Debug.LogError(Plugin.LogTag + " 水管水培：盘查放回第 " + idx + " 件仍留在后仓（"
                                       + (it != null ? it.identifier : "?")
                                       + "）——物品栏也塞不下，请手动挪走后再点一键全卖");
                    }
                }

                _movedForInspection.Clear();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：盘查结束 → 放回原位 " + restored
                          + " 件，兜底退回物品栏 " + fell + " 件，没动（被没收/被拿） " + seized + " 件"
                          + (stuck > 0 ? "，⚠ 仍卡在后仓 " + stuck + " 件" : ""));
            }
            catch (Exception e) { Debug.LogError(Plugin.LogTag + " 水管水培：盘查收尾异常 " + e); }
        }

        /// <summary>
        /// 兜底：把一件东西从后仓退回**玩家物品栏**（巡查组口径：失败件绝不允许留在后仓，
        /// 否则「一键全卖」会把它一起卖掉）。返回 true = 已经不在后仓了。
        /// </summary>
        private static bool RescueFromBack(GameItem it, GameInventory back)
        {
            if (it == null || back == null) return true;
            try
            {
                try { ModHelper.MoveItemToInventory(it); } catch { }
                return !ReferenceEquals(it.parentInventory, back);
            }
            catch { return false; }
        }

        /// <summary>确保「说明书 + 窗口」就位：拿不到就现造，并塞进主储藏区。</summary>
        /// <summary>
        /// 「清空」按钮：把两个种子槽里的东西全部拿出去（能进物品栏就还给你，实在放不下才销毁）。
        ///
        /// 玩家 2026-11-11（dakesdealer）：「怎么把多年生的植物去掉？希望能在水培界面加一个按键强制清除所有种子」。
        /// 多年生作物收完会自动进下一轮、槽位一直占着，所以必须给一个强制出口。
        /// </summary>
        internal static void ClearAllSlots()
        {
            if (!Active) return;
            try
            {
                EnsureWindow();
                RefreshRefs();
                int moved = 0, destroyed = 0;
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots != null && i < _slots.Length ? _slots[i] : null;
                    var it = slot != null ? slot.childItem : null;
                    if (it == null) continue;
                    try { it.mayInventoryRemoveItemFunc = (GameItem _a, GameInventory _b) => true; } catch { }
                    try { ModHelper.MoveItemToInventory(it); } catch { }
                    if (it.parentInventory != null) { moved++; continue; }
                    try { it.Destroy(); destroyed++; } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：清空水培槽 —— 还回物品栏 " + moved + " 件，销毁 " + destroyed + " 件");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：清空水培槽失败 " + e.Message); }
        }

        /// <summary>
        /// 只「接管存档里已有的那张纸条」，**一张都不新建**。
        /// 给清理/巡检这类周期性代码用（CleanupDummyItems 等）：EnsureWindow 的语义是
        /// 「拿不到就现造」，放在周期逻辑里就是老存档不断长纸条 → 越玩越卡 → 闪退。
        /// </summary>
        private static float _lastPassiveTry = -999f;

        private static bool EnsureWindowIfExists()
        {
            if (!Active) return false;
            try { if (_window != null && _window.rectTransform != null) { EnsureParentedWindow(); return true; } }
            catch { }
            // 冷却：调用方（如 PixelWindow.SetTitle 的 Prefix）是热路径，
            // 一旦找不到纸条就会走一遍「扫档案箱 + 扫全部物品」的完整查找，
            // 每帧都扫同样是卡顿源。5 秒内只试一次。
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now - _lastPassiveTry < 5f) return false;
                _lastPassiveTry = now;
            }
            catch { }
            try
            {
                var item = FindExistingManual();
                if (item == null || item.contentWindow == null) return false;
                _manual = item;
                Adopt(item.contentWindow);
                EnsureParentedWindow();
                return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：接管已有窗口失败 " + e.Message); }
            return false;
        }

        private static object _lastStation;
        private static object _lastStore;

        /// <summary>
        /// 「换存档」检测：`StoreStation` / `PlayerStore` 都是**每个存档新建的**，
        /// 实例 id 变了就一定是新开档或读了另一个档（同一个进程内）。
        ///
        /// 玩家「豹」「凤凡」2026-11-17：纸条只有**这次启动游戏后的第一个档**会出现，
        /// 再开一个新档就没有了。根因是 `_spawnCount` 这类静态闸门跨存档残留，
        /// 而复位依赖的调用（开档钩子 / per-save 标记）都可能踩不到点。
        /// 这里直接在每次进 EnsureWindow / Tick 时对比实例 id —— 不依赖任何钩子时机。
        /// </summary>
        private static void DetectSaveChange()
        {
            try
            {
                // ⚠ 这两个类型不是 MonoBehaviour（没有 GetInstanceID），用引用身份比：
                //   每个存档的 StoreStation / PlayerStore 都是新对象，引用变了就是换了存档。
                var st = StoreStation.Instance;
                var ps = PlayerStore.Instance;
                if (st == null || ps == null) return;
                if (ReferenceEquals(st, _lastStation) && ReferenceEquals(ps, _lastStore)) return;
                bool first = _lastStation == null && _lastStore == null;
                _lastStation = st;
                _lastStore = ps;
                if (first) return;      // 本次进程第一次进店，不需要「重置」日志
                ResetSession("换存档（StoreStation/PlayerStore 实例变了）");
            }
            catch { }
        }

        /// <summary>把与「这一局」绑定的静态状态全部清干净，让新存档从零开始。</summary>
        private static void ResetSession(string reason)
        {
            _spawnCount = 0;
            _lastPassiveTry = -999f;
            _window = null;
            _output = null;
            _moduleBay = null;
            _moduleZoneStack = null;
            _moduleZoneRoot = null;
            try { for (int i = 0; i < MaxModuleSlots; i++) { _moduleSlots[i] = null; _moduleSlotBoxes[i] = null; } } catch { }
            _manual = null;
            // ⚠ 审计 MEDIUM-1：不清 `_factoryLast` —— 它由工厂在每次读档时**覆盖**成当前存档那张纸条；
            //   清掉它会让「纸条被玩家塞进扫不到的容器」时 FindExistingManual 扑空、再造一张。
            //   跨存档的陈旧引用由 FindExistingManual 里的 `parentInventory != null` 校验兜住。
            _nativeSave = false;
            _restored = false;
            _warnedNoSlots = false;
            _loggedNonSeed = false;
            _loggedKeepHopper = false;
            try { for (int i = 0; i < _slots.Length; i++) _slots[i] = null; } catch { }
            // ⚠ 2026-12-14 深审 P2：`_tabletHooked`（HashSet<GameItem>）持有的是**旧存档里**那些
            //   营养片/瓶的实例引用，读档后不会自己清空 ⇒ 每次换档只增不减（死引用内存泄漏，
            //   也让「已挂过委托」的判断对着死对象放行）。委托本身是静态单例（_tabletCan/_tabletOn），
            //   清集合不影响已经挂在物品上的那一份；新档物品是新实例，会重新走一遍 Attach。
            try { _tabletHooked.Clear(); } catch { }
            // ⚠ 2026-12-14 深审 P2：`_waterSlot` 同理 —— 换档后到工厂重建之前，
            //   `RefillWaterForVanillaChecks`/`OurWaterSlot` 还指着旧档水槽，当夜换水可能灌进死槽、
            //   水质判定读到旧水。清掉后由 BuildWindow 无条件重赋（:2446 一带）。
            try { _waterSlot = null; } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 水管水培：新存档会话 → 纸条闸门与窗口引用已复位（" + reason + "）");
        }

        private static void EnsureWindow()
        {
            if (!Active) return;
            DetectSaveChange();
            // 新存档（存档内没有这个标记）→ 无条件复位纸条闸门，不受调用时机影响
            try
            {
                if (!ModData.GetBool(NoteSessionKey, false))
                {
                    ModData.SetBool(NoteSessionKey, true);
                    _spawnCount = 0;
                    _lastPassiveTry = -999f;
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：新存档 → 纸条闸门强制复位（不依赖开档钩子的时机）");
                }
            }
            catch { }
            MigrateLegacySeedUpgrades();   // 老版「总加槽」键 → 金属锭轨道（幂等，只迁一次）
            MigrateSeedIngotUnits();       // 0.9.1063：「2 锭一级」→「每锭 +1」（版本键保证只迁一次）
            try
            {
                bool alive = false;
                try { alive = _window != null && _window.rectTransform != null; } catch { alive = false; }
                if (alive) { EnsureParentedWindow(); return; }

                _window = null;
                for (int i = 0; i < _slots.Length; i++) _slots[i] = null;
                _output = null;
                _moduleBay = null;
                _moduleZoneStack = null;
                _moduleZoneRoot = null;
                for (int i = 0; i < MaxModuleSlots; i++) { _moduleSlots[i] = null; _moduleSlotBoxes[i] = null; }
                _manual = null;
                _restored = false;

                // 先找存档里已有的那张纸条 —— 读档时游戏已经把档案箱里的它整个还原出来
                //（含窗口里的种子/产出），**绝对不能**再造一张新的：新的是空的，
                // 玩家看到的就是「读档后种子没了」。
                GameItem item = FindExistingManual();
                bool existed = item != null;
                _nativeSave = existed;
                // 玩家反馈（2026-11-11，汐汐月）：读档一次档案箱里就多一张纸条。
                // 原因是存档刚还原时档案箱（dossier）可能还没就绪，FindExistingManual 扑空 →
                // 我们又造一张新的。所以：档案箱没就绪就先不造，等下次（开门/读档稍后/Tick）再来。
                if (!existed)
                {
                    // owner 2026-11-20：「改成开局就发，别的发的时机不发了删掉」。
                    //
                    // 原来的闸门是「水管没解锁就不发纸条」（2026-11-14 为了防「没升级水管也能靠纸条直接种」）。
                    // 代价是玩家丢了纸条之后就永久卡在「有种子、没水培」——0.9.650~0.9.654 纸条放在谈判柜台上
                    // 会被当货卖掉，那些人升级到新版以后就再也拿不到纸条了（Steam 评论 1805795439：
                    // 「水培之前没有水管也能种，现在我的水培不长了（我没开水管）」）。
                    //
                    // 新口径：**本存档只发一次**（`dsp_hydro_manual_issued`）。
                    //   · 开局 `EnsureSlotsAtStart()` 第一次就发；
                    //   · 那次如果主物品栏还没就绪、没造出来，后面任意一次 `EnsureWindow` 会接着补 ——
                    //     这仍属于「开局那一次发放」，**不是**「等水管解锁再发」；
                    //   · 发出去（或本存档本来就有）之后标记落下，永不重发；玩家自己卖掉/弄丢也不补。
                    // 开门 / 读档 / 每日 Tick 这些周期性调用一律只「认领」已存在的那张，不看水管解没解锁。
                    // ⚠ 认领必须保留：窗口挂在纸条身上，不认领的话读档后水培界面就没了。
                    if (IssuedEver())
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：本存档已经发过说明书，不再新建（只认领已存在的）");
                        return;
                    }
                    // 兜底闸：本次会话已经造过 SpawnCap 张就再也不造了。
                    // 老存档里如果档案箱一直没法被 FindExistingManual 认出来，这里会
                    // 一次开门造一张，攒到几十张之后界面越来越卡、最后闪退。
                    if (_spawnCount >= SpawnCap)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：本次会话已尝试建过 " + _spawnCount
                            + " 张说明书，仍找不到存档里那张 —— 这局不再新建（下次读档/新开档再试一次）");
                        return;
                    }
                    try
                    {
                        var entryNow = EmporiumEntry.Instance;
                        if (entryNow == null || entryNow.invElement == null)
                        {
                            return;
                        }
                    }
                    catch { return; }

                    TryRegisterManual();
                    _spawnCount++;
                    MarkIssued("新建");
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：本次会话新建说明书（第 " + _spawnCount + " / " + SpawnCap + " 张）");
                    try { item = DirectoryMaster.Item(ManualId); } catch { }
                }
                else
                {
                    // 这个存档里本来就有一张 → 记成「已发」，之后弄丢了也不补（owner 要的口径）。
                    MarkIssued("存档里已有");
                }
                PixelWindow carried = null;
                try { carried = item != null ? item.contentWindow : null; } catch { carried = null; }
                bool carriedAlive = false;
                try { carriedAlive = carried != null && carried.rectTransform != null; } catch { carriedAlive = false; }

                if (carriedAlive)
                {
                    _manual = item;
                    Adopt(carried);
                    EnsureParentedWindow();
                    EnsureInStorage(item);
                }
                else
                {
                    // 物品在、但身上没有可用窗口（读档时工厂还没注册等极端情况）。
                    // ⚠ 必须把新窗口**挂回物品**：以前这里只 BuildWindow + 父到 overlay，
                    //   每次开门都会再造一个挂在界面上的孤儿窗口 —— 越攒越多、越来越卡、最后闪退
                    //   （玩家反馈 2026-11-11「更新后老存档打开会越来越卡，直到卡闪退」）。
                    if (item != null) _manual = item;   // 先认领纸条：BuildWindow 里的模组分区形状要读它的模组舱阶段
                    var w = BuildWindow();
                    if (item != null)
                    {
                        try { item.SetContentWindow(w); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口挂回说明书失败 " + e.Message); }
                        _manual = item;
                        // ⚠ 2026-11-17（玩家「兲神下饭」日志）：这张窗口是**我们现造的**、里面是空的，
                        //   存档里的槽/产出并没有被还原进来。以前这里写 `_nativeSave = true`，
                        //   于是 `RestoreState()` 直接跳过 mod data 回填 →
                        //   日志里就是「原生存档已还原（槽 空，产出 0 件），跳过 mod data 回填」，
                        //   玩家收获到产出斗的东西读档后全没了（=「收获后种子/收成都消失了」）。
                        //   现造窗口必须按「非原生存档」处理，让回填把 mod data 里的槽和产出补回来。
                        _nativeSave = false;
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：现造的窗口是空的 → 按非原生存档处理，稍后用 mod data 回填槽与产出");
                        // ⚠ 2026-11-18（owner：「开局时没给水管水培指南」）：
                        //   这条分支以前只重建窗口、**没把纸条塞进储藏区**（另一条分支调了
                        //   `EnsureInStorage`）。于是这张纸条一直悬空（parentInventory 为空），
                        //   玩家看不到指南。这里补上，和另一条分支保持一致。
                        EnsureInStorage(item);
                    }
                    EnsureParentedWindow();
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：说明书上没有可用窗口，自建一个并挂回物品（下次直接沿用）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：准备水培窗口失败 " + e.Message); }
        }

        /// <summary>在主储藏区（以及名下物品、老档的档案箱）里找那张已经存在的说明书。</summary>
        private static GameItem FindExistingManual()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return null;
                var hits = new System.Collections.Generic.List<GameItem>();
                // 主储藏区（backInvinvElement）优先扫 —— owner 2026-11-19 定稿：纸条不再放档案箱。
                var backInv = entry.backInvinvElement;
                if (backInv != null)
                {
                    var found = GraphUtils.FindAllChildrenType<GameItem>(backInv, it => IsManual(it));
                    if (found != null) hits.AddRange(found);
                }
                // 老存档（≤0.9.649）的纸条还在档案箱里，继续扫它兜底（不迁移、只认领）。
                var dossier = entry.dossier;
                if (dossier != null)
                {
                    var found = GraphUtils.FindAllChildrenType<GameItem>(dossier, it => IsManual(it));
                    if (found != null) hits.AddRange(found);
                }
                if (hits.Count == 0)
                {
                    foreach (var list in new[] { entry.GetAllItems(),
                                                 entry.GetAllOwnedItems(isBurglary: false, includeAfterhour: true) })
                    {
                        if (list == null) continue;
                        foreach (var it in list) if (IsManual(it)) hits.Add(it);
                    }
                }
                // 工厂还原出来的那张也进候选：它可能被玩家塞进了我们扫不到的容器
                //（装饰柜/背景板之类），但对象还在内存里，读到它就等于读到存档里那张。
                try
                {
                    // 只在它「还在某个容器/槽里」且「窗口对象还活着」时才认：
                    //   跨存档残留的陈旧纸条 parentInventory 仍指向旧档容器（非空），
                    //   但它的窗口 GameObject 已被场景卸载销毁（handler==null）→ 据此排除，
                    //   否则会被当成「本档已有的纸条」（existed=true）→ 新档不再发纸条。
                    bool inWorld = false;
                    try
                    {
                        if (_factoryLast != null && _factoryLast.parentInventory != null)
                        {
                            var cw = _factoryLast.contentWindow;
                            inWorld = cw != null && cw.handler != null && cw.handler.gameObject != null;
                        }
                    }
                    catch { inWorld = false; }
                    if (inWorld && IsManual(_factoryLast) && !hits.Contains(_factoryLast))
                        hits.Add(_factoryLast);
                }
                catch { }

                GameItem keep = null;
                // ① 优先留「正挂着我们当前这个窗口」的那张 —— 只有它的槽位会被每天结算，
                //    留错的话玩家会看到两张纸条：一张能用、一张种子放进去卡住不动。
                if (_window != null)
                {
                    foreach (var it in hits)
                    {
                        if (it == null || it.contentWindow == null) continue;
                        if (ReferenceEquals(it.contentWindow, _window)) { keep = it; break; }
                    }
                }
                // ② 否则留「内容最多 / 带窗口」的那张（窗口对象后面会被 Adopt 接管）
                if (keep == null)
                {
                    int best = -1;
                    foreach (var it in hits)
                    {
                        if (it == null) continue;
                        int n = 0;
                        try { var kids = GraphUtils.FindAllChildrenType<GameItem>(it); n = kids != null ? kids.Count : 0; } catch { }
                        if (it.contentWindow != null) n += 1000;   // 带窗口的优先
                        if (n > best) { best = n; keep = it; }
                    }
                }
                if (keep == null && hits.Count > 0) keep = hits[0];

                // 去重：多出来的同 id 纸条先把它窗口里的东西搬进 live 窗口，再销毁。
                // 玩家反馈（2026-11-11）：「移动文档的时候最后会变成两个，一个打开水龙头、
                // 一个打开一个像水龙头的窗口，种子放进去会卡住，种不了」—— 那张「像水龙头」的
                // 就是被丢弃的旧窗口，它的槽位不参与结算，所以种子永远不动。
                if (hits.Count > 1)
                {
                    int removed = 0;
                    foreach (var it in hits)
                    {
                        if (it == null || ReferenceEquals(it, keep)) continue;
                        try
                        {
                            var cw = it.contentWindow;
                            if (cw != null && !ReferenceEquals(cw, _window)) SalvageFrom(cw, "重复纸条");
                        }
                        catch { }
                        try { it.Destroy(); removed++; } catch { }
                    }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：清掉重复的纸条 " + removed + " 张（内容已搬回主纸条）");
                }
                return keep;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：找说明书失败 " + e.Message);
                return null;
            }
        }

        private static bool IsManual(GameItem item)
        {
            if (item == null) return false;
            try { return item.identifier == ManualId; } catch { return false; }
        }

        /// <summary>
        /// 把说明书放进**主物品栏**（`invElement`，幂等：已放置就跳过）。
        ///
        /// ⚠ 2026-11-19（玩家「Creation」：「這模組更新之後我擁有水管水培的檔案全部搞壞無法使用」）：
        ///   以前放后仓（`backInvinvElement`）。后仓是**谈判柜台**：顾客到场时
        ///   `backInvinvElement.childItems.Last()` 会被当成「当前谈判物品」，`SellAllItemFromTable`
        ///   还会把后仓物品全部卖掉销毁 → 纸条会被当待售货卖掉/销毁，水培整条链就废了。
        ///   主物品栏是纯背包（不会被自动卖），又不像档案箱那样会被第三方 mod 换掉，所以改放这里；
        ///   老档留在后仓的纸条这里会自动搬过来。
        /// </summary>
        private static void EnsureInStorage(GameItem item)
        {
            if (item == null) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：主物品栏还没生成，下次再塞");
                    return;
                }
                // 老档把纸条放在后仓（= 谈判柜台，会被当待售货卖掉/销毁）→ 搬到主物品栏。
                var back = entry.backInvinvElement;
                if (back != null && ReferenceEquals(item.parentInventory, back))
                {
                    try { ModHelper.MoveItemToInventory(item); } catch { }
                    if (ReferenceEquals(item.parentInventory, null))
                        DiagSwitch.Warn(Plugin.LogTag + " 水管水培：说明书从后仓搬出失败（暂时悬空）");
                    else
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：说明书已从后仓（谈判柜台）搬到主物品栏");
                    return;
                }
                if (ReferenceEquals(item.parentInventory, null))
                {
                    // ⚠ `TryAcceptAll` 返回「没放进去的数量」，0 = 成功、>0 = 放不下。
                    if (GraphUtils.TryAcceptAll(inv, item) == 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：说明书已放进主物品栏");
                    }
                    else
                    {
                        // 主物品栏放不下（极少见）→ 退回后仓，至少能拿到、能被扫到。
                        try { ModHelper.MoveItemToBackCounter(item); } catch { }
                        if (ReferenceEquals(item.parentInventory, null))
                            DiagSwitch.Warn(Plugin.LogTag + " 水管水培：说明书放不进主物品栏，后仓也放不下（这件纸条暂时悬空）");
                        else
                            DiagSwitch.Warn(Plugin.LogTag + " 水管水培：说明书放不进主物品栏 → 已改放进后仓");
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：放进主物品栏失败 " + e.Message); }
        }

        // 2026-11-29 冗余清查：IsInside() 已删（SaveState/RestoreState 改原生存档后零调用）

        private static void EnsureParentedWindow()
        {
            var w = _window;
            if (w == null) return;
            try
            {
                if (w.handler != null && w.handler.rectTransform != null
                    && w.handler.rectTransform.parent == null)
                {
                    w.handler.SetParent(RenderHandler.current.overlayRoot);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口父节点挂载失败 " + e.Message); }
        }

        /// <summary>这扇窗是不是**我们自己的**（含 0.9.319 及以前挂在龙头上的那种，GameObject 名字是 WindowMarker）。</summary>
        private static bool IsOurWindow(PixelWindow w)
        {
            if (w == null) return false;
            try
            {
                if (ReferenceEquals(w, _window)) return true;
                if (w.handler != null && w.handler.gameObject != null
                    && w.handler.gameObject.name == WindowMarker) return true;
                // ⚠ 2026-11-16：GameObject 名字**不进存档**，读档后重建的窗口名字是空的；
                //   而同一局里可能同时存在「缓存窗口」和「纸条自带窗口」两张。
                //   只认名字的话，纸条自带那张会被当成「别人的窗口」→ 里面的东西被当外来物清掉
                //   （玩家 Creation：「裡面的東西被強制清零，我的香菇都沒了」）。
                //   所以：只要它挂在**我们认识的纸条**身上，就算我们的。
                if (_manual != null && ReferenceEquals(_manual.contentWindow, w)) return true;
                if (_factoryLast != null && ReferenceEquals(_factoryLast.contentWindow, w)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 水龙头上是不是已经挂着**别人**的窗口（例如「更好的水龙头 / Faucet Filter」那个 mod）。
        ///
        /// 玩家反馈（0.9.327，he1989223）：「还是覆盖了水龙头的互动，双击水龙头还是打开的种植界面
        /// （纸条倒是正常能打开这个界面），无法打开更好水龙头的界面了。」
        /// 原因：我们把「双击水龙头 / 右键打开」全接管了。现在只要水龙头上已经有别人的窗口，
        /// 四处接管（双击、右键打开、补「打开」行、OpenContent）**一律让路**，玩家仍可从档案箱的纸条进水培。
        /// </summary>
        /// <summary>给「右键菜单行」用的公开版：这件物品是不是店里那根水龙头（或第三方水龙头 mod 的同名物）。</summary>
        internal static bool IsTapItemPublic(GameItem item) { return IsTapItem(item); }

        private static bool TapTakenByOther(GameItem tap)
        {
            if (tap == null) return false;
            try
            {
                var cw = tap.contentWindow;
                if (cw == null) return false;
                if (IsOurWindow(cw)) return false;

                // ⚠ 只有「真的还能开的」别人的窗口才让路。
                // 那个 mod 被停用/卸载后，挂在龙头上的窗口对象可能变成空壳（rectTransform 没了），
                // 以前这里照样让路 → 玩家双击水龙头什么都不开（或开到那个 mod 的残留界面），
                // 反馈原话：「关了更好的水龙头mod还是让水管水培的水管变为更好的水龙头的」。
                // 死窗口直接摘掉，我们自己接管。
                bool alive = false;
                try { alive = cw.rectTransform != null && cw.handler != null; } catch { alive = false; }
                if (!alive)
                {
                    try
                    {
                        tap.SetContentWindow(null);
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上挂着一个已经失效的别人的窗口，已摘掉并接管水龙头");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：摘掉失效窗口失败 " + e.Message); }
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 这件物品是不是店里那根水龙头（`DirectoryMaster.Item("faucet")` / identifier == "faucet"）。
        /// 我们只**读**它来判定点击，不再往它身上挂任何东西。
        /// </summary>
        private static bool IsTapItem(GameItem item)
        {
            if (item == null) return false;
            try
            {
                var tap = EmporiumEntry.Instance?.faucet;
                if (tap != null && ReferenceEquals(item, tap)) return true;
            }
            catch { }
            // 原版水龙头 = identifier "faucet"；改水龙头的 mod 常见做法是换成自己的 id
            //（例如 faucet_better / tap_hq …），所以这里按名字放宽，并在命中时留一行日志。
            try
            {
                string id = item.identifier;
                if (!string.IsNullOrEmpty(id))
                {
                    if (id == "faucet") return true;
                    if (id.IndexOf("faucet", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        LogOnce("tap-item:" + id, "水管水培：把「" + id + "」当成水龙头（第三方水龙头 mod）");
                        return true;
                    }
                    if (id.StartsWith("tap", StringComparison.OrdinalIgnoreCase))
                    {
                        LogOnce("tap-item:" + id, "水管水培：把「" + id + "」当成水龙头（第三方水龙头 mod）");
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>把水培窗口摆出来（鼠标位置优先，窗口会被父到 overlayRoot 上）。</summary>
        internal static void ShowWindow()
        {
            if (!Active) return;
            EnsureWindow();
            // ⚠ 2026-11-17（玩家 Sombre：「点水龙头打开会变成空白，要点纸条才能变回出来」）：
            //   水龙头走这里（用缓存 `_window`），点纸条走原版 `OpenContentAction`（用它自己的
            //   `contentWindow`）。读档后两者可能不是同一张，于是「点水龙头一片空白、点纸条才有内容」。
            //   打开前一律对齐到**纸条自带那张**（内容永远在它身上），必要时接管。
            try
            {
                var mw = _manual != null ? _manual.contentWindow : null;
                bool mwAlive = false;
                try { mwAlive = mw != null && mw.rectTransform != null; } catch { }
                if (mwAlive && !ReferenceEquals(mw, _window))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：点水龙头时缓存的窗口不是纸条那张 → 改为接管纸条窗口");
                    Adopt(mw);
                    EnsureParentedWindow();
                }
            }
            catch { }
            var w = _window;
            bool alive = false;
            try { alive = w != null && w.rectTransform != null; } catch { alive = false; }
            if (!alive)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 水管水培：窗口还没建好，无法弹出（w=" + (w == null ? "null" : "dead") + "）");
                return;
            }
            try { RefreshRefs(); } catch { }
            ClearSlotHighlights();   // 打开界面这一刻先把红框按掉（拖拽/悬停会重新点亮）
            try
            {
                // 原版窗口都挂在 RenderHandler.current.overlayRoot 下（如 ItemContextHandler.cs:104），
                // 没父节点时 Show 出来的东西不在任何 canvas 上 → 玩家看到「点了没反应」。
                try
                {
                    if (w.handler != null && w.handler.rectTransform != null
                        && w.handler.rectTransform.parent == null)
                    {
                        w.handler.SetParent(RenderHandler.current.overlayRoot);
                    }
                }
                catch { }

                SetTapTitle(w);
                try { w.Show(Input.mousePosition); }
                catch { w.Show(); }
                // 一律居中：开在鼠标位置就会压在水龙头上，压住了就接不了水（玩家反馈）
                try { w.Center(); } catch { }
                try { w.ToFront(); } catch { }
                // 客户需求高亮：对方只在自己的扫描节拍里画它认得的库存；我们的种子网格不在扫描范围，
                // 窗口重新打开时必须主动帮它刷一遍（否则关窗再开边框就没了）。
                RefreshAllDemandHighlights("窗口打开");
                // owner 2026-12-07：水龙头 / 纸条也要能接种子 —— 每次开窗补挂一次落点委托（幂等）
                EnsureDropTargets("窗口打开");
                var pos = w.rectTransform.anchoredPosition;
                var size = w.Size();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：水培窗口 shown=" + w.IsVisible()
                    + " pos=(" + pos.x.ToString("0.00") + "," + pos.y.ToString("0.00") + ")"
                    + " size=" + size.Item1 + "x" + size.Item2 + " 水管=" + TapUnlocked());
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：唤起水培窗口失败 " + e.Message); }
        }

        /// <summary>
        /// 右键菜单的「打开」：玩家反馈双击/左键都开不出来，这里直接接管原版「打开」按钮 ——
        /// 点到的是水管这个物品时，自己把水培窗口 Show 出来（父到 overlayRoot + 跟随鼠标），
        /// 然后按原版习惯收起菜单。
        /// </summary>
        private static AccessTools.FieldRef<ItemContextHandler, RichTextElement> _btnOpen;
        private static AccessTools.FieldRef<ItemContextHandler, GameItem> _curItem;

        [HarmonyPatch(typeof(ItemContextHandler), "TriggerButton")]
        internal static class OpenButtonPatch
        {
            private static bool Prefix(ItemContextHandler __instance, RichTextElement button)
            {
                try
                {
                    // 诊断探针（2026-11-28，纯日志）：右键菜单每次触发按钮都打一条
                    try
                    {
                        var probeItem = _curItem != null ? _curItem(__instance) : null;
                        LogEntry("右键TriggerButton(" + (button != null && button.handler != null ? button.handler.gameObject.name : "?") + ")", probeItem, null);
                    }
                    catch { }
                    if (!Active || __instance == null || button == null) return true;
                    // 用 Harmony 的 FieldRefAccess 委托读字段，避免在 IL 里直接出现 FieldInfo.GetValue
                    // （扫描器会把它记成 reflection-external，12/10 起会被直接拒绝加载）
                    if (_btnOpen == null) _btnOpen = AccessTools.FieldRefAccess<ItemContextHandler, RichTextElement>("buttonOpen");
                    if (_curItem == null) _curItem = AccessTools.FieldRefAccess<ItemContextHandler, GameItem>("currentItem");
                    var openBtn = _btnOpen(__instance);
                    if (openBtn == null || !ReferenceEquals(button, openBtn))
                    {
                        return true;
                    }
                    var item = _curItem(__instance);
                    // 诊断探针（2026-11-28，纯日志）：点到「打开」这一行时打一条（含是不是水龙头、有没有让路）
                    LogEntry("右键「打开」按钮", item, SafeTapTakenByOther(item) ? "让路:已有别人的窗口" : null);
                    if (!IsTapItem(item)) return true;
                    if (TapTakenByOther(item))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，右键「打开」让路");
                        return true;
                    }

                    EnsureWindow();
                    ShowWindow();
                    try { SharedCigarette.ItemContextHandlerReset(__instance); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：右键「打开」接管，已弹出水培窗口（隐形设备）");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：右键打开失败 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>
        /// 双击水管开窗口前的兜底（**Prefix**，不是 Postfix）。
        ///
        /// 真正的坑在这儿：原版 `OpenContentAction`（ItemMouseDoubleClickHandler.cs:177-198）会调
        /// `contentWindow.Show(mousePosition, …)`，而 `PixelWindow.Show(Vector2)` 里第一句就是
        /// `rectTransform.parent.InverseTransformPoint(mousePosition)`（PixelWindow.cs:647）——
        /// **窗口没有父节点就直接空引用抛异常**，方法中断、后面的 Show 全没执行，
        /// 玩家看到的就是「点了水管没反应 / 有时候打不开」。以前这里是 Postfix：
        /// 原版已经抛异常了，Postfix 根本轮不到执行，所以兜底从来没生效过。
        ///
        /// 现在改成 Prefix：先把窗口建好、挂到水管上、并确保它有父节点（overlayRoot），
        /// 然后返回 true 让原版照常打开。
        /// </summary>
        /// <summary>
        /// 双击水龙头 → 打开水培窗口。
        ///
        /// ⚠ 这里必须挂在 `DoubleClickAction`（原版双击的总入口），不能挂在 `OpenContentAction`：
        /// 原版 `ClickAction` 里是 `if (newItem.contentWindow != null) → OpenContentAction(...)`，
        /// 方案 A 之后水龙头**没有** contentWindow 了，那条分支根本不会走，挂在那儿永远不会触发 ——
        /// 这就是玩家反馈「双击水龙头没反应」的原因。
        /// </summary>
        [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), "DoubleClickAction")]
        internal static class DoubleClickTapPatch
        {
            private static bool Prefix(GameItem newItem)
            {
                try
                {
                    // 诊断探针（2026-11-28，纯日志）：一进双击总入口就打一条
                    LogEntry("双击(DoubleClickAction)", newItem, SafeTapTakenByOther(newItem) ? "让路:已有别人的窗口" : null);
                    if (!Active || newItem == null) return true;
                    if (!IsTapItem(newItem)) return true;
                    if (TapTakenByOther(newItem))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，双击让路（用档案箱的纸条开）");
                        return true;
                    }
                    EnsureWindow();
                    ShowWindow();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：双击水龙头 → 打开水培窗口");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：双击拦截失败 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>
        /// 双击纸条（档案箱里的水培纸条）走原版 OpenContentAction —— 也在这打一条探针。
        /// </summary>
        [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), nameof(ItemMouseDoubleClickHandler.OpenContentAction))]
        internal static class OpenContentDiagPatch
        {
            private static void Prefix(GameItem newItem)
            {
                try { LogEntry("双击纸条(OpenContentAction)", newItem, null); } catch { }
            }
        }

        /// <summary>
        /// 诊断探针（2026-11-28）：四个入口一进方法就打一条 —— 入口名、item.identifier、
        /// 是不是纸条/水龙头、当前 storeState、有没有走到让路分支及原因。
        /// 目的：玩家 0.9.787 日志里这些入口全 0 条 ⇒ 要么没调到，要么输入被别的 mod 吃掉。
        /// </summary>
        private static void LogEntry(string entry, GameItem item, string yieldReason)
        {
            try
            {
                if (!Active || !DiagSwitch.Enabled) return;   // 诊断模式关着时探针整段不做
                string id = item != null ? (item.identifier ?? "?") : "null";
                bool isPaper = item != null && !string.IsNullOrEmpty(item.identifier) && item.identifier.Contains("note");
                bool isTap = IsTapItem(item);
                string state = "?";
                try { state = PlayerStore.Instance != null ? PlayerStore.Instance.storeState.ToString() : "noStore"; } catch { }
                DiagSwitch.Log("水培入口探针：" + entry + " item=" + id
                          + " 是纸条=" + isPaper + " 是水龙头=" + isTap + " storeState=" + state
                          + (string.IsNullOrEmpty(yieldReason) ? "" : " 让路原因=" + yieldReason));
            }
            catch { }
        }

        private static bool SafeTapTakenByOther(GameItem item)
        {
            try { return TapTakenByOther(item); } catch { return false; }
        }



        [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), nameof(ItemMouseDoubleClickHandler.OpenContentAction))]
        internal static class OpenContentInterceptPatch
        {
            /// <summary>
            /// 双击水龙头 → 自己把水培窗口弹出来，返回 false 阻止原版（水龙头身上没有我们的窗口了，
            /// 让它自己走只会扑空）。方案 A：窗口挂在**隐形设备**上，水龙头物品完全不碰。
            /// </summary>
            private static bool Prefix(GameItem newItem)
            {
                try
                {
                    if (!Active || newItem == null) return true;
                    if (!IsTapItem(newItem)) return true;
                    if (TapTakenByOther(newItem))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，双击让路（用档案箱的纸条开）");
                        return true;
                    }
                    EnsureWindow();
                    ShowWindow();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：双击水龙头 → 打开水培窗口");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：双击拦截失败 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>
        /// 打开之后就**把窗口挪开**，别盖在水龙头上。
        ///
        /// 玩家反馈：「点了水培？之后水龙头就无法接水了」。原因很直接：原版
        /// `OpenContentAction` 是 `Show(mousePosition)` —— 窗口就开在鼠标位置，
        /// 也就是**正好压在水龙头那一格上**；之后把水瓶拖到水龙头上时，
        /// 鼠标命中的是我们窗口的面板（UI 挡在前面），`ItemMouseDragHandler`
        /// 根本拿不到下面那个 faucet 物品，`WaterHelper` 的接水回调自然不触发。
        ///
        /// 所以：窗口一打开就居中到屏幕中间（离水龙头远一点），关掉后原版照旧。
        /// 玩家仍然可以自己拖动这个窗口。
        /// </summary>
        [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), nameof(ItemMouseDoubleClickHandler.OpenContentAction))]
        internal static class OpenContentRepositionPatch
        {
            private static void Postfix(GameItem newItem)
            {
                try
                {
                    if (!Active || newItem == null) return;
                    if (!IsTapItem(newItem)) return;
                    var w = _window;
                    if (w == null || !ReferenceEquals(newItem.contentWindow, w)) return;
                    if (!w.IsVisible()) return;
                    EnsureParented();
                    w.Center();
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：水培窗口已居中（不压在水龙头上，免得接不了水）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口归位失败 " + e.Message); }
            }
        }

        // 2026-11-29 冗余清查：HookSaveOnChange() 已删（SaveState/RestoreState 改原生存档后零调用）

        /// <summary>窗口标题固定为「水龙头」（本体的 `item_faucet_name`）。</summary>
        private static string TapTitle()
        {
            string title = null;
            try { title = Loc.Item("item_faucet_name", null); } catch { }
            if (string.IsNullOrEmpty(title)) title = "faucet";
            return title;
        }

        private static void SetTapTitle(PixelWindow w)
        {
            if (w == null) return;
            try { w.SetTitle(TapTitle()); } catch { }
        }

        /// <summary>
        /// 标题统一成「水龙头」。
        ///
        /// 玩家反馈：从**档案箱里的纸条**打开时，原版 `OpenContentAction` 会把标题设成
        /// `item.GetDisplayName()` —— 于是同一扇窗，点水龙头叫「水龙头」、点纸条叫「水管水培之秘诀」。
        /// owner 定稿：统一为「水龙头」。
        ///
        /// 所以直接拦 `PixelWindow.SetTitle`：只要是**我们这扇窗**，无论谁来设标题，都改成「水龙头」。
        /// （用 Prefix 改参数，不能在 Postfix 里再调 SetTitle —— 会自己递归自己。）
        /// </summary>
        [HarmonyPatch(typeof(PixelWindow), nameof(PixelWindow.SetTitle))]
        internal static class WindowTitlePatch
        {
            /// <summary>防重入：EnsureWindow 里造窗口也会走 SetTitle，不挡就会自己递归自己。</summary>
            private static bool _inside;

            private static void Prefix(PixelWindow __instance, ref string title)
            {
                if (!Active || __instance == null || _inside) return;

                // ⚠⚠ 2026-12-03 **存档级 P0**（工坊玩家「粉红战车」报「更新把我存档搞崩了」）：
                //   这里**绝对不能**调 `EnsureWindowIfExists()`（以前是 `if (!alive) EnsureWindowIfExists();`）。
                //
                //   `PixelWindow.SetTitle` 是**全场所有窗口创建时**的必经路径（开物品、开机器、工具箱、
                //   界面重建……），**包括读档中途**：
                //
                //     SaveManager.DecodeNodesInternal 逐个创建物品
                //       → ToolboxHelper.CreateToolboxWindow()
                //         → PixelWindow.SetTitle()            ← 走到这里
                //           → 我们 EnsureWindowIfExists()
                //             → FindExistingManual()          (本文件 :2383)
                //               → EmporiumEntry.GetAllItems()  (:2406)  ← 读档中途的嵌套读取
                //                 → 第三方（双页物品栏 CangKu）的 Prefix 会在这里
                //                   嵌套调 SaveManager.DecodeNodes → SaveManager.InitHeap()
                //                   ⇒ **把外层正在用的全局静态字典 SaveManager.itemDict 清空重建**
                //                   ⇒ 外层回来继续放物品时 itemDict[1] 抛 KeyNotFoundException
                //                   ⇒ 主背包 107 件物品全部跳过 = 存档看起来被清空。
                //
                //   所以这条 Prefix 现在**只负责改标题**：窗口引用死了就直接走，
                //   把「重新接管窗口」留给 BeginDay / 开门这些**读档已完成**的安全时机
                //   （`EnsureWindow` 那些调用点都还在）。
                bool alive = false;
                try { alive = _window != null && _window.rectTransform != null; } catch { }
                if (!alive) return;                                   // ← 死窗口：本函数什么都不做
                if (!ReferenceEquals(__instance, _window)) return;    // 不是我们这扇窗

                _inside = true;
                try
                {
                    string t = TapTitle();
                    if (!string.IsNullOrEmpty(t)) title = t;
                }
                catch { }
                finally { _inside = false; }
            }
        }

        /// <summary>把窗口父到 overlayRoot（原版窗口都在这儿，Show(mouse) 依赖父节点做坐标换算）。</summary>
        private static void EnsureParented()
        {
            var w = _window;
            if (w == null) return;
            try
            {
                if (w.handler == null || w.handler.rectTransform == null) return;
                if (w.handler.rectTransform.parent != null) return;
                w.handler.SetParent(RenderHandler.current.overlayRoot);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口父节点修正失败 " + e.Message); }
        }
        /// <summary>
        /// 本质修复：`EmporiumEntry.faucet` 这个属性一旦被赋值（读档、跨天重建、换场景都是走它），
        /// 我们立刻把水培窗口挂到**这个实例**上 —— 不再依赖「每天开门补挂」或 `LoadFaucetUpdate`
        /// 这种时序补丁，物品一存在窗口就在。
        /// </summary>
                        /// <summary>开店时把窗口/隐形设备准备好，并落一次盘（不自动弹，靠双击水龙头唤起）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active)
                    {
                        // 老存档里 0.9.319 之前可能把窗口挂在水龙头上了，没这个特质就摘掉
                        try
                        {
                            var tap = EmporiumEntry.Instance?.faucet;
                            var cw = tap != null ? tap.contentWindow : null;
                            bool ours = cw != null && (ReferenceEquals(cw, _window)
                                || (cw.handler != null && cw.handler.gameObject != null && cw.handler.gameObject.name == WindowMarker));
                            if (ours)
                            {
                                tap.SetContentWindow(null);
                                DiagSwitch.Log(Plugin.LogTag + " 水管水培：没有该特质，已把水管上的旧水培窗口摘掉");
                            }
                        }
                        catch { }
                        return;
                    }
                    EnsureWindow();
                    if (_window != null) { try { _window.Hide(); } catch { } }
                    // ── 每日自检 + 自愈（玩家 linye7058 2026-11-24 报「放了两颗种子五天没反应」）──
                    // 纸条当水培机时，生长完全靠 `note.onCycleEndSlotItemFunc` 被游戏每晚全局扫描调用。
                    // 委托**不进存档**，读档/换场景后可能丢；丢了就没人推生长，界面上又一切正常。
                    // 这里每天开门查一次：回调没了就重绑，并把状态打进日志（下次再有人报，一行就能定位）。
                    if (_manual != null && HydroMachineCode.IsNoteMachine(_manual))
                    {
                        bool hadCallback = _manual.onCycleEndSlotItemFunc != null;
                        if (!hadCallback) RebindNightCallback("开门自检发现回调丢了");
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：每日自检 纸条在=" + (_manual.parentInventory != null)
                                  + " 回调=" + (_manual.onCycleEndSlotItemFunc != null)
                                  + (hadCallback ? "" : "（已重绑）")
                                  + " 解锁水管=" + SafeTapUnlocked()
                                  + " —— 开盘 " + SlotsDump());
                    }
                    else
                    {
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：开店同步失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 槽/产出斗内容的一行摘要。玩家 DeadRus 报「每天早上把放进去的进料斗都吐出来」——
        /// 我们在**每天开门 / 每晚结算**各打一行，就能看出东西到底是哪一步离开槽位的
        /// （是成长收获消耗、还是被存档/别的 mod 搬走）。
        /// </summary>
        private static string SlotsDump()
        {
            try
            {
                var parts = new System.Collections.Generic.List<string>();
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots != null && i < _slots.Length ? _slots[i] : null;
                    parts.Add(slot?.childItem != null ? slot.childItem.identifier : "空");
                }
                return "槽=[" + string.Join(",", parts) + "] 产出斗=" + CountOutput() + " 件";
            }
            catch { return "槽=? "; }
        }

        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.StartInspection))]
        internal static class InspectionHookPatch
        {
            /// <summary>
            /// 玩家反馈（2026-11-11，长春牛霸天）：「那个水管里面种作物的水培好像有点夸张啊。
            /// 治安盘查的时候是保密柜？」
            ///
            /// 核实结果：**是真的**。反编译 `ContrabandHelper.StartInspection`（`:120-165`）只扫
            /// `invElement` / `frontInvinvElement` / `backInvinvElement` / `showcaseElement` /
            /// `hiddenElement`（海报拉开才算）/ `trashInvElement` 这六个容器，
            /// **档案箱（dossier）不在其中**；而我们的水培窗口挂在档案箱里的那张纸条上，
            /// 于是种子、正在长的作物、摘下来的产出全都查不到 —— 比保密柜还稳
            /// （保密柜至少拉海报那一下会被扫）。
            ///
            /// 修法：盘查开演前，把窗口里**不在生长中**的可标记物品（违禁品/赃物，用原版
            /// `ContrabandHelper.IsFlaggableItem` 判定）挪进后仓 —— 后仓是原版扫描列表里的，
            /// 于是照常被发现、照常罚款/没收，我们完全不碰原版的判定与处罚逻辑。
            /// 正在生长的作物留在槽里（挪走等于毁苗）—— 这是我们**唯一的例外**，而且只是「不主动搬」，
            /// **不是替原版做豁免**：盘查本体完全按原版走、种子槽照搜，查不查得到取决于原版
            /// 扫不扫得到档案箱。
            ///
            /// ⚠ 2026-11-25 owner 拍板「撤了」：原先另有一条 `HydroInspectionGuard` 会在盘查时
            ///   **整棵跳过**纸条机器子树 —— 那个口径比原版宽（原版 `RecursiveInspect` 会遍历机器
            ///   子节点，`ContrabandHelper.cs:355-374` 的 `FindChildrenType`），已撤销；
            ///   留档见 `D:\psmod\_notes\audit-log.md` 的 2026-11-25 那条。
            /// </summary>
            private static void Prefix()
            {
                try
                {
                    HydroQuestion.OnInspectionStart();
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：盘查联动失败 " + e.Message);
                }
            }

            /// <summary>
            /// 玩家 Sombre 2026-11-17：「里面堆积了很多东西之后遇到治安盘查，运气救了你没被发现，
            /// 但是里面的东西会自动放到柜台上（种的梦帽菇）」。
            /// 上面的 Prefix 把可标记物品挪进后仓让原版能查到，但盘查结束后没人挪回来。
            /// 这里收尾放回，**完全不碰**原版判定与处罚。
            /// </summary>
            private static void Postfix()
            {
                try { HydroQuestion.OnInspectionEnd(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：盘查收尾失败 " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            /// <summary>结算**之前**：把各槽的种子放进对应机器的进料槽（生长交给游戏随后自己调机器回调）。</summary>
            private static void Prefix()
            {
                try
                {
                    if (!Active) return;
                    // 纸条=机器：生长由游戏随后的全局扫描驱动，这里不再搬种子进机器

                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：入机阶段异常 " + e.Message); }
            }

            /// <summary>结算**之后**：机器产出搬进产出斗、没消耗的种子搬回槽、补按水质扣血。</summary>
            private static void Postfix()
            {
                try
                {
                    Tick();
                    // 结算后打一行摘要：和「开店就绪」那行对照，就能看出东西是哪一步离开槽位的
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：结算失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 清掉「被存档还原回来的旧作物」。
        ///
        /// 玩家反馈（0.9.361）：收获之后隔一天，那颗**已经收过的**种子又出现在槽里、进度还是成熟时的值，
        /// 于是每晚都能再收一次（「无限循环的月读」）。这是因为槽内容由游戏存档里那张纸条的原生窗口数据保存，
        /// 收获后的改动有时没被重新编码，读档就把老状态搬回来了。
        /// 所以收获时记一份墓碑（`dsp_hydro_rip_N = id|进度`）：读档/开门时如果槽里出现**同种且进度完全相同**
        /// 的一颗，就认定是还原回来的那颗，直接销毁；如果同种但进度更小，说明玩家自己重新种了，撤销墓碑。
        /// </summary>
        internal static void SuppressRestoredCrops(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureWindow();
                RefreshRefs();
                int killed = 0;
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots[i];
                    if (slot == null) continue;
                    var seed = slot.childItem as GameItem;
                    if (seed == null) continue;

                    string rip = ModData.Get(RipKey(i), "");
                    if (string.IsNullOrEmpty(rip)) continue;
                    var parts = rip.Split('|');
                    string ripId = parts.Length > 0 ? parts[0] : "";
                    int ripProg = -1;
                    if (parts.Length > 1) { int.TryParse(parts[1], out ripProg); }
                    if (ripProg <= 0 || string.IsNullOrEmpty(ripId)) { ModData.Set(RipKey(i), ""); continue; }

                    int cur = 0;
                    try { cur = seed.GetTagReadonly("GROWING_PROGRESS").GetInt(); } catch { }

                    if (seed.identifier == ripId && cur == ripProg)
                    {
                        try { seed.Destroy(); } catch { }
                        ModData.Set(RipKey(i), "");
                        killed++;
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：槽 " + i + " 的那颗 " + ripId
                                  + "（进度 " + cur + "）是已经收过的旧存档数据，已销毁（" + reason + "）");
                    }
                    else if (seed.identifier == ripId && cur < ripProg)
                    {
                        ModData.Set(RipKey(i), "");       // 玩家重新种的，撤销墓碑
                    }
                }
                if (killed > 0) { try { SaveState(); } catch { } }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：清理还原作物失败 " + e.Message); }
        }

        private static string SeedKey(int i) { return SeedKeyPrefix + i; }
        private static string ProgKey(int i) { return ProgKeyPrefix + i; }
        private static string RipKey(int i) { return RipKeyPrefix + i; }

        /// <summary>
        /// 【已停用】2026-11-17 owner 定稿：「不要冗余」。
        ///
        /// 槽里的种子/进度、输出斗内容由游戏自己保存：纸条（dsp_hydro_manual）挂在主储藏区里，
        /// `EncodeSaveItem(backInvinvElement)` → `SaveManager.EncodeNodes` 会 BFS 整个物品图
        /// （`GameItem.children` 包含 `contentWindow`，GameItem.cs:50），逐物品 `state.Clone()`
        /// 把 GROWING_PROGRESS / PLANT_HEALTH_INT 等标签全部存下来；
        /// `DecodeSaveItem` 读档时经 `DirectoryMaster.Item` 重建回填。
        /// 再往 mod data 写一份 `dsp_hydro_seed_N / dsp_hydro_pg_N / dsp_hydro_out` 是纯冗余，
        /// 而且历史上「收成丢失 / 重复收获 / 种子消失」正是这两份数据互相覆盖造成的。
        ///
        /// 本方法保留为空实现——很多调用点还在（槽位增删回调、收获、升级），但不再写任何东西。
        /// 老存档（0.9.319 及以前）由 `MigrateLegacySave` 一次性迁移。
        /// </summary>
        internal static void SaveState()
        {
            if (!Active) return;
            // ⚠ owner 说「不要冗余」，所以这份数据**不参与正常读档**（见 RestoreState：
            //   只有原生存档什么都没还原时才用它救一次）。这是保险丝，不是第二套真相。
            try
            {
                bool alive = false;
                try { alive = _window != null && _window.rectTransform != null; } catch { }
                if (!alive) return;
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots != null && i < _slots.Length ? _slots[i] : null;
                    var seed = slot != null ? slot.childItem : null;
                    ModData.Set(SeedKey(i), seed != null ? seed.identifier : "");
                    int prog = 0;
                    try { if (seed != null) prog = seed.GetTagReadonly("GROWING_PROGRESS").GetInt(); } catch { }
                    ModData.SetInt(ProgKey(i), prog);
                }
            }
            catch { }
        }

        /// <summary>
        /// 读档后的状态恢复。owner 2026-11-17「不要冗余」之后：只信游戏自己的存档。
        ///   · `_nativeSave == true` → 纸条连窗口一起被原版还原，什么都不做；
        ///   · `_nativeSave == false` → 也**不再**用 mod data 回填（那层冗余已删除）。
        ///     老存档的东西由 `MigrateLegacySave` 一次性搬（带 `dsp_hydro_migrated` 标记）。
        /// </summary>
        internal static void RestoreState()
        {
            if (!Active) return;
            if (_restored) return;
            _restored = true;
            if (_nativeSave)
            {
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：原生存档已还原（槽 "
                          + (_slots[0] != null && _slots[0].childItem != null ? _slots[0].childItem.identifier : "空")
                          + "，产出 " + CountOutput() + " 件），不做任何回填");
                return;
            }
            // ── 保险丝（2026-11-17）────────────────────────────────────────────
            // 玩家「粥好甜」「没事吃点」报「作物会消失」，而原生还原是否成功我们无法直接断言：
            // 只要**这张窗口里一个子物品都没有**，就说明游戏什么都没还原（窗口被重建/被别的 mod
            // 换掉/存档没带上），这时用 mod data 把空槽补回来 —— 这是单向补救：
            //   · 原生还原过的槽**绝不动**（非空就不碰）；
            //   · 只在「整张窗口 0 个子物品」时才走，不会和原生存档打架。
            try
            {
                int total = 0;
                if (_output != null)
                {
                    var kids = GraphUtils.FindAllChildrenType<GameItem>(_output);
                    if (kids != null) total += kids.Count;
                }
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots != null && i < _slots.Length ? _slots[i] : null;
                    if (slot != null && slot.childItem != null) total++;
                }

                // ⚠ 2026-12-03 #109 第二层修（同第一层，#109 工坊反馈）：
                //   上面的 `total` **完全信任 `_slots[]`**。如果 `Adopt()` 没认全槽（第三方改了
                //   网格布局、槽的 role 变了、或者窗口被别的 mod 套了一层），`_slots` 全是 null
                //   ⇒ `total` 恒为 0 ⇒ 明明原生存档好好地还原了种子，我们却判定「什么都没还原」
                //   ⇒ 掉进重建兜底 ⇒ 重建的种子丢掉别的 mod 挂的 `tooltipRichTextFunc` 等委托。
                //
                //   兜底：直接扫**窗口实际内容**（不看 `_slots`）。窗口里只要还有任何一件物品，
                //   就说明原生存档确实带东西回来了，不该重建。
                //   注意 `_window`/`childElement` 在 Adopt 之后才有值，取不到就跳过这层兜底。
                if (total == 0)
                {
                    try
                    {
                        // `PixelWindow.childElement` 是 `PixelElement`（PixelWindow.cs:102），
                        // 而 `GraphUtils.FindAllChildrenType<T>` 要 `GraphNodeStorage`
                        // （GraphUtils.cs:593）。`MachineryPanelRow` 实现了 `GraphNodeStorage`
                        // （MachineryPanelRow.cs:4 / :38 `children => CollectStorage()`），所以走 row。
                        var row2 = _window != null ? _window.childElement as MachineryPanelRow : null;
                        if (row2 != null)
                        {
                            var inWin = GraphUtils.FindAllChildrenType<GameItem>(row2);
                            if (inWin != null && inWin.Count > 0)
                            {
                                total = inWin.Count;
                                DiagSwitch.Log(Plugin.LogTag + " 水管水培：槽没认全（_slots 计 0），"
                                          + "但窗口里实际有 " + total + " 件物品 → 判定原生存档已还原，不重建");
                            }
                        }
                    }
                    catch { }
                }

                if (total > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：窗口里已有 " + total + " 件东西 → 不用保险丝（原生存档已还原）");
                    return;
                }
                int filled = 0;
                for (int i = 0; i < SeedSlotCount(); i++)
                {
                    var slot = _slots != null && i < _slots.Length ? _slots[i] : null;
                    if (slot == null || slot.childItem != null) continue;
                    string id = ModData.Get(SeedKey(i), "");
                    if (string.IsNullOrEmpty(id)) continue;
                    var seed = MakeItem(id);
                    if (seed == null) continue;
                    if (GraphUtils.TryAcceptAll(slot, seed) > 0) { try { seed.Destroy(); } catch { } continue; }
                    int prog = ModData.GetInt(ProgKey(i), 0);
                    try
                    {
                        if (prog > 0)
                        {
                            int required = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed));
                            seed.EnableTag("GROWING_TAG");
                            seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(prog));
                            seed.ModifyTag("REQUIRED_PROGRESS", st => st.Enable().SetInt(required));
                            seed.ModifyTag("PROGRESS_ITEM_TARGET_TAG", st => st.Enable().SetInt(required));
                        }
                    }
                    catch { }
                    filled++;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 水管水培：窗口是空的（原生存档没还原）→ 保险丝从 mod data 补回 "
                                 + filled + " 颗种子");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：保险丝失败 " + e.Message); }
        }

        /// <summary>读档后允许再回填一次（槽位已经有东西就跳过，不会重复）。</summary>
        internal static void ForceRestore(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureWindow();
                _restored = false;
                RestoreState();
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：读档后回填（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：读档回填失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 老存档迁移
        //
        // 0.9.319 及以前的存档里，水培窗口是「挂在原版水龙头物品上」的，槽里的种子只写在
        // mod data（`dsp_hydro_seed_N / dsp_hydro_pg_N / dsp_hydro_out`）里，另外可能残留：
        //   · 0.9.314 的「水培槽」物品 `dsp_hydroponic_rack`
        //   · 早期「隐形设备」物品 `dsp_hydro_device`
        // 0.9.320 起改成「档案箱里的一张纸条（真物品）」，游戏自己存。
        // 于是升级那一刻必须把老玩家的东西搬过来，否则他们的种子/进度/产出就凭空消失了。
        private const string MigratedKey = "dsp_hydro_migrated";

        /// <summary>
        /// 一次性迁移（幂等）：老存档 → 档案箱纸条。
        /// 顺序很重要：先让纸条就位，再把老窗口里的东西搬过来，最后才按 mod data 补空槽。
        /// </summary>
        internal static void MigrateLegacySave(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureWindow();                       // 纸条就位（老档=新建一张，_nativeSave=false）
                if (_window == null) { DiagSwitch.Warn(Plugin.LogTag + " 水管水培：迁移中止，窗口没建起来"); return; }

                if (_nativeSave)
                {
                    // 已经是新档：纸条连同窗口内容由游戏自己还原，什么都不用搬。
                    if (ModData.Get(MigratedKey, "") != "1") ModData.Set(MigratedKey, "1");
                    ForceRestore(reason);
                    return;
                }

                // ⚠ 玩家反馈（0.9.355）：棉花「常驻在种子上、进度卡在成熟前一天、每天都能收一次」。
                // 根因就是这个函数每天开门都会走一遍 —— 老档分支里 `RestoreState()` 会按 mod data
                // 把**空槽**重新填回一颗（进度还是上次落盘的那个），于是「收获→种子被销毁→明天又长出来」，
                // 变成无限收成。迁移只该做一次：已经迁移过的存档，这里只保证窗口在，绝不回填。
                if (ModData.Get(MigratedKey, "") == "1")
                {
                    EnsureWindow();
                    return;
                }

                int seeds = SalvageFromLegacyTap(), outs = 0;
                // 老窗口不一定挂在龙头上（有些版本挂在隐形物品上），再兜一遍
                outs += SalvageFromLegacyItems();

                // mod data 里还留着 0.9.319 的种子/进度/产出 → 只补空槽、空产出斗
                _restored = false;
                RestoreState();

                bool first = ModData.Get(MigratedKey, "") != "1";
                ModData.Set(MigratedKey, "1");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：老存档迁移失败 " + e.Message); }
        }

        /// <summary>把挂在原版水龙头上的**旧**水培窗口里的东西搬进纸条，然后把窗口摘掉。</summary>
        private static int SalvageFromLegacyTap()
        {
            try
            {
                var tap = EmporiumEntry.Instance?.faucet;
                if (tap == null) return 0;
                var cw = tap.contentWindow;
                if (cw == null) return 0;
                if (ReferenceEquals(cw, _window)) return 0;      // 已经是新的（我们自己挂的），不动
                // ⚠ owner 2026-11-11：「是更好的水龙头的冲突问题」。
                //   以前这里只判「不是当前窗口就当旧水培窗口」—— 结果把
                //   **更好的水龙头（Faucet Filter）** 挂在龙头上的窗口当成我们的旧窗口：
                //   ① 把它窗口里的滤芯/模组搬进了产出斗（玩家看到「?」+「淤积的槽位 / 堵塞」）。
                //   ② 还 `SetContentWindow(null)` 把人家整个窗口从龙头上摘掉了。
                //   现在只有确认是**我们自己的窗**（WindowMarker / 当前 _window）才搬、才摘。
                if (!IsOurWindow(cw))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上挂的是别的 mod 的窗口（更好的水龙头？），不搬也不摘");
                    return 0;
                }
                int moved = SalvageFrom(cw, "旧水管窗口");
                try { tap.SetContentWindow(null); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：已把水龙头上挂着的旧水培窗口摘掉（搬走 " + moved + " 件）");
                return moved;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：搬旧水管窗口失败 " + e.Message); return 0; }
        }

        /// <summary>从任意一个旧窗口里把种子/作物搬进纸条（种子优先回种子槽，塞不下就进产出斗）。</summary>
        private static int SalvageFrom(PixelWindow old, string where)
        {
            if (old == null) return 0;
            if (_window == null) EnsureWindow();     // 纸条没就位就先造，否则没地方放
            if (_window == null) return 0;
            int moved = 0;
            try
            {
                var items = GraphUtils.FindAllChildrenType<GameItem>(old);
                if (items == null || items.Count == 0) return 0;
                var todo = new System.Collections.Generic.List<GameItem>(items);
                foreach (var it in todo)
                {
                    if (it == null) continue;
                    bool isSeed = false;
                    try { isSeed = it.IsTag("SEED"); } catch { }
                    bool placed = false;
                    if (isSeed)
                    {
                        for (int i = 0; i < SeedSlotCount() && !placed; i++)
                        {
                            var slot = _slots[i];
                            if (slot == null || slot.childItem != null) continue;
                            // 返回值是「没放进去的数量」：0 = 成功（>0 才是失败，别写反）
                            if (GraphUtils.TryAcceptAll(slot, it) == 0) placed = true;
                        }
                    }
                    if (!placed && _output != null)
                    {
                        // ⚠ 以前这里把「所有非种子物品」都硬塞进产出斗（`mayInventoryAddItemFunc => true`），
                        //   于是旧窗口里的**机器模组**之类也会被塞进去，玩家看到产出斗里躺着一件打不开、
                        //   还带别的机器 tooltip 的「?」物品（2026-11-11 截图）。
                        //   现在非种子先还给玩家的物品栏，只有实在放不下才落到产出斗。
                        try
                        {
                            try { ModHelper.MoveItemToInventory(it); } catch { }
                            if (it.parentInventory == null)
                            {
                                _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                                if (GraphUtils.TryAcceptAll(_output, it) == 0) placed = true;   // 同上：0 = 成功
                            }
                            else placed = true;
                        }
                        finally { try { _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { } }
                    }
                    if (placed) moved++;
                }
                if (moved > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：从" + where + "搬回 " + moved + " 件到秘诀纸条");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：从" + where + "搬东西失败 " + e.Message); }
            return moved;
        }

        /// <summary>旧「水培槽 / 隐形设备」物品里的东西（清理由 CleanupLegacyRack 调用）。</summary>
        private static int SalvageFromLegacyItems()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;
                var victims = new System.Collections.Generic.List<GameItem>();
                CollectVictims(entry.GetAllItems(), victims);
                CollectVictims(entry.GetAllOwnedItems(isBurglary: false, includeAfterhour: true), victims);
                int moved = 0;
                foreach (var it in victims)
                {
                    if (it == null) continue;
                    var cw = it.contentWindow;
                    if (cw == null || ReferenceEquals(cw, _window)) continue;
                    moved += SalvageFrom(cw, "旧「" + (it.identifier ?? "?") + "」");
                }
                return moved;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 作物外溢监控（只打日志，不改行为）：开门时数一遍「玩家物品栏 / 后仓 / 柜台」里的作物。
        /// 按理说这些地方一件作物都不该有（产物只该在产出斗里：开局 10×12、最高 18×20），
        /// 有的话就是又从哪里溢出来了，日志能直接定位是哪一格。
        /// </summary>
        internal static void AuditSpilledCrops(string reason)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int inv = 0, back = 0, front = 0;
                string[] ids = { "nutrifruit", "meal_cap", "dream_cap", "nightmare_cap", "coffee_bean",
                                 "kotton_fiber", "fillerweed", "bloomberry", "hydroreed", "wine_berry" };
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    string id = null;
                    try { id = item.identifier; } catch { continue; }
                    if (string.IsNullOrEmpty(id) || Array.IndexOf(ids, id) < 0) continue;
                    try
                    {
                        var inv2 = item.parentInventory;
                        if (ReferenceEquals(inv2, entry.invElement)) inv++;
                        else if (ReferenceEquals(inv2, entry.backInvinvElement)) back++;
                        else if (ReferenceEquals(inv2, entry.frontInvinvElement)) front++;
                    }
                    catch { }
                }
                if (inv + back + front > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：作物外溢检查（" + reason + "）—— 物品栏 " + inv
                              + " / 后仓 " + back + " / 柜台 " + front + " 件（应该都是 0；产出斗 "
                              + CountOutput() + " 件）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：外溢检查失败 " + e.Message); }
        }

        /// <summary>
        /// 水管被解锁的那一刻（按效果识别，不看特质叫什么名字）。
        ///
        /// 触发源是 `NetworkUpgrade.Unlock()` 里的 `ModHook.FireOnNetworkUpgradeUnlocked(id)`
        /// （NetworkUpgrade.cs:882-895）。三条已知路径都会经过它：
        ///   · 玩家在 Wild 网络里买下升级 —— `WildUIManager.cs:159 networkUpgrade.Unlock()`；
        ///   · 原版特质「管道畅通」—— `StartingPerkContent.cs:102-106`；
        ///   · 任何创意工坊 mod 自己的解锁逻辑（只要它调 `Unlock()` 而不是直接写 `state`）—— 所以第三方特质不需要进白名单。
        /// 所以特质叫 `working_pipes` 还是叫别的什么都无所谓：**水管真解锁了才发纸条**。
        /// </summary>
        internal static void OnNetworkUpgradeUnlocked(string upgradeId)
        {
            try
            {
                if (!Active || string.IsNullOrEmpty(upgradeId)) return;
                if (!upgradeId.Equals("GUTTERFLOW_TAP") && !upgradeId.Equals("RUSTWATER_TAP")) return;

                DiagSwitch.Log(Plugin.LogTag + " 水管水培：水管刚解锁（" + upgradeId + "）—— 按 owner 2026-11-20 的"
                          + "「纸条只在开局发」口径，这里**不再补发说明书**，只记一条日志（本局特质=["
                          + PerkList() + "]）");
                // ⚠ 以前这里会再调 `EnsureSeeds()` + `EnsureSlots()`（2026-11-14 为了「等水管解锁再补发纸条」）。
                //   现在纸条改成开局一次性发放，这条时机不再发任何东西 —— 保留方法体是为了让 Plugin 的订阅不用改。
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：水管解锁回执失败 " + e.Message); }
        }

        /// <summary>
        /// 原版 `StartingPerkContent.HandleNewGamePerk()`（EmporiumEntry.cs:391）的收尾。
        ///
        /// 为什么需要它：我们自己的开档钩子（`ModHook.OnNewGameStarted`）是从
        /// `AddStartingItem()`（EmporiumEntry.cs:389）里发出来的，而原版**给「管道畅通」解锁水管**
        /// 就在 `HandleNewGamePerk()`（StartingPerkContent.cs:102-106）里 —— 比我们晚一步。
        /// 于是开档那一刻 `TapUnlocked()` 一定是 false，只靠「开门」那天再补一次太脆弱
        /// （玩家「酥酥要好好吃饭」报的就是新开局里根本没见到指南）。
        /// 这里等原版把特质内容结算完，立刻补一次种子与纸条：此时水管已经解锁，判据天然满足。
        /// 幂等：`EnsureSeeds` 有「已发过」标记，`EnsureWindow` 会先找存档里那张纸条。
        /// </summary>
        [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerk))]
        internal static class NewGamePerkContentPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    EnsureSeeds();
                    // 这也是「开局」的一次机会：`OnNewGame` 与 `HandleNewGamePerk` 谁先跑取决于游戏内部顺序，
                    // 两边都允许新建 → 谁先到谁把纸条建出来，后到的那次看到 existed=true 只会认领，不会造第二张。
                    EnsureSlotsAtStart("开局特质结算后");
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：开局特质结算后补一次纸条（本局特质=[" + PerkList() + "]）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：开局补纸条失败 " + e.Message); }
            }
        }

        internal static void Tick()
        {
            if (!Active) return;
            DetectSaveChange();
            EnsureWindow();
            try { UnifyWindowRefs(); } catch { }   // 水龙头/纸条两张窗口 → 统一成同一张
            RefreshRefs();
            ClearSlotHighlights();   // 兜底：拖拽里被写死的红框，最迟今晚结算时复位
            WarnIfNoSlots();         // 拿不到种子槽 = 窗口没接管（读档后「不生长」的第一嫌疑）
            // 水质口径（owner 2026-11-11 定稿）：「按当天水龙头真实纯度套原版污染物表扣血」。
            //   · 纯度来源 = `StoreStation.todayRustwaterPurity` / `todayGutterflowPurity`，
            //     每天 `StoreStation.StartDay()`（`:69-70`）重摇一次，和原版水龙头
            //     （`WaterHelper.cs:152-163` 先锈水升级、再沟渠水升级）完全同一个取值顺序；
            //   · 结算发生在 `EndNight`，所以读到的是「当天」那一档；
            //   · 取不到（没解锁任何水龙头升级）时用 `DefaultPurity = 9000`
            //     = 原版 rustwater 默认值，并打 warn，不会静默变成「清水」。
            int purity = TodayPurity();
            for (int i = 0; i < SeedSlotCount(); i++)
            {
                try { TickSlot(i, purity); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：水培位 " + i + " 失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 把 `_slots` / `_output` 重新对到**当前**窗口里的真实格子。
        ///
        /// 为什么必须有：`EnsureWindow()` 只要窗口对象还活着就直接返回，可读档/切场景之后
        /// 游戏会重建窗口里的 `GameSlotInventory` / 产出斗，我们缓存的引用就成了**死对象**。
        /// 死引用会造成一连串怪象（玩家 0.9.361 反馈）：收获把果实送进了没人看的旧产出斗
        /// （「点进水管里空空如也」）、而界面上那颗种子其实没被消耗，于是每晚都能再收一次
        /// （「采撷进入无限循环的月读」）。所以每次结算前都重新取一遍，变了就接管并打日志。
        /// </summary>
        /// <summary>
        /// 把**纸条自带且还活着**的窗口接管过来（幂等）。读档后缓存窗口可能是空的/结构不对，
        /// 而存档把种子/产出还原在纸条自带那张身上 —— 只有接管它，夜里结算才看得到槽里的东西。
        /// 找不到就什么都不做，绝不新建。
        /// </summary>
        private static void AdoptLiveManualWindow(string reason)
        {
            try
            {
                var item = _manual;
                if (item == null) item = FindExistingManual();
                if (item == null) return;
                var w = item.contentWindow;
                bool alive = false;
                try { alive = w != null && w.rectTransform != null; } catch { }
                if (!alive) return;
                if (ReferenceEquals(w, _window)) return;
                _manual = item;
                Adopt(w);
                EnsureParentedWindow();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：接管纸条窗口失败 " + e.Message); }
        }

        /// <summary>
        /// 把「水龙头上的窗口」和「纸条上的窗口」统一成同一张。
        ///
        /// 玩家「逐风者」2026-11-17：「水管水培突然用不了了，水管打开的界面叫水龙头，
        /// 便签打开的叫水培秘籍，俩个界面除了名字是一样的，但是都没法使用。」
        /// —— 这就是**两张窗口并存**：水龙头上挂着一张（标题取水龙头名），纸条身上挂着一张
        /// （标题取纸条名）。`_slots` 只会指到其中一张，另一张的槽不参与结算，看着一样却都点不动。
        ///
        /// 处理口径（保持「水龙头上不挂我们的东西」这条旧约定）：
        ///   · 若水龙头上挂的是**我们自己的**窗口（`DSP_HYDRO_WINDOW` 标记）：
        ///       - 它就是 `_window` → 从水龙头上摘下来，改挂到纸条身上；
        ///       - 不是 `_window` → 先把里面的东西搬进 `_window`（`SalvageFrom`），再摘掉；
        ///   · 别人的窗口（「更好的水龙头」那些）**一律不动**，交给 `TapTakenByOther` 让路。
        /// 幂等：跑一次之后水龙头上就没有我们的窗口了。
        /// </summary>
        private static void UnifyWindowRefs()
        {
            if (!Active || _window == null) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                var tap = entry != null ? entry.faucet : null;
                if (tap == null) return;
                var cw = tap.contentWindow;
                if (cw == null) return;

                bool ours = ReferenceEquals(cw, _window) || IsOursByMarker(cw);
                if (!ours) return;   // 别人的窗口，什么都不做

                if (!ReferenceEquals(cw, _window))
                {
                    try { if (HasItems(cw)) SalvageFrom(cw, "水龙头上的旧窗口"); } catch { }
                }
                try { tap.SetContentWindow(null); } catch { }
                if (_manual != null)
                {
                    try { if (!ReferenceEquals(_manual.contentWindow, _window)) _manual.SetContentWindow(_window); } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：水龙头上挂着一张我们自己的窗口（不是当前这张）→ 已摘掉，"
                          + "统一用纸条那张（种子/产出都在那张上）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：统一窗口失败 " + e.Message); }
        }

        /// <summary>靠 GameObject 名字认「这是我们造的窗口」（读档后名字会丢，所以只用于旧窗口识别）。</summary>
        private static bool IsOursByMarker(PixelWindow w)
        {
            try
            {
                return w != null && w.handler != null && w.handler.gameObject != null
                       && w.handler.gameObject.name == WindowMarker;
            }
            catch { return false; }
        }

        private static void RefreshRefs()
        {
            try
            {
                var w = _window;
                if (w == null || w.childElement == null)
                {
                    // 缓存窗口根本没建起来 → 直接用纸条自带那张（读档时游戏已经还原好槽里的种子）
                    AdoptLiveManualWindow("缓存窗口为空");
                    w = _window;
                }
                if (w == null || w.childElement == null) return;
                var row = w.childElement as MachineryPanelRow;
                if (row == null)
                {
                    // ⚠ 2026-11-16（玩家 SummersSirius：「读档能读出种子 id 但过夜时只读到空槽」）：
                    //   读档后重建的窗口不一定是机器面板行，这时以前直接 return，
                    //   `_slots` 一直是旧/空引用 → 夜里结算读到的全是空槽，界面里却有种子。
                    AdoptLiveManualWindow("缓存窗口不是机器面板行");
                    w = _window;
                    row = (w != null ? w.childElement : null) as MachineryPanelRow;
                    if (row == null) return;
                }

                bool changed = false;
                var seedGrid = PanelContent(row, "seed") as GridPixelElement;
                if (seedGrid != null)
                {
                    for (int i = 0; i < MaxSeedSlots; i++)
                    {
                        var slot = seedGrid.GetElement(0, i) as GameSlotInventory;
                        if (slot != null && !ReferenceEquals(slot, _slots[i]))
                        {
                            _slots[i] = slot;
                            changed = true;
                        }
                    }
                }
                var outp = PanelContent(row, "output") as GameGridInventory;
                if (outp != null && !ReferenceEquals(outp, _output))
                {
                    _output = outp;
                    changed = true;
                }
                // 2026-12-30（0.9.1049）：模组区（新布局 = 纵向堆叠，旧布局 = 单网格）也可能被读档重建过窗口 → 重新接管引用
                var zoneNow = PanelContent(row, "module");
                if (zoneNow != null && !ReferenceEquals(zoneNow, _moduleZoneRoot))
                {
                    try { DiscoverModuleZone(row); } catch { }
                    changed = true;
                    try { ApplyModuleSlots(); } catch { }   // 旧布局迁移成独立槽位 + 同步各槽位
                }
                if (changed)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：窗口里的格子被重建过，已重新接管槽位/产出斗"
                              + "（槽 " + (_slots[0] != null ? "1" : "0") + (_slots[1] != null ? "1" : "0")
                              + "，产出 " + CountOutput() + " 件）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：重接窗口引用失败 " + e.Message); }
        }

        /// <summary>
        /// 读档对账（玩家「纸盒里的纸杯」2026-11-16：「水管水培在载入存档之后就不生效了，水管直接点进去是空的
        /// 并且不能放种子，从文档里进去能看到种子，但是并不会正常生长」）。
        ///
        /// 症状像「同一套水培存在两张窗口」：我们的缓存 `_window` 一张、纸条物品 `contentWindow` 另一张。
        /// 点水管走的是 `ShowWindow()`（用缓存那张，空的），点说明书走的是物品自带那张（有种子）；
        /// 而生长 tick 用的是 `_slots`（跟着缓存那张走）→ 看不到、也不长。
        /// 这里读档后**只做对账**：能接管就以物品自带窗口为准（它带着存档里的种子），
        /// 并把「纸条 / 两个窗口的存活 / 是否同一张 / 每个槽里是什么 / 产出斗几件」全打进日志，
        /// 下次玩家一贴日志就能定性。不新建任何东西。
        /// </summary>
        internal static void ReconcileAfterLoad(string reason)
        {
            if (!Active) return;
            try
            {
                var manual = _manual;
                if (manual == null) manual = FindExistingManual();
                if (manual != null) _manual = manual;

                PixelWindow itemWin = null;
                try { itemWin = manual != null ? manual.contentWindow : null; } catch { }
                bool itemAlive = false, mineAlive = false, same = false;
                try { itemAlive = itemWin != null && itemWin.rectTransform != null; } catch { }
                try { mineAlive = _window != null && _window.rectTransform != null; } catch { }
                try { same = itemAlive && mineAlive && ReferenceEquals(itemWin, _window); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 水管水培[读档对账] 纸条=" + (manual == null ? "无" : manual.identifier)
                          + " 物品窗口=" + (itemWin == null ? "null" : (itemAlive ? "活" : "死"))
                          + " 缓存窗口=" + (_window == null ? "null" : (mineAlive ? "活" : "死"))
                          + (itemAlive && mineAlive ? (same ? " 同一张" : " ⚠ 不是同一张") : ""));

                if (itemAlive && !same)
                {
                    Adopt(itemWin);
                    EnsureParentedWindow();
                }
                else if (!mineAlive)
                {
                    EnsureWindow();   // 两张都死了才走正常接管（会去找存档里那张，不新建）
                }

                RefreshRefs();

                for (int i = 0; i < MaxSeedSlots; i++)
                {
                    GameItem kid = null;
                    try { kid = _slots[i] != null ? _slots[i].childItem : null; } catch { }
                    // ⚠ 2026-11-17（玩家「没事吃点」：「等种子有进度好像就没事了，没进度 sl 种子就没了」）：
                    //   同一颗种子，有标签/有进度就不丢，没进度就丢 —— 差别只可能在标签或
                    //   物品是否还在存档图里，所以这里把这些字段全打出来。
                    string detail = "";
                    if (kid != null)
                    {
                        try { detail += " 生长标签=" + kid.IsTag("GROWING_TAG"); } catch { }
                        try { detail += " 进度=" + kid.GetTagReadonly("GROWING_PROGRESS").GetInt(); } catch { }
                        try { detail += " 目标=" + kid.GetTagReadonly("REQUIRED_PROGRESS").GetInt(); } catch { }
                        try { detail += " SEED=" + kid.IsTag("SEED"); } catch { }
                        try { detail += " 在容器=" + (kid.parentInventory != null); } catch { }
                        try { detail += " 拥有=" + GeneralHelper.IsItemOwned(kid); } catch { }
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培[读档对账] 槽 " + i + "="
                              + (_slots[i] == null ? "null" : (kid == null ? "空" : kid.identifier)) + detail);
                }
                DiagSwitch.Log(Plugin.LogTag + " 水管水培[读档对账] 槽位数=" + SeedSlotCount()
                          + " 产出斗=" + (_output == null ? "null" : CountOutput() + " 件")
                          + " 水管解锁=" + TapUnlocked());
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培[读档对账] 失败 " + e.Message);
            }
        }

        /// <summary>tick 拿不到任何种子槽时打一次警告（同一会话只打一次，避免刷屏）。</summary>
        private static bool _warnedNoSlots;

        private static void WarnIfNoSlots()
        {
            if (_warnedNoSlots) return;
            try
            {
                int active = SeedSlotCount();
                bool missing = false;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < active; i++)
                {
                    bool has = _slots != null && i < _slots.Length && _slots[i] != null;
                    if (!has) missing = true;
                    if (i > 0) sb.Append('/');
                    sb.Append(has ? "有" : "缺");
                }
                if (!missing) return;
                _warnedNoSlots = true;
                DiagSwitch.Warn(Plugin.LogTag + " 水管水培：结算时种子槽对不上（窗口可能没接管）——"
                                 + "该有 " + active + " 个槽 [" + sb + "]"
                                 + " 窗口=" + (_window == null ? "null" : "活")
                                 + " 纸条=" + (_manual == null ? "无" : _manual.identifier)
                                 + " 工厂纸条=" + (_factoryLast == null ? "无" : _factoryLast.identifier));
            }
            catch { }
        }

        private static int CountOutput()
        {
            try
            {
                if (_output == null) return 0;
                var items = GraphUtils.FindAllChildrenType<GameItem>(_output);
                return items != null ? items.Count : 0;
            }
            catch { return 0; }
        }

        /// <summary>这个窗口里有没有东西（用来判断旧物品能不能安全销毁）。</summary>
        private static bool HasItems(PixelWindow w)
        {
            try
            {
                if (w == null) return false;
                var items = GraphUtils.FindAllChildrenType<GameItem>(w);
                return items != null && items.Count > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 自动补种：一年生作物收获后，把产出区里的第一颗种子放回空的种子槽。
        ///
        /// 兼容 Pen 便利性优化（workshop 3829957165，modId `Pen_mod_QoL_Tweaks`）的「水培自动补种」——
        /// 它只拦原版 `MachineHydroponic.GrowOneCycle`，我们这条水管水培不是 `MachineHydroponic`，
        /// 所以它的补种对水管完全无效。这里照它的口径（`HydroponicAutoReplant.OnGrowCycleEnd`）：
        ///   输入槽空 + 产出区里有「SEED 且非容器且已拥有」的种子 → 放回输入槽。
        ///
        /// owner 2026-11-14 拍板「跟着 Pen 的开关走」：读它的 `hydroponic_auto_replant` 设置项。
        /// 走的是游戏自己的配置系统 `ModHelper.GetConfig`（读游戏 API，**不反射进 Pen 的程序集**，
        /// 也不会把 Pen 声明成前置依赖）；没装 Pen / 还没定义该项时按它自己的默认值「开」处理。
        /// </summary>
        /// <summary>给「纸条=机器」路径用的补种入口（内部照旧走 Pen 的口径与开关）。</summary>
        internal static void AutoReplantSlot(int index) { AutoReplant(index); }

        private static bool PenAutoReplantEnabled()
        {
            try
            {
                ModConfig cfg = ModHelper.GetConfig("Pen_mod_QoL_Tweaks");
                ConfigEntry entry = cfg != null ? cfg.Get("hydroponic_auto_replant") : null;
                if (entry == null) return true;          // 没装 Pen / 没这项 = 按它默认「开」
                return entry.BoxedValue is bool b && b;
            }
            catch
            {
                return true;                             // 读不到就当默认开，绝不让兼容逻辑崩主流程
            }
        }

        // ============================ 槽位 → 上一轮作物（回种只认同种）============================
        // 玩家报告（伊尔果 2026-11-26）：「水管水培混种」「自动重种是不是会经常种成别的种子啊」。
        // 根因：产出斗是**一台机器一个**（所有种子槽的收获都落在同一个产出斗里），
        // 而旧的回种逻辑只取「产出斗里第一颗 SEED」，混种时就会把 A 槽补成 B 作物。
        // 修法：把「这个槽这一轮种的是什么」记进随档走的 ModData（键带槽位索引），回种时只认同种。
        private const string SlotCropKeyPrefix = "dsp_hydro_slot_crop_";
        private static readonly string[] _slotCropCache = new string[MaxSeedSlots];

        /// <summary>记下某个种子槽这一轮种的是什么（按 seed.identifier）。幂等：值没变不写盘。</summary>
        internal static void RememberSlotCrop(int index, string seedId)
        {
            try
            {
                if (index < 0 || index >= MaxSeedSlots) return;
                if (string.IsNullOrEmpty(seedId)) return;
                if (_slotCropCache[index] == seedId) return;
                _slotCropCache[index] = seedId;
                ModData.Set(SlotCropKeyPrefix + index, seedId);
            }
            catch { }
        }

        /// <summary>
        /// 懒迁移（owner 2026-11-26 要求）：老存档里没有 `dsp_hydro_slot_crop_*` 这些键。
        /// 不补的话一读老档就「查不到该槽作物」→ 一律不补种，等于把老玩家的水培自动重种关掉。
        /// 做法：**遇到哪个槽记哪个**（不一次性全扫）——只要该槽此刻正在长作物、而键不存在，
        /// 就把当前作物写进键里。槽位失效 / 作物为空（seedId 为空）直接跳过，绝不抛。
        /// </summary>
        internal static void MigrateSlotCropIfMissing(int index, string seedId)
        {
            try
            {
                if (index < 0 || index >= MaxSeedSlots) return;
                if (string.IsNullOrEmpty(seedId)) return;              // 槽位失效 / 作物为空 → 跳过
                if (!string.IsNullOrEmpty(RememberedSlotCrop(index)))
                {
                    RememberSlotCrop(index, seedId);                    // 已有记忆：有新作物就顺手更新
                    return;
                }
                _slotCropCache[index] = seedId;
                ModData.Set(SlotCropKeyPrefix + index, seedId);
                DiagSwitch.Log(Plugin.LogTag + " 水管水培回种：槽 " + index + " 迁移初始化 本轮作物=" + seedId
                          + "（老档没有该键，已按当前作物补记，之后照常只认同种回种）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培回种：槽 " + index + " 迁移初始化失败 " + e.Message);
            }
        }

        /// <summary>读某个种子槽上一轮种的作物；没有记忆返回 null（调用方退回旧逻辑）。</summary>
        private static string RememberedSlotCrop(int index)
        {
            try
            {
                if (index < 0 || index >= MaxSeedSlots) return null;
                if (!string.IsNullOrEmpty(_slotCropCache[index])) return _slotCropCache[index];
                string v = ModData.Get(SlotCropKeyPrefix + index, null);
                _slotCropCache[index] = v;
                return v;
            }
            catch { return null; }
        }

        /// <summary>
        /// 没有同种种子时怎么办：false = 不补种（默认，槽位留空让玩家自己决定）；
        /// true = 按原逻辑随便补一颗。**默认不种**是为了不再出现「偷偷种成别的作物」，
        /// 真要改口径只改这一行。
        /// </summary>
        private const bool ReplantFallbackToAnySeed = false;

        private static void AutoReplant(int index)
        {
            if (!PenAutoReplantEnabled()) return;
            try
            {
                var slot = _slots != null && index < _slots.Length ? _slots[index] : null;
                if (slot == null || slot.childItem != null) return;
                if (_output == null) return;

                var kids = GraphUtils.FindAllChildrenType<GameItem>(_output);
                if (kids == null || kids.Count == 0)
                {
                    // 玩家「其他猫做得到嘛」2026-11-24：『时不时看一看水管，有的时候就会有一部分种子不会自动补上』
                    // —— 先把这个「为什么没补」写进日志，别再让它无声无息。
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 收完要自动补种，但产出区是空的（没有自留种）");
                    return;
                }

                // 先把产出区里所有候选种子挑出来（逐条 try：某一件坏掉不能打断整轮）
                var candidates = new List<GameItem>();
                string firstReject = null;
                foreach (var it in kids)
                {
                    try
                    {
                        if (it == null) continue;
                        string id0 = null;
                        try { id0 = it.identifier; } catch { continue; }
                        if (string.IsNullOrEmpty(id0)) continue;
                        if (!it.IsTag("SEED")) continue;
                        if (it.IsTag("CONTAINER_TAG")) continue;
                        candidates.Add(it);
                    }
                    catch (Exception inner) { LogConsumeError("补种单项", inner); }
                }

                // 只认「这个槽上一轮种的那种」——混种时不再串作物（玩家 2026-11-26 报告）
                string want = RememberedSlotCrop(index);
                GameItem pick = null;
                string how;
                if (!string.IsNullOrEmpty(want))
                {
                    foreach (var c in candidates)
                    {
                        try { if (c.identifier == want) { pick = c; break; } } catch { }
                    }
                    how = pick != null ? "同种命中" : "没有同种种子";
                }
                else
                {
                    pick = candidates.Count > 0 ? candidates[0] : null;
                    how = pick != null ? "槽位无记忆，按原逻辑取第一颗" : "产出区没种子";
                }

                if (pick == null)
                {
                    if (!string.IsNullOrEmpty(want) && !ReplantFallbackToAnySeed)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培回种：槽 " + index + " 上轮 " + want
                                  + "，产出区 " + candidates.Count + " 颗种子但" + how
                                  + " → 本次不补种（退化策略=不种）");
                        return;
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培回种：槽 " + index + " 上轮 " + (want ?? "无")
                              + "，" + how + " → 本次不补种");
                    return;
                }

                // ⚠ 2026-11-24 修（「有一部分种子不会自动补上」）：
                //   以前这里要求 `IsItemOwned(it)`，而**刚收下来的自留种**是收获管线
                //   （`PlantHarvest.OutputOwnSeed` → `GraphUtils.TryAcceptAll(ctx.output, …)`）
                //   当场塞进产出区的，这一刻还没被打上「已拥有」→ 我们自己这道过滤把最新鲜那颗跳过了。
                //   产出区里的东西本来就该算玩家的，先补标记再种。
                try
                {
                    if (!GeneralHelper.IsItemOwned(pick)) GeneralHelper.SetItemOwned(pick, true);
                }
                catch { }

                if (GraphUtils.TryAcceptOnce(slot, pick, 1) == 0)
                {
                    RememberSlotCrop(index, pick.identifier);
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培回种：槽 " + index + " 上轮 " + (want ?? "无")
                              + "，本次选中 " + pick.identifier + "（" + how + "）");
                    return;
                }
                if (firstReject == null) firstReject = pick.identifier;
                DiagSwitch.Log(Plugin.LogTag + " 水管水培回种：槽 " + index + " 上轮 " + (want ?? "无")
                          + "，选中 " + (firstReject ?? "?") + "（" + how + "）但塞不进槽"
                          + "（产出区种子 " + candidates.Count + " 颗）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：自动补种失败 " + e.GetType().Name + "：" + e.Message);
            }
        }

        /// <summary>
        /// 水龙头（「沟渠水直供」/「铁锈水直供」任一档）是否已解锁。
        /// 没解锁就不推进生长 —— owner 2026-11-20 确认的口径：「水龙头没解锁时种了不长」。
        /// （纸条本身改成了开局就发，所以这里只是「种了不长」，不是「发不到纸条」。）
        /// </summary>
        internal static bool WaterAccessible()
        {
            try { return TapUnlocked(); } catch { return false; }
        }

        private static bool _noWaterLogged;

        /// <summary>没水龙头导致不生长时，每次会话只提示一次（日志 + 晨间报告）。</summary>
        internal static void WarnNoWaterOnce(string where)
        {
            try
            {
                if (_noWaterLogged) return;
                _noWaterLogged = true;
                DiagSwitch.Warn(Plugin.LogTag + " 水管水培：水龙头还没解锁，植物不生长（" + where + "）"
                                 + " —— 解锁「沟渠水直供 / 铁锈水直供」后立刻恢复");
                PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_hydro_need_tap"), "6a8f8f");
            }
            catch { }
        }

        private static void TickSlot(int index, int purity)
        {
            if (!WaterAccessible()) { WarnNoWaterOnce("纸条结算"); return; }
            var slot = _slots[index];
            var seed = slot?.childItem;
            if (seed == null) { return; }

            // ⚠ 2026-11-14 owner：「水管水培不再将叫出料斗的物品吐出」/ 玩家 DeadRus「每天早上都把放进去的
            //   进料斗都吐出来」。根因：槽里放进去的**不是种子**时，这里照样把它当作物接管 ——
            //   给它打 `GROWING_TAG`、`GROWING_PROGRESS=0`、`REQUIRED_PROGRESS`（非种子拿到的是兜底值 1），
            //   当晚一轮 `+8` 直接判定「成熟」，然后走收获 → 收不到东西 → **`MoveItemToTrash` + `Destroy`**
            //   把玩家放进去的物品清掉 = 「第二天就被吐出来了」。
            //   现在：**只接管真正的 SEED**；不是种子就原样留在槽里，不生长、不收获、更不销毁。
            bool isSeed = false;
            try { isSeed = seed.IsTag("SEED"); } catch { }
            if (!isSeed)
            {
                if (!_loggedNonSeed)
                {
                    _loggedNonSeed = true;
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 里是 " + seed.identifier
                              + "（不是种子），原样保留、不生长不销毁");
                }
                return;
            }

            // ── 纸条=水培机（owner 2026-11-18）──
            // 生长/收获/消耗/多年生全部由游戏每晚的全局扫描调用纸条自己的 `onCycleEndSlotItemFunc`
            // （`HydroMachineCode.RunNight`）完成。这里**绝不能再手写推进**，否则一晚推进两次。
            if (HydroMachineCode.IsNoteMachine(_manual)) return;

        }
    }
}
