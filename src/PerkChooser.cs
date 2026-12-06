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
        private static StartingPerk _selected;
        private static List<StartingPerk> _candidates = new List<StartingPerk>();
        private static Action<StartingPerk> _onConfirm;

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

                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                Transform host = null;
                if (frame != null && frame.panel != null) host = frame.panel;
                if (host == null)
                {
                    try
                    {
                        var canvas = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetComponentInParent<Canvas>() : null;
                        if (canvas != null) host = canvas.transform;
                    }
                    catch { }
                }
                if (host == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 雄星壮志：找不到可挂载的宿主，跳过三选一（按第一个候选发放）");
                    if (onConfirm != null) onConfirm(_candidates[0]);
                    return;
                }

                Build(host, title);
                DiagSwitch.Log(Plugin.LogTag + " 雄星壮志：三选一窗口已打开（候选 " + _candidates.Count + " 个）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：三选一窗口打开失败（退回第一个候选）" + e.Message);
                try
                {
                    var cb = onConfirm;
                    if (cb != null) cb(candidates != null && candidates.Count > 0 ? candidates[0] : null);
                }
                catch { }
            }
        }

        private static void Build(Transform host, string title)
        {
            // 全屏遮罩（挡住下面的点击）
            var rootRt = NewGameUIElements.NewRect(host, "dsp_perk_chooser", 0f, 0f, 1110f, 620f);
            _root = rootRt.gameObject;

            var shade = rootRt.gameObject.AddComponent<Image>();
            shade.color = new Color(0.10f, 0.09f, 0.13f, 0.88f);
            shade.raycastTarget = true;

            // 标题
            var titleTxt = MakeText(rootRt, "chooser_title", 0f, 250f, 1000f, 34f, 24f, NewGameStyle.TITLE, TextAlignmentOptions.Center);
            titleTxt.text = string.IsNullOrEmpty(title) ? "雄星壮志：选择一个特质" : title;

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
                if (frameSprite != null) WildNetworkUI.ApplySprite(cardFrame, frameSprite, Color.white);
                else cardFrame.color = Color.white;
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
                nameTxt.text = name;
                var ptTxt = MakeText(rootRt, "pts_" + i, x, -20f, cardW + 40f, 20f, 13f, NewGameStyle.DESCRIPTION, TextAlignmentOptions.Center);
                ptTxt.text = pts + " 点";

                // 效果文字（卡面下方一块，随卡片宽度拉开）
                var descTxt = MakeText(rootRt, "desc_" + i, x, -150f, 300f, 130f, 14f, NewGameStyle.DESCRIPTION, TextAlignmentOptions.Top);
                descTxt.text = SafeDesc(perk);

                // 点击卡片 → 选中（高亮）
                var clickIndex = i;
                var btn = cardRt.gameObject.AddComponent<Button>();
                btn.targetGraphic = cardFrame;
                btn.onClick.AddListener(delegate { Select(clickIndex); });

                // 记录卡框，选中时高亮
                _cardFrames.Add(cardFrame);
            }

            // 确认 / 跳过按钮
            MakeButton(rootRt, "确认选择", -130f, -300f, delegate
            {
                var sel = _selected;
                if (sel == null)
                {
                    StoreUIManager.Instance?.Notify("先点一张卡再确认。");
                    return;
                }
                Finish(sel);
            });
            MakeButton(rootRt, "跳过本周", 130f, -300f, delegate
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
            _selected = null;
            _candidates.Clear();
            _cardFrames.Clear();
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
                txt.fontSize = size;
                txt.color = color;
                txt.alignment = align;
                txt.enableWordWrapping = true;
                txt.raycastTarget = false;
                return txt;
            }
            catch { return null; }
        }

        private static void MakeButton(Transform parent, string label, float x, float y, Action onClick)
        {
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                var tpl = frame != null ? frame.continueButton : null;
                if (tpl == null) return;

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
                if (labelTmp != null) labelTmp.text = label;
                go.SetActive(true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 雄星壮志：建按钮失败 " + e.Message);
            }
        }
    }
}
