using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 万众一心 / One for Ten Thousand（纪念 2026/11/11 达成 10000 订阅）：**所有派系声望相同且平均变化**。
    ///
    /// 口径：平均 = **总和 ÷ 派系数**。一次本来只给点名派系的 `value`，改成把 `value` 平摊给
    /// 存档里的每一条声望：每家 `value / N`（N = 真实派系数，正常 5，毒品贩子开局 6 含卡特尔）。
    /// 数值用 double：原版 `StoreReputation.amount` 本来就是 double，界面按 `(int)amount` 显示，
    /// 小数不会丢总量；`CheckReputation` 自带 [-200,200] 钳制。
    ///
    /// ⚠ owner 2026-11-14 定稿「**只摊派差额**」—— 不再拦掉原方法：
    ///   ① 原版 `StoreReputation.ModReputation(double)` 照常执行（派系/难度倍率、
    ///      以及势力声望扩展（FRE）挂在它上面的 Prefix/Finalizer 都保持配对）；
    ///   ② 原方法跑完，我们读它**实际改了多少**（`amount` 前后差 = `delta`）；
    ///   ③ 给其余每家补 `value / N`，给被点名那家补 `(value / N) - delta`，
    ///      于是总和仍等于原值，每家最终都落在 `value / N`。
    ///
    /// 为什么改：上一版是 Prefix 直接 `return false` 跳过原方法 —— 副作用是 FRE 的
    /// `ProgressionHooks` 状态机（它靠 `ModReputation` 的 Prefix/Finalizer 配对）没有被 arm，
    /// 于是它挂在 `PlayerStore.SellItem` 上的 per-sale Postfix 抛 NullReferenceException
    /// （玩家 2026-11-14 日志：`NullReferenceException at PlayerStore.SellItem_Patch15
    /// ← NegociationUIManager.SellMultiple`，物品 `wire#171`；表现是「钱到账、货不消失，
    /// 可以无限卖」）。现在原方法照跑，配对完整。
    ///
    /// 顺带简化：恩惠（下层区 +→恩惠 +value×40）由原版静态入口自己做，我们不再手补；
    /// 通知也由原版做；FRE 的 `TradeDepth` 归零那段**删掉**了（它走 `ModReflect` 读别家 mod 的
    /// 静态字段，而 `ModReflect` 只放行「前置依赖」里的 mod —— FRE 不是我们的前置，那段其实一直在
    /// catch 里空转；现在原方法照跑，也不需要它了）。
    ///
    /// 派系数量：反编译 `StoreReputation.InitReputation()` 实际创建 5 条（下层区/上层区/治安部/
    /// 黑市/革命军），毒品贩子开局多一条卡特尔；装了势力声望扩展/雇佣兵等 mod 还会有额外条目。
    /// 这里**直接遍历存档里真实存在的 `PlayerStore.Instance.storeReputations`**，有几个摊几个。
    /// </summary>
    internal static class OneForTenThousand
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkOneForTenThousand);

        /// <summary>
        /// 「酿酒拓展 / Brewing Expansion」（workshop 3829730904，xuxu）新增的派系：**外环区**。
        ///
        /// 它是那套 mod 自己的成长线（`FormalReputation.Id = "BE_FACTION_OUTER_RING"`）：
        ///   · `FormalNiniTradeFaction` 在 `OnItemTraded` 里把泥泥/四十七的交易**改判**成这个派系，
        ///     并开一个 `GainScope`（Remaining = 10）；
        ///   · `FormalNiniRepCap` 在实例 `ModReputation(double)` / `ModReputationRaw(double)` 上挂 Prefix，
        ///     `FormalNiniFinalGainCap` 在 `CheckReputation` 上把这次增量钳到「每次交易最多 10 点」；
        ///   · 它的证书 / 种子供应 / 预算奖励一路延伸到 200 声望。
        ///
        /// 万众一心的口径是**所有派系**同步，所以它也要摊；但直接摊等于把 200 声望的成长线一次喂满。
        /// 折中：**照它自己写明的规则「每次交易最多 +10」给单次摊派封顶**（只钳正向，负向照摊）。
        /// </summary>
        private const string BrewOuterRingFaction = "BE_FACTION_OUTER_RING";

        /// <summary>酿酒拓展明写的上限：与泥泥/四十七交易**每次最多 +10**。我们对它的单次摊派同口径钳制。</summary>
        private const double BrewOuterRingGainCap = 10.0;

        private static bool _loggedBrewCap;

        /// <summary>
        /// 读某条声望当前的数值。`StoreReputation.amount` 是**私有字段**（直译报 CS1061），
        /// 走游戏门面 `ModReflect.Get`（同程序集、扫描器安全）。
        /// </summary>
        private static double AmountOf(StoreReputation rep)
        {
            if (rep == null) return 0.0;
            try { return ModReflect.Get<double>(rep, "amount"); }
            catch { return 0.0; }
        }

        // ---------------------------------------------------------------- 捕获 → 摊派差额

        /// <summary>
        /// **实例**入口 `StoreReputation.ModReputation(double)`。
        ///
        /// 原版所有「改某一家声望」的路径最后都会走到这里：
        ///   · 静态 3 参 `ModReputation(factionId, value, notify)` 内部就是
        ///     `storeReputation.ModReputation(value)`（`StoreReputation.cs:436`）；
        ///   · 交易 `OnItemTraded` 是 `storeReputation.ModReputation(value/400.0)`（`:259`）；
        ///   · 事件 / 剧情里那些 `GetRevFaction().ModReputation(1.0)` 也是它。
        /// 所以**只挂这一处**就覆盖全部入口，也天然不会和静态入口重复摊派。
        /// </summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputation),
            new[] { typeof(double) })]
        internal static class SpreadInstanceReputationPatch
        {
            internal sealed class SpreadState
            {
                internal string FactionId;
                internal double Value;
                internal double Before;
                internal bool Valid;
            }

            private static void Prefix(StoreReputation __instance, double modValue, out SpreadState __state)
            {
                __state = null;
                try
                {
                    if (!Active || __instance == null || modValue == 0.0) return;
                    string factionId = null;
                    try { factionId = __instance.factionId; } catch { }
                    if (string.IsNullOrEmpty(factionId)) return;

                    var store = PlayerStore.Instance;
                    if (store == null || store.storeReputations == null || store.storeReputations.Count == 0) return;

                    __state = new SpreadState
                    {
                        FactionId = factionId,
                        Value = modValue,
                        Before = AmountOf(__instance),
                        Valid = true,
                    };
                }
                catch (Exception e)
                {
                    __state = null;
                    Debug.LogWarning(Plugin.LogTag + " 万众一心：捕获原值失败，本次不摊派 " + e.Message);
                }
            }

            private static void Postfix(StoreReputation __instance, SpreadState __state)
            {
                if (__state == null || !__state.Valid || __instance == null) return;
                try { ApplySpread(__state, __instance); }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 万众一心：摊派差额失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 把这一家已经生效的声望变化**摊平**：其余每家 `value / N`，被点名那家补差额
        /// `(value / N) - delta`，总和保持等于原值。
        /// </summary>
        private static void ApplySpread(SpreadInstanceReputationPatch.SpreadState st, StoreReputation named)
        {
            var store = PlayerStore.Instance;
            if (store == null || store.storeReputations == null || store.storeReputations.Count == 0) return;

            int n = 0;
            foreach (var rep in store.storeReputations)
                if (rep != null && !string.IsNullOrEmpty(rep.factionId)) n++;
            if (n == 0) return;

            double each = st.Value / (double)n;
            double delta = 0.0;
            delta = AmountOf(named) - st.Before;

            int applied = 0;
            string names = "";

            foreach (var rep in store.storeReputations)
            {
                if (rep == null || string.IsNullOrEmpty(rep.factionId)) continue;

                double amount = each;
                if (rep.factionId == BrewOuterRingFaction && amount > BrewOuterRingGainCap)
                {
                    // 酿酒拓展明写「每次交易最多 +10」：我们对它的单次摊派也按这个上限钳（只钳正向）
                    amount = BrewOuterRingGainCap;
                    if (!_loggedBrewCap)
                    {
                        _loggedBrewCap = true;
                        DiagSwitch.Log(Plugin.LogTag + " 万众一心：检测到「酿酒拓展」的外环区声望 → 单次摊派"
                                  + "按它自己的规则钳到 +" + BrewOuterRingGainCap + " 以内（它的 200 门槛奖励照旧）");
                    }
                }

                // 被点名那家：原版已经给它加了 delta，只要补到「摊派份额」为止
                if (ReferenceEquals(rep, named)) amount -= delta;
                if (amount == 0.0) continue;

                try
                {
                    rep.ModReputationRaw(amount);   // 实例方法（double）：amount += each; CheckReputation()
                    applied++;
                    names += (names.Length > 0 ? "、" : "") + rep.factionId.Replace("FACTION_", "");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 万众一心：改 " + rep.factionId + " 失败 " + e.Message);
                }
            }

            try
            {
                if (DiagSwitch.Enabled)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 万众一心：一次声望变化 " + st.FactionId + " " + st.Value
                              + "（原版实际改 " + delta + "）→ 派系数 " + n + "，每家补到 " + each
                              + "（总和不变，" + names + "）");
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- 成交流程兜底

        /// <summary>
        /// 交易事务兜底（玩家 2026-11-13 报告：万众一心 × FactionReputationExpansion 1.5.6 时
        /// `StoreReputation.OnItemTraded_Patch7` 抛 NullReferenceException，异常冲出
        /// `PlayerStore.OnItemBought`（`_dump\g1014_PlayerStore.cs:2765` 调 OnItemTraded、
        /// `:2778` 才 `SetItemOwned`），于是「钱扣了、物品拿不到 IS_OWNED_TAG」）。
        ///
        /// 根因在 0.9.508 已经改掉：老版本用 Prefix `return false` 跳过原版 `ModReputation`，
        /// 把 FRE 镜像状态机的 arm 顺序打乱；现在 Prefix 只记状态、**原方法照跑**，配对完整。
        /// 但**别的 mod 在 OnItemTraded 上自己的补丁**仍可能抛异常（FRE 的 TradeSource 带 Finalizer
        /// 会把异常重抛并重置栈）。这里再补一道保险：在 `OnItemTraded` 上挂一个**最后执行**的
        /// Finalizer，异常照记日志（不静默），然后吞掉 —— 让调用方继续跑到 `SetItemOwned`。
        /// 代价最多是这一笔的声望/统计没算，不能是物品归属丢失。
        /// </summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        [HarmonyPriority(Priority.Last)]
        internal static class TradeReputationGuardPatch
        {
            private static int _logged;

            private static Exception Finalizer(Exception __exception, string factionId, bool isPlayerSold)
            {
                if (__exception == null) return null;
                try
                {
                    if (_logged < 10)
                    {
                        _logged++;
                        Debug.LogError(Plugin.LogTag + " 交易兜底：StoreReputation.OnItemTraded 抛异常（派系="
                                       + (factionId ?? "?") + " 玩家卖出=" + isPlayerSold
                                       + "）→ 已吞掉，保证物品归属照常设置。异常："
                                       + __exception.GetType().Name + ": " + __exception.Message
                                       + "\n" + __exception.StackTrace);
                    }
                }
                catch { }
                return null;   // 吞掉，不让异常冲出 OnItemBought / SellItem
            }
        }
    }
}
