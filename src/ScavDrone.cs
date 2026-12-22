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
        private const float DefaultAutoInterval = 3f;
        private static float _nextAutoAt;
        private static int _lastAutoDay = -1;

        /// <summary>
        /// 2026-12-22 玩家反馈（29121821 / 猪皮 / farmerdark25 / 粉红战车）：
        /// 自动拾荒节奏没法调、而且会自己反复触发。这里给两个设置：
        ///   · 开关（默认开）：关掉后无人机什么都不做（连压块也不做）；
        ///   · 间隔（1~30 秒，默认 3 秒）：落盘在 SaveFiles 索引，跨存档生效。
        /// </summary>
        internal const string AutoOnKey = "dsp_scav_drone_auto";
        internal const string IntervalKey = "dsp_scav_drone_interval";

        private static bool _autoLoaded;
        private static bool _autoOn = true;
        private static float _interval = DefaultAutoInterval;

        internal static bool AutoOn
        {
            get { EnsureAutoLoaded(); return _autoOn; }
        }

        internal static float Interval
        {
            get { EnsureAutoLoaded(); return _interval; }
        }

        private static void EnsureAutoLoaded()
        {
            if (_autoLoaded) return;
            _autoLoaded = true;
            try { _autoOn = Persist.LoadString(AutoOnKey, "1") != "0"; } catch { _autoOn = true; }
            try
            {
                int n;
                if (int.TryParse(Persist.LoadString(IntervalKey, "3"), out n))
                    _interval = Mathf.Clamp(n, 1, 30);
            }
            catch { _interval = DefaultAutoInterval; }
        }

        internal static void SetAutoOn(bool on)
        {
            EnsureAutoLoaded();
            _autoOn = on;
            try { Persist.SaveString(AutoOnKey, on ? "1" : "0"); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 设置：拾荒无人机自动拾荒 = " + (on ? "开" : "关"));
        }

        internal static void SetInterval(float seconds)
        {
            EnsureAutoLoaded();
            int n = Mathf.Clamp(Mathf.RoundToInt(seconds), 1, 30);
            _interval = n;
            try { Persist.SaveString(IntervalKey, n.ToString()); } catch { }
            _nextAutoAt = 0f;   // 立即按新间隔重算
            DiagSwitch.Log(Plugin.LogTag + " 设置：拾荒无人机间隔 = " + n + " 秒");
        }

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

        // 2026-12-22 owner：**删除「把战利品自动放手上/放包里」的整套逻辑**。
        // 这套分流会碰到各种不可移动/场景容器（玩家「粉红战车」报的「隐匿储藏处被塞进手里」），
        // 产生的边界问题比收益多得多。现在无人机只做两件事：自动拾荒 + 压块；压好的块才放手上。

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
            // 只搬「压好的块」；战利品/容器一律不碰（2026-12-22 owner 口径）。
            bool isBlock = false;
            try { isBlock = MaterialCompactorHelper.KindOfCompacted(item) != null; } catch { }
            if (!isBlock) return false;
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

        /// <summary>战利品分流：容器 / ≥6 格 / 压好的块 去手上（口袋1/2 + #3/#4），其余小件留在地面。
        /// 2026-12-22 owner：只保留「压好的块放手上」，其余分流逻辑整段删除。</summary>
        private static void PlaceBlocksInHands()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var bag = entry != null ? entry.afterhourInventory : null;
                if (bag == null || bag.childItems == null) return;
                var blocks = new List<GameItem>();
                for (int i = 0; i < bag.childItems.Count; i++)
                {
                    var it = bag.childItems[i];
                    if (it == null) continue;
                    if (IsProtectedLoot(it)) continue;
                    bool block = false;
                    try { block = MaterialCompactorHelper.KindOfCompacted(it) != null; } catch { }
                    if (block) blocks.Add(it);
                }
                for (int i = 0; i < blocks.Count; i++)
                {
                    var it = blocks[i];
                    try { bag.Expel(it); } catch { continue; }
                    if (!TryPlaceInHands(it))
                    {
                        try { GraphUtils.TryAcceptAll(bag, it); } catch { }   // 手上满了就留在地面
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：压块放手上失败 " + e.Message); }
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

                // 2026-12-22 owner：只对**地面**的可压材料做压块；手上/背包不参与（避免把玩家手上的东西吞掉）。
                GatherPackable(bag, byKind, kinds);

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
                if (IsProtectedLoot(it)) continue;      // 同上：储藏处本体/内容物不参与压块
                MaterialCompactorHelper.Kind kind = null;
                try { kind = MaterialCompactorHelper.KindOfMaterial(it.identifier); } catch { }
                if (kind == null) continue;
                try { if (!MaterialCompactorHelper.IsPackable(kind, it)) continue; } catch { continue; }
                if (!byKind.ContainsKey(kind.materialId)) byKind[kind.materialId] = new List<GameItem>();
                byKind[kind.materialId].Add(it);
                kinds[kind.materialId] = kind;
            }
        }

        /// <summary>
        /// 2026-12-22 玩家「粉红战车」：拾荒无人机把「隐匿储藏处」塞进手里（不可移动；拿回家会随存档走）。
        /// 判据用原版三个：储藏处本体、藏在储藏处里的东西、以及任何 display-only（不可交互/不可移动）物品。
        /// 三者任一命中都不参与「地面 → 手上」的分流与压块。
        /// </summary>
        private static bool IsProtectedLoot(GameItem it)
        {
            try
            {
                if (it == null) return true;
                if (HiddenStashHelper.IsStash(it)) return true;
                if (HiddenStashHelper.IsInStash(it)) return true;
                if (GeneralHelper.IsDisplayOnly(it)) return true;
            }
            catch { }
            return false;
        }

        private static void CompactOne(GameGridInventory bag, MaterialCompactorHelper.Kind kind, GameItem it)
        {
            try
            {
                if (it == null || bag == null) return;
                long value = 0;
                try { value = it.unitValue; } catch { }

                // 先把它从所在容器（地面/手/背包）拿出来，再走原版压块合并。
                // ⚠ 一律 Expel（包括本来就在地面的）：原版 HasFreeBlock 不会排除材料自身占的 3×3，
                //   地面接近满时会「假性判没空间」；先腾出它自己那一块再量就正常了。失败会放回地面。
                try { if (it.parentInventory != null) it.parentInventory.Expel(it); } catch { }
                bool packed = false;
                try { packed = MaterialCompactorHelper.TryPackUnitInto(bag, kind, value); } catch { }
                if (!packed)
                {
                    try { GraphUtils.TryAcceptAll(bag, it); } catch { }   // 压不进去：放回地面，下次再压
                    return;
                }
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
                    if (!AutoOn) return;                       // 玩家关掉了自动拾荒
                    var map = MapUIManager.Instance;
                    if (map == null || map.Current == null || !(map.Current is DumpingGroundLocation)) return;
                    int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (day != _lastAutoDay) { _lastAutoDay = day; _nextAutoAt = 0f; }
                    if (Time.time < _nextAutoAt) return;
                    float interval = Interval;
                    if (!ScavHelper.CanScavenge()) { _nextAutoAt = Time.time + interval; return; }  // 次数用完/受伤 → 不再继续
                    // 地面空格 ≤16 就别再自动捡了（owner 2026-12-22：16 格及以下停止）。
                    if (!HasRoomOnGround()) { _nextAutoAt = Time.time + interval; return; }
                    _nextAutoAt = Time.time + interval;

                    ScavHelper.ScavengeDumpingGrounds();
                    // owner 2026-12-22：只压块；压好的块直接放手上（分流逻辑已整段删除）。
                    CompactFirst();
                    PlaceBlocksInHands();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：自动拾荒失败 " + e.Message); }
            }
        }
    }
}
