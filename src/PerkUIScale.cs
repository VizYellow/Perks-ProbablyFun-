using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质 / 选专精界面整体缩放（玩家 Jovan 2026-11-13：「原版的特性界面 UI 太小了」）。
    ///
    /// 界面是 prefab（`CustomUIManager.newGamePerksPrefab` / `newGameSpecializationPrefab`），
    /// 尺寸写死在 prefab 里，代码里没有布局参数 → 只能运行时对窗口 RectTransform 做**等比缩放**。
    /// 倍数由设置页决定（`ModOptions.UIScaleFactor`：开关 + 百分比 100~150%，默认 115%）。
    /// </summary>
    internal static class PerkUIScale
    {
        /// <summary>诊断日志每个窗口只打一次（原来每次打开界面都打，噪音大）。</summary>
        private static readonly System.Collections.Generic.HashSet<string> _logged = new System.Collections.Generic.HashSet<string>();

        /// <summary>
        /// 取窗口的**内容面板**（frame.panel，实测 1110×958）。
        /// ⚠ 不能用窗口根 `win.Rect`：根是铺满父矩形的 stretch 矩形（sizeDelta=(0,0)），
        /// 它的 rect.height 恒等于父矩形可用高，拿它算夹取会得出恒定 0.98（把所有人缩到 98%）。
        /// frame 取法照 PerkPresets.cs:63（NewGamePerksFrame / NewGameSpecializationFrame 都继承
        /// NewGamePanelFrame，`public RectTransform panel`，NewGamePanelFrame.cs:8）。
        /// </summary>
        private static RectTransform GetPanel(Type t)
        {
            try
            {
                var frame = ModReflect.GetStatic(t, "frame") as NewGamePanelFrame;
                if (frame != null && frame.panel != null) return frame.panel;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 按可用高度夹取缩放倍数（2026-11-29）。
        ///
        /// 背景：内容面板 1110×958，设计画布 1920×1080（ScaleWithScreenSize、matchWidthOrHeight=0
        /// 按宽度，CustomUIManager.cs:715-718）⇒ 可见高度单位 = 1920 × 屏高 / 屏宽；16:9 时 1080，
        /// 面板 958 只留上下各 61 单位余量 —— 放大到 115% 需要 1102 > 1080，底部按钮被顶出屏幕。
        /// 这里按「父矩形可用高 / 面板高」夹取；**下限取 1.0，不开到缩小**（超宽屏取舍留给后续单子）。
        /// 设置关闭（desired ≤ 1.001）时一律原样返回，什么都不改。
        /// </summary>
        private static float ClampToPanelHeight(RectTransform panel, float desired, string label)
        {
            if (desired <= 1.001f) return desired;      // 关闭放大 = 原版大小，绝不碰
            try
            {
                if (panel == null) return desired;
                var parent = panel.parent as RectTransform;
                if (parent == null) return desired;
                float availH = parent.rect.height;      // 父矩形可用高（画布单位）
                float baseH = panel.rect.height;        // 面板未缩放高（958）
                if (availH <= 1f || baseH <= 1f) return desired;

                float maxScale = (availH * 0.98f) / baseH;
                if (maxScale < 1f) maxScale = 1f;       // 下限 1.0：不缩小于原版
                if (maxScale > 3f) maxScale = 3f;

                if (desired > maxScale)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 界面放大：夹取到 " + Mathf.FloorToInt(maxScale * 100f) + "%"
                              + "（可用高 " + Mathf.RoundToInt(availH) + " / 需要 "
                              + Mathf.RoundToInt(baseH) + "×" + desired.ToString("0.00") + "="
                              + Mathf.RoundToInt(baseH * desired) + "，" + label + "）");
                    return maxScale;
                }
            }
            catch { }
            return desired;
        }

        private static void ScaleWindow(Type t, string label)
        {
            try
            {
                var win = ModReflect.GetStatic(t, "window") as CustomUIWindow;
                if (win == null || win.Rect == null) return;
                var rt = win.Rect;
                var panel = GetPanel(t);
                float desired = ModOptions.UIScaleFactor;

                // 关闭放大：什么都不做（不写 localScale、不清 anchoredPosition），保持原版大小
                if (desired <= 1.001f)
                {
                    if (_logged.Add(label + "@off"))
                        DiagSwitch.Log(Plugin.LogTag + " 界面放大：" + label + " 已关闭（保持原版大小）");
                    return;
                }

                float s = ClampToPanelHeight(panel, desired, label);
                if (_logged.Add(label + "@" + s.ToString("F2")))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 界面放大：" + label + " 原始 sizeDelta=" + rt.sizeDelta
                              + "，放大=" + (s > 1.001f) + "（" + s + " 倍，设置 " + desired + "）");
                }
                rt.localScale = new Vector3(s, s, 1f);
                // 缩放中心是 pivot；缩完把窗口拽回父矩形中心，免得只朝一个方向长、底边溢出。
                try { rt.anchoredPosition = Vector2.zero; } catch { }
                if (_logged.Add(label + "@geo@" + s.ToString("F2")))
                {
                    var corners = new Vector3[4];
                    rt.GetWorldCorners(corners);
                    DiagSwitch.Log(Plugin.LogTag + " 界面几何：" + label + " pivot=" + rt.pivot
                              + " scale=" + s.ToString("F2")
                              + " 面板=" + (panel != null ? Mathf.RoundToInt(panel.rect.width) + "x" + Mathf.RoundToInt(panel.rect.height) : "?")
                              + " 世界左下=(" + Mathf.RoundToInt(corners[0].x) + "," + Mathf.RoundToInt(corners[0].y)
                              + ") 世界右上=(" + Mathf.RoundToInt(corners[2].x) + "," + Mathf.RoundToInt(corners[2].y) + ")");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 界面放大失败（" + label + "）" + e.Message);
            }
        }

        /// <summary>设置页改了开关/百分比之后立刻重算一次（窗口还开着就当场生效）。</summary>
        internal static void Reapply()
        {
            try
            {
                float s = ModOptions.UIScaleFactor;
                foreach (var t in new[] { typeof(NewGamePerksUI), typeof(NewGameSpecializationUI) })
                {
                    var win = ModReflect.GetStatic(t, "window") as CustomUIWindow;
                    if (win == null || win.Rect == null) continue;
                    string label = t == typeof(NewGamePerksUI) ? "NewGamePerksUI" : "NewGameSpecializationUI";
                    // 关闭放大：窗口开着也要当场复位成原版大小（否则要重开窗口才生效，违背 Reapply 承诺）
                    if (s <= 1.001f)
                    {
                        win.Rect.localScale = Vector3.one;
                        try { win.Rect.anchoredPosition = Vector2.zero; } catch { }
                        continue;
                    }
                    float clamped = ClampToPanelHeight(GetPanel(t), s, label);
                    win.Rect.localScale = new Vector3(clamped, clamped, 1f);
                    try { win.Rect.anchoredPosition = Vector2.zero; } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 界面放大：已重新应用（" + s + " 倍）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 界面放大：重新应用失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class PerksOpenPatch
        {
            private static void Postfix() { ScaleWindow(typeof(NewGamePerksUI), "NewGamePerksUI"); }
        }

        [HarmonyPatch(typeof(NewGameSpecializationUI), nameof(NewGameSpecializationUI.Open))]
        internal static class SpecOpenPatch
        {
            private static void Postfix() { ScaleWindow(typeof(NewGameSpecializationUI), "NewGameSpecializationUI"); }
        }
    }
}
