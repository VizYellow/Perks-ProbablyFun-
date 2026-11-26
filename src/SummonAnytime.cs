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

            // ⚠ 中危修复（程序审计 2026-11-26）：`clientStack` 是 [ES3NonSerializable]
            //   （StoreClientManager.cs:7-8）→ 只在内存里，夜里/早晨召唤后**过夜或读档就丢**；
            //   而原版 `QueueFuturClient` 写的是 `futurStoreClientIdQueue/DayQueue`，那两个是
            //   [ES3Serializable]（PlayerStore.cs:155-159）会落盘。
            //   所以只在「店里营业中(OPEN)」时才就地招；其它状态一律 return true 交还原版持久队列。
            try
            {
                if (__instance.storeState != PlayerStore.StoreState.OPEN)
                {
                    Debug.Log(Plugin.LogTag + " 随叫随到：当前不是营业中（" + __instance.storeState
                              + "），改回原版排队（会落盘）");
                    return true;
                }
            }
            catch { }

            try
            {
                // ⚠ 2026-11-26 玩家 MacReval 报「经销商立刻到了但大概率空手」——
                //   原版造人走的**不是**裸工厂，而是 `StoreClientListDict.CreateStoreClient(id)`
                //   （PlayerStore.cs:1449 的 HandleFutureClientQueue 就是这么造的），它比裸工厂多一步
                //   `ModSourceHelper.MarkFromFactory(...)`（StoreClientListDict.cs:1120-1124）。
                //   所以这里改回复用原版入口，别再自己 `storeClientDict[id]()`。
                //   （货本身在经销商工厂里生（StoreClientListSupplier.cs:28-40 读 stockType/amountSpent），
                //    这一步只是把「来源标记」补回来；若玩家仍偶发空手，下一步要查的是「造人时机」是否早于
                //    电话那单状态落地，见本文件末尾的 TODO 注。）
                var client = StoreClientListDict.CreateStoreClient(storeClientId);
                if (client == null) return true;

                var mgr = __instance.storeClientManager;
                if (mgr == null) return true;

                // owner 2026-11-25 修正：被叫来的人要插到队首（原版 AddClient 是压队尾），
                // 上一单客人一走就直接轮到他（callNextWhenPossible: true）。
                bool hadCustomer = false;
                try { hadCustomer = __instance.currentClientInstance != null; } catch { }
                // ⚠ 2026-11-27 玩家「粉紅战车」反馈三条：①被叫来的人「插到柜台前」（我还没按铃就到了）很怪；
                //   ②它会把上一位供应商「挤掉」；③担心把重要的剧情 NPC 也挤掉。
                //   ⇒ 改成「**排到队尾、不赶人**」：只在柜台空着时才立刻叫上来；有人正在交易就老实排队，
                //     等他自己走 / 玩家按铃叫下一位，原版流程自然把她叫上来。
                //   ⚠ 这与你 2026-11-25 定的「插队首 + 把前一位叫走」相反；要回退我改回来（一行的事）。
                try { mgr.AddClient(client); } catch { }   // 队尾（原版 AddClient 就是 clientStack.Add）
                if (!hadCustomer)
                {
                    // 走到这里一定是 OPEN（非营业中已在函数开头 return true 交还原版）
                    try { __instance.TryCallNextClient(); } catch { }
                }
                else
                {
                    bool story = false;
                    try
                    {
                        var bp = __instance.currentClientInstance.GetClientBlueprint();
                        story = bp != null && !bp.dismissable;   // 剧情/不可驱赶 NPC（dismissable=false）
                    }
                    catch { }
                    Debug.Log(Plugin.LogTag + " 随叫随到：柜台有人（" + (story ? "剧情/不可驱赶" : "普通顾客")
                              + "），" + storeClientId + " 已排到队尾，等这位离开后由原版流程叫上来"
                              + "（不再 DismissCurrentClient，避免挤掉剧情 NPC）");
                }
                Debug.Log(Plugin.LogTag + " 随叫随到：排入队列 " + storeClientId
                          + "（stockType=" + StockTypeOf(storeClientId) + ", amountSpent=" + AmountSpentOf(storeClientId) + "）"
                          
                          + (hadCustomer ? "（队尾，等当前顾客走）" : "（柜台空着，当场叫上来）"));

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

        // ---------------------------------------------------------------- _inPhoneCall 兜底复位（程序审计 2026-11-26）
        //
        // `_inPhoneCall` 只在 `StartPhoneDialog` 置位、`OnPhoneDialogEnd` 清位（本文件 :126-142）。
        // 对话框**异常退出**（睡觉 / 切场景 / 抛异常）走不到结束回调时它会永久为 true，
        // 之后**任意** `QueueFuturClient`（包括 `NetworkUpgradeList` 那批剧情排队）都会在 Active
        // 下被误判成「电话联系人」而当场召唤。补两个兜底：
        //   · 电话 UI 一关就清（`PhoneUIManager.CloseUI`，PhoneUIManager.cs:255）；
        //   · 每次换天复位（跨局静态字段口径，见 §54）。
        [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.CloseUI))]
        internal static class PhoneCloseResetPatch
        {
            private static void Postfix()
            {
                try { _inPhoneCall = false; } catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class DayResetPatch
        {
            private static void Postfix()
            {
                try { _inPhoneCall = false; } catch { }
            }
        }

        // ---------------------------------------------------------------- 前柜满兜底（2026-11-26）

        /// <summary>经销商那单的档位（0=小份/1=大份）；不是电话联系人返回 -1。</summary>
        private static int StockTypeOf(string id)
        {
            try
            {
                var dict = PlayerStore.Instance != null ? PlayerStore.Instance.PhoneClientDict : null;
                if (dict == null) return -1;
                foreach (var pair in dict)
                {
                    var c = pair.Value;
                    if (c != null && c.alias != null && c.alias.Contains(id)) return c.stockType;
                }
            }
            catch { }
            return -1;
        }

        /// <summary>这单已经累计花了多少（原版用它决定档位）。</summary>
        private static int AmountSpentOf(string id)
        {
            try
            {
                var dict = PlayerStore.Instance != null ? PlayerStore.Instance.PhoneClientDict : null;
                if (dict == null) return -1;
                foreach (var pair in dict)
                {
                    var c = pair.Value;
                    if (c != null && c.alias != null && c.alias.Contains(id)) return c.amountSpent;
                }
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// **经销商的货是到场后 mainDialogue 的 EndAction 里摆的**（`StoreClientListSupplier.cs`
        /// 红魔鬼 / 矿业 / 化学 / 医药：`AddDirectSellingItemToTable(FullBeer())` / `"common_ore"` …），
        /// 而那个函数摆的是**前柜** `frontInvinvElement`；前柜满了原版就
        /// `"front counter full, offer skipped"`（PlayerStore.cs:2534）**直接跳过** →
        /// 玩家看到「人立刻来了但空手」。0.9.741 起我方报纸也落前柜，会长期占位，所以更容易撞上。
        ///
        /// 兜底（owner 2026-11-26 允许的最低风险写法）：只有**前柜真的塞不下**、且这件**不是报纸**时，
        /// 改放店内地面 `invElement`（24×10，永远有位置）—— 绝不丢货、也不冒充玩家自己的待售货。
        /// 前柜还有位置时一律放行，原版行为完全不变。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryAddDirectSellingItemToTable),
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class FrontCounterOverflowPatch
        {
            private static bool Prefix(GameItem gameItem, ref bool __result)
            {
                try
                {
                    if (gameItem == null || !Active) return true;
                    if (NewspaperStand.IsPaper(gameItem)) return true;   // 报纸走报亭自己那条路
                    var entry = EmporiumEntry.Instance;
                    var front = entry == null ? null : entry.frontInvinvElement;
                    var floor = entry == null ? null : entry.invElement;
                    if (front == null || floor == null) return true;
                    if (front.CanTakeAnything()) return true;            // 前柜还有位置 → 原版放
                    if (GraphUtils.TryAcceptAll(floor, gameItem) != 0) return true;
                    if (gameItem.parentInventory == null) return true;
                    __result = true;
                    Debug.Log(Plugin.LogTag + " 随叫随到：前柜满，" + gameItem.identifier + " 改放店内地面（没丢）");
                    return false;
                }
                catch { return true; }
            }
        }
    }
}