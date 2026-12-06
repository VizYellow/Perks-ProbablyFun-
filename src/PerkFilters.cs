using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面右上角的**两个筛选下拉条**（owner 2026-12-05：来源下拉按各 mod 名字分列）。
    ///
    /// 来源下拉选项（**运行时动态生成**）：
    ///   · "来源：所有" → 全部
    ///   · "来源：原版" → `StartingPerk.source` 为空的（原版硬编码的 48 个）
    ///   · 每个已装 mod 一行（`ModLoader.Mods` → `Manifest.Name`），按 `StartingPerk.source == mod.Manifest.ID` 匹配
    ///
    /// 关键发现：`StartingPerk.source`（ModHelper.cs:421）由 `AddStartingPerk(modId, …)` 自动写入，
    /// 每个 mod 注册的特质自带来源 modId —— 不需要前缀猜测，直接精确匹配。
    ///
    /// 类型下拉不变：所有 / 正面 / 中性 / 负面。
    /// </summary>
    internal static class PerkFilters
    {
        /// <summary>来源筛选：null = 所有，"" = 原版，modId = 特定 mod。</summary>
        private static string _sourceModId;

        private static int _typeIdx;      // 0=所有 1=正面 2=中性 3=负面

        private static GameObject _sourceRoot;   // 来源下拉根节点（搜索展开时隐藏/恢复用）
        private static GameObject _typeRoot;     // 类型下拉根节点

        /// <summary>来源下拉的选项列表（OnOpen 时动态填充）。</summary>
        private static readonly List<string> _sourceModIds = new List<string>();  // 索引 → modId（null=所有、""=原版）
        private static readonly List<string> _typeOptionKeys = new List<string>
        {
            "dsp_perk_filter_type_all", "dsp_perk_filter_type_positive",
            "dsp_perk_filter_type_neutral", "dsp_perk_filter_type_negative",
        };
        private static readonly List<string> _typeFallbacks = new List<string>
        {
            "类型：所有", "类型：正面", "类型：中性", "类型：负面",
        };

        // 布局（2026-12-06 玩家反馈后重做：全部改成**右锚点**，与标签栏共用 PerkTabs.RightSlot）
        //
        //   父容器右边缘 = 0（anchorMin=anchorMax=(1,1)、pivot=(1,1)、anchoredPosition.x 负数向左）
        //     -12 ┤ [搜索图标 28]        左边缘 -40
        //     -46 ┤ [类型 104]           左边缘 -150
        //    -156 ┤ [来源 180]           左边缘 -336
        //
        // 内容框可用宽约 1086 ⇒ 来源左边界 = 1086-336 = 750，大于标签栏右端（TabRowRightX≈692）
        // ⇒ 右侧这组和标签栏不重叠，也不会超出面板。面板实际宽度由右锚点自动适配，不写死。
        internal const float RightMargin = 12f;      // 控件组距父容器右边缘
        internal const float SourceWidth = 180f;     // 120 放不下「来源：mod 全名」（bug 4）
        internal const float TypeWidth = 104f;
        internal const float SearchIconWidth = 28f;  // 常驻搜索图标宽
        internal const float DropGap = 6f;
        internal const float DropHeight = 26f;
        internal const float SearchWidth = 150f;     // 搜索框展开后的宽度（PerkSearch 用）

        // 三个方法返回的都是**右锚点坐标**（0 = 父容器右边缘，负数 = 向左）。
        /// <summary>来源下拉右边缘。</summary>
        internal static float SourceX() { return TypeX() - TypeWidth - DropGap; }
        /// <summary>类型下拉右边缘。</summary>
        internal static float TypeX() { return SearchIconX() - SearchIconWidth - DropGap; }
        /// <summary>搜索图标右边缘（常驻，最右侧）。</summary>
        internal static float SearchIconX() { return -RightMargin; }
        /// <summary>搜索框展开后的右边缘：占「类型」那一格（展开时来源/类型暂时隐藏，见 SetVisible）。</summary>
        internal static float SearchX() { return TypeX(); }
        /// <summary>与标签行同顶边（图标/下拉比 30 高的标签按钮再往下 2px，视觉居中）。</summary>
        internal static float RowOffsetY() { return -2f; }

        /// <summary>
        /// 把控件钉到右锚点坐标系：右边缘 = 父容器右边缘 + x（x 为负），顶边 = 父容器顶边 + RowOffsetY。
        /// PerkFilters / PerkSearch 共用，保证图标、下拉、搜索框永远在同一条水平线上。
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

        /// <summary>搜索展开时暂时收起两个下拉（筛选状态保留，重新展开搜索后照常叠加）；收起搜索再恢复。</summary>
        internal static void SetVisible(bool visible)
        {
            try { if (_sourceRoot != null) _sourceRoot.SetActive(visible); } catch { }
            try { if (_typeRoot != null) _typeRoot.SetActive(visible); } catch { }
        }

        /// <summary>modId → 显示名（OnOpen 时从 ModLoader.Mods 灌入）。</summary>
        private static readonly Dictionary<string, string> _modNames = new Dictionary<string, string>();

        /// <summary>这条特质过不过当前的两个下拉筛选。</summary>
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

            // 来源下拉：每次 Open 都刷新选项（mod 列表可能变）；类型下拉复用已有节点。
            BuildSourceDropdown(host, mgr.dropdownPrefab);
            BuildTypeDropdown(host, mgr.dropdownPrefab);

            _typeIdx = 0;
            if (_typeRoot != null)
            {
                var dd = _typeRoot.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd != null) { dd.SetValueWithoutNotify(0); dd.RefreshShownValue(); }
            }
            SetVisible(true);   // 搜索默认收起：两个下拉可见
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
                var labels = new List<string>();
                _sourceModIds.Add(null);
                labels.Add(Label("dsp_perk_filter_source_all", "来源：所有"));
                _sourceModIds.Add("");
                labels.Add(Label("dsp_perk_filter_source_vanilla", "来源：原版"));
                for (int i = 0; i < orderedModIds.Count; i++)
                {
                    string mid = orderedModIds[i];
                    _sourceModIds.Add(mid);
                    labels.Add("来源：" + _modNames[mid]);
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
                // 右锚点：右边缘 = 内容框右边缘 - 156，宽 180；顶边与标签行同一线
                ApplyRightAnchor(rt, SourceX(), SourceWidth, DropHeight);

                var existing = go.GetComponentInChildren<TMP_Dropdown>(true);
                if (existing == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：来源下拉创建失败");
                    return;
                }
                _sourceRoot = go;

                // bug 4：展开列表宽度来自 template，模板不改的话选项仍按旧宽度裁字
                FitDropdownTemplate(existing, SourceWidth);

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
        /// 把 TMP_Dropdown 的展开列表拉到和下拉本体一样宽（bug 4：mod 名被截断）。
        /// TMP_Dropdown 的展开项宽来自 inactive 的 `template`，只改下拉根节点没用：
        ///   · template 根 / Item 若是**横向 stretch**，宽度本来就跟随本体，改 sizeDelta.x 反而会撑坏；
        ///   · 是**固定宽度**时才把 sizeDelta.x 改成和本体一致。
        /// </summary>
        private static void FitDropdownTemplate(TMP_Dropdown dd, float width)
        {
            if (dd == null) return;
            var tpl = dd.template;
            if (tpl == null) { DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：下拉没有 template，展开项宽度无法修正"); return; }

            bool tplStretchX = Mathf.Abs(tpl.anchorMin.x - tpl.anchorMax.x) > 0.001f;
            if (!tplStretchX)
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

                // 右锚点：右边缘 = 内容框右边缘 - 46（图标左边 6px），宽 104
                ApplyRightAnchor(go.GetComponent<RectTransform>(), TypeX(), TypeWidth, DropHeight);
                _typeRoot = go;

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

        private static string Label(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
        }
    }
}
