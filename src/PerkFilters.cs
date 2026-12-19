using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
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
        /// <summary>
        /// 来源筛选（**多选**）：空集合 = 不筛；元素 `""` = 原版，其余 = modId。
        ///
        /// ⚠ 2026-12-16 玩家 Dino：「能不能把目前的特型搜索过滤从单选下拉菜单改多选？」
        ///   「比如我这边有五个perk分类我想只过滤掉其中某一个」。原来 `_sourceModId` 是单值，
        ///   一次只能看一个来源、想「排除某一个」得挨个切一遍。现在改成集合。
        /// </summary>
        private static readonly HashSet<string> _srcSel = new HashSet<string>();

        /// <summary>类型筛选（**多选**）：空集合 = 不筛；元素 1=正面 2=中性 3=负面。</summary>
        private static readonly HashSet<int> _typeSel = new HashSet<int>();

        /// <summary>点数档筛选（**多选**）：空集合 = 不筛；元素 = `perk.cost`（与下拉档位一一对应）。</summary>
        private static readonly HashSet<int> _pointSel = new HashSet<int>();

        /// <summary>点数「>= N」模式（N = 点数绝对值，0 = 关闭）。与 <see cref="_pointSel"/> 互斥。</summary>
        private static int _pointMin;

        /// <summary>「>=N」下拉档位对应的绝对值（从小到大）。</summary>
        private static readonly List<int> _pointGeMags = new List<int>();

        /// <summary>下拉回调重入保护：切换选中后要重开下拉，让玩家连续勾选。</summary>
        private static bool _busyDrop;

        /// <summary>
        /// TMP_Dropdown 的私有 `m_Value`（TMP_Dropdown.cs:196）——「当前选中项」的**真值**。
        ///
        /// ⚠ 2026-12-19 玩家：「点击下拉菜单的『所有』没能清除这一列的筛选」。
        ///   0.9.937 之前把 `dd.SetValueWithoutNotify(-1)` 当成「清空当前选中项」用（`Reopen` / `ResetDrop`）。
        ///   但 TMP_Dropdown.SetValue（TMP_Dropdown.cs:361）第一行就是
        ///     `m_Value = Mathf.Clamp(value, m_Placeholder ? -1 : 0, options.Count - 1);`
        ///   —— 游戏给我们的 DropdownPrefab **没有接 placeholder**（用 UnityPy 解开 sharedassets0.assets
        ///   的 DropdownPrefab 确认：TMP_Dropdown 的 m_Placeholder 是 null），所以下界是 **0**。
        ///   `SetValueWithoutNotify(-1)` 实际写进去的是 **0**，而且 `value != m_Value` 恒假 ⇒ 连
        ///   `RefreshShownValue()` 都不跑。于是玩家再点「所有」（index 0）时 `OnSelectItem` 里
        ///   `value = num`（0）触发 SetValue，`0 != m_Value(0)` 为假 ⇒ **onValueChanged 不触发** ⇒
        ///   `OnSourcePicked(…, 0)` 永远走不到 ⇒ 勾选集合没清、列表没重算。这正是玩家报的现象。
        ///   现在 `ForceNoSelection` 直接写私有 `m_Value = -1`（绕开 Clamp），并在 ResetDrop 里同时清掉
        ///   ✓ 勾选标记；之后点任何项（含「所有」）`value != -1` ⇒ 回调必定触发。
        /// </summary>
        private static FieldInfo _dropValueField;

        private static FieldInfo DropValueField(TMP_Dropdown dd)
        {
            if (_dropValueField != null) return _dropValueField;
            try
            {
                // Harmony 的反射对游戏/引擎自己的类型不算外部反射；TMPro 在扫描器白名单里。
                _dropValueField = AccessTools.Field(typeof(TMP_Dropdown), "m_Value");
            }
            catch { }
            return _dropValueField;
        }

        /// <summary>把下拉的「当前选中项」真正置成「没有选中」（m_Value = -1），不触发回调。</summary>
        private static void ForceNoSelection(TMP_Dropdown dd)
        {
            if (dd == null) return;
            try
            {
                var f = DropValueField(dd);
                if (f != null) f.SetValue(dd, -1);
                else dd.SetValueWithoutNotify(-1);   // 兜底：拿不到字段时退回旧写法
            }
            catch { }
            try { dd.RefreshShownValue(); } catch { }
        }

        /// <summary>三个维度的「所有」文案（用于 caption 复位）。</summary>
        private static string _srcAllText = "所有";
        private static string _typeAllText = "所有";
        private static string _pointAllText = "所有";

        /// <summary>来源下拉根节点（重置时复位展示用）。</summary>
        private static GameObject _sourceRoot;

        /// <summary>「重置筛选」按钮宽度。</summary>
        private const float ResetWidth = 52f;

        private static GameObject _typeRoot;     // 类型下拉根节点（Open 时重置选择用）
        private static GameObject _pointRoot;    // 点数下拉根节点

        /// <summary>点数下拉的档位（去重后的 perk.cost，按展示值 -cost 升序 = cost 降序）。</summary>
        private static readonly List<int> _pointCosts = new List<int>();

        /// <summary>来源下拉的选项列表（OnOpen 时动态填充）。</summary>
        private static readonly List<string> _sourceModIds = new List<string>();  // 索引 → modId（null=所有、""=原版）
        // 三个下拉的「不带勾」原始文案（勾选后要在这上面追加 ✓，见 ApplyCheckMarks）。
        private static readonly List<string> _srcBaseLabels = new List<string>();
        private static readonly List<string> _typeBaseLabels = new List<string>();
        private static readonly List<string> _pointBaseLabels = new List<string>();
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
        //    -250 ┤ [搜索 180]            左边缘 -430
        //    -433 ┤ [点数 58]             左边缘 -491
        //    -494 ┤ [类型 68]             左边缘 -562
        //    -565 ┤ [来源 150]            左边缘 -715
        //
        // 整行占宽 = 180 + 3 + 58 + 3 + 68 + 3 + 150 = 465；右侧再留 RowRightOffset(250)
        // 面板父宽实测 1110（prefab Panel 1110×958）⇒ 右边缘 = 1110 - 250 = 860，左边界 = 860 - 465 = 395。
        //   · 搜索框可用文本区：最保守按 35px 内边距算 = 180 - 35 = 145px ≥ 120px（打字看得见）。
        //   · 三个下拉不必压缩：来源 150 时 caption 文本区 = 150 - 35 = 115px，
        //     「来源：所有」5 个全角字 ≈70px，仍有余量。
        // 2026-12-07 三改（owner「存读预设按键位置调整：放到特质分类的那一行的最右边」）：
        //   「存读预设」按钮从本行（筛选行）**挪回分类标签行的最右端**（PerkPresets 实现：
        //   挂 PerkTabs.RightSlot、右锚点 x=-(RightMargin+78)、y=-2 在标签行内居中）。
        //   本行（筛选行）从左到右只剩：组头小字 | ……空…… | 来源 | 类型 | 点数 | 搜索输入框；
        //   组头小字回到左端 x=2 起（撤回 110px 让位，见 PerkTabs 的组头注释）。
        internal const float RightMargin = 10f;      // 「存读预设」按钮距父容器右边缘（挂在标签行）
        // ⚠ 2026-12-07 owner「特质下拉框和搜索大大往左放」：筛选行整体左移 240px。
        //   原来 SearchX() 直接用 RightMargin(=10)，整组贴死在面板右边缘（右边缘 1100、左边缘 635）。
        //   现在用本常量：右边缘 = 1110 − 250 = 860，左边界 = 860 − 475 = 385。
        //   · 不与左端组头小字（x=2 起、短文案，远在 385 左侧）重叠；
        //   · 右侧仍留 250px 空，不与「存读预设」按钮（标签行最右，y 在标签行内）冲突；
        //   · 三个下拉与搜索框的内部相对位置不变，整组平移，算式见下方注释块。
        internal const float RowRightOffset = 250f;
        internal const float PresetButtonWidth = 78f;   // 「存读预设」按钮宽（PerkPresets 用，挂在标签行最右）
        // 与同一行三个下拉的 DropHeight 一致（原来 28 vs 26 差 2px，同排看起来不齐）。
        internal const float PresetButtonHeight = 26f;
        internal const float SourceWidth = 150f;     // 本体 150；太长的 mod 名靠展开列表放宽（SourceListWidth）
        internal const float TypeWidth = 68f;
        // owner 2026-12-17：「点数的下拉栏应当横向加长一点，来使其文字能够完全被显示」。
        // 原 58：caption 文本区 = 58-35 = 23px，连「所有」（两个全角字 ≈28px）都放不下，
        // 更别说「>= 3」/「●2」。加宽到 88：文本区 ≈53px，够「所有」和「>= N」。
        internal const float PointWidth = 88f;
        internal const float DropGap = 3f;
        internal const float DropHeight = 26f;
        internal const float SearchWidth = 180f;     // 常驻搜索输入框宽（PerkSearch 用；保证可用文本区 ≥120px）
        // 来源展开列表的最大宽度（SourceListWidth 的 clamp 上限）。重置按钮要放在它左侧，见 ResetX()。
        internal const float MaxSourceListWidth = 350f;

        // 四个方法返回的都是**右锚点坐标**（0 = 父容器右边缘，负数 = 向左）。
        /// <summary>来源下拉右边缘。</summary>
        internal static float SourceX() { return TypeX() - TypeWidth - DropGap; }
        /// <summary>类型下拉右边缘。</summary>
        internal static float TypeX() { return PointX() - PointWidth - DropGap; }
        /// <summary>点数下拉右边缘。</summary>
        internal static float PointX() { return SearchX() - SearchWidth - DropGap; }

        /// <summary>
        /// 重置按钮的右边缘：**搜索框右侧、留一个 DropGap**（owner 2026-12-18：
        /// 「重置的位置偏移了，应该是在搜索框的正右方一点点」）。
        ///
        /// 数值核对（panelW=1110）：SearchX() = −RowRightOffset = −250（搜索框右边缘）
        ///   ⇒ 重置右边缘 = −250 + 3 + 52 = −195，左边缘 = −247（距搜索框右边缘 3px）。
        ///   右侧仍留 195px 到面板右边缘，不与「存读预设」按钮（在标签行）冲突。
        /// </summary>
        internal static float ResetX() { return SearchX() + DropGap + ResetWidth; }
        /// <summary>搜索输入框右边缘（常驻，最右侧）。</summary>
        /// <remarks>
        /// ⚠ 用**筛选行专用**的 `RowRightOffset`，不是 `RightMargin`。
        /// `RightMargin` 还被「存读预设」按钮（PerkPresets.cs:125）共用，那个挂在**标签行**上；
        /// owner 只要求「特质下拉框和搜索」大大往左放，不能连带把预设按钮也拖走。
        /// </remarks>
        internal static float SearchX() { return -RowRightOffset; }
        /// <summary>
        /// 标签栏**下方独立一行**：顶边 = 标签按钮底边（-TabRowHeight）再下 4px。
        /// 标签按钮高 30 ⇒ 本行顶边 -34、底边 -60（高 26），恰好在下方特质格顶边（-66）之上 6px，
        /// 不再与分类标签抢同一行。
        /// </summary>
        internal static float RowOffsetY() { return -(PerkTabs.TabRowHeight + 4f); }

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

            // 来源筛选（多选：命中集合里任意一个即可；空集合 = 不筛）
            if (_srcSel.Count > 0)
            {
                string perkSource = p.source ?? "";
                if (!_srcSel.Contains(perkSource)) return false;
            }

            // 类型筛选（多选）
            if (_typeSel.Count > 0)
            {
                try
                {
                    int idx = p.type == StartingPerk.StartingPerkType.POSITIVE ? 1
                              : p.type == StartingPerk.StartingPerkType.NEUTRAL ? 2 : 3;
                    if (!_typeSel.Contains(idx)) return false;
                }
                catch { return false; }
            }

            // 点数筛选（多档 OR 与「>= N」两者互斥，界面上设一个会清另一个）
            if (_pointSel.Count > 0 || _pointMin > 0)
            {
                try
                {
                    int cost = p.cost;
                    bool ok = _pointSel.Contains(cost);
                    if (!ok && _pointMin > 0)
                    {
                        int mag = cost < 0 ? -cost : cost;
                        if (mag >= _pointMin) ok = true;
                    }
                    if (!ok) return false;
                }
                catch { return false; }
            }
            return true;
        }

        /// <summary>由 PerkTabs.OpenPatch 在标签栏建好后调用（保证 Open 时序只有一条入口）。</summary>
        internal static void OnOpen()
        {
            var frame = ModReflectSafe.GetStaticAs<NewGamePerksFrame>(typeof(NewGamePerksUI), "frame", "特质筛选");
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
            BuildResetButton(host, mgr);

            _typeSel.Clear();
            if (_typeRoot != null)
            {
                var dd = _typeRoot.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd != null)
                {
                    // 清掉上次打开留下的 ✓（选项可能复用，不重建会带着旧勾）
                    ApplyCheckMarks(dd, _typeBaseLabels, null);
                    dd.SetValueWithoutNotify(0);
                    dd.RefreshShownValue();
                    SyncCaption(dd, _typeAllText, 0, null);
                }
            }
            _pointSel.Clear();
            _pointMin = 0;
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
            _srcSel.Clear();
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
                _srcBaseLabels.Clear();
                _srcBaseLabels.AddRange(labels);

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
                _sourceRoot = go;
                _srcAllText = Label("dsp_perk_filter_source_all", "所有");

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
                existing.AddOptions(MarkedLabels(_srcBaseLabels, SourceMarks()));
                existing.SetValueWithoutNotify(0);
                existing.RefreshShownValue();
                existing.interactable = true;

                existing.onValueChanged.RemoveAllListeners();
            existing.onValueChanged.AddListener(delegate (int i) { OnSourcePicked(existing, i); });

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
            return Mathf.Clamp(needed, SourceWidth, MaxSourceListWidth);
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
            _typeAllText = Label("dsp_perk_filter_type_all", "所有");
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
                    _typeBaseLabels.Clear();
                    _typeBaseLabels.AddRange(options);
                    dd.ClearOptions();
                    dd.AddOptions(MarkedLabels(_typeBaseLabels, TypeMarks()));
                }
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
            dd.onValueChanged.AddListener(delegate (int i) { OnTypePicked(dd, i); });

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
            _pointSel.Clear();
            _pointMin = 0;
            _pointGeMags.Clear();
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
                _pointAllText = Label("dsp_perk_filter_point_all", "所有");
                labels.Add(_pointAllText);
                for (int i = 0; i < _pointCosts.Count; i++)
                    labels.Add(PerkPointSign.SignedNumber(_pointCosts[i]));

                // 「>=N」档（N = 点数**绝对值**，去重后从小到大）。
                // Dino 原话：「我如果想看所有特性点数大于3点的目前我至少还要筛两遍」
                // —— 有了这一排，点一次就行了，不用挨个档位勾。
                var mags = new List<int>();
                for (int i = 0; i < _pointCosts.Count; i++)
                {
                    int c = _pointCosts[i];
                    int mag = c < 0 ? -c : c;
                    if (mag > 0 && !mags.Contains(mag)) mags.Add(mag);
                }
                mags.Sort();
                for (int i = 0; i < mags.Count; i++)
                {
                    _pointGeMags.Add(mags[i]);
                    labels.Add(">= " + mags[i]);
                }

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

                _pointBaseLabels.Clear();
                _pointBaseLabels.AddRange(labels);
                dd.ClearOptions();
                dd.AddOptions(MarkedLabels(_pointBaseLabels, PointMarks()));
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
            dd.onValueChanged.AddListener(delegate (int i) { OnPointPicked(dd, i); });

            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂 " + name + " 失败 " + e.Message);
            }
        }


        // ---------------------------------------------------------------- 多选回调（Dino 2026-12-16）
        // 三处下拉原来是「选中即覆盖单值」，现在改成「**切换**该选项在集合里的有无」：
        //   · 选「所有」（index 0）= 清空本维度（回到不筛）；
        //   · 选其它项 = 在集合里 toggle；
        //   · 切换完把下拉重新打开（`Show()`），让玩家连着勾，不用每次都点开；
        //   · caption 显示「●N」表示当前勾了 N 项，点数「>=N」模式显示「>=N」。
        // `_busyDrop` 防止「重开下拉 → 又触发回调」的自激。
        //
        // owner 2026-12-17 四点调整（本段对应）：
        //   ③ 已勾选的项在展开列表里文字右侧带一个小 ✓（`MarkedLabels` 按当前集合重建 options）。
        //   ④ 点「所有」清空本维度集合（i<=0 分支）+ 勾选显示一并清掉 + caption 回「所有」。
        //   ⚠ 另修一个真 bug：`OnSourcePicked` 原来用 `k = i - 1` 取 `_sourceModIds`，而选项表
        //     与 `_sourceModIds` 是**同序**（[0]=所有 [1]=原版 [2+]=mod），多减 1 导致
        //     「原版」和第一个 mod 都映射到 `""`（原版）—— 玩家看到「点原版和点更多特质都只筛到原版」。
        //     现在直接用 `i` 下标。

        private const string CheckMark = " ✓";

        /// <summary>按勾选集合给原始文案追加 ✓（下标 0 是「所有」，永远不带勾）。</summary>
        private static List<string> MarkedLabels(List<string> baseLabels, bool[] marks)
        {
            var outList = new List<string>(baseLabels.Count);
            for (int i = 0; i < baseLabels.Count; i++)
            {
                bool on = marks != null && i < marks.Length && marks[i];
                outList.Add(on ? baseLabels[i] + CheckMark : baseLabels[i]);
            }
            return outList;
        }

        private static bool[] SourceMarks()
        {
            var m = new bool[_sourceModIds.Count];
            for (int i = 1; i < _sourceModIds.Count; i++)
            {
                string id = _sourceModIds[i] ?? "";
                m[i] = _srcSel.Contains(id);
            }
            return m;
        }

        private static bool[] TypeMarks()
        {
            var m = new bool[_typeBaseLabels.Count];
            for (int i = 1; i < m.Length; i++) m[i] = _typeSel.Contains(i);
            return m;
        }

        private static bool[] PointMarks()
        {
            int total = _pointBaseLabels.Count;
            var m = new bool[total];
            for (int i = 1; i <= _pointCosts.Count && i < total; i++)
                m[i] = _pointSel.Contains(_pointCosts[i - 1]);
            // 「>=N」档在精确档之后：下标 = 1 + _pointCosts.Count + k
            for (int k = 0; k < _pointGeMags.Count; k++)
            {
                int idx = 1 + _pointCosts.Count + k;
                if (idx < total) m[idx] = _pointMin > 0 && _pointMin == _pointGeMags[k];
            }
            return m;
        }

        /// <summary>用当前勾选状态重建下拉选项（含 ✓）。必须在 Reopen 之前调用。</summary>
        private static void ApplyCheckMarks(TMP_Dropdown dd, List<string> baseLabels, bool[] marks)
        {
            if (dd == null || baseLabels == null || baseLabels.Count == 0) return;
            try
            {
                dd.ClearOptions();
                dd.AddOptions(MarkedLabels(baseLabels, marks));
            }
            catch { }
        }

        private static void OnSourcePicked(TMP_Dropdown dd, int i)
        {
            if (_busyDrop) return;
            _busyDrop = true;
            try
            {
                if (i <= 0)
                {
                    _srcSel.Clear();
                }
                else
                {
                    // 选项表与 _sourceModIds 同序：[0]=所有 [1]=原版("") [2+]=modId
                    if (i < _sourceModIds.Count)
                    {
                        string id = _sourceModIds[i] ?? "";
                        if (!_srcSel.Remove(id)) _srcSel.Add(id);
                    }
                }
                ApplyCheckMarks(dd, _srcBaseLabels, SourceMarks());
                PerkTabs.ReapplyCurrent();
                Reopen(dd, i > 0);
                SyncCaption(dd, _srcAllText, _srcSel.Count, null);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：来源多选失败 " + e.Message); }
            finally { _busyDrop = false; }
        }

        private static void OnTypePicked(TMP_Dropdown dd, int i)
        {
            if (_busyDrop) return;
            _busyDrop = true;
            try
            {
                if (i <= 0)
                {
                    _typeSel.Clear();
                }
                else if (!_typeSel.Remove(i))
                {
                    _typeSel.Add(i);
                }
                ApplyCheckMarks(dd, _typeBaseLabels, TypeMarks());
                PerkTabs.ReapplyCurrent();
                Reopen(dd, i > 0);
                SyncCaption(dd, _typeAllText, _typeSel.Count, null);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：类型多选失败 " + e.Message); }
            finally { _busyDrop = false; }
        }

        private static void OnPointPicked(TMP_Dropdown dd, int i)
        {
            if (_busyDrop) return;
            _busyDrop = true;
            try
            {
                string summary = null;
                if (i <= 0)
                {
                    _pointSel.Clear();
                    _pointMin = 0;
                }
                else if (i <= _pointCosts.Count)
                {
                    // 精确档（多选）。与「>=」互斥：选了精确档就关掉 >= 模式。
                    int cost = _pointCosts[i - 1];
                    if (!_pointSel.Remove(cost)) _pointSel.Add(cost);
                    _pointMin = 0;
                }
                else
                {
                    // 「>=N」档（单选式 toggle）。与精确档互斥：进这个模式就清空精确档。
                    int k = i - _pointCosts.Count - 1;
                    if (k >= 0 && k < _pointGeMags.Count)
                    {
                        int mag = _pointGeMags[k];
                        _pointMin = (_pointMin == mag) ? 0 : mag;
                        _pointSel.Clear();
                        if (_pointMin > 0) summary = ">= " + _pointMin;
                    }
                }
                ApplyCheckMarks(dd, _pointBaseLabels, PointMarks());
                PerkTabs.ReapplyCurrent();
                Reopen(dd, i > 0);
                SyncCaption(dd, _pointAllText, _pointSel.Count, summary);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：点数多选失败 " + e.Message); }
            finally { _busyDrop = false; }
        }

        /// <summary>把选中项复位到「所有」并刷新 caption；<paramref name="reopen"/> 时顺便重开下拉。</summary>
        private static void Reopen(TMP_Dropdown dd, bool reopen)
        {
            try
            {
                if (dd == null) return;
                // ⚠ 2026-12-19 二次修（玩家复报「点所有没清筛选」）：原来写的是
                //   `dd.SetValueWithoutNotify(-1)`，但 TMP_Dropdown.SetValue 会把 -1 Clamp 成 0
                //   （本 prefab 没接 placeholder ⇒ 下界 0），于是 m_Value 还是 0 ⇒ 再点「所有」
                //   时 `value != m_Value` 为假 ⇒ onValueChanged 根本不触发。
                //   `ForceNoSelection` 直接写私有 m_Value = -1，绕开 Clamp。
                ForceNoSelection(dd);
                if (reopen) dd.Show();         // 让玩家连续勾选；失败也不影响功能（手动点开同样能用）
            }
            catch { }
        }

        /// <summary>caption 摘要：有筛选时显示「●N」/「>=N」，没有就恢复「所有」。</summary>
        private static void SyncCaption(TMP_Dropdown dd, string allText, int count, string summary)
        {
            try
            {
                if (dd == null || dd.captionText == null) return;
                dd.captionText.text = !string.IsNullOrEmpty(summary) ? summary
                                    : (count > 0 ? "●" + count : allText);
            }
            catch { }
        }

        // ---------------------------------------------------------------- 重置按钮（Dino 2026-12-16）
        /// <summary>
        /// 「重置筛选」按钮：三个维度一起清空，回到无筛选。
        /// 锚在筛选行里「组头小字 | ……空…… | 来源 | 类型 | 点数 | 搜索框」那段空白的中段
        /// （`ResetX()` = 来源下拉左边再让出 `ResetWidth + DropGap`）。
        /// </summary>
        private static void BuildResetButton(Transform host, CustomUIManager mgr)
        {
            const string name = "dsp_perk_filter_reset";
            try
            {
                var prefab = mgr != null ? mgr.buttonPrefab : null;
                if (prefab == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：拿不到 buttonPrefab，重置按钮跳过（下拉里选「所有」等效）");
                    return;
                }
                var found = FindNamed(host, name);
                GameObject go = found != null ? found.gameObject : null;
                if (go == null)
                {
                    go = UnityEngine.Object.Instantiate(prefab, host, false);
                    go.name = name;
                }
                else if (go.transform.parent != host)
                {
                    go.transform.SetParent(host, false);
                }
                go.SetActive(true);
                ApplyRightAnchor(go.GetComponent<RectTransform>(), ResetX(), ResetWidth, DropHeight);
                CustomUIElement.Bind(go, name);

                var btn = go.GetComponentInChildren<UnityEngine.UI.Button>(true);
                if (btn == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：重置按钮 prefab 里没有 Button，跳过");
                    return;
                }
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(delegate { ResetAll(); });

                try
                {
                    var txt = go.GetComponentInChildren<TMP_Text>(true);
                    if (txt != null) txt.text = Label("dsp_perk_filter_reset", "重置");
                }
                catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂重置按钮失败 " + e.Message);
            }
        }

        /// <summary>把三个维度的筛选一起清空（重置按钮 / 外部调用都走这里）。</summary>
        internal static void ResetAll()
        {
            try
            {
                _srcSel.Clear();
                _typeSel.Clear();
                _pointSel.Clear();
                _pointMin = 0;
                ResetDrop(_sourceRoot, _srcAllText);
                ResetDrop(_typeRoot, _typeAllText);
                ResetDrop(_pointRoot, _pointAllText);
                PerkSearch.Clear();   // 2026-12-19 玩家反馈：重置键没清搜索框（_lastQuery 还在 ⇒ 过滤被重放）
                PerkTabs.ReapplyCurrent();
                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：已重置（无筛选）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：重置失败 " + e.Message);
            }
        }

        private static void ResetDrop(GameObject root, string allText)
        {
            try
            {
                if (root == null) return;
                var dd = root.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd == null) return;
                // 清掉选项上的 ✓（三个下拉各自的 base 列表与空 marks）
                List<string> baseLabels = null;
                if (ReferenceEquals(root, _sourceRoot)) baseLabels = _srcBaseLabels;
                else if (ReferenceEquals(root, _typeRoot)) baseLabels = _typeBaseLabels;
                else if (ReferenceEquals(root, _pointRoot)) baseLabels = _pointBaseLabels;
                if (baseLabels != null && baseLabels.Count > 0)
                {
                    dd.ClearOptions();
                    dd.AddOptions(baseLabels);
                }
                // 同 Reopen：必须绕开 SetValue 的 Clamp，否则 m_Value 还是 0，点「所有」不触发回调。
                ForceNoSelection(dd);
                SyncCaption(dd, allText, 0, null);
            }
            catch { }
        }

        private static string Label(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
        }
    }
}
