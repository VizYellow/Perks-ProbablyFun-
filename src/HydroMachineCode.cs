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
    ///      **每晚判 2 次**（owner 2026-11-28 削弱：原先 1 次）。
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
        /// 每晚污染扣血判定次数（**owner 2026-11-27 加强：2 次 → 改回 1 次**；
        /// 更早的历史：原版是每 tick 一次、一晚 8 次 → 2026-11-20 降到 1 次 → 2026-11-28 升到 2 次）。
        /// 原版 `HandleContaminant` 是「每个 tick 一次、一晚 8 次」，8 次会把血量一晚打穿到 1%；
        /// 我们 2026-11-20 先降到 1 次（≈1900/晚 ≈20% 血量），owner 觉得太宽容，2026-11-28 定为 2 次
        /// （双倍扣血，仍然只降档、不杀植物，血量照旧钳在 1% = 100）。
        /// </summary>
        private const int ContaminantChecksPerNight = 1;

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

        /// <summary>
        /// 0.9.1060：这颗种子是不是种在**我们的水管水培**里（dsp_hydro_manual 纸条 / 带
        /// `DSP_HYDRO_NOTE_MACHINE` 的纸条）。第三方补丁用同一条判据；矿物质相关的几个原版
        /// 取值/结算方法只对这类种子放行/改口径。
        /// </summary>
        internal static bool IsPipeSeed(GameItem seed)
        {
            try
            {
                if (seed == null || !seed.IsTag("GROWING_TAG")) return false;
                var machine = HydroponicHelper.GetAssociatedHydroponic(seed);
                if (machine == null) return false;
                if (machine.identifier == "dsp_hydro_manual") return true;
                return IsNoteMachine(machine);
            }
            catch { return false; }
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
                //   所以这几条「会往工具提示里塞状态行」的标签继续摘掉。
                //
                // ⚠ 2026-12-31 owner 反馈：别的 mod 按「机器」引用这张纸条时找不到它。
                //   所以补上机器身份的**标准记号**（原版自己判机器就认这几个）：
                //     · `STANDARD_MACHINE_TAG` —— `PlayerStore.IsPlayerHaveMachine()`、
                //       模组舱扩建套件 `ModuleDirectory`、`MachineHelper.LoadUpgrade` 都读它；
                //     · `machinery` / `manufacture` —— `MachineryHelper.GetAllPoweredOnMachinery`
                //       等按 tag 枚举机器的第三方代码读它。
                //   仍然**不加** `machinery_drawn_power`（不耗电）、不加 `PROGRESS_TYPE_MACHINE_TAG`
                //   （不加状态行），机器工具提示那一段另外用 Prefix 对本纸条整段跳过。
                try { note.EnableTag("STANDARD_MACHINE_TAG"); } catch { }
                try { note.EnableTag("machinery"); } catch { }
                try { note.EnableTag("manufacture"); } catch { }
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
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：纸条的每晚回调已绑定（槽 " + slots.Count + " 个）");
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

                    // 记下「这个槽这一轮种的是什么」——回种只认同种（否则混种时会把 A 槽补成 B 作物）。
                    // 用 Migrate 版本：老存档没键时按「此刻正在长的作物」懒初始化（遇到哪个记哪个）。
                    try { HydroQuestion.MigrateSlotCropIfMissing(slotIndex, seed.identifier); } catch { }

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
                    // 生长阶段切换（开始生长 / 进度推进 / 多年生进入下一轮）后主动重画客户需求边框。
                    try { HydroQuestion.RefreshDemandHighlight(slot); } catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：本机一夜结算失败 " + e.GetType().Name + "：" + e.Message);
            }
            if (done > 0)
            {
                // 2026-12-31：原版水培每晚 `GrowOneCycle` 末尾会 `MachineHelper.OnMachineActioned`，
                // 那是「模组被使用」的唯一入口（自学习算法每用一次 +1、降级模组每用一次 -1）。
                // 我们以前只算了汇总、没走这个入口 ⇒ 自学习模组永远 0%。
                try { HydroQuestion.ActivateModuleUse(note); } catch { }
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
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：开始生长（原版 StartGrowing）" + seed.identifier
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
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：老档迁移 —— " + seed.identifier + " 的关联机器 "
                              + assoc + " → " + mid + "（进度保持 " + ProgressOf(seed) + "）");
                }
            }

            int cur = 0, max = 1;
            try { cur = seed.GetTagReadonly("GROWING_PROGRESS").GetInt(); } catch { }
            try { max = Mathf.Max(1, seed.GetTagReadonly("REQUIRED_PROGRESS").GetInt()); } catch { }

            // 生长速度：营养片改造轨（基础 4，每 10 张 +1，40 张封顶 8）＋ 模组「性能」加成（GrowthSpeed 内部
            // 照原版 ApplyBasicModuleEffect 的公式叠 TOTAL_PERCENTAGE_PERFORMANCE_BONUS_INT，比率 2）。
            // 2027-01-02：必须传正在结算的这台机器（原版 GrowOneCycle 也是拿 machine 自己的模组舱算），
            // 不能靠静态 _manual —— 否则夜间取不到这台纸条的模组时性能被吞、质量却因收获路径显式传机器而生效。
            int speed = 4;
            try { speed = HydroQuestion.GrowthSpeed(machine); } catch { }
            if (speed < 1) speed = 1;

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

            // ── 伤害：污染物复用原版 `HandleContaminant`，一晚结算 `ContaminantChecksPerNight` 次（现为 1）──
            // 水槽里是我们每晚补的一瓶「当天的水」（`AddWater(..., useRange:true, 今天纯度, 今天纯度)`，
            // 和原版水龙头取水一字不差），于是原版这步能直接跑：
            //   HandleContaminant→ 6 种污染物分项查原版分档表、乘种子抗性/污染影响
            // ⚠ owner 2026-11-19 定稿：**不再判矿物**（HandleNutriment）——我们「不灌水」的水培
            //   只灌原版水龙头净水、玩家无法补矿物，而蘑菇/咖啡豆矿物需求高达 250、净水才 ~167，
            //   会被判「矿物不足」每 tick -100 直接饿死（旧版「矿物不模拟、明确不扣不减」的口径）。
            //   所以矿物这条不跑，污染物照旧按原版。
            // ⚠ owner 2026-11-20 定稿：原版 `HandleContaminant` 是「每个 tick 一次、一晚 8 次」，
            //   而水管强制灌 80~91.5% 脏水、没得净化，8 次会把血量一晚打穿到 1%（钳 100）。
            //   当时改回**一晚 1 次**（≈1900/晚 ≈ 20% 血量）。
            // ⚠ owner 2026-11-27（加强）：2 次太狠 ⇒ **改回一晚 1 次**（`ContaminantChecksPerNight`）。
            //   历史：2026-11-20 由「一晚 8 次」降到 1 次；2026-11-28 曾升到 2 次，现再改回 1 次。
            //   （旧口径备忘）1 次太宽容 ⇒ 改为**一晚 2 次**（`ContaminantChecksPerNight`），
            //   同一瓶「当天的水」连判两次 = 双倍扣血；仍然只降档、不杀植物，血量照旧钳在 1%。
            //   生长进度仍是 +8，与扣血解耦。
            try { HydroQuestion.RefillWaterForVanillaChecks("机器结算"); } catch { }
            // 2026-12-30 owner：「水质伤害按原版结算，每个生长进度结算一次」。
            //   原版 ContinueGrowing(progress) 每个进度 tick 调一次 HandleContaminant；我们这里一次推进 speed 点
            //   → 按原版做 speed 次，每次结算后再乘【滤芯减伤】（每个滤芯 -15%，6 个下限 10%）。
            float dmgMult = 1f;
            try { dmgMult = HydroQuestion.FilterDamageMultiplier(); } catch { }
            // 0.9.1060（第三方「水管水培补丁」v1.1.2 指出的问题；owner 2026-12-30「每个生长进度结算一次」）：
            // 以前固定跑 speed 次 —— 最后一晚剩余进度 < speed 时仍按 speed 次扣血 = 多扣。
            // 现在按「剩余生长进度」封顶：结算次数 = min(speed, max - cur)。
            int remaining = Math.Max(0, max - cur);
            int checks = Math.Min(speed, remaining);
            for (int tick = 0; tick < checks; tick++)
            {
                int hpBefore = 0;
                try { hpBefore = seed.GetTagReadonly("PLANT_HEALTH_INT").GetInt(); } catch { }
                try { HydroponicHelper.HandleContaminant(seed); } catch { }
                if (dmgMult < 0.999f)
                {
                    try
                    {
                        int hpAfter = seed.GetTagReadonly("PLANT_HEALTH_INT").GetInt();
                        int loss = Math.Max(0, hpBefore - hpAfter);
                        if (loss > 0)
                        {
                            int newLoss = (int)Math.Round(loss * dmgMult, MidpointRounding.AwayFromZero);
                            if (newLoss < 0) newLoss = 0;
                            int newHp = hpBefore - newLoss;
                            seed.ModifyTag("PLANT_HEALTH_INT", st => st.Enable().SetInt(newHp));
                        }
                    }
                    catch { }
                }
            }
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
                DiagSwitch.Log(Plugin.LogTag + " 水管水培：" + seed.identifier + " " + next + "/" + max);
                return true;
            }

            // ── 熟了：原版 `FinishGrowing`（靠 ASSOCIATED_HYDROPONIC_ID 找机器，产出写进机器的 4 号面板）──
            // ⚠ 判据：原版 `PlantHarvest.Deliver` 的**后置结果**（`item.parentInventory != null`），
            //   件数只作补充信号。产出斗满时原版会把收成溢出到店铺库存（`PlantHarvest.cs:148-155`），
            //   件数不变 → 只数件数会误判成「没产出」→ 兜底再发一件（白送）+ 进度回退（每夜重收）。
            int beforeCount = CountOf(output);
            int placedBefore = s_deliverPlaced, orphanedBefore = s_deliverOrphaned;
            bool pipelineRan = false;
            try
            {
                HarvestInto(machine, seed, output);       // 移植自 `HydroponicHelper.FinishGrowing`
                pipelineRan = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水管水培：FinishGrowing 失败 " + e.GetType().Name + "：" + e.Message);
            }
            int afterCount = CountOf(output);
            int deliveredDelta = s_deliverPlaced - placedBefore;
            bool delivered = deliveredDelta > 0 || afterCount > beforeCount;
            DiagSwitch.Log(Plugin.LogTag + " 水管水培：收成 → 产出斗 " + beforeCount + "→" + afterCount
                      + "，Deliver 落地 " + deliveredDelta + " 件 / 没落地 "
                      + (s_deliverOrphaned - orphanedBefore) + " 件（"
                      + (delivered ? "有产出" : "没产出") + "）");

            // ── 兜底发放（0.9.345 那套的**语义**移植）────────────────────────────────
            // 原路径在 `HydroQuestion.TickSlot` 尾部；纸条改成「水培机本体」后那里判到 `IsNoteMachine`
            // 就直接 return，成了死代码（commit 4fe4460 删）。收成真正的落点在这里，所以兜底搬到这里。
            // 造物品包在 `PlantHarvest.isHarvesting = true` 里：`ApplyFactoryGenetics` 会自己跳过，
            // 免得先叠一层「原厂先天基因」、再被种子基因叠第二层；造完补跑种子自己的 onHarvestItem 钩子
            // （`nutritious` / `delicious` 就是在这里改热量 / 美味）。
            string harvestId = null;
            try { harvestId = HydroponicHelper.GetHarvestItemId(seed); } catch { }
            if (!delivered)
            {
                if (string.IsNullOrEmpty(harvestId))
                {
                    // 植物表缺项、种子上也没有 HARVEST_ITEM_ID → 收不出任何东西。
                    // 保留植物（下面统一回退进度），绝不造 dummy 假物品塞给玩家。
                    DiagSwitch.Warn(Plugin.LogTag + " 水管水培：" + seed.identifier
                                     + " 没有收获物 id（植物表缺项 / 不是水培作物）→ 保留植物，不收获，也不造 dummy 物品");
                }
                else
                {
                    GameItem produce = null;
                    bool wasHarvesting = PlantHarvest.isHarvesting;
                    try
                    {
                        PlantHarvest.isHarvesting = true;
                        produce = MakeItem(harvestId);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 水管水培：兜底造产出失败 " + e.GetType().Name + "：" + e.Message);
                    }
                    finally { PlantHarvest.isHarvesting = wasHarvesting; }

                    if (produce != null)
                    {
                        try { PlantGeneticsHelper.RunHarvestHooks(seed, produce); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：兜底基因钩子失败 " + e.Message); }

                        if (PlaceProduce(produce, output))
                        {
                            delivered = true;
                            DiagSwitch.Log(Plugin.LogTag + " 水管水培：" + seed.identifier
                                      + " 原版收获一件都没交付 → 兜底直接发 1 件 " + harvestId);
                        }
                        else
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 水管水培：兜底那件 " + harvestId
                                             + " 产出斗和物品栏都放不下（已销毁），按「没产出」处理");
                        }
                    }
                }
            }

            // ⚠ 2026-11-27（问题清单 #23「种子放进去过几天消失 + 没有作物」）——**必须在 Destroy 之前**判产出：
            //   以前这里没有「没产出」分支，一年生照样走下面的 `seed.Destroy()`，玩家看到的就是
            //   「种子没了、产出斗也空」。现在：进度回退到 max-1 保留种子（下回合再判一次）、打 warning。
            //   **绝不 Destroy**（原版 `ContinueGrowing` 的随手 Destroy 是这条 bug 的根）。
            if (!delivered)
            {
                // 用本地 `max`（= 种子上的 REQUIRED_PROGRESS，上面 `next < max` 用的就是它），
                // 不要重新问 `GetRequiredProgress` —— 多年生第二轮之后两者可能不同。
                int backProgress = Math.Max(0, max - 1);
                try { seed.ModifyTag("GROWING_PROGRESS", st => st.Enable().SetInt(backProgress)); } catch { }
                DiagSwitch.Warn(Plugin.LogTag + " 水管水培：槽里那颗 " + seed.identifier
                                 + " 一点产出都没有（产出斗 " + beforeCount + "→" + afterCount
                                 + "，收获物 id=" + (harvestId ?? "?") + "）→ 进度回退到 "
                                 + backProgress + "/" + max + "，**保留种子不消耗**，下回合再判");
                return true;
            }

            // ── 产出补归属（幂等）：原版收获管线造的产物**未必带 IS_OWNED_TAG** ──
            //   非拥有物品从产出斗拖出去会被当「野物品」清掉（玩家看到的是「变成空气」），也不能参与合成。
            //   ⚠ `HydroQuestion.RepairProduceOwnership` 修的是它自己的 `_output` 引用；这里收到的是
            //   `output` 形参，未必是同一个实例 → 就地按同一口径再做一遍，不只依赖那一个。
            FixProduceOwnership(output);

            // ── returnsSeeds 回种保险 ──
            // 带 `returnsSeeds` 的作物（梦帽菇 dream_cap、咖啡豆等）原版收获时会回种
            // （`PlantHarvest.Output` → `OutputOwnSeed`）。只在「原版收获管线没跑通」时才补，
            // 管线跑通了就尊重 `SeedCopies()` 的结果（可能是 0 颗，那是原版正常口径）。
            // ⚠ 不育/贫瘠（SEED_YIELD < 1）一律不补：否则会和 Pen 便利性优化的「水培自动补种」
            //   凑成永远收不完的死循环。
            try
            {
                var plantForSeed = HydroponicHelper.GetPlant(seed);
                if (!pipelineRan && plantForSeed != null && plantForSeed.returnsSeeds)
                {
                    float seedYield = 1f;
                    bool yieldKnown = false;
                    try { seedYield = PlantGeneticsHelper.GetStatMultiplier(seed, "SEED_YIELD"); yieldKnown = true; } catch { }
                    if (yieldKnown && seedYield < 1f)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水管水培：" + seed.identifier + " 产种倍率 "
                                  + seedYield.ToString("0.###") + "（不育/贫瘠）→ 按原版口径不回种，不凭空补种子");
                    }
                    else if (!HasChild(output, seed.identifier))
                    {
                        var seedBack = MakeItem(seed.identifier);
                        bool ok = PlaceProduce(seedBack, output);
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：回种保险失败 " + e.Message); }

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
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：多年生 " + seed.identifier + " 进入下一轮，总量 " + nextRequired);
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

        // ---------------------------------------------------------------- 2026-12-30：纸条机器的模组读取
        /// <summary>
        /// 原版 `MachineHelper.GetModules(machine)` 只取身体第 1 个存储格（原版水培机的模组舱）。
        /// 我们的纸条模组分区也在这一张网格里（原版模组舱 + 下方电子元件的额外模组行）→ 对纸条直接返回
        /// 这一张模组网格里的全部模组。原版 `TickDreamCap` 等按 identifier 查模块的钩子即可照常生效。
        /// </summary>
        [HarmonyPatch(typeof(MachineHelper), nameof(MachineHelper.GetModules))]
        internal static class GetModulesNotePatch
        {
            private static bool Prefix(GameItem machine, ref List<GameItem> __result)
            {
                try
                {
                    if (!IsNoteMachine(machine)) return true;
                    __result = HydroQuestion.CollectModules();
                    return false;
                }
                catch { return true; }
            }
        }

        // ---------------------------------------------------------------- 让原版工具提示/产量在「纸条机器」上安全

        /// <summary>
        /// 收成探针：原版 `PlantHarvest.Deliver`（私有静态）的 Postfix。
        /// 它跑完之后 `item.parentInventory` 就是「到底交付成功没有」的权威答案：
        /// 进了产出斗 → 非 null；产出斗满被溢出到店铺库存 → 也非 null（`GraphUtils.EmporiumTryAdd`）；
        /// 全都放不下 → 仍是 null（`HopperHelper` 里甚至会 `DestroyIfUnplaced` 掉）。
        /// 这里只累计两个计数，`GrowOneCycle` 在收获前后各取一次快照、用差值判「这次到底有没有产出」。
        /// </summary>
        [HarmonyPatch(typeof(PlantHarvest), "Deliver",
            new[] { typeof(PlantHarvestContext), typeof(GameItem) })]
        internal static class DeliverProbePatch
        {
            private static void Postfix(GameItem item)
            {
                try
                {
                    if (item == null) return;
                    if (item.parentInventory != null) s_deliverPlaced++;
                    else s_deliverOrphaned++;
                }
                catch { }
            }
        }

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

        // ── 0.9.1060：矿物质浓度对水管水培永远合格（第三方「水管水培补丁」v1.1.2 的功能之一）──
        // 我们每晚的结算本来就不调 HandleNutriment；这里把原版那几个取值也改掉，是为了
        // 种子分析仪（PlantAnalyserUIManager）不再显示一个对我们无意义的矿物质需求带，
        // 以及万一别的代码路径再调 HandleNutriment 时也不扣血、不消耗矿物。
        // 只对「种在我们的纸条里」的种子生效；普通水培机照旧。
        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.GetNutrimentLevel))]
        internal static class NutrimentLevelPatch
        {
            private static bool Prefix(GameItem seed, ref int __result)
            {
                try
                {
                    if (!IsPipeSeed(seed)) return true;
                    __result = 0;
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.GetNutrimentRange))]
        internal static class NutrimentRangePatch
        {
            private static bool Prefix(GameItem seed, ref int __result)
            {
                try
                {
                    if (!IsPipeSeed(seed)) return true;
                    __result = 1000000;
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.GetMineralUseRate))]
        internal static class MineralUseRatePatch
        {
            private static bool Prefix(GameItem seed, ref int __result)
            {
                try
                {
                    if (!IsPipeSeed(seed)) return true;
                    __result = 0;
                    return false;
                }
                catch { return true; }
            }
        }

        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.HandleNutriment))]
        internal static class HandleNutrimentSkipPatch
        {
            private static bool Prefix(GameItem growingSeed)
            {
                try { return !IsPipeSeed(growingSeed); }
                catch { return true; }
            }
        }

        /// <summary>
        /// 纸条带了 `machinery` 标签（为了让别的 mod 能按机器找到它），原版
        /// `MachineryHelper.CreateMachineryTooltip` 就会塞一段机器提示（空行 + 模块加成）。
        /// owner 2026-11-18 明确不要「作业速度 / 状态」那类机器行，所以对这张纸条整段跳过；
        /// 水培自己的提示由 `HydroQuestion.AppendTooltipLines` 追加。
        /// </summary>
        [HarmonyPatch(typeof(MachineryHelper), nameof(MachineryHelper.CreateMachineryTooltip))]
        internal static class NoteMachineTooltipSuppressPatch
        {
            private static bool Prefix(GameItem item)
            {
                try { return !IsNoteMachine(item); }
                catch { return true; }
            }
        }

        /// <summary>
        /// 产量：原版 `GetHarvestCount` 会按纸条机器的 TOTAL_PERCENTAGE_QUALITY_BONUS_INT（经 GetAjustedQuality，
        /// 除以 MACHINE_QUALITY_RATIO_INT=2）加产量。2026-12-30 玩家反馈塞了四个神经核心产量没加 →
        /// 以前这里直接强制返回基础产量、把模组品质加成拦掉了；现在不再拦截，改为算之前先刷新模组加成汇总
        /// （含相邻加成，和原版模组舱插入时做的同一步）。
        /// </summary>
        [HarmonyPatch(typeof(HydroponicHelper), nameof(HydroponicHelper.GetHarvestCount))]
        internal static class HarvestCountRefreshPatch
        {
            private static void Prefix(GameItem seed)
            {
                try
                {
                    if (seed == null) return;
                    GameItem machine = null;
                    try { machine = HydroponicHelper.GetAssociatedHydroponic(seed); } catch { }
                    if (IsNoteMachine(machine)) HydroQuestion.RefreshModuleBonuses(machine);
                }
                catch { }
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
                modules = HydroQuestion.CollectModules(),   // 2026-12-30：模组分区里全部模组（原版模组舱 + 下方电子元器件额外模组行）
                health = HydroponicHelper.GetHealthPercent(seed),
                harvestCount = Math.Max(1, HydroponicHelper.GetHarvestCount(seed)),
            };
            bool was = PlantHarvest.isHarvesting;
            // ⚠ 原版同款：收成前后临时放开机器产出格的收件过滤（HydroponicHelper.cs:297-299）。
            //   我们的产出斗平时是 `mayInventoryAddItemFunc = false`（不让玩家随手丢东西），
            //   不放开的话 `TryAcceptAll` 会失败，原版 `Deliver` 的兜底就把收成扔进店里主物品栏。
            try { output.mayInventoryAddItemFunc = AllowAddFunc; } catch { }
            try
            {
                PlantHarvest.isHarvesting = true;
                if (plant.onHarvest != null) plant.onHarvest(ctx);
                else PlantHarvest.DefaultHarvest(ctx);
            }
            finally
            {
                PlantHarvest.isHarvesting = was;
                try { output.mayInventoryAddItemFunc = DenyAddFunc; } catch { }
            }
        }

        /// <summary>
        /// 造物品：必须优先 `DirectoryMaster.Item(id)`，和原版 `PlantHarvestContext.OutputById` 一致；
        /// `ItemSpawner.Spawn` 造出来的是「未拥有」的（进产出斗会显示成问号、提示变成「(未拥有) xx」）。
        /// 与 `HydroQuestion.MakeItem` 同口径（那边是 private，这里不能直接调）。
        /// </summary>
        private static GameItem MakeItem(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            GameItem item = null;
            try { item = DirectoryMaster.Item(id); } catch { }
            if (item == null) { try { item = ItemSpawner.Spawn(id); } catch { } }
            if (item == null) return null;
            try { ModHelper.SetItemOwnerShip(item, true); } catch { }
            return item;
        }

        /// <summary>
        /// 把一件产出放进产出斗（临时放开收件过滤、finally 复位）→ 放不进走 `ModHelper.MoveItemToInventory`
        /// → 仍不行就 Destroy 并算「没产出」。
        /// ⚠ 判据只看 `item.parentInventory != null`（真的落地了没有），**不看 `TryAcceptAll` 的返回值**
        ///   —— 那个返回值到底是「成功的件数」还是「没装进去的件数」，两种口径都有人踩过（手册 §60）。
        /// </summary>
        private static bool PlaceProduce(GameItem produce, GameGridInventory output)
        {
            if (produce == null) return false;
            bool placed = false;
            if (output != null)
            {
                try
                {
                    output.mayInventoryAddItemFunc = AllowAddFunc;
                    try { GraphUtils.TryAcceptAll(output, produce); } catch { }
                }
                catch { }
                finally { try { output.mayInventoryAddItemFunc = DenyAddFunc; } catch { } }
                try { placed = produce.parentInventory != null; } catch { }
            }
            if (!placed)
            {
                try { ModHelper.MoveItemToInventory(produce); } catch { }
                try { placed = produce.parentInventory != null; } catch { }
            }
            if (!placed) { try { produce.Destroy(); } catch { } }
            return placed;
        }

        /// <summary>
        /// 产出斗里的东西一律补上 `IS_OWNED`（幂等）：原版收获管线造的产物未必带拥有标记，
        /// 非拥有物品拖出去会被当野物品清理（「变成空气」），也不能合成。
        /// 与 `HydroQuestion.RepairProduceOwnership` 同口径，只是作用在**传入的那个 output** 上。
        /// </summary>
        private static void FixProduceOwnership(GameGridInventory output)
        {
            try
            {
                if (output == null) return;
                var kids = GraphUtils.FindAllChildrenType<GameItem>(output);
                if (kids == null || kids.Count == 0) return;
                int fixedOwn = 0;
                foreach (var it in kids)
                {
                    if (it == null) continue;
                    bool owned = false;
                    try { owned = GeneralHelper.IsItemOwned(it); } catch { }
                    if (owned) continue;
                    try { GeneralHelper.SetItemOwned(it, true); fixedOwn++; } catch { }
                }
                if (fixedOwn > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 水管水培：产出有 " + fixedOwn
                              + " 件没被标成玩家拥有（拖出去会被当野物品销毁、也不能合成）→ 已修正");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水管水培：补产出归属失败 " + e.Message); }
        }

        /// <summary>产出斗里有没有这个 id 的东西（回种保险用）。</summary>
        private static bool HasChild(GameGridInventory inv, string identifier)
        {
            if (inv == null || string.IsNullOrEmpty(identifier)) return false;
            try
            {
                var kids = GraphUtils.FindAllChildrenType<GameItem>(inv);
                if (kids == null) return false;
                foreach (var it in kids)
                {
                    if (it == null) continue;
                    if (it.identifier == identifier) return true;
                }
            }
            catch { }
            return false;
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
