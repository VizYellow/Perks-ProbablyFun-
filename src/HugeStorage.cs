using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 巨大仓储（-2，绿）：**主物品栏尺寸从 24×10 增大为 26×12**。
    ///
    /// owner 规格（设计稿原文）：
    ///   「巨大仓储 -2 / 主物品栏的尺寸从24×10增大为26×12。」
    ///
    /// 实现要点（与 `MeetingRoom` 同一套写法，那个特质是把主物品栏压到 24×8）：
    ///   · 原版主物品栏 = `EmporiumEntry.invElement = new GameGridInventory(24, 10)`；
    ///   · 尺寸改动的公共 API 就是 `GameGridInventory.SetShape(width, height)`，
    ///     原版自己也是用它（`SetSmallInv` → 20×10 / 16×10，`SetBigInv` → 28×10）；
    ///   · 本特质**强制成 26×12**（宽 +2、高 +2），并且：
    ///       - 幂等：已经是 26×12 就什么都不做（每天开门/读档都会调）；
    ///       - 在 `SetBigInv` / `SetSmallInv` 之后补一刀 —— 否则玩家拿了原版的
    ///         「精简/苦修/扩容」类特质，原版会把尺寸重设回去，我们的 +2 就丢了；
    ///       - 与「碰头房」等**改主物品栏尺寸**的特质互斥（见 `StartingOptions` 的 AddPerk 互斥表），
    ///         否则两个特质会互相覆盖，玩家看到的尺寸取决于谁最后跑。
    ///
    /// 挂钩（三处，全部幂等）：
    ///   ① `Plugin` 的每天开门（与碰头房同一处）
    ///   ② `Plugin` 的读档完成后（原版可能已把 invElement 重建回 24×10）
    ///   ③ `StartingOptions` 的新开局 + 局中发放（心灵重编程器拿到也立刻生效）
    ///   另外 `SetBigInv` / `SetSmallInv` 的 Postfix 兜住原版重设。
    /// </summary>
    internal static class HugeStorage
    {
        /// <summary>目标尺寸（owner 规格：24×10 → 26×12）。</summary>
        private const int TargetWidth = 26;
        private const int TargetHeight = 12;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkHugeStorage);

        /// <summary>把主物品栏改成 26×12（幂等、只动尺寸，不搬物品）。</summary>
        internal static void Apply()
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null) return;

                int width = 24, height = 10;
                try
                {
                    if (inv.inventoryShape != null)
                    {
                        if (inv.inventoryShape.width > 0) width = inv.inventoryShape.width;
                        height = inv.inventoryShape.height;
                    }
                }
                catch { }

                if (width == TargetWidth && height == TargetHeight) return;   // 已经是目标尺寸

                inv.SetShape(TargetWidth, TargetHeight);
                inv.Validate();
                try { entry.invWindow?.Validate(); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 巨大仓储：主物品栏 " + width + "×" + height
                          + " → " + TargetWidth + "×" + TargetHeight);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 巨大仓储：调整主物品栏失败 " + e.Message);
            }
        }

        /// <summary>原版「精简/苦修/扩容」类特质重设库存尺寸之后补一刀，否则我们的 +2 会被盖掉。</summary>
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