using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 迟滞市场（`dsp_lagging_market`，-1 点绿；清单 L117-119，2026-12-20 最终权威）：
    ///   ① 事件**多持续一天**——2026-12-21 lead 决定按清单字面扩到**全部非 permanent 事件**；
    ///   ② 事件在**首日**只产生**一半**效果（次日恢复全额）——只对带 `negociationDatas`
    ///      数值/价格修正的事件生效；非数值事件（布尔、刷新客户、阵营修正、Action 回调）无法安全减半，
    ///      首日保持全额（清单字面局限，已在交付说明中告知 owner）。
    ///
    /// 反编译依据（0.46D）：
    ///   · `StoreEvent.duration`（StoreEvent.cs:44）、`totalDuration`（:47）、`startDay`（:50）、
    ///     `currentDay`（:53）、`isPermanent`（:56）、`negociationDatas`（:65；元素值 `NegociationData.value`
    ///     见 NegociationData.cs:9）；
    ///   · 生命周期：`StoreEventManager.ActivateEvent(storeEvent, debugLog, force)`（:217-221）
    ///     → `storeEvent.OnEventActive()`（:218；内部 `totalDuration = duration; startDay = dayCounter`，
    ///     StoreEvent.cs:136-137）→ `ApplyCooldown(storeEvent, duration + cooldown)`（:220）；
    ///     每天 `StoreEventManager.OnDayStart()` 逐个 `OnDayStart()`（:96 → StoreEvent.cs:164-171，`currentDay++`）；
    ///     每天 `StoreEventManager.OnDayEnd()` 逐个 `OnDayEnd()`（:160 → StoreEvent.cs:173-179，`duration--`），
    ///     `duration <= 0` 时 `DeactivateEvent`（:161-164）。
    ///   · ⇒ 在 `ActivateEvent` 的 **Prefix** 里 `duration += 1`：多持续一天，而且 :220 的 cooldown
    ///     会顺带按加长后的 duration 算（审计建议的口径）。
    ///   · 「首日一半效果」= 激活那一刻把 `negociationDatas[i].value` 减半并记下原值，
    ///     等该事件 `currentDay` 变成 1（第二天开始）再还原 —— 只临时改，不永久改数值。
    ///     原值同时写进存档（`dsp_lag_half:<identifier>:<startDay>`），防止「首日存档 → 读档」时
    ///     减半值被固化；读档后由 `ReconcileAfterLoad()` 兜一次。
    /// </summary>
    internal static class LaggingMarket
    {
        private const string HalfKeyPrefix = "dsp_lag_half:";
        private const string SavedSuffix = ":v";
        private const int MaxTracked = 512;

        /// <summary>已经加过一天的事件（防同一实例被重复 Activate 时加两次）。</summary>
        private static readonly HashSet<StoreEvent> _extended = new HashSet<StoreEvent>();

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkLaggingMarket);

        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { return -1; } }
        }

        private static string Name(StoreEvent ev)
        {
            try
            {
                if (ev == null) return "?";
                if (!string.IsNullOrEmpty(ev.newsName)) return ev.newsName;
                return ev.displayName ?? "?";
            }
            catch { return "?"; }
        }

        /// <summary>
        /// 事件是不是「市场事件」：negociationDatas 里至少有一条 value != 0 的价格修正。
        /// 2026-12-21：DeactivatePatch 仍用它决定是否做事件结束后的全店特征重算（只有真正改过
        /// 价格的事件才值得重扫，避免替第三方 mod 清特征）；Halve/OnEventStart 已不再用它对事件筛选。
        /// </summary>
        private static bool HasPriceModifier(StoreEvent ev)
        {
            try
            {
                var list = ev != null ? ev.negociationDatas : null;
                if (list == null || list.Count == 0) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var nd = list[i];
                    if (nd == null) continue;
                    try { if (nd.value != 0) return true; } catch { }
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>这条事件的减半记录键（identifier + 激活当天的天号）。</summary>
        private static string KeyOf(StoreEvent ev, int day)
        {
            try
            {
                if (ev == null) return null;
                if (day < 0) day = 0;                        // 见 Halve 的说明：天号未知时钉在 0，不能用 -1 丢键
                string id = EventKeyId(ev);
                if (string.IsNullOrEmpty(id)) return null;
                return HalfKeyPrefix + id + ":" + day;
            }
            catch { return null; }
        }

        /// <summary>
        /// 事件用来做键的 id：优先 `identifier`，为空时退化成 `newsName`/`displayName`。
        ///
        /// ⚠ 2026-12-01 #86 玩家「吾有三罪」报「羊群+迟滞，种子短缺第二天种子只加 50」：
        ///   旧 `KeyOf` 在 `day &lt; 0` 时返回 null，而 `Halve` 里是
        ///   `if (!string.IsNullOrEmpty(key)) { 记原值; 记 flag; }` —— 于是「首日减半」照做（值真的 /2 了），
        ///   但**原值和 flag 一个都没落盘** ⇒ `Restore` 永远找不到键 ⇒ 这个事件的数值永远停在减半。
        ///   开局第一天（`dayCounter` 还没就绪，Today=-1）激活的事件就会踩到，而且再也修不回来。
        ///   同理 `identifier` 为空的事件（THREAT 类）也会丢键 —— 退化成按名字造键。
        /// </summary>
        private static string EventKeyId(StoreEvent ev)
        {
            try
            {
                if (ev == null) return null;
                if (!string.IsNullOrEmpty(ev.identifier)) return ev.identifier;
                if (!string.IsNullOrEmpty(ev.newsName)) return "n:" + ev.newsName;
                if (!string.IsNullOrEmpty(ev.displayName)) return "d:" + ev.displayName;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 这个事件是不是**已经**在活动列表里（重复投递判定，2026-11-30 #80）。
        /// `StoreEventManager.ActivateEvent` 对已激活事件只 `ExtendActiveEvent` 然后就 return，
        /// 不会跑到 `OnEventActive()`；我们是 Prefix 所以能看到这一次投递。
        /// </summary>
        private static bool IsAlreadyActive(StoreEvent ev)
        {
            try
            {
                if (ev == null) return false;
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                var active = mgr != null ? mgr.GetActiveEvents() : null;
                if (active == null || active.Count == 0) return false;
                string id = ev.identifier;
                for (int i = 0; i < active.Count; i++)
                {
                    var a = active[i];
                    if (a == null) continue;
                    if (ReferenceEquals(a, ev)) return true;
                    if (!string.IsNullOrEmpty(id) && string.Equals(a.identifier, id, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 按前缀 `dsp_lag_half:&lt;identifier&gt;:` 找出这条事件**还没还**的那条减半记录键。
        /// 同一事件最多只会有一条未还（Halve 有 flag 守卫），所以按候选天号逐个探即可，
        /// 不依赖 startDay / Today 恰好相等（重复投递后 startDay 可能没变，旧实现会漏还）。
        /// </summary>
        private static string FindPendingHalfKey(StoreEvent ev)
        {
            try
            {
                if (ev == null) return null;
                string id = EventKeyId(ev);
                if (string.IsNullOrEmpty(id)) return null;
                string prefix = HalfKeyPrefix + id + ":";
                // 候选天号：激活当天、事件 startDay、今天，以及往前 30 天（覆盖跨天/读档边界）
                var days = new List<int>();
                void AddDay(int d) { if (d >= 0 && !days.Contains(d)) days.Add(d); }
                AddDay(Today);
                try { AddDay(ev.startDay); } catch { }
                AddDay(0);                        // Halve 在天号未知时钉 0，这里必须探
                for (int d = 0; d <= 30; d++) AddDay(Today - d);

                for (int i = 0; i < days.Count; i++)
                {
                    string key = prefix + days[i];
                    try { if (ModData.GetBool(key, false)) return key; } catch { }
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------- 激活：+1 天 + 首日减半

        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.ActivateEvent))]
        internal static class ActivatePatch
        {
            private static void Prefix(StoreEvent storeEvent)
            {
                try
                {
                    if (!Active || storeEvent == null) return;
                    if (storeEvent.isPermanent) return;          // 永久事件没有 duration 语义
                    // 清单 L118「事件多持续一天」按字面扩到全部非 permanent 事件（2026-12-21 lead 决定方案 A）：
                    // 不再排除 INNATE / COSMETIC / THREAT，也不再要求带价格修正。
                    // ⚠ 已知副作用（未在游戏内实测）：INNATE 的 rent_day / mortgage_payment / cartel_visit 是
                    //   一次性「加客户」事件（addClientFromEventActionId），duration+1 会让原版
                    //   HandleClientFromEvent 在第二天再调一次加客户；如 owner 不接受，可在此处单独排除 INNATE。
                    // 「首日一半」仍只在 Halve 里改 negociationDatas 数值；没有价格修正的事件自然保持全额。

                    // ① 多持续一天（必须在 ApplyCooldown(duration + cooldown) 之前改）
                    if (_extended.Count > MaxTracked) _extended.Clear();
                    if (_extended.Add(storeEvent))
                    {
                        int before = storeEvent.duration;
                        storeEvent.duration += 1;
                        DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：事件「" + Name(storeEvent) + "」持续时间 "
                                  + before + " → " + storeEvent.duration + "（+1 天）");
                    }

                    // ② 首日只产生一半效果（startDay 还没赋值，用自己的 today 记键）
                    // ⚠ 2026-11-30 玩家第 2 次报「第二天还是一半」：`ActivateEvent`（StoreEventManager.cs:176-219）
                    //   对**已激活事件**走 `ExtendActiveEvent` 后直接 return，根本到不了 `OnEventActive()`；
                    //   而我们是 Prefix，排在那个 if 之前 ⇒ 同一事件被重复投递时会再减半一次（45→22→11），
                    //   且 startDay 没变、Restore 认的是旧键，新键挂着没人还。
                    //   所以减半前先判「是否已在活动列表里」，在就不减半（+1 天那条照旧，那是另一回事）。
                    if (!IsAlreadyActive(storeEvent)) Halve(storeEvent, Today);
                    else DiagSwitch.Log("迟滞市场：事件「" + Name(storeEvent) + "」已在活动列表，跳过首日减半（重复投递）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 迟滞市场：激活处理失败 " + e.Message);
                }
            }
        }

        /// <summary>把事件的谈判修正全部减半，原值写进存档。</summary>
        private static void Halve(StoreEvent ev, int today)
        {
            try
            {
                var list = ev != null ? ev.negociationDatas : null;
                if (list == null || list.Count == 0) return;

                string key = KeyOf(ev, today);
                if (string.IsNullOrEmpty(key))
                {
                    // ⚠ 2026-12-01 #86：以前这里是静默 return（`if (!IsNullOrEmpty(key))` 才记档），
                    //   于是「值已经 /2 了、但原值和 flag 都没落盘」⇒ 永远还原不回来。
                    //   现在 KeyOf 保证只要事件有 identifier/newsName/displayName 就给得出键，
                    //   真的连名字都没有就干脆不减半（宁可不生效，也不留下还不了的半价）。
                    DiagSwitch.Warn(Plugin.LogTag + " 迟滞市场：事件「" + Name(ev)
                                     + "」没有可用标识，跳过首日减半（避免留下无法还原的减半）");
                    return;
                }
                if (ModData.GetBool(key, false)) return;   // 这次激活已经处理过

                var saved = new StringBuilder();
                int changed = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var nd = list[i];
                    if (i > 0) saved.Append('|');
                    if (nd == null) { saved.Append('x'); continue; }

                    saved.Append(nd.value);
                    if (nd.value == 0) continue;
                    nd.value = HalfValue(nd.value);
                    changed++;
                }
                if (changed == 0) return;

                if (!string.IsNullOrEmpty(key))
                {
                    try { ModData.Set(key + SavedSuffix, saved.ToString()); } catch { }
                    try { ModData.SetBool(key, true); } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：事件「" + Name(ev) + "」首日减半 "
                          + changed + " 条谈判修正（仅 negociationDatas 数值；次日恢复，键=" + key + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 迟滞市场：首日减半失败 " + e.Message);
            }
        }

        /// <summary>减半（向零取整，保住符号：45→22 / -45→-22）。</summary>
        private static int HalfValue(int v)
        {
            if (v >= 0) return v / 2;
            return -((-v) / 2);
        }

        // ---------------------------------------------------------------- 次日 / 结束：还原

        [HarmonyPatch(typeof(StoreEvent), nameof(StoreEvent.OnDayStart))]
        internal static class DayStartPatch
        {
            private static void Postfix(StoreEvent __instance)
            {
                try
                {
                    // OnDayStart 里已经 currentDay++（StoreEvent.cs:166）⇒ 1 表示「进入第二天」
                    if (!Active || __instance == null) return;
                    if (__instance.currentDay < 1) return;
                    Restore(__instance, "次日");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 迟滞市场：次日还原失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(StoreEvent), nameof(StoreEvent.OnEventRemove))]
        internal static class RemovePatch
        {
            private static void Postfix(StoreEvent __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    // ⚠ 这里**不能**重贴事件特征（reattach: false）：`StoreEventManager.DeactivateEvent`
                    //   （StoreEventManager.cs:147-154）的顺序是
                    //     storeEvent.OnEventRemove();   ← 我们的 Postfix 在这里
                    //     activeEvents.Remove(storeEvent);
                    //   也就是说此刻这条**已经结束**的事件还挂在 activeEvents 里。
                    //   在这里 `RemoveFeatureRelatedToEvent()` + `AddFeatureRelatedToEvent()` 会把它的
                    //   特征**重新贴回去**，随后事件才被移出列表 —— 物品身上于是留下一份「当天不存在的事件」
                    //   的价格修正（2026-12-01 玩家 aaa 报的「柜台上有个当天不存在的日用品 -40%，放仓库再摆
                    //   上去就恢复正常」）。重贴改到 DeactivateEvent 的 Postfix，那时列表已经干净了。
                    Restore(__instance, "事件结束", reattach: false);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 迟滞市场：结束还原失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 事件真正从 `activeEvents` 里移走**之后**，把店内物品身上的事件特征重算一遍。
        ///
        /// 原版只在「物品进出柜台」时重算（`PlayerStore.cs:2853-2857 AddedItemToClientArea` →
        /// `AddFeatureRelatedToEvent`、`:2864-2872 RemovedItemToClientArea` → `RemoveFeatureRelatedToEvent`），
        /// 事件结束**不会**主动清理躺着不动的货 ⇒ 玩家把货留在柜台/展示柜上不碰，就会一直看到
        /// 一个「当天不存在的事件」给的折价/加价。这里在事件结束之后补一刀全店重算。
        /// （`RemoveFeatureRelatedToEvent` 清掉**所有** Event 类特征，`AddFeatureRelatedToEvent` 只按
        ///  **当前还活着**的事件重贴，所以这一步天然幂等。）
        /// </summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.DeactivateEvent))]
        internal static class DeactivatePatch
        {
            private static void Postfix(StoreEvent storeEvent)
            {
                try
                {
                    if (!Active || storeEvent == null) return;
                    // ⚠ 2026-12-02 审计 P2：原实现对**所有**事件结束都做全店 `GetAllItems()` 重贴。
                    //   `RemoveFeatureRelatedToEvent` 会清掉**所有** Event 类特征（不区分来源），
                    //   非价格事件（INNATE / THREAT 等）结束时也扫一遍，等于替第三方 mod 清特征 ——
                    //   既没必要也有跨 mod 风险。只有真的改过价格的 `StoreEvent` 才值得重扫。
                    if (!HasPriceModifier(storeEvent)) return;
                    ReAttachCounterFeatures("事件结束");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 迟滞市场：事件结束后重算特征失败 " + e.Message);
                }
            }
        }

        /// <summary>按存档里的原值把谈判修正写回（幂等：没有记录就什么都不做）。</summary>
        private static void Restore(StoreEvent ev, string reason, bool reattach = true)
        {
            try
            {
                var list = ev != null ? ev.negociationDatas : null;
                if (list == null || list.Count == 0) return;

                // ⚠ 2026-11-30 #80：不再只认 startDay 那一天——重复投递时 startDay 可能没变，
                //   旧实现会去查一个不存在的键 ⇒ 新键挂着没人还、值停在减半。改成前缀扫「未还的那条」；
                //   扫不到再退回原来按 startDay/Today 精确取键（兼容没有跨天残留的正常存档）。
                string key = FindPendingHalfKey(ev);
                if (string.IsNullOrEmpty(key)) key = KeyOf(ev, ev.startDay >= 0 ? ev.startDay : Today);
                if (string.IsNullOrEmpty(key)) return;
                if (!ModData.GetBool(key, false)) return;

                string saved = ModData.Get(key + SavedSuffix, null);
                if (string.IsNullOrEmpty(saved)) { ModData.SetBool(key, false); return; }

                var parts = saved.Split('|');
                int restored = 0;
                int aligned = 0;
                int skipped = 0;
                int n = Math.Min(parts.Length, list.Count);
                for (int i = 0; i < n; i++)
                {
                    var nd = list[i];
                    if (nd == null) continue;
                    int v;
                    if (!int.TryParse(parts[i], out v)) continue;
                    int halved = HalfValue(v);
                    // 2026-12-21：羊群效应（Speculator）从「×1.5」改成「每条非 0 价格修正直接 +10 个百分点」（2026-12-22 owner 把 +5 改 +10）。
                    //   首日：本文件的 Prefix 先把 v 减半 → Speculator 的 Postfix 再 +10（减半后为 0 的不加）。
                    //   次日：应还原成「原值 v + 10」（v==0 时保持 0）。
                    //   同时保留「不带羊群效应时的裸原值/半值」分支，处理：
                    //     · 局中才拿到羊群效应（ApplyLateScale 之后的值已经含 +10）；
                    //     · 读档时 Speculator 的 _scaled 已清空、但存档记录是含 +5 的口径。
                    //
                    // ⚠ 2026-12-22 债 R3（本段重写）：
                    //   旧实现把「+N 后」的两个分支都挂在 `Speculator.Active` 上，且最后无条件
                    //   `ModData.SetBool(key, false)`。玩家局中用「心灵重编程器」把羊群效应摘掉后，
                    //   Active=false ⇒ 四个分支全不匹配 ⇒ 事件永远停在 halved+10、flag 还被清掉；
                    //   0.9.946 前的旧档（+5 口径）同样匹配不上。
                    //   现在：① 不管 Active 与否，只要这条减半记录还在（上面已确认 flag=true），
                    //   就按「halved+step / v+step」认已加过的值（step 先试当前值，再试旧值 5）；
                    //   ② 还原目标按当前是否还有羊群效应决定（有 → v+StepPercent，没有 → 回到原值 v）；
                    //   ③ 有任意一条认不出来就**不清 flag**，下一天再试（旧实现会静默清掉、永远修不回）。
                    bool spec = Speculator.Active;
                    int nowStep = Speculator.StepPercent;

                    // 目标值：还有羊群效应 → 按符号放大（v>0 加 nowStep，v<0 减 nowStep；v==0 保持 0）；
                    // 已经摘掉 → 回到原值 v。
                    // 2026-12-22 债 R3：以前摘掉后停在 halved+step 是因为「+N 后」的分支全挂在 Active 上。
                    // 2026-12-30：羊群效应改为按符号放大（负数也 +10 会把降价削弱甚至翻正），
                    //   这里同时认「新口径（AddStep）」和「旧口径（一律 +step）」的已放大值。
                    int fullTarget = spec ? Speculator.AddStep(v, nowStep) : v;

                    bool matched = false;
                    // ① 已放大过的口径：先当前 step，再旧值 5（0.9.946 前的老档）。
                    //    每一档同时认「按符号放大」和「旧版一律 +step」两种写法。
                    for (int pass = 0; pass < 2 && !matched; pass++)
                    {
                        int step = pass == 0 ? nowStep : 5;
                        if (pass == 1 && step == nowStep) continue;
                        if (halved != 0 && (nd.value == Speculator.AddStep(halved, step) || nd.value == halved + step))
                        {
                            nd.value = fullTarget;
                            restored++; matched = true; break;
                        }
                        if (v != 0 && (nd.value == Speculator.AddStep(v, step) || nd.value == v + step))
                        {
                            // 已是次日值：有羊群效应则对齐到 fullTarget；摘掉则回原值 v。
                            if (nd.value != fullTarget) { nd.value = fullTarget; restored++; }
                            else aligned++;
                            matched = true; break;
                        }
                    }
                    if (matched) continue;

                    // ② 没有加过 step 的裸值口径
                    if (nd.value == halved)
                    {
                        nd.value = fullTarget;
                        restored++; continue;
                    }
                    if (nd.value == v) { aligned++; continue; }

                    skipped++;
                    DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：" + Name(ev) + " 还原跳过一条（当前 " + nd.value
                              + " / saved " + v + "，两种口径都不匹配）→ 保留减半记录，下一天再试");
                }

                if (skipped == 0) ModData.SetBool(key, false);
                DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：事件「" + Name(ev) + "」" + reason + "还原 "
                          + restored + " 条谈判修正" + (aligned > 0 ? "（另有 " + aligned + " 条已是原值，无需改动）" : "")
                          + (skipped > 0 ? "；" + skipped + " 条认不出，保留记录下次再试" : ""));

                // 还原完必须重贴「柜台物品身上」的事件特征：
                // 展示价 `GetCurrentValue`（GameItem.cs:1771-1814）是实时读 negociationDatas 的，还原即生效；
                // 但实价 `GetNegociatedValue`（:1740-1755）读的是**贴在物品上的 ItemFeature**，
                // 首日按减半值贴死的那份不会自己变 ⇒ 不重贴的话次日实价仍是减半（与 #42 同源）。
                if ((restored > 0 || aligned > 0) && reattach) ReAttachCounterFeatures(reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 迟滞市场：还原失败 " + e.Message);
            }
        }

        /// <summary>
        /// 对**店内所有**物品重贴事件特征（原版同款写法：`WaterHelper.cs:603-604`
        /// `RemoveFeatureRelatedToEvent()` → `AddFeatureRelatedToEvent()`）。
        ///
        /// ⚠ 2026-11-30 玩家「吾有三罪，未能闪手电」报「迟滞市场第一天过了也还是只有 50% 的效果」：
        ///   原来这里**只贴两个柜台**（`frontInvinvElement` / `backInvinvElement`）。
        ///   但 `negociationDatas` 还原是全局的，而实价 `GetNegociatedValue`（GameItem.cs:1740-1755）
        ///   读的是**贴在物品身上**的那份 ItemFeature —— 首日按减半值贴死之后，
        ///   躺在主物品栏 / 展示柜 / 垃圾桶 / 暗格里的货**没人给它重贴**，实价就永远停在减半值。
        ///   现在改成扫 `EmporiumEntry.GetAllItems()`（`EmporiumEntry.cs:1405-1449`，
        ///   覆盖 inv / back / front / doc / showcase / trash / hidden / afterhour / vending×2），
        ///   与 `#42` 的 `Trait34.ReattachStoreEventFeatures` 同口径。
        ///
        /// 不碰 `IsItemAffectedByThisEvent`；`AddFeatureRelatedToEvent` 内部按 identifier 去重，幂等。
        /// </summary>
        private static void ReAttachCounterFeatures(string reason)
        {
            int touched = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                List<GameItem> items = null;
                try { items = entry.GetAllItems(); } catch { items = null; }

                if (items != null && items.Count > 0)
                {
                    for (int i = 0; i < items.Count; i++) touched += ReAttachOne(items[i]);
                }
                else
                {
                    // 兜底：`GetAllItems()` 不可用时退回原来的两格口径（至少不退化）
                    touched += ReAttachOn(entry.frontInvinvElement);
                    touched += ReAttachOn(entry.backInvinvElement);
                }

                if (touched > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：已重贴店内 " + touched + " 件物品的事件特征（"
                              + reason + "，避免实价停在减半值）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 迟滞市场：重贴店内事件特征失败 " + e.Message);
            }
        }

        /// <summary>给单件物品重贴事件特征；返回 1 表示处理过。</summary>
        private static int ReAttachOne(GameItem it)
        {
            if (it == null) return 0;
            try
            {
                it.RemoveFeatureRelatedToEvent();     // GameItem.cs:2224
                it.AddFeatureRelatedToEvent();        // GameItem.cs:2268（内部按 identifier 去重，幂等）
                return 1;
            }
            catch { return 0; }
        }

        private static int ReAttachOn(GameGridInventory grid)
        {
            if (grid == null) return 0;

            // 递归拿全部子物品（含容器里套的子物品）：`GraphUtils.FindAllChildrenType`（GraphUtils.cs:623-656，
            // passthrough 默认 true ⇒ 会一路往下钻），`EmporiumEntry.GetAllItems()` 用的就是它。
            List<GameItem> items = null;
            try { items = GraphUtils.FindAllChildrenType<GameItem>(grid); }
            catch
            {
                try { items = grid.childItems; } catch { return 0; }     // 退化：只取直接子物品
            }
            if (items == null || items.Count == 0) return 0;

            int n = 0;
            for (int i = 0; i < items.Count; i++) n += ReAttachOne(items[i]);
            return n;
        }

        // ---------------------------------------------------------------- 读档兜底

        /// <summary>
        /// 读档后兜一次：把「已经过了首日、但存档里还记着减半」的事件还原。
        /// （首日存档时 `OnDayStart` 不会为这一天重跑，所以需要显式对账。）
        /// </summary>
        internal static void ReconcileAfterLoad()
        {
            try
            {
                if (!Active) return;
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                // `activeEvents` 是 private（StoreEventManager.cs:23 附近），走公开的 GetActiveEvents()（:71-75）
                var events = mgr != null ? mgr.GetActiveEvents() : null;
                if (events == null) return;

                int fixedCount = 0;
                for (int i = 0; i < events.Count; i++)
                {
                    var ev = events[i];
                    if (ev == null) continue;
                    if (ev.currentDay < 1) continue;         // 还在首日，保持减半
                    var list = ev.negociationDatas;
                    if (list == null || list.Count == 0) continue;
                    // 单1（2026-11-30）：这里也改成前缀扫——只认 startDay 那天会漏掉
                    // 「重复投递把键写到新的一天」的残留键，值就永远停在减半。
                    string key = FindPendingHalfKey(ev);
                    if (string.IsNullOrEmpty(key)) key = KeyOf(ev, ev.startDay >= 0 ? ev.startDay : Today);
                    if (string.IsNullOrEmpty(key)) continue;
                    if (!ModData.GetBool(key, false)) continue;
                    Restore(ev, "读档");
                    fixedCount++;
                }
                if (fixedCount > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：读档对账，还原了 " + fixedCount + " 个事件的谈判修正");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 迟滞市场：读档对账失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 摘除回滚（心灵重编程器 / 保护性失忆）

        /// <summary>
        /// 特质被摘除后，把还挂着的减半记录逐条还掉（由 `MindReprogrammerCompat.RunRemovalRollbacks` 调）。
        ///
        /// ⚠ 不能复用 `ReconcileAfterLoad()`：它开头 `if (!Active) return`，而摘除回滚是在特质已经从
        ///   `startingPerks` 移除之后才调的，此刻 `Active == false` ⇒ 走那条路会直接返回、数值永远停在减半。
        ///   所以这里**不看 Active**，也不看 `currentDay`（首日被摘也要立刻还原，不能等次日）。
        ///   `Restore` 本身不判 Active，对没有记录/认不出的事件幂等，逐个 active event 调它即可。
        /// </summary>
        internal static void RestoreAllPending(string reason)
        {
            try
            {
                var station = StoreStation.Instance;
                var mgr = station != null ? station.storeEventManager : null;
                // `activeEvents` 是 private，走公开的 GetActiveEvents()（StoreEventManager.cs:79-83，返回副本）
                var events = mgr != null ? mgr.GetActiveEvents() : null;
                if (events == null) return;

                int fixedCount = 0;
                for (int i = 0; i < events.Count; i++)
                {
                    var ev = events[i];
                    if (ev == null) continue;
                    var list = ev.negociationDatas;
                    if (list == null || list.Count == 0) continue;

                    // 与 ReconcileAfterLoad 同口径：先找前缀下未还的键，找不到再按 startDay/Today 取键。
                    string key = FindPendingHalfKey(ev);
                    if (string.IsNullOrEmpty(key)) key = KeyOf(ev, ev.startDay >= 0 ? ev.startDay : Today);
                    if (string.IsNullOrEmpty(key)) continue;
                    if (!ModData.GetBool(key, false)) continue;

                    // 复用现有 Restore：内含「羊群效应是否还在」的目标值判断与物品事件特征重贴（reattach 默认 true）。
                    Restore(ev, reason);
                    fixedCount++;
                }
                if (fixedCount > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 迟滞市场：" + reason + "，处理了 " + fixedCount + " 个还有减半记录的事件");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 迟滞市场：摘除回滚失败 " + e.Message);
            }
        }
    }
}
