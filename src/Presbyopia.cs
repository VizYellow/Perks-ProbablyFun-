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
                    DiagSwitch.Log(Plugin.LogTag + " 散光：" + label + " 的商品画面已关掉（放大镜下看不见东西）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：处理 " + label + " 失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- ② 柜台放大镜模式：也不让看清

        // ---------------------------------------------------------------- ② 柜台放大镜模式：也不让看清

        /// <summary>我们**替玩家保存过** shootingCamera 的进入前基线，退出/校对时据此还原。</summary>
        private static bool _shootSaved;
        /// <summary>被我们改过视野的那台相机（= `StoreUIManager.shootingCamera`）。</summary>
        private static Camera _shootRef;
        /// <summary>进入放大模式前 shootingCamera 的「期望尺寸」（= 原版存进 `magnifyBaseOrthoSize` 的那个）。</summary>
        private static float _shootBaseBefore;
        /// <summary>我们写进 shootingCamera 的那个值（= 进入时的 main intended）—— 用来认「还是我留下的异常值」。</summary>
        private static float _shootWrittenTo;

        /// <summary>
        /// 进入放大模式前的基线，**写进存档**（per-save ModData）。
        ///
        /// 为什么需要：玩家 2026-12 #105 说「就算移除了对存档的修改也不会复原」——
        /// 老版本直接写 `cam.orthographicSize`，`LetterboxManager.worldCams[cam].baseOrtho`
        /// 停在错误值并随存档复活；只修写入方式**治不了已经坏掉的档**。
        /// 所以进入时把正确基线记进 ModData，特质一旦不再生效（读档/开门时检查），
        /// 就把 shootingCamera 的期望尺寸按这条基线写回去，然后清键（只自愈一次）。
        /// </summary>
        private const string BaseOrthoKey = "dsp_presbyopia_ortho_base";

        private static void RememberBase(float value)
        {
            try { ModData.Set(BaseOrthoKey, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); }
            catch { }
        }

        private static bool TryReadBase(out float value)
        {
            value = 0f;
            try
            {
                string raw = ModData.Get(BaseOrthoKey, null);
                if (string.IsNullOrEmpty(raw)) return false;
                return float.TryParse(raw, System.Globalization.NumberStyles.Float,
                                      System.Globalization.CultureInfo.InvariantCulture, out value) && value > 0f;
            }
            catch { return false; }
        }

        private static void ClearBase()
        {
            try { ModData.Set(BaseOrthoKey, ""); } catch { }
        }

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
                    _shootBaseBefore = LetterboxManager.GetIntendedOrthographicSize(shoot);
                    _shootRef = shoot;
                    _shootSaved = true;
                    if (_shootBaseBefore > 0f) RememberBase(_shootBaseBefore);   // 写进存档，便于「特质移除后自愈」

                    float mainIntended = LetterboxManager.GetIntendedOrthographicSize(main);
                    if (mainIntended <= 0f) return;
                    _shootWrittenTo = mainIntended;

                    // ✅ 走原版那套（同时更新 baseOrtho / lastApplied），不再直接写 cam.orthographicSize
                    LetterboxManager.SetIntendedOrthographicSize(shoot, mainIntended);
                    PinMagnifyView(main, shoot);
                    DiagSwitch.Log(Plugin.LogTag + " 散光：放大镜视野与正常视野相同（intended ortho "
                              + mainIntended.ToString("F2") + "；进入前 " + _shootBaseBefore.ToString("F2") + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 散光：设置视野失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 退出放大模式：原版会用 `magnifyBaseOrthoSize` 还原（StoreUIManager.cs:1249），
        /// 那正是**进入前**的期望尺寸（= 我们记的 `_shootBaseBefore`）。这里做兜底校对。
        ///
        /// 幂等性（owner 要求 ①）：原版刚把 shoot 设回 `magnifyBaseOrthoSize`，我们**再设一次同一个值**。
        /// 读回来 `GetIntendedOrthographicSize(shoot)` 就该等于 `_shootBaseBefore`：
        ///   · 相等 → 什么都不做（只清状态），**不产生任何写入，也就不会抖动**；
        ///   · 不等（原版那条还原没跑到 / 被别的 mod 改了 / 特质已被移除）→ 才写一次。
        /// `SetIntendedOrthographicSize` 内部是 `num = size * CurrentFactor(); baseOrtho = size;
        /// lastApplied = num; cam.orthographicSize = num`（LetterboxManager.cs:414-429），
        /// 同一 size 重复代入结果完全一致（纯函数），没有副作用。
        /// </summary>
        [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ExitMagnifyingMode))]
        internal static class ExitMagnifyRestorePatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!_shootSaved || _shootRef == null || _shootBaseBefore <= 0f) return;

                    float now = LetterboxManager.GetIntendedOrthographicSize(_shootRef);
                    if (!Mathf.Approximately(now, _shootBaseBefore))
                    {
                        LetterboxManager.SetIntendedOrthographicSize(_shootRef, _shootBaseBefore);
                        DiagSwitch.Log(Plugin.LogTag + " 散光：退出放大模式，视野期望值还原 "
                                  + now.ToString("F2") + " → " + _shootBaseBefore.ToString("F2"));
                    }
                    _shootSaved = false;
                    _shootRef = null;
                    _shootBaseBefore = 0f;
                    _shootWrittenTo = 0f;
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
                    if (!_shootSaved) return;
                    var shoot = GetShotCamera(__instance);
                    if (shoot == null) return;

                    float now = LetterboxManager.GetIntendedOrthographicSize(shoot);
                    if (Mathf.Approximately(now, _shootBaseBefore)) return;
                    if (_shootBaseBefore > 0f) LetterboxManager.SetIntendedOrthographicSize(shoot, _shootBaseBefore);
                    _shootSaved = false;
                    _shootRef = null;
                    _shootBaseBefore = 0f;
                    _shootWrittenTo = 0f;
                    DiagSwitch.Log(Plugin.LogTag + " 散光：特质已移除，缩放时把视野期望值拉回原值");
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

        // ---------------------------------------------------------------- ③ 特质移除后校对（owner 要求 ②）

        /// <summary>
        /// 校对一次：**若我们还留着一份进入前基线，而当前 `shoot` 的期望尺寸仍是我们写进去的那个异常值**
        /// ⇒ 强制 Set 回 `_shootBaseBefore`。
        ///
        /// 触发面（owner 2026-12 要求）：
        ///   · `ExitMagnifyingMode` Postfix（见上面，已内含同类判断）
        ///   · `PlayerStore.BeginDay`（每天开门前跑一次）
        ///   · 读档（`Plugin.HandleGameLoaded`）
        ///
        /// 「移除特质」两种含义都覆盖：
        ///   · 局内洗点 / 特质失效 → `Has()` 变 false，但我们仍然按基线还原（不看特质）。
        ///   · 禁用 mod → 本类静态状态随之消失，此时靠**写进存档**的 `dsp_presbyopia_ortho_base`
        ///     （`TryReadBase`）兜底，见下面的 `SelfHealFromSave`。
        ///
        /// 只做「认得出是我留下的值」的还原：`now ≈ _shootWrittenTo`（进入时写进去的 main intended）
        /// 或者是 `now ≈ _shootBaseBefore` 之外的值且没有别的东西动过 —— 保守起见，只在
        /// `now ≈ _shootWrittenTo` 时强改，避免误改别的 mod（如"放大镜增强"）特意调过的视野。
        /// </summary>
        internal static void Reconcile(string reason)
        {
            try
            {
                if (!_shootSaved) return;
                var shoot = _shootRef != null ? _shootRef : GetShotCamera(StoreUIManager.Instance);
                if (shoot == null || _shootBaseBefore <= 0f) return;

                float now = LetterboxManager.GetIntendedOrthographicSize(shoot);
                bool stillOurs = _shootWrittenTo > 0f && Mathf.Approximately(now, _shootWrittenTo);
                bool alreadyOk = Mathf.Approximately(now, _shootBaseBefore);

                if (alreadyOk)
                {
                    // 已经回到基线（原版 Exit 自己还原过 / 我们上一轮还原过）→ 清状态，不再写
                    _shootSaved = false;
                    _shootRef = null;
                    _shootBaseBefore = 0f;
                    _shootWrittenTo = 0f;
                    return;
                }
                if (!stillOurs) return;   // 不是我们留下的值：可能是别的 mod 有意调的，别动

                LetterboxManager.SetIntendedOrthographicSize(shoot, _shootBaseBefore);
                DiagSwitch.Log(Plugin.LogTag + " 散光：视野校对 —— 仍是我留下的 " + now.ToString("F2")
                          + "，还原为进入前 " + _shootBaseBefore.ToString("F2") + "（" + reason + "）");
                _shootSaved = false;
                _shootRef = null;
                _shootBaseBefore = 0f;
                _shootWrittenTo = 0f;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 散光：视野校对失败（" + reason + "）" + e.Message);
            }
        }

        /// <summary>
        /// 换天 / 开门时跑：先做内存校对，再做存档兜底自愈。
        /// 由 `PlayerStore.BeginDay` Postfix 调用。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayReconcilePatch
        {
            private static void Postfix() { Reconcile("换天"); }
        }

        /// <summary>
        /// **禁用 mod 那种「移除」的兜底**：本类静态状态已经没了，只剩存档里那条基线键
        /// （`dsp_presbyopia_ortho_base`，`RememberBase` 写进去的）。
        /// 当前值跟它不一样就写回去，然后清键（只自愈一次，避免覆盖玩家后来自己调的视野）。
        /// </summary>
        private static void SelfHealFromSave(string reason)
        {
            try
            {
                float baseSize;
                if (!TryReadBase(out baseSize)) return;    // 没记录过：没坏，不动

                var shoot = GetShotCamera(StoreUIManager.Instance);
                if (shoot == null) return;                 // 场景还没建好，等下次

                float now = LetterboxManager.GetIntendedOrthographicSize(shoot);
                if (!Mathf.Approximately(now, baseSize))
                {
                    LetterboxManager.SetIntendedOrthographicSize(shoot, baseSize);
                    DiagSwitch.Log(Plugin.LogTag + " 散光：按存档基线自愈放大镜视野 "
                              + now.ToString("F2") + " → " + baseSize.ToString("F2") + "（" + reason + "）");
                }
                ClearBase();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 散光：存档基线自愈失败 " + e.Message);
            }
        }

        /// <summary>读档兜底（由 `Plugin.HandleGameLoaded` 调用）：内存校对 + 存档自愈。</summary>
        internal static void OnGameLoaded()
        {
            Reconcile("读档");
            SelfHealFromSave("读档");
        }

        /// <summary>开门兜底（由 `Plugin.OnStoreOpened` 调用）：内存校对 + 存档自愈。</summary>
        internal static void OnStoreOpened()
        {
            Reconcile("开门");
            SelfHealFromSave("开门");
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
                DiagSwitch.Log(Plugin.LogTag + " 散光：镜片放不大");
                return false;
            }
        }
    }
}
