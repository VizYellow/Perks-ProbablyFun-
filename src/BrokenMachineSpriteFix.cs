using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 原版缺图兜底：经销商「废料拆解工」（machine_scrapper）上门卖的三种「已损毁机器」，
    /// 工厂里写的是 `Items/items_broken_machine` 图集 + `broken_alarm` / `broken_furnace` /
    /// `broken_moisture_farm` 三个图名；实测当前游戏 1.0.2.1 的该图集里**没有这三张图**
    /// （`RenderHandler.LoadFromAtlas` 取不到 → 回退 `unknown` 问号图，玩家看到「卖的东西是问号」）。
    ///
    /// 这里只做表现层兜底：工厂后置里若原图名加载不到，就换成同机器「停机态」的现成图
    /// （`alarm_system_r` / `furnace` / `moisture_farm_r`，都是 `MachineAlarm`/`MachineFurnace`/
    /// `MachineMoistureFarm` 自己用的正常图），语义上就是「已损毁/停机的机器」。不改 id、不改存档、
    /// 不影响价格与拆解逻辑。
    ///
    /// 来源：dump `PreBuiltItemHelper.cs:1870/1883/1931`、`RenderHandler.cs:370-381`。
    /// </summary>
    internal static class BrokenMachineSpriteFix
    {
        private const string BrokenAtlas = "Items/items_broken_machine";

        private static bool Missing(string spriteName)
        {
            try { return RenderHandler.TryLoadFromAtlas(BrokenAtlas, spriteName) == null; }
            catch { return false; }
        }

        [HarmonyPatch(typeof(PreBuiltItemHelper), nameof(PreBuiltItemHelper.CreateBrokenAlarm))]
        internal static class BrokenAlarmPatch
        {
            private static void Postfix(GameItem __result)
            {
                try
                {
                    if (__result == null || !Missing("broken_alarm")) return;
                    __result.SetSpriteAndShape("Items/items_tool", "alarm_system_r");
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PreBuiltItemHelper), nameof(PreBuiltItemHelper.CreateBrokenFurnace))]
        internal static class BrokenFurnacePatch
        {
            private static void Postfix(GameItem __result)
            {
                try
                {
                    if (__result == null || !Missing("broken_furnace")) return;
                    __result.SetSpriteAndShape("Items/items_tool2", "furnace");
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PreBuiltItemHelper), nameof(PreBuiltItemHelper.CreateBrokenBrokenMoistureFarm))]
        internal static class BrokenMoistureFarmPatch
        {
            private static void Postfix(GameItem __result)
            {
                try
                {
                    if (__result == null || !Missing("broken_moisture_farm")) return;
                    __result.SetSpriteAndShape("Items/items_tool", "moisture_farm_r");
                }
                catch { }
            }
        }
    }
}
