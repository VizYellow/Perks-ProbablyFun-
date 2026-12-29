using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 经销商专精：额外四位独特供货商（owner 2026-12-09 新稿）。
    ///
    /// 与**原版四家**（红魔鬼酿酒厂 / 下城区化学家 / 上层区药商 / GP采矿合作社）的区别：
    ///   · 不需要把东西**强制全买**（原版靠 `isRegularSellDisable` 那一套卡着）；
    ///   · **没有分档位**（原版有 stockType 0/1/2，我们只有一档货）；
    ///   · 都是**次日达**（对话里直接 `QueueFuturClient(…, 1)`）；
    ///   · 一律 **批发 -20%**（复用原版的 `storeClient.wholesaleDiscount` / `isOfferWholesale` 机制）；
    ///   · 冷却 **3 天**。
    ///
    /// 反编译核实的接入点（`_dump\game\_global\`）：
    ///   ① 电话联系人 = `StorePhoneClient`（字段 `dialogFuncId / cooldownDuration / phoneClientType`），
    ///      注册进 `PlayerStore.PhoneClientDict`（键是电话号码 long）；
    ///   ② 电话对话 = `PhoneClientList.DialogFuncs`（**public static** 字典，可运行时加键）；
    ///   ③ 送货客户 = `StoreClientListDict.storeClientDict`（**public static** 字典，
    ///      键是 `QueueFuturClient` 用的 identifier，值是 `Func<StoreClient>`）；
    ///   ④ 批发价 = `storeClient.isOfferWholesale = true` + `storeClient.wholesaleDiscount = -20`
    ///      （原版 `CreateCourrierChem` 就是这么写的，见 `StoreClientListSupplier.cs:146`）；
    ///   ⑤ 举报后不再接电话 = `storeClient.onReportAction` 里把 `phoneState` 设成 `NotResponding`。
    ///
    /// ⚠ 两位角色在本体里**本来就存在**（不用我们造）：
    ///   · 屠夫 `name_the_butcher`（`StoreClientListWanted.cs:142/204`，通缉 450）
    ///   · 李北文 `name_li_bei_wen`（`StoreClientListWanted.cs:1074/1313`，通缉 400）
    ///   · 13区卡特尔用**卡特尔接头人**的立绘：`SpriteDict.GetCartelHandlerSpriteName()` → "cartel_handler"
    ///   · 乔治奥 `CorporateSheet.GEORGIO`（制造商身份，立绘走 `SpriteDict` 同名方法）
    /// </summary>
    internal static class DistributorSuppliers
    {
        // ---------------------------------------------------------------- 常量

        /// <summary>四位新供货商的电话号码（避开原版已占用的 8376/8815/56371/4615/3319/51189）。</summary>
        internal const long ButcherNumber = 74631;
        internal const long LiBeiWenNumber = 54872;
        internal const long CartelNumber = 13313;      // 「13区」，好记
        internal const long GeorgioNumber = 43674;

        /// <summary>新四位统一冷却 3 天（owner 新稿）。</summary>
        internal const int SupplierCooldownDays = 3;

        /// <summary>解锁主要职业后拿到的电话，冷却 6 天（owner 新稿）。</summary>
        internal const int JobSupplierCooldownDays = 6;

        /// <summary>批发折扣（负数 = 降价 20%）。</summary>
        internal const int WholesaleDiscount = -20;

        /// <summary>
        /// 电话叫来时货上的**友情价**价格系数（owner 2026-12-13：-5%）。
        /// 语义与 `Vanessa.PricePercent` 一致：正=加价 / 负=折扣；用法 `ItemFeatureList.Discount(FriendPricePercent)`
        /// 再 `SetValueModifier(FriendPricePercent)`（原版工厂已设 preExposed，这里补 valueModifier 防「暴露后变回原价」）。
        /// </summary>
        internal const int FriendPricePercent = -5;

        /// <summary>13区卡特尔被举报时扣的治安部声望（owner 2026-12-09 原稿：扣 10 点）。</summary>
        internal const int CartelReportRepPenalty = 10;

        // identifier：电话对话键 / 送货客户键
        internal const string ButcherDialogId = "dsp_butcher";
        internal const string LiDialogId = "dsp_li_bei_wen";
        internal const string CartelDialogId = "dsp_cartel13";
        internal const string GeorgioDialogId = "dsp_georgio";

        internal const string ButcherClientId = "dsp_courrier_butcher";
        internal const string LiClientId = "dsp_courrier_li";
        internal const string CartelClientId = "dsp_courrier_cartel";
        internal const string GeorgioClientId = "dsp_courrier_georgio";

        /// <summary>是否装着经销商专精（决定这套东西要不要生效）。</summary>
        internal static bool Active
        {
            get
            {
                try { return StartingOptions.IsDistributorScenario(); } catch { return false; }
            }
        }

        // ---------------------------------------------------------------- 注册

        /// <summary>
        /// 装一次：注册四位电话联系人 + 四个电话对话 + 四个送货客户。
        /// 幂等（`_registered` 闸）；任何一步失败只丢那一条，不影响别的。
        /// 调用点：经销商开局、读档、每次开门（`PlayerStore.PhoneClientDict` 可能被重建）。
        /// </summary>
        internal static void EnsureRegistered(string reason)
        {
            if (!Active) return;
            try
            {
                RegisterPhoneClients(reason);
                RegisterDialogFuncs(reason);
                RegisterCourierFactories(reason);
                ApplyOpeningCooldownsOnce(reason);
                MarkFirstMeetingsSkipped(reason);
                ApplyLiTakeover(reason);   // 2026-12-27：李北文剧情完成（老档）→ 阿希什接手显示名
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：注册失败 " + e.Message);
            }
        }

        private const string OpeningCooldownKey = "dsp_supplier_opening_cooldown_done";

        /// <summary>2026-12-21 Repulse：把抽到的两位（电话号码）持久化 —— 静态 _openA/_openB 读档/重启即失，重排就找不到是谁。</summary>
        private const string OpeningPairKeyA = "dsp_supplier_opening_pair_a";
        private const string OpeningPairKeyB = "dsp_supplier_opening_pair_b";

        private static string VisitedBaseKey(string courierId) { return "dsp_supplier_opening_visbase_" + courierId; }

        /// <summary>
        /// 开局那一次（owner 2026-12-09 新稿）：
        ///   「游戏开始时，会有随机两位供货商陷入 1 天、2 天的冷却，
        ///     而且直接排到队列的最前（类似原版被展示柜吸引的顾客的位置）。」
        ///
        /// 做法：
        ///   ① 在四位里随机挑两位，分别设 `currentCooldown = 1` / `2`（**只设一次**，用
        ///     `dsp_supplier_opening_cooldown_done` 落账，读档不重设）；
        ///   ② 把这两位「已经被叫过、正在来的路上」的送货客户塞进客户队列**最前**
        ///      （`StoreClientManager.AddNextClient` 内部就是 `clientStack.Insert(0, …)`，与
        ///      原版「展示柜吸引来的顾客插队」同一个落点）。
        ///
        /// ⚠ 2026-12-14 深审 P1：② 用**独立的、按供货商各一个**的 ModData 键
        ///   （`dsp_supplier_opening_queued_<courierId>`），不再由同一个一次性标记一票否决 ——
        ///   以前 ① 一设冷却就置位，而开局那一刻 storeClientManager 往往未就绪（queued 恒 false），
        ///   于是②**在大多数存档里永远不发生、且永不重试**，玩家看到的「开局两位直接上门」根本不来。
        ///   现在：冷却和插队分开记账；插队每次调用时对「还没插过队」的那两位重试，成功才落各自标记。
        /// </summary>
        private static void ApplyOpeningCooldownsOnce(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store?.PhoneClientDict == null) return;

                var numbers = new List<long> { ButcherNumber, LiBeiWenNumber, CartelNumber, GeorgioNumber };

                // ① 抽两位并设冷却 —— 只做一次（用固定数组缓存抽签结果，重试时还是同两位）
                EnsureOpeningPair(numbers);

                // ② 把这两位排到队首 —— 每位一个独立标记，成功才落账；失败下次再试
                bool queued = false;
                foreach (int i in new[] { _openA, _openB })
                {
                    if (i < 0) continue;
                    long num = numbers[i];
                    string courierId = CourierIdOf(num);
                    if (string.IsNullOrEmpty(courierId)) continue;
                    if (ModData.GetBool(QueuedKey(courierId), false)) continue;   // 这位已经插过队了
                    try
                    {
                        var mgr = store.storeClientManager;
                        if (mgr != null
                            && StoreClientListDict.storeClientDict != null
                            && StoreClientListDict.storeClientDict.TryGetValue(courierId, out var factory)
                            && factory != null)
                        {
                            mgr.AddNextClient(factory());
                            ModData.SetBool(QueuedKey(courierId), true);
                            ModData.SetInt(VisitedBaseKey(courierId), VisitedCount(courierId));   // 入队时的到访计数（读档判断是否已来过）
                            queued = true;
                            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：开局把 " + courierId
                                       + " 排到客户队列最前（" + reason + "）");
                        }
                    }
                    catch (Exception e2)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 经销商供货商：开局插队失败 " + e2.Message);
                    }
                }
                if (!queued)
                {
                    // 不报错、不重抽：下次 EnsureRegistered 还会再来试这两位
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：开局冷却设置失败 " + e.Message);
            }
        }

        /// <summary>
        /// 2026-12-21 Repulse：自媒体商家开局随机两位特殊供货商上门，读「第一天·上门前」的存档后它们不来了。
        /// 根因：`clientStack` 是 `[ES3NonSerializable]`（不进存档），读档后已排的队被清空；
        ///   而 `dsp_supplier_opening_queued_<cid>` 是持久 ModData=true → `ApplyOpeningCooldownsOnce`
        ///   以为「已插过队」直接跳过，永不重排。
        /// 修法：读档后若「已排过」但这位还没真正到过场（`permanentClientTracker` 计数 == 入队基线），
        ///   清掉 QueuedKey；紧接着 `EnsureUnlocks → EnsureRegistered` 会重排（幂等，走原插队逻辑）。
        ///   到过场的（计数 > 基线）不动，避免重复上门。
        /// </summary>
        internal static void OnGameLoaded(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var mgr = store?.storeClientManager;
                if (mgr == null) return;
                int a = ModData.GetInt(OpeningPairKeyA, 0);
                int b = ModData.GetInt(OpeningPairKeyB, 0);
                foreach (int num in new[] { a, b })
                {
                    if (num <= 0) continue;
                    string cid = CourierIdOf(num);
                    if (string.IsNullOrEmpty(cid)) continue;
                    if (!ModData.GetBool(QueuedKey(cid), false)) continue;
                    int visited = VisitedCount(cid);
                    int baseline = ModData.GetInt(VisitedBaseKey(cid), -1);
                    // ⚠ 2026-12-21 复查 LC-2：0.9.946 前的旧档没有基线键（默认 -1）。
                    //   旧写法对 baseline<0 直接放行清标记 → 已经来过（visited>0）的旧档也会被重排一次。
                    //   旧档缺基线时只能靠计数判断：visited>0 = 已经来过，保守不动；visited==0 才重排。
                    bool alreadyVisited = baseline >= 0 ? visited > baseline : visited > 0;
                    if (alreadyVisited) continue;     // 已经来过了，不重复排
                    ModData.SetBool(QueuedKey(cid), false);              // 队丢了 → 让 EnsureRegistered 重排
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：读档发现 " + cid
                              + " 开局排的队丢了（visited=" + visited + "/base=" + baseline + "）→ 重排（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：读档补排失败 " + e.Message);
            }
        }

        private static int VisitedCount(string courierId)
        {
            try
            {
                var tracker = PlayerStore.Instance?.storeClientManager?.permanentClientTracker;
                if (tracker != null && tracker.TryGetValue(courierId, out var v)) return v;
            }
            catch { }
            return 0;
        }

        /// <summary>开局那两位是谁（同一次抽签，重试插队时用同一对，不重新抽）。</summary>
        private static int _openA = -1, _openB = -1;

        /// <summary>「这位供货商的开局插队已完成」的 ModData 键（按供货商各一个）。</summary>
        private static string QueuedKey(string courierId) { return "dsp_supplier_opening_queued_" + courierId; }

        /// <summary>
        /// 抽那两位并设冷却（只做一次）。抽签结果缓存在 `_openA/_openB`，
        /// 冷却落账用 `OpeningCooldownKey`；插队不再依赖它（各自用 `QueuedKey`）。
        /// </summary>
        private static void EnsureOpeningPair(List<long> numbers)
        {
            try
            {
                // 2026-12-21 Repulse：静态 _openA/_openB 读档/重启就没了 —— 抽签结果也存 ModData，读回来
                if (_openA < 0 || _openB < 0)
                {
                    int sa = ModData.GetInt(OpeningPairKeyA, 0);
                    int sb = ModData.GetInt(OpeningPairKeyB, 0);
                    int ia = numbers.IndexOf((long)sa);
                    int ib = numbers.IndexOf((long)sb);
                    if (ia >= 0 && ib >= 0 && ia != ib) { _openA = ia; _openB = ib; }
                }
                if (ModData.GetBool(OpeningCooldownKey, false)) return;
                var store = PlayerStore.Instance;
                if (store?.PhoneClientDict == null) return;

                if (_openA < 0 || _openB < 0)
                {
                    _openA = RNG.GetRandomInt(0, numbers.Count - 1);
                    _openB = _openA;
                    while (_openB == _openA) _openB = RNG.GetRandomInt(0, numbers.Count - 1);
                    try
                    {
                        ModData.SetInt(OpeningPairKeyA, (int)numbers[_openA]);
                        ModData.SetInt(OpeningPairKeyB, (int)numbers[_openB]);
                    }
                    catch { }
                }

                int[] cd = { 1, 2 };
                int idx = 0;
                bool cooldownSet = false;
                foreach (int i in new[] { _openA, _openB })
                {
                    if (i < 0) continue;
                    long num = numbers[i];
                    if (store.PhoneClientDict.TryGetValue(num, out var pc) && pc != null)
                    {
                        pc.currentCooldown = cd[idx];
                        pc.phoneState = StorePhoneClient.PhoneState.Cooldown;
                        cooldownSet = true;
                        DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：开局冷却 " + num + " → " + cd[idx] + " 天");
                    }
                    idx++;
                }
                // ⚠ 冷却**一设上就落账**（抽人只发生一次）——但插队不再受它控制，
                //   失败的那两位下次 EnsureRegistered 还会按 `QueuedKey` 重试。
                if (cooldownSet) ModData.SetBool(OpeningCooldownKey, true);
            }
            catch { }
        }

        /// <summary>电话号码 → 对应的送货客户 identifier（开局插队用）。</summary>
        private static string CourierIdOf(long number)
        {
            if (number == ButcherNumber) return ButcherClientId;
            if (number == LiBeiWenNumber) return LiClientId;
            if (number == CartelNumber) return CartelClientId;
            if (number == GeorgioNumber) return GeorgioClientId;
            return null;
        }

        /// <summary>四位电话联系人塞进 `PhoneClientDict`。</summary>
        private static void RegisterPhoneClients(string reason)
        {
            var store = PlayerStore.Instance;
            if (store == null) return;
            var dict = store.PhoneClientDict;
            if (dict == null) return;

            int added = 0;
            added += AddPhoneClient(dict, ButcherNumber, ButcherDialogId, "name_the_butcher", ButcherClientId);
            added += AddPhoneClient(dict, LiBeiWenNumber, LiDialogId, "name_li_bei_wen", LiClientId);
            added += AddPhoneClient(dict, CartelNumber, CartelDialogId, "name_cartel_handler", CartelClientId);
            added += AddPhoneClient(dict, GeorgioNumber, GeorgioDialogId, "name_georgio", GeorgioClientId);

            if (added > 0)
            {
                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：新增 " + added + " 位电话联系人（"
                           + SupplierCooldownDays + " 天冷却，" + reason + "）");
            }
        }

        private static int AddPhoneClient(Dictionary<long, StorePhoneClient> dict,
                                          long number, string dialogId, string locId, string courierId)
        {
            try
            {
                if (dict.ContainsKey(number)) return 0;
                dict[number] = new StorePhoneClient
                {
                    displayName = locId,
                    locID = locId,
                    cooldownDuration = SupplierCooldownDays,
                    dialogFuncId = dialogId,
                    phoneClientType = StorePhoneClient.PhoneClientType.Supplier,
                    phoneState = StorePhoneClient.PhoneState.Regular,
                    dialedBefore = true,     // ← 必须 true，否则 ShownInPhoneBook() 返回 false（电话簿看不见）
                    // ⚠ owner 2026-12-13：「为这些角色以电话叫来的方式来的时候，适配供货商、电话的有关特质的效果」。
                    //   原版与电话挂钩的几个特质都是**按 alias 认人**的（`StorePhoneClient.alias` 里放
                    //   「这通电话会把谁叫上门」的客户 id）：
                    //     · 随叫随到（`SummonAnytime.IsPhoneAlias`）—— 只有 alias 命中才允许「立刻上门」；
                    //     · 电话省钱 / 高昂话费（`PhoneFrugal.IsPhoneClientAtStore`）—— 同一套 alias 判据。
                    //   以前这四个联系人 alias 是 null ⇒ 随叫随到对这四位完全不生效（打过去还是次日达）。
                    //   现在把送货客户 id 写进去，这些特质就自动覆盖到经销商供货商。
                    alias = new List<string> { courierId },
                };
                return 1;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：注册电话 " + number + " 失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>四个电话对话函数塞进 `PhoneClientList.DialogFuncs`。</summary>
        private static void RegisterDialogFuncs(string reason)
        {
            var funcs = PhoneClientList.DialogFuncs;
            if (funcs == null) return;

            RegisterDialog(funcs, ButcherDialogId, ButcherPhoneDialog);
            RegisterDialog(funcs, LiDialogId, LiPhoneDialog);
            RegisterDialog(funcs, CartelDialogId, CartelPhoneDialog);
            RegisterDialog(funcs, GeorgioDialogId, GeorgioPhoneDialog);
        }

        private static void RegisterDialog(Dictionary<string, Func<StorePhoneClient, Dialogue>> funcs,
                                           string id, Func<StorePhoneClient, Dialogue> fn)
        {
            try
            {
                if (funcs.ContainsKey(id)) return;
                funcs[id] = fn;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：注册对话 " + id + " 失败 " + e.Message);
            }
        }

        /// <summary>四个送货客户工厂塞进 `StoreClientListDict.storeClientDict`。</summary>
        private static void RegisterCourierFactories(string reason)
        {
            var dict = StoreClientListDict.storeClientDict;
            if (dict == null) return;

            RegisterCourier(dict, ButcherClientId, CreateButcherCourier);
            RegisterCourier(dict, LiClientId, CreateLiCourier);
            RegisterCourier(dict, CartelClientId, CreateCartelCourier);
            RegisterCourier(dict, GeorgioClientId, CreateGeorgioCourier);
        }

        private static void RegisterCourier(Dictionary<string, Func<StoreClient>> dict,
                                            string id, Func<StoreClient> fn)
        {
            try
            {
                if (dict.ContainsKey(id)) return;
                dict[id] = fn;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：注册送货客户 " + id + " 失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 电话对话

        /// <summary>
        /// 三位额外供货商各自独立的三段式电话对话（owner 2026-12-20 新稿：屠夫 / 李北文 /
        /// 乔治奥，台词逐句照 owner 提供的群聊转发）。键前缀为 `dsp_butcher` / `dsp_li` /
        /// `dsp_georgio`，后缀 `_greet` `_greet2` `_order_option` `_ready` `_cooldown1..3`；
        /// 「结束通话」与「再见」共用 `dsp_supplier_end_call` / `dsp_supplier_goodbye`。
        ///
        /// 正常：两句开场 → 选项「订购…（次日送达）」/「结束通话」；点订购 → 玩家选项句 +
        ///   对方下单回应，点结束 → 玩家选项句 + 对方「再见」（最后一句挂 OnPhoneDialogEnd）。
        /// 冷却：三句固定台词，最后一句带剩余天数 `{0}`，**没有下单选项**；NotResponding 照旧。
        ///
        /// ⚠ 电话 UI 的选项气泡显示的是**下一句 Dialogue 的 plainText**
        ///   （`DialoguePhoneUIManager.DisplayChoice`：`choices[i].Item2.plainText`），
        ///   不是 `AddChoice` 的 name —— 所以选项 Dialogue 的文本要写成「订购… / 结束通话」，
        ///   不能像旧统一版那样写成「好的，明天见。」。玩家点完选项后先看到该玩家句，
        ///   再看到 `nextDialogue` 的对方回应，与原版 `PhoneDialogList.ChemistRegular` 同构。
        /// </summary>
        private static Dialogue MakeOrderDialog(StorePhoneClient client, string keyPrefix,
                                                string courierId)
        {
            string who = client != null ? client.GetLocalizedDisplayName() : "???";
            var state = client != null ? client.phoneState : StorePhoneClient.PhoneState.Regular;

            // 冷却闸（2026-12-14 深审 P0）：原版 PhoneUIManager 不拦 Cooldown，必须由对话工厂
            // 自己表达；Cooldown 状态绝不挂下单选项，否则 3 天冷却形同虚设。
            if (state == StorePhoneClient.PhoneState.Cooldown)
            {
                int left = 0;
                try { left = Math.Max(0, client.currentCooldown); } catch { }
                var cool1 = new Dialogue().SetText(who, Txt.Get(keyPrefix + "_cooldown1"));
                var cool2 = new Dialogue().SetText(who, Txt.Get(keyPrefix + "_cooldown2"));
                var cool3 = new Dialogue().SetText(who, Txt.Fmt(Txt.Get(keyPrefix + "_cooldown3"), left));
                cool1.SetNextDialogue(cool2);
                cool2.SetNextDialogue(cool3);
                cool3.SetEndAction(EndCall);
                return cool1;
            }
            if (state == StorePhoneClient.PhoneState.NotResponding)
            {
                return new Dialogue().SetText(who, Txt.Get("dsp_supplier_no_answer"));
            }

            var greet1 = new Dialogue().SetText(who, Txt.Get(keyPrefix + "_greet"));
            var greet2 = new Dialogue().SetText(who, Txt.Get(keyPrefix + "_greet2"));
            greet1.SetNextDialogue(greet2);

            string orderLabel = Txt.Get(keyPrefix + "_order_option");
            var order = new Dialogue().SetText("PLAYER", orderLabel);
            var ready = new Dialogue().SetText(who, Txt.Get(keyPrefix + "_ready"));
            order.SetNextDialogue(ready);
            ready.SetEndAction(EndCall);
            greet2.AddChoice(DirectoryMaster.Item("$"), orderLabel, "", order,
                             delegate { DoOrder(client, courierId); });

            string endLabel = Txt.Get("dsp_supplier_end_call");
            var end = new Dialogue().SetText("PLAYER", endLabel);
            var bye = new Dialogue().SetText(who, Txt.Get("dsp_supplier_goodbye"));
            end.SetNextDialogue(bye);
            bye.SetEndAction(EndCall);
            greet2.AddChoice(DirectoryMaster.Item("$"), endLabel, "", end, null);
            return greet1;
        }

        private static void EndCall()
        {
            try { PhoneUIManager.Instance?.OnPhoneDialogEnd(); } catch { }
        }

        /// <summary>
        /// 下单对话 + **点击那一刻就进冷却**。
        ///
        /// ⚠ 2026-12-10 修（玩家报「电话打完还是就绪」）：
        ///   原来把 `UseService()` 放在 `order.SetEndAction(...)` 里 —— 那是「这句话读完」才触发，
        ///   玩家中途关掉电话/挂断时 EndAction 不执行 ⇒ 状态停在 Regular（看着像没冷却）。
        ///   原版 `PhoneDialogList.ChemistRegular` 的写法是把它放进 `AddChoice` 的**点击回调**，
        ///   这里照原版改成同样时机；EndAction 只留收尾 UI（与原版一致）。
        /// 返回的 Dialogue 直接给 `AddChoice` 用（第 4 个参数），回调作用户点下去那一刻的动作。
        /// </summary>
        private static Dialogue BuildOrder(StorePhoneClient client, string who, string readyKey,
                                           string courierId, Action onClickExtra = null)
        {
            var order = new Dialogue();
            order.SetText("PLAYER", Txt.Get("dsp_supplier_order_line"));
            order.SetEndAction(delegate
            {
                try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
            });
            return order;
        }

        /// <summary>点「下单」那一刻真正要做的事（进冷却 + 排次日送货 + 触发个人剧情）。</summary>
        private static void DoOrder(StorePhoneClient client, string courierId)
        {
            try
            {
                // ⚠ 2026-12-11 玩家「打电话打多了经销商的特殊联系人就重复来」：
                //   `QueueFuturClient` 只往「未来 N 天」的队列里加一项，**不去重** ——
                //   同一天连打两次，就会排出两个同 id 客户，第二天同一人上门两次。
                //   原版自己就用 `StoreClientManager.IsClientQueued(identifier)` 防这个
                //   （见 `CheckRentDay()` 里 `!IsClientQueued("merchant")`），照原版口径补一道。
                // ⚠ 原版 `StoreClientManager.IsClientQueued` 是 **private**，直接调不了；
                //   为它引反射又不值得（扫描器风险）⇒ 用我们自己的「已下单」标记：
                //   下单时置 1，该供货商真正到场时（`AddNextClient` Postfix）清 0。
                bool alreadyQueued = ModData.GetBool(OrderedKey(courierId), false);

                if (alreadyQueued)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：" + courierId
                               + " 已经在来的路上，本次不重复下单（也不进冷却）");
                    try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_supplier_already_coming")); } catch { }
                    // 2026-12-11 审计：这里**不要**手动调 PhoneUIManager.OnPhoneDialogEnd() ——
                    //   它负责清 _inPhoneCall / 收电话 UI / 跑原版收尾，在别人流程中途调会打断状态机。
                    //   只提示 + return，让原版自己把电话流程走完。
                    return;
                }

                client.UseService();                                   // 立刻进冷却（原版口径）
                // ⚠ 2026-12-19 玩家反馈（Repulse）：额外供货商吃不到原版特质「供货商人脉」
                //   （supplier_connection）的「所有订单提前一天送达」。
                //   根因：原版 12 月更新把 8 处供货商下单统一改成了
                //   `StartingPerkContent.QueueSupplierDelivery(courierId, days)`（内部在
                //   IsSupplierConnection() 时 days-1；且「次日达」只在 MORNING 才当天到），
                //   我们这里却直接调 QueueFuturClient，绕过了那个入口。
                //   改走原版入口后，没有该特质时行为与原来完全一致。
                StartingPerkContent.QueueSupplierDelivery(courierId, 1);
                SetOrdered(courierId, true);                            // 标记「已下单、正在来」
                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：下单成功 " + courierId
                           + "（状态 → Cooldown " + client.currentCooldown + " 天）");
                // ⚠ owner 2026-12-13：「触发点就是**首次到来**」——
                //   个人剧情不再在下单时排，改到这位供货商**真的站到柜台前**那一刻（见
                //   `ClearOrderedWhenArrivedPatch`，挂 `PlayerStore.GetNextClient`）。
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：下单失败 " + e.Message);
            }
        }

        /// <summary>「这位供货商已经下过单、正在来」的 ModData 键。</summary>
        private static string OrderedKey(string courierId) { return "dsp_supplier_ordered_" + courierId; }

        private static void SetOrdered(string courierId, bool on)
        {
            try { ModData.SetBool(OrderedKey(courierId), on); } catch { }
        }

        /// <summary>
        /// 供货商**真正到场**时清掉「已下单」标记。
        /// ⚠ 2026-12-11 审计修正：原来挂 `StoreClientManager.AddNextClient` 是**错的** ——
        ///   那个方法只是 `clientStack.Insert(0, client)`（排队），下单后立刻就把标记清了，
        ///   下一次再打电话又能排一个 ⇒ 去重实际没生效。
        ///   现在挂 `PlayerStore.GetNextClient`（实际反编译核实：`:1536` 里
        ///   `clientStack.RemoveAt(0)` → `currentClientInstance = CreateClientInstance(...)`，
        ///   这才是「真正站到柜台前」的那一刻）。
        /// 判据用 `currentClientInstance` 的客户 id 反查电话 courierId。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class ClearOrderedWhenArrivedPatch
        {
            private static void Postfix(){
                try
                {
                    // GetNextClient() 无参数：到场的人就是当前的 currentClientInstance
                    var cur = PlayerStore.Instance?.currentClientInstance;
                    var sc = cur != null ? cur.GetClientBlueprint() : null;
                    if (sc == null || string.IsNullOrEmpty(sc.identifier)) return;

                    // 2026-12-27 owner：李北文完成剧情里的「配方研究」之后要离开、改和阿希什交易
                    //   （原版 finale 事件 `wanted6_finale` 到场时发配方 `CreateLiFormulaNote()`）。
                    //   到这里说明配方研究剧情已经走完 → 记 LiStoryDoneKey。
                    if (string.Equals(sc.identifier, "wanted6_finale", StringComparison.Ordinal))
                    {
                        MarkLiStoryDone("wanted6_finale 到场");
                        return;
                    }

                    foreach (var cid in new[]
                    {
                        ButcherClientId, LiClientId, CartelClientId, GeorgioClientId,
                    })
                    {
                        if (string.Equals(sc.identifier, cid, StringComparison.Ordinal))
                        {
                            SetOrdered(cid, false);
                            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：已到场 " + cid + "，清除「已下单」标记");
                            // owner 2026-12-13：「触发点就是**首次到来**」——
                            //   个人剧情在这位供货商第一次真正到场时触发（一次性标记在
                            //   `MaybeTriggerPersonalStory` 里，之后同一位不会再触发）。
                            if (string.Equals(cid, ButcherClientId, StringComparison.Ordinal))
                            {
                                MaybeTriggerPersonalStory("butcher", "首次到场");
                            }
                            else if (string.Equals(cid, LiClientId, StringComparison.Ordinal))
                            {
                                MaybeTriggerPersonalStory("li", "首次到场");
                            }
                            return;
                        }
                    }
                }
                catch { }
            }
        }

        private static Dialogue ButcherPhoneDialog(StorePhoneClient client)
        {
            // 屠夫：被举报抓进牢里 / 剧情进入后，电话打不通（原版剧情状态字段见类注释）
            if (ButcherUnavailable())
            {
                var d = new Dialogue();
                d.SetText(client.GetLocalizedDisplayName(),
                          Txt.Get("dsp_butcher_refuse"));
                return d;
            }
            return MakeOrderDialog(client, "dsp_butcher", ButcherClientId);
        }

        private static Dialogue LiPhoneDialog(StorePhoneClient client)
        {
            // 李北文：剧情结束后由阿希什顶替（台词见本地化 dsp_ashish_takeover_1/2）
            if (LiReplacedByAshish())
            {
                // 2026-12-27 owner：「李北文完成配方研究后离开，转为和阿希什交易」的剧情实装。
                //   顶替后第一次打通：两句接手台词（只播一次）；之后照常走下单对话（用阿希什的口径）。
                if (!ModData.GetBool(AshishIntroSeenKey, false))
                {
                    ModData.SetBool(AshishIntroSeenKey, true);
                    string ashish = LocHelper.GetLocalizedClientName("name_ashish");
                    var t1 = new Dialogue().SetText(ashish, Txt.Get("dsp_ashish_takeover_1"));
                    var t2 = new Dialogue().SetText(ashish, Txt.Get("dsp_ashish_takeover_2"));
                    t1.SetNextDialogue(t2);
                    return t1;
                }
                return MakeOrderDialog(client, "dsp_ashish", LiClientId);
            }
            return MakeOrderDialog(client, "dsp_li", LiClientId);
        }

        private static Dialogue CartelPhoneDialog(StorePhoneClient client)
        {
            // 2026-12-29 玩家 Repulse：「卡特尔接头人和废料拆解工的CD失效了，冷却中也可以叫」。
            //   卡特尔走的是这条独立对话，没经过 MakeOrderDialog 的冷却闸 → 补上（与其它供货商同口径）：
            //   Cooldown 只放"还在忙…过 N 天再打"的单句，不挂下单选项；NotResponding 保留无应答。
            string who = client != null ? client.GetLocalizedDisplayName() : "???";
            var pstate = client != null ? client.phoneState : StorePhoneClient.PhoneState.Regular;
            if (pstate == StorePhoneClient.PhoneState.Cooldown)
            {
                int left = 0;
                try { left = Math.Max(0, client.currentCooldown); } catch { }
                var cd = new Dialogue().SetText(who, Txt.Fmt(Txt.Get("dsp_supplier_cooldown"), left));
                cd.SetEndAction(delegate { try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { } });
                return cd;
            }
            if (pstate == StorePhoneClient.PhoneState.NotResponding)
                return new Dialogue().SetText(who, Txt.Get("dsp_supplier_no_answer"));

            // owner 2026-12-09：「13区卡特尔**首次登场**对话」——这三句只在第一次打通时说，
            //   之后就只留「下单」那一句（否则每次订货都要听一遍三句开场白）。
            bool firstTime = !ModData.GetBool(CartelIntroSeenKey, false);

            // ⚠ 对话链必须「一句接一句」地串起来：
            //   `Dialogue.NextDialogue()` 是惰性创建、第二次调用返回**同一个**后继节点，
            //   所以 `d.NextDialogue().SetText(A); d.NextDialogue().SetText(B);` 会把 A 覆盖成 B。
            //   正确做法是拿住每一句的引用，逐级 SetNextDialogue，最后一句挂下单选项。
            var d = new Dialogue();

            if (!firstTime)
            {
                d.SetText(client.GetLocalizedDisplayName(),
                          Txt.Get("dsp_cartel_greet"));
                d.AddChoice(DirectoryMaster.Item("$"), "", "", BuildOrder(client,
                          client.GetLocalizedDisplayName(), "dsp_cartel_ready", CartelClientId),
                          delegate { DoOrder(client, CartelClientId); });
                return d;
            }

            ModData.SetBool(CartelIntroSeenKey, true);

            var line1 = d.SetText(client.GetLocalizedDisplayName(),
                        Txt.Get("dsp_cartel_intro_1"));
            var line2 = new Dialogue().SetText(client.GetLocalizedDisplayName(),
                        Txt.Get("dsp_cartel_intro_2"));
            var line3 = new Dialogue().SetText(client.GetLocalizedDisplayName(),
                        Txt.Get("dsp_cartel_intro_3"));
            line1.SetNextDialogue(line2);
            line2.SetNextDialogue(line3);
            line3.AddChoice(DirectoryMaster.Item("$"), "", "", BuildOrder(client,
                        client.GetLocalizedDisplayName(), "dsp_cartel_ready", CartelClientId),
                        delegate { DoOrder(client, CartelClientId); });
            return d;
        }

        private const string CartelIntroSeenKey = "dsp_cartel_intro_seen";

        private static Dialogue GeorgioPhoneDialog(StorePhoneClient client)
        {
            return MakeOrderDialog(client, "dsp_georgio", GeorgioClientId);
        }

        // ---------------------------------------------------------------- 剧情分支判据

        /// <summary>
        /// 屠夫是否已经不可叫（被举报抓走 / 剧情结束）。
        ///
        /// owner 2026-12-09：「一旦射击或者举报过屠夫，进入了屠夫的相关剧情，屠夫就不会再通过电话被打通。」
        /// 判据用原版自己的账本 `PlayerStore.wantedStatus["wanted2"] == 1`
        ///   —— 屠夫的 wantedPosterId 是 `"wanted2"`（`StoreClientListWanted.cs:133/194`），
        ///      写入点 `PlayerStore.cs:3397`（处理完通缉就置 1），
        ///      读取点 `StoreClientManager.cs:851-855`（同一个判据决定还要不要排他的后续剧情）。
        /// 这比只读 `butcherArrestedDay` / `isButcherHuntOver` 更早生效：
        ///   玩家一举报（进入剧情）就立刻打不通，不用等到「被抓走那天」。
        /// </summary>
        internal static bool ButcherUnavailable()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return false;
                if (store.wantedStatus != null
                    && store.wantedStatus.TryGetValue("wanted2", out int v) && v == 1) return true;

                // 兜底：原版那两个剧情字段（任一成立也算「已进入剧情」）
                var d = store.storeClientData;
                if (d != null)
                {
                    if (d.butcherArrestedDay >= 0) return true;
                    if (d.isButcherHuntOver) return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 2026-12-27 owner：李北文的「配方研究」剧情走完（原版 finale 拿到配方）之后，他就离开，
        /// 电话联系人 / 送货改由阿希什接手 —— 之前只有 `wantedStatus["wanted6"]==1`（被举报/被抓/被射杀）
        /// 才认「顶替」，而 finish 剧情（拿配方）不会写这个字段 ⇒ 阿希什的剧情一直没实装。
        /// 现在补上「剧情完成」判据：
        ///   · `dsp_li_story_done`（我们在 `wanted6_finale` 到场时落的 ModData 标记，跨存档持久）；
        ///   · 原版状态机的等价形态：`liNextVisit == 2 && liNextVisitDay < 0`（finale 已派发完）。
        /// </summary>
        private const string LiStoryDoneKey = "dsp_li_story_done";
        private const string AshishIntroSeenKey = "dsp_ashish_intro_seen";

        internal static bool LiStoryComplete()
        {
            try
            {
                if (ModData.GetBool(LiStoryDoneKey, false)) return true;
                var d = PlayerStore.Instance != null ? PlayerStore.Instance.storeClientData : null;
                if (d != null && d.liNextVisit == 2 && d.liNextVisitDay < 0) return true;
            }
            catch { }
            return false;
        }

        /// <summary>李北文是否已被阿希什顶替（剧情完成 / 被举报 / 被击杀）。</summary>
        internal static bool LiReplacedByAshish()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store?.wantedStatus != null
                    && store.wantedStatus.TryGetValue("wanted6", out int v) && v == 1) return true;
                return LiStoryComplete();
            }
            catch { return false; }
        }

        /// <summary>李北文配方研究剧情完成（wanted6_finale 到场）→ 落标记并立即切到阿希什的口径。</summary>
        private static void MarkLiStoryDone(string reason)
        {
            try
            {
                if (!ModData.GetBool(LiStoryDoneKey, false))
                {
                    ModData.SetBool(LiStoryDoneKey, true);
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：李北文的配方研究剧情完成（" + reason
                              + "）→ 他离开，电话/送货改由阿希什接手");
                }
                ApplyLiTakeover(reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：记李北文剧情完成失败 " + e.Message);
            }
        }

        /// <summary>
        /// 阿希什顶替后把电话联系人（李北文号码）的显示名换成阿希什（`locID` 决定电话簿/对话里喊谁）。
        /// 幂等；只在 LiReplacedByAshish() 为真时动手。
        /// </summary>
        private static void ApplyLiTakeover(string reason)
        {
            try
            {
                if (!LiReplacedByAshish()) return;
                var store = PlayerStore.Instance;
                var dict = store != null ? store.PhoneClientDict : null;
                if (dict == null) return;
                if (!dict.TryGetValue(LiBeiWenNumber, out var pc) || pc == null) return;
                if (string.Equals(pc.locID, "name_ashish", StringComparison.Ordinal)) return;
                pc.locID = "name_ashish";
                pc.displayName = "name_ashish";
                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：李北文号码已由阿希什接手（电话显示名改成 name_ashish；"
                          + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：阿希什接手改名失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 送货客户

        /// <summary>
        /// 四位共用的送货客户骨架。
        ///   照原版 `CreateCourrierChem`（`StoreClientListSupplier.cs:146`）的写法：
        ///     · `isOfferWholesale = true` + `wholesaleDiscount = -20`（批发 -20%）
        ///     · `isRegularSellDisable = true`（不强制全买）
        ///     · `clientIntent = SELLNBUY`、`isBargainAvailable = false`
        ///     · `onReportAction` 里把对应电话设成 NotResponding（被举报后打不通）
        /// </summary>
        private static StoreClient MakeCourier(string identifier, string nameLocKey, string spriteName,
                                              string dialog1, string dialog2, string dialogDone,
                                              long phoneNumber, Action deliver, bool isCartel = false)
        {
            var c = new StoreClient();
            c.identifier = identifier;
            c.displayName = LocHelper.GetLocalizedClientName(nameLocKey);
            c.spriteName = spriteName;
            // owner 2026-12-19：李北文 / 乔治奥 / 屠夫的声望阵营改用原版对应客户的交易声望类型
            // （三人在原版都是 FACTION_LOWER_LEVEL：StoreClientListWanted.cs:139/201/1092、
            //  StoreClientUniqueList.cs:71/116/161/195/249 等），不再一律按黑市；
            //  13区卡特尔仍保留黑市。
            c.clientFaction = isCartel ? "FACTION_BLACK_MARKET" : "FACTION_LOWER_LEVEL";
            c.isBargainAvailable = false;
            c.clientIntent = StoreClient.ClientIntent.SELLNBUY;
            c.wholesaleDiscount = WholesaleDiscount;   // -20%：owner 2026-12-14「批发-20%是对的，不用删」
            c.isOfferWholesale = true;
            // owner 2026-12-13：**批发 + 单买都要**（「因为这些角色本身剧情中可以散卖东西」）。
            //   字段语义（`NegociationUIManager.cs:947`：`primaryButton.SetInteractable(
            //   list.Count > 0 && !storeClient.isRegularSellDisable && …)`）= 普通成交按钮是否可用：
            //   true 就只有「批发」一档可点（原版送货员就是这样设置的）；
            //   false 则**批发（-20%）与逐件购买并存**，与原版剧情里这些人物散卖货的口径一致。
            // ⚠ 2026-12-14 owner：这几位**不是原版那种批发客户**（不会被强制全买），
            //   但**批发价 -20% 是对的、不要删** ⇒ 保持「批发 + 逐件并存」这一组合。
            c.isRegularSellDisable = false;

            // ⚠⚠ 2026-12-16 玩家 ReanSilver（v0.9.931）：「强制任何商人一键买入全部商品……
            //   哪怕你去博士那买东西也强制所有都买」。
            //   根因：这里以前**根本没设** `isMultiBuyDisabled`，走结构体默认值 `false`；
            //   反编译 `NegociationUIManager.BuildSelling` 证明 `false` 的含义正是「一键买下后仓全部」：
            //     `List<GameItem> nonOwnedBackInvItems = GetNonOwnedBackInvItems();`  // 后仓全部非自有货
            //     `List<GameItem> list = nonOwnedBackInvItems;`
            //     `if (storeClient.isMultiBuyDisabled && nonOwnedBackInvItems.Count > 1)`
            //         `list = new List<GameItem> { selectedItem ?? nonOwnedBackInvItems[0] };`  // 只留一件
            //   而 `GetNonOwnedBackInvItems()` = `GetBackInvItems()` 里 `!IsItemOwned` 的**全部**。
            //   ⇒ 要让这几位「不用全买、能一件一件买」（owner 2026-12-14 口径），必须显式设 **true**。
            c.isMultiBuyDisabled = true;

            c.SetBudget(200);

            c.mainDialogue.SetText(c.displayName, Txt.Get(dialog1))
                .NextDialogue().SetText(c.displayName, Txt.Get(dialog2))
                .SetEndAction(delegate
                {
                    try { deliver(); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：上货失败 " + e.Message); }
                    // 2026-12-27 Repulse：四个特殊供应商「没有翻页功能」→ 放不下的货堆到前台、没法批发。
                    //   原版 StockPageHelper 对「非自有、SELL/SELLNBUY」的货是自动分页的（IsPagingFor 为 true），
                    //   但页面要 AdoptPages(client) 才会绑定到这位客户并打开页选择器（原版 DrJacksonLocation 的用法）。
                    try
                    {
                        StockPageHelper.AdoptPages(c);   // pages.Count==0 时内部直接返回；>1 时会打开面板
                        int pc = StockPageHelper.GetPageCount(c);
                        if (pc >= 2)
                            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：" + c.identifier
                                      + " 的货超过前台容量 → 已启用库存分页（" + pc + " 页）");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：启用库存分页失败 " + e.Message); }
                });

            c.allDoneDialogue = new Dialogue().SetText(c.displayName,
                    Txt.Get(dialogDone))
                .SetEndAction(delegate { DialogUIManager.Instance.CurrentClientLeave(); });

            c.onReportAction = (Action)Delegate.Combine(c.onReportAction, (Action)delegate
            {
                try
                {
                    var store = PlayerStore.Instance;
                    if (store?.PhoneClientDict != null && store.PhoneClientDict.TryGetValue(phoneNumber, out var pc) && pc != null)
                    {
                        pc.phoneState = StorePhoneClient.PhoneState.NotResponding;
                    }

                    // owner 2026-12-09：13区卡特尔被举报时要说那句话，并扣 10 点治安部声望。
                    //   `StoreReputation.ModReputation(factionId, value, notify)` 是原版公开入口
                    //   （`StoreReputation.cs:416`），治安部派系 id 是 `FACTION_SECURITY`（`:55`）。
                    if (isCartel)
                    {
                        try
                        {
                            StoreReputation.ModReputation("FACTION_SECURITY", -CartelReportRepPenalty, true);
                            DiagSwitch.Log(Plugin.LogTag + " 13区卡特尔被举报：治安部声望 -"
                                       + CartelReportRepPenalty);
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 卡特尔：扣治安部声望失败 " + e.Message);
                        }
                        try
                        {
                            // owner 2026-12-09 原文顺序：
                            //   卡特尔：「哦？你可能要长个记性了。」
                            //   警官：「怎么回事？」「到局里喝两杯再走吧。」
                            var d = new Dialogue();
                            var cartel = d.SetText(LocHelper.GetLocalizedClientName("name_cartel_handler"),
                                      Txt.Get("dsp_cartel_report_line"));
                            var officer1 = new Dialogue().SetText(LocHelper.GetLocalizedClientName("name_security_officer"),
                                      Txt.Get("dsp_officer_line_1"));
                            var officer2 = new Dialogue().SetText(LocHelper.GetLocalizedClientName("name_security_officer"),
                                      Txt.Get("dsp_officer_line_2"));
                            cartel.SetNextDialogue(officer1);
                            officer1.SetNextDialogue(officer2);
                            officer2.SetEndAction(delegate
                            {
                                try { DialogUIManager.Instance.CurrentClientLeave(); } catch { }
                            });
                            DialogUIManager.Instance.StartDialogue(d);
                        }
                        catch { }
                    }
                }
                catch { }
            });

            c.CompleteClientCreation();
            return c;
        }

        /// <summary>
        /// 屠夫 / 李北文**第一次真正到场**时若还没触发过个人剧情，就直接触发
        /// （owner 2026-12-09 定稿，2026-12-13 明确触发点：「触发点就是首次到来」）。
        ///
        /// 用原版自己的剧情入口，不另造：
        ///   · 李北文：`StoreClientManager.cs:974-982` 读 `storeClientData.liNextVisitDay` / `liNextVisit`，
        ///     到日子就排 `CreateWanted6Supply()`（`liNextVisit != 2`）或 `CreateWanted6Finale()`（`== 2`）；
        ///     我们把它设成「今天 + 1，第 1 次」，原版第二天就会自己把剧情送上门。
        ///   · 屠夫：`wantedStatus["wanted2"]`；未处理时把 `CreateWanted2()` 排进队列。
        /// 只在「第一次叫」时做（用 ModData 记一次性标记），不会每次订货都触发。
        /// </summary>
        private static void MaybeTriggerPersonalStory(string which, string reason)
        {
            try
            {
                string key = "dsp_story_triggered_" + which;
                if (ModData.GetBool(key, false))
                {
                    // 2026-12-22 诊断：owner 报「自媒体的李北文不触发剧情」。一次性标记已落时给出状态，便于从日志定位。
                    DiagSwitch.Log(Plugin.LogTag + " 个人剧情[" + which + "]：" + reason
                                   + " 时一次性标记已为 true → 不再触发（若剧情没出现，请把本行和前几行一起发作者）");
                    return;
                }

                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (store == null || mgr == null) return;

                if (string.Equals(which, "li", StringComparison.Ordinal))
                {
                    var data = store.storeClientData;
                    if (data == null) return;
                    int ws6 = -1;
                    bool has6 = store.wantedStatus != null && store.wantedStatus.TryGetValue("wanted6", out ws6);
                    DiagSwitch.Log(Plugin.LogTag + " 个人剧情[li]：到场 → liNextVisitDay=" + data.liNextVisitDay
                                   + " liNextVisit=" + data.liNextVisit + " wanted6=" + (has6 ? ws6.ToString() : "(无)")
                                   + " day=" + (StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -999)
                                   + "（" + reason + "）");
                    if (has6 && ws6 == 1)
                    {
                        // 2026-12-22 诊断：以前这里静默 return，日志里什么都看不到。
                        DiagSwitch.Log(Plugin.LogTag + " 个人剧情[li]：wantedStatus[wanted6]==1（原版认为这条剧情已处理过）→ 不排剧情");
                        return;   // 已处理过就不触发
                    }
                    // ⚠ 2026-12-14 深审 P2：**原版剧情已在进行**（liNextVisitDay >= 0 且还没派完）
                    //   时绝不能动这两个字段 —— 我们把 liNextVisit 强设回 1、日期改成「明天」，
                    //   会把原版已排好的 finale（liNextVisit == 2）打回 supply ⇒ 补给来两次。
                    //   此时只落一次性标记（不再重播），原版剧情照它自己的节奏走。
                    if (data.liNextVisitDay >= 0)
                    {
                        ModData.SetBool(key, true);
                        DiagSwitch.Log(Plugin.LogTag + " 李北文：原版剧情已在进行中（liNextVisitDay="
                                  + data.liNextVisitDay + "，liNextVisit=" + data.liNextVisit + "）→ 不重播，只标记");
                        return;
                    }
                    data.liNextVisit = 1;                                    // 第 1 次（supply）
                    data.liNextVisitDay = StoreStation.Instance.dayCounter + 1;
                    // 2026-12-26：跳过原版 wanted6 初见面 → 补上「已经见过他」的账，
                    //   否则随机通缉池以后还会再抽到他（玩家 Cheeray：拿完配方第 15 天又「初次见面」）。
                    MarkWantedMet("wanted6", reason);
                    ModData.SetBool(key, true);
                    DiagSwitch.Log(Plugin.LogTag + " 李北文：首次叫货 → 已安排个人剧情（次日，" + reason + "）");
                }
                else if (string.Equals(which, "butcher", StringComparison.Ordinal))
                {
                    if (store.wantedStatus != null && store.wantedStatus.TryGetValue("wanted2", out int v) && v == 1) return;
                    // ⚠ 2026-12-14 深审 P2：屠夫已被原版随机通缉池见过（butcherMetDay >= 0 = 剧情已开场）
                    //   时再补一个 CreateWanted2 等于**重播初见对话**。只落标记、不排人。
                    var d = store.storeClientData;
                    int metDay = -1;
                    try { metDay = d != null ? d.butcherMetDay : -1; } catch { metDay = -1; }
                    if (metDay >= 0)
                    {
                        ModData.SetBool(key, true);
                        DiagSwitch.Log(Plugin.LogTag + " 屠夫：原版剧情已在进行中（butcherMetDay=" + metDay + "）→ 不重播，只标记");
                        return;
                    }
                    // 2026-12-26 owner：「自媒体商家开局后，那 4 位初始角色中有本身有剧情的三位，
                    //   第一次见面事件都要跳过 —— 视为第一次见面已通过并成功（成功结识），而不是失败的第一次见面。」
                    //   原来这里是把原版 `wanted2`（通缉犯「初次见面」）排进队列。
                    //   现在不再排初见，直接落「成功结识」的原版状态：
                    //     · `butcherMetDay` = 今天 —— 原版 CreateWanted2 的主对话一开始就写这个字段
                    //        (StoreClientListWanted.cs:147-150)；之后 `CanButcherReturn` 按
                    //        (day - butcherMetDay) % 7 == 0 让他回访卖肉，剧情继续。
                    //     · `arrestedClients` 加 "wanted2" —— 原版通缉犯到场时 `OnCriminalVisit` 记的账，
                    //        随机通缉池 `GetRandomValidWantedClient` 因此不再抽屠夫。
                    if (d != null && d.butcherMetDay < 0)
                    {
                        d.butcherMetDay = StoreStation.Instance.dayCounter;
                    }
                    MarkWantedMet("wanted2", reason);
                    ModData.SetBool(key, true);
                    DiagSwitch.Log(Plugin.LogTag + " 屠夫：首次到场 → 已按「成功结识」落账"
                              + "（butcherMetDay=" + (d != null ? d.butcherMetDay : -999)
                              + "，不再排 wanted2 初见；7 天后原版照常回访）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：触发个人剧情失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 跳过初见 / 视为成功结识
        //
        // 2026-12-26 owner：自媒体商家开局后，4 位初始角色里「本身有剧情」的 3 位 —— 屠夫 / 李北文 /
        // 乔治奥 —— 的**第一次见面事件**都要跳过，视为第一次见面已经通过并且成功了（成功结识），
        // 而不是失败的第一次见面。玩家 Cheeray 报：开局订购李北文 → 跑完剧情拿到配方后，第 15 天
        // 他又以「通缉犯初次见面」的形式出现。
        //
        // 原版这三位的初见：
        //   · 屠夫   wanted2  = CreateWanted2；主对话一开始就把 `storeClientData.butcherMetDay` 记成当天
        //   · 李北文 wanted6  = CreateWanted6；离开时 ScheduleLiVisit(1,3) 进 supply→finale
        //   · 乔治奥 georgio1 = CreateGeorgioIntro；`StorylineSchedule.StartDay("georgio")` 当天由
        //                       `StoreClientManager.CheckStoryLineGeorgio()` 无条件 AddClient
        //
        // 原版「这个通缉犯已经被见过」的账 = `storeClientManager.arrestedClients`：
        //   · 通缉犯**到场**时 `PlayerStore.OnCriminalVisit` 执行 `arrestedClients.Add(identifier)`；
        //   · `StoreClientManager.GetRandomValidWantedClient` 随后把 arrestedClients 里的 id 从
        //     possibleRandomWantedClient 里 RemoveAll 掉 —— 随机通缉池就不会再抽到他。
        // 我们跳过了初见、没走 OnCriminalVisit → 这条账没落 → 随机通缉池以后还能抽到他们。
        // （屠夫 / 李北文被抽到的就是 wanted2 / wanted6 的「通缉犯初次见面」。）
        //
        // 所以：● 开局就把 wanted2 / wanted6 记进 arrestedClients（随机通缉池此后永远不抽他们）；
        //       ● 屠夫首次订货到场时，直接把 butcherMetDay 记成当天（= 原版 wanted2 成功对话后的状态，
        //         之后 CanButcherReturn 每 7 天让他回访卖肉，剧情照常继续）；
        //       ● 李北文仍走现有的 liNextVisit=1（次日 supply）直接进后续剧情（同时补 arrestedClients 账）；
        //       ● 乔治奥：`SkipGeorgioIntroPatch` 拦掉 georgio1 这个初见事件（后续日锚事件照旧）。
        private const string FirstMeetSkipKey = "dsp_supplier_first_meet_skipped";

        /// <summary>把一位通缉犯记进原版「已见过」名单（arrestedClients）。返回是否新增。</summary>
        private static bool AddArrestedClient(string posterId)
        {
            try
            {
                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (mgr == null) return false;
                if (mgr.arrestedClients == null) mgr.arrestedClients = new List<string>();
                if (mgr.arrestedClients.Contains(posterId)) return false;
                mgr.arrestedClients.Add(posterId);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：记「已结识」失败 " + posterId + "：" + e.Message);
                return false;
            }
        }

        private static void MarkWantedMet(string posterId, string reason)
        {
            if (AddArrestedClient(posterId))
            {
                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：跳过 " + posterId
                          + " 初见 → 已记「成功结识」（arrestedClients；" + reason + "）");
            }
        }

        /// <summary>
        /// 开局/读档/开门都会走 EnsureRegistered —— 由此把 wanted2 / wanted6 的「已见过」账补上。
        /// 幂等，只记一次日志。对「已经跑过李北文剧情的老档」同样生效（修 Cheeray 的第 15 天重复初见）。
        /// </summary>
        private static void MarkFirstMeetingsSkipped(string reason)
        {
            if (!Active) return;
            try
            {
                bool a = AddArrestedClient("wanted2");
                bool b = AddArrestedClient("wanted6");
                if ((a || b) && !ModData.GetBool(FirstMeetSkipKey, false))
                {
                    ModData.SetBool(FirstMeetSkipKey, true);
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：自媒体商家开局 → 跳过屠夫/李北文初见"
                              + "（arrestedClients 补 wanted2/wanted6，随机通缉池不再抽；" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：补「已见过」账失败 " + e.Message);
            }
        }

        /// <summary>
        /// 乔治奥的初见事件：原版 `CheckStoryLineGeorgio()` 在 `StartDay("georgio")` 当天
        /// 无条件 `AddClient(CreateGeorgioIntro())`（identifier = "georgio1"）。
        /// 自媒体商家开局后 player 已经通过电话/订货「结识」了他 → 这个初见跳过（视为成功结识）；
        /// 后续 day anchor 事件（georgio1_1 等）不受影响，照原版日程来。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class SkipGeorgioIntroPatch
        {
            private static bool Prefix(StoreClient storeClient)
            {
                try
                {
                    if (!Active || storeClient == null) return true;
                    if (!string.Equals(storeClient.identifier, "georgio1", StringComparison.Ordinal)) return true;
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：自媒体商家开局已结识乔治奥 → "
                              + "跳过原版初见事件 georgio1（后续剧情照旧）");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 经销商供货商：跳过乔治奥初见失败 " + e.Message);
                    return true;
                }
            }
        }

        private static StoreClient CreateButcherCourier()
        {
            // 屠夫/李北文：货物表与**原版一致**（owner 口径）→ 直接搬对应厂家的货单
            return MakeCourier(ButcherClientId, "name_the_butcher", "wanted2",
                "dsp_butcher_deliver_1", "dsp_butcher_deliver_2", "dsp_butcher_done",
                ButcherNumber, DeliverButcherStock);
        }

        /// <summary>阿希什的立绘名（原版 SpriteDict.GetAshishSpriteName() → "maleBM3"；取不到就退回李北文立绘）。</summary>
        private static string AshishSpriteName()
        {
            try { return SpriteDict.GetAshishSpriteName(); } catch { return "wanted6"; }
        }

        private static StoreClient CreateLiCourier()
        {
            // 2026-12-27：李北文完成配方研究剧情后离开 → 由阿希什接手（名字/立绘换成阿希什）。
            bool ashish = LiReplacedByAshish();
            var c = MakeCourier(LiClientId, ashish ? "name_ashish" : "name_li_bei_wen",
                ashish ? AshishSpriteName() : "wanted6",
                "dsp_li_deliver_1", "dsp_li_deliver_2", "dsp_li_done",
                LiBeiWenNumber, DeliverLiStock);
            // owner 2026-12-19：李北文卖的是自己制作的化学药品；像原版阿希什
            // （CreateCourrierChem，StoreClientListSupplier.cs:197）一样，也收购化学用品。
            try
            {
                if (c.clientBuyingTagList == null) c.clientBuyingTagList = new List<string>();
                if (!c.clientBuyingTagList.Contains("CHEMICAL_SUPPLIES"))
                    c.clientBuyingTagList.Add("CHEMICAL_SUPPLIES");
            }
            catch { }
            return c;
        }

        private static StoreClient CreateCartelCourier()
        {
            // 13区卡特尔：梦尘 + 一些「近药用以上纯度」的随机药（owner 口径）
            return MakeCourier(CartelClientId, "name_cartel_handler", SpriteDict.GetCartelHandlerSpriteName(),
                "dsp_cartel_deliver_1", "dsp_cartel_deliver_2", "dsp_cartel_done",
                CartelNumber, DeliverCartelStock, isCartel: true);
        }

        private static StoreClient CreateGeorgioCourier()
        {
            // 乔治奥：随机奢侈品 + 各种废料（owner 口径）
            return MakeCourier(GeorgioClientId, "name_georgio", "george",
                "dsp_georgio_deliver_1", "dsp_georgio_deliver_2", "dsp_georgio_done",
                GeorgioNumber, DeliverGeorgioStock);
        }

        // ---------------------------------------------------------------- 上货

        /// <summary>搬某个厂家（NetworkUpgrade 的 id）的现有货单到柜台上。</summary>
        private static void DeliverVanillaStock(string upgradeId)
        {
            // 原版四家的货单分散在各自 courier 工厂里（没有「按 id 取整张表」的公开 API），
            // 所以这里按 owner 的「货物表和原版一毛一样」直接用它们各自的送货客户工厂产一份货。
            // 见 DeliveringByVanillaCourier。
            DeliveringByVanillaCourier(upgradeId);
        }

        /// <summary>
        /// 13区卡特尔上货（owner 2026-12-09）：「出售**近药用以上纯度**的梦尘
        /// 和一些随机近药用以上纯度的药」。
        ///
        /// 纯度口径（反编译核实）：
        ///   · 梦尘/药品的纯度是**成分百分比**，原版街售标准是 60~80%
        ///     （`ChemFinisherRecipe.SetCompositionStreetStandard` → `SetCompositionByPurity(item, 60, 80, id)`）；
        ///   · 「近药用以上」⇒ 我们按**上沿区间**铺：梦尘 80~95%、其它药 75~95%
        ///     （仍走原版同一个 API `ChemFinisherRecipe.SetCompositionByPurity`，不自己造纯度值）。
        /// 物品 id 全部来自原版注册表（我先前用的 morphine/stimulant **不存在**，已剔除）。
        /// </summary>
        private static void DeliverCartelStock()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                // ⚠ 2026-12-11 owner 定稿：卡特尔的货**只有这三样**，且都至少「近药用以上」纯度，
                //   梦尘必须**明显占多数**。
                //   缘起：官方化学家线里玩家就是化学家、每周上交梦尘给卡特尔这个组织——高纯度梦尘
                //   是对「速通化学家」那些玩家的致敬，所以这里梦尘给 10 件、其它两样只是点缀。
                //   · dream_dust      ×10（80~95%；原版街售标准是 60~80%，这里取上沿）
                //   · fanta_pill      ×2 （75~95%）
                //   · nightmare_dust  ×1 （75~95%，少量）
                //   ⚠ 不再用 MedPool() 随机池：里面混着 pink_injector / black_injector /
                //     large_purple_injector / nudka，那些不属于卡特尔的货。
                // 2026-12-27 owner：卡特尔「不应该出售任何低于近药用的品质的药物；平均药物质量应该在
                //   药用级，接近实验室纯度」「所有药物应当是通过化学体系能合成出来的，并且只售卖违禁品类」。
                //   · 原版可化学合成（ChemFinisherRecipe）且是违禁品（CONTRABAND_ITEM_TAG）的药：
                //     dream_dust / nightmare_dust / fanta_pill / zyanide_pill —— 这里卖前三种（数量沿用
                //     owner 12-11 的口径：梦尘占大多数）；zyanide_pill 同属这一档，要加也可以。
                // 2026-12-27 owner 又改口径：「卡特尔在第一周出近药用，随后慢慢提高到药用级和实验室，
                //   但是最后也不会稳定出实验室，还是有可能少量出药用」＋「卡特尔也出售咖啡片」。
                //   → 纯度按周走 SpawnCartelDrug（见 CartelPurityMin/Max）；另加 caffeine_pill（化学合成、
                //     合法药；以前只有李北文卖）。数量：梦尘 10 为主，奶片 2 / 噩梦尘 1 / 咖啡片 2。
                for (int i = 0; i < Bill(10); i++) SpawnCartelDrug("dream_dust");
                // 2026-12-29 owner：「卡特尔出售的芬太只会是街头级别，改为这个样子，不然容易吃死人」——
                //   芬太片（fanta_pill）不走按周升纯度的 SpawnCartelDrug，固定原版街售标准（60~80%，street_standard），
                //   避免高纯度芬太致死；其它货照旧按周升纯度。
                for (int i = 0; i < Bill(2); i++) SpawnDrug("fanta_pill", 60, 80);
                SpawnCartelDrug("nightmare_dust");
                for (int i = 0; i < Bill(2); i++) SpawnCartelDrug("caffeine_pill");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：卡特尔上货失败 " + e.Message); }
        }

        /// <summary>造一份指定纯度的药并上柜台（纯度用原版 `ChemFinisherRecipe`，不自己编）。</summary>
        private static void SpawnDrug(string id, int minPurity, int maxPurity)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || string.IsNullOrEmpty(id)) return;
                var item = DirectoryMaster.Item(id);
                if (item == null) return;
                try { ChemFinisherRecipe.SetCompositionByPurity(item, minPurity, maxPurity, id); } catch { }
                // 2026-12-28 玩家反馈：卡特尔街头人卖的货标签一直显示「街头标准」，实际纯度却不是。
                // 根因：SetCompositionByPurity 只写成分，不刷新纯度特征；物品出厂时 DirectoryMaster.Item(id)
                // 走的是原版街售标准（60~80%，purity 特征=street_standard）——我们改完成分没调 GradeProduct，
                // 纯度特征就还停在 street_standard。补一次原版 GradeProduct 重新判定（与 Byproduct/SnakeOil 同款）。
                try { ChemicalProductHelper.GradeProduct(item); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：药品纯度评级刷新失败 " + id + " " + e.Message); }
                // 2026-12-29 owner：卡特尔卖的芬太纯度高于街头级。
                // 为杜绝任何成分/评级漂移：芬太片生成后实测纯度，不在街头标准档（60~80）就重新掷一次更窄的区间并刷新评级；
                // 并把实测值记入诊断日志，便于玩家日志核对。
                if (id == "fanta_pill")
                {
                    try
                    {
                        double p0 = ChemicalProductHelper.GetPurity(item);
                        if (p0 < 60.0 || p0 >= 80.0)
                        {
                            try { ChemFinisherRecipe.SetCompositionByPurity(item, 60, 79, id); } catch { }
                            try { ChemicalProductHelper.GradeProduct(item); } catch { }
                            p0 = ChemicalProductHelper.GetPurity(item);
                        }
                        string grade0 = "";
                        try { grade0 = ChemicalProductHelper.GetCurrentChemicalConditionId(item); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：卡特尔芬太片纯度 " + p0.ToString("0.##") + "% 评级 " + grade0 + "（要求街头标准 60~80）");
                    }
                    catch { }
                }
                store.AddDirectSellingItemToTable(item);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：造药失败 " + id + " " + e.Message); }
        }

        /// <summary>
        /// 2026-12-27 owner：卡特尔药品纯度按周上升 —— 第 1 周近药用（80~90），随后慢慢提高到
        /// 药用级（90~99）与实验室纯（99~100）；但**最后也不会稳定出实验室**，仍有可能少量出药用级。
        ///   · 第 1 周 80~90 / 第 2 周 84~94 / 第 3 周 88~98 / 第 4 周 90~99 / 第 5 周 94~100；
        ///   · 第 6 周起：70% 实验室纯（99~100）＋ 30% 药用级（90~99）。
        /// </summary>
        private static readonly int[] CartelPurityMin = { 80, 84, 88, 90, 94 };
        private static readonly int[] CartelPurityMax = { 90, 94, 98, 99, 100 };

        private static void SpawnCartelDrug(string id)
        {
            try
            {
                int week = WeekIndex();
                if (week >= CartelPurityMin.Length)
                {
                    // 最后：多数实验室纯，仍有少量药用级（不会「稳定出实验室」）
                    if (UnityEngine.Random.Range(0, 100) < 70) SpawnDrug(id, 99, 100);
                    else SpawnDrug(id, 90, 99);
                    return;
                }
                SpawnDrug(id, CartelPurityMin[week], CartelPurityMax[week]);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：卡特尔造药失败 " + id + " " + e.Message); }
        }

        /// <summary>
        /// 原版**真实存在**的药品池（已逐个对照 `Add("id", …)` 注册表核实）：
        ///   pink_alt_injector = 奥克莫吸注射器（李北文那种药）、pink_injector = 奥克西莫、
        ///   black_injector = 赛纳普斯、large_purple_injector = 免疫宁、fanta_pill、nudka。
        /// </summary>
        private static List<string> MedPool()
        {
            return new List<string>
            {
                "pink_alt_injector", "pink_injector", "black_injector",
                "large_purple_injector", "fanta_pill", "nudka",
            };
        }

        /// <summary>
        /// 电话叫来的这四位给货打「**友情价 -5%**」（owner 2026-12-13：「这些角色以电话叫来时，物品 -5% 友情价
        /// （参考凡妮莎的对应代码）」）。
        ///
        /// 照 `Vanessa.PlaceAiModules` 的原版工厂写法（不要自己拼 ItemFeature）：
        ///   · `ItemFeatureList.Discount(-5)` —— 就是原版 `EquipmentCondition.Discount()` /
        ///     「批发·清仓折扣」共用的那一个：`FeatureType.TemporaryBuying` / identifier &amp; category = "discount" /
        ///     valueStage = Market / isFeatureMatch = true，并已 `SetPreExposedValueMod(-5)`；
        ///   · 再补一刀 `SetValueModifier(-5)`（技能 §46.1）：`ItemFeature.GetCurrentValueMod` 未暴露时读
        ///     preExposeValueModifier、被顾客/放大镜**暴露后**读 valueModifier，工厂只设了前者。
        /// 标签沿用梵妮莎那条本地化键 `dsp_vanessa_friend_price`（=「友情价」，12 语已存在），不新增键。
        ///
        /// 生命周期：`TemporaryBuying` 在成交完成时由原版清掉（`PlayerStore.cs:3167` 等），
        /// 所以折扣只作用于这次议价/成交，买走后不会留在物品上 —— 与梵妮莎那边的口径一致。
        /// </summary>
        internal static void ApplyFriendPrice(GameItem item)
        {
            if (item == null) return;
            try
            {
                // ⚠ 2026-12-14 深审 P2：**幂等** —— 同一件物品若走了多条上货路径（或者别的补丁也挂了折扣），
                //   再叠一个「discount」特征就会变成 -10%、-15%（ItemFeature 会叠加显示）。
                //   原版 `GameItem.FindItemFeatureByCategory("discount")` 就是查这个的：已经有折扣特征就不重复挂。
                try
                {
                    var existing = item.FindItemFeatureByCategory("discount");
                    if (existing != null)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：这件已有 discount 特征，不重复挂友情价（"
                                       + (item.identifier ?? "?") + "）");
                        return;
                    }
                }
                catch { }

                var f = ItemFeatureList.Discount(FriendPricePercent);
                try { f.SetValueModifier(FriendPricePercent); } catch { }
                try
                {
                    string label = Txt.Get("dsp_vanessa_friend_price");
                    if (string.IsNullOrEmpty(label) || label == "dsp_vanessa_friend_price") label = "友情价";
                    f.SetPublicDisplay(label);
                    f.SetActualDisplay(label);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：友情价标签失败 " + e.Message); }
                item.AddItemFeature(f);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：友情价特征挂载失败 " + e.Message);
            }
        }

        /// <summary>
        /// 上货前护栏：物品**显示名为空**（含造不出来、或本地化缺键）就不上柜台，并记一行日志。
        /// 玩家报「乔治奥带来一个显示错误的无价值物品」的通用防线 —— 以后不必逐个猜是哪个 id。
        /// </summary>
        /// <summary>
        /// 上货一件。`stolen = true` 时按原版手法给它挂「赃物」身份（`StolenHelper.InitStolenItem`）。
        ///
        /// owner 2026-12-14 口径：乔治奥按区域拾荒后，**上城区 / 治安部**带回来的货有概率是赃物，
        /// 垃圾场不带（翻垃圾不算偷）。概率由调用点决定，这里只负责"要不要标记"。
        /// </summary>
        private static void AddStrict(string id, string kind, bool stolen = false)
        {
            if (string.IsNullOrEmpty(id)) return;
            GameItem item = null;
            try
            {
                item = DirectoryMaster.Item(id);
                if (item == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商供货商：乔治奥的" + kind + " id=" + id + " 造不出来，跳过");
                    return;
                }
                string shown = null;
                try { shown = item.name; } catch { }
                if (string.IsNullOrEmpty(shown))
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商供货商：乔治奥的" + kind + " id=" + id
                                    + " 显示名为空（本地化缺键/占位物品），跳过");
                    try { item.Destroy(); } catch { }
                    return;
                }
                // ✅ 要有赃物身份就先标记（原版：`isStolen && isStolenItemIntroduced` 时才会初始化，
                //   这里直接调 `InitStolenItem`，不依赖「本局是否已经引入过赃物」这个开关）。
                if (stolen)
                {
                    try { StolenHelper.InitStolenItem(item, RNG.GetRandomInt(1, 3)); } catch { }
                }
                PlayerStore.Instance.AddDirectSellingItemToTable(item);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：乔治奥的" + kind + " id=" + id + " 上货失败 " + e.Message);
                try { if (item != null) item.Destroy(); } catch { }
            }
        }

        private static void DeliverGeorgioStock()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                // 🆕 2026-12-14 owner 定稿（玩家建议，方案 B：「每次打电话随机一个区域」）：
                //   乔治奥这趟去哪个地方拾荒**每趟随机**，不同区域带回来的货完全不同：
                //     · 上城区 → 香水 / 奢侈品（**有概率是赃物**）
                //     · 垃圾场 → 废料 / 模组编程器 / 打印机模组等工具（不带赃物，翻垃圾不算偷）
                //     · 治安部 → 刀械（**有概率是赃物**；不再带弹药压机原料，见下方 security 池注释）
                //   赃物用原版 `StolenHelper.InitStolenItem` 标记（同万能液体/随叫随到的赃物口径）。
                var upper = new List<string>
                {
                    "bottled_water_premium", "neuroactive_perfume", "pheromone_perfume",
                    "self_refilling_neuroactive_perfume", "skincare_cream",
                    "portable_water_purifier", "turbo_booster_adv", "scratcher_stack",
                };
                var dump = new List<string>
                {
                    "scrap_metal", "system_module_corrupt", "system_module_ruined", "furnace_module_junk",
                    "module_programmer", "printer_module_metal", "printer_module_cnc", "printer_module_melee_batch",
                };
                // 🆕 2026-12-17 owner 反馈（玩家「牢大乔治奥供货商来能不能设置不卖弹壳，卖不出去呀」）：
                //   **弹药压机的加工原料整类都不进这个池子**。
                //   `casing_box_10` / `casing_box_22` 是弹药压机（Ammo Reloading Press）的原料 ——
                //   反编译物品文案原文：「Empty .22 SR casings for the Ammo Reloading Press.
                //   One use per handful.」/「Empty 10mm casings for the Ammo Reloading Press.」，
                //   带的是 `RELOAD_COMPONENT_TAG` 这类**加工**标签，没有对应的收购方主类 ⇒ 顾客不收，
                //   摆在柜台上卖不出去，只能玩家自己留着压弹，纯占格子。
                //   `gun_powder` 同理（owner 2026-12-17：「不好卖，也不一定有用」）—— 一并删。
                //   ⇒ 治安部这一档就只剩**刀械类**（都是能卖的军警器械），不再塞压机原料。
                var security = new List<string>
                {
                    "combat_knife", "combat_machete", "stun_baton", "crowbar", "hatchet",
                };

                int area = RNG.GetRandomInt(0, 2);            // 0 上城区 / 1 垃圾场 / 2 治安部
                string areaName = area == 0 ? "上城区" : (area == 1 ? "垃圾场" : "治安部");
                var pool = area == 0 ? upper : (area == 1 ? dump : security);
                int stolenPct = area == 0 ? 40 : (area == 2 ? 30 : 0);

                int n = Bill(RNG.GetRandomInt(2, area == 1 ? 4 : 3));
                for (int i = 0; i < n; i++)
                {
                    string id = RNG.GetRandomElement(pool);
                    bool stolen = stolenPct > 0 && RNG.GetRandomInt(1, 100) <= stolenPct;
                    AddStrict(id, areaName, stolen);
                }
                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：乔治奥这趟去「" + areaName + "」拾荒，带回 " + n
                          + " 件" + (stolenPct > 0 ? "（每件 " + stolenPct + "% 概率是赃物）" : "（不带赃物）"));
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：乔治奥上货失败 " + e.Message); }
        }

        /// <summary>
        /// 让原版自己的 courier 工厂产一份货再搬到柜台（保证「货物表和原版一毛一样」）。
        /// 做法：调原版 `StoreClientListSupplier` 对应工厂拿到 StoreClient，再从它的 mainDialogue
        /// 里没法直接拿货，所以退一步——用原版工厂的 `onItemAddedToWeighted` 语义不可行。
        /// ⇒ 改为**直接按原版货单常量**上货（清单见 VanillaStockOf）。
        /// </summary>
        private static void DeliveringByVanillaCourier(string upgradeId)
        {
            var store = PlayerStore.Instance;
            if (store == null) return;
            var items = VanillaStockOf(upgradeId);
            int n = 0;
            foreach (var id in items)
            {
                try { store.AddDirectSellingItemToTable(id); n++; } catch { }
            }
            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：按原版货单上货 " + n + " 件（" + upgradeId + "）");
        }
        /// <summary>
        /// 屠夫上货（owner 2026-12-11 定稿）：「屠夫卖畜产」。
        ///   raw_meat ×4 + small_raw_meat ×4 + fat_meat ×2 + meat_scrap ×2 = 12 件
        ///   （数量沿用原版「大档」的 12 件口径，不分档。）
        ///
        /// ⚠ 2026-12-11 修：以前屠夫接的是 `DeliverVanillaStock("MINER")` —— 那是**矿工**的货单
        ///   （`common_ore` ×12），所以玩家看到「屠夫卖雷霆矿石」。原版矿工货单本身没错，
        ///   错在把屠夫映射到了矿工。
        ///
        /// 名称不用我们翻：物品由 `DirectoryMaster.Item(id)` 生成，名字走游戏自己的
        ///   Unity Localization（玩家什么语言就显示什么）。
        /// </summary>
        /// <summary>
        /// 李北文上货（owner 2026-12-11 定稿）：「咖啡片、奥克莫吸，还有化学成型机能做的医疗品」。
        ///
        /// ⚠ 以前接的是 `DeliverVanillaStock("CHEMIST")` —— 那是原版**化学家**的整张货单，
        ///   而那张单子的主货是 `dream_dust` ×16。梦尘归卡特尔（化学家线致敬），不该由李北文卖，
        ///   所以这里换成显式清单，品类各归各位。
        ///
        /// 清单依据（id 全部对照 `MedsItemDirectory` 的 `Add("id", …)` 注册表核实过）：
        ///   · `pink_alt_injector`  奥克莫吸（注射器；`pink_injector` 是奥克西莫，别混）× **10**
        ///   · `caffeine_pill`      咖啡片 × 10
        /// ⚠ owner 2026-12-11 第二次定稿：李北文**只卖这两样**，且奥克莫吸**至少 10 件**。
        ///   其它医疗品（吞噬霉素/氰化物/嗅盐）已移除。
        /// 纯度：owner「掺兑以上」⇒ 用原版**街售标准**（`ChemFinisherRecipe.SetCompositionStreetStandard`
        ///   = 60~80%，`ChemFinisherRecipe.cs:107-110`）。注意档次与卡特尔拉开：
        ///   卡特尔是「近药用以上」（梦尘 80~95、其它 75~95），李北文只是街售标准。
        /// ⚠ 别忘了：**梦尘归卡特尔**（化学家线致敬），李北文不卖。
        /// </summary>
        private static void DeliverLiStock()
        {
            var store = PlayerStore.Instance;
            if (store == null) return;

            // 2026-12-27 owner：「自媒体开局的李北文联系人，应当在早期出售掺兑级合法药物，然后随着周数
            //   提升逐渐提高品质，最后不会低于药用级。」
            //   · 合法（非违禁品）且化学可合成：pink_alt_injector（奥克莫吸）、caffeine_pill（咖啡片）。
            //   · 每周升一档：第1周 掺兑级 45~60 → … → 第6周起 药用级 90~99（不会低于药用级）。
            int week = WeekIndex();
            int min, max;
            LiPurityRange(week, out min, out max);
            for (int i = 0; i < Bill(10); i++) SpawnDrug("pink_alt_injector", min, max);
            for (int i = 0; i < Bill(10); i++) SpawnDrug("caffeine_pill", min, max);
            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：李北文上货 " + (Bill(10) * 2)
                      + " 件（奥克莫吸 ×10 + 咖啡片 ×10，第 " + (week + 1) + " 周，纯度 " + min + "~" + max + "%）");
        }

        /// <summary>当前是第几周（从 0 起）：第 1 周 = 0。`dayCounter` 从 1 起。</summary>
        private static int WeekIndex()
        {
            int day = 1;
            try { if (StoreStation.Instance != null) day = StoreStation.Instance.dayCounter; } catch { }
            if (day < 1) day = 1;
            return Math.Max(0, (day - 1) / 7);
        }

        /// <summary>
        /// 李北文药品纯度随周数上升（owner 2026-12-27）：第 1 周掺兑级（45~60），每周往上抬，
        /// 第 6 周起 90~99（药用级 → 实验室纯）。两列都到第 6 周封顶。
        /// </summary>
        private static readonly int[] LiPurityMin = { 45, 55, 65, 75, 85, 90 };
        private static readonly int[] LiPurityMax = { 60, 70, 80, 90, 95, 99 };

        private static void LiPurityRange(int week, out int min, out int max)
        {
            int i = Math.Max(0, Math.Min(week, LiPurityMin.Length - 1));
            min = LiPurityMin[i];
            max = LiPurityMax[i];
        }

        private static void DeliverButcherStock()
        {
            var store = PlayerStore.Instance;
            if (store == null) return;
            var items = ButcherStock();
            int n = 0;
            foreach (var id in items)
            {
                try { store.AddDirectSellingItemToTable(id); n++; } catch { }
            }
            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：屠夫上货 " + n + " 件畜产（生肉/小生肉/脂肪/下水）");
        }

        /// <summary>
        /// 「令人心疼的话费」（`dsp_phone_frugal`）对**这四位**同样生效（owner 2026-12-13：「令人心疼的话费要生效」）。
        ///
        /// 该特质的原版口径：打电话 -10 信用点；**电话上门服务的商品 +50%、预算 +25%**。
        /// 预算那半条不用我们管 —— `PhoneFrugal` 挂的是 `StoreClient.SetBudget` 的 Prefix，
        /// 而我们已经把这四位的送货客户 id 写进了电话联系人的 `alias`（`AddPhoneClient` 里），
        /// 所以 `IsPhoneSummoned` 命中、预算自动 +25%。
        /// 商品那半条 `PhoneFrugal` 是靠 `GetPlan` 里写死的原版单次件数（啤酒/梦尘/矿/粉针）来补的，
        /// 我们这四家的货单不在那张表里 ⇒ 在这里按同一口径 **ceil(1.5N)** 自己补。
        /// </summary>
        private static int Bill(int n)
        {
            if (n <= 0) return 0;
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkPhoneFrugal)) return n;
                if (!PhoneFrugal.IsPhoneSummoned(ButcherClientId)
                    && !PhoneFrugal.IsPhoneSummoned(LiClientId)
                    && !PhoneFrugal.IsPhoneSummoned(CartelClientId)
                    && !PhoneFrugal.IsPhoneSummoned(GeorgioClientId)) return n;
                return Mathf.CeilToInt(n * 1.5f);
            }
            catch { return n; }
        }

        /// <summary>屠夫的畜产货单（数量为原版「大档」12 件的口径；「令人心疼的话费」开着时 +50%）。</summary>
        private static List<string> ButcherStock()
        {
            var list = new List<string>();
            for (int i = 0; i < Bill(4); i++) list.Add("raw_meat");        // 159 / 件
            for (int i = 0; i < Bill(4); i++) list.Add("small_raw_meat");  // 65
            for (int i = 0; i < Bill(2); i++) list.Add("fat_meat");        // 40
            for (int i = 0; i < Bill(2); i++) list.Add("meat_scrap");      // 12
            return list;
        }



        /// <summary>
        /// 原版货单（逐项反编译 `StoreClientListSupplier.cs` 得到，**不是推测**）：
        ///   · `CreateCourrierMining`：`common_ore` × 6（stockType 0）/ × **12**（stockType 1）
        ///   · `CreateCourrierChem`  ：`dream_dust` × 8（stockType 0）/ × **16**（stockType 1）
        ///   · `CreateCourrierPharma`：`pink_injector`（同构）
        ///
        /// owner 口径「屠夫、李北文的货物表和原版一毛一样」⇒ 品类完全照搬。
        /// owner 又要「不分档位」⇒ 固定给**大档**数量（12 / 16），既不引入分档，
        /// 也与原版大档完全一致。
        /// </summary>
        private static List<string> VanillaStockOf(string upgradeId)
        {
            var list = new List<string>();
            try
            {
                if (string.Equals(upgradeId, "CHEMIST", StringComparison.Ordinal))
                {
                    for (int i = 0; i < 16; i++) list.Add("dream_dust");      // 原版 stockType 1
                }
                else if (string.Equals(upgradeId, "MINER", StringComparison.Ordinal))
                {
                    for (int i = 0; i < 12; i++) list.Add("common_ore");      // 原版 stockType 1
                }
                else if (string.Equals(upgradeId, "PHARMA", StringComparison.Ordinal))
                {
                    for (int i = 0; i < 8; i++) list.Add("pink_injector");
                }
            }
            catch { }
            return list;
        }
        /// <summary>
        /// 换天兜底：把四位供货商的「已下单」标记清掉 —— **但只在那位真的没在来的路上时**。
        /// ⚠ 2026-12-11 审计新增：该标记是**存档级** ModData，玩家若在「已下单、人还没来」时存盘退出，
        ///   读档后标记仍是 true ⇒ 那位供货商会被永远判成「已经在来的路上」而叫不来。
        /// ⚠ 2026-12-14 深审 P2：以前是无条件清 ⇒ 「N 天下单 → N+1 到场前标记已被清」，
        ///   任何绕过冷却的路径都能立刻再下单（重复上门）。现在先查原版的**未来队列**：
        ///   `futurStoreClientIdQueue` 里还有这位（= 正在路上），就**不清**；
        ///   只有真的不在队列里（单已走完/作废）才清。原版 `IsClientQueued` 是 private，
        ///   直接读 `PlayerStore.futurStoreClientIdQueue` 这个公共字段替代。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class ResetOrderedOnNewDayPatch
        {
            private static void Postfix()
            {
                try
                {
                    var store = PlayerStore.Instance;
                    var q = store != null ? store.futurStoreClientIdQueue : null;
                    foreach (var cid in new[]
                    {
                        ButcherClientId, LiClientId, CartelClientId, GeorgioClientId,
                    })
                    {
                        if (q != null && q.Contains(cid)) continue;   // 正在路上：保留标记，防重复下单
                        SetOrdered(cid, false);
                    }
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 额外供货商：一口气结算柜台上的货
        // ⚠ 2026-12-19 玩家反馈（Repulse）：「额外供货商买东西的时候只能一件一件结算，
        //   或者走批发全买下来，不能一口气结算柜台上的货」。
        // 根因：2026-12-16 为修「强制任何商人一键买全部」把 MakeCourier 的
        //   `isMultiBuyDisabled` 设成了 true；原版 `BuildSelling` / `OnBuyAllClick` 在
        //   true 且后仓非自有货 > 1 时只把「选中的那件（没选就取第 1 件）」当待买列表
        //   ⇒ 想多买只能逐件点，或者走批发把全店买下。
        // 折中口径（与「厂商副业」第二次上门 Byproduct.BulkSecondVisit* 完全一致）：
        //   · 没点选任何一件 → 主按钮变成「买下全部 N 件」，一次买下后仓全部非自有货；
        //   · 点选了某一件   → 仍按原版只买那一件（再点一下取消选中即回到全部）。
        // 不改 `isMultiBuyDisabled` 的语义，不影响其它商人。
        private static readonly System.Reflection.FieldInfo _extraSupplierSelectedItemField =
            AccessTools.Field(typeof(NegociationUIManager), "selectedItem");
        private static readonly System.Reflection.FieldInfo _extraSupplierPrimaryButtonField =
            AccessTools.Field(typeof(NegociationUIManager), "primaryButton");
        private static readonly System.Reflection.MethodInfo _extraSupplierGetNonOwnedBackInvItemsMethod =
            AccessTools.Method(typeof(NegociationUIManager), "GetNonOwnedBackInvItems");
        private static readonly System.Reflection.MethodInfo _extraSupplierSumNegociatedValueMethod =
            AccessTools.Method(typeof(NegociationUIManager), "SumNegociatedValue", new[] { typeof(List<GameItem>) });
        private static readonly System.Reflection.FieldInfo _extraSupplierFrameField =
            AccessTools.Field(typeof(NegociationUIManager), "frame");

        internal static bool IsExtraSupplier(StoreClient c)
        {
            if (c == null || string.IsNullOrEmpty(c.identifier)) return false;
            return string.Equals(c.identifier, ButcherClientId, StringComparison.Ordinal)
                || string.Equals(c.identifier, LiClientId, StringComparison.Ordinal)
                || string.Equals(c.identifier, CartelClientId, StringComparison.Ordinal)
                || string.Equals(c.identifier, GeorgioClientId, StringComparison.Ordinal);
        }

        private static GameItem ExtraSupplierSelectedItem(NegociationUIManager ui)
        {
            try { return _extraSupplierSelectedItemField != null ? _extraSupplierSelectedItemField.GetValue(ui) as GameItem : null; }
            catch { return null; }
        }

        private static TabletButton ExtraSupplierPrimaryButton(NegociationUIManager ui)
        {
            try { return _extraSupplierPrimaryButtonField != null ? _extraSupplierPrimaryButtonField.GetValue(ui) as TabletButton : null; }
            catch { return null; }
        }

        private static List<GameItem> ExtraSupplierNonOwnedBackInv()
        {
            try { return _extraSupplierGetNonOwnedBackInvItemsMethod != null ? _extraSupplierGetNonOwnedBackInvItemsMethod.Invoke(null, null) as List<GameItem> : null; }
            catch { return null; }
        }

        private static int ExtraSupplierSumValue(List<GameItem> items)
        {
            try
            {
                if (_extraSupplierSumNegociatedValueMethod == null || items == null) return 0;
                object r = _extraSupplierSumNegociatedValueMethod.Invoke(null, new object[] { items });
                return r is int n ? n : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 2026-12-20 玩家反馈（Repulse）：「额外供货商的交易界面……购买柜台上放多件商品时
        ///   ‘总计’价格只显示第一件的价格，实际交易的价格和件数没有问题」。
        /// 根因（反编译 `NegociationUIManager.BuildSelling`，`_dump\game_20261219\_global`）：
        ///   `bool flag = storeClient.isOfferWholesale && …;`
        ///   `List<GameItem> list = nonOwnedBackInvItems;`
        ///   `if (storeClient.isMultiBuyDisabled && nonOwnedBackInvItems.Count > 1)`
        ///       `list = new List<GameItem> { selectedItem 或 nonOwnedBackInvItems[0] };`
        ///   `int num = SumNegociatedValue(list);`                 // ← 总计读的是这个被收窄的 list
        ///   `int num2 = flag ? PlayerStore.Instance.GetWholesalePrice() : 0;`
        ///   `… FooterLine(… ui_nego_total, Credits(num) …)`（批发档是 `Credits(num) + " / " + Credits(num2) + " (折扣%)"`）
        /// 0.9.940 的补丁只把主按钮文案/可点状态和 `OnBuyAllClick` 改成了整柜结算，没有动这条
        /// FooterRow 的文本 ⇒ 没选中任何一件时 `num` 永远是第 1 件的价，而实际扣款
        /// `BuyMultipleItem(nonOwned)` → 逐件 `BuyItem` → 累加 `GetNegociatedValue()` 是整柜的价。
        /// 这里只改显示：把原版那一条「总计」的 Value 重新写成整柜合计（口径与
        /// `ExtraSupplierSumValue(nonOwned)`、`BuyMultipleItem(nonOwned)` 完全一致）。
        /// **不碰 `isMultiBuyDisabled`、不碰 `OnBuyAllClick` / `BuyMultipleItem` 的结算逻辑。**
        ///
        /// 注意：`TabletUI.ClearChildren` 用 `Object.Destroy`（帧末才真正删），同一帧内 Refresh 重建时
        ///   footer 里会同时留着上一轮的旧 FooterRow 和本轮新建的；新建的永远在后面，
        ///   所以从后往前找第一条 Label 等于「总计」的 FooterRow。找不到就原样不动（总比乱改文本安全）。
        /// </summary>
        private static void ExtraSupplierRefreshTotalDisplay(NegociationUIManager ui, StoreClient storeClient,
                                                             List<GameItem> nonOwned, int total)
        {
            if (ui == null || storeClient == null || nonOwned == null) return;
            var frame = _extraSupplierFrameField != null
                ? _extraSupplierFrameField.GetValue(ui) as TabletFrame
                : null;
            if (frame == null || frame.footer == null) return;

            string totalLabel;
            string wholesaleLabel;
            try
            {
                totalLabel = LocHelper.GetLocalizedUI("ui_nego_total");
                wholesaleLabel = LocHelper.GetLocalizedUI("ui_nego_total_wholesale");
            }
            catch { return; }

            TextMeshProUGUI rowLabel = null;
            TextMeshProUGUI rowValue = null;
            for (int i = frame.footer.childCount - 1; i >= 0; i--)
            {
                var row = frame.footer.GetChild(i);
                if (row == null || row.name != "FooterRow") continue;
                var labelT = row.Find("Label");
                var valueT = row.Find("Value");
                if (labelT == null || valueT == null) continue;
                var labelTmp = labelT.GetComponent<TextMeshProUGUI>();
                var valueTmp = valueT.GetComponent<TextMeshProUGUI>();
                if (labelTmp == null || valueTmp == null) continue;
                string lt = labelTmp.text ?? "";
                if (lt != totalLabel && lt != wholesaleLabel) continue;
                rowLabel = labelTmp;
                rowValue = valueTmp;
                break;
            }
            if (rowValue == null) return;

            bool wholesale = storeClient.isOfferWholesale
                             && EmporiumEntry.Instance.GetAllNonOwendItemCount() != 0;
            int wholesalePrice = wholesale ? PlayerStore.Instance.GetWholesalePrice() : 0;
            string text = TabletUI.Credits(total);
            if (wholesale)
            {
                // 与原版 BuildSelling 批发档的 Value 格式逐字一致（第 932 行 num、第 938 行拼接）
                text += " / " + TabletUI.Credits(wholesalePrice)
                        + " <color=#" + ColorUtility.ToHtmlStringRGB(TabletStyle.GREEN) + ">("
                        + storeClient.wholesaleDiscount + "%)</color>";
            }
            rowValue.text = text;

            // 原版是在建行时用 `num` 判红；num 现在改成整柜合计后可能跨过阈值，颜色要跟着重判。
            int cash = PlayerStore.Instance.playerCash;
            bool red = wholesale ? (total > cash && wholesalePrice > cash) : (total > cash);
            Color color = red ? TabletStyle.RED : TabletStyle.INK;
            rowValue.color = color;
            if (rowLabel != null) rowLabel.color = color;
            try { TabletUI.AutoSize(rowValue); } catch { }
        }

        [HarmonyPatch(typeof(NegociationUIManager), "BuildSelling")]
        [HarmonyPriority(Priority.Low)]
        internal static class BulkExtraSupplierBuildPatch
        {
            private static void Postfix(NegociationUIManager __instance, StoreClient storeClient, bool locked)
            {
                try
                {
                    if (__instance == null || storeClient == null) return;
                    if (!IsExtraSupplier(storeClient) || !storeClient.isMultiBuyDisabled) return;

                    var nonOwned = ExtraSupplierNonOwnedBackInv();
                    if (nonOwned == null || nonOwned.Count <= 1) return;
                    var selected = ExtraSupplierSelectedItem(__instance);
                    if (selected != null && nonOwned.Contains(selected)) return;   // 选中某件 → 原版单件

                    var primary = ExtraSupplierPrimaryButton(__instance);
                    if (primary == null) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    int funds = store.playerCash;
                    try { if (LowInterestLoan.Active) funds += LowInterestLoan.Floor; } catch { }
                    int total = ExtraSupplierSumValue(nonOwned);
                    primary.SetLabel(LocHelper.GetLocalizedUI("ui_nego_buy_items", nonOwned.Count));
                    primary.SetInteractable(!storeClient.isRegularSellDisable
                                            && total <= funds && !locked);
                    // 2026-12-20 修复：原版「总计」是拿被 `isMultiBuyDisabled` 收窄成 1 件的 list 算的，
                    // 这里改回整柜合计，与实际 `BuyMultipleItem(nonOwned)` 的扣款口径一致。
                    ExtraSupplierRefreshTotalDisplay(__instance, storeClient, nonOwned, total);
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商供货商：批量买按钮刷新失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnBuyAllClick))]
        [HarmonyPriority(Priority.Low)]
        internal static class BulkExtraSupplierBuyPatch
        {
            private static bool Prefix(NegociationUIManager __instance)
            {
                try
                {
                    if (__instance == null) return true;
                    var store = PlayerStore.Instance;
                    if (store == null || store.currentClientInstance == null) return true;
                    if (NegociationUIManager.IsTradeLocked()) return true;
                    var storeClient = store.currentClientInstance.GetClientBlueprint();
                    if (!IsExtraSupplier(storeClient) || !storeClient.isMultiBuyDisabled) return true;
                    if (storeClient.isBusinessComplete || storeClient.isRegularSellDisable) return true;

                    var nonOwned = ExtraSupplierNonOwnedBackInv();
                    if (nonOwned == null || nonOwned.Count <= 1) return true;
                    var selected = ExtraSupplierSelectedItem(__instance);
                    if (selected != null && nonOwned.Contains(selected)) return true;   // 原版买选中的一件

                    if (ExtraSupplierSumValue(nonOwned) > store.playerCash) return true;
                    var tut = TutorialUIManager.Instance;
                    if (tut != null) tut.BuyDealed();
                    __instance.BuyMultipleItem(nonOwned);
                    return false;
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 经销商供货商：批量买失败 " + e.Message);
                    return true;
                }
            }
        }
    }
}
