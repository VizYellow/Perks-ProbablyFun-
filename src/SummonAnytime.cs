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
                var harmony = new Harmony(Plugin.HarmonyId);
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
                    DiagSwitch.Warn(Plugin.LogTag + " 随叫随到：没找到 StorePhoneClient.UseService，冷却那一半不生效");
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
                    DiagSwitch.Warn(Plugin.LogTag + " 随叫随到：没找到 PlayerStore.QueueFuturClient，立刻上门那一半不生效");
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
            ApplyCooldownDiscount(__instance);
        }

        /// <summary>
        /// 2026-12-21 Repulse：前助理的杰克逊电话**自己写冷却**（不走 `StorePhoneClient.UseService`），
        /// 所以原来只挂 UseService 的「随叫随到 −1 天」吃不到。这里公开出来给那种电话复用；
        /// 只在设置冷却之后调一次，不会重复减。
        /// </summary>
        internal static void ApplyCooldownDiscount(StorePhoneClient client)
        {
            if (!Active || client == null) return;
            try
            {
                int before = client.currentCooldown;
                int after = before - CooldownDays;
                if (after < 0) after = 0;
                client.currentCooldown = after;
                DiagSwitch.Log("随叫随到：联系人冷却 " + before + " → " + after + " 天（"
                          + (client.displayName ?? "?") + "）");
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


        // ---------------- 2026-11-30 owner 新稿为准：**整套「在途商人」状态全部删除** ----------------
        // 新稿只有两句：「所有联系人会立刻上门。联系人的冷却减少一天。」
        // 原来支撑「第二通电话顺延」的那套状态（_summoned / _summonedId / _summonedDay /
        // _deferDays / _forwarding / _dismissing / HasSummonedInFlight / ClearSummoned /
        // SummonedLeavePatch）**只服务于顺延**，顺延删掉后它们全是死代码，一并移除。
        // 现在打电话就是「造一个人 + 插到队列首位」，第几通都一样，不再有任何去重或顺延。

        /// <summary>
        /// 新开一局：清掉会话级静态状态（跨局复用静态字段会串到下一局）。
        /// 「在途商人」那套状态已随顺延一起删除，这里只剩电话标志与顾客引用。
        /// </summary>
        internal static void ResetSummonState()
        {
            try { _inPhoneCall = false; } catch { }    // 跨局静态字段口径（同 §54）
            // 2026-12-20：新局清掉上一局可能还挂着的补造 id（挂着的是上一局的对象 id，不属于这一局）
            try { _pendingSummonIds.Clear(); } catch { }
        }

        /// <summary>
        /// 读档 / 场景重建后复位电话标志。
        ///
        /// 原来这里还有一整套「在途商人」对账（#41：读档后 clientStack 不落盘、引用失效要重认人），
        /// 但那只服务于「第二通电话顺延」。2026-11-30 owner 新稿为准删掉顺延后，
        /// 没有任何状态需要跨读档保留，这里只把 `_inPhoneCall` 复位即可。
        /// 2026-12-20：挂起的召唤 id 以**存档里的 ModData** 为准（QueuePrefix 每次挂起都同步写
        /// `dsp_summon_pending`）；内存列表可能是上一份存档/上一局残留 → 读档时清空，
        /// 下次 FlushPendingSummon 会从 ModData 重新读出来（开店前拨号的挂起就靠这个跨读档活下来）。
        /// </summary>
        internal static void OnGameLoaded()
        {
            try { _inPhoneCall = false; } catch { }
            try { _pendingSummonIds.Clear(); } catch { }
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

            // ⚠ 2026-12-20 玩家反馈（关注猫Arc / Repulse）：「开店前拨号，联系人只会继续按照约定时间上门，
            //   无法立刻上门；开店后再拨号能正常在队列中生成联系人」。根因就在下面这段旧门控：
            //   · 以前只有营业中(OPEN)才走「立刻上门」；早晨(MORNING，当天尚未开门)直接 return true
            //     交还原版 QueueFuturClient；
            //   · 原版对 MORNING 还会把 day 再 +1（PlayerStore.cs:1717-1721），正好抵消当天开门时的那次递减
            //     → 联系人仍是「明天」到，也就是「继续按约定时间上门」，特质的立刻上门没生效。
            //   现在 MORNING 也接管：id 先挂进 ModData，等「开门」那一刻再插队首
            //   （见 OpenShutterFlushPatch；不能在 MORNING 的电话关闭里直接插 clientStack 的原因见
            //   FlushPendingSummon 里的「MORNING 自动存档 + clientStack 不落盘」注释）。
            //   只有 CLOSED（按下结束营业后到入睡前）仍交还原版：那一刻 EndDay 刚 DismissClientStack
            //   （PlayerStore.cs:1939-1946），就地插的队会被清掉；原版按 day 次日开门递补，不丢人。
            try
            {
                if (__instance.storeState == PlayerStore.StoreState.CLOSED)
                {
                    DiagSwitch.Log("随叫随到：当前已打烊（" + __instance.storeState
                              + "），改回原版排队（次日开门到，会落盘）");
                    return true;
                }
            }
            catch { }

            // ---- 2026-11-30 owner 新稿为准：**取消「在途去重 / 顺延」** ----
            // 新稿只写两句：「所有联系人会立刻上门。联系人的冷却减少一天。」
            // 原来的「已有在途商人就把第二通顺延到 day+1」那条规则稿子里没有，整段删除。
            // 现在第二通电话照常把人插进队首（下面那段），不再顺延、不再走原版持久队列。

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
                // ⚠ 2026-12-07 owner「随叫随到导致阿西什不携带物品」——本条 TODO 现在被证实了：
                //   阿西什（服务型送货员）与经销商的货，是**造人那一刻**在工厂里按
                //   `stockType` / `amountSpent` 现生成的（StoreClientListSupplier.cs:28-40）。
                //   而这里跑的是 `QueueFuturClient` 的 **Prefix** —— 电话那单的金额还没落地，
                //   于是造出来的人**空手**。
                //   修法：这一步**先不造人**，只记下 id，等电话界面关闭（交易已提交、
                //   amountSpent 已落定）再在 `PhoneCloseResetPatch` 里造人并入队。
                //   拿不到电话 UI 时退回立刻造（至少不会永久卡住）。
                if (CanDeferToPhoneClose())
                {
                    if (!_pendingSummonIds.Contains(storeClientId)) _pendingSummonIds.Add(storeClientId);
                    try { ModData.Set(PendingKey, string.Join(PendingSep.ToString(), _pendingSummonIds)); } catch { }
                    DiagSwitch.Log("随叫随到：暂存召唤 id=" + storeClientId
                              + "，等电话界面关闭后再造人（那时 stockType/amountSpent 已落定）");
                    return false;
                }

                var client = StoreClientListDict.CreateStoreClient(storeClientId);
                if (client == null) return true;

                var mgr = __instance.storeClientManager;
                if (mgr == null) return true;

                // owner 2026-11-27 定稿：「依然排到队伍首个，但是不再把当前的顾客叫走，也不再自动进入」。
                //   ⇒ 只做 `AddNextClient`（**插队首**）+ 一行日志；**不** `DismissCurrentClient`、**不** `TryCallNextClient`，
                //     也不往对白里插「别挡道」。什么时候上来交给玩家按铃 / 当前顾客离开后的原版流程。
                //   （§ 这是**回退**上一版「队尾 + 空柜台当场叫上来」的行为；上一版又回退了 11-25 的「队首 + 叫走当前顾客」。）
                try { mgr.AddNextClient(client); } catch { }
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
                // 2026-12-07：交易已提交、`stockType`/`amountSpent` 已落定，这里才是造人的正确时机
                //（在 `QueueFuturClient` 的 Prefix 里造会得到空手的阿西什/经销商）。
                FlushPendingSummon();
            }
        }

        /// <summary>暂存中的召唤 id（null/空 = 没有挂起的召唤）。</summary>
        /// <summary>
        /// 待补造的召唤**队列**。
        /// ⚠ 2026-12-11 玩家 Jacob：「随叫随到同时叫多个供货商只会来最后一个」——
        ///   原来这里是**单个字符串**，第二次下单直接覆盖第一次，补造时只剩最后一个。
        ///   ModData 里也用 `\n` 分隔存多个 id，读档后能一起补出来。
        /// </summary>
        private static readonly System.Collections.Generic.List<string> _pendingSummonIds =
            new System.Collections.Generic.List<string>();

        private const char PendingSep = '\n';

        /// <summary>
        /// 挂起召唤的**存档级**备份键。
        /// ⚠ 2026-12-11 玩家 aaa：「电话打了今明两天都没来，但是次数消耗了」——
        ///   根因是挂起的 id 只在内存里，一旦那通电话没走 `PhoneUIManager.CloseUI`
        ///   （别的方式关窗 / 切场景 / 读档），补造就永远不跑，而 `UseService()` 已扣冷却。
        ///   写进 ModData 之后，读档/换天仍能把它补出来。
        /// </summary>
        private const string PendingKey = "dsp_summon_pending";

        /// <summary>
        /// 能不能推迟到「电话界面关闭」再造人。`PhoneUIManager.CloseUI` 我们已经挂了 Postfix，
        /// 所以恒定可以；留这道口子是为了将来若那个补丁没挂上时能退回立刻造，而不是把人永久卡住。
        /// </summary>
        private static bool CanDeferToPhoneClose()
        {
            try { return _phoneCloseHooked; } catch { return false; }
        }

        private static bool _phoneCloseHooked = true;

        /// <summary>把挂起的召唤真正造出来并插到队首（电话关界面 / 换天 / 开门时调，幂等；只有 OPEN 才真正补造）。</summary>
        private static void FlushPendingSummon()
        {
            try
            {
                // 内存没有就回落到 ModData（进程重启 / 读档后仍能补出来）
                if (_pendingSummonIds.Count == 0)
                {
                    string saved = null;
                    try { saved = ModData.Get(PendingKey, null); } catch { }
                    if (!string.IsNullOrEmpty(saved))
                    {
                        var parts = saved.Split(PendingSep);
                        for (int i = 0; i < parts.Length; i++)
                        {
                            string id = parts[i] != null ? parts[i].Trim() : null;
                            if (string.IsNullOrEmpty(id)) continue;
                            if (!_pendingSummonIds.Contains(id)) _pendingSummonIds.Add(id);
                        }
                    }
                }
                if (_pendingSummonIds.Count == 0) return;

                if (!Active)
                {
                    _pendingSummonIds.Clear();
                    try { ModData.Set(PendingKey, ""); } catch { }
                    return;
                }

                var store = PlayerStore.Instance;
                if (store == null) return;

                // ⚠ 2026-12-20：只有营业中(OPEN)才补造并插 clientStack 队首。
                //   MORNING（开店前拨号）必须把挂起留在 ModData 里等开门：
                //   AutosaveHelper.GetUnsettledReason 允许 MORNING 自动存档，而 clientStack 是
                //   [ES3NonSerializable]（StoreClientManager.cs:7-8）不落盘 —— 若电话一关就在
                //   MORNING 插队，自动存档后再读档：冷却已扣（StorePhoneClient 字段会存），人却没了。
                //   所以这里不满足 OPEN 就原样保留 _pendingSummonIds 与 ModData 键，等 OpenShutter。
                bool open = false;
                try { open = store.storeState == PlayerStore.StoreState.OPEN; } catch { }
                if (!open)
                {
                    DiagOnce("flush-wait|" + store.storeState,
                             "随叫随到：有挂起召唤，但当前不是营业中（" + store.storeState
                             + "），留在 ModData 里，等到开门（OpenShutter）再补造并插队首");
                    return;
                }

                var mgr = store.storeClientManager;
                if (mgr == null) return;

                // 先取快照并清空，避免补造过程中再入队导致重复
                var ids = new System.Collections.Generic.List<string>(_pendingSummonIds);
                _pendingSummonIds.Clear();
                try { ModData.Set(PendingKey, ""); } catch { }   // 先清键：失败也不无限重试

                int ok = 0;
                for (int k = 0; k < ids.Count; k++)
                {
                    string id = ids[k];
                    if (string.IsNullOrEmpty(id)) continue;
                    try
                    {
                        var client = StoreClientListDict.CreateStoreClient(id);
                        if (client == null) continue;
                        mgr.AddNextClient(client);
                        ok++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 随叫随到：补造召唤失败 " + id + " " + e.Message);
                    }
                }
                if (ids.Count > 0)
                {
                    DiagSwitch.Log("随叫随到：补造挂起召唤 " + ok + "/" + ids.Count + " 个（队列）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 随叫随到：补造挂起召唤失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class DayResetPatch
        {
            private static void Postfix()
            {
                try { _inPhoneCall = false; } catch { }
                // 2026-12-07 兜底：万一电话界面没按正常路径关闭（睡觉 / 切场景 / 抛异常），
                // 挂起的召唤在这里补造，避免那单被吞掉（`FlushPendingSummon` 幂等）。
                // 2026-12-20 起 BeginDay 时 storeState 是 MORNING → 这里不会抢先插 clientStack，
                // 挂起留在 ModData，等当天开门由 OpenShutterFlushPatch 补造并插队首。
                FlushPendingSummon();
            }
        }

        /// <summary>
        /// 2026-12-20（关注猫Arc / Repulse 的「开店前拨号不立刻上门」）：开门那一刻把开店前拨号
        /// 挂起的联系人补造出来、插到队首。
        ///
        /// 为什么挂在 `PlayerStore.OpenShutter()` 的 Postfix：
        ///   · `StoreShutterButton.OpenShutter()`（:93-94）先跑 `PlayerStore.OnShutterOpened()`
        ///     （GenerateClient + HandleFutureClientQueue + 其它 mod 的 OnShutterOpened Postfix，
        ///      例如 LuckySupply 也会 AddNextClient 插队首），再跑 `PlayerStore.OpenShutter()`；
        ///   · `PlayerStore.OpenShutter()` 第一行就是 `storeState = StoreState.OPEN`（PlayerStore.cs:1478-1482），
        ///     所以这里 FlushPendingSummon 的 OPEN 判据天然成立；且比 OnShutterOpened 的所有 Postfix 都晚，
        ///     我们 AddNextClient 插的队首不会被别家的插队挤到第二。
        ///   · 入夜/读档时如果还有挂起（开了自动存档后读档），这个钩子会在下一次开门把它们补回来。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OpenShutter))]
        internal static class OpenShutterFlushPatch
        {
            private static void Postfix()
            {
                FlushPendingSummon();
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
                    // ⚠ 2026-12-14 玩家「雨卷云舒」：「随叫随到特质 return false 跳过了原版柜台逻辑，
                    //   会导致玩家只能购买所有物品」。`return false` 确实会跳过原方法体后面的几步，
                    //   其中**唯一有副作用**的是 :2571 的
                    //   `StartingPerkContent.HandleGamblingAddictionItemAdded(gameItem)`（赌瘾相关的记账），
                    //   这里照原版补上，把「跳过的原版逻辑」补平；归属/赃物两步上面已经补了。
                    try { StartingPerkContent.HandleGamblingAddictionItemAdded(gameItem); } catch { }
                    __result = true;
                    DiagSwitch.Log("随叫随到：前柜满，" + gameItem.identifier + " 改放店内地面（没丢，已按 isOwend=" + isOwend + " 处理归属）");
                    return false;
                }
                catch { return true; }
            }
        }
    }
}
