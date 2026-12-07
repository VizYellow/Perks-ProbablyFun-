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
                DiagSwitch.Log(Plugin.LogTag + " 老档迁移：全部完成（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 老档迁移：整体失败（不影响读档）" + e.Message);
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
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：PlayerStore 未就绪，跳过");
                        ModData.SetBool(DoneKey, true);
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
                    try { ModData.SetBool(DoneKey, true); } catch { }
                }
            }
        }
    }
}
