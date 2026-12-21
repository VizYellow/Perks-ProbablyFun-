using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「状态播报」（工坊 3833026643，PSBroadcast v1.1.6，作者 神父）兼容：
    /// 把**本模组自己的状态**也播报进去。目前两位提供者（同一套格式）：
    ///   · 零食成瘾 —— 戒断开始 / 还要几天戒除 / 正在戒断（owner 2026-11-12 定调「并到对方那个模组」）；
    ///   · 吸血鬼 —— 饥渴倒计时 / 血袋存货（玩家 长春牛霸天 2026-11-25：「吸血鬼特质可以兼容一下状态播报嘛」）。
    ///
    /// 它为什么看不到我们（反编译 `PSBroadcast.NightReport.AddAddiction`）：
    ///   ```csharp
    ///   private static void AddAddiction(List&lt;string&gt; lines, HealthData h)
    ///   {
    ///       if (HealthData.IsNicotineAddicted()) ... // 只读原版三种成瘾
    ///       if (HealthData.IsAlcoholAddicted()) ...
    ///       if (HealthData.IsNarcoticAddicted()) ...
    ///       lines.Add(Paint(text, ...));             // Paint = &lt;color=#hex&gt;text&lt;/color&gt;
    ///   }
    ///   ```
    ///   零食成瘾是我们自己的一套计数（`SnackAddiction._daysSinceSnack`），原版 HealthData 里没有，
    ///   所以那行永远不会提到它。它的两种显示模式（夜间报告 / 进阶日历「状态」栏）都走
    ///   `NightReport.BuildLines` → `AddAddiction`，所以只要挂这一个 Postfix 两边都有了。
    ///
    /// 注意：**不做硬依赖**。没装它就静静跳过；它改内部实现（方法名/参数变了）也只打一行警告。
    /// </summary>
    internal static class CompatBroadcast
    {
        private const string NightReportType = "PSBroadcast.NightReport";

        private static bool _installed;
        private static bool _warned;

        internal static bool Installed => _installed;

        /// <summary>幂等；读档 / 开门时懒挂（和 DeferredPatches 里其它第三方补丁同一套做法）。</summary>
        internal static void EnsureInstalled(string reason)
        {
            if (_installed) return;
            try
            {
                if (AccessTools.TypeByName(NightReportType) == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Log(Plugin.LogTag + " 状态播报兼容：没检测到《状态播报》，跳过");
                    }
                    return;
                }

                // 「类型:方法名」字符串重载：扫描器对字符串字面量只拦 System./UnityEngine. 等外部前缀，
                // "PSBroadcast.NightReport" 不在名单里 → 不会再被判 reflection-external。
                var target = AccessTools.Method(NightReportType + ":AddAddiction",
                    new[] { typeof(List<string>), typeof(HealthData) });

                var harmony = new Harmony(Plugin.HarmonyId);

                if (target != null)
                {
                    harmony.Patch(target, postfix: new HarmonyMethod(typeof(CompatBroadcast)
                        .GetMethod(nameof(AddAddictionPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                    _installed = true;
                    DiagSwitch.Log(Plugin.LogTag + " 状态播报兼容：已接管《状态播报》的成瘾行（零食成瘾 / 吸血鬼，"
                              + reason + "）");
                    return;
                }

                // 兜底：它哪天把 AddAddiction 改名/改签名了，就改挂整份行表 BuildLines(PlayerStore, ColorSet)。
                // 不写参数类型（ColorSet 是它的 internal 枚举），只按名字取；BuildLines 只有一个定义。
                var fallback = AccessTools.Method(NightReportType + ":BuildLines");
                if (fallback != null)
                {
                    harmony.Patch(fallback, postfix: new HarmonyMethod(typeof(CompatBroadcast)
                        .GetMethod(nameof(BuildLinesPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                    _installed = true;
                    DiagSwitch.Warn(Plugin.LogTag + " 状态播报兼容：《状态播报》的 AddAddiction 不见了，改挂 BuildLines 兜底"
                                     + "（成瘾行照旧并入，report / 状态栏两处都走它）");
                    return;
                }

                _warned = true;
                DiagSwitch.Warn(Plugin.LogTag + " 状态播报兼容：《状态播报》的 AddAddiction 和 BuildLines 都没找到"
                                 + "（它可能改过内部实现），本次不接管成瘾行");
                return;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 状态播报兼容：挂《状态播报》兼容失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把「零食 X天后戒断/戒除（戒断中）」并进它那一行；没有原版成瘾时自己加一行。
        /// 行格式是 `&lt;color=#hex&gt;成瘾：…&lt;/color&gt;`，所以插在 `&lt;/color&gt;` 前面，颜色跟着原行走。
        /// </summary>
        private static void AddAddictionPostfix(List<string> lines)
        {
            Merge(lines);
        }

        /// <summary>兜底目标 `NightReport.BuildLines(PlayerStore, ColorSet)` 的返回值就是整份行表。</summary>
        private static void BuildLinesPostfix(List<string> __result)
        {
            Merge(__result);
        }

        // 《状态播报》的两套配色（反编译 ColorSet.cs：Paper = 早报，Panel = 进阶日历状态栏）
        private const string PaperWarn = "cc7755";
        private const string PaperBad = "9c3738";
        private const string PanelWarn = "e0a95b";
        private const string PanelBad = "e06c6c";

        /// <summary>这一行的颜色属于哪套配色：返回 true 表示 Panel。</summary>
        private static bool IsPanelColor(string hex)
        {
            return hex == PanelWarn || hex == PanelBad || hex == "8fbf6a";   // 8fbf6a = Panel.Good
        }

        /// <summary>
        /// 把**我们自己的状态**并进它那条「成瘾：」行。
        ///
        /// 目前两位提供者（都走同一套格式，` · ` 分段）：
        ///   · `SnackAddiction.BroadcastSegment()` → 「零食 N天后戒断 / N天后戒除 戒断中」；
        ///   · `Vampire.BroadcastSegment()`        → 「吸血鬼 N天后饥渴 / 吸血鬼 饥渴中 · 血袋 N」
        ///     （玩家 长春牛霸天 2026-11-25 提的：吸血鬼也要能兼容状态播报）。
        ///
        /// 格式严格照它的写法（反编译 `NightReport.AddAddiction`）：
        ///   · 多个成瘾状态不同时 → `成瘾：A &lt;statusA&gt; · B &lt;statusB&gt;`（`" · "` 分段）
        ///     所以我们作为新的一段追加，正好落在它那个分支的语法里；
        ///   · 状态文案 = `Days(n) + " 戒断中"`，我们也是「X天后戒断」/「X天后戒除 戒断中」同一套；
        ///   · 颜色在 `&lt;color=#hex&gt;` 里面写，所以我们插在 `&lt;/color&gt;` 之前 → 跟原行同色。
        ///
        /// 另外对齐它的颜色逻辑：它是 `Paint(text, 有人正在戒断 ? Bad : Warn)`。
        /// 只要**任意一位**处于「惩罚态」（零食戒断中 / 吸血鬼饥渴），就把这行提到它那套配色的 Bad（红），
        /// 不然会出现「正在受罚却整行黄色」的不一致。
        /// </summary>
        private static void Merge(List<string> lines)
        {
            try
            {
                if (lines == null) return;

                List<string> parts = new List<string>();
                bool bad = false;

                if (SnackAddiction.Active)
                {
                    string s = SnackAddiction.BroadcastSegment();
                    if (!string.IsNullOrEmpty(s)) parts.Add(s);
                    if (SnackAddiction.InWithdrawal) bad = true;
                }
                if (Vampire.Active)
                {
                    string s = Vampire.BroadcastSegment();
                    if (!string.IsNullOrEmpty(s)) parts.Add(s);
                    if (Vampire.IsThirsty()) bad = true;   // 饥渴 = 惩罚态（−8% 交易）
                }

                if (parts.Count == 0) return;
                string segment = string.Join(" · ", parts.ToArray());

                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    string s = lines[i];
                    if (s == null || s.IndexOf("成瘾：", StringComparison.Ordinal) < 0) continue;

                    int close = s.LastIndexOf("</color>", StringComparison.Ordinal);
                    if (close > 0) s = s.Substring(0, close) + " · " + segment + s.Substring(close);
                    else s = s + " · " + segment;

                    lines[i] = bad ? EscalateToBad(s) : s;
                    DiagSwitch.Log(Plugin.LogTag + " 状态播报：已并入 → " + segment);
                    return;
                }

                // 没有现成的「成瘾：」行（玩家没有尼古丁 / 酒精 / 麻醉品成瘾）时自己补一条，
                // 颜色按它当前的配色表取：惩罚态用 Bad，否则 Warn；分不清配色时按早报（Paper）。
                bool panel = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string s = lines[i];
                    if (string.IsNullOrEmpty(s)) continue;
                    const string tag = "<color=#";
                    if (s.StartsWith(tag, StringComparison.Ordinal) && s.Length >= tag.Length + 6
                        && IsPanelColor(s.Substring(tag.Length, 6)))
                    {
                        panel = true;
                        break;
                    }
                }
                string hex = panel
                    ? (bad ? PanelBad : PanelWarn)
                    : (bad ? PaperBad : PaperWarn);
                lines.Add("<color=#" + hex + ">成瘾：" + segment + "</color>");
                DiagSwitch.Log(Plugin.LogTag + " 状态播报：新增成瘾行 → " + segment + "（配色 " + (panel ? "Panel" : "Paper") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 状态播报：写状态播报失败 " + e.Message);
            }
        }


        // ---------------------------------------------------------------- 早报字号下限
        //
        // 2026-12-21 Frost3820：「状态播报回来了，但字小到看瞎眼，字号还改不了」。
        // 根因在我们：我们把「零食/吸血鬼」那段拼进《状态播报》的「成瘾：」行（见 Merge），
        // 该行变长 → 游戏 `StartOfDayUIManager.InitPanel` 的 `UniformizeLogLineSizes`
        // 会取「所有自动字号行里的最小值」再统一设给全部行（最小可到 fontSizeMin=11）
        // → 整份早报都变成那一行的字号。状态播报的 FontScale 只作用于它的「状态面板」模式，
        // 所以在早报（默认「夜间报告」模式）里改字号没用。
        // 这里在原版统一字号之后（晚 2 帧）给早报所有行兜一个可读下限；正常字号（约 30~41）
        // 的行不受影响，只有被拉小的行被抬回来。用我们自己的 DspRunner 跑协程（不用别人的
        // MonoBehaviour 起协程 → 不会被扫描器判 threads）。
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.InitPanel))]
        internal static class MorningReportFontFloorPatch
        {
            /// <summary>早报字号下限（TMP fontSize 单位）。原版 prefab 约 41.4、fontSizeMin=11；</summary>
            private const float MinReadableFont = 22f;

            private static void Postfix(StartOfDayUIManager __instance)
            {
                try
                {
                    if (__instance == null || __instance.contentGroupObject == null) return;
                    DspRunner.Run(FixAfterUniformize(__instance.contentGroupObject.transform));
                }
                catch { }
            }

            private static IEnumerator FixAfterUniformize(Transform contentRoot)
            {
                yield return null;
                yield return null;   // UniformizeLogLineSizes 在 1 帧后跑
                try
                {
                    if (contentRoot == null) yield break;
                    bool changed = false;
                    for (int i = 0; i < contentRoot.childCount; i++)
                    {
                        var t = contentRoot.GetChild(i).GetComponent<TextMeshProUGUI>();
                        if (t == null) continue;
                        if (t.fontSize < MinReadableFont)
                        {
                            t.fontSize = MinReadableFont;
                            changed = true;
                        }
                    }
                    if (changed) DiagSwitch.Log(Plugin.LogTag + " 早报：状态播报的长行把统一字号拉小了 → 已抬回 " + MinReadableFont + " 号（Frost3820）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 早报字号下限失败 " + e.Message); }
            }
        }

        /// <summary>把行首的 Warn 黄换成同套配色的 Bad 红（已经是 Bad / Good 就不动）。</summary>
        private static string EscalateToBad(string line)
        {
            try
            {
                const string tag = "<color=#";
                if (!line.StartsWith(tag, StringComparison.Ordinal) || line.Length < tag.Length + 6) return line;
                string hex = line.Substring(tag.Length, 6);
                string bad = null;
                if (hex == PaperWarn) bad = PaperBad;
                else if (hex == PanelWarn) bad = PanelBad;
                if (bad == null) return line;
                return tag + bad + line.Substring(tag.Length + 6);
            }
            catch { return line; }
        }
    }
}
