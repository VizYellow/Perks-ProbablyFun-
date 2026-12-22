using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 加载期计时（2026-12-22，owner 反馈「打开游戏/加载 mod 要 10 秒以上」的排查工具）。
    ///
    /// 只做一件事：在关键阶段打点，最后按**阶段耗时**打一行汇总（不需要诊断模式；超过 200ms 时
    /// 玩家日志里也能看到）。不改变任何行为、不持有游戏实体、没有 Harmony 目标。
    ///
    /// 用法：
    ///   LoadTiming.Begin();                     // 在 Plugin 的静态构造里调：此刻**早于** PatchAll
    ///   LoadTiming.Flush("PatchAll+构造");       // OnEnable 第一行：得到 PatchAll + Init 的耗时
    ///   LoadTiming.Start("OnEnable");           // 阶段开始
    ///   LoadTiming.Mark("注册特质/专精");        // 子步骤（>=MinMarkMs 才记）
    ///   LoadTiming.Flush("OnEnable");           // 阶段结束
    ///
    /// 设计约束：
    ///   · 只用一个 Stopwatch，`Begin()` 在静态构造里启动（纯 BCL，不碰游戏类型）；
    ///   · `Flush` 的总耗时是「本阶段」= now - phaseStart，不是从 Begin 起的累计值；
    ///   · 每行最多列 12 个子步骤，防止日志膨胀；
    ///   · 所有方法 try/catch 兜住，计时本身永远不能把加载打断。
    /// </summary>
    internal static class LoadTiming
    {
        private const long MinMarkMs = 5;
        private const long MinStepMs = 20;
        private const int MaxSteps = 12;
        private const long AlwaysLogMs = 200;   // 阶段耗时超过这个数就无条件打一行（不走诊断开关）

        private static readonly Stopwatch _sw = Stopwatch.StartNew();
        private static readonly List<string> _marks = new List<string>();
        private static long _phaseStart;
        private static long _last;
        private static bool _begun;

        /// <summary>最早的一次打点：在 Plugin 静态构造里调，记录「PatchAll 之前」的时刻。</summary>
        internal static void Begin()
        {
            try
            {
                if (_begun) return;
                _begun = true;
                _phaseStart = _sw.ElapsedMilliseconds;
                _last = _phaseStart;
            }
            catch { }
        }

        /// <summary>开始一个新阶段：重置阶段起点与记录。</summary>
        internal static void Start(string phase)
        {
            try
            {
                Begin();
                _marks.Clear();
                _phaseStart = _sw.ElapsedMilliseconds;
                _last = _phaseStart;
            }
            catch { }
        }

        /// <summary>在当前阶段记一个子步骤（名字用短词）。</summary>
        internal static void Mark(string name)
        {
            try
            {
                long now = _sw.ElapsedMilliseconds;
                long d = now - _last;
                _last = now;
                if (d >= MinMarkMs) _marks.Add(name + "=" + d + "ms");
            }
            catch { }
        }

        /// <summary>阶段结束：按本阶段耗时打一行汇总。</summary>
        internal static void Flush(string phase)
        {
            try
            {
                long now = _sw.ElapsedMilliseconds;
                long total = now - _phaseStart;
                string detail = "";
                int shown = 0;
                for (int i = 0; i < _marks.Count && shown < MaxSteps; i++)
                {
                    string s = _marks[i];
                    int eq = s.LastIndexOf('=');
                    long v = 0;
                    if (eq >= 0)
                    {
                        string num = s.Substring(eq + 1);
                        if (num.EndsWith("ms", StringComparison.Ordinal)) num = num.Substring(0, num.Length - 2);
                        long.TryParse(num, out v);
                    }
                    if (v < MinStepMs) continue;
                    detail += (detail.Length > 0 ? "，" : "") + s;
                    shown++;
                }
                string line = Plugin.LogTag + " 加载计时[" + phase + "]：" + total + "ms"
                              + (detail.Length > 0 ? "；主要步骤：" + detail : "");
                DiagSwitch.Log(line);
                // 诊断关时：只在本阶段明显偏大时打（避免每天开门刷屏），但不再用累计值做判断。
                if (total >= AlwaysLogMs) Debug.Log(line);
                // 下一阶段从此刻起算，避免调用方忘记 Start 时把空档算进别人头上。
                _phaseStart = now;
                _last = now;
                _marks.Clear();
            }
            catch { }
        }
    }
}
