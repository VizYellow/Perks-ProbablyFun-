using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 肖申克的救赎（0 点）：墙洞挖穿了 —— 墙洞变成 4×4，但不再具有暗格效果。
    ///
    /// 原版机制（已定位）：
    ///   · 「墙洞」= 海报后面的隐藏格 EmporiumEntry.hiddenElement，初始 **2×2**
    ///     （EmporiumEntry.Start() 里 `hiddenElement = new GameGridInventory(2, 2)`）
    ///   · 海报 = StorePoster，拉开时 hiddenWindow 显示、物品暴露
    ///   · 暗格效果 = ContrabandHelper.StartInspection 里：
    ///         if (StorePoster.Instance.isPulled)  → 逐个 RecursiveInspect（会被查）
    ///         else                                → CollectConcealed（视为隐藏、不被查）
    ///
    /// 所以本特质做两件事：
    ///   ① hiddenElement.SetShape(4, 4)（公共 API，无需反射）
    ///   ② 盘查时强制按"海报已拉开"处理（临时 PullUp + 结束恢复），
    ///      这样即使海报贴着，墙洞里的东西也会被搜
    ///
    /// 存档注意：存档只存物品，不存格子形状，所以每次场景加载都要重设 4×4；
    /// 用 mod data 里的 dsp_shawshank 标记，在 EmporiumEntry.Start() 之后就补上（早于存档物品解码）。
    /// </summary>
    internal static class Shawshank
    {
        private const string FlagKey = "dsp_shawshank";           // 肖申克（整份：4×4 + 展示柜）
        private const string FlagKeySize = "dsp_wall_expansion";    // 墙洞扩建（只要 4×4）
        private const int HoleSize = 4;
        private const int HoleShiftCells = 1;   // 洞口整体右移/下移几格（对齐 4×4 隐藏格的几何中心）
        private const int HoleShrinkPixels = 4;  // 方块边长再收几像素（偏大就调大这个数：4 → 68 变 64）
        private const int HoleTrimRightPixels = 4; // 右边再切掉几像素（左侧边缘保持不动）

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkShawshank);

        /// <summary>新的「墙洞扩建」：只把墙洞变 4×4，不算展示柜、不多来买家。</summary>
        internal static bool SizeOnly => StartingOptions.Has(StartingOptions.PerkWallExpansion);

        private static bool FlagSet
        {
            get
            {
                try { return ModData.GetBool(FlagKey, false); }
                catch { return false; }
            }
        }

        private static bool SizeFlagSet
        {
            get
            {
                try { return ModData.GetBool(FlagKeySize, false); }
                catch { return false; }
            }
        }

        /// <summary>要不要改尺寸（两个特质任一个都行）。</summary>
        private static bool ShouldResize => Active || SizeOnly || FlagSet || SizeFlagSet;

        /// <summary>要不要算作展示柜（只有肖申克）。</summary>
        private static bool ShouldApply => Active || FlagSet;

        /// <summary>
        /// **无条件**按当前特质持有情况对账两个存档标记（清残留用）。
        /// 与 `Setup()` 分开：`Setup()` 只会在「有这两个特质」时被调用，摘掉特质后就不会再跑，
        /// 那样残留标记永远清不掉。本方法挂 `Plugin` 的读档入口，**无论有没有特质都调**，
        /// 于是「摘掉特质 ⇒ 标记被清 ⇒ 墙洞不再当展示柜」这条链才成立。
        /// </summary>
        internal static void SyncFlags()
        {
            try
            {
                bool shawshank = Active;
                bool sizeOnly = SizeOnly;
                bool hadShaw = ModData.GetBool(FlagKey, false);
                bool hadSize = ModData.GetBool(FlagKeySize, false);
                if (hadShaw == shawshank && hadSize == sizeOnly) return;   // 已一致，不写盘
                ModData.SetBool(FlagKey, shawshank);
                ModData.SetBool(FlagKeySize, sizeOnly);
                if (!shawshank && hadShaw)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：特质已不在，清掉展示柜标记（墙洞恢复普通暗格语义）");
                }
            }
            catch { }
        }

        /// <summary>
        /// 新游戏时调用：打标记 + 立即改尺寸。
        ///
        /// ⚠ 2026-12-16 可靠性深检修两处：
        ///   ① `FlagKeySize` 以前**只被读、从来没被写**（全仓 `ModData.SetBool(FlagKeySize, …)` 为 0 处）
        ///      ⇒ `SizeFlagSet` 恒为 false，那个「历史标记」分支是死代码。现在按当前持有的特质分别落账。
        ///   ② 更重要的是**特质被移除后标记不复位**：`FlagKey` 只写不清，玩家用心灵重编程器摘掉
        ///      「肖申克的救赎」之后 `FlagSet` 仍为 true ⇒ `ShouldApply` 仍为 true ⇒
        ///      墙洞继续当展示柜、继续吸引顾客（同「赛博精神病移除不生效」那类缺陷）。
        ///      所以这里在**没有对应特质时**把对应标记清掉（本方法每次开局/读档/发放都会调）。
        /// </summary>
        internal static void Setup()
        {
            bool shawshank = Active;
            bool sizeOnly = SizeOnly;
            try
            {
                // 有特质 ⇒ 落账；没有 ⇒ 清掉残留标记（摘除特质后必须失效）
                ModData.SetBool(FlagKey, shawshank);
                ModData.SetBool(FlagKeySize, sizeOnly);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：写标记失败 " + e.Message);
            }
            ResizeHole();
            GrowHoleVisual();
            ApplyShowcaseSkin();
        }

        /// <summary>读档后补一次（此时场景已经加载过，Start 的补丁可能没赶上标记）。</summary>
        internal static void OnGameLoaded()
        {
            ResizeHole();
            GrowHoleVisual();
            ApplyShowcaseSkin();
        }

        private static bool _warnedNotHole;
        private static bool _loggedShape;
        private static void LogOnceShape(int w, int h, bool fromWindow)
        {
            if (_loggedShape) return;
            _loggedShape = true;
            DiagSwitch.Log(Plugin.LogTag + " 肖申克：墙洞格子 " + w + "×" + h
                      + "（来源=" + (fromWindow ? "hiddenWindow.child" : "hiddenElement 字段") + "）");
        }

        private static void WarnNotHole(string why)
        {
            if (_warnedNotHole) return;
            _warnedNotHole = true;
            DiagSwitch.Warn(Plugin.LogTag + " 肖申克：hiddenElement 不像墙洞（" + why
                             + "），多半是别的 mod 换掉了，跳过不碰它的形状");
        }

        /// <summary>
        /// 拿「真正的墙洞格子」。
        ///
        /// 反馈：装了「深空爱回收（电子产品扩展）」之后，肖申克对墙洞不生效，反而把该模组
        /// **维修工作台的工具栏位**改成了 4×4，工具放上去就多出一个持久的词条。
        /// 原因就是那些 mod 会替换/借用 `EmporiumEntry.hiddenElement`（或把 hiddenWindow 重新接一遍），
        /// 而我们照着 4×4 去 SetShape 就改到了别人的机器格。
        ///
        /// 判据（原版口径，EmporiumEntry.Start 里 `hiddenWindow.Attach(hiddenElement)`）：
        ///   · 优先取 `hiddenWindow.child`，和 `hiddenElement` 不一致就以窗口里的为准；
        ///   · **真正的墙洞格子不属于任何物品**（`GetParentItem() == null`）；
        ///     机器/容器里的格子一定挂在某个物品下面 → 直接跳过。
        /// </summary>
        internal static GameGridInventory HoleGrid()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return null;

                GameGridInventory grid = null;
                bool fromWindow = false;
                try
                {
                    grid = entry.hiddenWindow != null ? entry.hiddenWindow.child as GameGridInventory : null;
                    fromWindow = grid != null;
                }
                catch { }
                if (grid == null) grid = entry.hiddenElement;
                if (grid == null) return null;

                GameItem owner = null;
                try { owner = grid.GetParentItem(); } catch { }
                if (owner != null)
                {
                    WarnNotHole("它属于物品「" + owner.identifier + "」");
                    return null;
                }

                // 形状校验：原版破洞初始就是 2×2（EmporiumEntry.Start:276 `new GameGridInventory(2,2)`），
                // 我们自己设完之后是 4×4。**别的形状说明这个格子已经被换掉了**
                // （反馈：装了「电子产品拓展 / Electronics Expansion」之后，肖申克改到的是它
                //   维修工作台的工具栏位，墙洞没变、工具槽还多出一个持久词条）。
                // 那种情况下宁可什么都不做，也不去改别人的机器格。
                try
                {
                    var shape = grid.inventoryShape;
                    if (shape != null)
                    {
                        int w = shape.width, h = shape.height;
                        bool isVanilla = w <= 2 && h <= 2;
                        bool isOurs = w == HoleSize && h == HoleSize;
                        LogOnceShape(w, h, fromWindow);

                        // ⚠ 2026-12-14 玩家：「肖申克的救赎貌似把仓库也视为展示柜了」。
                        //   墙洞是 2×2（原版）/ 4×4（我们放大后），老档最多见过 3×5。
                        //   而 `backInvinvElement`（仓库/后仓）是 18×4 这种大格子。
                        //   以前 `fromWindow` 这条**完全跳过形状校验**（理由是「hiddenWindow.child 是权威来源」），
                        //   可一旦某个 mod 把别的窗口接到 `hiddenWindow`（或重挂它），
                        //   我们就会把仓库那种大格子当成墙洞去 SetShape / 当成陈列品统计 ——
                        //   表现就是「仓库被当成展示柜」。这里加一条**尺寸上限**守住：
                        //   超过墙洞可能出现的尺寸，一律不认。
                        if (w > HoleSize + 2 || h > HoleSize + 2)
                        {
                            // 这条必须是真警告：玩家侧能看到、我们也能从日志定位是哪个格被误认
                            Debug.LogWarning(Plugin.LogTag + " 肖申克：候选墙洞格子是 " + w + "×" + h
                                             + "（来源=" + (fromWindow ? "hiddenWindow.child" : "hiddenElement 字段")
                                             + "），比墙洞大太多，判定不是墙洞、本次不碰它");
                            _warnedNotHole = true;
                            return null;
                        }
                        // 只有回退到 `hiddenElement` 字段时才严格按形状把关（那个对象可能已被别的 mod 换掉）
                        if (!fromWindow && !isVanilla && !isOurs)
                        {
                            WarnNotHole("它的形状是 " + w + "×" + h + "，既不是原版 2×2 也不是我们的 "
                                        + HoleSize + "×" + HoleSize);
                            return null;
                        }
                    }
                }
                catch { }

                return grid;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：取墙洞格子失败 " + e.Message);
                return null;
            }
        }

        internal static void ResizeHole()
        {
            if (!ShouldResize) return;

            // 装了《下城区的救赎》：壁纸后的破洞是它自己的容器（6×8 + 容量 mask），
            // 再对原版 hiddenElement SetShape(4,4) 会把它的布局打乱 → 改成设它的容量。
            if (CompatUndercity.Present())
            {
                CompatUndercity.ApplyHoleCapacity("墙洞特质");
                return;
            }

            try
            {
                var hole = HoleGrid();
                if (hole == null) return;

                hole.SetShape(HoleSize, HoleSize);
                try { EmporiumEntry.Instance?.hiddenWindow?.Validate(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：墙洞设为 " + HoleSize + "×" + HoleSize + "（网格）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：改尺寸失败 " + e.Message);
            }
        }

        /// <summary>
        /// **摘除回滚**：`dsp_shawshank` / `dsp_wall_expansion` 被摘掉后，把墙洞从 4×4 收回原版 2×2，
        /// 并还原被换掉的洞口贴图（我们造的放大图）。调用时特质已经不在了。
        ///
        /// 步骤：
        ///   ① SyncFlags()：按当前特质持有情况重写两个存档标记（此刻都为 0）；
        ///      否则 ShouldResize 还会被残留标记拉成 true，下一次 Start 又把墙洞扩回 4×4；
        ///   ② 另一个墙洞类特质还在（正常互斥，防别的 mod 强塞）→ 保留 4×4，只对账标记；
        ///   ③ 墙洞格 SetShape(2,2) + hiddenWindow.Validate()；只缩「本模组设的 4×4」，
        ///      别的形状不抢（别的 mod 改的，缩了可能打乱它的布局）；
        ///   ④ 缩格后把落在 2×2 外的物品收拢：先在 2×2 里找位，放不下退回玩家背包，
        ///      再不行保留原格（不销毁、不丢，只是暂时不可达）；
        ///   ⑤ 洞口贴图：sr.sprite 若还是 _drawnSprite，换回 _baseSprite，再销毁我们造的图/贴图。
        ///
        /// 《下城区的救赎》兼容：它的墙洞是 6×8 + capacity mask 的自有容器，
        /// CompatUndercity 只提供「容量拉到 16」（且明确不缩容）。这里不碰它的形状/容量，
        /// 只清标记、还原原版贴图；容量回滚需要那边提供缩容 API，本文件无法安全做。
        /// </summary>
        internal static void RestoreForRemoval(string reason)
        {
            // ① 标记对账（内部自带 try/catch；无论有没有特质都调）
            SyncFlags();

            // ② 另一个墙洞类特质还在：它还要 4×4，别和它打架
            if (ShouldResize)
            {
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：摘除（" + (reason ?? "?")
                             + "），但另一个墙洞类特质仍在，墙洞保持 " + HoleSize + "×" + HoleSize);
                return;
            }

            try
            {
                // ⑤ 视觉：不管格子形状有没有动，先把我们画的放大图还原
                RestoreHoleVisual();

                if (CompatUndercity.Present())
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：已摘除（" + reason
                                 + "），检测到《下城区的救赎》：不碰它的破洞容器形状/容量，只清标记");
                    return;
                }

                var hole = HoleGrid();
                if (hole == null || hole.inventoryShape == null) return;

                int w = hole.inventoryShape.width;
                int h = hole.inventoryShape.height;
                if (w == 2 && h == 2)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：已摘除，墙洞本来就是原版 2×2（" + reason + "）");
                    return;
                }
                if (w != HoleSize || h != HoleSize)
                {
                    // 不是我们设的 4×4：多半别的 mod 改过，保守不缩
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：已摘除，但墙洞形状是 " + w + "×" + h
                                     + "（不是本模组设的 " + HoleSize + "×" + HoleSize + "），保守不缩");
                    return;
                }

                hole.SetShape(2, 2);
                try { EmporiumEntry.Instance?.hiddenWindow?.Validate(); } catch { }

                // ④ 缩格后收拢越界物品：先在 2×2 里找位；放不下再退回玩家背包；再不行保留原格。
                int moved = 0, returned = 0, stranded = 0;
                try
                {
                    var direct = hole.childItems;
                    if (direct != null)
                    {
                        int hw = hole.inventoryShape.width, hh = hole.inventoryShape.height;
                        foreach (var item in direct)
                        {
                            try
                            {
                                if (item == null || item.parentInventory != hole) continue;
                                if (FitsInside(item.modifiedShape, hw, hh)) continue;

                                int leftover = -1;
                                try { leftover = GraphUtils.TryAcceptAll(hole, item); } catch { }
                                if (leftover == 0) { moved++; continue; }

                                // ⚠ 不用 GraphUtils.EmporiumTryAdd(item)：它放不下时会 DestroyIfUnplaced 销毁物品。
                                bool back = false;
                                try
                                {
                                    var e = EmporiumEntry.Instance;
                                    if (e != null)
                                    {
                                        e.TryAddToPlayerInv(item);
                                        back = item.parentInventory != hole;
                                        if (!back)
                                        {
                                            // 原版 TryAddToPlayerInv 是单件 TryAccept；整叠再试一次（放不下不销毁）
                                            var targets = new GameInventory[]
                                            {
                                                e.backInvinvElement, e.invElement, e.showcaseElement
                                            };
                                            for (int t = 0; t < targets.Length && !back; t++)
                                            {
                                                if (targets[t] == null) continue;
                                                try { GraphUtils.TryAcceptAll(targets[t], item); } catch { }
                                                back = item.parentInventory != hole;
                                            }
                                        }
                                    }
                                }
                                catch { }
                                if (back) { returned++; continue; }

                                stranded++;
                                Debug.LogWarning(Plugin.LogTag + " 肖申克：墙洞缩回 2×2 时物品 " + SafeId(item)
                                                 + " 找不到空位，已保留在原格 —— 不会丢失，只是暂时不可达");
                            }
                            catch (Exception e)
                            {
                                Debug.LogWarning(Plugin.LogTag + " 肖申克：收拢墙洞越界物品失败 " + e.Message);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：收拢墙洞越界物品失败 " + e.Message);
                }

                DiagSwitch.Log(Plugin.LogTag + " 肖申克：已摘除（" + reason + "），墙洞 "
                             + HoleSize + "×" + HoleSize + " → 2×2"
                             + (moved > 0 ? "，2×2 内收拢 " + moved + " 件" : "")
                             + (returned > 0 ? "，退回玩家背包 " + returned + " 件" : "")
                             + (stranded > 0 ? "，" + stranded + " 件暂时不可达（见 WARN）" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：摘除还原墙洞失败 " + e.Message);
            }
        }

        /// <summary>
        /// 还原洞口贴图：GrowHoleVisual 把 HiddenSpace 渲染器的 sprite 换成了我们造的放大图。
        /// 只有在 sr.sprite 还是我们那张图时才换回缓存的原版底图；绝不销毁 _baseSprite/_baseTex。
        /// 缓存的 _basePx 保留：特质以后再加回来时 GrowHoleVisual 还能从原版像素重画。
        /// </summary>
        private static void RestoreHoleVisual()
        {
            try
            {
                var drawn = _drawnSprite;
                var drawnTex = _drawnTex;
                if (drawn != null)
                {
                    var sr = FindHoleRenderer();
                    if (sr != null && sr.sprite == drawn)
                    {
                        if (_baseSprite != null) sr.sprite = _baseSprite;
                        else Debug.LogWarning(Plugin.LogTag + " 肖申克：找不到原始洞口贴图，无法还原显示");
                    }
                }

                _drawnSprite = null;
                _drawnTex = null;
                _holeSr = null;

                // 只销毁我们自己造的图/贴图；原版底图 _baseSprite/_baseTex 是游戏资产，绝不能动。
                if (drawn != null && !ReferenceEquals(drawn, _baseSprite))
                    UnityEngine.Object.Destroy(drawn);
                if (drawnTex != null && !ReferenceEquals(drawnTex, _baseTex))
                    UnityEngine.Object.Destroy(drawnTex);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：还原洞口贴图失败 " + e.Message);
            }
        }

        /// <summary>物品形状是否整个落在 width × height 的网格内（口径同 HugeStorage.FitsInside）。</summary>
        private static bool FitsInside(GridShape shape, int width, int height)
        {
            if (shape == null) return true;
            return shape.minX >= 0 && shape.minY >= 0 && shape.maxX < width && shape.maxY < height;
        }

        private static string SafeId(GameItem item)
        {
            try { if (item != null && !string.IsNullOrEmpty(item.identifier)) return item.identifier; } catch { }
            return "?";
        }

        // ---------------------------------------------------------------- 墙洞视觉：把洞口的像素放大 2 倍
        // 上一版用「按隐藏格窗口左上角缩放整个节点」，实测把洞口挪没了：窗口在开局时还没布局
        // （GetWorldCorners 四个角都是同一个点、rect=0×0），支点算错 → 整张图被甩到画面外。
        //
        // 现在改成只在**贴图内部**动手，完全不动节点变换（位置/缩放/尺寸一律保持原样）：
        //   1. 读 hidden_space 的像素；
        //   2. 找出「洞」的那块像素的包围盒（不透明占少数就取不透明块，占多数就取透明块）；
        //   3. 复制一张纹理，在洞中心按 2 倍边长铺上洞的颜色（不透明洞=铺洞色，透明洞=铺透明）；
        //   4. 用同样的 rect / pivot / ppu 建新 Sprite 赋给同一个 renderer。
        // 这样洞口一定还在原位，只是变大 2 倍（2 格 → 4 格）。
        private static SpriteRenderer _holeSr;

        // 原始底图缓存：第一次跑的时候把「原版 hidden_space」的像素存下来，之后每次都从它重算、重画。
        // 否则第二次会读到自己画过的那张（洞口已经放大过），包围盒每轮翻一倍 —— 之前「越画越大」就是这么来的。
        private static Sprite _baseSprite;
        private static Texture2D _baseTex;
        private static Color32[] _basePx;

        // 我们自己造出来的那张「放大洞口」图和它的贴图 —— 换新的时候必须销毁旧的。
        // 玩家反馈（2026-11-12，Execcosmoflips）：这个效果每次执行都 `new Texture2D(960×540)` = 2 MB，
        // 但**成功路径从不销毁旧纹理**，只会在失败分支销毁 → 实测重编码 80 次 ≈ 158 MB 显存泄漏，
        // 伴随 14 次 5~7.6 秒的卡顿。所以这里两件事：
        //   ① 已经画过就直接返回（`sr.sprite` 还是我们那张图 = 没事可做，不再重编码）；
        //   ② 真要重画时，把上一张我们造的 sprite + texture 销毁掉。
        private static Sprite _drawnSprite;
        private static Texture2D _drawnTex;
        private static int _rebuilds;

        internal static void GrowHoleVisual()
        {
            // 《下城区的救赎》用自己的破洞贴图与遮罩，原版墙洞的放大没有意义
            if (CompatUndercity.Present()) return;
            if (!ShouldResize) return;
            try
            {
                var sr = FindHoleRenderer();
                if (sr == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 肖申克：没找到洞口渲染器（HiddenSpace / sprite hidden_space）");
                    return;
                }

                // ① 幂等：这张放大图已经挂在渲染器上了 → 什么都不用做。
                //    每天开门都会调到这里，以前每调一次就重编码一张 960×540 的贴图。
                if (_drawnSprite != null && sr.sprite == _drawnSprite) return;

                if (_basePx == null)
                {
                    var sp0 = sr.sprite;
                    if (sp0 == null) { DiagSwitch.Warn(Plugin.LogTag + " 肖申克：洞口 sprite 为空"); return; }
                    _baseSprite = sp0;
                    _baseTex = sp0.texture;
                    if (_baseTex == null) { DiagSwitch.Warn(Plugin.LogTag + " 肖申克：洞口贴图为空"); return; }
                    _basePx = ReadPixelsAnyWay(_baseTex);
                    if (_basePx == null)
                    {
                        _baseSprite = null; _baseTex = null;
                        DiagSwitch.Warn(Plugin.LogTag + " 肖申克：洞口贴图读不出来，跳过放大");
                        return;
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：已缓存原始洞口底图 " + _baseTex.width + "×" + _baseTex.height
                              + "（sprite " + sp0.name + "）");
                }

                var sp = _baseSprite;
                var tex = _baseTex;
                Color32[] px = _basePx;

                int tw = tex.width, th = tex.height;
                var r = sp.rect;
                int rx = Mathf.Clamp(Mathf.RoundToInt(r.x), 0, tw - 1);
                int ry = Mathf.Clamp(Mathf.RoundToInt(r.y), 0, th - 1);
                int rw = Mathf.Clamp(Mathf.RoundToInt(r.width), 1, tw - rx);
                int rh = Mathf.Clamp(Mathf.RoundToInt(r.height), 1, th - ry);

                // 三种口径各算一次包围盒，挑最像「洞」的那个：
                //   A 不透明像素（a ≥ 40）
                //   B 暗像素（a ≥ 32 且亮度 < 95）  ← 洞口是深色的
                //   C 任何非全透明像素（a ≥ 8）
                int aMinX = int.MaxValue, aMinY = int.MaxValue, aMaxX = -1, aMaxY = -1, aCount = 0;
                int bMinX = int.MaxValue, bMinY = int.MaxValue, bMaxX = -1, bMaxY = -1, bCount = 0;
                int cMinX = int.MaxValue, cMinY = int.MaxValue, cMaxX = -1, cMaxY = -1, cCount = 0;
                int total = 0;
                for (int y = ry; y < ry + rh; y++)
                {
                    int row = y * tw;
                    for (int x = rx; x < rx + rw; x++)
                    {
                        var p = px[row + x];
                        total++;
                        if (p.a >= 8)
                        {
                            cCount++;
                            if (x < cMinX) cMinX = x; if (x > cMaxX) cMaxX = x;
                            if (y < cMinY) cMinY = y; if (y > cMaxY) cMaxY = y;
                        }
                        if (p.a >= 40)
                        {
                            aCount++;
                            if (x < aMinX) aMinX = x; if (x > aMaxX) aMaxX = x;
                            if (y < aMinY) aMinY = y; if (y > aMaxY) aMaxY = y;
                        }
                        int lum = (p.r * 299 + p.g * 587 + p.b * 114) / 1000;
                        if (p.a >= 32 && lum < 95)
                        {
                            bCount++;
                            if (x < bMinX) bMinX = x; if (x > bMaxX) bMaxX = x;
                            if (y < bMinY) bMinY = y; if (y > bMaxY) bMaxY = y;
                        }
                    }
                }
                if (total <= 0) { DiagSwitch.Warn(Plugin.LogTag + " 肖申克：洞口 sprite 矩形为空"); return; }

                DiagSwitch.Log(Plugin.LogTag + " 肖申克：口径统计 贴图 " + tw + "×" + th
                          + " | A不透明 " + aCount + "px bbox=" + BoxText(aMinX, aMinY, aMaxX, aMaxY)
                          + " | B暗块 " + bCount + "px bbox=" + BoxText(bMinX, bMinY, bMaxX, bMaxY)
                          + " | C非全透明 " + cCount + "px bbox=" + BoxText(cMinX, cMinY, cMaxX, cMaxY));

                // 优先用暗块（洞口），其次不透明块
                bool holeIsOpaque = bMaxX < 0;
                int minX = holeIsOpaque ? aMinX : bMinX;
                int minY = holeIsOpaque ? aMinY : bMinY;
                int maxX = holeIsOpaque ? aMaxX : bMaxX;
                int maxY = holeIsOpaque ? aMaxY : bMaxY;
                if (maxX < 0 || maxY < 0) { DiagSwitch.Warn(Plugin.LogTag + " 肖申克：找不到洞口像素"); return; }

                int cw = maxX - minX + 1, ch = maxY - minY + 1;
                int cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
                Color32 holeColor = px[cy * tw + cx];

                DiagSwitch.Log(Plugin.LogTag + " 肖申克：洞口像素 rect=(" + minX + "," + minY + ") " + cw + "×" + ch
                          + " 取" + (holeIsOpaque ? "不透明块" : "暗块") + " color=" + holeColor);

                // ② 用碰撞体（BoxCollider2D.bounds）定位，替代「暗块包围盒」的像素猜测。
                //    依据：经验库 #27 —— 场景里的 SpriteRenderer.bounds 往往就是整面墙（9.6×5.4 ≈ 相机视野），
                //    而真正的可交互区域在 BoxCollider2D 上。碰撞体拿到的是 2×2 隐格那块，再按 ×2 + 右/下移 1 格扩成 4×4。
                bool colliderOk = TryGetColliderPixelRect(sr, sp, out int colX0, out int colY0, out int colW, out int colH, out string colWho) && colW <= cw * 1.8 && colH <= ch * 1.8 && colW >= cw * 0.5 && colH >= ch * 0.5;
                if (colliderOk)
                {
                    cw = colW; ch = colH;
                    minX = colX0; minY = colY0;
                    cx = colX0 + colW / 2; cy = colY0 + colH / 2;
                    holeColor = px[Mathf.Clamp(cy, ry, ry + rh - 1) * tw + Mathf.Clamp(cx, rx, rx + rw - 1)];
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：改用碰撞体定位 2×2 区 " + cw + "×" + ch
                              + " @(" + minX + "," + minY + ")（来源 " + colWho + "）");
                }
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：没找到可用碰撞体，仍用暗块包围盒");
                }

                // 复制纹理，以洞中心为心铺一块真正 2 倍边长（2cw × 2ch）的洞色。
                // 隐藏格 2×2 → 4×4 是从**左上角**往右、往下长的，新格子中心比洞口原中心
                // 右移、下移各 1 格；所以洞口也要跟着右移 1 格、下移 1 格才对齐
                // （贴图坐标 y 向上，屏幕"下"= y 减小）。
                // 格宽：洞口贴图本来就盖着 2×2 的暗格，所以 1 格 ≈ 洞宽/2；
                // 取两个方向的较大值，保证铺出来是正方形 4×4（洞口纵向会被渐变吃掉几像素）。
                int cell = Mathf.Max(1, Mathf.Max(cw, ch) / 2);
                int blockSize = Mathf.Max(4, cell * HoleSize - HoleShrinkPixels);
                int shiftX = cell * HoleShiftCells;
                int shiftY = cell * HoleShiftCells;

                var dst = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                dst.SetPixels32(px);
                int filled = 0;
                int halfBlock = blockSize / 2;
                int width = Mathf.Max(4, blockSize - HoleTrimRightPixels);
                int left = cx - halfBlock + shiftX;          // 左边缘固定
                int top = cy + halfBlock - shiftY;           // 循环用开区间上界
                int bottom = cy - halfBlock - shiftY;        // 下界
                int blockH = top - bottom;

                // 优先用「隐藏格窗口的世界矩形」反推 4×4 到底占多少像素 —— 这才是真正的 4 格，
                // 上面的暗块包围盒只是估算（洞口贴图会被墙的渐变吃掉几像素，容易算大）。
                if (TryGetWindowPixelRect(sr, sp, tex, out int wx0, out int wy0, out int ww, out int wh))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：按隐藏格窗口算出 4×4 像素区 "
                              + ww + "×" + wh + " @(" + wx0 + "," + wy0 + ")，估算值是 " + width + "×" + blockH);
                    left = wx0; bottom = wy0; width = ww; blockH = wh; top = bottom + blockH;
                }
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：窗口矩形不可用，退回暗块估算 " + width + "×" + blockH);
                }

                // 展示柜贴图：4×4 方块里铺展示柜的内部背景，边框则**往外扩 framePx 像素**画一圈
                // （边框不占格子内部；原版那圈展示柜粗框太笨重，这里按 owner 要求外扩 4 像素）
                var skin = GetShowcaseSkin();
                int skinned = 0;
                const int framePx = 4;                       // 边框外扩宽度（像素）
                int ox0 = left - framePx, oy0 = bottom - framePx;
                int ow = width + framePx * 2, oh = blockH + framePx * 2;
                for (int y = oy0; y < oy0 + oh; y++)
                {
                    if (y < ry || y >= ry + rh || y < 0 || y >= th) continue;
                    int row = y * tw;
                    for (int x = ox0; x < ox0 + ow; x++)
                    {
                        if (x < rx || x >= rx + rw || x < 0 || x >= tw) continue;

                        bool inside = (x >= left && x < left + width && y >= bottom && y < top);
                        var color = holeColor;
                        if (skin != null)
                        {
                            if (!inside)
                            {
                                color = skin.frameColor;                 // 外扩的边框
                                skinned++;
                            }
                            else
                            {
                                float u = (width <= 1) ? 0f : (x - left) / (float)(width - 1);
                                float v = (blockH <= 1) ? 0f : (y - bottom) / (float)(blockH - 1);
                                int sx = skin.ix + Mathf.Clamp(Mathf.RoundToInt(u * (skin.iw - 1)), 0, skin.iw - 1);
                                int sy = skin.iy + Mathf.Clamp(Mathf.RoundToInt(v * (skin.ih - 1)), 0, skin.ih - 1);
                                var p = skin.px[sy * skin.w + sx];
                                if (p.a >= 8) { color = p; skinned++; }
                            }
                        }

                        dst.SetPixel(x, y, color);
                        filled++;
                    }
                }
                if (filled <= 0) { DiagSwitch.Warn(Plugin.LogTag + " 肖申克：放大区域落在 sprite 外，放弃"); UnityEngine.Object.Destroy(dst); return; }
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：方块里贴展示柜贴图的像素 " + skinned + " / " + filled
                          + (skin == null ? "（没拿到展示柜贴图，用洞口底色）"
                                          : "（贴图 " + skin.name + " 内部 " + skin.iw + "×" + skin.ih
                                            + "，边框外扩 " + framePx + "px 色 " + skin.frameColor + "）"));

                dst.filterMode = tex.filterMode;
                dst.wrapMode = tex.wrapMode;
                dst.Apply(false, false);


                var newSprite = Sprite.Create(dst, r,
                    new Vector2(sp.pivot.x / r.width, sp.pivot.y / r.height),
                    sp.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                newSprite.name = sp.name + "_dsp2x";

                _holeSr = sr;
                sr.sprite = newSprite;

                // ② 把上一张「我们自己造的」图销毁掉（原版底图 _baseSprite/_baseTex 绝对不能动）。
                //    顺序：先把新图挂上去，再销毁旧的，避免中间出现空 sprite 的帧。
                var oldSprite = _drawnSprite;
                var oldTex = _drawnTex;
                _drawnSprite = newSprite;
                _drawnTex = dst;
                try
                {
                    if (oldSprite != null && !ReferenceEquals(oldSprite, _baseSprite))
                        UnityEngine.Object.Destroy(oldSprite);
                    if (oldTex != null && !ReferenceEquals(oldTex, _baseTex))
                        UnityEngine.Object.Destroy(oldTex);
                }
                catch (Exception de) { Warn("销毁旧洞口贴图失败 " + de.Message); }

                _rebuilds++;
                if (_rebuilds > 12)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 肖申克：本次会话第 " + _rebuilds
                                     + " 次重建洞口贴图（每次 960×540 = 2 MB，旧图已销毁）。次数异常多，"
                                     + "说明有东西在反复把洞口 sprite 重置回原图，值得查一下。");
                }

    
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：洞口已放大（" + cw + "×" + ch + " → "
                          + (cw * 2) + "×" + (ch * 2) + " 像素 → 铺 " + width + "×" + blockSize + " 方块（右边已切 " + HoleTrimRightPixels + "px），右移 " + shiftX + " / 下移 " + shiftY + " px（= " + HoleShiftCells + " 格），填 " + filled + " px）");            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：放大洞口失败 " + e);
            }
        }

        private static string BoxText(int minX, int minY, int maxX, int maxY)
        {
            if (maxX < 0 || maxY < 0) return "无";
            return "(" + minX + "," + minY + ")-(" + maxX + "," + maxY + ") "
                   + (maxX - minX + 1) + "×" + (maxY - minY + 1);
        }
        /// <summary>
        /// 用 BoxCollider2D.bounds 反推「2×2 隐格」在洞口贴图上的像素矩形。
        /// 经验库 #27：场景里的 SpriteRenderer.bounds 常常就是整面墙（≈ 相机视野 9.6×5.4），
        /// 真正的可交互区域挂在 BoxCollider2D 上，所以用它才准。
        /// 会在洞口对象自身/子物体/父物体以及海报对象上找碰撞体，取第一个尺寸合理的。
        /// </summary>
        private static bool TryGetColliderPixelRect(SpriteRenderer sr, Sprite sp,
                                                    out int px0, out int py0, out int pw, out int ph, out string who)
        {
            px0 = 0; py0 = 0; pw = 0; ph = 0; who = null;
            try
            {
                if (sr == null || sp == null) return false;
                var b = sr.bounds;
                if (b.size.x <= 0.001f || b.size.y <= 0.001f) return false;
                float bx = b.center.x - b.extents.x, by = b.center.y - b.extents.y;
                var r = sp.rect;

                var list = new List<Collider2D>();
                CollectColliders(sr.gameObject, list, 2);                       // 洞口自身 + 子 + 上两级
                var poster = StorePoster.Instance;
                if (poster != null) CollectColliders(poster.gameObject, list, 1); // 海报

                foreach (var c in list)
                {
                    if (c == null || !c.enabled) continue;
                    var cb = c.bounds;
                    if (cb.size.x <= 0.001f || cb.size.y <= 0.001f) continue;

                    float u0 = (cb.min.x - bx) / b.size.x;
                    float u1 = (cb.max.x - bx) / b.size.x;
                    float v0 = (cb.min.y - by) / b.size.y;
                    float v1 = (cb.max.y - by) / b.size.y;
                    if (u1 <= 0f || u0 >= 1f || v1 <= 0f || v0 >= 1f) continue;   // 完全在图外

                    int x0 = Mathf.RoundToInt(r.x + Mathf.Clamp01(u0) * r.width);
                    int x1 = Mathf.RoundToInt(r.x + Mathf.Clamp01(u1) * r.width);
                    int y0 = Mathf.RoundToInt(r.y + Mathf.Clamp01(v0) * r.height);
                    int y1 = Mathf.RoundToInt(r.y + Mathf.Clamp01(v1) * r.height);
                    int w = Mathf.Abs(x1 - x0), h = Mathf.Abs(y1 - y0);
                    if (w < 8 || h < 8) continue;                                  // 太小，多半不是洞

                    float aspect = w / (float)h;
                    if (aspect < 0.4f || aspect > 2.5f) continue;                  // 隐格是方的，太狭长的不采纳

                    px0 = Mathf.Min(x0, x1); py0 = Mathf.Min(y0, y1); pw = w; ph = h;
                    who = c.GetType().Name + "@" + c.gameObject.name
                          + " size=" + cb.size.x.ToString("0.000") + "×" + cb.size.y.ToString("0.000");
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：碰撞体 " + who + " → 像素 " + pw + "×" + ph
                              + " @(" + px0 + "," + py0 + ")  世界 " + cb.size.x.ToString("0.00") + "×" + cb.size.y.ToString("0.00")
                              + " / 渲染器 " + b.size.x.ToString("0.00") + "×" + b.size.y.ToString("0.00"));
                    return true;
                }
            }
            catch (Exception e)
            {
                Warn("碰撞体定位失败 " + e.Message);
            }
            return false;
        }

        private static void CollectColliders(GameObject root, List<Collider2D> list, int upLevels)
        {
            if (root == null) return;
            try
            {
                foreach (var c in root.GetComponents<Collider2D>()) if (c != null) list.Add(c);
                foreach (var c in root.GetComponentsInChildren<Collider2D>(true)) if (c != null) list.Add(c);
                var t = root.transform.parent;
                for (int i = 0; i < upLevels && t != null; i++, t = t.parent)
                {
                    foreach (var c in t.GetComponents<Collider2D>()) if (c != null) list.Add(c);
                }
            }
            catch { }
        }
        /// <summary>
        /// 用隐藏格窗口的世界矩形反推「4×4 在洞口贴图上占多少像素」。
        /// 洞口渲染器是一整张 960×540 的墙，窗口的世界宽高比上渲染器的世界 bounds，
        /// 再按 sprite.rect 折算到像素，才是真正那 4 格的范围（暗块包围盒只是估算）。
        /// </summary>
        private static bool TryGetWindowPixelRect(SpriteRenderer sr, Sprite sp, Texture2D tex,
                                                  out int x0, out int y0, out int w, out int h)
        {
            x0 = 0; y0 = 0; w = 0; h = 0;
            try
            {
                var rt = EmporiumEntry.Instance?.hiddenWindow?.rectTransform;
                if (rt == null || sr == null || sp == null || tex == null) return false;

                var corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                Vector3 bmin = corners[0], bmax = corners[2];
                float fw = bmax.x - bmin.x, fh = bmax.y - bmin.y;
                if (Mathf.Abs(fw) < 0.001f || Mathf.Abs(fh) < 0.001f) return false;

                var b = sr.bounds;
                if (b.size.x <= 0.001f || b.size.y <= 0.001f) return false;
                float bx = b.center.x - b.extents.x, by = b.center.y - b.extents.y;

                float u0 = (bmin.x - bx) / b.size.x;
                float u1 = (bmax.x - bx) / b.size.x;
                float v0 = (bmin.y - by) / b.size.y;
                float v1 = (bmax.y - by) / b.size.y;
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：窗口世界 " + fw.ToString("0.00") + "×" + fh.ToString("0.00")
                          + " / 渲染器世界 " + b.size.x.ToString("0.00") + "×" + b.size.y.ToString("0.00")
                          + " → u " + u0.ToString("0.000") + "~" + u1.ToString("0.000")
                          + " v " + v0.ToString("0.000") + "~" + v1.ToString("0.000"));

                var r = sp.rect;
                int px0 = Mathf.RoundToInt(r.x + Mathf.Clamp01(Mathf.Min(u0, u1)) * r.width);
                int px1 = Mathf.RoundToInt(r.x + Mathf.Clamp01(Mathf.Max(u0, u1)) * r.width);
                int py0 = Mathf.RoundToInt(r.y + Mathf.Clamp01(Mathf.Min(v0, v1)) * r.height);
                int py1 = Mathf.RoundToInt(r.y + Mathf.Clamp01(Mathf.Max(v0, v1)) * r.height);

                int ww = Mathf.Abs(px1 - px0), hh = Mathf.Abs(py1 - py0);
                if (ww < 4 || hh < 4) return false;

                x0 = Mathf.Min(px0, px1); y0 = Mathf.Min(py0, py1); w = ww; h = hh;
                return true;
            }
            catch (Exception e)
            {
                Warn("换算窗口像素区失败 " + e.Message);
                return false;
            }
        }
        private static SpriteRenderer FindHoleRenderer()
        {
            try
            {
                var poster = StorePoster.Instance;
                if (poster != null && poster.transform.parent != null)
                {
                    var parent = poster.transform.parent;
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        var c = parent.GetChild(i);
                        if (c.name.IndexOf("HiddenSpace", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var sr = c.GetComponent<SpriteRenderer>();
                        if (sr != null) return sr;
                    }
                }
            }
            catch { }

            try
            {
                foreach (var sr in UnityEngine.Object.FindObjectsOfType<SpriteRenderer>())
                {
                    if (sr == null || sr.sprite == null || sr.sprite.name == null) continue;
                    if (sr.sprite.name.IndexOf("hidden_space", StringComparison.OrdinalIgnoreCase) >= 0) return sr;
                }
            }
            catch { }
            return null;
        }

        /// <summary>读贴图像素：先直读；不可读就走 Graphics.Blit + ReadPixels 回读。</summary>
        private static Color32[] ReadPixelsAnyWay(Texture2D tex)
        {
            try { return tex.GetPixels32(); }
            catch (Exception e) { DiagSwitch.Log(Plugin.LogTag + " 肖申克：贴图直读失败，改走 RenderTexture（" + e.Message + "）"); }

            RenderTexture rt = null;
            RenderTexture prev = null;
            Texture2D readback = null;
            try
            {
                rt = RenderTexture.GetTemporary(tex.width, tex.height, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(tex, rt);
                prev = RenderTexture.active;
                RenderTexture.active = rt;

                readback = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                readback.Apply();
                return readback.GetPixels32();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：RenderTexture 回读失败 " + e.Message);
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (readback != null) UnityEngine.Object.Destroy(readback);
            }
        }
        // ---------------------------------------------------------------- ① 场景加载时就建成 4×4
        [HarmonyPatch(typeof(EmporiumEntry), "Start")]
        internal static class StartPatch
        {
            private static void Postfix()
            {
                if (ShouldResize)
                {
                    ResizeHole();
                    GrowHoleVisual();
                }
                ApplyShowcaseSkin();
            }
        }

        // ---------------------------------------------------------------- ② 视为展示柜：把展示柜那张画面画进墙洞
        // 展示柜的真实画面是 StoreUIManager.showcaseRenderer（世界空间 SpriteRenderer，960×540 整屏叠图），
        // 王尔德两个「展示柜扩建」升级就是换它的图：
        //     OnDisplayCaseUpgradeI()  → showcaseRenderer.sprite = showcaseMedium;  (7×5 → 8×6)
        //     OnDisplayCaseUpgradeII() → showcaseRenderer.sprite = showcaseLarge;   (→ 9×7)
        //
        // 但 HiddenSpace 的渲染器本身就是一整张 960×540 的墙（洞口只是其中 34×38 的一块），
        // 直接把 sprite 换掉＝整面墙都变展示柜，而且它还会被墙挡住 —— 实测玩家看不到变化。
        // 所以改成跟 GrowHoleVisual 同一套做法：把展示柜整屏图里「非透明包围盒」那一块，
        // 缩放着画进洞口那块像素里。这样贴图一定跟着 4×4 方块走，不会被挡。
        internal sealed class ShowcaseSkin
        {
            internal Color32[] px;
            internal int w, h;      // 源贴图尺寸
            internal int bx, by;    // 包围盒左下角（整张展示柜画面）
            internal int bw, bh;    // 包围盒尺寸
            internal int ix, iy;    // 内部区域（抠掉原版那圈粗边框之后）
            internal int iw, ih;
            internal Color32 frameColor;   // 原版边框的代表色
            internal string name;
        }

        private static ShowcaseSkin _skin;
        private static bool _skinTried;

        internal static ShowcaseSkin GetShowcaseSkin()
        {
            if (_skinTried) return _skin;
            _skinTried = true;
            try
            {
                Sprite sp = null;
                string from = "";
                var ui = StoreUIManager.Instance;
                if (ui != null && ui.showcaseRenderer != null && ui.showcaseRenderer.sprite != null)
                {
                    sp = ui.showcaseRenderer.sprite; from = "showcaseRenderer";
                }
                if (sp == null)
                {
                    sp = FindShowcaseSprite();
                    if (sp != null) from = "场景扫描";
                }
                if (sp == null)
                {
                    Warn("没拿到展示柜 sprite，墙洞保持原洞口色");
                    return null;
                }

                var tex = sp.texture;
                if (tex == null) { Warn("展示柜 sprite 没有贴图"); return null; }

                var raw = ReadPixelsAnyWay(tex);
                if (raw == null) { Warn("展示柜贴图读不出来"); return null; }

                int tw = tex.width, th = tex.height;
                var r = sp.rect;
                int rx = Mathf.Clamp(Mathf.RoundToInt(r.x), 0, tw - 1);
                int ry2 = Mathf.Clamp(Mathf.RoundToInt(r.y), 0, th - 1);
                int rw = Mathf.Clamp(Mathf.RoundToInt(r.width), 1, tw - rx);
                int rh = Mathf.Clamp(Mathf.RoundToInt(r.height), 1, th - ry2);

                // 包围盒 = sprite 矩形里非全透明的部分（展示柜整屏图四周是透明的）
                int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
                for (int y = ry2; y < ry2 + rh; y++)
                {
                    int row = y * tw;
                    for (int x = rx; x < rx + rw; x++)
                    {
                        if (raw[row + x].a < 8) continue;
                        count++;
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
                if (maxX < 0)
                {
                    minX = rx; minY = ry2; maxX = rx + rw - 1; maxY = ry2 + rh - 1;
                    Warn("展示柜贴图整张透明，退回整张 sprite 矩形");
                }

                int bw = maxX - minX + 1, bh = maxY - minY + 1;
                // 原版那圈边框很粗：按短边的 18% 往里收，剩下的就是内部区域（保存背景/纹理）
                int inset = Mathf.Max(3, Mathf.RoundToInt(Mathf.Min(bw, bh) * 0.18f));
                int ix = minX + inset, iy = minY + inset;
                int iw = Mathf.Max(2, bw - inset * 2), ih = Mathf.Max(2, bh - inset * 2);

                // 边框代表色：从包围盒最外两圈取平均（就是原版那圈金属框的颜色）
                long fr = 0, fg = 0, fb = 0; int fn = 0;
                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * tw;
                    for (int x = minX; x <= maxX; x++)
                    {
                        int e = Mathf.Min(Mathf.Min(x - minX, maxX - x), Mathf.Min(y - minY, maxY - y));
                        if (e > 1) continue;
                        var q = raw[row + x];
                        if (q.a < 8) continue;
                        fr += q.r; fg += q.g; fb += q.b; fn++;
                    }
                }
                Color32 frameColor = fn > 0
                    ? new Color32((byte)(fr / fn), (byte)(fg / fn), (byte)(fb / fn), 255)
                    : new Color32(72, 60, 78, 255);

                _skin = new ShowcaseSkin
                {
                    px = raw,
                    w = tw,
                    h = th,
                    bx = minX,
                    by = minY,
                    bw = bw,
                    bh = bh,
                    ix = ix,
                    iy = iy,
                    iw = iw,
                    ih = ih,
                    frameColor = frameColor,
                    name = sp.name
                };
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：展示柜贴图 " + sp.name + "[" + from + "] 贴图 " + tw + "×" + th
                          + "，非透明包围盒 " + bw + "×" + bh + " @(" + minX + "," + minY + ")，内部 " + iw + "×" + ih + "，边框色 " + frameColor + "，不透明像素 " + count);
            }
            catch (Exception e)
            {
                Warn("取展示柜贴图失败 " + e);
            }
            return _skin;
        }

        /// <summary>每天开门时补一次：重置缓存再重画（幂等，失败也能下一轮再来）。</summary>
        internal static void ApplyShowcaseSkin()
        {
            // 《下城区的救赎》用自己的破洞贴图，「当成展示柜」只走 ShowcaseHelper 那几条补丁，
            // 不再改原版墙洞的皮肤（改了会和它的壁纸/遮罩打架）
            if (CompatUndercity.Present()) return;
            if (!ShouldApply) return;
            GrowHoleVisual();
        }

        private static void Warn(string msg) => DiagSwitch.Warn(Plugin.LogTag + " 肖申克：" + msg);

        /// <summary>场景里扫一张名字像展示柜的 sprite（showcaseRenderer 拿不到时的兜底）。</summary>
        private static Sprite FindShowcaseSprite()
        {
            try
            {
                foreach (var r in UnityEngine.Object.FindObjectsOfType<SpriteRenderer>())
                {
                    if (r == null || r.sprite == null || r.sprite.name == null) continue;
                    var n = r.sprite.name.ToLowerInvariant();
                    if (n.Contains("display_case") || n.Contains("displaycase") || n.Contains("showcase"))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 肖申克：扫描到展示柜 sprite = " + r.sprite.name
                                  + "（对象 " + r.gameObject.name + "）");
                        return r.sprite;
                    }
                }
            }
            catch { }
            return null;
        }
        // ---------------------------------------------------------------- ② 视为展示柜：洞里的东西也算陈列品
        // 原版 `ShowcaseHelper.GetDisplayCaseType()` 只看 `showcaseElement.childItems`，
        // 算出 typesByValue 再按 `GetShowcaseTypeVisitorCount()` 取前 N 个类型。
        //
        // 早先这里是 **Prefix 整个替换**结果（自己重算一遍再 return false），
        // 装了「电子产品拓展 / Electronics Expansion」这类同样会碰展示柜的 mod 之后，
        // 我们的替换会把它/原版的结果顶掉，表现成"墙洞没效果、工作台那边多出个工具词条"。
        // 现在改成 **后置追加**：先让原版（和其它 mod）算完，我们只把「墙洞里、展示柜里没有」
        // 的那几种类型补进去，永远不清空别人的结果。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetDisplayCaseType))]
        internal static class DisplayCaseTypePatch
        {
            private static void Postfix(ref List<string> __result)
            {
                try
                {
                    if (!Active) return;
                    var entry = EmporiumEntry.Instance;
                    if (entry?.showcaseElement == null) return;
                    if (PlayerStore.Instance == null) return;

            var extras = new List<GameItem>();
            var hole = HoleGrid();
            if (hole != null && hole.childItems != null) extras.AddRange(hole.childItems);
            // 装了《下城区的救赎》：真正的洞是它自己的容器，里面东西也要算进来
            if (CompatUndercity.Present()) CompatUndercity.AddCacheContents(extras);
            if (extras.Count == 0) return;

                    var typesByValue = PlayerStore.Instance.GetTypesByValue(extras, TypeHelper.MAJOR_TYPES_LIST);
                    if (typesByValue == null || typesByValue.Count == 0) return;

                    if (__result == null) __result = new List<string>();
                    int limit = PlayerStore.Instance.GetShowcaseTypeVisitorCount();
                    int added = 0;
                    foreach (var kv in typesByValue)
                    {
                        if (__result.Count >= limit) break;
                        if (kv.Value <= 0) continue;
                        if (__result.Contains(kv.Key)) continue;
                        __result.Add(kv.Key);
                        added++;
                    }

                    if (added > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 肖申克：墙洞额外带来 " + added + " 种陈列类型（洞里 "
                                  + extras.Count + " 件，总计 " + __result.Count + "/" + limit + "）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：墙洞陈列类型追加失败（不影响原版结果） " + e.Message);
                }
            }
        }

        /// <summary>
        /// 「展示柜额外吸引一个买家」——按原版展示柜升级的口径实现（owner 2026-12-23：直接抄升级代码）。
        ///
        /// 原版 `PlayerStore.GetShowcaseTypeVisitorCount`（dump `PlayerStore.cs:4172`）就是这两个升级：
        ///     int num = 1;
        ///     if (StoreService.GetBuyReferalService().isUsing) num++;
        ///     if (NetworkUpgrade.IsShowcaseIUnlocked()) { num++; if (isVandalized) num--; }
        ///     if (NetworkUpgrade.IsShowcaseIIUnlocked()) { num++; if (isVandalized) num--; }
        ///     if (isVandalized) num--;
        ///     if (num < 1) num = 1;
        /// 肖申克等于「多解锁一个展示柜升级」：同名后置 `+1`，店被砸时 `-1`（与升级完全同口径），
        /// 其余交给原版的 `Math.Min(访客数, 陈列大类数)` 和 `HandleDisplayCase` 照常处理。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetShowcaseTypeVisitorCount))]
        internal static class ExtraShowcaseVisitorPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    __result += 1;
                    if (store.isVandalized) __result -= 1;
                    if (__result < 1) __result = 1;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HasMerchandise))]
        internal static class HasMerchandisePatch
        {
            private static void Postfix(ref bool __result)
            {
                if (__result || !Active) return;
                try
                {
                    var hidden = HoleGrid();
                    if (hidden == null || hidden.childItems == null) return;
                    foreach (var item in hidden.childItems)
                    {
                        if (item != null && !item.IsTag("SHOWCASE_SPECIAL_ITEM_TAG")) { __result = true; return; }
                    }
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- ③ 盘查时按"海报已拉开"处理
        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.StartInspection))]
        internal static class InspectionPatch
        {
            private static bool _wePulled;

            private static void Prefix()
            {
                _wePulled = false;
                if (!Active) return;

                var poster = StorePoster.Instance;
                if (poster == null || poster.isPulled) return;   // 本来就拉开，不用动

                poster.PullUp(mute: true);
                _wePulled = true;
                DiagSwitch.Log(Plugin.LogTag + " 肖申克：墙洞没有暗格效果，盘查直接搜");
            }

            private static void Postfix()
            {
                if (!_wePulled) return;
                _wePulled = false;

                var poster = StorePoster.Instance;
                if (poster != null && poster.isPulled) poster.PullDown(mute: true);
            }
        }
    }
}


















