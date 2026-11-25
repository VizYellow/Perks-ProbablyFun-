using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「没有垃圾」的垃圾桶过滤（设计稿 v5 括注）：
    ///   垃圾桶被改造成走私暗格后，**不能放存储类道具**，判断标准和原版走私暗格完全一样。
    ///
    /// 原版口径（`ContainerHelper.InitSmugglerBay`，ContainerHelper.cs:197-270）：
    ///   拒收这些 id —— makeshift_storage_bay / storage_bay / storage_bay_large /
    ///   storage_bay_gun / storage_bay_chem / hypertech_bay / machine_bay / machine_bay_ext /
    ///   smuggler_bay / smuggler_bay_mod / smuggler_bay_mini，
    ///   再拒收带 `BACKPACK_TAG`（背包）和 `CAGE_TAG`（笼子）的东西。
    ///
    /// 做法：给垃圾桶那个 GameInventory 挂一条 `mayInventoryAddItemFunc`（返回 false 就是拒收）。
    /// 原版会直接**赋值**这个字段（不是 +=），所以每天开门都补挂一次；重复挂只是多几条 AND 判断，无害。
    /// </summary>
    internal static class NoTrashFilter
    {
        private static readonly HashSet<string> BlockedIds = new HashSet<string>
        {
            "makeshift_storage_bay",
            "storage_bay",
            "storage_bay_large",
            "storage_bay_gun",
            "storage_bay_chem",
            "hypertech_bay",
            "machine_bay",
            "machine_bay_ext",
            // ⚠ 玩家「哈基陀佛」2026-11-16 报：「走私垃圾桶导致走私者暗格没办法升级，因为垃圾桶的类别改了
            //   导致走私者暗格塞不进去，是不是加一下走私者暗格进白名单」——照办：走私者暗格三件放开，
            //   其余储藏区 / 背包 / 笼子仍然拒收（那是原版走私暗格的判定，保留）。
            //   smuggler_bay / smuggler_bay_mod / smuggler_bay_mini 不再拒收。
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        /// <summary>
        /// 这件东西能不能塞进「走私暗格化的垃圾桶」（照抄原版走私暗格的判定）。
        ///
        /// 2026-11-16 owner 定案（方案 A）：**恢复「只收自己的东西」**——
        /// 原版 `InitSmugglerBay`（ContainerHelper.cs:203-206）第一件事就是 `IsItemOwned` 检查，
        /// 而我们在 `ConvertTrashcanToSmugglerBay()` 里为了修地下交易把 add 过滤整体置空了，
        /// 副作用是偷来的东西也能塞进去。现在补回来，但**地下交易开着的时候放行**
        /// （交易材料本来就是未拥有的货，卡死就没法换了）。
        /// </summary>
        internal static bool Acceptable(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (BlockedIds.Contains(item.identifier)) return false;
                if (item.IsTag("BACKPACK_TAG")) return false;
                if (item.IsTag("CAGE_TAG")) return false;

                bool owned = true;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { }
                if (!owned)
                {
                    bool trading = false;
                    try { trading = UndergroundTradeService.EnabledNow(); } catch { }
                    if (!trading)
                    {
                        LogOnce("not-owned:" + item.identifier, "没有垃圾：拒收未拥有的 " + item.identifier
                                + "（走私暗格只收自己的东西；地下交易开着时例外）");
                        return false;
                    }
                }
                return true;
            }
            catch { return true; }   // 判定炸了就放行，别把垃圾桶变成黑洞
        }

        private static readonly HashSet<string> _logged = new HashSet<string>();
        private static void LogOnce(string key, string msg)
        {
            try
            {
                if (_logged.Contains(key)) return;
                _logged.Add(key);
                Debug.Log(Plugin.LogTag + " " + msg);
            }
            catch { }
        }

        /// <summary>我们那条「拒收储物类」的委托（静态单例：判重时必须拿到同一个引用）。</summary>
        private static readonly Func<GameItem, GameInventory, bool> _blocker = (added, parentInv) => Acceptable(added);

        /// <summary>
        /// 幂等地把过滤挂到垃圾桶上（原版会重赋值 → 每天补挂）。
        /// ⚠ 以前每次调用都 `Delegate.Combine` 一个**新** lambda：原版没覆盖该字段时，委托链按天增长
        /// （100 天 = 100 层，每层都跑一遍 Acceptable）。现在用静态单例 + `GetInvocationList()` 判重，
        /// 和 `BuiltOnDump._onAdded` 同一套写法。
        /// </summary>
        internal static void EnsureHook()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.trashcanInvElement : null;
                if (inv == null) return;

                var cur = inv.mayInventoryAddItemFunc;
                if (cur != null)
                {
                    foreach (var one in cur.GetInvocationList())
                        if (ReferenceEquals(one, _blocker)) return;   // 已经在链上，别重复挂
                }
                inv.mayInventoryAddItemFunc = (Func<GameItem, GameInventory, bool>)Delegate.Combine(cur, _blocker);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 没有垃圾：垃圾桶过滤挂载失败 " + e.Message);
            }
        }
    }
}
