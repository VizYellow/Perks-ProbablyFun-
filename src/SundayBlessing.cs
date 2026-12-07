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

        /// <summary>原版「幸运儿」特质 id（`StartingPerkList.cs:82` LUCKY；本地化 `perk_lucky_name`=幸运儿）。</summary>
        private const string LuckyPerkId = "lucky";

        /// <summary>「本档这份幸运儿是我们临时补的」标记——撤销时只认它，不会摘玩家自己的幸运儿。</summary>
        private const string LuckyGrantedKey = "dsp_sunday_lucky_granted";

        /// <summary>临时幸运儿的幸运加成，照抄原版 `StartingPerkContent.cs:81-84` 的 `luck += 15`。</summary>
        internal const int LuckyLuckBonus = 15;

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
                // 特质被移除（心灵重编程器 / 雄星壮志周中换掉）后，把还在生效的蒙福 / 临时幸运儿都收回。
                RevokeLuckyTemp(reason + "（特质已失效）");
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
                    GrantLuckyTemp(reason);          // owner 2026-11-27：礼拜日当天临时拥有「幸运儿」
                    if (!Blessed)
                    {
                        hd.luck += BlessLuck;
                        Blessed = true;
                        DiagSwitch.Log(Plugin.LogTag + " 礼拜日：蒙福生效，幸运 +" + BlessLuck + "（当前 " + hd.luck + "）");
                    }
                    if (WineDay != today)
                    {
                        GrantWine();
                        WineDay = today;
                    }
                }
                else
                {
                    RevokeLuckyTemp(reason);         // 离开礼拜日：撤掉临时「幸运儿」并把那 15 点还回去
                    if (Blessed)
                    {
                        hd.luck -= BlessLuck;
                        Blessed = false;
                        DiagSwitch.Log(Plugin.LogTag + " 礼拜日：蒙福结束，幸运 -" + BlessLuck + "（当前 " + hd.luck + "）");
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
                DiagSwitch.Log(Plugin.LogTag + " 礼拜日：" + reason + "，幸运 " + (delta >= 0 ? "+" : "") + delta + "（当前 " + hd.luck + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：调整幸运失败 " + e.Message);
            }
        }

        /// <summary>下城区声望 → 葡萄酒品质分（原版 `WineHelper.CreateFinishedWineForDebug` 的 score）。</summary>
        internal static int WineScoreForRep(int rep)
        {
            // owner 2026-11-27 亲自划的六档（每档都要用到）；档名以他给的原版品质名为准。
            // 反编译对照（WineHelper.GetWineQualityTier + ItemFeatureList.CreateWineQualityFeature）：
            //   score >= 6 → tier 5「琼浆玉液」；= 5 → tier 4「臻品窖藏」；>= 3 → tier 3「量产酒液」
            //   （**score 4 也算量产酒液**）；= 2 → tier 2「手工自酿」；= 1 → tier 1「粗桶劣酿」；
            //   <= 0 → tier 0「难以下咽」。所以「臻品窖藏」必须给 5、「琼浆玉液」给 ≥6，不能给 4。
            if (rep >= 80) return 6;    // 琼浆玉液
            if (rep >= 60) return 5;    // 臻品窖藏
            if (rep >= 40) return 3;    // 量产酒液
            if (rep >= 20) return 2;    // 手工自酿
            if (rep >= -20) return 1;   // 粗桶劣酿
            return 0;                   // 难以下咽（rep < -20）
        }

        /// <summary>品质档中文名（日志用，用 owner 2026-11-27 给的原版档名）。</summary>
        internal static string WineTierName(int tier)
        {
            switch (tier)
            {
                case 5: return "琼浆玉液";
                case 4: return "臻品窖藏";
                case 3: return "量产酒液";
                case 2: return "手工自酿";
                case 1: return "粗桶劣酿";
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
                    DiagSwitch.Warn(Plugin.LogTag + " 礼拜日：成品酒生成失败（score " + score + "）");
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
                    DiagSwitch.Warn(Plugin.LogTag + " 礼拜日：后柜和主物品栏都放不下，这瓶酒没发出去");
                    return;
                }

                DiagSwitch.Log(Plugin.LogTag + " 礼拜日：收到一瓶葡萄酒（下城区声望 " + rep
                          + " → 品质分 " + score + " / 档 " + WineHelper.GetWineQualityTier(wine)
                          + "（" + WineTierName(WineHelper.GetWineQualityTier(wine)) + "））");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：发葡萄酒失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 礼拜日：临时拥有「幸运儿」
        private static bool LuckyGranted
        {
            get { try { return ModData.GetBool(LuckyGrantedKey, false); } catch { return false; } }
            set { try { ModData.SetBool(LuckyGrantedKey, value); } catch { } }
        }

        /// <summary>玩家自己有没有选「幸运儿」（自选时我们全程不插手）。</summary>
        private static bool SelfHasLucky()
        {
            try
            {
                var list = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null;
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var sp = list[i];
                    if (sp != null && sp.id == LuckyPerkId) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 礼拜日「当天临时拥有幸运儿」（owner 2026-11-27 定稿）：
        ///   · 把原版 `lucky` 塞进 `PlayerStore.startingPerks`（界面/特质栏真显示「幸运儿」）；
        ///   · 同时手动 `healthData.luck += 15`，数值照抄 `StartingPerkContent.cs:81-84`
        ///     （那条只在**开局**跑一次，中途挂特质不会自己生效，所以必须手动补）；
        ///   · 幂等：`dsp_sunday_lucky_granted` 标记 + 同一天多次换天/读档只补一次；
        ///   · 玩家自选了幸运儿 ⇒ 直接跳过（不重复加、不重复补，撤销时也就不会摘他的）。
        /// </summary>
        private static void GrantLuckyTemp(string reason)
        {
            if (!Active) return;
            if (LuckyGranted) return;                       // 今天已经补过
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.startingPerks == null) return;

                if (SelfHasLucky())
                {
                    DiagSwitch.Log(Plugin.LogTag + " 礼拜日：玩家本来就选了「幸运儿」，不再重复给（" + reason + "）");
                    return;
                }

                var def = PerkDefs.Find(LuckyPerkId);
                if (def == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 礼拜日：找不到原版「幸运儿」定义（" + LuckyPerkId + "），本次没给成");
                    return;
                }

                if (!store.startingPerks.Contains(def)) store.startingPerks.Add(def);
                var hd = store.healthData;
                if (hd != null) hd.luck += LuckyLuckBonus;
                LuckyGranted = true;
                DiagSwitch.Log(Plugin.LogTag + " 礼拜日：临时拥有「幸运儿」，幸运 +" + LuckyLuckBonus
                          + "（" + reason + "，当前 " + (hd != null ? hd.luck : 0) + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：临时给「幸运儿」失败 " + e.Message);
            }
        }

        /// <summary>
        /// 离开礼拜日：只把**我们自己补的**那份撤掉（`dsp_sunday_lucky_granted` 标记说了算），
        /// 摘掉 `lucky` 并 `luck -= 15`；别的来源的运气一概不动。
        /// </summary>
        private static void RevokeLuckyTemp(string reason)
        {
            if (!LuckyGranted) return;
            LuckyGranted = false;
            try
            {
                var store = PlayerStore.Instance;
                if (store != null)
                {
                    if (store.startingPerks != null)
                    {
                        store.startingPerks.RemoveAll(sp => sp != null && sp.id == LuckyPerkId);
                    }
                    var hd = store.healthData;
                    if (hd != null) hd.luck -= LuckyLuckBonus;
                    DiagSwitch.Log(Plugin.LogTag + " 礼拜日：临时「幸运儿」已撤销，幸运 -" + LuckyLuckBonus
                              + "（" + reason + "，当前 " + (hd != null ? hd.luck : 0) + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：撤销临时「幸运儿」失败 " + e.Message);
            }
        }

        /// <summary>
        /// 互斥双向：原版 `Lucky()` 的 incompatiblePerks 只有 `unlucky`，运行期把 `dsp_sunday` 补进去，
        /// 这样在选牌界面两个方向都会互相置灰（我们自己那条在 `AddPerk` 里已带 `incompatible: {"lucky"}`）。
        /// </summary>
        internal static void EnsureVanillaExclusion()
        {
            try
            {
                if (StartingPerkList.Perks == null) StartingPerkList.InitStartingPerk();
                var perks = StartingPerkList.Perks;
                if (perks == null) return;
                for (int i = 0; i < perks.Count; i++)
                {
                    var p = perks[i];
                    if (p == null || p.id != LuckyPerkId) continue;
                    if (p.incompatiblePerks == null) p.incompatiblePerks = new System.Collections.Generic.List<string>();
                    if (!p.incompatiblePerks.Contains(StartingOptions.PerkSunday))
                    {
                        p.incompatiblePerks.Add(StartingOptions.PerkSunday);
                        DiagSwitch.Log(Plugin.LogTag + " 礼拜日：已在原版「幸运儿」上加互斥 " + StartingOptions.PerkSunday);
                    }
                    return;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 礼拜日：特质表里没找到原版「幸运儿」，互斥未补");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 礼拜日：补互斥失败 " + e.Message);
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
                    DiagSwitch.Warn(Plugin.LogTag + " 礼拜日：食品救济商生成失败（工厂返回 null，" + reason + "）");
                    return;
                }
                mgr.AddClient(client);
                ModData.SetInt(FoodBankDayKey, today);
                DiagSwitch.Log(Plugin.LogTag + " 礼拜日：食品救济站收购商已上门（半价收食品，" + reason + "，第 " + today + " 天）");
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
