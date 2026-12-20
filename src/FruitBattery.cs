using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 水果电池（-1，绿）：营养果也能被你作为电池使用，
    /// 每消耗 1 千焦电力就会消耗其 10 千卡营养。尽管如此，营养果不能被当作电池贩卖。
    ///
    /// 原版口径（已反编译核实）：
    ///   · 营养果 = `nutrifruit`（`HydroponicDirectory.Nutrifruit()`，价值 12，
    ///     `FoodItemHelper.SetCalories(item, 240)` → 240 千卡）。
    ///   · 热量存在标签 `CALORIE_VALUE_TAG`（`FoodItemHelper.CALORIE_VALUE_TAG`）。
    ///   · 机器电池槽只收带 `power_source_item` 标签的物品
    ///     （`MachineHelper.SetupBatterySlot` 里的 `mayInventoryAddItemFunc`）。
    ///   · 取电两个入口：
    ///       判断 `PowerHelper.CanDrawPowerSource(item, amount)`
    ///       实扣 `PowerHelper.DrawPowerSource(item, amount)`
    ///     机器每轮走 `MachineHelper.TryDrawCyclePower` → DrawPowerSource。
    ///
    /// 做法：
    ///   · 创建营养果时补上 `power_source_item` 标签（否则塞不进电池槽）；
    ///   · CanDraw / Draw 两个入口对营养果改成"烧营养"：
    ///       需要 amount 千焦电力 → 扣 amount × 10 千卡营养（热量），不够就取不出来；
    ///   · 不给它 `ENERGY_CELL` 类型，所以顾客不会当电池买它（"不能被当作电池贩卖"）。
    /// </summary>
    internal static class FruitBattery
    {
        internal const string FruitId = "nutrifruit";

        /// <summary>1 千焦电力 = 10 千卡营养。</summary>
        internal const int NutritionPerKj = 10;

        /// <summary>
        /// 隐藏效果（owner 2026-12-20）：每累计消耗 40 千卡营养 → 这件物品的价值（unitValue）-1 信用点。
        /// 不显示给玩家：只改数值，不加本地化/UI 文案。
        /// 累计值存在物品自身的 `state` 标签里，随存档的 SaveItemNode.itemState 一起持久化。
        /// </summary>
        internal const int KcalPerValuePoint = 40;
        internal const string ConsumedKcalTag = "DSP_FRUIT_BATTERY_CONSUMED_KCAL_INT";


        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFruitBattery);

        private static int GetCalories(GameItem item)
        {
            try
            {
                if (item == null || !item.IsTag(FoodItemHelper.CALORIE_VALUE_TAG)) return 0;
                return item.GetTagReadonly(FoodItemHelper.CALORIE_VALUE_TAG).GetInt();
            }
            catch { return 0; }
        }

        private static void SetCalories(GameItem item, int value)
        {
            FoodItemHelper.SetCalories(item, value < 0 ? 0 : value);
        }

        /// <summary>
        /// 电池取电专用的写热量入口：记下取电前后的热量，只把这次真实减少的千卡计入隐藏效果的累计值。
        /// 被吃、腐烂、合成等改热量的路径不走这里，不会误算成「作为电池消耗」。
        /// </summary>
        private static void SetCaloriesFromPower(GameItem item, int newCalories)
        {
            int before = GetCalories(item);
            SetCalories(item, newCalories);
            int consumed = before - GetCalories(item);
            if (consumed > 0) AccountConsumedKcal(item, consumed);
        }

        private static int GetConsumedKcal(GameItem item)
        {
            try
            {
                if (item == null || !item.IsTag(ConsumedKcalTag)) return 0;
                return item.GetTagReadonly(ConsumedKcalTag).GetInt();
            }
            catch { return 0; }
        }

        /// <summary>
        /// 隐藏效果记账：累计千卡 += 本次实际消耗；累计值每跨过 40 的倍数，unitValue 就减 1。
        /// 用「跨度」而不是「本次单独取整」，所以余数会带到下一次（累计、向下取整）；
        /// 标签随物品存读档，读档后不会再扣一次；价值最低到 0（原版 CheckValueSafe 也按 0 兜底）。
        /// </summary>
        private static void AccountConsumedKcal(GameItem item, int consumedKcal)
        {
            try
            {
                int before = GetConsumedKcal(item);
                int after = before + consumedKcal;
                item.ModifyTag(ConsumedKcalTag, delegate (TagState s) { s.Enable().SetInt(after); });

                int drop = after / KcalPerValuePoint - before / KcalPerValuePoint;
                if (drop <= 0) return;

                long oldValue = item.unitValue;
                long newValue = oldValue - drop;
                if (newValue < 0) newValue = 0;
                if (newValue != oldValue) item.SetValue(newValue);
                DiagSwitch.Log(Plugin.LogTag + " 水果电池：累计消耗 " + after + " 千卡营养，价值 "
                          + oldValue + " → " + newValue + "（-" + drop + " 信用点）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水果电池：隐藏价值扣减记账失败 " + e.Message);
            }
        }

        /// <summary>
        /// owner 定稿：营养果**身上不带任何电量标签**（没有 energy / max_energy），
        /// 机器要电时按「热量 ÷ 10」现场折算。这个补丁只做两件事：
        /// ① 热量一变就把历史版本（≤0.9.147）残留在老存档里的电量标签清掉；
        /// ② 保证「电量不计价」的设置还在（否则原版会按电量抬价）。
        /// </summary>
        [HarmonyPatch(typeof(FoodItemHelper), nameof(FoodItemHelper.SetCalories))]
        internal static class CaloriesChangedPatch
        {
            private static void Postfix(GameItem item)
            {
                if (!Active || item == null) return;
                if (item.identifier != FruitId) return;
                try
                {
                    bool hadEnergy = item.IsTag("power_source_item_energy") || item.IsTag("power_source_item_max_energy");
                    SyncEnergyTags(item, true);
                    ZeroOutEnergyValue(item);
                    if (hadEnergy)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 水果电池：清掉历史电量标签（营养 " + GetCalories(item) + " 千卡）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水果电池：热量同步失败 " + e.Message);
                }
            }
        }


                // ---------------------------------------------------------------- 让营养果能进电池槽
        // 注意：DirectoryMaster 里除了 `Item(string, bool)` 还有个泛型 `Item<K>(K) where K : Enum`，
        // 不写参数类型的话 Harmony 解析会 AmbiguousMatchException（0.9.99 线上就是这么炸的）。
        [HarmonyPatch(typeof(DirectoryMaster), nameof(DirectoryMaster.Item),
            new[] { typeof(string), typeof(bool) })]
        internal static class MarkAsPowerSourcePatch
        {
            private static void Postfix(string identifier, GameItem __result)
            {
                if (!Active || __result == null) return;
                if (identifier != FruitId) return;
                try
                {
                    __result.EnableTag("power_source_item");
                    SyncEnergyTags(__result, true);
                    // 反馈（Zakastra）：原版 GetPowerSourceItemValue = 能量 + 基础价，
                    // 于是营养果一有电就"变成充电电池"价格暴涨。这里把价格百分比设成 0，
                    // 能量仍照常供机器抽取，但结算价永远等于基础价。
                    ZeroOutEnergyValue(__result);
                    Track(__result);
                    // 只要"能当电池用"，不要"被当成电池"：
                    // · 买卖界面的分类标签页、顾客想买什么，都看 GameItemType；
                    // · 原版的电池价格事件（EventListNormal 里那些 NegociationData("ENERGY_CELL", …)）
                    //   也是按 GameItemType 匹配的。
                    // 所以这里确保营养果**永远不带 ENERGY_CELL 类型**（原版 PowerHelper.InitPowerSourceItem
                    // 会加这个类型，我们没走它，这里再兜一道）。
                    if (__result.IsGameItemType("ENERGY_CELL"))
                    {
                        __result.RemoveGameItemType("ENERGY_CELL");
                        DiagSwitch.Log(Plugin.LogTag + " 水果电池：营养果被误标成 ENERGY_CELL，已移除（不进水电池分类/不受电池价格事件影响）");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水果电池：加电源标签失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 能不能取电
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.CanDrawPowerSource))]
        internal static class CanDrawPatch
        {
            private static bool Prefix(GameItem gameItem, int amount, ref bool __result)
            {
                if (!Active || gameItem == null || gameItem.identifier != FruitId) return true;
                if (amount <= 0) { __result = true; return false; }   // 抽 0 电量 = 可抽（边界）
                int need = amount * NutritionPerKj;
                __result = GetCalories(gameItem) >= need;
                if (!__result && _canDrawFailLogCount++ < 3)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水果电池：营养不够（需要 " + need + " 千卡营养，剩 "
                              + GetCalories(gameItem) + "）");
                }
                return false;
            }
        }

        // ---------------------------------------------------------------- 标签自愈（夜里被"换回能量电池"的根因兜底）
        /// <summary>
        /// 反馈的 bug：营养果当电池，过夜后电池槽又变回原来的能量电池。
        /// 原因是 `power_source_item` 这个标签是我们在 `DirectoryMaster.Item` 的后置里临时加的，
        /// 而机器电池槽的准入（`MachineHelper.SetupBatterySlot` 那个 lambda）**只认标签**；
        /// 夜间自动存档 / 读档 / 原版某些重建物品的路径不走这个入口，标签就丢了 →
        /// 槽位认为里面的东西不是电源，于是把旧电池放回去。
        /// 这里在「开门」「入睡」「读档」三个时机扫一遍全店，把营养果的标签补回来。
        /// </summary>
        /// <summary>
        /// 过日时**不扫全店**（那会遍历仓库里所有物品，几千件就是明显卡顿）。
        /// 改成只维护「本局见过的营养果实例表」：创建时登记（O(1)），
        /// 开门/入睡/读档时只遍历这几件（实际 0~20 件），顺手剪掉已被销毁的引用。
        /// </summary>
        private static readonly List<GameItem> _known = new List<GameItem>();
        private const int KnownCap = 200;

        /// <summary>
        /// 给一件营养果重新补上「能当电池」三件套（电源标签 + 能量标签 + 电量不计价）。幂等。
        /// 合成大西瓜是**原地改**这件物品（换贴图换形状），不走 `DirectoryMaster.Item`，
        /// 所以电池标签得在合成之后补一次（玩家 Eagle-Six 2026-11-17 报「不让我塞大果」）。
        /// </summary>
        internal static void ReapplyPowerTags(GameItem fruit, string reason)
        {
            if (fruit == null) return;
            try { if (fruit.identifier != FruitId) return; } catch { return; }
            try
            {
                fruit.EnableTag("power_source_item");
                SyncEnergyTags(fruit, true);
                ZeroOutEnergyValue(fruit);
                Track(fruit);
                // ⚠ 不再无条件摘 ENERGY_CELL：它现在由「进入/离开电池槽」两个钩子管理，
                //   槽里的果子需要保留这个类型才不会被换电池 mod 挤走。
                DiagSwitch.Log(Plugin.LogTag + " 水果电池：补回电源标签（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水果电池：补电源标签失败 " + e.Message); }
        }

        /// <summary>
        /// 大果（3×3）塞不进电池槽的**真正原因**在这里：
        /// `GameSlotInventory.TryInventorySlot`（GameSlotInventory.cs:457-460）有一段
        ///     如果拖拽图形的**中心点**没有落在槽的背景矩形里 → 直接不接收
        ///     `if (float.IsFinite(itemGraphicsCenterPosition.x)
        ///          && !background.rectTransform.rect.Contains(GetLocalPosition(itemGraphicsCenterPosition)))
        ///              return slotMarker;   // 空槽位 = 放不进去`
        /// 电池槽的背景只有一格大，而 3×3 的果子中心点几乎不可能落在那一格里 ——
        /// 玩家看到的就是「大果怎么都塞不进去」，而 1×1 的小果一放就进。
        /// 这里只对**营养果**、且只在「原版会因为没落进槽而拒收」时，把落点换成槽自身的中心点，
        /// 让大果也能放进去；其余物品、其余判定（能否收纳、状态、数量）一律照原版。
        /// </summary>
        // ---------------------------------------------------------------- 大果落点：收编对方补丁（2026-11-19 复查版）
        //
        // 原版 `GameSlotInventory.TryInventorySlot`（:455-458）这段：
        //     if (float.IsFinite(p.x) && !background.rectTransform.rect.Contains(GetLocalPosition(p))) return slotMarker;
        //     private Vector2 GetLocalPosition(Vector2 position) => rectTransform.InverseTransformPoint(position);
        // 换算用**槽自己的 rectTransform**，却拿 **background.rectTransform.rect** 去 Contains ——
        // 两个 RectTransform 不是同一个节点，局部原点不重合。2×2 的大果中心点几乎必然落在那个矩形外，
        // 于是「大果怎么都塞不进去、1×1 小果一放就进」。我们上一版把坐标挪到「槽中心」重算，仍在这个错配的
        // 坐标系里，所以照样被拒；而那句「已按槽中心收下」是 Prefix 里提前打的，并不是真装进去了。
        //
        // 现在的做法（来自对方复查后给出的补丁，已实测通过）：
        //   ① **不改坐标、不猜几何**：原版 5 参重载先照常跑（它会因为坐标判定失败返回空 SlotMarker）；
        //   ② 我们在 `Priority.Last` 的 Postfix 里检查：这确实是个电池槽、物品确实是营养果、且是**大果**，
        //      并且槽空/拥有/未锁/可移除这些前提都在 → 用**无坐标重载**
        //      `TryInventorySlot(item, requestedNum, shape, state)`（`GameInventory.cs:151` 会转成
        //      `Vector2.negativeInfinity`，`IsFinite` 为假 → **只跳过坐标那一条判定**），
        //      其余判定（准入 lambda、形状、状态、可转移数量）全部照原版再跑一遍；
        //   ③ 「真的装进去了」不再由我们猜：`SlotMarker.TryAcceptOnce` 的 Postfix 里核对
        //      `slot.childItem == item` 才记成功日志。
        [HarmonyPatch(typeof(GameSlotInventory), nameof(GameSlotInventory.TryInventorySlot))]
        internal static class RetryFruitDropPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(GameSlotInventory __instance, GameItem item, int requestedNum,
                                        Vector2 itemGraphicsCenterPosition, GridShape tempShape, TagSystem tempState,
                                        ref SlotMarker __result)
            {
                if (__result != null && __result.IsValid()) return;                       // 原版已经收下了
                if (!Active) return;
                if (float.IsInfinity(itemGraphicsCenterPosition.x) || float.IsNaN(itemGraphicsCenterPosition.x))
                    return;                                                              // 本来就是无坐标调用
                if (!IsBatterySlot(__instance)) return;
                if (item == null || item.identifier != FruitId) return;

                if (__instance.childItem != null && __instance.childItem != item)
                {
                    _dropLog("水果电池：大果落点被拒 —— 电池槽已经有别的东西", false);
                    return;
                }
                if (!GeneralHelper.IsItemOwned(item) || !GeneralHelper.MayOwnershipAcceptItem(item, __instance))
                {
                    _dropLog("水果电池：大果落点被拒 —— 拥有权检查没过", false);
                    return;
                }
                if (__instance.IsInsertLocked() || !GeneralHelper.MayPlayerInsertInto(__instance))
                {
                    _dropLog("水果电池：大果落点被拒 —— 电池槽被锁或当前不可插入", false);
                    return;
                }
                if (requestedNum <= 0 || item.MaxNumRemove() <= 0)
                {
                    _dropLog("水果电池：大果落点被拒 —— 没有可转移的数量", false);
                    return;
                }

                GridShape shape = tempShape ?? item.modifiedShape;
                if (shape == null
                    || (Math.Abs(shape.globalWidth) <= 1 && Math.Abs(shape.globalHeight) <= 1))
                {
                    _dropLog("水果电池：小果走原版判定即可，不做落点重试", false);
                    return;
                }

                // 游戏已经选中了这个槽；这个重载只会跳过坐标那一条判定
                SlotMarker retry = __instance.TryInventorySlot(item, requestedNum, shape, tempState);
                if (retry != null && retry.IsValid())
                {
                    __result = retry;
                    _dropLog("水果电池：大果（" + shape.globalWidth + "x" + shape.globalHeight
                             + "）已绕过坐标判定获得槽位候选", true);
                }
                else
                {
                    _dropLog("水果电池：大果去掉坐标判定后，仍然被后续校验拒绝", false);
                }
            }
        }

        /// <summary>
        /// 「真的装进去了」以**实际转移**为准：`SlotMarker.TryAcceptOnce` 的 Postfix 里核对槽里确实是它。
        /// 这才是可以写进日志的成功依据（旧版在 Prefix 里提前宣称「已收下」是错的）。
        /// </summary>
        [HarmonyPatch(typeof(SlotMarker), nameof(SlotMarker.TryAcceptOnce))]
        internal static class ReportFruitTransferPatch
        {
            private static void Postfix(SlotMarker __instance, int __result)
            {
                if (!Active || __instance == null) return;
                var slot = __instance.inventory as GameSlotInventory;
                if (!IsBatterySlot(slot)) return;
                var item = __instance.item;
                if (item == null || item.identifier != FruitId) return;

                if (__result > 0 && slot.childItem == item)
                    _dropLog("水果电池：营养果已真正装入电池槽", true);
                else if (__instance.IsValid())
                    _dropLog("水果电池：槽位候选通过了，但实际转移没有完成", false);
            }
        }

        /// <summary>同一句日志只打一次（避免每帧拖拽刷屏）。</summary>
        private static readonly HashSet<string> _dropLogged = new HashSet<string>();

        private static void _dropLog(string message, bool warn)
        {
            try
            {
                if (!_dropLogged.Add(message)) return;
                if (warn) DiagSwitch.Log(Plugin.LogTag + " " + message);
                else DiagSwitch.Warn(Plugin.LogTag + " " + message);
            }
            catch { }
        }


        /// <summary>
        /// 诊断：电池槽到底在**哪一步**拒收这颗营养果。
        /// 准入那层我们已经放行（`BatterySlotAcceptPatch`），如果还是塞不进去，
        /// 就只可能死在 `CheckInventorySlotStillValid` 后续几道判定里（形状/状态/数量）。
        /// 这条只打日志、不改变任何行为。
        /// </summary>
        [HarmonyPatch(typeof(GameSlotInventory), nameof(GameSlotInventory.CheckInventorySlotStillValid))]
        internal static class SlotRejectDiagPatch
        {
            private static void Postfix(GameItem item, bool __result)
            {
                if (__result || !Active || item == null) return;
                try { if (item.identifier != FruitId) return; } catch { return; }
                if (_rejectDiag >= 5) return;
                _rejectDiag++;
                string shape = "?";
                try { shape = item.shape != null ? item.shape.globalWidth + "x" + item.shape.globalHeight : "null"; }
                catch { }
                DiagSwitch.Warn(Plugin.LogTag + " 水果电池：槽位拒收这颗营养果（形状 " + shape
                                 + "，拥有=" + GeneralHelper.IsItemOwned(item)
                                 + "，电源标签=" + item.IsTag("power_source_item") + "）");
            }
        }

        private static int _rejectDiag;

        private static bool AliveInWorld(GameItem x)
        {
            try { return x != null && x.parentInventory != null; } catch { return false; }
        }

        internal static void Track(GameItem fruit)
        {
            if (fruit == null || _known.Contains(fruit)) return;
            if (_known.Count >= KnownCap)
            {
                // ⚠ 审计 MEDIUM-2：GameItem 不是 MonoBehaviour，被 Destroy 后 `== null` 不会触发；
                //   优先挤掉「未放置/已销毁」的死引用，而不是挤最旧的活果子。
                int dead = _known.FindIndex(x => !AliveInWorld(x));
                if (dead >= 0) _known.RemoveAt(dead);
                else _known.RemoveAt(0);
            }
            _known.Add(fruit);
        }

        /// <summary>让"电量"不计入结算价：POWER_SOURCE_ITEM_VALUE_PERCENT_INT = 0。
        /// 原版 PowerHelper.GetPowerSourceItemValue 的公式是 `能量×百分比/100 + 基础价`，
        /// 所以百分比 0 时不加价，但机器照样能按 power_source_item_energy 抽电。</summary>
        internal static void ZeroOutEnergyValue(GameItem item)
        {
            if (item == null) return;
            try
            {
                if (item.IsTag("POWER_SOURCE_ITEM_VALUE_PERCENT_INT")
                    && item.GetTagReadonly("POWER_SOURCE_ITEM_VALUE_PERCENT_INT").GetInt() == 0) return;
                item.ModifyTag("POWER_SOURCE_ITEM_VALUE_PERCENT_INT",
                    delegate (TagState s) { s.Enable().SetInt(0); });
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水果电池：电量不计价设置失败 " + e.Message);
            }
        }

        /// <summary>
        /// 读档时扫一遍全店：老存档（≤0.9.147）里的营养果可能还带着
        /// `power_source_item_energy / max_energy`（会被原版按电量抬价、被槽当电池）。
        /// 一次性清干净并补 `power_source_item`；只在读档调一次，不进每日/每帧路径。
        /// </summary>
        internal static void SweepStore(string reason)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                // 读档时从**当前世界**重建，别让上个存档的死引用继续占着名额
                try { _known.Clear(); } catch { }

                int n = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null || item.identifier != FruitId) continue;
                    try
                    {
                        item.EnableTag("power_source_item");
                        SyncEnergyTags(item, true);
                        ZeroOutEnergyValue(item);
                        Track(item);
                        n++;
                    }
                    catch { }
                }
                if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 水果电池：全店扫描补标签 " + n + " 颗营养果（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水果电池：全店扫描失败 " + e.Message);
            }
        }

        internal static void EnsureAllTags(string reason)
        {
            if (!Active) return;
            try
            {
                int fixedCount = 0;
                for (int i = _known.Count - 1; i >= 0; i--)
                {
                    var it = _known[i];
                    if (!AliveInWorld(it) || it.identifier != FruitId)
                    {
                        _known.RemoveAt(i);   // 已被吃掉/销毁/未放置，剪掉
                        continue;
                    }
                    if (it.IsTag("power_source_item")) { ZeroOutEnergyValue(it); continue; }
                    it.EnableTag("power_source_item");
                    ZeroOutEnergyValue(it);
                    fixedCount++;
                }
                if (fixedCount > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水果电池：补回 " + fixedCount + " 个营养果的电源标签（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 水果电池：标签自愈失败 " + e.Message);
            }
        }

        /// <summary>
        /// 根治：机器电池槽的准入是 `MachineHelper.SetupBatterySlot` 里写死的一个 lambda，
        /// 只认 `power_source_item` 标签。这里在它设置完之后包一层：
        /// 营养果（不管标签在不在）也允许放进去；其余物品完全走原版判定。
        /// </summary>
        [HarmonyPatch(typeof(MachineHelper), nameof(MachineHelper.SetupBatterySlot))]
        internal static class BatterySlotAcceptPatch
        {
            private static void Postfix(GameSlotInventory itemInventoryBattery)
            {
                if (!Active || itemInventoryBattery == null) return;
                try
                {
                    itemInventoryBattery.onSlotAddItemEndFunc = (item, inv, slot) =>
                    {
                        if (item == null || item.identifier != FruitId) return;
                        // 装进槽里就标成"自充电源"
                        try
                        {
                            item.ModifyTag("power_source_item_recharge", delegate (TagState s) { s.Enable().SetInt(0); });
                        }
                        catch { }
                        // ⚠ 2026-11-17（owner：营养果会被「自动换电池」这类 mod 挤出去换成电池）：
                        //   那些 mod 判定「槽里这个是不是电池」通常看 `IsGameItemType("ENERGY_CELL")`
                        //   或 `power_source_item` 标签。我们为了让营养果不被当成电池**卖出**，
                        //   一直主动把 ENERGY_CELL 类型摘掉 —— 于是换电池 mod 认为槽里不是电池，
                        //   就把果子换走。
                        //   现在：**只在电池槽里**临时给它加回 ENERGY_CELL 类型（离开就摘掉），
                        //   这样换电池 mod 眼里它就是一块电池，不会再动它；
                        //   而在槽外它仍然不带该类型，不会被当成电池贩卖/受电池价格事件影响
                        //   （价格事件那边还有 `NegociationData` 的 Postfix 兜着）。
                        try { item.SetGameItemType("ENERGY_CELL"); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水果电池：临时标记 ENERGY_CELL 失败 " + e.Message); }
                        DiagSwitch.Log(Plugin.LogTag + " 水果电池：营养果进入电池槽（" + DescribeSlot(item) + "，已临时标为 ENERGY_CELL 防换电池 mod 挤走）");
                    };
                    itemInventoryBattery.onSlotRemoveItemEndFunc = (item, inv, slot) =>
                    {
                        if (item == null || item.identifier != FruitId) return;
                        // 离开槽位 → 撤掉"自充"标记，这样它又能被当供体换进别的机器
                        try { item.DisableTag("power_source_item_recharge"); } catch { }
                        // 同时摘掉电池槽里临时加的 ENERGY_CELL 类型：槽外它不是电池，
                        // 不能被当电池卖、也不吃电池价格事件。
                        try { item.RemoveGameItemType("ENERGY_CELL"); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 水果电池：营养果离开电池槽（" + DescribeSlot(item) + "）");
                        // 只在 session 里前 3 次打调用栈，用来定位"是谁把它挤出去的"
                        if (_removeTraceCount < 3)
                        {
                            _removeTraceCount++;
                            try
                            {
                                var st = Environment.StackTrace ?? "";
                                var lines = st.Split('\n');
                                var sb = new System.Text.StringBuilder();
                                int taken = 0;
                                foreach (var ln in lines)
                                {
                                    if (ln.Contains("FruitBattery")) continue;
                                    sb.Append(" | ").Append(ln.Trim());
                                    if (++taken >= 8) break;
                                }
                                DiagSwitch.Log(Plugin.LogTag + " 水果电池：挤出去调用栈" + sb);
                            }
                            catch { }
                        }
                    };

                    _batterySlots.GetOrCreateValue(itemInventoryBattery);
                    var original = itemInventoryBattery.mayInventoryAddItemFunc;
                    itemInventoryBattery.mayInventoryAddItemFunc = (item, inv) =>
                    {
                        if (item != null && item.identifier == FruitId) return true;
                        return original == null || original(item, inv);
                    };
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水果电池：电池槽准入接管失败 " + e.Message);
                }
            }
        }

        /// <summary>被我们接管过准入的电池槽实例（用它在 `MayHaveValidInventorySlot` 里做硬放行）。</summary>
        /// <summary>
        /// 被我们接管过准入的电池槽。用 `ConditionalWeakTable`（对方补丁的做法）而不是 HashSet：
        /// 机器会被拆/被卖/被存档重建，HashSet 会一直攥着已销毁的槽实例不放。
        /// </summary>
        private static readonly ConditionalWeakTable<GameSlotInventory, object> _batterySlots =
            new ConditionalWeakTable<GameSlotInventory, object>();

        internal static bool IsBatterySlot(GameSlotInventory slot)
        {
            if (slot == null) return false;
            try { object _; return _batterySlots.TryGetValue(slot, out _); } catch { return false; }
        }

        /// <summary>
        /// 玩家「略略略」2026-11-17：「水果电池用不了了，原本在机器里的还能接着用，新的放不进去了」。
        ///
        /// 准入那一层我们已经放行营养果（`BatterySlotAcceptPatch`），但槽位插入还要过
        /// `GameSlotInventory.MayHaveValidInventorySlot`（GameSlotInventory.cs:352-381）一整套：
        /// 插入锁、ownership、物品自己的 `mayInventoryAddItemFunc`、槽的 `mayInventoryAddItemFunc`、
        /// 以及 `CheckInventorySlotStillValid` 后续的形状/状态判定。任何一环拒绝，玩家看到的就是
        /// 「放不进去」。这里对**已确认是电池槽**的格子、且物品是营养果时直接放行，
        /// 只保留「必须是玩家拥有的」这一个条件。
        /// </summary>
        [HarmonyPatch(typeof(GameSlotInventory), nameof(GameSlotInventory.MayHaveValidInventorySlot))]
        internal static class BatterySlotBypassPatch
        {
            private static bool Prefix(GameSlotInventory __instance, GameItem item, ref bool __result)
            {
                if (!Active || __instance == null || item == null) return true;
                try { if (item.identifier != FruitId) return true; } catch { return true; }
                bool isBattery = false;
                try { isBattery = IsBatterySlot(__instance); } catch { }
                if (!isBattery) return true;
                bool owned = false;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { }
                __result = owned;
                // ⚠ 2026-11-17 修（玩家「我以饱满的热情拥抱生活」：「拖动营养果的时候，贴图会丢失」）：
                //   这里以前会在**判定函数里**调 `ReapplyPowerTags`（EnableTag / SyncEnergyTags /
                //   ZeroOutEnergyValue / 打日志）。`MayHaveValidInventorySlot` 在拖拽时是**每帧**被
                //   反复调用的热路径，在它里面改标签会让物品的视觉/形状缓存反复失效 ——
                //   表现就是拖动时贴图消失。判定函数必须保持**无副作用**：这里只读不写。
                //   标签该补的地方是「真正进入电池槽」那个回调（onSlotAddItemEndFunc），
                //   以及 `DirectoryMaster.Item` 的工厂后置，不在这里。
                if (!owned)
                {
                    if (_bypassLog++ < 3)
                        DiagSwitch.Warn(Plugin.LogTag + " 水果电池：这颗营养果不是玩家拥有的，电池槽拒收");
                }
                return false;
            }
        }

        private static int _bypassLog;

        /// <summary>
        /// 直接把「机器这一轮取电」整段接管：电池槽里是营养果时，
        /// 不再走原版那套（那套中间还有若干按 `power_source_item` 标签过滤的地方），
        /// 由我们扣营养、返回结果。顺便打诊断日志，方便定位"夜里被换回能量电池"。
        /// </summary>
        [HarmonyPatch(typeof(MachineHelper), nameof(MachineHelper.TryDrawCyclePower))]
        internal static class DrawCyclePowerPatch
        {
            private static bool Prefix(GameItem machine, GameSlotInventory batterySlot, ref bool __result)
            {
                if (!Active || batterySlot == null) return true;
                var item = batterySlot.childItem;
                if (item == null) return true;
                if (item.identifier != FruitId)
                {
                    return true;
                }

                try
                {
                    int usage = MachineryHelper.GetMachinePowerUsage(machine);
                    int energy = GetEnergy(item);
                    if (energy >= Mathf.Max(1, usage))
                    {
                        SetEnergy(item, energy - Mathf.Max(1, usage));
                        __result = true;
                        if (_drawLogCount++ % 20 == 0)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 水果电池：供电 " + (machine != null ? machine.identifier : "?")
                                      + " " + usage + " 电量，剩 " + GetEnergy(item) + "（营养 "
                                      + GetCalories(item) + " 千卡）");
                        }
                    }
                    else
                    {
                        __result = false;
                        if (_drawFailLogCount++ >= 3) return false;
                        DiagSwitch.Log(Plugin.LogTag + " 水果电池：电量不够 " + (machine != null ? machine.identifier : "?")
                                  + "（需要 " + Mathf.Max(1, usage) + "，剩 " + energy + "）");
                    }
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水果电池：取电接管失败 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>
        /// 电量标签（和能量电池同一套标签，但没有 ENERGY_CELL 类型，所以买卖/价格事件都不受影响）。
        /// 1 点电量 = 10 千卡营养；营养同步写回，但**最低留 10 千卡**——
        /// 0 千卡的食物会被原版当"坏掉/无效"处理并从槽里清掉，这就是"过夜自己弹出来"的直接原因。
        /// </summary>
        private static int GetEnergy(GameItem item)
        {
            // 没有电量标签：电量 = 热量 ÷ 10，现场折算（见 GetAvailableEnergyFromItem 前缀）。
            return Mathf.Max(0, GetCalories(item) / NutritionPerKj);
        }

        private static void SetEnergy(GameItem item, int energy)
        {
            // owner 定稿：营养果**没有电**，喂的是热量。这里只是"电量换算成热量"再写回热量。
            if (energy <= 0)
            {
                // ⚠ 营养见底时**不销毁**：这段代码是在原版取电 / 电池槽逻辑里被调用的，
                // 槽内 Destroy 会破坏原版对槽位的假设；而且 0 千卡的食物会被原版当坏掉直接清掉。
                // 让它停在「最后 1 点电」（= NutritionPerKj 千卡），玩家能看到一颗快空了的果子。
                SetCaloriesFromPower(item, NutritionPerKj);
                if (_emptyLogCount++ < 3)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水果电池：营养见底，只够再供 1 点电（" + item.identifier + "）");
                }
                return;
            }
            SetCaloriesFromPower(item, energy * NutritionPerKj);
        }
        /// <summary>
        /// owner 定稿：**营养果身上没有任何"电"**——没有 energy / max_energy 标签，
        /// tooltip 也没有能源条（见 HideEnergyTooltipPatch）。机器要电时，我们按
        /// 「热量 ÷ 10」现场折算（见下面几个 PowerHelper 前缀），所以只需要保留
        /// `power_source_item`（进槽准入）与 `power_source_item_bandwidth`（取电速率）两个标签。
        /// </summary>
        private static void SyncEnergyTags(GameItem item, bool fromCalories)
        {
            try
            {
                if (item.IsTag("power_source_item_energy")) item.DisableTag("power_source_item_energy");
                if (item.IsTag("power_source_item_max_energy")) item.DisableTag("power_source_item_max_energy");
                item.ModifyTag("power_source_item_bandwidth", delegate (TagState s) { s.Enable().SetInt(10); });
                if (item.IsTag("BREEDER_POWER_SOURCE_ITEM_TAG")) item.DisableTag("BREEDER_POWER_SOURCE_ITEM_TAG");
            }
            catch { }
        }
        private static int _drawLogCount;
        private static int _removeTraceCount;
        private static int _drawFailLogCount;
        private static int _canDrawFailLogCount;
        private static int _emptyLogCount;

        private static string DescribeSlot(GameItem item)
        {
            try
            {
                var parent = item.parentInventory;
                var owner = parent != null ? parent.GetParentItem() : null;
                return (owner != null ? owner.identifier : "?") + " / 营养 " + (item.IsTag(FoodItemHelper.CALORIE_VALUE_TAG)
                    ? item.GetTagReadonly(FoodItemHelper.CALORIE_VALUE_TAG).GetInt() : 0) + " 千卡";
            }
            catch { return "?"; }
        }

        /// <summary>
        /// 硬闸：AutoBatterySwap（以及任何用 `GraphUtils.SwapItemsInPlace` 换电池的 mod）
        /// 会把槽里的营养果当成"电量不足的旧电池"和能量电池原地互换，营养果就被 Expel 出去。
        /// 这里直接拦掉"把营养果从电池槽里换出去"这种交换：
        ///   · target（要被换走的那个）是营养果 → 拒绝，保持原样；
        ///   · 反方向（营养果当供体换进去）照旧允许。
        /// </summary>
        [HarmonyPatch(typeof(GraphUtils), nameof(GraphUtils.SwapItemsInPlace))]
        internal static class BlockFruitEvictionPatch
        {
            private static bool Prefix(GameItem source, GameItem target)
            {
                if (!Active) return true;
                try
                {
                    var beingRemoved = target;
                    if (beingRemoved == null || beingRemoved.identifier != FruitId) return true;
                    var parent = beingRemoved.parentInventory as GameSlotInventory;
                    if (parent == null) return true;   // 不在电池槽里，正常交换

                    DiagSwitch.Log(Plugin.LogTag + " 水果电池：拦下一次把营养果换出电池槽的交换（对方 "
                              + (source != null ? source.identifier : "?") + "）");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水果电池：换电拦截失败，放行 " + e.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayTagPatch
        {
            private static void Postfix() { EnsureAllTags("开门"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightTagPatch
        {
            private static void Postfix() { EnsureAllTags("入睡"); }
        }

        // ---------------------------------------------------------------- 电池价格事件不吃到营养果
        /// <summary>
        /// 原版「电池价格上涨/下跌」这类事件的数据是 `NegociationData(itemType, value, …)`，
        /// 判定入口就是 `IsNegociationDataAffectItem`：拿 itemType 和物品的 GameItemType 比。
        /// 营养果本来就不是 ENERGY_CELL，但这里再显式挡一层：
        /// 只要事件是针对 ENERGY_CELL 的，营养果一律不受影响。
        /// </summary>
        [HarmonyPatch(typeof(NegociationData), nameof(NegociationData.IsNegociationDataAffectItem))]
        internal static class BatteryPriceEventPatch
        {
            private static bool Prefix(NegociationData __instance, GameItem gameItem, ref bool __result)
            {
                if (!Active || __instance == null || gameItem == null) return true;
                if (gameItem.identifier != FruitId) return true;
                if (!"ENERGY_CELL".Equals(__instance.itemType)) return true;
                __result = false;
                return false;
            }
        }

        /// <summary>
        /// 营养果不是真的电池：旁边有充电方块（powerblock）时，
        /// 原版会对相邻的 power_source_item 调 `ChargeBattery` 给它"充电"。
        /// 营养果没有电量类标签，充它没有意义，这里直接跳过。
        /// </summary>
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.ChargeBattery), new[] { typeof(GameItem), typeof(int), typeof(bool) })]
        internal static class NoPassiveChargePatch
        {
            private static bool Prefix(GameItem gameItem)
            {
                if (!Active || gameItem == null) return true;
                return gameItem.identifier != FruitId;
            }
        }

        // ------------------------------------------------ 电量 = 热量/10（实时折算，不落标签）
        /// <summary>
        /// 原版所有"还剩多少电"的查询都读 `power_source_item_energy` 标签；营养果现在**没有这个标签**
        /// （owner：果子不该有电），所以这些查询按热量实时折算：可用电量 = 热量 ÷ 10（带宽默认 10）。
        /// </summary>
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.GetAvailableEnergyFromItem))]
        internal static class AvailableEnergyPatch
        {
            private static bool Prefix(GameItem powerSourceItem, bool useBandwidth, ref int __result)
            {
                if (!Active || powerSourceItem == null || powerSourceItem.identifier != FruitId) return true;
                int kj = GetCalories(powerSourceItem) / NutritionPerKj;
                int bandwidth = 10;
                try { bandwidth = powerSourceItem.GetTagReadonly("power_source_item_bandwidth").GetInt(); } catch { }
                if (bandwidth <= 0) bandwidth = 10;
                __result = useBandwidth ? Mathf.Min(bandwidth, kj) : kj;
                return false;
            }
        }

        /// <summary>原版"消耗电"的入口：对营养果改成扣热量（1 千焦电力 = 10 千卡营养）。</summary>
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.TryRemoveEnergy))]
        internal static class RemoveEnergyPatch
        {
            private static bool Prefix(GameItem powerSourceItem, int desiredEnergy, bool useBandwidth, ref int __result)
            {
                if (!Active || powerSourceItem == null || powerSourceItem.identifier != FruitId) return true;
                int kj = GetCalories(powerSourceItem) / NutritionPerKj;
                int bandwidth = 10;
                try { bandwidth = powerSourceItem.GetTagReadonly("power_source_item_bandwidth").GetInt(); } catch { }
                if (bandwidth <= 0 || !useBandwidth) bandwidth = kj;
                int drawn = Mathf.Min(Mathf.Max(0, desiredEnergy), Mathf.Min(bandwidth, kj));
                if (drawn > 0) SetEnergy(powerSourceItem, kj - drawn);
                __result = drawn;
                return false;
            }
        }

        /// <summary>
        /// owner 定稿：营养果不该有电——水果电池的效果是"把果子热量当电用"。
        /// 所以营养果身上**没有** energy / max_energy 标签，tooltip 也不画能源条（本补丁），
        /// 电量在需要的地方按「热量 ÷ 10」现场折算，且电量不计价
        /// （POWER_SOURCE_ITEM_VALUE_PERCENT_INT = 0，见 ZeroOutEnergyValue）。
        /// </summary>
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.CreatePowerSourceItemTooltip))]
        internal static class HideEnergyTooltipPatch
        {
            private static bool Prefix(GameItem item)
            {
                if (!Active || item == null) return true;
                return item.identifier != FruitId;   // 营养果：不画能源状态
            }
        }
        // ---------------------------------------------------------------- 实际扣营养
        [HarmonyPatch(typeof(PowerHelper), nameof(PowerHelper.DrawPowerSource))]
        internal static class DrawPatch
        {
            private static bool Prefix(GameItem gameItem, int amount, ref bool __result)
            {
                if (!Active || gameItem == null || gameItem.identifier != FruitId) return true;
                int need = Mathf.Max(0, amount) * NutritionPerKj;
                int have = GetCalories(gameItem);
                if (need <= 0)
                {
                    __result = false;
                    return false;
                }
                if (have < need)
                {
                    __result = false;
                    return false;
                }
                if (have <= need)
                {
                    // 榨干最后一点：SetEnergy(0) 会把营养压到 NutritionPerKj（只够 1 点电），不销毁
                    SetEnergy(gameItem, 0);
                    __result = true;
                    return false;
                }
                SetCaloriesFromPower(gameItem, have - need);
                __result = true;
                DiagSwitch.Log(Plugin.LogTag + " 水果电池：供 " + amount + " 电量，营养 " + have + " → "
                          + GetCalories(gameItem) + " 千卡");
                return false;
            }
        }
    }
}














