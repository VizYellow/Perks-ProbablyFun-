using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 水管水培 = **水培机代码改出来的东西**（owner 2026-11-18 定稿）：
    /// 一张纸条多个槽，纸条本身就是那台机器。
    ///
    /// 这一份是 `MachineHydroponic` / `HydroponicHelper.ContinueGrowing` 的**移植版**，改动点只有四处：
    ///   ① 种子槽从「一格」改成「一张纸条 N 格」——原版 `GetInputSlot(machine).childItem` 只能装一颗，
    ///      这里把那一句换成「当前正在结算的那一颗」；`GetOutputSlot(machine)` 仍然指向纸条的第 4 号面板
    ///      （我们的产出斗），所以**原版 `FinishGrowing` 可以照用**，产出直接进玩家看到的产出斗；
    ///   ② 功率 0：`MachineryHelper.InitMachinery(note, 0)`，不走 `TryDrawCyclePower`；
    ///   ③ 不灌水：`CanWater` 恒真、`HandleWaterConsumption` 不调、`HandleNutriment` 不调
    ///      （原版这两步都要读机器水槽，水槽空着本来也会直接 return）；
    ///   ④ 按水质扣血：原版 `HandleContaminant` 读水槽分项污染，我们没水 → 改成按当天水龙头水质、
    ///      用原版那张分档表算（`HydroponicHelper.HandleContaminant`）。
    ///
    /// 其余全部照抄原版：`plant.onGrowTick` → `RunGrowTickHooks` → 进度 +8 → 熟了就 `FinishGrowing`，
    /// 多年生走 `StartNextFruitingCycle`，一年生走「解除取出限制 → Destroy」。
    ///
    /// 谁在调用它：纸条被打了机器标签并注册了 `onCycleEndSlotItemFunc`，
    /// 游戏每晚的全局扫描（`PlayerStore.FindAllItem()` → `onCycleEndSlotItemFunc?.Invoke`）会自己调它，
    /// 我们**不再手动推进**。
    /// </summary>
    internal static class HydroMachineCode
    {
        internal const string OurNoteMachineTag = "DSP_HYDRO_NOTE_MACHINE";

        /// <summary>
        /// 收成探针（原版 `PlantHarvest.Deliver` 的**后置结果**）。
        /// `item.parentInventory != null` = 真的交付成功了：可能是进了我们的产出斗，也可能是
        /// 产出斗满时被原版溢出到店铺库存（`PlantHarvest.cs:148-155`）。两种都算「有产出」。
        /// 只数产出斗件数会漏掉溢出那条路径 —— 件数前后不变 → 被误判成「没产出」→ 兜底再发一件 = 白送。
        /// </summary>
        private static int s_deliverPlaced;
        private static int s_deliverOrphaned;

        /// <summary>放开 / 关闭「产出斗收件过滤」的常驻委托（赋值型字段，不要每次 Combine 新 lambda）。</summary>
        private static readonly Func<GameItem, GameInventory, bool> AllowAddFunc =
            (GameItem _item, GameInventory _inv) => true;
        private static readonly Func<GameItem, GameInventory, bool> DenyAddFunc =
            (GameItem _item, GameInventory _inv) => false;

        /// <summary>这张纸条是不是「水培机本体」。</summary>
        internal static bool IsNoteMachine(GameItem note)
        {
            try { return note != null && note.IsTag(OurNoteMachineTag); } catch { return false; }
        }

        /// <summary>把一张纸条变成「水培机本体」。</summary>
        internal static void MakeMachine(GameItem note, string reason)
        {
            if (note == null) return;
            try
            {
                try { note.EnableTag("CONTAINER_TAG"); } catch { }
                try { note.EnableTag(OurNoteMachineTag); } catch { }
                // ⚠ 2026-11-18 owner：「悬停不要显示『作业速度 / 状态：就绪』」——
                //   那两行是原版机器工具提示，只要纸条带 `HYDROPONIC_MACHINE_TAG` /
                //   `PROGRESS_TYPE_MACHINE_TAG`（`InitMachinery` + `InitProgressTypeMachine` 会加）就会显示。
                //   我们的生长/收获是自己驱动的，原版伤害函数也只需要「关联 id + 水槽」，
                //   所以**不打任何机器标签**，并把老存档里已经打上的摘掉。
                try { if (note.IsTag("STANDARD_MACHINE_TAG")) note.DisableTag("STANDARD_MACHINE_TAG"); } catch { }
                try { if (note.IsTag("HYDROPONIC_MACHINE_TAG")) note.DisableTag("HYDROPONIC_MACHINE_TAG"); } catch { }
                try { if (note.IsTag("PROGRESS_TYPE_MACHINE_TAG")) note.DisableTag("PROGRESS_TYPE_MACHINE_TAG"); } catch { }
                try { if (note.IsTag("PROGRESS_TYPE_DEFAULT_TOOLTIP")) note.DisableTag("PROGRESS_TYPE_DEFAULT_TOOLTIP"); } catch { }
                // ⚠ 2026-11-19（玩家「兲神下饭」「新青年」）：纸条的 1 号面板是**产出斗**（不是原版的模组栏），
                //   一旦被打 `LOCKED_WORKING_TAG`（原版 `StartGrowCycle` 的 `LockModuleInv`），`LockInv()` 会把
                //   产出斗「插入 + 取出」双锁 → 果实被锁在产出斗里拿不出来。老档这个标签已持久化，读档时
                //   `MachineHelper.OnLoad` 会重新锁一次。这里**无条件**摘掉 + 解锁（纸条从不该锁，锁了就是 bug）。
                try { MachineHelper.UnlockModuleInv(note); } catch { }
                // 机器要「归玩家所有」才会被 `PlayerStore.FindAllItem(isOwn: true)` 扫到
                try { GeneralHelper.SetItemOwned(note, true); } catch { }
                Debug.Log(Plugin.LogTag + " 水管水培：纸条已注册为水培机本体（功率 0、不灌水，每晚由游戏全局扫描驱动）（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：把纸条注册成机器失败 " + e.GetType().Name + "：" + e.Message);
            }
        }

        /// <summary>把「当前这组槽 + 产出斗」绑到纸条的每晚回调上（读档还原出来的纸条也走这里）。</summary>
        internal static void BindNightCallback(GameItem note, List<GameSlotInventory> slots, GameGridInventory output)
        {
            if (note == null || slots == null || output == null) return;
            try
            {
                var fixedSlots = new List<GameSlotInventory>(slots);
                var fixedOut = output;
                note.onCycleEndSlotItemFunc = (GameItem cur, GameInventory parent, SlotMarker marker) =>
                {
                    try { RunNight(cur, fixedSlots, fixedOut, "全局扫描"); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：全局扫描结算异常 " + e.Message); }
                };
                Debug.Log(Plugin.LogTag + " 水管水培：纸条的每晚回调已绑定（槽 " + slots.Count + " 个）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：绑定每晚回调失败 " + e.Message);
            }
        }

        /// <summary>
        /// 一台机器（= 一张纸条）跑一晚，把所有种子槽都推进一遍。
        /// `slots` 是纸条窗口里的 N 个种子槽，`output` 是第 4 号面板的产出斗。
        /// </summary>
        internal static void RunNight(GameItem note, List<GameSlotInventory> slots, GameGridInventory output, string reason)
        {
            if (note == null || slots == null) return;
            int done = 0, harvested = 0;
            // ⚠ 每晚兜底解锁：产出斗绝不能处于 LockInv 状态（否则果实被锁住拿不出来）。
            //   `MakeMachine` 每天会解锁一次，这里再补一道，防止任何原版路径（读档 OnLoad 重锁等）漏掉。
            try { if (output != null) output.UnlockInv(); } catch { }
            try { if (note != null && note.IsTag("LOCKED_WORKING_TAG")) note.DisableTag("LOCKED_WORKING_TAG"); } catch { }
            try
            {
                for (int slotIndex = 0; slotIndex < slots.Count; slotIndex++)
                {
                    var slot = slots[slotIndex];
                    if (slot == null) continue;
                    var seed = slot.childItem;
                    if (seed == null) continue;
                    bool isSeed = false;
                    try { isSeed = seed.IsTag("SEED"); } catch { }
                    if (!isSeed) continue;

                    try
                    {
                        if (GrowOneCycle(note, seed, slot, output)) done++;
                        else continue;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：槽结算失败 " + e.GetType().Name + "：" + e.Message);
                        continue;
                    }

                    // 结算完看结果：种子还在 = 继续长 / 多年生；不在 = 被收掉
                    bool alive = false;
                    try { alive = slot.childItem != null; } catch { }
                    if (!alive)
                    {
                        harvested++;
                        // 兼容 Pen 便利性优化的「水培自动补种」：它的钩子挂在原版 `GrowOneCycle` 上，
                        // 我们是移植版不再调它，所以在这里按同一口径补一次（开关读 Pen 的设置）。
                        try { HydroQuestion.AutoReplantSlot(slotIndex); } catch { }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：本机一夜结算失败 " + e.GetType().Name + "：" + e.Message);
            }
            if (done > 0)
            {
                Debug.Log(Plugin.LogTag + " 水管水培：纸条机器结算完成（" + reason + "）—— 推进 " + done
                          + " 槽，收成 " + harvested + " 槽，产出斗 " + CountOf(output) + " 件");
            }
        }

        /// <summary>
        /// 移植自 `HydroponicHelper.ContinueGrowing`（HydroponicHelper.cs:274-311）+ `MachineHydroponic.GrowOneCycle`
        /// （MachineHydroponic.cs:115-121）。差别见类注释的 ①③④。
        /// </summary>
        private static bool GrowOneCycle(GameItem machine, GameItem seed, GameSlotInventory slot, GameGridInventory output)
        {
            if (seed == null) return false;
            // owner 2026-11-20：水龙头没解锁就不推进生长（可以种，但不长）。
            if (!HydroQuestion.WaterAccessible()) { HydroQuestion.WarnNoWaterOnce("机器结算"); return false; }

            // 首次：照原版 `StartGrowing`（写 GROWING_TAG / 进度 / 血量 / 关联机器 id / 锁模组栏）
            if (!seed.IsTag("GROWING_TAG"))
            {
                StartGrowingPort(machine, seed);
                HydroQuestion.ApplyGrowingPrefixForMachine(seed);
                Debug.Log(Plugin.LogTag + " 水管水培：开始生长（原版 StartGrowing）" + seed.identifier
                          + "，总量 " + HydroponicHelper.GetRequiredProgress(seed));
            }
            else
            {
                // 老档迁移：把关联机器补成这张纸条（只改 id，不动进度）
                int assoc = 0, mid = 0;
                try { assoc = seed.GetTagReadonly("ASSOCIATED_HYDROPONIC_ID").GetInt(); } catch { }
                try { mid = machine.GetUniqueID(); } catch { }
                if (assoc != mid && mid != 0)
                {
                    seed.ModifyTag("ASSOCIATED_HYDROPONIC_ID", st => st.Enable().SetInt(mid));
                    Debug.Log(Plugin.LogTag + " 水管水培：老档迁移 —— " + seed.identifier + " 的关联机器 "
                              + assoc + " → " + mid + "（进度保持 " + ProgressOf(seed) + "）");
                }
            }

            int cur = 0, max = 1;
            try { cur = seed.GetTagReadonly("GROWING_PROGRESS").GetInt(); } catch { }
            try { max = Mathf.Max(1, seed.GetTagReadonly("REQUIRED_PROGRESS").GetInt()); } catch { }

            int speed = MachineHydroponic.BASE_PROCESSING_SPEED;   // 原版基础档 8；我们没有模组加速
            try { speed = Mathf.Max(1, MachineHydroponic.BASE_PROCESSING_SPEED); } catch { }

            // ── 原版：每个 tick 跑一次 `HandleNutriment` + `HandleContaminant`（HydroponicHelper.cs:278-282）──
            // 不灌水：养分那一步原版就要读水槽（空 → return），这里直接跳过；
            // 污染改成「按当天水龙头水质」由 `HydroponicHelper.HandleContaminant` 统一结算一次（口径同旧路径）。
            try
            {
                // 植物定义自己的钩子（原版 HydroponicHelper.cs:285）
                var plantDef = HydroponicHelper.GetPlant(seed);
                if (plantDef != null && plantDef.onGrowTick != null) plantDef.onGrowTick(seed, machine);

                // 基因 tick 钩子（原版 HydroponicHelper.cs:286 `RunGrowTickHooks`）；逐条 try 免得一条坏掉吞掉后面的
                foreach (var (trait, rank) in PlantGeneticsHelper.GetTraits(seed))
                {
                    if (trait?.onGrowTick == null) continue;
                    try { trait.onGrowTick(seed, machine, rank); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：growTick 钩子失败 " + trait.id + " " + e.Message); }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：生长钩子失败 " + e.Message); }

            // ── 伤害：污染物复用原版 `HandleContaminant`，但**一晚只结算 1 次** ──
            // 水槽里是我们每晚补的一瓶「当天的水」（`AddWater(..., useRange:true, 今天纯度, 今天纯度)`，
            // 和原版水龙头取水一字不差），于是原版这步能直接跑：
            //   HandleContaminant→ 6 种污染物分项查原版分档表、乘种子抗性/污染影响
            // ⚠ owner 2026-11-19 定稿：**不再判矿物**（HandleNutriment）——我们「不灌水」的水培
            //   只灌原版水龙头净水、玩家无法补矿物，而蘑菇/咖啡豆矿物需求高达 250、净水才 ~167，
            //   会被判「矿物不足」每 tick -100 直接饿死（旧版「矿物不模拟、明确不扣不减」的口径）。
            //   所以矿物这条不跑，污染物照旧按原版。
            // ⚠ owner 2026-11-20 定稿：原版 `HandleContaminant` 是「每个 tick 一次、一晚 8 次」，
            //   而水管强制灌 80~91.5% 脏水、没得净化，8 次会把血量一晚打穿到 1%（钳 100）。
            //   改回**一晚 1 次**（≈1900/晚 ≈ 20% 血量），回到设计稿 0.9.407 的
            //   「锈水种完剩 40~70% 健康」。生长进度仍是 +8，与扣血解耦。
            try { HydroQuestion.RefillWaterForVanillaChecks("机器结算"); } catch { }
            try { HydroponicHelper.HandleContaminant(seed); } catch { }
            // owner 定稿：污染物只降档、不杀植物 → 血量钳在 1%（100）
            try
            {
                int hp = seed.GetTagReadonly("PLANT_HEALTH_INT").GetInt();
                if (hp < 100) seed.ModifyTag("PLANT_HEALTH_INT", st => st.Enable().SetInt(100));
            }
            catch { }

            int next = Math.Min(cur + speed, max);
            try { seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(next)); } catch { }
            if (next < max)
            {
                Debug.Log(Plugin.LogTag + " 水管水培：" + seed.identifier + " " + next + "/" + max);
                return true;
            }

            // ── 熟了：原版 `FinishGrowing`（靠 ASSOCIATED_HYDROPONIC_ID 找机器，产出写进机器的 4 号面板）──
            bool delivered = false;
            int beforeCount = 0;
            int afterCount = 0;
            try
            {
                beforeCount = CountOf(output);
                HarvestInto(machine, seed, output);       // 移植自 `HydroponicHelper.FinishGrowing`
                afterCount = CountOf(output);
                delivered = afterCount != beforeCount;
                Debug.Log(Plugin.LogTag + " 水管水培：收成 → 产出斗 " + beforeCount + "→" + afterCount
                          + "（" + (delivered ? "有产出" : "疑似没产出") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：FinishGrowing 失败 " + e.GetType().Name + "：" + e.Message);
            }

            // ⚠ 2026-11-27（问题清单 #23「种子消失 + 没有作物」）——**必须在 Destroy 种子之前**判产出：
            //   以前这一段根本没有「没产出」分支，一年生照样走下面的 `seed.Destroy()`（:282），
            //   于是玩家看到的正是「种子没了、产出斗也空」。
            //   现在：没产出 → `GROWING_PROGRESS` 回退到 max-1 保留种子、打 warning、return true（绝不 Destroy）。
            //   （产出判据这里仍用件数；满仓溢出到店铺库存那种「件数不变」的边角，要按 owner 口径改成
            //     `PlantHarvest.Deliver` 的 postfix 判 `item.parentInventory != null`，见回报里的待办。）
            if (!delivered)
            {
                int need = 1;
                try { need = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed)); } catch { }
                try { seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(Math.Max(0, need - 1))); } catch { }
                Debug.LogWarning(Plugin.LogTag + " 水管水培：槽里那颗 " + seed.identifier
                                 + " 收成没有落地产出斗（" + beforeCount + "→" + afterCount
                                 + "），已回退进度到 " + Math.Max(0, need - 1) + " 并**保留种子**");
                return true;
            }

            // 多年生：种子留在槽里进入下一轮。⚠ 不能调原版 `StartNextFruitingCycle` ——
            //   它内部 `StartGrowCycle` 会 `MachineHelper.LockModuleInv(机器)`：给纸条打上
            //   `LOCKED_WORKING_TAG` 并 `LockInv()` 锁掉 1 号面板（产出斗，插入 + 取出双锁）。
            //   后果（玩家「兲神下饭」2026-11-19）：整张纸条「已锁定 / 机械正在运行 / 拿不出」，
            //   后续收成也塞不进被锁的产出斗 → 兜底弹到主物品栏。这里照原版只写种子标签、不锁机器。
            bool perennial = false;
            try { perennial = HydroponicHelper.IsPerennial(seed); } catch { }
            if (perennial)
            {
                try
                {
                    int hp = 100;
                    try { hp = Math.Max(1, HydroponicHelper.GetStartingHealthPercent(seed)) * 100; } catch { }
                    seed.ModifyTag("PERENNIAL_ESTABLISHED_INT", st => st.Enable().SetInt(1));
                    seed.ModifyTag("PLANT_HEALTH_INT", st => st.Enable().SetInt(hp));
                    int nextRequired = 1;
                    try { nextRequired = Math.Max(1, HydroponicHelper.GetRequiredProgress(seed)); } catch { }
                    seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(0));
                    seed.ModifyTag("REQUIRED_PROGRESS", st => st.Enable().SetInt(nextRequired));
                    seed.ModifyTag("PROGRESS_ITEM_TARGET_TAG", st => st.Enable().SetInt(nextRequired));
                    Debug.Log(Plugin.LogTag + " 水管水培：多年生 " + seed.identifier + " 进入下一轮，总量 " + nextRequired);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：多年生重置失败 " + e.Message); }
                return true;
            }

            // 一年生：照原版顺序「解除取出限制 → Destroy」（HydroponicHelper.cs:306-310）
            try { seed.mayInventoryRemoveItemFunc = (GameItem _i, GameInventory _g) => true; } catch { }
            bool consumed = false;
            try
            {
                seed.Destroy();
                consumed = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：销毁种子失败 " + e.GetType().Name + "：" + e.Message);
            }
            if (!consumed)
            {
                try { ModHelper.MoveItemToTrash(seed); } catch { }
            }

            // 2026-11-27：`!delivered` 的兜底已在上面（Destroy 之前）处理，这里只剩成功分支。
            return true;
        }

        // ---------------------------------------------------------------- 让原版工具提示/产量在「纸条机器」上安全

        /// <summary>
        /// 原版 `MachineHydroponic.GetWaterSlot(机器)` 是 `(GameSlotInventory)GetBodyStorage(机器, 2)`
        /// —— 我们的纸条没有第 2 号面板（多了会把窗口撑开），水槽挂在种子网格的隐藏格里。
        /// 这里对这纸条直接返回我们自己那个水槽，原版 `GetWaterSlotItem` 与
        /// `HandleNutriment` / `HandleContaminant` 就能照旧工作（完全复用原版判定）。
        /// </summary>
        [HarmonyPatch(typeof(MachineHydroponic), nameof(MachineHydroponic.GetWaterSlot))]
        internal static class WaterSlotPatch
        {
            private static bool Prefix(GameItem hydroponic, ref GameSlotInventory __result)
            {
                try
                {
                    if (!IsNoteMachine(hydroponic)) return true;
                    var slot = HydroQuestion.OurWaterSlot;
                    if (slot == null) return true;
                    __result = slot;
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 悬停种子时的「状态：…」：原版 `GetGrowStatus` 会去索引电池/水槽（我们的窗口没有这两格），
        /// 一抛异常整块工具提示就没了（玩家「混沌跑男」2026-11-18：生长期间悬停没有详情）。
        /// 是我们的纸条就直接给原版的「生长中」文案。
        /// </summary>
        [HarmonyPatch(typeof(MachineHydroponic), nameof(MachineHydroponic.GetGrowStatus))]
        internal static class GrowStatusPatch
        {
            private static bool Prefix(GameItem hydroponic, ref string __result)
            {
                try
                {
                    if (!IsNoteMachine(hydroponic)) return true;
                    __result = LocHelper.GetLocalizedMechanic("mech_hydroponic_status_growing");
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 产量：原版 `GetHarvestCount` 会用 `GetBodyStorage(machine,1)` 当模组栏算加成，
        /// 而我们的 1 号面板是产出斗（类型正好也是 GridInventory）→ 产出斗里的东西会被当模组，产量虚增。
        /// 是我们的纸条就按基础产量算（纸条没有模组栏）。
        /// </summary>
        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.GetHarvestCount))]
        internal static class HarvestCountPatch
        {
            private static bool Prefix(GameItem seed, ref int __result)
            {
                try
                {
                    if (seed == null) return true;
                    GameItem machine = null;
                    try { machine = HydroponicHelper.GetAssociatedHydroponic(seed); } catch { }
                    if (!IsNoteMachine(machine)) return true;
                    __result = Mathf.Max(1, HydroponicHelper.GetBaseHarvestQuantity(seed));
                    return false;
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 移植自 `HydroponicHelper.StartGrowing`（:229-253）+ `StartGrowCycle`（:255-272）。
        /// 只写标签，**不碰机器部件**（原版那两句会去索引模块栏，我们纸条上没有模块栏，
        /// 一索引就锁到产出斗上 —— 见方法注释）。
        /// </summary>
        private static void StartGrowingPort(GameItem machine, GameItem seed)
        {
            seed.EnableTag("GROWING_TAG");
            seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(0));
            seed.ModifyTag("PLANT_HEALTH_INT", st => st.Enable().SetInt(HydroponicHelper.GetStartingHealthPercent(seed) * 100));
            int mid = 0;
            try { mid = machine.GetUniqueID(); } catch { }
            seed.ModifyTag("ASSOCIATED_HYDROPONIC_ID", st => st.Enable().SetInt(mid));
            bool perennial = false;
            try { perennial = HydroponicHelper.IsPerennial(seed); } catch { }
            if (perennial) seed.ModifyTag("PERENNIAL_ESTABLISHED_INT", st => st.Enable().SetInt(0));

            int required = 1;
            try { required = Mathf.Max(1, HydroponicHelper.GetRequiredProgress(seed)); } catch { }
            seed.ModifyTag("REQUIRED_PROGRESS", st => st.Enable().SetInt(required));
            seed.ModifyTag("PROGRESS_ITEM_TARGET_TAG", st => st.Enable().SetInt(required));
            seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(0));

            // 原版 StartGrowing 末尾（HydroponicHelper.cs:252）
            try { PlantGeneticsHelper.RunStartGrowingHooks(seed); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：开始生长钩子失败 " + e.Message); }
        }

        /// <summary>
        /// 移植自 `HydroponicHelper.FinishGrowing`（HydroponicHelper.cs:313-355）：
        /// 组一个 `PlantHarvestContext` 调 `plant.onHarvest` / `PlantHarvest.DefaultHarvest`，
        /// 产出直接写进**我们这张纸条的第 4 号面板（产出斗）**，不经过机器窗口查找。
        /// </summary>
        private static void HarvestInto(GameItem machine, GameItem seed, GameGridInventory output)
        {
            var plant = HydroponicHelper.GetPlant(seed);
            if (plant == null) return;
            var ctx = new PlantHarvestContext
            {
                plant = plant,
                seed = seed,
                hydroponic = machine,
                output = output,
                modules = new List<GameItem>(),
                health = HydroponicHelper.GetHealthPercent(seed),
                harvestCount = Math.Max(1, HydroponicHelper.GetHarvestCount(seed)),
            };
            bool was = PlantHarvest.isHarvesting;
            // ⚠ 原版同款：收成前后临时放开机器产出格的收件过滤（HydroponicHelper.cs:297-299）。
            //   我们的产出斗平时是 `mayInventoryAddItemFunc = false`（不让玩家随手丢东西），
            //   不放开的话 `TryAcceptAll` 会失败，原版 `Deliver` 的兜底就把收成扔进店里主物品栏。
            try { output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => true; } catch { }
            try
            {
                PlantHarvest.isHarvesting = true;
                if (plant.onHarvest != null) plant.onHarvest(ctx);
                else PlantHarvest.DefaultHarvest(ctx);
            }
            finally
            {
                PlantHarvest.isHarvesting = was;
                try { output.mayInventoryAddItemFunc = (GameItem _1, GameInventory _2) => false; } catch { }
            }
        }

        private static int CountOf(GameInventory inv)
        {
            try
            {
                var kids = GraphUtils.FindAllChildrenType<GameItem>(inv);
                return kids != null ? kids.Count : 0;
            }
            catch { return 0; }
        }

        private static string ProgressOf(GameItem seed)
        {
            try
            {
                if (seed == null) return "?";
                return seed.GetTagReadonly("GROWING_PROGRESS").GetInt() + "/"
                       + seed.GetTagReadonly("REQUIRED_PROGRESS").GetInt();
            }
            catch { return "?"; }
        }
    }
}
