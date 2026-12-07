using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面「可用特性」标题行替换为**分类标签栏**（owner 2026-12-04 v2：8 组分类 + 全部）。
    ///
    ///   · 位置 = 原版 `frame.availableLabel`（"可用特性"标题）那一行：隐藏它，把标签栏挂到同一个父节点
    ///     同一个 RectTransform 位置（不自造坐标）；
    ///   · 标签按钮 = 克隆 `frame.continueButton` + `frame.continueLabel`（PerkPresets.AddButton 同款）；
    ///   · 切换 = 就地改私有静态 `sorted`（当前 tab ∩ 来源 ∩ 类型 ∩ 点数的子集）+ `page=0` +
    ///     `ModReflect.CallStatic("Rebuild")`（PerkSearch 同款）；「全部」恢复全量（再叠筛选）；
    ///   · 组头一行小字 = 标签行右侧的 `_groupHeader`，显示「当前分组 · 数量」；
    ///   · 与搜索/筛选联动：PerkSearch.SetTabSource 拿到的是「组 ∩ 来源 ∩ 类型 ∩ 点数」的子集，
    ///     搜索文本在其上再过滤；下拉条变化走 ReapplyCurrent 重算整条管线。
    ///
    /// ⚠ 不碰原版标题控件本身（只 SetActive(false) 隐藏），也不删任何 CSV 键。
    /// ⚠ `NewGamePerksUI.sorted` 的**排序语义**不动：我们只做子集过滤，元素顺序保持 Open 时的
    ///   cost 排序（组内仍按 cost；分页/预设窗口依赖的「sorted=当前显示集」语义不变）。
    /// </summary>
    internal static class PerkTabs
    {
        /// <summary>「全部」tab 的 id（其余 tab id = 组名本身，见 PerkCategories.GroupNames 8 组）。</summary>
        internal const string TabAll = "all";

        internal const string TabAllKey = "dsp_perk_tab_all";
        internal const string GroupAllKey = "dsp_perk_group_all";
        internal const string GroupHeaderKey = "dsp_perk_group_header";

        private static List<StartingPerk> _all;                 // Open 时抓的全量（原版 cost 排序）
        private static string _currentTab = TabAll;
        private static readonly List<Button> _tabButtons = new List<Button>();
        private static readonly List<TextMeshProUGUI> _tabLabels = new List<TextMeshProUGUI>();
        private static RectTransform _tabBar;
        private static RectTransform _rightSlot;                // 右上角控件组（来源/类型/搜索）的右锚点容器
        private static TextMeshProUGUI _origLabel;
        private static TextMeshProUGUI _groupHeader;            // 组头一行小字（当前分组 · 数量）

        private const float TabWidth = 74f;    // 9 个标签（全部 + 8 组）：9×74 + 8×2 = 682px
        private const float TabGap = 2f;

        /// <summary>标签栏的 RectTransform（PerkFilters 把三个筛选下拉 + 搜索框挂到它右侧，同一套坐标系）。</summary>
        internal static RectTransform TabBar { get { return _tabBar; } }

        /// <summary>Open 时抓的全量（原版 cost 排序）；点数下拉据此动态生成实际存在的档位。</summary>
        internal static List<StartingPerk> AllPerks { get { return _all; } }

        /// <summary>
        /// 右上角控件组（来源 / 类型 / 点数 / 搜索框）的容器 —— **右锚点坐标系**。
        ///
        /// 背景（2026-12-06 玩家反馈：类型下拉不显示、搜索框出框、mod 名被截断）：
        /// 旧布局把控件挂在标签栏（宽高都复制自「可用特性」标题，宽度未知）里，用固定像素 x
        /// 从左往右排；搜索框却用右锚点，两套坐标系混用 ⇒ 互相重叠/溢出。
        ///
        /// 现在统一挂到这里，规则只有两条：
        ///   · 右边缘 = 标签栏**父节点**（内容框）的右边缘（anchor=(1,1)、pivot=(1,1)）；
        ///   · 顶边   = 标签栏的顶边（y 轴完全复制标签栏）。
        /// 所以面板/内容框在 prefab 里多宽，右侧控件组就自动贴到多宽，不写死 1110。
        /// 子控件统一用 anchorMin=anchorMax=(1,1)、pivot=(1,1)、anchoredPosition=(负数, RowOffsetY) 从右往左排。
        /// </summary>
        internal static RectTransform RightSlot { get { return _rightSlot; } }

        /// <summary>标签行右侧的可用起点 x（往右依次排 来源 / 类型 / 搜索）。</summary>
        internal static float TabRowRightX
        {
            get { return TabWidth * (PerkCategories.GroupNames.Length + 1) + TabGap * PerkCategories.GroupNames.Length + 10f; }
        }

        /// <summary>标签行的高度（PerkFilters 用它对镜像）. </summary>
        internal const float TabRowHeight = 30f;

        /// <summary>
        /// 当前 tab（组）∩ 来源 ∩ 类型 ∩ 点数 的子集（搜索在此基础上再过滤）。
        /// 顺序保持 _all 的原序（= Open 时的 cost 排序）。
        /// 多组归属的特质在每个所属组都出现（PerkCategories.InGroup）。
        /// </summary>
        internal static List<StartingPerk> CurrentTabSource()
        {
            if (_all == null) return null;
            var result = new List<StartingPerk>();
            for (int i = 0; i < _all.Count; i++)
            {
                var p = _all[i];
                if (p == null) continue;
                if (_currentTab != TabAll && !PerkCategories.InGroup(p.id, _currentTab)) continue;
                if (!PerkFilters.Passes(p)) continue;
                result.Add(p);
            }
            return result;
        }

        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class OpenPatch
        {
            private static void Postfix()
            {
                try { BuildTabBar(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质页签：挂标签栏失败 " + e.Message); }
                try { PerkFilters.OnOpen(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂下拉条失败 " + e.Message); }
                // 搜索框也挂在这一行（必须最后做：标签栏每次 Open 重建，先建栏再挂控件）
                try { PerkSearch.OnTabBarBuilt(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质搜索：挂搜索框失败 " + e.Message); }
            }
        }

        private static void BuildTabBar()
        {
            var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
            var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
            if (frame == null || sorted == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质页签：拿不到 frame/sorted，跳过"); return; }
            if (frame.availableSlots == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质页签：REV16 找不到 availableSlots，跳过"); return; }

            // 每次打开重新抓全量（Open 里 sorted 刚按 cost 排好）
            _all = new List<StartingPerk>(sorted);
            _currentTab = TabAll;

            var label = frame.availableLabel;
            if (label == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质页签：找不到 availableLabel，跳过"); return; }
            _origLabel = label;

            // 标签栏挂在标题同一个父节点上，用标题自己的 RectTransform 当定位参照
            var parent = label.transform.parent;
            var labelRt = label.rectTransform;
            if (_tabBar != null)
            {
                try { UnityEngine.Object.Destroy(_tabBar.gameObject); } catch { }
                _tabBar = null;
            }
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

            // 右上角控件组容器：和标签栏同一个父节点、同一条水平线，但贴父节点右边缘。
            // 必须在 BuildTabBar 里建（PerkFilters/PerkSearch 随后都往它下面挂控件）。
            _rightSlot = EnsureRightSlot(barRt, parent);

            // 原标题隐藏（控件本身不动，随时能恢复）
            label.gameObject.SetActive(false);

            _tabButtons.Clear();
            _tabLabels.Clear();
            float x = 0f;
            // tab 0 = 全部，其后 7 组（PerkCategories.GroupNames 顺序）
            AddTabButton(barRt, frame, TabLabel(TabAllKey, "全部"), new Vector2(x, 0f), TabWidth, 30f, TabAll);
            x += TabWidth + TabGap;
            foreach (var group in PerkCategories.GroupNames)
            {
                AddTabButton(barRt, frame, group, new Vector2(x, 0f), TabWidth, 30f, group);
                x += TabWidth + TabGap;
            }

            // 组头一行小字：挪到标签行**下方**（owner 2026-12-05 把下拉/搜索挪进标签行右侧，
            // 这里再占右端会和它们重叠），显示「当前分组 · 数量」。
            // 2026-12-07：同一纵带最左边挂上了「存读预设」按钮（PerkPresets，左锚点、面板左边 +24 起、宽 78），
            // 组头小字改为从该按钮右侧 8px 起（PerkFilters.RowLeftReservedX()），否则会被按钮底板压住。
            if (_groupHeader != null)
            {
                try { UnityEngine.Object.Destroy(_groupHeader.gameObject); } catch { }
                _groupHeader = null;
            }
            float hx = 2f, hw = TabRowRightX - 4f;
            try
            {
                var prt = parent as RectTransform;
                if (prt != null)
                {
                    var hc = new Vector3[4];
                    barRt.GetWorldCorners(hc);                                     // [0] = 左下角
                    float barLeft = prt.InverseTransformPoint(hc[0]).x - prt.rect.xMin;  // 标签栏左边缘相对父容器左边
                    hx = PerkFilters.RowLeftReservedX() - barLeft;
                    hw = TabRowRightX - 4f - hx;
                    if (hw < 40f) { hx = 2f; hw = TabRowRightX - 4f; }              // 算不出来时退回原样
                }
            }
            catch { }
            var hgo = new GameObject("dsp_perk_group_header");
            var hrt = hgo.AddComponent<RectTransform>();
            hgo.transform.SetParent(barRt, false);
            hrt.anchorMin = new Vector2(0f, 1f);
            hrt.anchorMax = new Vector2(0f, 1f);
            hrt.pivot = new Vector2(0f, 1f);
            hrt.anchoredPosition = new Vector2(hx, -(TabRowHeight + 2f));
            hrt.sizeDelta = new Vector2(hw, 22f);
            _groupHeader = hgo.AddComponent<TextMeshProUGUI>();
            try
            {
                _groupHeader.font = label.font;
                _groupHeader.fontSharedMaterial = label.fontSharedMaterial;
            }
            catch { }
            _groupHeader.fontSize = 15f;
            _groupHeader.enableAutoSizing = false;
            _groupHeader.alignment = TextAlignmentOptions.Left;
            _groupHeader.raycastTarget = false;
            var c = _groupHeader.color; _groupHeader.color = new Color(c.r, c.g, c.b, 0.75f);

            ReapplyCurrent();
            DiagSwitch.Log(Plugin.LogTag + " 特质页签：标签栏已挂上（全部 + " + PerkCategories.GroupNames.Length + " 组，共 "
                      + _all.Count + " 个特质），bar rect=" + barRt.rect.ToString());
        }

        /// <summary>
        /// 建（或复用）右上角控件容器。**只复制标签栏的 y 轴**：
        /// 同一 anchorMin/Max.y、pivot.y、anchoredPosition.y、sizeDelta.y ⇒ 容器顶边与标签行顶边严格重合
        /// （Unity 的 rect 由这四项完全决定，固定锚点和 stretch 锚点都成立）。
        /// x 轴则钉死父节点右边缘：anchor=(1,1)、pivot=(1,1)、anchoredPosition.x=0。
        ///
        /// ⚠ 容器是标签栏的**兄弟节点**而不是子节点：标签栏每次 Open 都会销毁重建，
        ///   容器若跟着一起没，搜索框/下拉每次都要重建，还容易撞上 Unity 延迟销毁的旧对象。
        /// </summary>
        private static RectTransform EnsureRightSlot(RectTransform bar, Transform parent)
        {
            if (bar == null || parent == null) return null;

            if (_rightSlot != null && _rightSlot.parent != parent)
            {
                // 窗口重开换了父节点：旧容器随旧面板一起销毁（Unity 的 == 已判 null 时不会走到这里）
                try { UnityEngine.Object.Destroy(_rightSlot.gameObject); } catch { }
                _rightSlot = null;
            }
            if (_rightSlot == null)
            {
                var go = new GameObject("dsp_perk_right_slot");
                _rightSlot = go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                go.SetActive(true);   // ⚠ REV16 模板里自建节点也显式激活，避免「建了但看不见」
            }

            var rt = _rightSlot;
            rt.anchorMin = new Vector2(1f, bar.anchorMin.y);
            rt.anchorMax = new Vector2(1f, bar.anchorMax.y);
            rt.pivot = new Vector2(1f, bar.pivot.y);
            rt.anchoredPosition = new Vector2(0f, bar.anchoredPosition.y);
            rt.sizeDelta = new Vector2(0f, bar.sizeDelta.y);
            rt.localScale = Vector3.one;
            try { rt.SetAsLastSibling(); } catch { }   // 画在标签栏之上
            try
            {
                var prt = parent as RectTransform;
                DiagSwitch.Log(Plugin.LogTag + " 特质页签：右锚点容器就位（父=" + parent.name
                          + " 父宽=" + (prt != null ? prt.rect.width : 0f)
                          + "，来源/类型/搜索框从右边缘向左 " + PerkFilters.SourceX()
                          + "/" + PerkFilters.TypeX() + "/" + PerkFilters.SearchX() + "）");
            }
            catch { }
            return rt;
        }

        private static string TabLabel(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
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
            txt.fontSize = 17f;
            txt.enableAutoSizing = true;
            txt.fontSizeMin = 8f;
            txt.fontSizeMax = 18f;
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

        /// <summary>当前页签（组）切换：重算「组 ∩ 来源 ∩ 类型」管线并重画。</summary>
        internal static void SelectTab(string tabId)
        {
            _currentTab = tabId ?? TabAll;
            ReapplyCurrent();
        }

        /// <summary>
        /// 重算整条显示管线：组 ∩ 来源 ∩ 类型 ∩ 点数 → sorted → page=0 → Rebuild，
        /// 然后让搜索框按当前文本在新的子集上再过滤一遍。
        /// PerkFilters 下拉变化也走这里（单一入口，保证三个控件永远看到同一份状态）。
        /// </summary>
        internal static void ReapplyCurrent()
        {
            try
            {
                if (_all == null) return;   // ⚠ REV16 结构变化等早退时，绝不碰原版 sorted（清空 = 列表全没）
                var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                var src = CurrentTabSource();
                if (sorted != null)
                {
                    sorted.Clear();
                    if (src != null) sorted.AddRange(src);
                }
                PerkSearch.SetTabSource(src);
                try { ModReflect.SetStatic(typeof(NewGamePerksUI), "page", 0); } catch { }
                try { ModReflect.CallStatic(typeof(NewGamePerksUI), "Rebuild"); } catch { }
                SetActiveTab(_currentTab);
                UpdateGroupHeader(src);
                PerkSearch.ReapplyCurrent();
                DiagSwitch.Log(Plugin.LogTag + " 特质页签：切到「" + _currentTab + "」，显示 " + (sorted != null ? sorted.Count : 0) + " 个");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质页签：切换失败 " + e.Message);
            }
        }

        private static void UpdateGroupHeader(List<StartingPerk> src)
        {
            if (_groupHeader == null) return;
            try
            {
                string group = _currentTab == TabAll ? TabLabel(GroupAllKey, "全部") : _currentTab;
                string tpl = TabLabel(GroupHeaderKey, "当前分组：{0} · {1} 个");
                string text;
                try { text = string.Format(tpl, group, src != null ? src.Count : 0); }
                catch { text = group + " · " + (src != null ? src.Count : 0) + " 个"; }
                _groupHeader.text = text;
            }
            catch { }
        }

        /// <summary>高亮当前 tab（当前标签加粗放大，其余还原）。</summary>
        private static void SetActiveTab(string tabId)
        {
            var tabs = new List<string> { TabAll };
            tabs.AddRange(PerkCategories.GroupNames);
            for (int i = 0; i < tabs.Count; i++)
            {
                bool on = tabs[i] == tabId;
                if (i < _tabLabels.Count && _tabLabels[i] != null)
                {
                    try
                    {
                        _tabLabels[i].fontStyle = on ? FontStyles.Bold : FontStyles.Normal;
                        _tabLabels[i].fontSizeMax = on ? 20f : 18f;
                    }
                    catch { }
                }
            }
        }
    }
}
