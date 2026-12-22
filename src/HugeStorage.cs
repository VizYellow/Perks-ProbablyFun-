using System;
using System.Collections.Generic;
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
    ///     读档 `StoreState.DecodeSaveItem` 也是 `UncheckedAccept` 原格还原 → `Apply()` 从不搬物品。
    ///
    /// ⚠ 2026-12-22 补 TR-05（摘掉后不还原）：`Apply()` 只在 `Active` 时扩成 25×11，
    ///   `Validate` 的自愈也 `if (!Active) return;` —— 摘掉后没人把形状放回去，而且一旦有别的路径
    ///   把形状缩回 24×10（原版 `OnPerkRemoved` 只认 minimalist/ascetic，直接 `SetShape(24,10)`），
    ///   原本躺在第 25 列 / 第 11 行的物品就落在可见网格外（不可达，但仍在存档里）。
    ///   所以新增 `RestoreShape()`：还原 24×10，**并在还原前把越界物品收拢回可用格**。
    /// </summary>
    internal static class HugeStorage
    {
        /// <summary>原版主物品栏尺寸（还原口径）。</summary>
        internal const int BaseWidth = 24;
        internal const int BaseHeight = 10;

        /// <summary>目标尺寸（owner 规格：24×10 → 25×11）。</summary>
        internal const int TargetWidth = 25;
        internal const int TargetHeight = 11;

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

                int width = BaseWidth, height = BaseHeight;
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
        /// **摘掉细致收纳后把主物品栏还原成原版尺寸，并把越界物品收拢回可用格**（TR-05，2026-12-22）。
        ///
        /// 债：`Apply()` 只在 `Active` 时扩成 25×11；`Validate` 的自愈 Postfix 也 `if (!Active) return;`
        /// —— 摘掉后没有任何人还原形状。更糟的是：一旦有别的路径把形状缩回 24×10
        /// （原版/别家 mod 直接 `invElement.SetShape(24, 10)`，不走 `SetBigInv`/`SetSmallInv`），
        /// 第 25 列 / 第 11 行上的物品就落在可见网格外：**不可达，但仍在存档里**。
        ///
        /// 做法（顺序很关键）：
        ///   ① **先缩形状**：`SetShape` 只换 `inventoryShape`（反编译核实，见类头），物品不动；
        ///   ② **再收拢**：这时 `TryFindOneValidInventorySlot` 只会在**新网格内**找位（它内部用
        ///      `tempShape.FullyIntersects(inventoryShape, …)` 卡边界），所以物品不可能被摆回刚被
        ///      砍掉的那一列/一行 —— 反过来「先收拢再缩」就会被摆回 25 列，等于没修；
        ///   ③ 收拢用 `GraphUtils.TryAcceptAll(inv, item)`（同库存空位，**返回没放进去的件数，0 = 全放下**）；
        ///      ⚠ 不用 `GraphUtils.TryAccept`：它内部是 `TryAcceptOnce(1)`，只转 1 个单位，
        ///      `unitCount > 1` 的可堆叠物品还会走 `GetSplitItem` 拆件 —— 对「整件搬走」是错的语义；
        ///   ④ **拿不到空位就保留原格并记 warning**，绝不销毁 / 绝不丢物品（宁可不可达，也不能消失）。
        ///
        /// 宽度口径见 `RestoreWidth`：只在宽度是我们加的 25 时才还原（认还在生效的精简/苦修）。
        /// 高度口径：细致收纳摘掉后是原版 10；但若「碰头房」还在（`MeetingRoom.Active`，两者
        /// 开局互斥，只有重编程器/别家 mod 才可能撞上），用**它**的目标高度 8，免得刚还原成 10
        /// 又被它压回 8 抖一下。
        ///
        /// 幂等 / null 安全：第 2 次调用形状已对、越界物品已清 → 不写形状、不搬物品、不打日志；
        /// `EmporiumEntry.Instance` / `invElement` / `inventoryShape` 任一为 null 都安静返回。
        /// `Active` 为 true 时直接返回（那种情况该走 `Apply()`，否则会先缩回 24×10 再被自愈顶回去）。
        ///
        /// 调用时机：`MindReprogrammerCompat.PerkRemovedPatch` 里 `perkId == "dsp_huge_storage"` 时调用一次。
        /// </summary>
        internal static void RestoreShape()
        {
            if (Active) return;                      // 特质还在：该走 Apply()
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null || inv.inventoryShape == null) return;

                int curW = BaseWidth, curH = BaseHeight;
                try
                {
                    if (inv.inventoryShape.width > 0) curW = inv.inventoryShape.width;
                    curH = inv.inventoryShape.height;
                }
                catch { }

                int targetW = RestoreWidth(curW);
                int targetH = MeetingRoom.Active ? MeetingRoom.TargetHeight : BaseHeight;

                bool resized = (curW != targetW || curH != targetH);
                if (resized)
                {
                    _applying = true;
                    try
                    {
                        inv.SetShape(targetW, targetH);
                        inv.Validate();
                        // 只让主物品栏窗口重算像素尺寸；和 Apply() 一样不调 entry.Validate()（会重置全店窗口位置）。
                        try { entry.invWindow?.Validate(); } catch { }
                    }
                    finally { _applying = false; }
                }

                // 形状已经缩了（或本来就已经是原版尺寸）：把还留在网格外的物品收拢回来。
                int moved = CollectOutOfBounds(inv);

                if (resized || moved > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 细致收纳：已摘除，主物品栏 " + curW + "×" + curH
                              + " → " + targetW + "×" + targetH
                              + (moved > 0 ? "，收拢越界物品 " + moved + " 件" : ""));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 细致收纳：还原主物品栏失败 " + e.Message);
            }
        }

        /// <summary>
        /// 还原时的宽度口径：**只在宽度是我们加的 25 时才动它**，其它宽度（20/16/28…）一律原样保留。
        /// 25 还原成什么，看原版「少列数」特质是否还生效（反编译 `EmporiumEntry.SetSmallInv`：
        /// `ascetic` → 16×10、`minimalist` → 20×10），都没有才是原版 24。这样不写死「24」也不会
        /// 白送玩家四列格子。
        /// </summary>
        private static int RestoreWidth(int currentWidth)
        {
            if (currentWidth <= 0) return BaseWidth;
            if (currentWidth != TargetWidth) return currentWidth;    // 宽度不是我们设的：不碰
            try
            {
                if (StartingPerk.IsAscetic()) return 16;              // 原版苦修 16×10
                if (StartingPerk.IsMinimalist()) return 20;           // 原版精简 20×10
            }
            catch { }
            return BaseWidth;
        }

        /// <summary>
        /// 把**直接躺在这张网格上**、但形状已超出当前网格范围的物品，逐件收拢回可用格。
        /// 返回成功收拢的件数。拿不到空位的物品**保持原格**并记 warning（不销毁、不丢）。
        ///
        /// 只搬直接子物品：`inv.childItems` 是 `items` 的拷贝（反编译 `GameGridInventory.cs:56`），
        /// 容器里的子物品不属于这张网格（它们的 `parentInventory` 是容器），搬它们就是错的。
        /// </summary>
        private static int CollectOutOfBounds(GameGridInventory inv)
        {
            int moved = 0;
            try
            {
                if (inv == null || inv.inventoryShape == null) return 0;
                List<GameItem> direct = null;
                try { direct = inv.childItems; } catch { }
                if (direct == null || direct.Count == 0) return 0;

                int w = inv.inventoryShape.width;
                int h = inv.inventoryShape.height;
                if (w <= 0 || h <= 0) return 0;

                foreach (GameItem item in direct)
                {
                    try
                    {
                        if (item == null) continue;
                        if (item.parentInventory != inv) continue;      // 只处理「直接躺在这张网格上」的
                        if (FitsInside(item.modifiedShape, w, h)) continue;

                        int leftover;
                        try { leftover = GraphUtils.TryAcceptAll(inv, item); }
                        catch (Exception e) { leftover = -1; DiagSwitch.Warn(Plugin.LogTag + " 细致收纳：搬运物品异常 " + e.Message); }

                        if (leftover == 0) { moved++; continue; }        // 0 = 一件没剩，全放下了

                        Debug.LogWarning(Plugin.LogTag + " 细致收纳：还原尺寸时物品 " + SafeId(item)
                                  + (leftover > 0
                                      ? (" 找不到空位（剩 " + leftover + " 件）")
                                      : " 收拢时出错")
                                  + "，已保留在原格 "
                                  + (item.modifiedShape != null
                                      ? ("(" + item.modifiedShape.minX + "," + item.modifiedShape.minY + ")")
                                      : "?")
                                  + " —— 物品不会丢失，只是暂时不可达");
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 细致收纳：收拢物品失败 " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 细致收纳：收拢越界物品失败 " + e.Message);
            }
            return moved;
        }

        /// <summary>物品形状是否整个落在 `width × height` 的网格内（坐标口径与 `GridShape.minX/maxX` 一致）。</summary>
        private static bool FitsInside(GridShape shape, int width, int height)
        {
            if (shape == null) return true;          // 拿不到形状就不动它
            return shape.minX >= 0 && shape.minY >= 0 && shape.maxX < width && shape.maxY < height;
        }

        private static string SafeId(GameItem item)
        {
            try { if (item != null && !string.IsNullOrEmpty(item.identifier)) return item.identifier; } catch { }
            return "?";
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
