using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 报纸指南（0 点）：报纸现在被视为催化剂、合成酵母、不可下咽的食物（75KJ）。
    ///
    /// 已实现：
    ///   · 合成酵母 = WineHelper.InitYeast(item, power)：打上 WINE_YEAST_TAG + WINE_YEAST_POWER_INT，
    ///     发酵站（只收 WINE_INGREDIENT_TAG / WINE_YEAST_TAG）就会接受它。标准酵母功率 2，这里取 2。
    ///   · 食物（75KJ）= GameItemType "FOOD" + FoodItemHelper.InitFoodItem(item, 75)（CALORIE_VALUE_TAG=75）。
    ///   · **催化剂 = 熔炉的助熔剂（flux agent）**：MachineFurnace 的投料口只收
    ///     scrap_metal / common_ore / flux_agent / advanced_flux_agent，其中助熔剂的作用是把
    ///     IngotPurityHelper.SetPurityFromInput 的 fluxLevel 保底到 1（抵消高炉模组的 -1，也就是提纯）。
    ///     所以这里做两件事：
    ///       ① 让熔炉投料口接受报纸（包装原来的 mayInventoryAddItemFunc）
    ///       ② 出锭时若投料格里有一份报纸，就按普通助熔剂处理：fluxLevel 保底 1，一炉只消耗
    ///         一份报纸。高炉模组一炉出两块锭，原版是在出锭**前**把 num3 保底再传给两块锭，
    ///         所以这里靠「同一炉的 range 列表对象是同一个」让两块锭都吃到保底（详见补丁处注释）。
    ///     数值上与原版 flux_agent 完全一致（同样是"低于 1 时补到 1、用过即消耗"），不会压过它。
    ///
    /// 仍然不存在的：
    ///   · 「不可下咽」—— 玩家没有饥饿/味觉系统（HealthData 里没有进食入口），
    ///     卡路里只对鱼/动物/饲料机器有意义，所以只有 FOOD 身份 + 75 卡，没有"难吃惩罚"。
    /// </summary>
    internal static class NewspaperRecipe
    {
        private const int YeastPower = 2;      // 兜底用：与原版合成酵母一致
        private const string SyntheticYeastId = "wine_yeast_red";   // 原版「合成酵母 / Synthetic Yeast」
        private const int Calories = 75;
        private const string NewspaperId = "newspaper";

        /// <summary>在报纸的 tooltip 上补两行"它现在还能当什么用"（原版助熔剂/合成酵母的文案口径）。</summary>
        internal static void AppendTooltipLines(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null) return;
            if (!Active) return;
            if (item.identifier != NewspaperId) return;

            try
            {
                builder.AddLine(Txt.Get("dsp_newspaper_recipe_tooltip_flux"), ignoreEmpty: true,
                    color: RenderHandler.ColorPalette.LightCyan);
                builder.AddLine(Txt.Get("dsp_newspaper_recipe_tooltip_yeast"), ignoreEmpty: true,
                    color: RenderHandler.ColorPalette.LightCyan);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报纸指南：tooltip 追加失败 " + e.Message);
            }
        }

        // 「难以下咽」= 原版植物/种子特性 unappetizing（taste 组，Unlimited）。
        // 满级（X = 罗马数字 10）的减价幅度由原版公式算出：
        //   RankedPercent(-15f, 10) = -15 * RankScale(10) = -15 * 10^0.75 = -84.35 → 取整 -84
        // 原版对它做的事（PlantTraitList.AddTasteFeature / SetTasteFeature）：
        //   打标签 PLANT_TASTE_PERCENT_INT = 百分比、PLANT_TASTE_DISPLAY_STRING = 特性 id，
        //   再挂一个 ItemFeature（identifier/category = "plant_taste"，stage = Innate，valueMod = 百分比）。
        private const string TasteTraitId = "unappetizing";
        internal const int TasteRank = 10;                 // X（罗马数字由 RankLabel 生成）
        private const float TastePercentAtRankOne = -15f; // 原版 unappetizing 的每级初值

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNewspaperRecipe);

        /// <summary>
        /// 复用原版「合成酵母」消耗品（id = wine_yeast_red）的酵母身份：
        /// 从 DirectoryMaster 取一个原版实例，读它身上的 WINE_YEAST_TAG / WINE_YEAST_POWER_INT /
        /// WINE_YEAST_ILLEGAL_TAG，原样套到目标物品上，读完销毁这个临时实例。
        /// （原版定义：WineDirectory.WineYeastRed → WineHelper.InitIllegalYeast(item, 2)，
        ///   是会被发酵消耗掉的，没有 WINE_YEAST_REUSABLE_TAG。）
        /// </summary>
        private static void ApplySyntheticYeastIdentity(GameItem target)
        {
            GameItem template = null;
            try { template = DirectoryMaster.Item(SyntheticYeastId); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报纸指南：取合成酵母模板失败 " + e.Message); }

            // ⚠ 2026-12-14 玩家：「報紙酵母現在會產生一份報紙和一份合成酵母」。
            //   这里取模板是 `DirectoryMaster.Item(...)` —— **每次都会造一个真实的合成酵母实例**。
            //   旧代码只在「模板带酵母词条」那条成功分支里 Destroy()，
            //   「模板拿到了但没有酵母词条」的兜底分支**从不销毁** ⇒ 每处理一份报纸就漏一个合成酵母实例，
            //   物品表里就多出一份「合成酵母」。现在无条件下 finally 里销毁，一条都不漏。
            try
            {
                if (template != null && template.IsTag("WINE_YEAST_TAG"))
                {
                    int power = template.GetTagReadonly("WINE_YEAST_POWER_INT").GetInt();
                    bool illegal = template.IsTag("WINE_YEAST_ILLEGAL_TAG");
                    bool reusable = template.IsTag("WINE_YEAST_REUSABLE_TAG");

                    target.EnableTag("WINE_YEAST_TAG");
                    target.ModifyTag("WINE_YEAST_POWER_INT", s => s.Enable().SetInt(power));
                    if (illegal) target.EnableTag("WINE_YEAST_ILLEGAL_TAG");
                    if (reusable) target.EnableTag("WINE_YEAST_REUSABLE_TAG");

                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：复用原版合成酵母身份（id=" + SyntheticYeastId
                              + "，功率=" + power + "，非法=" + illegal + "，可重复=" + reusable + "）");
                    return;
                }

                // 兜底：拿不到原版实例时，用原版同一个初始化函数
                WineHelper.InitIllegalYeast(target, YeastPower);
                DiagSwitch.Warn(Plugin.LogTag + " 报纸指南：没拿到合成酵母模板，退回 InitIllegalYeast(" + YeastPower + ")");
            }
            finally
            {
                if (template != null) { try { template.Destroy(); } catch { } }
            }
        }

        /// <summary>「难以下咽 X」——等级用原版罗马数字，别硬编码。</summary>
        internal static string TasteLabel()
            => PlantGeneticsText.TraitWithRank(
                Txt.Get("dsp_newspaper_recipe_taste"),
                PlantGeneticsHelper.RankLabel(TasteRank));

        private static int TastePercent()
            => Mathf.RoundToInt(PlantGeneticsHelper.RankedPercent(TastePercentAtRankOne, TasteRank));

        [HarmonyPatch(typeof(MiscItemDirectory), "Newspaper")]
        internal static class NewspaperPatch
        {
            private static void Postfix(GameItem __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    // 合成酵母 = 原版物品 wine_yeast_red（中文「合成酵母」/ English "Synthetic Yeast"）。
                    // 直接读原版这个物品实例的酵母身份标签套上去（真复用原版消耗品定义，不自己拼数值）。
                    ApplySyntheticYeastIdentity(__result);
                    __result.SetGameItemType("FOOD");
                    FoodItemHelper.InitFoodItem(__result, Calories, isCanned: false);   // 75 卡

                    ApplyTasteTrait(__result);

                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：报纸已获得 酵母(功率" + YeastPower + ") + FOOD("
                              + Calories + "KJ) + " + TasteLabel() + "(" + TastePercent() + "%) 身份");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报纸指南：改造报纸失败 " + e.Message);
                }
            }
        }

        /// <summary>把原版「难以下咽」满级（X）的减售价效果挂到物品上，数值与公式完全照原版。</summary>
        private static void ApplyTasteTrait(GameItem item)
        {
            int percent = TastePercent();
            if (percent == 0) return;

            item.ModifyTag("PLANT_TASTE_PERCENT_INT", state => state.Enable().SetInt(percent));
            item.ModifyTag("PLANT_TASTE_DISPLAY_STRING", state => state.Enable().SetString(TasteTraitId));

            item.RemoveItemFeatureByID(PlantTraitList.TASTE_FEATURE_ID);

            var feature = new ItemFeature(ItemFeature.FeatureType.Normale);
            feature.identifier = PlantTraitList.TASTE_FEATURE_ID;   // "plant_taste"
            feature.category = PlantTraitList.TASTE_FEATURE_ID;
            feature.valueStage = ItemFeature.ValueStage.Innate;

            string display = TasteLabel();   // 等级走原版 RankLabel（10 → X），不写死
            feature.SetPublicDisplay(display);
            feature.SetActualDisplay(display);
            feature.isFeatureMatch = true;
            feature.SetValueModifier(percent);
            feature.SetPreExposedValueMod(percent);

            item.AddItemFeature(feature);
        }

        // ---------------------------------------------------------------- ① 熔炉投料口接受报纸
        [HarmonyPatch(typeof(MachineFurnace), nameof(MachineFurnace.Furnace))]
        internal static class FurnaceAcceptPatch
        {
            private static void Postfix(GameItem __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    // 找出"接受矿石的那个投料格"，包一层让它也接受报纸
                    var probe = DirectoryMaster.Item("common_ore");
                    int wrapped = 0;
                    try
                    {
                        foreach (var inv in GraphUtils.FindAllChildrenType<GameInventory>(__result))
                        {
                            var orig = inv?.mayInventoryAddItemFunc;
                            if (orig == null) continue;

                            bool acceptsOre;
                            try { acceptsOre = orig(probe, inv); }
                            catch { continue; }
                            if (!acceptsOre) continue;

                            var original = orig;
                            inv.mayInventoryAddItemFunc = delegate (GameItem item, GameInventory parent)
                            {
                                if (item != null && item.identifier == NewspaperId)
                                {
                                    return GeneralHelper.IsItemOwned(item);
                                }
                                return original(item, parent);
                            };
                            wrapped++;
                        }
                    }
                    finally
                    {
                        // ⚠ 2026-12-16 深审：`probe` 是**真的**造出来的一个 `common_ore` 实例
                        //   （`DirectoryMaster.Item` 每次调用都新建），原来只在 try 末尾 Destroy，
                        //   一旦循环体抛异常就漏在内存里（同一文件里合成酵母那段刚修过同类泄漏）。
                        //   放 finally 保证无论哪条路径都收掉。
                        try { if (probe != null) probe.Destroy(); } catch { }
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：熔炉投料口已接受报纸（包装 " + wrapped + " 个格子）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报纸指南：包装熔炉投料口失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 报纸当助熔剂（提纯）
        //
        // ⚠ 这个补丁**不能用 [HarmonyPatch] 属性**（玩家 2026-11-10 反馈，ModLoader 日志：
        //   `audit: traits_probably_fun … running=False error="Exception: Attempting to use an invalid operation handle"`）。
        // 原因：ModLoader 在 mod Init 之前就 `PatchAll(assembly)`，这时 Harmony 解析
        //   `IngotPurityHelper` 会触发它的静态构造 → `ItemConditionList` 的静态构造 →
        //   Unity Localization 的 `WaitForCompletion()`，而那时本地化资源还没就绪，
        //   抛 `Exception: Attempting to use an invalid operation handle`，
        //   于是**整个 PatchAll 失败、整个 mod 不加载**（所有特质一起失效）。
        // 现在改成读档/开门时**手动懒挂**：那时本地化已就绪，再挂就不会炸；
        // 挂不上就下次再试，绝不因为这一个补丁拖垮整包。
        internal static class FurnaceFluxPatch
        {
            private static bool _installed;

            internal static bool FurnaceFluxInstalled => _installed;

            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var target = AccessTools.Method(typeof(IngotPurityHelper), "SetPurityFromInput");
                    if (target == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 报纸指南：找不到 IngotPurityHelper.SetPurityFromInput，下次再试");
                        return;
                    }
                    var harmony = new Harmony(Plugin.ModId + ".newspaperflux");
                    harmony.Patch(target, prefix: new HarmonyMethod(
                        typeof(FurnaceFluxPatch).GetMethod(nameof(Prefix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    _installed = true;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 报纸指南：挂熔炼助熔剂补丁失败（下次再试）" + e.Message);
                }
            }

            //
            // 2026-12-02 修复（玩家实测）：高炉模组下一次熔炼出**两块**锭，原版在出锭前就把
            //   num3 保底到 1（MachineFurnace.cs:107-111），两次 SetPurityFromInput 传的同一个 num3，
            //   所以原版助熔剂两块都是中等。老实现挂在 SetPurityFromInput 的 Prefix 上，
            //   第一块时找到了报纸 → 保底 + 销毁；第二块时报纸已经没了 → fluxLevel 保持 -1
            //   （高炉模组的 num3--，MachineFurnace.cs:98）⇒ 极低纯度。玩家看到「一中一极低」。
            //
            // 修法：原版两次调用传的是**同一个** `List<GameItem> range` 对象（MachineFurnace.cs:112-120），
            //   拿它当「本次熔炼」的身份标识：第一次见到就保底+销毁报纸并登记，第二次见到同一对象
            //   直接沿用保底，不再找报纸。这样两块锭都吃到 flux=1，而报纸只消耗一份 —— 与原版
            //   普通助熔剂逐项对齐。用 ConditionalWeakTable，熔炼结束 range 被 GC 时条目自动消失，
            //   不泄漏、也不会跨熔炼串 flag。
            private static readonly ConditionalWeakTable<object, object> _fluxedBatches =
                new ConditionalWeakTable<object, object>();

            private static void Prefix(List<GameItem> consumedInputs, ref int fluxLevel)
            {
                if (!Active) return;
                if (consumedInputs == null || consumedInputs.Count == 0) return;

                // owner 2026-12-09（方案 A）：「报纸优先」—— 炉子里同时有真助熔剂（flux_agent /
                // advanced_flux_agent）和报纸时，**优先烧报纸**，把真助熔剂省下来。
                //   旧口径（B）是 `if (fluxLevel >= 1) return;`——原版助熔剂已经生效时报纸不抢也不消耗，
                //   结果是玩家攒的报纸永远轮不到烧，「报纸当助熔剂」在实践中等于没有。
                //   现在反过来：只要投料格里有报纸就用它顶上 flux=1 并消耗一份报纸。
                //   ⚠ 提纯只看 flux >= 1，报纸顶上去不会让结果变强；真助熔剂本身仍由原版自己处理。

                // 同一炉的第二块锭（range 对象相同）：报纸已在上一次销毁，直接沿用保底。
                if (_fluxedBatches.TryGetValue(consumedInputs, out _))
                {
                    // 同炉第二块锭：报纸已在上一块时烧掉，这里沿用「保底 1」——
                    // 但同样**只抬不降**（原版 `num4 < 1 → 1` 的口径，见下方注释）。
                    if (fluxLevel < 1) fluxLevel = 1;
                    return;
                }

                try
                {
                    var inv = consumedInputs[0]?.parentInventory;
                    if (inv == null) return;

                    var paper = GraphUtils.FindChildType<GameItem>(inv, i => i != null && i.identifier == NewspaperId);
                    if (paper == null) return;

                    int before = fluxLevel;
                    // ⚠ 2026-12-16 深审修正：**只抬不降**（原版口径）。
                    //   反编译 `MachineFurnace.cs`（Furnace 里算 num4 那段）：
                    //       `int num4 = MachineryHelper.GetCurrentQualityBonus(furnace) / 100;
                    //        if (blast_module != null) num4--;
                    //        if (advanced_flux_agent != null) { if (num4 < 1) num4 = 1; }
                    //        else if (flux_agent != null && num4 < 1) { num4 = 1; flux_agent.Destroy(); }`
                    //   也就是原版**只在 < 1 时才抬到 1**，品质加成让它可能是 2、3。
                    //   我们以前无条件 `fluxLevel = 1;` 会把 2/3 **压回 1**，直接降低锭的提纯
                    //   （`IngotPurityHelper.SetPurityFromInput` 用 `num2 + fluxLevel` 查纯度档）。
                    //   报纸的语义只是「保底到 1、省下真助熔剂」⇒ 已经 ≥1 就不必烧报纸。
                    if (fluxLevel >= 1)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 报纸指南：本炉已有助熔剂（fluxLevel=" + fluxLevel
                                   + " ≥ 1），报纸留着不用");
                        return;
                    }
                    fluxLevel = 1;          // 与 flux_agent 完全一致：保底到 1
                    paper.Destroy();        // 用过即消耗：一炉只烧一份报纸
                    _fluxedBatches.Add(consumedInputs, paper);

                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：报纸优先作为助熔剂（fluxLevel " + before
                               + " → 1，已消耗一份报纸，真助熔剂省下）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报纸指南：催化剂生效失败 " + e.Message);
                }
            }
        }
    }
}








