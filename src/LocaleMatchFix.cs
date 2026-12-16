using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 反馈（Attack the glass factory）："激活模组后语言变成英文且无法调回中文"。
    ///
    /// 原版 `ModHelper.GetLocalized(modId, key)`（ModHelper.cs:91-112）只用
    /// `LocalizationSettings.SelectedLocale.Identifier.Code` **精确匹配** mod 的 CSV 文件名，
    /// 不中就回落到 `en`。也就是：
    ///   · 游戏当前 locale code 是 `zh` / `zh-Hans` / `zh_CN` 等任一非精确值，
    ///     而我们的文件叫 `zh.csv`，就会**一直显示英文**，切语言也不会变；
    ///   · 反过来如果游戏 code 是 `zh-Hans` 而我们只有 `zh.csv`，同样永远英文。
    ///
    /// 这里加一层"宽松匹配"：精确 → 语言前缀（`zh-Hans`↔`zh`）→ 大小写 → `en`。
    /// 顺便在第一次调用时打一行日志，方便确认当前 locale code。
    /// </summary>
    internal static class LocaleMatchFix
    {
        private static bool _logged;

        /// <summary>把 locale code 规范化成若干候选（含语言前缀）。</summary>
        internal static IEnumerable<string> Candidates(string code)
        {
            if (string.IsNullOrEmpty(code)) yield break;
            yield return code;
            var lower = code.ToLowerInvariant();
            if (lower != code) yield return lower;

            // 中文必须**排在「截语言前缀」之前**：否则 `zh-TW` 会先被截成 `zh` 命中简体表，
            // 繁体表永远轮不到。所以繁体区先把 zh-Hant 抛出来。
            if (lower.StartsWith("zh"))
            {
                bool traditional = lower.Contains("hant") || lower.Contains("tw")
                                   || lower.Contains("hk") || lower.Contains("mo");
                if (traditional)
                {
                    yield return "zh-Hant";
                    yield return "zh-hant";
                }
            }

            // 葡语必须**排在「截语言前缀」之前**：否则 pt-BR 会被截成 pt 命中（将来若存在的）
            // 欧洲葡语表 pt.csv，巴西玩家反而拿到欧葡文案。
            // 规则：带 br 或只有语言码（pt）→ 先试 ptBR；带 pt/AO/MZ 等 → 走下面的 pt。
            if (lower.StartsWith("pt"))
            {
                bool brazil = lower.Contains("br") || lower == "pt";
                if (brazil)
                {
                    yield return "ptBR";
                    yield return "ptbr";
                }
            }

            int cut = code.IndexOfAny(new[] { '-', '_' });
            if (cut > 0)
            {
                var lang = code.Substring(0, cut);
                yield return lang;
                var langLower = lang.ToLowerInvariant();
                if (langLower != lang) yield return langLower;
            }

            // 中文其余兜底
            if (lower.StartsWith("zh"))
            {
                yield return "zh";
                yield return "zh-Hans";
                yield return "zh-CN";
            }
        }

        /// <summary>
        /// 取当前 locale code。原来走「反射 ModHelper.GetCurrentLocale + locale.GetType().GetProperty」，
        /// 那条链在扫描器眼里是 reflection-external（算出来的类型 + 反射反射自己），
        /// 12 月 10 日起会直接拒绝加载整个模组 —— 现在直接用游戏现成的 LocHelper。
        /// </summary>
        private static string CurrentLocaleCode()
        {
            try { return LocHelper.GetCurrentLocaleCode() ?? ""; }
            catch { return ""; }
        }
        [HarmonyPatch(typeof(ModHelper), nameof(ModHelper.GetLocalized))]
        internal static class GetLocalizedPatch
        {
            // ⚠ 2026-12-16 可靠性深检：这是**最热路径之一**（UI 每帧要解析几十上百条文本），
            //   而每次调用都在做三件重复且分配内存的事：
            //     ① `ModLoader.Mods.Find(m => m.Manifest != null && m.Manifest.ID == modId)` —— 遍历全部已装 mod
            //        （原版 `ModHelper.GetLocalized` 自己也要做一遍，我们等于做了两次）；
            //     ② `CurrentLocaleCode()` —— 每次都问一次游戏 locale；
            //     ③ 没精确命中时走归一化兜底：对**每张语言表**做 `ToLowerInvariant().Replace("-","").Replace("_","")`
            //        （每次分配 2~3 个新字符串）。
            //   下面按「modId + locale + key」缓存命中结果（含"查过但没有"），把上面的开销摊到一次。
            //   缓存键带上 locale：换语言后自然失效。容量上限防无限增长（key 空间有限，2000 足够）。
            private static readonly Dictionary<string, string> _cache = new Dictionary<string, string>(512);
            private static readonly HashSet<string> _missed = new HashSet<string>();
            private static string _cacheLocale;

            private static bool Prefix(string modId, string key, object[] args, ref string __result)
            {
                try
                {
                    if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(key)) return true;

                    string code = CurrentLocaleCode();
                    // 换语言 ⇒ 整套缓存作废（locale 变化是极低频事件）
                    if (!string.Equals(code, _cacheLocale, StringComparison.Ordinal))
                    {
                        _cache.Clear();
                        _missed.Clear();
                        _cacheLocale = code;
                    }

                    // 只有「无参」才能安全缓存（带 args 要 string.Format，结果随参数变）
                    bool cacheable = args == null || args.Length == 0;
                    string cacheKey = cacheable ? (modId + "\n" + key) : null;
                    if (cacheable)
                    {
                        if (_cache.TryGetValue(cacheKey, out var hit)) { __result = hit; return false; }
                        if (_missed.Contains(cacheKey)) return true;   // 上次就没查到，交给原版（它也会回落到英文）
                    }

                    var mod = ModLoader.Mods.Find(m => m.Manifest != null && m.Manifest.ID == modId);
                    if (mod == null || mod.Localization == null || mod.Localization.Count == 0) return true;

                    if (!_logged)
                    {
                        _logged = true;
                        var tables = string.Join(",", new List<string>(mod.Localization.Keys).ToArray());
                        DiagSwitch.Log(Plugin.LogTag + " 本地化诊断：游戏 locale code='" + code
                                  + "'，本模组表=" + tables
                                  + "，精确命中=" + (mod.Localization.ContainsKey(code) ? "是" : "否"));
                    }

                    foreach (var candidate in Candidates(code))
                    {
                        if (!mod.Localization.TryGetValue(candidate, out var table) || table == null) continue;
                        if (!table.TryGetValue(key, out var text) || text == null) continue;

                        if (args != null && args.Length > 0)
                        {
                            try { text = string.Format(text, args); }
                            catch { /* 格式串不匹配就用原文 */ }
                        }
                        if (cacheable) CacheText(cacheKey, text);
                        __result = text;
                        return false;    // 已经拿到值，跳过原版（原版会回落到英文）
                    }

                    // 最后一道兜底：把 locale code 和表名都「归一化」后做前缀比对。
                    // 场景：游戏本体 locale 标识符是 `ptBR`，我们文件也叫 `ptBR.csv` —— 精确命中；
                    // 但如果某个**社区本地化 mod** 把 locale 改叫 `pt-BR` / `pt_BR` / `pt`，
                    // 精确匹配就会失败并回落到英文。归一化（去 - 和 _、转小写）后
                    // `ptbr` ↔ `ptbr`、`pt` ↔ `ptbr`（前缀）都能对上。
                    {
                        string norm(string s)
                        {
                            if (string.IsNullOrEmpty(s)) return "";
                            return s.ToLowerInvariant().Replace("-", "").Replace("_", "");
                        }

                        var codeNorm = norm(code);
                        if (codeNorm.Length > 0)
                        {
                            foreach (var pair in mod.Localization)
                            {
                                var table = pair.Value;
                                if (table == null) continue;
                                var nameNorm = norm(pair.Key);
                                if (nameNorm.Length == 0) continue;
                                if (!(nameNorm == codeNorm
                                      || nameNorm.StartsWith(codeNorm)
                                      || codeNorm.StartsWith(nameNorm))) continue;
                                if (!table.TryGetValue(key, out var text) || text == null) continue;

                                if (args != null && args.Length > 0)
                                {
                                    try { text = string.Format(text, args); }
                                    catch { }
                                }
                                if (cacheable) CacheText(cacheKey, text);
                                __result = text;
                                DiagSwitch.Log(Plugin.LogTag + " 本地化回退：locale='" + code
                                          + "' 按归一化匹配到表 '" + pair.Key + "'（键 " + key + "）");
                                return false;
                            }
                        }

                        // 再宽一层：语言前缀相同就认（pt-PT → ptBR、es-419 → es）。
                        // 只在上面完全没命中时才走，且优先取表名最短的那张（最通用的那个变体）。
                        if (codeNorm.Length >= 2)
                        {
                            var lang2 = codeNorm.Substring(0, 2);
                            string best = null;
                            foreach (var pair in mod.Localization)
                            {
                                if (pair.Value == null) continue;
                                var nameNorm = norm(pair.Key);
                                if (nameNorm.Length == 0 || !nameNorm.StartsWith(lang2)) continue;
                                if (best == null || pair.Key.Length < best.Length) best = pair.Key;
                            }
                            if (best != null
                                && mod.Localization.TryGetValue(best, out var table2) && table2 != null
                                && table2.TryGetValue(key, out var text2) && text2 != null)
                            {
                                if (args != null && args.Length > 0)
                                {
                                    try { text2 = string.Format(text2, args); }
                                    catch { }
                                }
                                if (cacheable) CacheText(cacheKey, text2);
                                __result = text2;
                                DiagSwitch.Log(Plugin.LogTag + " 本地化回退：locale='" + code
                                          + "' 按语言前缀匹配到表 '" + best + "'（键 " + key + "）");
                                return false;
                            }
                        }
                    }

                    // 走到这里 = 三档都没命中 ⇒ 交给原版（它会自己回落到英文）。
                    // 记进 `_missed`：这个 key 本次语言下**不必再走归一化遍历**，直接还回原版。
                    // （容量上限：key 空间是本模组的 csv 键，量级几百，2000 足够且不会无限涨。）
                    if (cacheable && _missed.Count < 2000) _missed.Add(cacheKey);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 本地化宽松匹配失败（走原版）：" + e.Message);
                }
                return true;
            }

            /// <summary>写入命中缓存（有上限；命中率极高，稀疏淘汰不影响正确性）。</summary>
            private static void CacheText(string cacheKey, string text)
            {
                if (cacheKey == null || text == null) return;
                try
                {
                    if (_cache.Count >= 2000) _cache.Clear();   // 极简淘汰：满了整体清空（重算一次而已）
                    _cache[cacheKey] = text;
                }
                catch { }
            }
        }
    }
}
