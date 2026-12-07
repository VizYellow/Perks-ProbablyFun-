using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 王尔德恩惠（`PlayerStore.wildFavor`，界面上显示成「恩惠 / wildFavor」）的**诊断日志**。
    ///
    /// 玩家 2458132993（2026-11-12）：「不知道是不是你mod的原因，怎么做生意都不加王尔德的恩惠。」
    ///
    /// ---------------------------------------------------------------------------------------
    /// 先纠正一下我自己的读法（owner 2026-11-12 指出「系数没那么低」）：
    /// `OnItemTraded` 的 `originalValue` **不是声望增量，而是成交价（信用点）**：
    ///   · 卖货 `PlayerStore.SellItem()` :2737-2759
    ///       `int value = (int)item.GetNegociatedValue();`（原价）
    ///       `num = 预算不足时砍后的实付价`
    ///       `OnItemTraded(clientFaction, value, num, ...)` → favor 用的是 **num = 实付价**
    ///   · 买货 `PlayerStore.OnItemBought()` :2685-2692
    ///       `OnItemTraded(clientFaction, cost, cost, ...)` → **cost = 支付价**
    ///
    /// 所以原版给恩惠是：
    ///   ① `StoreReputation.OnItemTraded()` :216-222
    ///        `wildFavor += round(成交价 × Difficulty.Rules.tradeFavorRate)`
    ///      倍率（`Difficulty.cs`，档位 cozy/normal/hard/challenge）：
    ///        舒适 0.1 → 卖 100 的东西 +10；标准 0.05 → +5；
    ///        **困难 0 / 挑战 0 → 一分不给**（`:326` / `:370`）。
    ///      四舍五入用的 `RNG.MultiplyAndRound` = `Math.Round`，
    ///      所以标准难度成交价 < 10 的单子会 round 成 0。
    ///   ② `StoreReputation.ModReputation(string factionId, int value, bool notify)` :426-429
    ///        **下层区声望 +1 → 恩惠 +40**（owner 2026-11-12 提醒：「恩惠公式不止一个，还有声望增量」——
    ///        对，这条是第二套公式，而且日常就能吃到）。走这条的是**静态 int 版**的调用方：
    ///        · 市场委托完成 `StoreRequest.DispenseReward()` :296（`reputationReward` 一般 5~20 → 恩惠 +200~800）
    ///        · 举报通缉犯「改善派系」`PlayerStore.ApplyReportFactionChange()` :3380
    ///        · 化学 / 水培产品交付 `ChemicalProductHelper.cs:172`、`WaterFeatureHelper.cs:489`（+3 → +120）
    ///        · 悬赏 +15 革命声望（`StoreClientListWanted.cs:349`）
    ///        · 讲价 / 勒索那些都是**负数**（-5 / -7 / -10），不给恩惠
    ///      ⚠ 而 `OnItemTraded` 内部调的是**实例 double 版**（`:253 value/400`），
    ///        所以**单纯卖货不吃这条 ×40** —— 卖货只吃上面的 tradeFavorRate。
    ///        这就是「卖东西不涨、交委托一下子涨一大截」的真正原因。
    ///   ③ `PlayerStore.EndNight()` :1714-1717 —— `WILD_FIXER` / `CRIMINEL_NETWORK` /
    ///        `BUY_REFERAL` / `SELL_REFERAL` / `INSURANCE_SERVICE` 按 `wildServiceFavorRefund` 退恩惠。
    ///   ④ 剧情一次性：`StoreClientListStory.cs:377`（networkIntroFavor 300/200/100/0）、`:452`（+250）。
    ///
    /// 我们自己的模组只做加法（王尔德的人情 +300 一次性、王尔德的线人 +10/天），
    /// 全仓自查过：`wildFavor` 只有这两处 `+=`，没有任何补丁挡 `OnItemTraded`、
    /// 不写 `Difficulty.Rules`、不动 `difficultyId` / `isHardMode`。
    ///
    /// 这条日志的作用：把「这个难度原版就是不给 / 单子太小 round 成 0」和「我们算错了」
    /// 在玩家自己的日志里分开 —— 每次成交一行，直接看得到成交价、倍率、本次增量、当前总额。
    /// </summary>
    internal static class WildFavorDiag
    {
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        internal static class OnItemTradedDiagPatch
        {
            private static void Prefix(string factionId, int originalValue)
            {
                try
                {
                    float rate = 0f;
                    try { if (Difficulty.Rules != null) rate = Difficulty.Rules.tradeFavorRate; } catch { }

                    int price = Math.Abs(originalValue);
                    int gain = 0;
                    if (rate > 0f)
                    {
                        try { gain = RNG.MultiplyAndRound(price, rate); } catch { }
                    }

                    string diff = "?";
                    try { if (Difficulty.Current != null) diff = Difficulty.Current.id; } catch { }

                    string cur = "";
                    try
                    {
                        if (PlayerStore.Instance != null) cur = "，当前恩惠 " + PlayerStore.Instance.wildFavor;
                    }
                    catch { }

                    DiagSwitch.Log(Plugin.LogTag + " 王尔德恩惠：与 " + factionId + " 成交，成交价 " + price
                              + " × 难度倍率 " + rate + "（难度 " + diff + "）→ 恩惠 +" + gain + cur
                              + (rate <= 0f
                                  ? "（困难/挑战 tradeFavorRate=0，做买卖原版不给恩惠；恩惠大头是「下层区声望 +1 → +40」）"
                                  : (gain == 0 ? "（单子太小，round 成 0）" : "")));
                }
                catch { }
            }
        }

        /// <summary>
        /// 第二套公式：**下层区声望正增量 × 40**。
        /// 注意必须带参数类型消歧 —— StoreReputation 里有两个同名 ModReputation
        /// （实例 `(double)` 和静态 `(string,int,bool)`），只写名字会抛 AmbiguousMatchException
        /// 导致整个 mod 加载失败（`油嘴滑舌` 那边踩过，注释见 Silvertongue.cs:112-114）。
        /// </summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputation),
            new[] { typeof(string), typeof(int), typeof(bool) })]
        internal static class ReputationFavorDiagPatch
        {
            private static void Prefix(string factionId, int value)
            {
                try
                {
                    if (value <= 0) return;
                    if (!string.Equals(factionId, "FACTION_LOWER_LEVEL", StringComparison.Ordinal)) return;

                    string cur = "";
                    try
                    {
                        if (PlayerStore.Instance != null) cur = "，当前恩惠 " + PlayerStore.Instance.wildFavor;
                    }
                    catch { }

                    DiagSwitch.Log(Plugin.LogTag + " 王尔德恩惠：下层区声望 +" + value + " → 恩惠 +" + (value * 40)
                              + "（静态 ModReputation 的 ×40 规则；市场委托 / 举报改善 / 产品交付走这条）" + cur);
                }
                catch { }
            }
        }
    }
}
