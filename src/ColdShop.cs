using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 冷品店（-1，绿）：清单 L38-40 —— 开局获得 1 个破旧的冰箱、5 瓶红魔鬼啤酒和 1 盒贝氏香草冰淇淋
    /// （开局给冰淇淋挂上冷冻标签并放进冰箱冷冻格）。
    /// 电池电量仍为 56 kJ；特性点 -1。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 冰箱 = `fridge`（`MachineFridge.Fridge()`，价值 100，FRIDGE_TAG，自带电池槽 + 冷藏 5×2 / 冷冻 3×2）。
    ///   · 「破旧」是原版物品词条 `shabby`（`EquipmentCondition.ShabbyFeature()`，
    ///     分类 `CATEGORY_SHABBY`，效果 = 价值降低），入口 `ItemFeatureHelper.SetShabby(item)`。
    ///   · 电池槽 = `MachineHelper.GetBatterySlot(fridge)`；能量电池 = `energy_credit`（100 度，价值 10）。
    ///     冰箱每晚耗 2 度（FRIDGE_POWER_USE），一节电池够用很久。
    ///   · 啤酒箱 = `beerCase`（`ContainerItemDirectory.BeerCase()`，8×4 空箱，只收带
    ///     `RED_IMP_BEER_TAG` 的物品），瓶子 = `red_beer`；装满 8 支后箱体立绘自动变成 beer_case_8。
    ///   · 冰淇淋 = `beis_icecream`（FOOD + TREAT，价值 40）。
    ///   · 冰镇词条 = `chilled`（`MachineFridge.CreateChilledFeature()`，售价 +20），
    ///     入口 `MachineFridge.ChillItem(item)`——它对容器会**递归**给里面的可冷藏物品也打上。
    ///     啤酒走「冰镇」（chilled，+20）；冰淇淋走「冷冻」（frozen，+25）—— owner 定稿：开局就是冷冻。
    /// </summary>
    internal static class ColdShop
    {
        private const string FridgeId = "fridge";
        private const string BatteryId = "energy_credit";
        private const string BeerId = "red_beer";
        private const string IceCreamId = "beis_icecream";

        /// <summary>开局给 5 瓶啤酒（owner 2026-12-07：不再给整箱，也不再给冰淇淋）。</summary>
        private const int BeerCount = 5;

        /// <summary>清单 L39-40：1 盒贝氏香草冰淇淋，开局即冷冻（frozen 标签）并放入冷冻格。</summary>
        private const int IceCreamCount = 1;

        /// <summary>电池电量（owner 2026-12-07：56 kJ；原版 energy_credit 是 100 kJ）。</summary>
        private const int BatteryEnergyKj = 56;

        private const string EnergyTag = "power_source_item_energy";

        /// <summary>开局冰箱是「扩容过 2 次」的版本（冷藏区 5×(2+2)=5×4，冷冻区 3×4）。</summary>
        private const int StorageUpgrades = 2;

        /// <summary>
        /// 2026-12-22 债 F-07：冰淇淋的「已补发」幂等键（老档补发用）。
        /// 0.945 前已选冷品店的老档里没有冰淇淋，以前 Setup 一看到有冰箱就 `return`，
        /// 新加的冰淇淋永远补不到。现在：有冰箱只跳过「造冰箱」，冰淇淋单独按这个键补一次。
        /// </summary>
        private const string IceCreamGrantedKey = "dsp_cold_shop_icecream_granted";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkColdShop);

        /// <summary>已经在店里（主物品栏/后仓/任何店内库存）有冰箱就不再重复发（读档自愈时也走这里）。</summary>
        internal static void Setup()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry?.invElement;
                if (inv == null) return;             // 场景还没就绪，等下一次调用

                if (HasFridge(entry))
                {
                    // 冰箱已经在店里：只补一次冰淇淋（老档），补过就不再动。
                    // ⚠ 这里不能再走下面的整套发放 —— 否则会重复发冰箱。
                    bool iceDone = false;
                    try { iceDone = ModData.GetBool(IceCreamGrantedKey, false); } catch { }
                    if (!iceDone)
                    {
                        try
                        {
                            // 老档可能本来就有冰淇淋（0.945~0.955 期间建的档）→ 有就不补，只落键。
                            if (HasIceCream(entry))
                            {
                                try { ModData.SetBool(IceCreamGrantedKey, true); } catch { }
                            }
                            else
                            {
                                var existingFridge = FindFridge(entry);
                                if (GrantIceCream(entry, inv, existingFridge))
                                {
                                    try { ModData.SetBool(IceCreamGrantedKey, true); } catch { }
                                }
                            }
                        }
                        catch (Exception e3)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 冷品店：老档补发冰淇淋失败 " + e3.Message);
                        }
                    }
                    return;
                }

                var fridge = DirectoryMaster.Item(FridgeId);
                if (fridge == null) return;

                try { fridge.contentWindow?.childElement?.Validate(); } catch { }

                // 破旧：价值降低（原版词条）
                ItemFeatureHelper.SetShabby(fridge);

                // 扩容 2 次：冷藏区 5×(2+2) = 5×4，冷冻区 3×4
                // （啤酒箱 sprite 是 80×64 = 5×4 格，只有扩容后才能塞进冷藏区）
                try
                {
                    fridge.ModifyTag("FRIDGE_STORAGE_UPGRADE_COUNT_TAG", delegate (TagState state)
                    {
                        state.Enable().SetInt(StorageUpgrades);
                    });
                    MachineFridge.ApplyStorageSize(fridge);
                    MachineFridge.UpdateFridgePowerUsage(fridge);
                    DiagSwitch.Log(Plugin.LogTag + " 冷品店：冰箱已扩容 " + StorageUpgrades + " 次（冷藏区 5×"
                              + (2 + StorageUpgrades) + "，冷冻区 3×" + (2 + StorageUpgrades) + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：冰箱扩容失败 " + e.Message);
                }

                // 电池（先装电池，冰箱才会通电制冷冷藏区）
                int charge = 0;
                try
                {
                    var slot = MachineHelper.GetBatterySlot(fridge);
                    var battery = DirectoryMaster.Item(BatteryId);
                    if (slot != null && battery != null && GraphUtils.TryAcceptAll(slot, battery) == 0)
                    {
                        charge = 1;
                        // owner 2026-12-07：电量固定为 56 kJ（原版 energy_credit 出厂是 100）
                        try
                        {
                            battery.ModifyTag(EnergyTag, delegate (TagState state)
                            {
                                state.Enable().SetInt(BatteryEnergyKj);
                            });
                            battery.ModifyTag("power_source_item_max_energy", delegate (TagState state)
                            {
                                state.Enable().SetInt(BatteryEnergyKj);
                            });
                            PowerHelper.UpdateEnergyCreditSprite(battery);
                            DiagSwitch.Log(Plugin.LogTag + " 冷品店：电池电量设为 " + BatteryEnergyKj + " kJ");
                        }
                        catch (Exception e2)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 冷品店：设置电池电量失败 " + e2.Message);
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：装电池失败 " + e.Message);
                }

                int chilled = 0;
                int frozen = 0;

                // 清单 L39：5 瓶红魔鬼啤酒（冰镇，放冷藏区）
                try
                {
                    var chillZone = MachineFridge.GetChillZone(fridge);
                    int beers = 0;
                    for (int i = 0; i < BeerCount; i++)
                    {
                        var beer = DirectoryMaster.Item(BeerId);
                        if (beer == null) break;
                        if (chillZone != null && GraphUtils.TryAcceptAll(chillZone, beer) == 0)
                        {
                            MachineFridge.ChillItem(beer);   // 冰镇词条（chilled，+20）
                            beers++;
                            chilled++;
                        }
                        else if (GraphUtils.TryAcceptAll(inv, beer) == 0)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 冷品店：冷藏区放不下第 " + (i + 1)
                                             + " 瓶啤酒，已放到主物品栏");
                        }
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 冷品店：开局 " + beers + " 瓶冰镇红魔鬼啤酒");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：放啤酒失败 " + e.Message);
                }

                // 清单 L39-40：1 盒贝氏香草冰淇淋，开局挂冷冻标签（frozen）并放进冰箱冷冻格
                try
                {
                    if (GrantIceCream(entry, inv, fridge))
                    {
                        frozen = 1;
                        try { ModData.SetBool(IceCreamGrantedKey, true); } catch { }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：放冰淇淋失败 " + e.Message);
                }

                // 返回值是「没放进去的数量」：0 = 成功放进去
                // ⚠ 玩家「小米智能收割机」2026-11-13：「雄星壮志中途给的给物品的天赋不会给予物品，比如说冷饮商」。
                // 周中拿到这个特质时，主物品栏往往已经塞满 → 原先直接 `return` 就等于「啥也没给」。
                // 现在按「主物品栏 → 后仓 → 垃圾场地面」三级兜底，绝不静默丢货。
                if (!GiveToStore(inv, fridge, entry))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 冷品店：主物品栏 / 后仓 / 地面都放不下冰箱，这件没发出来");
                    return;
                }

                DiagSwitch.Log(Plugin.LogTag + " 冷品店：破旧冰箱 +"
                          + (charge > 0 ? " 1 节 " + BatteryEnergyKj + "kJ 电池" : " 电池失败")
                          + "，冰镇 " + chilled + " 件，冷冻 " + frozen + " 件");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 冷品店：初始化失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把一件刚造出来的东西塞进店里：主物品栏 → 后仓 → 垃圾场地面（三级兜底）。
        /// 返回 true = 确实放进了某个**存档会保存的**容器。
        ///
        /// 为什么需要：周中（雄星壮志）拿到冷品店时，主物品栏经常已经满了，
        /// 原来只有「主物品栏放不下就警告并放弃」这一步，玩家感受就是「这个给物品的天赋不发货」。
        /// </summary>
        private static bool GiveToStore(GameInventory mainInv, GameItem item, EmporiumEntry entry)
        {
            if (item == null) return false;
            try
            {
                if (mainInv != null && GraphUtils.TryAcceptAll(mainInv, item) == 0) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 冷品店：放主物品栏失败 " + e.Message); }
            try
            {
                var back = entry != null ? entry.backInvinvElement : null;
                if (back != null && GraphUtils.TryAcceptAll(back, item) == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 冷品店：主物品栏放不下，已放到后仓 " + item.identifier);
                    return true;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 冷品店：放后仓失败 " + e.Message); }
            try
            {
                var ground = entry != null ? entry.afterhourInventory : null;
                if (ground != null && GraphUtils.TryAcceptAll(ground, item) == 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 冷品店：后仓也放不下，已放到垃圾场地面 " + item.identifier);
                    return true;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 冷品店：放地面失败 " + e.Message); }
            return false;
        }

        /// <summary>
        /// 2026-12-22 债 F-07：扫描范围从「主物品栏」扩大到**全店**（`GetAllItems()`，含后仓/地面/展示柜），
        /// 否则玩家把冰箱挪到后仓，这里扫不到就会再发一台。
        /// </summary>
        private static bool HasFridge(EmporiumEntry entry)
        {
            try
            {
                if (entry == null) return false;
                var all = entry.GetAllItems();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var it = all[i];
                        if (it != null && it.identifier == FridgeId) return true;
                    }
                }
            }
            catch { }
            // 兜底：至少还看主物品栏（GetAllItems 不可用时）
            try
            {
                var inv = entry != null ? entry.invElement : null;
                if (inv != null && inv.childItems != null)
                {
                    foreach (var it in inv.childItems)
                        if (it != null && it.identifier == FridgeId) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>找出店里那台冰箱（给老档补冰淇淋用）。</summary>
        private static bool HasIceCream(EmporiumEntry entry)
        {
            try
            {
                if (entry == null) return false;
                var all = entry.GetAllItems();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var it = all[i];
                        if (it != null && it.identifier == IceCreamId) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static GameItem FindFridge(EmporiumEntry entry)
        {
            try
            {
                if (entry == null) return null;
                var all = entry.GetAllItems();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var it = all[i];
                        if (it != null && it.identifier == FridgeId) return it;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 发 1 盒冷冻贝氏香草冰淇淋（有冰箱就进冷冻区，没有/放不下就主物品栏）。
        /// 返回 true = 至少造出来并放下了（调用方据此落幂等键）。
        /// 与「发冰箱」解耦：老档补发时只调这一个。
        /// </summary>
        private static bool GrantIceCream(EmporiumEntry entry, GameInventory inv, GameItem fridge)
        {
            var freezeZone = fridge != null ? MachineFridge.GetFreezeZone(fridge) : null;
            int iceCreams = 0;
            for (int i = 0; i < IceCreamCount; i++)
            {
                var iceCream = DirectoryMaster.Item(IceCreamId);
                if (iceCream == null) break;
                if (freezeZone != null && GraphUtils.TryAcceptAll(freezeZone, iceCream) == 0)
                {
                    MachineFridge.FreezeItem(iceCream);   // 冷冻词条（frozen，+25）
                    iceCreams++;
                }
                else if (inv != null && GraphUtils.TryAcceptAll(inv, iceCream) == 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 冷品店：冷冻区放不下贝氏香草冰淇淋，已放到主物品栏");
                    iceCreams++;
                }
                else
                {
                    try { iceCream.Destroy(); } catch { }
                    DiagSwitch.Warn(Plugin.LogTag + " 冷品店：冷冻区和主物品栏都放不下贝氏香草冰淇淋，本次没发出来");
                    break;
                }
            }
            DiagSwitch.Log(Plugin.LogTag + " 冷品店：发放 " + iceCreams + " 盒冷冻贝氏香草冰淇淋");
            return iceCreams > 0;
        }
    }
}

