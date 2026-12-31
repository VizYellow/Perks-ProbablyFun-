using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 王尔德的配给站（0 点，绿）—— owner 2026-11-14 规格：
    ///   「配给券将被兑换为王尔德的恩惠。你会使用王尔德的恩惠在配给站购物。」
    ///
    /// 原版口径（反编译核实）：
    ///   · 配给券（`FOOD_STAMP_TAG`，面额在 `STAMP_AMOUNT`）激活时：
    ///     `MiscItemDirectory.FoodStamp()` 的 `onActivateSlotItemFunc` 里
    ///     `PlayerStore.Instance.commissaryData.redeemedCredit += valueInt`（MiscItemDirectory.cs:1259）；
    ///     所有激活路径（右键兑换、配给站底部「兑换有效食品券」`CommissaryData.RedeemAllStampInInventory()`
    ///     :238-247）都要经过唯一漏斗 `GameItem.ActivateSlotItem()`（GameItem.cs:925-936）。
    ///   · 配给站购物：`CommissaryData.BuyItem(id)` 判/扣 `redeemedCredit`（CommissaryData.cs:190-200）。
    ///   · 界面：`CommissaryUIManager.RefreshUI()` 显示 `redeemedCredit`（:65），`CanBuy(id)` 判够不够（:70）。
    ///
    /// owner 定稿：**1:1 把券面额换成「王尔德的恩惠」(PlayerStore.wildFavor)**，购物改扣恩惠；
    /// 不存在「已经攒下的配给站余额」需要迁移。
    /// </summary>
    internal static class WildRation
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkWildRation);

        /// <summary>
        /// 镜像对账快照：上次对账时的 `redeemedCredit`（-1 = 未初始化，首次对账把现状当基准）。
        /// 静态字段，读档/新局靠 Ensure 钩子重新初始化（见 Reconcile 首次分支）。
        /// </summary>
        private static int _lastCredit = -1;

        /// <summary>
        /// 镜像对账（核心，2026-11-29 #67 方案 B'）：wildFavor 是真账本，redeemedCredit 只当第三方读的镜像。
        /// delta = redeemedCredit - _lastCredit：
        ///   首次（_lastCredit<0）→ 不动 wildFavor，快照 = 当前值（特质开局时两者都应是 0，正常局无感）；
        ///   delta>0（券激活/别的 mod 加了余额）→ wildFavor += delta，redeemedCredit = wildFavor（写回镜像）；
        ///   delta<0（对方 Checkout 直扣了字段，Packing.cs:175）→ wildFavor += delta（恩惠跟扣，保持恒等）；
        ///   delta==0 → 不动。
        /// 每个 delta≠0 分支打一行日志。
        /// </summary>
        /// <summary>
        /// 双向对账：不只认 redeemedCredit 的变化，也认 wildFavor 自己的变化（原版 5 个写点：
        ///   StoreReputation.cs:221 交易返利、:428 声望×40、PlayerStore.cs:1716 服务退款、
        ///   StoreClientListStory.cs:377/:452 剧情奖励、WildNetworkUI.cs:572 网络消费）。
        /// 任一方向漂移都把另一方拉平，保证 redeemedCredit == wildFavor 恒成立。
        /// </summary>
        private static int _lastFavor = -1;

        internal static void Reconcile(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.commissaryData == null) return;
                int credit = store.commissaryData.redeemedCredit;
                int favor = store.wildFavor;
                if (_lastCredit < 0 || _lastFavor < 0)
                {
                    _lastCredit = credit;   // 首次：把现状当基准
                    _lastFavor = favor;
                    DiagSwitch.Log("王尔德的配给站：对账初始化快照 redeemedCredit=" + credit + ", wildFavor=" + favor + "（" + reason + "）");
                    return;
                }
                int dCredit = credit - _lastCredit;
                int dFavor = favor - _lastFavor;
                if (dCredit == 0 && dFavor == 0) return;
                // 谁变了就以谁为准拉平另一方：
                //   券/第三方改了余额（dCredit≠0）→ 恩惠跟着动，镜像写回；
                //   原版改了恩惠（dFavor≠0）→ 余额镜像成恩惠（口子❶：恩惠其他写点不触发 RefreshUI 也能追平）。
                if (dCredit != 0)
                {
                    store.wildFavor = favor + dCredit;
                    store.commissaryData.redeemedCredit = store.wildFavor;
                }
                else
                {
                    store.commissaryData.redeemedCredit = favor;
                }
                _lastCredit = store.commissaryData.redeemedCredit;
                _lastFavor = store.wildFavor;
                if (DiagSwitch.Enabled)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 王尔德的配给站：镜像对账 余额" + (dCredit > 0 ? "+" : "") + dCredit
                              + "，恩惠" + (dFavor > 0 ? "+" : "") + dFavor
                              + " → 现 redeemedCredit=" + store.commissaryData.redeemedCredit
                              + ", wildFavor=" + store.wildFavor + "（" + reason + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 王尔德的配给站：对账失败 " + e.Message); }
        }

        /// <summary>开局/读档/换天时跑一次，初始化或校准快照（幂等）。</summary>
        internal static void Ensure(string reason)
        {
            Reconcile(reason);
        }

        /// <summary>
        /// 换档/新开局时复位快照（2026-11-29 P1：_lastCredit 是静态字段，同进程换档不清零会算出虚假 delta，
        /// 把 A 档的恩惠污染进 B 档）。照 Vanessa.ResetSession 先例：读档/开局都调，先复位再 Ensure 重建基准。
        /// </summary>
        internal static void ResetSession()
        {
            _lastCredit = -1;
            _lastFavor = -1;
        }

        /// <summary>
        /// 券激活改走「余额差」：Prefix 记下激活前的 `redeemedCredit`，Postfix 把这次涨上去的那个数
        /// 原封不动挪进王尔德恩惠。
        ///
        /// ⚠ 为什么不再包装 `onActivateSlotItemFunc`（0.9.702 之前的写法，玩家 云烟 报「兑换不给恩惠」）：
        ///   · 包装要求「券的委托恰好是工厂里赋的那一份」，而券还可能来自存档重建 / 别的 mod / 后续重新赋值；
        ///   · 面额靠 `GetTagReadonly("STAMP_AMOUNT").valueInt` 读，读失败会被 catch 吞掉 → 静默什么都不做；
        ///   · 原版回调末尾 `curInv.Expel(item)` 会销毁券，读面额必须抢在前面，任何一步错就全废。
        ///   余额差既不需要委托身份、也不需要读标签，凡是「原版真加了配给额」的路径都能抓住。
        ///   真券原版加面额 → 差 &gt; 0 → 挪走；假券原版只曝光不加入 → 差 = 0 → 不动。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
        internal static class ActivateSlotItemPatch
        {
            private static void Prefix(GameItem __instance, out int __state)
            {
                __state = -1;
                try
                {
                    if (!Active || __instance == null) return;
                    // 2026-11-27 复核更正（程序审计指出我上一版判错）：原版食品券**确实带** `FOOD_STAMP_TAG` ——
                    //   `MiscItemDirectory.FoodStamp()`（:1242-1272）会调 `InsStampHelper.Init(item)`，
                    //   而 `InsStampHelper.cs:33-37` 的 `:35` 就是 `gameItem.EnableTag("FOOD_STAMP_TAG")`。
                    //   ⇒ 这一关本来就能匹配；「恩惠不增加」的真因另在，候选：
                    //     ① 玩家还在 0.9.723–0.729（那批当时未发布工坊）；② 兑换没走 `GameItem.ActivateSlotItem()`；
                    //     ③ 券是赝品 —— `onActivateSlotItemFunc` 对赝品只 `ExposeFeature`、**不加 `redeemedCredit`**（:1263-1269），
                    //        差值为 0 属正常行为，不是 bug。
                    //   这里已恢复原判定，不再保留「三选一」的放宽（那本身就是无害 no-op，徒增噪音）。
                    if (!__instance.IsTag("FOOD_STAMP_TAG")) return;
                    var store = PlayerStore.Instance;
                    if (store == null || store.commissaryData == null) return;
                    __state = store.commissaryData.redeemedCredit;
                }
                catch { __state = -1; }
            }

            private static void Postfix(GameItem __instance, int __state)
            {
                if (__state < 0) return;
                try
                {
                    // 2026-11-29 #67：撤回+搬恩惠的老逻辑删掉，换成 Reconcile() 对账——
                    // 原版刚把余额加进 redeemedCredit，对账会自动识别 delta>0、搬进 wildFavor 并写回镜像。
                    if (__state >= 0)
                    {
                        var store0 = PlayerStore.Instance;
                        int now = store0?.commissaryData != null ? store0.commissaryData.redeemedCredit : __state;
                        if (now == __state)
                        {
                            // 券激活了但原版没加配给额（假券被曝光 / 委托不是原版那份）—— 证据用日志保留
                            if (DiagSwitch.Enabled)
                            {
                                DiagSwitch.Log(Plugin.LogTag + " 王尔德的配给站：券激活但配给额没变（券="
                                          + (__instance != null ? __instance.name + " / " + __instance.identifier : "?")
                                          + "），本次不进恩惠");
                            }
                            return;
                        }
                    }
                    Reconcile("券激活");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的配给站：券兑换对账失败 " + e.Message);
                }
            }
        }

        /// <summary>购物改扣王尔德恩惠（原版扣 redeemedCredit）。</summary>
        [HarmonyPatch(typeof(CommissaryData), nameof(CommissaryData.BuyItem))]
        internal static class BuyItemPatch
        {
            private static bool Prefix(CommissaryData __instance, string id)
            {
                if (!Active || __instance == null) return true;
                if (id == BloodDonor.CommissaryId || id == BloodDonor.RedeemCommissaryId) return true;   // 献血站那两行：交给 BloodDonor 自己的 Prefix
                try
                {
                    var data = __instance.GetItemData(id);
                    if (data == null) return true;
                    var store = PlayerStore.Instance;
                    if (store == null) return true;
 if (data.StockCount <= 0) return false;
  // 镜像下 redeemedCredit == wildFavor，旧字段兜底已删，否则永远买得起
  if (store.wildFavor < data.price) return false;

                    store.wildFavor -= data.price;
                    data.StockCount--;
                    EmporiumEntry.Instance.TryAddToAfterhourInv(DirectoryMaster.Item(id));
                    NegociationUIManager.Instance.audioSourceCashRegister.Play();
                    DiagSwitch.Log(Plugin.LogTag + " 王尔德的配给站：买 " + id + " 花 " + data.price
                              + " 王尔德恩惠（剩 " + store.wildFavor + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的配给站：购买失败 " + e.Message);
                }
                return false;   // 原版那段走 redeemedCredit，这里已经自己结完了
            }
        }

        /// <summary>
        /// 界面顶上那个「配给额」改成显示王尔德恩惠；每次刷新先跑一次镜像对账（Reconcile），
        /// 再把 redeemedCredit 镜像成 wildFavor。
        ///
        /// ⚠ 2026-11-29 #67 第三方兼容（工坊 3840817561「食品券扩展与增强」，玩家 moonNNN 报它读到票券恒 0）：
        ///   反编译 CommissaryExpansion.dll 查实：对方所有读/写票券都直接走字段
        ///   `PlayerStore.Instance.commissaryData.redeemedCredit`（Catalog.Data => commissaryData，Catalog.cs:97；
        ///   判够 Packing.cs:77 / ShopUI.cs:606；扣款 Packing.cs:175；兑换 Stamps.cs:304）——
        ///   字段无法 Harmony 拦读 ⇒ 镜像是唯一路。旧的「sweep 清零搬进恩惠」已删（镜像模式下会立即破坏镜像，
        ///   其兜底职责由 Reconcile 的 delta 对账完全覆盖）。
        ///   对方写 redeemedCredit（Packing.cs:175 扣款）会在下次对账被识别为 delta<0，恩惠跟扣，保持恒等。
        /// </summary>
        [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.RefreshUI))]
        internal static class RefreshPatch
        {
            private static void Postfix(CommissaryUIManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    Reconcile("打开配给站");
                    var store = PlayerStore.Instance;
                    if (store == null || __instance.redeemedCredit == null) return;
                    if (store.commissaryData != null)
                    {
                        store.commissaryData.redeemedCredit = store.wildFavor;   // 镜像：第三方 mod 读到的就是恩惠
                    }
                    __instance.redeemedCredit.text =
                        LocHelper.GetLocalizedMechanic("mech_commissary_token", store.wildFavor);
                }
                catch { }
            }
        }

        /// <summary>每天开门对账一次，初始化/校准快照（读档后服务表重建，顺带兜底）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayReconcilePatch
        {
            private static void Postfix() { Ensure("换天"); }
        }

        /// <summary>
        /// 交易返利写 wildFavor（StoreReputation.cs:221）后同步对账一次——
        /// 把「恩惠变动 → 镜像过期」的漂移窗口从"到下次开配给站"压到"到下一笔交易"。
        /// （口子❶ 补丁：原版 wildFavor 另几个写点 :428 声望×40、PlayerStore.cs:1716 服务退款、
        ///   StoreClientListStory.cs:377/:452 剧情奖励、WildNetworkUI.cs:572 网络消费 ——
        ///   都走换天 BeginDay 这一拍追平，窗口一天以内，对方场景全在配给站打开时，够用。）
        /// </summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        internal static class TradeReconcilePatch
        {
            private static void Postfix() { Ensure("交易返利"); }
        }

        /// <summary>能不能买：也按王尔德恩惠判（原版按 redeemedCredit）。</summary>
        [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.CanBuy))]
        internal static class CanBuyPatch
        {
            private static void Postfix(string id, ref bool __result)
            {
                if (!Active) return;
                try
                {
                    var data = CommissaryData.GetItemDataStatic(id);
                    var store = PlayerStore.Instance;
                    if (data == null || store == null) return;
 if (data.StockCount <= 0) { __result = false; return; }
 __result = store.wildFavor >= data.price;
                }
                catch { }
            }
        }
    }
}