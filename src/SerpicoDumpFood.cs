using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「建在垃圾场上」的塞尔皮科剧情联动（owner 要求）：
    ///
    /// 原版塞尔皮科线路里，乔治奥来信之后有 3 个晚上的「食物窗口」（SerpicoStoryline.IsFoodWindowOpen），
    /// 期间需要凑够 2000 kJ 食物 —— 本体的算法是：食物放在**垃圾场地面**上，
    /// 玩家离开垃圾场时由 SerpicoStoryline.OnLeaveDumpingGround 结算。
    ///
    /// 但按本体的设定，垃圾桶里的东西是被清洁服务处理掉的，正常玩法很难把食物「送」到垃圾场。
    /// 有了「建在垃圾场上」，丢进垃圾桶的物品会被立刻搬到垃圾场地面 —— 于是这里直接记账：
    ///   · 食物（FOOD + CALORIE_VALUE_TAG）一落地就给 Data.serpicoFoodKcal 加上它的 kJ
    ///   · 加过账的物品打上 DSP_SERPICO_COUNTED 标记，并在本体结算时扣掉（防止重复计算）
    ///   · 凑满 2000 时弹一条塞尔皮科（Serpico）的台词
    /// </summary>
    internal static class SerpicoDumpFood
    {
        private const string CountedTag = "DSP_SERPICO_COUNTED";
        private const string KeyShown = "dsp_serpico_trash_line_shown";
        private const string LineKey = "dsp_built_on_dump_serpico";
        private const int NeededKcal = 2000;

        /// <summary>物品被搬到垃圾场地面时调用（BuiltOnDump.PlaceOnGround 里）。</summary>
        internal static void OnFoodMovedToGround(GameItem item)
        {
            try
            {
                if (item == null) return;
                if (!StartingOptions.Has(StartingOptions.PerkOnDump)) return;
                if (!SerpicoStoryline.IsFoodWindowOpen()) return;
                if (item.IsTag(CountedTag)) return;
                if (!item.IsGameItemType("FOOD")) return;
                if (!item.IsTag("CALORIE_VALUE_TAG")) return;

                int kcal = item.GetTagReadonly("CALORIE_VALUE_TAG").GetInt() * Mathf.Max(1, item.unitCount);
                if (kcal <= 0) return;

                var data = PlayerStore.GetStoreClientData();
                if (data == null) return;

                item.EnableTag(CountedTag);
                data.serpicoFoodKcal += kcal;

                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：塞尔皮科食物 +" + kcal + " kJ（"
                          + data.serpicoFoodKcal + "/" + NeededKcal + "，物品 " + item.identifier + "）");

                if (data.serpicoFoodKcal >= NeededKcal) SayGeorgioLine();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：塞尔皮科食物记账失败 " + e.Message);
            }
        }

        /// <summary>凑满 2000 kJ 时，塞尔皮科说一句（每个存档只弹一次）。</summary>
        private static void SayGeorgioLine()
        {
            try
            {
                if (ModData.GetInt(KeyShown, 0) == 1) return;
                ModData.SetInt(KeyShown, 1);

                string text = Txt.Get(LineKey);
                string speaker = "Georgio";
                try { speaker = Loc.Table("ClientName", "name_serpico", "Serpico"); }
                catch { }

                var dialogue = new Dialogue();
                dialogue.priority = Dialogue.DEFAULT_PRIORITY + 1;
                dialogue.SetText(speaker, text);

                var ui = DialogUIManager.Instance;
                if (ui != null) ui.StartDialogue(dialogue, true);

                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：塞尔皮科食物已凑满，塞尔皮科台词 " + LineKey);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：塞尔皮科台词失败 " + e.Message);
            }
        }

        /// <summary>
        /// 防止重复记账：本体 SerpicoStoryline.GetFoodKcalOn 会统计地面上的食物 kJ，
        /// 这里把已经由我们记过账的物品扣掉，避免同一批食物算两次。
        /// </summary>
        [HarmonyPatch(typeof(SerpicoStoryline), "GetFoodKcalOn")]
        internal static class GetFoodKcalOnPatch
        {
            private static void Postfix(GameInventory ground, ref int __result)
            {
                if (__result <= 0) return;
                try
                {
                    if (ground == null) return;
                    int counted = 0;
                    foreach (var item in GraphUtils.FindAllChildrenType<GameItem>(ground))
                    {
                        if (item == null) continue;
                        if (!item.IsTag(CountedTag)) continue;
                        if (!item.IsGameItemType("FOOD")) continue;
                        if (!item.IsTag("CALORIE_VALUE_TAG")) continue;
                        counted += item.GetTagReadonly("CALORIE_VALUE_TAG").GetInt() * Mathf.Max(1, item.unitCount);
                    }
                    if (counted > 0)
                    {
                        __result = Mathf.Max(0, __result - counted);
                        DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：本体结算跳过已记账食物 " + counted + " kJ");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：食物去重失败 " + e.Message);
                }
            }
        }
    }
}
