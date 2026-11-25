using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 啤酒馆演说家（-1，绿，花 1 点）—— 2026-11-21 国家特质设计稿「德国」。
    ///
    /// owner 原文（照抄）：
    ///   啤酒馆演说家 -1
    ///   初始获得一箱红魔鬼啤酒。每卖出一瓶啤酒会获得0.1声望。
    ///
    /// 反编译核实：
    ///   · 「一箱红魔鬼啤酒」= `full_beer`（PreBuiltItemHelper.cs:36 注册、:129-137 工厂 = `beerCase` + 8×`red_beer`），
    ///     是 preBuiltItems 里现成组合，`ItemSpawner.Spawn("full_beer")` 直接拿。
    ///   · 「一瓶啤酒」= `red_beer`（FoodItemDirectory.cs:16 注册、:127-152 工厂，id=red_beer，
    ///     带 RED_IMP_BEER_TAG，类型 ALCOHOL/SUBSTANCE/BREVAGE）。玩家卖这一瓶 = `PlayerStore.SellItem(item)`
    ///     （PlayerStore.cs:2725-2766），:2759 原版已经给买家派系发过一笔声望；本特质在此**额外** +0.1。
    ///   · 声望落点：买家所属派系（`currentClientInstance.GetClientBlueprint().clientFaction`）——
    ///     设计稿只写「声望」没写派系，先按「卖给谁就给谁的派系」落，要改成一个固定派系只需换一行。
    ///     加的是实例 `ModReputationRaw(double)`（StoreReputation.cs:460-464 = amount += modValue; CheckReputation()），
    ///     不走倍率（大嘴巴 ×0.5 / 马屁精 ×1.25 / 难度倍率那套），因为稿子写的是固定 0.1。
    /// </summary>
    internal static class BeerHallOrator
    {
        /// <summary>`ItemSpawner.Spawn` 用的**预制 id**（`PreBuiltItemHelper.cs:36`）——注意它不是物品 id！</summary>
        internal const string BeerCaseId = "full_beer";

        /// <summary>
        /// 整箱**真正的** item identifier。
        ///
        /// ⚠ 坑（2026-11-24 修整箱不加声望时踩到）：`ItemSpawner.Spawn("full_beer")`
        /// （ItemSpawner.cs:3-10）只是查 `preBuiltItems` 表调工厂，工厂 `FullBeer()`
        /// （PreBuiltItemHelper.cs:129-137）返回的是 `DirectoryMaster.Item("beerCase")`
        /// （`ContainerItemDirectory.cs:28` 注册）—— **成品 identifier 是 `beerCase`，不是 `full_beer`**。
        /// 所以「发一箱」用 `BeerCaseId`，「认一箱」必须用这个。
        /// </summary>
        internal const string BeerCaseItemId = "beerCase";

        internal const string BeerBottleId = "red_beer";
        internal const double RepPerBeer = 0.1;

        /// <summary>「开局那箱啤酒已经**真**放下了」——只有 `parentInventory != null` 才置 1（技能 §60）。</summary>
        internal const string CaseGivenKey = "dsp_beer_orator_case_given_v1";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBeerHallOrator);

        /// <summary>
        /// 开局送一箱红魔鬼啤酒。
        ///
        /// ⚠ 2026-11-24 玩家反馈「主仓库没空间不会出现在买卖区，而是直接不给」：
        ///   旧实现只 `ModHelper.MoveItemToInventory(item)`（**void**，塞不进去只是不落地）就完事，
        ///   结果是「物品造出来了但没有宿主」——界面上看不见，而且**没有任何重试**。
        ///
        /// 现在按项目统一口径（和 `Tokyo3.GrantSign()` / `NewspaperStand` 同一套）：
        ///   · 每一级都用「有没有真宿主（`parentInventory`）」判定 —— 不看 `TryAcceptAll` 的返回值
        ///     （它返回的是**没塞进去的件数**，`GraphUtils.cs:166-204`），这样不会误判成功；
        ///   · 三级兜底：① 主物品栏（`ModHelper.MoveItemToInventory`，原版官方入口）
        ///               ② 商店自己的容器（`GraphUtils.EmporiumTryAdd`）
        ///               ③ 柜台（`PlayerStore.TryAddDirectSellingItemToTable`，即玩家说的「买卖区」）；
        ///   · 三级都放不下 → 销毁孤儿（否则 `GetAllItems` 会扫到空气物品）并留警告，等换天重试；
        ///   · 只有**真放下**了才置 `CaseGivenKey`，保证不会重复发。
        /// </summary>
        internal static void GrantAtStart()
        {
            if (!Active) return;
            try
            {
                if (ModData.GetInt(CaseGivenKey, 0) == 1) return;

                var item = ItemSpawner.Spawn(BeerCaseId);
                if (item == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：造不出一箱红魔鬼啤酒（" + BeerCaseId + "）");
                    return;
                }

                string where = null;

                // ① 主物品栏（原版官方入口）
                try { ModHelper.MoveItemToInventory(item); } catch { }
                if (item.parentInventory != null) where = "物品栏";

                // ② 商店自己的容器
                if (where == null)
                {
                    try { GraphUtils.EmporiumTryAdd(item); } catch { }
                    if (item.parentInventory != null) where = "商店容器";
                }

                // ③ 柜台（= 玩家说的「买卖区」）
                if (where == null)
                {
                    try
                    {
                        var store = PlayerStore.Instance;
                        if (store != null) store.TryAddDirectSellingItemToTable(item, isOwend: true);
                    }
                    catch { }
                    if (item.parentInventory != null) where = "柜台";
                }

                if (where == null)
                {
                    // 别留孤儿：造出来没宿主等于空气，还会被 GetAllItems 扫到
                    try { item.Destroy(); } catch { }
                    Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：开局那箱红魔鬼啤酒三级兜底都没放下"
                                     + "（物品栏/商店容器/柜台），已销毁，下一次换天重试");
                    return;
                }

                ModData.SetInt(CaseGivenKey, 1);
                Debug.Log(Plugin.LogTag + " 啤酒馆演说家：开局发了一箱红魔鬼啤酒（" + BeerCaseId + "，已放入 " + where + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：发啤酒失败 " + e.Message);
            }
        }

        /// <summary>开局那次没放下（主仓库满 / 物品栏还没就绪）→ 换天再试一次；`CaseGivenKey` 保证只成功一次。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                GrantAtStart();
            }
        }

        /// <summary>每卖出一瓶红魔鬼啤酒，给买家派系额外 +0.1 声望。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]
        internal static class BeerSoldPatch
        {
            private static void Postfix(GameItem item)
            {
                if (!Active || item == null) return;
                try
                {
                    int bottles = CountBeers(item);
                    if (bottles <= 0) return;

                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    var bp = store.currentClientInstance != null ? store.currentClientInstance.GetClientBlueprint() : null;
                    string faction = bp != null ? bp.clientFaction : null;
                    if (string.IsNullOrEmpty(faction)) return;

                    double gain = RepPerBeer * bottles;
                    var list = store.storeReputations;
                    if (list == null) return;
                    foreach (var rep in list)
                    {
                        if (rep != null && string.Equals(rep.factionId, faction, StringComparison.Ordinal))
                        {
                            rep.ModReputationRaw(gain);
                            Debug.Log(Plugin.LogTag + " 啤酒馆演说家：卖出 " + bottles + " 瓶红魔鬼啤酒，"
                                      + faction + " +" + gain);
                            return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：卖酒加声望失败 " + e.Message);
                }
            }

            /// <summary>
            /// 数这一件里有多少瓶红魔鬼啤酒。
            ///
            /// ⚠ 2026-11-24 玩家反馈「啤酒馆演说家的特惠啤酒需要分开来卖才会加 0.1 声望，一箱不能直接卖」：
            ///   旧实现只认 `item.identifier == "red_beer"`（散瓶），而**整箱**的 identifier 是
            ///   `beerCase`（`PreBuiltItemHelper.cs:129-137 FullBeer()` 里 `DirectoryMaster.Item("beerCase")`
            ///   加 8×`red_beer` 子物品；注意**不是**预制 id `full_beer`，见 `BeerCaseItemId` 的注），
            ///   所以整箱卖出去时一瓶的声望都不加。
            ///   这里按**实际的子物品**数（`GameItem.FindAllChildItems()` → `GameItem.cs:1523` /
            ///   `GraphUtils.FindAllChildrenType`，逐个子物品比 id），这样原版改箱内瓶数也不用改代码。
            /// </summary>
            private static int CountBeers(GameItem item)
            {
                if (string.Equals(item.identifier, BeerBottleId, StringComparison.Ordinal)) return 1;
                if (!string.Equals(item.identifier, BeerCaseItemId, StringComparison.Ordinal)) return 0;

                int n = 0;
                try
                {
                    var kids = item.FindAllChildItems();
                    if (kids != null)
                    {
                        for (int i = 0; i < kids.Count; i++)
                        {
                            var kid = kids[i];
                            if (kid != null && string.Equals(kid.identifier, BeerBottleId, StringComparison.Ordinal)) n++;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：数箱子里的啤酒失败 " + e.Message);
                }
 // 2026-11-25: selling a case can already have emptied its children, so count 0
 // happens for a full case. Vanilla FullBeer always holds 8 bottles - fall back.
 if (n == 0)
 {
 Debug.Log(Plugin.LogTag + " 啤酒馆演说家：箱子里数不到散瓶，按 8 瓶兜底 ");
 return 8;
 }
                return n;
 }
        }
    }
}