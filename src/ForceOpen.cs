using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 暴力破拆（0，绿）：可以用等离子切割机或撬棍强行打开物资箱。
    /// 撬棍会被损毁，但破坏的内部物品更少。
    ///
    /// 原版口径（反编译核实 LockHelper.cs / ContainerItemDirectory.cs / GameItemFunc.cs）：
    ///   · 可开的箱子只有 5 种：`sec_box` / `med_box` / `eng_box` / `service_box` / `evidence_box`，
    ///     它们由 `LockHelper.InitLockedContainerItem` 打上 `LOCKED_CONTAINER_TAG` + `SUPPLY_CRATE`
    ///     类型 + `LOCK_STATUS`（LockHelper.cs:25-38）；
    ///   · 开箱的唯一真入口是 `LockHelper.UnlockContainer(item, force)`（LockHelper.cs:75）：
    ///     解锁内胆窗口、去掉 `SUPPLY_CRATE`、把内胆里的 `ITEM_BEHIND_LOCK_TAG` 摘掉；
    ///     `force == true` 会跳过 `TryRefillForBetterLuck`（LockHelper.cs:96-99），
    ///     正好避免"我们刚毁掉一部分，原版又整箱补满"；
    ///   · 钥匙/撬棍这类"用完即毁"的现成口径：`TryOpenLock` 里 `key.Destroy()`（LockHelper.cs:173）、
    ///     清障工具 `DebrisHelper.ClearWithTool` 里 `tool.Destroy()`（DebrisHelper.cs:196）。
    ///
    /// 物品 id 对照（已用游戏本体中文串表核实）：设计稿里的「等离子切割机」= `welder`
    /// （`item_welder_name` 的中文就是「等离子切割机」，不是「焊枪」——之前按代码名误判过）；
    /// 「撬棍」= `crowbar`。所以切割档只用 `welder`，跟设计稿一字不差。
    ///
    /// 实现方式照原版钥匙卡的"物品拖到物品上"三件套（MiscItemDirectory.cs:1087-1092）：
    /// 给撬棍/切割工具挂 `mayItemTargetItemFunc` / `canItemTargetItemFunc` / `onItemTargetItemFunc`，
    /// 拿工具去点锁着的箱子就强行开。
    /// </summary>
    internal static class ForceOpen
    {
        internal const string CrowbarId = "crowbar";

        /// <summary>切割档：等离子切割机（item id = `welder`，本体中文名就是「等离子切割机」）。</summary>
        internal static readonly string[] CutterIds = { "welder" };

        /// <summary>切割档会毁掉箱内物品的比例（%）。</summary>
        internal const int CutterLossPercent = 50;

        /// <summary>撬棍档会毁掉箱内物品的比例（%）—— 比切割少。</summary>
        internal const int CrowbarLossPercent = 25;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkForceOpen);

        private static bool IsCrowbar(GameItem item)
        {
            return item != null && item.identifier == CrowbarId;
        }

        private static bool IsCutter(GameItem item)
        {
            if (item == null) return false;
            return CutterIds.Contains(item.identifier);
        }

        // ---------------------------------------------------------------- 不改任何物品的回调，只补"我们这一对"的判定
        // 演进史（两次都是同一个坑）：
        //   ① 先把 may/can/onItemTargetItemFunc 挂在**工具**上 → 工具对别的东西的交互被
        //      `MayTarget` 里的 `flag = flag & obj & flag3`（**与**）否掉，
        //      "囤积癖"的垃圾堆因此用不了撬棍/切割机；
        //   ② 改成挂在**箱子**上 → 同理反过来：箱子对所有"不是撬棍/切割机"的东西返回 false，
        //      **原版钥匙卡也就开不了箱子**了。
        //
        // 结论：只要给物品挂一个"会投反对票"的委托，就必然破坏那个物品的其它交互。
        // 所以现在**一个委托都不挂**，改成在 `GameItem.MayTarget` / `Target` 这两个总入口上
        // 只对「撬棍/等离子切割机 → 锁着的物资箱」这一对做特判，其它组合原样放行。
        private static bool IsOurPair(GameItem tool, GameItem crate)
        {
            if (!Active || tool == null || crate == null) return false;
            try
            {
                if (!IsCrowbar(tool) && !IsCutter(tool)) return false;
                if (!crate.IsTag("LOCKED_CONTAINER_TAG")) return false;
                // 工具必须是你自己的；箱子不要求拥有 —— 治安部没收的证据箱、偷来的箱子
                // 都是未拥有但锁着的，这正是这个特质要撬开的目标。
                // （`LockHelper.IsCurrentlyLocked` 内部要求箱子已拥有，这里不能直接用。）
                if (!GeneralHelper.IsItemOwned(tool)) return false;
                return crate.GetTagReadonly("LOCK_STATUS").GetBool();
            }
            catch { return false; }
        }

        /// <summary>能不能拖上去：只对我们这一对直接判 true，其它组合完全交给原版。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget))]
        internal static class MayTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                // 拖拽方向不一定是「工具.MayTarget(箱子)」，箱子也可能反过来问；
                // 两个方向都认，避免"拖上去却没反应"。
                if (IsOurPair(__instance, targetItem)) { __result = true; return false; }
                if (IsOurPair(targetItem, __instance)) { __result = true; return false; }
                return true;
            }
        }

        /// <summary>
        /// 光让 `MayTarget` 返回 true 不够 —— 拖放判定是
        /// `currentItem.MayTarget(target) &amp;&amp; currentItem.CanTarget(target)`（ItemMouseDragHandler.cs:482/509/542/637）。
        /// 撬棍/切割机上没有任何 `canItemTargetItemFunc`，所以原版 `CanTarget` 恒为 false：
        /// 玩家看到的就是「拖上去毫无反应」（玩家反馈「等离子切割机放到物资箱上没用」就是这个）。
        /// 这里把这一对一起放行。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget))]
        internal static class CanTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (IsOurPair(__instance, targetItem)) { __result = true; return false; }
                if (IsOurPair(targetItem, __instance)) { __result = true; return false; }
                return true;
            }
        }

        /// <summary>真的拖上去了：先强行开箱，然后让原版继续跑（音效/UI 刷新照旧）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
        internal static class TargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                if (IsOurPair(__instance, targetItem))
                {
                    ForceOpenCrate(__instance, targetItem);
                    return true;
                }
                if (IsOurPair(targetItem, __instance))
                {
                    ForceOpenCrate(targetItem, __instance);
                    return true;
                }
                try
                {
                    if (Active && (IsCrowbar(__instance) || IsCutter(__instance)))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 暴力破拆：工具拖到了 "
                            + (targetItem != null ? targetItem.identifier : "null")
                            + " 上，但不是「上锁的物资箱」（需要 LOCKED_CONTAINER_TAG + IsCurrentlyLocked）");
                    }
                }
                catch { }
                return true;
            }
        }

        private static bool MayForceOpen(GameItem source, GameItem target)
        {
            if (!Active) return false;
            try
            {
                if (!IsCrowbar(source) && !IsCutter(source)) return false;
                if (target == null || !target.IsTag("LOCKED_CONTAINER_TAG")) return false;
                if (!GeneralHelper.IsItemOwned(source)) return false;
                return target.GetTagReadonly("LOCK_STATUS").GetBool();   // 同上：不要求箱子已拥有
            }
            catch { return false; }
        }

        private static void ForceOpenCrate(GameItem source, GameItem target)
        {
            if (!Active) return;
            if (!MayForceOpen(source, target)) return;

            try
            {
                bool crowbar = IsCrowbar(source);
                int lossPercent = crowbar ? CrowbarLossPercent : CutterLossPercent;

                // force: true → 跳过"运气提升整箱重 fill"，不然毁掉的又会被补回来
                LockHelper.UnlockContainer(target, true);

                int destroyed = DestroySomeContents(target, lossPercent, crowbar);

                try { EmporiumAudioPlayer.Instance.audioClickClick.Play(); } catch { }

                if (crowbar)
                {
                    try
                    {
                        source.Destroy();
                        DiagSwitch.Log(Plugin.LogTag + " 暴力破拆：用撬棍撬开 " + target.identifier
                                  + "，毁掉 " + destroyed + " 件内容物，撬棍已损毁");
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 暴力破拆：撬棍损毁失败 " + e.Message);
                    }
                }
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 暴力破拆：用 " + source.identifier + " 切开 " + target.identifier
                              + "，毁掉 " + destroyed + " 件内容物");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 暴力破拆：强行开箱失败 " + e.Message);
            }
        }

        /// <summary>按比例销毁箱内物品，返回销毁件数（切割 50%、撬棍 25%）。</summary>
        private static int DestroySomeContents(GameItem crate, int lossPercent, bool crowbarRounding)
        {
            if (crate == null || crate.contentWindow == null || crate.contentWindow.children == null) return 0;
            if (crate.contentWindow.children.Count == 0) return 0;
            if (!(crate.contentWindow.children[0] is GameInventory inv) || inv.childItems == null) return 0;

            // 必须先拷贝再销毁（边遍历边删会抛异常）
            var contents = inv.childItems.ToList();
            if (contents.Count == 0) return 0;

            // 切割向上取整（至少毁一半），撬棍向下取整（小箱子可以一件不毁）——
            // 用 RoundToInt 会出现银行家舍入：1 件时 0.5 → 0，切割连一件都不毁，和口径不符。
            int count = crowbarRounding
                ? Mathf.FloorToInt(contents.Count * lossPercent / 100f)
                : Mathf.CeilToInt(contents.Count * lossPercent / 100f);
            count = Mathf.Clamp(count, 0, contents.Count);
            if (count <= 0) return 0;

            // 随机挑，不总是毁掉最前面几件
            var order = contents.OrderBy(_ => UnityEngine.Random.value).ToList();
            int destroyed = 0;
            for (int i = 0; i < count && i < order.Count; i++)
            {
                try
                {
                    if (order[i] == null) continue;
                    order[i].Destroy();
                    destroyed++;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 暴力破拆：销毁内容物失败 " + e.Message);
                }
            }
            return destroyed;
        }
    }
}
