using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 保护性失忆（-1，POSITIVE，cost = 1，显示 -1）：每天掷一次，命中时移除自己和当前特质列表中的下一个。
    /// 概率 = 5% + 已过天数 × 1%（封顶 100%）。
    ///
    /// 落点（均按 game_20261222_1021 反编译核对）：
    ///   · 获得当天写入 ModData `dsp_protective_amnesia_start_day`（StoreStation.dayCounter）。
    ///   · 每天 `PlayerStore.BeginDay` Postfix 掷一次；`dsp_protective_amnesia_last_roll_day` 记「今天已掷」，
    ///     同一存档同一天重复进入 BeginDay 也不会多掷（这条会落盘，读回当天也不会重摇）。
    ///     当天概率 = 5 + (today - start)（已过天数取 0 起、封顶 100）→ `RNG.Roll(int percent)`。
    ///     注意：开局特质在第一次 BeginDay 跑到时 dayCounter 已是 2（已过 1 天），所以首掷是 6%（见报告）。
    ///   · 命中：先按当前 `PlayerStore.Instance.startingPerks` 顺序找到自己的下标，记下 index+1 的 id
    ///     （**必须在删自己之前记**，删完下标会前移），`StartingPerk.RemovePerk("dsp_protective_amnesia")`，
    ///     若下一个存在且不是自己，再 `StartingPerk.RemovePerk(nextId)`；没有下一个就只删自己。
    ///     `StartingPerk.RemovePerk`（StartingPerk.cs:268-278）只按 id 摘 `startingPerks` 的第一项，
    ///     不跑 `MindReprogrammerHelper.OnPerkRemoved` 的摘除回滚（见报告里的未验证风险）。
    ///   · 描述是静态键，交给 AddPerk 默认 provider；本类没有进程级静态缓存，读档/换档无需复位。
    /// </summary>
    internal static class ProtectiveAmnesia
    {
        internal const int BaseChancePercent = 5;
        internal const int DailyIncreasePercent = 1;
        internal const string StartDayKey = "dsp_protective_amnesia_start_day";
        internal const string LastRollDayKey = "dsp_protective_amnesia_last_roll_day";
        private const int MissingDay = int.MinValue;

        internal static bool Active
        {
            get
            {
                try { return StartingOptions.Has(StartingOptions.PerkProtectiveAmnesia); }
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
                DiagSwitch.Log(Plugin.LogTag + " 保护性失忆：开始日 = 第 " + today + " 天（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 保护性失忆：记录开始日失败 " + e.Message);
            }
        }

        /// <summary>取开始日；老档 / 他途拿到而没有键时，把今天写成开始日并返回今天。</summary>
        private static int GetOrInitStartDay(int today, string reason)
        {
            int start = MissingDay;
            try { start = ModData.GetInt(StartDayKey, MissingDay); } catch { }
            if (start != MissingDay) return start;
            ModData.SetInt(StartDayKey, today);
            DiagSwitch.Log(Plugin.LogTag + " 保护性失忆：没有开始日记录，按第 " + today + " 天起算（" + reason + "）");
            return today;
        }

        private static int ChanceFor(int today, int start)
        {
            // BeginDay 的 Postfix 跑时 dayCounter 已经 ++：开局第 1 天拿到的，
            // 第一次 BeginDay 是第 2 天、是「第 1 晚」→ 用 today-start-1 才让首掷是 5%（之后逐日 +1%）。
            long elapsed = (long)today - start - 1;
            if (elapsed < 0) elapsed = 0;
            long p = BaseChancePercent + elapsed * DailyIncreasePercent;
            if (p > 100) p = 100;
            return (int)p;
        }

        /// <summary>今天的命中概率（诊断用；没有开始日记录按 5%）。</summary>
        internal static int ChancePercent
        {
            get
            {
                try
                {
                    int today;
                    if (!TryToday(out today)) return 0;
                    int start = MissingDay;
                    try { start = ModData.GetInt(StartDayKey, MissingDay); } catch { }
                    if (start == MissingDay) return BaseChancePercent;
                    return ChanceFor(today, start);
                }
                catch { return 0; }
            }
        }

        /// <summary>BeginDay Postfix 每天调一次：同一存档的同一天只 Roll 一次（last_roll_day 持久化在 ModData）。</summary>
        internal static void Tick(string reason)
        {
            try
            {
                if (!Active) return;
                int today;
                if (!TryToday(out today)) return;

                int lastRoll = MissingDay;
                try { lastRoll = ModData.GetInt(LastRollDayKey, MissingDay); } catch { }
                if (lastRoll == today) return;   // 今天已经掷过

                int start = GetOrInitStartDay(today, reason);
                int percent = ChanceFor(today, start);
                // 先落「今天已掷」再 Roll：哪怕同一天 BeginDay 被别的 mod 重入/重调，也不会多掷
                ModData.SetInt(LastRollDayKey, today);

                bool hit = RNG.Roll(percent);
                DiagSwitch.Log(Plugin.LogTag + " 保护性失忆：第 " + today + " 天，概率 " + percent + "%，结果 "
                          + (hit ? "命中" : "未命中") + "（" + reason + "）");
                if (!hit) return;

                string nextId = NextPerkId();
                StartingPerk.RemovePerk(StartingOptions.PerkProtectiveAmnesia);
                bool removedNext = false;
                if (!string.IsNullOrEmpty(nextId) && nextId != StartingOptions.PerkProtectiveAmnesia)
                {
                    StartingPerk.RemovePerk(nextId);
                    try { MindReprogrammerCompat.RunRemovalRollbacks(nextId); } catch { }
                    removedNext = true;
                }
                DiagSwitch.Log(Plugin.LogTag + " 保护性失忆：命中，已移除 dsp_protective_amnesia"
                          + (removedNext ? " 与下一个特质 " + nextId : "（后面没有可移除的特质）"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 保护性失忆：每日结算失败 " + e.Message);
            }
        }

        /// <summary>按当前 PlayerStore.Instance.startingPerks 的顺序，取自己后面紧挨着的那一项的 id（不先删自己）。</summary>
        private static string NextPerkId()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.startingPerks == null) return null;
                var list = store.startingPerks;
                int self = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p != null && p.id == StartingOptions.PerkProtectiveAmnesia) { self = i; break; }
                }
                if (self < 0 || self + 1 >= list.Count) return null;
                var next = list[self + 1];
                return next != null ? next.id : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 保护性失忆：读取下一个特质失败 " + e.Message);
                return null;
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
    }
}
