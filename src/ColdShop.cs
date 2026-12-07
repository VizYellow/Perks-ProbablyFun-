using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 冷品店（-2，绿）：开局获得一个破旧的冰箱和一箱红魔鬼啤酒、一盒贝氏优质香草冰淇淋。
    /// owner 补充：冰箱有一个电池，啤酒和冰淇淋已经放进了冰箱并在开始时有冰镇词条。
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
        private const string BeerCaseId = "beerCase";
        private const string BeerId = "red_beer";
        private const string IceCreamId = "beis_icecream";

        /// <summary>一箱 = 8 支。</summary>
        private const int BeerPerCase = 8;
        private const int IceCreamCount = 2;   // owner 2026-11-18 按设计稿：1 盒 → 2 盒

        /// <summary>开局冰箱是「扩容过 2 次」的版本（冷藏区 5×(2+2)=5×4，冷冻区 3×4）。</summary>
        private const int StorageUpgrades = 2;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkColdShop);

        /// <summary>已经在主物品栏里放了冰箱就不再重复发（读档自愈时也走这里）。</summary>
        internal static void Setup()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry?.invElement;
                if (inv == null) return;             // 场景还没就绪，等下一次调用

                if (HasFridge(inv))
                {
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
                    if (slot != null && GraphUtils.TryAcceptAll(slot, DirectoryMaster.Item(BatteryId)) == 0)
                    {
                        charge = 1;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：装电池失败 " + e.Message);
                }

                // 一箱 8 支红魔鬼啤酒
                int beers = 0;
                GameItem beerCase = null;
                try
                {
                    beerCase = DirectoryMaster.Item(BeerCaseId);
                    if (beerCase != null)
                    {
                        for (int i = 0; i < BeerPerCase; i++)
                        {
                            if (GraphUtils.TryAcceptAll(beerCase.contentWindow, DirectoryMaster.Item(BeerId)) == 0)
                            {
                                beers++;
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：装啤酒失败 " + e.Message);
                }

                // 把啤酒箱和冰淇淋放进冷藏区，并立刻打上「冰镇」词条
                int chilled = 0;
                int frozen = 0;
                try
                {
                    var chill = MachineFridge.GetChillZone(fridge);
                    var freeze = MachineFridge.GetFreezeZone(fridge);

                    // 啤酒箱 5×4，正好铺满扩容后的冷藏区
                    if (chill != null && beerCase != null && GraphUtils.TryAcceptAll(chill, beerCase) == 0)
                    {
                        MachineFridge.ChillItem(beerCase);
                        chilled++;
                    }
                    else if (beerCase != null)
                    {
                        // 冷藏区没位置 → 啤酒箱单独放进主物品栏，别弄丢
                        if (GraphUtils.TryAcceptAll(inv, beerCase) == 0)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 冷品店：冷藏区放不下啤酒箱，已放到主物品栏");
                        }
                    }

                    // 冰淇淋：放冷冻区，词条是「冷冻」（frozen，+25）—— owner 定稿：开局就是冷冻
                    // 2026-11-18 按设计稿改成 2 盒（以前只造 1 盒；放不下就退到冷冻区/冷藏区/主物品栏）
                    for (int ice = 0; ice < IceCreamCount; ice++)
                    {
                        var iceCream = DirectoryMaster.Item(IceCreamId);
                        if (iceCream == null) break;

                        bool placed = freeze != null && GraphUtils.TryAcceptAll(freeze, iceCream) == 0;
                        if (!placed && chill != null && GraphUtils.TryAcceptAll(chill, iceCream) == 0)
                        {
                            placed = true;
                        }
                        if (placed)
                        {
                            MachineFridge.FreezeItem(iceCream);
                            frozen++;
                        }
                        else if (GraphUtils.TryAcceptAll(inv, iceCream) == 0)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 冷品店：冰箱放不下第 " + (ice + 1)
                                             + " 盒冰淇淋，已放到主物品栏");
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 冷品店：放冷藏区失败 " + e.Message);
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

                DiagSwitch.Log(Plugin.LogTag + " 冷品店：破旧冰箱 +" + (charge > 0 ? " 1 节能量电池" : " 电池失败")
                          + "，啤酒 " + beers + "/" + BeerPerCase + " 支装箱，冰镇 " + chilled + " 件"
                          + "，冷冻 " + frozen + " 件");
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

        private static bool HasFridge(GameInventory inv)        {
            try
            {
                if (inv.childItems == null) return false;
                foreach (var it in inv.childItems)
                {
                    if (it != null && it.identifier == FridgeId) return true;
                }
            }
            catch { }
            return false;
        }
    }
}



