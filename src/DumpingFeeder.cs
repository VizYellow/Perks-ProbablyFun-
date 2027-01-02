using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 魔笛手（owner 2026-12-22 重做，-2 绿）追加效果：
    ///   · 垃圾场暗格预装喂食机与屠宰机（2026-12-23 owner：都装、都锁定不能取出；原版笼子的第 2/3 列结构）；
    ///   · 解锁时（暗格修好可用）会有一对老鼠：亚成年（age 3）一公一母。
    ///
    /// 做法（依据 2026-12-19 反编译）：
    ///   · 原版喂食器槽 = AnimalCage.CreateCageWindow 里 body[1] 的 GridPixelElement：
    ///     MachineryIntake(GameSlotInventory) + MachineryButton；原版通过
    ///     AnimalCage.GetSlottedDispenser(cageGrid) 取槽里的喂食器。
    ///   · 垃圾场暗格是 HiddenStashHelper.InitStash 造的普通 PixelWindow（child 是 8×8 grid）。
    ///     我们把它改成 MachineryStack.Horizontal：[MachineryIntake(原 grid), 喂食器槽 panel]，
    ///     所以 window.children[0] 仍是原 grid（TrashChute / HiddenStashHelper 的
    ///     `contentWindow.child as GameGridInventory` 照旧成立、老存档库存索引不变）。
    ///   · 只有魔笛手生效时显示槽、给 grid 打 CAGE_TAG（原版 HusbandryHelper 才认它是笼子），
    ///     并给暗格物品补 CAGE_HEALTH_TAG / CAGE_MAX_HEALTH_TAG（防 Escape 判定当 0 血）。
    ///   · GetSlottedDispenser Postfix：原版对暗格返回 null 时，返回我们槽里的喂食器 →
    ///     原版 TryFeed / GetReachableDispensers 自动认它。
    ///   · 一对老鼠用 PreBuiltItemHelper.CreateRat("MALE"/"FEMALE", 3, true)（age 3 = 亚成年），
    ///     ModData 幂等键 dsp_magician_piper_stash_rats_granted，放不进就销毁两只、下次重试。
    /// </summary>
    internal static class DumpingFeeder
    {
        private const string StashTag = "HIDDEN_STASH_TAG";
        private const string CagedTag = "CAGE_TAG";
        private const int RatAge = 3;                 // 3 = 亚成年（3≤age<5）
        private const int CageHealth = 100;
        private const string RatsGrantedKey = "dsp_magician_piper_stash_rats_granted";
        private const string VacuumGrantedKey = "dsp_magician_piper_stash_vacuum_granted";

        private static GameItem _stash;
        private static GameGridInventory _grid;
        private static GameSlotInventory _slot;
        private static MachineryPanel _panel;
        private static MachineryButton _blend;
    private static GameSlotInventory _bslot;
    private static MachineryButton _bbtn;
    private static MachineryPanel _bpanel;
        private static bool _butcherWired;   // SetupHostSlot 只接一次（它会往 onLoaded 追加委托，重复调会累积）

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkMagicianPiper);

        // ---------------------------------------------------------------- 骨架
        internal static void Install(GameItem stash, PixelWindow window, GameInventory inventory)
        {
            try
            {
                if (stash == null || window == null || inventory == null) return;
                var grid = inventory as GameGridInventory;
                if (grid == null) return;
                // 已经装过（同一个暗格重复 InitStash）：只刷新状态
                if (ReferenceEquals(_stash, stash) && _slot != null)
                {
                    ApplyState(stash, grid);
                    return;
                }

                // 若 window 的 childElement 已是 MachineryContainer（读档还原 / 此前装过）→ 不改树，只把引用接回来。
                // 2026-12-24：读档后静态引用是 null（新进程）或指向上一局的对象（同进程读档），
                // 不接管的话 `_slot` 为空 → GetSlottedDispenser 认不到喂食器、补装也与真正的槽无关。
                if (window.childElement is MachineryContainer)
                {
                    AdoptExisting(stash, window);
                    ApplyState(stash, grid);
                    return;
                }

                window.Detach();

                var slot = new GameSlotInventory();
                slot.slotPriorityFunc = (GameItem _, GameInventory _, SlotMarker _) => 2;
                slot.mayInventoryAddItemFunc = (item, inv) =>
                    Active && item != null && item.IsTag("FEED_DISPENSER_TAG") && GeneralHelper.IsItemOwned(item);
                try { slot.SetBackgroundFadeSprite("Items/items_husbandry", "animal_feeder"); } catch { }

                var blend = new MachineryButton(LocHelper.GetLocalizedMechanic("mech_ras_btn_blend"));
                var pixel = new GridPixelElement(1, 2, isCentered: true);
                pixel.SetSpacing(0, 4);
                pixel.Attach(new MachineryIntake(slot), 0, 0, 5, 5);
                pixel.Attach(blend, 0, 1, 5, 5);
                var panel = new MachineryPanel(LocHelper.GetLocalizedMechanic("mech_ras_label_dispenser"), pixel, "dispenser");

                // 2026-12-23 owner：「垃圾场暗格装有喂食机和屠宰机且在解锁时会有一对老鼠」「喂食机和屠宰机是锁定不能动的」「都装」。
                // 第三列 = 原版笼子的屠宰机槽（槽 + 按钮），布局照抄 AnimalCage.CreateCageWindow。
                var bslot = new GameSlotInventory();
                bslot.slotPriorityFunc = (GameItem _, GameInventory _, SlotMarker _) => 2;
                var bbtn = new MachineryButton(LocHelper.GetLocalizedMechanic("mech_auto_butcher_btn_butcher_now"));
                var px2 = new GridPixelElement(1, 2, isCentered: true);
                px2.SetSpacing(0, 4);
                px2.Attach(new MachineryIntake(bslot), 0, 0, 5, 5);
                px2.Attach(bbtn, 0, 1, 5, 5);
                var bpanel = new MachineryPanel(LocHelper.GetLocalizedMechanic("mech_auto_butcher_label_slot"), px2, "butcher");

                var stack = MachineryStack.Horizontal();
                stack.Add(new MachineryIntake(grid));
                stack.Add(panel);
                stack.Add(bpanel);
                window.Attach(stack);

                _stash = stash; _grid = grid; _slot = slot; _panel = panel; _blend = blend;
                _bslot = bslot; _bbtn = bbtn; _bpanel = bpanel; _butcherWired = false;

                // 锁定：两个槽都禁止取出（overrideLockRemove → 取出时 parentInventory.IsRemoveLocked() 拦截）
                try { slot.overrideLockRemove = true; } catch { }
                try { bslot.overrideLockRemove = true; } catch { }

                blend.SetCallback(delegate
                {
                    try
                    {
                        var d = _slot != null ? _slot.childItem : null;
                        if (d == null || !d.IsTag("FEED_DISPENSER_TAG")) return;
                        MachineFeedDispenser.Blend(d, MachineFeedDispenser.GetStorageGrid(d));
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 魔笛手：喂食器搅拌按钮失败 " + e.Message); }
                });
                slot.onSlotAddItemEndFunc = delegate { RefreshBlend(); };
                slot.onSlotRemoveItemEndFunc = delegate { RefreshBlend(); };

                // 老存档/读档后 onLoaded 可能再触发，再刷一次按钮
                try { stash.onLoaded += delegate (GameItem _) { RefreshBlend(); }; } catch { }

                EnsureMachines();
                ApplyState(stash, grid);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魔笛手：垃圾场暗格喂食器安装失败 " + e.Message);
            }
        }

        private static void RefreshBlend()
        {
            try
            {
                if (_blend == null) return;
                var d = _slot != null ? _slot.childItem : null;
                bool show = Active && d != null && d.IsTag("FEED_DISPENSER_TAG");
                _blend.SetHidden(!show);
            }
            catch { }
        }

        private static void ApplyState(GameItem stash, GameGridInventory grid)
        {
            try
            {
                bool active = Active;
                if (_panel != null) _panel.SetHidden(!active);
                if (_bpanel != null) _bpanel.SetHidden(!active);
                if (active && stash != null)
                {
                    if (grid != null)
                    {
                        try { if (!grid.IsTag(CagedTag)) grid.EnableTag(CagedTag); } catch { }
                    }
                    // 0.9.1059（Cro 2027-01-01）：笼子身份还要挂在**宿主物品本身**上。
                    // 原版 `MachineAutoButcher.GetHost` 读 `host.IsTag("CAGE_TAG")`，并要求
                    // `AnimalCage.GetButcherSlot(host) == 机器所在槽`。以前只给物品栏（grid）打了
                    // CAGE_TAG → GetHost 永远返回 null，体重 300g 条件 / 立即屠宰都没反应。
                    // 同时把 CAGE_SIZE_TAG 设成满级 8：否则金属锭会被当成「给笼子扩容」的材料，
                    // `AnimalCage.UpgradeSize` 会 `SetShape(10, n)` 改坏 8×8 储物格。
                    try { if (!stash.IsTag(CagedTag)) stash.EnableTag(CagedTag); } catch { }
                    try { stash.ModifyTag("CAGE_SIZE_TAG", delegate (TagState state) { state.Enable().SetInt(8); }); } catch { }
                    try { stash.ModifyTag("CAGE_HEALTH_TAG", delegate (TagState state) { state.Enable().SetInt(CageHealth); }); } catch { }
                    try { stash.ModifyTag("CAGE_MAX_HEALTH_TAG", delegate (TagState state) { state.Enable().SetInt(CageHealth); }); } catch { }
                }
                RefreshBlend();
                if (active) EnsureMachines();   // 幂等补装：第一次安装时若 Active 未就绪/放不进，之后每次 Ensure 都会再试
            }
            catch { }
        }

        // ---------------------------------------------------------------- 喂食机 / 屠宰机（幂等补装）
        /// <summary>
        /// 2026-12-24 玩家 Repulse：「现在好像只有喂食器和屠宰器的栏位，没有机器」。
        /// 0.975 的预装只在 `Install` 那一刻做一次、且套在 `if (Active)` 里；只要那一刻 Active 还是 false
        /// （读档/刷新建档的时序：PlayerStore 还没挂上 startingPerks）或者放置失败一次，之后就永远补不回来。
        /// 现在把预装挪到这里：每次 ApplyState（换天/开门/到达垃圾场/修复/读档 Ensure）都检查一次——
        /// 槽空着就补；已经放好就直接跳过（幂等）。
        /// 放置前把该槽的 mayInventoryAddItemFunc 临时放宽成「只认这一个实例」、放完立刻恢复原判据，
        /// 避免槽位判据（所有权 / 标签 / 别的 mod 改动）让这一次补装又白费。
        /// </summary>
        /// <summary>读档后把「已经在窗口里的」槽位对象接回静态引用（不重建树、不动存档内容）。</summary>
        private static void AdoptExisting(GameItem stash, PixelWindow window)
        {
            try
            {
                var slots = GraphUtils.FindAllChildrenType<GameSlotInventory>(window);
                if (slots == null || slots.Count == 0) return;
                var grids = GraphUtils.FindAllChildrenType<GameGridInventory>(window);

                if (!ReferenceEquals(_stash, stash))
                {
                    _stash = stash;
                    _grid = grids != null && grids.Count > 0 ? grids[0] : null;
                    _slot = slots[0];
                    _bslot = slots.Count > 1 ? slots[1] : null;
                    _panel = null; _bpanel = null; _blend = null; _bbtn = null;
                    _butcherWired = false;
                    try { _slot.overrideLockRemove = true; } catch { }
                    try { if (_bslot != null) _bslot.overrideLockRemove = true; } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 魔笛手：读档接管已有机床窗口（槽 " + slots.Count + " 个）");
                }
            }
            catch { }
        }

        private static void EnsureMachines()
        {
            try
            {
                if (!Active) return;
                if (_slot == null || _bslot == null || _stash == null) return;

                if (_slot.childItem == null)
                {
                    var feeder = ItemSpawner.Spawn("livestock_feed_dispenser");
                    if (feeder != null) TryPut(_slot, feeder);
                }

                if (_bslot.childItem == null)
                {
                    var butcher = ItemSpawner.Spawn("auto_butcher");
                    if (butcher != null) TryPut(_bslot, butcher);
                }
                if (!_butcherWired && _bslot.childItem != null && _bbtn != null)
                {
                    try { MachineAutoButcher.SetupHostSlot(_stash, _bslot, _bbtn); _butcherWired = true; } catch { }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 魔笛手：补装喂食机/屠宰机失败 " + e.Message); }
        }

        /// <summary>把一台机器放进槽里；放不进就销毁、下次 Ensure 再试。返回是否真的放好（有宿主）。</summary>
        private static bool TryPut(GameSlotInventory slot, GameItem item)
        {
            if (slot == null || item == null) return false;
            try
            {
                try { if (!GeneralHelper.IsItemOwned(item)) GeneralHelper.SetItemOwned(item, true); } catch { }

                Func<GameItem, GameInventory, bool> saved = null;
                try { saved = slot.mayInventoryAddItemFunc; } catch { }
                try { slot.mayInventoryAddItemFunc = (it, inv) => ReferenceEquals(it, item); } catch { }

                int left = -1;
                try { left = GraphUtils.TryAcceptAll(slot, item); } catch { }
                try { slot.mayInventoryAddItemFunc = saved; } catch { }

                bool ok = left == 0 && item.parentInventory != null;
                if (ok)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 魔笛手：垃圾场暗格已放入 " + item.identifier + "（槽 " + slot.identifier + "）");
                }
                else
                {
                    DiagSwitch.Log(Plugin.LogTag + " 魔笛手：垃圾场暗格补装失败 " + item.identifier + "（left=" + left + "）");
                    try { if (item.parentInventory == null) item.Destroy(); } catch { }
                }
                return ok;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 魔笛手：放机器失败 " + e.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- 一对老鼠
        internal static void EnsureRats(GameItem stash)
        {
            try
            {
                if (!Active || stash == null) return;
                if (!HiddenStashHelper.IsRepaired(stash)) return;
                if (ModData.GetBool(RatsGrantedKey, false)) return;

                var inv = stash.contentWindow != null ? stash.contentWindow.child as GameInventory : null;
                if (inv == null) return;

                var male = PreBuiltItemHelper.CreateRat("MALE", RatAge, true);
                var female = PreBuiltItemHelper.CreateRat("FEMALE", RatAge, true);
                if (male == null || female == null)
                {
                    try { if (male != null) male.Destroy(); } catch { }
                    try { if (female != null) female.Destroy(); } catch { }
                    return;
                }

                bool m = Place(inv, male);
                bool f = m && Place(inv, female);
                if (!f)
                {
                    if (m) { try { inv.Expel(male); } catch { } }
                    try { male.Destroy(); } catch { }
                    try { female.Destroy(); } catch { }
                    return;
                }

                ModData.SetBool(RatsGrantedKey, true);
                DiagSwitch.Log(Plugin.LogTag + " 魔笛手：垃圾场暗格解锁 → 发放一对亚成年老鼠（一公一母）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 魔笛手：发一对老鼠失败 " + e.Message); }
        }

        /// <summary>
        /// 2026-12-24 owner：「还要发个清洁机器人（放到暗格里就行，不用锁定）」。
        /// 清洁机器人 = 原版 `vacuum_robot`（退休养鼠人那有卖，`HusbandryDirectory.cs:47` 的 VacuumRobot()）。
        /// 解锁时（暗格修好，和一对老鼠同一时点）放进暗格那个 8×8 储物格——普通的格子，**不设任何锁**，
        /// 玩家可以自由取出/挪动。幂等键 dsp_magician_piper_stash_vacuum_granted；放不进就销毁、下次再试。
        /// </summary>
        internal static void EnsureVacuumRobot(GameItem stash)
        {
            try
            {
                if (!Active || stash == null) return;
                if (!HiddenStashHelper.IsRepaired(stash)) return;
                if (ModData.GetBool(VacuumGrantedKey, false)) return;

                var inv = stash.contentWindow != null ? stash.contentWindow.child as GameInventory : null;
                if (inv == null) return;

                var robot = ItemSpawner.Spawn("vacuum_robot");
                if (robot == null) return;

                bool ok = Place(inv, robot);
                if (!ok)
                {
                    try { if (robot.parentInventory == null) robot.Destroy(); } catch { }
                    return;
                }
                ModData.SetBool(VacuumGrantedKey, true);
                DiagSwitch.Log(Plugin.LogTag + " 魔笛手：垃圾场暗格解锁 → 发放清洁机器人 vacuum_robot（不锁定）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 魔笛手：发清洁机器人失败 " + e.Message); }
        }

        private static bool Place(GameInventory inv, GameItem rat)
        {
            try
            {
                int left = GraphUtils.TryAcceptAll(inv, rat);
                return left == 0 && rat.parentInventory != null;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 找暗格 / 刷新
        private static GameItem FindStash()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return null;
                for (int pass = 0; pass < 2; pass++)
                {
                    var inv = pass == 0 ? entry.stashHolderElement : entry.afterhourInventory;
                    if (inv == null) continue;
                    try
                    {
                        var direct = inv.childItems;
                        if (direct != null)
                            for (int i = 0; i < direct.Count; i++)
                            {
                                var it = direct[i];
                                if (it != null && it.IsTag(StashTag)) return it;
                            }
                    }
                    catch { }
                    try
                    {
                        var all = GraphUtils.FindAllChildrenType<GameItem>(inv);
                        if (all != null)
                            for (int i = 0; i < all.Count; i++)
                            {
                                var it = all[i];
                                if (it != null && it.IsTag(StashTag)) return it;
                            }
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        internal static void Ensure(string reason)
        {
            try
            {
                var stash = FindStash();
                if (stash == null) return;
                if (!ReferenceEquals(_stash, stash) || _slot == null)
                {
                    // 暗格在别处被重建了、但 InitStash postfix 没走到（极少）→ 尝试就地安装
                    var win = stash.contentWindow;
                    var inv = win != null ? win.child as GameInventory : null;
                    if (win != null && inv != null) Install(stash, win, inv);
                }
                // 0.9.1059：暗格窗口现在是 MachineryStack（child 不再是 grid）→ 以前这里传 null，
                // ApplyState 的 grid 分支整段跳过。直接用挂好的 _grid。
                ApplyState(stash, ReferenceEquals(stash, _stash) ? _grid : (stash.contentWindow != null ? stash.contentWindow.child as GameGridInventory : null));
                EnsureRats(stash);
                EnsureVacuumRobot(stash);
            }
            catch { }
        }

        // ---------------------------------------------------------------- Harmony 挂点
        [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.InitStash))]
        internal static class InitStashPatch
        {
            private static void Postfix(GameItem stash, PixelWindow window, GameInventory inventory)
            {
                try
                {
                    Install(stash, window, inventory);
                    EnsureRats(stash);
                    EnsureVacuumRobot(stash);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.Repair))]
        internal static class RepairPatch
        {
            private static void Postfix(GameItem stash)
            {
                try
                {
                    if (!Active || stash == null) return;
                    if (_stash == null || !ReferenceEquals(_stash, stash)) Ensure("暗格修复");
                    else { ApplyState(stash, _grid); EnsureRats(stash); EnsureVacuumRobot(stash); }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.OnArriveDumpingGround))]
        internal static class ArrivePatch
        {
            private static void Postfix() { Ensure("到达垃圾场"); }
        }

        /// <summary>
        /// 2027-01-02 玩家赫尔斯维：「魔笛手是不是有bug 废金属修不了垃圾场暗格」。
        /// 0.9.1059 为了让原版 `MachineAutoButcher.GetHost` 认这张暗格，给暗格宿主物品本身打了 CAGE_TAG
        /// （并把本模组的喂养/屠宰机器接进去）。可原版 `MaterialDirectory.OnScrapMetalTargetItem` 的分派是
        /// **先** `else if (target.IsTag("CAGE_TAG")) AnimalCage.Repair(...)`，**后**才轮到
        /// `HiddenStashHelper.IsStash → HiddenStashHelper.Repair`；`AnimalCage.Repair` 内部又因为我们
        /// 写的 CAGE_HEALTH_TAG = CAGE_MAX_HEALTH_TAG = 100 判 `CanRepair` 为假 → 什么都不做、废金属也不消耗。
        /// 于是拖废金属到暗格上：`CanScrapMetalTargetItem` 仍为真（HiddenStashHelper.CanRepair 那一支），
        /// 但落手时被 CAGE_TAG 那一支截走，暗格永远修不了。
        /// 这里在分派最前面把「带 CAGE_TAG 的暗格」抢回来，按原版 `HiddenStashHelper.Repair` 的口径修
        /// （4 次、消耗废金属、解锁窗口）；其它物品/不满足 CanRepair 时原样放行。
        /// </summary>
        [HarmonyPatch(typeof(MaterialDirectory), nameof(MaterialDirectory.OnScrapMetalTargetItem))]
        internal static class ScrapMetalStashRepairPatch
        {
            private static bool Prefix(GameItem source, GameItem target)
            {
                try
                {
                    if (target == null || !target.IsTag(StashTag) || !target.IsTag(CagedTag)) return true;
                    if (!HiddenStashHelper.CanRepair(target)) return true;   // 已修好（或不是玩家所有）→ 交给原版
                    HiddenStashHelper.Repair(target, source);                // 原版 Repair 自己扣废金属/校验修复数/解锁
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 魔笛手：废金属修暗格被截胡的兜底失败 " + e.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(StoreStation), nameof(StoreStation.StartDay))]
        internal static class StartDayPatch
        {
            private static void Postfix() { Ensure("换天"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix() { Ensure("换天 BeginDay"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OpenShutter))]
        internal static class OpenShutterPatch
        {
            private static void Postfix() { Ensure("开门"); }
        }

        [HarmonyPatch(typeof(AnimalCage), nameof(AnimalCage.GetSlottedDispenser))]
        internal static class GetSlottedDispenserPatch
        {
            private static void Postfix(GameInventory cageGrid, ref GameItem __result)
            {
                try
                {
                    if (__result != null || !Active || cageGrid == null || _slot == null) return;
                    if (!ReferenceEquals(cageGrid, _grid)) return;
                    var d = _slot.childItem;
                    if (d != null && d.IsTag("FEED_DISPENSER_TAG")) __result = d;
                }
                catch { }
            }
        }

        /// <summary>
        /// 0.9.1059（Cro 2027-01-01）：原版 `MachineHelper.GetBodyStorage(machine, index)` 只认
        /// `MachineryPanelRow` / `GridPixelElement` 两种窗口结构，而暗格窗口是 `MachineryStack`
        /// （[喂食器… 原 grid, 喂食器槽 panel, 屠宰机槽 panel]）→ 返回 null。
        /// `AnimalCage.GetButcherSlot(stash)`（index 2）走的就是它，拿不到屠宰机槽 →
        /// `MachineAutoButcher.GetHost` 判 null → Run 走「没宿主」分支，什么都不屠宰。
        /// 用原版自己的 `MachineryContainerUtils.Collect` 按面板顺序取出三个存储：
        ///   [0] 原 8×8 grid、[1] 喂食器槽的 GridPixelElement、[2] 屠宰机槽的 GridPixelElement
        /// —— 与真笼子的 `CreateCageWindow` 结构同序（GetDispenserSlot/GetButcherSlot 会再 cast
        /// 成 GridPixelElement 找里面的 GameSlotInventory）。只对 _stash 生效。
        /// </summary>
        [HarmonyPatch(typeof(MachineHelper), nameof(MachineHelper.GetBodyStorage))]
        internal static class GetBodyStoragePatch
        {
            private static void Postfix(GameItem machine, int index, ref GraphNodeStorage __result)
            {
                try
                {
                    if (__result != null || machine == null || index < 0) return;
                    if (!ReferenceEquals(machine, _stash)) return;
                    var win = machine.contentWindow;
                    var el = win != null ? win.childElement : null;
                    if (el == null) return;
                    var list = MachineryContainerUtils.Collect(el);
                    if (list != null && index < list.Count) __result = list[index];
                }
                catch { }
            }
        }

        /// <summary>0.9.1059：宿主物品现在是 CAGE_TAG，原版会给它显示笼子耐久/扩容提示 → 对暗格跳过这段 tooltip。</summary>
        [HarmonyPatch(typeof(AnimalCage), nameof(AnimalCage.CreateTooltip))]
        internal static class CageTooltipPatch
        {
            private static bool Prefix(GameItem item)
            {
                return item == null || !ReferenceEquals(item, _stash);
            }
        }
    }
}
