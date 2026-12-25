using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 无证经营（+1，红）：贸易委员会在首周就会出现。
    ///
    /// 原版口径（反编译 StoreClientManager.HandleAlwayClient 核实）：
    ///   · 第 24 天：导师上门提醒你去办「商业许可证」；
    ///   · 第 38 天起、每周 `dayCounter % 7 == 3`、且 `PlayerStore.hasBusinessPermit == false`
    ///     → 把 `StoreClientList.CreateBusinessPermit()` 放进队列。
    ///     那位就是**贸易委员会官员**（identifier `businessPermitOfficial`，
    ///     名字 key `name_trade_board_official`），`dismissable = false`、`nonShootable = true`，
    ///     谈话里卖你许可证（价格 = `Difficulty.Rules.vendorPermitFee`）。
    ///
    /// 我们把这整条时间线**提前 35 天**（38 → 3），owner 2026-11-24 定稿：
    ///   「原版第 38 天的挪到第三天」「后续数据也一样挪前」。
    /// 也就是原版在第 d 天发生的事，特性生效时改到第 d-35 天发生：
    ///   · 首次上门：38 → **3**，之后每 7 天（3、10、17、24、31、38、45…）。
    ///     相位仍是 `day % 7 == 3`，所以第 38 天起和原版同一天，靠 identifier 去重不会出两个人。
    ///   · 贿赂开始累加：45 → **10**（= 原版第一次累加日 45 减 35）。
    ///   · 每次累加额 `StoreClientList.GetBribeAmount()`：`RNG.ModuloWithCount(value, modulo)`
    ///     （RNG.cs:221-235）返回 **(商, 余数)**，所以 `Item1` 是**商**：
    ///     实际公式 = `25 + ⌊dayCounter / 7⌋ * 10`（**随周数单调增长**；原版第 45 天 = 85）。
    ///     提前 35 天（= 5 个 7 天周期）后，同一周数要 +5 ⇒ 每次累加额 = **原式 +50**
    ///     （等价写成「等价原版日期」：`25 + ⌊(day+35)/7⌋ * 10`）。
    ///   · 逃税犯罪值：原版 `CommitCrime("OPERATING_WITHOUT_LICENSE", item*20 + 50)`（StoreClientList.cs:4158-4159），
    ///     `item` 同样是**商** ⌊day/7⌋ ⇒ 提前 35 天（+5 周）本应补 `5*20 = 100` ⇒
    ///     所以现有 `CrimeValueShiftPatch` 的 **+100 是对的**（owner 未授权，保持现状不动）。
    /// </summary>
    internal static class Unlicensed
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkUnlicensed);

        /// <summary>贸易委员会定期上门的间隔（天）。</summary>
        internal const int PeriodicDays = 7;

        /// <summary>整条时间线提前的天数 = 原版首访日 38 − 我们的首访日。</summary>
        internal const int ShiftDays = VanillaFirstDay - OfficialDay;

        /// <summary>原版首次上门日（`StoreClientManager.HandleAlwayClient` 里写死的 38）。</summary>
        internal const int VanillaFirstDay = 38;

        /// <summary>原版开始累加贿赂的那一天（写死的 45），按同一偏移挪前。</summary>
        internal const int BribeStartDay = 45 - ShiftDays;
        /// <summary>上一次安排贸易委员会上门的日期（防止同一天重复安排）。</summary>
        private const string OfficialDayKey = "dsp_unlicensed_official_day";
        /// <summary>2026-12-25 摘除回滚：我们提前累加进 businessPermitBribeAmount 的总增量。</summary>
        private const string BribeAddedKey = "dsp_unlicensed_bribe_added";
        /// <summary>导师的警告是否已经提前来过（一局一次）。</summary>
        private const string MentorKey = "dsp_unlicensed_mentor";

        /// <summary>导师的警告：**第 2 天**（owner 定稿）。</summary>
        internal const int MentorDay = 2;
        /// <summary>
        /// 贸易委员会官员首访日 —— **第 3 天**（清单 L281，2026-12-20 最终权威）。
        ///
        /// 历史：2026-11-30 owner 曾改成第五天；2026-12-20 清单恢复为「第三天就会上门」，
        /// 所以这里回到 3，`ShiftDays` 随之变成 35。
        /// 后续相位跟着变：首访 3 起每 7 天（3、10、17、24、31…）。
        /// </summary>
        internal const int OfficialDay = 3;
        /// <summary>导师警告的最晚日期（首周内补放，防止玩家第 2 天没开店）。</summary>
        internal const int LatestDay = 7;

        private static bool Flag(string key)
        {
            try { return ModData.GetInt(key, 0) == 1; } catch { return false; }
        }

        private static void SetFlag(string key)
        {
            try { ModData.SetInt(key, 1); } catch { }
        }

        /// <summary>
        /// 原版第 24 天还会再排一次导师来提醒办证 —— 我们已经提前放过了，这里按 identifier 丢掉重复的那位。
        ///
        /// ⚠ 两个坑：
        ///   1) 原版加剧情客户用的是 `AddClient`（`HandleAlwayClient` 里 `AddClient(StoreClientListStory.CreateMentorPermit())`），
        ///      **不是** `TryAddClient`，所以 Prefix 必须挂在 `AddClient` 上才拦得到；
        ///   2) 第 38 天起每周的贸易委员会官员**故意不拦**：那是玩家补办证的唯一入口，
        ///      拦掉等于把这个负面特质的持续压力删空。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class DedupeMentorWarningPatch
        {
            private static bool Prefix(StoreClient __0)
            {
                if (!Active || __0 == null) return true;
                try
                {
                    if (__0.identifier == "mentor_permit" && Flag(MentorKey)) return false;
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleAlwayClient))]
        internal static class EarlyPermitOfficialPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    if (store.hasBusinessPermit) return;                 // 已经有证，不用催

                    int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (day < 1) return;

                    // ① 导师的警告：第 2 天（原版是第 24 天）
                    if (day >= MentorDay && day <= LatestDay && !Flag(MentorKey))
                    {
                        var mentor = StoreClientListStory.CreateMentorPermit();
                        if (mentor != null)
                        {
                            __instance.TryAddClient(mentor, noDuplicate: true);
                            SetFlag(MentorKey);
                            DiagSwitch.Log(Plugin.LogTag + " 无证经营：导师提前警告（第 " + day + " 天，原版第 24 天）");
                        }
                    }

                    // ② 贸易委员会官员：**自第 3 天起按周定期来**（owner 2026-11-24：
                    //    「原版第 38 天的挪到第三天」）。
                    //    节奏 = 第 3、10、17、24、31… 天；相位 = `day % 7 == 3`，和原版第 38 天起那套
                    //    完全同相，所以第 38 天之后同一天各排一次，靠 `TryAddClient(noDuplicate: true)`
                    //    按 identifier 去重，不会叠成两个人。
                    if (day >= OfficialDay)
                    {
                        int phase = (day - OfficialDay) % PeriodicDays;
                        if (phase == 0)
                        {
                            int lastDay = 0;
                            try { lastDay = ModData.GetInt(OfficialDayKey, 0); } catch { }
                            if (lastDay != day)
                            {
                                var official = StoreClientList.CreateBusinessPermit();
                                if (official != null)
                                {
                                    __instance.TryAddClient(official, noDuplicate: true);
                                    try { ModData.SetInt(OfficialDayKey, day); } catch { }

                                    // 贿赂累加：**每次官员上门日都累加**（原版第 45 天起就是每次上门日都累加、下限 10；
                                    //   我们把上门提前到第 3 天后必须同步提前累加，否则第 3 天余额为 0、
                                    //   第一次捐赠直接把余额打成负数判「已缴够」，第 10 天又被下限钳成 10
                                    //   —— 玩家太上九九八十一 2026-12-25：「第一次捐赠无效，第二次只算第一件」）。
                                    //   第 38 天（VanillaFirstDay）之后由原版那段自己累加，这里不再管。
                                    if (day < VanillaFirstDay)
                                    {
                                        try
                                        {
                                            var data = store.storeClientData;
                                            if (data != null)
                                            {
                                                int beforeBribe = data.businessPermitBribeAmount;
                                                data.businessPermitBribeAmount += StoreClientList.GetBribeAmount();
                                                if (data.businessPermitBribeAmount <= 10)
                                                {
                                                    data.businessPermitBribeAmount = 10;
                                                }
                                                // 2026-12-25 摘除回滚：累计我们提前加进去的实际增量（含 <=10 的保底）
                                                int deltaBribe = data.businessPermitBribeAmount - beforeBribe;
                                                if (deltaBribe > 0)
                                                {
                                                    try { ModData.SetInt(BribeAddedKey, ModData.GetInt(BribeAddedKey, 0) + deltaBribe); } catch { }
                                                }
                                                DiagSwitch.Log(Plugin.LogTag + " 无证经营：贿赂要求累加 → "
                                                          + data.businessPermitBribeAmount + "（第 " + day + " 天，原版第 "
                                                          + (day + ShiftDays) + " 天那次）");
                                            }
                                        }
                                        catch (Exception e)
                                        {
                                            Debug.LogWarning(Plugin.LogTag + " 无证经营：累加贿赂要求失败 " + e.Message);
                                        }
                                    }

                                    DiagSwitch.Log(Plugin.LogTag + " 无证经营：贸易委员会官员定期上门（第 " + day + " 天；之后每 "
                                              + PeriodicDays + " 天一次，原版第 38 天起）");
                                }
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 无证经营：安排贸易委员会失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 摘除回滚（2026-12-25 审计）：把「无证经营」提前上门时累计加进去的贿赂额从
        /// `storeClientData.businessPermitBribeAmount` 里减掉。只减我们记过账的增量；
        /// 玩家已经捐过一部分时最多减到 0（不制造负数，也不追回已付的钱）。不判 Active。
        /// </summary>
        internal static void RollbackBribeShift()
        {
            try
            {
                int added = ModData.GetInt(BribeAddedKey, 0);
                if (added <= 0) return;
                var store = PlayerStore.Instance;
                var data = store != null ? store.storeClientData : null;
                if (data == null) return;            // 存档数据没就绪：保留记录，下次（如有）再退
                int before = data.businessPermitBribeAmount;
                data.businessPermitBribeAmount = Math.Max(0, before - added);
                ModData.SetInt(BribeAddedKey, 0);
                DiagSwitch.Log(Plugin.LogTag + " 无证经营：特质已不在，贿赂要求 " + before + " → "
                          + data.businessPermitBribeAmount + "（退回提前累加的 " + added + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 无证经营：回滚提前累加的贿赂额失败 " + e.Message);
            }
        }

        // ⚠ 2026-11-26 修正（owner 报「该缴的钱被不符合原本意思抵扣」）：
        //   这里原本有一个 `BribeAmountShiftPatch`，给 `StoreClientList.GetBribeAmount()` **+50**，
        //   推断依据是「提前 35 天 = 少 5 个周 ⇒ 每次 +50」。**这个推断是错的**：
        //   `GetBribeAmount()`（StoreClientList.cs:4211-4215）实际是
        //       `25 + RNG.ModuloWithCount(StoreClient.Instance.dayCounter, 7).Item1 * 10`
        //   —— `day mod 7` 的**轮转值**（25/35/…/85 循环），不随周数单调增长。
        //   而提前量 35 ≡ 0 (mod 7)，所以 `(day+35) mod 7 == day mod 7` ⇒
        //   **提前 35 天后，同一天的贿赂额与原版那一天本来就相等，不需要任何补偿**。
        //   那个 +50 反而把「我们第 10~37 天的累加」和「原版第 45 天起它自己的累加」一起抬高了 50
        //   （这个 Postfix 是全局的），再叠加 `businessPermitBribeAmount -= (int)item.GetNegociatedValue()`
        //   的按物品协商价抵扣（StoreClientList.cs:4173-4179），玩家实际缴纳量级就偏离原版。
        //   现在补丁整段删除：金额 = 原版对应日期的原值。
        // ---------------------------------------------------------------- 贿赂累加额：按「等价原版日期」重算
        //
        // 证据（两条独立样本，语义无歧义）：
        //   · `RNG.ModuloWithCount`（RNG.cs:221-235）原文 `return (num, value)`，`num` 是 while 里减掉的
        //     `modulo` 个数 ⇒ **Item1 = ⌊value/modulo⌋（商）**，Item2 = 余数；
        //   · 原版 `PlayerStore.cs:4040-4046`（脏水追踪）：`var (num, tracker) = ModuloWithCount(tracker, 500)`
        //     然后 `CommitCrime("ENDANGERMENT", num * 20)` 且 `tracker = 余数` 写回 ——
        //     只有「num = 商」才说得通（余数写回才不会被清零、犯罪值才随凑够的 500 递增）。
        // owner 2026-11-26 更正：
        // `GetBribeAmount()` 用的是 `Item1` = **商** ⌊day/7⌋ ⇒ 公式 `25 + ⌊day/7⌋*10`，随周数单调增长。
        // 提前 35 天（35 = 5*7）后同一周数要 +5，所以等价写法是：
        //     等价原版日 = dayCounter + 35;  金额 = 25 + ⌊等价原版日 / 7⌋ * 10
        // （因为 35 是 7 的整数倍，`⌊(day+35)/7⌋ = ⌊day/7⌋ + 5`，数值上等于原先的「+50」，但不写魔法数。）
        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.GetBribeAmount))]
        internal static class BribeAmountVanillaDayPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (day < 0) return;
                    int equivalent = day + ShiftDays;          // 等价原版日期
                    __result = 25 + (equivalent / 7) * 10;     // 整型除 = ⌊…⌋
                    if (day % 7 == OfficialDay % 7)            // 相位跟首访日联动，别再硬编码 3
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 无证经营：贿赂额按等价原版日计（第 " + day + " 天 ≈ 原版第 "
                                  + equivalent + " 天 → " + __result + "）");
                    }
                }
                catch { }
            }
        }

        /// <summary>逃税犯罪值挪前：原版 `50 + 20*⌊day/7⌋` → 提前 35 天后 = **+100**（多 5 周 × 20）。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.CommitCrime))]
        internal static class CrimeValueShiftPatch
        {
            private const string CrimeId = "OPERATING_WITHOUT_LICENSE";

            private static void Prefix(string crimeID, ref int amount)
            {
                if (!Active || crimeID != CrimeId) return;
                try { amount += 100; } catch { }
            }
        }
    }
}
