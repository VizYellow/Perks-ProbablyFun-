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

        private const float RowY = PerkSearch.BoxY - 5f;
        private const float DropHeight = PerkSearch.BoxHeight;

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
                              new Vector2(-(PerkSearch.BoxRightMargin + PerkSearch.BoxWidth + 8f + 156f + 6f), RowY),
                              128f, DropHeight, _typeOptionKeys, _typeFallbacks,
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
                // ① 灌 mod 名表
                _modNames.Clear();
                try
                {
                    foreach (var mod in ModLoader.Mods)
                    {
                        if (mod?.Manifest == null) continue;
                        string mid = mod.Manifest.ID;
                        string mname = mod.Manifest.Name;
                        if (string.IsNullOrEmpty(mid) || string.IsNullOrEmpty(mname)) continue;
                        _modNames[mid] = mname;
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质筛选：枚举 ModLoader.Mods 失败 " + e.Message); }

                // ② 建选项列表
                var labels = new List<string>();
                // [0] 所有
                _sourceModIds.Add(null);
                labels.Add(Label("dsp_perk_filter_source_all", "来源：所有"));
                // [1] 原版
                _sourceModIds.Add("");
                labels.Add(Label("dsp_perk_filter_source_vanilla", "来源：原版"));
                // [2+] 各 mod（按 ModLoader.Mods 的顺序）
                foreach (var mod in ModLoader.Mods)
                {
                    if (mod?.Manifest == null) continue;
                    string id = mod.Manifest.ID;
                    string modName = mod.Manifest.Name;
                    if (string.IsNullOrEmpty(id) || _sourceModIds.Contains(id)) continue;
                    _sourceModIds.Add(id);
                    labels.Add("来源：" + modName);
                }

                // ③ 建 / 刷新下拉
                var existing = FindDropdown(parent, name);
                if (existing == null)
                {
                    var go = UnityEngine.Object.Instantiate(prefab, parent, false);
                    go.name = name;
                    var rt = go.GetComponent<RectTransform>();
                    if (rt != null)
                    {
                        rt.anchorMin = new Vector2(1f, 1f);
                        rt.anchorMax = new Vector2(1f, 1f);
                        rt.pivot = new Vector2(1f, 1f);
                        rt.anchoredPosition = new Vector2(-(PerkSearch.BoxRightMargin + PerkSearch.BoxWidth + 8f), RowY);
                        rt.sizeDelta = new Vector2(200f, DropHeight);
                    }
                    go.SetActive(true);
                    existing = UnityEngine.Object.Instantiate(go).GetComponent<TMP_Dropdown>();
                    // 重新取（Instantiate 后引用可能变）
                    foreach (var t in parent.GetComponentsInChildren<TMP_Dropdown>(true))
                    {
                        if (t != null && t.gameObject.name == name) { existing = t; break; }
                    }
                }

                if (existing == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 特质筛选：来源下拉创建失败");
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

                DiagSwitch.Log(Plugin.LogTag + " 特质筛选：来源下拉已刷新（" + labels.Count + " 个选项，含 "
                          + _modNames.Count + " 个已装 mod）");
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
