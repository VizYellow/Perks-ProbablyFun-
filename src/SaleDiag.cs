using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 交易事务诊断（只记录，不改行为）。
    ///
    /// 背景：玩家 2026-11-13 报「选了万众一心之后，卖出去的道具不会消失、可以一直卖；买的东西也一直扣」。
    ///
    /// 读《当前 1.0.0.14》反编译核实（`_dump\g1014_PlayerStore.cs:2798`）卖东西的顺序是：
    ///   ① `PerformOnSoldCheck` → ② 扣顾客预算、`storeClient.OnItemBought` → ③ **`playerCash += num`** →
    ///   ④ `StoreReputation.OnItemTraded(...)` → ⑤ `GeneralHelper.SetItemOwned(item, false)` + `SoldItem.TrackItem`，
    /// 而**物品真正的销毁在更外层**（`SellItemFromTable` / 议价界面那一路）。所以只要 ③ 之后有任何地方抛异常，
    /// 就会出现「钱到账了、东西还在」——可以无限卖。同理 `BuyItem` 是先扣钱后给货。
    ///
    /// 万众一心本身只拦 `StoreReputation.ModReputation` 的两个入口，方法体里只有 `amount` 数值/提示/成就，
    /// 不碰物品 → 光靠它是做不出「物品不消失」的。所以要么是我们某个补丁在成交流程里抛了异常（这条诊断抓它），
    /// 要么是别的 mod / 别的特质参与。
    ///
    /// 这里只挂 **Finalizer**：异常照原样抛回去（`return __exception`），行为零改动，只把异常和物品身份写日志。
    /// 每条会话最多记 20 条，避免刷屏。
    /// </summary>
    internal static class SaleDiag
    {
        private static int _logged;

        private static void Report(string what, string itemId, Exception e)
        {
            if (e == null) return;                 // 没异常 = 一切正常，什么都不记
            if (_logged >= 20) return;
            _logged++;
            try
            {
                Debug.LogError(Plugin.LogTag + " 交易诊断：" + what + " 抛异常（物品=" + itemId
                               + "）→ 成交可能只做了一半（钱到账/物品没消失）："
                               + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
            catch { }
            DumpPatchesOnce();
        }

        private static bool _dumpedSell, _dumpedBuy;

        /// <summary>
        /// 出异常时把 `PlayerStore.SellItem`（卖）和 `PlayerStore.BuyItem`（买）上的**补丁清单**
        /// 各打一次（owner + 方法名）。
        ///
        /// 为什么要这个：Harmony 的 prefix/postfix 是**内联**进动态方法的，异常栈里只有
        /// `SellItem_Patch15` 这一帧，看不出是谁抛的（玩家 2026-11-14 的日志就是这样：
        /// `NullReferenceException at PlayerStore.SellItem_Patch15` ← `NegociationUIManager.SellMultiple`；
        /// 同一天另一条反馈是买入方向「只扣钱不交货」）。
        /// 把两边的补丁清单连同异常一起打出来，一看就知道这个玩家装了哪些会动成交方法的 mod。
        /// </summary>
        private static void DumpPatchesOnce()
        {
            DumpPatchesOf("SellItem", ref _dumpedSell);
            DumpPatchesOf("BuyItem", ref _dumpedBuy);
        }

        private static void DumpPatchesOf(string methodName, ref bool dumped)
        {
            if (dumped) return;
            dumped = true;
            try
            {
                var mi = AccessTools.Method(typeof(PlayerStore), methodName, new[] { typeof(GameItem) });
                var info = mi != null ? Harmony.GetPatchInfo(mi) : null;
                if (info == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 交易诊断：读不到 " + methodName + " 的补丁信息");
                    return;
                }
                var sb = new System.Text.StringBuilder();
                AppendPatches(sb, "prefix", info.Prefixes);
                AppendPatches(sb, "postfix", info.Postfixes);
                AppendPatches(sb, "finalizer", info.Finalizers);
                Debug.LogError(Plugin.LogTag + " 交易诊断：PlayerStore." + methodName + " 上的补丁清单" + sb);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(Plugin.LogTag + " 交易诊断：列 " + methodName + " 补丁清单失败 " + ex.Message);
            }
        }

        private static void AppendPatches(System.Text.StringBuilder sb, string kind,
                                          System.Collections.Generic.IEnumerable<HarmonyLib.Patch> list)
        {
            if (list == null) return;
            foreach (var p in list)
            {
                if (p == null) continue;
                string owner = string.IsNullOrEmpty(p.owner) ? "(无 owner)" : p.owner;
                string decl = p.PatchMethod != null && p.PatchMethod.DeclaringType != null
                    ? p.PatchMethod.DeclaringType.Name : "?";
                string name = p.PatchMethod != null ? p.PatchMethod.Name : "?";
                sb.Append("\n  ").Append(kind).Append(" [").Append(owner).Append("] ")
                  .Append(decl).Append('.').Append(name);
            }
        }

        private static string IdOf(GameItem item)
        {
            try { return item == null ? "(空)" : (item.identifier + "#" + item.uniqueId); }
            catch { return "(读不到)"; }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem), new[] { typeof(GameItem) })]
        internal static class SellItemPatch
        {
            private static Exception Finalizer(GameItem item, Exception __exception)
            {
                Report("卖东西给顾客 SellItem", IdOf(item), __exception);
                if (__exception == null) CheckOwnership(item, selling: true);
                return __exception;
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyItem), new[] { typeof(GameItem) })]
        internal static class BuyItemPatch
        {
            private static Exception Finalizer(GameItem item, Exception __exception)
            {
                Report("从顾客手里买 BuyItem", IdOf(item), __exception);
                if (__exception == null) CheckOwnership(item, selling: false);
                return __exception;
            }
        }

        /// <summary>
        /// 「**没抛异常，但物品所有方没变**」——玩家 2026-11-14 报「学前贷似乎会导致付了钱后，物品所有方不变更」。
        ///
        /// 反编译核实：`PlayerStore.SellItem`（`_dump\g1014_PlayerStore.cs:2829-2837`）是
        ///   `playerCash += num`（钱到账）→ `StoreReputation.OnItemTraded(...)` → `RunStats.OnItemSold` →
        ///   **`GeneralHelper.SetItemOwned(item, own:false)`**（所有方变更）。
        /// 只要中间那几步抛异常，就正好是「钱付了、物品所有方不变更」；可异常会被上层吞掉时，
        /// 我们的 Finalizer 也未必留得下痕迹。所以这里在方法**正常返回之后**再查一次
        /// `IS_OWNED_TAG`（`SetItemOwned` 就是开关这个 tag）：卖完还是「已拥有」、或买完还「未拥有」，
        /// 就直接把这件物品点名。`IsTag` 只读、无副作用、每次成交一次。
        /// </summary>
        private static void CheckOwnership(GameItem item, bool selling)
        {
            try
            {
                if (item == null) return;
                bool owned;
                try { owned = item.IsTag("IS_OWNED_TAG"); }
                catch { return; }                 // 物品已被外层流程销毁 → 正常
                bool bad = selling ? owned : !owned;   // 卖完应「未拥有」；买完应「已拥有」
                if (!bad) return;
                Debug.LogWarning(Plugin.LogTag + " 交易诊断：成交正常返回了，但物品的「所有方」没变 —— 物品="
                                 + IdOf(item) + " 动作=" + (selling ? "卖出（应变成未拥有）" : "买入（应变成已拥有）")
                                 + " 当前 IS_OWNED_TAG=" + owned);
            }
            catch { }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItemFromTable), new Type[0])]
        internal static class SellFromTablePatch
        {
            private static Exception Finalizer(Exception __exception)
            {
                Report("柜台成交 SellItemFromTable", "(柜台)", __exception);
                return __exception;
            }
        }
    }
}
