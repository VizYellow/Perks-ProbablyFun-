using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 随叫随到（-1，负面/红框）—— owner 2026-11-25 规格。
    ///
    /// 游戏描述（只保留这两句；括号里那句是实现说明，**不进游戏文案**）：
    ///   「所有联系人会立刻上门。联系人的冷却减少一天。」
    ///
    /// 两条机制（入口都已反编译核实）：
    ///
    /// ① **冷却 -1 天** → `StorePhoneClient.UseService()`（StorePhoneClient.cs:108-112）。
    ///    那是唯一「设置冷却」的地方：`phoneState = Cooldown; currentCooldown = cooldownDuration;`
    ///    我们在这里 Postfix 再减 1（下限 0）。这样对所有联系人**统一生效**，
    ///    而且不影响每日 tick（`OnNewDay()` :127-138 照常递减并在归零时切回 Regular）。
    ///
    /// ② **立刻上门** → `PlayerStore.QueueFuturClient(string id, int day)`（PlayerStore.cs:1395-1412）。
    ///    原版电话对话框一律 `QueueFuturClient(联系人 id, 1)`（排到明天），它只把 id 压进
    ///    `futurStoreClientIdQueue`，由 `HandleFutureClientQueue`（:1414）每天递减。
    ///    我们在 Prefix 里把它截下来：**当场上人**，然后 `return false` 不进队列。
    ///    造客户走原版工厂表 `StoreClientListDict.storeClientDict[id]()`（public 静态字典，
    ///    `StoreClientListDict.cs:7`），上人走 `storeClientManager.AddClient(client)`
    ///    （`PlayerStore.storeClientManager` 是 public 字段，PlayerStore.cs:114）。
    ///    当前有顾客时，先 `DismissCurrentClient(callNextWhenPossible: false)`（:1627）把人赶走
    ///    （跟原版「举报改造体」那条路同一个用法，见 PlayerStore.cs:3490），
    ///    再播一句「别挡道。」（`StoreUIManager.Notify`，owner 允许的降级方案）。
    ///
    /// 只接管「电话联系人」：用 `PhoneClientDict` 里每条联系人的 `alias` 白名单判定
    /// （`StorePhoneClient.cs:58` + 原版 `IsPhoneClientAtStore` :95-106 就是这套口径），
    /// 所以普通剧情排队（delay 可能 >1、id 也不在 alias 里）不会被误伤。
    ///
    /// ⚠ 懒挂：与 `TaintedWitness` 同一口径（由 `DeferredPatches.EnsureAll` 在读档/开门时挂）。
    /// </summary>
    internal static class SummonAnytime
    {
        internal const int CooldownDays = 1;

        private const string LineKey = "dsp_summon_anytime_line";

        private static bool _installed;
        private static bool _attempted;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkSummonAnytime);

        internal static bool Installed => _installed;

        /// <summary>幂等；由 `DeferredPatches.EnsureAll` 调用。失败只警告这一条。</summary>
        internal static void EnsureInstalled(string reason)
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var harmony = new Harmony(Plugin.ModId + ".summonanytime");
                bool any = false;

                // ① 冷却 -1 天
                var use = AccessTools.Method(typeof(StorePhoneClient), "UseService");
                if (use != null)
                {
                    harmony.Patch(use, postfix: new HarmonyMethod(typeof(SummonAnytime).GetMethod(
                        nameof(UseServicePostfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    any = true;
                }
                else
                {
                    Debug.LogWarning(Plugin.LogTag + " 随叫随到：没找到 StorePhoneClient.UseService，冷却那一半不生效");
                }

                // ② 立刻上门
                var queue = AccessTools.Method(typeof(PlayerStore), "QueueFuturClient", new[] { typeof(string), typeof(int) });
                if (queue != null)
                {
                    harmony.Patch(queue, prefix: new HarmonyMethod(typeof(SummonAnytime).GetMethod(
                        nameof(QueuePrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    any = true;
                }
                else
                {
                    Debug.LogWarning(Plugin.LogTag + " 随叫随到：没找到 PlayerStore.QueueFuturClient，立刻上门那一半不生效");
                }

                _installed = any;
                if (any) Debug.Log(Plugin.LogTag + " 随叫随到：补丁已挂（冷却-1 / 立刻上门，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 随叫随到：懒挂失败（不影响其它功能）" + e.Message);
            }
        }

        // ---------------------------------------------------------------- ① 冷却 -1 天

        private static void UseServicePostfix(StorePhoneClient __instance)
        {
            if (!Active || __instance == null) return;
            try
            {
                int before = __instance.currentCooldown;
                int after = before - CooldownDays;
                if (after < 0) after = 0;
                __instance.currentCooldown = after;
                Debug.Log(Plugin.LogTag + " 随叫随到：联系人冷却 " + before + " → " + after + " 天（"
                          + (__instance.displayName ?? "?") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 随叫随到：减冷却失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- ② 立刻上门

        /// <summary>
        /// 只对「电话联系人」生效（id 命中某条联系人的 `alias`，与原版 `IsPhoneClientAtStore` 同口径）。
        /// </summary>
 // 2026-11-25: only one phone client in vanilla has a non-empty alias list,
 // so the alias whitelist almost never matches and the perk looked dead.
 // Fix: while a phone dialog is running, treat any queued client as a contact.
 private static bool _inPhoneCall;

 [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StartPhoneDialog), new[] { typeof(long) })]
 internal static class PhoneStartPatch
 {
 private static void Postfix()
 {
 try { _inPhoneCall = true; } catch { }
 }
 }

 [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.OnPhoneDialogEnd), new[] { typeof(bool) })]
 internal static class PhoneEndPatch
 {
 private static void Postfix()
 {
 try { _inPhoneCall = false; } catch { }
 }
 }

        private static bool IsPhoneAlias(string id)
        {
            try
            {
                var dict = PlayerStore.Instance != null ? PlayerStore.Instance.PhoneClientDict : null;
                if (dict == null || string.IsNullOrEmpty(id)) return false;
                foreach (var pair in dict)
                {
                    var c = pair.Value;
                    if (c == null || c.alias == null) continue;
                    if (c.alias.Contains(id)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool QueuePrefix(PlayerStore __instance, string storeClientId, int day)
        {
            if (!Active || __instance == null) return true;
 if (!_inPhoneCall && !IsPhoneAlias(storeClientId)) return true;
 _inPhoneCall = false;

            try
            {
                Func<StoreClient> make;
                if (!StoreClientListDict.storeClientDict.TryGetValue(storeClientId, out make) || make == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 随叫随到：工厂表里没有 " + storeClientId + "，退回原版排队");
                    return true;
                }

                var client = make();
                if (client == null) return true;

                var mgr = __instance.storeClientManager;
                if (mgr == null) return true;

                // 当前有顾客 → 先按原版赶走（同「举报改造体」那条路的用法，PlayerStore.cs:3490）
                bool hadCustomer = false;
                try { hadCustomer = __instance.currentClientInstance != null; } catch { }
                if (hadCustomer)
                {
                    try { __instance.DismissCurrentClient(callNextWhenPossible: false); } catch { }
                }

                mgr.AddClient(client);
                Debug.Log(Plugin.LogTag + " 随叫随到：立刻上门 " + storeClientId
                          + (hadCustomer ? "（先赶走了当前顾客）" : ""));

                if (hadCustomer)
                {
                    // 降级方案：原版允许我们用的播报通道（owner 同意的 fallback）
 // owner 2026-11-25：「修上去」——让这位自己开口说，而不是弹一条系统通知。
 // Dialogue 是 nextDialogue 串起来的链表，所以造一个只含这句的节点挂在最前面即可。
 bool spoke = false;
 try
 {
 var line = new Dialogue();
 line.SetText("CLIENT", Txt.Get(LineKey));
 line.isMainDialog = true;
 line.nextDialogue = client.mainDialogue;
 client.mainDialogue = line;
 spoke = true;
 }
 catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 随叫随到：往对白里插「别挡道」失败 " + e.Message); }
 if (!spoke)
 {
 try { StoreUIManager.Instance?.Notify(Txt.Get(LineKey)); } catch { }
 }
                }

                return false;   // 不进队列 = 不用等
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 随叫随到：立刻上门失败（退回原版排队）" + e.Message);
                return true;
            }
        }
    }
}