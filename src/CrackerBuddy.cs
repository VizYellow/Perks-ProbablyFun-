using System;
using HarmonyLib;
using UnityEngine;
namespace TraitsProbablyFun{
    /// <summary>
    /// 「开箱者」专精专属的剧情 NPC（就是本体那个 **开箱狂人** / `caseEnjoyer`）。
    ///
    /// 原版剧情（反编译 `StoreClientManager.cs:898-916`）：
    ///   · 第一次：day &gt; 1 且店里有 2 件「钥匙卡 / 物资箱」→ 放 `caseEnjoyer`，
    /// 他说「Alter，你这儿有能开的东西吗？/ 箱子啊，钥匙卡啊… / 我一个星期后来买」
    /// 并把 `caseEnjoyerReturnDay` 记成 day+7；
    ///   · 第二次：到日子 → 放 `caseEnjoyerReturning`，买卡/箱，走的时候放**开箱动画**
    /// （`CreateCaseOpeningScene` + `CaseOpeningRoutine`：转盘 → 金！金！金！→ Scheiße! → 掉一把玻璃碎片刀）。
    ///
    /// owner 的「开箱者专精」新剧情要求：**这两段原版剧情都不再发生**，改由本文件接管：
    ///   · day 3：一段自己的对白（选择框 + 「好吧，让我们拭目以待。」）→ 之后播**原版第二个事件**
    /// （直接放 `StoreClientUniqueList.CreateCaseEnjoyerReturning()`，动画原样）；
    ///   · 此后**每周（7 天）**上门卖 1 个随机箱子，进门随机说 5 句话之一。
    ///
    /// 目前实现的是第 1 段（压制原版）与第 3 段的「每周（7 天）卖 1 个箱子」；
    /// day 3 的开场白/结尾白还差 owner 确认「选择框」怎么做（原版 `Dialogue.AddChoice` 需要一个
    /// 真物品当按钮，见 `OverlayHelper.TransformItemChoice`），所以先不塞半成品。
    /// </summary>
    internal static class CrackerBuddy
    {
        /// <summary>本 NPC 用的说话人名字 —— 直接沿用本体「开箱狂人」。</summary>
        private const string ClientNameKey = "name_case_enjoyer";
        internal const string SellerClientId = "dsp_cracker_buddy";
        private const string NextDayKey = "dsp_cracker_buddy_next_day";
        /// <summary>开场戏那个 client 的 identifier（存档里也按它找）。</summary>
        internal const string IntroClientId = "dsp_cracker_buddy_intro";
        /// <summary>看门狗：对白已经起来过、然后又彻底空了，多久算卡死。</summary>
        private const float StallSeconds = 12f;
        /// <summary>看门狗：他站到柜台前以后，多久还没有第一句对白算异常。</summary>
        private const float FirstLineSeconds = 25f;
        /// <summary>柜台放不下、还欠玩家几个箱子。</summary>
        private const string CrateOwedKey = "dsp_cracker_buddy_owed_crates";
        // 技术债 MD-05（2026-12-22）：删掉死键 `dsp_cracker_buddy_last_day`。它只在上门时被写，
        // 全工程没有任何读取点（grep 只有声明 + 那一处写入），属于纯噪声键。
        // 旧存档里残留的值不影响任何逻辑（没人读它），不用清。
        /// <summary>owner 2026-12-18：每周来一次，一次只卖 1 个箱子（以前的 1~2 随机 / 第 50 天起 2 个作废）。</summary>
        internal const int CratesPerVisit = 1;
        /// <summary>每隔几天上门一次（owner 2026-12-18：「每周来一次」，原为每 5 天）。</summary>
        internal const int VisitEveryDays = 7;
        /// <summary>第一次上门从第几天开始（owner 2026-11-11：第五天）。</summary>
        internal const int FirstVisitDay = 5;
        private static readonly string[] GreetKeys =
        {
            "dsp_buddy_hi_1", "dsp_buddy_hi_2", "dsp_buddy_hi_3", "dsp_buddy_hi_4", "dsp_buddy_hi_5",
        };
        private static readonly string[] Crates =
        {
            "loot_crate_security", "loot_crate_medical", "loot_crate_service",
            "loot_crate_engineering", "loot_crate_evidence",
        };
        internal static bool Active => CrackerScenario.IsCurrent();
        /// <summary>
        /// 放我们自己的剧情客户时，按 id 常驻绕开「禁用流行文化顾客」这个原版开关。
        ///
        /// `StoreClientManager.AddNextClient/AddClient` 里有
        /// `IsClientBlockedByPopCulture(client)`（`POP_CULTURE_CLIENT_IDS.Contains(identifier)`），
        /// 而原版第二段开箱狂人的 identifier 就是 `caseEnjoyerReturning` —— 玩家一旦开了那个开关，
        /// 他会直接被 `HoldBackPopCultureClient` 挪到以后的某一天，这天的开场动画和结尾就全消失。
        /// 剧情是我们自己的，必须播完，所以这里放行（按 id 常驻，见下）。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.IsClientBlockedByPopCulture))]
        internal static class PopCultureBypassPatch
        {
            private static bool Prefix(StoreClient storeClient, ref bool __result)
            {
                if (storeClient == null) return true;
                string id = null;
                try { id = storeClient.identifier; } catch { return true; }
                if (string.IsNullOrEmpty(id)) return true;
                // 放行条件：玩的就是「开箱者」专精（Active）且这个客户属于我们的剧情线。
                // （0.9.427 起不再用一次性 _allowPopCulture 标志，改按 id 常驻放行 —— 见 _notes 10-当前状态与待办.md）
                // ⚠ 只放行「加入队列」那一瞬间是不够的：原版在**取队首来接待**时还会再判一次，
                //   一旦那时返回 true，`HoldBackPopCultureClient` 会把他从队列里挪到以后的某一天 ——
                //   日志里就是「原版第二段已放入队列（队列 6 人）」紧跟着
                //   「原版第二段已经不在店里了」。所以这里按 id 常驻放行。
                bool ours = Active && (id == "caseEnjoyerReturning"
                                       || id.StartsWith("dsp_cracker_buddy", StringComparison.OrdinalIgnoreCase));
                if (!ours) return true;
                __result = false;
                return false;
            }
        }
        // ---------------------------------------------------------------- ① 压制原版两段剧情
        /// <summary>
        /// 本体这条线的唯一入口是 `StoreClientManager.HandleCaseEnjoyerClient()`，
        /// 第一段（`caseEnjoyer`）和第二段（`caseEnjoyerReturning`）都在里面放人。
        /// 开了开箱者专精就整条线不跑 —— 两段剧情自然都不再发生。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleCaseEnjoyerClient))]
        internal static class SuppressVanillaPatch
        {
            private static bool Prefix()
            {
                if (!Active) return true;
                return false;
      // 原版整条 caseEnjoyer 剧情线不跑
            }
        }
        // ---------------------------------------------------------------- ② 第 3 天的开场戏
        private const string IntroDoneKey = "dsp_cracker_buddy_intro_done";
        private const string IntroDayKey = "dsp_cracker_buddy_intro_day";
        /// <summary>开场戏被安排了几次（防止玩家一直呼掉他 → 每天重排、每天白占一个排队位）。</summary>
        private const string IntroTriesKey = "dsp_cracker_buddy_intro_tries";
        private const int IntroMaxTries = 3;
        private static bool _sceneDriving;
        /// <summary>开箱动画已开播、等下要在同一个狂人身上接结尾白（这段时间拦住原版的送走）。</summary>
        private static bool _endingPending;
        /// <summary>这一趟卖家的箱子是否已经摆出去过（防止 startAction 与协程各摆一次）。</summary>
        private static bool _goodsPlacedForSeller;
        /// <summary>
        /// day 3 的开场戏：
        ///   「伙计，你看我找到的的新箱子。我敢说一定能出波好货！」
        ///   → 玩家二选一（「我也这么认为。」/「我不觉得。」）
        ///   → 「好吧，让我们拭目以待。」
        ///   → 放**原版第二个开箱者事件**（`StoreClientUniqueList.CreateCaseEnjoyerReturning()`，
        /// 动画原样：转盘 → 金！金！金！→ …… → Scheiße!）
        ///   → 他走了以后接我们的结尾白 → 留一个随机箱子。
        ///
        /// 选择框走原版机制：`Dialogue.AddChoice(DirectoryMaster.Item("$"), …)`
        /// （`LouOperativeHelper.cs:354` / `PhoneDialogList.cs:566` 都是这么写的），
        /// 气泡文字取「下一句对白」的正文，玩家话用 `SetText("PLAYER", …)`。
        /// </summary>
        private static void SpawnIntro()
        {
            try
            {
                var client = new StoreClient();
                client.identifier = IntroClientId;
                client.displayName = LocHelper.GetLocalizedClientName(ClientNameKey);
                client.spriteName = SpriteDict.GetCaseEnjoyerSpriteName();
                StoreClientFactionSetup.InitLowerLevelCitizen(client);
                client.clientIntent = StoreClient.ClientIntent.DIALOGUE;
                // d3：他说完「拭目以待」就把场子交给原版动画
                var d3 = new Dialogue();
                d3.priority = Dialogue.IMPORTANT_PRIORITY;
                d3.SetText(client.displayName, Txt.Get("dsp_buddy_intro_2"));
                d3.SetEndAction(delegate
                {
                    // 诊断（玩家 2026-11-11「拭目以待之后就走人、后续没触发」）：
                    // 这一行出现 = 玩家已经选过选项、d3 也播完了，接下来该放原版第二段。
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：开场戏对白走完（「好吧，让我们拭目以待」），开始当场播原版开箱动画");
                    // ⚠ 这里**不能**再 CurrentClientLeave()：动画要求「他本人还站在柜台前」
                    //   （`CaseOpeningRoutine` 每帧检查 currentClientInstance，1 秒后他被送走动画就会中断）。
                    //   送人交给原版场景最后一句自己的 endAction。
                    BeginVanillaScene();
                });
                // 玩家两句：气泡文字取「下一句对白」的正文，所以玩家话本身要挂成 yes/no 的正文，
                // 再把「好吧，让我们拭目以待」串成它们的 nextDialogue —— 以前用 SetEndAction 里
                // 手动 StartDialogue(d3)，玩家反馈（澈伊）说选完就没下文了。
                var yes = new Dialogue();
                yes.SetText("PLAYER", Txt.Get("dsp_buddy_choice_yes"));
                yes.nextDialogue = d3;
                var no = new Dialogue();
                no.SetText("PLAYER", Txt.Get("dsp_buddy_choice_no"));
                no.nextDialogue = d3;
                // d1：主角台词 + 两个选项
                // ⚠ AddBasicDialog 可能重建 mainDialogue，所以必须**放在设置台词/选项之前**调用。
                client.AddBasicDialog();
                client.mainDialogue.SetText(client.displayName, Txt.Get("dsp_buddy_intro_1"));
                client.mainDialogue.priority = Dialogue.IMPORTANT_PRIORITY;
                client.mainDialogue.choices.Clear();
                client.mainDialogue.AddChoice(DirectoryMaster.Item("$"), "", "", yes, null);
                client.mainDialogue.AddChoice(DirectoryMaster.Item("$"), "", "", no, null);
                client.CompleteClientCreation();
                var mgr = PlayerStore.Instance?.storeClientManager;
                if (mgr == null) return;
                // 排到队首：玩家（风林 2026-11-11）实测「把开箱狂人弄到第一个交易对象才买得下箱子，
                // 否则箱子会被第一个客人挤掉」——开场戏也一样，别让他排在队尾等半天。
                mgr.AddNextClient(client);
                ModData.SetInt(IntroDayKey, StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1);
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：第 " + (StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1) + " 天开场戏已安排（开箱狂人带箱子来了）");
                ArmIntroWatch(client, d3);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：开场戏安排失败 " + e.Message);
            }
        }
        /// <summary>开场戏那个人现在还在店里吗（排队里或正站在柜台前）。</summary>
        internal static bool IntroActive()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                var cur = store.currentClientInstance;
                if (cur != null)
                {
                    var bp = cur.GetClientBlueprint();
                    if (bp != null && bp.identifier == IntroClientId) return true;
                }
                var mgr = store.storeClientManager;
                if (mgr != null && mgr.clientStack != null)
                {
                    for (int i = 0; i < mgr.clientStack.Count; i++)
                    {
                        var c = mgr.clientStack[i];
                        if (c != null && c.identifier == IntroClientId) return true;
                    }
                }
            }
            catch { }
            return false;
        }
        /// <summary>
        /// 开场戏的看门狗（玩家反馈 2026-11-11，长春牛霸天：「回答选项以后他就站着不动」）。
        ///
        /// 老版本用「在 SetEndAction 里手动 StartDialogue(d3)」，而 `DialogUIManager.StartDialogue`
        /// 在 `currentDialog.priority >= dialogue.priority` 时会直接 return false（见反编译
        /// `DialogUIManager.cs:250-261`）—— 于是选完选项「什么都没发生」，人和对话一起卡死，
        /// 那一天连铁卷门都关不上。0.9.405 已经改成引擎原生链路（`yes.nextDialogue = d3`），
        /// 但既然两次都是这个症状，这里再加一层兜底：
        /// 只要他站在柜台前而**对话已经彻底空了**（超过十几秒），就按「重启对白 → 强制播
        /// 『好吧，让我们拭目以待』→ 强制让他走并接原版开箱动画」的顺序推一把，绝不留死锁。
        /// </summary>
        private static void ArmIntroWatch(StoreClient client, Dialogue d3)
        {
            try
            {
                // ⚠ 必须走我们自己的协程宿主 `DspRunner.Run` ——
                //   直接在 `DialogUIManager.Instance` 上 StartCoroutine 会被扫描器判成
                //   `threads`（别人的 MonoBehaviour + this 不是 ldarg.0 =「模组被停用后仍在后台跑代码」），
                //   而这个能力 12 月 10 日之后是**直接拒绝**、且不允许靠 manifest 声明豁免的。
                //   玩家 2026-11-11 发来的模组列表截图里就是这个黄色三角 + threads 提示。
                DspRunner.Run(WatchIntro(client, d3));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：看门狗挂不上 " + e.Message);
            }
        }
        private static System.Collections.IEnumerator WatchIntro(StoreClient client, Dialogue d3)
        {
            // ① 等他就位 —— ⚠ 原来只等 1800 帧（≈30 秒），而实测日志里就是这个报的案：
            //   `[DSP] 开箱者剧情：看门狗没等到他就位，收工`（玩家 2026-11-11，v0.9.422）。
            //   店里排队一长他 30 秒内根本轮不到 → 看门狗直接收工，后面的兜底全失效。
            //   现在只要他还在店里就一直等（上限约 1 小时，仅防死循环）。
            int frames = 0;
            while (frames++ < 18000)
            {
                var s0 = PlayerStore.Instance;
                var cur0 = s0 != null ? s0.currentClientInstance : null;
                if (cur0 != null && ReferenceEquals(cur0.GetClientBlueprint(), client))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：看门狗确认他已站到柜台，开始盯对白");
                    break;
                }
                if (!IsStillInStore(client))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：看门狗发现他已经不在店里了，收工");
                    yield break;
                }
                yield return null;
            }
            var arrived = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
            if (arrived == null || !ReferenceEquals(arrived.GetClientBlueprint(), client))
            {
                yield break;
            }
            // ② 就位以后盯着「对话有没有死掉」
            float idle = 0f;
            bool talked = false;
            int recovered = 0;
            while (true)
            {
                // ⚠ 玩家 2026-11-11：「连续播了两次开箱动画」。
                //   原因：原版转盘是协程，第一个对白节点播完 `currentDialog` 就变 null，
                //   而整个动画要十几秒 —— 看门狗以为「选项之后对话卡死」，又强制
                //   `BeginVanillaScene()` 播了一遍。d3 的 endAction 一旦执行过，
                //   这条开场戏的兜底就完成了使命，看门狗立即收工，绝不重复触发。
                if (d3 != null && d3.isEndActionExecuted)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：看门狗收工（选项链路已走完，后续交给剧情协程）");
                    yield break;
                }
                var store = PlayerStore.Instance;
                if (store == null) yield break;
                var cur = store.currentClientInstance;
                if (cur == null || !ReferenceEquals(cur.GetClientBlueprint(), client))
                {
                    yield break;
         // 他走了 / 换人了，看门狗收工
                }
                bool busy = store.isClientBeingArrested
                            || (StoreUIManager.Instance != null && StoreUIManager.Instance.isShot);
                var dui = DialogUIManager.Instance;
                var cd = dui != null ? dui.currentDialog : null;
                if (cd != null || busy)
                {
                    if (cd != null) talked = true;
                    idle = 0f;
                }
                else
                {
                    idle += Time.unscaledDeltaTime;
                    float limit = talked ? StallSeconds : FirstLineSeconds;
                    if (idle >= limit)
                    {
                        idle = 0f;
                        recovered++;
                        if (recovered == 1 && !talked)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：他站在柜台前但没有对白，重开开场戏");
                            dui.StartDialogue(client.mainDialogue, forcedStart: true);
                        }
                        else if (recovered <= 2 && d3 != null && !d3.isEndActionExecuted)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：选项之后对话卡死，强制接「好吧，让我们拭目以待」");
                            dui.StartDialogue(d3, forcedStart: true);
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：开场戏推不动，直接当场播原版开箱动画");
                            _sceneDriving = false;
                            BeginVanillaScene();
                            yield break;
                        }
                    }
                }
                yield return null;
            }
        }
        /// <summary>
        /// 当场播原版开箱动画。
        ///
        /// ⚠ owner 2026-11-11 定稿：「放一个原版第二段开箱狂人进队列」→ **不要这么做**。
        ///   所以现在**不再往队列里塞任何客人**：只从 `CreateCaseEnjoyerReturning()` 那儿
        ///   **借它的开箱场景**（`allDoneDialogue` = `CreateCaseOpeningScene`），挂到当前
        ///   正站在柜台前的那位狂人身上直接播。
        ///
        /// 为什么不能凭空播：`CaseOpeningRoutine` 每帧都要 `PlayerStore.currentClientInstance` 等于
        /// 传进去的 owner，否则直接 `yield break`。而场景的 startAction 里写的就是
        /// `CaseOpeningRoutine(PlayerStore.Instance.currentClientInstance, …)` —— 所以只要**当前有个人**
        /// 站在柜台前就行，用谁的身份无所谓（同一个 NPC、同一个名字、同一张图）。
        /// </summary>
        private static void BeginVanillaScene()
        {
            if (_sceneDriving) return;
            _sceneDriving = true;
            try
            {
                var here = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                if (here == null)
                {
                    _sceneDriving = false;
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：柜台前没人，开箱动画没法播，直接走结尾");
                    SpawnEnding();
                    return;
                }
                // 只借场景，不借人：donor 不入队、不落地
                var donor = StoreClientUniqueList.CreateCaseEnjoyerReturning();
                var scene = donor != null ? donor.allDoneDialogue : null;
                if (scene == null)
                {
                    _sceneDriving = false;
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：原版开箱场景借不出来，直接走结尾");
                    SpawnEnding();
                    return;
                }
                try { scene.priority = Dialogue.IMPORTANT_PRIORITY; } catch { }   // 原版这段按「重要事件」播
                _endingPending = true;   // 这段动画结束时原版会送人走，我们要拦下来接结尾白
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：当场播原版开箱动画（不往队列里放人）");
                // ⚠ owner 2026-11-11：「删掉『Alter，咱们现在就开一个』这句话」。
                //   那句就是原版场景节点自己的正文（`dialog_case_enjoyer_open_1`）。
                //   所以这里**不把这一句显示出来**，只跑它的 startAction ——
                //   `CreateCaseOpeningScene` 的 startAction 里才是真正开演的东西
                //   （设 nonShootable / 清掉收购列表 / 关掉谈判界面 / 起 `CaseOpeningRoutine` 协程）。
                //   协程里会等「开场那句是否还在显示」，没人显示它就直接进入转盘，正好跳过这句。
                bool started = false;
                try
                {
                    if (scene.startAction != null) { scene.startAction(); started = true; }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：手动开演失败，退回正常播放 " + e.Message); }
                if (!started) DialogUIManager.Instance.StartDialogue(scene, forcedStart: true);
                DspRunner.Run(AfterOpeningScene(here));
            }
            catch (Exception e)
            {
                _sceneDriving = false;
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：开演原版动画失败，直接走结尾 " + e.Message);
                SpawnEnding();
            }
        }
        /// <summary>等开箱动画**真正演完**，然后在同一个狂人身上接结尾白。</summary>
        private static System.Collections.IEnumerator AfterOpeningScene(StoreClientInstance owner)
        {
            // ⚠ 不能用「对白空闲」判断动画结束（玩家 2026-11-11：「在开箱时就把后面的台词说了并拿出箱子」）：
            //   原版这段的转盘是 `CaseOpeningRoutine` 协程，第一个对白节点播完
            //   `currentDialog` 就会立刻变 null，可动画还在转 —— 早判就会插到动画中间去。
            //   所以改成盯**原版最后那句** `dialog_case_enjoyer_open_4`（Scheiße!）：
            //   看到它显示过、并且随后对白空了，才算动画结束。
            string lastLine = null;
            try { lastLine = LocHelper.GetLocalizedDialogue("dialog_case_enjoyer_open_4"); } catch { }
            if (!string.IsNullOrEmpty(lastLine)) lastLine = lastLine.Trim();

            bool sawLast = false;
            for (int i = 0; i < 21600; i++)     // 上限约 6 分钟，只防死等
            {
                var dui = DialogUIManager.Instance;
                var cur = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                bool gone = cur == null || !ReferenceEquals(cur, owner);
                if (gone)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：动画途中他人已经不在了，直接收尾");
                    break;
                }

                var cd = dui != null ? dui.currentDialog : null;
                string txt = null;
                try { txt = cd != null ? cd.plainText : null; } catch { }
                if (!sawLast && !string.IsNullOrEmpty(txt) && !string.IsNullOrEmpty(lastLine) && txt.Trim() == lastLine)
                {
                    sawLast = true;
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：动画播到最后一句了，等它说完再接结尾白");
                }
                if (sawLast && cd == null) break;
                yield return null;
            }
            _sceneDriving = false;
            DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：开箱动画结束，接结尾白");
            SpawnEnding();
        }

        /// <summary>结尾白：**在同一个狂人身上**接着播（owner 2026-11-11：「不要多做一个狂人，一个就够了」）。</summary>
        private static void SpawnEnding()
        {
            try
            {
                var here = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                if (here == null)
                {
                    // 柜台没人：不再另造一个客人，直接把收尾做掉，绝不出现第二个狂人。
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：柜台前没人了，不再另造狂人，直接收尾");
                    FinishStory();
                    return;
                }

                var bp = here.GetClientBlueprint();
                string name = null;
                try { name = bp != null ? bp.displayName : null; } catch { }
                if (string.IsNullOrEmpty(name)) name = LocHelper.GetLocalizedClientName(ClientNameKey);

                // owner：原版那句 Scheiße! 已经喊过了，「不！」重复，删掉 —— 从「真是点背。」开始
                // ⚠ `X.NextDialogue()` 返回的是**同一个** nextDialogue（已存在就直接返回），
                //   连着写两句 `d.NextDialogue().SetText(...)` 会把后一句覆盖掉前一句 ——
                //   玩家 2026-11-11 反馈「真是点背后就直接说就这么说定了，少了中间一句话」就是这个。
                //   必须逐层接：n1 = d.NextDialogue(); n2 = n1.NextDialogue(); …
                // 剧情（owner 定稿）：
                //   真是点背。 → 不过我有个点子，不如换你来开箱子吧？ → **玩家二选一**
                //   → 我们是朋友，你开出货也算是我开出货了。 → 就这么说定了！
                var d = new Dialogue();
                d.priority = Dialogue.IMPORTANT_PRIORITY;
                d.SetText(name, Txt.Get("dsp_buddy_end_2"));

                var n1 = d.NextDialogue();
                n1.priority = Dialogue.IMPORTANT_PRIORITY;
                n1.SetText(name, Txt.Get("dsp_buddy_end_3"));

                var n2 = n1.NextDialogue();
                n2.priority = Dialogue.IMPORTANT_PRIORITY;
                n2.SetText(name, Txt.Get("dsp_buddy_end_4"));

                var n3 = n2.NextDialogue();
                n3.priority = Dialogue.IMPORTANT_PRIORITY;
                n3.SetText(name, Txt.Get("dsp_buddy_end_5")).SetEndAction(delegate
                {
                    // 我们自己的剧情不再主动送人（owner 2026-11-11），走不走交给玩家/原版。
                    FinishStory();
                });

                // 玩家二选一：气泡文字取「下一句对白」的正文，所以选项正文挂在 yes/no 上，
                // 再把「我们是朋友…」串成它们的 nextDialogue（和开场戏那套写法一致）。
                var yes = new Dialogue();
                yes.priority = Dialogue.IMPORTANT_PRIORITY;
                yes.SetText("PLAYER", Txt.Get("dsp_buddy_end_choice_yes"));
                yes.nextDialogue = n2;

                var no = new Dialogue();
                no.priority = Dialogue.IMPORTANT_PRIORITY;
                no.SetText("PLAYER", Txt.Get("dsp_buddy_end_choice_no"));
                no.nextDialogue = n2;

                n1.choices.Clear();
                n1.AddChoice(DirectoryMaster.Item("$"), "", "", yes, null);
                n1.AddChoice(DirectoryMaster.Item("$"), "", "", no, null);

                // 直接挂到当前这位狂人身上播，不新建客户、不排队。
                DialogUIManager.Instance.StartDialogue(d, forcedStart: true);
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：结尾白在同一个狂人身上播（没有第二个狂人）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：结尾白失败 " + e.Message);
            }
        }

        /// <summary>收尾：留一个归玩家的箱子 + 把剧情标记为看完、排下一次上门。</summary>
        private static void FinishStory()
        {
            try
            {
                var crate = RandomCrate();
                if (crate != null)
                {
                    // ⚠ 必须 `isOwend: true`：`isOwend:false` 是「待售货」，
                    //   玩家一打发他走，`DismissCurrentClient → RemoveNotOwnedItemFromTable()`
                    //   会把柜台上的无主物品**直接销毁** —— 这份「留下的箱子」以前从没到过玩家手里。
                    PlayerStore.Instance.AddDirectSellingItemToTable(crate, isOwend: true, isStolen: true);
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：开箱狂人留下一个箱子 " + crate.identifier + "（已归玩家）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：留箱子失败 " + e.Message); }

            try
            {
                ModData.SetInt(IntroDoneKey, 1);
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                ModData.SetInt(NextDayKey, today + VisitEveryDays);
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：开场戏结束，下次上门第 " + (today + VisitEveryDays) + " 天");
            }
            catch { }
        }

        /// <summary>
        /// 原版开箱场景最后一句会自己把狂人送走。这段剧情里他要留下来接结尾白，
        /// 所以在「等下接结尾白」的窗口里把这次送走**拦下来**（owner：不要多做一个狂人）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class KeepBuddyForEndingPatch
        {
            private static bool Prefix()
            {
                if (!Active || !_endingPending) return true;
                try
                {
                    var cur = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                    string id = null;
                    try { id = cur != null && cur.GetClientBlueprint() != null ? cur.GetClientBlueprint().identifier : null; } catch { }
                    if (id != IntroClientId && id != SellerClientId) return true;
                    _endingPending = false;
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：拦下原版这次的送走，让他留下来接结尾白");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 调试用（`Ctrl+Alt+R`）：把开场戏的进度标记清掉，下一天开门会重新安排第 3 天那段。
        /// owner 2026-11-11：「使开箱者专精无法游玩开场部分」—— 同一份存档走完一次之后
        /// `dsp_cracker_buddy_intro_done=1` 就永远看不到那段了，这个入口用来反复验证。
        /// </summary>
        internal static void DebugResetIntro()
        {
            try
            {
                ModData.SetInt(IntroDoneKey, 0);
                ModData.SetInt(IntroDayKey, -1);
                ModData.SetInt(IntroTriesKey, 0);
                ModData.SetInt(NextDayKey, FirstVisitDay);
                _sceneDriving = false;
                _endingPending = false;
                _goodsPlacedForSeller = false;
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：调试重置 —— 开场戏标记已清，下一天开门会重新安排第 3 天那段");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：调试重置失败 " + e.Message); }
        }
        // ---------------------------------------------------------------- ③ 每周上门卖箱子
        /// <summary>每天开门调一次（幂等）。</summary>
        internal static void OnDayStart()
        {
            if (!Active) return;
            try
            {
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                if (today < FirstVisitDay) return;
                // 换天了就把「正在开演」的锁清掉：万一上一轮的协程因为换场景没跑完，
                // 这把锁卡在 true 会让后面的开场戏/动画**永远静默跳过**
                // （玩家 2026-11-11：「对话完他就走了，后续全没触发」就是这个症状的一种）。
                _sceneDriving = false;
                // 换天也把另外两个单飞标志复位：`_endingPending` 若因为「原版没送客」一直挂着，
                // 下一天会误拦第一次正常送客；`_goodsPlacedForSeller` 挂住会让卖家不摆货。
                _endingPending = false;
                _goodsPlacedForSeller = false;
                // 先看开场戏
                if (ModData.GetInt(IntroDoneKey, 0) != 1)
                {
                    // ⚠ 以前这里是「今天已经安排过就直接 return」。问题是那天如果中途读了档
                    // （存档里的他其实没跟过来），这一天就永远等不到开场戏，而且 IntroDoneKey
                    // 一直是 0 —— 后面的「每周卖箱子」也跟着永远不开始。所以改成：
                    // 排过、人也确实还在 → 不重复；排过但人没了 → 当场重排一次。
                    bool arrangedToday = ModData.GetInt(IntroDayKey, -1) == today;
                    if (arrangedToday && IntroActive()) return;
                    // ⚠ 再补一层（玩家 2026-11-11，蛋饼饼饼）：「开箱狂人一直来，什么都不干，
                    // 每天占一个位子」—— 开场戏如果玩家每次都直接把他呼掉/对白没走完，
                    // IntroDoneKey 永远不置 1，于是**每天都重排一次**、每天白占一个排队位。
                    // 排满 IntroMaxTries 次还走不完就放弃开场戏，直接进「每周卖箱子」。
                    int tries = ModData.GetInt(IntroTriesKey, 0);
                    if (tries >= IntroMaxTries)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：开场戏排了 " + tries
                                         + " 次都没走完，放弃开场戏，直接进入每周卖箱子");
                        ModData.SetInt(IntroDoneKey, 1);
                        ModData.SetInt(NextDayKey, today + VisitEveryDays);
                        return;
                    }
                    if (arrangedToday)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：今天排过开场戏但他不在店里（中途读档？），重新安排");
                    }
                    ModData.SetInt(IntroTriesKey, tries + 1);
                    SpawnIntro();
                    return;
                }
                int next = ModData.GetInt(NextDayKey, FirstVisitDay);
                if (today < next) return;
                // ⚠ 技术债 MD-04（2026-12-22）：以前是「先记日子再放人」。放人失败（客户没造出来 /
                //   storeClientManager 没就绪 / 被原版挡板静默丢掉 / 抛异常）时 NextDayKey 也已经被
                //   记成 7 天后 ⇒ 他整整一周不来（玩家眼里的「放人失败 → 整周无故缺席」）。
                //   现在反过来：**先确认他真的排进今天的队列，才落键**。任何失败都不落键
                //   （today 仍 >= next），下次开门/下一天立刻重试；成功落键后同一天再调也不会重复 ——
                //   队列里已有他就直接算成功（不会多排第二位）。
                _goodsPlacedForSeller = false;
                var client = BuildSeller();
                if (client == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：卖家没造出来，本次不落 NextDayKey（保持可重试），下次开门重试");
                    return;
                }
                var mgr = PlayerStore.Instance?.storeClientManager;
                if (mgr == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：storeClientManager 还没就绪，本次不落 NextDayKey（保持可重试）");
                    return;
                }
                string why;
                // 排队首：不然他一天都可能排不到（风林实测）
                var queued = QueueSeller(client, mgr, out why);
                if (queued == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：没排进今天的队列（" + why + "），本次不落 NextDayKey（保持可重试）");
                    return;
                }
                // 人确实在队列里了 —— 这才落键（幂等：同一天重复调用会命中上面的「已在队列」分支）
                ModData.SetInt(NextDayKey, today + VisitEveryDays);
                // ⚠ 货必须等他**走到柜台前**再摆（玩家 2026-11-11 反馈，龙回首皆成空）：
                //   「一开门柜台就有个箱子，没法交互，买不了开不了，呼下一个顾客就消失了」。
                //   原因：原来在 BuildSeller 里就把箱子塞进柜台，而那时他还在排队，
                //   箱子的 owner 是 false（要靠他卖给你），现场没有卖家 → 既不能买、也不能开，
                //   等他被叫走/换下一位时柜台被清 → 箱子凭空消失。
                //   现在改成协程等他成为 currentClientInstance 之后再摆。
                ServeGoodsWhenArrived(queued);
                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：开箱狂人第 " + today + " 天上门卖箱子（下一次 "
                          + (today + VisitEveryDays) + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：上门失败 " + e.Message);
            }
        }
        /// <summary>
        /// 把卖家排进今天的队列，返回**队列里那个实例**（失败返回 null，原因走 why）。
        ///
        /// 技术债 MD-04 的成功判据：`AddNextClient` 返回 void，冷却 / 重复 / 原版挡板
        /// （告密者 / 禁售集市 / 流行文化）会静默丢掉，所以不能「调完就当成功」。
        /// 判据同 `LuckySupply.QueueClient`：队列里已按 id 有他 ⇒ 目的已达成（返回已有的那个实例，
        /// 免得摆货协程按引用匹配不上）；否则插队首后要求「长度 +1 且 [0] 就是他」。
        /// </summary>
        private static StoreClient QueueSeller(StoreClient client, StoreClientManager mgr, out string why)
        {
            why = null;
            try
            {
                var stack = mgr.clientStack;
                if (stack == null) { why = "clientStack 还没就绪"; return null; }
                // 已经在今天的队列里 = 本次目的已达成，返回已在队里的那个实例（重复上门会很怪）
                for (int i = 0; i < stack.Count; i++)
                {
                    var c = stack[i];
                    if (c != null && c.identifier == client.identifier) return c;
                }
                int before = stack.Count;
                mgr.AddNextClient(client);
                if (stack.Count <= before || !ReferenceEquals(stack[0], client))
                {
                    why = "被原版挡板/冷却静默丢掉了";
                    return null;
                }
                return client;
            }
            catch (Exception e)
            {
                why = "排队时抛异常 " + e.Message;
                return null;
            }
        }
        /// <summary>等他站到柜台前再摆货（见 OnDayStart 里的说明）。</summary>
        private static void ServeGoodsWhenArrived(StoreClient client)
        {
            try { DspRunner.Run(PlaceGoodsRoutine(client)); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：摆货协程挂不上 " + e.Message); }
        }
        private static System.Collections.IEnumerator PlaceGoodsRoutine(StoreClient client)
        {
            // ⚠ 玩家反馈（2026-11-11，长春牛霸天）：「狂人说话会多说两句，但依然没有卖箱子，
            //   几天后门口突然出现箱子（人不在）」—— 原因之一就是**这里等太短**：
            //   原来只等 1800 帧（约 30 秒），可店里排队的人一多，他可能几分钟后才走到柜台，
            //   协程早就放弃了 → 他来了、柜台上什么都没有。
            //   现在改成：只要他还在这家店里（排队中或已到柜台）就一直等，他真被叫走/离店才放弃。
            for (int frames = 0; frames < 18000; frames++)
     // 上限约 1 小时，仅防死循环
            {
                var s = PlayerStore.Instance;
                if (s == null) yield break;
                var cur = s.currentClientInstance;
                if (cur != null && ReferenceEquals(cur.GetClientBlueprint(), client))
                {
                    if (!_goodsPlacedForSeller) PlaceCrates();   // startAction 已经摆过就别重复
                    // 兜底重试（玩家 2026-11-14「开箱人他来了不卖箱子，啥也不带就搁那站着」）：
                    // 第一次摆货可能撞上「他刚入场、柜台状态还没就绪」而整批被拒；再试 3 次（间隔约 1 秒）。
                    for (int retry = 0; retry < 3 && !_goodsPlacedForSeller; retry++)
                    {
                        for (int f = 0; f < 60; f++) yield return null;
                        PlaceCrates();
                    }
                    if (!_goodsPlacedForSeller)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：他到柜台了但一个箱子都没摆上（重试 3 次仍失败，"
                                         + "identifier=" + client.identifier + "）—— 看上面 TryAdd/随机箱子 的告警定位原因");
                    }
                    yield break;
                }
                if (!IsStillInStore(client))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：开箱狂人已经不在店里了（被叫走？），这一趟不摆箱子");
                    yield break;
                }
                yield return null;
            }
            DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：等开箱狂人到柜台超时（~1 小时），这一趟不摆箱子");
            yield break;
        }
        /// <summary>他还在店里吗（排在队列里，或正站在柜台前）。</summary>
        private static bool IsStillInStore(StoreClient client)
        {
            try
            {
                var s = PlayerStore.Instance;
                if (s == null) return false;
                var cur = s.currentClientInstance;
                if (cur != null && ReferenceEquals(cur.GetClientBlueprint(), client)) return true;
                var mgr = s.storeClientManager;
                if (mgr == null || mgr.clientStack == null) return false;
                for (int i = 0; i < mgr.clientStack.Count; i++)
                {
                    if (ReferenceEquals(mgr.clientStack[i], client)) return true;
                }
            }
            catch { }
            return false;
        }
        /// <summary>这一趟摆出去、还没被买走的箱子（他走的时候要一起清掉，别留「没人卖的箱子」）。</summary>
        private static readonly System.Collections.Generic.List<GameItem> _placedCrates =
            new System.Collections.Generic.List<GameItem>();
        /// <summary>
        /// 开箱狂人离开时，把他没卖掉的箱子一起清掉。
        ///
        /// 玩家反馈（2026-11-11，长春牛霸天）：「柜台上突然出现箱子（人不在），可以拖动但无法进行其他操作，
        /// 应该是判定为狂人的物品且没有买下来，等下一个人到来时会清除掉上一个人的物品。」
        /// 那些就是 owner=false 的「待售货」，卖家一走就没人能卖了，只能等原版换人时清场。
        /// 这里主动清：只清**还没被买下**（`IsItemOwned == false`）的那些。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class SellerLeaveCleanupPatch
        {
            private static void Prefix()
            {
                if (!Active) return;
                if (_placedCrates.Count == 0) return;
                try
                {
                    string who = null;
                    try { who = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()?.identifier; } catch { }
                    if (who != SellerClientId) return;
                    int removed = 0;
                    foreach (var it in _placedCrates)
                    {
                        if (it == null) continue;
                        bool owned = true;
                        try { owned = GeneralHelper.IsItemOwned(it); } catch { }
                        if (owned) continue;
                       // 玩家已经买了，别动
                        try { it.Destroy(); removed++; } catch { }
                    }
                    _placedCrates.Clear();
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：他走了，柜台剩下 " + removed + " 个没卖掉的箱子已清掉");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：清理剩余箱子失败 " + e.Message);
                }
            }
        }
        /// <summary>在柜台摆 1 个随机箱子（必须在他已经站在柜台前的时候调用）。</summary>
        private static void PlaceCrates()
        {
            // 这一趟已经摆过就别重复（startAction 与协程都会调到这里）
            if (_goodsPlacedForSeller) return;
            try
            {
                // 货：每周 1 个随机箱子（owner 2026-12-18：「每周来一次并卖一个箱子」；口径同原版偷货箱子）
                int n = CratesPerVisit;
                // ⚠ 玩家反馈（2026-11-11，猪皮）：「开箱狂人连来两天，但柜台什么都没有。」
                // 原因：void 版 `AddDirectSellingItemToTable` 在柜台塞满时会把物品**静默销毁**
                // （日志 `Destroyed unplaced items … front counter full`）。
                // 改用会返回成败的 `TryAddDirectSellingItemToTable`：放不下就记账，下一趟再补。
                int owed = ModData.GetInt(CrateOwedKey, 0);
                int want = owed + n;
                int placed = 0;
                var store = PlayerStore.Instance;
                for (int i = 0; i < want; i++)
                {
                    var crate = RandomCrate();
                    if (crate == null)
                    {
                        // 以前这里静默 break → 玩家看到「人来了、柜台空的」却查不出原因。
                        DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：随机箱子造不出来（第 " + i
                                         + " 个，PreBuiltItemHelper 返回 null）");
                        break;
                    }
                    if (!store.TryAddDirectSellingItemToTable(crate, isOwend: false, isStolen: true))
                    {
                        Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：TryAdd 拒绝摆放（第 " + i + " 个，"
                                         + crate.identifier + "），店状态="
                                         + (store != null ? store.storeState.ToString() : "?"));
                        break;
                    }
                    placed++;
                    _placedCrates.Add(crate);
      // 记下来：他走的时候要把没卖掉的清掉
                }
                int left = want - placed;
                ModData.SetInt(CrateOwedKey, left);
                if (left > 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：柜台放不下，欠 " + left + " 个箱子留到下一趟"
                                     + "（这次摆出 " + placed + "/" + want + "）");
                }
                else if (owed > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：把上次欠的 " + owed + " 个箱子一起补上了");
                }
                _goodsPlacedForSeller = placed > 0;

                if (placed == 0 && want > 0)
                {
                    // ⚠ 玩家反馈（2026-11-11，GIFT / 长春牛霸天）：「狂人来了不带东西」。
                    //   柜台真放不下（或 TryAdd 被拒）时，以前只是「记账下一趟再补」，
                    //   玩家这一趟就是空手 —— 现在直接塞进玩家自己的物品栏，绝不空手。
                    int given = 0;
                    for (int i = 0; i < want; i++)
                    {
                        var c = RandomCrate();
                        if (c == null) break;
                        try { ModHelper.MoveItemToInventory(c); } catch { }
                        if (c.parentInventory != null) given++;
                    }
                    left = Math.Max(0, want - given);
                    ModData.SetInt(CrateOwedKey, left);
                    if (given > 0)
                        DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：柜台放不下，改把 " + given
                                         + " 个箱子直接放进物品栏（还欠 " + left + " 个）");
                    _goodsPlacedForSeller = given > 0;
                }

                DiagSwitch.Log(Plugin.LogTag + " 开箱者剧情：柜台摆出 " + placed + " 个箱子（他要卖给你的）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：摆箱子失败 " + e.Message);
            }
        }
        /// <summary>造一个「卖随机箱子」的开箱狂人：只造人，货由 `PlaceCrates` 在他到柜台后摆。</summary>
        private static StoreClient BuildSeller()
        {
            try
            {
                var client = new StoreClient();
                client.identifier = SellerClientId;
                client.displayName = LocHelper.GetLocalizedClientName(ClientNameKey);
                client.spriteName = SpriteDict.GetCaseEnjoyerSpriteName();
                StoreClientFactionSetup.InitLowerLevelCitizen(client);
                client.AcceptingContrabandOverride = true;
                client.clientIntent = StoreClient.ClientIntent.SELL;
      // 他卖给我们
                client.mainDialogue.SetText(client.displayName, Txt.Get(GreetKeys[
                    Mathf.Clamp(UnityEngine.Random.Range(0, GreetKeys.Length), 0, GreetKeys.Length - 1)]));
                // ⚠ 必须在他这句招呼**开始播之前**就把箱子摆上柜台：
                //   原版对 SELL 客户在 `OnAnyAction` 里会检查「柜台上有没有他的货」，
                //   一件都没有就直接走 `allDoneDialogue`（= 说一句就送客）。
                //   玩家 2026-11-11：「狂人本该出手箱子，但是给我看了一眼箱子就走了」。
                //   放在 startAction 里是最早能安全摆货的时机（那时他已经在柜台前）。
                client.mainDialogue.SetStartAction(delegate
                {
                    try { PlaceCrates(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：开场摆货失败 " + e.Message); }
                });
                client.AddBasicDialog();
                client.CompleteClientCreation();
                return client;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：造开箱狂人失败 " + e.Message);
                return null;
            }
        }
        /// <summary>
        /// 随机造一个物资箱。
        ///
        /// ⚠ 诊断（2026-11-11，猪皮「开箱狂人连来两天，柜台什么都没有」）：
        /// 原来这里调 `PreBuiltItemHelper.LootCrateSecurity()/LootCrateMedical()/…`。
        /// 而**开局那 2 个箱子**走的是 `CrackerScenario.GrantCrate` → `ModHelper.SpawnItem("loot_crate_xxx")`，
        /// 那条一直是好的。`PreBuiltItemHelper.CreateLootCrate(...)` 是给「客户端库存生成」那个上下文用的
        /// （它内部要滚原版战利品表、按幸运盖章），在日用流程里被我们直接调用时容易抛异常/返回 null，
        /// 又被我们的 try/catch 吞掉 → 人就来了、柜台是空的。
        ///
        /// 所以改成和开局箱子**同一条路**：`ModHelper.SpawnItem(箱子 id)`，并保留一层兜底。
        /// </summary>
        private static GameItem RandomCrate()
        {
            string id = Crates[Mathf.Clamp(UnityEngine.Random.Range(0, Crates.Length), 0, Crates.Length - 1)];
            try
            {
                var item = ModHelper.SpawnItem(id);
                if (item != null)
                {
                    // owner 定稿（2026-11-11）：生成箱子走**白名单制，只产原版箱子**。
                    // 和开局那 2 个箱子同一套处理：
                    //   ① 清掉原版掉落表里 identifier 为空的假物品（会显示成「?」）；
                    //   ② 整箱都是空的（掉落表被别的 mod 改坏）→ 用我们的白名单重填。
                    int kept = CrackerScenario.SanitizeCrate(item);
                    if (kept <= 0)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：箱子 " + id + " 内容为空，改用白名单重填");
                        CrackerScenario.FillCrateByWhitelist(item, id);
                    }
                    return item;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 开箱者剧情：SpawnItem 返回 null（" + id + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者剧情：SpawnItem 失败（" + id + "）" + e.Message);
            }
            return null;
        }
    }}