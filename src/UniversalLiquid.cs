using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 万能液体（-1，绿，花 1 点）—— 2026-11-21 国家特质设计稿「俄罗斯」。
    ///
    /// owner 原文（照抄）：
    ///   万能液体 -1
    ///   你可以将努特加当做螺丝刀/等离子切割机/剪线钳/模组提取器使用。初始携带一瓶努特加。
    ///
    /// 反编译核实的原版口径：
    ///   · 努特加 item id = `nudka`（`FoodItemDirectory.cs:36` 注册，工厂 `:348-372`）：
    ///     unitValue 85、类型 ALCOHOL + SUBSTANCE、`ConsumableHelper.InitAlcohol(item, 4)`，
    ///     自带一条「往容器里倒」的用法（`WaterHelper.CanPourNudka` → `PourNudka`，倒完瓶子 Destroy）。
    ///     它本身**不是** TOOL，也没有任何工具用法。
    ///   · 四个工具的用法全在「源物品」一侧的三个委托上（`GameItem.cs:1012-1019` / `:1055-1062` / `:1086-1091`：
    ///     `mayThisTargetItemFunc` / `canThisTargetItemFunc` / `onThisTargetItemFunc`），
    ///     而 `GameItemFunc.cs:114-115` 的初始值是恒 false 的哑委托，
    ///     `InvokeAllReduce(..., BoolReduceOR)` 按**调用列表 OR** 归约 —— 所以我们把工具那三个委托
    ///     Combine 到努特加的链上就能并存：努特加原有的「倒进容器」判据返回 false 时，
    ///     工具的判据照样能把这次拖拽接住。
    ///   · 目标一侧是空的（`BROKEN_MACHINE_TAG` 的机器、`MODULE_STUCK_TAG` 的模组都没有
    ///     `mayItemTargetItemFunc` 之类的反向限制），所以只要源物品放行就能拖上去。
    ///   · 工具那三个委托**不持有工具本身**（形参 `s` 就是被拖的物品），
    ///     并且原版这几个处理函数都不销毁来源工具（`MachineBrokenHelper.cs:128-186`、`ToolDirectory.cs:148-163`），
    ///     所以努特加用它们不会把自己用掉。
    ///
    /// 四个工具各自负责什么（决定玩家拿到手能做什么）：
    ///   · `screwdriver`（螺丝刀）：坏机器 → 拧出螺丝（丢 `nuts_metal`、机器降价 33%）；
    ///     `system_module_ruined` → 拆成 common_electronic + printer_plastic + junk；
    ///     `ADV_GUN_TAG` → `GunHelper.DisassembleWeapon`（拆枪）。
    ///   · `welder`（= 中文「等离子切割机」，`ToolDirectory.cs:95-113`）：坏机器 → 出 `scrap_metal` 并**销毁机器**。
    ///   · `wire_cutter`（剪线钳）：坏机器 → 剪出 `wire`；活的动物 → 阉割（原版就这么写，照搬）。
    ///   · `module_extractor_advanced`（模组提取器（高级））：卡住的模组 → `ModuleHelper.SetModuleUnstuck`。
    ///
    /// 用**高级**提取器而不是基础版的理由：基础版挂 `UseCountHelper.InitUseCountItem(item, 6, …)`
    /// （`ModuleDirectory.cs:959`），限 6 次且读的是 `UseCountHelper.CanUse(源物品)` 的计数标签；
    /// 努特加是消耗品，没有那套计数/耐久 UI，套上去只会变成「用着用着突然不能用了、也不显示为什么」。
    /// 高级版（`:963-981`）不限次，语义最干净。要改回 6 次就把下面列表里的 id 换成 `module_extractor`。
    ///
    /// 落地方式：
    ///   1. 后置 `FoodItemDirectory.Nudka()` —— 每一次造出努特加（开局送、拾荒客卖、开箱、读档重建）
    ///      都走这个工厂（`DirectoryMaster.Item` → `DirectoryMaster.Create&lt;GameItem&gt;` → 工厂），
    ///      在这一刻把四个工具的委托并进去；
    ///   2. 读档再扫一遍存量（老存档里已经在手上的那瓶）；
    ///   3. 开局送 2 瓶（`StartingOptions.OnNewGame` 里调用，与其它开局发货同一时机；owner 2026-11-28）。
    ///
    /// ⚠ 不能用「`GameItem.SetGameItemType("ALCOHOL")` 后置」这一招（禁酒令 Prohibition 用的是那招）：
    /// 努特加的工厂在 `:354` 打 ALCOHOL 类型、`:359` 才**赋值**（不是 Combine）自己的倒酒委托，
    /// 那一刻并进去的委托会被 `:359` 的赋值整个冲掉。
    /// </summary>
    internal static class UniversalLiquid
    {
        /// <summary>努特加（英文 Nudka）。</summary>
        internal const string NudkaId = "nudka";

        /// <summary>标记「这瓶努特加已经并入过工具用法」，防重复 Combine。</summary>
        internal const string Tag = "DSP_UNIVERSAL_LIQUID_TAG";

        /// <summary>开局携带瓶数。owner 2026-11-28：「改为开局给两瓶」（原设计稿/CSV 都写一瓶）。</summary>
        internal const int StartBottleCount = 1;   // 2026-12-08 owner 削弱：开局 2 瓶 → 1 瓶（回到原始设计稿）

        /// <summary>要并入的工具（第四个是高级提取器，理由见类注释）。</summary>
        private static readonly string[] SourceToolIds =
        {
            "screwdriver",
            "welder",
            "wire_cutter",
            "module_extractor_advanced",
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkUniversalLiquid);

        private static Func<GameItem, GameItem, bool> _may;
        private static Func<GameItem, GameItem, bool> _can;
        private static Action<GameItem, GameItem> _on;
        private static bool _built;
        private static bool _building;

        /// <summary>
        /// 一次性把四个工具的「源物品侧」三个委托抓出来缓存。
        /// 用 `DirectoryMaster.Create&lt;GameItem&gt;`（而不是 `DirectoryMaster.Item`）：后者会额外做
        /// `PermitHelper.OnNewItemCreated` + `PlayerStore.GetUniqueID` 这两件事，而我们只是借用委托、
        /// 这件临时物品不会进任何物品栏。
        /// </summary>
        private static void EnsureDelegates()
        {
            if (_built || _building) return;
            _building = true;
            try
            {
                // ⚠ 2026-12-14 玩家「忘记时间」：「万能液体不能对报废机器使用」。
                //   根因：`mayThisTargetItemFunc` / `canThisTargetItemFunc` 是**多播委托**，
                //   直接 `Delegate.Combine` 后**单次调用只会返回最后一个委托的结果**
                //   （多播 Func 的返回值 = 最后一个订阅者）⇒ 四个工具里只有最后那个
                //   （`module_extractor_advanced`）的判定真正生效，螺丝刀 / 等离子切割机 / 剪线钳的
                //   目标判定全被吞掉。表现就是“有的目标能用、报废机器这类不能用”。
                //   修法：逐个工具存进列表，自己做**OR 归约**（任一工具认这个目标即可）；
                //   `onThisTargetItemFunc` 是 Action，本来就是全部执行，保持 Combine。
                var mayList = new List<Func<GameItem, GameItem, bool>>();
                var canList = new List<Func<GameItem, GameItem, bool>>();
                Action<GameItem, GameItem> on = null;
                var found = new List<string>();

                foreach (var id in SourceToolIds)
                {
                    GameItem tool = null;
                    try
                    {
                        tool = DirectoryMaster.Create<GameItem>(id);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 万能液体：造不出工具 " + id + " —— " + e.Message);
                    }
                    if (tool == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 万能液体：工具 " + id + " 没造出来，这一条用法缺失");
                        continue;
                    }

                    if (tool.mayThisTargetItemFunc != null) mayList.Add(tool.mayThisTargetItemFunc);
                    if (tool.canThisTargetItemFunc != null) canList.Add(tool.canThisTargetItemFunc);
                    on = (Action<GameItem, GameItem>)Delegate.Combine(on, tool.onThisTargetItemFunc);
                    found.Add(id);
                }

                if (mayList.Count == 0 || canList.Count == 0 || on == null)
                {
                    Debug.LogError(Plugin.LogTag + " 万能液体：一个工具的用法都没抓到，特质无效");
                    return;
                }

                _may = (s, t) =>
                {
                    for (int i = 0; i < mayList.Count; i++)
                    {
                        try { if (mayList[i] != null && mayList[i](s, t)) return true; } catch { }
                    }
                    return false;
                };
                _can = (s, t) =>
                {
                    for (int i = 0; i < canList.Count; i++)
                    {
                        try { if (canList[i] != null && canList[i](s, t)) return true; } catch { }
                    }
                    return false;
                };
                _on = on;
                _built = true;
                DiagSwitch.Log(Plugin.LogTag + " 万能液体：已并入用法 " + string.Join("/", found.ToArray())
                          + "（may/can 按 OR 归约，" + canList.Count + " 条判定）");
            }
            catch (Exception e)
            {
                Debug.LogError(Plugin.LogTag + " 万能液体：抓工具用法失败 " + e);
            }
            finally
            {
                _building = false;
            }
        }

        /// <summary>
        /// 已经在本进程里挂过委托的**实例**（程序审计 2026-11-27 指出的隐患）：
        /// `Tag` 是存档字段、能跨天存活，但我们换天会先摘 tag 再 `Apply` 重挂；
        /// 若这一瓶当天**并没有被重建**（委托还在），重挂就会让 `Delegate.Combine` 叠第二次 ——
        /// `onThisTargetItemFunc` 是 `Action`（不像 may/can 走 OR 归约）⇒ **用一次工具触发两次**。
        /// 所以按**实例**记录，挂过的实例直接跳过。
        /// </summary>
        private static readonly HashSet<GameItem> _attached = new HashSet<GameItem>();

        /// <summary>
        /// 换存档/读档复位（2026-12-16 深审 P2）：`_attached` 装的是 `GameItem`，而它没有覆写
        /// Equals/GetHashCode ⇒ 按**引用**比较。换档后旧档那些实例被永久持有（连同委托闭包与旧档
        /// 物品图），新档实例是新对象也不会误命中 —— 纯粹是持续泄漏。
        /// 挂进 `Plugin` 的读档入口（与 WildRation / Vanessa / TheyreMillions / Byproduct /
        /// MutualChoice 同一排）。真正的幂等靠物品上的 `Tag`（存档内持久），清集合不会导致重复 Combine。
        /// </summary>
        internal static void ResetSession()
        {
            try { _attached.Clear(); } catch { }
        }

        /// <summary>把四个工具的用法并到一瓶努特加上（幂等，靠 <see cref="Tag"/> + `_attached` 双保险）。</summary>
        internal static void Apply(GameItem item)
        {
            if (!Active) return;
            if (item == null) return;
            try
            {
                if (!string.Equals(item.identifier, NudkaId, StringComparison.Ordinal)) return;
                if (item.IsTag(Tag) && _attached.Contains(item)) return;   // 本实例已挂过：绝不再 Combine
                EnsureDelegates();
                if (!_built) return;

                item.EnableTag(Tag);
                // 2026-12-08 玩家 Wrcb：「点了万能液体之后给努特加加个工具词条，能放工具箱里」。
                // 原版 `ToolboxHelper.IsToolboxCompatible`（ToolboxHelper.cs:105）的放行条件里
                // 就有 `!item.IsTag("TOOLBOX_ITEM_TAG")` —— 打这个标签即可，不用改原版判定
                //（原版 `AnimalMarkHelper.cs:147/164` 给「笔」也是同一手法）。EnableTag 幂等。
                try { if (!item.IsTag("TOOLBOX_ITEM_TAG")) item.EnableTag("TOOLBOX_ITEM_TAG"); } catch { }
                _attached.Add(item);
                item.mayThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.mayThisTargetItemFunc, _may);
                item.canThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.canThisTargetItemFunc, _can);
                item.onThisTargetItemFunc = (Action<GameItem, GameItem>)Delegate.Combine(item.onThisTargetItemFunc, _on);
                DiagSwitch.Log(Plugin.LogTag + " 万能液体：这瓶努特加现在能当螺丝刀/等离子切割机/剪线钳/模组提取器用");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 万能液体：给努特加挂用法失败（"
                                 + (item != null ? item.identifier : "?") + "）" + e.Message);
            }
        }

        /// <summary>读档 / 老存档兼容：把已经在手上的努特加补上工具用法。</summary>
        internal static void SweepOwned(string reason)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                int patched = 0;
                var seen = new HashSet<GameItem>();
                var all = new List<GameItem>();

                // ⚠ 2026-11-28（#19 同类风险，程序审计指出）：`GetAllItems()` 不含随身三个口袋/背包，
                //   努特加放随身（owned 可放）时读档/换天扫不到 → 委托挂不上 → 第二天失效。
                //   照 `MagicianPiper.cs:53-57` 的写法把随身容器也纳入，并递归子物品。
                try
                {
                    foreach (var it in entry.GetAllItems()) if (it != null) all.Add(it);
                }
                catch { }
                var containers = new List<GraphNodeStorage>();
                try
                {
                    if (entry.afterhourInventory != null) containers.Add(entry.afterhourInventory);
                    if (entry.afterhourPocketSlotInvLeft != null) containers.Add(entry.afterhourPocketSlotInvLeft);
                    if (entry.afterhourPocketSlotInvRight != null) containers.Add(entry.afterhourPocketSlotInvRight);
                    if (entry.afterhourPocketSlotInvBackpack != null) containers.Add(entry.afterhourPocketSlotInvBackpack);
                }
                catch { }
                foreach (var c in containers)
                {
                    try
                    {
                        var items = GraphUtils.FindAllChildrenType<GameItem>(c);
                        if (items != null) foreach (var it in items) if (it != null) all.Add(it);
                    }
                    catch { }
                }

                foreach (var item in all)
                {
                    if (item == null) continue;
                    if (!seen.Add(item)) continue;
                    if (!string.Equals(item.identifier, NudkaId, StringComparison.Ordinal)) continue;
                    bool before = item.IsTag(Tag);
                    // ⚠ 2026-11-27（#19「万能液体第二天失效」）根因：`Tag` 是**存档字段**、
                    //   四个 onXxxSlotItemFunc 委托**不进存档** ⇒ 跨天实例重建后 tag 在、委托没了，
                    //   `Apply` 会被 tag 守卫挡回去 → 第 2 天失效。
                    //   ⚠ 但「一律先摘 tag 再挂」有副作用（程序审计指出）：若这瓶当天**没被重建**，
                    //   Action 类委托会被 Combine 两次 → 一次使用触发两次。所以这里先看实例是否已挂过：
                    //     · 已挂过（`_attached` 里有）→ 委托还在，整段跳过；
                    //     · 没挂过（重建后的新实例）→ 摘 tag 让 Apply 重新 Combine。
                    if (before && _attached.Contains(item)) continue;
                    if (before) { try { item.DisableTag(Tag); } catch { } }
                    Apply(item);
                    if (!before && item.IsTag(Tag)) patched++;
                }
                if (patched > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 万能液体：已给 " + patched + " 瓶存量努特加补上工具用法（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 万能液体：扫描存量努特加失败 " + e.Message);
            }
        }

        /// <summary>上次没发出去、等换天补发的瓶数（技能 §60：真放下才算数）。</summary>
        internal const string OwedKey = "dsp_universal_liquid_owed_v1";

        /// <summary>幂等标记：努特加只在开局发一次（owner 2026-11-29，同蛇油/洗钱口径）。</summary>
        private const string GrantedKey = "dsp_universal_liquid_granted";

        /// <summary>开局送努特加（owner 2026-11-28：两瓶）—— 只发一次（GrantedKey 幂等）。</summary>
        internal static void GrantAtStart()
        {
            if (!Active) return;
            if (ModData.GetBool(GrantedKey, false)) return;   // 局中再拿到也不再发（2026-11-29 修复重发 bug）
            ModData.SetInt(OwedKey, Fill(StartBottleCount));
            ModData.SetBool(GrantedKey, true);
        }

        /// <summary>换天补发：把上次没落地的瓶数再试一次；放不下就继续欠着，**不会重复发**。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                // ⚠ 2026-11-27（#19）：以前只在读档（Plugin.cs:421-422）补挂委托，**跨天没有重挂点**，
                //   而起床后物品实例重建、运行期委托丢失 ⇒ 第 2 天失效。这里每次换天也扫一遍
                //   （SweepOwned 幂等：tag 已在也会先摘再挂）。
                try { SweepOwned("换天"); } catch { }
                try
                {
                    int owed = ModData.GetInt(OwedKey, 0);
                    if (owed <= 0) return;
                    int left = Fill(owed);
                    ModData.SetInt(OwedKey, left);
                    DiagSwitch.Log(Plugin.LogTag + " 万能液体：换天补发，" + (owed - left) + " 瓶已放下"
                              + (left > 0 ? "，" + left + " 瓶仍没放下" : ""));
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 万能液体：补发失败 " + e.Message); }
            }
        }

        /// <summary>发 count 瓶，返回**没放下**的瓶数（放不下的已销毁，不留孤儿）。</summary>
        private static int Fill(int count)
        {
            int made = 0;
            int failed = 0;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var item = ItemSpawner.Spawn(NudkaId);
                    if (item == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 万能液体：造不出 " + NudkaId);
                        break;
                    }
                    Apply(item);
                    // ⚠ 同 §60：`MoveItemToInventory` 是 void，只有 `parentInventory != null` 才算真放下。
                    try { ModHelper.MoveItemToInventory(item); } catch { }
                    if (item.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(item); } catch { } }
                    if (item.parentInventory != null)
                    {
                        made++;
                    }
                    else
                    {
                        failed++;
                        DiagSwitch.Warn(Plugin.LogTag + " 万能液体：第 " + (i + 1) + " 瓶没放进任何容器（仓库满？），已销毁，等换天补发");
                        try { item.Destroy(); } catch { }
                    }
                }
                catch (Exception e)
                {
                    failed++;
                    Debug.LogWarning(Plugin.LogTag + " 万能液体：发第 " + (i + 1) + " 瓶失败 " + e.Message);
                }
            }
            DiagSwitch.Log(Plugin.LogTag + " 万能液体：发了 " + made + " 瓶努特加" + (failed > 0 ? "，" + failed + " 瓶没放下" : ""));
            return failed;
        }

        /// <summary>努特加刚被造出来的那一刻（`FoodItemDirectory.cs:348` 的工厂出口）。</summary>
        [HarmonyPatch(typeof(FoodItemDirectory), "Nudka")]
        internal static class NudkaCreatedPatch
        {
            private static void Postfix(GameItem __result) { Apply(__result); }
        }
    }
}
