using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 选特质界面右上角的**两个筛选下拉条**（owner 2026-12-04）：
    ///   ① 特质来源：所有 / 原版 / 更多特质（dsp_ 前缀）/ 其它 Mod；
    ///   ② 类型：所有 / 正面 / 中性 / 负面（对应 StartingPerk.StartingPerkType）。
    ///
    /// 做法（照 PerkSearch 的输入框同款）：
    ///   · 实例化游戏自己的 `CustomUIManager.dropdownPrefab` → `CustomUIElement.Bind` 拿 TMP_Dropdown；
    ///   · 位置 = 搜索框（y=-82）同一行的左侧，从搜索框左缘往左排，不与「存读预设」按钮（y=-122）重叠；
    ///   · 变化 → `PerkTabs.ReapplyCurrent()` 重算「组 ∩ 来源 ∩ 类型 → sorted → Rebuild」管线
    ///     （三个控件共用同一份状态，永远一致）。
    ///
    /// 来源口径（PerkCategories.SourceOf）：原版 48 id 精确命中 = 原版；`dsp_` 前缀 = 本 mod；
    /// 其余 = 其它 mod。游戏 `RegisterModPerk` 不记录来源 mod 名，所以「某个 mod（名字）」
    /// 这档拆不出来 —— owner 预案就是退到「原版 / dsp_ / 其它」三档。
    /// </summary>
    internal static class PerkFilters
    {
        private static int _sourceIdx;    // 0=所有 1=原版 2=本mod 3=其它mod
        private static int _typeIdx;      // 0=所有 1=正面 2=中性 3=负面

        private static readonly string[] SourceOptionKeys =
        {
            "dsp_perk_filter_source_all", "dsp_perk_filter_source_vanilla",
            "dsp_perk_filter_source_ours", "dsp_perk_filter_source_mods",
        };
        private static readonly string[] SourceFallbacks =
        {
            "来源：所有", "来源：原版", "来源：更多特质", "来源：其它Mod",
        };
        private static readonly string[] TypeOptionKeys =
        {
            "dsp_perk_filter_type_all", "dsp_perk_filter_type_positive",
            "dsp_perk_filter_type_neutral", "dsp_perk_filter_type_negative",
        };
        private static readonly string[] TypeFallbacks =
        {
            "类型：所有", "类型：正面", "类型：中性", "类型：负面",
        };

        private const float RowY = PerkSearch.BoxY - 5f;     // 与搜索框同一行（owner 12-04：整排下调 5 像素）
        private const float DropHeight = PerkSearch.BoxHeight;

        /// <summary>这条特质过不过当前的两个下拉筛选。</summary>
        internal static bool Passes(StartingPerk p)
        {
            if (p == null) return false;
            if (_sourceIdx > 0 && PerkCategories.SourceOf(p.id) != _sourceIdx - 1) return false;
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
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：拿不到界面/下拉 prefab，跳过");
                return;
            }
            // 已挂过就只重置状态（同一扇窗反复 Open 不重复造）
            var parent = frame.panel != null ? (Transform)frame.panel : frame.transform;
            if (parent == null) return;

            bool built = false;
            foreach (var t in parent.GetComponentsInChildren<Transform>(true))
            {
                if (t != null && t.name == "dsp_perk_filter_source") { built = true; break; }
            }

            if (!built)
            {
                // ① 来源下拉：紧贴搜索框左缘（搜索框宽 200 + 间距 8）
                BuildDropdown(parent, mgr.dropdownPrefab, "dsp_perk_filter_source",
                              new Vector2(-(PerkSearch.BoxRightMargin + PerkSearch.BoxWidth + 8f), RowY),
                              156f, DropHeight, SourceOptionKeys, SourceFallbacks,
                              delegate (int i) { _sourceIdx = i; PerkTabs.ReapplyCurrent(); });
                // ② 类型下拉：来源下拉左侧
                BuildDropdown(parent, mgr.dropdownPrefab, "dsp_perk_filter_type",
                              new Vector2(-(PerkSearch.BoxRightMargin + PerkSearch.BoxWidth + 8f + 156f + 6f), RowY),
                              128f, DropHeight, TypeOptionKeys, TypeFallbacks,
                              delegate (int i) { _typeIdx = i; PerkTabs.ReapplyCurrent(); });
            }

            _sourceIdx = 0;
            _typeIdx = 0;
            SyncSelection("dsp_perk_filter_source", 0);
            SyncSelection("dsp_perk_filter_type", 0);
            // ⚠ 重开界面时下拉显示值拨回「所有」，但 BuildTabBar 里那次 ReapplyCurrent 跑在
            //   重置**之前**（OpenPatch 的调用顺序），可能仍带着上一局的筛选状态 —— 这里补跑一次，
            //   保证「默认全显」真正落地（幂等：状态没变时只是重画一遍）。
            PerkTabs.ReapplyCurrent();
        }

        private static void BuildDropdown(Transform parent, GameObject prefab, string name, Vector2 pos,
                                          float width, float height, string[] optionKeys, string[] fallbacks,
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
                    Debug.LogWarning(Plugin.LogTag + " 特质筛选：下拉 prefab 里没有 TMP_Dropdown（" + name + "），跳过");
                    return;
                }

                var options = new List<string>();
                for (int i = 0; i < optionKeys.Length; i++) options.Add(Label(optionKeys[i], fallbacks[i]));
                dd.ClearOptions();
                dd.AddOptions(options);
                dd.SetValueWithoutNotify(0);
                dd.RefreshShownValue();
                dd.interactable = true;

                dd.onValueChanged.RemoveAllListeners();
                dd.onValueChanged.AddListener(delegate (int i) { onChanged(i); });

                Debug.Log(Plugin.LogTag + " 特质筛选：已挂 " + name + "（选项 " + options.Count
                          + " 个，rect=" + (rt != null ? rt.rect.ToString() : "?") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质筛选：挂 " + name + " 失败 " + e.Message);
            }
        }

        /// <summary>重开界面时把两个下拉的显示值拨回「所有」（不触发回调）。</summary>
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
