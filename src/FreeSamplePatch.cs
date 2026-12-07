using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 经销商开局已经直接发了四家的免费样品，所以要把「第一次打电话送免费样品」这条取消。
    ///
    /// 原版机制：四家的 Intro 对话在结束回调里各排一个免费送货员
    ///   PhoneDialogList.RedImpRepIntro()  → QueueFuturClient("courrierRedImpFree", 1)
    ///   PhoneDialogList.ChemistIntro()    → QueueFuturClient("courrierChemFree", 1)
    ///   PhoneDialogList.MiningIntro()     → QueueFuturClient("courrierMiningFree", 1)
    ///   PhoneDialogList.PharmaIntro()     → QueueFuturClient("courrierPharmaFree", 1)
    /// 补丁打在唯一的队列入口 PlayerStore.QueueFuturClient 上，比改 4 个对话方法稳。
    /// </summary>
    internal static class FreeSamplePatch
    {
        private static readonly string[] VanillaFreeCouriers =
        {
            "courrierRedImpFree",   // 红魔鬼酿酒厂
            "courrierChemFree",     // 下城区化学家
            "courrierMiningFree",   // GP 采矿合作社
            "courrierPharmaFree",   // 上层区药商
        };

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.QueueFuturClient))]
        internal static class SuppressVanillaFreeCourier
        {
            private static bool Prefix(string storeClientId)
            {
                bool mine = StartingOptions.IsDistributorScenario();
                string scenarioId = PlayerStore.Instance != null ? PlayerStore.Instance.startScenarioId : "(null)";
                DiagSwitch.Log(Plugin.LogTag + " 队列请求 " + storeClientId + " / scenario=" + scenarioId + " / 经销商=" + mine);

                if (!mine) return true;

                foreach (var id in VanillaFreeCouriers)
                {
                    if (id == storeClientId)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 经销商：取消首次通话的免费样品 " + storeClientId);
                        return false;   // 跳过原方法，不排队
                    }
                }
                return true;
            }
        }
    }
}


