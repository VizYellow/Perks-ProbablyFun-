using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「没有垃圾 / 走私垃圾桶」的**旧「地下交易」夜间开关**（已退役，2026-12-27）。
    ///
    /// 历史：2026-11-15 owner 定稿给了一个夜间服务开关（「地下交易」，默认关）；
    /// 2026-12-27 owner 改稿：「地下交易不再因为这个特质而选开了，回归到原版的时间节点的逻辑和判断。」
    ///   ⇒ 服务开关行整个退役（`EnsureSetup` 只负责把存档里残留的旧行摘掉，不再新增），
    ///     地下交易跑不跑完全由原版 `PlayerStore.HandleJanitorial()` 决定：
    ///     清洁服务解锁且勾选 + `exchangeManager.isExchangeUnlocked` + 未被 `BM_DISTRUSTED` 禁；
    ///   ⇒ 交易材料/成品现在走右侧「丢弃&交易」格（见 `NoTrashDiscard` 的交易作用域），
    ///     左侧主暗格里的存货不再被吃 —— 所以不需要开关了；
    ///   ⇒ 「每晚会生效两轮」由 `PerkPatches.NoTrashDoubleExchangePatch` 保证。
    /// </summary>
    internal static class UndergroundTradeService
    {
        // ⚠ 不能复用 `DSP_UNDERGROUND_TRADE`：那是 0.9.447 及以前的旧行 id，
        // `PerkPatches.RetireLegacyUndergroundService()` 每天都会把同 id 的行删掉。
        internal const string ServiceId = "DSP_UNDERGROUND_TRADE_TOGGLE";
        /// <summary>
        /// 2026-12-25 owner：删掉旧的「是否丢弃其中物品」勾选（原来的「清垃圾」夜间服务行 DSP_CLEAR_TRASH_TOGGLE）。
        /// 现在丢弃由右边新增的「丢弃」格承担，清洁服务勾了才清（见 NoTrashDiscard / NoTrashClearTrashPatch）。
        /// 这里留一个已退役 id，只用来把旧存档里的那行服务清掉。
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

        private static bool JanitorialOn()
        {
            try
            {
                var j = StoreService.GetJanitorialService();
                return j != null && j.unlocked && j.isUsing;
            }
            catch { return false; }
        }

        /// <summary>
        /// 2026-12-27 owner：「地下交易不再因为这个特质而选开了，回归到原版的时间节点的逻辑和判断。」
        /// 不再有我们这个「地下交易」开关 —— 跑不跑回原版的时间节点和判断
        /// （`PlayerStore.HandleJanitorial`：清洁服务已解锁且已勾选 + `exchangeManager.isExchangeUnlocked`
        ///  + 黑市没拉黑 `BM_DISTRUSTED`）。
        /// 这个方法现在只给 `NoTrashFilter` 的「走私暗格只收自己的东西（交易能跑的那晚例外）」问一句。
        /// </summary>
        internal static bool EnabledNow()
        {
            try
            {
                if (!JanitorialOn()) return false;
                var store = PlayerStore.Instance;
                if (store == null) return false;
                var em = store.exchangeManager;
                if (em == null || !em.isExchangeUnlocked) return false;
                return !StoreReputation.IsPerkUnlocked("BM_DISTRUSTED");
            }
            catch { return false; }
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

                // 2026-12-27 owner：「地下交易不再因为这个特质而选开了，回归到原版的时间节点的逻辑和判断。」
                //   ⇒ 我们这个「地下交易」夜间服务开关退役（连同更早的「清垃圾」/旧地下交易服务行），
                //     无论特质在不在、存档里有没有残留，都直接从服务表里摘掉。以后由原版
                //     `PlayerStore.HandleJanitorial()` 自己判断：清洁服务开着 + `isExchangeUnlocked`
                //     + 未 `BM_DISTRUSTED` → `exchangeManager.Reset(); HandleExchange();`。
                int removed = 0;
                for (int i = services.Count - 1; i >= 0; i--)
                {
                    var svc = services[i];
                    if (svc == null) continue;
                    if (svc.id == ServiceId || svc.id == ClearTrashServiceId || svc.id == LegacyTrashClearServiceId)
                    {
                        services.RemoveAt(i);
                        removed++;
                    }
                }
                if (removed > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 地下交易：服务表里的旧开关行已摘除 " + removed
                              + " 条（回归原版节点/判断，" + reason + "）");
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
