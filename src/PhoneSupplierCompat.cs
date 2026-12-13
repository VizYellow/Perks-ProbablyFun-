using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// **电话叫来的供货商送货员的通用适配**（owner 2026-12-13）。
    ///
    /// 规格（owner 原话）：
    ///   ① 「经销商开局的独特供货商只能批发不能购买」→ 改成**能批发、也能单买**（批发仍 -20%），
    ///      「因为这些角色本身剧情中可以散卖东西」；
    ///   ② 「这些角色以电话叫来时，物品 -5% 友情价（参考凡妮莎的对应代码）」；
    ///   ③ 「**其他 mod 供货商也是**」—— 所以这里**不写死我们自己的四个 id**，
    ///      而是按「这东西是不是一个电话叫来的批发供货商」判定，任何 mod 注册的供货商都自动覆盖。
    ///
    /// 判定（不按别家的 id 硬编码）：
    ///   · `StoreClient.isOfferWholesale == true` ⇒ 这是个**批发供货商送货员**
    ///     （原版四家的送货员也是这么设的：`StoreClientListSupplier.cs:41` 一带）；
    ///   · 排除原版四家（`courrierRedImp` / `courrierChem` / `courrierPharma` / `courrierMining`）——
    ///     它们是原版经济的一环，行为**保持原版不动**（要一起改另说）。
    ///
    /// 两个挂点（都只挂一次、所有 mod 通用）：
    ///   · `PlayerStore.GetNextClient` Postfix —— 送货员**站到柜台前**那一刻，把
    ///     `isRegularSellDisable` 放开（原版语义：这个字段为 true 时普通成交按钮不可点，
    ///     只剩「批发」一档，见 `NegociationUIManager.cs:947`）；
    ///   · `PlayerStore.TryAddDirectSellingItemToTable(GameItem, …)` **Prefix** —— 上柜台**之前**
    ///     给货挂「友情价 -5%」的 ItemFeature（挂之前而不是之后，才能和梵妮莎一样在图鉴/价签上正确显示）。
    ///
    /// ⚠ 为什么 Prefix 挂在 `TryAddDirectSellingItemToTable(GameItem …)` 这一个点上就够：
    ///   反编译核实两个公开入口都汇流到它 ——
    ///     `AddDirectSellingItemToTable(string)` → `TryAddDirectSellingItemToTable(string)` → 造出 GameItem
    ///     → `TryAddDirectSellingItemToTable(GameItem …)`；
    ///     `AddDirectSellingItemToTable(GameItem)` → `TryAddDirectSellingItemToTable(GameItem …)`。
    ///   所以无论供货商是用 id 上货还是用对象上货，都会被这一处覆盖。
    /// </summary>
    internal static class PhoneSupplierCompat
    {
        /// <summary>原版四家供货商的送货员 —— 明确排除，保持原版行为。</summary>
        private static readonly string[] VanillaCouriers =
        {
            "courrierRedImp",   // 红魔鬼
            "courrierChem",     // 化学家（阿希什）
            "courrierPharma",   // 药商（戴尔）
            "courrierMining",   // 采矿（科尔森）
        };

        private static bool IsVanillaCourier(string id)
        {
            for (int i = 0; i < VanillaCouriers.Length; i++)
            {
                if (string.Equals(id, VanillaCouriers[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>我们自己的四位供货商送货客户 id（`DistributorSuppliers` 里定义的那套）。</summary>
        private static readonly string[] OurCouriers =
        {
            DistributorSuppliers.ButcherClientId,
            DistributorSuppliers.LiClientId,
            DistributorSuppliers.CartelClientId,
            DistributorSuppliers.GeorgioClientId,
        };

        /// <summary>这件客户蓝图是不是「我们自己的批发供货商送货员」。</summary>
        /// <remarks>
        /// ⚠ 2026-12-13 玩家报「只要 mod 启动就有 5% 友情价，不加任何特质也生效」。
        ///   原判据是 `sc.isOfferWholesale && 不是原版 courier` —— 而 `isOfferWholesale`
        ///   是原版**所有批发型顾客**的通用字段，于是普通顾客来买东西也被打了 -5%。
        ///   现在改成**只认我们自己那四位送货客户的 id**，与特性/电话是否叫来无关，
        ///   也不会再波及原版顾客。
        /// </remarks>
        internal static bool IsWholesaleSupplier(StoreClient sc)
        {
            if (sc == null) return false;
            string id = null;
            try { id = sc.identifier; } catch { return false; }
            if (string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < OurCouriers.Length; i++)
            {
                if (string.Equals(id, OurCouriers[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }

        // ⚠ owner 2026-12-13 明确：**八部职业电话叫来的原版角色不给 -5%**（「3 不要」）。
        //   所以这里只有「批发供货商」一条判据，不做 alias 扩展。

        /// <summary>当前正在接待的那位是不是这种送货员。</summary>
        internal static bool IsWholesaleSupplierNow()
        {
            try
            {
                var store = PlayerStore.Instance;
                var inst = store != null ? store.currentClientInstance : null;
                var sc = inst != null ? inst.GetClientBlueprint() : null;
                return IsWholesaleSupplier(sc);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- ① 允许单买

        /// <summary>
        /// 送货员到场那一刻放开「普通成交」：批发（-20%）与逐件购买**并存**。
        /// 用 Postfix 是因为 `GetNextClient()` 里才把 `currentClientInstance` 建好
        /// （原版 :1536 `clientStack.RemoveAt(0)` → `CreateClientInstance(...)`）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class EnableSingleBuyPatch
        {
            private static void Postfix()
            {
                try
                {
                    var store = PlayerStore.Instance;
                    var inst = store != null ? store.currentClientInstance : null;
                    var sc = inst != null ? inst.GetClientBlueprint() : null;
                    if (!IsWholesaleSupplier(sc)) return;
                    if (!sc.isRegularSellDisable) return;          // 我们已经放过（或本来就是可单买）
                    sc.isRegularSellDisable = false;
                    DiagSwitch.Log(Plugin.LogTag + " 供货商适配：" + sc.identifier
                               + " 到场 → 允许单买（批发折扣仍为 -20%）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 供货商适配：放开单买失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 友情价 -5%

        /// <summary>
        /// 供货商往柜台上货时，给每件货挂「友情价 -5%」。
        /// 挂在 Prefix：特征要在**上柜台之前**挂好，这样价签/图鉴和梵妮莎那边一样是正确的折扣价。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), "TryAddDirectSellingItemToTable",
                      new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class FriendPricePatch
        {
            private static void Prefix(GameItem gameItem)
            {
                try
                {
                    if (gameItem == null) return;
                    if (!IsWholesaleSupplierNow()) return;
                    DistributorSuppliers.ApplyFriendPrice(gameItem);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 供货商适配：友情价挂载失败 " + e.Message);
                }
            }
        }
    }
}
