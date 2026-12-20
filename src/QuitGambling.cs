using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 戒赌（0 点，中性黄框）—— owner 2026-12-20 设计稿。
    ///
    /// 权威清单（`_notes\特质清单-20261220.txt` L242-244，owner 2026-12-20 最终版）：
    ///   移除彩票内容。
    ///   获得5点幸运。
    ///   ⚠ 初稿中的「初始特性槽位上限增加一个」已被最终版清单删除 —— 注册处不再给 extraPerkSlots（清见下）。
    ///
    /// 反编译核实（D:\psmod\_dump\game_20261219\_global）：
    ///   · 「彩票内容」= LotteryHelper + ScratcherHelper 这一整套，物品 id 共 6 个（见 LotteryItemIds）：
    ///       - lottery_ticket / lottery_ticket_old（AmenitiesItemDirectory.cs:45-46，:567 / :587）
    ///       - scratcher / scratcher_stack（MiscItemDirectory.cs:140-142，:1442 / :1464）
    ///       - lottery_info（MiscItemDirectory.cs:42，:395）
    ///       - gamblers_coin（MiscItemDirectory.cs:141，:1425）
    ///   · 总闸 LotteryHelper.IsLotteryUnlocked()（LotteryHelper.cs:530-537）：
    ///       - StoreClientManager.cs:877 → 每周四的「彩票代表」lotteryRep 客户（StoreClientList.cs:4131）
    ///       - EventDayType.cs:366 / StoreEventManager.cs:366 → 每周六 lottery_draw 开奖事件（EventListSpecial.cs:3）
    ///       - HealthData.cs:331 → 每周五 OnDrawWiningNumber
    ///     后置改成 false，以上三条线整条停摆。
    ///   · 绕过总闸的独立投放路径（本文件逐一堵住）：
    ///       - PlayerStore.TryAddDirectSellingItemToTable(string ...) 是所有人「上柜台」的漏斗：
    ///         StoreClientList.cs:1949（刮刮乐）、:2238（赃物刮刮乐叠）、:4148/:4175/:4193（彩票代表）、
    ///         BarterOfferList.cs:297-298（以物易物送刮刮乐）、StartingPerkContent.cs:420、
    ///         以及本模组 DistributorSuppliers.cs 的乔治奥上城区池里的 scratcher_stack；
    ///       - PlayerStore.TryAddDirectSellingItemToTable(GameItem ...) 是字符串重载和
    ///         CheckGamblersCoinReward（LotteryHelper.cs:111）最终走的重载；
    ///       - PreBuiltItemHelper.FillEvidence（PreBuiltItemHelper.cs:492-495）开证据箱有 33% 掷出刮刮乐，
    ///         它走私有 TryAdd(GameItem crate, GameItem item)（:287），不经柜台漏斗；
    ///       - 赌瘾原版特质的开局物资：StartingPerkContent.cs:106-109 发 gamblers_coin；
    ///         NewGameData.cs:427-430 发 scratcher；两者都在 OnNewGameStarted 之前落进店里，
    ///         所以在 OnNewGame 里统一扫一遍店里现有的彩票类物品清掉（SweepStoreLottery）。
    ///
    /// 幸运：照 CrackerScenario.cs:28 / ManifestDestiny.cs:57 的写法
    ///   `PlayerStore.Instance.healthData.luck += delta`（HealthData.cs:54 `public int luck`）。
    ///   用 ModData 账本 dsp_quit_gambling_luck 记「已加了多少」：开局 OnNewGame 加一次，
    ///   换天（PlayerStore.BeginDay 后置）对账一次，重复调用/读档不会叠加；
    ///   特质被移除（心灵重编程器 / 负面事件）时把已加的 5 点扣回（与昭昭天命、礼拜日同口径）。
    ///
    /// 初始特性槽位上限 +1：**最终权威清单已删除此句 → 不实现**（StartingOptions 注册里也不再传
    ///   `extraPerkSlots`；2026-12-21 审查 P3-3 时把两处旧注释改到与实际一致）。
    ///
    /// 运行期开关只读 `StartingOptions.Has("dsp_quit_gambling")`（本文件自带 PerkId，
    /// 所以在 lead 还没加注册常量时也能独立编译）。
    /// </summary>
    internal static class QuitGambling
    {
        internal const string PerkId = "dsp_quit_gambling";

        /// <summary>设计稿「获得5点幸运」。</summary>
        internal const int LuckBonus = 5;

        /// <summary>原版「赌博成瘾」特质 id（StartingPerkList.GamblingAddiction）。</summary>
        private const string VanillaGamblingAddictionId = "gambling_addiction";

        /// <summary>
        /// 戒赌 ↔ 原版「赌博成瘾」双向互斥（owner 2026-12-20）。
        /// 本模组这一侧的 dsp_quit_gambling 定义在 StartingOptions 注册时已用 incompatiblePerks 声明；
        /// 这里照 Addict.EnsureVanillaExclusion 的写法，运行期给原版 gambling_addiction 的
        /// incompatiblePerks 补上 dsp_quit_gambling，供只查原版定义 / 候选自身的界面也能挡住。
        /// 幂等：原版定义已包含、或 List 为 null 都能安全处理。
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
                    if (p == null || p.id != VanillaGamblingAddictionId) continue;
                    if (p.incompatiblePerks == null) p.incompatiblePerks = new List<string>();
                    if (!p.incompatiblePerks.Contains(StartingOptions.PerkQuitGambling))
                    {
                        p.incompatiblePerks.Add(StartingOptions.PerkQuitGambling);
                        DiagSwitch.Log(Plugin.LogTag + " 戒赌：已在原版「" + VanillaGamblingAddictionId
                                       + "」上补互斥 " + StartingOptions.PerkQuitGambling);
                    }
                    break;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 戒赌：补原版赌博成瘾互斥失败 " + e.Message);
            }
        }

        /// <summary>ModData 账本：本特质已经加到 healthData.luck 上的点数。</summary>
        private const string LuckAppliedKey = "dsp_quit_gambling_luck";

        /// <summary>「彩票内容」的全部原版物品 id（反编译逐一核对过，见类注释）。</summary>
        private static readonly HashSet<string> LotteryItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lottery_ticket",
            "lottery_ticket_old",
            "scratcher",
            "scratcher_stack",
            "lottery_info",
            "gamblers_coin",
        };

        internal static bool Active
        {
            get
            {
                try { return StartingOptions.Has(PerkId); }
                catch { return false; }
            }
        }

        internal static bool IsLotteryItemId(string id)
        {
            return !string.IsNullOrEmpty(id) && LotteryItemIds.Contains(id);
        }

        /// <summary>按 id / 原版类型 / 原版标签三路判定，第三方仿制品也能认出来。</summary>
        internal static bool IsLotteryItem(GameItem item)
        {
            if (item == null) return false;
            try { if (IsLotteryItemId(item.identifier)) return true; } catch { }
            try { if (item.IsGameItemType("LOTTERY")) return true; } catch { }
            try
            {
                if (item.IsTag("SCRATCHER_TAG") || item.IsTag("LOTTERY_TICKET_TAG") || item.IsTag("GAMBLERS_COIN_TAG"))
                    return true;
            }
            catch { }
            return false;
        }

        // ---------------------------------------------------------------- 给 lead 接的开局入口

        /// <summary>
        /// 新开局入口：幸运 +5 对账 + 清掉开局已经发到店里的彩票类物品。
        /// 本文件自己挂在 StartingPerkContent.HandleNewGamePerk 的 Postfix 上（见 NewGameReconcilePatch），
        /// 不需要 lead 额外改 Plugin/StartingOptions 的钩子；lead 若在 StartingOptions.OnNewGame 里
        /// 再调一次也完全幂等（`if (Has(PerkQuitGambling)) QuitGambling.OnNewGame();`）。
        /// 时间点：EmporiumEntry.cs:410 是所有新开局分支都会走到的最后一步，晚于
        /// AddStartingItem（含赌瘾开局的 scratcher / gamblers_coin）且早于 InitialSave。
        /// </summary>
        internal static void OnNewGame(string reason = "开局")
        {
            ReconcileLuck(reason);
            SweepStoreLottery(reason);
        }

        // ---------------------------------------------------------------- 幸运 +5

        /// <summary>把幸运对账成「选了本特质 = +5，没选 = 0」；幂等，可反复调用。</summary>
        internal static void ReconcileLuck(string reason)
        {
            try
            {
                int target = Active ? LuckBonus : 0;
                int applied = ModData.GetInt(LuckAppliedKey, 0);
                if (target == applied) return;

                var store = PlayerStore.Instance;
                var hd = store != null ? store.healthData : null;
                if (hd == null) return;

                hd.luck += target - applied;
                ModData.SetInt(LuckAppliedKey, target);
                DiagSwitch.Log(Plugin.LogTag + " 戒赌：" + reason + "，幸运 " + applied + " → " + target
                               + "（当前 " + hd.luck + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 戒赌：调幸运失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 清掉店里已有的彩票内容

        /// <summary>
        /// 清空店里现有的彩票类物品（新开局时清掉「赌瘾」开局送的刮刮乐/彩票币，
        /// 以及其他 mod 塞进来的彩票类开局物资）。返回值 = 清掉的件数。
        /// 读档不调用，避免动玩家已经买到手的旧物品。
        /// </summary>
        internal static int SweepStoreLottery(string reason)
        {
            if (!Active) return 0;
            int removed = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;
                var items = entry.GetAllItems();
                if (items == null) return 0;
                foreach (var item in items)
                {
                    if (item == null || !IsLotteryItem(item)) continue;
                    string id = null;
                    try { id = item.identifier; } catch { }
                    try
                    {
                        item.Destroy();
                        removed++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 戒赌：清除 " + id + " 失败 " + e.Message);
                    }
                }
                if (removed > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 戒赌：" + reason + "，清掉店里已有的彩票类物品 " + removed + " 件");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 戒赌：扫描店里彩票类物品失败 " + e.Message);
            }
            return removed;
        }

        // ---------------------------------------------------------------- Harmony 补丁

        /// <summary>
        /// 总闸：彩票未解锁。后置改成 false → 彩票代表（周四）、开奖事件（周六）、
        /// 开奖号码结算（周五）全部不再出现（调用点见类注释）。
        /// </summary>
        [HarmonyPatch(typeof(LotteryHelper), nameof(LotteryHelper.IsLotteryUnlocked))]
        internal static class LotteryLockedPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (__result && Active) __result = false;
                }
                catch { }
            }
        }

        /// <summary>柜台漏斗（字符串重载）：彩票类 id 不上柜。覆盖彩票代表、刮刮乐、彩票叠、以物易物等。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryAddDirectSellingItemToTable),
            new[] { typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class BlockStringOfferPatch
        {
            private static bool Prefix(string identifier)
            {
                try
                {
                    if (!Active || !IsLotteryItemId(identifier)) return true;
                    DiagSwitch.Log(Plugin.LogTag + " 戒赌：拦下一件彩票类物品上柜（" + identifier + "）");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>柜台漏斗（GameItem 重载）：兜住所有最终走这里的彩票类物品（含 gamblers_coin 奖励）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryAddDirectSellingItemToTable),
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class BlockItemOfferPatch
        {
            private static bool Prefix(GameItem gameItem)
            {
                try
                {
                    if (!Active || !IsLotteryItem(gameItem)) return true;
                    string id = null;
                    try { id = gameItem.identifier; } catch { }
                    // 只销毁「还没放进任何容器」的物品；已进玩家包的不会动（DestroyIfUnplaced 自带 parentInventory 守卫）。
                    try { GraphUtils.DestroyIfUnplaced(gameItem, "quit gambling: lottery content blocked"); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 戒赌：拦下一件彩票类物品上柜（" + id + "）");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>证据箱 FillEvidence 里 33% 掷出的刮刮乐：在私有 TryAdd 处直接跳过。</summary>
        [HarmonyPatch(typeof(PreBuiltItemHelper), "TryAdd", new[] { typeof(GameItem), typeof(GameItem) })]
        internal static class BlockCrateLootPatch
        {
            private static bool Prefix(GameItem item)
            {
                try { return !(Active && IsLotteryItem(item)); }
                catch { return true; }
            }
        }

        /// <summary>赌瘾原版特质的彩票币开局物资（LotteryHelper.cs:121）：不发。</summary>
        [HarmonyPatch(typeof(LotteryHelper), nameof(LotteryHelper.GiveStartingGamblersCoin))]
        internal static class BlockStartingGamblersCoinPatch
        {
            private static bool Prefix()
            {
                try { return !Active; }
                catch { return true; }
            }
        }

        /// <summary>刮满 10 张送赌徒硬币（LotteryHelper.cs:111）：不再送。</summary>
        [HarmonyPatch(typeof(LotteryHelper), nameof(LotteryHelper.CheckGamblersCoinReward))]
        internal static class BlockGamblersCoinRewardPatch
        {
            private static bool Prefix()
            {
                try { return !Active; }
                catch { return true; }
            }
        }

        /// <summary>换天对账幸运：局中拿到/移除特质也能在次日把 +5 加上/扣回。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { ReconcileLuck("换天"); }
        }

        /// <summary>
        /// 新开局对账（见 OnNewGame 注释）：EmporiumEntry.cs:410 的 HandleNewGamePerk 是新开局
        /// 分支里最后一个开局步骤（在发完初始物资、InitialSave 之前），挂这里最稳，不依赖 lead 接线。
        /// </summary>
        [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerk))]
        internal static class NewGameReconcilePatch
        {
            private static void Postfix()
            {
                try { if (Active) OnNewGame("开局"); }
                catch { }
            }
        }
    }
}
