using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 让本 mod 的特质也能被「心灵重编程器」（mind_reprogrammer）后续增删。
    ///
    /// 玩家 池无岸 2026-11-15 报：「这个 mod 的特质不支持后续使用心灵重编程器修改」。
    ///
    /// 原版实现（反编译 `MindReprogrammerHelper`）：
    ///   · `RebuildList()` 遍历 `GetEditablePerks()`；
    ///   · `GetEditablePerks()` 只遍历 **`StartingPerkList.AllPerkDefinitions()`**（**只含原版**）并筛 `mindEditable`；
    ///   · `Apply(item, definition)` 对已激活的调 `StartingPerk.RemovePerk(id)`，否则
    ///     `PlayerStore.Instance.startingPerks.Add(definition)`，随后扣 charge、上冷却。
    ///   · 增删之后 `StartingPerk.IsPerkActive(id)` 就跟着变 —— 我们所有钩子都是
    ///     `StartingOptions.Has(id)` 门控（= `ModHelper.IsStartingPerkActive`），所以
    ///     **摘掉 = 钩子自动失效**。
    ///     ⚠ 但「自动失效」不等于「已落地的东西自动回滚」：有的特质在**物品上挂了价格特征**
    ///     （`ItemFeature`），它才是靠「钩子还活着时顺手清掉」来收敛的 —— 特质一摘，钩子不再进来，
    ///     特征就永久残留（TR-01，见 `RunRemovalRollbacks`）。
    ///
    /// 所以这里只做两件事：
    ///   1) `GetEditablePerks` 后置：把本 mod 的特质定义追加进列表（原版那份列表永远看不到 mod 特质）；
    ///   2) `OnPerkAdded` 后置：新拿到一个 dsp_* 特质时，补跑它的一次性开局效果
    ///      （复用 `StartingOptions.ApplySinglePerkStartEffect`，雄星壮志周中发放用的同一套派发）。
    /// </summary>
    internal static class MindReprogrammerCompat
    {
        private const string IdPrefix = "dsp_";

        /// <summary>本 mod 的特质定义（含 mod 那份），只挑 dsp_ 前缀的。</summary>
        private static IEnumerable<StartingPerk> ModPerks()
        {
            List<StartingPerk> all = null;
            try { all = StartingPerkList.AllPerkDefinitionsWithMods(); } catch { }
            if (all == null) yield break;
            foreach (var perk in all)
            {
                if (perk == null || perk.id == null) continue;
                // 2026-11-29 加固：前缀判改为 source 判——第三方 mod 复用 dsp_* id 时
                // 定义表里该 id 的对象是后注册者（source=它的 modId），前缀判会误放行，source 判直接挡掉
                if (perk.source != null && perk.source != Plugin.ModId) continue;
                if (!perk.id.StartsWith(IdPrefix, StringComparison.Ordinal)) continue;
                yield return perk;
            }
        }

        [HarmonyPatch(typeof(MindReprogrammerHelper), nameof(MindReprogrammerHelper.GetEditablePerks))]
        internal static class EditablePerksPatch
        {
            private static void Postfix(ref List<StartingPerk> __result)
            {
                try
                {
                    if (__result == null) __result = new List<StartingPerk>();
                    var seen = new HashSet<string>();
                    foreach (var p in __result)
                        if (p != null && p.id != null) seen.Add(p.id);

                    int added = 0, skipped = 0;
                    var skippedIds = new List<string>();
                    foreach (var perk in ModPerks())
                    {
                        if (!perk.mindEditable) continue;     // 注册时已统一置 true
                        // #44（玩家 Zero-Player 2026-11-28）：开局一次性、周中拿到补不出来的特质不给重编。
                        // 原版这类就是 `mindEditable = false`，被 `GetEditablePerks()` 里的
                        // `if (item.mindEditable)`（_global\MindReprogrammerHelper.cs:187）自然筛掉 ——
                        // 我们注册时统一开了 mindEditable（否则连普通特质都重编不了），所以这里补这道名单。
                        if (StartOnlyPerks.Contains(perk.id))
                        {
                            skipped++;
                            skippedIds.Add(perk.id);
                            continue;
                        }
                        // 2026-12-08 owner：「房贷 / 自建房这种要检查当前有没买房什么的」——
                        // 这一类只在**还没处置店铺产权**时才有意义，见 PropertyStateBlocks。
                        if (PropertyStateBlocks(perk.id))
                        {
                            skipped++;
                            skippedIds.Add(perk.id + "(房产已处置)");
                            continue;
                        }
                        if (seen.Contains(perk.id)) continue;
                        __result.Add(perk);
                        seen.Add(perk.id);
                        added++;
                    }
                    if (skipped > 0)
                    {
                        DiagSwitch.Log("心灵重编程器：跳过 " + skipped + " 个开局一次性特质（"
                                  + string.Join("、", skippedIds.ToArray()) + "），它们周中拿到补不出来");
                    }
                    if (added > 0)
                    {
                        DiagSwitch.Log("心灵重编程器：可选特质里追加了 " + added + " 个本 mod 特质");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：追加特质失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 心灵重编程器里**豁免「星」际迷航（`dsp_startrak`）的互斥关系**。
        ///
        /// 玩家报告（2026-12-08）：「这个星际迷航导致心智重编里面的特性全无法添加……也只有下面
        /// 这三个可以添加，也无法移除星际迷航」。
        ///
        /// 根因链（反编译核实）：
        ///   · 星际迷航注册时把**几乎所有特质**都塞进了自己的 `incompatiblePerks`
        ///     （`StartingOptions.StartrakIncompatibles()`，设计上就是「与其他所有特质互斥」）；
        ///   · 原版 `MindReprogrammerHelper.CanApply()` 会调 `FindIncompatibleActivePerk(definition)`，
        ///     而后者**双向**检查：`definition.incompatiblePerks.Contains(active.id)` 以及
        ///     `active.incompatiblePerks.Contains(definition.id)`；
        ///     玩家身上有星际迷航时，第二个判断对几乎所有候选都成立 ⇒ `CanApply` 恒 false ⇒ 全灰。
        ///   · 同时 `Apply()` 移除已激活特质那条路也被 `CanApply` 挡着 ⇒ 连它自己也卸不掉。
        ///
        /// owner 2026-12-08 拍板（方案 A）：**在重编程器这一侧豁免**——互斥是「开局选特质」的概念，
        /// 局内花重编程器重编不该被一个开局特质一票否决。做法：只在判定期间把星际迷航的
        /// `incompatiblePerks` 临时清空（`finally` 还原），离开这个方法就恢复原样，
        /// 开局选特质界面的互斥行为**完全不受影响**。
        /// </summary>
        internal static class StartrakReprogrammerExemption
        {
            /// <summary>判定期间把星际迷航的互斥表摘掉，返回原表（null = 没动过）。</summary>
            internal static List<string> Suppress()
            {
                try
                {
                    if (!StartingPerk.IsPerkActive(StartingOptions.PerkStartrak)) return null;
                    var defs = StartingPerkList.AllPerkDefinitionsWithMods();
                    if (defs == null) return null;
                    foreach (var p in defs)
                    {
                        if (p == null || !string.Equals(p.id, StartingOptions.PerkStartrak, StringComparison.Ordinal)) continue;
                        if (p.incompatiblePerks == null || p.incompatiblePerks.Count == 0) return null;
                        var saved = p.incompatiblePerks;
                        p.incompatiblePerks = null;
                        return saved;
                    }
                }
                catch { }
                return null;
            }

            /// <summary>还原互斥表。</summary>
            internal static void Restore(List<string> saved)
            {
                if (saved == null) return;
                try
                {
                    var defs = StartingPerkList.AllPerkDefinitionsWithMods();
                    if (defs == null) return;
                    foreach (var p in defs)
                    {
                        if (p == null || !string.Equals(p.id, StartingOptions.PerkStartrak, StringComparison.Ordinal)) continue;
                        if (p.incompatiblePerks == null) p.incompatiblePerks = saved;
                        return;
                    }
                }
                catch { }
            }

            [HarmonyPatch(typeof(MindReprogrammerHelper), "CanApply")]
            internal static class CanApplyExemptionPatch
            {
                private static void Prefix(out List<string> __state) { __state = Suppress(); }
                private static void Postfix(List<string> __state) { Restore(__state); }
            }

            /// <summary>
            /// `GetBlockTooltip` 也读互斥表来写「为什么不能选」的提示；
            /// 判定期间同样豁免，否则界面会显示「与『星』际迷航互斥」而实际可以选。
            /// </summary>
            [HarmonyPatch(typeof(MindReprogrammerHelper), "GetBlockTooltip")]
            internal static class BlockTooltipExemptionPatch
            {
                private static void Prefix(out List<string> __state) { __state = Suppress(); }
                private static void Postfix(List<string> __state) { Restore(__state); }
            }
        }

        /// <summary>
        /// 依赖**房产状态**的特质闸门：这些只在「还没处置店铺产权」时才有意义。
        ///
        /// owner 2026-12-08：「房贷 / 自建房这种要检查当前有没买房什么的」。
        ///   · 房贷 `dsp_mortgage`   —— 已在还贷 / 已买断 ⇒ 再背一次 7000 贷款没有意义（还会把期数重置）；
        ///   · 自建房 `dsp_self_built` —— 同上；它会把 `rentValue` 归零，正在还贷的存档会被搅乱。
        ///
        /// 判据全部用原版 `PlayerStore` 的字段（psdec 反编译核实存在，且我们自己就在读写）：
        ///   `IsPropertyPaid`（买断后为 true）、`isPayingMortgage`（正在还贷）。
        /// 原版那几个房租类特质（`bad_lease` / `prime_real_estate`）**不是** mindEditable，
        /// 根本不会出现在重编程器列表里，不需要额外处理。
        /// </summary>
        private static bool PropertyStateBlocks(string perkId)
        {
            if (string.IsNullOrEmpty(perkId)) return false;
            if (!string.Equals(perkId, StartingOptions.PerkMortgage, StringComparison.Ordinal)
                && !string.Equals(perkId, StartingOptions.PerkSelfBuilt, StringComparison.Ordinal))
            {
                return false;
            }
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                if (store.IsPropertyPaid) return true;        // 已买断（买断本身会结局，保险起见仍挡）
                if (store.isPayingMortgage) return true;      // 正在还房贷
            }
            catch { }
            return false;
        }

        [HarmonyPatch(typeof(MindReprogrammerHelper), "OnPerkAdded")]
        internal static class PerkAddedPatch
        {
            private static void Postfix(string perkId)
            {
                if (string.IsNullOrEmpty(perkId)) return;
                if (!perkId.StartsWith(IdPrefix, StringComparison.Ordinal)) return;
                try
                {
                    DiagSwitch.Log("心灵重编程器：拿到特质 " + perkId + "，补跑它的开局效果");
                    StartingOptions.ApplySinglePerkStartEffect(perkId, "心灵重编程器");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：补跑 " + perkId + " 开局效果失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 按 perkId 派发「摘除回滚」：把该特质**已经落在场上**、且原本靠钩子顺手清理的东西收回来。
        ///
        /// TR-01（2026-12-22，P1）：`Vampire.ApplyOne`（`src\Vampire.cs:449`）首句
        /// `if (item == null || !Active) return;` —— 特质被本重编程器摘掉后 `Active` 变 false，
        /// 清理分支**再也进不去**，`dspVampireBuy` / `dspVampireSell` 这两个 `ItemFeature`
        /// 就永久留在柜台物品上（卖出方向 −8% / 买入方向 +8% 一直生效）。
        ///
        /// 约定：
        ///   · 每条派发**各自** try/catch，一条炸了不影响后续/别的条目；
        ///   · 未知 perkId 一律不动（默认 return）；
        ///   · 回滚函数本身不判 `Active`（此刻它一定是 false，判了就白写）。
        /// </summary>
        internal static void RunRemovalRollbacks(string perkId)
        {
            if (string.Equals(perkId, StartingOptions.PerkVampire, StringComparison.Ordinal))
            {
                try
                {
                    Vampire.StripPenaltyFeatures();
                    DiagSwitch.Log("心灵重编程器：吸血鬼已摘除，柜台上的 " + Vampire.PenaltyPercent
                              + "% 交易惩罚特征已回收");
                }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收吸血鬼惩罚特征失败 " + e.Message);
            }
            return;
        }

        // TR-02（2026-12-22）：夜间服务行是存档字段，特质被摘后 `EnsureSetup` 不再被门控调用，
        // 行会留在面板里、勾着睡一晚照样扣钱（效果侧却已 `!Active` 停掉）。
        // 这里在摘除后显式调一次各模块的 `EnsureSetup`：`!Active` 分支只删自家那行再 return。
        if (string.Equals(perkId, StartingOptions.PerkMoneyLaundering, StringComparison.Ordinal))
        {
            try { MoneyLaundering.EnsureSetup("心灵重编程器摘除"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收洗钱服务行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkVendetta, StringComparison.Ordinal))
        {
            try { Vendetta.EnsureSetup(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收专业人士服务行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkRatInfestation, StringComparison.Ordinal))
        {
            try { RatInfestation.EnsureSetup(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收捕鼠人服务行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkNewspaperStand, StringComparison.Ordinal))
        {
            try { NewspaperStand.EnsureSetup(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收报纸配送服务行失败 " + e.Message); }
            return;
        }

        // TR-04 / TR-05（2026-12-22）：形状类负面/正面特质被摘掉后要还原形状，否则格子白给或物品落在可见网格外。
        if (string.Equals(perkId, StartingOptions.PerkMeetingRoom, StringComparison.Ordinal))
        {
            try { MeetingRoom.RestoreHeight(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原碰头房高度失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkHugeStorage, StringComparison.Ordinal))
        {
            try { HugeStorage.RestoreShape(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原细致收纳形状失败 " + e.Message); }
            return;
        }

        // 原版形状类特质（保护性失忆直接 RemovePerk 删掉它们、不经过原版 OnPerkRemoved）：
        // 照抄 MindReprogrammerHelper.OnPerkRemoved（MindReprogrammerHelper.cs:311-320）的还原——
        // SetShape(24,10) + invElement.Validate() + invWindow.Validate()。幂等，重入无害。
        if (string.Equals(perkId, "minimalist", StringComparison.Ordinal) ||
            string.Equals(perkId, "ascetic", StringComparison.Ordinal))
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry != null && entry.invElement != null)
                {
                    entry.invElement.SetShape(24, 10);
                    entry.invElement.Validate();
                    try { entry.invWindow.Validate(); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 主物品栏已还原成 24×10（摘除 " + perkId + " 后，照抄原版 OnPerkRemoved）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 还原主物品栏形状失败 " + e.Message);
            }
            return;
        }

        // 2026-12-25 审计（子代理 removal-audit）：下面几项也是「摘了特质但存档/场上的东西没退」，
        // 保护性失忆能把任意下一个特质摘掉，所以都在这里补齐回滚。
        if (string.Equals(perkId, StartingOptions.PerkCarelessTutor, StringComparison.Ordinal))
        {
            try { CarelessTutor.EnsureService(); }   // !Active 分支会收掉「订购报纸」服务行
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收粗心的导师服务行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkStablePartnership, StringComparison.Ordinal))
        {
            try { StablePartnershipToggle.EnsureSetup("摘除"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收稳定合作开关行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkMortgage, StringComparison.Ordinal))
        {
            try { NewPerks.UndoMortgage(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：撤销房贷失败 " + e.Message); }
            return;
        }
        // ================= 2026-12-25 子代理并行审计/回滚（0.9.997）=================
        // 以下每个分支由对应子代理实现其 trait 文件内的回滚方法，主代理只在此串行合入。
        if (string.Equals(perkId, StartingOptions.PerkSelfBuilt, StringComparison.Ordinal))
        {
            try { NewPerks.UndoSelfBuilt(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：撤销自建房失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkProhibition, StringComparison.Ordinal))
        {
            try { Prohibition.RemoveAllContraband(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：撤销禁酒令失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkDoubleMinded, StringComparison.Ordinal))
        {
            try { DoubleMinded.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收摇摆交易奖励特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkOpeningBonus, StringComparison.Ordinal))
        {
            try { OpeningBonus.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收开门红交易奖励特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkThousandMiles, StringComparison.Ordinal))
        {
            try { ThousandMiles.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收千千静听交易奖励特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkShareCigarette, StringComparison.Ordinal))
        {
            try { SharedCigarette.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收有烟同享交易奖励特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkByproduct, StringComparison.Ordinal))
        {
            try { Byproduct.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收厂商副业批发价特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkJacksonCollege, StringComparison.Ordinal))
        {
            try { JacksonCollege.StripAll("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回收杰克逊大专劣质模组折扣特征失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkLaggingMarket, StringComparison.Ordinal))
        {
            try { LaggingMarket.RestoreAllPending("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原迟滞市场的事件价格失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkSpeculator, StringComparison.Ordinal))
        {
            try { Speculator.RemoveStepFromActiveEvents("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收回羊群效应的事件价格加价失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkCurator, StringComparison.Ordinal))
        {
            try { Curator.RestoreShape("摘除回滚"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原策展人展示柜失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkShawshank, StringComparison.Ordinal) ||
            string.Equals(perkId, StartingOptions.PerkWallExpansion, StringComparison.Ordinal))
        {
            try { Shawshank.RestoreForRemoval("摘除回滚:" + perkId); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原墙洞失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkScavDrone, StringComparison.Ordinal))
        {
            try { ScavDronePockets.OnPerkRemoved(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收拣拾荒无人机多口袋失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkPaidTraining, StringComparison.Ordinal))
        {
            try { PaidTraining.Refresh("心灵重编程器摘除"); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：收付费深造债务行失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkCharmMushroom, StringComparison.Ordinal))
        {
            try { CharmMushroom.RestoreItemTypes(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原蘑菇类型失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkNineEleven, StringComparison.Ordinal))
        {
            try { NineEleven.RestoreLouState(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原卢的日期状态失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkTheyreMillions, StringComparison.Ordinal))
        {
            try { TheyreMillions.UndoOnRemoval(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回滚百万大军失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkUnlicensed, StringComparison.Ordinal))
        {
            try { Unlicensed.RollbackBribeShift(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回滚无证经营贿赂额失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkPrivilege, StringComparison.Ordinal))
        {
            try { Privilege.RollbackStartReputation(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：回滚特权开局声望失败 " + e.Message); }
            return;
        }
        if (string.Equals(perkId, StartingOptions.PerkNewspaperRecipe, StringComparison.Ordinal))
        {
            try { NewspaperRecipe.RestoreItems(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：还原报纸改造失败 " + e.Message); }
            return;
        }
        // 原版 OnPerkRemoved 对成瘾特质的三段计数清零（保护性失忆直接 RemovePerk 时照抄）
        try
        {
            var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
            if (hd != null)
            {
                if (string.Equals(perkId, "nicotine_addiction", StringComparison.Ordinal)) hd.daysSinceNicotineConsumption = 0;
                if (string.Equals(perkId, "alcohol_addiction", StringComparison.Ordinal)) hd.daysSinceAlcoholConsumption = 0;
                if (string.Equals(perkId, "narcotic_addiction", StringComparison.Ordinal))
                {
                    hd.daysSinceNarcoticConsumption = 0;
                    hd.daysSinceNarcoticRelief = 999;
                }
            }
        }
        catch { }
    }

        [HarmonyPatch(typeof(MindReprogrammerHelper), "OnPerkRemoved")]
        internal static class PerkRemovedPatch
        {
            private static void Postfix(string perkId)
            {
                if (string.IsNullOrEmpty(perkId)) return;
                if (!perkId.StartsWith(IdPrefix, StringComparison.Ordinal)) return;
                DiagSwitch.Log("心灵重编程器：摘掉特质 " + perkId
                          + "（钩子类立刻失效；一次性发放的物品/改动不会回收）");
                // TR-01：钩子失效 ≠ 场上残留自动消失 —— 挂着价格特征的那类必须显式回滚一次。
                try
                {
                    RunRemovalRollbacks(perkId);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心灵重编程器：摘除回滚失败 " + e.Message);
                }
            }
        }
    }
}
