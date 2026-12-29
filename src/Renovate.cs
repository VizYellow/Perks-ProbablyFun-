using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 翻新（-1，绿，owner 2026-12-27）：
    ///   「你可以消耗洗涤剂移除物品的破旧、受损、损坏标签；消耗标记笔将赝品或过期品“修复”为正品。
    ///     开局自带一瓶四合一洗涤剂和一支标记笔。」
    ///   · 洗涤剂（shampoo）拖到物品：移除 CATEGORY_SHABBY（破旧）feature；
    ///     磁带（cassetteNl / cassetteNd = 受损 / 损坏）→ 修回 cassetteN（完好）。
    ///   · 标记笔（marking_pen）拖到物品：赝品香烟（CATEGORY_GENUINE_CIGARETTE / counterfeitCigarette）
    ///     → genuineCigarette；免疫宁（CATEGORY_GENUINE_INJECTOR / counterfeitInjector / expiredInjector）
    ///     → genuineInjector。unusableInjector（不可用）不能翻新（owner 特别说明）。
    ///   · 已是目标状态 → dsp_forger_already「X已经是X了。」；不可用 → dsp_renovate_unusable。
    /// </summary>
    internal static class Renovate
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkRenovate);
        private const string ShampooId = "shampoo";
        private const string MarkerId = "marking_pen";
        private const string ShabbyCat = "CATEGORY_SHABBY";
        private const string CigCat = "CATEGORY_GENUINE_CIGARETTE";
        private const string InjCat = "CATEGORY_GENUINE_INJECTOR";
        private const string GrantedKey = "dsp_renovate_started_v1";

        private static bool HasShabby(GameItem it)
        {
            try { return it.FindItemFeatureByCategory(ShabbyCat) != null; } catch { return false; }
        }

        private static bool IsDamagedCassette(GameItem it)
        {
            try
            {
                if (it == null || !it.IsTag("CASSETTE_TAG")) return false;
                string id = it.identifier;
                return id != null && (id.EndsWith("l") || id.EndsWith("d"));
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 拖拽判定
        private static bool CanUse(GameItem src, GameItem tgt)
        {
            if (!Active || src == null || tgt == null) return false;
            if (ReferenceEquals(src, tgt)) return false;
            if (src.parentInventory == null) return false;
            // 2026-12-29 玩家 Waaaaagh：「翻新的洗涤剂没法使用」。
            //   旧判据要求 src/tgt 在同一个库存——和 0.9.1018 造赝师「无法对鉴定物品改造」同一个坑：
            //   洗涤剂在玩家物品栏 invElement，鉴定/待售物品在前柜 frontInvinvElement 等其它容器，
            //   两个 GameGridInventory 不同 → CanUse 恒 false，拖上去没反应。只保留「源必须有宿主」。
            string id = src.identifier;
            if (id == ShampooId)
                return HasShabby(tgt) || IsDamagedCassette(tgt)
                       || (tgt.IsTag("CASSETTE_TAG"));
            if (id == MarkerId)
                return tgt.FindItemFeatureByCategory(CigCat) != null || tgt.FindItemFeatureByCategory(InjCat) != null;
            return false;
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget))]
        internal static class MayTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanUse(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget))]
        internal static class CanTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanUse(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
        internal static class TargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                if (!CanUse(__instance, targetItem)) return true;
                try { if (Use(__instance, targetItem)) return false; }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 翻新：拖拽失败 " + e.Message); }
                return true;
            }
        }

        private static void Say(string labelKey)
        {
            try
            {
                string label = Txt.Get(labelKey);
                StoreUIManager.Instance?.Notify(Txt.Fmt("dsp_forger_already", label, label));
            }
            catch { }
        }

        private static bool Use(GameItem src, GameItem tgt)
        {
            string id = src.identifier;
            if (id == ShampooId) return Wash(src, tgt);
            if (id == MarkerId) return Mark(src, tgt);
            return false;
        }

        // ---------------------------------------------------------------- 洗涤剂
        private static bool Wash(GameItem src, GameItem tgt)
        {
            bool did = false;
            // 破旧 feature
            try
            {
                var f = tgt.FindItemFeatureByCategory(ShabbyCat);
                int guard = 0;
                while (f != null && guard++ < 8)
                {
                    tgt.RemoveItemFeature(f);
                    did = true;
                    f = tgt.FindItemFeatureByCategory(ShabbyCat);
                }
            }
            catch { }

            // 磁带 受损 / 损坏
            if (IsDamagedCassette(tgt))
            {
                try { RestoreCassette(tgt); did = true; } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 翻新：磁带修复失败 " + e.Message); }
            }

            if (!did)
            {
                try
                {
                    if (tgt.IsTag("CASSETTE_TAG")) Say("dsp_renovate_label_pristine");
                }
                catch { }
                return true;   // 拖了但不消耗
            }

            ConsumeOne(src.parentInventory, src);   // 2026-12-29：跨容器拖拽后必须从洗涤剂自己的宿主扣，不能记到目标物所在格子
            DiagSwitch.Log(Plugin.LogTag + " 翻新：洗涤剂 洗掉了 " + tgt.name);
            return true;
        }

        private static void RestoreCassette(GameItem tgt)
        {
            string oldId = tgt.identifier;                       // cassette1l / cassette1d
            string newId = oldId.Substring(0, oldId.Length - 1); // cassette1
            tgt.identifier = newId;

            string suffix = oldId.EndsWith("d")
                ? LocHelper.GetLocalizedItem("item_cassette_corrupted")
                : LocHelper.GetLocalizedItem("item_cassette_damaged");
            string pristine = LocHelper.GetLocalizedItem("item_cassette_pristine");
            try { if (!string.IsNullOrEmpty(suffix)) tgt.name = tgt.name.Replace(suffix, pristine); } catch { }

            try
            {
                string content = tgt.GetTagReadonly("CASSETTE_CONTENT").GetString();
                if (!string.IsNullOrEmpty(content) && content.Length > 0)
                {
                    char last = content[content.Length - 1];
                    if (last == 'l' || last == 'd')
                    {
                        string nc = content.Substring(0, content.Length - 1);
                        tgt.ModifyTag("CASSETTE_CONTENT", delegate (TagState s) { s.Enable().SetString(nc); });
                    }
                }
            }
            catch { }

            try { tgt.unitValue = 150L; } catch { }
            try { tgt.SetGameItemType("LUXURY_ITEM"); } catch { }
        }

        // ---------------------------------------------------------------- 标记笔
        private static bool Mark(GameItem src, GameItem tgt)
        {
            // 1) 香烟
            try
            {
                var f = tgt.FindItemFeatureByCategory(CigCat);
                if (f != null && f.realCondition != null)
                {
                    string cid = f.realCondition.identifier;
                    if (cid == "counterfeitCigarette")
                    {
                        try { InsCigaretteHelper.SetGenuine(tgt); } catch { }
                        try { ClearCigIssues(tgt); } catch { }
                        try { f.SetConditions(ItemConditionList.CreateGenuineCigarette(), ItemConditionList.CreateGenuineCigarette()); f.isFeatureMatch = true; } catch { }
                        ConsumeOne(src.parentInventory, src);   // 2026-12-29：跨容器拖拽后必须从洗涤剂自己的宿主扣，不能记到目标物所在格子
                        DiagSwitch.Log(Plugin.LogTag + " 翻新：标记笔 把赝品烟 改成 正品");
                        return true;
                    }
                    if (cid == "genuineCigarette")
                    {
                        Say("dsp_renovate_label_genuine");
                        return true;
                    }
                }
            }
            catch { }

            // 2) 免疫宁
            try
            {
                var f = tgt.FindItemFeatureByCategory(InjCat);
                if (f != null && f.realCondition != null)
                {
                    string cid = f.realCondition.identifier;
                    if (cid == "unusableInjector")
                    {
                        // 不可用不是赝品/过期 → 不能翻新
                        try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_renovate_unusable")); } catch { }
                        return true;
                    }
                    if (cid == "counterfeitInjector" || cid == "expiredInjector")
                    {
                        try { InsInjectorHelper.SetGenuine(tgt); } catch { }
                        try { f.SetConditions(ItemConditionList.CreateGenuineInjector(), ItemConditionList.CreateGenuineInjector()); f.isFeatureMatch = true; } catch { }
                        ConsumeOne(src.parentInventory, src);   // 2026-12-29：跨容器拖拽后必须从洗涤剂自己的宿主扣，不能记到目标物所在格子
                        DiagSwitch.Log(Plugin.LogTag + " 翻新：标记笔 把免疫宁 改成 正品（" + cid + "）");
                        return true;
                    }
                    if (cid == "genuineInjector")
                    {
                        Say("dsp_renovate_label_genuine");
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private static void ClearCigIssues(GameItem tgt)
        {
            foreach (var tag in new[] { "CIGARETTE_SEAL_ISSUE", "CIGARETTE_COLOR_ISSUE", "CIGARETTE_LETTERING_ISSUE",
                                        "CIGARETTE_LOGO_ISSUE", "CIGARETTE_BOX_ISSUE" })
            {
                try { if (tgt.IsTag(tag)) tgt.DisableTag(tag); } catch { }
            }
        }

        private static void ConsumeOne(GameInventory inv, GameItem item)
        {
            if (item == null) return;
            try
            {
                if (item.unitCount > 1 && inv != null)
                {
                    item.unitCount--;
                    try { GraphUtils.TryAcceptAll(inv, item); } catch { }
                    return;
                }
            }
            catch { }
            try { item.Destroy(); } catch { }
        }

        // ---------------------------------------------------------------- 开局：一瓶洗涤剂 + 一支标记笔
        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            try { if (ModData.GetBool(GrantedKey, false)) return; } catch { }
            foreach (var id in new[] { ShampooId, MarkerId })
            {
                try
                {
                    var it = DirectoryMaster.Item(id);
                    if (it == null) continue;
                    try { ModHelper.MoveItemToInventory(it); } catch { }
                    if (it.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(it); } catch { } }
                }
                catch { }
            }
            try { ModData.SetBool(GrantedKey, true); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 翻新：开局发一瓶四合一洗涤剂 + 一支标记笔（" + reason + "）");
        }
    }
}
