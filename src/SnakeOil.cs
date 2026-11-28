using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 蛇油（0，绿）：开局获得 20 瓶纯淀粉梦尘，**这 20 瓶直接改名为「蛇油」**（设计稿 v5）。
    ///
    /// 原版口径（反编译核实）：
    ///   · 梦尘 item id = `dream_dust`（MedsItemDirectory.cs:41 / 工厂 :188-205），
    ///     出厂是「街头标准」（60~80% 纯度），而且它本身是 **2 级违禁品**；
    ///   · 「淀粉级」= 化学品纯度最低档 `starch_grade`（ChemicalProductHelper.cs:21/35，
    ///     ItemConditionList.cs:748 的 `CreateStarchGrade()`，modValue −95）；
    ///   · 评级要**两条一起写**：`ChemicalProductHelper.GradeProduct(item)` 会同时刷新
    ///     `CHEMICAL_PRODUCT_PURITY_TAG`（数值）和 purity 那个 ItemFeature（显示/成交判定）。
    ///     只手写其中一条会出现「tooltip 是淀粉级、报价仍按街头标准」的割裂。
    ///
    /// 注意：淀粉级毒品所有买毒品的顾客都**不收**（`WillAcceptNarcotic` 对 starch/junk 返回 false），
    /// 所以这 20 瓶只能自己吸或者当摆设——这是设计稿的意思（"蛇油"）。
    /// </summary>
    internal static class SnakeOil
    {
        internal const string DreamDustId = "dream_dust";

        /// <summary>设计稿：20 瓶。</summary>
        internal const int BottleCount = 20;

        /// <summary>淀粉级的纯度上限（GradeProduct 里 <30 就判淀粉级）。</summary>
        internal const int StarchMaxPurity = 29;

        /// <summary>我们自己发的蛇油标记（改名走 GetDisplayName 的 Postfix）。</summary>
        internal const string SnakeOilTag = "DSP_SNAKE_OIL_TAG";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSnakeOil);

        // ---------------- 成分：纯淀粉 ----------------
        // dream_dust 配方（ChemFinisherRecipe）：总量 2000 µL，有效成分 = dream_cap_extract（梦菇萃取液）
        private const int TotalVolume = 2000;
        private const string ActiveIngredientId = "dream_cap_extract";
        private const string StarchId = "starch";
        private const string PhysicalContaminantId = "physical_contaminant";
        private const string ChemicalContaminantId = "chemical_contaminant";

        /// <summary>
        /// 纯淀粉配方：淀粉 80% 以上、梦菇萃取液 4~7%、两种污染物各 1~3%。
        /// 纯度（有效成分占比）仍在 30% 以下 → 评级依旧落在「淀粉级」，
        /// 所以买毒品的顾客依然不收（设计稿要的就是这个）。
        /// </summary>
        private static void SetPureStarchComposition(GameItem item)
        {
            int active = RNG.GetRandomInt(80, 140);      // 4.0% ~ 7.0%
            int physical = RNG.GetRandomInt(20, 60);     // 1.0% ~ 3.0%
            int chemical = RNG.GetRandomInt(20, 60);     // 1.0% ~ 3.0%
            int starch = TotalVolume - active - physical - chemical;   // 82% ~ 90%

            ChemicalHelper.SetChemContentUL(item, ActiveIngredientId, active);
            ChemicalHelper.SetChemContentUL(item, StarchId, starch);
            ChemicalHelper.SetChemContentUL(item, PhysicalContaminantId, physical);
            ChemicalHelper.SetChemContentUL(item, ChemicalContaminantId, chemical);

            Debug.Log(Plugin.LogTag + " 蛇油：成分 = 淀粉 " + starch + "µL（"
                      + (starch * 100 / TotalVolume) + "%）/ 梦菇萃取液 " + active
                      + "µL / 污染物 " + (physical + chemical) + "µL");
        }

        /// <summary>
        /// 把我们发的梦尘在界面上显示成「蛇油」。
        /// 走 GetDisplayName 而不是自定义名字，是因为 tooltip 对自定义名字的格式是
        /// 「自定义名（本体名）」（GameItemElement.cs:987），会多出括号里那一坨。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.GetDisplayName))]
        internal static class DisplayNamePatch
        {
            private static void Postfix(GameItem __instance, ref string __result)
            {
                try
                {
                    if (__instance == null || !__instance.IsTag(SnakeOilTag)) return;
                    var name = ItemDisplayName();
                    if (!string.IsNullOrEmpty(name)) __result = name;
                }
                catch { }
            }
        }

        /// <summary>
        /// 化学成分检测器窗口的标题直接用 `currentScannedItem.name`（ChemScannerUIManager.cs:102），
        /// 不经过 GetDisplayName → 我们那个 Postfix 管不到，会显示「一小瓶"梦尘"」。
        /// 所以在这里再补一刀：扫的是蛇油就把标题改成蛇油。
        /// </summary>
        [HarmonyPatch(typeof(ChemScannerUIManager), "RefreshUI")]
        internal static class ScannerTitlePatch
        {
            private static void Postfix(ChemScannerUIManager __instance)
            {
                try
                {
                    if (__instance == null) return;
                    var item = __instance.currentScannedItem;
                    if (item == null || !item.IsTag(SnakeOilTag)) return;
                    if (__instance.productNameTMP == null) return;
                    __instance.productNameTMP.text = ItemDisplayName();
                }
                catch { }
            }
        }

        /// <summary>
        /// 「蛇油」这个名字（11 种语言的 CSV 里都有 dsp_snake_oil_item_name）。
        /// ⚠ 不缓存：切换语言后要立刻跟着变；这名字只在发蛇油/改标签/日志那几下用到，不热。
        /// </summary>
        private static string ItemDisplayName()
        {
            try { return Txt.Get("dsp_snake_oil_item_name"); } catch { }
            return "Snake Oil";
        }

        /// <summary>上次没发出去、等换天补发的瓶数（技能 §60：真放下才算数）。</summary>
        internal const string OwedKey = "dsp_snake_oil_owed_v1";

        /// <summary>幂等标记：20 瓶只在开局发一次（owner 2026-11-29 口径）。</summary>
        private const string GrantedKey = "dsp_snake_oil_granted";

        internal static void OnNewGame()
        {
            if (!Active) return;
            // 迁移兜底：老档 OwedKey 还有欠瓶 = 已发过，视为已 granted
            if (ModData.GetInt(OwedKey, 0) != 0 && !ModData.GetBool(GrantedKey, false))
            { try { ModData.SetBool(GrantedKey, true); } catch { } }
            if (ModData.GetBool(GrantedKey, false)) return;   // 只发一次（局中雄星壮志/心灵重编程器再拿到也不再发）
            ModData.SetInt(OwedKey, Fill(BottleCount));
            ModData.SetBool(GrantedKey, true);
        }

        /// <summary>换天补发：把上次没落地的瓶数再试一次；放不下就继续欠着，**不会重复发**。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    int owed = ModData.GetInt(OwedKey, 0);
                    if (owed <= 0) return;
                    int left = Fill(owed);
                    ModData.SetInt(OwedKey, left);
                    Debug.Log(Plugin.LogTag + " 蛇油：换天补发，" + (owed - left) + " 瓶已放下"
                              + (left > 0 ? "，" + left + " 瓶仍没放下" : ""));
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 蛇油：补发失败 " + e.Message); }
            }
        }

        /// <summary>发 count 瓶，返回**没放下**的瓶数（放不下的已销毁，不留孤儿）。</summary>
        private static int Fill(int count)
        {
            int made = 0;
            int failed = 0;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var item = ItemSpawner.Spawn(DreamDustId);
                    if (item == null)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 蛇油：造不出 " + DreamDustId);
                        break;
                    }

                    // 「纯淀粉」= 淀粉占大头（≥80%），有效成分（梦菇萃取液）只留一点点，
                    // 污染物极少。不能用 SetCompositionByPurity：它只按纯度随机切，
                    // 剩下的三种成分随机分，实测会切成「梦菇萃取液 15% / 淀粉 9% / 污染物 71%」
                    // 这种既不像淀粉、又卖不掉的组合（玩家反馈），所以直接按体积写死。
                    try
                    {
                        SetPureStarchComposition(item);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 蛇油：调成分失败 " + e.Message);
                    }
                    try
                    {
                        ChemicalProductHelper.GradeProduct(item);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 蛇油：重新评级失败 " + e.Message);
                    }

                    // 设计稿 v5 追补：蛇油不是真毒品，摘掉违禁品状态（tooltip 里那行「中级违禁品」+ 违禁品标签）
                    try
                    {
                        ContrabandHelper.RemoveContrabandStatus(item);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 蛇油：去违禁品失败 " + e.Message);
                    }

                    // 设计稿 v5：这 20 瓶梦尘直接改名为「蛇油」（显示名，identifier 不变，
                    // 所以仍是 dream_dust，成分/评级/违禁品判定都不受影响）
                    // 改名：**不能用自定义名字**（CUSTOM_NAME_TAG）—— tooltip 对带自定义名字的物品
                    // 会显示成「自定义名（本体名）」，玩家看到的就是「蛇油（一小瓶"梦尘"）」。
                    // 也不能只改 GameItem.name：本体那条名字会被容器/液量逻辑重算覆盖。
                    // 所以打自己的 tag，再在 GetDisplayName 的 Postfix 里统一返回「蛇油」。
                    try
                    {
                        GeneralHelper.SetCustomName(item, null);   // 保险：清掉可能残留的自定义名
                        item.EnableTag(SnakeOilTag);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 蛇油：改名失败 " + e.Message); }

                    // ⚠ 2026-11-24（玩家「主仓库没空间…直接不给」同一类坑）：`MoveItemToInventory` 是 **void**，
                    //   塞不进去只是不落地；只有 `parentInventory != null` 才算真放下（技能 §60）。
                    //   先退商店容器，仍放不下就销毁孤儿并如实告警 —— 别再造出「日志说发了、玩家手里没有」。
                    try { ModHelper.MoveItemToInventory(item); } catch { }
                    if (item.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(item); } catch { } }
                    if (item.parentInventory != null)
                    {
                        made++;
                    }
                    else
                    {
                        failed++;
                        Debug.LogWarning(Plugin.LogTag + " 蛇油：第 " + (i + 1) + " 瓶没放进任何容器（仓库满？），已销毁，等换天补发");
                        try { item.Destroy(); } catch { }
                    }
                }
                catch (Exception e)
                {
                    failed++;
                    Debug.LogWarning(Plugin.LogTag + " 蛇油：发第 " + (i + 1) + " 瓶失败 " + e.Message);
                }
            }

            string grade = "?";
            try { grade = ChemicalProductHelper.GetCurrentChemicalConditionId(null); } catch { }
            Debug.Log(Plugin.LogTag + " 蛇油：发了 " + made + " 瓶淀粉级梦尘（显示名「" + ItemDisplayName() + "」）"
                      + (failed > 0 ? "，" + failed + " 瓶没放下" : ""));
            return failed;
        }
    }
}
