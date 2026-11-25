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
    ///   窗口 `contentWindow` 挂在这件物品身上（两个种子槽 + 12×10 作物输出斗，`MachineHelper.CreateMachineryWindow`）。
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

        /// <summary>作物输出区尺寸：原版水培仪是 9×6，这里给 12×10（owner 定稿）。</summary>
        private const int OutputWidth = 12;
        private const int OutputHeight = 10;

        // ---- 改造（owner 2026-11-14）：废金属 +2 输出列；种子槽两条独立轨道（电子元件 3 个/槽、金属锭 2 个/槽） ----
        internal const int MaxSeedSlots = 6;         // 种子槽上限（开局 2 + 电子元件 +2 + 金属锭 +2）
        internal const int MaxOutputExtraCols = 12;  // 输出列额外上限（开局 12，废金属改造到顶 +12 → 24）
        internal const int ElecSlotsMax = 2;         // 电子元件轨道最高 +2 槽（3 个/槽 → 共 6 个元件）
        internal const int IngotSlotsMax = 2;        // 金属锭轨道最高 +2 槽（2 个/槽 → 共 4 个锭）

        private const string OutExtraKey = "dsp_hydro_out_extra";           // 已加输出列数 0..12
        private const string ElecExtraKey = "dsp_hydro_seed_elec_extra";    // 电子元件已加槽 0..2
        private const string ElecCounterKey = "dsp_hydro_seed_elec";        // 电子元件进度 0..2（满 3 加一槽）
        private const string IngotExtraKey = "dsp_hydro_seed_ingot_extra";  // 金属锭已加槽 0..2
        private const string SeedIngotKey = "dsp_hydro_seed_ingots";        // 金属锭进度 0..1（满 2 加一槽）
        private const string LegacySeedExtraKey = "dsp_hydro_seed_extra";   // 老版「总加槽」键，只用于一次性迁移

        // tooltip 文案键（12 语种 CSV 里都有）：照原版「升级：/ 名称（材料）：已用/总数」形式
        private const string TtUpHeaderKey = "dsp_hydro_tt_upgrade";
        private const string TtUpOutputKey = "dsp_hydro_tt_up_output";
        private const string TtUpSeedsKey = "dsp_hydro_tt_up_seeds";

        /// <summary>每天推进多少点生长进度 —— 等于原版水培仪的处理速度 8（owner 定稿：每天 +8）。</summary>
        private const int PerDayProgress = 8;

        internal const string WindowMarker = "DSP_HYDRO_WINDOW";
        private const string GrantedKey = "dsp_hydro_seeds_granted";
        /// <summary>已经真正放进世界的种子颗数（发不满就一直补，见 EnsureSeeds）。</summary>
        private const string MadeCountKey = "dsp_hydro_seeds_made";
        private const string SeedKeyPrefix = "dsp_hydro_seed_";   // 槽内种子 id
        private const string ProgKeyPrefix = "dsp_hydro_pg_";     // 槽内进度
        private const string RipKeyPrefix = "dsp_hydro_rip_";     // 这一槽刚收过什么（"id|进度"，用来清掉被存档还原回来的旧作物）
        private const string OutKey = "dsp_hydro_out";            // 输出斗物品 id，| 分隔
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
        private static GameSlotInventory[] _slots = new GameSlotInventory[MaxSeedSlots];

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHydroQuestion);

        // ---------------- 改造（照原版 MaterialDirectory + AnimalCage 的「材料用在机器上」） ----------------

        internal static int SeedSlotCount()
        {
            int e = Math.Max(0, Math.Min(ElecSlotsMax, ModData.GetInt(ElecExtraKey, 0)));
            int i = Math.Max(0, Math.Min(IngotSlotsMax, ModData.GetInt(IngotExtraKey, 0)));
            return Math.Min(MaxSeedSlots, SlotCount + e + i);
        }

        internal static int OutputCols()
        {
            int extra = Math.Max(0, Math.Min(MaxOutputExtraCols, ModData.GetInt(OutExtraKey, 0)));
            return OutputWidth + extra;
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
        internal static bool CanUpgradeOutput() => PerkOn && ModData.GetInt(OutExtraKey, 0) < MaxOutputExtraCols;
        internal static bool CanUpgradeSeedsByElec() => PerkOn && ModData.GetInt(ElecExtraKey, 0) < ElecSlotsMax;
        internal static bool CanUpgradeSeedsByIngot() => PerkOn && ModData.GetInt(IngotExtraKey, 0) < IngotSlotsMax;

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
                if (fresh) ModData.SetInt(IngotExtraKey, Math.Min(IngotSlotsMax, legacy));
                ModData.SetInt(LegacySeedExtraKey, 0);
                ModData.SetInt(SeedIngotKey, 0);
                Debug.Log(Plugin.LogTag + " 水管水培：迁移老改造数据（总加槽 " + legacy + " → 金属锭轨道 "
                          + ModData.GetInt(IngotExtraKey, 0) + " 槽），现在共 " + SeedSlotCount() + " 个种子槽");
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

        /// <summary>废金属改造：+2 输出列（照 AnimalCage.UpgradeSize → ConsumeUpgradeMaterial + SetShape）。</summary>
        internal static void UpgradeOutput(GameItem scrap)
        {
            try
            {
                if (!Active || !CanUpgradeOutput()) return;
                int extra = Math.Min(MaxOutputExtraCols, ModData.GetInt(OutExtraKey, 0) + 2);
                ModData.SetInt(OutExtraKey, extra);
                StartingPerkContent.ConsumeUpgradeMaterial(scrap);
                ApplyOutputShape();
                PlayUpgradeSound();
                Debug.Log(Plugin.LogTag + " 水管水培：废金属改造 → 输出区 " + OutputCols() + " 列");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：废金属改造失败 " + e.Message); }
        }

        /// <summary>金属锭改造：**每 2 个锭 +1 种子槽**（一共 4 个锭 = +2 槽）；进度存 mod data。</summary>
        internal static void OnIngotUsed(GameItem ingot)
        {
            try
            {
                if (!Active || !CanUpgradeSeedsByIngot()) return;
                int n = ModData.GetInt(SeedIngotKey, 0) + 1;
                if (n >= 2)
                {
                    int extra = Math.Min(IngotSlotsMax, ModData.GetInt(IngotExtraKey, 0) + 1);
                    ModData.SetInt(IngotExtraKey, extra);
                    ModData.SetInt(SeedIngotKey, 0);
                    StartingPerkContent.ConsumeUpgradeMaterial(ingot);
                    ApplySeedSlots();
                    PlayUpgradeSound();
                    Debug.Log(Plugin.LogTag + " 水管水培：2 金属锭改造 → 种子槽 " + SeedSlotCount() + " 个");
                }
                else
                {
                    ModData.SetInt(SeedIngotKey, n);
                    StartingPerkContent.ConsumeUpgradeMaterial(ingot);
                    PlayUpgradeSound();
                    Debug.Log(Plugin.LogTag + " 水管水培：金属锭 " + n + "/2（再 1 个加一槽）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：金属锭改造失败 " + e.Message); }
        }

        /// <summary>电子元件改造（owner 2026-11-14 新增轨道）：**每 3 个元件 +1 种子槽**（一共 6 个 = +2 槽）。</summary>
        internal static void OnElectronicsUsed(GameItem part)
        {
            try
            {
                if (!Active || !CanUpgradeSeedsByElec()) return;
                int n = ModData.GetInt(ElecCounterKey, 0) + 1;
                if (n >= 3)
                {
                    int extra = Math.Min(ElecSlotsMax, ModData.GetInt(ElecExtraKey, 0) + 1);
                    ModData.SetInt(ElecExtraKey, extra);
                    ModData.SetInt(ElecCounterKey, 0);
                    StartingPerkContent.ConsumeUpgradeMaterial(part);
                    ApplySeedSlots();
                    PlayUpgradeSound();
                    Debug.Log(Plugin.LogTag + " 水管水培：3 电子元件改造 → 种子槽 " + SeedSlotCount() + " 个");
                }
                else
                {
                    ModData.SetInt(ElecCounterKey, n);
                    StartingPerkContent.ConsumeUpgradeMaterial(part);
                    PlayUpgradeSound();
                    Debug.Log(Plugin.LogTag + " 水管水培：电子元件 " + n + "/3（再 " + (3 - n) + " 个加一槽）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：电子元件改造失败 " + e.Message); }
        }

        /// <summary>
        /// 改造音效（owner 2026-11-14：「水管水培改造时要有改造的音效」）。
        /// 照原版 `AnimalCage.UpgradeSize`（`AnimalCage.cs:292`）用同一颗 `ratchet`（棘轮声）。
        /// </summary>
        private static void PlayUpgradeSound()
        {
            try { EmporiumAudioPlayer.Instance?.ratchet?.Play(); } catch { }
        }

        /// <summary>把输出斗重设到当前改造后的列数（非破坏：只改形状，不动已有产物）。</summary>
        private static void ApplyOutputShape()
        {
            try { if (_output != null) _output.SetShape(OutputCols(), OutputHeight); }
            catch { }
        }

        /// <summary>造一个种子槽（只收「已拥有的 SEED」；生长中的不许拿走）。工厂/改造共用一个口径。</summary>
        private static GameSlotInventory CreateSeedSlot()
        {
            var slot = new GameSlotInventory();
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
                    Debug.Log(Plugin.LogTag + " 水管水培：种子槽红框已强制关闭（ClearHighlight 关不掉的那种）");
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
                    if (show)
                    {
                        if (slot == null)
                        {
                            slot = CreateSeedSlot();
                            if (!grid.Attach(slot, 0, i)) continue;   // 格子被占（正常不会）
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
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：调整种子槽失败 " + e.Message); }
            RebindNightCallback("ApplySeedSlots");
        }

        /// <summary>
        /// 把「当前这组槽 + 产出斗」重新绑到纸条的每晚回调上。
        ///
        /// 必须每次槽集合变化都调：回调里存的是**槽列表的拷贝**，用改造（3 电子元件 / 2 金属锭）加出来的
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
            if (!IsFaucet(item)) return;
            try
            {
                var color = RenderHandler.ColorPalette.LightCyan;
                builder.AddLine(" ");
                builder.AddLine(Txt.Get(TtUpHeaderKey), ignoreEmpty: true, color: color);
                builder.AddLine(UpgradeLine(TtUpOutputKey, "item_scrap_metal_name", "Scrap Metal",
                                            ModData.GetInt(OutExtraKey, 0) / 2,
                                            MaxOutputExtraCols / 2), ignoreEmpty: true, color: color);
                // 种子槽两条独立轨道：电子元件 3 个/槽（共 6 个）、金属锭 2 个/槽（共 4 个）
                builder.AddLine(UpgradeLine(TtUpSeedsKey, "item_common_electronic_name", "Electronic Parts",
                                            ModData.GetInt(ElecExtraKey, 0) * 3 + ModData.GetInt(ElecCounterKey, 0),
                                            ElecSlotsMax * 3), ignoreEmpty: true, color: color);
                builder.AddLine(UpgradeLine(TtUpSeedsKey, "item_metal_ingot_name", "Metal Ingot",
                                            ModData.GetInt(IngotExtraKey, 0) * 2 + ModData.GetInt(SeedIngotKey, 0),
                                            IngotSlotsMax * 2), ignoreEmpty: true, color: color);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：tooltip 追加失败 " + e.Message); }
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

        // ---- 电子元件（普通）：`MaterialDirectory.Electronic()` 的 onThisTargetItemFunc 走 ModuleHelper，
        //      所以这里挂 ModuleHelper 的两个方法（src\HydroQuestion.cs 顶部有说明）。

        [HarmonyPatch(typeof(ModuleHelper), nameof(ModuleHelper.CanElectronicPartTarget))]
        internal static class CanElectronicsTargetPatch
        {
            private static void Postfix(GameItem electronicPart, GameItem target, ref bool __result)
            {
                if (__result) return;
                if (IsFaucet(target) && CanUpgradeSeedsByElec()) __result = true;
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
                Debug.Log(Plugin.LogTag + " " + message);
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
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：店内有一件 identifier 为空的物品，已还进物品栏（不再直接销毁，防止吞种子/产物）");
                        continue;
                    }
                    try
                    {
                        it.Destroy();
                        killed++;
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：identifier 为空的店内物品放进物品栏失败，只能销毁");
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
                                    Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口里有一件 identifier 为空的物品，"
                                                     + "已还给物品栏（不再直接销毁，防止吞种子）");
                                    continue;
                                }
                                try
                                {
                                    it.Destroy();
                                    killed++;
                                    Debug.LogWarning(Plugin.LogTag + " 水管水培：identifier 为空的物品放进物品栏失败，"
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
                                        Debug.Log(Plugin.LogTag + " 水管水培：产出区的进料斗/出料斗保留（" + id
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
                                    Debug.Log(Plugin.LogTag + " 水管水培：产出斗里混进的非作物物品 " + id
                                              + " 已还回物品栏（多半是别的 mod 的水龙头部件）");
                                }
                            }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 清理水培窗口里的外来物品失败 " + e.Message); }

                if (killed > 0)
                    Debug.Log(Plugin.LogTag + " 已清掉 identifier 为空的占位物品 " + killed + " 件");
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
        private const string LegacyRackId = "dsp_hydroponic_rack";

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
                if (killed > 0) Debug.Log(Plugin.LogTag + " 水管水培：已清掉旧方案遗留的物品 " + killed + " 件");
                if (kept > 0) Debug.LogWarning(Plugin.LogTag + " 水管水培：还有 " + kept + " 件旧物品里有东西没搬走，本轮先不删（窗口没建起来）");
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
        internal static void EnsureSeeds()
        {
            if (!Active) return;
            try
            {
                if (ModData.GetInt(GrantedKey, 0) == 1) return;

                int made = ModData.GetInt(MadeCountKey, 0);
                if (made >= StartingSeeds.Length) { ModData.SetInt(GrantedKey, 1); return; }

                int added = 0;
                // owner 2026-11-19 最新规格：「初始获得每种种子各一颗」→ 按 `StartingSeeds` 逐种发一颗。
                for (int i = made; i < StartingSeeds.Length; i++)
                {
                    string id = StartingSeeds[i];
                    var seed = MakeItem(id);
                    if (seed == null) continue;

                    if (!Place(seed))
                    {
                        // 放不进任何地方：销毁这颗，别留野物品；下次生命周期再补
                        try { seed.Destroy(); } catch { }
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：种子 " + id + " 放不进任何容器，下次补发");
                        break;
                    }
                    added++;
                    Debug.Log(Plugin.LogTag + " 水管水培：发放开局种子 " + id + "（"
                              + (made + added) + "/" + StartingSeeds.Length + "）");
                }

                if (added > 0)
                {
                    ModData.SetInt(MadeCountKey, made + added);
                }
                if (made + added >= StartingSeeds.Length)
                {
                    ModData.SetInt(GrantedKey, 1);
                }
                else
                {
                    Debug.Log(Plugin.LogTag + " 水管水培：开局种子只发出 " + (made + added) + "/"
                              + StartingSeeds.Length + "，下次开门继续补");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：发种子失败 " + e.Message); }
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
            Debug.Log(Plugin.LogTag + " 水管水培：纸条闸门复位（" + reason + "）");
        }

        /// <summary>水管不送，只打诊断。解锁靠原版「沟渠水直供 / 铁锈水直供」。</summary>
        internal static void EnsureTap()
        {
            if (!Active) return;
            try { Debug.Log(Plugin.LogTag + " 水管水培：开局水管解锁=" + TapUnlocked()); }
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
            Debug.Log(Plugin.LogTag + " 水管水培：开局发放时机（" + reason + "）→ 本存档第一次发说明书");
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
                Debug.Log(Plugin.LogTag + " 水管水培：本存档记为「说明书已发」（" + reason + "），之后不再补发");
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
                    if (bottle == null) { Debug.LogWarning(Plugin.LogTag + " 水管水培：造不出水瓶（" + reason + "）"); return; }
                    try { bottle.EnableTag("CONTAINER_TAG"); } catch { }
                    try { bottle.mayInventoryRemoveItemFunc = (GameItem _i, GameInventory _g) => true; } catch { }
                    if (GraphUtils.TryAcceptAll(_waterSlot, bottle) > 0)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：水瓶放不进隐藏水槽（" + reason + "）");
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
                // 酒精畅通：把 6 种有害杂质换成淀粉/酒精（两者都算污染，见 AlcoholSmooth.cs）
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
                Debug.Log(Plugin.LogTag + " 水管水培：说明书物品 id 已注册 " + ManualId);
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
                Debug.Log(Plugin.LogTag + " 水管水培：说明书物品 id 已注册（目录回调）");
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

        /// <summary>造窗口（2 个种子槽 + 12×10 产出斗）。工厂和兜底都用它。</summary>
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
            }
            try { seedGrid.Validate(); } catch { }

            var output = new GameGridInventory(OutputCols(), OutputHeight);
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

            var panels = new MachineryPanel[]
            {
                // 种子面板里有「槽 + 按钮」，照原版 AnimalCage 的写法**直接**用 MachineryPanel
                //（不经 MachineHelper.Panel 的 MachineryIntake 包装，否则按钮会被当成内容格一起套框）。
                new MachineryPanel(Loc.Mechanic("mech_hydroponic_label_seed", "Seeds"), seedGrid, "seed"),
                MachineHelper.Panel(Loc.Mechanic("mech_hydroponic_label_output", "Harvest"), output, "output"),
            };
            // 面板顺序就按数组顺序排：**种子输入在左、作物输出在右**
            //（owner 2026-11-11 定稿：「种子输入框改到左边」）。
            // 注：`CreateMachineryWindow(canMove, int[] displayOrder, …)` 的数组是「第 i 列放第几块面板」，
            // 不传就按 panels 的声明顺序，最省事也最不容易再搞反。
            var w = MachineHelper.CreateMachineryWindow(true, panels);
            try { w.Validate(); } catch { }
            try { w.Hide(); } catch { }

            if (bindAsCurrent)
            {
                _window = w;
                _slots = slots;
                _output = output;
                ApplySeedSlots();   // 改造前多出的槽先隐藏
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
                    for (int i = 0; i < MaxSeedSlots; i++)
                        _slots[i] = seedGrid.GetElement(0, i) as GameSlotInventory;
                }
                _output = PanelContent(row, "output") as GameGridInventory;
                ApplySeedSlots();     // 读档后按改造进度重新显示/隐藏槽
                ApplyOutputShape();   // 读档后按改造进度重设输出列（SetShape 非破坏）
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
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：盘查联动没能把 " + it.identifier + " 挪进后仓（后仓满了？）");
                }
                if (moved > 0)
                {
                    Debug.Log(Plugin.LogTag + " 水管水培：盘查开始，把水培里（种子槽之外）" + moved + " 件违禁/赃物挪进后仓交给原版盘查"
                              + (kept > 0 ? "（另有 " + kept + " 件没挪成功）" : ""));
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
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：修复 " + fixedN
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
                        Debug.Log(Plugin.LogTag + " 水管水培：盘查第 " + idx + " 件没放回原位，已兜底退回物品栏（"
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
                Debug.Log(Plugin.LogTag + " 水管水培：盘查结束 → 放回原位 " + restored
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
                Debug.Log(Plugin.LogTag + " 水管水培：清空水培槽 —— 还回物品栏 " + moved + " 件，销毁 " + destroyed + " 件");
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
            Debug.Log(Plugin.LogTag + " 水管水培：新存档会话 → 纸条闸门与窗口引用已复位（" + reason + "）");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：新存档 → 纸条闸门强制复位（不依赖开档钩子的时机）");
                }
            }
            catch { }
            MigrateLegacySeedUpgrades();   // 老版「总加槽」键 → 金属锭轨道（幂等，只迁一次）
            try
            {
                bool alive = false;
                try { alive = _window != null && _window.rectTransform != null; } catch { alive = false; }
                if (alive) { EnsureParentedWindow(); return; }

                _window = null;
                for (int i = 0; i < _slots.Length; i++) _slots[i] = null;
                _output = null;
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
                        Debug.Log(Plugin.LogTag + " 水管水培：本存档已经发过说明书，不再新建（只认领已存在的）");
                        return;
                    }
                    // 兜底闸：本次会话已经造过 SpawnCap 张就再也不造了。
                    // 老存档里如果档案箱一直没法被 FindExistingManual 认出来，这里会
                    // 一次开门造一张，攒到几十张之后界面越来越卡、最后闪退。
                    if (_spawnCount >= SpawnCap)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：本次会话已尝试建过 " + _spawnCount
                            + " 张说明书，仍找不到存档里那张 —— 这局不再新建（下次读档/新开档再试一次）");
                        return;
                    }
                    try
                    {
                        var entryNow = EmporiumEntry.Instance;
                        if (entryNow == null || entryNow.invElement == null)
                        {
                            Debug.Log(Plugin.LogTag + " 水管水培：主物品栏还没就绪，这次先不造纸条（避免读档重复生成）");
                            return;
                        }
                    }
                    catch { return; }

                    TryRegisterManual();
                    _spawnCount++;
                    MarkIssued("新建");
                    Debug.Log(Plugin.LogTag + " 水管水培：本次会话新建说明书（第 " + _spawnCount + " / " + SpawnCap + " 张）");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：说明书就位（" + (existed ? "沿用存档里那张" : "新建一张")
                        + "，窗口由物品自带，槽位已接管）");
                }
                else
                {
                    // 物品在、但身上没有可用窗口（读档时工厂还没注册等极端情况）。
                    // ⚠ 必须把新窗口**挂回物品**：以前这里只 BuildWindow + 父到 overlay，
                    //   每次开门都会再造一个挂在界面上的孤儿窗口 —— 越攒越多、越来越卡、最后闪退
                    //   （玩家反馈 2026-11-11「更新后老存档打开会越来越卡，直到卡闪退」）。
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
                        Debug.Log(Plugin.LogTag + " 水管水培：现造的窗口是空的 → 按非原生存档处理，稍后用 mod data 回填槽与产出");
                        // ⚠ 2026-11-18（owner：「开局时没给水管水培指南」）：
                        //   这条分支以前只重建窗口、**没把纸条塞进储藏区**（另一条分支调了
                        //   `EnsureInStorage`）。于是这张纸条一直悬空（parentInventory 为空），
                        //   玩家看不到指南。这里补上，和另一条分支保持一致。
                        EnsureInStorage(item);
                    }
                    EnsureParentedWindow();
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：说明书上没有可用窗口，自建一个并挂回物品（下次直接沿用）");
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
                        Debug.Log(Plugin.LogTag + " 水管水培：清掉重复的纸条 " + removed + " 张（内容已搬回主纸条）");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：主物品栏还没生成，下次再塞");
                    return;
                }
                // 老档把纸条放在后仓（= 谈判柜台，会被当待售货卖掉/销毁）→ 搬到主物品栏。
                var back = entry.backInvinvElement;
                if (back != null && ReferenceEquals(item.parentInventory, back))
                {
                    try { ModHelper.MoveItemToInventory(item); } catch { }
                    if (ReferenceEquals(item.parentInventory, null))
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：说明书从后仓搬出失败（暂时悬空）");
                    else
                        Debug.Log(Plugin.LogTag + " 水管水培：说明书已从后仓（谈判柜台）搬到主物品栏");
                    return;
                }
                if (ReferenceEquals(item.parentInventory, null))
                {
                    // ⚠ `TryAcceptAll` 返回「没放进去的数量」，0 = 成功、>0 = 放不下。
                    if (GraphUtils.TryAcceptAll(inv, item) == 0)
                    {
                        Debug.Log(Plugin.LogTag + " 水管水培：说明书已放进主物品栏");
                    }
                    else
                    {
                        // 主物品栏放不下（极少见）→ 退回后仓，至少能拿到、能被扫到。
                        try { ModHelper.MoveItemToBackCounter(item); } catch { }
                        if (ReferenceEquals(item.parentInventory, null))
                            Debug.LogWarning(Plugin.LogTag + " 水管水培：说明书放不进主物品栏，后仓也放不下（这件纸条暂时悬空）");
                        else
                            Debug.LogWarning(Plugin.LogTag + " 水管水培：说明书放不进主物品栏 → 已改放进后仓");
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：放进主物品栏失败 " + e.Message); }
        }

        private static bool IsInside(GameItem item, GameItem container)
        {
            try
            {
                var inv = item.parentInventory;
                for (int guard = 0; inv != null && guard < 8; guard++)
                {
                    var owner = GraphUtils.FindParentType<GameItem>(inv);
                    if (owner == null) return false;
                    if (ReferenceEquals(owner, container)) return true;
                    inv = owner.parentInventory;
                }
            }
            catch { }
            return false;
        }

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
                        Debug.Log(Plugin.LogTag + " 水管水培：水龙头上挂着一个已经失效的别人的窗口，已摘掉并接管水龙头");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：点水龙头时缓存的窗口不是纸条那张 → 改为接管纸条窗口");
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
                Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口还没建好，无法弹出（w=" + (w == null ? "null" : "dead") + "）");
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
                var pos = w.rectTransform.anchoredPosition;
                var size = w.Size();
                Debug.Log(Plugin.LogTag + " 水管水培：水培窗口 shown=" + w.IsVisible()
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
                    if (!Active || __instance == null || button == null) return true;
                    // 用 Harmony 的 FieldRefAccess 委托读字段，避免在 IL 里直接出现 FieldInfo.GetValue
                    // （扫描器会把它记成 reflection-external，12/10 起会被直接拒绝加载）
                    if (_btnOpen == null) _btnOpen = AccessTools.FieldRefAccess<ItemContextHandler, RichTextElement>("buttonOpen");
                    if (_curItem == null) _curItem = AccessTools.FieldRefAccess<ItemContextHandler, GameItem>("currentItem");
                    var openBtn = _btnOpen(__instance);
                    if (openBtn == null || !ReferenceEquals(button, openBtn)) return true;
                    var item = _curItem(__instance);
                    if (!IsTapItem(item)) return true;
                    if (TapTakenByOther(item))
                    {
                        Debug.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，右键「打开」让路");
                        return true;
                    }

                    EnsureWindow();
                    ShowWindow();
                    try { SharedCigarette.ItemContextHandlerReset(__instance); } catch { }
                    Debug.Log(Plugin.LogTag + " 水管水培：右键「打开」接管，已弹出水培窗口（隐形设备）");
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
                    if (!Active || newItem == null) return true;
                    if (!IsTapItem(newItem)) return true;
                    if (TapTakenByOther(newItem))
                    {
                        Debug.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，双击让路（用档案箱的纸条开）");
                        return true;
                    }
                    EnsureWindow();
                    ShowWindow();
                    Debug.Log(Plugin.LogTag + " 水管水培：双击水龙头 → 打开水培窗口");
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
        /// 右键菜单补回「打开」这一行。
        ///
        /// 原版 `ItemContextHandler.UpdateConditions()` 里
        /// `canOpen = currentItem.contentWindow != null && …`，
        /// 方案 A 之后水龙头没有窗口 → 这一行**整行不显示**（玩家反馈「右键无打开」）。
        /// 这里在该方法之后把这一行强行显示出来，点击时由既有的 `OpenButtonPatch` 接管开我们的窗口。
        /// </summary>
        [HarmonyPatch(typeof(ItemContextHandler), "UpdateConditions")]
        internal static class ForceOpenRowPatch
        {
            private static AccessTools.FieldRef<ItemContextHandler, GameItem> _cur;
            private static AccessTools.FieldRef<ItemContextHandler, RichTextElement> _open;

            private static void Postfix(ItemContextHandler __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    if (_cur == null) _cur = AccessTools.FieldRefAccess<ItemContextHandler, GameItem>("currentItem");
                    if (_open == null) _open = AccessTools.FieldRefAccess<ItemContextHandler, RichTextElement>("buttonOpen");
                    var item = _cur(__instance);
                    if (!IsTapItem(item)) return;
                    if (TapTakenByOther(item)) return;      // 别人的窗口，别抢那一行
                    var btn = _open(__instance);
                    if (btn == null) return;
                    var go = btn.handler.gameObject;
                    if (!go.activeSelf) go.SetActive(true);
                    btn.SetText(Txt.Get("dsp_hydro_open_menu"), 10000, RenderHandler.ColorPalette.LightGray);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：补「打开」行失败 " + e.Message); }
            }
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
                        Debug.Log(Plugin.LogTag + " 水管水培：水龙头上已有别的 mod 的窗口，双击让路（用档案箱的纸条开）");
                        return true;
                    }
                    EnsureWindow();
                    ShowWindow();
                    Debug.Log(Plugin.LogTag + " 水管水培：双击水龙头 → 打开水培窗口");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：水培窗口已居中（不压在水龙头上，免得接不了水）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口归位失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 槽 / 产出斗一有变动就立刻把内容写进 mod data。
        ///
        /// 玩家反馈：「存读档会让水龙头的内容物消失」。
        /// 原因是水培窗口不跟着存档走（水管物品是原版每局重建的），槽里的东西全靠 mod data 回填；
        /// 而之前只在 `EndNight` 写一次 —— 白天种下去、不跨夜直接存档读档，就什么都没写进去。
        /// 现在挂上原版自己的 `onSlotAddItemEndFunc` / `onSlotRemoveItemEndFunc`，任何增删都落盘。
        /// </summary>
        private static void HookSaveOnChange(GameInventory inv)
        {
            if (inv == null) return;
            try
            {
                inv.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotAddItemEndFunc, new Action<GameItem, GameInventory, SlotMarker>((it, g, mk) => SaveState()));
                inv.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    inv.onSlotRemoveItemEndFunc, new Action<GameItem, GameInventory, SlotMarker>((it, g, mk) => SaveState()));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：挂落盘回调失败 " + e.Message); }
        }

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
                _inside = true;
                try
                {
                    bool alive = false;
                    try { alive = _window != null && _window.rectTransform != null; } catch { }
                    // ⚠ 这里只能用「接管已有」，**绝不能**用 EnsureWindow()。
                    //   SetTitle 是全场所有窗口都会走的（开物品、开机器、界面重建……），
                    //   一整天能被调几百次；老存档读档后 _window 是死的，
                    //   EnsureWindow() 每次都会在档案箱里再造一张纸条 →
                    //   物品越攒越多 → 界面重建越来越慢 → 越来越卡 → 闪退
                    //（玩家反馈 2026-11-11「更新后老存档打开会越来越卡，直到卡闪退」）。
                    if (!alive) EnsureWindowIfExists();
                    if (!ReferenceEquals(__instance, _window)) return;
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
                                Debug.Log(Plugin.LogTag + " 水管水培：没有该特质，已把水管上的旧水培窗口摘掉");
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
                        Debug.Log(Plugin.LogTag + " 水管水培：每日自检 纸条在=" + (_manual.parentInventory != null)
                                  + " 回调=" + (_manual.onCycleEndSlotItemFunc != null)
                                  + (hadCallback ? "" : "（已重绑）")
                                  + " 解锁水管=" + SafeTapUnlocked()
                                  + " —— 开盘 " + SlotsDump());
                    }
                    else
                    {
                        Debug.Log(Plugin.LogTag + " 水管水培：开店就绪（窗口挂在隐形设备上，水龙头不再被改）"
                                  + " —— 开盘 " + SlotsDump());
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
                    Debug.Log(Plugin.LogTag + " 水管水培：夜间结算完成 —— " + SlotsDump());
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
                        Debug.Log(Plugin.LogTag + " 水管水培：槽 " + i + " 的那颗 " + ripId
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
                Debug.Log(Plugin.LogTag + " 水管水培：原生存档已还原（槽 "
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
                if (total > 0)
                {
                    Debug.Log(Plugin.LogTag + " 水管水培：窗口里已有 " + total + " 件东西 → 不用保险丝（原生存档已还原）");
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
                Debug.LogWarning(Plugin.LogTag + " 水管水培：窗口是空的（原生存档没还原）→ 保险丝从 mod data 补回 "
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
                Debug.Log(Plugin.LogTag + " 水管水培：读档后回填（" + reason + "）");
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
                if (_window == null) { Debug.LogWarning(Plugin.LogTag + " 水管水培：迁移中止，窗口没建起来"); return; }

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
                Debug.Log(Plugin.LogTag + " 水管水培：老存档迁移完成（" + reason + "，"
                          + (first ? "首次" : "复查") + "）—— 从旧水管窗口搬回种子 " + seeds
                          + " 颗 / 产出 " + outs + " 件；槽现在=["
                          + (_slots[0]?.childItem != null ? _slots[0].childItem.identifier : "空") + ","
                          + (_slots[1]?.childItem != null ? _slots[1].childItem.identifier : "空")
                          + "] 产出斗 " + CountOutput() + " 件");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：水龙头上挂的是别的 mod 的窗口（更好的水龙头？），不搬也不摘");
                    return 0;
                }
                int moved = SalvageFrom(cw, "旧水管窗口");
                try { tap.SetContentWindow(null); } catch { }
                Debug.Log(Plugin.LogTag + " 水管水培：已把水龙头上挂着的旧水培窗口摘掉（搬走 " + moved + " 件）");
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
                    Debug.Log(Plugin.LogTag + " 水管水培：从" + where + "搬回 " + moved + " 件到秘诀纸条");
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
        /// 按理说这些地方一件作物都不该有（产物只该在 12×10 产出斗里），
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
                    Debug.Log(Plugin.LogTag + " 水管水培：作物外溢检查（" + reason + "）—— 物品栏 " + inv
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

                Debug.Log(Plugin.LogTag + " 水管水培：水管刚解锁（" + upgradeId + "）—— 按 owner 2026-11-20 的"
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
                    Debug.Log(Plugin.LogTag + " 水管水培：开局特质结算后补一次纸条（本局特质=[" + PerkList() + "]）");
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
                Debug.LogWarning(Plugin.LogTag + " 水管水培：缓存窗口不可用（" + reason
                                 + "）→ 已改为接管纸条自带的窗口（槽位跟着走）");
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
                Debug.Log(Plugin.LogTag + " 水管水培：水龙头上挂着一张我们自己的窗口（不是当前这张）→ 已摘掉，"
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
                if (changed)
                {
                    Debug.Log(Plugin.LogTag + " 水管水培：窗口里的格子被重建过，已重新接管槽位/产出斗"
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

                Debug.Log(Plugin.LogTag + " 水管水培[读档对账] 纸条=" + (manual == null ? "无" : manual.identifier)
                          + " 物品窗口=" + (itemWin == null ? "null" : (itemAlive ? "活" : "死"))
                          + " 缓存窗口=" + (_window == null ? "null" : (mineAlive ? "活" : "死"))
                          + (itemAlive && mineAlive ? (same ? " 同一张" : " ⚠ 不是同一张") : ""));

                if (itemAlive && !same)
                {
                    Adopt(itemWin);
                    EnsureParentedWindow();
                    Debug.LogWarning(Plugin.LogTag + " 水管水培[读档对账] 缓存窗口不是纸条自带那张 → 已改成接管物品窗口（"
                                     + reason + "）");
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
                    Debug.Log(Plugin.LogTag + " 水管水培[读档对账] 槽 " + i + "="
                              + (_slots[i] == null ? "null" : (kid == null ? "空" : kid.identifier)) + detail);
                }
                Debug.Log(Plugin.LogTag + " 水管水培[读档对账] 槽位数=" + SeedSlotCount()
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
                Debug.LogWarning(Plugin.LogTag + " 水管水培：结算时种子槽对不上（窗口可能没接管）——"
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

                private static int CalcContaminantDamage(GameItem seed, int purity)
        {
            try
            {
                // 纯度是万分之一单位（9000 = 90.00%），换成「污染度百分比」0~100
                int purityClamped = Math.Max(0, Math.Min(10000, purity));
                int contaminantPct = Math.Max(0, Math.Min(100, (10000 - purityClamped) / 100));

                double sensitivity = 1.0, effect = 1.0;
                try { sensitivity = HydroponicHelper.GetContaminantSensitivity(seed); } catch { }
                try { effect = HydroponicHelper.GetContaminantEffect(seed); } catch { }

                int pct = (int)Math.Min(1000000.0, Math.Round(contaminantPct * sensitivity));
                // 原版分档表（HydroponicHelper.ApplyContaminantEffect，:586-599）
                int dmg = pct <= 40
                    ? (pct <= 25 ? (pct <= 15 ? (pct > 10 ? 15 : 0) : (pct > 20 ? 30 : 20)) : (pct > 30 ? 60 : 40))
                    : (pct <= 100 ? (pct > 60 ? 160 : 80) : (pct > 200 ? 640 : 320));
                return (int)(dmg * effect);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：污染物判定失败 " + e.Message);
                return 0;
            }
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
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 收完要自动补种，但产出区是空的（没有自留种）");
                    return;
                }

                int seeds = 0;
                string firstReject = null;
                foreach (var it in kids)
                {
                    // 逐条 try：某一件坏掉（例如刚被收获销毁的对象）不能打断整轮补种
                    try
                    {
                        if (it == null) continue;
                        string id0 = null;
                        try { id0 = it.identifier; } catch { continue; }
                        if (string.IsNullOrEmpty(id0)) continue;
                        if (!it.IsTag("SEED")) continue;
                        if (it.IsTag("CONTAINER_TAG")) continue;
                        seeds++;
                        // ⚠ 2026-11-24 修（「有一部分种子不会自动补上」）：
                        //   以前这里要求 `IsItemOwned(it)`，而**刚收下来的自留种**是收获管线
                        //   （`PlantHarvest.OutputOwnSeed` → `GraphUtils.TryAcceptAll(ctx.output, …)`）
                        //   当场塞进产出区的，这一刻还没被打上「已拥有」——
                        //   于是我们自己这道过滤把**最新鲜的那颗种子**跳过了，
                        //   只有等产出归属修复（`FixOutputOwnership`，开窗口时才跑）之后才会补。
                        //   表现就是「有时补、有时不补」。产出区里的东西本来就该算玩家的，先补标记再种。
                        try
                        {
                            if (!GeneralHelper.IsItemOwned(it)) GeneralHelper.SetItemOwned(it, true);
                        }
                        catch { }
                        if (GraphUtils.TryAcceptOnce(slot, it, 1) == 0)
                        {
                            Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 自动补种 " + it.identifier);
                            return;
                        }
                        if (firstReject == null) firstReject = id0;
                    }
                    catch (Exception inner) { LogConsumeError("补种单项", inner); }
                }
                Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 想自动补种但没补上（产出区种子 "
                          + seeds + " 颗" + (firstReject != null ? "，第一颗 " + firstReject + " 塞不进槽" : "")
                          + "）");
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
                Debug.LogWarning(Plugin.LogTag + " 水管水培：水龙头还没解锁，植物不生长（" + where + "）"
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
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 里是 " + seed.identifier
                              + "（不是种子），原样保留、不生长不销毁");
                }
                return;
            }

            // ── 纸条=水培机（owner 2026-11-18）──
            // 生长/收获/消耗/多年生全部由游戏每晚的全局扫描调用纸条自己的 `onCycleEndSlotItemFunc`
            // （`HydroMachineCode.RunNight`）完成。这里**绝不能再手写推进**，否则一晚推进两次。
            if (HydroMachineCode.IsNoteMachine(_manual)) return;

            int required = 1;
            try { required = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed)); } catch { }

            // 第一次进槽：照原版 StartGrowing 的标签初始化（只是不关联机器、不锁模组栏）
            if (!seed.IsTag("GROWING_TAG"))
            {
                try
                {
                    int hp = 100;
                    try { hp = Math.Max(1, HydroponicHelper.GetStartingHealthPercent(seed)) * 100; } catch { }
                    seed.EnableTag("GROWING_TAG");
                    seed.ModifyTag("GROWING_PROGRESS", s => s.Enable().SetInt(0));
                    seed.ModifyTag("REQUIRED_PROGRESS", s => s.Enable().SetInt(required));
                    seed.ModifyTag("PROGRESS_ITEM_TARGET_TAG", s => s.Enable().SetInt(required));
                    seed.ModifyTag("PLANT_HEALTH_INT", s => s.Enable().SetInt(hp));
                    // 照原版 MachineHydroponic.cs:77
                    ApplyGrowingPrefixOnce(seed);
                    // 原版 `HydroponicHelper.StartGrowing` 末尾会跑一遍「开始生长」的基因钩子
                    // （HydroponicHelper.cs:252 `PlantGeneticsHelper.RunStartGrowingHooks(seed)`）。
                    // 我们之前漏了这一步，导致靠 onStartGrowing 起效的基因在水管里不生效。
                    try { PlantGeneticsHelper.RunStartGrowingHooks(seed); }
                    catch (Exception eHooks) { Debug.LogWarning(Plugin.LogTag + " 水管水培：开始生长钩子失败 " + eHooks.Message); }
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 开始生长 " + seed.identifier + "，总量 " + required);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：初始化生长标签失败 " + e.Message);
                }
            }

            int cur = 0, max = required;
            try
            {
                cur = seed.GetTagReadonly("GROWING_PROGRESS").GetInt();
                int tagMax = Math.Max(1, seed.GetTagReadonly("REQUIRED_PROGRESS").GetInt());
                int nowMax = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed));
                max = Math.Max(tagMax, nowMax);
            }
            catch { }

            // 水质是这份水培唯一的「水土」来源。
            // ⚠ 单位说明（2026-11-11 修）：`StoreStation.todayRustwaterPurity` /
            //   `todayGutterflowPurity` 是**万分之一**单位（默认 9000 = 90.00% 纯，
            //   见反编译 `StoreStation.cs:26-29`、`WaterHelper.cs:155-161`），
            //   不是 0-100 的百分比。原来这里写 `100 - purity2` 等于把 9000 当成 0.9%，
            //   判断恒为「矿物严重不足」，然后又被 `Math.Max(1, …)` 压到底 —— 整个水质系统是死的。
            // 现在：污染扣血走原版分档表（CalcContaminantDamage，一天一次），
            //       矿物（原版 HandleNutriment 用的 "mineral"）我们这条水管不模拟，明确不扣不减。
            int purity2 = purity <= 0 ? DefaultPurity : Math.Min(purity, 10000);
            int step = PerDayProgress;   // 水质不影响速度，固定每天 +8
            int next = Math.Min(cur + step, max);
            if (purity <= 0)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：读不到当天水质（没解锁水龙头？），按默认 "
                                 + DefaultPurity + "（" + (DefaultPurity / 100f).ToString("0.##") + "%）算");
            }
            try
            {
                int hpNow = seed.GetTagReadonly("PLANT_HEALTH_INT").GetInt();
                // ⚠ 原版口径（HydroponicHelper.cs:278-282）：`HandleContaminant` 是**每个 tick 一次**，
                //   一晚 8 个 tick 就是 8 次；我们以前一晚只算 1 次，等于把污染伤害削到 1/8。
                //   这里按 tick 数循环（step = 每晚 tick 数），并把单 tick 值与合计都写进日志。
                int perTick = CalcContaminantDamage(seed, purity2);
                int dmg = perTick * Math.Max(1, step);
                if (dmg > 0)
                {
                    // ⚠ owner 定稿：血量钳在 1 是对的——污染物只降档、不杀植物。
                    int target = Math.Max(1, hpNow - dmg);
                    seed.ModifyTag("PLANT_HEALTH_INT", st => st.Enable().SetInt(target));
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 水质 " + (purity2 / 100f).ToString("0.##")
                              + "% → 污染物扣血 -" + perTick + "/tick × " + Math.Max(1, step)
                              + " = -" + dmg + "（" + hpNow + " → " + target + "）");
                }
                // 遗传学 growTick 钩子也会改生长/健康，同样补上（没有机器时原版也只是拿它当上下文）。
                // ⚠ 不能整包 try：`purifying` / `polluting` 的 tick 钩子会走
                //   `MachineHydroponic.GetWaterSlotItem(hydroponic)` → `…childItem`，hydroponic 为 null 必 NRE
                //   （PlantTraitList.cs:164-173、MachineHydroponic.cs:128-131），
                //   整包 try 会把同一颗种子上**排在后面**的 tick 钩子一起吞掉（水葫芦先天带 purifying 4 级）。
                // 逐条跑，坏的只跳过它自己（语义与 RunGrowTickHooks 等价，PlantGeneticsHelper.cs:549-555）。
                // 原版每晚先跑「植物定义自己的 onGrowTick」（HydroponicHelper.cs:285
                // `GetPlant(growingSeed)?.onGrowTick?.Invoke(growingSeed, hydroponic)`），再跑基因钩子。
                // 我们之前只跑了基因钩子，靠植物定义 onGrowTick 的作物在水管里会少一步。
                try
                {
                    var plantDef = HydroponicHelper.GetPlant(seed);
                    if (plantDef != null && plantDef.onGrowTick != null) plantDef.onGrowTick(seed, null);
                }
                catch (Exception ePlantTick)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：植物 onGrowTick 失败 " + ePlantTick.Message);
                }

                foreach (var (trait, rank) in PlantGeneticsHelper.GetTraits(seed))
                {
                    if (trait?.onGrowTick == null) continue;
                    try { trait.onGrowTick(seed, null, rank); }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：growTick 钩子失败 " + trait.id + " " + e.Message);
                    }
                }

            }
            catch { }
            try { seed.ModifyTag("GROWING_PROGRESS", s => s.Enable().SetInt(next)); } catch { }

            if (next < max)
            {
                Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " " + seed.identifier + " " + next + "/" + max);
                return;
            }

            // 成熟：**复用水培系统的收获管线** —— 原版 `HydroponicHelper.FinishGrowing` 里就是
            // 组一个 `PlantHarvestContext` 再调 `plant.onHarvest` / `PlantHarvest.DefaultHarvest`；
            // 后者负责按作物数据发果（`OutputById(plant.harvestItemId, harvestCount)` →
            // `DirectoryMaster.Item` → `GraphUtils.TryAcceptAll(ctx.output, ...)`），
            // 以及「同种作物自己产种子」那套（`OutputOwnSeed` / `SeedCopies`）。
            // 我们只是把 ctx.output 换成水管的 12×10 输出区、modules 给空列表（没有机器就没有模组加成）。
            string harvestId = null;
            try { harvestId = HydroponicHelper.GetHarvestItemId(seed); } catch { }
            int made = 0;
            int delivered = 0;
            // 原版收获管线（plant.onHarvest / PlantHarvest.DefaultHarvest）**是否完整跑完**：
            // 只有它没跑成（抛异常 / 被我们的兜底分支顶掉）时，回种保险才有资格出手。
            bool pipelineRan = false;
            try
            {
                var plant = HydroponicHelper.GetPlant(seed);
                // ⚠ 2026-11-18（玩家 Ephemeral 报「种出来是滚木」，他自己澄清「滚木 = nothing」）：
                //   `PlantHarvest.DefaultHarvest`（PlantHarvest.cs:124-127）是
                //       ctx.OutputById(ctx.plant.harvestItemId, count)
                //   而 `OutputById`（PlantHarvestContext.cs:49-55）是
                //       DirectoryMaster.Item(itemId)   ← itemId 为空时游戏会造 **dummy 空 id 物品**
                //   于是「植物表里没有 harvestItemId」的种子会收出一堆「什么都没有」的假物品：
                //   既拖不出来（非拥有 + 无身份），也会被我们的空 id 清理销毁。
                //   这里先判 harvestItemId：为空就不许进原版管线，改用带 tag 兜底的
                //   `GetHarvestItemId`（HydroponicHelper.cs:119-128，会读种子上的 HARVEST_ITEM_ID），
                //   连兜底都没有 → **保留植物不收获**，绝不再造 dummy。
                string plantHarvestId = null;
                try { plantHarvestId = plant != null ? plant.harvestItemId : null; } catch { }
                bool canUsePipeline = plant != null && _output != null && !string.IsNullOrEmpty(plantHarvestId);
                if (canUsePipeline)
                {
                    var ctx = new PlantHarvestContext
                    {
                        plant = plant,
                        seed = seed,
                        hydroponic = null,
                        output = _output,
                        modules = new System.Collections.Generic.List<GameItem>(),
                        health = HydroponicHelper.GetHealthPercent(seed),
                        harvestCount = Math.Max(1, HydroponicHelper.GetHarvestCount(seed)),
                    };
                    int before = CountOutput();
                    // ⚠ 审计 HIGH-2：输出斗满员时，原版 PlantHarvest.Deliver 会把产出**溢出到船仓**
                    //   （PlantHarvest.cs:150-154 `GraphUtils.EmporiumTryAdd`），不进 `_output`，
                    //   `CountOutput()` 前后相等 → `delivered=0` → 下面「一件都没多」的兜底会再发一件，
                    //   且 3142 那段会让种子进度回退、不消耗 → 每夜重复收获（无限循环）。
                    //   所以先记下「收获前输出斗是不是已经满的」，满员时溢出也算产出成功。
                    int outCap = OutputCols() * OutputHeight;
                    bool fullBefore = _output != null && CountOutput() >= outCap;
                    _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                    bool wasHarvesting = PlantHarvest.isHarvesting;
                    try
                    {
                        PlantHarvest.isHarvesting = true;
                        if (plant.onHarvest != null) plant.onHarvest(ctx);
                        else PlantHarvest.DefaultHarvest(ctx);
                        made = 1;
                        pipelineRan = true;
                    }
                    finally
                    {
                        PlantHarvest.isHarvesting = wasHarvesting;
                        _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false;
                        delivered = CountOutput() - before;
                        if (delivered <= 0 && fullBefore) delivered = 1;   // 满员溢出到船仓，仍算已产出
                        if (delivered <= 0)
                            Debug.LogWarning(Plugin.LogTag + " 水管水培：输出斗一件都没多（原版收获管线可能把产出消耗成种子了）");
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(harvestId))
                    {
                        // 植物表缺项、种子上也没有 HARVEST_ITEM_ID → 收不出任何东西。
                        // 保留植物（进度回退 1）并告警，绝不把 dummy 假物品塞给玩家。
                        try { seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(Math.Max(0, max - 1))); } catch { }
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：槽 " + index + " 的 " + seed.identifier
                                         + " 没有收获物 id（植物表缺项 / 不是水培作物）→ 保留植物，不收获，也不产出 dummy 物品");
                        return;
                    }
                    var produce = MakeItem(harvestId);
                    if (produce != null) { ModHelper.MoveItemToInventory(produce); made = 1; delivered = 1; }
                }
            }
            catch (Exception e)
            {
                // 兜底也要走「原版收获产出」的口径（玩家 Typemoon59 那条 bug 的根治位）：
                //   ① 造物品时让 `PlantHarvest.isHarvesting = true` —— `ApplyFactoryGenetics`（PlantGeneticsHelper.cs:496）
                //      会自己跳过，避免先叠一层「原厂先天基因」、再被种子基因叠第二层；
                //   ② 再用槽里那颗种子跑一遍 onHarvestItem 钩子（`nutritious` / `delicious` 就是在这里改热量 / 美味，
                //      PlantTraitList.cs:131-143）；harvest 传 null 是安全的（PlantTraitContext.HasModule 有 null 判断）；
                //   ③ 先试产出斗，放不进才进主物品栏 —— 别再像老版那样无条件 MoveItemToInventory。
                Debug.LogWarning(Plugin.LogTag + " 水管水培：收获管线失败（" + (harvestId ?? "?") + "），回落单件发放 "
                                 + e.GetType().Name + ": " + e.Message);
                try
                {
                    GameItem produce = null;
                    bool wasHarvesting2 = PlantHarvest.isHarvesting;
                    try
                    {
                        PlantHarvest.isHarvesting = true;
                        produce = MakeItem(harvestId);
                    }
                    finally { PlantHarvest.isHarvesting = wasHarvesting2; }

                    if (produce != null)
                    {
                        try { PlantGeneticsHelper.RunHarvestHooks(seed, produce); }
                        catch (Exception eHook) { Debug.LogWarning(Plugin.LogTag + " 水管水培：兜底基因钩子失败 " + eHook.Message); }

                        bool placed = false;
                        if (_output != null)
                        {
                            try
                            {
                                _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                                // TryAcceptAll 返回「没装进去的数量」（GraphUtils.cs:203）
                                placed = GraphUtils.TryAcceptAll(_output, produce) == 0;
                            }
                            finally { try { _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { } }
                        }
                        if (!placed)
                        {
                            ModHelper.MoveItemToInventory(produce);
                            placed = produce.parentInventory != null;
                        }
                        if (placed) { made = 1; delivered = 1; }
                        else { try { produce.Destroy(); } catch { } }
                    }
                }
                catch (Exception e2)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：兜底发放失败 " + e2.Message);
                }
            }

            // ⚠ 收成兜底（玩家反馈 0.9.345：「咖啡豆长到第三天会消失」）：
            // 咖啡豆这类「产出物 = 自己种子」的作物，原版 `PlantHarvest.Output` 会走 `OutputOwnSeed`：
            //   `SeedCopies(seed)` 由基因决定，工厂种子没有「多产种子」基因时就是 1，
            //   极端情况（基因被别的 mod 改、健康过低）会算成 0 → 直接把产出物 Destroy 掉，
            //   我们这边又照原版把种子消耗了，玩家看到的就是「植物没了、什么也没收」。
            // 所以只要「收完之后产出斗一件都没多」，就自己发一件 harvestItemId，绝不出现空手。
            if (delivered <= 0 && !string.IsNullOrEmpty(harvestId))
            {
                try
                {
                    var fallback = MakeItem(harvestId);
                    if (fallback != null)
                    {
                        bool placed = false;
                        if (_output != null)
                        {
                            try
                            {
                                _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                                placed = GraphUtils.TryAcceptAll(_output, fallback) == 0;
                            }
                            finally { try { _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { } }
                        }
                        if (!placed)
                        {
                            ModHelper.MoveItemToInventory(fallback);
                            placed = fallback.parentInventory != null;
                        }
                        if (placed)
                        {
                            delivered = 1;
                            Debug.Log(Plugin.LogTag + " 水管水培：原版收获没产出任何东西，兜底直接发 1 件 " + harvestId);
                        }
                        else
                        {
                            try { fallback.Destroy(); } catch { }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：兜底发放失败 " + e.Message);
                }
            }

            // ⚠ 2026-11-17（玩家「盖欧露易丝」：「水管种植的产物取不出来，取出来变成空气了」；
            //   玩家「池无岸」：「水管水培出的填料草无法通过合成大西瓜合成」）：
            //   水培产出是原版收获管线造的，**未必带 IS_OWNED_TAG**。非拥有的物品在店里有两个后果：
            //     ① 从产出斗拖出去后会被当成「野物品」清理掉（看起来就是「变成空气」）；
            //     ② 合成大西瓜这类玩法按「自己的东西」处理，根本不给合成行。
            //   所以收获完成后，把产出斗里所有东西一律标成玩家拥有（幂等）。
            try
            {
                if (_output != null)
                {
                    var kids = GraphUtils.FindAllChildrenType<GameItem>(_output);
                    int fixedOwn = 0;
                    if (kids != null)
                    {
                        foreach (var it in kids)
                        {
                            if (it == null) continue;
                            bool owned = false;
                            try { owned = GeneralHelper.IsItemOwned(it); } catch { }
                            if (owned) continue;
                            try { GeneralHelper.SetItemOwned(it, true); fixedOwn++; } catch { }
                        }
                    }
                    if (fixedOwn > 0)
                        Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 的产出有 " + fixedOwn
                                  + " 件没被标成玩家拥有（拖出去会被当野物品销毁、也不能合成）→ 已修正");
                }
            }
            catch { }

            // 还是什么都没有 → **不要消耗种子**：宁可让作物留在槽里，也不能让它凭空消失
            if (delivered <= 0 && !string.IsNullOrEmpty(harvestId))
            {
                try { seed.ModifyTag("GROWING_PROGRESS", s => s.Enable().SetInt(Math.Max(0, max - 1))); } catch { }
                Debug.LogWarning(Plugin.LogTag + " 水管水培：槽 " + index + " " + harvestId
                                 + " 收获无产出，种子留在槽里（进度回退 1）");
                return;
            }

            // ⚠ 2026-11-17（玩家「君可贱」：「水管水培的产物无法提取出来，偶尔还会吞种子」）：
            //   带 `.ReturnsSeeds()` 的作物（梦帽菇 dream_cap、咖啡豆等）原版收获时会**回种**
            //   （`PlantHarvest.Output` → 私有 `OutputOwnSeed`，PlantHarvest.cs:129-165），
            //   那一颗种子其实是「被消耗、同时补一颗回来」。如果收获管线走到我们 catch 的兜底分支
            //   （或产出斗满、溢出到船仓），回种那一步可能被跳过 —— 玩家看到的就是「种子被吞了」。
            //   这里做一次保险：只要作物声明 returnsSeeds，而产出斗里**没有**同 id 的种子，
            //   就自己补一颗（先进产出斗，放不下进物品栏），绝不静默吞种子。
            try
            {
                var plant2 = HydroponicHelper.GetPlant(seed);
                // ⚠ 2026-11-18（玩家「もう一度だけでいい」：营养果是不育的，却一直出种子、「种了14天还没消失」）：
                //   原版回种份数 = `SeedCopies(seed)`（PlantHarvest.cs:181-187）=
                //       (int)GetStatMultiplier(seed,"SEED_YIELD") + 掷骰子(小数部分)
                //   不育/贫瘠基因会把倍数压到 1 以下 → 原版基本不回种。我们**不能凭空补**，
                //   否则那颗种子会被 Pen 便利性优化的「水培自动补种」立刻种回槽里 → 作物永远收不完。
                float seedYield = 1f;
                bool yieldKnown = false;
                try { seedYield = PlantGeneticsHelper.GetStatMultiplier(seed, "SEED_YIELD"); yieldKnown = true; } catch { }
                if (pipelineRan)
                {
                    // 原版管线跑完了 → 回种份数已经由 `SeedCopies()` 决定（可能 0 颗），
                    // 我们不补、也不覆盖。这也是「不育作物不该有种子」的正解。
                }
                else if (plant2 != null && plant2.returnsSeeds && yieldKnown && seedYield < 1f)
                {
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 的 " + seed.identifier
                              + " 产种倍率 " + seedYield.ToString("0.###")
                              + "（不育/贫瘠）→ 按原版口径不回种，绝不凭空补种子");
                }
                else if (plant2 != null && plant2.returnsSeeds)
                {
                    bool gotSeedBack = false;
                    if (_output != null)
                    {
                        var kids = GraphUtils.FindAllChildrenType<GameItem>(_output);
                        if (kids != null)
                        {
                            foreach (var it in kids)
                            {
                                if (it == null) continue;
                                if (it.identifier == seed.identifier) { gotSeedBack = true; break; }
                            }
                        }
                    }
                    if (!gotSeedBack)
                    {
                        var back = MakeItem(seed.identifier);
                        if (back != null)
                        {
                            bool placed2 = false;
                            if (_output != null)
                            {
                                try
                                {
                                    _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                                    placed2 = GraphUtils.TryAcceptAll(_output, back) == 0;
                                }
                                finally { try { _output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { } }
                            }
                            if (!placed2)
                            {
                                try { ModHelper.MoveItemToInventory(back); } catch { }
                                try { placed2 = back.parentInventory != null; } catch { }
                            }
                            if (!placed2) { try { back.Destroy(); } catch { } }
                            Debug.LogWarning(Plugin.LogTag + " 水管水培：槽 " + index + " 的 " + seed.identifier
                                             + " 是回种作物（returnsSeeds），收获里没拿到回种 → 已补一颗（"
                                             + (placed2 ? "已放入" : "放置失败") + "）");
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：回种保险失败 " + e.Message); }

            // 多年生作物（荧光莓等）：种子不销毁，照原版 StartNextFruitingCycle 重置进入下一轮。
            // 顺序很关键：先把 PERENNIAL_ESTABLISHED_INT 置 1，再问 GetRequiredProgress ——
            // 那时它会走 GetRefruitBaseProgress，给出「已长成」的第二轮更短总量。
            bool perennial = false;
            try { perennial = HydroponicHelper.IsPerennial(seed); } catch { }

            if (perennial)
            {
                try
                {
                    int hp = 100;
                    try { hp = Math.Max(1, HydroponicHelper.GetStartingHealthPercent(seed)) * 100; } catch { }
                    seed.ModifyTag("PERENNIAL_ESTABLISHED_INT", s => s.Enable().SetInt(1));
                    seed.ModifyTag("PLANT_HEALTH_INT", s => s.Enable().SetInt(hp));
                    int nextRequired = required;
                    try { nextRequired = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed)); } catch { }
                    seed.ModifyTag("GROWING_PROGRESS", s => s.Enable().SetInt(0));
                    seed.ModifyTag("REQUIRED_PROGRESS", s => s.Enable().SetInt(nextRequired));
                    seed.ModifyTag("PROGRESS_ITEM_TARGET_TAG", s => s.Enable().SetInt(nextRequired));
                    Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 多年生收获 " + harvestId + " x" + made
                        + "，种子留在槽里，下一轮总量 " + nextRequired);
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：多年生重置失败，按一年生处理 " + e.Message);
                }
            }

            // 消耗种子：照原版 ContinueGrowing 的做法 —— 先解除这一件的取出限制（我们给槽加了
            // 生长中锁，item 级如果再卡住就 Destroy 不掉），再 Destroy。
            // ⚠ 2026-11-17（玩家「兲神下饭」日志：清空槽位失败 / 自动补种失败，异常 Message 是空的）：
            //   以前先 `MoveItemToTrash(seed)` 再判断 `slot.childItem != null` 去 `Destroy()`。
            //   那一步把种子挪进玩家垃圾桶本身就不对（一年生收完是「消耗掉」，不是丢垃圾），
            //   而且对象已经被挪走/或已销毁时再 Destroy 会抛出来，日志里只剩一句空 message。
            //   现在：只解掉取出限制，然后**直接 Destroy**，失败才退回垃圾桶；异常把类型也打出来。
            try { seed.mayInventoryRemoveItemFunc = (GameItem _i, GameInventory _g) => true; } catch { }
            // ⚠ 2026-11-18（Ephemeral 日志：`清空槽位失败 NullReferenceException：` 出现两次，
            //   message 是空的，看不到是哪一层）。改成「先垃圾桶、后 Destroy、最后强制校验」：
            //   垃圾桶那条是原版的移动接口，会把物品从槽里正常摘下来；Destroy 只作兜底。
            bool consumed = false;
            try
            {
                // ⚠ 原版顺序（HydroponicHelper.cs:306-310）：先解除取出限制，再**直接 Destroy**。
                //   我们之前反过来（先扔垃圾桶）等于把种子塞进玩家的垃圾桶，已经不是原版行为了；
                //   这里改回原版顺序，Destroy 失败才退回垃圾桶/物品栏兜底。
                try { seed.Destroy(); } catch (Exception e2) { LogConsumeError("Destroy", e2); }
                try { consumed = slot.childItem == null; } catch { consumed = false; }
                if (!consumed)
                {
                    try { ModHelper.MoveItemToTrash(seed); } catch (Exception e1) { LogConsumeError("垃圾桶", e1); }
                    try { consumed = slot.childItem == null; } catch { consumed = false; }
                }
                if (!consumed)
                {
                    // 还赖在槽里：再试一次原版移动接口，然后不管怎样都不要再动它
                    try { ModHelper.MoveItemToInventory(seed); } catch { }
                    try { consumed = slot.childItem == null; } catch { consumed = false; }
                }
                if (!consumed)
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：槽 " + index + " 的 " + seed.identifier
                                     + " 没能从槽里移除（下一轮会再收一次）");
            }
            catch (Exception e)
            {
                LogConsumeError("整体", e);
            }
            try
            {
                if (slot.childItem != null)
                    Debug.LogWarning(Plugin.LogTag + " 水管水培：种子没被消耗掉 " + seed.identifier
                                     + "（槽里还留着，下一轮会再收一次）");
            }
            catch { }

            // 自动补种（兼容 Pen 便利性优化 3829957165 的「水培自动补种」）：
            // 一年生作物收完后种子槽空着，如果产出区里有「自留种」（原版收获管线会把种子丢进产出区，
            // 例如咖啡豆），把它放回种子槽，行为和对原版水培机的自动补种一致。
            AutoReplant(index);

            // 收获完必须把这一槽的 mod data 记录清掉，并立刻落盘：
            // 否则老档回填逻辑（见 MigrateLegacySave）会把收获过的种子按旧进度再填回来，
            // 玩家就会「每天都能收一次、种子常驻」（0.9.355 修）。
            // 2026-11-17「不要冗余」：收获后不再写 mod data / 墓碑。
            // 槽现在是空的，这个状态由游戏存档跟着纸条一起保存；
            // SuppressRestoredCrops 因此永远不会命中墓碑（保留空转，删掉风险更大）。
            Debug.Log(Plugin.LogTag + " 水管水培：槽 " + index + " 成熟，" + seed.identifier + " → 收 " + harvestId
                      + " x" + delivered + "（水质 " + (purity2 / 100f).ToString("0.##") + "%）");
        }
    }
}
