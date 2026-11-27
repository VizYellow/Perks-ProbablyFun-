using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 瘾君子（`dsp_addict`，0 点，owner 2026-11-26 规格）：
    /// 「只要特质点数不低于 -3，你就可以开始游戏。每缺失一个特质点数，随机获得一个成瘾特质。」
    ///
    /// 口径落地（owner 只给了描述，细节按最合理默认实现，写在下面备改）：
    ///   · 点数下限：原版 `PerkUIController.CanStart()`（PerkUIController.cs:203-210）只判
    ///     `currentPerkPoint &lt;= maxPerkPoint`（3），**本来就不拦负点数**，所以「不低于 -3 也能开局」
    ///     不需要补补丁；本类也不去改这个上限，免得和其它特质（「付费深造」等改 maxPerkPoint 的）打架。
    ///     这里只负责「欠了就补成瘾」。
    ///   · 「缺失一个特质点数」= 开局点数合计为负，负几就欠几点（-1 → 1 个、-3 → 3 个），
    ///     上限 3（clamp），因为原版预算是 3 点。
    ///   · 成瘾池 = **原版四个 + 本 mod 的成瘾（零食成瘾 / 吸血鬼）**（`StartingPerkList.NicotineAddiction/AlcoholAddiction/
    ///     NarcoticAddiction/GamblingAddiction`，见 StartingPerkList.cs:506/517/528/714）。
    ///     owner 2026-11-26 追加：本 mod 的成瘾也要能抽到（含吸血鬼 `dsp_vampire`）；`dsp_addict` 自己不进池，
    ///     避免「自己给自己发」的循环；
    ///     但玩家自己选的零食成瘾与这里抽到的不去重（原版本来就允许同时多种成瘾，
    ///     `HealthData` 每种单独算戒断，见 HealthData.cs:172-215）。
    ///   · 同一档开局**只发一次**：结果直接写进 `PlayerStore.startingPerks`（随档走），
    ///     再用 ModData 标记 `dsp_addict_done` 兜底，读档/重进都不会重摇。
    ///     RNG 用「runID + 缺失点数」派生的固定种子，理论上重算也得到同一组（双保险）。
    /// </summary>
    internal static class Addict
    {
        private const string DoneKey = "dsp_addict_done";

        /// <summary>
        /// 成瘾池（顺序固定，保证同种子结果稳定）：
        ///   · 原版四个：nicotine / alcohol / narcotic / gambling（StartingPerkList.cs:506/517/528/714）；
        ///   · 本 mod 的成瘾：零食成瘾 `dsp_snack_addiction`、吸血鬼 `dsp_vampire`
        ///     （owner 2026-11-26 追加：「瘾君子也要可以随机出我们的成瘾特质（包括吸血鬼）」）。
        ///   · **不含 `dsp_addict` 自己**（它不是成瘾，混进来会造成自我循环）。
        /// </summary>
        private static readonly string[] AddictionPool =
        {
            "nicotine_addiction",
            "alcohol_addiction",
            "narcotic_addiction",
            "gambling_addiction",
            "dsp_snack_addiction",
            "dsp_vampire",
        };

        /// <summary>本 mod 的成瘾走 PerkDefs.Find（拿到的是注册表里的真定义），发完还要补跑它的开局效果。</summary>
        private static StartingPerk CreateVanilla(string id)
        {
            switch (id)
            {
                case "nicotine_addiction": return StartingPerkList.NicotineAddiction();
                case "alcohol_addiction": return StartingPerkList.AlcoholAddiction();
                case "narcotic_addiction": return StartingPerkList.NarcoticAddiction();
                case "gambling_addiction": return StartingPerkList.GamblingAddiction();
                default: return null;
            }
        }

        private static StartingPerk Create(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            // 我们自己的成瘾：直接取注册表里的定义（硬造会拿到 0 点/绿框的假定义，见 PerkDefs 注释）
            if (id.StartsWith("dsp_", StringComparison.Ordinal))
            {
                var def = PerkDefs.Find(id);
                if (def != null) return def;
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：注册表里找不到 " + id + "（本次跳过）");
                return null;
            }
            return CreateVanilla(id);
        }

        /// <summary>开局（或局中经「雄星壮志 / 心灵重编程器」拿到）时结算一次。</summary>
        internal static void ApplyAtNewGame(string reason)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkAddict))
                {
                    Debug.Log(Plugin.LogTag + " 瘾君子：跳过（本档没选这个特质，reason=" + reason + "）");
                    return;
                }
                Debug.Log(Plugin.LogTag + " 瘾君子：进入结算（reason=" + reason + "）");
                LogPointState(reason);
                if (ModData.GetBool(DoneKey, false))
                {
                    Debug.Log(Plugin.LogTag + " 瘾君子：本档已经结算过成瘾（" + reason + "），跳过");
                    return;
                }

                var store = PlayerStore.Instance;
                if (store == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 瘾君子：跳过（PlayerStore 还没就绪，reason=" + reason + "）");
                    return;
                }

                // ① 算开局点数合计（花掉的为正、送点的为负；本特质 0 点不影响）
                int total = 0, counted = 0;
                var perks = store.startingPerks;
                if (perks != null)
                {
                    for (int i = 0; i < perks.Count; i++)
                    {
                        var sp = perks[i];
                        if (sp == null) continue;
                        try { total += sp.cost; counted++; } catch { }
                    }
                }

                int missing = Math.Min(3, Math.Max(0, -total));
                Debug.Log(Plugin.LogTag + " 瘾君子：" + reason + " 点数合计 " + total
                          + "（" + counted + " 个特质）→ 亏欠 " + missing + " 点");

                if (missing <= 0)
                {
                    Debug.Log(Plugin.LogTag + " 瘾君子：跳过（点数合计 " + total + " ≥ 0，没有欠点，reason=" + reason + "）");
                    ModData.SetBool(DoneKey, true);
                    return;
                }

                // ② 已在场上的成瘾先收集起来（原版允许多种并存，这里只用来避免同一种重复塞两遍）
                var have = new HashSet<string>();
                if (perks != null)
                {
                    for (int i = 0; i < perks.Count; i++)
                    {
                        var sp = perks[i];
                        if (sp == null) continue;
                        string id = null;
                        try { id = sp.id; } catch { }
                        if (!string.IsNullOrEmpty(id)) have.Add(id);
                    }
                }

                // ③ 固定种子洗牌（runID + 缺失点数）⇒ 同一档重算也得到同一组
                var pool = new List<string>();
                foreach (var id in AddictionPool)
                {
                    if (!have.Contains(id)) pool.Add(id);
                }
                if (pool.Count == 0)
                {
                    Debug.Log(Plugin.LogTag + " 瘾君子：跳过（成瘾池里可选为 0，同名成瘾已在身上，reason=" + reason + "）");
                    ModData.SetBool(DoneKey, true);
                    return;
                }

                int seed = Fnv1a((store.runID ?? "") + "|" + missing);
                if (seed == 0) seed = 12345;
                for (int i = pool.Count - 1; i > 0; i--)
                {
                    seed = XorShift(seed);
                    int j = (int)((uint)seed % (uint)(i + 1));
                    var tmp = pool[i]; pool[i] = pool[j]; pool[j] = tmp;
                }

                int take = Math.Min(missing, pool.Count);
                for (int i = 0; i < take; i++)
                {
                    string id = pool[i];
                    StartingPerk perk = null;
                    try { perk = Create(id); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：构造 " + id + " 失败 " + e.Message); }
                    if (perk == null) continue;
                    try { store.startingPerks.Add(perk); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：加入 " + id + " 失败 " + e.Message); continue; }
                    Debug.Log(Plugin.LogTag + " 瘾君子：亏欠第 " + (i + 1) + " 点 → 随机成瘾 " + id);
                    // 我们自己的成瘾（零食成瘾 / 吸血鬼）开局效果要补跑一次：
                    // 零食成瘾 → SnackAddiction.SetupAtStart，吸血鬼 → Vampire.GrantAtStart（发血袋）
                    if (id.StartsWith("dsp_", StringComparison.Ordinal))
                    {
                        try { StartingOptions.ApplySinglePerkStartEffect(id, "瘾君子发放"); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：" + id + " 开局效果失败 " + e.Message); }
                    }
                }

                // ④ 走一遍原版的开局戒断初始化（幂等：只是把 daysSince* 有瘾的设成 3，
                //    见 HealthData.cs:233-248），让刚发的成瘾立刻进入正确状态
                try { store.healthData?.InitStartingAddictionWithdrawal(); } catch { }

                if (take < missing)
                {
                    Debug.LogWarning(Plugin.LogTag + " 瘾君子：亏欠 " + missing + " 点，但成瘾池只剩 " + take + " 个可选"
                                     + "（原版四种已占了 " + (missing - take) + " 个）");
                }
                ModData.SetBool(DoneKey, true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：结算失败 " + e.GetType().Name + "：" + e.Message);
            }
        }

        /// <summary>
        /// 诊断（owner 2026-11-27 报「瘾君子没生效、负点数开不了局」）：
        /// 反编译里**没有**任何点数下限闸（`PerkUIController.CanStart()` 与 `NewGamePerksUI/SlotView.CanStart()`
        /// 都只判 `UsedPoints() <= 3`，`SelectPerk/OnSlotClicked` 也不做预算拦截），
        /// 所以先打一行「开局真实的点数合计」把所有特质逐个列出来，下一次玩家反馈就能一眼定性：
        /// 到底是「合计没到负数」（选牌阶段就没负成）、还是「合计为负但瘾君子没发成瘾」（发货时机/判定）。
        /// 只在带瘾君子时打，避免刷别人日志。
        /// </summary>
        internal static void LogPointState(string where)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkAddict)) return;
                var store = PlayerStore.Instance;
                if (store == null) return;
                int total = 0;
                var sb = new System.Text.StringBuilder();
                var perks = store.startingPerks;
                if (perks != null)
                {
                    for (int i = 0; i < perks.Count; i++)
                    {
                        var sp = perks[i];
                        if (sp == null) continue;
                        int c = 0;
                        string id = "?";
                        try { c = sp.cost; id = sp.id; } catch { }
                        total += c;
                        if (sb.Length > 0) sb.Append(", ");
                        sb.Append(id).Append('=').Append(c);
                    }
                }
                Debug.Log(Plugin.LogTag + " 瘾君子诊断（" + where + "）：点数合计 " + total
                          + "（" + (perks != null ? perks.Count : 0) + " 个特质：" + sb + "）"
                          + "，已结算标记=" + ModData.GetBool(DoneKey, false));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子诊断失败 " + e.Message); }
        }

        // ============================ 选牌界面诊断（owner 2026-11-27 P0）============================
        // 反编译里两个 `CanStart()` 只判 `UsedPoints() <= 3`、无下限；为了定死「到底卡在哪一步」，
        // 在**两份实现**上都挂 Postfix（游戏里用哪份取决于版本：`PerkUIController` = 老选牌页，
        // `NewGamePerksUI` / `SlotView` = 新选牌页，后两者是 private static ⇒ 用字符串名挂）。
        // 只在「当前已选里有 dsp_addict」时打，且同样的值只打一次，不刷屏。

        private static string _lastPointLine;

        /// <summary>当前已选特质里有没有 dsp_addict（选牌阶段的列表在 NewGameData / PerkUIController 里各有一份）。</summary>
        private static bool AddictPicked()
        {
            try
            {
                var list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var sp = list[i];
                        if (sp != null && sp.id == "dsp_addict") return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void LogCanStart(string which, int count, int maxCount, int point, int maxPoint, bool result)
        {
            try
            {
                if (!AddictPicked()) return;
                string line = which + "：count " + count + "/" + maxCount + " point " + point + "/" + maxPoint
                              + " 结果 " + result;
                if (line == _lastPointLine) return;          // 同值不重复打
                _lastPointLine = line;
                Debug.Log(Plugin.LogTag + " 瘾君子诊断：" + line);
            }
            catch { }
        }

        [HarmonyLib.HarmonyPatch(typeof(PerkUIController), nameof(PerkUIController.CanStart))]
        internal static class CanStartDiagPatch
        {
            private static void Postfix(PerkUIController __instance, bool __result)
            {
                try
                {
                    // 老选牌页的字段都是 private：拿不到 count/point，就只打结果 + 可用反射读到的保险值
                    int count = -1, point = -1, maxCount = -1, maxPoint = -1;
                    try
                    {
                        var t = typeof(PerkUIController);
                        var fCount = t.GetField("currentPerkCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var fPoint = t.GetField("currentPerkPoint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var fMaxCount = t.GetField("maxPerkCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var fMaxPoint = t.GetField("maxPerkPoint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        if (fCount != null) count = (int)fCount.GetValue(__instance);
                        if (fPoint != null) point = (int)fPoint.GetValue(__instance);
                        if (fMaxCount != null) maxCount = (int)fMaxCount.GetValue(__instance);
                        if (fMaxPoint != null) maxPoint = (int)fMaxPoint.GetValue(__instance);
                    }
                    catch { }
                    LogCanStart("旧选牌页 CanStart", count, maxCount, point, maxPoint, __result);
                }
                catch { }
            }
        }

        [HarmonyLib.HarmonyPatch(typeof(NewGamePerksUI), "CanStart")]
        internal static class NewPerksCanStartDiagPatch
        {
            private static void Postfix(bool __result)
            {
                try
                {
                    int count = -1, point = -1, maxCount = -1, maxPoint = -1;
                    try
                    {
                        var t = typeof(NewGamePerksUI);
                        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                        var mPoints = t.GetMethod("UsedPoints", F);
                        var mMax = t.GetMethod("MaxPerkCount", F);
                        if (mPoints != null) point = (int)mPoints.Invoke(null, null);
                        if (mMax != null) maxCount = (int)mMax.Invoke(null, null);
                        // `SelectedPerks` 是个属性（=> NewGameData.Instance.startingPerks），不是字段 ⇒ 直接读那份列表
                        var sel = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null;
                        if (sel != null) count = sel.Count;
                        maxPoint = NewGamePerksUI.MAX_PERK_POINT;
                    }
                    catch { }
                    LogCanStart("新选牌页 CanStart", count, maxCount, point, maxPoint, __result);
                }
                catch { }
            }
        }

        /// <summary>开局一进存档就把点数状态写进日志（见 LogPointState 的说明）。</summary>
        [HarmonyLib.HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class PointStateDiagPatch
        {
            private static void Postfix()
            {
                LogPointState("开局");
            }
        }

        private static int Fnv1a(string s)
        {
            unchecked
            {
                uint h = 2166136261u;
                if (!string.IsNullOrEmpty(s))
                {
                    for (int i = 0; i < s.Length; i++)
                    {
                        h ^= s[i];
                        h *= 16777619u;
                    }
                }
                return (int)(h & 0x7FFFFFFF);
            }
        }

        private static int XorShift(int x)
        {
            unchecked
            {
                uint v = (uint)x;
                v ^= v << 13;
                v ^= v >> 17;
                v ^= v << 5;
                return (int)(v & 0x7FFFFFFF);
            }
        }
    }
}
