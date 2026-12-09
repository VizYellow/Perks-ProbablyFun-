using System;
using System.Collections.Generic;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 原版新特质 `supplier_connection`（Supplier Connection）与「经销商」开局专精**互斥**。
    ///
    /// owner 2026-12-08：两者都给供货商优惠（原版那个是 cost=2 的正面特质，
    /// 我们经销商开局已经解锁四家厂家、送免费样品）；同时选等于白拿双份优惠，
    /// 所以选了经销商专精时，特质列表里不再出现它。
    ///
    /// 为什么不用 `incompatiblePerks`：那个字段是**特质 ↔ 特质**的
    /// （`StartingPerk.incompatiblePerks`，判定见 `NewGamePerksUI.cs:219/223`），
    /// 而我们的经销商是 `dsp_distributor_start` —— 一个 **scenario**（开局专精），
    /// 原版 `StartType` / scenario 定义里**没有**任何「与某个特质互斥」的字段
    /// （2026-12-08 用 psdec 反编译现游戏的 `StartType` / `StartingPerkList` 核实）。
    /// 所以改成在界面重建那一刻，把这一项从原版用来铺格子的 `sorted` 列表里摘掉：
    /// `NewGamePerksUI.Open` 里是 `sorted.Clear → AddRange(StartingPerkList.Perks) → Sort → Rebuild()`，
    /// 在 `Rebuild` 的 Prefix 动手，格子就按少了这一项来铺，分页/页数也跟着自动对齐。
    ///
    /// ⚠ 只做「选了经销商 → 看不到 supplier_connection」这个方向。
    ///   反方向（先选了 supplier_connection 再想选经销商）原版专精界面没有可挂的互斥字段，
    ///   要做需要另外拦专精选择，属于另一件事。
    /// </summary>
    internal static class SpecPerkExclusion
    {
        internal const string SupplierConnectionId = "supplier_connection";

        [HarmonyPatch(typeof(NewGamePerksUI), "Rebuild")]
        internal static class RemoveSupplierConnectionPatch
        {
            private static void Prefix()
            {
                try
                {
                    if (!StartingOptions.IsDistributorScenario()) return;

                    var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                    if (sorted == null) return;

                    int removed = sorted.RemoveAll(p => p != null
                        && string.Equals(p.id, SupplierConnectionId, StringComparison.Ordinal));
                    if (removed > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 经销商专精：特质列表已排除原版「供货商人脉」（"
                                   + SupplierConnectionId + "，本次移除 " + removed + " 项）");
                    }
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商专精：排除 " + SupplierConnectionId + " 失败 " + e.Message);
                }
            }
        }
        // ---------------------------------------------------------------- 反方向：拦住经销商专精

        /// <summary>我们经销商开局专精的 id（StartingOptions 里注册的 scenario）。</summary>
        internal const string DistributorScenarioId = "dsp_distributor_start";

        /// <summary>
        /// 反方向互斥：已经选了原版 `supplier_connection` 时，点「经销商」专精不再进入开局。
        ///
        /// ⚠ 为什么单独拦：原版 `StartType` / scenario 定义里**没有**「与某个特质互斥」的字段
        ///   （2026-12-08 反编译核实），`incompatiblePerks` 只管特质 ↔ 特质。
        ///   所以正方向（选了经销商 → 列表看不到 supplier_connection）在 `Rebuild` Prefix 里做，
        ///   反方向（先选了 supplier_connection → 不许再选经销商）只能拦专精界面的点击。
        ///
        /// 判据：`PlayerStore.startingPerks` 里是否已有 `supplier_connection`
        ///   （选特质界面把已选项写进那张表，与 `NewGamePerksUI` 用同一批实例）。
        /// 拦法：Prefix 返回 false = 原方法不执行 ⇒ 既不改 scenario、也不进游戏。
        /// </summary>
        [HarmonyPatch(typeof(NewGameSpecializationUI), "OnSlotClicked", new[] { typeof(string) })]
        internal static class BlockDistributorWhenSupplierConnectionPatch
        {
            private static bool Prefix(string id)
            {
                try
                {
                    if (!string.Equals(id, DistributorScenarioId, StringComparison.Ordinal)) return true;
                    if (!PlayerHasSupplierConnection()) return true;

                    DiagSwitch.Log(Plugin.LogTag + " 经销商专精：已选原版「供货商人脉」（"
                               + SupplierConnectionId + "），本次点击不进入经销商开局");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>玩家已选特质里有没有原版 `supplier_connection`。</summary>
        private static bool PlayerHasSupplierConnection()
        {
            try
            {
                var store = PlayerStore.Instance;
                var list = store != null ? store.startingPerks : null;
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p != null && p.id != null
                        && string.Equals(p.id, SupplierConnectionId, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // ---------------------------------------------------------------- 随叫随到 ↔ 供货商人脉

        /// <summary>
        /// owner 2026-12-08：**随叫随到**也要和原版 `supplier_connection` 互斥。
        ///
        /// 这一对是**特质 ↔ 特质**，可以直接用原版自己的 `incompatiblePerks`（不用像经销商那样靠界面剔除）：
        ///   · 我们这边：`AddPerk(PerkSummonAnytime, …, new[] { SupplierConnectionId })` 已经在注册时写了；
        ///   · 原版那边：`SupplierConnection()`（`StartingPerkList.cs`）定义里**没有** incompatiblePerks
        ///     （2026-12-08 反编译核实：只有 id/cost/type 三个字段），所以要在这里运行期补一条，
        ///     否则「先选供货商人脉 → 随叫随到」方向不会置灰。
        ///
        /// 判据与做法同 `SundayBlessing.EnsureVanillaExclusion`（项目里已有的同类助手）：
        /// 遍历 `StartingPerkList.Perks`，找到原版那条定义，往它的 incompatiblePerks 里加我们的 id。
        /// 幂等（已存在就跳过），找不到就打一行诊断（说明原版表结构变了）。
        /// </summary>
        internal static void EnsureSummonAnytimeExclusion(string reason)
        {
            try
            {
                if (StartingPerkList.Perks == null) StartingPerkList.InitStartingPerk();
                var perks = StartingPerkList.Perks;
                if (perks == null) return;
                for (int i = 0; i < perks.Count; i++)
                {
                    var p = perks[i];
                    if (p == null || !string.Equals(p.id, SupplierConnectionId, StringComparison.Ordinal)) continue;
                    if (p.incompatiblePerks == null) p.incompatiblePerks = new List<string>();
                    if (!p.incompatiblePerks.Contains(StartingOptions.PerkSummonAnytime))
                    {
                        p.incompatiblePerks.Add(StartingOptions.PerkSummonAnytime);
                        DiagSwitch.Log(Plugin.LogTag + " 随叫随到：已在原版「供货商人脉」上加互斥 "
                                   + StartingOptions.PerkSummonAnytime + "（" + reason + "）");
                    }
                    return;
                }
                DiagSwitch.Warn(Plugin.LogTag + " 随叫随到：特质表里没找到原版「供货商人脉」，互斥未补");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 随叫随到：补互斥失败 " + e.Message);
            }
        }

        /// <summary>
        /// 打开特质界面时补一次（`StartingPerkList.Perks` 可能在这之前才初始化完）。
        /// 顺带做「经销商专精 ↔ 供货商人脉」那两条的时机对齐。
        /// </summary>
        [HarmonyPatch(typeof(NewGamePerksUI), "Rebuild")]
        internal static class EnsureExclusionsOnRebuildPatch
        {
            private static void Prefix()
            {
                EnsureSummonAnytimeExclusion("特质界面重建");
                MoveBulkRechargeAfterNineEleven();
            }
        }

        // ---------------------------------------------------------------- 列表顺序：多充多送紧跟 9-ELEVEN

        /// <summary>「多充多送」= 玩家口中的「买一送一」，要求排在「9-ELEVEN」的下一个。</summary>
        internal const string BulkRechargeId = "dsp_bulk_recharge";
        internal const string NineElevenId = "dsp_nine_eleven";

        /// <summary>
        /// 把「多充多送」挪到「9-ELEVEN」的**下一个**位置（owner 2026-12-09）。
        ///
        /// 为什么不能靠改 id 或 cost：原版 `NewGamePerksUI.Open()` 的排序是
        ///   `b.cost.CompareTo(a.cost)` 降序，同 cost 再按 `string.CompareOrdinal(a.id, b.id)`；
        ///   两者都是 cost=2，而 `dsp_bulk_recharge`（b…）按字母序排在 `dsp_nine_eleven`（n…）**之前**，
        ///   所以默认顺序里它是第 6、9-ELEVEN 是第 10，方向正好相反。
        ///   改 id 会动到存档里已存的 `startingPerks`（玩家已有预设/存档会认不出），改 cost 会动点数语义，
        ///   所以都不做；改为在**界面重建前**对 `sorted` 做一次局部换位（不动其它元素、不重排全表）。
        /// </summary>
        private static void MoveBulkRechargeAfterNineEleven()
        {
            try
            {
                var sorted = ModReflect.GetStatic(typeof(NewGamePerksUI), "sorted") as List<StartingPerk>;
                if (sorted == null || sorted.Count < 2) return;

                int iBulk = -1, iNine = -1;
                for (int i = 0; i < sorted.Count; i++)
                {
                    var p = sorted[i];
                    if (p == null || p.id == null) continue;
                    if (string.Equals(p.id, BulkRechargeId, StringComparison.Ordinal)) iBulk = i;
                    else if (string.Equals(p.id, NineElevenId, StringComparison.Ordinal)) iNine = i;
                }
                if (iBulk < 0 || iNine < 0) return;
                if (iBulk == iNine + 1) return;          // 已经就在下一个，什么都不做

                // 取出「多充多送」，插到「9-ELEVEN」当前下标之后
                var perk = sorted[iBulk];
                sorted.RemoveAt(iBulk);
                if (iBulk < iNine) iNine--;              // 移除后 9-ELEVEN 下标前移
                int target = Math.Min(iNine + 1, sorted.Count);
                sorted.Insert(target, perk);
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 特质列表排序：挪动「多充多送」失败 " + e.Message);
            }
        }
    }
}
