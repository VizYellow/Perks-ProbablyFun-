using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 没有垃圾（-2）：垃圾桶被改造成走私暗格 —— 盘查**不能搜它**。
    ///
    /// 原版流程（ContrabandHelper）：
    ///   StartInspection 扫 invElement / front / back / showcase / hiddenElement / **trashInvElement**，
    ///   对每个直接子物件调用 RecursiveInspect：
    ///     RecursiveInspect(item):
    ///        if (IsBlockSearchContainer(item)) { 内容只记 concealed（不没收）; return; }
    ///        if (InspectItem(item)) contraband.Add(item);
    ///        再对 FindChildrenType&lt;GameItem&gt;(item) 递归
    ///   而原版 IsBlockSearchContainer 只认 ITEM_HIDDEN_TAG 与 id ∈ {smuggler_bay, smuggler_bay_mod, smuggler_bay_mini}。
    ///   我们是把**原版垃圾桶**（id 仍是 trashcan）改造成暗格的，所以它一直被当普通容器搜。
    ///
    /// 两道补丁一起上（缺一不可）：
    ///   1) Postfix IsBlockSearchContainer —— 垃圾桶本体被判为「阻断搜索」→ 内容只记 concealed，不没收；
    ///   2) Prefix RecursiveInspect —— 直接把「在垃圾桶作用域里」的东西整棵跳过
    ///      （覆盖那些还没被移进桶里、正躺在 trashInvElement 槽里的物件）。
    /// </summary>
    internal static class NoTrashInspection
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        /// <summary>这件东西是不是在（改造后的）垃圾桶作用域里：桶本体、桶里的格子、或格子里的东西。</summary>
        private static bool InTrashScope(GameItem item)
        {
            if (item == null) return false;
            var entry = EmporiumEntry.Instance;
            if (entry == null) return false;

            var can = entry.trashcan;
            // ⚠ 2026-12-14：这里原来用 `entry.trashcanInvElement`（只在造桶那一刻写一次的缓存，
            //   唯一写入点 `MiscItemDirectory.cs:997`）。读档/重建垃圾桶后它指向上一局的旧库存，
            //   于是 `ReferenceEquals(inv, canInv)` 永远不成立 ⇒ 走私暗格的盘查豁免在最需要它的
            //   场合（读档后的存档）静默失效，玩家的桶会被搜、被没收。改走活引用。
            var canInv = TrashInv.Live(entry);
            if (can != null && ReferenceEquals(item, can)) return true;

            var inv = item.parentInventory;
            int guard = 0;
            while (inv != null && guard++ < 32)
            {
                if (canInv != null && ReferenceEquals(inv, canInv)) return true;
                GameItem owner = null;
                try { owner = inv.GetParentItem(); } catch { }
                if (owner == null) break;
                if (can != null && ReferenceEquals(owner, can)) return true;
                inv = owner.parentInventory;
            }
            return false;
        }

        /// <summary>垃圾桶本体 = 阻断搜索的容器（内容记为 concealed，不会被没收）。</summary>
        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.IsBlockSearchContainer))]
        internal static class BlockSearchPatch
        {
            private static void Postfix(GameItem gameItem, ref bool __result)
            {
                if (__result || gameItem == null || !Active) return;
                try
                {
                    if (!InTrashScope(gameItem)) return;
                    __result = true;
                    DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：盘查把垃圾桶当成暗格（不搜、不没收）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 没有垃圾：暗格判定失败 " + e.Message);
                }
            }
        }

        /// <summary>兜底：递归搜到垃圾桶作用域里的任何东西都整棵跳过。</summary>
        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.RecursiveInspect))]
        internal static class RecursiveInspectPatch
        {
            private static bool Prefix(GameItem gameItem)
            {
                if (gameItem == null || !Active) return true;
                try
                {
                    if (!InTrashScope(gameItem)) return true;
                    DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：跳过搜查 " + gameItem.identifier + "（在垃圾桶暗格里）");
                    return false;      // 不搜、不记 concealed、不没收
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 没有垃圾：跳过搜查失败 " + e.Message);
                    return true;
                }
            }
        }
    }
}
