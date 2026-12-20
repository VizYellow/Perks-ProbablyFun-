using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 稳定合作（0 点，中性）：
    ///   「所有经销商会在周二、周五上门，而非通过电话预定。」
    ///
    /// 实现要点（全部按反编译的真实口径）：
    ///   · 「经销商」= 四家厂家的电话联系人（StorePhoneClient，PhoneClientType.Supplier）：
    ///       8815 红魔鬼 / 3319 化学家 / 4615 药商 / 56371 采矿
    ///   · 原版只有打电话才送货：PhoneDialogList.*Regular() 里
    ///       stockType = 0；PlayerStore.QueueFuturClient("courrierXxx", 1)
    ///       大份：amountSpent >= 门槛时多一个选项，stockType = 1；QueueFuturClient(..., 2)
    ///     门槛：红魔鬼 400 / 化学家 400 / 采矿 350 / 药商 500
    ///   · 星期口径：AfterhourWeekday { Sunday=0, Monday=1, ... }，用 dayCounter % 7；
    ///     第 1 天 = 周一，所以 周二 = 2、周五 = 5
    ///   · 注入点：StoreClientManager.GenerateClient() 每天生成客人，
    ///     末尾 ModHook.FireOnGenerateCustomerVeryLate(this) —— 在这里往 clientStack 里加送货员，
    ///     他们就会当天自己上门。
    ///   · 大份判定沿用原版「大份购货的值」，也就是这家累计成交额 amountSpent 是否过了门槛。
    ///
    /// 电话预定屏蔽：Postfix on StorePhoneClient.GetCallDialog() —— 开了这个特质后，
    ///   打给四家「经销商」会直接接起一段说明（周二、周五自己送），对话里没有任何下单分支，
    ///   也就预订不了。其他联系人（王尔德 / 杰克逊 / Odin …）不受影响。
    /// </summary>
    internal static class StablePartnership
    {
        /// <summary>
        /// 周的换算是游戏自己的口径：(AfterhourWeekday)(dayCounter % 7)，Sunday = 0。
        ///
        /// ⚠ 2026-12-20（装修首周派送员不出现）：「装修」把开局日压到 **-6**（第一周 = -6..0）。
        ///   旧实现直接写 `(AfterhourWeekday)(dayCounter % 7)`。C# 的 `%` 对负数**向零截断**
        ///   （-6 % 7 == -6、-1 % 7 == -1），第一周得到的是 -6..0 这组负数枚举值 ——
        ///   Tuesday(2) / Friday(5) 一次都命中不了 ⇒ 「稳定合作」的四家经销商送货员
        ///   （红魔鬼 / 化学家 / 药商 / 采矿）在装修第一周永远不上门。
        ///   原版 dayCounter 恒 >= 1，所以游戏自己写 `(AfterhourWeekday)(dayCounter % 7)` 没问题；
        ///   是装修这个「负天数开局」把前提打破了。
        ///   这里按 7 取正模：-6 → 1（周一）、0 → 0（周日）、1 → 1（周一）。
        /// </summary>
        private static AfterhourWeekday WeekdayOf(int dayCounter) => (AfterhourWeekday)(((dayCounter % 7) + 7) % 7);

        internal sealed class Supplier
        {
            internal long Number;
            internal string CourierId;
            internal int BulkThreshold;
            internal string Label;
            /// <summary>原版 ClientName 表里的名字 key（夜间开关行用它拼名字，12 语种自动跟随游戏本地化）。</summary>
            internal string ClientNameKey;
            /// <summary>取不到原版名字时的兜底（只在拿不到本地化时用）。</summary>
            internal string ClientNameFallback;
            /// <summary>电话台词键前缀（owner 2026-11-16 定稿，每家 5 句：hello / ask_off / off_done / ask_on / on_done）。</summary>
            internal string KeyPrefix;
        }

        internal static readonly Supplier[] Suppliers =
        {
            new Supplier { Number = StorePhoneClient.RED_IMP_REP_NUMBER, CourierId = "courrierRedImp", BulkThreshold = 400, Label = "红魔鬼", ClientNameKey = "name_red_imp_rep", ClientNameFallback = "红魔鬼代表", KeyPrefix = "dsp_sp_redimp" },
            new Supplier { Number = StorePhoneClient.CHEM_NUMBER,        CourierId = "courrierChem",   BulkThreshold = 400, Label = "化学家", ClientNameKey = "name_ashish",       ClientNameFallback = "阿希什",     KeyPrefix = "dsp_sp_ashish" },
            new Supplier { Number = StorePhoneClient.PHARMA_NUMBER,      CourierId = "courrierPharma", BulkThreshold = 500, Label = "药商",   ClientNameKey = "name_dale",         ClientNameFallback = "戴尔",       KeyPrefix = "dsp_sp_dale" },
            new Supplier { Number = StorePhoneClient.MINING_NUMBER,      CourierId = "courrierMining", BulkThreshold = 350, Label = "采矿",   ClientNameKey = "name_caulson",      ClientNameFallback = "科尔森",     KeyPrefix = "dsp_sp_caulson" },
        };

        /// <summary>按客户端反查是哪一家（引用相等；不靠 locID 字符串比对）。</summary>
        private static Supplier FindSupplier(StorePhoneClient client)
        {
            if (client == null) return null;
            try
            {
                var dict = PlayerStore.Instance?.PhoneClientDict;
                if (dict == null) return null;
                foreach (var sup in Suppliers)
                {
                    StorePhoneClient p;
                    if (dict.TryGetValue(sup.Number, out p) && p != null && ReferenceEquals(p, client)) return sup;
                }
            }
            catch { }
            return null;
        }

        internal static void OnGenerateCustomerVeryLate(StoreClientManager manager)
        {
            try
            {
                Run(manager);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作执行失败：" + e);
            }
        }

        // ---------------------------------------------------------------- 订货量档位（owner 2026-11-16）
        /// <summary>玩家在电话里选定的档位：0 = 小份，1 = 大份；没选过返回 -1。</summary>
        private static string TierKey(long number)
        {
            return "dsp_sp_tier_" + number;
        }

        internal static bool HasChosenTier(long number)
        {
            return ChosenTier(number) >= 0;
        }

        internal static int ChosenTier(long number)
        {
            int v = ModData.GetInt(TierKey(number), -1);
            return (v == 0 || v == 1) ? v : -1;
        }

        internal static void SetChosenTier(long number, int tier, string reason)
        {
            ModData.SetInt(TierKey(number), tier == 1 ? 1 : 0);
            DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + number + " 号送货量改成 " + (tier == 1 ? "大份" : "小份")
                      + "（" + reason + "）");
        }

        /// <summary>这一家这次送大份还是小份：玩家选过就听玩家的，否则按原版门槛（累计成交额）算。</summary>
        internal static bool EffectiveBulk(Supplier sup, StorePhoneClient phone)
        {
            if (sup == null) return false;
            int chosen = ChosenTier(sup.Number);
            if (chosen >= 0) return chosen == 1;
            return phone != null && phone.amountSpent >= sup.BulkThreshold;
        }

        /// <summary>
        /// 这个号码现在是不是被「稳定合作」屏蔽了电话预定（= 那一家正在自动上门、打过去也下不了单）。
        /// 现在是**逐家**判定（owner 2026-11-16：「每一家要分开结算」）。
        /// 高昂话费用它决定要不要收通话费：下不了单的电话就不收钱。
        /// </summary>
        internal static bool BlocksPhoneOrder(long number)
        {
            try
            {
                if (!StartingOptions.Has(StartingOptions.PerkStablePartnership)) return false;
                var dict = PlayerStore.Instance?.PhoneClientDict;
                if (dict == null) return false;
                StorePhoneClient phone;
                if (!dict.TryGetValue(number, out phone) || phone == null) return false;
                if (phone.phoneClientType != StorePhoneClient.PhoneClientType.Supplier) return false;
                // 只对**原版四家**经销商生效：别的 mod 加的供货商要保留电话预订（它们往往要先电话选品类才会来）
                foreach (var sup in Suppliers)
                {
                    if (sup.Number == number) return StablePartnershipToggle.Enabled(number);
                }
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作号码判定失败：" + e.Message);
                return false;
            }
        }

        // 2026-11-29 冗余清查：IsVanillaSupplier() 已删（零调用）

        private static void Run(StoreClientManager manager)
        {
            if (manager == null) return;
            if (!StartingOptions.Has(StartingOptions.PerkStablePartnership)) return;

            var station = StoreStation.Instance;
            if (station == null) return;

            var weekday = WeekdayOf(station.dayCounter);
            if (weekday != AfterhourWeekday.Tuesday && weekday != AfterhourWeekday.Friday) return;

            var store = PlayerStore.Instance;
            if (store == null) return;
            var dict = store.PhoneClientDict;
            if (dict == null) return;

            int added = 0;
            foreach (var sup in Suppliers)
            {
                // 逐家判定：这一家关了就只有这一家不自动来（owner 2026-11-16）
                if (!StablePartnershipToggle.Enabled(sup.Number))
                {
                    continue;
                }

                StorePhoneClient phone;
                if (!dict.TryGetValue(sup.Number, out phone) || phone == null) continue;
                if (phone.phoneClientType != StorePhoneClient.PhoneClientType.Supplier) continue;

                // 只跳过「没解锁 / 不认识 / 冷却中」，其余（含 Responding：已解锁但没打过电话）
                // 都送货 —— 之前只放行 Introduction/Regular，玩家没打过电话就永远是 Responding，
                // 结果稳定合作既屏蔽了电话预定、又不送上门，反馈「商人一直不来了」。
                var state = phone.phoneState;
                if (state == StorePhoneClient.PhoneState.NotResponding ||
                    state == StorePhoneClient.PhoneState.None ||
                    state == StorePhoneClient.PhoneState.Cooldown)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + sup.Label + " 跳过（state=" + state + "）");
                    continue;
                }

                if (IsAlreadyComing(store, manager, sup.CourierId)) continue;

                // 「营销额达到大份购货的值」→ 大份，否则小份；玩家在电话里选过就按他选的来。
                // （owner 2026-11-16：「如果有两档配送量可选，在开启服务时新增一个选项：切换订货量」）
                bool bulk = EffectiveBulk(sup, phone);
                phone.stockType = bulk ? 1 : 0;

                var client = StoreClientListDict.CreateStoreClient(sup.CourierId);
                if (client == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：造不出送货员 " + sup.CourierId);
                    continue;
                }

                manager.AddClient(client);
                added++;
                DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + sup.Label + " " + (bulk ? "大份" : "小份")
                          + "上门（累计成交额 " + phone.amountSpent + " / 门槛 " + sup.BulkThreshold
                          + (HasChosenTier(sup.Number) ? "，按玩家选的档位" : "") + "）");
            }

            if (added > 0)
            {
                DiagSwitch.Log(Plugin.LogTag + " 稳定合作：周" + (weekday == AfterhourWeekday.Tuesday ? "二" : "五")
                          + "共 " + added + " 家经销商上门");
            }
        }

        /// <summary>这家已经排过一次了：正在队列里等着、或者已经站在门口，就别再塞一个。</summary>
        private static bool IsAlreadyComing(PlayerStore store, StoreClientManager manager, string courierId)
        {
            try
            {
                if (store.futurStoreClientIdQueue != null && store.futurStoreClientIdQueue.Contains(courierId))
                {
                    return true;
                }

                var stack = manager.clientStack;
                if (stack != null)
                {
                    for (int i = 0; i < stack.Count; i++)
                    {
                        var c = stack[i];
                        if (c != null && courierId == c.identifier) return true;
                    }
                }

                var current = store.currentClientInstance;
                if (current != null)
                {
                    var blueprint = current.GetClientBlueprint();
                    if (blueprint != null && courierId == blueprint.identifier) return true;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作去重检查失败：" + e.Message);
            }
            return false;
        }

        /// <summary>
        /// 送货改在**原版自己的送货阶段**注入：`StoreClientManager.GenerateClient()` 里
        /// `HandleSupplierClient()`（StoreClientManager.cs:1447）就是原版放下经销商的地方，
        /// 在这里 AddClient 跟原版行为一致，不会像放在 very-late 阶段那样可能已经不显示。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleSupplierClient))]
        internal static class SupplierPhasePatch
        {
            private static void Prefix(StoreClientManager __instance)
            {
                try { Run(__instance); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 稳定合作（送货阶段）失败：" + e); }
            }
        }
        // ---------------------------------------------------------------- 电话预定屏蔽

        /// <summary>
        /// 打给经销商时接管这通电话 —— **电话里就能切换「上不上门」**
        /// （owner 2026-11-15：「令稳定合作可以通过电话来切换上门与否」）。
        ///
        /// 两种状态各一套对话，都不改原版对象：
        ///   · 自动上门开着（默认）：原版的下单对话整段换成我们的说明，
        ///     三个选项 = 保持原样 / 以后等我打电话 / 没事了。选「等我打电话」→ `SetEnabled(false)`
        ///     （= 夜间面板那一行同步变灰），下一通电话开始就是原版下单流程。
        ///   · 自动上门关着：先给一句「最近是电话下单」，两个选项 = 我要订货（链到原版对话）/ 还是你们自己上门
        ///     （→ `SetEnabled(true)`）。
        ///
        /// ⚠ 选项气泡的**文字来自 `choiceNextDialogue.plainText`**（DialoguePhoneUIManager.cs:369），
        ///   不是 AddChoice 的 name —— 所以每个选项都要先建一个「玩家台词」节点当标签。
        /// ⚠ 气泡数是 prefab 固定的，原版最多用 3 个（下单 / 大份下单 / 挂断），我们最多也用 3 个。
        /// </summary>
        [HarmonyPatch(typeof(StorePhoneClient), nameof(StorePhoneClient.GetCallDialog))]
        internal static class PhoneOrderBlockedPatch
        {
            private static void Postfix(StorePhoneClient __instance, ref Dialogue __result)
            {
                try
                {
                    if (__instance == null) return;
                    if (!StartingOptions.Has(StartingOptions.PerkStablePartnership)) return;
                    if (__instance.phoneClientType != StorePhoneClient.PhoneClientType.Supplier) return;
                    var sup = FindSupplier(__instance);
                    if (sup == null) return;   // 其它 mod 的供货商不动，否则它们永远来不了

                    string who = __instance.GetLocalizedDisplayName();
                    long number = sup.Number;
                    var root = new Dialogue();

                    if (StablePartnershipToggle.Enabled(number))
                    {
                        // ---- 这一家自动上门中 ----
                        // ⚠ 2026-12-01 #92（玩家 NOSTEP620）：「稳定合作会导致无法主动订货…
                        //   其他模组（如化学拓展）为已有的厂商加入了额外的订货项目的话，就订不了了。」
                        //   根因：以前这里**整个替换** `__result`，第三方 mod 往这家对话里加的订货项
                        //   一起被扔掉。现在改成：**保留原版对话树**，只把原版那两条订货选项摘掉，
                        //   再追加我们自己的「停止订购 / 切换订货量」。
                        //   → 第三方 mod 加的选项留在原位，照样能点。
                        //
                        // 气泡数安全性：原版这一节点最多 3 个选项（小份 / 大份 / 结束通话），
                        // 摘掉订货后剩 1（结束通话），再加我们 2 个 = 3，不超过原版上限
                        //   （`dialogChoiceBubbles` 是 Inspector 定长列表，DisplayChoice 按
                        //   `choices.Count` 索引，超了会抛异常）。
                        // ⚠ 2026-12-02 #92 返工：必须**先找到选项所在节点再摘**，不能在根节点上摘。
                        //   原版四家 `*Regular()` 的根 `dialogue` 只有台词 + `nextDialogue`，
                        //   选项全在 `dialogue2`（`PhoneDialogList.cs:220-224` RedImp；Chemist / Mining /
                        //   Pharma 同构，约 :304 / :395 / :496）⇒ 以前在 `__result` 上摘时
                        //   `choices.Count == 0`、直接 return 0，原版订货项一条没摘掉；
                        //   随后又往 `dialogue2` 追加 2 条 ⇒ 正常拨号 4~5 条对 3 格气泡，
                        //   `DialoguePhoneUIManager.DisplayChoice` 按 `choices.Count` 索引定长列表
                        //   （:363-371）→ 越界崩电话 UI；即使不崩也是「自动上门 + 手动订货」双份。
                        //   快速拨号时 `__result` 恰好就是 `dialogue2`，所以这个 bug 表现为
                        //   「有时好有时坏」，极易漏测。
                        var node = FindChoiceNode(__result);
                        if (node == null)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：" + sup.Label
                                             + " 的原版对话里找不到选项节点，只做日志、不改对话");
                            return;
                        }
                        int removed = RemoveVanillaOrderChoices(node, sup);

                        // 气泡数防御（2026-12-02 #92）：`dialogChoiceBubbles` 是 Inspector 定长列表，
                        // 超了直接抛异常。原版这一节点上限 3（小份 / 大份 / 结束通话），摘掉订货后
                        // 正常只剩「结束通话」1 条、正好能放我们 2 条；但第三方 mod 也会往里加行，
                        // 所以按剩余额度追加：额度只够 1 条时只加「停止订购」，一条都放不下就只告警。
                        const int MaxBubbles = 3;
                        int budget = MaxBubbles - node.choices.Count;
                        if (budget <= 0)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：" + sup.Label
                                             + " 的对话选项已有 " + node.choices.Count + " 条（含第三方），达上限 "
                                             + MaxBubbles + "，本次不追加我们的选项以免电话 UI 越界");
                            return;
                        }

                        var off = new Dialogue();
                        off.SetText("PLAYER", Txt.Get("dsp_sp_option_stop"))
                            .NextDialogue()
                            .SetText(who, Txt.Get(sup.KeyPrefix + "_off_done"))
                            .SetEndAction(HangUp);
                        node.AddChoice(ChoiceIcon(), "", "", off, delegate
                        {
                            StablePartnershipToggle.SetEnabled(number, false, "电话里要求停止订购（" + sup.Label + "）");
                        });
                        budget--;

                        // 「切换订货量」——只有两档可选时才给（原版口径：累计成交额够门槛才有大份）
                        //   owner 2026-11-16：「如果有两档配送量可选，在开启服务时新增一个选项：切换订货量」
                        bool bulkUnlocked = __instance.amountSpent >= sup.BulkThreshold;
                        if (bulkUnlocked && budget > 0)
                        {
                            var tierEntry = new Dialogue();
                            tierEntry.SetText("PLAYER", Txt.Get("dsp_sp_option_tier"))
                                .SetNextDialogue(BuildTierDialog(who, sup, __instance));
                            node.AddChoice(ChoiceIcon(), "", "", tierEntry);
                        }

                        DiagSwitch.Log(Plugin.LogTag + " 稳定合作：「" + sup.Label + "」自动上门中 → 摘掉原版 "
                                  + removed + " 条订货选项，保留第三方选项；追加「停止订购」"
                                  + (bulkUnlocked ? " / 「切换订货量」" : "") + "；选项共 " + node.choices.Count + " 条");

                        // ⚠ 自动上门这一支**不改 `__result`**：我们是在原版对话树上原地改的，
                        //   直接 return 才能让第三方 mod 加的选项和原版台词都保留下来。
                        return;
                    }
                    else
                    {
                        // ---- 这一家电话订货中 ----
                        // 固定第一句 hello；「服务关」出现 ask_on；选项 = 原版下单行（去掉「[结束通话]」）+「继续订购」；
                        //   「开启成功」出现 on_done。
                        root.SetText(who, Txt.Get(sup.KeyPrefix + "_hello"));

                        var ask = new Dialogue();
                        ask.SetText(who, Txt.Get(sup.KeyPrefix + "_ask_on"));
                        root.SetNextDialogue(ask);

                        // ①「继续订购」→ 恢复自动送货
                        var on = new Dialogue();
                        on.SetText("PLAYER", Txt.Get("dsp_sp_option_resume"))
                            .NextDialogue()
                            .SetText(who, Txt.Get(sup.KeyPrefix + "_on_done"))
                            .SetEndAction(HangUp);
                        ask.AddChoice(ChoiceIcon(), "", "", on, delegate
                        {
                            StablePartnershipToggle.SetEnabled(number, true, "电话里要求继续订购（" + sup.Label + "）");
                        });

                        // ②「我要订货」→ 进原版下单菜单（去掉「[结束通话]」+ 去掉送达日期，只留量）
                        var vanillaNode = FindChoiceNode(__result);
                        if (vanillaNode != null)
                        {
                            PrepareVanillaOrderNode(vanillaNode, sup);

                            var order = new Dialogue();
                            order.SetText("PLAYER", Txt.Get("dsp_stable_partnership_phone_order"))
                                .SetNextDialogue(vanillaNode);
                            ask.AddChoice(ChoiceIcon(), "", "", order);
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：" + sup.Label
                                             + " 找不到原版下单菜单，「我要订货」这一条没加");
                        }

                        DiagSwitch.Log(Plugin.LogTag + " 稳定合作：对 " + __instance.locID + "（" + sup.Label
                                  + "）的电话（电话订货中：继续订购 / 我要订货）");
                    }

                    __result = root;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 稳定合作电话接管失败：" + e.Message);
                }
            }

            /// <summary>
            /// 订货量档位对话框（owner 2026-11-16）：说明当前档位 + 两个选项「小份 / 大份」，
            /// 选完写进 ModData（`StablePartnership.SetChosenTier`），周二的自动送货就按这个档位来。
            /// </summary>
            private static Dialogue BuildTierDialog(string who, Supplier sup, StorePhoneClient phone)
            {
                bool bulkNow = EffectiveBulk(sup, phone);
                var node = new Dialogue();
                node.SetText(who, Txt.Fmt("dsp_sp_tier_ask",
                    Txt.Get(bulkNow ? "dsp_sp_tier_bulk" : "dsp_sp_tier_small")));

                for (int tier = 0; tier <= 1; tier++)
                {
                    string key = tier == 1 ? "dsp_sp_tier_bulk" : "dsp_sp_tier_small";
                    int captured = tier;
                    var pick = new Dialogue();
                    pick.SetText("PLAYER", Txt.Get(key))
                        .NextDialogue()
                        .SetText(who, Txt.Fmt("dsp_sp_tier_done", Txt.Get(key)))
                        .SetEndAction(HangUp);
                    node.AddChoice(ChoiceIcon(), "", "", pick, delegate
                    {
                        SetChosenTier(sup.Number, captured, "电话里切换订货量（" + sup.Label + "）");
                    });
                }
                return node;
            }

            /// <summary>选项图标：和原版所有选项一样用 "$" 那一件。</summary>
            private static GameItem ChoiceIcon()
            {
                try { return DirectoryMaster.Item("$"); } catch { return null; }
            }

            // 2026-11-29 冗余清查：MaxChoiceBubbles 常量已删（零调用）

            /// <summary>沿 `nextDialogue` 找第一个带选项的节点（原版的下单菜单就在那里）。</summary>
            private static Dialogue FindChoiceNode(Dialogue start)
            {
                var node = start;
                for (int i = 0; i < 8 && node != null; i++)
                {
                    var choices = node.choices;
                    if (choices != null && choices.Count > 0) return node;
                    node = node.nextDialogue;
                }
                return null;
            }

            /// <summary>
            /// 只摘掉「原版订货」那几条选项，**保留第三方 mod 加的选项和原版台词**（2026-12-01 #92）。
            ///
            /// 认法（三重保险，宁可少删也绝不误删第三方的行）：
            ///   ① 选项的下一节点 `plainText` 里含原版订货台词键的去方括号文本前缀
            ///      （`PhoneDialogue` 表的 `red_imp_order1` / `chem_order2` / … 全 8 条，见
            ///      `PhoneDialogList.cs:180-497`）——
            ///      ⚠ 这些文案带 `{0}/{1}` 参数（数量/天数），实际 rendered 文案**不带占位符**，
            ///        所以只能拿「占位符之前那段固定前缀」比；
            ///   ② 选项支持对象是 `$`（钱）且名字为空（原版订货行就是这样建的：
            ///      `AddChoice(DirectoryMaster.Item("$"), "", "", order1, …)`）；
            ///   ③ 它的下一节点最终会挂一个 `QueueFuturClient("courrier…")` 的 endAction —— 这条太弱，不用。
            ///
            /// 只有 ① 命中才删。第三方 mod 加的订货项用的是它们自己的文案，不会命中 ①。
            /// </summary>
            private static int RemoveVanillaOrderChoices(Dialogue from, Supplier sup)
            {
                int removed = 0;
                try
                {
                    if (from?.choices == null || from.choices.Count == 0) return 0;

                    // 收集「原版订货行」的固定文本：前缀（占位符之前）与后缀（占位符在句首时取之后那段）
                    var prefixes = VanillaOrderPrefixes(out var tails);
                    if (prefixes.Count == 0 && tails.Count == 0)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：取不到原版订货台词，无法区分第三方选项，本次不改对话");
                        return 0;
                    }

                    for (int i = from.choices.Count - 1; i >= 0; i--)
                    {
                        var next = from.choices[i].Item2;
                        if (next == null) continue;
                        string text = next.plainText;
                        if (string.IsNullOrEmpty(text)) continue;

                        if (!IsVanillaOrderLine(text, prefixes, tails)) continue;

                        from.choices.RemoveAt(i);
                        removed++;
                        DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + sup.Label + " 摘掉原版订货选项「" + text + "」");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 稳定合作：摘原版订货选项失败 " + e.Message);
                }
                return removed;
            }

            /// <summary>
            /// 原版 8 条订货台词的固定文本，全部语种都收。
            ///   · `prefixes`：占位符**之前**那段固定文本（数量在中间/句尾的语言）→ 用 StartsWith 判
            ///   · `tails`   ：占位符**在句首**时取占位符**之后**那段 → 用 Contains 判
            /// 两者分开是因为句首占位符的语言拿不到有意义的「前缀」（前缀会是空串，而 StartsWith("") 恒真）。
            /// </summary>
            private static System.Collections.Generic.List<string> VanillaOrderPrefixes(
                out System.Collections.Generic.List<string> tails)
            {
                var list = new System.Collections.Generic.List<string>();
                tails = new System.Collections.Generic.List<string>();
                string[] keys =
                {
                    "red_imp_order1", "red_imp_order2",
                    "chem_order1", "chem_order2",
                    "mining_order1", "mining_order2",
                    "pharma_order1", "pharma_order2",
                };
                for (int i = 0; i < keys.Length; i++)
                {
                    string raw = Loc.Table("PhoneDialogue", keys[i], null);
                    if (string.IsNullOrEmpty(raw)) continue;
                    // 模板带 {0}/{1}：只取第一个占位符之前的固定部分
                    int brace = raw.IndexOf('{');
                    string head;
                    if (brace > 0)
                    {
                        head = raw.Substring(0, brace);
                    }
                    else if (brace == 0)
                    {
                        // ⚠ 2026-12-02 审计 P2：数量在句首的语言，第一个占位符就在开头 ⇒ `Substring(0, 0)` 是空串，
                        //   而 `StartsWith("")` 恒为 true ⇒ 会把**所有**选项都当成原版订货摘掉（含第三方 mod 的）。
                        //   这时改取「第一个占位符之后」的固定部分，按「整段包含」判定。
                        int end = raw.IndexOf('}');
                        string tail = end >= 0 ? raw.Substring(end + 1) : raw;
                        tail = tail.Trim().Trim('[', ']', '（', '(', ' ', '\u3000');
                        if (tail.Length >= 3) tails.Add(tail);
                        continue;
                    }
                    else
                    {
                        head = raw;   // 没有占位符：整句都是固定文本
                    }
                    head = head.Trim().Trim('[', ']', '（', '(', ' ', '\u3000');
                    if (head.Length >= 2) list.Add(head);
                }
                return list;
            }

            /// <summary>这一行的文案像不像原版订货台词（前缀命中，或句首占位符语言的固定尾段被包含即算）。</summary>
            private static bool IsVanillaOrderLine(string text, System.Collections.Generic.List<string> prefixes,
                                                   System.Collections.Generic.List<string> tails)
            {
                string s = text.Trim().Trim('[', ']', ' ', '\u3000');
                for (int i = 0; i < prefixes.Count; i++)
                {
                    if (s.StartsWith(prefixes[i], StringComparison.Ordinal)) return true;
                }
                for (int i = 0; i < tails.Count; i++)
                {
                    if (s.IndexOf(tails[i], StringComparison.Ordinal) >= 0) return true;
                }
                return false;
            }

            /// <summary>
            /// 整理原版下单菜单（owner 2026-11-16）：
            ///   ① 摘掉最后那条「[结束通话]」（认法：它的 `choiceNextDialogue.plainText` == `PhoneDialogue.end_call`，
            ///      原文 / 去方括号都比一遍，认不出来就不动，绝不误删下单那一行）；
            ///   ② 把下单行的「（次日送达）/（{1}日后送达）」这类送达日期尾巴去掉，只留量
            ///      —— owner：「送货日期和那个不匹配了，不用画蛇添足」。
            /// </summary>
            private static int PrepareVanillaOrderNode(Dialogue from, Supplier sup)
            {
                int kept = 0;
                try
                {
                    if (from?.choices == null || from.choices.Count == 0) return 0;

                    string endCall = Loc.Table("PhoneDialogue", "end_call", "[结束通话]");
                    string endBare = string.IsNullOrEmpty(endCall) ? null : endCall.Trim().Trim('[', ']').Trim();

                    for (int i = from.choices.Count - 1; i >= 0; i--)
                    {
                        var next = from.choices[i].Item2;
                        string text = next?.plainText;
                        string bare = string.IsNullOrEmpty(text) ? null : text.Trim().Trim('[', ']').Trim();

                        bool isEndCall = !string.IsNullOrEmpty(text)
                                         && (string.Equals(text, endCall, StringComparison.Ordinal)
                                             || (endBare != null && string.Equals(bare, endBare, StringComparison.Ordinal)));
                        if (isEndCall)
                        {
                            from.choices.RemoveAt(i);
                            DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + sup.Label + " 的电话菜单去掉原版「" + text + "」");
                            continue;
                        }

                        string stripped = StripDeliverySuffix(text);
                        if (!string.IsNullOrEmpty(stripped) && stripped != text)
                        {
                            try { next.SetText(next.title, stripped); } catch { }
                            DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + sup.Label + " 下单行「" + text + "」→「" + stripped + "」");
                        }
                        kept++;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 稳定合作：整理原版下单菜单失败 " + e.Message);
                }
                return kept;
            }

            /// <summary>
            /// 去掉选项里的送达日期，只留量（owner 2026-11-16：「x 日送达等等不要写，只要量」）。
            /// 12 语种实测只有两种写法：
            ///   · 末尾括号（全角「（明日送达）」/ 半角「(Next Day Delivery)」）—— zh/en/ja/de/fr/es/pl 都是这种；
            ///   · 俄语是逗号后面跟一句「, доставка …」，没有括号。
            /// 两种都处理；认不出来就原样返回（宁可多写一句，也不要把量删掉）。
            /// </summary>
            private static string StripDeliverySuffix(string text)
            {
                if (string.IsNullOrEmpty(text)) return text;
                string s = text.TrimEnd();

                // 选项文字是「[订购8份啤酒（次日送达）]」这种带方括号的，先把右括号拿掉
                string tail = "";
                if (s.EndsWith("]", StringComparison.Ordinal)) { tail = "]"; s = s.Substring(0, s.Length - 1).TrimEnd(); }
                else if (s.EndsWith("】", StringComparison.Ordinal)) { tail = "】"; s = s.Substring(0, s.Length - 1).TrimEnd(); }

                if (s.Length > 0 && (s[s.Length - 1] == '）' || s[s.Length - 1] == ')'))
                {
                    // ① 末尾括号：全角「（次日送达）」/ 半角「(Next Day Delivery)」
                    int open = s.LastIndexOfAny(new[] { '（', '(' });
                    if (open > 0) s = s.Substring(0, open).TrimEnd();
                }
                else
                {
                    // ② 俄语是「… с доставкой на следующий день」这种尾句（既没括号也没逗号）：
                    //    找到「достав」再往前退到那个空格，把它整段切掉。
                    int d = s.LastIndexOf("достав", StringComparison.OrdinalIgnoreCase);
                    if (d > 1)
                    {
                        int cut = s.LastIndexOf(' ', d - 1);
                        if (cut > 0) s = s.Substring(0, cut).TrimEnd();
                        // 「… сновидений с доставкой」切完会留一个介词「с」；「… кус., доставка」会留逗号
                        s = s.TrimEnd(',', '，', ' ');
                        if (s.EndsWith(" с", StringComparison.OrdinalIgnoreCase)
                            || s.EndsWith(" со", StringComparison.OrdinalIgnoreCase))
                            s = s.Substring(0, s.Length - 2).TrimEnd();
                    }
                }

                return s + tail;
            }

            private static void HangUp()
            {
                try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
                try { PhoneUIManager.Instance.CloseUI(); } catch { }
            }
        }
    }
}

