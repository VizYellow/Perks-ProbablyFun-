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

        private static void ScaleWindow(Type t, string label)
        {
            try
            {
                var win = ModReflect.GetStatic(t, "window") as CustomUIWindow;
                if (win == null || win.Rect == null) return;
                var rt = win.Rect;
                float s = ModOptions.UIScaleFactor;
                // 诊断：只报第一次（原始 sizeDelta 恒为 (0,0)，要看真实尺寸用 RectInfo 那套世界坐标）
                if (_logged.Add(label + "@" + s.ToString("F2")))
                {
                    Debug.Log(Plugin.LogTag + " 界面放大：" + label + " 原始 sizeDelta=" + rt.sizeDelta
                              + "，放大=" + (s > 1.001f) + "（" + s + " 倍）");
                }
                rt.localScale = new Vector3(s, s, 1f);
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
                    win.Rect.localScale = new Vector3(s, s, 1f);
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
