using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 卷烟（0，绿；owner 2026-12-22）：
    ///   「填料草可以和报纸组合为价格减半的赝品烟。出售这种烟会涉嫌危害消费者安全。」
    ///
    /// 已核实（稳定版 dump `GameItem.cs` / `PreBuiltItemHelper.cs` / `ItemFeature.cs`）：
    ///   · 赝品烟物件 = `PreBuiltItemHelper.CounterfeitCigarette()`（= packet_red_cigarette +
    ///     `InsCigaretteHelper.SetConterfeit` + `ItemFeatureList.CigaretteCounterfeit()`）。
    ///   · 「土制」-50% 用自定义 `ItemFeature`：`category` 必须另起（不能塞进
    ///     `CATEGORY_GENUINE_CIGARETTE`——原版按类别取唯一特征）；价签上的「(-50%)」由
    ///     `ItemFeature.GetPublicDisplay()` 自动拼 `GetFakeValueModifier()`，所以
    ///     `SetValueModifier` 与 `SetPreExposedValueMod` 必须同时写 -50，否则显示 (0%)。
    ///   · 「简易自制」= 原版 GameItemType `MAKESHIFT`（显示名 type_makeshift），`SetGameItemType` 等价 `EnableTag`。
    ///   · 危害消费者安全 = `SecData` 的 `ENDANGERMENT`（`sec_data_crime_endangerment`，已由 loc 表核实）。
    ///   · 出售钩子 = `PlayerStore.PerformOnSoldCheck(GameItem, StoreClient)`：顾客成交与自动贩卖机
    ///     都会走它；柜台只是摆位，真正成交仍在这里。整条烟（含子包）用
    ///     `ContainerSaleDedup.ShouldSkipBody` 同款判据跳过本体，避免一包算两次。
    ///
    /// 使用方式：右键填料草 →「激活」（原版已有的行，对 fillerweed 默认禁用，这里把它打开）。
    /// 选这条路而不是往右键菜单加新行，是为了不碰 `GridPixelElement` 的固定格子重建
    /// （手册 §15/§23：加行满了是静默失败，重建又会顶掉别家 mod 的行）。
    /// </summary>
    internal static class RollCigarette
    {
        private const string FillerId = "fillerweed";
        private const string NewspaperId = "newspaper";
        private const string CigaretteTag = "CIGARETTE_TAG";
        private const string GenuineCategory = "CATEGORY_GENUINE_CIGARETTE";
        private const string CounterfeitCondition = "counterfeitCigarette";
        private const string CrudeFeatureId = "dsp_crude";
        private const string CrudeCategory = "CATEGORY_DSP_CRUDE";
        private const string MakeshiftType = "MAKESHIFT";
        private const int CrudePercent = -50;
        private const string CrimeId = "ENDANGERMENT";
        private const int CrimePerPack = 25;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkRollCigarette);

        private static bool IsFiller(GameItem item)
        {
            try { return item != null && item.identifier == FillerId; }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 打开「激活」行
        // fillerweed 是 FOOD，没有 onActivateSlotItemFunc ⇒ 原版 MayActivateSlotItem 返回 false，
        // 右键菜单里「激活」是灰的。这里只对「本特质生效 + 该物品是填料草 + 在某个容器里」放开。
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayActivateSlotItem))]
        internal static class MayActivatePatch
        {
            private static void Postfix(GameItem __instance, ref bool __result)
            {
                try
                {
                    if (__result || !Active || !IsFiller(__instance)) return;
                    if (__instance.parentInventory == null) return;
                    __result = true;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 点「激活」= 卷烟
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
        internal static class ActivatePatch
        {
            private static bool Prefix(GameItem __instance)
            {
                if (!Active || !IsFiller(__instance)) return true;   // 不是填料草：走原版
                try { return !Roll(__instance); }                    // 卷成功则跳原版（原来也没有动作）
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 卷烟：卷烟失败（走原版） " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>消耗 1 填料草 + 1 报纸，产出一包赝品烟（放回同一容器）。返回是否成功。</summary>
        private static bool Roll(GameItem filler)
        {
            try
            {
                if (filler == null) return false;
                var inv = filler.parentInventory;
                if (inv == null) return false;

                GameItem paper = null;
                if (inv.childItems != null)
                {
                    for (int i = 0; i < inv.childItems.Count; i++)
                    {
                        var it = inv.childItems[i];
                        if (it == null || ReferenceEquals(it, filler)) continue;
                        if (it.identifier != NewspaperId) continue;
                        try { if (it.IsTag("ITEM_BEHIND_LOCK_TAG")) continue; } catch { }
                        paper = it;
                        break;
                    }
                }
                if (paper == null)
                {
                    try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_roll_cigarette_no_newspaper")); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 卷烟：同一容器里没有报纸，不动作");
                    return false;
                }

                // 先把两件材料从容器里拿出来（腾出格子），再放成品；
                // 成品放不下就把材料原样放回 —— 任何情况下都不凭空吞材料。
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

                // 消耗 1 份：整叠只减一（材料刚才为腾格子被 Expel 出来了，剩下的要放回容器），
                // 最后一份才 Destroy —— 否则一叠填料草/报纸会被整叠吞掉（CharmMushroom.cs:254-263 同款）。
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

        /// <summary>
        /// 消耗 1 份材料：整叠只减一，剩下的放回容器；最后一份才销毁。
        /// （材料在上一步为腾格子被 `Expel` 出来了，所以减一之后要自己放回去。）
        /// </summary>
        private static void ConsumeOne(GameInventory inv, GameItem item)
        {
            if (item == null) return;
            try
            {
                bool detached = false;
                try { detached = item.parentInventory == null; } catch { }

                if (item.unitCount > 1)
                {
                    item.unitCount--;
                    try { item.Validate(); } catch { }
                    if (detached) { try { GraphUtils.TryAcceptAll(inv, item); } catch { } }
                }
                else
                {
                    try { item.Destroy(); } catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 卷烟：消耗材料失败 " + e.Message);
            }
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
                f.isFeatureMatch = true;                 // 公开的「土制」，与「价格已明示减半」一致
                string label = Txt.Get("dsp_roll_cigarette_crude");
                f.SetPublicDisplay(label);
                f.SetActualDisplay(label);
                f.SetValueModifier(CrudePercent);        // 真实 -50%
                f.SetPreExposedValueMod(CrudePercent);   // 价签上的 (-50%) 读的是这个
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

        /// <summary>本次卖出的赝品烟包数（含容器里的子包；整条本体按 ContainerSaleDedup 口径跳过）。</summary>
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
