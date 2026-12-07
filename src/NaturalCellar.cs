using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 天然酒窖（-1，绿）：酿酒的过程减少一天，酿好的酒会陈化 3 天。
    ///
    /// 原版口径（已反编译核实）：
    ///   · `WineHelper.BASE_FERMENTATION_PERIOD = 4`（天）；
    ///     发酵剩余天数存在物品标签 `FERMENTATION_TIME_REMAINING_INT` 上，
    ///     由 `WineHelper.StartFermentation(item)` 写入（WineHelper.cs:463/469）。
    ///   · 发酵完成时走 `WineHelper.FinishFermentation(item)`，
    ///     把 `WINE_CONTAINER_STATE` 置 2、改名为「荧光莓酿」（赝品走 FinishCounterfeitWine）。
    ///   · 陈化 = `AgableHelper.OnAge(item)`（每天 +AGE_VALUE_MOD_PER_DAY 价值，默认 3），
    ///     葡萄酒的统一入口是 `WineHelper.OnAgeWine(item)`（赝品不陈化）。
    ///
    /// 所以本特质做两件事：
    ///   1. Postfix `StartFermentation`：把刚写入的剩余天数 -1（下限 1，和加速酵母叠加也不会变成 0 天）；
    ///   2. Postfix `FinishFermentation`：成品直接补 3 天陈化（调 3 次 `OnAgeWine`）。
    /// </summary>
    internal static class NaturalCellar
    {
        /// <summary>成品直接陈化的天数。</summary>
        internal const int AgedDays = 3;

        /// <summary>「被迫补陈化」的日志只打一次（热路径，别刷屏）。</summary>
        private static bool _loggedForcedAge;

        /// <summary>
        /// 「这瓶原版酒瓶的发酵加速已经处理过」的标记。跟着物品存档走，
        /// 保证 `ForeignBarrelSpeedupPatch` 的 BeginDay 兜底对同一瓶只减一次。
        /// 和木桶/草渣酒醪那套 `DoneTags` 数组并行，互不影响。
        /// </summary>
        private const string WineFastTag = "DSP_CELLAR_WINE_FAST_TAG";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkCellar);

        // ---------------------------------------------------------------- 别的 mod 的「桶式发酵」也减一天
        //
        // ⚠ 2026-11-24 owner：「发酵加速也失效了」（针对劣酒扩展）。
        // 反编译 HydroHooch（劣酒扩展 3831094270）：
        //   · 它的主生产线是**自己的木桶**（`Barrel.cs`），完全不走 `WineHelper.StartFermentation`：
        //     `StartFermenting(barrel, power, yeast, fake)` 自己算天数写进标签
        //     `HYDROHOOCH_BARREL_DAYS_INT`（Barrel.cs:326-352，`(!yeast) ? 3 : (power >= 4 ? 1 : 2)`），
        //     之后每天自己减一（tooltip 也读这个标签：Barrel.cs:594）。
        //   · 我们的 `StartFermentation` Postfix 因此**根本不会被触发** → 发酵加速对桶里的酒无效。
        //
        // 我们不能引用它的类型（会判 reflection-external，而且它的程序集不一定加载），
        // 但标签就是字符串，所以这里纯按标签干活：
        //   · 每天 `BeginDay` 后扫一遍全店，凡是带 `HYDROHOOCH_BARREL_DAYS_INT` 的木桶，
        //     **第一次见到就减 1 天**，并打上我们自己的标记标签 `DSP_CELLAR_BARREL_FAST_TAG`；
        //   · 标记跟着物品存档走，所以同一批只减一次（不是每天减，那样等于双倍速）。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class ForeignBarrelSpeedupPatch
        {
            // 0.9.729：标签兜底同时覆盖「木桶」与「水壶草渣酒醪」两档。
            // 即使 CompatHydroHooch 的反射补丁因为对方改方法名而挂不上，发酵仍然 −1 天。
            private static readonly string[] FastTags =
            {
                "HYDROHOOCH_BARREL_DAYS_INT",   // 木桶（Barrel.cs:326+）
                "HYDROHOOCH_WASH_DAYS_INT",     // 水壶草渣酒醪（Wash.cs:684+）
            };
            private static readonly string[] DoneTags =
            {
                "DSP_CELLAR_BARREL_FAST_TAG",
                "DSP_CELLAR_WASH_FAST_TAG",
            };
            // 反射补丁（CompatHydroHooch）**已经减过**的那一轮不要再减：否则反射生效时
            // 「开始发酵 −1 天」+「第二天早上标签兜底再 −1 天」= 白白多快一天。
            private static readonly string[] HandledByReflectionTags =
            {
                "DSP_HOOCH_CELLAR_SHORTENED_INT",
                "DSP_HOOCH_WASH_CELLAR_INT",
            };

            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return;
                    var all = entry.GetAllItems();
                    if (all == null || all.Count == 0) return;

                    int sped = 0;
                    int wineSped = 0;
                    foreach (var it in all)
                    {
                        if (it == null) continue;
                        for (int k = 0; k < FastTags.Length; k++)
                        {
                            bool has = false;
                            try { has = it.IsTag(FastTags[k]); } catch { }
                            if (!has) continue;
                            try { if (it.IsTag(DoneTags[k])) continue; } catch { }
                            try
                            {
                                if (it.IsTag(HandledByReflectionTags[k]))
                                {
                                    it.EnableTag(DoneTags[k]);   // 反射已减过，只做标记，不再减
                                    continue;
                                }
                            }
                            catch { }

                            int days = 0;
                            try { days = it.GetTagReadonly(FastTags[k]).GetInt(); } catch { }
                            if (days > 1)
                            {
                                try
                                {
                                    it.ModifyTag(FastTags[k], delegate (TagState st) { st.Enable().SetInt(days - 1); });
                                    sped++;
                                }
                                catch { }
                            }
                            // 不管有没有减成功都打标记：只处理一次，避免变成「每天多减一天」
                            try { it.EnableTag(DoneTags[k]); } catch { }
                        }

                        // ---------------------------------------------------- 原版酒瓶这一档
                        // 酿酒扩展（AgriExpansion，2026-12-04 反编译核实）的瓶装酒是
                        // `WineHelper.TryStartFermentation` 的 **Prefix 接管**（AgriWineBottleStartPatch，
                        // 是它自己的配方时 `return false`，原版 `StartFermentation` 方法体**根本不跑**），
                        // 它自己写 `FERMENTATION_TIME_REMAINING_INT`（= Nights/2）⇒
                        // 上面的 `FasterFermentationPatch`（挂在 StartFermentation 上）对它**不生效**，
                        // 全靠这里的 BeginDay 兜底。
                        //
                        // ⚠ 2026-12-04 修（玩家「白令」：「天然酒窖对酿酒扩展的酒不生效」）：
                        //   以前 `WineFastTag` 打上后**永远不摘**。而扩展的酒瓶可以**反复使用**
                        //   （AgriWineBottleResetPatch：倒瓶重置回 STATE=0 再酿下一轮）——
                        //   第一轮快了一天，之后每一轮标记还在 ⇒ 整局再也不加速，玩家看到的就是「不生效」。
                        //
                        //   现在：`WINE_CONTAINER_STATE != 1`（倒瓶 / 已完成）时**摘掉** WineFastTag；
                        //   每一轮发酵从 STATE 0→1 时重新有资格加速一次。
                        //   规格仍是「酿酒过程减少 1 天」= 每轮只多减一次，不是每晚减。
                        try
                        {
                            int state = it.IsTag("WINE_CONTAINER_STATE")
                                ? it.GetTagReadonly("WINE_CONTAINER_STATE").GetInt()
                                : -1;
                            if (state != 1 && it.IsTag(WineFastTag))
                            {
                                // 本轮发酵已结束（完成 state=2 / 倒瓶重置 state=0）：
                                // 摘掉「只减一次」标记，下一轮发酵重新有资格快一天。
                                it.DisableTag(WineFastTag);
                            }
                            if (!it.IsTag(WineFastTag)
                                && state == 1
                                && it.IsTag(WineHelper.FERMENTATION_TIME_REMAINING_INT))
                            {
                                int remaining = it.GetTagReadonly(WineHelper.FERMENTATION_TIME_REMAINING_INT).GetInt();
                                int power = 1;
                                try { power = it.GetTagReadonly("WINE_YEAST_POWER_INT").GetInt(); } catch { }
                                if (power < 1) power = 1;

                                int next = Math.Max(1, remaining - power);
                                if (next < remaining)
                                {
                                    it.ModifyTag(WineHelper.FERMENTATION_TIME_REMAINING_INT,
                                        delegate (TagState st) { st.Enable().SetInt(next); });
                                    wineSped++;
                                }
                                it.EnableTag(WineFastTag);   // 本轮已减，本轮内不再减
                            }
                        }
                        catch { }
                    }
                    if (sped > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：标签兜底发酵 " + sped + " 件各减 1 天（木桶/草渣酒醪）");
                    }
                    if (wineSped > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：原版酒瓶发酵 -1 天（" + wineSped + " 瓶，酿酒扩展主生产线）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 天然酒窖：木桶发酵加速失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 发酵 -1 天
        [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.StartFermentation))]
        internal static class FasterFermentationPatch
        {
            private static void Postfix(GameItem __0)
            {
                if (!Active || __0 == null) return;
                try
                {
                    int remaining = __0
                        .GetTagReadonly(WineHelper.FERMENTATION_TIME_REMAINING_INT).GetInt();
                    if (remaining <= 1)
                    {
                        // 已经是最短，不再压。但**目标标记仍要写**：否则特殊酵母场景下
                        // 酿酒拓展的 Postfix 把剩余天数重设回 4 后，`LateFermentationSpeedupPatch`
                        // 找不到 `DSP_CELLAR_TARGET_INT` 就直接返回，天然酒窖整段失效。
                        __0.ModifyTag("DSP_CELLAR_TARGET_INT",
                            delegate (TagState state) { state.Enable().SetInt(remaining); });
                        // 这一瓶已经由本补丁处理过，BeginDay 的原版酒瓶兜底不要再减第二次。
                        __0.EnableTag(WineFastTag);
                        return;
                    }

                    // ⚠ 玩家反馈（2026-11-11，打我的人会秃头 / 澈伊）：「发酵 −1 天不生效，
                    // 普通酵母依旧是 2 天」。原因不是没跑到，而是**换算口径**错了：
                    //   `StartFermentation` 把剩余量设成 4，而显示/完成用的是
                    //   `ceil(remaining / WINE_YEAST_POWER_INT)`（WineHelper.cs:698-705）；
                    //   普通酵母 power=2 时 4/2=2 天、我们改成 3 之后 ceil(3/2) 还是 2 天 → 看不出变化。
                    // 正确的「减少一天」= 扣掉**一天的酵母推进量**（= power），不是扣 1 点剩余量。
                    int power = 1;
                    try { power = __0.GetTagReadonly("WINE_YEAST_POWER_INT").GetInt(); } catch { }
                    if (power < 1) power = 1;

                    int next = Math.Max(1, remaining - power);
                    __0.ModifyTag(WineHelper.FERMENTATION_TIME_REMAINING_INT,
                        delegate (TagState state) { state.Enable().SetInt(next); });
                    // 记下我们算出来的目标值：酿酒拓展的 `FormalRecipeFermentation` 在**特殊酵母**
                    // （`BE_HENTAI_YEAST`）时会把剩余天数直接重设回 4，把这里的 −1 冲掉。
                    // 下面 `LateFermentationSpeedupPatch`（Priority.Last）会拿这个值把它压回来。
                    __0.ModifyTag("DSP_CELLAR_TARGET_INT",
                        delegate (TagState state) { state.Enable().SetInt(next); });
                    // 这一瓶已经减过一天，BeginDay 的原版酒瓶兜底别再来一次（否则会变成减两天）。
                    __0.EnableTag(WineFastTag);

                    DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：发酵剩余 " + remaining + " - 酵母推进 " + power + " → " + next);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 天然酒窖：发酵天数判定失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 兜底：**其它 mod 的 Postfix 把剩余天数写回去之后**，再把我们的 −1 压回来。
        ///
        /// 场景（已反编译核实）：酿酒拓展 `BrewingExpansion.Formal.FormalRecipeFermentation` 也是
        /// `WineHelper.StartFermentation` 的 Postfix，特殊酵母时执行
        /// `RemainingItems.Tag(__0, "FERMENTATION_TIME_REMAINING_INT", 4)`（源码 :73-76）——
        /// 它比我们晚跑就把 4 写回去，玩家看到的就是「天然酒窖没生效」。
        /// 这里用 `[HarmonyPriority(Priority.Last)]` 排到最后，按 `DSP_CELLAR_TARGET_INT` 强制校正一次。
        /// </summary>
        [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.StartFermentation))]
        internal static class LateFermentationSpeedupPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(GameItem __0)
            {
                if (!Active || __0 == null) return;
                try
                {
                    if (!__0.IsTag("DSP_CELLAR_TARGET_INT")) return;      // 早起补丁没算过（或已经处理完）
                    int target = __0.GetTagReadonly("DSP_CELLAR_TARGET_INT").GetInt();
                    int now = __0.GetTagReadonly(WineHelper.FERMENTATION_TIME_REMAINING_INT).GetInt();
                    if (now == target)
                    {
                        __0.DisableTag("DSP_CELLAR_TARGET_INT");
                        return;
                    }
                    __0.ModifyTag(WineHelper.FERMENTATION_TIME_REMAINING_INT,
                        delegate (TagState state) { state.Enable().SetInt(target); });
                    __0.DisableTag("DSP_CELLAR_TARGET_INT");
                    DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：别的 mod 把发酵剩余改回 " + now
                              + "，已按目标校正为 " + target + "（特殊酵母场景）");
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 成品补 3 天陈化
        //
        // ⚠ 玩家反馈（2026-11-11，owner 转发）：「玩酿酒拓展 mod 时，不同品类的酒在这个 mod 里
        //   应该标价不同，但统一标价都是 109」——同一档开了「禁酒令」和「天然酒窖」。
        // 反编译核实，问题出在**补丁顺序**：`BrewingExpansion.Formal.BarrelWineFinish` 也是
        // `WineHelper.FinishFermentation` 的 Postfix，它的 `BarrelWine.Refresh` 里那句
        //     `if (AgableHelper.GetAge(item) == 0) { unitBaseValue = Price; unitValue = Price; }`
        // 只在「陈化天数仍为 0」时才把**该品类自己的价格**写进去
        //（BrewingExpansion.Formal.BarrelWine.cs:354-358）。我们若先跑了 +3 天陈化，
        // 等它 Refresh 时 Age 已经是 3 → 这段被跳过 → 酒留着一个通用底价，所有品类显示同一个数字。
        // 修法：`[HarmonyPriority(Priority.VeryLow)]` 让我们这个 Postfix **最后**执行，
        // 保证对方的属性初始化先完成，我们再往上叠陈化。
        [HarmonyPriority(Priority.VeryLow)]
        [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.FinishFermentation))]
        internal static class AgedWinePatch
        {
            private static void Postfix(GameItem __0)
            {
                if (!Active || __0 == null) return;
                try
                {
                    // 只有真正发酵完成（state == 2）才有陈化；中途状态不动
                    int state = __0.GetTagReadonly("WINE_CONTAINER_STATE").GetInt();
                    if (state != 2) return;

                    for (int i = 0; i < AgedDays; i++)
                    {
                        int before = 0;
                        try { before = AgableHelper.GetAge(__0); } catch { }

                        // 无论 `OnAgeWine` 是否抛异常，只要 AGE_INT 没涨，就强制补一天。
                        bool aged = false;
                        try
                        {
                            WineHelper.OnAgeWine(__0);
                            aged = AgableHelper.GetAge(__0) > before;
                        }
                        catch { }

                        if (!aged)
                        {
                            // ⚠ 2026-11-24 玩家报「天然酒窖对劣酒扩展的酒不生效」。
                            //   反编译 HydroHooch（劣酒扩展）：它的 `OnAgeWine` 是 Prefix，且
                            //     `Traits.Ages(kind)` —— kind 2（fillerweed，劣酒本体）与 kind 5（混合）返回 false；
                            //     另外**已倒瓶**（`HYDROHOOCH_DECANTED_BOTTLE_TAG`）也直接 return false，
                            //   也就是那 mod 自己规定「这类酒不陈化」，原版陈化被整段跳过 → 我们的 +3 天自然落空。
                            //   本特质承诺的是「酿好的酒会陈化 3 天」，所以这里退到**原版陈化原语**
                            //   `AgableHelper.OnAge(item)`（AGE_INT +1、价值 +AGE_VALUE_MOD_PER_DAY）自己补一天，
                            //   绕过别人 Prefix 的拦截。只要「OnAgeWine 抛异常或调用后 AGE_INT 没涨」就这么做，
                            //   没被拦的酒仍然走原版全流程。
                            try { AgableHelper.OnAge(__0); } catch { }
                            if (!_loggedForcedAge)
                            {
                                _loggedForcedAge = true;
                                DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：这瓶酒的原版陈化被别的 mod 拦掉了（"
                                          + __0.identifier + "），改走 AgableHelper.OnAge 强制补陈化");
                            }
                        }
                    }

                    DiagSwitch.Log(Plugin.LogTag + " 天然酒窖：成品直接陈化 " + AgedDays + " 天（"
                              + __0.identifier + "，陈化 "
                              + AgableHelper.GetAge(__0) + " 天）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 天然酒窖：成品陈化失败 " + e.Message);
                }
            }
        }
    }
}

