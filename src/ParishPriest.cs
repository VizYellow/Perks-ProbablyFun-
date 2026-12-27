using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 街区神父（-2，绿，花 2 点）—— owner 2026-12-26 定稿（替换掉旧的「礼拜日」）：
    ///   街区神父 -2
    ///   右键食物可以对下层区民众施赈，根据食物的热量获得声望。特别地，荧光莓果酿也可以用于施赈。
    ///   下层区声望特权效果的翻倍。
    ///   每点下层区声望每日提供1点王尔德的恩惠。
    ///   2026-12-27 owner：「荧光莓果酿提供1点对应声望，阴光莓果酿0.5」「前者有多个变体，都是一样的，提供一点」。
    ///
    /// 实现：
    ///   · **施赈**：右键菜单多一行「施赈」（只在 FOOD 且自己的物品上显示）。点它时要求
    ///     「当前有顾客，且顾客是 FACTION_LOWER_LEVEL」→ 否则无效（行置灰）。
    ///     每名顾客只能施赈一次（按当前 StoreClientInstance 实例记，换顾客就重置）。
    ///     消耗 1 件食物，声望 = **0.05 + 热量/3000**（owner 给的公式；热量 = CALORIE_VALUE_TAG）。
    ///     走实例 `StoreReputation.ModReputation(double)`（能吃原版难度倍率；不带原版静态入口的 40 恩惠/点）。
    ///   · **下层区声望特权效果翻倍**：只翻数值型的几条（owner 认可的口径）——
    ///     有口皆碑 LLREFERAL（每天 +1 顾客 → +2）、差评 LLPOORREVIEWS（−1 → −2）、
    ///     守口如瓶 LLTIGHTLIPS（证据 1/2 → 1/4）、下层区传奇 LLPILLAR（折扣 15% → 30%）、
    ///     沦为猎物 LLTARGET（保险费用 ×2 → ×4）、市井传言 LLTIPS（4% → 8%）。
    ///   · **每日恩惠**：换天（BeginDay）/ 开局 / 开门时，按当时的下层区声望给 0.5 × 声望 王尔德恩惠；
    ///     0.5 的余数存进 ModData（`dsp_parish_priest_favor_rem`），下一天接着攒。每天只发一次。
    /// </summary>
    internal static class ParishPriest
    {
        internal const string PerkId = "dsp_parish_priest";

        /// <summary>施赈声望 = 基础 + 热量 / 这个数。</summary>
        internal const double AlmsBaseRep = 0.05;
        internal const double AlmsCalorieDivisor = 3000.0;

        /// <summary>每点下层区声望每天给的恩惠（owner 2026-12-26 08:17：0.5 → 1）。</summary>
        internal const double FavorPerRep = 1.0;

        private const string FavorDayKey = "dsp_parish_priest_favor_day";
        private const string FavorRemKey = "dsp_parish_priest_favor_rem";

        // 右键菜单那一行（由 SharedCigarette 的菜单扩容负责挂上去）
        internal static RichTextElement AlmsButton;
        internal const string AlmsButtonName = "nodeButtonAlms";
        internal const string ButtonTextKey = "dsp_parish_priest_menu";

        /// <summary>今天已经受赈过的顾客（按当前 StoreClientInstance 实例记：同一顾客只有一次）。</summary>
        private static readonly HashSet<object> _served = new HashSet<object>();

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkParishPriest);

        internal static void ResetSession()
        {
            try { _served.Clear(); } catch { }
        }

        private static int Today => StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;

        // ---------------------------------------------------------------- 施赈

        /// <summary>
        /// 2026-12-27 owner：荧光莓果酿/阴光莓果酿也能用于施赈 ——
        ///   · 荧光莓果酿（多个品质档变体，都一样）→ **1 点**下层区声望；
        ///   · 阴光莓果酿（掺合成酵母的假酒）→ **0.5 点**。
        /// 原版成品酒的 identifier 都是 `wine_bottle`（完成发酵后 WINE_CONTAINER_STATE=2，名字/立绘随品质变），
        /// 所以先按物品名字（和原版同一套 LocHelper 本地化名）认，认不到再用完成态 + WINE_COUNTERFEIT_TAG 兜底。
        /// </summary>
        private static bool TryGetAlmsWine(GameItem item, out double rep)
        {
            rep = 0;
            try
            {
                if (item == null || !string.Equals(item.identifier, "wine_bottle", StringComparison.Ordinal)) return false;
                bool bloom = false, gloom = false;
                try
                {
                    string bloomName = LocHelper.GetLocalizedItem("item_wine_bloomberry_name");
                    string gloomName = LocHelper.GetLocalizedItem("item_wine_gloomberry_name");
                    if (!string.IsNullOrEmpty(bloomName) && item.name == bloomName) bloom = true;
                    else if (!string.IsNullOrEmpty(gloomName) && item.name == gloomName) gloom = true;
                }
                catch { }
                if (!bloom && !gloom)
                {
                    bool finished = false;
                    try { finished = item.IsTag("WINE_CONTAINER_STATE") && item.GetTagReadonly("WINE_CONTAINER_STATE").GetInt() == 2; } catch { }
                    if (!finished) return false;
                    bool counterfeit = false;
                    try { counterfeit = item.IsTag("WINE_COUNTERFEIT_TAG"); } catch { }
                    if (counterfeit) gloom = true; else bloom = true;
                }
                if (bloom) { rep = 1.0; return true; }
                if (gloom) { rep = 0.5; return true; }
            }
            catch { }
            return false;
        }

        /// <summary>这一行显不显示：是 FOOD 或成品莓果酿、且是自己的物品（还要求特质在身）。</summary>
        internal static bool AlmsRowVisible(GameItem item)
        {
            if (!Active || item == null) return false;
            try
            {
                if (!GeneralHelper.IsItemOwned(item)) return false;
                double wineRep;
                if (TryGetAlmsWine(item, out wineRep)) return true;
                return item.IsGameItemType("FOOD");
            }
            catch { return false; }
        }

        /// <summary>现在点「施赈」有没有效：要有当前顾客、是下层区、且这位顾客还没受过赈。</summary>
        internal static bool CanAlms(GameItem item)
        {
            if (!AlmsRowVisible(item)) return false;
            try
            {
                var store = PlayerStore.Instance;
                var ci = store != null ? store.currentClientInstance : null;
                if (ci == null) return false;
                var bp = ci.GetClientBlueprint();
                if (bp == null) return false;
                if (!string.Equals(bp.clientFaction, "FACTION_LOWER_LEVEL", StringComparison.Ordinal)) return false;
                if (_served.Contains(ci)) return false;
                return true;
            }
            catch { return false; }
        }

        internal static double AlmsRepFor(GameItem item)
        {
            // 2026-12-27：荧光莓果酿 1 点 / 阴光莓果酿 0.5 点（先于热量公式）。
            double wineRep;
            if (TryGetAlmsWine(item, out wineRep)) return wineRep;
            int cal = 0;
            try
            {
                if (item != null && item.IsTag("CALORIE_VALUE_TAG"))
                    cal = item.GetTagReadonly("CALORIE_VALUE_TAG").GetInt();
            }
            catch { }
            if (cal < 0) cal = 0;
            return AlmsBaseRep + cal / AlmsCalorieDivisor;
        }

        internal static void AlmsFromMenu(GameItem item)
        {
            try
            {
                if (!Active || item == null) return;
                if (!AlmsRowVisible(item)) return;

                var store = PlayerStore.Instance;
                var ci = store != null ? store.currentClientInstance : null;
                var bp = ci != null ? ci.GetClientBlueprint() : null;
                if (ci == null || bp == null
                    || !string.Equals(bp.clientFaction, "FACTION_LOWER_LEVEL", StringComparison.Ordinal))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 街区神父：施赈无效（当前没有下层区顾客）");
                    return;
                }
                if (_served.Contains(ci))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 街区神父：这位顾客已经受过赈了（每客一次）");
                    return;
                }

                double gain = AlmsRepFor(item);
                int cal = 0;
                try { if (item.IsTag("CALORIE_VALUE_TAG")) cal = item.GetTagReadonly("CALORIE_VALUE_TAG").GetInt(); } catch { }

                bool applied = false;
                try
                {
                    var reps = store.storeReputations;
                    if (reps != null)
                    {
                        for (int i = 0; i < reps.Count; i++)
                        {
                            var rep = reps[i];
                            if (rep != null && string.Equals(rep.factionId, "FACTION_LOWER_LEVEL", StringComparison.Ordinal))
                            {
                                rep.ModReputation(gain);
                                applied = true;
                                break;
                            }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 街区神父：施赈加声望失败 " + e.Message); }
                if (!applied)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 街区神父：找不到下层区声望对象，施赈无效");
                    return;
                }

                _served.Add(ci);
                // 2026-12-27 owner：「用这个右键捐赠了酒之后，会返回一个酒瓶到原位置。」
                //   酒（荧光莓果酿/阴光莓果酿）施赈后不走 Destroy —— 走原版「喝完酒」同款
                //   `WineHelper.ResetToEmptyBottle(item)`：同一件物品就地变回空酒瓶（state=0、
                //   去掉酒精度/品质/违禁/危害标签、名字/立绘/价值回到酒瓶），留在原来的容器原位；
                //   其它食物仍 Destroy。
                bool wasWine = false;
                try { double wr; wasWine = TryGetAlmsWine(item, out wr); } catch { wasWine = false; }
                if (wasWine)
                {
                    try { WineHelper.ResetToEmptyBottle(item); } catch (Exception we) { Debug.LogWarning(Plugin.LogTag + " 街区神父：施赈后返回空酒瓶失败 " + we.Message); }
                }
                else
                {
                    try { item.Destroy(); } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 街区神父：施赈 " + item.identifier + "（" + (wasWine ? "酒" : ("热量 " + cal))
                          + "）→ 下层区声望 +" + gain.ToString("0.####") + (wasWine ? "（返空酒瓶）" : ""));
                SayAlmsThanks();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 街区神父：施赈失败 " + e.Message);
            }
        }

        /// <summary>
        /// 2026-12-27 owner：为受到捐赠的人写 6 句台词，随机抽一句（顾客说，`CLIENT` 气泡）。
        /// 文本键 dsp_parish_priest_thanks_1..6。
        /// </summary>
        private static void SayAlmsThanks()
        {
            try
            {
                int n = UnityEngine.Random.Range(1, 7);
                string key = "dsp_parish_priest_thanks_" + n;
                string text = Txt.Get(key);
                if (string.IsNullOrEmpty(text) || text == key) return;
                var d = new Dialogue();
                d.priority = Dialogue.DEFAULT_PRIORITY + 1;
                d.SetText("CLIENT", text);
                try { DialogUIManager.Instance.StartDialogue(d); }
                catch (Exception de) { Debug.LogWarning(Plugin.LogTag + " 街区神父：施赈台词播放失败 " + de.Message); }
                DiagSwitch.Log(Plugin.LogTag + " 街区神父：受赈者台词 " + key + " → " + text);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 街区神父：施赈台词失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 下层区声望特权效果翻倍

        /// <summary>有口皆碑（每天 +1 顾客 → +2）/ 差评（−1 → −2）。</summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class DoubledCustomerCountPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    if (StoreReputation.IsPerkUnlocked("LLREFERAL") && RNG.Roll(100)) __result += 1;
                    if (StoreReputation.IsPerkUnlocked("LLPOORREVIEWS") && RNG.Roll(100)) __result -= 1;
                }
                catch { }
            }
        }

        /// <summary>守口如瓶：证据 1/2 → 1/4。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.ApplyCrimeModifier), new[] { typeof(string), typeof(int) })]
        internal static class DoubledTightLipsPatch
        {
            private static void Postfix(string factionId, int value, ref int __result)
            {
                if (!Active) return;
                try
                {
                    if (string.Equals(factionId, "FACTION_LOWER_LEVEL", StringComparison.Ordinal)
                        && StoreReputation.IsPerkUnlocked("LLTIGHTLIPS"))
                        __result = value / 4;
                }
                catch { }
            }
        }

        /// <summary>下层区传奇：网络升级折扣 15% → 30%。</summary>
        [HarmonyPatch(typeof(NetworkUpgrade), nameof(NetworkUpgrade.GetCost))]
        internal static class DoubledPillarUpgradeCostPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    if (StoreReputation.IsPerkUnlocked("LLPILLAR"))
                        __result = Mathf.RoundToInt(__result * (0.70f / 0.85f));
                }
                catch { }
            }
        }

        /// <summary>下层区传奇：商店里「买价 −15%」的特征 → −30%。</summary>
        [HarmonyPatch(typeof(ItemFeatureList), nameof(ItemFeatureList.DiscountBuy15))]
        internal static class DoubledPillarDiscountPatch
        {
            private static void Postfix(ItemFeature __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    if (StoreReputation.IsPerkUnlocked("LLPILLAR"))
                        __result.SetPreExposedValueMod(-30);
                }
                catch { }
            }
        }

        /// <summary>沦为猎物：保险费用 ×2 → ×4（服务费那条；夜间被偷概率那半条未翻）。</summary>
        [HarmonyPatch(typeof(StoreService), nameof(StoreService.UpdateCost))]
        internal static class DoubledTargetInsuranceCostPatch
        {
            private static void Postfix(StoreService __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    if (string.Equals(__instance.id, "INSURANCE_SERVICE", StringComparison.Ordinal)
                        && StoreReputation.IsPerkUnlocked("LLTARGET"))
                        __instance.cost *= 2;
                }
                catch { }
            }
        }

        /// <summary>市井传言：每开门 4% → 8%（多掷一次 4%）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnLateShutterOpen))]
        internal static class DoubledTipsPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    if (StoreReputation.IsPerkUnlocked("LLTIPS") && RNG.Roll(4))
                        StoreStation.Instance.storeEventManager.PickRumorEvent();
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 每日：0.5 × 下层区声望 → 王尔德恩惠

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { DailyFavor("换天"); }
        }

        internal static void DailyFavor(string reason)
        {
            if (!Active) return;
            try
            {
                int today = Today;
                if (today < 0) return;
                if (ModData.GetInt(FavorDayKey, -1) == today) return;   // 今天已经发过

                var store = PlayerStore.Instance;
                if (store == null) return;

                int rep = StoreReputation.GetLLReputation();
                if (rep <= 0)
                {
                    ModData.SetInt(FavorDayKey, today);
                    return;
                }

                // owner 2026-12-26 08:17 改回：1 点下层区声望 = 每天 1 点王尔德恩惠。
                int give = rep;
                if (give > 0) store.wildFavor += give;
                ModData.SetInt(FavorDayKey, today);
                DiagSwitch.Log(Plugin.LogTag + " 街区神父：每日恩惠 下层区声望 " + rep + " → 王尔德恩惠 +"
                          + give + "（当前 " + store.wildFavor + "，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 街区神父：每日恩惠失败 " + e.Message);
            }
        }
    }
}
