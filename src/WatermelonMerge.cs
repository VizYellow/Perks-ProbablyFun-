using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 合成大西瓜（0，绿）：设计稿 v5 —— 两个**同等大小**的**同类作物**合成一个更大的同类作物。
    ///
    /// 关键事实（反编译核实）：
    ///   · 原版作物产物是**固定单价**：`HydroponicDirectory` 里每件写死 `unitValue`
    ///     （营养果 12、饭帽菇 19、梦帽菇 23、夜帽菇 26、咖啡豆 28、棉花 46、填充草 11），
    ///     没有「尺寸档位」，形状也是 1×1 → 所以「更大」必须我们自己定义；
    ///   · 形状可以改：`new GridShapeBuilder().SetData(byte[], width)` + `item.SetShape(...)`；
    ///   · 热量用 `FoodItemHelper.SetCalories(item, kcal)`（营养果基础 240，跟「水果电池」联动）。
    ///
    /// 规则（与 owner 商定）：
    ///   · 每一级 2 合 1，**价值 ×1.1**（保本以上、又不至于滚雪球）；
    ///   · **最多 3 级**（= 4 件基础作物），占格 1×1 → 2×2 → 3×3，用空间当成本；
    ///   · 价值 = round(基础价 × 2^(级-1) × 1.1^(级-1))；热量同样按 2^(级-1) 放大；
    ///   · 只在**主物品栏**里找同类同级的搭档，箱子/展示柜里的不参与，避免误吃。
    /// </summary>
    internal static class WatermelonMerge
    {
        internal const int MaxLevel = 3;

        /// <summary>每一级 2 合 1 的价值系数（百分比，避免浮点）。</summary>
        private const int MergeBonusPercent = 110;

        internal const string LevelTag = "DSP_MERGE_LEVEL_INT";
        internal const string BaseValueTag = "DSP_MERGE_BASE_INT";
        internal const string BaseKcalTag = "DSP_MERGE_KCAL_INT";

        // 2026-11-29 冗余清查：右键菜单行已废弃（改为拖拽 MayTarget/CanTarget/Target 触发），
        // MergeButton/ButtonName/ButtonTextKey 及 CanMerge 恒 false、MaxLevelOf/ValueFor/FindPartner/
        // GrowsShape/IsSmallCrop 一并删除（全仓库零调用）。

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkWatermelonMerge);

        /// <summary>能合成的作物（原版作物产物，含棉花与填充草）。</summary>
        // owner 定稿：**只保留真正会变大的作物**。
        // 食用帽菇/梦帽菇/梦魇帽菇/咖啡豆/科顿纤维/填充草在游戏里没有更大的版本，
        // 合成后只是占格被我们强行改成 2×2/3×3，观感是错的 → 不进名单。
        /// <summary>
        /// 可合成作物 → 各等级对应的**图集贴图 key**（`Items/items_hydroponic_plant`）。
        /// 游戏本体就是用不同贴图表示「小/普通/大/巨大」：CreateNutrifruitSmall/Large/Huge …
        /// 都会 `SetSpriteAndShape(..., "nutrifruit_s"/"nutrifruit_l"/"nutrifruit_xl")`，
        /// 所以合成只要换贴图（形状会随贴图一起换），绝不能自己拼 GridShape —— 那会渲染成问号。
        /// 只有存在更大贴图的作物才可合成（填充草只有 _s 与普通、梦魇帽菇/咖啡豆/荧光莓/水芦没有变体）。
        /// </summary>
        private static readonly Dictionary<string, string[]> Crops = new Dictionary<string, string[]>
        {
            // 顺序 = 从小到巨大；下标 1（普通）是可合成的基准档
            { "nutrifruit",   new[] { "nutrifruit_s", "nutrifruit", "nutrifruit_l", "nutrifruit_xl" } },
            { "kotton_fiber", new[] { "kotton_plant_s", "kotton_plant", "kotton_plant_l" } },
            { "dream_cap",    new[] { "dream_cap_s", "dream_cap", "dream_cap_l" } },
            { "meal_cap",     new[] { "meal_cap_s", "meal_cap", "meal_cap_l" } },
            { "fillerweed",   new[] { "fillerweed_s", "fillerweed" } },
        };

        private const string HydroAtlas = "Items/items_hydroponic_plant";

        // ---------------------------------------------------------------- 等级与数值
        // ---------------------------------------------------------------- xuxu《酿酒拓展》的三档果实
        //
        // 那个 mod（3.6.8.6）的果型是**三个独立物品 id**，不是同一件换贴图：
        //     be_<作物>_fruit_small  1×1，价值 = 普通÷2，热量 = 普通×0.5
        //     be_<作物>_fruit        2×2，基础价（30/60/130/320 四档）
        //     be_<作物>_fruit_huge   巨大果，原浆机按 4 颗普通果计分、热量 ×2.5
        // 所以这里的合并必须是「换 id」：`_small + _small → 本体`、`本体 + 本体 → _huge`。
        //
        // ⚠ 折价口径（owner 2026-11-19「都开」）：合成物只拿**两件原料价值之和**，
        //   不按巨大果自身的 4 倍价发 —— 否则 2 颗普通果白换 1 颗 4 倍价的巨大果。
        private static readonly string[][] BrewingChains =
        {
            new[] { "be_chili_fruit_small",           "be_chili_fruit",           "be_chili_fruit_huge" },
            new[] { "be_rice_fruit_small",            "be_rice_fruit",            "be_rice_fruit_huge" },
            new[] { "be_wheat_fruit_small",           "be_wheat_fruit",           "be_wheat_fruit_huge" },
            new[] { "be_wormwood_fruit_small",        "be_wormwood_fruit",        "be_wormwood_fruit_huge" },
            new[] { "be_sichuan_pepper_fruit_small",  "be_sichuan_pepper_fruit",  "be_sichuan_pepper_fruit_huge" },
            new[] { "be_lemon_fruit_small",           "be_lemon_fruit",           "be_lemon_fruit_huge" },
            new[] { "be_yellow_grape_fruit_small",    "be_yellow_grape_fruit",    "be_yellow_grape_fruit_huge" },
            new[] { "be_sugarcane_fruit_small",       "be_sugarcane_fruit",       "be_sugarcane_fruit_huge" },
            new[] { "be_cucumber_fruit_small",        "be_cucumber_fruit",        "be_cucumber_fruit_huge" },
            new[] { "be_lychee_fruit_small",          "be_lychee_fruit",          "be_lychee_fruit_huge" },
            new[] { "be_jasmine_fruit_small",         "be_jasmine_fruit",         "be_jasmine_fruit_huge" },
            new[] { "be_green_grape_fruit_small",     "be_green_grape_fruit",     "be_green_grape_fruit_huge" },
            new[] { "be_osmanthus_fruit_small",       "be_osmanthus_fruit",       "be_osmanthus_fruit_huge" },
            new[] { "be_bayberry_fruit_small",        "be_bayberry_fruit",        "be_bayberry_fruit_huge" },
            new[] { "be_void_plum_fruit_small",       "be_void_plum_fruit",       "be_void_plum_fruit_huge" },
            new[] { "be_stardust_berry_fruit_small",  "be_stardust_berry_fruit",  "be_stardust_berry_fruit_huge" },
        };

        /// <summary>是不是酿酒拓展的三档果实之一；是的话返回链下标与档位（0 迷你 / 1 普通 / 2 巨大）。</summary>
        private static int BrewChainOf(string id, out int level)
        {
            level = -1;
            if (string.IsNullOrEmpty(id)) return -1;
            try
            {
                for (int i = 0; i < BrewingChains.Length; i++)
                {
                    var chain = BrewingChains[i];
                    for (int l = 0; l < chain.Length; l++)
                    {
                        if (chain[l] == id) { level = l; return i; }
                    }
                }
            }
            catch { }
            return -1;
        }

        private static bool IsBrewingPair(GameItem a, GameItem b)
        {
            try
            {
                if (!Active || a == null || b == null || a == b) return false;
                if (!GeneralHelper.IsItemOwned(a) || !GeneralHelper.IsItemOwned(b)) return false;
                int la, lb;
                int ca = BrewChainOf(a.identifier, out la);
                int cb = BrewChainOf(b.identifier, out lb);
                if (ca < 0 || ca != cb) return false;
                if (la != lb) return false;
                if (la >= 2) return false;               // 巨大果不再往上合
                return true;
            }
            catch { return false; }
        }

        /// <summary>酿酒果实合成：换 id 生成上一档，价值/热量 = 两件之和（折价，不按巨大果 4 倍价发）。</summary>
        private static void MergeBrewing(GameItem keep, GameItem eat)
        {
            try
            {
                int lv;
                int ci = BrewChainOf(keep != null ? keep.identifier : null, out lv);
                if (ci < 0 || lv >= 2) return;
                string nextId = BrewingChains[ci][lv + 1];

                long value = 0;
                try { value = (long)keep.unitValue + (long)eat.unitValue; } catch { }
                int kcal = 0;
                try { kcal = CurrentKcal(keep) + CurrentKcal(eat); } catch { }

                var inv = keep.parentInventory;
                var made = DirectoryMaster.Item(nextId);
                if (made == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 合成大西瓜：酿酒果实 " + nextId + " 造不出来，合成放弃");
                    return;
                }
                try { if (value > 0) made.SetValue(value); } catch { }
                try { if (kcal > 0) FoodItemHelper.SetCalories(made, kcal); } catch { }

                string fromId = keep.identifier;
                try { eat.Destroy(); } catch { }
                try { keep.Destroy(); } catch { }

                bool placed = false;
                if (inv != null)
                {
                    try { placed = GraphUtils.TryAcceptAll(inv, made) == 0; } catch { }
                }
                if (!placed)
                {
                    try
                    {
                        var bag = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.invElement : null;
                        if (bag != null) placed = GraphUtils.TryAcceptAll(bag, made) == 0;
                    }
                    catch { }
                }
                if (!placed)
                {
                    try { GraphUtils.EmporiumTryAdd(EmporiumEntry.Instance.invElement, made); placed = true; } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 合成大西瓜（酿酒拓展）：两件 " + fromId + " → " + nextId
                          + "，价值 " + value + "、热量 " + kcal + "（按两件之和折价）"
                          + (placed ? "" : "，但没找到能放的位置（物品已在内存里，可能悬空）"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：酿酒果实合成失败 " + e.Message);
            }
        }

        internal static bool IsCrop(GameItem item)
        {
            return item != null && item.identifier != null && Crops.ContainsKey(item.identifier);
        }

        /// <summary>把物品换成该等级的贴图（形状跟着贴图走）并改成对应大小的名字。</summary>
        private static void ApplyLevelSprite(GameItem item, int level)
        {
            try
            {
                if (!IsCrop(item)) return;
                var keys = Crops[item.identifier];
                int idx = Math.Max(0, Math.Min(level, keys.Length - 1));
                item.SetSpriteAndShape(HydroAtlas, keys[idx]);
                item.Validate();
                ApplyLevelName(item, idx);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：换贴图失败 " + e.Message); }
        }

        /// <summary>
        /// owner 定稿（0.9.353）：**按大小改名**，不要沿用原来的名字。
        /// 名字完全走原版那套字串：`item_size_small_of` / 基础名 / `item_size_large_of` / `item_size_huge_of`
        /// （原版 `PreBuiltItemHelper.SizedName` 就是这么拼的，所以中文会是「小型营养果 / 营养果 / 大型营养果 / 巨大营养果」）。
        /// </summary>
        private static void ApplyLevelName(GameItem item, int level)
        {
            try
            {
                string baseKey = BaseNameKeyOf(item);
                if (string.IsNullOrEmpty(baseKey)) return;

                string baseName = LocHelper.GetLocalizedItem(baseKey);
                if (string.IsNullOrEmpty(baseName) || baseName == baseKey) return;   // 表没就绪/缺键就别乱改

                string sizeKey = null;
                if (level <= 0) sizeKey = "item_size_small_of";
                else if (level == 2) sizeKey = "item_size_large_of";
                else if (level >= 3) sizeKey = "item_size_huge_of";

                string name = baseName;
                if (sizeKey != null)
                {
                    string sized = LocHelper.GetLocalizedMechanic(sizeKey, baseName);
                    if (!string.IsNullOrEmpty(sized) && sized != sizeKey) name = sized;
                }
                item.name = name;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：改名失败 " + e.Message); }
        }

        /// <summary>作物 id → 原版基础名 key（食用帽菇在游戏里仍是 `dream_cap` 这个 id，只是换了名字与类型）。</summary>
        private static string BaseNameKeyOf(GameItem item)
        {
            try
            {
                switch (item.identifier)
                {
                    case "nutrifruit": return "item_nutrifruit_name";
                    case "kotton_fiber": return "item_kotton_fiber_name";
                    case "fillerweed": return "item_fillerweed_name";
                    case "meal_cap": return "item_meal_cap_name";
                    case "dream_cap":
                        // 可食用梦帽菇 = 同一个 id + FOOD 类型、名字用 meal_cap 那一份（照 PreBuiltItemHelper.CreateDreamCap）
                        return item.IsGameItemType("FOOD") ? "item_meal_cap_name" : "item_dream_cap_name";
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 当前档位下标：0=小、1=普通、2=大、3=巨大。
        ///
        /// ⚠ 判定必须以**贴图**为准，不能只看我们自己的标签（玩家反馈 0.9.352：两个「小型营养果」合成了更大的）：
        /// 原版用四张不同贴图表示大小（nutrifruit_s / nutrifruit / nutrifruit_l / nutrifruit_xl），
        /// 存档里的物品本来就没有我们的 `DSP_MERGE_LEVEL_INT`，只按标签读会一律当成「普通」。
        /// </summary>
        internal static int LevelOf(GameItem item)
        {
            try
            {
                if (item == null) return 1;
                int max = MaxIndex(item);
                int bySprite = LevelFromSprite(item);
                if (bySprite >= 0) return Math.Min(bySprite, max);
                if (!item.IsTag(LevelTag)) return Math.Min(1, max);
                int lv = item.GetTagReadonly(LevelTag).GetInt();
                return Math.Max(0, Math.Min(lv, max));
            }
            catch { return 1; }
        }

        /// <summary>从贴图名反推档位；认不出来返回 -1。</summary>
        private static int LevelFromSprite(GameItem item)
        {
            try
            {
                if (!IsCrop(item)) return -1;
                var keys = Crops[item.identifier];
                string path = item.spritePath;
                if (string.IsNullOrEmpty(path)) return -1;
                for (int i = 0; i < keys.Length; i++)
                {
                    if (keys[i] == path) return i;
                }
            }
            catch { }
            return -1;
        }

        private static int MaxIndex(GameItem item)
        {
            try { return IsCrop(item) ? Crops[item.identifier].Length - 1 : 1; }
            catch { return 1; }
        }

        private static int TagInt(GameItem item, string tag, int fallback)
        {
            try
            {
                if (item == null || !item.IsTag(tag)) return fallback;
                return item.GetTagReadonly(tag).GetInt();
            }
            catch { return fallback; }
        }

        private static void SetTagInt(GameItem item, string tag, int value)
        {
            try { item.ModifyTag(tag, delegate (TagState state) { state.Enable().SetInt(value); }); } catch { }
        }

        // ---------------------------------------------------------------- 拖拽触发
        /// <summary>
        /// 触发方式（owner 定稿）：把一件作物**拖到另一件一样大的同类**上。
        /// 走原版物品互相作用的总入口 `GameItem.MayTarget` / `Target`（和「暴力破拆」同一套），
        /// 两个方向都认，其它组合原样放行。
        ///
        /// ⚠ 2026-12-07（owner 报「合成大西瓜允许玩家将两个设备模组合并」）：
        ///   这几个 Prefix 以前在 `CanMergePair` 为真时直接 `__result = true; return false;`，
        ///   把原版 `MayTarget` / `CanTarget` 开头的**硬性前置校验整段跳过了**（GameItem.cs:994-1009）：
        ///     · `forceDisableUse == true` → 原版直接 false
        ///     · `!InCombat() &amp;&amp; !canUseOutsideCombat` → 原版直接 false
        ///     · `!IsItemEffectivelyOwned(this)` / 目标是未拥有且没 `CAN_USE_ON_NON_OWNED_TAG` → 原版直接 false
        ///   虽然 `CanMergePair` 自己补了「已拥有」那一条，但**前两条没补** ⇒ 给所有物品开了口子。
        ///   现在先在 Prefix 里把这几条原版门禁复核一遍，过不了就**放行原版**（让原版自己返回 false），
        ///   只有门禁全过才接管。这样作物合成照旧，模组/其它物品不会因为我们而被当成可合成对象。
        /// </summary>
        private static bool VanillaGatePasses(GameItem source, GameItem target)
        {
            try
            {
                if (source == null) return false;
                if (source.forceDisableUse) return false;
                if (!GameMaster.current.InCombat() && !source.canUseOutsideCombat) return false;
                if (!GeneralHelper.IsItemEffectivelyOwned(source)) return false;
                if (target != null
                    && !GeneralHelper.IsItemEffectivelyOwned(target)
                    && !source.IsTag("CAN_USE_ON_NON_OWNED_TAG"))
                {
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget))]
        internal static class MayTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try
                {
                    // 原版门禁不过 → 原样放行，让原版返回它自己的结果（不接管）
                    if (!VanillaGatePasses(__instance, targetItem)) return true;
                    if (CanMergePair(__instance, targetItem) || CanMergePair(targetItem, __instance))
                    {
                        __result = true;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        /// <summary>
        /// 光让 `MayTarget` 为真不够：拖放判定是
        /// `currentItem.MayTarget(target) &amp;&amp; currentItem.CanTarget(target)`（ItemMouseDragHandler.cs:482/509/542/637）。
        /// 作物/荧光莓上没有任何 `canItemTargetItemFunc`，原版 `CanTarget` 恒为 false，
        /// 于是「拖上去毫无反应」（玩家反馈「荧光莓试了好几遍都没反应」）。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget))]
        internal static class CanTargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                try
                {
                    if (!VanillaGatePasses(__instance, targetItem)) return true;
                    if (CanMergePair(__instance, targetItem) || CanMergePair(targetItem, __instance))
                    {
                        __result = true;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
        internal static class TargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                try
                {
                    // 同 MayTarget：门禁不过就不接管（让原版自己走）
                    if (!VanillaGatePasses(__instance, targetItem)) return true;
                    if (CanMergePair(__instance, targetItem)) { MergeDrop(__instance, targetItem); return false; }
                    if (CanMergePair(targetItem, __instance)) { MergeDrop(targetItem, __instance); return false; }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：拖拽合成失败 " + e.Message); }
                return true;
            }
        }

        // ---------------------------------------------------------------- 合并
        /// <summary>把 source 拖到 target 上时调用：升级 target，吃掉 source。</summary>
        internal static void MergeDrop(GameItem source, GameItem target)
        {
            if (source == null || target == null) return;
            if (!CanMergePair(source, target)) return;
            if (IsBerry(target) && IsBerry(source)) { MergeBerry(target, source); return; }
            if (IsBrewingPair(target, source) || IsBrewingPair(source, target)) { MergeBrewing(target, source); return; }
            MergeInto(target, source);
        }

        // ---------------------------------------------------------------- 荧光莓（wine_berry）
        // 原版荧光莓的成品是 `wine_berry`（PlantList.HarvestBloomberry 造的），
        // 条件 `BERRY_CONDITION_INT` 在 InsBerryUI.OnInit 里的对应关系：
        //   2      → small   （小果）
        //   0 / 1  → normal  （正常）
        //   -1     → under1 / under2 / over1（按 BERRY_VISUAL_VARIANT_INT）
        //   -2     → mold    （发霉）
        // owner 定稿：**任意两个非小果合成小果**。
        private const int BerrySmallCondition = 2;

        internal static bool IsBerry(GameItem item)
        {
            try { return item != null && item.identifier == "wine_berry"; }
            catch { return false; }
        }

        private static int BerryCondition(GameItem item)
        {
            try { return item == null ? 0 : item.GetTagReadonly("BERRY_CONDITION_INT").GetInt(); }
            catch { return 0; }
        }

        private static bool CanMergeBerryPair(GameItem a, GameItem b)
        {
            try
            {
                if (!Active || a == null || b == null || a == b) return false;
                if (!IsBerry(a) || !IsBerry(b)) return false;
                if (!GeneralHelper.IsItemOwned(a) || !GeneralHelper.IsItemOwned(b)) return false;
                // 小果不能再合
                return BerryCondition(a) != BerrySmallCondition && BerryCondition(b) != BerrySmallCondition;
            }
            catch { return false; }
        }

        /// <summary>两颗非小果 → 一颗小果（条件 2）；价值/热量/成分取两件之和。</summary>
        private static void MergeBerry(GameItem item, GameItem partner)
        {
            try
            {
                long value = (long)item.unitValue + partner.unitValue;
                int kcal = CurrentKcal(item) + CurrentKcal(partner);

                // 成分相加
                try
                {
                    foreach (var liquid in Liquid.Liquids)
                    {
                        int ca = 0, cb = 0;
                        try { ca = item.GetTagReadonly(liquid.currentPart).GetInt(); } catch { }
                        try { cb = partner.GetTagReadonly(liquid.currentPart).GetInt(); } catch { }
                        if (ca + cb > 0) ChemicalHelper.SetChemContentUL(item, liquid.identifier, ca + cb);
                    }
                }
                catch { }

                try { WineHelper.SetBerryCondition(item, BerrySmallCondition, 0); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：改荧光莓条件失败 " + e.Message); }
                try { item.SetValue(value); } catch { }
                if (kcal > 0) { try { FoodItemHelper.SetCalories(item, kcal); } catch { } }
                try { partner.Destroy(); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 合成大西瓜：荧光莓合成为小果，价值 " + value + "，热量 " + kcal);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：荧光莓合成失败 " + e.Message); }
        }

        /// <summary>两件是不是「同种、同级、可合成」的一对。</summary>
        internal static bool CanMergePair(GameItem a, GameItem b)
        {
            try
            {
                if (!Active || a == null || b == null || a == b) return false;
                if (CanMergeBerryPair(a, b)) return true;
                if (IsBrewingPair(a, b) || IsBrewingPair(b, a)) return true;   // xuxu 酿酒拓展：三档果实
                if (!IsCrop(a) || !IsCrop(b)) return false;
                if (a.identifier != b.identifier) return false;
                // 认不出贴图就说明这件不是这个作物「标准大小链」里的一员
                // （例如可食用梦帽菇：id 仍是 dream_cap，但贴图是 meal_cap）——不参与合成，免得把贴图改坏。
                if (LevelFromSprite(a) < 0 || LevelFromSprite(b) < 0) return false;
                if (LevelOf(a) != LevelOf(b)) return false;
                if (LevelOf(a) >= MaxIndex(a)) return false;
                if (!GeneralHelper.IsItemOwned(a) || !GeneralHelper.IsItemOwned(b)) return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>把 partner 并进 item：升级 item，销毁 partner。</summary>
        private static void MergeInto(GameItem item, GameItem partner)
        {
            try
            {
                // 2026-12-07（owner 报「合成大西瓜允许玩家将两个模组合并」）：
                //   进入这里之前 `CanMergePair` 已经过了白名单（IsCrop / IsBrewingPair / IsBerry 三者之一），
                //   所以理论上模组**进不来**。这条防御性检查是为了让「万一进来了」当场现形：
                //   记一行明确的警告（含两个 identifier + 是否 IsCrop/酿酒链），玩家再报时能直接定位
                //   是哪条判定漏了，而不是猜。
                if (!IsCrop(item) && !IsBrewingPair(item, partner) && !IsBrewingPair(partner, item)
                    && !IsBerry(item))
                {
                    int la = -1, lb = -1;
                    BrewChainOf(item != null ? item.identifier : null, out la);
                    BrewChainOf(partner != null ? partner.identifier : null, out lb);
                    DiagSwitch.Warn(Plugin.LogTag + " 合成大西瓜：!! 非作物走到了 MergeInto（"
                        + (item != null ? item.identifier : "null") + " 链=" + la + " + "
                        + (partner != null ? partner.identifier : "null") + " 链=" + lb
                        + "），已拒绝合成");
                    return;
                }

                int level = LevelOf(item);
                int baseValue = TagInt(item, BaseValueTag, (int)item.unitValue);
                int baseKcal = TagInt(item, BaseKcalTag, CurrentKcal(item));

                // 先记基础值，再升级（只记一次，反复合成也不会把基础价当成本级价）
                SetTagInt(item, BaseValueTag, baseValue);
                if (baseKcal > 0) SetTagInt(item, BaseKcalTag, baseKcal);

                int next = Math.Min(level + 1, MaxIndex(item));   // owner 定稿：只升一阶
                SetTagInt(item, LevelTag, next);

                // owner 定稿：**内容物成分也相加**（每件东西的化学含量按液体逐项累加）
                try
                {
                    foreach (var liquid in Liquid.Liquids)
                    {
                        int a = 0, b = 0;
                        try { a = item.GetTagReadonly(liquid.currentPart).GetInt(); } catch { }
                        try { b = partner.GetTagReadonly(liquid.currentPart).GetInt(); } catch { }
                        if (a + b > 0) ChemicalHelper.SetChemContentUL(item, liquid.identifier, a + b);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：合并成分失败 " + e.Message); }
                // owner 定稿：价值取**两件之和**（不再是 +10% 复利）
                long value = (long)item.unitValue + partner.unitValue;
                try { item.SetValue(value); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：改价值失败 " + e.Message); }

                // 热量 = **合成前两者的总和**（owner 定稿）。直接读两件的当前千卡相加，
                // 不再用 baseKcal×2^(n-1) 推算 —— 输入的热量不同时后者会算错。
                try
                {
                    int kcalA = CurrentKcal(item);
                    int kcalB = CurrentKcal(partner);
                    int sum = kcalA + kcalB;
                    if (sum > 0) FoodItemHelper.SetCalories(item, sum);
                    DiagSwitch.Log(Plugin.LogTag + " 合成大西瓜：热量 " + kcalA + " + " + kcalB + " = " + sum);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：改热量失败 " + e.Message); }

                // 占格变大：**只有营养果会变大**（1×1 → 2×2 → 3×3）。
                // owner 反馈：食用帽菇/梦帽菇/梦魇帽菇/咖啡豆本来就那么大，给它们加「大小」很怪，
                // 所以这几类保持原有占格，只有价值/热量随等级走。
                ApplyLevelSprite(item, next);   // 换成更大一档的贴图
                try { FruitBattery.ReapplyPowerTags(item, "合成之后"); } catch { }
                try { partner.Destroy(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：吃掉搭档失败 " + e.Message); }

                StoreUIManager.Instance?.Notify(Txt.Fmt("dsp_watermelon_merge_done", item.GetDisplayName(), value));
                DiagSwitch.Log(Plugin.LogTag + " 合成大西瓜：" + item.identifier + " 合成到 L" + next
                          + "，价值 " + value + "，热量 " + (baseKcal > 0 ? (baseKcal * (1 << (next - 1))).ToString() : "?"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 合成大西瓜：合成失败 " + e.Message);
            }
        }

        /// <summary>当前热量（原版就存在 CALORIE_VALUE_TAG 里，没有 getter）。</summary>
        private static int CurrentKcal(GameItem item)
        {
            try
            {
                if (item == null) return 0;
                if (!item.IsTag("CALORIE_VALUE_TAG")) return 0;
                return item.GetTagReadonly("CALORIE_VALUE_TAG").GetInt();
            }
            catch { return 0; }
        }
    }
}
