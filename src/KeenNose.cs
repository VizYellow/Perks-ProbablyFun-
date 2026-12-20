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
    ///   · 生效事件 = `StoreStation.Instance.storeEventManager.GetActiveEvents()`（`StoreEventManager.cs:79-83`）
    ///     **再过滤**：只有 `negociationDatas` 里至少有一条 `value != 0` 的价格修正才算
    ///     （原版算价也是只读这张表，`GameItem.cs:1906-1917`；见 `ActiveEventCount`）；
    ///   · 两条价格链：实价 `GameItem.GetNegociatedValue()`（`GameItem.cs:1740-1755`）、
    ///     展示价 `GameItem.GetCurrentValue(...)`（`:1771-1814`）。我们用 Postfix **乘算**，
    ///     不改特征表，所以和「囤货居奇」那套临时屏蔽事件特征（`Trait34.cs:171-237`）互不干扰。
    /// </summary>
    internal static class KeenNose
    {
        internal const string PerfumeId = "neuroactive_perfume";

        /// <summary>每个生效事件的交易奖励百分比（owner 定稿 2%）。</summary>
        internal const int PercentPerEvent = 2;

        /// <summary>单次价格修正的封顶（±%，防止未预见的循环把价格推到离谱）。</summary>
        private const double MaxPercent = 50.0;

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

        /// <summary>
        /// 当前正在生效的**价格事件**数（取不到算 0）。
        ///
        /// ⚠ 2026-12-19 玩家「青青草原慢羊羊」：没有生效事件时敏锐嗅觉也在生效
        /// （怀疑把交租日算成生效事件）。根因是 `GetActiveEvents()`（StoreEventManager.cs:79-83）
        /// 直接返回整个 `activeEvents`，里面混着两类不碰价格的事件：
        ///   · INNATE：交租日 `rent_day` / 还贷日 `mortgage_payment` / 卡特尔来访 `cartel_visit`
        ///     （EventListInnate.cs:3-55；AdvCalendarUIManager.cs:161-213 用 `ActivateEvent` 塞进
        ///     activeEvents，`negociationDatas` 为空）；
        ///   · COSMETIC：风味新闻（EventListCosmetic.cs，没有一条 `negociationDatas`），而且
        ///     `QueueEvent()` → `HandleNewEventComestic()`（StoreEventManager.cs:354-421）每天把
        ///     activeEvents 补到至少 2 个 ⇒ 原实现几乎**永远**至少 +4%。
        /// 原版算价只认 `event.negociationDatas`（GameItem.cs:1906-1917），所以这里也只数
        /// 「至少有一条 value != 0 的价格修正」的事件（同 LaggingMarket.HasPriceModifier；
        /// owner 2026-11-14 对「消息灵通」定的口径也是只看 negociationDatas，见 NewPerks2.cs:45-47）。
        /// </summary>
        internal static int ActiveEventCount()
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                // 2026-12-21 审查 P3-2：价格求值热路径 —— 原版 GetActiveEvents() 每次排序 + new List；
                // GetActiveEventsForPricing() 同帧同版本只算一次（IReadOnlyList，别改它）。
                var events = mgr != null ? mgr.GetActiveEventsForPricing() : null;
                if (events == null) return 0;
                int n = 0;
                for (int i = 0; i < events.Count; i++)
                {
                    if (HasPriceEffect(events[i])) n++;
                }
                return n;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 这条事件是否对价格生效：`negociationDatas` 里至少有一条 `value != 0`。
        /// 交租日等 INNATE、风味 COSMETIC 的列表为空 → 不计；纯加顾客/纯剧情的事件也不计。
        /// </summary>
        private static bool HasPriceEffect(StoreEvent ev)
        {
            try
            {
                var list = ev != null ? ev.negociationDatas : null;
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var nd = list[i];
                    if (nd != null && nd.value != 0) return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>按方向算出的百分比：我方买 −2N%、我方卖 +2N%，单次封顶 ±50%。</summary>
        private static double BonusPercent(bool playerBuys, int eventCount)
        {
            double pct = PercentPerEvent * eventCount * (playerBuys ? -1.0 : 1.0);
            if (pct > MaxPercent) pct = MaxPercent;
            if (pct < -MaxPercent) pct = -MaxPercent;
            return pct;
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
                    WarnOnce("no-event", Plugin.LogTag + " 敏锐嗅觉：有特质但**当前没有任何价格事件生效**"
                             + "（只数 negociationDatas 带 value != 0 的事件；交租日/风味 COSMETIC 等不算）"
                             + "，所以没有任何交易加成（如果你在界面上看到带价格修正的事件，请把这一行发作者）");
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

                // 方向与封顶都收在 BonusPercent 里；界面行也调它，显示与实际不会判反。
                double pct = BonusPercent(buys.Value, n);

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

        // ---------------------------------------------------------------- 议价界面显示

        /// <summary>
        /// 在议价面板的价格明细里显示「敏锐嗅觉」；百分比由游戏系统按 ItemFeature 的数值自己写。
        ///
        /// 原版 `NegociationUIManager.BuildExpandedRow`（:1314-1405）只渲染
        /// `item.itemFeatures` 里登记过的因素（`AddFeatureSection`，:1407-1422），我们的乘算
        /// 补丁没在那张表里，所以像「前助理」那样（FormerAssistant.cs:309-406）在
        /// `AddFeatureSection` 的 Postfix 里往 sections 塞一个**纯显示**的 ItemFeature：
        ///   · 这个对象只存在于此处的局部 list，**不进** `item.itemFeatures` → 不动任何价格；
        ///   · `preExposeValueModifier` / `valueModifier` 只用于让 `GetPublicDisplay()`
        ///     （ItemFeature.cs:190-209）自动拼出和原版因素行一致的「(±N%)」后缀；
        ///   · 方向、事件数、封顶与 `Adjust` 共用 `PlayerBuys` / `ActiveEventCount` / `BonusPercent`；
        ///   · 名称只用 `dsp_keen_nose_name`（owner 2026-12-20：不要自己拼「×N」，游戏系统会写 ×n%），
        ///     **不新增本地化 key**（新增会让工程 CSV 与工坊 content CSV 的键集不一致，build 门禁会拦）。
        /// </summary>
        [HarmonyPatch(typeof(NegociationUIManager), "AddFeatureSection")]
        internal static class BargainDisplayPatch
        {
            private static void Postfix(GameItem item, ItemFeature.ValueStage stage, string title,
                List<(string, List<ItemFeature>)> sections)
            {
                try
                {
                    if (stage != ItemFeature.ValueStage.Market) return;
                    if (item == null || sections == null) return;
                    if (!Active) return;

                    bool? buys = PlayerBuys(item);
                    if (buys == null) return;   // 判不出方向时实际也不会改价，界面就不写这一行

                    int n = ActiveEventCount();
                    int pct = (int)Math.Round(BonusPercent(buys.Value, n));

                    string name = Txt.Get("dsp_keen_nose_name");
                    if (string.IsNullOrEmpty(name) || name == "dsp_keen_nose_name") name = "Keen Nose";

                    var feature = new ItemFeature();
                    feature.valueStage = ItemFeature.ValueStage.Market;
                    feature.SetPublicDisplay(name);
                    feature.SetActualDisplay(name);
                    feature.SetPreExposedValueMod(pct);
                    feature.SetValueModifier(pct);

                    for (int i = sections.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(sections[i].Item1, title, StringComparison.Ordinal))
                        {
                            sections[i].Item2.Add(feature);
                            return;
                        }
                    }
                    sections.Add((title, new List<ItemFeature> { feature }));
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 敏锐嗅觉：议价界面显示失败 " + e.Message);
                }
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
