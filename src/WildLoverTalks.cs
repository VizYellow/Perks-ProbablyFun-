using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 王尔德的情人 —— 电话台词池（条件 + 链条 + 优先级）。
    ///
    /// owner 的规则：
    ///   · 有触发条件 / 递进链条的台词优先级高于「日常 / 随机事件 / 报纸事件」（后三者彼此平级）
    ///   · 报纸事件每种至少 1 句，随机事件每种多句；总量上百条
    ///   · 台词不重复，直到能触发的都触发过一遍才重置
    ///
    /// 台词 id 规则（本地化 key = dsp_wild_lover_line_&lt;id&gt;）：
    ///   news_&lt;事件&gt;_&lt;n&gt;  after_&lt;事件&gt;_&lt;n&gt;  money_&lt;档位&gt;_&lt;n&gt;
    ///   svc_&lt;服务&gt;_&lt;n&gt;   chain_&lt;链&gt;_&lt;n&gt;    mix_&lt;名&gt;_&lt;n&gt;    daily_&lt;n&gt;
    /// </summary>
    internal static class WildLoverTalks
    {
        private const string KeySeen = "dsp_wl_seen";

        internal sealed class Talk
        {
            public string Id;
            public int Tier;              // 0 = 条件/链条；1 = 日常/报纸/随机
            public Func<bool> Cond;
            public string Key;
        }

        // ---------------------------------------------------------------- 条件工具

        private static int Today
        {
            get
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; }
                catch { return 0; }
            }
        }

        private static int Cash
        {
            get
            {
                try { return PlayerStore.Instance != null ? PlayerStore.Instance.playerCash : 0; }
                catch { return 0; }
            }
        }

        private static bool NewsActive(string identifier)
        {
            try
            {
                var events = StoreStation.Instance?.storeEventManager?.GetActiveEvents();
                if (events == null) return false;
                foreach (var e in events)
                {
                    if (e != null && e.identifier == identifier) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool AfterActive(string eventId)
        {
            try { return AfterhourEvents.IsActive(eventId); }
            catch { return false; }
        }

        private static bool ServiceOn(string serviceId)
        {
            try
            {
                var svc = StoreService.FindServiceByID(serviceId);
                return svc != null && svc.unlocked && svc.isUsing;
            }
            catch { return false; }
        }

        private static bool ServiceUnlocked(string serviceId)
        {
            try
            {
                var svc = StoreService.FindServiceByID(serviceId);
                return svc != null && svc.unlocked;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 已说过记录

        private static HashSet<string> LoadSeen()
        {
            var set = new HashSet<string>();
            try
            {
                var raw = ModData.Get(KeySeen, "");
                if (string.IsNullOrEmpty(raw)) return set;
                foreach (var part in raw.Split('|'))
                {
                    if (!string.IsNullOrEmpty(part)) set.Add(part);
                }
            }
            catch { }
            return set;
        }

        private static void SaveSeen(HashSet<string> set)
        {
            try { ModData.Set(KeySeen, "|" + string.Join("|", set) + "|"); }
            catch { }
        }

        private static int SeenDay(string id)
        {
            try { return ModData.GetInt("dsp_wl_day_" + id, -9999); }
            catch { return -9999; }
        }

        private static bool Chain(string prevId, int gap)
        {
            int day = SeenDay(prevId);
            if (day <= -9999) return false;
            return Today - day >= gap;
        }

        // ---------------------------------------------------------------- 表结构

        private static List<Talk> _talks;

        private static void Add(List<Talk> list, string id, int tier, Func<bool> cond)
        {
            list.Add(new Talk { Id = id, Tier = tier, Cond = cond, Key = "dsp_wild_lover_line_" + id });
        }

        /// <summary>报纸事件：Tier 1（与日常平级）。</summary>
        private static void News(List<Talk> list, string name, string eventId, int count)
        {
            for (int i = 1; i <= count; i++)
                Add(list, "news_" + name + "_" + i, 1, () => NewsActive(eventId));
        }

        /// <summary>夜间随机事件：Tier 1。</summary>
        private static void After(List<Talk> list, string name, string eventId, int count)
        {
            for (int i = 1; i <= count; i++)
                Add(list, "after_" + name + "_" + i, 1, () => AfterActive(eventId));
        }

        /// <summary>钱档：Tier 0。</summary>
        private static void Money(List<Talk> list, string name, int from, int to, int count)
        {
            for (int i = 1; i <= count; i++)
                Add(list, "money_" + name + "_" + i, 0, () => Cash >= from && Cash < to);
        }

        /// <summary>夜间服务：Tier 0。</summary>
        private static void Service(List<Talk> list, string name, string serviceId, bool mustUse, int count)
        {
            for (int i = 1; i <= count; i++)
                Add(list, "svc_" + name + "_" + i, 0, () => mustUse ? ServiceOn(serviceId) : ServiceUnlocked(serviceId));
        }

        /// <summary>递进链条：第 1 句用 startCond，之后要求「前一句说过 + 间隔 N 天」。</summary>
        private static void ChainGroup(List<Talk> list, string name, int steps, int[] gaps, Func<bool> startCond)
        {
            for (int step = 1; step <= steps; step++)
            {
                string id = "chain_" + name + "_" + step;
                if (step == 1)
                {
                    Add(list, id, 0, startCond ?? (() => true));
                }
                else
                {
                    string prev = "chain_" + name + "_" + (step - 1);
                    int gap = (gaps != null && gaps.Length >= step - 1) ? gaps[step - 2] : 3;
                    Add(list, id, 0, () => Chain(prev, gap));
                }
            }
        }

        private static List<Talk> Build()
        {
            var list = new List<Talk>();

            // ===== 报纸事件（5 种 × 5 句 = 25）=====
            News(list, "harvest", "badNutrifruitHarvestOnActive", 5);
            News(list, "build", "construction_projectOnActive", 5);
            News(list, "evidence", "evidenceLockerBreakInOnActive", 5);
            News(list, "med", "medicalSuppliesShortageOnActive", 5);
            News(list, "meteor", "meteorShowerOnActive", 5);

            // ===== 夜间随机事件（7 种，30 句）=====
            After(list, "burglary", "commissary_burglary", 5);
            After(list, "freshdump", "fresh_dump", 5);
            After(list, "restock", "fresh_restock", 4);
            After(list, "georgio", "georgio_assistance", 4);
            After(list, "jackclosed", "jackson_closed", 4);
            After(list, "jackdiscount", "jackson_discount", 4);
            After(list, "specialstock", "special_stock", 4);

            // ===== 钱档（5 档 25 句）=====
            Money(list, "broke", 0, 60, 6);
            Money(list, "tight", 60, 200, 6);
            Money(list, "normal", 200, 1000, 5);
            Money(list, "ok", 1000, 5000, 4);
            Money(list, "rich", 5000, int.MaxValue, 4);

            // ===== 夜间服务（6 种 17 句）=====
            Service(list, "insurance", "INSURANCE_SERVICE", true, 3);
            Service(list, "janitorial", "JANITORIAL_SERVICE", true, 3);
            Service(list, "wildfixer", "WILD_FIXER", false, 3);
            Service(list, "cartel", "CARTEL_PROTECTION", false, 3);
            Service(list, "crimnet", "CRIMINEL_NETWORK", true, 3);
            Service(list, "power", "POWER_SERVICE", true, 2);

            // ===== 递进链条（7 条故事线，共 40 句；每步间隔 3~6 天）=====
            ChainGroup(list, "ship", 8, new[] { 3, 3, 4, 3, 4, 3, 5 }, null);
            ChainGroup(list, "necklace", 6, new[] { 4, 5, 3, 6, 4 }, null);
            ChainGroup(list, "debt", 5, new[] { 4, 3, 5, 4 }, () => Cash < 100);
            ChainGroup(list, "uniform", 6, new[] { 3, 5, 4, 3, 6 }, null);
            ChainGroup(list, "sting", 6, new[] { 3, 4, 3, 4, 5 }, null);
            ChainGroup(list, "sign", 5, new[] { 4, 4, 3, 6 }, null);
            ChainGroup(list, "letter", 4, new[] { 5, 4, 6 }, null);

            // ===== 混合条件（8 句）=====
            Add(list, "mix_broke_build_1", 0, () => Cash < 200 && NewsActive("construction_projectOnActive"));
            Add(list, "mix_broke_build_2", 0, () => Cash < 200 && NewsActive("construction_projectOnActive"));
            Add(list, "mix_med_noins_1", 0, () => NewsActive("medicalSuppliesShortageOnActive") && !ServiceOn("INSURANCE_SERVICE"));
            Add(list, "mix_med_noins_2", 0, () => NewsActive("medicalSuppliesShortageOnActive") && !ServiceOn("INSURANCE_SERVICE"));
            Add(list, "mix_meteor_free_1", 0, () => NewsActive("meteorShowerOnActive") && Cash > 1000);
            Add(list, "mix_meteor_free_2", 0, () => NewsActive("meteorShowerOnActive") && Cash > 1000);
            Add(list, "mix_harvest_rich_1", 0, () => NewsActive("badNutrifruitHarvestOnActive") && Cash > 2000);
            Add(list, "mix_evidence_crim_1", 0, () => NewsActive("evidenceLockerBreakInOnActive") && ServiceOn("CRIMINEL_NETWORK"));

            // ===== 日常（Tier 1，24 句）=====
            for (int i = 1; i <= 24; i++)
                Add(list, "daily_" + i, 1, () => true);

            return list;
        }

        private static List<Talk> Talks
        {
            get
            {
                if (_talks == null) _talks = Build();
                return _talks;
            }
        }

        /// <summary>池子总条数（调试/日志用）。</summary>
        internal static int Count => Talks.Count;

        // ---------------------------------------------------------------- 选一句

        internal static string PickLine(out string pickedId)
        {
            pickedId = null;
            try
            {
                var seen = LoadSeen();

                List<Talk> Eligible(HashSet<string> skip)
                {
                    var result = new List<Talk>();
                    foreach (var talk in Talks)
                    {
                        if (skip != null && skip.Contains(talk.Id)) continue;
                        bool ok;
                        try { ok = talk.Cond != null && talk.Cond(); }
                        catch { ok = false; }
                        if (ok) result.Add(talk);
                    }
                    return result;
                }

                var candidates = Eligible(seen);

                // 能触发的都说过一遍 → 清空重来
                if (candidates.Count == 0)
                {
                    seen.Clear();
                    SaveSeen(seen);
                    candidates = Eligible(null);
                }
                if (candidates.Count == 0) return null;

                int bestTier = candidates.Min(t => t.Tier);
                var pool = candidates.Where(t => t.Tier == bestTier).ToList();
                var pick = pool[UnityEngine.Random.Range(0, pool.Count)];

                seen.Add(pick.Id);
                SaveSeen(seen);
                ModData.SetInt("dsp_wl_day_" + pick.Id, Today);
                pickedId = pick.Id;
                Debug.Log(Plugin.LogTag + " 王尔德的情人：台词 " + pick.Id + "（Tier " + pick.Tier
                          + "，第 " + Today + " 天，池子 " + Talks.Count + "，已说 " + seen.Count + "）");
                return Txt.Get(pick.Key);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 王尔德的情人：挑台词失败 " + e.Message);
                return null;
            }
        }
    }
}
