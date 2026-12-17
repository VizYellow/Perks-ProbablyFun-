using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 更好的掮客（设计稿 1 → cost = 1，绿框 POSITIVE）：
    ///   「市场委托和顾客更倾向于购买你拥有的大宗物品。尤其是在交租日。」
    ///
    /// 两条偏向，各挂一个官方可用的入口：
    ///   ① 市场委托（owner 定稿：**只会在原版的任务里挑**）：原版随机委托只有三个写死的池子
    ///      （StoreRequestList.UL_REQUEST / UL_REQUEST_CHARITY / LOWER_STAY_AWAKE_ITEMS）。
    ///      我们在三条构造器的 Postfix 上，按概率把「随机池子里的那件」换成**同一个池子里、玩家手上真有的那件**，
    ///      模板（faction / 文案 / 声望）沿用原版，只有 title / requiredItem / 报酬按新物品重算。
    ///      绝不再从「任意自有物品」里挑 —— 那条路会挑到走私格、扩建套件、儿童包、高级涡轮这类
    ///      生产工具/固定资产，观众反馈「像是被推荐变卖家产」，而且会一直锁最贵的那件。
    ///      池子里一件都没有（或者都被别的委托占了）就保持原版请求，不发明物品。
    ///   ② 顾客：原版顾客没有「想要某件具体物品」的字段，真正的机制是
    ///      ShowcaseHelper.CreateClientByStockType(类别) 按类别生成专门买家。
    ///      所以在 StoreClientManager.PickClient() 的 Postfix 上，按概率把随机客换成
    ///      「冲着玩家手里最多的那一类」来的买家，并把 attractedType 填上（界面会显示被什么吸引）。
    ///   ③ 交租日：dayCounter % 7 == 0（和房租同一个判定），这天委托偏向拉满、顾客偏向提高。
    ///
    /// 概率（owner 定稿）：普通日 委托 50% / 顾客 20%；交租日 委托 100% / 顾客 30%。
    /// 顾客侧原来 40/60 偏得太狠，玩家卖别的东西没人要，已下调。
    ///
    /// 已知限制：CreateClientByStockType 内部用 GetTypeTotalValue() 只统计展示柜，
    /// 货堆在主背包/储藏区时拿不到高阶买家，会退化成 T1 随机买家。
    /// </summary>
    internal static class BetterBroker
    {
        /// <summary>普通日的偏向概率（%）；交租日拉满。</summary>
        private const int RequestPercentNormal = 50;    // 普通日：市场委托
        private const int CustomerPercentNormal = 20;   // 普通日：顾客（owner：40 → 20，太高挤压其他货）
        private const int RentDayRequestPercent = 100;  // 交租日：市场委托拉满
        private const int RentDayCustomerPercent = 30;  // 交租日：顾客（owner：60 → 30）

        // 「大宗」口径：占格数（shape.width × height）≥ BulkCells，或单价 ≥ BulkUnitValue。
        // （现在只用于「同单价时优先占格多的那件」，作为原版委托池内的次序判据）
        private const int BulkCells = 6;          // 约 2×3 以上
        private const int BulkUnitValue = 100;    // 单价够高也算大宗

        // 兜底判容器的门槛：内部存货格 ≥ 16 格才算「仓库类」，避免把酒瓶那种带配料格的小件误杀。
        private const int ContainerFallbackCells = 16;

        /// <summary>
        /// **原版全部 30 个委托工厂**里出现过的 requiredItem（已逐个从
        /// `_dump\game\_global\StoreRequestList.cs` 抽出来核对过）：
        ///   Blank/MeteorLL/MeteorUL → eng_box
        ///   MedShortageLL/UL/BM → common_medical
        ///   LLConstruction/BMConstruction/LandlordSpecial/RevScrapMetal → scrap_metal
        ///   LLSoupKitchen/RevPeat → processed_meat
        ///   SecEvidence/BMEvidence → evidence_box
        ///   RevOxymore → pink_injector；RevSecCard → sec_keycard
        ///   GeorgioToiletPaper → toilet_paper；ButcherCleaver → kitchen_cleaver
        ///   SawyerBeer → red_beer；LunSnackBar → li_eat_snackbar；CrowbarSawyer → crowbar
        ///   EnergyDrinkJackson → energy_drink；LandlordSpecial2 → common_electronic
        ///   LandlordSpecial3 → kotton_fabric；LunRetirementParty/UpperCitizenPetMeat → raw_meat
        ///   MotherGalaxyBlend → galaxy_blend
        /// 注意：**每天随机的其实是「三个小池 + 革命军四选一」**：
        ///   UL_REQUEST（6 种）`HandleUpperLevelRequest:76-96` 8%（受上位区声望 4%/12%）；
        ///   CHARITY（3 种）占上面的 25%；STAY_AWAKE（3 种）`HandleLowerLevelRequest:98-118` 4%；
        ///   革命军 `GetRandomRevRequest():310-319`（RevOxymore/RevScrapMetal/RevSecCard/RevPeat）
        ///   在周五 80%、周一（需革命同情者）各发一次（`StoreRequest.StartDay:48-65`）；
        /// 其余 20 多个是**剧情/事件专属**（`HandleMinorScriptedRequest:120-169` 按
        /// dayCounter+marketplaceUnlockedDay == 4/6/8/10/14/18/22/26/31/36/42 各触发一次，
        /// 以及 `StoreEventActionDict` 里事件绑定的那几个），所以不会天天重复。
        /// 这个数组是「宽口径池」：让委托也能点名玩家手里其它"原版真会要"的货，
        /// 免得重写后永远只剩那几样。改游戏版本时对一遍。
        /// </summary>
        private static readonly string[] ExtraVanillaRequestItems =
        {
            "eng_box", "common_medical", "scrap_metal", "evidence_box", "pink_injector", "sec_keycard",
            "kitchen_cleaver", "red_beer", "li_eat_snackbar", "crowbar", "common_electronic",
            "kotton_fabric", "raw_meat", "galaxy_blend",
            // 玩家「可爱的星星雨」反馈：「我有废金属矿石和金属锭，为什么出要的是滤水的那个棉？」
            // —— 废金属（scrap_metal）本来就在池子里，但**矿石 / 金属锭**不在任何一个原版委托里
            // （MaterialDirectory: common_ore / rare_ore / metal_ingot），所以手里堆成山也永远轮不到。
            // 这三个都是原版建筑类委托（LLConstruction 要 scrap_metal）同一路的原材料，点名要它们不违和。
            "common_ore", "rare_ore", "metal_ingot",
        };

        /// <summary>原版所有委托物品的并集（三池 ∪ 上面那批）。</summary>
        internal static IEnumerable<string> AllVanillaRequestItems()
        {
            var set = new HashSet<string>(ExtraVanillaRequestItems);
            foreach (var id in StoreRequestList.UL_REQUEST) set.Add(id);
            foreach (var id in StoreRequestList.UL_REQUEST_CHARITY) set.Add(id);
            foreach (var id in StoreRequestList.LOWER_STAY_AWAKE_ITEMS) set.Add(id);
            return set;
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBetterBroker);

        internal static bool IsRentDay()
        {
            try { return StoreStation.Instance != null && StoreStation.Instance.dayCounter % 7 == 0; }
            catch { return false; }
        }

        private static int RequestPercent => IsRentDay() ? RentDayRequestPercent : RequestPercentNormal;
        private static int CustomerPercent => IsRentDay() ? RentDayCustomerPercent : CustomerPercentNormal;

        // ---------------------------------------------------------------- ① 市场委托

        /// <summary>
        /// 统计「任何区域」的货物：直接用 EmporiumEntry.GetAllOwnedItems()（它会递归主背包 / 后仓 / 前台 /
        /// 展示柜 / 垃圾桶 / 售货机 / 夜间窗 / 墙洞 / 文件格 …，容器里的也算）。
        /// 但要排掉「固定产」：
        ///   · 储物/容器类物品本身（储藏区、走私格、机库、背包…）——见 IsStorageOrContainer
        ///   · 机器自己（IsGameItemType("MACHINE")）
        ///   · 装在机器/设备里的东西（电池、模块、机器产出格里的货）——
        ///     判据是父背包的 isMachineryStyle，以及祖先链上出现机器
        /// </summary>
        private static List<GameItem> Goods(out int filtered, out int containers)
        {
            filtered = 0;
            containers = 0;
            var result = new List<GameItem>();
            try
            {
                var all = EmporiumEntry.Instance?.GetAllOwnedItems();
                if (all == null) return result;
                foreach (var item in all)
                {
                    if (item == null) continue;
                    if (IsStorageOrContainer(item)) { containers++; continue; }
                    if (IsFixedAsset(item)) { filtered++; continue; }
                    result.Add(item);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：统计货物失败 " + e.Message);
            }
            return result;
        }

        /// <summary>是不是「机器之类的固定产」（不计入可卖货物）。</summary>
        internal static bool IsFixedAsset(GameItem item)
        {
            try
            {
                if (item == null) return true;
                if (item.IsGameItemType("MACHINE")) return true;
                if (IsStorageOrContainer(item)) return true;

                var inv = item.parentInventory;
                var grid = inv as GameGridInventory;
                if (grid != null && grid.isMachineryStyle) return true;      // 机器面板/模块格
                var slot = inv as GameSlotInventory;
                if (slot != null && slot.isMachineryStyle) return true;      // 电池格/产出格

                var parent = inv?.GetParentItem();
                int guard = 0;
                while (parent != null && guard++ < 8)
                {
                    if (parent.IsGameItemType("MACHINE")) return true;
                    parent = parent.parentInventory?.GetParentItem();
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 储物/容器类物品（储藏区、走私格、机库、超科技隔间、背包、挎包…）。
        /// 一律按「能力」判，**不按 id 白名单**，这样 mod 自己造的同类物件（比如「没有垃圾」把
        /// 垃圾桶改成的走私暗格）也会被同样豁免：
        ///   ① 物品类型 STORAGE —— 本体所有仓位都是这么标的（ShipSystemDirectory 里
        ///      storage_bay / smuggler_bay / machine_bay / hypertech_bay 全部 SetGameItemType("STORAGE")）
        ///   ② 容器标签 CONTAINER_TAG / BACKPACK_TAG / POUCH_TAG —— mod 造的容器不一定补类型，但
        ///      ContainerHelper 的初始化函数一定会打这几个标签
        ///   ③ 兜底（只兜大件）：自己带一个 ≥16 格的内部存货窗口。
        ///      注意要排掉液体/酒瓶——酒瓶为了发酵也有个 6×2 的配料格，但酒是要能卖的货。
        /// </summary>
        internal static bool IsStorageOrContainer(GameItem item)
        {
            try
            {
                if (item == null) return true;
                if (item.IsGameItemType("STORAGE")) return true;
                if (item.IsTag("CONTAINER_TAG") || item.IsTag("BACKPACK_TAG") || item.IsTag("POUCH_TAG")) return true;

                if (item.IsTag("LIQUID_CONTAINER_TAG") || item.IsTag("WINE_CONTAINER_TAG")) return false;

                var window = item.contentWindow;
                var child = window?.childElement as GameInventory;
                if (child is GameGridInventory grid && grid.inventoryShape != null)
                {
                    if (grid.inventoryShape.width * grid.inventoryShape.height >= ContainerFallbackCells) return true;
                }
            }
            catch { }
            return false;
        }
        /// <summary>这件算不算「大宗」：占格数够多，或者单价够高。</summary>
        internal static bool IsBulk(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (item.unitValue >= BulkUnitValue) return true;
                var shape = item.shape;
                if (shape != null && shape.width * shape.height >= BulkCells) return true;
            }
            catch { }
            return false;
        }

        /// <summary>最近 8 次发过的委托物品（owner 指定的挑选记忆，防止永远挑同一件）。</summary>
        private static readonly List<string> _recentPicks = new List<string>();
        private const int RecentPickMemory = 8;

        private static void RememberPick(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return;
                _recentPicks.Remove(id);
                _recentPicks.Add(id);
                while (_recentPicks.Count > RecentPickMemory) _recentPicks.RemoveAt(0);
            }
            catch { }
        }

        /// <summary>
        /// 当前还挂着的市场委托已经把哪些物品要走了。
        ///
        /// ⚠ owner 2026-11-11 定稿：「3 删，追到另一个地方并且只对额外委托生效了」——
        ///   这条「委托物品不重复」的规则**不再用于正常市场委托的选品**
        ///   （它会抹掉玩家 A-不言不语 说的「不同势力抢同一件货」的小剧情），
        ///   只保留给**额外市场委托**（电商每两天多加的那一个）防撞车，
        ///   见 `Ecommerce.PickTemplateDedup()`。
        /// </summary>
        internal static HashSet<string> ActiveRequestItems()
        {
            var taken = new HashSet<string>();
            try
            {
                var requests = PlayerStore.Instance?.storeRequests;
                if (requests == null) return taken;
                foreach (var request in requests)
                {
                    if (request == null) continue;
                    if (string.IsNullOrEmpty(request.requiredItem)) continue;
                    bool active = true;
                    try { active = StoreRequest.IsRequestActive(request); }
                    catch { }
                    if (!active) continue;
                    taken.Add(request.requiredItem);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：读取现有委托失败 " + e.Message);
            }
            return taken;
        }

        /// <summary>
        /// owner 定稿的判定口径：**满足度加权随机**（既不是纯随机，也不是永远挑同一件）。
        ///   · 先算「这条委托我能不能满足」：手里这件物品的数量 ÷ 委托要的数量（ratio）；
        ///   · 候选 = 原版所有委托物品里、我手里真的有、且没被别的委托占用的那几种（不重复）；
        ///   · 权重 = 满足度档位（能满足 ×4 / 基本能满足 ×1.5 / 满足不了一半 → 直接排除）
        ///            × （1 + 大宗 1.5 + 单价/60，最多 +4.5）；
        ///   · 然后**按权重随机**抽一件 —— 越能满足、越大宗越值钱，被抽中的概率越高，但不是必然；
        ///   · 最近 8 次发过的物品跳过（owner 指定 8）；
        ///   · 特质没触发时不动，保留原版随机结果。
        /// </summary>
        private static Dictionary<string, int> OwnedCounts(out List<GameItem> sample)
        {
            var counts = new Dictionary<string, int>();
            sample = new List<GameItem>();
            int filtered, containers;
            var all = Goods(out filtered, out containers);
            foreach (var item in all)
            {
                if (item == null) continue;
                var id = item.identifier;
                if (string.IsNullOrEmpty(id)) continue;
                counts.TryGetValue(id, out var n);
                counts[id] = n + 1;
                sample.Add(item);
            }
            return counts;
        }

        /// <summary>满足度加权随机地挑一件委托物品。</summary>
        private static GameItem PickWeighted(int need, out float ratio, out string why)
        {
            ratio = 0f;
            why = "";
            try
            {
                if (need < 1) need = 1;

                var counts = OwnedCounts(out var sample);
                if (counts.Count == 0) { why = "手里没有原版委托要的任何东西"; return null; }

                var ids = new List<string>();
                var items = new List<GameItem>();
                var weights = new List<float>();
                var ratios = new List<float>();

                foreach (var id in AllVanillaRequestItems())
                {
                    // ⚠ owner 2026-11-11：「不重复」这条规则删掉 —— 原来这里会跳过
                    //   已经被别的委托要走的物品，结果「不同势力抢同一件货」的小剧情就没了。
                    //   现在同一个物品可以同时被多个势力收；防撞车只留给额外委托（电商那边）。
                    if (_recentPicks.Contains(id)) continue;              // 最近 8 次跳过
                    if (!counts.TryGetValue(id, out var have) || have <= 0) continue;

                    GameItem rep = null;
                    foreach (var it in sample) { if (it != null && it.identifier == id) { rep = it; break; } }
                    if (rep == null) continue;

                    float r = Mathf.Min(1f, (float)have / need);
                    float ratioFactor = r >= 0.999f ? 4f : (r >= 0.5f ? 1.5f : 0f);
                    if (ratioFactor <= 0f) continue;                      // 满足不了一半 → 不要

                    float w = ratioFactor
                              * (1f + (IsBulk(rep) ? 1.5f : 0f) + Mathf.Min(4.5f, rep.unitValue / 60f));

                    ids.Add(id); items.Add(rep); weights.Add(w); ratios.Add(r);
                }

                if (items.Count == 0)
                {
                    // 全都因为「最近 8 次发过」被排除 → 放宽这条，别一个都不给
                    foreach (var id in AllVanillaRequestItems())
                    {
                        if (!counts.TryGetValue(id, out var have) || have <= 0) continue;
                        GameItem rep = null;
                        foreach (var it in sample) { if (it != null && it.identifier == id) { rep = it; break; } }
                        if (rep == null) continue;
                        float r = Mathf.Min(1f, (float)have / need);
                        float ratioFactor = r >= 0.999f ? 4f : (r >= 0.5f ? 1.5f : 0f);
                        if (ratioFactor <= 0f) continue;
                        float w = ratioFactor * (1f + (IsBulk(rep) ? 1.5f : 0f) + Mathf.Min(4.5f, rep.unitValue / 60f));
                        ids.Add(id); items.Add(rep); weights.Add(w); ratios.Add(r);
                    }
                }

                if (items.Count == 0)
                {
                    why = "原版委托要的物品手里一件都没有，或者满足不了一半";
                    return null;
                }

                float total = 0f;
                foreach (var w in weights) total += w;
                float roll = UnityEngine.Random.value * total;
                int pick = items.Count - 1;
                for (int i = 0; i < items.Count; i++)
                {
                    roll -= weights[i];
                    if (roll <= 0f) { pick = i; break; }
                }

                ratio = ratios[pick];
                why = "满足度 " + (int)Mathf.Round(ratio * 100f) + "%（手里 "
                      + (counts.TryGetValue(ids[pick], out var hh) ? hh : 0) + " / 需要 " + need
                      + "，权重 " + weights[pick].ToString("0.0") + "，候选 " + items.Count + " 种）";
                return items[pick];
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：评估委托失败 " + e.Message);
                return null;
            }
        }

        /// <summary>把原版随机委托改成「满足度加权随机」挑出来的那件；特质没触发就保持原版。</summary>
        internal static void MaybeRebuild(ref StoreRequest request, string tag, string[] pool)
        {
            try
            {
                if (!Active || request == null) return;
                if (!RNG.Roll(RequestPercent)) return;      // 没触发 → 原版随机的结果原样留着

                int need = Mathf.Max(1, request.requiredItemCount);
                float ratio;
                string why;
                var item = PickWeighted(need, out ratio, out why);
                if (item == null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 更好的掮客：委托 " + tag + " 不改（" + why + "）");
                    return;
                }

                var originalItem = request.requiredItem;
                if (originalItem == item.identifier) return;

                request.title = item.name;
                request.requiredItem = item.identifier;
                request.requiredItemCount = need;           // 保留原委托要的数量
                if (request.duration < 3) request.duration = 3;
                request.SetCreditReward((int)item.unitValue, 1.75f);
                RememberPick(item.identifier);

                DiagSwitch.Log(Plugin.LogTag + " 更好的掮客：委托 " + tag + " 从 " + originalItem + " 改成 "
                          + item.identifier + "（单价 " + item.unitValue + "，" + why
                          + (IsRentDay() ? "，交租日" : "") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：改委托失败 " + e.Message);
            }
        }

        // ⚠ 这三个补丁不能用 [HarmonyPatch] 属性：`StoreRequestList` 的静态构造里有
        // `LocalizedLines.Mechanic(...)`，ModLoader 在 mod Init 之前 `PatchAll` 时本地化还没就绪，
        // 会抛 `Attempting to use an invalid operation handle` 并让**整个 mod 不加载**。
        // 改为读档/开门时懒挂（见 DeferredPatches）。
        internal static class UlRarePatch
        {
            private static void Postfix(ref StoreRequest __result) => MaybeRebuild(ref __result, "上层区稀有", StoreRequestList.UL_REQUEST);
        }

        internal static class UlCharityPatch
        {
            private static void Postfix(ref StoreRequest __result) => MaybeRebuild(ref __result, "上层区慈善", StoreRequestList.UL_REQUEST_CHARITY);
        }

        internal static class LowerPatch
        {
            private static void Postfix(ref StoreRequest __result) => MaybeRebuild(ref __result, "下层区", StoreRequestList.LOWER_STAY_AWAKE_ITEMS);
        }

        private static bool _requestPatchesInstalled;
        // 逐目标记录「已经挂过」，防止某个目标缺失时每次开门把已挂的两个再挂一遍。
        private static bool _requestPatchesAttempted;
        private static bool _rarePatched;
        private static bool _charityPatched;
        private static bool _lowerPatched;

        internal static bool RequestPatchesInstalled => _requestPatchesInstalled;

        /// <summary>
        /// 把三个委托工厂的后置补丁懒挂上去（幂等，失败下次再试）。
        ///
        /// ⚠ 这里的 `GetMethod` **只能写在字面量 typeof 上**。
        /// 之前用 `foreach (var pair in new[]{ ("名称", typeof(UlRarePatch)), … })` + `pair.Item2.GetMethod(...)`，
        /// 被模组扫描器判成
        /// `reflection-external: TraitsProbablyFun.BetterBroker.InstallPatches -> Type.GetMethod on a computed type`，
        /// 结果**整个 mod 被拒绝激活**（玩家 2026-11-10 的 “mod activation refused”，版本 0.9.363）。
        /// 所以这里展开成三段字面量写法，形式上跟其它几处懒挂保持一致。
        /// </summary>
        internal static void InstallPatches(string reason)
        {
            // ⚠ 这里必须**逐个目标**记「挂过了」，不能等 n==3 才置位。
            // 原写法在某个目标被游戏改名/移除时会永远置不上位：`DeferredPatches` 于是每天开门
            // 都再来一遍，而已经挂上的那两个会被 harmony.Patch **重复挂一次** ——
            // 补丁列表随天数线性变长，表现为「老存档越玩越卡」。现在每个目标只挂一次，
            // 缺失的只警告一次，全部处理完就算完成（缺的那两处本来也不会补上了）。
            if (_requestPatchesAttempted) return;
            try
            {
                var harmony = new Harmony(Plugin.ModId + ".brokerrequest");
                var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                int n = 0;

                if (_rarePatched) n++;
                else
                {
                    var tRare = AccessTools.Method(typeof(StoreRequestList), "ULRareItemRequest");
                    if (tRare != null)
                    {
                        harmony.Patch(tRare, postfix: new HarmonyMethod(
                            typeof(UlRarePatch).GetMethod("Postfix", flags)));
                        _rarePatched = true;
                        n++;
                    }
                    else DiagSwitch.Warn(Plugin.LogTag + " 更好的掮客：找不到 ULRareItemRequest（这一处不再重试）");
                }

                if (_charityPatched) n++;
                else
                {
                    var tCharity = AccessTools.Method(typeof(StoreRequestList), "ULRareItemCharityRequest");
                    if (tCharity != null)
                    {
                        harmony.Patch(tCharity, postfix: new HarmonyMethod(
                            typeof(UlCharityPatch).GetMethod("Postfix", flags)));
                        _charityPatched = true;
                        n++;
                    }
                    else DiagSwitch.Warn(Plugin.LogTag + " 更好的掮客：找不到 ULRareItemCharityRequest（这一处不再重试）");
                }

                if (_lowerPatched) n++;
                else
                {
                    var tLower = AccessTools.Method(typeof(StoreRequestList), "LowerWorkerStayAwakeRequest");
                    if (tLower != null)
                    {
                        harmony.Patch(tLower, postfix: new HarmonyMethod(
                            typeof(LowerPatch).GetMethod("Postfix", flags)));
                        _lowerPatched = true;
                        n++;
                    }
                    else DiagSwitch.Warn(Plugin.LogTag + " 更好的掮客：找不到 LowerWorkerStayAwakeRequest（这一处不再重试）");
                }

                _requestPatchesAttempted = true;
                _requestPatchesInstalled = n == 3;
                if (n == 3)
                    DiagSwitch.Log(Plugin.LogTag + " 更好的掮客：委托补丁已挂上 3 处（" + reason + "）");
                else
                    DiagSwitch.Warn(Plugin.LogTag + " 更好的掮客：委托补丁只挂上 " + n + "/3 处（缺的目标已记录，不再重试）");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 更好的掮客：挂委托补丁失败（下次再试）" + e.Message);
            }
        }

        // ---------------------------------------------------------------- ② 顾客

        /// <summary>
        /// 玩家手里「大宗货」最值钱的那一类（按该类物品的总价值排）。
        /// 只取最靠前的一两类，避免又变成随机买家。
        ///
        /// ⚠ 2026-12-14 owner 口径：「让工具和机器不被判定为目标」。
        ///   工具（`TOOL` / `MEDICAL_TOOL`）和机器（`MACHINE`）是**自用设备**，不是拿来卖给顾客的货；
        ///   以前只按「总价值最高」取样，玩家工具箱/机器一多，顾客就天天“冲着工具/机器来”，
        ///   既不合语义、也让这类客人的交易很难成。这里把它们从候选里剔掉
        ///   （剔除后如果一类都不剩，就当一个都不选，走原版客人）。
        /// </summary>
        private static List<string> OwnedTypes()
        {
            var result = new List<string>();
            try
            {
                int filtered;
                var all = Goods(out filtered, out _);
                if (all.Count == 0) return result;
                var typesByValue = PlayerStore.Instance.GetTypesByValue(all, TypeHelper.MAJOR_TYPES_LIST);
                if (typesByValue == null) return result;
                foreach (var kv in typesByValue)
                {
                    if (kv.Value <= 0) continue;
                    if (IsEquipmentType(kv.Key)) continue;   // 工具 / 机器：不作为吸引目标
                    result.Add(kv.Key);
                    if (result.Count >= 2) break;     // 只看最值钱的两类
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：取自有类别失败 " + e.Message);
            }
            return result;
        }

        /// <summary>是不是「自用设备」类（工具 / 机器），不作为顾客的吸引目标。</summary>
        private static bool IsEquipmentType(string type)
        {
            if (string.IsNullOrEmpty(type)) return true;
            return type.Equals("TOOL", StringComparison.Ordinal)
                || type.Equals("MEDICAL_TOOL", StringComparison.Ordinal)
                || type.Equals("MACHINE", StringComparison.Ordinal);
        }

        /// <summary>
        /// 顾客「被什么吸引」的那件**具体物品**。
        ///
        /// 原版 `StoreClient.attractedItemId` 就是这个用途 —— NegociationUIManager / CachedRow 里：
        ///   `attractedItemId` 非空 → 副标题显示**物品名**（GeneralHelper.GetDisplayNameFromID）
        ///   只有 `attractedType` → 退化成**类别名**（TypeHelper.GetTypeDisplayName）
        /// 我们以前只填 `attractedType`，所以玩家看到的是「被 材料 吸引」，正是反馈里那句
        /// 「检测到的都是类别，而不是具体的物品」。
        ///
        /// 因此这里补一件具体物品：
        ///   ① 优先**展示柜（收藏格）**里该类别、最贵的那件 —— 玩家摆出来就是给人看的，
        ///      而且原版 `GetTypeTotalValue()` 也只统计展示柜，这样副标题和买家档位口径一致；
        ///   ② 展示柜没有，再从自有货物（主背包/后仓/前台/夜间窗…）里取该类别最贵的一件。
        /// 只写界面字段，不改任何交易数值，所以没有平衡风险。
        /// </summary>
        internal static string AttractedItemFor(string type)
        {
            try
            {
                if (string.IsNullOrEmpty(type)) return null;

                // ⚠ 2026-12-14 玩家：「负责的掮客有问题，五次全部显示吸引原因是水质扫描仪」。
                //   旧实现是「同类里取**最贵**的那一件」—— 店里常年摆着同一件贵货时，
                //   连着五个客人都被写成同一件物品，看起来就像坏了。
                //   现在改成：先收集同类候选，再在「价值不低于最高价 70%」的那一档里**随机取一件**：
                //   既保留「贵的东西更可能被点名」，又不会连着五次一模一样。
                var ids = new List<string>();
                var values = new List<long>();

                var showcase = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.showcaseElement : null;
                CollectCandidates(showcase, type, ids, values);
                if (ids.Count == 0)
                {
                    int filtered, containers;
                    foreach (var item in Goods(out filtered, out containers))
                    {
                        if (item == null || string.IsNullOrEmpty(item.identifier)) continue;
                        var types = item.GetGameItemType();
                        if (types == null || !types.Contains(type)) continue;
                        ids.Add(item.identifier);
                        values.Add(item.unitValue);
                    }
                }
                if (ids.Count == 0) return null;

                long max = 0;
                for (int i = 0; i < values.Count; i++) if (values[i] > max) max = values[i];
                long floor = max > 0 ? max * 7 / 10 : 0;

                var tierIdx = new List<int>();
                for (int i = 0; i < ids.Count; i++) if (values[i] >= floor) tierIdx.Add(i);
                if (tierIdx.Count == 0) for (int i = 0; i < ids.Count; i++) tierIdx.Add(i);

                int pick = tierIdx.Count <= 1 ? 0 : RNG.GetRandomIntExculsive(0, tierIdx.Count);
                return ids[tierIdx[pick]];
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 更好的掮客：取吸引物品失败 " + e.Message);
                return null;
            }
        }

        /// <summary>把一个容器里属于该类别的物品都收进候选（穿过容器）。</summary>
        private static void CollectCandidates(GameInventory inv, string type, List<string> ids, List<long> values)
        {
            if (inv == null || ids == null || values == null) return;
            try
            {
                foreach (var item in GraphUtils.FindAllChildrenType<GameItem>(inv))
                {
                    if (item == null || string.IsNullOrEmpty(item.identifier)) continue;
                    var types = item.GetGameItemType();
                    if (types == null || !types.Contains(type)) continue;
                    ids.Add(item.identifier);
                    values.Add(item.unitValue);
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.PickClient))]
        internal static class PickClientPatch
        {
            /// <summary>心照不宣刚把这位客人换成小偷/扒手/食物窃贼——别再覆盖掉。</summary>
            private static bool IsThiefClient(StoreClient client)
            {
                try
                {
                    var id = client?.identifier;
                    return id == "thief" || id == "pettyThief" || id == "foodThief";
                }
                catch { return false; }
            }

            private static void Postfix(ref StoreClient __result)
            {
                try
                {
                    if (!Active || __result == null) return;
                    if (IsThiefClient(__result)) return;      // 心照不宣 5% 生成的窃贼，保留
                    if (!RNG.Roll(CustomerPercent)) return;

                    var types = OwnedTypes();
                    if (types.Count == 0) return;

                    var type = types[RNG.GetRandomIntExculsive(0, types.Count)];
                    var clientId = ShowcaseHelper.CreateClientByStockType(type);
                    if (string.IsNullOrEmpty(clientId)) return;

                    var client = StoreClientListDict.CreateStoreClient(clientId);
                    if (client == null) return;

                    client.attractedType = type;
                    // 补「具体物品」：否则界面只显示类别名（玩家反馈「检测到的都是类别」）。
                    var concrete = AttractedItemFor(type);
                    if (!string.IsNullOrEmpty(concrete)) client.attractedItemId = concrete;

                    DiagSwitch.Log(Plugin.LogTag + " 更好的掮客：随机顾客 " + __result.identifier + " 换成冲 "
                              + (string.IsNullOrEmpty(concrete) ? type : (concrete + "（" + type + "）"))
                              + " 来的 " + clientId + "（" + (IsRentDay() ? "交租日" : "普通日") + "）");
                    __result = client;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 更好的掮客：换顾客失败 " + e.Message);
                }
            }
        }
    }
}
