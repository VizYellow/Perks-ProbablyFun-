using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 散光（1 点）：**放大镜会让你看不见任何东西。**
    ///
    /// 实现：验货面板（质品检查）里，每个品类都有 Small / Large 两层，
    /// 真正画出商品的是 Large 层（两层都是全屏 1920×1080；Small 层不显示商品）。
    /// 所以用放大镜验货时把 Large 层关掉 —— 镜片里什么都没有，商品整个看不见。
    ///
    /// 附带：柜台上的放大镜"放大模式"也不再拉近视野（把 shootingCamera 的 ortho 对齐主相机、
    /// 并禁止再放大），免得开个镜子反而看清了细节。
    /// </summary>
    internal static class Presbyopia
    {
        // ---------------------------------------------------------------- ① 验货：看不见任何东西
        [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.OnInspectItem))]
        internal static class BlindInspectionPatch
        {
            private static void Postfix(InspectionUIManager __instance)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPresbyopia)) return;
                try
                {
                    Blind(__instance.cigaretteUISmall, __instance.cigaretteUILarge, "香烟");
                    Blind(__instance.fuelUISmall, __instance.fuelUILarge, "等离子电池");
                    Blind(__instance.stampUISmall, __instance.stampUILarge, "食品券");
                    Blind(__instance.injectorUISmall, __instance.injectorUILarge, "注射器");
                    Blind(__instance.ribwichUISmall, __instance.ribwichUILarge, "肋排堡");
                    Blind(__instance.appHandUISmall, __instance.appHandUILarge, "仿生手");
                    Blind(__instance.insBerryUISmall, __instance.insBerryUILarge, "浆果");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：关掉验货画面失败 " + e.Message);
                }
            }

            private static void Blind(MonoBehaviour small, MonoBehaviour large, string label)
            {
                try
                {
                    var largeGo = large != null ? large.gameObject : null;
                    if (largeGo == null || !largeGo.activeSelf) return;

                    largeGo.SetActive(false);
                    Debug.Log(Plugin.LogTag + " 散光：" + label + " 的商品画面已关掉（放大镜下看不见东西）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：处理 " + label + " 失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 柜台放大镜模式：也不让看清
        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.EnterMagnifyingMode))]
        internal static class NoLensZoomPatch
        {
            private static void Postfix(StoreUIManager __instance)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPresbyopia)) return;
                try
                {
                    var main = __instance.mainCamera != null ? __instance.mainCamera.GetComponent<Camera>() : null;
                    var shoot = __instance.shootingCamera != null ? __instance.shootingCamera.GetComponent<Camera>() : null;
                    if (main == null || shoot == null) return;
                    if (main.orthographicSize <= 0f) return;

                    shoot.orthographicSize = main.orthographicSize;
                    PinMagnifyView(main, shoot);
                    Debug.Log(Plugin.LogTag + " 散光：放大镜视野与正常视野相同（ortho "
                              + main.orthographicSize.ToString("F2") + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：设置视野失败 " + e.Message);
                }
            }
        }

        private static bool _pinning;

        /// <summary>放大模式期间每帧把 shootingCamera 的视野钉成主相机的值（防止别处改回去）。</summary>
        private static void PinMagnifyView(Camera main, Camera shoot)
        {
            // ⚠ 判据要带「宿主还活着」：DspRunner 的物体被销毁（读档/换场景）时协程直接终止，
            // finally 不一定跑 → `_pinning` 永远是 true → 放大镜视野永久不再钉（技能 §49 同源坑）。
            if ((_pinning && DspRunner.Alive) || ModHook.Instance == null) return;
            _pinning = true;
            DspRunner.Run(PinRoutine(main, shoot));
        }

        private static IEnumerator PinRoutine(Camera main, Camera shoot)
        {
            try
            {
                while (StoreUIManager.Instance != null && StoreUIManager.Instance.isMagnifyingMode)
                {
                    if (main != null && shoot != null && main.orthographicSize > 0f
                        && !Mathf.Approximately(shoot.orthographicSize, main.orthographicSize))
                    {
                        shoot.orthographicSize = main.orthographicSize;
                    }
                    yield return null;
                }
            }
            finally
            {
                _pinning = false;
            }
        }

        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ToggleMagnifyZoom))]
        internal static class NoZoomPatch
        {
            private static bool Prefix()
            {
                if (!StartingOptions.Has(StartingOptions.PerkPresbyopia)) return true;
                Debug.Log(Plugin.LogTag + " 散光：镜片放不大");
                return false;
            }
        }
    }
}
