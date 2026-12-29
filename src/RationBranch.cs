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
        private const int MondayMod = 1;
        private const int SundayMod = 0;

        /// <summary>可选购买档位（owner：50 / 100 / 200 / 500 + 剩余配额档）。</summary>
        private static readonly int[] Amounts = { 50, 100, 200, 500 };

        // ---------------------------------------------------------------- 2026-12-29 owner：水的权重可调
        // 「配给站分站这个特质里供货员工卖的水的权重太高了，有一次买了400块的物品只有一个吃的，
        //   其他全是优质水，建议弄个权重可以调整……降低水权重」
        // 旧逻辑：PickForRemain 按价值加权（水价值高 → 权重高），BigPool 均匀随机（水占一半）。
        // 现在给所有「水」条目（灌装瓶装水 + 密封水配给包）的权重乘以这个百分比：
        //   100% = 旧口径（按价值全额权重）；默认 10%（2026-12-29 owner：默认10%）；0% = 完全不抽水（除非只剩水可选）。
        // 设置项在 ModOptions.Register 注册成 0~100 的滑条，存 SaveFiles 全局索引（跨存档生效）。
        internal const string WaterWeightKey = "dsp_ration_water_weight";
        private const int DefaultWaterWeightPercent = 10;
        private static bool _waterWeightLoaded;
        private static int _waterWeightPercent = DefaultWaterWeightPercent;

        internal static int WaterWeightPercent
        {
            get { EnsureWaterWeightLoaded(); return _waterWeightPercent; }
        }

        private static void EnsureWaterWeightLoaded()
        {
            if (_waterWeightLoaded) return;
            _waterWeightLoaded = true;
            try
            {
                int n;
                if (int.TryParse(Persist.LoadString(WaterWeightKey, DefaultWaterWeightPercent.ToString()), out n))
                    _waterWeightPercent = Mathf.Clamp(n, 0, 100);
                else _waterWeightPercent = DefaultWaterWeightPercent;
            }
            catch { _waterWeightPercent = DefaultWaterWeightPercent; }
        }

        internal static void SetWaterWeightPercent(float percent)
        {
            EnsureWaterWeightLoaded();
            int n = Mathf.Clamp(Mathf.RoundToInt(percent), 0, 100);
            _waterWeightPercent = n;
            try { Persist.SaveString(WaterWeightKey, n.ToString()); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 配给站分站：水的权重 = " + n + "%");
        }

        /// <summary>是不是「水」条目（灌装瓶装水或密封水配给包）。</summary>
        private static bool IsWaterEntry(string entry)
        {
            if (string.IsNullOrEmpty(entry)) return false;
            if (entry.StartsWith(WaterPrefix, StringComparison.Ordinal)) return true;
            return entry == "water_ration" || entry == "water_ration_small";
        }

        /// <summary>条目抽取权重：普通条目 = 价值；水条目 = 价值 × 水权重百分比。</summary>
        private static int EntryWeight(string entry, int value)
        {
            if (value <= 0) return 0;
            if (!IsWaterEntry(entry)) return value;
            int pct = WaterWeightPercent;
            if (pct <= 0) return 0;
            int w = (int)Math.Round(value * (pct / 100.0));
            return Mathf.Max(1, w);
        }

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

        // ---------------------------------------------------------------- 配额 / 配给券余额（两个东西）
        //
        // ⚠ 2026-12-24 owner：「配给站的配额和配给券余额是两个东西」——
        //   以前我们把「每週配额」直接加进/扣自 `commissaryData.redeemedCredit`（王尔德配给站时是 wildFavor），
        //   于是分站买东西只动这个合并数：真实的**配给券余额/信用点分文未扣**（玩家「购买时没有扣配给券余额或者信用点」）。
        //   现在拆开：
        //     · 配额 = 本 mod 自己的每週购买额度（存档 ModData 键 dsp_ration_quota）：决定「这周还能买多少」，
        //       初始 200、每周 +20 + 交易额/商人加成；买东西时扣它，配额不够的档位不显示。
        //     · 配给券余额 = 原版 `commissaryData.redeemedCredit`（配了王尔德配给站时按原口径用 `wildFavor`）：
        //       真正的**付款**来源——先扣它，不够的部分扣信用点（playerCash）。
        //     · 信用点 = `PlayerStore.playerCash`。

        private const string QuotaKey = "dsp_ration_quota";

        /// <summary>本周还剩多少「食品配额」（每週购买额度）——本 mod 自己的计数，不动配给券余额。</summary>
        internal static int GetQuota()
        {
            try
            {
                int v = ModData.GetInt(QuotaKey, 0);
                return v > 0 ? v : 0;
            }
            catch { return 0; }
        }

        /// <summary>真正的「配给券余额」：王尔德配给站生效时按原口径读 wildFavor，否则读 redeemedCredit。</summary>
        internal static int GetVoucher()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return 0;
                if (StartingOptions.Has(StartingOptions.PerkWildRation)) return Math.Max(0, store.wildFavor);
                return store.commissaryData != null ? Math.Max(0, store.commissaryData.redeemedCredit) : 0;
            }
            catch { return 0; }
        }

        /// <summary>扣配额（只动我们自己的每週额度；付钱另做）。返回实际扣掉的配额。</summary>
        internal static int SpendQuota(int want)
        {
            try
            {
                if (want <= 0) return 0;
                int have = GetQuota();
                int take = Math.Min(have, want);
                if (take <= 0) return 0;
                ModData.SetInt(QuotaKey, have - take);
                return take;
            }
            catch { return 0; }
        }

        private static void AddQuota(int amount)
        {
            try
            {
                if (amount <= 0) return;
                ModData.SetInt(QuotaKey, GetQuota() + amount);
            }
            catch { }
        }

        /// <summary>从「配给券余额」里扣（不足的由调用方从信用点补）。返回扣掉的券额。</summary>
        internal static int SpendVoucher(int want)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || want <= 0) return 0;
                int have = GetVoucher();
                int take = Math.Min(have, want);
                if (take <= 0) return 0;
                if (StartingOptions.Has(StartingOptions.PerkWildRation)) store.wildFavor -= take;
                else if (store.commissaryData != null) store.commissaryData.redeemedCredit -= take;
                else return 0;
                return take;
            }
            catch { return 0; }
        }

        private static int Cash()
        {
            try { return PlayerStore.Instance != null ? PlayerStore.Instance.playerCash : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 这一档在对话里能不能买：**只看本周配额 ≥ 金额**（owner 2026-12-24 定稿）：
        ///   「余额不够的话，也应该显示所有的配额够的选项，就算配给券余额和信用点不够也要显示，
        ///     只要本周额度够就都显示。」
        ///   以前加了 `配给券余额 + 现金 ≥ 金额` 的付款条件 → 钱不够时 50/100 等档位整条消失，
        ///   而「剩余配额」档（260 之类）却不查付款条件照样出现 → 看起来自相矛盾。
        ///   现在显示/可选只跟配额走；钱不够时照样能买，付款尽量扣券余额，剩下的记在信用点上（可为负）。
        /// </summary>
        internal static bool CanAfford(int amount)
        {
            try { return amount > 0 && GetQuota() >= amount; }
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
                              + " 天（本周一 " + monday + "）已补排送货员（配额 " + GetQuota() + "）");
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
        /// 2026-12-24：配额改成 ModData 自己的键（QuotaKey），不再加进配给券余额。
        ///   · 新档 / 旧版（把配额混进 redeemedCredit 的版本）第一次到这里：配额设成 200，并记本周已结算（首周不再 +20）。
        ///   · 老存档：旧版留在 redeemedCredit/wildFavor 里的数原样保留 —— 那现在是「配给券余额」，归玩家自己花。
        /// </summary>
        internal static void EnsureInit()
        {
            try
            {
                if (!Active) return;
                var station = StoreStation.Instance;
                if (station == null) return;

                int stored = ModData.GetInt(QuotaKey, int.MinValue);
                if (stored != int.MinValue) return;   // 已有配额键（这个档已经初始化过）

                ModData.SetInt(QuotaKey, BaseQuota);
                int after = ModData.GetInt(QuotaKey, int.MinValue);
                if (after != BaseQuota)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：开局配额写入未确认（读回 " + after + "），下次时机重试");
                    return;
                }

                int week = WeekIndex(station.dayCounter);
                ModData.SetInt(TickWeekWeekKey, week);
                ModData.SetBool(InitKey, true);
                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：开局配额 → " + after
                               + "（配额与配给券余额是两回事；配给券余额 " + GetVoucher() + "）"
                               + "，第 " + week + " 周已记为已结算（本周不再叠 +" + WeeklyGrowth + "）");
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

                // ⚠ 2026-12-24 owner：「本周目第十五天，突然只有100配额了」——
                //   以前配额是「银行」：上周花剩多少就留多少，本周只在上周余额上 +gain。
                //   第一周把 260 花光后，第二周就只剩 20+80=100 了 ⇒ 「突然只有 100 配额」。
                //   owner 口径（早期设计稿）：**每周配额 = 200 + 20×周数 + 本周交易额5% + 上周商人10%** ——
                //   是「本周额度」，每周结算时按公式**重新设定**（上周没用完的不累计）。
                //   第 1 周 200；第 2 周 220+bonus；第 3 周 240+bonus ……
                int baseQuota = BaseQuota + WeeklyGrowth * newWeek;
                int quota = baseQuota + salesBonus + merchantBonus;
                ModData.SetInt(QuotaKey, quota);

                // 结算完清零本周计数（merchant 的 10% 就是「上一周」的口径）
                ModData.SetInt(WeekKey, newWeek);
                ModData.SetInt(SalesKey, 0);
                ModData.SetInt(MerchantKey, 0);
                if (station != null)
                {
                    ModData.SetInt(TickWeekDayKey, station.dayCounter);
                    ModData.SetInt(TickWeekWeekKey, weekIndex);
                }

                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：第 " + newWeek + " 周结算 → 本周配额重置为 " + quota
                               + "（初始 " + BaseQuota + " + 固定增长 " + WeeklyGrowth + "×" + newWeek + "=" + (WeeklyGrowth * newWeek)
                               + " + 交易额5% " + salesBonus + "（封顶 " + cap
                               + "）+ 上周商人10% " + merchantBonus + "）；配额 " + GetQuota()
                               + "（配给券余额 " + GetVoucher() + "，信用点 " + Cash() + "）");
                try
                {
                    PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_ration_week_log")
                        .Replace("{0}", quota.ToString()), "8f8a6a");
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
                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：周一，送货员排到队首（配额 " + GetQuota() + "）");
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
        ///   `GetQuota()` 重写问候语并按当前余额重建档位 —— 第一次对话和后续每一轮都不会再是旧数。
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
                int quota = GetQuota();
                string head = Txt.Get(firstRound ? "dsp_ration_courier_hello" : "dsp_ration_courier_again")
                                   .Replace("{0}", quota.ToString());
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
                if (quota > 0 && quota < 500 && !IsFixedAmount(quota))
                {
                    AddAmountChoice(client, ask, quota);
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

        /// <summary>
        /// 买下 amount：**扣配额**（每週额度）→ **付钱**（先扣配给券余额，不足的从信用点补）→ 给价值 1.25× 的食物
        /// → 还有买得起的档就问「还有需要吗」。
        /// 2026-12-24 owner：配额与配给券余额是两个东西——配额只是「这周还能买多少」，钱从券余额/信用点真扣。
        /// </summary>
        private static void Buy(StoreClient client, int amount, Dialogue clicked)
        {
            try
            {
                int quotaBefore = GetQuota();
                int voucherBefore = GetVoucher();
                int cashBefore = Cash();

                int tookQuota = SpendQuota(amount);
                if (tookQuota < amount)
                {
                    // 进到这里只可能是显示后配额被别的东西改了：按能买的额度放回去，不发货（不白送）。
                    if (tookQuota > 0) AddQuota(tookQuota);
                    DiagSwitch.Log(Plugin.LogTag + " 配给站分站：购买中止，配额不足（要 " + amount + "，现有 " + quotaBefore + "）");
                    return;
                }

                int paidVoucher = SpendVoucher(amount);
                int paidCash = amount - paidVoucher;
                if (paidCash > 0)
                {
                    var store = PlayerStore.Instance;
                    if (store != null) store.playerCash -= paidCash;
                }

                int targetValue = (int)Math.Round(amount / DeliveryPrice);   // = amount × 1.25
                int given = GiveFood(targetValue);

                DiagSwitch.Log(Plugin.LogTag + " 配给站分站：购买 amount=" + amount
                               + " 配额 " + quotaBefore + "→" + GetQuota()
                               + " 配给券余额 " + voucherBefore + "→" + GetVoucher()
                               + "（券 " + paidVoucher + " + 信用点 " + paidCash + "）"
                               + " 现金 " + cashBefore + "→" + Cash()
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
                // 下一轮是否挂出：看还有没有买得起的档（CanAfford = 配额够 + 券余额/信用点够付）。没有就让它自然收尾。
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
            int b = GetQuota();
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
                        string big = PickWeighted(BigPool);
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
                // 2026-12-24 owner：「出来的物品没有随机性啊！100/200/50 那几档都没有随机性，一定要随机选」——
                //   旧实现是「选得下的里面挑**价值最大**的那件」，于是每一档每次都是同一串物品（完全确定）。
                //   现在：在所有「放得下(v ≤ remain)」的条目里**按价值加权随机**挑一件（大的更容易中，小的也能中）；
                //   实在没有放得下的才退到最小的那件（轻微超一点，和以前一样）。
                var fits = new List<string>();
                int total = 0;
                string smallest = null; int smallV = int.MaxValue;
                for (int i = 0; i < pool.Length; i++)
                {
                    int v = ValueOf(pool[i]);
                    if (v <= 0) continue;
                    if (v <= remain)
                    {
                        fits.Add(pool[i]);
                        total += EntryWeight(pool[i], v);   // 2026-12-29：水按可调权重打折
                    }
                    if (v < smallV) { smallest = pool[i]; smallV = v; }
                }
                if (fits.Count > 0 && total > 0)
                {
                    int roll = UnityEngine.Random.Range(0, total);   // [0, total)
                    for (int i = 0; i < fits.Count; i++)
                    {
                        int w = EntryWeight(fits[i], ValueOf(fits[i]));
                        if (roll < w) return fits[i];
                        roll -= w;
                    }
                    return fits[fits.Count - 1];
                }
                return smallest;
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

        /// <summary>按 EntryWeight 加权抽一件（BigPool 原来均匀随机，水占一半；2026-12-29 改成同样吃水权重）。</summary>
        private static string PickWeighted(string[] pool)
        {
            try
            {
                if (pool == null || pool.Length == 0) return null;
                int total = 0;
                for (int i = 0; i < pool.Length; i++)
                {
                    int v = ValueOf(pool[i]);
                    if (v <= 0) continue;
                    total += EntryWeight(pool[i], v);
                }
                if (total <= 0) return Pick(pool);
                int roll = UnityEngine.Random.Range(0, total);
                for (int i = 0; i < pool.Length; i++)
                {
                    int v = ValueOf(pool[i]);
                    if (v <= 0) continue;
                    int w = EntryWeight(pool[i], v);
                    if (roll < w) return pool[i];
                    roll -= w;
                }
                return pool[pool.Length - 1];
            }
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

                // 2026-12-24 owner：「配给站回收员删除捐赠键」——回收员只保留原版的回收买卖对话，不再给「捐赠」选项。
                var last = new Dialogue().SetText(client.displayName, Txt.Get("dsp_ration_recycler_intro"));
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
