using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 烟草税（0，中性，owner 0.9.153 定稿口径）：
    /// 香烟获得 50% 零售加价，但玩家「只能获得这一部分额外加价的 20%」——
    /// 也就是加价部分里 80% 是烟草税，进不了你腰包（净收 = 1 + 50%×20% = 原价的 1.10 倍）。
    ///
    /// 原版口径（反编译核实）：
    ///   · 香烟 = `CIGARETTE_TAG` 标签（ConstHelper.cs:31 / AmenitiesItemDirectory.cs:101）；
    ///   · 卖货给顾客的唯一入口 `PlayerStore.SellItem(item)`（PlayerStore.cs:2725）：
    ///       报价 = `item.GetNegociatedValue()`（:2738）→ 预算夹取（:2744）→
    ///       `storeClient.OnItemBought(item, 实付额)`（:2754）→ `playerCash += 实付额`（:2756）；
    ///   · 价格本体在 `GameItem.GetNegociatedValue()`（GameItem.cs:1740），
    ///     界面「预估价值」走 `GameItem.GetCurrentValue(...)`（GameItem.cs:1771），
    ///     两者都经 `AccumulateFeatureStages` 汇出 → 想"成交价和界面一起变"，就得两边都改，
    ///     或者挂一个 Market 阶段的 ItemFeature。这里用最小改动：两个取值方法各乘 1.5（互不嵌套，不会双乘）；
    ///   · 抽税只能挂 `StoreClient.OnItemBought(GameItem, int)`（StoreClient.cs:916，全工程唯一调用点
    ///     PlayerStore.cs:2754，第二个参数就是实付额）。不要 Prefix 改 cost：那会连带顾客预算回补、
    ///     `RunStats.totalSales` 一起错账。
    ///
    /// 口径：税基 = 「这一笔的加价部分」= 成交额 × 50/150；对它抽 90%。
    /// 所以玩家净收 = 成交额 − 0.3 × 成交额 = 0.7 × 成交额 = 原价的 1.05 倍。
    /// </summary>
    internal static class TobaccoTax
    {
        /// <summary>烟草税税率（%）：对**加价部分**抽 80%，玩家拿加价的 20%（owner 表述）。</summary>
        internal const int TaxPercent = 80;

        /// <summary>零售加价（%）。</summary>
        internal const int MarkUpPercent = 50;

        /// <summary>false = 只对「加价的那一部分」抽税（owner 定稿口径）。</summary>
        internal const bool TaxOnFullPrice = false;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTobaccoTax);

        /// <summary>
        /// 只在「玩家把香烟卖给顾客」时加价。`GetNegociatedValue()` 本身没有方向，
        /// `PlayerStore.BuyItem` 也用它算**玩家买入价** —— 无条件 ×1.5 会让玩家收烟时反而多付 50%。
        /// 由 `SellItem` 的 Prefix/Postfix 置位（同一个线程内同步调用）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]

        private static bool IsCigarette(GameItem item)
        {
            if (item == null) return false;
            try
            {
                return item.IsTag("CIGARETTE_TAG") && GeneralHelper.IsItemOwned(item);
            }
            catch { return false; }
        }

        private static long MarkedUp(long value)
        {
            if (value <= 0) return value;
            return (long)Math.Round(value * (100 + MarkUpPercent) / 100.0);
        }

        // ---------------------------------------------------------------- 加价：成交价
        //
        // ⚠⚠ 2026-12-07 玩家（工坊）报「烟草税 + 《Probably Smokers》价格无限重叠、涨到几千万」：
        //   根因不是对方 mod，是我们这两个 Postfix **没有嵌套保护**。
        //   反编译核实（GameItem.cs:1890-1901）：
        //     `GetCurrentChildValue(...)` 对**每个子物品**调 `item.GetCurrentValue(withChild:false, …)`；
        //     `GetNegociatedValue` → `GetItemMiscValue(withChild:true)` → `GetCurrentChildValue`。
        //   而《Probably Smokers》的香烟**包括整条 `carton_*` 容器**都带 `CIGARETTE_TAG`
        //   （其 Items.cs:781 `Tag(gameItem,"CIGARETTE_TAG")` 对 IsCarton 也打），
        //   于是「整条 → 每包 → 每支」每一层都被我们 ×1.5 ⇒ 指数级放大。
        //   原版没有条装所以从没触发过；那个 mod 只是**触发器**。
        //
        //   修法：用重入深度守卫，**只在最外层加一次**（无论嵌套多少层）。
        //   `__currentItemDepth` 是两条链共用的同一把计数（GetNegociatedValue 内部也会
        //   递归进 GetCurrentValue，两把独立计数会漏掉跨方法的嵌套）。
        private static int _priceDepth;

        /// <summary>进入一次价格计算（两条补丁共用同一把深度计数）。</summary>
        private static void EnterPrice()
        {
            _priceDepth++;
        }

        /// <summary>
        /// 这次是不是**最外层**的那次调用。
        /// ⚠ 只读不写：递减统一由 Finalizer 做（Harmony 里 Postfix 在原方法抛异常时不会跑，
        ///   若在 Postfix 里递减，异常路径会永久泄漏计数 ⇒ 之后再也不加价）。
        /// </summary>
        private static bool IsTopLevelPrice()
        {
            return _priceDepth == 1;
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        internal static class NegotiatedValuePatch
        {
            private static void Prefix() { EnterPrice(); }

            private static void Postfix(GameItem __instance, ref long __result)
            {
                try
                {
                    // 只有最顶层的这一次加价：内部递归（子物品）那几层 _priceDepth > 1，直接跳过
                    if (!IsTopLevelPrice()) return;
 // 2026-11-25: the trade window prices the item before SellItem runs, so the
 // _selling gate made the quote stay at the base price. Direction is already
 // guaranteed by IsCigarette (owned by the player), so drop the gate.
                    if (!IsCigarette(__instance)) return;    // 先做便宜的判定，再问特质开关
                    if (!Active) return;
                    __result = MarkedUp(__result);
                }
                catch { }
            }

            /// <summary>配对退栈（正常路径与异常路径都会跑）。</summary>
            private static void Finalizer()
            {
                if (_priceDepth > 0) _priceDepth--;
            }
        }

        // ---------------------------------------------------------------- 加价：界面「预估价值」
        // 目标：public long GetCurrentValue(bool useRetailMarkup=false, bool withChild=true,
        //                                  bool includeEvents=true, bool forceMarkup=false, long extraMarketMod=0)
        // 只有一个定义（参数全带默认值），所以 nameof 不会歧义。
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        internal static class CurrentValuePatch
        {
            private static void Prefix() { EnterPrice(); }

            private static void Postfix(GameItem __instance, ref long __result)
            {
                try
                {
                    if (!IsTopLevelPrice()) return;   // 嵌套层：不加价（见 _priceDepth 注释）
                    if (!IsCigarette(__instance)) return;
                    if (!Active) return;
                    __result = MarkedUp(__result);
                }
                catch { }
            }

            /// <summary>配对退栈（同上）。</summary>
            private static void Finalizer()
            {
                if (_priceDepth > 0) _priceDepth--;
            }
        }

        // ---------------------------------------------------------------- 抽税：成交那一刻
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.OnItemBought))]
        internal static class TaxPatch
        {
            private static void Postfix(GameItem item, int cost)
            {
                if (!IsCigarette(item)) return;
                if (!Active) return;
                try
                {
                    int taxable = TaxOnFullPrice
                        ? cost
                        : Mathf.RoundToInt(cost * MarkUpPercent / (100f + MarkUpPercent));
                    int tax = Mathf.RoundToInt(taxable * TaxPercent / 100f);
                    if (tax <= 0) return;

                    PlayerStore.Instance.ModCash(-tax, false);
                    DiagSwitch.Log(Plugin.LogTag + " 烟草税：香烟成交 " + cost + "，上缴烟草税 " + tax
                              + "，实收 " + (cost - tax));
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 烟草税：抽税失败 " + e.Message);
                }
            }
        }
    }
}