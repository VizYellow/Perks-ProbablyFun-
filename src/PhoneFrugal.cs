using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 高昂话费（0 点）：
    ///   · 拨打电话花费 10 信用点；钱不够就打不出去（owner 2026-11-18 按设计稿：20 → 10）
    ///   · 所有「电话上门服务」的商品/预算 +50%
    ///
    /// 「电话上门服务」的判定：客户 id 出现在某个电话联系人的 alias 里（Odin = wanted4，杰克逊 = inventor …）。
    ///   · 预算：Prefix on StoreClient.SetBudget
    ///   · 商品：Prefix on PlayerStore.AddDirectSellingItemToTable（按单补齐，见文件下半部分）
    /// </summary>
    internal static class PhoneFrugal
    {
        internal const int CallCost = 10;
        private const float BoostFactor = 1.5f;      // 商品 +50%
        private const float BudgetFactor = 1.25f;   // 预算 +25%（owner 新口径）

        /// <summary>这个 client id 是否属于电话上门服务。</summary>
        internal static bool IsPhoneSummoned(string clientIdentifier)
        {
            if (string.IsNullOrEmpty(clientIdentifier)) return false;

            // 送货员（红魔鬼/化学家/药商/采矿的 courrier*）只可能由电话订单产生，但原版没给它们配 alias。
            // 免费样品（courrierXxxFree）不算「电话上门服务」，不享受加成。
            if (clientIdentifier.StartsWith("courrier", StringComparison.OrdinalIgnoreCase))
            {
                // owner 2026-11-16 定稿：「令人心疼的话费就是加成所有，按照其描述执行」——
                // 稳定合作周二/周五自己送上门的送货员**也算**，照样 +50% 商品 / +25% 预算。
                return !clientIdentifier.EndsWith("Free", StringComparison.OrdinalIgnoreCase);
            }

            var dict = PlayerStore.Instance?.PhoneClientDict;
            if (dict == null) return false;
            foreach (var kv in dict)
            {
                var client = kv.Value;
                if (client == null || client.alias == null) continue;
                if (client.alias.Contains(clientIdentifier)) return true;
            }
            return false;
        }

        private static string CurrentClientIdentifier()
        {
            var inst = PlayerStore.Instance?.currentClientInstance;
            if (inst == null) return null;
            try { return inst.GetClientBlueprint()?.identifier; } catch { return null; }
        }

        // ---------------------------------------------------------------- 通话计费

        [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StartPhoneDialog))]
        internal static class CallCostPatch
        {
            private static bool Prefix(PhoneUIManager __instance, long currentNumber)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return true;

                // 稳定合作：打给经销商本来就不允许下单（对话会被换成一句说明），
                // 这通电话没有任何用处，就不该收通话费。
                if (StablePartnership.BlocksPhoneOrder(currentNumber))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 高昂话费：这笔是稳定合作屏蔽的经销商来电，不收通话费");
                    return true;
                }

                var store = PlayerStore.Instance;
                if (store == null) return true;
                if (store.playerCash < CallCost)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 高昂话费：现金不足 " + CallCost + "，打不出去");
                    // ⚠ 2026-11-24 玩家「日」报「成龙档：铃声结束后一直通话中、没有文本选项可点」。
                    //   根因就是这里：`return false` 把 `StartPhoneDialog` 整段跳过了，但
                    //   `HandleCall → StartPhoneDialogSequence` 已经把状态文案改成「通话中」，
                    //   于是界面卡在「通话中」又没有对话、没有选项。
                    //   补一刀：释放通话界面（回到 ready），别再让玩家卡死。
                    try { if (__instance != null) __instance.OnPhoneDialogEnd(false); } catch { }
                    return false;
                }

                store.playerCash -= CallCost;
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：通话费 -" + CallCost + "，余 " + store.playerCash);
                return true;
            }
        }

        // ---------------------------------------------------------------- 对话里的件数也改成实际值
        // 原版下单文案把件数写死在调用参数里，例如：
        //   red_imp_order1(8,1) / red_imp_order2(16,2)   ← 单位是"支"（1箱=8支）
        //   chem_order1(8,1)   / chem_order2(16,2)
        //   mining_order1(6,1) / mining_order2(12,2)
        //   pharma_order1(5,1) / pharma_order2(9,2)      ← 原版大单文案本身写的是 9（实际送 10）
        // 补货后实际件数是 ceil(1.5N)，所以文案也要跟着改，否则玩家按 8 支算钱会懵。
        private static readonly Dictionary<string, int> BoostedOrderQuantities = new Dictionary<string, int>
        {
            { "red_imp_order1", 16 }, { "red_imp_order2", 24 },   // 1箱(8支)→2箱(16支) / 2箱→3箱(24支)
            { "chem_order1", 12 },    { "chem_order2", 24 },      // 8→12 / 16→24
            { "mining_order1", 9 },   { "mining_order2", 18 },    // 6→9  / 12→18
            { "pharma_order1", 8 },   { "pharma_order2", 15 },    // 5→8  / 10→15（实际送 10，补到 15）
        };

        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetLocalizedDialoguePhone))]
        internal static class DialogueQuantityPatch
        {
            private static void Prefix(string key, ref object[] arguments)
            {
                // ⚠ 这里必须 try/catch：`LocHelper.GetLocalizedDialoguePhone` 可能在**静态构造**里被调到
                // （WaterFeatureHelper 的 cctor 就会调 LocHelper），此时 StartingOptions.Has → PlayerStore.Instance
                // 会触发构造 → 重入 → TypeInitializationException → 整个 PatchAll 失败、模组不加载。
                // 2026-11-23 的 0.9.704/0.9.705 崩溃（NewWorld 的文案后置）就是同一类，别在文案钩子里裸调 Has()。
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return;
                    if (string.IsNullOrEmpty(key) || arguments == null || arguments.Length == 0) return;
                    if (!BoostedOrderQuantities.TryGetValue(key, out var boosted)) return;

                    object original = arguments[0];
                    arguments[0] = boosted;
                    DiagSwitch.Log(Plugin.LogTag + " 高昂话费：对话件数 " + key + " " + original + " → " + boosted);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 预算 +25%

        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.SetBudget), new[] { typeof(int) })]
        internal static class BudgetBoostPatch
        {
            private static void Prefix(StoreClient __instance, ref int budget)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return;
                if (__instance == null) return;
                if (!IsPhoneSummoned(__instance.identifier)) return;

                int boosted = Mathf.CeilToInt(budget * BudgetFactor);   // 「向上取整」，预算 +25%
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：上门客户 " + __instance.identifier
                          + " 预算 " + budget + " → " + boosted);
                budget = boosted;
            }
        }

        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.SetClientBudget), new[] { typeof(int) })]
        internal static class ClientBudgetBoostPatch
        {
            private static void Prefix(StoreClient __instance, ref int amount)
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return;
                if (__instance == null) return;
                if (!IsPhoneSummoned(__instance.identifier)) return;
                amount = Mathf.CeilToInt(amount * BoostFactor);
            }
        }

        // ---------------------------------------------------------------- 商品 +50%
        // 送货员的件数写死在各自对话回调里，没有可注入的数量参数 → 在「物品落地」这一层补货。
        // 规则按原版每一单的实际件数写死（见 GetPlan），统一 **ceil(1.5N)**：
        //   啤酒：1 箱→2 箱、2 箱→3 箱（正好也是各 +1 箱）
        //   梦尘：8→12、16→24     矿石：6→9、12→18     粉针：5→8、10→15
        //   免费样品（courrierXxxFree）不享受加成，GetPlan 里没有它们。
        //
        // owner 定稿（2026-11-11）：「二档就是两趟，一趟 9 个」。
        //   矿业二档 = 原版 12 件、加成后 18 件 → 第一趟只放一半（9），第二趟补另外 9 件。
        //   一档（加成后放得下）不拆，一次送完。

        private static int _deliveredThisVisit;   // 原版这一单已经调用了几次
        private static string _visitKey;          // 当前这一趟的键（day|clientId）

        // ---- 每一趟的额度 ----
        private static int _planActual;        // 原版这一单会调用几次 AddDirectSellingItemToTable
        private static int _totalThisVisit;    // 加成后的总件数（两趟加起来应该等于它）
        private static int _vanillaAllow;      // 这一趟还允许原版放几件
        private static int _boostAllow;        // 这一趟还允许我们补几件
        private static int _placedThisVisit;   // 这一趟实际放下的件数
        private static bool _settledThisVisit; // 这一趟已经结算过
        private static string _deliveredIdentifier;

        /// <summary>某一单原版会送几件、该补几件。</summary>
        private static (int actual, int extra) GetPlan(string courierId, int stockType)
        {
            switch (courierId)
            {
                case "courrierRedImp": return (stockType == 0 ? 1 : 2, 1);   // 1 箱→2 箱 / 2 箱→3 箱
                case "courrierChem": return stockType == 0 ? (8, 4) : (16, 8);
                case "courrierMining": return stockType == 0 ? (6, 3) : (12, 6);
                case "courrierPharma": return stockType == 0 ? (5, 3) : (10, 5);
                default: return (0, 0);
            }
        }

        private static int StockTypeOf(string courierId)
        {
            try
            {
                switch (courierId)
                {
                    case "courrierRedImp": return StorePhoneClient.GetBrewerPhoneClient().stockType;
                    case "courrierChem": return StorePhoneClient.GetChemPhoneClient().stockType;
                    case "courrierMining": return StorePhoneClient.GetMiningPhoneClient().stockType;
                    case "courrierPharma": return StorePhoneClient.GetPharmaPhoneClient().stockType;
                    default: return 0;
                }
            }
            catch { return 0; }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.AddDirectSellingItemToTable),
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class GoodsBoostPatch
        {
            private static bool Prefix(PlayerStore __instance, GameItem gameItem, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat)
            {
                if (gameItem == null) return true;
                return DeliverIntercept(__instance, gameItem.identifier, isOwend, isStolen, ignorePerk, forcedHeat);
            }
        }

        // 关键：原版送货员有两套入口 ——
        //   · 啤酒/梦尘部分走 GameItem 重载（PreBuiltItemHelper.FullBeer() 等）
        //   · 粉针/矿石等是 `AddDirectSellingItemToTable("pink_injector")` 的**字符串重载**
        // 只补 GameItem 重载的话，粉针(5→8)、梦尘(8→12)、矿石(6→9) 都不会生效（实测就是这样）。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.AddDirectSellingItemToTable),
            new[] { typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class GoodsBoostStringPatch
        {
            private static bool Prefix(PlayerStore __instance, string identifier, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat)
            {
                if (string.IsNullOrEmpty(identifier)) return true;
                return DeliverIntercept(__instance, identifier, isOwend, isStolen, ignorePerk, forcedHeat);
            }
        }

        /// <summary>
        /// 送货总入口（Prefix）。**所有计数都在这里**，不依赖 Postfix ——
        /// Harmony 2 里 Prefix 返回 false 之后 Postfix 到底还跑不跑要看法器实现，
        /// 把「这一单叫了几次」交给 Prefix 数才稳。
        ///
        ///   ① 第二趟（补送）：原版整单逐件拦掉，按欠的件数补齐；
        ///   ② 第一趟：只放「这一趟的额度」（二档 = 总数的一半），多出来的拦掉留给第二趟；
        ///   ③ 这一单的最后一次调用 → SettleVisit（补 +50% 的货 / 安排第二趟）。
        /// </summary>
        private static bool DeliverIntercept(PlayerStore store, string identifier, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat)
        {
            if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return true;
            string courier = CurrentClientIdentifier();
            if (string.IsNullOrEmpty(courier) || !IsPhoneSummoned(courier)) return true;

            // ---------- ① 第二趟（补送）----------
            if (_followUpMode && courier == _followUpCourier)
            {
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                if (today != _followUpDay || _followUpBlockLeft <= 0)
                {
                    _followUpMode = false;
                    return true;
                }
                _followUpBlockLeft--;
                if (!_followUpDelivered)
                {
                    _followUpDelivered = true;
                    int want = _followUpMissing;
                    int placed = 0;
                    for (int i = 0; i < want; i++)
                    {
                        if (!TryDuplicate(store, _followUpId, isOwend, isStolen, ignorePerk, forcedHeat)) break;
                        placed++;
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 高昂话费：第二趟只补欠的 " + want + " 件，实际放下 " + placed + " 件"
                              + (placed < want ? "（柜台又满了，" + (want - placed) + " 件没放下，记账等下次）" : ""));
                    // 没放完就继续记账：换天后由 RecoverPending 直接塞进主物品栏，绝不少给。
                    int left = Math.Max(0, want - placed);
                    if (left == 0) ClearPending(_followUpCourier);
                    else PersistPending(_followUpCourier, today, _followUpId, left);
                }
                return false;   // 原版这一件拦掉
            }

            // ---------- ② 第一趟 ----------
            BeginVisit(courier);
            if (_planActual <= 0) return true;          // 不是我们管的单，照原版

            _deliveredThisVisit++;                      // 原版第几次调用（放行与拦掉都算）
            _deliveredIdentifier = identifier;

            bool allow = false;
            if (_vanillaAllow > 0)
            {
                _vanillaAllow--;
                _placedThisVisit++;
                allow = true;
            }
            else
            {
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：" + courier + " 这一趟只放一半，这件原版货拦掉留给第二趟");
            }

            // ---------- ③ 这一单送完 → 结算 ----------
            if (_deliveredThisVisit >= _planActual && !_settledThisVisit)
            {
                _settledThisVisit = true;
                SettleVisit(store, courier, isOwend, isStolen, ignorePerk, forcedHeat);
            }
            return allow;
        }

        /// <summary>一趟送完时的结算：把这一趟该补的货补上，剩下的安排第二趟。</summary>
        private static void SettleVisit(PlayerStore store, string courierId, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat)
        {
            try
            {
                int put = 0;
                while (_boostAllow > 0)
                {
                    _boostAllow--;
                    if (!TryDuplicate(store, _deliveredIdentifier, isOwend, isStolen, ignorePerk, forcedHeat)) break;
                    _placedThisVisit++;
                    put++;
                }

                int missing = _totalThisVisit - _placedThisVisit;
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：" + courierId + " 本单共 " + _totalThisVisit + " 件，这一趟放下 "
                          + _placedThisVisit + " 件（其中补货 " + put + " 件）"
                          + (missing > 0 ? "，剩 " + missing + " 件留给第二趟" : ""));
                if (missing > 0) ScheduleFollowUp(courierId, _deliveredIdentifier, missing);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 高昂话费：补货失败 " + e.Message);
            }
        }

        /// <summary>每次换天/换人就按这一单重算「这趟放多少」。Prefix 反复调用时是幂等的。</summary>
        private static void BeginVisit(string courierId)
        {
            int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
            string key = day + "|" + courierId;
            if (key == _visitKey) return;

            _visitKey = key;
            _deliveredThisVisit = 0;
            _deliveredIdentifier = null;
            _placedThisVisit = 0;
            _settledThisVisit = false;
            _vanillaAllow = int.MaxValue;      // 默认不拦任何原版货（没有加成就照旧）
            _boostAllow = 0;
            _planActual = 0;
            _totalThisVisit = 0;

            if (!IsPhoneSummoned(courierId)) return;
            int stockType = StockTypeOf(courierId);
            var plan = GetPlan(courierId, stockType);
            if (plan.extra <= 0) return;

            _planActual = plan.actual;
            _totalThisVisit = plan.actual + plan.extra;

            // owner 2026-11-12 定稿：**只有矿业的二档拆两趟**（化学 / 药商的二档改回一次送完）。
            //   历史：0.9.x 一路从「只有矿 2 拆」扩到「化学二档、药商二档也拆」，现在收回到只有矿。
            bool split = stockType != 0 && courierId == "courrierMining";

            if (!split)
            {
                // 一次送完（原版全部 + 我们的 +50% 补货）；
                // 柜台真放不下时，结算发现的差额会走第二趟补送。
                _vanillaAllow = plan.actual;
                _boostAllow = plan.extra;
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：" + courierId + " 一次送完 —— 原版 " + plan.actual
                          + " 件 + 补货 " + plan.extra + " 件 = " + _totalThisVisit + " 件");
                return;
            }

            // 拆两趟，第一趟只放一半（向上取整）
            int first = (_totalThisVisit + 1) / 2;
            _vanillaAllow = Math.Min(plan.actual, first);
            _boostAllow = Math.Max(0, first - plan.actual);
            DiagSwitch.Log(Plugin.LogTag + " 高昂话费：" + courierId + " 二档拆两趟 —— 总共 " + _totalThisVisit
                      + " 件，第一趟放 " + first + " 件（原版允许 " + _vanillaAllow + " 件 + 补货 " + _boostAllow + " 件）");
        }

        // ---------------------------------------------------------------- 第二趟（补送）
        private static int _followUpMissing;
        private static string _followUpId;
        private static bool _followUpScheduled;
        private static string _followUpCourier;
        private static bool _followUpMode;
        private static bool _followUpDelivered;
        private static int _followUpBlockLeft;
        private static int _followUpDay = -1;

        /// <summary>
        /// 造第二趟：把欠的件数记下来，同一趟只补一次。
        /// 玩家反馈（2026-11-11）：二档订矿石，第一趟 12 件、第二趟又整单送 12 件 → 一共 24 件。
        /// 原因：造的是**一整个新送货员**，原版那套「整单送货」会从头再跑一遍。
        /// 现在第二趟把原版的整单送货**逐件拦掉**（按 GetPlan().actual 计数），只补欠的那几件。
        /// </summary>
        private static void ScheduleFollowUp(string courierId, string identifier, int missing)
        {
            try
            {
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                // 「今天已经排过一趟补送」按天重置 —— 以前这个 bool 一旦置 true 就再也没复位。
                if (_followUpScheduled && _followUpDay == today) return;

                // ⚠ 标记必须在**真正排上之后**才落。
                //   以前是先 `_followUpScheduled = true` 再判 mgr/client 是否为空：
                //   `mgr == null` 或 `client == null` 时直接 return，标记却已经落下
                //   → 当天再也不会安排第二趟，剩下那一半永久丢（玩家「侃大山的愚公」2026-11-15 报的
                //     「有时一天送两次，有时只送一次」就是这条）。
                var mgr = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientManager : null;
                if (mgr == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 高昂话费：队列管理器不在，第二趟这次排不上（开门/读档会补）");
                    return;
                }
                var client = StoreClientListDict.CreateStoreClient(courierId);
                if (client == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 高昂话费：第二次上门造不出来（" + courierId + "）");
                    return;
                }

                _followUpScheduled = true;
                _followUpDay = today;
                _followUpMissing = missing;
                _followUpId = identifier;
                // 欠货写进存档：clientStack 不进存档（StoreClientManager.cs:7-8）、
                // `_followUpMode` 这些静态量读档就清零，所以中途存档再读回来第二趟必丢。
                PersistPending(courierId, today, identifier, missing);
                // 台词：这是剩下的一半。
                try
                {
                    client.mainDialogue.SetText(client.displayName, Txt.Get("dsp_phone_bill_half_2"));
                }
                catch { }
                mgr.AddNextClient(client);

                _followUpCourier = courierId;
                _followUpMode = true;
                _followUpDelivered = false;
                int actual = 0;
                try { actual = GetPlan(courierId, StockTypeOf(courierId)).actual; } catch { }
                _followUpBlockLeft = Math.Max(1, actual);

                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：安排 " + courierId + " 当天再进一次，只补 " + missing
                          + " 件（原版整单 " + _followUpBlockLeft + " 件会被拦掉）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 高昂话费：安排第二次上门失败 " + e.Message);
            }
        }

        /// <summary>
        /// 今天这个送货员的「补送那趟」是不是已经排好、还没送完。
        /// 厂商副业要用它来让路：owner 2026-11-12 定「矿2 的时候，话费的二次来访优先于厂商副业」——
        /// 也就是副产品不另开一趟，改搭补送那趟顺带上柜台。
        /// </summary>
        internal static bool FollowUpPending(string courierId)
        {
            try
            {
                if (!_followUpScheduled || !_followUpMode || _followUpDelivered) return false;
                if (!string.Equals(_followUpCourier, courierId, StringComparison.Ordinal)) return false;
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                return _followUpDay == today;
            }
            catch { return false; }
        }

        /// <summary>
        /// 补一件货。**返回值 = 是否真的放上柜台**（放不下就是 false）。
        /// 以前用 void 版 `AddDirectSellingItemToTable`，柜台塞满时原版直接把物品销毁
        /// （日志 `Destroyed unplaced items … front counter full`），玩家订 18 个只拿到 12 个
        /// 还以为是数量算错（2026-11-11 反馈）。现在改用 `TryAdd…` 版本拿到成败。
        /// </summary>
        private static bool TryDuplicate(PlayerStore store, string identifier, bool isOwend, bool isStolen, bool ignorePerk, int forcedHeat)
        {
            if (string.IsNullOrEmpty(identifier)) return false;

            // 整箱啤酒：用成品构造，否则会补出一只空箱
            if (identifier == "beerCase")
            {
                if (store.TryAddDirectSellingItemToTable(PreBuiltItemHelper.FullBeer(), isOwend, isStolen, ignorePerk, forcedHeat))
                    return true;
            }
            else if (store.TryAddDirectSellingItemToTable(identifier, isOwend, isStolen, ignorePerk, forcedHeat))
            {
                return true;
            }

            // ⚠ 柜台放不下时，原版 `TryAddDirectSellingItemToTable(GameItem)` 走的是
            //   `GraphUtils.TryAcceptAllOrDestroy(frontInvinvElement, …)` —— **直接销毁**。
            //   玩家「侃大山的愚公」2026-11-15 报的「有时无法携带 18 个矿」就是这批被吞掉的货。
            //   这里退一步：塞进主物品栏，数量一件不少，只是不在柜台上。
            return TryIntoMainInventory(identifier, isOwend);
        }

        /// <summary>把一件货塞进主物品栏（柜台满时的兜底）。返回是否真的放进去。</summary>
        private static bool TryIntoMainInventory(string identifier, bool isOwend)
        {
            try
            {
                var item = identifier == "beerCase" ? PreBuiltItemHelper.FullBeer() : DirectoryMaster.Item(identifier);
                if (item == null) return false;
                GeneralHelper.SetItemOwned(item, isOwend);
                var inv = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.invElement : null;
                if (inv == null) return false;
                // `TryAcceptAll` 返回「没放进去的数量」，0 = 成功
                if (GraphUtils.TryAcceptAll(inv, item) != 0) return false;
                DiagSwitch.Log(Plugin.LogTag + " 高昂话费：柜台放不下 " + identifier + " → 已放进主物品栏（数量不丢）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 高昂话费：退到主物品栏失败 " + e.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- 欠货持久化 + 换天补送
        //
        // 为什么需要：+50% 的「矿业二档 18 件」是拆两趟送的（owner 2026-11-11 定稿「一趟 9 个」）。
        // 第二趟的调度状态全在静态字段里，而等待队列 `clientStack` 不进存档
        // （StoreClientManager.cs:7-8）—— 所以玩家在两趟之间存档再读回来，第二趟必丢 9 件。
        // 现在把「欠几件、欠的是什么」写进存档（ModData 按存档分区），
        // 同一天 → 重新排第二趟；已经换天 → 直接塞进主物品栏，一件不少。
        private const string PendingKeyPrefix = "dsp_phone_pending_";

        private static readonly string[] PendingCouriers =
        {
            "courrierRedImp", "courrierChem", "courrierMining", "courrierPharma",
        };

        private static void PersistPending(string courierId, int day, string identifier, int missing)
        {
            try
            {
                if (string.IsNullOrEmpty(courierId) || missing <= 0) { ClearPending(courierId); return; }
                ModData.Set(PendingKeyPrefix + courierId, day + "|" + identifier + "|" + missing);
            }
            catch { }
        }

        private static void ClearPending(string courierId)
        {
            try
            {
                if (string.IsNullOrEmpty(courierId)) return;
                ModData.Set(PendingKeyPrefix + courierId, "");
            }
            catch { }
        }

        private static bool TryReadPending(string courierId, out int day, out string identifier, out int missing)
        {
            day = -1; identifier = null; missing = 0;
            try
            {
                string raw = ModData.Get(PendingKeyPrefix + courierId, "");
                if (string.IsNullOrEmpty(raw)) return false;
                var parts = raw.Split('|');
                if (parts.Length < 3) return false;
                if (!int.TryParse(parts[0], out day)) return false;
                identifier = parts[1];
                if (!int.TryParse(parts[2], out missing)) return false;
                return missing > 0 && !string.IsNullOrEmpty(identifier);
            }
            catch { return false; }
        }

        /// <summary>开门 / 读档调用：把上一趟没送完的货补上（幂等，没有欠货就什么都不做）。</summary>
        internal static void RecoverPending(string reason)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return;
                var station = StoreStation.Instance;
                var store = PlayerStore.Instance;
                if (station == null || store == null) return;
                int today = station.dayCounter;

                for (int i = 0; i < PendingCouriers.Length; i++)
                {
                    string courier = PendingCouriers[i];
                    if (!TryReadPending(courier, out int day, out string identifier, out int missing)) continue;

                    // 同一天：把第二趟重新排上（读档把内存状态清了，欠货还在存档里）
                    if (day == today && !FollowUpPending(courier))
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 高昂话费：发现欠货 " + missing + " 件（" + courier
                                  + "，第 " + day + " 天）→ 重新排第二趟（" + reason + "）");
                        _followUpScheduled = false;      // 允许重新排
                        ScheduleFollowUp(courier, identifier, missing);
                        continue;
                    }

                    // 已经换天：送货员不会再来，直接把欠货塞进主物品栏
                    if (day != today)
                    {
                        int placed = DeliverPendingToInventory(identifier, missing);
                        DiagSwitch.Log(Plugin.LogTag + " 高昂话费：第 " + day + " 天的欠货 " + missing + " 件（" + identifier
                                  + "）已换天，直接补进主物品栏 " + placed + " 件（" + reason + "）");
                        if (placed >= missing) ClearPending(courier);
                        else PersistPending(courier, today, identifier, missing - placed);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 高昂话费：补送欠货失败 " + e.Message);
            }
        }

        private static int DeliverPendingToInventory(string identifier, int count)
        {
            int done = 0;
            for (int i = 0; i < count; i++)
            {
                if (!TryIntoMainInventory(identifier, true)) break;
                done++;
            }
            return done;
        }
    }
}
