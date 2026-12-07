using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 碰头房（+1，红）：你的主物品栏减少两行。
    ///
    /// 实现要点（owner 明确要求：**要和两个「减少列数」的原版特质兼容**）：
    ///   原版主物品栏是 `invElement = new GameGridInventory(24, 10)`（宽 24、高 10）。
    ///   两个「少列数」的特质走 `EmporiumEntry.SetSmallInv()`：
    ///       minimalist → SetShape(20, 10)；ascetic → SetShape(16, 10)
    ///   还有一个扩容的 `SetBigInv()` → SetShape(28, 10)。
    ///   所以本特质**只动高度**：把当前宽度原样保留，高度设成 8（10 - 2）。
    ///   → 和 minimalist / ascetic / 扩容任意组合都不打架：16×8、20×8、24×8、28×8 都对。
    ///
    /// 挂钩：
    ///   · Postfix `EmporiumEntry.SetBigInv` / `SetSmallInv` —— 原版每次重设形状后补一刀；
    ///   · 开局/读档/每天开门各调一次 `Apply()`（幂等：高度已经是 8 就不动）。
    /// </summary>
    internal static class MeetingRoom
    {
        /// <summary>原版主物品栏高度 10，减两行 → 8。</summary>
        private const int TargetHeight = 8;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMeetingRoom);

        /// <summary>把主物品栏高度压到 8，宽度保持不变（兼容减少列数的特质）。</summary>
        internal static void Apply()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null) return;

                int width = 24;
                try
                {
                    if (inv.inventoryShape != null && inv.inventoryShape.width > 0)
                    {
                        width = inv.inventoryShape.width;
                    }
                }
                catch { }

                int height = 10;
                try { if (inv.inventoryShape != null) height = inv.inventoryShape.height; } catch { }

                if (height == TargetHeight) return;      // 已经压过了，幂等

                inv.SetShape(width, TargetHeight);
                inv.Validate();
                try { entry.invWindow?.Validate(); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 碰头房：主物品栏 " + width + "×" + height
                          + " → " + width + "×" + TargetHeight + "（少两行，列数不变）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 碰头房：调整主物品栏失败 " + e.Message);
            }
        }

        /// <summary>原版扩容/缩小物品栏之后补一刀（覆盖 minimalist / ascetic / 扩容）。</summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetBigInv))]
        internal static class BigInvPatch
        {
            private static void Postfix() { Apply(); }
        }

        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetSmallInv))]
        internal static class SmallInvPatch
        {
            private static void Postfix() { Apply(); }
        }
    }
}
