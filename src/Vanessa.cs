using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 百万大军（They're Millions）里的 **梵妮莎** —— owner 2026-11-12 规格：
    ///   · 改造体狂潮中的特殊事件：一个来买模组的改造体，**看起来完全是正常人类**（没有任何改造体的破绽），
    ///     预算非常高；台词「我叫梵妮莎。」「谢谢，给我来点模组，谢谢。」
    ///   · 若她没被枪毙且有成交 → 「谢谢，你是朋友。这个我们不需要，给你。」+ 柜台留 **200 信用点食品券**；
    ///     之后成为**固定商人**：收购**非 ai 模组的模组 / 能量电池 / 材料 / 医疗用品**，
    ///     出售 AI 模组（数量随时间增加，**友情价 −5%**（2026-11-27 由 +10% 改来；更早是 −25%）），预算参照通缉犯商人；
    ///     台词「我是梵妮莎。」「需要模组，出售加工过的模组。」
    ///     她的违禁品不加价、也不产生犯罪度（owner 2026-11-20 定稿）。
    ///     任何成交后离开 →「谢谢，朋友，多吃点。」并留下 **50 信用点食品券**。
    ///   · 每次出场的图像从池子里随机，**显示名跟着图像来源的角色**（2026-11-19 决定）；
    ///     但自报家门那两句说的是她**自己的名字**（梵妮莎，`dsp_vanessa_name`），
    ///     即「头顶是这次借用的身份、嘴里报的是真名」（2026-11-20 修，见 `WithRealName`）。
    ///   · 两种形态下枪击她都进入「改造体被抓」剧情；放她走**不影响**「放走改造体过多」的结局计数。
    ///
    /// 实现要点：
    ///   · 手搓客户，只从原版模板（`StoreClientListDict.CreateStoreClient`）**借形象与名字**——
    ///     这样 spriteName 不会为空（空会退化成 "default" 剪影，教训见 Byproduct.cs:1263-1302）；
    ///     模板本身不直接复用，避免留下送货员的 SELL 意图、批发标签等残留。
    ///   · `isAug = false`：外观是正常人类，扫描也看不出改造体（规格要求「没有任何破绽」）。
    ///     放走是否计数由原版 `AugHelper.OnAugLeftAlive` 决定 —— 我们也在这里拦她。
    ///   · ⚠ AugHelper 的静态构造里有 `LocalizedLines.Dialogue(...)`，**不能**用 [HarmonyPatch] 属性
    ///     （ModLoader 在 Init 之前 PatchAll，本地化未就绪会抛 invalid operation handle → 整包 running=False，
    ///     见 GatheringStorm.cs:141-142 的事故记录）。所以那两处改成读档/开门时懒挂。
    ///   · 食品券 = 原版物品 `food_stamp`，`PreBuiltItemHelper.CreateRealStamp(amount)` 造真券。
    ///   · 友情价 = `ItemFeature.TemporaryBuying` + `SetPublicDisplay("友情价")`，
    ///     折扣用 `SetPreExposedValueMod(-25)` **和** `SetValueModifier(-25)` 双设（暴露前后同价），
    ///     标签由 ItemFeature 自己渲染成 `-友情价 (-25%)`。
    /// </summary>
    internal static class Vanessa
    {
        internal const string ClientId = "dsp_vanessa";
        internal const string ClientIdMerchant = "dsp_vanessa_merchant";

        private const int FirstStamp = 200;
        private const int ShopStamp = 50;
        /// <summary>
        /// 她摊上 AI 模组的**价格系数**（正数 = 比原价贵）。
        /// owner 2026-11-24：「砍到 +10%」→ 2026-11-27 再定稿为 **−5%（并改名为「友情价」）**——
        /// 原来是「友情价 -25%」（`FriendDiscount = 25`，`Discount(-25)`）；2026-11-26 曾改成 +10% 加价，2026-11-27 定稿为 **−5% 折扣**，
        /// 玩家「傻豆」反馈「300 一个受限神经模组太超模」，于是直接改成比原价贵 10%。
        /// </summary>
        /// <summary>
        /// 她货上的价格系数（**正=加价 / 负=折扣**）。owner 2026-11-27 定稿：由「+10% 加价」改为 **−5%（折扣）**。
        /// 推导：`FriendDiscount = -PricePercent = 5`，调用处 `ItemFeatureList.Discount(-FriendDiscount)` = `Discount(-5)`，
        /// 再 `SetValueModifier(-5)` ⇒ 暴露前后都是 −5%。
        /// 历史：曾是「友情价 −25%」（`FriendDiscount = 25`、`Discount(-25)`），后改为 +10% 加价，现为 −5% 折扣。
        /// </summary>
        private const int PricePercent = -5;
        /// <summary>旧名保留（有些日志/注释还引用它）：现在的语义是「价格系数」，不再是折扣。</summary>
        private const int FriendDiscount = -PricePercent;
        /// <summary>owner 2026-11-23：配给站被拒之门外时她留的「合成肉罐头」= 原版 processed_meat
        /// （`FoodItemHelper.InitFoodItem(..., isCanned: true, isMeat: true)`，配给站货架上那件）。</summary>
        private const string CannedMeatId = "processed_meat";
        /// <summary>固定商人上门的星期：owner 2026-11-14 定稿「梵妮莎固定周四来」。
        /// 游戏口径 `(AfterhourWeekday)(dayCounter % 7)`，Sunday=0 → 周四 = 4（第 1 天是周一）。</summary>
        private const int MerchantWeekdayMod = 4;

        /// <summary>
        /// 她这次上门要摆的 AI 模组清单（owner 2026-11-20 定稿：「出售的物品随时间增加」，上限与曲线我定）。
        /// 曲线：
        ///   · 总数 = 3 + min(5, day/10)：第 1~9 天 3 个，之后每 10 天 +1，第 50 天封顶 8 个；
        ///   · 不受控（`system_uncapped_neural_core`，基础价值 1500）从 1 个起，每 25 天 +1，封顶 3 个；
        ///   · 其余用受控（`system_capped_neural_core`，基础价值 250）。
        /// </summary>
        private static string[] BuildModuleIds()
        {
            int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
            int total = 3 + Mathf.Clamp(day / 10, 0, 5);      // 3 → 8
            int uncapped = 1 + Mathf.Clamp(day / 25, 0, 2);   // 1 → 3
            int capped = Mathf.Max(0, total - uncapped);
            var ids = new System.Collections.Generic.List<string>();
            for (int i = 0; i < capped; i++) ids.Add("system_capped_neural_core");
            for (int i = 0; i < uncapped; i++) ids.Add("system_uncapped_neural_core");
            return ids.ToArray();
        }

        private const string FirstDoneKey = "dsp_vanessa_first_done";
        private const string MerchantKey = "dsp_vanessa_merchant";
        private const string LastShopKey = "dsp_vanessa_last_shop";
        /// <summary>她是否被枪击过（owner 2026-11-16 方案 B 之后，只有枪击能断掉「转固定商人」这条线）。</summary>
        private const string ShotKey = "dsp_vanessa_shot";

        /// <summary>
        /// 本次会话里「已经为哪一天排过她」。⚠ 2026-11-15 修（与百万大军同源）：
        /// 原版 `clientStack` 不进存档（StoreClientManager.cs:7-8），而 `BeginDay` 只在睡觉时
        /// 跑一次、紧接着就存档 → 存档里「已排过」的标记在，队列却没了 → 读档后她永远不再来。
        /// 所以「已排过」只用内存判断；读档清空（`ResetSession`），开门时重新排一次。
        /// </summary>
        private static int _firstQueuedDay = int.MinValue;
        private static int _merchantQueuedDay = int.MinValue;

        /// <summary>读档 / 新开局：清掉内存里的排期标记，让开门那一刻重新排她。</summary>
        internal static void ResetSession()
        {
            _firstQueuedDay = int.MinValue;
            _merchantQueuedDay = int.MinValue;
        }

        /// <summary>
        /// 取图像用的原版客户模板池（随机取一个）。
        /// ⚠ id 必须和 `StoreClientListDict` 的键**完全一致**（已反编译核对）：
        ///   `courrier*` 是 courrier 不是 courier；杂货客是 `scavGeneric*Seller` 不是 `scav*Seller`。
        ///   写错一个 → `CreateStoreClient` 拿不到模板 → 手搓客户 spriteName 为空 →
        ///   立绘退化成 "default" 通用剪影（Byproduct.cs:1263 的教训）。
        /// </summary>
        private static readonly string[] TemplatePool =
        {
            "merchant", "shadyMerchant",
            "courrierRedImp", "courrierChem", "courrierPharma", "courrierMining",
            "scavGenericFoodSeller", "scavGenericHouseholdSeller",
            "scavGenericMaterialSeller", "scavGenericMedSeller",
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkTheyreMillions);

        /// <summary>
        /// 「不要这个 AI 模组商人」的开关键 —— 2026-11-27 玩家 hokaho2000 在工坊提问：
        /// 「選了百萬大軍為什麼會跳出商人賣 Ai 模組？可以弄一個選項把它關掉嗎？」
        /// 回答：梵妮莎**本来就是「百万大军」附带的服务**（`Vanessa.Active` 就挂在那条特质上），
        /// 不是 bug。但既然玩家不喜欢她，就给一个游戏选项：关掉后她**不再上门**，
        /// 特质本身的「改造人翻倍」等效果照常生效。
        /// </summary>
        internal const string OffKey = "dsp_vanessa_off";

        internal static bool Suppressed()
        {
            // ⚠ 2026-12-01 #93：以前 `IndexLoad` 的位置在 `ModData` **之前**，而 `IndexLoad` 抛异常
            //   会落到下面那个 `ModData` 兜底 —— 逻辑本身没错。真正的问题在 `ModOptions` 那边
            //   把开关语义写反了（勾上反而放她来），已在 ModOptions 修正。
            //   这里额外把「读不到 = 不抑制」写明确，并补一行诊断，方便玩家再报时定位。
            try
            {
                string v = SaveFiles.IndexLoad<string>(OffKey, null);
                if (!string.IsNullOrEmpty(v)) return v == "1";
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 梵妮莎：读开关(dsp_vanessa_off)失败，改读存档内设置 " + e.Message);
            }
            try { return ModData.GetInt(OffKey, 0) == 1; } catch { return false; }
        }

        /// <summary>真的要不要让她来（特质生效 + 未被开关关掉）。</summary>
        internal static bool Enabled() => Active && !Suppressed();

        /// <summary>最近一次被枪击的梵妮莎（离开结算要看有没有挨枪）。</summary>
        private static bool _shotVanessa;

        /// <summary>
        /// 这位（本次上门的）她到底有没有成交过 —— 离开结算要不要给食品券靠这条。
        ///
        /// ⚠ owner 2026-11-19：「凡妮莎在离开时给食品券没有发生」。
        /// 根因（反编译核实）：她的 `clientIntent` 是 `SELLNBUY`，而 `StoreClient.CompleteBusiness()`
        /// （StoreClient.cs:313-321，唯一会置 `isBusinessComplete` 的地方）在
        /// `NegociationUIManager.OnDealAcceptClick`（:1282 `case SELL`）/
        /// `OnOfferAcceptClick`（:1308-1345）两条路径里**只对 SELL / BARTER / INFORMATION_DEALER / GUNSMITH
        /// 有调用**，`SELLNBUY` 那两个 case（:1293、:1336）只走 `TrySellItem()` / `BuyItem()`，
        /// 而 `TrySellItem → SellItemFromTable → SellItem`、`BuyItem → BuyItemFromTable → BuyItem`
        /// 都不打这个标记 → `isBusinessComplete` 永远 false → 我们判 `traded` 永远 false → 食品券永远不发。
        ///
        /// 所以改成自己记：直接挂成交真正发生的两个方法（`PlayerStore.SellItem` / `PlayerStore.BuyItem`）。
        /// </summary>
        private static bool _tradedThisVisit;

        /// <summary>击杀结算前的 augPresence（她挨枪时要把原版的「击杀 -presence」还回去）。</summary>
        private static int _presenceBeforeShot = -1;

        // ---------------------------------------------------------------- 调度

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class SchedulePatch
        {
            private static void Postfix()
            {
                try { EnsurePatches("换天"); } catch { }
                Schedule("换天");
            }
        }

        internal static void Schedule(string reason)
        {
            try
            {
                if (!Enabled()) return;   // 开关关掉后梵妮莎不再上门（Active 仍在，只是不排她的班）
                var store = PlayerStore.Instance;
                var station = StoreStation.Instance;
                if (store == null || station == null || store.storeClientManager == null) return;

                int firstDone = 0, merchant = 0;
                try { firstDone = ModData.GetInt(FirstDoneKey, 0); } catch { }
                try { merchant = ModData.GetInt(MerchantKey, 0); } catch { }

                int today = station.dayCounter;

                // ① 第一次：**改造体狂潮期间**来一次（owner 规格是「改造体狂潮中的特殊事件」，
                //    所以判定用的是 TheyreMillions 的狂潮窗口，而不是「改造体出现过」那么宽）
                // FirstDoneKey 现在存的是「哪一天排的」（0 = 从没排过；旧存档里的 1 仍按已排过处理）。
                bool firstPending = firstDone <= 0 || (firstDone == today && _firstQueuedDay != today);
                if (firstPending)
                {
                    if (!store.isAugIntroduced || store.isAugEnded) return;
                    if (!TheyreMillions.FrenzyToday())
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：改造体已出现但今天不在狂潮期内，等她下次再到场（" + reason + "）");
                        return;
                    }
                    // 先塞人、再落标记：塞失败就下次再来（否则一次异常她永远不出现）
                    store.storeClientManager.AddClient(CreateFirstVisit());
                    try { ModData.SetInt(FirstDoneKey, today); } catch { }
                    _firstQueuedDay = today;
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：第一次上门（买模组，预算很高）（" + reason + "）");
                    return;
                }

                // ② 之后：**固定周四**上门（owner 2026-11-14：「梵妮莎固定周四来」）
                //    owner 2026-11-16 方案 B：**不再要求第一次必须成交**。只要她来过一次、而且没被枪击，
                //    隔天起就自动转成固定商人（这里兜底：万一那天闭店时她还在队列里被清掉、
                //    OnLeave 没跑到，第二天照样能转）。
                if (merchant == 0 && firstDone > 0 && firstDone != today && !ShotEver())
                {
                    merchant = 1;
                    try { ModData.SetInt(MerchantKey, 1); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：第一次上门已过去（第 " + firstDone + " 天，成交与否不限）"
                              + "→ 按方案 B 转为固定商人，之后每周四来");
                }

                if (merchant == 1)
                {
                    if (today % 7 != MerchantWeekdayMod) return;
                    int last = -999;
                    try { last = ModData.GetInt(LastShopKey, -999); } catch { }
                    // 今天排过、且本会话确实排过 → 不重复；否则（读档后队列丢了）补排一次
                    if (last == today && _merchantQueuedDay == today) return;
                    // 先塞人、再落标记（与上面首次分支一致：AddClient 抛异常就别把这一天吞掉）
                    store.storeClientManager.AddClient(CreateMerchantVisit());
                    try { ModData.SetInt(LastShopKey, today); } catch { }
                    _merchantQueuedDay = today;
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：固定商人上门（周四，第 " + today + " 天）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 梵妮莎：调度失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 两种形态

        /// <summary>
        /// 手搓客户，但**形象/名字从原版模板里借**（只读取，不沿用模板的意图与标签）。
        /// 为什么不用模板本身：`CreateStoreClient` 出来的是「已完成」的客户，再改 intent / 再
        /// `CompleteClientCreation()` 会留下模板残留（送货员的 SELL 意图、批发标签等），
        /// 见 Byproduct.cs:1271-1327 的做法（那边只在模板上换对白，且不再 CompleteClientCreation）。
        /// </summary>
        private static StoreClient BaseClient(string identifier)
        {
            string sprite = null, name = null, faction = null;
            try
            {
                string tpl = TemplatePool[UnityEngine.Random.Range(0, TemplatePool.Length)];
                var t = StoreClientListDict.CreateStoreClient(tpl);
                if (t != null)
                {
                    sprite = ResolveSprite(t);
                    name = t.displayName;
                    faction = t.clientFaction;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：取模板失败 " + e.Message); }

            var c = new StoreClient();
            c.identifier = identifier;
            // owner 2026-11-19：「凡妮莎名字不该显示为凡妮莎，而是其随机到的角色的名字」。
            // 所以显示名跟着这次随机到的模板角色走（图像和名字同源，`t.displayName` 由模板自己本地化）。
            // `dsp_vanessa_name` 只在模板取不到名字时兜底，避免出现空名字被 UI 显示成空白。
            string fixedName = Txt.Get("dsp_vanessa_name");
            c.displayName = !string.IsNullOrEmpty(name)
                ? name
                : (!string.IsNullOrEmpty(fixedName) && fixedName != "dsp_vanessa_name" ? fixedName : "Vanessa");
            if (!string.IsNullOrEmpty(sprite)) c.spriteName = sprite;
            if (!string.IsNullOrEmpty(faction)) c.clientFaction = faction;
            c.IsPersonalConsumption = false;
            c.acceptRetailMarkup = false;
            c.chargesContrabandMarkup = false;   // owner 2026-11-20：她的违禁品不加价（不挂违禁品加价特征）
            c.isBargainAvailable = false;
            c.CanExposeChem = true;
            _shotVanessa = false;
            _tradedThisVisit = false;       // 新一次上门，成交标记从零开始
            return c;
        }

        /// <summary>客户形象：`spriteName` 空会让 GetSprite() 退化成通用剪影（Byproduct.cs:1263）。</summary>
        private static string ResolveSprite(StoreClient c)
        {
            try
            {
                if (c == null) return null;
                if (!string.IsNullOrEmpty(c.spriteName)) return c.spriteName;
                if (c.possibleSprites != null && c.possibleSprites.Count > 0)
                {
                    return c.possibleSprites[UnityEngine.Random.Range(0, c.possibleSprites.Count)];
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 把对白里的 <c>{vanessa}</c> 换成她**自己的名字**（`dsp_vanessa_name`，12 个语种各自本地化过）。
        ///
        /// 两次 owner 决定的叠加（不冲突）：
        ///   · 2026-11-19：「凡妮莎名字不该显示为凡妮莎，而是其随机到的角色的名字」→
        ///     显示名（`displayName`，也就是对话框里的说话人标签）跟着这次随机借用的模板角色走；
        ///     当时顺手把自报家门那两句也改成了 <c>{name}</c> 占位符（同一次替换见
        ///     `_tools/vanessa-name-placeholder.py`）。
        ///   · 2026-11-20（玩家实测截图）：「bug：梵妮莎应该说自己是梵妮莎而不是其抽到的人名」——
        ///     截图里她头顶显示「红魔鬼快递员」、嘴上说「我是红魔鬼快递员。」。
        ///     所以自报家门那两句（`dsp_vanessa_1_1` / `dsp_vanessa_2_1`）改用 <c>{vanessa}</c>：
        ///     嘴上说的是真名，头顶仍是这次借用的/冒充的身份。
        /// 于是现在：显示名 = 这次借用的身份，自报家门 = 报出真名。
        /// 用 <c>Replace</c> 而不是 <c>string.Format</c>：译文里还有别的成对大括号时不会被当成格式占位符炸掉。
        /// </summary>
        private static string WithRealName(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("{vanessa}", StringComparison.Ordinal) < 0) return text;
            string n = null;
            try { n = Txt.Get("dsp_vanessa_name"); } catch { }
            if (string.IsNullOrEmpty(n) || n == "dsp_vanessa_name") n = "Vanessa";
            return text.Replace("{vanessa}", n);
        }

        internal static StoreClient CreateFirstVisit()
        {
            var c = BaseClient(ClientId);
            try
            {
                c.clientFaction = "FACTION_BLACK_MARKET";
                // ⚠ owner 2026-11-17：「梵妮莎不再收购 ai 模组」——她只卖，不收。
                //   以前第一次上门是 `BUY`（她高价收玩家的模组），现在统一改成 `SELL`（她带自己的货来卖），
                //   并且**不给任何 clientBuyingTagList / clientBuyingIdList**，
                //   这样 `StoreClient.IsClientBuyingThisItem` 对任何物品都返回 false，她什么都不收。
                c.clientIntent = StoreClient.ClientIntent.SELLNBUY;
                c.cooldown = 3;
                c.SetBudget(600 + StoreStation.Instance.dayCounter * 10);
                    // owner 2026-11-26：原本 1800+40d / 2500+30d 是普通顾客（250~300+2d）的**约 10 倍**，
                    // 砍到「大商人」档（参照：普通顾客 RNG.GetRandomInt(250,300)+day*2、富客 750+rand(250)+day、
                    // 大商人档 500~750、卡特尔 200+day*4）。
                    try { DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：首次登门收购预算 "
                              + (600 + StoreStation.Instance.dayCounter * 10)
                              + "（第 " + StoreStation.Instance.dayCounter + " 天）"); } catch { }
                ConfigureBuying(c);

                var line2 = new Dialogue();
                line2.SetText(c.displayName, Txt.Get("dsp_vanessa_1_2"));
                // 2026-11-27 玩家报「梵妮莎随机台词冒出「共存派向你致敬」」：根因是下面那句 c.AddBasicDialog()
                //   —— 它是原版通用客套对白，结尾带**模板自带派系**的问候（我们只是从 StoreClientListDict 借形象/名字，
                //   模板派系不是她），而且它在我们这两句之后又把链接上了 → 她的对白会漏出别的派系台词。
                //   这里显式断链：line2 之后置空，原版那些客套节点永远走不到。
                line2.nextDialogue = null;
                c.mainDialogue.SetText(c.displayName, WithRealName(Txt.Get("dsp_vanessa_1_1")))
                    .SetNextDialogue(line2)
                    .SetEndAction(delegate
                    {
                        // 第一次上门也把货摆上（和固定商人那次一样，在原版送货员的 endAction 时点）
                        try { PlaceAiModules(); } catch { }
                    });

                c.OnDismiss = delegate { OnLeave(c, true); };
                try { c.AddBasicDialog(); } catch { }
                // 2026-11-27：AddBasicDialog 会往链尾补原版客套节点（含模板派系问候）—— 它在我们断链**之后**跑，
                //   所以这里再断一次，确保她的对白永远只到我们那两句为止。
                try { line2.nextDialogue = null; } catch { }
                c.CompleteClientCreation();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：第一次客户构造失败 " + e.Message); }
            return c;
        }

        internal static StoreClient CreateMerchantVisit()
        {
            var c = BaseClient(ClientIdMerchant);
            try
            {
                c.clientFaction = "FACTION_BLACK_MARKET";
                // owner 2026-11-17：她不再收购模组 → `SELLNBUY` 改成 `SELL`，收掉 buying 列表。
                c.clientIntent = StoreClient.ClientIntent.SELLNBUY;
                c.cooldown = 3;
                c.SetBudget(800 + StoreStation.Instance.dayCounter * 12);
                    // owner 2026-11-26：同上，砍到大商人档（800+12d）。
                    try { DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：周四上门收购预算 "
                              + (800 + StoreStation.Instance.dayCounter * 12)
                              + "（第 " + StoreStation.Instance.dayCounter + " 天）"); } catch { }
                ConfigureBuying(c);

                var line2 = new Dialogue();
                line2.SetText(c.displayName, Txt.Get("dsp_vanessa_2_2"));
                line2.nextDialogue = null;   // 同首次：断链，避免漏出模板派系的客套台词
                c.mainDialogue.SetText(c.displayName, WithRealName(Txt.Get("dsp_vanessa_2_1")))
                    .SetNextDialogue(line2)
                    .SetEndAction(delegate
                    {
                        // 到场时把 AI 模组摆上直接售货台（原版送货员也是在这个 endAction 里摆货）
                        try { PlaceAiModules(); } catch { }
                    });

                c.OnDismiss = delegate { OnLeave(c, false); };
                try { c.AddBasicDialog(); } catch { }
                try { line2.nextDialogue = null; } catch { }   // 周四那趟同样再断一次
                c.CompleteClientCreation();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：固定商人构造失败 " + e.Message); }
            return c;
        }

        /// <summary>
        /// 她的收购口径（owner 2026-11-20 定稿）：**只收**这四类 ——
        ///   · 模组（`MODULE`），但不收 AI 模组（黑名单 id：`system_capped_neural_core` / `system_uncapped_neural_core`）；
        ///   · 能量电池（`ENERGY_CELL`）；
        ///   · 材料（`MATERIAL`）；
        ///   · 医疗用品（`MEDICAL`）。
        ///
        /// 反编译依据（`StoreClient.IsClientBuyingThisItem`，StoreClient.cs:446-487）：
        ///   白名单走 `clientBuyingTagList` 逐个 `IsTag` 匹配；`SetGameItemType(type)` 会 `EnableTag(type)`
        ///   （GameItem.cs:2279-2283），所以类型字符串本身也是 tag，直接塞进 buyingTagList 即可。
        ///   黑名单走 `IsClientRefusingItem` 里的 `clientBlackIdList.Contains(identifier)`（StoreClient.cs:380）。
        /// </summary>
        private static void ConfigureBuying(StoreClient c)
        {
            try
            {
                if (c == null) return;
                try { c.clientBuyingTagList = new System.Collections.Generic.List<string>(); } catch { }
                try { c.clientBlackIdList = new System.Collections.Generic.List<string>(); } catch { }
                foreach (var t in new[] { "MODULE", "ENERGY_CELL", "MATERIAL", "MEDICAL" })
                    try { if (!c.clientBuyingTagList.Contains(t)) c.clientBuyingTagList.Add(t); } catch { }
                foreach (var id in new[] { "system_capped_neural_core", "system_uncapped_neural_core" })
                    try { if (!c.clientBlackIdList.Contains(id)) c.clientBlackIdList.Add(id); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：收购口径=白名单 MODULE(非ai)/ENERGY_CELL/MATERIAL/MEDICAL，黑名单=两个 neural_core");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：设置收购口径失败 " + e.Message); }
        }

        /// <summary>
        /// 违禁品卖给梵妮莎**不产生犯罪度**（owner 2026-11-20 定稿：「其违禁品不加价也不产生犯罪度」）。
        ///
        /// 原版 `SecData.CheckSoldContraband`（SecData.cs:585-624）在玩家卖出带 `CONTRABAND_ITEM_TAG`
        /// 的物品时会 `CommitCrime("CONTRABAND_TRAFFICKING", …)`（黑市派系 `FACTION_BLACK_MARKET`
        /// 在 `ApplyCrimeModifier` 里是减半，SecData.cs:653-656，不是归零）。
        /// 这里只拦「物品是违禁品」这一支：卖给她时整段跳过，赃物 `FENCING` 那支照旧。
        /// </summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.CheckSoldContraband))]
        internal static class NoContrabandCrimePatch
        {
            private static bool Prefix(GameItem gameItem, StoreClient client)
            {
                try
                {
                    if (gameItem != null && gameItem.IsTag("CONTRABAND_ITEM_TAG") && IsVanessa(client)) return false;
                }
                catch { }
                return true;
            }
        }

        /// <summary>把 AI 模组摆上直接售货台，打「友情价 -25%」。</summary>
        private static void PlaceAiModules()
        {
            var store = PlayerStore.Instance;
            if (store == null) return;
            int placed = 0;
            string[] moduleIds = BuildModuleIds();
            for (int i = 0; i < moduleIds.Length; i++)
            {
                try
                {
                    GameItem item = DirectoryMaster.Item(moduleIds[i]);
                    if (item == null) break;
                    try
                    {
                        // 「友情价」的正规做法：直接用原版工厂 `ItemFeatureList.Discount(mod)`
                        // （ItemFeatureList.cs:146-159），它就是原版 `EquipmentCondition.Discount()`
                        // 和「批发/清仓折扣」共用的那一个：
                        //   FeatureType.TemporaryBuying / identifier="discount" / category="discount"
                        //   valueStage=Market / isFeatureMatch=true
                        //   标签 = LocHelper.GetLocalizedMechanic("item_feature_client_discount")（跟着游戏语言走）
                        //   SetPreExposedValueMod(mod)
                        // 以前自己拼：少了 identifier/category/isFeatureMatch，标签是空壳，
                        // 工具提示看不到属性、价签也是空的（玩家 Тыква 俄语区最先报的就是这个）。
                        var f = ItemFeatureList.Discount(-FriendDiscount);
                        // ⚠ 补一刀（技能 §46.1）：GetCurrentValueMod（ItemFeature.cs:380-399）未暴露时读
                        // preExposeValueModifier、被顾客/放大镜**暴露后**改读 valueModifier ——
                        // 工厂只设了前者，不补的话暴露之后 -25% 会悄悄变回原价。
                        try { f.SetValueModifier(-FriendDiscount); } catch { }
                        // ⚠ 2026-11-27 owner：这一修正**改名为「友情价」**（原来显示的是原版「顾客折扣」标签）。
                        //   键 `dsp_vanessa_friend_price` 已存在于 mod CSV（zh.csv:585「友情价」）。
                        //   取不到就退回中文兜底，绝不把原始 key 显示给玩家。
                        try
                        {
                            string priceLabel = Txt.Get("dsp_vanessa_friend_price");
                            if (string.IsNullOrEmpty(priceLabel) || priceLabel == "dsp_vanessa_friend_price")
                                priceLabel = "友情价";
                            f.SetPublicDisplay(priceLabel);
                            f.SetActualDisplay(priceLabel);
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：设置『友情价』标签失败 " + e.Message); }
                        item.AddItemFeature(f);

                        // ⚠ 2026-11-27 玩家截图：梵妮莎一走，她货上的「供货商加价」就没了（折扣却还在）。
                        //   根因：`ItemFeatureList.PremiumBuy()` 的特征类型是 **`FeatureType.ClientTemporary`**
                        //   （ItemFeatureList.cs:711），而客人离场走 `PlayerStore.DismissCurrentClient`
                        //   → `EmporiumEntry.RemoveTemporaryClientFeatureFromItems()`（EmporiumEntry.cs:1594-1601）
                        //   → `GameItem.RemoveTemporaryClientFeature()`（GameItem.cs:2360-2363，删掉所有 ClientTemporary）。
                        //   对照：`ItemFeatureList.Discount(...)` 用的是 **`TemporaryBuying`**（ItemFeatureList.cs:146-158），
                        //   所以折扣活下来了 —— 正好就是玩家截图里「折扣在、加价没了」。
                        //   修法（owner 方向 A）：保持特征形态、只换类型 —— 字段照抄 PremiumBuy，但类型用 TemporaryBuying。
                        //   ⚠ category 与 identifier 都取 "premiumBuy"（2026-11-27 审计规格）：vanilla 的供货商加价就是同一 category，
                        //     工具提示/价格链路认得它；我们不再自己造 dspPremiumBuy 这个旁支 category。
                        //   ⚠ 生命周期：TemporaryBuying 在**成交完成**时会被清（`PlayerStore.cs:3167` 一笔业务完成后
                        //     backInv 全量 RemoveFeatureTemporaryBuying；另 `:2707` PerformOnSoldCheck 也清），
                        //     所以加价只作用于议价/成交这一刻，**玩家买走后不会留在物品上**（与顾客折扣一致，符合原版语义）。
                        try
                        {
                            int pct = 50;
                            float mult = 1f;
                            try
                            {
                                mult = Difficulty.Rules.supplierMarkupMultiplier;   // 难度 1/2/3
                                pct = Mathf.RoundToInt(50f * mult);                 // → 50/100/150
                            }
                            catch { }

                            var markup = new ItemFeature(ItemFeature.FeatureType.TemporaryBuying)
                            {
                                identifier = "premiumBuy",
                                category = "premiumBuy",   // 按审计规格：与 identifier 一致，vanilla 的「供货商加价」也是这个 category
                                valueStage = ItemFeature.ValueStage.Market,
                                isFeatureMatch = true
                            };
                            string label = "";
                            try { label = LocHelper.GetLocalizedMechanic("item_feature_supplier_markup"); } catch { }
                            try { markup.SetPublicDisplay(label); } catch { }
                            try { markup.SetActualDisplay(label); } catch { }
                            // ⚠ §46.1 双设：未暴露时读 preExposeValueModifier、暴露后读 valueModifier
                            try { markup.SetPreExposedValueMod(pct); } catch { }
                            try { markup.SetValueModifier(pct); } catch { }
                            item.AddItemFeature(markup);
                            DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：" + moduleIds[i] + " 已挂供货商加价 " + pct
                                      + "%（TemporaryBuying，难度×" + mult + "）；当前议价 "
                                      + item.GetNegociatedValue());
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：挂供货商加价失败 " + e.Message); }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：挂友情价失败 " + e.Message); }
                    // ⚠ 2026-11-16 修（玩家 Тыква + owner 截图）：她的货以前摆到**前面那张柜台**（frontInvinvElement），
                    // 但「买卖」面板判定能不能买，读的是**后仓**：`PlayerStore.OnWeightedAreaChanged()`
                    // （PlayerStore.cs:3076-3090）只从 `backInvinvElement.childItems` 里挑 negotiation 物品，
                    // 且要求 `!IsItemOwned` + 意图 SELL/SELLNBUY 才走 `PlacedItemForBuying`。
                    // 所以摆在前面柜台 = 看得见、点不进交易面板、买不了。现在改摆后仓并主动刷一次 UI。
                    bool placedOk = false;
                    try
                    {
                        var entry = EmporiumEntry.Instance;
                        var back = entry != null ? entry.backInvinvElement : null;
                        if (back != null)
                        {
                            // 她的货：必须 !owned，玩家才能掏钱买（owned 就变成玩家自己的货）。
                            // ⚠ 不要用 `AddDirectToWeightedTable`（PlayerStore.cs:2582-2586）：它是
                            //   `TryAcceptAllOrDestroy`，后仓放不下就把这件货**直接销毁**
                            //   （GraphUtils.cs:96-104 → DestroyIfUnplaced），下面那条「退回前面柜台」的兜底
                            //   拿到的会是个已经被销毁的对象 —— 玩家看到的就是「货没了、也买不了」。
                            //   所以这里自己来：先标非拥有，再**非破坏地**塞进后仓。
                            try { GeneralHelper.SetItemOwned(item, false); } catch { }
                            int moved = 0;
                            try { moved = GraphUtils.TryAcceptAll(back, item); } catch { }
                            placedOk = moved > 0 && item.parentInventory == back;
                            if (!placedOk)
                                DiagSwitch.Warn(Plugin.LogTag + " 梵妮莎：后仓放不下这件货（TryAcceptAll 返回 "
                                                 + moved + "）→ 改摆前面柜台");
                        }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：摆进后仓失败 " + e.Message); }

                    if (!placedOk)
                    {
                        // 后仓放不下才退回前面柜台（至少玩家能看见并手动搬）
                        store.AddDirectSellingItemToTable(item, isOwend: false);
                        DiagSwitch.Warn(Plugin.LogTag + " 梵妮莎：后仓放不下，改摆前面柜台（可能在交易面板里买不到）");
                    }
                    placed++;
                    try
                    {
                        long v = 0; try { v = item.GetNegociatedValue(); } catch { }
                        string nm = ""; try { nm = item.GetDisplayName(); } catch { }
                        string where = "无"; try { where = item.parentInventory == null ? "无" : item.parentInventory.identifier; } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：摆上 AI 模组 " + item.identifier + "「" + nm + "」"
                                  + " 议价=" + v + " 已拥有=" + GeneralHelper.IsItemOwned(item)
                                  + " 特征数=" + (item.itemFeatures != null ? item.itemFeatures.Count : -1)
                                  + " 所在=" + where);
                    }
                    catch { }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：摆 AI 模组失败 " + e.Message); }
            }
            try { PlayerStore.Instance.OnWeightedAreaChanged(); } catch { }   // 让「买卖」面板立刻看到这些货
            DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：摆上 " + placed + " 个 AI 模组（友情价 "
                          + (PricePercent > 0 ? "+" : "") + PricePercent + "%）");
        }

        // ---------------------------------------------------------------- 离开结算

        private static void OnLeave(StoreClient c, bool firstVisit)
        {
            try
            {
                if (c == null) return;
                bool traded = false;
                // `isBusinessComplete` 对 SELLNBUY 永远不置位（见 `_tradedThisVisit` 的注释），
                // 所以以我们自己记的成交标记为准，`isBusinessComplete` 只当兜底。
                try { traded = c.isBusinessComplete; } catch { }
                if (!traded) traded = _tradedThisVisit;

                if (firstVisit)
                {
                    if (traded && !_shotVanessa)
                    {
                        GiveStamp(FirstStamp);
                        // 规格是两句：「谢谢，共存派赞赏你。」+「这个我们不需要，给你。」
                        Notify("dsp_vanessa_1_3");
                        Notify("dsp_vanessa_1_4");
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：第一次有成交 → 尝试留 " + FirstStamp
                                  + " 食品券（配给站被禁时会跳过，改留罐头）");
                    }
                    else
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：第一次没成交或被枪击（成交=" + traded
                                  + "，枪击=" + _shotVanessa + "），不留食品券");
                    }

                    // owner 2026-11-16 方案 B：「就算没成交，第 13/18 天之后也按固定周四来（不看成交）」。
                    // 所以这里只拦「枪击」——她被当场抓走就没这条线了；成交与否不再影响转商人。
                    if (!_shotVanessa && !ShotEver())
                    {
                        try { ModData.SetInt(MerchantKey, 1); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：第一次见面结束（不管有没有成交）→ 转为固定商人，之后每周四来");
                    }
                    else
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：她被枪击过 → 不会成为固定商人");
                    }
                }
                else if (traded)
                {
                    GiveStamp(ShopStamp);
                    Notify("dsp_vanessa_2_3");
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：固定商人成交后离开 → 尝试留 " + ShopStamp
                              + " 食品券（配给站被禁时会跳过，改留罐头）");
                }

                // owner 2026-11-23：配给站被拒之门外（banned_commissary）时，她每次离开前留一罐合成肉。
                // 被枪击抓走那次不给（人都被抓了）。
                if (!_shotVanessa) GiveCannedMeatIfBanned(firstVisit ? "第一次见面离开" : "固定商人上门离开");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：离开结算失败 " + e.Message); }
        }

        /// <summary>这一局里她是否被枪击过（持久化；方案 B 之后只有它能让「转固定商人」失效）。</summary>
        private static bool ShotEver()
        {
            try { return ModData.GetInt(ShotKey, 0) == 1; } catch { return false; }
        }

        private static void GiveStamp(int amount)
        {
            try
            {
                // ⚠ 2026-11-28（玩家报「选了『无配给站』也给食品券」）：
                //   配给站被拒之门外（原版 `banned_commissary`）时食品券**根本花不出去**；
                //   原设计正是这时改用「合成肉罐头」补偿（`GiveCannedMeatIfBanned`，owner 2026-11-23）。
                //   所以这里先判一次：命中就不发券，补偿交给罐头那条路。
                bool banned = false;
                try { banned = StartingOptions.Has(StartingOptions.VanillaBannedCommissaryId); } catch { }
                if (banned)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：玩家配给站被拒之门外 → 不发 " + amount
                              + " 食品券（改由合成肉罐头补偿；券花不出去）");
                    return;
                }
                var stamp = PreBuiltItemHelper.CreateRealStamp(amount);
                if (stamp != null) PlayerStore.Instance?.AddDirectSellingItemToTable(stamp, isOwend: true);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：发食品券失败 " + e.Message); }
        }

        /// <summary>
        /// owner 2026-11-23 规格：「梵妮莎在点了配给站拒之门外时会给一个合成肉罐头」。
        ///
        /// 「配给站拒之门外」= 原版开局特质 `banned_commissary`（`StartingOptions.VanillaBannedCommissaryId`，
        /// 禁止进入配给站）—— 她留的食品券只能在配给站花，被禁入就等于券没用，所以她改塞一罐吃的。
        /// 「合成肉罐头」= 原版物品 `processed_meat`：`FoodItemDirectory.ProcessedMeat()` 里
        /// `FoodItemHelper.InitFoodItem(gameItem, 800, isCanned: true, isMeat: true)`，就是罐头装的合成肉，
        /// 也正是配给站货架上卖的那一件（`CommissaryData` 的 FOOD 清单里有它）。
        ///
        /// 时机：她**离开时**（和发食品券同一个地方），每次上门一罐；被枪击抓走的那次不给。
        /// 没有台词 —— owner 没给文案，按规矩不自己编。
        /// </summary>
        private static void GiveCannedMeatIfBanned(string when)
        {
            try
            {
                // ⚠ 2026-11-28（玩家报「没选『配给站拒之门外』也会给罐头」）：
                //   守卫本身是对的，但现象说明「判定为 true 而玩家认为自己没选」。
                //   这里把判定依据一并打出来（含配给站特质状态），玩家日志就能直接定死是哪一种。
                bool banned = false;
                try { banned = StartingOptions.Has(StartingOptions.VanillaBannedCommissaryId); } catch { }
                bool wildRation = false;
                try { wildRation = WildRation.Active; } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：罐头判定 banned_commissary=" + banned
                          + "，配给站特质=" + wildRation + "（" + when + "）");
                if (!banned) return;
                var can = DirectoryMaster.Item(CannedMeatId);
                if (can == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 梵妮莎：合成肉罐头（" + CannedMeatId + "）取不到，跳过");
                    return;
                }
                PlayerStore.Instance?.AddDirectSellingItemToTable(can, isOwend: true);
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：玩家配给站被拒之门外（banned_commissary=true）→ 留下 1 个合成肉罐头（"
                          + when + "，isOwend=true 放前柜）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 梵妮莎：发合成肉罐头失败 " + e.Message); }
        }

        private static void Notify(string key)
        {
            try
            {
                string t = Txt.Get(key);
                if (!string.IsNullOrEmpty(t) && t != key) StoreUIManager.Instance?.Notify(t);
            }
            catch { }
        }

        // ---------------------------------------------------------------- 成交标记（自己记）

        /// <summary>
        /// 「这一趟她到底有没有跟玩家成交」。命中就记下来，离开时决定发不发食品券。
        /// 只在站柜台的是她时记，别的顾客不受影响。
        /// </summary>
        private static void MarkTraded(string how)
        {
            try
            {
                var cur = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                var bp = cur != null ? cur.GetClientBlueprint() : null;
                if (!IsVanessa(bp)) return;
                if (_tradedThisVisit) return;
                _tradedThisVisit = true;
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：本次上门有成交（" + how + "）→ 离开时按成交结算");
            }
            catch { }
        }

        /// <summary>
        /// `PlayerStore.SellItem(GameItem)`：玩家把东西卖给她时真正扣/加钱、转移归属的那一步
        /// （`NegociationUIManager.TrySellItem` → `SellItemFromTable` → 这里，PlayerStore.cs:2797）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]
        internal static class SellItemTrackPatch
        {
            private static void Postfix() { MarkTraded("卖给她"); }
        }

        /// <summary>
        /// `PlayerStore.BuyItem(GameItem)`：玩家从她手里买东西的那一步
        /// （`NegociationUIManager.BuyItem` → `BuyItemFromTable` → 这里，PlayerStore.cs:2650）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyItem))]
        internal static class BuyItemTrackPatch
        {
            private static void Postfix() { MarkTraded("从她那里买"); }
        }

        // ---------------------------------------------------------------- AugHelper 钩子（懒挂）

        private static bool _installed;
        private static bool _warned;

        private static bool IsVanessa(StoreClient c)
        {
            if (c == null) return false;
            return c.identifier == ClientId || c.identifier == ClientIdMerchant;
        }

        /// <summary>
        /// ⚠ 不能写成 [HarmonyPatch]：AugHelper 的静态构造会碰本地化，PatchAll 阶段会直接把整个 mod 搞成
        /// running=False（事故记录见 GatheringStorm.cs:141-142）。所以照它的做法在读档 / 开门时懒挂。
        /// </summary>
        internal static void EnsurePatches(string reason)
        {
            if (_installed) return;
            try
            {
                var left = AccessTools.Method(typeof(AugHelper), "OnAugLeftAlive");
                var kill = AccessTools.Method(typeof(AugHelper), "CleanupKill");
                // 枪击她 → 走原版「捕获」那一支（SHOT_WANTED_CAPTURE），而不是「误杀平民」
                var shoot = AccessTools.Method(typeof(AugHelper), "GetShootResult");
                var capture = AccessTools.Method(typeof(PlayerStore), "OnWantedClientShot");
                if (left == null || kill == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Warn(Plugin.LogTag + " 梵妮莎：没找到 AugHelper.OnAugLeftAlive / CleanupKill，跳过");
                    }
                    return;
                }

                var harmony = new Harmony(Plugin.ModId + ".vanessa");
                harmony.Patch(left, prefix: new HarmonyMethod(typeof(Vanessa)
                    .GetMethod(nameof(OnAugLeftAlivePrefix), BindingFlags.Static | BindingFlags.NonPublic)));
                harmony.Patch(kill, prefix: new HarmonyMethod(typeof(Vanessa)
                    .GetMethod(nameof(CleanupKillPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
                harmony.Patch(kill, postfix: new HarmonyMethod(typeof(Vanessa)
                    .GetMethod(nameof(CleanupKillPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
                if (shoot != null)
                {
                    harmony.Patch(shoot, prefix: new HarmonyMethod(typeof(Vanessa)
                        .GetMethod(nameof(GetShootResultPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
                }
                if (capture != null)
                {
                    // 捕获那一支末尾会调 OnWantedClientShot（通缉犯赏金结算）；她不是通缉犯，跳过
                    harmony.Patch(capture, prefix: new HarmonyMethod(typeof(Vanessa)
                        .GetMethod(nameof(OnWantedClientShotPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
                }
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：放走 / 枪击两处钩子已挂上（" + reason + "）");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 梵妮莎：挂钩子失败（下次再试）" + e.Message);
            }
        }

        /// <summary>
        /// 枪击她时的结算分支：原版 AugHelper.GetShootResult() 只在三个人里选 ——
        /// SHOT_AUG(0) 正杀 / SHOT_INNOCENT(1) 误杀平民（会引来拘捕）/ SHOT_WANTED_CAPTURE(2) 捕获。
        /// 她外观是正常人类（isAug = false），原版会判成「误杀平民」，
        /// 而 owner 规格是「枪击梵妮莎 → 改造体被抓」，所以这里直接改判成**捕获**那一支
        /// （SEC 的台词就是「我们按捕获记录」），并让下面对 OnWantedClientShot 的跳过生效，
        /// 免得按通缉犯赏金结算。
        /// </summary>
        private static bool GetShootResultPrefix(ref int __result)
        {
            try
            {
                var shot = AugHelper.GetShotClient();
                var bp = shot != null ? shot.GetClientBlueprint() : null;
                if (!IsVanessa(bp)) return true;
                // owner 2026-11-14：「杀死会检测为改造体」—— 如果她已经被识破成改造体（isAug），
                // 就别拦，走原版 SHOT_AUG → OnGoodKill（正常改造体击杀奖励 / 扣 augPresence / 计击杀）。
                if (bp != null && bp.isAug) return true;

                __result = AugHelper.SHOT_WANTED_CAPTURE;
                _shotVanessa = true;
                try { ModData.SetInt(ShotKey, 1); } catch { }
                Notify("dsp_vanessa_captured");
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：被枪击 → 改判为「捕获」（改造体被抓），不按误杀结算");
                return false;
            }
            catch { return true; }
        }

        /// <summary>
        /// 捕获分支末尾的 OnWantedClientShot 是通缉犯赏金结算；她不是通缉犯，跳过。
        /// owner 2026-11-14 定稿：「被抓 → 和原版『抓错人（误报无辜）』完全一样的结算」。
        /// </summary>
        private static bool OnWantedClientShotPrefix(StoreClient storeClient)
        {
            try
            {
                if (IsVanessa(storeClient))
                {
                    ApplyWrongfulReportEffects();
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// <summary>
        /// 照抄 `PlayerStore.OnCustomerReported` 的 "Wrongful Report" 分支（PlayerStore.cs:3526-3561）：
        /// SEC 声望 -8、wrongfulReportCount+1、RunStats.OnWrongfulReport()、现金≥100 时扣 50、
        /// 出夜报纸条（含「接近上限」的两级警告）。owner 2026-11-14 定案。
        /// </summary>
        private static void ApplyWrongfulReportEffects()
        {
            var store = PlayerStore.Instance;
            if (store == null) return;
            try { StoreReputation.ModSecReputation(-8); } catch { }
            try { store.wrongfulReportCount++; } catch { }
            try { RunStats.OnWrongfulReport(); } catch { }
            bool fined = false;
            try
            {
                if (store.playerCash >= 100) { store.playerCash -= 50; fined = true; }
            }
            catch { }
            try
            {
                string body = LocHelper.GetLocalizedMechanic("mech_report_wrongful");
                if (fined) body += LocHelper.GetLocalizedMechanic("mech_report_fine", 50);
                if (store.wrongfulReportCount + 1 == store.wrongfulReportMax)
                    body += LocHelper.GetLocalizedMechanic("mech_report_next_arrest");
                else if (store.wrongfulReportCount + 2 == store.wrongfulReportMax)
                    body += LocHelper.GetLocalizedMechanic("mech_report_severe_consequences");
                body += "\n\n" + LocHelper.GetLocalizedMechanic("mech_report_rep_decreased");

                var slip = DirectoryMaster.Item("sec_slip");
                string title = LocHelper.GetLocalizedMechanic("mech_report_title");
                slip.ModifyTag("title", delegate (TagState state) { state.Enable().SetString(title); });
                slip.ModifyTag("body", delegate (TagState state) { state.Enable().SetString(body); });
                store.AddDirectSellingItemToTable(slip, isOwend: true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 梵妮莎：被抓出「误报」纸条失败 " + e.Message);
            }
            DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：被抓 → 按「抓错人」结算（SEC 声望 -8、误报 "
                      + store.wrongfulReportCount + "/" + store.wrongfulReportMax + (fined ? "、罚 50" : "") + "）");
        }

        /// <summary>放走改造体会加 augPresence（放多了进结局）；梵妮莎不算。</summary>
        private static bool OnAugLeftAlivePrefix()
        {
            try
            {
                var cur = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                var bp = cur != null ? cur.GetClientBlueprint() : null;
                if (IsVanessa(bp))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：放她走不计入「放走改造体」结局计数");
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// <summary>击杀结算前先记下 augPresence（她挨枪时要还原，捕获 ≠ 击杀）。</summary>
        private static void CleanupKillPrefix()
        {
            try
            {
                var shot = AugHelper.GetShotClient();
                var bp = shot != null ? shot.GetClientBlueprint() : null;
                _presenceBeforeShot = IsVanessa(bp) && PlayerStore.Instance != null
                    ? PlayerStore.Instance.augPresence
                    : -1;
            }
            catch { _presenceBeforeShot = -1; }
        }

        /// <summary>枪击她 → 「改造体被抓」剧情（并把原版「击杀」扣掉的 augPresence 还回去）。</summary>
        private static void CleanupKillPostfix()
        {
            try
            {
                var shot = AugHelper.GetShotClient();
                var bp = shot != null ? shot.GetClientBlueprint() : null;
                if (!IsVanessa(bp)) return;

                _shotVanessa = true;
                try { ModData.SetInt(ShotKey, 1); } catch { }
                // 捕获不是击杀：把 OnGoodKill 里扣掉的 augPresence 还原回去
                if (_presenceBeforeShot >= 0)
                {
                    try { PlayerStore.Instance.augPresence = _presenceBeforeShot; } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：捕获按「被抓」算，augPresence 还原为 "
                              + _presenceBeforeShot + "（不按击杀扣）");
                }
                _presenceBeforeShot = -1;
                Notify("dsp_vanessa_captured");
                DiagSwitch.Log(Plugin.LogTag + " 梵妮莎：被枪击 → 进入「改造体被抓」剧情（不算击杀）");
            }
            catch { }
        }
    }
}
