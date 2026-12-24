using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 骨折（+1，NEGATIVE，cost = -1，显示 +1）：无法进行夜间活动；获得后满 14 天移除此特质。
    ///
    /// 落点（均按 game_20261222_1021 反编译核对）：
    ///   · 夜间外出入口只有 `StoreDoor.OnClick`（StoreDoor.cs:40-54）：
    ///     非 devMode 时要同时满足 未重伤、无 crackdown 事件、非广场恐惧休息夜、isAfterhoursIntroduced、
    ///     storeState == CLOSED 且 visitLeftTonight &gt; 0 才会 `Clicked()` 进 Afterhour。
    ///     本类只在这个 OnClick 的 Prefix 里 Active 时 return false（devMode 的直通分支也一并拦下）
    ///     —— **不改 visitLeftTonight**。
    ///     原因：漫游癖（Wanderlust）与哥斯拉（Godzilla）都会在 EndAndClose 时 `visitLeftTonight += N`，
    ///     清零会破坏这两个特质的记账与「不流失顾客」判定；这里仅拦「点门外出」这个动作，
    ///     两个特质照常往计数里加，只是骨折者点门不开。回店结算不会因没出门而受影响
    ///     （实际上出不了门，`wentToAfterhoursLastNight` 也就不会置 true）。
    ///   · 门悬停提示：`StoreDoor.GetTooltip` 在「本可外出」的那一支里改用骨折描述，
    ///     原版的重伤 / 太晚 / 搜查 / 恐旷休息等提示优先保留；否则玩家会看到「离开店铺」却点不动。
    ///   · 倒计时：获得当天（`StoreStation.dayCounter`，装修开局允许负数）写进 ModData
    ///     `dsp_fracture_start_day`；`PlayerStore.BeginDay`（PlayerStore.cs:1539，先 StartDay() 把
    ///     dayCounter++）的 Postfix 里看 `today - start >= 14` 就 `StartingPerk.RemovePerk("dsp_fracture")`
    ///     （原版 StartingPerk.cs:268-278，只从 PlayerStore.startingPerks 按 id 摘一项）。
    ///     即第 1 天拿到：第 1 天剩 14 天 … 第 14 天剩 1 天，过完第 14 夜进入第 15 天时移除。
    ///   · 描述：provider 每次 GetLocalizedDescription() 现算（StartingPerk.cs:128-140）。
    ///     激活时走动态键 `dsp_fracture_days_description`（{0} = 剩余天数，14→1），
    ///     否则走静态键 `dsp_fracture_description`。读不到开始日时按「刚拿到」显示 14，不改存档；
    ///     下一次 BeginDay 的 Tick 会把开始日补成当天（「首次 Tick 补设」）。
    ///   · 开局 OnNewGame 里 MarkStart("开局")；局中经 雄星壮志 / 心灵重编程器拿到走
    ///     ApplySinglePerkStartEffect 的 case → MarkStart(reason)；任何他途塞进 startingPerks 的，
    ///     没有键时由 BeginDay 的 Tick 兜底补记。没有进程级静态缓存，读档/换档无需复位。
    /// </summary>
    internal static class Fracture
    {
        internal const int DurationDays = 14;
        internal const string StartDayKey = "dsp_fracture_start_day";
        private const int MissingDay = int.MinValue;

        internal static bool Active
        {
            get
            {
                try { return StartingOptions.Has(StartingOptions.PerkFracture); }
                catch { return false; }
            }
        }

        private static bool TryToday(out int today)
        {
            today = 0;
            try
            {
                if (PlayerStore.Instance == null) return false;
                var station = StoreStation.Instance;
                if (station == null) return false;
                today = station.dayCounter;
                return true;
            }
            catch { return false; }
        }

        /// <summary>获得（或开局持有）时把起点钉到今天，覆盖旧值。拿不到天号时留空，交给 Tick 补。</summary>
        internal static void MarkStart(string reason)
        {
            try
            {
                if (!Active) return;
                int today;
                if (!TryToday(out today)) return;
                ModData.SetInt(StartDayKey, today);
                DiagSwitch.Log(Plugin.LogTag + " 骨折：开始日 = 第 " + today + " 天（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 骨折：记录开始日失败 " + e.Message);
            }
        }

        /// <summary>取开始日；老档 / 他途拿到而没有键时，把今天写成开始日并返回今天。</summary>
        private static int GetOrInitStartDay(int today, string reason)
        {
            int start = MissingDay;
            try { start = ModData.GetInt(StartDayKey, MissingDay); } catch { }
            if (start != MissingDay) return start;
            ModData.SetInt(StartDayKey, today);
            DiagSwitch.Log(Plugin.LogTag + " 骨折：没有开始日记录，按第 " + today + " 天起算（" + reason + "）");
            return today;
        }

        /// <summary>14 - 已过天数，夹在 1..14（激活期间至少显示 1）。没有开始日记录时按刚拿到算（14）。</summary>
        internal static int RemainingDays
        {
            get
            {
                try
                {
                    int today;
                    if (!TryToday(out today)) return DurationDays;
                    int start = MissingDay;
                    try { start = ModData.GetInt(StartDayKey, MissingDay); } catch { }
                    if (start == MissingDay) return DurationDays;
                    return ClampRemaining((long)DurationDays - ((long)today - start));
                }
                catch { return DurationDays; }
            }
        }

        private static int ClampRemaining(long left)
        {
            if (left < 1) return 1;
            if (left > DurationDays) return DurationDays;
            return (int)left;
        }

        /// <summary>descriptionProvider 入口：激活时动态显示剩余天数，否则静态文案。</summary>
        internal static string Describe()
        {
            try
            {
                // EmporiumEntry.Instance 只在店铺场景里非空：主菜单的选特质界面此时 PlayerStore.Instance
                // 可能还留着上一档的 startingPerks，光看 Has 会把「上一档有骨折」误当成激活并在选特质时
                // 显示成倒计时。加这道场景守卫，主菜单/选特质时一律回静态文案。
                if (Active && EmporiumEntry.Instance != null)
                    return Txt.Fmt("dsp_fracture_days_description", RemainingDays);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 骨折：生成动态描述失败 " + e.Message);
            }
            return Txt.Get("dsp_fracture_description");
        }

        /// <summary>每天 BeginDay（dayCounter 已 ++）过一遍：满 14 天摘掉。</summary>
        internal static void Tick(string reason)
        {
            try
            {
                if (!Active) return;
                int today;
                if (!TryToday(out today)) return;
                int start = GetOrInitStartDay(today, reason);
                long elapsed = (long)today - start;
                if (elapsed >= DurationDays)
                {
                    StartingPerk.RemovePerk(StartingOptions.PerkFracture);
                    DiagSwitch.Log(Plugin.LogTag + " 骨折：已满 " + DurationDays + " 天（第 " + start
                              + " 天拿到，今天第 " + today + " 天），特质移除（" + reason + "）");
                    return;
                }
                int left = ClampRemaining((long)DurationDays - elapsed);
                DiagSwitch.Log(Plugin.LogTag + " 骨折：第 " + today + " 天，剩余 " + left + " 天（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 骨折：每日检查失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                try { Tick("换天"); } catch { }
            }
        }

        /// <summary>夜间外出唯一入口：骨折生效时拦下 StoreDoor.OnClick 的整段原逻辑（return false）。</summary>
        [HarmonyPatch(typeof(StoreDoor), nameof(StoreDoor.OnClick))]
        internal static class DoorClickPatch
        {
            private static bool Prefix()
            {
                try
                {
                    if (!Active) return true;
                    DiagSwitch.Log(Plugin.LogTag + " 骨折：今晚不能外出（已拦下 StoreDoor.OnClick）");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 门悬停提示：骨折生效且「本可外出」时（已关门、仍有夜间行动次数、无重伤 / 搜查 / 恐旷休息）
        /// 用骨折描述（动态剩余天数）代替原版的「离开店铺」；其它原版提示（重伤、太晚、搜查…）原样保留。
        /// </summary>
        [HarmonyPatch(typeof(StoreDoor), nameof(StoreDoor.GetTooltip))]
        internal static class DoorTooltipPatch
        {
            private static bool Prefix(ref string __result)
            {
                try
                {
                    if (!Active) return true;
                    var store = PlayerStore.Instance;
                    if (store == null || store.storeState != PlayerStore.StoreState.CLOSED) return true;
                    if (store.visitLeftTonight <= 0) return true;
                    if (HealthData.IsSeriouslyWounded()) return true;
                    if (StoreStation.Instance.storeEventManager.IsEventActive("crackdown")) return true;
                    if (StartingPerkContent.IsAgoraphobiaResting()) return true;
                    __result = Describe();
                    return false;
                }
                catch { return true; }
            }
        }
    }
}
