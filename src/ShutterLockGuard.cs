using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 卷帘门锁自愈（P0「打不开卷帘门」；玩家 Yakumo_inori 2026-12-11 报：
    /// 「我在第 49 天打不开卷帘门了。把创意工坊一个一个试过，只有加「神人」模组才打不开；
    ///   怀疑是贷款买房的，因为 49 天刚好是第七周星期天，是按揭日。」
    ///   同一位玩家补充：这一周房东来推销售水机/售货机（`rentValue += 150`）他选了，正好撞上按揭日。）
    ///
    /// =====================================================================================
    /// 为什么会卡住（反编译钉死，游戏 0.46D，产物在 `D:\psmod\_dump\game046\_global`）
    /// =====================================================================================
    /// `StoreShutterButton.OpenShutter()`（StoreShutterButton.cs:91-106）的顺序是：
    ///     93   PlayerStore.Instance.OnShutterOpened();        // 排今天的顾客（GenerateClient）
    ///     94   PlayerStore.Instance.OpenShutter();             // storeState = OPEN
    ///     95   ToggleShutterDoor();                            // 门开始升起
    ///     96   PlayerStore.Instance.lockShutterButtonFlag++;    // ← 上锁
    ///     97   OnShutterDoorOpenMorning();                    // 早晨流程，约 90 行、几十个静态 helper
    ///     98   EmporiumEntry.Instance.ShowFrontArea();
    ///     99   PlayerStore.Instance.OnLateShutterOpen();
    ///    100   StartCoroutine(MetaHelper.WaitAndDo(duration, () => { lockShutterButtonFlag--; … }));
    ///
    /// 也就是「上锁」在 :96，「解锁」要等 :100 那个**协程**（2.75 秒后）才发生。
    /// :97 / :98 / :99 任何一处抛异常 → :100 的 `StartCoroutine` 根本不会被执行：
    ///   · `lockShutterButtonFlag` 永远停在 1；
    ///   · `OnClick()`（:62-65）看到 `> 0` 直接 `return` —— 之后**每一次点卷帘门都没有任何反应**；
    ///   · 而且这条路径**没有任何自愈点**：`PlayerStore.OnShutterOpened()` 开头那句
    ///     `lockShutterButtonFlag = 0`（PlayerStore.cs:1501）排在 OnClick 的早退之后，同样永远跑不到。
    ///
    /// 为什么「卸掉 mod / 重开游戏就好了」：`lockShutterButtonFlag` 是
    /// `[ES3NonSerializable]`（PlayerStore.cs:611-612），**不进存档** —— 重启或读档就归零。
    /// 这正好对上玩家「一个一个卸 mod 试」时的表现（卸到只剩我们时又复现）。
    /// ⇒ 卡住的不是存档，是一次「上锁了但没解锁」的运行时状态；
    ///   所以修法不应该是 «修某一条抛出路径»（那条路径可能来自原版、也可能来自任一第三方 mod，无法穷举），
    ///   而是 «保证任何一次失败都只锁一次点击 / 最多锁一天»。
    ///
    /// 同源的两个死角（同一个「点了没反应」表现，一并兜住）：
    ///   ① `storeState` 停在 CLOSED：`OnClick()`（:66 / :73）对 CLOSED 既不走开门也不走关门 ⇒ 点了没反应。
    ///      原版唯一的兜底是 `StartOfDayUIManager.ShowMorningReport()`（:62-67，
    ///      `***Extra check in case of bug, Triggered***`），但它排在
    ///      `AdvCalendarUIManager.OpenUIFromNightlyReport()`（:59）与 `InitPanel()`（:60）**之后** ——
    ///      这两步只要抛一次异常，兜底就永远不执行（`InitPanel()` 还会跑
    ///      `PlayerStore.nightlyAction` 那串回调，里面混着一堆 mod 内容）。
    ///   ② `storeState == OPEN` 但 `clientStack` 里还有 `dismissable == false` 的顾客
    ///      （收租日房东 / 收债人 `loan_shark_collect` / 盘查官都是），
    ///      `CloseShutter()`（:79-89）转去 `ShowConfirmCloseUI()` ⇒ 卷帘门两个方向都不动。
    ///
    /// =====================================================================================
    /// 修法（四条，不改原版任何数值、不改任何业务分支，只在「原版自己承认是 bug」的地方补自愈）
    /// =====================================================================================
    ///   A. `StoreShutterButton.OpenShutter` 的 Prefix + Finalizer
    ///      · Prefix：进门前把 flag 归零（幂等；正常情况本来就是 0）；
    ///      · Finalizer：**只在真的抛了异常**时动手 —— 复位 flag、
    ///        把留在屏幕上的 `blockerMaskObject` 关掉（原版是在 :100 那个协程里关的，
    ///        协程没起来它就永远盖在顾客区上）、把 storeState 归到 OPEN/MORNING 两个合法值之一，
    ///        并把异常**原样抛回去**（不吞，`Player.log` 里仍然能看到真正的根因和堆栈）。
    ///   B. `StoreShutterButton.OnClick` 的 Prefix —— **最关键的一条：点击当场自愈**。
    ///      见下面 `ClickHealPatch` 的判据说明。
    ///   C. `StartOfDayUIManager.ShowMorningReport()` 的 Prefix
    ///      把原版那句兜底**提前**到 `InitPanel()` 之前执行（语义与原版一致），
    ///      于是晨报哪怕渲染失败，CLOSED 也会被修回 MORNING、flag 也会归零。
    ///   D. 每天开场（`PlayerStore.BeginDay` Postfix）强制复位 flag
    ///      换天 = 这一天重新开始，上一天任何漏网的锁都该清零。
    ///      这条是「最坏情况下也最多锁一天」的那道保底，比修单条路径稳（理由见上面「为什么」最后一段）。
    /// </summary>
    internal static class ShutterLockGuard
    {
        /// <summary>异常堆栈只在第一次打全（连续点击会重复抛，避免刷满日志）。</summary>
        private static bool _loggedStack;

        /// <summary>
        /// 读档保护窗：读档完成后的短时间内不执行早报 Prefix 的提前兜底。
        /// 2026-12-20：AutoSave 读档回放时 ShowMorningReport 的 Prefix 会把存档刚恢复的
        /// storeState=CLOSED 强改成 MORNING，紧接着原版读档流程又把存档状态恢复成 OPEN。
        /// 窗口内直接跳过，原版 ShowMorningReport 末尾的兜底以及 OnClick/BeginDay/Finalizer 不受影响。
        /// </summary>
        private static float _skipEarlyStateFixUntil;

        /// <summary>
        /// 2026-12-21 rpc / 作者回复：读入的存档本来就是「打烊后」（storeState==CLOSED）——
        /// 那是玩家的营业后存档，早报 Prefix 不能把它改回 MORNING（连 2.5 秒窗之外的兜底也不行；
        /// 若读档回放晚于窗才调 ShowMorningReport，旧写法仍会把晚上存档改成早上）。
        /// 只在这次读档所对应的「打烊状态」下抑制；换天（BeginDay）自动清掉 → 每日自愈照常。
        /// </summary>
        private static bool _loadedClosedSave;

        /// <summary>P0 2026-12-21：IsLoadingSave 只在 open_beta 有 → 反射缓存（见 IsLoadingSaveSafe）。</summary>
        private static System.Reflection.PropertyInfo _isLoadingSaveProp;
        private static bool _isLoadingSavePropChecked;

        /// <summary>读档完成后调用：打开约 2.5 秒的早报提前自愈保护窗 + 记下「这是不是打烊后的存档」。</summary>
        internal static void NoteGameLoaded()
        {
            _skipEarlyStateFixUntil = Time.realtimeSinceStartup + 2.5f;
            try
            {
                var store = PlayerStore.Instance;
                _loadedClosedSave = store != null && store.storeState == PlayerStore.StoreState.CLOSED;
                if (_loadedClosedSave) DiagSwitch.Log(Plugin.LogTag + " 卷帘门：读入的是打烊后的存档（CLOSED）→ 早报不会把它改回 MORNING");
            }
            catch { _loadedClosedSave = false; }
        }

        /// <summary>
        /// 2026-12-21 P0：`PlayerStore.IsLoadingSave` **只在 open_beta 版有**，稳定版 1.0.1.5 没有这个属性。
        /// 编译期直接引用会在稳定版 JIT 进方法时抛 MissingMethodException（外层 try/catch 接不住）——
        /// 读档半途中断 → 早报不显示、音频停、店铺 UI 错位。改用反射；属性不存在就返回 false
        /// （其余判别 2.5 秒窗 / _loadedClosedSave 照旧兜着）。
        /// </summary>
        private static bool IsLoadingSaveSafe(PlayerStore store)
        {
            try
            {
                if (!_isLoadingSavePropChecked)
                {
                    // 2026-12-21 复查 LC-7：先查成功再置 checked（旧写法先置 true，查询若抛异常会永久缓存 null）。
                    _isLoadingSaveProp = typeof(PlayerStore).GetProperty("IsLoadingSave",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    _isLoadingSavePropChecked = true;
                }
                if (_isLoadingSaveProp == null) return false;
                object v = _isLoadingSaveProp.GetValue(store, null);
                return v is bool && (bool)v;
            }
            catch { return false; }
        }

        /// <summary>把 flag 复位，并在真的非 0 时留一行可 grep 的证据。</summary>
        internal static void ResetFlag(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (store.lockShutterButtonFlag <= 0) return;   // 正常情况：什么都不做，也不打日志

                int before = store.lockShutterButtonFlag;
                store.lockShutterButtonFlag = 0;
                Debug.LogWarning(Plugin.LogTag + " 卷帘门锁自愈：lockShutterButtonFlag " + before + " → 0（"
                                  + reason + "）—— 说明上一次开门/关门的协程没跑完，原版本该在那时候把锁放开");
            }
            catch { }
        }

        /// <summary>
        /// 进场前先把锁归零。原版 `OnClick()` 已经在 :62 挡掉 flag &gt; 0 的点击，
        /// 所以这里能改到的一定是「上一轮漏下的锁」，清零是安全的（接着就是原版那一整段 ++ / 协程 --）。
        /// </summary>
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OpenShutter))]
        internal static class BeforeOpenPatch
        {
            private static void Prefix()
            {
                ResetFlag("开始开门");
            }

            /// <summary>
            /// 开门序列抛异常时的现场收尾（不吞异常，只保证不把整局永久锁死）。
            /// </summary>
            private static Exception Finalizer(StoreShutterButton __instance, Exception __exception)
            {
                if (__exception == null) return null;          // 正常路径：一个字节都不动

                try
                {
                    Debug.LogWarning(Plugin.LogTag + " 卷帘门：开门序列抛异常（已做状态自愈，不会永久锁门）→ "
                                      + __exception.GetType().Name + ": " + __exception.Message);

                    if (!_loggedStack)
                    {
                        _loggedStack = true;
                        // 打全堆栈：报告里那一帧名字就是真正的根因
                        Debug.LogWarning(Plugin.LogTag + " 卷帘门：异常现场（只打一次全堆栈）\n" + __exception);
                    }

                    var store = PlayerStore.Instance;
                    if (store != null)
                    {
                        // :96 的 ++ 已经执行过，:100 的协程根本没起来 ⇒ 只能由这里补 -1（复位到 0）
                        ResetFlag("开门序列抛异常");

                        // 异常可能抛在 :94 之前（storeState 还停在 MORNING），也可能在之后（已经是 OPEN）。
                        // 只把它归到「合法且能继续玩」的那一个，绝不替玩家强行改成营业状态。
                        if (store.storeState == PlayerStore.StoreState.CLOSED)
                        {
                            store.storeState = PlayerStore.StoreState.MORNING;
                            Debug.LogWarning(Plugin.LogTag + " 卷帘门：storeState CLOSED → MORNING（异常期间的状态复位）");
                        }
                    }

                    // :100 那个协程负责把遮罩关掉；协程没起来，遮罩就一直盖在顾客区上
                    if (__instance != null && __instance.blockerMaskObject != null)
                    {
                        __instance.blockerMaskObject.gameObject.SetActive(false);
                    }
                }
                catch { }

                return __exception;      // 原样抛出：玩家日志与 Unity 报的仍然是真正的根因
            }
        }

        /// <summary>
        /// **点击当场自愈**（最关键的一条）：`OnClick()` 的第一道闸就是
        /// `lockShutterButtonFlag > 0 → return`（StoreShutterButton.cs:62-65），
        /// 所以锁一旦漏下，玩家点多少次都不会有人去修它。这里在 OnClick **之前**看一眼：
        ///
        /// 判据（只有全部满足才动）：`storeState == MORNING`（这一天还没开门）且 flag &gt; 0。
        /// 为什么 MORNING 就一定是漏锁：
        ///   · `OpenShutter()` 是「:94 先把 storeState 改成 OPEN，:96 才 ++」⇒ 正常开门期间状态是 OPEN；
        ///   · `EndAndClose()` 的 ++ 发生在「这一天已经结束」之后，状态是 CLOSED；
        ///   · 换天路径（`EndOfDayUIManager.cs:254/:261` 改状态、`:255/:262` 把 flag **直接赋 0**；
    ///     `PlayerStore.EndNight()` 收尾的 `:1934/:1935` 也是直接赋 0）。
        ///   也就是说 MORNING 状态下 flag 只可能是 1 就是「上一次门开到一半崩了」的残留。
        /// 另外还要求：不在逮捕/枪战/中弹流程里（那几条链自己有 `isClientBeingArrested` /
        /// `isHandlingShootout` 判据，`PatienceLimit` 也按同一口径判断），免得抢别人的锁。
        /// </summary>
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnClick))]
        internal static class ClickHealPatch
        {
            private static void Prefix()
            {
                // ⚠ 2026-12-11 玩家「想吃麻辣烫：每到星期天就无法开始营业，点击开门没反应」：
                //   星期天 = `dayCounter % 7 == 0`，那天早晨会激活 `rent_day` / `mortgage_payment` 事件
                //   （AdvCalendarUIManager.HandleInnateEvent）。点击没反应只可能是下面三道闸之一，
                //   所以在动手自愈**之前**先无条件打一行，把当时的全部判据钉死：
                //     · flag > 0            → 锁没放开（本类会自愈）
                //     · isClientBeingArrested / isHandlingShootout / isShot → 某条剧情链占着
                //     · storeState != MORNING（例如 CLOSED）→ 早晨流程没把状态推回来（本类不修，要另查）
                //   正常路径下这行也只在**点击时**打，不会刷屏。
                try
                {
                    var s0 = PlayerStore.Instance;
                    if (s0 != null)
                    {
                        int rentCnt = -1;
                        try { rentCnt = s0.GetRentDayCounter(); } catch { }
                        bool shot = false;
                        try { var ui0 = StoreUIManager.Instance; shot = ui0 != null && (ui0.isShot || ui0.shotClientInstance != null); } catch { }
                        Debug.Log(Plugin.LogTag + " 卷帘门点击诊断：第 " + DayNo() + " 天"
                                  + " state=" + s0.storeState
                                  + " flag=" + s0.lockShutterButtonFlag
                                  + " 逮捕=" + s0.isClientBeingArrested
                                  + " 枪战=" + s0.isHandlingShootout
                                  + " 中弹=" + shot
                                  + " 距交租=" + rentCnt + "（0=今天是租日）"
                                  + " 在还贷=" + s0.isPayingMortgage
                                  + " 产权已买断=" + s0.IsPropertyPaid);
                    }
                }
                catch { }

                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    if (store.lockShutterButtonFlag <= 0) return;
                    if (store.storeState != PlayerStore.StoreState.MORNING) return;   // 门正在动 / 这一天已结束：不插手
                    if (store.isClientBeingArrested || store.isHandlingShootout) return;

                    // 枪击流程也自己拿着锁（`StoreUIManager.TriggerBombing` 的 `:1107` 与 Shoot 那条链）
                    try
                    {
                        var ui = StoreUIManager.Instance;
                        if (ui != null && (ui.isShot || ui.shotClientInstance != null)) return;
                    }
                    catch { }

                    ResetFlag("点击卷帘门（早报没兜到的情况，第 " + DayNo() + " 天）");
                }
                catch { }
            }

            private static string DayNo()
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter.ToString() : "?"; }
                catch { return "?"; }
            }
        }

        /// <summary>
        /// 早晨序列 `OnShutterDoorOpenMorning()` 的异常兜底（**吞掉**，只记一次日志）。
        ///
        /// 为什么必须在这里吞、而不是让它抛到 `OpenShutter()`：
        ///   它的调用点是 `OpenShutter():97`，后面还有 `:98 ShowFrontArea()`、`:99 OnLateShutterOpen()`、
        ///   `:100` 那个「2.75 秒后 unlock」的协程、以及 `EmporiumEntry.Validate()`。
        ///   它一抛，后面的全不执行 ⇒ 锁永停 1 ⇒ **之后每次点卷帘门都没反应**。
        /// 里面跑的是「每周一次」的分红 / 鉴定证书重发 / 彩票 / 王尔德早晨 ——
        /// 正好只在星期天（`dayCounter % 7 == 0`）真正生效，所以症状是「每到星期天必现」。
        /// 这些都是**可选副作用**，失败不该让玩家今天开不了店。
        /// </summary>
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnShutterDoorOpenMorning))]
        internal static class MorningSequenceGuardPatch
        {
            private static Exception Finalizer(Exception __exception)
            {
                if (__exception == null) return null;      // 正常：什么都不做

                // ⚠ 2026-12-11 改进（层 1）：吞异常之前**先把锁复位**。
                //   原来只 `return null`（吞掉）就依赖 `OpenShutter():100` 那个「2.75 秒后解锁」的协程，
                //   而异常让 :98/:99/:100 全都不会执行 ⇒ 协程根本没启动 ⇒ 锁照样停在 1。
                //   也就是说：旧写法虽然「吞了异常」，但**并没有真正解除卡死**，只能等自愈轮询。
                //   这里主动复位（`lockShutterButtonFlag` 是 public 字段，无需反射），
                //   点完卷帘门立刻可用，不必等任何轮询。
                try
                {
                    var store = PlayerStore.Instance;
                    if (store != null && store.lockShutterButtonFlag > 0)
                    {
                        int before = store.lockShutterButtonFlag;
                        store.lockShutterButtonFlag = 0;
                        Debug.LogWarning(Plugin.LogTag + " 卷帘门：早晨序列异常，已主动解锁 lockShutterButtonFlag "
                                         + before + " → 0（不必等自愈）");
                    }
                }
                catch { }

                if (!_loggedMorningStack)
                {
                    _loggedMorningStack = true;
                    Debug.LogWarning(Plugin.LogTag + " 卷帘门：早晨序列抛异常（已吞掉，保证今天仍能开门）。"
                                     + "真根因见下一条堆栈（只打一次）：" + __exception);
                }
                else
                {
                    Debug.LogWarning(Plugin.LogTag + " 卷帘门：早晨序列又抛了一次（"
                                     + __exception.GetType().Name + "），已吞掉");
                }

                // 层 2：面向玩家的提示（只在真异常时出现，一辈子没几次，不刷屏）
                try
                {
                    string msg = Txt.Get("dsp_shutter_morning_failed");
                    if (!string.IsNullOrEmpty(msg) && msg != "dsp_shutter_morning_failed")
                        StoreUIManager.Instance?.Notify(msg);
                }
                catch { }

                return null;                                // 吞掉 —— 让 OpenShutter 继续往下走
            }
        }

        /// <summary>早晨序列的堆栈只打一次（同一处异常会每天重复，避免刷满日志）。</summary>
        private static bool _loggedMorningStack;

        /// <summary>
        /// 晨报：把原版那条「***Extra check in case of bug, Triggered***」**提前**到
        /// `InitPanel()` 之前（原版在 :62-67，被 :59 的日历面板与 :60 的 InitPanel 挡在前面）。
        /// 判据与原版一致：只有停在 CLOSED 才改回 MORNING；flag 无论什么状态都复位。
        /// </summary>
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.ShowMorningReport))]
        internal static class MorningReportPrefixPatch
        {
            /// <summary>
            /// 返回 false = 整段跳过原版 ShowMorningReport。
            /// ⚠ 2026-12-21 复查 LC-1：0.9.946 只在我们 Prefix 里对 `_loadedClosedSave` 提前 return，
            ///   可原版方法末尾（game046 StartOfDayUIManager.cs:62-67）仍会把 CLOSED 改回 MORNING ⇒
            ///   rpc 报的「晚存档被改回早上」在正常读档路径（EmporiumEntry.Start:398-401 同步调用）里其实没修好。
            ///   读入的是打烊后存档时这里直接返回 false（连 InitPanel / 日历 / 原版尾部兜底一起跳过，保持打烊）；
            ///   `BeginDay` Postfix 会清掉 `_loadedClosedSave`，睡一觉后的正常早报不受影响。
            /// </summary>
            private static bool Prefix()
            {
                try
                {
                    if (_loadedClosedSave) return false;

                    var store = PlayerStore.Instance;
                    if (store == null) return true;
                    if (IsLoadingSaveSafe(store)) return true;   // 反射：稳定版没有 IsLoadingSave（P0 2026-12-21）
                    if (Time.realtimeSinceStartup < _skipEarlyStateFixUntil) return true;

                    ResetFlag("早报（提前复位）");

                    if (store.storeState != PlayerStore.StoreState.CLOSED) return true;

                    store.storeState = PlayerStore.StoreState.MORNING;
                    Debug.LogWarning(Plugin.LogTag + " 早报：storeState CLOSED → MORNING（提前执行原版那条兜底，"
                                      + "正常路径下原版在 ShowMorningReport 末尾也会做同一件事）");
                }
                catch { }
                return true;
            }
        }

        /// <summary>
        /// 每天开场的保底：换天就是这一天重新开始，上一天漏下的锁一律清零。
        /// 挂在 `PlayerStore.BeginDay()`（PlayerStore.cs:1422，每天昏睡黑屏里必经、无参）的 Postfix，
        /// 与 `MortgagePayoffFix` 挂在 `StoreStation.StartDay()` 上的兜底同一套思路。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayResetPatch
        {
            private static void Postfix()
            {
                ResetFlag("新的一天开场（每日保底）");
                _loadedClosedSave = false;   // 换天了：再次开启早报提前自愈
            }
        }
    }
}
