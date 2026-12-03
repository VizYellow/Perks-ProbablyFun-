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
    /// 附带：柜台上的放大镜"放大模式"也不再拉近视野（让 shootingCamera 的视野与主相机一致、并禁止放大），
    /// 免得开个镜子反而看清了细节。
    ///
    /// ⚠ 2026-12-0x #105（工坊玩家 Mejiro ArDan：「放大镜特质就算移除了对存档的修改也不会复原」）：
    ///   以前这里是**直接写 `shoot.orthographicSize`**，绕过了原版那套 `LetterboxManager`：
    ///     · 原版进放大模式时 `magnifyBaseOrthoSize = LetterboxManager.GetIntendedOrthographicSize(shoot)`
    ///       （StoreUIManager.cs:1220）；退出时 `LetterboxManager.SetIntendedOrthographicSize(shoot, magnifyBaseOrthoSize)`
    ///       还原（:1249）；缩放切换也是走 `SetIntendedOrthographicSize`（:1267）。
    ///     · `LetterboxManager.SetIntendedOrthographicSize`（LetterboxManager.cs:414-429）会同时写
    ///       `worldCams[cam].baseOrtho` 和 `lastApplied`，再由它自己按「当前信箱比例」重算实际 ortho。
    ///       我们只改 `cam.orthographicSize`，**`baseOrtho` 还是旧的** ⇒ 两者不一致 ⇒
    ///       退出后下一次 `MaintainWorldCameras` 又按旧 baseOrtho 重算，视野就永久歪在错的值上，
    ///       而且这个状态会随相机进存档复活。
    ///   现在**所有写入都改成 `LetterboxManager.SetIntendedOrthographicSize`**，和原版同源；
    ///   另外加 `ExitMagnifyingMode` / `ToggleMagnifyZoom` 的 Postfix 做兜底还原。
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

        /// <summary>「特质生效期间我们改过 shootingCamera 的视野」——退出时要据此还原。</summary>
        private static bool _touchedView;
        private static Camera _touchedCam;
        /// <summary>进入放大模式前 shootingCamera 的「期望尺寸」（= 原版存进 magnifyBaseOrthoSize 的那个）。</summary>
        private static float _baseBefore;

        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.EnterMagnifyingMode))]
        internal static class NoLensZoomPatch
        {
            private static void Postfix(StoreUIManager __instance)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPresbyopia)) return;
                try
                {
                    var main = GetMainCamera(__instance);
                    var shoot = GetShotCamera(__instance);
                    if (main == null || shoot == null) return;

                    // ⚠ 原版这个 Postfix 跑完之后 `magnifyBaseOrthoSize` 已经存好了「进入前的期望尺寸」
                    //   （StoreUIManager.cs:1220）。我们把它记下来，退出时用它还原。
                    _baseBefore = LetterboxManager.GetIntendedOrthographicSize(shoot);
                    _touchedCam = shoot;
                    _touchedView = true;

                    float mainIntended = LetterboxManager.GetIntendedOrthographicSize(main);
                    if (mainIntended <= 0f) return;

                    // ✅ 走原版那套（同时更新 baseOrtho / lastApplied），不再直接写 cam.orthographicSize
                    LetterboxManager.SetIntendedOrthographicSize(shoot, mainIntended);
                    PinMagnifyView(main, shoot);
                    Debug.Log(Plugin.LogTag + " 散光：放大镜视野与正常视野相同（intended ortho "
                              + mainIntended.ToString("F2") + "；进入前 " + _baseBefore.ToString("F2") + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：设置视野失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 退出放大模式：原版会用 `magnifyBaseOrthoSize` 还原（StoreUIManager.cs:1249），
        /// 那是**进入前**的期望尺寸，本来是对的。这里做的是兜底：
        ///   · 若特质已被移除（`!Has`），或原版那条还原没跑到（异常/时序），
        ///     我们显式把 shootingCamera 的期望尺寸写回 `_baseBefore`；
        ///   · 之后清掉「我改过」的标记，避免下次再误还原别人的值。
        /// </summary>
        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ExitMagnifyingMode))]
        internal static class ExitMagnifyRestorePatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!_touchedView || _touchedCam == null || _baseBefore <= 0f) return;

                    float now = LetterboxManager.GetIntendedOrthographicSize(_touchedCam);
                    if (!Mathf.Approximately(now, _baseBefore))
                    {
                        LetterboxManager.SetIntendedOrthographicSize(_touchedCam, _baseBefore);
                        Debug.Log(Plugin.LogTag + " 散光：退出放大模式，视野期望值还原 "
                                  + now.ToString("F2") + " → " + _baseBefore.ToString("F2"));
                    }
                    _touchedView = false;
                    _touchedCam = null;
                    _baseBefore = 0f;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：退出放大模式还原视野失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 缩放切换：特质在的时候照旧拦掉（`NoZoomPatch` 已经 return false）。
        /// 特质**移除之后**再切缩放，就让原版正常走 —— 但它会用到 `magnifyBaseOrthoSize`，
        /// 若那份基准被我们改坏过就会算出歪值，所以这里补一次「基准对齐」。
        /// </summary>
        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ToggleMagnifyZoom))]
        internal static class ToggleZoomRestorePatch
        {
            private static void Postfix(StoreUIManager __instance)
            {
                if (StartingOptions.Has(StartingOptions.PerkPresbyopia)) return;   // 特质在：被 NoZoomPatch 拦掉，走不到这
                try
                {
                    if (!_touchedView) return;
                    var shoot = GetShotCamera(__instance);
                    if (shoot == null) return;

                    float now = LetterboxManager.GetIntendedOrthographicSize(shoot);
                    if (Mathf.Approximately(now, _baseBefore)) return;
                    if (_baseBefore > 0f) LetterboxManager.SetIntendedOrthographicSize(shoot, _baseBefore);
                    _touchedView = false;
                    _touchedCam = null;
                    _baseBefore = 0f;
                    Debug.Log(Plugin.LogTag + " 散光：特质已移除，缩放时把视野期望值拉回原值");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：缩放后校正视野失败 " + e.Message);
                }
            }
        }

        private static Camera GetMainCamera(StoreUIManager ui)
        {
            try
            {
                return ui != null && ui.mainCamera != null ? ui.mainCamera.GetComponent<Camera>() : null;
            }
            catch { return null; }
        }

        private static Camera GetShotCamera(StoreUIManager ui)
        {
            try
            {
                return ui != null && ui.shootingCamera != null ? ui.shootingCamera.GetComponent<Camera>() : null;
            }
            catch { return null; }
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
                    if (main != null && shoot != null)
                    {
                        float mainIntended = LetterboxManager.GetIntendedOrthographicSize(main);
                        float shootIntended = LetterboxManager.GetIntendedOrthographicSize(shoot);
                        if (mainIntended > 0f && !Mathf.Approximately(shootIntended, mainIntended))
                        {
                            // ✅ 同样走 LetterboxManager，保持 baseOrtho / lastApplied 一致
                            LetterboxManager.SetIntendedOrthographicSize(shoot, mainIntended);
                        }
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
