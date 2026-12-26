using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 双向选择（-1，绿）：每天 2 次，顾客未交易就离开时，队列会新增一名顾客。
    ///
    /// 原版口径（反编译核实）：
    ///   · 「顾客离店」的唯一入口是 `PlayerStore.DismissCurrentClient(bool,bool,bool)`
    ///     （PlayerStore.cs:1627），`currentClientInstance` 在 :1640 才置空 → 前缀里还能拿到顾客；
    ///   · 有没有成交看 `StoreClient.isBusinessComplete`（StoreClient.cs:114，由 CompleteBusiness() 置位）；
    ///   · 往队列里塞人：`StoreClientManager.PickClient()`（:201）造一个普通顾客，
    ///     `AddClient(StoreClient)`（:443）入队 —— 原版 `HandleNormalClient`（:1380-1387）就是这么刷日常顾客的。
    /// </summary>
    internal static class MutualChoice
    {
        private const string DayKey = "dsp_mutual_choice_day";
        private const string CountKey = "dsp_mutual_choice_count";
        /// <summary>今天真正成交过的顾客 id（"day:id,id"）。玩家反馈：双向选择不管有没有成交都在触发，
        /// 所以「是否成交」改成由 `StoreClient.CompleteBusiness` 直接记录，不再只信当前实例上的字段。</summary>
        // 2026-11-29 冗余清查：旧版 TradedKey 常量 + TradedIdsToday() 已删（判定早改走 _tradedInstances，
        // 旧存档里 dsp_mutual_choice_traded 残值留档不清）。
        /// <summary>
        /// 今天**真正成交过的顾客实例**（`StoreClientInstance` 引用比较，换日清空）—— 判定只认这个。
        ///
        /// ⚠ 2026-11-28（妄聞羽「双向选择不是每次都补」）根因：
        ///   以前用的是 `StoreClient.isBusinessComplete`（**蓝图**上的字段）+ 一个「2 秒内同 identifier」兜底。
        ///   但蓝图是**按 identifier 复用/缓存**的：同一类顾客第一次成交后 `isBusinessComplete` 一直是 true，
        ///   后面同类顾客空手离开也全被判成「成交过」→ 不补人；
        ///   而 2 秒兜底又会把**刚成交的另一个人**算到当前顾客头上 → 同样漏补。
        ///   现在改成按**本次顾客实例**记（`PlayerStore.currentClientInstance`），蓝图复用/同名都不影响判定。
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<StoreClientInstance> _tradedInstances =
            new System.Collections.Generic.HashSet<StoreClientInstance>();
        /// <summary>owner 新稿：每天 2 次。</summary>
        private const int PerDay = 2;

        /// <summary>
        /// 我们补进队列的人，以及它们属于哪一天。
        ///
        /// 玩家（owner）反馈：「每天开始时就+2」「即使没跳过，今天的整个队伍也长了」——
        /// 换日阶段（`StoreState.MORNING`）游戏自己会打发掉昨天的残留顾客，
        /// 我们的 Prefix 照样补人 → 补进来的顾客跨天留在 `clientStack` 里，
        /// 于是每天一开门队伍就凭空多出 1~2 个，再叠上原版 `HandleNormalClient` 当天的正常配额。
        /// 两道修：
        ///   ① 只在 `StoreState.OPEN`（真正营业中）才补人；
        ///   ② 换日时把我们上一天补的人从队列里摘掉（万一还是漏了）。
        /// </summary>
        private static int _addedDay = -1;
        private static readonly System.Collections.Generic.List<StoreClient> _added =
            new System.Collections.Generic.List<StoreClient>();

        /// <summary>
        /// 换存档/读档复位（2026-12-14 深审 P2）：`_tradedInstances`（HashSet&lt;StoreClientInstance&gt;）与
        /// `_added`（List&lt;StoreClient&gt;）都是**进程级静态集合**，跨存档/读档不清理 ——
        /// 旧存档的实例引用在新档里既可能误命中（Unity 实例复用）也可能漏命中；`_added` 里
        /// 持有的旧蓝图在新 clientStack 上 Remove 永远 false（死路径）。挂进 Plugin 的读档入口。
        /// </summary>
        internal static void ResetSession()
        {
            try { _tradedInstances.Clear(); } catch { }
            try { _added.Clear(); } catch { }
            _addedDay = -1;
        }

        private static void PrunePreviousDay(int today, StoreClientManager mgr)
        {
            if (today == _addedDay) return;
            _addedDay = today;
            try { if (_tradedInstances.Count > 0) { _tradedInstances.Clear(); } } catch { }
            if (_added.Count == 0) return;
            try
            {
                int n = 0;
                if (mgr != null && mgr.clientStack != null)
                {
                    foreach (var c in _added)
                    {
                        if (c != null && mgr.clientStack.Remove(c)) n++;
                    }
                }
                if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 双向选择：换日，清掉昨天补进来还没被叫到的 " + n + " 名顾客");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 双向选择：换日清理失败 " + e.Message);
            }
            _added.Clear();
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMutualChoice);

        /// <summary>
        /// 2026-12-26 玩家 Repulse：报亭右键「出售」报纸不走 `PerformOnSoldCheck` / `CompleteBusiness` /
        /// `OnItemBought`，这里补记「当前这位顾客实例已成交」——否则卖完报纸再叫她走会被当成
        /// 「没成交」而白送一名顾客。
        /// </summary>
        internal static void NoteSale()
        {
            if (!Active) return;
            try
            {
                var inst = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                if (inst != null && _tradedInstances.Add(inst))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 双向选择：报亭卖报记一笔成交（按顾客实例；今天已记 "
                              + _tradedInstances.Count + " 位）");
                }
            }
            catch { }
        }

        /// <summary>
        /// 按 owner 2026-12-13 的口径补一名客人：
        /// 「在生成这位新客人时，让他购买的类型范围：**从兴趣不包含这些物品类型的客人类型作为可能的客人池子**」。
        ///
        /// 也就是**先收窄池子再抽**，不是先抽一个再改它的字段：
        ///   ① 取原版这一档的实际候选池（`StoreClientList.GetRandomClientPool(faction)` +
        ///      `StoreClientManager.GetAttractivenessTier()`，与 `PickRandomClient` 同一口径）；
        ///   ② 逐条 `entries[i].create()` 造出客人，只看两件事：`IsClientValid` 过不过、
        ///      `clientBuyingTagList` 是否与走掉那位重叠；**重叠的直接从池子里剔除**；
        ///   ③ 在剩下的合规条目里按原版同一套权重（`tierWeights[tier]` + `RNG.GetOdd`）抽一个；
        ///   ④ 记进原版的冷却账（`TrackClient`），与 `PickClient()` 的行为一致。
        /// 池子里一条都不合规时不补人（这才是「池子里没有这类客人」的真实结果），并记一行日志。
        /// </summary>
        private static StoreClient PickFiltered(StoreClientManager mgr,
                                                System.Collections.Generic.List<string> departing,
                                                out string howOut)
        {
            howOut = "";
            if (mgr == null) return null;
            try
            {
                int tier = StoreClientManager.GetAttractivenessTier();
                string faction = null;
                try { faction = mgr.ComputeClientType(); } catch { faction = null; }

                // 与 `PickClient()` 完全同构：先按「今天该出的派系池」筛，筛不出合规的再退回通用池。
                var chosen = TryPickFromPool(mgr, faction ?? "", tier, departing, out string how1);
                if (chosen != null)
                {
                    howOut = how1;
                    return chosen;
                }
                if (!string.IsNullOrEmpty(faction))
                {
                    var alt = TryPickFromPool(mgr, "", tier, departing, out string how2);
                    if (alt != null)
                    {
                        howOut = how2 + "（派系池无合规 → 退回通用池）";
                        return alt;
                    }
                    howOut = how1 + "；" + how2;
                    return null;
                }
                howOut = how1;
                return null;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 双向选择：按池子筛客人失败 " + e.Message);
                return null;
            }
        }

        /// <summary>在指定派系池里筛出「兴趣不含走掉那位类型」的客人再抽一个；抽不到返回 null。</summary>
        private static StoreClient TryPickFromPool(StoreClientManager mgr, string faction, int tier,
                                                   System.Collections.Generic.List<string> departing,
                                                   out string howOut)
        {
            howOut = "池子里没有合规客人";
            try
            {
                var cands = new System.Collections.Generic.List<RandomClientPool.Entry>();
                var pool = StoreClientList.GetRandomClientPool(faction ?? "");
                if (pool != null && pool.entries != null)
                {
                    for (int i = 0; i < pool.entries.Count; i++)
                    {
                        var e = pool.entries[i];
                        if (e == null || e.create == null || e.tierWeights == null) continue;
                        if (tier < 0 || tier >= e.tierWeights.Length) continue;
                        if (e.tierWeights[tier] <= 0) continue;               // 这一档权重为 0 = 不出现
                        cands.Add(e);
                    }
                }

                var okClients = new System.Collections.Generic.List<StoreClient>();
                var okWeights = new System.Collections.Generic.List<int>();
                int overlapped = 0, invalid = 0;
                for (int i = 0; i < cands.Count; i++)
                {
                    var e = cands[i];
                    StoreClient probe = null;
                    try { probe = e.create(); } catch { probe = null; }
                    if (probe == null) { invalid++; continue; }
                    bool valid = false;
                    try { valid = StoreClientManager.IsClientValid(probe); } catch { valid = false; }
                    if (!valid) { invalid++; continue; }
                    if (OverlapsDeparting(probe, departing)) { overlapped++; continue; }
                    okClients.Add(probe);
                    okWeights.Add(e.tierWeights[tier]);
                }

                if (okClients.Count == 0)
                {
                    howOut = "池子 " + cands.Count + " 类里 0 类合规（重叠 " + overlapped + " / 无效 " + invalid + "）";
                    return null;
                }

                int idx = (okClients.Count == 1) ? 0 : RNG.GetOdd(okWeights);
                if (idx < 0 || idx >= okClients.Count) idx = 0;
                var chosen = okClients[idx];
                try { mgr.TrackClient(chosen); } catch { }
                howOut = "池子 " + cands.Count + " 类 → 剔除重叠 " + overlapped + " / 无效 " + invalid
                         + " → 合规 " + okClients.Count + " 类中抽中 " + chosen.identifier;
                return chosen;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 双向选择：池子筛选失败 " + e.Message);
                howOut = "池子筛选异常：" + e.Message;
                return null;
            }
        }

        /// <summary>
        /// 抽到的客人「想买的类型」里，有没有跟刚走掉那位重叠的。
        /// owner 2026-12-13：「生成这个客人的时候选择的范围不包含任何刚刚想买的东西的类型」——
        /// 所以这里只做**判断**，判断结果决定「这位候选要不要丢掉重抽」，绝不去改客人的字段。
        /// </summary>
        private static bool OverlapsDeparting(StoreClient cand, System.Collections.Generic.List<string> departing)
        {
            if (cand == null) return false;
            if (departing == null || departing.Count == 0) return false;
            System.Collections.Generic.List<string> own = null;
            try { own = cand.clientBuyingTagList; } catch { }
            if (own == null || own.Count == 0) return false;     // 纯卖家 / 没有购买类型 ⇒ 不算重叠
            for (int i = 0; i < own.Count; i++)
            {
                string t = own[i];
                if (string.IsNullOrEmpty(t)) continue;
                if (departing.Contains(t)) return true;
            }
            return false;
        }

        /// <summary>
        /// **真正的成交判据**：原版只要**卖出一件东西**就会走
        /// `PlayerStore.PerformOnSoldCheck(GameItem item, StoreClient currentClient)`（现装 DLL `:2982`）。
        ///
        /// ⚠ 2026-12-13 玩家妄聞羽：「目前雙向選擇還是幾乎會在其實有交易、只是客人沒把錢全部花完
        ///   當成沒買任何東西的補客人，等於每天都送兩個客人」。
        ///   根因：以前只挂 `StoreClient.CompleteBusiness`，而它只在「这位顾客的生意**整个**办完」
        ///   才置 `isBusinessComplete = true`；客人只买走一部分（钱没花完、还想继续看）时它不触发，
        ///   于是 `_tradedInstances` 里没有这位 ⇒ 离店时被判「没成交」⇒ 白送一个顾客。
        ///   （原版还留着 `StoreClient.ReopenBusiness()`，本身就说明这个标记会被重开、不能当成交证据。）
        /// 现在改挂成交入口：每卖出一件就记一次，与顾客有没有花完钱无关。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PerformOnSoldCheck))]
        internal static class SoldPatch
        {
            private static void Postfix(StoreClient currentClient)
            {
                try
                {
                    if (!Active || currentClient == null) return;
                    var inst = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                    if (inst == null) return;
                    if (_tradedInstances.Add(inst))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：记一笔成交 " + currentClient.identifier
                                  + "（按顾客实例，成交入口 PerformOnSoldCheck；今天已记 "
                                  + _tradedInstances.Count + " 位）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 双向选择：记成交失败 " + e.Message); }
            }
        }

        /// <summary>任何一次真正的成交都会走这里 —— 记下来，供离店时判定「有没有交易」。</summary>
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.CompleteBusiness))]
        internal static class TradePatch
        {
            private static void Postfix(StoreClient __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    string id = __instance.identifier;
                    if (string.IsNullOrEmpty(id)) return;
                    int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (today < 0) return;
                    // 记「这一位顾客实例」成交了（不是蓝图、不是 identifier）。
                    var inst = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                    if (inst == null) return;
                    bool added = _tradedInstances.Add(inst);
                    if (added)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：记一笔成交 " + id + "（按顾客实例，今天已记 "
                                  + _tradedInstances.Count + " 位）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 双向选择：记成交失败 " + e.Message); }
            }
        }

        /// <summary>
        /// ⚠ 2026-12-14 玩家「时因」报「双向选择结算有问题：交易过 / 也会多顾客」。
        ///
        /// 上面两个记录点只覆盖两种情形：
        ///   · `PerformOnSoldCheck` —— **我们把东西卖给顾客**（卖出一件即记）；
        ///   · `CompleteBusiness`    —— 这位顾客的生意**整笔办完**。
        /// 漏掉的是**我们从顾客手里买东西**这一方向：谈判界面成交时走
        /// `PlayerStore.OnItemBought(gameItem, cost)`（反编译 `Mode.cs:1278` / `CachedRow.cs:1278`），
        /// 它既不卖货、也不一定把整笔生意办完 ⇒ `_tradedInstances` 里没有这位
        /// ⇒ 离店时被判「没成交」⇒ 白送一个顾客。这里补第三个记录点覆盖这个方向。
        ///
        /// 安全性：`OnItemBought` 只在「真的买下了一件东西」时被调（带 cost），
        /// 不属于询价/预览路径，当成交证据不会误判。口径与上面两处一致：**按顾客实例**，不是 identifier。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnItemBought))]
        internal static class BoughtPatch
        {
            private static void Postfix(GameItem gameItem)
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    var inst = store != null ? store.currentClientInstance : null;
                    if (inst == null) return;
                    if (_tradedInstances.Add(inst))
                    {
                        string id = "?";
                        try { id = inst.GetClientBlueprint().identifier; } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：记一笔成交 " + id
                                  + "（按顾客实例，成交入口 OnItemBought 买入；今天已记 "
                                  + _tradedInstances.Count + " 位）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 双向选择：记买入成交失败 " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class RefillPatch
        {
            private static void Prefix()
            {
                if (!Active) return;
                try
                {
                    var store = PlayerStore.Instance;
                    if (store == null) return;

                    // 只在真正营业中才算「顾客没成交就走了」。
                    // 换日/打烊阶段的打发是游戏自己的流程（MORNING/CLOSED），
                    // 那时候补进来的人会跨天留在队列里 → 玩家反馈的「每天开始就 +2」。
                    if (store.storeState != PlayerStore.StoreState.OPEN)
                    {
                        return;
                    }

                    var instance = store.currentClientInstance;
                    var client = instance != null ? instance.GetClientBlueprint() : null;
                    if (client == null) return;

                    // 只有「没成交就走」才算。
                    // ⚠ 2026-11-28：判定**只认按顾客实例记录的成交名单**。
                    //   不再看 `client.isBusinessComplete`（蓝图字段、按 identifier 复用 → 同类顾客全被误判成交），
                    //   也不再要「2 秒内同 identifier」兜底（会把刚成交的另一个人算到当前这位头上）。
                    bool traded = false;
                    try { traded = _tradedInstances.Contains(instance); } catch { }
                    if (traded)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：这位是成交后离开的，不补顾客（"
                                  + (client.displayName ?? client.identifier) + "）");
                        return;
                    }

                    int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (today < 0) return;

                    var mgr = store.storeClientManager;
                    if (mgr == null) return;

                    // 换日先把上一天补的人摘掉（保险：万一有残留，别让它跨天变成「白送的顾客」）
                    PrunePreviousDay(today, mgr);

                    // 每天 2 次
                    int used = ModData.GetInt(DayKey, -1) == today ? ModData.GetInt(CountKey, 0) : 0;
                    if (used >= PerDay)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：今天的 " + PerDay + " 次已经用完（第 " + today + " 天），这次不补");
                        return;
                    }

                    // owner 2026-12-13 明确口径：**在「生成这位新客人」的时候就筛掉它** ——
                    //   候选取样范围里不要包含「任何刚走掉那位想买的类型」，抽到重叠的就重抽，
                    //   不是先抽一个再把类型塞进它的黑名单。
                    //
                    // 为什么要这样改（两轮玩家反馈的教训）：
                    //   · 旧做法（0.9.881）：抽完再往新客人的 `clientBlackTagList` 里灌走掉那位的购买类型
                    //     ⇒ 新客人自己也可能买这些类型，于是它「感兴趣」和「限制条件」自相矛盾，可卖 0
                    //     （玩家妄聞羽：「只增加了限制但沒保證他有其他需求」）。
                    //   · 半修（`c005cba`）：跳过与新客人自己购买表重叠的类型 ⇒ 不再自相矛盾，
                    //     但本质还是「事后改黑名单」，抽到重叠客人时这条规则等于没生效。
                    //   · 现在：**在取样阶段过滤**——抽到「想买走掉那位想要的东西」的客人就丢掉重抽（最多 8 次），
                    //     抽到不重叠的才用。新客人保有自己的真实需求，全程不改它的任何字段。
                    var leftTags = client.clientBuyingTagList;
                    StoreClient fresh = null;
                    string pickLog = "";
                    try
                    {
                        fresh = PickFiltered(mgr, leftTags, out pickLog);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 双向选择：按池子筛客人失败 " + e.Message);
                    }

                    if (fresh == null)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：这次没补人（" + (string.IsNullOrEmpty(pickLog) ? "池子里没有合规客人" : pickLog) + "）");
                        return;
                    }

                    // （黑名单那一段已删除：owner 2026-12-13 的口径是在**取样阶段**过滤，不改客人字段。）

                    mgr.AddNextClient(fresh);
                    if (_addedDay != today) { _addedDay = today; _added.Clear(); }
                    _added.Add(fresh);
                    ModData.SetInt(DayKey, today);
                    ModData.SetInt(CountKey, used + 1);
                    DiagSwitch.Log(Plugin.LogTag + " 双向选择：" + (client.displayName ?? client.identifier)
                              + " 没成交就走了 → 队列补一名顾客（今天第 " + (used + 1) + "/" + PerDay
                              + " 次，第 " + today + " 天，营业中；" + pickLog + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 双向选择：补顾客失败 " + e.Message);
                }
            }
        }
    }
}
