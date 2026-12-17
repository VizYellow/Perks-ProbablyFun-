using System;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 垃圾桶库存的**唯一取法**（活引用优先）。
    ///
    /// ⚠ 2026-12-14 玩家「無垢」的排查结论（已由反编译复核，属实）：
    ///
    ///   `EmporiumEntry.trashcanInvElement` 是一个 **只在造桶那一刻写一次的缓存**
    ///   —— 全工程唯一的写入点是 `MiscItemDirectory.Trashcan()`
    ///   （反编译 `MiscItemDirectory.cs:997`：`EmporiumEntry.Instance.trashcanInvElement = gridInventory;`），
    ///   此后**没有任何刷新点**。而垃圾桶物件本身会在读档 / 换场景 / 重建时被重新造出来
    ///   （`EmporiumEntry.AddAlwayItems()`，`EmporiumEntry.cs:1126`：`trashcan = DirectoryMaster.Item("trashcan");`），
    ///   新的 `GameGridInventory` 挂在**新物品**的 `contentWindow.child` 上，缓存那个还是**上一局的旧实例**。
    ///   拿到旧实例去枚举 → 看到的是旧桶（通常是空的）⇒ 玩家看到的就是「清桶没反应 / 过滤器没挂上」。
    ///
    ///   原版自己**从不**用这个缓存做遍历，只拿它做 `!= null` 的存在性判断；
    ///   真正遍历用的是物品：`PlayerStore.ClearTrash()`（`PlayerStore.cs:1996`）
    ///   `GraphUtils.FindAllChildrenType<GameItem>(EmporiumEntry.Instance.trashcan)`。
    ///
    /// 所以本项目统一口径：**一律走 `Live`（活引用），缓存只当兜底**。
    /// 三处判定（清桶服务 / 没有垃圾的过滤器 / 走私暗格的盘查判定）都改用这里，
    /// 不要再各写一份 `entry.trashcanInvElement`。
    /// </summary>
    internal static class TrashInv
    {
        /// <summary>
        /// 当前真正的垃圾桶库存：优先 `trashcan.contentWindow.child`（活引用），
        /// 取不到才退回缓存 `trashcanInvElement`（老存档 / 极早期时序）。
        /// </summary>
        internal static GameInventory Live(EmporiumEntry entry)
        {
            if (entry == null) return null;
            try
            {
                var win = entry.trashcan != null ? entry.trashcan.contentWindow : null;
                if (win != null && win.child is GameInventory live) return live;
            }
            catch { }
            try { return entry.trashcanInvElement; } catch { return null; }
        }

        /// <summary>无参版本：自己取 `EmporiumEntry.Instance`。</summary>
        internal static GameInventory Live()
        {
            try { return Live(EmporiumEntry.Instance); } catch { return null; }
        }

        /// <summary>
        /// 垃圾桶里的东西：**照原版口径**从垃圾桶物品往下遍历
        /// （`PlayerStore.ClearTrash` 就是这么做的），这样即使缓存失效也一定能看到真东西。
        /// 拿不到物品时退回库存节点遍历。
        /// </summary>
        internal static System.Collections.Generic.List<GameItem> Items(EmporiumEntry entry)
        {
            try
            {
                var can = entry != null ? entry.trashcan : null;
                if (can != null)
                {
                    var fromItem = GraphUtils.FindAllChildrenType<GameItem>(can);
                    if (fromItem != null) return fromItem;
                }
            }
            catch { }

            try
            {
                var inv = Live(entry);
                if (inv != null) return GraphUtils.FindAllChildrenType<GameItem>(inv);
            }
            catch { }

            try
            {
                var inv2 = Live(entry);
                if (inv2 != null) return inv2.childItems;
            }
            catch { }

            return null;
        }

        internal static System.Collections.Generic.List<GameItem> Items()
        {
            try { return Items(EmporiumEntry.Instance); } catch { return null; }
        }
    }
}