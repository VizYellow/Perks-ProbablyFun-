using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 自动售水机（界面 -2，收益）：开局自带原版**售水机**（`vending_fountain`），
    /// 三个水源槽各放一个原版 2L 塑料瓶（`large_bottled_water`）；base 那瓶装满 2L 基础水，
    /// hq / pure 两瓶为空。顾客在非营业时间自助买水。
    ///
    /// 原版口径（反编译核实）：
    ///   · 售水机 = `vending_fountain`，解锁走 `VendingFountainHelper.UnlockVendingFountain()`：
    ///     `PlayerStore.isVendingFountainUnlocked = true`、`MarkUnlockedSilently("VENDING_FOUNTAIN")`、
    ///     点亮场景摆件 `StoreVendingFountain`、把机器 + 核心塞进 `EmporiumEntry.vendingFountainElement`。
    ///   · 窗口面板角色：`power` / `base_water` / `hq_water` / `pure_water` / `control` / `core`。
    ///   · 水源准入 `MayAcceptWaterSource`：`WATER` 类型 + `LIQUID_CONTAINER_TAG` + **已拥有**。
    ///   · 夜间自助售卖：`VendingFountainHelper.HandleNight(machine, base, hq, pure)`。
    ///   · 2L 塑料瓶 = `large_bottled_water`（容量 2000ml）。
    ///
    /// ⚠ 注意别和「自动贩卖机」（`vending_machine` / `VENDING_MACHINE`）搞混 —— 那是卖杂货的那台。
    /// </summary>
    internal static class WaterVending
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkWaterVending);

        private const string DoneKey = "dsp_water_vending_done";
        /// <summary>容器：原版 2L 塑料瓶（容量 2000ml）。</summary>
        internal const string BottleId = "large_bottled_water";
        /// <summary>电源槽面板角色。</summary>
        private const string PowerRole = "power";
        /// <summary>给电源槽配的电量（原版 POWER_USE = 2/晚）。</summary>
        internal const int PowerCharge = 60;
        /// <summary>base 瓶灌的档位：2 = 基础水（纯度 9800~9899）。</summary>
        private const int BaseWaterGrade = 2;
        /// <summary>装满一瓶 = 2000ml = 2L（AddWater 的容量单位是 ml × 1000）。</summary>
        internal const int FullBottleParts = 2000 * 1000;

        /// <summary>三个水源槽：面板角色 + 装多少（parts）+ 标签。只有 base 那瓶装满 2L，另外两瓶空。</summary>
        private static readonly (string role, int fillParts, string label)[] WaterSlots =
        {
            ("base_water", FullBottleParts, "基础水"),   // 装满 2L
            ("hq_water",   0,              "优质水"),    // 空瓶
            ("pure_water", 0,              "纯水"),      // 空瓶
        };

        internal static void Ensure(string reason)
        {
            if (!Active) return;
            try
            {
                int done;
                try { done = ModData.GetInt(DoneKey, 0); } catch { done = 0; }
                if (done == 1) return;

                var store = PlayerStore.Instance;
                var entry = EmporiumEntry.Instance;
                if (store == null || entry == null) return;
                if (StoreVendingFountain.Instance == null) return;      // 摆件还没生成，下次开门再来

                // 1) 解锁**售水机**（不是贩卖机）
                if (!store.isVendingFountainUnlocked)
                {
                    VendingFountainHelper.UnlockVendingFountain();
                    DiagSwitch.Log(Plugin.LogTag + " 自动售水机：售水机已解锁（VENDING_FOUNTAIN）");
                }

                GameItem fountain = null;
                try
                {
                    fountain = entry.vendingFountainElement != null ? entry.vendingFountainElement.childItem : null;
                }
                catch { }
                if (fountain == null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 自动售水机：还拿不到售水机本体，下次开门再装水");
                    return;
                }

                // 2) 电源槽：放一块电池
                bool powerOk = false;
                var powerSlot = PanelSlot(fountain, PowerRole);
                if (powerSlot != null && IsEmptySlot(powerSlot))
                {
                    GameItem cell = null;
                    try { cell = PreBuiltItemHelper.EnergyCredit(PowerCharge); } catch { }
                    if (cell != null)
                    {
                        try { ModHelper.SetItemOwnerShip(cell, true); } catch { }
                        powerOk = Place(powerSlot, cell, "电池");
                    }
                    else DiagSwitch.Warn(Plugin.LogTag + " 自动售水机：造不出电池");
                }
                else
                {
                    powerOk = true;   // 已经有电池 / 取不到槽，不重复放
                }

                // 3) 三个水源槽：各放一个 2L 塑料瓶；只有 base 那瓶装满 2L，另外两瓶空。
                int filled = 0, slots = 0;
                foreach (var slotInfo in WaterSlots)
                {
                    var role = slotInfo.role;
                    var slot = PanelSlot(fountain, role);
                    if (slot == null) continue;
                    slots++;
                    if (!IsEmptySlot(slot)) continue;

                    var bottle = ModHelper.SpawnItem(BottleId);
                    if (bottle == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 自动售水机：造不出 " + BottleId);
                        break;
                    }
                    try { ModHelper.SetItemOwnerShip(bottle, true); } catch { }

                    int purity = -1;
                    if (slotInfo.fillParts > 0)
                    {
                        try
                        {
                            WaterHelper.AddWater(bottle, BaseWaterGrade, slotInfo.fillParts, false, 0, 1);
                            purity = WaterHelper.GetWaterPurity(bottle);
                        }
                        catch (Exception we) { Debug.LogWarning(Plugin.LogTag + " 自动售水机：灌水失败 " + we.Message); }
                    }

                    string fillText = slotInfo.fillParts > 0 ? "2L 纯度 " + purity : "空瓶";
                    if (!Place(slot, bottle, slotInfo.label + " " + fillText)) continue;
                    filled++;
                }

                DiagSwitch.Log(Plugin.LogTag + " 自动售水机：售水机装水 " + filled + " 瓶（base 2L、hq/pure 空）、电池 "
                          + (powerOk ? "已就位" : "未放入") + "（" + reason + "，水源槽 " + slots + " 个）");
                if (filled > 0 && powerOk) { try { ModData.SetInt(DoneKey, 1); } catch { } }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自动售水机：初始化失败 " + e.Message);
            }
        }

        /// <summary>
        /// 玩家「嗳」2026-11-16 报：「开局点的水售货机也点不开」。
        /// 原版 `StoreVendingFountain.OnClick()`（StoreVendingFountain.cs:10-15）是两行裸写：
        ///   `EmporiumEntry.Instance.vendingFountainElement.childItem.contentWindow.Show();`
        ///   —— `childItem` 为 null（机器没被摆进那个格子）或 `contentWindow` 为 null 时**直接 NRE**，
        ///   表现就是「点了没反应」。这里在点之前体检一次：机器在、窗口也在就照原版走；
        ///   缺了就先补（没解锁就 Unlock，解锁了但机器丢了就照 `UnlockVendingFountain` 的写法重摆一件），
        ///   修好再自己 Show，避免原版那行抛异常。
        /// </summary>
        [HarmonyPatch(typeof(StoreVendingFountain), nameof(StoreVendingFountain.OnClick))]
        internal static class FountainClickGuardPatch
        {
            private static bool Prefix()
            {
                try
                {
                    var entry = EmporiumEntry.Instance;
                    var slot = entry != null ? entry.vendingFountainElement : null;
                    GameItem machine = null;
                    try { machine = slot != null ? slot.childItem : null; } catch { }

                    bool windowOk = false;
                    try { windowOk = machine != null && machine.contentWindow != null; } catch { }
                    if (windowOk) return true;   // 一切正常，交回原版

                    DiagSwitch.Warn(Plugin.LogTag + " 自动售水机：点售水机时发现机器/窗口缺失（机器="
                                     + (machine == null ? "无" : "有") + "），尝试修复");
                    Repair(slot);
                    try
                    {
                        var fixedMachine = slot != null ? slot.childItem : null;
                        var cw = fixedMachine != null ? fixedMachine.contentWindow : null;
                        if (cw != null) { cw.Show(); cw.Center(); return false; }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 自动售水机：修复后打开仍失败 " + e.Message); }
                    return false;   // 修不好也别把原版那行 NRE 放出去
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 自动售水机：点击前体检失败 " + e.Message);
                    return false;
                }
            }

            /// <summary>照 `VendingFountainHelper.UnlockVendingFountain()`（VendingFountainHelper.cs:11-25）重摆一遍。</summary>
            private static void Repair(GameInventory slot)
            {
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null || slot == null) return;

                    if (!store.isVendingFountainUnlocked)
                    {
                        VendingFountainHelper.UnlockVendingFountain();
                        DiagSwitch.Log(Plugin.LogTag + " 自动售水机：没解锁 → 已调用 UnlockVendingFountain");
                        return;
                    }

                    GameItem machine = null, core = null;
                    try { machine = ItemSpawner.Spawn("vending_fountain"); } catch { }
                    try { core = ItemSpawner.Spawn("vending_fountain_core"); } catch { }
                    if (machine == null) { DiagSwitch.Warn(Plugin.LogTag + " 自动售水机：造不出售水机本体"); return; }
                    if (core != null) { try { GeneralHelper.SetParentItem(core, machine); } catch { } }

                    bool prev = false;
                    try { prev = machine.mayInventoryRemoveItemFunc != null; } catch { }
                    try { machine.mayInventoryRemoveItemFunc = (GameItem _1, GameInventory _2) => true; } catch { }
                    try
                    {
                        GraphUtils.TryAcceptAll(slot, machine);
                        if (core != null && machine.parentInventory != null) GraphUtils.TryAcceptAll(machine, core);
                    }
                    finally { try { machine.mayInventoryRemoveItemFunc = (GameItem _1, GameInventory _2) => false; } catch { } }
                    try { EmporiumEntry.Instance.Validate(); } catch { }
                    Ensure("点不开时修复");
                    DiagSwitch.Log(Plugin.LogTag + " 自动售水机：已重摆售水机（原来" + (prev ? "有" : "无") + "移除回调）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 自动售水机：修复失败 " + e.Message);
                }
            }
        }

        private static bool IsEmptySlot(GameInventory slot)
        {
            try
            {
                if (slot is GameSlotInventory gs) return gs.childItem == null;
                return slot != null && (slot.childItems == null || slot.childItems.Count == 0);
            }
            catch { return true; }
        }

        /// <summary>放进槽里：被「可放入」回调拦住就临时放开重试一次，成功还原。返回是否成功。</summary>
        private static bool Place(GameInventory slot, GameItem item, string label)
        {
            if (slot == null || item == null) return false;
            try
            {
                int left = GraphUtils.TryAcceptAll(slot, item);
                if (left > 0 || item.parentInventory == null)
                {
                    var saved = slot.mayInventoryAddItemFunc;
                    try
                    {
                        slot.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true;
                        left = GraphUtils.TryAcceptAll(slot, item);
                    }
                    catch { }
                    finally { try { slot.mayInventoryAddItemFunc = saved; } catch { } }
                }
                if (left == 0 && item.parentInventory != null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 自动售水机：" + label + " 已放入");
                    return true;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 自动售水机：" + label + " 放不进去（剩余 " + left + "）");
                try { item.Destroy(); } catch { }
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自动售水机：放 " + label + " 失败 " + e.Message);
                return false;
            }
        }

        /// <summary>按面板角色取机器上的格子（水源槽是 GameSlotInventory，对外按 GameInventory 用）。</summary>
        private static GameInventory PanelSlot(GameItem machine, string role)
        {
            try
            {
                var cw = machine != null ? machine.contentWindow : null;
                if (cw == null) return null;
                var row = cw.childElement as MachineryPanelRow;
                if (row == null) return null;
                var panel = row.GetPanel(role);
                if (panel == null) return null;
                var intake = panel.content as MachineryIntake;
                return (intake != null ? intake.content : panel.content) as GameInventory;
            }
            catch { return null; }
        }
    }
}
