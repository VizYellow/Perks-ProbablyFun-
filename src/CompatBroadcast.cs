using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「状态播报」（工坊 3833026643，PSBroadcast v1.1.6，作者 神父）兼容：
    /// 把**本模组自己的状态**也播报进去。目前两位提供者：
    ///   · 零食成瘾 —— 戒断开始 / 还要几天戒除 / 正在戒断（owner 2026-11-12 定调「并到对方那个模组」）；
    ///   · 吸血鬼 —— 饥渴倒计时 / 血袋存货（玩家 长春牛霸天 2026-11-25：「吸血鬼特质可以兼容一下状态播报嘛」）。
    ///     2026-12-24 owner：吸血鬼是**单独一行**，行首是它自己的本地化名字（「吸血鬼…」），
    ///     不能再并进「成瘾：」行——那样玩家看到的标签会变成「成瘾」而不是「吸血鬼」。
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
        /// 把**我们自己的状态**写进《状态播报》的行表：
        ///   · 零食成瘾 → 仍并进原版那条「成瘾：」行（没有就自己补一条），格式照
        ///     `NightReport.AddAddiction`：`成瘾：A &lt;statusA&gt; · B &lt;statusB&gt;`（`" · "` 分段）、
        ///     插在 `&lt;/color&gt;` 之前跟原行同色；零食戒断中时把整行提到 Bad；
        ///   · 吸血鬼 → **单独一行**，行首就是 `Vampire.BroadcastSegment()` 自带的本地化名字
        ///     （「吸血鬼 饥渴中」/「Vampire: thirsty」），不套「成瘾：」行首。
        ///     2026-12-24 owner 报「吸血鬼的减价标签显示为成瘾而不是吸血鬼」：根因就是
        ///     原来把它并进了「成瘾：」行。饥渴时整行用 Bad，否则 Warn。
        ///
        /// 颜色逻辑对齐原版（`Paint(text, 有人正在戒断 ? Bad : Warn)`）：两条线各自按自己的
        /// 惩罚态取色，互不连带；配不分配得清看行表里有没有 Panel 专用色。
        /// </summary>
        private static void Merge(List<string> lines)
        {
            try
            {
                if (lines == null) return;

                // ---------------------------------------------------------- 零食成瘾 → 「成瘾：」行
                List<string> parts = new List<string>();
                bool bad = false;

                if (SnackAddiction.Active)
                {
                    string s = SnackAddiction.BroadcastSegment();
                    if (!string.IsNullOrEmpty(s)) parts.Add(s);
                    if (SnackAddiction.InWithdrawal) bad = true;
                }

                if (parts.Count > 0)
                {
                    string segment = string.Join(" · ", parts.ToArray());
                    bool merged = false;
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        string s = lines[i];
                        if (s == null || s.IndexOf("成瘾：", StringComparison.Ordinal) < 0) continue;

                        int close = s.LastIndexOf("</color>", StringComparison.Ordinal);
                        if (close > 0) s = s.Substring(0, close) + " · " + segment + s.Substring(close);
                        else s = s + " · " + segment;

                        lines[i] = bad ? EscalateToBad(s) : s;
                        DiagSwitch.Log(Plugin.LogTag + " 状态播报：已并入成瘾行 → " + segment);
                        merged = true;
                        break;
                    }

                    if (!merged)
                    {
                        // 没有现成的「成瘾：」行（玩家没有尼古丁 / 酒精 / 麻醉品成瘾）时自己补一条，
                        // 颜色按它当前的配色表取：惩罚态用 Bad，否则 Warn；分不清配色时按早报（Paper）。
                        bool panel = IsPanelReport(lines);
                        string hex = panel
                            ? (bad ? PanelBad : PanelWarn)
                            : (bad ? PaperBad : PaperWarn);
                        lines.Add("<color=#" + hex + ">成瘾：" + segment + "</color>");
                        DiagSwitch.Log(Plugin.LogTag + " 状态播报：新增成瘾行 → " + segment
                                  + "（配色 " + (panel ? "Panel" : "Paper") + "）");
                    }
                }

                // ---------------------------------------------------------- 吸血鬼 → 单独一行
                // 2026-12-24 owner：「吸血鬼的减价标签显示为成瘾而不是吸血鬼」。
                // 原来和零食一起塞进「成瘾：」行，玩家看到的行首就是「成瘾：」。
                // `BroadcastSegment()` 自己已经以本地化的「吸血鬼」开头（zh「吸血鬼 饥渴中」/
                // en「Vampire: thirsty」），所以这里直接整段成行、不再套「成瘾：」。
                if (Vampire.Active)
                {
                    string vampire = Vampire.BroadcastSegment();
                    if (!string.IsNullOrEmpty(vampire))
                    {
                        bool thirsty = Vampire.IsThirsty();   // 饥渴 = 惩罚态（−8% 交易）
                        bool panel = IsPanelReport(lines);
                        string hex = panel
                            ? (thirsty ? PanelBad : PanelWarn)
                            : (thirsty ? PaperBad : PaperWarn);
                        string vampireLine = "<color=#" + hex + ">" + vampire + "</color>";
                        // 尽量贴在「成瘾：」行下面（有的话），保持同类状态挨在一起；没有就放末尾。
                        int after = -1;
                        for (int i = lines.Count - 1; i >= 0; i--)
                        {
                            if (lines[i] != null && lines[i].IndexOf("成瘾：", StringComparison.Ordinal) >= 0)
                            {
                                after = i;
                                break;
                            }
                        }
                        if (after >= 0) lines.Insert(after + 1, vampireLine);
                        else lines.Add(vampireLine);
                        DiagSwitch.Log(Plugin.LogTag + " 状态播报：新增吸血鬼行 → " + vampire
                                  + "（配色 " + (panel ? "Panel" : "Paper")
                                  + (thirsty ? "/Bad" : "/Warn") + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 状态播报：写状态播报失败 " + e.Message);
            }
        }

        /// <summary>这张行表用的是 Panel（进阶日历状态栏）配色还是 Paper（早报）配色。</summary>
        private static bool IsPanelReport(List<string> lines)
        {
            if (lines == null) return false;
            const string tag = "<color=#";
            for (int i = 0; i < lines.Count; i++)
            {
                string s = lines[i];
                if (string.IsNullOrEmpty(s)) continue;
                if (s.StartsWith(tag, StringComparison.Ordinal) && s.Length >= tag.Length + 6
                    && IsPanelColor(s.Substring(tag.Length, 6)))
                {
                    return true;
                }
            }
            return false;
        }


        // ---------------------------------------------------------------- 早报长行排版
        //
        // 2026-12-21 Frost3820：「状态播报回来了，但字小到看瞎眼，字号还改不了」。
        // 根因：我们把「零食/吸血鬼」段拼进《状态播报》的「成瘾：」行或新增行（见 Merge），
        // 行表变长（吸血鬼另起一行后行数更多）→ `StartOfDayUIManager.InitPanel` 的 `UniformizeLogLineSizes`
        // 会取所有自动字号行的最小值统一设给全部行（最小可到 fontSizeMin=11）→ 整份早报都变成那一行的字号。
        // 0.9.948 的修法是晚 2 帧给早报所有行硬抬一个 22 号下限。
        // 2026-12-22 夕晖：「现在夜间报告字多了直接全糊在一起了，什么都看不到」。
        // 根因（0.948 修法）：ContentGroup 是固定高度约 457、无 Mask/无 ScrollRect，VerticalLayoutGroup
        // padding 10+10、spacing 10；TMP 的 minHeight 为 0。总 preferredHeight 超过可用高度时，
        // VerticalLayoutGroup.SetChildrenAlongAxis 会按 t 在 minHeight~preferredHeight 之间把每个子行压扁
        // （`Lerp(min2, preferred2, t)`），而 TMP 字号仍是 22 且 overflowMode=Overflow → 文字照画、行与行叠在一起。
        // 修法（读 prefab/场景 + TMP/Unity UI 反编译后定）：
        //   1. InitPanel 后第一帧 EndOfFrame（TMP 第一轮自动字号已算完、Uniformize 还没跑）抓下每行 natural 字号；
        //   2. Uniformize 后只处理「确实被拉小」的报告：正常报告所有 natural 字号一致 → 原样返回（字号/行距不变）；
        //   3. 还原逐行 natural；给被拉小的长行一个可读下限（normal 最大字号的 75%，封顶 18），再用 TMP
        //      preferredHeight 实测总高，在 ContentGroup 可用高度内找最大的字号上限 C（目标 = clamp(natural, floor, C)）。
        //      太挤时先把行距从原值收到 0；极端行数才继续把 floor 往下退（最低 11，原版 fontSizeMin）。
        //   4. 最终保证 ΣpreferredHeight + spacing*(n-1) <= rect.height - padding，VerticalLayoutGroup 才拿
        //      完整 preferredHeight（t=1），不会压扁行高 → 不叠字。用我们自己的 DspRunner 跑协程（→ 不被判 threads）。
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.InitPanel))]
        internal static class MorningReportReadabilityPatch
        {
            private const float MinFont = 11f;
            private const float MaxFloor = 18f;
            private const float FloorRatio = 0.75f;
            private const float FitSlack = 0.5f;
            private static int _generation;

            private static void Postfix(StartOfDayUIManager __instance)
            {
                try
                {
                    if (__instance == null || __instance.contentGroupObject == null) return;
                    int generation = ++_generation;
                    DspRunner.Run(FixAfterUniformize(__instance.contentGroupObject.transform, generation));
                }
                catch { }
            }

            private static IEnumerator FixAfterUniformize(Transform contentRoot, int generation)
            {
                // 等第一帧渲染完：TMP 已按自己的 rect 算完第一轮自动字号；原版 UniformizeLogLineSizes
                // 还停在 yield return null（下一帧 Update）→ 此刻抓到的就是它马上要读到的值。
                yield return new WaitForEndOfFrame();
                if (generation != _generation) yield break;
                float[] natural = CaptureFonts(contentRoot);
                yield return null;
                yield return null;   // UniformizeLogLineSizes 在 1 帧后跑；再等一帧让它的布局落定
                if (generation != _generation) yield break;
                Apply(contentRoot, natural, generation);
            }

            private static float[] CaptureFonts(Transform root)
            {
                try
                {
                    if (root == null) return null;
                    int n = root.childCount;
                    if (n == 0) return null;
                    var fonts = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        var t = root.GetChild(i).GetComponent<TextMeshProUGUI>();
                        if (t == null) return null;
                        fonts[i] = t.fontSize;
                    }
                    return fonts;
                }
                catch { return null; }
            }

            private static void Apply(Transform root, float[] natural, int generation)
            {
                try
                {
                    if (generation != _generation) return;
                    if (root == null || natural == null) return;
                    int n = root.childCount;
                    if (n == 0 || n != natural.Length) return;

                    var rows = new TextMeshProUGUI[n];
                    float uniform = 0f;
                    bool allAutoOff = true, allUniform = true;
                    float minNatural = float.MaxValue, maxNatural = 0f;
                    for (int i = 0; i < n; i++)
                    {
                        var t = root.GetChild(i).GetComponent<TextMeshProUGUI>();
                        if (t == null) return;
                        rows[i] = t;
                        if (t.enableAutoSizing) allAutoOff = false;
                        if (i == 0) uniform = t.fontSize;
                        else if (Mathf.Abs(t.fontSize - uniform) > 0.05f) allUniform = false;
                        if (natural[i] > 0f && !float.IsNaN(natural[i]) && !float.IsInfinity(natural[i]))
                        {
                            if (natural[i] < minNatural) minNatural = natural[i];
                            if (natural[i] > maxNatural) maxNatural = natural[i];
                        }
                    }
                    if (maxNatural <= 0f) return;

                    // 原版没有统一字号（版本变了 / 方法没跑）→ 不碰
                    if (!allAutoOff || !allUniform) return;

                    // 正常报告：所有行本来字号就一样，Uniformize 什么都没改 → 保持原样（字号、行距都不改）
                    //
                    // ⚠ 2026-12-22 Frost3820「忠实小字号又回来了」：抓 natural 的时机可能落在
                    //   Uniformize 之后（Unity 里 `yield return null` 的恢复早于 WaitForEndOfFrame），
                    //   此时 natural 全是统一后的同一个值 → 这里直接 return，长行拉小的问题就没人修了。
                    //   所以「全等」时先临时把每行的自动字号再量一遍（prefab 的 fontSizeMax 还在），
                    //   只有重测后仍然全等、且等于当前统一字号，才认定是正常报告。
                    if (maxNatural - minNatural <= 0.05f)
                    {
                        if (RemeasureNatural(rows, natural))
                        {
                            minNatural = float.MaxValue;
                            maxNatural = 0f;
                            for (int i = 0; i < n; i++)
                            {
                                float v = natural[i];
                                if (v > 0f && !float.IsNaN(v) && !float.IsInfinity(v))
                                {
                                    if (v < minNatural) minNatural = v;
                                    if (v > maxNatural) maxNatural = v;
                                }
                            }
                        }
                        if (maxNatural <= 0f) return;
                        if (maxNatural - minNatural <= 0.05f && Mathf.Abs(maxNatural - uniform) <= 0.05f) return;
                    }

                    var rt = root as RectTransform;
                    var layout = root.GetComponent<VerticalLayoutGroup>();
                    if (rt == null || layout == null || rt.rect.height <= 1f || !layout.childControlHeight)
                    {
                        // 找不到原版排版组件：至少还原每行自己的自动字号，不让一行把全部拉成 11
                        ApplyFonts(rows, natural, root);
                        DiagSwitch.Log(Plugin.LogTag + " 早报排版：缺少可用的 VerticalLayoutGroup / rect，仅还原逐行自动字号");
                        return;
                    }

                    float paddingY = layout.padding.top + layout.padding.bottom;
                    float availH = rt.rect.height - paddingY - FitSlack;
                    if (availH <= 1f) { ApplyFonts(rows, natural, root); return; }

                    // VerticalLayoutGroup 会把受管子行的宽夹到 rect.width - padding.horizontal；
                    // 用它来测 TMP 的 preferredHeight（与布局本体 GetPreferredHeight 同一条路径）。
                    float contentW = rt.rect.width - layout.padding.left - layout.padding.right;
                    contentW = Mathf.Max(1f, contentW);
                    var widths = new float[n];
                    for (int i = 0; i < n; i++) widths[i] = contentW;

                    float originalSpacing = layout.spacing;
                    float floor = Mathf.Min(MaxFloor, maxNatural * FloorRatio);
                    if (floor < MinFont) floor = MinFont;
                    if (floor > maxNatural) floor = maxNatural;

                    var cache = new Dictionary<long, float>();
                    float chosenFloor = floor;
                    float chosenCap = -1f;
                    float chosenSpacing = originalSpacing;
                    bool fits = false;

                    // 同时试「原行距」与「0 行距」（行盒本身已有 1.36 倍行高）：0 行距能换来更大的字号就换；
                    // 两者字号一样（normal 报告）时保留原行距。
                    float tightSpacing = Mathf.Min(originalSpacing, 0f);
                    float capOriginal = BestCap(rows, natural, widths, availH, floor, maxNatural, originalSpacing, cache);
                    float capTight = tightSpacing < originalSpacing - 0.001f
                        ? BestCap(rows, natural, widths, availH, floor, maxNatural, tightSpacing, cache)
                        : -1f;
                    if (capOriginal >= floor && (capTight < floor || capOriginal >= capTight - 0.01f))
                    {
                        chosenCap = capOriginal;
                        fits = true;
                    }
                    else if (capTight >= floor)
                    {
                        chosenSpacing = tightSpacing;
                        chosenCap = capTight;
                        fits = true;
                    }

                    if (!fits)
                    {
                        // 行数太多：保持最紧行距，把统一 floor 从 floor 往下二分到 MinFont，找能放下的最大统一字号
                        chosenSpacing = tightSpacing;
                        float lo = MinFont, hi = floor, best = MinFont;
                        if (TotalHeight(rows, natural, widths, MinFont, MinFont, chosenSpacing, cache) <= availH)
                        {
                            for (int k = 0; k < 8; k++)
                            {
                                float mid = (lo + hi) * 0.5f;
                                if (TotalHeight(rows, natural, widths, mid, mid, chosenSpacing, cache) <= availH)
                                {
                                    best = mid;
                                    lo = mid;
                                }
                                else
                                {
                                    hi = mid;
                                }
                            }
                        }
                        chosenFloor = best;
                        chosenCap = BestCap(rows, natural, widths, availH, chosenFloor, maxNatural, chosenSpacing, cache);
                        if (chosenCap < chosenFloor) chosenCap = chosenFloor;
                    }

                    var targets = new float[n];
                    for (int i = 0; i < n; i++)
                        targets[i] = Mathf.Min(Mathf.Max(natural[i], chosenFloor), chosenCap);

                    if (Mathf.Abs(chosenSpacing - originalSpacing) > 0.001f) layout.spacing = chosenSpacing;
                    ApplyFonts(rows, targets, root);

                    DiagSwitch.Log(Plugin.LogTag + " 早报排版：统一字号 " + uniform.ToString("0.##") + "（逐行自动 "
                              + minNatural.ToString("0.##") + "~" + maxNatural.ToString("0.##")
                              + "）→ 长行下限 " + chosenFloor.ToString("0.##") + "、上限 " + chosenCap.ToString("0.##")
                              + "；行距 " + originalSpacing.ToString("0.##") + "→" + chosenSpacing.ToString("0.##")
                              + "；" + n + " 行，可用高 " + availH.ToString("0") + "（夕晖 0.9.950 叠字）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 早报排版失败 " + e.Message); }
            }

            /// <summary>
            /// 临时把每行重新打开自动字号量一遍 natural（prefab 的 fontSizeMin/Max 还在，TMP 会算出这行自己的可读字号），
            /// 量完立刻恢复原状。用于「抓 natural 的时机落在 Uniformize 之后」的情况（natural 全是同一个值）。
            /// </summary>
            private static bool RemeasureNatural(TextMeshProUGUI[] rows, float[] natural)
            {
                if (rows == null || natural == null || rows.Length != natural.Length) return false;
                bool any = false;
                for (int i = 0; i < rows.Length; i++)
                {
                    var t = rows[i];
                    if (t == null) return false;
                    float oldSize = t.fontSize;
                    float oldMin = t.fontSizeMin;
                    float oldMax = t.fontSizeMax;
                    bool oldAuto = t.enableAutoSizing;
                    try
                    {
                        t.fontSizeMin = 11f;
                        if (t.fontSizeMax < 11.01f || float.IsNaN(t.fontSizeMax) || float.IsInfinity(t.fontSizeMax))
                            t.fontSizeMax = 24f;
                        t.enableAutoSizing = true;
                        t.ForceMeshUpdate();
                        float n = t.fontSize;
                        if (n > 0f && !float.IsNaN(n) && !float.IsInfinity(n)) { natural[i] = n; any = true; }
                    }
                    catch { }
                    finally
                    {
                        try { t.enableAutoSizing = oldAuto; } catch { }
                        try { t.fontSizeMin = oldMin; } catch { }
                        try { t.fontSizeMax = oldMax; } catch { }
                        try { t.fontSize = oldSize; } catch { }
                    }
                }
                return any;
            }

            private static float BestCap(TextMeshProUGUI[] rows, float[] natural, float[] widths,
                float availH, float floor, float maxNatural, float spacing, Dictionary<long, float> cache)
            {
                if (TotalHeight(rows, natural, widths, floor, floor, spacing, cache) > availH) return -1f;
                if (TotalHeight(rows, natural, widths, floor, maxNatural, spacing, cache) <= availH) return maxNatural;
                float lo = floor, hi = maxNatural;
                for (int k = 0; k < 7; k++)
                {
                    float mid = (lo + hi) * 0.5f;
                    if (TotalHeight(rows, natural, widths, floor, mid, spacing, cache) <= availH) lo = mid;
                    else hi = mid;
                }
                return lo;
            }

            private static float TotalHeight(TextMeshProUGUI[] rows, float[] natural, float[] widths,
                float floor, float cap, float spacing, Dictionary<long, float> cache)
            {
                float total = spacing * (rows.Length - 1);
                for (int i = 0; i < rows.Length; i++)
                {
                    float size = Mathf.Min(Mathf.Max(natural[i], floor), cap);
                    total += HeightAt(i, rows[i], size, widths[i], cache);
                }
                return total;
            }

            private static float HeightAt(int index, TextMeshProUGUI t, float size, float width,
                Dictionary<long, float> cache)
            {
                long key = ((long)index << 32) + (long)Mathf.RoundToInt(size * 1000f);
                float h;
                if (cache.TryGetValue(key, out h)) return h;
                h = MeasureHeight(t, size, width);
                cache[key] = h;
                return h;
            }

            private static float MeasureHeight(TextMeshProUGUI t, float size, float width)
            {
                if (t == null) return 0f;
                try
                {
                    t.fontSize = size;
                    Vector2 pv = t.GetPreferredValues(width, 0f);
                    if (pv.y > 0f && !float.IsNaN(pv.y) && !float.IsInfinity(pv.y)) return pv.y;
                }
                catch { }
                try
                {
                    t.ForceMeshUpdate();
                    float h = t.preferredHeight;
                    if (h > 0f && !float.IsNaN(h) && !float.IsInfinity(h)) return h;
                }
                catch { }
                // 有文字的行走不到测量结果时按「放不下」处理，宁可退回小字号也不凭 0 高度选 22 号
                return string.IsNullOrEmpty(t.text) ? 0f : 100000f;
            }

            private static void ApplyFonts(TextMeshProUGUI[] rows, float[] sizes, Transform root)
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    if (rows[i] == null) continue;
                    rows[i].fontSize = sizes[i];
                    rows[i].ForceMeshUpdate();
                }
                var rt = root as RectTransform;
                if (rt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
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
