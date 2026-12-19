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
    ///   · 输入框**常驻显示**在筛选行最右侧（owner 2026-12-07 回退：不要「点图标才展开」），
    ///     与来源/类型/点数同一行、同一套右锚点坐标；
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

        // 搜索框尺寸/位置全部交给 PerkFilters 的右锚点坐标系（常驻在筛选行最右侧）。

        private static TMP_InputField _input;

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
            var frame = ModReflectSafe.GetStaticAs<NewGamePerksFrame>(typeof(NewGamePerksUI), "frame", "特质搜索");
            var sorted = ModReflectSafe.GetStaticAs<List<StartingPerk>>(typeof(NewGamePerksUI), "sorted", "特质搜索");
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

            // 输入框常驻：右边缘 = 内容框右边缘 -10（最右侧），宽 180（见 PerkFilters 顶部布局注释）。
            // 三个下拉在它左边依次排开，不再有「点图标才展开 / 展开时隐藏下拉」。
            var inGo = EnsureInput(host, mgr);
            if (inGo == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质搜索：输入框创建失败，跳过");
                return;
            }
            inGo.SetActive(true);   // 常驻可见（复用的旧节点在旧版里可能是收起状态）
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

            _input.interactable = true;
            _input.onValueChanged.RemoveAllListeners();
            _input.onValueChanged.AddListener(delegate (string s) { ApplyFilter(s); });
            try { _input.SetTextWithoutNotify(""); } catch { try { _input.text = ""; } catch { } }
            _lastQuery = "";

            // 诊断：面板实际宽度 + 输入框的右锚点坐标/尺寸，下一次调位置直接照日志算
            try
            {
                float pw = frame.panel != null ? frame.panel.rect.width : 0f;
                float ph = frame.panel != null ? frame.panel.rect.height : 0f;
            }
            catch { }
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

        /// <summary>
        /// 清空搜索框（「重置」按钮用，2026-12-19 玩家反馈：重置没有重置搜索框）。
        /// 只清文本与 `_lastQuery`，**不**在这里 Rebuild —— 调用方
        /// （PerkFilters.ResetAll）随后会走 PerkTabs.ReapplyCurrent 重画一次全量列表。
        /// 用 SetTextWithoutNotify 避免 onValueChanged 触发一次多余的 ApplyFilter。
        /// </summary>
        internal static void Clear()
        {
            _lastQuery = "";
            try
            {
                if (_input != null)
                {
                    try { _input.SetTextWithoutNotify(""); }
                    catch { try { _input.text = ""; } catch { } }
                }
            }
            catch { }
        }
    }
}
