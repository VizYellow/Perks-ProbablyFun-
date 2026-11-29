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
    ///   · 每步打一行日志：**真改了存档的那一行恒定可见**（Debug.Log，不被诊断开关吞，
    ///     迁移是修老档的，必须能在玩家日志里查到；也让玩家知道我们动了他的数据），
    ///     常规跳过/无需处理走 DiagSwitch.Log 门控；
    ///   · 任何异常都吞掉，绝不阻断读档；**失败不落 DoneKey**，下次读档重试。
    ///
    /// 结构：`Migrations` 是可扩展列表，以后加新迁移往里塞一个 IMigration 即可。
    ///
    /// ── 加一条新迁移的模板（照抄改）────────────────────────────────────────
    ///   private class MyMigration : IMigration
    ///   {
    ///       public string Name => "一句话说明这条在修什么";
    ///       private const string DoneKey = "dsp_migration_xxx_v1";   // 换版本号就换新键 = 可重跑
    ///       private const string EvidenceKey = "...";                // 铁证键（没有就不删数据）
    ///
    ///       public void Run(string reason)
    ///       {
    ///           try
    ///           {
    ///               if (ModData.GetBool(DoneKey, false)) { DiagSwitch.Log("…跳过"); return; }
    ///               // ① 先做「可能失败的前置检查」（Game 对象就绪没有）→ 没就绪就 return，绝不落 Done
    ///               // ② 只读判断：这一档到底需不需要改
    ///               // ③ 最小写入：改完立刻 ModData.SetBool(DoneKey, true)
    ///               // ④ 真改了存档 → Debug.Log 恒定可见；没改 → DiagSwitch.Log
    ///           }
    ///           catch (Exception e) { Debug.LogWarning(…失败（下次读档重试）…); }   // 不落 Done
    ///       }
    ///   }
    ///   → 然后把它加进下面 `Migrations` 列表。
    ///
    /// ⚠ 两条铁律：
    ///   ① **没有铁证不许改数据**。老档里「看起来不对」的东西，可能是玩家自己合法选的
    ///      （#40 油嘴滑舌第一版就是「非吸血鬼档 ⇒ 删」，会误删合法特质，被审计判 P0）。
    ///   ② **「做不成」和「做完了不需要做」必须分开**。前置对象没就绪 → 不落 Done，等下次；
    ///      确定这档不需要改 → 落 Done。搞混一次，这条迁移对这一档就永久失效了。
    /// ────────────────────────────────────────────────────────────────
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
                        // 已判定过的档不再重复跑（这一行是「每步打日志」里的常规步骤，走门控）
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：本档已迁移过，跳过");
                        return;
                    }

                    // 铁证：旧 bug 写过这个键才删；没有铁证一律不动（玩家合法持有油嘴滑舌的三条来路都保）
                    if (!ModData.GetBool(OldVampireGrantKey, false))
                    {
                        // 没有铁证 = 这个档从来没被旧 bug 误加过，属于**终局判定**，可以落 Done。
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：无旧授予铁证，保留现状（" + reason + "）");
                        ModData.SetBool(DoneKey, true);
                        return;
                    }

                    var store = PlayerStore.Instance;
                    if (store == null || store.startingPerks == null)
                    {
                        // ⚠ 不落 DoneKey：这一刻 PlayerStore 还没建好，下一次读档必须还能重试。
                        //   （旧写法在这里直接置 Done，等于把这一档永久跳过 —— 迁移器等于没跑。）
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：PlayerStore 未就绪，本次跳过（下次读档重试）");
                        return;
                    }

                    int removed = RemoveAll(StartingOptions.PerkSilvertongue);
                    if (removed > 0)
                    {
                        // 真改了存档数据，这一行恒定可见（不走诊断开关），方便玩家日志里追责
                        Debug.Log(Plugin.LogTag + " 老档迁移[油嘴滑舌]：已移除旧 bug 误加的 dsp_silvertongue ×"
                                  + removed + "（有旧授予铁证，" + reason + "）");
                    }
                    else
                    {
                        DiagSwitch.Log("老档迁移[油嘴滑舌]：有铁证但身上已无 dsp_silvertongue，无需处理");
                    }

                    ModData.SetBool(DoneKey, true);
                }
                catch (Exception e)
                {
                    // 失败不落 DoneKey：下次读档还会再试一次（迁移器本来就该幂等重试）
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[油嘴滑舌]：失败（下次读档重试）" + e.Message);
                }
            }

            /// <summary>
            /// 把某个 id 的特质从 <c>PlayerStore.startingPerks</c> 里**全部**去掉，返回去掉的条数。
            ///
            /// 为什么不用 `StartingPerk.RemovePerk`：
            ///   · 它只删**第一个**匹配项（`StartingPerk.cs:239-249` 里 `break`），重复项会漏；
            ///   · 它内部 `startingPerks[i].id.Equals(...)` 对 `id == null` 的元素会抛
            ///     NullReferenceException，脏档上会直接中断。
            /// 这里自己倒序删，两个问题一起避开。
            /// </summary>
            private static int RemoveAll(string perkId)
            {
                int removed = 0;
                try
                {
                    var list = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null;
                    if (list == null) return 0;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var p = list[i];
                        if (p == null) continue;
                        string id = null;
                        try { id = p.id; } catch { }
                        if (string.Equals(id, perkId, StringComparison.Ordinal))
                        {
                            list.RemoveAt(i);
                            removed++;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 老档迁移[油嘴滑舌]：删除过程异常 " + e.Message);
                }
                return removed;
            }
        }
    }
}
