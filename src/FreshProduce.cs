using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 生鲜（-1，绿；清单 L42-43，2026-12-20 新增）：
    ///   ① 所有食物可以被放入冰箱；
    ///   ② 非加工的鱼、肉和蔬果类食物受到 15% 冷藏加价。
    ///
    /// 原版口径（反编译核实）：
    ///   · 冰箱分区接收物品的统一闸门是 `MachineFridge.MayZoneAcceptItem(item)`（冷藏区/冷冻区共用），
    ///     原版只收液体容器、饮料/水、冰淇淋、nudka；食物大多被拒。
    ///   · 冰箱循环里只有 `MachineFridge.IsChillable(item)` 为真的物品才会被 `ChillItem` 打上
    ///     `chilled` 词条（冷藏 +20）。要让「非加工鱼/肉/蔬果」真的进入冷藏状态，必须把这类
    ///     食物也纳入 IsChillable（否则它们只能放进格子，永远拿不到冷藏效果）。
    ///   · `chilled` 词条是平值 +20（`MachineFridge.CreateChilledFeature`），没有百分比字段；
    ///     所以 15% 冷藏加价只能在价格出口上做。
    ///
    /// ② 的挂点：`GameItem.ComposeItemValue(long totalBaseValue, long innateMult, long marketMult,
    ///   long eventMult, double finalFactor, int miscValue)` —— 私有实例方法，稳定版 dump
    ///   `GameItem.cs:1825`。三个价格出口全都走它，且**每件物品在每个出口上只算一次自身项**：
    ///     · `GetNegociatedValue()`      :1873（本件）
    ///     · `GetCurrentValue(...)`      :1929（本件；子物在 `GetCurrentChildValue` → `:2033`
    ///       以 `withChild:false` 进入自己的 GetCurrentValue，即各自算各自）
    ///     · `GetRefreshedValue()`       :1986（`FindAllChildItems()` + this 逐个 compose）
    ///   ⇒ 天然逐件计价：容器里的生鲜各拿各的 15%；生鲜本身当容器时也**不会**把 1.15 放大到
    ///     非生鲜子物（父项 compose 只含自身 unitValue，子值在 `+ (itemMiscValue - num)` 里平加）。
    ///
    ///   ⚠ 2026-12-22 整改（F-02）：旧实现是 Postfix 挂**公开出口** `GetNegociatedValue` /
    ///     `GetCurrentValue`，靠共享深度守卫 `_priceDepth` 只在最外层加一次，导致
    ///     ① 容器内的生鲜永远拿不到 15%（内层被守卫跳掉）；② 生鲜当容器时 1.15 被放大到
    ///     非生鲜子物。现改为挂 `ComposeItemValue` 并整段删除旧的深度守卫，避免双重加价。
    ///
    /// 「非加工」判据：有 MEAT_FOOD_TAG / MEAT_TYPE_TAG（鱼、肉），或蔬果 id / 可食用作物标签；
    /// 同时排除 PROCESSED_FOOD 类型、CANNED_FOOD_TAG、cooked 标签。
    /// </summary>
    internal static class FreshProduce
    {
        private const int ColdMarkupPercent = 15;

        /// <summary>原版作物类食品 id（HydroponicDirectory / 收获物；只有本身是 FOOD 时才算）。</summary>
        private static readonly HashSet<string> ProduceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 2026-12-21 复查 F-01：Bloomberry 的收获物 id 是 wine_berry（PlantList.HarvestBloomberry → wine_berry），
            // 不是 bloomberry；glowberry 全库不存在、hydroreed 的收获物是 hydroreed_filter（非 FOOD）。
            // 表里其它非 FOOD id 会被 IsGameItemType("FOOD") 挡掉，留着无副作用。
            "nutrifruit", "meal_cap", "dream_cap", "nightmare_cap",
            "wine_berry", "fillerweed", "coffee_bean",
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFreshProduce);

        /// <summary>鱼/肉：原版 MEAT_FOOD_TAG 或 MEAT_TYPE_TAG 有值（鱼肉的 MEAT_TYPE_TAG = "FISH"）。</summary>
        private static bool IsFishOrMeat(GameItem item)
        {
            try
            {
                if (item.IsTag("MEAT_FOOD_TAG")) return true;
                if (!string.IsNullOrEmpty(item.GetTagReadonly("MEAT_TYPE_TAG").GetString())) return true;
            }
            catch { }
            return false;
        }

        private static bool IsProduce(GameItem item)
        {
            try
            {
                if (item.IsTag("PLANT_EDIBLE_PRODUCE_TAG")) return true;
                string id = item.identifier;
                if (!string.IsNullOrEmpty(id) && ProduceIds.Contains(id)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>是不是「非加工的鱼、肉或蔬果类食物」（只有在 trait 生效时才会被调用）。</summary>
        internal static bool IsFreshCategory(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (!item.IsGameItemType("FOOD")) return false;
                if (item.IsGameItemType("PROCESSED_FOOD")) return false;
                if (item.IsTag("CANNED_FOOD_TAG")) return false;
                if (item.IsTag("cooked")) return false;
                return IsFishOrMeat(item) || IsProduce(item);
            }
            catch { return false; }
        }

        private static bool IsChilled(GameItem item)
        {
            try
            {
                if (item.FindItemFeatureByID("chilled") != null) return true;
                return item.IsTag("CHILLED_KEPT_COLD_TAG");
            }
            catch { return false; }
        }

        private static long AddColdMarkup(long value)
        {
            if (value <= 0) return value;
            return value + (long)Math.Round(value * ColdMarkupPercent / 100.0, MidpointRounding.AwayFromZero);
        }

        // ---------------------------------------------------------------- ① 所有食物可入冰箱
        // 原版 MayZoneAcceptItem 还会要求「已拥有」、拒绝 MACHINE/STORAGE 和 wine_bottle；
        // 这里只在原版返回 false 时补一个「是 FOOD → 可以放」。
        // ⚠ 2026-12-21 复查 LC-4：旧实现只判 FOOD，绕过了原版的所有权 / MACHINE / STORAGE /
        //   wine_bottle 限制（注释说「不绕过」但实际绕过）。这里把原版前四条判据逐条补回来。
        [HarmonyPatch(typeof(MachineFridge), nameof(MachineFridge.MayZoneAcceptItem))]
        internal static class AcceptAllFoodPatch
        {
            private static void Postfix(GameItem item, ref bool __result)
            {
                try
                {
                    if (__result || !Active || item == null) return;
                    if (!item.IsGameItemType("FOOD")) return;
                    if (!GeneralHelper.IsItemOwned(item)) return;              // 原版 :262-265
                    if (item.IsGameItemType("MACHINE")) return;                // 原版 :266-269
                    if (item.IsGameItemType("STORAGE")) return;                // 原版 :270-273
                    if (item.identifier == "wine_bottle") return;              // 原版 :274-277
                    __result = true;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- ①' 生鲜可进入冷藏（取得 chilled）
        // 只把「非加工鱼/肉/蔬果」加入 IsChillable，保证 15% 冷藏加价有实际的冷藏状态可挂。
        [HarmonyPatch(typeof(MachineFridge), nameof(MachineFridge.IsChillable))]
        internal static class FreshChillablePatch
        {
            private static void Postfix(GameItem item, ref bool __result)
            {
                try
                {
                    if (__result || !Active) return;
                    if (IsFreshCategory(item)) __result = true;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- ② 15% 冷藏加价（挂 ComposeItemValue）
        // 目标签名：private long GameItem.ComposeItemValue(long, long, long, long, double, int)。
        // 只在这里找一次方法（唯一反射点）：typeof(GameItem) 是字面量类型，参数类型全是显式 typeof，
        // 扫描器判为可静态解析（`ldtoken` → Assembly-CSharp），不会算 reflection-external。
        // 方法不存在时只打 WARN 并跳过，绝不抛异常（OnEnable 里抛异常会整包判 Init failed）。
        private static bool _installed;

        internal static bool Installed => _installed;

        private static MethodInfo ResolveComposeItemValue()
        {
            try
            {
                return AccessTools.Method(typeof(GameItem), "ComposeItemValue",
                    new[] { typeof(long), typeof(long), typeof(long), typeof(long), typeof(double), typeof(int) });
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 生鲜冷藏加价：解析 GameItem.ComposeItemValue 失败 " + e.Message);
                return null;
            }
        }

        /// <summary>启动自检：目标方法找得到返回 true，否则 WARN 并返回 false（供 OnEnable 打一行）。</summary>
        internal static bool SelfCheck()
        {
            var m = ResolveComposeItemValue();
            if (m == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 生鲜冷藏加价自检：**找不到** GameItem.ComposeItemValue"
                          + "（函数签名变了？15% 冷藏加价本条不生效，冰箱收纳/可冷藏两项不受影响）");
                return false;
            }
            DiagSwitch.Log(Plugin.LogTag + " 生鲜冷藏加价自检：GameItem.ComposeItemValue 找到"
                      + "（private 实例方法，返回 " + m.ReturnType.Name + "）");
            return true;
        }

        /// <summary>幂等安装：由 Plugin.OnEnable 调用（只挂一次，失败下次还能重试）。</summary>
        internal static void Install()
        {
            if (_installed) return;

            var target = ResolveComposeItemValue();
            if (target == null)
            {
                // 方法不存在 / 签名不符 → 跳过，不影响其它补丁（不抛异常）。
                DiagSwitch.Warn(Plugin.LogTag + " 生鲜冷藏加价：ComposeItemValue 不可用，本次不挂（其余功能正常）");
                return;
            }

            try
            {
                // ⚠ `new HarmonyMethod((MethodInfo)null)` 会在 Harmony 内部直接炸，取不到就先判空。
                var mi = typeof(FreshProduce).GetMethod(nameof(ComposeItemValuePostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (mi == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 生鲜冷藏加价：找不到补丁方法 ComposeItemValuePostfix（改名了？），本次跳过");
                    return;
                }

                new Harmony(Plugin.HarmonyId).Patch(target, postfix: new HarmonyMethod(mi));
                _installed = true;       // 只有真的挂上才算完成
                DiagSwitch.Log(Plugin.LogTag + " 生鲜冷藏加价：已挂 GameItem.ComposeItemValue（逐件计价）");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 生鲜冷藏加价：挂补丁失败（下次再试）" + e.Message);
            }
        }

        /// <summary>
        /// 每件物品每次进入自身 compose 时跑一次（`__instance` 就是那件物品）。
        /// 只对「非加工鱼/肉/蔬果 + 已冷藏」加 15%，且只加在正数上。
        /// </summary>
        private static void ComposeItemValuePostfix(GameItem __instance, ref long __result)
        {
            try
            {
                if (!Active || __instance == null) return;
                if (!IsFreshCategory(__instance)) return;
                if (!IsChilled(__instance)) return;
                __result = AddColdMarkup(__result);   // 内部已挡 value <= 0
            }
            catch { }
        }
    }
}
