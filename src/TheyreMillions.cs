using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 百万大军 They're Millions（-1 黄）—— owner 2026-11-12 规格：
    ///   「在改造体出现之后，进入为期一周的改造体狂潮事件。纪念 2026/11/7 本游戏销售量到达 100 万。
    ///    改造体狂潮事件的效果：+25% 武器 / +25% 弹药 / +25% 护甲 / +50% 模组。
    ///    改造体狂潮之中，每天都会至少来一到两个改造体随机插入队列。」
    ///   （梵妮莎 NPC 那一整套是后续独立的一块，见 _notes。）
    ///
    /// 判定「改造体出现」= `PlayerStore.isAugIntroduced`（反编译 PlayerStore.cs:653；
    /// 由 Shotgun.cs:103 在第一次拿到霰弹枪 / 首次遭遇改造体时置位）。
    ///
    /// 一周 = 从触发当天起 7 天（`dayCounter - startDay &lt; 7`）。狂潮期间：
    ///   · 每天 `BeginDay` 往队列里塞 1~2 个随机改造体客户（`StoreClientList.CreateAugMed/CreateAugMaterial`，
    ///     构造参数 -1 = 随机档位）；每天只塞一次（ModData 记天数）。
    ///   · 玩家**卖出**武器/弹药/护甲 +25%、模组 +50% 的价钱。
    ///     只加「卖出去」的方向（`PlayerStore.SellItem` 里置标志），玩家从改造体手里买东西不受影响
    ///     —— 和「烟草税」那套完全一样的写法（见 TobaccoTax.cs:43-53）。
    /// </summary>
    internal static class TheyreMillions
    {
        internal const string PerkId = "dsp_theyre_millions";

        /// <summary>狂潮持续天数（含触发当天）。</summary>
        private const int FrenzyDays = 7;

        /// <summary>规格（owner 2026-11-21 改）：狂潮期间每天把危机度**设为 40**（原版字段就是 `PlayerStore.augPresence`）。</summary>
        private const int CrisisLevel = 40;

        /// <summary>今天已经设过危机度没有（一天会被换天/开门/读档叫好几次，靠它去重）。</summary>
        private static int _crisisDay = int.MinValue;

        /// <summary>`OnGoodKill` 正在执行（击杀奖励减半只在它里面生效）。见 `RewardHalvingPatches`。</summary>
        private static bool _inGoodKill;

        /// <summary>已经处理过的 `nextAugSpawnDay`（持久化，读档后不会对同一个值再折半一次）。</summary>
        private const string HalvedNextKey = "dsp_millions_halved_next";
        /// <summary>折半前的 `nextAugSpawnDay`（2026-12-25 摘除回滚用）。</summary>
        private const string NextBeforeHalfKey = "dsp_millions_next_before_half";

        #region 常量与状态键
        private const string StartKey = "dsp_millions_start_day";   // 狂潮起始天（-1 = 还没触发）
        private const string DoneKey = "dsp_millions_done";         // 已触发过（只触发一次）
        private const string SpawnKey = "dsp_millions_spawn_day";   // 最近一次「已塞改造体」的天数（持久化，防读档重复刷）
        #endregion

        /// <summary>
        /// 本次会话里「已为哪一天塞过改造体」的**内存快路径**（真正的判据是 `ModData` 里的 `SpawnKey`）。
        ///
        /// 历史（很重要，别再改回纯内存判定）：
        ///   · 2026-11-15 玩家 盖欧露易丝 报「在有改造人的当日 sl 之后就没有改造人了」，当时的结论是
        ///     「`clientStack` 是 `[ES3NonSerializable]`（StoreClientManager.cs:7-8），等待队列不进存档 →
        ///     持久化的当天标记会让读档后再也不刷」，于是改成了纯内存字段 + 读档清空 + 开门补塞。
        ///   · 2026-11-20 玩家 未有名期 报「把两个伪人杀了存档再读档就又刷两个，不杀就读档又多两个，
        ///     再读就变 6 个、8 个，可以无限杀」。实机与存档核实：F5 读档在**同一进程内**恢复，
        ///     队列里的改造体并没有消失，而内存标记被读档清掉了 → 每次读档都再塞 1~2 个。
        ///   现在两条兼顾：判据持久化（一天只发一次），但因为读档时队列里的旧改造体还在，
        ///   11-15 那种「读档后一个都没了」也不会回来。
        /// </summary>
        private static int _spawnedDay = int.MinValue;

        internal static bool Active => StartingOptions.Has(PerkId);

        // ---------------------------------------------------------------- 触发 / 每日维护

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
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

                // ⚠ 钩子必须最先挂：下面「打烊（CLOSED）直接 return」会跳过后面，若把它放在 return 之后，
                //   打烊读档那天就挂不上「狂潮改造体放走不计 presence」的补丁 → augPresence 照涨 → 被同化。
                AugLeftAliveHook.EnsureInstalled(reason);

                // ⚠ 每日一次的存在感快照：`augPresence` 只有 `AugHelper.OnAugLeftAlive`（AugHelper.cs:129）
                //   会涨，开局 15（PlayerStore.cs:827），结局门槛 100（EndOfDayUIManager.cs:271）。
                //   打这一行是为了让玩家回报时能直接看出「哪天涨上去的、涨了多少」。
                try
                {
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：日状态（" + reason + "）第 " + station.dayCounter
                              + " 天，店状态=" + store.storeState
                              + "，augPresence=" + store.augPresence
                              + "，改造体已引入=" + store.isAugIntroduced
                              + "，改造体线已结束=" + store.isAugEnded
                              + "，狂潮起始天=" + ModData.GetInt(StartKey, -1)
                              + "，今日已塞=" + SpawnedToday(station.dayCounter)
                              + "（存档标记=" + SafeSpawnDay() + "）");
                }
                catch { }

                // ⚠ 2026-11-19（玩家「汉谟」：「打烊时候存档 → 读档 → 门外刷新一个改造体」）：
                //   读档补排（HandleGameLoaded → EnsureAtShutterOpen("读档")）在**打烊/夜间（CLOSED）**也会跑，
                //   把改造体塞进已经打烊的空队列 → 玩家看到门外凭空多一个改造体。
                //   打烊/夜间不该有排队，这里直接跳过；MORNING（新一天）/ OPEN（开门）才正常补塞。
                if (store.storeState == PlayerStore.StoreState.CLOSED)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：打烊中（CLOSED），跳过补塞（" + reason + "）");
                    return;
                }

                int today = station.dayCounter;

                int start = -1;
                try { start = ModData.GetInt(StartKey, -1); } catch { }
                int done = 0;
                try { done = ModData.GetInt(DoneKey, 0); } catch { }

                // 还没开始：等改造体出现（isAugIntroduced）
                if (start < 0)
                {
                    if (done == 1) return;
                    if (!store.isAugIntroduced) return;
                    if (store.isAugEnded) return;

                    // ⚠ 装修（Renovation）的第一周（第 1..7 天）没有普通顾客 ⇒ 狂潮毫无作用。
                    //   等到第 8 天（第一周结束）再触发。
                    //   （2026-12-09：装修改成「dayCounter 走原版口径、第一周 = 1..7」，
                    //     旧写法 `dayCounter < 1` 在新口径下永远不会成立，必须同步改成 <= 7。）
                    if (station.dayCounter <= 7 && Trait34.RenovationActive) return;

                    // 规格：「在改造体出现的**次日**，进入为期一周的改造体狂潮事件。」
                    // 所以起始天记成 today + 1，事件用 QueueFuturEvent 排到明天 ——
                    // 这样今天的日历上就已经能看到明天开始的那条 7 天横条。
                    start = today + 1;
                    try { ModData.SetInt(StartKey, start); } catch { }
                    try { ModData.SetInt(DoneKey, 1); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：改造体出现了（" + reason + "，第 " + today
                              + " 天）→ 次日（第 " + start + " 天）开始为期 " + FrenzyDays + " 天的改造体狂潮");
                    NightLog("dsp_millions_start");
                    QueueFrenzyEvent();
                    return;
                }

                // 改造体出现当天不算狂潮，等次日
                if (today < start) return;

                if (today - start >= FrenzyDays)
                {
                    if (start >= 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 百万大军：狂潮结束（第 " + today + " 天，起于第 " + start + " 天）");
                        try { ModData.SetInt(StartKey, -1); } catch { }
                        NightLog("dsp_millions_end");
                        RemoveFrenzyEvent("狂潮结束");
                    }
                    return;
                }

                // 狂潮还在进行：保证日历事件在（老存档里可能从没挂过；读到一半的存档也要补上剩余天数）
                EnsureFrenzyEvent(FrenzyDays - (today - start), "狂潮期间补挂");
                // 规格：狂潮持续时间内每天 +10 改造体危机度，且危机在这段时间里不会结束
                ApplyDailyCrisis(today);

                // 狂潮期间：每天至少塞 1~2 个改造体（改造体线已经收尾就不再刷）
                if (store.isAugEnded) return;
                // ⚠ 2026-11-20（玩家「未有名期」：「把两个伪人杀了存档再读档，就又刷两个伪人，可以无限杀；
                //   不杀就读档又多两个，再读就变 6 个、8 个」）：
                //   这个「今天已经塞过」的判据以前是**内存字段** `_spawnedDay`，而 `ResetSession("读档")`
                //   会把它清成 int.MinValue（当时的理由是「clientStack 不进存档，读档后要补塞」）。
                //   实机核实：F5 读档是在**同一个进程**里恢复，等待队列 `clientStack` 并没有被清空
                //   （玩家看到的是队列里的改造体原样还在），于是每读一次档就再塞 1~2 个 —— 队列越读越多，
                //   还能反复击杀刷奖励。
                //   现在改成**持久化**的当天标记（`SpawnKey`），读档不再重复塞；
                //   同一次游戏里读档，队列里原有的那批改造体仍然在，所以 2026-11-15 那位玩家报的
                //   「当日 sl 之后就没有改造人了」也不会回来。
                //   （进程重启后队列本来就会丢，这和原版 `isAugSpawnHandledToday` 被持久化后的表现一致：
                //     存档里那一天的改造体不会因为「重新读档」再发一遍。）
                if (SpawnedToday(today))
                {
                    // ⚠ 2026-11-21（玩家太阳：「重开游戏读档后，百万大军似乎不会像正常过日子一样
                    //   向队列中添加额外伪人」）：等待队列 `clientStack` 不进存档 —— **重开进程**再读档时
                    //   队列里原来那批改造体全丢了，但持久化标记 `dsp_millions_spawn_day` 还记着「今天已塞」
                    //   → 补塞逻辑直接 return，一整天一个改造体都不来。
                    //   这里改成：只有「队列里确实还有改造体」才真的算塞过；队列空就补塞。
                    if (QueueHasAugs(store.storeClientManager)) return;
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：今天标记已塞但队列里没有改造体（重开进程读档丢了队列）→ 重新补塞");
                }

                int n = UnityEngine.Random.Range(1, 3);   // 1~2
                int ok = 0;
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        var mgr = store.storeClientManager;
                        if (mgr == null) break;
                        StoreClient c = (UnityEngine.Random.value < 0.5f)
                            ? StoreClientList.CreateAugMed(-1)
                            : StoreClientList.CreateAugMaterial(-1);
                        if (c == null) continue;
                        // ⚠ 双保险：除了按引用登记，还把 `sourceModId` 打成本 mod 的 id。
                        //   `StoreClient.sourceModId`（StoreClient.cs:52）是原版自带的「这个客户来自哪个 mod」字段，
                        //   原版只在 `ModSourceHelper.MarkNewClients/MarkFromFactory`（:146-176）里**仅当为 null 时**赋值，
                        //   所以这里写了就不会被覆盖；`GetClientModName`（:178-185）只是拿它显示来源，无副作用。
                        //   这样一来即使 `Spawned` 里的引用因为存档归零/克隆而失配，`Prefix` 仍能靠这个标记认出来。
                        try { c.sourceModId = Plugin.ModId; } catch { }
                        mgr.AddClient(c);
                        AugLeftAliveHook.TrackSpawnedAug(c);
                        ok++;
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 百万大军：塞改造体失败 " + e.Message); }
                }
                // ⚠ 先塞人、最后才落「今天已塞」标记：中途 mgr==null / AddClient 异常时，
                // 标记没落 → 当天还会再重试，而不是把这一天的 1~2 个名额吞掉（技能 §46.6）
                MarkSpawnedToday(today);
                DiagSwitch.Log(Plugin.LogTag + " 百万大军：狂潮第 " + (today - start + 1) + "/" + FrenzyDays
                          + " 天，往队列插入 " + ok + " 个改造体（" + reason + "，已持久化当天标记）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 百万大军：每日维护失败 " + e.Message);
            }
        }

        /// <summary>
        /// 「今天已经为这一档塞过改造体」——**持久化**判定（`ModData`），不是内存字段。
        ///
        /// 2026-11-20 玩家「未有名期」实机复现：F5 读档后队列里的改造体还在（`clientStack` 在同进程内
        /// 不会被清），而旧实现用内存字段 `_spawnedDay` 判重、`ResetSession("读档")` 又把它清零，
        /// 于是**每读一次档就再塞 1~2 个**，能一路刷到 6 个、8 个，还能反复击杀刷奖励。
        /// 现在落到存档里（`dsp_millions_spawn_day`），一天只发一次。
        /// </summary>
        private static bool SpawnedToday(int today)
        {
            if (_spawnedDay == today) return true;           // 本次会话内的快路径
            try
            {
                if (ModData.GetInt(SpawnKey, -1) == today)
                {
                    _spawnedDay = today;                     // 同步到内存，后面的调用不再读盘
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 等待队列里还有没有改造体。用来区分「真的塞过了」和「重开进程读档把队列丢了」：
        /// `clientStack` 不进存档，进程重启后队列为空，但持久化的「今天已塞」标记还在。
        /// </summary>
        private static bool QueueHasAugs(StoreClientManager mgr)
        {
            try
            {
                var stack = mgr != null ? mgr.GetClientStack() : null;
                if (stack == null) return false;
                foreach (var c in stack)
                {
                    if (c == null) continue;
                    try { if (c.isAug) return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        private static void MarkSpawnedToday(int today)
        {
            _spawnedDay = today;
            try { ModData.SetInt(SpawnKey, today); } catch { }
        }

        /// <summary>诊断用：存档里记的「最近一次塞改造体的天数」（读不到就 -1）。</summary>
        private static int SafeSpawnDay()
        {
            try { return ModData.GetInt(SpawnKey, -1); } catch { return -1; }
        }

        /// <summary>开门时补一次：读档后 `BeginDay` 不会再跑，靠这里把当天的改造体补回队列。</summary>
        internal static void EnsureAtShutterOpen(string reason) { Tick(reason); }

        /// <summary>
        /// 摘除回滚（2026-12-25 审计）：清掉狂潮进度（StartKey / DoneKey）、把已生效或已排进未来队列的
        /// 狂潮事件摘掉、并把被折半的 nextAugSpawnDay 还原成折半前的值。
        /// 不判 Active（调用时它已经是 false）。
        /// </summary>
        internal static void UndoOnRemoval()
        {
            try
            {
                // ① 进度键清掉：重新拿到特质时能从「等改造体出现」重新开始
                try { ModData.SetInt(StartKey, -1); } catch { }
                try { ModData.SetInt(DoneKey, 0); } catch { }

                // ② 事件：RemoveFrenzyEvent 会连 futurEvents 里排着的一起摘（RemoveAllEvent 两边都清）
                RemoveFrenzyEvent("特质被摘除");

                // ③ nextAugSpawnDay：只在当前值仍是我们折半后的那个值时恢复，避免覆盖后来原版/别的改动
                int before = ModData.GetInt(NextBeforeHalfKey, -1);
                int halved = ModData.GetInt(HalvedNextKey, -1);
                var store = PlayerStore.Instance;
                if (before >= 0 && store != null && halved >= 0 && store.nextAugSpawnDay == halved)
                {
                    store.nextAugSpawnDay = before;
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：特质已不在，nextAugSpawnDay 已从折半后的第 "
                              + halved + " 天还原为第 " + before + " 天");
                }
                try { ModData.SetInt(NextBeforeHalfKey, -1); } catch { }
                try { ModData.SetInt(HalvedNextKey, -1); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 百万大军：摘除回滚失败 " + e.Message);
            }
        }

        /// <summary>
        /// 读档 / 新开局：清掉内存里的「今天已塞」快路径（**不清持久化标记**，否则读档会重复刷改造体），
        /// 并提前挂好「放走不计」补丁。
        /// </summary>
        internal static void ResetSession()
        {
            _spawnedDay = int.MinValue;          // 只清内存快路径；真正的判据在 ModData.SpawnKey 里
            AugLeftAliveHook.ResetSpawned();
            // 提前挂钩：读档/新开局接口一进来就挂，别等第一次 Tick（那天万一是打烊/CLOSED 就挂不上）。
            if (Active) { try { AugLeftAliveHook.EnsureInstalled("ResetSession"); } catch { } }
        }

        // ---------------------------------------------------------------- 狂潮刷出来的改造体不计「放走」
        //
        // 玩家「我唾弃你的坟墓」2026-11-16 报：「和其他改动改造体的特质有冲突，我一个没放过第六天却被强制结束了」。
        // 根因（反编译核实）：`PlayerStore.DismissCurrentClient()`（PlayerStore.cs:1629-1635）里，
        // 只要客户 `isAug` 且没被枪击，就会调 `AugHelper.OnAugLeftAlive()`
        // → `augPresence += augLeftAlivePresenceRise`（AugHelper.cs:125-130；舒适/标准 +10、困难 +15、挑战 +16）。
        // 而 `EndOfDayUIManager.OnEndDayButtonClick`（:268-272）在 `augPresence >= 100` 且
        // （`augGameOverAtFullPresence`【困难/挑战】或 `StartingPerk.IsAugMenace()`【改造体威胁】）时
        // 直接 `ExecuteGameOver("aug")`。
        //
        // 我们这个特质每天硬塞 1~2 个改造体进队列 → **玩家什么都不做，augPresence 每天 +10~32**；
        // 开局是 15（PlayerStore.cs:827），五六天就撞到 100 → 被强制结束。
        // 玩家没「放走」谁，是这些狂潮路人自己走掉也算放走。
        // 所以：**狂潮刷出来的改造体离开时不计数**（和梵妮莎那条同一个口径，Vanessa.cs:520-535）。
        // 击杀照旧 —— 原版 `OnGoodKill` 扣 presence 是玩家的收益，不动。
        internal static class AugLeftAliveHook
        {
            private static readonly HashSet<StoreClient> Spawned = new HashSet<StoreClient>();
            private static bool _installed;
            private static bool _warned;

            internal static void TrackSpawnedAug(StoreClient c)
            {
                if (c == null) return;
                try
                {
                    if (Spawned.Count > 64) Spawned.Clear();   // 兜底，别无限长
                    Spawned.Add(c);
                }
                catch { }
            }

            internal static void ResetSpawned()
            {
                try { Spawned.Clear(); } catch { }
            }

            /// <summary>
            /// ⚠ 不能写成 [HarmonyPatch]：`AugHelper` 的静态构造会碰本地化，PatchAll 阶段会把整个 mod
            /// 搞成 running=False（事故见 GatheringStorm.cs:141-142 / Vanessa.cs:381-384）。所以懒挂。
            /// </summary>
            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var left = AccessTools.Method(typeof(AugHelper), "OnAugLeftAlive");
                    if (left == null)
                    {
                        if (!_warned)
                        {
                            _warned = true;
                            DiagSwitch.Warn(Plugin.LogTag + " 百万大军：没找到 AugHelper.OnAugLeftAlive，跳过");
                        }
                        return;
                    }
                    var harmony = new Harmony(Plugin.HarmonyId);
                    harmony.Patch(left, prefix: new HarmonyMethod(typeof(AugLeftAliveHook)
                        .GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic)));

                    // 击杀奖励减半也挂在 AugHelper 上（同样不能走 [HarmonyPatch]）。
                    var kill = AccessTools.Method(typeof(AugHelper), "OnGoodKill");
                    if (kill != null)
                    {
                        harmony.Patch(kill,
                            prefix: new HarmonyMethod(typeof(RewardHalving)
                                .GetMethod(nameof(RewardHalving.Prefix), BindingFlags.Static | BindingFlags.NonPublic)),
                            postfix: new HarmonyMethod(typeof(RewardHalving)
                                .GetMethod(nameof(RewardHalving.Postfix), BindingFlags.Static | BindingFlags.NonPublic)),
                            finalizer: new HarmonyMethod(typeof(RewardHalving)
                                .GetMethod(nameof(RewardHalving.Finalizer), BindingFlags.Static | BindingFlags.NonPublic)));
                    }
                    else if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Warn(Plugin.LogTag + " 百万大军：没找到 AugHelper.OnGoodKill，击杀奖励不减半");
                    }

                    _installed = true;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 百万大军：挂钩子失败（下次再试）" + e.Message);
                }
            }

            /// <summary>
            /// ⚠ 玩家「名字太长脑子不好」2026-11-19 报：「開了百萬大軍後，第二天結束大概率被改造體同化，
            ///   我加了鑑定 mod，確認沒有放過任何一個改造體」。这条**无论我们放不放过都要打日志**：
            ///   `augPresence` 全游戏只有 `AugHelper.OnAugLeftAlive`（AugHelper.cs:129）会涨（+10/+15/+16），
            ///   开局 15（PlayerStore.cs:827），结局门槛 100（EndOfDayUIManager.cs:271）→ 至少要 6 次「放走」。
            ///   所以只要日志里能数清次数，就能判定他到底是被原版改造体涨上去的、还是我们漏算的。
            /// </summary>
            private static bool Prefix()
            {
                try
                {
                    var store = PlayerStore.Instance;
                    var cur = store != null ? store.currentClientInstance : null;
                    var bp = cur != null ? cur.GetClientBlueprint() : null;

                    // 两种认定方式，任一命中就算「我们狂潮刷的」：
                    //   ① 引用登记（精确，`GetNextClient` 出队的就是同一个蓝图对象，PlayerStore.cs:1336-1343）；
                    //   ② `sourceModId` 标记（克隆/存档归一后引用可能变，标记留在数据上）。
                    //   原版剧情里的改造体两条都不命中 → 照原版计数，不动它。
                    bool mine = bp != null && Spawned.Contains(bp);
                    if (!mine && bp != null) { try { mine = bp.sourceModId == Plugin.ModId; } catch { } }

                    try
                    {
                        string id = null, src = null; bool isAug = false; int tier = -1;
                        try { id = bp.identifier; } catch { }
                        try { src = bp.sourceModId; } catch { }
                        try { isAug = bp.isAug; } catch { }
                        try { tier = bp.augTier; } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 改造体放走：augPresence=" + (store != null ? store.augPresence : -1)
                                  + "，客户=" + (id ?? "?") + " isAug=" + isAug + " tier=" + tier
                                  + " 来源=" + (string.IsNullOrEmpty(src) ? "-" : src)
                                  + "，登记表 " + Spawned.Count + " 条"
                                  + (mine ? " → 本 mod 狂潮刷的，跳过计数" : " → 照原版计数（+presence）"));
                    }
                    catch { }

                    if (bp == null) return true;   // 原版剧情里的改造体照原版算
                    if (!mine) return true;
                    Spawned.Remove(bp);
                    return false;
                }
                catch { return true; }
            }
        }

        private static void NightLog(string key)
        {
            try
            {
                string t = Txt.Get(key);
                if (!string.IsNullOrEmpty(t) && t != key) PlayerStore.Instance?.AddNightLog(t, "cc7755");
            }
            catch { }
        }

        /// <summary>今天是不是狂潮期（供加价用；梵妮莎的第一次上门也靠它判定是否在狂潮内）。</summary>
        internal static bool FrenzyToday()
        {
            try
            {
                if (!Active) return false;
                var station = StoreStation.Instance;
                if (station == null) return false;
                int start = -1;
                try { start = ModData.GetInt(StartKey, -1); } catch { }
                if (start < 0) return false;
                int d = station.dayCounter - start;
                return d >= 0 && d < FrenzyDays;
            }
            catch { return false; }
        }

        // ------------------------------------------------ 日历事件（改造体狂潮）
        //
        // owner 2026-11-19：「改造体狂潮这个事件应当在日历上显示（同时显示其的价格影响）并生效，
        //   目前我没有看到这个事件生效」。
        //
        // 以前是偷偷加价：挂 `GameItem.GetNegociatedValue` 的 Postfix，用 `_selling` 标志判断方向。
        // 问题有三个：
        //   ① 日历里根本没有这个事件 —— 玩家看不到，自然觉得「没生效」；
        //   ② `GetNegociatedValue` 里事件加成走的是**物品特征**（`ItemFeature.CreateAndAddFeatureFromEvent`），
        //      我们自己乘一遍属于绕过原版链路，两边口径迟早对不上；
        //   ③ `_selling` 由 `PlayerStore.SellItem` 的 Prefix 置位，而议价 UI 显示的价是在别处算的
        //      → 玩家看到的数字不变，成交才悄悄变，观感就是「没生效」。
        //
        // 现在改成注册一个**真正的原版 `StoreEvent`**：
        //   · 日历：`AdvCalendarUIManager` 用 `GetActiveEventOnDay()` 取事件，显示 `GetDisplayName()`；
        //     点开显示 `GetEventPriceEffect()`（由 `negociationDatas` 自动拼成「+25% 武器」）。
        //   · 生效：`GameItem.GetCurrentValue`（GameItem.cs:1783-1789）和
        //     `ItemFeature.CreateAndAddFeatureFromEvent`（ItemFeature.cs:324-338）都读同一个 `negociationDatas`。
        //   · 时长：`StoreEvent.duration`，由 `StoreEventManager.OnDayEnd` 每天递减、到 0 自动 `DeactivateEvent`。

        /// <summary>
        /// 日历事件 id。注意：`RemoveAllEvent` / `IsEventActive` 都按这个字符串认，
        /// 所以只要玩家重复读档或狂潮期间存档，也只会有一份。
        /// </summary>
        /// <summary>
        /// **立刻开始改造狂潮**（owner 2026-11-28）：当「百万大军」是**周中靠「雄星壮志」随机拿到**的时候，
        /// 原版口径「改造体出现的**次日**才开始」再也不会触发 —— 那时改造体早出场过
        /// （`isAugIntroduced` 已 true、`DoneKey` 也早写过），而 `StartKey` 若已被写成过去某天就直接进了「狂潮结束」分支。
        /// 所以这里把起始天设成**今天**、并立刻挂上 7 天事件。
        /// 梵妮莎的排班条件正是 `TheyreMillions.FrenzyToday()`（Vanessa.cs:203），
        /// 所以狂潮一开她当天就会来（这里再主动 `Schedule` 一次，不用等下次 `BeginDay`）。
        /// </summary>
        internal static void StartFrenzyNow(string reason)
        {
            try
            {
                if (!Active) return;
                var station = StoreStation.Instance;
                if (station == null) return;
                int today = station.dayCounter;

                int start = -1;
                try { start = ModData.GetInt(StartKey, -1); } catch { }
                if (start >= 0 && today >= start && today - start < FrenzyDays)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：狂潮已在进行（第 " + today + " 天，起于第 " + start
                              + " 天），只补挂事件（" + reason + "）");
                    EnsureFrenzyEvent(FrenzyDays - (today - start), reason);
                    try { Vanessa.Schedule(reason + "：狂潮进行中"); } catch { }
                    return;
                }

                try { ModData.SetInt(StartKey, today); } catch { }
                try { ModData.SetInt(DoneKey, 1); } catch { }
                EnsureFrenzyEvent(FrenzyDays, reason + "：立刻开潮");
                DiagSwitch.Log(Plugin.LogTag + " 百万大军：" + reason + " 拿到这条特质 → **立刻**开始为期 "
                          + FrenzyDays + " 天的改造体狂潮（起始第 " + today + " 天，不等「改造体出现的次日」）");
                NightLog("dsp_millions_start");
                // 梵妮莎剧情：狂潮已开 → 立刻排一次班（她当天就能到；Schedule 自己会去重/判 OPEN）
                try { Vanessa.Schedule(reason + "：百万大军立刻开潮"); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 百万大军：立刻开狂潮失败 " + e.Message); }
        }

        private const string FrenzyEventId = "dsp_aug_frenzy";

        /// <summary>造一个「改造体狂潮」事件（7 天 / 武器·弹药·护甲 +25% / 模组 +50%）。</summary>
        private static StoreEvent BuildFrenzyEvent(int days)
        {
            string name = Txt.Get("dsp_millions_event_name");
            if (string.IsNullOrEmpty(name) || name == "dsp_millions_event_name") name = "Aug Frenzy";
            string desc = Txt.Get("dsp_millions_event_desc");

            var ev = new StoreEvent();
            ev.identifier = FrenzyEventId;
            ev.newsName = name;
            ev.displayName = name;
            if (!string.IsNullOrEmpty(desc) && desc != "dsp_millions_event_desc") ev.newsDescription = desc;
            ev.duration = days;
            ev.totalDuration = days;
            ev.cooldown = 0;                       // 这一局只触发一次，靠 ModData 的 DoneKey 保证
            ev.importance = 5;
            ev.eventType = StoreEvent.EventType.NORMALE;
            ev.eventArea = StoreEvent.EventArea.ALL;
            ev.isDurationVisible = true;           // 日历上要能看出还剩几天
            ev.IsKnown = true;

            // 和原版同类事件写法一致（EventListNormal.cs:162-164 是 +33% 武器/弹药/护甲）：
            // itemType 必须是**物品类型**（同时也是 tag），`CreateAndAddFeatureFromEvent` 拿它跟
            // `GameItem.GetGameItemType()` 逐项比对。
            ev.negociationDatas.Add(new NegociationData("WEAPON", 25, name, name));
            ev.negociationDatas.Add(new NegociationData("AMMUNITION", 25, name, name));
            ev.negociationDatas.Add(new NegociationData("ARMOR", 25, name, name));
            ev.negociationDatas.Add(new NegociationData("MODULE", 50, name, name));
            return ev;
        }

        /// <summary>
        /// 确保狂潮事件在日历上挂着且剩余天数正确。幂等：已经挂着就什么都不做。
        /// `force: true` 跳过兼容性检查 —— 这是我们自己的事件，不该被原版事件挤掉。
        /// </summary>
        private static void EnsureFrenzyEvent(int daysLeft, string reason)
        {
            try
            {
                if (daysLeft <= 0) return;
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                if (mgr == null) return;
                if (FrenzyEventScheduled(mgr)) return;

                var ev = BuildFrenzyEvent(daysLeft);
                mgr.ActivateEvent(ev, debugLog: true, force: true);
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 百万大军：挂狂潮事件失败（下次再试）" + e.Message);
            }
        }

        /// <summary>狂潮结束：把日历事件摘掉（正常到期时 `StoreEventManager.OnDayEnd` 也会摘，这里兜底）。</summary>
        private static void RemoveFrenzyEvent(string reason)
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                if (mgr == null) return;
                // 2026-12-25：原来只认 IsEventActive —— 事件排在 futurEvents 里还没激活时摘不掉。
                // RemoveAllEvent 会同时清 futurEvents / futurEventsDay 和 activeEvents，所以改用 FrenzyEventScheduled 判断。
                if (!FrenzyEventScheduled(mgr)) return;
                mgr.RemoveAllEvent(FrenzyEventId);
                DiagSwitch.Log(Plugin.LogTag + " 百万大军：改造体狂潮事件已从日历移除（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 百万大军：移除狂潮事件失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把狂潮事件排到**明天**（规格：「在改造体出现的次日，进入为期一周的改造体狂潮事件」）。
        /// 用 `QueueFuturEvent(ev, 1, IsKnown: true)`：`StoreEventManager.HandleFuturEvent` 每天把
        /// `futurEventsDay` 减 1，到 0 时自动 `ActivateEvent`；同时 `GetActiveEventOnDay` 会把它算进
        /// 明天的日历格子里 —— 所以今天就能提前看到。
        /// </summary>
        private static void QueueFrenzyEvent()
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                if (mgr == null) return;
                if (FrenzyEventScheduled(mgr)) return;
                mgr.QueueFuturEvent(BuildFrenzyEvent(FrenzyDays), 1, IsKnown: true);
                DiagSwitch.Log(Plugin.LogTag + " 百万大军：改造体狂潮事件已排到明天的日历上（次日开始，共 "
                          + FrenzyDays + " 天，武器/弹药/护甲 +25%、模组 +50%）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 百万大军：把狂潮事件排到明天失败（开门时补挂）" + e.Message);
            }
        }

        /// <summary>狂潮事件是不是已经在日历上了（已生效 或 已排进未来队列）。</summary>
        private static bool FrenzyEventScheduled(StoreEventManager mgr)
        {
            try
            {
                if (mgr == null) return false;
                if (mgr.IsEventActive(FrenzyEventId)) return true;
                var fut = mgr.futurEvents;
                if (fut != null)
                {
                    for (int i = 0; i < fut.Count; i++)
                    {
                        var e = fut[i];
                        if (e != null && e.identifier == FrenzyEventId) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 规格（owner 2026-11-21 改）：「改造体狂潮期间每天把危机度**设为 40**，且改造体危机在狂潮期间不会结束。」
        /// 原版的「改造体危机度」就是 `PlayerStore.augPresence`（结局判定读它，见 EndOfDayUIManager.cs:271），
        /// 「危机结束」就是 `isAugEnded`（`IsAugAllClearDue` 置真）。这里每天直接把 `augPresence` 设成 40
        /// （不是累加 +10，避免狂潮自己把玩家顶到 100 → 触发强制改造体结局），并把 `isAugEnded` 压回 false。
        /// </summary>
        private static void ApplyDailyCrisis(int today)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                try { if (store.isAugEnded) store.isAugEnded = false; } catch { }
                if (_crisisDay == today) return;
                _crisisDay = today;
                store.augPresence = CrisisLevel;
                DiagSwitch.Log(Plugin.LogTag + " 百万大军：狂潮期危机度设为 " + CrisisLevel
                          + "（第 " + today + " 天，augPresence=" + store.augPresence + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 百万大军：设置危机度失败 " + e.Message);
            }
        }

        /// <summary>狂潮期间改造体危机不结束（原版 `IsAugAllClearDue` 会置 `isAugEnded = true`，直接拦掉）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.IsAugAllClearDue))]
        internal static class CrisisNeverEndsPatch
        {
            private static bool Prefix(ref bool __result)
            {
                try
                {
                    if (!Active) return true;
                    if (!FrenzyToday()) return true;
                    __result = false;
                    return false;
                }
                catch { return true; }
            }
        }

        // ------------------------------------------------ 改造体数量翻倍
        //
        // 规格：「改造体的数量翻倍」。原版的节奏是 `HandleAugClient` 里
        // `nextAugSpawnDay = dayCounter + RNG.GetRandomInt(6, 8)`（StoreClientManager.cs:2189 / 2195），
        // 也就是每 6~8 天来一个。翻倍 = **把这段间隔折半**（3~4 天一个）。
        // 只折一次：处理过的值记进 ModData，读档后同一个值不会又被折半。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleAugClient))]
        internal static class AugFrequencyPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    var station = StoreStation.Instance;
                    if (store == null || station == null) return;
                    int next = store.nextAugSpawnDay;
                    if (next < 0) return;
                    int seen = -1;
                    try { seen = ModData.GetInt(HalvedNextKey, -1); } catch { }
                    if (next == seen) return;
                    int today = station.dayCounter;
                    int gap = next - today;
                    if (gap <= 1) return;
                    int half = Math.Max(1, gap / 2);
                    // 2026-12-25 摘除回滚：折半前先记原值，摘除时 UndoOnRemoval 还原
                    try { ModData.SetInt(NextBeforeHalfKey, next); } catch { }
                    store.nextAugSpawnDay = today + half;
                    try { ModData.SetInt(HalvedNextKey, store.nextAugSpawnDay); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 百万大军：改造体间隔折半 " + gap + " → " + half
                              + " 天（下次第 " + store.nextAugSpawnDay + " 天）");
                }
                catch { }
            }
        }

        // ------------------------------------------------ 击杀奖励减半
        //
        // 规格：「击杀改造体获得的治安部声望和信用点奖励减半」。
        // `AugHelper.OnGoodKill`（AugHelper.cs:59-94）里给两样东西：
        //   · 信用点 `PlayerStore.ModCash(amount)`（amount 已按天数/难度/特质算好）；
        //   · 治安部声望 `StoreReputation.ModSecReputation(amount2)`（还有革命军/黑市/下层区，那些不减）。
        // 我们不去重算 amount（重算要复刻 RNG，容易和原版对不上），而是：
        // 在 `OnGoodKill` 执行期间立一个标志，让 `ModCash` / `ModSecReputation` 把入参拦腰砍一半。
        //
        // ⚠ `AugHelper` 不能用 `[HarmonyPatch]`（静态构造碰本地化，见 `AugLeftAliveHook` 的注释），
        //   所以这个前缀/后缀和它一起在 `EnsureInstalled` 里懒挂。
        internal static class RewardHalving
        {
            internal static void Prefix() { _inGoodKill = true; }

            internal static void Postfix() { _inGoodKill = false; }

            /// <summary>原方法抛异常也要把标志清掉，否则之后所有 `ModCash` 都会被砍一半。</summary>
            internal static Exception Finalizer(Exception __exception)
            {
                _inGoodKill = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.ModCash))]
        internal static class ModCashHalvePatch
        {
            private static void Prefix(ref int value)
            {
                try
                {
                    if (!_inGoodKill || !Active) return;
                    value /= 2;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetLocalizedMechanic))]
        internal static class KillSlipAmountPatch
        {
            private static void Prefix(string key, ref object[] arguments)
            {
                try
                {
                    if (_inGoodKill == false) return;
                    if (Active == false) return;
                    if ((key == "mech_aug_kill_slip") == false) return;
                    if (arguments == null) return;
                    if (arguments.Length == 0) return;
                    if ((arguments[0] is int) == false) return;
                    arguments[0] = (int)arguments[0] / 2;
                }
                catch { }
            }
        }
        
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModSecReputation))]
        internal static class ModSecReputationHalvePatch
        {
            private static void Prefix(ref int amount)
            {
                try
                {
                    if (!_inGoodKill || !Active) return;
                    amount /= 2;
                }
                catch { }
            }
        }
    }
}
