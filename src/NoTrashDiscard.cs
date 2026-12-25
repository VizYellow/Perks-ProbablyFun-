using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 走私垃圾桶 · 「丢弃」格（owner 2026-12-25 定稿）：
    ///   「这个特性会让垃圾桶多出四列的额外格子，在原本的格子的右侧新建一个四列，
    ///     行数比垃圾桶的行数少两行的框框，里面的东西会按照原版清洁服务的代码丢弃，
    ///     但不触发地下交易，然后这个框直接命名为丢弃。」
    ///   · 原垃圾桶（10×10 的走私暗格）仍然照旧——里面的东西**不**被清洁服务丢，照常被地下交易所检索；
    ///   · 右边的「丢弃」格（4 列 × 原行数−2 = 4×8）才是夜里清洁服务要清的东西；
    ///   · 只有清洁服务勾了（`HandleJanitorial` 走到 `ClearTrash`）才会清；不勾就原样留着。
    ///
    /// 显示做法学 DumpingFeeder：垃圾桶窗口的 child 原本是 10×10 的 grid；
    /// 把它包进 `MachineryStack.Horizontal([MachineryIntake(原 grid), MachineryPanel(丢弃 grid)])`，
    /// `window.child` 仍是原 grid（TrashInv.Live 照旧拿到它）。
    /// 读档后垃圾桶会重建 → `Ensure()` 再包一次（`window.childElement is MachineryContainer` 时接管已有格子）。
    /// </summary>
    internal static class NoTrashDiscard
    {
        internal const string TitleKey = "dsp_no_trash_discard";
        internal const string Role = "trash_discard";
        internal const int Cols = 4;
        internal const int RowsLess = 2;

        private static GameGridInventory _discard;
        private static GameItem _owner;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        internal static GameGridInventory Grid { get { return Resolve(); } }

        /// <summary>在垃圾桶窗口里把「丢弃」格包装/接管出来（幂等）。</summary>
        internal static void Ensure()
        {
            try
            {
                if (!Active) return;
                var entry = EmporiumEntry.Instance;
                if (entry == null || entry.trashcan == null) return;
                var can = entry.trashcan;
                var win = can.contentWindow;
                if (win == null) return;
                var orig = TrashInv.Live(entry) as GameGridInventory;
                if (orig == null) return;

                if (win.childElement is MachineryContainer)
                {
                    // 已经包过（读档还原 / 先前装过）：把引用接回来
                    var grids = GraphUtils.FindAllChildrenType<GameGridInventory>(win);
                    GameGridInventory found = null;
                    if (grids != null)
                    {
                        for (int i = 0; i < grids.Count; i++)
                        {
                            var g = grids[i];
                            if (g == null || ReferenceEquals(g, orig)) continue;
                            found = g;
                            break;
                        }
                    }
                    _discard = found;
                    _owner = can;
                    return;
                }

                win.Detach();
                int h = Math.Max(1, orig.inventoryShape.height - RowsLess);
                var dg = new GameGridInventory(Cols, h);
                try { ContainerHelper.AllowOnlyTaggedItem(dg, "IS_OWNED_TAG"); } catch { }
                var panel = MachineHelper.Panel(Txt.Get(TitleKey), dg, Role);   // 原版面板：内容自动包 MachineryIntake
                var stack = MachineryStack.Horizontal();
                stack.Add(new MachineryIntake(orig));
                stack.Add(panel);
                win.Attach(stack);
                _discard = dg;
                _owner = can;
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：「丢弃」格已建好（" + Cols + "×" + h + "，在垃圾桶原格右侧）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：建「丢弃」格失败 " + e.Message);
            }
        }

        /// <summary>拿当前的「丢弃」格（静态引用没有就现查窗口里非原格的那张）。</summary>
        private static GameGridInventory Resolve()
        {
            try
            {
                if (_discard != null) return _discard;
                var entry = EmporiumEntry.Instance;
                var win = entry != null && entry.trashcan != null ? entry.trashcan.contentWindow : null;
                if (win == null) return null;
                if (!(win.childElement is MachineryContainer)) return null;
                var orig = TrashInv.Live(entry) as GameGridInventory;
                var grids = GraphUtils.FindAllChildrenType<GameGridInventory>(win);
                if (grids == null) return null;
                for (int i = 0; i < grids.Count; i++)
                {
                    var g = grids[i];
                    if (g == null || ReferenceEquals(g, orig)) continue;
                    _discard = g;
                    return _discard;
                }
            }
            catch { }
            return null;
        }

        /// <summary>这件东西是不是在「丢弃」格里（地下交易不能拿它当材料）。</summary>
        internal static bool IsDiscardItem(GameItem item)
        {
            try
            {
                if (item == null) return false;
                var g = Resolve();
                if (g == null) return false;
                var list = GraphUtils.FindAllChildrenType<GameItem>(g);
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                    if (ReferenceEquals(list[i], item)) return true;
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 照抄原版 `PlayerStore.IsKeptInTrash` / `IsNeverCleared` 的保留判据（全部走公开 API，不用反射）：
        ///   · `smuggler_bay_mod`、hacked keycard、圣诞礼物（XMAS_GIFT_TAG）不丢；
        ///   · 父链里有 `smuggler_bay_mod` 的不丢；
        ///   · 子物品里有上述任一的不丢。
        /// </summary>
        private static bool VanillaKept(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (IsNeverCleared(item)) return true;
                if (GraphUtils.FindParentType(item, (GameItem parent) => parent.IsID("smuggler_bay_mod"), (GameItem _) => true) != null)
                    return true;
                var children = GraphUtils.FindAllChildrenType<GameItem>(item);
                if (children != null)
                {
                    for (int i = 0; i < children.Count; i++)
                    {
                        var c = children[i];
                        if (c != null && IsNeverCleared(c)) return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        private static bool IsNeverCleared(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (item.IsID("smuggler_bay_mod")) return true;
                if (HackedKeycardHelper.IsHackedKeycard(item)) return true;
                return XmasHelper.IsGift(item);
            }
            catch { return false; }
        }

        /// <summary>清空「丢弃」格：销毁口径照原版 ClearTrash（跳过危险废料与 IsKeptInTrash）。返回销毁件数。</summary>
        internal static int DiscardAll()
        {
            int n = 0;
            try
            {
                var g = Resolve();
                if (g == null) return 0;
                var list = GraphUtils.FindAllChildrenType<GameItem>(g);
                if (list == null) return 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var it = list[i];
                    if (it == null) continue;
                    try
                    {
                        if (GeneralHelper.IsHazardousWaste(it)) continue;
                        if (VanillaKept(it)) continue;
                    }
                    catch { continue; }
                    try { it.CloseContentWindow(includeChildren: true); it.Destroy(); n++; } catch { }
                }
                if (n > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：清洁服务清掉「丢弃」格 " + n + " 件（原垃圾桶的暗格物品一件不动）");
            }
            catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：清「丢弃」格失败 " + e.Message); }
            return n;
        }
    }
}
