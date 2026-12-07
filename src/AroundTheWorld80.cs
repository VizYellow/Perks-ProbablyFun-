using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 80天环游地球（0，中性）—— 2026-11-21 设计稿（原「宇宙真理」改名）。
    ///
    /// 设计稿：「从第 80 天开始游戏。接下来你会遭遇前 80 天发生的所有事件。
    ///   开局获得 1000 信用点和 15 点所有派系声望。警告：可能有 bug。」
    /// owner 补充口径：「不需要管前面实际上发生了什么，只需要把前 80 天的固定事件发生时间
    ///   改为接下来一周就行了（一个事件链每天只能发生一个事件，本身有提到时间间隔的，
    ///   前一个事件完全结束才能下一个）」。
    ///
    /// 实现：
    ///   ① 开局把 `StoreStation.dayCounter` 拨到 80、`playerCash = 1000`、所有派系 `+15` 声望；
    ///   ② 把事件池里的固定事件按「每天一个」排到接下来一周
    ///      （`StoreEventManager.QueueFuturEvent(ev, delay, IsKnown:true)`，delay = 1..7）。
    /// ⚠ 稿子自己写「可能有 bug」：事件重放这块是最实验性的，出问题先看日志。
    /// </summary>
    internal static class AroundTheWorld80
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkAroundWorld80);

        internal const int StartDay = 80;
        private const int StartCash = 1000;
        private const double FactionRepBonus = 15.0;

        /// <summary>是不是「跳过开场」（NewGameData.skipIntro → PlayerStore.skipIntro，PlayerStore.cs:836）。</summary>
        internal static bool SkipIntro()
        {
            try { return PlayerStore.Instance != null && PlayerStore.Instance.skipIntro; }
            catch { return false; }
        }

        internal static void ApplyAtNewGame()
        {
            if (!Active) return;
            try
            {
                // 只在「跳过开场」时可用（owner 2026-11-22：「不是无尽模式限定，而是跳过开场时可用」）。
                if (!SkipIntro())
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 80天环游地球：没跳过开场，不可用，跳过开局结算");
                    try { StoreUIManager.Instance?.Notify("80天环游地球：只在跳过开场时可用"); } catch { }
                    return;
                }

                // ① 第 80 天
                try
                {
                    var station = StoreStation.Instance;
                    if (station != null) station.dayCounter = StartDay;
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：拨天数失败 " + e.Message); }

                var store = PlayerStore.Instance;
                if (store != null)
                {
                    // 1000 信用点
                    // ⚠ 2026-11-28：加减法（原版基准 600）—— 绝对值会抹掉知名恶棍提前发的钱。
                    try { store.playerCash += StartCash - StartingOptions.VanillaStartingCash; } catch { }
                    // ② 所有派系 +15 声望
                    try
                    {
                        if (store.storeReputations != null)
                        {
                            foreach (var rep in store.storeReputations)
                            {
                                if (rep == null || string.IsNullOrEmpty(rep.factionId)) continue;
                                try { rep.ModReputationRaw(FactionRepBonus); } catch { }
                            }
                        }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：加派系声望失败 " + e.Message); }
                }

                // ③ 接下来一周「重放前 80 天的剧情事件」：由 AroundTheWorld80Story 的
                //    CheckStoryLineX 压缩 patch 负责（第 80 + k 天跑第 k 个节点，每天一个）。
                DiagSwitch.Log(Plugin.LogTag + " 80天环游地球：开局第 " + StartDay + " 天、" + StartCash
                          + " 信用点、全派系 +" + FactionRepBonus + "（剧情线由压缩 patch 每天推进一步）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：开局结算失败 " + e.Message); }
        }
    }
}
