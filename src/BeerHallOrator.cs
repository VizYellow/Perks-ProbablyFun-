using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 啤酒馆演说家（-1，绿，花 1 点）—— 2026-11-21 国家特质设计稿「德国」。
    ///
    /// owner 2026-12-25 原文：
    ///   酒馆演说家 -1
    ///   初始获得一箱红魔鬼啤酒。
    ///   每卖出一瓶酒会获得0.2声望。
    ///   （「每卖出一瓶酒」的酒，指的是 **酒精 tag** 的物品 —— 不再只认红魔鬼啤酒。）
    ///
    /// 反编译核实：
    ///   · 「一箱红魔鬼啤酒」= `full_beer`（PreBuiltItemHelper.cs:36 注册、:129-137 工厂 = `beerCase` + 8×`red_beer`），
    ///     是 preBuiltItems 里现成组合，`ItemSpawner.Spawn("full_beer")` 直接拿。
    ///   · 「酒」= `GameItem.IsTag("ALCOHOL")`（FoodItemDirectory 的 `SetGameItemType("ALCOHOL")` → EnableTag("ALCOHOL")），
    ///     red_beer / 其他酒 / 酒箱里的酒 都算；按**自身 + 所有后代**逐件数。
    ///     玩家卖这一件 = `PlayerStore.SellItem(item)`（PlayerStore.cs:2725-2766），:2759 原版已给买家派系发过声望；
    ///     本特质在 `StoreReputation.OnItemTraded` 的 Prefix 里**额外** +0.2 / 件（走实例 `ModReputation(gain)`，会吃原版倍率
    ///     与万众一心的摊派）。
    ///   · 声望落点：买家所属派系（`factionId` / `storeClient.clientFaction`）。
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

        // 2026-12-25 owner：从「每瓶红魔鬼啤酒 0.1」改成「每卖出一件带 ALCOHOL 标签的酒 0.2」。
        // 不再按 item identifier 认酒，而是按游戏自己的物品类型标签 `ALCOHOL`
        // （FoodItemDirectory 里 red_beer 等 SetGameItemType("ALCOHOL") → GameItem.IsTag("ALCOHOL")）。
        internal const double RepPerAlcoholItem = 0.2;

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
                    DiagSwitch.Warn(Plugin.LogTag + " 啤酒馆演说家：造不出一箱红魔鬼啤酒（" + BeerCaseId + "）");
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
                    DiagSwitch.Warn(Plugin.LogTag + " 啤酒馆演说家：开局那箱红魔鬼啤酒三级兜底都没放下"
                                     + "（物品栏/商店容器/柜台），已销毁，下一次换天重试");
                    return;
                }

                ModData.SetInt(CaseGivenKey, 1);
                DiagSwitch.Log(Plugin.LogTag + " 啤酒馆演说家：开局发了一箱红魔鬼啤酒（" + BeerCaseId + "，已放入 " + where + "）");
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

        /// <summary>每卖出一件带 ALCOHOL 标签的酒，给买家派系额外 +0.2 声望。</summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        [HarmonyPriority(Priority.Low)]
        internal static class BeerSoldPatch
        {
            /// <summary>
            /// 挂在 `StoreReputation.OnItemTraded` 的 **Prefix**（原来是 `SellItem` 的 Postfix）——
            /// 为了让「声望飘字 Reputation Pop」（工坊 3829053332）这类显示模组能看见我们这一笔。
            ///
            /// 那类模组是 **Prefix 快照 + Postfix 取差值**（它 DLL 里就是 `Prefix`/`Postfix`/`Delta`/
            /// `GetReputation` 这些字符串），而原来我们是在 `SellItem` 的 Postfix 里加声望
            /// —— 那时它已经算完差值、字也弹过了，永远看不到。
            /// 现在挪到 `OnItemTraded` 的 Prefix 里加，并用 `Priority.Low` 让它的快照 Prefix **先**跑：
            /// 于是它的「后 - 前」差值会把我们这一笔和原版 `value/400` 那一笔算进同一个数 → 飘字里就有。
            /// 附带好处：`factionId` / `gameItem` 都是原版直接传进来的，不再依赖 `currentClientInstance`
            /// （举报改造体的路径会把当前客户清空）。
            /// </summary>
            private static void Prefix(string factionId, StoreClient storeClient, bool isPlayerSold, GameItem gameItem)
            {
                if (!Active || !isPlayerSold || gameItem == null) return;
                try
                {
                    int alcoholItems = CountAlcoholItemsForSale(gameItem);
                    if (alcoholItems <= 0) return;

                    string faction = factionId;
                    if (string.IsNullOrEmpty(faction) && storeClient != null) faction = storeClient.clientFaction;
                    if (string.IsNullOrEmpty(faction)) return;

                    var store = PlayerStore.Instance;
                    var list = store != null ? store.storeReputations : null;
                    if (list == null) return;

                    double gain = RepPerAlcoholItem * alcoholItems;
                    foreach (var rep in list)
                    {
                        if (rep != null && string.Equals(rep.factionId, faction, StringComparison.Ordinal))
                        {
                            // 2026-12-11 P1（玩家报「啤酒馆的额外声望不会被万众一心平均掉」）：
                            //   以前这里走 `ModReputationRaw`，而「万众一心」的摊派挂在**实例**
                            //   `StoreReputation.ModReputation(double)`（OneForTenThousand.cs:85）上，
                            //   Raw 完全不经过它 ⇒ 这份声望永远只加给单个派系。
                            //   改走 `ModReputation(gain)`：原版倍率照常（游戏内所有声望增长都走这一条），
                            //   再由此触发万众一心的摊派（它给其余派系补差额时用 Raw，不会重复算倍率）。
                            rep.ModReputation(gain);
                            DiagSwitch.Log(Plugin.LogTag + " 啤酒馆演说家：卖出 " + alcoholItems + " 件「酒精」标签物品（含箱内），"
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
            /// owner 2026-12-25：「每卖出一瓶酒」的「酒」= 带 `ALCOHOL` 标签的物品（不只是红魔鬼啤酒）。
            /// 这里数的是**这件物品自身 + 它容器里的所有后代**（`GameItem.FindAllChildItems()` 是递归 BFS，
            /// 不含自身），每件带 `ALCOHOL` 标签的算 1；所以整箱卖也按箱内实际件数给。
            /// </summary>
            private static int CountAlcoholTagged(GameItem item)
            {
                int n = 0;
                try
                {
                    if (item != null && item.IsTag("ALCOHOL")) n++;
                    var kids = item != null ? item.FindAllChildItems() : null;
                    if (kids != null)
                    {
                        for (int i = 0; i < kids.Count; i++)
                        {
                            var kid = kids[i];
                            if (kid != null && kid.IsTag("ALCOHOL")) n++;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 啤酒馆演说家：数酒精标签物品失败 " + e.Message);
                }
                return n;
            }

            /// <summary>
            /// 把 identifier 的 `#N` 唯一化后缀剥掉再比对（只用于 beerCase 的兜底判断）。
            ///
            /// ⚠ 这游戏的物品 identifier 在克隆 / 读档 / 复合物品实例化之后会带上 `#序号`（如 `beerCase#12`）。
            /// </summary>
            private static string BaseId(string id)
            {
                if (string.IsNullOrEmpty(id)) return id;
                int cut = id.IndexOf('#');
                return cut > 0 ? id.Substring(0, cut) : id;
            }
            private static readonly ConditionalWeakTable<GameItem, CaseCount> _caseCount
                = new ConditionalWeakTable<GameItem, CaseCount>();

            private sealed class CaseCount { public int Count = -1; }

            /// <summary>
            /// 在箱子**还没被拆/清空**时数出「带 ALCOHOL 标签的件数」并缓存（按物品实例）。
            /// 2026-12-09 修：卖出去时箱内子物品往往已被拆光，现场数永远是 0 ⇒ 快照才准。
            /// 2026-12-25：从只数红魔鬼啤酒改为数 ALCOHOL 标签（任意酒类/任意容器）。
            /// </summary>
            internal static void SnapshotCase(GameItem item)
            {
                try
                {
                    if (item == null) return;
                    int n = CountAlcoholTagged(item);
                    if (n <= 0) return;                       // 这一刻就数不到，不覆盖已有快照
                    var box = _caseCount.GetOrCreateValue(item);
                    box.Count = n;
                    DiagSwitch.Log(Plugin.LogTag + " 啤酒馆演说家：快照 " + n + " 件酒精标签物品（" + BaseId(item.identifier) + "）");
                }
                catch { }
            }

            /// <summary>箱子里的瓶子被取出/放回 → 快照作废，下次重新数。</summary>
            internal static void InvalidateCase(GameItem item)
            {
                try
                {
                    if (item == null) return;
                    if (_caseCount.TryGetValue(item, out var box)) box.Count = -1;
                }
                catch { }
            }

            private static int CountAlcoholItemsForSale(GameItem item)
            {
                if (item == null) return 0;

                // 先读快照（进客户区那一刻记下的真实件数），再退到现场数。
                try
                {
                    if (_caseCount.TryGetValue(item, out var snap) && snap.Count >= 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 啤酒馆演说家：用快照 " + snap.Count + " 件酒精标签物品");
                        return snap.Count;
                    }
                }
                catch { }

                int n = CountAlcoholTagged(item);
                if (n > 0)
                {
                    try { _caseCount.GetOrCreateValue(item).Count = n; } catch { }
                    return n;
                }

                // 兜底：一箱红魔鬼啤酒（beerCase）卖的时候子物品可能已经被拆光，按原版 8 瓶算。
                if (string.Equals(BaseId(item.identifier), BeerCaseItemId, StringComparison.Ordinal))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 啤酒馆演说家：箱子里数不到酒精标签物品，按 8 件兜底");
                    return 8;
                }
                return 0;
            }

            /// <summary>进客户区时快照酒精标签件数（最关键的一个点：那时箱子还是满的）。</summary>
            [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
            internal static class SnapshotCaseOnClientAreaPatch
            {
                private static void Postfix(GameItem __instance) { SnapshotCase(__instance); }
            }
        }
    }
}
