using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 敏锐嗅觉（`dsp_keen_nose`，-1 点绿，owner 2026-11-28）：
    ///   ① 正在生效的每个事件提供 **2% 交易奖励**（对玩家有利方向：卖价 +2N%、买价 −2N%）；
    ///   ② **开局获得半瓶「同步」神经活性香水**（`neuroactive_perfume`）：满瓶 5 次，用过两次 ⇒ 剩 3 次，
    ///      价格按原版 autoValue 自动变成 3×30 = **90**。
    ///
    /// 反编译依据（0.46D）：
    ///   · 香水 = `neuroactive_perfume`（`AmenitiesItemDirectory.cs:48` 注册、`:610-623` 工厂），
    ///     次数系统 `UseCountHelper.InitUseCountItem(item, 5, transferable:true, destroyOnEmpty:true,
    ///     useAutoValue:true, baseValue=0, valuePerUse=30)`（`:621`）⇒ 满瓶 `unitValue = 5×30 = 150`；
    ///   · 剩余次数 = 标签 `CURRENT_USE_COUNT_INT`（`UseCountHelper.cs:10`，`CanUse` `:131-138` 读它），
    ///     扣次数 = `UseCountHelper.Use(item, charge)`（`:107-129`）：`CURRENT -= charge`、
    ///     autoValue 重算 `unitValue`、`destroyOnEmpty && <=0` 时销毁；
    ///   · 生效事件表 = `StoreStation.Instance.storeEventManager.GetActiveEvents()`
    ///     （`StoreEventManager.cs:71-75`）；
    ///   · 两条价格链：实价 `GameItem.GetNegociatedValue()`（`GameItem.cs:1740-1755`）、
    ///     展示价 `GameItem.GetCurrentValue(...)`（`:1771-1814`）。我们用 Postfix **乘算**，
    ///     不改特征表，所以和「囤货居奇」那套临时屏蔽事件特征（`Trait34.cs:171-237`）互不干扰。
    /// </summary>
    internal static class KeenNose
    {
        internal const string PerfumeId = "neuroactive_perfume";

        /// <summary>每个生效事件的交易奖励百分比（owner 定稿 2%）。</summary>
        internal const int PercentPerEvent = 2;

        /// <summary>价格修正的重入深度：>0 表示本次求值已经在我们的 Adjust 里。</summary>
        private static int _depth;

        /// <summary>诊断日志的会话内去重集合（不进存档）。</summary>
        private static readonly HashSet<string> _loggedKeys = new HashSet<string>();

        /// <summary>开局那瓶「用过两次」：满瓶 5 次 − 2 = 剩余 3 次。</summary>
        internal const int UsesAlreadySpent = 2;

        private const string OwedKey = "dsp_keen_nose_owed_v1";   // 没放下时欠着的瓶数（同万能液体口径）
        private const string LogKey = "dsp_keen_nose_log";
        /// <summary>幂等标记：半瓶香水只发一次（owner 2026-11-29，同蛇油/洗钱口径）。</summary>
        private const string GrantedKey = "dsp_keen_nose_granted";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkKeenNose);

        /// <summary>当前正在生效的事件数（取不到算 0）。</summary>
        internal static int ActiveEventCount()
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                var events = mgr != null ? mgr.GetActiveEvents() : null;
                return events != null ? events.Count : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 我方在这笔里是买方吗？判不出返回 null（调用方保守不动价格）。
        /// 语义同 `Trait34.CornerPlayerBuys()`：client 的意图是 SELL ⇒ 对面在卖 ⇒ 我方在买；
        /// BUY ⇒ 我方在卖。**SELLNBUY（双向客户，如杰克逊博士）按这件货的归属判** ——
        /// 非自有 ⇒ 我方在买；自有 ⇒ 我方在卖。
        ///
        /// 2026-12-18 玩家反馈「敏锐嗅觉没有成功打折」：以前 SELLNBUY 一律当成「我方在买」，
        /// 双向客户身上**卖出**的货也会被 −2N%（反向惩罚），而买/卖的判定口径也不一致；
        /// 现在和原版 `OnAddedToClientArea / OnAddedToWeightedArea` 的 `!IsItemOwned` 分流完全对齐。
        /// </summary>
        private static bool? PlayerBuys(GameItem item)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return null;
                var inst = store.currentClientInstance;
                if (inst == null) return null;
                var bp = inst.GetClientBlueprint();
                if (bp == null) return null;
                var intent = bp.clientIntent;
                if (intent == StoreClient.ClientIntent.SELL) return true;
                if (intent == StoreClient.ClientIntent.BUY) return false;
                if (intent == StoreClient.ClientIntent.SELLNBUY)
                {
                    if (item == null) return null;
                    bool ours;
                    try { ours = GeneralHelper.IsItemOwned(item); } catch { return null; }
                    return !ours;
                }
                return null;
            }
            catch { return null; }
        }

        /// <summary>把价格按「2% × 生效事件数」朝有利于玩家的方向缩放。</summary>
        private static void Adjust(GameItem item, ref long value, string where)
        {
            try
            {
                if (!Active) return;
                if (value <= 0) return;

                // ⚠ 2026-12-11 玩家反馈（附了 IL 层定位）：「敏锐嗅觉导致所有东西价格持续下降」。
                //   根因与烟草税同款：`GetCurrentValue` 在**单次求值**里会被别的 mod 重入调用多次，
                //   而我们每次都拿「当前值」乘 ⇒ 1.02^n 连乘，玩家档里同一件货被修正 5000+ 次。
                //   这里加**深度守卫**：重入时一律不改，只让最外层那一次生效。
                if (_depth > 0) return;

                int n = ActiveEventCount();
                if (n <= 0)
                {
                    // ⚠ 2026-12-14 玩家「柠檬猪茶」：「每个正在发生的事件给予交易奖励好像并不生效」。
                    //   这条是最可能的分支之一（生效事件数被读成 0）。以前是完全静默的，
                    //   玩家只能笼统地说“不生效”。这里打一次真警告，把根因直接暴露出来。
                    WarnOnce("no-event", Plugin.LogTag + " 敏锐嗅觉：有特质但**当前生效事件数读到 0**，"
                             + "所以没有任何交易加成（如果你在界面上看到正在发生的事件，请把这一行发作者）");
                    return;
                }

                bool? buys = PlayerBuys(item);
                if (buys == null)
                {
                    WarnOnce("no-dir", Plugin.LogTag + " 敏锐嗅觉：生效事件 " + n
                              + " 个，但**判不出这一笔是我方买还是卖**（clientIntent 为空/未知），本次不动价格"
                              + "（物品 " + (item != null ? item.identifier : "?") + "）");
                    return;
                }

                double pct = PercentPerEvent * n * (buys.Value ? -1.0 : 1.0);
                // 熔断：单次修正幅度封顶 ±50%（正常情况下 2%×事件数远低于此），
                // 防止任何未预见的循环把价格推到离谱。
                if (pct > 50.0) pct = 50.0;
                if (pct < -50.0) pct = -50.0;

                _depth++;
                try
                {
                    long adjusted = (long)Math.Round(value * (1.0 + pct / 100.0));
                    if (adjusted < 0) adjusted = 0;
                    value = adjusted;
                }
                finally { _depth--; }

                LogOnce(where, n, buys.Value, pct, value);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：价格修正失败 " + e.Message);
            }
        }

        /// <summary>「为什么没生效」的一次性真警告（每局每种原因只打一条，不刷屏）。</summary>
        private static readonly System.Collections.Generic.HashSet<string> _warnedOnce =
            new System.Collections.Generic.HashSet<string>();

        /// <summary>
        /// 换存档/读档复位（2026-12-16 深审 P2）：`_warnedOnce` 是进程级静态集合，换档后
        /// 新档的同一条诊断就再也打不出来（「每局一条」变成「每进程一条」）。只影响日志、
        /// 不影响功能，但会让下一份玩家日志缺证据。挂进 `Plugin` 的读档入口那一排。
        /// </summary>
        internal static void ResetSession()
        {
            try { _warnedOnce.Clear(); } catch { }
        }

        private static void WarnOnce(string key, string message)
        {
            try
            {
                if (!_warnedOnce.Add(key)) return;
                Debug.LogWarning(message);
            }
            catch { }
        }

        /// <summary>日志去重：同一「位置+事件数+方向」一局只打一次，别在超热路径刷屏。</summary>
        private static void LogOnce(string where, int n, bool playerBuys, double pct, long result)
        {
            try
            {
                string key = where + "|" + n + "|" + (playerBuys ? "买" : "卖") + "|" + result;
                // ⚠ 2026-12-11 玩家反馈附带项：以前这里把去重键写进**存档 ModData**
                //   （`dsp_keen_nose_log|…`），玩家档里积了 777 条并会持续增长。
                //   去重只需要「本次会话内别刷屏」，改成内存集合、上限 200 条，不再污染存档。
                if (_loggedKeys.Count > 200) _loggedKeys.Clear();
                if (!_loggedKeys.Add(key)) return;
                // 2026-12-11：改成无条件可见 —— 玩家报「事件在场但没有额外 2%」时，
                //   这一行是唯一能分辨「事件数=0」「判不出买卖方向」「被别的补丁覆盖」的证据。
                Debug.Log(Plugin.LogTag + " 敏锐嗅觉：" + where + " " + n + " 个生效事件 → "
                          + (pct > 0 ? "+" : "") + pct.ToString("0.#") + "%（我方" + (playerBuys ? "买" : "卖")
                          + "），结果 " + result);
            }
            catch { }
        }

        // ---------------------------------------------------------------- 价格两处

        /// <summary>实价（成交价）：`GameItem.GetNegociatedValue()`（GameItem.cs:1740-1755）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        // 2026-12-11：必须最后跑 —— 同方法上还有 Byproduct / FormerAssistant / BeerHallOrator 的 Postfix，
        //   若我们先跑、别人从 base 重算，我们的 +2% 就被抹掉（玩家报「营养果歉收时没有额外 2%」）。
        [HarmonyPriority(Priority.Last)]
        internal static class TradePricePatch
        {
            private static void Postfix(GameItem __instance, ref long __result)
            {
                Adjust(__instance, ref __result, "成交价");
            }
        }

        /// <summary>展示价：`GameItem.GetCurrentValue(...)`（GameItem.cs:1771-1814）。只改带事件的口径。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        [HarmonyPriority(Priority.Last)]
        internal static class DisplayPricePatch
        {
            private static void Postfix(GameItem __instance, bool includeEvents, ref long __result)
            {
                if (!includeEvents) return;
                Adjust(__instance, ref __result, "展示价");
            }
        }

        // ---------------------------------------------------------------- 开局半瓶香水

        /// <summary>开局（或局中经雄星壮志/心灵重编程器拿到）时发半瓶 —— 只发一次（GrantedKey 幂等）。</summary>
        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            if (ModData.GetBool(GrantedKey, false)) return;   // 局中再拿到也不再发（2026-11-29 修复重发 bug）
            try
            {
                int left = Fill();
                try { ModData.SetInt(OwedKey, left); } catch { }
                ModData.SetBool(GrantedKey, true);
                if (left <= 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 敏锐嗅觉：开局发了半瓶「同步」神经活性香水（剩 3 次，"
                              + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：发香水失败 " + e.Message);
            }
        }

        /// <summary>造一瓶、用掉两次、尽量放进物品栏/柜台；返回没放下的瓶数（0 或 1）。</summary>
        private static int Fill()
        {
            GameItem item = null;
            try
            {
                // 走 DirectoryMaster.Item（会补 PermitHelper / uniqueID，是玩家真正能持有的物品）
                item = DirectoryMaster.Item(PerfumeId);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：造不出 " + PerfumeId + " —— " + e.Message);
                return 1;
            }
            if (item == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 敏锐嗅觉：造不出 " + PerfumeId);
                return 1;
            }

            // 「用过两次」：次数 5→3，autoValue 会把 unitValue 从 150 重算成 3×30 = 90
            try { UseCountHelper.Use(item, UsesAlreadySpent); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：扣次数失败 " + e.Message); }

            // 同 §60：`MoveItemToInventory` 是 void，只有 parentInventory != null 才算真放下
            try { ModHelper.MoveItemToInventory(item); } catch { }
            if (item.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(item); } catch { } }

            if (item.parentInventory != null)
            {
                int left = 0;
                try { left = item.GetTagReadonly(UseCountHelper.CURRENT_USE_COUNT_INT).GetInt(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 敏锐嗅觉：半瓶香水已放下（剩余次数 " + left
                          + "，单价 " + item.unitValue + "）");
                return 0;
            }

            DiagSwitch.Warn(Plugin.LogTag + " 敏锐嗅觉：香水没放进任何容器（仓库满？），已销毁，等换天补发");
            try { item.Destroy(); } catch { }
            return 1;
        }

        /// <summary>换天补发：上次没落地的再试一次；放不下继续欠着，不会重复发。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    int owed = ModData.GetInt(OwedKey, 0);
                    if (owed <= 0) return;
                    int left = Fill();
                    ModData.SetInt(OwedKey, left);
                    if (left <= 0)
                    {
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：补发失败 " + e.Message);
                }
            }
        }
    }
}
