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

                // 2026-12-07 owner：**咖啡豆拖到梦帽菇上**（不要右键菜单）。
                // 照原版「玻璃碎片 + 绷带 → 玻璃刀」的写法（MiscItemDirectory.cs:243-252）：
                //   · mayItemTargetThisFunc / canItemTargetThisFunc —— 决定拖过来时能不能放（写提示用）
                //   · onItemTargetThisFunc                        —— **真正执行**的那一个
                // ⚠ Jackie 当年只挂了前两个、没挂 onItemTargetThisFunc，于是「能显示但松手无效」
                //   （Jackie.cs:15-18 的教训）。这里三个都挂。
                // 挂在「梦帽菇」这一侧（别人拖到我身上），咖啡豆那侧不碰，避免干扰它原有的用途。
                //
                // ⚠⚠ 2026-12-07 审计（读档回归）：委托**不进存档**（都是运行时委托字段），
                //   只在工厂创建时挂 ⇒ 读档回来的梦帽菇图标（存档重建、工厂不跑）会**没有拖拽能力**，
                //   玩家看到的就是「这局第一次能拖、读档回来拖不动」。
                //   所以这里抽成 AttachDragHooks()，`OnLoaded` 里也调一次（读档时原版会回调 onLoaded）。
                AttachDragHooks(item);

                DiagSwitch.Log(Plugin.LogTag + " 魅惑菇：" + item.identifier + " 已补 FOOD + NARCOTIC 属性");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：补食物属性失败 " + e.Message);
            }
        }

        /// <summary>
        /// 给梦帽菇挂三个拖拽委托（幂等：重复调用只会覆盖成同一套逻辑）。
        ///
        /// 委托全是运行时字段、**不进存档**，所以两处都要挂：
        ///   · 工厂创建时（`DreamCapPatch` → `MakeFood`）—— 新买/新生成的梦帽菇；
        ///   · 读档回填时（`OnLoaded`）—— 存档重建出来的梦帽菇（工厂不会重跑）。
        /// </summary>
        private static void AttachDragHooks(GameItem item)
        {
            if (!Active || item == null) return;
            if (!string.Equals(item.identifier, DreamCapId, StringComparison.Ordinal)) return;
            try
            {
                item.mayItemTargetThisFunc = (GameItem src, GameItem self) => CanBrewWith(src, self);
                item.canItemTargetThisFunc = (GameItem src, GameItem self) => CanBrewWith(src, self);
                item.onItemTargetThisFunc = (GameItem src, GameItem self) => { TryBrewOnTarget(src, self); };
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：挂拖拽委托失败 " + e.Message);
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
            // 读档回来的梦帽菇要重新挂拖拽委托（委托不进存档）
            AttachDragHooks(item);
        }

        // ---------------------------------------------------------------- 咖啡豆 → 梦魇帽菇（拖拽）
        //
        // 2026-11-30 owner 新稿：「对梦帽菇使用咖啡豆会使其变为梦魇帽菇。」
        // 2026-12-07 owner 更正：**用拖拽**（把咖啡豆拖到梦帽菇上），不要右键菜单。
        // 原版 `coffee_bean` / `dream_cap` 之间没有任何交互，所以照原版「玻璃碎片 + 绷带」
        // 那条现成写法（MiscItemDirectory.cs:243-252）给**梦帽菇**挂三个委托：
        //   mayItemTargetThisFunc / canItemTargetThisFunc（能不能放）+ onItemTargetThisFunc（真执行）。
        // ⚠ 只挂 may/can 不挂 onItemTarget 就是 Jackie 当年「能显示但松手无效」那个坑（Jackie.cs:15-18）。

        private const string DreamCapId = "dream_cap";
        private const string NightmareCapId = "nightmare_cap";
        private const string CoffeeBeanId = "coffee_bean";

        /// <summary>拖拽判定：咖啡豆 → 梦帽菇，且特质生效。</summary>
        private static bool CanBrewWith(GameItem source, GameItem target)
        {
            if (!Active) return false;
            if (source == null || target == null) return false;
            try
            {
                if (!string.Equals(source.identifier, CoffeeBeanId, StringComparison.Ordinal)) return false;
                return string.Equals(target.identifier, DreamCapId, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>拖拽松手时真正执行（原版调这个委托来干活）。</summary>
        private static void TryBrewOnTarget(GameItem source, GameItem target)
        {
            try
            {
                if (!CanBrewWith(source, target)) return;
                BrewOn(target, source);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：拖拽催熟失败 " + e.Message);
            }
        }




        /// <summary>
        /// 执行：消耗 1 个咖啡豆，把梦帽菇变成梦魇帽菇。
        ///
        /// 做法是**造一件新的 `nightmare_cap` 放回原位置**，成功后再销毁原来那件梦帽菇。
        /// 不用「改 identifier」那种写法——`GameItem` 的类型/成分/热量/词条都是工厂里按
        /// identifier 定死的，改 id 只会得到一个「名字叫梦魇帽菇、实际还是梦帽菇」的怪东西。
        /// </summary>
        /// <summary>
        /// 执行：消耗拖过来的那份咖啡豆，把梦帽菇变成梦魇帽菇。
        ///
        /// ⚠ 和旧版（右键那套）的区别：旧版自己去背包里扫一件咖啡豆消耗掉；
        ///   现在是**拖拽**，玩家拖的就是那一件，直接消耗 `source` 本身
        ///   （数量 >1 就减一，否则整件销毁），不重新扫描 —— 拖哪份消耗哪份。
        ///
        /// 造物方式不变：**造一件新的 `nightmare_cap` 放回原位置**，成功后再销毁原梦帽菇。
        /// 不改 identifier —— `GameItem` 的类型/成分/热量/词条都是工厂按 identifier 定死的。
        /// </summary>
        private static bool BrewOn(GameItem dreamCap, GameItem coffeeBean)
        {
            if (!Active || dreamCap == null || coffeeBean == null) return false;
            try
            {
                var origin = dreamCap.parentInventory;
                if (origin == null) return false;

                var made = DirectoryMaster.Item(NightmareCapId);
                if (made == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 魅惑菇：造不出 " + NightmareCapId);
                    return false;
                }

                // `GraphUtils.TryAcceptAll` 返回「没放进去的数量」，0 = 全部放下
                if (GraphUtils.TryAcceptAll(origin, made) != 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 魅惑菇：原位置放不下梦魇帽菇，操作取消");
                    try { made.Destroy(); } catch { }
                    return false;
                }

                // 新蘑菇放下了才消耗咖啡豆（先成功再有代价）
                try
                {
                    if (coffeeBean.unitCount > 1)
                    {
                        coffeeBean.unitCount--;
                        try { coffeeBean.Validate(); } catch { }
                    }
                    else
                    {
                        coffeeBean.parentInventory?.Expel(coffeeBean);
                        coffeeBean.Destroy();
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 魅惑菇：消耗咖啡豆失败 " + e.Message); }

                try { dreamCap.Destroy(); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 魅惑菇：用咖啡豆把梦帽菇变成了梦魇帽菇（拖拽）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魅惑菇：咖啡豆催熟失败 " + e.Message);
                return false;
            }
        }
    }
}
