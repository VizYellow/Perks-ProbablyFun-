using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 污点证人（0 点，绿框）—— owner 2026-12-22 定稿。
    /// 描述原文：「污点证人 0（绿）：击杀改造体或有效举报后，调查进度-20，犯罪嫌疑度减半。」
    ///
    /// owner 口径：效果**触发一次就结算**、不必考虑重复叠加 —— 所以这里不做一次性标记，
    /// 每次击杀 / 每次有效举报各扣 20（扣到 0 即止），并把犯罪嫌疑度减半。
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
    /// 数值口径：`SecData.evidenceLevel`（SecData.cs:39，公开 int）。**只在 `> 0` 时扣** ——
    /// 负数在原版里是「无调查」的哨兵（`SecData.cs:355/433` 里 `evidenceLevel < 0` 会走另一套显示），
    /// 我们不能把它改成 0，否则玩家会莫名其妙看到「0/100」。扣完下限 0。
    ///
    /// 犯罪嫌疑度：`SecData.crimeAmount`（`List<int>`，SecData.cs:33，按 crimeTypes 分项；
    /// 合计 `GetTotalCrimeValue()`，SecData.cs:349）。每项正数各自 `value / 2`（整数除法向下取整），
    /// 0 保持 0，负数不动；不碰历史累计的 crimeAmountTotal。每次触发都做，不依赖 evidenceLevel。
    /// </summary>
    internal static class TaintedWitness
    {
        /// <summary>每次触发的调查进度扣减量（owner 描述里的 -20）。</summary>
        internal const int DeductAmount = 20;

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
                var harmony = new Harmony(Plugin.HarmonyId);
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

        /// <summary>Prefix → Postfix 的逐次状态：这次谈的是谁、进来时是否已经被举报过。</summary>
        private struct ReportState
        {
            internal StoreClient Client;
            internal bool AlreadyReported;
        }

        /// <summary>
        /// 先把「这次谈的是谁」存进 `__state`：举报成功后原版可能 `DismissCurrentClient()`
        /// （举报改造体会直接 `callNextWhenPossible: false` 把人撤掉，PlayerStore.cs:3490），
        /// 那时 Postfix 里再读 `currentClientInstance` 就已经是 null 了。
        /// 同时记下进来时的 `reported`：已经举报过的客户再进本方法会被原版早退，不能再结算一次。
        /// </summary>
        private static void ReportPrefix(PlayerStore __instance, out ReportState __state)
        {
            __state = default;
            try
            {
                if (__instance == null || __instance.currentClientInstance == null) return;
                var blueprint = __instance.currentClientInstance.GetClientBlueprint();
                if (blueprint == null) return;
                __state.Client = blueprint;
                __state.AlreadyReported = blueprint.reported;
            }
            catch { __state = default; }
        }

        /// <summary>
        /// 只有 `reported` 由 false 变成 true 才算「有效举报」：原版在置位前所有拦截分支都已 return；
        /// 已经举报过的客户（进来时 `reported` 已为 true）再进会被 `CanReport()` 的 reported 检查挡掉，
        /// 这里也必须跳过，避免同一客户重复结算。
        /// </summary>
        private static void ReportPostfix(ReportState __state)
        {
            try
            {
                if (__state.Client == null || __state.AlreadyReported || !__state.Client.reported) return;
                Apply("有效举报（" + (__state.Client.identifier ?? "?") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 污点证人：举报判定失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 每次触发：调查进度 -20 + 犯罪嫌疑度减半

        private static void Apply(string why)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.secData == null) return;

                var sec = store.secData;

                // ① 调查进度：0 = 已经是最低；负数 = 原版「无调查」哨兵，不碰（见类注释）。
                int before = sec.evidenceLevel;
                if (before > 0)
                {
                    int after = before - DeductAmount;
                    if (after < 0) after = 0;
                    sec.evidenceLevel = after;
                    DiagSwitch.Log(Plugin.LogTag + " 污点证人：" + why + " → 调查进度 " + before + " → " + after);
                }

                // ② 犯罪嫌疑度：crimeAmount 每项正数各自 / 2，逐项写回（合计 GetTotalCrimeValue 随之减半）。
                //    取整口径：正数整数除法向下取整（7 → 3、1 → 0）；0 保持 0；负数原样不动。
                //    与调查进度相互独立：evidenceLevel <= 0（无调查）时这一半照做。
                //    只挂在既有两个触发点的 Postfix 上，每次击杀 / 每次有效举报只调一次本方法 → 只减一次。
                try
                {
                    var list = sec.crimeAmount;
                    if (list == null || list.Count == 0) return;

                    int totalBefore = 0;
                    int totalAfter = 0;
                    for (int i = 0; i < list.Count; i++)
                    {
                        int value = list[i];
                        if (value <= 0) continue;
                        list[i] = value / 2;
                        totalBefore += value;
                        totalAfter += list[i];
                    }
                    if (totalBefore <= 0) return;

                    DiagSwitch.Log(Plugin.LogTag + " 污点证人：" + why + " → 犯罪嫌疑度 " + totalBefore + " → " + totalAfter);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 污点证人：犯罪嫌疑度减半失败 " + e.Message);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 污点证人：调查进度扣减失败 " + e.Message);
            }
        }
    }
}
