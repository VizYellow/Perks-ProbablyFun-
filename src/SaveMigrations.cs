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
            new RemoveStraySilvertongue(),
        };

        private static bool _ranThisLoad;

        /// <summary>读档完成后跑一次（Plugin.HandleGameLoaded 调）。同一次读档只跑一轮。</summary>
        internal static void RunAll(string reason)
        {
            if (_ranThisLoad) return;
            _ranThisLoad = true;
            try
            {
                Debug.Log(Plugin.LogTag + " 老档迁移：开始（" + reason + "，共 " + Migrations.Count + " 项）");
                foreach (var m in Migrations)
                {
                    if (m == null) continue;
                    try { m.Run(reason); }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 老档迁移：" + m.Name + " 异常（已跳过，不影响读档）" + e.Message);
                    }
                }
                Debug.Log(Plugin.LogTag + " 老档迁移：全部完成（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 老档迁移：整体失败（不影响读档）" + e.Message);
            }
        }

        /// <summary>进程内换档时复位（新档/读另一个档时允许再跑一次）。</summary>
        internal static void ResetSession()
        {
            _ranThisLoad = false;
        }

        // ---------------------------------------------------------------- 迁移项 1

        /// <summary>
        /// 清掉「非吸血鬼来源」的 <c>dsp_silvertongue</c>（油嘴滑舌）。
        ///
        /// 背景（#40，2026-11-28 已修主代码）：旧版吸血鬼把蓝血奖励错误地给成了本 mod 的
        /// <c>dsp_silvertongue</c>（应是原版 <c>diplomatic</c> 舌灿莲花）。老档里因此可能躺着一份
        /// 误加的油嘴滑舌。owner 2026-11-27 当时定过「不做迁移、保留不撤」，本迁移按
        /// 2026-11-29 新派单落地：只清「非吸血鬼来源」的那份——
        ///   · 玩家没选吸血鬼（dsp_vampire 不在 startingPerks）→ 身上若有 dsp_silvertongue 就是误加，删；
        ///   · 玩家选了吸血鬼、且 ModData 记录我们确实授予过（dsp_vampire_granted_diplomatic 之外的
        ///     旧键 dsp_vampire_granted_silvertongue = true）→ 那是「吸蓝血期间借来的」，也删
        ///     （现在吸蓝血给的是 diplomatic，dsp_silvertongue 不该再挂在吸血鬼档上）；
        ///   · 玩家自己开局就选了油嘴滑舌（吸血鬼档或非吸血鬼档）→ **保留**，不动。
        /// 判「自己选的」的依据：开局选的特质会进 NewGameData，但老档里混在一起认不出来，
        /// 所以只在「没吸血鬼 + 没旧授予键」时才删——这是「既非吸血鬼、也非吸蓝血借来」的严格交集。
        ///
        /// 幂等键：dsp_migration_silvertongue_v1（每档跑一次）。
        /// </summary>
        private class RemoveStraySilvertongue : IMigration
        {
            public string Name => "清理误加的 dsp_silvertongue";

            private const string DoneKey = "dsp_migration_silvertongue_v1";
            private const string OldVampireGrantKey = "dsp_vampire_granted_silvertongue"; // 旧 bug 时代的授予键

            public void Run(string reason)
            {
                try
                {
                    if (ModData.GetBool(DoneKey, false))
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：本档已迁移过，跳过");
                        return;
                    }

                    var store = PlayerStore.Instance;
                    if (store == null || store.startingPerks == null)
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：PlayerStore 未就绪，跳过");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    bool hasVampire = StartingOptions.Has(StartingOptions.PerkVampire);
                    bool vampireGranted = ModData.GetBool(OldVampireGrantKey, false);

                    bool hasStray = false;
                    foreach (var p in store.startingPerks)
                    {
                        if (p != null && p.id == StartingOptions.PerkSilvertongue) { hasStray = true; break; }
                    }

                    if (!hasStray)
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：身上没有 dsp_silvertongue，无需处理");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    // 严格口径：没吸血鬼、也没旧授予记录 ⇒ 这份 dsp_silvertongue 来路不明（旧 bug 误塞），删掉
                    if (!hasVampire && !vampireGranted)
                    {
                        StartingPerk.RemovePerk(StartingOptions.PerkSilvertongue);
                        Debug.Log(Plugin.LogTag + " 老档迁移[油嘴滑舌]：已移除误加的 dsp_silvertongue（非吸血鬼档，" + reason + "）");
                    }
                    else
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：吸血鬼档或有旧授予记录，保留现状（" + reason + "）");
                    }

                    ModData.SetBool(DoneKey, true);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[油嘴滑舌]：失败 " + e.Message);
                    try { ModData.SetBool(DoneKey, true); } catch { }
                }
            }
        }
    }
}
