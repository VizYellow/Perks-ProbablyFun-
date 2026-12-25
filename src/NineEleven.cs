using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 9-ELEVEn（-2，绿，花 2 点）—— 2026-11-21 国家特质设计稿「中东」。
    ///
    /// owner 最新原文（2026-12-18 照抄）：
    ///   9-ELEVEn -2
    ///   你用举报卢的资金购买了自动售货机、售水机。她会在不久后回来找你算账。
    ///
    /// 反编译核实：
    ///   · 自动售货机 = `VendingMachineHelper.UnlockVendingMachine()`（VendingMachineHelper.cs:50，解锁 +
    ///     生 `vending_machine` + `vending_machine_core` + 电池并摆进 vendingMachineElement）。
    ///   · 售水机 = `VendingFountainHelper.UnlockVendingFountain()`（同 WaterVending.cs:64 用的那套）。
    ///     两者都依赖场景物件（`StoreVendingMachine.Instance` / `StoreVendingFountain.Instance`），
    ///     所以用「开局/开门/读档 三处幂等 Ensure」：场景没就绪就下次开门再补。
    ///   · 「举报过卢，她不久后回来」= 把 `storeClientData.louArrestedDay` 设成当前天（同原版举报那一刻
    ///     `StoreClientListWanted.cs:563` 的做法），`StoreClientData.CanLouMorningVisit(day)`
    ///     （StoreClientData.cs:557-569）就会在 `day >= louArrestedDay + LouDelay(3)` 时放卢回来
    ///     （`SetupWaitingClient("lou")` → `CreateWanted5Morning()`，PlayerStore.cs:1281-1285）。
    ///     同时把 `louFirstVisitDay/louMetDay` 补成 0，表示「早就认识卢」这个背景（设计稿说“用举报她的钱买了机器”）。
    /// </summary>
    internal static class NineEleven
    {
        private const string DoneKey = "dsp_nine_eleven_granted";

        // 2026-12-25 摘除回滚：改卢的日期之前先记原值（NoValue = 还没记过）。
        private const int NoValue = int.MinValue;
        private const string OrigFirstKey = "dsp_nine_eleven_lou_orig_first";
        private const string OrigMetKey = "dsp_nine_eleven_lou_orig_met";
        private const string OrigArrestedKey = "dsp_nine_eleven_lou_orig_arrested";
        private const string WrittenArrestedKey = "dsp_nine_eleven_lou_written_arrested";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNineEleven);

        /// <summary>开局 / 开门 / 读档都调：幂等发机器 + 卢的状态。</summary>
        internal static void Ensure(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                // 卢：举报已发生 → 她 3 天后回来（这段不依赖场景，先落地）
                try
                {
                    var data = store.storeClientData;
                    if (data != null)
                    {
                        // 2026-12-25 摘除回滚：改之前把原值记进 ModData，摘除时 RestoreLouState 能退回去。
                        if (data.louFirstVisitDay < 0)
                        {
                            if (ModData.GetInt(OrigFirstKey, NoValue) == NoValue)
                                ModData.SetInt(OrigFirstKey, data.louFirstVisitDay);
                            data.louFirstVisitDay = 0;
                        }
                        if (data.louMetDay < 0)
                        {
                            if (ModData.GetInt(OrigMetKey, NoValue) == NoValue)
                                ModData.SetInt(OrigMetKey, data.louMetDay);
                            data.louMetDay = 0;
                        }
                        if (data.louArrestedDay < 0)
                        {
                            int day = StoreStation.Instance.dayCounter;
                            if (ModData.GetInt(OrigArrestedKey, NoValue) == NoValue)
                                ModData.SetInt(OrigArrestedKey, data.louArrestedDay);
                            data.louArrestedDay = day;
                            ModData.SetInt(WrittenArrestedKey, day);
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：设卢的状态失败 " + e.Message); }

                // 2026-12-18 玩家 Repulse：「选 9-11 送的两台机器没有电池，导致开局没法用」。
                // 原版「自动售货机」特质发放时是 `UnlockVendingMachine(50)`（StartingPerkContent.cs:99，
                // 50 电的 EnergyCredit 塞进机器）；我们以前调的无参重载 charge=0 ⇒ 没电池。
                // 售水机原版发放不给电池（WaterVending.cs 自己往 power 槽放一块 60 电的）。
                // 两台机器基础耗电都是 **2 电/晚**（VendingMachineHelper.UpdatePowerUsage /
                // VendingFountainHelper.UpdatePowerUsage：`machinery_drawn_power = 2 + 升级数`），
                // 售货机每个容量升级 +1、售水机每两级吸引力升级 +1。
                // owner 2026-12-18：「老存档不要补」「这俩耗电多少？多点电」——
                //   · 只在**这次真正发放**时给电池，DoneKey 已 true 的老存档不再回头补；
                //   · 电量给满：各 100 电（≈ 50 晚）。`energy_credit` 的容量上限就是 100
                //     （MiscItemDirectory.EnergyCredit → InitPowerSourceItem(gameItem, 100, 10)），
                //     `SetPowerSourceAt` 只改**当前电量**、不改 max —— 填 200 会造出「200/100」的非法电池
                //     （owner 2026-12-18 指出）。原版 50/60 偏低，改成满电 100。

                if (ModData.GetBool(DoneKey, false)) return;

                // 两台机器都依赖场景物件，缺一个就下次开门再补
                if (StoreVendingMachine.Instance == null || StoreVendingFountain.Instance == null)
                {
                    return;
                }

                int done = 0;
                try
                {
                    if (!store.isVendingMachineUnlocked)
                    {
                        VendingMachineHelper.UnlockVendingMachine(100);
                        DiagSwitch.Log(Plugin.LogTag + " 9-ELEVEn：自动售货机已解锁（带 100 电满电电池）");
                    }
                    done++;
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：解锁自动售货机失败 " + e.Message); }

                try
                {
                    if (!store.isVendingFountainUnlocked)
                    {
                        VendingFountainHelper.UnlockVendingFountain();
                        DiagSwitch.Log(Plugin.LogTag + " 9-ELEVEn：售水机已解锁");
                    }
                    done++;
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：解锁售水机失败 " + e.Message); }

                if (done >= 2) ModData.SetBool(DoneKey, true);
                EnsureBatteries(reason + "·解锁后");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：开局发放失败 " + e.Message);
            }
        }

        /// <summary>
        /// 摘除回滚（2026-12-25 审计）：把 Ensure 提前写进去的 louFirstVisitDay / louMetDay / louArrestedDay
        /// 退回原值。只在「字段还是我们写进去的那个值」时才退，避免覆盖原版后来真的推进过的进度。
        /// 不判 Active（调用时它已经是 false）。机器/电池属于一次性发放，不在这里回收。
        /// </summary>
        internal static void RestoreLouState()
        {
            try
            {
                var store = PlayerStore.Instance;
                var data = store != null ? store.storeClientData : null;
                if (data == null) return;

                int restored = 0;

                int origFirst = ModData.GetInt(OrigFirstKey, NoValue);
                if (origFirst != NoValue)
                {
                    if (data.louFirstVisitDay == 0) { data.louFirstVisitDay = origFirst; restored++; }
                    ModData.SetInt(OrigFirstKey, NoValue);
                }

                int origMet = ModData.GetInt(OrigMetKey, NoValue);
                if (origMet != NoValue)
                {
                    if (data.louMetDay == 0) { data.louMetDay = origMet; restored++; }
                    ModData.SetInt(OrigMetKey, NoValue);
                }

                int origArrested = ModData.GetInt(OrigArrestedKey, NoValue);
                if (origArrested != NoValue)
                {
                    int written = ModData.GetInt(WrittenArrestedKey, NoValue);
                    if (written != NoValue && data.louArrestedDay == written)
                    {
                        data.louArrestedDay = origArrested;
                        restored++;
                    }
                    ModData.SetInt(OrigArrestedKey, NoValue);
                    ModData.SetInt(WrittenArrestedKey, NoValue);
                }

                if (restored > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 9-ELEVEn：特质已不在，已把卢的日期状态退回 " + restored + " 项");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：还原卢的状态失败 " + e.Message);
            }
        }

        /// <summary>给两台机器的 power 槽补电池（空槽才放；幂等）。</summary>
        private static void EnsureBatteries(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var vm = entry.vendingMachineElement != null ? entry.vendingMachineElement.childItem : null;
                var vf = entry.vendingFountainElement != null ? entry.vendingFountainElement.childItem : null;
                if (vm != null) EnsureBattery(vm, 100, "自动售货机", reason);
                if (vf != null) EnsureBattery(vf, 100, "售水机", reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：补电池失败 " + e.Message);
            }
        }

        private static void EnsureBattery(GameItem machine, int charge, string label, string reason)
        {
            try
            {
                var slot = WaterVending.PanelSlot(machine, "power");
                if (slot == null) return;
                if (!WaterVending.IsEmptySlot(slot)) return;
                var cell = PreBuiltItemHelper.EnergyCredit(charge);
                if (cell == null) return;
                try { ModHelper.SetItemOwnerShip(cell, true); } catch { }
                if (WaterVending.Place(slot, cell, label + " 电池"))
                    DiagSwitch.Log(Plugin.LogTag + " 9-ELEVEn：" + label + " 补上 " + charge + " 电电池（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 9-ELEVEn：" + label + " 补电池失败 " + e.Message);
            }
        }
    }
}
