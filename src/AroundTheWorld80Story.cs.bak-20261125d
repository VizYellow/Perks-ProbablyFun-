using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 80天环游地球的「前 80 天剧情事件压进一周」—— owner 2026-11-21 选方案 B。
    ///
    /// 5 条剧情线（`StorylineSchedule`：georgio / lun / nellis / eleanor / serpico）原本是
    /// 「锚点天 + 固定偏移」触发（`StoreClientManager.CheckStoryLineX`）。
    /// 这里把 **georgio / lun / nellis** 三条的「偏移判断」换成「第 80 + k 天触发第 k 个节点」：
    /// 一个事件链每天只推进一步；节点自身的条件（成瘾 / 被捕 / 阉割）照原版保留。
    ///
    /// ⚠ eleanor / serpico 暂不压：
    ///   · eleanor 的节点走 `StoreClientData.CanEleanorXVisit(dayCounter)` 内部还有一层天数判断，
    ///     硬改要连那几个函数一起 patch；
    ///   · serpico 走 `SerpicoStoryline.HandleDay` 自己的逻辑。
    ///   这两条继续按原节奏走（超出那一周也无所谓，剧情是连续的）。
    /// </summary>
    internal static class AroundTheWorld80Story
    {
        private static bool ShouldCompress =>
            AroundTheWorld80.Active && AroundTheWorld80.SkipIntro();

        private static int K()
        {
            try
            {
                var station = StoreStation.Instance;
                return station != null ? station.dayCounter - AroundTheWorld80.StartDay : -1;
            }
            catch { return -1; }
        }

        // ---------------------------------------------------------------- 乔治奥（10 个节点）
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckStoryLineGeorgio))]
        internal static class GeorgioPatch
        {
            private static bool Prefix(StoreClientManager __instance)
            {
                if (!ShouldCompress || __instance == null) return true;
                try
                {
                    int k = K();
                    if (k < 0 || k > 9) return false;
                    switch (k)
                    {
                        case 0: __instance.AddClient(StoreClientUniqueList.CreateGeorgioIntro()); break;
                        case 1: __instance.AddClient(StoreClientUniqueList.CreateGeorgioIntro2()); break;
                        case 2: __instance.AddClient(StoreClientUniqueList.CreateGeorgioBackpack()); break;
                        case 3: if (!StartingPerk.IsMaimed()) __instance.AddClient(StoreClientUniqueList.CreateGeorgioAssistance()); break;
                        case 4: __instance.AddClient(StoreClientUniqueList.CreateGeorgio2()); break;
                        case 5: __instance.AddClient(StoreClientUniqueList.CreateGeorgio3()); break;
                        case 6: __instance.AddClient(StoreClientUniqueList.CreateGeorgioLuckIntro()); break;
                        case 7: __instance.AddClient(StoreClientUniqueList.CreateGeorgioLuckSale()); break;
                        case 8: __instance.AddClient(StoreClientUniqueList.CreateGeorgio4()); break;
                        case 9: __instance.AddClient(StoreClientUniqueList.CreateGeorgioLoan()); break;
                    }
                    // 核废料支线照原版（条件 + 一次性标记）
                    var cfg = PlayerStore.GetStoreClientData();
                    if (cfg != null && cfg.nuclearWasteDumped > 0 && !cfg.georgioNuclearWasteVisited)
                    {
                        cfg.georgioNuclearWasteVisited = true;
                        __instance.AddClient(StoreClientUniqueList.CreateGeorgioNuclearWaste());
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：压缩乔治奥线失败 " + e.Message); }
                return false;
            }
        }

        // ---------------------------------------------------------------- 卢恩警长（6 个节点）
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckStoryLineOfficerLun))]
        internal static class LunPatch
        {
            private static bool Prefix(StoreClientManager __instance)
            {
                if (!ShouldCompress || __instance == null) return true;
                try
                {
                    int k = K();
                    if (k < 0 || k > 5) return false;
                    var data = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientData : null;
                    switch (k)
                    {
                        case 0: __instance.AddClient(StoreClientUniqueList.CreateOfficerLunVisit()); break;
                        case 1: __instance.AddClient(StoreClientUniqueList.CreateOfficerLunShot()); break;
                        case 2: __instance.AddClient(StoreClientUniqueList.CreateLunCriminel()); break;
                        case 3: __instance.AddClient(StoreClientUniqueList.CreateOfficerLunBackOnDuty()); break;
                        case 4: if (data != null && data.lunAddictionLevel > 0) __instance.AddClient(StoreClientUniqueList.CreateOfficerLunSurplus()); break;
                        case 5: if (data != null && data.lunAddictionLevel > 0 && !data.officerLunArrested) __instance.AddClient(StoreClientUniqueList.CreateOfficerLunInspection()); break;
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：压缩卢恩线失败 " + e.Message); }
                return false;
            }
        }

        // ---------------------------------------------------------------- 内利斯（4 个节点）
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.CheckStoryLineNellis))]
        internal static class NellisPatch
        {
            private static bool Prefix(StoreClientManager __instance)
            {
                if (!ShouldCompress || __instance == null) return true;
                try
                {
                    int k = K();
                    if (k < 0 || k > 3) return false;
                    switch (k)
                    {
                        case 0: __instance.AddClient(StoreClientUniqueList.Nellis1()); break;
                        case 1: __instance.AddClient(StoreClientUniqueList.Nellis2()); break;
                        case 2: __instance.AddClient(StoreClientUniqueList.Nellis3()); break;
                        case 3: __instance.AddClient(StoreClientUniqueList.Nellis4()); break;
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 80天环游地球：压缩内利斯线失败 " + e.Message); }
                return false;
            }
        }
    }
}
