using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 礼拜日（-1 绿，owner 设计稿 2026-11-19）：
    ///   「每天会多一名顾客但礼拜日不再有普通顾客上门。在礼拜日，你会收到一瓶葡萄酒并蒙福。」
    ///
    /// 口径（owner 2026-11-19 定稿）：
    ///   · 「每天 +1 顾客」挂在 `StoreClientManager.GetNormalCustomerCount()` 的 Postfix，
    ///     原值 +1（原版末尾有 `Mathf.Clamp(num,0,6)`，Postfix 在 clamp 之后，所以 +1 是实打实多一位）。
    ///   · 「礼拜日 = 0 普通顾客」：`dayCounter % 7 == 0`（游戏口径 Sunday=0，见 StoreCalendar.cs:51、
    ///     StablePartnership.cs:32），这一天直接 `__result = 0`（+1 也不生效）。特殊顾客
    ///     （供应商 / 情报 / 剧情）走别的入口，不受影响，符合「不再有**普通**顾客」。
    ///   · 「蒙福：幸运 +7」仅礼拜日当天：换天进礼拜日时 +7，过完（下一换天）收回 -7。
    ///     用 ModData 布尔标记 `blessed` 防重复，读档后幂等。
    ///   · 「收到一瓶葡萄酒」：换天进礼拜日那天发一次（按 ModData 的 `wineDay` 记天防重复），
    ///     放**后柜**（`backInvinvElement`，进存档），放不下退回主物品栏。
    ///     ⚠ 2026-11-21 改：原来放的是前台（`frontInvinvElement`），但前台**不进存档** ——
    ///     `PlayerStore.SaveGame()`（PlayerStore.cs:878-888）没有编码前台，`LoadGame()`（:1028-1041）
    ///     也不还原它，所以玩家「十恶」报的「礼拜日的酒在周日读档会消失」就是这么来的。
    ///     品质随下城区声望（`StoreReputation.GetLLReputation()`）：
    ///        &lt;20 → 桶酿(粗酿, score 1)；20–39 → 量产(标准, score 3)；
    ///        40–59 → 珍藏(score 5)；≥60 → 大师陈酿(score 6)。
    ///     成品酒用原版工厂 `WineHelper.CreateFinishedWineForDebug(score)`（和天然酒窖 / 厂商副业同一入口）。
    /// </summary>
    internal static class SundayBlessing
    {
        private const string BlessedKey = "dsp_sunday_blessed";
        private const string WineDayKey = "dsp_sunday_wine_day";

        /// <summary>礼拜日的「食品救济站收购商」当天已排过的标记（owner 2026-11-27：每个礼拜日都有一位）。</summary>
        private const string FoodBankDayKey = "dsp_sunday_foodbank_day";

        /// <summary>客户标识：`StoreClientList.CreateFoodBankBuyer()`（StoreClientList.cs:3727-3760）。</summary>
        private const string FoodBankIdentifier = "foodBankBuyer";

        internal const int BlessLuck = 7;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSunday);

        private static int Today => StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;

        /// <summary>礼拜日 = dayCounter % 7 == 0（游戏口径 Sunday=0）。</summary>
        private static bool IsSunday(int day) => day >= 0 && day % 7 == 0;

        private static bool Blessed
        {
            get { try { return ModData.GetBool(BlessedKey, false); } catch { return false; } }
            set { try { ModData.SetBool(BlessedKey, value); } catch { } }
        }

        private static int WineDay
        {
            get { try { return ModData.GetInt(WineDayKey, -1); } catch { return -1; } }
            set { try { ModData.SetInt(WineDayKey, value); } catch { } }
        }

        /// <summary>
        /// 每天对一次礼拜日状态（幂等）：换天（PlayerStore.BeginDay）与开门各跑一次。
        /// 开门那次兜住「读档 / 局内才拿到特质（心灵重编程器）」这类换天没跑到的场景。
        /// </summary>
        internal static void Reconcile(string reason)
        {
            if (!Active)
            {
                // 特质被移除（心灵重编程器 / 雄星壮志周中换掉）后，把还在生效的蒙福收回。
                if (Blessed)
                {
                    ApplyLuck(-BlessLuck, reason + "（特质已失效，收回蒙福）");
                    Blessed = false;
                }
                return;
            }

            try
            {
                int today = Today;
                if (today < 0) return;

                var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                if (hd == null) return;

                if (IsSunday(today))
                {
                    if (!Blessed)
                    {
                        hd.luck += BlessLuck;
                        Blessed = true;
                        Debug.Log(Plugin.LogTag + " 礼拜日：蒙福生效，幸运 +" + BlessLuck + "（当前 " + hd.luck + "）");
                    }
                    if (WineDay != today)
                    {
                        GrantWine();
                        WineDay = today;
                    }
                }
                else
                {
                    if (Blessed)
                    {
                        hd.luck -= BlessLuck;
                        Blessed = false;
                        Debug.Log(Plugin.LogTag + " 礼拜日：蒙福结束，幸运 -" + BlessLuck + "（当前 " + hd.luck + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：判定失败 " + e.Message);
            }
        }

        private static void ApplyLuck(int delta, string reason)
        {
            try
            {
                var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                if (hd == null) return;
                hd.luck += delta;
                Debug.Log(Plugin.LogTag + " 礼拜日：" + reason + "，幸运 " + (delta >= 0 ? "+" : "") + delta + "（当前 " + hd.luck + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：调整幸运失败 " + e.Message);
            }
        }

        /// <summary>下城区声望 → 葡萄酒品质分（原版 `WineHelper.CreateFinishedWineForDebug` 的 score）。</summary>
        internal static int WineScoreForRep(int rep)
        {
            // owner 2026-11-27 新增最低档：声望 < -20 → 「难以下咽」。
            // 反编译口径（WineHelper.GetWineQualityTier，WineHelper.cs:52-72 + ItemFeatureList.CreateWineQualityFeature）：
            //   score >= 6 → tier 5 大师陈酿；5 → tier 4 珍藏；>= 3 → tier 3 量产；
            //   2 → tier 2 家酿；1 → tier 1 桶酿；**其余（<= 0）→ tier 0 `CreateUndrinkable()` = 「难以下咽」**
            //   （本地化 `mech_condition_wine_undrinkable` = 难以下咽）。所以这里给 **score 0**。
            if (rep < -20) return 0;   // 难以下咽（Undrinkable）
            if (rep >= 60) return 6;   // 大师陈酿
            if (rep >= 40) return 5;   // 珍藏
            if (rep >= 20) return 3;   // 量产（标准）
            return 1;                  // 桶酿（粗酿）
        }

        /// <summary>品质档中文名（日志用；口径同 WineHelper.GetWineQualityTier / CreateWineQualityFeature）。</summary>
        internal static string WineTierName(int tier)
        {
            switch (tier)
            {
                case 5: return "大师陈酿";
                case 4: return "珍藏";
                case 3: return "量产（标准）";
                case 2: return "家酿";
                case 1: return "桶酿（粗酿）";
                default: return "难以下咽";
            }
        }

        private static void GrantWine()
        {
            try
            {
                int rep = StoreReputation.GetLLReputation();
                int score = WineScoreForRep(rep);
                GameItem wine = WineHelper.CreateFinishedWineForDebug(score);
                if (wine == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 礼拜日：成品酒生成失败（score " + score + "）");
                    return;
                }

                var entry = EmporiumEntry.Instance;
                bool placed = false;
                // ⚠ 2026-11-21（玩家「十恶」：「礼拜日的酒在周日读档会消失」）：**前台（柜台外）根本不进存档**。
                // 反编译核实：`PlayerStore.SaveGame()`（PlayerStore.cs:878-888）只编码
                // main / back / hidden / showcase / sold / hireling / vendingMachine / vendingFountain /
                // trashcan / dossier / cassettePlayer，**没有前台**；`LoadGame()`（:1028-1041）也只还原这些。
                // 也就是说官方口径里前台＝「当前顾客的交易台」，不持久化，摆在上面读档必丢。
                // 现在改成先放**后柜**（`backInvinvElement`，进存档），放不下再进主物品栏。
                if (entry != null && entry.backInvinvElement != null)
                {
                    try { placed = GraphUtils.TryAcceptAll(entry.backInvinvElement, wine) == 0; } catch { }
                }
                if (!placed && entry != null && entry.invElement != null)
                {
                    try { placed = GraphUtils.TryAcceptAll(entry.invElement, wine) == 0; } catch { }
                }

                if (!placed)
                {
                    try { wine.Destroy(); } catch { }
                    Debug.LogWarning(Plugin.LogTag + " 礼拜日：后柜和主物品栏都放不下，这瓶酒没发出去");
                    return;
                }

                Debug.Log(Plugin.LogTag + " 礼拜日：收到一瓶葡萄酒（下城区声望 " + rep
                          + " → 品质分 " + score + " / 档 " + WineHelper.GetWineQualityTier(wine)
                          + "（" + WineTierName(WineHelper.GetWineQualityTier(wine)) + "））");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：发葡萄酒失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 礼拜日：食品救济站收购商必定上门
        /// <summary>
        /// owner 2026-11-27：「礼拜日总会有一名『食品救济站的收购商』上门」——就是半价收食品的那个。
        ///
        /// 反编译钉死：`StoreClientList.CreateFoodBankBuyer()`（StoreClientList.cs:3727-3760），
        ///   identifier = **`foodBankBuyer`**、`clientIntent = BUY`、
        ///   `onItemAddedToCounters` 里给 `ItemFeatureList.DiscountSell50()`（**半价收购**）。
        /// 原版它只是下城区随机池里权重 50 的一项（StoreClientList.cs:22），不保证出现。
        ///
        /// 做法（照 `FifthRepublic.QueueInspection` 那套）：礼拜日换天/开门时把它直接塞进客户队列，
        /// **每天一位、当天去重**（ModData `dsp_sunday_foodbank_day` + 队列里已有同 id 就不重复）；
        /// 非礼拜日完全不干预。不改 CSV、不改原版权重。
        /// </summary>
        internal static void EnsureFoodBankBuyer(string reason)
        {
            if (!Active) return;
            try
            {
                int today = Today;
                if (today < 0 || !IsSunday(today)) return;
                if (ModData.GetInt(FoodBankDayKey, -1) == today) return;   // 今天已经排过

                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (mgr == null) return;

                try
                {
                    if (mgr.clientStack != null)
                    {
                        foreach (var c in mgr.clientStack)
                        {
                            if (c != null && c.identifier == FoodBankIdentifier)
                            {
                                ModData.SetInt(FoodBankDayKey, today);
                                return;
                            }
                        }
                    }
                }
                catch { }

                var client = StoreClientList.CreateFoodBankBuyer();
                if (client == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 礼拜日：食品救济商生成失败（工厂返回 null，" + reason + "）");
                    return;
                }
                mgr.AddClient(client);
                ModData.SetInt(FoodBankDayKey, today);
                Debug.Log(Plugin.LogTag + " 礼拜日：食品救济站收购商已上门（半价收食品，" + reason + "，第 " + today + " 天）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：排食品救济商失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 顾客数：每天 +1 / 礼拜日 = 0
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class CustomerCountPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    int today = Today;
                    if (today < 0) return;

                    if (IsSunday(today))
                    {
                        __result = 0;      // 礼拜日：不再有普通顾客上门（+1 也不生效）
                        return;
                    }
                    __result += 1;         // 每天多一名顾客
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 换天：蒙福 ±7 / 发葡萄酒
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                Reconcile("换天");
                EnsureFoodBankBuyer("换天");
            }
        }
    }
}
