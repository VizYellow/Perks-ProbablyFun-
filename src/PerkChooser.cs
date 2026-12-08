using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 雄星壮志的「三选一」弹窗（owner 2026-12-05）：
    /// 每周开始时，从 **3 个候选特质**里选一个。卡面与「选特质界面」同款：
    /// 图标 + 名称 + 点数 + 效果文字，点一张卡选中，再按「选这个」确认。
    ///
    /// 构造完全复用原版那套（反编译核实 NewGamePerksUI.cs:352-402 `BuildSlot`）：
    ///   · `NewGameUIElements.NewRect / NewImage / NewText`（public static，直接调）；
    ///   · 卡框精灵 = `frame.perkSlotNormal`、框色 = `NewGameStyle.PerkColor(type)`；
    ///   · 图标 = `NewGamePerksUI.ResolveIcon(perk)`（private ⇒ 走 `ModReflect.CallStatic`）；
    ///   · 名称/效果 = `perk.GetLocalizedDisplayName()` / `GetLocalizedDescription()`（反编译 StartingPerk.cs:99-111）。
    ///
    /// 宿主：优先挂到选特质界面的 `frame.panel`（那里有 Canvas）；开局界面没开时
    /// 直接挂到 `CustomUIManager` 的顶层 canvas，保证周中也能弹出来。
    /// </summary>
    internal static class PerkChooser
    {
        private static GameObject _root;
        private static GameObject _selfCanvasRoot;   // ③ 兜底自建 Canvas 的根，Close 时一并销毁
        private static StartingPerk _selected;
        private static List<StartingPerk> _candidates = new List<StartingPerk>();
        private static Action<StartingPerk> _onConfirm;

        // 字体兜底缓存（与 PresetWindow.EnsureFontFallback 同一思路）：局内 frame 为 null 时
        // 没有模板可取字体，必须从场景里任意一个 TMP 借，否则 TMP 会安静地渲染成空白。
        private static TMP_FontAsset _fbFont;
        private static Material _fbMat;
        private static Sprite _whiteSprite;

        internal static bool IsOpen
        {
            get { return _root != null; }
        }

        /// <summary>打开三选一窗口。`onConfirm` 在玩家按下确认时回调（传 null 表示玩家取消）。</summary>
        internal static void Open(string title, List<StartingPerk> candidates, Action<StartingPerk> onConfirm)
        {
            try
            {
                Close();
                if (candidates == null || candidates.Count == 0)
                {
                    // 没有候选：直接回调 null，让调用方继续后面的流程
                    if (onConfirm != null) onConfirm(null);
                    return;
                }

                _candidates = new List<StartingPerk>(candidates);
                _onConfirm = onConfirm;
                _selected = null;

                bool center;
                Transform host = FindHost(out center);
                if (host == null)
                {
                    // 连兜底 Canvas 都建不出来（几乎只可能是引擎级异常）：退回第一个候选
                    DiagSwitch.Warn(Plugin.LogTag + " 雄星壮志：找不到可挂载的宿主，跳过三选一（按第一个候选发放）");
                    if (onConfirm != null) onConfirm(_candidates[0]);
                    return;
                }

                Build(host, title);
                DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：三选一窗口已打开（候选 " + _candidates.Count + " 个，宿主 " + host.name + (center ? "，居中挂载" : "，面板坐标") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：三选一窗口打开失败（退回第一个候选）" + e.Message);
                var cb = _onConfirm != null ? _onConfirm : onConfirm;
                var first = _candidates.Count > 0 ? _candidates[0] : (candidates != null && candidates.Count > 0 ? candidates[0] : null);
                try { Close(); } catch { }   // Build 半途失败时别把残窗留在屏上
                try
                {
                    if (cb != null) cb(first);
                }
                catch { }
            }
        }

        /// <summary>
        /// 找宿主（owner 2026-12-06：雄星壮志是**每周开始**触发，那时开局界面早已关闭，
        /// 原来只查 `NewGamePerksUI.frame` + `GetComponentInParent&lt;Canvas&gt;()` 必然拿不到，
        /// 于是静默降级成「直接发第一个候选」——玩家看到的就是「没有三选一」）。
        ///
        /// 顺序：
        ///   ① `frame.panel`：开局选特质界面正好开着（沿用原版面板，坐标即面板左上角）；
        ///   ② `CustomUIManager` / `StoreUIManager` 的 Canvas：
        ///      `GetComponentInParent&lt;Canvas&gt;()` 在 UI 根节点上经常返回 null，所以补
        ///      `GetComponentsInParent&lt;Canvas&gt;(true)`，并退回 `GetLayerRoot("overlay")`
        ///      和 StoreUIManager 的 public Canvas 字段（primary/secondary/additional）；
        ///   ③ 自建 `ScreenSpaceOverlay` Canvas（sortingOrder 32000）：局内保证一定弹得出来的最后一环。
        /// `center` 仅用于诊断日志（区分「原版面板」与「全屏画布」两种宿主），窗口位置已不依赖它：
        /// Build 把 root 铺满宿主做模态遮罩、另建中心锚定的 panel 当底板，两个宿主视觉一致。
        /// </summary>
        private static Transform FindHost(out bool center)
        {
            center = false;

            // ① 开局「选特质」界面正开着：直接挂到它的面板（Build 用面板左上角坐标）
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                if (frame != null && frame.panel != null) return frame.panel;
            }
            catch { }

            // ②a CustomUIManager：先找父级 Canvas，再退回公开的 overlay 根
            //    （`GetLayerRoot("overlay")` 内部会在没有 overlay Canvas 时自建一个，比 GetComponentInParent 可靠）
            try
            {
                var mgr = CustomUIManager.Instance;
                if (mgr != null)
                {
                    Canvas parentCanvas = FindCanvasInParents(mgr.transform);
                    if (parentCanvas != null) { center = true; return parentCanvas.transform; }

                    RectTransform overlayRoot = mgr.GetLayerRoot("overlay");
                    if (overlayRoot != null) { center = true; return overlayRoot; }
                }
            }
            catch { }

            // ②b StoreUIManager：局内一定存在，public Canvas 字段直接可用
            try
            {
                var store = StoreUIManager.Instance;
                if (store != null)
                {
                    Canvas c = FindCanvasInParents(store.transform);
                    if (c == null) c = store.primaryCanvas;
                    if (c == null) c = store.secondaryCanvas;
                    if (c == null) c = store.additionalCanvas;
                    if (c != null) { center = true; return c.transform; }
                }
            }
            catch { }

            // ③ 兜底自建 Canvas：不依赖任何原版界面/prefab，保证局内能弹
            return CreateOverlayCanvas();
        }

        /// <summary>`GetComponentInParent&lt;Canvas&gt;()` 在 UI 根上会漏，改用 `GetComponentsInParent`：
        /// 优先根 Canvas（isRootCanvas），否则取最近的一层（嵌套 Canvas 同样能渲染）。</summary>
        private static Canvas FindCanvasInParents(Transform t)
        {
            if (t == null) return null;
            try
            {
                var canvases = t.GetComponentsInParent<Canvas>(true);
                if (canvases == null || canvases.Length == 0) return null;
                Canvas nearest = null;
                for (int i = 0; i < canvases.Length; i++)
                {
                    var c = canvases[i];
                    if (c == null) continue;
                    if (nearest == null) nearest = c;
                    if (c.isRootCanvas && c.rootCanvas == c) return c;
                }
                return nearest;
            }
            catch { return null; }
        }

        /// <summary>③ 自建全屏 Canvas（ScreenSpaceOverlay + 高 sortingOrder），挂在 DontDestroyOnLoad 根上。
        /// 这是「局内一定能弹出来」的最后一环；Close() 会把这个根一起销毁，不随场景切换泄漏。</summary>
        private static Transform CreateOverlayCanvas()
        {
            GameObject go = null;
            try
            {
                go = new GameObject("dsp_perk_chooser_canvas");
                UnityEngine.Object.DontDestroyOnLoad(go);

                var canvas = go.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32000;   // 压过 CustomUIManager overlay(900) 和游戏各画布

                var scaler = go.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;

                go.AddComponent<GraphicRaycaster>();   // 没有它按钮点不动

                _selfCanvasRoot = go;
                DiagSwitch.Warn(Plugin.LogTag + " 雄星壮志：没有可用的原版 Canvas，改用自建 Overlay Canvas（sortingOrder 32000）");
                return go.transform;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：自建 Canvas 失败 " + e.Message);
                if (go != null)
                {
                    try { UnityEngine.Object.Destroy(go); } catch { }
                }
                return null;
            }
        }

        // ---------------------------------------------------------------------------
        // 布局修复（owner 2026-12-07「雄星壮志 UI 有问题」）：
        //
        // 根因：NewGameUIElements.NewRect → WildNetworkUI.SetRect 会把控件强制成
        //   anchor=(0,1) / pivot=(0,1) / anchoredPosition=(x, -y)
        // 即「左上角锚点：x 从左边缘量、y 从顶边往下量」。而 MakeText / MakeButton 一直
        // 用的是父级中心语义。两套坐标系混在同一个 root 上：卡片按「从 root 左边缘量」摆，
        // 代码却又传了 startX = -totalW/2，整排被推到 root 左边框之外 —— 这就是玩家看到的
        // 「整体偏左上、卡片错位、尺寸偏小」。
        //
        // 采用【方案 2 的变体】：root 不再当坐标系原点，而是降级成**铺满宿主的模态遮罩**；
        // 另建一个中心锚定的 panel（1110×620，pivot 0.5/0.5，anchoredPosition 0）作为窗口
        // 底板，所有子控件都相对 panel 用「panel 中心为原点、y 向上为正」摆放。
        // 为什么不用方案 1（保留左上角语义）：MakeText / MakeButton 本来就是中心语义，
        // 方案 1 反而要改这两个通用函数；而且 C1 要求遮罩铺满全屏，root 尺寸已不等于面板
        // 尺寸，它不适合再兼任坐标系原点。这样 frame.panel 与全屏 Canvas/Overlay 两个宿主
        // 走的是同一套坐标与尺寸，视觉自然一致。
        // ---------------------------------------------------------------------------
        private const float PanelW = 1110f;
        private const float PanelH = 620f;

        // 尺寸（B）：卡片由 64×72 放大到 110×124、间距 32。
        // 三张横排总宽 3*110 + 2*32 = 394，占面板宽 1110 的约 35%（原 240 只占 22%），
        // 两侧各留 358 边距，既醒目又不会顶到面板边缘。标题字号 24 → 36。
        private const float CardW = 110f;
        private const float CardH = 124f;
        private const float CardGap = 32f;
        private const float CardRowY = 113f;    // 卡片中心相对面板中心（y 向上）

        // 垂直排布（面板 620 高，中心 ±310）：
        //   标题中心 +250（44 高 → 228..272，上边距 38）
        //   卡片中心 +113（51..175）
        //   名称中心 +30 / 点数中心 +6（都在卡片下方，互不重叠）
        //   效果文字矩形中心 -84（Top 对齐，占 -16..-152）
        //   按钮中心 -250（220×52 → -224..-276，距面板底 34；效果文字底 -152 到按钮顶 -224 留 72）
        private const float NameY = 30f;
        private const float PtsY = 6f;
        private const float DescY = -84f;
        private const float ButtonY = -250f;

        private static void Build(Transform host, string title)
        {
            // 遮罩根：铺满宿主（C1）。以前 root 自身就是 1110×620，只遮住中间一块，
            // 四周仍能点到后面的界面；现在 anchorMin=0 / anchorMax=1 / offset 全 0，全屏挡点击。
            var rootRt = NewGameUIElements.NewRect(host, "dsp_perk_chooser", 0f, 0f, PanelW, PanelH);
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            _root = rootRt.gameObject;
            try { rootRt.SetAsLastSibling(); } catch { }   // 挂到游戏已有 Canvas 时，保证压在同级控件上面

            var shade = rootRt.gameObject.AddComponent<Image>();
            shade.sprite = WhiteSprite();
            shade.color = new Color(0f, 0f, 0f, 0.62f);    // 与 PresetWindow.DimColor 同一档压暗
            shade.raycastTarget = true;                    // 全屏吃点击，挡住下层界面

            // 窗口底板：中心锚定、保持 1110×620（B：不放大面板，避免与 frame.panel 场景不一致）
            var panelRt = MakeCenteredRect(rootRt, "panel", 0f, 0f, PanelW, PanelH);
            var panelBg = panelRt.gameObject.AddComponent<Image>();
            panelBg.sprite = WhiteSprite();
            panelBg.color = new Color(0.113f, 0.094f, 0.157f, 0.985f);   // 与 PresetWindow.BodyColor 同款深紫黑
            panelBg.raycastTarget = true;                  // 面板本体也挡住点击
            MakePanelBorder(panelRt);

            // 标题：顶部居中
            var titleTxt = MakeText(panelRt, "chooser_title", 0f, 250f, 1000f, 44f, 36f,
                                    NewGameStyle.TITLE, TextAlignmentOptions.Center);
            if (titleTxt != null)
            {
                // 文案键由 Localization CSV 提供；键没落地时用空串（不是裸键名，也不是中文长句）
                string fallbackTitle = Localized("dsp_perk_chooser_title", "");
                titleTxt.text = string.IsNullOrEmpty(title) ? fallbackTitle : title;
            }

            // 三张卡：横排居中（改用中心坐标，不再用 NewRect 的左上角语义）
            int n = _candidates.Count;
            float totalW = n * CardW + (n - 1) * CardGap;
            float startX = -totalW * 0.5f;                 // 中心坐标下它就是整排的左边缘
            float iconPad = 6f;
            float iconSize = CardW - iconPad * 2f;         // 98：卡内左右各留 6
            float iconY = (CardH - iconSize) * 0.5f;       // 13：上下各留 13 ⇒ 图标在卡内居中

            for (int i = 0; i < n; i++)
            {
                StartingPerk perk = _candidates[i];
                float cx = startX + CardW * 0.5f + i * (CardW + CardGap);

                // 卡面（与选特质界面同款 BuildSlot：image=框、icon=图标）
                var cardRt = MakeCenteredRect(panelRt, "card_" + (perk != null ? perk.id : i.ToString()),
                                              cx, CardRowY, CardW, CardH);
                var cardFrame = cardRt.gameObject.AddComponent<Image>();
                var frameSprite = (ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame)?.perkSlotNormal;
                if (frameSprite != null)
                {
                    WildNetworkUI.ApplySprite(cardFrame, frameSprite, Color.white);
                }
                else
                {
                    // 局内 frame 为 null，拿不到原版卡框精灵：用 1×1 白图自绘卡底（Image 无 sprite 时
                    // 能画白块，但显式给白图更确定，也不会受 Image 版本差异影响）
                    cardFrame.sprite = WhiteSprite();
                    cardFrame.color = Color.white;
                }
                cardFrame.raycastTarget = true;

                var icon = NewGameUIElements.NewImage(cardRt, "icon", iconPad, iconY, iconSize, iconSize,
                                                      ResolveIcon(perk),
                                                      NewGameStyle.PerkColor(perk != null ? perk.type : StartingPerk.StartingPerkType.NEUTRAL));
                NewGameUIElements.FitPixelArt(icon, iconPad, iconY, iconSize, iconSize);
                if (icon != null) icon.raycastTarget = false;   // 让点击落到卡片的 Button 上

                // 卡下方：名称 + 点数
                string name = SafeName(perk);
                string pts = perk != null ? (perk.cost > 0 ? "-" + perk.cost : "+" + (-perk.cost)) : "";
                if (perk != null && perk.cost == 0) pts = "0";
                var nameTxt = MakeText(panelRt, "name_" + i, cx, NameY, CardW + 24f, 24f, 17f,
                                       NewGameStyle.TITLE, TextAlignmentOptions.Center);
                if (nameTxt != null) nameTxt.text = name;
                var ptTxt = MakeText(panelRt, "pts_" + i, cx, PtsY, CardW + 24f, 20f, 14f,
                                     NewGameStyle.DESCRIPTION, TextAlignmentOptions.Center);
                if (ptTxt != null) ptTxt.text = pts + " 点";

                // 效果文字（卡面下方一块，列宽跟着卡片走，三列不会互相压字）
                var descTxt = MakeText(panelRt, "desc_" + i, cx, DescY, CardW + 24f, 136f, 15f,
                                       NewGameStyle.DESCRIPTION, TextAlignmentOptions.Top);
                if (descTxt != null) descTxt.text = SafeDesc(perk);

                // 点击卡片 → 选中（高亮）
                var clickIndex = i;
                var btn = cardRt.gameObject.AddComponent<Button>();
                btn.targetGraphic = cardFrame;
                btn.onClick.AddListener(delegate { Select(clickIndex); });

                // 记录卡框，选中时高亮
                _cardFrames.Add(cardFrame);
            }

            // 确认 / 跳过按钮（文案键由 CSV 提供；键缺失时用中性「?」兜底，绝不显示裸键名）
            MakeButton(panelRt, Localized("dsp_perk_chooser_confirm", "?"), -130f, ButtonY, delegate
            {
                var sel = _selected;
                if (sel == null)
                {
                    StoreUIManager.Instance?.Notify("先点一张卡再确认。");
                    return;
                }
                Finish(sel);
            });
            MakeButton(panelRt, Localized("dsp_perk_chooser_skip", "?"), 130f, ButtonY, delegate
            {
                Finish(null);
            });

            // 默认选中第一张，省得玩家必须先点一下
            Select(0);
        }

        /// <summary>把 NewRect 建出来的控件改成「父级中心为原点」的中心锚点（方案 2）。
        /// cx/cy 是中心坐标（相对父级中心，y 向上为正），w/h 是尺寸。</summary>
        private static RectTransform MakeCenteredRect(Transform parent, string name,
                                                      float cx, float cy, float w, float h)
        {
            var rt = NewGameUIElements.NewRect(parent, name, 0f, 0f, w, h);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(cx, cy);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        /// <summary>面板 2px 浅青描边（与 PresetWindow.BorderColor 同一色系），不吃点击。</summary>
        private static void MakePanelBorder(RectTransform panel)
        {
            var color = new Color(0.55f, 0.85f, 0.85f, 0.9f);
            AddBorderStrip(panel, "border_top", new Vector2(0f, 1f), new Vector2(1f, 1f),
                           new Vector2(0f, -2f), Vector2.zero, color);
            AddBorderStrip(panel, "border_bottom", new Vector2(0f, 0f), new Vector2(1f, 0f),
                           Vector2.zero, new Vector2(0f, 2f), color);
            AddBorderStrip(panel, "border_left", new Vector2(0f, 0f), new Vector2(0f, 1f),
                           Vector2.zero, new Vector2(2f, 0f), color);
            AddBorderStrip(panel, "border_right", new Vector2(1f, 0f), new Vector2(1f, 1f),
                           new Vector2(-2f, 0f), Vector2.zero, color);
        }

        private static void AddBorderStrip(RectTransform panel, string name, Vector2 aMin, Vector2 aMax,
                                           Vector2 offMin, Vector2 offMax, Color color)
        {
            try
            {
                var go = new GameObject(name);
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(panel, false);
                rt.anchorMin = aMin;
                rt.anchorMax = aMax;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = offMin;
                rt.offsetMax = offMax;
                rt.localScale = Vector3.one;
                var img = go.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = color;
                img.raycastTarget = false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：建描边失败 " + e.Message);
            }
        }

        private static readonly List<Image> _cardFrames = new List<Image>();

        private static void Select(int index)
        {
            try
            {
                if (index < 0 || index >= _candidates.Count) return;
                _selected = _candidates[index];
                for (int i = 0; i < _cardFrames.Count; i++)
                {
                    var img = _cardFrames[i];
                    if (img == null) continue;
                    img.color = (i == index) ? new Color(1f, 0.92f, 0.55f, 1f) : Color.white;
                }
            }
            catch { }
        }

        private static void Finish(StartingPerk picked)
        {
            var cb = _onConfirm;
            _onConfirm = null;
            Close();
            try { if (cb != null) cb(picked); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 雄星壮志：确认回调失败 " + e.Message); }
        }

        internal static void Close()
        {
            try
            {
                if (_root != null) UnityEngine.Object.Destroy(_root);
            }
            catch { }
            _root = null;

            // 自建 Canvas 是要跟着窗口一起走的：不销毁的话会跨场景一直挂在一个空画布上
            try
            {
                if (_selfCanvasRoot != null) UnityEngine.Object.Destroy(_selfCanvasRoot);
            }
            catch { }
            _selfCanvasRoot = null;

            _selected = null;
            _candidates.Clear();
            _cardFrames.Clear();
            // ⚠ 2026-12-07 审计：Close 以前不清 _onConfirm。若 Open 中途异常 → catch 里
            //   Close() 且已回调用过旧回调，_onConfirm 仍挂着那个**已执行过**的回调，
            //   直到下一次 Finish 才清，期间任何走到 Finish 的路径都会重复发放一次特质。
            //   Finish 自己已先把 cb 取走再调 Close()，所以这里清空不会吃掉它正在用的回调。
            _onConfirm = null;
        }

        // ---------------------------------------------------------------- 小工具

        private static Sprite ResolveIcon(StartingPerk perk)
        {
            try
            {
                if (perk == null) return null;
                // 原版 ResolveIcon 是 private static（NewGamePerksUI.cs:426）
                return ModReflect.CallStatic(typeof(NewGamePerksUI), "ResolveIcon", perk) as Sprite;
            }
            catch { return null; }
        }

        private static string SafeName(StartingPerk perk)
        {
            try
            {
                if (perk == null) return "?";
                string n = perk.GetLocalizedDisplayName();
                return string.IsNullOrEmpty(n) ? perk.id : n;
            }
            catch { return perk != null ? perk.id : "?"; }
        }

        private static string SafeDesc(StartingPerk perk)
        {
            try
            {
                if (perk == null) return "";
                string d = perk.GetLocalizedDescription();
                return string.IsNullOrEmpty(d) ? "" : d;
            }
            catch { return ""; }
        }

        /// <summary>取本地化文案：键没落地（返回空或裸键名）时用中性兜底，绝不把裸键名画到界面上。</summary>
        private static string Localized(string key, string fallback)
        {
            try
            {
                string v = Txt.Get(key);
                return (string.IsNullOrEmpty(v) || v == key) ? fallback : v;
            }
            catch { return fallback; }
        }

        private static TextMeshProUGUI MakeText(Transform parent, string name, float x, float y,
                                               float w, float h, float size, Color color, TextAlignmentOptions align)
        {
            try
            {
                var go = new GameObject(name);
                var rt = go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(x, y);
                rt.sizeDelta = new Vector2(w, h);

                var txt = go.AddComponent<TextMeshProUGUI>();
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                if (frame != null && frame.instruction != null)
                {
                    txt.font = frame.instruction.font;
                    txt.fontSharedMaterial = frame.instruction.fontSharedMaterial;
                }
                // ⚠ 2026-12-07 玩家报「三选一重下还是不显示文字」：以前这里是 `if (txt.font == null)`
                //   才兜底。但 `AddComponent<TextMeshProUGUI>()` 一建出来就自带 TMP 的默认字体
                //   （通常是西方字体 / 只有一个缺字形的 atlas）——**`font != null` 但没有任何中文字形**，
                //   于是兜底被这条件跳过，中文渲染成空白且不报错。模板字体同理：`frame.instruction.font`
                //   在 REV16 下也可能是那种不带中文的字体。
                //   现在**无条件走 ApplyFontFallback**：它内部 ① 优先取原版 `FontLoader` 按当前
                //   locale 给的本语言字体（中/日/韩/notoSans），② 才是缓存，③ 最后才扫场景借一个。
                //   这样无论模板带的是什么字体，最终都会落到有中文字形的那一个上。
                ApplyFontFallback(txt);

                txt.fontSize = size;
                txt.color = color;
                txt.alignment = align;
                txt.enableWordWrapping = true;
                txt.raycastTarget = false;
                return txt;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：建文字失败 " + e.Message);
                return null;
            }
        }

        private static void MakeButton(Transform parent, string label, float x, float y, Action onClick)
        {
            Button tpl = null;
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                if (frame != null) tpl = frame.continueButton;
            }
            catch { }
            if (tpl == null)
            {
                // 局内 frame 为 null：没有按钮 prefab 可克隆。以前这里直接 `return`，
                // 结果是界面上**只有文字没有按钮**（点不了确认/跳过）⇒ 必须走完全自绘。
                MakeSelfDrawnButton(parent, label, x, y, onClick);
                return;
            }

            try
            {
                var go = UnityEngine.Object.Instantiate(tpl.gameObject, parent, false);
                go.name = "chooser_btn_" + label;
                var rt = go.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0.5f, 0.5f);
                    rt.anchorMax = new Vector2(0.5f, 0.5f);
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.anchoredPosition = new Vector2(x, y);
                    rt.sizeDelta = new Vector2(220f, 52f);
                }
                // 子节点拉满（skill §48：只改根节点视觉无变化）
                foreach (var child in go.GetComponentsInChildren<RectTransform>(true))
                {
                    if (child == rt) continue;
                    child.anchorMin = Vector2.zero;
                    child.anchorMax = Vector2.one;
                    child.offsetMin = Vector2.zero;
                    child.offsetMax = Vector2.zero;
                }
                var btn = go.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(delegate { onClick(); });
                }
                var labelTmp = go.GetComponentInChildren<TextMeshProUGUI>(true);
                if (labelTmp == null)
                {
                    // 模板里没有文字子控件：自建一个拉满的标签，别让按钮变成空白块
                    labelTmp = MakeStretchedLabel(go.transform, "label", 20f,
                                                  new Color(0.88f, 0.93f, 0.92f, 1f), TextAlignmentOptions.Center);
                }
                if (labelTmp != null)
                {
                    // 同 MakeText：模板自带的字体可能没有中文字形（font != null 但渲染空白），
                    // 所以无条件走兜底，优先落到 FontLoader 的本语言字体。
                    ApplyFontFallback(labelTmp);
                    labelTmp.text = label;
                    // 深色遮罩 / 深色按钮底上统一用浅色字（与 PresetWindow.RowTextColor 同系），
                    // 避免模板文字继承成深墨色后在深底上看不见。
                    labelTmp.color = new Color(0.88f, 0.93f, 0.92f, 1f);
                    labelTmp.raycastTarget = false;
                }
                go.SetActive(true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：建按钮失败 " + e.Message);
            }
        }

        /// <summary>完全自绘按钮：Image(白图) + Button + TMP 标签，不依赖任何原版 prefab。
        /// 用于局内 `frame == null` 或模板按钮缺失的情况，保证「确认 / 跳过」一定有东西可点。</summary>
        private static void MakeSelfDrawnButton(Transform parent, string label, float x, float y, Action onClick)
        {
            try
            {
                var go = new GameObject("chooser_btn_" + label);
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(x, y);
                rt.sizeDelta = new Vector2(220f, 52f);
                rt.localScale = Vector3.one;

                var img = go.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = new Color(0.62f, 0.85f, 0.83f, 0.92f);   // 浅青底：深墨字能看清
                img.raycastTarget = true;

                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                btn.onClick.AddListener(delegate { onClick(); });

                // 浅青底上用深色字（NewGameStyle.TITLE 是白字，放这儿反而看不清）
                // ⚠ 2026-12-07 玩家报「下放两个按钮不显示文字」：这里建了标签却**从来没赋 .text**，
                //   于是自绘按钮只有浅青底色、字是空的（模板路径 :616-621 是有赋 text 的，
                //   只有这条自绘兜底漏了）。字体本身由 MakeStretchedLabel 内部的 ApplyFontFallback 兜过。
                var lb = MakeStretchedLabel(go.transform, "label", 20f,
                                            new Color(0.10f, 0.10f, 0.12f, 1f), TextAlignmentOptions.Center);
                if (lb != null) lb.text = label;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：自绘按钮失败 " + e.Message);
            }
        }

        /// <summary>拉满父控件的 TMP 标签（自绘按钮 / 模板缺字时用），并补字体兜底。</summary>
        private static TextMeshProUGUI MakeStretchedLabel(Transform parent, string name, float size,
                                                          Color color, TextAlignmentOptions align)
        {
            try
            {
                var go = new GameObject(name);
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.localScale = Vector3.one;

                var txt = go.AddComponent<TextMeshProUGUI>();
                ApplyFontFallback(txt);
                txt.fontSize = size;
                txt.color = color;
                txt.alignment = align;
                txt.enableAutoSizing = true;
                txt.fontSizeMin = 8f;
                txt.fontSizeMax = size;
                txt.raycastTarget = false;
                return txt;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：建标签失败 " + e.Message);
                return null;
            }
        }

        /// <summary>字体兜底：**优先用原版 FontLoader 按当前语言取的字体**，取不到再退回「扫场景借一个」。

        /// 2026-12-07 玩家「时光飞逝」报「雄星壮志每周选择特性时相关信息不显示，只有 3 个图标」：
        ///   以前这里只从场景里 `Resources.FindObjectsOfTypeAll<TextMeshProUGUI>` 借第一个非空字体 ——
        ///   借到的很可能是**西方字体**（不含汉字），于是中文全渲染成空白，而图标是 Image 不受影响，
        ///   玩家看到的就是「只有 3 个图标、没有文字」。
        ///
        /// 正解：原版有 `FontLoader`（FONTS 表 + `GetFontByRole(FontRole, Locale)`），
        ///   它按当前语言返回正确的 TMP_FontAsset（zh → simplifiedChineseFont、ja → japaneseFont…）。
        ///   这才是原版界面自己在用的字体来源，比自己猜一个可靠。
        /// </summary>
        /// <summary>这个字体资产有没有中文字形（没有就当它不能画中文）。</summary>
        private static bool HasCjk(TMP_FontAsset font)
        {
            if (font == null) return false;
            try { return font.HasCharacter('中'); } catch { return false; }
        }

        /// <summary>
        /// 在内存里所有 TMP 字体资产中找一个**有中文字形**的（`Resources.FindObjectsOfTypeAll` 只读，
        /// 不改任何资产的 fallback 表、不动文件）。找不到返回 null。
        /// 说明：没有采用「给所有字体追加 fallback」那套全局改法，因为那会改变整个游戏的字体渲染；
        /// 这里只用于我们自己新建的那几个 TMP 文字。
        /// </summary>
        private static TMP_FontAsset FindCjkFont()
        {
            try
            {
                var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                if (fonts == null) return null;
                for (int i = 0; i < fonts.Length; i++)
                {
                    var f = fonts[i];
                    if (f == null) continue;
                    if (HasCjk(f)) return f;
                }
            }
            catch { }
            return null;
        }

        private static void ApplyFontFallback(TextMeshProUGUI txt)
        {
            if (txt == null) return;
            try
            {
                // ① 原版 FontLoader 优先（按当前 locale 取本语言字体）——
                //   **必须排在缓存前面**：缓存里可能存着早先「场景借来的西方字体」，
                //   先用缓存会让中文继续空白（这正是玩家报的那个现象）。
                var fromLoader = FontFromLoader();
                if (fromLoader != null)
                {
                    if (_fbFont != fromLoader)
                    {
                        _fbFont = fromLoader;
                        _fbMat = fromLoader.material;
                    }
                    txt.font = _fbFont;
                    if (_fbMat != null) txt.fontSharedMaterial = _fbMat;
                    return;
                }

                // ② 缓存 / ③ 场景扫描：**必须"有中文字形"才认**
                //   ⚠ 2026-12-07 玩家报「每周三选一面板只有图片、没有文字」：
                //   旧逻辑只在 `txt.font == null` 时才用缓存，而模板克隆来的字体**非空但没有中文字形**
                //   （NotoSans-Medium SDF 这类只有拉丁字符），于是 `if (txt.font != null) return;`
                //   直接带着没中文的字体返回 → 文字全空白。现在改成按"有没有中文字形"判。
                if (!HasCjk(txt.font))
                {
                    var cjk = (_fbFont != null && HasCjk(_fbFont)) ? _fbFont : FindCjkFont();
                    if (cjk != null)
                    {
                        _fbFont = cjk;
                        _fbMat = cjk.material;
                        txt.font = _fbFont;
                        if (_fbMat != null) txt.fontSharedMaterial = _fbMat;
                        return;
                    }
                }
                if (HasCjk(txt.font)) return;

                // ③ 实在找不到中文字体：退回"场景里任意一个有字体的 TMP"，至少不是空（可能显示方块）
                var all = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>();
                if (all == null) return;
                for (int i = 0; i < all.Length; i++)
                {
                    var t = all[i];
                    if (t == null || t.font == null) continue;
                    _fbFont = t.font;
                    _fbMat = t.fontSharedMaterial;
                    txt.font = _fbFont;
                    if (_fbMat != null) txt.fontSharedMaterial = _fbMat;
                    return;
                }
            }
            catch { }
        }

        /// <summary>从原版 FontLoader 取「当前语言 + 正文字体」的 TMP_FontAsset。</summary>
        private static TMP_FontAsset FontFromLoader()
        {
            try
            {
                var loader = FontLoader.Instance;
                if (loader == null) return null;

                // ⚠ 本工程没引用 Unity.Localization 程序集，拿不到 `Locale` 类型 ⇒ 不能直接调
                //   `GetFontByRole(FontRole, Locale)`。改为**按 locale code 读 FontLoader 的字体字段**
                //   （字段全是 `public TMP_FontAsset`，按语言分支和 GetFontByRole 同一套映射）。
                string code = "en";
                try { code = LocHelper.GetCurrentLocaleCode() ?? "en"; } catch { }

                TMP_FontAsset font = null;
                switch (code)
                {
                    case "zh":
                    case "zh-Hans":
                    case "zh-CN":
                    case "zh_CN":
                        font = loader.simplifiedChineseFont;
                        break;
                    case "zh-Hant":
                    case "zh-TW":
                    case "zh_HK":
                        // 繁中沿用原版同一套简中字（原版 FontLoader 没有独立繁中字体字段）
                        font = loader.simplifiedChineseFont;
                        break;
                    case "ja":
                        font = loader.japaneseFont;
                        break;
                    case "ko":
                        font = loader.koreanFont;
                        break;
                    default:
                        font = loader.notoSans != null ? loader.notoSans : loader.westernFont;
                        break;
                }
                if (font != null) return font;

                // 语言分支拿不到就退回通用正文字体
                if (loader.notoSans != null) return loader.notoSans;
                return loader.westernFont;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：FontLoader 取字体失败，退回场景借字体 " + e.Message);
                return null;
            }
        }

        /// <summary>1×1 白图：自绘卡底 / 按钮底用（不依赖任何原版精灵）。</summary>
        private static Sprite WhiteSprite()
        {
            if (_whiteSprite != null) return _whiteSprite;
            try
            {
                var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                tex.SetPixel(0, 0, Color.white);
                tex.Apply();
                _whiteSprite = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
            }
            catch { }
            return _whiteSprite;
        }
    }
}
