using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 魔笛手（-2，绿；owner 2026-12-22 定稿）：每携带一只老鼠进入垃圾场，就可以额外进行一次拾荒（最多 5 次）。
    /// 垃圾场暗格可加装喂食器（DumpingFeeder.cs），解锁时带一对亚成年老鼠（一公一母）。
    ///
    /// 原版口径（反编译核实）：
    ///   · 「探索机会」= `ScavHelper.GetScavTimeLeft()` = `GetMaxScavAttempts()` − `PlayerStore.scavengingAttempts`；
    ///     垃圾场界面显示的剩余次数就是它（DumpingGroundLocation.cs:103）。
    ///     `GetMaxScavAttempts()`（ScavHelper.cs:260-286）基础 5 次，随后叠加本局修正 `EventModifier("scav_attempts")`。
    ///   · 所以**额外一次拾荒 = 把次数上限 +1**，走的就是原版自己那条式子。
    ///     （0.9.311 之前我们是在 `ScavengeDumpingGrounds` 之后偷偷再跑几次：既不进次数上限、
    ///       界面还是显示 3 次，玩家看到的就是“完全没生效”，而且每多跑一次就多吃一次受伤判定。）
    ///   · 老鼠是 `rat` 物品（HusbandryDirectory.cs:190，`ANIMAL_ITEM_TAG`）；玩家是把它装进夜间口袋
    ///     /地面 /背包带进垃圾场的，所以要在**夜间那份容器**里数，不是店里主物品栏。
    /// </summary>
    internal static class MagicianPiper
    {
        /// <summary>最多额外加几次（防止有人塞一车老鼠把次数刷爆）。</summary>
        internal const int MaxExtra = 5;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMagicianPiper);

        private static int _cachedFrame = -1;
        private static int _cachedRats;
        private static int _loggedRats = -1;

        /// <summary>
        /// 数「**真的带进垃圾场**的老鼠」。
        ///
        /// 只数夜间那几格容器里的东西：地面 `afterhourInventory`、口袋1 / 口袋2、背包，
        /// 以及拾荒无人机多出来的口袋#3 / #4。
        /// 之前是整棵 `afterhourWindow` 遍历 + `GetAllAfterhourOwnedItems()` 取最大，
        /// 玩家反馈「没带的老鼠也被算进去了」——那种整树遍历会把挂在窗口图上的其它东西一起数进来。
        /// 现在改成**逐格点名**，店里主物品栏 / 柜台 / 展示柜里的老鼠一律不算。
        /// </summary>
        private static int CountCarriedRats()
        {
            if (_cachedFrame == Time.frameCount) return _cachedRats;
            _cachedFrame = Time.frameCount;
            int n = 0;
            var ids = new List<string>();
            var seen = new List<GameItem>();
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) { _cachedRats = 0; return 0; }

                var containers = new List<GraphNodeStorage>();
                if (entry.afterhourInventory != null) containers.Add(entry.afterhourInventory);
                if (entry.afterhourPocketSlotInvLeft != null) containers.Add(entry.afterhourPocketSlotInvLeft);
                if (entry.afterhourPocketSlotInvRight != null) containers.Add(entry.afterhourPocketSlotInvRight);
                if (entry.afterhourPocketSlotInvBackpack != null) containers.Add(entry.afterhourPocketSlotInvBackpack);
                if (ScavDronePockets.Active)
                {
                    if (ScavDronePockets.ExtraPocket3 != null) containers.Add(ScavDronePockets.ExtraPocket3);
                    if (ScavDronePockets.ExtraPocket4 != null) containers.Add(ScavDronePockets.ExtraPocket4);
                }

                foreach (var c in containers)
                {
                    List<GameItem> items = null;
                    try { items = GraphUtils.FindAllChildrenType<GameItem>(c); } catch { }
                    if (items == null) continue;
                    foreach (var it in items)
                    {
                        if (it == null) continue;
                        string id = "";
                        try { id = it.identifier ?? ""; } catch { }
                        // 老鼠是单件物品 id "rat"（HusbandryDirectory.cs:15/188，ANIMAL_ITEM_TAG）。
                        // 以前用 IndexOf("rat") 会把任何 id 带 "rat" 字样（如 mouse_trap、别的 mod 物）也数进去。
                        if (id != "rat") continue;
                        // 玩家「猪皮」2026-11-14 报：「魔笛手对老鼠尸体也生效，带着两格的尸体就能多摸一次」。
                        // 尸体带 ANIMAL_IS_DEAD_TAG（HusbandryHelper.IsAnimalDead）→ 笛子只对**活老鼠**生效，尸体不算。
                        bool dead = false;
                        try { dead = HusbandryHelper.IsAnimalDead(it); } catch { }
                        if (dead) continue;
                        // 同一个容器图里可能重复返回，按引用去重
                        bool dup = false;
                        foreach (var v in seen) if (object.ReferenceEquals(v, it)) { dup = true; break; }
                        if (dup) continue;
                        seen.Add(it);
                        n++;
                        ids.Add(id);
                    }
                }

                if (n > 0 && _loggedRats != n)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 魔笛手：带进垃圾场的老鼠 " + n + " 只（" + string.Join(",", ids.ToArray()) + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魔笛手：数老鼠失败 " + e.Message);
            }
            _cachedRats = n;
            return n;
        }

        [HarmonyPatch(typeof(ScavHelper), nameof(ScavHelper.GetMaxScavAttempts))]
        internal static class MaxAttemptsPatch
        {
            private static void Postfix(ref int __result)
            {
                if (!Active) return;
                try
                {
                    // 残疾等情况下原版直接给 0（一次都不许搜），老鼠不该把次数救回来
                    if (__result <= 0) return;
                    int rats = CountCarriedRats();
                    if (rats <= 0) return;
                    int extra = Math.Min(rats, MaxExtra);
                    __result += extra;
                    if (_loggedRats != rats)
                    {
                        _loggedRats = rats;
                        DiagSwitch.Log(Plugin.LogTag + " 魔笛手：带着 " + rats + " 只老鼠 → 本次拾荒额外 +" + extra + " 次");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 魔笛手：加拾荒次数失败 " + e.Message);
                }
            }
        }
    }
}
