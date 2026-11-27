using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 开局专精「开箱者」（设计稿第二条专精）。
    ///
    /// 初始拥有：一台破旧的刻印机、3 张空白权限卡、随机物资箱 + 权限卡 + 权限卡芯片；
    /// 提升初始黑市声望、降低初始治安部声望、幸运 +10。
    ///
    /// 术语按**游戏本体中文**（owner 设计稿里的「刻印机/权限卡」在本体里叫法不同，
    /// 直接照本体术语，玩家才搜得到）：
    ///   · 刻印机 = `desequencer`（密码解序器，FurnitureItemDirectory.cs:24）；
    ///   · 空白权限卡 = `blank_keycard`（一次性钥匙卡（空白），MiscItemDirectory.cs:1218）；
    ///   · 权限卡芯片 = `crypto_module_sec/med/eng/ser/cmd`（密码解序器芯片，ModuleDirectory.cs:93-98）；
    ///   · 权限卡成品 = `sec_keycard` 等（MiscItemDirectory.cs:1075 起）；
    ///   · 随机物资箱 = `ModHelper.SpawnItem("loot_crate_*")` —— 必须走 ItemSpawner 的
    ///     `preBuiltItems` 表（`loot_crate_*` 不在任何 ItemDirectory 里，
    ///     用 DirectoryMaster.Item 只会拿到 dummy，见 DirectoryMaster.cs:271）。
    ///
    /// 破旧：`ItemFeatureHelper.SetShabby(item)`（ItemFeatureHelper.cs:3，原版
    /// `PreBuiltItemHelper.CreateOldGunPrinter()` 就是这么造破旧整机的）。
    ///
    /// 声望：`StoreReputation.ModReputationRaw(faction, delta)`（不吃任何倍率，原版特质发初始声望就用它）。
    /// 幸运：`PlayerStore.Instance.healthData.luck += 10`（HealthData.cs:54；原版幸运特质同款写法）。
    /// **幸运必须先加，再生成箱子** —— 箱子生成时会按当前幸运盖章（LotteryHelper.StampSpawnLuck）。
    /// </summary>
    internal static class CrackerScenario
    {
        internal const string ScenarioId = "dsp_cracker_start";

        /// <summary>设计稿只写「提升初始黑市声望 / 降低初始治安部声望」，数值暂定 ±25（原版特质是 ±30/±25 这个量级）。</summary>
        internal const int BlackMarketRep = 25;
        internal const int SecurityRep = -25;

        /// <summary>owner 2026-11-11 新稿：「略微更倒霉 / -5 幸运」。</summary>
        internal const int LuckBonus = -5;

        /// <summary>开箱者开局基础店铺吸引力惩罚（owner 2026-11-27：降低 50）。</summary>
        internal const int AttractPenalty = -50;

        internal const string MachineId = "desequencer";
        /// <summary>owner 新稿：额外设备改成**走私者暗格（改进）**（`smuggler_bay_mod`，8×8、64 格）。</summary>
        internal const string SmugglerBayId = "smuggler_bay_mod";
        internal const string BlankCardId = "blank_keycard";
        internal const int BlankCardCount = 3;

        // ---- #38（owner 2026-11-27）：开箱者初始资金 300 + 「箱子越差补得越多」----
        /// <summary>开箱者开局基础资金（原版 600；我们只对经销商改成过 200）。</summary>
        internal const int BaseCash = 300;

        /// <summary>owner 新稿：再给 1 张**一次性钥匙卡（指挥）**（`cmd_keycard`，万能钥匙）。</summary>
        internal const string CommandCardId = "cmd_keycard";
        internal const string EnergyCellId = "energy_credit";
        /// <summary>owner 新稿：**2 个不同**的物资箱（各配一块对应类型的芯片）。</summary>
        internal const int CrateCount = 2;

        private static readonly string[] LootCrates =
        {
            "loot_crate_security", "loot_crate_medical", "loot_crate_service",
            "loot_crate_engineering", "loot_crate_evidence",
        };

        /// <summary>
        /// owner 定稿（0.9.349）：开局**不再发部门权限卡**，只发 3 张空白卡 + 与箱子对应的芯片，
        /// 卡要玩家自己用密码解序器刻。
        ///
        /// ⚠ 任何时候都不能给 `cmd_keycard`（指挥卡）：那是**万能钥匙**——
        /// `LockHelper.CanOpenLock` 里 `keyLockId == "LOCK_ID_COMMAND"` 直接 return true，
        /// 任何箱子都能开。0.9.33x 曾误发过。同理芯片池里也不放 `crypto_module_cmd`。
        /// </summary>
        /// <summary>
        /// owner 定稿（0.9.349）：「随机物资箱**和对应类型**的权限卡芯片」。
        /// 芯片 id 与箱子锁号一一对应；证据箱的锁是 `LOCK_ID_SEC`，所以配治安芯片。
        /// </summary>
        private static string ChipFor(string crateId)
        {
            switch (crateId)
            {
                case "loot_crate_security": return "crypto_module_sec";
                case "loot_crate_evidence": return "crypto_module_sec";
                case "loot_crate_medical": return "crypto_module_med";
                case "loot_crate_engineering": return "crypto_module_eng";
                case "loot_crate_service": return "crypto_module_ser";
                default: return "crypto_module_sec";
            }
        }

        // 芯片池已撤：owner 定稿「只发与随机物资箱类型对应的那一块」（见 ChipFor），
        // 且任何时候都不给 `crypto_module_cmd`（万能钥匙那一档，开局白送太强）。

        internal static bool Active => IsCurrent();

        /// <summary>本局选的是不是「开箱者」（唯一权威：PlayerStore.startScenarioId，入档）。</summary>
        internal static bool IsCurrent()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store != null && !string.IsNullOrEmpty(store.startScenarioId))
                {
                    return store.startScenarioId == ScenarioId;
                }
            }
            catch { }
            try { return ModHelper.IsStartingScenario(ScenarioId); }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 开局发货
        internal static void OnStart()
        {
            Debug.Log(Plugin.LogTag + " 开箱者：开局发货");
            try
            {
                // 0') 幸运 -5（owner 新稿）。**必须在生成箱子之前**：箱子会按当前幸运盖章
                //     （LotteryHelper.StampSpawnLuck），晚于它就只影响以后的箱子。
                try
                {
                    var health = PlayerStore.Instance != null ? PlayerStore.Instance.healthData : null;
                    if (health != null)
                    {
                        health.luck += LuckBonus;
                        Debug.Log(Plugin.LogTag + " 开箱者：幸运 " + LuckBonus + " → " + health.luck);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：幸运调整失败 " + e.Message); }

                // 0'') 基础店铺吸引力 -50（owner 2026-11-27 规格；文案早已写在专精描述里，但一直没落地）。
                //     字段就是原版那个：`PlayerStore.baseStoreAttractiveness`（PlayerStore.cs:117 `= 250`；
                //     原版 `GetCurrentStoreAttractiveness()`（:2374）直接拿它减垃圾惩罚再加投影加成，
                //     装修的 RENOVATION1 官方加成也是 `baseStoreAttractiveness += 150`，同一套写法）。
                //     幂等：ModData `dsp_cracker_attract_done`，只扣一次，读档/再开门不会重复扣。
                try
                {
                    if (!ModData.GetBool(AttractKey, false))
                    {
                        var attractStore = PlayerStore.Instance;
                        if (attractStore != null)
                        {
                            attractStore.baseStoreAttractiveness += AttractPenalty;
                            ModData.SetBool(AttractKey, true);
                            Debug.Log(Plugin.LogTag + " 开箱者：基础店铺吸引力 " + AttractPenalty
                                      + "（当前 " + attractStore.baseStoreAttractiveness + "）");
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：调整基础吸引力失败 " + e.Message); }

                // 0) 先定下这一局的 2 个箱子类型（后面发「对应类型」的芯片要用），
                //    并把它们记进「欠着的箱子」清单 —— 发失败时开门会补。
                var crateIds = PickCrates(CrateCount);

                // ⚠ 玩家反馈（2026-11-11，猪皮）：「开局刷出两个一样的箱子（2 治安箱 + 2 治安芯片）」。
                // PickCrates 本来就去重，但 GrantCrate 里有一条 `id 为空则回落到 mod data` 的兜底，
                // 一旦第一次调用把它写成某个 id，第二次就可能拿到同一个。这里加一道硬去重 + 记录。
                if (crateIds.Count == 2 && crateIds[0] == crateIds[1])
                {
                    foreach (var alt in LootCrates)
                    {
                        if (alt == crateIds[0]) continue;
                        crateIds[1] = alt;
                        break;
                    }
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：两个箱子抽到同一个，已强制改成 " + crateIds[0]
                                     + " + " + crateIds[1]);
                }
                Debug.Log(Plugin.LogTag + " 开箱者：本次开局箱子 = " + string.Join(" / ", crateIds.ToArray()));
                ModData.Set(CrateIdKey, string.Join(",", crateIds.ToArray()));
                foreach (var id in crateIds) AddOwed(id);

                // #38（owner 2026-11-27）：开局资金 = 300 + 「箱子越差补得越多」的补偿。
                // ⚠ 必须在**抽完两箱（且硬去重完成）之后**结算，才有确定的箱子组合。
                try
                {
                    // 逐箱补偿相加（治安 60 / 医疗 80 / 后勤 120 / 物证 180 / 工程 0）
                    int bonus = 0;
                    var parts = new List<string>();
                    foreach (var id in crateIds)
                    {
                        int b = CashBonusForCrate(id);
                        bonus += b;
                        parts.Add(id + "=" + b);
                    }
                    int total = BaseCash + bonus;
                    var cashStore = PlayerStore.Instance;
                    if (cashStore != null)
                    {
                        cashStore.playerCash = total;
                        Debug.Log(Plugin.LogTag + " 开箱者：开局资金 " + BaseCash + " + 补偿 " + bonus
                                  + "（箱子 " + string.Join("/", crateIds.ToArray()) + "，逐箱 "
                                  + string.Join(" + ", parts.ToArray()) + "）= " + total);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：设置开局资金失败 " + e.Message); }

                // 1) 先发箱子：它是最大的一件（evidence_box 7×5），放最后会被前面一堆卡挤掉
                //    （玩家反馈过「开箱者开始的箱子有可能不出现」）。
                //    ⚠ owner 2026-11-12：两个物资箱 + 4 张卡要**放进走私者暗格（改进）里**，
                //    不要散落在主物品栏。所以顺序改成：先发暗格 → 拿到它的内部背包 → 再往里塞。
                var bay = GrantItem(SmugglerBayId);
                // ⚠ 只有暗格**真的进了世界**（有 parentInventory）才往里塞货：
                //    否则箱子/卡会被塞进一个不存在的物品里，等于凭空消失。
                var bayInv = (bay != null && bay.parentInventory != null) ? BayInventory(bay) : null;
                if (bayInv == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：走私者暗格没发出去（或没有内部背包），箱子/卡片退回主物品栏");
                }

                foreach (var id in crateIds) GrantCrate(id, bayInv);

                // 2) 额外设备：走私者暗格（改进）—— 上面已经发过（`GrantItem(SmugglerBayId)`）

                // 3) 破旧密码解序器（只配电池，机器里不放芯片 —— 玩家自己把芯片塞进去刻卡）
                var machine = BuildMachine();
                if (machine != null) Grant(machine);

                // 4) 3 张空白钥匙卡 + 1 张一次性钥匙卡（指挥）→ 放进暗格
                for (int i = 0; i < BlankCardCount; i++) GrantItemInto(bayInv, BlankCardId);
                GrantItemInto(bayInv, CommandCardId);

                // 5) 每个箱子配一块「对应类型」的密码解序器芯片（evidence 箱的锁是 LOCK_ID_SEC）
                foreach (var id in crateIds) GrantItem(ChipFor(id));

                Debug.Log(Plugin.LogTag + " 开箱者：发货完成（箱子 " + string.Join(" / ", crateIds.ToArray())
                          + "，芯片 " + ChipFor(crateIds[0]) + " + " + ChipFor(crateIds[crateIds.Count - 1])
                          + "，暗格 " + SmugglerBayId + "，空白卡 " + BlankCardCount + " 张 + 指挥卡 1 张）");

                // 诊断：暗格里到底进了几件（owner 要看「2 箱 + 4 卡」都在里面）
                try
                {
                    if (bayInv != null && bayInv.childItems != null)
                    {
                        var names = new List<string>();
                        foreach (var it in bayInv.childItems)
                        {
                            if (it != null && !string.IsNullOrEmpty(it.identifier)) names.Add(it.identifier);
                        }
                        Debug.Log(Plugin.LogTag + " 开箱者：暗格内共 " + names.Count + " 件 —— "
                                  + string.Join(" / ", names.ToArray()));
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：统计暗格内容失败 " + e.Message); }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：开局发货失败 " + e.Message);
            }
        }

        /// <summary>随机取 n 个**互不相同**的箱子类型（池子不够就取全部）。</summary>
        private static List<string> PickCrates(int n)
        {
            var pool = new List<string>(LootCrates);
            var picked = new List<string>();
            while (picked.Count < n && pool.Count > 0)
            {
                int i = Mathf.Clamp(UnityEngine.Random.Range(0, pool.Count), 0, pool.Count - 1);
                picked.Add(pool[i]);
                pool.RemoveAt(i);
            }
            return picked;
        }



        /// <summary>
        /// 逐箱资金补偿（owner 2026-11-27 直接给的数值，不再算评分档）：
        ///   治安 60 / 医疗 80 / 后勤 120 / 物证 180；**工程 0（最好，不补）**——owner 没报，按 0 做。
        /// 依据：`_art\ref-crate-values-20261127.jpg` 实测平均每箱价值
        ///   工程 912 > 治安 792 > 医疗 769 > 后勤 693 > 物证 598（普通难度，每箱 2 万次，按基础价值不含零售加价）。
        /// </summary>
        private static int CashBonusForCrate(string id)
        {
            switch (id)
            {
                case "loot_crate_security": return 60;
                case "loot_crate_medical": return 80;
                case "loot_crate_service": return 120;
                case "loot_crate_evidence": return 180;
                case "loot_crate_engineering": return 0;   // 最好的一档：不补
                default: return 0;
            }
        }

        private const string CratePendingKey = "dsp_cracker_crate_pending";   // 老存档遗留（0/1），只用来兼容
        /// <summary>这一局发的是哪几种箱子（补发时要发同一种，芯片才对得上）。逗号分隔。</summary>
        private const string CrateIdKey = "dsp_cracker_crate_id";
        /// <summary>还欠着的箱子（逗号分隔）。发成功就从这里划掉，开门时按这个清单补。</summary>
        private const string CrateOwedKey = "dsp_cracker_crates_owed";

        /// <summary>「基础店铺吸引力 -50」是否已经扣过（幂等：开局/读档/开门都只扣一次）。</summary>
        private const string AttractKey = "dsp_cracker_attract_done";

        private static List<string> ReadOwed()
        {
            var list = new List<string>();
            try
            {
                string raw = ModData.Get(CrateOwedKey, "");
                if (string.IsNullOrEmpty(raw)) return list;
                foreach (var part in raw.Split(','))
                {
                    string id = (part ?? "").Trim();
                    if (!string.IsNullOrEmpty(id) && !list.Contains(id)) list.Add(id);
                }
            }
            catch { }
            return list;
        }

        private static void WriteOwed(List<string> list)
        {
            try { ModData.Set(CrateOwedKey, list == null ? "" : string.Join(",", list.ToArray())); } catch { }
        }

        private static void AddOwed(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            var list = ReadOwed();
            if (list.Contains(id)) return;
            list.Add(id);
            WriteOwed(list);
        }

        private static void RemoveOwed(string id)
        {
            var list = ReadOwed();
            if (!list.Remove(id)) return;
            WriteOwed(list);
        }

        /// <summary>发指定类型的物资箱。失败就把它留在「还欠着」清单里，之后每天开门补。</summary>
        /// <param name="into">给了内部背包就塞进去（开箱者开局塞进走私者暗格），否则走正常摆放。</param>
        internal static void GrantCrate(string id, GameInventory into = null)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) id = ModData.Get(CrateIdKey, null);
                if (string.IsNullOrEmpty(id)) id = Pick(LootCrates);
                if (string.IsNullOrEmpty(id)) return;

                // 箱子内容**完全用原版**（按幸运盖章、件数多），只把「空 identifier 的假物品」清掉。
                // 万一这一箱全是假物品，就丢掉重造一箱（最多 3 次），别用我们的白名单去顶内容。
                GameItem crate = null;
                int kept = 0;
                for (int attempt = 0; attempt < 3 && kept <= 0; attempt++)
                {
                    crate = ModHelper.SpawnItem(id);
                    if (crate == null) break;
                    kept = SanitizeCrate(crate);
                    if (kept > 0) break;
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：" + id + " 第 " + (attempt + 1)
                                     + " 次生成的箱子内容全空，重造一箱");
                    try { crate.Destroy(); } catch { }
                    crate = null;
                }
                if (crate == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：箱子 " + id + " 造不出来，挂起等下次补发");
                    AddOwed(id);
                    ModData.SetInt(CratePendingKey, 1);
                    return;
                }
                if (kept <= 0)
                {
                    // 极罕见（掉落表被别的 mod 改坏了）：用白名单兜底，总比给玩家一个空箱子强
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：" + id + " 连续三箱都是空的，改用白名单兜底");
                    FillCrateByWhitelist(crate, id);
                }
                if (PlaceInto(into, crate) || Place(crate))
                {
                    Debug.Log(Plugin.LogTag + " 开箱者：随机物资箱 " + id + " 已发放（箱内 " + kept + " 件"
                              + (into != null && crate.parentInventory == into ? "，已放进暗格" : "") + "）");
                    RemoveOwed(id);
                    if (ReadOwed().Count == 0) ModData.SetInt(CratePendingKey, 0);
                }
                else
                {
                    AddOwed(id);
                    ModData.SetInt(CratePendingKey, 1);
                }
            }
            catch (Exception e)
            {
                ModData.SetInt(CratePendingKey, 1);
                Debug.LogWarning(Plugin.LogTag + " 开箱者：发箱子失败 " + e.Message);
            }
        }

        /// <summary>
        /// 保留原版给箱子装的内容，只销毁 identifier 为空的假物品（会显示成「?」）。
        /// 返回清完之后剩下的件数。
        /// </summary>
        internal static int SanitizeCrate(GameItem crate)
        {
            if (crate == null) return 0;
            int kept = 0, dropped = 0;
            try
            {
                var inv = crate.contentWindow != null ? (crate.contentWindow.child as GameInventory) : null;
                if (inv == null || inv.childItems == null) return 0;
                // 先拷一份再删：边遍历边删会抛异常
                foreach (var it in new List<GameItem>(inv.childItems))
                {
                    if (it == null) continue;
                    string ident = null;
                    try { ident = it.identifier; } catch { }
                    if (string.IsNullOrEmpty(ident))
                    {
                        try { it.Destroy(); dropped++; } catch { }
                        continue;
                    }
                    kept++;
                }
                if (dropped > 0)
                {
                    Debug.Log(Plugin.LogTag + " 开箱者：" + crate.identifier + " 清掉 " + dropped
                              + " 件空 identifier 的假物品，留下 " + kept + " 件");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：清理箱子内容失败 " + e.Message);
            }
            return kept;
        }

        /// <summary>每天开门补发欠着的箱子（幂等；新稿可能是 1~2 个）。</summary>
        internal static void RetryPendingCrate()
        {
            try
            {
                if (!IsCurrent()) return;

                var owed = ReadOwed();
                if (owed.Count == 0)
                {
                    // 老存档兼容：0.9.37x 及以前只记了一个 int 标志
                    if (ModData.GetInt(CratePendingKey, 0) != 1) return;
                    string legacy = ModData.Get(CrateIdKey, null);
                    if (string.IsNullOrEmpty(legacy)) return;
                    owed.Add(legacy);
                }

                Debug.Log(Plugin.LogTag + " 开箱者：补发开局欠着的物资箱（" + string.Join(" / ", owed.ToArray()) + "）");
                foreach (var id in owed) GrantCrate(id);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：补发箱子失败 " + e.Message); }
        }

        /// <summary>
        /// 把物品真正放进世界：主物品栏 → EmporiumTryAdd（主栏/后仓/柜台）→ 后仓 → 柜台。
        /// identifier 为空的假物品（「?」占位）一律销毁，绝不放进世界。
        /// </summary>
        private static bool Place(GameItem item)
        {
            if (item == null) return false;
            string ident = null;
            try { ident = item.identifier; } catch { }
            if (string.IsNullOrEmpty(ident))
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：造出来的物品 identifier 为空，已丢弃（避免 ? 占位物品）");
                try { item.Destroy(); } catch { }
                return false;
            }
            try
            {
                ModHelper.MoveItemToInventory(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：放主物品栏失败 " + e.Message); }
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry != null) GraphUtils.EmporiumTryAdd(entry.invElement, item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：EmporiumTryAdd 失败 " + e.Message); }
            try
            {
                ModHelper.MoveItemToBackCounter(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：放后仓失败 " + e.Message); }
            try
            {
                ModHelper.MoveItemToFrontCounter(item);
                if (item.parentInventory != null) return true;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：放柜台失败 " + e.Message); }
            Debug.LogWarning(Plugin.LogTag + " 开箱者：物品放不下，等下次补发 " + item.identifier);
            return false;
        }

        /// <summary>
        /// 开局物资箱改为**白名单制**（owner 定稿）。
        ///
        /// 玩家反馈（v0.9.319）：开箱者开局背包里出现两个「?」占位物品，
        /// 日志 `Could not find GameItem identifier '' when attempting to create GameItem!` 上百次。
        /// 根因是箱子内容由原版战利品表滚出来 —— 别的 mod 改过表/表项为空时就会滚出空 id。
        ///
        /// 现在不再信原版掉落：箱子里的东西**全部由我们自己的白名单生成**：
        ///   · 先把箱子原有内容清空；
        ///   · 再从白名单里随机取 3 件（都是本体已注册的 id，已逐条核对）；
        ///   · 空 id / 塞不进去的直接丢弃。
        /// </summary>
        private static readonly Dictionary<string, string[]> CrateWhitelist =
            new Dictionary<string, string[]>
        {
            { "loot_crate_security", new[] { "metal_scanner", "blank_keycard", "sec_keycard", "flashlight", "stun_baton", "flashbang", "energy_credit" } },
            { "loot_crate_medical", new[] { "bandage_item", "hemostatic_bandage_item", "topical_bandage_item", "blood_bag", "blue_blood_bag", "phagimycin_pill", "oxycodone_pill_bottle", "firstaid_box" } },
            { "loot_crate_service", new[] { "toilet_paper", "paper_towel", "toothpaste", "plastic_bag", "wire", "energy_credit" } },
            { "loot_crate_engineering", new[] { "scrap_metal", "common_electronic", "metal_ingot", "flux_agent", "wire", "energy_credit", "welder" } },
            { "loot_crate_evidence", new[] { "blank_keycard", "sec_keycard", "metal_scanner", "magnifier", "energy_credit", "dossier" } },
        };

        internal const int CrateItemCount = 3;

        /// <summary>按白名单重填箱子内容（清空原有掉落）。</summary>
        internal static void FillCrateByWhitelist(GameItem crate, string crateId)
        {
            if (crate == null || string.IsNullOrEmpty(crateId)) return;
            try
            {
                // ① 清空原版滚出来的内容（含可能存在的空 id 假物品）
                int removed = 0;
                var old = GraphUtils.FindAllChildrenType<GameItem>(crate);
                if (old != null)
                {
                    foreach (var it in old)
                    {
                        if (it == null || ReferenceEquals(it, crate)) continue;
                        try { it.Destroy(); removed++; } catch { }
                    }
                }

                string[] pool;
                if (!CrateWhitelist.TryGetValue(crateId, out pool) || pool == null || pool.Length == 0)
                {
                    pool = CrateWhitelist["loot_crate_service"];
                }

                // ② 填装前必须松开箱子内容格的「拒收」回调：
                //    LockHelper.LockUpContainer 给锁着的箱子设了 mayInventoryAddItemFunc = false，
                //    不放开的话一件都塞不进去（玩家反馈「用卡打开里面是空的」）。
                GameInventory inner = null;
                Func<GameItem, GameInventory, bool> savedAdd = null;
                try
                {
                    var cw = crate.contentWindow;
                    inner = (cw != null ? (cw.child as GameInventory) : null)
                            ?? (cw != null ? (cw.childElement as GameInventory) : null);
                    if (inner != null)
                    {
                        savedAdd = inner.mayInventoryAddItemFunc;
                        inner.mayInventoryAddItemFunc = (GameItem _i, GameInventory _g) => true;
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：解箱子上锁失败 " + e.Message); }

                // ③ 白名单随机取，不重复
                var bag = new List<string>(pool);
                int added = 0;
                int guard = 0;
                try
                {
                    while (added < CrateItemCount && bag.Count > 0 && guard++ < 20)
                    {
                        int pick = Mathf.Clamp(UnityEngine.Random.Range(0, bag.Count), 0, bag.Count - 1);
                        string id = bag[pick];
                        bag.RemoveAt(pick);

                        var item = ModHelper.SpawnItem(id);
                        string ident = null;
                        try { ident = item != null ? item.identifier : null; } catch { }
                        if (item == null || string.IsNullOrEmpty(ident))
                        {
                            if (item != null) { try { item.Destroy(); } catch { } }
                            Debug.LogWarning(Plugin.LogTag + " 开箱者：白名单物品造不出来 " + id);
                            continue;
                        }
                        // TryAcceptAll 返回「没放进去的数量」：0 = 成功（以前写成 <= 0，装成功反而被销毁）
                        if (GraphUtils.TryAcceptAll(crate, item) > 0 || item.parentInventory == null)
                        {
                            try { item.Destroy(); } catch { }
                            Debug.LogWarning(Plugin.LogTag + " 开箱者：白名单物品塞不进箱子 " + id);
                            continue;
                        }
                        added++;
                    }
                }
                finally
                {
                    // 还原「锁着的箱子拒收」并重新上锁（给新内容打 ITEM_BEHIND_LOCK_TAG、窗口保持隐藏）
                    try { if (inner != null) inner.mayInventoryAddItemFunc = savedAdd; } catch { }
                    try { LockHelper.LockUpContainer(crate); } catch { }
                }

                Debug.Log(Plugin.LogTag + " 开箱者：" + crateId + " 白名单重填 —— 清掉原掉落 " + removed
                          + " 件，装入 " + added + " 件");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：白名单重填失败 " + e.Message); }
        }

        /// <summary>
        /// 修已经生成出来的**空箱子**（0.9.333 及以前开箱者开局那个箱子是空的，存档里已经是空箱子）。
        /// 只补「仍然处于锁定状态、内容格一件都没有」的箱子 —— 已经开过的箱子不碰，避免白送内容。
        /// </summary>
        internal static void RepairEmptyCrates(string reason)
        {
            try
            {
                if (!IsCurrent()) return;
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int fixedCount = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    string crateId = null;
                    bool locked = false;
                    try
                    {
                        if (item.IsTag("LOOT_CRATE_ID_STRING"))
                            crateId = item.GetTagReadonly("LOOT_CRATE_ID_STRING").GetString();
                    }
                    catch { }
                    if (string.IsNullOrEmpty(crateId)) continue;
                    try
                    {
                        locked = item.IsTag("LOCKED_CONTAINER_TAG")
                                 && item.GetTagReadonly("LOCK_STATUS").GetBool();
                    }
                    catch { }
                    if (!locked) continue;                       // 开过的箱子不动
                    int kids = 0;
                    try
                    {
                        var inv = item.contentWindow != null ? (item.contentWindow.child as GameInventory) : null;
                        if (inv != null && inv.childItems != null) kids = inv.childItems.Count;
                    }
                    catch { }
                    if (kids > 0) continue;                      // 里面有东西，不动
                    FillCrateByWhitelist(item, crateId);
                    fixedCount++;
                }
                if (fixedCount > 0)
                    Debug.Log(Plugin.LogTag + " 开箱者：补装满箱 " + fixedCount + " 个（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：补装箱子失败 " + e.Message); }
        }

        private static string Pick(string[] pool)
        {
            if (pool == null || pool.Length == 0) return null;
            return pool[Mathf.Clamp(UnityEngine.Random.Range(0, pool.Length), 0, pool.Length - 1)];
        }

        /// <summary>
        /// 破旧的密码解序器 + 一块电池（照原版 CreateOldGunPrinter 的顺序）。
        ///
        /// ⚠ owner 定稿（0.9.349）：**机器里不放芯片** —— 芯片是开局单独发的那一块，
        /// 类型和随机物资箱对应。玩家自己把芯片塞进解序器再刻卡。
        /// </summary>
        private static GameItem BuildMachine()
        {
            try
            {
                var machine = DirectoryMaster.Item(MachineId);
                if (machine == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：造不出 " + MachineId);
                    return null;
                }

                try { ItemFeatureHelper.SetShabby(machine); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开箱者：破旧标记失败 " + e.Message); }

                // 电池（机器要电才能刻卡）——塞不进机器就退到物品栏，别把物品弄丢
                var cell = ModHelper.SpawnItem(EnergyCellId);
                if (cell != null && GraphUtils.TryAcceptAll(machine, cell) != 0)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开箱者：电池塞不进刻印机，改放物品栏");
                    if (cell.parentInventory == null) Grant(cell);
                }

                Debug.Log(Plugin.LogTag + " 开箱者：破旧刻印机已配好（芯片不入机，随开局单独发）");
                return machine;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：造刻印机失败 " + e.Message);
                return null;
            }
        }

        private static GameItem GrantItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            try
            {
                var item = ModHelper.SpawnItem(itemId);
                Grant(item);
                return item;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：发 " + itemId + " 失败 " + e.Message);
                return null;
            }
        }

        /// <summary>发一件到指定容器里（放不进/没有容器就退回正常摆放）。</summary>
        private static void GrantItemInto(GameInventory into, string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return;
            try
            {
                var item = ModHelper.SpawnItem(itemId);
                if (item == null) return;
                if (PlaceInto(into, item)) return;
                Grant(item);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：往容器里发 " + itemId + " 失败 " + e.Message);
            }
        }

        /// <summary>
        /// 走私者暗格（改进）的内部背包。
        /// 反编译 `ShipSystemDirectory.SmugglerBayMod()`（`ShipSystemDirectory.cs:250-273`）：
        /// `DirectoryUtils.CreateInventoryWindow(8, 8)` 造窗口 + 8×8 背包，`SetContentWindow(item)` 挂到物品上，
        /// 所以内部背包就是 `item.contentWindow.child`（和原版 `LockHelper` / `PreBuiltItemHelper` 同一套取法）。
        /// </summary>
        private static GameInventory BayInventory(GameItem bay)
        {
            try
            {
                if (bay == null || bay.contentWindow == null) return null;
                return bay.contentWindow.child as GameInventory;
            }
            catch { return null; }
        }

        /// <summary>放进指定背包；成功返回 true（`TryAcceptAll` 语义：返回没放进去的件数，0 = 全放进去）。</summary>
        private static bool PlaceInto(GameInventory into, GameItem item)
        {
            if (into == null || item == null) return false;
            try
            {
                int left = GraphUtils.TryAcceptAll(into, item);
                if (left == 0 && item.parentInventory != null) return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：塞进容器失败 " + e.Message);
            }
            return false;
        }

        private static void Grant(GameItem item)
        {
            if (item == null)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：SpawnItem 返回 null");
                return;
            }
            Place(item);
        }

        // ---------------------------------------------------------------- 「任何卖家更有可能向你出手箱子」

        /// <summary>
        /// owner 新稿最后一条：**任何卖家**更有可能向你出手物资箱。
        ///
        /// 原版口径（反编译 `StoreClientList.cs:2146-2193`）：只有**小偷**（`CreateThief`）的货里可能带箱子 ——
        /// 解锁了「可靠黑市」(BM_RELIABLE) 时必带一个，否则只有 `30% × 黑市声望系数` 的概率。
        /// 其它卖家（拾荒者 `CreateScavCrate` 之类）也有自己的池，但多数压根不带箱子。
        ///
        /// 我们的做法：不管哪个卖家，**第一次往柜台上摆货时掷一次**，
        /// 命中就额外塞一个随机类型的物资箱（和原版一样 `isOwend:false, isStolen:true`）。
        /// 这样「任何卖家」都覆盖到了，也不用逐个去改十几种卖家的库存生成函数。
        /// </summary>
        /// <summary>
        /// owner 定稿（2026-12-11）的出货概率：
        ///   · **普通买家 2%**（固定）；
        ///   · **小偷 / 食物窃贼 / 扒手（劫匪这一类）/ 革命军 5%**。
        /// 「普通买家」= 其它所有会往柜台上摆货卖给你的客人。
        /// </summary>
        internal const int SellerCrateChanceNormal = 2;
        internal const int SellerCrateChanceShady = 5;

        /// <summary>走 5% 那一档的客人（按 id 精确匹配，见反编译 StoreClientListDict.cs）。</summary>
        private static readonly string[] ShadyClientIds =
        {
            "thief",                     // 小偷
            "pettyThief",                // 扒手
            "foodThief",                 // 食物窃贼
            "criminalBuyerThief",        // 劫匪这一类（会抢东西的买家）
            "revRaider",                 // 革命军游击队
            "revQuartermaster",          // 革命军军需官
            "revolutionaryBuyer",        // 革命军买家
            "revSupplyBuyerTrailer",     // 革命军补给买家
        };

        private static int CrateChanceFor(string clientId)
        {
            if (string.IsNullOrEmpty(clientId)) return SellerCrateChanceNormal;
            foreach (var id in ShadyClientIds)
            {
                if (id == clientId) return SellerCrateChanceShady;
            }
            return SellerCrateChanceNormal;
        }

        private static bool _rollingCrate;
        private static StoreClient _rolledForClient;

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryAddDirectSellingItemToTable),
            new[] { typeof(GameItem), typeof(bool), typeof(bool), typeof(bool), typeof(int) })]
        internal static class SellerCratePatch
        {
            private static void Postfix(GameItem gameItem) { MaybeOfferCrate(gameItem); }
        }

        private static void MaybeOfferCrate(GameItem item)
        {
            if (!IsCurrent() || _rollingCrate || item == null) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                var client = store.currentClientInstance != null
                    ? store.currentClientInstance.GetClientBlueprint() : null;
                if (client == null) return;

                // 只对「卖家」（他卖给我们）生效
                var intent = store.GetCurrentClientIntent();
                if (intent != StoreClient.ClientIntent.SELL && intent != StoreClient.ClientIntent.SELLNBUY) return;

                // 这位卖家已经掷过了（每个 StoreClient 实例 = 一次到访）
                if (ReferenceEquals(_rolledForClient, client)) return;
                _rolledForClient = client;

                // 本身已经带箱子的卖家不再叠（原版小偷那条路已经给过）
                try { if (item.IsTag("LOOT_CRATE_ID_STRING")) return; } catch { }

                if (!RNG.Roll(CrateChanceFor(client.identifier))) return;

                var crate = RandomLootCrate();
                if (crate == null) return;

                _rollingCrate = true;
                try
                {
                    store.AddDirectSellingItemToTable(crate, false, true);   // 和原版偷货箱子同口径
                    Debug.Log(Plugin.LogTag + " 开箱者：卖家 " + (client.identifier ?? "?")
                              + " 额外出手一个物资箱 " + crate.identifier
                              + "（" + CrateChanceFor(client.identifier) + "% 判定命中）");
                }
                finally { _rollingCrate = false; }
            }
            catch (Exception e)
            {
                _rollingCrate = false;
                Debug.LogWarning(Plugin.LogTag + " 开箱者：卖家箱子判定失败 " + e.Message);
            }
        }

        /// <summary>随机造一个物资箱（原版工厂；`loot_crate_*` 不在任何 ItemDirectory 里，只能走这些函数）。</summary>
        private static GameItem RandomLootCrate()
        {
            try
            {
                switch (Mathf.Clamp(UnityEngine.Random.Range(0, LootCrates.Length), 0, LootCrates.Length - 1))
                {
                    case 0: return PreBuiltItemHelper.LootCrateSecurity();
                    case 1: return PreBuiltItemHelper.LootCrateMedical();
                    case 2: return PreBuiltItemHelper.LootCrateService();
                    case 3: return PreBuiltItemHelper.LootCrateEngineering();
                    default: return PreBuiltItemHelper.LootCrateEvidence();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开箱者：造随机箱子失败 " + e.Message);
                return null;
            }
        }
    }
}
