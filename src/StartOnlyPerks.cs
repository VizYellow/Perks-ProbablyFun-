using System;
using System.Collections.Generic;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「开局一次性生效」黑名单 —— **只留真正做不成的几个**，其余全部放开。
    ///
    /// 历史：0.9.720 因为玩家反馈「夏威夷 / 雄星壮志抽到 300 元赃物、高炉、80 天环游世界不生效」，
    /// 一度把 24 个特质全禁了（见 owner 当天口径「不允许抽到这一类效果」）。
    /// 2026-11-24 玩家 Eagle-Six 提醒：「特质商店那个 mod 中间选的也能正常生效（给 150、给工具箱），
    /// 老大要不看看是咋实现的？毕竟有些特质中期拿到了也很爽（比如水管水培）」。
    ///
    /// 于是查了 PerkShop（`_dump\perkshop\PerkShop\NewGameReplay.cs`）的实现：
    ///   · 它把 `PlayerStore.startingPerks` **临时换成只含这一个特质的列表**，
    ///   · 然后按开局管线重放：`StartingPerkContent.HandleNewGamePerkBeforeItems` /
    ///     `NewGameData.HandleInitialItem` / `PlayerStore.HandleSkipIntro` /
    ///     `StartingPerkContent.HandleNewGamePerk` 这四步上**别的 mod 自己挂的补丁**，
    ///   · 再调用 `ModHook.OnNewGameStarted` 上**该 mod 自己的订阅者**（我们的是 `StartingOptions.OnNewGame`），
    ///   · 最后把列表换回去。
    /// 所以 perk shop 能给 150 信用点、给工具箱 —— 本质就是「把开局那套按单个特质重放一遍」。
    ///
    /// 我们其实**早就有等价物**：`StartingOptions.ApplySinglePerkStartEffect(perkId)` 覆盖了 30+ 个特质
    /// （冶炼、零元购、冷品店、蛇油、水管水培、灯牌、血袋、酒窖……），
    /// 雄星壮志（`StarCrossed.GrantRuntime`）和心灵重编程器（`MindReprogrammerCompat.PerkOnAdded`）
    /// 周中发放时都会调它。也就是说 0.9.720 那张 24 条的表**大部分是误伤**。
    ///
    /// 所以现在只保留「中期拿到真的做不成」的 4 个：
    ///   · `dsp_around_world_80`：效果是「从第 80 天开局」，周中拿到没法把时钟拨回去；
    ///   · `dsp_paid_training` ：初始槽位 +3 且开局背 648 信用点学前贷，槽位/债务是开局一次性算的；
    ///   · `dsp_cyberpsychosis`：初始槽位 +3 且**开局时被替换**成随机负面特质，周中替换语义不成立；
    ///   · `dsp_career_advice` ：初始槽位 -1，同上。
    /// 以后给这 4 个补上周中派发（槽位/债务都能运行时改），就可以把这张表清空。
    /// </summary>
    internal static class StartOnlyPerks
    {
        private static readonly HashSet<string> Ids = new HashSet<string>(StringComparer.Ordinal)
        {
            StartingOptions.PerkAroundWorld80,   // 从第 80 天开局 —— 周中无法回到第 80 天
            StartingOptions.PerkPaidTraining,    // 槽位 +3 + 648 学前贷（开局一次性结算）
            StartingOptions.PerkCyberpsychosis,  // 槽位 +3 且开局被替换成随机负面特质
            StartingOptions.PerkCareerAdvice,    // 槽位 -1（开局一次性结算）
            // 2026-12-07（玩家 Dino：「心智重编可以看到装修，这是个bug」）：
            //   装修的全部效果挂在 `StartNewGame` 的 Postfix 上（Trait34.cs:786 把 `startingDay` 改成 -6，
            //   `StoreStation.dayCounter` 跟着变负 ⇒ 第一周无顾客、房东不收租），而
            //   `ApplySinglePerkStartEffect` 里**没有**装修这一支 ⇒ 周中拿到它没有任何效果，
            //   玩家只会白占一个特质格。所以周中不允许抽到。
            //   （以后若能运行时补「第一周保护」+ `RENOVATION1` 解锁，再把它放出来。）
            StartingOptions.PerkRenovation,
            // 2026-12-07 审计（周中派发覆盖度检查）发现的两个「不该被周中抽到」：
            //   · 雄星壮志（dsp_star_crossed）本身就是**周中派发机制**（每周期弹三选一、发特质）。
            //     如果它自己被心灵重编程器 / 雄星壮志再抽到，就会在派发过程中再挂一套派发 ——
            //     自我嵌套，两个弹窗抢同一帧、周次计数还会互相覆盖。
            //   · 「星」际迷航（dsp_startrak）的效果是**开局随机生成一整套特质**、且与所有特质互斥
            //     （StartingOptions.cs:709 `foreach (var id in PerkIds) if (id != PerkStartrak)` 已明确排除自己）。
            //     周中拿到它既不会重掷那套随机特质，也只会白占一个格。
            StartingOptions.PerkStarCrossed,
            StartingOptions.PerkStartrak,
        };

        internal static bool Contains(string id)
        {
            return !string.IsNullOrEmpty(id) && Ids.Contains(id);
        }

        internal static string Describe(string id)
        {
            try
            {
                string k = id + "_name";
                string v = Txt.Get(k);
                if (!string.IsNullOrEmpty(v) && v != k) return v + "(" + id + ")";
            }
            catch { }
            return id;
        }

        internal static int Count => Ids.Count;
    }
}
