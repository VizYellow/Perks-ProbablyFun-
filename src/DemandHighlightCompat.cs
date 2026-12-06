using System;
using System.Reflection;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「客户需求高亮 / Client Demand Highlight」（工坊 3828938065）的**软兼容**。
    ///
    /// 对方在 `GameItemElement.Validate / UpdateRectTransform / RotCW / RotCCW` 四个方法挂
    /// Postfix，函数体只有一句 `BorderPainter.Evaluate(__instance)`（见反编译
    /// `Extensions/DemandLine/ItemOutlinePatch.cs`）。它的作用域判定要求物品在**店铺库存链**里
    /// 且所在容器是「已打开」的（`BorderPainter.cs:883-895 / :1488`）。
    ///
    /// 我们的种子槽是自建 `GameSlotInventory`，槽内容不会稳定地走到对方那两个时机：
    ///   · `GameSlotInventory.AddItem`（GameSlotInventory.cs:499-536）不调 `item.Validate()`；
    ///   · 窗口 `Validate` 走到 `MachineryPanel.Validate` 后只对
    ///     `MachineryContainer / MachineryWidget` 调 `Refresh`（MachineryContainerUtils.cs:105-111），
    ///     而我们的种子面板内容是 `GridPixelElement`（两者都不是）⇒ 槽和槽里的元素都不会被 Validate；
    ///   · 对方的每 0.25s 全店扫描 `VisitTabPages` 只把面板内容当 `GameInventory` 递归
    ///     （BorderPainter.cs:741-761），`GridPixelElement` 不是 `GameInventory` ⇒ 扫描也到不了种子。
    /// 所以「放进去 / 拿出来 / 换生长阶段」这些我们**确知的时机**主动帮它 Evaluate 一次。
    ///
    /// ⚠ 不做硬依赖：只按字面量反射对方类型（没装就静默跳过），也不碰对方任何字段/节点。
    /// </summary>
    internal static class DemandHighlightCompat
    {
        private static bool _lookedUp;
        private static bool _available;
        private static bool _logged;
        private static MethodInfo _evaluate;
        /// <summary>找一次 `BorderPainter.Evaluate`；找不到就永远跳过（不刷日志）。</summary>
        private static bool Ensure()
        {
            if (_lookedUp) return _available;
            _lookedUp = true;
            try
            {
                // ⚠ 扫描器只放行**字面量**：TypeByName("字面量")、Method("类型:方法", new[]{typeof(...)})。
                //   不要改成传局部 Type 变量 / 数组元素 —— 会被判 reflection-external，整包拒载。
                var type = AccessTools.TypeByName("ClientDemandHighlight.Extensions.DemandLine.BorderPainter");
                if (type != null)
                {
                    // ⚠ 必须用 EvaluateInScope，不能用 Evaluate（反编译 BorderPainter.cs 实测结论）：
                    //   Evaluate -> Run(element, null, inScope:false) -> EvaluateCore 先过两道闸：
                    //     ① if (!inScope && !InShopInventoryChain(parentInventory)) { Remove(element); return; }
                    //     ② if (!inScope && !InsideOpenedContainer(parentInventory)) { Hide(element); return; }
                    //   而 ShopSnapshot.Contains 只认原版那 12 个库存元素（Inv / FrontInv / BackInv /
                    //   BackInvCounter / Showcase / BazarLeft / Hidden / Sold / Trashcan / TrashcanSlot / DocSlot）。
                    //   我们的种子槽是 `new GameSlotInventory()` 自建、挂在自建 `GridPixelElement` 里，
                    //   不在链上也没有父物品可回溯 ⇒ InShopInventoryChain 恒 false ⇒ Evaluate 每次
                    //   Remove(element)，静默跳过（**这就是水培不亮的真根因**）。
                    //   EvaluateInScope 走 Run(inScope:true)，两道闸全跳过。
                    var m = AccessTools.Method("ClientDemandHighlight.Extensions.DemandLine.BorderPainter:EvaluateInScope",
                        new[] { typeof(GameItemElement), AccessTools.TypeByName("StoreClient") });
                    if (m == null)
                    {
                        // 退化：按名字找（重载只有一个时也能命中）
                        m = AccessTools.Method("ClientDemandHighlight.Extensions.DemandLine.BorderPainter:EvaluateInScope");
                    }
                    if (m != null)
                    {
                        _evaluate = m;
                        _available = true;
                    }
                }
            }
            catch (Exception)
            {
                _available = false;
            }

            if (!_logged)
            {
                _logged = true;
                // 只打一次：装了→已挂；没装→未挂。默认诊断关闭时这行是静默的。
                DiagSwitch.Log(Plugin.LogTag + (_available
                    ? " 客户需求高亮：已挂（BorderPainter.Evaluate，槽内容变化后主动刷新）"
                    : " 客户需求高亮：未挂（对方模组不在，跳过）"));
            }
            return _available;
        }

        /// <summary>槽内容变化后主动刷新一次（item 可以是 GameItem / GameItemElement，null 安全）。</summary>
        internal static void Evaluate(GameItem item)
        {
            if (!(item is GameItemElement element)) return;
            if (!Ensure()) return;
            try { _evaluate.Invoke(null, new object[] { element, null }); } catch { }
        }
    }
}
