using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 报亭：报纸统一放到「**顾客来卖东西**」那个位置 —— 即 **前柜** `EmporiumEntry.frontInvinvElement`。
    ///
    /// owner 判定标准原话：「顾客来卖东西放的位置是哪里，就是哪个位置」。
    /// 证据（`D:\psmod\_dump\game`，0.46D 反编译）：
    ///   ① `PlayerStore.TryAddDirectSellingItemToTable(string identifier, …)`（PlayerStore.cs:2530-2538）
    ///      前柜满了时的日志是 `"front counter full, offer skipped"` → 它投放的目标就是**前柜**；
    ///   ② 同一个函数被原版用来把「**某个顾客要卖给你的东西**」摆上柜：
    ///      `StoreClientListMinor.cs:871` → `TryAddDirectSellingItemToTable("nuclear_waste", isOwend: true)`；
    ///   ③ `EmporiumEntry.frontInvinvElement = new GameGridInventory(18, 4)`（EmporiumEntry.cs:212）
    ///      —— 18×4 的这一条。
    ///   排除项（都不是「顾客卖货」的位置）：
    ///      · `invElement`（24×10，EmporiumEntry.cs:258）= 店内主格/地板 —— **上一版放这里，owner 说错了**；
    ///      · `backInvinvElement`（18×4，:265）= 后柜，原版 `GetBackInvItems()`(:1073) 供玩家自己卖货给客人；
    ///      · `afterhourInventory`（12×9，:1954）= 店外/打烊后脚下的地面（面板标签就叫 `"ground"`，:1967）。
    ///
    /// **玩家视角的说法**：柜台最前面那一条 —— 顾客面对面站着、把货摊上来给你挑的那一排柜面（「前台柜面上」）。
    ///
    /// 做法：两处报纸都**复用原版这个函数**，不再自己造轮子
    ///   · 原版每天早上那份：本来就是走 `TryAddDirectSellingItemToTable` 上前柜 ——
    ///     所以我们**不再拦它**（上一版加的 Prefix 把它改到 invElement，已删）；
    ///   · 报亭每晚送的那 n 份：也调这同一个函数 → 与「顾客卖货」完全同一个位置、同一套落位/朝向规则。
    ///
    /// 原则不变：放不下就返回 false，调用方据此不计数、并把孤儿销毁（不丢物品），
    /// **绝不**自作主张换到别的容器。
    /// </summary>
    internal static class NewspaperStandPlacement
    {
        /// <summary>
        /// 把一份报纸放到「顾客卖货」那个位置（前柜）。返回是否真的放下了。
        /// ⚠ 2026-12-20：先 `GraphUtils.CanAccept` 确认前柜有这个物品的合法槽位，再调原版
        /// `TryAddDirectSellingItemToTable(GameItem)` —— 那个重载走 `TryAcceptAllOrDestroy`，
        /// 前柜放不下时会把报纸**销毁**（返回 false 也没法再兜底）。这里没槽位就直接 false，
        /// 让调用方把报纸转放店内主格，绝不吞。
        /// </summary>
        internal static bool PlaceOnFrontCounter(GameItem paper)
        {
            if (paper == null) return false;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;

                // 「自带前柜满了就跳过」只对 string 重载成立；GameItem 重载没有这个检查。
                // 先确认有合法槽位（含堆叠），避免原版在塞不下时销毁物品。
                var entry = EmporiumEntry.Instance;
                var front = entry != null ? entry.frontInvinvElement : null;
                if (front == null || !GraphUtils.CanAccept(front, paper)) return false;

                // 复用原版入口：自带归属 / 热值等设置。
                bool ok = store.TryAddDirectSellingItemToTable(paper, isOwend: true);
                // 同 §60 口径：只有「真的有了宿主」才算放下（不信返回值）。
                if (paper.parentInventory != null) return true;
                // 2026-12-28（报纸指南可堆叠）：原版 TryAcceptAllOrDestroy 并堆成功后，DestroyIfUnplaced 对
                // unitCount=0 返回 false → 本方法曾把「已并进前柜那堆」误判成失败。unitCount≤0 = 全部并堆成功。
                if (paper.unitCount <= 0) return true;
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报亭：报纸放前柜失败 " + e.Message);
                return false;
            }
        }
    }
}
