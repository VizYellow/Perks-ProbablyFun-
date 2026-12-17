using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 公民义务（2 点，红）：杀死改造体不会给予信用点和治安部声望奖励，放过改造体会罚款 100 信用点。
    /// （owner 2026-12-05 设计稿）
    ///
    ///   ① 杀改造体无奖励：原版 `AugHelper.OnGoodKill()`（AugHelper.cs:59-94）发
    ///      `ModCash(amount)`（clamp(100+天数,100,250) 经 Convict/ModelCitizen/恶名修正）+
    ///      `StoreReputation.ModSecReputation(…)`（治安部声望）+ 一张会**显示金额**的 sec_slip。
    ///      做法 = 懒挂 + 标记窗口：OnGoodKill 的 Prefix 置位 `_inGoodKill`，期间
    ///      `PlayerStore.ModCash` / `StoreReputation.ModSecReputation` / `AddDirectSellingItemToTable`
    ///      三个入口的 Prefix 直接 skip（现金、治安部声望、那张误导性的奖励小票都不出现）；
    ///      OnGoodKill 的 Postfix 撤旗。派系声望 +2 / augPresence 下降 / RunStats 按原样保留
    ///      （spec 只点名信用点与治安部声望）。
    ///   ② 放过罚款：`AugHelper.OnAugLeftAlive()`（AugHelper.cs:125-130）Prefix 记 augPresence，
    ///      Postfix 里 **augPresence 真的涨了**（= 原版本体跑过 = 真的放走；Vanessa 捕抓会跳过本体）
    ///      才 `ModCash(-100)`（可为负）。她抓走的不罚。
    ///
    /// ⚠ `AugHelper` 的静态构造里有本地化行（unholsterReactions = LocalizedLines.Dialogue…），
    ///    加载期碰它会 TypeInitializationException（P0 老坑）⇒ **必须懒挂**，
    ///    走 `DeferredPatches.EnsureAll`（读档/开门/新局），与污点证人（TaintedWitness）同一时机。
    /// </summary>
    internal static class CivicDuty
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkCivicDuty);

        private static bool _installed;
        private static bool _inGoodKill;
        private static int _presenceBefore = int.MinValue;

        /// <summary>由 DeferredPatches 在读档 / 开门 / 新局时调用（幂等）。</summary>
        internal static bool EnsureInstalled(string reason)
        {
            if (_installed) return true;
            try
            {
                var m1 = AccessTools.Method(typeof(AugHelper), "OnGoodKill");
                var m2 = AccessTools.Method(typeof(AugHelper), "OnAugLeftAlive");
                var mc = AccessTools.Method(typeof(PlayerStore), nameof(PlayerStore.ModCash));
                var ms = AccessTools.Method(typeof(StoreReputation), nameof(StoreReputation.ModSecReputation));
                // ⚠ 同名重载有 2 个（string / GameItem）→ 不显式给参数类型会抛 AmbiguousMatchException。
                //    目标 = AugHelper.OnGoodKill 里的 AddDirectSellingItemToTable(gameItem, isOwend: true) = GameItem 版。
                var ml = AccessTools.Method(typeof(PlayerStore), nameof(PlayerStore.AddDirectSellingItemToTable),
                    new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) });
                if (m1 == null || m2 == null || mc == null || ms == null || ml == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 公民义务：找不到 AugHelper/结算入口，下次再试");
                    return false;
                }

                var h = new Harmony(Plugin.ModId + ".civicduty");
                h.Patch(m1, prefix: Har(nameof(GoodKillPrefix)), postfix: Har(nameof(GoodKillPostfix)),
                        finalizer: Har(nameof(GoodKillFinalizer)));
                h.Patch(m2, prefix: Har(nameof(SparePrefix)), postfix: Har(nameof(SparePostfix)));
                h.Patch(mc, prefix: Har(nameof(CashPrefix)));
                h.Patch(ms, prefix: Har(nameof(SecPrefix)));
                h.Patch(ml, prefix: Har(nameof(SlipPrefix)));
                _installed = true;
                return true;
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 公民义务：挂补丁失败（下次再试）" + e.Message);
                return false;
            }
        }

        private static HarmonyMethod Har(string name)
        {
            // ⚠ 2026-12-16：`GetMethod` 取不到时是 **null**，而 `new HarmonyMethod(null)` 会在
            //   Harmony 内部直接炸（不是我们能判空的形态）。方法改名/形参重构后就是这种下场。
            //   现在取不到就记一条 Warn 并返回 null —— Harmony 的 `Patch(..., null, ...)`
            //   语义就是「这一侧不挂补丁」，等于干净地跳过，不会连坐其它补丁。
            try
            {
                var mi = typeof(CivicDuty).GetMethod(name,
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                if (mi == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 公民义务：找不到补丁方法 " + name + "（改名了？），本次跳过");
                    return null;
                }
                return new HarmonyMethod(mi);
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 公民义务：取补丁方法 " + name + " 失败，本次跳过：" + e.Message);
                return null;
            }
        }

        // ---------------------------------------------------------------- 标记窗口

        private static void GoodKillPrefix()
        {
            if (!Active) return;
            _inGoodKill = true;
        }

        private static void GoodKillPostfix()
        {
            if (!_inGoodKill) return;
            _inGoodKill = false;
            if (Active)
            {
                DiagSwitch.Log(Plugin.LogTag + " 公民义务：击杀改造体 —— 信用点 / 治安部声望奖励已不发");
            }
        }

        /// <summary>
        /// ⚠ 2026-12-14 审计补漏：`_inGoodKill` 原先只有正常跑完的 Postfix 会清位，
        ///   `OnGoodKill` 一旦抛异常（我们自己的、或**别的 mod 挂的** Postfix 抛）就永久停在 true，
        ///   于是 `ModCash` / `ModSecReputation` / `AddDirectSellingItemToTable` 三个入口**永久静默** ——
        ///   玩家看到的是「玩到后面钱和声望都不涨了」，而且卸掉特质也解不开（这三个 Prefix 不看 Active）。
        ///   兄弟模块 `TheyreMillions.RewardHalving` 早就加了 Finalizer（见 TheyreMillions.cs:736 注释），
        ///   这里照同一口径补齐：Finalizer 无论正常返回还是抛异常都会执行。
        /// </summary>
        private static Exception GoodKillFinalizer(Exception __exception)
        {
            _inGoodKill = false;
            return __exception;
        }

        private static bool CashPrefix()
        {
            if (_inGoodKill) return false;   // 击杀结算里的加钱：不发
            return true;
        }

        private static bool SecPrefix()
        {
            if (_inGoodKill) return false;   // 击杀结算里的治安部声望：不发
            return true;
        }

        private static bool SlipPrefix()
        {
            if (_inGoodKill) return false;   // 那张显示奖励金额的小票：一并压掉（金额是 0 会误导）
            return true;
        }

        // ---------------------------------------------------------------- 放过罚款

        private static void SparePrefix()
        {
            var store = PlayerStore.Instance;
            _presenceBefore = store != null ? store.augPresence : int.MinValue;
        }

        private static void SparePostfix()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (!Active || store == null) return;
                if (_presenceBefore == int.MinValue) return;
                bool reallySpared = store.augPresence > _presenceBefore;   // 原版本体跑过 = 真的放走
                if (!reallySpared) return;                                  // 被（比如梵妮莎）抓走：不罚

                store.ModCash(-100);
                try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_civic_duty_spare_fine")); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 公民义务：放过改造体 → 罚款 100 信用点（现 "
                          + store.playerCash + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 公民义务：罚款失败 " + e.Message);
            }
        }
    }
}
