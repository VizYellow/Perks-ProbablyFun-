using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 献血站（0，绿）。
    ///   · 献血：**给一个血袋**（owner 2026-11-23：「献血改为获得一个血袋」），第二天少一个顾客
    ///     （惩罚保留，但**文案不写**这一句，owner 2026-11-21 定）。
    ///   · 兑换：消耗一袋血 → 换 40 额度的食品券（同时选了王尔德的配给站时直接换 40 王尔德恩惠）。
    ///   · 与「王尔德的配给站」机制兼容（owner 2026-11-23）：那个特质把配给券 1:1 换成王尔德恩惠、
    ///     配给站购物改扣恩惠 —— 所以「兑换」那 40 额度直接记成 40 王尔德恩惠（见 `GrantForty`），
    ///     不再多发一张实体券让玩家自己激活。
    /// 右键血袋菜单里两行：「献血」「兑换」；配给站窗口里另有一行「献血」（owner 2026-11-22）。
    ///
    /// 原版口径（反编译核实）：
    ///   · 每天普通顾客数量 = `StoreClientManager.GetNormalCustomerCount()`
    ///     （StoreClientManager.cs:1390，末尾 `Mathf.Clamp(num, 0, 6)`），
    ///     原版自己的「临街 / 黄金地段」特质就是在它里面 ±1（:1414 / :1418），
    ///     `ClienteleUIManager` 画「今日顾客」列表也读它，所以减在它身上界面会同步；
    ///   · 该方法内含随机数且一天会被调用多次 → 我们的判断必须按 `StoreStation.dayCounter`
    ///     确定性来，不能随机、也不能在里面写"每天只减一次"的标记。
    /// </summary>
    internal static class BloodDonor
    {
        internal const string BloodBagId = "blood_bag";
        internal const string ButtonTextKey = "dsp_blood_donor_menu";
        internal const string ButtonName = "nodeButtonBloodDonate";
        internal const string RedeemTextKey = "dsp_blood_donor_redeem";
        internal const string RedeemButtonName = "nodeButtonBloodRedeem";
        /// <summary>配给站列表里这一行的 id（不是物品 id —— `DirectoryMaster` 里没有它，不能给 `DirectoryMaster.Item` 用）。</summary>
        internal const string CommissaryId = "dsp_blood_donor";
        /// <summary>
        /// 配给站列表里「**兑换**」那一行的 id（2026-12-01 #89：玩家 Roy 报「血袋无法兑换」）。
        /// 和 `CommissaryId`（献血）分开两条，互不干扰。
        /// </summary>
        internal const string RedeemCommissaryId = "dsp_blood_donor_redeem";
        /// <summary>配给站数据条目的分类：故意不和原版的 FOOD/BREVAGE/WATER/MEDICAL 撞，原版补货不会动它。</summary>
        internal const string CommissaryType = "BLOOD";
        /// <summary>一张食品券的面额（owner 2026-11-21 定稿 40）。</summary>
        internal const int StampAmount = 40;

        private const string DayKey = "dsp_blood_donor_day";

        internal static RichTextElement DonateButton;
        internal static RichTextElement RedeemButton;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBloodDonor);

        private static int Today()
        {
            try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; }
            catch { return -1; }
        }

        /// <summary>上次献血的「天」。没献过必须返回负数 —— 返回 0 会和第 1 天（dayCounter = 1）撞上，
        /// 变成「从没献过血也少一个顾客」。</summary>
        private static int DonatedDay()
        {
            try { return ModData.GetInt(DayKey, -1); }
            catch { return -1; }
        }

        /// <summary>今天还能不能献血（配给站那一行的显示 / 可用性都看它）。</summary>
        internal static bool CanDonateToday()
        {
            int today = Today();
            if (today < 0) return true;              // 天数还读不到就不拦
            return DonatedDay() != today;
        }

        /// <summary>这件东西能不能右键献血（血袋 + 是自己的）。</summary>
        internal static bool CanDonate(GameItem item)
        {
            if (!Active || item == null) return false;
            try
            {
                if (item.identifier != BloodBagId) return false;
                return GeneralHelper.IsItemOwned(item);
            }
            catch { return false; }
        }

        /// <summary>
        /// 右键这一行**始终显示**（只要是血袋），并用文案说明今天还能不能献。
        ///
        /// 玩家反馈（英文区）：「Blood donation does not appear to work. Or at least, I can't figure out how to do it.」
        /// 以前这一行在「今天已经献过 / 不是血袋」时整行隐藏，玩家根本不知道有这个功能 ——
        /// 和「报亭卖报纸」是同一类问题，改成常显 + 状态文案。
        /// </summary>
        internal static string DonateRowText(GameItem item)
        {
            // owner 口径：文案**永远**是「献血」，献过之后只是灰掉不可用，不改字
            return Txt.Get(ButtonTextKey);
        }

        internal static bool DonateRowVisible(GameItem item)
        {
            return Active && IsBloodBag(item);
        }

        /// <summary>
        /// 「兑换」的可用性 —— **与献血每日限一次彻底解耦**（owner 2026-11-26 实测：当天献血拿到血袋后
        /// 立刻去兑换，旧的 `CanDonate` 守卫因为「今天已献过」直接 return，点下去毫无反应）。
        /// 兑换只看「特质生效 + 这确实是血袋 + 血袋还在」，不看今天献没献过。
        /// </summary>
        internal static bool CanRedeem(GameItem item)
        {
            if (!Active) return false;
            if (item == null) return false;
            if (!IsBloodBag(item)) return false;
            try { if (item.parentInventory == null) return false; } catch { }
            return true;
        }

        private static bool IsBloodBag(GameItem item)
        {
            try { return item != null && item.identifier == BloodBagId; }
            catch { return false; }
        }

        /// <summary>
        /// 发一个血袋（owner 2026-11-23：「献血改为获得一个血袋」）。
        /// 血袋本身还能在右键菜单里「兑换」成 40 额度的食品券，所以 献血 → 血袋 → 40 额度 这条链是通的；
        /// 献出去的那一刻罚则不变（第二天少一个顾客）。
        /// </summary>
        private static bool GiveBloodBag(out string how)
        {
            how = "血袋";
            try
            {
                var bag = DirectoryMaster.Item(BloodBagId);   // blood_bag，默认 isOwned = true
                if (bag == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 献血站：造不出血袋（DirectoryMaster 没有 blood_bag）");
                    return false;
                }
                return GiveToPlayer(bag);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：发血袋失败 " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 发一份「40 额度的食品券」奖励（**兑换**血袋时用）。和「王尔德的配给站」做机制兼容（owner 2026-11-23）：
        /// 那个特质把配给券 1:1 兑换成王尔德恩惠、且配给站购物改扣恩惠，
        /// 所以同时选了两个特质时，40 额度等价于 40 王尔德恩惠 —— 直接进恩惠，
        /// 不再发一张需要玩家自己再激活一次的实体券（否则「券」和「恩惠」两套余额会在界面里错位）。
        /// 没选配给站特质时**直接加 40「供给券余额」**（`commissaryData.redeemedCredit += 40`），不再造实体券物品（owner 2026-11-26）。
        /// </summary>
        private static bool GrantForty(out string how)
        {
            // owner 2026-11-26：「兑换」不再造券物品，**直接加余额**。
            //   · 选了王尔德配给站（`WildRation.Active`）→ 加 40 **王尔德恩惠**（配给站购物那边已改成扣恩惠，
            //     见 WildRation.cs:84-116 的 BuyItem/CanBuy 改写）；
            //   · 否则 → 加 40 **供给券余额** `PlayerStore.commissaryData.redeemedCredit`
            //     （原版券激活就是走这个字段：`MiscItemDirectory.cs:1259` `redeemedCredit += valueInt`；
            //       WildRation.cs:14-18 也把这条通道记成「供给券余额」）。
            //   这样玩家不用再多一步「激活实体券」，在配给站直接就能花。
            how = "供给券余额";
            var store = PlayerStore.Instance;
            if (store == null || store.commissaryData == null)
            {
                how = "";
                return false;
            }

            if (WildRation.Active)
            {
                store.wildFavor += StampAmount;
                how = "王尔德恩惠";
                DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换 +" + StampAmount + " 王尔德恩惠（当前 "
                          + store.wildFavor + "）");
                return true;
            }

            store.commissaryData.redeemedCredit += StampAmount;
            DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换 +" + StampAmount + " 供给券余额（当前 "
                      + store.commissaryData.redeemedCredit + "）");
            return true;
        }

        /// <summary>右键菜单点「献血」。</summary>
        internal static void DonateFromMenu(GameItem item)
        {
            if (!CanDonate(item)) return;
            try
            {
                int today = Today();
                if (today >= 0 && DonatedDay() == today)
                {
                    Notify(Txt.Get("dsp_blood_donor_already"));
                    return;
                }

                // 献出去的血换一个血袋（owner 2026-11-23；点了的那袋本身不消耗）
                bool given = GiveBloodBag(out string how);

                if (!given)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 献血站：血袋没地方放，本次献血取消");
                    Notify(Txt.Get("dsp_blood_donor_no_space"));
                    return;
                }

                ModData.SetInt(DayKey, today);
                Notify(Txt.Get("dsp_blood_donor_done"));
                DiagSwitch.Log(Plugin.LogTag + " 献血站：献血完成，+" + 1 + " " + how
                          + "；第 " + (today + 1) + " 天少一个顾客");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血者：献血失败 " + e.Message);
            }
        }

        /// <summary>
        /// 配给站窗口里点「献血」：不需要指定血袋（献的是自己的血），一天一次，
        /// 给一个血袋（owner 2026-11-23；血袋再去右键「兑换」换 40 额度）。
        /// owner 2026-11-22：「献血者的献血行动应该在这里这个界面而不是原来的（血袋右键菜单）」。
        /// </summary>
        internal static void DonateFromCommissary()
        {
            if (!Active) return;
            try
            {
                int today = Today();
                if (today >= 0 && DonatedDay() == today)
                {
                    Notify(Txt.Get("dsp_blood_donor_already"));
                    return;
                }

                bool given = GiveBloodBag(out string how);
                if (!given)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 献血站：血袋没地方放，本次献血取消");
                    Notify(Txt.Get("dsp_blood_donor_no_space"));
                    return;
                }

                ModData.SetInt(DayKey, today);
                Notify(Txt.Get("dsp_blood_donor_done"));
                try { CommissaryUIManager.Instance?.RefreshUI(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站献血完成，+" + 1 + " " + how
                          + "；第 " + (today + 1) + " 天少一个顾客");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：配给站献血失败 " + e.Message);
            }
        }

        /// <summary>
        /// 血袋落点 —— owner 2026-11-26 定案 **A：就地放「地面」**（已知那块回店会被原版清空、没拿走就没了，
        /// owner 仍然选 A，所以这里不再纠结丢不丢）。
        ///
        /// 落点 = `EmporiumEntry.afterhourInventory`（12×9）：窗口标题就是 `ui_afterhour_ground_title`
        /// （「地面」，EmporiumEntry.cs:1953；容器 :1954）。
        ///   · 归属：该容器有 `ContainerHelper.AllowOnlyOwnedItems(afterhourInventory)`（:1963），
        ///     血袋默认 `isOwned = true`，这里再显式 `SetItemOwned(true)` 钉一次，不满也能进。
        ///   · 可见性（已核实）：在**店里**时地面窗口是隐藏的（`MapUIManager.cs:292` 回店 → `HideAfterhourInv`，
        ///     出门 `:273` → `ShowAfterhourInv`）；容器里的东西**数据仍在**，但店里点不到。
        ///     所以**不在店里主动弹窗**（owner 2026-11-26 实测：店里 Show 会让面板跑到屏幕左上角，
        ///     因为它的 anchoredPosition 是店外流程里按屏幕尺寸算的，EmporiumEntry.cs:641-642）；
        ///     玩家要等**下次出门/打烊后**那块「地面」窗口被原版打开时才能看到并右键兑换。
        ///   · 回店清空：`TransferAfterhourToInv()`（:1865-1872）会对里面每件 `Expel` 且不放回
        ///     —— 这是 owner 已确认接受的代价。
        ///   · 兜底：地面放不下（网格满）再退**店内主格** `invElement`（24×10，:258），保证不丢件。
        /// </summary>
        private static bool GiveToPlayer(GameItem item)
        {
            if (item == null) return false;
            // 该容器只收「已拥有」的物品（EmporiumEntry.cs:1963），先钉归属再放。
            try { GeneralHelper.SetItemOwned(item, true); } catch { }

            // ① 优先放「地面」afterhourInventory（owner 定案 A）
            try
            {
                var ground = EmporiumEntry.Instance?.afterhourInventory;
                if (ground != null)
                {
                    bool placed = GraphUtils.TryAcceptAll(ground, item) == 0 && item.parentInventory != null;
                    if (placed)
                    {
                        // ⚠ 2026-11-26 owner 实测：**不要**在店里 ShowAfterhourInv()。
                        //   那扇窗的 anchoredPosition 是在店外流程里算的（EmporiumEntry.cs:641-642 按屏幕尺寸摆），
                        //   在店里直接 Show 就停在默认 (0,0) → 面板跑到屏幕左上角。所以这里只放东西、不弹窗。
                        //   玩家怎么拿到：**下次出门/打烊后**（`ShowAfterhourInv()` 由 MapUIManager.cs:273 在
                        //   外出时调）在那块「地面」里看到它、右键「兑换」；回店时原版会把它清掉（定案 A 已接受）。
                        DiagSwitch.Log(Plugin.LogTag + " 献血站：血袋放到「地面」（afterhourInventory）"
                                  + (item.parentInventory == null ? "（未落地）" : ""));
                        return true;
                    }
                    DiagSwitch.Warn(Plugin.LogTag + " 献血站：地面放不下血袋（网格满？），改放店内主格");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：放地面失败，改放店内主格 " + e.Message);
            }

            // ② 兜底：店内主格 invElement（不丢件）
            try
            {
                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null && GraphUtils.TryAcceptAll(inv, item) == 0 && item.parentInventory != null) return true;
            }
            catch { }
            try { item.Destroy(); } catch { }
            return false;
        }

        /// <summary>右键菜单点「兑换」：消耗这袋血，换一份 40 额度的奖励（券，或直接恩惠 —— 同 `GrantForty`）。</summary>
        internal static void RedeemFromMenu(GameItem item)
        {
            // 点击即打一行，方便玩家复测时定性（失败也把原因写清楚）。
            DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换点击 item=" + (item != null ? item.identifier : "null")
                      + "（Active=" + Active + "）");
            if (!Active) { DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换失败 —— 特质未生效"); return; }
            if (item == null) { DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换失败 —— item 为 null"); return; }
            if (!IsBloodBag(item))
            {
                DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换失败 —— 不是血袋（" + item.identifier + "）");
                return;
            }
            if (!CanRedeem(item))
            {
                DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换失败 —— 血袋不在任何容器里（可能已销毁）");
                return;
            }
            try
            {
                if (!GrantForty(out string how))
                {
                    Notify(Txt.Get("dsp_blood_donor_no_space"));
                    DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换失败 —— 加余额没成功（配给数据为空？）");
                    return;
                }
                try { item.Destroy(); } catch { }
                Notify(Txt.Get("dsp_blood_donor_redeem_done"));
                DiagSwitch.Log(Plugin.LogTag + " 献血站：兑换血袋 → " + StampAmount + " " + how);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血站：兑换失败 " + e.Message); }
        }

        /// <summary>「兑换」这一行：只要是血袋就显示。</summary>
        internal static bool RedeemRowVisible(GameItem item) => Active && IsBloodBag(item);
        internal static bool RedeemRowEnabled(GameItem item) => CanRedeem(item);   // 4 参只影响颜色，用与献血解耦的判定
        internal static string RedeemRowText(GameItem item) => Txt.Get(RedeemTextKey);

        // ---------------------------------------------------------------- 配给站「兑换」（#89）

        /// <summary>
        /// 扫一遍店里所有容器 + 随身三个口袋/背包，找一袋还能兑换的血袋。
        /// 2026-12-01 #89（Roy：血袋无法兑换）：配给站那一行不绑定具体某一件，
        /// 所以按「有没有血袋」决定能不能点，点下去再取第一袋。
        ///
        /// ⚠ `GetAllItems()`（EmporiumEntry.cs:1406-1449）**不含随身三个口袋/背包**
        ///   （它只扫 invElement / backInv / frontInv / docInv / showcase / trash / hidden /
        ///   afterhourWindow / 两台售货机），而献血正是把血袋放到 `afterhourInventory`（在地面窗口里），
        ///   玩家也可能塞进背包 —— 所以这里照 `UniversalLiquid.cs:194-219` 的写法把
        ///   `afterhourPocketSlotInvLeft/Right/Backpack` 也纳入，见下。
        /// </summary>
        internal static GameItem FindRedeemableBloodBag()
        {
            var entry = EmporiumEntry.Instance;
            if (entry == null) return null;
            var all = new List<GameItem>();
            try
            {
                foreach (var it in entry.GetAllItems()) if (it != null) all.Add(it);
            }
            catch { }
            try
            {
                if (entry.afterhourPocketSlotInvLeft != null)
                    all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvLeft));
                if (entry.afterhourPocketSlotInvRight != null)
                    all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvRight));
                if (entry.afterhourPocketSlotInvBackpack != null)
                    all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvBackpack));
            }
            catch { }

            var seen = new HashSet<GameItem>();
            foreach (var item in all)
            {
                if (item == null) continue;
                if (!seen.Add(item)) continue;
                if (IsBloodBag(item) && CanRedeem(item)) return item;
            }
            return null;
        }

        /// <summary>配给站现在有没有可兑换的血袋（决定那一行的 StockCount）。</summary>
        internal static bool HasRedeemableBloodBag()
        {
            if (!Active) return false;
            try { return FindRedeemableBloodBag() != null; }
            catch { return false; }
        }

        /// <summary>
        /// 配给站窗口里点「兑换」：销毁一袋血 → 加 40 额度（复用右键那条发放路径 `GrantForty`，
        /// 不重写数值口径；王尔德配给站同时生效时自动变成 40 王尔德恩惠）。
        /// </summary>
        internal static void RedeemFromCommissary()
        {
            DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站兑换点击（Active=" + Active + "）");
            if (!Active) { DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站兑换失败 —— 特质未生效"); return; }
            try
            {
                var bag = FindRedeemableBloodBag();
                if (bag == null)
                {
                    // 正常情况下这一行 StockCount=0、根本点不动，走到这里只是保险 —— 不弹窗（避免为此新增文案键）
                    DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站兑换失败 —— 身上/店里没有血袋");
                    return;
                }

                if (!GrantForty(out string how))
                {
                    Notify(Txt.Get("dsp_blood_donor_no_space"));
                    DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站兑换失败 —— 加余额没成功（配给数据为空？）");
                    return;
                }
                try { bag.Destroy(); } catch { }
                Notify(Txt.Get("dsp_blood_donor_redeem_done"));
                try { CommissaryUIManager.Instance?.RefreshUI(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站兑换血袋 → " + StampAmount + " " + how);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：配给站兑换失败 " + e.Message);
            }
        }

        private static void Notify(string message)
        {
            try { StoreUIManager.Instance?.Notify(message); } catch { }
        }

        // ---------------------------------------------------------------- 第二天：少一个顾客
        private static int _loggedDay = -1;

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class FewerCustomerPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    int today = Today();
                    if (today < 0) return;
                    int donated = DonatedDay();
                    if (donated < 0) return;                 // 本存档从没献过血
                    // 只有"献血日的第二天"才少一个
                    if (donated + 1 != today) return;

                    __result = Mathf.Max(0, __result - 1);
                    if (_loggedDay != today)
                    {
                        _loggedDay = today;
                        DiagSwitch.Log(Plugin.LogTag + " 献血者：昨天献过血，今天的普通顾客 -1 → " + __result);
                    }
                }
                catch { }
            }
        }
    }
}