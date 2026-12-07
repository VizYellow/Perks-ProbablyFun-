using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 英雄史观（-1，绿）：和知名人物交易会获得双倍声望。（也就是所有有剧情的人物）
    ///
    /// 原版口径（已反编译核实）：
    ///   · 所有成交的声望都从同一个漏斗进来：
    ///     `StoreReputation.OnItemTraded(factionId, value, originalValue, storeClient, isPlayerSold, gameItem)`，
    ///     里面算完各种倍率后调用 `storeReputation.ModReputation((double)value / 400.0)`。
    ///   · 原版**没有**「剧情人物」标记字段，剧情客户是 `StoreClientUniqueList` /
    ///     `StoreClientListWanted` 里按 id 前缀造出来的（georgio1/2/3…、officerLunVisit、
    ///     eleanor3、serpico4、lou*、butcher*、joeWild* …）。
    ///     所以这里用 id 前缀白名单判定「有剧情的人物」。
    ///
    /// 做法：OnItemTraded 的 Prefix 记下"这一单是剧情人物"，ModReputation(double) 的 Prefix
    /// 在这段时间里把入账额翻倍（只影响成交那一笔，不影响罚款/贿赂）。
    /// </summary>
    internal static class HeroHistory
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHeroHistory);

        /// <summary>剧情人物 id 前缀（小写比较）。</summary>
        // 按反编译 StoreClientUniqueList / StoreClientListWanted 里真实出现过的 id 家族整理：
        //   georgio1/2/3/4、georgioLoan…、nellis1..4、eleanor2..9/eleanorBailOfficer…、
        //   serpico1/3..7、louBombVisit/louDisguise、lunCriminel、officerLun*、sawyer*、
        //   wanted1..9(+_return/_weekly/_vandal)、grandpa_cheng_*、wild_grandpa_cheng、
        //   caseEnjoyer(_Returning)、evidenceSeller、foodieTourist(_Returning)、landlord_wholesale、
        //   butcher*、joeWild*
        private static readonly string[] StoryPrefixes =
        {
            "georgio", "nellis", "eleanor", "serpico", "lou", "lun", "officerlun", "officer_lun",
            "sawyer", "wanted", "grandpa_cheng", "wild_grandpa", "caseenjoyer", "evidenceseller",
            "foodietourist", "landlord", "butcher", "joewild", "joe_wild",
        };

        private static bool _trading;

        internal static void ResetSession() { _trading = false; }

        internal static bool IsStoryClient(StoreClient client)
        {
            if (client == null) return false;
            try
            {
                var id = client.identifier;
                if (string.IsNullOrEmpty(id)) return false;
                id = id.ToLowerInvariant();
                foreach (var p in StoryPrefixes)
                {
                    if (id.StartsWith(p, StringComparison.Ordinal)) return true;
                }
                return false;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 标记成交
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.OnItemTraded))]
        internal static class TradePatch
        {
            private static void Prefix(StoreClient storeClient)
            {
                _trading = Active && IsStoryClient(storeClient);
                if (_trading)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 英雄史观：与剧情人物成交（" + storeClient.identifier + "），声望翻倍");
                }
            }

            private static void Postfix()
            {
                _trading = false;
            }
        }

        // ---------------------------------------------------------------- 声望入账翻倍
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputation), new[] { typeof(double) })]
        internal static class ReputationDoublePatch
        {
            private static void Prefix(ref double __0)
            {
                if (!_trading) return;
                if (__0 <= 0) return;
                __0 *= 2.0;
            }
        }
    }
}
