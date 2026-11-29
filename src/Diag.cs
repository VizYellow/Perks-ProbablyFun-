using System;
using System.Collections;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 轻量心跳诊断（玩家 2026-11-11，血_染红了心：「更新后老存档打开会越来越卡，直到卡闪退，
    /// 停用这个 mod 就正常了」）。
    ///
    /// 这种「越玩越卡」几乎只有三种成因：①每帧/每次动作都在造物品或 GameObject 且不回收；
    /// ②协程/委托越挂越多；③补丁里每帧做重活。日志里看不出增长就无从下手，所以每 60 秒打一行
    /// 关键计数，**只看趋势**：哪一个数字在涨，就去查对应的那条路径。
    ///
    /// 只读、零副作用（不动任何游戏状态），出货后可以一直留着 —— 真出问题时玩家日志里就有证据。
    /// </summary>
    internal static class Diag
    {
        private const float HeartbeatSeconds = 60f;
        private static bool _armed;

        internal static void Arm()
        {
            if (_armed) return;
            _armed = true;
            try { DspRunner.Run(Heartbeat()); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心跳：启动失败 " + e.Message); }
        }

        private static IEnumerator Heartbeat()
        {
            while (true)
            {
                float t = 0f;
                while (t < HeartbeatSeconds) { t += Time.unscaledDeltaTime; yield return null; }

                // ⚠ 先判开关再取样：Snapshot() 要碰 PlayerStore/EmporiumEntry/clientStack，
                //   诊断关着时这些都是白干（心跳每 60 秒一次，白干也没意义）。
                if (!DiagSwitch.Enabled) continue;
                string line = Snapshot();
                if (line != null) DiagSwitch.Log("心跳 " + line);
            }
        }

        private static string Snapshot()
        {
            try
            {
                var sb = new StringBuilder();
                var station = StoreStation.Instance;
                sb.Append("day=").Append(station != null ? station.dayCounter : -1);
                sb.Append(" state=").Append(PlayerStore.Instance != null ? PlayerStore.Instance.storeState.ToString() : "?");

                int items = -1;
                try { var all = EmporiumEntry.Instance?.GetAllItems(); items = all != null ? all.Count : -1; } catch { }
                sb.Append(" items=").Append(items);

                int queue = -1;
                try { queue = PlayerStore.Instance.storeClientManager.clientStack.Count; } catch { }
                sb.Append(" queue=").Append(queue);

                sb.Append(" fps=").Append(Mathf.RoundToInt(1f / Mathf.Max(0.0001f, Time.unscaledDeltaTime)));
                sb.Append(" frame=").Append(Time.frameCount);
                return sb.ToString();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 心跳：取样失败 " + e.Message);
                return null;
            }
        }
    }

    /// <summary>把心跳挂到开局/读档之后（PlayerStore.BeginDay 每次开门都会跑，幂等）。</summary>
    internal static class DiagArm
    {
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { Diag.Arm(); }
        }
    }
}
