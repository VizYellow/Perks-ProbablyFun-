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
            // 每一项各自 try：以前这 6 行共用一个大 try，只要前面某一行 throw，
            // 后面的补丁（尤其文件末尾才排到的 AlcoholSmooth）就永远轮不到；
            // 而 _allDone 仍是 false ⇒ 每次读档/开门都在同一行死一次，日志里只看到一句
            // 「安装失败（下次再试）」却不知道是谁。酒精畅通第 4 次报「不生效」时排查了很久才落到这里。
            // 现在逐项兜住，单点失败只损失它自己。
            Try(reason, "FurnaceFlux", () => NewspaperRecipe.FurnaceFluxPatch.EnsureInstalled(reason));
            Try(reason, "WaterLocale", () => WaterLocaleFix.GetWaterFeaturePatch.EnsureInstalled(reason));
            Try(reason, "PoetNote", () => PoetAdmirer.CreateNotePatch.EnsureInstalled(reason));
            Try(reason, "BetterBroker", () => BetterBroker.InstallPatches(reason));
            Try(reason, "GatheringStorm", () => GatheringStorm.ShotPatch.EnsureInstalled(reason));
            Try(reason, "BribeProbe", () => PerkPatches.InspectionBribeProbe.EnsureInstalled(reason));
            // 这两处也会在别的类型上打补丁：OnEnable 时本地化没就绪容易触发对方的静态构造，
            // 所以同样放到读档/开门（那时已经安全）再挂一次，失败也无所谓（它们内部幂等）。
            Try(reason, "PerkPointSign", () => PerkPointSign.Install());
            Try(reason, "HydroHooch", () => CompatHydroHooch.EnsureInstalled());
            // 「状态播报」（PSBroadcast）兼容：把零食成瘾的戒断/戒除倒计时播报进去。
            // 没装那个 mod 就静静跳过；它不在 PatchAll 阶段挂，避免我们自己的加载被它拖死。
            Try(reason, "Broadcast", () => CompatBroadcast.EnsureInstalled(reason));
            // 「Pen 的便利性优化」兼容：它的自动丢弃会把废纸丢进垃圾桶主格；
            // 装了走私垃圾桶时改丢到右侧「丢弃」格（owner 2026-12-25）。
            Try(reason, "NoTrashPenRedirect", () => NoTrashPenRedirect.EnsureInstalled(reason));
            // 哥斯拉 / 漫游癖 ×《深空密教：神秘学扩展》(occult_expansion)：它的活力/离开地点/读档同步
            // 会用 `n - AppliedTonight` 覆盖式写回 visitLeftTonight，吃掉哥斯拉的 +3 / 漫游癖的 +1。
            Try(reason, "CompatOccultVisits", () => CompatOccultVisits.EnsureInstalled(reason));

            // 污点证人（owner 2026-11-25）：击杀改造体 / 有效举报 → 调查进度 -10。
            // 目标是 `AugHelper`（静态构造碰本地化，绝不能走 PatchAll）→ 同样在这一步懒挂。
            Try(reason, "TaintedWitness", () => TaintedWitness.EnsureInstalled(reason));

            // 公民义务（owner 2026-12-05）：杀改造体无奖励 / 放走罚 100。
            // 目标同样是 `AugHelper`（静态构造碰本地化）→ 与污点证人同一时机懒挂。
            Try(reason, "CivicDuty", () => CivicDuty.EnsureInstalled(reason));

            // 多充多送（owner 2026-12-05）：王尔德网络消费 1:1 返恩惠。
            // 目标 WildNetworkUI.OnUseClicked 是 private ⇒ 同样懒挂（不走 PatchAll）。
            Try(reason, "BulkRecharge", () => BulkRecharge.EnsureInstalled(reason));

            // 随叫随到（owner 2026-11-25）：联系人冷却 -1 天 + 叫了立刻上门。
            Try(reason, "SummonAnytime", () => SummonAnytime.EnsureInstalled(reason));

            // 酒精畅通（owner 2026-12-02 改法）：不再挂 WaterHelper.AddWater 钩子，
            // 改成在**产水源头**改各等级水管的杂质分布表（WaterPremadeHelper.*ContaminantDistribution）。
            // 这里仍放在懒挂阶段：WaterPremadeHelper 的静态构造会碰本地化，PatchAll 阶段不能触。
            // 读档 / 开门 / 新局都会走到这里，`Apply` 内部幂等，并且会随「本局有没有勾酒精畅通」还原或改写。
            Try(reason, "AlcoholSmooth", () => AlcoholSmooth.EnsureInstalled(reason));

            // 注意：`_allDone` 里**不含** AlcoholSmooth 的安装标志。
            // 它跟「本局有没有勾这个特质」无关（没勾也要跑一次把表还原成原版），
            // 早先把它算进「全挂好了」的条件里，会让没勾该特质的存档天天重跑一遍整个 EnsureAll。
            _allDone = NewspaperRecipe.FurnaceFluxPatch.FurnaceFluxInstalled
                       && WaterLocaleFix.GetWaterFeaturePatch.WaterLocalePatchesInstalled
                       && PoetAdmirer.CreateNotePatch.PoetNotePatchInstalled
                       && BetterBroker.RequestPatchesInstalled
                       && GatheringStorm.ShotPatch.ShotPatchInstalled
                       && PerkPatches.InspectionBribeProbe.InspectionProbeInstalled;
            if (_allDone) DiagSwitch.Log(Plugin.LogTag + " 延迟补丁：全部已挂上（" + reason + "）");
        }

        /// <summary>单点兜底：某一项装不上只记一条带名字的警告，不影响后面的人。</summary>
        private static void Try(string reason, string name, Action install)
        {
            try { install(); }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 延迟补丁：" + name + " 安装失败（" + reason + "）" + e.Message);
            }
        }
    }
}
