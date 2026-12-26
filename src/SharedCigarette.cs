using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 有烟同享：把一包烟分享给当前接待中的顾客，加预算 + 交易奖励。
    ///
    /// 交互入口：原版右键菜单（ItemContextHandler，右键弹出的「打开 / 使用 / 装备 / …」）。
    ///   - 原版菜单是写死的 1×7 网格，没有对外 API 能加条目，所以这里在 OnEventInit 之后
    ///     重建网格成 1×8，把原 7 个按钮搬过去，末行加「有烟同享」。
    ///   - 只有烟（CIGARETTE_TAG）才显示这一行，其余物品照旧 7 行。
    ///   - 原版右键走 InputActionManager 的 KeyCode 通道、不经过 EventSystem，
    ///     所以挂 TreeNodeRender.OnPointerClick 收不到右键（旧版就是这么失效的）。
    ///
    /// 效果（清单 L226，2026-12-20 最终权威）：赝品 预算 +20% / 交易奖励 +5%；正品好处翻倍 → +40% / +10%。
    /// </summary>
    internal static class SharedCigarette
    {
        // 清单 L226（最终权威）：赝品 预算 +20%、交易奖励 +5%；正品好处翻倍 → +40%、+10%。
        // 旧稿的固定 +50/+100 与声望倍率 +0.6/+1.2 已删除（常量清零，不再给这两项）。
        // ⚠ 2026-11-17 owner 定过交易奖励 5% / 10%，新稿沿用这一档，只换了预算和删掉声望倍率。
        // ⚠ 2026-11-30 预算口径（数值未动）：固定值与百分比都加在**原版已经算好的顾客预算之上**，
        //    并且**只加一次**；写回走 `OverrideBudget`，绝不重跑 `StoreClient.ApplyBudgetModifier()`。
        //    旧写法走 `SetBudget`，而它体内会再跑一次 `ApplyBudgetModifier` ⇒ 店吸引力(≥900 时 ×2)/
        //    背书等级/马屁精这些倍率会在**整份预算**上叠第二次，玩家看到的就是「分一包烟预算直接翻倍」。
        internal const int FakeBudgetFlat = 0;          // 2026-12-20 新稿：不再加固定值
        internal const int FakeBudgetPercent = 20;
        internal const int FakeTradeBonusPercent = 5;
        internal const int BudgetFlat = 0;              // 2026-12-20 新稿：不再加固定值
        internal const int BudgetPercent = 40;          // 赝品 20% ×2
        internal const int TradeBonusPercent = 10;      // 赝品 5% ×2
        // 声望倍率：叠加到 StoreClient.tradeReputationMultiplier（原版基准 1.0），
        // 原版结算时 StoreReputation.OnItemTraded 会 value = MultiplyAndRound(value, GetTradeRepMultiplier())。
        // 2026-12-20 新稿不再给声望倍率：旧 +0.6 / +1.2 清零（补丁会因 bonus <= 0 直接跳过）。
        internal const double FakeRepBonus = 0.0;
        internal const double RepBonus = 0.0;
        private static readonly Dictionary<StoreClient, int> _budgetFlat = new Dictionary<StoreClient, int>();
        // 固定值只加一次（后续预算刷新只按百分比走，避免每次刷新都再 +50）
        private static readonly HashSet<StoreClient> _flatUsed = new HashSet<StoreClient>();
        internal const string CigaretteTag = "CIGARETTE_TAG";

        private const string FeatureBuy = "dspShareCigBuyBonus";
        private const string FeatureSell = "dspShareCigSellBonus";
        private const string ButtonName = "nodeButtonShareSmoke";

        private static readonly Dictionary<StoreClient, int> _budgetPct = new Dictionary<StoreClient, int>();
        private static readonly Dictionary<StoreClient, int> _tradePct = new Dictionary<StoreClient, int>();
        // 该客户已拿到的声望加成（2026-12-20 新稿后恒为 0；保留字段只为让旧清理/审计路径不报错）。
        private static readonly Dictionary<StoreClient, double> _repBonus = new Dictionary<StoreClient, double>();
        /// <summary>已打过「找不到奖励记录」miss 日志的客户 id（每客户只打一次，2026-11-29 #66）。</summary>
        private static readonly HashSet<string> _missLogged = new HashSet<string>();

        private static StoreClient _shared;
        /// <summary>
        /// 散烟给同一位顾客的预算只该**放大一次**。玩家「未有归期」报告（截图）：
        /// 「就是 3、4000 预算，散烟就变 2.3 万」—— 根因是 `SetBudget` / `SetClientBudget` 的补丁
        /// 对同一位顾客**每次调用都乘一次** (值+100)×1.1，而这个接口在一次接待里会被反复调用
        /// （原版每次刷新预算都调），于是 3000 → 1.1^n 指数涨，二十来次就到两万多。
        /// 这里记住「原版名义值 / 我们加成后的值」：原版拿名义值再来，直接给加成后的值；已经给过更大的值，原样放行。
        /// 只有出现**新的名义值**时才重新算一次（且固定值只加一次）。
        /// </summary>
        private static readonly Dictionary<StoreClient, int> _budgetBase = new Dictionary<StoreClient, int>();
        /// <summary>已经就「预算膨胀回灌」打过日志的客户（每客户只提示一次）。</summary>
        private static readonly HashSet<StoreClient> _inflationLogged = new HashSet<StoreClient>();
        private static readonly Dictionary<StoreClient, int> _budgetBoosted = new Dictionary<StoreClient, int>();
        /// <summary>
        /// 原版 `SetBudget` / `SetClientBudget` 本次调用送进来的**名义预算**。
        /// Prefix 只记录、不改值；真正的加成在 Postfix 里做（口径见 `ApplyBudgetRefresh`）：
        /// 必须拿名义值来判断这是「原版重新报价」还是「把膨胀后的值回灌」，但**写入**必须在
        /// 原版那份 `ApplyBudgetModifier` 之后，免得店里的倍率在整份预算上被乘第二次。
        /// 主线程单线程执行，`SetBudget` 方法体内不会重入 `SetBudget`，所以一个静态字段够用。
        /// </summary>
        private static int _pendingBudget;

        // 每位「到场顾客」只抽一次。
        // ⚠ 以前按 client.identifier（模板 id）记：同模板的普通顾客（lowerWorker 等）会共享一个 id，
        // 给一个人抽过之后，所有同类顾客永久「已抽过」（2026-11-13 审查 B6）。现在按**运行时实例**记。
        private static readonly HashSet<object> _usedClients = new HashSet<object>();

        private static RichTextElement _shareButton;
        /// <summary>「有烟同享」那一行（等宽逻辑要按「我们自己的行」过滤，见 ContextMenuWidthFix）。</summary>
        internal static RichTextElement ShareButton => _shareButton;
        private static PixelWindow _menuWindow;
        /// <summary>缓存的 EqualizeButtonWidths 反射句柄（别每次开菜单都查一遍）。</summary>
        private static System.Reflection.MethodInfo _equalizeMethod;
        private static string _lastDiagItem;
        private static ItemContextHandler _menuOwner;
 // 2026-11-25 hang fix: reattaching rows can itself rebuild the menu, which fires
 // OnEventPress again and loops forever (main thread stuck, heap thrash). Throttle
 // the repair and stop retrying after a failed attempt until the menu resets.
 private static float _lastRepairAt = -999f;
 private static bool _repairFailed;
 private static int _repairCount;
 /// <summary>解封后已重试的次数（上限 3，见 TryBeginRepair）。</summary>
 private static int _repairRetries;

        /// <summary>
        /// 缓存的行/窗口引用还能不能用。
        ///
        /// 坑（2026-11-13 玩家 k钻哥的小小号：「选用哥斯拉特性，存读档后右键物品会出现 ui 错误，
        /// 确定只有点了哥斯拉特性后才会」）：`RichTextElement` 是**普通 C# 类**，它的 `handler`
        /// 才是 MonoBehaviour（`TreeNodeRender`）。存读档 / 回主菜单再进店会把整棵右键菜单 UI 销毁，
        /// 我们缓存的那几个 `RichTextElement` 引用**不会变成 null**（普通类不走 Unity 的 `==` 重载），
        /// 可它的 handler 已经销毁 → `GridPixelElement.Attach()` 里 `element.handler.SetParent(...)`
        /// 抛 MissingReferenceException，把整个菜单重建打断（新网格还没 Attach 到窗口上），
        /// 玩家看到的就是「右键报 UI 错误 / 菜单空了」。
        /// 只有装了扩展特质（哥斯拉之类）的存档才会走到这条加行路径，所以看着像「哥斯拉专属 bug」。
        /// </summary>
        internal static bool Alive(RichTextElement e)
        {
            if (e == null) return false;
            try
            {
                var h = e.handler;                        // TreeNodeRender : MonoBehaviour
                return h != null && h.gameObject != null; // destroyed 的 Unity 对象按 == 视为 null
            }
            catch { return false; }
        }

        /// <summary>右键菜单的 handler 换了实例 = UI 被重建过 → 我们缓存的东西全部作废（留给下一行重新建）。</summary>
        internal static void ResetIfStale(ItemContextHandler h)
        {
            if (h == null) return;
            if (ReferenceEquals(_menuOwner, h)) return;
            bool hadCache = !ReferenceEquals(_menuOwner, null) || !ReferenceEquals(_shareButton, null);
            _menuOwner = null;
 _repairFailed = false;
 _lastRepairAt = -999f;
 _repairCount = 0;    // 2026-11-27 P0③：以前这个计数**从不清零**，一旦累计到 20 就永久封死（跨场景也不恢复）
 _repairRetries = 0;  // 解封重试次数也随之重置
            _menuWindow = null;
            _shareButton = null;
            _lastDiagItem = null;
            Godzilla.EatButton = null;
            SnackAddiction.EatButton = null;
            Vampire.MeatButton = null;
            FormerGeologist.SipButton = null;
            ParishPriest.AlmsButton = null;
            BloodDonor.DonateButton = null;
            NewspaperStand.SellButton = null;
            // 2026-11-27（程序审计）成龙垃圾拼合回归：这两个引用**漏了**没清 —— handler 换实例后别的按钮全 null 重建，
            // 唯独 Jackie 留着旧引用 ⇒ `ApplyAllRows` 里 `Alive(Jackie.MergeButton)` 返回 false（拼合行不显示），
            // `TriggerButton` 里 `button == Jackie.MergeButton` 也不匹配（点击无效）。订阅者报「更新后合不了垃圾」正是这个。
            Jackie.MergeButton = null;
            HydroButton = null;
            BloodDonor.RedeemButton = null;   // 兑换行同理（2026-11-26 补建的那条）
            TrashChute.DumpButton = null;     // 倾倒行同理（2026-12-14 深审 P2：这里以前漏了，存读档后点击倾倒可能一次无响应）
            if (hadCache)
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：右键菜单界面重建过（新实例），缓存的行全部作废、重新挂");
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkShareCigarette);

        /// <summary>
        /// 换存档/读档复位（2026-12-16 深审 B3）：这一组按顾客记账的集合/字典
        /// （`_usedClients` / `_budgetBase` / `_budgetBoosted` / `_budgetFlat` / `_flatUsed` /
        /// `_budgetPct` / `_tradePct` / `_repBonus` / `_inflationLogged` / `_shared`）
        /// 都是**进程级静态**且没有上限、没有整体清理 —— 只会在真正发烟时逐个写入。
        /// `StoreClient` / `StoreClientInstance` 换档后是另一批实例（旧的不再出现），
        /// 所以旧档那些条目永远不会被访问，却一直被持有（连同实例引用）。
        /// 挂进 `Plugin` 的读档入口那一排（与 WildRation / Vanessa / MutualChoice 同一位置）。
        /// 注意：**不能**在换日时清 —— 这些账要跨天保持（同一位顾客昨天抽过的加成还在）。
        /// </summary>
        internal static void ResetSession()
        {
            try { _usedClients.Clear(); } catch { }
            try { _budgetBase.Clear(); } catch { }
            try { _budgetBoosted.Clear(); } catch { }
            try { _budgetFlat.Clear(); } catch { }
            try { _flatUsed.Clear(); } catch { }
            try { _budgetPct.Clear(); } catch { }
            try { _tradePct.Clear(); } catch { }
            try { _repBonus.Clear(); } catch { }
            try { _inflationLogged.Clear(); } catch { }
            _shared = null;
        }

        /// <summary>
        /// 「水管水培」独立菜单行（owner 2026-12-11：右键「打开」不动，另加一行**不同名**的选项）。
        ///
        /// 只在**水龙头已经被别的 mod 占了窗口**时才需要这一行 ——
        /// 没被占时原版「打开」就能开到我们的窗口（HydroQuestion 会接管那一行）。
        /// </summary>
        internal static RichTextElement HydroButton;
        internal const string HydroButtonName = "nodeButtonHydroWater";
        internal const string HydroTextKey = "dsp_hydro_menu_row";

        /// <summary>这一行要不要出现在当前菜单里（建行/算行数用：只看特质）。</summary>
        internal static bool NeedHydroRow()
        {
            try
            {
                return HydroQuestion.Active;
            }
            catch { return false; }
        }

        /// <summary>
        /// 这一行**这一次**要不要显示：既有水培特质、右键点的又必须是水龙头。
        ///
        /// owner 2026-12-11 的口径：「有选了才有选项，没选没有」。以前这里额外要求
        /// 「水龙头已经被别的 mod（更好的水龙头）占了窗口」才显示，于是：
        ///   · 没装对方 mod 的玩家，右键水龙头**根本看不到「水培」这一行**；
        ///   · 而装了对方 mod 的玩家，右键**任何一件物品**都会看到它（以前这里完全不判断物品）。
        /// 现在统一成：选了水培特质 + 点的是水龙头 = 有这一行，点下去直接开我们自己的窗口；
        /// 点别的物品不会再冒出来。
        ///
        /// 与「更好的水龙头」的共存方式没变：右键/双击水龙头时若它已经占了窗口，我们仍然让路
        /// （`HydroQuestion.TapTakenByOther`），玩家从这一行走我们的界面。
        /// </summary>
        internal static bool NeedHydroRow(GameItem item)
        {
            if (!NeedHydroRow()) return false;
            try { return HydroQuestion.IsTapItemPublic(item); } catch { return false; }
        }
        /// <summary>
        /// 这个客户是不是「刚散过烟的那位」。
        /// ⚠ 2026-11-30：`StoreClient` 实例是复用的，只判 `client == _shared` 会让后面同 identifier 的
        /// 顾客白吃散烟加成（`_tradePct` / `_repBonus` / 卖向·买向特征都按它判）。
        /// 补一条「必须仍是当前顾客」（与 `IsCurrentClient` 同一道防线，不另起清理逻辑）。
        /// </summary>
        internal static bool IsShared(StoreClient client)
            => client != null && client == _shared && IsCurrentClient(client);

        /// <summary>
        /// 这件东西**是不是香烟**（行显不显示只看这个）。
        /// 之前行显隐用的是 CanShare（还要求"在你手上"），于是玩家右键一包
        /// 别人的/柜台上的烟时，那行就变成一个点不动的「—」，看起来像功能坏了。
        /// </summary>
        internal static bool IsCigarette(GameItem item)
        {
            if (item == null) return false;
            try { return item.IsTag(CigaretteTag); }
            catch { return false; }
        }

        // ---- 由子代理误放进内部类、已提升到主类（外层 static）的共用 helper ----

        /// <summary>
        /// 这个 `StoreClient` 是不是**当前正在接待**那位顾客的蓝图。
        /// ⚠ 必须有这一条：`StoreClient` 实例是复用的，`_shared` 一旦指上去就一直成立，
        /// 于是后面每一位新顾客的 `SetBudget` 都会被乘一次 —— 玩家「未有归期」报的
        /// 「3、4000 预算散烟就变 2.3 万」就是这条链（每次接待都乘 1.1，累积成指数）。
        /// </summary>
        private static bool IsCurrentClient(StoreClient client)
        {
            if (client == null) return false;
            try
            {
                var store = PlayerStore.Instance;
                var cur = store != null && store.currentClientInstance != null
                    ? store.currentClientInstance.GetClientBlueprint()
                    : null;
                return cur != null && ReferenceEquals(cur, client);
            }
            catch { return false; }
        }

        /// <summary>这位顾客这一趟的百分比预算加成（正品 60% / 赝品 30%）。</summary>
        private static int PctFor(StoreClient client)
        {
            int pct;
            return _budgetPct.TryGetValue(client, out pct) ? pct : BudgetPercent;
        }

        /// <summary>
        /// 这位顾客这一次的固定预算加成（owner 2026-12-20 新稿已取消固定值，当前恒为 0）。
        /// `_flatUsed` 保证固定值**只加一次**：同一份蓝图后续的预算刷新只按百分比走。
        /// </summary>
        private static int FlatFor(StoreClient client)
        {
            int flat;
            return _budgetFlat.TryGetValue(client, out flat) ? flat : BudgetFlat;
        }

        /// <summary>这包烟能不能分享（特质开着 + 是烟 + 是你的）。</summary>
        internal static bool CanShare(GameItem item)
        {
            if (!Active || item == null) return false;
            try { return item.IsTag(CigaretteTag) && GeneralHelper.IsItemOwned(item); }
            catch { return false; }
        }

        /// <summary>判断这包烟是不是正品（原版鉴定条件 genuineCigarette）。</summary>
        private static bool IsGenuineCigarette(GameItem item)
        {
            try
            {
                var f = item.FindItemFeatureByCategory("CATEGORY_GENUINE_CIGARETTE");
                if (f != null && f.realCondition != null)
                    return f.realCondition.identifier == "genuineCigarette";

                // 兜底：四个检查位都是 0 且没有封条问题 → 视为正品
                if (item.IsTag("CIGARETTE_SEAL_ISSUE")) return false;
                return item.GetTagReadonly("CIGARETTE_SEAL").GetInt() == 0
                       && item.GetTagReadonly("CIGARETTE_LOGO").GetInt() == 0
                       && item.GetTagReadonly("CIGARETTE_LETTERING").GetInt() == 0
                       && item.GetTagReadonly("CIGARETTE_BOX").GetInt() == 0;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------ 右键菜单入口

        /// <summary>把原版 1×7 的右键菜单扩成 1×8，末行是「有烟同享」（默认隐藏）。</summary>
        [HarmonyPatch(typeof(ItemContextHandler), "OnEventInit")]
        internal static class ContextMenuInitPatch
        {
            // Low = 排在其它改右键菜单的 mod 之后：我们重建网格时能把它们的行一起数进来，
            // 一次搬齐、一格不丢（High 的话会先建格，别的 mod 后挂行时没位置）。
            [HarmonyPriority(Priority.Low)]
            private static void Postfix(ItemContextHandler __instance)
            {
                try { EnsureRows(__instance); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：接入右键菜单失败 " + e); }
            }
        }

        /// <summary>
        /// 把我们的扩展行接到右键菜单上（幂等）。
        ///
        /// ⚠ 玩家反馈（2026-11-13，粉红战车）：「你的 MOD 特质添加的（吃分烟等）会覆盖掉其他 MOD
        ///   添加的右键按钮」。机制：这个菜单是一个**固定大小**的 GridPixelElement（1×8，
        ///   `GridPixelElement.cs`：childElements 数组在构造时定死、`canResize=false`），两个 mod
        ///   都要往里加行时先到先得、后到的静默失败，重建网格又会把对方的行顶掉。
        ///
        /// 现在的做法（尽量不碰别人的东西）：
        ///   · 排在**最后**（Priority.Low）接管一次：先把网格里所有活着的行清点一遍，
        ///     行数不够就新建一个「原版行 + 别 mod 的行 + 我们的行 + 6 个空位」的网格，
        ///     全部搬过去、一格不丢（空单元格不占高度，不会多出空白）；
        ///   · 平时只在有空位时 Attach，**绝不无条件重建**（0.9.457 那种每次重建把菜单
        ///     弄成只剩「打开」一行，已回滚）；
        ///   · 右键打开时发现我们的行被别的 mod 顶掉 → 只把缺的行**补挂进现成空位**，
        ///     不重建、不碰别人的行。
        /// </summary>
        /// <summary>
        /// 一次性诊断开关（2026-11-28，玩家「成龙不生效、日志里没有任何『成龙』行」）：
        /// 以前「建行入口没跑到 / 被闸挡回 / 网格拿不到」全是静默的，无从判断是没进菜单还是进了没建行。
        /// 这里按 key 各打一条（全局上限 64），只在诊查用，不改变任何逻辑。
        /// </summary>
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

        internal static void EnsureRows(ItemContextHandler __instance)
        {
            if (__instance == null) return;
            DiagOnce("entry", "有烟同享诊断：EnsureRows 进入（右键菜单建行入口已跑到）");
            // ⚠ 2026-11-27（#25「所有额外右键行同时消失，重启才好」）——**ResetIfStale 必须在所有闸之前**：
            //   它负责清 `_repairFailed` / 计数 / 所有按钮引用；而下面几道闸里有 `if (_repairFailed) return;`。
            //   以前它排在闸后面 ⇒ 一旦被封过一次，连 handler 换实例（换场景/读档/别的 mod 重建菜单）都走不到解封
            //   ⇒ 所有扩展行永久消失，只能重启游戏。这是 2026-11-27 P0 加闸时引入的顺序错误。
            ResetIfStale(__instance);
            // ⚠ 2026-11-28（程序审计）撤掉这里的 `StoreNotOpen()` 闸：
            //   它是 2026-11-27 P0 死循环修复时顺手加的，但**死循环真正路径是 Late Postfix（OnEventPress）**，
            //   而 EnsureRows 是**建行入口**——夜里(CLOSED)/开店前(MORNING)/夜间服务时玩家右键整理库存，
            //   这里一 early-return 就**根本不建扩展行**（散烟/大西瓜/成龙/零食全没了），
            //   而 `TryBeginRepair` 又被同一道闸挡着补不回来 ⇒ 玩家看到的正是「右键按钮消失」。
            //   EnsureRows 本身有幂等保护（`_menuOwner==instance && !OwnRowsMissing`）+ 本行的 `_repairFailed`
            //   第二道闸（含 60 秒 × 3 次解封），不会疯狂重建。`StoreNotOpen()` 只保留在
            //   `ContextMenuPressLatePatch` 与 `TryBeginRepair` 里（那才是真正的死循环路径）。
            if (_repairFailed) { DiagOnce("repair-failed", "有烟同享诊断：修复已被封禁（_repairFailed），本次不建行（等 60 秒解封）"); return; }
            try
            {

                    var t = typeof(ItemContextHandler);
                    var window = ModReflect.Get(__instance, "contextWindow") as PixelWindow;
                    if (window == null) { DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：找不到右键菜单窗口"); return; }

                    var oldGrid = FindMenuGrid(window);
                    LogIfWrapped(window, oldGrid);
                    if (oldGrid == null) { DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：右键菜单不是网格，放弃接入"); return; }

                    // 先把静态引用对齐到网格里真实存在的那几行（按名字）。
                    // 存读档 / 别的 mod 重建菜单之后我们的引用会失效，而旧行还在网格里；
                    // 不对齐的话「缺行判断」「点击判定」全都对不上（只有引用相等才算我们那行），
                    // 于是每次都以为缺行 → 再造一行 → 菜单越点越大。
                    // 幂等：同一实例且我们的行都还在网格里 → 什么都不做（换场景/别的 mod 重建后行会丢，走补挂）
                    if (_menuOwner == __instance && !OwnRowsMissing(oldGrid)) return;

                    // 原版网格是 1×8：open/use/equip/activate/**configure**/toggle/unload/pin。
                    // 之前这里漏了 buttonConfigure，重建后「配置」那一行会直接消失 —— 补上。
                    string[] fieldNames = { "buttonOpen", "buttonUse", "buttonEquip", "buttonActivate", "buttonConfigure", "buttonToggle", "buttonUnload", "buttonPin" };
                    var buttons = new List<RichTextElement>();
                    foreach (var n in fieldNames)
                    {
                        var b = ModReflect.Get(__instance, n) as RichTextElement;
                        if (b != null) buttons.Add(b);
                    }

                    // 原网格尺寸固定，装不下多出来的行 → 新建 1×(按钮数+2)，把原按钮搬过去
                    // （+1 是「有烟同享」，+2 是零食成瘾的「吃掉」；之前只加了 1 格，
                    //   第 9 个元素 attach 不进 1×8 的网格，导致「吃掉」那行压根没显示）
                    // 行数 = 原版按钮 + 本存档真正拥有的扩展特质行。
                    // 之前是固定 +4 再在运行期重建网格，重建会把 window 的子元素换掉，
                    // 点击命中失效 → 反馈「漫游癖 + 哥斯拉 时喝不了核废料」。现在一次建好，不再重建。
                    bool needShare = StartingOptions.Has(StartingOptions.PerkShareCigarette);
                    bool needSnack = StartingOptions.Has(StartingOptions.PerkSnackAddiction);
                    bool needVampire = StartingOptions.Has(StartingOptions.PerkVampire);   // 吸血鬼：食用生肉
                    bool needGodzilla = StartingOptions.Has(StartingOptions.PerkGodzilla);
                    bool needSip = StartingOptions.Has(StartingOptions.PerkFormerGeologist);
                    bool needAlms = StartingOptions.Has(StartingOptions.PerkParishPriest);
                    // ⚠ 献血**和兑换**都已经移到配给站窗口，这里两行都不建（`BloodDonorCommissary.cs`
                    //   在配给站里加了两条：献血 `dsp_blood_donor` / 兑换 `dsp_blood_donor_redeem`）。
                    //   2026-12-01 #89 玩家 Roy「血袋无法兑换」根因就是这里恒 false 而配给站只做了献血。
                    bool needDonor = false;
                    bool needPaper = StartingOptions.Has(StartingOptions.PerkNewspaperStand);
                    bool needJackie = StartingOptions.Has(StartingOptions.PerkJackieChan);   // 成龙：垃圾拼合
                    bool needHydro = NeedHydroRow();                                         // 水培（选了水培特质才有这一行；显示时还
                    // 垃圾管道：倾倒 —— **只在右键垃圾桶这一个实体时出现**（owner 2026-12-14 指正：绑定到实体）
                    bool needDump = TrashChute.Active && TrashChute.IsTrashcanItem(CurrentItem(__instance));

                    // ⚠ 2026-12-14 玩家「牢大」：「垃圾桶没有倾倒键」。这条是最常见的误判来源：
                    //   特质在身、但**右键的对象不是垃圾桶本身**（例如右键箱子里的一件垃圾、或别的 mod
                    //   换掉了垃圾桶实体），倾倒行就按设计不出现。打一条真警告把现场 id 记下来，
                    //   这样“到底是没特质 / 右键错了东西 / 格子不够”能一眼分清（每会话只报一次）。
                    if (TrashChute.Active && !needDump)
                    {
                        var cur = CurrentItem(__instance);
                        if (_dumpTargetWarned.Add("dump-target"))
                        {
                            string trashId = "?";
                            try
                            {
                                var ent = EmporiumEntry.Instance;
                                if (ent != null && ent.trashcan != null) trashId = ent.trashcan.identifier;
                            }
                            catch { }
                            Debug.LogWarning(Plugin.LogTag + " 垃圾管道：特质在身，但这次右键的物品不是垃圾桶实体（id="
                                             + (cur != null && !string.IsNullOrEmpty(cur.identifier) ? cur.identifier : "null")
                                             + "）；垃圾桶实体的 id 是 " + trashId
                                             + " → 倾倒行不会出现（这是设计：只绑垃圾桶实体）");
                        }
                    }

                    int extraRows = 0;
                    if (needShare) extraRows++;
                    if (needSnack) extraRows++;
                    if (needVampire) extraRows++;
                    if (needGodzilla) extraRows++;
                    if (needSip) extraRows++;
                    if (needAlms) extraRows++;
                    if (needDonor) extraRows++;   // 献血
                    if (needDonor) extraRows++;   // 兑换（同一特质两行）
                    if (needPaper) extraRows++;
                    if (needJackie) extraRows++;
                    if (needHydro) extraRows++;
                    if (needDump) extraRows++;

                    // ⚠ 没拥有任何扩展特质：一个格子都不用加，**绝不动原版右键菜单**。
                    // 以前是无条件重建网格（Detach 原按钮 → 新建 GridPixelElement → window.Attach 顶替），
                    // 别的也改右键菜单的 mod（如「自动摆放模组」）会跟着在这个网格上做文章，
                    // 两边互相顶替 → 玩家反馈「右键菜单不可用」。
                    if (extraRows <= 0)
                    {
                        _menuOwner = __instance;
                        DiagSwitch.Log(Plugin.LogTag + " 有烟同享：没有扩展行，保持原版右键菜单不动");
                        return;
                    }
                    if (buttons.Count < 8)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：只找到 " + buttons.Count + " 个原版按钮（应为 8），放弃接入");
                        return;
                    }

                    // ⚠ 别的 mod 也会往这个网格里加行（反馈里的「自动摆放模组」等）。
                    // 我们重建网格时必须把它们**一起搬过去**，否则它们留在被顶掉的旧网格上，
                    // 玩家看到的反馈就是「加了散烟之后别的 mod 的按钮不见了 / 变成空白」。
                    // 别的 mod 也会往这个网格里加行（如「自动分类储物箱」「自动摆放模组」）。
                    // 重建网格时把它们一起搬过去，否则它们会留在被顶掉的旧网格上。
                    var foreign = new List<RichTextElement>();
                    try
                    {
                        // ⚠ 必须用 `AllRows`（扫格子），不能用 `FindAllChildrenType<RichTextElement>`：
                        //   那个永远是空的（RichTextElement 不是 GraphNodeStorage），
                        //   于是「保住别的 mod 的行」这段代码从来就没生效过。
                        foreach (var e in AllRows(oldGrid))
                        {
                            if (e == null) continue;
                            if (buttons.Contains(e)) continue;
                            // ⚠ 我们自己的行**不算 foreign**：它们后面由 AttachOne 统一挂，
                            //   算进 foreign 会被搬一次、再挂一次 → 重复行 / 行数越滚越多
                            //   （玩家 Theshy 2026-11-15「右键菜单越来越大」）。
                            if (IsOurRow(e)) continue;
                            foreign.Add(e);
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 有烟同享：清点别的 mod 的菜单行失败 " + e.Message);
                    }

                    // ⚠ 铁律（owner 定稿）：**装得下就只 Attach，装不下才扩容**。
                    int freeCells = 0;
                    for (int gy = 0; gy < oldGrid.gridHeight; gy++)
                    {
                        for (int gx = 0; gx < oldGrid.gridWidth; gx++)
                        {
                            if (oldGrid.GetElement(gx, gy) == null) freeCells++;
                        }
                    }

                    GridPixelElement grid = oldGrid;
                    bool rebuilt = false;
                    // 玩家「Freeze」2026-11-14 报：日志出现「菜单没有空位，「nodeButtonEatSnack」这行挂不上」。
                    // 原因是当时 freeCells 刚好 >= extraRows，走了「不换网格」分支；之后别的 mod 把剩下那几个
                    // 空位也占了，我们的行被顶掉后再补挂就没地方了。所以这里**要求留 4 个余量**，
                    // 余量不够就重建（重建时再多留 10 个空位）。
                    if (freeCells < extraRows + 4)
                    {
                        rebuilt = true;
                        // 多留 10 个空位：空单元格不占高度（GridPixelElement 对 null 格返回 0 高），
                        // 别的 mod 晚于我们挂行时永远有位置，两边共存，互不覆盖。
                        // ⚠ 但**总行数有硬顶**（MaxMenuRows）：否则每重建一次就多长 10 行，
                        //   玩家看到的就是「右键菜单越来越大」。
                        int wantRows = buttons.Count + foreign.Count + extraRows + 10;
                        if (wantRows > MaxMenuRows) wantRows = MaxMenuRows;
                        var newGrid = new GridPixelElement(1, wantRows);
                        bool movedAll = true;
                        foreach (var b in buttons)
                        {
                            oldGrid.Detach(b);
                            if (!newGrid.Attach(b)) movedAll = false;
                        }
                        foreach (var f in foreign)
                        {
                            oldGrid.Detach(f);
                            if (!newGrid.Attach(f)) movedAll = false;
                        }
                        if (foreign.Count > 0)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 有烟同享：保留别的 mod 的菜单行 " + foreign.Count + " 行");
                        }
                        if (!movedAll)
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：网格重建失败，回退到原版菜单");
                            try
                            {
                                foreach (var b in buttons) { newGrid.Detach(b); oldGrid.Attach(b); }
                                foreach (var f in foreign) { newGrid.Detach(f); oldGrid.Attach(f); }
                            }
                            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：回退失败 " + e.Message); }
                            return;
                        }
                        grid = newGrid;
                    }
                    else
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 有烟同享：原版网格还有 " + freeCells + " 个空位，直接加行、不换网格");
                    }

                    // 我们自己加的行固定用中性灰：之前继承 textColor，遇到红色调（违禁品/危险物品）
                    // 玩家会以为"怎么多了个红色选项"。
                    var color = RenderHandler.ColorPalette.LightGray;

                    // 行数 = 本存档真正拥有的扩展特质数；只建只挂自己的行，绝不删/动别人的行。
                    AttachOne(grid, ref TrashChute.DumpButton, TrashChute.DumpButtonName, Txt.Get("dsp_trash_dump_menu"), needDump, color);
                    AttachOne(grid, ref _shareButton, ButtonName, Txt.Get("dsp_share_cigarette_menu"), needShare, color);
                    AttachOne(grid, ref SnackAddiction.EatButton, SnackAddiction.EatButtonName, Txt.Get(SnackAddiction.ButtonTextKey), needSnack, color);
                    AttachOne(grid, ref Vampire.MeatButton, Vampire.MeatButtonName, Txt.Get(Vampire.MeatTextKey), needVampire, color);
                    AttachOne(grid, ref Godzilla.EatButton, Godzilla.EatButtonName, Txt.Get(Godzilla.ButtonTextKey), needGodzilla, color);
                    AttachOne(grid, ref FormerGeologist.SipButton, FormerGeologist.SipButtonName, Txt.Get(FormerGeologist.ButtonTextKey), needSip, color);
                    AttachOne(grid, ref ParishPriest.AlmsButton, ParishPriest.AlmsButtonName, Txt.Get(ParishPriest.ButtonTextKey), needAlms, color);
                    AttachOne(grid, ref BloodDonor.DonateButton, BloodDonor.ButtonName, Txt.Get(BloodDonor.ButtonTextKey), needDonor, color);
                    AttachOne(grid, ref BloodDonor.RedeemButton, BloodDonor.RedeemButtonName, Txt.Get(BloodDonor.RedeemTextKey), needDonor, color);
                    AttachOne(grid, ref NewspaperStand.SellButton, NewspaperStand.ButtonName, Txt.Get(NewspaperStand.ButtonTextKey), needPaper, color);
                    AttachOne(grid, ref Jackie.MergeButton, Jackie.ButtonName, Txt.Get(Jackie.ButtonTextKey), needJackie, color);
                    AttachOne(grid, ref HydroButton, HydroButtonName, Txt.Get(HydroTextKey), needHydro, color);

                    // 复用原版 ItemContextHandler.OnEventInit 的那几步（ItemContextHandler.cs:143-154）：
                    // grid.Validate() → window.Attach(grid) → 给窗口下所有 Transform 打 ContextMenuNode 标签
                    // → window.Validate()。标签这一遍原版就是靠它让新建的行能被右键菜单的射线打中。
                    try { grid.Validate(); } catch { }
                    if (rebuilt)
                    {
                        window.Attach(grid);
                        // 原版 ItemContextHandler 自己的私有字段 contextButtons 还指着被顶掉的旧网格，
                        // 任何按 field 找网格的逻辑（别的 mod 就是这么干的）都会操作到已经不在窗口上的元素
                        // → 菜单点不动。这里把字段改指向新网格。
                        try { SetContextButtons(__instance, grid); }
                        catch (Exception e)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 有烟同享：回写 contextButtons 失败 " + e.Message);
                        }
                    }
                    window.Validate();
                    _menuWindow = window;
                    try
                    {
                        var transforms = window.handler.GetComponentsInChildren<Transform>(true);
                        foreach (var tr in transforms)
                        {
                            if (tr != null && tr.gameObject != __instance.gameObject)
                                tr.gameObject.tag = "ContextMenuNode";
                        }
                        // 原版在 OnEventPress 里会调 EqualizeButtonWidths 让所有行等宽，这里先做一次，
                        // 避免新行宽度和原版行不一致（看起来像另一种控件）。
                        try
                        {
                            if (_equalizeMethod == null)
                                _equalizeMethod = AccessTools.Method(typeof(ItemContextHandler), "EqualizeButtonWidths");
                            _equalizeMethod?.Invoke(__instance, null);
                        }
                        catch { }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：打标签/等宽失败 " + e.Message); }
                    _menuOwner = __instance;

                    window.Validate();

                    if (_shareButton != null) _shareButton.handler.gameObject.SetActive(false);
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：右键菜单已加入「" + Txt.Get("dsp_share_cigarette_menu") + "」"
                              + "（扩展行 " + extraRows + " 行）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：接入右键菜单失败 " + e);
            }
        }

        /// <summary>右键打开菜单后，按物品决定这一行显不显示。</summary>
        [HarmonyPatch(typeof(ItemContextHandler), "OnEventPress")]
        internal static class ContextMenuPressPatch
        {
            /// <summary>
            /// 别的 mod 在我们之后重建过右键菜单网格 → 我们的行会被顶掉。
            /// 每次打开菜单时检查一次：行还在就什么都不做；丢了就按 EnsureRows 补挂。
            /// （只在「真丢了」时动手，绝不无条件重建 —— 0.9.457 那种每次重建的写法
            ///   把菜单弄成只剩「打开」一行，已回滚。）
            /// </summary>
            private static void Prefix(ItemContextHandler __instance)
            {
                try
                {
                    if (__instance == null) return;
                    ResetIfStale(__instance);
                    var window = ModReflect.Get(__instance, "contextWindow") as PixelWindow;
                    if (window == null) return;
                    var grid = FindMenuGrid(window);
                    LogIfWrapped(window, grid);
                    if (grid == null) return;
                    if (_menuOwner == __instance && !OwnRowsMissing(grid)) return;
                    if (!TryBeginRepair("右键打开时发现扩展行丢失（多半是别的 mod 重建了菜单），补挂到空位")) return;
                    ReattachMissing(__instance, grid, out var finalGrid);
                    ApplyAllRows(__instance);   // 补挂完立刻刷可见性（否则当次要右键第二次才看到）
                    // ⚠ 2026-11-27（程序审计 · 低危 B）：这里以前判的是**旧 grid 引用**，而 ReattachMissing 里
                    //   EnsureFreeCells 可能已经 GrowGrid 换成新网格（旧的全被搬空）⇒ 必判「缺行」→ 误封。
                    //   现在判 ReattachMissing 返回的**最终网格**。
                    if (finalGrid != null && OwnRowsMissing(finalGrid)) _repairFailed = true;
                }
                catch { }
            }
            /// <summary>
            /// 该显示就写原文案并显示；**不该显示就整行藏起来**（owner 明确要求：
            /// "不被使用的右键选项藏好了别显示啊"）。之前的暗灰「—」占位被当成"坏掉的按钮"，
            /// 玩家反复反馈"下面多两个 -"。
            /// </summary>
            /// <summary>
            /// 显示但**灰掉不可用**（文案不变、颜色变暗、点击由各自的 Can 判定拦掉）。
            /// owner 口径：献血行献过之后不要改文案，变成灰色不可用就行。
            /// </summary>
            private static bool ApplyRow(RichTextElement element, bool show, string text, bool enabled)
            {
                if (!Alive(element)) return false;
                try
                {
                    if (show)
                    {
                        var go = element.handler.gameObject;
                        if (!go.activeSelf) go.SetActive(true);
                        element.SetText(text, 10000,
                            enabled ? RenderHandler.ColorPalette.LightGray : RenderHandler.ColorPalette.DarkGray);
                        return true;
                    }
                }
                catch { }
                return ApplyRow(element, show, text);
            }

            private static bool ApplyRow(RichTextElement element, bool show, string text)
            {
                if (!Alive(element)) return false;
                try
                {
                    var go = element.handler.gameObject;
                    if (show)
                    {
                        if (!go.activeSelf) go.SetActive(true);
                        element.SetText(text, 10000, RenderHandler.ColorPalette.LightGray);
                    }
                    else
                    {
                        // ⚠ 补丁 B（owner 2026-11-15 定位）：隐藏一行时**绝不能**再 `SetText("")`。
                        // `RichTextElement.WidthPixelsClamp` 对空文本走 `num = widthPixels` 再加
                        // `leftPadding(2)+rightPadding(3)`，每隐藏一次这条行就 +5px；菜单开得越多越宽。
                        // 宽度统一交给 ContextMenuWidthFix（只用可见行算 max），这里只负责藏。
                        if (go.activeSelf) go.SetActive(false);
                    }
                }
                catch { }
                return true;
            }
            private static void Postfix(ItemContextHandler __instance)
            {
                try { ApplyAllRows(__instance); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：刷新菜单项失败 " + e.Message); }
            }

            /// <summary>
            /// 按当前物品把这批扩展行的显示/隐藏刷一遍。
            /// 玩家 Dovahkiin（2026-11-16）：「右键菜单被其他模组重建后，零食成瘾的『吃掉』按钮被默认隐藏，
            /// 需要右键第二次才显示。可以补挂后立即按当前物品重跑 CanEat 然后刷新布局」——照办：
            /// 现在**两处补挂之后都立刻调用这里**（`AttachOne` 建行时默认是隐藏的，
            /// 以前只有 Postfix 那一遍会把它显示出来，所以补挂完当次看不到）。
            /// </summary>
            /// <summary>
            /// 节流入口（Prefix 与 Late Postfix 共用）：2 秒一次、失败即封（`_repairFailed`）、累计超 20 次停。
            /// 返回 true 表示这次可以修复（并已打日志）。
            /// </summary>
            internal static bool TryBeginRepair(string why)
            {
                if (StoreNotOpen()) return false;
                // ⚠ 2026-11-27（#25）：`_repairFailed` 以前一旦置 true 就只能靠「handler 换实例」解封，
                //   万一那次失败是暂时的（别的 mod 正在重建菜单），玩家就永久没有扩展行。
                //   这里加「限次 + 限时」自愈：失败后至少隔 60 秒、且最多再试 3 次 ——
                //   既不会像 0.9.722 那样死循环，也不会永久封死。
                if (_repairFailed)
                {
                    if (_repairRetries >= 3) return false;
                    if (Time.realtimeSinceStartup - _lastRepairAt < 60f) return false;
                    _repairRetries++;
                    _repairFailed = false;
                    _repairCount = 0;
                    DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：菜单修复解封后重试第 " + _repairRetries + " 次（最多 3 次）");
                }
                if (Time.realtimeSinceStartup - _lastRepairAt < 2f) return false;
                _lastRepairAt = Time.realtimeSinceStartup;
                _repairCount++;
                if (_repairCount > 20)
                {
                    _repairFailed = true;
                    DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：菜单修复太频繁，停止重试（防止死循环）");
                    return false;
                }
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：" + why);
                return true;
            }

            /// <summary>修复后仍旧缺行 → 直接封掉，避免下一帧再来一次（死循环第二道闸）。</summary>
            internal static void FailRepair() { _repairFailed = true; }

            internal static void ApplyAllRows(ItemContextHandler __instance)
            {
                if (__instance == null) return;
                if (_menuOwner == null) return;
                try
                {
                    var item = CurrentItem(__instance);

                    // 用不着的那几行直接隐藏（不再显示「—」占位）。
                    // 网格行数仍然按「本存档拥有的特质」一次性建好（绝不运行期重建，见 §23），
                    // 隐藏只是 SetActive(false)，点击命中不受影响。
                    bool changed = false;
                    if (Alive(_shareButton)) changed |= ApplyRow(_shareButton, IsCigarette(item), Txt.Get("dsp_share_cigarette_menu"));
                    if (Alive(FormerGeologist.SipButton))
                        changed |= ApplyRow(FormerGeologist.SipButton, FormerGeologist.CanSip(item), Txt.Get(FormerGeologist.ButtonTextKey));
                    if (Alive(ParishPriest.AlmsButton))
                        changed |= ApplyRow(ParishPriest.AlmsButton, ParishPriest.AlmsRowVisible(item), Txt.Get(ParishPriest.ButtonTextKey), ParishPriest.CanAlms(item));
                    if (Alive(Godzilla.EatButton))
                        changed |= ApplyRow(Godzilla.EatButton, Godzilla.CanEat(item), Txt.Get(Godzilla.ButtonTextKey));
                    if (Alive(SnackAddiction.EatButton))
                        changed |= ApplyRow(SnackAddiction.EatButton, SnackAddiction.CanEat(item), Txt.Get(SnackAddiction.ButtonTextKey));
                    if (Alive(Vampire.MeatButton))
                        changed |= ApplyRow(Vampire.MeatButton, Vampire.CanEatMeat(item), Txt.Get(Vampire.MeatTextKey));
                    if (Alive(BloodDonor.DonateButton))
                        changed |= ApplyRow(BloodDonor.DonateButton, BloodDonor.DonateRowVisible(item),
                                            BloodDonor.DonateRowText(item), BloodDonor.CanDonate(item));
                    if (Alive(BloodDonor.RedeemButton))
                        changed |= ApplyRow(BloodDonor.RedeemButton, BloodDonor.RedeemRowVisible(item),
                                            BloodDonor.RedeemRowText(item), BloodDonor.RedeemRowEnabled(item));   // 4 参是 enabled(只影响颜色)；兑换只与「是血袋+特质生效」有关，与今天是否已献血无关
                    if (Alive(NewspaperStand.SellButton))
                        changed |= ApplyRow(NewspaperStand.SellButton, NewspaperStand.SellRowVisible(item), NewspaperStand.SellRowText(item));
                    if (Alive(Jackie.MergeButton))
                    {
                        // ⚠ 2026-11-28（#26 第三次报告「成龙拼合还是用不了」）：
                        //   以前用 3 参 `ApplyRow(..., CanMerge(item), ...)` —— 那是 `show`，
                        //   只要 `CanMerge` 任一环节不满足（不是垃圾 / 是容器或机器 / 同层垃圾不足 2 件），
                        //   这行就 **SetActive(false) 整行消失**，玩家体感就是「没有拼合行」。
                        //   改成 4 参：**是垃圾就显示**（可拼合=亮色，不可拼合=置灰），点下去会给「垃圾不够」提示，
                        //   再也不会「什么都不出现、也不知道为什么」。
                        bool junk = Jackie.IsJunk(item);
                        changed |= ApplyRow(Jackie.MergeButton, junk, Txt.Get(Jackie.ButtonTextKey),
                                            Jackie.CanMerge(item));
                    }
                    if (Alive(HydroButton))
                        changed |= ApplyRow(HydroButton, NeedHydroRow(item), Txt.Get(HydroTextKey));
                    // ⚠ 2026-12-14 深审 P0：「倾倒」行在 AttachOne 建好后**永远隐藏** ——
                    //   AttachOne 建完每行都 SetActive(false)，其余十行都在这里按物品刷显隐，
                    //   唯独 dump 行没有任何分支给它 SetActive(true) ⇒ 玩家报的
                    //   「垃圾管道还是没有提供倾倒右键」根因就在这（0.9.888 修的是自动搬运，这条漏网）。
                    //   显示条件 = 当前右键点的就是垃圾桶（need 的另一半判据，见 AttachOne 处）。
                    if (Alive(TrashChute.DumpButton))
                        changed |= ApplyRow(TrashChute.DumpButton, TrashChute.IsTrashcanItem(item), Txt.Get("dsp_trash_dump_menu"));

                    if (changed && !ReferenceEquals(_menuWindow, null))
                    {
                        try { _menuWindow.Validate(); }
                        catch { _menuWindow = null; }
                    }

                    // 一次性诊断（同一件物品只打一次）：下次玩家再说"选项是个 -"时，
                    // 日志里就能看到到底是哪个判定没过
                    try
                    {
                        string id = item != null ? item.identifier : "null";
                        if (_lastDiagItem != id)
                        {
                            _lastDiagItem = id;
                            DiagSwitch.Log(Plugin.LogTag + " 右键菜单诊断：item=" + id
                                      + " 香烟=" + IsCigarette(item)
                                      + " 拥有=" + (item != null && GeneralHelper.IsItemOwned(item))
                                      + " 零食=" + SnackAddiction.CanEat(item)
                                      + " 核废料=" + Godzilla.CanEat(item)
                                      + " 尝一口=" + FormerGeologist.CanSip(item)
                                      + " 血袋=" + BloodDonor.CanDonate(item));
                        }
                    }
                    catch { }

                    // 不再重建网格（会破坏点击命中）
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 有烟同享：刷新菜单项失败 " + e.Message);
                }
            }

        }

        /// <summary>
        /// 残洞兜底（2026-11-13 审查 B8）：别的 mod 若在 OnEventPress 的**后置**（晚于我们的 Prefix）重建网格，
        /// 我们这一帧刚补挂的行又会被顶掉。单独开一个补丁类、挂 Priority.Low 的 Postfix 最后再复查一次 ——
        /// 只在「真丢了」时 `ReattachMissing`（attach-only，绝不无条件重建，铁律见 §23/§55）。
        /// </summary>
        [HarmonyPatch(typeof(ItemContextHandler), "OnEventPress")]
        internal static class ContextMenuPressLatePatch
        {
            [HarmonyPriority(Priority.Low)]
            private static void Postfix(ItemContextHandler __instance)
            {
                try
                {
                    if (__instance == null || _menuOwner != __instance) return;
                    if (StoreNotOpen()) return;                           // 过夜/关店拆建期绝不修复
                    var window = ModReflect.Get(__instance, "contextWindow") as PixelWindow;
                    if (window == null) return;
                    var grid = FindMenuGrid(window);
                    if (grid == null) return;
                    // ⚠ 2026-11-27 死循环修复：以前这里**没有节流**，过夜/关店时 OnEventPress 反复触发 →
                    //   每帧 OwnRowsMissing 为真就 ReattachMissing→EnsureFreeCells→GrowGrid→window.Attach+Validate，
                    //   每次新建 GridPixelElement/List 并重入窗口重建，单帧永不结束（玩家报的过夜/关店卡死）。
                    //   现在与 Prefix 共用同一套节流（2s / 失败即封 / 超 20 次停）。
                    if (OwnRowsMissing(grid) && ContextMenuPressPatch.TryBeginRepair("右键后置发现扩展行又被顶掉，补挂到空位"))
                    {
                        ReattachMissing(__instance, grid, out var finalGrid);
                        ContextMenuPressPatch.ApplyAllRows(__instance);   // 同上：补挂完立刻刷一遍可见性
                        if (finalGrid != null && OwnRowsMissing(finalGrid)) ContextMenuPressPatch.FailRepair();
                    }
                    // 补丁 A：原版 EqualizeButtonWidths 只拉平原版那几个按钮，扩展行不管；
                    // 这里在一切都挂好之后，只用「可见行」重新等宽一次（隐藏行不参与、不膨胀）。
                    ContextMenuWidthFix.EqualizeOwnRows(grid);
                    DumpMenuGrid(grid, CurrentItem(__instance));
                }
                catch { }
            }
        }


        // ---- 用 Harmony 委托读写原版私有成员（具体类型，扫描器可解析）----
        private static AccessTools.FieldRef<ItemContextHandler, GameItem> _currentItem;
        private static AccessTools.FieldRef<ItemContextHandler, GridPixelElement> _contextButtons;

        internal static GameItem CurrentItem(ItemContextHandler handler)
        {
            if (handler == null) return null;
            // ⚠ 2026-12-16：`FieldRefAccess` 取不到字段会抛/回 null，而这里原来赋值后直接调用 ——
            //   字段改名后就是每帧 NullReferenceException。现在取不到就 Warn + 返回 null（调用方本就有兜底）。
            if (_currentItem == null)
            {
                try { _currentItem = AccessTools.FieldRefAccess<ItemContextHandler, GameItem>("currentItem"); }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 共享香烟：取 ItemContextHandler.currentItem 失败（跳过）：" + e.Message);
                    return null;
                }
                if (_currentItem == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 共享香烟：ItemContextHandler 没有 currentItem 字段（游戏版本变了，跳过）");
                    return null;
                }
            }
            return _currentItem(handler);

        }

        /// <summary>用**缓存的菜单 handler**（`_menuOwner`）取当前右键的物品，供没有 handler 的调用点用。</summary>
        private static GameItem CachedCurrentItem()
        {
            try { return CurrentItem(_menuOwner); } catch { return null; }
        }

        /// <summary>
        /// 网格里**实际**存在的所有行（按格子顺序扫 `GetElement`）。
        ///
        /// ⚠ 绝对不要用 `GraphUtils.FindAllChildrenType&lt;RichTextElement&gt;(grid)` 数菜单行：
        /// 那个函数走 `GraphNodeStorage.children`，而 `GridPixelElement.children`（GridPixelElement.cs:45-56）
        /// **只收 `is GraphNodeStorage` 的元素**；`RichTextElement : PixelElement` 不是 GraphNodeStorage
        /// → 永远返回 0 个。owner 2026-11-16 的日志实证：`网格=1x21 行数=0`。
        /// 这就是「别的 mod 的菜单行从来没被保住」（`foreign` 恒空，重建时把它们扔了）的根因；
        /// 0.9.529 里我按名字找行也全落在这上面，才把哥斯拉那行弄丢。
        /// </summary>
        private static List<RichTextElement> AllRows(GridPixelElement grid)
        {
            var list = new List<RichTextElement>();
            if (grid == null) return list;
            try
            {
                for (int y = 0; y < grid.gridHeight; y++)
                    for (int x = 0; x < grid.gridWidth; x++)
                    {
                        var e = grid.GetElement(x, y) as RichTextElement;
                        if (e != null) list.Add(e);
                    }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// 找「右键菜单真正的那个网格」。
        /// 玩家 Z233333（2026-11-16）：装了《机核协议：伪人飞升》（工坊 3831045337）后右键疯狂复制。
        /// 反编译那个 mod 的 `AugMechanicalAscension/Integration/Menu.EnsureMenu`（Menu.cs:199-239）已确认：
        /// 它会把**原版网格整个端走** —— `pixelWindow.Detach(childElement)` → 塞进它自己的
        /// `new GridPixelElement(1, 5)` 的 (0,0) → 再把它那个网格 `pixelWindow.Attach(gridPixelElement)`。
        /// 于是 `window.childElement` 变成**它们的壳**，我们的行被埋在里面一层；
        /// 我们按 `window.childElement` 判「行丢了」就永远判丢 → 每次右键都补挂一次 → 菜单越点越多。
        /// 这里改成「谁真的装着我们/原版的行就用谁」，外层没有就往里挖（最多 3 层）。
        /// </summary>
        internal static GridPixelElement FindMenuGrid(PixelWindow window)
        {
            var outer = window != null ? window.childElement as GridPixelElement : null;
            if (outer == null) return null;

            if (HasOurRowIn(outer)) return outer;

            var nested = FindNestedGrid(outer, HasOurRowIn, 3);
            if (nested != null) return nested;

            if (HasVanillaRowIn(outer)) return outer;

            nested = FindNestedGrid(outer, HasVanillaRowIn, 3);
            if (nested != null) return nested;

            return outer;
        }

        private static GridPixelElement FindNestedGrid(GridPixelElement grid, Func<GridPixelElement, bool> match, int depth)
        {
            if (grid == null || depth <= 0) return null;
            try
            {
                for (int y = 0; y < grid.gridHeight; y++)
                    for (int x = 0; x < grid.gridWidth; x++)
                    {
                        var inner = grid.GetElement(x, y) as GridPixelElement;
                        if (inner == null || ReferenceEquals(inner, grid)) continue;
                        if (match(inner)) return inner;
                        var deeper = FindNestedGrid(inner, match, depth - 1);
                        if (deeper != null) return deeper;
                    }
            }
            catch { }
            return null;
        }

        /// <summary>这个网格里有没有我们自己的行。</summary>
        private static bool HasOurRowIn(GridPixelElement grid)
        {
            foreach (var e in AllRows(grid)) if (IsOurRow(e)) return true;
            return false;
        }

        /// <summary>
        /// 原版右键菜单那 8 行的 GameObject 名字。
        /// ⚠ 判「这是不是菜单」必须只认这 8 个（或我们自己的行）：
        /// 别的 mod 也会挂 `nodeButtonXxx`（机核协议 = `nodeButtonAugRecovery`、Smart Inventory Arrange 也有自己的行），
        /// 按前缀判就会把它们的**外壳**当成菜单 —— 那就是「有哥斯拉时别的 mod 右键全部失效」的根因
        /// （我们把外壳里的行拆出来搬进新网格，对方的行列绑定就对不上了）。
        /// </summary>
        private static readonly HashSet<string> vanillaRowNames = new HashSet<string>
        {
            "nodeButtonOpen", "nodeButtonUse", "nodeButtonEquip", "nodeButtonActivate",
            "nodeButtonConfigure", "nodeButtonToggle", "nodeButtonUnload", "nodeButtonPin",
        };

        /// <summary>这个网格里有没有原版那 8 行。</summary>
        private static bool HasVanillaRowIn(GridPixelElement grid)
        {
            foreach (var e in AllRows(grid))
            {
                try
                {
                    var n = e.handler != null && e.handler.gameObject != null ? e.handler.gameObject.name : null;
                    if (!string.IsNullOrEmpty(n) && vanillaRowNames.Contains(n)) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>菜单被别人套了一层外壳时的诊断日志（同一 owner + 尺寸只打一次）。</summary>
        private static string _lastWrapLog;

        internal static void LogIfWrapped(PixelWindow window, GridPixelElement used)
        {
            try
            {
                var outer = window != null ? window.childElement as GridPixelElement : null;
                if (outer == null || used == null || ReferenceEquals(outer, used)) return;
                string tag = outer.gridWidth + "x" + outer.gridHeight + ">" + used.gridWidth + "x" + used.gridHeight;
                if (_lastWrapLog == tag) return;
                _lastWrapLog = tag;
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：右键菜单被别的 mod 套了一层外壳（外壳 " + outer.gridWidth + "x"
                          + outer.gridHeight + " → 真菜单 " + used.gridWidth + "x" + used.gridHeight + "），已按真菜单操作");
            }
            catch { }
        }

        /// <summary>这个元素现在是不是还挂在网格的某个格子里。</summary>
        private static bool InGrid(GridPixelElement grid, RichTextElement e)
        {
            if (grid == null || e == null) return false;
            try
            {
                for (int gy = 0; gy < grid.gridHeight; gy++)
                    for (int gx = 0; gx < grid.gridWidth; gx++)
                        if (ReferenceEquals(grid.GetElement(gx, gy), e)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 这个网格像不像「真的右键菜单」：至少有一行，且至少有一行是 `nodeButton*` 或我们自己的行。
        /// 玩家「嗳」2026-11-16 的日志（`GameLog_2026-11-16_11-04-54.txt`）里反复出现
        /// `菜单清单 … 网格=1x2 行数=0 缺行=True` + `菜单没空位，已扩容到 18 行` × 几十次：
        /// 别的 mod（日志里有 `[Smart Inventory Arrange]: Smart menu injected …`）把窗口的子元素换成了
        /// 它自己那张 1×2 的空壳，我们却把它当成菜单**反复扩容 + 补挂** —— 这就是「右键疯狂复制」的真身。
        /// 所以：**认不出来就什么都不做**，等下一次真菜单出现。
        /// </summary>
        private static bool IsRealMenu(GridPixelElement grid)
        {
            if (grid == null) return false;
            if (AllRows(grid).Count == 0) return false;
            if (HasOurRowIn(grid)) return true;
            return HasVanillaRowIn(grid);
        }

        /// <summary>「这不是菜单」只打一次日志，别把玩家的日志刷爆。</summary>
        private static string _lastNotMenuLog;

        private static void WarnNotMenu(GridPixelElement grid)
        {
            try
            {
                string tag = (grid == null ? "null" : grid.gridWidth + "x" + grid.gridHeight
                              + " 行数=" + AllRows(grid).Count);
                if (_lastNotMenuLog == tag) return;
                _lastNotMenuLog = tag;
                DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：窗口里那张网格不像右键菜单（" + tag
                                 + "），先不动它（别的 mod 可能刚把菜单换成它自己的壳）");
            }
            catch { }
        }

        /// <summary>挂一行扩展按钮（幂等：已挂就不动；只建只挂，不删别人的行）。</summary>
        private static void AttachOne(GridPixelElement grid, ref RichTextElement btn,
                                      string name, string text, bool need, RenderHandler.ColorPalette color)
        {
            if (!need)
            {
                // owner 2026-12-11：**有选了才有选项，没选没有** ——
                // 以前这里只把引用置 null，已经挂进网格的那一行会**留着旧文案继续显示**
                // （玩家看到的「多出来一条 -／一条点不动的旧行」就是它）。现在先把它藏起来再置空。
                // ⚠ 2026-12-14 深审 P1：藏完**还要从网格里摘下来**，否则它会一直占着一格，
                //   下次 need=true 又 new 一份新的 ⇒ 同名隐藏行在网格里逐次累积、吃掉空位，
                //   网格被迫反复 GrowGrid（玩家报的「右键菜单越来越大」根因之一）。
                if (Alive(btn))
                {
                    try { btn.handler.gameObject.SetActive(false); } catch { }
                    try { if (grid != null && InGrid(grid, btn)) grid.Detach(btn); } catch { }
                }
                btn = null;
                return;
            }
            // 没有可用的菜单网格（别人的空壳/已被换掉）→ 什么都不建，等下一次真菜单
            if (grid == null)
            {
                DiagOnce("grid-null|" + name, "有烟同享诊断：拿不到菜单网格，「" + name + "」这行无法挂上（等下次菜单重建）");
                return;
            }
            // 缓存的行可能指着上一套（已被销毁的）UI —— 存读档后必踩，见 Alive() 注释。
            if (!Alive(btn)) btn = null;
            if (btn == null)
            {
                btn = new RichTextElement();
                btn.handler.gameObject.name = name;
                btn.handler.gameObject.tag = "ContextMenuNode";
                btn.SetText(text, 10000, color);
            }
            if (!InGrid(grid, btn))
            {
                if (grid.Attach(btn))
                {
                    // #28 定性用：每次修复（已被 2 秒 + 20 次节流兜住）记一行，玩家日志里能看出
                    // 「哪一行、什么时候、被重新挂上了」；出问题时可与 `右键菜单界面重建过` 对照。
                }
                else
                {
                    // ⚠ 2026-12-14：这条必须是**真警告**。以前走 DiagSwitch.Warn（默认静默），
                    //   于是「倾倒行挂不上」这种玩家能直接看见的缺失，日志里一行都没有，
                    //   只能靠玩家反复报「还是没有倾倒右键」。每个行名只报一次，不会刷屏。
                    if (_noCellWarned.Add(name))
                    {
                        Debug.LogWarning(Plugin.LogTag + " 有烟同享：菜单没有空位，「" + name
                                         + "」这行挂不上（当前 " + grid.gridWidth + "×" + grid.gridHeight
                                         + "，等下次菜单重建；该行已排在本菜单最后，最容易被挤掉）");
                    }
                }
            }
            btn.handler.gameObject.SetActive(false);
        }

        /// <summary>
        /// 右键菜单**行数硬上限**。玩家 Theshy 2026-11-15：「选了哥斯拉和血袋这种更改右键选项的天赋，
        /// 右键菜单越来越大的 bug 还有，不选这些天赋就没问题」——说明是我们自己反复重建/扩容在长个儿。
        /// 原版 8 行 + 我们最多 6 行 + 给别的 mod 预留 10 行 = 24，取 32 作硬顶：
        /// 到了上限就**只补挂、不再长高**，先把「越点越大」这个症状钉死。
        /// </summary>
        internal const int MaxMenuRows = 32;

        /// <summary>
        /// **我们自己最多会占几行右键菜单**（本文件里 `AttachOne(...)` 的条数）：
        ///   有烟同享 1、零食成瘾 1、吸血鬼 1、哥斯拉 1、前地质学家 1、献血者 2（献血 + 兑换）、
        ///   报亭 1、成龙 1、水培 1、垃圾管道「倾倒」1 ⇒ **共 11 行**。
        ///
        /// ⚠ 2026-12-14 玩家「垃圾管道还是没有提供倾倒右键」的根因就是这个数字：
        ///   补挂路径 `ReattachMissing()` 调 `EnsureFreeCells(handler, grid, 10)` 时**硬编码了 10**，
        ///   而实际最多需要 11 个空位 —— 少的那一个正好轮到**最后挂上来的「倾倒」行**
        ///   （`needDump` 排在 `AttachOne` 系列的最后一条）⇒ `grid.Attach()` 返回 false，
        ///   倾倒行就是这么没的。旧写法只打 `DiagSwitch.Warn`（默认关闭）⇒ 玩家侧完全静默。
        /// 现在用这个常量算空位，并额外留 3 个余量给别的 mod 抢位。
        /// </summary>
        internal const int OwnRowMax = 12;

        /// <summary>挂不上时每个行名只报一次（用真警告，不走 DiagSwitch，否则玩家永远看不到）。</summary>
        private static readonly System.Collections.Generic.HashSet<string> _noCellWarned =
            new System.Collections.Generic.HashSet<string>();

        /// <summary>「倾倒行为什么没出现」的一次性警告集合（同样走真警告）。</summary>
        private static readonly System.Collections.Generic.HashSet<string> _dumpTargetWarned =
            new System.Collections.Generic.HashSet<string>();


        /// <summary>过夜/关店的过渡态：这时 UI 正在拆建，任何「补挂 + 重建窗口」都不该跑（死循环根因）。</summary>
        private static bool StoreNotOpen()
        {
            try
            {
                var store = PlayerStore.Instance;
                return store != null && store.storeState != PlayerStore.StoreState.OPEN;
            }
            catch { return false; }
        }

        /// <summary>保证网格至少有 <paramref name="minFree"/> 个空单元格；不够就把所有行原样搬进更大的网格。</summary>
        private static GridPixelElement EnsureFreeCells(ItemContextHandler handler, GridPixelElement grid, int minFree)
        {
            try
            {
                if (!IsRealMenu(grid)) { WarnNotMenu(grid); return null; }   // ← 见 IsRealMenu 注释
                int free = 0;
                for (int y = 0; y < grid.gridHeight; y++)
                    for (int x = 0; x < grid.gridWidth; x++)
                        if (grid.GetElement(x, y) == null) free++;
                if (free >= minFree) return grid;
                return GrowGrid(handler, grid, minFree - free + 6);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：清点菜单空位失败 " + e.Message);
                return grid;
            }
        }

        /// <summary>
        /// 把当前网格**所有行**（含原版和别的 mod 的行）按序搬进更大的网格，并替换到窗口上。
        /// 关键：`PixelWindow.Attach()` 会自动 Detach 旧 childElement（PixelWindow.cs:739-748），
        /// 所以只调一次 `window.Attach(bigger)` 即可，不会堆两个网格（0.9.457「菜单只剩打开」就是因为漏搬/堆叠）。
        /// </summary>
        private static GridPixelElement GrowGrid(ItemContextHandler handler, GridPixelElement grid, int extra)
        {
            try
            {
                if (grid == null) return grid;
                if (!IsRealMenu(grid)) { WarnNotMenu(grid); return grid; }   // 空壳/别人的壳：不扩
                if (grid.gridHeight >= MaxMenuRows)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：菜单已到 " + grid.gridHeight
                                     + " 行（上限 " + MaxMenuRows + "），不再扩容、只补挂");
                    return grid;
                }
                var window = ModReflect.Get(handler, "contextWindow") as PixelWindow;
                if (window != null && !ReferenceEquals(window.childElement, grid))
                {
                    // ⚠ 我们操作的是**嵌套**在别人外壳里的原版网格：这时 window.childElement 是外壳，
                    //   一 Attach 就会把外壳换掉 → 对方 mod 的行全失效（玩家「伊尔果」2026-11-16 报的正是这个）。
                    //   所以嵌套情况下**绝不扩容**，只能在原网格里找空位补挂。
                    // ⚠ 2026-11-27（程序审计 · 中危 latent bug）：这个守卫**必须在搬行之前**——
                    //   以前它放在下面（搬完才判），return 回去的 grid 已经被搬空（行全在 bigger 上、bigger 又没挂上）
                    //   → 菜单清空 + 行孤儿。
                    DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：菜单被别的 mod 套着外壳，不做扩容（只在原有格子里补挂）");
                    return grid;
                }

                var elems = new List<PixelElement>();
                for (int y = 0; y < grid.gridHeight; y++)
                    for (int x = 0; x < grid.gridWidth; x++)
                    {
                        var e = grid.GetElement(x, y);
                        if (e != null) elems.Add(e);
                    }
                int target = Math.Min(elems.Count + extra, MaxMenuRows);
                var bigger = new GridPixelElement(1, target);
                foreach (var e in elems)
                {
                    grid.Detach(e);
                    bigger.Attach(e);
                }
                if (window != null)
                {
                    window.Attach(bigger);   // 内部会 Detach 旧网格
                    try { SetContextButtons(handler, bigger); } catch { }
                    bigger.Validate();
                    window.Validate();
                }
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：菜单没空位，已扩容到 " + bigger.gridHeight + " 行");
                return bigger;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：扩容菜单失败 " + e.Message);
                return grid;
            }
        }

        /// <summary>只把缺的行补挂进现成网格的空位（补挂前先 EnsureFreeCells 保证有位置；本方法本身绝不重建）。</summary>
        private static void ReattachMissing(ItemContextHandler __instance, GridPixelElement grid, out GridPixelElement finalGrid)
        {
            finalGrid = grid;
            try
            {
                // 玩家「Freeze」2026-11-14：别的 mod 晚于我们重建了网格，把空位全占满 →
                // 我们的行补挂不上（「菜单没有空位」）。这里先保证有足够空位，不够就扩容。
                // ⚠ 2026-11-16：EnsureFreeCells 现在会返回 null —— 表示「这张网格根本不像菜单」
                //   （别人的空壳），这时**什么都不做**，等下一次真菜单出现，别再往里塞行。
                grid = EnsureFreeCells(__instance, grid, OwnRowMax + 3);
                finalGrid = grid;                 // EnsureFreeCells 可能**换成新网格**（扩容），调用方必须拿这个
                if (grid == null) return;
                var color = RenderHandler.ColorPalette.LightGray;
                bool share = StartingOptions.Has(StartingOptions.PerkShareCigarette);
                bool snack = StartingOptions.Has(StartingOptions.PerkSnackAddiction);
                bool vampire = StartingOptions.Has(StartingOptions.PerkVampire);
                bool godzilla = StartingOptions.Has(StartingOptions.PerkGodzilla);
                bool sip = StartingOptions.Has(StartingOptions.PerkFormerGeologist);
                bool alms = StartingOptions.Has(StartingOptions.PerkParishPriest);
                bool donor = false;   // 献血/兑换已移到配给站窗口（owner 2026-11-22）
                bool paper = StartingOptions.Has(StartingOptions.PerkNewspaperStand);
                AttachOne(grid, ref TrashChute.DumpButton, TrashChute.DumpButtonName, Txt.Get("dsp_trash_dump_menu"), TrashChute.Active && TrashChute.IsTrashcanItem(CurrentItem(__instance)), color);
                AttachOne(grid, ref _shareButton, ButtonName, Txt.Get("dsp_share_cigarette_menu"), share, color);
                AttachOne(grid, ref SnackAddiction.EatButton, SnackAddiction.EatButtonName, Txt.Get(SnackAddiction.ButtonTextKey), snack, color);
                AttachOne(grid, ref Vampire.MeatButton, Vampire.MeatButtonName, Txt.Get(Vampire.MeatTextKey), vampire, color);
                AttachOne(grid, ref Godzilla.EatButton, Godzilla.EatButtonName, Txt.Get(Godzilla.ButtonTextKey), godzilla, color);
                AttachOne(grid, ref FormerGeologist.SipButton, FormerGeologist.SipButtonName, Txt.Get(FormerGeologist.ButtonTextKey), sip, color);
                AttachOne(grid, ref ParishPriest.AlmsButton, ParishPriest.AlmsButtonName, Txt.Get(ParishPriest.ButtonTextKey), alms, color);
                AttachOne(grid, ref BloodDonor.DonateButton, BloodDonor.ButtonName, Txt.Get(BloodDonor.ButtonTextKey), donor, color);
                // ⚠ 2026-11-26 owner 实测「血袋右键没有兑换」的真因：这条补挂路径只建了 DonateButton，
                //   而 `ApplyAllRows`（:545）只在 `Alive(BloodDonor.RedeemButton)` 时才去刷那一行 →
                //   兑换行**永远不会出现**。这里补建 Redeem（献血 Donate 仍按 2026-11-22 的决定留空，
                //   已移到配给站窗口；兑换是本轮 owner 要求「任何容器都能右键」的）。
                AttachOne(grid, ref BloodDonor.RedeemButton, BloodDonor.RedeemButtonName,
                          Txt.Get(BloodDonor.RedeemTextKey),
                          StartingOptions.Has(StartingOptions.PerkBloodDonor), color);
                AttachOne(grid, ref NewspaperStand.SellButton, NewspaperStand.ButtonName, Txt.Get(NewspaperStand.ButtonTextKey), paper, color);
                AttachOne(grid, ref Jackie.MergeButton, Jackie.ButtonName, Txt.Get(Jackie.ButtonTextKey),
                          StartingOptions.Has(StartingOptions.PerkJackieChan), color);
                // ⚠ 2026-12-11：补挂路径以前**漏了这两行**，而 `OwnRowsMissing` 会把「缺行」判成真，
                //   于是每次右键都会走补挂、补挂又建不出来 → 反复尝试 + 日志噪音。
                //   水培行是历史遗留（同一坑），倾倒行是本次新增，一起补上。
                AttachOne(grid, ref HydroButton, HydroButtonName, Txt.Get(HydroTextKey), NeedHydroRow(), color);
                try { grid.Validate(); } catch { }
                try
                {
                    if (__instance != null)
                    {
                        var w = ModReflect.Get(__instance, "contextWindow") as PixelWindow;
                        w?.Validate();
                    }
                }
                catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：补挂扩展行失败 " + e.Message);
            }
        }

        /// <summary>
        /// 这一行是不是「我们自己加的扩展行」。
        ///
        /// ⚠ 必须**按 GameObject 名字**判定，不能只比静态引用：菜单窗口被重建（新的
        /// `ItemContextHandler` 实例）之后，我们缓存的那几个 `RichTextElement` 全部作废、
        /// 会重新 new 一批；**上一轮那些旧行还躺在网格里**，如果按引用判就会把它们当成
        /// 「别的 mod 的行」搬进新网格 → 每重建一次多留几行 → 玩家看到「右键菜单越来越大」
        /// （Theshy / Z233333 2026-11-15 反馈，选哥斯拉/血袋这类会加行的特质才犯）。
        /// </summary>
        private static bool IsOurRow(RichTextElement e)
        {
            if (e == null) return false;
            try
            {
                if (ReferenceEquals(e, _shareButton)) return true;
                if (ReferenceEquals(e, SnackAddiction.EatButton)) return true;
                if (ReferenceEquals(e, Vampire.MeatButton)) return true;
                if (ReferenceEquals(e, Godzilla.EatButton)) return true;
                if (ReferenceEquals(e, FormerGeologist.SipButton)) return true;
                if (ReferenceEquals(e, ParishPriest.AlmsButton)) return true;
                if (ReferenceEquals(e, BloodDonor.DonateButton)) return true;
                if (ReferenceEquals(e, BloodDonor.RedeemButton)) return true;   // 2026-11-26 加固
                if (ReferenceEquals(e, NewspaperStand.SellButton)) return true;
                if (ReferenceEquals(e, Jackie.MergeButton)) return true;
                if (ReferenceEquals(e, HydroButton)) return true;

                // 名字兜底：覆盖「上一轮已作废的旧行」
                var go = e.handler != null ? e.handler.gameObject : null;
                if (go == null) return false;
                return ourRowNames.Contains(go.name);
            }
            catch { return false; }
        }

        /// <summary>我们自己那几行的 GameObject 名字（`AttachOne` 建行时写进去的）。</summary>
        private static readonly HashSet<string> ourRowNames = new HashSet<string>
        {
            ButtonName,
            SnackAddiction.EatButtonName,
            Vampire.MeatButtonName,
            Godzilla.EatButtonName,
            FormerGeologist.SipButtonName,
            ParishPriest.AlmsButtonName,
            BloodDonor.ButtonName,
            BloodDonor.RedeemButtonName,   // 2026-11-26 加固：兑换行也是我们自己的行
            NewspaperStand.ButtonName,
            Jackie.ButtonName,
            HydroButtonName,
            TrashChute.DumpButtonName,
        };

        /// <summary>「本存档该有的扩展行」里有没有哪一行不在当前网格上（= 被别的 mod 顶掉了 / 丢了）。</summary>
        private static bool OwnRowsMissing(GridPixelElement grid)
        {
            try
            {
                if (grid == null) return true;
                if (StartingOptions.Has(StartingOptions.PerkShareCigarette) && !InGrid(grid, _shareButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkSnackAddiction) && !InGrid(grid, SnackAddiction.EatButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkVampire) && !InGrid(grid, Vampire.MeatButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkGodzilla) && !InGrid(grid, Godzilla.EatButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkFormerGeologist) && !InGrid(grid, FormerGeologist.SipButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkParishPriest) && !InGrid(grid, ParishPriest.AlmsButton)) return true;
                // 2026-11-27 P0：献血/兑换两行**自 2026-11-22 起就不再建了**（needDonor 写死 false，
                //   已移到配给站窗口）。这里原来还要求它们「必须在」，导致带「献血者」的存档
                //   永远判「缺行」→ 每次右键/每次 OnEventInit 都补挂 + 打日志 → 过夜重建界面叠成窗口风暴。
                //   现在与 needDonor 对齐：不再把这两行算进「缺行」判据。
                if (StartingOptions.Has(StartingOptions.PerkNewspaperStand) && !InGrid(grid, NewspaperStand.SellButton)) return true;
                if (StartingOptions.Has(StartingOptions.PerkJackieChan) && !InGrid(grid, Jackie.MergeButton)) return true;
                if (NeedHydroRow() && !InGrid(grid, HydroButton)) return true;
                // ⚠ 2026-12-14 深审 P1：dump 行的缺行判据必须与 `AttachOne` 的 need 口径一致 ——
                //   补挂处只会在「当前物品是垃圾桶」时才挂这一行，这里如果无条件要求它必须在网格里，
                //   右键任何**非垃圾桶**的东西时都会判「缺行」，而补挂又因为 need=false 不挂
                //   ⇒ 永远缺行 ⇒ `_repairFailed` 被误封 ⇒ 之后真被别的 mod 顶掉也不修。
                //   所以这里同样要求「当前物品是垃圾桶」（当前物品从缓存取，见 _lastDiagItem 一带）。
                if (TrashChute.Active
                    && TrashChute.IsTrashcanItem(CachedCurrentItem())
                    && !InGrid(grid, TrashChute.DumpButton)) return true;
                return false;
            }
            catch { return true; }
        }

        private static void SetContextButtons(ItemContextHandler handler, GridPixelElement grid)
        {
            if (handler == null) return;
            // ⚠ 2026-12-16：同上，FieldRef 取不到字段时不能直接写。
            if (_contextButtons == null)
            {
                try { _contextButtons = AccessTools.FieldRefAccess<ItemContextHandler, GridPixelElement>("contextButtons"); }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 共享香烟：取 ItemContextHandler.contextButtons 失败（跳过）：" + e.Message);
                    return;
                }
                if (_contextButtons == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 共享香烟：ItemContextHandler 没有 contextButtons 字段（游戏版本变了，跳过）");
                    return;
                }
            }
            _contextButtons(handler) = grid;

        }

        /// <summary>
        /// 诊断（临时）：把右键菜单网格里**实际存在**的元素清单打出来，每件物品只打一次。
        /// 为什么需要它：Theshy 报「右键菜单越来越大」，我怀疑是同一行被造了多份，
        /// 但日志里看不到网格里到底有什么；`name` 后面跟 `+`/`-` 表示该元素是否激活，
        /// 末尾带 `*` 表示它就是我们缓存的那一份（引用相等）。
        /// 看到同一个名字出现两次 = 重复行；看到我们的名字但只带 `+` 不带 `*` = 引用丢了。
        /// 查完就删。
        /// </summary>
        private static string _lastDumpItem;

        private static void DumpMenuGrid(GridPixelElement grid, GameItem item)
        {
            try
            {
                if (grid == null) return;
                string id = item != null ? item.identifier : "null";
                if (_lastDumpItem == id) return;
                _lastDumpItem = id;

                var all = AllRows(grid);          // ⚠ 扫格子，不用 FindAllChildrenType（那是空的）
                int n = all.Count;
                var sb = new System.Text.StringBuilder();
                sb.Append("有烟同享：菜单清单 item=").Append(id)
                  .Append(" 网格=").Append(grid.gridWidth).Append("x").Append(grid.gridHeight)
                  .Append(" 行数=").Append(n);
                for (int i = 0; i < n; i++)
                {
                    var e = all[i];
                    string nm = "?";
                    bool act = false;
                    try
                    {
                        if (e != null && e.handler != null)
                        {
                            nm = e.handler.gameObject.name;
                            act = e.handler.gameObject.activeSelf;
                        }
                    }
                    catch { }
                    bool ours = ReferenceEquals(e, _shareButton)
                             || ReferenceEquals(e, SnackAddiction.EatButton)
                             || ReferenceEquals(e, Godzilla.EatButton)
                             || ReferenceEquals(e, FormerGeologist.SipButton)
                             || ReferenceEquals(e, ParishPriest.AlmsButton)
                             || ReferenceEquals(e, BloodDonor.DonateButton)
                             || ReferenceEquals(e, NewspaperStand.SellButton);
                    sb.Append(" [").Append(i).Append("]").Append(nm).Append(act ? "+" : "-").Append(ours ? "*" : "");
                }
                sb.Append(" 缺行=").Append(OwnRowsMissing(grid));
                DiagSwitch.Log(Plugin.LogTag + " " + sb);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：菜单清单失败 " + e.Message);
            }
        }

        /// <summary>关掉右键菜单（原版 OnEventReset）。</summary>
        internal static void ItemContextHandlerReset(ItemContextHandler handler)
        {
            try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(handler, null); } catch { }
        }

        /// <summary>点了「有烟同享」→ 分享给当前顾客，然后关菜单。</summary>
        [HarmonyPatch(typeof(ItemContextHandler), "TriggerButton")]
        internal static class ContextMenuTriggerPatch
        {
            private static bool Prefix(ItemContextHandler __instance, RichTextElement button)
            {
                if (button != null && FormerGeologist.SipButton != null && button == FormerGeologist.SipButton)
                {
                    try
                    {
                        var sipItem = CurrentItem(__instance);
                        FormerGeologist.SipFromMenu(sipItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 前地质学家：菜单尝一口失败 " + e.Message); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && ParishPriest.AlmsButton != null && button == ParishPriest.AlmsButton)
                {
                    try
                    {
                        var almsItem = CurrentItem(__instance);
                        ParishPriest.AlmsFromMenu(almsItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 街区神父：菜单施赈失败 " + e.Message); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && Godzilla.EatButton != null && button == Godzilla.EatButton)
                {
                    try
                    {
                        var wasteItem = CurrentItem(__instance);
                        Godzilla.EatFromMenu(wasteItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 哥斯拉：菜单吃核废料失败 " + e.Message); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && TrashChute.DumpButton != null && button == TrashChute.DumpButton)
                {
                    try
                    {
                        var trashItem = CurrentItem(__instance);
                        TrashChute.DumpFromMenu(trashItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 垃圾管道：菜单🔡倒失败 " + e.Message); }
                    try { ItemContextHandlerReset(__instance); } catch { }
                    return false;
                }
                if (button != null && HydroButton != null && button == HydroButton)
                {
                    // 「水管水培」独立行：直接弹我们自己的水培窗口。
                    // `HydroQuestion.ShowWindow()` 是 internal static、无参，可直接调。
                    try
                    {
                        HydroQuestion.ShowWindow();
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：右键「水管水培」行 → 已弹出水培窗口");
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：菜单行打开失败 " + e.Message); }
                    try { ItemContextHandlerReset(__instance); } catch { }
                    return false;
                }
                if (button != null && Jackie.MergeButton != null && button == Jackie.MergeButton)
                {
                    try
                    {
                        var junkItem = CurrentItem(__instance);
                        Jackie.MergeFromMenu(junkItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：菜单拼合失败 " + e.Message); }
                    try { ItemContextHandlerReset(__instance); } catch { }
                    return false;
                }
                if (button != null && NewspaperStand.SellButton != null && button == NewspaperStand.SellButton)
                {
                    var paperItem = CurrentItem(__instance);
                    try { ItemContextHandlerReset(__instance); } catch { }
                    NewspaperStand.SellFromMenu(paperItem);
                    return false;
                }
                if (button != null && BloodDonor.DonateButton != null && button == BloodDonor.DonateButton)
                {
                    try
                    {
                        var bagItem = CurrentItem(__instance);
                        BloodDonor.DonateFromMenu(bagItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血者：菜单献血失败 " + e.Message); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && BloodDonor.RedeemButton != null && button == BloodDonor.RedeemButton)
                {
                    try
                    {
                        var bagItem = CurrentItem(__instance);
                        BloodDonor.RedeemFromMenu(bagItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血站：菜单兑换失败 " + e.Message); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && Vampire.MeatButton != null && button == Vampire.MeatButton)
                {
                    // 吸血鬼（2026-12-08）：右键「食用生肉」——吃掉一份，记饥渴覆盖。
                    try
                    {
                        var meatItem = CurrentItem(__instance);
                        Vampire.EatMeatFromMenu(meatItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 吸血鬼：菜单吃生肉失败 " + e); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (button != null && SnackAddiction.EatButton != null && button == SnackAddiction.EatButton)
                {
                    GameItem eatItem = null;
                    try
                    {
                        eatItem = CurrentItem(__instance);
                        bool isSnack = SnackAddiction.IsSnackItem(eatItem);
                        // ⚠ 2026-11-29 #78 诊断（无条件打，不走 DiagSwitch）：玩家「未来 喵」报
                        //   「零食成瘾吃不了零食」。这一行把「点了谁、点的是什么物品、是不是零食、
                        //   特质到底选没选、EatButton 是哪个实例」一次性钉住 ——
                        //   之前只有成功路径（EatFromMenu 里那句「吃掉 xxx」）有日志，
                        //   `CanEat` 提前 return 时**一行都没有**，A/B 根本分不开。
                        DiagSwitch.Log(Plugin.LogTag + " 零食成瘾：点了吃掉 —— item="
                                  + (eatItem != null ? eatItem.identifier : "null")
                                  + " 是零食=" + isSnack
                                  + " 特质生效=" + SnackAddiction.Active
                                  + " EatButton=" + (SnackAddiction.EatButton != null ? SnackAddiction.EatButton.GetHashCode().ToString() : "null"));
                        SnackAddiction.EatFromMenu(eatItem);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 零食成瘾：菜单吃零食失败 " + e); }
                    try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); } catch { }
                    return false;
                }
                if (_shareButton == null || button != _shareButton) return true;
                try
                {
                    var item = CurrentItem(__instance);
                    ShareFromMenu(item);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 有烟同享：菜单点击失败 " + e);
                }
                try { AccessTools.Method(typeof(ItemContextHandler), "OnEventReset").Invoke(__instance, null); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：关闭菜单失败 " + e.Message); }
                return false;
            }
        }

        /// <summary>按右键菜单里选中的那包烟分享。</summary>
        internal static void ShareFromMenu(GameItem pack)
        {
            if (!Active) return;
            if (pack == null) return;
            if (!IsCigarette(pack))
            {
                Notify(Txt.Get("dsp_share_cigarette_not_cig"));
                return;
            }
            if (!GeneralHelper.IsItemOwned(pack))
            {
                Notify(Txt.Get("dsp_share_cigarette_not_owned"));
                return;
            }
            if (!CanShare(pack))
            {
                Notify(Txt.Get("dsp_share_cigarette_no_customer"));
                return;
            }

            StoreClient blueprint = null;
            try { blueprint = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：取当前顾客失败 " + e.Message); }

            if (blueprint == null)
            {
                Notify(Txt.Get("dsp_share_cigarette_no_customer"));
                return;
            }

            Give(blueprint, pack);
        }

        private static void Notify(string message)
        {
            try { StoreUIManager.Instance?.Notify(message); }
            catch { }
        }

        // ------------------------------------------------------------ 效果

        private static void Give(StoreClient client, GameItem pack)
        {
            if (!Active || client == null || pack == null) return;

            // 每位到场顾客只给一次（同一人这次别重复抽）
            object key = PlayerStore.Instance?.currentClientInstance ?? (object)client;
            if (IsShared(client) || _usedClients.Contains(key))
            {
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：这位顾客已经抽过（" + (key != null ? key.GetType().Name : "?") + "）");
                Notify(Txt.Get("dsp_share_cigarette_already"));
                return;
            }

            bool genuine = IsGenuineCigarette(pack);
            _budgetBase.Remove(client);
            _budgetBoosted.Remove(client);
            _budgetPct[client] = genuine ? BudgetPercent : FakeBudgetPercent;
            _budgetFlat[client] = genuine ? BudgetFlat : FakeBudgetFlat;
            _tradePct[client] = genuine ? TradeBonusPercent : FakeTradeBonusPercent;

            // 声望倍率：这笔交易结算时 StoreReputation.OnItemTraded 会乘上它
            double repBonus = genuine ? RepBonus : FakeRepBonus;
            try
            {
                // 叠加，不是覆盖：原版有些客户本身就有非 1.0 的倍率
                client.tradeReputationMultiplier += repBonus;
                _repBonus[client] = repBonus;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：设置声望倍率失败 " + e.Message);
            }

            if (!ConsumeOne(pack)) return;

            _shared = client;
            // ⚠ 2026-12-16 可靠性深检：`key` 是 `PlayerStore.currentClientInstance`，而反编译
            //   `StoreClientInstance.CreateClientInstance()` 是 `new StoreClientInstance{...}`
            //   —— **每位顾客都是新实例** ⇒ 这个集合在单局内**只增不减**（一局几百位顾客 = 几百条），
            //   且每个条目都持有整条 `StoreClientInstance` 图（旧实例永远不会再被访问）。
            //   加个上限：超过 600（远大于一局可能到场的顾客数）就整体清空。
            //   清空的代价只是「极早期的顾客若又来了会被当成没抽过」—— 这种重访在原版里几乎不存在，
            //   而且抽过烟本身有 `TemporaryBuying` 特征与 `_budgetBase` 兜着，不会双重给价。
            if (_usedClients.Count >= 600) _usedClients.Clear();
            _usedClients.Add(key);

            try
            {
                // ⚠ 2026-11-30 修「给上层区供货商分一包，预算直接翻倍」（玩家 Maple）：
                //   顾客身上那份 `clientBudget` 存的是**已经过 ApplyBudgetModifier 的值**
                //   （`StoreClient.cs:1022-1066`：吸引力 ≥900 时 `clientBudget += num`，也就是 ×2；
                //    另外 背书等级 / UL_TOP_REVIEW / SEC_RELIABLE_VENDOR / 马屁精(上层区) 各再叠一段）。
                //   旧写法在这里调 `client.SetBudget(after)`，而 `SetBudget`（`StoreClient.cs:992-997`）
                //   方法体内是 `clientBudget = budget;` **再跑一遍** `ApplyBudgetModifier()` ⇒
                //   店里原有的那些倍率在**整份预算**上被第二次乘上去：
                //     吸引力 900 时 (预算+100)×1.1 → 再 ×2 ≈ 直接翻倍；
                //   而前期吸引力倍率≈1（<300 没有加成），所以"前期没感觉"——正是玩家描述的现象。
                //   改用 `OverrideBudget`（`StoreClient.cs:999-1002`，只写字段、不重跑修饰），
                //   「增加预算」就回到一次性口径：在顾客**当前**预算上加固定值再按百分比，不再放大店里的倍率。
                int now = client.GetBudget();
                if (now > 0 && client.useClientBudget)
                {
                    int after = Boost(client, now, now);
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：预算加成 " + now + " → " + after
                              + "（+固定 " + FlatFor(client) + " 再 +" + PctFor(client) + "%）");
                    // 写回**不重跑** ApplyBudgetModifier：否则吸引力/背书/声望带来的倍率会在整份预算上叠第二次。
                    client.OverrideBudget(after);
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：预算 " + now + " → " + after
                              + "（只加这一次；之后原版刷新预算不会再乘）");
                }
                else if (now > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：这位顾客没有预算口径（useClientBudget=false），跳过预算加成 " + now);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：调整预算失败 " + e.Message);
            }

            try { PlayerStore.Instance?.healthData?.ConsumeNicotine(1); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 有烟同享：安抚烟瘾失败 " + e.Message); }

            SayClientLine(genuine, client);

            // 2026-11-30：把「已经在成交台上」的货当场补刷，别等玩家去挪一下（见 RefreshOnCounterItems）
            RefreshOnCounterItems();

            DiagSwitch.Log(Plugin.LogTag + " 有烟同享：递给 " + key + " 一包烟（"
                      + (genuine ? "正品" : "赝品") + "，预算 +" + _budgetFlat[client] + " 再 +" + _budgetPct[client]
                      + "%，交易奖励(价格特征) +" + _tradePct[client] + "%）");
        }

        /// <summary>顾客身份键：优先用标识，退化用实例 id。</summary>
        /// <summary>分享后让顾客说一句话（正品/赝品各三组随机）。</summary>
        private static void SayClientLine(bool genuine, StoreClient client)
        {
            try
            {
                int n = UnityEngine.Random.Range(1, 4);
                string key = "dsp_share_cigarette_line_" + (genuine ? "genuine_" : "fake_") + n;
                string text = Txt.Get(key);
                if (string.IsNullOrEmpty(text) || text == key)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 有烟同享：缺对话文案 " + key);
                    return;
                }

                var dialogue = new Dialogue();
                dialogue.priority = Dialogue.DEFAULT_PRIORITY + 1;
                dialogue.SetText("CLIENT", text);
                var ui = DialogUIManager.Instance;
                if (ui == null) return;
                ui.StartDialogue(dialogue, true);
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：顾客台词 " + key + " → " + text);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：顾客台词播放失败 " + e.Message);
            }
        }

        /// <summary>
        /// 原版**重新报价**预算时（同一趟接待里再次 `SetBudget`），把散烟加成保持住。
        ///
        /// ⚠ 2026-11-30 修正（玩家 Maple「给上层区供货商分一包，预算直接翻倍」）：
        ///   以前是 Prefix 改 `budget` 再交给原版 `SetBudget(int)`，而它的方法体是
        ///   `clientBudget = budget; ApplyBudgetModifier();`（`StoreClient.cs:992-997`）
        ///   ⇒ 我们加的那部分（固定 +100、+10%）还要**再被店里的倍率乘一遍**
        ///   （吸引力 ≥900 时 ×2、背书等级 ×1.25、马屁精上层区 ×1.1 …），
        ///   稳定口径应当是「在原版报价**之上**加固定值/百分比」，不是「先加成再让倍率放大」。
        ///   所以拆成两步：Prefix 只记下名义值，Postfix 在原版那套修饰跑完之后，
        ///   按**实际预算**（`GetBudget()`，已含全部倍率）算加成，再用 `OverrideBudget` 写回
        ///   （不重跑 `ApplyBudgetModifier`，绝不会把整份预算再乘一遍）。
        ///   幂等：`Boost` 里的 `_budgetBase` / `_budgetBoosted` 保证同一份名义值只抬一次。
        /// </summary>
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.SetBudget), new[] { typeof(int) })]
        internal static class SetBudgetPatch
        {
            private static void Prefix(StoreClient __instance, ref int budget)
            {
                _pendingBudget = budget;
            }

            private static void Postfix(StoreClient __instance)
            {
                ApplyBudgetRefresh(__instance);
            }
        }

        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.SetClientBudget), new[] { typeof(int) })]
        internal static class SetClientBudgetPatch
        {
            private static void Prefix(StoreClient __instance, ref int amount)
            {
                _pendingBudget = amount;
            }

            private static void Postfix(StoreClient __instance)
            {
                ApplyBudgetRefresh(__instance);
            }
        }

        /// <summary>
        /// 原版重新设预算之后把散烟加成补回去（只在「这位就是散过烟的那位顾客」时生效）。
        /// </summary>
        private static void ApplyBudgetRefresh(StoreClient client)
        {
            try
            {
                if (!Active || !IsShared(client)) return;   // IsShared 已含「必须仍是当前顾客」
                if (!client.useClientBudget) return;
                int actual = client.GetBudget();
                if (actual <= 0) return;
                int after = Boost(client, _pendingBudget, actual);
                if (after == actual) return;
                client.OverrideBudget(after);
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：原版重新报价预算 " + _pendingBudget + "（实际 " + actual + "）→ " + after);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：保持预算加成失败 " + e.Message);
            }
        }




        /// <summary>
        /// 加成口径：**在原版给到的预算之上**加固定值再按百分比，向上取整 ——
        /// `加成后 = ceil((原版预算 + 固定值) × (100 + 百分比) / 100)`。
        ///
        /// 两个入参对应「原版说了多少」与「顾客身上实际是多少」：
        ///   · `nominal`：原版这次 `SetBudget` / `SetClientBudget` 送进来的名义值；
        ///   · `actual` ：跑完原版 `ApplyBudgetModifier` 之后 `GetBudget()` 的值（含店吸引力 / 背书 /
        ///     UL_TOP_REVIEW / SEC_RELIABLE_VENDOR / 马屁精等倍率；这些倍率**必须只算一次**）。
        /// 「有烟同享」只在真正分享那一下调用一次（`Give` 里 nominal == actual == 当前预算），
        /// 之后原版重新报价时由 `ApplyBudgetRefresh` 负责把加成保持住。
        ///
        /// 固定值(`_flatUsed`)只加一次，之后同一顾客的预算刷新只按百分比走。
        /// </summary>
        private static int Boost(StoreClient client, int nominal, int actual)
        {
            if (client == null || actual <= 0) return actual;   // 0 = 没有预算，别再乘出个固定值来

            int prevBase, prevBoosted;
            if (_budgetBase.TryGetValue(client, out prevBase) && _budgetBoosted.TryGetValue(client, out prevBoosted))
            {
                // ⚠ 2026-11-28 修正（玩家 Life Goes On「散烟增加预算用不了了」）：
                //   上一版为了防指数增长写成「非基准值一律原样放行」，结果原版每次刷新预算（送来的名义值
                //   跟第一次不完全相等）就把加成**冲掉**了 —— 玩家看到的就是「增加预算没效果」。
                //   正确口径（既持久又绝不叠乘）：
                //     · `actual <= prevBoosted`（原版又按名义值重算了一遍 / 接近的刷新值）→ 一律抬到加成后的固定值；
                //     · `actual >  prevBoosted`（`ApplyBudgetModifier` 把膨胀后的值回灌）→ 原样放行，绝不乘第二次。
                if (actual <= prevBoosted) return prevBoosted;
                // ⚠ 2026-11-27（程序审计）「3000 → ~10000」指数增长的根因：
                //   原版 `StoreClient.SetBudget(int)`（StoreClient.cs:992-997）体内在 `clientBudget = budget` 之后
                //   会调 `ApplyBudgetModifier()`（StoreClient.cs:1022-1066），把 UL_TOP_REVIEW / SEC_RELIABLE_VENDOR /
                //   店吸引力等修饰叠进 clientBudget；下次刷新预算是拿**膨胀后的 clientBudget** 回灌 SetBudget ——
                //   那**不是**新的原始基准。以前这里把它当新基准再 ×(1+pct)，于是每轮 ≈ ×(1.1)×(1+modifier) 复合。
                //   现在：只有「不超过已经加成的值」的输入才会被抬回加成值，其它一律**原样放行**
                //   （加成只作用一次，符合原意）。
                if (!_inflationLogged.Contains(client))
                {
                    _inflationLogged.Add(client);
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：预算刷新收到膨胀值 " + actual
                              + "（名义 " + nominal + "，名义基准 " + prevBase + "，加成后应 " + prevBoosted
                              + "）→ 原样放行，不再叠乘（防指数增长）；此后的名义刷新仍会抬到加成值");
                }
                return actual;
            }

            int pct = PctFor(client);

            int flat = 0;
            if (!_flatUsed.Contains(client))
            {
                flat = FlatFor(client);
                _flatUsed.Add(client);
            }

            int boosted = Mathf.CeilToInt((actual + flat) * (100f + pct) / 100f);
            _budgetBase[client] = nominal;
            _budgetBoosted[client] = boosted;
            return boosted;
        }



        // 2026-11-29 #66：老路 TradeBonusPatch 整类删除（与新路量纲不同、并存会双重奖励）；TradePct() 一并删除（全仓唯一调用者）。
        // ⚠ CSV 键 dsp_share_cigarette_bonus_sell / dsp_share_cigarette_bonus_buy **不是孤儿**：现由卖向/买向的加成特征
        //    各自使用（本文件 :1629 / :1678），不要再当孤儿键清理，否则界面会显示裸键名。

        // ---------------------------------------------------------------- #C 卖方向交易奖励特征
        // 玩家报「散烟后卖方向交易奖励从没生效」：成交价 GetNegociatedValue（PlayerStore.cs:2738）读的是
        // 物品上的特征，而我们卖货给顾客走 OnAddedToWeightedArea（GameItem.cs:2090），没人给贴
        // TemporarySelling 特征。这里补挂：上后仓/成交台时给散过烟的客户所卖物品贴 +N% 特征。
        // ⚠ 只对**我方自有**物品贴（照原版 GameItem.cs:2096 `IsItemOwned && (BUY||SELLNBUY)` 口径）：
        //   同一个方法里 :2129 还有「非自有 + SELL/SELLNBUY」分支（顾客卖给我们、玩家掏钱），
        //   若无条件贴 +pct，玩家买东西反而更贵 5~10%（GetNegociatedValue 无方向参数，Market 段正数直接加）。
        // 清理：原版 OnRemovedFromWeightedArea（GameItem.cs:2176-2179）**已经** RemoveAt 掉 TemporarySelling，
        //   但那段清理被 `IsTag("IS_OWNED_TAG")` 挡着（:2168）⇒ 非自有物品不会被清。
        //   我们的 RemoveFeatureTemporarySelling() Postfix 对 owned 是冗余的、对非 owned 才有价值，保留。

        /// <summary>给「我们卖给当前顾客」的物品贴交易奖励特征（正值 = 卖价 +N%）。</summary>
        private static void ApplySellBonusFeature(GameItem item)
        {
            if (item == null || !Active) return;
            try
            {
                // #A：只对自有物品贴（原版卖向口径），否则会反向抬高我们的买入价
                if (!GeneralHelper.IsItemOwned(item)) return;
                var current = PlayerStore.Instance?.currentClientInstance;
                var bp = current?.GetClientBlueprint();
                if (bp == null || !IsShared(bp)) return;
                int pct;
                if (!_tradePct.TryGetValue(bp, out pct) || pct <= 0) return;

                item.RemoveItemFeatureByID(FeatureSell);
                var f = new ItemFeature(ItemFeature.FeatureType.TemporarySelling);
                f.identifier = FeatureSell;
                f.category = FeatureSell;
                f.valueStage = ItemFeature.ValueStage.Market;
                string display = Txt.Get("dsp_share_cigarette_bonus_sell");   // 只写「有烟同享」，+N% 让游戏自己叠
                f.SetPublicDisplay(display);
                f.SetActualDisplay(display);
                f.isFeatureMatch = true;
                f.isExposable = false;   // 别进鉴定链（未匹配 category 会让 GetExposeDialog 打 ERROR）
                f.SetPreExposedValueMod(pct);
                f.SetValueModifier(pct);
                item.AddItemFeature(f);
            }
            catch { }
        }

        /// <summary>
        /// 给「**顾客卖给我们的**物品」贴买入折扣特征（负值 = 我们买得更便宜）。
        ///
        /// ⚠ 2026-11-30 玩家反馈「散烟后卖出有奖励，买入还是不生效」——
        ///   原来只有 `ApplySellBonusFeature`，而它第一句就是 `if (!IsItemOwned(item)) return;`
        ///   （`ea1db00` 为了修「别抬高玩家买入价」加的闸），所以**买入方向整块是空的**：
        ///   既不会被抬高，也不会被降低。
        ///
        /// 原版买入侧贴特征的入口有两处，口径一致（`!IsItemOwned && (SELL || SELLNBUY)`）：
        ///   · `GameItem.OnAddedToWeightedArea`（GameItem.cs:2129）
        ///   · `GameItem.OnAddedToClientArea`（GameItem.cs:2044）
        /// 它们贴的是惩罚（成瘾/香水/议价差），我们要的是反向的减法，所以自己贴一条 `TemporaryBuying`。
        /// `GetNegociatedValue`（GameItem.cs:1711-1721）不区分方向，只累加 Market 段 —— 负值自然就是减价。
        ///
        /// owner 2026-11-30 定：折扣比例**与卖方向一致**（赝品 5% / 正品 10%），不做对折。
        /// </summary>
        private static void ApplyBuyBonusFeature(GameItem item)
        {
            if (item == null || !Active) return;
            try
            {
                // 只对「不是我们的」物品贴（= 顾客卖给我们、玩家掏钱那一侧）
                if (GeneralHelper.IsItemOwned(item)) return;
                var current = PlayerStore.Instance?.currentClientInstance;
                var bp = current?.GetClientBlueprint();
                if (bp == null || !IsShared(bp)) return;
                // 方向闸：顾客得是「卖给我们」的意图，照原版 GameItem.cs:2044/2129 的口径
                var intent = bp.clientIntent;
                if (intent != StoreClient.ClientIntent.SELL && intent != StoreClient.ClientIntent.SELLNBUY) return;
                int pct;
                if (!_tradePct.TryGetValue(bp, out pct) || pct <= 0) return;

                item.RemoveItemFeatureByID(FeatureBuy);
                var f = new ItemFeature(ItemFeature.FeatureType.TemporaryBuying);
                f.identifier = FeatureBuy;
                f.category = FeatureBuy;
                f.valueStage = ItemFeature.ValueStage.Market;
                string display = Txt.Get("dsp_share_cigarette_bonus_buy");   // 「有烟同享：买入价格」，负号让游戏自己显示
                f.SetPublicDisplay(display);
                f.SetActualDisplay(display);
                f.isFeatureMatch = true;
                f.isExposable = false;
                f.SetPreExposedValueMod(-pct);   // 负值 = 减价
                f.SetValueModifier(-pct);
                item.AddItemFeature(f);
            }
            catch { }
        }

        /// <summary>买卖两侧一起判：我们的货走卖方向，顾客的货走买方向。两者互斥（由 IsItemOwned 分流）。</summary>
        private static void ApplyShareBonusFeature(GameItem item)
        {
            if (item == null || !Active) return;
            try
            {
                if (GeneralHelper.IsItemOwned(item)) ApplySellBonusFeature(item);
                else ApplyBuyBonusFeature(item);
            }
            catch { }
        }

        /// <summary>
        /// 把场上所有物品上的有烟同享交易奖励特征摘干净（特质被摘除时用；不看 Active）。
        /// </summary>
        internal static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int scanned = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                        scanned++;
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 有烟同享：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的交易奖励特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：摘除场上交易奖励特征失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToWeightedArea))]
        internal static class WeightedSellBonusPatch
        {
            private static void Postfix(GameItem __instance) => ApplyShareBonusFeature(__instance);
        }

        /// <summary>
        /// 2026-11-30 玩家实测「散烟后要先把柜台上的货挪一下才有 +5%」：
        /// 根因是当时**只有** `OnAddedToWeightedArea` 这一个挂点 —— 货已经在成交台上、之后才散烟时，
        /// 没有任何东西会再调它，特征就永远贴不上。
        ///
        /// 这里补两条路：
        ///   ① `OnAddedToClientArea`（GameItem.cs:2036）—— 顾客区那条；
        ///   ② 散烟成功那一刻，把**已经在成交台上**的货当场补一遍（见 `RefreshOnCounterItems`）。
        /// 两处都走同一个 `ApplyShareBonusFeature`（按 `IsItemOwned` 分流买卖两侧），
        /// 内部有 `RemoveItemFeatureByID(FeatureSell/FeatureBuy)` 去重，重复贴不会叠。
        /// </summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class ClientAreaSellBonusPatch
        {
            private static void Postfix(GameItem __instance) => ApplyShareBonusFeature(__instance);
        }

        /// <summary>
        /// 散烟成功后，把**现在就在成交台上**的我方自有货补一遍特征。
        ///
        /// 为什么需要：`OnAddedToWeightedArea` / `OnAddedToClientArea` 都只在「物品被加进某个区」时触发；
        /// 玩家最常见的顺序是「货先摆好 → 讲价时散烟」，那时上架早就发生过了，两个钩子都不会再响。
        /// 玩家原话（2026-11-30）：「在散烟后移动一下柜台上待贩卖的物品会刷新状态，加 5%」—— 正是这个。
        /// </summary>
        private static void RefreshOnCounterItems()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = 0;
                // 后仓 / 成交台（玩家实际卖货的那张）
                if (entry.backInvinvElement?.childItems != null)
                {
                    foreach (var it in entry.backInvinvElement.childItems)
                    {
                        if (it == null) continue;
                        ApplyShareBonusFeature(it);
                        n++;
                    }
                }
                // 前柜（买卖区，也可能直接成交）
                if (entry.frontInvinvElement?.childItems != null)
                {
                    foreach (var it in entry.frontInvinvElement.childItems)
                    {
                        if (it == null) continue;
                        ApplyShareBonusFeature(it);
                        n++;
                    }
                }
                if (n > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：散烟后补刷成交台上的 " + n + " 件货（不必再手动挪动）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：补刷成交台失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnRemovedFromWeightedArea))]
        internal static class WeightedSellBonusRemovePatch
        {
            private static void Postfix(GameItem __instance)
            {
                try { __instance?.RemoveFeatureTemporarySelling(); } catch { }
                // 2026-11-30：买方向特征也要清。原版清理表（GameItem.cs:2166-2194）没有 TemporaryBuying，
                // 只在买入成交（PlayerStore.cs:2707）/以物易物（:3167）之后才摘 ⇒ 玩家拿起再放下、
                // 顾客带货离开、以及 BuyAllItemFromTable（:2709-2721）全买路径都会把 -pct 留在物品上，
                // 之后玩家再卖这件货照样减价（吃亏）。这里**按 id 摘**，不要用 RemoveFeatureTemporaryBuying()，
                // 那会连原版的香水/议价折扣/成瘾买入惩罚一起摘掉。
                try { __instance?.RemoveItemFeatureByID(FeatureBuy); } catch { }
            }
        }

        // ---------------------------------------------------------------- 倍率/奖励：改成「相乘」而不是依赖快照

        /// <summary>
        /// **bug 修复 2026-11-27（散烟 + 打折 倍率不叠加）**：
        /// 原版 `BargainUIManager.Refresh()`（BargainUIManager.cs:1103-1127）只在
        /// `trackedClient != client`（:1106）时把 `baseTradeRepMultiplier = client.tradeReputationMultiplier`
        /// （:1109）**快照一次**，之后不再刷新；而我们的 +0.6 是讲价中途递烟时才写进
        /// `client.tradeReputationMultiplier`（本文件 :1279）⇒ 快照里永远是 1.0，
        /// 于是折扣那侧算出来的只有 1.65、0.6 根本没进去（owner 报的「互斥」）。
        /// 这里在 `ComputeDirectionalMultiplier`（BargainUIManager.cs:1146）上**相乘**补回来；
        /// 和油嘴滑舌的 `NiceBoostPatch`（Silvertongue.cs:167-183）天然叠乘，互不覆盖。
        /// </summary>
        [HarmonyPatch(typeof(BargainUIManager), "ComputeDirectionalMultiplier")]
        internal static class RepBonusMultiplierPatch
        {
            private static void Postfix(ref double __result)
            {
                try
                {
                    if (!Active || __result <= 0.0) return;
                    var current = PlayerStore.Instance?.currentClientInstance;
                    var client = current?.GetClientBlueprint();
                    if (client == null) return;
                    double bonus;
                    if (!_repBonus.TryGetValue(client, out bonus) || bonus <= 0.0) return;
                    double before = __result;
                    __result *= 1.0 + bonus;
                    DiagSwitch.Log(Plugin.LogTag + " 有烟同享：声望倍率相乘 " + before.ToString("0.00")
                              + " ×(1+" + bonus.ToString("0.0") + ") → " + __result.ToString("0.00"));
                }
                catch { }
            }
        }

        // 2026-12-20（owner 新稿）停用：有烟同享只给「交易奖励」（价格 ItemFeature）与预算，
        // 不再额外放大声望结算值。旧的 TradeRepBonusPatch 会在 StoreReputation.OnItemTraded
        // 的 Prefix 里把同一个 _tradePct 再乘到声望结算 value 上，导致成交价已被价格特征放大后
        // 声望又被放大一次（正品 1.10P → 1.21P、赝品 1.05P → 1.1025P），与其它特质
        // 「交易奖励 = 市场段 ItemFeature」的口径不一致。整类删除、不再补挂；
        // 交易奖励只由 ApplySellBonusFeature / ApplyBuyBonusFeature 挂的 Market 特征生效。

        private static bool ConsumeOne(GameItem item)
        {
            try
            {
                if (item.unitCount > 1) { item.unitCount--; item.Validate(); return true; }
                item.parentInventory?.Expel(item);
                item.Destroy();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 有烟同享：消耗香烟失败 " + e.Message);
                return false;
            }
        }
    }
}
