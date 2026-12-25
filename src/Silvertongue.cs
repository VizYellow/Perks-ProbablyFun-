using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 油嘴滑舌（-1，绿）：涨价成功率 +20%；涨价带来的声望损失减半；
    /// 让价带来的声望奖励和预算加成提高一半（owner 2026-12-20 新稿）。
    ///
    /// 原版讲价在 BargainUIManager（以下行号以 0.46D 反编译结果为准）：
    ///   · 成功率：`GetBargainSuccessChance(type, percent)`（:1258）→ 加价/砍价是
    ///     `100 - percent*2 + 阵营声望加成 + 事件顾客 15 + DealMaker加成`（0~100）；
    ///     打折(Discount)、收购加价(BuyingMarkup)、威胁(Threaten) 固定 100。
    ///     但这个方法全工程只被 GetBargainTooltip（:1343）读，真正掷骰的三个入口各自内联重算：
    ///     OfferMarkup（:803 的 num2）、DemandBuyingDiscount（:996 的 num2）、
    ///     Blackmail（:901 的 num3 = 60 + 敲诈声望加成 + 事件 15 + DealMaker），再用
    ///     `RNG.GetRandomInt(0, 99) < 阈值` 判定（:814 / :1007 / :906）。
    ///     威胁(Threaten) 不掷骰，只按 isAug 走真/假两条分支。
    ///   · 声望损失分两种：
    ///     a) 交易声望倍率：`GetBadBargainPenalty`（:1368）按幅度给正数 0.5/1.5/3/5，
    ///        由 `ComputeDirectionalMultiplier`（:1146）累加后取负，变成面板上的
    ///        x-0.50 / x-1.50 / x-3.00 / x-5.00（敲诈另加字面量 6 → x-6.00）。
    ///     b) 固定声望惩罚：谈崩/被拒时直接 `StoreReputation.ModReputation(阵营, 负数)`：
    ///        加价被拒 -3（:839）、砍价被拒 -3（:1022）、勒索被拒 -5（:923）、
    ///        冤枉勒索 -7/-10（:934）、假威胁 -7/-10（:1068）。
    /// 所以这个特质做了四件事：
    ///   1) 交易声望倍率惩罚减半（BadBargainPenaltyPatch，符号判断修好后才真正生效）：
    ///      抬高售价 / 压价 → x-0.25 / x-0.75 / x-1.50 / x-2.50。
    ///   2) 让利侧倍率「大于 1 的部分加一半」（NiceBoostPatch）：
    ///      提供折扣 / 购买侧让价 → x1.98 / x2.80 / x4.00 / x5.35。
    ///   3) 四个会改声望的入口（OfferMarkup / Blackmail / DemandBuyingDiscount / ThreatenAug）
    ///      用一层作用域标记，期间 ModReputation 的负数减半（向零取整，-3 → -1）。
    ///   4) 提高讲价成功率（BargainRollShiftPatch，2026-11-20 起真正生效）：
    ///      把讲价掷骰的随机数往下压 20（等效成功率 +20），抬价 / 压价 / 敲诈三个会掷骰的入口都覆盖；
    ///      另外 `GetBargainSuccessChance` 的 Postfix 也 +20（上限 95），让 tooltip 显示的数和真实掷骰一致。
    ///   5) 让价带来的预算加成也提高一半（DiscountBudgetBoostPatch，owner 2026-12-20 新稿）：
    ///      原版 `OfferDiscount` 成功后按 `percent × 2%` 给顾客 `ModBudget`（BargainUIManager.cs:776-780）；
    ///      Postfix 按这次实际增加的预算再补 50%，不动 `ApplyBudgetModifier` 的倍率链。
    /// </summary>
    internal static class Silvertongue
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSilvertongue);

        /// <summary>讲价成功率加成（百分点）。</summary>
        private const int SuccessBonus = 20;
        private const int SuccessCap = 95;

        /// <summary>声望损失减半时用的系数。</summary>
        private const float RepLossFactor = 0.5f;

        /// <summary>
        /// 让利侧倍率「大于 1 的那一部分」的放大系数：1.5 表示把（倍率 − 1）再加一半，
        /// 也就是 `新倍率 = 1 + (旧倍率 − 1) × 1.5`。
        /// 例（客户端基础倍率为 1.0 时）：提供折扣 −10% 原版 x1.65 → 1 + 0.65×1.5 = x1.98；
        /// −25% x2.20 → x2.80；−50% x3.00 → x4.00；−75% x3.90 → x5.35。
        /// 惩罚一侧（抬高售价/压价/敲诈）不受影响。
        /// </summary>
        private const double NiceBoostFactor = 1.5;

        /// <summary>当前这次讲价操作里是否要软化声望损失。</summary>
        private static bool _inBargain;

        internal static void ResetSession() => _inBargain = false;

        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.GetBargainSuccessChance))]
        internal static class SuccessChancePatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                if (__result <= 0) return;                    // alwaysReject 之类本来就 0，别硬塞
                int before = __result;
                __result = Mathf.Clamp(__result + SuccessBonus, 0, SuccessCap);
                // 诊断用：玩家报「讲价成功率感觉没变」时，从日志能直接看到原值→新值
                if (__result != before)
                {
                }
            }
        }

        /// <summary>
        /// 「提高讲价成功率」的正主（2026-11-20 补上，之前只改了 tooltip、真实掷骰没动）：
        /// 把讲价掷骰的随机数往下压 `SuccessBonus`，等效成功率 +20。
        ///
        /// 原版掷骰在 `OfferMarkup` / `DemandBuyingDiscount` / `Blackmail` 里各自内联
        /// （`int randomInt = RNG.GetRandomInt(0, 99); if (randomInt < 阈值) 成功`，
        ///   BargainUIManager.cs:814 / :1007 / :906），阈值是局部变量、Harmony 改不到，
        ///   所以反过来压随机数：`randomInt -= 20` 之后
        ///     · `randomInt < num2` 的成功区间等效 +20%；
        ///     · 「拒绝但留下」区间宽度不变；
        ///     · 「直接走人」区间 -20%。
        /// 作用域复用现成的 `_inBargain`（OfferMarkup / DemandBuyingDiscount / Blackmail / ThreatenAug
        /// 四个入口的 Prefix/Postfix 已置位）。⚠ 但 `_inBargain` 覆盖的是**整个方法体**，
        /// 而这四个入口成功/失败分支里会调 `CreateAcceptReluctantDialog` / `CreateRejectDialog` /
        /// `CreateLeaveDialog` 等去选台词，那些走的是 `GetRandomInt(0, lines.Count - 1)`（小范围）。
        /// 所以必须**再判范围**：只压 `min==0 && max==99`（讲价掷骰），小范围下标一概不碰，
        /// 否则 -20 会把 0~N 的下标压成负数 → IndexOutOfRangeException（2026-11-21 玩家报的
        /// 「开门触发越界 / NPC 只默默收或拒」就是它）。威胁(Threaten)不掷骰，自然也没影响。
        /// </summary>
        [HarmonyPatch(typeof(RNG), "GetRandomInt", new[] { typeof(int), typeof(int) })]
        internal static class BargainRollShiftPatch
        {
            private static void Postfix(int minInclusive, int maxInclusive, ref int __result)
            {
                try
                {
                    if (!Active || !_inBargain) return;
                    // ⚠ 只动讲价掷骰 (0, 99)：讲价流程里的对话选句走的是
                    //   `GetRandomInt(0, lines.Count - 1)`（小范围），绝不能碰 ——
                    //   之前没判范围，把 0~3 之类的小下标也压 20 变成负数，
                    //   直接 IndexOutOfRangeException（玩家报「开门触发越界」「NPC 只默默收/拒」）。
                    if (minInclusive != 0 || maxInclusive != 99) return;
                    __result -= SuccessBonus;
                }
                catch { }
            }
        }

        /// <summary>
        /// 加价/砍价「成功」时的交易声望倍率惩罚：原版 GetBadBargainPenalty（BargainUIManager.cs:1368）
        /// 按幅度返回**正数** 0.5 / 1.5 / 3 / 5，由调用方 ComputeDirectionalMultiplier（:1151-1163）
        /// 先累加、再在 `if (num > 0f) return 0f - num;` 里取负，所以本方法手里拿到的是正数。
        ///
        /// 历史 bug：这段 Postfix 原本写的是 `if (__result >= 0f) return;`（误当成「原版给负数」），
        /// 于是每次都提前退出，减半从未执行过（0.9.674 及更早的版本里倍率一直是原版值）。
        /// 现在改成「只要非 0 就按比例缩放」，正负号都能覆盖：
        ///   · 出售侧抬高售价 +10%/+25%/+50%/+75%：0.5/1.5/3/5 → 0.25/0.75/1.5/2.5，
        ///     面板/结算倍率由 x-0.50/x-1.50/x-3.00/x-5.00 变成 x-0.25/x-0.75/x-1.50/x-2.50；
        ///   · 购买侧压价（要求折扣）走同一个方法，同样减半；
        ///   · 敲诈勒索的 +6（:52 的 BLACKMAIL_TRADE_REP_PENALTY，用在 :1157）是
        ///     ComputeDirectionalMultiplier 里的字面量加法，不经过本方法，因此仍是 x-6.00。
        /// 补的是「结算与 tooltip 预览共用」的方法（RecomputeTradeRepMultiplier 与
        /// ComputePreviewMultipliers 都走 ComputeDirectionalMultiplier），所以两边会一起变。
        /// </summary>
        [HarmonyPatch(typeof(BargainUIManager), "GetBadBargainPenalty")]
        internal static class BadBargainPenaltyPatch
        {
            private static void Postfix(ref float __result)
            {
                if (!Active) return;
                if (__result == 0f) return;
                float before = __result;
                __result *= RepLossFactor;
                // 诊断用：报「加价后声望掉得还是很凶」时对得上账
                DiagSwitch.Log(Plugin.LogTag + " 油嘴滑舌：交易声望倍率惩罚 " + before.ToString("0.##")
                          + " → " + __result.ToString("0.##"));
            }
        }

        /// <summary>
        /// 让利侧的声望倍率增益：「倍率大于 1 的部分加一半」。
        ///
        /// 打的是 `ComputeDirectionalMultiplier`（BargainUIManager.cs:1146，私有实例方法，返回 double）：
        ///   · 它同时服务出售侧与购买侧、也同时服务「恶价」与「让利」两个方向，
        ///     所以必须靠形参判定，只动「让利」那一路：
        ///     threaten / blackmailApplied / badApplied 任一为真就跳过；
        ///     niceOffered 为假（这单没给折扣/没让价）也跳过。
        ///   · 只在结果 > 1.0 时放大，公式 `__result = 1 + (__result - 1) * NiceBoostFactor`；
        ///     结果天然保住了客户端基础倍率差异（基础倍率 3.0 的粮食银行买主：
        ///     原版 x3.65 → 1 + 2.65×1.5 = x4.98，而不是只放大「奖励那一截」的 x3.98）。
        ///   · 基础倍率为 0 的客户（Lou 掮客）让利奖励本来就被原版跳过，结果仍是 0 → 这里也不会动。
        ///
        /// 影响面：面板预览（ComputePreviewMultipliers）与实际结算（RecomputeTradeRepMultiplier）
        /// 走的是同一个方法，两边一起变；每 1000 信用点声望按 `2.5 × 倍率 × 派系系数` 同步抬高。
        ///
        /// 说明：本方法返回的 double 值在恶价路径上是负数、威胁路径上是 0，
        /// 都被上面的形参判定挡掉，不会误伤。
        /// </summary>
        [HarmonyPatch(typeof(BargainUIManager), "ComputeDirectionalMultiplier")]
        internal static class NiceBoostPatch
        {
            private static void Postfix(bool threaten, bool blackmailApplied, bool badApplied,
                                        bool niceOffered, int nicePercent, ref double __result)
            {
                if (!Active) return;
                if (threaten || blackmailApplied || badApplied) return;
                if (!niceOffered) return;
                if (__result <= 1.0) return;
                double before = __result;
                __result = 1.0 + (before - 1.0) * NiceBoostFactor;
                // 诊断用：报「折扣的声望没见涨」时能对上账
                DiagSwitch.Log(Plugin.LogTag + " 油嘴滑舌：让利倍率 " + before.ToString("0.00")
                          + " → " + __result.ToString("0.00") + "（让利档 " + nicePercent + "%）");
            }
        }

        /// <summary>
        /// 让价带来的预算加成也「提高一半」（owner 2026-12-20）。
        /// 原版 `OfferDiscount` 成功后按 `percent × 2%` 给顾客涨预算
        /// （`BargainUIManager.cs:776-780`）。这里只比较这次调用前后的实际预算，
        /// 把增加量的 50% 补回去；`ModBudget` 只做加法，不会重跑 `ApplyBudgetModifier`。
        /// </summary>
        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.OfferDiscount))]
        internal static class DiscountBudgetBoostPatch
        {
            /// <summary>本次 OfferDiscount 的 percent 实参（Prefix 记，Postfix 用）。</summary>
            private static int _lastPercent;

            private static void Prefix(ref int __state, int percent)
            {
                __state = -1;
                _lastPercent = 0;
                try
                {
                    if (!Active) return;
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null || !client.useClientBudget) return;
                    __state = client.GetBudget();
                    _lastPercent = percent;
                }
                catch { __state = -1; }
            }

            private static void Postfix(BargainUIManager __instance, int __state)
            {
                if (!Active || __state < 0) return;
                try
                {
                    var client = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                    if (client == null || !client.useClientBudget) return;

                    // 2026-12-25 owner：「油嘴滑舌涨价居然也加预算」「加预算的效果只对降价时提高的预算的那个提高部分有效」。
                    //   只认一次**正在让价**（OfferDiscount）：percent 是正的折扣幅度；被叫来时若 markupOffered 已置位（涨过价的单）就不加成；
                    //   而且只把「让价按原版公式该涨的那部分」加一半（RNG.MultiplyAndRound(before, percent/100*2)）：
                    //   这次调用里若有与让价无关的预算增长（别的来源），超出部分一律不算。
                    int percent = _lastPercent;
                    if (percent <= 0) return;
                    // 用公开属性 MarkupOffered（BargainUIManager.cs:195），不走 Traverse 反射（会被工坊扫描器判 reflection-external）
                    bool markup = false;
                    try { markup = __instance.MarkupOffered; } catch { }
                    if (markup) return;

                    int after = client.GetBudget();
                    int delta = after - __state;
                    if (delta <= 0) return;

                    int expected = RNG.MultiplyAndRound(__state, (float)percent / 100f * 2f);
                    int basis = expected > 0 ? Math.Min(delta, expected) : delta;
                    if (basis <= 0) return;
                    int extra = Mathf.RoundToInt(basis * 0.5f);
                    if (extra <= 0) return;
                    client.ModBudget(extra);
                    DiagSwitch.Log(Plugin.LogTag + " 油嘴滑舌：让价预算加成 " + __state + " → " + after
                              + "（折扣 " + percent + "% 的原版增长 " + expected + "，取 " + basis
                              + " 的 50%）再 +" + extra + " → " + client.GetBudget());
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 油嘴滑舌：让价预算加成失败 " + e.Message);
                }
            }
        }

        private static void Enter()
        {
            if (Active) _inBargain = true;
        }

        private static void Leave() => _inBargain = false;

        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.OfferMarkup))]
        internal static class MarkupPatch
        {
            private static void Prefix() => Enter();
            private static void Postfix() => Leave();
        }

        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.DemandBuyingDiscount))]
        internal static class BuyingDiscountPatch
        {
            private static void Prefix() => Enter();
            private static void Postfix() => Leave();
        }

        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.Blackmail))]
        internal static class BlackmailPatch
        {
            private static void Prefix() => Enter();
            private static void Postfix() => Leave();
        }

        [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.ThreatenAug))]
        internal static class ThreatenPatch
        {
            private static void Prefix() => Enter();
            private static void Postfix() => Leave();
        }

        /// <summary>讲价期间，扣声望的数值减半（只削弱负数）。</summary>
        /// <remarks>
        /// StoreReputation 里有两个同名方法（实例 ModReputation(double) + 静态
        /// ModReputation(string,int,bool)）。只写名字会让 Harmony 抛
        /// AmbiguousMatchException，导致整个 mod 加载失败 —— 必须带上参数类型。
        /// </remarks>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputation),
            new[] { typeof(string), typeof(int), typeof(bool) })]
        internal static class ModReputationPatch
        {
            private static void Prefix(ref int value)
            {
                if (!Active || !_inBargain || value >= 0) return;
                int softened = Mathf.CeilToInt(value * RepLossFactor);
                if (softened == 0) softened = -1;     // 至少还是掉 1，别变成白嫖
                DiagSwitch.Log(Plugin.LogTag + " 油嘴滑舌：讲价声望损失 " + value + " → " + softened);
                value = softened;
            }
        }
    }
}
