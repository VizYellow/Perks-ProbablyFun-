using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 禁酒令（0，中性）：所有酒水都被视为初级违禁品。
    ///
    /// 原版口径（已反编译核实 ContrabandHelper.cs）：
    ///   · 违禁品 = `CONTRABAND_ITEM_TAG` 标签 + `CONTRABAND_LEVEL` 标签（字符串 LOW/MID/HIGH/CRITICAL，
    ///     同时写一份 int 1/2/3/4），外加 `CONTRABAND` 这个 GameItemType；
    ///   · `ContrabandHelper.InitContrabandItem(item, level)` 就是原版"把它变成 N 级违禁品"的入口
    ///     （`ContrabandHelper.cs:45-54`：level 1 → CONTRABAND_LEVEL_LOW = 初级）。
    ///   · 盘查、查抄、罚款、展示柜引来的买家全都读这几个标签，所以只要打上就不用再管别的。
    ///
    /// 实现：
    ///   1. 后置 `GameItem.SetGameItemType(string)`：任何物品被标成 `ALCOHOL` 的那一刻立刻
    ///      补上初级违禁（酒瓶、成箱的酒、mod 加的酒都走这条路，不用维护 id 白名单）；
    ///   2. 读档/新开局时扫一遍已有物品，把老存档里已经在手上的酒补上。
    /// </summary>
    internal static class Prohibition
    {
        internal const int Level = 1;   // 1 = CONTRABAND_LEVEL_LOW（初级）；2026-11-23 按 owner 新稿 2 → 1

        /// <summary>owner 新稿：发酵中的酒售价 50。</summary>
        internal const long FermentingValue = 50L;

        private static bool _busy;

        // ---------------------------------------------------------------------------------------------
        // P0 热修（2026-11-27，审计定性：0.9.776 上线版卡死）
        //
        // 根因：`AlcoholIsContrabandPatch` 挂在 `GameItem.SetGameItemType` 的 **Postfix** 上
        // （GameItem.cs:2279-2286，超热路径）。第三方探针物品 `ds_stocking_probe` 每帧被重设 ALCOHOL 类型，
        // 而它的 `CONTRABAND_ITEM_TAG` 不持久（每帧新实例/被剥）⇒ `ContrabandHelper.IsContraband`
        // （只认标签，ContrabandHelper.cs:868-875）恒 false ⇒ 每帧 `InitContrabandItem` + 每帧一行日志
        // ⇒ 主线程被日志写满（实测 ~869 行/秒），游戏直接卡死。
        //
        // 三道闸（都不影响「同种酒多瓶各自标记」——不同实例各自记账）：
        //   ① 日志按 identifier 只打一次（`_loggedIds`）——最紧急，先把日志止血；
        //   ② 已成功标记过的**实例**直接跳过（`_done`，引用比较；GameItem 没重写 Equals）；
        //   ③ 兜底：Init 之后回读 `IsContraband`，仍 false ⇒ 按 identifier 记一次 warning 并**拉黑该 id**，
        //      绝不对「标签系统完全不生效」的物品无限自旋。
        // ---------------------------------------------------------------------------------------------
        private static readonly HashSet<string> _loggedIds = new HashSet<string>();
        private static readonly HashSet<string> _blacklist = new HashSet<string>();
        private static readonly HashSet<GameItem> _done = new HashSet<GameItem>();

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkProhibition);

        /// <summary>把一件物品按「酒 → 初级违禁品」处理（已经是违禁品的跳过，不降级也不升级）。</summary>
        internal static void Apply(GameItem item)
        {
            if (!Active || item == null || _busy) return;
            try
            {
                if (!item.IsGameItemType("ALCOHOL")) return;

                string id = null;
                try { id = item.identifier; } catch { }
                if (!string.IsNullOrEmpty(id) && _blacklist.Contains(id)) return;   // ③ 已被拉黑
                if (_done.Contains(item)) return;                                   // ② 这个实例已处理过

                // ⚠ 2026-11-29 #77（owner 报「装箱啤酒卖出时犯罪嫌疑度结算两次」）：
                //   只让**真正会被卖出去的那一层**当违禁品，容器本体**只有在它不含同 id 子物品时**才算。
                //
                //   原版 `PlayerStore.PerformOnSoldCheck`（PlayerStore.cs:2768-2787）卖货时把
                //   「本体 + FindAllChildItems() 的全部子物品」摊成一个 list，逐个调
                //   `SecData.CheckSoldContraband`（:585-624）→ `CommitCrime(…, GetNegociatedValue())`，
                //   而 `CommitCrime`（:536-558）是**累加**。
                //   禁酒令若把 `beerCase` 本体和箱内 8 个 `red_beer` 都打上 `CONTRABAND_ITEM_TAG`，
                //   卖一箱 = 1（整箱打包价）+ 8（单价）= 约等于整箱总价 ×2 —— 玩家说的「两次」。
                //
                //   判据用 `GraphUtils.FindChildrenType`（只取**直接**子节点，1 层），与
                //   `ContrabandHelper.RecursiveInspect`（ContrabandHelper.cs:370）同一口径；
                //   identifier 剥 `#N` 后缀再比（同 BeerHallOrator.cs:203 BaseId，读档/克隆会给 id 加后缀）。
                if (HasSameIdChild(item)) { Remember(item); return; }

                if (ContrabandHelper.IsContraband(item)) { Remember(item); return; }

                _busy = true;
                try { ContrabandHelper.InitContrabandItem(item, Level); }
                finally { _busy = false; }

                // ③ 回读校验：标签系统对这件物品不生效时不要反复重试
                bool ok = false;
                try { ok = ContrabandHelper.IsContraband(item); } catch { }
                if (!ok)
                {
                    if (!string.IsNullOrEmpty(id) && _loggedIds.Add("fail:" + id))
                    {
                        Debug.LogWarning(Plugin.LogTag + " 禁酒令：标记后仍不是违禁品（" + id
                                         + "）—— 该 id 已拉黑，不再重试（可能是第三方物品每帧重置类型）");
                    }
                    if (!string.IsNullOrEmpty(id)) _blacklist.Add(id);
                    return;
                }

                Remember(item);
                if (!string.IsNullOrEmpty(id) && _loggedIds.Add(id))
                {
                    Debug.Log(Plugin.LogTag + " 禁酒令：酒水判为初级违禁品（" + id + "，同类只记一次）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：标记违禁失败（" + (item != null ? item.identifier : "?")
                                 + "）" + e.Message);
            }
        }

        /// <summary>把实例记进「已处理」集合（有上限，防长局物品销毁后引用堆积）。</summary>
        private static void Remember(GameItem item)
        {
            if (item == null) return;
            if (_done.Count > 4096) _done.Clear();
            _done.Add(item);
        }

        /// <summary>剥掉 identifier 的 `#N` 唯一化后缀（读档/克隆/复合物品实例化后会被加后缀）。</summary>
        private static string BaseId(string id)
        {
            if (string.IsNullOrEmpty(id)) return id;
            int cut = id.IndexOf('#');
            return cut > 0 ? id.Substring(0, cut) : id;
        }

        /// <summary>
        /// 这件容器是否含有**同 id 的直接子物品**（例：`beerCase` 里装着 `red_beer` ⇒ false；
        /// 而 `red_beer` 若自己又套了一层 `red_beer` ⇒ true）。
        ///
        /// 用途见 `Apply` 里的 #77 注：容器本体与箱内货物同 id 时，卖出去的其实是叶子，
        /// 本体不该再单独记一次犯罪嫌疑度。
        /// </summary>
        private static bool HasSameIdChild(GameItem item)
        {
            try
            {
                string self = BaseId(item.identifier);
                if (string.IsNullOrEmpty(self)) return false;
                var kids = GraphUtils.FindChildrenType<GameItem>(item);   // 直接子节点（1 层）
                if (kids == null || kids.Count == 0) return false;
                for (int i = 0; i < kids.Count; i++)
                {
                    var kid = kids[i];
                    if (kid == null) continue;
                    if (string.Equals(BaseId(kid.identifier), self, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// owner 新稿：**发酵中的酒售价 50 且视为烟酒类**。
        ///
        /// 2026-11-18 按设计稿：以前写成「麻醉品」（`SetGameItemType("NARCOTIC")`），稿里是「视为烟酒类」。
        /// 游戏里没有 TOBACCO 这个物品类型（反编译里 `SetGameItemType(...)` 用到的类型共 52 种，
        /// 只有 ALCOHOL / NARCOTIC / SUBSTANCE 等，没有「烟」），所以「烟酒类」按 **ALCOHOL（酒类）**
        /// 落地：它同时会被本特质自己的「所有酒水都是初级违禁品」那条接住 —— 这正是稿子的意思。
        /// 「发酵中」= `WINE_CONTAINER_TAG` 且 `WINE_CONTAINER_STATE == 1`
        /// （`WineHelper.StartFermentation` 置 1；`FinishFermentation` 置 2 并把它变回 100 块的成品酒）。
        /// </summary>
        internal static void ApplyFermenting(GameItem item)
        {
            if (!Active || item == null) return;
            try
            {
                if (!item.IsTag("WINE_CONTAINER_TAG")) return;
                if (item.GetTagReadonly("WINE_CONTAINER_STATE").GetInt() != 1) return;
                item.unitValue = FermentingValue;
                try { item.SetGameItemType("ALCOHOL"); } catch { }
                Debug.Log(Plugin.LogTag + " 禁酒令：发酵中的酒售价 " + FermentingValue + "、视为烟酒类（" + item.identifier + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 禁酒令：发酵酒处理失败 " + e.Message); }
        }

        /// <summary>读档 / 新开局：把已经在手上的酒补上（老存档兼容）。</summary>
        internal static void SweepOwned(string reason)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                int tagged = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    ApplyFermenting(item);   // 发酵中的酒：售价 50 + 麻醉品
                    if (!item.IsGameItemType("ALCOHOL")) continue;
                    if (ContrabandHelper.IsContraband(item)) continue;
                    Apply(item);
                    tagged++;
                }
                if (tagged > 0)
                {
                    Debug.Log(Plugin.LogTag + " 禁酒令：已把 " + tagged + " 件酒水补成初级违禁品（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：扫描存量酒水失败 " + e.Message);
            }
        }

        /// <summary>刚开始发酵的那一刻：立刻改成 50 块 + 麻醉品。</summary>
        [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.StartFermentation))]
        internal static class FermentingWinePatch
        {
            private static void Postfix(GameItem item) { ApplyFermenting(item); }
        }

        /// <summary>物品刚获得 ALCOHOL 类型的那一刻（原版所有酒都这么来的）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.SetGameItemType))]
        internal static class AlcoholIsContrabandPatch
        {
            private static void Postfix(GameItem __instance, string gameItemType)
            {
                if (!Active || __instance == null) return;
                if (!string.Equals(gameItemType, "ALCOHOL", StringComparison.Ordinal)) return;
                Apply(__instance);
            }
        }
    }
}
