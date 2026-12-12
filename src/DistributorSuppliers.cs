using System;
using System.Collections.Generic;
using HarmonyLib;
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
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：注册失败 " + e.Message);
            }
        }

        private const string OpeningCooldownKey = "dsp_supplier_opening_cooldown_done";

        /// <summary>
        /// 开局那一次（owner 2026-12-09 新稿）：
        ///   「游戏开始时，会有随机两位供货商陷入 1 天、2 天的冷却，
        ///     而且直接排到队列的最前（类似原版被展示柜吸引的顾客的位置）。」
        ///
        /// 做法：
        ///   ① 在四位里随机挑两位，分别设 `currentCooldown = 1` / `2`；
        ///   ② 把这两位「已经被叫过、正在来的路上」的送货客户塞进客户队列**最前**
        ///      （`StoreClientManager.AddNextClient` 内部就是 `clientStack.Insert(0, …)`，与
        ///      原版「展示柜吸引来的顾客插队」同一个落点）。
        ///   用 ModData 一次性标记保证只做一次（读档不重复插队）。
        /// </summary>
        private static void ApplyOpeningCooldownsOnce(string reason)
        {
            try
            {
                if (ModData.GetBool(OpeningCooldownKey, false)) return;
                var store = PlayerStore.Instance;
                if (store?.PhoneClientDict == null) return;

                var numbers = new List<long> { ButcherNumber, LiBeiWenNumber, CartelNumber, GeorgioNumber };
                // 随机取两位（不重复）
                int a = RNG.GetRandomInt(0, numbers.Count - 1);
                int b = a;
                while (b == a) b = RNG.GetRandomInt(0, numbers.Count - 1);

                // 一次性标记只在**真的排进队列**之后才置位；
                //   开局那一刻 storeClientManager / clientStack 可能还没建好，
                //   提前置位就会永远补不上 ⇒ 改成「入队成功才算完成」。
                bool queued = false;
                bool cooldownSet = false;
                int[] cd = { 1, 2 };
                int idx = 0;
                foreach (int i in new[] { a, b })
                {
                    long num = numbers[i];
                    if (store.PhoneClientDict.TryGetValue(num, out var pc) && pc != null)
                    {
                        pc.currentCooldown = cd[idx];
                        pc.phoneState = StorePhoneClient.PhoneState.Cooldown;
                        cooldownSet = true;
                        DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：开局冷却 " + num + " → " + cd[idx] + " 天");
                    }

                    // 真正排到队列最前（owner 原话「直接排到队列的最前，类似原版被展示柜吸引的顾客的位置」）。
                    //   `StoreClientManager.AddNextClient` 的落点就是 `clientStack.Insert(0, client)`
                    //   （StoreClientManager.cs:490-503），跟展示柜插队完全同一个位置。
                    try
                    {
                        var mgr = store.storeClientManager;
                        if (mgr != null)
                        {
                            string courierId = CourierIdOf(num);
                            if (!string.IsNullOrEmpty(courierId)
                                && StoreClientListDict.storeClientDict != null
                                && StoreClientListDict.storeClientDict.TryGetValue(courierId, out var factory)
                                && factory != null)
                            {
                                mgr.AddNextClient(factory());
                                queued = true;
                                DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：开局把 " + courierId
                                           + " 排到客户队列最前");
                            }
                        }
                    }
                    catch (Exception e2)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 经销商供货商：开局插队失败 " + e2.Message);
                    }

                    idx++;
                }

                // ⚠ 2026-12-11 玩家 RUST流风：「经销商开局会使四个独特联系人和四个供货商电话不可用」：
                //   原来一次性标记只在「插队成功」时才置位，而开局 storeClientManager 往往还没就绪
                //   ⇒ queued 恒 false ⇒ 下次开门**再随机抽两位**、再设一次 Cooldown
                //   ⇒ 反复几轮之后四位全被设成 Cooldown，电话簿里全部点不动。
                //   现在：**冷却一设上就置位**（抽人只发生一次），插队另用标记、失败可以明天再试，
                //   但绝不再重新抽人/重新设冷却。
                if (cooldownSet)
                {
                    ModData.SetBool(OpeningCooldownKey, true);
                }
                if (queued)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：开局两位随机进入冷却并已排到队首（" + reason + "）");
                }
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：冷却已设，但队列未就绪，下次开门再试（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：开局冷却设置失败 " + e.Message);
            }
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
        /// 四位共用的「下单 → 次日达」骨架。
        ///   · 无分档（原版那种 stockType 0/1/2 我们不要）；
        ///   · 不强制全买（送货客户那边 `isRegularSellDisable = true` 已经是原版「不必全买」的口径）；
        ///   · 冷却由 `UseService()` 负责（它会把 `currentCooldown = cooldownDuration`）。
        /// </summary>
        private static Dialogue MakeOrderDialog(StorePhoneClient client, string helloKey,
                                                string readyKey, Func<StoreClient> unused,
                                                string courierId)
        {
            var d = new Dialogue();
            string who = client != null ? client.GetLocalizedDisplayName() : "???";
            d.SetText(who, Txt.Get(helloKey));
            d.AddChoice(DirectoryMaster.Item("$"), "", "", BuildOrder(client, who, readyKey, courierId),
                        delegate { DoOrder(client, courierId); });
            return d;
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
                PlayerStore.Instance.QueueFuturClient(courierId, 1);    // 次日达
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
            return MakeOrderDialog(client, "dsp_butcher_greet", "dsp_butcher_ready", null, ButcherClientId);
        }

        private static Dialogue LiPhoneDialog(StorePhoneClient client)
        {
            // 李北文：剧情结束后由阿希什顶替（台词见本地化 dsp_ashish_takeover_1/2）
            if (LiReplacedByAshish())
            {
                var d = new Dialogue();
                d.SetText(LocHelper.GetLocalizedClientName("name_ashish"),
                          Txt.Get("dsp_ashish_takeover_1"));
                d.NextDialogue().SetText(LocHelper.GetLocalizedClientName("name_ashish"),
                          Txt.Get("dsp_ashish_takeover_2"));
                return d;
            }
            return MakeOrderDialog(client, "dsp_li_greet", "dsp_li_ready", null, LiClientId);
        }

        private static Dialogue CartelPhoneDialog(StorePhoneClient client)
        {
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
            return MakeOrderDialog(client, "dsp_georgio_greet", "dsp_georgio_ready", null, GeorgioClientId);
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
        /// 李北文是否已被阿希什顶替（剧情结束 / 被举报 / 被击杀）。
        ///
        /// **原版就有判据**，不用我们自造标记：
        ///   `PlayerStore.wantedStatus["wanted6"] == 1` 表示这个通缉角色「已经处理完了」
        ///   —— 写入点是 `PlayerStore.cs:3397`（`wantedStatus[storeClient.wantedPosterId] = 1`），
        ///   读取点是 `StoreClientManager.cs:978`（用同一个判据决定还要不要排李北文的后续剧情）。
        ///   李北文的 wantedPosterId 就是 `"wanted6"`（`StoreClientListWanted.cs:1074-1078`）。
        /// </summary>
        internal static bool LiReplacedByAshish()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store?.wantedStatus == null) return false;
                return store.wantedStatus.TryGetValue("wanted6", out int v) && v == 1;
            }
            catch { return false; }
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
            c.clientFaction = "FACTION_BLACK_MARKET";
            c.isBargainAvailable = false;
            c.clientIntent = StoreClient.ClientIntent.SELLNBUY;
            c.wholesaleDiscount = WholesaleDiscount;
            c.isOfferWholesale = true;
            // owner 2026-12-13：**批发 + 单买都要**（「因为这些角色本身剧情中可以散卖东西」）。
            //   这个字段的原版语义（`NegociationUIManager.cs:947`：`primaryButton.SetInteractable(
            //   list.Count > 0 && !storeClient.isRegularSellDisable && …)`）= 普通成交按钮是否可用：
            //   置 true 就只有「批发」一档可点（原版供货商送货员就是这么设的，`StoreClientListSupplier.cs:41`），
            //   置 false 则**批发（-20%）与逐件购买并存**，与原版剧情里这些人物散卖货的口径一致。
            c.isRegularSellDisable = false;
            c.SetBudget(200);

            c.mainDialogue.SetText(c.displayName, Txt.Get(dialog1))
                .NextDialogue().SetText(c.displayName, Txt.Get(dialog2))
                .SetEndAction(delegate
                {
                    try { deliver(); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：上货失败 " + e.Message); }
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
                if (ModData.GetBool(key, false)) return;

                var store = PlayerStore.Instance;
                var mgr = store != null ? store.storeClientManager : null;
                if (store == null || mgr == null) return;

                if (string.Equals(which, "li", StringComparison.Ordinal))
                {
                    var data = store.storeClientData;
                    if (data == null) return;
                    if (store.wantedStatus != null
                        && store.wantedStatus.TryGetValue("wanted6", out int lv) && lv == 1) return;   // 已处理过就不触发
                    data.liNextVisit = 1;                                    // 第 1 次（supply）
                    data.liNextVisitDay = StoreStation.Instance.dayCounter + 1;
                    ModData.SetBool(key, true);
                    DiagSwitch.Log(Plugin.LogTag + " 李北文：首次叫货 → 已安排个人剧情（次日，" + reason + "）");
                }
                else if (string.Equals(which, "butcher", StringComparison.Ordinal))
                {
                    if (store.wantedStatus != null && store.wantedStatus.TryGetValue("wanted2", out int v) && v == 1) return;
                    // ⚠ owner 2026-12-13：「如果没有相关特质的话，屠夫应该也是次日达」。
                    //   以前这里是 `mgr.AddNextClient(CreateWanted2())`（= clientStack.Insert(0)），
                    //   所以屠夫的个人剧情**当天就插队上门**，跟「电话叫来 → 次日达」的节奏不一致。
                    //   现在：
                    //     · 有「随叫随到」（`dsp_summon_anytime`）⇒ 保持立刻上门；
                    //     · 没有 ⇒ 走原版未来队列 `QueueFuturClient("wanted2", 1)`（次日），
                    //       "wanted2" 在原版 `StoreClientListDict.storeClientDict` 里已注册（CreateWanted2），
                    //       所以明天由原版自己把人送来，不用我们造对象。
                    if (SummonAnytime.Active)
                    {
                        mgr.AddNextClient(StoreClientListWanted.CreateWanted2());
                        DiagSwitch.Log(Plugin.LogTag + " 屠夫：首次到场 → 已排入个人剧情（随叫随到 → 立刻上门）");
                    }
                    else
                    {
                        store.QueueFuturClient("wanted2", 1);
                        DiagSwitch.Log(Plugin.LogTag + " 屠夫：首次到场 → 已排入个人剧情（次日达）");
                    }
                    ModData.SetBool(key, true);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 经销商供货商：触发个人剧情失败 " + e.Message);
            }
        }

        private static StoreClient CreateButcherCourier()
        {
            // 屠夫/李北文：货物表与**原版一致**（owner 口径）→ 直接搬对应厂家的货单
            return MakeCourier(ButcherClientId, "name_the_butcher", "wanted2",
                "dsp_butcher_deliver_1", "dsp_butcher_deliver_2", "dsp_butcher_done",
                ButcherNumber, DeliverButcherStock);
        }

        private static StoreClient CreateLiCourier()
        {
            return MakeCourier(LiClientId, "name_li_bei_wen", "wanted6",
                "dsp_li_deliver_1", "dsp_li_deliver_2", "dsp_li_done",
                LiBeiWenNumber, DeliverLiStock);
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
                for (int i = 0; i < Bill(10); i++) SpawnDrug("dream_dust", 80, 95);
                for (int i = 0; i < Bill(2); i++) SpawnDrug("fanta_pill", 75, 95);
                SpawnDrug("nightmare_dust", 75, 95);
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
                store.AddDirectSellingItemToTable(item);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 经销商供货商：造药失败 " + id + " " + e.Message); }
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
        private static void AddStrict(string id, string kind)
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
                // 奢侈品 2~3 件 —— id 全部来自原版注册表
                // ⚠ 2026-12-12 玩家 RUST流风：「乔治奥会带来一个显示错误的无价值物品」。
                //   嫌疑 id `luxury_supply_crate`：本会话早前已记录它走
                //   `ContainerItemDirectory.LuxurySupplyCrate()` 会撞
                //   `MissingMethodException: GameItem.ReadTagInt`（新版删掉了该 API，别的 mod 因此崩过），
                //   所以从货单里摘掉。其余 id 保留。
                var luxury = new List<string>
                {
                    // 2026-12-12 owner「池子少」：按原版 `StoreClientList.CreateThief()` 的奢侈品货单扩池
                    // （turbo_booster_adv / module_programmer / scratcher_stack 三个 id 均出自那份 5% 概率货单，已核实存在）。
                    "bottled_water_premium", "neuroactive_perfume", "pheromone_perfume",
                    "self_refilling_neuroactive_perfume", "skincare_cream",
                    "portable_water_purifier", "turbo_booster_adv",
                    "module_programmer", "scratcher_stack",
                };
                int n = Bill(RNG.GetRandomInt(2, 3));   // 件数回到原口径；owner 说的是池子少，不是件数（「令人心疼的话费」开着时 +50%）
                for (int i = 0; i < n; i++)
                {
                    AddStrict(RNG.GetRandomElement(luxury), "奢侈品");
                }

                // 各种废料 2~4 件
                // ⚠ 2026-12-12 玩家 RUST流风：「乔治奥会带来**囤积癖的垃圾堆**」——
                //   就是 `trash_pile` / `debris_pile1`，两者属于囤积癖那套，已摘掉。
                var scrap = new List<string>
                {
                    "scrap_metal", "system_module_corrupt", "system_module_ruined",
                    "furnace_module_junk",
                };
                int m = Bill(RNG.GetRandomInt(2, 5));
                for (int i = 0; i < m; i++)
                {
                    AddStrict(RNG.GetRandomElement(scrap), "废料");
                }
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
            // 奥克莫吸 ×10，按street standard（60~80%）铺纯度
            for (int i = 0; i < Bill(10); i++)
            {
                try { store.AddDirectSellingItemToTable(MakeStreetDrug("pink_alt_injector")); } catch { }
            }
            // 咖啡片 ×10（非化学成品，直接上货）
            for (int i = 0; i < Bill(10); i++)
            {
                try { store.AddDirectSellingItemToTable("caffeine_pill"); } catch { }
            }
            DiagSwitch.Log(Plugin.LogTag + " 经销商供货商：李北文上货 20 件（奥克莫吸 ×10 街售标准 / 咖啡片 ×10）");
        }

        /// <summary>造一份「街售标准」纯度的药（60~80%，走原版 `SetCompositionStreetStandard`）。</summary>
        private static GameItem MakeStreetDrug(string id)
        {
            var item = DirectoryMaster.Item(id);
            if (item == null) return null;
            try { ChemFinisherRecipe.SetCompositionStreetStandard(item, id); } catch { }
            return item;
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
        /// 换天兜底：把四位供货商的「已下单」标记全部清掉。
        /// ⚠ 2026-12-11 审计新增：该标记是**存档级** ModData，玩家若在「已下单、人还没来」时存盘退出，
        ///   读档后标记仍是 true ⇒ 那位供货商会被永远判成「已经在来的路上」而叫不来。
        ///   换天意味着上一单已走完或作废，清掉最安全；当天新下的单在 BeginDay 之后才置位，不受影响。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class ResetOrderedOnNewDayPatch
        {
            private static void Postfix()
            {
                try
                {
                    foreach (var cid in new[]
                    {
                        ButcherClientId, LiClientId, CartelClientId, GeorgioClientId,
                    })
                    {
                        SetOrdered(cid, false);
                    }
                }
                catch { }
            }
        }
    }
}
