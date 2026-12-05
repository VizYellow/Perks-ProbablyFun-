using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 零食成瘾（设计稿 1 → cost = 1，红框 NEGATIVE）。
    /// 节奏照原版 HealthData 三个成瘾那一套：断供满 DebuffDay（= 2）天犯戒断、连续 20 天不吃自动戒断、
    /// 消耗时计数 = -level（只加不减）、惩罚并进原版 GetTotalAddictionPenalty()（每种 +8）。
    /// level 规则：每 8 信用点价值 +1 级（owner 2026-11-12 拍板：以代码为准，注释改 /8），管 level + 3 天。
    ///
    /// 吃零食的判定走 `GameItem` 的 TREAT / FOOD 钩子（`SnackAddiction` 里的 Eat 类补丁），
    /// 不直接打 `GameItem.Destroy()`（那是 abstract、无方法体，Harmony 打不了）。
    ///
    /// ── 2026-12-07 工坊玩家「欣馨德里」报三症状，反编译定性为三个根因 ──
    /// 1) 吃零食后柜台特征不刷新（真 bug）：-8% 惩罚是物品特征
    ///    （addictionSellPenalty / addictionBuyPenalty），挂载/撕除只由
    ///    `HealthData.RefreshAddictionPenaltyFeatures()`（HealthData.cs:500-508，要求
    ///    currentClientInstance != null）和 `GameItem.OnAddedToWeightedArea` 触发。
    ///    我们改完 `_daysSinceSnack` 谁都没通知 ⇒ 柜台上的惩罚特征是陈旧的。
    ///    修：`EatFromMenu`（`item.Destroy()` 之后）与 `EatSnackPatch.Prefix`（计数 / SaveDays 之后）
    ///    各调一次 `PlayerStore.Instance?.healthData?.RefreshAddictionPenaltyFeatures()`。
    /// 2) 纯零食玩家的 -8% 永远挂不上（真 bug）：原版所有挂载点
    ///    （GameItem.cs:2046/:2112/:2131、HealthData.cs:512）都要求 `HasAnyAddiction()`，
    ///    而它只认原版四项成瘾（HealthData.cs:599-606）⇒ 纯零食玩家恒 false，惩罚特征不贴。
    ///    修：`HasAnyAddictionWidenPatch`（Postfix，InWithdrawal 时把 false 放宽成 true）。
    /// 3) 黑针可以治愈零食成瘾（owner 2026-12-07 拍板「代码抄同类成瘾特质」）：
    ///    `CurePoolPatch`（`GetAddictions` Postfix）把 `dsp_snack_addiction` 加进黑针抽取池，
    ///    口径对齐原版 `IsNicotineAddicted`——特质还在 startingPerks 列表里就算「成瘾中」，
    ///    不看是否在戒断期。抽中后原版 `RemoveOneRandomAddiction` 自己 `RemovePerk` 摘特质、
    ///    `RefreshAddictionPenaltyFeatures()` 刷柜台特征，Notify 走 `GetPerkById(...).GetLocalizedDisplayName()`
    ///    = 我们 CSV 里的 `_name`；`CuredCleanupPatch`（Postfix）负责清计数 + 存档标记。
    ///    `HasAnyAddictionWidenPatch` 保留——惩罚特征挂载点仍依赖它。
    ///    （2026-12-07 上一轮的 `SynaprestGatePatch`「纯零食禁用黑针」已被 owner 推翻删除。）
    /// </summary>
    internal static class SnackAddiction
    {
        internal const int DebuffDay = 2;   // owner：涨到 2 就戒断（原版是 3）
        internal const int CureDay = 20;
        internal const int Penalty = 8;
        /// <summary>原版「零食」= TREAT 类型（工具提示里显示为 [零食]，不是那个没人用的 SNACK_TAG）。</summary>
        internal const string SnackType = "TREAT";
        internal const string SnackItemId = "zerochew";
        internal const int StartingSnacks = 2;

        private static int _daysSinceSnack = DebuffDay;

        /// <summary>存档里记「已经有几天没吃零食」（可以是负数 = 还欠着几天不犯瘾）。</summary>
        private const string DaysKey = "dsp_snack_days";

        private static void SaveDays()
        {
            try { ModData.SetInt(DaysKey, _daysSinceSnack); } catch { }
        }

        /// <summary>
        /// 给《状态播报》（PSBroadcast）用的一段文字，格式和它自己那套一致：
        /// 「零食 2天后戒断」/「零食 18天后戒除 戒断中」。
        /// 本模组阈值是 2 天（原版那三种成瘾是 3 天），戒除是 20 天。
        /// </summary>
        internal static string BroadcastSegment()
        {
            if (!Active) return null;
            int n = _daysSinceSnack;
            if (n < DebuffDay) return "零食 " + (DebuffDay - n) + "天后戒断";
            if (n >= CureDay) return "零食 戒断中";
            return "零食 " + (CureDay - n) + "天后戒除 戒断中";
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSnackAddiction);
        internal static bool InWithdrawal => Active && _daysSinceSnack >= DebuffDay;

        /// <summary>
        /// 玩家 长春牛霸王（2026-11-12）：「那个零食上瘾我还是看不到」「状态播报那个 mod 无法正常提醒
        /// 零食上瘾戒断开始和结束的时间」。owner 2026-11-12 定调：「要这个提示并到对方那个模组」——
        /// 也就是这行字归《状态播报》显示，我们不再另写一条自己的夜报行。
        ///
        /// 所以：
        ///   · 兼容**已挂上** → 这里什么都不写，零食的「N天后开始戒断 / N天后戒除 戒断中」由
        ///     `CompatBroadcast` 并进它那条「成瘾：」行（和它的尼古丁 / 酒精 / 麻醉品同一行同一套格式）；
        ///   · 兼容**没挂上**（没装那个 mod / 它改了内部实现）→ 退回我们自己写一行，状态一样带天数，
        ///     至少不会静默什么都不显示。
        /// </summary>
        private static bool WriteNightStatus()
        {
            try { CompatBroadcast.EnsureInstalled("零食结算"); } catch { }

            if (CompatBroadcast.Installed)
            {
                // 已并进《状态播报》，不重复写自己的行
                return false;
            }

            var store = PlayerStore.Instance;
            if (store == null) return false;

            int n = _daysSinceSnack;
            if (n < 0) return false;   // 刚吃过，没必要写

            if (n < DebuffDay)
            {
                store.AddNightLog(Txt.Fmt("dsp_snack_addiction_log_start", DebuffDay - n), "cc7755");
                return true;
            }
            if (n >= CureDay) return false;   // 恰好这天戒除，走 cured 那条
            store.AddNightLog(Txt.Fmt("dsp_snack_addiction_log_cure", CureDay - n), "cc7755");
            return true;
        }

        internal static void SetupAtStart()
        {
            if (!Active) return;
            _daysSinceSnack = DebuffDay;
            SaveDays();
            try
            {
                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null)
                {
                    for (int i = 0; i < StartingSnacks; i++)
                    {
                        var item = DirectoryMaster.Item(SnackItemId);
                        if (item != null) GraphUtils.EmporiumTryAdd(inv, item);
                    }
                }
                DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：开局给 " + StartingSnacks + " 个零嚼，并进入戒断状态");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 零食成瘾：发零食失败 " + e.Message);
            }
        }

        internal static void ResetForLoadedGame()
        {
            if (!Active) return;
            // 读档要恢复存档里的天数，否则每次读档都退回「刚戒断」，播报的倒计时也会跟着重置
            try { _daysSinceSnack = ModData.GetInt(DaysKey, DebuffDay); }
            catch { _daysSinceSnack = DebuffDay; }
            if (_daysSinceSnack < -99) _daysSinceSnack = -99;
            DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：读档恢复 —— 已 " + _daysSinceSnack + " 天没吃（"
                      + BroadcastSegment() + "）");
        }

        // ---------------------------------------------------------------- 右键菜单「吃掉」
        internal static RichTextElement EatButton;
        internal const string EatButtonName = "nodeButtonEatSnack";
        internal const string ButtonTextKey = "dsp_snack_addiction_menu";

        /// <summary>
        /// 这件物品我们认不认它是「零食」——**与是否选了特质无关**。
        ///
        /// ⚠ 2026-11-29 #78 玩家「未来 喵」报「零食成瘾吃不了零食」后的拆分：
        ///   原来只有 `CanEat`，而 `CanEat` 第一句就是 `if (!Active) return false;`，
        ///   于是「是不是零食」和「特质生效没有」被糅在同一处 —— 想给菜单行刷文字、
        ///   想排查玩家是不是根本没选这个特质时，没有任何可用的纯判据。
        ///   现在把类型判定单独抽出来，`CanEat` = `Active && IsSnackItem(item)`，行为不变。
        /// </summary>
        internal static bool IsSnackItem(GameItem item)
        {
            if (item == null) return false;
            // owner 2026-11-16 定稿：「普通食物不能吃」—— 只有**真正的零食**才算：
            //   · 原版零食 = `TREAT` 类型（工具提示显示 [零食]）；
            //   · 零嚼 `zerochew`（owner 指定，它是食欲抑制剂，原版只标了 [食物][日用品]）。
            // 普通 FOOD 一律不参与：不给右键「吃掉」、也不压制成瘾。
            // （0.9.523 曾经为了「让特质有入口」把普通 FOOD 也算进来，Regulus 报「吃普通饭菜也弹吃零食」
            //   之后 owner 直接否掉了这个口子。）
            try
            {
                if (item.IsGameItemType(SnackType)) return true;
                if (item.identifier == SnackItemId) return true;
            }
            catch { }
            return false;
        }

        internal static bool CanEat(GameItem item)
        {
            if (!Active) return false;
            return IsSnackItem(item);
        }

        /// <summary>点了右键「吃掉」：加回计数并销毁这一件。</summary>
        internal static void EatFromMenu(GameItem item)
        {
            if (!CanEat(item)) return;
            try
            {
                int level = item.identifier == SnackItemId
                    ? 2
                    : Mathf.Max(1, 1 + Mathf.CeilToInt((item.unitValue - 8f) / 8f));
                _daysSinceSnack = Mathf.Min(_daysSinceSnack, -level);
                SaveDays();

                // 只有真零食才弹（普通食物现在根本不进这条路，owner 2026-11-16）
                bool realSnack;
                try
                {
                    realSnack = item.IsGameItemType(SnackType) || item.identifier == SnackItemId;
                }
                catch { realSnack = item.identifier == SnackItemId; }

                if (realSnack) StoreUIManager.Instance?.Notify(Txt.Get("dsp_snack_addiction_suppressed"));
                DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：吃掉 " + item.identifier
                          + "，预支 " + level + " 天，合计 " + (level + DebuffDay) + " 天");
                item.Destroy();

                // 根因 1：计数改完了，柜台上的惩罚特征（addictionSellPenalty / addictionBuyPenalty）
                // 还是旧状态，原版只在自己那几条路径上刷新。手动通知一次，否则玩家当场买卖仍按旧惩罚结算。
                try { PlayerStore.Instance?.healthData?.RefreshAddictionPenaltyFeatures(); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 零食成瘾：吃零食失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(HealthData), nameof(HealthData.GetTotalAddictionPenalty))]
        internal static class PenaltyPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!InWithdrawal) return;
                __result += Penalty;
            }
        }

        /// <summary>
        /// 根因 2：原版所有惩罚特征挂载点（GameItem.cs:2046/:2112/:2131、HealthData.cs:512）
        /// 都先问 `HasAnyAddiction()`，而它只认原版四项（HealthData.cs:599-606）——
        /// 纯零食玩家恒 false，我们加在 `GetTotalAddictionPenalty` 里的 +8 根本贴不上特征。
        /// 戒断中就把结果放宽成 true（其余情况保持原样）。
        /// </summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.HasAnyAddiction))]
        internal static class HasAnyAddictionWidenPatch
        {
            private static void Postfix(ref bool __result)
            {
                if (__result) return;
                try { if (Active) __result = true; } catch { }
            }
        }

        /// <summary>
        /// 根因 3：黑针治愈池 `GetAddictions()`（HealthData.cs:623-643）硬编码原版四项，
        /// 抽不到零食。owner 2026-12-07：「黑针应该要可以解（零食成瘾），代码抄同类成瘾特质」。
        ///
        /// 口径对齐原版 `IsNicotineAddicted()`：只查 startingPerks 列表里有没有这个特质
        /// = 「成瘾中」，不看是否在戒断期（和我们的 `Active` 完全同构）。
        /// 加进去之后，`RemoveOneRandomAddiction` 的随机抽取、Notify（显示名走我们的 CSV `_name`）、
        /// `RemovePerk` 摘特质、`RefreshAddictionPenaltyFeatures` 刷新特征，全部由原版闭环完成。
        /// </summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.GetAddictions))]
        internal static class CurePoolPatch
        {
            private static void Postfix(List<string> __result)
            {
                try
                {
                    if (!Active) return;
                    if (__result == null) return;
                    if (!__result.Contains(StartingOptions.PerkSnackAddiction))
                    {
                        __result.Add(StartingOptions.PerkSnackAddiction);
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// 根因 3 收尾：`GetAddictions` 池子里有零食，原版抽中后 `RemovePerk` 已把特质摘掉。
        /// 用 Harmony 的 `__state` 记「抽之前有没有零食特质」：抽之前没有 ⇒ 这根针与我们无关，
        /// 直接放过；抽之前有、抽完还在 ⇒ 抽中的是原版成瘾，也放过；
        /// 只有「抽之前有、抽完没了」才是零食被治愈 ⇒ 清计数 + 存档标记。
        /// （只看 Postfix 里的 `Active` 不够：没选零食特质的玩家治原版成瘾时也会是 false，
        ///   会误报一条「零食成瘾已被黑针治愈」的日志。）
        /// 原版自己会 Notify 并刷新柜台特征，这里不用管。
        /// </summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.RemoveOneRandomAddiction))]
        internal static class CuredCleanupPatch
        {
            private static void Prefix(ref bool __state)
            {
                try { __state = Active; } catch { __state = false; }
            }

            private static void Postfix(bool __state)
            {
                try
                {
                    if (!__state) return;   // 用针前就没有零食特质：与我们无关
                    if (Active) return;     // 抽中的不是零食：照旧
                    _daysSinceSnack = 0;
                    SaveDays();
                    DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：已被黑针治愈（RemoveOneRandomAddiction），计数清零");
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 吃零食 → 解除戒断
        // 游戏里每件食物的「吃」都挂在自己的 onActivateSlotItemFunc 上（没有统一方法），
        // 但所有激活都会经过 GameItem.ActivateSlotItem() —— 它有方法体，可以打补丁。
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
        internal static class EatSnackPatch
        {
            private static void Prefix(GameItem __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    // owner 2026-11-16 定稿：「普通食物不能吃」—— 只认**真零食**：
                    // 原版 `TREAT` 类型 + 零嚼 `zerochew`（owner 指定，原版只标了 [食物][日用品]）。
                    // 普通 FOOD 一律不计数（也不弹提示）：吃正餐不算吃了零食。
                    if (!__instance.IsGameItemType(SnackType) && __instance.identifier != SnackItemId) return;

                    // 每 8 信用点价值 = +1 级；只加不减（同 SetNarcoticCover）。
                    // owner 2026-11-12 拍板：公式以代码为准（1 + ceil((unitValue-8)/8)），注释改 /8
                    // 零嚼特例：食欲抑制剂，固定 lv2（owner 指定；配合阈值 2 → 管 4 天）
                    int level;
                    if (__instance.identifier == SnackItemId)
                    {
                        level = 2;   // owner：零嚼削弱到 lv2 → 覆盖 lv2 + 阈值2 = 4 天
                    }
                    else
                    {
                        // 其它零食：level = 1 + ceil((基础价格 - 8) / 8)
                        level = 1 + Mathf.CeilToInt((__instance.unitValue - 8f) / 8f);
                        if (level < 1) level = 1;
                    }
                    _daysSinceSnack = Mathf.Min(_daysSinceSnack, -level);
                    SaveDays();

                    // 根因 1：物品激活这条吃法也改了计数，同样要把柜台特征刷新到最新状态。
                    try { PlayerStore.Instance?.healthData?.RefreshAddictionPenaltyFeatures(); } catch { }

                    StoreUIManager.Instance?.Notify(Txt.Get("dsp_snack_addiction_suppressed"));
                    DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：吃了 " + __instance.identifier
                              + "，预支 " + level + " 天，合计 " + (level + DebuffDay) + " 天不犯瘾");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 零食成瘾：吃零食判定失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(HealthData), nameof(HealthData.OnSleep))]
        internal static class SleepPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    _daysSinceSnack++;
                    if (_daysSinceSnack >= CureDay)
                    {
                        StartingPerk.RemovePerk(StartingOptions.PerkSnackAddiction);
                        _daysSinceSnack = 0;
                        SaveDays();
                        PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_snack_addiction_cured"), "5c6f46");
                        DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：连续 " + CureDay + " 天没吃，已戒断");
                    }
                    else
                    {
                        SaveDays();
                        bool wrote = WriteNightStatus();
                        if (_daysSinceSnack >= DebuffDay)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：戒断中（第 " + _daysSinceSnack + " 天，"
                                      + BroadcastSegment() + "）｜夜间报告=" + (wrote ? "已写" : "未写")
                                      + "，状态播报兼容=" + (CompatBroadcast.Installed ? "已挂" : "未挂"));
                        }
                        else
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：还欠着 " + (DebuffDay - _daysSinceSnack)
                                      + " 天（" + BroadcastSegment() + "）｜夜间报告=" + (wrote ? "已写" : "未写")
                                      + "，状态播报兼容=" + (CompatBroadcast.Installed ? "已挂" : "未挂"));
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 零食成瘾：夜间推进失败 " + e.Message);
                }
            }
        }
    }
}
