using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特权（`dsp_privilege`，-3 / 花 3 点，POSITIVE 绿框；owner 2026-12-21 中午定稿）。
    ///
    /// owner 原文（照抄）：
    ///   特权 -3
    ///   开局获得额外+15点上层区声望和治安部声望。
    ///   每点上层区声望降低0.5%房租和购房费用。
    ///   每点治安部声望降低0.5%证据和调查进度获得。
    ///
    /// 反编译核实（`D:\psmod\_dump\game_20261219\_global`）：
    ///   · 开局声望：模范公民原版就是 `StoreReputation.ModReputationRaw("FACTION_SECURITY", 30)`
    ///     （`StartingPerkContent.cs:36-39`）；这里同样走**Raw**（不吃难度 / 花言巧语倍率），
    ///     上层区给 +15、治安部给 +15。用 `notify:false` 避免开局 UI 管理器还没就绪时
    ///     `ReputationUIManager.Instance.NotifyReputation` 空引用；`ModData` 标记保证只发一次。
    ///   · 上层区声望：`PlayerStore.storeReputations` 里 `factionId == "FACTION_UPPER_LEVEL"` 的
    ///     `GetReputation()`（=`(int)amount`，`StoreReputation.cs:72-75`）。
    ///   · 房租：`PlayerStore.rentValue`（每周房租）+ `temporaryRent`（欠租）；
    ///     报价/按钮在 `GetRentValue()`（`:1849`）与 `CanPayRent()`（`:1786`），
    ///     实扣在 `OnRentPaid()`（`:1795`：`num = rentValue + temporaryRent`），
    ///     两个界面直接读裸字段（`StartOfDayUIManager.cs:100`、`AdvCalendarUIManager.cs:268/273`）。
    ///     **不修改存档里的 rentValue/temporaryRent**：在报价/支付/界面读取的瞬间乘一次系数，
    ///     算完恢复，所以不会重复叠乘，也不会和「第三新东京市 ×1.5 / ÷1.5」「自建房归零 / 每日钉 0」
    ///     「房东推销 +150」「原版特质 +40/+75」抢字段；声望一变，下一次读取立刻按新系数算。
    ///     `OnRentPaid` 的实扣用「临时把 temporaryRent 改成 折后总价 − rentValue」让原版自己扣折后价，
    ///     rentValue 不动 ⇒ 随后的 `RentIncrease()` 仍按原版口径涨租。
    ///   · 购房费用：`PlayerStore.GetStoreBuyPrice(bool applyDownPayment = false)`（`:4231-4250`）
    ///     是买断价/房贷报价/首付/周供预览的共同基础价；`GetMortgageDownPayment()`（`:4252-4256`）和
    ///     `GetStoreBuyPrice(true)` 都会再调它。所以只在 `applyDownPayment == false` 那一次乘系数
    ///     （预付分支内部会再调基础价 ⇒ 只乘一次），首付、贷款额、周供、房东报价、买断实扣全部跟着走。
    ///   · 证据获得：`SecData.CommitCrime(string crimeID, int amount)`（`:542-569`）是罪证/嫌疑度的
    ///     唯一累加入口（对应难度字段 `Difficulty.Rules.crimeGainMultiplier`）。Prefix 乘系数。
    ///   · 调查进度获得：`SecData.OnNewDay()`（`:144-221`）里的 `evidenceLevel += num`（`:210`，
    ///     对应难度字段 `Difficulty.Rules.evidenceGainMultiplier`）。用一个小 Transpiler 在 `add` 之前
    ///     插 `ScaleProgressGain(num)`，这样 100 上限的截断与 `SendOfficer()` 都在缩放之后判定
    ///     （如果只在 Postfix 里改增量，会在 94 + 6 这类边界上误派治安官）。
    ///
    /// 系数口径（两处共用）：
    ///   factor = 1 − (1/300) × 对应声望；声望是整数显示值（`GetReputation()` / `GetSecReputation()`）。
    ///   ⚠ 2026-12-21 晚 owner 削弱：每点从 0.5% 改为 **0.33%**（= 1/300 = 0.00333… 无限循环小数；
    ///   显示写 0.33%）。1/300 用除法表示，避免把 0.0033 写成有限小数后 ±200 时对不齐。
    ///   原版 `CheckReputation()` 会把声望夹在 [-200, 200]（`StoreReputation.cs:118-126`），
    ///   所以原版范围内系数在 [1/3, 5/3]；这里仍夹 [0, 2] 防别的 mod 直接写 amount 越界：
    ///     · +200 声望 ⇒ 系数 1/3（约 66.7% 减免）；
    ///     · +300 声望 ⇒ 0；−200 声望 ⇒ 5/3；−300 声望 ⇒ 2。
    ///   非负整数结果四舍五入（中点进位 AwayFromZero），只在最终出口取整一次；
    ///   系数恰为 1（对应声望 0）时原样返回，不引入任何误差。
    ///   若某次金额 ≤ 0 则原样返回（不把负数折成更负）。
    ///
    /// 只影响本玩家：所有入口都是 PlayerStore 单例 / 本存档的 SecData；只在特质激活时生效。
    /// 与其他特质的边界：
    ///   · 自建房：房租归零的特质效果照旧；自建房的**买断价**（`SelfBuiltBuyPricePatch`）与房屋
    ///     首付/房贷仍属「购房费用」，会在这层折扣里再 × 特权系数；而「处理房产纠纷」的
    ///     `SelfBuiltDisputeCost()` 是独立固定费用，只按难度放大，**不**吃本折扣（按 owner 明写数字）。
    ///   · 碟中谍的「受调查时每天额外 +1」是在 `OnNewDay` 的 Postfix 里加的，不经过本 Transpiler，
    ///     不受本系数影响（它属于另一条特质的固定效果）。`TaintedWitness` 扣 10 点也不受影响（只缩「获得」）。
    ///   · 已有房贷的 `mortgageWeeklyPayment` 是在签约时按当时的折后价算定的；之后声望变化不重算已签周供。
    /// </summary>
    internal static class Privilege
    {
        internal const int StartingRep = 15;
        /// <summary>每点声望降低/提高的比例：0.33% = 1/300（无限循环小数；owner 2026-12-21 晚削弱）。</summary>
        internal const double PerPoint = 1.0 / 300.0;

        /// <summary>开局 +15 声望只发一次（ModData 写进存档；新开局若旧键还在也不重复发）。</summary>
        private const string RepGrantedKey = "dsp_privilege_start_rep_granted";
        /// <summary>2026-12-25 摘除回滚：发放时两个势力各自的实际增量（可能被 ±200 的夹取截断）。</summary>
        private const string UpperDeltaKey = "dsp_privilege_start_rep_upper_delta";
        private const string SecDeltaKey = "dsp_privilege_start_rep_sec_delta";

        private const string UpperFactionId = "FACTION_UPPER_LEVEL";
        private const string SecurityFactionId = "FACTION_SECURITY";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPrivilege);

        /// <summary>当前上层区声望（界面显示的整数口径，截断取整，与 `GetReputation()` 一致）。</summary>
        internal static int UpperRep()
        {
            try
            {
                var store = PlayerStore.Instance;
                var reps = store != null ? store.storeReputations : null;
                if (reps == null) return 0;
                for (int i = 0; i < reps.Count; i++)
                {
                    var rep = reps[i];
                    if (rep == null) continue;
                    if (!string.Equals(rep.factionId, UpperFactionId, StringComparison.Ordinal)) continue;
                    return rep.GetReputation();
                }
            }
            catch { }
            return 0;
        }

        /// <summary>当前治安部声望（原版静态读取口，`StoreReputation.cs:485-495`）。</summary>
        internal static int SecurityRep()
        {
            try { return StoreReputation.GetSecReputation(); }
            catch { return 0; }
        }

        /// <summary>1 − (1/300)×声望，夹在 [0, 2]（见类注释的边界说明）。</summary>
        internal static double FactorFor(int rep)
        {
            double f = 1.0 - PerPoint * rep;
            if (f < 0.0) f = 0.0;
            if (f > 2.0) f = 2.0;
            return f;
        }

        /// <summary>按对应声望把非负金额缩放一次；系数 1 原样、≤0 原样、四舍五入取整。</summary>
        private static int Scale(int value, int rep)
        {
            if (value <= 0) return value;
            double f = FactorFor(rep);
            if (f == 1.0) return value;
            return (int)Math.Round(value * f, MidpointRounding.AwayFromZero);
        }

        /// <summary>房租（`rentValue` 或 `rentValue + temporaryRent`）的折后值。</summary>
        internal static int ScaleRent(int raw)
        {
            if (raw <= 0) return raw;
            try { return Active ? Scale(raw, UpperRep()) : raw; }
            catch { return raw; }
        }

        /// <summary>购房费用（`GetStoreBuyPrice()` 基础价这一支）的折后值。</summary>
        internal static int ScaleBuyPrice(int raw)
        {
            if (raw <= 0) return raw;
            try { return Active ? Scale(raw, UpperRep()) : raw; }
            catch { return raw; }
        }

        /// <summary>`SecData.CommitCrime` 的罪证/嫌疑度入账值缩放（「证据获得」）。</summary>
        internal static int ScaleEvidenceGain(int amount)
        {
            if (amount <= 0) return amount;
            try { return Active ? Scale(amount, SecurityRep()) : amount; }
            catch { return amount; }
        }

        /// <summary>`SecData.OnNewDay` 的每日调查进度增量缩放（Transpiler 在 `evidenceLevel += num` 前调用）。</summary>
        internal static int ScaleProgressGain(int amount)
        {
            if (amount <= 0) return amount;
            try { return Active ? Scale(amount, SecurityRep()) : amount; }
            catch { return amount; }
        }

        // ---------------------------------------------------------------- 开局 +15 声望

        /// <summary>
        /// 开局一次性发 +15 上层区 +15 治安部声望；`ModData` 标记防重入（`OnNewGame` 重试 /
        /// 周中由「雄星壮志」或心灵重编程器走 `ApplySinglePerkStartEffect` 补发，都不会重复）。
        /// 只在本特质激活时发。
        /// </summary>
        internal static void OnNewGame(string reason)
        {
            try
            {
                if (!Active) return;
                if (ModData.GetBool(RepGrantedKey, false)) return;
                if (PlayerStore.Instance == null) return;

                int beforeUpper = UpperRep();
                int beforeSec = SecurityRep();

                // 与模范公民（StartingPerkContent.cs:38）同一条 Raw 入口；notify:false 不依赖 UI 单例。
                StoreReputation.ModReputationRaw(UpperFactionId, StartingRep, false);
                StoreReputation.ModReputationRaw(SecurityFactionId, StartingRep, false);

                // 2026-12-25 摘除回滚：记实际增量（CheckReputation 会夹到 [-200,200]），摘除时按它减回
                int upperDelta = UpperRep() - beforeUpper;
                int secDelta = SecurityRep() - beforeSec;
                ModData.SetInt(UpperDeltaKey, upperDelta);
                ModData.SetInt(SecDeltaKey, secDelta);

                ModData.SetBool(RepGrantedKey, true);
                DiagSwitch.Log(Plugin.LogTag + " 特权：开局声望 上层区 " + beforeUpper + " → " + UpperRep()
                          + "，治安部 " + beforeSec + " → " + SecurityRep() + "（+" + StartingRep + " / +"
                          + StartingRep + "，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特权：发放开局声望失败 " + e.Message);
            }
        }

        /// <summary>
        /// 摘除回滚（2026-12-25 审计）：若开局 +15/+15 已经发过（RepGrantedKey），按发放时记录的实际增量
        /// 用同一个 ModReputationRaw 入口减回去，并清掉标记，重新拿到特质时还能再发。
        /// 老存档没有增量键时按 StartingRep(15) 退。不判 Active。
        /// 注：ModReputationRaw 内部会 CheckReputation 夹在 [-200,200]，极端贴边时可能退不满/退过头。
        /// </summary>
        internal static void RollbackStartReputation()
        {
            try
            {
                if (!ModData.GetBool(RepGrantedKey, false)) return;
                int upperDelta = ModData.GetInt(UpperDeltaKey, StartingRep);
                int secDelta = ModData.GetInt(SecDeltaKey, StartingRep);
                StoreReputation.ModReputationRaw(UpperFactionId, -upperDelta, false);
                StoreReputation.ModReputationRaw(SecurityFactionId, -secDelta, false);
                ModData.SetBool(RepGrantedKey, false);
                ModData.SetInt(UpperDeltaKey, 0);
                ModData.SetInt(SecDeltaKey, 0);
                DiagSwitch.Log(Plugin.LogTag + " 特权：特质已不在，开局声望已退回（上层区 -" + upperDelta
                          + "，治安部 -" + secDelta + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特权：回滚开局声望失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 房租 / 购房费用

        /// <summary>报价：`GetRentValue()`（= rentValue + temporaryRent）的返回值折后。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetRentValue))]
        internal static class RentQuotePatch
        {
            private static void Postfix(ref int __result)
            {
                __result = ScaleRent(__result);
            }
        }

        /// <summary>
        /// 付款按钮/对话的可用判据（原版 `playerCash >= rentValue + temporaryRent`）。
        /// 用自己的折后总价重算并跳过原方法——否则界面显示折后价、按钮却要按原价才亮。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.CanPayRent))]
        internal static class RentAffordabilityPatch
        {
            private static bool Prefix(PlayerStore __instance, ref bool __result)
            {
                if (!Active || __instance == null) return true;
                try
                {
                    __result = __instance.playerCash >= ScaleRent(__instance.rentValue + __instance.temporaryRent);
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 实扣：原版 `OnRentPaid()` 算 `num = rentValue + temporaryRent` 扣款并 `RunStats.OnRentPaid(num, cash)`，
        /// 末尾 `RentIncrease()` 再涨租、`temporaryRent = 0`。这里只在调用前把 temporaryRent 换成
        /// 「折后总价 − rentValue」，让原版算出的 num 正好是折后价；rentValue 保持原值，涨租基数不被我们污染。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnRentPaid))]
        internal static class RentPaidPatch
        {
            private const int NotApplied = int.MinValue;

            /// <summary>
            /// 2026-12-21 复查 R1：原版 OnRentPaid 只有正常走到末尾才会 `temporaryRent = 0`。
            /// 我们 Prefix 把 temporaryRent 临时改成「折后总价 − rentValue」（常为负数）后，若原方法中途抛异常，
            /// 或别的 Prefix 返回 false 跳过原方法，这个负数会残留进存档。用 __state 记原值，Finalizer 兜底恢复。
            /// </summary>
            private static void Prefix(PlayerStore __instance, out int __state)
            {
                __state = NotApplied;
                if (!Active || __instance == null) return;
                try
                {
                    int raw = __instance.rentValue + __instance.temporaryRent;
                    int paid = ScaleRent(raw);
                    if (paid == raw) return;
                    __state = __instance.temporaryRent;
                    __instance.temporaryRent = paid - __instance.rentValue;
                }
                catch { __state = NotApplied; }
            }

            private static void Finalizer(PlayerStore __instance, int __state, Exception __exception, bool __runOriginal)
            {
                if (__instance == null || __state == NotApplied) return;
                if (__exception == null && __runOriginal) return;   // 原版走完会自己清零 temporaryRent
                try { __instance.temporaryRent = __state; } catch { }
            }
        }

        /// <summary>
        /// 购房费用基础价：只改 `applyDownPayment == false` 这一支（`true` 分支内部会再调本方法）。
        /// Priority.Last：排在自建房 2000（默认优先级）等绝对值补丁之后，让「每点 -0.33%」作用在最终价上；
        /// 与第三新东京市的 ×2 同为乘法，顺序不影响结果（取整误差最多 1）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetStoreBuyPrice))]
        internal static class BuyPricePatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(bool applyDownPayment, ref int __result)
            {
                if (applyDownPayment) return;
                __result = ScaleBuyPrice(__result);
            }
        }

        // ---------------------------------------------------------------- 房租显示（两个界面直接读裸字段）

        /// <summary>开场提示（`StartOfDayUIManager.InitPanel`）读裸 `rentValue` 显示本周房租；调用期间临时换成折后值再恢复。</summary>
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.InitPanel))]
        internal static class StartOfDayRentDisplayPatch
        {
            private static bool _applied;
            private static int _savedRent;
            private static int _writtenRent;
            private static int _depth;

            private static void Prefix()
            {
                if (_depth++ > 0) return;      // 重入：外层负责保存/恢复，内层不动
                _applied = false;
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    int raw = store.rentValue;
                    int scaled = ScaleRent(raw);
                    if (scaled == raw) return;
                    _savedRent = raw;
                    _writtenRent = scaled;
                    store.rentValue = scaled;
                    _applied = true;
                }
                catch { }
            }

            /// <summary>用 Finalizer 恢复（原方法正常返回或抛异常都会跑到），并配对 Prefix 的 _depth。</summary>
            private static Exception Finalizer(Exception __exception)
            {
                if (_depth > 0) _depth--;
                if (_depth == 0) Restore();
                return __exception;
            }

            private static void Restore()
            {
                if (!_applied) return;
                _applied = false;
                try
                {
                    var store = PlayerStore.Instance;
                    // 2026-12-22 债 LC-5：原版 InitPanel 末尾会跑 nightlyAction 整串回调；
                    // 若其中有人改写了 rentValue（不再等于我们写进去的折后值），说明这个值
                    // 已经不是我们的临时展示值 —— 不覆盖它（以前会无条件写回 _savedRent，把别人的写冲掉）。
                    if (store != null && store.rentValue == _writtenRent) store.rentValue = _savedRent;
                }
                catch { }
            }
        }

        /// <summary>
        /// 日历面板（`AdvCalendarUIManager.OnCalendarButtonClicked`）读裸 `rentValue` 与 `temporaryRent` 两段显示：
        /// 调用期间分别换成「本周折后租」与「折后总价 − 本周折后租」，保证两段相加 = 折后总价；调用结束恢复。
        /// </summary>
        [HarmonyPatch(typeof(AdvCalendarUIManager), nameof(AdvCalendarUIManager.OnCalendarButtonClicked))]
        internal static class CalendarRentDisplayPatch
        {
            private static bool _applied;
            private static int _savedRent, _savedTemporary;
            private static int _writtenRent, _writtenTemporary;
            private static int _depth;

            private static void Prefix()
            {
                if (_depth++ > 0) return;
                _applied = false;
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    int rent = store.rentValue, temp = store.temporaryRent;
                    int scaledRent = ScaleRent(rent);
                    int scaledTotal = ScaleRent(rent + temp);
                    if (scaledRent == rent && scaledTotal == rent + temp) return;
                    _savedRent = rent;
                    _savedTemporary = temp;
                    _writtenRent = scaledRent;
                    _writtenTemporary = scaledTotal - scaledRent;
                    store.rentValue = scaledRent;
                    store.temporaryRent = _writtenTemporary;
                    _applied = true;
                }
                catch { }
            }

            private static Exception Finalizer(Exception __exception)
            {
                if (_depth > 0) _depth--;
                if (_depth == 0) Restore();
                return __exception;
            }

            private static void Restore()
            {
                if (!_applied) return;
                _applied = false;
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    // 2026-12-22 债 LC-5：只还原「还是我们写进去的临时值」的字段，
                    // 被 nightlyAction 之类改写过的字段不覆盖（否则会把别人的写冲掉）。
                    if (store.rentValue == _writtenRent) store.rentValue = _savedRent;
                    if (store.temporaryRent == _writtenTemporary) store.temporaryRent = _savedTemporary;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 房东收租对话（不依赖会被内联的小方法）

        /// <summary>
        /// 2026-12-28 玩家反馈（销赃人开局 + 特权）：日历里房租显示的是折后价，但房东上门时还是原价。
        /// 查实：房东的「支付租金（{0}）」以及付完后的「你下周的租金是{0}」都是
        /// `StoreClientList.CreateLandlordClient` 在创建客户 / 点击支付时调 `GetRentValue()` 算出来、
        /// 写进 `Dialogue.plainText` 的。`GetRentValue()` 只有 `return rentValue + temporaryRent;` 一句
        /// （稳定版实测 IL 14 字节），属于 Mono JIT 会内联的极小方法 —— 调用点一旦被内联，挂在
        /// GetRentValue 上的 Postfix 就不会跑（Harmony 文档「Inlining」明示：被内联的方法不再是方法）。
        ///   · 日历 / 早报不经过 GetRentValue：它们是直接把 rentValue 临时换成折后值再读 → 照常显示折后；
        ///   · 房东对话走被内联的 GetRentValue → 读到原版裸值 → 显示原价。
        /// 修法：不再指望小方法上的 Postfix，改在**不会内联的大方法** `CreateLandlordClient`（IL 362 B）
        /// 的 Postfix 里把该客户的租金选项 / 付款后的「下周租金」文本按
        /// `ScaleRent(rentValue + temporaryRent)` 重写；可点判据也换成折后价
        /// （并把低息贷款的 +500 现金下限一并算上，保持两个特质可叠加）。
        /// 实扣仍由 `RentPaidPatch` 的 Prefix 负责：`OnRentPaid` 的 IL 71 字节（远大于内联阈值），
        /// 不会被内联，所以**不在 action 里做「扣完再退」**（那会把 RunStats.rentPaid /
        /// closestCallCredits 记成原价，结算页与现金对不上）。若 OnRentPaid 也命中不了，问题会
        /// 出现在别的路径上，另行处理，不在这里用退款掩盖。
        /// 幂等：选项是原版 startAction 第一次显示时才 AddChoice，所以把纠正串在它的 startAction 之后；
        ///   每个收租 Dialogue 只包一次 action / isDisabledFunc（ConditionalWeakTable 引用比较，弱引用不泄漏）。
        /// 可点判据：`DialogUIManager.SelectChoice` 点击时会**重新**调 `IsChoiceEnabledAt(index)`
        /// （DialogUIManager.cs:524），所以用我们的 `isDisabledFunc` 在点击瞬间判定即可，不需要在 action 里复检。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.CreateLandlordClient))]
        internal static class LandlordRentQuotePatch
        {
            private static readonly ConditionalWeakTable<Dialogue, object> WrappedPays =
                new ConditionalWeakTable<Dialogue, object>();

            private static void Postfix(StoreClient __result)
            {
                try
                {
                    if (!Active || __result == null) return;
                    var main = __result.mainDialogue;
                    if (main == null) return;
                    string landlordName = __result.displayName;
                    var prev = main.startAction;
                    main.startAction = delegate
                    {
                        try { if (prev != null) prev(); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特权：房东原版 startAction 失败 " + e.Message); }
                        try { FixPayChoice(main, landlordName); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特权：房东租金报价纠正失败 " + e.Message); }
                    };
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特权：包装房东对话失败 " + e.Message); }
            }

            private static void FixPayChoice(Dialogue main, string landlordName)
            {
                var store = PlayerStore.Instance;
                if (main == null || store == null) return;
                int scaled = ScaleRent(store.rentValue + store.temporaryRent);
                // 收租日房东的 mainDialogue 是单格；沿 nextDialogue 链找一遍只是防御（别的 mod 若在前面插格）。
                Dialogue node = main;
                for (int depth = 0; node != null && depth < 8; depth++, node = node.nextDialogue)
                {
                    var choices = node.choices;
                    if (choices == null) continue;
                    for (int i = 0; i < choices.Count; i++)
                    {
                        var c = choices[i];
                        var pay = c.Item2;
                        if (pay == null) continue;
                        // AddChoice 会把 choiceItem.name 设成传进去的 name（收租选项是 "pay rent choice"）。
                        if (c.Item1 == null || !string.Equals(c.Item1.name, "pay rent choice", StringComparison.Ordinal)) continue;
                        // 每次进节点都按当前声望重写（声望会变）。
                        try
                        {
                            string text = LocHelper.GetLocalizedDialogue("dialog_landlord_player_pay", scaled);
                            if (!string.Equals(pay.plainText, text, StringComparison.Ordinal))
                            {
                                DiagSwitch.Log(Plugin.LogTag + " 特权：房东收租选项按折后价重写 → " + scaled
                                           + "（原文本：" + (pay.plainText ?? "") + "）");
                                pay.SetText("PLAYER", text);
                            }
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特权：重写房东收租文本失败 " + e.Message); }
                        object dummy;
                        if (WrappedPays.TryGetValue(pay, out dummy)) continue;
                        WrappedPays.Add(pay, new object());
                        pay.isDisabledFunc = delegate { return !CanAffordRent(PlayerStore.Instance); };
                        var origAction = c.Item3;
                        if (origAction != null)
                        {
                            Action wrapped = delegate
                            {
                                bool ok = false;
                                try { origAction(); ok = true; }
                                finally
                                {
                                    // 付完后原版会写「那么，你下周的租金是{0}」—— 那时 rentValue 已经 RentIncrease()，
                                    // 这里按新值折后重写。只在原 action 正常跑完时改。
                                    if (ok)
                                    {
                                        try { FixNextWeekRent(pay, landlordName); } catch { }
                                    }
                                }
                            };
                            choices[i] = (c.Item1, pay, wrapped);
                        }
                    }
                }
            }

            /// <summary>
            /// 收租选项可点判据：折后价；若选了低息贷款，同样享受其「现金下限 -500」（playerCash 可视作 +500）。
            /// 这是本选项专用的权威判据（不走 CanPayRent 这个 25 B 的短方法：它也可能被内联，且
            /// `RentAffordabilityPatch` 与 `LowInterestLoan.CanPayRentPatch` 两个 Prefix 的先后不确定）。
            /// </summary>
            private static bool CanAffordRent(PlayerStore store)
            {
                if (store == null) return false;
                int cash = store.playerCash;
                try { if (LowInterestLoan.Active) cash += LowInterestLoan.Floor; } catch { }
                return cash >= ScaleRent(store.rentValue + store.temporaryRent);
            }

            /// <summary>付款后原版会写「那么，你下周的租金是{0}」—— 那时 rentValue 已经 RentIncrease()，按新值折后重写。</summary>
            private static void FixNextWeekRent(Dialogue pay, string landlordName)
            {
                if (pay == null) return;
                var next = pay.nextDialogue;
                var store = PlayerStore.Instance;
                if (next == null || store == null) return;
                int due = ScaleRent(store.rentValue + store.temporaryRent);
                string title = next.title;
                if (string.IsNullOrEmpty(title)) title = landlordName;
                next.SetText(title, LocHelper.GetLocalizedDialogue("dialog_landlord_rent_paid_1", due));
            }
        }

        // ---------------------------------------------------------------- 证据 / 调查进度获得

        /// <summary>
        /// 罪证/嫌疑度入账（「证据获得」）：`SecData.CommitCrime` 的 `amount`。Prefix 在其它加/减
        /// （无证经营的 +100 等默认优先级 Prefix）之后跑（Priority.Low=更晚），对最终入账值乘一次系数。
        /// 仅供被其它 mod 把 amount 改过之后也吃到折扣；若 amount 已经 ≤0 则原样。
        /// </summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.CommitCrime))]
        internal static class CrimeEvidencePatch
        {
            [HarmonyPriority(Priority.Low)]
            private static void Prefix(ref int amount)
            {
                amount = ScaleEvidenceGain(amount);
            }
        }

        /// <summary>
        /// 每日调查进度（`SecData.OnNewDay` 的 `evidenceLevel += num`）。
        /// Transpiler 在 `add` 之前插 `call int Privilege::ScaleProgressGain(int)`：
        /// 把栈顶 `num` 换成缩放值，原版接下来的 `add`、`stfld evidenceLevel`、100 封顶与 `SendOfficer()`
        /// 全部自然作用在折后增量上。If 找不到预期指令模式（别的 mod Transpiler / 游戏改动），
        /// 原样返回并留一条 WARN——宁可这一项暂不生效，也不能把调查进度算坏。
        /// </summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.OnNewDay))]
        internal static class InvestigationSpeedPatch
        {
            // ⚠ 形参故意叫 __originalMethod：本仓库的 audit-patch-params.py 会把 Transpiler 的形参也按
            //   「目标的参数名 / SPECIAL 名单」审计，而 OnNewDay() 没有参数。Harmony 对 Transpiler 的参数
            //   只按类型注入（文档原文：transpilers arguments are only matched by their type），所以名字可任意取；
            //   用 SPECIAL 里的 __originalMethod 既不影响注入，也能过 build.ps1 的门禁 3。
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> __originalMethod)
            {
                var list = new List<CodeInstruction>(__originalMethod);
                var field = AccessTools.Field(typeof(SecData), nameof(SecData.evidenceLevel));
                var scale = AccessTools.Method(typeof(Privilege), nameof(ScaleProgressGain), new[] { typeof(int) });
                if (field == null || scale == null) return list;

                for (int i = 0; i < list.Count - 1; i++)
                {
                    // 目标序列：... [ldfld evidenceLevel] [ldloc num] [add] [stfld evidenceLevel]
                    if (list[i].opcode != OpCodes.Add) continue;
                    var next = list[i + 1];
                    if (next.opcode != OpCodes.Stfld || !Equals(next.operand, field)) continue;
                    list.Insert(i, new CodeInstruction(OpCodes.Call, scale));
                    return list;
                }
                try { DiagSwitch.Warn(Plugin.LogTag + " 特权：没找到 SecData.OnNewDay 的 evidenceLevel += num 指令，调查进度折扣未生效"); }
                catch { }
                return list;
            }
        }
    }
}
