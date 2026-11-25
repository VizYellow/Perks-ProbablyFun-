using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 贼不走空（-1，绿）：离开一个地点时至少有一个空口袋，就能拿 15 信用点。
    ///
    /// 实现口径（0.9.477 定稿，全部反编译核实过）：
    ///   · 「这一趟有没有收获」只看**玩家身上**的容器里东西有没有变多：
    ///       左/右口袋 `afterhourPocketSlotInvLeft` / `afterhourPocketSlotInvRight`
    ///       背包 `afterhourPocketSlotInvBackpack`（整只背包会被塞进这一格）
    ///       拾荒无人机额外口袋 #3/#4（本模组自己的）
    ///     ⚠ **不再数地上那格 `EmporiumEntry.afterhourInventory`**（0.9.477 修）：
    ///       `ScavHelper.ScavengeDumpingGrounds()` 是把拾荒产物直接吐到地上那格的，
    ///       而回店时 `TransferAfterhourToInv` 对地上物品只做 `Expel`（丢回地点），
    ///       根本不会带回家。把它算进总数 → 只要拾荒过一次，`after > before` 恒成立，
    ///       「空手而归」永远判成「满载而归」，15 信用点一次都发不出来。
    ///   · **基准必须记在「到达地点之后」**（`OnAfterhourArriveLate`），不能记在离店时：
    ///     `Travel()` 的黑屏回调里 `OnLeaveStore()` 先跑、`TransferBackpackToInv()` 后跑，
    ///     离店那次数的数比真正开始搜刮时少一整个背包 → 一到店里就「凭空多几件」→ 空手也发钱。
    ///   · **变多 = 有收获 = 不算空手，不发**（0.9.475 只看口袋空不空，把战利品塞背包的玩家也发了钱，
    ///     就是「没空手也拿到信用点」那次反馈）。口袋校验保留做兜底。
    /// </summary>
    internal static class NeverEmptyHanded
    {
        private const int Reward = 15;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNeverEmptyHanded);

        /// <summary>本次夜间外出的物品件数基准（到达地点时记）；-1 = 没有正在进行的行程。</summary>
        private static int _snapshot = -1;

        // ---------------------------------------------------------------- 事件

        /// <summary>
        /// 是否真的触发过一次**真实出行**（到了某个夜间地点）。
        ///
        /// ⚠ 2026-11-14 修「离开店铺也能得钱（偷自家钱）」：
        /// 以前 `_traveled` 挂在 `MapUIManager.Travel` 的 Postfix 上，而当前版本（1.0.0.14）的
        /// `Travel(AfterhourLocation location)` 第一行是
        ///   `if (location == null || inTransit || !location.IsAvailable()) return;`
        /// —— 也就是「传了空地点 / 还没选地点 / 地点不可用」都会**直接 return**。
        /// 但 Harmony 的 Postfix 在原方法提前 return 时照样执行，于是我们照旧把 `_traveled` 置成 true：
        /// 玩家只是打开地图 / 出门又回来，没去任何地方，回店时也满足「空口袋」→ 白拿 15。
        ///
        /// 现在改成：**以「真的到达了夜间地点」为准** —— `OnAfterhourArriveLate`（也就是
        /// `MapUIManager.Travel` 黑屏回调里、过了上面那几道 guard 之后才 `FireOnAfterhourArriveLate`）
        /// 才置位 `_traveled`。空地点 / 不可用地点的提前 return 不再被误算成「出过门」。
        /// </summary>
        private static bool _traveled;

        internal static void OnLeftStore()
        {
            if (!Active) return;
            try
            {
                // ⚠ 这里**只记快照**，绝不能复位 _traveled。
                // 反编译核实：`EmporiumEntry.OnLeaveStore()` 一晚会触发两次 ——
                //   ① 打开地图那一刻（`MapUIManager.OpenUI()`:104，此时还没选目的地）；
                //   ② 真正出发那一刻（`MapUIManager.Travel()` 里的黑屏回调 → `OnGoingOutside()`:268，
                //      而此时 `Travel()` 的 Postfix 已经跑过了 = `_traveled` 刚置成 true）。
                // 旧代码在这里复位 _traveled，等于把 ② 刚置位的「已出发」立刻抹掉，
                // 所以奖励永远发不出去（0.9.474 也是这样错的）。复位只放在结算完成处。
                _snapshot = CountTripItems();
                Debug.Log(Plugin.LogTag + " 贼不走空：出门快照 " + _snapshot + " 件（出门前已有）");
            }
            catch (Exception e)
            {
                _snapshot = -1;
                Debug.LogWarning(Plugin.LogTag + " 贼不走空：出门快照失败 " + e.Message);
            }
        }

        /// <summary>
        /// 到达夜间地点时**重新**记一次基准。
        ///
        /// 为什么不能只用「离店」那次快照：`MapUIManager.Travel()` 的黑屏回调里，
        /// `EmporiumEntry.OnLeaveStore()`（:268）先跑，`TransferBackpackToInv()`（:274）后跑 ——
        /// 后者会把玩家身上那只背包整个塞进 `afterhourPocketSlotInvBackpack`。
        /// 所以在离店那一刻数的件数比真正开始搜刮时少一整个背包，
        /// 一到店里就会「凭空多出好几件」，把空手也算成有收获。
        /// `ModHook.OnAfterhourArriveLate`（`MapUIManager.cs:202`）是这一串流程跑完后的钩子，
        /// 此时背包已经就位、玩家还没开始拿东西 —— 才是干净的基准。
        /// </summary>
        internal static void OnArrivedAtLocation(string locationId)
        {
            if (!Active) return;
            try
            {
                _traveled = true;   // 真的到达了一个夜间地点 = 这趟算「出过门」
                _snapshot = CountTripItems();
                Debug.Log(Plugin.LogTag + " 贼不走空：到达 " + locationId + "，基准 " + _snapshot + " 件");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 贼不走空：到达基准失败 " + e.Message);
            }
        }

        internal static void OnReturnedStore()
        {
            if (!Active) return;
            try
            {
                int before = _snapshot;
                _snapshot = -1;
 if (before < 0)
 {
 // 2026-11-25 玩家复报「无论口袋状况如何都拿不到 15」：多半是到达钩子没记到基准（读档 / 钩子没触发）。
 // 退化成只看「有没有空口袋」，至少让特质还能工作，并在日志写清走的是退化路径。
 _traveled = false;
 int p0 = PocketCount();
 int u0 = UsedPocketCount();
 if (p0 > 0 && u0 < p0)
 {
 var st0 = PlayerStore.Instance;
 if (st0 != null)
 {
 st0.ModCash(Reward);
 try { st0.AddNightLog(Txt.Get("dsp_never_empty_log"), "8f8a6a"); } catch { }
 StoreUIManager.Instance?.Notify(Txt.Get("dsp_never_empty_notify"));
 Debug.Log(Plugin.LogTag + " 贼不走空：没有基准（钩子没记到），按空口袋发 +" + Reward + "（空 " + (p0 - u0) + "/" + p0 + "）");
 }
 }
 else
 {
 Debug.Log(Plugin.LogTag + " 贼不走空：没有基准且兜里全满（" + u0 + "/" + p0 + "），不发");
 }
 return;
 }
                // NO_LEFT_TO_LOCATION_GATE
                // 只要这一趟真的在地图上出发过就够了。**不能再要求「离店那一刻 Current != null」**：
                // `MapUIManager.Current` 只在 Travel() 里赋值，而离店事件发生在开地图选目的地之前，
                // 那一刻它必然是 null —— 旧写法因此永远判成「没去任何地点」，玩家看到的就是完全不生效。
                if (!_traveled)
                {
                    _traveled = false;
                    Debug.Log(Plugin.LogTag + " 贼不走空：这一趟没有出发到任何地点（只是出门就回来），不发奖励");
                    return;
                }
                _traveled = false;

                // 反馈（0.9.475 之后）：「没空手也会拿到信用点」。
                // 原因：0.9.475 只看**口袋**空不空。玩家把战利品塞进背包（那格能装一整只背包），
                // 两只口袋从头到尾没动过 → 口袋是空的 → 照发 15，可人家明明满载而归。
                // 改成以「这一趟有没有多出东西」为准：到达地点时记一次总数（`OnArrivedAtLocation`），
                // 回店再数一次，**变多 = 有收获 = 不算空手，不发**。口袋校验保留做兜底。
                int after = CountTripItems();
                if (after > before)
                {
                    Debug.Log(Plugin.LogTag + " 贼不走空：这一趟带回来 " + (after - before)
                              + " 件（出门 " + before + " → 回来 " + after + "），不算空手，不发奖励");
                    return;
                }

                // 兜底：真的一件没多，那至少得有一个空口袋才算「没装满」（拾荒无人机有 4 个口袋）。
                int pockets = PocketCount();
                int used = UsedPocketCount();
                if (pockets <= 0 || used >= pockets)
                {
                    Debug.Log(Plugin.LogTag + " 贼不走空：兜里全满（" + used + "/" + pockets + "），不触发");
                    return;
                }

                var store = PlayerStore.Instance;
                if (store == null) return;
                store.ModCash(Reward);
                try { store.AddNightLog(Txt.Get("dsp_never_empty_log"), "8f8a6a"); } catch { }
                StoreUIManager.Instance?.Notify(Txt.Get("dsp_never_empty_notify"));
                Debug.Log(Plugin.LogTag + " 贼不走空：空手而归（" + before + " → " + after
                          + " 件，空口袋 " + (pockets - used) + "/" + pockets + "），+" + Reward + " 信用点");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 贼不走空：结算失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 口袋

        /// <summary>当前有几个夜间口袋（基础 2 个；选了拾荒无人机再多 2 个，#3/#4）。</summary>
        private static int PocketCount()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return 0;
            int n = 0;
            if (entry.afterhourPocketSlotInvLeft != null) n++;
            if (entry.afterhourPocketSlotInvRight != null) n++;
            // ⚠ 2026-11-24 玩家「亚大伯斯」：「只要拾荒过一次，无论离开时口袋状况如何，都无法获得 15 信用点」。
            //   原版夜间面板一共 4 格：口袋1 / **背包** / 口袋2（外加拾荒无人机的 #3/#4）。
            //   旧代码的「口袋数」只数口袋、**不数背包格**，而玩家出门几乎总会带一只背包放在那一格 ——
            //   于是 used（口袋被占）经常等于 pockets（口袋数），永远判「兜里全满」→ 一次都发不出来。
            //   背包格本来就是「一格」，按原版面板口径一起数进来。
            if (entry.afterhourPocketSlotInvBackpack != null) n++;
            if (ScavDronePockets.Active)
            {
                if (ScavDronePockets.ExtraPocket3 != null) n++;
                if (ScavDronePockets.ExtraPocket4 != null) n++;
            }
            return n;
        }

        /// <summary>已经被占用的口袋数。</summary>
        private static int UsedPocketCount()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return 0;
            int n = 0;
            if (Filled(entry.afterhourPocketSlotInvLeft)) n++;
            if (Filled(entry.afterhourPocketSlotInvRight)) n++;
            if (Filled(entry.afterhourPocketSlotInvBackpack)) n++;   // 背包格也算一格（见 PocketCount 的注释）
            if (ScavDronePockets.Active)
            {
                if (Filled(ScavDronePockets.ExtraPocket3)) n++;
                if (Filled(ScavDronePockets.ExtraPocket4)) n++;
            }
            return n;
        }

        private static bool Filled(GameSlotInventory slot)
        {
            try { return slot != null && slot.childItem != null; }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 计数

        private static int CountTripItems()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return 0;

            int n = 0;
            // ⚠ 2026-11-24 玩家「亚大伯斯」：「只要拾荒过一次，无论离开时口袋状况如何，都无法获得 15 信用点」。
            //   根因：这里原来还数了 `entry.afterhourInventory`（地点的地面容器）。
            //   `ScavHelper.ScavengeDumpingGrounds()` 把拾荒产物吐到那格里（发生在到达基准之后），
            //   而回店 `EmporiumEntry.TransferAfterhourToInv` 对地上物品只 `Expel`（丢回地点）、
            //   不带回家 —— 于是 `after > before` 每趟都成立 → 永远判「有收获」→ 奖励永远不发。
            //   现在只数**玩家身上**的容器（口袋/背包/无人机口袋），地面那格不计。
            n += CountIn(entry.afterhourPocketSlotInvLeft);    // 左手口袋
            n += CountIn(entry.afterhourPocketSlotInvRight);   // 右手口袋
            n += CountIn(entry.afterhourPocketSlotInvBackpack);// 背包（玩家自带的整只背包也算「手里有货」）
            if (ScavDronePockets.Active)
            {
                n += CountIn(ScavDronePockets.ExtraPocket3);
                n += CountIn(ScavDronePockets.ExtraPocket4);
            }
            return n;
        }

        private static int CountIn(GraphNodeStorage storage)
        {
            if (storage == null) return 0;
            try
            {
                var items = GraphUtils.FindAllChildrenType<GameItem>(storage);
                return items?.Count ?? 0;
            }
            catch { return 0; }
        }
    }
}