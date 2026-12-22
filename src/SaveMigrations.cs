using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 老档幂等迁移器（owner 2026-11-29 派单）。
    ///
    /// 触发点：读档完成（Plugin.HandleGameLoaded）。每条迁移：
    ///   · 只读判断 + 最小写入（能不写就不写）；
    ///   · 自带 ModData 幂等键，跑过一次就不再跑；
    ///   · 每步打一行日志（走 DiagSwitch 门控之外的关键行用 Log，保证迁移痕迹始终可见——
    ///     迁移是修老档的，不该被诊断开关吞掉；普通步骤用 DiagSwitch.Log）；
    ///   · 任何异常都吞掉，绝不阻断读档。
    ///
    /// 结构：`Migrations` 是可扩展列表，以后加新迁移往里塞一个 IMigration 即可。
    /// </summary>
    internal static class SaveMigrations
    {
        private interface IMigration
        {
            string Name { get; }
            void Run(string reason);
        }

        /// <summary>全部迁移项，按顺序跑。</summary>
        private static readonly List<IMigration> Migrations = new List<IMigration>
        {
            // ⚠ 2026-12-11：装修改回「第 -6 天开局」后，这条「把负天数归 1」的迁移会把开局当场抹平，
            //   所以**停用**（保留类定义，方便以后需要时再打开）。原因见 Trait34 ③ 段。
            // new RepairRenovationNegativeDay(),
            new RemoveStraySilvertongue(),
        };

        /// <summary>读档完成后跑一次（Plugin.HandleGameLoaded 调）。判重纯靠各迁移项自己的 ModData 幂等键，跨进程/换档都成立。</summary>
        internal static void RunAll(string reason)
        {
            try
            {
                DiagSwitch.Log(Plugin.LogTag + " 老档迁移：开始（" + reason + "，共 " + Migrations.Count + " 项）");
                foreach (var m in Migrations)
                {
                    if (m == null) continue;
                    try { m.Run(reason); }
                    catch (Exception e)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 老档迁移：" + m.Name + " 异常（已跳过，不影响读档）" + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 老档迁移：整体失败（不影响读档）" + e.Message);
            }
        }

        // ---------------------------------------------------------------- 迁移项 0

        /// <summary>
        /// 修「装修」留下的负天数老档（玩家 2026-12-09 报：负 7 天开局 + 开门 0 客人）。
        ///
        /// 根因与修法见 <c>Trait34.cs</c> 那段 ③ 的说明：旧实现把 `PlayerStore.startingDay` 与
        /// `StoreStation.dayCounter` 都写成 **-6**，而 `StoreStation.dayCounter` 是
        /// `[ES3Serializable]`（StoreStation.cs:23）⇒ 负值直接进了存档。
        /// 0.9.864 起装修不再动天数，但**已经存成负数的档**不会自己好：
        ///   · 原版每一条 `dayCounter == 1/2/7/…` 的引导客人调度永远命中不了 ⇒ 开门 0 客人；
        ///   · `StoreCalendar.GetDayOfWeek()` 的 switch 只覆盖 0..6 ⇒ HUD 星期显示 "Error"；
        ///   · 夜间服务价 `dayCounter / 10` 向零截断 ⇒ 白便宜。
        ///
        /// 修法：把 `dayCounter` 归到 **1**（= 原版开局日），顺手把两个倒计时复位成原版开局值
        /// （`dayUntilRent = 6` / `dayUntilLoan = 12`，PlayerStore.cs:819-820 ——
        /// 旧实现给它们 +7 变成了 13 / 19）。`startingDay` 也一起改回 1：
        /// 它是 `[ES3NonSerializable]`、且开局后只被 `skipIntro` 那段（PlayerStore.cs:2066）读，
        /// 负数会让 `dayCounter < startingDay + 3` 恒成立而无限给「入室盗窃宽限期」。
        ///
        /// 判据只认「真的被旧装修压过」的档：`dayCounter &lt; 1` **且**身上有 `dsp_renovation`。
        /// 没选装修却出现负天数的档（别的 mod/改档工具造成）不动它 —— 那不是我们该改的数据。
        /// 幂等键 dsp_migration_renovation_day_v1：每档跑一次（值一旦归正，判据自然不再成立）。
        /// </summary>
        private class RepairRenovationNegativeDay : IMigration
        {
            public string Name => "修装修留下的负天数";

            private const string DoneKey = "dsp_migration_renovation_day_v1";

            public void Run(string reason)
            {
                try
                {
                    if (ModData.GetBool(DoneKey, false))
                    {
                        DiagSwitch.Log("老档迁移[装修负天数]：本档已迁移过，跳过");
                        return;
                    }

                    var store = PlayerStore.Instance;
                    var station = StoreStation.Instance;
                    if (store == null || station == null) return;      // 读档还没就绪 → 下次再来

                    bool hasPerk = false;
                    try
                    {
                        var list = store.startingPerks;
                        if (list != null)
                        {
                            for (int i = 0; i < list.Count; i++)
                            {
                                var p = list[i];
                                if (p != null && p.id == StartingOptions.PerkRenovation) { hasPerk = true; break; }
                            }
                        }
                    }
                    catch { }

                    if (!hasPerk)
                    {
                        DiagSwitch.Log("老档迁移[装修负天数]：本档没选装修，不动（" + reason + "）");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    int before = station.dayCounter;
                    if (before >= 1)
                    {
                        DiagSwitch.Log("老档迁移[装修负天数]：天数已是第 " + before + " 天，无需处理（" + reason + "）");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    station.dayCounter = 1;             // 原版开局日
                    store.startingDay = 1;              // 原版基准（旧实现写成了负数）
                    store.dayUntilRent = 6;             // PlayerStore.cs:819
                    store.dayUntilLoan = 12;            // PlayerStore.cs:820
                    ModData.SetBool(DoneKey, true);

                    // 这条要能被玩家/日志直接看见：迁移是修老档的，别被诊断开关吞掉
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[装修负天数]：dayCounter " + before
                                     + " → 1（dayUntilRent/dayUntilLoan 复位 6/12，startingDay → 1）。"
                                     + "原先负天数期间那几天没有客人是必然的，从今天起恢复正常（" + reason + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[装修负天数]：失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 迁移项 1

        /// <summary>
        /// 清掉「旧吸血鬼 bug 误加」的 <c>dsp_silvertongue</c>（油嘴滑舌）。
        ///
        /// 背景（#40，2026-11-28 已修主代码）：旧版吸血鬼把蓝血奖励错误地给成了本 mod 的
        /// <c>dsp_silvertongue</c>（应是原版 <c>diplomatic</c> 舌灿莲花）。那份误加**只可能发生在
        /// 吸血鬼档**，且写下了旧授予键 `dsp_vampire_granted_silvertongue = true`（铁证）。
        ///
        /// ⚠ P0 教训（2026-11-29 审计验收 eaaa09c 指出）：第一版误用「非吸血鬼档 ⇒ 删」的判定，
        /// 方向反了——dsp_silvertue 是本 mod 自己的正向特质，非吸血鬼玩家完全可能合法持有
        /// （开局自选 / 雄星壮志抽到 / 心灵重编程器装上），那条判定会误删合法特质。
        /// 现在只认铁证：<b>仅当</b> `dsp_vampire_granted_silvertongue == true`（旧 bug 确实加过）
        /// 且身上仍有 dsp_silvertongue 时才删；其余一律保留。
        ///
        /// 幂等键：dsp_migration_silvertongue_v1（每档跑一次，纯 ModData 判重，跨进程/换档都成立）。
        /// ⚠ 技术债 MD-03（2026-12-22）：这个键**只在真正做完才落**。读档未就绪（PlayerStore /
        /// startingPerks 还是 null）与任何异常都不落键 ⇒ 下次读档重试；重试本身幂等
        /// （身上已无 dsp_silvertongue 时会走「无需处理」分支再落键）。
        /// </summary>
        private class RemoveStraySilvertongue : IMigration
        {
            public string Name => "清理误加的 dsp_silvertongue";

            private const string DoneKey = "dsp_migration_silvertongue_v1";
            private const string OldVampireGrantKey = "dsp_vampire_granted_silvertongue"; // 旧 bug 时代的授予键（铁证）

            public void Run(string reason)
            {
                try
                {
                    if (ModData.GetBool(DoneKey, false))
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：本档已迁移过，跳过");
                        return;
                    }

                    // 铁证：旧 bug 写过这个键才删；没有铁证一律不动（玩家合法持有油嘴滑舌的三条来路都保）
                    if (!ModData.GetBool(OldVampireGrantKey, false))
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：无旧授予铁证，保留现状（" + reason + "）");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    var store = PlayerStore.Instance;
                    if (store == null || store.startingPerks == null)
                    {
                        // ⚠ 技术债 MD-03（2026-12-22）：这里以前就落 DoneKey —— 读档还没就绪
                        // （PlayerStore.startingPerks 尚未反序列化）会把「清理油嘴滑舌」永久放弃，
                        // 那个老档就再也清不掉了。未就绪 = 这次什么也没做，**不落键**，下次读档重试。
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：PlayerStore 还没就绪，本次不动、保持可重试（" + reason + "）");
                        return;
                    }

                    bool hasStray = false;
                    foreach (var p in store.startingPerks)
                    {
                        if (p != null && p.id == StartingOptions.PerkSilvertongue) { hasStray = true; break; }
                    }

                    if (hasStray)
                    {
                        StartingPerk.RemovePerk(StartingOptions.PerkSilvertongue);
                        DiagSwitch.Log(Plugin.LogTag + " 老档迁移[油嘴滑舌]：已移除旧 bug 误加的 dsp_silvertongue（有旧授予铁证，" + reason + "）");
                    }
                    else
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：有铁证但身上已无 dsp_silvertongue，无需处理");
                    }

                    ModData.SetBool(DoneKey, true);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[油嘴滑舌]：失败 " + e.Message);
                    // ⚠ 技术债 MD-03（2026-12-22）：异常分支以前也落 DoneKey —— 一次偶发异常
                    // （比如 RemovePerk 撞上读档未就绪）就等于永久放弃这条清理。异常 = 没做完，
                    // 不落键，下次读档重试；重复跑是幂等的（见下）。
                }
            }
        }
    }
}
