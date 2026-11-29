using System;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// #77 禁酒令「啤酒箱卖出时犯罪嫌疑度结算两次」修复（owner 报，2026-11-29）。
    ///
    /// 根因（反编译核实）：`PlayerStore.PerformOnSoldCheck`（PlayerStore.cs:2768-2787）把容器本体
    /// `item` 放进 list，再 `foreach (item.FindAllChildItems())` 把子物品逐个加进去，
    /// 然后对 list 里**每一项**都调 `secData.CheckSoldContraband`（:2782）。
    /// 禁酒令给 `beerCase` 本体和箱内 8 个 `red_beer` 都打了 `CONTRABAND_ITEM_TAG`
    /// ⇒ 一箱卖出 = 9 次 `CommitCrime("CONTRABAND_TRAFFICKING", …)`（累加，SecData.cs:536-558）。
    /// 箱本体那笔用的是**整箱打包价**、8 瓶那 8 笔是单价之和 ⇒ 合计约整箱总价 ×2。
    ///
    /// 修法（B 方案，不碰 SecData / Vanessa / Prohibition）：
    ///   ① `PerformOnSoldCheck` 的 **Prefix** 只做一件事：若「容器本体含有与本体**同 identifier** 的子物品」
    ///      （剥 `#N` 后缀比较，照 BeerHallOrator.BaseId 先例），就把本体记进一个"跳过集合"；
    ///   ② 我们自己新挂一个 `SecData.CheckSoldContraband` 的 **Prefix**：只当 `gameItem` 在跳过集合里
    ///      才 `return false`（等价于原方法对本体不结算），其余一律放行 ⇒ 无标记时与原版完全一致；
    ///   ③ 方法结束时（Postfix）清空标记，避免跨次残留。
    ///   只跳过**本体那一次**，叶子（8 瓶）照旧各结算一次 ⇒ 合计 = 单价之和 ≈ 整箱价的正常量级。
    ///
    /// 不动 Vanessa 的 `NoContrabandCrimePatch`（同目标方法，Harmony 多 Prefix 都会跑，互不干扰）。
    /// </summary>
    internal static class ContainerSaleDedup
    {
        /// <summary>本次 PerformOnSoldCheck 里「不参与违禁品结算」的容器本体。</summary>
        private static readonly HashSet<GameItem> _skipContraband = new HashSet<GameItem>();

        /// <summary>剥 `#N` 后缀（克隆/读档/复合物品实例化会给 id 加序号），照 BeerHallOrator.BaseId（:203-208）。</summary>
        private static string BaseId(string id)
        {
            if (string.IsNullOrEmpty(id)) return id;
            int cut = id.IndexOf('#');
            return cut > 0 ? id.Substring(0, cut) : id;
        }

        /// <summary>本体是否含有与本体同 identifier 的子物品（表明"容器 + 同款内容物"被重复计费）。</summary>
        private static bool ContainsSameIdChild(GameItem item)
        {
            try
            {
                string baseId = BaseId(item.identifier);
                if (string.IsNullOrEmpty(baseId)) return false;
                var kids = item.FindAllChildItems();
                if (kids == null) return false;
                for (int i = 0; i < kids.Count; i++)
                {
                    var k = kids[i];
                    if (k == null) continue;
                    if (string.Equals(BaseId(k.identifier), baseId, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PerformOnSoldCheck))]
        internal static class PerformOnSoldCheckPrefix
        {
            private static void Prefix(GameItem item)
            {
                try
                {
                    _skipContraband.Clear();
                    if (item == null) return;
                    if (!ContainsSameIdChild(item)) return;
                    _skipContraband.Add(item);
                    Debug.Log(Plugin.LogTag + " 卖出结算去重：" + item.identifier
                              + " 含同 identifier 子物品，跳过本体那一次违禁品结算（只记叶子，避免嫌疑度翻倍）");
                }
                catch { }
            }

            private static void Postfix()
            {
                try { _skipContraband.Clear(); } catch { }
            }
        }

        /// <summary>只在被标记的容器本体上早退；其余一律放行（不改 Vanessa 的同类补丁）。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.CheckSoldContraband))]
        internal static class CheckSoldContrabandPrefix
        {
            private static bool Prefix(GameItem gameItem)
            {
                try
                {
                    if (gameItem != null && _skipContraband.Contains(gameItem)) return false;
                }
                catch { }
                return true;
            }
        }
    }
}
