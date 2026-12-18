using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 幸运补给（0，收益）：乔治奥**初次见面的第二天**就带一瓶液体好运来（原版是 +21 天），
    /// 之后改为**每 7 天一次、像商人一样定期上门**：1 瓶液体好运 + 4 件完全随机的物品。
    ///
    /// 原版口径（反编译核实）：
    ///   · 乔治奥线按 `StorylineSchedule.StartDay("georgio")` 排（新档 = 第 6 天，
    ///     `StorylineSchedule.Nominal:31`，也可被 `storylineAnchors` 改写）；
    ///   · 原版 +21 天 `CreateGeorgioLuckIntro()`（送 1 瓶）、+26 天 `CreateGeorgioLuckSale()`（端 3 瓶）——
    ///     ⚠ owner 2026-11-16 定稿：**原版事件不能被这个特质屏蔽**，所以这两次照原版跑；
    ///     我们只额外提供「开业第二天提前的那一次」+「每 7 天的定期商人」；
    ///   · 通用卖货客户模板见 `StoreClientListWater.CreateDishonestWaterSellScav`：
    ///     SELL 意图 + `mainDialogue.SetEndAction(...)` 里 `AddDirectSellingItemToTable(item)` 摆货 + `AddBasicDialog()`；
    ///   · 液体好运 = `liquid_luck`（价值 100、幸运 +75、持续 3 天）。
    ///
    /// ⚠ 2026-12-18 修「每周该来却没来」（玩家线上反馈），第一轮（0.9.934→0.9.935）抓到两处：
    ///
    ///   ① **排队位置错了**：`Ensure` 挂在 `ModHook.OnShutterOpenedLate`，而那是
    ///      `StoreShutterButton.OnShutterDoorOpenMorning` 的最后一行（StoreShutterButton.cs:191）；
    ///      今天的客人队列早在它之前的 `PlayerStore.OnShutterOpened`（PlayerStore.cs:1289-1308）
    ///      里 `storeClientManager.GenerateClient()` 就生成完了。旧代码用 `TryAddClient`
    ///      —— 那是 `clientStack.Add(...)`，**追加到队尾**，乔治奥排在当天所有客人后面；
    ///      而关店时 `DismissClientStack()`（StoreClientManager.cs:1545-1548）直接把队清空。
    ///      所以一周里唯一安排他的那天，他只是「排在最后、没人轮到」→ 玩家看到的就是「根本没来」。
    ///      （同一个坑「开箱狂人」踩过并把结论写在 CrackerBuddy.OnDayStart 里：
    ///        「排队首：不然他一天都可能排不到（风林实测）」。）现在一律用 `AddNextClient` 插队首。
    ///
    ///   ② **失败也照样记账**：`TryAddClient` 是 `void`，命中 `IsClientOnCooldown`
    ///      （StoreClientManager.cs:350-361）或 `noDuplicate` 时**静默跳过**；`AddClient` / `AddNextClient`
    ///      （:443-506）还会被 `IsClientBlockedByKnownSnitch / ByBannedCommissary / ByPopCulture`
    ///      拦掉，同样不报错。旧代码不管成没成都写 `dsp_lucky_visit_day = day`
    ///      ⇒ 一次静默失败就把整整一周吞掉（手册 §65「先做可失败的事，后落防重复标记」）。
    ///      现在只有确认真的进了队列才落标记。
    ///
    ///   顺带改掉旧判据的脆弱处：原来是 `(day - eventDay) % 7 == 0` 的硬对齐 —— 一周只有一天能命中，
    ///   那天但凡关店早 / 中途读档 / `HandleShutterOpened` 里前面某行抛异常跳过这行，这一周就白等。
    ///   改成和「开箱狂人」同口径的「下次上门日」（`dsp_lucky_next_day`）：`day >= next` 就补排，
    ///   漏一天只是顺延一天，不会丢周。
    ///
    ///   ③ **记账时机再往后挪到「真正到场」**（0.9.935）：原版 `clientStack` 是
    ///      `[ES3NonSerializable]`（StoreClientManager.cs:8）—— 不进存档。玩家「开门后存档再读档」
    ///      （本模组 `Vanessa.Schedule("读档")` 的注释里就记着这个真实场景）时，队列清空、我们排的客户没了，
    ///      但「已排上」的标记还在 ⇒ 这一周照样被吞。所以 `dsp_lucky_next_day` / `dsp_lucky_event_day`
    ///      只在客户**走到柜台前**（`PlayerStore.GetNextClient` Postfix，见 `LuckyArrivalPatch`）才推进；
    ///      排上但没到场时标记不动，读档/第二天开门会再排一次（`QueueClient` 对队内同 id 去重，不会重复上门）。
    ///
    /// ⚠ 2026-12-18 第三轮（0.9.936，本次）—— 玩家仍报「还是不来」，复核后剩下的三个真缺陷：
    ///
    ///   ④ **排期点被别人的异常连带跳过**：`LuckySupply.Ensure` 是 `Plugin.HandleShutterOpened` 里的
    ///      **第 117 行**，而这个方法是 40 多个特权功能共用的**同一个 `try`**（`Plugin.cs:192-359`）。
    ///      只要前面任何一条（`Godzilla.OnGameLoaded` / `HawaiiTraining` / `Vanessa.Schedule` /
    ///      `TheyreMillions` / `Byproduct` / `RationBranch` / `NineEleven` / `CrackerBuddy.OnDayStart`…）
    ///      当天抛一次异常，`LuckySupply.Ensure` 就是**整天一次都不执行**，而且日志里只有一句笼统的
    ///      `HandleShutterOpened failed`，看不出跟幸运补给有关。
    ///      ⇒ 修法：新增 `MorningSchedulePatch`，直接挂 `PlayerStore.OnShutterOpened` 的 **Postfix**
    ///        （= `GenerateClient()` 刚跑完、队列刚成型的那一刻，早于后面所有功能），
    ///        并且 `Ensure` 内部把「液体好运事件」与「每周商人」**各自独立 try** —— 一个坏了不影响另一个。
    ///        `Plugin.HandleShutterOpened` 里那次调用保留（幂等，当兜底）。
    ///
    ///   ⑤ **「排上但没到场」要有痕迹，但绝不能反过来把节奏跳掉**：`dsp_lucky_next_day` 只在到场时推进，
    ///      所以「排上却没到场」时每天都会重排 —— 对**定期商人**来说这正是我们要的（玩家哪天叫了
    ///      任何一位顾客，排在最前面的他就一定到场；到场之后 `next` 才前进），
    ///      因此**不能**设「重试 N 次就跳一周」的上限：那等于玩家连着三天关店早，第四天他反而不来了，
    ///      正好把「每周必到」又做成「来不了」。⇒ 商人只记「最近一次排上的天」+「连续几次没到场」，
    ///      每天 WARN 一行留证据，节奏不跳。
    ///      但**一次性剧情（液体好运事件）必须设上限**，照抄开箱狂人已经实证过的口径
    ///      （`CrackerBuddy.IntroTriesKey` / `IntroMaxTries = 3`）：排满 3 次还没到场就放弃，
    ///      否则一段永远播不完的剧情会**每天**占掉一个队首位（玩家报过「每天来、什么都不干、占位子」）。
    ///
    ///   ⑥ **失败全程静默**：`QueueClient` 失败原因、排期异常之前全走 `DiagSwitch.Warn`，
    ///      而 `DiagSwitch` 默认关（`DiagSwitch.cs:58-62` 直接 `return`）⇒ 玩家日志里**一行证据都没有**，
    ///      两次线上反馈都只能靠猜。⇒ 修法：**排期失败一律 `Debug.LogWarning`**（真异常不走诊断门控，
    ///      这是手册 §「预期内 WARN」的例外），成功路径仍走 `DiagSwitch.Log` 不打扰普通玩家。
    /// </summary>
    internal static class LuckySupply
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkLuckySupply);

        internal const string PotionId = "liquid_luck";
        internal const string TraderId = "dsp_lucky_trader";

        /// <summary>原版 `CreateGeorgioLuckIntro()` 的 identifier（反编译核实：StoreClientUniqueList.cs:383）。</summary>
        internal const string IntroId = "georgio_luck_intro";

        private const string EventKey = "dsp_lucky_event_day";     // 已提前播过「液体好运事件」
        private const string VisitKey = "dsp_lucky_visit_day";     // 上一次定期上门是哪天（旧版判据；保留做老档迁移 + 诊断）
        private const string NextKey = "dsp_lucky_next_day";       // 下一次定期上门「最早可以排到哪天」（新版判据）
        private const string TraderQueuedKey = "dsp_lucky_trader_queued_day";  // 最近一次把定期商人排进队列的天（-1 = 没有在途）
        private const string TraderTriesKey = "dsp_lucky_trader_tries";        // 连续「排上却没到场」的次数
        private const string EventQueuedKey = "dsp_lucky_event_queued_day";    // 最近一次把液体好运事件排进队列的天
        private const string EventTriesKey = "dsp_lucky_event_tries";          // 液体好运事件连续「排上却没到场」的次数

        /// <summary>连续排上却没到场几次就放弃这一趟（照抄 CrackerBuddy.IntroMaxTries = 3 的实证口径）。</summary>
        private const int MaxQueueTries = 3;

        /// <summary>「完全随机的两件物品」：用原版掉落表滚（表名取自反编译 TableMaster 真实存在的表）。</summary>
        private static readonly string[] LootTables =
        {
            "packedFoodTable", "householdTable", "medicalTable", "toolTable",
            "materialTable", "junkTable", "allModuleTable", "makeshiftWeaponTable", "accessCardTable",
        };

        private const int ExtraCount = 4;   // owner 2026-11-18 按设计稿：随机物品 2 件 → 4 件
        private const int VisitPeriodDays = 7;

        // ---------------------------------------------------------------- 入口（每次开门调，两条路径都幂等）
        internal static void Ensure(string reason)
        {
            if (!Active) return;

            // 两条支路各自 try：液体好运事件坏掉不能连累「每 7 天的定期商人」（2026-12-18 第三轮 ④）。
            try { EnsureEvent(reason); }
            catch (Exception e) { WarnAlways("幸运补给：液体好运事件排期失败（" + reason + "）" + e.Message); }

            try { EnsureWeekly(reason); }
            catch (Exception e) { WarnAlways("幸运补给：每周上门排期失败（" + reason + "）" + e.Message); }
        }

        /// <summary>
        /// 排期主入口的第一顺位：挂在 `PlayerStore.OnShutterOpened` 的 **Postfix**。
        ///
        /// 为什么不是只挂 `ModHook.OnShutterOpenedLate`：那个钩子是
        /// `StoreShutterButton.OnShutterDoorOpenMorning()` 的最后一行（StoreShutterButton.cs:191），
        /// 而 mod 侧订阅的 `Plugin.HandleShutterOpened` 是 **40 多个功能共用的一个 try**
        /// （Plugin.cs:192-359）。前面任何一条抛异常，排期就整天不执行，且日志里看不出原因。
        ///
        /// `PlayerStore.OnShutterOpened`（PlayerStore.cs:1289-1308）里 `GenerateClient()` 刚把今天的
        /// 队列生成完、`HandleFutureClientQueue()` 也跑完了，所以 Postfix 就是「队列刚成型、还没人动过」
        /// 的最佳时机 —— 比 `OnShutterOpenedLate` 更早，也比后面所有 mod 功能都早。
        /// `Ensure` 自身幂等（同一天 + 队里/柜台里还有人 就不重复排），两条路径同时到达也不会排两遍。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnShutterOpened))]
        internal static class MorningSchedulePatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                Ensure("开门-队列生成后");
            }
        }

        // ---------------------------------------------------------------- ① 液体好运事件（提前到 start+1）
        private static void EnsureEvent(string reason)
        {
            var store = PlayerStore.Instance;
            var manager = store != null ? store.storeClientManager : null;
            var station = StoreStation.Instance;
            if (manager == null || station == null) return;

            int day = station.dayCounter;
            int start = StorylineSchedule.StartDay(StorylineSchedule.GEORGIO);
            int eventDay = start + 1;      // 初次见面的第二天

            if (day < eventDay) return;
            if (GetFlag(EventKey) >= 0) return;   // 已经播过（原版 +21 天那次算同一个 id）

            // 「排上却没到场」的账（见 Ensure ④⑤ 说明）
            int queued = GetFlag(EventQueuedKey);
            if (queued >= 0 && queued < day)
            {
                SetFlag(EventQueuedKey, -1);
                int tries = Math.Max(0, GetFlag(EventTriesKey)) + 1;
                SetFlag(EventTriesKey, tries);
                WarnAlways("幸运补给：第 " + queued + " 天排过液体好运事件，但他没到场"
                           + "（没叫到下一位 / 开门后存档再读档 / 关店时队列被清）—— 第 " + tries + " 次");
                if (tries >= MaxQueueTries)
                {
                    // 放弃这一趟，别每天白占一个队首位；原版 +21 天那次照常会送
                    SetFlag(EventKey, day);
                    SetFlag(EventTriesKey, 0);
                    WarnAlways("幸运补给：液体好运事件连续 " + tries + " 次都没排到场，放弃提前那一次"
                               + "（原版第 " + (start + 21) + " 天的事件不受影响）");
                    return;
                }
            }
            if (GetFlag(EventQueuedKey) == day && InStore(IntroId)) return;   // 今天已经排上了，人还在

            var intro = StoreClientUniqueList.CreateGeorgioLuckIntro();
            string why;
            if (QueueClient(intro, out why))
            {
                // 标记不在这里落：`dsp_lucky_event_day` 由 `LuckyArrivalPatch` 在他真正到场时写，
                // 这样排上之后存档/读档（队列不进存档）不会把这一趟吞掉。
                SetFlag(EventQueuedKey, day);
                DiagSwitch.Log(Plugin.LogTag + " 幸运补给：液体好运事件已排入第 " + day
                          + " 天队列（初次见面第 " + start + " 天的第二天，原版第 " + (start + 21) + " 天）（" + reason + "）");
            }
            else
            {
                WarnAlways("幸运补给：第 " + day + " 天液体好运事件没排上（" + why + "），明天继续试");
            }
        }

        // ---------------------------------------------------------------- ② 每 7 天的定期商人
        private static void EnsureWeekly(string reason)
        {
            var store = PlayerStore.Instance;
            var manager = store != null ? store.storeClientManager : null;
            var station = StoreStation.Instance;
            if (manager == null || station == null) return;

            int day = station.dayCounter;
            int start = StorylineSchedule.StartDay(StorylineSchedule.GEORGIO);
            int eventDay = start + 1;
            int period = VisitPeriodDays;

            int next = GetFlag(NextKey);
            if (next < 0)
            {
                // 老存档迁移：0.9.934 及以前只存了「上一次上门日」。读得到就按它顺延一周，
                // 读不到就从「初次见面第二天 + 7」起算 —— 别把已经等了一周的档再拖一周。
                int visited = GetFlag(VisitKey);
                next = visited >= 0 ? visited + period : eventDay + period;
                SetFlag(NextKey, next);
            }

            // 脏数据收敛：正常写法的 next 只可能是两种来源 —— ①「到场当天 + 7」（=`dsp_lucky_visit_day + 7`）；
            // ② 从没来过时的「初次见面第二天 + 7」（新档 = 14）。所以合法上界是
            //   `max(今天 + 7, 初次见面第二天 + 7)`。老存档 / 手工改档 / 半途中断的写入可能留下一个
            // 远在未来的值，那会让这个特质**永远不再触发**，这里收敛回「今天 + 7」并留一行 WARN。
            // ⚠ 上界必须是 max 而不是「今天 + 7」：新档第 1~6 天时 next 就该是 14（> 今天 + 7），
            //   只写「今天 + 7」会在开局前几天把节奏整体提前一周（0.9.936 首版就踩了这一下，状态机仿真抓到）。
            int ceiling = Math.Max(day + period, eventDay + period);
            if (next > ceiling)
            {
                WarnAlways("幸运补给：存档里的下次上门日 " + next + " 超出合理上限（今天第 " + day
                           + " 天，合法上界 " + ceiling + "），按脏数据收敛为 " + (day + period));
                next = day + period;
                SetFlag(NextKey, next);
            }

            // 「排上却没到场」：那天的队列已经清了，人没来 ⇒ 记一次并留一行 WARN。
            // ⚠ 这里**故意不设重试上限、也不跳周次**（见类注释 ⑤）：商人每天重排、直到真的到场为止，
            //   `next` 只在他站到柜台前才前进。设上限等于「玩家连着几天关店早，第四天他反而不来了」，
            //   正好把这个特质又做成「不来」。
            int queued = GetFlag(TraderQueuedKey);
            if (queued >= 0 && queued < day)
            {
                SetFlag(TraderQueuedKey, -1);
                int tries = Math.Max(0, GetFlag(TraderTriesKey)) + 1;
                SetFlag(TraderTriesKey, tries);
                WarnAlways("幸运补给：第 " + queued + " 天把乔治奥排进了队列，但他没到场"
                           + "（没叫到下一位 / 开门后存档再读档 / 关店时队列被清）—— 连续第 " + tries
                           + " 次，今天继续排（到场后才推进下一次上门日）");
            }

            if (day < next) return;
            if (GetFlag(TraderQueuedKey) == day && InStore(TraderId)) return;   // 今天已经排上了，人还在

            string why;
            if (QueueClient(CreateTrader(), out why))
            {
                // 排上 ≠ 来过：`dsp_lucky_next_day` / `dsp_lucky_visit_day` 由 `LuckyArrivalPatch`
                // 在他真正到场时推进。排上但没到场（关店早 / 开门后存档再读档）时 next 不动，
                // 下一次开门会自动重排，不会像旧版那样把整整一周烧掉。
                SetFlag(TraderQueuedKey, day);
                DiagSwitch.Log(Plugin.LogTag + " 幸运补给：乔治奥已排入第 " + day + " 天队列（1 瓶液体好运 + "
                          + ExtraCount + " 件随机物品，等他一到场再记账）（" + reason + "）");
            }
            else
            {
                WarnAlways("幸运补给：第 " + day + " 天乔治奥没排上（" + why + "），明天继续试");
            }
        }

        /// <summary>
        /// 乔治奥「真正站到柜台前」的那一刻才记账（`PlayerStore.GetNextClient` Postfix，与原版取队首同一处，
        /// 见 `PlayerStore.cs:1331-1345`；本模组其他读写客户到场的补丁也都挂在这里）。
        ///
        /// 为什么必须挂到场而不能挂在排期：`clientStack` 是 `[ES3NonSerializable]`，不进存档。
        /// 玩家开门后存档、再读档回来时，队列清空、排上的客户消失，但排期标记还在 —— 旧写法就把
        /// 「这一周已经来过」记成了既成事实。挪到场后：排上但没到场 ⇒ 标记不动 ⇒ 下次开门自动补排。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class LuckyArrivalPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;

                    var inst = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                    var bp = inst != null ? inst.GetClientBlueprint() : null;
                    if (bp == null || string.IsNullOrEmpty(bp.identifier)) return;

                    int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (day < 0) return;

                    if (bp.identifier == TraderId)
                    {
                        SetFlag(VisitKey, day);
                        SetFlag(NextKey, day + VisitPeriodDays);
                        SetFlag(TraderQueuedKey, -1);
                        SetFlag(TraderTriesKey, 0);
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：乔治奥到场（第 " + day + " 天），下一次上门日 "
                                     + (day + VisitPeriodDays));
                    }
                    else if (bp.identifier == IntroId)
                    {
                        // 原版 +21 天也会排同一个 identifier（送 1 瓶）——他到场同样说明这一趟已经兑现，
                        // 写同一个键不影响原版事件（本模组的规则：原版事件照跑，不屏蔽）。
                        SetFlag(EventKey, day);
                        SetFlag(EventQueuedKey, -1);
                        SetFlag(EventTriesKey, 0);
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：液体好运事件到场（第 " + day + " 天）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 幸运补给：到场记账失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 把一位客户**真的**排进今天的队列，并回一句人话说明成功 / 为什么没成。
        ///
        /// 不用原版 `TryAddClient` 的两个理由（都有反编译出处，见类注释）：
        ///   · 它返回 `void`，冷却 / 重复 / 挡板命中时静默丢弃，调用方无从判断；
        ///   · 它是追加到队尾，而我们的调用点晚于当天队列生成 ⇒ 玩家轮不到他。
        /// 这里改用 `AddNextClient`（插队首），并用「排完之后队首是不是他」当成功判据。
        /// </summary>
        private static bool QueueClient(StoreClient client, out string why)
        {
            why = null;
            if (client == null) { why = "客户没造出来"; return false; }

            var store = PlayerStore.Instance;
            var manager = store != null ? store.storeClientManager : null;
            if (manager == null || manager.clientStack == null) { why = "storeClientManager 还没就绪"; return false; }

            // 已经在今天的队列里 = 本次目的已达成，不再放第二位（重复上门会很怪）
            if (manager.clientStack.Any(c => c != null && c.identifier == client.identifier)) return true;

            // 原版冷却（clientTracker 里还有余量）会让 AddClient 静默丢弃，先自己判掉好写日志
            if (StoreClientManager.IsClientOnCooldown(client)) { why = "原版冷却里还有余量（clientTracker）"; return false; }

            int before = manager.clientStack.Count;
            manager.AddNextClient(client);
            if (manager.clientStack.Count <= before || !ReferenceEquals(manager.clientStack[0], client))
            {
                // AddClient 内部会过 IsClientBlockedByKnownSnitch / ByBannedCommissary / ByPopCulture
                why = "被原版挡板丢掉了（专长告密者 / 禁售集市 / 流行文化）";
                return false;
            }
            return true;
        }

        /// <summary>这位客户现在还在店里吗（排在队列里，或正站在柜台前）。判据按 identifier，不按引用。</summary>
        private static bool InStore(string identifier)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;

                var cur = store.currentClientInstance;
                if (cur != null)
                {
                    var bp = cur.GetClientBlueprint();
                    if (bp != null && bp.identifier == identifier) return true;
                }

                var manager = store.storeClientManager;
                if (manager != null && manager.clientStack != null)
                {
                    for (int i = 0; i < manager.clientStack.Count; i++)
                    {
                        var c = manager.clientStack[i];
                        if (c != null && c.identifier == identifier) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // ---------------------------------------------------------------- 自己的「商人」客户
        /// <summary>普通卖货顾客（不是剧情事件）：台词收尾时把 1 瓶液体好运 + 2 件随机物品摆到柜台。</summary>
        private static StoreClient CreateTrader()
        {
            var c = new StoreClient
            {
                identifier = TraderId,
                nonShootable = true,
                displayName = LocHelper.GetLocalizedClientName("name_georgio"),
                spriteName = "george",
                // ⚠ `StoreClient.cooldown` 的默认值是 **1**（StoreClient.cs:128 `public int cooldown = 1;`），
                // 而 `AddClient` / `AddNextClient` 会 `TrackClient` 把它写进 `clientTracker`
                // （StoreClientManager.cs:1225-1242）。我们自己的上门节奏由 `dsp_lucky_next_day` 控制，
                // 这里必须显式写 0，否则下一次排他会被 `IsClientOnCooldown` 静默拦掉。
                cooldown = 0,
            };
            try { StoreClientFactionSetup.InitScav(c); } catch { }
            c.clientIntent = StoreClient.ClientIntent.SELL;
            // ⚠ 顺序：`AddBasicDialog()` 必须先调（本项目 CrackerBuddy 踩过：它可能重建 `mainDialogue`，
            //   先设台词/结束回调会被顶掉，货就永远摆不上柜台）。
            c.AddBasicDialog();
            c.mainDialogue.SetText(c.displayName, LocHelper.GetLocalizedDialogue("dialog_georgio_luck_sale_1"))
                .SetEndAction(delegate
                {
                    // 玩家「嗳」2026-11-16 报：「老头会卖 4 个大瓶子，结果他人来了，柜台上空的」。
                    // 原来用的是 void 版 `AddDirectSellingItemToTable`：柜台满了原版会直接把物品销毁
                    // （`Destroyed unplaced items … front counter full`），我们这边一点反馈都没有。
                    // 现在改用 `TryAdd…`（返回是否真的摆上去），逐件统计并写日志；
                    // 一件都没摆上时打警告，下次玩家报「空柜台」就能直接看出是没位置还是根本没执行。
                    try
                    {
                        int want = 1 + ExtraCount;
                        int ok = 0;
                        if (PlayerStore.Instance.TryAddDirectSellingItemToTable(PotionId)) ok++;
                        for (int i = 0; i < ExtraCount; i++)
                        {
                            string table = LootTables[UnityEngine.Random.Range(0, LootTables.Length)];
                            var item = ModHelper.SpawnFromLootTable(table);
                            if (item == null) { DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：掉落表 " + table + " 没滚出物品"); continue; }
                            if (PlayerStore.Instance.TryAddDirectSellingItemToTable(item)) ok++;
                            else { DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：" + item.identifier + " 摆不上柜台（已由原版处理）"); }
                        }
                        int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：乔治奥摆货 " + ok + " / " + want + " 件（第 " + day + " 天）");
                        if (ok == 0) DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：柜台一件都没摆上 —— "
                                                      + "要么柜台满了，要么 mainDialogue 的结束回调没跑到");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 幸运补给：摆货失败 " + e.Message); }
                });
            c.CompleteClientCreation();
            return c;
        }

        /// <summary>
        /// 排期失败必打的 WARN。
        ///
        /// 为什么不走 `DiagSwitch.Warn`：那个函数在诊断模式关闭时**直接 return**（DiagSwitch.cs:58-62），
        /// 而幸运补给已经被线上反馈两次，玩家日志里却连一行证据都拿不到（两次都只能靠人肉猜根因）。
        /// 排不上 = 特质没有效果，属于「真异常」语义，按手册口径保持 `Debug.LogWarning`。
        /// </summary>
        private static void WarnAlways(string message)
        {
            try { Debug.LogWarning(Plugin.LogTag + " " + message); } catch { }
        }

        private static int GetFlag(string key)
        {
            try { return ModData.GetInt(key, -1); } catch { return -1; }
        }

        private static void SetFlag(string key, int value)
        {
            try { ModData.SetInt(key, value); } catch { }
        }
    }
}
