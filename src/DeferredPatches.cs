using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「延迟安装」的补丁总闸（玩家 2026-11-10 反馈的 `running=False` 事故）。
    ///
    /// 事故链：ModLoader 在本 mod `Init` **之前**就 `Harmony.PatchAll(assembly)`；
    /// 而 Harmony 解析某些目标类型时会触发它们的**静态构造**，这些静态构造里会调
    /// `LocHelper.GetLocalizedMechanic(...)` / `LocalizedLines.Mechanic(...)`，
    /// 那时 Unity Localization 资源还没就绪 → 抛
    /// `Exception: Attempting to use an invalid operation handle` →
    /// PatchAll 整体失败 → `[ModLoader] audit: … running=False` → **所有特质一起失效**。
    ///
    /// 已知会碰本地化的目标类型：`IngotPurityHelper`（→`ItemConditionList`）、
    /// `WaterFeatureHelper`、`PreBuiltItemHelper`、`StoreRequestList`。
    /// 这些补丁一律**不用 [HarmonyPatch] 属性**，改成读档/开门时懒挂（那时本地化已就绪）。
    /// </summary>
    internal static class DeferredPatches
    {
        private static bool _allDone;

        internal static void EnsureAll(string reason)
        {
            if (_allDone) return;
            try
            {
                NewspaperRecipe.FurnaceFluxPatch.EnsureInstalled(reason);
                WaterLocaleFix.GetWaterFeaturePatch.EnsureInstalled(reason);
                PoetAdmirer.CreateNotePatch.EnsureInstalled(reason);
                BetterBroker.InstallPatches(reason);
                GatheringStorm.ShotPatch.EnsureInstalled(reason);
                PerkPatches.InspectionBribeProbe.EnsureInstalled(reason);
                // 这两处也会在别的类型上打补丁：OnEnable 时本地化没就绪容易触发对方的静态构造，
                // 所以同样放到读档/开门（那时已经安全）再挂一次，失败也无所谓（它们内部幂等）。
                try { PerkPointSign.Install(); } catch { }
                try { CompatHydroHooch.EnsureInstalled(); } catch { }
                // 「状态播报」（PSBroadcast）兼容：把零食成瘾的戒断/戒除倒计时播报进去。
                // 没装那个 mod 就静静跳过；它不在 PatchAll 阶段挂，避免我们自己的加载被它拖死。
                try { CompatBroadcast.EnsureInstalled(reason); } catch { }

                // 污点证人（owner 2026-11-25）：击杀改造体 / 有效举报 → 调查进度 -10。
                // 目标是 `AugHelper`（静态构造碰本地化，绝不能走 PatchAll）→ 同样在这一步懒挂。
                try { TaintedWitness.EnsureInstalled(reason); } catch { }

                // 随叫随到（owner 2026-11-25）：联系人冷却 -1 天 + 叫了立刻上门。
                try { SummonAnytime.EnsureInstalled(reason); } catch { }

                // 酒精畅通（owner 2026-12-02 改法）：不再挂 WaterHelper.AddWater 钩子，
                // 改成在**产水源头**改各等级水管的杂质分布表（WaterPremadeHelper.*ContaminantDistribution）。
                // 这里仍放在懒挂阶段：WaterPremadeHelper 的静态构造会碰本地化，PatchAll 阶段不能触。
                // 读档 / 开门 / 新局都会走到这里，`Apply` 内部幂等，并且会随「本局有没有勾酒精畅通」还原或改写。
                try { AlcoholSmooth.EnsureInstalled(reason); } catch { }


                _allDone = NewspaperRecipe.FurnaceFluxPatch.FurnaceFluxInstalled
                           && WaterLocaleFix.GetWaterFeaturePatch.WaterLocalePatchesInstalled
                           && PoetAdmirer.CreateNotePatch.PoetNotePatchInstalled
                           && BetterBroker.RequestPatchesInstalled
                           && GatheringStorm.ShotPatch.ShotPatchInstalled
                           && PerkPatches.InspectionBribeProbe.InspectionProbeInstalled
                           && AlcoholSmooth.AlcoholPatchesInstalled;
                if (_allDone) Debug.Log(Plugin.LogTag + " 延迟补丁：全部已挂上（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 延迟补丁：安装失败（下次再试）" + e.Message);
            }
        }
    }
}
