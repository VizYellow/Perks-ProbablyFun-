using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面加一个**搜索框**（owner 2026-11-13：「还要加入搜索功能」）。
    ///
    /// 做法：
    ///   · 输入框直接实例化游戏自己的 `CustomUIManager.inputFieldPrefab`（和别的界面同一套外观），
    ///     再用 `CustomUIElement.Bind` 绑一次（它会补 TMPInputFieldLocalizer 字体）；
    ///   · 过滤 = 就地改 `NewGamePerksUI.sorted`（private static List）——匹配本地化显示名或 id；
    ///     然后 `page=0` + 调私有 `Rebuild()`（全程走游戏的 ModReflect 门面，扫描器放行）。
    ///   · 每次窗口打开都重新抓一份全量列表（`Open` 会重建 sorted）。
    /// </summary>
    internal static class PerkSearch
    {
        private static List<StartingPerk> _all;

        /// <summary>最后一次搜索文本（筛选/页签变化后 ReapplyCurrent 重放它）。</summary>
        private static string _lastQuery = "";

        /// <summary>
        /// 当前页签（分类）下的全量子集（PerkTabs.SetTabSource 设置）。
        /// 搜索就在它上面过滤；为 null 时退回 _all。
        /// </summary>
        private static List<StartingPerk> _tabSource;

        /// <summary>设置搜索的基准列表（页签切换时由 PerkTabs 调用）。</summary>
        internal static void SetTabSource(List<StartingPerk> src)
        {
            _tabSource = src;
        }

        // 搜索框尺寸（宽度/位置都交给 PerkFilters 的右锚点坐标系统一排版）
        // BoxRightMargin 仍被 PerkPresets 的「存读预设」按钮引用（那是右侧另一行的按钮，别改成右侧控件组的 10）
        internal const float BoxRightMargin = 24f;

        // 常驻搜索图标：26×26 的按钮，点一下展开/收起输入框。
        // 没有现成的「搜索图标」CSV 键，也不新增 12 语键；TMP 字体不保证有 emoji（🔍）字形，
        // 所以用 ASCII 「?」占位（owner 允许「? 之类可用的字形」）。
        private const string IconGlyph = "?";

        private static GameObject _inputRoot;
        private static TMP_InputField _input;
        private static bool _expanded;

        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class OpenPatch
        {
            private static void Postfix()
            {
                // ⚠ 组装只由 PerkTabs 负责调用（PerkTabs.OpenPatch → OnTabBarBuilt），
                //   因为标签栏/右锚点容器每次 Open 会重建，Postfix 顺序不固定。
                //   这里仅做兜底：容器已经存在才补，避免挂到即将销毁的旧容器上。
                try
                {
                    if (PerkTabs.RightSlot != null) AddSearchBox();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质搜索：挂搜索框失败 " + e.Message); }
            }
        }

        /// <summary>由 PerkTabs 在标签栏（和右锚点容器）建好后调用（唯一正常的组装入口）。</summary>
        internal static void OnTabBarBuilt()
        {
            try { AddSearchBox(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质搜索：挂搜索框失败 " + e.Message); }
        }

        private static Transform FindChild(Transform host, string name)
        {
            if (host == null || string.IsNullOrEmpty(name)) return null;
            try
            {
                for (int i = 0; i < host.childCount; i++)
                {
                    var t = host.GetChild(i);
                    if (t != null && t.name == name) return t;
                }
            }
            catch { }
            return null;
        }

        private static void AddSearchBox()
        {
            var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
            var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
            var mgr = CustomUIManager.Instance;
            if (frame == null || sorted == null || mgr == null || mgr.inputFieldPrefab == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：拿不到界面/输入框 prefab，跳过");
                return;
            }

            // 每次打开都重新抓全量（Open 里 sorted 刚按点数重排过）
            _all = new List<StartingPerk>(sorted);

            var parent = frame.panel != null ? (Transform)frame.panel : frame.transform;
            // 统一坐标系（2026-12-06）：和来源/类型/点数下拉一样挂到 PerkTabs.RightSlot，
            // 右边缘贴内容框右边缘；顶边由 PerkFilters.RowOffsetY() 统一给出
            // = 标签栏下方独立一行（不再与分类标签同排），面板实际多宽由右锚点自动适配。
            var slot = PerkTabs.RightSlot;
            var host = slot != null ? (Transform)slot : parent;
            if (slot == null) DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：右锚点容器缺失，退回面板坐标系");

            // ① 常驻图标：右边缘 -10px（最右侧），宽 26
            var icon = EnsureIcon(host, frame);
            if (icon != null)
            {
                PerkFilters.ApplyRightAnchor(icon.GetComponent<RectTransform>(),
                    PerkFilters.SearchIconX(), PerkFilters.SearchIconWidth, PerkFilters.DropHeight);
                icon.SetActive(true);   // ⚠ 新加控件一律显式激活（REV16 模板是隐藏的）
            }

            // ② 输入框：默认隐藏；展开时右边缘 = 图标左边再让 3px，宽 150
            var inGo = EnsureInput(host, mgr);
            if (inGo == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：输入框创建失败，跳过");
                return;
            }
            _inputRoot = inGo;
            PerkFilters.ApplyRightAnchor(inGo.GetComponent<RectTransform>(),
                PerkFilters.SearchX(), PerkFilters.SearchWidth, PerkFilters.DropHeight);

            var element = CustomUIElement.Bind(inGo, "dsp_perk_search");
            _input = element != null ? element.input : inGo.GetComponentInChildren<TMP_InputField>(true);
            if (_input == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：输入框 prefab 里没有 TMP_InputField，跳过");
                return;
            }

            try
            {
                if (_input.placeholder is TextMeshProUGUI ph)
                {
                    string txt = Txt.Get("dsp_perk_search_placeholder");
                    if (string.IsNullOrEmpty(txt) || txt == "dsp_perk_search_placeholder")
                        txt = "搜索特质（名称 / 说明 / id）…";
                    ph.text = txt;
                }
            }
            catch { }

            _input.onValueChanged.RemoveAllListeners();
            _input.onValueChanged.AddListener(delegate (string s) { ApplyFilter(s); });
            try { _input.SetTextWithoutNotify(""); } catch { try { _input.text = ""; } catch { } }
            _lastQuery = "";

            // 每次 Open 一律回到「收起」：输入框 SetActive(false)（不占位、不吃点击），三个下拉可见
            _expanded = false;
            inGo.SetActive(false);
            PerkFilters.SetVisible(true);

            // 诊断：面板实际宽度 + 图标/输入框的右锚点坐标，下一次调位置直接照日志算
            try
            {
                float pw = frame.panel != null ? frame.panel.rect.width : 0f;
                float ph = frame.panel != null ? frame.panel.rect.height : 0f;
                DiagSwitch.Log(Plugin.LogTag + " 特质搜索：图标/输入框已挂上（共 " + _all.Count + " 个特质）"
                          + " 面板=" + pw + "x" + ph
                          + " 图标x=" + PerkFilters.SearchIconX()
                          + " 输入框x=" + PerkFilters.SearchX()
                          + " 框rect=" + (inGo.GetComponent<RectTransform>() != null ? inGo.GetComponent<RectTransform>().rect.ToString() : "?"));
            }
            catch { }
        }

        /// <summary>
        /// 建（或复用）常驻搜索图标。按钮 prefab 和标签页/预设按钮同款：
        /// `frame.continueButton`（兜底 `frame.backButton`），克隆后清字、换 26×26、贴右锚点。
        /// </summary>
        private static GameObject EnsureIcon(Transform host, NewGamePerksFrame frame)
        {
            var found = FindChild(host, "dsp_perk_search_icon");
            if (found != null) return found.gameObject;

            var btnTpl = frame.continueButton != null ? frame.continueButton : frame.backButton;
            var labelTpl = frame.continueLabel;
            if (btnTpl == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：没有按钮模板，图标跳过"); return null; }

            var go = UnityEngine.Object.Instantiate(btnTpl.gameObject, host, false);
            go.name = "dsp_perk_search_icon";
            go.SetActive(true);

            try
            {
                // 清掉模板自带文字（否则图标下面叠着「继续」）；外来 mod 塞进按钮里的交互控件也拆掉
                foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    t.text = "";
                    UnityEngine.Object.Destroy(t.gameObject);
                }
                foreach (var b in go.GetComponentsInChildren<Button>(true))
                {
                    if (b == null || b.gameObject == go) continue;
                    UnityEngine.Object.Destroy(b.gameObject);
                }
                var le = go.GetComponent<LayoutElement>();
                if (le != null) le.ignoreLayout = true;
                var cf = go.GetComponent<ContentSizeFitter>();
                if (cf != null) cf.enabled = false;

                var rootRt = go.GetComponent<RectTransform>();
                foreach (var crt in go.GetComponentsInChildren<RectTransform>(true))
                {
                    if (crt == null || crt == rootRt) continue;
                    crt.anchorMin = Vector2.zero;
                    crt.anchorMax = Vector2.one;
                    crt.offsetMin = Vector2.zero;
                    crt.offsetMax = Vector2.zero;
                    crt.localScale = Vector3.one;
                }
            }
            catch { }

            // 图标文字：克隆 continueLabel 拿字体/材质（和标签按钮同一条路）
            TextMeshProUGUI txt = null;
            try
            {
                if (labelTpl != null)
                {
                    var tgo = UnityEngine.Object.Instantiate(labelTpl.gameObject, go.transform, false);
                    tgo.SetActive(true);
                    txt = tgo.GetComponent<TextMeshProUGUI>();
                    if (txt != null)
                    {
                        for (int i = txt.transform.childCount - 1; i >= 0; i--)
                            UnityEngine.Object.Destroy(txt.transform.GetChild(i).gameObject);
                    }
                }
            }
            catch { }
            if (txt == null)
            {
                var tgo = new GameObject("label");
                tgo.transform.SetParent(go.transform, false);
                txt = tgo.AddComponent<TextMeshProUGUI>();
                try { if (labelTpl != null) { txt.font = labelTpl.font; txt.fontSharedMaterial = labelTpl.fontSharedMaterial; } } catch { }
            }
            txt.text = IconGlyph;
            txt.fontSize = 18f;
            txt.enableAutoSizing = true;
            txt.fontSizeMin = 10f;
            txt.fontSizeMax = 20f;
            txt.alignment = TextAlignmentOptions.Center;
            txt.raycastTarget = false;
            // 与 PresetWindow.RowTextColor 同值（那边是 private 不能直接引用）：深底用浅字，别用深墨色
            try { txt.color = new Color(0.88f, 0.93f, 0.92f, 1f); } catch { }
            var trt = txt.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = Vector2.zero;
            trt.offsetMax = Vector2.zero;
            trt.localScale = Vector3.one;

            var btn = go.GetComponent<Button>();
            if (btn != null)
            {
                btn.interactable = true;
                if (btn.targetGraphic != null) btn.targetGraphic.raycastTarget = true;
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(ToggleExpanded);
            }
            return go;
        }

        private static GameObject EnsureInput(Transform host, CustomUIManager mgr)
        {
            var found = FindChild(host, "dsp_perk_search");
            if (found != null) return found.gameObject;
            if (mgr == null || mgr.inputFieldPrefab == null) return null;
            var go = UnityEngine.Object.Instantiate(mgr.inputFieldPrefab, host, false);
            go.name = "dsp_perk_search";
            go.SetActive(true);
            return go;
        }

        /// <summary>
        /// 图标点击：展开 ⇄ 收起。
        /// 展开：显示输入框并聚焦；同时把来源/类型/点数三个下拉**暂时隐藏**（状态保留）。
        ///   视觉取舍：展开占「图标 26 + 间距 3 + 输入框 150 = 179px」（含右边距共 189px），
        ///   所以选「展开时让出这三个下拉」：输入框占据图标左边的空位，
        ///   左边界 = 1110 - (10 + 26 + 3 + 150) = 921，稳稳在面板内。
        ///   本行本身已经在标签栏下方独立一行（见 PerkFilters.RowOffsetY），不与分类标签同排，
        ///   因此展开时无论占多宽都不会压到标签栏。
        /// 收起：隐藏输入框、清空搜索文本、恢复下拉，并 ReapplyCurrent() 回到「组 ∩ 来源 ∩ 类型 ∩ 点数」全量。
        /// </summary>
        private static void ToggleExpanded()
        {
            if (_input == null || _inputRoot == null) return;
            try
            {
                if (!_expanded)
                {
                    _expanded = true;
                    _inputRoot.SetActive(true);
                    PerkFilters.SetVisible(false);   // 让出整段宽度
                    _input.Select();
                    _input.ActivateInputField();
                }
                else
                {
                    _expanded = false;
                    _inputRoot.SetActive(false);
                    PerkFilters.SetVisible(true);
                    _lastQuery = "";
                    _input.SetTextWithoutNotify("");
                    PerkTabs.ReapplyCurrent();        // 恢复当前 组/来源/类型 的全量
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质搜索：展开/收起失败 " + e.Message); }
        }

        private static void ApplyFilter(string query)
        {
            _lastQuery = query ?? "";
            try
            {
                var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                var baseList = _tabSource != null ? _tabSource : _all;   // 2026-11-28：页签切换后，搜索在当前分类子集上过滤
                if (sorted == null || baseList == null) return;

                string q = query != null ? query.Trim().ToLowerInvariant() : "";
                sorted.Clear();
                if (q.Length == 0)
                {
                    sorted.AddRange(baseList);
                }
                else
                {
                    foreach (var p in baseList)
                    {
                        if (p == null) continue;
                        string name = null, desc = null;
                        try { name = p.GetLocalizedDisplayName(); } catch { }
                        try { desc = p.GetLocalizedDescription(); } catch { }   // 内容搜索：说明正文
                        string id = p.id;
                        bool hit = false;
                        try
                        {
                            if (!string.IsNullOrEmpty(name) && name.ToLowerInvariant().Contains(q)) hit = true;
                            else if (!string.IsNullOrEmpty(desc) && desc.ToLowerInvariant().Contains(q)) hit = true;
                            else if (!string.IsNullOrEmpty(id) && id.ToLowerInvariant().Contains(q)) hit = true;
                        }
                        catch { }
                        if (hit) sorted.Add(p);
                    }
                }

                // 过滤后回到第一页再重画（page/selectedPage 是私有静态字段，走 ModReflect 门面）
                try { ModReflect.SetStatic(typeof(NewGamePerksUI), "page", 0); } catch { }
                try { ModReflect.CallStatic(typeof(NewGamePerksUI), "Rebuild"); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 特质搜索：\"" + query + "\" → " + sorted.Count + " 个");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质搜索：过滤失败 " + e.Message);
            }
        }

        /// <summary>
        /// 用最后一次搜索文本重放过滤（PerkTabs.ReapplyCurrent 在「组/来源/类型」变化后调用，
        /// 让搜索结果始终叠在最新子集上）。
        /// </summary>
        internal static void ReapplyCurrent()
        {
            if (string.IsNullOrEmpty(_lastQuery)) return;   // 没搜过就不用重放（子集本身就是结果）
            ApplyFilter(_lastQuery);
        }
    }
}
