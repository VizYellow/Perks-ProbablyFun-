using System;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 无人深空（2 点，红）：每天减少 2 名普通顾客。（owner 2026-12-05 设计稿）
    ///
    /// 实现：`StoreClientManager.GetNormalCustomerCount()`（StoreClientManager.cs:1390，普通顾客总预算）
    /// Postfix 直接 -2 —— 与哥斯拉（Godzilla.cs:216 ExtraCustomerPatch，-1）同一挂法、同一层级。
    /// 不学电商那条「挪预算」（橱窗/随机分开结算）—— 本特质就是纯减总量，语义即描述。
    /// </summary>
    internal static class NoManSky
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoManSky);

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
        internal static class CustomerCountPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    if (__result <= 0) return;
                    __result = Math.Max(0, __result - 2);
                }
                catch { }
            }
        }
    }
}
