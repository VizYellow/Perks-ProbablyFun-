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
                    // ⚠ 2026-11-27（问题清单 #1：玩家 Yoshi 报「用兑换券后恩惠不增加」）根因：
                    //   这里原来只认 `FOOD_STAMP_TAG`，但**原版食品券根本不带这个标签**——
                    //   `MiscItemDirectory.FoodStamp()`（MiscItemDirectory.cs:1242-1272）激活靠 `IS_OWNED_TAG`、
                    //   面额靠 `STAMP_AMOUNT`，面额入账是 `redeemedCredit += GetTagReadonly("STAMP_AMOUNT").valueInt`（:1258-1259）。
                    //   所以原版券永远过不了这一关 → __state 恒为 -1 → Postfix 直接 return → 恩惠不加。
                    //   现在改成「我们自己的券标签 / 原版面额标签 / identifier=food_stamp」三者任一都算券。
                    if (!__instance.IsTag("FOOD_STAMP_TAG")
                        && !__instance.IsTag("STAMP_AMOUNT")
                        && !string.Equals(__instance.identifier, "food_stamp", StringComparison.Ordinal))
                    {
                        return;
                    }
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
                    var store = PlayerStore.Instance;
                    if (store == null || store.commissaryData == null) return;
                    int gained = store.commissaryData.redeemedCredit - __state;
                    if (gained <= 0)
                    {
                        // 证据用：券激活了但原版没加配给额（假券被曝光 / 委托不是原版那份）—— 下次报障先看这行
                        Debug.Log(Plugin.LogTag + " 王尔德的配给站：券激活但配给额没变（券="
                                  + (__instance != null ? __instance.name + " / " + __instance.identifier : "?")
                                  + "），本次不进恩惠");
                        return;
                    }
                    store.commissaryData.redeemedCredit -= gained;   // 撤回原版加的那份
                    store.wildFavor += gained;                      // 1:1 换成王尔德恩惠
                    Debug.Log(Plugin.LogTag + " 王尔德的配给站：配给券 " + gained + " → 王尔德恩惠 +" + gained
                              + "（配给额回到 " + store.commissaryData.redeemedCredit
                              + "，恩惠现在 " + store.wildFavor + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的配给站：券兑换失败 " + e.Message);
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
                if (id == BloodDonor.CommissaryId) return true;   // 献血站那一行：交给 BloodDonor 自己的 Prefix
                try
                {
                    var data = __instance.GetItemData(id);
                    if (data == null) return true;
                    var store = PlayerStore.Instance;
                    if (store == null) return true;
 if (data.StockCount <= 0) return false;
 if (store.wildFavor < data.price)
 {
 if (__instance.redeemedCredit >= data.price) return true;
 return false;
 }

                    store.wildFavor -= data.price;
                    data.StockCount--;
                    EmporiumEntry.Instance.TryAddToAfterhourInv(DirectoryMaster.Item(id));
                    NegociationUIManager.Instance.audioSourceCashRegister.Play();
                    Debug.Log(Plugin.LogTag + " 王尔德的配给站：买 " + id + " 花 " + data.price
                              + " 王尔德恩惠（剩 " + store.wildFavor + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的配给站：购买失败 " + e.Message);
                }
                return false;   // 原版那段走 redeemedCredit，这里已经自己结完了
            }
        }

        /// <summary>界面顶上那个「配给额」改成显示王尔德恩惠。</summary>
        [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.RefreshUI))]
        internal static class RefreshPatch
        {
            private static void Postfix(CommissaryUIManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null || __instance.redeemedCredit == null) return;
 // 2026-11-25 玩家 Yoshi：「兑换券使用后恩惠不增加」兜底：把还留在配给额里的券钱 1:1 扫进恩惠。
 // 不管是右键使用、配给站一键兑换、还是别的 mod 触发的路径，只要打开配给站时还有余额，就当它是没换的券钱。
 if (store.commissaryData != null)
 {
 int pending = store.commissaryData.redeemedCredit;
 if (pending > 0)
 {
 store.commissaryData.redeemedCredit = 0;
 store.wildFavor += pending;
 Debug.Log(Plugin.LogTag + " sweep unredeemed stamps " + pending + " -" + store.wildFavor);
 }
 }
                    __instance.redeemedCredit.text =
                        LocHelper.GetLocalizedMechanic("mech_commissary_token", store.wildFavor);
                }
                catch { }
            }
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
 if (!__result) __result = store.commissaryData.redeemedCredit >= data.price;
                }
                catch { }
            }
        }
    }
}