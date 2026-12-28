using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 报亭（-1，黄）：设计稿 v5
    ///   · 夜间服务「报纸配送」花 10 信用点 → 明早多送 4 份**当日**报纸；
    ///   · 每名顾客每天可以用 8 信用点买一份当日报纸（右键报纸 → 卖一份）；
    ///   · 非当天的报纸没有价值：owner 2026-11-14 定「报纸过夜自毁、不存在隔夜报纸」，
    ///     卖的时候**不弹任何文案**，直接静默拒绝（`SellFromMenu` 里 `!IsTodayPaper` 就 return）。
    ///
    /// 原版口径（反编译核实）：
    ///   · 报纸 = `newspaper`（MiscItemDirectory.cs:300+）：`unitValue = 0`、
    ///     `DOCUMENT` + `IMPORTANT_TAG`、`onCycleEndSlotItemFunc → Destroy`（周期结束自毁）；
    ///   · 每天开门 `StoreShutterButton.OnShutterDoorOpenMorning()` 发 1 份
    ///     （`AddDirectSellingItemToTable("newspaper", isOwend: true)`，或按设置塞垃圾桶）；
    ///   · 报纸**没有日期字段** → 我们用物品 tag `DSP_PAPER_DAY_INT` 记「这是第几批报纸」：
    ///     换天（`PlayerStore.BeginDay`）批次 +1，没标记的报纸盖成新批次，旧批次自动作废。
    ///     **不再记录「第几天」** —— 盖章与卖出的时刻如果 `dayCounter` 不一致（跨天时序/读档），
    ///     整批报纸会被误判过期（玩家反馈「买来的报纸全说过期」，0.9.324）。
    ///     发报纸时把 `onCycleEndSlotItemFunc` 清空，否则过期报纸留不到第二天，永远看不到「过期」台词；
    ///   · 夜间服务的收费与 `isUsing` 由原版 `PlayerStore.EndNight` 处理（和「专业人士」「捕鼠人」同一套）。
    ///
    /// 每名顾客每天一份：mod data 里记 `day:id1,id2,…`（`dsp_paper_sold`），换天自动失效。
    /// </summary>
    internal static class NewspaperStand
    {
        internal const string PaperId = "newspaper";
        internal const string ServiceId = "DSP_PAPER_DELIVERY";

        /// <summary>夜间服务价格（设计稿：10）。</summary>
        internal const int ServiceCost = 10;

        /// <summary>每晚额外送几份（设计稿：4）。</summary>
        internal const int PapersPerNight = 4;

        /// <summary>每份卖多少钱（设计稿：8）。</summary>
        internal const int SellPrice = 8;

        /// <summary>「这是第几天的报纸」物品 tag。</summary>
        internal const string DayTag = "DSP_PAPER_DAY_INT";

        private const string SoldKey = "dsp_paper_sold";     // "day:id,id,id"
        private const string ServiceTooltipKey = "dsp_service_paper_delivery_tooltip";

        // ---------------- 右键菜单 ----------------
        internal static RichTextElement SellButton;
        internal const string ButtonName = "nodeButtonSellPaper";
        internal const string ButtonTextKey = "dsp_newspaper_stand_menu";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNewspaperStand);

        private static int Today()
        {
            var station = StoreStation.Instance;
            return station != null ? station.dayCounter : -1;
        }

        // ---------------------------------------------------------------- 当日报纸
        internal static bool IsPaper(GameItem item)
        {
            return item != null && item.identifier == PaperId;
        }

        /// <summary>「今晚送到、明早才算今天」的待盖章标记。</summary>
        internal const int PendingDay = -1;
        /// <summary>报纸「第几批」的序号（存在 mod data 里，每次换天才 +1）。</summary>
        private const string EpochKey = "dsp_paper_epoch";
        /// <summary>上一次换批时的日期（只用来防止同一天重复换批）。</summary>
        private const string EpochDayKey = "dsp_paper_epoch_day";

        /// <summary>当前这一批的序号；没初始化过就设成 1。</summary>
        private static int Epoch()
        {
            try
            {
                int e = ModData.GetInt(EpochKey, 0);
                if (e <= 0) { e = 1; ModData.SetInt(EpochKey, e); }
                return e;
            }
            catch { return 1; }
        }

        /// <summary>
        /// 把一份报纸盖成「这一批新到的」。
        ///
        /// 为什么不再用「第几天」当标记：玩家反馈（0.9.324 创意工坊，Earl Sneaktington）
        /// 「用报亭特质时，**买来的**报纸全都显示过期、卖不出去」。
        /// 只要盖章时刻的 `dayCounter` 和卖报纸时刻的 `dayCounter` 对不上一天
        /// （跨天时序、读档、夜→日切换都可能差一），昨天盖的章今天就不认了，整批报纸全废。
        /// 现在改成**自己的批次号**：每换一次天序号 +1（`PlayerStore.BeginDay`），
        /// 报纸记的序号等于当前序号 = 当日；旧序号 = 过期。全程不依赖 `dayCounter`。
        /// </summary>
        internal static void MarkFresh(GameItem paper)
        {
            SetState(paper, Epoch(), "新到");
        }

        private static void SetState(GameItem paper, int value, string what)
        {
            if (paper == null) return;
            try
            {
                paper.ModifyTag(DayTag, delegate (TagState state) { state.Enable().SetInt(value); });
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报亭：打「" + what + "」标记失败 " + e.Message); }
            // ⚠ owner 2026-11-12：「报纸过夜就要消失」——所以**不再解掉原版的自毁回调**
            //   （`onCycleEndSlotItemFunc`，`PlayerStore.EndNight()` 收尾会逐个调它）。
            //   报纸只活到它标的那一天：早上发的、夜里补送的、白天买到的，过夜统统消失。
            //   卖还是当天卖（右键「出售」或直接摆柜台，每名顾客每天一份）。
        }

        /// <summary>兼容旧接口：以前叫 MarkToday，现在等价于 MarkFresh。</summary>
        internal static void MarkToday(GameItem paper) { MarkFresh(paper); }

        /// <summary>
        /// 报纸配送是**夜里结算时**发的，那一刻还没换天 ——
        /// 所以绝不能当场盖章，否则第二天一开门，玩家手里那份**刚到的**报纸就被判成过期。
        /// 玩家反馈（0.9.322）：「我刚定的报纸他就说过期阿」。
        /// 现在先打成待盖章，换天时再翻成「这一批」。
        /// </summary>
        internal static void MarkPending(GameItem paper)
        {
            SetState(paper, PendingDay, "待盖章");
        }

        /// <summary>
        /// 这份报纸算不算「当日」。
        ///   没有标记 → 算（原版今早刚发的、买来的、老存档的都没标记）；
        ///   待盖章 → 算；
        ///   记的批次号 == 当前批次 → 算；
        ///   其它（旧批次）→ 不算。
        /// 只有明确属于旧批次才拒收 —— 宁可多卖几份，也不能把新报纸判死。
        /// </summary>
        internal static bool IsTodayPaper(GameItem paper)
        {
            if (!IsPaper(paper)) return false;
            try
            {
                if (!paper.IsTag(DayTag)) return true;
                int state = paper.GetTagReadonly(DayTag).GetInt();
                if (state == PendingDay) return true;
                if (state == Epoch()) return true;
                // 0.9.323 及以前存的是「第几天」，那天正好就是今天才算当日
                return state > 0 && state == Today();
            }
            catch { return true; }
        }

        /// <summary>换天：批次号 +1，然后把店里还没盖章的报纸（今晚送达 / 今早发的）盖成新批次。</summary>
        internal static void BeginNewPaperDay(string reason)
        {
            if (!Active) return;
            try
            {
                int today = Today();
                // 换天先把「今天卖给谁」的按天缓存作废（跨局/换天都不该沿用上一局的名单）
                ResetSessionCache();
                int lastDay;
                try { lastDay = ModData.GetInt(EpochDayKey, int.MinValue); } catch { lastDay = int.MinValue; }

                // 同一天被调了第二次（例如开门/读档又走了一遍 BeginDay）→ 只补盖章，不换批，
                // 否则会把今天刚盖好的报纸全判成过期。
                if (today >= 0 && lastDay == today)
                {
                    int n0 = StampUnmarked(Epoch());
                    if (n0 > 0) DiagSwitch.Log(Plugin.LogTag + " 报亭：同日补盖章 " + n0 + " 份（批次 " + Epoch() + "）");
                    return;
                }

                int e = Epoch() + 1;
                ModData.SetInt(EpochKey, e);
                if (today >= 0) ModData.SetInt(EpochDayKey, today);
                int stamped = StampUnmarked(e);
                DiagSwitch.Log(Plugin.LogTag + " 报亭：换天（" + reason + "）→ 报纸批次 " + e
                          + "，盖章 " + stamped + " 份；上一批自动作废");
            }
            catch (Exception ex) { Debug.LogWarning(Plugin.LogTag + " 报亭：换天失败 " + ex.Message); }
        }

        /// <summary>把店里「没标记 / 待盖章」的报纸盖成指定批次，返回份数。</summary>
        private static int StampUnmarked(int epoch)
        {
            int n = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (!IsPaper(item)) continue;
                    int state = 0;
                    bool hasTag = false;
                    try { hasTag = item.IsTag(DayTag); } catch { }
                    try { if (hasTag) state = item.GetTagReadonly(DayTag).GetInt(); } catch { }
                    if (hasTag && state != PendingDay) continue;      // 已经盖过章的不动
                    SetState(item, epoch, "新到");
                    n++;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报亭：批量盖章失败 " + e.Message); }
            return n;
        }

        /// <summary>
        /// 读档后对账（2026-12-19，工坊反馈「报亭送的额外报纸，重进存档后不生效」）。
        ///
        /// 现象：当天的报纸（含肖申克墙洞 / 展示柜里那几份）读档后不再被认作「当日」：
        /// `IsTodayPaper` 判 false → 价格 Postfix 不生效、顾客也不收（`PaperWantedPatch` 直接 return）。
        ///
        /// 根因方向：`IsTodayPaper` 认的是「物品 tag 里的批次号 == modData 里的当前批次号」，
        /// 但这两个数是**两份互不相干的数据**（物品 tag 随 mainInvJSON/hiddenInvJSON/showcaseInvJSON
        /// 存；批次号在 `PlayerStore.modData`）。读档时若两者对不上（旧档、换档、
        /// 批次号没跟物品一起存回来、或读档流程又走了一遍换天把批次 +1），
        /// 整批报纸就会被当成「旧批次」判死。
        ///
        /// 读档完成（`ModHook.OnGameLoadedLate` → `Plugin.HandleGameLoaded`）时对账一次：
        ///   · 店里现存的所有报纸（`GetAllItems()` 覆盖主格/后仓/前柜/展示柜/垃圾桶/墙洞等）
        ///     只要不是「待盖章」（-1，那是夜里刚送到、等明早开门才盖章的），
        ///     一律盖成当前批次 `Epoch()` —— 读档那一刻还在店里的报纸就是这一档的报纸；
        ///   · 顺手把 `dsp_paper_epoch_day` 对齐到今天，避免同一天里再触发一次换批把刚对好的报纸判死。
        /// 只读/只改「店里还在的报纸」，过夜已被原版销毁的旧报纸不会被复活。
        /// 幂等：全部已经对上的档只写 0 次（`Epoch()` 本身除外）。
        /// </summary>
        internal static void OnGameLoaded()
        {
            if (!Active) return;
            try
            {
                int e = Epoch();
                int today = Today();
                int epochDay = ModData.GetInt(EpochDayKey, int.MinValue);
                int total = 0, restamped = 0, pending = 0, already = 0;

                var entry = EmporiumEntry.Instance;
                if (entry != null)
                {
                    foreach (var item in entry.GetAllItems())
                    {
                        if (!IsPaper(item)) continue;
                        total++;
                        int state = 0;
                        bool hasTag = false;
                        try { hasTag = item.IsTag(DayTag); } catch { }
                        try { if (hasTag) state = item.GetTagReadonly(DayTag).GetInt(); } catch { }
                        if (hasTag && state == PendingDay) { pending++; continue; }   // 夜里刚送到，等开门盖章
                        if (hasTag && state == e) { already++; continue; }            // 已经对上，不动
                        SetState(item, e, "读档对账");
                        restamped++;
                    }
                }

                // 批次日对到今天：同一天里若再走一次 BeginDay（例如读档后又被调了一次），
                // 「同日」分支只补盖章、不会把批次 +1 把刚对好的报纸判死。
                if (today >= 0 && epochDay != today && total > 0) ModData.SetInt(EpochDayKey, today);

                DiagSwitch.Log(Plugin.LogTag + " 报亭：读档对账 → 批次 " + e + "，日期 " + today
                          + "（原 epoch_day=" + epochDay + "）；报纸 " + total + " 份：已对 " + already
                          + "，重盖 " + restamped + "，待盖章 " + pending);
            }
            catch (Exception ex) { Debug.LogWarning(Plugin.LogTag + " 报亭：读档对账失败 " + ex.Message); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayEpochPatch
        {
            private static void Postfix()
            {
                BeginNewPaperDay("换天");
            }
        }

        // ---------------------------------------------------------------- 夜间服务
        internal static void EnsureSetup()
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                // 2026-12-22 TR-02：特质被摘掉后这一行会留在存档里（`storeService` 随档走），
                // 原版 EndNight 对 `unlocked && isUsing` 无条件扣钱，效果侧却被 `!Active` 挡住
                // ⇒ 勾着就白扣钱。照 `UndergroundTradeService.cs:136-149` 的口径收行：
                // 幂等（找不到就跳过）、按 id 精确匹配（不碰别家的行）。
                if (!Active)
                {
                    int removed = 0;
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var row = services[i];
                        if (row == null || row.id != ServiceId) continue;
                        try { services.RemoveAt(i); removed++; } catch { }
                    }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 报亭：特质已不在，收掉「报纸配送」夜间服务 " + removed + " 行");
                    return;
                }

                foreach (var s in services)
                {
                    if (s == null || s.id != ServiceId) continue;
                    if (s.cost != ServiceCost) { s.cost = ServiceCost; }
                    if (!s.unlocked) s.unlocked = true;
                    return;
                }

                services.Add(new StoreService
                {
                    id = ServiceId,
                    displayName = Txt.Get("dsp_service_paper_delivery"),
                    cost = ServiceCost,
                    unlocked = true,
                    isUsing = false,
                    isMandatory = false,
                    tooltip = ServiceTooltipKey,
                });
                DiagSwitch.Log(Plugin.LogTag + " 报亭：夜间服务挂上「报纸配送」（" + ServiceCost + " 信用点 → "
                          + PapersPerNight + " 份）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报亭：挂服务失败 " + e.Message);
            }
        }

        private static bool _orderedTonight;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            /// <summary>先记住今晚有没有勾「报纸配送」——原版结算可能会把 isUsing 清掉。</summary>
            private static void Prefix()
            {
                _orderedTonight = false;
                if (!Active) return;
                try
                {
                    var services = PlayerStore.Instance?.storeService;
                    if (services == null) return;
                    foreach (var s in services)
                    {
                        if (s != null && s.id == ServiceId && s.isUsing) { _orderedTonight = true; return; }
                    }
                }
                catch { }
            }

            private static void Postfix()
            {
                if (!_orderedTonight) return;
                _orderedTonight = false;
                try
                {
                    var services = PlayerStore.Instance?.storeService;
                    if (services != null)
                    {
                        foreach (var s in services)
                        {
                            if (s != null && s.id == ServiceId) { s.isUsing = false; break; }
                        }
                    }
                    int made = GrantPapers(PapersPerNight);
                    int pending = CountPendingPapers();
                    try
                    {
                        PlayerStore.Instance?.AddNightLog(
                            Txt.Fmt("dsp_newspaper_stand_delivered", made), "8ab6c2");
                    }
                    catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：报纸配送，+" + made + " 份（待明早开门盖章为当日报纸）"
                              + "；店里实际待盖章 " + pending + " 份");
                    if (made < PapersPerNight)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 报亭：应送 " + PapersPerNight + " 份，实际只落地 "
                                         + made + " 份 —— 主物品栏塞不下或创建失败（待玩家日志确认）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报亭：配送失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 2026-12-28「报纸指南（可堆叠）+ 报亭」夜配数量修复：
        /// `GraphUtils.TryAcceptAll` 把报纸合并进已有的一堆时，`SlotMarker.StackItemUnchecked` 会把源物品
        /// 的 unitCount 扣到 0 并 Expel（parentInventory=null）。旧判据 `TryAcceptAll(...) == 0 &&
        /// paper.parentInventory != null` 把「已并堆」误判为失败 → 接着退后柜/前柜、最后 Destroy + break，
        /// 后面几份不再发、报告也只算 0/1 份。
        /// 正确判据：返回 0（没有剩下没塞的份数）且「有宿主（新的一堆）」或「unitCount≤0（已并堆）」。
        /// </summary>
        private static bool Accepted(GameItem paper, int leftover)
        {
            return leftover == 0 && paper != null && (paper.parentInventory != null || paper.unitCount <= 0);
        }

        /// <summary>快照容器里各堆报纸的份数（按 uniqueId），用来在并堆后找出份数变多的那一堆。</summary>
        private static Dictionary<int, int> SnapshotPapers(GraphNodeStorage node)
        {
            var before = new Dictionary<int, int>();
            if (node == null) return before;
            try
            {
                foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(node))
                {
                    if (it == null || !IsPaper(it)) continue;
                    before[it.uniqueId] = it.unitCount;
                }
            }
            catch { }
            return before;
        }

        /// <summary>
        /// 把今晚送到的报纸并进已有的一堆后，那一堆的 DayTag 仍是旧批次（StackItemUnchecked 只加 unitCount，不搬 tag）。
        /// 明早 BeginNewPaperDay 只给「没标记/待盖章」的报纸盖章 → 不处理的话整堆被当成旧报，卖不出去。
        /// 这里把「份数变多」的那一堆盖回 Pending，明早换批时整堆就是当日报纸。
        /// ⚠ 已知取舍（2026-12-28 独立复核指出）：DayTag 是整堆一份，堆内旧报也会随这一盖变成新批次
        /// （即旧报随新配送“刷新”为当日报纸）。这是按 owner 2026-12-26「堆叠的报纸可完成正常报纸的
        /// 所有交互」保留的整堆口径；若只允许新份可卖，必须按批次拆堆，或者禁止不同 DayTag 并堆。
        /// </summary>
        private static void MarkMergedPending(GraphNodeStorage node, Dictionary<int, int> before)
        {
            if (node == null) return;
            try
            {
                foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(node))
                {
                    if (it == null || !IsPaper(it) || it.unitCount <= 0) continue;
                    int was;
                    if (before == null || !before.TryGetValue(it.uniqueId, out was)) was = 0;
                    if (it.unitCount > was) MarkPending(it);
                }
            }
            catch { }
        }

        /// <summary>
        /// 2026-12-28 玩家 Repulse：「堆叠的报纸好像没法出售」。
        /// 根因：`SlotMarker.StackItemUnchecked(item, targetItem)`（原版合并只 `targetItem.unitCount += amount`）**不搬 DayTag**。
        /// 当一份新报纸（今早原版发的那份 / 玩家手中的新报纸）并进已有的一堆时，目标堆仍带着旧批次的 DayTag
        /// → `IsTodayPaper` 判过期 → 顾客不收（PaperWantedPatch 直接 return）、右键「出售」也直接静默返回
        /// → 整堆「没法出售」。报亭夜间配送路径的 MarkMergedPending 只覆盖了配送这一条；
        /// 原版早报并堆 / 玩家手动把新报纸叠到旧堆上 两条路都没刷新。
        /// 现在只要两件都是报纸，并堆后就按既有口径（8a7f309：整堆随新报刷新）把目标堆改回「待盖章」：
        ///   · 白天：Pending 视为当日 → 可以卖；
        ///   · 夜里：下一次换天由 StampUnmarked 统一盖成新批次；
        ///   · 不与任何新报纸并堆的旧堆仍是旧批次（过期报纸照旧不卖）。
        /// </summary>
        [HarmonyPatch(typeof(SlotMarker), nameof(SlotMarker.StackItemUnchecked))]
        internal static class NewspaperStackTagPatch
        {
            private static void Postfix(GameItem item, GameItem targetItem)
            {
                try
                {
                    if (!IsPaper(item) || !IsPaper(targetItem)) return;
                    if (!Active) return;
                    MarkPending(targetItem);
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：报纸并堆后目标堆改回「待盖章」（整堆算当日，可出售/可交易）");
                }
                catch { }
            }
        }

        /// <summary>把一份今晚送到的报纸放进容器；成功（含并堆）时返回 true。</summary>
        private static bool TryAcceptDelivered(GraphNodeStorage node, GameItem paper)
        {
            if (node == null || paper == null) return false;
            try
            {
                var before = SnapshotPapers(node);
                int left = GraphUtils.TryAcceptAll(node, paper);
                if (!Accepted(paper, left)) return false;
                if (paper.parentInventory == null) MarkMergedPending(node, before);   // 并堆：目标那一堆要重新盖「待盖章」
                return true;
            }
            catch { return false; }
        }

        /// <summary>发 n 份当日报纸（先放前柜/外柜台，放不下再用店内主格兜底），返回**真正落地**的份数。</summary>
        internal static int GrantPapers(int n)
        {
            int made = 0;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    var paper = DirectoryMaster.Item(PaperId);
                    if (paper == null) break;
                    MarkPending(paper);          // 夜里发的不盖「今天」，第二天开门再盖章
                    // ⚠ 玩家反馈「报纸没给 4 份」：`ModHelper.MoveItemToInventory` 是 **void**
                    //   （内部就是 `GraphUtils.TryAcceptAll(EmporiumEntry.invElement, item)`，
                    //   塞不进去只是不落地），以前无条件 `placed = true` → 日志写「配送了 4 份」，
                    //   玩家手里却没有。这里直接看 `TryAcceptAll` 的返回值：
                    //   **返回「没塞进去的件数」，0 = 全部落地**（合并进现有堆也算落地）。
                    // ⚠ 2026-11-29 修复「读档丢失额外 3 份报纸」（工坊评论 ct001993）：
                    //   前柜 `frontInvinvElement` 根本**不进存档**（SaveGame 只编码 mainInv/backInv/hidden/
                    //   showcase/sold/hireling/vending/trashcan/dossier，前柜没有 JSON 字段），
                    //   而 EndNight 又会 `ClearFrontInv()` 清空前柜 —— 夜里投到前柜的报纸天生"不存档"。
                    //   当时改投店内主格 invElement（24×10，随 mainInvJSON 存档、EndNight 不清）。
                    // ⚠ 2026-12-20 工坊反馈「读档后夜间报告说配送了 4 份，外柜台上只有原本那 1 份」：
                    //   owner 的投放位置口径是「顾客来卖东西放的位置」= 前柜 `frontInvinvElement`；原版每天
                    //   早上那份报纸也走 AddDirectSellingItemToTable 放这里。现版本游戏 SaveGame 已编码
                    //   `frontInvJSON`（在店内保存时）、LoadGame 也解码回前柜，前柜本来就随档 → 改回前柜优先。
                    //   主格只做「前柜放不下」的兜底（付了 10 信用点，不能让钱货两空）。
                    //   ⚠ 不能用原版 GameItem 重载来「试」：它走 TryAcceptAllOrDestroy，前柜满了会直接销毁报纸，
                    //   主格兜底就轮不到了。PlaceOnFrontCounter 内先 CanAccept 确认有合法槽位再放。
                    // 2026-12-22 猪皮反馈「报纸没生成在前柜，还在卷帘门后面，重读档后只剩一份」：
                    //   夜里配送时前柜会被 `EndNight` / `OnLeaveStore` 的 `ClearFrontInv()` 清掉，
                    //   而 `frontInvJSON` 也只在「在店内且不在外面」保存 —— 夜里放前柜的报纸天生不保险。
                    //   现在改成：夜里先放到**会随档保存的主格** `invElement`，第二天早上开门只盖章、**不再搬到前柜**（2026-12-25 玩家反馈：开门瞬间从仓库弹回卷闸门外）。
                    bool placed = false;
                    try
                    {
                        var inv = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.invElement : null;
                        placed = TryAcceptDelivered(inv, paper);
                        if (placed)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 报亭：第 " + (i + 1)
                                       + " 份报纸已放店内主格（随档保存，明早留在主物品栏（仓库）里，不再搬到前柜）");
                        }
                    }
                    catch { }
                    if (!placed)
                    {
                        // 主格也塞不下：退后柜（backInv 随档保存、不会被 ClearFrontInv 清），最后才退前柜。
                        try
                        {
                            var back = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.backInvinvElement : null;
                            placed = back != null && GraphUtils.CanAccept(back, paper)
                                     && TryAcceptDelivered(back, paper);
                            if (placed)
                            {
                                DiagSwitch.Warn(Plugin.LogTag + " 报亭：第 " + (i + 1)
                                               + " 份报纸主格放不下，改放后柜（随档保存，不会被夜间清空）");
                            }
                        }
                        catch { }
                    }
                    if (!placed)
                    {
                        // 最后才退前柜（夜里可能被 ClearFrontInv 清掉）
                        try
                        {
                            var front = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.frontInvinvElement : null;
                            var frontBefore = SnapshotPapers(front);
                            placed = NewspaperStandPlacement.PlaceOnFrontCounter(paper);
                            // 前柜已有报纸堆时，原版 TryAddDirectSellingItemToTable → TryAcceptAllOrDestroy 会并堆成功但
                            // DestroyIfUnplaced 对 unitCount=0 返回 false。PlaceOnFrontCounter 已把这种「并堆成功」算 true；
                            // 这里补上「目标那一堆改回待盖章」，否则明早同样会被判成旧批次。
                            if (placed && paper.parentInventory == null) MarkMergedPending(front, frontBefore);
                            if (placed)
                            {
                                DiagSwitch.Warn(Plugin.LogTag + " 报亭：第 " + (i + 1)
                                               + " 份报纸主格放不下，改放前柜（夜里可能被清）");
                            }
                        }
                        catch { }
                    }
                    if (!placed)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 报亭：第 " + (i + 1) + " 份报纸前柜和主格都放不下（"
                                         + PaperId + "），已销毁、未计入发放数");
                        try { paper.Destroy(); } catch { }
                        break;
                    }
                    made++;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报亭：发第 " + (i + 1) + " 份失败 " + e.Message);
                    break;
                }
            }
            return made;
        }

        /// <summary>
        /// 店里还有几份「今晚送达、待明早盖章」的报纸（诊断用：配送日志里对照 `made`，
        /// 用来分辨「没发出来」还是「发出来但被别的东西吞了」）。
        /// </summary>
        private static int CountPendingPapers()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;
                int n = 0;
                foreach (var it in entry.GetAllItems())
                {
                    if (!IsPaper(it)) continue;
                    try
                    {
                        // 2026-12-28：报纸可堆叠后一份 item 可能是 N 份，诊断的「份数」要加 unitCount。
                        if (it.IsTag(DayTag) && it.GetTagReadonly(DayTag).GetInt() == PendingDay) n += it.unitCount;
                    }
                    catch { }
                }
                return n;
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 卖给顾客
        private static StoreClient CurrentClient()
        {
            try
            {
                var store = PlayerStore.Instance;
                var instance = store != null ? store.currentClientInstance : null;
                return instance != null ? instance.GetClientBlueprint() : null;
            }
            catch { return null; }
        }

        // 「今天已经卖给谁」的缓存 —— `SoldToday` 会被 UI 的行渲染反复调（`CachedRow.GetNotBuyingReason`
        // 每行每帧都判一次），每次都读 mod data + 切字符串太浪费，所以按天缓存。
        private static string _soldIdsCache;
        private static int _soldCacheDay = int.MinValue;

        /// <summary>作废「今天卖给谁」的按天缓存（换天 / 新开局调用）。</summary>
        internal static void ResetSessionCache()
        {
            _soldCacheDay = int.MinValue;
            _soldIdsCache = null;
        }

        private static string SoldIdsToday()
        {
            try
            {
                int today = Today();
                if (_soldCacheDay == today && _soldIdsCache != null) return _soldIdsCache;
                string result = "";
                string raw = ModData.Get(SoldKey, "");
                if (!string.IsNullOrEmpty(raw))
                {
                    int cut = raw.IndexOf(':');
                    if (cut > 0)
                    {
                        int day;
                        if (int.TryParse(raw.Substring(0, cut), out day) && day == today)
                            result = raw.Substring(cut + 1);
                    }
                }
                _soldCacheDay = today;
                _soldIdsCache = result;
                return result;
            }
            catch { return ""; }
        }

        private static bool SoldToday(StoreClient client)
        {
            if (client == null || string.IsNullOrEmpty(client.identifier)) return false;
            string ids = SoldIdsToday();
            if (string.IsNullOrEmpty(ids)) return false;
            foreach (var part in ids.Split(','))
            {
                if (part == client.identifier) return true;
            }
            return false;
        }

        private static void MarkSold(StoreClient client)
        {
            try
            {
                string ids = SoldIdsToday();
                string next = string.IsNullOrEmpty(ids) ? client.identifier : ids + "," + client.identifier;
                ModData.Set(SoldKey, Today() + ":" + next);
                _soldCacheDay = Today();
                _soldIdsCache = next;
            }
            catch { }
        }

        // 2026-11-29 冗余清查：CanSell() 已删（零调用）

        /// <summary>
        /// 右键「卖一份」这一行**始终显示**（只要是报纸），文案说明当前为什么不能卖。
        ///
        /// 玩家反馈（英文区）：「Newsstand doesn't seem to work. Customers are not buying them.」
        /// 实际是这一行以前在「没顾客 / 今天他已经买过」时**整行隐藏**，玩家根本不知道有这个功能。
        ///
        /// 口径（设计稿）：「你总是可以按每份 8 信用点的价格对每名顾客出售一份当日的报纸」——
        /// 是「每名顾客最多买一份、你随时可以卖」，**不是**「保证每个顾客都买到」：
        /// 报纸是有限供给（夜间服务每晚 4 份 + 原版早上 1 份 = 每天最多 5 份），顾客通常多于 5 个。
        /// </summary>
        internal static string SellRowText(GameItem item)
        {
            // owner 定稿：菜单名**永远**是「出售」，不随状态变
            return Txt.Get(ButtonTextKey);
        }

        /// <summary>只要是报纸就显示这一行（能不能卖由文案与点击时的校验说明）。</summary>
        internal static bool SellRowVisible(GameItem item)
        {
            return Active && IsPaper(item);
        }

        internal static void SellFromMenu(GameItem item)
        {
            if (!Active || !IsPaper(item)) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                var client = CurrentClient();

                if (!IsTodayPaper(item))
                {
                    // owner 2026-11-14：报纸过夜就自毁，不存在「隔夜的报纸」——
                    // **取消所有非当天报纸的文案**（不再弹「这报纸过期了。」），只静默返回。
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：这份报纸不是当天的，顾客不收（按 owner 要求不弹文案）");
                    return;
                }
                if (client == null)
                {
                    StoreUIManager.Instance?.Notify(Txt.Get("dsp_newspaper_stand_no_customer_hint"));
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：现在没有顾客，卖不了报纸");
                    return;
                }
                // 卢不买报纸（右键这条路不经过 IsClientBuyingThisItem，得单独拦）
                if (IsLou(client))
                {
                    LouRefuse(client);
                    return;
                }
                // 每名顾客每天只收一份：第二份时**由顾客自己说**这句话
                if (SoldToday(client))
                {
                    StoreUIManager.Instance?.Notify(Txt.Get("dsp_newspaper_stand_already"));
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：这位顾客今天已经买过了");
                    return;
                }

                store.ModCash(SellPrice);
                MarkSold(client);
                // 2026-12-26 玩家 Repulse：报亭右键「出售」是直接改钱，不走原版成交入口（SellItem /
                //   PerformOnSoldCheck / CompleteBusiness）—— 「店大欺客」「双向选择」「游击据点（奥丁）」
                //   都会把这位顾客当成「没成交」：叫走后被扣声望 / 白补一名顾客 / 奥丁成交没反应。这里补记。
                try { HarshBargain.NoteSale(client); } catch { }
                try { MutualChoice.NoteSale(); } catch { }
                try { GuerrillaOutpost.NoteSale(client); } catch { }
                // 2026-12-26：堆叠的报纸卖给顾客只扣 1 份；==1 份时照原版销毁。
                try { NewspaperRecipe.ConsumeOnePaper(item, item.parentInventory); } catch { }

                // Do NOT touch the client blueprint's budget here: the blueprint is shared across
                // visits, so deducting it permanently drove later customers' budget to 0
                // (bug reported by player "空", 2026-11-21).

                StoreUIManager.Instance?.Notify(Txt.Get("dsp_newspaper_stand_sold"));
                DiagSwitch.Log(Plugin.LogTag + " 报亭：卖给 " + client.identifier + " 一份当日报纸，+"
                          + SellPrice + " 信用点（今天已卖 " + SoldIdsToday() + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报亭：卖报纸失败 " + e.Message);
            }
        }

        /// <summary>
        /// 每天开门时，原版会发 1 份报纸（`StoreShutterButton.OnShutterDoorOpenMorning`）。
        /// 那份报纸也要算「当日」的，否则玩家早上拿到手的第一份就是「过期报纸」，卖不掉。
        /// 做法：开门后扫一遍，把所有还没打日期标记的报纸补上今天的标记。
        /// </summary>
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnShutterDoorOpenMorning))]
        internal static class MorningPaperPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return;
                    int n = StampUnmarked(Epoch());
                    // 2026-12-25 玩家反馈：「订了报纸第二天早上是先出现在仓库里，开门马上弹回去卷闸门外」。
                    //   夜里配送的报纸留在主物品栏（仓库）里，开门时**不再**自动搬到前柜（卷闸门外）；
                    //   玩家想卖时自己在仓库右键「出售」，或自己拖到柜台上。原版每天那 1 份报纸照旧走原版上前柜。
                    if (n > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 报亭：开门盖章 " + n + " 份（批次 " + Epoch() + "），报纸留在主物品栏（不再搬去前柜）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报亭：标记当日报纸失败 " + e.Message);
                }
            }
        }

        // 2026-11-29 冗余清查：NotifyAlready() 已删（零调用）

        // ---------------------------------------------------------------- 让顾客真的愿意买报纸
        //
        /// <summary>
        /// 玩家反馈（2026-11-12，Hua_28328）：「刚开局，报纸是不是卖不出去了」「顾客对报纸不感兴趣」。
        ///
        /// 原版为啥不收：报纸（`MiscItemDirectory.cs:304-323`）是 `DOCUMENT` + `IMPORTANT_TAG`、
        /// **`unitValue = 0`**，而顾客收不收由 `StoreClient.IsClientBuyingThisItem()` 按
        /// `clientBuyingTagList` / `clientBuyingIdList` 判 —— 报纸既不在里面、价值又是 0，
        /// 所以拖到柜台上永远显示「不感兴趣」（`ui_nego_row_not_interested`）。
        /// 我们的「报亭」本来只提供右键「出售」这一条路，玩家按正常方式卖自然就撞墙。
        ///
        /// 现在把正常交易这条路也打通（**只在装了「报亭」时**）：
        ///   · 当日报纸的协商价 = 8 信用点（`GetNegociatedValue` Postfix）；
        ///   · 顾客愿意收当日报纸（`IsClientBuyingThisItem` Postfix），但**每名顾客每天一份**
        ///     （用 `SoldToday` 去重，和右键卖的那条路共用一个计数）；
        ///   · 卖出后记账（`SellItem` Postfix），第二份就会被正常拒收。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        internal static class PaperPricePatch
        {
            private static void Postfix(GameItem __instance, ref long __result)
            {
                if (!Active || !IsPaper(__instance)) return;
                try
                {
                    if (!IsTodayPaper(__instance)) return;      // 过期报纸没有价值
                    // 2026-12-28 堆叠修正：原版把一整堆当作一个 item 的 GetNegociatedValue（不乘份数），
                    // 不乘的话顾客买走一整堆只付 8 信用点。按份计价：8 × unitCount。
                    __result = (long)SellPrice * Math.Max(1, __instance.unitCount);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.IsClientBuyingThisItem),
            new[] { typeof(GameItem), typeof(bool) })]
        internal static class PaperWantedPatch
        {
            // 界面每帧都会反复调 IsClientBuyingThisItem，这里只记「上一次打过日志的顾客 id」，
            // 避免同一状态每次轮询都刷一行日志（不同顾客照常各打一次）。
            private static string _loggedClientId;

            private static void Postfix(StoreClient __instance, GameItem gameItem, ref bool __result)
            {
                if (__result || !Active || !IsPaper(gameItem)) return;
                try
                {
                    if (!IsTodayPaper(gameItem)) return;
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null) return;
                    if (SoldToday(client)) return;              // 这位今天已经买过一份
                    // ⚠ 2026-11-17（玩家 Hua_28328：「卢的玩具箱里为什么会有报纸」）：
                    //   卢 = `wanted5`（StoreClientListWanted.cs:499-517），她的 `onItemBought`
                    //   会把**买过的每一件东西**记进 `storeClientData.louBoughtItemIds`；
                    //   而玩具箱和结局判定用的是这份列表（LouToyBoxHelper.cs:57-58 / Outcome.cs:57-58）：
                    //     louBoughtItemIds 非空就**完全取代** DEFAULT_TOYS（老虎钳/焊枪/电击器/菜刀），
                    //   所以卖她一份报纸 → 箱子里只有报纸 → 结局走向直接变掉。
                    //   报纸本来就不是她能买的东西，这里直接拒绝。
                    if (IsLou(client))
                    {
                        LouRefuse(client);
                        return;
                    }
                    __result = true;
                    string cid = client.identifier ?? "?";
                    if (!string.Equals(_loggedClientId, cid))
                    {
                        _loggedClientId = cid;
                        DiagSwitch.Log(Plugin.LogTag + " 报亭：顾客 " + cid + " 收当日报纸（" + SellPrice + " 信用点）");
                    }
                }
                catch { }
            }
        }

        private static int _louLineDay = -1;
        private static StoreClient _louLineClient;

        /// <summary>
        /// 卢不肯买报纸，并且会**亲口**说一句（owner 2026-11-17 定的台词）：
        /// 「我不看报纸，一般是人们从报纸上看我。」
        /// 同一位顾客同一天只说一次（`IsClientBuyingThisItem` 会被界面反复调用）。
        /// </summary>
        // ---------------------------------------------------------------- 卢的以物易物也要拦
        //
        // 玩家 Eagle-Six（2026-11-19）：「我还玩具箱的时候…鬼使神差想卖个报纸给卢，结果她给我保管的奖励
        //   的时候卡住了（显示一个空白的以物易物的界面，但是她啥都没有）」
        //
        // 原版 barter 这条链（反编译核实）：
        //   `NegociationUIManager.OnOfferAcceptClick`（:1345-1350）`case BARTER` 先判
        //   `storeClient.barterOffer == null || !barterOffer.IsBarterAcceptable() || !storeClient.isIntroduced`，
        //   三条全过才 `PlayerStore.AcceptBarter()`（PlayerStore.cs:3157-3177）。
        //   UI 上「能不能点成交」也读同一个 `IsBarterAcceptable()`（Mode.cs:929）。
        //
        // 我们之前只拦了「报亭右键卖报」（SellFromMenu）和「顾客收购判定」两处，
        // **barter 这条路没拦** → 报纸能进以物易物 → 卢那边的「保管奖励」就变成一单空报价，
        // 界面空白、没有可选物品，于是卡住。
        //
        // 现在两处都堵住，且只针对「卢 + 柜台上有一份玩家要交出去的报纸」这一种组合：
        //   · `BarterOffer.IsBarterAcceptable()` → 直接判 false（UI 上成交按钮变不可点，进不去空白界面）
        //   · `PlayerStore.AcceptBarter()` → 拒绝成交（双保险，挡住绕过 UI 的调用）
        // 其他顾客、其他物品的以物易物一律不动。

        /// <summary>当前是不是「卢 正在柜台 + 玩家这一侧摆着一份报纸」。</summary>
        /// <summary>
        /// 当前这单以物易物是不是「免费礼物」那类（`BarterOffer.isFreeReward`）。
        /// ⚠ 2026-11-24 玩家「150歲的維尼」报：「81 个 mod + 本模组 → 卢收走箱子要送礼物时卡住，
        ///   卢没拿出礼物，任何交易按钮都无响应」。根因就是我们的拦截把这个也算进去了：
        ///   `BarterOffer.IsBarterAcceptable()`（BarterOffer.cs:161-172）对 `isFreeReward` 是**直接 return true**，
        ///   `OnBarterAccepted()`（:173-186）对 `isFreeReward` 也是**立刻 return**（奖励由别处发）。
        ///   我们用 Prefix 把 `IsBarterAcceptable` 硬判 false，就把这条免费礼物路径整条掐死了 →
        ///   接受按钮一直不可点、礼物发不出来 → 玩家看到的就是「卡住」。
        ///   免费礼物一律放行，不参与「卢 + 报纸」的拦截。
        /// </summary>
        private static bool IsFreeRewardOffer()
        {
            try
            {
                var store = PlayerStore.Instance;
                var cur = store != null ? store.currentClientInstance : null;
                var bp = cur != null ? cur.GetClientBlueprint() : null;
                var offer = bp != null ? bp.barterOffer : null;
                return offer != null && offer.isFreeReward;
            }
            catch { return false; }
        }

        /// <summary>
        /// 「卢 正在柜台 + **交付区**里有一份报纸」。
        ///
        /// ⚠ 2026-11-24 修：以前查的是 `frontInvinvElement`（**柜台**）。
        ///   柜台上摆着报纸是报亭玩家的常态（卖报纸就放那儿），于是**所有**跟卢的以物易物都被判死，
        ///   包括她来送礼物的免费奖励那种 → 玩家卡死。
        ///   真正交给卢的东西在**交付区**：`AcceptBarter`（PlayerStore.cs:3156-3175）和
        ///   `BarterOffer.OnBarterAccepted`（BarterOffer.cs:181-207）读的都是
        ///   `GetOwnedItemsBack()` / `backInvinvElement.childItems`。
        /// </summary>
        private static bool LouBarterWithPaper()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                var cur = store.currentClientInstance;
                var client = cur != null ? cur.GetClientBlueprint() : null;
                if (client == null || !IsLou(client)) return false;

                var entry = EmporiumEntry.Instance;
                if (entry == null) return false;
                var items = entry.GetOwnedItemsBack();
                if (items == null) return false;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    if (IsPaper(it)) return true;      // 报亭认的「报纸」= identifier == newspaper
                }
            }
            catch { }
            return false;
        }

        [HarmonyPatch(typeof(BarterOffer), nameof(BarterOffer.IsBarterAcceptable))]
        internal static class LouBarterOfferRefusePatch
        {
            private static bool Prefix(BarterOffer __instance, ref bool __result)
            {
                try
                {
                    if (!Active) return true;
                    // 免费礼物（卢来送东西）一律放行 —— 见 IsFreeRewardOffer 的注释
                    if (__instance != null && __instance.isFreeReward) return true;
                    if (!LouBarterWithPaper()) return true;
                    __result = false;
                    try
                    {
                        var client = PlayerStore.Instance != null && PlayerStore.Instance.currentClientInstance != null
                            ? PlayerStore.Instance.currentClientInstance.GetClientBlueprint() : null;
                        if (client != null) LouRefuse(client);
                    }
                    catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：卢的以物易物交付区里有报纸 → 报价判为不可接受（不让她进空白交易界面）");
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.AcceptBarter))]
        internal static class LouBarterAcceptRefusePatch
        {
            private static bool Prefix()
            {
                try
                {
                    if (!Active) return true;
                    // 免费礼物一律放行（同上）
                    if (IsFreeRewardOffer()) return true;
                    if (!LouBarterWithPaper()) return true;
                    try
                    {
                        var client = PlayerStore.Instance != null && PlayerStore.Instance.currentClientInstance != null
                            ? PlayerStore.Instance.currentClientInstance.GetClientBlueprint() : null;
                        if (client != null) LouRefuse(client);
                    }
                    catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：拦住卢的以物易物成交（柜台上有报纸）");
                    return false;
                }
                catch { return true; }
            }
        }

        private static void LouRefuse(StoreClient client)
        {
            try
            {
                int today = -1;
                try { today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { }
                if (_louLineDay == today && ReferenceEquals(_louLineClient, client)) return;
                _louLineDay = today;
                _louLineClient = client;

                string line = Txt.Get("dsp_newspaper_stand_lou_line");
                if (string.IsNullOrEmpty(line) || line == "dsp_newspaper_stand_lou_line")
                    line = "我不看报纸，一般是人们从报纸上看我。";
                var d = new Dialogue();
                d.priority = Dialogue.DEFAULT_PRIORITY + 1;
                d.SetText("CLIENT", line);
                try { DialogUIManager.Instance.StartDialogue(d); }
                catch (Exception de) { Debug.LogWarning(Plugin.LogTag + " 报亭：卢的台词播放失败 " + de.Message); }
                DiagSwitch.Log(Plugin.LogTag + " 报亭：卢不买报纸，并说了一句「" + line + "」");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报亭：卢的拒绝流程失败 " + e.Message); }
        }

        /// <summary>这个顾客是不是卢（`wanted5`，玩具箱/结局那条剧情线）。</summary>
        private static bool IsLou(StoreClient client)
        {
            try
            {
                return client != null && client.identifier != null
                       && (client.identifier == "wanted5"
                           || client.displayName == LocHelper.GetLocalizedClientName("name_lou"));
            }
            catch { return false; }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]
        internal static class PaperSoldPatch
        {
            private static void Postfix(GameItem item)
            {
                if (!Active || !IsPaper(item)) return;
                try
                {
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null || SoldToday(client)) return;
                    MarkSold(client);
                    DiagSwitch.Log(Plugin.LogTag + " 报亭：顾客 " + (client.identifier ?? "?")
                              + " 买走一份当日报纸（今天已卖 " + SoldIdsToday() + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报亭：报纸卖出记账失败 " + e.Message);
                }
            }
        }
    }
}
