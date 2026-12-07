using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 右键菜单「等宽 + 不再越开越宽」——**只碰我们自己的扩展行**。
    ///
    /// ⚠ 2026-11-15 事故（玩家 未有归期 报「更新后别的 mod 右键使用的全部失效」）：
    /// `ItemContextHandler` 是单例，我们那个 `OnEventPress` 的 Priority.Last 后置
    /// 每次右键都会跑；上一版在它里面把**网格里所有可见行**都 `SetFixedSize(max,-1)` 并
    /// `grid.Validate()`，等于改写了别的 mod 的菜单行、还对每个子元素跑了
    /// `MachineryContainerUtils.Refresh` → 别的 mod 的行被改坏、点了没反应。
    ///
    /// 现在的边界：
    ///   · 我们的行一条都没显示 → **立刻返回，什么都不做**（别的 mod 的菜单完全不受影响）；
    ///   · 只读地量一遍网格里可见行的最大宽度（不写别人的元素）；
    ///   · 只把我们自己的行 `SetFixedSize(max,-1)`；隐藏的我们自己的行超宽时也钳回来；
    ///   · **不再调用** `grid.Validate()` / `window.Validate()`。
    ///
    /// 另外两道仍在（它们才是治本 / 兜底）：
    ///   ① Prefix `RichTextElement.SetText`：隐藏行写空文本直接跳过（`WidthPixelsClamp` 对空文本
    ///      会按「当前宽度 + 5」重算且不回退，是菜单越开越宽的根）；
    ///   ③ 我们自己的隐藏行若已超宽，钳回可见最大宽度（只改宽度、不写文本）。
    /// </summary>
    internal static class ContextMenuWidthFix
    {
        // ---------------------------------------------------------------- ① 源头：隐藏行不写空文本
        [HarmonyPatch(typeof(RichTextElement), nameof(RichTextElement.SetText))]
        internal static class NoEmptyTextOnHiddenRow
        {
            private static bool Prefix(RichTextElement __instance, string text)
            {
                if (!string.IsNullOrEmpty(text)) return true;    // 有真实文案：照常写
                try
                {
                    if (__instance == null || __instance.handler == null) return true;
                    var go = __instance.handler.gameObject;
                    if (go == null) return true;
                    if (go.activeSelf) return true;              // 可见行：允许清空
                    return false;                                // 隐藏行写空文本 = 膨胀源，跳过
                }
                catch { return true; }
            }
        }

        // ---------------------------------------------------------------- ②③ 只处理我们自己的行
        [HarmonyPatch(typeof(ItemContextHandler), "OnEventPress")]
        internal static class NormalizeAfterMenuBuilt
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(ItemContextHandler __instance)
            {
                try
                {
                    if (__instance == null) return;
                    var window = GetContextWindow(__instance);
                    if (window == null) return;
                    EqualizeOwnRows(SharedCigarette.FindMenuGrid(window));
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 右键菜单等宽失败 " + e.Message);
                }
            }
        }

        private static AccessTools.FieldRef<ItemContextHandler, PixelWindow> _contextWindow;
        private static PixelWindow GetContextWindow(ItemContextHandler handler)
        {
            try
            {
                if (_contextWindow == null)
                    _contextWindow = AccessTools.FieldRefAccess<ItemContextHandler, PixelWindow>("contextWindow");
                return _contextWindow(handler);
            }
            catch { return null; }
        }

        /// <summary>我们管理的扩展行（顺序无所谓，用来判定「这一行是不是我们的」）。</summary>
        private static IEnumerable<RichTextElement> OurRows()
        {
            yield return SharedCigarette.ShareButton;
            yield return SnackAddiction.EatButton;
            yield return Godzilla.EatButton;
            yield return FormerGeologist.SipButton;
            yield return BloodDonor.DonateButton;
            yield return NewspaperStand.SellButton;
            // 2026-11-29 冗余清查：WatermelonMerge.MergeButton 已随菜单行废弃删除
        }

        /// <summary>把**我们自己的**可见行统一成「网格内可见行的最大宽度」。不写别人的元素。</summary>
        internal static void EqualizeOwnRows(GridPixelElement grid)
        {
            if (grid == null) return;
            try
            {
                var mine = new HashSet<RichTextElement>();
                var mineVisible = new List<RichTextElement>();
                var mineHidden = new List<RichTextElement>();
                foreach (var e in OurRows())
                {
                    if (e == null || !IsLive(e)) continue;
                    if (!mine.Add(e)) continue;
                    if (e.handler.gameObject.activeSelf) mineVisible.Add(e);
                    else mineHidden.Add(e);
                }

                // 我们的行一条都没显示 → 这个菜单跟我们无关，绝不插手（别的 mod 的菜单原样）
                if (mineVisible.Count == 0) return;

                // 只读地量一遍：网格里所有可见行的最大宽度（不修改任何元素）
                int max = 0;
                int h = 0, w = 0;
                try { h = grid.gridHeight; w = grid.gridWidth; } catch { }
                for (int gy = 0; gy < h; gy++)
                {
                    for (int gx = 0; gx < w; gx++)
                    {
                        PixelElement pe = null;
                        try { pe = grid.GetElement(gx, gy); } catch { }
                        if (pe == null) continue;
                        bool visible;
                        try
                        {
                            var handler = pe.handler;
                            visible = handler != null && handler.gameObject != null && handler.gameObject.activeSelf;
                        }
                        catch { continue; }
                        if (!visible) continue;
                        int width = 0;
                        try { width = pe.widthPixels; } catch { }
                        if (width > max) max = width;
                    }
                }
                if (max <= 0) return;

                // 我们的可见行：先按自己文案重量，再统一到 max
                foreach (var e in mineVisible)
                {
                    try { e.SetFixedSize(-1, -1); } catch { }
                }
                int tightened = 0;
                foreach (var e in mineVisible)
                {
                    try { e.SetFixedSize(max, -1); tightened++; } catch { }
                }

                // 我们自己的隐藏行：已经比可见最大还宽的钳回来（只改宽度，不写文本 → 不会再涨）
                int clamped = 0;
                foreach (var e in mineHidden)
                {
                    try
                    {
                        if (e.widthPixels > max)
                        {
                            e.SetFixedSize(max, -1);
                            clamped++;
                        }
                    }
                    catch { }
                }

                if (clamped > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 右键菜单等宽：我们的可见行 " + tightened + " 条统一为 " + max
                              + "px；收敛 " + clamped + " 条超宽的隐藏行");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 右键菜单等宽失败 " + e.Message);
            }
        }

        private static bool IsLive(RichTextElement e)
        {
            try { return e.handler != null && e.handler.gameObject != null; }
            catch { return false; }
        }
    }
}
