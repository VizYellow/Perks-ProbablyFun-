using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 深空当铺 mod 入口。加载顺序（ModLoader.LoadModDll）：
    ///   Harmony.PatchAll(assembly)  →  mod.Init(manifest)  →  mod.OnEnable()
    /// 也就是 [HarmonyPatch] 类不用自己打补丁，框架已经打了。
    /// 停用时 OnDisable() 后 UnpatchAll。
    /// </summary>
    public class Plugin : IMod
    {
        public const string LogTag = "[DSP]";

        /// <summary>
        /// 2026-12-22 加载计时：静态构造在 `Activator.CreateInstance` 时执行，
        /// 早于 ModLoader 的 `harmony.PatchAll(assembly)`（顺序见 ModLoader.LoadModDll），
        /// 所以这里起动计时，OnEnable 第一行就能拿到「PatchAll + Init」的耗时。
        /// </summary>
        static Plugin() { LoadTiming.Begin(); }
        public const string ModId = "traits_probably_fun";
        /// <summary>与 ModLoader 主 Harmony 实例同 ID（"mod." + manifest.ID）：停用/信任暂停时 UnpatchAll(id) 才会把懒挂的补丁一并撤掉（2026-12-21 审查 P2-3）。</summary>
        public const string HarmonyId = "mod." + ModId;

        /// <summary>
        /// 旧 ID（0.9.195 及以前）。存档里那份 mod 数据是挂在这个 ID 下的
        /// （ModHelper 按 mod id 分区），所以读取时要做一次回落迁移（见 ModData.cs）。
        /// 另外这个字符串和工坊 mod「化学品净化器」(3832920196) 撞了 ID，
        /// 同名只能活一个，因此改成了新版 ID。
        /// </summary>
        public const string LegacyModId = "deep_space_pawnshop";

        public static ModManifest Manifest { get; private set; }
        public static string Folder { get; private set; }

        public void Init(ModManifest manifest)
        {
            Manifest = manifest;
            try
            {
                foreach (var m in ModLoader.Mods)
                {
                    if (m.Manifest != null && m.Manifest.ID == manifest.ID)
                    {
                        Folder = m.FolderPath;
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " folder lookup failed: " + e.Message);
            }

            DiagSwitch.Log(LogTag + " Init: " + manifest.ID + " v" + manifest.ModVersion + " folder=" + (Folder ?? "?"));
        }
        public void OnEnable()
        {
            LoadTiming.Flush("PatchAll+构造");   // 静态构造 → 此刻：PatchAll + mod.Init 的耗时
            DiagSwitch.Log(LogTag + " OnEnable");
            LoadTiming.Start("OnEnable");

            // ⚠ 下面每一步都单独 try/catch：OnEnable 里任何一处抛异常，
            // ModLoader 会直接把整个 mod 判成「Init failed」，后面所有钩子都订阅不上。
            // 开局专精 + 特质（越早注册越好：新游戏界面一打开就要看到）
            try { StartingOptions.Register(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 注册特质/专精失败 " + e.Message); }
            LoadTiming.Mark("注册特质/专精");

        try { TraitsProbablyFun.Trait34.LogDiag("OnEnable"); } catch { }
            // 选特质页的点数符号跟游戏内 tooltip 统一（只影响本 mod 的特质）
            try { PerkPointSign.Install(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 点数符号补丁失败 " + e.Message); }

            // 自建槽位（无人机口袋 / 水培种子槽）红框：确认两条补丁的目标方法都找得到
            try { SlotHighlightFix.SelfCheck(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 自建槽位自检失败 " + e.Message); }

            // 前助理：交易奖励补丁改成懒挂（目标方法在当前游戏版本缺失时不至于让整包 PatchAll 失败）
            try { FormerAssistant.InstallTradeBonusPatch(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 前助理补丁安装异常 " + e.Message); }

            // 物品加载兜底：同样懒挂（2026-11-25 巡查组整改：原来用 [HarmonyPatch] 属性块会被 PatchAll
            // 扫到，一旦 Directory<GameItem>.Create 签名变了/不存在，整包就被判 running=False）
            try { ItemLoadGuard.Install(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 物品加载兜底安装异常 " + e.Message); }
            LoadTiming.Mark("物品加载兜底");

            // 生鲜冷藏加价（F-02，2026-12-22）：改成挂在私有 ComposeItemValue 上，手工挂载 + 自检。
            try { FreshProduce.Install(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 生鲜冷藏加价安装异常 " + e.Message); }
            try { FreshProduce.SelfCheck(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 生鲜冷藏加价自检异常 " + e.Message); }
            LoadTiming.Mark("生鲜加价");

            // ✅ 补丁自愈：框架是用 `Harmony.PatchAll(assembly)` 一次性挂的，**任何一个**补丁类
            //   定不住目标（游戏版本变动 / 方法被删 / 重载变了）就会抛异常，**它之后的所有补丁全部不装**
            //   —— 玩家看到的就是「好像挺多特性都失效了」「拾荒无人机又只有 2 格」这种成片失效。
            //   这里扫一遍本程序集里所有 [HarmonyPatch] 类，把**还没挂上**的逐个单独补挂，
            //   每个都独立 try/catch。已经挂上的跳过（避免重复叠加）。只补不改，最坏情况是多打几条日志。
            try { PatchSelfHeal.Run(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 补丁自愈扫描异常 " + e.Message); }
            LoadTiming.Mark("补丁自检");

            // 设置页选项：界面放大开关（GameOptionRegistry 官方选项注册，显示在「显示」分区）
            try { ModOptions.Register(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 注册设置选项失败 " + e.Message); }

            // 原版 bug 兜底：水质文本被启动时的语言缓存死（系统语言≠游戏语言时水卖不掉）。
            // ⚠ 这里只登记「欠一次同步」，**不能真的去同步**：模组加载期本地化还没就绪，
            // 碰 WaterFeatureHelper / ItemConditionList 的静态字段会让它们的类型初始化永久失败
            // （玩家 2026-11-10 的 running=False 就是这个坑）。真正的同步在读档/开门/心跳里做。
            try { WaterLocaleFix.MarkPending(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " 水质文本登记失败 " + e.Message); }

            // 兜底的重试心跳：别的 mod 重建本地化表导致这一帧失败时，稍后自动补上
            try
            {
                var ticker = new GameObject("DSP_LocaleTicker");
                UnityEngine.Object.DontDestroyOnLoad(ticker);
                ticker.AddComponent<WaterLocaleTicker>();
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " 水质文本兜底：重试心跳挂载失败 " + e.Message);
            }

            // 天然酒窖 × Hydro Hooch 水培劣酒（workshop 3831094270）
            // ⚠ 故意不在这里挂：OnEnable 时本地化还没就绪，给**别的 mod 的类型**打补丁会触发它的
            // 静态构造；一旦它的静态构造碰本地化就会永久损坏（TypeInitializationException 会被缓存）。
            // 真正的挂载点：开门 / 读档（见 DeferredPatches.EnsureAll 与 HandleShutterOpened）。


            try { PresetSettings.Init(); } catch { }   // 开局预设：槽号数字设置项
            try { DiagSwitch.Init(); } catch (Exception e) { Debug.LogWarning(LogTag + " 诊断模式设置注册失败 " + e.Message); }   // 诊断模式开关（owner 2026-11-29）
            try
            {
            ModHook.OnNewGameStarted += StartingOptions.OnNewGame;
            ModHook.OnNewGameStarted += NeverEmptyHanded.ResetOnNewGame;   // 2026-12-21 审查 P2-2：新局也要清 _traveled
        // 水管水培：水管一旦解锁（不管是谁解锁的）就立刻补纸条，不等开门/结算
        ModHook.OnNetworkUpgradeUnlocked += HydroQuestion.OnNetworkUpgradeUnlocked;
        // 经销商职业电话：人脉网络买下酿酒/枪匠等行业项的那一刻就进电话簿，不等下次开门
        ModHook.OnNetworkUpgradeUnlocked += DistributorJobPhones.OnNetworkUpgradeUnlocked;
            ModHook.OnModItemDirectoryInit += HydroQuestion.OnItemDirectoryInit;
            ModHook.OnModItemDirectoryInit += NewPerks.OnItemDirectoryInit;   // 自建房纠纷选项图标（dsp_selfbuilt_dispute）
                        ModHook.OnModAssetsLoaded += HandleAssetsLoaded;
            ModHook.OnGameLoadedLate += HandleGameLoaded;
            ModHook.OnShutterOpenedLate += HandleShutterOpened;
            ModHook.OnCreateTooltipLate += HandleCreateTooltip;
            ModHook.OnGenerateCustomerVeryLate += StablePartnership.OnGenerateCustomerVeryLate;
        ModHook.OnGoingSleepLate += HandleGoingSleepLate;
            // 走私垃圾桶：存档前把「丢弃」格临时并进主格（读档节点 id 才不丢），存完放回
            ModHook.OnGameSaving += NoTrashDiscard.OnGameSaving;
            ModHook.OnGameSaved += NoTrashDiscard.OnGameSaved;
            // 贼不走空：离店/到达地点/回店各记一笔（这一趟物品数没变多 = 空手而归）
            ModHook.OnAfterhourArriveLate += NeverEmptyHanded.OnArrivedAtLocation;
            ModHook.OnReturningStoreLate += NeverEmptyHanded.OnReturnedStore;
            }
            catch (Exception e) { Debug.LogWarning(LogTag + " 钩子订阅失败 " + e.Message); }
            LoadTiming.Flush("OnEnable");
        }

        public void OnDisable()
        {
            try { ModHook.OnNewGameStarted -= StartingOptions.OnNewGame; } catch { }
            try { ModHook.OnNewGameStarted -= NeverEmptyHanded.ResetOnNewGame; } catch { }
        try { ModHook.OnNetworkUpgradeUnlocked -= HydroQuestion.OnNetworkUpgradeUnlocked; } catch { }
        try { ModHook.OnNetworkUpgradeUnlocked -= DistributorJobPhones.OnNetworkUpgradeUnlocked; } catch { }
            try { ModHook.OnModItemDirectoryInit -= HydroQuestion.OnItemDirectoryInit; } catch { }
            try { ModHook.OnModItemDirectoryInit -= NewPerks.OnItemDirectoryInit; } catch { }
                        try { ModHook.OnModAssetsLoaded -= HandleAssetsLoaded; } catch { }
            try { ModHook.OnGameLoadedLate -= HandleGameLoaded; } catch { }
            try { ModHook.OnShutterOpenedLate -= HandleShutterOpened; } catch { }
            try { ModHook.OnCreateTooltipLate -= HandleCreateTooltip; } catch { }
            try { ModHook.OnGenerateCustomerVeryLate -= StablePartnership.OnGenerateCustomerVeryLate; } catch { }
        try { ModHook.OnGoingSleepLate -= HandleGoingSleepLate; } catch { }
            try { ModHook.OnGameSaving -= NoTrashDiscard.OnGameSaving; } catch { }
            try { ModHook.OnGameSaved -= NoTrashDiscard.OnGameSaved; } catch { }
            try { ModHook.OnAfterhourArriveLate -= NeverEmptyHanded.OnArrivedAtLocation; } catch { }
            try { ModHook.OnReturningStoreLate -= NeverEmptyHanded.OnReturnedStore; } catch { }

            try
            {
                TraitIcons.Remove();
                ModHelper.RemoveStartingPerks(ModId);
                ModHelper.RemoveStartingScenarios(ModId);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " cleanup failed: " + e.Message);
            }

            DiagSwitch.Log(LogTag + " OnDisable");
        }

        /// <summary>贴图/本地化/音效装完之后才有 sprite，图标注册要在这里（以及 StartingPerkIconLoader.Start 的 Postfix）。</summary>
        private void HandleAssetsLoaded(LoadedMod mod)
        {
            if (mod == null || mod.Manifest == null || mod.Manifest.ID != ModId) return;
            LoadTiming.Start("资产加载");

            DiagSwitch.Log(LogTag + " assets: sprites=" + (mod.Sprites != null ? mod.Sprites.Count : -1)
                      + " textures=" + (mod.Textures != null ? mod.Textures.Count : -1)
                      + " locales=" + (mod.Localization != null ? mod.Localization.Count : -1)
                      + " sounds=" + (mod.Sounds != null ? mod.Sounds.Count : -1));

            // Init 时 LoadedMod 还没登记，拿不到目录；这里补上（贴图/本地化加载完一定拿得到）
            if (string.IsNullOrEmpty(Folder))
            {
                Folder = mod.FolderPath;
                DiagSwitch.Log(LogTag + " folder resolved: " + Folder);
            }

            TraitIcons.Register();
            LoadTiming.Mark("图标注册");
            LoadTiming.Flush("资产加载");
        }

        /// <summary>
        /// 每天开门时再确认一次网络升级解锁：
        /// PlayerStore.networkUpgrade 有可能在开局之后被重新初始化（state 被打回 1），
        /// EnsureUnlocks() 是幂等的，所以每天补一次最保险。
        /// </summary>
        private void HandleShutterOpened()
        {
            LoadTiming.Start("开门");
            try
            {
                try { DiagSwitch.AnnounceOnce("开门"); } catch { }
                // 诊断（仅诊断模式）：每天开门打一行「当前实际生效的 dsp 特质」，
                // 玩家反馈「没选某特质却出现某现象」时能直接看 startingPerks 里有没有它。
                if (DiagSwitch.Enabled)
                    DiagSwitch.Log("开门特质：dsp特质数=" + StartingOptions.ActivePerkCount()
                              + " [" + StartingOptions.ActivePerkIds() + "]");
                Safe("StartingOptions.EnsureUnlocks();", () => StartingOptions.EnsureUnlocks());
                Safe("Ecommerce.SetupAtStart();    // 开局奖励（每存档一次）+ 每日额外", () => Ecommerce.SetupAtStart());    // 开局奖励（每存档一次）+ 每日额外
                Safe("Ecommerce.AddDailyRequest();", () => Ecommerce.AddDailyRequest());
                // 知名恶棍：别的 mod 的预设负面特质可能晚于 OnNewGameStarted 才进列表，开门时补一次差额（幂等）
                // #85（2026-11-30）：`GrantAtStart` 里 `if (!Active) return;` 是静默的，玩家报「不给钱」时
                //   日志里一行都没有 —— 这里补一行门控诊断，便于下次直接看出「特质没生效」还是「算出差额 0」。
                if (DiagSwitch.Enabled)
                {
                    DiagSwitch.Log("知名恶棍：Active=" + NotoriousVillain.Active
                                   + " 特质=" + string.Join(",", NotoriousVillain.Describe()));
                }
                Safe("if (NotoriousVillain.Active) NotoriousVillain.GrantAtStart('开门补差');", () => { if (NotoriousVillain.Active) NotoriousVillain.GrantAtStart("开门补差"); });

                // 哥斯拉：周一开门时把「企业废弃物管理员」排到队首（新游戏第一天的 BeginDay
                // 早于特质注册，光靠 BeginDay 会漏掉）
                Safe("if (StartingOptions.Has(StartingOptions.PerkGodzilla)) Godzilla.OnGame", () => { if (StartingOptions.Has(StartingOptions.PerkGodzilla)) Godzilla.OnGameLoaded(); });

                // 肖申克：每天开门再确认一次 4×4、洞口放大、展示柜贴图（幂等）
                if (StartingOptions.Has(StartingOptions.PerkShawshank) || StartingOptions.Has(StartingOptions.PerkWallExpansion))
                {
                    Shawshank.ResizeHole();
                    Shawshank.GrowHoleVisual();
                    Shawshank.ApplyShowcaseSkin();
                }

                // 2026-12-18 owner：垃圾管道 / 走私垃圾桶都不再屏蔽清洁服务 —— 删掉了原来每天
                // 把 garbageLevel 强制归零的「自己打扫」遗留（那等于清洁服务的除脏效果形同虚设）。
                //
                // 旧存档迁移：以前带垃圾管道时我们在第 10 天挡掉了索耶的清洁服务介绍
                // （SkipJanitorIntroductionPatch），那份存档里 JANITORIAL_SERVICE 会永远
                // introduced=false / unlocked=false。现在改成补解锁，否则玩家读老档仍然没有清洁服务。
                // 新开档照常走第 10 天的介绍剧情，不会命中这里。
                try
                {
                    if (StartingOptions.Has(StartingOptions.PerkOnDump))
                    {
                        var jan = StoreService.GetJanitorialService();
                        var data = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientData : null;
                        int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                        bool sawyerDead = data != null && data.isSawyerDead;
                        if (jan != null && !jan.introduced && !sawyerDead && today > 10 && !StartingPerk.IsSawyerCrew())
                        {
                            jan.introduced = true;
                            jan.unlocked = true;
                            DiagSwitch.Log(Plugin.LogTag + " 清洁服务：旧存档补解锁（第 " + today
                                      + " 天，已过第 10 天介绍日）");
                        }
                    }
                }
                catch { }
                // 碰头房：每天开门再确认一次主物品栏高度（幂等）
                Safe("MeetingRoom.Apply();", () => MeetingRoom.Apply());
                Safe("HugeStorage.Apply();", () => HugeStorage.Apply());
                Safe("Curator.Ensure('开门');", () => Curator.Ensure("开门"));

                // 自建房：每天开门再复算一次夜间服务价格（幂等、廉价）
                // 建在垃圾场上：垃圾桶物件可能比读档晚生成，每天开门再确认一次（幂等，顺带重挂被覆盖的回调）
                Safe("if (StartingOptions.Has(StartingOptions.PerkOnDump)) BuiltOnDump.Ensur", () => { if (StartingOptions.Has(StartingOptions.PerkOnDump)) BuiltOnDump.EnsureHook(); });
                Safe("ThousandMiles.EnsureBackHook();   // 千千静听：内柜台「放上去立刻挂 5% 标签」钩子（幂等）", () => ThousandMiles.EnsureBackHook());   // 千千静听：内柜台「放上去立刻挂 5% 标签」钩子（幂等）
                // 没有垃圾：每天开门补挂一次垃圾桶过滤（原版会重赋值那个回调）
                // 夏威夷之旅：还没注入过的存档，开门这天补上（读档/StartNewGame 都失手的兜底），然后通知一次
                try { HawaiiTraining.EnsureInjectedAtDay("开门"); } catch { }
                try { HawaiiTraining.AnnounceIfPending("开门"); } catch { }
                // 「星」际迷航：同一套兜底 + 通知（幂等，靠 mod data 标记）
                try { Startrak.EnsureInjectedAtDay("开门"); } catch { }
                try { Startrak.AnnounceIfPending("开门"); } catch { }
                // 百万大军 / 梵妮莎：AugHelper 那两处只能懒挂（静态构造会碰本地化），顺带做一次上门调度
                try { Vanessa.EnsurePatches("开门"); } catch { }
                try { Vanessa.Schedule("开门"); } catch { }
                // 散光（#105）：特质被移除后把放大镜视野基线自愈（老版本直接写 cam.orthographicSize，
                // 会把 LetterboxManager 的 baseOrtho 弄歪，并随存档复活）
                try { Presbyopia.OnStoreOpened(); } catch { }
                // 百万大军：改造体狂潮当天的人数补塞。原版 clientStack 不进存档
                // （StoreClientManager.cs:7-8），BeginDay 只在睡觉时跑一次，读档后不会重跑
                // → 玩家报「在有改造人的当日 sl 之后就没有改造人了」，这里在开门时补一次。
                try { TheyreMillions.EnsureAtShutterOpen("开门"); } catch { }
                // 厂商副业：开门时补排上一轮「还没轮到就被换天丢掉」的第二次上门（幂等）
                try { Byproduct.EnsurePendingSecondVisits("开门"); } catch { }
                // 配给站分站：**开局第一天不会走一次 BeginDay**（BeginDay 只在结束当天时被调，
                // 见 `RationBranch.EnsureScheduled` 注释），只挂 BeginDay 会让「第一周的周一」
                // 永远排不到送货员（玩家 2026-12-14 报「第一周不来人」）。开门补排一次，幂等。
                try { RationBranch.EnsureScheduled("开门"); } catch { }
                // 9-ELEVEn：开门时补发自动售货机+售水机（开局场景没就绪会延迟到这时，幂等）
                try { NineEleven.Ensure("开门"); } catch { }
                // 流水线 / 故障机器：开局发设备；开局那一刻没就绪或没放下 → 开门再补（按已发件数幂等）
                try { Pipeline.GrantAtStart("开门"); } catch { }
                try { DefectMachine.GrantAtStart("开门"); } catch { }
            // ⚠ 2026-11-23 bug：这里原来用 `Has(PerkNewWorld)` 把 Ensure 整个挡掉了 ——
            // 没选这个特质的档就再也不会刷新 `NewWorld.ActiveCached`（进程级静态），
            // 同一进程里前面玩过带特质的档，后一个档没选也会继续把治安部叫成仁爱部。
            // 现在无条件调，由 Ensure 自己决定「改名」还是「改回去」。
            try { NewWorld.Ensure("开门"); } catch { }
                Safe("if (StartingOptions.Has(StartingOptions.PerkNoTrash)) NoTrashFilter.En", () => { if (StartingOptions.Has(StartingOptions.PerkNoTrash)) NoTrashFilter.EnsureHook(); });
                // ⚠ 2026-12-14：**走私暗格的改造本身也要每次开门重挂**。
                //   垃圾桶物件在读档 / 换场景时会被重建（`EmporiumEntry.AddAlwayItems()`，
                //   `EmporiumEntry.cs:1126`），新桶的库存是全新的 `GameGridInventory`，
                //   而 `InitSmugglerBay` 挂的隐藏 / 拒收属性**跟着旧库存走**。
                //   原来只在 `OnNewGame` 与「雄星壮志」发牌时改造一次 ⇒ 读档之后
                //   桶就不再是暗格了（不隐藏、照常被盘查、照常被清洁服务清空）。
                //   改造函数是幂等的（属性赋值型），重复调用无副作用。
                if (StartingOptions.Has(StartingOptions.PerkNoTrash))
                    StartingOptions.RestoreSmugglerBay("开门");
                // 没有垃圾：收掉 0.9.447 及以前自己加的 5 信用点「地下交易」服务行（旧存档会带下来）
                if (StartingOptions.Has(StartingOptions.PerkNoTrash))
                    PerkPatches.RetireLegacyUndergroundService("开门");
                // 没有垃圾：垃圾桶暗格 + 「地下交易」夜间开关（默认关，开清洁服务才能开）
                Safe("if (StartingOptions.Has(StartingOptions.PerkNoTrash)) UndergroundTrade", () => { if (StartingOptions.Has(StartingOptions.PerkNoTrash)) UndergroundTradeService.EnsureSetup("开门"); });
                // 稳定合作：夜间服务里的开关（默认开，关掉就退回电话下单）
                Safe("if (StartingOptions.Has(StartingOptions.PerkStablePartnership)) Stable", () => { if (StartingOptions.Has(StartingOptions.PerkStablePartnership)) StablePartnershipToggle.EnsureSetup("开门"); });
                // 水管水培：物品 id 可能比 mod 加载得晚，每次开门尝试注册 + 确保手上有一件水培槽（幂等）
                // 开箱者：开局那个随机物资箱如果因为塞不下没发出去，每天开门补一次
                Safe("CrackerScenario.RetryPendingCrate();", () => CrackerScenario.RetryPendingCrate());
            Safe("CrackerBuddy.OnDayStart();   // 开箱者剧情：开箱狂人每周（7 天）上门卖 1 个箱子", () => CrackerBuddy.OnDayStart());   // 开箱者剧情：开箱狂人每周（7 天）上门卖 1 个箱子
                Safe("CrackerScenario.RepairEmptyCrates('开门');   // 补装满箱：只补还锁着的空箱子", () => CrackerScenario.RepairEmptyCrates("开门"));   // 补装满箱：只补还锁着的空箱子
                Safe("WaterVending.Ensure('开门');        // 自动售水机：解锁售货机 + 每格装一颗 20L 水箱", () => WaterVending.Ensure("开门"));        // 自动售水机：解锁售货机 + 每格装一颗 20L 水箱
                Safe("LuckySupply.Ensure('开门');        // 幸运补给：每周乔治奥带幸运药水 + 杂货上门", () => LuckySupply.Ensure("开门"));        // 幸运补给：每周乔治奥带幸运药水 + 杂货上门
                Safe("SundayBlessing.Reconcile('开门');", () => SundayBlessing.Reconcile("开门"));
                Safe("SundayBlessing.EnsureFoodBankBuyer('开门');", () => SundayBlessing.EnsureFoodBankBuyer("开门"));
                try { Trait34.LogDiag("开门"); } catch { }
                // 瘾君子（owner 2026-11-28 口径：只在开局生效一次）：开门只打诊断，不再补发
                try { Addict.LogPointState("开门诊断"); } catch { }
                // 经销商：额外设备「储藏区」；开局那一刻可能还没生成，这里补（只发储藏区，不再带四家样品）
                Safe("StartingOptions.GrantDistributorStorageBay('开门');", () => StartingOptions.GrantDistributorStorageBay("开门"));
                // 2026-12-19 玩家「青青草原慢羊羊」报开门卡顿：这两个清理各做两次全店 BFS（合计 4 次），
                // 原来无条件执行，没选水管水培 / 不是开箱者的档也跑。它们只处理旧水培槽和开箱者旧「?」占位，
                // 与其它特质无关 → 只在相关档里执行，避免每次开门都对全店图做无谓遍历。
                if (StartingOptions.Has(StartingOptions.PerkHydroQuestion) || CrackerScenario.IsCurrent())
                {
                    HydroQuestion.CleanupLegacyRack();   // 清掉 0.9.314 遗留的「水培槽」物品（owner 不要这个物件）
                    HydroQuestion.CleanupDummyItems();   // 清掉 identifier 为空的「?」占位物品
                }
                // 水管水培：种子如果开局没塞进去（放不下），每天开门继续补
                if (StartingOptions.Has(StartingOptions.PerkHydroQuestion))
                {
                    HydroQuestion.EnsureSeeds();
                    HydroQuestion.EnsureSlots();
                    HydroQuestion.MigrateLegacySave("开门");   // 幂等：已迁移过就只做清理
                    // owner 2026-12-07：种子可以直接拖到「水龙头 / 纸条」上（不只是水培窗口里的槽）
                    try { HydroQuestion.EnsureDropTargets("开门"); } catch { }
                    HydroQuestion.SuppressRestoredCrops("开门");   // 清掉被存档还原回来的、已经收过的作物
                    CalendarGuard.SanitizeEvents("开门", true);   // 日历守护：把事件管理器里的坏数据清干净（防“日历打不开 + UI 错位”）
                    HydroQuestion.AuditSpilledCrops("开门");   // 只打日志：作物不该出现在物品栏/后仓/柜台
                    if (StartingOptions.Has(StartingOptions.PerkNoQuestions)) NewPerks.ApplyCleanSlate();   // 莫问来路：每天再扫一遍兜底
                }

                // ⚠ 2026-11-14 修：这一行原来写在**水管水培的 if 块里面**，导致「没选水管水培的玩家」
                // 永远挂不上这批懒挂补丁（诗纸条改写 / 报纸熔炉 / 水质文本 / 负责的掮客 / 风云际会 /
                // 盘查行贿探针 / 点数符号 / 天然酒窖 / 状态播报兼容）。玩家 GER-Tirpitz 报的
                // 「诗人纸条奢侈品词条又不生效了」就是这个：没有水管水培 → `PoetAdmirer.CreateNotePatch`
                // 从来没装上 → `CreateSecretAdmirerNote` 的 Postfix 不存在。
                // 它本身是幂等的（`_allDone` + 每个子安装各自幂等），所以放在 if 外面、每天开门补一次。
                Safe("DeferredPatches.EnsureAll('开门');", () => DeferredPatches.EnsureAll("开门"));
                // 令人心疼的话费：把上一趟没送完的 +50% 货补上（同一天重排第二趟 / 换天直接进主物品栏）
                try { PhoneFrugal.RecoverPending("开门"); } catch (Exception e) { Debug.LogWarning(LogTag + " 高昂话费：开门补送失败 " + e.Message); }

                Safe("if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.Ensur", () => { if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.EnsureServiceCosts(); });
                // 自建房：开局那趟「乔·王尔德上门」排队列表不进存档，开门时兜底补一次（幂等）
                Safe("if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.Ensur", () => { if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.EnsureWildDeedVisit("开门"); });

                // 报亭：每天开门确认一次「报纸配送」在服务表里（幂等）
                Safe("if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) Newspaper", () => { if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) NewspaperStand.EnsureSetup(); });

                // 水质文本：每天开门再对一次语言（廉价、幂等）
                Safe("WaterLocaleFix.EnsureSynced();", () => WaterLocaleFix.EnsureSynced());
                Safe("WaterLocaleFix.RepairDamagedSaves('同步后复检');", () => WaterLocaleFix.RepairDamagedSaves("同步后复检"));

                // 天然酒窖 × Hydro Hooch：那边可能比我们晚加载，每天补一次安装（幂等）
                Safe("CompatHydroHooch.EnsureInstalled();", () => CompatHydroHooch.EnsureInstalled());

                // 暴力破拆：委托已不挂，无需补挂（原 RehookOwned 空实现已删）
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " HandleShutterOpened failed: " + e.Message);
            }
            LoadTiming.Flush("开门");
        }

        /// <summary>入睡时：消息灵通把次日事件写进夜间报告。</summary>
        private void HandleGoingSleepLate()
        {
            try { ForeKnowledge.OnSleep(); }
            catch (Exception e) { Debug.LogWarning(LogTag + " HandleGoingSleepLate failed: " + e.Message); }
        }

        /// <summary>物品 tooltip：报纸补两行"助熔剂 / 合成酵母"的用途说明。</summary>
        private void HandleCreateTooltip(RichTextBuilder builder, GameItem item)
        {
            try
            {
                NewspaperRecipe.AppendTooltipLines(builder, item);
                HydroQuestion.AppendTooltipLines(builder, item);   // 水培改造进度（照原版可改造机器的提示）
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " HandleCreateTooltip failed: " + e.Message);
            }
        }

        /// <summary>单项隔离包装：一个收尾步骤抛异常，不打断后面的步骤（2026-12-21 审查 P2-5）。</summary>
        private static void Safe(string name, Action action,
            [System.Runtime.CompilerServices.CallerMemberName] string caller = null)
        {
            try { action(); }
            catch (Exception e)
            {
                // 2026-12-22 债 LC-6：默认仍是一行（不刷屏）；诊断模式打开时附完整 ToString()
                // —— MissingMethodException / TypeInitializationException 的根因只在堆栈/内层里。
                // 另：name 在多处重名（如 NewPerks.Ensure… 出现 3 次）→ 用 CallerMemberName 加调用者前缀，
                // 一眼看出是「读档」还是「开门」那一步失败的。
                string detail;
                try { detail = DiagSwitch.Enabled ? "\n" + e.ToString() : e.Message; }
                catch { detail = e.Message; }
                Debug.LogWarning(LogTag + " [" + caller + "] " + name + " 失败（已跳过，继续后续步骤）: " + detail);
            }
        }

        /// <summary>读档完成后：电话簿等容器可能被重建，补注册一次前助理的联系人。</summary>
        private void HandleGameLoaded()
        {
            LoadTiming.Start("读档");
            try
            {
                // 2026-12-22 债 P3-1：上次补丁自检若有失败类（或半途返回），这里再试一次；成功后会自己锁死。
                try { PatchSelfHeal.Run(); } catch (Exception e) { Debug.LogWarning(LogTag + " 补丁自检重试异常 " + e.Message); }
                Safe("ShutterLockGuard.NoteGameLoaded();", () => ShutterLockGuard.NoteGameLoaded());
                // 老档幂等迁移（owner 2026-11-29）：读档完成后跑一次，失败不阻断读档
                try { SaveMigrations.RunAll("读档"); } catch (Exception e) { Debug.LogWarning(LogTag + " 老档迁移调用失败 " + e.Message); }
                try { DiagSwitch.AnnounceOnce("读档"); } catch { }
                // 2026-11-29 P1：读档后先复位对账快照再重建基准，避免同进程换档算出虚假 delta 污染恩惠
                Safe("WildRation.ResetSession(); WildRation.Ensure(\"读档\");", () => { WildRation.ResetSession(); WildRation.Ensure("读档"); });
                // 夏威夷之旅：老存档（用旧版本选的这个特质）也要补上那 3 个随机特质。
                // 幂等：mod data 标记 dsp_hawaii_injected 记录过就不再加。
                try { HawaiiTraining.InjectIfNeeded("读档"); } catch { }
                try { HawaiiTraining.AnnounceIfPending("读档"); } catch { }
                // 「星」际迷航：读档同样补一次（老存档 / 注入时点没赶上）
                try { Startrak.RepairGrantedDefs("读档"); } catch { }
                try { Startrak.InjectIfNeeded("读档"); } catch { }
                try { Startrak.AnnounceIfPending("读档"); } catch { }
                try { Vanessa.EnsurePatches("读档"); } catch { }
                // 散光（#105）：读档时若特质已不在，把被我们改歪的放大镜视野基线拉回原值
                try { Presbyopia.OnGameLoaded(); } catch { }
                // 梵妮莎：读档后队列是空的，清掉「今天已排过」的内存标记
                Safe("Vanessa.ResetSession();", () => Vanessa.ResetSession());
                // 百万大军：读档后等待队列是空的（clientStack 不进存档），清掉内存里的「今天已塞」标记
                Safe("TheyreMillions.ResetSession();", () => TheyreMillions.ResetSession());
                // 厂商副业：读档后清掉「今天已安排过第二次上门」等内存集合（同进程读档不会重建进程）
                Safe("Byproduct.ResetSession();", () => Byproduct.ResetSession());
                // 双向选择：读档后清掉「今天成交过的顾客实例 / 补进来的顾客」两个进程级静态集合
                // （2026-12-14 深审 P2：旧实例引用跨档残留会误判成交/误清队列）
                Safe("MutualChoice.ResetSession();", () => MutualChoice.ResetSession());
                // 万能液体：`_attached` 是 HashSet<GameItem>（按引用比较），旧档实例跨档残留纯属泄漏
                Safe("UniversalLiquid.ResetSession();", () => UniversalLiquid.ResetSession());
                // 嗅觉敏锐：一次性诊断集合（每局每种原因一条）换档复位，否则第二份玩家日志没有证据
                Safe("KeenNose.ResetSession();", () => KeenNose.ResetSession());
                // 有烟同享：按顾客记账的十来个静态集合/字典（无上限、无整体清理）换档复位
                Safe("SharedCigarette.ResetSession();", () => SharedCigarette.ResetSession());
                // 千千静听 / 吸血鬼：内柜台回调钩子持有的是上一档的 backInvinvElement 实例
                Safe("ThousandMiles.ResetSession();", () => ThousandMiles.ResetSession());
                Safe("Vampire.ResetSession();", () => Vampire.ResetSession());
                // 2026-12-21 审查 P2-2：下面这些 ResetSession 之前只在 OnNewGame 调，读档不调 →
                // 同进程换档会把上一份的静态标记带过来（哥斯拉白送 +3 夜间行动、贼不走空白给 +15…）。
                Safe("Godzilla.ResetSession();", () => Godzilla.ResetSession());
                Safe("NeverEmptyHanded.ResetSession();", () => NeverEmptyHanded.ResetSession());
                Safe("WildLover.EventFavorPatch.ResetSession();", () => WildLover.EventFavorPatch.ResetSession());
                Safe("Speculator.ResetSession();", () => Speculator.ResetSession());
                Safe("HarshBargain.ResetSession();", () => HarshBargain.ResetSession());
                Safe("Silvertongue.ResetSession();", () => Silvertongue.ResetSession());
                Safe("PatienceLimit.ResetSession();", () => PatienceLimit.ResetSession());
                Safe("HeroHistory.ResetSession();", () => HeroHistory.ResetSession());
                Safe("ForeKnowledge.ResetSession();", () => ForeKnowledge.ResetSession());
                // 2026-12-22 债 SS-1 / SS-3：这两处以前**根本没接入读档复位排**。
                //   拾荒无人机：`_row/_window/_pocket1..4` 等 static 持实体，换档后 `_row != null`
                //   会让「重试接管」永久早退（4 口袋不重建）；风云际会：`_reported/_shotAt` 持商店实体。
                //   必须在下面 `ScavDronePockets.OnGameReady()` 之前复位，否则判定用的是上一档的窗口。
                Safe("ScavDronePockets.ResetSession();", () => ScavDronePockets.ResetSession());
                Safe("GatheringStorm.ResetSession();", () => GatheringStorm.ResetSession());

                // 厂商副业：换天/读档把还没轮到的第二次上门丢掉后，读档时补排（幂等，货到即清标记）
                try { Byproduct.EnsurePendingSecondVisits("读档"); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 厂商副业：读档补排失败 " + e.Message); }
                // 配给站分站：读档补排（队列不进存档，周一/周日的人会丢；幂等）
                try { RationBranch.EnsureScheduled("读档"); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：读档补排失败 " + e.Message); }
                // 9-ELEVEn：读档补发自动售货机+售水机（幂等）
                try { NineEleven.Ensure("读档"); } catch { }
            // 无条件调（理由同「开门」那处）：没选特质的档也要靠这里把缓存刷成 false、把名字改回去。
            try { NewWorld.Ensure("读档"); } catch { }
                // ⚠ 2026-11-17（玩家「盖欧露易丝」：「在改造人大军的改造体狂潮也会读档导致专属 NPC
                //   和多出来的改造人也消失」）：`clientStack`（等待队列）不进存档，读档后队列是空的；
                //   以前只在**开门**那一刻补排，所以「开门之后再存档、读回来」的那种读档永远补不上 ——
                //   那一天她就再也不来了。
                //   这里在读档流程里**立刻**补排一次：两个函数都靠内存标记去重
                //   （`_firstQueuedDay` / `_merchantQueuedDay` / `_spawnedDay`，刚被 ResetSession 清掉），
                //   所以补排后当天再开门也不会重复塞人。
                try { Vanessa.Schedule("读档"); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：读档补排失败 " + e.Message); }
                // 水管水培：旧档产出补「玩家拥有」标记（否则拖不出来 / 拖出来被销毁 / 不能合成）
                try { HydroQuestion.RepairProduceOwnership("读档"); } catch { }
                // 垃圾桶「放不进去」诊断（只记日志，不改行为）
                try { TrashDropDiag.EnsureHook("读档"); } catch { }
                try { TheyreMillions.EnsureAtShutterOpen("读档"); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 百万大军：读档补塞失败 " + e.Message); }
                // 令人心疼的话费：读档后补送上一趟没送完的货（clientStack 不进存档，第二趟会丢）
                try { PhoneFrugal.RecoverPending("读档"); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 高昂话费：读档补送失败 " + e.Message); }
                Safe("if (StartingOptions.Has(StartingOptions.PerkFormerAssistant)) FormerAs", () => { if (StartingOptions.Has(StartingOptions.PerkFormerAssistant)) FormerAssistant.OnGameLoaded(); });
                // 水管水培：读档补一次种子 + 补挂种子槽（都有幂等标记）
                // 同上（开门处）：只给相关档跑，别让无关档读档 / 开门时白白扫 4 遍全店图。
                if (StartingOptions.Has(StartingOptions.PerkHydroQuestion) || CrackerScenario.IsCurrent())
                {
                    HydroQuestion.CleanupLegacyRack();   // 清掉 0.9.314 遗留的「水培槽」物品（owner 不要这个物件）
                    HydroQuestion.CleanupDummyItems();   // 清掉 identifier 为空的「?」占位物品
                }
                if (StartingOptions.Has(StartingOptions.PerkHydroQuestion))
                {
                    HydroQuestion.OnSaveSessionStart("读档");   // 一局最多尝试建一张纸条
                    HydroQuestion.EnsureTap();
                    HydroQuestion.EnsureSeeds();
                    HydroQuestion.EnsureSlots();
                    // 老存档迁移：把 0.9.319 及以前挂在龙头上的窗口 / mod data 搬进档案箱纸条（幂等）
                    HydroQuestion.MigrateLegacySave("读档");
                    HydroQuestion.SuppressRestoredCrops("读档");
                    // 读档对账（玩家「纸盒里的纸杯」2026-11-16：读档后点水管是空窗口、从说明书能看到种子却不生长）：
                    // 把「我缓存的窗口」和「物品自带的窗口」对齐，并把槽位/产出斗状态原样打进日志。
                    HydroQuestion.ReconcileAfterLoad("读档");
                    CalendarGuard.SanitizeEvents("读档", true);   // 日历守护：读档后清事件管理器坏数据
                }
                // ⚠ 同上：懒挂补丁不能只在「有水管水培」时安装（原来这一行在 if 块里，
                //   没选水管水培的玩家因此拿不到诗人纸条/报纸熔炉/水质文本/掮客/风云际会/盘查探针 等补丁）。
                Safe("DeferredPatches.EnsureAll('读档');", () => DeferredPatches.EnsureAll("读档"));
                // 拾荒无人机：读档是官方生命周期点，这时特质一定已生效 —— 判一次夜间多口袋
                Safe("ScavDronePockets.OnGameReady();", () => ScavDronePockets.OnGameReady());
                if (StartingOptions.Has(StartingOptions.PerkOnDump))
                {
                    // 建在垃圾场上：暂存垃圾的货架不进存档，读档必须重置，否则会留着上一局的死引用
                    BuiltOnDump.ResetSession("读档");
                    BuiltOnDump.EnsureHook();
                }
                Safe("ThousandMiles.EnsureBackHook();   // 千千静听：内柜台「放上去立刻挂 5% 标签」钩子（幂等）", () => ThousandMiles.EnsureBackHook());   // 千千静听：内柜台「放上去立刻挂 5% 标签」钩子（幂等）
                // 随叫随到：`clientStack` 不落盘（StoreClientManager.cs:7-8），读档后上一局的在途商人引用/天号
                // 全部作废，不清就会把当天第二通电话误顺延到明天（审计 2026-11-27 #41）
                Safe("SummonAnytime.OnGameLoaded();", () => SummonAnytime.OnGameLoaded());
                // 知名恶棍：金额账本随存档走，这里只复位内存缓存（静态字段读档后会留着上一局的值）
                Safe("NotoriousVillain.OnGameLoaded();", () => NotoriousVillain.OnGameLoaded());
                // 迟滞市场：读档后把「已过首日但存档里还记着减半」的事件还原
                Safe("LaggingMarket.ReconcileAfterLoad();", () => LaggingMarket.ReconcileAfterLoad());
                // 囤货居奇 #42：读档后给店内物品补贴事件特征（实价链只认物品上的特征）
                Safe("Trait34.OnGameLoaded();", () => Trait34.OnGameLoaded());
                // 没有垃圾：垃圾桶（走私暗格化）拒收存储类道具（照抄原版走私暗格判定）
                Safe("if (StartingOptions.Has(StartingOptions.PerkNoTrash)) NoTrashFilter.En", () => { if (StartingOptions.Has(StartingOptions.PerkNoTrash)) NoTrashFilter.EnsureHook(); });
                // ⚠ 2026-12-14：读档是**必须重挂暗格改造**的场景 —— 读档会重建垃圾桶物件，
                //   新桶的库存是全新实例，`InitSmugglerBay` 的属性不会跟着过来。
                //   不补这一步，读档后桶就不再是走私暗格（详见开门那处注释）。
                if (StartingOptions.Has(StartingOptions.PerkNoTrash))
                    StartingOptions.RestoreSmugglerBay("读档");
                // 没有垃圾：读档后服务表是重建的，补挂「地下交易」开关（默认关）
                Safe("if (StartingOptions.Has(StartingOptions.PerkNoTrash)) UndergroundTrade", () => { if (StartingOptions.Has(StartingOptions.PerkNoTrash)) UndergroundTradeService.EnsureSetup("读档"); });
                // 稳定合作：读档后服务表重建，补挂开关
                Safe("if (StartingOptions.Has(StartingOptions.PerkStablePartnership)) Stable", () => { if (StartingOptions.Has(StartingOptions.PerkStablePartnership)) StablePartnershipToggle.EnsureSetup("读档"); });
                if (StartingOptions.Has(StartingOptions.PerkNoTrash))
                    PerkPatches.RetireLegacyUndergroundService("读档");
                Safe("if (StartingOptions.Has(StartingOptions.PerkSnackAddiction)) SnackAddi", () => { if (StartingOptions.Has(StartingOptions.PerkSnackAddiction)) SnackAddiction.ResetForLoadedGame(); });
                // 碰头房：读档后主物品栏可能被原版重建成 24×10，再压一次（幂等；只动行数，兼容减少列数的特质）
                Safe("MeetingRoom.Apply();", () => MeetingRoom.Apply());
                Safe("HugeStorage.Apply();", () => HugeStorage.Apply());
                Safe("Curator.Ensure('读档');", () => Curator.Ensure("读档"));
                try { if (StartingOptions.Has(StartingOptions.PerkKickTheMonkey)) RehabKickMonkey.RefreshAfterLoad("读档"); } catch { }
                // 赛博精神病：老存档可能把「赛博精神病」原样带进了局内（旧版替换没生效），读档时洗掉
                Safe("Cyberpsychosis.OnGameLoaded();", () => Cyberpsychosis.OnGameLoaded());
                Safe("TrashcanText.Refresh();", () => TrashcanText.Refresh());
                Safe("if (StartingOptions.Has(StartingOptions.PerkShawshank) || StartingOpti", () => { if (StartingOptions.Has(StartingOptions.PerkShawshank) || StartingOptions.Has(StartingOptions.PerkWallExpansion)) Shawshank.OnGameLoaded(); });
                // ⚠ 2026-12-16 可靠性深检：**无条件**对账一次肖申克标记。
                //   玩家可能用心灵重编程器把「肖申克的救赎 / 墙洞扩建」摘掉，而 `FlagKey` 只写不清
                //   ⇒ 墙洞会继续当展示柜、继续吸引顾客（特质没了但效果还在）。
                //   `SyncFlags()` 按当前特质持有情况重写两个标记，无特质时就是清掉它们。
                try { Shawshank.SyncFlags(); } catch { }
                // 鼠患：读档后服务表是重建的，补挂「捕鼠人」+ 清洁费 +10（都有幂等标记）
                // 哥斯拉：周一送货改在开店那一刻送（新游戏第一天的 BeginDay 早于特质注册，会漏）
            Safe("if (StartingOptions.Has(StartingOptions.PerkGodzilla)) Godzilla.OnGame", () => { if (StartingOptions.Has(StartingOptions.PerkGodzilla)) Godzilla.OnGameLoaded(); });
            Safe("if (StartingOptions.Has(StartingOptions.PerkRatInfestation)) RatInfest", () => { if (StartingOptions.Has(StartingOptions.PerkRatInfestation)) RatInfestation.EnsureSetup(); });
            // 仇家：读档后服务表重建，补挂「专业人士」
            Safe("if (StartingOptions.Has(StartingOptions.PerkVendetta)) Vendetta.Ensure", () => { if (StartingOptions.Has(StartingOptions.PerkVendetta)) Vendetta.EnsureSetup(); });
            // 报亭：读档后服务表重建，补挂「报纸配送」
            Safe("if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) Newspaper", () => { if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) NewspaperStand.EnsureSetup(); });
            // 报亭：读档后对账报纸批次（工坊反馈：额外报纸重进存档后不生效）
            Safe("if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) Newspaper", () => { if (StartingOptions.Has(StartingOptions.PerkNewspaperStand)) NewspaperStand.OnGameLoaded(); });
            // 禁酒令：读档后把存量酒水补成中级违禁品
            Safe("if (StartingOptions.Has(StartingOptions.PerkProhibition)) Prohibition.", () => { if (StartingOptions.Has(StartingOptions.PerkProhibition)) Prohibition.SweepOwned("读档"); });
            // 万能液体：读档后把存量努特加补上「当工具用」的那三个委托
            Safe("if (StartingOptions.Has(StartingOptions.PerkUniversalLiquid)) Universa", () => { if (StartingOptions.Has(StartingOptions.PerkUniversalLiquid)) UniversalLiquid.SweepOwned("读档"); });
            // 水管水培：#29 营养片改造委托不进存档，读档后要把存量的补挂一遍（同 #19 万能液体）
            if (StartingOptions.Has(StartingOptions.PerkHydroQuestion))
            {
                try { HydroQuestion.SweepTablets("读档"); } catch { }
            }
            // 昭昭天命：读档后把「幸运=天数（封顶50）」对账一次（换天没跑到的场景）
            Safe("if (StartingOptions.Has(StartingOptions.PerkManifestDestiny)) Manifest", () => { if (StartingOptions.Has(StartingOptions.PerkManifestDestiny)) ManifestDestiny.Reconcile("读档"); });
            // 第三新东京市：读档后把房租 ×1.5 对账一次
            Safe("if (StartingOptions.Has(StartingOptions.PerkTokyo3)) Tokyo3.EnsureRent", () => { if (StartingOptions.Has(StartingOptions.PerkTokyo3)) Tokyo3.EnsureRentScaled("读档"); });
                // 自建房：夜间服务按「基础价×2」重算（读档后服务表是重建的，必须复算）
                Safe("if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.Ensur", () => { if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) NewPerks.EnsureServiceCosts(); });
                // 水果电池：读档后把营养果的电源标签补回来，否则电池槽会把它当普通食物踢出去
                if (StartingOptions.Has(StartingOptions.PerkFruitBattery))
                {
                    FruitBattery.EnsureAllTags("读档");
                    FruitBattery.SweepStore("读档");          // 老存档里的营养果也补一遍（清掉旧电量标签）
                }
                // 暴力破拆：工具上的委托已不挂（原 RehookOwned 空实现已删）
                // 厂商副业：清掉旧版遗留在物品上的「批发价」特性（现在只有买入时才打折）
                Safe("Byproduct.CleanLegacyFeatures();", () => Byproduct.CleanLegacyFeatures());

                // 2026-12-21 cinder4kimo：读档重建的垃圾场暗格是原版 8×8（inventoryShape 不进存档），补扩回 10×10
                Safe("TrashChute.EnsureStashRepaired('读档');", () => TrashChute.EnsureStashRepaired("读档"));
                // 2026-12-21 Repulse：开局两位特殊供货商的排队不进存档 → 读档后清掉「已排」标记以便重排
                Safe("DistributorSuppliers.OnGameLoaded('读档');", () => DistributorSuppliers.OnGameLoaded("读档"));
                // 读档后 networkUpgrade 是重新建的，这里补一次解锁；电商再补一个委托
                Safe("StartingOptions.EnsureUnlocks();", () => StartingOptions.EnsureUnlocks());
                Safe("Ecommerce.SetupAtStart();", () => Ecommerce.SetupAtStart());

                // 读档后语言可能才是最终语言（SetLocale 是协程），水质文本再对齐一次
                Safe("WaterLocaleFix.EnsureSynced();", () => WaterLocaleFix.EnsureSynced());
                Safe("WaterLocaleFix.RepairDamagedSaves('同步后复检');", () => WaterLocaleFix.RepairDamagedSaves("同步后复检"));

                // 诊断：把「本存档实际生效的 dsp 特质」打一行，排查"我明明点了却没生效"类反馈
                // 2026-12-22 性能债 PERF-LOG-02：这段参数里要遍历 110 项 PerkIds 并逐条 Has()（反射 + 全局锁），
                // 诊断关闭时整段白算；按同函数「开门特质」那行的口径加门控。
                if (DiagSwitch.Enabled)
                {
                    DiagSwitch.Log("读档特质：心照不宣=" + (StartingOptions.Has(StartingOptions.PerkTacit) ? "开" : "关")
                    + " 治安部声望=" + StoreReputation.GetSecReputation()
                    + " dsp特质数=" + StartingOptions.ActivePerkCount()
                    + " [" + StartingOptions.ActivePerkIds() + "]");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTag + " HandleGameLoaded failed: " + e.Message);
            }
            LoadTiming.Flush("读档");
        }
    }
}

