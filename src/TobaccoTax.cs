using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 烟草税（0，中性，清单 L189-190，2026-12-20 最终权威）：
    /// 香烟获得 50% 零售加价，但每售出一包香烟固定扣 20 信用点（烟草税）。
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
    /// 口径：按**成交的香烟包数**固定计税，每包 20 信用点；不再按加价比例抽税。
    /// </summary>
    internal static class TobaccoTax
    {
        /// <summary>每售出一包香烟固定扣除的烟草税（清单 L190）。</summary>
        internal const int TaxPerPack = 20;

        /// <summary>零售加价（%）。</summary>
        internal const int MarkUpPercent = 50;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTobaccoTax);

        /// <summary>
        /// 只在「玩家把香烟卖给顾客」时加价。`GetNegociatedValue()` 本身没有方向，
        /// `PlayerStore.BuyItem` 也用它算**玩家买入价** —— 无条件 ×1.5 会让玩家收烟时反而多付 50%。
        ///
        /// ⚠ 2026-12-07：这里原先是 `[HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]`
        ///   跟在这个方法**上面**的悬空特性（SellItem 的补丁早就删了，剩下这个空特性挂在一个普通方法上，
        ///   既无意义又容易在以后被人误读成「SellItem 有补丁」）。已删除。
        /// </summary>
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

        // ---------------------------------------------------------------- 回喂守卫（幂等）
        //
        // ⚠⚠ 2026-12-07 玩家二次反馈「烟草税还在不停上涨」：
        //   实测售价 = 45 × 1.5ⁿ，n 每秒约 +8（两帧截图 45×1.5^44 与 45×1.5^60），
        //   去掉特质就恢复正常 ⇒ 是我们的 ×1.5 被反复应用在**同一件物品**上。
        //   深度守卫只能挡住「同一帧内的嵌套调用」；挡不住下面这种：
        //     调用方把我们加价后的结果**又当成基数**再问一次价格
        //     （估价单/价格 UI 反复刷新并缓存上次结果、或条装 mod 把整条价回填给每包）。
        //   ⇒ 加一层「按物品记住上一次输出」的幂等守卫：某次调用的**输入**正好等于
        //     我们上一次给这件物品的**输出**时，说明它已经是加价后的值，直接放行不再乘。
        //     正常重复查询（输入仍是原价 45）不受影响，每次都会正确地乘一次。
        /// <summary>每件物品的**原始基数**（第一次加价前看到的原版价格）。</summary>
        private sealed class BaseBox
        {
            internal long Base;
            internal bool Has;
            /// <summary>2026-12-23：我们上一次给这件物品的**输出**（加税后）。用来区分「调用方把我们的输出又喂回来」与「真实的新基数」。</summary>
            internal long LastMarked;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameItem, BaseBox>
            _baseNeg = new System.Runtime.CompilerServices.ConditionalWeakTable<GameItem, BaseBox>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameItem, BaseBox>
            _baseCur = new System.Runtime.CompilerServices.ConditionalWeakTable<GameItem, BaseBox>();

        /// <summary>
        /// 取这件物品的原始基数：第一次见到时记下来，之后一直沿用。
        /// ⚠ 这是「烟草税还在指数上涨」的根治点（玩家 2026-12-08：45×1.5ⁿ，n 每秒 +8）：
        ///   以前的写法是 `__result = MarkedUp(__result)`，而调用方会把上一次的**结果**
        ///   当成新基数再问一次 ⇒ 45 → 67 → 100 → 151 …。深度守卫只挡同帧嵌套，
        ///   「按上次输出」的回喂守卫也挡不住「调用方缓存/回填后带新基数重算」。
        ///   现在改成：每件物品只记一次原始基数，之后恒等于 `原始基数 × 1.5`，
        ///   问多少次都不会再变（真幂等）。
        /// </summary>
        private static long ApplyTax(
            System.Runtime.CompilerServices.ConditionalWeakTable<GameItem, BaseBox> table,
            GameItem item, long incoming)
        {
            // 2026-12-23（玩家「关注猫Arc V谢谢喵」：自制卷烟不吃市场和议价、价格完全不会变化）：
            //   旧实现把「第一次见到的价格」永久当基数，之后任何市场事件/议价带来的真实变化都被忽略。
            //   现在区分两种 incoming：
            //     · incoming == 上一次的**输出**（LastMarked）⇒ 调用方把我们的加税结果回喂 ⇒ 原样返回，绝不叠乘；
            //     · incoming 是别的值 ⇒ 原版价格真的变了（市场事件、议价折扣、条件暴露、拆改价）⇒ 更新基数并重新加税。
            if (item == null || incoming <= 0) return incoming;
            try
            {
                BaseBox box;
                if (table.TryGetValue(item, out box) && box != null && box.Has)
                {
                    if (incoming == box.LastMarked) return box.LastMarked;   // 回喂：已经是加过税的值
                    box.Base = incoming;                                      // 真实的新基数
                    box.LastMarked = MarkedUp(incoming);
                    return box.LastMarked;
                }
                if (box == null) { box = new BaseBox(); table.Add(item, box); }
                box.Base = incoming;
                box.LastMarked = MarkedUp(incoming);
                box.Has = true;
                return box.LastMarked;
            }
            catch { return incoming; }
        }

        /// <summary>
        /// 失控保护：加价后的值超过这个数就不再乘（正常香烟单价是几十~几百，
        /// 一旦跑到千万级必然是有回喂环路，宁可停在当前值也不要继续放大）。
        /// </summary>
        private const long RunawayCap = 10_000_000L;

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
                    if (__result >= RunawayCap) return;                          // 失控保护
                    __result = ApplyTax(_baseNeg, __instance, __result);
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
                    if (__result >= RunawayCap) return;                          // 失控保护
                    __result = ApplyTax(_baseCur, __instance, __result);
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
                if (!Active) return;
                try
                {
                    // ⚠ 2026-12-21 复查 F-03：超预算「多件出售」会把单价截到 0，原版仍逐件调
                    //   OnItemBought(item, cost)。新税 fixed 20/包 不能对 cost<=0 还扣钱（旧的比例税这里税=0）；
                    //   且税最多扣掉这笔实收，避免便宜烟把 playerCash 扣成负数。
                    if (cost <= 0) return;
                    int packs = CountCigarettePacks(item);
                    if (packs <= 0) return;
                    int tax = TaxPerPack * packs;
                    if (tax > cost) tax = cost;
                    if (tax <= 0) return;

                    PlayerStore.Instance.ModCash(-tax, false);
                    DiagSwitch.Log(Plugin.LogTag + " 烟草税：香烟成交 " + cost + "（" + packs
                              + " 包），上缴烟草税 " + tax + "（" + TaxPerPack + "/包），实收 " + (cost - tax));
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 烟草税：抽税失败 " + e.Message);
                }
            }

            /// <summary>
            /// 本次成交的香烟**包数**：原版一包烟就是一个带 CIGARETTE_TAG 的物品；
            /// 第三方整条装（carton，自身与里面的包都带 CIGARETTE_TAG）按里面实际包数计，每包 20。
            /// 找不到子包时按 1 包计。
            /// </summary>
            private static int CountCigarettePacks(GameItem item)
            {
                try
                {
                    if (!IsCigarette(item)) return 0;
                    int packs = 0;
                    var children = item.FindAllChildItems();
                    if (children != null)
                    {
                        for (int i = 0; i < children.Count; i++)
                        {
                            var child = children[i];
                            if (child == null) continue;
                            try
                            {
                                // 2026-12-21 复查 F-04：锁后（ITEM_BEHIND_LOCK_TAG）包不计入售价/售出检查，也不计税。
                                if (child.IsTag("CIGARETTE_TAG") && !child.IsTag("ITEM_BEHIND_LOCK_TAG")) packs++;
                            }
                            catch { }
                        }
                    }
                    return packs > 0 ? packs : 1;
                }
                catch { return IsCigarette(item) ? 1 : 0; }
            }
        }
    }
}
