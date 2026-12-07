using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 幸运补给（0，收益）：乔治奥**初次见面的第二天**就带一瓶液体好运来（原版是 +21 天），
    /// 之后改为**每 7 天一次、像商人一样定期上门**：1 瓶液体好运 + 2 件完全随机的物品。
    ///
    /// 原版口径（反编译核实）：
    ///   · 乔治奥线按 `StorylineSchedule.StartDay("georgio")` 排（新档 = 第 6 天）；
    ///   · 原版 +21 天 `CreateGeorgioLuckIntro()`（送 1 瓶）、+26 天 `CreateGeorgioLuckSale()`（端 3 瓶）——
    ///     ⚠ owner 2026-11-16 定稿：**原版事件不能被这个特质屏蔽**，所以这两次照原版跑；
    ///     我们只额外提供「开业第二天提前的那一次」+「每 7 天的定期商人」；
    ///   · 通用卖货客户模板见 `StoreClientListWater.CreateDishonestWaterSellScav`：
    ///     SELL 意图 + `mainDialogue.SetEndAction(...)` 里 `AddDirectSellingItemToTable(item)` 摆货 + `AddBasicDialog()`；
    ///   · 液体好运 = `liquid_luck`（价值 100、幸运 +75、持续 3 天）。
    /// </summary>
    internal static class LuckySupply
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkLuckySupply);

        internal const string PotionId = "liquid_luck";
        internal const string TraderId = "dsp_lucky_trader";

        private const string EventKey = "dsp_lucky_event_day";     // 已提前播过「液体好运事件」
        private const string VisitKey = "dsp_lucky_visit_day";     // 上一次定期上门是哪天

        /// <summary>「完全随机的两件物品」：用原版掉落表滚（表名取自反编译 TableMaster 真实存在的表）。</summary>
        private static readonly string[] LootTables =
        {
            "packedFoodTable", "householdTable", "medicalTable", "toolTable",
            "materialTable", "junkTable", "allModuleTable", "makeshiftWeaponTable", "accessCardTable",
        };

        private const int ExtraCount = 4;   // owner 2026-11-18 按设计稿：随机物品 2 件 → 4 件
        private const int VisitPeriodDays = 7;

        // ---------------------------------------------------------------- 入口（每次开门调）
        internal static void Ensure(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var manager = store != null ? store.storeClientManager : null;
                var station = StoreStation.Instance;
                if (manager == null || station == null) return;

                int day = station.dayCounter;
                int start = StorylineSchedule.StartDay(StorylineSchedule.GEORGIO);
                int eventDay = start + 1;      // 初次见面的第二天

                // ① 液体好运「事件」：提前到 start+1（当天没开店就顺延，不丢）
                if (day >= eventDay && GetFlag(EventKey) < 0)
                {
                    var intro = StoreClientUniqueList.CreateGeorgioLuckIntro();
                    if (intro != null)
                    {
                        manager.TryAddClient(intro, noDuplicate: true);
                        SetFlag(EventKey, day);
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：液体好运事件提前到第 " + day
                                  + " 天（初次见面第 " + start + " 天的第二天，原版第 " + (start + 21) + " 天）");
                    }
                }

                // ② 之后像商人一样定期上门：每 7 天一次（事件当天不叠加）
                if (day > eventDay && (day - eventDay) % VisitPeriodDays == 0 && GetFlag(VisitKey) != day)
                {
                    var trader = CreateTrader();
                    if (trader != null)
                    {
                        manager.TryAddClient(trader, noDuplicate: true);
                        SetFlag(VisitKey, day);
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：乔治奥定期上门（第 " + day + " 天）—— 1 瓶液体好运 + "
                                  + ExtraCount + " 件随机物品（" + reason + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 幸运补给：排期失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 自己的「商人」客户
        /// <summary>普通卖货顾客（不是剧情事件）：台词收尾时把 1 瓶液体好运 + 2 件随机物品摆到柜台。</summary>
        private static StoreClient CreateTrader()
        {
            var c = new StoreClient
            {
                identifier = TraderId,
                nonShootable = true,
                displayName = LocHelper.GetLocalizedClientName("name_georgio"),
                spriteName = "george",
            };
            try { StoreClientFactionSetup.InitScav(c); } catch { }
            c.clientIntent = StoreClient.ClientIntent.SELL;
            c.mainDialogue.SetText(c.displayName, LocHelper.GetLocalizedDialogue("dialog_georgio_luck_sale_1"))
                .SetEndAction(delegate
                {
                    // 玩家「嗳」2026-11-16 报：「老头会卖 4 个大瓶子，结果他人来了，柜台上空的」。
                    // 原来用的是 void 版 `AddDirectSellingItemToTable`：柜台满了原版会直接把物品销毁
                    // （`Destroyed unplaced items … front counter full`），我们这边一点反馈都没有。
                    // 现在改用 `TryAdd…`（返回是否真的摆上去），逐件统计并写日志；
                    // 一件都没摆上时打警告，下次玩家报「空柜台」就能直接看出是没位置还是根本没执行。
                    try
                    {
                        int want = 1 + ExtraCount;
                        int ok = 0;
                        if (PlayerStore.Instance.TryAddDirectSellingItemToTable(PotionId)) ok++;
                        for (int i = 0; i < ExtraCount; i++)
                        {
                            string table = LootTables[UnityEngine.Random.Range(0, LootTables.Length)];
                            var item = ModHelper.SpawnFromLootTable(table);
                            if (item == null) { DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：掉落表 " + table + " 没滚出物品"); continue; }
                            if (PlayerStore.Instance.TryAddDirectSellingItemToTable(item)) ok++;
                            else { DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：" + item.identifier + " 摆不上柜台（已由原版处理）"); }
                        }
                        int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                        DiagSwitch.Log(Plugin.LogTag + " 幸运补给：乔治奥摆货 " + ok + " / " + want + " 件（第 " + day + " 天）");
                        if (ok == 0) DiagSwitch.Warn(Plugin.LogTag + " 幸运补给：柜台一件都没摆上 —— "
                                                     + "要么柜台满了，要么 mainDialogue 的结束回调没跑到");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 幸运补给：摆货失败 " + e.Message); }
                });
            c.AddBasicDialog();
            c.CompleteClientCreation();
            return c;
        }

        private static int GetFlag(string key)
        {
            try { return ModData.GetInt(key, -1); } catch { return -1; }
        }

        private static void SetFlag(string key, int value)
        {
            try { ModData.SetInt(key, value); } catch { }
        }
    }
}
