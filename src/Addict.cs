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
        /// 「本档已发过哪些成瘾」名单（逗号分隔，2026-11-28 owner 口径 A）。
        ///   旧判据是「身上现在有几个成瘾」，玩家**戒掉**成瘾后开门复核会把它当成「还没发过」重新补发
        ///   （玩家 Ephemeral：「蠕动18天戒掉了俩成瘾过一天又给我加了俩」）。
        ///   名单保证「发出去过的永远算已发」。
        ///   ⚠ 2026-11-28 新口径：瘾君子只在开局生效一次 —— 开门复核入口已移除（Plugin 只打 LogPointState 诊断），
        ///   单发派发 switch 里也没有 PerkAddict 的 case 了；本名单只服务开局那一次结算。
        /// </summary>
        private const string GrantedIdsKey = "dsp_addict_granted_ids";

        /// <summary>
        /// 开局那一刻算出的「欠几点」快照（0..3）。当前列表会随局中特质增减漂移
        /// （赛博精神病替换、雄星壮志、心灵重编程器），所以只认第一次结算的值。
        /// </summary>
        private const string MissingKey = "dsp_addict_missing";

        /// <summary>
        /// 「替换送点」补偿（owner 2026-11-28 / #43）：赛博精神病 cost=0 被 `Cyberpsychosis.BeforeRunStarts()`
        /// 换成随机 1 点负面（cost=-1）时，点数合计会从 6 掉到 5，瘾君子按 5 算就只发 2 个成瘾，
        /// 等于把「替换白送的 1 点」折算成少一个成瘾 —— owner 判定这不对。
        /// 所以替换方把「替换前 − 替换后」的点数差记在这里，瘾君子结算时加回去，按**替换前**的点数发。
        /// 单次消费（用完清零），非瘾君子的档也会在结算入口清掉，不会留到下一局。
        /// </summary>
        private const string CompKey = "dsp_addict_replace_comp";

        /// <summary>
        /// 瘾君子 ↔ 原版四种成瘾的双向互斥（owner 2026-11-28 口径 a：只挡选特质界面，局内发放照旧）。
        /// 原版 `StartingPerkList` 的四个成瘾定义没有指向我们的 incompatiblePerks，照 `SundayBlessing.EnsureVanillaExclusion`
        /// 的 precedent 在运行期补：`NewGamePerksUI` 的互斥检查是双向的（NewGamePerksUI.cs:217-221），单边写即可挡住。
        /// 只影响选牌 / 心灵重编程器界面，不影响 `ApplyAtNewGame` 里的直接 `perks.Add` 发放。
        /// </summary>
        private static readonly string[] VanillaAddictionIds =
        {
            "nicotine_addiction", "alcohol_addiction", "narcotic_addiction", "gambling_addiction",
        };

        internal static void EnsureVanillaExclusion()
        {
            try
            {
                if (StartingPerkList.Perks == null) StartingPerkList.InitStartingPerk();
                var perks = StartingPerkList.Perks;
                if (perks == null) return;
                foreach (var want in VanillaAddictionIds)
                {
                    for (int i = 0; i < perks.Count; i++)
                    {
                        var p = perks[i];
                        if (p == null || p.id != want) continue;
                        if (p.incompatiblePerks == null) p.incompatiblePerks = new List<string>();
                        if (!p.incompatiblePerks.Contains(StartingOptions.PerkAddict))
                        {
                            p.incompatiblePerks.Add(StartingOptions.PerkAddict);
                            DiagSwitch.Log(Plugin.LogTag + " 瘾君子：已在原版「" + want + "」上补互斥 " + StartingOptions.PerkAddict);
                        }
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：补原版成瘾互斥失败 " + e.Message);
            }
        }

        /// <summary>读取「本档已发过的成瘾 id 名单」（逗号分隔）。</summary>
        private static HashSet<string> ReadGrantedIds()
        {
            var set = new HashSet<string>();
            try
            {
                string raw = ModData.Get(GrantedIdsKey, "");
                if (string.IsNullOrEmpty(raw)) return set;
                foreach (var part in raw.Split(','))
                {
                    var id = part.Trim();
                    if (!string.IsNullOrEmpty(id) && !set.Contains(id)) set.Add(id);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：读已发名单失败 " + e.Message);
            }
            return set;
        }

        private static void WriteGrantedIds(HashSet<string> set)
        {
            try { ModData.Set(GrantedIdsKey, Join(set)); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：写已发名单失败 " + e.Message); }
        }

        /// <summary>把集合拼成稳定顺序的逗号串（只收池子里的 id）。</summary>
        private static string Join(HashSet<string> set)
        {
            var list = new List<string>();
            foreach (var pid in AddictionPool) if (set.Contains(pid)) list.Add(pid);
            return string.Join(",", list.ToArray());
        }

        /// <summary>替换类特质（赛博精神病等）改变点数合计时调用：delta = 替换前的点数合计 − 替换后。</summary>
        internal static void NoteReplacementCompensation(int delta, string reason)
        {
            if (delta == 0) return;
            try
            {
                int cur = ModData.GetInt(CompKey, 0);
                ModData.SetInt(CompKey, cur + delta);
                DiagSwitch.Log(Plugin.LogTag + " 瘾君子：记录替换送点补偿 " + (delta > 0 ? "+" : "") + delta
                          + "（" + reason + "，累计 " + (cur + delta) + "）——结算时按替换前的点数发成瘾");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：记录替换补偿失败 " + e.Message);
            }
        }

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
                DiagSwitch.Warn(Plugin.LogTag + " 瘾君子：注册表里找不到 " + id + "（本次跳过）");
                return null;
            }
            return CreateVanilla(id);
        }

        /// <summary>只在开局结算一次（owner 2026-11-28 口径）；局中拿到瘾君子不再发放。开门复核与单发派发入口都已移除。</summary>
        internal static void ApplyAtNewGame(string reason)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkAddict))
                {
                    // 不是瘾君子的档：把可能残留的「替换补偿」也清掉，别让它跨局串味
                    try { if (ModData.GetInt(CompKey, 0) != 0) ModData.SetInt(CompKey, 0); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 瘾君子：跳过（本档没选这个特质，reason=" + reason + "）");
                    return;
                }
                LogPointState(reason);

                var store = PlayerStore.Instance;
                if (store == null)
                {
                    return;
                }
                var perks = store.startingPerks;
                if (perks == null) return;

                // ① 先算「超预算几点」= total - 3（界面 `3 - UsedPoints()` 为剩余；剩余可为 -3）
                int total = 0, counted = 0;
                for (int i = 0; i < perks.Count; i++)
                {
                    var sp = perks[i];
                    if (sp == null) continue;
                    try { total += sp.cost; counted++; } catch { }
                }
                int missing = Math.Min(3, Math.Max(0, total - 3));

                // ★ #43（owner 2026-11-28）：把「替换类特质白送的点数」加回来，按**替换前**的点数结算。
                //   典型：赛博精神病 cost=0 → 换成 cost=-1 的随机负面，列表合计 6→5；
                //   不补这 1 点的话玩家界面看到「欠 3 点」却只拿到 2 个成瘾。
                int comp = 0;
                try { comp = ModData.GetInt(CompKey, 0); } catch { }
                if (comp != 0)
                {
                    int rawTotal = total;
                    total += comp;
                    missing = Math.Min(3, Math.Max(0, total - 3));
                    try { ModData.SetInt(CompKey, 0); } catch { }    // 单次消费
                    DiagSwitch.Log(Plugin.LogTag + " 瘾君子：按替换前点数结算 —— 列表合计 " + rawTotal
                              + " + 替换送点补偿 " + comp + " = " + total + "，欠 " + missing + "（" + reason + "）");
                }

                DiagSwitch.Log(Plugin.LogTag + " 瘾君子：结算前 total=" + total + " 欠=" + missing
                          + "（" + reason + "，" + counted + " 个特质）");

                // ② 幂等 = 「本档发过哪些成瘾」（名单），不是「身上现在有几个」
                var present = new HashSet<string>();
                for (int i = 0; i < perks.Count; i++)
                {
                    var sp = perks[i];
                    if (sp == null) continue;
                    string id = null;
                    try { id = sp.id; } catch { }
                    if (!string.IsNullOrEmpty(id)) present.Add(id);
                }

                var grantedIds = ReadGrantedIds();
                bool firstSettlement = grantedIds.Count == 0;
                if (firstSettlement)
                {
                    // 第一次结算：把玩家自己在开局界面选的成瘾也算进「已发」，免得重复补
                    foreach (var pid in AddictionPool) if (present.Contains(pid)) grantedIds.Add(pid);
                }

                // 欠点也只认第一次的快照（局中特质增减不让它漂移）
                int snapshot = -1;
                try { snapshot = ModData.GetInt(MissingKey, -1); } catch { snapshot = -1; }
                if (snapshot >= 0)
                {
                    if (snapshot != missing)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 瘾君子：欠点按开局快照 " + snapshot + "（当前列表算出来是 "
                                  + missing + "，忽略漂移）");
                    }
                    missing = snapshot;
                }
                else
                {
                    try { ModData.SetInt(MissingKey, missing); } catch { }
                }

                int have = grantedIds.Count;
                int need = Math.Max(0, missing - have);

                if (need <= 0)
                {
                    WriteGrantedIds(grantedIds);
                    DiagSwitch.Log(Plugin.LogTag + " 瘾君子：最终 total=" + total + " 欠=" + missing
                              + " → 发 0 个成瘾（已发过 " + have + " 个 [" + Join(grantedIds)
                              + "]，无需补；戒断掉的不会重发）");
                    return;
                }

                // ③ 洗牌后从「没发过、也不在身上」的池子里取 need 个。
                // ⚠ 2026-11-29 修复（owner 口径「瘾君子应该随机」，工坊评论 ct001993）：
                //   旧种子 `Fnv1a(runID + "|" + missing)` 在开局结算时 runID 还是空串
                //   （runID 只在 InitialSave 里赋值，PlayerStore.cs:861，而我们在 AddStartingItem
                //   阶段结算，早于 InitialSave），所以 seed 跨局固定 ⇒ 洗牌结果固定 ⇒ 成瘾组合/顺序固定。
                //   改用真随机：UnityEngine.Random（游戏内置 RNG，每局独立、不依赖 runID）。
                //   幂等不受影响：结果写进 startingPerks + GrantedIdsKey 名单，读档不会重摇。
                var pool = new List<string>();
                foreach (var pid in AddictionPool) if (!grantedIds.Contains(pid) && !present.Contains(pid)) pool.Add(pid);
                if (pool.Count == 0)
                {
                    WriteGrantedIds(grantedIds);
                    DiagSwitch.Log(Plugin.LogTag + " 瘾君子：最终 total=" + total + " 欠=" + missing
                              + " → 发 0 个成瘾（池子已空，剩下没发过的都被身上已有的占了）");
                    return;
                }
                for (int i = pool.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    var tmp = pool[i]; pool[i] = pool[j]; pool[j] = tmp;
                }

                int take = Math.Min(need, pool.Count);
                var granted = new List<string>();
                for (int i = 0; i < take; i++)
                {
                    string id = pool[i];
                    StartingPerk perk = null;
                    try { perk = Create(id); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：构造 " + id + " 失败 " + e.Message); }
                    if (perk == null) continue;
                    try { perks.Add(perk); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：加入 " + id + " 失败 " + e.Message); continue; }
                    granted.Add(id);
                    grantedIds.Add(id);       // 发出去的立刻记进「已发过」名单，永不再补
                    // 我们自己的成瘾（零食成瘾 / 吸血鬼）开局效果要补跑一次
                    if (id.StartsWith("dsp_", StringComparison.Ordinal))
                    {
                        try { StartingOptions.ApplySinglePerkStartEffect(id, "瘾君子发放"); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：" + id + " 开局效果失败 " + e.Message); }
                    }
                    // 2026-11-29 #68：补发该成瘾的开局物资。时序实锤：原版按 startingPerks 判发
                    //   (NewGameData.HandleInitialItem :384-399 的 scratcher/nudka/烟/红针、
                    //   StartingPerkContent :91 的 gambler coin) 早于 FireOnNewGameStarted(:401)，
                    //   而我们 Addict 发放成瘾在 FireOnNewGameStarted 末尾 ⇒ 原版没发这些物资。
                    //   只对本次 granted 跑（池筛已排掉玩家自选的 present，不会双发）。
                    GrantStartingItemFor(id);
                }

                // ④ 原版的开局戒断初始化（幂等：把 daysSince* 设 3，HealthData.cs:233-248）
                try { store.healthData?.InitStartingAddictionWithdrawal(); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 瘾君子：最终 total=" + total + " 欠=" + missing
                          + " → 发 " + granted.Count + " 个成瘾（" + (granted.Count > 0 ? string.Join(",", granted.ToArray()) : "无")
                          + "；已发过 " + have + " 个 [" + Join(grantedIds) + "]" + (firstSettlement ? "，本次为首次结算" : "")
                          + "）");
                WriteGrantedIds(grantedIds);
                ModData.SetBool(DoneKey, true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 瘾君子：结算失败 " + e.GetType().Name + "：" + e.Message);
            }
        }

        /// <summary>
        /// #68：给瘾君子本次新抽中的原版成瘾补发对应开局物资（照原版 NewGameData.HandleInitialItem :384-399
        /// 与 StartingPerkContent.HandleNewGamePerk :91 的判定逐条抄）。每条 try-catch 包住，互不影响。
        /// </summary>
        private static void GrantStartingItemFor(string addictionId)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.invElement : null;
                if (inv == null) return;
                switch (addictionId)
                {
                    case "nicotine_addiction":
                        try { GraphUtils.EmporiumTryAdd(inv, PreBuiltItemHelper.CounterfeitCigarette()); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：补发烟失败 " + e.Message); }
                        DiagSwitch.Log(Plugin.LogTag + " 瘾君子：补发开局物资 CounterfeitCigarette（原版按特质判定早于我们的发放）");
                        break;
                    case "narcotic_addiction":
                        try { GraphUtils.EmporiumTryAdd(inv, DirectoryMaster.Item("pink_injector")); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：补发红针失败 " + e.Message); }
                        DiagSwitch.Log(Plugin.LogTag + " 瘾君子：补发开局物资 pink_injector（原版按特质判定早于我们的发放）");
                        break;
                    case "alcohol_addiction":
                        try { GraphUtils.EmporiumTryAdd(inv, DirectoryMaster.Item("nudka")); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：补发努特加失败 " + e.Message); }
                        DiagSwitch.Log(Plugin.LogTag + " 瘾君子：补发开局物资 nudka（原版按特质判定早于我们的发放）");
                        break;
                    case "gambling_addiction":
                        try { GraphUtils.EmporiumTryAdd(inv, DirectoryMaster.Item("scratcher")); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：补发刮刮卡失败 " + e.Message); }
                        try { LotteryHelper.GiveStartingGamblersCoin(); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子：补发彩票币失败 " + e.Message); }
                        DiagSwitch.Log(Plugin.LogTag + " 瘾君子：补发开局物资 scratcher + gamblers_coin（原版按特质判定早于我们的发放）");
                        break;
                }
            }
            catch { }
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
                DiagSwitch.Log("瘾君子诊断（" + where + "）：点数合计 " + total
                          + "（" + (perks != null ? perks.Count : 0) + " 个特质：" + sb + "）"
                          + "，替换送点补偿=" + ModData.GetInt(CompKey, 0)
                          + "，已结算标记=" + ModData.GetBool(DoneKey, false));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 瘾君子诊断失败 " + e.Message); }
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

        // ============================ 「负点数开局」= 超预算开局放行（审计 2026-11-27 定性）============================
        // 口径纠正：owner 的「特质点数不低于 -3」= **剩余点数 >= -3**。界面显示的是
        // `NewGamePerksUI.RefreshCounters()`（:431-439）里的 `num2 = 3 - UsedPoints()`（剩余点数），
        // `num2 < 0`（剩余为负）就是「负点数」= **已花超过 3 点预算**。
        // 而原版 `CanStart()` 就是拿 `UsedPoints() <= 3` 判的（NewGamePerksUI.cs:250-257、
        // PerkUIController.cs:208-215 的 `currentPerkPoint <= maxPerkPoint`）⇒ **超预算一律 false**，
        // 这就是「瘾君子也不能负点数开局」的真正闸口。
        // 修法：两套选牌界面都挂 Postfix —— 只有「已选含 dsp_addict」且 `used <= 6`（= 剩余 -3）且
        // 槽位没超时才把结果抬成 true；其它情况一律不碰原结果（`used > 6` 仍然 false，不能无限超）。
        private const int AddictMaxUsedPoints = 6;      // 3（预算）+ 3（允许欠 3 点）
        private static string _lastCanStartNote;

        private static bool AddictPickedInMenu()
        {
            try
            {
                var list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null;
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var sp = list[i];
                    if (sp != null && sp.id == "dsp_addict") return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 自己累加一遍（`UsedPoints()` / `MaxPerkCount()` / `SelectedPerks` 都是 private static，
        /// 但 `SelectedPerks` 本身等于 `NewGameData.Instance.startingPerks`，公开可达 ⇒ 不用反射）。
        /// used = Σcost（已花点数）；slotsCap = 4 + ΣmaxSlot；count = 选中数量。
        /// </summary>
        private static void AddictMenuStats(out int used, out int count, out int slotsCap)
        {
            used = 0; count = 0; slotsCap = 4;
            try
            {
                var list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null;
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    var sp = list[i];
                    if (sp == null) continue;
                    count++;
                    try { used += sp.cost; } catch { }
                    try { slotsCap += sp.maxSlot; } catch { }
                }
            }
            catch { }
        }

        private static void LogCanStartDecision(string which, bool raised, int used, int count, int slotsCap)
        {
            try
            {
                string line = which + " used " + used + " count " + count + "/" + slotsCap
                              + " 剩余 " + (3 - used) + " → " + (raised ? "放开" : "不放开");
                if (line == _lastCanStartNote) return;
                _lastCanStartNote = line;
                DiagSwitch.Log(Plugin.LogTag + " 瘾君子：CanStart " + line);
            }
            catch { }
        }

        /// <summary>新选牌页（`NewGamePerksUI.CanStart`，private static ⇒ 字符串名挂）。</summary>
        [HarmonyLib.HarmonyPatch(typeof(NewGamePerksUI), "CanStart")]
        internal static class AddictNewPerksCanStartPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (!AddictPickedInMenu()) return;              // 没选瘾君子 → 原结果
                    int used, count, cap;
                    AddictMenuStats(out used, out count, out cap);
                    bool can = used <= AddictMaxUsedPoints && count <= cap;
                    if (can) __result = true;                        // 只抬成 true，不主动压 false
                    LogCanStartDecision("新选牌页", can, used, count, cap);
                }
                catch { }
            }
        }

        // ============================ 复发兜底（2026-12-19，玩家 Flux Wildly）============================
        // 现象：描述写「不低于 -3 可开始」，按钮仍是灰的。
        // 静态核实（0.46D 的 Assembly-CSharp.dll，Cecil 读 IL）：
        //   · `NewGamePerksUI.CanStart` 只有 31 字节 IL，全程序集只有两个调用点：
        //       `Rebuild` IL_530（`continueButton.interactable = CanStart()`）与
        //       `OnContinueClicked` IL_0（`if (CanStart() && ...)`）。
        //   · 这两个调用点都是 JIT 内联的典型候选：一旦 Mono 把 CanStart 内联进去，上面挂在
        //       CanStart 上的 Postfix 就不会跑，按钮/点击判定仍用内联副本（used<=3）⇒ 剩余 -1..-3 一律灰。
        //     这是静态能查到的**唯一**剩余闸口（不含瘾君子时也一样能解释：原版本来就 used<=3）；
        //     但本机 CUA 不可用、没能实机复现，是否真被内联还需要下一位玩家的诊断日志确认。
        //   · `PerkUIController.CanStart` 是老选牌页；0.46D 的主流程走 NewGamePerksUI，不碰它。
        // 修法（不碰原版、不改口径）：把同一判定挂到**不会被内联的大方法**上——
        //   `Rebuild` Postfix：CanStart 若没被内联，interactable 已被抬成 true（这里不重复动）；
        //                     若被内联（interactable 仍是 false），按同一口径补抬 true 并刷新按钮外观。
        //   `OnContinueClicked` Prefix：允许时替原版走完续行（startingGame=true → HideTooltip →
        //       Close → MainMenuUIController.OnPerksContinue），避免原方法拿内联的 CanStart=false 直接 return。
        // 判定口径不变：已选含 dsp_addict，used = Σcost <= 6（剩余 >= -3），count <= 4 + ΣmaxSlot。
        // 诊断：Rebuild Postfix 也会打「CanStart … used/count/剩余 → 放开/不放开」；若「不放开」但
        //   used<=6，就是槽位 count 超了（原版槽位上限，不属于瘾君子描述）。
        [HarmonyLib.HarmonyPatch(typeof(NewGamePerksUI), "Rebuild")]
        internal static class AddictNewPerksRebuildPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!AddictPickedInMenu()) return;
                    int used, count, cap;
                    AddictMenuStats(out used, out count, out cap);
                    bool can = used <= AddictMaxUsedPoints && count <= cap;
                    if (!can)
                    {
                        LogCanStartDecision("新选牌页", false, used, count, cap);
                        return;
                    }
                    var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                    var button = frame != null ? frame.continueButton : null;
                    if (button == null || button.interactable) return;   // CanStart 的 Postfix 跑到了就不用补
                    button.interactable = true;
                    bool hovered = false;
                    try { hovered = ModReflect.GetStatic<bool>(typeof(NewGamePerksUI), "continueHovered"); } catch { }
                    NewGameUIElements.RefreshContinueLook(frame, hovered);
                    LogCanStartDecision("新选牌页", true, used, count, cap);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 瘾君子：重建时放开开始按钮失败 " + e.Message);
                }
            }
        }

        [HarmonyLib.HarmonyPatch(typeof(NewGamePerksUI), "OnContinueClicked")]
        internal static class AddictNewPerksContinuePatch
        {
            private static bool Prefix()
            {
                try
                {
                    if (!AddictPickedInMenu()) return true;
                    int used, count, cap;
                    AddictMenuStats(out used, out count, out cap);
                    if (used > AddictMaxUsedPoints || count > cap) return true;   // 原版本来也就 false
                    if (MainMenuUIController.Instance == null) return true;
                    ModReflect.SetStatic(typeof(NewGamePerksUI), "startingGame", true);
                    ModReflect.CallStatic(typeof(NewGamePerksUI), "HideTooltip");
                    ModReflect.CallStatic(typeof(NewGamePerksUI), "Close");
                    MainMenuUIController.Instance.OnPerksContinue();
                    LogCanStartDecision("继续键", true, used, count, cap);
                    return false;   // 已替原版走完，不让内联的 CanStart=false 把点击吃掉
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 瘾君子：继续键放开失败 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>老选牌页（`PerkUIController.CanStart`，public 实例方法）。</summary>
        [HarmonyLib.HarmonyPatch(typeof(PerkUIController), nameof(PerkUIController.CanStart))]
        internal static class AddictOldPerksCanStartPatch
        {
            private static void Postfix(ref bool __result)
            {
                try
                {
                    if (!AddictPickedInMenu()) return;
                    int used, count, cap;
                    AddictMenuStats(out used, out count, out cap);
                    bool can = used <= AddictMaxUsedPoints && count <= cap;
                    if (can) __result = true;
                    LogCanStartDecision("旧选牌页", can, used, count, cap);
                }
                catch { }
            }
        }

        // 2026-11-29 冗余清查：Fnv1a/XorShift 已随"真随机"改造删除（洗牌改用 UnityEngine.Random，
        // 不再依赖 runID 种子——开局结算时 runID 还是空串，旧种子跨局固定导致顺序不随机）。
    }
}
