using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 电商：初始解锁市场委托 + 每天额外 1 个委托。
    ///
    /// 设计（按 owner 确认）：**第 1 天要有 2 个** —— 开局的"白送一个" + 当天的"每日额外一个"。
    ///   · 开局奖励：每个存档只发一次（mod data 标记 dsp_ecommerce_start_bonus），读档不会重复给
    ///   · 每日额外：每天 +1，和原版自己的派发并行（原版派多少都不影响这一条）
    ///
    /// 原版机制：
    ///   · 解锁 = NetworkUpgrade.Unlock() → UnlockAction 写 PlayerStore.marketplaceUnlockedDay（StartingOptions.EnsureUnlocks 负责）
    ///   · 派发 `StoreRequest.StartDay()`（StoreRequest.cs:48-65）前置：
    ///     `(skipIntro || dayCounter > 8) && IsMarketplaceRequestsUnlocked()` → 第 1–8 天原版不派，我们自己塞
    ///   · 原版每天随机派的是：上位区 8%（UL 稀有 75% / 慈善 25%）+ 下城区 4%（留夜 3 种）
    ///     + 革命军（周五 80% / 周一且同情者）4 选 1；另外剧情里程碑和事件各会额外派
    ///   · 塞委托 = StoreRequest.ActivateRequest(request, force: true)
    /// </summary>
    internal static class Ecommerce
    {
        private const string KeyStartBonusGiven = "dsp_ecommerce_start_bonus";
        /// <summary>「今天已经加过额外委托」的日标记（两个每日调用点共用，防重复）。</summary>
        private const string DailyKey = "dsp_ecommerce_daily_day";

        /// <summary>新开局 / 读档后调用：本存档还没领过"开局白送一个"就发一个。</summary>
        internal static void SetupAtStart()
        {
            if (!StartingOptions.Has(StartingOptions.PerkEcommerce)) return;

            try
            {
                var store = PlayerStore.Instance;
                if (store?.storeRequests == null) return;
                if (ModData.GetBool(KeyStartBonusGiven, false)) return;   // 已经领过

                if (ActivateOne())
                {
                    ModData.SetBool(KeyStartBonusGiven, true);
                    DiagSwitch.Log(Plugin.LogTag + " 电商：开局白送一个市场委托（板上共 " + store.storeRequests.Count + " 个）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 电商：开局塞委托失败 " + e.Message);
            }
        }

        /// <summary>每天额外 +1（与开局奖励、与原版派发都是并行的）。</summary>
        internal static void AddDailyRequest()
        {
            if (!StartingOptions.Has(StartingOptions.PerkEcommerce)) return;
            // owner 新稿（2026-11-11）：**每两天**多一个市场委托（原来是每天 +1）。
            // 用 dayCounter 奇偶判，稳定且可复现。
            int today = -1;
            try { today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { }
            if (today >= 0 && (today % 2) != 0) return;

            // ⚠ 去重（2026-11-13 审查发现）：这个函数有**两个**每天都会跑的调用点 ——
            // `StoreRequest.StartDay` 的 Postfix（`PerkPatches.EcommerceExtraRequestPatch`，每天必调）
            // 和 `Plugin.HandleShutterOpened`（开门）。以前只有奇偶门控、没有「今天已加过」，
            // 偶数天实际加 **2 个**、奇数天 0 个，与「每两天多 1 个」不符。
            if (today >= 0)
            {
                int done = -1;
                try { done = ModData.GetInt(DailyKey, -1); } catch { }
                if (done == today) return;
            }

            if (!ActivateOne()) return;

            if (today >= 0)
            {
                try { ModData.SetInt(DailyKey, today); } catch { }
            }

            var store = PlayerStore.Instance;
            DiagSwitch.Log(Plugin.LogTag + " 电商：今日额外委托 +1（day=" + today
                      + "，板上共 " + (store != null && store.storeRequests != null ? store.storeRequests.Count : -1) + " 个）");
        }

        /// <summary>兼容旧调用点。</summary>
        internal static void EnsureRequest() => AddDailyRequest();

        private static bool ActivateOne()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store?.storeRequests == null) return false;
                int before = store.storeRequests.Count;

                // 以前这里固定塞 `LowerWorkerStayAwakeRequest()` —— 那个池只有
                // caffeine_pill / energy_drink / zerochew 三种，于是「电商」每天多出来的委托
                // 永远是这几样（玩家反馈：50 天里翻来覆去就是咖啡因药丸和 Zero-Chu 药丸）。
                // 现在从原版几种通用模板里随机抽一个。
                //
                // ⚠ owner 2026-11-11：「不重复」这条规则**只对额外委托生效**。
                //   所以「已挂着的委托要走的物品」只在这里用来防撞车（最多试 6 次），
                //   正常市场委托那边已经不再受它限制了。
                var taken = BetterBroker.ActiveRequestItems();
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    var candidate = PickTemplate();
                    string req = null;
                    try { req = candidate != null ? candidate.requiredItem : null; } catch { }
                    if (!string.IsNullOrEmpty(req) && taken.Contains(req))
                    {
                        // 这条和板上已有的委托撞车了 → 换一个模板再试
                        continue;
                    }
                    StoreRequest.ActivateRequest(candidate, force: true);
                    bool added = store.storeRequests.Count > before;
                    if (added && !string.IsNullOrEmpty(req))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 电商：额外委托 " + req + " 不与已有委托重复（试了 "
                                  + (attempt + 1) + " 次）");
                    }
                    return added;
                }
                DiagSwitch.Log(Plugin.LogTag + " 电商：连续 6 次都撞到已有委托，这次就不加了");
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 电商：加委托失败 " + e.Message);
                return false;
            }
        }

        /// <summary>原版通用委托模板（不含剧情专属/阵营专属那些）。</summary>
        private static StoreRequest PickTemplate()
        {
            // 玩家「可爱的星星雨」反馈：电商 + 负责的掮客 一起开的时候，多出来的那条委托
            // 还是要玩家根本没有的东西（点名 kotton_fabric —— 就是「滤水的那个棉」）。
            //
            // 原因：下面这 7 个模板里，只有前 3 个被 BetterBroker 挂了 Postfix
            // （ULRareItemRequest / ULRareItemCharityRequest / LowerWorkerStayAwakeRequest）；
            // LLConstruction / LandlordSpecial / LandlordSpecial2 / LandlordSpecial3 的
            // requiredItem 是**写死**的（scrap_metal / scrap_metal / common_electronic / kotton_fabric），
            // 掮客的「按你手里的货重挑一件」完全碰不到 → 4/7 的概率出一条跟玩家库存无关的委托。
            // 所以开了掮客就只从「掮客能重写」的 3 个模板里抽（物品反正会被掮客换掉，
            // 差别只在标题/文案/期限/声望，不影响多样性）。
            if (BetterBroker.Active)
            {
                switch (UnityEngine.Random.Range(0, 3))
                {
                    case 0: return StoreRequestList.ULRareItemRequest();
                    case 1: return StoreRequestList.ULRareItemCharityRequest();
                    default: return StoreRequestList.LowerWorkerStayAwakeRequest();
                }
            }

            switch (UnityEngine.Random.Range(0, 7))
            {
                case 0: return StoreRequestList.ULRareItemRequest();
                case 1: return StoreRequestList.ULRareItemCharityRequest();
                case 2: return StoreRequestList.LowerWorkerStayAwakeRequest();
                case 3: return StoreRequestList.LLConstruction();
                case 4: return StoreRequestList.LandlordSpecial();
                case 5: return StoreRequestList.LandlordSpecial2();
                default: return StoreRequestList.LandlordSpecial3();
            }
        }
    }
}
