using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 拾荒无人机（-1，绿）：夜间行动时额外「多两只手」；拾荒时获得垃圾的概率减半。
    ///
    /// 原版口径（反编译核实）：
    ///   · 游戏里**没有**"携带容量/手数"这个数值概念；夜间出门能带走的东西 = 回店结算时
    ///     三个槽（左口袋 / 右口袋 / 背包）里的东西（`EmporiumEntry.TransferAfterhourToInv`，
    ///     EmporiumEntry.cs:1851-1873），**地面 `afterhourInventory` 里的会被直接 Expel**
    ///     （:1865-1872，返回时还会弹 `afterhour_items_lost_warning`）。所以"多两只手" =
    ///     回店时多救回两件地面上的东西。
    ///   · 「拾荒获得垃圾的概率」不在拾荒抽签里，而在战利品表权重：`ScavHelper.SpawnDumpingGroundLoot`
    ///     （ScavHelper.cs:51-60）读 `EventModifier("junk_chance")` → junkTable 权重 ×(1+n/100)。
    ///     原版周三事件就用这个旋钮（`junk_chance -50`，VanillaAfterhourEvents.cs:54）。
    ///     所以这里给 `ScavHelper.EventModifier` 打后置，只对 `junk_chance` 扣值。
    /// </summary>
    internal static class ScavDrone
    {
        /// <summary>垃圾权重修正：-50 → 垃圾表权重 ×0.5（清单 L99「概率减半」）。</summary>
        internal const int JunkWeightMod = -50;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkScavDrone);

        // ---------------------------------------------------------------- 拾荒垃圾变少
        [HarmonyPatch(typeof(ScavHelper), "EventModifier")]
        internal static class JunkChancePatch
        {
            private static void Postfix(string key, ref float __result)
            {
                if (!Active) return;
                if (key != "junk_chance") return;
                __result += JunkWeightMod;
            }
        }

        // 「多两只手」= 夜间多两个口袋（口袋#3/#4），见 ScavDronePockets.cs。

        // ---------------------------------------------------------------- 垃圾倾倒场每秒自动拾荒
        // owner 2026-12-22：「在垃圾倾倒场每秒自动执行一次拾荒，且拾荒时获得垃圾的概率减半。」
        // 挂 DumpingGroundLocation.Tick（MapUIManager.Update 每帧对 Current 调用）。
        // 走原版 ScavHelper.ScavengeDumpingGrounds()：照样消耗拾荒次数、照样有受伤判定，
        // 所以用 CanScavenge() 把关 —— 次数用完（GetScavTimeLeft() <= 0）/ 受伤了就停下，
        // 不再每秒重试。离场再进场时 _nextAt 自然过期，会重新开始。
        private static float _nextAutoAt;
        private static int _lastAutoDay = -1;

        /// <summary>地面至少还剩这么多空格才继续自动拾荒（owner 2026-12-22：快放不下就别再捡了）。</summary>
        private const int MinFreeCells = 5;

        private static bool HasRoomOnGround()
        {
            try
            {
                var inv = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.afterhourInventory : null;
                if (inv == null) return false;
                var shape = inv.inventoryShape;
                if (shape == null) return false;
                var items = inv.childItems;
                int free = 0;
                for (int y = 0; y < shape.height; y++)
                {
                    for (int x = 0; x < shape.width; x++)
                    {
                        if (shape.Get(x, y) != 0) continue;
                        bool blocked = false;
                        if (items != null)
                        {
                            for (int i = 0; i < items.Count; i++)
                            {
                                var it = items[i];
                                if (it != null && it.modifiedShape != null && it.modifiedShape.Intersects(x, y)) { blocked = true; break; }
                            }
                        }
                        if (!blocked && ++free >= MinFreeCells) return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        [HarmonyPatch(typeof(DumpingGroundLocation), nameof(DumpingGroundLocation.Tick))]
        internal static class AutoScavengePatch
        {
            private static void Postfix(DumpingGroundLocation __instance)
            {
                try
                {
                    if (!Active) return;
                    var map = MapUIManager.Instance;
                    if (map == null || map.Current == null || !(map.Current is DumpingGroundLocation)) return;
                    int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (day != _lastAutoDay) { _lastAutoDay = day; _nextAutoAt = 0f; }
                    if (Time.time < _nextAutoAt) return;
                    if (!ScavHelper.CanScavenge()) { _nextAutoAt = Time.time + 1f; return; }  // 次数用完/受伤 → 不再继续
                    // owner 2026-12-22：地面快满（空格 < 5）就别再自动捡了，免得把地面塞爆。
                    if (!HasRoomOnGround()) { _nextAutoAt = Time.time + 1f; return; }
                    _nextAutoAt = Time.time + 1f;
                    ScavHelper.ScavengeDumpingGrounds();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：自动拾荒失败 " + e.Message); }
            }
        }
    }
}
