using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 一次性诊断：把三条「玩家报了但复现不了」的 bug 所需关键状态打进日志，
    /// 每个存档每天只打一次，方便玩家直接把日志发回来。
    ///
    /// 覆盖：
    ///   · 心照不宣 —— 特质是否被判定为激活 + 治安部声望的**原始值**（不是面板显示值）
    ///   · 肖申克   —— 墙洞格子的形状、里面件数、当前「多吸引一个买家」的计数
    ///   · 批发价   —— 当前客户是否批发报价、折扣、柜台非自有货件数
    ///
    /// owner 2026-11-15：这三条都缺现场证据，与其盲改，不如让日志一次把需要的数字全带上。
    /// </summary>
    internal static class DiagOneShot
    {
        private static int _lastDay = int.MinValue;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnShutterOpened))]
        internal static class ShutterDiagPatch
        {
            private static void Postfix()
            {
                try
                {
                    var station = StoreStation.Instance;
                    int day = station != null ? station.dayCounter : -1;
                    if (day == _lastDay) return;   // 每天只打一次
                    _lastDay = day;
                    Dump("开门第 " + day + " 天");
                }
                catch { }
            }
        }

        /// <summary>把三条 bug 的关键状态打一行日志。</summary>
        internal static void Dump(string why)
        {
            // ---- 心照不宣 ----
            try
            {
                bool active = StartingOptions.Has(StartingOptions.PerkTacit);
                int secRep = StoreReputation.GetSecReputation();
                // 原始值（含小数）：把 FACTION_SECURITY 的 amount 原样打印，排查「面板有值但这里读 0」
                string raw = "?";
                try
                {
                    var list = PlayerStore.Instance != null ? PlayerStore.Instance.storeReputations : null;
                    if (list != null)
                    {
                        foreach (var r in list)
                        {
                            if (r != null && "FACTION_SECURITY".Equals(r.factionId))
                            {
                                raw = r.GetReputationExact().ToString("0.###");
                                break;
                            }
                        }
                    }
                }
                catch { }
                Debug.Log(Plugin.LogTag + " 诊断[心照不宣] 激活=" + (active ? "开" : "关")
                          + " GetSecReputation=" + secRep + " FACTION_SECURITY.amount=" + raw
                          + "（" + why + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 诊断[心照不宣] 失败 " + e.Message); }

            // ---- 肖申克 / 墙洞 ----
            try
            {
                if (StartingOptions.Has(StartingOptions.PerkShawshank)
                    || StartingOptions.Has(StartingOptions.PerkWallExpansion))
                {
                    string shape = "?";
                    int count = -1;
                    try
                    {
                        var entry = EmporiumEntry.Instance;
                        var grid = entry != null && entry.hiddenWindow != null
                            ? entry.hiddenWindow.child as GameGridInventory : null;
                        if (grid == null && entry != null) grid = entry.hiddenElement;
                        if (grid != null)
                        {
                            var sh = grid.inventoryShape;
                            if (sh != null) shape = sh.width + "x" + sh.height;
                            count = grid.childItems != null ? grid.childItems.Count : 0;
                        }
                        else shape = "null";
                    }
                    catch { }
                    int visitor = -1;
                    try { visitor = PlayerStore.Instance != null ? PlayerStore.Instance.GetShowcaseTypeVisitorCount() : -1; }
                    catch { }
                    Debug.Log(Plugin.LogTag + " 诊断[肖申克] 墙洞形状=" + shape + " 洞里=" + count
                              + " 件 展示柜买家计数=" + visitor + "（" + why + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 诊断[肖申克] 失败 " + e.Message); }

            // ---- 批发价 ----
            try
            {
                if (StartingOptions.Has(StartingOptions.PerkByproduct))
                {
                    string bpInfo = "无客户";
                    try
                    {
                        var bp = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                        if (bp != null)
                        {
                            bpInfo = "isOfferWholesale=" + bp.isOfferWholesale
                                     + " wholesaleDiscount=" + bp.wholesaleDiscount;
                        }
                    }
                    catch { }
                    int nonOwned = -1;
                    try
                    {
                        var ne = EmporiumEntry.Instance?.GetAllNonOwnedItem();
                        nonOwned = ne != null ? ne.Count : -1;
                    }
                    catch { }
                    Debug.Log(Plugin.LogTag + " 诊断[批发价] " + bpInfo + " 柜台非自有货=" + nonOwned + " 件（" + why + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 诊断[批发价] 失败 " + e.Message); }
        }
    }
}
