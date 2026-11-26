using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// **#22 容器容量诊断**（2026-11-27，只记录、不改变行为）。
    ///
    /// 玩家报告（工坊 #22 / 帕图纳克斯）：装 **CAPACITY EXPANSION**（储存区/机器区/暗格扩到 20×20）后，
    /// XUXU 烟酒拓展的「迷你储存区 / 多功能收纳仓 / 防潮盒」不再跟着扩容；**停用本 mod 即恢复**；
    /// 原版储存箱与暗格正常。
    ///
    /// 最大嫌疑：`src\ItemLoadGuard.cs` 在物品创建抛异常时回**空壳物品**
    /// （`ItemDirectory.CreateEmptyItem`）⇒ 若那三个容器的创建异常被吞，容量初始化（建容器时的网格尺寸、
    /// 允许存放的标签/白名单）整段丢失 —— 与「停用本 mod 就恢复」完全吻合。
    ///
    /// 但**在拿到玩家日志前不改全局兜底语义**（改成 `return null` 会让调用方当场 NRE，
    /// 那正是这条兜底存在的理由）。所以这里只做三件事：
    ///   ① 在所有容器初始化的公共入口 `ContainerHelper.InitContainerItem(...)` 上打一条
    ///      **`容器容量诊断`** 日志：容器 id、**当时的网格尺寸**（= 容量算成多少）、是不是带 CONTAINER_TAG；
    ///   ② 记录本局见过的容器 id 清单（同一 id 只打一次，避免刷屏）；
    ///   ③ 暴露 `Dump()`，玩家报障时可让其它诊断点把清单一起打出来。
    ///
    /// 玩家日志 grep 关键词：**`容器容量诊断`**（配合 `物品加载兜底[容器]` 看是否走了兜底）。
    ///
    /// ⚠ 只用安全 API：`GameInventory.gridWidth/gridHeight`（我们别处已在用）、`GameItem.IsTag`、
    ///   `AccessTools` 只对**具体类型 + 固定签名**取方法；无反射外部、无 `System.IO`。
    /// </summary>
    internal static class ContainerCapacityDiag
    {
        private static readonly HashSet<string> _seen = new HashSet<string>();

        /// <summary>把本局见过的容器清单打出来（供别处诊断调用；幂等）。</summary>
        internal static void Dump(string why)
        {
            try
            {
                if (_seen.Count == 0) return;
                var ids = new List<string>(_seen);
                Debug.Log(Plugin.LogTag + " 容器容量诊断[清单]（" + why + "）：本局初始化过 " + ids.Count
                          + " 种容器：" + string.Join("、", ids.ToArray()));
            }
            catch { }
        }

        /// <summary>
        /// 容器初始化的公共入口（`ContainerHelper.InitContainerItem(GameInventory, GameItem, List&lt;string&gt;, List&lt;string&gt;)`，
        /// ContainerHelper.cs:140）。Postfix 只读参数、不改任何状态。
        /// </summary>
        [HarmonyPatch(typeof(ContainerHelper), nameof(ContainerHelper.InitContainerItem),
            new[] { typeof(GameInventory), typeof(GameItem), typeof(List<string>), typeof(List<string>) })]
        internal static class InitContainerItemPatch
        {
            private static void Postfix(GameInventory itemInventory, GameItem item)
            {
                try
                {
                    string id = item != null ? item.identifier : "(null)";
                    int w = -1, h = -1;
                    try
                    {
                        // gridWidth/gridHeight 只在 `GameGridInventory` 上有（基类 GameInventory 没有）
                        // 容量 = 网格形状的大小：`GameGridInventory.inventoryShape`（GameGridInventory.cs:183/195）
                        var grid = itemInventory as GameGridInventory;
                        if (grid != null && grid.inventoryShape != null)
                        {
                            w = grid.inventoryShape.width;
                            h = grid.inventoryShape.height;
                        }
                    }
                    catch { }

                    bool containerTag = false;
                    try { containerTag = item != null && item.IsTag("CONTAINER_TAG"); } catch { }

                    // 同一 id 只打一次（初始化本身可能被反复调用）
                    if (id != null && _seen.Contains(id)) return;
                    if (id != null) _seen.Add(id);

                    Debug.Log(Plugin.LogTag + " 容器容量诊断：容器 " + id + " 初始化 → 网格 " + w + "×" + h
                              + "（容量 " + (w >= 0 && h >= 0 ? (w * h).ToString() : "?") + "）"
                              + "，CONTAINER_TAG=" + containerTag
                              + "，owned=" + (item != null && GeneralHelper.IsItemOwned(item))
                              + " —— 若这里尺寸是 0×0/异常值，说明容量初始化没跑到或参数被换掉");
                }
                catch { }
            }
        }
    }
}
