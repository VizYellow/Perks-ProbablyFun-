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
    ///   · 开局/读档/每天开门各调一次 `Apply()`（幂等：高度已经是 8 就不动）；
    ///   · 摘掉特质时调一次 `RestoreHeight()`（高度放回 10，见 TR-04）。
    /// </summary>
    internal static class MeetingRoom
    {
        /// <summary>原版主物品栏宽度（兜底/还原口径；宽度本身归「精简/苦修/扩容」那几个特质管）。</summary>
        internal const int BaseWidth = 24;

        /// <summary>原版主物品栏高度 10（还原口径）。</summary>
        internal const int BaseHeight = 10;

        /// <summary>原版主物品栏高度 10，减两行 → 8。</summary>
        internal const int TargetHeight = 8;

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

                int width = BaseWidth;
                try
                {
                    if (inv.inventoryShape != null && inv.inventoryShape.width > 0)
                    {
                        width = inv.inventoryShape.width;
                    }
                }
                catch { }

                int height = BaseHeight;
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

        /// <summary>
        /// **摘掉碰头房后把主物品栏高度还原**（TR-04，2026-12-22）。
        ///
        /// 债：`Apply()` 只有「Active 就压到 8」这一条路，全仓没有「摘掉就放回 10」的分支；
        /// 而原版 `MindReprogrammerHelper.OnPerkRemoved`（反编译核实）只有一句
        /// `if (perkId.Equals("minimalist") || perkId.Equals("ascetic")) invElement.SetShape(24, 10);`
        /// —— 它不认识 `dsp_meeting_room`。所以玩家花充能摘掉「碰头房」后，那两行格子永久回不来。
        ///
        /// 口径（与 `Apply()` 对称）：
        ///   · **宽度保留**：宽度是「精简 20 / 苦修 16 / 扩容 28」的地盘，本特质从不改宽度，还原也不改；
        ///   · 高度还原为原版 10；但若「细致收纳」（`HugeStorage`）还在，就用**它**的目标高度
        ///     （`HugeStorage.TargetHeight` = 11），免得我们先还原成 10、下一帧又被它的自愈顶成 11
        ///     —— 冲突口径只认 `HugeStorage` 暴露的判断，本类不写死「25×11」；
        ///   · **只在「当前高度正好是 8」时动手**：高度不是 8 说明这张网格没被本特质压过
        ///     （或已被别人改成别的形状），此时一个字节都不写，绝不跟别的改高度的 mod 抢；
        ///   · `Active` 为 true 时直接返回 —— 特质还在就该压（`Apply()`），不该放。
        ///
        /// 幂等 / null 安全：调 1 次和调 N 次结果一样（第 2 次高度已是 10/11 → 直接 return）；
        /// `EmporiumEntry.Instance` / `invElement` / `inventoryShape` 任一为 null 都安静返回。
        /// **不搬物品**：格子只会变多，不会把物品挤出网格。
        ///
        /// 调用时机：`MindReprogrammerCompat.PerkRemovedPatch` 里 `perkId == "dsp_meeting_room"` 时调用一次。
        /// </summary>
        internal static void RestoreHeight()
        {
            if (Active) return;                      // 特质还在：该走 Apply()
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var inv = entry.invElement;
                if (inv == null || inv.inventoryShape == null) return;

                int width = BaseWidth;
                try { if (inv.inventoryShape.width > 0) width = inv.inventoryShape.width; } catch { }
                int height = BaseHeight;
                try { height = inv.inventoryShape.height; } catch { }

                if (height != TargetHeight) return;  // 不是我们压出来的形状：不归我们还原

                int targetHeight = HugeStorage.Active ? HugeStorage.TargetHeight : BaseHeight;
                if (targetHeight <= height) return;  // 目标不比现在高：不写（防反向压缩）

                inv.SetShape(width, targetHeight);
                inv.Validate();
                try { entry.invWindow?.Validate(); } catch { }

                DiagSwitch.Log(Plugin.LogTag + " 碰头房：已摘除，主物品栏 " + width + "×" + height
                          + " → " + width + "×" + targetHeight + "（还原两行，列数不变）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 碰头房：还原主物品栏失败 " + e.Message);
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
