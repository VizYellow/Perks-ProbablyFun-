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
        //   · owner 2026-12-23：**只搬压好的废料块**——块进手上（口袋1/2 + #3/#4），放不下退夜间背包；其它战利品留在地面；
        //     以前「容器/≥6 格先放手上、小件放包里」的分流已整段删除。
        // 挂 DumpingGroundLocation.Tick（MapUIManager.Update 每帧对 Current 调用）。
        private const float DefaultAutoInterval = 5f;
        private static float _nextAutoAt;
        private static int _lastAutoDay = -1;

        /// <summary>
        /// 2026-12-22 玩家反馈（29121821 / 猪皮 / farmerdark25 / 粉红战车）：
        /// 自动拾荒节奏没法调、而且会自己反复触发。这里给两个设置：
        ///   · 开关（默认开）：关掉后无人机什么都不做（连压块也不做）；
        ///   · 间隔（1~30 秒，默认 5 秒）：落盘在 SaveFiles 索引，跨存档生效。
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
            try { _autoOn = Persist.LoadString(AutoOnKey, "0") != "0"; } catch { _autoOn = true; }
            try
            {
                int n;
                if (int.TryParse(Persist.LoadString(IntervalKey, "5"), out n))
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

        /// <summary>
        /// 先把可压材料压成块——owner 2026-12-22：「一定要先对搞出来的物品实行压块，然后再放到兜里去」；
        /// 「一旦一个能压块的物品在背包、手上还有垃圾场的地面上加起来大于等于两个，那就要压块了」。
        /// 口径：只统计地面 afterhourInventory 里的可压散件（手上/背包不参与），
        /// 同种累计 ≥2 才压；压块走 MaterialCompactorHelper.TryPackUnitInto（拆解机 PlaceMaterial 同一套，
        /// 会和已有同种块合并）。压出的块放到手上/背包（owner 2026-12-23：只有废料块可以进包/进手，其它战利品留在地面）。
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
        /// 2026-12-23 owner：无人机**只**把「压出来的废料块」放进手上（口袋1/2 + 口袋#3/#4），
        /// 手上放不下再退到夜间背包；其它战利品一律留在地面，绝不进包/进手。
        /// （玩家 412938035 报的「垃圾场储物箱被吸进口袋占柜台」就是这条界限要守住的原因。）
        /// </summary>
        private static void PlaceBlocksToHandsOrBag()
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
                    if (it == null || IsProtectedLoot(it)) continue;
                    bool isBlock = false;
                    try { isBlock = MaterialCompactorHelper.KindOfCompacted(it) != null; } catch { }
                    if (isBlock) blocks.Add(it);
                }
                if (blocks.Count == 0) return;

                var hands = Hands();
                var backpack = entry.afterhourPocketSlotInvBackpack;
                for (int i = 0; i < blocks.Count; i++)
                {
                    var it = blocks[i];
                    bool placed = false;
                    try { bag.Expel(it); } catch { }
                    for (int h = 0; h < hands.Count && !placed; h++)
                    {
                        try
                        {
                            var inv = hands[h];
                            if (inv == null || inv.childItems == null || inv.childItems.Count > 0) continue;   // 一格一件
                            int left = GraphUtils.TryAcceptAll(inv, it);
                            if (left == 0 && it.parentInventory != null) placed = true;
                        }
                        catch { }
                    }
                    if (!placed && backpack != null)
                    {
                        try
                        {
                            int left = GraphUtils.TryAcceptAll(backpack, it);
                            if (left == 0 && it.parentInventory != null) placed = true;
                        }
                        catch { }
                    }
                    if (!placed)
                    {
                        try { GraphUtils.TryAcceptAll(bag, it); } catch { }   // 都放不下：留在地面
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：废料块放手上失败 " + e.Message); }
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

        /// <summary>
        /// 2026-12-22 玩家「粉红战车」：拾荒无人机曾把「隐匿储藏处」塞进手里（不可移动；拿回家会随存档走）。
        /// 判据用原版三个：储藏处本体、藏在储藏处里的东西、以及任何 display-only（不可交互/不可移动）物品。
        /// 三者任一命中都不参与压块，也不会被「废料块搬运」带走。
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
                    // owner 2026-12-23：只压块 + 把废料块放手上/背包；其它战利品不碰。
                    CompactFirst();
                    PlaceBlocksToHandsOrBag();
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：自动拾荒失败 " + e.Message); }
            }
        }
    }
}
