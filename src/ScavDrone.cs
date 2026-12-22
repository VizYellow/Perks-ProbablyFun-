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

        /// <summary>地面至少还剩这么多空格才继续自动拾荒（owner 2026-12-22：16 格及以下就停，别再把地面塞爆）。
        /// 判定用「>= 17 才继续」= 剩余空格 ≤16 时停止。</summary>
        private const int MinFreeCells = 17;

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

                    // 2026-12-22 猪皮：「无人机的压缩会先把能压的材料放到口袋再开始压缩」——
                    // 可压材料（junk/废金属/电子件…）不能一上来就按「≥6 格」进口袋，要先留在
                    // 背包/地面等压块；真压成块之后（块 >6 格）再走下面的手上分流。
                    MaterialCompactorHelper.Kind kind = null;
                    try { kind = MaterialCompactorHelper.KindOfMaterial(it.identifier); } catch { }
                    if (kind != null)
                    {
                        try { if (MaterialCompactorHelper.IsPackable(kind, it)) { TryPlaceInBackpack(it); continue; } } catch { }
                    }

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

        /// <summary>把可压散件放进「背包」槽（3×3，一格一件）；背包已占用就留在原地，等凑够两个再压。</summary>
        private static bool TryPlaceInBackpack(GameItem item)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var bagSlot = entry != null ? entry.afterhourPocketSlotInvBackpack : null;
                if (bagSlot == null || item == null) return false;
                if (bagSlot.childItems != null && bagSlot.childItems.Count > 0) return false;
                var bag = entry.afterhourInventory;
                if (bag != null && ReferenceEquals(item.parentInventory, bag))
                {
                    try { bag.Expel(item); } catch { return false; }
                }
                int left = GraphUtils.TryAcceptAll(bagSlot, item);
                if (left == 0 && item.parentInventory != null) return true;
                if (bag != null && item.parentInventory == null) GraphUtils.TryAcceptAll(bag, item);
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 先把可压材料压成块——owner 2026-12-22：「一定要先对搞出来的物品实行压块，然后再放到兜里去」；
        /// 「一旦一个能压块的物品在背包、手上还有垃圾场的地面上加起来大于等于两个，那就要压块了」。
        /// 口径：按材料 Kind 统计「地面 afterhourInventory + 手上口袋 + 背包槽」里的可压散件，
        /// 同种累计 ≥2 才压；压块走 MaterialCompactorHelper.TryPackUnitInto（拆解机 PlaceMaterial 同一套，
        /// 会和已有同种块合并），方块先落进地面，随后 RouteNewLoot 按「≥6 格优先放手上」分到手里。
        /// </summary>
        private static void CompactFirst()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var bag = entry != null ? entry.afterhourInventory : null;
                if (bag == null) return;

                var byKind = new Dictionary<string, List<GameItem>>();
                var kinds = new Dictionary<string, MaterialCompactorHelper.Kind>();

                GatherPackable(bag, byKind, kinds);
                var hands = Hands();
                for (int i = 0; i < hands.Count; i++) GatherPackable(hands[i], byKind, kinds);
                try { if (entry.afterhourPocketSlotInvBackpack != null) GatherPackable(entry.afterhourPocketSlotInvBackpack, byKind, kinds); } catch { }

                foreach (var kv in byKind)
                {
                    var list = kv.Value;
                    if (list == null || list.Count < 2) continue;      // 同种不足两个不压
                    var kind = kinds.ContainsKey(kv.Key) ? kinds[kv.Key] : null;
                    if (kind == null) continue;
                    for (int i = 0; i < list.Count; i++) CompactOne(bag, kind, list[i]);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：压块失败 " + e.Message); }
        }

        private static void GatherPackable(GameInventory inv, Dictionary<string, List<GameItem>> byKind,
                                           Dictionary<string, MaterialCompactorHelper.Kind> kinds)
        {
            if (inv == null || inv.childItems == null) return;
            for (int i = 0; i < inv.childItems.Count; i++)
            {
                var it = inv.childItems[i];
                if (it == null) continue;
                MaterialCompactorHelper.Kind kind = null;
                try { kind = MaterialCompactorHelper.KindOfMaterial(it.identifier); } catch { }
                if (kind == null) continue;
                try { if (!MaterialCompactorHelper.IsPackable(kind, it)) continue; } catch { continue; }
                if (!byKind.ContainsKey(kind.materialId)) byKind[kind.materialId] = new List<GameItem>();
                byKind[kind.materialId].Add(it);
                kinds[kind.materialId] = kind;
            }
        }

        private static void CompactOne(GameGridInventory bag, MaterialCompactorHelper.Kind kind, GameItem it)
        {
            try
            {
                if (it == null || bag == null) return;
                long value = 0;
                try { value = it.unitValue; } catch { }

                // 先把它挪到地面（手/背包里的要先 Expel），再走原版压块合并
                bool fromBag = false;
                try { fromBag = ReferenceEquals(it.parentInventory, bag); } catch { }
                if (!fromBag)
                {
                    try { if (it.parentInventory != null) it.parentInventory.Expel(it); } catch { }
                }
                bool packed = false;
                try { packed = MaterialCompactorHelper.TryPackUnitInto(bag, kind, value); } catch { }
                if (!packed)
                {
                    // 压不进去（地面没空 3×3）：放回地面，下次再压
                    try { if (!fromBag) GraphUtils.TryAcceptAll(bag, it); } catch { }
                    return;
                }
                try { if (it.parentInventory != null) it.parentInventory.Expel(it); } catch { }
                try { it.Destroy(); } catch { }
            }
            catch { }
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
                    // owner 2026-12-22：**先压块、再分流**（以前先分流到手里，压块只扫地面，手里的材料就漏了）。
                    CompactFirst();
                    RouteNewLoot(before);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：自动拾荒失败 " + e.Message); }
            }
        }
    }
}
