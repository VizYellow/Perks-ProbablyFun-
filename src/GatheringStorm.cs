using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 风云际会（0，中性）：大大提升通缉犯出现的概率（翻倍），
    /// 直到你遇见过所有通缉犯，或者举报、射击任意一名通缉犯。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 通缉犯生成在 `StoreClientManager.HandleWantedClient()`：
    ///       第 5 天起（且 skipIntro 时第 13 天起）才有概率，
    ///       掷 `GetRandomClientSpawnChance()`：
    ///           `daySinceWantedWasQueued >= 16` → 100
    ///           否则 `min(100, 4 + 2 * max(0, daySinceWantedWasQueued - 1))`
    ///       命中后从 `possibleRandomWantedClient` 里挑一个没抓过的。
    ///   · 可随机的通缉犯 id 列表 = `StoreClientManager.possibleRandomWantedClient`
    ///     （wanted1/2/3/6/7/8/9 共 7 个）。
    ///   · 「举报」= `PlayerStore.OnCustomerReported()`（点举报、真的举报成功且是通缉犯）；
    ///     `OnCriminalVisit` 只是「到店」（每个客人都走），不代表举报。
    ///   · 「射击」= 两条结算路都收尾：
    ///       - `AugHelper.CleanupKill()`：误杀平民 / 不可捕获的通缉犯被射杀（MANSLAUGHTER 结算）；
    ///       - `PlayerStore.OnWantedClientShot()`：shotCountsAsCapture=true 的通缉犯被射杀（捕获结算，
    ///         如 wanted6 李贝文 / Serpico，走 SHOT_WANTED_CAPTURE，不经过 CleanupKill）。
    ///     改造体射杀走 `AugHelper.OnGoodKill()`，两条都不经过 → 不算结束。
    /// </summary>
    internal static class GatheringStorm
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkGatheringStorm);

        private const string MetKey = "dsp_gathering_met";     // 见过的通缉犯 poster id，逗号分隔
        private const string DoneKey = "dsp_gathering_done";   // 已经结束（见过全部 / 举报 / 射击）

        internal static void ResetSession() { }

        private static bool IsDone()
        {
            try { return ModData.GetInt(DoneKey, 0) == 1; }
            catch { return false; }
        }

        private static void SetDone(string reason)
        {
            try
            {
                if (IsDone()) return;
                ModData.SetInt(DoneKey, 1);
                PlayerStore.Instance?.AddNightLog(Txt.Get("dsp_gathering_done"), "8a7a6a");
                DiagSwitch.Log(Plugin.LogTag + " 风云际会：结束（" + reason + "），通缉犯概率恢复正常");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 风云际会：收尾失败 " + e.Message);
            }
        }

        private static HashSet<string> LoadMet()
        {
            var set = new HashSet<string>();
            try
            {
                string raw = ModData.Get(MetKey, "");
                if (!string.IsNullOrEmpty(raw))
                {
                    foreach (var s in raw.Split(','))
                    {
                        var t = s.Trim();
                        if (t.Length > 0) set.Add(t);
                    }
                }
            }
            catch { }
            return set;
        }

        private static void SaveMet(HashSet<string> set)
        {
            try
            {
                ModData.Set(MetKey, string.Join(",", new List<string>(set).ToArray()));
            }
            catch { }
        }

        /// <summary>记一个见过的通缉犯；凑齐「可随机通缉犯」全部 id 就收尾。</summary>
        private static void RecordMet(string posterId)
        {
            if (string.IsNullOrEmpty(posterId)) return;
            var met = LoadMet();
            if (!met.Add(posterId)) return;
            SaveMet(met);

            var manager = PlayerStore.Instance?.storeClientManager;
            var all = manager?.possibleRandomWantedClient;
            if (all == null || all.Count == 0) return;

            bool complete = true;
            foreach (var id in all)
            {
                if (!met.Contains(id)) { complete = false; break; }
            }
            DiagSwitch.Log(Plugin.LogTag + " 风云际会：见过通缉犯 " + posterId + "（" + met.Count + "/" + all.Count + "）");
            if (complete) SetDone("见过全部通缉犯");
        }

        // ---------------------------------------------------------------- 概率翻倍
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetRandomClientSpawnChance))]
        internal static class ChancePatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                if (IsDone()) return;
                if (__result >= 100) return;
                __result = Mathf.Min(100, __result * 2);
            }
        }

        // ---------------------------------------------------------------- 记「遇见过」
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class AddClientPatch
        {
            private static void Postfix(StoreClient storeClient)
            {
                if (!Active || storeClient == null) return;
                if (IsDone()) return;
                if (!storeClient.isWanted) return;
                RecordMet(storeClient.wantedPosterId);
            }
        }

        // ---------------------------------------------------------------- 举报 → 收尾
        // ⚠ 挂「举报」动作（OnCustomerReported），不是「到店」（OnCriminalVisit）：
        //   OnCriminalVisit 每个客人到店都会调（OnNextClientArrived），等于「通缉犯一到店就结束」，
        //   跟设计稿「举报、射击任意一名通缉犯」的「举报」对不上 —— 之前挂错了，玩家看到的就是
        //   「我一开枪（改造体）风云际会就失效」，其实是开枪后通缉犯到店把它收了。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnCustomerReported))]
        internal static class ReportPatch
        {
            private static StoreClient _reported;

            private static void Prefix()
            {
                _reported = null;
                if (!Active) return;
                try { _reported = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint(); }
                catch { }
            }

            private static void Postfix()
            {
                if (!Active) return;
                var bp = _reported;
                _reported = null;
                // 只有「真的举报成功」（reported=true）且是通缉犯才收尾；
                // 拦截举报 / 不能举报 / 误报无辜都不算。
                if (bp == null || !bp.isWanted || !bp.reported) return;
                SetDone("举报了通缉犯");
            }
        }

        // ---------------------------------------------------------------- 射击（捕获型通缉犯）→ 收尾
        // wanted6（李贝文）/ Serpico 这类 shotCountsAsCapture=true 的通缉犯被射杀时，
        // 原版走 SHOT_WANTED_CAPTURE → PlayerStore.OnWantedClientShot（不走 CleanupKill），
        // 所以光挂 CleanupKill 会漏掉它们。这里补上，让「射击任意一名通缉犯」完整覆盖两种结算。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnWantedClientShot))]
        internal static class WantedShotPatch
        {
            private static void Postfix(StoreClient storeClient)
            {
                if (!Active || storeClient == null || !storeClient.isWanted) return;
                SetDone("射击了通缉犯");
            }
        }

        // ---------------------------------------------------------------- 射击 → 收尾
        // ⚠ 不用 [HarmonyPatch] 属性：`AugHelper` 的静态构造里有 `LocalizedLines.Dialogue(...)`，
        // ModLoader 在 Init 之前 PatchAll 时本地化未就绪会抛 invalid operation handle，整包不加载。
        internal static class ShotPatch
        {
            private static bool _installed;

            internal static bool ShotPatchInstalled => _installed;

            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var target = AccessTools.Method(typeof(AugHelper), "CleanupKill");
                    if (target == null) return;
                    var harmony = new Harmony(Plugin.ModId + ".augshot");
                    harmony.Patch(target,
                        prefix: new HarmonyMethod(typeof(ShotPatch).GetMethod(nameof(Prefix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)),
                        postfix: new HarmonyMethod(typeof(ShotPatch).GetMethod(nameof(Postfix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    _installed = true;
                    DiagSwitch.Log(Plugin.LogTag + " 风云际会：击杀清理补丁已挂上（" + reason + "）");
                }
                catch (System.Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 风云际会：挂补丁失败（下次再试）" + e.Message);
                }
            }

            // ⚠ 玩家 2026-11-18 报：「风云际会只有开枪打通缉犯才会结束，而不是打改造体就结束」。
            //   当时按他的说法改成了 `isWanted || isAug`，但 owner 2026-11-18 定稿（按设计稿）：
            //   **只认通缉犯**，射击改造体不算结束 —— 稿里写的是「举报、射击任意一名通缉犯」。
            //   所以判定改回只判 `isWanted`；但保留那次修好的另一半：
            //   判定写在 Postfix 里时，`AugHelper.GetShotClient()` 是
            //     `StoreUIManager.Instance.shotClientInstance ?? PlayerStore.currentClientInstance`
            //     （AugHelper.cs:23-26）—— `CleanupKill` 跑完之后 shotClientInstance 可能已被清、
            //     currentClientInstance 也可能换人，于是 Postfix 拿到的根本不是刚被射的那个人。
            //   现在：Prefix 先把「刚被射的客户」抄下来，Postfix 只用这份快照。
            private static StoreClientInstance _shotAt;

            private static void Prefix()
            {
                if (!Active) return;
                try
                {
                    _shotAt = StoreUIManager.Instance != null ? StoreUIManager.Instance.shotClientInstance : null;
                }
                catch { _shotAt = null; }
            }

            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    StoreClientInstance shot = _shotAt;
                    _shotAt = null;
                    // 快照拿不到就退回原版取法（至少不丢原来的通缉犯判定）
                    if (shot == null) shot = AugHelper.GetShotClient();
                    var blueprint = shot?.GetClientBlueprint();
                    if (blueprint == null) return;

                    bool wanted = false, aug = false;
                    try { wanted = blueprint.isWanted; } catch { }
                    try { aug = blueprint.isAug; } catch { }
                    // ⚠ 先判改造体：万一某个改造体同时带着 isWanted（伪装改造体从通缉犯变来的边缘情况），
                    //   也按设计稿不算结束 —— 只认「是改造体」就放行，别让 isWanted 抢在前面收尾。
                    if (aug)
                    {
                        // owner 定稿（按设计稿）：改造体不算结束，只写一行日志方便核查
                        DiagSwitch.Log(Plugin.LogTag + " 风云际会：射杀的是改造体（" + (blueprint.identifier ?? "?")
                                  + "），按设计稿不算结束 —— 只有通缉犯才会结束");
                    }
                    else if (wanted) SetDone("射击了通缉犯");
                    else DiagSwitch.Log(Plugin.LogTag + " 风云际会：射杀的不是通缉犯（" + (blueprint.identifier ?? "?") + "），不算结束");
                }
                catch { }
            }
        }
    }
}

