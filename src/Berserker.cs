using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 狂战士（0，中性）—— 2026-11-21 国家特质设计稿「北欧」。
    ///
    /// owner 原文（照抄）：
    ///   狂战士 Berserker 0
    ///   服用梦尘会让你在夜间梦游。
    ///   轻伤不会阻碍你的行动。
    ///   （梦游是一个事件池子，有好有坏。扔2d10来决定，越高越好。使用梦尘的品质会提供加值）
    ///
    /// 反编译核实：
    ///   · 「轻伤不阻碍行动」= 原版 `HealthData.ReceiveMinorWound()`（HealthData.cs:152-158）会
    ///     `isWoundedFresh = true`，而这个标记让 `ScavHelper.CanScavenge()`（ScavHelper.cs:243-258）
    ///     返回 false —— 刚受伤那晚不能去拾荒。重伤（`IsSeriouslyWounded()` = woundState>5）还会挡住
    ///     店门（StoreDoor.cs:7/:50）。本特质只在**轻伤**（ReceiveMinorWound）后清掉 isWoundedFresh，
    ///     轻伤就不再阻碍行动；重伤照旧挡门（符合「轻伤不阻碍」）。
    ///   · 「服用梦尘」= 梦尘走 `ConsumableHelper.InitNarcotic`（ConsumableHelper.cs:9-21），激活时调
    ///     `HealthData.ConsumeNarcotic(GameItem)`（HealthData.cs:398）。挂这个入口的 Postfix，
    ///     只认 `identifier == "dream_dust"`，记下「今晚梦游」+ 纯度加值。
    ///   · 「品质加值」照抄原版 `HealthData.GetNarcoticPurityBonus`（HealthData.cs:428-451）的阈值表：
    ///     ≥99→+3 / ≥90→+2 / ≥80→+1 / ≥60→0 / ≥45→−1 / 其余 −2。
    ///   · 「夜间梦游」挂在 `HealthData.OnSleep()`（HealthData.cs:249，换夜睡觉时跑）：掷 2d10 + 加值。
    ///
    /// ⚠ TODO（等 owner）：梦游「事件池」是**每个点数一个事件**（owner 2026-11-22 定），
    ///     2d10 结果 + 纯度加值 clamp 到 [2,20]，逐点数对应一个事件。事件原文/效果还没给，
    ///     现在每个点数都是占位（只打日志），等 owner 给出逐点事件后填入。
    /// </summary>
    internal static class Berserker
    {
        private const string SleepwalkKey = "dsp_berserker_sleepwalk";
        private const string SleepwalkBonusKey = "dsp_berserker_sleepwalk_bonus";
        private const string DreamDustId = "dream_dust";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBerserker);

        /// <summary>轻伤不阻碍行动：受轻伤后清掉「今晚不能去拾荒」的标记（重伤照旧挡门）。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ReceiveMinorWound))]
        internal static class MinorWoundPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    var hd = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                    if (hd != null) hd.isWoundedFresh = false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：清轻伤标记失败 " + e.Message);
                }
            }
        }

        /// <summary>服用梦尘 → 今晚梦游（记纯度加值）。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.ConsumeNarcotic), new[] { typeof(GameItem) })]
        internal static class DreamDustPatch
        {
            private static void Postfix(GameItem item)
            {
                if (!Active || item == null) return;
                try
                {
                    if (!string.Equals(item.identifier, DreamDustId, StringComparison.Ordinal)) return;
                    int bonus = PurityBonus(item);
                    ModData.SetBool(SleepwalkKey, true);
                    ModData.SetInt(SleepwalkBonusKey, bonus);
                    DiagSwitch.Log(Plugin.LogTag + " 狂战士：服用梦尘（纯度加值 " + bonus + "），今晚会梦游");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：记梦游失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 狂战士：任何人都能服用梦尘。原版 `ConsumableHelper.InitNarcotic`（ConsumableHelper.cs:11-12）
        /// 把 `canActivateSlotItemFunc/mayActivateSlotItemFunc` 设成「只有麻醉品成瘾者能激活」
        /// （`HealthData.CanUseNarcotic()` = IsNarcoticAddicted）。这里在梦尘工厂出口放宽成
        /// 「只要是自己的就能激活」。onActivate 不动（还是 ConsumeNarcotic(item) + Destroy，
        /// 我们的 ConsumeNarcotic Postfix 照常能记到「服用梦尘」）。
        /// </summary>
        [HarmonyPatch(typeof(MedsItemDirectory), "DreamDust")]
        internal static class DreamDustActivatablePatch
        {
            private static void Postfix(GameItem __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    __result.canActivateSlotItemFunc = (GameItem item, GameInventory _, SlotMarker _) =>
                        GeneralHelper.IsItemOwned(item);
                    __result.mayActivateSlotItemFunc = (GameItem item, GameInventory _, SlotMarker _) =>
                        GeneralHelper.IsItemOwned(item);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：放宽梦尘激活失败 " + e.Message);
                }
            }
        }

        /// <summary>夜里睡觉：掷 2d10 + 纯度加值 → 梦游事件。</summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.OnSleep))]
        internal static class SleepPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    if (!ModData.GetBool(SleepwalkKey, false)) return;
                    ModData.SetBool(SleepwalkKey, false);
                    int bonus = ModData.GetInt(SleepwalkBonusKey, 0);
                    int roll = RNG.GetRandomInt(1, 10) + RNG.GetRandomInt(1, 10) + bonus;
                    DiagSwitch.Log(Plugin.LogTag + " 狂战士：夜间梦游，掷 2d10 + " + bonus + " = " + roll);
                    ApplySleepwalkEvent(roll);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 狂战士：梦游结算失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 梦游事件池：**每个点数一个事件**（2..20，2d10 结果 + 纯度加值后 clamp 到 [2,20]）。
        /// 越高越好。⚠ 每个点数的具体事件（文案 + 效果）owner 尚未提供，当前全部是占位（只打日志），
        /// 等 owner 给出逐点事件后，对应 case 填进去即可。
        /// </summary>
        private static void ApplySleepwalkEvent(int roll)
        {
            int r = Mathf.Clamp(roll, 2, 20);
            DiagSwitch.Log(Plugin.LogTag + " 狂战士：梦游 点数 " + r + " —— 事件待 owner 提供");
            try
            {
                switch (r)
                {
                    case 2: break;   // TODO(owner)：事件
                    case 3: break;   // TODO(owner)：事件
                    case 4: break;   // TODO(owner)：事件
                    case 5: break;   // TODO(owner)：事件
                    case 6: break;   // TODO(owner)：事件
                    case 7: break;   // TODO(owner)：事件
                    case 8: break;   // TODO(owner)：事件
                    case 9: break;   // TODO(owner)：事件
                    case 10: break;  // TODO(owner)：事件
                    case 11: break;  // TODO(owner)：事件
                    case 12: break;  // TODO(owner)：事件
                    case 13: break;  // TODO(owner)：事件
                    case 14: break;  // TODO(owner)：事件
                    case 15: break;  // TODO(owner)：事件
                    case 16: break;  // TODO(owner)：事件
                    case 17: break;  // TODO(owner)：事件
                    case 18: break;  // TODO(owner)：事件
                    case 19: break;  // TODO(owner)：事件
                    case 20: break;  // TODO(owner)：事件
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 狂战士：应用梦游事件失败 " + e.Message);
            }
        }

        /// <summary>纯度 → 加值，照抄 HealthData.GetNarcoticPurityBonus（HealthData.cs:428-451）。</summary>
        private static int PurityBonus(GameItem item)
        {
            try
            {
                double purity = ChemicalProductHelper.GetPurity(item);
                if (purity >= 99.0) return 3;
                if (purity >= 90.0) return 2;
                if (purity >= 80.0) return 1;
                if (purity >= 60.0) return 0;
                if (purity >= 45.0) return -1;
                return -2;
            }
            catch { return 0; }
        }
    }
}
