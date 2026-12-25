using System;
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
    ///   · 醒来：`StartOfDayUIManager.HideUI()`（玩家点掉早报「开始新的一天」时调）Postfix 里，若今早
    ///     有待醒地点（WakeDayKey == 今天）→ `MapUIManager.Instance.Travel(loc)`：原版去夜间地点的唯一公开入口，
    ///     自带黑屏转场、`Current = loc`、`loc.Arrive()`、开地点面板；玩家用面板上的返回键回店后照常开店。
    ///     早报照常显示（多一行「今早在 XX 醒来」），不会吞掉房租提醒/伤势等夜报。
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
        /// <summary>今早要醒来的地点 id（BeginDay 选定，HideUI 消费掉）。</summary>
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

        private static void MarkDrank(string what)
        {
            try
            {
                if (!Active) return;
                if (!ModData.GetBool(DrankKey, false))
                    DiagSwitch.Log(Plugin.LogTag + " 狂战士：服用了" + what + "，今晚过夜后会在随机夜间地点醒来");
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
                DiagSwitch.Log(Plugin.LogTag + " 狂战士：昨晚醉倒，但当前没有可用的夜间地点，照常在店里醒来");
                return;
            }

            string title = SafeTitle(picked);
            ModData.Set(WakeLocKey, picked.Id);
            ModData.SetInt(WakeDayKey, Today);

            try { store.AddNightLog(Txt.Fmt("dsp_berserker_wake_log", title)); } catch { }

            DiagSwitch.Log(Plugin.LogTag + " 狂战士：昨晚醉倒，今早在 '" + picked.Id + "'（" + title + "）醒来");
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

        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.HideUI))]
        internal static class HideUIPatch
        {
            private static void Postfix()
            {
                try { WakeUpAtLocation(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：醒来传送失败 " + e.Message); }
            }
        }

        private static void WakeUpAtLocation()
        {
            string id = ModData.Get(WakeLocKey, "");
            if (string.IsNullOrEmpty(id)) return;
            ModData.Set(WakeLocKey, "");

            if (!Active) return;
            if (ModData.GetInt(WakeDayKey, int.MinValue) != Today) return;   // 不是今早选的地点

            var map = MapUIManager.Instance;
            if (map == null || map.IsInTransit) return;

            AfterhourLocation loc = null;
            try { loc = AfterhourLocation.Get(id); } catch { }
            if (loc == null)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：待醒地点 '" + id + "' 已不存在，留在店里");
                return;
            }

            bool ok = false;
            try { ok = loc.IsDiscovered() && loc.IsAvailable(); } catch { }
            if (!ok)
            {
                DiagSwitch.Log(Plugin.LogTag + " 狂战士：待醒地点 '" + id + "' 此刻不可用，留在店里");
                return;
            }

            // 记录 Travel 前的「昨晚是否主动外出」状态，到达后还原（见 RestoreOutingFlags）。
            bool prevWent = false;
            int prevDay = -1;
            try
            {
                var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                if (hd != null) prevWent = hd.wentToAfterhoursLastNight;
                prevDay = PlayerStore.Instance.lastAfterhourOutingDay;
            }
            catch { }

            DiagSwitch.Log(Plugin.LogTag + " 狂战士：今早在 '" + id + "' 醒来（Travel）");
            map.Travel(loc);

            try { DspRunner.Run(RestoreOutingFlags(loc, prevWent, prevDay)); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 狂战士：还原外出标记失败 " + e.Message); }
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
