using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 配给站分站（-1，花 1 点，绿）—— owner 2026-12-07 设计稿：
    ///   「配给站送货员会在周一上门以固定八折出售大量食品饮料（优先以配给券余额支付）。
    ///     配给站回收员会在周日以固定七折回收食品（以信用点支付）。」
    ///
    /// 机制（反编译核实）：
    ///   · 配给券余额 = `PlayerStore.Instance.commissaryData.redeemedCredit`（CommissaryData.cs）；
    ///     **配了「王尔德的配给站」时改读 `PlayerStore.Instance.wildFavor`**（owner 2026-12-07 追加口径：
    ///     「送货员读取王尔德的恩惠而非配给券余额」）——那边有 `WildRation.Reconcile` 维持两者恒等。
    ///   · 周一 = `dayCounter % 7 == 1`；周日 = `dayCounter % 7 == 0`（同 Godzilla / 哥斯拉的判定）。
    ///   · 上门 = `StoreClientManager.AddNextClient(client)`（哥斯拉 Godzilla.cs:335 同款，
    ///     对话型顾客用 `clientIntent = DIALOGUE`）。
    ///   · 选项 = `Dialogue.AddChoice(item, name, desc, nextDialogue, action, choiceEnabled)`
    ///     （Dialogue.cs:57-80；`choiceEnabled=false` 时由 nextDialogue.isDisabledFunc 挡住）。
    ///   · 对话结束/离场 = `DialogUIManager.Instance.CurrentClientLeave()`。
    ///   · 给物品上桌 = `PlayerStore.TryAddDirectSellingItemToTable(id, isOwend: true)`（哥斯拉同款）。
    ///   · 交易额统计 = `RunStats.OnItemSold(item, cost, boughtFor, client)` 的 Postfix。
    ///   · 回收商原型 = 原版 `StoreClientList.CreateFoodBankBuyer()`
    ///     （粮站负责人 `name_food_bank_supplier`、只收 FOOD、`DiscountSell50` 五折）；
    ///     我们只收食物/水/饮料、折价改成 -30%、预算 = 配送员的一半。
    /// </summary>
    internal static class RationBranch
    {
        internal const string PerkId = "dsp_ration_branch";
        internal const string CourierId = "dsp_ration_courier";
        internal const string RecyclerId = "dsp_ration_recycler";

        internal static bool Active => StartingOptions.Has(PerkId);

        // ---------------------------------------------------------------- 数值口径（owner 定稿）
        // 2026-12-22 owner：「食品配给站初始配额只有20，没按之前提供的公式」——
        //   按早期设计稿：**初始配额 200**，之后每周 +20（再叠本周交易额 5% 与上周商人 10%）。
        //   首个开门周只发 200、不再叠那一次的 +20（本周记账直接记成「已结算」）。
        private const int BaseQuota = 200;             // 初始食品配额
        private const int WeeklyGrowth = 20;           // 每周 +20
        private const float SalesShare = 0.05f;        // 总交易额的 5%
        private const int CapPerWeek = 40;             // 上面那 5% 封顶 = 周数 × 40
        private const float MerchantShare = 0.10f;     // 上周与本特性商人的交易额 10%
        private const float DeliveryPrice = 0.8f;      // 八折出售
        private const float DeliveryValueFactor = 1.25f;// 给到的食物总价值 = 价格 × 1.25
        private const int RecyclerDiscountPct = -30;   // 回收只吃自带 -30%
        private const int DonationMultiplier = 3;      // 捐赠亏损 ×3 计入商人交易额
        private const int MondayMod = 1;
        private const int SundayMod = 0;

        /// <summary>可选购买档位（owner：50 / 100 / 200 / 500 + 剩余配额档）。</summary>
        private static readonly int[] Amounts = { 50, 100, 200, 500 };

        // ---------------------------------------------------------------- 存档键
        private const string InitKey = "dsp_ration_init";           // 是否已经给过初始配额
        private const string BaseTopUpKey = "dsp_ration_base200";    // 老档补足到初始 200 的一次性迁移
        private const string WeekKey = "dsp_ration_week";           // 已结算到第几周
        private const string SalesKey = "dsp_ration_sales";         // 本周总交易额
        private const string MerchantKey = "dsp_ration_merchant";   // 本周与本特性商人的交易额
        private const string MondayDayKey = "dsp_ration_monday_day"; // 上次派送货员的天（诊断/兼容老档；去重改看 Served）
        /// <summary>送货员当天已经服务完/被送走的天（2026-12-18：读档后队列会丢，用它区分「还没服务」）。</summary>
        private const string MondayServedKey = "dsp_ration_monday_served";
        /// <summary>本周的送货员是否已经服务/送走（2026-12-20：按「第几周」记账，跨天/跨周都能判断）。</summary>
        private const string MondayDoneWeekKey = "dsp_ration_monday_done_week";
        /// <summary>上次做周结算的天（2026-12-16 深审 P0：`EnsureScheduled` 三处调用，必须防重复结算）。</summary>
        private const string TickWeekDayKey = "dsp_ration_tickweek_day";
        /// <summary>上次做周结算的周（2026-12-20：改成按周，周一那次钩子被漏掉也能在当周补结算）。</summary>
        private const string TickWeekWeekKey = "dsp_ration_tickweek_week";
        private const string SundayDayKey = "dsp_ration_sunday_day"; // 上次派回收员的天（诊断/兼容老档）
        private const string SundayServedKey = "dsp_ration_sunday_served"; // 回收员当天已经服务完的天
        /// <summary>本周的回收员是否已上门过（2026-12-20：按周记账，周日当天补排防止重复）。</summary>
        private const string SundayDoneWeekKey = "dsp_ration_sunday_done_week";
        private const string RecyclerBudgetKey = "dsp_ration_recycler_budget"; // 本次回收员预算

        /// <summary>
        /// 当前天数是「第几周」：week 0 = 第 1..7 天（周一..周日），week -1 = 装修第一周（第 -6..0 天）。
        /// 装修改回 -6 开局后，不能再用「dayCounter 等于几」来给一周编号（负数周也必须有稳定编号）。
        /// </summary>
        internal static int WeekIndex(int day)
        {
            int a = day - 1;
            return a >= 0 ? a / 7 : (a - 6) / 7;   // C# 负数除向零截断，这里手动向下取整
        }

        /// <summary>这一周的周一（week 0 → 1；week -1 → -6，与装修第 -6 天开局对齐）。</summary>
        internal static int WeekMonday(int week)
        {
            return week * 7 + 1;
        }

        // ---------------------------------------------------------------- 余额读写

        /// <summary>当前可用的「配给余额」：配了王尔德配给站就读王尔德的恩惠，否则读配给券余额。</summary>
        internal static int GetBalance()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return 0;
                if (StartingOptions.Has(StartingOptions.PerkWildRation)) return store.wildFavor;
                return store.commissaryData != null ? store.commissaryData.redeemedCredit : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 「余额是否读得回来」的严格版本（2026-12-22 技术债 MD-01/MD-02）：后端没就绪时返回 false。
        ///
        /// ⚠ 为什么不能直接用 `GetBalance()` 判断「够不够 / 有没有到账」：
        ///   `GetBalance()` 在 `PlayerStore` 缺失、或 `commissaryData == null`（未配王尔德配给站时）
        ///   **会静默返回 0** —— 拿它当「余额是 0」，就会把「读不到」误判成「配额不足」而多发；
        ///   而同一时刻 `AddBalance` 也是静默 no-op，于是「以为发了、其实没发」。
        ///   所以发放/补足这类**写账动作**必须先过这一关：读得回来才发，发完再读回来核对差额。
        /// 读的字段与 `GetBalance()` 完全一致（王尔德配给站读 `wildFavor`，否则读 `redeemedCredit`）。
        /// </summary>
        private static bool TryGetBalance(out int balance)
        {
            balance = 0;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                if (StartingOptions.Has(StartingOptions.PerkWildRation))
                {
                    balance = store.wildFavor;
                    return true;
                }
                if (store.commissaryData == null) return false;
                balance = store.commissaryData.redeemedCredit;
                return true;
            }
            catch { balance = 0; return false; }
        }

        /// <summary>扣余额（先扣配给余额，不足部分由调用方从信用点补）。返回实际扣掉的余额。</summary>
        internal static int SpendBalance(int want)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || want <= 0) return 0;
                int have = GetBalance();
                int take = Math.Min(have, want);
                if (take <= 0) return 0;
                if (StartingOptions.Has(StartingOptions.PerkWildRation)) store.wildFavor -= take;
                else store.commissaryData.redeemedCredit -= take;
                return take;
            }
            catch { return 0; }
        }

        private static void AddBalance(int amount)
        {
            try
            {
                if (amount <= 0) return;
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (StartingOptions.Has(StartingOptions.PerkWildRation)) store.wildFavor += amount;
                else if (store.commissaryData != null) store.commissaryData.redeemedCredit += amount;
            }
            catch { }
        }

        private static int Cash()
        {
            try { return PlayerStore.Instance != null ? PlayerStore.Instance.playerCash : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 这一档在对话里能不能买：**只看配给配额，配额 ≥ 金额才显示/可选**。
        /// ⚠ 2026-12-20 owner：「配给站分站在配额不足的情况下仍然显示50/100信用点选项」——
        ///   旧口径 `GetBalance() + Cash() >= amount` 让配额只有 20、现金很多的玩家也看到 50/100/200/500，
        ///   等于把「用信用点补差」当成了默认卖法。现在改成只认配额，配额不足就不出现大额档。
        ///   实际扣款仍走 `SpendBalance`（先扣配额）；正常路径下这里保证余额 ≥ 金额，所以
        ///   `Buy` 里「配额不够的部分扣现金」只剩显示后余额被别的东西改动的兜底，正常不会走到。
        /// </summary>
        internal static bool CanAfford(int amount)
        {
            try { return amount > 0 && GetBalance() >= amount; }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 每日调度

        /// <summary>
        /// 按「今天是周几」补一次排期。幂等：`SpawnCourier` / `SpawnRecycler` 各自有
        /// `dsp_ration_monday_day` / `dsp_ration_sunday_day` 的「今天已经派过」标记。
        ///
        /// ⚠ 2026-12-14 玩家报「配给站员工特性第一周不来人」：
        ///   `BeginDay()` **只在结束当天时**被 `EndOfDayUIManager.cs:265` 调（它内部才
        ///   `StoreStation.StartDay()` 做 `dayCounter++`，见 PlayerStore.cs:1220-1229），
        ///   **开局第一天根本不会走一次 BeginDay** ⇒ 只挂 `PlayerStore.BeginDay` 的排期
        ///   在第一天一定是空跑。所以除了 BeginDay，还要在「开门 / 读档」各补一次
        ///   （与 `Vanessa.Schedule`、`Byproduct.EnsurePendingSecondVisits` 同一套做法）：
        ///   排队被换天/读档清掉时也能补回来。
        /// </summary>
        internal static void EnsureScheduled(string reason)
        {
            try
            {
                if (!Active) return;
                EnsureInit();
                var station = StoreStation.Instance;
                if (station == null) return;

                int day = station.dayCounter;
                int week = WeekIndex(day);
                int monday = WeekMonday(week);

                // ⚠ 2026-12-20 重做（玩家「配给站人员上门除了第一天会来，其他时候都没法生效」）：
                //   旧实现只在「正好周一 / 正好周日」的那一次 `EnsureScheduled` 里派人。这个门太窄：
                //     · `EnsureScheduled("开门")` 是在 `Plugin.HandleShutterOpened` 那一个巨大的 try 里、
                //       靠后位置调用的（前面任何功能抛异常，都会跳到 catch，后面的调用整段跳过）；
                //       `BeginDay` 的 Postfix 虽然也调一次，但只要这次也没排上（例如当天没开门、
                //       读档丢了队列、又或者被异常打断），就要整整再等 7 天，看起来就是「只来第一天」。
                //     · 旧去重 `AnyOurClientPresent()` 还把**两种**员工当成同一个「在场」：
                //       回收员还在队里/柜台（跨天残留、没送走）时，周一的送货员也会被一起挡掉。
                //   现在改成「按周记账 + 当周补排」：
                //     · 每周第一次 `EnsureScheduled` 做一次周结算（TickWeek 按周去重）；
                //     · 周一到周日之间，只要本周送货员还没服务过、又不在场，就补排（幂等）；
                //     · 周日（本周最后一天）当天，若本周回收员还没上门过、又不在场，就补排；
                //     · 「已服务」在 `DismissCurrentClient` 时按**周**记账（ServedKey 仍写，兼容老档）。
                //   这样无论漏了周几的那次钩子/当天没开门/读档丢队列，都还能在本周内补上，也不会重复派。
                TickWeek(week);

                if (!IsOurClientPresent(CourierId) &&
                    ModData.GetInt(MondayDoneWeekKey, int.MinValue) != week &&
                    ModData.GetInt(MondayServedKey, int.MinValue) != day)
                {
                    SpawnCourier(week);
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：[" + reason + "] 第 " + day
                              + " 天（本周一 " + monday + "）已补排送货员（配额 " + GetBalance() + "）");
                }

                bool sundayDue = day >= monday + 6;
                if (sundayDue && !IsOurClientPresent(RecyclerId) &&
                    ModData.GetInt(SundayDoneWeekKey, int.MinValue) != week &&
                    ModData.GetInt(SundayServedKey, int.MinValue) != day)
                {
                    SpawnRecycler(week);
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：[" + reason + "] 第 " + day
                              + " 天（本周日 " + (monday + 6) + "）已补排回收员");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 配给站分站：[" + reason + "] 补排期失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class DailyPatch
        {
            private static void Postfix()
            {
                EnsureScheduled("换日");
            }
        }

        /// <summary>
        /// 2026-12-18：送货员/回收员**被送走**（服务完或玩家呼走）时记下「当天已服务」。
        /// 读档丢队列的补排逻辑（`MondayServedKey`）靠这个标记收口，
        /// 否则他走后每次开门/读档又会把他排回来（无限重生）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class ServedMarkPatch
        {
            private static void Prefix(PlayerStore __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    var cur = __instance.currentClientInstance;
                    if (cur == null) return;
                    var bp = cur.GetClientBlueprint();
                    string id = bp != null ? bp.identifier : null;
                    var station = StoreStation.Instance;
                    if (station == null) return;

                    if (id == CourierId)
                    {
                        ModData.SetInt(MondayServedKey, station.dayCounter);
                        // 2026-12-20：按周记账 —— 当周之内（哪怕跨天补排出来的）服务/送走都算本周已处理
                        ModData.SetInt(MondayDoneWeekKey, WeekIndex(station.dayCounter));
                        DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周一送货员已服务/送走（第 "
                                       + station.dayCounter + " 天，本周 " + WeekIndex(station.dayCounter) + "）");
                    }
                    else if (id == RecyclerId)
                    {
                        ModData.SetInt(SundayServedKey, station.dayCounter);
                        ModData.SetInt(SundayDoneWeekKey, WeekIndex(station.dayCounter));
                        DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周日回收员已服务/送走（第 "
                                       + station.dayCounter + " 天，本周 " + WeekIndex(station.dayCounter) + "）");
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// 开局初始化（一次性，存档标记幂等）。
        /// 2026-12-22 owner：按公式「初始 200，每周 +20」——开局发 200，
        /// 并把当前周记成已结算，避免首周再叠 +20（否则新档一开就是 220）。
        /// 老存档（0.9.953 及以前 InitKey 已置、开局没拿到 200）的余额用 BaseTopUpKey 一次性补到 200。
        ///
        /// ⚠ 2026-12-22 技术债 MD-01 / MD-02 修（原实现在本函数 :289 / :303「**先落账、后发放**」）：
        ///   · MD-01（新档）：旧顺序是 `SetBool(InitKey,true)` → `AddBalance(200)`。发放其实会失败：
        ///     `PlayerStore` 未就绪、或没配王尔德配给站时 `commissaryData == null` 让 `AddBalance` 静默 no-op；
        ///     而标记已经写死 ⇒ **这 200 永久不发**。另外 `station == null` 时 `TickWeekWeekKey` 没记，
        ///     下一个时机 `TickWeek` 会把首周当「没结算过」再叠 +20，日志却照样宣称「本周不再叠 +20」（谎报）。
        ///   · MD-02（老档补足）：同样是 `SetBool(BaseTopUpKey,true)` 在 `GetBalance()` 之前。
        ///     `GetBalance()` 后端缺失时**假装返回 0** ⇒ 判「不足 200」→ 可能多发；
        ///     `AddBalance` 又静默 no-op ⇒ 补足永久丢失。
        ///   现在统一口径：**先做可失败的事（发放），把余额读回来核对差额，确认到账才写「已完成」键**；
        ///   `StoreStation.Instance` 或余额后端任一未就绪，**一个键都不落**，等下一个时机（开门/读档/换日）重试。
        ///   写键之后也读回校验，日志只报实际观察到的状态（不再无条件宣称「本周不再叠」）。
        /// </summary>
        internal static void EnsureInit()
        {
            try
            {
                if (!Active) return;

                // 环境就绪检查（MD-01/MD-02 的前提）：这几项缺任一，发放必然落空、周键也没地方记。
                // 这里直接返回、不落任何「已完成」键 → 下一次 EnsureScheduled 会再试一遍。
                var station = StoreStation.Instance;
                if (station == null) return;
                int balance;
                if (!TryGetBalance(out balance)) return;

                if (!ModData.GetBool(InitKey, false))
                {
                    // ① 先发放，② 再读回核对，③ 确认到账才记账（顺序不许倒过来）。
                    AddBalance(BaseQuota);
                    int after;
                    bool readBack = TryGetBalance(out after);
                    if (!readBack) after = balance;      // 读不回来就别把日志显示成 0（那是「没读到」不是「余额为 0」）
                    if (!readBack || after - balance < BaseQuota)
                    {
                        // 没发到位：**不写 InitKey**，留给下一次重试（宁可重试，也不要「永久不发」）。
                        DiagSwitch.Log(Plugin.LogTag + " 配给站分站：开局配额发放未到账（余额 " + balance + " → " + after
                                       + "，应 +" + BaseQuota + "），本次不记账，下次时机重试");
                        return;
                    }

                    int week = WeekIndex(station.dayCounter);
                    ModData.SetInt(TickWeekWeekKey, week);
                    bool weekMarked = ModData.GetInt(TickWeekWeekKey, int.MinValue) == week;
                    ModData.SetBool(InitKey, true);
                    bool initMarked = ModData.GetBool(InitKey, false);

                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：开局配额 " + balance + " → " + after
                                   + "（+" + (after - balance) + "）"
                                   + (weekMarked
                                       ? "，第 " + week + " 周已记为已结算（本周不再叠 +" + WeeklyGrowth + "）"
                                       : "，⚠ 第 " + week + " 周结算键写入失败：本周可能再叠 +" + WeeklyGrowth)
                                   + (initMarked ? "" : "，⚠ 开局标记写入失败：下次可能重复发放"));
                    return;
                }

                // 老档迁移：0.9.953 的档开局只有 20，补足到 200（只做一次；已超过 200 的不动）。
                if (ModData.GetBool(BaseTopUpKey, false)) return;
                if (balance >= BaseQuota)
                {
                    // 「无需补足」不涉及发放，可以直接记账（这一步失败也只是下次再判一次，无副作用）。
                    ModData.SetBool(BaseTopUpKey, true);
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：老档配额已 ≥ " + BaseQuota
                                   + "（" + balance + "），无需补足");
                    return;
                }

                int delta = BaseQuota - balance;
                AddBalance(delta);
                int topped;
                bool toppedReadBack = TryGetBalance(out topped);
                if (!toppedReadBack) topped = balance;
                if (!toppedReadBack || topped - balance < delta)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：老档补足未到账（余额 " + balance + " → " + topped
                                   + "，应 +" + delta + "），本次不记账，下次时机重试");
                    return;
                }

                ModData.SetBool(BaseTopUpKey, true);
                bool topUpMarked = ModData.GetBool(BaseTopUpKey, false);
                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：老档初始配额 " + balance + " → " + topped
                               + "（按公式补足 " + delta + "，一次性）"
                               + (topUpMarked ? "" : "，⚠ 补足标记写入失败：下次可能重复补足"));
            }
            catch { }
        }

        /// <summary>周一结算：+20 + min(本周总交易额 5%, 周数×40) + 上周商人交易额 10%。</summary>
        internal static void TickWeek(int weekIndex)
        {
            try
            {
                // ⚠ 2026-12-16 深审 P0：**必须有标记**。
                //   `EnsureScheduled` 被「开门 / 读档 / 换日」三处调用（`Plugin.cs` 两处 +
                //   `DailyPatch`），而这三个时机在**同一个周一**完全可能都触发。`TickWeek` 以前没有标记 ——
                //   于是同一个周一每多跑一次就：`WeekKey` +1（周数虚高）、余额重复 +gain、
                //   本周 `SalesKey` / `MerchantKey` 被清零（玩家当天后续的交易额不再计入下周结算）。
                //   2026-12-20：门槛再放宽成**每周一次**（旧日标记只挡「同一天」；现在补排也可能在周中触发，
                //   所以按「第几周」记账）；旧存档里写过的 TickWeekDayKey 仍然读，避免升级当天重复结算。
                var station = StoreStation.Instance;
                if (station != null)
                {
                    int storedWeek = ModData.GetInt(TickWeekWeekKey, int.MinValue);
                    if (storedWeek == int.MinValue)
                    {
                        // 老存档没有按周的记账：从旧的「上次结算日」反推它属于哪一周，
                        // 否则升级后周中第一次调用会把这一周再结算一遍（多 +20）。
                        int oldDay = ModData.GetInt(TickWeekDayKey, int.MinValue);
                        if (oldDay != int.MinValue) storedWeek = WeekIndex(oldDay);
                    }
                    if (storedWeek == weekIndex) return;   // 这一周已经结算过
                }

                int settledWeek = ModData.GetInt(WeekKey, 0);
                int sales = ModData.GetInt(SalesKey, 0);
                int merchant = ModData.GetInt(MerchantKey, 0);

                int newWeek = settledWeek + 1;
                int cap = newWeek * CapPerWeek;
                int salesBonus = Math.Min((int)Math.Round(sales * SalesShare), cap);
                int merchantBonus = (int)Math.Round(merchant * MerchantShare);

                int gain = WeeklyGrowth + salesBonus + merchantBonus;
                AddBalance(gain);

                // 结算完清零本周计数（merchant 的 10% 就是「上一周」的口径）
                ModData.SetInt(WeekKey, newWeek);
                ModData.SetInt(SalesKey, 0);
                ModData.SetInt(MerchantKey, 0);
                if (station != null)
                {
                    ModData.SetInt(TickWeekDayKey, station.dayCounter);
                    ModData.SetInt(TickWeekWeekKey, weekIndex);
                }

                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：第 " + newWeek + " 周结算 → 配额 +" + gain
                               + "（固定 " + WeeklyGrowth + " + 交易额5% " + salesBonus + "（封顶 " + cap
                               + "）+ 上周商人10% " + merchantBonus + "），现有 " + GetBalance());
                try
                {
                    PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_ration_week_log")
                        .Replace("{0}", gain.ToString()).Replace("{1}", GetBalance().ToString()), "8f8a6a");
                }
                catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：周结算失败 " + e.Message); }
        }

        /// <summary>配送员预算（回收员预算 = 它的一半）。</summary>
        internal static int CourierBudget()
        {
            try
            {
                int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                return 400 + Math.Max(0, day) * 6;
            }
            catch { return 400; }
        }

        // ---------------------------------------------------------------- 送货员（周一）

        private static void SpawnCourier(int weekIndex)
        {
            try
            {
                var store = PlayerStore.Instance;
                var station = StoreStation.Instance;
                if (store == null || station == null || store.storeClientManager == null) return;
                if (IsOurClientPresent(CourierId)) return;      // 本周这位已在队里 / 已在柜台 → 不重复
                if (ModData.GetInt(MondayDoneWeekKey, int.MinValue) == weekIndex) return;   // 本周已经服务完
                if (ModData.GetInt(MondayServedKey, -1) == station.dayCounter) return;   // 今天已经服务完
                // ⚠ 2026-12-18 玩家「补给站分站提供的人在 SL 后消失」：
                //   以前这里用 `MondayDayKey == 今天` 挡重复，而 `clientStack` 不进存档 ——
                //   玩家在送货员到场前存档/读档，队列被清空、标记却还是「今天已派」，
                //   于是这一天他再也不会出现。现在 `MondayDayKey` 只做诊断，
                //   真正的「已完成」由上门的 `DismissCurrentClient` 前缀写 `MondayServedKey`；
                //   没服务过、又不在队里 ⇒ 读档/开门时补排一次（幂等）。
                //   2026-12-20：完成标记升级为**按周**（MondayDoneWeekKey），当周内漏排都能补。
                if (ModData.GetInt(MondayDayKey, -1) == station.dayCounter)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周一送货员不在队里/柜台（读档后队列丢失？），重新补排");
                }

                var client = BuildCourier();
                if (client == null) return;
                store.storeClientManager.AddNextClient(client);
                ModData.SetInt(MondayDayKey, station.dayCounter);
                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周一，送货员排到队首（配额 " + GetBalance() + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：派送货员失败 " + e.Message); }
        }

        /// <summary>这一位（送货员 / 回收员，按 id 分开判断）是不是已经在队里或站在柜台前。</summary>
        private static bool IsOurClientPresent(string id)
        {
            try
            {
                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (mgr == null) return false;

                // 已经在柜台前（读档后 currentClientInstance 可能还在，但队列不存）
                var cur = store.currentClientInstance;
                if (cur != null)
                {
                    var bp = cur.GetClientBlueprint();
                    if (bp != null && bp.identifier == id) return true;
                }

                var stack = mgr.GetClientStack();
                if (stack == null) return false;
                foreach (var c in stack)
                {
                    if (c == null) continue;
                    if (c.identifier == id) return true;
                }
            }
            catch { }
            return false;
        }

        internal static StoreClient BuildCourier()
        {
            try
            {
                var client = new StoreClient();
                client.identifier = CourierId;
                client.displayName = Loc.Table("ClientName", "name_courrier", "Courier");
                client.spriteName = SpriteDict.GetCourrierSpriteName();
                StoreClientFactionSetup.InitLowerLevelCitizen(client);
                client.clientIntent = StoreClient.ClientIntent.DIALOGUE;
                client.tradeReputationMultiplier = 1.0;
                client.cooldown = 6;
                AttachDeliveryDialogue(client, true);
                client.CompleteClientCreation();
                return client;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 配给站分站：造送货员失败 " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 造一轮送货对话（第一次的问候语不同；买完再问「还有需要吗」时就传 false）。
        ///
        /// ⚠ 2026-12-20 修（owner：「配给站分站第一次对话会显示配给站配额为20而非实际值」）：
        ///   旧实现在 BuildCourier / 补排**那一刻**就把配额写死进 `plainText`、把可买档位按当时余额 Add 死。
        ///   `EnsureScheduled` 里 TickWeek 在 SpawnCourier 之前，**不是时序倒置**；问题是缓存：
        ///   从 Build 到玩家真正点开这段对话，配额还会变（开门后排队期间继续做生意：王尔德配给站读
        ///   wildFavor、交易即涨；献血 +40、回收/其它加成等）。而原版 `DisplayClientText` 直接读缓存的
        ///   `plainText`（DialogUIManager.cs:556），所以第一次问候会停在建对象时那笔（如 20）。
        ///   现在给 `ask` 挂 `startAction`：原版 `StartDialogue`（DialogUIManager.cs:275-290）与
        ///   `ContinueConversation`（:427-446）都在读 `plainText` 之前执行它，我们就在这里按**此刻**的
        ///   `GetBalance()` 重写问候语并按当前余额重建档位 —— 第一次对话和后续每一轮都不会再是旧数。
        /// </summary>
        private static void AttachDeliveryDialogue(StoreClient client, bool firstRound)
        {
            try
            {
                var ask = new Dialogue();
                ask.SetStartAction(delegate { RefreshDeliveryDialogue(client, ask, firstRound); });
                // 先填一份：万一有路径不走 startAction 就取 mainDialogue 文本，也不至于空着。
                RefreshDeliveryDialogue(client, ask, firstRound);
                client.mainDialogue = ask;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：造送货对话失败 " + e.Message); }
        }

        /// <summary>按「此刻」的配额重写一轮送货对话的问候语、重建可买档位（startAction 每次进入这句都调）。</summary>
        private static void RefreshDeliveryDialogue(StoreClient client, Dialogue ask, bool firstRound)
        {
            try
            {
                if (client == null || ask == null) return;
                int balance = GetBalance();
                string head = Txt.Get(firstRound ? "dsp_ration_courier_hello" : "dsp_ration_courier_again")
                                   .Replace("{0}", balance.ToString());
                ask.SetText(client.displayName, head);

                // 档位必须每次按当前余额重算：旧的一批是建造时按旧余额筛出来的，直接清掉。
                ask.choices.Clear();

                // 选项：不用了 + 各档（配额不够的档整条不显示，之后每档的 isDisabledFunc 也会再按 CanAfford 复核）
                // 2026-12-22 owner：「不用了」要让他直接走掉，走的时候说「好的」——
                //   点「不用了」→ 送货员接一句「好的」→ 离场（用离场节点的 EndAction，别在点击当帧就赶人）。
                var bye = new Dialogue().SetText("PLAYER", Txt.Get("dsp_ration_choice_none"));
                var byeOk = bye.NextDialogue().SetText(client.displayName, Txt.Get("dsp_ration_courier_ok"));
                byeOk.SetEndAction(delegate
                {
                    try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
                });
                ask.AddChoice(DirectoryMaster.Item("x"), "", "", bye, null);

                for (int i = 0; i < Amounts.Length; i++)
                {
                    int amount = Amounts[i];
                    if (!CanAfford(amount)) continue;   // owner：配额不够就不可选「也不显示」
                    AddAmountChoice(client, ask, amount);
                }

                // 「XX 点」= 剩余余额（仅在余额 < 500 时出现，owner 2026-12-07 口径）
                // ⚠ 2026-12-17 修：**余额正好等于某一档时要跳过**，否则余额 100 会同时出现
                //   「100」和「100 点」两条一模一样的选项（玩家会以为是 bug，也确实多余）。
                if (balance > 0 && balance < 500 && !IsFixedAmount(balance))
                {
                    AddAmountChoice(client, ask, balance);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：刷新送货对话失败 " + e.Message); }
        }

        private static void AddAmountChoice(StoreClient client, Dialogue ask, int amount)
        {
            try
            {
                string label = Txt.Get("dsp_ration_choice_amount").Replace("{0}", amount.ToString());
                var next = new Dialogue().SetText("PLAYER", label);
                // ⚠ 2026-12-17 修（owner：「配给站分站有多余的配额就会无法继续购买」）：
                //   **必须把 `next` 传进 `Buy`**，让 `Buy` 把「下一轮对话」挂成 `next.nextDialogue`。
                //   以前的写法是 `Buy` 里直接 `StartDialogue(client.mainDialogue, true)` 重开，
                //   但原版 `DialogUIManager.SelectChoice` 在跑完 `choiceAction` 之后还会做两步：
                //       currentDialog = choices[index].Item2;        // 覆盖成这条 next
                //       ScheduleFlow(0.5f, ContinueConversation);    // 0.5 秒后沿 next.nextDialogue(=null) → EndConversation
                //   ⇒ 我们刚重开的「还有需要吗」0.5 秒内就被覆盖终结，玩家看到的就是
                //     「配额还剩一大截，但再也买不了」「前三档一选对话框就不见了」。
                ask.AddChoice(DirectoryMaster.Item("$"), "", "", next,
                    delegate { Buy(client, amount, next); },
                    delegate { return CanAfford(amount); });
            }
            catch { }
        }

        /// <summary>买下 amount：扣配额（不足部分兜底从信用点补）→ 给价值 1.25× 的食物 → 还有配额就问「还有需要吗」。</summary>
        private static void Buy(StoreClient client, int amount, Dialogue clicked)
        {
            try
            {
                int beforeBalance = GetBalance();
                int beforeCash = Cash();
                int tookBalance = SpendBalance(amount);
                int rest = amount - tookBalance;
                if (rest > 0)
                {
                    var store = PlayerStore.Instance;
                    if (store != null) store.playerCash -= rest;
                }

                int targetValue = (int)Math.Round(amount / DeliveryPrice);   // = amount × 1.25
                int given = GiveFood(targetValue);

                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：购买 amount=" + amount
                               + " 配额 " + beforeBalance + "→" + GetBalance()
                               + " 现金 " + beforeCash + "→" + Cash()
                               + "（扣余额 " + tookBalance + " + 现金 " + rest + "）"
                               + " 目标价值 " + targetValue + " 实给 " + given);

                // 还有配额就再问一轮（owner：「还有需要吗」→ 回到同一组选项）。
                // ⚠⚠ 2026-12-17 修：**不许在 choiceAction 里直接 StartDialogue**。
                //   原版 `SelectChoice` 跑完 choiceAction 后还会 `currentDialog = choices[index].Item2` +
                //   `ScheduleFlow(0.5f, ContinueConversation)`；`ContinueConversation` 里
                //   `currentDialog = currentDialog.nextDialogue`，孤节点（nextDialogue 为 null）⇒ `EndConversation()`。
                //   所以正确做法是把新一轮对话**挂成点击节点的 nextDialogue**，交给原版状态机自己走：
                //     点档位 → Buy（扣钱发货 + 挂链）→ currentDialog = next → ContinueConversation → next.nextDialogue = 新 ask
                //   ⇐ 这才是原版「一句接一句」的口径（同 `DistributorSuppliers` 的多轮下单对话）。
                //   不可再买时**什么都不挂**，原版沿 null 走 EndConversation，自然收尾（不用手动 CurrentClientLeave）。
                // 下一轮是否挂出：只看还有没有买得起的档（CanAfford 现在只认配额）。没有就让它自然收尾。
                if (HasAnyAffordable())
                {
                    AttachDeliveryDialogue(client, false);      // 重建出一份新的 ask，赋到 client.mainDialogue
                    try { clicked.SetNextDialogue(client.mainDialogue); }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 配给站分站：挂下一轮对话失败 " + e.Message);
                    }
                }
                else
                {
                    // 2026-12-22 owner：「如果兑换完了所有的配额，会说那么这周就到这里了，然后走掉。」
                    //   挂在点击节点的 nextDialogue 上：买完 → 送货员说这句 → EndAction 离场。
                    try
                    {
                        var done = new Dialogue().SetText(client.displayName, Txt.Get("dsp_ration_courier_done"));
                        done.SetEndAction(delegate
                        {
                            try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
                        });
                        clicked.SetNextDialogue(done);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：挂收尾对话失败 " + e.Message); }
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：配额已不足以再买任何一档，本次对话到此为止");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：结算失败 " + e.Message); }
        }

        private static bool HasAnyAffordable()
        {
            for (int i = 0; i < Amounts.Length; i++) if (CanAfford(Amounts[i])) return true;
            int b = GetBalance();
            return b > 0 && b < 500 && CanAfford(b);
        }

        /// <summary>amount 是不是固定档位之一（用来避开「余额档」与固定档重复）。</summary>
        private static bool IsFixedAmount(int amount)
        {
            for (int i = 0; i < Amounts.Length; i++) if (Amounts[i] == amount) return true;
            return false;
        }

        // ---------------------------------------------------------------- 食物池（按价值分档）
        //
        // ⚠ 水必须「灌满再给」：空瓶的 unitValue 只是瓶价（large_bottled_water 仅 9），
        //   真正价值来自 `WaterHelper.GetContainerPrice(item)`（`LIQUID_CONTAINER_BASE_PRICE_TAG`，
        //   `GameItem.GetBaseValue()` 里加上的一项）。反编译核实：
        //     `GetWaterPrice(parts) = round(40 × parts / 1e6)`
        //     ⇒ 250ml ≈ 10、450ml ≈ 18、750ml ≈ 30、2000ml ≈ 80。
        //   灌水入口（WaterPremadeHelper.cs:157-170）：
        //     `AccurateBaseWater(size)`        → 基础水（grade 2）
        //     `AccurateHighQualityWater(size)` → 优质水（grade 1）
        // 池子里以 `water:<size>:<base|hq>` 表示「灌好的水」，其余就是普通物品 id。
        private const string WaterPrefix = "water:";

        private static string Water(string size, bool highQuality)
        {
            return WaterPrefix + size + ":" + (highQuality ? "hq" : "base");
        }

        /// <summary>低档：小的加工食品 / 饮料 / 散装啤酒 / 基础水（小瓶、微型）。</summary>
        private static readonly string[] LowPool =
        {
            Water("mini_bottle", false),            // 瓶装水（微型）450→250ml ≈ 10
            Water("small_bottled_water", false),    // 瓶装水（小）450ml ≈ 18
            "processed_milk", "processed_juice", "processed_meat", "processed_cheese",
            "cat_bar", "li_eat_snackbar", "cup_noodle", "galaxy_blend",
            "red_beer", "soda_red", "energy_drink", "small_morsel",
        };

        /// <summary>中档：价值稍高的 + 基础水（中瓶 = 750ml 标准瓶）。</summary>
        private static readonly string[] MidPool =
        {
            Water("bottled_water", false),          // 瓶装水（标准）750ml ≈ 30
            "water_ration", "water_ration_small",   // 密封水配给包（标准 30 / 小 15）
            "morsel", "fat_meat", "beis_icecream", "small_raw_meat",
        };

        /// <summary>高档：基础水 2L（灌满 ≈ 80）+ 优质水（小/中）+ 高价值食物。</summary>
        private static readonly string[] HighPool =
        {
            Water("large_bottled_water", false),    // 基础水 2L ≈ 80
            Water("large_bottled_water", true),     // 优质水 2L ≈ 200
            Water("small_bottled_water", true),     // 优质水（小）
            Water("bottled_water", true),           // 优质水（标准）
            "nudka", "raw_meat",
        };

        /// <summary>
        /// 把总价值约 targetValue 的食物发到交易区（已拥有），返回实际给到的总价值。
        /// 最高档（> 625，即 500 档及以上）按 owner 要求先必给「生肉（标准）159」+「努特加 85」两件。
        /// </summary>
        internal static int GiveFood(int targetValue)
        {
            int given = 0;
            try
            {
                if (targetValue <= 0) return 0;
                int guard = 0;

                if (targetValue > 625)
                {
                    // owner 2026-12-07：最高档**先独立判定几次大件**（每次从大件池里随机挑一件），
                    // 判完再用普通档位补足剩余价值。
                    int bigRolls = 2;
                    for (int roll = 0; roll < bigRolls && given < targetValue; roll++)
                    {
                        string big = Pick(BigPool);
                        if (big == null) break;
                        int v = AddEntry(big);
                        if (v <= 0) break;
                        given += v;
                    }
                }

                while (given < targetValue && guard++ < 40)
                {
                    int remain = targetValue - given;
                    string entry = PickForRemain(remain, targetValue);
                    if (entry == null) break;
                    int v = AddEntry(entry);
                    if (v <= 0) break;      // 交易区放不下了
                    given += v;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：发食物失败 " + e.Message); }
            return given;
        }

        /// <summary>按剩余价值挑一个别超太多的条目。</summary>
        private static string PickForRemain(int remain, int target)
        {
            try
            {
                string[] pool = target <= 125 ? LowPool
                              : target <= 250 ? Concat(LowPool, MidPool)
                              : Concat(LowPool, MidPool, HighPool);
                string best = null; int bestV = -1;
                string smallest = null; int smallV = int.MaxValue;
                for (int i = 0; i < pool.Length; i++)
                {
                    int v = ValueOf(pool[i]);
                    if (v <= 0) continue;
                    if (v <= remain && v > bestV) { best = pool[i]; bestV = v; }
                    if (v < smallV) { smallest = pool[i]; smallV = v; }
                }
                return best ?? smallest;
            }
            catch { return null; }
        }

        /// <summary>大件池（最高档先独立判定几次从这里挑）。</summary>
        private static readonly string[] BigPool =
        {
            "raw_meat",                              // 生肉（标准）159
            "nudka",                                 // 努特加 85
            Water("large_bottled_water", false),     // 基础水 2L ≈ 80
            Water("large_bottled_water", true),      // 优质水 2L ≈ 200
        };

        private static string Pick(string[] pool)
        {
            try { return pool != null && pool.Length > 0 ? pool[UnityEngine.Random.Range(0, pool.Length)] : null; }
            catch { return null; }
        }

        private static string[] Concat(params string[][] arrays)
        {
            var list = new List<string>();
            foreach (var a in arrays) if (a != null) list.AddRange(a);
            return list.ToArray();
        }

        private static readonly Dictionary<string, int> _valueCache = new Dictionary<string, int>();

        /// <summary>条目 → 一件「现成物品」（水条目会灌满）。</summary>
        private static GameItem CreateEntry(string entry)
        {
            try
            {
                if (string.IsNullOrEmpty(entry)) return null;
                if (entry.StartsWith(WaterPrefix, StringComparison.Ordinal))
                {
                    string[] parts = entry.Split(':');
                    if (parts.Length < 3) return null;
                    string size = parts[1];
                    bool hq = parts[2] == "hq";
                    return hq ? WaterPremadeHelper.AccurateHighQualityWater(size)
                              : WaterPremadeHelper.AccurateBaseWater(size);
                }
                return DirectoryMaster.Item(entry);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 配给站分站：造物品 " + entry + " 失败 " + e.Message);
                return null;
            }
        }

        /// <summary>条目价值（水条目按「灌满后」的价值算，缓存一次）。</summary>
        private static int ValueOf(string entry)
        {
            try
            {
                if (_valueCache.TryGetValue(entry, out int cached)) return cached;
                var tmp = CreateEntry(entry);
                if (tmp == null) return 0;
                int v = (int)tmp.GetBaseValue();     // 含容器水价（GetContainerPrice）
                if (v <= 0) v = (int)tmp.GetCurrentValue();
                _valueCache[entry] = v;
                // 这个是「试算用的临时物品」，别留在游戏里
                try { tmp.Destroy(); } catch { }
                return v;
            }
            catch { return 0; }
        }

        /// <summary>把一件物品放到交易区（已拥有），返回它的价值；放不下返回 0。</summary>
        private static int AddEntry(string entry)
        {
            try
            {
                var item = CreateEntry(entry);
                if (item == null) return 0;
                int v = (int)item.GetBaseValue();
                if (v <= 0) v = (int)item.GetCurrentValue();
                if (!PlayerStore.Instance.TryAddDirectSellingItemToTable(item, isOwend: true))
                {
                    try { item.Destroy(); } catch { }
                    return 0;
                }
                return v;
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 回收员（周日）

        private static void SpawnRecycler(int weekIndex)
        {
            try
            {
                var store = PlayerStore.Instance;
                var station = StoreStation.Instance;
                if (store == null || station == null || store.storeClientManager == null) return;
                if (IsOurClientPresent(RecyclerId)) return;      // 已在队里 / 已在柜台 → 不重复
                if (ModData.GetInt(SundayDoneWeekKey, int.MinValue) == weekIndex) return;   // 本周已经来过
                if (ModData.GetInt(SundayServedKey, -1) == station.dayCounter) return;   // 今天已经服务完
                // 同 SpawnCourier：读档后队列会被清空，没服务过就补排（2026-12-18）
                if (ModData.GetInt(SundayDayKey, -1) == station.dayCounter)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周日回收员不在队里/柜台（读档后队列丢失？），重新补排");
                }

                var client = BuildRecycler();
                if (client == null) return;
                store.storeClientManager.AddNextClient(client);
                ModData.SetInt(SundayDayKey, station.dayCounter);
                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周日，回收员排到队首（预算 "
                               + ModData.GetInt(RecyclerBudgetKey, 0) + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：派回收员失败 " + e.Message); }
        }

        /// <summary>回收员 = 原版粮站负责人形态，只收食物/水/饮料，自带 -30%，预算 = 配送员的一半。</summary>
        internal static StoreClient BuildRecycler()
        {
            try
            {
                int budget = Math.Max(50, CourierBudget() / 2);
                ModData.SetInt(RecyclerBudgetKey, budget);

                var client = new StoreClient();
                client.identifier = RecyclerId;
                // 形象/名字沿用原版粮站负责人（owner：用游戏里的翻译）
                client.displayName = LocHelper.GetLocalizedClientName("name_food_bank_supplier");
                client.spriteName = SpriteDict.GetRandomLowerLevelSpriteName();
                StoreClientFactionSetup.InitLowerLevelCitizen(client);
                client.clientIntent = StoreClient.ClientIntent.BUY;
                client.tradeReputationMultiplier = 3.0;
                client.cooldown = 6;
                client.SetBudget(budget);

                // 只吃自带的 -30%（「不受到任何加减价影响」：别的折价特征一概不挂）
                client.onItemAddedToCounters = delegate (GameItem item)
                {
                    try { if (GeneralHelper.IsItemOwned(item)) item.AddItemFeature(ItemFeatureList.Discount(RecyclerDiscountPct)); }
                    catch { }
                };

                // 只收「食物 / 水 / 饮料」——反编译核实这几类不是同一个类型标记：
                //   食物 FOOD、基础水 WATER_RATION、瓶装水 WATER、饮料 BREVAGE。
                // owner 2026-12-07：「ALCOHOL 不要」⇒ 不收酒类（烈酒/葡萄酒等），只留饮料那条 BREVAGE。
                client.clientBuyingTagList.Add("FOOD");
                client.clientBuyingTagList.Add("WATER");
                client.clientBuyingTagList.Add("WATER_RATION");
                client.clientBuyingTagList.Add("BREVAGE");

                var donate = new Dialogue().SetText("PLAYER", Txt.Get("dsp_ration_donate"));
                var last = new Dialogue().SetText(client.displayName, Txt.Get("dsp_ration_recycler_intro"));
                last.AddChoice(DirectoryMaster.Item("$"), "", "", donate, delegate { DonateAll(); });
                client.mainDialogue = last;

                client.CompleteClientCreation();
                return client;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 配给站分站：造回收员失败 " + e.Message);
                return null;
            }
        }

        /// <summary>捐赠：把柜台上的食物交出去（不换钱），亏损 ×3 计入商人交易额。</summary>
        internal static void DonateAll()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) { try { DialogUIManager.Instance.CurrentClientLeave(); } catch { } return; }

                int loss = 0, n = 0;
                var front = entry.frontInvinvElement;
                // 柜台（前柜）上的食物：直接销毁（相当于送给对方）
                var victims = new List<GameItem>();
                CollectFood(front, victims);
                for (int i = 0; i < victims.Count; i++)
                {
                    var it = victims[i];
                    if (it == null) continue;
                    try
                    {
                        loss += (int)it.GetCurrentValue();
                        n++;
                        it.parentInventory?.Expel(it);
                        it.Destroy();
                    }
                    catch { }
                }

                if (n > 0)
                {
                    int credit = loss * DonationMultiplier;
                    AddMerchantTrade(credit);
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：捐赠 " + n + " 件食物（亏损 " + loss
                                   + "，×" + DonationMultiplier + " = " + credit + " 计入商人交易额）");
                }
                try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 配给站分站：捐赠失败 " + e.Message); }
        }

        /// <summary>是不是「食物 / 水 / 饮料」（四类类型标记，见上方 clientBuyingTagList 的注释）。</summary>
        internal static bool IsFoodish(GameItem item)
        {
            try
            {
                if (item == null) return false;
                // owner 2026-12-07：ALCOHOL 不算（酒类不收）
                return item.IsGameItemType("FOOD") || item.IsGameItemType("WATER")
                       || item.IsGameItemType("WATER_RATION") || item.IsGameItemType("BREVAGE");
            }
            catch { return false; }
        }

        private static void CollectFood(GameInventory inv, List<GameItem> into)
        {
            try
            {
                if (inv == null || into == null) return;
                var items = inv.childItems;   // GameInventory.childItems（GameInventory.cs:17）
                if (items == null) return;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    try { if (IsFoodish(it)) into.Add(it); } catch { }
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- 交易额统计

        private static void AddMerchantTrade(int amount)
        {
            try
            {
                if (amount <= 0) return;
                ModData.SetInt(MerchantKey, ModData.GetInt(MerchantKey, 0) + amount);
            }
            catch { }
        }

        [HarmonyPatch(typeof(RunStats), nameof(RunStats.OnItemSold))]
        internal static class TradeTrackPatch
        {
            private static void Postfix(int cost, StoreClient client)
            {
                try
                {
                    if (!Active || cost <= 0 || client == null) return;
                    // 本周总交易额
                    ModData.SetInt(SalesKey, ModData.GetInt(SalesKey, 0) + cost);
                    // 与本特性商人的交易额
                    if (client.identifier == CourierId || client.identifier == RecyclerId)
                        AddMerchantTrade(cost);
                }
                catch { }
            }
        }
    }
}
