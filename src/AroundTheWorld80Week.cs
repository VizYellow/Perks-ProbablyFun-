using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 80天环游地球 · **补演日程**（第 81~87 天）—— owner 2026-11-25 派活。
    ///
    /// 背景：`AroundTheWorld80.ApplyAtNewGame` 把 `StoreStation.dayCounter` 直接拨到 80，
    /// 于是原版所有「按精确天数触发」的剧情节点（天数落在 1..57）**全部落空**。
    /// 已补过的两批：
    ///   · georgio / lun / nellis → `AroundTheWorld80Story`（k = day - 80，每条线每天推进一步）；
    ///   · day 81 那批固定到访（清洁服务介绍 / 通缉犯4 / 维修工 / 拾荒将军）→ `AroundTheWorld80Intro`。
    ///
    /// 本模块补**两类欠账**（owner 12:5x 更正后的口径）：
    ///   · A 类（索耶 / 奥丁线）：地下交易所解锁（原版 day 25 那一条）；
    ///   · B 类（埃莉诺、塞尔皮科）：两条线按**每人每天最多上一次门**排进 81~87。
    ///
    /// 铁律：
    ///   · **同一个人每天最多只上一次门**；不同的人可以同一天到访（原版 day 10 本来就是四人一起来）；
    ///   · 先保证每个人自己的节点顺序（前一个没走完不跳下一个），其次才谈平摊；
    ///   · 每个节拍**仍保留原版前置条件**（已死 / 已被捕 / 已喂饱 / 完成标记…），不满足就跳过并记日志；
    ///   · 幂等：ModData 记「每条线已补到第几拍」，同一天重复调用/多次开门不会重复发；
    ///   · 只在「特质生效 + 跳过开场」时干预，其它存档一律走原版。
    ///
    /// ⚠ 为什么这里用 **Postfix 额外补**、而不是像 Story 那样 Prefix 吞掉原方法：
    ///   埃莉诺有一批「**相对状态天数**」的后期节点 —— `CanEleanorBailOfficerVisit(day)`
    ///   （`StoreClientData.cs:692`，拿 `day` 跟 `eleanorBailDay+1` 比）、`CanEleanorPlanVisit`
    ///   （:770，跟 `eleanorPlanDay` 比）、`CanEleanorConclusionVisit`（:801，`day >= eleanorChoiceDay+2`）
    ///   …… 这些要等玩家**后期**被抓 / 帮她 / 做选择之后才会触发。若 Prefix 直接 `return false`
    ///   吞掉 `CheckStoryLineEleanor`，这些后期节点就**永远**不会再出现（存档后期剧情断掉）。
    ///   而我们补演的窗口里，原版那些绝对天数判据（23/25/27/28/29/31…）本来就全都不成立（全部 < 81），
    ///   所以「原版照跑 + 我们额外补」既不会同一天冒出两拍，也不破坏后期节点。
    ///
    /// ⚠ 塞尔皮科：`SerpicoStoryline.HandleDay(manager, day)`（SerpicoStoryline.cs:93）是
    ///   **按传入 day 判定的纯函数**，所以每个节拍直接拿「原始天」重放一次单节点 —— 门槛
    ///   （`IsReported()`、`serpicoLetterDelivered`、`IsFed()`、`IsConcludingChoice`）**原样由原版判定**，
    ///   我们一个字都不用抄，也就不会抄错。
    /// </summary>
    internal static class AroundTheWorld80Week
    {
        internal const int FirstDay = 81;
        internal const int LastDay = 87;

        // 每条线各自的「已补到第几拍」（-1 = 一拍都还没补）。分开记，互不影响。
        private const string EleanorKey = "dsp_atw80_week_eleanor_v1";
        private const string SerpicoKey = "dsp_atw80_week_serpico_v1";
        private const string SawyerKey = "dsp_atw80_week_sawyer_v1";

        /// <summary>本局是不是该我们接管：特质生效 + 跳过开场。</summary>
        private static bool Active => AroundTheWorld80.Active && AroundTheWorld80.SkipIntro();

        /// <summary>今天还在不在补演窗口（第 81~87 天）。</summary>
        private static bool InWindow()
        {
            try
            {
                var st = StoreStation.Instance;
                if (st == null) return false;
                return st.dayCounter >= FirstDay && st.dayCounter <= LastDay;
            }
            catch { return false; }
        }

        /// <summary>
        /// 取「这条线接下来该跑的第几拍」：**下一条待补的**（不是「今天该第几拍」）。
        ///
        /// 为什么用「下一条待补」而不是 `dayCounter - 81`：玩家可能某天没开门（那天的拍就整拍丢掉），
        /// 用 `done + 1` 可以保证「顺序不跳、每拍都不丢、每天仍然只跑一拍」；
        /// 窗口边界由 `InWindow()` 兜住，所以最多只会补到第 87 天为止。
        /// </summary>
        private static int NextBeat(string key)
        {
            try { return ModData.GetInt(key, -1) + 1; }
            catch { return -1; }
        }

        private static void MarkBeat(string key, int beat)
        {
            try { ModData.SetInt(key, beat); } catch { }
        }

        private static StoreClientData Data()
        {
            try { return PlayerStore.Instance != null ? PlayerStore.Instance.storeClientData : null; }
            catch { return null; }
        }

        // ---------------------------------------------------------------- B 类：埃莉诺（5 拍）
        //
        // 原版节点（`StoreClientManager.CheckStoryLineEleanor` :1871 / `HandleEleanorUncleClient` :1934 /
        //           `HandleEleanorEarlyClient` :1942）：
        //   Intro      @ anchor(23)     纯天数，无状态门槛
        //   Eleanor2   @ anchor+2(25)   纯天数
        //   Eleanor3   @ anchor+4(27)   纯天数
        //   Uncle      @ anchor+5(28)   额外要求 !endlessMode
        //   Eleanor4   @ GetEleanorVisit4Day()(29)  额外要求 !endlessMode
        //   Eleanor5   @ GetEleanorVisit5Day()(31)  额外要求 eleanorHelpedTimes > 0 且 !eleanorArrested
        //   Bail/Freed/Plan/Scav/Drive/Threat/Choice/Conclusion —— 都是「相对状态天数」，
        //   原版逻辑照跑（玩家后期满足条件时自己会来），**不排进本周**。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckStoryLineEleanor))]
        internal static class EleanorWeekPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                if (!Active || __instance == null || !InWindow()) return;
                try
                {
                    var d = Data();
                    int beat = NextBeat(EleanorKey);
                    if (d != null && d.isEleanorDead)
                    {
                        // 原版开头就是「已死 → 只处理 leak 并 return」，我们这周没有可补的拍。
                        return;
                    }
                    switch (beat)
                    {
                        case 0:
                            __instance.AddClient(StoreClientUniqueList.EleanorIntro());
                            break;
                        case 1:
                            __instance.AddClient(StoreClientUniqueList.Eleanor2());
                            break;
                        case 2:
                            __instance.AddClient(StoreClientUniqueList.Eleanor3());
                            break;
                        case 3:
                            if (!PlayerStore.Instance.endlessMode)
                                __instance.AddClient(StoreClientUniqueList.CreateEleanorUncle());
                            else { Skip("埃莉诺·叔叔", "endlessMode"); return; }
                            break;
                        case 4:
                            if (!PlayerStore.Instance.endlessMode)
                                __instance.AddClient(StoreClientUniqueList.Eleanor4());
                            else { Skip("埃莉诺 4", "endlessMode"); return; }
                            break;
                        default:
                            return;   // 5 拍补完（Eleanor5 依赖 eleanorHelpedTimes>0，不硬做）
                    }
                    MarkBeat(EleanorKey, beat);
                    DiagSwitch.Log(Plugin.LogTag + " 80天补演：第 " + Day() + " 天 → 埃莉诺第 " + beat + " 拍（"
                              + EleanorBeatName(beat) + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 80天补演：埃莉诺第 " + NextBeat(EleanorKey) + " 拍失败 " + e.Message);
                }
            }
        }

        private static string EleanorBeatName(int beat)
        {
            switch (beat)
            {
                case 0: return "上门（Intro）";
                case 1: return "第二次（Eleanor2）";
                case 2: return "第三次（Eleanor3）";
                case 3: return "叔叔（Uncle）";
                case 4: return "第四次（Eleanor4）";
                default: return "?";
            }
        }

        // ---------------------------------------------------------------- B 类：塞尔皮科（7 拍）
        //
        // `SerpicoStoryline.HandleDay`（:93）里的节点（天数全部是链式推导，见 :50-82）：
        //   Serpico1 @ Serpico1Day(40) · Serpico3 @ Serpico3Day(42) · Serpico4 @ 43
        //   Serpico5 @ 45 · Serpico6 @ 46 · GeorgioLetter @ LetterDay(48)
        //   之后必须 `serpicoLetterDelivered` → `IsFed()` 才会继续：
        //   饿死新闻 @ OutcomeFoodDay(51) · OfficerReturn @ 52 · Serpico7 @ 54
        //   报纸事件 @ 55 · 结局 @ 57
        //
        // ⚠ 只排前 7 拍（1/3/4/5/6/信/officer）。后三个（Serpico7、报纸、结局）依赖
        //   `IsFed()`（玩家要在**喂食窗口**里凑够 2000 kcal）和 `serpicoDocumentChoice`，
        //   而喂食窗口本身也是绝对天数（`IsFoodWindowOpen` = 48..51 之间）—— 天数已过，喂不进去。
        //   这类「依赖外部事件顺序」的节点按 owner 口径**不硬做**，见 atw80-week 笔记的风险清单。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckStoryLineSerpico))]
        internal static class SerpicoWeekPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                if (!Active || __instance == null || !InWindow()) return;
                try
                {
                    int beat = NextBeat(SerpicoKey);
                    int day;
                    switch (beat)
                    {
                        case 0: day = SerpicoStoryline.Serpico1Day; break;
                        case 1: day = SerpicoStoryline.Serpico3Day; break;
                        case 2: day = SerpicoStoryline.Serpico4Day; break;
                        case 3: day = SerpicoStoryline.Serpico5Day; break;
                        case 4: day = SerpicoStoryline.Serpico6Day; break;
                        case 5: day = SerpicoStoryline.LetterDay; break;
                        case 6: day = SerpicoStoryline.OfficerDay; break;
                        default: return;
                    }
                    if (day < 0) { Skip("塞尔皮科第 " + beat + " 拍", "原版天数未定（" + day + "）"); return; }

                    // 用「原始天」重放单节点：门槛全部由原版 HandleDay 自己判（IsReported / 信 / IsFed）。
                    SerpicoStoryline.HandleDay(__instance, day);
                    MarkBeat(SerpicoKey, beat);
                    DiagSwitch.Log(Plugin.LogTag + " 80天补演：第 " + Day() + " 天 → 塞尔皮科第 " + beat + " 拍（原始天 "
                              + day + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 80天补演：塞尔皮科第 " + NextBeat(SerpicoKey) + " 拍失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- A 类：索耶 / 奥丁（1 拍）
        //
        // 原版入口（`StoreClientManager.HandleAlwayClient` :816-819）：
        //     dayCounter == 25 && !exchangeManager.isExchangeUnlocked && !storeClientData.isSawyerDead
        //       → AddClient(StoreClientListStory.CreateJanitorUndergroundExchangeIntroduction())
        //   （另有 `HandleSawyerCrewClient` :793 的 day==1 那一支，但它要求 `!skipIntro`；
        //     我们只在「跳过开场」时生效，所以那一支天然不适用。）
        //
        // 挂 `HandleAlwayClient` 的 **Postfix**（它一天里干很多别的事：房东批发、卢、屠夫、彩票、执照…），
        // 只在屁股后面追加我们这一拍，绝不吞掉原方法。
        //
        // ⚠ 没排进本周的 A 类节点（依赖外部事件顺序，owner 口径：不硬做）：
        //   · 屠夫委托 `CreateSawyerButcherOffer`（:861）→ 门槛 `CanSawyerOfferButcherHelp(day)` =
        //     `IsButcherHunting() && !isSawyerButcherOfferDone && butcherCleaverDay >= 0 && day >= butcherCleaverDay+1`，
        //     其中 `butcherCleaverDay` 要玩家先遇到屠夫（wanted2）才会被写上；
        //   · 奥丁后续 `wanted4Normal` → 由电话对话框 `PhoneDialogList.cs:569`
        //     `QueueFuturClient("wanted4Normal", 2)` 触发，是玩家点电话选项驱动的。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleAlwayClient))]
        internal static class SawyerWeekPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                if (!Active || __instance == null || !InWindow()) return;
                if (NextBeat(SawyerKey) > 0) return;   // 只有 1 拍，补完就不再进
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null || store.exchangeManager == null) return;
                    var d = Data();
                    if (d != null && d.isSawyerDead)
                    {
                        Skip("索耶·交易所解锁", "isSawyerDead");
                        MarkBeat(SawyerKey, 0);   // 已死就没得补了，别再每天重试
                        return;
                    }
                    if (store.exchangeManager.isExchangeUnlocked)
                    {
                        // 已经解锁过（例如别的途径）→ 不需要补，标记掉。
                        MarkBeat(SawyerKey, 0);
                        return;
                    }
                    __instance.AddClient(StoreClientListStory.CreateJanitorUndergroundExchangeIntroduction());
                    MarkBeat(SawyerKey, 0);
                    DiagSwitch.Log(Plugin.LogTag + " 80天补演：第 " + Day() + " 天 → 索耶/奥丁·地下交易所解锁");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 80天补演：索耶/奥丁那一拍失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 小工具

        // ---------------------------------------------------------------- 鉴定委员会（= 原版「鉴定行会」Appraisal Guild）
        //
        // 定位依据（0.46D 反编译）：这整套服务挂在 `PlayerStore.isAppraisalIntroduced` / `appraiserLevel`，
        // 客户由 `StoreClientListAppraisal` 造：
        //   · `CreateAppraisal1()`（StoreClientListAppraisal.cs:11）—— 首次上门的鉴定委员会；
        //   · `CreateAppraisalRandom()`（:31）—— 之后的日常客户；
        //   · `CreatePromotionOffer()`（:54）—— 升级邀约；
        //   意图枚举里也单列 `ClientIntent.APPRAISAL_SERVICE`（ClientIntent.cs:31），
        //   介绍置位见 `AppraisalRankHelper.cs:268`（`isAppraisalIntroduced = true`）。
        // ⚠ 80 天局把 `StoreStation.dayCounter` 直接拨到 80（AroundTheWorld80.ApplyAtNewGame），
        //   原版那场「介绍」事件永远走不到 ⇒ 玩家手里一堆违禁品卖不出去（owner 2026-11-27 拍板要补）。
        private const string AppraisalBoardKey = "dsp_atw80_appraisal_board_v1";

        // 2026-12-25 owner 定稿：「就应该让原版的事情生效 —— 在开始的那一天让这个鉴定行会的人
        //   过来，开始原版的这个剧情。」
        //
        // 以前的写法是直接置 `isAppraisalIntroduced = true` + `appraiserLevel = 1` +
        //   AddClient(CreateAppraisal1())：跳过了原版董事会对话（不发 cert1 / hand_guide /
        //   magnifier / 导师便条、不收 85×难度倍率的入会费），还会让原版
        //   `StoreShutterButton` 的 `ReissueLostCertificate()` 在第二天开门时凭空补一张证书
        //   （因为 appraiserLevel 被抬到 1，补出来的是 cert2）。
        //
        // 现在照原版 **skipIntro 路线**第 5 天那一条（`StoreClientManager.HandleSkipClient`
        //   的 `dayCounter == 5` 分支）做：在**开局那天（第 80 天）**把同一个鉴定行会董事会客户
        //   `StoreClientListStory.CreateStoryAppraisalBoard()` 请来，让玩家走原版对话 ——
        //   加入（付入会费 → 原版对话动作发 cert1/指南/放大镜/便条，并置 isAppraisalIntroduced）/
        //   拒绝 / 以后再说（原版会 QueueFuturClient("appraisalBoardIntro2", 7)）。
        //   加入后把证书摆进展示柜，原版 ShowcaseHelper 的「鉴定证书吸引鉴定客户」机制照常工作
        //   （不需要我们再补 CreateAppraisal1）。
        //
        // 时机：`GenerateClient()` 每次开门（`PlayerStore.OnShutterOpened`）都会调
        //   `HandleSkipClient()` —— 与第 5 天那条同一条管道，所以补它的 Postfix。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleSkipClient))]
        internal static class AppraisalGuildPatch
        {
            private static void Postfix(StoreClientManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    int day = Day();
                    if (day != AroundTheWorld80.StartDay) return;   // 只在开局那天（第 80 天）
                    var store = PlayerStore.Instance;
                    if (store == null || store.storeClientManager == null) return;
                    if (store.isAppraisalIntroduced) return;         // 已经入过会了
                    try { if (ModData.GetBool(AppraisalBoardKey, false)) return; } catch { }
                    __instance.AddClient(StoreClientListStory.CreateStoryAppraisalBoard());
                    try { ModData.SetBool(AppraisalBoardKey, true); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 80天补演：第 " + day + " 天 → 鉴定行会董事会（原版剧情、原版对话）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 80天补演：鉴定行会董事会补演失败 " + e.Message);
                }
            }
        }

        private static int Day()
        {
            try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; }
            catch { return -1; }
        }

        private static void Skip(string what, string why)
        {
            DiagSwitch.Log(Plugin.LogTag + " 80天补演：跳过「" + what + "」——前置条件不满足（" + why + "）");
        }
    }
}
