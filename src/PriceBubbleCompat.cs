using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 兼容：第三新东京市 × 飞升群星「高昂房价」× 更多特质：可能是进阶「地产泡沫」。
    ///
    /// 玩家「时因」2026-12-23 反馈：
    ///   「第三新东京可以和高昂房价一起，拉满开局房价 40w；但是加上地产泡沫就变成 21w 了，想玩开局 42w 房价」。
    ///
    /// 三方实现（均按 1.0.2.1 运行时反编译核实）：
    ///   · 原版 `PlayerStore.GetStoreBuyPrice(bool applyDownPayment)`（dump `PlayerStore.cs:4264`）
    ///       = `rules.propertyBasePrice + 第 50 天后的日增价`，上限 100000 的基础价由难度滑块给出。
    ///   · 飞升群星 `DspTraits.ExpensivePropertyPricePatch`（DspTraits.dll，`[HarmonyPostfix]` 默认优先级）：
    ///       `if (!applyDownPayment && 特质 dsp.traits.expensive_property 在身) __result += 100000;`
    ///   · 进阶 `PerkPlus.Batch17.StoreBuyPricePost`（PerkPlus.dll，`Hook.Post` 默认优先级）：
    ///       `if (地产泡沫 perk_plus_property_bubble 在身 && !applyDownPayment)
    ///            __result = Round(rules.propertyBasePrice × 1.06^day);`   ← **整值重写，把之前的加法全冲掉**
    ///   · 我们第三新东京市 `Tokyo3.StoreBuyPricePatch`（`Priority.Last`，最后跑）：`__result *= 2`。
    ///
    /// 结果：三者同在时，地产泡沫排在飞升群星的 +100000 之后跑，于是
    ///   `(100000 + 100000) × 2`  →  `(100000 × 1.06) × 2` = 212000（开局第 1 天 = 21.2w，正是玩家看到的 21w）。
    ///   期望：`(100000 + 100000) × 2 × 1.06` = 424000（42w）。
    ///
    /// 修法（不改别的 mod，只在我们最后跑的 Postfix 里、×2 之前做一次还原）：
    ///   当「地产泡沫 + 高昂房价」都在身，且 `__result` **正好等于**地产泡沫算出来的
    ///   `Round(base × 1.06^day)`（说明 +100000 确实被它冲掉了）时，把基数还原成
    ///   `(base + 100000) × 1.06^day`；否则（没被冲 / 已被别的补丁加回 / 无泡沫）原样不动。
    ///   `+100000` 也按泡沫口径跟着复利——玩家要的 42w 就是 `200000 × 2 × 1.06`。
    /// </summary>
    internal static class PriceBubbleCompat
    {
        private const string ExpensivePropertyId = "dsp.traits.expensive_property";   // 飞升群星
        private const string PropertyBubbleId = "perk_plus_property_bubble";          // 进阶（Increment/PerkPlus）
        private const int ExpensivePropertyBonus = 100000;                            // 飞升群星：房价 +10 万
        private const double BubbleDailyGrowth = 1.06;                                // 进阶：每天 6% 复利

        private static bool TraitActive(string id)
        {
            try { return ModHelper.IsStartingPerkActive(id); }
            catch { return false; }
        }

        /// <summary>
        /// 在 `Tokyo3.StoreBuyPricePatch`（Priority.Last、×2 之前）调用：
        /// 若地产泡沫把飞升群星的 +100000 冲掉了，就把含 +100000 的基数还原出来。
        /// 不满足条件时原样返回。
        /// </summary>
        internal static int RestoreBeforeDouble(int result)
        {
            try
            {
                if (!TraitActive(PropertyBubbleId) || !TraitActive(ExpensivePropertyId)) return result;
                var rules = Difficulty.Rules;
                if (rules == null) return result;
                int basePrice = rules.propertyBasePrice;
                if (basePrice <= 0) return result;

                int day = StoreStation.GetDayCounter();
                if (day < 0) day = 0;
                double factor = Math.Pow(BubbleDailyGrowth, day);

                int bubbleValue = RoundClamp(basePrice * factor);
                if (result != bubbleValue) return result;   // 没被泡沫重写（或已被别的补丁加回）→ 不动

                // 被冲掉了：还原成 (base + 100000) × 1.06^day
                int restored = RoundClamp((basePrice + (long)ExpensivePropertyBonus) * factor);
                DiagSwitch.Log(Plugin.LogTag + " 第三新东京市：兼容地产泡沫 × 高昂房价，房价基数 "
                               + result + " → " + restored + "（day=" + day + "），再由第三新东京市 ×2");
                return restored;
            }
            catch { return result; }
        }

        private static int RoundClamp(double v)
        {
            if (double.IsNaN(v) || v <= 0) return 0;
            if (v >= int.MaxValue) return int.MaxValue;
            return (int)Math.Round(v, MidpointRounding.AwayFromZero);
        }
    }
}