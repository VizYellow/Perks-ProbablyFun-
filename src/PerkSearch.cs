using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;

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

        // 搜索框的位置/尺寸（PerkPresets 的「存/取预设」按钮要和它排在同一行，所以放成常量共用）
        internal const float BoxRightMargin = 24f;   // 距面板右边
        internal const float BoxWidth = 200f;
        internal const float BoxHeight = 28f;
        internal const float BoxY = -82f;            // 距面板顶边（标题下面那条空白行）

        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class OpenPatch
        {
            private static void Postfix()
            {
                try { AddSearchBox(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 特质搜索：挂搜索框失败 " + e.Message); }
            }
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
            var go = UnityEngine.Object.Instantiate(mgr.inputFieldPrefab, parent, false);
            go.name = "dsp_perk_search";
            var rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(1f, 1f);      // 贴面板右上角，尺寸固定（矮一点，别抢标题）
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(1f, 1f);
                rt.anchoredPosition = new Vector2(-BoxRightMargin, BoxY);
                rt.sizeDelta = new Vector2(BoxWidth, BoxHeight);
            }

            var element = CustomUIElement.Bind(go, "dsp_perk_search");
            var input = element != null ? element.input : go.GetComponentInChildren<TMP_InputField>(true);
            if (input == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：输入框 prefab 里没有 TMP_InputField，跳过");
                return;
            }

            input.text = "";
            try
            {
                if (input.placeholder is TextMeshProUGUI ph)
                {
                    string txt = Txt.Get("dsp_perk_search_placeholder");
                    if (string.IsNullOrEmpty(txt) || txt == "dsp_perk_search_placeholder")
                        txt = "搜索特质（名称 / 说明 / id）…";
                    ph.text = txt;
                }
            }
            catch { }

            input.onValueChanged.RemoveAllListeners();
            input.onValueChanged.AddListener(delegate (string s) { ApplyFilter(s); });
            // 诊断：面板实际宽度 + 搜索框的真实矩形/世界坐标，下一次调位置直接照日志算
            try
            {
                float pw = frame.panel != null ? frame.panel.rect.width : 0f;
                float ph = frame.panel != null ? frame.panel.rect.height : 0f;
                DiagSwitch.Log(Plugin.LogTag + " 特质搜索：搜索框已挂上（共 " + _all.Count + " 个特质）"
                          + " 面板=" + pw + "x" + ph
                          + " 框rect=" + (rt != null ? rt.rect.ToString() : "?")
                          + " 框世界坐标=" + (rt != null ? rt.position.ToString() : "?"));
            }
            catch { }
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
