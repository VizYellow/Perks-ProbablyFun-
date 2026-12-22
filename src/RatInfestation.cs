using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 鼠患（+1，红）：
    ///   · 清洁服务的费用提高 10 信用点；
    ///   · 每天你的**主物品栏**中会出现大量的……老鼠屎；
    ///   · 可以在夜间服务里花 300 信用点聘请「捕鼠人」，把这个特质移除掉。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 老鼠屎 = 畜牧系统的动物粪便：`feces_small`（sprite 16×16 = 1 格）
    ///     和 `feces_large`（sprite 32×16 = **2 格**）。中号 `feces_medium` 也是 16×16，
    ///     和小的同尺寸，所以"大小两种"取 small / large 这一对。
    ///   · 主物品栏（柜台）= `EmporiumEntry.Instance.invElement`，原版 24×10 = 240 格。
    ///   · 夜间服务列表 = `PlayerStore.Instance.storeService`（List&lt;StoreService&gt;）；
    ///     `PlayerStore.EndNight()` 里的循环会对每个 `unlocked && isUsing` 的服务自动扣钱
    ///     （`playerCash -= item.cost` + `RunStats.OnServicePaid`），
    ///     所以只要把「捕鼠人」塞进这个列表并 unlocked=true，费用由原版自己收。
    ///   · 清洁服务 = `id == "JANITORIAL_SERVICE"`，基础价 3（`JANITORIAL_BASE_COST`）。
    ///
    /// 注意：`GraphUtils.TryAcceptAll` 返回的是**没放进去的数量**（0 = 成功）。
    /// </summary>
    internal static class RatInfestation
    {
        private const string SmallFecesId = "feces_small";
        private const string LargeFecesId = "feces_large";

        /// <summary>小号（1 格）数量区间（含端点）。</summary>
        private const int SmallMin = 4;
        private const int SmallMax = 6;

        /// <summary>大号（2 格）数量区间（含端点）。</summary>
        private const int LargeMin = 1;
        private const int LargeMax = 2;

        // ---------------- 捕鼠人（夜间服务） ----------------
        /// <summary>捕鼠人留下的谢礼：一只死老鼠（畜牧系统的 `rat`，用 OnAnimalDead 打成尸体）。</summary>
        private const string RewardRatId = "rat";

        /// <summary>捕鼠人另外留下的谢礼：一块碎玻璃（玻璃刀 = 碎玻璃 + 绷带）。</summary>
        private const string RewardShardId = "glass_shard";

        internal const string ExterminatorServiceId = "DSP_EXTERMINATOR_SERVICE";
        private const int ExterminatorCost = 450;

        // ---------------- 清洁费 +10 ----------------
        private const int JanitorialBump = 10;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkRatInfestation);

        // ---------------------------------------------------------------- 每天掉老鼠屎

        internal static void SpawnDaily()
        {
            try
            {
                var inv = EmporiumEntry.Instance?.invElement;      // 主物品栏（柜台）
                if (inv == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 鼠患：主物品栏还没建好，今天跳过");
                    return;
                }

                int small = Spawn(inv, SmallFecesId, RNG.GetRandomInt(SmallMin, SmallMax));
                int large = Spawn(inv, LargeFecesId, RNG.GetRandomInt(LargeMin, LargeMax));

                DiagSwitch.Log(Plugin.LogTag + " 鼠患：主物品栏里多了 " + small + " 小（1 格）+ " + large + " 大（2 格） 老鼠屎");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：塞老鼠屎失败 " + e.Message);
            }
        }

        private static int Spawn(GameInventory inv, string id, int count)
        {
            int added = 0;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var item = DirectoryMaster.Item(id);
                    if (item == null) break;
                    // 返回"没放进去的数量"：0 = 成功
                    int leftover = GraphUtils.TryAcceptAll(inv, item);
                    if (leftover > 0)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 鼠患：主物品栏满了，停止塞 " + id + "（剩 " + leftover + "）");
                        break;
                    }
                    added++;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 鼠患：生成 " + id + " 失败 " + e.Message);
                    break;
                }
            }
            return added;
        }

        // ---------------------------------------------------------------- 开局/读档：挂服务 + 涨清洁费

        internal static void EnsureSetup()
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;   // 服务表还没建好，等下次

                // 2026-12-22 TR-02：特质被摘掉后这一行会留在存档里（`storeService` 随档走），
                // 原版 EndNight 对 `unlocked && isUsing` 无条件扣钱，效果侧却被 `!Active` 挡住
                // ⇒ 勾着就白扣钱。照 `UndergroundTradeService.cs:136-149` 的口径收行：
                // 幂等（找不到就跳过）、按 id 精确匹配（不碰别家的行）。
                if (!Active)
                {
                    int removed = 0;
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var row = services[i];
                        if (row == null || row.id != ExterminatorServiceId) continue;
                        try { services.RemoveAt(i); removed++; } catch { }
                    }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 鼠患：特质已不在，收掉「捕鼠人」夜间服务 " + removed + " 行");
                    return;
                }

                // 1) 夜间服务：捕鼠人 450
                bool has = false;
                foreach (var s in services)
                {
                    if (s == null || s.id != ExterminatorServiceId) continue;
                    has = true;
                    // 价格调过（老存档里还是旧价）→ 同步成当前价；自建房时是所有夜间服务 ×2
                    int want = ExterminatorCost;   // 自建房只影响供电/清洁，不影响捕鼠人
                    if (s.cost != want)
                    {
                        int old = s.cost;
                        s.cost = want;
                        DiagSwitch.Log(Plugin.LogTag + " 鼠患：捕鼠人价格 " + old + " → " + want);
                    }
                    // owner：捕鼠人这行不要悬停说明 —— 老存档里如果被填过，这里清掉（幂等）
                    if (!string.IsNullOrEmpty(s.tooltip)) s.tooltip = "";
                    break;
                }
                if (!has)
                {
                    services.Add(new StoreService
                    {
                        id = ExterminatorServiceId,
                        displayName = Txt.Get("dsp_service_exterminator"),
                        cost = ExterminatorCost,
                        unlocked = true,
                        isUsing = false,
                        isMandatory = false,
                        // owner：这行不要悬停说明（留空 = 不显示小图标）
                        tooltip = "",
                    });
                    DiagSwitch.Log(Plugin.LogTag + " 鼠患：夜间服务里挂上「捕鼠人」（" + ExterminatorCost + " 信用点）");
                }

            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：挂服务失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 每晚：捕鼠人干活

        internal static void HandleExterminator()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var services = store?.storeService;
                if (services == null) return;

                StoreService svc = null;
                foreach (var s in services)
                {
                    if (s != null && s.id == ExterminatorServiceId) { svc = s; break; }
                }
                if (svc == null || !svc.isUsing) return;

                // 费用已经由原版 EndNight 的循环收过了，这里只负责"干活"
                StartingPerk.RemovePerk(StartingOptions.PerkRatInfestation);

                int cleared = ClearDroppings();

                // 捕鼠人的谢礼：一只老鼠尸体（owner：解决鼠患之后留下一个老鼠尸体）
                int corpses = GrantRewardCorpse();
                int shards = GrantRewardShard();

                svc.isUsing = false;
                services.Remove(svc);

                // 清洁费不需要手动回退：价格由 NewPerks.ApplyCost 统一按口径重算（见其 UpdateCost 后置）
                NewPerks.EnsureServiceCosts();

                try { store.AddNightLog(Txt.Get("dsp_rat_infestation_removed"), "5c6f46"); } catch { }
                StoreUIManager.Instance?.Notify(Txt.Get("dsp_rat_infestation_removed"));
                DiagSwitch.Log(Plugin.LogTag + " 鼠患：捕鼠人上门，特质已移除，清理掉 " + cleared + " 个老鼠屎"
                          + (corpses > 0 ? "，并留下老鼠尸体 1 只" : "，但老鼠尸体没地方放")
                          + (shards > 0 ? " + 碎玻璃 1 块（可做玻璃刀）" : "，碎玻璃没地方放"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：捕鼠人结算失败 " + e.Message);
            }
        }

        /// <summary>
        /// 捕鼠人的谢礼：一只死老鼠。
        /// `rat` = 畜牧系统的活鼠（HusbandryDirectory.Rat），用 `HusbandryHelper.OnAnimalDead`
        /// 打成尸体（置 ANIMAL_IS_DEAD_TAG、血量为 0、立绘翻白肚、可拿去屠宰取肉）。
        /// 优先放进主物品栏；放不进就退回柜台。
        /// </summary>
        internal static int GrantRewardCorpse()
        {
            try
            {
                var rat = DirectoryMaster.Item(RewardRatId);
                if (rat == null) return 0;

                // owner：留下的老鼠"天数在合理范围内随机，死后的体重够出一个大肉有余"。
                // 原版屠宰换算（HusbandryHelper.CreateButcherCuts）：
                //   体重 / 400 = 大肉块 raw_meat 的数量，余数再按 200/100/50 切成小块。
                // 老鼠的成长档位是 growthStages{0,1,3,5,11,14} / weightStages{5,50,200,350,450,400}，
                // 所以取 8~13 天的成年鼠、体重 430~560 克 → 至少 1 块大肉。
                int age = RNG.GetRandomInt(8, 13);
                float weight = RNG.GetRandomInt(430, 560);
                rat.ModifyTag("ANIMAL_AGE_TAG", delegate (TagState state) { state.Enable().SetInt(age); });
                rat.ModifyTag("ANIMAL_WEIGHT_TAG", delegate (TagState state) { state.Enable().SetFloat(weight); });

                HusbandryHelper.OnAnimalDead(rat, playSound: false);
                DiagSwitch.Log(Plugin.LogTag + " 鼠患：留下的老鼠 " + age + " 天大、约 " + (int)weight + " 克（够出大肉）");

                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null && GraphUtils.TryAcceptAll(inv, rat) == 0)
                {
                    return 1;
                }

                // 主物品栏满了 → 放柜台
                var store = PlayerStore.Instance;
                if (store != null && store.TryAddDirectSellingItemToTable(rat, isOwend: true))
                {
                    return 1;
                }
                return 0;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：发老鼠尸体失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>
        /// 捕鼠人另外留下的碎玻璃：原版 `glass_shard`（「一块边缘锋利的碎玻璃」），
        /// 和绷带一起就能做成「玻璃刀」（原版配方），所以这是实打实的补偿。
        /// 优先放主物品栏，放不进退柜台。
        /// </summary>
        internal static int GrantRewardShard()
        {
            try
            {
                var shard = DirectoryMaster.Item(RewardShardId);
                if (shard == null) return 0;

                var inv = EmporiumEntry.Instance?.invElement;
                if (inv != null && GraphUtils.TryAcceptAll(inv, shard) == 0)
                {
                    return 1;
                }
                var store = PlayerStore.Instance;
                if (store != null && store.TryAddDirectSellingItemToTable(shard, isOwend: true))
                {
                    return 1;
                }
                return 0;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：发碎玻璃失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>把主物品栏里剩下的老鼠屎清掉，别让柜台继续被占。</summary>
        private static int ClearDroppings()
        {
            int cleared = 0;
            try
            {
                var inv = EmporiumEntry.Instance?.invElement;
                if (inv?.childItems == null) return 0;
                var items = new List<GameItem>(inv.childItems);
                foreach (var it in items)
                {
                    if (it == null) continue;
                    if (it.identifier != SmallFecesId && it.identifier != LargeFecesId) continue;
                    try { it.Destroy(); cleared++; }
                    catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 鼠患：清理老鼠屎失败 " + e.Message);
            }
            return cleared;
        }

        // ---------------------------------------------------------------- 挂钩

        /// <summary>每天早晨往主物品栏塞老鼠屎。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                SpawnDaily();
            }
        }

        /// <summary>每晚结尾：如果请了捕鼠人，当晚就把特质移除。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            private static void Postfix()
            {
                HandleExterminator();
            }
        }
    }
}






