using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 卷烟（0，绿；owner 2026-12-22 / 2026-12-27 改稿）：
    ///   「填料草可以和文档、报纸、卷纸或厕纸组合为价格减半的赝品烟。出售这种烟会涉嫌危害消费者安全。」
    ///   owner 2026-12-27：「改动并加强。」→ 材料从「只有报纸」扩到 **文档 / 报纸 / 卷纸 / 厕纸**；
    ///   处罚加强：每包 ENDANGERMENT 25 → 50，并给赝品烟打上原版 `ENDANGERMENT_ITEM_TAG`
    ///   （原版 PerformOnSoldCheck → CheckSoldEndangermentItem 按成交价累计 endangermentItemTracker）。
    ///
    /// 交互（owner 2026-12-23）：**拖动合成**——把报纸拖到填料草上（和玻璃刀/线缆钳那类「拖到目标物品上用」同一套
    /// `GameItem.MayTarget/CanTarget/Target` 路径），不再用右键「激活」。原版拖放逻辑：
    ///   `ItemMouseDragHandler` 里 `if (lastItem != null && currentItem.MayTarget(lastItem) && currentItem.CanTarget(lastItem))
    ///        { currentItem.Target(lastItem); }`（dump `ItemMouseDragHandler.cs:696-700`）
    ///   `GameItem.Target(targetItem)` 会依次调 `this.onThisTargetItemFunc` / `target.onItemTargetThisFunc` 等（`GameItem.cs:1167-1185`）。
    /// 所以我们只需要在「填料草 → 报纸」这一对上说 May/Can = true，并在 `Target` 前缀里完成合成。
    ///
    /// 产出：`PreBuiltItemHelper.CounterfeitCigarette()`（packet_red_cigarette + 赝品特征）+
    ///   `MAKESHIFT`（简易自制）+ 自定义「土制」-50% 特征（`SetValueModifier` 与 `SetPreExposedValueMod` 同写，
    ///   价签上的 (-50%) 由 `ItemFeature.GetPublicDisplay()` 自动拼）。
    /// 出售：`PlayerStore.PerformOnSoldCheck` 后置按包记 `ENDANGERMENT`（危害消费者安全）25/包；
    ///   整条烟本体用 `ContainerSaleDedup.ShouldSkipBody` 同款判据跳过，子包逐件计。
    /// </summary>
    internal static class RollCigarette
    {
        private const string FillerId = "fillerweed";
        private const string NewspaperId = "newspaper";
        private const string PaperTowelId = "paper_towel";   // 卷纸（原版 Roll of Paper Towels）
        private const string ToiletPaperId = "toilet_paper";  // 厕纸（原版 Roll of Toilet Paper）
        private const string CigaretteTag = "CIGARETTE_TAG";
        private const string GenuineCategory = "CATEGORY_GENUINE_CIGARETTE";
        private const string CounterfeitCondition = "counterfeitCigarette";
        private const string CrudeFeatureId = "dsp_crude";
        private const string CrudeCategory = "CATEGORY_DSP_CRUDE";
        private const string MakeshiftType = "MAKESHIFT";
        private const int CrudePercent = -50;
        private const string CrimeId = "ENDANGERMENT";
        private const int CrimePerPack = 50;   // 2026-12-27「加强」：25 → 50

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkRollCigarette);

        private static bool IsFiller(GameItem item)
        {
            try { return item != null && item.identifier == FillerId; }
            catch { return false; }
        }

        /// <summary>
        /// 2026-12-27 owner：「填料草可以和**文档、报纸、卷纸或厕纸**组合为价格减半的赝品烟。」
        ///   · 报纸 = newspaper；卷纸 = paper_towel；厕纸 = toilet_paper；
        ///   · 文档 = 原版 DOCUMENT 类（tag 或 game type；说明书/手册/纸张文件等）——报纸本来也是 DOCUMENT，
        ///     上面的 id 判断先覆盖它。
        ///   · 仍然拒收被锁住的（ITEM_BEHIND_LOCK_TAG，剧情关键文档不能拿来卷烟）。
        /// </summary>
        private static bool IsPaperMaterial(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (item.IsTag("ITEM_BEHIND_LOCK_TAG")) return false;
                if (item.identifier == NewspaperId || item.identifier == PaperTowelId
                    || item.identifier == ToiletPaperId) return true;
                if (item.IsTag("DOCUMENT") || item.IsGameItemType("DOCUMENT")) return true;
                return false;
            }
            catch { return false; }
        }

        /// <summary>拖动合成的前置：两者在同一个容器里，且纸质材料还在（没被别的东西吃掉）。</summary>
        private static bool CanCombine(GameItem filler, GameItem paper)
        {
            if (!Active || !IsFiller(filler) || !IsPaperMaterial(paper)) return false;
            if (filler.parentInventory == null) return false;
            if (!ReferenceEquals(filler.parentInventory, paper.parentInventory)) return false;
            return true;
        }

        // ---------------------------------------------------------------- 允许把报纸拖到填料草上
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget))]
        internal static class MayTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanCombine(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget))]
        internal static class CanTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanCombine(__instance, targetItem)) __result = true; } catch { }
            }
        }

        // ---------------------------------------------------------------- 放手 = 卷烟
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
        internal static class TargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                if (!CanCombine(__instance, targetItem)) return true;   // 不是这一对：走原版
                try
                {
                    if (Roll(__instance, targetItem)) return false;     // 卷成功：不再跑原版 Target
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 卷烟：拖动合成失败 " + e.Message);
                }
                return true;
            }
        }

        /// <summary>消耗 1 填料草 + 1 纸质材料（文档/报纸/卷纸/厕纸），产出一包赝品烟（放回填料草所在容器）。</summary>
        private static bool Roll(GameItem filler, GameItem paper)
        {
            try
            {
                var inv = filler != null ? filler.parentInventory : null;
                if (inv == null || paper == null) return false;

                // 先把两件材料从容器里拿出来（腾出格子），再放成品；放不下就原样放回，绝不凭空吞材料。
                try { inv.Expel(filler); } catch { }
                try { inv.Expel(paper); } catch { }

                GameItem cig = null;
                try { cig = PreBuiltItemHelper.CounterfeitCigarette(); } catch { }
                if (cig == null)
                {
                    try { GraphUtils.TryAcceptAll(inv, filler); } catch { }
                    try { GraphUtils.TryAcceptAll(inv, paper); } catch { }
                    return false;
                }

                try { cig.SetGameItemType(MakeshiftType); } catch { }   // 「简易自制」
                AddCrudeFeature(cig);                                    // 「土制」-50%
                // 2026-12-27「加强」：也挂原版「危害消费者安全物品」标签 —— 原版 PerformOnSoldCheck 的
                //   CheckSoldEndangermentItem 会按成交价往 endangermentItemTracker 累加（每 300 → ENDANGERMENT）。
                try { cig.EnableTag("ENDANGERMENT_ITEM_TAG"); } catch { }

                int left = 1;
                try { left = GraphUtils.TryAcceptAll(inv, cig); } catch { left = 1; }
                if (left != 0)
                {
                    try { cig.Destroy(); } catch { }
                    try { GraphUtils.TryAcceptAll(inv, filler); } catch { }
                    try { GraphUtils.TryAcceptAll(inv, paper); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 卷烟：容器里放不下成品，材料已放回");
                    return false;
                }

                ConsumeOne(inv, filler);
                ConsumeOne(inv, paper);
                try { StoreUIManager.Instance?.Notify(Txt.Fmt("dsp_roll_cigarette_done", 1)); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 卷烟：卷好 1 包赝品烟（土制 -50%）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 卷烟：Roll 异常 " + e.Message);
                return false;
            }
        }

        /// <summary>只消耗 1 个：一叠材料时减一并放回容器，最后一份才 Destroy（避免一叠 5 份只出一包）。</summary>
        private static void ConsumeOne(GameInventory inv, GameItem item)
        {
            if (item == null) return;
            try
            {
                if (item.unitCount > 1 && inv != null)
                {
                    item.unitCount--;
                    try { GraphUtils.TryAcceptAll(inv, item); } catch { }
                    return;
                }
            }
            catch { }
            try { item.Destroy(); } catch { }
        }

        private static void AddCrudeFeature(GameItem cig)
        {
            try
            {
                if (cig == null) return;
                if (cig.IsAlreadyContainFeatureWithId(CrudeFeatureId)) return;
                var f = new ItemFeature(ItemFeature.FeatureType.Normale);
                f.identifier = CrudeFeatureId;
                f.category = CrudeCategory;
                f.valueStage = ItemFeature.ValueStage.Innate;
                f.isFeatureMatch = true;
                string label = Txt.Get("dsp_roll_cigarette_crude");
                f.SetPublicDisplay(label);
                f.SetActualDisplay(label);
                f.SetValueModifier(CrudePercent);
                f.SetPreExposedValueMod(CrudePercent);
                cig.AddItemFeature(f);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 卷烟：挂土制特征失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 卖出：危害消费者安全
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PerformOnSoldCheck))]
        internal static class SoldCrimePatch
        {
            private static void Postfix(GameItem item)
            {
                if (!Active || item == null) return;
                try
                {
                    int packs = CountCounterfeit(item);
                    if (packs <= 0) return;
                    var store = PlayerStore.Instance;
                    if (store == null || store.secData == null) return;
                    store.secData.CommitCrime(CrimeId, CrimePerPack * packs);
                    DiagSwitch.Log(Plugin.LogTag + " 卷烟：卖出 " + packs + " 包赝品烟 → 危害消费者安全 +"
                                   + (CrimePerPack * packs));
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 卷烟：罪证结算失败 " + e.Message);
                }
            }
        }

        private static int CountCounterfeit(GameItem sold)
        {
            int n = 0;
            try
            {
                bool skipBody = false;
                try { skipBody = ContainerSaleDedup.ShouldSkipBody(sold); } catch { }
                if (!skipBody && IsCounterfeit(sold)) n++;

                var kids = sold.FindAllChildItems();
                if (kids != null)
                {
                    for (int i = 0; i < kids.Count; i++)
                    {
                        var k = kids[i];
                        if (k == null) continue;
                        try { if (k.IsTag("ITEM_BEHIND_LOCK_TAG")) continue; } catch { }
                        if (IsCounterfeit(k)) n++;
                    }
                }
            }
            catch { }
            return n;
        }

        private static bool IsCounterfeit(GameItem item)
        {
            try
            {
                if (item == null) return false;
                if (!item.IsTag(CigaretteTag)) return false;
                var f = item.FindItemFeatureByCategory(GenuineCategory);
                if (f != null && f.realCondition != null)
                    return f.realCondition.identifier == CounterfeitCondition;
            }
            catch { }
            return false;
        }
    }
}
