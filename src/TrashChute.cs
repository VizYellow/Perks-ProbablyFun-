using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 垃圾管道（`dsp_built_on_dump`，0 点，owner 2026-12-11 定稿，原「建在垃圾场上」）：
    ///   ① **初始解锁垃圾场暗格**，且开局就是**已维修**状态；
    ///   ② 主区域垃圾桶多一个**右键选项「倾倒」**，把桶内物品立刻移进垃圾场的暗格。
    ///
    /// 暗格是**官方**设施（不是我们造的）：`HiddenStashHelper`（现装 DLL 反编译核实）
        ///   · 物品/库存 id `dumping_ground_stash`、标签 `HIDDEN_STASH_TAG`；原版 8×8，
        ///     本特质 2026-12-18 起**扩容为 10×10**（owner 定稿）；
    ///   · `HIDDEN_STASH_REPAIR_COUNT_INT` 是维修进度，`IsRepaired(stash) = GetRepairs(stash) >= 4`
    ///     （`REPAIR_SCRAP_NEEDED = 4`，即描述里的「4 个废金属」）；
    ///   · 未修好时 `contentWindow.isLocked = true`，且库存的 `mayInventoryAddItemFunc`
    ///     直接拒绝放入 ⇒ 所以「开局已维修」等价于**开局把维修进度写成 4**，不需要绕任何机制；
    ///   · 暗格物品停在 `EmporiumEntry.Instance.stashHolderElement`（`HiddenStashHelper.Holder`）里，
    ///     桶内物品要进的是它 `contentWindow.child` 那个库存（`GetParentWithIdentifier("dumping_ground_stash")`）。
    ///
        /// 设计上刻意**不重造**任何东西：维修门槛、容量（原版 8×8，本特质只把它扩容为 10×10）、
        /// 放不进去时的原版判定，全部沿用官方。
        ///
    /// 2026-12-18 owner 定稿：暗格扩容为 **10×10**；文案同步为「初始解锁垃圾场暗格，并使其扩容为 10×10」。
    ///
    /// ⚠ 2026-12-25 玩家反馈（魔笛手 + 垃圾管道 + 小窝特性扩展 Reborn (3853247628) 的「精工扩舱」）：
    ///   对方 mod 可以把 hidden stash 扩到比垃圾桶更大。我方扩容从此改成「**只涨不缩**」——
    ///   只把比目标小的暗格扩到目标（垃圾桶库存形状，10×10 或升级后 17×10），绝不把已被别人
    ///   扩大的暗格缩回去；否则对方的 `GameItem.ValidateShapeState` Postfix 会再恢复它的尺寸，
    ///   暗格大小就在两边钩子之间来回跳。
    /// </summary>
    internal static class TrashChute
    {
        internal const string StashId = "dumping_ground_stash";
        internal const string StashTag = "HIDDEN_STASH_TAG";
        internal const string RepairInt = "HIDDEN_STASH_REPAIR_COUNT_INT";
        internal const string LootedTag = "HIDDEN_STASH_LOOTED_TAG";
        internal const int RepairsNeeded = 4;      // = HiddenStashHelper.REPAIR_SCRAP_NEEDED

        /// <summary>垃圾场暗格的扩容尺寸（原版 8×8；owner 2026-12-18 定 10×10）。</summary>
        internal const int StashWidth = 10;
        internal const int StashHeight = 10;

        /// <summary>「已把暗格解锁并清掉已搜刮标记」的一次性标记。</summary>
        private const string InitOnceKey = "dsp_trash_chute_stash_init";

        /// <summary>
        /// 右键菜单「倾倒」的**绑定判据**：点的这件东西是不是就是垃圾桶这**一个实体**。
        ///
        /// ⚠ 2026-12-14 owner：「不该是垃圾桶这个实体吗？倾倒绑定在哪了？」
        ///   以前建行只看特质（`needDump = TrashChute.Active`），于是**任何物品**右键都会出现「倾倒」，
        ///   点别的物品再靠 `DumpFromMenu` 里的 `ReferenceEquals` 静默返回 —— 行挂了但「点了没反应」，
        ///   玩家反馈的「看不见倾倒 / 点了没用」大多源自这里。
        ///   现在建行时就按「点的东西 == `EmporiumEntry.trashcan`」判定，只在垃圾桶上出现；
        ///   而 `trashcan` 是 `AddAlwayItems()` 每次重建都会重赋的**活字段**。
        /// </summary>
        internal static bool IsTrashcanItem(GameItem item)
        {
            if (item == null) return false;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return false;
                if (entry.trashcan != null && ReferenceEquals(item, entry.trashcan)) return true;

                // ⚠ 2026-12-14 玩家两次报「垃圾桶没有倾倒键」（多 mod 环境）。
                //   身份比对用的是对 `EmporiumEntry.trashcan` 这个**活字段**的引用比较；
                //   `AddAlwayItems()` 每次重建都会重赋这个字段，而右键菜单里拿到的可能是
                //   **重建前的旧实例**（别的 mod 重建垃圾桶时尤其容易）。这时引用比较失败，
                //   倾倒行就按设计不出现 —— 玩家看到的就是「没有倾倒键」。
                //   兜底：同一局只有一只垃圾桶，标识相同就认它；并记一条真警告，
                //   好区分「引用没对上」和「根本没这个特质 / 右键错了东西」。
                if (entry.trashcan != null && !string.IsNullOrEmpty(item.identifier)
                    && string.Equals(item.identifier, entry.trashcan.identifier, StringComparison.Ordinal))
                {
                    if (_fallbackWarned.Add(item.identifier))
                    {
                        Debug.LogWarning(Plugin.LogTag + " 垃圾管道：垃圾桶实例引用没对上（可能被别人重建过），"
                                         + "按标识 \"" + item.identifier + "\" 兜底认作垃圾桶");
                    }
                    return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>「标识兜底」的一次性警告集合（真警告，不走 DiagSwitch）。</summary>
        private static readonly System.Collections.Generic.HashSet<string> _fallbackWarned =
            new System.Collections.Generic.HashSet<string>();


        internal static bool Active
        {
            get { try { return StartingOptions.Has(StartingOptions.PerkOnDump); } catch { return false; } }
        }

        /// <summary>右键菜单行（由 `SharedCigarette` 的菜单构建器挂上去，底下的点击分发也在那儿）。</summary>
        internal const string DumpButtonName = "nodeButtonTrashDump";
        internal static RichTextElement DumpButton;

        // ---------------------------------------------------------------- ① 开局已维修

        private static bool _loggedRepair;

        /// <summary>
        /// 把暗格修到「已维修」：维修进度写成 4 + 清掉「已被搜刮」标记。
        /// 幂等：已经是 4 就什么都不做。挂在 `StoreStation.StartDay` 的 Postfix 上 ——
        /// 换天必然经过它，所以**新开局、读档、以及「中途才拿到特质」三种情况都被覆盖**，
        /// 而且暗格被拆/被卖后重新出现也会自动修好。
        /// </summary>
        internal static void EnsureStashRepaired(string reason)
        {
            if (!Active) return;
            try
            {
                // 2026-12-18 玩家 Repulse：「开垃圾管道时进垃圾场没有暗格」。
                // 根因：原版暗格要先被**随机发现**（拾荒后的 HiddenStashHelper.RollDiscovery → Discover），
                // 没发现前 `PlayerStore.dumpingGroundStashFound == false`、Holder 里也没有暗格物品；
                // 我们以前只 FindStash() 找「已经存在」的暗格并修它 → 找不到就直接 return ⇒
                // 文案承诺的「初始解锁垃圾场暗格」从没真正发生过。
                // 现在：带的特质且还没发现 → 调原版 Discover()（造暗格、放进 Holder 或垃圾场地面、
                // 把 dumpingGroundStashFound 置 true）。之后进垃圾场时原版 OnArriveDumpingGround
                // 会把它从 Holder 铺到地面（DumpingGroundLocation.Arrive 里调）。
                try
                {
                    var store = PlayerStore.Instance;
                    if (store != null && !store.dumpingGroundStashFound && FindStash() == null)
                    {
                        bool discovered = HiddenStashHelper.Discover();
                        DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：初始化垃圾场暗格 Discover=" + discovered
                                  + "（" + reason + "）");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(Plugin.LogTag + " 垃圾管道：发现暗格失败 " + ex.Message);
                }

                var stash = FindStash();
                if (stash == null) return;

                int before = 0;
                try { before = stash.GetTagReadonly(RepairInt).GetInt(); } catch { }
                if (before < RepairsNeeded)
                {
                    stash.ModifyTag(RepairInt, delegate (TagState s) { s.Enable().SetInt(RepairsNeeded); });
                }
                // ⚠ 2026-12-11 玩家「Ain't Got Nobody」：垃圾管道导致垃圾场暗格**每天刷新物资**。
                //   根因：这段以前挂在换天上、而且**每天都**清 `HIDDEN_STASH_LOOTED_TAG`
                //   （= 这个暗格已被搜刮）。清掉它 = 原版认为暗格又没被搜过 ⇒ 每天重新发一份物资。
                //   现在改成**一次性**：只在本存档第一次解锁时清掉，之后绝不再动这个标记。
                try
                {
                    bool inited = false;
                    try { inited = ModData.GetBool(InitOnceKey, false); } catch { }
                    if (!inited)
                    {
                        if (stash.IsTag(LootedTag)) stash.DisableTag(LootedTag);
                        try { ModData.SetBool(InitOnceKey, true); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：首次解锁垃圾场暗格（已清「已搜刮」标记，之后不再刷新）");
                    }
                }
                catch { }
                // 立刻把窗口的锁解开（原版 ApplyRepairState 是 private，我们在 onLoaded 之外补一次）
                try
                {
                    if (stash.contentWindow != null) stash.contentWindow.isLocked = false;
                }
                catch { }

                // 2026-12-22 owner 定稿：「初始解锁垃圾场暗格，且其大小会被扩容至与垃圾桶一致」——
                // 原版垃圾桶 10×10；买了垃圾场扩容（TRASHCAN_UPGRADE）后是 17×10。
                // 所以暗格目标尺寸跟着**当前**垃圾桶的库存形状走（拿不到垃圾桶时退回 10×10）。
                //
                // ⚠ 2026-12-25 玩家反馈（魔笛手 + 垃圾管道 + 小窝特性扩展 Reborn (3853247628) 的
                //   「精工扩舱」）：对方 mod 的「精工扩舱」能把 hidden stash 扩得比垃圾桶还大
                //   （暗格被扩到比 10×10/17×10 更大）。以前这里只要 shape != target 就
                //   SetShape(targetW, targetH)，于是 StartDay/BeginDay/OpenShutter/OnArriveDumpingGround/
                //   UpgradeTrashcan/InitStash/读档 每一次都会把暗格缩回 10×10；对方的
                //   `GameItem.ValidateShapeState` Postfix 又恢复成它的尺寸 ⇒ 暗格大小不停变化。
                //   现在改走 ApplyTargetShape 的「**只涨不缩**」：只有暗格两维都 ≤ 目标、且至少
                //   一维更小时才扩；任一维已大于目标（说明别的 mod 已经把暗格扩得比垃圾桶更大）
                //   就什么都不做，只记一条诊断日志。
                // 幂等：已经一致就不碰；扩容只多出格子，已摆物品位置不变。
                try
                {
                    var inv = stash.contentWindow != null
                        ? stash.contentWindow.child as GameGridInventory
                        : null;
                    if (inv != null)
                    {
                        GetTargetShape(out int targetW, out int targetH);
                        ApplyTargetShape(inv, targetW, targetH, reason);
                    }
                }
                catch (Exception ex2)
                {
                    Debug.LogWarning(Plugin.LogTag + " 垃圾管道：暗格扩容失败 " + ex2.Message);
                }

                if (!_loggedRepair)
                {
                    _loggedRepair = true;
                    DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：垃圾场暗格已就绪（维修 " + before + " → "
                                   + RepairsNeeded + "，解锁）" + "（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 垃圾管道：初始化暗格失败 " + e.Message);
            }
        }

        /// <summary>目标尺寸：当前垃圾桶的库存形状（拿不到垃圾桶时退回 10×10）。供 EnsureStashRepaired
        /// 和 InitStashResizePatch 共用，保证两处口径永远一致。</summary>
        /// <remarks>
        /// ⚠ 2026-12-25：优先走活的垃圾桶库存 `TrashInv.Live`（活引用优先、缓存兜底）拿 inventoryShape；
        ///   `EmporiumEntry.trashcanInvElement` 只是造桶那一刻写一次的缓存，读档/重建后可能还指着
        ///   上一局的旧实例/旧尺寸。取值顺序：Live → trashcanInvElement → 10×10。
        /// </remarks>
        private static void GetTargetShape(out int targetW, out int targetH)
        {
            targetW = StashWidth;
            targetH = StashHeight;
            try
            {
                var entry = EmporiumEntry.Instance;
                // TrashInv.Live 返回的是 GameInventory（不一定是网格库存），这里要 inventoryShape，先转成 GameGridInventory。
                var live = TrashInv.Live(entry) as GameGridInventory;
                var ts = live != null ? live.inventoryShape : null;
                if (ts == null || ts.width <= 0 || ts.height <= 0)
                {
                    // Live 拿不到时的兜底：退回造桶时写一次的缓存。
                    var tc = entry != null ? entry.trashcanInvElement : null;
                    ts = tc != null ? tc.inventoryShape : null;
                }
                if (ts != null && ts.width > 0 && ts.height > 0) { targetW = ts.width; targetH = ts.height; }
            }
            catch { }
        }

        /// <summary>「暗格已比垃圾桶目标更大」的一次性诊断标记（只记一条，别刷屏）。</summary>
        private static bool _loggedStashLargerThanTarget;

        /// <summary>
        /// 把暗格形状对齐到目标尺寸，口径是「**只涨不缩**」（2026-12-25 玩家反馈起）：
        ///   · shape == null：照旧直接 SetShape(targetW, targetH)；
        ///   · 两维都 ≤ 目标、且至少一维更小：SetShape 到目标（只多出格子，已摆物品位置不变）；
        ///   · 两维都等于目标：什么都不做；
        ///   · 任一维 &gt; 目标：别的 mod（如 Reborn (3853247628) 的「精工扩舱」）已经把 hidden stash
        ///     扩得比垃圾桶还大 —— **保持原样，绝不缩回去**，只记一条诊断日志。
        ///
        /// 以前两处调用都是「只要 shape != 目标就 SetShape」，会把对方的扩容缩回 10×10；对方的
        /// `GameItem.ValidateShapeState` Postfix 又恢复 → 暗格大小来回跳。现在两处共用本方法，
        /// 避免口径漂移。返回是否真的调用了 SetShape。
        /// </summary>
        private static bool ApplyTargetShape(GameGridInventory inv, int targetW, int targetH, string reason)
        {
            if (inv == null) return false;
            var shape = inv.inventoryShape;
            if (shape == null)
            {
                inv.SetShape(targetW, targetH);
                DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：垃圾场暗格已扩容为 "
                          + targetW + "×" + targetH + "（原 shape 为空，" + reason + "）");
                return true;
            }
            if (shape.width > targetW || shape.height > targetH)
            {
                if (!_loggedStashLargerThanTarget)
                {
                    _loggedStashLargerThanTarget = true;
                    DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：垃圾场暗格 " + shape.width + "×" + shape.height
                              + " 已大于目标 " + targetW + "×" + targetH
                              + "（可能被别的 mod 扩容），保持不缩（" + reason + "）");
                }
                return false;
            }
            if (shape.width == targetW && shape.height == targetH) return false;
            if (shape.width <= targetW && shape.height <= targetH)
            {
                inv.SetShape(targetW, targetH);
                DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：垃圾场暗格已扩容为 "
                          + targetW + "×" + targetH + "（与垃圾桶一致，" + reason + "）");
                return true;
            }
            return false;
        }

        /// <summary>玩家可见提示（取不到文案就静默，不影响功能）。</summary>
        private static void NotifyPlayer(string key)
        {
            try
            {
                string msg = Txt.Get(key);
                if (string.IsNullOrEmpty(msg) || msg == key) return;
                StoreUIManager.Instance?.Notify(msg);
            }
            catch { }
        }

        /// <summary>
        /// 在官方的「暗格停放处」（Holder）或垃圾场地面（afterhourInventory）里找出暗格物品
        /// （按 `HIDDEN_STASH_TAG` 认，不按名字）。
        /// ⚠ 2026-12-18：`HiddenStashHelper.OnArriveDumpingGround()` 会在进垃圾场时把暗格从 Holder
        ///   移到地面；以前这里只搜 Holder ⇒ 人在垃圾场时 FindStash 返回 null（倾倒/修复都会误判）。
        /// </summary>
        private static GameItem FindStash()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return null;

                for (int pass = 0; pass < 2; pass++)
                {
                    var inv = pass == 0 ? entry.stashHolderElement : entry.afterhourInventory;
                    if (inv == null) continue;

                    // 先看直接子项，再递归（暗格可能被摆进某个容器/地面网格里）
                    try
                    {
                        var direct = inv.childItems;
                        if (direct != null)
                        {
                            for (int i = 0; i < direct.Count; i++)
                            {
                                var it = direct[i];
                                if (it == null) continue;
                                try { if (it.IsTag(StashTag)) return it; } catch { }
                            }
                        }
                    }
                    catch { }

                    try
                    {
                        var all = GraphUtils.FindAllChildrenType<GameItem>(inv);
                        if (all != null)
                        {
                            for (int i = 0; i < all.Count; i++)
                            {
                                var it = all[i];
                                if (it == null) continue;
                                try { if (it.IsTag(StashTag)) return it; } catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        [HarmonyPatch(typeof(StoreStation), nameof(StoreStation.StartDay))]
        internal static class StartDayRepairPatch
        {
            private static void Postfix() { EnsureStashRepaired("换天"); }
        }

        /// <summary>
        /// ⚠ 2026-12-13 玩家「垃圾管道用不了」：修复只挂在 `StartDay` 上，
        ///   若游戏生成/摆放暗格晚于那次调用，暗格就一直停在**未维修（锁着）**状态，
        ///   玩家右键「倾倒」也搬不进去（`mayInventoryAddItemFunc` 会拒绝）。
        ///   这里补两个更靠后的自愈点：真换天（BeginDay）与开门（OpenShutter）。
        ///   整个 `EnsureStashRepaired` 是幂等的，多跑不会重复发放。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayRepairPatch
        {
            private static void Postfix() { EnsureStashRepaired("换天·BeginDay"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OpenShutter))]
        internal static class OpenShutterRepairPatch
        {
            private static void Postfix() { EnsureStashRepaired("开门"); }
        }

        /// <summary>
        /// 2026-12-21 cinder4kimo：垃圾管道暗格「第一天 8×8、第二天 10×10、第三天又 8×8」。
        /// 根因：原版 SaveManager 不保存 contentWindow 的 inventoryShape —— 读档/重建暗格时
        /// `DirectoryMaster.Item("dumping_ground_stash")` 造出的是原版 8×8；我们只把扩容挂在
        /// StartDay/BeginDay/OpenShutter，**读档后、以及第一次到达垃圾场（暗格此刻才从 Holder 摆到地面）**
        /// 都会被 8×8 覆盖。这里在原版 OnArriveDumpingGround 之后补一次扩容（幂等）。
        /// 读档后由 `Plugin.HandleGameLoaded` 直接调 `EnsureStashRepaired("读档")`。
        /// </summary>
        [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.OnArriveDumpingGround))]
        internal static class ArriveDumpingGroundRepairPatch
        {
            private static void Postfix() { EnsureStashRepaired("到达垃圾场"); }
        }

        /// <summary>
        /// 2026-12-22 owner：「购买了垃圾桶扩容之后，这个垃圾场暗格还会因为这个特质而再次变大」——
        /// 原版 UpgradeTrashcan 把垃圾桶从 10×10 改成 17×10 后，立刻把暗格也扩到一样大。
        /// </summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.UpgradeTrashcan))]
        internal static class UpgradeTrashcanResizePatch
        {
            private static void Postfix() { EnsureStashRepaired("垃圾桶扩容"); }
        }

        /// <summary>
        /// 2026-12-22 cinder4kimo 复查：「第一天 8×8、第二天 10×10、第三天又 8×8」—— 真根因不是
        /// 扩容没跑，是扩容跑得**不够早**。暗格的格子数（`contentWindow.child` 这个 GameGridInventory
        /// 的 `inventoryShape`）只在它被**新建**的那一刻定下来，而新建永远且只经过同一个出口：
        /// `ShipSystemDirectory.HiddenStash()`（固定 `CreateInventoryWindow(8, 8)`）→
        /// `HiddenStashHelper.InitStash(stash, window, inventory)`。游戏里至少三条路径会走到这个出口：
        ///   ① 开局/特质中途生效后的首次 `Discover()`（`EnsureStashRepaired` 内部调）；
        ///   ② `OnArriveDumpingGround()` 在 Holder 里找不到暗格时的兜底
        ///      （原版自己有一行 `LogWarning("...no stash in the holder, a new one is given")`，
        ///      说明 Holder 丢失暗格引用这件事原版自己也认为是异常分支，但它确实会发生）；
        ///   ③ 读档：`StoreState.DecodeSaveItem` → `SaveManager.DecodeNodes` → 对存档里的
        ///      `dumping_ground_stash` 节点重新 `DirectoryMaster.Item(identifier)`。
        ///      之后 `DecodeNodesInternal` 会把 `itemState`/`itemShape` 等字段整体覆盖成存档值，
        ///      但那覆盖的是 GameItem 自己的标签/外形，**不碰** `contentWindow.child.inventoryShape`
        ///      ——inventoryShape 是另一个对象（GameGridInventory）的字段，读档不会救它，新建出来
        ///      多大就是多大，一直是原版 8×8。
        /// 以前只在 StartDay/BeginDay/OpenShutter/OnArriveDumpingGround 的 Postfix 和读档完成这些
        /// **事后**时机里补扩容：覆盖得到上面三条路径，但「补」永远是在新建之后的下一次时机，
        /// 到底能不能在玩家看到暗格之前跑完，取决于具体是哪条路径、哪些 Postfix 当时有没有触发
        /// ——这就是「这次又没赶上」的玩家可见窗口，对应 cinder4kimo 报的"有时候还是 8×8"。
        /// 现在直接在 InitStash 上补 Postfix：这是上面三条路径**唯一的共同出口**，在暗格对象刚造出来、
        /// 任何界面都还没机会读它的那一刻就把 shape 定下来，不依赖"后面还有没有另一次时机来补"，
        /// 不存在时序竞争。StartDay/BeginDay/OpenShutter/OnArriveDumpingGround/UpgradeTrashcan/读档
        /// 那几处 EnsureStashRepaired 调用原样保留，继续兜底维修进度、首次解锁、跟随垃圾桶扩容升级。
        ///
        /// ⚠ 2026-12-25：这里的 SetShape 和 EnsureStashRepaired 里的一样，改走 `ApplyTargetShape`
        ///   的「只涨不缩」口径 —— Reborn (3853247628) 的「精工扩舱」可以把 hidden stash 扩得比
        ///   垃圾桶更大；若我们仍按「!= 目标就 SetShape」缩回 10×10，对方的 `ValidateShapeState`
        ///   Postfix 又会改回它的尺寸，暗格大小就会不停变化。现在只要暗格任一维大于目标就不碰它。
        /// </summary>
        [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.InitStash))]
        internal static class InitStashResizePatch
        {
            private static void Postfix(GameItem stash, PixelWindow window, GameInventory inventory)
            {
                if (!Active) return;
                try
                {
                    var inv = inventory as GameGridInventory;
                    if (inv == null) return;
                    GetTargetShape(out int targetW, out int targetH);
                    ApplyTargetShape(inv, targetW, targetH, "InitStash，新建出口");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 垃圾管道：InitStash 扩容失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 倾倒

        /// <summary>
        /// 右键「倾倒」：把垃圾桶里的东西全搬进官方的垃圾场暗格。
        ///
        /// 判据（都能在现装 DLL 里核到）：
        ///   · 暗格库存 = `stash.contentWindow.child as GameInventory`，其 `identifier` 是 `dumping_ground_stash`；
        ///   · 暗格只收「已维修」状态的东西（`mayInventoryAddItemFunc` 里卡 `IsRepaired`）——
        ///     我们已经在 ① 里把它修好了。
        ///
        /// ⚠ 2026-12-18 owner 两条 bug：
        ///   ① 「刮刮乐在被垃圾管道特性倾倒时会回到柜台而非消失」——根因是这里用
        ///      `GraphUtils.EmporiumTryAdd`：它先试暗格，放不下就沿 `GetStoreSpillChain()`
        ///      依次喷到后仓 / 主物品栏 / 展示柜 / 前柜，最后才销毁 ⇒ 暗格满时东西回了柜台。
        ///      现在只调 `GraphUtils.TryAcceptAll(stashInv, it)`，**只进暗格**，不走上货回退链；
        ///      进不去的按「倒进垃圾场」处理（连同内容一起销毁），不会再回柜台。
        ///   ② 「垃圾管道的倾倒会使容器内容物到容器外暗格内」——根因是用
        ///      `GraphUtils.FindAllChildrenType<GameItem>(trashInv)` 把**容器里的东西也逐件搬**，
        ///      于是容器留在桶里、内容被拆进暗格。现在只搬垃圾桶的**直接子物品**（`childItems`），
        ///      容器整体搬走、内容物留在容器里。
        ///
        /// 安全边界：逐件搬，一次最多 64 件防死循环；走私暗格及其内容照旧不搬。
        /// </summary>
        internal static void DumpFromMenu(GameItem trashcan)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                // 只认垃圾桶：点到别的物品时什么都不做。
                // ⚠ 2026-12-16 深审 P1：这里以前只认 `ReferenceEquals(trashcan, entry.trashcan)`，
                //   而**建行**判据（`IsTrashcanItem`）已有 identifier 兜底（认重建前的旧桶实例）。
                //   两边口径不一致 ⇒ 行出现了、点下去静默 return —— 玩家报的「有倾倒键但点了没反应」。
                //   现在统一走同一个判据（它内部本来就用 `TrashInv.Live`，收旧实例是安全的）。
                if (!IsTrashcanItem(trashcan)) return;

                EnsureStashRepaired("倾倒前");

                var stash = FindStash();
                if (stash == null)
                {
                    // ⚠ 2026-12-13 玩家「垃圾管道用不了」：这里以前只写 DiagSwitch（默认关闭），
                    //   玩家点「倾倒」看到的就是「什么都没发生」。改成玩家可见提示。
                    Debug.LogWarning(Plugin.LogTag + " 垃圾管道：找不到垃圾场暗格，本次倾倒取消");
                    NotifyPlayer("dsp_trash_chute_no_stash");
                    return;
                }
                GameInventory stashInv = null;
                try { stashInv = stash.contentWindow != null ? stash.contentWindow.child as GameInventory : null; }
                catch { }
                if (stashInv == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 垃圾管道：暗格库存取不到，本次倾倒取消");
                    NotifyPlayer("dsp_trash_chute_no_stash");
                    return;
                }

                // ⚠ 2026-12-14：改用活引用（`trashcanInvElement` 是写一次的旧缓存，读档后会指向上一局的库存）
                var trashInv = TrashInv.Live(entry);
                if (trashInv == null) return;

                // ⚠ 只取**直接子物品**：容器要整体搬（内容物跟着容器走），不能把内容拆出来。
                List<GameItem> items = null;
                try { items = trashInv.childItems; } catch { }
                if (items == null || items.Count == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：垃圾桶是空的，无需倾倒");
                    return;
                }

                // 先拷一份：搬/销毁过程中 childItems 会变，直接遍历原表会漏件或抛异常。
                var snapshot = new List<GameItem>(items);

                int moved = 0, dumped = 0, skipped = 0;
                for (int i = 0; i < snapshot.Count && moved + dumped < 64; i++)
                {
                    var it = snapshot[i];
                    if (it == null) continue;
                    try
                    {
                        // ⚠ 2026-12-11 审计：**走私暗格本体及其内容不搬**。
                        //   原版 `ClearTrash` 的保留判据 `IsKeptInTrash`（PlayerStore.cs:2083-2090）
                        //   认的就是 `smuggler_bay_mod`（本体或父级）。倾倒语义相同，必须同样保留，
                        //   否则「走私垃圾桶 + 垃圾管道」同时选时，一点倾倒就把整个走私暗格搬进垃圾场暗格。
                        bool kept = false;
                        try { kept = it.IsID("smuggler_bay_mod"); } catch { }
                        if (!kept)
                        {
                            try
                            {
                                kept = GraphUtils.FindParentType(it,
                                    (GameItem parent) => parent.IsID("smuggler_bay_mod")) != null;
                            }
                            catch { }
                        }
                        if (kept) { skipped++; continue; }

                        // 只进暗格，不走上货回退链（否则暗格满时会喷回柜台）
                        try { GraphUtils.TryAcceptAll(stashInv, it); } catch { }
                        if (ReferenceEquals(it.parentInventory, stashInv)) { moved++; continue; }

                        // 暗格放不下：按「倒进垃圾场」处理 —— 连同内容一起销毁，不能再回柜台。
                        DestroyDumped(it);
                        dumped++;
                    }
                    catch { }
                }

                if (skipped > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 垃圾管道：跳过走私暗格及其内容 " + skipped + " 件");
                }
                Debug.Log(Plugin.LogTag + " 垃圾管道：倾倒 → 垃圾场暗格 " + moved + " 件"
                          + (dumped > 0 ? "（暗格已满，" + dumped + " 件倒掉）" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 垃圾管道：倾倒失败 " + e.Message);
            }
        }

        /// <summary>
        /// 暗格放不下的「倾倒」处理：先销毁容器里的内容，再销毁容器本身。
        /// `GameItemElement.Destroy()` 只摘自己、不处理 contentWindow 里的子物品；
        /// 直接 Destroy 容器会把子物品留成孤儿，所以这里先递归销毁再销毁本体。
        /// </summary>
        private static void DestroyDumped(GameItem item)
        {
            if (item == null) return;
            try
            {
                var children = GraphUtils.FindAllChildrenType<GameItem>(item);
                if (children != null)
                {
                    for (int i = 0; i < children.Count; i++)
                    {
                        var child = children[i];
                        if (child == null || ReferenceEquals(child, item)) continue;
                        try { child.Destroy(); } catch { }
                    }
                }
            }
            catch { }
            try { item.Destroy(); } catch { }
        }
    }
}
