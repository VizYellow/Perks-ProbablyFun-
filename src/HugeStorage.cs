using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 细致收纳（-1，绿）：**主物品栏尺寸从 24×10 增大为 25×11**。
    ///
    /// owner 规格（设计稿原文，2026-12-14 由 -2 / 26×12 调整为 -1 / 25×11）：
    ///   「细致收纳 -1 / 主物品栏的尺寸从24×10增大为25×11。」
    ///
    /// 实现要点（与 `MeetingRoom` 同一套写法，那个特质是把主物品栏压到 24×8）：
    ///   · 原版主物品栏 = `EmporiumEntry.invElement = new GameGridInventory(24, 10)`；
    ///   · 尺寸改动的公共 API 就是 `GameGridInventory.SetShape(width, height)`，
    ///     原版自己也是用它（`SetSmallInv` → 20×10 / 16×10，`SetBigInv` → 28×10）；
    ///   · 本特质**强制成 25×11**（宽 +1、高 +1），并且：
    ///       - 幂等：已经是 25×11 就什么都不做（每天开门/读档都会调）；不碰窗口位置、不搬物品；
    ///       - 在 `SetBigInv` / `SetSmallInv` 之后补一刀 —— 否则玩家拿了原版的
    ///         「精简/苦修/扩容」类特质，原版会把尺寸重设回去，我们的 +1 就丢了；
    ///       - `Validate` 的 Postfix 是**自愈口**：每帧 `EmporiumEntry.Update()` 都会调
    ///         `Validate(false)`，一旦发现主物品栏被改回非 25×11 就立刻 `Apply()` 回来；
    ///       - 与「碰头房」等**改主物品栏尺寸**的特质互斥（见 `StartingOptions` 的 AddPerk 互斥表），
    ///         否则两个特质会互相覆盖，玩家看到的尺寸取决于谁最后跑。
    ///
    /// 挂钩（三处，全部幂等）：
    ///   ① `Plugin` 的每天开门（与碰头房同一处）
    ///   ② `Plugin` 的读档完成后（原版可能已把 invElement 重建回 24×10）
    ///   ③ `StartingOptions` 的新开局 + 局中发放（心灵重编程器拿到也立刻生效）
    ///   另外 `SetBigInv` / `SetSmallInv` 的 Postfix 兜住原版重设；`Validate` 的 Postfix 兜住
    ///   所有绕过这两个方法的直接 `SetShape(24, 10)` —— 原版 `MindReprogrammerHelper.OnPerkRemoved`
    ///   / `PerkHoverTooltip.OnPerkRemoved`（移除 minimalist/ascetic 时）与别的 mod
    ///   （如 BaiYiPerkPack 的每周特质再造）都这么干，所以只挂 SetBigInv/SetSmallInv 会「时有时无」。
    ///
    /// ⚠ 2026-12-22 玩家 Tpicky（0.9.950）：「时有时无，还总是修改物品排列」：
    ///   · 时有时无 = 上面那些直接 `SetShape(24, 10)` 的路径绕过了我们的两条 Postfix；
    ///   · 总改排列 = `Apply()` 原来每次（连尺寸已对的每日开门/读档）都调 `Layout()`，
    ///     `Validate` 的 Postfix 更是每帧调一次，把主物品栏窗口的位置反复改回自定义坐标
    ///     （旧 `Layout()` 用浮点算原版 `-(canvasH / 100 * 73)` 的整数除法，多下推约 58px@1080p，
    ///     还右移半列）；`Apply()` 里还调了 `entry.Validate()`（force=true），会把全店所有窗口
    ///     的位置一起重置。现在：尺寸已经是 25×11 就完全不动；`Layout()` 改成只做「越界才夹回」
    ///     的兜底（画布内一个像素不改）；`entry.Validate()` 换成只重算 `entry.invWindow.Validate()`。
    ///   · 已核实 `GameGridInventory.SetShape(w,h)` 只换 `inventoryShape` 并 `Validate()`，
    ///     `Validate()` 只刷新显示，**不移动物品**（物品位置存自己的 `modifiedShape.minX/minY`）；
    ///     读档 `StoreState.DecodeSaveItem` 也是 `UncheckedAccept` 原格还原 → 本类从不搬物品。
    /// </summary>
    internal static class HugeStorage
    {
        /// <summary>目标尺寸（owner 规格：24×10 → 25×11）。</summary>
        private const int TargetWidth = 25;
        private const int TargetHeight = 11;

        /// <summary>重排时的安全边距（像素）。</summary>
        private const int Margin = 4;

        /// <summary>防重入：改形状期间的 `Validate`（Postfix 会回到本类）不再递归进 `Apply()`。</summary>
        private static bool _applying;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHugeStorage);

        /// <summary>把主物品栏改成 25×11（幂等、只动尺寸，不搬物品）。</summary>
        internal static void Apply()
        {
            if (!Active || _applying) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null) return;

                int width = 24, height = 10;
                try
                {
                    if (inv.inventoryShape != null)
                    {
                        if (inv.inventoryShape.width > 0) width = inv.inventoryShape.width;
                        height = inv.inventoryShape.height;
                    }
                }
                catch { }

                if (width == TargetWidth && height == TargetHeight)
                {
                    // 已经是 25×11：**完全不动**。
                    // ⚠ 2026-12-22 Tpicky：以前这里无条件 Layout()（且 Validate 的 Postfix 每帧也调
                    //   Layout()），即使尺寸没变也反复改写主物品栏窗口位置。现在尺寸已对就完全
                    //   什么都不做；Layout() 也只剩「超出画布才夹回」的兜底（见下）。
                    return;
                }

                _applying = true;
                try
                {
                    inv.SetShape(TargetWidth, TargetHeight);
                    inv.Validate();
                    // 只让主物品栏窗口重算像素尺寸；不能调 entry.Validate()（force=true 会把
                    // 全店所有窗口的位置一起重置 → 玩家看到「总在改排列」）。
                    try { entry.invWindow?.Validate(); } catch { }
                }
                finally { _applying = false; }

                Layout();

                DiagSwitch.Log(Plugin.LogTag + " 细致收纳：主物品栏 " + width + "×" + height
                          + " → " + TargetWidth + "×" + TargetHeight);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 细致收纳：调整主物品栏失败 " + e.Message);
            }
        }

        /// <summary>
        /// 主物品栏的**越界兜底**：只把已经超出画布的窗口夹回来，其余情况一个像素都不动。
        ///
        /// ⚠ 2026-12-22（玩家 Tpicky「总是修改物品排列」）—— 旧版 Layout 的问题：
        ///   · 旧版每次调用都按自己算的坐标**强制改写** `invWindow.rectTransform.anchoredPosition`：
        ///     原版 `EmporiumEntry.Validate()` 把顶边设成 `-(canvasH / 100 * 73)`，这是 C# **整数除法**
        ///     （1080 → 10*73 = 730，顶边 -730；900 → -657），旧版却用浮点算成 `-canvasH*0.73`
        ///     （1080 → -788.4），等于把整个物品栏从原版位置往下多推约 58px，还向右推半列
        ///     (TargetWidth-24)*grid/2 ⇒ 每次触发都整窗跳位，看起来就是「总在改物品排列」；
        ///   · 旧版 `Apply()` 在尺寸已对时也调 Layout()，Validate 的 Postfix 更是每帧调一次。
        ///   现在只做越界兜底：读当前 `anchoredPosition`（原版刚摆的或我们上次摆的），
        ///   底边 / 右边缘超出画布时才移到刚好放得下（留 Margin 像素），在画布内则完全不动。
        ///   25×11（gridSize=16，窗口 404×180）在 960×540 及以上、原版居中 + 73% 顶边摆放时都能
        ///   落在画布内（960×540 时底边 -365-180=-545 只差 5px，由本兜底上移），所以正常分辨率下
        ///   本函数不会改变任何东西；只有极矮/极窄画布才会挪。
        ///
        /// 坐标系口径与 `EmporiumEntry.Validate()` 一致：`anchoredPosition` 是窗口左上角，
        /// x 向右为正、y 向上为正（画布向下延伸），画布范围是 `0..canvasWidth` × `0..-canvasHeight`。
        /// </summary>
        private static void Layout()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                var win = entry.invWindow;
                if (inv == null || win == null || win.rectTransform == null) return;

                int canvasW = entry.canvasWidth;
                int canvasH = entry.canvasHeight;
                if (canvasW <= 0 || canvasH <= 0) return;      // 还没 Validate 过，位置不可信

                int w = win.widthPixels;
                int h = win.heightPixels;
                if (w <= 0 || h <= 0) return;

                Vector2 pos = win.rectTransform.anchoredPosition;
                float x = pos.x, y = pos.y;

                // ① 底边不出画布。
                float minY = -canvasH + Margin + h;
                if (y < minY) y = minY;

                // ② 横向别越界（右边 / 左边）。
                float maxX = canvasW - Margin - w;
                if (maxX > 0f && x > maxX) x = maxX;
                if (x < 0f) x = 0f;

                if (x == pos.x && y == pos.y) return;      // 在画布内：**不动**
                win.rectTransform.anchoredPosition = new Vector2(Mathf.Round(x), Mathf.Round(y));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 细致收纳：主物品栏越界兜底失败 " + e.Message);
            }
        }

        /// <summary>原版「精简/苦修/扩容」类特质重设库存尺寸之后补一刀，否则我们的 +1 会被盖掉。</summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetBigInv))]
        internal static class BigInvPatch
        {
            private static void Postfix() { Apply(); }
        }

        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetSmallInv))]
        internal static class SmallInvPatch
        {
            private static void Postfix() { Apply(); }
        }

        /// <summary>
        /// `EmporiumEntry.Validate()` 是**所有窗口位置的唯一重排入口**（改分辨率、黑边变化、
        /// 读档、`PixelWindow.ReclampDockedWindows` 之后都会走它），`EmporiumEntry.Update()` 每帧
        /// 也调它（`force:false`，画布没变时原版直接返回）。它真正重排时会把主物品栏摆回
        /// `(画布宽/2 - 宽/2, -(画布高/100*73))`（整数除法；25×11 在常见画布上就摆得下）。
        ///
        /// 所以这里做两件事：
        ///   ① **形状自愈**：原版 `MindReprogrammerHelper.OnPerkRemoved` / `PerkHoverTooltip.OnPerkRemoved`
        ///      （移除 minimalist/ascetic 时）与别的 mod（BaiYiPerkPack 的每周特质再造）直接
        ///      `invElement.SetShape(24, 10)`，不经过 SetBigInv/SetSmallInv ⇒ 我们原来的两条 Postfix
        ///      接不住 → 尺寸「时有时无」。这里每次 Validate 都顺手核对宽度/高度（只是读两个 int），
        ///      不是 25×11 就 `Apply()` 回来；
        ///   ② **越界兜底**：`Layout()` 现在只在窗口真的超出画布时才挪，在画布内一个像素都不改，
        ///      所以每帧顺手调一次也不会「改排列」（原版 `Update` 本来就是每帧 `Validate(false)`）。
        /// </summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.Validate))]
        internal static class ValidateLayoutPatch
        {
            private static void Postfix(EmporiumEntry __instance)
            {
                if (_applying) return;
                if (!Active) return;
                try
                {
                    var entry = __instance != null ? __instance : EmporiumEntry.Instance;
                    if (entry == null) return;
                    var inv = entry.invElement;
                    if (inv == null || inv.inventoryShape == null) return;

                    if (inv.inventoryShape.width != TargetWidth || inv.inventoryShape.height != TargetHeight)
                    {
                        // 被原版/别的 mod 改回 24×10 之类：特质还在就立刻恢复 25×11（自愈）。
                        Apply();
                        return;
                    }

                    // 尺寸已对：只做「越界才夹回」的兜底，窗口在画布内则什么都不改。
                    Layout();
                }
                catch { }
            }
        }
    }
}