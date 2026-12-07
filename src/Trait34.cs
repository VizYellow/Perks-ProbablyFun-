using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// #34 三个新特质（owner 2026-11-28 规格）。落点全部在 `D:\psmod\_dump\game_now\_global`（0.46D）核实过。
    /// </summary>
    internal static class Trait34
    {
        // =====================================================================================
        // ① 囤货居奇 dsp_corner_market（cost=3，绿：只吃「对我们有利」的事件价格修正）
        //
        // 事件价格修正的唯一数据源 = `StoreEvent.negociationDatas`（`List<NegociationData>`，
        // 每项 itemType + value%，StoreEvent.cs:65）。真实价格走 `GameItem.GetCurrentValue(...)`
        // （GameItem.cs:1770-1786；子物品 1842-1849），展示用「事件特征」走
        // `GameItem.AddFeatureRelatedToEvent`（2266-2276）→ `StoreEvent.IsItemAffectedByThisEvent`（StoreEvent.cs:195-206）。
        //
        // ⚠ 2026-11-27 修（玩家报「购买物品的时候不吃减益吃增益」）：**必须分买卖两侧**。
        //   之前的实现只会「丢掉所有负向修正」，等于默认自己是卖方：
        //     · 卖方（我方卖货）：value > 0 抬价 = 有利 ⇒ 吃；value < 0 压价 = 不利 ⇒ 不吃  ✅
        //     · 买方（我方买货）：value > 0 抬价 = 不利 ⇒ 应该不吃；value < 0 压价 = 有利 ⇒ 应该吃
        //       旧实现恰好相反 ⇒ 就是玩家报的那句。
        //   现在按 `clientIntent` 判买卖：SELL / SELLNBUY（对面在卖）⇒ 我方在**买**；BUY ⇒ 我方在**卖**；
        //   **判不出来（无当前顾客 / 蓝图为空）⇒ 一律放行，什么都不改**（owner 的保守口径）。
        //   其余不动：只在 `GetCurrentValue` 调用期间临时改 `value`、finally 还原；不碰存档数据；
        //   `CommissaryData.cs:179-184`（进货价）那条路径也不碰。
        // =====================================================================================
        internal static bool CornerMarketActive => SafeHas(StartingOptions.PerkCornerMarket);

        /// <summary>重入计数：GetCurrentValue 内部还会再调自己（子物品/组合物），只清一次即可。</summary>
        [ThreadStatic] private static int _cornerDepth;
        private static readonly List<KeyValuePair<NegociationData, int>> _cornerSaved
            = new List<KeyValuePair<NegociationData, int>>();

        /// <summary>日志去重（同一物品同侧只打一次，避免超热路径刷屏）。</summary>
        private static readonly HashSet<string> _cornerLogged = new HashSet<string>();

        /// <summary>
        /// 我方在这笔里是买方吗？判不出来返回 null（调用方**保守放行**，什么都不改）。
        ///
        /// ⚠ 2026-12-04 修（玩家实测：「只生效了对玩家不利的那个」/「单开囤货吃不到供水危机加成」）：
        ///   **SELLNBUY 必须按 `GeneralHelper.IsItemOwned` 分流**，不能只看 intent。
        ///   原版 `GameItem.OnAddedToWeightedArea` 对「顾客既卖也买」是按**物品归属**决定谁卖谁买的：
        ///     · `IsItemOwned(item) && (BUY || SELLNBUY)`      → 我方**卖**（GameItem.cs:2096）
        ///     · `!IsItemOwned(item) && (SELL || SELLNBUY)`    → 我方**买**（GameItem.cs:2129）
        ///   旧实现把 SELLNBUY 无条件判成「我方买」，于是「我方自有物品卖给 SELLNBUY 顾客」时方向判反：
        ///   `IsUnfavorableForSide` 把抬价判成不利抹掉、把压价判成有利保留 —— 正好就是玩家看到的现象。
        /// </summary>
        private static bool? CornerPlayerBuys(GameItem item)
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
                bool owned = true;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { owned = true; }
                // 对齐原版 GameItem.OnAddedToWeightedArea（GameItem.cs:2096 / :2129）的 SELLNBUY 双分支：
                if (intent == StoreClient.ClientIntent.SELL) return !owned ? true : (bool?)null;  // 纯卖：顾客卖、我方买
                if (intent == StoreClient.ClientIntent.BUY) return owned ? false : (bool?)null;  // 纯买：顾客买、我方卖
                if (intent == StoreClient.ClientIntent.SELLNBUY)
                {
                    // 顾客既卖也买：看这件物品归谁 —— 我方自有 ⇒ 我方卖；顾客的 ⇒ 我方买
                    return owned ? false : true;
                }
                return null;
            }
            catch { return null; }
        }

        /// <summary>
        /// #42 诊断：实价与展示价是两条数据源不同的链 ——
        ///   · 展示价 `GameItem.GetCurrentValue`（GameItem.cs:1771-1814）**实时**读 `activeEvents` 的
        ///     `negociationDatas.value`（:1781-1790），并且 `AccumulateFeatureStages(skipEventFeatures:true)`
        ///     跳过事件特征 ⇒ 永远反映「当前激活的事件」；
        ///   · 实价 `GameItem.GetNegociatedValue`（:1740-1755）**不读事件表**，只读贴在物品上的 ItemFeature
        ///     （特征由 `AddFeatureRelatedToEvent` 上柜台时贴 :2162、下柜台剥 :2212）。
        /// 所以「展示有加价、实收原价」可能是 A=特征没贴（读档 / 上柜台早于事件激活），
        /// 也可能是 B=我们的 patch 判不出买卖方向。这两条早退以前**静默**，日志里分不出来，这里各补一条
        /// （同「物品+原因」只打一次，别刷屏）。
        /// </summary>
        private static void LogCornerDiag(string why, GameItem item)
        {
            try
            {
                string id = item != null ? (item.identifier ?? "?") : "?";
                string key = "diag|" + id + "|" + why;
                if (_cornerLogged.Count > 512) _cornerLogged.Clear();
                if (!_cornerLogged.Add(key)) return;

                int featTotal = 0, featEvent = 0, activeEvents = 0;
                try
                {
                    var list = item != null ? item.itemFeatures : null;
                    if (list != null)
                    {
                        featTotal = list.Count;
                        for (int i = 0; i < list.Count; i++)
                        {
                            var f = list[i];
                            if (f == null) continue;
                            try { if (f.featureType == ItemFeature.FeatureType.Event) featEvent++; } catch { }
                        }
                    }
                }
                catch { }
                try
                {
                    var station = StoreStation.Instance;
                    var evs = (station != null && station.storeEventManager != null)
                        ? station.storeEventManager.GetActiveEvents() : null;
                    activeEvents = evs != null ? evs.Count : 0;
                }
                catch { }

                DiagSwitch.Log("囤货居奇诊断：物品 " + id + " —— " + why
                          + "；物品特征 " + featTotal + " 条（其中 Event 类 " + featEvent + " 条），当前激活事件 "
                          + activeEvents + " 个");
            }
            catch { }
        }

        /// <summary>价格：把「对我方不利」的事件修正临时抹掉，算完还原。买/卖不同方向。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetCurrentValue))]
        internal static class CornerMarketPricePatch
        {
            // -----------------------------------------------------------------------------
            // #97（2026-12-02）Harmony 反补丁（reverse patch）：拿到「未打补丁的原方法体」入口。
            //
            // 本 Prefix 为了临时抹掉不利事件修正，会在屏蔽后重入调一次 GetCurrentValue，
            // 把结果写进 __result 再 return false。Harmony 在 Prefix 返回 false 时**仍会执行
            // 所有 Postfix** —— 第三方「Off the Books: Stacking」（工坊 3846399246）在这两个
            // 价格方法上挂了「×unitCount」Postfix，于是同一件堆叠物品被乘两次（20 个 = ×400
            // 而非 ×20），买卖双向价格全错（玩家实测 20 废金属应 259₵、显示 5165₵）。
            //
            // 修法：重入那一跳改走反补丁入口 —— 它执行的是**原版方法体**，不经过任何
            // Prefix / Postfix，因此 Stacking 的 ×unitCount 只在最外层那一次真实调用里跑一次。
            // stub 方法体只是占位，Harmony 在 PatchAll 阶段会替换成原方法体拷贝；
            // 目标由类上的 [HarmonyPatch] 指定，签名与原方法一致（可选参数也照写）。
            // -----------------------------------------------------------------------------
            [HarmonyReversePatch]
            private static long GetCurrentValueVanilla(GameItem __instance, bool useRetailMarkup, bool withChild,
                                                       bool includeEvents, bool forceMarkup, long extraMarketMod)
            {
                throw new NotImplementedException("Harmony reverse patch stub");
            }

            private static bool Prefix(GameItem __instance, bool useRetailMarkup, bool withChild, bool includeEvents,
                                       bool forceMarkup, long extraMarketMod, ref long __result)
            {
                if (!includeEvents || __instance == null || _cornerDepth > 0) return true;
                bool active;
                try { active = CornerMarketActive; } catch { return true; }
                if (!active) return true;

                // 判不出买卖 ⇒ 保守放行（一个字节都不改）
                bool? playerBuys = CornerPlayerBuys(__instance);
                if (playerBuys == null) return true;

                List<StoreEvent> events = null;
                try
                {
                    var station = StoreStation.Instance;
                    if (station != null && station.storeEventManager != null) events = station.storeEventManager.GetActiveEvents();
                }
                catch { events = null; }
                if (events == null || events.Count == 0) return true;

                _cornerDepth++;
                int keptHit = 0, wipedHit = 0;   // #111：命中本物品的「保留 / 屏蔽」两条账，日志与处理同源
                try
                {
                    for (int i = 0; i < events.Count; i++)
                    {
                        var list = events[i] != null ? events[i].negociationDatas : null;
                        if (list == null) continue;
                        for (int j = 0; j < list.Count; j++)
                        {
                            var d = list[j];
                            if (d == null || d.value == 0) continue;
                            // 不利 = 抬价（买方视角）或 压价（卖方视角）⇒ 抹掉；有利的照吃
                            bool unfavorable = playerBuys.Value ? (d.value > 0) : (d.value < 0);
                            // #111：顺手记一下这条是否命中本物品（与日志同口径；抹除本身仍对全表生效，
                            // 子物品按同一买卖方向结算，这是原 withChild 语义，不动）
                            bool hit = false;
                            try { hit = d.IsNegociationDataAffectItem(__instance); } catch { hit = false; }
                            if (unfavorable)
                            {
                                _cornerSaved.Add(new KeyValuePair<NegociationData, int>(d, d.value));
                                if (hit) wipedHit += d.value;
                                d.value = 0;
                            }
                            else if (hit)
                            {
                                keptHit += d.value;
                            }
                        }
                    }
                    // #97：改走反补丁原始入口，不再重入被补丁链包裹的 GetCurrentValue。
                    // 兜底：反补丁若在游戏 PatchAll 阶段没能落地（stub 抛 NotImplementedException），
                    // 退回老的重入调用 —— 宁可保留 Stacking 双乘，也绝不能让 __result 留在 0（价格归零）。
                    try { __result = GetCurrentValueVanilla(__instance, useRetailMarkup, withChild, includeEvents, forceMarkup, extraMarketMod); }
                    catch (NotImplementedException) { __result = __instance.GetCurrentValue(useRetailMarkup, withChild, includeEvents, forceMarkup, extraMarketMod); }
                }
                finally
                {
                    for (int i = 0; i < _cornerSaved.Count; i++)
                    {
                        try { _cornerSaved[i].Key.value = _cornerSaved[i].Value; } catch { }
                    }
                    _cornerSaved.Clear();
                    _cornerDepth--;
                }

                // 日志（每个物品 + 侧 只打一次）：#111 对齐判据 —— 以前这里在 finally **还原之后**
                // 重新对全表求和，被抹掉的那条又加了回来，于是「吃 / 不吃」按混合后的总和判断，
                // 与上面逐条抹除的真实处理对不上（玩家日志里会出现「+37% 吃」这种读不懂的行）。
                // 现在直接用抹除循环里记下的 keptHit（保留） / wipedHit（屏蔽），与结算完全同源。
                try
                {
                    if (keptHit == 0 && wipedHit == 0) return false;
                    string side = playerBuys.Value ? "买" : "卖";
                    string id = __instance.identifier ?? "?";
                    if (_cornerLogged.Count > 512) _cornerLogged.Clear();
                    string key = side + "|" + id + "|" + keptHit + "|" + wipedHit;
                    if (_cornerLogged.Add(key))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 囤货居奇：" + side + " 物品 " + id
                                  + " —— 保留（有利）" + keptHit + "%，屏蔽（不利）" + wipedHit
                                  + "%，按 " + keptHit + "% 结算"
                                  + "（" + (playerBuys.Value
                                        ? "我方买货：抬价不利→屏蔽、压价有利→保留"
                                        : "我方卖货：压价不利→屏蔽、抬价有利→保留") + "）");
                    }
                }
                catch { }
                return false;
            }
        }

        // -------------------------------------------------------------------------------------
        // ★ 2026-11-27 追加修（owner：「只在双事件同时发生时触发，只触发第一次那笔的方向」）
        //
        // 根因不是我们的静态缓存，而是**游戏把事件修正做成「贴到物品上的永久特征」**：
        //   · 交易真实价格走 `GameItem.GetNegociatedValue()`（GameItem.cs，`AccumulateFeatureStages()`）；
        //   · `AccumulateFeatureStages`（:? 本文件里那个）遍历 `itemFeatures`，事件特征
        //     `FeatureType.Event` + `ValueStage.Market` 直接把 `valueModifier` 加进 marketMult；
        //   · 这些特征由 `ItemFeature.CreateAndAddFeatureFromEvent`（ItemFeature.cs:324-340）在
        //     `GameItem.AddFeatureRelatedToEvent`（GameItem.cs:2266-2276）里**一次性贴上并按 identifier 去重**，
        //     之后一直留在物品上 —— 所以「第一次判定时那一侧」的修正会永久生效，
        //     换到另一侧（买/卖）时不会重算 ⇒ owner 看到的「只触发第一次来的增益」。
        // 修法：在实际成交价入口 `GetNegociatedValue()` 上按**当前这笔**的买卖方向，临时把「不利那一侧」
        //   的事件特征 `valueModifier` / `preExposeValueModifier` 压成 0，算完 finally 还原。
        //   这样同一件物品身上挂着两条方向相反的事件修正时，买/卖各自只吃自己的那一侧，互不影响。
        // -------------------------------------------------------------------------------------
        /// <summary>
        /// 这条事件特征对**当前这笔**是不是不利。
        ///
        /// ⚠ 2026-11-30 玩家反馈「囤货居奇不生效」（截图：买入营养果，界面仍列出
        /// 「受营养果种子短缺影响…(+50%)」）—— 界面那行是
        /// `NegociationUIManager.AddFeatureSection`（NegociationUIManager.cs:1241-1256）
        /// **只读 `item.itemFeatures`** 画出来的，**不读 `negociationDatas`**；
        /// 而 `CornerMarketPricePatch` 改的是活表 `d.value`（算完 finally 还原），
        /// `CornerMarketTradePricePatch` 改的是 `isDisabled`（也算完还原）——
        /// 两处都只覆盖「算价那一瞬间」，**UI 渲染时早已还原** ⇒ 那行 +50% 永远不会消失。
        ///
        /// 所以界面上「+50% 还在」**不代表**结算没屏蔽，玩家据此判断「不生效」是不可靠的。
        /// 方向判据统一收在这里，价格补丁与界面补丁共用一份，避免两边判反。
        /// </summary>
        private static bool IsUnfavorableForSide(int valueMod, bool playerBuys)
        {
            // 我方买：抬价（>0）不利；我方卖：压价（<0）不利
            return playerBuys ? (valueMod > 0) : (valueMod < 0);
        }

        [ThreadStatic] private static int _cornerNegDepth;
        private static readonly List<KeyValuePair<ItemFeature, bool>> _cornerFeatSaved
            = new List<KeyValuePair<ItemFeature, bool>>();

        // -------------------------------------------------------------------------------------
        // ★ 2026-11-30 补：界面那行也要跟着藏（玩家「囤货居奇不生效」= 界面仍列着 +50%）
        //
        // 上面已经说明：`NegociationUIManager.AddFeatureSection`（:1241-1256）**只读 item.itemFeatures**，
        // 不读活表；而我们两个价格补丁都只在「算价那一瞬间」改，算完还原 ⇒ 界面永远显示原始事件修正。
        //
        // 这里挂同一个方法的 **Postfix**：先让原版把所有行（含别的 mod 加的行）建好，
        // 我们只把「对当前这笔不利的事件特征」从结果里**摘掉**，绝不清空别人的结果。
        //   · 不改任何数据（不写 isDisabled / 不写 negociationDatas）⇒ 无存档污染、无时序问题；
        //   · 原版在 list.Count == 0 时压根不 Add 这一段（:1252）⇒ 摘光了它自然整段消失；
        //   · 不利判据与价格补丁共用 IsUnfavorableForSide，两边不会判反。
        // -------------------------------------------------------------------------------------
        [HarmonyPatch(typeof(NegociationUIManager), "AddFeatureSection")]
        internal static class CornerHideUnfavorableRowPatch
        {
            private static void Postfix(GameItem item, List<(string, List<ItemFeature>)> sections)
            {
                try
                {
                    _rowItem = item;                     // RemoveAll 的谓词拿不到 item，暂存给 IsUnfavorableRow
                    if (item == null || sections == null || sections.Count == 0) return;
                    bool active;
                    try { active = CornerMarketActive; } catch { return; }
                    if (!active) return;

                    bool? playerBuys = CornerPlayerBuys(item);
                    if (playerBuys == null) return;      // 判不出方向 ⇒ 保守放行，一行都不动

                    for (int s = 0; s < sections.Count; s++)
                    {
                        var rows = sections[s].Item2;
                        if (rows == null || rows.Count == 0) continue;
                        removedInRow = 0;
                        rows.RemoveAll(IsUnfavorableRow);
                        if (removedInRow > 0)
                        {
                            // 全被摘光 ⇒ 整段不要（与原版「list.Count == 0 就不 Add」同口径）
                            sections.RemoveAt(s);
                            s--;
                        }
                    }
                }
                catch { }
                finally { _rowItem = null; }
            }

            [ThreadStatic] private static int removedInRow;
            [ThreadStatic] private static GameItem _rowItem;

            private static bool IsUnfavorableRow(ItemFeature f)
            {
                if (f == null) return false;
                try
                {
                    if (f.featureType != ItemFeature.FeatureType.Event) return false;   // 只动事件修正
                    bool? pb = CornerPlayerBuys(_rowItem);
                    if (pb == null) return false;
                    int v;
                    try { v = f.GetActualValueModifier(); } catch { return false; }
                    if (v == 0) return false;
                    if (!IsUnfavorableForSide(v, pb.Value)) return false;
                    removedInRow++;
                    return true;
                }
                catch { return false; }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetNegociatedValue))]
        internal static class CornerMarketTradePricePatch
        {
            // #97 reverse patch：原版 GetNegociatedValue 的原始方法体（详见上面展示价补丁的注释）。
            [HarmonyReversePatch]
            private static long GetNegociatedValueVanilla(GameItem __instance)
            {
                throw new NotImplementedException("Harmony reverse patch stub");
            }

            private static bool Prefix(GameItem __instance, ref long __result)
            {
                if (__instance == null || _cornerNegDepth > 0) return true;
                bool active;
                try { active = CornerMarketActive; } catch { return true; }
                if (!active) return true;

                bool? playerBuys = CornerPlayerBuys(__instance);
                if (playerBuys == null)
                {
                    // #42 诊断：这两条早退以前**静默**，玩家日志里根本区分不出
                    // 「A=特征没贴」和「B=方向判不出/patch 没跑」。补一条去重日志。
                    LogCornerDiag("判不出买卖方向（currentClientIntent 为 null/NONE）", __instance);
                    return true;                 // 判不出买卖 → 保守放行
                }

                var feats = __instance.itemFeatures;
                if (feats == null || feats.Count == 0)
                {
                    LogCornerDiag("物品上一个特征都没有（事件特征压根没贴，A 类）", __instance);
                    return true;
                }

                _cornerNegDepth++;
                int suppressed = 0;
                try
                {
                    for (int i = 0; i < feats.Count; i++)
                    {
                        var f = feats[i];
                        if (f == null) continue;
                        try { if (f.featureType != ItemFeature.FeatureType.Event) continue; } catch { continue; }
                        int v;
                        try { v = f.GetActualValueModifier(); } catch { continue; }
                        if (v == 0) continue;
                        if (!IsUnfavorableForSide(v, playerBuys.Value)) continue;
                        bool was;
                        try { was = f.isDisabled; } catch { continue; }
                        if (was) continue;                              // 已经禁用，不重复记
                        try { f.isDisabled = true; } catch { continue; }
                        _cornerFeatSaved.Add(new KeyValuePair<ItemFeature, bool>(f, was));
                        suppressed++;
                    }
                    // #97：改走反补丁原始入口，不再重入被补丁链包裹的 GetNegociatedValue。
                    // 兜底同上：反补丁没落地就退回重入，绝不把价格留在 0。
                    try { __result = GetNegociatedValueVanilla(__instance); }
                    catch (NotImplementedException) { __result = __instance.GetNegociatedValue(); }
                }
                finally
                {
                    for (int i = 0; i < _cornerFeatSaved.Count; i++)
                    {
                        try { _cornerFeatSaved[i].Key.isDisabled = _cornerFeatSaved[i].Value; } catch { }
                    }
                    _cornerFeatSaved.Clear();
                    _cornerNegDepth--;
                }

                try
                {
                    string side = playerBuys.Value ? "买" : "卖";
                    string id = __instance.identifier ?? "?";
                    if (_cornerLogged.Count > 512) _cornerLogged.Clear();
                    string key = "trade|" + side + "|" + id + "|" + suppressed;
                    if (_cornerLogged.Add(key))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 囤货居奇：" + side + " 物品 " + id
                                  + " 成交价口径：吃" + (playerBuys.Value ? "压价" : "抬价")
                                  + "、不吃" + (playerBuys.Value ? "抬价" : "压价")
                                  + "（本次屏蔽事件特征 " + suppressed + " 条）");
                    }
                }
                catch { }
                return false;
            }
        }

        // ⚠ 2026-11-27 删除（#39 供水危机卖水加价不起效，审计定性）：
        //   原来这里有一个 `CornerMarketFeaturePatch` —— Postfix `StoreEvent.IsItemAffectedByThisEvent`，
        //   用「当前 clientIntent 的买卖方向」决定 `__result`。**这是错的**：
        //   `GameItem.AddFeatureRelatedToEvent`（GameItem.cs:2268-2277）正是靠这个返回值决定
        //   **是否持久贴事件特征**（`ItemFeature.CreateAndAddFeatureFromEvent` 按 identifier 去重），
        //   而「上柜台贴特征那一刻的 currentClientInstance」不一定是「成交那一刻的顾客」。
        //   于是撞上「我方在买」的瞬间时，供水危机的 +50 被判成不利 → `__result=false` → 特征压根没贴，
        //   之后换成 BUY 顾客卖水，`GetNegociatedValue` 就读不到 +50 → 加价失效（买水反而正常）。
        //   成交价方向屏蔽已由 `CornerMarketTradePricePatch`（`GetNegociatedValue` Prefix，临时 isDisabled + finally 还原）
        //   覆盖，展示价由 `CornerMarketPricePatch`（`GetCurrentValue` Prefix）覆盖，两者都不依赖返回值，
        //   所以这个 FeaturePatch 纯属多余且有害，**整类删除**。
        //   （「展示层藏不利特征」若要恢复，应挂纯展示方法做临时过滤，绝不能再改 IsItemAffectedByThisEvent 的返回值。）

        // ---------------------------------------------------------------- #42 补贴事件特征
        // 根因（A 类）：实价 GetNegociatedValue（GameItem.cs:1740-1755）只读贴在物品上的 Event 特征，
        //   特征只在上柜台那一刻贴一次（OnAddedToWeightedArea→AddFeatureRelatedToEvent, GameItem.cs:2162/:2268，
        //   按 identifier 去重）。读档后/事件激活早于上柜时，物品上就没有该特征 ⇒ 展示价有、实价没有。
        // 修法：读档（OnGameLoadedLate）和事件激活（ActivateEvent Postfix）时，对店内物品补一次
        //   RemoveFeatureRelatedToEvent + AddFeatureRelatedToEvent（复用迟滞市场 ReAttachCounterFeatures 同款，
        //   AddFeatureRelatedToEvent 内部按 identifier 去重 ⇒ 幂等，多跑不叠）。
        // 日志：补贴 N 条 / 跳过 M 条（已有）。

        /// <summary>对店内所有物品重贴事件特征（幂等）。返回 (补贴数, 已有跳过数)。</summary>
        internal static (int attached, int skipped) ReattachStoreEventFeatures(string reason)
        {
            int attached = 0, skipped = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return (0, 0);
                attached += ReattachOnGrid(entry.frontInvinvElement, ref skipped);
                attached += ReattachOnGrid(entry.backInvinvElement, ref skipped);
                attached += ReattachOnGrid(entry.invElement, ref skipped);
                attached += ReattachOnGrid(entry.showcaseElement, ref skipped);
                if (attached > 0 || skipped > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 囤货居奇：补贴事件特征 " + attached + " 条 / 跳过 " + skipped
                              + " 条（已有）（" + reason + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 囤货居奇：补贴事件特征失败 " + e.Message); }
            return (attached, skipped);
        }

        private static int ReattachOnGrid(GameGridInventory grid, ref int skipped)
        {
            if (grid == null) return 0;
            List<GameItem> items = null;
            try { items = GraphUtils.FindAllChildrenType<GameItem>(grid); }
            catch { try { items = grid.childItems; } catch { return 0; } }
            if (items == null) return 0;
            int n = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                try
                {
                    int before = it.itemFeatures != null ? it.itemFeatures.Count : 0;
                    it.RemoveFeatureRelatedToEvent();     // GameItem.cs:2224
                    it.AddFeatureRelatedToEvent();        // GameItem.cs:2268（内部按 identifier 去重，幂等）
                    int after = it.itemFeatures != null ? it.itemFeatures.Count : 0;
                    if (after > before) n++;
                    else skipped++;
                }
                catch { }
            }
            return n;
        }

        /// <summary>读档后补一次（Plugin.HandleGameLoadedLate 调）。</summary>
        internal static void OnGameLoaded()
        {
            try { if (CornerMarketActive) ReattachStoreEventFeatures("读档"); } catch { }
        }

        /// <summary>事件激活时补一次（StoreEventManager.ActivateEvent 的 Postfix）。</summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.ActivateEvent))]
        internal static class ActivateEventPatch
        {
            private static void Postfix()
            {
                try { if (CornerMarketActive) ReattachStoreEventFeatures("事件激活"); } catch { }
            }
        }

        // ② 人力成本 dsp_labor_cost（cost=-2）
        //
        // 「要付的钱 +30%」的两处标的，现在**两处都做了**，而且互不叠加（各管各的字段）：
        //   a) 王尔德的人脉网络 = `NetworkUpgrade.GetCost()`（NetworkUpgrade.cs:937-956）⇒ Postfix ×1.355。
        //   b) 夜间服务费 = `StoreService.cost` ⇒ 挂**外层** `PlayerStore.UpdateServiceCost()`（PlayerStore.cs:1232）
        //      的 Postfix（不是 `StoreService.UpdateCost()`，原因见下面 LaborCostServicePatch 的说明）。
        //
        // 为什么不动 EndNight：UpdateCost 的每个分支都是「从基准值重算写回 cost」
        // （`cost = WILD_FIXER_FEE[tier-1]` / `cost = dayCounter/10+3` / `cost = (dayCounter/10+5) *
        // powerCostMultiplier` / `cost = GetTotalEstimatedValue()/400+3` …见 StoreService.cs:221-320），
        // 不是自增累乘 ⇒ Postfix 再乘是**幂等**的（重复调用不会一天涨一轮）。
        // 调用链：`PlayerStore.EndDay()`（PlayerStore.cs:1683-1689 的 `UpdateServiceCost()`）
        //   → `PlayerStore.UpdateServiceCost()`（:1232，遍历 storeService 逐个 `item.UpdateCost()`）
        //   → 当晚 `PlayerStore.EndNight()` 的扣款循环（PlayerStore.cs:1709-1719
        //      `playerCash -= item.cost; RunStats.OnServicePaid(item.id, item.cost);`）
        //   ⇒ 显示与实扣读的是同一个 `cost`，改 UpdateCost 的结果两边一致。
        //   ⇒ 也不用复活 EndNight 的临时改价那套（`_savedCosts/_savedServices` 保持已删除状态）。
        //
        // ⚠ 不是所有服务都会被 UpdateCost 重算 —— 逐个核过：
        //   · **会被重算**（Postfix 直接乘，幂等）：
        //     WILD_FIXER / JANITORIAL_SERVICE / POWER_SERVICE / CURRENT_CONVERTER_SERVICE /
        //     DEBRIS_REMOVAL_SERVICE / BUTCHER_HUNTING_SERVICE / INSURANCE_SERVICE。
        //     （CURRENT_CONVERTER_SERVICE 的价其实走 `CurrentConverterHelper.UpdateServiceCost(service)`
        //      这一支：CurrentConverterHelper.cs:276-307，末尾 `service.cost = Mathf.CeilToInt(num)`，
        //      同样是重算写回，所以也幂等。）
        //   · **不会被重算**（UpdateCost 里没有它们的分支，cost 一直是 StoreServiceSheet 里的常数）：
        //     SEC_INFORMANT(10) / BUY_REFERAL(10) / SELL_REFERAL(10) / CRIMINEL_NETWORK(45) /
        //     HYPERTECH_SMUGGLER_SERVICE(500) / CARTEL_PROTECTION(0)
        //     （StoreServiceSheet.cs:61/73/84/95/118/50）。
        //     这几条如果直接「乘当前 cost」会**跨夜复利**（cost 是 [ES3Serializable]，涨完还会存进档），
        //     所以改用「基准价存 ModData，只在基准上乘」：key = dsp_labor_base_<服务id>，
        //     每个存档各自记一次基准，读档后仍然只乘一次。
        //
        // ⚠ `StoreService.ApplyDifficultyStart()`（StoreService.cs:214-222）在开局给 POWER/JANITORIAL/
        //   INSURANCE 三条各 `cost += startXxxCostBonus`，而 UpdateCost 里 POWER/JANITORIAL 是
        //   **按天数重算覆盖**（`cost = dayCounter/10+5 …`）、INSURANCE 是 `GetTotalEstimatedValue()/400+3`，
        //   所以那三个难度起步加价本来就会被当晚 UpdateCost 洗掉 —— 这是原版既有行为，不是我们要修的 bug，
        //   只是记一笔：本特质乘出来的价也同样会被下一次 UpdateCost 重算「重置为基准价×1.355」，
        //   不会累积、不会丢（每次重算后 Postfix 都会再乘一遍）。
        //   （`retailMarkup` 与 LANDLORD_GRACE 的赋值不受影响。）
        // =====================================================================================
        internal static bool LaborCostActive => SafeHas(StartingOptions.PerkLaborCost);
        // owner 2026-12-05：30% → 35%
        private const float LaborCostMultiplier = 1.35f;

        [HarmonyPatch(typeof(NetworkUpgrade), nameof(NetworkUpgrade.GetCost))]
        internal static class LaborCostNetworkPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!LaborCostActive || __result <= 0) return;
                    int before = __result;
                    __result = (int)Math.Round(__result * LaborCostMultiplier);
                    DiagSwitch.Log(Plugin.LogTag + " 人力成本：人脉网络费用 " + before + " → " + __result);
                }
                catch { }
            }
        }

        /// <summary>会被 UpdateCost 从基准值重算的服务 id（乘完幂等）。</summary>
        private static readonly HashSet<string> LaborRecomputedIds = new HashSet<string>
        {
            "WILD_FIXER",
            "JANITORIAL_SERVICE",
            "POWER_SERVICE",
            "CURRENT_CONVERTER_SERVICE",
            "DEBRIS_REMOVAL_SERVICE",
            "BUTCHER_HUNTING_SERVICE",
            "INSURANCE_SERVICE",
        };

        private const string LaborBaseKeyPrefix = "dsp_labor_base_";

        /// <summary>
        /// 夜间服务费 ×1.355，挂在**外层** `PlayerStore.UpdateServiceCost()`（PlayerStore.cs:1232）的 Postfix 上，
        /// 而不是挂在每个服务的 `StoreService.UpdateCost()` 上 —— 因为本 mod 里 `NewPerks.ServiceCostKeepPatch`
        /// 已经对 `UpdateCost` 做了 Postfix，会把清洁费/保险**盖成固定价**；两个 Postfix 谁先跑是一个
        /// 不确定的排序问题。挂外层之后：内层所有（原版 + NewPerks 的校正）都算完 → 我们最后乘，顺序确定。
        /// 内层每个分支都是从基准值重算（见上方说明），所以每天只乘一次、不复合。
        /// 调用时机：`PlayerStore.EndDay()`（PlayerStore.cs:1683-1689）→ 当晚 EndNight 扣款前。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.UpdateServiceCost))]
        internal static class LaborCostServicePatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null) return;
                    if (!LaborCostActive) return;
                    var services = __instance.storeService;
                    if (services == null || services.Count == 0) return;

                    for (int i = 0; i < services.Count; i++)
                    {
                        ApplyLaborBoost(services[i], recomputedBase: true);
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// 把一条服务的 cost 乘 1.35。
        /// <paramref name="recomputedBase"/> = true 表示调用方刚刚让 UpdateCost 从基准值重算过这条服务
        /// （可以安全地「在当前值上乘」）；false 表示这条服务的 cost 不会被重算（常数价），
        /// 必须固定在 ModData 记下的基准价上乘，否则会跨夜/跨档复利。
        /// </summary>
        private static void ApplyLaborBoost(StoreService service, bool recomputedBase)
        {
            try
            {
                if (service == null) return;
                string id = service.id;
                if (string.IsNullOrEmpty(id)) return;

                int before = service.cost;
                if (before <= 0) return;              // 0 元服务（停电/发电塔/黑市发电机/卡特尔保护）保持 0

                int after;
                if (recomputedBase && LaborRecomputedIds.Contains(id))
                {
                    after = RNG.MultiplyAndRound(before, LaborCostMultiplier);
                }
                else
                {
                    string key = LaborBaseKeyPrefix + id;
                    int baseCost = -1;
                    try { baseCost = ModData.GetInt(key, -1); } catch { baseCost = -1; }
                    if (baseCost <= 0)
                    {
                        baseCost = before;
                        try { ModData.SetInt(key, baseCost); } catch { }
                    }
                    after = RNG.MultiplyAndRound(baseCost, LaborCostMultiplier);
                }

                if (after == before) return;
                service.cost = after;
                DiagSwitch.Log(Plugin.LogTag + " 人力成本：" + id + " 原价 " + before + " → 新价 " + after);
            }
            catch { }
        }

        /// <summary>
        /// 闭店面板自己会重跑两条服务的 `UpdateCost()`（EndOfDayUIManager.cs:170-181
        /// `GetDebrisRemovalService()?.UpdateCost()` / `GetCurrentConverterService()?.UpdateCost()`，
        /// 在玩家按「结束这一天」**之前**），那会把基准价重算回来 ⇒ 面板上这两行会显示未加价的价格，
        /// 与当晚实扣不一致。这里在面板建好之后再补一次 ×1.355（这两条刚刚重算过，乘当前值幂等）。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class LaborCostEndOfDayPanelPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!LaborCostActive) return;
                    var store = PlayerStore.Instance;
                    var services = store != null ? store.storeService : null;
                    if (services == null) return;
                    for (int i = 0; i < services.Count; i++)
                    {
                        var service = services[i];
                        if (service == null) continue;
                        if (service.id != "DEBRIS_REMOVAL_SERVICE" && service.id != "CURRENT_CONVERTER_SERVICE") continue;
                        ApplyLaborBoost(service, recomputedBase: true);
                    }
                }
                catch { }
            }
        }

        // =====================================================================================
        // ③ 装修 dsp_renovation（cost=2）—— owner 2026-11-28 改规格后的版本：
        //    「第一周不会有顾客，房东也不会收租。开局获得店铺翻新I。」
        //    （旧版的「基础吸引力 +100」作废；「普通顾客」也改成「顾客」一个都不来。）
        //
        //    a) 开局从第 **-6** 天起：
        //       官方入口 = `PlayerStore.startingDay`（PlayerStore.cs:188，`[ES3NonSerializable]`，
        //       不是存档字段）→ `StartNewGame()` 里 `StoreStation.Instance.dayCounter = startingDay`
        //       （PlayerStore.cs:806）。我们在 `StartNewGame` 的 Postfix 里把两者都改成 -6；
        //       `StoreStation.dayCounter` 是 `[ES3Serializable]`（StoreStation.cs），所以负数跟着存档走，
        //       读档后仍是同一套（不需要额外的 ModData 标记，跨读档天然稳）。
        //    b) 天数 < 1 时不来顾客：判据就是 `StoreStation.dayCounter < 1`。
        //       拦在 `StoreClientManager.GetNormalCustomerCount()`（StoreClientManager.cs:1390）的 Postfix 里归零
        //       —— 它只喂「随机顾客」那条（StoreClientManager.cs:1346 `HandleNormalClient`）。
        //       非跳过教程的档本来就有一段引导期保护（`!skipIntro && dayCounter <= 13` 直接 return，
        //       StoreClientManager.cs:1371），**会漏的只有 skipIntro 档**（那里只挡 `dayCounter == 1`），
        //       所以这一条正好补上那个洞。
        //    c) 开局获得「店铺翻新I」：原版 `RENOVATION1`
        //       （NetworkUpgradeList.cs:1123 `CreateRenovation1()`，成本常数 RENOVATION1_COST=500，
        //       吸引力常数 RENOVATION_ATTRACTIVENESS=150）。
        //       走 `NetworkUpgrade.Unlock()`（NetworkUpgrade.cs:880-897）：`state = 2` + 跑
        //       `NetworkUpgradeList.UnlockActions["RENOVATION1"]`（NetworkUpgradeList.cs:460-464
        //       `baseStoreAttractiveness += 150`）+ `ModHook.FireOnNetworkUpgradeUnlocked`。
        //       ⚠ 不用 `MarkUnlockedSilently`（NetworkUpgrade.cs:1094-1099）—— 它只写 state、**不跑加成**。
        //    d) 房东不收租：租金日**不是**靠 `dayUntilRent` 触发的 —— `PayRentCheck()` 在全工程没有代码
        //       调用方（只有定义 PlayerStore.cs:1460），真正的开关是
        //       `AdvCalendarUIManager.HandleInnateEvent()` 里的 `PlayerStore.Instance.IsPayingRent()`
        //       （AdvCalendarUIManager.cs:158）再 `dayCounter % 7 == 0` 激活/排队租金日（:161-175）。
        //       从 -6 起算，第一个 `%7==0` 恰好是 **day 0**（第一周最后一天），所以「-6 之后租金日自然还没到」
        //       并**不**成立 ⇒ 必须补这一刀：`IsPayingRent()` 的 Postfix 在 day < 1 时返回 false，
        //       租金日事件既不激活也不入队（真正的扣款入口 `OnRentPaid` 也就不会被走到）。
        //
        // ⚠ 负天数影响面（owner 要求写清；已按 _dump\game_now 全量扫过 `dayCounter % 7` / `/ 7`）：
        //   · 会「坏」但不崩：`StoreCalendar.GetDayOfWeek()`（StoreCalendar.cs:49-61）的 switch 只覆盖 0..6，
        //     负数落 `_ => "Error"` ⇒ 第一周 HUD 会显示 "Error"。本文件用 Postfix 做归一化修文本。
        //   · 周常见（`%7==N` 的商贩/事件、银行分红 Dividend.cs:82、股东分红 ShareholderHelper.cs:82、
        //     彩票 `%7==6`、AfterhourEventDefinition.cs:66 的星期枚举强转）在第一周全部为 false ⇒ 静默不触发。
        //   · `StoreService` 费用用 `dayCounter / 10`、`/ 5`（StoreService.cs:247-267），负数向零截断 ⇒ 略便宜
        //     （owner 2026-11-28 明确：**知道就行，不用修**）。
        //   · `StoreStation.StartDay()` 的 `dayCounter % 5 == 0`（StoreStation.cs:65）在 day=-5 命中
        //     （负模为 0），会走 `wrongfulReportCount--`，无该计数时为无感。
        //   · 未发现负下标 / 数组越界路径（switch 都带 `_`，取模只做等值比较）。
        //   · 日历条的「周首日」推算（AdvCalendarUIManager.cs:117-120）会错位一周 —— 纯视觉，
        //     owner 2026-11-28 决定只修星期文本、这条接受。
        // =====================================================================================
        internal static bool RenovationActive => SafeHas(StartingOptions.PerkRenovation);

        /// <summary>第一周 = 天数还没到 1（起始日被压到 -6，所以 -6..0 共 7 天）。</summary>
        internal static bool BeforeDayOne()
        {
            try
            {
                if (!RenovationActive) return false;
                var station = StoreStation.Instance;
                return station != null && station.dayCounter < 1;
            }
            catch { return false; }
        }

        private const int RenovationStartDay = -6;
        private const string Renovation1Id = "RENOVATION1";

        /// <summary>开局：起始日压到 -6 + 直接拥有「店铺翻新I」。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class RenovationStartPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null || !RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null) return;

                    // 80 天环游地球（dsp_around_world_80）自己会把 dayCounter 拨到 80
                    // （AroundTheWorld80.cs:53，调用点在 StartingOptions.cs:741，晚于 StartNewGame）。
                    // 两个一起选时以 80 天局为准：不压 -6，否则开局天数会被我们改掉。
                    if (SafeHas(StartingOptions.PerkAroundWorld80))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 装修：本局同时选了 80 天环游地球 → 不压起始日（以第 80 天为准）");
                        return;
                    }

                    __instance.startingDay = RenovationStartDay;
                    station.dayCounter = RenovationStartDay;
                    // 面板上的「还有几天交租 / 还有几天还贷」读的是这两个计数（AdvCalendarUIManager.cs:263-273
                    // → GetFormattedDayDisplay），StartNewGame 原本是 6 / 12（PlayerStore.cs:819-820）。
                    // 起始日整体前移 7 天，这里也 +7，否则第一周会显示「还有 -7 天」这种负数。
                    __instance.dayUntilRent = 6 + 7;
                    __instance.dayUntilLoan = 12 + 7;
                    DiagSwitch.Log(Plugin.LogTag + " 装修：起始日压到第 " + RenovationStartDay + " 天（day<1 期间无顾客、无租金）");

                    // 开局送「店铺翻新I」：Unlock() 会跑 baseStoreAttractiveness += 150 的官方加成
                    try
                    {
                        var upgrades = __instance.networkUpgrade;
                        if (upgrades != null && upgrades.TryGetValue(Renovation1Id, out var upgrade) && upgrade != null)
                        {
                            if (!upgrade.IsUnlocked()) upgrade.Unlock();
                            DiagSwitch.Log(Plugin.LogTag + " 装修：开局获得「店铺翻新I」（attractiveness +150，state="
                                      + upgrade.state + "）");
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 装修：网络升级表里找不到 " + Renovation1Id + "，本次没送成");
                        }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 装修：送「店铺翻新I」失败 " + e.Message); }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 装修：起始日调整失败 " + e.Message); }
            }
        }

        /// <summary>day < 1 时普通/随机顾客一个都不生成。</summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class RenovationNoCustomerPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!BeforeDayOne()) return;
                    if (__result == 0) return;
                    int before = __result;
                    __result = 0;
                    DiagSwitch.Log(Plugin.LogTag + " 装修：day<1 不生成顾客（" + before + " → 0）");
                }
                catch { }
            }
        }

        /// <summary>
        /// 【审计 2026-11-26 定位的第二条路径】day < 1 时连 `CheckRentDay()` 一起跳过。
        ///
        /// 房东上门有两条路：
        ///   ① `AdvCalendarUIManager.HandleInnateEvent()` 激活/排队 `rent_day` 事件
        ///      （AdvCalendarUIManager.cs:158-175）—— 上一条 IsPayingRent 的 Postfix 已经挡住；
        ///   ② **`StoreClientManager.CheckRentDay()`**（StoreClientManager.cs:508-560）——
        ///      每天生成客户时被调用（StoreClientManager.cs:187），判据是 `GetRentDayCounter() == 0`
        ///      （:510），而 `GetRentDayCounter()`（PlayerStore.cs:1509-1513）= `(7 - dayCounter % 7) % 7`
        ///      ⇒ **`dayCounter % 7 == 0` 时就是 0**。装修把起始日压到 -6，day 0（第一周最后一天）
        ///      正好 `0 % 7 == 0` → 房东照样上门。这条之前漏了。
        /// 同一天这里还会塞 merchant（:540）和可能的 loan_shark（:546-…），「第一周无顾客」应当全挡，
        /// 所以直接跳过整个方法最干净。
        /// 另：`RenovationStartPatch` 里把 `dayUntilRent` 改成 13 **对判定无效** —— GetRentDayCounter()
        /// 不读 dayUntilRent，它只用于日历面板显示「还有几天交租」。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckRentDay))]
        internal static class RenovationNoRentDayClientPatch
        {
            private static bool Prefix()
            {
                try
                {
                    if (!BeforeDayOne()) return true;
                    DiagSwitch.Log(Plugin.LogTag + " 装修：day<1，跳过 CheckRentDay（房东/商人/放债人不来）");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>day < 1 时不当「该交租的人」，租金日事件不激活也不入队。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.IsPayingRent))]
        internal static class RenovationNoRentPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (!__result) return;
                    if (!BeforeDayOne()) return;
                    __result = false;
                }
                catch { }
            }
        }

        /// <summary>负天数的星期文本归一化：原版 switch 只认 0..6，负数会显示 "Error"。</summary>
        [HarmonyPatch(typeof(StoreCalendar), nameof(StoreCalendar.GetDayOfWeek))]
        internal static class RenovationWeekdayPatch
        {
            private static readonly string[] WeekdayKeys =
            {
                "mech_calendar_sunday",     // 0
                "mech_calendar_monday",     // 1
                "mech_calendar_tuesday",    // 2
                "mech_calendar_wednesday",  // 3
                "mech_calendar_thursday",   // 4
                "mech_calendar_friday",     // 5
                "mech_calendar_saturday",   // 6
            };

            private static void Postfix(ref string __result)
            {
                try
                {
                    if (!RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null || station.dayCounter >= 0) return;
                    int idx = ((station.dayCounter % 7) + 7) % 7;
                    __result = LocHelper.GetLocalizedMechanic(WeekdayKeys[idx]);
                }
                catch { }
            }
        }

        // =====================================================================================
        // ④ 显示层「第几天」归一化（owner 2026-11-28 追加要求）
        //
        // 内部 `dayCounter` 从 -6 起算，但玩家看到的**不能是「第 -6 天」**。
        // 做法：只在这几个**纯展示**方法执行期间把 `dayCounter` 临时 +7，方法一结束就还原
        //   （用 Finalizer 而不是 Postfix：方法抛异常也会还原，避免把移位后的值留在存档字段里）。
        //   归一化后开局显示「第 1 天」，星期也顺势对上（`dayCounter % 7` 用移位后的值）。
        //
        // 已归一化的显示点（逐个核实过，都是在方法体内直接读 `StoreStation.Instance.dayCounter`）：
        //   · `EndOfDayUIManager.InitUI()`（EndOfDayUIManager.cs:164-172，`ui_end_of_day` + 天数）
        //   · `StoreCalendar.Update()`（StoreCalendar.cs:27-44，`mech_calendar_day` + 星期）
        //   · `RunSummaryUI.BuildOverview(...)`（RunSummaryUI.cs:387，`ui_run_summary_days_survived`）
        //   · `SavePreviewData.GenerateData()`（SavePreviewData.cs:61-73，`dayCount`，**存档预览里的天数**；
        //     这条不需要移位，直接 Postfix 把字段 +7）
        //
        // 没动的显示点（已知，写清楚免得以后当成新 bug）：
        //   · `AdvCalendarUIManager.OpenUI()` 的日历条周首日推算（AdvCalendarUIManager.cs:117-123）——
        //     负天数下「本周第一天」会算成 1，日历条整体错位一周。**owner 2026-11-28 知情并同意先不动。**
        //   · `CalendarDayElement.SetElement(...)` 每天格子里的数字同样按内部天数排（属于上面那条日历条）。
        //   · `StartOfDayUIManager` / 交租提示读的是 `GetRentDayCounter()`（= dayUntilRent 口径），
        //     本来就不显示 dayCounter，无需处理；`dayUntilRent/dayUntilLoan` 已在开局补了 +7
        //     （见 RenovationStartPatch），所以不会出现「还有 -7 天」。
        //   · `LouOperativeHelper` 里带 dayCounter 的那串是**开发者日志**，玩家看不到，不动。
        // =====================================================================================
        private static int _displayShiftDepth;
        private static bool _displayShiftApplied;
        private static int _displayShiftSavedDay;

        private static void PushDisplayDay()
        {
            _displayShiftDepth++;
            if (_displayShiftDepth != 1 || _displayShiftApplied) return;
            try
            {
                if (!RenovationActive) return;
                var station = StoreStation.Instance;
                if (station == null) return;
                int raw = station.dayCounter;
                if (raw >= 0) return;                 // 已经是正常天数（比如 80 天局）→ 不动
                _displayShiftSavedDay = raw;
                station.dayCounter = raw + 7;         // -6 → 1，开局就显示第 1 天
                _displayShiftApplied = true;
            }
            catch { }
        }

        private static void PopDisplayDay()
        {
            if (_displayShiftDepth > 0) _displayShiftDepth--;
            if (_displayShiftDepth > 0 || !_displayShiftApplied) return;
            _displayShiftApplied = false;
            try
            {
                var station = StoreStation.Instance;
                if (station != null) station.dayCounter = _displayShiftSavedDay;
            }
            catch { }
        }

        /// <summary>每日结算面板标题上的天数（EndOfDayUIManager.cs:171）。</summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class RenovationDayDisplayEndOfDay
        {
            private static void Prefix() { PushDisplayDay(); }
            private static void Finalizer() { PopDisplayDay(); }
        }

        /// <summary>HUD 日历上的「第 N 天 星期X」（StoreCalendar.cs:42）。</summary>
        // 目标方法是 `private void Update()`（StoreCalendar.cs:27），nameof 跨程序集取不到私有成员
        // ⇒ 用字符串名（项目里已有先例，如 Byproduct.cs:1019 的 "TryAddDirectSellingItemToTable"）。
        [HarmonyPatch(typeof(StoreCalendar), "Update")]
        internal static class RenovationDayDisplayCalendar
        {
            private static void Prefix() { PushDisplayDay(); }
            private static void Finalizer() { PopDisplayDay(); }
        }

        /// <summary>局末结算里的「存活天数」（RunSummaryUI.cs:387）。</summary>
        // `private static void BuildOverview(...)`（RunSummaryUI.cs:355）同样是私有 ⇒ 用字符串名。
        [HarmonyPatch(typeof(RunSummaryUI), "BuildOverview")]
        internal static class RenovationDayDisplayRunSummary
        {
            private static void Prefix() { PushDisplayDay(); }
            private static void Finalizer() { PopDisplayDay(); }
        }

        /// <summary>存档预览里的天数（SavePreviewData.cs:67）。</summary>
        [HarmonyPatch(typeof(SavePreviewData), nameof(SavePreviewData.GenerateData))]
        internal static class RenovationDayDisplaySavePreview
        {
            private static void Postfix(SavePreviewData __result)
            {
                try
                {
                    if (__result == null) return;
                    if (!RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null || station.dayCounter >= 0) return;
                    __result.dayCount = station.dayCounter + 7;
                }
                catch { }
            }
        }

        // =====================================================================================
        // 装修诊断（owner 2026-11-27 报「第一周房东还是来收租」且日志里**一行装修日志都没有**）
        //
        // 目的：一眼分辨是「根本没选上这个特质」还是「选了但 Has() 读不到」，再决定改哪边。
        // 打点时机：插件 OnEnable（最早，能看出 mod 本身有没有跑起来）+ 每次开门（那时存档/PlayerStore 已就绪，
        // 能列出真正的 startingPerks 清单）。日志形如：
        //   装修诊断（开门）：Has=False day=-6 startingPerks=dsp_cracker_start,dsp_renovation
        // =====================================================================================
        internal static void LogDiag(string where)
        {
            try
            {
                bool has = false;
                try { has = SafeHas(StartingOptions.PerkRenovation); } catch { }
                int day = int.MinValue;
                try { day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : int.MinValue; } catch { }
                var ids = new System.Text.StringBuilder();
                try
                {
                    var store = PlayerStore.Instance;
                    var list = store != null ? store.startingPerks : null;
                    if (list != null)
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            var sp = list[i];
                            if (sp == null) continue;
                            string id = null;
                            try { id = sp.id; } catch { }
                            if (string.IsNullOrEmpty(id)) continue;
                            if (ids.Length > 0) ids.Append(',');
                            ids.Append(id);
                        }
                    }
                }
                catch { }
                DiagSwitch.Log(Plugin.LogTag + " 装修诊断（" + where + "）：Has=" + has + " day=" + day
                          + " startingPerks=" + (ids.Length > 0 ? ids.ToString() : "(空或存档未就绪)"));
            }
            catch { }
        }

        // ---- 统一的 SafeHas（读特质时不抛异常）----
        private static bool SafeHas(string perkId)
        {
            try { return StartingOptions.Has(perkId); } catch { return false; }
        }
    }
}
