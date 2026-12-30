using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 走私垃圾桶 · 「丢弃」格（owner 2026-12-25 定稿）：
    ///   「这个特性会让垃圾桶多出四列的额外格子，在原本的格子的右侧新建一个四列，
    ///     行数比垃圾桶的行数少两行的框框，里面的东西会按照原版清洁服务的代码丢弃，
    ///     但不触发地下交易，然后这个框直接命名为丢弃。」
    ///   · 原垃圾桶（10×10 的走私暗格）仍然照旧——里面的东西**不**被清洁服务丢，照常被地下交易所检索；
    ///   · 右边的「丢弃&交易」格（2026-12-28 owner：5 列 → 6 列；固定 6 列 × max(1, 原行数−2)，不再按需加高/加宽）才是夜里清洁服务要清的东西；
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
        // 2026-12-29 owner：「边栏改为放到下侧。和走私垃圾桶本体的宽度一样宽，也就是会随着垃圾桶升级而变宽，然后行数是6行。」
        //   下方「丢弃&交易」格：列数 = 主桶格当前列数（10 默认 / 17 垃圾桶扩容后），行数固定 6。
        internal const int DiscardRows = 6;
        // 2026-12-28 玩家「消防酸」反馈：「走私垃圾桶」的交易区域太小了，交易项目多了换出来的物品会直接卡掉。
        //   · 0.9.1024 owner 定稿：「不要让这玩意加高加宽，别搞。再多加一列。」——
        //     右侧格固定 6 列 ×（主格行数−2），**不再**按需加高/加宽，也不读写旧的扩容 ModData 键；
        //   · 绝不销毁：右格放不下就依次溢出到玩家主物品栏 / 左主暗格，都满才留在 itemsBuffer 下晚重试。
        //   · 老存档（0.9.1023 曾按需扩过 / 5 列）的右格：只补宽到 6 列、行数按公式回正（只此一次缩回，
        //     里面的物品会随 SetShape 重排落位；放不下的由 TransferBuffer 交付时的溢出兜底接住）。
        internal const string FixedRowsKey = "dsp_no_trash_discard_fixed_v1";

        private static GameGridInventory _discard;
        private static GameItem _owner;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        internal static GameGridInventory Grid { get { return Resolve(); } }

        /// <summary>
        /// 按**面板角色**找「丢弃」格（唯一、不依赖实例相等）。
        ///
        /// ⚠ 2026-12-25 玩家反馈「夜间清洁还是会把主垃圾桶清掉、地下交易还是会吃右边的丢弃格」：
        ///   旧实现用 `ReferenceEquals(g, TrashInv.Live(entry))` 来排除「原格」——一旦 `Live`
        ///   因为任何原因给回的是**缓存里的旧实例**（读档/重建后 `entry.trashcanInvElement`
        ///   是上一局的旧 grid），这个排除就失效，`_discard` 会**误指到主垃圾桶**：
        ///   清洁清主桶、交易却放行丢弃格，两个症状完全对上。现在先按角色找（我们建面板时
        ///   写了 `role = "trash_discard"`），只有找不到才退回旧的「排除原格」兜底。
        /// </summary>
        private static GameGridInventory FindByRole(PixelElement root)
        {
            try
            {
                if (root == null) return null;
                if (root is MachineryPanel panel)
                {
                    if (panel.role == Role)
                    {
                        var storages = MachineryContainerUtils.Collect(panel.content);
                        if (storages != null)
                        {
                            for (int i = 0; i < storages.Count; i++)
                            {
                                var g = storages[i] as GameGridInventory;
                                if (g != null) return g;
                            }
                        }
                    }
                    return null;
                }
                if (root is MachineryStack stack)
                {
                    var els = stack.elements;
                    if (els != null)
                    {
                        for (int i = 0; i < els.Count; i++)
                        {
                            var g = FindByRole(els[i]);
                            if (g != null) return g;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>主垃圾桶格（暴露给 Delete 键处理做目标兜底）。</summary>
        internal static GameGridInventory MainGridSafe() { return MainGrid(); }

        /// <summary>主垃圾桶格（原 10×10 暗格）——任何「清空」都不允许动它。</summary>
        private static GameGridInventory MainGrid()
        {
            try { return TrashInv.Live(EmporiumEntry.Instance) as GameGridInventory; }
            catch { return null; }
        }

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
                    // 已经包过（读档还原 / 先前装过）：先按角色找，找不到才退回「排除原格」
                    GameGridInventory found = FindByRole(win.childElement);
                    if (found == null)
                    {
                        var grids = GraphUtils.FindAllChildrenType<GameGridInventory>(win);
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
                    }
                    // 2026-12-29：旧档是 Horizontal 侧边栏 → 迁成 Vertical 下方栏（保留原格与丢弃格实例，物品不动）。
                    var root = win.childElement as MachineryStack;
                    if (root != null && !root.vertical)
                    {
                        try
                        {
                            var oldEls = new List<PixelElement>(root.elements);
                            win.Detach();
                            var vstack = MachineryStack.Vertical();
                            for (int i = 0; i < oldEls.Count; i++)
                            {
                                var el = oldEls[i];
                                if (el == null) continue;
                                try { root.Detach(el); } catch { }
                                vstack.Add(el);
                            }
                            win.Attach(vstack);
                            DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：「丢弃&交易」栏已从右侧迁移到垃圾桶本体下方");
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：迁移下方栏失败 " + e.Message); }
                    }
                    if (found != null && found.inventoryShape != null && orig.inventoryShape != null)
                    {
                        // 尺寸：列 = 主桶格当前列数（随 TRASHCAN_UPGRADE 10→17 变宽），行 = 固定 6 行。
                        int wantW = Math.Max(1, orig.inventoryShape.width);
                        int wantH = DiscardRows;
                        int oldH0 = found.inventoryShape.height;
                        int oldW0 = found.inventoryShape.width;
                        if (oldH0 != wantH || oldW0 != wantW)
                        {
                            try
                            {
                                found.SetShape(wantW, wantH);
                                // 同原版 UpgradeFixtureGrid 的做法：SetShape 后要让父级面板 / 窗口重新排版。
                                try { win.Validate(); }
                                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：调整「丢弃」格后窗口重新排版失败 " + e.Message); }
                                // 缩小时可能把物品落在新形状之外：挪去玩家主物品栏/主暗格（不销毁）。
                                ReflowOutOfBounds(found, wantW, wantH, orig, win);
                                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：「丢弃&交易」格从 " + oldW0 + "×" + oldH0
                                          + " 改为 " + wantW + "×" + wantH + "（下方，与主桶同宽，固定 " + DiscardRows + " 行）");
                            }
                            catch (Exception e)
                            {
                                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：调整「丢弃」格尺寸失败 " + e.Message);
                            }
                        }
                    }
                    _discard = found;
                    _owner = can;
                    RestoreMovedAfterLoad();
                    return;
                }

                win.Detach();
                int w0 = Math.Max(1, orig.inventoryShape.width);
                int h0 = DiscardRows;
                var dg = new GameGridInventory(w0, h0);
                try { ContainerHelper.AllowOnlyTaggedItem(dg, "IS_OWNED_TAG"); } catch { }
                var panel = MachineHelper.Panel(Txt.Get(TitleKey), dg, Role);   // 原版面板：内容自动包 MachineryIntake
                var stack = MachineryStack.Vertical();                           // 2026-12-29 owner：栏放到垃圾桶本体下方
                stack.Add(new MachineryIntake(orig));
                stack.Add(panel);
                win.Attach(stack);
                _discard = dg;
                _owner = can;
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：「丢弃」格已建好（" + w0 + "×" + h0 + "，在垃圾桶原格下方，与主桶同宽）");
                RestoreMovedAfterLoad();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：建「丢弃」格失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 2026-12-30 原版设置「将报纸送入垃圾桶」× 走私垃圾桶
        // 反馈：设置开启后晨报被放进「暗格部分」（主桶 10×10 走私暗格），而不是下方「丢弃&交易」栏。
        // 根因：原版 `StoreShutterButton.OnShutterDoorOpenMorning` 取 `trashcan.contentWindow.child as GameInventory`；
        //   PixelWindow.child = ChildStorage()[0]，而我们的 MachineryStack 第一个元素是 MachineryIntake(原主格)，
        //   所以拿到的是主暗格（还会被 IsKeptInTrash 永久保留、夜间清洁不清理）。
        // 修：仅当 [走私垃圾桶生效] 且 [原版 NewspapersToTrash 设置开启] 且 [原本有晨报] 时：
        //   Prefix 临时把 isNewspaperUnlocked 置 false 让原版报纸块跳过（升华在 Finalizer/Postfix 还原），
        //   Postfix（Priority.High，先于报亭盖章 Postfix）把清晨这一份报纸送进丢弃格；放不下才照原版兜底走去柜台。
        //   没有开该设置时完全不干预（原版报纸照常去柜台）。`Grid` 未就绪时先 Ensure()。
        //
        // 2026-12-30 补：选了「报纸指南」（PerkNewspaperRecipe）时不改道 —— 报纸是助熔剂/酵母/食物，
        //   不能丢进夜间会被清掉的「丢弃」格。此时完全不拦原版：原版取 trashcan.contentWindow.child，
        //   在走私垃圾桶窗口里它就是主暗格（MachineryStack 的 MachineryIntake，IsKeptInTrash 夜间保留），
        //   所以晨报照用户要求留在暗格，不进丢弃区。
        [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnShutterDoorOpenMorning))]
        internal static class MorningNewspaperToDiscardPatch
        {
            private static void Prefix(ref int __state)
            {
                __state = 0;
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    var entry = EmporiumEntry.Instance;
                    if (store == null || entry == null || entry.trashcan == null) return;
                    if (!store.isNewspaperUnlocked || StartingPerk.IsUnsubscribed()) return;
                    if (!EmporiumOption.NewspaperToTrash) return;
                    // 报纸指南：报纸有用（助熔剂/酵母/食物），不要按设置丢进会被清洁的丢弃格；
                    // 直接放行原版，让晨报照旧进走私桶主暗格（夜间保留）。
                    if (StartingOptions.Has(StartingOptions.PerkNewspaperRecipe)) return;
                    var dg = Grid;
                    if (dg == null) { try { Ensure(); } catch { } dg = Grid; }
                    if (dg == null) return;                      // 丢弃格没准备好：不拦原版
                    store.isNewspaperUnlocked = false;            // 让原版报纸块本轮跳过
                    __state = 1;
                }
                catch { __state = 0; }
            }

            [HarmonyPriority(Priority.High)]
            private static void Postfix(int __state)
            {
                if (__state != 1) return;
                try { if (PlayerStore.Instance != null) PlayerStore.Instance.isNewspaperUnlocked = true; } catch { }
                DeliverNewspaperToDiscard();
            }

            private static void Finalizer(int __state)
            {
                if (__state != 1) return;
                try { if (PlayerStore.Instance != null) PlayerStore.Instance.isNewspaperUnlocked = true; } catch { }
            }
        }

        /// <summary>把清晨这一份报纸放进下方「丢弃&交易」格；放不下（或丢弃格意外消失）才照原版兜底放柜台。</summary>
        private static void DeliverNewspaperToDiscard()
        {
            try
            {
                var dg = Grid;
                if (dg == null) { try { Ensure(); } catch { } dg = Grid; }
                GameItem paper = null;
                try { paper = DirectoryMaster.Item("newspaper"); } catch { }
                if (paper != null && dg != null)
                {
                    try { GeneralHelper.SetItemOwned(paper, true); } catch { }
                    // ⚠ `GraphUtils.TryAcceptAll` 返回的是「**没放进去的剩余数量**」：0 = 全部放好、>0 = 放不下。
                    // 2026-12-30 玩家反馈：走私垃圾桶 + 原版「将报纸送入垃圾桶」会生成**两份**报纸。
                    // 根因就是这里把返回值当成「放进去了几件」：真正放好（0）反而掉进兜底分支，又给柜台造了第二份。
                    int leftover = -1;
                    try { leftover = GraphUtils.TryAcceptAll(dg, paper); } catch { leftover = -1; }
                    if (leftover == 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：晨报按原版设置送入下方「丢弃&交易」格（不再进主暗格）");
                        return;
                    }
                    try { GraphUtils.DestroyIfUnplaced(paper); } catch { }
                }
                // 丢弃格已满/不可用：照原版兜底放柜台（原版报道是 owned 放柜台）
                try { PlayerStore.Instance?.AddDirectSellingItemToTable("newspaper", isOwend: true); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：晨报送入丢弃格失败 " + e.Message);
            }
        }

        /// <summary>拿当前的「丢弃」格（静态引用没有就现查窗口里非原格的那张）。</summary>
        private static GameGridInventory Resolve()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var win = entry != null && entry.trashcan != null ? entry.trashcan.contentWindow : null;
                if (win == null) return null;
                if (!(win.childElement is MachineryContainer)) return null;
                // ① 角色优先（唯一、抗实例漂移）
                var byRole = FindByRole(win.childElement);
                if (byRole != null) { _discard = byRole; return byRole; }
                // ② 缓存：只在它确实还挂在这个窗口下时才信
                if (_discard != null)
                {
                    var all = GraphUtils.FindAllChildrenType<GameGridInventory>(win);
                    if (all != null && all.Contains(_discard)) return _discard;
                }
                // ③ 旧兜底：排除原格
                var orig = TrashInv.Live(entry) as GameGridInventory;
                var grids = GraphUtils.FindAllChildrenType<GameGridInventory>(win);
                if (grids == null) return null;
                for (int i = 0; i < grids.Count; i++)
                {
                    var g = grids[i];
                    if (g == null || ReferenceEquals(g, orig)) continue;
                    // 绝不能把主垃圾桶当成「丢弃」格
                    if (ReferenceEquals(g, MainGrid())) continue;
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
                if (ReferenceEquals(g, MainGrid())) return false;   // 防御：绝不把主桶当丢弃格
                // 父链优先：item.parentInventory 一路向上，看是否经过丢弃格
                var inv = item.parentInventory;
                for (int depth = 0; inv != null && depth < 32; depth++)
                {
                    if (ReferenceEquals(inv, g)) return true;
                    GameItem ownerItem = null;
                    try { ownerItem = inv.GetParentItem(); } catch { }
                    inv = ownerItem != null ? ownerItem.parentInventory : null;
                }
                var list = GraphUtils.FindAllChildrenType<GameItem>(g);
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                    if (ReferenceEquals(list[i], item)) return true;
                return false;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 2026-12-27：地下交易改从右侧「丢弃&交易」格取材料 / 返成品
        //
        // 玩家 Alpacalypse（Steam 留言）：走私垃圾桶当仓库用时会被地下交易把机器里价值高的模组、
        // 只想藏着的违禁弹药也卖掉；「如果交易从丢弃池（右侧）出而不是垃圾桶本体（左侧）出，
        // 用起来就没那么难受了」。
        // owner 2026-12-27 定稿：右侧侧边栏改名叫「丢弃&交易」；地下交易改在右边这一栏，而不是左边主暗格。
        //
        // 原版 `ExchangeBarter.GetRequiredItems / FindPayment / IsRequiredItemPresent / GetRequiredItemsOld`
        // 都从 `GraphUtils.FindAllChildrenType<GameItem>(EmporiumEntry.Instance.trashcan)` 里找材料；
        // 窗口被 `Ensure()` 包成 MachineryStack[主格, 丢弃格] 后，这个遍历会**同时**看到左右两格。
        // 做法：交易作用域（HandleExchange 的 Prefix 进入、Postfix 退出）内，把候选物品限成
        // 「只在右侧丢弃&交易格里的物品」：
        //   · `BarterCondition.IsItemValid` 对不在丢弃格里的物品返回 false（左边主暗格里的存货不会
        //     再被当交换材料吃掉）；丢弃格里的物品照原版条件判定；
        //   · `HackedKeycardHelper.IsHackedKeycard`（FindStoredAccess 直接遍历列表不经过 IsItemValid）
        //     同样只认丢弃格里的卡；
        //   · 成品交付 `ExchangeManager.TransferBuffer` 改投右侧格（见 PerkPatches）。
        private static int _tradeScopeDepth;
        internal static bool InTradeScope { get { return _tradeScopeDepth > 0; } }
        internal static void EnterTradeScope() { _tradeScopeDepth++; }
        internal static void ExitTradeScope() { if (_tradeScopeDepth > 0) _tradeScopeDepth--; }
        internal static void ResetTradeScope() { _tradeScopeDepth = 0; }

        /// <summary>
        /// 把一件（在主垃圾桶格里的）东西挪进「丢弃」格。给 Pen 自动丢弃兼容用：
        /// 它会把前台废纸塞进 `trashcan.contentWindow.child`（= 主格）。返回是否挪成功。
        /// </summary>
        internal static bool MoveToDiscard(GameItem item, string reason)
        {
            try
            {
                if (item == null) return false;
                var g = Resolve();
                if (g == null) return false;
                var main = MainGrid();
                if (ReferenceEquals(g, main)) return false;        // 防御
                if (ReferenceEquals(item.parentInventory, g)) return true;
                var from = item.parentInventory;
                if (from == null) return false;
                bool can;
                try { can = GraphUtils.CanAccept(g, item); } catch { can = true; }
                if (!can) return false;
                try { from.Expel(item); } catch { }
                if (item.parentInventory != null) return false;    // 没拿下来
                try { GraphUtils.TryAcceptAll(g, item); } catch { }
                if (ReferenceEquals(item.parentInventory, g))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：「丢弃」格接管一件自动丢弃的废纸（" + reason
                              + "，" + (item.identifier ?? "?") + "）");
                    return true;
                }
                // 放不进丢弃格 → 还回原处（主垃圾桶格）
                try
                {
                    if (from != null)
                    {
                        try { from.UncheckedAccept(item); } catch { }
                        if (item.parentInventory == null) { try { GraphUtils.TryAcceptAll(from, item); } catch { } }
                        if (item.parentInventory == null)
                            DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：丢弃格放不下且放不回原格，物品成了无主件："
                                      + (item.identifier ?? "?"));
                    }
                }
                catch { }
                return false;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 2026-12-28：地下交易成品交付（不再销毁；固定 6 列 × 主格行数−2）
        //
        // 玩家「消防酸」反馈：「走私垃圾桶」的交易区域太小了，交易项目多了换出来的物品会直接卡掉。
        // 反编译核实（ExchangeManager.TransferBuffer / GraphUtils.TryAcceptAllOrDestroy）：
        //   · 原版交付是逐件 `TryAcceptAllOrDestroy(trashcan, item, "exchange delivery, trashcan full")`；
        //     `TryAcceptAllOrDestroy` = `TryAcceptAll` + `DestroyIfUnplaced` —— **放不下就 Destroy()**。
        //   · 我们的 `NoTrashSkipExchangeDeliveryPatch` 把目标改成了右侧「丢弃&交易」格（原 5×8=40 格，
        //     0.9.1024 起 6×8=48 格；只收 IS_OWNED_TAG），比主暗格 100 格小；「地下交易所生效两次」又让产出翻倍，
        //     一晚多笔成交的成品很容易超过右格容量 → 超出的直接被静默销毁（玩家看到的就是「卡掉」）。
        // 修法（两步，都不销毁任何成品）：
        //   ① 右侧格固定 6 列 × max(1, 主格行数−2)，**不**按需加高/加宽（owner 2026-12-28：「不要让这玩意加高加宽，别搞。再多加一列。」）；
        //   ② 右格放不下 → 依次溢出到玩家主物品栏 → 左主暗格（都是会随档保存、不会自动
        //      卖掉或清掉的容器；先玩家主物品栏是为了不违背 owner「成品不挤左主暗格」的定稿，
        //      左主暗格只是最后兜底；后柜/柜台/展示柜会被顾客议价或买走，地面 afterhourInventory
        //      回店会被清，隐藏格是藏违禁品用的、不往里塞）；都满才留在 itemsBuffer 里等下一晚重试（绝不 Destroy）。
        // 固定几何：6 列 × max(1, 主格行数−2)，由主格行数唯一决定；与主格默认 10 行时为 6×8=48 格。
        // 2026-12-29：固定行数 6（DiscardRows）；列数跟主桶宽度走（见 Ensure）。

        /// <summary>老存档是否还是 0.9.1023 的「按需扩容」版本（需一次性回正到固定尺寸）。</summary>
        private static bool IsLegacyGrown()
        {
            try { return ModData.GetInt(FixedRowsKey, 0) != 1; } catch { return false; }
        }

        private static void MarkFixed()
        {
            try { ModData.SetInt(FixedRowsKey, 1); } catch { }
        }

        /// <summary>2026-12-29：原版垃圾桶扩容（TRASHCAN_UPGRADE，10→17 列）后立刻把下方「丢弃&交易」格同步拉宽到同宽。</summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.UpgradeTrashcan))]
        internal static class UpgradeTrashcanResizeDiscardPatch
        {
            private static void Postfix()
            {
                try
                {
                    // 原版 UpgradeFixtureGrid 要求 `contentWindow.child is GameGridInventory`；我们把 child 包成
                    // MachineryStack 后这个条件恒 false → 原版扩容不会生效，主桶永远停在 10 列。
                    // 所以这里按原版同款尺寸（17×10）亲自把主桶格扩宽，再 Ensure() 把下方丢弃栏同步到同宽。
                    var entry = EmporiumEntry.Instance;
                    var orig = TrashInv.Live(entry) as GameGridInventory;
                    if (orig != null && orig.inventoryShape != null && orig.inventoryShape.width < 17)
                    {
                        try
                        {
                            orig.SetShape(17, 10);
                            orig.Validate();
                            if (entry.trashcan != null && entry.trashcan.contentWindow != null)
                                entry.trashcan.contentWindow.Validate();
                            DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：TRASHCAN_UPGRADE 生效 → 主桶格扩到 17×10（原版 UpgradeFixtureGrid 因 child 被包成 MachineryStack 而跳过）");
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：主桶格扩容失败 " + e.Message); }
                    }
                    Ensure();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：扩容后同步下方栏失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 把一件无主成品放进 target（**不销毁**）。成功判据含「并堆成功」：源 item 被并进已有堆时
        /// `unitCount` 会扣到 0、`parentInventory` 仍是 null（0.9.1018 教训）。
        /// </summary>
        private static bool TryPlaceNoDestroy(GraphNodeStorage target, GameItem item)
        {
            if (target == null || item == null) return false;
            try
            {
                if (ReferenceEquals(item.parentInventory, target)) return true;
                int before = item.unitCount;
                if (before <= 0) return true;            // 数量已全部并进目标格的已有堆（0.9.1018 口径）
                bool can;
                try { can = GraphUtils.CanAccept(target, item); } catch { can = false; }
                if (!can) return false;
                try { GraphUtils.TryAcceptAll(target, item); } catch { }
                // 成功 = 整件进了目标格，或整件并进了目标格里的已有堆（源件扣到 0、无父级）。
                // 只并进一部分（0 < unitCount < before 且仍无父级）不算成功：剩余数量交给调用方继续放。
                if (ReferenceEquals(item.parentInventory, target)) return true;
                return item.parentInventory == null && item.unitCount <= 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 老存档的右格被缩回固定尺寸后，把落在新形状之外 / 位置非法的物品挪去安全去处（玩家主物品栏 → 左主暗格），
        /// 放不下的留在右格原处（它的 parentInventory 仍是右格，SetShape 不收走物品，下一次交付仍然能溢出它不会销毁）。
        /// </summary>
        private static void ReflowOutOfBounds(GameGridInventory g, int w, int h, GameGridInventory orig, PixelWindow win)
        {
            try
            {
                if (g == null || g.childItems == null) return;
                var items = new List<GameItem>(g.childItems);
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.invElement : null;
                var main = MainGrid();
                if (ReferenceEquals(main, g)) main = null;
                int moved = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    bool bad = false;
                    try
                    {
                        // 形状是否仍完全落在右格内（CheckInventorySlotStillValid 同款判据：b != 1 || bo == 0）
                        bad = it.modifiedShape == null || !it.modifiedShape.FullyIntersects(g.inventoryShape, (byte b, byte bo) => b != 1 || bo == 0);
                    }
                    catch { bad = true; }
                    if (!bad) continue;
                    try { g.Expel(it); } catch { }
                    bool ok = TryPlaceNoDestroy(inv, it) || TryPlaceNoDestroy(main, it);
                    if (ok) moved++;
                    else
                    {
                        // 放不回去：尽量塞回右格（总不会丢）；塞不回就留在主物品栏之类（TryPlaceNoDestroy 失败无副作用）
                        if (!TryPlaceNoDestroy(g, it)) Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：旧档回正右格时一件物品暂时无处放：" + (it.identifier ?? "?") + " x" + it.unitCount);
                    }
                }
                if (moved > 0) DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：旧档右格回正到 " + w + "×" + h + "，把 " + moved + " 件落在新格外的物品移到主物品栏/左暗格");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：旧档回正右格时重排物品失败 " + e.Message); }
        }

        /// <summary>在右格里给 item 腾地方：固定尺寸，不再加高/加宽（owner 2026-12-28），放不下就交给溢出兜底。</summary>
        private static bool GrowAndPlace(GameGridInventory g, GameItem item)
        {
            if (g == null || item == null) return false;
            // 右格挂了 AllowOnlyTaggedItem("IS_OWNED_TAG")：不是自有物品的话放不进，直接走溢出兜底。
            bool owned = false;
            try { owned = item.IsTag("IS_OWNED_TAG"); } catch { }
            if (!owned) return false;
            return TryPlaceNoDestroy(g, item);
        }
        /// <summary>
        /// 交付 ExchangeManager.itemsBuffer 里的全部成品。返回 false 仅表示「右侧格不可用，调用方应退回原版」；
        /// 返回 true 表示已接管：能放的全放好并从 buf 里移除，实在放不下的留在 buf 里（绝不销毁）。
        /// </summary>
        internal static bool DeliverExchangeBuffer(List<GameItem> buf)
        {
            if (buf == null) return true;                  // 没东西要交
            GameGridInventory g = null;
            try { g = Resolve(); } catch { }
            var main = MainGrid();
            if (ReferenceEquals(g, main)) g = null;        // 防御：绝不把主暗格当交易格
            var entry = EmporiumEntry.Instance;
            var inv = entry != null ? entry.invElement : null;
            bool anyTarget = g != null || main != null || inv != null;
            if (!anyTarget)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：地下交易成品暂无处可放，保留在交付缓冲（不销毁），下晚重试");
                return true;   // 已接管：绝不退回原版 TryAcceptAllOrDestroy（那会销毁）
            }
            int total = 0, toRight = 0, toSpill = 0, failed = 0;
            var spillLog = new System.Text.StringBuilder();
            try
            {
                // 顺序：玩家主物品栏（不占 owner 定稿「成品不挤左主暗格」的左格）→ 左主暗格（最后兜底，仍是玩家自己的暗格，不会丢）
                var spillNames = new[] { "玩家主物品栏", "左主暗格" };
                for (int i = 0; i < buf.Count; i++)
                {
                    var it = buf[i];
                    if (it == null) continue;
                    total++;
                    bool placed = false;
                    try
                    {
                        // ① 放进固定尺寸的右格（不加高/加宽，owner 2026-12-28）
                        if (g != null) placed = GrowAndPlace(g, it);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：成品放进「丢弃&交易」格出错（转溢出兜底） " + e.Message);
                    }
                    if (placed) { toRight++; try { MarkDelivered(it); } catch { } buf[i] = null; continue; }

                    // ② 右格放不下 → 溢出到不会自动被卖掉/清掉的容器
                    GraphNodeStorage[] spill = { inv, main };
                    for (int s = 0; s < spill.Length; s++)
                    {
                        try
                        {
                            if (spill[s] == null) continue;
                            if (ReferenceEquals(spill[s], g)) continue;
                            if (TryPlaceNoDestroy(spill[s], it))
                            {
                                placed = true;
                                toSpill++;
                                spillLog.Append(spillNames[s]).Append(':').Append(it.identifier ?? "?").Append(" x").Append(it.unitCount).Append("; ");
                                buf[i] = null;
                                break;
                            }
                        }
                        catch { }
                    }
                    if (!placed)
                    {
                        failed++;
                        Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：地下交易成品在所有容器都放不下，暂留待交付缓冲（不销毁），下晚重试："
                                   + (it.identifier ?? "?") + " x" + it.unitCount);
                    }
                }
                // 移除已交付的（buf[i] = null），未交付的原样留在 buf 里
                for (int i = buf.Count - 1; i >= 0; i--)
                    if (buf[i] == null) buf.RemoveAt(i);

                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：地下交易成品交付 " + total + " 件 → 右侧「丢弃&交易」格 "
                          + toRight + " 件（当前 " + (g != null && g.inventoryShape != null ? g.inventoryShape.width + "×" + g.inventoryShape.height : "未建好") + "）"
                          + (toSpill > 0 ? "；右格放不下溢出 " + toSpill + " 件（" + spillLog + "）" : "")
                          + (failed > 0 ? "；仍放不下 " + failed + " 件（留缓冲下晚重试）" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：成品交付过程出错（已交付的不再回退，其余留在缓冲、不销毁） " + e.Message);
            }
            return true;
        }

        // ---------------------------------------------------------------- 存档 / 读档：丢弃格物品
        //
        // ⚠ 2026-12-25 复核（review-0995-0996 高）：包装后 PixelWindow.children = [主格, 丢弃格]，
        //   SaveManager.EncodeNode 按 BFS 给节点编号 window=0 / 主格=1 / 丢弃格=2；
        //   读档时 `DirectoryMaster.Item("trashcan")` 重新工厂创建的是**未包装**的 10×10
        //   （新树只有 0/1 两个节点）→ 节点 2 上的物品走
        //   "child item load failure ... Inv ID: 2" 被静默跳过 —— 丢弃格里的东西读档就没了。
        //   另外 `DecodeSaveItem` 只把 carrier（= 主格）的直接子物品搬进目标库存，丢弃格的也搬不过去。
        //
        // 做法：存档前（PlayerStore.SaveGame Prefix）把丢弃格里的东西临时搬进**会随档保存的普通格**
        //   （主格 invElement → 放不下退后柜 backInvinvElement），把它们的 uniqueId 记进 ModData；
        //   存完（SaveGame Postfix）再放回丢弃格；读档后第一次 Ensure() 成功时按 uniqueId 把它们
        //   从主格/后柜挪回丢弃格。
        // ⚠ 2026-12-28 子代理 investigate-notrash-disappear 指出两处隐患，本次一并修：
        //   ① 旧代码主格放不下就 Expel 后无处可去，物品仍留在节点2落盘 → 读档被跳过丢失；
        //      现在主格满退**后柜**（backInvinvElement 无条件写进 backInvJSON），两处都满才留在右格并 Warn。
        //   ② 旧代码 RestoreMovedAfterLoad 在确认放回前就清空 ModData 键、OnGameSaved 无论放回几件都清列表；
        //      现在**只清已确认放回的 id**，没放回的留键，下次 Ensure 再试（物品仍在主格/后柜，不会丢）。
        //   另：搬进主格/后柜时临时清源物品的 mayStackItemFunc（同步恢复），避免并堆把源 uniqueId 吞掉。
        private const string SaveMovedKey = "dsp_no_trash_discard_saved_ids";
        private static readonly List<int> _movedForSave = new List<int>();

        private static string JoinIds(List<int> ids)
        {
            if (ids == null || ids.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < ids.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(ids[i]);
            }
            return sb.ToString();
        }

        /// <summary>存档前：把丢弃格物品临时并进主格（节点 id 才不会被读档跳过）。</summary>
        internal static void OnGameSaving()
        {
            try
            {
                _movedForSave.Clear();
                if (!Active) return;
                // 上一次存档/读档没来得及放回、仍留在主格/后柜的物品 id：先并进本次清单（幂等，防重复加）。
                try
                {
                    string oldRaw = ModData.Get(SaveMovedKey, "");
                    if (!string.IsNullOrEmpty(oldRaw))
                    {
                        foreach (var part in oldRaw.Split(','))
                        {
                            int v;
                            if (int.TryParse(part.Trim(), out v) && !_movedForSave.Contains(v)) _movedForSave.Add(v);
                        }
                    }
                }
                catch { }
                var dg = Resolve();
                var main = MainGrid();
                if (dg == null || main == null || ReferenceEquals(dg, main)) return;
                var entry = EmporiumEntry.Instance;
                var back = entry != null ? entry.backInvinvElement : null;
                GraphNodeStorage[] targets = { main, back };
                List<GameItem> items;
                try { items = new List<GameItem>(dg.childItems); } catch { return; }
                if (items.Count == 0) { ModData.Set(SaveMovedKey, JoinIds(_movedForSave)); return; }
                int leftInPlace = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    try
                    {
                        // 先挑一个能放下（且不会并堆）的目标：临时清源物品 mayStackItemFunc，CanAccept 才不会把
                        // 「并进已有堆」当成可放；同步恢复后真正搬时再临时清一次。
                        GraphNodeStorage target = null;
                        var savedStack = it.mayStackItemFunc;
                        try
                        {
                            it.mayStackItemFunc = null;
                            for (int t = 0; t < targets.Length; t++)
                            {
                                var cand = targets[t];
                                if (cand == null) continue;
                                if (GraphUtils.CanAccept(cand, it)) { target = cand; break; }
                            }
                        }
                        finally { it.mayStackItemFunc = savedStack; }
                        if (target == null) { leftInPlace++; continue; }

                        var savedStack2 = it.mayStackItemFunc;
                        try
                        {
                            it.mayStackItemFunc = null;
                            dg.Expel(it);
                            if (it.parentInventory != null) continue;
                            int left = GraphUtils.TryAcceptAll(target, it);
                            if (left == 0 && ReferenceEquals(it.parentInventory, target))
                            {
                                _movedForSave.Add(it.uniqueId);
                            }
                            else
                            {
                                // 目标在真正放的时候满了 → 放回丢弃格（不能把物品丢在无主状态）
                                try { GraphUtils.TryAcceptAll(dg, it); } catch { }
                                leftInPlace++;
                            }
                        }
                        finally { it.mayStackItemFunc = savedStack2; }
                    }
                    catch { }
                }
                ModData.Set(SaveMovedKey, JoinIds(_movedForSave));
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：存档前把「丢弃」格 " + _movedForSave.Count
                          + " 件临时搬进主格/后柜（读档后按 uniqueId 放回）；仍留在右格 " + leftInPlace + " 件");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：存档前搬丢弃格失败 " + e.Message); }
        }

        /// <summary>存档完成后：把刚才临时并进主格的东西放回「丢弃」格。</summary>
        internal static void OnGameSaved()
        {
            try
            {
                if (_movedForSave.Count == 0) return;
                var main = MainGrid();
                var entry = EmporiumEntry.Instance;
                var back = entry != null ? entry.backInvinvElement : null;
                int moved = 0;
                var remaining = new List<int>();
                for (int k = 0; k < _movedForSave.Count; k++)
                {
                    int id = _movedForSave[k];
                    GameItem found = null;
                    GameInventory[] sources = { main, back };
                    for (int s = 0; s < sources.Length && found == null; s++)
                    {
                        var src = sources[s];
                        if (src == null) continue;
                        List<GameItem> items;
                        try { items = new List<GameItem>(src.childItems); } catch { continue; }
                        for (int i = 0; i < items.Count; i++)
                        {
                            var it = items[i];
                            if (it != null && it.uniqueId == id) { found = it; break; }
                        }
                    }
                    if (found == null) continue;      // 已不在主格/后柜（被消耗或已在丢弃格）：从待办里去掉
                    if (MoveToDiscard(found, "存档后放回丢弃格")) moved++;
                    else remaining.Add(id);           // 丢弃格暂时放不下：物品留在主格/后柜，保留 id 下次再试
                }
                _movedForSave.Clear();
                _movedForSave.AddRange(remaining);
                // 只把**未放回**的留在键里（下次 Ensure 再试）；已放回的立即从键里消失。
                ModData.Set(SaveMovedKey, JoinIds(_movedForSave));
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：存档后把 " + moved + " 件放回「丢弃」格"
                          + (remaining.Count > 0 ? "；未放回 " + remaining.Count + " 件（留在主格/后柜，键保留待重试）" : ""));
                if (remaining.Count > 0)
                    DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：存档后有 " + remaining.Count + " 件没能放回丢弃格（物品仍在主格/后柜，下次打开会再试）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：存档后放回丢弃格失败 " + e.Message); }
        }

        /// <summary>读档后（Ensure 包装好之后）：把存档前临时并进主格的那些 uniqueId 的物件挪回「丢弃」格。</summary>
        private static void RestoreMovedAfterLoad()
        {
            try
            {
                string raw = "";
                try { raw = ModData.Get(SaveMovedKey, ""); } catch { }
                if (string.IsNullOrEmpty(raw)) return;
                var ids = new HashSet<int>();
                foreach (var part in raw.Split(','))
                {
                    int v;
                    if (int.TryParse(part.Trim(), out v)) ids.Add(v);
                }
                if (ids.Count == 0) { ModData.Set(SaveMovedKey, ""); return; }
                var entry = EmporiumEntry.Instance;
                var main = MainGrid();
                var back = entry != null ? entry.backInvinvElement : null;
                GameInventory[] sources = { main, back };
                int moved = 0;
                var pending = new List<int>();
                foreach (int id in ids)
                {
                    GameItem found = null;
                    for (int s = 0; s < sources.Length && found == null; s++)
                    {
                        var src = sources[s];
                        if (src == null) continue;
                        List<GameItem> items;
                        try { items = new List<GameItem>(src.childItems); } catch { continue; }
                        for (int i = 0; i < items.Count; i++)
                        {
                            var it = items[i];
                            if (it != null && it.uniqueId == id) { found = it; break; }
                        }
                    }
                    if (found == null) continue;      // 已被消耗/不在店里：从待办里去掉
                    if (MoveToDiscard(found, "读档还原丢弃格")) moved++;
                    else pending.Add(id);             // 丢弃格暂时放不下：物品留在主格/后柜，保留 id 下次 Ensure 再试
                }
                ModData.Set(SaveMovedKey, JoinIds(pending));
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：读档后把 " + moved + "/" + ids.Count
                          + " 件从主格/后柜放回「丢弃」格" + (pending.Count > 0 ? "；待重试 " + pending.Count + " 件" : ""));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：读档还原丢弃格失败 " + e.Message); }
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
                // 2026-12-26 老版本游戏（1.0.1 稳定版）兼容：`XmasHelper.IsGift` 只在 12-22 的新 dump 里有；
                // 原版实现就是 item.IsTag("XMAS_GIFT_TAG")，直接写 tag 字面量（旧版没有这个 const，但 tag 是字符串）。
                return item.IsTag("XMAS_GIFT_TAG");
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 2026-12-28：玩家「垃圾桶清不掉」修复
        // 0.9.1020 起 NoTrashClearTrashPatch 把原版 ClearTrash 整段拦截（garbageLevel=0 + return false），
        // 原版「Delete 扔进垃圾桶 → 夜间清洁销毁」的唯一通道没了，左右两边什么也销毁不了。
        // 现在改成：**只有玩家用「丢弃」热键（默认 Delete）扔进走私垃圾桶的物品**会被销毁 ——
        //   · 扔进时由 `NoTrashTrashKeyPatch` 打标记（uniqueId 存 ModData，随档；只认这个开关）；
        //   · 物品已在桶里（无论左侧主格还是右侧「丢弃&交易」格）再按 Delete → 当场销毁（同样豁免危险废料/原版保留物）；
        //   · 夜里 ClearTrash（清洁服务勾了才跑到）只销毁**带标记**的物品，手动拖进右格准备交易的
        //     材料/成品没有标记 → 0.9.1020 修的「交易物次日消失」不回归；
        //   · 标记物品一旦离开走私垃圾桶（被卖/被交易吃掉/玩家拿回）就自动去掉标记，过期 id 定期清理。
        private const string MarkedKey = "dsp_no_trash_discard_marked_ids";

        private static HashSet<int> LoadMarkedIds()
        {
            var set = new HashSet<int>();
            try
            {
                string raw = ModData.Get(MarkedKey, "");
                if (string.IsNullOrEmpty(raw)) return set;
                foreach (var part in raw.Split(','))
                {
                    int v;
                    if (int.TryParse(part.Trim(), out v)) set.Add(v);
                }
            }
            catch { }
            return set;
        }

        private static void SaveMarkedIds(HashSet<int> set)
        {
            try
            {
                if (set == null || set.Count == 0) { ModData.Set(MarkedKey, ""); return; }
                var ids = new List<int>(set);
                ModData.Set(MarkedKey, JoinIds(ids));
            }
            catch { }
        }

        /// <summary>给刚被「丢弃」热键扔进走私垃圾桶的物品打标记（夜间清洁销毁它）。</summary>
        internal static void MarkForDiscard(GameItem item)
        {
            try
            {
                if (item == null) return;
                int id = item.uniqueId;
                if (id == 0) return;
                var set = LoadMarkedIds();
                if (set.Add(id)) SaveMarkedIds(set);
            }
            catch { }
        }

        /// <summary>这件东西是否在走私垃圾桶作用域内（主格 + 「丢弃&交易」格，含子容器里的东西都算桶内）。</summary>
        internal static bool IsInsideSmugglerTrash(GameItem item)
        {
            try
            {
                if (item == null) return false;
                var entry = EmporiumEntry.Instance;
                if (entry == null || entry.trashcan == null) return false;
                if (ReferenceEquals(item, entry.trashcan)) return false;
                var main = MainGrid();
                var g = Resolve();
                var inv = item.parentInventory;
                int guard = 0;
                while (inv != null && guard++ < 32)
                {
                    if (ReferenceEquals(inv, main)) return true;
                    if (g != null && !ReferenceEquals(g, main) && ReferenceEquals(inv, g)) return true;
                    GameItem owner = null;
                    try { owner = inv.GetParentItem(); } catch { }
                    inv = owner != null ? owner.parentInventory : null;
                }
            }
            catch { }
            return false;
        }

        /// <summary>把已在桶里的这件物品直接销毁（按 Delete 的第二下）；危险废料 / 原版保留物不销毁。返回是否销毁。</summary>
        internal static bool DestroyIfInTrash(GameItem item)
        {
            try
            {
                if (item == null || !IsInsideSmugglerTrash(item)) return false;
                bool hazardous = false;
                try { hazardous = GeneralHelper.IsHazardousWaste(item); } catch { }
                if (hazardous) return false;
                if (VanillaKept(item)) return false;
                try { item.CloseContentWindow(includeChildren: true); } catch { }
                try { item.Destroy(); } catch { return false; }
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：Delete 直接销毁桶内物品 " + (item.identifier ?? "?"));
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 夜间 ClearTrash 时调用：只销毁**带丢弃标记**且此刻仍在走私垃圾桶里的物品（危险废料/原版保留物豁免）。
        /// 同时清理已离开垃圾桶（被交易吃掉/卖出/拿走）的过期标记。返回销毁件数。
        /// </summary>
        internal static int ClearMarkedDiscards()
        {
            int n = 0;
            try
            {
                var set = LoadMarkedIds();
                if (set.Count == 0) return 0;
                var entry = EmporiumEntry.Instance;
                var can = entry != null ? entry.trashcan : null;
                if (can == null) return 0;
                var all = GraphUtils.FindAllChildrenType<GameItem>(can);
                var alive = new HashSet<int>();
                if (all != null)
                {
                    for (int i = all.Count - 1; i >= 0; i--)
                    {
                        var it = all[i];
                        if (it == null) continue;
                        int id = it.uniqueId;
                        if (!set.Contains(id)) continue;
                        alive.Add(id);
                        try { if (GeneralHelper.IsHazardousWaste(it)) continue; } catch { continue; }
                        if (VanillaKept(it)) continue;
                        try { it.CloseContentWindow(includeChildren: true); it.Destroy(); n++; } catch { }
                    }
                }
                // 只保留仍存在桶里的标记（被卖/被交易吃掉/被玩家拿走的不再销毁）
                var keep = new HashSet<int>();
                foreach (var id in alive) keep.Add(id);
                if (keep.Count != set.Count) SaveMarkedIds(keep);
                if (n > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：夜间清洁销毁带「丢弃」标记的物品 " + n + " 件（手动放入的交易物不受影响）");
            }
            catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：清理标记丢弃物失败 " + e.Message); }
            return n;
        }

        // ---------------------------------------------------------------- 2026-12-29：右侧「丢弃&交易」格真正能丢弃
        // 玩家反馈「右侧区域依然只能交易不能丢弃」：之前只有按丢弃键（Delete）入通的物品带标记才会被夜清，
        // 手动拖进右格的垃圾永远留在那。现在夜里 ClearTrash（清洁服务生效时）除了清标记物，还会把
        // 右侧格里**既不匹配任何地下交易条件、也不是交易交付成品**的物品按原版丢弃。 
        // 保护：① 匹配 ExchangeManager.activeBarter / promotionalBarter 任一 BarterCondition 的材料保留（供交易）；
        //       ② 每晚 TransferBuffer 交付的成品按 uniqueId 记入 DeliveredKey，离开垃圾桶（收走/卖掉）后清理保护。
        private const string DeliveredKey = "dsp_no_trash_delivered_ids";

        private static HashSet<int> LoadDeliveredIds()
        {
            var set = new HashSet<int>();
            try
            {
                string raw = ModData.Get(DeliveredKey, "");
                if (string.IsNullOrEmpty(raw)) return set;
                foreach (var part in raw.Split(','))
                {
                    int v;
                    if (int.TryParse(part.Trim(), out v)) set.Add(v);
                }
            }
            catch { }
            return set;
        }

        private static void SaveDeliveredIds(HashSet<int> set)
        {
            try
            {
                if (set == null || set.Count == 0) { ModData.Set(DeliveredKey, ""); return; }
                var ids = new List<int>(set);
                ModData.Set(DeliveredKey, JoinIds(ids));
            }
            catch { }
        }

        internal static void MarkDelivered(GameItem item)
        {
            try
            {
                if (item == null || item.uniqueId == 0) return;
                var set = LoadDeliveredIds();
                if (set.Add(item.uniqueId)) SaveDeliveredIds(set);
            }
            catch { }
        }

        /// <summary>这件东西是否匹配当前任一条地下交易条件（交易材料，不能被夜间丢弃清掉）。</summary>
        private static bool IsExchangeRelevant(GameItem item)
        {
            try
            {
                var store = PlayerStore.Instance;
                var em = store != null ? store.exchangeManager : null;
                if (em == null || item == null) return false;
                if (em.activeBarter != null)
                {
                    foreach (var barter in em.activeBarter)
                    {
                        if (barter == null || barter.conditions == null) continue;
                        foreach (var cond in barter.conditions)
                            if (cond != null && cond.IsItemValid(item)) return true;
                    }
                }
                if (em.promotionalBarter != null)
                {
                    foreach (var barter in em.promotionalBarter)
                    {
                        if (barter == null || barter.conditions == null) continue;
                        foreach (var cond in barter.conditions)
                            if (cond != null && cond.IsItemValid(item)) return true;
                    }
                }
            }
            catch { return true; }   // 判定炸了就当成交易物保护（宁可不删，不能误删）
            return false;
        }

        /// <summary>
        /// 夜间（清潔服务生效的 ClearTrash 里）调用：销毁右侧「丢弃&交易」格里**非交易、非交付成品**的物品
        /// （危险废料/原版保留物豁免）；交易材料（匹配任一 barter 条件）和 DeliveredKey 保护的成品保留。
        /// 返回销毁件数。
        /// </summary>
        internal static int ClearRightUnprotected()
        {
            int n = 0;
            try
            {
                var g = Resolve();
                if (g == null || ReferenceEquals(g, MainGrid())) return 0;
                var delivered = LoadDeliveredIds();
                var keepDelivered = new HashSet<int>();
                var list = g.childItems != null ? new List<GameItem>(g.childItems) : new List<GameItem>();
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var it = list[i];
                    if (it == null) continue;
                    try { if (GeneralHelper.IsHazardousWaste(it)) continue; } catch { continue; }
                    if (VanillaKept(it)) continue;
                    if (delivered.Contains(it.uniqueId)) { keepDelivered.Add(it.uniqueId); continue; }
                    if (IsExchangeRelevant(it)) continue;
                    try { it.CloseContentWindow(includeChildren: true); it.Destroy(); n++; } catch { }
                }
                // 已离开垃圾桶的成品保护记录清掉（被拿走/卖掉后不再保护）
                if (delivered.Count > 0)
                {
                    var entry = EmporiumEntry.Instance;
                    var can = entry != null ? entry.trashcan : null;
                    var all = can != null ? GraphUtils.FindAllChildrenType<GameItem>(can) : null;
                    var alive = new HashSet<int>();
                    if (all != null) foreach (var a in all) if (a != null && delivered.Contains(a.uniqueId)) alive.Add(a.uniqueId);
                    if (alive.Count != delivered.Count) SaveDeliveredIds(alive);
                }
                if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：夜间清洁丢弃右侧「丢弃&交易」格中的非交易物品 " + n + " 件（交易材料与成品保留）");
            }
            catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：清右侧非交易丢弃物失败 " + e.Message); }
            return n;
        }

        /// <summary>清空「丢弃」格：销毁口径照原版 ClearTrash（跳过危险废料与 IsKeptInTrash）。返回销毁件数。</summary>
        internal static int DiscardAll()
        {
            int n = 0;
            try
            {
                var g = Resolve();
                if (g == null) return 0;
                // 防御（2026-12-25 玩家反馈「夜间清洁还是会把主垃圾桶清掉」）：
                // 若解析结果等于主垃圾桶格，宁可一件不清也不能毁掉玩家的暗格存货。
                if (ReferenceEquals(g, MainGrid()))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：解析到的「丢弃」格就是主垃圾桶格，已中止清理（保护主桶）");
                    return 0;
                }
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

    /// <summary>
    /// 存档前/后的「丢弃格临时并进主格」时机。
    ///
    /// 0.9.998 原先订阅 `ModHook.OnGameSaving` / `ModHook.OnGameSaved`；2026-12-26 玩家
    /// （12 月 11 日的 1.0.1 稳定版）报
    ///   `MissingMethodException: Method not found: void .ModHook.add_OnGameSaving(System.Action)`
    /// —— 这两个事件是较新游戏才有的（稳定版 `_dump\game046` 的 ModHook 里没有；新 dump 有
    ///   OnGameSaving / OnGameSaved / OnStoreDecorationChanged 三个新事件）。在旧版直接 `+=`
    ///   会让 OnEnable 在 JIT 时就抛 MissingMethodException → 模组页显示「加载错误」。
    /// 现在改成 Harmony 补 `PlayerStore.SaveGame`（旧版也有、签名一致 `public void SaveGame()`）：
    ///   · Prefix  → 原版 SaveGame 一进门就 `ModHook.FireOnGameSaving()`，我们抢在它前面；
    ///   · Postfix → 方法尾（原版 FireOnGameSaved 之后）再放回「丢弃」格。
    /// 新旧游戏一视同仁，旧版上这个「存档不丢丢弃格物品」的修复也照样生效。
    /// </summary>
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SaveGame))]
    internal static class NoTrashSaveGamePatch
    {
        private static void Prefix() { try { NoTrashDiscard.OnGameSaving(); } catch { } }
        private static void Postfix() { try { NoTrashDiscard.OnGameSaved(); } catch { } }
    }
}
