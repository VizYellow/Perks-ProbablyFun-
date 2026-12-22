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

        // ---------------------------------------------------------------- 垃圾倾倒场每 3 秒自动拾荒 + 压块
        // owner 2026-12-22：「在垃圾倾倒场每3秒自动执行一次拾荒并压块，且拾荒时获得垃圾的概率减半。」
        //   · 压块 = 原版三台压块机（废金属/垃圾、电子件/螺丝、线缆/3D 打印）的效果一起拉进来，
        //     用 MaterialCompactorHelper.KindOfMaterial + TryPackUnitInto（拆解机 PlaceMaterial 的同一套），
        //     压出来的块统一放进夜间背包（afterhourInventory），并且和已有的同种块合并。
        //   · 拿到的物品按 owner 口径分流：容器 / ≥6 格的先去「手」（口袋1/2 + 无人机的口袋#3/#4），
        //     其余小件留在背包；手上放不下就退回背包。
        // 挂 DumpingGroundLocation.Tick（MapUIManager.Update 每帧对 Current 调用）。
        private const float AutoInterval = 3f;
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

        private static HashSet<GameItem> SnapshotBag()
        {
            var set = new HashSet<GameItem>();
            try
            {
                var bag = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.afterhourInventory : null;
                if (bag != null && bag.childItems != null)
                    for (int i = 0; i < bag.childItems.Count; i++) { var it = bag.childItems[i]; if (it != null) set.Add(it); }
            }
            catch { }
            return set;
        }

        private static List<GameInventory> Hands()
        {
            var list = new List<GameInventory>();
            try
            {
                var e = EmporiumEntry.Instance;
                if (e != null)
                {
                    if (e.afterhourPocketSlotInvLeft != null) list.Add(e.afterhourPocketSlotInvLeft);
                    if (e.afterhourPocketSlotInvRight != null) list.Add(e.afterhourPocketSlotInvRight);
                }
                if (ScavDronePockets.ExtraPocket3 != null) list.Add(ScavDronePockets.ExtraPocket3);
                if (ScavDronePockets.ExtraPocket4 != null) list.Add(ScavDronePockets.ExtraPocket4);
            }
            catch { }
            return list;
        }

        private static bool TryPlaceInHands(GameItem item)
        {
            var hands = Hands();
            for (int i = 0; i < hands.Count; i++)
            {
                try
                {
                    var h = hands[i];
                    if (h == null || h.childItems == null || h.childItems.Count > 0) continue;   // 口袋一格只放一件
                    int left = GraphUtils.TryAcceptAll(h, item);
                    if (left == 0 && item.parentInventory != null) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>新捡到的物品分流：容器 / ≥6 格的先去手上（口袋1/2 + #3/#4），其余小件留在背包。</summary>
        private static void RouteNewLoot(HashSet<GameItem> before)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var bag = entry != null ? entry.afterhourInventory : null;
                if (bag == null || before == null || bag.childItems == null) return;
                var newOnes = new List<GameItem>();
                for (int i = 0; i < bag.childItems.Count; i++)
                {
                    var it = bag.childItems[i];
                    if (it != null && !before.Contains(it)) newOnes.Add(it);
                }
                for (int i = 0; i < newOnes.Count; i++)
                {
                    var it = newOnes[i];
                    bool large = false;
                    try { large = it.contentWindow != null || it.GetItemSize() >= 6; } catch { }
                    if (!large) continue;                       // 小件就留在背包里
                    try { bag.Expel(it); } catch { continue; }  // 先从背包拿出来再试着放手上
                    if (!TryPlaceInHands(it))
                    {
                        try { GraphUtils.TryAcceptAll(bag, it); } catch { }   // 手上满了就退回背包
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：分配战利品失败 " + e.Message); }
        }

        /// <summary>把背包里可压的材料压成块（三台压块机的 Kind 全上），压出的块进背包并和已有块合并。</summary>
        private static void CompactBag()
        {
            try
            {
                var bag = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.afterhourInventory : null;
                if (bag == null || bag.childItems == null) return;
                var items = new List<GameItem>(bag.childItems);
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    MaterialCompactorHelper.Kind kind = null;
                    try { kind = MaterialCompactorHelper.KindOfMaterial(it.identifier); } catch { }
                    if (kind == null) continue;
                    try { if (!MaterialCompactorHelper.IsPackable(kind, it)) continue; } catch { continue; }
                    long value = 0;
                    try { value = it.unitValue; } catch { }
                    bool packed = false;
                    try { packed = MaterialCompactorHelper.TryPackUnitInto(bag, kind, value); } catch { }
                    if (!packed) continue;
                    try { bag.Expel(it); } catch { }
                    try { it.Destroy(); } catch { }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：压块失败 " + e.Message); }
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
                    if (!ScavHelper.CanScavenge()) { _nextAutoAt = Time.time + AutoInterval; return; }  // 次数用完/受伤 → 不再继续
                    // 背包快满（空格 < 5）就别再自动捡了，免得把背包/地面塞爆。
                    if (!HasRoomOnGround()) { _nextAutoAt = Time.time + AutoInterval; return; }
                    _nextAutoAt = Time.time + AutoInterval;

                    var before = SnapshotBag();
                    ScavHelper.ScavengeDumpingGrounds();
                    RouteNewLoot(before);
                    CompactBag();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：自动拾荒失败 " + e.Message); }
            }
        }
    }
}
