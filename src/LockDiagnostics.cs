using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 锁/钥匙诊断（只打日志，不改任何行为）。
    ///
    /// 玩家反馈「治安卡能开医疗箱」，但原版判定链是死的，而且我们自己的代码
    /// 从来没碰过 `LOCK_ID` / `LOCK_STATUS`，也没给任何物品挂过 `onItemTargetItemFunc`：
    ///   `MiscItemDirectory.*Keycard()` 挂 `onItemTargetItemFunc` → `LockHelper.TryOpenLock(卡, 箱, "LOCK_ID_SEC")`
    ///   → `IsCurrentlyLocked(箱)`（`LOCKED_CONTAINER_TAG` + 已拥有 + `LOCK_STATUS`）
    ///   → `CanOpenLock(箱, "LOCK_ID_SEC")`：只有指挥卡（`LOCK_ID_COMMAND`）或 `GetLock(箱) == keyLockId` 才放行，
    ///     否则只响一声否定提示音。
    ///
    /// 所以「别的卡也能开」只可能是两件事：
    ///   A. 箱子其实**没锁**（`LOCK_STATUS` 为 false，看着锁着而已）；
    ///   B. 开箱动作**没走 `CanOpenLock`** —— 别的 mod 直接调了 `LockHelper.UnlockContainer`。
    /// 这里就把这两条分别打出来：
    ///   · 每次钥匙判定：`锁诊断：卡=… 箱=… 箱锁=… LOCK_STATUS=… 判定=…`
    ///   · 任何「玩家动手却没经过钥匙判定」的开锁：`锁诊断：非钥匙路径开箱 箱=…`
    ///     （原版的读档/卢的手下等路径都是 `force=true`，不在此列）
    /// </summary>
    internal static class LockDiagnostics
    {
        /// <summary>当前是否正处在「卡拖到箱子上」的钥匙判定里。</summary>
        private static bool _inTryOpenLock;

        [HarmonyPatch(typeof(LockHelper), nameof(LockHelper.TryOpenLock))]
        internal static class TryOpenLockScopePatch
        {
            private static void Prefix() { _inTryOpenLock = true; }
            private static void Postfix() { _inTryOpenLock = false; }
        }

        [HarmonyPatch(typeof(LockHelper), nameof(LockHelper.CanOpenLock))]
        internal static class CanOpenLockPatch
        {
            private static void Postfix(GameItem box, string keyLockId, ref bool __result)
            {
                try
                {
                    string boxId = box != null ? box.identifier : "null";
                    string boxLock = "?";
                    try { boxLock = box != null ? LockHelper.GetLock(box) : "?"; } catch { }
                    bool status = false;
                    try { status = box != null && box.GetTagReadonly("LOCK_STATUS").GetBool(); } catch { }

                    DiagSwitch.Log(Plugin.LogTag + " 锁诊断：卡=" + keyLockId + " 箱=" + boxId
                              + " 箱锁=" + boxLock + " LOCK_STATUS=" + status
                              + " 判定=" + (__result ? "放行" : "拒绝"));
                }
                catch { }
            }
        }

        /// <summary>
        /// 每一次「箱子真的被解锁」都留痕（含 force 值与是否来自钥匙判定）。
        /// 目的：玩家说「卡一拖箱子就开了」时，能证明到底是钥匙开的、读档/手下开的，还是有人绕过判定开的。
        /// </summary>
        [HarmonyPatch(typeof(LockHelper), nameof(LockHelper.UnlockContainer))]
        internal static class UnlockContainerPatch
        {
            private static void Prefix(GameItem item, bool force)
            {
                try
                {
                    if (item == null) return;
                    if (!item.IsTag("LOCKED_CONTAINER_TAG")) return;
                    string boxLock = "?";
                    try { boxLock = LockHelper.GetLock(item); } catch { }

                    if (force || _inTryOpenLock)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 锁诊断：箱子被解锁 箱=" + item.identifier
                                  + " 箱锁=" + boxLock
                                  + " 来源=" + (_inTryOpenLock ? "钥匙判定" : "强制(读档/手下/撬棍)"));
                    }
                    else
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 锁诊断：非钥匙路径开箱 箱=" + item.identifier
                                         + " 箱锁=" + boxLock + "（没经过 CanOpenLock，可能来自别的 mod）");
                    }
                }
                catch { }
            }
        }
    }
}
