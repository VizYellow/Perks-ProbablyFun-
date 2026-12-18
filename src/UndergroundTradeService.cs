using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「没有垃圾 / 走私垃圾桶」专属的夜间服务：**地下交易**（owner 2026-11-15 定稿）。
    ///
    /// 背景：原版 `PlayerStore.HandleJanitorial()` 在用清洁服务时会顺带跑地下交易
    /// （`ExchangeManager.HandleExchange()`），而 `ExchangeBarter.GetRequiredItems()`
    /// **只从 `emporium.trashcan` 里挑交换材料**、`Accept()` 直接销毁；`TransferBuffer()`
    /// 又把成品塞回垃圾桶、满了 `TryAcceptAllOrDestroy` 销毁。
    /// 这个特质把垃圾桶变成了玩家的**暗格/存货**，于是每晚存货被吃、成品把它挤爆。
    ///
    /// owner 的裁决：不要一刀切关掉，而是给一个**开关**——
    ///   · 只有带这个特质时才出现；
    ///   · 只有「打开清洁服务」才能打开（地下交易本来就在清洁服务那一段里跑）；
    ///   · 默认关（暗格安全），玩家想用再自己开。
    /// </summary>
    internal static class UndergroundTradeService
    {
        // ⚠ 不能复用 `DSP_UNDERGROUND_TRADE`：那是 0.9.447 及以前的旧行 id，
        // `PerkPatches.RetireLegacyUndergroundService()` 每天都会把同 id 的行删掉。
        internal const string ServiceId = "DSP_UNDERGROUND_TRADE_TOGGLE";
        /// <summary>
        /// 「清垃圾」开关（owner 2026-12-17，玩家林曦：「暗格垃圾桶不能倒垃圾是bug吗」「夜间服务有没有一个
        /// 独立于清洁服务之外的，是否清垃圾的选项？」）。与「地下交易」并列的另一条夜间服务行：
        ///   · 只有带「没有垃圾」时出现；· 默认关（暗格安全）；· **不要求清洁服务开启**，单独生效。
        /// 勾上后夜间会把垃圾桶里的普通物品清掉（销毁口径同原版 ClearTrash：危险废料与走私暗格系保留）。
        /// </summary>
        internal const string ClearTrashServiceId = "DSP_CLEAR_TRASH_TOGGLE";
        /// <summary>已退役的旧服务 id（TrashClearService 的「清除垃圾桶内物品」）；存档里的残留行随手清掉。</summary>
        private const string LegacyTrashClearServiceId = "DSP_TRASH_CLEAR";
        /// <summary>原版清洁服务的 id（`StoreService.GetJanitorialService()` 用的就是它）。</summary>
        internal const string JanitorialServiceId = "JANITORIAL_SERVICE";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNoTrash);

        private static StoreService Find()
        {
            return FindById(ServiceId);
        }

        private static StoreService FindById(string id)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return null;
                foreach (var s in services)
                    if (s != null && s.id == id) return s;
            }
            catch { }
            return null;
        }

        private static StoreService FindClearTrash()
        {
            return FindById(ClearTrashServiceId);
        }

        /// <summary>
        /// 「清垃圾」开关是否生效。没带「没有垃圾」= 原版行为（true，照常清）；
        /// 带了这个特质 = 看夜间服务里「清垃圾」那条勾没勾。
        /// </summary>
        internal static bool ClearTrashEnabledNow()
        {
            if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return true;
            var svc = FindClearTrash();
            return svc != null && svc.isUsing;
        }

        private static bool JanitorialOn()
        {
            try
            {
                var j = StoreService.GetJanitorialService();
                return j != null && j.unlocked && j.isUsing;
            }
            catch { return false; }
        }

        /// <summary>今晚到底跑不跑原版那条地下交易。</summary>
        internal static bool EnabledNow()
        {
            if (!Active) return true;          // 没这个特质 = 原版行为，照跑
            if (!JanitorialOn()) return false; // 清洁服务没开 = 那段根本不执行
            var svc = Find();
            return svc != null && svc.isUsing;
        }

        /// <summary>
        /// 夜间面板「建行之前」再挂一次服务（幂等）。
        ///
        /// ⚠ 2026-12-14 玩家：「这个特性也会使得没有地下交易的吗」。
        ///   服务行是 `EndOfDayUIManager.InitUI()` **一次性**建出来的，而且建之前 `unlocked == false`
        ///   的行会被直接跳过（EndOfDayUIManager.cs:165-192）。我们以前只在「开门 / 读档」挂服务；
        ///   如果那一次没赶上面板打开（例如中途靠天赋商店 / 心灵重编程器拿到「没有垃圾」，
        ///   或当天开局流程异常），当晚面板里就没有「地下交易」这一行，玩家看到的就是“没有地下交易”。
        ///   在 `InitUI` 的 Prefix 里补挂一次，保证建行时这条服务一定在。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class InitUiEnsurePatch
        {
            private static void Prefix()
            {
                EnsureSetup("夜间面板打开");
            }
        }

        /// <summary>开门 / 读档 / 开局时挂一次（幂等）。摘掉特质时顺手把它收掉。</summary>
        internal static void EnsureSetup(string reason)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                // 2026-12-18：退役旧「清除垃圾桶内物品」服务（TrashClearService，id=DSP_TRASH_CLEAR）——
                // 它和新的「清垃圾」开关重复，玩家 Repulse 反馈「有时会同时出现『清垃圾』和
                // 『清除垃圾桶内物品』两个服务，不知道有什么区别」。存档里的 storeService 列表
                // 会把旧行带过来，所以这里无条件清掉（不管特质还在不在）。
                try
                {
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var legacy = services[i];
                        if (legacy != null && legacy.id == LegacyTrashClearServiceId) services.RemoveAt(i);
                    }
                }
                catch { }

                var existing = Find();
                var clearExisting = FindClearTrash();
                if (!Active)
                {
                    if (existing != null)
                    {
                        services.Remove(existing);
                        DiagSwitch.Log(Plugin.LogTag + " 地下交易：特质已不在，收掉这条夜间服务（" + reason + "）");
                    }
                    if (clearExisting != null)
                    {
                        services.Remove(clearExisting);
                        DiagSwitch.Log(Plugin.LogTag + " 清垃圾：特质已不在，收掉这条夜间服务（" + reason + "）");
                    }
                    return;
                }

                if (existing == null)
                {
                    services.Add(new StoreService
                    {
                        id = ServiceId,
                        displayName = Txt.Get("dsp_service_underground_trade"),
                        cost = 0,               // 只是开关，不收费
                        unlocked = true,
                        isUsing = false,        // 默认关：暗格里的东西不动
                        isMandatory = false,
                        tooltip = "dsp_service_underground_trade_tooltip",
                    });
                    DiagSwitch.Log(Plugin.LogTag + " 地下交易：夜间服务里挂上「地下交易」开关（默认关，需开启清洁服务）"
                              + "（" + reason + "）");
                    existing = Find();
                }

                if (clearExisting == null)
                {
                    services.Add(new StoreService
                    {
                        id = ClearTrashServiceId,
                        displayName = Txt.Get("dsp_service_clear_trash"),
                        cost = 0,               // 只是开关，不收费
                        unlocked = true,
                        isUsing = false,        // 默认关：暗格里的东西原样保留；要倒垃圾再勾
                        isMandatory = false,
                        tooltip = "dsp_service_clear_trash_tooltip",
                    });
                    DiagSwitch.Log(Plugin.LogTag + " 清垃圾：夜间服务里挂上「清垃圾」开关（默认关，与清洁服务无关）"
                              + "（" + reason + "）");
                }

                // 清洁服务没开 → 这个开关不许保留为开
                if (existing != null && existing.isUsing && !JanitorialOn())
                {
                    existing.isUsing = false;
                    DiagSwitch.Log(Plugin.LogTag + " 地下交易：清洁服务没开，开关自动关掉（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 地下交易：挂服务失败 " + e.Message);
            }
        }

        /// <summary>
        /// 玩家真正点的那排勾选框在 **`EndOfDayUIManager`**：面板是 `BuildServiceRow()` 用
        /// `TabletUI.Checkbox` 逐个搭的（`EndOfDayUIManager.cs:203-231`），回调是它自己的
        /// 私有方法 `OnToggled(StoreService, bool)`（:233-239），**根本不经过 `ServiceElement` 组件**。
        ///
        /// 所以我们原来只挂 `ServiceElement.OnToggled` 是挂错了地方 —— 互锁从来没生效过：
        /// 「清洁服务 ☐ / 地下交易 ▣」这个非法状态一直能出现（owner 2026-11-16 截图；
        /// 0.9.3xx 也有玩家截图反馈过，当时以为已经修了）。
        /// 现在两个入口都挂：本补丁管线（真正生效的）+ `ServiceElement`（兜底，见下面那个类）。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), "OnToggled")]
        internal static class EndOfDayTogglePatch
        {
            private static void Postfix(StoreService storeService, bool on)
            {
                if (!Active || storeService == null) return;
                try
                {
                    // ① 玩家关掉清洁服务 → 地下交易必须跟着关（安静地关，不弹提示）
                    if (storeService.id == JanitorialServiceId && !on)
                    {
                        EnforceLock("清洁服务被关掉", notify: false);
                        return;
                    }
                    // ② 玩家想把地下交易打开、但清洁服务没开 → 拒绝并弹回
                    if (storeService.id == ServiceId && on)
                    {
                        EnforceLock("清洁服务没开", notify: true);
                        return;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 地下交易：开关互锁失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 把「清洁服务没开、地下交易却开着」这个非法状态收掉。
        /// ⚠ 光改 `isUsing` 不够：面板上的勾选框是 `InitUI()` 一次性搭出来的，
        /// `RefreshUI()` 只刷新合计和按钮（`EndOfDayUIManager.cs:102-128`），勾选框不会跟着变。
        /// 所以这里直接重建面板（`InitUI()` 是公开方法，面板每次打开都会调，重复调用是它自己的正常路径）。
        /// </summary>
        private static void EnforceLock(string reason, bool notify)
        {
            var mine = Find();
            if (mine == null || !mine.isUsing) return;   // 已经是关的，没非法状态
            if (JanitorialOn()) return;                  // 清洁服务开着 = 合法，别动
            mine.isUsing = false;
            DiagSwitch.Log(Plugin.LogTag + " 地下交易：" + reason + " → 开关同步关闭");
            try { EndOfDayUIManager.Instance?.InitUI(); } catch { }
            if (notify) StoreUIManager.Instance?.Notify(Txt.Get("dsp_service_underground_trade_hint"));
        }

        /// <summary>
        /// 兜底：旧版 UI（`ServiceElement` 组件）走的是它自己的 `OnToggled()`。
        /// 现版本面板不用它，但别的 mod / 老面板可能还在用，留着不亏（只在非法状态时动手）。
        /// </summary>
        [HarmonyPatch(typeof(ServiceElement), nameof(ServiceElement.OnToggled))]
        internal static class TogglePatch
        {
            private static void Postfix(ServiceElement __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    if (__instance.serviceID == JanitorialServiceId && !JanitorialOn())
                    {
                        EnforceLock("清洁服务被关掉（旧面板）", notify: false);
                        return;
                    }
                    if (__instance.serviceID == ServiceId)
                    {
                        EnforceLock("清洁服务没开（旧面板）", notify: true);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 地下交易：开关校验失败 " + e.Message);
                }
            }
        }
    }
}
