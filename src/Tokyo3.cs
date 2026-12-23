using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 第三新东京市（3，红，送 3 点）—— 2026-11-21 国家特质设计稿「日本」。
    ///
    /// owner 原文（照抄）：
    ///   第三新东京市 Tokyo-3nd 3
    ///   房租提高一半，房价翻倍。初始获得枪械霓虹灯牌（owner 2026-11-24 定稿 sign_firearm；
    ///   设计稿原话「奢侈品灯牌」已废弃——sign_luxury 未注册，详见下方 SignId 注释）。
    ///
    /// 反编译核实：
    ///   · 房租 = `PlayerStore.rentValue`（PlayerStore.cs:76，初始 `startingRent = 200` :88/:817）。
    ///     「提高一半」= ×1.5：直接把 `rentValue` 放大 1.5 倍（幂等，用 ModData 标记），
    ///     后续 `RentIncrease()`（:1467 `rentValue *= rentIncreaseMultiplier`）从更高的基数继续涨，
    ///     `temporaryRent`（欠租，:1494 `temporaryRent += rentValue`）也是按 1.5 倍的 rentValue 累，
    ///     所以任何时刻欠多少都是原版的 1.5 倍；界面/日历读的也是这个字段，直接显示对的数。
    ///     特质被移除（心灵重编程器）时 ÷1.5 还原（与礼拜日「蒙福 ±7」同款自愈口径，换天/读档对账）。
    ///   · 房价 = `PlayerStore.GetStoreBuyPrice()`（PlayerStore.cs:3893-3910 =
    ///     propertyBasePrice + 超过 50 天后的日增价，封顶）。「翻倍」= ×2，只在「基础价」分支翻
    ///     （`applyDownPayment == false`），预付版内部会再调基础价，翻一次就够，避免双重翻倍。
    ///   · 灯牌 = **枪械霓虹灯牌 `sign_firearm`**（owner 2026-11-24 定稿；原版注册过的物品，
    ///     `DirectoryMaster.Item` 直接取，unitValue 100、`SHOWCASE_SPECIAL_ITEM_TAG = "FIREARM"`）。
    ///     设计稿原写「奢侈品灯牌」：`ToolDirectory.CreateLuxurySign()` 确实存在（`:334-342`，unitValue 300、
    ///     `LUXURY_ITEM`），但 `InitDirectory()` **没注册** sign_luxury、全库也没有任何调用点 →
    ///     只能现造，owner 决定改用注册物品（详见 `SignId` 上的注释）。
    /// </summary>
    internal static class Tokyo3
    {
        private const string RentScaledKey = "dsp_tokyo_3_rent_scaled";
        /// <summary>灯牌只发一次（真放下才置 1；失败留 0 → 换天重试）。
        /// 键名加 `_v2`：0.9.703–0.9.714 那几版在「假成功」分支里已经把旧键置成 1 却什么都没发出去，
        /// 沿用旧键的话这些玩家的存档永远补不到这块牌子（玩家实测两遍都没有）。换键 = 每人补发一次。</summary>
        internal const string SignGivenKey = "dsp_tokyo_3_sign_given_v2";
        /// <summary>owner 2026-11-24 定稿：**发枪械霓虹灯牌**（`sign_firearm`，原版目录注册过的那一块）。
        /// 奢侈品灯牌（sign_luxury）虽然数据/文案都在，但原版 `InitDirectory()` 没注册、也没有任何调用点，
        /// 只能 `CreateEmptyItem` 现造 —— 现造的东西在存档/物品栏一侧容易出幺蛾子，owner 决定用注册物品。
        /// 摆放判定沿用 2026-11-23 夜查清的口径：一律看 `parentInventory`（有真宿主才算放好），
        /// 不看 `GraphUtils.TryAcceptAll` 的返回值语义（它返回的是**成功件数**，0 是失败不是成功）。</summary>
        internal const string SignId = "sign_firearm";
        private const float RentMultiplier = 1.5f;
        private const int BuyPriceMultiplier = 2;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTokyo3);

        /// <summary>房租 ×1.5（幂等）；特质失效时 ÷1.5 还原。</summary>
        internal static void EnsureRentScaled(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                bool scaled = ModData.GetBool(RentScaledKey, false);
                if (Active && !scaled)
                {
                    int before = store.rentValue;
                    store.rentValue = (int)Math.Round(store.rentValue * RentMultiplier);
                    ModData.SetBool(RentScaledKey, true);
                    DiagSwitch.Log(Plugin.LogTag + " 第三新东京市：" + reason + "，房租 " + before + " → " + store.rentValue);
                }
                else if (!Active && scaled)
                {
                    int before = store.rentValue;
                    store.rentValue = (int)Math.Round(store.rentValue / RentMultiplier);
                    ModData.SetBool(RentScaledKey, false);
                    DiagSwitch.Log(Plugin.LogTag + " 第三新东京市：" + reason + "（特质已失效），房租 " + before + " → " + store.rentValue);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 第三新东京市：调房租失败 " + e.Message);
            }
        }

        /// <summary>房价翻倍：只在「基础价」分支翻，预付版内部会再调基础价，避免双重翻倍。</summary>
        /// <remarks>
        /// 2026-12-17（玩家：装了 TZ 特质合集后，点「泡沫经济」（售价每周 +5%）或「精装修」（房价 +30%）时，
        /// 第三东京的 ×2 没生效/没乘到它们加高的房价上）：
        /// 别的 mod（TZ Trait Pack 的 FurnishedPricePatch / SixSevenPropertyPatch）同样在
        /// `GetStoreBuyPrice` 的 Postfix 里改 `__result`。同优先级时后挂载的后跑，我们的 ×2 可能先跑，
        /// 被后续的加减价吞掉（TZ 的 67开局：__result + 676767 - base 是加法）或没乘到它们最终的价格上。
        /// Harmony 约定：postfix 优先级越低越晚跑 ⇒ 用 Priority.Last，保证 ×2 乘在最终价上。
        /// </remarks>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetStoreBuyPrice))]
        internal static class StoreBuyPricePatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(ref int __result, bool applyDownPayment)
            {
                if (!Active) return;
                if (applyDownPayment) return;
                try
                {
                    // 2026-12-24 兼容（玩家「时因」）：地产泡沫(进阶)会整值重写 GetStoreBuyPrice 的结果，
                    // 把高昂房价(飞升群星)的 +100000 冲掉；在 ×2 之前把它还原（详见 PriceBubbleCompat）。
                    int beforeDouble = PriceBubbleCompat.RestoreBeforeDouble(__result);
                    long doubled = (long)beforeDouble * BuyPriceMultiplier;
                    __result = doubled > int.MaxValue ? int.MaxValue : (int)doubled;
                }
                catch { }
            }
        }

        /// <summary>开局发一块枪械霓虹灯牌（`sign_firearm`）。
        ///
        /// 历史（两条实机证据）：
        ///   · 2026-11-23 日志 `开局发了一块奢侈品灯牌（没放进物品栏）` —— 开局那个时点
        ///     `MoveItemToInventory()` 塞不进去，牌子成了没有宿主的孤儿（`parentInventory == null`，
        ///     界面上根本看不到）。
        ///   · 之后加的「三级兜底」里第 ② 级写成了 `GraphUtils.TryAcceptAll(...) == 0` 就算成功，
        ///     而这个方法的返回值是**真正放进去的件数**（`GraphUtils.cs:166` 起，找不到格位时 `num` 保持 0），
        ///     0 = 一件都没放进去 → 误判成功 → 置了 `SignGivenKey` → 之后永不重试 →
        ///     玩家「特质选了奢侈品灯牌不出现，测试两遍都没有」。
        ///
        /// 现在：每一级都用「有没有真宿主（`parentInventory`）」判定，只有真放下去才置标记；
        /// 都失败就销毁孤儿并留警告，等换天（`BeginDay`）重试。级别顺序：
        ///   ① `ModHelper.MoveItemToInventory`（= TryAcceptAll 到物品栏，原版官方入口）
        ///   ② `GraphUtils.TryAcceptAll(EmporiumEntry.showcaseElement)`（展示柜 —— 灯牌本来该摆这里）
        ///   ③ `PlayerStore.TryAddDirectSellingItemToTable(…, isOwend: true)`（柜台）
        /// </summary>
        internal static void GrantSign()
        {
            if (!Active) return;
            try
            {
                if (ModData.GetInt(SignGivenKey, 0) == 1) return;

                var sign = DirectoryMaster.Item(SignId);
                if (sign == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 第三新东京市：取不到枪械霓虹灯牌（" + SignId + "）");
                    return;
                }

                string where = null;

                // ① 物品栏（原版官方入口）
                try { ModHelper.MoveItemToInventory(sign); } catch { }
                if (sign.parentInventory != null) where = "物品栏(MoveItemToInventory)";

                // ② 展示柜（灯牌的自然位置；物品牌/展示柜开局可能还没就绪，所以放在①之后）
                if (where == null)
                {
                    try
                    {
                        var showcase = EmporiumEntry.Instance?.showcaseElement;
                        if (showcase != null) GraphUtils.TryAcceptAll(showcase, sign);
                    }
                    catch { }
                    if (sign.parentInventory != null) where = "展示柜";
                }

                // ③ 柜台
                if (where == null)
                {
                    try
                    {
                        var store = PlayerStore.Instance;
                        if (store != null) store.TryAddDirectSellingItemToTable(sign, isOwend: true);
                    }
                    catch { }
                    if (sign.parentInventory != null) where = "柜台";
                }

                if (where == null)
                {
                    // 别留孤儿：造出来没宿主等于空气，还会被 GetAllItems 扫到
                    try { sign.Destroy(); } catch { }
                    DiagSwitch.Warn(Plugin.LogTag + " 第三新东京市：枪械霓虹灯牌三级兜底都没放下（物品栏/展示柜/柜台），已销毁，下一次换天重试");
                    return;
                }

                ModData.SetInt(SignGivenKey, 1);
                DiagSwitch.Log(Plugin.LogTag + " 第三新东京市：发了一块枪械霓虹灯牌（" + SignId + "，已放入 " + where + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 第三新东京市：发灯牌失败 " + e.Message);
            }
        }


        /// <summary>换天对账房租（幂等；特质被移除时这里会还原）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                EnsureRentScaled("换天");
                GrantSign();   // 开局那次没放下（物品栏没就绪）→ 换天再试一次；ModData 保证只成功一次
            }
        }
    }
}
