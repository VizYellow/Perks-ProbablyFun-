using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 污点证人（0 点，绿框）—— owner 2026-11-25 拍板。
    /// 描述原文：「击杀改造体或有效举报后，调查进度-10」。
    ///
    /// owner 口径：效果**触发一次就结算**、不必考虑重复叠加 —— 所以这里不做一次性标记，
    /// 每次击杀 / 每次有效举报各扣 10（扣到 0 即止）。
    ///
    /// 两个落点（都已反编译核实）：
    ///   ① **击杀改造体**：`AugHelper.OnGoodKill()`（AugHelper.cs:59，`public static void`、**无参**）
    ///      —— 原版改造体击杀的结算入口（加钱、加各派系声望、降 augPresence、发 sec_slip）。
    ///   ② **有效举报**：`PlayerStore.OnCustomerReported()`（PlayerStore.cs:3451）。
    ///      它的成功标志很干净：`storeClient.reported = true`（:3479）；而它前面的每一条早退
    ///      （没有当前客人 / 已经开枪 / `CanReport()` 为假 / 二次复检 / 被 `tryInterceptReport` 拦截）
    ///      都直接 `return`。所以「`reported` 由 false 变 true」= 有效举报（含举报通缉犯 / 卖违禁品的客人）。
    ///
    /// ⚠ 为什么**懒挂**、不用 `[HarmonyPatch]` 属性块：
    ///   `AugHelper` 的静态构造里会碰本地化（`LocalizedLines.Dialogue(...)`），
    ///   PatchAll 阶段（本地化还没就绪）解析它会抛 `Attempting to use an invalid operation handle`
    ///   → **整个 mod 被判 running=False**（事故记录见 TheyreMillions.cs:331-332 /
    ///   GatheringStorm.cs:141-142 / Vanessa.cs:381-384）。所以照 TheyreMillions 的口径，
    ///   在读档 / 开门（本地化已就绪）时由 `DeferredPatches.EnsureAll` 懒挂。
    ///   `PlayerStore.OnCustomerReported` 其实属性块也安全（我们别处就挂了 PlayerStore 的方法），
    ///   但为了「一个模块一次安装、一处失败日志」，两个钩子都在这里懒挂。
    ///
    /// 数值口径：`SecData.evidenceLevel`（SecData.cs:38，公开 int）。**只在 `> 0` 时扣** ——
    /// 负数在原版里是「无调查」的哨兵（`SecData.cs:355/433` 里 `evidenceLevel < 0` 会走另一套显示），
    /// 我们不能把它改成 0，否则玩家会莫名其妙看到「0/100」。扣完下限 0。
    /// </summary>
    internal static class TaintedWitness
    {
        /// <summary>每次触发的扣减量（owner 描述里的 -10）。</summary>
        internal const int DeductAmount = 10;

        private static bool _installed;
        private static bool _attempted;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTaintedWitness);

        internal static bool Installed => _installed;

        /// <summary>幂等；由 `DeferredPatches.EnsureAll`（读档 / 开门）调用。失败只警告这一条。</summary>
        internal static void EnsureInstalled(string reason)
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var harmony = new Harmony(Plugin.ModId + ".taintedwitness");
                bool any = false;

                // ① 击杀改造体
                var kill = AccessTools.Method(typeof(AugHelper), "OnGoodKill");
                if (kill != null)
                {
                    harmony.Patch(kill, postfix: new HarmonyMethod(typeof(TaintedWitness).GetMethod(
                        nameof(OnGoodKillPostfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    any = true;
                }
                else
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 污点证人：没找到 AugHelper.OnGoodKill，击杀改造体那一半不生效");
                }

                // ② 有效举报
                var report = AccessTools.Method(typeof(PlayerStore), "OnCustomerReported");
                if (report != null)
                {
                    harmony.Patch(report,
                        prefix: new HarmonyMethod(typeof(TaintedWitness).GetMethod(
                            nameof(ReportPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)),
                        postfix: new HarmonyMethod(typeof(TaintedWitness).GetMethod(
                            nameof(ReportPostfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    any = true;
                }
                else
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 污点证人：没找到 PlayerStore.OnCustomerReported，有效举报那一半不生效");
                }

                _installed = any;
                if (any) DiagSwitch.Log(Plugin.LogTag + " 污点证人：补丁已挂（击杀改造体 / 有效举报，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 污点证人：懒挂失败（不影响其它功能）" + e.Message);
            }
        }

        // ---------------------------------------------------------------- ① 击杀改造体

        private static void OnGoodKillPostfix()
        {
            Apply("击杀改造体");
        }

        // ---------------------------------------------------------------- ② 有效举报

        /// <summary>
        /// 先把「这次谈的是谁」存进 `__state`：举报成功后原版可能 `DismissCurrentClient()`
        /// （举报改造体会直接 `callNextWhenPossible: false` 把人撤掉，PlayerStore.cs:3490），
        /// 那时 Postfix 里再读 `currentClientInstance` 就已经是 null 了。
        /// </summary>
        private static void ReportPrefix(PlayerStore __instance, out StoreClient __state)
        {
            __state = null;
            try
            {
                if (__instance == null || __instance.currentClientInstance == null) return;
                __state = __instance.currentClientInstance.GetClientBlueprint();
            }
            catch { __state = null; }
        }

        /// <summary>
        /// 只有 `reported` 真的变成 true 才算「有效举报」（原版在 :3479 才置这个位，
        /// 之前所有拦截分支都已经 return 了）。
        /// </summary>
        private static void ReportPostfix(StoreClient __state)
        {
            try
            {
                if (__state == null || !__state.reported) return;
                Apply("有效举报（" + (__state.identifier ?? "?") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 污点证人：举报判定失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 扣调查进度

        private static void Apply(string why)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.secData == null) return;

                int before = store.secData.evidenceLevel;
                // 0 = 已经是最低；负数 = 原版「无调查」哨兵，不碰（见类注释）。
                if (before <= 0) return;

                int after = before - DeductAmount;
                if (after < 0) after = 0;
                store.secData.evidenceLevel = after;

                DiagSwitch.Log(Plugin.LogTag + " 污点证人：" + why + " → 调查进度 " + before + " → " + after);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 污点证人：扣调查进度失败 " + e.Message);
            }
        }
    }
}
