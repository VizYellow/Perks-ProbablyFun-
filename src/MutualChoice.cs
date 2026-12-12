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

                    var fresh = mgr.PickClient();
                    if (fresh == null)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 双向选择：这一轮没抽到可用的顾客，今天不补");
                        return;
                    }

                    // ⚠ 2026-12-11 owner：补进来的顾客要放到**队列第一位**，不是最后。
                    //   `AddClient` 是追加到队尾；`AddNextClient` 内部是 `clientStack.Insert(0, …)`
                    //   （与「展示柜吸引来的顾客插队」同一个落点）。
                    // 2026-12-11 owner：「拒绝的顾客类型」= 触发双向选择、没成交就走的那位。
                    //   新补进来的顾客**不得购买那位会买的任何类型物品** ⇒ 把那些类型塞进它的黑名单
                    //   （`StoreClient.clientBlackTagList`，现装 DLL 里 `IsClientRefusingItem` 读的就是它）。
                    try
                    {
                        var leftTags = client.clientBuyingTagList;
                        if (leftTags != null && leftTags.Count > 0 && fresh.clientBlackTagList != null)
                        {
                            // ⚠ 2026-12-12 玩家「那就这样吧」：补进来的顾客自己的购买表被自己拉黑。
                            //   走掉那位买 A/B/C，新顾客自己也要买 B ⇒ 以前把 B 一起塞进黑名单，
                            //   于是同一位顾客同时显示「感兴趣：B」和「限制条件：B」，可卖数量 0、成交按钮变灰。
                            //   规格（owner 2026-12-11）是「新顾客不得购买**走掉那位会买的**类型」，
                            //   不是「新顾客不得购买自己会买的类型」⇒ 与新顾客自己的购买表重叠的类型必须跳过。
                            var ownTags = fresh.clientBuyingTagList;
                            int added = 0, skipped = 0;
                            for (int t = 0; t < leftTags.Count; t++)
                            {
                                string tag = leftTags[t];
                                if (string.IsNullOrEmpty(tag)) continue;
                                if (ownTags != null && ownTags.Contains(tag)) { skipped++; continue; }
                                if (!fresh.clientBlackTagList.Contains(tag))
                                {
                                    fresh.clientBlackTagList.Add(tag);
                                    added++;
                                }
                            }
                            if (added > 0 || skipped > 0)
                            {
                                DiagSwitch.Log(Plugin.LogTag + " 双向选择：新顾客拉黑 " + added
                                          + " 个类型（走掉那位会买的：" + string.Join(",", leftTags.ToArray())
                                          + (skipped > 0 ? "；另有 " + skipped + " 个类型与新顾客自己的购买表重叠，已跳过" : "")
                                          + "）");
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 双向选择：设置黑名单失败 " + e.Message);
                    }

                    mgr.AddNextClient(fresh);
                    if (_addedDay != today) { _addedDay = today; _added.Clear(); }
                    _added.Add(fresh);
                    ModData.SetInt(DayKey, today);
                    ModData.SetInt(CountKey, used + 1);
                    DiagSwitch.Log(Plugin.LogTag + " 双向选择：" + (client.displayName ?? client.identifier)
                              + " 没成交就走了 → 队列补一名顾客（今天第 " + (used + 1) + "/" + PerDay
                              + " 次，第 " + today + " 天，营业中）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 双向选择：补顾客失败 " + e.Message);
                }
            }
        }
    }
}
