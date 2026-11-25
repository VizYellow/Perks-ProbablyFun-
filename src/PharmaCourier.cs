using System;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 上层区药商的快递员改名：原版他叫「快递员」（键 `name_courrier`），
    /// 而另外两家是「红魔鬼快递员」「GP采矿快递员」，只有他是个没名没姓的。
    /// 玩家反馈（2026-11-12）：「来的人错误，应该来其本人而不是随机」—— 名字先对齐，
    /// 于是 owner 定名「药商快递员」。
    ///
    /// 只动 `displayName`，**动画/形象/意图/预算全不碰**（形象仍是原版那套随机 shady，
    /// 我们第二次上门会复制第一次那张，保证前后是同一个人）。
    /// </summary>
    internal static class PharmaCourier
    {
        internal const string NameKey = "dsp_pharma_courier_name";


        private static void Apply(StoreClient client)
        {
            if (client == null) return;
            try
            {
                string name = Txt.Get(NameKey);
                if (string.IsNullOrEmpty(name) || name == NameKey) return;
                client.displayName = name;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning(Plugin.LogTag + " 药商快递员：改名失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(StoreClientListSupplier), "CreateCourrierPharma")]
        internal static class PatchNormal
        {
            private static void Postfix(StoreClient __result) => Apply(__result);
        }

        [HarmonyPatch(typeof(StoreClientListSupplier), "CreateCourrierPharmaFree")]
        internal static class PatchFree
        {
            private static void Postfix(StoreClient __result) => Apply(__result);
        }
    }
}
