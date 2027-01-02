using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 狂战士（0，中性）—— 2026-12-25 owner 重做稿（替换掉旧的「梦尘→夜间梦游 2d10」实现）。
    ///
    /// owner 原文（照抄）：
    ///   狂战士 Berserker 0
    ///   服用麻醉品或酒精会让你次日在随机地点醒来。
    ///   轻伤不会阻碍你的行动。
    ///   「现在它会在用过麻醉品或者酒精标前物品之后，晚上过夜会在随机一个夜间行动的地点醒来。
    ///     当然如果点了移除某一个地点的特质，比如说不让去配给站的特质就不会去那里。」
    ///   「醒来就是第二天的开始的时候吧。」
    ///
    /// 落点（反编译 _dump\game_20261219\_global 核对）：
    ///   · 服用入口：酒精统一走 `HealthData.ConsumeAlcohol(int)`（ConsumableHelper.InitAlcohol 的
    ///     onActivate、FoodItemDirectory.RedBeer、WineHelper.InitDrinkableWine 都调它）；麻醉品走
    ///     `HealthData.ConsumeNarcotic(GameItem)` → 内部 `ConsumeNarcotic(int)`（纯度 &lt; 30 时直接
    ///     return、不调 int 重载）。三处都挂 Postfix 记「今晚醉倒」（bool，重复置位无害）。
    ///     缓解剂 `ConsumeNarcoticRelief`、尼古丁 `ConsumeNicotine` 不算。
    ///   · 原版只有成瘾者能激活酒精/麻醉品（ConsumableHelper.cs:11-12/37-38 调
    ///     `HealthData.CanUseAlcohol()/CanUseNarcotic()`，实现就是 IsAlcoholAddicted()/IsNarcoticAddicted()）。
    ///     狂战士本身不带成瘾 → 若不放开，这个特质永远触发不了。所以 Active 时把这两个静态判定
    ///     Postfix 成 true（只影响激活，不改成瘾/戒断数值）。旧的「放宽梦尘」补丁已随旧实现一起删掉。
    ///   · 过夜：`PlayerStore.BeginDay()`（EndOfDayUIManager.OnEndDayButtonClick 黑屏里 EndNight 之后调，
    ///     先 `StoreStation.StartDay()` 把 dayCounter++）Postfix 里结算：
    ///     若昨晚醉倒 → 从 `AfterhourLocation.GetAll()` 里筛 `IsDiscovered() && IsAvailable()` → 随机一个，
    ///     记进 ModData（`WakeLocKey` + `WakeDayKey`），并往 `nightLogs` 加一行「今早在 XX 醒来」。
    ///     · `IsDiscovered()` 就是「被特质移除的地点」的口径：CommissaryLocation 看
    ///       `!StartingPerk.IsBannedCommissary()`（禁止配给站）、DumpingGroundLocation 看 `!IsMaimed()`、
    ///       DrJacksonLocation 看 `!StoreReputation.IsPerkUnlocked("LLAVOIDED")`；第三方 mod 的地点同样走它。
    ///     · `IsAvailable()` 再挡「被事件关闭」的地点（原版 GetDiscovered() 不查这一条，这里补上）。
    ///     · 一个都不剩（如残缺开局又没解锁别的）→ 不传送，只打日志。
    ///   · 醒来（2027-01-01 owner 改时点「应该是醒来时才对吧」）：`StartOfDayUIManager.OpenUI()`（点完睡眠、
    ///     黑屏结束、早报刚弹出的那一刻；原版 `EndOfDayUIManager.OnEndDayButtonClick` 的结束回调里调）
    ///     Postfix 里，若今早有等待兑现的地点（WakeDayKey == 今天）→ `MapUIManager.Instance.Travel(loc)`：
    ///     原版去夜间地点的唯一公开入口，自带黑屏转场、`Current = loc`、`loc.Arrive()`、开地点面板；
    ///     玩家用面板上的返回键回店后照常开店。早报的纸质面板由 Travel 的 `CloseAllPaperUI` 收掉。
    ///     旧时点（`HideUI`，玩家点掉早报「开始新的一天」时才 Travel）只留作醒来时 Travel 没被接受后的兜底。
    ///   · Travel 的副作用：`OnGoingOutside` 会置 `healthData.wentToAfterhoursLastNight = true` 与
    ///     `lastAfterhourOutingDay = 今天`（原意是「昨晚主动外出」：当天顾客 -1、吸血鬼熬夜清零、
    ///     广场恐惧休息、Debris 不推进）。醉倒不是玩家主动外出 → 到达后用协程把这两个字段还原成
    ///     Travel 之前的值（`Current == loc` 时 OnGoingOutside 已跑完，此时还原才不会被覆盖）。
    ///   · 轻伤不阻碍行动：沿用旧实现的 `MinorWoundPatch`（HealthData.ReceiveMinorWound 后清 isWoundedFresh）。
    /// </summary>
    internal static class Berserker
    {
        /// <summary>昨晚是否服用过麻醉品或酒精（过夜结算时消费掉）。</summary>
        private const string DrankKey = "dsp_berserker_drank";
        /// <summary>今早要醒来的地点 id（BeginDay 选定，醒来 OpenUI 消费掉）。</summary>
        private const string WakeLocKey = "dsp_berserker_wake_loc";
        /// <summary>上面那个地点是哪一天选的（防读档/跨天误触发）。</summary>
        private const string WakeDayKey = "dsp_berserker_wake_day";

        internal static bool Active
        {
            get
            {
                try { return StartingOptions.Has(StartingOptions.PerkBerserker); }
                catch { return false; }
            }
        }

        private static int Today
        {
            get
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : int.MinValue; }
                catch { return int.MinValue; }
            }
        }

        // ------------------------------------------------------------ 服用 → 记「今晚醉倒」

        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ConsumeAlcohol), new[] { typeof(int) })]
        internal static class AlcoholPatch
        {
            private static void Postfix() { MarkDrank("酒精"); }
        }

        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ConsumeNarcotic), new[] { typeof(int) })]
        internal static class NarcoticValuePatch
        {
            private static void Postfix() { MarkDrank("麻醉品"); }
        }

        /// <summary>纯度 &lt; 30 的麻醉品走不到 int 重载（原版直接 return 不压制戒断），但玩家确实用了 → 也记。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ConsumeNarcotic), new[] { typeof(GameItem) })]
        internal static class NarcoticItemPatch
        {
            private static void Postfix() { MarkDrank("麻醉品"); }
        }

        /// <summary>
        /// 兜底：直接盯「物品真的被消耗掉」的 GameItem.ActivateSlotItem。原版所有药品/酒都由自己的
        /// onActivateSlotItemFunc 处理，正常会经过 HealthData.ConsumeNarcotic/ConsumeAlcohol；这里再按
        /// 物品标签与份数变化兜一层，防止某些路径（其它 mod 改写激活、特殊药）绕过 HealthData 导致漏记。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
        internal static class ConsumeActivatePatch
        {
            private static void Prefix(GameItem __instance, out int __state)
            {
                __state = -1;
                try
                {
                    if (!Active || __instance == null) return;
                    if (!__instance.IsTag("NARCOTIC_VALUE") && !__instance.IsTag("ALCOHOL_VALUE")) return;
                    __state = __instance.unitCount;
                }
                catch { __state = -1; }
            }

            private static void Postfix(GameItem __instance, int __state)
            {
                if (__state < 0) return;
                try
                {
                    bool consumed = __instance == null || __instance.parentInventory == null || __instance.unitCount < __state;
                    if (!consumed) return;
                    MarkDrank(__instance != null && __instance.IsTag("ALCOHOL_VALUE") ? "酒精" : "麻醉品");
                }
                catch { }
            }
        }

        private static void MarkDrank(string what)
        {
            try
            {
                if (!Active) return;
                if (!ModData.GetBool(DrankKey, false))
                {
                    // 2026-12-29 玩家反馈「连磕14天梦尘每天还是在店里」：保留一条常开日志，便于核对服用是否被记到。
                    Debug.Log(Plugin.LogTag + " 狂战士：服用了" + what + "，今晚过夜后会在随机夜间地点醒来");
                }
                ModData.SetBool(DrankKey, true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：记醉倒失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------ 非成瘾者也能服用（否则特质永远触发不了）

        /// <summary>原版 `CanUseAlcohol()` = 只有酒精成瘾者能喝。狂战士 Active 时放开。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.CanUseAlcohol))]
        internal static class CanUseAlcoholPatch
        {
            private static void Postfix(ref bool __result)
            {
                try { if (Active) __result = true; } catch { }
            }
        }

        /// <summary>原版 `CanUseNarcotic()` = 只有麻醉品成瘾者能用。狂战士 Active 时放开。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.CanUseNarcotic))]
        internal static class CanUseNarcoticPatch
        {
            private static void Postfix(ref bool __result)
            {
                try { if (Active) __result = true; } catch { }
            }
        }

        // ------------------------------------------------------------ 第二天开始：挑地点 + 写夜报

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                try { ResolveWake(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：换天结算失败 " + e.Message); }
            }
        }

        private static void ResolveWake()
        {
            var store = PlayerStore.Instance;
            if (store == null) return;

            // 新的一天：上一天留下的「待醒地点」作废（正常流程里它在 HideUI 时已被消费）。
            try { ModData.Set(WakeLocKey, ""); } catch { }

            if (!Active)
            {
                // 特质已被移除：挂起的醉倒也不再生效。
                try { ModData.SetBool(DrankKey, false); } catch { }
                return;
            }

            if (!ModData.GetBool(DrankKey, false)) return;
            ModData.SetBool(DrankKey, false);

            AfterhourLocation picked = PickRandomLocation();
            if (picked == null)
            {
                Debug.Log(Plugin.LogTag + " 狂战士：昨晚醉倒，但当前没有可用的夜间地点，照常在店里醒来");
                return;
            }

            string title = SafeTitle(picked);
            ModData.Set(WakeLocKey, picked.Id);
            ModData.SetInt(WakeDayKey, Today);
            _morningDismissed = false;

            try { store.AddNightLog(Txt.Fmt("dsp_berserker_wake_log", title)); } catch { }

            Debug.Log(Plugin.LogTag + " 狂战士：昨晚醉倒，今早将在 '" + picked.Id + "'（" + title + "）醒来（已登记）");
            // 2026-12-29：不再只依赖 HideUI 那一下——协程兜底：等早报窗口真正关闭后再 Travel，失败持续重试。
            try { DspRunner.Run(EnsureWakeAfterMorning()); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：启动醒来兜底协程失败 " + e.Message); }
        }

        /// <summary>当前可去的夜间地点：已解锁（IsDiscovered 已含「被特质禁掉」判定）且未被事件关闭。</summary>
        private static AfterhourLocation PickRandomLocation()
        {
            var candidates = new List<AfterhourLocation>();
            try
            {
                var all = AfterhourLocation.GetAll();
                if (all == null) return null;
                foreach (var loc in all)
                {
                    if (loc == null || string.IsNullOrEmpty(loc.Id)) continue;
                    try
                    {
                        if (!loc.IsDiscovered()) continue;
                        if (!loc.IsAvailable()) continue;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 狂战士：跳过地点 '" + loc.Id + "'（判定抛错：" + e.Message + "）");
                        continue;
                    }
                    candidates.Add(loc);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：枚举夜间地点失败 " + e.Message);
                return null;
            }

            if (candidates.Count == 0) return null;
            try { return candidates[RNG.GetRandomIntExculsive(0, candidates.Count)]; }
            catch { return candidates[0]; }
        }

        private static string SafeTitle(AfterhourLocation loc)
        {
            try
            {
                string t = loc.GetTitle();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            catch { }
            try { return loc.Id; } catch { return "?"; }
        }

        // ------------------------------------------------------------ 点掉早报 → 到那个地点醒来

        private static bool _morningDismissed;

        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.HideUI))]
        internal static class HideUIPatch
        {
            private static void Postfix()
            {
                try
                {
                    _morningDismissed = true;
                    // 兜底：醒来时 Travel 没被接受（例如 inTransit）才会走这里再试一次。
                    // 正常路径在 OpenUI（醒来）时已经 Travel 成功、WakeLocKey 已清空，这里直接 return。
                    TryTravelNow("早报按钮");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：醒来传送失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 醒来时点（2027-01-01 owner 定）：`StartOfDayUIManager.OpenUI` 早报刚弹出的 Postfix 里尝试 Travel。
        /// 旧实现挂在 HideUI（玩家点「开始新的一天」），玩家反馈「开门一瞬间被扔到博士那」「顾客走完没法关门」。
        /// 这里不额外做前置判断：TryTravelNow 自己会检查 WakeLocKey/WakeDayKey/Active/map 状态，
        /// 平时（没有待醒地点）第一句就 return true，开销很小。
        /// </summary>
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.OpenUI))]
        internal static class OpenUIWakePatch
        {
            private static void Postfix()
            {
                try { TryTravelNow("醒来"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：醒来传送失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 兜底协程：每天登记待醒地点后启动。醒来 OpenUI 的 Postfix 已先尝试；这里等早报面板曾经出现又关闭
        /// （或 HideUI 被调用）再 Travel；map 暂时不可用 / 正在转场 / Travel 没被接受 → 每帧重试，直到成功
        /// 或过了当天。这样即使 OpenUI 的 Postfix 没跑（早报被别的路径关掉）、或 Travel 当时恰好被 inTransit
        /// 挡住，也不会静默留在店里。
        /// </summary>
        private static IEnumerator EnsureWakeAfterMorning()
        {
            bool sawMorningOpen = false;
            int frames = 0;
            while (true)
            {
                frames++;
                string id = "";
                try { id = ModData.Get(WakeLocKey, ""); } catch { }
                if (string.IsNullOrEmpty(id)) yield break;                     // 已消费或已被清掉
                if (!Active) { try { ModData.Set(WakeLocKey, ""); } catch { } yield break; }
                int day = Today;
                if (ModData.GetInt(WakeDayKey, int.MinValue) != day) yield break;   // 过了那天

                bool open = false;
                try
                {
                    var ui = StartOfDayUIManager.Instance;
                    open = ui != null && ui.UIPanel != null && ui.UIPanel.activeInHierarchy;
                }
                catch { }

                if (open) sawMorningOpen = true;

                // 早报已经关闭（HideUI 触发，或其它的面板关闭路径），或兜底：等了 60 秒早报一直没出现。
                bool ready = _morningDismissed || (sawMorningOpen && !open) || (!sawMorningOpen && frames > 1800);
                if (ready && !open)
                {
                    if (TryTravelNow("早报关闭")) yield break;                 // 成功或已失效
                }
                yield return null;
            }
        }

        /// <summary>
        /// 尝试把待醒地点兑现为真正的 Travel。返回 true = 已处理完（成功 / 地点失效 / 特质不在了），
        /// false = 暂时不能走（map 忙或在转场），调用方稍后重试。
        /// 旧实现先清 WakeLocKey 再 Travel 且不检查 Travel 是否接受，inTransit / loc 不可用时会静默留在店里。
        /// </summary>
        private static bool TryTravelNow(string reason)
        {
            try
            {
                string id = ModData.Get(WakeLocKey, "");
                if (string.IsNullOrEmpty(id)) return true;
                if (!Active) { ModData.Set(WakeLocKey, ""); return true; }
                if (ModData.GetInt(WakeDayKey, int.MinValue) != Today) return true;

                var map = MapUIManager.Instance;
                if (map == null || map.IsInTransit) return false;

                // 2027-01-02（Tpicky 18:51 反馈「开局 1–3 分钟才跳转，开店有顾客时丢客+无法关店」）：
                // 醒来时 Travel 没被接受（inTransit 等）时，下面的兜底协程会一直重试到 1800 帧，且不看在干嘛。
                // 玩家已经开门营业/有顾客了还 Travel → OnLeaveStore 把店收掉，顾客丢失，回来前也关不了店。
                // 所以只要店已不是 MORNING（= 已经开店），就取消这次醒来传送、留在店里，不再重试。
                var ps = PlayerStore.Instance;
                if (ps != null && ps.storeState != PlayerStore.StoreState.MORNING)
                {
                    Debug.Log(Plugin.LogTag + " 狂战士：玩家已经开店营业（storeState=" + ps.storeState + "），取消今早的醒来传送（" + reason + "）");
                    ModData.Set(WakeLocKey, "");
                    return true;
                }

                AfterhourLocation loc = null;
                try { loc = AfterhourLocation.Get(id); } catch { }
                if (loc == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：待醒地点 '" + id + "' 已不存在，留在店里");
                    ModData.Set(WakeLocKey, "");
                    return true;
                }

                bool ok = false;
                try { ok = loc.IsDiscovered() && loc.IsAvailable(); } catch { }
                if (!ok)
                {
                    Debug.Log(Plugin.LogTag + " 狂战士：待醒地点 '" + id + "' 此刻不可用，留在店里");
                    ModData.Set(WakeLocKey, "");
                    return true;
                }

                bool prevWent = false;
                int prevDay = -1;
                try
                {
                    var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                    if (hd != null) prevWent = hd.wentToAfterhoursLastNight;
                    prevDay = PlayerStore.Instance.lastAfterhourOutingDay;
                }
                catch { }

                ModData.Set(WakeLocKey, "");          // 先消费，防止重复触发
                Debug.Log(Plugin.LogTag + " 狂战士：今早在 '" + id + "' 醒来 → Travel（" + reason + "）");
                map.Travel(loc);

                if (map.IsInTransit)
                {
                    try { DspRunner.Run(RestoreOutingFlags(loc, prevWent, prevDay)); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：还原外出标记失败 " + e.Message); }
                    return true;
                }

                // Travel 拒绝了（例如 inTransit 被别处抢先置位）：放回待醒地点，下一帧再试。
                ModData.Set(WakeLocKey, id);
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：醒来 Travel 尝试异常 " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// Travel 的 actionDuringBlack 里 `OnGoingOutside` 会置 wentToAfterhoursLastNight / lastAfterhourOutingDay；
        /// 等 `Current == loc`（说明 OnGoingOutside 已跑完）再把这两个字段还原，醉倒不算「主动熬夜外出」。
        /// </summary>
        private static System.Collections.IEnumerator RestoreOutingFlags(AfterhourLocation loc, bool prevWent, int prevDay)
        {
            for (int i = 0; i < 900; i++)
            {
                var map = MapUIManager.Instance;
                if (map == null) yield break;
                if (map.Current == loc) break;
                if (!map.IsInTransit && i > 30) yield break;   // Travel 没走成（被别处拦下）
                yield return null;
            }
            var m2 = MapUIManager.Instance;
            if (m2 == null || m2.Current != loc) yield break;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) yield break;
                if (store.healthData != null) store.healthData.wentToAfterhoursLastNight = prevWent;
                store.lastAfterhourOutingDay = prevDay;
                DiagSwitch.Log(Plugin.LogTag + " 狂战士：已在 '" + loc.Id + "' 醒来（不记作主动熬夜外出）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：还原外出标记失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------ 轻伤不阻碍行动（沿用）

        /// <summary>轻伤不阻碍行动：受轻伤后清掉「今晚不能去拾荒」的标记（重伤照旧挡门）。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ReceiveMinorWound))]
        internal static class MinorWoundPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                    if (hd != null) hd.isWoundedFresh = false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：清轻伤标记失败 " + e.Message);
                }
            }
        }
    }
}
