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
    ///   ① `PerformOnSoldCheck` 的 **Prefix** 只做一件事：若「本体含任意子物品」且本体**没打**
    ///      `IGNORE_CHILD_VALUE`（`GameItem.cs:1869-1872`：带这个 tag 时 `GetItemMiscValue` 不摊子物品价），
    ///      就把本体记进一个"跳过集合"；
    ///   ② 我们自己新挂一个 `SecData.CheckSoldContraband` 的 **Prefix**：只当 `gameItem` 在跳过集合里
    ///      才 `return false`（等价于原方法对本体不结算），其余一律放行 ⇒ 无标记时与原版完全一致；
    ///   ③ 方法结束时（Postfix）清空标记，避免跨次残留。
    ///   只跳过**本体那一次**，叶子（8 瓶）照旧各结算一次 ⇒ 合计 = 单价之和 ≈ 整箱价的正常量级。
    ///
    ///   ⚠ 判据必须是「含任意子物品」而不是「含同 identifier 子物品」：标准装箱是
    ///   `beerCase` 装 8 个 `red_beer`（id 天然不同，ContainerItemDirectory.cs:317-343 /
    ///   PreBuiltItemHelper.FullBeer :129-137），同 id 判据对真实场景恒为 false。
    ///
    /// 不动 Vanessa 的 `NoContrabandCrimePatch`（同目标方法，Harmony 多 Prefix 都会跑，互不干扰）。
    /// </summary>
    internal static class ContainerSaleDedup
    {
        /// <summary>本次 PerformOnSoldCheck 里「不参与违禁品结算」的容器本体。</summary>
        private static readonly HashSet<GameItem> _skipContraband = new HashSet<GameItem>();

        /// <summary>
        /// 卖出去时是否「本体那一份不该再单独结算」：本体含**会被结算的**子物品，且本体没打 `IGNORE_CHILD_VALUE`。
        /// 依据：`GetItemMiscValue`（GameItem.cs:1867-1879）在无 IGNORE_CHILD_VALUE 时会把
        /// `GetCurrentChildValue` 摊进本体价 ⇒ 本体那笔已经等于"含货整箱价"，再对每件子物品各记一次就是 ×2。
        /// ⚠ 计数必须排除 `ITEM_BEHIND_LOCK_TAG`（暗格子物品），与两条原版口径一致：
        ///   · `PerformOnSoldCheck`（PlayerStore.cs:2768-2774）暗格子物品**不进结算列表**；
        ///   · `GetCurrentChildValue`（GameItem.cs:1884+）同样跳过它 ⇒ 本体价里也不含暗格货物。
        ///   若不排除，走私暗格塞满、明面空着的容器会被判成"含货"，本体那一次也跳过 ⇒ 一次犯罪都不记。
        /// </summary>
        internal static bool ShouldSkipBody(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (item.IsTag("IGNORE_CHILD_VALUE")) return false;      // 本体价不含子物品 ⇒ 本体那笔合法
                var kids = item.FindAllChildItems();
                if (kids == null || kids.Count == 0) return false;
                for (int i = 0; i < kids.Count; i++)
                {
                    var k = kids[i];
                    if (k == null) continue;
                    bool behindLock = false;
                    try { behindLock = k.IsTag("ITEM_BEHIND_LOCK_TAG"); } catch { }
                    if (!behindLock) return true;                          // 有任意一件"真会被结算"的子物品
                }
                return false;                                              // 子物品全在暗格里 ⇒ 本体照常结算
            }
            catch { return false; }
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
                    if (!ShouldSkipBody(item)) return;
                    _skipContraband.Add(item);
                    DiagSwitch.Log(Plugin.LogTag + " 卖出结算去重：" + item.identifier
                              + " 含子物品且本体价已摊入，跳过本体那一次违禁品结算（只记叶子，避免嫌疑度翻倍）");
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
