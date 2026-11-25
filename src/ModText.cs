using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// mod 自己的本地化取值。游戏的 `LocHelper` 走 Unity Localization，
    /// 不会读 mod 的 `Localization/*.csv` —— 所以 mod 文案一律走 `ModHelper.GetLocalized`。
    ///
    /// **取值路径只有一条**（owner 2026-11-25 确认的简化版）：
    ///   `Txt.Get(key)` → `ModHelper.GetLocalized(Plugin.ModId, key)`
    ///   → 外层由 `LocaleMatchFix.GetLocalizedPatch`（挂在 `ModHelper.GetLocalized` 上的 Prefix）
    ///     做**宽松 locale 匹配**（精确 → 语言前缀 → 大小写 → 归一化前缀 → en 兜底）。
    ///   所以 `zh-Hant.csv` 在 locale code 为 `zh` / `zh-Hant` / `zh_TW` 时都能自然命中，
    ///   **不需要**我们在取值层再「自动切繁体」。
    ///
    /// 历史（2026-11-25 已撤销，别再改回来）：这里曾经有一整套「按**操作系统**语言自动切繁体表」的机制
    /// （`UseHant` / `InitHant` / `TryHant` / `IsTraditionalSystem` / 逐字查字模的 `GlyphSafe`）。
    /// 它的坑是：OS 繁中、但**游戏内语言选简体**的玩家也会被硬切到繁体；字模缺字回落还会出「繁简混排」。
    /// owner 拍板撤掉，只保留「看游戏 locale」这一条 —— 于是上述字段与方法（`_init` / `_useHant` /
    /// `_hant` / `_simp` / `_cache` / `_font` / `_glyphFallbacks` / `_loggedFontless` / `HantKey` /
    /// `ProbeKey`）与配套的 `System.Collections.Generic` / `System.Text` / `TMPro` 依赖已一并删除。
    /// </summary>
    public static class Txt
    {
        public static string Get(string key)
        {
            // ⚠ 取值只有这一条：`ModHelper.GetLocalized` + `LocaleMatchFix` 的宽松 locale 匹配。
            //   不要再往这里加「按系统语言 / 按 OS 语言切表」的逻辑（2026-11-25 已撤销，见类型注释）。
            try
            {
                var v = ModHelper.GetLocalized(Plugin.ModId, key);
                if (!string.IsNullOrEmpty(v) && v != key) return RenameFaction(key, v);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " localization lookup failed for '" + key + "': " + e.Message);
            }
            // 拿不到就退回 key 本身（游戏侧没有英文兜底表）
            return key;
        }

        /// <summary>
        /// owner 2026-11-23：选了美丽新世界之后，各出现「治安部」的地方要改成「仁爱部」
        /// （各语种用 1984 官方译本的译名）。这里管的是**我们自己的**文案（mod CSV），
        /// 具体词表在 `NewWorld.RenameFactionInText`，游戏本体文案也走同一张表。
        /// 「美丽新世界」自己那几条保留原文（描述写的就是「治安部更名为仁爱部」）。
        /// </summary>
        private static string RenameFaction(string key, string value)
        {
            if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(key)) return value;
            try
            {
                if (!NewWorld.ActiveCached) return value;   // 只读缓存，别碰 PlayerStore（见 NewWorld.ActiveCached 注释）
                if (key.StartsWith("dsp_new_world", StringComparison.Ordinal)) return value;
                return NewWorld.RenameFactionForText(value);
            }
            catch { return value; }
        }

        public static string Fmt(string key, params object[] args)
        {
            var s = Get(key);
            try { return string.Format(s, args); }
            catch { return s; }
        }
    }
}
