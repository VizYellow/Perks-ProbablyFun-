using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>垃圾桶名字/描述：两个垃圾桶类特质下整句替换（owner 定稿文案）。</summary>
    internal static class TrashcanText
    {
        private const string KeyName = "item_trashcan_name";
        private const string KeyDesc = "item_trashcan_desc";

        // ⚠ 这两个属性挂在本地化热路径上（每次 GetLocalizedItem 都会问一次），
        //   启动早期 `PlayerStore.Instance` 还没建好时 `Has()` 会抛 NRE —— 必须自己吞掉，
        //   否则每条本地化查询都打一行警告（玩家「旺仔小牛仔」2026-11-18：刷了 4 万次后崩溃）。
        internal static bool NoTrash
        {
            get { try { return StartingOptions.Has(StartingOptions.PerkNoTrash); } catch { return false; } }
        }
        internal static bool OnDump
        {
            get { try { return StartingOptions.Has(StartingOptions.PerkOnDump); } catch { return false; } }
        }

        /// <summary>这条警告只打一次：热路径上重复打印曾经把日志撑到 4 万条。</summary>
        private static bool _loggedError;

        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetLocalizedItem))]
        internal static class LocalizedItemPatch
        {
            private static bool Prefix(string key, ref string __result)
            {
                try
                {
                    if (string.IsNullOrEmpty(key)) return true;
                    if (key == KeyName && NoTrash)
                    {
                        __result = Txt.Get("dsp_trashcan_name_notrash");
                        return false;
                    }
                    if (key == KeyDesc)
                    {
                        if (NoTrash) { __result = Txt.Get("dsp_trashcan_desc_notrash"); return false; }
                        if (OnDump)  { __result = Txt.Get("dsp_trashcan_desc_ondump"); return false; }
                    }
                }
                catch (Exception e)
                {
                    if (!_loggedError)
                    {
                        _loggedError = true;
                        Debug.LogWarning(Plugin.LogTag + " 垃圾桶文案替换失败（只报一次）"
                                         + e.GetType().Name + "：" + e.Message);
                    }
                }
                return true;
            }
        }

        /// <summary>开局/读档后直接覆写场景里那个垃圾桶实例（构造时机不确定时兜底）。</summary>
        internal static void Refresh()
        {
            try
            {
                if (!NoTrash && !OnDump) return;
                var can = EmporiumEntry.Instance?.trashcan;
                if (can == null) { DiagSwitch.Warn(Plugin.LogTag + " 垃圾桶文案：拿不到实例"); return; }

                if (NoTrash)
                {
                    can.name = Txt.Get("dsp_trashcan_name_notrash");
                    can.shortDescription = Txt.Get("dsp_trashcan_desc_notrash");
                }
                else
                {
                    can.shortDescription = Txt.Get("dsp_trashcan_desc_ondump");
                }
                DiagSwitch.Log(Plugin.LogTag + " 垃圾桶文案：已覆写实例（" + can.name + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 垃圾桶文案覆写失败 " + e.Message); }
        }
    }
}
