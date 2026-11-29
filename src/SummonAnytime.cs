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
    ///    ⚠ 2026-11-27 owner 定稿后**不再赶人**（旧行为：那是 `DismissCurrentClient`，已删）
    ///    （跟原版「举报改造体」那条路同一个用法，见 PlayerStore.cs:3490），
    ///    也不再播「别挡道」/也不自动把队首叫上来 —— 只插队首，等按铃或当前顾客离开。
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
                if (any) DiagSwitch.Log("随叫随到：补丁已挂（冷却-1 / 立刻上门，" + reason + "）");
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
                DiagSwitch.Log("随叫随到：联系人冷却 " + before + " → " + after + " 天（"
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


        // ---------------- 在途去重（owner 2026-11-27） ----------------
        private static StoreClient _summoned;            // 上次亲手插队首的那位（引用比对）
        private static string _summonedId = "";          // 那位的 identifier（读档换新实例后用它重新认人）
        private static int _summonedDay = -1;            // 那次召唤的天号（引用失效时的退化口径）
        private static int _deferDays;                   // 连续顺延计数：第2通 day+1、第3通 day+2…
        private static bool _forwarding;                 // 转发标记，防止顺延调用再被拦
        private static StoreClientInstance _dismissing;   // DismissCurrentClient 前的当前顾客（实例包装）

        /// <summary>店里/队列里是否还有我们召唤的在途商人。</summary>
        private static bool HasSummonedInFlight()
        {
            try
            {
                if (_summoned == null) return false;
                var store = PlayerStore.Instance;
                if (store == null) return false;
                var cur = store.currentClientInstance;
                if (cur != null)
                {
                    StoreClient curBp = null;
                    try { curBp = cur.GetClientBlueprint(); } catch { }
                    if (curBp != null && curBp == _summoned) return true;
                }

                var mgr = store.storeClientManager;
                var stack = mgr != null ? mgr.clientStack : null;
                if (stack != null)
                {
                    for (int i = 0; i < stack.Count; i++)
                        if (stack[i] == _summoned) return true;
                }

                // 退化口径：引用找不到（读档/重建）⇒ 同一天内只插一次
                int today = -1;
                try { today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { }
                return today >= 0 && _summonedDay == today;
            }
            catch { return false; }
        }

        /// <summary>清在途标记（商人离店 / 换天）。</summary>
        private static void ClearSummoned()
        {
            _summoned = null;
            _summonedId = "";
            _summonedDay = -1;
            _deferDays = 0;
        }

        /// <summary>
        /// 新开一局：整套「在途商人」状态直接作废（静态字段跨局，上一局记的天号可能撞上本局同一天）。
        /// </summary>
        internal static void ResetSummonState()
        {
            try { ClearSummoned(); } catch { }
            try { _forwarding = false; } catch { }     // 只在顺延调用的 finally 里落，异常路径可能残留
            try { _dismissing = null; } catch { }
            try { _inPhoneCall = false; } catch { }    // 跨局静态字段口径（同 §54）
        }

        /// <summary>
        /// 读档 / 场景重建后的对账（程序审计 2026-11-27 #41）。
        ///
        /// 病根：`clientStack` 是 `[ES3NonSerializable]`（StoreClientManager.cs:7-8，只在内存里），读档后
        /// 我们插进队首的那条**必然没了**；`_summoned` 指向的 `StoreClient` 实例也被重建，引用比对必然 miss
        /// ⇒ `HasSummonedInFlight()` 落到退化口径 `_summonedDay == today`（:160-161）→ 当天恒判「还有在途商人」，
        /// 玩家当天再打第二通电话就被误顺延到 day+1（本该插队首）。
        ///
        /// 但不能无脑清：如果那位商人**已经叫上来了**（`currentClientInstance` 且 `identifier` 对得上），
        /// 他读档后还在店里，这时必须保留「在途」，否则会变成两个商人当天都来。
        /// 所以：店里还是他就换成新引用（继续按「第二位顺延」处理），否则清标记（队列那条已经不在了）。
        /// </summary>
        internal static void OnGameLoaded()
        {
            try { _forwarding = false; } catch { }
            try { _dismissing = null; } catch { }
            try { _inPhoneCall = false; } catch { }

            bool stillHere = false;
            try
            {
                if (!string.IsNullOrEmpty(_summonedId))
                {
                    var store = PlayerStore.Instance;
                    var cur = store != null ? store.currentClientInstance : null;
                    StoreClient curBp = null;
                    try { if (cur != null) curBp = cur.GetClientBlueprint(); } catch { }
                    if (curBp != null && curBp.identifier == _summonedId)
                    {
                        _summoned = curBp;    // 换到读档后的新实例，引用比对重新生效
                        try { _summonedDay = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : _summonedDay; } catch { }
                        stillHere = true;
                        DiagSwitch.Log("随叫随到：读档后商人仍在店里（" + _summonedId + "），保留在途标记");
                    }
                }
            }
            catch { stillHere = false; }

            if (!stillHere)
            {
                try { ClearSummoned(); } catch { }
                DiagSwitch.Log("随叫随到：读档后队列已重建（clientStack 不落盘），在途标记作废");
            }
        }

        /// <summary>商人离店（原版 `DismissCurrentClient`）：走的正是我们召唤那位就清标记。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
        internal static class SummonedLeavePatch
        {
            private static void Prefix(PlayerStore __instance)
            {
                try { _dismissing = __instance != null ? __instance.currentClientInstance : null; } catch { _dismissing = null; }
            }

            private static void Postfix()
            {
                try
                {
                    StoreClient dismissedBp = null;
                    try { if (_dismissing != null) dismissedBp = _dismissing.GetClientBlueprint(); } catch { }
                    if (dismissedBp != null && dismissedBp == _summoned)
                    {
                        ClearSummoned();
                        DiagSwitch.Log("随叫随到：召唤的商人已离店，在途标记清除");
                    }
                    _dismissing = null;
                }
                catch { }
            }
        }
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

        /// <summary>一次性诊断（每 key 一条、全局上限 64），只为排障，不改逻辑。</summary>
        private static readonly HashSet<string> _diagOnce = new HashSet<string>();

        private static void DiagOnce(string key, string msg)
        {
            try
            {
                if (_diagOnce.Count > 64 || !_diagOnce.Add(key)) return;
                DiagSwitch.Log(msg);
            }
            catch { }
        }

        /// <summary>
        /// 2026-11-28 定性（玩家日志 `_notes\排查-20261128-随叫随到送货员次日到.md`）：
        /// 服务型联系人的送货员（courrierXxx）是在**对话结束回调里** `QueueFuturClient` 的
        /// （`PhoneDialogList.cs:170/262/353/453`，回调里先 `OnPhoneDialogEnd()` 清掉 `_inPhoneCall`、
        /// 再排队），所以走到 QueuePrefix 时 `_inPhoneCall` 必为 false、`IsPhoneAlias` 白名单又几乎
        /// 恒不命中 ⇒ 识别闸直接 return true，送货员永远走原版队列（次日到）。
        /// 修法：把原版所有服务型送货员 id 直接认作「电话联系人队列」（见 ServiceCourierIds，
        /// 取自 PhoneDialogList 里全部 QueueFuturClient 调用点），不依赖对话标志时序。
        /// </summary>
        private static readonly HashSet<string> ServiceCourierIds = new HashSet<string>
        {
            "courrierRedImpFree", "courrierRedImp",
            "courrierChemFree", "courrierChem",
            "courrierMiningFree", "courrierMining",
            "courrierPharmaFree", "courrierPharma",
        };

        private static bool IsServiceCourier(string id)
        {
            try { return !string.IsNullOrEmpty(id) && ServiceCourierIds.Contains(id); } catch { return false; }
        }

        private static bool QueuePrefix(PlayerStore __instance, string storeClientId, int day)
        {
            if (!Active || __instance == null) return true;
            if (_forwarding) return true;          // 「顺延转发」自己调的回原版，别再拦
            bool aliasHit = IsPhoneAlias(storeClientId);
            bool serviceCourier = IsServiceCourier(storeClientId);
            if (!_inPhoneCall && !aliasHit && !serviceCourier)
            {
                // 诊断（2026-11-28 文件处理分流 branch 2）：这里以前静默 return，
                // 「没识别成电话联系人」和「根本没打电话」在日志里分不出来，永远查不出。
                DiagOnce("notalias|" + storeClientId,
                         "随叫随到：未识别为电话联系人，退回原版排队（id=" + storeClientId
                         + "，inPhoneCall=" + _inPhoneCall + "，alias白名单命中=" + aliasHit + "，服务型送货员=" + serviceCourier + "）");
                return true;
            }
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
                    DiagSwitch.Log("随叫随到：当前不是营业中（" + __instance.storeState
                              + "），改回原版排队（会落盘）");
                    return true;
                }
            }
            catch { }

            // ---- 在途去重（owner 2026-11-27）----
            // 已经有一个「随叫随到」插进店里的商人时，第二通电话不再重复插队首
            // （否则两个商人抢同一个前台，后到那位会「空手」），改成走原版持久队列顺延 day+1、day+2…
            // 判定优先用「我们插进去那一条的引用」；引用失效（读档重建）则退化为「同一天只插一次」。
            if (HasSummonedInFlight())
            {
                if (_deferDays <= 0) _deferDays = 1;
                else _deferDays++;
                int delay = _deferDays;
                try
                {
                    _forwarding = true;
                    try { __instance.QueueFuturClient(storeClientId, day + delay); }
                    finally { _forwarding = false; }
                    DiagSwitch.Log("随叫随到：已有在途商人，第二次电话顺延到 day+" + delay
                              + "（" + storeClientId + "，走原版持久队列）");
                }
                catch (Exception e)
                {
                    _forwarding = false;
                    Debug.LogWarning(Plugin.LogTag + " 随叫随到：顺延排队失败，退回原版排队 " + e.Message);
                    return true;
                }
                return false;
            }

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

                // owner 2026-11-27 定稿：「依然排到队伍首个，但是不再把当前的顾客叫走，也不再自动进入」。
                //   ⇒ 只做 `AddNextClient`（**插队首**）+ 一行日志；**不** `DismissCurrentClient`、**不** `TryCallNextClient`，
                //     也不往对白里插「别挡道」。什么时候上来交给玩家按铃 / 当前顾客离开后的原版流程。
                //   （§ 这是**回退**上一版「队尾 + 空柜台当场叫上来」的行为；上一版又回退了 11-25 的「队首 + 叫走当前顾客」。）
                try { mgr.AddNextClient(client); } catch { }
                _summoned = client;
                try { _summonedId = client != null ? client.identifier : ""; } catch { _summonedId = storeClientId; }
                try { _summonedDay = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { _summonedDay = -1; }
                _deferDays = 0;
                DiagSwitch.Log("随叫随到：排入队首 " + storeClientId
                          + "（stockType=" + StockTypeOf(storeClientId) + ", amountSpent=" + AmountSpentOf(storeClientId) + "）"
                          + "（不赶人、不自动叫上来，等按铃/当前顾客离开）");

                return false;   // 已由我们插进队列 = 不必再走原版排队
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
                try { ClearSummoned(); } catch { }     // 换天：上一日的在途标记作废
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
            // 2026-11-29 #73：Prefix 必须透传 isOwend/isStolen/forcedHeat——原方法体 :2562-2566 里
            // SetItemOwned + StolenHelper.InitStolenItem 在我们 return false 时被整体跳过，
            // 出厂带 IS_OWNED_TAG 的货会保留"已拥有"=白送（前助理+随叫随到报的杰克逊白送一部分）。
            private static bool Prefix(GameItem gameItem, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat, ref bool __result)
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
                    // #73：兜底路径里先补原方法体跳过的两步（照 PhoneFrugal.TryIntoMainInventory :504-517 先例）
                    GeneralHelper.SetItemOwned(gameItem, isOwend);
                    if (isStolen && PlayerStore.Instance != null && PlayerStore.Instance.isStolenItemIntroduced)
                    {
                        StolenHelper.InitStolenItem(gameItem, forcedHeat);
                    }
                    if (GraphUtils.TryAcceptAll(floor, gameItem) != 0) return true;
                    if (gameItem.parentInventory == null) return true;
                    __result = true;
                    DiagSwitch.Log("随叫随到：前柜满，" + gameItem.identifier + " 改放店内地面（没丢，已按 isOwend=" + isOwend + " 处理归属）");
                    return false;
                }
                catch { return true; }
            }
        }
    }
}