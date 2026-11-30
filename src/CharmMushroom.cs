using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 魅惑菇（0，中性）：梦帽菇和梦魇帽菇具有食物和麻醉品标签。
    ///
    /// 原版口径（反编译核实，HydroponicDirectory.cs）：
    ///   · `meal_cap`（食用帽菇）本来就是 FOOD，`fillerweed` 也是；
    ///   · `dream_cap`（梦帽菇）只标了 `CHEMICAL_SUPPLIES`，**但它其实已经有热量**
    ///     —— `ChemicalCompositionHelper.SetDreamCapComposition` 内部无条件调了
    ///     `FoodItemHelper.InitFoodItem(item, 体重×3≈97 千卡, false)`（ChemicalCompositionHelper.cs:23/33），
    ///     缺的只是 `FOOD` 这个 GameItemType；
    ///   · `nightmare_cap`（梦魇帽菇）打的是 `CHEMICAL_SUPPLIES` + `POISON`，走的是
    ///     `SetNightmareCapComposition`（没有 InitFoodItem），所以**既没 FOOD 也没热量**。
    ///
    /// 所以我们做的：
    ///   1. 后置 `DreamCap()` / `NightmareCap()`：补 `FOOD` 与 **`NARCOTIC`**（麻醉品）两个类型
    ///      —— `SetGameItemType` 会顺手 EnableTag，所以类型与标签同时有了
    ///      （`NARCOTIC` 就是梦尘那套毒品用的类型，见 MedsItemDirectory.DreamDust:192-194）；
    ///      缺热量才补（照原版 `PlantTraitList.LoadEdibleProduce` 的守卫，
    ///      别把 dream_cap 那 97 千卡覆盖成 100）；
    ///   2. 挂 `onLoaded` 做读档幂等（老存档/读档回来也要是食物）。
    ///
    /// **不碰** `CHEMICAL_SUPPLIES` / `POISON` / 违禁品等级 / 化学成分 —— 幻觉与毒性链路完好。
    /// 注意副作用（设计上可接受）：变成 FOOD 后会被「买 FOOD 的顾客」选中、能进自动售货机、
    /// 能当鱼/鼠饲料；而且「难以下咽」味觉只在物品创建时判定，事后补类型不会追溯。
    /// </summary>
    internal static class CharmMushroom
    {
        /// <summary>梦魇帽菇没有热量，补一个合理的量（约等于梦帽菇那一档）。</summary>
        internal const int NightmareCapCalories = 100;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkCharmMushroom);

        [HarmonyPatch(typeof(HydroponicDirectory), "DreamCap")]
        internal static class DreamCapPatch
        {
            private static void Postfix(GameItem __result) { MakeFood(__result, 0); }
        }

        [HarmonyPatch(typeof(HydroponicDirectory), "NightmareCap")]
        internal static class NightmareCapPatch
        {
            private static void Postfix(GameItem __result) { MakeFood(__result, NightmareCapCalories); }
        }

        private static void MakeFood(GameItem item, int fallbackCalories)
        {
            if (!Active || item == null) return;
            try
            {
                if (!item.IsGameItemType("FOOD")) item.SetGameItemType("FOOD");
                // 设计稿：「具有食物和麻醉品标签」
                if (!item.IsGameItemType("NARCOTIC")) item.SetGameItemType("NARCOTIC");

                // 已经有热量就别覆盖（梦帽菇出厂 97 千卡）
                bool hasCalories = false;
                try { hasCalories = item.IsTag(FoodItemHelper.CALORIE_VALUE_TAG); } catch { }
                if (!hasCalories && fallbackCalories > 0)
                {
                    FoodItemHelper.InitFoodItem(item, fallbackCalories, false);
                }

                // 读档回来也要补（原版同类做法：给物品挂 onLoaded）
                try
                {
                    item.onLoaded = (Action<GameItem>)Delegate.Combine(item.onLoaded, new Action<GameItem>(OnLoaded));
                }
                catch { }

                Debug.Log(Plugin.LogTag + " 魅惑菇：" + item.identifier + " 已补 FOOD + NARCOTIC 属性");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：补食物属性失败 " + e.Message);
            }
        }

        private static void OnLoaded(GameItem item)
        {
            if (!Active || item == null) return;
            try
            {
                if (!item.IsGameItemType("FOOD")) item.SetGameItemType("FOOD");
                // 设计稿：「具有食物和麻醉品标签」
                if (!item.IsGameItemType("NARCOTIC")) item.SetGameItemType("NARCOTIC");
            }
            catch { }
        }

        // ---------------------------------------------------------------- 咖啡豆 → 梦魇帽菇
        //
        // 2026-11-30 owner 新稿：「对梦帽菇使用咖啡豆会使其变为梦魇帽菇。」
        // 原版**没有**任何「用一件物品作用于另一件」的现成机制（`coffee_bean` 只是个作物，
        // 除种植定义 PlantList.cs:60 外无任何交互），所以照本 mod 现有做法加一行右键菜单
        // （同「尝一口」「散烟」「吃核废料」那一套）。

        internal static RichTextElement CoffeeButton;
        internal const string CoffeeButtonName = "nodeButtonMushroomCoffee";
        internal const string CoffeeButtonTextKey = "dsp_charm_mushroom_menu";

        private const string DreamCapId = "dream_cap";
        private const string NightmareCapId = "nightmare_cap";
        private const string CoffeeBeanId = "coffee_bean";

        /// <summary>这件物品能不能用咖啡豆催熟（只有梦帽菇）。</summary>
        internal static bool CanBrew(GameItem item)
        {
            if (!Active || item == null) return false;
            try { return string.Equals(item.identifier, DreamCapId, StringComparison.Ordinal); }
            catch { return false; }
        }

        /// <summary>背包里有没有咖啡豆（没有就变不出来，菜单行不显示）。</summary>
        private static bool HasCoffeeBean()
        {
            try
            {
                var all = EmporiumEntry.Instance?.GetAllItems();
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    var it = all[i];
                    if (it == null) continue;
                    if (string.Equals(it.identifier, CoffeeBeanId, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>菜单行该不该出现：有特质 + 是梦帽菇 + 身上有咖啡豆。</summary>
        internal static bool ShowRow(GameItem item) => CanBrew(item) && HasCoffeeBean();

        /// <summary>
        /// 执行：消耗 1 个咖啡豆，把梦帽菇变成梦魇帽菇。
        ///
        /// 做法是**造一件新的 `nightmare_cap` 放回原位置**，成功后再销毁原来那件梦帽菇。
        /// 不用「改 identifier」那种写法——`GameItem` 的类型/成分/热量/词条都是工厂里按
        /// identifier 定死的，改 id 只会得到一个「名字叫梦魇帽菇、实际还是梦帽菇」的怪东西。
        /// </summary>
        internal static bool BrewFromMenu(GameItem dreamCap)
        {
            if (!CanBrew(dreamCap)) return false;
            try
            {
                var origin = dreamCap.parentInventory;
                if (origin == null) return false;

                if (!ConsumeOneCoffeeBean())
                {
                    try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_charm_mushroom_no_coffee")); } catch { }
                    return false;
                }

                var made = DirectoryMaster.Item(NightmareCapId);
                if (made == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 魅惑菇：造不出 " + NightmareCapId);
                    return false;
                }

                // `GraphUtils.TryAcceptAll` 返回「没放进去的数量」，0 = 全部放下
                if (GraphUtils.TryAcceptAll(origin, made) != 0)
                {
                    Debug.LogWarning(Plugin.LogTag + " 魅惑菇：原位置放不下梦魇帽菇，操作取消");
                    try { made.Destroy(); } catch { }
                    return false;
                }

                try { dreamCap.Destroy(); } catch { }
                Debug.Log(Plugin.LogTag + " 魅惑菇：用咖啡豆把梦帽菇变成了梦魇帽菇");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：咖啡豆催熟失败 " + e.Message);
                return false;
            }
        }

        /// <summary>消耗 1 个咖啡豆（数量 &gt; 1 就减一，否则整件销毁）。</summary>
        private static bool ConsumeOneCoffeeBean()
        {
            try
            {
                var all = EmporiumEntry.Instance?.GetAllItems();
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    var it = all[i];
                    if (it == null) continue;
                    if (!string.Equals(it.identifier, CoffeeBeanId, StringComparison.Ordinal)) continue;
                    if (it.unitCount > 1)
                    {
                        it.unitCount--;
                        try { it.Validate(); } catch { }
                        return true;
                    }
                    it.parentInventory?.Expel(it);
                    it.Destroy();
                    return true;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：消耗咖啡豆失败 " + e.Message);
            }
            return false;
        }
    }
}
