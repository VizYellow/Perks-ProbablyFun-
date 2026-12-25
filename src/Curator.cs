using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 策展人（-1，绿）：展示柜额外增加一行一列；灯牌和展示柜吸引的顾客预算和货物增加 25%。
    ///
    /// 反编译依据（D:\psmod\_dump\game_20261219\_global）：
    ///   · EmporiumEntry.Start(): showcaseElement = new GameGridInventory(7, 5)；
    ///     UpgradeDisplayCaseI()/II() 分别 SetShape(8, 6)/(9, 7)，所以加一行一列必须相对当前尺寸做，
    ///     不能写死尺寸。这里在 Start 和两个升级方法后补一刀；升级方法自己会先把形状设回基础值，
    ///     因此升级 Postfix 不能因“已处理过”而跳过。
    ///   · StoreClientManager.HandleShowcaseClient(): ShowcaseHelper.HandleDisplayCase() 生成
    ///     普通展示柜买家后 AddClient；它们在 HandleDisplayCase 里拿到 attractedType。
    ///     （ulDiscerningShopper 等其它系统也会写 attractedType，不能单凭该字段判断。）
    ///   · HandleNormalClient(): 灯牌/证书/暗灯顾客由 GetDisplayCasePrediction() 给出，创建后写
    ///     attractedItemId 再 AddClient；灯牌的是 sign_*（sign_water / sign_food / … / sign_firearm_heavy）。
    ///   · StoreClient.SetBudget(int) 内部会跑 ApplyBudgetModifier；最终预算通过 GetBudget() 读取，
    ///     用 OverrideBudget() 写回，避免把店吸引力等倍率再跑一遍（同 SharedCigarette 的教训）。
    ///     预算在 AddClient 时已经生成好，故挂 AddClient Postfix；用弱表防止重复加成。
    ///   · 灯牌供应商的货不是数值字段：在各自的 mainDialogue.SetEndAction 里逐件
    ///     AddDirectSellingItemToTable，随后有的调用 OnIntroduced()（杂货/赃物商），有的不调用
    ///     （水商、枪商）。所以调用点选 OnIntroduced Prefix + Dialogue.ExecuteEndAction Postfix，
    ///     用 WeakTable 保证每个顾客只补一次。补货用 ItemSpawner.Spawn + 同样的“非玩家所有”口径。
    ///
    /// 公共接线（由 lead 合入；本文件不修改注册表）：
    ///   · StartingOptions：新增 PerkCurator = "dsp_curator"，加入 PerkIds；AddPerk(
    ///     PerkCurator, 1, StartingPerk.StartingPerkType.POSITIVE)。
    ///   · OnNewGame: if (StartingOptions.Has(StartingOptions.PerkCurator)) Curator.OnNewGame();
    ///   · Plugin 读档/开门：Curator.Ensure("读档") / Curator.Ensure("开门")（无特质也安全，内部判 Has）。
    ///   · ApplySinglePerkStartEffect：case PerkCurator: Curator.Ensure("单发派发"); break;
    /// </summary>
    internal static class Curator
    {
        public const string PerkId = "dsp_curator";
        public const double BonusRate = 0.25;

        // 以 showcaseElement 实例为键：Start 的新实例才加一次；升级 Postfix 则强制按“基础形状 +1”重算。
        // 值里带一个「已还原」标记：ConditionalWeakTable 不能清单项，摘除回滚后把标记置 true，
        // 这样同一实例之后若特质又被加回来，Ensure 会重新 Grow，而不是被旧记录挡住。
        private static readonly ConditionalWeakTable<GameGridInventory, GrowRecord> _grownShowcases =
            new ConditionalWeakTable<GameGridInventory, GrowRecord>();

        private sealed class GrowRecord
        {
            internal bool Restored;
        }

        // ShowcaseHelper.HandleDisplayCase 返回的买家（普通展示柜顾客）。不能只看 attractedType，
        // 因为 ulDiscerningShopper 这类非展示柜来源也会设置 attractedType。
        private static readonly ConditionalWeakTable<StoreClient, object> _displayCaseBuyers =
            new ConditionalWeakTable<StoreClient, object>();

        private static readonly ConditionalWeakTable<StoreClient, object> _budgetBoosted =
            new ConditionalWeakTable<StoreClient, object>();

        private static readonly ConditionalWeakTable<StoreClient, object> _stockBoosted =
            new ConditionalWeakTable<StoreClient, object>();

        // AddClient 时柜台上的非玩家所有物品基线；OnIntroduced/对话结束后只把新增的那些算作本次灯牌货物。
        private static readonly ConditionalWeakTable<StoreClient, StockBaseline> _stockBaselines =
            new ConditionalWeakTable<StoreClient, StockBaseline>();

        private sealed class StockBaseline
        {
            public HashSet<GameItem> Items = new HashSet<GameItem>();
        }

        internal static bool Active => StartingOptions.Has(PerkId);

        /// <summary>新开局入口；可与 Ensure 等价调用。</summary>
        internal static void OnNewGame()
        {
            Ensure("开局");
        }

        /// <summary>
        /// 幂等确保当前展示柜已吃到“+1 列 +1 行”。供开局、读档、开门三个安全点调用。
        /// ShowcaseElement 尚未创建时直接返回，稍后 Start Postfix 会补上。
        /// </summary>
        internal static void Ensure(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureFor(EmporiumEntry.Instance, "确保:" + (reason ?? "?"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 策展人：调整展示柜尺寸失败 " + e.Message);
            }
        }

        private static void EnsureFor(EmporiumEntry entry, string reason)
        {
            if (entry == null || entry.showcaseElement == null) return;
            if (_grownShowcases.TryGetValue(entry.showcaseElement, out var mark)
                && mark != null && !mark.Restored) return;
            Grow(entry, reason);
        }

        private static void Grow(EmporiumEntry entry, string reason)
        {
            if (entry == null || entry.showcaseElement == null) return;
            var grid = entry.showcaseElement;
            if (grid.inventoryShape == null) return;

            int oldW = grid.inventoryShape.width;
            int oldH = grid.inventoryShape.height;
            int newW = oldW + 1;
            int newH = oldH + 1;

            grid.SetShape(newW, newH);
            // SetShape 成功后立刻记账：后面的 Validate 万一异常，Ensure 重试也不能再加一格。
            // 曾经被回滚过的实例重新长起来时，把「已还原」标记清掉。
            _grownShowcases.GetValue(grid, _ => new GrowRecord()).Restored = false;
            grid.Validate();
            if (entry.showcaseWindow != null) entry.showcaseWindow.Validate();
            try { entry.Validate(); } catch { }

            DiagSwitch.Log(Plugin.LogTag + " 策展人：展示柜 " + oldW + "×" + oldH
                         + " → " + newW + "×" + newH + "（" + reason + "）");
        }

        /// <summary>
        /// 原版升级会把形状绝对设回 8×6 / 9×7；所以升级后的加一格不能看“这个实例是否处理过”而跳过。
        /// 只要本特质在，就在原版设置完的基础形状上再 +1 列 +1 行。
        /// </summary>
        private static void GrowAfterUpgrade(EmporiumEntry entry, string reason)
        {
            if (!Active) return;
            try { Grow(entry, reason); }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 策展人：升级后调整展示柜尺寸失败 " + e.Message);
            }
        }

        /// <summary>
        /// **摘除回滚**：特质被心灵重编程器 / 保护性失忆摘掉后，把展示柜还原成
        /// 「当前已解锁升级对应的基础尺寸」。
        ///
        /// 反编译依据（dump EmporiumEntry.cs）：
        ///   · Start(): showcaseElement = new GameGridInventory(7, 5)；
        ///   · UpgradeDisplayCaseI(): SetShape(8, 6)；UpgradeDisplayCaseII(): SetShape(9, 7)；
        ///   · LoadDisplayCaseUpgrade() 按 networkUpgrade["SHOWCASE_II"] / ["SHOWCASE_I"] 的
        ///     IsUnlocked() 选档；公开入口是 NetworkUpgrade.IsShowcaseIUnlocked() /
        ///     IsShowcaseIIUnlocked()（dump NetworkUpgrade.cs:1117-1125）。
        /// 本方法**不判 Active**（调用时特质已经不在，判了就永远不会跑）。
        /// 只缩不扩：当前形状不比基础大（别的 mod 改小了 / 本来就是基础）就一个格子都不加。
        ///
        /// 顺序：先 SetShape 再收拢越界物品（与 HugeStorage.RestoreShape 同口径）——
        /// SetShape 只换 inventoryShape、物品坐标不动；缩完再搬，空位搜索只会在新网格里找。
        /// </summary>
        internal static void RestoreShape(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var grid = entry != null ? entry.showcaseElement : null;
                if (grid == null || grid.inventoryShape == null) return;

                int baseW, baseH;
                try
                {
                    if (NetworkUpgrade.IsShowcaseIIUnlocked()) { baseW = 9; baseH = 7; }
                    else if (NetworkUpgrade.IsShowcaseIUnlocked()) { baseW = 8; baseH = 6; }
                    else { baseW = 7; baseH = 5; }
                }
                catch (Exception e)
                {
                    // 读不到升级状态时宁可不动：按 7×5 猜会把玩家花钱买的升级也砍掉。
                    Debug.LogWarning(Plugin.LogTag + " 策展人：读不到展示柜升级状态，保守不还原 " + e.Message);
                    return;
                }

                int oldW = grid.inventoryShape.width;
                int oldH = grid.inventoryShape.height;

                if (oldW < baseW || oldH < baseH)
                {
                    // 当前比基础还小：不是我们加出来的（多半是别的 mod），不白送格子。
                    DiagSwitch.Log(Plugin.LogTag + " 策展人：已摘除，但展示柜 " + oldW + "×" + oldH
                                 + " 不大于当前升级的基础 " + baseW + "×" + baseH + "，不扩（" + reason + "）");
                }
                else if (oldW == baseW && oldH == baseH)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 策展人：已摘除，展示柜本来就是基础 " + baseW + "×" + baseH + "（" + reason + "）");
                }
                else
                {
                    grid.SetShape(baseW, baseH);
                    grid.Validate();
                    if (entry.showcaseWindow != null) entry.showcaseWindow.Validate();
                    try { entry.Validate(); } catch { }

                    int moved = CollectOutOfBounds(grid);
                    DiagSwitch.Log(Plugin.LogTag + " 策展人：已摘除，展示柜 " + oldW + "×" + oldH
                                 + " → " + baseW + "×" + baseH
                                 + (moved > 0 ? "，收拢越界物品 " + moved + " 件" : "")
                                 + "（" + reason + "）");
                }

                // 不管这次形状有没有动，都把本实例的「已长过」记录失效：
                // 以后特质再被加回来（心灵重编程器 / 天赋商店），Ensure 才能重新 +1。
                _grownShowcases.GetValue(grid, _ => new GrowRecord()).Restored = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 策展人：还原展示柜尺寸失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把直接躺在这张网格上、但已超出当前形状范围的物品收拢回可用格（摘除缩格后调用）。
        /// 返回成功收拢的件数；找不到空位的**保留原格**并记 warning（不销毁、不丢）。
        /// 只搬直接子物品（childItems 是 items 的拷贝；容器里的子物品属于容器）。
        /// 口径与 HugeStorage.CollectOutOfBounds 相同。
        /// </summary>
        private static int CollectOutOfBounds(GameGridInventory inv)
        {
            int moved = 0;
            try
            {
                if (inv == null || inv.inventoryShape == null) return 0;
                List<GameItem> direct = null;
                try { direct = inv.childItems; } catch { }
                if (direct == null || direct.Count == 0) return 0;

                int w = inv.inventoryShape.width;
                int h = inv.inventoryShape.height;
                if (w <= 0 || h <= 0) return 0;

                foreach (GameItem item in direct)
                {
                    try
                    {
                        if (item == null) continue;
                        if (item.parentInventory != inv) continue;      // 只处理「直接躺在这张网格上」的
                        if (FitsInside(item.modifiedShape, w, h)) continue;

                        int leftover;
                        try { leftover = GraphUtils.TryAcceptAll(inv, item); }
                        catch (Exception e) { leftover = -1; DiagSwitch.Warn(Plugin.LogTag + " 策展人：搬运越界物品异常 " + e.Message); }

                        if (leftover == 0) { moved++; continue; }        // 0 = 一件没剩，全放下了

                        Debug.LogWarning(Plugin.LogTag + " 策展人：还原尺寸时物品 " + SafeId(item)
                                  + (leftover > 0 ? (" 找不到空位（剩 " + leftover + " 件）") : " 收拢时出错")
                                  + "，已保留在原格 —— 物品不会丢失，只是暂时不可达");
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 策展人：收拢越界物品失败 " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 策展人：收拢越界物品失败 " + e.Message);
            }
            return moved;
        }

        /// <summary>物品形状是否整个落在 width × height 的网格内（坐标口径与 GridShape.minX/maxX 一致）。</summary>
        private static bool FitsInside(GridShape shape, int width, int height)
        {
            if (shape == null) return true;          // 拿不到形状就不动它
            return shape.minX >= 0 && shape.minY >= 0 && shape.maxX < width && shape.maxY < height;
        }

        private static string SafeId(GameItem item)
        {
            try { if (item != null && !string.IsNullOrEmpty(item.identifier)) return item.identifier; } catch { }
            return "?";
        }

        private static bool IsSignCustomer(StoreClient client)
        {
            return client != null
                && !string.IsNullOrEmpty(client.attractedItemId)
                && client.attractedItemId.StartsWith("sign_", StringComparison.Ordinal);
        }

        private static bool IsDisplayCaseBuyer(StoreClient client)
        {
            return client != null && _displayCaseBuyers.TryGetValue(client, out _);
        }

        private static void BoostBudgetIfNeeded(StoreClient client, string reason)
        {
            if (!Active || client == null) return;
            if (!IsDisplayCaseBuyer(client) && !IsSignCustomer(client)) return;
            if (_budgetBoosted.TryGetValue(client, out _)) return;
            if (!client.useClientBudget) return;

            int before = client.GetBudget();
            if (before <= 0) return;
            int extra = RNG.MultiplyAndRound(before, BonusRate);
            if (extra <= 0) extra = 1;
            client.OverrideBudget(before + extra);
            _budgetBoosted.GetValue(client, _ => new object());
            DiagSwitch.Log(Plugin.LogTag + " 策展人：顾客 " + client.identifier
                         + " 预算 " + before + " → " + (before + extra)
                         + "（" + reason + "）");
        }

        private static void CaptureStockBaseline(StoreClient client)
        {
            if (!Active || client == null || !IsSignCustomer(client)) return;
            if (_stockBaselines.TryGetValue(client, out _)) return;
            var baseline = new StockBaseline();
            var front = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.frontInvinvElement : null;
            if (front != null && front.childItems != null)
            {
                foreach (var item in front.childItems)
                {
                    if (item != null && !GeneralHelper.IsItemOwned(item)) baseline.Items.Add(item);
                }
            }
            _stockBaselines.GetValue(client, _ => baseline);
        }

        /// <summary>
        /// 给灯牌招来的供货商补 25% 的货。货物是对话 EndAction 临时放进柜台的 GameItem，不是数值字段，
        /// 所以只能比较柜台差集后复制。使用 Spawn(identifier) 生成全新的物品（避免 CloneLinked 对带
        /// contentWindow 的箱子抛异常，也避免共享 uniqueId）；盗赃标志跟随原货。
        /// </summary>
        private static void BoostSignGoodsIfNeeded(StoreClient client, string reason)
        {
            if (!Active || client == null || !IsSignCustomer(client)) return;
            if (_stockBoosted.TryGetValue(client, out _)) return;
            var entry = EmporiumEntry.Instance;
            var store = PlayerStore.Instance;
            var front = entry != null ? entry.frontInvinvElement : null;
            if (front == null || front.childItems == null || store == null) return;

            HashSet<GameItem> baseline = null;
            if (_stockBaselines.TryGetValue(client, out var b) && b != null) baseline = b.Items;

            var goods = new List<GameItem>();
            foreach (var item in front.childItems.ToList())
            {
                if (item == null || GeneralHelper.IsItemOwned(item)) continue;
                if (baseline != null && baseline.Contains(item)) continue;
                goods.Add(item);
            }
            if (goods.Count == 0) return;

            // 先钉住“本轮只加一次”。即使柜台已满导致部分没放成，也不应改天或刷新时再翻倍。
            _stockBoosted.GetValue(client, _ => new object());
            int extra = RNG.MultiplyAndRound(goods.Count, BonusRate, roundUp: true);
            if (extra <= 0) return;

            int added = 0;
            for (int i = 0; i < extra; i++)
            {
                var source = goods[i % goods.Count];
                try
                {
                    string id = source.identifier;
                    if (string.IsNullOrEmpty(id)) continue;
                    bool stolen = StolenHelper.IsStolenItem(source);
                    var copy = ItemSpawner.Spawn(id);
                    if (copy == null) continue;
                    if (store.TryAddDirectSellingItemToTable(copy, isOwend: false, isStolen: stolen)) added++;
                    else break;             // TryAdd…OrDestroy 已处理放不下的 copy；不要重复 Destroy。
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 策展人：复制灯牌货物失败 " + e.Message);
                }
            }
            DiagSwitch.Log(Plugin.LogTag + " 策展人：灯牌顾客 " + client.identifier
                         + " 货物 " + goods.Count + " → " + (goods.Count + added)
                         + "（+" + extra + "，实际放入 " + added + "；" + reason + "）");
        }

        // ---------------------------------------------------------------- Harmony：展示柜尺寸

        // EmporiumEntry.Start 是 private，nameof 访问不到，只能按字符串名找（只有一个 Start）。
        [HarmonyPatch(typeof(EmporiumEntry), "Start")]
        private static class EmporiumStartPatch
        {
            private static void Postfix(EmporiumEntry __instance)
            {
                if (!Active) return;
                try { EnsureFor(__instance, "EmporiumEntry.Start"); }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 策展人：Start 调整展示柜尺寸失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.UpgradeDisplayCaseI))]
        private static class UpgradeDisplayCaseIPatch
        {
            private static void Postfix(EmporiumEntry __instance)
            {
                GrowAfterUpgrade(__instance, "原版展示柜扩建I");
            }
        }

        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.UpgradeDisplayCaseII))]
        private static class UpgradeDisplayCaseIIPatch
        {
            private static void Postfix(EmporiumEntry __instance)
            {
                GrowAfterUpgrade(__instance, "原版展示柜扩建II");
            }
        }

        // ---------------------------------------------------------------- Harmony：顾客识别/预算/货物

        /// <summary>仅标记原版普通展示柜买家；不把其它系统手工写 attractedType 的顾客算进来。</summary>
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HandleDisplayCase))]
        private static class HandleDisplayCasePatch
        {
            private static void Postfix(List<StoreClient> __result)
            {
                if (!Active || __result == null) return;
                foreach (var client in __result)
                {
                    if (client != null) _displayCaseBuyers.GetValue(client, _ => new object());
                }
            }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient),
            new[] { typeof(StoreClient) })]
        private static class AddClientPatch
        {
            private static void Postfix(StoreClient storeClient)
            {
                try
                {
                    if (!Active || storeClient == null) return;
                    BoostBudgetIfNeeded(storeClient, "入队");
                    CaptureStockBaseline(storeClient);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 策展人：入队处理失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 杂货/赃物供货商在 EndAction 末尾调用 OnIntroduced（isOfferWholesale → OpenUI），
        /// 在 Prefix 补货才能赶在协商界面读取货物数量之前。
        /// </summary>
        [HarmonyPatch(typeof(StoreClient), nameof(StoreClient.OnIntroduced))]
        private static class OnIntroducedPatch
        {
            private static void Prefix(StoreClient __instance)
            {
                try { BoostSignGoodsIfNeeded(__instance, "OnIntroduced"); }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 策展人：OnIntroduced 补货失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 水商、枪商等不在 EndAction 里调用 OnIntroduced；它们靠放货后原版自动 OpenUI。
        /// 所以在任何对话 EndAction 完成后兜底一次（已被 OnIntroduced 标记的不会重复）。
        /// </summary>
        [HarmonyPatch(typeof(Dialogue), nameof(Dialogue.ExecuteEndAction))]
        private static class DialogueEndActionPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var instance = PlayerStore.Instance != null ? PlayerStore.Instance.currentClientInstance : null;
                    if (instance == null) return;
                    BoostSignGoodsIfNeeded(instance.GetClientBlueprint(), "对话结束");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 策展人：对话结束补货失败 " + e.Message);
                }
            }
        }
    }
}
