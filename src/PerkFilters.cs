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

        // 布局（owner 2026-12-05：来源 / 类型 / 搜索 全部挪到分类标签栏**同一行的右侧**）
        // 标签栏 9 个标签 = 74×9 + 2×8 = 682，右侧起点 692；
        // 来源 120 + 6 + 类型 104 + 6 + 搜索 150 = 1088 ≤ 面板 1110。
        private const float SourceWidth = 120f;
        private const float TypeWidth = 104f;
        internal const float SearchWidth = 150f;
        private const float DropGap = 6f;
        internal const float DropHeight = 26f;

        internal static float SourceX() { return PerkTabs.TabRowRightX; }
        internal static float TypeX() { return SourceX() + SourceWidth + DropGap; }
        internal static float SearchX() { return TypeX() + TypeWidth + DropGap; }
        /// <summary>与标签行同高、同顶边。</summary>
        internal static float RowOffsetY() { return -2f; }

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

            bool built = false;
            foreach (var t in parent.GetComponentsInChildren<Transform>(true))
            {
                if (t != null && t.name == "dsp_perk_filter_source") { built = true; break; }
            }

            // 来源下拉：每次 Open 都重建选项（mod 列表可能变）
            BuildSourceDropdown(parent, mgr.dropdownPrefab);

            if (!built)
            {
                BuildDropdown(parent, mgr.dropdownPrefab, "dsp_perk_filter_type",
                              new Vector2(TypeX(), RowOffsetY()),
                              TypeWidth, DropHeight, _typeOptionKeys, _typeFallbacks,
                              delegate (int i) { _typeIdx = i; PerkTabs.ReapplyCurrent(); });
            }

            _typeIdx = 0;
            SyncSelection("dsp_perk_filter_type", 0);
            PerkTabs.ReapplyCurrent();
        }

        // ---------------------------------------------------------------- 来源下拉

        private static void BuildSourceDropdown(Transform parent, GameObject prefab)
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

                // ④ 建 / 刷新下拉（挂到标签栏同一行的右侧）
                var existing = FindDropdown(parent, name);
                if (existing == null)
                {
                    var bar = PerkTabs.TabBar;
                    var host = bar != null ? (Transform)bar : parent;
                    var go = UnityEngine.Object.Instantiate(prefab, host, false);
                    go.name = name;
                    var rt = go.GetComponent<RectTransform>();
                    if (rt != null)
                    {
                        rt.anchorMin = new Vector2(0f, 1f);
                        rt.anchorMax = new Vector2(0f, 1f);
                        rt.pivot = new Vector2(0f, 1f);
                        rt.anchoredPosition = new Vector2(SourceX(), RowOffsetY());
                        rt.sizeDelta = new Vector2(SourceWidth, DropHeight);
                    }
                    go.SetActive(true);
                    existing = go.GetComponentInChildren<TMP_Dropdown>(true);
                }
                else
                {
                    // 已存在：跟随标签栏坐标系重定位（标签栏每次 Open 会重建）
                    var rt = existing.GetComponent<RectTransform>();
                    var bar = PerkTabs.TabBar;
                    if (rt != null && bar != null && rt.parent != bar)
                    {
                        rt.SetParent(bar, false);
                        rt.anchoredPosition = new Vector2(SourceX(), RowOffsetY());
                        rt.sizeDelta = new Vector2(SourceWidth, DropHeight);
                    }
                }

                if (existing == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：来源下拉创建失败");
                    return;
                }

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

        private static TMP_Dropdown FindDropdown(Transform parent, string name)
        {
            foreach (var t in parent.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || t.name != name) continue;
                var dd = t.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd != null) return dd;
            }
            return null;
        }

        // ---------------------------------------------------------------- 类型下拉

        private static void BuildDropdown(Transform parent, GameObject prefab, string name, Vector2 pos,
                                          float width, float height, List<string> optionKeys, List<string> fallbacks,
                                          Action<int> onChanged)
        {
            try
            {
                var go = UnityEngine.Object.Instantiate(prefab, parent, false);
                go.name = name;
                var rt = go.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(1f, 1f);
                    rt.anchorMax = new Vector2(1f, 1f);
                    rt.pivot = new Vector2(1f, 1f);
                    rt.anchoredPosition = pos;
                    rt.sizeDelta = new Vector2(width, height);
                }
                go.SetActive(true);

                var element = CustomUIElement.Bind(go, name);
                var dd = element != null ? element.dropdown : go.GetComponentInChildren<TMP_Dropdown>(true);
                if (dd == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 特质筛选：下拉 prefab 里没有 TMP_Dropdown（" + name + "），跳过");
                    return;
                }

                var options = new List<string>();
                for (int i = 0; i < optionKeys.Count; i++) options.Add(Label(optionKeys[i], fallbacks[i]));
                dd.ClearOptions();
                dd.AddOptions(options);
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
                dd.onValueChanged.AddListener(delegate (int i) { onChanged(i); });

                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：已挂 " + name + "（选项 " + options.Count + " 个）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂 " + name + " 失败 " + e.Message);
            }
        }

        private static void SyncSelection(string name, int index)
        {
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                var parent = frame != null && frame.panel != null ? (Transform)frame.panel : null;
                if (parent == null) return;
                foreach (var t in parent.GetComponentsInChildren<Transform>(true))
                {
                    if (t == null || t.name != name) continue;
                    var dd = t.GetComponentInChildren<TMP_Dropdown>(true);
                    if (dd == null) continue;
                    dd.SetValueWithoutNotify(index);
                    dd.RefreshShownValue();
                    return;
                }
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
