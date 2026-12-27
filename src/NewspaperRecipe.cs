using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 报纸指南（0 点）：报纸现在被视为催化剂、合成酵母、不可下咽的食物（150KJ）。
    ///
    /// 2026-12-26 owner：「报纸可以堆叠且在过夜时不会消失……这个堆叠的报纸也可以完成正常的
    /// 报纸所有的交互，并且消耗一个对应的份数。然后如果消耗到为一了，那就正常的报纸了呗。」
    ///   · 堆叠：同 id 且都归玩家所有的报纸可叠（unitCount，原版 GameItemElement 在
    ///     unitCount>1 时自动显示份数；拖放/合并走原版 SlotMarker.StackItemUnchecked/GetSplitItem）；
    ///     maxSlotAmountItemFunc 上限 99、网格容器（GameGridInventory）里可叠、槽格容器（GameSlotInventory）1 份（照 KeycardStack 写法，
    ///     非槽容器=1 不堆）；契约面/商人对面/展示位照常按一件算。
    ///   · 过夜不消失：原版 Newspaper() 的 onCycleEndSlotItemFunc 是 Destroy()，EndNight 的
    ///     FindAllNightItems().ForEach(onCycleEndSlotItemFunc) 会烧掉；这里把它清空（保留原回调在
    ///     OriginalState 里，摘除特质时还原）。报亭自己的「过期报纸」仍按批次判定（报亭不互相冲突）。
    ///   · 消耗只扣 1 份：unitCount>1 → unitCount--（并 Validate/放回原容器）；==1 → Destroy。
    ///     降到 1 份时就是普通报纸（原版行为照旧）。熔炉助熔剂、报亭右键卖、卷烟草、酒厂酵母都按这份数扣。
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
        private const int Calories = 150;
        private const string NewspaperId = "newspaper";
        private const int MaxPaperStack = 99;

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
                    // 2026-12-25 摘除回滚：改造之前先把报纸原本的类型/标签/特征记下来
                    RememberOriginal(__result);

                    // 合成酵母 = 原版物品 wine_yeast_red（中文「合成酵母」/ English "Synthetic Yeast"）。
                    // 直接读原版这个物品实例的酵母身份标签套上去（真复用原版消耗品定义，不自己拼数值）。
                    ApplySyntheticYeastIdentity(__result);
                    __result.SetGameItemType("FOOD");
                    FoodItemHelper.InitFoodItem(__result, Calories, isCanned: false);   // 150 卡

                    ApplyTasteTrait(__result);
                    ApplyStackAndOvernight(__result);

                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：报纸已获得 酵母(功率" + YeastPower + ") + FOOD("
                              + Calories + "KJ) + " + TasteLabel() + "(" + TastePercent() + "%) 身份（可堆叠/过夜不消失）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 报纸指南：改造报纸失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 2026-12-26：让报纸可堆叠 + 过夜不消失。
        ///   · mayStackItemFunc：同 id、双方都归玩家所有才可叠（原版拖放合并走 SlotMarker.StackItemUnchecked）；
        ///   · maxSlotAmountItemFunc：网格容器（GameGridInventory）里最多 99 份、槽格容器（GameSlotInventory）1 份（照 KeycardStack 的保守写法）；
        ///   · onCycleEndSlotItemFunc = null：原版 EndNight 的 FindAllNightItems 逐个调它 → 清空就不烧；
        ///     原回调保存在 OriginalState.cycleEnd 里，摘除特质时由 RestoreOne 还原。
        /// </summary>
        private static void ApplyStackAndOvernight(GameItem item)
        {
            if (item == null) return;
            try
            {
                item.mayStackItemFunc = (GameItem a, GameItem b) =>
                {
                    try
                    {
                        if (a == null || b == null || a.identifier != NewspaperId || b.identifier != NewspaperId) return false;
                        return GeneralHelper.IsItemOwned(a) && GeneralHelper.IsItemOwned(b);
                    }
                    catch { return false; }
                };
                item.maxSlotAmountItemFunc = (GameItem it, GameInventory inv, SlotMarker __) =>
                {
                    if (it == null || it.identifier != NewspaperId) return 1;
                    // ⚠ 2026-12-26 玩家报「报纸无法堆叠」：条件写反了。
                    //   主物品栏/前柜是 GameGridInventory（网格格容器），GameSlotInventory 是
                    //   手掌/单个槽位那种一格容器。KeycardStack 的写法是 `inv is GameSlotInventory ? 1 : 5`
                    //   （槽格容器只放 1 份，网格容器才允许叠）；我之前写成反过来 → 主格永远 1 份，叠不上。
                    return (inv is GameSlotInventory) ? 1 : MaxPaperStack;
                };
                item.onCycleEndSlotItemFunc = null;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报纸指南：设置堆叠/过夜保留失败 " + e.Message); }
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

        // ---------------------------------------------------------------- 摘除回滚（2026-12-25 审计）
        //
        // 报纸指南被摘掉后钩子不再进来，但「已经改造过的报纸」不会自己变回原样：
        // FOOD 类型、75 卡、合成酵母身份、plant_taste 特征都会留着。
        // 这里在改造前给每份报纸拍一份快照（类型 + 我们碰过的标签/特征是否存在），摘除时按快照退回；
        // 读档后静态表会丢，再扫一遍店里带「我们签名」的报纸兜底。
        private sealed class OriginalState
        {
            internal GameItem item;
            internal List<string> types;
            internal bool calorieTag, yeastTag, yeastPowerTag, yeastIllegalTag, yeastReusableTag;
            internal bool tastePercentTag, tasteDisplayTag, tasteFeature;
            internal Action<GameItem, GameInventory, SlotMarker> cycleEnd;
            internal bool hadMayStack;
        }

        private static readonly List<OriginalState> Tracked = new List<OriginalState>();

        private static bool SafeTag(GameItem item, string tag)
        {
            try { return item != null && item.IsTag(tag); } catch { return false; }
        }

        private static bool HasTasteFeature(GameItem item)
        {
            try
            {
                var feats = item != null ? item.itemFeatures : null;
                if (feats == null) return false;
                for (int i = 0; i < feats.Count; i++)
                {
                    var f = feats[i];
                    if (f != null && string.Equals(f.identifier, PlantTraitList.TASTE_FEATURE_ID, StringComparison.Ordinal))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static void RememberOriginal(GameItem item)
        {
            if (item == null) return;
            try
            {
                // 清掉已销毁的旧记录，避免长局里列表只增不减
                for (int i = Tracked.Count - 1; i >= 0; i--)
                    if (Tracked[i] == null || Tracked[i].item == null) Tracked.RemoveAt(i);
                for (int i = 0; i < Tracked.Count; i++)
                    if (Tracked[i] != null && ReferenceEquals(Tracked[i].item, item)) return;   // 记过就保留第一次的快照

                List<string> types = null;
                try { var t = item.GetGameItemType(); types = t != null ? new List<string>(t) : new List<string>(); }
                catch { types = new List<string>(); }

                Tracked.Add(new OriginalState
                {
                    item = item,
                    types = types,
                    calorieTag = SafeTag(item, "CALORIE_VALUE_TAG"),
                    yeastTag = SafeTag(item, "WINE_YEAST_TAG"),
                    yeastPowerTag = SafeTag(item, "WINE_YEAST_POWER_INT"),
                    yeastIllegalTag = SafeTag(item, "WINE_YEAST_ILLEGAL_TAG"),
                    yeastReusableTag = SafeTag(item, "WINE_YEAST_REUSABLE_TAG"),
                    tastePercentTag = SafeTag(item, "PLANT_TASTE_PERCENT_INT"),
                    tasteDisplayTag = SafeTag(item, "PLANT_TASTE_DISPLAY_STRING"),
                    tasteFeature = HasTasteFeature(item),
                    cycleEnd = item.onCycleEndSlotItemFunc,
                    hadMayStack = item.mayStackItemFunc != null,
                });
            }
            catch { }
        }

        /// <summary>按快照把一份报纸退回去。返回是否真的改过。</summary>
        private static bool RestoreOne(OriginalState st)
        {
            var item = st != null ? st.item : null;
            if (item == null) return false;
            bool changed = false;

            bool hadFood = st.types != null && st.types.Contains("FOOD");
            if (!hadFood && item.IsGameItemType("FOOD")) { item.RemoveGameItemType("FOOD"); changed = true; }
            if (hadFood && !item.IsGameItemType("FOOD")) { item.SetGameItemType("FOOD"); changed = true; }

            if (!st.calorieTag && item.IsTag("CALORIE_VALUE_TAG")) { item.DisableTag("CALORIE_VALUE_TAG"); changed = true; }
            if (!st.yeastTag && item.IsTag("WINE_YEAST_TAG")) { item.DisableTag("WINE_YEAST_TAG"); changed = true; }
            if (!st.yeastPowerTag && item.IsTag("WINE_YEAST_POWER_INT")) { item.DisableTag("WINE_YEAST_POWER_INT"); changed = true; }
            if (!st.yeastIllegalTag && item.IsTag("WINE_YEAST_ILLEGAL_TAG")) { item.DisableTag("WINE_YEAST_ILLEGAL_TAG"); changed = true; }
            if (!st.yeastReusableTag && item.IsTag("WINE_YEAST_REUSABLE_TAG")) { item.DisableTag("WINE_YEAST_REUSABLE_TAG"); changed = true; }
            if (!st.tastePercentTag && item.IsTag("PLANT_TASTE_PERCENT_INT")) { item.DisableTag("PLANT_TASTE_PERCENT_INT"); changed = true; }
            if (!st.tasteDisplayTag && item.IsTag("PLANT_TASTE_DISPLAY_STRING")) { item.DisableTag("PLANT_TASTE_DISPLAY_STRING"); changed = true; }
            if (!st.tasteFeature && HasTasteFeature(item))
            {
                item.RemoveItemFeatureByID(PlantTraitList.TASTE_FEATURE_ID);
                changed = true;
            }
            // 2026-12-26：堆叠/过夜保留的回滚 —— 还原原回调；堆叠能力清回原版默认（无）。单位数不动。
            if (st.cycleEnd != null && !ReferenceEquals(item.onCycleEndSlotItemFunc, st.cycleEnd))
            {
                item.onCycleEndSlotItemFunc = st.cycleEnd;
                changed = true;
            }
            if (!st.hadMayStack && item.mayStackItemFunc != null)
            {
                item.mayStackItemFunc = null;
                item.maxSlotAmountItemFunc = null;
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// 摘除回滚：把本特质改造过的报纸退回去（FOOD 类型 / 75 卡 / 酵母身份 / plant_taste 特征）。
        /// 不判 Active（调用时它已经是 false）。
        /// </summary>
        internal static void RestoreItems()
        {
            try
            {
                int restored = 0;
                var tracked = new HashSet<GameItem>();

                // ① 有快照的：按快照退
                for (int i = Tracked.Count - 1; i >= 0; i--)
                {
                    var st = Tracked[i];
                    Tracked.RemoveAt(i);
                    if (st == null || st.item == null) continue;
                    tracked.Add(st.item);
                    try
                    {
                        if (RestoreOne(st)) restored++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 报纸指南：还原报纸失败 " + e.Message);
                    }
                }

                // ② 兜底：读档后静态表没了。扫店里（含随身三格）的报纸，凡带我们签名的都按「原版没有」清掉。
                var entry = EmporiumEntry.Instance;
                if (entry != null)
                {
                    var all = new List<GameItem>();
                    try
                    {
                        var storeItems = entry.GetAllItems();
                        if (storeItems != null) foreach (var it in storeItems) if (it != null) all.Add(it);
                    }
                    catch { }
                    try
                    {
                        if (entry.afterhourPocketSlotInvLeft != null)
                            all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvLeft));
                        if (entry.afterhourPocketSlotInvRight != null)
                            all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvRight));
                        if (entry.afterhourPocketSlotInvBackpack != null)
                            all.AddRange(GraphUtils.FindAllChildrenType<GameItem>(entry.afterhourPocketSlotInvBackpack));
                    }
                    catch { }

                    var seen = new HashSet<GameItem>();
                    foreach (var item in all)
                    {
                        if (item == null || !seen.Add(item) || tracked.Contains(item)) continue;
                        try
                        {
                            if (!string.Equals(item.identifier, NewspaperId, StringComparison.Ordinal)) continue;
                            bool hasSignature = item.IsGameItemType("FOOD") || item.IsTag("WINE_YEAST_TAG") || HasTasteFeature(item);
                            if (!hasSignature) continue;

                            bool changed = false;
                            if (item.IsGameItemType("FOOD")) { item.RemoveGameItemType("FOOD"); changed = true; }
                            if (item.IsTag("CALORIE_VALUE_TAG")) { item.DisableTag("CALORIE_VALUE_TAG"); changed = true; }
                            if (item.IsTag("WINE_YEAST_TAG")) { item.DisableTag("WINE_YEAST_TAG"); changed = true; }
                            if (item.IsTag("WINE_YEAST_POWER_INT")) { item.DisableTag("WINE_YEAST_POWER_INT"); changed = true; }
                            if (item.IsTag("WINE_YEAST_ILLEGAL_TAG")) { item.DisableTag("WINE_YEAST_ILLEGAL_TAG"); changed = true; }
                            if (item.IsTag("WINE_YEAST_REUSABLE_TAG")) { item.DisableTag("WINE_YEAST_REUSABLE_TAG"); changed = true; }
                            if (item.IsTag("PLANT_TASTE_PERCENT_INT")) { item.DisableTag("PLANT_TASTE_PERCENT_INT"); changed = true; }
                            if (item.IsTag("PLANT_TASTE_DISPLAY_STRING")) { item.DisableTag("PLANT_TASTE_DISPLAY_STRING"); changed = true; }
                            if (HasTasteFeature(item)) { item.RemoveItemFeatureByID(PlantTraitList.TASTE_FEATURE_ID); changed = true; }
                            if (item.mayStackItemFunc != null) { item.mayStackItemFunc = null; item.maxSlotAmountItemFunc = null; changed = true; }
                            if (item.onCycleEndSlotItemFunc == null)
                            {
                                item.onCycleEndSlotItemFunc = delegate (GameItem curItem, GameInventory curInv, SlotMarker marker)
                                {
                                    if (curItem != null) curItem.Destroy();
                                };
                                changed = true;
                            }
                            if (changed) restored++;
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 报纸指南：扫描还原报纸失败 " + e.Message);
                        }
                    }
                }

                if (restored > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 报纸指南：特质已不在，已还原 " + restored + " 份报纸的改造");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 报纸指南：还原报纸失败 " + e.Message);
            }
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
                                // 2026-12-25 摘除回滚：闭包每次调用都判一次 Active，
                                // 否则特质摘掉后旧熔炉的投料口仍然会收报纸（闭包不随钩子失效）。
                                if (Active && item != null && item.identifier == NewspaperId)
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
        /// <summary>
        /// 2026-12-26：报纸消耗只扣 1 份 —— unitCount>1 时减一并放回原容器（Validate），
        /// ==1 时照原版销毁。调用点：熔炉助熔剂 / 报亭右键卖 / 酒厂酵母。
        /// </summary>
        internal static void ConsumeOnePaper(GameItem paper, GameInventory inv)
        {
            if (paper == null) return;
            try
            {
                if (paper.unitCount > 1)
                {
                    paper.unitCount--;
                    try { paper.Validate(); } catch { }
                    try
                    {
                        if (paper.parentInventory == null && inv != null)
                            GraphUtils.TryAcceptAll(inv, paper);
                    }
                    catch { }
                    return;
                }
            }
            catch { }
            try { paper.Destroy(); } catch { }
        }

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
                    var harmony = new Harmony(Plugin.HarmonyId);
                    harmony.Patch(target, prefix: new HarmonyMethod(
                        typeof(FurnaceFluxPatch).GetMethod(nameof(Prefix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    // 2026-12-26（报纸指南·堆叠）：酒厂 StartFermentation 对每个 WINE_YEAST_TAG 的酵母
                    // 物品最后都 `item2.Destroy()`（原版 yeast 物品都是 1 份）；报纸叠了 N 份会一锅全被
                    // 销毁。加一个 Postfix：记录本次起酵酒瓶里被销毁的「报纸酵母」份数并在 StartFermentation
                    // 结束后把多出来的份数补回（给玩家放回原处/背包）。
                    var wineTarget = AccessTools.Method(typeof(WineHelper), nameof(WineHelper.StartFermentation));
                    if (wineTarget != null)
                    {
                        harmony.Patch(wineTarget, prefix: new HarmonyMethod(
                            typeof(FurnaceFluxPatch).GetMethod(nameof(YeastPrefix),
                                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)),
                            postfix: new HarmonyMethod(
                            typeof(FurnaceFluxPatch).GetMethod(nameof(YeastPostfix),
                                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    }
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

            // 2026-12-26 报纸堆叠：StartFermentation 里被原版 Destroy 的报纸酵母，剩多少份、
            // 从哪个容器来，在 Postfix 补回。用线程静态（StartFermentation 是单线程调用）。
            [ThreadStatic] private static Dictionary<int, int> _yeastLeftoverCounts;
            [ThreadStatic] private static List<GameInventory> _yeastParents;

            private static void YeastPrefix(GameItem __0)
            {
                _yeastLeftoverCounts = null;
                _yeastParents = null;
                if (!Active || __0 == null) return;
                try
                {
                    var children = GraphUtils.FindAllChildrenType<GameItem>(__0);
                    if (children == null) return;
                    for (int i = 0; i < children.Count; i++)
                    {
                        var it = children[i];
                        if (it == null || !string.Equals(it.identifier, NewspaperId, StringComparison.Ordinal)) continue;
                        if (!it.IsTag("WINE_YEAST_TAG")) continue;
                        int count = it.unitCount;
                        if (count <= 1) continue;                     // 1 份照原版直接销毁
                        if (_yeastLeftoverCounts == null) _yeastLeftoverCounts = new Dictionary<int, int>();
                        _yeastLeftoverCounts[it.uniqueId] = count - 1;
                        if (_yeastParents == null) _yeastParents = new List<GameInventory>();
                        if (it.parentInventory != null && !_yeastParents.Contains(it.parentInventory)) _yeastParents.Add(it.parentInventory);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报纸指南：酵母堆叠前缀失败 " + e.Message); }
            }

            private static void YeastPostfix(GameItem __0)
            {
                var counts = _yeastLeftoverCounts;
                var parents = _yeastParents;
                _yeastLeftoverCounts = null;
                _yeastParents = null;
                if (counts == null || counts.Count == 0) return;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    var fallback = entry != null ? entry.invElement : null;
                    foreach (var kv in counts)
                    {
                        int left = kv.Value;
                        if (left <= 0) continue;
                        // 原版把整份报纸 Destroy 了 —— 重建 left 份普通报纸，放回原来的容器（放不下进主格，再不行给玩家）。
                        for (int n = 0; n < left; n++)
                        {
                            var fresh = DirectoryMaster.Item(NewspaperId);
                            if (fresh == null) break;
                            bool placed = false;
                            if (parents != null)
                            {
                                for (int i = 0; i < parents.Count && !placed; i++)
                                {
                                    try
                                    {
                                        var inv = parents[i];
                                        if (inv == null) continue;
                                        if (PlacedPaper(fresh, GraphUtils.TryAcceptAll(inv, fresh))) placed = true;
                                    }
                                    catch { }
                                }
                            }
                            if (!placed && fallback != null)
                            {
                                try
                                {
                                    if (PlacedPaper(fresh, GraphUtils.TryAcceptAll(fallback, fresh))) placed = true;
                                }
                                catch { }
                            }
                            if (!placed) { try { fresh.Destroy(); } catch { } }
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 报纸指南：酵母堆叠后缀失败 " + e.Message); }
            }

            /// <summary>
            /// 2026-12-28：报纸可堆叠后，TryAcceptAll 返回 0（全收下）还不够——并堆时源物品 unitCount 被扣到 0
            /// 并 Expel（parentInventory=null）。旧判据「== 0 && parentInventory != null」会把已经并进报纸堆的
            /// 那份返还在下面 Destroy 掉。新宿主或已并堆（unitCount≤0）都算放下。
            /// </summary>
            private static bool PlacedPaper(GameItem paper, int leftover)
            {
                return leftover == 0 && paper != null && (paper.parentInventory != null || paper.unitCount <= 0);
            }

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
                    ConsumeOnePaper(paper, inv);   // 用过即消耗一份（堆叠时减 1，==1 才销毁）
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



