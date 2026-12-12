using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 走私垃圾桶（`dsp_no_trash`，-2）的**可选清桶**：一项夜间服务「清除垃圾桶内物品」。
    ///
    /// owner 2026-12-11 定稿（方案 A：放在夜间服务里）：
    ///   · **默认关闭**；
    ///   · 打开后**当晚生效，次日自动关闭**（不保持打开）；
    ///   · **需要夜间清洁服务开着才能打开**；清洁服务一关，这一项**自动关**。
    ///
    /// 为什么不能直接放行原版 `ClearTrash`：
    ///   原版清桶只在 `PlayerStore.HandleJanitorial()` 里执行（`PlayerStore.cs:1990`），
    ///   而「垃圾管道（原建在垃圾场上）」为不涨肮脏度把整个 `HandleJanitorial()` 拦掉了
    ///   （`PerkPatches.JanitorialDisabledPatch` 返回 false）——两者现在**不再互斥**（owner 定稿 D），
    ///   所以同时拥有时原版清桶一夜都不会跑。这里因此自己清，不依赖原版那一条链。
    /// </summary>
    internal static class TrashClearService
    {
        internal const string ServiceId = "DSP_TRASH_CLEAR";
        internal const string JanitorialId = "JANITORIAL_SERVICE";

        internal static bool Active
        {
            get { try { return StartingOptions.Has(StartingOptions.PerkNoTrash); } catch { return false; } }
        }

        /// <summary>清洁服务是否「已解锁且正在使用」——这是本项能不能打开的前提。</summary>
        internal static bool JanitorialOn()
        {
            try
            {
                var services = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                if (services == null) return false;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s == null) continue;
                    if (!string.Equals(s.id, JanitorialId, StringComparison.Ordinal)) continue;
                    return s.unlocked && s.isUsing;
                }
            }
            catch { }
            return false;
        }

        /// <summary>把服务挂进夜间服务表 / 同步它的可选项状态。幂等，挂在 BeginDay。</summary>
        internal static void EnsureService(string reason, bool resetUsing)
        {
            if (!Active)
            {
                // 2026-12-11：特质被移除（例如用心灵重编程器卸掉「走私垃圾桶」）时，
                // 把我们加的夜间服务从列表里**摘掉**，不留一行永远不可用的脏服务。
                try
                {
                    var svcs = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                    if (svcs != null)
                    {
                        for (int i = svcs.Count - 1; i >= 0; i--)
                        {
                            var s = svcs[i];
                            if (s != null && s.id == ServiceId)
                            {
                                svcs.RemoveAt(i);
                                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：特质已移除，摘掉夜间服务「清除垃圾桶内物品」");
                            }
                        }
                    }
                }
                catch { }
                return;
            }
            try
            {
                var services = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                if (services == null || services.Count == 0) return;

                bool janitor = JanitorialOn();

                StoreService svc = null;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }

                if (svc == null)
                {
                    services.Add(new StoreService
                    {
                        id = ServiceId,
                        displayName = Txt.Get("dsp_no_trash_clear_service"),
                        description = "",
                        cost = 0,
                        unlocked = janitor,
                        introduced = true,
                        isUsing = false,          // 默认关闭
                        isMandatory = false,
                        tooltip = "",
                    });
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：新增夜间服务「清除垃圾桶内物品」（可用=" + janitor + "，" + reason + "）");
                    return;
                }

                // 可用性跟着清洁服务走
                if (svc.unlocked != janitor) svc.unlocked = janitor;
                // 清洁关了 ⇒ 这一项自动关
                if (!janitor && svc.isUsing) svc.isUsing = false;
                // 复位语义按调用点区分：
                //   · 换天（resetUsing=true）：一律复位成「关」 —— 默认关闭、次日不保持；
                //   · 面板刷新（resetUsing=false）：**绝不动玩家的勾选**，
                //     否则玩家点一下、RefreshUI 立刻把它清掉，这个选项就永远打不开。
                if (resetUsing && janitor && svc.isUsing && !_runningTonight)
                {
                    svc.isUsing = false;
                }
                svc.cost = 0;

            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：挂夜间服务失败 " + e.Message);
            }
        }

        private static bool _runningTonight;

        /// <summary>
        /// 夜间结算：服务被勾选 ⇒ 清空垃圾桶内的物品。
        /// 口径沿用原版 ClearTrash 的「清空销毁」，但**跳过危险废料与暗格物品**（那两类原版也不动）。
        /// </summary>
        internal static void RunIfRequested()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var services = store != null ? store.storeService : null;
                if (services == null) return;

                StoreService mine = null;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s != null && s.id == ServiceId) { mine = s; break; }
                }
                if (mine == null) return;

                // 只有「今晚被勾选 + 清洁服务也开着」才清
                if (!mine.unlocked || !mine.isUsing) return;
                if (!JanitorialOn()) return;

                _runningTonight = true;
                try
                {
                    int n = ClearTrashcanContents();
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：按玩家选择清空垃圾桶 " + n + " 件（仅此一晚，明天自动关闭）");
                }
                finally
                {
                    _runningTonight = false;
                    // 立刻关掉自己：做到「打开后不会保持打开」
                    try { mine.isUsing = false; } catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：清桶失败 " + e.Message);
            }
        }

        /// <summary>清空垃圾桶内容物；危险废料与暗格里的东西跳过（与原版 ClearTrash 同口径）。</summary>
        private static int ClearTrashcanContents()
        {
            int n = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.trashcanInvElement : null;
                if (inv == null) return 0;

                System.Collections.Generic.List<GameItem> items = null;
                try { items = GraphUtils.FindAllChildrenType<GameItem>(inv); }
                catch { try { items = inv.childItems; } catch { } }
                if (items == null) return 0;

                // 倒序删，避免边遍历边改集合
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    var it = items[i];
                    if (it == null) continue;
                    try
                    {
                        // ⚠ 判据**照抄原版** `PlayerStore.ClearTrash`（:2075）：
                        //     if (!GeneralHelper.IsHazardousWaste(item) && !IsKeptInTrash(item)) { Destroy(); }
                        //   我第一版自己猜了 RADIOACTIVE 类型 + 暗格库存 id，两处都不对：
                        //   危险废料的真判据是 `GeneralHelper.IsHazardousWaste`；而「保留」判据
                        //   `IsKeptInTrash`（:2083-2090）认的是 **`smuggler_bay_mod`**（走私暗格那个 mod
                        //   本体及其子物品），不是暗格库存 id。用错会把危险废料和暗格本体一起清掉。
                        if (GeneralHelper.IsHazardousWaste(it)) continue;
                        if (it.IsID("smuggler_bay_mod")) continue;
                        var keptParent = GraphUtils.FindParentType(it,
                            (GameItem parent) => parent.IsID("smuggler_bay_mod"));
                        if (keptParent != null) continue;
                        it.Destroy();
                        n++;
                    }
                    catch { }
                }
            }
            catch { }
            return n;
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayServicePatch
        {
            private static void Postfix() { EnsureService("换天刷新", true); }
        }

        /// <summary>
        /// 夜间服务面板每次刷新时同步可用性。
        /// 为什么需要：`unlocked`（= 清洁服务是否开着）原来只在**换天**同步，
        /// 玩家若在当天晚上才把夜间清洁服务勾上，我们这一项要等到第二天才变可用 —— 体感是「勾了没反应」。
        /// ⚠ 这里用 `resetUsing: false`：面板刷新会在玩家点复选框之后触发（OnToggled → RefreshUI），
        ///   若一并复位 isUsing，玩家刚勾上的选择会被立刻清掉。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.RefreshUI))]
        internal static class RefreshUiAvailabilityPatch
        {
            private static void Postfix() { EnsureService("夜间面板刷新", false); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightClearPatch
        {
            private static void Postfix() { RunIfRequested(); }
        }
    }
}
