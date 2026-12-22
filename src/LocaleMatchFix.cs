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

        /// <summary>拆语言码用的分隔符。提成静态字段：原来每次 `Candidates()` 都 `new[] { '-', '_' }`。</summary>
        private static readonly char[] LcSeparators = { '-', '_' };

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

            int cut = code.IndexOfAny(LcSeparators);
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
            //
            // ⚠ 2026-12-22 分配优化（owner 要求「热路径别再分配」）：
            //   · 缓存键从 `modId + "\n" + key`（每次一个拼接串）改成值类型组合键 `TextKey`
            //     —— 一次调用 0 个新字符串，也不再留一份拼接副本在字典里；
            //   · 命中/负缓存合并成**同一个字典**（值 null = 上次没查到），命中路径从
            //     「TryGetValue + Contains」两次查找降到**一次字典读**；
            //   · 候选表名（`Candidates` 的展开结果）和归一化后的 code：只在**换语言时算一次**；
            //     每张表的归一化表名按表名惰性缓存（同一张表一辈子只算一次，换语言时跟着清空）；
            //   · mod 查找用手写循环替掉 `List.Find(闭包)`，不再每次分配一个闭包 + 一个委托。
            //   实际分配：命中路径 1 次 → 0 次（拼接串）；同语言下重复「查过但没有」40+ 次 → 0 次；
            //   换语言后**第一次**走到二/三档兜底的那次未命中，仍要付一遍表名归一化（~12 张表 × 3 个
            //   临时串），之后为 0 —— 这跟改前是一样的代价，只是从「每次」变成「每次换语言一次」。
            private const int MaxEntries = 2000;

            /// <summary>
            /// 缓存键：`(modId, key)` 的组合，值类型 + `IEquatable` ⇒ 进字典不装箱、不拼串。
            /// `Dictionary&lt;TextKey,string&gt;` 走泛型比较器（不装箱），语义与原来按 Ordinal 比字符串一致。
            /// </summary>
            internal readonly struct TextKey : IEquatable<TextKey>
            {
                internal readonly string ModId;
                internal readonly string Key;

                internal TextKey(string modId, string key)
                {
                    ModId = modId;
                    Key = key;
                }

                public bool Equals(TextKey other)
                {
                    return string.Equals(ModId, other.ModId, StringComparison.Ordinal)
                        && string.Equals(Key, other.Key, StringComparison.Ordinal);
                }

                public override bool Equals(object obj)
                {
                    return obj is TextKey other && Equals(other);
                }

                public override int GetHashCode()
                {
                    unchecked
                    {
                        int h = ModId == null ? 0 : ModId.GetHashCode();
                        return (h * 397) ^ (Key == null ? 0 : Key.GetHashCode());
                    }
                }
            }

            private static readonly Dictionary<TextKey, string> _cache = new Dictionary<TextKey, string>(512);

            /// <summary>表名 → 归一化（小写、去 - 和 _）结果。只在换语言时清空，容量另有硬上限。</summary>
            private static readonly Dictionary<string, string> _nameNorm = new Dictionary<string, string>(24);

            private static string _cacheLocale;

            /// <summary>本语言下 `Candidates(code)` 的展开结果（换语言时重算一次）。</summary>
            private static string[] _candidates = Array.Empty<string>();

            /// <summary>本语言下归一化后的 code（换语言时重算一次）。</summary>
            private static string _codeNorm = "";

            private static bool Prefix(string modId, string key, object[] args, ref string __result)
            {
                try
                {
                    if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(key)) return true;

                    string code = CurrentLocaleCode();
                    // 换语言 ⇒ 整套缓存作废（locale 变化是极低频事件）。
                    // 候选表名、归一化 code、表名归一化结果都跟着一起重建。
                    if (!string.Equals(code, _cacheLocale, StringComparison.Ordinal)) ResetFor(code);

                    // 只有「无参」才能安全缓存（带 args 要 string.Format，结果随参数变）
                    bool cacheable = args == null || args.Length == 0;
                    TextKey cacheKey = default;
                    if (cacheable)
                    {
                        cacheKey = new TextKey(modId, key);
                        // 一次字典读拿到两种结论：值非 null = 命中；值 null = 负缓存（上次就没查到）。
                        if (_cache.TryGetValue(cacheKey, out var cached))
                        {
                            if (cached == null) return true;   // 上次没查到，交给原版（它也会回落到英文）
                            __result = cached;
                            return false;
                        }
                    }

                    // 手写循环替掉 `ModLoader.Mods.Find(闭包)`：语义相同（取第一个匹配项），但没有闭包/委托分配。
                    LoadedMod mod = null;
                    var mods = ModLoader.Mods;
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var m = mods[i];
                        if (m != null && m.Manifest != null
                            && string.Equals(m.Manifest.ID, modId, StringComparison.Ordinal))
                        {
                            mod = m;
                            break;
                        }
                    }
                    if (mod == null || mod.Localization == null || mod.Localization.Count == 0) return true;

                    if (!_logged)
                    {
                        _logged = true;
                        var tables = string.Join(",", mod.Localization.Keys);
                        DiagSwitch.Log(Plugin.LogTag + " 本地化诊断：游戏 locale code='" + code
                                  + "'，本模组表=" + tables
                                  + "，精确命中=" + (mod.Localization.ContainsKey(code) ? "是" : "否"));
                    }

                    // 候选表名只跟 locale 有关 ⇒ 换语言时算一次，这里直接遍历数组（0 分配，连迭代器都不用）。
                    var candidates = _candidates;
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        if (!mod.Localization.TryGetValue(candidates[i], out var table) || table == null) continue;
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
                    //
                    // 归一化结果按「表名」缓存（`_nameNorm`，换语言时清空、有硬上限）：
                    // 原来每次调用要对 12 张表各做 2~3 个临时串，现在是字典读。
                    {
                        string codeNorm = _codeNorm;
                        if (codeNorm.Length > 0)
                        {
                            foreach (var pair in mod.Localization)
                            {
                                var table = pair.Value;
                                if (table == null) continue;
                                var nameNorm = NameNorm(pair.Key);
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
                                var nameNorm = NameNorm(pair.Key);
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
                    // 记进负缓存（值 null）：这个 key 本次语言下**不必再走归一化遍历**，直接还回原版。
                    // （容量上限：key 空间是本模组的 csv 键，量级几百，2000 足够且不会无限涨。）
                    if (cacheable && _cache.Count < MaxEntries) _cache[cacheKey] = null;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 本地化宽松匹配失败（走原版）：" + e.Message);
                }
                return true;
            }

            /// <summary>
            /// 换语言：整套缓存作废 + 与 locale 相关的派生量重算一次。
            /// 只在 locale 变化时调用（极低频），所以这里允许分配。
            /// </summary>
            private static void ResetFor(string code)
            {
                _cache.Clear();
                _nameNorm.Clear();
                _cacheLocale = code;
                _codeNorm = Normalize(code);

                var list = new List<string>(8);
                foreach (var c in Candidates(code)) list.Add(c);
                _candidates = list.Count == 0 ? Array.Empty<string>() : list.ToArray();
            }

            /// <summary>归一化：小写 + 去掉 `-` 和 `_`（原来叫 `norm`，逻辑一字不差）。</summary>
            private static string Normalize(string s)
            {
                if (string.IsNullOrEmpty(s)) return "";
                return s.ToLowerInvariant().Replace("-", "").Replace("_", "");
            }

            /// <summary>表名归一化（带缓存）。只在换语言时清空，另有 512 条的硬上限防暴涨。</summary>
            private static string NameNorm(string tableName)
            {
                if (string.IsNullOrEmpty(tableName)) return "";
                if (_nameNorm.TryGetValue(tableName, out var cached)) return cached;
                string n = Normalize(tableName);
                if (_nameNorm.Count < 512) _nameNorm[tableName] = n;
                return n;
            }

            /// <summary>写入命中缓存（有上限；命中率极高，稀疏淘汰不影响正确性）。</summary>
            private static void CacheText(TextKey cacheKey, string text)
            {
                if (text == null) return;
                try
                {
                    if (_cache.Count >= MaxEntries) _cache.Clear();   // 极简淘汰：满了整体清空（重算一次而已）
                    _cache[cacheKey] = text;
                }
                catch { }
            }
        }
    }
}
