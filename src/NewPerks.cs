using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 这一批新增特质里"经济 / 身份"类的实现：
    ///   · 王尔德的人情：解锁王尔德电话 + 300 恩惠
    ///   · 房贷：开局背着 15000 的房贷
    ///   · 莫问来路：清掉所有赃物/违禁标签、盘查永不计入
    /// </summary>
    internal static class NewPerks
    {

        // ---------------------------------------------------------------- 王尔德的人情：解锁电话 + 300 恩惠
        internal const int WildFavorAmount = 300;

        internal static void GrantWildFavor()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                store.wildFavor += WildFavorAmount;

                // 和原版"解锁王尔德电话"同一写法（PlayerStore 里就有这段）
                var wild = StorePhoneClient.GetWildPhoneClient();
                if (wild != null)
                {
                    wild.phoneState = StorePhoneClient.PhoneState.Regular;
                    wild.dialedBefore = true;
                }
                DiagSwitch.Log(Plugin.LogTag + " 王尔德的人情：解锁王尔德电话，恩惠 +" + WildFavorAmount
                          + "（当前 " + store.wildFavor + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 王尔德的人情：失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 房贷：背着 6000 贷款买下店铺
        // owner 2026-11-16 拍板：债务回到 7000（6000 除 14 周除不尽、周供成了 429，owner 要整数）——
        // 期数仍是 14 周（= 原版 PlayerStore.LEGACY_MORTGAGE_WEEK_COUNT），7000 / 14 = 500 整除；
        // 描述仍是「开局以7000债务买下店铺。」+ 那一行「警告：极其困难的开局」。
        internal const int MortgageTotal = 7000;
        internal const int MortgageWeeks = 14;

        internal static void ApplyMortgage()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                // ✅ 2026-12-14 owner 定稿：「要改」——「第三新东京市」在身时房贷按房价翻倍口径变成 14000。
                //   依据：新东京的效果就是「房价翻倍」（`Tokyo3.BuyPriceMultiplier = 2`，
                //   Postfix 在 `PlayerStore.GetStoreBuyPrice()` 上，只翻基础价那一支）。
                //   房贷 7000 本就是「以 7000 债务买下店铺」，房价翻倍后同一口径就是 14000，
                //   期数仍 14 周，于是每周 500 → 1000。
                int total = MortgageTotal;
                bool tokyo = false;
                try { tokyo = StartingOptions.Has(StartingOptions.PerkTokyo3); } catch { }
                if (tokyo) total *= Tokyo3BuyPriceMultiplier;

                store.isPayingMortgage = true;
                store.IsPropertyPaid = false;
                store.mortgageTotalWeeks = MortgageWeeks;
                store.mortgageWeekLeft = MortgageWeeks;
                store.mortgageWeeklyPayment = Mathf.CeilToInt((float)total / MortgageWeeks);
                store.mortgageDownPaid = 0;
                store.IsMortgageOfferDeclined = true;

                DiagSwitch.Log(Plugin.LogTag + " 房贷：开局背负 " + total + "，每周支付 "
                          + store.mortgageWeeklyPayment + "，共 " + MortgageWeeks + " 周"
                          + (tokyo ? "（第三新东京市：房价翻倍口径 ×" + Tokyo3BuyPriceMultiplier + "）" : ""));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 房贷：设置失败 " + e.Message);
            }
        }

        /// <summary>与 `Tokyo3.BuyPriceMultiplier` 保持同一常数（那边是 private，这里复述并注明出处）。</summary>
        private const int Tokyo3BuyPriceMultiplier = 2;

        /// <summary>
        /// 2026-12-25 审计：特质被摘（保护性失忆 / 心灵重编程器）后房贷还在扣 ——
        /// `isPayingMortgage`、`mortgageWeeklyPayment` 等字段留在存档里，收债人每周照扣 500。
        /// 这里把房贷状态清干净（不改玩家已付的钱）。幂等。
        /// </summary>
        internal static void UndoMortgage()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                if (!store.isPayingMortgage && store.mortgageWeeklyPayment == 0) return;
                store.isPayingMortgage = false;
                store.mortgageWeekLeft = 0;
                store.mortgageWeeklyPayment = 0;
                store.mortgageTotalWeeks = 0;
                store.mortgageDownPaid = 0;
                // 2026-12-25 复核（L-2）：这三个也一并复位，否则摘除后原版房贷入口永远不会再出现
                store.IsMortgageOfferDeclined = false;
                store.mortgageInterestRateTaken = 0;
                store.propertyBoughtAt = 0;
                DiagSwitch.Log(Plugin.LogTag + " 房贷：特质已摘除，房贷状态已清空（不再每周扣款）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 房贷：撤销失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 莫问来路：清标签 + 免疫盘查
        internal static bool NoQuestionsActive => StartingOptions.Has(StartingOptions.PerkNoQuestions);

        internal static void ApplyCleanSlate()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                int cleaned = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    bool touched = false;

                    if (item.IsTag("STOLEN_TAG"))
                    {
                        item.DisableTag("STOLEN_TAG");
                        item.DisableTag("STOLEN_VALUE_INT");
                        touched = true;
                    }
                    try
                    {
                        if (ContrabandHelper.IsContraband(item))
                        {
                            ContrabandHelper.RemoveContrabandStatus(item);
                            touched = true;
                        }
                    }
                    catch { }
                    if (touched) cleaned++;
                }
                DiagSwitch.Log(Plugin.LogTag + " 莫问来路：已清除 " + cleaned + " 件物品的赃物/违禁标记");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 莫问来路：清标签失败 " + e.Message);
            }
        }

        /// <summary>
        /// 莫问来路的「源头拦截」。
        ///
        /// 玩家反馈（0.9.333）：「莫问来路在很多时候都不生效，小偷卖的东西仍然有赃物标签，
        /// 箱子开出来的物品仍然有禁品标签」。原因：以前只在开局/读档扫一遍**已有物品**，
        /// 之后新进来的货（小偷上门卖的、开箱开出来的）当然还是带标签的。
        /// 现在直接掐原版的两个「打标签」入口：特质开着就什么都不打。
        /// </summary>
        [HarmonyPatch(typeof(StolenHelper), nameof(StolenHelper.InitStolenItem))]
        internal static class NoStolenTagPatch
        {
            private static bool Prefix(GameItem item)
            {
                if (!NoQuestionsActive) return true;
                try
                {
                    // 已经带了的顺手抹掉（例如别处先打上再进来）
                    if (item != null && item.IsTag("STOLEN_TAG")) StolenHelper.RemoveStolenStatus(item);
                }
                catch { }
                return false;   // 不再打赃物标签
            }
        }

        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.InitContrabandItem), new[] { typeof(GameItem) })]
        internal static class NoContrabandTagPatch1
        {
            private static bool Prefix() { return !NoQuestionsActive; }
        }

        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.InitContrabandItem), new[] { typeof(GameItem), typeof(int) })]
        internal static class NoContrabandTagPatch2
        {
            private static bool Prefix() { return !NoQuestionsActive; }
        }

        /// <summary>赃物热度 / 刷新路径也可能把标签写回来 —— 这里事后兜一次。</summary>
        [HarmonyPatch(typeof(StolenHelper), nameof(StolenHelper.UpdateStolenItem))]
        internal static class NoStolenUpdatePatch
        {
            private static void Postfix(GameItem item)
            {
                if (!NoQuestionsActive || item == null) return;
                try { if (item.IsTag("STOLEN_TAG")) StolenHelper.RemoveStolenStatus(item); } catch { }
            }
        }

        // ---------------------------------------------------------------- 自建房：初始拥有房产，电费 / 清洁服务翻倍
        internal static void ApplySelfBuilt()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                // 2026-12-25 审计：摘除回滚要恢复原房租 —— 归零前先把 rentValue / startingRent 存进本存档
                // 的 ModData（只在没存过时存，重复调用不会拿 0 覆盖原值）。见 UndoSelfBuilt()。
                SaveSelfBuiltRent(store);

                // 房租归零（「初始拥有店铺」的实际效果），但**不写 IsPropertyPaid**。
                //
                // ⚠⚠ 这里踩过坑，别改回去（owner 2026-11-16 定稿，选了「房租 0」而不是「IsPropertyPaid=true」）：
                //   买断结局只有一条路 —— 房东对话里的「$ 买断」→ `BuyOutStore()` → `ExecuteGameOver("buyout")`
                //   （StoreClientList.cs:2687-2706）；而这个选项的开关 `CanBuyOutStore()` 要求 `!IsPropertyPaid`
                //   （PlayerStore.cs:3946-3953），且房东本人只在
                //   `GetRentDayCounter()==0 && !IsPropertyPaid` 分支里被排队（StoreClientManager.cs:510-543）。
                //   所以一旦开局写 `IsPropertyPaid = true`：房东永不上门、买断选项永不出现
                //   → 玩家 fallen.影 报的「自建房无法通关」原样复现（0.9.526 就是靠 CanBuyOutStore 补丁绕过它的，
                //   那个补丁 owner 已否掉）。房租是 0，玩家在房租日照常点「付房租」付 0 信用点即可，不吃亏。
                store.rentValue = 0;
                store.startingRent = 0;
                DiagSwitch.Log(Plugin.LogTag + " 自建房：房租归零（保留原版房租/买断流程，开局未标记 IsPropertyPaid）");

                // 王尔德开超科技**跟 IsPropertyPaid 无关**：`QueueStoreOwnedVisits()` 就是
                // `AddNextClient(CreateWildDeedVisit())`（PlayerStore.cs:3985-3988），乔·王尔德照常上门、照常送
                // joe_card（StoreClientListStory.cs:497-531）。**不发成就**：`OnStoreOwned()` 才会解锁
                // ACH_BUYOUT / ACH_RAG_TO_RICHES，所以这里只调 `QueueStoreOwnedVisits()`。
                EnsureWildDeedVisit("自建房开局");

                // 所有夜间服务费用翻倍（幂等：靠存档里的标记，只翻一次）
                EnsureServiceCosts();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 自建房：摘除回滚（2026-12-25 审计）
        // 背景：ApplySelfBuilt() 把 rentValue / startingRent 归零后没留原值；特质被「保护性失忆」或
        // 「心灵重编程器」摘掉后，这两个字段永远停在 0 ⇒ 永久免租。
        // 现在开局归零前先把原值存进本存档的 ModData，摘除时恢复；老存档没存值就退回原版初始房租。
        private const string SelfBuiltSavedRentKey = "dsp_selfbuilt_saved_rent";
        private const string SelfBuiltSavedStartingRentKey = "dsp_selfbuilt_saved_starting_rent";
        private const string SelfBuiltSavedTokyoScaledKey = "dsp_selfbuilt_saved_tokyo_scaled";
        private const string SelfBuiltUndoneKey = "dsp_selfbuilt_undone";
        private const int SelfBuiltMissingRent = int.MinValue;   // = ModData 内部缺失哨兵，不会与合法房租撞
        private const int SelfBuiltFallbackRent = 200;           // DifficultyRules.startingRent 默认值（DifficultyRules.cs:89）
        // 第三新东京市（Tokyo3.cs:33 / :44）的 private 常量，这里按同值复述（只用于异常并存时避免重复缩放）。
        private const string Tokyo3RentScaledKey = "dsp_tokyo_3_rent_scaled";
        private const float Tokyo3RentMultiplier = 1.5f;

        /// <summary>保存自建房归零前的房租（幂等：本局已存过就不覆盖，防止拿 0 把原值盖掉）。</summary>
        private static void SaveSelfBuiltRent(PlayerStore store)
        {
            try
            {
                if (store == null) return;
                if (ModData.GetInt(SelfBuiltSavedRentKey, SelfBuiltMissingRent) != SelfBuiltMissingRent) return;

                // 归零前两个值就已经是 0：多半是老版本已经归零过（没有存值键）——
                // 别把 0 当成「原值」存下来；留给 UndoSelfBuilt 的老存档分支按难度初始房租恢复。
                if (store.rentValue == 0 && store.startingRent == 0)
                {
                    // 本次「自建房生效」仍要允许摘除时走老存档分支恢复。
                    ModData.SetBool(SelfBuiltUndoneKey, false);
                    return;
                }

                ModData.SetInt(SelfBuiltSavedRentKey, store.rentValue);
                ModData.SetInt(SelfBuiltSavedStartingRentKey, store.startingRent);

                // 第三新东京市与自建房开局互斥（StartingOptions.cs:489-490），正常不会并存；
                // 老版本（互斥之前）/ 第三方强塞的档可能两个都有。记下存 rentValue 的这一刻 Tokyo3 的
                // ×1.5 是否已经落在房租上（它的标记是 private const，只能按字符串读），回滚时据此避免重复乘。
                bool tokyoScaled = false;
                try
                {
                    tokyoScaled = StartingOptions.Has(StartingOptions.PerkTokyo3)
                        && ModData.GetBool(Tokyo3RentScaledKey, false);
                }
                catch { }
                ModData.SetBool(SelfBuiltSavedTokyoScaledKey, tokyoScaled);

                // 新一轮「自建房生效」开始：清掉上一次已回滚的标记。
                ModData.SetBool(SelfBuiltUndoneKey, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：保存原房租失败 " + e.Message);
            }
        }

        /// <summary>清掉存值并标记「已回滚」（幂等用）。</summary>
        private static void ClearSavedSelfBuiltRent()
        {
            try
            {
                ModData.SetInt(SelfBuiltSavedRentKey, SelfBuiltMissingRent);
                ModData.SetInt(SelfBuiltSavedStartingRentKey, SelfBuiltMissingRent);
                ModData.SetBool(SelfBuiltSavedTokyoScaledKey, false);
                ModData.SetBool(SelfBuiltUndoneKey, true);
            }
            catch { }
        }

        /// <summary>
        /// 2026-12-25 审计：自建房被摘除后恢复原房租。
        ///   · 不判 Active：调用时特质已经不在（`StartingOptions.Has` 为 false）。
        ///   · 幂等：恢复后清掉存值并置「已回滚」；再调一次直接返回，不会把之后涨过的房租又改回去。
        ///   · 老存档（没有 `dsp_selfbuilt_saved_rent`）：按 `Difficulty.Rules.startingRent`（默认 200）恢复。
        ///     开局专精的 +40/+50（NewGameData.cs:196-198 / 208-210 / 246-248 / 363-365）、已经涨过的房租、
        ///     第三方 mod 的改动都拿不回来 —— 保守按基准值恢复（宁可少收，不凭空多收）。
        ///   · 已持有房产（IsPropertyPaid，例如点过「处理房产纠纷」）时不恢复：房租本来就该是 0。
        ///   · 不还原 temporaryRent（自建房期间每日归零，属于该特质的免租效果）。
        /// </summary>
        internal static void UndoSelfBuilt()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                int savedRent = ModData.GetInt(SelfBuiltSavedRentKey, SelfBuiltMissingRent);
                bool haveSaved = savedRent != SelfBuiltMissingRent;
                bool alreadyUndone = ModData.GetBool(SelfBuiltUndoneKey, false);

                // 幂等：上一轮已经回滚过，且没有新存的值 → 什么都不做。
                if (!haveSaved && alreadyUndone) return;

                // 已经拿到房产：房租就该是 0，不能恢复。只清存值/置标记（幂等）。
                if (store.IsPropertyPaid)
                {
                    ClearSavedSelfBuiltRent();
                    DiagSwitch.Log(Plugin.LogTag + " 自建房：特质已摘除，但已持有房产（IsPropertyPaid），房租保持 0");
                    return;
                }

                bool legacy = !haveSaved;
                if (legacy)
                {
                    // 老存档没有存值。只有 startingRent 仍被归零过才动手；否则说明开局效果没跑过 / 已恢复过。
                    if (store.startingRent != 0)
                    {
                        ClearSavedSelfBuiltRent();
                        return;
                    }
                    int baseRent = SelfBuiltFallbackRent;
                    try
                    {
                        int r = Difficulty.Rules.startingRent;
                        if (r >= 0) baseRent = r;   // 自定义难度可调初始房租（CustomDifficulty.cs:589-591）
                    }
                    catch { }
                    savedRent = baseRent;
                }

                int savedStartingRent = ModData.GetInt(SelfBuiltSavedStartingRentKey, SelfBuiltMissingRent);
                if (savedStartingRent == SelfBuiltMissingRent) savedStartingRent = savedRent;

                // 第三新东京市联动：只有「现在它的已缩放标记为真、而存 rentValue 那一刻还没乘上」才补乘 1.5
                // （开局时 Tokyo3.EnsureRentScaled 会对已经被自建房清零的 rentValue 乘 1.5 ⇒ 0 还是 0，但标记已置真）。
                // Tokyo3 只缩放 rentValue，不动 startingRent —— 所以只乘 savedRent。
                try
                {
                    if (StartingOptions.Has(StartingOptions.PerkTokyo3)
                        && ModData.GetBool(Tokyo3RentScaledKey, false)
                        && !ModData.GetBool(SelfBuiltSavedTokyoScaledKey, false))
                    {
                        savedRent = (int)Math.Round(savedRent * Tokyo3RentMultiplier);
                    }
                }
                catch { }

                bool changed = store.rentValue != savedRent || store.startingRent != savedStartingRent;
                store.rentValue = savedRent;
                store.startingRent = savedStartingRent;

                ClearSavedSelfBuiltRent();

                if (changed)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 自建房：特质已摘除，房租已恢复 rentValue=" + store.rentValue
                              + " startingRent=" + store.startingRent
                              + (legacy ? "（老存档无原值，按原版初始房租恢复）" : "（按开局保存的原值恢复）"));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：撤销失败 " + e.Message);
            }
        }

        /// <summary>
        /// 自建房专用：让乔·王尔德（joe_wild）把玩家当成「买过房子」，从而开启超科技相关内容。
        ///
        /// owner 2026-11-16 定稿（选 A：房租 0，不写 IsPropertyPaid）：
        ///   · 「初始拥有店铺」用**房租 0** 表达，`IsPropertyPaid` 保持 false —— 房东照常上门、
        ///     买断结局照常可触发（否则就是「自建房无法通关」，见 `ApplySelfBuilt()` 里的长注释）；
        ///   · **不发成就** —— 不能调 `OnStoreOwned()`（它会解锁 ACH_BUYOUT / ACH_RAG_TO_RICHES 等），
        ///     只调它的最后一步 `QueueStoreOwnedVisits()`；
        ///   · 这条路跟 `IsPropertyPaid` 完全无关，所以两条需求可以同时满足。
        /// 效果：乔·王尔德照常上门，把玩家当成「已经买过房子」，开启超科技线。
        ///
        /// 幂等 / 只来一次：靠**原版的到访计数** + 一局一次的可持久化标记，不再靠「店里有没有名片」。
        ///
        /// ⚠ 2026-11-18 修（管理员报「自建房导致王哥每天来推销一次超科技，玩家攒了 20 张王哥名片」）：
        ///   老实现的两个判据都不可靠 ——
        ///     ① `HaveItem("joe_card")`：`EmporiumEntry.GetAllItems()`（EmporiumEntry.cs:1405-1445）
        ///        只扫店里那 10 个容器（inv / back / front / doc / showcase / trash / hidden /
        ///        afterhour / 售水机 / 售货机）里的子孙；玩家把名片**带在身上或塞进别处**就永远扫不到；
        ///     ② `clientStack`：他一到场就被 `GetNextClient()` 从队列里拿走
        ///        （PlayerStore.cs:1334-1343 `clientStack.RemoveAt(0)`），而且这个 List 是
        ///        `[ES3NonSerializable]`（StoreClientManager.cs:7-8，**不进存档**），读档后永远是空的。
        ///   于是每次「开门」都判成「还没排过」→ 再排一张 → 他第二天又来；每来一次，
        ///   `CreateWildDeedVisit` 的收尾（StoreClientListStory.cs:522-529）发现店里没名片就再发一张
        ///   → 名片越攒越多（玩家报的 20 张就是这么来的）。
        ///
        ///   原版**没有**任何「每天排一次王尔德」的日常调度：`QueueStoreOwnedVisits()`
        ///   （PlayerStore.cs:3985-3988）只被 `OnStoreOwned()`（:3975-3983）调用，而 `OnStoreOwned()`
        ///   只有 `BuyOutStore()`（:3964-3973）和 `OnMortgagePaidOff()`（:4005-4011）两条路；
        ///   日常 `CheckRentDay()`（StoreClientManager.cs:508-553）里跟`IsPropertyPaid`有关的只有
        ///   房东 / 高利贷 / 商人，**和乔·王尔德毫无关系**。所以「每天来」完全是本方法的锅。
        ///
        /// 现在按这个顺序判（每条都写日志，玩家日志里能直接看出是哪一条拦下的）：
        ///   ⓐ 一局一次标记（`ModData`，写进存档）已置位 → 清掉队列里多排的、返回；
        ///   ⓑ 店里已经有名片 → 置位标记、清队列、返回；
        ///   ⓒ 原版到访计数 `permanentClientTracker["wild_deed_visit"]`：每到场一次 +1
        ///      （`TrackClientVisit`，StoreClientManager.cs:1244-1258；这个字典**会进存档**，
        ///      只有 clientStack / chemicalFeedbackStack 标了 ES3NonSerializable）；
        ///      计数 ≥ 2，或计数 ≥ 1 且已经补排过一次 → 认定「来过了」，置位标记、清队列、返回；
        ///      计数 == 1 且没补排过 → 放行**一次**补排（玩家在他开口前退出/读档时名片会丢，给一次机会）；
        ///   ⓓ 队列里已有一张 → 只留一张、把以前攒下的重复清掉，返回；
        ///   ⓔ 他正站在店里（已经离开队列）→ 返回；
        ///   ⓕ 都没有 → 排一张。
        /// 最坏情况：多来一次、多发一张名片（ⓒ 那一次补排），绝不会再无限增长。
        /// </summary>
        internal static void EnsureWildDeedVisit(string reason)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;
                var store = PlayerStore.Instance;
                if (store == null || store.storeClientManager == null) return;

                var mgr = store.storeClientManager;
                var stack = mgr.clientStack;
                int queued = CountQueuedWildDeedVisits(stack);

                // ⓐ 这一局已经确认来过了
                if (ModData.GetBool(WildDeedDoneKey, false))
                {
                    int dropped = PurgeQueuedWildDeedVisits(stack, keepFirst: false);
                    if (dropped > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 自建房：王尔德本局已确认来过，清掉队列里多排的 "
                                  + dropped + " 张（" + reason + "）");
                    }
                    return;
                }

                // ⓑ 店里已经有名片（他来过，卡还在店里）
                var entry = EmporiumEntry.Instance;
                if (entry != null && entry.HaveItem(WildDeedCardId, ownedOnly: false))
                {
                    ModData.SetBool(WildDeedDoneKey, true);
                    int dropped = PurgeQueuedWildDeedVisits(stack, keepFirst: false);
                    DiagSwitch.Log(Plugin.LogTag + " 自建房：店里已有王尔德名片 → 认定来过，置位标记（"
                              + reason + "）；清掉队列里多排的 " + dropped + " 张");
                    return;
                }

                // ⓒ 原版到访计数（进存档）
                int visits = 0;
                try
                {
                    if (mgr.permanentClientTracker != null)
                    {
                        mgr.permanentClientTracker.TryGetValue(WildDeedVisitId, out visits);
                    }
                }
                catch { }
                int retries = ModData.GetInt(WildDeedRetryKey, 0);

                if (visits >= 1 && (visits >= 2 || retries >= 1))
                {
                    ModData.SetBool(WildDeedDoneKey, true);
                    int dropped = PurgeQueuedWildDeedVisits(stack, keepFirst: false);
                    DiagSwitch.Log(Plugin.LogTag + " 自建房：王尔德已到场过 " + visits + " 次（补排过 "
                              + retries + " 次）→ 不再排（" + reason + "）；清掉队列里多排的 "
                              + dropped + " 张");
                    return;
                }

                // ⓓ 队列里已经排着了：只留一张，把重复的清掉
                if (queued > 0)
                {
                    int dropped = PurgeQueuedWildDeedVisits(stack, keepFirst: true);
                    if (dropped > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 自建房：队列里已有王尔德，清掉多排的 "
                                  + dropped + " 张，只留一张（" + reason + "，到场次数 " + visits + "）");
                    }
                    return;
                }

                // ⓔ 他正站在店里（已经离开队列，属于「排过了」）
                try
                {
                    var cur = store.currentClientInstance;
                    var curBp = cur != null ? cur.GetClientBlueprint() : null;
                    if (curBp != null && WildDeedVisitId.Equals(curBp.identifier))
                    {
                        return;
                    }
                }
                catch { }

                // ⓕ 排一张（如果他已经来过 1 次但名片没到手，这一排就是唯一一次补排）
                if (visits >= 1) ModData.SetInt(WildDeedRetryKey, retries + 1);
                store.QueueStoreOwnedVisits();
                DiagSwitch.Log(Plugin.LogTag + " 自建房：已排乔·王尔德上门（把玩家当成买过房子，开启超科技线）（"
                          + reason + "；此前到场 " + visits + " 次，补排 " + retries + " 次）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：排王尔德失败 " + e.Message);
            }
        }

        /// <summary>队列里有几张 `wild_deed_visit`（`clientStack` 可能为 null）。</summary>
        private static int CountQueuedWildDeedVisits(List<StoreClient> stack)
        {
            if (stack == null) return 0;
            int n = 0;
            for (int i = 0; i < stack.Count; i++)
            {
                var c = stack[i];
                if (c != null && WildDeedVisitId.Equals(c.identifier)) n++;
            }
            return n;
        }

        /// <summary>
        /// 清掉队列里的 `wild_deed_visit`：`keepFirst == true` 时只留第一张，否则全清。
        /// 返回清掉的张数。`[ES3NonSerializable]` 的 List 只能原地删，不能换成新 List
        /// （游戏别处持有同一个引用）。
        /// </summary>
        private static int PurgeQueuedWildDeedVisits(List<StoreClient> stack, bool keepFirst)
        {
            if (stack == null) return 0;

            int keepIndex = -1;
            if (keepFirst)
            {
                for (int i = 0; i < stack.Count; i++)
                {
                    var c0 = stack[i];
                    if (c0 != null && WildDeedVisitId.Equals(c0.identifier)) { keepIndex = i; break; }
                }
            }

            int dropped = 0;
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                if (i == keepIndex) continue;
                var c = stack[i];
                if (c == null || !WildDeedVisitId.Equals(c.identifier)) continue;
                stack.RemoveAt(i);
                dropped++;
            }
            return dropped;
        }

        /// <summary>
        /// 到访完成时置位「来过」标记。
        ///
        /// `CreateWildDeedVisit` 的收尾（StoreClientListStory.cs:522-529）先发名片、再
        /// `DismissCurrentClient()`；后者开头就把刚离开的顾客记进 `PlayerStore.lastVisitedClient`
        /// （PlayerStore.cs:1631），所以放在后置里能认出「刚走的是王尔德」，并且此时名片已经落到
        /// 前台（`frontInvinvElement`）里了 —— 双重确认（是王尔德 + 店里确实有卡）才置位，
        /// 玩家中途退出/读档导致卡没发出去时不会被误判成「来过了」。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class WildDeedVisitDonePatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    var last = store.lastVisitedClient;
                    var bp = last != null ? last.GetClientBlueprint() : null;
                    if (bp == null || !WildDeedVisitId.Equals(bp.identifier)) return;

                    var entry = EmporiumEntry.Instance;
                    if (entry == null || !entry.HaveItem(WildDeedCardId, ownedOnly: false)) return;

                    if (ModData.GetBool(WildDeedDoneKey, false)) return;
                    ModData.SetBool(WildDeedDoneKey, true);
                }
                catch { }
            }
        }

        /// <summary>
        /// 自建房买断价基础值 = **2000**，按 `SelfBuiltCostFactor()` 的同一难度系数放大
        /// （owner 2026-12-21 中午定稿：舒适/标准 2000、困难 3000、挑战 4000）：
        ///   系数 → 舒适 1 / 标准 1 / 困难 1.5 / 挑战 2 ⇒ 2000 / 2000 / 3000 / 4000。
        ///
        /// 为什么要在 `GetStoreBuyPrice()` 上动：买断结局那一笔钱就是它算的 ——
        /// `CanBuyOutStore()`（PlayerStore.cs:3946-3953）比现金、`BuyOutStore()`（:3964-3973）扣款、
        /// 房东对白的报价（StoreClientList.cs:2629）全都读这个值。店铺本来就是你的，
        /// 所以不该按原版 12000/24000/36000 的「买下整间店」口径收钱。
        ///
        /// ⚠ 只改「总价」这条（`applyDownPayment == false`）。房贷那条分支不要拦：
        /// 原版里 `GetStoreBuyPrice(applyDownPayment: true)` 的实现是 `GetStoreBuyPrice() - GetMortgageDownPayment()`，
        /// 内层那次调用也会走这个后置 → 拿到 2000×难度系数，外层再减首付（同样按折后总价算）
        /// 三个数天然自洽。要是连外层一起盖成 2000，房贷面板就会自相矛盾。
        /// </summary>
        internal const int SelfBuiltBuyPriceBase = 2000;
        internal static int SelfBuiltBuyPrice() => SelfBuiltScaled(SelfBuiltBuyPriceBase);

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetStoreBuyPrice))]
        internal static class SelfBuiltBuyPricePatch
        {
            private static void Postfix(bool applyDownPayment, ref int __result)
            {
                if (applyDownPayment) return;
                if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) __result = SelfBuiltBuyPrice();
            }
        }

        // ---------------------------------------------------------------- 自建房：房东对话里的「处理房产纠纷（2000）」
        /// <summary>
        /// 给「房东」类客户追加同一个选项：花 2000 信用点处理房产纠纷，拿到房产证
        /// （`IsPropertyPaid = true`），房租从此不用交，**不结束本局**（原版「买断」是结局，留着不动）。
        ///
        /// 挂 `CreateLandlordClient`（收租日房东）与 `CreateLandlordVendingMachineClient`（贩卖机推销房东）
        /// 两个后置：客户对象一造出来，我们就往它的 `mainDialogue` 里塞选项
        /// （`Dialogue.AddChoice(item, name, desc, nextDialogue, action, enabled)`，Dialogue.cs:58）。
        ///
        /// ⚠ 2026-11-20 修了两个坑（玩家实测反馈）：
        ///   1) 现金不足时原来是**静默 return**：玩家点了没任何反应，还以为已经付了 2000。现在明确提示。
        ///   2) 贩卖机推销房东（第 43/57/71/85 天）原本**没有**这个 2000 选项 —— 自建房玩家想办证
        ///      只能等收租日（每 7 天）的房东，遇到贩卖机房东时干瞪眼。现在两个房东都能办。
        ///   · 2026-12-21：基础费 2000 也按 `SelfBuiltCostFactor()` 放大 ⇒ 2000 / 2000 / 3000 / 4000。
        /// </summary>
        internal const int SelfBuiltDisputeCostBase = 2000;
        internal static int SelfBuiltDisputeCost() => SelfBuiltScaled(SelfBuiltDisputeCostBase);

        private static void AddDisputeChoice(StoreClient client, string reason)
        {
            try
            {
                if (client == null) return;
                if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;
                var store = PlayerStore.Instance;
                if (store == null || store.IsPropertyPaid) return;

                // ⚠ 2026-11-21 修（玩家 LEMOON 报软锁）：选项必须挂到对话链的**最后一格**，
                //   不能直接挂 `mainDialogue`。
                //   · 收租日房东（CreateLandlordClient）`mainDialogue` 是单格（nextDialogue==null），
                //     挂 mainDialogue 没问题；
                //   · 贩卖机房东（CreateLandlordVendingMachineClient）`mainDialogue` 是
                //     「提议1 → 2 → 3 → lastLine」的长链，真正的选择在 lastLine 里。
                //     之前挂到 mainDialogue（第一格）→ 第一格就有 choices，对话系统直接进选择分支，
                //     后面 2/3/lastLine 永远走不到；现金不足时 2000 选项又灰着 → 只能卡死。
                var host = client.mainDialogue;
                while (host.nextDialogue != null) host = host.nextDialogue;

                // ⚠ 2026-11-29 P0 软锁修复（玩家 Snake-Eating Eater of Eating，线上 0.9.790 仍复现）：
                //   贩卖机房东（CreateLandlordVendingMachineClient）的 lastLine 带 `startAction`，
                //   原版 3 个选项是在 startAction 里**进节点时才加**的（StoreClientList.cs:2733-2772），
                //   而我们这条在 Postfix 里一次性 AddChoice —— 若玩家反复进出该节点，原版 startAction
                //   会重复 AddChoice，choices 越堆越多；DisplayChoice()（DialogUIManager.cs:486-495）
                //   按 `dialogChoiceBubbles[i]` 索引（prefab 固定槽位数），越界即异常、选项全不出，
                //   配合 `dismissable=false` 就是软锁。
                //   修法：把我们的选项挂到 startAction 链的**最后**（包住原版 startAction），
                //   这样原版每次重跑只加它自己的 3 个，我们的永远只有 1 个，总数恒定 ≤4。
                Dialogue last = host;
                Action prevStart = last.startAction;
                last.startAction = delegate
                {
                    try { if (prevStart != null) prevStart(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建房：原版 startAction 失败 " + e.Message); }
                    AddChoiceOnce(last);
                };
                // 若该节点没有 startAction（收租日房东 mainDialogue 单格就是这种情况），直接加一次
                if (prevStart == null) AddChoiceOnce(last);
                return;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：加房东纠纷选项失败（" + reason + "）" + e.Message);
            }
        }

        /// <summary>纠纷选项的图标物品 id（已在 OnModItemDirectoryInit 里注册，见 RegisterDisputeIcon）。</summary>
        internal const string DisputeIconId = "dsp_selfbuilt_dispute";

        /// <summary>注册纠纷选项图标物品（方案 B，照 HydroQuestion.OnItemDirectoryInit 抄）：空壳物品即可，
        /// 对话选项里 TransformItemChoice 只清 state/effects，不碰贴图。注册失败时 AddChoiceOnce 会回退 deed。</summary>
        internal static void OnItemDirectoryInit(ModItemDirectory dir)
        {
            try
            {
                if (dir == null) return;
                if (DirectoryMaster.GetFactory<GameItem>(DisputeIconId) == null)
                    dir.Add(DisputeIconId, delegate
                    {
                        var it = ItemDirectory.CreateEmptyItem(DisputeIconId);
                        try { it.SetSpriteAndShape("Items/itematlas", "deed"); } catch { }
                        return it;
                    });
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建房：注册纠纷图标失败 " + e.Message); }
        }

        /// <summary>往节点加纠纷选项，但同一节点只加一次（靠节点自身 choices 里是否已存在同名项判断，幂等）。</summary>
        private static void AddChoiceOnce(Dialogue host)
        {
            try
            {
                if (host == null) return;
                // 幂等判据：注册成功的 marker 或兜底 deed 任一命中都算已加过
                // （回退 deed 时 icon.identifier=="deed"≠marker，不放宽判据会重复加选项）
                foreach (var c in host.choices)
                {
                    if (c.Item1 != null
                        && (c.Item1.identifier == DisputeIconId || c.Item1.identifier == "deed"))
                        return;   // 已加过
                }
                var store = PlayerStore.Instance;
                if (store == null || store.IsPropertyPaid) return;
                if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;

                var done = new Dialogue();
                try { done.SetText("PLAYER", Txt.Get("dsp_selfbuilt_dispute_paid").Replace("{0}", SelfBuiltDisputeCost().ToString())); } catch { }

                // 2026-11-29：marker 必须是注册过的物品 id（未注册时 DirectoryMaster.Item 返回 null，
                //   AddChoice 直接静默跳过、选项永不显示）。注册失败时兜底用原版 deed。
                var icon = DirectoryMaster.Item(DisputeIconId);
                if (icon == null) icon = DirectoryMaster.Item("deed");
                host.AddChoice(
                    icon,
                    Txt.Get("dsp_selfbuilt_dispute_choice").Replace("{0}", SelfBuiltDisputeCost().ToString()),
                    "",
                    done,
                    delegate
                    {
                        try
                        {
                            var s2 = PlayerStore.Instance;
                            if (s2 == null || s2.IsPropertyPaid) return;
                            int disputeCost = SelfBuiltDisputeCost();
                            if (s2.playerCash < disputeCost)
                            {
                                try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_selfbuilt_dispute_poor").Replace("{0}", disputeCost.ToString())); } catch { }
                                DiagSwitch.Log(Plugin.LogTag + " 自建房：现金不足（" + s2.playerCash + " < "
                                          + disputeCost + "），未付款");
                                return;
                            }
                            s2.playerCash -= disputeCost;
                            s2.IsPropertyPaid = true;
                            s2.rentValue = 0;
                            s2.startingRent = 0;
                            s2.temporaryRent = 0;
                            try { s2.AddDirectSellingItemToTableMiddle(DirectoryMaster.Item("deed"), isOwend: true); }
                            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建房：发放房产证失败 " + e.Message); }
                            DiagSwitch.Log(Plugin.LogTag + " 自建房：支付 " + disputeCost
                                      + " 处理房产纠纷 → 已持有房产（IsPropertyPaid=true）+ 房产证已放到中间柜台，本局继续");
                            try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 自建房：处理房产纠纷失败 " + e.Message);
                        }
                    },
                    () =>
                    {
                        try
                        {
                            var s3 = PlayerStore.Instance;
                            return s3 != null && !s3.IsPropertyPaid && s3.playerCash >= SelfBuiltDisputeCost();
                        }
                        catch { return false; }
                    });
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 自建房：AddChoiceOnce 失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.CreateLandlordClient))]
        internal static class LandlordDisputeChoicePatch
        {
            private static void Postfix(StoreClient __result) => AddDisputeChoice(__result, "收租日房东");
        }

        // 2026-11-29 P0 软锁：贩卖机房东的 Patch 整个删掉（方案 C）。
        //   真机制（2026-11-29 审计最终定性，修正了此前「共享 $ 实例被改名」的错误说法）：
        //   原版 CreateLandlordVendingMachineClient 的 lastLine 选项是在 startAction 里**动态 AddChoice**
        //   （StoreClientList.cs:2733-2772），且**没有 areChoicesAdded 幂等保护**
        //   （对照收租日房东 CreateLandlordClient:2631-2636 是有这个守卫的）。
        //   于是每次进 lastLine 都会再 AddChoice 一轮，choices 数量随进出次数累加；
        //   而 DialogUIManager.DisplayChoice()（:486-495）按 choices.Count 索引 Inspector 固定长度的
        //   dialogChoiceBubbles 列表 —— 超过槽位数就抛异常、选项一个都不显示，
        //   配合 dismissable=false（:2721）就是软锁。我们的第 4 个选项只是放大了触发概率，
        //   原版自身也有这个隐患。
        //   取舍：收租日房东（CreateLandlordClient，每 7 天必来）仍然可以办证，不差贩卖机房东这条。

        /// <summary>原版那两个标识符（StoreClientListStory.cs:500 / 524），改错就静默失效。</summary>
        private const string WildDeedVisitId = "wild_deed_visit";
        private const string WildDeedCardId = "joe_card";

        // 2026-11-18：一局一次的两个 mod 标记（写在存档里，和存档一起走）
        //   · WildDeedDoneKey  = 已经确认王尔德来过（名片到手）
        //   · WildDeedRetryKey = 他已经到场过 1 次但名片没到手，放过几次补排
        private const string WildDeedDoneKey = "dsp_wild_deed_done";
        private const string WildDeedRetryKey = "dsp_wild_deed_retry";

        // 夜间服务费用翻倍（owner：自建房 = 「所有夜间服务费用翻倍」，不再只算电费/清洁）
        //
        // ⚠ 不能在 StoreService.InitService() 里做：PlayerStore.StartNewGame() 的顺序是
        //     storeService = StoreService.InitService();   // 814 行
        //     startingPerks = NewGameData.Instance.startingPerks;  // 844 行 —— 之后才有特质
        //   所以生成服务表那一刻 IsStartingPerkActive 还是 false。只能等 mod 的 OnNewGame
        //   （ApplySelfBuilt）再翻，此时两个都已就绪。
        //
        //   · 电流转换器的费用是每晚动态重算的（CurrentConverterHelper.UpdateServiceCost 直接赋值），
        //     那里再补一个 ×2 —— 赋值型，天然幂等。
        //   · mod 自己加的服务（地下交易）在创建处按特质状态 ×2。
        //   · 存档 mod data 打一次性标记，防止 OnNewGame 意外重入时叠乘。
        /// <summary>
        /// 自建房（清单 L8-9，2026-12-20 最终权威）：**只有供电与清洁**这两项夜间服务基础价 20 信用点，
        /// 并按难度加成（舒适/标准 1、困难 1.5、挑战 2 → 20/20/30/40）；
        /// 其它夜间服务的价格保持原版不动。
        /// 做法是「按 id 绝对赋值」，所以可重复调用、也能把老存档里被上一版
        /// （×2 所有服务）改坏的价格改回来。
        ///   · 鼠患：清洁服务再 +10（→ 20）
        ///   · 电流转换器、卡特尔等不在这里管
        /// </summary>
        // ⚠ 以前这里有一张 `VanillaServiceBaseCost` 表，把每个夜间服务都钉死在本体基础价
        //   （保险 4、清障 50、野医 25…）。那是错的：原版这些价格全是**动态**的 ——
        //     保险 = `GetTotalEstimatedValue()/400 + 3`，再乘 `insuranceCostMultiplier`（StoreService.cs:307-317）
        //     清障 = 固定 50 但 `unlocked` 按垃圾堆算；野医按档位取 `WILD_FIXER_FEE`；
        //     卡特尔 / 走私 / 屠夫各有自己的门槛与倍率。
        //   钉死的后果就是玩家 2026-11-16 报的「**保险费一直是四块钱**」：
        //   只要他选了自建房或鼠患，我们的 `UpdateCost` 后置就会把保险价改回 4。
        //   现在只碰供电与清洁两项，其它服务一律交还原版（见 ApplyCost）。

        private const int SelfBuiltServiceCost = 20;
        private const int RatJanitorialBump = 10;

        /// <summary>原版清洁费：`StoreStation.Instance.dayCounter / 10 + 3`（StoreService.cs:247）。</summary>
        private static int VanillaJanitorialCost()
        {
            try { return StoreStation.Instance.dayCounter / 10 + 3; }
            catch { return 3; }
        }

        /// <summary>
        /// 自建房的 20 是「**舒适/标准难度**下的基础价」，难度系数取 1 / 1 / 1.5 / 2
        /// → 供电与清洁都是 **20 / 20 / 30 / 40**；鼠患的 +10 再叠加在上面。
        /// 难度读不到就按 1 倍算，绝不把价格算没。
        /// </summary>
        /// <summary>
        /// 自建房的难度系数：**舒适 1 / 标准 1 / 困难 1.5 / 挑战 2**
        /// → 供电与清洁都变成 20 / 20 / 30 / 40（清单 L8 基础 20 + 难度加成）。
        ///
        /// 以前是「直接吃原版难度字段」：供电 10×`powerCostMultiplier`（=10/10/20/20）、
        /// 清洁 10+`startJanitorialCostBonus`（=10/10/13/13），两栏对不上 owner 要的数字。
        /// 现在按难度 id 取固定系数；不认识的难度（别的 mod 加的）退回用原版
        /// `powerCostMultiplier` 夹到 1~2，至少不会算出离谱的数。
        /// </summary>
        private static double SelfBuiltCostFactor()
        {
            try
            {
                var d = Difficulty.Current;
                string id = d != null ? d.id : null;
                if (id == "hard") return 1.5;
                if (id == "challenge") return 2.0;
                if (id == "cozy" || id == "normal") return 1.0;

                int mult = Difficulty.Rules.powerCostMultiplier;
                if (mult < 1) mult = 1;
                if (mult > 2) mult = 2;
                return mult;
            }
            catch { return 1.0; }
        }

        /// <summary>
        /// 自建房所有「固定基础价」共用的难度缩放：基础值 × `SelfBuiltCostFactor()`，四舍五入取整
        /// （MidpointRounding.AwayFromZero）。当前用在三处：供电/清洁（20 → 20/20/30/40）、
        /// 买断价（2000 → 2000/2000/3000/4000）、房产纠纷费（2000 → 2000/2000/3000/4000）。
        /// </summary>
        private static int SelfBuiltScaled(int baseCost)
        {
            double v = baseCost * SelfBuiltCostFactor();
            return (int)Math.Round(v, MidpointRounding.AwayFromZero);
        }

        private static int SelfBuiltCost() => SelfBuiltScaled(SelfBuiltServiceCost);

        private static int SelfBuiltPowerCost() => SelfBuiltCost();

        private static int SelfBuiltJanitorialCost() => SelfBuiltCost();

        /// <summary>
        /// 原版把这两项写成 0 的场合（偷电 / 停电 / 土法反应堆 / 索耶船员的免费清洁）：
        /// 这些是**玩法层面的免费**，不是价格，绝不能被我们的「10 信用点」盖掉。
        /// </summary>
        private static bool VanillaWantsFree(StoreService service)
        {
            try
            {
                if (service.id == "POWER_SERVICE")
                {
                    if (NetworkUpgrade.IsPowerHijackUnlocked()) return true;
                    if (StoreStation.Instance != null && StoreStation.Instance.storeEventManager.IsBlackoutEventActive()) return true;
                    if (StartingPerk.IsMakeshiftReactor()) return true;
                }
                else if (service.id == "JANITORIAL_SERVICE")
                {
                    if (StartingPerk.IsSawyerCrew()) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>被砸店时原版清洁费是「天数/10 + 75」，这是罚金，不能被特质抹平。</summary>
        private static bool VandalismSurchargeActive(StoreService service)
        {
            if (service.id != "JANITORIAL_SERVICE") return false;
            try { return PlayerStore.Instance != null && PlayerStore.Instance.isVandalized; }
            catch { return false; }
        }

        /// <summary>原版对清洁费还有一个「不被信任」声望 perk 的 ×2（StoreService.UpdateCost）。</summary>
        private static int JanitorialPerkMultiplier()
        {
            try { return StoreReputation.IsPerkUnlocked("BM_DISTRUSTED") ? 2 : 1; }
            catch { return 1; }
        }

        internal static void EnsureServiceCosts()
        {
            try
            {
                bool selfBuilt = StartingOptions.Has(StartingOptions.PerkSelfBuilt);
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                int changed = 0;
                foreach (var service in services)
                {
                    if (service == null || string.IsNullOrEmpty(service.id)) continue;
                    if (ApplyCost(service, selfBuilt)) changed++;
                }
                if (changed > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 夜间服务价格校正（自建房=" + (selfBuilt ? "开" : "关")
                              + " 鼠患=" + (StartingOptions.Has(StartingOptions.PerkRatInfestation) ? "开" : "关")
                              + "，改动 " + changed + " 项）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 夜间服务价格校正失败 " + e.Message);
            }
        }

        /// <summary>
        /// 给单个服务算「本 mod 口径下的绝对价格」并写回去。
        /// **只处理供电与清洁**；其它夜间服务的价格是原版的动态公式，一律不碰。
        /// 返回是否改动过。
        /// </summary>
        internal static bool ApplyCost(StoreService service, bool? selfBuiltOverride = null)
        {
            if (service == null || string.IsNullOrEmpty(service.id)) return false;

            // ⚠ 只有这两项才是自建房/鼠患要改的。别的服务（保险、清障、野医、卡特尔、走私…）
            //   价格都是原版动态算的，我们一改就是 bug —— 玩家 2026-11-16 报的
            //   「保险费一直是四块钱」就是被老版那张写死的表钉住的。
            if (service.id != "POWER_SERVICE" && service.id != "JANITORIAL_SERVICE") return false;

            bool selfBuilt = selfBuiltOverride ?? StartingOptions.Has(StartingOptions.PerkSelfBuilt);
            bool rat = StartingOptions.Has(StartingOptions.PerkRatInfestation);

            // ① 被砸店的清洁罚金（原版 `dayCounter/10 + 75`，索耶船员 `dayCounter/5 + 30`）别抹平。
            //    ⚠ 顺序很重要：这一步必须在「原版要它免费」之前 —— 索耶船员平时清洁免费，
            //    但被砸店时原版收的是罚金，先按免费置 0 会把罚金抹掉。
            if (VandalismSurchargeActive(service)) return false;

            // ② 原版要它免费（偷电 / 停电 / 土法反应堆 / 索耶船员）→ 保持 0
            if (VanillaWantsFree(service))
            {
                if (service.cost == 0) return false;
                service.cost = 0;
                return true;
            }

            int want;
            if (service.id == "POWER_SERVICE")
            {
                if (!selfBuilt) return false;   // 交还原版：`(dayCounter/10 + 5) × powerCostMultiplier`
                want = SelfBuiltPowerCost();
            }
            else
            {
                // 清洁：**始终**按「原版日增 + 我们口径」重算，这样鼠患治好后能自然退回原版价。
                if (selfBuilt) want = SelfBuiltJanitorialCost() + (rat ? RatJanitorialBump : 0);
                else if (rat) want = VanillaJanitorialCost() + RatJanitorialBump;
                else want = VanillaJanitorialCost();
                want *= JanitorialPerkMultiplier();   // 原版「不被信任」声望 perk 会 ×2
            }

            if (service.cost == want) return false;
            service.cost = want;
            return true;
        }

        /// <summary>
        /// 原版每晚闭店时会 `StoreService.UpdateCost()` **绝对重算**清洁费
        /// （`dayCounter/10 + 3`，被砸店时 +75），会把「自建房 10」和「鼠患 +10」全抹掉，
        /// 而夜里扣钱的时刻就在这之后 → 玩家永远看不到这两个效果。
        /// 所以在原版算完之后把我们口径的价格盖回去。
        /// </summary>
        [HarmonyPatch(typeof(StoreService), nameof(StoreService.UpdateCost))]
        internal static class ServiceCostKeepPatch
        {
            private static void Postfix(StoreService __instance)
            {
                try
                {
                    if (__instance == null) return;
                    bool selfBuilt = StartingOptions.Has(StartingOptions.PerkSelfBuilt);
                    bool rat = StartingOptions.Has(StartingOptions.PerkRatInfestation);
                    if (!selfBuilt && !rat) return;

                    // 诊断（2026-11-16：「自建房导致保险固定为 4」→ 玩家回了「可能是鼠患的」）：
                    // 保险**不在**我们两个 id 之内（见 ApplyCost 第一道闸），价格完全由原版算：
                    // `(GetTotalEstimatedValue()/400 + 3) × insuranceCostMultiplier`（StoreService.cs:307-323）。
                    // 而 0.9.531 及以前那张 `VanillaServiceBaseCost` 表的门槛是「自建房**或**鼠患」——
                    // 只要带鼠患，`else want = baseCost` 就会把保险一起钉成 4。
                    // 所以这里两个特质哪个在场都打一行：玩家再报「一直 4」，一眼能看出是不是原版给的。
                    // ⚠ 2026-12-16 可靠性优化：这一整块**只是诊断日志**，代价却极高 ——
                    //   `GetTotalEstimatedValue()`（反编译 PlayerStore）遍历**八个库存**并对每件物品调
                    //   `GetNegociatedValue()`（后者会跑完整条价格补丁链，含本模组多个 Postfix），
                    //   再加若干字符串拼接。而 `DiagSwitch.Log(message)` 是**先求值再传参**，
                    //   所以诊断关闭时这笔开销照付（工程既往做法见 PorcelainDoll 的同类修复）。
                    //   加 `DiagSwitch.Enabled` 前置：默认关 ⇒ 零遍历、零分配。
                    if (__instance.id == "INSURANCE_SERVICE" && DiagSwitch.Enabled)
                    {
                        int worth = -1;
                        try { worth = PlayerStore.Instance.GetTotalEstimatedValue(); } catch { }
                        string formula = worth < 0
                            ? "估值读不到"
                            : (worth / 400 + 3).ToString() + "（估值 " + worth + "/400 + 3）";
                        DiagSwitch.Log(Plugin.LogTag + " 保险诊断：保险 " + __instance.cost
                                  + " = 原版 " + formula
                                  + " × 难度系数 " + Difficulty.Rules.insuranceCostMultiplier
                                  + "（自建房=" + (selfBuilt ? "开" : "关") + " 鼠患=" + (rat ? "开" : "关")
                                  + " 该服务开启=" + (__instance.isUsing ? "是" : "否") + "）");
                    }

                    if (ApplyCost(__instance))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 夜间服务价格校正（结算前）：" + __instance.id
                                  + " → " + __instance.cost);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 夜间服务价格校正（结算前）失败 " + e.Message);
                }
            }
        }
        /// <summary>
        /// 自建房**没有房租可欠**（owner 2026-11-16 转来的玩家反馈：「开了个新存档选了自建房，还是有交租的事」）。
        /// 原版房租日房东上门，「不付房租」这条路（StoreClientList.cs:2650-2686）会：
        ///   · 没买地主宽限 → 对话结束直接 `ExecuteGameOver()`（默认 ending = "rent"）= **当场结束本局**；
        ///   · 买了宽限 → `temporaryRent += rentValue`，并且 `LANDLORD_GRACE.state = 1`（把已解锁打回未解锁）。
        /// 自建房的房租恒为 0（`ApplySelfBuilt` 把 rentValue / startingRent 都写 0，`NoRentPatch` 再兜一层），
        /// 所以这两件事都不该发生 —— 否则玩家点一下「不付房租」就被自己的店铺赶走。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnRentNotPaid))]
        internal static class SelfBuiltNoRentArrearsPatch
        {
            private static bool Prefix()
            {
                if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return true;
                DiagSwitch.Log(Plugin.LogTag + " 自建房：房租恒为 0，「不付房租」不记欠租、也不动地主宽限");
                return false;
            }
        }

        /// <summary>防御（同上）：就算还有别的路径走到「房租」结局，自建房也不该被这套东西结束本局。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.ExecuteGameOver))]
        internal static class SelfBuiltNoRentGameOverPatch
        {
            private static bool Prefix(string ending)
            {
                if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return true;
                if (ending != "rent") return true;
                DiagSwitch.Warn(Plugin.LogTag + " 自建房：拦下一次「房租」结局（房租恒为 0，不该因为没交租被结束）");
                return false;
            }
        }

        /// <summary>
        /// 早报里的「房租 0 今天到期」：自建房开局就已经拥有店铺，这条提示（StartOfDayUIManager.cs:97，
        /// 判据是 `!IsPropertyPaid`，而我们**必须**让它保持 false，否则买断结局就没了）只会让人以为特质失效。
        /// </summary>
        [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.InitPanel))]
        internal static class SelfBuiltRentReminderPatch
        {
            private static void Postfix(StartOfDayUIManager __instance)
            {
                try
                {
                    if (__instance == null || __instance.rentReminder == null) return;
                    if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;
                    if (__instance.rentReminder.activeSelf) __instance.rentReminder.SetActive(false);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 自建房：隐藏房租提示失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetRentValue))]
        internal static class NoRentPatch
        {
            private static void Postfix(ref int __result)
            {
                if (StartingOptions.Has(StartingOptions.PerkSelfBuilt)) __result = 0;
            }
        }

        /// <summary>
        /// 自建房「房租 0」的另一半兜底：上面的 `NoRentPatch` 只让 `GetRentValue()` 返回 0
        /// （界面/对话里显示的房租），但原版 `OnRentPaid()` 直接扣的是字段
        /// `rentValue + temporaryRent`（PlayerStore.cs:1483，不走 `GetRentValue()`），
        /// `CanPayRent()`（:1469-1476）和 `AdvCalendarUIManager`（:268/273）也读的是裸字段。
        ///
        /// ⚠ 2026-11-20：贩卖机/饮水机选项各 `rentValue += 150`（StoreClientList.cs:2745/2758），
        /// 自建房接受之后 `rentValue` 从 0 变 150/300 —— 下个收租日 `OnRentPaid` 会**真扣 150/300**，
        /// 日历也显示「房租 150」，「房租 0」的承诺就破了。这里每天 `BeginDay` 把三个字段钉回 0。
        /// 幂等：只在这几个字段非 0 时才写、才打日志。
        /// </summary>
        /// <summary>
        /// 房贷每日自检（玩家 曹阿娜 2026-11-24 报「有 20000 却没法还 7000 贷款」）。
        ///
        /// 原版收债人 `loan_shark_collect` 只在 **`GetRentDayCounter() == 0` 且 `!IsPropertyPaid`**
        /// 那天由 `StoreClientManager.CheckRentDay()` 排进队列（反编译核实），
        /// 付款按钮的可用条件是 `playerCash >= mortgageWeeklyPayment`。
        /// 我们替玩家猜不出是哪一环断的，所以每天开门打一行状态：玩家一回报就能定位
        /// 「收债人没来（rentDayCounter≠0 / 房契被顶成已付）」还是「来了但周供/现金不对」。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class MortgageDiagPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null) return;
                    if (!StartingOptions.Has(StartingOptions.PerkMortgage)) return;
                    int rentDay = -1;
                    try { rentDay = __instance.GetRentDayCounter(); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 房贷：每日自检 在还贷=" + __instance.isPayingMortgage
                              + " 周供=" + __instance.mortgageWeeklyPayment
                              + " 剩余周=" + __instance.mortgageWeekLeft
                              + " 现金=" + __instance.playerCash
                              + " 房租日计数=" + rentDay
                              + " 房契已付=" + __instance.IsPropertyPaid);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 房贷：每日自检失败 " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class SelfBuiltRentClampPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (__instance == null) return;
                    if (!StartingOptions.Has(StartingOptions.PerkSelfBuilt)) return;
                    if (__instance.rentValue != 0 || __instance.startingRent != 0 || __instance.temporaryRent != 0)
                    {
                        __instance.rentValue = 0;
                        __instance.startingRent = 0;
                        __instance.temporaryRent = 0;
                        DiagSwitch.Log(Plugin.LogTag + " 自建房：每日房租归零（rentValue/startingRent/temporaryRent）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 自建房：每日房租归零失败 " + e.Message);
                }
            }
        }

        // （2026-11-29 冗余清查：窖藏开局发货 GrantCellar + CellarWine* 常量 + AddHiddenAgingBonus/
        //   BakeQualityIntoBaseValue/EstimateWine/PutInto 已整体删除——天然酒窖效果全部由 NaturalCellar
        //   的 Harmony 钩子实现，此链全仓库零调用。）

        // 「干净的手」= ACH_HONEST_MERCHANT（AchievementTracker.CheckHonestMerchant，
        // 条件是 !PlayerStore.soldStolenOrContrabandThisRun）。莫问来路下直接拦住，不再解锁。
        [HarmonyPatch(typeof(AchievementTracker), nameof(AchievementTracker.CheckHonestMerchant))]
        internal static class BlockHonestMerchantPatch
        {
            private static bool Prefix()
            {
                if (!NoQuestionsActive) return true;
                DiagSwitch.Log(Plugin.LogTag + " 莫问来路：本存档不颁发「干净的手」成就");
                return false;
            }
        }

        /// <summary>把"走私/销赃犯罪值"对盘查判定视为 0 → 永不排盘查。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.GetTotalTraffickingCrimes))]
        internal static class NoInspectionPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!NoQuestionsActive) return;
                __result = 0;
            }
        }
    }
}







