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
        /// 按可用高度夹取缩放倍数（2026-11-29）。
        ///
        /// 背景：原版窗口 1110×958，设计画布 1920×1080（ScaleWithScreenSize、matchWidthOrHeight=0
        /// 按宽度，CustomUIManager.cs:715-718）⇒ 可见高度单位 = 1920 × 屏高 / 屏宽；16:9 刚好 1080，
        /// 窗口只留上下各 61 单位余量。放大 115% 后需要 1102 单位 > 1080 ⇒ 底部跟随/返回按钮被顶出屏幕
        /// （玩家「看不到也点不到下面按钮」）。这里按「父矩形可用高 / 未缩放窗口高」夹取，夹了就打日志。
        /// </summary>
        private static float ClampToParentHeight(RectTransform rt, float desired, string label)
        {
            try
            {
                var parent = rt != null ? rt.parent as RectTransform : null;
                if (parent == null) return desired;
                float availH = parent.rect.height;       // 父矩形可用高（画布单位）
                float baseH = rt.rect.height;            // 未缩放窗口高（缩放前读）
                if (availH <= 1f || baseH <= 1f) return desired;

                // 预留 2% 边距，避免贴边
                float maxScale = (availH * 0.98f) / baseH;
                if (maxScale <= 0.5f) maxScale = 0.5f;
                if (maxScale > 3f) maxScale = 3f;

                if (desired > maxScale)
                {
                    Debug.Log(Plugin.LogTag + " 界面放大：夹取到 " + Mathf.FloorToInt(maxScale * 100f) + "%"
                              + "（可用高 " + Mathf.RoundToInt(availH) + " / 需要 " + Mathf.RoundToInt(baseH * desired) + "，"
                              + label + "）");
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
                float desired = ModOptions.UIScaleFactor;
                float s = ClampToParentHeight(rt, desired, label);
                // 诊断：只报第一次（原始 sizeDelta 恒为 (0,0)，要看真实尺寸用 RectInfo 那套世界坐标）
                if (_logged.Add(label + "@" + s.ToString("F2")))
                {
                    Debug.Log(Plugin.LogTag + " 界面放大：" + label + " 原始 sizeDelta=" + rt.sizeDelta
                              + "，放大=" + (s > 1.001f) + "（" + s + " 倍，设置 " + desired + "）");
                }
                rt.localScale = new Vector3(s, s, 1f);
                // 缩放中心是 pivot；缩完把窗口拽回父矩形中心（anchoredPosition = 0），
                // 免得只朝一个方向长、底边溢出。centered 之后再打一次几何日志，作为"撑出去"的证据。
                try { rt.anchoredPosition = Vector2.zero; } catch { }
                if (_logged.Add(label + "@geo@" + s.ToString("F2")))
                {
                    var corners = new Vector3[4];
                    rt.GetWorldCorners(corners);
                    Debug.Log(Plugin.LogTag + " 界面几何：" + label + " pivot=" + rt.pivot
                              + " scale=" + s.ToString("F2")
                              + " rect=" + Mathf.RoundToInt(rt.rect.width) + "x" + Mathf.RoundToInt(rt.rect.height)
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
                    float clamped = ClampToParentHeight(win.Rect, s, t == typeof(NewGamePerksUI) ? "NewGamePerksUI" : "NewGameSpecializationUI");
                    win.Rect.localScale = new Vector3(clamped, clamped, 1f);
                    try { win.Rect.anchoredPosition = Vector2.zero; } catch { }
                }
                Debug.Log(Plugin.LogTag + " 界面放大：已重新应用（" + s + " 倍）");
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
