using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 耐心有限（+1，红）：顾客只会停留一分钟。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 真正站在柜台前的顾客 = `PlayerStore.Instance.currentClientInstance`。
    ///   · 原版**没有**通用的"顾客耐心/超时离店"计时器：
    ///     `StoreClient.clientImpatience` 只被鉴定服务（AppraisalServiceHelper）用，和站柜台无关。
    ///     所以这里自己计时：顾客一到柜台开始记，满 60 秒就按"叫号未成交"的方式请走。
    ///   · 逐帧入口：`StoreUIManager.Update()`（private，Harmony 可以补私有方法）。
    ///   · 请走接口：`PlayerStore.TryPlayerDismissCurrentClient(bool callNextWhenPossible = true)`。
    ///
    /// 注意：和「店大欺客」同时选会叠加——超时被请走的那位顾客同样会扣声望（原版口径就是"没成交就被叫走"）。
    /// </summary>
    internal static class PatienceLimit
    {
        /// <summary>停留时间上限（秒）。</summary>
        internal const float StaySeconds = 60f;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPatienceLimit);

        private static StoreClientInstance _watched;
        private static float _arrivedAt;

        internal static void ResetSession()
        {
            _watched = null;
            _arrivedAt = 0f;
        }

        /// <summary>每帧检查（由 StoreUIManager.Update 的 Postfix 驱动）。</summary>
        internal static void Tick()
        {
            if (!Active) return;
            // ⚠ 枪击 / 警官到场 / 逮捕这整段状态机里，一分钟计时器必须完全停手（根因见 InSecuritySequence）。
            if (InSecuritySequence()) { ResetSession(); return; }
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                var current = store.currentClientInstance;
                if (current == null)
                {
                    ResetSession();
                    return;
                }

                // 只对「真正来买卖的顾客」计时（玩家 池无岸 报：盘查、博士、剧情、联机 mod 都被一分钟逼走）。
                // 原版 `FadeMode.OnClick` 判「能不能点他做生意」用的就是这几个 intent：
                //   DIALOGUE / INSPECTION / SPECIAL / RENT 不可交易。这里反过来只认可交易的 intent。
                if (!IsTradingClient(current))
                {
                    ResetSession();
                    return;
                }

                if (current != _watched)
                {
                    _watched = current;
                    _arrivedAt = Time.time;
                    DiagSwitch.Log(Plugin.LogTag + " 耐心有限：顾客到柜台，开始 60 秒计时");
                    return;
                }

                // ⚠ 改造体**永不**自动请走。
                //
                // 玩家「名字太长脑子不好」2026-11-19 报：「開了百萬大軍後，第二天結束大概率被改造體同化，
                //   我加了鑑定 mod，確認沒有放過任何一個改造體」。
                // 反编译核实：请走一个改造体 = 原版「放走改造体」→
                //   `PlayerStore.DismissCurrentClient`（PlayerStore.cs:1629-1635）里 `isAug && !isShot`
                //   → `AugHelper.OnAugLeftAlive`（AugHelper.cs:125-130）→ `augPresence += 10/15/16`；
                //   而结局门槛是 `augPresence >= 100`（EndOfDayUIManager.cs:271，开局 15 —— PlayerStore.cs:827）。
                // 也就是说：这条特质替玩家把改造体「放走」了，玩家自己是没按过请走的 ——
                //   所以他会说「我一个都没放过」，presence 却一路涨。
                // 改造体必须由玩家自己决定（开枪 or 请走），计时器不替玩家做这个决定。
                if (IsAug(current)) return;

                if (Time.time - _arrivedAt < StaySeconds) return;

                // 超时：请走
                var name = SafeName(current);
                ResetSession();
                StoreUIManager.Instance?.Notify(Txt.Get("dsp_patience_limit_timeout"));
                DiagSwitch.Log(Plugin.LogTag + " 耐心有限：顾客停留满 " + StaySeconds + " 秒，请走（"
                          + name + "）");
                // owner 2026-11-24 bug：「耐心有限触发顾客离开会自动叫下一个顾客」。
                // `TryPlayerDismissCurrentClient()` 默认 `callNextWhenPossible = true`：
                // 顾客离店动画结束（FadeMode.cs:296 `if (!callNextWhenPossible) return;`）就会
                // `TryCallNextClient()` 自动叫下一位。耐心有限是「他待不住自己走」，
                // 不该替玩家叫下一位 → 传 false，让玩家自己按铃。
                // （玩家自己在选项里开了「自动叫下一位」时仍会叫，那是他要求的。）
                try { store.TryPlayerDismissCurrentClient(callNextWhenPossible: false); }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 耐心有限：请走失败 " + e.Message);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 耐心有限：计时失败 " + e.Message);
            }
        }

        /// <summary>
        /// 这位站柜台的到底是不是「买东西/卖东西」的顾客。
        /// 盘查（INSPECTION）、剧情对白（DIALOGUE）、特殊（SPECIAL）、收租（RENT）、
        /// 信息贩子 / 委托 / 鉴定 / 远征等一律不算 —— 这些不是"逛店"，不该吃一分钟。
        /// </summary>
        private static bool IsTradingClient(StoreClientInstance instance)
        {
            try
            {
                var bp = instance.GetClientBlueprint();
                if (bp == null) return false;
                switch (bp.clientIntent)
                {
                    case StoreClient.ClientIntent.BUY:
                    case StoreClient.ClientIntent.SELL:
                    case StoreClient.ClientIntent.SELLNBUY:
                    case StoreClient.ClientIntent.BARTER:
                    case StoreClient.ClientIntent.WHOLESALE:
                    case StoreClient.ClientIntent.GUNSMITH:
                        return true;
                    default:
                        return false;
                }
            }
            catch { return false; }
        }

        /// <summary>这位站柜台的到底是不是改造体（`StoreClient.isAug`，StoreClient.cs 字段）。</summary>
        private static bool IsAug(StoreClientInstance instance)
        {
            try
            {
                var bp = instance.GetClientBlueprint();
                return bp != null && bp.isAug;
            }
            catch { return false; }
        }

        private static string SafeName(StoreClientInstance instance)
        {
            try
            {
                var blueprint = instance.GetClientBlueprint();
                return blueprint != null ? blueprint.displayName : "?";
            }
            catch { return "?"; }
        }

        // ---------------------------------------------------------------- 枪击 / 逮捕流程：一律停手 + 死锁自救
        //
        // 玩家私信（Uika_Bamgkompany，2026-11-17 22:32）：
        //   「改造体属于顾客，会吃到耐心有限，1 分钟过了会直接跑，但枪毙了改造体之后赶来的警官也会继承计时，
        //     但 1 分钟到了地上的尸体又跑不了，无法交易，无法对话，无法赶走，无法关门，
        //     只能跟警官面面相觑，不得不读档重来。」
        //
        // 反编译核实的完整链条：
        //   ① 枪击：`StoreUIManager.Shoot()` 置 `isShot = true`、`shotClientInstance`（StoreUIManager.cs:1300-1301），
        //      并由 `lockShutterButtonFlag++`（:1107）**锁死快门按钮**；尸体只是表现，`currentClientInstance`
        //      仍然是那个改造体（`GameItem` 尸体不在顾客槽里，所以「尸体继承了计时」其实是同一个 `StoreClientInstance`）。
        //   ② 警官到场：`StoreUIManager.OnGenericArrived("SEC")`（:924-936）——`isHandlingShootout` 为真时
        //      **只播一段 `SecShootoutDialog` 然后 return**，不新建任何 `StoreClient`；「警官」是场景对象
        //      `secGameObject`，不是顾客，所以它根本没有可交易的意图。
        //   ③ 收尾只在对话结束：`OnArrestDialoguePlayed()`（:889）→ `DismissCurrentClient` + `StartLeaveSec()`，
        //      而 `StartLeaveSec()`（:895-909）才是复位 `isShot` / `isHandlingShootout` / `isClientBeingArrested` 的地方。
        //   ④ 我们踩的坑：计时器到点调 `TryPlayerDismissCurrentClient()` → `DismissCurrentClient(…, interruptDialog: true)`
        //      → `DialogUIManager.InterruptDialog()` **把那段对话打断** → ③ 的收尾永远不执行
        //      → `isHandlingShootout` / `isClientBeingArrested` 永久为 true，快门锁还挂着
        //      → `PlayerStore.CanNextClient()`（PlayerStore.cs:1353-1360）恒 false
        //      → 没人能上柜台（无法交易/对话/驱赶），快门锁着不能关门睡觉（`EndNight` 里那条
        //        `ClearArrestState()` 也永远走不到）→ 彻底死锁，只能读档。
        //
        // 所以：这段流程里**一次都不许触发超时请走**；另外给已经被旧版本卡住的存档加一条保守自救。

        /// <summary>
        /// 现在是不是处在「枪击 → 警官到场 → 逮捕对话」这段状态机里。
        /// 判据全部用原版公开状态，任何一个为真就不插手：
        ///   `isHandlingShootout` / `isClientBeingArrested`（PlayerStore 字段）、
        ///   `StoreUIManager.isShot` / `shotClientInstance`、`lockShutterButtonFlag > 0`。
        /// </summary>
        private static bool InSecuritySequence()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return true;          // 状态读不到就按「正在流程里」处理，宁可不插手
                if (store.isHandlingShootout) return true;
                if (store.isClientBeingArrested) return true;
                if (store.lockShutterButtonFlag > 0) return true;
            }
            catch { return true; }
            try
            {
                var ui = StoreUIManager.Instance;
                if (ui != null && (ui.isShot || ui.shotClientInstance != null)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 死锁自救：旧版本（≤0.9.663）踩过上面那条链之后，`isHandlingShootout` / `isClientBeingArrested`
        /// 会一直是 true，而且 `isShot` / `shotClientInstance` 也一起残留（它们同样只在跑不到的
        /// `StartLeaveSec()` 里复位）—— 所以**不能**用「isShot 为空」当判据，那样永远救不到。
        ///
        /// 只在**确实什么都没在发生**的时候才动手，条件全部满足才修：
        ///   · `isHandlingShootout || isClientBeingArrested` 为真（要救的对象）；
        ///   · 没有对白、没有警官独白在播（`currentDialog == null` 且 `isSecMonologuePlaying == false`）
        ///     —— 独白还在播 = 流程还在正常走；
        ///   · 这个状态已经持续 ≥ `StuckGraceSeconds`（10 秒），避开黑屏序列那 0.35 秒的过渡。
        /// 修法直接调原版自己的 `StoreUIManager.StartLeaveSec()`（它做的正是 `isShot = false` /
        /// `shotClientInstance = null` / `isHandlingShootout = false` / 警官退场），
        /// 再补它不管的两样：`isClientBeingArrested` 与 `lockShutterButtonFlag`；
        /// 若柜台上还挂着顾客，再补一次 `DismissCurrentClient`（见方法内 2026-12-14 注释）。
        /// </summary>
        private const float StuckGraceSeconds = 10f;
        private static float _stuckSince = -1f;

        internal static void RepairStuckSecurityState()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) { _stuckSince = -1f; return; }

                bool leaked = false;
                try { leaked = store.isHandlingShootout || store.isClientBeingArrested; } catch { }
                if (!leaked) { _stuckSince = -1f; return; }

                // ⚠ 2026-12-14 玩家报告「杀完改造体卡死在和治安部对话的环节，杀了也卡、放了也卡」：
                //   原判据要求 `currentClientInstance == null` 才动手，但**枪击/逮捕流程里它一直不为 null** ——
                //   尸体只是表现，柜台上的 `currentClientInstance` 还是那个改造体（见上面 ① 的注释），
                //   直到 `OnArrestDialoguePlayed()` 里那句 `DismissCurrentClient` 跑完才会变 null。
                //   而玩家卡死恰恰就是「那句 DismissCurrentClient 之前/之中断掉了」⇒ 旧判据**永远不成立**，
                //   这条自救对真实现场从来没生效过（只有读档后 currentClientInstance 恰好为空时才救得到）。
                //
                //   现在改成：**柜台上有顾客也允许自救**，但必须同时满足「这段状态已经持续 ≥ 10 秒」
                //   且「没有任何对白/独白在播」。后者是关键安全闸 —— 流程正常推进时一定在播对话，
                //   播完立刻会走收尾；只有「没对话了、柜台还挂着、标志还漏着」才是真死锁。
                //   有顾客时不额外要求，因为要救的正是「顾客还在、对话没了」这种局面。
                bool hasClient = false;
                try { hasClient = store.currentClientInstance != null; } catch { }

                // 独白/对话还在播 = 流程还在正常走（黑屏序列那段也算），不插手。
                // ⚠ 这里必须比原来更严：对话正常结束时 `EndConversation()` 会把 `currentDialog` 置 null，
                //   而 `OnArrestDialoguePlayed()` 是**紧接着**才调 `DismissCurrentClient` + `StartLeaveSec`。
                //   两者之间虽然只隔一帧，但如果只看 `currentDialog == null` 就动手，
                //   等于和原版收尾抢跑。所以再加两道闸：
                //     ① `isWaitingForManualAdvance`（等玩家点继续/等选项）一律不插手；
                //     ② 黑屏序列在跑（`savingTMP` 显示中）不插手 —— 逮捕收尾走的就是黑屏序列。
                bool dialogBusy = false;
                try
                {
                    var dlg = DialogUIManager.Instance;
                    dialogBusy = dlg != null && (dlg.currentDialog != null
                                                 || dlg.isSecMonologuePlaying
                                                 || dlg.isWaitingForManualAdvance);
                }
                catch { }
                if (dialogBusy) { _stuckSince = -1f; return; }

                // 黑屏/过场正在播（逮捕收尾就在这段里）→ 不插手
                try
                {
                    var ui0 = StoreUIManager.Instance;
                    if (ui0 != null && ui0.savingTMP != null && ui0.savingTMP.gameObject.activeSelf)
                    {
                        _stuckSince = -1f;
                        return;
                    }
                }
                catch { }

                if (_stuckSince < 0f) { _stuckSince = Time.time; return; }
                if (Time.time - _stuckSince < StuckGraceSeconds) return;

                bool shotFlag = false; string shotId = "无";
                try
                {
                    var ui = StoreUIManager.Instance;
                    if (ui != null) shotFlag = ui.isShot;
                }
                catch { }
                try
                {
                    var ui2 = StoreUIManager.Instance;
                    var sc = ui2 != null ? ui2.shotClientInstance : null;
                    var bp = sc != null ? sc.GetClientBlueprint() : null;
                    if (bp != null) shotId = bp.identifier;
                }
                catch { }

                DiagSwitch.Warn(Plugin.LogTag + " 耐心有限：检测到枪击/逮捕状态机泄漏（isShot=" + shotFlag
                                 + " 枪击对象=" + shotId
                                 + " 柜台上还有顾客=" + hasClient
                                 + " isHandlingShootout=" + store.isHandlingShootout
                                 + " isClientBeingArrested=" + store.isClientBeingArrested
                                 + " 快门锁=" + store.lockShutterButtonFlag + "）→ 调 StartLeaveSec() 复位，解除死锁");
                // ⚠ 2026-12-16 深审 A5：**顺序必须照原版** —— 先 `DismissCurrentClient`，后 `StartLeaveSec`。
                //   反编译 `StoreUIManager.OnArrestDialoguePlayed()`（:886）原件就是这个顺序：
                //       PlayerStore.Instance.DismissCurrentClient(callNextWhenPossible:false, right:false);
                //       StartLeaveSec();
                //   而 `StartLeaveSec()` 会把 `isShot` 置回 false，`DismissCurrentClient` 里有一句
                //       `if (isAug && !StoreUIManager.Instance.isShot) AugHelper.OnAugLeftAlive();`
                //   ⇒ 原实现「先 StartLeaveSec 再 Dismiss」等于**把击毙的改造体算成放走**：
                //      `augPresence += Difficulty.Rules.augLeftAlivePresenceRise`（存在感凭空上涨、
                //      影响夜间事件难度）并写进 NightLog。玩家视角 = 「我打死了，存在感却涨了」。
                //   所以这里严格照原版：先收尾顾客（此时 isShot 仍为 true），再清状态机。
                //   传 `interruptDialog:false`：此刻已无对话在播（上面已判 dialogBusy），也不能再打断别的东西；
                //   `callNextWhenPossible:false` 不替玩家叫下一位。
                if (hasClient)
                {
                    try { store.DismissCurrentClient(callNextWhenPossible: false, right: false, interruptDialog: false); } catch { }
                }
                // 原版收尾（跑不到的那个）：isShot / shotClientInstance / isHandlingShootout / 独白 / 警官退场
                try { StoreUIManager.Instance?.StartLeaveSec(); } catch { }
                // StartLeaveSec 不管的两样
                try { store.isHandlingShootout = false; } catch { }
                try { store.isClientBeingArrested = false; } catch { }
                try { store.lockShutterButtonFlag = 0; } catch { }
                _stuckSince = -1f;
            }
            catch { }
        }

        // ---------------------------------------------------------------- 逐帧入口
        [HarmonyPatch(typeof(StoreUIManager), "Update")]
        internal static class UpdatePatch
        {
            private static void Postfix()
            {
                // 自救不看 `Active`：这局把特质移除了，存档里泄漏的标志也得能出来。
                RepairStuckSecurityState();
                if (!Active) return;
                Tick();
            }
        }
    }
}
