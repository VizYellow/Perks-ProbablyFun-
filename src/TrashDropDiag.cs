using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 垃圾桶「放不进去」的诊断（**只记日志，不改任何行为**）。
    ///
    /// owner 2026-11-18：截图里往垃圾桶拖东西拖不进去，那件东西是**买来的免疫宁（绿针）**。
    /// 反编译核实，原版垃圾桶的唯一准入是：
    /// ```
    /// // MiscItemDirectory.cs:985-1006  Trashcan()
    /// gridInventory = DirectoryUtils.CreateGridWindow(10, 10).Item2;
    /// EmporiumEntry.Instance.trashcanInvElement = gridInventory;
    /// ContainerHelper.AllowOnlyTaggedItem(gridInventory, "IS_OWNED_TAG");   // ← :1006
    /// ```
    /// 也就是**只收带 `IS_OWNED_TAG` 的物品**。而买进来的东西按理是拥有的
    /// （`PlayerStore.OnItemBought`，PlayerStore.cs:2685-2706 里有 `GeneralHelper.SetItemOwned(gameItem);`）。
    /// 所以「买过却放不进」说明那件物品的拥有标记没生效（被谁摘掉了 / 从没打上），
    /// 但**具体是哪一步**只靠猜没意义 —— 这里给垃圾桶的准入套一层透明代理：
    /// 判定结果原样返回，只在「拒收」时把关键状态打一行日志，下次一试就能定性。
    ///
    /// ⚠ 不加任何门控：不管玩家有没有「没有垃圾」都要装 —— 这是诊断，不是功能。
    /// 也不改委托语义：原链照样跑，我们只是读它的返回值。
    /// </summary>
    internal static class TrashDropDiag
    {
        private sealed class Probe
        {
            internal Func<GameItem, GameInventory, bool> Prev;
            internal Probe _self;

            internal bool Call(GameItem item, GameInventory inv)
            {
                bool ok;
                try { ok = Prev == null || Prev(item, inv); }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 垃圾桶诊断：原准入判定抛异常 " + e.GetType().Name + "：" + e.Message);
                    return false;
                }
                if (!ok) Log(item);
                return ok;
            }
        }

        private static readonly HashSet<string> _logged = new HashSet<string>();

        private static void Log(GameItem item)
        {
            try
            {
                if (item == null) return;
                string id = null;
                try { id = item.identifier; } catch { }
                string key = id ?? "?";
                if (_logged.Contains(key)) return;
                _logged.Add(key);

                bool owned = false;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { }
                bool hasTag = false;
                try { hasTag = item.IsTag("IS_OWNED_TAG"); } catch { }
                string types = "?";
                try { types = string.Join(",", item.GetGameItemType()); } catch { }
                bool stolen = false;
                try { stolen = item.IsTag("STOLEN_TAG"); } catch { }
                bool locked = false;
                try { locked = LockHelper.IsCurrentlyLocked(item); } catch { }

                Debug.LogWarning(Plugin.LogTag + " 垃圾桶诊断：拒收「" + key + "」（IsItemOwned=" + owned
                                 + " IS_OWNED_TAG=" + hasTag + " 类型=" + types
                                 + " 赃物=" + stolen + " 上锁=" + locked + "）");
            }
            catch { }
        }

        /// <summary>幂等地给垃圾桶准入套一层透明代理（原版会重赋值，所以读档/开门各补一次）。</summary>
        internal static void EnsureHook(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.trashcanInvElement : null;
                if (inv == null) return;

                var cur = inv.mayInventoryAddItemFunc;
                if (cur != null && cur.Target is Probe) return;   // 已经套过了

                var p = new Probe { Prev = cur };
                p._self = p;
                inv.mayInventoryAddItemFunc = new Func<GameItem, GameInventory, bool>(p.Call);
                DiagSwitch.Log(Plugin.LogTag + " 垃圾桶诊断：已挂上「拒收原因」探针（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 垃圾桶诊断：探针挂载失败 " + e.Message);
            }
        }
    }
}
