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
    // ① 囤货居奇 dsp_corner_market（cost=3，绿：只吃「对我们有利」的事件价格修正；owner 2026-12-20 削弱为 -4，2026-12-21 中午再调为 -3）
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
        /// 也可能是 B=我们的 patch 判不出买卖方向。这两条早退以前**静默**，日志里分不出来，这里各补一条。
        ///
        /// ⚠ 2026-12-14 玩家 lige：「囤货居奇这玩意在我的日志里出现了 10288 次，占了 60%，
        ///   怀疑卡顿和它有关」。这条诊断挂在 `GameItem.GetCurrentValue` 上（一天调用上万次），
        ///   而且是**未门控的 `Debug.Log`**，加上「去重表满 512 就清空」会把同一个物品反复记 →
        ///   一天上万行、每行都在写盘，这就是卡顿来源。三个修法：
        ///   ① 走 `DiagSwitch.Log`（跟本模组其它诊断一致，默认**完全静默**）；
        ///   ② 开关关着时**连下面那段统计都不算**（每帧都在跑，省掉 GetActiveEvents 拿 List）；
        ///   ③ 去重表不再「满 512 清空」，改成**每天重置 + 每天最多 N 条**，上限由常量决定。
        /// </summary>
        private const int CornerDiagMaxPerDay = 12;

        private static int _cornerDiagDay = int.MinValue;
        private static int _cornerDiagCount;

        private static void LogCornerDiag(string why, GameItem item)
        {
            if (!DiagSwitch.Enabled) return;          // 默认关：玩家侧零输出、也不算统计
            try
            {
                // 换天就重置，避免旧一天把额度吃满；也避免清空表导致的反复记录
                int day = -1;
                try { day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { }
                if (day != _cornerDiagDay)
                {
                    _cornerDiagDay = day;
                    _cornerDiagCount = 0;
                    _cornerLogged.Clear();
                }
                if (_cornerDiagCount >= CornerDiagMaxPerDay) return;

                string id = item != null ? (item.identifier ?? "?") : "?";
                string key = "diag|" + id + "|" + why;
                if (!_cornerLogged.Add(key)) return;
                _cornerDiagCount++;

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
                          + activeEvents + " 个（第 " + _cornerDiagCount + "/" + CornerDiagMaxPerDay + " 条，当天" + day + "）");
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
        // ③ 装修 dsp_renovation（cost=2）
        //    「开场解锁店铺翻新 I。第一周不会有普通顾客，房东也不会收租。」
        //    （旧版的「基础吸引力 +100」已作废；旧实现请见下面「为什么重做」。）
        //
        // ⚠ 2026-12-09 重做（玩家报「点了装修，进游戏是**负 7 天**开局，开门营业**客人为 0**，
        //    我找了好久才发现是这个玩意搞的」）。旧实现是「把 dayCounter 压到 -6」，用
        //    「天数 < 1」来表示第一周。两个症状是同一条因果，不是两个 bug：
        //
        // ① 客人为什么是 0（dayCounter 被压进负数 ⇒ 原版所有「按天精确匹配」的调度全部落空）：
        //    · `StoreClientManager.HandleClientFromIntro()`（StoreClientManager.cs:1050-1152）
        //      整段是 `dayCounter == 1..14` 才发引导客人（导师/食物小贩/记者/发明家…）；
        //    · `HandleSkipClient()`（:573-603）是 `dayCounter == 1 / 2 / 4 / 5`；
        //    · `HandleSupplierClient()`（:1449 `dayCounter == 7`）、`HandleStoryLine` 那一串
        //      （:1161-1193 全是 `== 3/5/10/12/…`）、`StorylineSchedule`（:152 按天数解算）；
        //    · `StoreShutterButton.OnShutterDoorOpenMorning()`（:132-176）也是逐日比较发教程道具。
        //    起步 -6 ⇒ 这一大批「等于某一天」的判断一条都不命中（既不是 1 也不是 7），
        //    开门后 `clientStack` 里**一个人都没有**；再叠上我们自己的
        //    `GetNormalCustomerCount()` 归零 ⇒ 玩家看到的就是「开门营业客人为 0」。
        //
        // ② 为什么是「负 7 天」：
        //    dayCounter 从 -6 起算，要连睡 7 次「结束这一天」才到第 1 天 —— 整个开局 7 天全在 0 以下。
        //    而 `StoreStation.dayCounter` 是 `[ES3Serializable]`（StoreStation.cs:23）⇒ 负数直接写进存档；
        //    原版所有按 `dayCounter % 7` / `dayCounter / 10` / `%7==N` 算的东西也全落进负数区间：
        //      · `StoreCalendar.GetDayOfWeek()`（StoreCalendar.cs:49-61）switch 只覆盖 0..6，
        //        负数落 `_ => "Error"` ⇒ HUD 第一周星期显示 "Error"；
        //      · `AdvCalendarUIManager.OpenUI()` 的周首日推算（:117-123）在 C# 负模下恒 = 1
        //        ⇒ 日历条渲染成 -6..7（连「第 0 天」都画出来了）；
        //      · `StoreService` 夜间服务价（`dayCounter/10 + 3` 等，StoreService.cs:247-267）向零截断 ⇒ 略便宜。
        //    为了把这些掰回来，旧版又补了 5 个补丁（星期文本归一化 + 4 处「显示层临时 +7」），
        //    CalendarGuard 里还额外「临时 -7」—— 玩家在任何一处看到 -6 / -7 / 第 0 天，
        //    都只是这套「偏移值 + 再打补丁」的必然产物。
        //
        // 修法（改「表示法」，而不是继续在外围打补丁）：**dayCounter 一个都不动**，原版该 1 就是 1。
        // 「第一周」用 `dayCounter <= 7` 这个自然窗口表达（第 1..7 天），需要拦的只剩三件事：
        //   a) 普通顾客：`GetNormalCustomerCount()`（:1390）的 Postfix 归零 —— 它只喂随机顾客那条
        //      （:1346 `HandleNormalClient`）。非跳过教程的档原版本来就 `dayCounter <= 13` 不派普通顾客
        //      （:1371），所以这条真正的作用是补上 skipIntro 档（那边只挡 `dayCounter == 1`）。
        //   b) 租金：房东上门有两条路，两条都用「天数」判，都在第一周内堵住 ——
        //      ① `IsPayingRent()` Postfix 返回 false：`AdvCalendarUIManager.HandleInnateEvent()`
        //         （:158-175）既不激活也不排队 rent_day（真正扣款的 `OnRentPaid` 也就走不到）；
        //      ② `GetRentDayCounter()` Postfix +7：它 = `(7 - dayCounter % 7) % 7`（PlayerStore.cs:1509-1513），
        //         第 7 天正好 `%7 == 0` ⇒ 0（交租日）。第一周内 +7 ⇒ 读到 7，
        //         `StoreClientManager.CheckRentDay()`（:510 / :549 的 `== 0`）自然不成立。
        //         （旧版为此专门挂过一个 CheckRentDay 前缀，现在不需要了 —— 从判据本身修掉。）
        //         顺带 HUD 与日历面板的「还有几天交租」（`mech_calendar_due_in_days` /
        //         `GetFormattedDayDisplay`）也变成真话：第 1 天 13 天、第 7 天 7 天、第 8 天 6 天。
        //         ⚠ 房贷（`isPayingMortgage` 的 `mortgage_payment`，:179-192）不在这条线上，
        //           那是「还贷」不是「收租」，第一周照旧 —— owner 的规格只写房东。
        //   c) 开局送「店铺翻新 I」：原版 `RENOVATION1`
        //      （NetworkUpgradeList.cs:1123 `CreateRenovation1()`，RENOVATION1_COST=500、
        //      RENOVATION_ATTRACTIVENESS=150）。走 `NetworkUpgrade.Unlock()`（NetworkUpgrade.cs:882-898）：
        //      `state = 2` + 跑 `NetworkUpgradeList.UnlockActions["RENOVATION1"]`
        //      （:460-464 `baseStoreAttractiveness += 150`）+ `ModHook.FireOnNetworkUpgradeUnlocked`。
        //      ⚠ 不用 `MarkUnlockedSilently`（:1091-1097）—— 它只写 state、**不跑加成**。
        //
        // 显示层：dayCounter 不再有负数 ⇒ 旧的「星期文本归一化」「4 处显示层临时 +7」
        // 以及 CalendarGuard 里那段「临时 -7」**全部删除**（它们只服务于负数，
        // 留着就是下一次偏移 bug 的温床）。
        // =====================================================================================
        internal static bool RenovationActive => SafeHas(StartingOptions.PerkRenovation);

        /// <summary>
        /// 第一周 = **天数还没到 1**（owner 2026-12-11 定稿：改回从第 -6 天开局）。
        /// 起始日被压到 -6 ⇒ **-6..0 共 7 天**都算第一周，`dayCounter < 1` 就是这个区间。
        /// （中间曾短暂用过「第 1..7 天」口径，那是为了避免负天数引起的一串副作用；
        ///   现在按 owner 要求改回 -6，副作用由下面 StartPatch 的 +7 与各补丁一起处理。）
        /// </summary>
        internal static bool InFirstWeek()
        {
            try
            {
                if (!RenovationActive) return false;
                var station = StoreStation.Instance;
                return station != null && station.dayCounter < 1;
            }
            catch { return false; }
        }

        /// <summary>
        /// 装修开局起始日 = **-6**（owner 2026-12-11 定稿）。-6..0 共 7 天 = 第一周。
        /// 旧实现就是 -6（玩家记成 -7 是被别的显示位移误导）。
        /// </summary>
        private const int RenovationStartDay = -6;

        /// <summary>第一周的最后一天（供 GetRentDayCounter 补丁返回一个「永远不等于 0」的值）。</summary>
        private const int FirstWeekLastDay = 7;
        private const string Renovation1Id = "RENOVATION1";

        /// <summary>开局：起始日保持原版第 1 天 + 直接拥有「店铺翻新 I」。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class RenovationStartPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null || !RenovationActive) return;

                    // 80 天环游地球自己会把 dayCounter 拨到 80；两个同时选必冲突 ⇒ 以 80 天局为准。
                    if (SafeHas(StartingOptions.PerkAroundWorld80))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 装修：本局同时选了 80 天环游地球 → 不压起始日（以第 80 天为准）");
                        return;
                    }

                    var station = StoreStation.Instance;
                    if (station == null) return;

                    // owner 2026-12-11：改回「第 -6 天开局」（-6..0 共 7 天 = 第一周）。
                    __instance.startingDay = RenovationStartDay;
                    station.dayCounter = RenovationStartDay;
                    // 面板上的「还有几天交租 / 还贷」读的是这两个计数，原版开局是 6 / 12
                    // （PlayerStore.cs:819-820）。起始日整体前移 7 天，这里也 +7，否则会显示「还有 -7 天」。
                    __instance.dayUntilRent = 6 + 7;
                    __instance.dayUntilLoan = 12 + 7;
                    DiagSwitch.Log(Plugin.LogTag + " 装修：起始日压到第 " + RenovationStartDay
                              + " 天（day<1 期间无顾客、无租金）");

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
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 装修：开局发放失败 " + e.Message); }
            }
        }

        /// <summary>第一周内普通/随机顾客一个都不生成。</summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class RenovationNoCustomerPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!InFirstWeek()) return;
                    if (__result == 0) return;
                    int before = __result;
                    __result = 0;
                    DiagSwitch.Log(Plugin.LogTag + " 装修：第一周不生成普通顾客（" + before + " → 0）");
                }
                catch { }
            }
        }

        /// <summary>
        /// 第一周内「还有几天交租」读到的是交租日 ⇒ 让 `GetRentDayCounter()` 读到 7。
        ///
        /// 房东上门有两条路，这是第二条（详见上面 ③ 的 b 段）：
        ///   · `AdvCalendarUIManager.HandleInnateEvent()` 那条由 `IsPayingRent()` 的 Postfix 挡住
        ///     （:158-175 既不激活也不排队 rent_day）；
        ///   · `StoreClientManager.CheckRentDay()`（StoreClientManager.cs:508-553）每天生成客户时被调
        ///     （:187），判据是 `GetRentDayCounter() == 0`（:510 / :549），而
        ///     `GetRentDayCounter()`（PlayerStore.cs:1509-1513）= `(7 - dayCounter % 7) % 7`
        ///     ⇒ 第 7 天 `7 % 7 == 0` 就是 0 = 交租日，房东/商人照样上门。
        /// 所以在第一周把返回值改成 7：任何 `== 0` 的判据都不成立，也不会有别的 `== N` 判据误命中；
        /// 顺带 `StartOfDayUIManager`（:101-111）与日历面板（AdvCalendarUIManager.cs:263-273）的
        /// 「还有几天交租」也终于显示真实天数（第 1 天 13 天、第 7 天 7 天，第 8 天起回到原版口径）。
        /// ⚠ 房贷（`isPayingMortgage` 的 `mortgage_payment`，AdvCalendarUIManager.cs:176-193）不走这条，
        ///   那是「还贷」不是「收租」，第一周照旧 —— owner 的规格只写了房东。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetRentDayCounter))]
        internal static class RenovationRentDayCounterPatch
        {
            private static void Postfix(ref int __result)
            {
                try
                {
                    if (!InFirstWeek()) return;
                    __result = FirstWeekLastDay;
                }
                catch { }
            }
        }

        /// <summary>第一周内不当「该交租的人」，租金日事件不激活也不入队。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.IsPayingRent))]
        internal static class RenovationNoRentPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (!__result) return;
                    if (!InFirstWeek()) return;
                    __result = false;
                }
                catch { }
            }
        }

        // =====================================================================================
        // ④ 显示层「第几天」：**2026-12-09 整段删除**（详见上面 ③ 的 ② 段）
        //
        // 旧版这里挂 4 个补丁（EndOfDayUIManager.InitUI / StoreCalendar.Update /
        // RunSummaryUI.BuildOverview 三个「执行期间把 dayCounter 临时 +7、Finalizer 还原」，
        // 加 SavePreviewData.GenerateData 的「dayCount +7」），外加
        // `RenovationWeekdayPatch`（负数时把星期文本从 "Error" 归一化回 mech_calendar_*）。
        //
        // 它们全部只服务于「dayCounter 被压成负数」这一个前提。现在 dayCounter 走原版口径
        // （开局就是第 1 天，第 7 天 `%7 == 0` 是礼拜日），原版那几处显示天然正确，
        // 补丁留着反而有两个害处：
        //   · `StoreCalendar.Update()` 每帧都在跑，Prefix/Finalizer 里改的是**存档字段**
        //     `StoreStation.dayCounter`（[ES3Serializable]）—— 同期任何读 dayCounter 的代码
        //     都会看到临时偏移值（例如同一帧里的顾客调度、夜间服务算价）；
        //   · 一旦有人再引入负数（例如第二个改天数的特质），这套「偏移 + 补丁」还会再复制一遍。
        // ⇒ 与「负天数」一起连根删掉，显示层交还原版。
        // =====================================================================================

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

                // ⚠ 2026-12-11 修：上面把 has/day/ids 都算出来了，**却从来没有打印出来** ——
                //   正是 owner 2026-11-27 报「日志里一行装修日志都没有」的原因（函数是空的）。
                //   现在一次性把「判断装修生效所需的所有输入」打出来并算出第一周判定，
                //   玩家报「第一周没生效」时一条日志就能定性：
                //     · Has=False                → 特质没读出来（存档/选择问题）
                //     · day 不在 1..7            → 当前不在第一周
                //     · InFirstWeek=True 但顾客仍来 / 房东仍收租 → 补丁没生效（挂点问题）
                int attract = -1;
                try { attract = PlayerStore.Instance != null ? PlayerStore.Instance.GetCurrentStoreAttractiveness() : -1; } catch { }
                bool inFirstWeek = false;
                try { inFirstWeek = InFirstWeek(); } catch { }
                int rentCounter = -1;
                try { rentCounter = PlayerStore.Instance != null ? PlayerStore.Instance.GetRentDayCounter() : -1; } catch { }
                bool payingRent = false;
                try { payingRent = PlayerStore.Instance != null && PlayerStore.Instance.IsPayingRent(); } catch { }

                Debug.Log(Plugin.LogTag + " 装修诊断（" + where + "）：Has=" + has
                          + " day=" + day
                          + " InFirstWeek=" + inFirstWeek
                          + " 吸引力=" + attract
                          + " 距交租=" + rentCounter
                          + " IsPayingRent=" + payingRent
                          + " startingPerks=[" + ids + "]");
            }
            catch { }
        }

        // ---------------------------------------------------------------- 负天数的星期文本归一化
        //
        // ⚠ owner 2026-12-11 要求装修改回「第 -6 天开局」后，这条必须存在：
        //   `StoreCalendar.GetDayOfWeek()`（反编译 StoreCalendar.cs）是
        //       return (dayCounter % 7) switch { 0 => 周日, 1 => 周一, …, 6 => 周六, _ => "Error" };
        //   C# 负模下 `-6 % 7 == -6`、`-1 % 7 == -1`，全部落进 `_` ⇒ **HUD 第一周直接显示 "Error"**。
        // 修法：Postfix 覆盖返回值，把负数按 7 的周期折回 0..6 再用同一条本地化键。
        //   相位核对（原版第 0 天是周日）：-1 → 6 周六、-6 → 1 周一、-7 → 0 周日 —— 与真实星期一致。
        // 只改**文本显示**，不碰 dayCounter（那是存档字段，动了会引发别处一串偏移）。
        [HarmonyPatch(typeof(StoreCalendar), nameof(StoreCalendar.GetDayOfWeek))]
        internal static class RenovationWeekdayPatch
        {
            private static void Postfix(ref string __result)
            {
                try
                {
                    if (!RenovationActive) return;
                    var station = StoreStation.Instance;
                    if (station == null) return;
                    int day = station.dayCounter;
                    if (day >= 0) return;                       // 正常天数不用管

                    int week = ((day % 7) + 7) % 7;             // 负模归一化
                    string[] keys =
                    {
                        "mech_calendar_sunday", "mech_calendar_monday", "mech_calendar_tuesday",
                        "mech_calendar_wednesday", "mech_calendar_thursday",
                        "mech_calendar_friday", "mech_calendar_saturday",
                    };
                    __result = LocHelper.GetLocalizedMechanic(keys[week]);
                }
                catch { }
            }
        }

        // ---- 统一的 SafeHas（读特质时不抛异常）----
        private static bool SafeHas(string perkId)
        {
            try { return StartingOptions.Has(perkId); } catch { return false; }
        }
    }
}
