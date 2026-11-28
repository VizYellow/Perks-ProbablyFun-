using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面「可用特性」标题行替换为**分页标签栏**（owner 2026-11-28 需求，本次只做 UI 骨架）。
    ///
    /// 做法（全部复用已验证的前例）：
    ///   · 位置 = 原版 `frame.availableLabel`（"可用特性"标题）那一行：隐藏它，把标签栏挂到它同一个父节点、
    ///     同一个 RectTransform 位置（不自造坐标）；
    ///   · 标签按钮 = 克隆 `frame.continueButton` + `frame.continueLabel`（PerkPresets.AddButton 同款，
    ///     克隆带 label 控件才有 TMP 材质、子 RectTransform 拉满根节点）；
    ///   · 切换 = 就地改私有静态 `sorted`（当前 tab 的子集）+ `page=0` + `ModReflect.CallStatic("Rebuild")`
    ///     （PerkSearch.ApplyFilter 同款）；「全部」tab 恢复全量；
    ///   · 与搜索联动：PerkSearch 的 _all 换成当前 tab 子集（见 PerkSearch.SetTabSource）；
    ///   · 占位分类两个：「全部 / 未分类」，文案键 dsp_perk_tab_all / dsp_perk_tab_uncategorized（文件处理补 12 语）。
    ///
    /// ⚠ 不碰原版标题控件本身（只 SetActive(false) 隐藏），也不删任何 CSV 键。
    /// </summary>
    internal static class PerkTabs
    {
        /// <summary>占位分类 id（后续真实分类体系再接线）。</summary>
        internal static readonly string[] PlaceholderTabs = { "all", "uncategorized" };

        internal const string TabAllKey = "dsp_perk_tab_all";
        internal const string TabUncatKey = "dsp_perk_tab_uncategorized";

        private static List<StartingPerk> _all;                 // Open 时抓的全量（未分类 = 全部减已分类，现阶段=全部去掉后为空）
        private static string _currentTab = "all";
        private static readonly List<Button> _tabButtons = new List<Button>();
        private static readonly List<TextMeshProUGUI> _tabLabels = new List<TextMeshProUGUI>();
        private static RectTransform _tabBar;
        private static TextMeshProUGUI _origLabel;

        /// <summary>当前 tab 对应的特质子集（占位阶段：all=全量，uncategorized=空）。</summary>
        internal static List<StartingPerk> CurrentTabSource()
        {
            if (_currentTab == "all" || _all == null) return _all;
            return new List<StartingPerk>();   // 占位：未分类为空，UI 验证「空分类也能跑通」
        }

        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class OpenPatch
        {
            private static void Postfix()
            {
                try { BuildTabBar(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质页签：挂标签栏失败 " + e.Message); }
            }
        }

        private static void BuildTabBar()
        {
            var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
            var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
            if (frame == null || sorted == null) { Debug.LogWarning(Plugin.LogTag + " 特质页签：拿不到 frame/sorted，跳过"); return; }

            // 每次打开重新抓全量（Open 里 sorted 刚排好序）
            _all = new List<StartingPerk>(sorted);
            _currentTab = "all";
            PerkSearch.SetTabSource(CurrentTabSource());

            var label = frame.availableLabel;
            if (label == null) { Debug.LogWarning(Plugin.LogTag + " 特质页签：找不到 availableLabel，跳过"); return; }
            _origLabel = label;

            // 标签栏挂在标题同一个父节点上，用标题自己的 RectTransform 当定位参照
            var parent = label.transform.parent;
            var labelRt = label.rectTransform;
            var barGo = new GameObject("dsp_perk_tabbar");
            var barRt = barGo.AddComponent<RectTransform>();
            barGo.transform.SetParent(parent, false);
            barRt.anchorMin = labelRt.anchorMin;
            barRt.anchorMax = labelRt.anchorMax;
            barRt.pivot = labelRt.pivot;
            barRt.anchoredPosition = labelRt.anchoredPosition;
            barRt.sizeDelta = labelRt.sizeDelta;
            barRt.localScale = Vector3.one;
            _tabBar = barRt;

            // 原标题隐藏（控件本身不动，随时能恢复）
            label.gameObject.SetActive(false);

            _tabButtons.Clear();
            _tabLabels.Clear();
            float x = 0f;
            foreach (var tab in PlaceholderTabs)
            {
                string key = tab == "all" ? TabAllKey : TabUncatKey;
                string text = Txt.Get(key);
                if (string.IsNullOrEmpty(text) || text == key) text = tab == "all" ? "全部" : "未分类";   // CSV 键没补齐时的兜底
                float w = 110f;
                AddTabButton(barRt, frame, text, new Vector2(x, 0f), w, 30f, tab);
                x += w + 8f;
            }
            SetActiveTab("all");

            Debug.Log(Plugin.LogTag + " 特质页签：标签栏已挂上（" + PlaceholderTabs.Length + " 个占位标签），原标题已隐藏");
        }

        private static void AddTabButton(Transform parent, NewGamePerksFrame frame, string text,
                                         Vector2 pos, float width, float height, string tabId)
        {
            // 克隆原版按钮+标签（PerkPresets.AddButton 同款：克隆带 label 才有材质）
            var btnTemplate = frame.continueButton != null ? frame.continueButton : frame.backButton;
            var labelTemplate = frame.continueLabel;
            if (btnTemplate == null || labelTemplate == null) { Debug.LogWarning(Plugin.LogTag + " 特质页签：没有按钮模板"); return; }

            var go = UnityEngine.Object.Instantiate(btnTemplate.gameObject, parent, false);
            go.name = "dsp_perk_tab_" + tabId;
            go.SetActive(true);

            // 清掉模板自带文字
            try
            {
                foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    t.text = "";
                    UnityEngine.Object.Destroy(t.gameObject);
                }
            }
            catch { }

            var rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = new Vector2(width, height);
                try
                {
                    var le = go.GetComponent<LayoutElement>();
                    if (le != null) le.ignoreLayout = true;
                    var cf = go.GetComponent<ContentSizeFitter>();
                    if (cf != null) cf.enabled = false;
                }
                catch { }
                // 子 RectTransform 拉满根节点
                foreach (var crt in go.GetComponentsInChildren<RectTransform>(true))
                {
                    if (crt == null || crt == rt) continue;
                    crt.anchorMin = Vector2.zero;
                    crt.anchorMax = Vector2.one;
                    crt.offsetMin = Vector2.zero;
                    crt.offsetMax = Vector2.zero;
                    crt.localScale = Vector3.one;
                }
            }

            // 克隆 label 模板拿材质
            TextMeshProUGUI txt = null;
            try
            {
                var tgo = UnityEngine.Object.Instantiate(labelTemplate.gameObject, go.transform, false);
                txt = tgo.GetComponent<TextMeshProUGUI>();
            }
            catch { }
            if (txt == null)
            {
                var tgo = new GameObject("label");
                tgo.transform.SetParent(go.transform, false);
                txt = tgo.AddComponent<TextMeshProUGUI>();
                try { txt.font = labelTemplate.font; txt.fontSharedMaterial = labelTemplate.fontSharedMaterial; } catch { }
            }
            txt.text = text;
            txt.fontSize = 20f;
            txt.enableAutoSizing = true;
            txt.fontSizeMin = 8f;
            txt.fontSizeMax = 20f;
            txt.alignment = TextAlignmentOptions.Center;
            var trt = txt.GetComponent<RectTransform>();
            if (trt != null)
            {
                trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero; trt.offsetMax = Vector2.zero; trt.localScale = Vector3.one;
            }

            var btn = go.GetComponent<Button>();
            if (btn != null)
            {
                btn.interactable = true;
                if (btn.targetGraphic != null) btn.targetGraphic.raycastTarget = true;
                btn.onClick.RemoveAllListeners();
                var captured = tabId;
                btn.onClick.AddListener(delegate { SelectTab(captured); });
            }

            _tabButtons.Add(btn);
            _tabLabels.Add(txt);
        }

        /// <summary>切换分类：改 sorted 为该 tab 子集 + page=0 + Rebuild（PerkSearch 同款）。</summary>
        internal static void SelectTab(string tabId)
        {
            try
            {
                _currentTab = tabId;
                var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                var src = CurrentTabSource();
                if (sorted != null)
                {
                    sorted.Clear();
                    if (src != null) sorted.AddRange(src);
                }
                PerkSearch.SetTabSource(src);   // 搜索框在当前 tab 子集上过滤
                try { ModReflect.SetStatic(typeof(NewGamePerksUI), "page", 0); } catch { }
                try { ModReflect.CallStatic(typeof(NewGamePerksUI), "Rebuild"); } catch { }
                SetActiveTab(tabId);
                Debug.Log(Plugin.LogTag + " 特质页签：切到「" + tabId + "」，显示 " + (sorted != null ? sorted.Count : 0) + " 个");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质页签：切换失败 " + e.Message);
            }
        }

        /// <summary>高亮当前 tab（简单做法：当前标签文字加粗/放大，其余还原）。</summary>
        private static void SetActiveTab(string tabId)
        {
            for (int i = 0; i < PlaceholderTabs.Length; i++)
            {
                bool on = PlaceholderTabs[i] == tabId;
                if (i < _tabLabels.Count && _tabLabels[i] != null)
                {
                    try
                    {
                        _tabLabels[i].fontStyle = on ? FontStyles.Bold : FontStyles.Normal;
                        _tabLabels[i].fontSizeMax = on ? 24f : 20f;
                    }
                    catch { }
                }
            }
        }
    }
}
