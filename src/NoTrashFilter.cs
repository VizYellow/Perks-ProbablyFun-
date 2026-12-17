using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「没有垃圾」的垃圾桶过滤：
    ///   垃圾桶被改造成走私暗格后，**储物类道具、背包、笼子都允许放进去**。
    ///
    /// owner 2026-12-04 决定：走私垃圾桶本质差不多是无限暗格，能放储藏区等于简化操作
    ///   ⇒ 取消「不能放哪些类型」的限制（原先照抄原版走私暗格的拒收清单，现已全部放开）。
    ///
    /// 历史说明（原版口径，我们**不再**照抄）：
    ///   `ContainerHelper.InitSmugglerBay`（ContainerHelper.cs:197-270）原版会拒收
    ///   makeshift_storage_bay / storage_bay / storage_bay_large /
    ///   storage_bay_gun / storage_bay_chem / hypertech_bay / machine_bay / machine_bay_ext /
    ///   smuggler_bay / smuggler_bay_mod / smuggler_bay_mini，
    ///   以及带 `BACKPACK_TAG`（背包）和 `CAGE_TAG`（笼子）的东西。
    ///
    /// 现在只保留一条限制：**只收自己的东西**（owner 2026-11-16 定案 A，未撤销；地下交易开着时例外）。
    ///
    /// 做法：给垃圾桶那个 GameInventory 挂一条 `mayInventoryAddItemFunc`（返回 false 就是拒收）。
    /// 原版会直接**赋值**这个字段（不是 +=），所以每天开门都补挂一次；重复挂只是多几条 AND 判断，无害。
    /// </summary>
    internal static class NoTrashFilter
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        /// <summary>
        /// 这件东西能不能塞进「走私暗格化的垃圾桶」。
        ///
        /// 2026-12-04 owner 放开类型限制：储物类道具、背包、笼子都能放（垃圾桶≈无限暗格，简化操作）。
        ///
        /// 2026-11-16 owner 定案（方案 A）：**只收自己的东西**——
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
                // ⚠ 2026-12-16 审查：这里原来只 Add 不设上限，键是 `item.identifier`，
                //   一局下来能积累上千条，且**跨存档也不清**（静态集合）→ 长期缓慢泄漏。
                //   与 Trait34._cornerLogged 同一套写法：超过 512 条整体清空，
                //   代价只是「重复日志再打一遍」，不影响任何判定。
                if (_logged.Count > 512) _logged.Clear();
                if (_logged.Contains(key)) return;
                _logged.Add(key);
                DiagSwitch.Log(Plugin.LogTag + " " + msg);
            }
            catch { }
        }

        /// <summary>我们那条过滤委托（静态单例：判重时必须拿到同一个引用）。</summary>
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
                // ⚠ 2026-12-14：这里原来用 `entry.trashcanInvElement`，而它是**只在造桶那一刻写一次**的缓存
                //   （唯一写入点 `MiscItemDirectory.cs:997`）。读档 / 换场景重建垃圾桶后，
                //   缓存指向上一局的旧库存 ⇒ `inv == null ? return` 直接返回，或者
                //   把过滤挂到一个**已经没人用的旧库存**上 —— 表现就是「走私垃圾桶该拒收的东西照样能塞进去」。
                //   改走 `TrashInv.Live`（活引用优先，缓存兜底），见 TrashInv.cs 注释。
                var entry = EmporiumEntry.Instance;
                var inv = TrashInv.Live(entry);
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
