using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 酒精畅通（0，中性）—— 2026-11-21 设计稿新增。
    ///
    /// 设计稿原文：「由于水管水培的盛行，供水系统已经被芦苇、营养果和发酵的荧光莓占领了。
    ///   水管供水中大部分的杂质被淀粉和酒精取代。」
    ///
    /// 实现（owner 2026-11-24 定稿：「淀粉+酒精不再算，而是改为原版」）：
    ///   每次原版取水（`WaterHelper.AddWater` Postfix）后，把瓶里 6 种有害杂质
    ///   （heavy_metal / chemical_contaminant / microbe / organic_waste / acid / base）
    ///   的体积搬到 starch + alcohol（各一半）。
    ///   **污染结算完全按原版**：原版 `HydroponicHelper.HandleContaminant`（HydroponicHelper.cs:566-584）
    ///   只结算那 6 种，淀粉 / 酒精只是成分表里的数，不扣血、不压生长。
    ///   （早期版本（0.9.702–0.9.720）还额外挂 Postfix 把 starch/alcohol 也按分档扣血，
    ///    玩家反馈「加了酒精畅通之后淀粉和酒精也算有害物质」→ owner 拍板删掉那一段。）
    ///
    /// 触发点：挂原版取水入口 `WaterHelper.AddWater` 的 Postfix（7 参数原始签名），
    ///   **只在水管水 / 水龙头（tap）出水时生效**（owner 2026-11-24 收窄口径）。
    ///   门禁看的是调用形状：原版只有 `WaterHelper.cs:155/161` 那两个 faucet 分支是
    ///   `AddWater(s, 1, 9999999, useRange: true, purity, purity)`，purity 就是当天的
    ///   `StoreStation.todayRustwaterPurity / todayGutterflowPurity`。其它取水
    ///   （原版水培/水瓶/售水机、酿酒、制水分支）形状都不同，一律不替换。
    ///   详见 `AddWaterPatch.IsFaucetDraw`。
    /// </summary>
    internal static class AlcoholSmooth
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkAlcoholSmooth);

        /// <summary>原版 `HandleContaminant` 结算的 6 种有害杂质。</summary>
        private static readonly string[] HarmfulContaminants =
        {
            "heavy_metal", "chemical_contaminant", "microbe", "organic_waste", "acid", "base"
        };

        /// <summary>
        /// 把 6 种有害杂质换成 starch + alcohol（各一半）。只由水龙头（tap）出水触发
        /// （`AddWaterPatch.IsFaucetDraw` 门禁），其它取水路径不调用。
        /// 读体积用和 `WaterHelper.RemoveContaminantFromContainer`（WaterHelper.cs:869）同一个 tag 通道。
        /// </summary>
        internal static void ReplaceContaminants(GameItem bottle)
        {
            if (!Active || bottle == null) return;
            try
            {
                int total = 0;
                foreach (var id in HarmfulContaminants)
                {
                    int v = 0;
                    try { v = bottle.GetTagReadonly(Liquid.GetCurrentPartFromId(id)).GetInt(); } catch { v = 0; }
                    if (v <= 0) continue;
                    total += v;
                    try { bottle.ModifyTag(Liquid.GetCurrentPartFromId(id), st => st.Enable().SetInt(0)); } catch { }
                }
                if (total <= 0) return;

                int half = total / 2;
                int rest = total - half;
                try { bottle.ModifyTag(Liquid.GetCurrentPartFromId("starch"), st => st.Enable().SetInt(st.GetInt() + half)); } catch { }
                try { bottle.ModifyTag(Liquid.GetCurrentPartFromId("alcohol"), st => st.Enable().SetInt(st.GetInt() + rest)); } catch { }

                // 原版每次改动水的成分之后都会刷新水质特性（`WaterHelper.cs:889` 删杂质之后那一行、
                // `:915` / `:936` 加液体之后同样），不刷新的话「成分」变了、「品级/纯度」还停在改之前 ——
                // 水培扣血、报价、tooltip 都会按旧品级走（玩家「黄某人与赌毒不共戴天」2026-11-21 报
                // 「水的成分里没有淀粉和酒精」，见 0.9.702 的另一半修复：0.9.701 的 ReplaceContaminants
                // 只挂在 `HydroQuestion.RefillWaterForVanillaChecks` 一条分支上，普通取水根本不走）。
                try { WaterFeatureHelper.UpdateWaterFeature(bottle, false); } catch { }

                Debug.Log(Plugin.LogTag + " 酒精畅通：把 " + total + " 单位杂质换成淀粉 " + half
                          + " + 酒精 " + rest + "（" + (bottle != null ? bottle.identifier : "?") + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：替换杂质失败 " + e.Message); }
        }

        /// <summary>
        /// 原版取水入口 `WaterHelper.AddWater`（7 参数原始签名，WaterHelper.cs:941）。
        /// **只在「水管水 / 水龙头（tap）出水」时替换杂质** —— 原版唯一两个调用点是
        /// `WaterHelper.cs:155/161` 的 `IsFaucet(t)` 分支：
        ///   `AddWater(s, 1, 9999999, useRange: true, purity, purity)`
        /// 其中 `purity` = `StoreStation.todayRustwaterPurity` 或 `todayGutterflowPurity`。
        /// 其它调用形状（水培机/水瓶/售水机的 `AddWater(container, grade[, amount])`、
        /// 制水分支 `addAmount=-1, useRange:true` 且区间不等、酿酒 `WineHelper.cs:110/158`）
        /// 都不同，因此四个条件同时成立即可认定是水龙头出水。
        /// ⚠ `ReplaceContaminants` 内部**绝不能**再调 `AddWater`，否则递归。
        /// </summary>
        [HarmonyPatch(typeof(WaterHelper), "AddWater",
            new[] { typeof(GameItem), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(int), typeof(bool) })]
        internal static class AddWaterPatch
        {
            private static void Postfix(GameItem waterContainer, int grade, int addAmount,
                                        bool useRange, int lowPara, int highPara)
            {
                try
                {
                    if (!Active || waterContainer == null) return;
                    if (!IsFaucetDraw(grade, addAmount, useRange, lowPara, highPara)) return;
                    ReplaceContaminants(waterContainer);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：取水挂钩失败 " + e.Message); }
            }

            /// <summary>
            /// 水龙头出水的唯一签名（见上方注释）。`9999999` 是原版给「把瓶子接满」的哨兵值，
            /// 只有那两处 faucet 分支用；同时再核对当天的两种水管纯度，避免别的 mod
            /// 恰好用同样形状调 `AddWater` 时误判。
            /// </summary>
            private static bool IsFaucetDraw(int grade, int addAmount, bool useRange, int lowPara, int highPara)
            {
                if (grade != 1 || addAmount != 9999999 || !useRange || lowPara != highPara) return false;
                try
                {
                    var station = StoreStation.Instance;
                    if (station != null
                        && lowPara != station.todayRustwaterPurity
                        && lowPara != station.todayGutterflowPurity) return false;
                }
                catch { }
                return true;
            }
        }

        // ⚠ 2026-11-24 owner 定稿：「淀粉+酒精不再算，而是改为原版」——
        //   原来这里还挂了一个 `HydroponicHelper.HandleContaminant` 的 Postfix，
        //   把 starch / alcohol 也按原版分档公式扣植物血量（设计稿早期口径「两者都算污染」）。
        //   那条 Postfix 已整段删除：**污染结算完全回到原版**（原版只认那 6 种有害杂质），
        //   淀粉 / 酒精只体现在成分表里，不再扣血、不再压低生长。
        //   于是这个特质的净效果 = 「把难处理的杂质换成不结算的成分」（比早期版本更强，owner 已确认口径）。
    }
}
