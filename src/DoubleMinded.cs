using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 摇摆（-1，绿，花 1 点）—— 2026-11-21 国家特质设计稿「法国」。
    ///
    /// owner 原文（照抄）：
    ///   摇摆 Double-minded -1
    ///   在奇数日和女性交易时获得5%交易奖励，在偶数日则改为和男性。
    ///
    /// 反编译核实：
    ///   · 顾客性别 = `LocGenderHelper.GetCurrentClientGender()`（LocGender.cs:258-265）→
    ///     `GetClientGender(StoreClient)`（:249-256）→ 按 `GetSprite()` 的贴图名判 Male/Female/Neutral。
    ///   · 「5% 交易奖励」照抄本模组「千千静听」同一套：物品摆进客户区那一刻挂
    ///     `TemporaryBuying`/`TemporarySelling` 特性，`SetPreExposedValueMod(±5)` + `SetValueModifier(±5)`
    ///     双设（暴露之后才不回原价）；卖出方向 +5%、买入方向 −5%，与原版加价/让价同一机制。
    ///   · 触发三处 + 内柜台 add 钩子（同千千静听，因为「先摆货后叫顾客」「顾客在场再放货」都要兜住）：
    ///     ① `GameItem.OnAddedToClientArea`；② `PlayerStore.GetNextClient`；③ `PlayerStore.SetupWaitingClient`。
    ///   · 判定：奇数日（dayCounter%2==1）命中女性、偶数日命中男性（Neutral 都不算）。
    /// </summary>
    internal static class DoubleMinded
    {
        internal const int BonusPercent = 5;
        private const string FeatureBuy = "dspDoubleMindedBuy";
        private const string FeatureSell = "dspDoubleMindedSell";
        private const string BonusKey = "dsp_double_minded_bonus";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkDoubleMinded);

        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; } catch { return 0; } }
        }

        /// <summary>奇数日 ↔ 女性、偶数日 ↔ 男性；判不出性别时按顾客 id 稳定地“分派”一个。</summary>
        private static bool BonusMatches()
        {
            try
            {
                int day = Today;
                bool wantFemale = (day % 2 == 1);

                var g = LocGenderHelper.GetCurrentClientGender();
                if (g == LocGenderHelper.LocGender.Female) return wantFemale;
                if (g == LocGenderHelper.LocGender.Male) return !wantFemale;

                // ⚠ 2026-12-14 玩家：「摇摆的男女判定也很无效」。
                //   `GetCurrentClientGender()` 是按**贴图名**判的（LocGender.cs:249-265）；
                //   第三方 mod 的客人 / 送货员 / 剧情客贴图常常判不出 ⇒ 返回 Neutral ⇒
                //   旧代码直接 return false ⇒ 这个特质对这类客人**永远不生效**。
                //   现在 Neutral 时用顾客 identifier 的哈希当性别（同一客人在当天恒定），
                //   保证「按天轮流照顾男女」这条设计真能落到每一位客人身上。
                string id = null;
                try { id = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()?.identifier; } catch { }
                if (string.IsNullOrEmpty(id)) return false;
                bool pseudoFemale = (id.GetHashCode() & 1) == 0;
                return pseudoFemale == wantFemale;
            }
            catch { return false; }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class AddedToClientPatch
        {
            private static void Postfix(GameItem __instance) { ApplyOne(__instance, "摆上客户区"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class NextClientPatch
        {
            private static void Postfix() { RescanFront("叫下一位顾客"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SetupWaitingClient))]
        internal static class WaitingClientPatch
        {
            private static void Postfix() { RescanFront("早晨客户到场"); }
        }

        /// <summary>
        /// 2026-12-31：补上成交台（后仓）的钩子，和康复/有烟同享一致。
        /// 原版 `OnRemovedFromWeightedArea` 对自有物品会摘掉 TemporarySelling；玩家把货拿起再放回时，
        /// 以前只有内柜台 add 回调一条路，漏了就会永久少一件的加成（玩家报「摇摆只对一件商品有用」）。
        /// 现在摆上成交台就重算本件，重贴时机不再依赖别的模块。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToWeightedArea))]
        internal static class WeightedAreaPatch
        {
            private static void Postfix(GameItem __instance) { ApplyOne(__instance, "摆上成交台"); }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnRemovedFromWeightedArea))]
        internal static class WeightedAreaRemovedPatch
        {
            private static void Postfix(GameItem __instance)
            {
                try
                {
                    __instance?.RemoveItemFeatureByID(FeatureBuy);
                    __instance?.RemoveItemFeatureByID(FeatureSell);
                }
                catch { }
            }
        }

        private static GameInventory _hookedBackInv;

        /// <summary>我方回调：只创建一次，判重靠它的引用。</summary>
        private static readonly Action<GameItem, GameInventory, SlotMarker> BackSlotAddCallback =
            (it, inv, mk) => ApplyOne(it, "摆上内柜台");

        /// <summary>
        /// `onSlotAddItemEndFunc` 的委托链里是否已有我方回调（按引用比）。
        /// 反编译核实（2026-12-22）：原版从不给 `backInvinvElement.onSlotAddItemEndFunc` 赋值，
        /// 所以不存在「原版赋值式顶掉我们」；倒是 `ResetSession()` 清了 `_hookedBackInv` 之后，
        /// 同一实例再挂一次会叠第二份（双份日志）⇒ 判重必须看委托链。
        /// </summary>
        private static bool HasBackCallback(Action<GameItem, GameInventory, SlotMarker> chain)
        {
            if (chain == null) return false;
            var list = chain.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
                if (ReferenceEquals(list[i], BackSlotAddCallback)) return true;
            return false;
        }

        /// <summary>内柜台「放上去立刻挂标签」钩子（幂等：链里已有我方回调就不再叠加）。</summary>
        internal static void EnsureBackHook()
        {
            if (!Active) return;
            try
            {
                var back = EmporiumEntry.Instance?.backInvinvElement;
                if (back == null) return;
                var chain = back.onSlotAddItemEndFunc;
                bool hooked = HasBackCallback(chain);
                if (hooked && ReferenceEquals(_hookedBackInv, back)) return;   // 快速路径
                if (hooked) { _hookedBackInv = back; return; }                 // 链里已有 → 只补记实例，不再叠加
                back.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    chain, BackSlotAddCallback);
                _hookedBackInv = back;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 摇摆：挂内柜台钩子失败 " + e.Message);
            }
        }

        private static void RescanFront(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureBackHook();
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = ScanCounter(entry.frontInvinvElement, reason, "外柜台")
                      + ScanCounter(entry.backInvinvElement, reason, "内柜台");
                if (n > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 摇摆：[" + reason + "] 重算柜台 " + n + " 件（命中=" + BonusMatches() + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 摇摆：重算柜台失败 " + e.Message);
            }
        }

        private static int ScanCounter(GameInventory inv, string reason, string where)
        {
            try
            {
                if (inv == null || inv.childItems == null) return 0;
                var items = new List<GameItem>(inv.childItems);
                int n = 0;
                foreach (var it in items)
                {
                    if (it == null) continue;
                    ApplyOne(it, reason + "/" + where);
                    n++;
                }
                return n;
            }
            catch { return 0; }
        }

        /// <summary>给一件物品挂 / 摘 5% 交易奖励（幂等）。</summary>
        private static void ApplyOne(GameItem item, string reason)
        {
            if (item == null || !Active) return;

            if (!BonusMatches())
            {
                try
                {
                    item.RemoveItemFeatureByID(FeatureBuy);
                    item.RemoveItemFeatureByID(FeatureSell);
                }
                catch { }
                return;
            }

            try
            {
                var blueprint = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                if (blueprint == null) return;

                // ⚠ 2026-12-17 与千千静听同源修复（玩家报千千静听「5% 奖励有时反过来变惩罚」）：
                //   原版价格修正对买入/卖出同号累加，方向判错就会加价。照原版成瘾/不善议价惩罚的分支：
                //     买入：!自有 && (SELL || SELLNBUY) → TemporaryBuying -5%；卖出：自有 && (BUY || SELLNBUY) → TemporarySelling +5%；
                //     其余不进任何分支，不挂（有旧特征就摘）。
                bool owned;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { owned = false; }
                var intent = blueprint.clientIntent;
                bool sellBranch = owned && (intent == StoreClient.ClientIntent.BUY
                                            || intent == StoreClient.ClientIntent.SELLNBUY);
                bool buyBranch = !owned && (intent == StoreClient.ClientIntent.SELL
                                            || intent == StoreClient.ClientIntent.SELLNBUY);
                if (!sellBranch && !buyBranch)
                {
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                    }
                    catch { }
                    return;
                }
                bool buying = buyBranch;

                string id = buying ? FeatureBuy : FeatureSell;
                item.RemoveItemFeatureByID(FeatureBuy);
                item.RemoveItemFeatureByID(FeatureSell);

                var feature = new ItemFeature(buying
                    ? ItemFeature.FeatureType.TemporaryBuying
                    : ItemFeature.FeatureType.TemporarySelling);
                feature.identifier = id;
                feature.category = id;
                feature.valueStage = ItemFeature.ValueStage.Market;

                string display = Txt.Get(BonusKey).Replace("X", BonusPercent.ToString());
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;
                // ⚠ 双设（同千千静听教训）：暴露之后只读 valueModifier，只设前者会悄悄变回原价。
                feature.SetPreExposedValueMod(buying ? -BonusPercent : BonusPercent);
                feature.SetValueModifier(buying ? -BonusPercent : BonusPercent);

                item.AddItemFeature(feature);
                DiagSwitch.Log(Plugin.LogTag + " 摇摆：[" + reason + "] " + item.identifier
                          + " 带 " + BonusPercent + "% 交易奖励（" + (buying ? "买入" : "卖出") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 摇摆：加交易奖励失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把场上所有物品上的摇摆交易奖励特征摘干净（特质被摘除时用；不看 Active）。
        /// </summary>
        internal static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int scanned = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                        scanned++;
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 摇摆：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的交易奖励特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 摇摆：摘除场上交易奖励特征失败 " + e.Message);
            }
        }
    }
}
