using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 酒精畅通（0，中性）—— 2026-11-21 设计稿新增，2026-11-27 owner 改成**按类型分比例取代**。
    ///
    /// 设计稿原文：「由于水管水培的盛行，供水系统已经被芦苇、营养果和发酵的荧光莓占领了。
    ///   水管供水中大部分的杂质被淀粉和酒精取代。」
    ///
    /// 定稿口径（owner 2026-11-27，体积守恒、逐类型按比例搬）：
    ///   ① `heavy_metal`：**淀粉**取代 **90%**（酒精不参与，剩 10% 仍是重金属）；
    ///   ② `chemical_contaminant`：**淀粉 40% + 酒精 40%**（合计最多 80%，剩 20% 仍是化学污染）；
    ///   ③ 其他杂质（`microbe` / `organic_waste` / `acid` / `base` / `physical_contaminant` / `mineral`）：
    ///      **酒精**取代 **50%**（矿物也算，owner 明确要求）；
    ///   ④ 只处理**水龙头出水**的瓶装水（`AddWaterPatch.IsFaucetDraw` 门禁不变），
    ///      绝不动 `water` / `starch` / `alcohol` 自身体积。
    ///   **老逻辑作废**：以前是「6 种有害杂质全清零、总体积对半搬进淀粉/酒精」。
    ///
    /// 触发点：原版取水入口 `WaterHelper.AddWater` 的 Postfix（7 参数原始签名），
    ///   只有 `WaterHelper.cs:155/161` 两个 faucet 分支形状匹配（purity = 当天铁锈水/沟渠水纯度）。
    ///
    /// 为什么「其他杂质」是显式列表而不是遍历 `Liquid.Liquids`：液体表里还有 water/starch/alcohol
    /// 等非杂质项，用白名单更稳，也避免以后游戏加新液体时被误搬。
    /// </summary>
    internal static class AlcoholSmooth
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkAlcoholSmooth);

        /// <summary>重金属：淀粉取代比例（owner 2026-11-27 定稿）。</summary>
        private const float HeavyMetalStarchShare = 0.9f;

        /// <summary>化学污染：淀粉取代比例。</summary>
        private const float ChemicalStarchShare = 0.4f;

        /// <summary>化学污染：酒精取代比例（与淀粉合计 80%）。</summary>
        private const float ChemicalAlcoholShare = 0.4f;

        /// <summary>其他杂质：酒精取代比例。</summary>
        private const float OtherAlcoholShare = 0.5f;

        /// <summary>
        /// 「其他杂质」白名单（除 heavy_metal / chemical_contaminant 之外的**全部**杂质）：
        /// microbe / organic_waste / acid / base / physical_contaminant / mineral。
        /// owner 2026-11-27 明确：矿物质也要被取代。
        /// </summary>
        private static readonly string[] OtherContaminants =
        {
            "microbe", "organic_waste", "acid", "base", "physical_contaminant", "mineral"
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
                int starchAdd = 0, alcoholAdd = 0;

                // ① 重金属：淀粉取代 90%
                int heavy = ReadPart(bottle, "heavy_metal");
                int heavyMove = (int)Math.Floor(heavy * HeavyMetalStarchShare);
                if (heavyMove > 0)
                {
                    SetPart(bottle, "heavy_metal", heavy - heavyMove);
                    starchAdd += heavyMove;
                }

                // ② 化学污染：淀粉 40% + 酒精 40%
                int chem = ReadPart(bottle, "chemical_contaminant");
                int chemStarch = (int)Math.Floor(chem * ChemicalStarchShare);
                int chemAlcohol = (int)Math.Floor(chem * ChemicalAlcoholShare);
                if (chemStarch + chemAlcohol > chem) chemAlcohol = Math.Max(0, chem - chemStarch);   // 兜底：不超过原量
                if (chemStarch + chemAlcohol > 0)
                {
                    SetPart(bottle, "chemical_contaminant", chem - chemStarch - chemAlcohol);
                    starchAdd += chemStarch;
                    alcoholAdd += chemAlcohol;
                }

                // ③ 其他杂质：酒精取代 50%
                for (int i = 0; i < OtherContaminants.Length; i++)
                {
                    string id = OtherContaminants[i];
                    int v = ReadPart(bottle, id);
                    if (v <= 0) continue;
                    int mv = (int)Math.Floor(v * OtherAlcoholShare);
                    if (mv <= 0) continue;
                    SetPart(bottle, id, v - mv);
                    alcoholAdd += mv;
                }

                // ④ 把搬出来的量加进淀粉 / 酒精（不动 water 自身）
                if (starchAdd > 0) AddPart(bottle, "starch", starchAdd);
                if (alcoholAdd > 0) AddPart(bottle, "alcohol", alcoholAdd);
                if (starchAdd <= 0 && alcoholAdd <= 0) return;

                // 成分变了必须刷新水质特性（WaterHelper.cs:889/:915/:936 同款口径）
                try { WaterFeatureHelper.UpdateWaterFeature(bottle, false); } catch { }

                Debug.Log(Plugin.LogTag + " 酒精畅通：按类型取代（" + (bottle != null ? bottle.identifier : "?") + "）"
                          + " 重金属→淀粉 +" + starchAdd + "（原 " + heavy + "）"
                          + "，化学→淀粉/酒精 共 +" + (chemStarch + chemAlcohol) + "（原 " + chem + "）"
                          + "，其他→酒精 +" + (alcoholAdd - chemAlcohol) + "，淀粉共 +" + starchAdd
                          + "、酒精共 +" + alcoholAdd);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：替换杂质失败 " + e.Message); }
        }

        /// <summary>读某种液体在瓶里的体积（tag 通道与 `WaterHelper.RemoveContaminantFromContainer` 同一套）。</summary>
        private static int ReadPart(GameItem bottle, string liquidId)
        {
            try { return bottle.GetTagReadonly(Liquid.GetCurrentPartFromId(liquidId)).GetInt(); }
            catch { return 0; }
        }

        /// <summary>写某种液体的体积（负值一律按 0 处理）。</summary>
        private static void SetPart(GameItem bottle, string liquidId, int value)
        {
            if (value < 0) value = 0;
            try { bottle.ModifyTag(Liquid.GetCurrentPartFromId(liquidId), st => st.Enable().SetInt(value)); } catch { }
        }

        /// <summary>在某液体现有体积上加。</summary>
        private static void AddPart(GameItem bottle, string liquidId, int delta)
        {
            if (delta <= 0) return;
            try
            {
                bottle.ModifyTag(Liquid.GetCurrentPartFromId(liquidId),
                    st => st.Enable().SetInt(Math.Max(0, st.GetInt() + delta)));
            }
            catch { }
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
