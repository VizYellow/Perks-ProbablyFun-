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
        /// <summary>旧版按 identifier 记录的成交名单（只留作日志/兼容旧存档，不再作为判定依据）。
        /// ⚠ 2026-11-24 玩家反馈「双向选择有时候不生效」：identifier 相同的顾客共用一条记录，
        ///   今天只要有一个同类型顾客成交过，后面同类的空手离开就全被当成"成交后离开" → 不补人。</summary>
        private const string TradedKey = "dsp_mutual_choice_traded";
        /// <summary>今天**真正成交过的顾客实例**（引用比较，换日清空）—— 判定只认这个。</summary>
        private static readonly System.Collections.Generic.HashSet<StoreClient> _tradedClients =
            new System.Collections.Generic.HashSet<StoreClient>();
        /// <summary>owner 新稿：每天 2 次。</summary>
        private const int PerDay = 2;
 private static StoreClient _lastTraded;
 private static float _lastTradedAt = -999f;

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
            try { if (_tradedClients.Count > 0) { _tradedClients.Clear(); } } catch { }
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
                if (n > 0) Debug.Log(Plugin.LogTag + " 双向选择：换日，清掉昨天补进来还没被叫到的 " + n + " 名顾客");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 双向选择：换日清理失败 " + e.Message);
            }
            _added.Clear();
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMutualChoice);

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
                    // 按**实例**记（引用比较），不按 identifier：
                    // 同类型顾客 identifier 是一样的，按 id 记会把后面同类的空手顾客也误判成成交过。
                    bool added = _tradedClients.Add(__instance);
 _lastTraded = __instance;
 _lastTradedAt = Time.realtimeSinceStartup;
                    if (added)
                    {
                        Debug.Log(Plugin.LogTag + " 双向选择：记一笔成交 " + id + "（按实例，今天已记 "
                                  + _tradedClients.Count + " 位）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 双向选择：记成交失败 " + e.Message); }
            }
        }

        /// <summary>旧版：今天成交过的顾客 id 串。**已不再参与判定**（见 TradedKey 的注释）。</summary>
        private static string TradedIdsToday()
        {
            try
            {
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                string raw = ModData.Get(TradedKey, "");
                if (string.IsNullOrEmpty(raw) || today < 0) return "";
                int cut = raw.IndexOf(':');
                if (cut < 0) return "";
                int day;
                if (!int.TryParse(raw.Substring(0, cut), out day)) return "";
                return day == today ? raw.Substring(cut + 1) : "";
            }
            catch { return ""; }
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
                    // 玩家反馈（英文区）：以前不管有没有成交都在触发，等于每天白送 2 个顾客。
                    // 现在用两道证据：当前实例上的 isBusinessComplete，或者 CompleteBusiness 里记下的成交名单。
                    bool traded = false;
                    try { traded = client.isBusinessComplete; } catch { }
                    if (!traded)
                    {
                        // 实例级判定（换日清空）。以前这里查的是「今天成交过的 identifier 列表」，
                        // 同类型顾客会被连带跳过 —— 玩家反馈的「有时候不生效」，主要就是这个。
                        try { traded = _tradedClients.Contains(client); } catch { }
 if (!traded)
 {
 try
 {
 if (_lastTraded != null && Time.realtimeSinceStartup - _lastTradedAt < 2f)
 {
 string a = _lastTraded.identifier;
 string b = client.identifier;
 if (!string.IsNullOrEmpty(a) && a == b) traded = true;
 }
 }
 catch { }
 }
                    }
                    if (traded)
                    {
                        Debug.Log(Plugin.LogTag + " 双向选择：这位是成交后离开的，不补顾客（"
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
                        Debug.Log(Plugin.LogTag + " 双向选择：今天的 " + PerDay + " 次已经用完（第 " + today + " 天），这次不补");
                        return;
                    }

                    var fresh = mgr.PickClient();
                    if (fresh == null)
                    {
                        Debug.Log(Plugin.LogTag + " 双向选择：这一轮没抽到可用的顾客，今天不补");
                        return;
                    }

                    mgr.AddClient(fresh);
                    if (_addedDay != today) { _addedDay = today; _added.Clear(); }
                    _added.Add(fresh);
                    ModData.SetInt(DayKey, today);
                    ModData.SetInt(CountKey, used + 1);
                    Debug.Log(Plugin.LogTag + " 双向选择：" + (client.displayName ?? client.identifier)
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