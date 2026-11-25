using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 电话「卡在通话中、没有可点的文本选项」兜底（玩家「日」2026-11-24 报的成龙档故障）。
    ///
    /// 反编译 `PhoneUIManager` 的打电话流程（PhoneUIManager.cs:70-95 / 140-260）：
    ///   · `StartCalling()`：`phoneCalling.Play()`、`isCalling = true`、`callingTimer = 0`、
    ///     `callTimerRoll = RNG.GetRandomIntExculsive(1, 6)`（1~5 秒），状态文案 = `ui_phone_calling`；
    ///   · `Update()`：响够了就 `phoneCalling.Stop()`、`isCalling = false`、`HandleCall(currentNumber)`；
    ///   · `HandleCall()` → 号码存在 → `StartPhoneDialogSequence()`：
    ///     `sequenceTimer = 1.5f`、状态文案改成 **`ui_phone_in_call`（通话中）**；
    ///   · `Update()` 再等 1.5 秒 → `StartPhoneDialog(currentNumber)`：
    ///       - 号码不在 `PhoneClientDict` 里 → 只打一行 `A number that should exist is not found` 就 `return`；
    ///       - `GetCallDialog()` 返回 null 时什么都不做（`isTalking` 一直是 false）。
    ///   这两种情况下**状态文案已经停在"通话中"**、又没有对话框 → 玩家看到的就是
    ///   「铃声结束后一直在通话中，但没有文本选项可点」。
    ///
    /// 我们自己的电话相关补丁（成龙铃声/响铃时长、前助理冷却、稳定合作屏蔽、话费节俭文案）
    /// 只要在任意一环返回了 null / 提前 return，都会走到这个死角。
    /// 与其猜是哪一环，这里做一个**与成因无关**的兜底：`StartPhoneDialog` 之后如果
    /// `isTalking` 仍然是 false（说明对话框没起来），就把通话界面释放掉（`OnPhoneDialogEnd(false)`），
    /// 并在日志里写下号码，下一次玩家反馈能直接看出是哪个号码、哪一环没起来。
    /// </summary>
    internal static class PhoneUnstick
    {
        [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StartPhoneDialog))]
        internal static class UnstickPatch
        {
            private static System.Reflection.FieldInfo _isTalking;

            private static void Postfix(PhoneUIManager __instance, long currentNumber)
            {
                if (__instance == null) return;
                try
                {
                    if (_isTalking == null)
                        _isTalking = AccessTools.Field(typeof(PhoneUIManager), "isTalking");
                    if (_isTalking == null) return;

                    bool talking = false;
                    try { talking = (bool)_isTalking.GetValue(__instance); } catch { }
                    if (talking) return;      // 正常进入对话

                    bool hasNumber = false;
                    try { hasNumber = PlayerStore.Instance != null && PlayerStore.Instance.PhoneClientDict != null
                                       && PlayerStore.Instance.PhoneClientDict.ContainsKey(currentNumber); } catch { }

                    Debug.LogWarning(Plugin.LogTag + " 电话兜底：拨 " + currentNumber
                                     + (hasNumber ? " 对话框没起来（GetCallDialog 返回 null？）" : " 号码不在电话簿里")
                                     + " → 释放通话界面，避免卡在「通话中」且没有选项");
                    try { __instance.OnPhoneDialogEnd(false); } catch { }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 电话兜底失败 " + e.Message);
                }
            }
        }
    }
}
