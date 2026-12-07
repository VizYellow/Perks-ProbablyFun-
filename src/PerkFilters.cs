using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面右上角的**三个筛选下拉条**（owner 2026-12-05 来源按 mod 分列；2026-12-07 加「点数」）。
    ///
    /// 来源下拉选项（**运行时动态生成**）：
    ///   · "来源：所有" → 全部（owner 2026-12-07：只有「所有」保留「来源：」前缀）
    ///   · "原版" → `StartingPerk.source` 为空的（原版硬编码的 48 个）
    ///   · 每个已装 mod 一行（`ModLoader.Mods` → `Manifest.Name`），**只显示 mod 名**、不带前缀（150px 放不下）
    ///
    /// 关键发现：`StartingPerk.source`（ModHelper.cs:421）由 `AddStartingPerk(modId, …)` 自动写入，
    /// 每个 mod 注册的特质自带来源 modId —— 不需要前缀猜测，直接精确匹配。
    ///
    /// 类型下拉：所有 / 正面 / 中性 / 负面（owner 2026-12-07：全部去掉「类型：」前缀）。
    /// 点数下拉：所有 + **本局界面上实际出现的点数档**（-3/-2/-1/0/+1/+2/+3 …，口径见 PerkPointSign.SignedNumber）。
    /// </summary>
    internal static class PerkFilters
    {
        /// <summary>来源筛选：null = 所有，"" = 原版，modId = 特定 mod。</summary>
        private static string _sourceModId;

        private static int _typeIdx;      // 0=所有 1=正面 2=中性 3=负面
        private static int _pointIdx;     // 0=所有 1..=_pointCosts[_pointIdx-1]

        private static GameObject _typeRoot;     // 类型下拉根节点（Open 时重置选择用）
        private static GameObject _pointRoot;    // 点数下拉根节点

        /// <summary>点数下拉的档位（去重后的 perk.cost，按展示值 -cost 升序 = cost 降序）。</summary>
        private static readonly List<int> _pointCosts = new List<int>();

        /// <summary>来源下拉的选项列表（OnOpen 时动态填充）。</summary>
        private static readonly List<string> _sourceModIds = new List<string>();  // 索引 → modId（null=所有、""=原版）
        private static readonly List<string> _typeOptionKeys = new List<string>
        {
            "dsp_perk_filter_type_all", "dsp_perk_filter_type_positive",
            "dsp_perk_filter_type_neutral", "dsp_perk_filter_type_negative",
        };
        private static readonly List<string> _typeFallbacks = new List<string>
        {
            "所有", "正面", "中性", "负面",   // owner 2026-12-07：去掉「类型：」前缀
        };

        // 布局（2026-12-07 owner 二次回退：搜索框常驻可见、三个下拉的下箭头恢复）
        //   本行 = 标签栏下方独立一行，仍用 PerkTabs.RightSlot 的右锚点坐标系。
        //
        //   父容器 = PerkTabs.RightSlot：右边缘 = 内容框右边缘、顶边 = 原「可用特性」标题行顶边
        //   （anchorMin=anchorMax=(1,1)、pivot=(1,1)、anchoredPosition.x 负数向左）
        //
        //   标签按钮行（分类标签）：y 0 — -30（从右槽顶边往下算）
        //   本行：                  y -34 — -60（RowOffsetY = -(TabRowHeight 30 + 4)）
        //     ⇒ 顶边在标签按钮底边之下 4px；底边距下方特质格顶边 6px（Grid 顶边在右槽 y=-66）
        //
        //   从右往左（x 为相对父容器右边缘的负数）：搜索输入框 | 点数 | 类型 | 来源
        //     -10 ┤ [搜索 180]            左边缘 -190
        //    -193 ┤ [点数 58]             左边缘 -251
        //    -254 ┤ [类型 68]             左边缘 -322
        //    -325 ┤ [来源 150]            左边缘 -475
        //
        // 整行含右边距 = 10 + 180 + 3 + 58 + 3 + 68 + 3 + 150 = 475
        // 面板父宽实测 1110（prefab Panel 1110×958）⇒ 本行左边界 = 1110 - 475 = 635。
        //   · 搜索框可用文本区：最保守按 35px 内边距算 = 180 - 35 = 145px ≥ 120px（打字看得见）。
        //   · 三个下拉不必压缩：来源 150 时 caption 文本区 = 150 - 35 = 115px，
        //     「来源：所有」5 个全角字 ≈70px，仍有余量。
        // 2026-12-07（owner「存读预设也挪到下一行的位置，放最左边」）：
        //   本行最左端是「存读预设」按钮（PerkPresets）：左锚点、左边缘 = LeftMargin(24)，宽 78 ⇒ 右边缘 102。
        //   与本行左边界 635 中间空 533px，不碰撞；LeftMargin 从 10 调到 24 见 PerkPresets 的「超框」说明。
        //   同一纵带的组头小字（PerkTabs 的 hrt）从 RowLeftReservedX()（= 24 + 78 + 8 = 110）起，给按钮让位。
        // 顺序（左→右）：存读预设 | 组头小字 | ……空…… | 来源 | 类型 | 点数 | 搜索输入框。
        //   面板实际宽度由右/左锚点自动适配，不写死。
        internal const float RightMargin = 10f;      // 控件组距父容器右边缘
        internal const float LeftMargin = 24f;       // 本行左端留白（「存读预设」按钮左边缘）
        internal const float PresetButtonWidth = 78f;   // 「存读预设」按钮宽（PerkTabs 的组头小字据此让位）
        // 与同一行三个下拉的 DropHeight 一致（原来 28 vs 26 差 2px，同排看起来不齐）。
        internal const float PresetButtonHeight = 26f;
        internal const float SourceWidth = 150f;     // 本体 150；太长的 mod 名靠展开列表放宽（SourceListWidth）
        internal const float TypeWidth = 68f;
        internal const float PointWidth = 58f;
        internal const float DropGap = 3f;
        internal const float DropHeight = 26f;
        internal const float SearchWidth = 180f;     // 常驻搜索输入框宽（PerkSearch 用；保证可用文本区 ≥120px）

        // 四个方法返回的都是**右锚点坐标**（0 = 父容器右边缘，负数 = 向左）。
        /// <summary>来源下拉右边缘。</summary>
        internal static float SourceX() { return TypeX() - TypeWidth - DropGap; }
        /// <summary>类型下拉右边缘。</summary>
        internal static float TypeX() { return PointX() - PointWidth - DropGap; }
        /// <summary>点数下拉右边缘。</summary>
        internal static float PointX() { return SearchX() - SearchWidth - DropGap; }
        /// <summary>搜索输入框右边缘（常驻，最右侧）。</summary>
        internal static float SearchX() { return -RightMargin; }
        /// <summary>
        /// 标签栏**下方独立一行**：顶边 = 标签按钮底边（-TabRowHeight）再下 4px。
        /// 标签按钮高 30 ⇒ 本行顶边 -34、底边 -60（高 26），恰好在下方特质格顶边（-66）之上 6px，
        /// 不再与分类标签抢同一行。
        /// </summary>
        internal static float RowOffsetY() { return -(PerkTabs.TabRowHeight + 4f); }

        /// <summary>「存读预设」按钮右边缘（本行左锚点坐标：从左往右，0 = 父容器左边缘）。</summary>
        internal static float PresetButtonRightX() { return LeftMargin + PresetButtonWidth; }

        /// <summary>
        /// 本行左端为「存读预设」按钮预留到的 x（按钮右边缘再留 8px 间隙）。
        /// PerkTabs 的组头小字（hrt）与本行同一纵带、也左对齐，从这之后起，避免被按钮压住。
        /// </summary>
        internal static float RowLeftReservedX() { return PresetButtonRightX() + 8f; }

        /// <summary>
        /// 把控件钉到右锚点坐标系：右边缘 = 父容器右边缘 + x（x 为负），顶边 = 父容器顶边 + RowOffsetY。
        /// PerkFilters / PerkSearch 共用，保证三个下拉和搜索框永远在同一条水平线上。
        /// </summary>
        internal static void ApplyRightAnchor(RectTransform rt, float x, float width, float height)
        {
            if (rt == null) return;
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(x, RowOffsetY());
            rt.sizeDelta = new Vector2(width, height);
            rt.localScale = Vector3.one;
        }

        /// <summary>modId → 显示名（OnOpen 时从 ModLoader.Mods 灌入）。</summary>
        private static readonly Dictionary<string, string> _modNames = new Dictionary<string, string>();

        /// <summary>这条特质过不过当前的三个下拉筛选（来源 ∩ 类型 ∩ 点数）。</summary>
        internal static bool Passes(StartingPerk p)
        {
            if (p == null) return false;

            // 来源筛选
            if (_sourceModId != null)
            {
                string perkSource = p.source ?? "";
                if (_sourceModId == "" && !string.IsNullOrEmpty(perkSource)) return false;  // 要原版，但这条是 mod 的
                if (_sourceModId != "" && perkSource != _sourceModId) return false;         // 要特定 mod，不匹配
            }

            // 类型筛选
            if (_typeIdx > 0)
            {
                try
                {
                    var want = _typeIdx == 1 ? StartingPerk.StartingPerkType.POSITIVE
                             : _typeIdx == 2 ? StartingPerk.StartingPerkType.NEUTRAL
                             : StartingPerk.StartingPerkType.NEGATIVE;
                    if (p.type != want) return false;
                }
                catch { return false; }
            }

            // 点数筛选：档位直接存 perk.cost（与界面 SignedNumber 的展示值一一对应，不必比字符串）
            if (_pointIdx > 0)
            {
                int idx = _pointIdx - 1;
                if (idx >= _pointCosts.Count) return false;            // 选项已刷新、旧索引失效
                try { if (p.cost != _pointCosts[idx]) return false; }
                catch { return false; }
            }
            return true;
        }

        /// <summary>由 PerkTabs.OpenPatch 在标签栏建好后调用（保证 Open 时序只有一条入口）。</summary>
        internal static void OnOpen()
        {
            var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
            var mgr = CustomUIManager.Instance;
            if (frame == null || mgr == null || mgr.dropdownPrefab == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：拿不到界面/下拉 prefab，跳过");
                return;
            }
            var parent = frame.panel != null ? (Transform)frame.panel : frame.transform;
            if (parent == null) return;

            // 统一坐标系：挂到 PerkTabs 建好的右锚点容器（右边缘=内容框右边缘，顶边=标签行顶边）。
            var slot = PerkTabs.RightSlot;
            var host = slot != null ? (Transform)slot : parent;
            if (slot == null) DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：右锚点容器缺失，退回面板坐标系");

            // 来源下拉：每次 Open 都刷新选项（mod 列表可能变）；类型/点数下拉复用已有节点。
            BuildSourceDropdown(host, mgr.dropdownPrefab);
            BuildTypeDropdown(host, mgr.dropdownPrefab);
            BuildPointDropdown(host, mgr.dropdownPrefab);

            _typeIdx = 0;
            if (_typeRoot != null)
            {
                var dd = _typeRoot.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd != null) { dd.SetValueWithoutNotify(0); dd.RefreshShownValue(); }
            }
            _pointIdx = 0;
            if (_pointRoot != null)
            {
                var dd = _pointRoot.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd != null) { dd.SetValueWithoutNotify(0); dd.RefreshShownValue(); }
            }
            PerkTabs.ReapplyCurrent();
        }

        // ---------------------------------------------------------------- 来源下拉

        private static void BuildSourceDropdown(Transform host, GameObject prefab)
        {
            const string name = "dsp_perk_filter_source";
            _sourceModId = null;
            _sourceModIds.Clear();

            try
            {
                // ① 哪些 mod **真的注册了特质**：扫全部特质，按 StartingPerk.source 归类
                //    （owner 2026-12-05：没有新增特质的 mod 不要出现在来源列表里）
                var sourceIds = new HashSet<string>();
                try
                {
                    foreach (var p in StartingPerkList.AllPerkDefinitionsWithMods())
                    {
                        if (p == null) continue;
                        if (string.IsNullOrEmpty(p.source)) continue;   // 原版（source 为空）
                        sourceIds.Add(p.source);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：扫特质来源失败 " + e.Message); }

                // ② modId → 显示名：只收**已启用 + 真的带特质**的 mod
                _modNames.Clear();
                var orderedModIds = new List<string>();
                try
                {
                    foreach (var mod in ModLoader.Mods)
                    {
                        if (mod?.Manifest == null) continue;
                        string mid = mod.Manifest.ID;
                        string mname = mod.Manifest.Name;
                        if (string.IsNullOrEmpty(mid) || string.IsNullOrEmpty(mname)) continue;
                        if (!mod.IsEnabled) continue;              // 未激活的不列（owner 2026-12-05）
                        if (!sourceIds.Contains(mid)) continue;     // 没新增特质的不列
                        if (_modNames.ContainsKey(mid)) continue;
                        _modNames[mid] = mname;
                        orderedModIds.Add(mid);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：枚举 ModLoader.Mods 失败 " + e.Message); }

                // ③ 选项列表：[0] 所有  [1] 原版  [2+] 各 mod
                //    owner 2026-12-07：只有「所有」保留「来源：」前缀；原版和 mod 名都只显示名字
                //    （本体 150px 放不下 mod 名 + 前缀；展开列表按最长项单独放宽）。
                //    「来源：所有」本体放得下：caption 字号 14、文本区 = 150-35 = 115px，
                //    5 个全角字 ≈ 70px，余量约 45px（见下面 SourceListWidth 的实测口径）。
                var labels = new List<string>();
                _sourceModIds.Add(null);
                labels.Add(Label("dsp_perk_filter_source_all", "来源：所有"));
                _sourceModIds.Add("");
                labels.Add(Label("dsp_perk_filter_source_vanilla", "原版"));
                for (int i = 0; i < orderedModIds.Count; i++)
                {
                    string mid = orderedModIds[i];
                    _sourceModIds.Add(mid);
                    labels.Add(_modNames[mid]);
                }

                // ④ 建 / 刷新下拉（统一挂到右锚点容器 host）
                var found = FindNamed(host, name);
                GameObject go = found != null ? found.gameObject : null;
                if (go == null)
                {
                    go = UnityEngine.Object.Instantiate(prefab, host, false);
                    go.name = name;
                    go.SetActive(true);
                }
                else if (go.transform.parent != host)
                {
                    go.transform.SetParent(host, false);
                    go.SetActive(true);
                }

                var rt = go.GetComponent<RectTransform>();
                // 右锚点：右边缘 = 内容框右边缘 -295，宽 150；顶边 = 标签栏下方独立一行（RowOffsetY）
                ApplyRightAnchor(rt, SourceX(), SourceWidth, DropHeight);

                var existing = go.GetComponentInChildren<TMP_Dropdown>(true);
                if (existing == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：来源下拉创建失败");
                    return;
                }
                try { go.SetActive(true); } catch { }   // 下拉常驻可见（按名字复用的旧节点也重新点亮）

                // bug 4：展开列表宽度来自 template，模板不改的话选项仍按旧宽度裁字。
                // 本体只有 150，长 mod 名要在**展开列表**里完整显示（列表可以比本体宽，但不能探出内容框）。
                FitDropdownTemplate(existing, SourceListWidth(existing, labels));

                existing.ClearOptions();
                existing.AddOptions(labels);
                existing.SetValueWithoutNotify(0);
                existing.RefreshShownValue();
                existing.interactable = true;

                existing.onValueChanged.RemoveAllListeners();
                existing.onValueChanged.AddListener(delegate (int i)
                {
                    _sourceModId = i < _sourceModIds.Count ? _sourceModIds[i] : null;
                    PerkTabs.ReapplyCurrent();
                });

                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：来源下拉已刷新（" + labels.Count + " 个选项，"
                          + orderedModIds.Count + " 个带特质的已启用 mod）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：来源下拉失败 " + e.Message);
            }
        }

        /// <summary>在 host 的孩子里按名字找（只找直接子节点：我们的控件都直接挂在 RightSlot 下）。</summary>
        private static Transform FindNamed(Transform host, string name)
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

        /// <summary>
        /// 来源展开列表的目标宽度：本体固定 150，长 mod 名靠**展开列表放宽**来完整显示。
        /// 展开列表由 FitDropdownTemplate 统一「右边缘贴本体右边缘、向左加宽」，所以可用宽 =
        ///   本体右边界到内容框左边缘 = (panelW + SourceX()) - 0 = panelW - 295
        ///   ⇒ panelW=1110 时约 815px，350 的上限远在其内，绝不会探出内容框（也不会向右越界）。
        /// 测量用 **itemText**（展开行实际字体 20px），不是 captionText（本体字体 14px）；
        /// 用 caption 量会低估，长 mod 名在展开行里只能被自动缩字。40 = 行左右内边距(≈20.5) + 余量。
        /// 文本测量失败时退回本体宽（行为同旧版）。
        /// </summary>
        private static float SourceListWidth(TMP_Dropdown dd, List<string> labels)
        {
            float needed = SourceWidth;
            try
            {
                // 展开行用 itemText（20px）；老 prefab 没有 itemText 时退回 captionText。
                var t = dd != null ? (dd.itemText != null ? dd.itemText : dd.captionText) : null;
                if (t != null && labels != null)
                {
                    for (int i = 0; i < labels.Count; i++)
                    {
                        float w = t.GetPreferredValues(labels[i], 0f, 0f).x + 40f;  // 40：左右内边距 + 余量
                        if (w > needed) needed = w;
                    }
                }
            }
            catch { }
            return Mathf.Clamp(needed, SourceWidth, 350f);
        }

        /// <summary>
        /// 把 TMP_Dropdown 的展开列表宽度设成 `width`（bug 4：mod 名被截断）。
        /// 通常传本体宽；来源下拉会按最长 mod 名放宽（SourceListWidth），列表比本体宽但不探出内容框。
        /// TMP_Dropdown 的展开项宽来自 inactive 的 `template`，只改下拉根节点没用：
        ///   · 固定宽度：直接把 sizeDelta.x 设成目标宽 width；
        ///   · **横向 stretch**（游戏 DropdownPrefab 的 Template/Item 就是这种）：
        ///     sizeDelta.x 表示「比本体多出来的宽度」，设成 width - 本体宽，同时把 pivot.x 收到 1、
        ///     anchoredPosition.x 归 0 —— 多出来的宽度全部**向左**铺，右边缘始终贴本体右边缘
        ///     （不会向右探出内容框，也不会盖到标签栏）。只把 sizeDelta.x 设成绝对值会撑坏。
        /// </summary>
        private static void FitDropdownTemplate(TMP_Dropdown dd, float width)
        {
            if (dd == null) return;
            var tpl = dd.template;
            if (tpl == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：下拉没有 template，展开项宽度无法修正"); return; }

            bool tplStretchX = Mathf.Abs(tpl.anchorMin.x - tpl.anchorMax.x) > 0.001f;
            if (tplStretchX)
            {
                // 本体宽 = template 的父节点（下拉根节点）宽。stretch 时 template 的 rect 会随本体变，
                // 上一次放宽后它已经比本体宽，不能拿它当基准；父节点宽始终是固定本体宽。
                var parentRt = tpl.parent as RectTransform;
                float bodyWidth = parentRt != null ? parentRt.rect.width : tpl.rect.width;
                float extra = width - bodyWidth;
                if (Mathf.Abs(extra) > 0.5f)
                {
                    var s = tpl.sizeDelta;
                    s.x = extra;
                    tpl.sizeDelta = s;
                    var p = tpl.pivot; p.x = 1f; tpl.pivot = p;
                    var ap = tpl.anchoredPosition; ap.x = 0f; tpl.anchoredPosition = ap;
                }
                else if (Mathf.Abs(tpl.sizeDelta.x) > 0.5f)
                {
                    var s = tpl.sizeDelta; s.x = 0f; tpl.sizeDelta = s;   // 选项变短：收回本体宽
                }
            }
            else
            {
                var s = tpl.sizeDelta;
                s.x = width;
                tpl.sizeDelta = s;
            }

            try
            {
                foreach (var rt in tpl.GetComponentsInChildren<RectTransform>(true))
                {
                    if (rt == null || rt == tpl) continue;
                    string n = rt.name ?? "";
                    if (!n.StartsWith("Item")) continue;                   // 只改选项模板行（Item / Item Label…）
                    bool stretchX = Mathf.Abs(rt.anchorMin.x - rt.anchorMax.x) > 0.001f;
                    if (stretchX) continue;                                // 宽度已跟随 template
                    var s = rt.sizeDelta;
                    s.x = width;
                    rt.sizeDelta = s;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：展开项宽度修正失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 类型下拉

        /// <summary>
        /// 类型下拉：存在就复用（窗口重开时 RightSlot 里的节点通常还在），不存在才克隆 prefab。
        /// 位置/尺寸每次都按右锚点重算，避免复用旧坐标系的位置。
        /// </summary>
        private static void BuildTypeDropdown(Transform host, GameObject prefab)
        {
            const string name = "dsp_perk_filter_type";
            try
            {
                var found = FindNamed(host, name);
                GameObject go = found != null ? found.gameObject : null;
                if (go == null)
                {
                    go = UnityEngine.Object.Instantiate(prefab, host, false);
                    go.name = name;
                    go.SetActive(true);
                }
                else if (go.transform.parent != host)
                {
                    go.transform.SetParent(host, false);
                    go.SetActive(true);
                }

                // 右锚点：右边缘 = 内容框右边缘 -224（点数下拉左边 3px），宽 68
                ApplyRightAnchor(go.GetComponent<RectTransform>(), TypeX(), TypeWidth, DropHeight);
                _typeRoot = go;
                try { go.SetActive(true); } catch { }   // 下拉常驻可见（按名字复用的旧节点也重新点亮）

                var element = CustomUIElement.Bind(go, name);
                var dd = element != null ? element.dropdown : go.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：下拉 prefab 里没有 TMP_Dropdown（" + name + "），跳过");
                    return;
                }

                FitDropdownTemplate(dd, TypeWidth);

                // 选项固定：首次建或数量对不上时才重写，之后每次 Open 只重置选择
                if (dd.options == null || dd.options.Count != _typeOptionKeys.Count)
                {
                    var options = new List<string>();
                    for (int i = 0; i < _typeOptionKeys.Count; i++) options.Add(Label(_typeOptionKeys[i], _typeFallbacks[i]));
                    dd.ClearOptions();
                    dd.AddOptions(options);
                }
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
                dd.onValueChanged.AddListener(delegate (int i) { _typeIdx = i; PerkTabs.ReapplyCurrent(); });

                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：已挂 " + name + "（选项 " + dd.options.Count + " 个）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂 " + name + " 失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 点数下拉

        /// <summary>
        /// 点数下拉（owner 2026-12-07「新增分类：点数」）：
        ///   · 选项 = 所有 + **本局界面上实际出现的 cost 档**（动态生成，不写死全集）；
        ///   · 展示值走 `PerkPointSign.SignedNumber`（cost>0 → "-N"、cost<0 → "+N"、0 → "0"），
        ///     即 -3 / -2 / -1 / 0 / +1 / +2 / +3 由大到小（cost 降序）；
        ///   · 数字与符号跨语言通用 ⇒ 档位不需要 CSV 键，只有「所有」用 dsp_perk_filter_point_all。
        /// 每次 Open 都重建选项（可用特质集合可能变），并回到「所有」。
        /// </summary>
        private static void BuildPointDropdown(Transform host, GameObject prefab)
        {
            const string name = "dsp_perk_filter_point";
            _pointIdx = 0;
            _pointCosts.Clear();
            try
            {
                // ① 扫当前可用特质，收集实际存在的点数档（去重）
                var tiers = new HashSet<int>();
                try
                {
                    var all = PerkTabs.AllPerks;
                    if (all != null)
                    {
                        for (int i = 0; i < all.Count; i++)
                        {
                            var p = all[i];
                            if (p == null) continue;
                            try { tiers.Add(p.cost); } catch { }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：扫点数档失败 " + e.Message); }

                // cost 降序 == 展示值（-cost）升序：-3 -2 -1 0 +1 +2 +3
                var sorted = new List<int>(tiers);
                sorted.Sort(delegate (int a, int b) { return b.CompareTo(a); });
                _pointCosts.AddRange(sorted);

                // ② 选项：[0] 所有，其余 = SignedNumber(cost)
                var labels = new List<string>();
                labels.Add(Label("dsp_perk_filter_point_all", "所有"));
                for (int i = 0; i < _pointCosts.Count; i++)
                    labels.Add(PerkPointSign.SignedNumber(_pointCosts[i]));

                // ③ 建 / 复用节点
                var found = FindNamed(host, name);
                GameObject go = found != null ? found.gameObject : null;
                if (go == null)
                {
                    go = UnityEngine.Object.Instantiate(prefab, host, false);
                    go.name = name;
                    go.SetActive(true);
                }
                else if (go.transform.parent != host)
                {
                    go.transform.SetParent(host, false);
                    go.SetActive(true);
                }

                // 右锚点：右边缘 = 内容框右边缘 -163（搜索框左边 3px），宽 58
                ApplyRightAnchor(go.GetComponent<RectTransform>(), PointX(), PointWidth, DropHeight);
                _pointRoot = go;
                try { go.SetActive(true); } catch { }   // 下拉常驻可见（按名字复用的旧节点也重新点亮）

                var element = CustomUIElement.Bind(go, name);
                var dd = element != null ? element.dropdown : go.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：下拉 prefab 里没有 TMP_Dropdown（" + name + "），跳过");
                    return;
                }

                FitDropdownTemplate(dd, PointWidth);

                dd.ClearOptions();
                dd.AddOptions(labels);
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
                dd.onValueChanged.AddListener(delegate (int i) { _pointIdx = i; PerkTabs.ReapplyCurrent(); });

                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：已挂 " + name + "（选项 " + labels.Count + " 个："
                          + string.Join(" / ", labels.ToArray()) + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂 " + name + " 失败 " + e.Message);
            }
        }

        private static string Label(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
        }
    }
}
