using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 低息贷款（`dsp_low_interest_loan`，cost = 1 → 界面显示 -1，POSITIVE 绿框）。
    ///
    /// owner 2026-12-17 定稿的两条效果：
    ///   ① **现金下限 -500**：所有「能不能付得起」的判定从 `playerCash &gt;= X`
    ///      放宽成 `playerCash + 500 &gt;= X`（只在本特质生效时）。
    ///   ② **日利息**：每天结算时若 `playerCash &lt; 0`，就
    ///      `playerCash -= round(|playerCash| × 10%)`。
    ///      利息本身**可以**把余额推到 -500 以下 —— 下限是「花钱」下限，不是余额下限。
    ///
    /// 反编译依据（`D:\psmod\_dump\game\_global\`）：
    ///   · `PlayerStore.playerCash` 是 `public int` 字段（PlayerStore.cs:33），
    ///     所以「判定点」只能逐个方法挂补丁，不存在改一次就全生效的读入口。
    ///   · 判定点的形态只有两种：
    ///     a) **谓词方法**（`CanPay` / `CanPayRent` / `CanBuyItemFromTable` / `HasCredit` /
    ///        `CanBeOfferedMortgage` …）—— 方法体里只做比较、不改钱；
    ///     b) **表达式内联**（`num &lt;= playerCash`、UI 按钮的 `SetInteractable(...)`）。
    ///   · `Dialogue.AddChoice`（Dialogue.cs:58-79）把所有对话框里的
    ///     `AddChoice(..., () => playerCash &gt;= X)` 统一收进
    ///     `choiceNextDialogue.isDisabledFunc = (_) =&gt; !choiceEnabled()`，
    ///     再由 `IsDisabled()`（Dialogue.cs:87-91 的 `IsChoiceEnabledAt`/`IsChoiceEnabled` 调用）
    ///     统一求值 —— 这是**一个**改一个就覆盖全部分支/许可/评估/罚款对话的咽喉点。
    ///
    /// 实现口径：**「临时把余额算高 500，跑完再还原」**。
    ///   好处是不用重写任何原版表达式，原版的其它条件（锁定、声望、物品是否存在）原样保留；
    ///   代价是这期间**读取 playerCash 的地方看到的都是虚高的值**，所以凡是会**显示**余额的方法
    ///   （`EndOfDayUIManager.RefreshUI`、`NegociationUIManager.BuildSelling`）一律不用这招，
    ///   改为 Postfix 里**只重算按钮可点状态**，显示继续用真实余额。
    /// </summary>
    internal static class LowInterestLoan
    {
        /// <summary>现金下限：余额可以花到 -500。</summary>
        internal const int Floor = 500;

        /// <summary>日利息百分比（负余额的 10%）。</summary>
        internal const int InterestPercent = 10;

        /// <summary>「哪一天已经结过利息」的存档标记（防止 BeginDay 被同一天调用两次时重复扣）。</summary>
        private const string SettledDayKey = "dsp_loan_interest_day";

        /// <summary>没结过账的哨兵值。</summary>
        private const int NeverSettled = int.MinValue;

        /// <summary>本局是否选了「低息贷款」。已经过 `StartingOptions.Has` 的存档就绪守卫。</summary>
        internal static bool Active
        {
            get
            {
                try { return StartingOptions.Has(StartingOptions.PerkLowInterestLoan); }
                catch { return false; }
            }
        }

        // ================================================================= 现金下限 -500
        //
        // 下面两组补丁共用同一个 `__state` 编码：
        //   `__state == int.MinValue`  ⇒ 这次没有抬价（本特质没生效 / 拿不到 PlayerStore），Finalizer 什么都不做；
        //   否则 `__state` 就是抬手前的真实余额，Finalizer 用它还原。

        /// <summary>抬价前的余额；`NeverSettled` 表示没抬。</summary>
        private static bool Inflate(out int saved)
        {
            saved = NeverSettled;
            if (!Active) return false;
            var store = PlayerStore.Instance;
            if (store == null) return false;
            saved = store.playerCash;
            store.playerCash = saved + Floor;
            return true;
        }

        /// <summary>把余额还原成抬手前的值。</summary>
        private static void Restore(int saved)
        {
            if (saved == NeverSettled) return;
            var store = PlayerStore.Instance;
            if (store != null) store.playerCash = saved;
        }

        /// <summary>
        /// 差值回退：用于**方法体内部会真的扣钱**的路径（例如 `OnBuyAllClick` → `BuyMultipleItem`）。
        /// 抬手期间的所有加减都发生在 `真实值 + 500` 上，所以收尾时把 500 减回去，
        /// 得到的就是「按真实余额结算后的正确终值」。
        /// </summary>
        private static void ShiftBack(int saved)
        {
            if (saved == NeverSettled) return;
            var store = PlayerStore.Instance;
            if (store != null) store.playerCash -= Floor;
        }

        /// <summary>
        /// 谓词类方法：体里只比较、不动钱 ⇒ 用「还原」收尾。
        /// 覆盖：
        ///   · `PlayerStore.CanPay(int price)`（PlayerStore.cs:2487，服务费/许可/贿赂等一大片都走它）
        ///   · `PlayerStore.CanPayRent()`（:1470，房租）
        ///   · `PlayerStore.CanBuyItemFromTable()`（:2592，从顾客后仓买货）
        ///   · `PlayerStore.HasCredit(int amount)`（:4157）
        ///   · `PlayerStore.CanBeOfferedMortgage()`（:3929，能否被推销房贷）
        ///   · `StartingPerkContent.RollGamblingPurchase(int,int)`（StartingPerkContent.cs:500，买彩票/刮刮乐）
        ///   · `StoreClientDialogList.SecurityDialogInspectionFine(int)`（:350，安保罚款对话走哪个分支）
        ///   · `ContrabandHelper.StartInspection(int,bool)`（:117，罚款是否算「已付」）
        /// 这些方法都不修改 `playerCash`（已逐条核对方法体），所以还原不会吞掉任何扣款。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.CanPay))]
        internal static class CanPayPatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.CanPayRent))]
        internal static class CanPayRentPatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.CanBuyItemFromTable))]
        internal static class CanBuyItemFromTablePatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HasCredit))]
        internal static class HasCreditPatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.CanBeOfferedMortgage))]
        internal static class CanBeOfferedMortgagePatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(StartingPerkContent), "RollGamblingPurchase")]
        internal static class RollGamblingPurchasePatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(StoreClientDialogList), "SecurityDialogInspectionFine")]
        internal static class SecurityDialogInspectionFinePatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.StartInspection))]
        internal static class StartInspectionPatch
        {
            private static void Prefix(out int __state) { Inflate(out __state); }
            private static void Finalizer(int __state) { Restore(__state); }
        }

        /// <summary>
        /// `NegociationUIManager.OnBuyAllClick()`（NegociationUIManager.cs:883-904）：
        /// 方法体里有一道 `SumNegociatedValue(list) &lt;= PlayerStore.Instance.playerCash` 的守卫，
        /// 守卫不过就**静默什么都不做**（按钮能点、点下去没反应）。
        /// 它是**先判后扣**（L899 判、L901 → `BuyMultipleItem` → `PlayerStore.BuyItem` 里 `playerCash -= num`），
        /// 所以用「差值回退」：抬手期间照常扣，收尾减掉 500 即得真实终值。
        ///
        /// ⚠ 这条路径内部会调 `RefreshUI()`（BuyMultipleItem:1412），那一刻界面会按虚高余额重绘，
        ///   所以收尾后**再刷一次**界面，把「你的资金」改回真实值。
        /// </summary>
        [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnBuyAllClick))]
        internal static class OnBuyAllClickPatch
        {
            private static void Prefix(out int __state)
            {
                int state;
                Inflate(out state);
                __state = state;
            }

            private static void Postfix(int __state)
            {
                try
                {
                    if (__state == NeverSettled) return;
                    ShiftBack(__state);
                    var ui = NegociationUIManager.Instance;
                    if (ui != null) ui.RefreshUI();
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：买下全部收尾失败 " + e.Message);
                }
            }
        }

        // ================================================================= 只改按钮可点状态（不动显示）

        /// <summary>
        /// `NegociationUIManager.BuildSelling(StoreClient, bool)`（:842-881）里有两处按余额置灰：
        ///   L875 `primaryButton.SetInteractable(... num &lt;= playerCash ...)`（买下这批）
        ///   L879 `secondaryButton.SetInteractable(playerCash &gt;= num2 ...)`（按批发价收下）
        /// 同一方法里 L863 还要**显示**「你的资金」，所以不能抬价重跑，只能 Postfix 重算按钮。
        ///
        /// 重算用的两个私有静态助手（`GetNonOwnedBackInvItems` :375、`SumNegociatedValue` :429）
        /// 与原版完全同源，保证数字不会和界面上的行对不上。
        /// </summary>
        [HarmonyPatch(typeof(NegociationUIManager), "BuildSelling")]
        internal static class BuildSellingPatch
        {
            private static void Postfix(NegociationUIManager __instance, StoreClient storeClient, bool locked)
            {
                try
                {
                    if (!Active || __instance == null || storeClient == null) return;

                    var nonOwned = PrivateStatics.GetNonOwnedBackInvItems();
                    if (nonOwned == null) return;

                    // 原版 L854-859：一次只买一件时，只算「选中的那件」
                    List<GameItem> list = nonOwned;
                    if (storeClient.isMultiBuyDisabled && nonOwned.Count > 1)
                    {
                        var selected = Fields.SelectedItem(__instance);
                        var one = (selected != null && nonOwned.Contains(selected)) ? selected : nonOwned[0];
                        list = new List<GameItem> { one };
                    }

                    int funds = SafeCash() + Floor;

                    var primary = Fields.PrimaryButton(__instance);
                    if (primary != null)
                    {
                        int num = PrivateStatics.SumNegociatedValue(list);
                        primary.SetInteractable(list.Count > 0 && !storeClient.isRegularSellDisable
                                                && num <= funds && !locked);
                    }

                    // 原版只在该顾客是批发型时才建 secondaryButton（L876-879），
                    // 所以「字段非空」就等于「这轮走的是批发那一支」。
                    var secondary = Fields.SecondaryButton(__instance);
                    if (secondary != null)
                    {
                        int wholesale = PlayerStore.Instance.GetWholesalePrice();
                        secondary.SetInteractable(funds >= wholesale && !locked);
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：重算买货按钮失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// `EndOfDayUIManager.RefreshUI()`（EndOfDayUIManager.cs:102-131）：
        ///   L117 `bool flag = num &lt;= 0 || num &lt;= playerCash;` → `endDayButton.SetInteractable(flag)`。
        /// 这条**必须**放开：余额为负时夜间服务费 &gt; 余额，原版会把「结束今天」按钮置灰
        /// ⇒ 玩家既不能付钱也不能收工，整局卡死。同一方法还要显示余额（L120），所以只改按钮。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.RefreshUI))]
        internal static class EndOfDayRefreshPatch
        {
            private static void Postfix(EndOfDayUIManager __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    var button = Fields.EndDayButton(__instance);
                    if (button == null) return;

                    int total = 0;
                    var store = PlayerStore.Instance;
                    if (store == null || store.storeService == null) return;
                    foreach (var service in store.storeService)
                    {
                        if (service != null && service.unlocked && service.isUsing) total += service.cost;
                    }
                    bool ok = total <= 0 || total <= store.playerCash + Floor;
                    button.SetInteractable(ok);
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：重算收工按钮失败 " + e.Message);
                }
            }
        }

        // ================================================================= 对话框条件（一个咽喉点全覆盖）

        /// <summary>
        /// `Dialogue.AddChoice(GameItem, string, string, Dialogue, Action, Func&lt;bool&gt; choiceEnabled)`
        /// （Dialogue.cs:58-79）：
        ///   `choiceNextDialogue.isDisabledFunc = (Dialogue _) =&gt; !choiceEnabled();`
        ///
        /// 全游戏的「这个选项能不能点」都从这里进（房贷首付、周供、营业执照、
        /// 鉴定所升级、安保罚款、贿赂、鉴定报名费…共 15 处 `playerCash` 闭包），
        /// 所以这里把 `choiceEnabled` 包一层：
        ///   **原条件为真 → 放行；原条件为假且本特质生效 → 临时抬 500 再问同一个条件。**
        ///
        /// 只「再问一次」，不自己重写任何判据 ⇒ 非金钱原因（声望不够、前置没做完）依旧是禁用，
        /// 不会把不该开的对话开出来。
        /// </summary>
        [HarmonyPatch(typeof(Dialogue), nameof(Dialogue.AddChoice))]
        internal static class AddChoicePatch
        {
            private static void Prefix(ref Func<bool> choiceEnabled)
            {
                var original = choiceEnabled;
                if (original == null) return;
                choiceEnabled = () => EnabledWithCashLine(original);
            }

            private static bool EnabledWithCashLine(Func<bool> original)
            {
                bool ok;
                try { ok = original(); }
                catch { return false; }
                if (ok) return true;
                if (!Active) return false;

                int saved;
                if (!Inflate(out saved)) return false;
                try { return original(); }
                catch { return false; }
                finally { Restore(saved); }
            }
        }

        // ================================================================= 王尔德网络（WildNetworkUI）

        /// <summary>
        /// 王尔德网络的升级购买（店铺翻新 I 等）是原版里没走 `CanPay`、也没走 `Dialogue.AddChoice` 的
        /// 消费入口，三处都直接把余额和恩惠相加来比，没有低息贷款的 +500：
        ///   · `WildNetworkUI.RefreshSlot`（:402）价签可负担 `cost &lt;= playerCash + wildFavor`
        ///   · `WildNetworkUI.ShowInfo`（:521）「解锁」按钮 `useButton.interactable` 同一个表达式
        ///   · `WildNetworkUI.OnUseClicked`（:571）扣款前的守卫，同一个表达式
        /// 所以现金 300、店铺翻新 I 标价 500 时按钮是灰的（群友 2027-01-02：「只有 300 块钱，
        /// 应该能买 800 块钱以下的呀」「付不了」）。
        /// 修法：按钮/价签只重算可点状态，不抬显示余额；真正扣款时按差额临时补足（最多 500），收尾即回退。
        /// `IsReady()` 原样保留（缺前置 / 冷却 / 本局锁定依旧禁），已解锁的升级不碰。
        /// </summary>
        [HarmonyPatch(typeof(WildNetworkUI), "ShowInfo")]
        internal static class WildNetworkShowInfoPatch
        {
            private static void Postfix(string id)
            {
                try
                {
                    if (!Active || string.IsNullOrEmpty(id)) return;
                    var store = PlayerStore.Instance;
                    if (store == null || store.networkUpgrade == null) return;
                    NetworkUpgrade value;
                    if (!store.networkUpgrade.TryGetValue(id, out value) || value == null) return;
                    if (value.IsUnlocked() || !value.IsReady()) return;
                    var frame = Fields.WildFrame();
                    if (frame == null || frame.useButton == null) return;
                    if (!frame.useButton.gameObject.activeSelf) return;   // 原版把按钮藏了 ⇒ 不强行打开
                    int cost = value.GetCost();
                    if (cost > store.playerCash + store.wildFavor + Floor) return;   // 加了 500 仍买不起 ⇒ 不动
                    frame.useButton.interactable = true;
                    frame.useInnerBorder.color = WildNetworkStyle.BUTTON_INNER;
                    frame.useLabel.color = WildNetworkStyle.BUTTON_TEXT;
                    frame.usePrice.color = WildNetworkStyle.BUTTON_TEXT;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：重算王尔德网络解锁按钮失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(WildNetworkUI), "RefreshSlot")]
        internal static class WildNetworkRefreshSlotPatch
        {
            private static void Postfix(object view)
            {
                try
                {
                    if (!Active || view == null) return;
                    var type = view.GetType();
                    var idField = type.GetField("id");
                    var imageField = type.GetField("tagImage");
                    var textField = type.GetField("tagText");
                    if (idField == null || imageField == null || textField == null) return;
                    string id = idField.GetValue(view) as string;
                    if (string.IsNullOrEmpty(id)) return;
                    var store = PlayerStore.Instance;
                    if (store == null || store.networkUpgrade == null) return;
                    NetworkUpgrade value;
                    if (!store.networkUpgrade.TryGetValue(id, out value) || value == null) return;
                    if (value.IsUnlocked() || !value.IsReady()) return;
                    int cost = value.GetCost();
                    if (cost > store.playerCash + store.wildFavor + Floor) return;
                    var frame = Fields.WildFrame();
                    if (frame == null) return;
                    var image = imageField.GetValue(view) as UnityEngine.UI.Image;
                    var text = textField.GetValue(view) as TMPro.TextMeshProUGUI;
                    if (image == null || text == null) return;
                    image.sprite = frame.priceTagNormal;
                    text.color = WildNetworkStyle.PRICE_TAG_NORMAL_TEXT;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：重算王尔德网络价签失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(WildNetworkUI), "OnUseClicked")]
        internal static class WildNetworkUsePatch
        {
            private static void Prefix(out int __state)
            {
                __state = 0;
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null || store.networkUpgrade == null) return;
                    string id = Fields.WildSelectedId();
                    if (string.IsNullOrEmpty(id)) return;
                    NetworkUpgrade value;
                    if (!store.networkUpgrade.TryGetValue(id, out value) || value == null) return;
                    if (value.IsUnlocked() || !value.IsReady()) return;
                    int cost = value.GetCost();
                    int deficit = cost - (store.playerCash + store.wildFavor);
                    if (deficit <= 0 || deficit > Floor) return;   // 本来就买得起 / 加了 500 仍买不起
                    store.playerCash += deficit;                   // 临时补足差额（最多 500）
                    __state = deficit;
                }
                catch (Exception e)
                {
                    __state = 0;
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：王尔德网络补足差额失败 " + e.Message);
                }
            }

            private static Exception Finalizer(Exception __exception, int __state)
            {
                try
                {
                    if (__state > 0)
                    {
                        var store = PlayerStore.Instance;
                        if (store != null) store.playerCash -= __state;
                        WildNetworkUI.RefreshAll();   // 原版扣款后是用虚高余额刷的界面，这里用真实余额再刷一次
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：王尔德网络扣款回退失败 " + e.Message);
                }
                return __exception;
            }
        }

        // ================================================================= 日利息

        /// <summary>
        /// `PlayerStore.BeginDay()`（PlayerStore.cs:1220-1230，由 `EndOfDayUIManager.cs:265`
        /// 在「结束今天」流程里调用）—— 每天进门结算一次。
        ///
        /// 一天只扣一次：`ModData` 里记「已结算的 dayCounter」。读档/重复调用不会重复计息。
        /// 特质被摘掉（心灵重编程器）后 `Active` 为假，利息立刻停。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayInterestPatch
        {
            private static void Postfix()
            {
                try { ChargeInterest(); }
                catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 低息贷款：结算利息失败 " + e.Message); }
            }
        }

        private static void ChargeInterest()
        {
            if (!Active) return;
            var store = PlayerStore.Instance;
            if (store == null) return;

            int today = -1;
            try { if (StoreStation.Instance != null) today = StoreStation.Instance.dayCounter; }
            catch { }

            int settled = NeverSettled;
            try { settled = ModData.GetInt(SettledDayKey, NeverSettled); }
            catch { }

            if (today >= 0 && settled == today) return;      // 今天已经结过

            int cash = store.playerCash;
            if (cash >= 0)
            {
                try { if (today >= 0) ModData.SetInt(SettledDayKey, today); } catch { }
                return;
            }

            // owner 口径：round(|cash| × 10%)，四舍五入到整数（AwayFromZero = 数学四舍五入）
            int interest = (int)Math.Round(Math.Abs((double)cash) * InterestPercent / 100.0,
                                           MidpointRounding.AwayFromZero);
            if (interest > 0)
            {
                store.playerCash = cash - interest;
                DiagSwitch.Log(Plugin.LogTag + " 低息贷款：第 " + today + " 天结息 " + interest
                           + "（" + cash + " → " + store.playerCash + "）");
            }

            try { if (today >= 0) ModData.SetInt(SettledDayKey, today); } catch { }
        }

        /// <summary>拿当前余额（不触发 PlayerStore 构造）。</summary>
        private static int SafeCash()
        {
            var store = PlayerStore.Instance;
            return store != null ? store.playerCash : 0;
        }

        // ================================================================= 反射缓存

        /// <summary>`NegociationUIManager` 的两个私有静态求和助手。</summary>
        private static class PrivateStatics
        {
            private static MethodInfo _getNonOwned;
            private static MethodInfo _sum;

            internal static List<GameItem> GetNonOwnedBackInvItems()
            {
                try
                {
                    if (_getNonOwned == null)
                    {
                        _getNonOwned = AccessTools.Method(typeof(NegociationUIManager), "GetNonOwnedBackInvItems");
                    }
                    if (_getNonOwned == null) return null;
                    return _getNonOwned.Invoke(null, null) as List<GameItem>;
                }
                catch { return null; }
            }

            internal static int SumNegociatedValue(List<GameItem> items)
            {
                try
                {
                    if (_sum == null)
                    {
                        _sum = AccessTools.Method(typeof(NegociationUIManager), "SumNegociatedValue",
                                                  new[] { typeof(List<GameItem>) });
                    }
                    if (_sum == null || items == null) return 0;
                    object result = _sum.Invoke(null, new object[] { items });
                    return result is int value ? value : 0;
                }
                catch { return 0; }
            }
        }

        /// <summary>几个私有实例字段（都是引用类型，不走 FieldRefAccess，不会触发反射门禁）。</summary>
        private static class Fields
        {
            private static FieldInfo _primary;
            private static FieldInfo _secondary;
            private static FieldInfo _selected;
            private static FieldInfo _endDayButton;
            private static FieldInfo _wildFrame;
            private static FieldInfo _wildSelected;

            internal static TabletButton PrimaryButton(NegociationUIManager ui) =>
                Read(_primary ??= AccessTools.Field(typeof(NegociationUIManager), "primaryButton"), ui) as TabletButton;

            internal static TabletButton SecondaryButton(NegociationUIManager ui) =>
                Read(_secondary ??= AccessTools.Field(typeof(NegociationUIManager), "secondaryButton"), ui) as TabletButton;

            internal static GameItem SelectedItem(NegociationUIManager ui) =>
                Read(_selected ??= AccessTools.Field(typeof(NegociationUIManager), "selectedItem"), ui) as GameItem;

            internal static TabletButton EndDayButton(EndOfDayUIManager ui) =>
                Read(_endDayButton ??= AccessTools.Field(typeof(EndOfDayUIManager), "endDayButton"), ui) as TabletButton;

            /// <summary>`WildNetworkUI.frame`（私有静态字段，指向当前打开的网络界面）。</summary>
            internal static WildNetworkFrame WildFrame()
            {
                try
                {
                    var field = _wildFrame ??= AccessTools.Field(typeof(WildNetworkUI), "frame");
                    return field == null ? null : field.GetValue(null) as WildNetworkFrame;
                }
                catch { return null; }
            }

            /// <summary>`WildNetworkUI.selectedId`（私有静态字段，当前选中的升级 id）。</summary>
            internal static string WildSelectedId()
            {
                try
                {
                    var field = _wildSelected ??= AccessTools.Field(typeof(WildNetworkUI), "selectedId");
                    return field == null ? null : field.GetValue(null) as string;
                }
                catch { return null; }
            }

            private static object Read(FieldInfo field, object instance)
            {
                try { return field == null || instance == null ? null : field.GetValue(instance); }
                catch { return null; }
            }
        }
    }
}
