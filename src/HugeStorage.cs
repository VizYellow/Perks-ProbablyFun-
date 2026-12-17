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
    ///       - 幂等：已经是 25×11 就什么都不做（每天开门/读档都会调）；
    ///       - 在 `SetBigInv` / `SetSmallInv` 之后补一刀 —— 否则玩家拿了原版的
    ///         「精简/苦修/扩容」类特质，原版会把尺寸重设回去，我们的 +1 就丢了；
    ///       - 与「碰头房」等**改主物品栏尺寸**的特质互斥（见 `StartingOptions` 的 AddPerk 互斥表），
    ///         否则两个特质会互相覆盖，玩家看到的尺寸取决于谁最后跑。
    ///
    /// 挂钩（三处，全部幂等）：
    ///   ① `Plugin` 的每天开门（与碰头房同一处）
    ///   ② `Plugin` 的读档完成后（原版可能已把 invElement 重建回 24×10）
    ///   ③ `StartingOptions` 的新开局 + 局中发放（心灵重编程器拿到也立刻生效）
    ///   另外 `SetBigInv` / `SetSmallInv` 的 Postfix 兜住原版重设，`Validate` 的 Postfix 兜住重排。
    /// </summary>
    internal static class HugeStorage
    {
        /// <summary>目标尺寸（owner 规格：24×10 → 25×11）。</summary>
        private const int TargetWidth = 25;
        private const int TargetHeight = 11;

        /// <summary>重排时的安全边距（像素）。</summary>
        private const int Margin = 4;

        /// <summary>防重入：`Apply()` 里会调 `EmporiumEntry.Validate()`，而 Validate 的 Postfix 又会回到本类。</summary>
        private static bool _applying;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHugeStorage);

        /// <summary>把主物品栏改成 26×12（幂等、只动尺寸，不搬物品）。</summary>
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
                    // ⚠ 2026-12-14 玩家 specter_w00：尺寸对了不代表位置对 ——
                    //   原版 `EmporiumEntry.Validate()` 把主物品栏放在
                    //   `(画布宽/2 - 窗口宽/2, -(画布高/100*73))`：**纵向锚点是画布高度的固定百分比，
                    //   不随窗口高度变化**。所以加高两行之后，窗口是「从同一个顶边往下多长 32px」，
                    //   底边被推出画布（最下面一行跑到屏幕外）；横向则是居中摆放，加宽两列后左边缘左移 16px，
                    //   在窄画布上会压到左侧的垃圾桶（`trashInvWindow` 在 `画布宽/5.2`）。
                    //   尺寸已正确时也要重排一次，读档/改分辨率后同样需要。
                    Layout();
                    return;
                }

                _applying = true;
                try
                {
                    inv.SetShape(TargetWidth, TargetHeight);
                    inv.Validate();
                    try { entry.Validate(); } catch { }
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
        /// 把主物品栏重新摆到「底边不出画布 + 不向左侵入原本没被压住的区域」。
        ///
        /// ⚠ 2026-12-14 改法说明（第一版写错过，这里记下为什么换成现在的口径）：
        ///   第一版想「量出垃圾桶窗口的位置再避让」，但那是**靠不住的**：
        ///     · `trashInvWindow` 是 `GameSlotInventory` 的窗口，它的 `widthPixels` 是**槽位尺寸**，
        ///       而玩家看到的垃圾桶是 `trashcan` 这件物品，贴图随容量换成 `trashcan0/25/50/75/100`，
        ///       尺寸会变（`SpriteHelper.UpdateTrashcanSprite`）—— 量窗口会系统性偏小；
        ///     · 还要处理窗口 `xPadding` 与 `anchoredPosition`（左上角）的偏移，任一处算错就白改。
        ///   现在改成**只用一条不变量**：**24 宽时代的左边缘是已知安全的**（那时没有重叠），
        ///   所以把 26 宽窗口的左边缘钉在「24 宽时原版会摆的位置」上即可 —— 等价于向右挪 1 列，
        ///   绝不比原版更靠左，也就不可能压到左侧的垃圾桶。
        ///   附带好处：右边缘 = `画布宽/2 + 24宽/2`，比原版居中时的右边缘**还靠左 16px**，
        ///   所以对右侧的文档窗/展示柜只会更宽松，不会新增碰撞。
        ///
        /// 纵向：原版 `EmporiumEntry.Validate()` 把顶边钉在 `画布高/100*73`（画布高度的固定百分比），
        ///   加高两行后窗口从同一个顶边往下多长 32px，**底边被推出画布**（最下面一行跑到屏幕外）。
        ///   这里只做一件事：底边越界时把窗口整体上移，直到底边留在画布内。
        ///
        /// 坐标系口径与 `EmporiumEntry.Validate()` 一致：`anchoredPosition` 是窗口左上角，
        /// x 向右为正、y 向下为负，画布是 `0..canvasWidth` × `0..-canvasHeight`。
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

                int grid = 16;
                try { if (UISettings.current != null) grid = UISettings.current.gridSize; } catch { }
                if (grid <= 0) grid = 16;

                // ① 横向：左边缘钉在「24 宽时原版会摆的位置」= 画布居中 - 24宽窗口的一半。
                //    24 宽窗口比现在窄 (26-24) 列 ⇒ 宽度差 2*grid，所以半宽差 1*grid。
                float x = canvasW / 2f - (w - (TargetWidth - 24) * grid) / 2f;

                // ② 纵向：原版顶边不动，只保证底边不越界。
                float y = -(canvasH / 100f * 73f);
                float minY = -canvasH + Margin + h;            // 允许的最负 y（再小底边就出界）
                if (y < minY) y = minY;

                // ③ 横向兜底：极端窄画布下别越界（右边缘同样留边距）
                float maxX = canvasW - Margin - w;
                if (maxX > 0f && x > maxX) x = maxX;
                if (x < 0f) x = 0f;

                var target = new Vector2(Mathf.Round(x), Mathf.Round(y));
                if (win.rectTransform.anchoredPosition == target) return;
                win.rectTransform.anchoredPosition = target;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 细致收纳：重排主物品栏失败 " + e.Message);
            }
        }

        /// <summary>原版「精简/苦修/扩容」类特质重设库存尺寸之后补一刀，否则我们的 +2 会被盖掉。</summary>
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
        /// 原版 `EmporiumEntry.Validate()` 是**所有窗口位置的唯一重排入口**（改分辨率、黑边变化、
        /// 读档、`PixelWindow.ReclampDockedWindows` 之后都会走它）。它每次都会把主物品栏摆回
        /// `(画布宽/2 - 宽/2, -(画布高/100*73))` —— 也就是把我们纠正过的位置**覆盖掉**。
        /// 所以在这里补一个 Postfix：原版摆完，我们立刻按「不出画布、不压垃圾桶」再纠正一次。
        /// 只在尺寸已经是 26×12 时才动（否则交给 `Apply` 的尺寸分支，避免和原版初始化打架）。
        /// </summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.Validate))]
        internal static class ValidateLayoutPatch
        {
            private static void Postfix()
            {
                if (_applying) return;
                if (!Active) return;
                try
                {
                    var inv = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.invElement : null;
                    if (inv == null || inv.inventoryShape == null) return;
                    if (inv.inventoryShape.width != TargetWidth || inv.inventoryShape.height != TargetHeight) return;
                    Layout();
                }
                catch { }
            }
        }
    }
}