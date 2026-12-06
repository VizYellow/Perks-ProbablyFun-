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

                Build(host, center, title);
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
        /// 返回的宿主若是全屏 Canvas/Overlay 根，`center` 为 true，Build 会把窗口摆到屏幕中央。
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

        private static void Build(Transform host, bool center, string title)
        {
            // 全屏遮罩（挡住下面的点击）
            var rootRt = NewGameUIElements.NewRect(host, "dsp_perk_chooser", 0f, 0f, 1110f, 620f);
            if (center)
            {
                // 宿主是全屏 Canvas / Overlay 根：NewRect 默认按「左上角」摆，
                // 这里改成屏心锚点，窗口才会出现在屏幕中央而不是左上角。
                rootRt.anchorMin = new Vector2(0.5f, 0.5f);
                rootRt.anchorMax = new Vector2(0.5f, 0.5f);
                rootRt.pivot = new Vector2(0.5f, 0.5f);
                rootRt.anchoredPosition = Vector2.zero;
                rootRt.sizeDelta = new Vector2(1110f, 620f);
            }
            _root = rootRt.gameObject;
            try { rootRt.SetAsLastSibling(); } catch { }   // 挂到游戏已有 Canvas 时，保证压在同级控件上面

            var shade = rootRt.gameObject.AddComponent<Image>();
            shade.color = new Color(0.10f, 0.09f, 0.13f, 0.88f);
            shade.raycastTarget = true;

            // 标题
            var titleTxt = MakeText(rootRt, "chooser_title", 0f, 250f, 1000f, 34f, 24f, NewGameStyle.TITLE, TextAlignmentOptions.Center);
            if (titleTxt != null)
            {
                // 文案键由 Localization CSV 提供；键没落地时用空串（不是裸键名，也不是中文长句）
                string fallbackTitle = Localized("dsp_perk_chooser_title", "");
                titleTxt.text = string.IsNullOrEmpty(title) ? fallbackTitle : title;
            }

            // 三张卡：横排居中（卡 64×72，间距 24）
            int n = _candidates.Count;
            float cardW = 64f, cardH = 72f, gap = 24f;
            float totalW = n * cardW + (n - 1) * gap;
            float startX = -totalW * 0.5f;

            for (int i = 0; i < n; i++)
            {
                StartingPerk perk = _candidates[i];
                float x = startX + i * (cardW + gap);

                // 卡面（与选特质界面同款 BuildSlot：image=框、icon=图标）
                var cardRt = NewGameUIElements.NewRect(rootRt, "card_" + (perk != null ? perk.id : i.ToString()),
                                                       x, 60f, cardW, cardH);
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

                var icon = NewGameUIElements.NewImage(cardRt, "icon", 0f, 0f, cardW, cardW,
                                                      ResolveIcon(perk),
                                                      NewGameStyle.PerkColor(perk != null ? perk.type : StartingPerk.StartingPerkType.NEUTRAL));
                NewGameUIElements.FitPixelArt(icon, 0f, 0f, cardW, cardW);

                // 卡下方：名称 + 点数
                string name = SafeName(perk);
                string pts = perk != null ? (perk.cost > 0 ? "-" + perk.cost : "+" + (-perk.cost)) : "";
                if (perk != null && perk.cost == 0) pts = "0";
                var nameTxt = MakeText(rootRt, "name_" + i, x, 0f, cardW + 40f, 22f, 15f, NewGameStyle.TITLE, TextAlignmentOptions.Center);
                if (nameTxt != null) nameTxt.text = name;
                var ptTxt = MakeText(rootRt, "pts_" + i, x, -20f, cardW + 40f, 20f, 13f, NewGameStyle.DESCRIPTION, TextAlignmentOptions.Center);
                if (ptTxt != null) ptTxt.text = pts + " 点";

                // 效果文字（卡面下方一块，随卡片宽度拉开）
                var descTxt = MakeText(rootRt, "desc_" + i, x, -150f, 300f, 130f, 14f, NewGameStyle.DESCRIPTION, TextAlignmentOptions.Top);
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
            MakeButton(rootRt, Localized("dsp_perk_chooser_confirm", "?"), -130f, -300f, delegate
            {
                var sel = _selected;
                if (sel == null)
                {
                    StoreUIManager.Instance?.Notify("先点一张卡再确认。");
                    return;
                }
                Finish(sel);
            });
            MakeButton(rootRt, Localized("dsp_perk_chooser_skip", "?"), 130f, -300f, delegate
            {
                Finish(null);
            });

            // 默认选中第一张，省得玩家必须先点一下
            Select(0);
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
                // 局内 frame 为 null（开局界面已关）：没有模板字体。TMP 缺字体不报错，
                // 只会安静地渲染成空白 ⇒ 必须从场景里借一个（同 PresetWindow.EnsureFontFallback）。
                if (txt.font == null) ApplyFontFallback(txt);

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
                    rt.sizeDelta = new Vector2(200f, 40f);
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
                    labelTmp = MakeStretchedLabel(go.transform, "label", 18f,
                                                  new Color(0.88f, 0.93f, 0.92f, 1f), TextAlignmentOptions.Center);
                }
                if (labelTmp != null)
                {
                    if (labelTmp.font == null) ApplyFontFallback(labelTmp);
                    labelTmp.text = label;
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
                rt.sizeDelta = new Vector2(200f, 40f);
                rt.localScale = Vector3.one;

                var img = go.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = new Color(0.62f, 0.85f, 0.83f, 0.92f);   // 浅青底：深墨字能看清
                img.raycastTarget = true;

                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                btn.onClick.AddListener(delegate { onClick(); });

                // 浅青底上用深色字（NewGameStyle.TITLE 是白字，放这儿反而看不清）
                MakeStretchedLabel(go.transform, "label", 18f,
                                   new Color(0.10f, 0.10f, 0.12f, 1f), TextAlignmentOptions.Center);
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

        /// <summary>字体兜底：从场景里任意一个 TextMeshProUGUI 借 font / fontSharedMaterial。
        /// 拿不到模板时这一步是「自绘控件能看见」的前提（TMP 缺字体只会渲染成空白，不报错）。</summary>
        private static void ApplyFontFallback(TextMeshProUGUI txt)
        {
            if (txt == null) return;
            try
            {
                if (txt.font == null && _fbFont != null)
                {
                    txt.font = _fbFont;
                    if (_fbMat != null) txt.fontSharedMaterial = _fbMat;
                }
                if (txt.font != null) return;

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
