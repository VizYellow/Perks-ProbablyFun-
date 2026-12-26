using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 拾荒无人机「多两只手」= 夜里多两个口袋：口袋#3 在 口袋1 下面、口袋#4 在 口袋2 下面。
    ///
    /// 做法（owner 定稿的方案 A：**一次性接管构建**，不做任何事后拆改）：
    ///   · `EmporiumEntry.SetupAfterhourInv`（EmporiumEntry.cs:1952-1979）用 Prefix 整段接管、返回 false，
    ///     原版那段构建**根本不执行**；我们照着它的写法一次建出最终形态：
    ///       地面 | 口袋1 + 口袋#3 | 背包 | 口袋2 + 口袋#4
    ///     （后两列是 `GridPixelElement(1,2)` 竖叠两个口袋面板，行顺序 = 原版 地面/口袋1/背包/口袋2）。
    ///   · 可见性只在**特质确定生效后的那个官方生命周期点判一次**：
    ///     新局 `ModHook.OnNewGameStarted`、读档 `ModHook.OnGameLoadedLate`（两者都经由 StartingOptions / Plugin）。
    ///     没这个特质就把 #3/#4 两个面板从格子里摘掉 —— 布局与没有这个特质时一致。
    ///     之后再没有任何补挂、自我修复、每次打开切换。
    ///   · 回店结算：原版 `TransferAfterhourToInv`（:1852）只搬 背包/口袋2/口袋1，我们补搬 #3、#4。
    ///
    /// ⚠ 2026-12-19 修「和别的补丁同开时多口袋不生效」（玩家线上反馈）：
    ///   旧判据只要 `EmporiumEntry.SetupAfterhourInv` 上挂着**任何**别的程序集的补丁（prefix/postfix/transpiler 任一）
    ///   就整局「让路」，多口袋不加。实测分两类，都不是「布局被抢」：
    ///     · **Postfix**（例：PerkPlus `3838252486` 的 `JunkerPlus`，只改 `afterhourPocketSlotInvBackpack`
    ///       的 `stealUI` / `mayInventoryAddItemFunc`）—— Harmony 2 在 prefix 返回 false 时仍会执行 postfix
    ///       （`0Harmony` 的 `MethodCreator.cs:143-152`：skip 标签就放在 `AddPostfixes` 之前），
    ///       所以接管原版并不会吞掉对方 ⇒ 不该让路；
    ///     · **Transpiler**（例：拾荒工具升级 `3829922293` v2.8.11 的 `FieldOptions.Transpiler`，
    ///       把地面 `new GameGridInventory(12, 9)` 换成可配置的 12~24 × 9~10）—— 我们接管后原版方法体
    ///       不执行，它的改写就丢了；但它只改**地面尺寸**，不碰口袋布局。
    ///   现在：Postfix 直接不算冲突；Prefix / Transpiler 走**合并模式**——原版 + 对方照跑，
    ///   我们在 `SetupPostfix` 里把原版建好的口袋面板就地改成 1×2 格（上=原口袋、下=#3/#4），
    ///   地面/背包/口袋 1、2 沿用原对象。
    /// </summary>
    internal static class ScavDronePockets
    {
        private const string Pocket3Key = "dsp_scav_drone_pocket3";
        private const string Pocket4Key = "dsp_scav_drone_pocket4";
        /// <summary>存档内标记：这个档到底「要不要多口袋」（1/0）。用来区分换档和天赋商店重放。</summary>
        private const string WantKey = "dsp_scav_drone_want";

        private static MachineryPanelRow _row;
        private static MachineryPanel _panel1;
        private static MachineryPanel _panel2;
        private static GridPixelElement _col1;
        private static GridPixelElement _col2;
        /// <summary>两个「列外壳」面板（外面再包一层，里面才是竖叠的两个口袋）。</summary>
        private static GameSlotInventory _pocket3;
        private static GameSlotInventory _pocket4;
        private static GameSlotInventory _pocket1;
        private static GameSlotInventory _pocket2;
        private static GameGridInventory _ground;
        private static GameSlotInventory _bag;
        private static PixelWindow _window;
        /// <summary>合并模式：已经并过口袋的那个窗口（同一窗口不重复并）。</summary>
        private static PixelWindow _mergedWindow;
        /// <summary>合并模式的布局失败只打一条可见 WARN（默认关的诊断日志玩家看不到）。</summary>
        private static bool _mergeWarned;
        /// <summary>本次会话接管构建的次数（诊断用）。</summary>
        private static int _builds;
        /// <summary>#3/#4 是否已挂进格子：1=挂 0=摘 -1=还没决定。</summary>
        private static int _state = -1;
        /// <summary>特质是否已经问过一次（生命周期点到了）。</summary>
        private static bool _decided;
        private static bool _want;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkScavDrone);

        /// <summary>
        /// 换档复位（2026-12-22 债 SS-1）：上面那一串 static 全是**上一档的实体引用**
        /// （面板行 / 面板 / 列 / 槽格 / 落地 / 背包 / 窗口）。同进程换档时它们不会被自动清掉，
        /// 而 `_row` 是普通 C# 对象（`PixelElement` 在稳定版 dump 里是 interface），`_row != null`
        /// 只证明「这一档建过一次面板」，**不是存活判据**（旧 :271 就是这么写的）⇒
        /// 换档后 `RetryTakeover` 永久早退、4 口袋不重建。由 `Plugin.HandleGameLoaded` 的复位排调用。
        /// </summary>
        internal static void ResetSession()
        {
            try
            {
                _row = null;
                _panel1 = null; _panel2 = null;
                _col1 = null; _col2 = null;
                _pocket1 = null; _pocket2 = null;
                _pocket3 = null; _pocket4 = null;
                _ground = null; _bag = null;
                _window = null; _mergedWindow = null;
                _hookedPockets.Clear();
                _distributing = false;
                _state = -1;
                _decided = false;
                _want = false;
                DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：换档复位（上一档的窗口/面板/槽格引用全部作废）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：换档复位失败 " + e.Message); }
        }

        /// <summary>
        /// **摘除回滚**：`dsp_scav_drone` 被心灵重编程器 / 保护性失忆摘掉后调用。
        ///
        /// 债：额外口袋 #3/#4 是「一次性接管构建」出来的持久对象，摘掉特质后没有任何钩子会收它；
        /// 而且存档标记 WantKey 还是 1 → 重载后 `OnGameReady` 走 `stored == 1` 的「同档重放」分支，
        /// 把 `_want` 又设回 true → 口袋永远留着（重载也不消失）。
        ///
        /// 做法：
        ///   ① 先写 `ModData.SetInt(WantKey, 0)`、`_want = false`（即使下面收敛失败，重载也不会再当成要口袋）；
        ///   ② 只对「当前这一档、我们的窗口还活着」的实例动手（静态引用可能指向上一档）；
        ///   ③ 先搬空 #3/#4 再摘（Detach 只解除父子关系，**不会搬走物品**）：
        ///      原版 `TryAddToPlayerInv`（背包→主物品栏→展示柜）→ 整叠 `GraphUtils.TryAcceptAll`
        ///      （原版那个是单件 TryAccept，堆叠可能只搬 1 个）→ 当前夜间地面 `afterhourInventory`
        ///      （夜里看得见，打烊时原版 `TransferAfterhourToInv` 会 Expel 回玩家）。
        ///      任一只搬不空 → **不摘口袋**，打真 WARN：宁可口袋多留一会儿，也不让物品失联；
        ///      ⚠ 不用 `GraphUtils.EmporiumTryAdd(item)` 兜底 —— 它放不下时会 `DestroyIfUnplaced` 销毁物品。
        ///   ④ 搬空后复用既有收敛路径 `ApplyState()`（= SetAttached(false) + FitColumnHeights + Validate）：
        ///      #3/#4 从 1×2 列里摘掉，列里只剩原版口袋 1/2（第二格空）。不重建窗口 ——
        ///      重建会换掉整套容器（原版字段指向新对象），有丢东西的风险，而摘掉后功能上就是原版两口袋。
        /// </summary>
        internal static void OnPerkRemoved()
        {
            // ① 先清存档标记 + 内存状态，保证即使下面收敛失败/抛异常，重载后也不会把口袋当成还要的。
            try { ModData.SetInt(WantKey, 0); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：清多口袋存档标记失败 " + e.Message); }
            _want = false;

            try
            {
                // ② 静态引用可能是上一档的：只在「当前窗口确实是我们的」时才动它
                if (!PocketsAreLive())
                {
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：已摘除，当前没有本模组的多口袋窗口，只清标记");
                    return;
                }
                if (_pocket3 == null && _pocket4 == null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：已摘除，额外口袋引用已不在，只清标记");
                    return;
                }

                // ③ 先搬空 #3/#4（物品安全优先）
                bool p3Empty = EvacuateExtraPocket(_pocket3);
                bool p4Empty = EvacuateExtraPocket(_pocket4);
                if (!p3Empty || !p4Empty)
                {
                    Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：已摘除，但额外口袋里的物品没能全部搬出（#3="
                                     + (p3Empty ? "空" : "有物品") + " #4=" + (p4Empty ? "空" : "有物品")
                                     + "）→ 暂不摘口袋，避免物品失联；请玩家先把东西拿走");
                    return;
                }

                // ④ 复用「没有特质」的既有收敛路径：摘掉 #3/#4 + 重算列高/窗口
                ApplyState();
                DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：已摘除，额外口袋 #3/#4 已摘掉，存档标记 WantKey 已清 0");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：摘除收敛多口袋失败 " + e.Message);
            }
        }

        /// <summary>当前这档的夜间窗口还是不是我们建/并的那个（静态引用可能是上一档的）。</summary>
        private static bool PocketsAreLive()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return false;
                if (_window == null || !Alive(_window)) return false;
                if (ReferenceEquals(entry.afterhourWindow, _window)) return true;
                return _row != null && entry.afterhourWindow != null
                       && ReferenceEquals(entry.afterhourWindow.childElement as MachineryPanelRow, _row);
            }
            catch { return false; }
        }

        /// <summary>
        /// 把额外口袋里的物品搬到安全处；返回 true = 槽已空（或本来就空）。
        /// 每一步都验 `parentInventory` 是否已经离开这个口袋。放不下时**不销毁**，返回 false。
        /// </summary>
        private static bool EvacuateExtraPocket(GameSlotInventory pocket)
        {
            if (pocket == null) return true;
            try
            {
                var item = pocket.childItem;
                if (item == null) return true;

                var entry = EmporiumEntry.Instance;
                if (entry == null) return false;

                // 原版口径：背包 → 主物品栏 → 展示柜（内部是单件 TryAccept，堆叠可能只搬 1 个）
                try { entry.TryAddToPlayerInv(item); } catch { }
                if (item.parentInventory != pocket) return true;

                // 整叠搬：TryAcceptAll 会循环到搬完或放不下为止，且放不下时不会销毁物品。
                var targets = new GameInventory[]
                {
                    entry.backInvinvElement, entry.invElement, entry.showcaseElement, entry.afterhourInventory
                };
                for (int i = 0; i < targets.Length; i++)
                {
                    var target = targets[i];
                    if (target == null) continue;
                    try { GraphUtils.TryAcceptAll(target, item); } catch { }
                    if (item.parentInventory != pocket) return true;
                }

                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：搬空额外口袋失败 " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 我们的夜间面板行是否**还活着**：只有 `_row` 所属窗口的 handler 还在才算
        /// （和 `Alive(PixelWindow)` 同一口径；`_row` 是普通对象，`!= null` 不算存活）。
        /// </summary>
        private static bool RowAlive()
        {
            return _row != null && Alive(_window);
        }

        /// <summary>口袋 #3 / #4（没这个特质 / 还没建时为 null）。给「贼不走空」数空口袋用。</summary>

        // ---------------------------------------------------------------- 多件分发（owner 2026-12-12）
        /// <summary>口袋入槽回调（静态单例，避免每次重建都 new 闭包）。</summary>
        private static readonly Action<GameItem, GameInventory, SlotMarker> _onPocketItemAdded = OnPocketItemAdded;

        /// <summary>重入闸：我们自己的搬运会再次触发回调，必须挡掉。</summary>
        private static bool _distributing;

        /// <summary>已经挂过回调的口袋（口袋会随窗口重建，按实例记，幂等）。</summary>
        private static readonly System.Collections.Generic.HashSet<GameSlotInventory> _hookedPockets = new System.Collections.Generic.HashSet<GameSlotInventory>();
        internal static GameSlotInventory ExtraPocket3 => _pocket3;
        internal static GameSlotInventory ExtraPocket4 => _pocket4;

        // ---------------------------------------------------------------- 多件分发的实现

        /// <summary>给四个口袋挂上「入槽后自动分发」回调（幂等）。</summary>
        private static void HookPocketDistribution()
        {
            try
            {
                HookOne(_pocket1);
                HookOne(_pocket2);
                HookOne(_pocket3);
                HookOne(_pocket4);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：挂分发回调失败 " + e.Message); }
        }

        private static void HookOne(GameSlotInventory pocket)
        {
            if (pocket == null) return;
            try
            {
                if (_hookedPockets.Contains(pocket)) return;
                // 旧窗口被复用、ResetSession 清空 _hookedPockets 后，回调其实还挂在槽上；
                // 先查一下委托链，避免同一件物品入袋触发两遍「多件分发」。
                // 2026-12-26 玩家 29121821（超级大王花）反馈 + patch。
                var existing = pocket.onSlotAddItemEndFunc;
                if (existing != null)
                {
                    var calls = existing.GetInvocationList();
                    foreach (var call in calls)
                    {
                        var cb = call as Action<GameItem, GameInventory, SlotMarker>;
                        if (cb != null && cb.Method == _onPocketItemAdded.Method && cb.Target == _onPocketItemAdded.Target)
                        {
                            _hookedPockets.Add(pocket);
                            return;
                        }
                    }
                }
                pocket.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    pocket.onSlotAddItemEndFunc, _onPocketItemAdded);
                _hookedPockets.Add(pocket);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：口袋挂回调失败 " + e.Message); }
        }

        /// <summary>一件东西落进口袋后：把同 id 的其它散件依次填进其余空口袋。</summary>
        private static void OnPocketItemAdded(GameItem item, GameInventory inv, SlotMarker slot)
        {
            if (_distributing) return;
            if (item == null) return;
            if (!StartingOptions.Has(StartingOptions.PerkScavDrone)) return;
            string id = null;
            try { id = item.identifier; } catch { }
            if (string.IsNullOrEmpty(id)) return;

            var pockets = new GameSlotInventory[] { _pocket1, _pocket2, _pocket3, _pocket4 };
            _distributing = true;
            try
            {
                int moved = 0;
                for (int p = 0; p < pockets.Length; p++)
                {
                    var pocket = pockets[p];
                    if (pocket == null || ReferenceEquals(pocket, inv)) continue;
                    if (!IsEmptySlot(pocket)) continue;                 // 只填空口袋，不挤占
                    var src = FindSameIdOutside(id, item);
                    if (src == null) break;
                    try
                    {
                        int left = GraphUtils.TryAcceptAll(pocket, src);
                        // TryAcceptAll 返回「没放进去的数量」，0 = 放好了
                        if (left == 0 && src.parentInventory != null) moved++;
                    }
                    catch { }
                }
                if (moved > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：一件入袋后自动铺开 " + moved
                                   + " 件同名物品到其它口袋（" + id + "）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：分发失败 " + e.Message); }
            finally { _distributing = false; }
        }

        private static bool IsEmptySlot(GameSlotInventory pocket)
        {
            try
            {
                var kids = pocket != null ? pocket.childItems : null;
                return kids == null || kids.Count == 0;
            }
            catch { return false; }
        }

        /// <summary>在夜间那几个库存里找一件同 id、且不是 seed 的物品（用于搬进口袋）。</summary>
        private static GameItem FindSameIdOutside(string id, GameItem seed)
        {
            try
            {
                var bags = new GameInventory[] { _ground, _bag, _pocket1, _pocket2, _pocket3, _pocket4 };
                for (int b = 0; b < bags.Length; b++)
                {
                    var inv = bags[b];
                    if (inv == null) continue;
                    var kids = inv.childItems;
                    if (kids == null) continue;
                    for (int i = kids.Count - 1; i >= 0; i--)
                    {
                        var it = kids[i];
                        if (it == null || ReferenceEquals(it, seed)) continue;
                        string k = null;
                        try { k = it.identifier; } catch { continue; }
                        if (string.Equals(k, id, StringComparison.Ordinal)) return it;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 官方生命周期点（新局 / 读档）各调一次：这时特质一定已生效，判一次就定，之后不再变。
        ///
        /// ⚠ 玩家反馈（2026-11-13，随遇无烟）：「一个档选了四个口袋后，再开新档不选，还是四个口袋」。
        ///   旧代码只靠内存里的 `_want` 判断，而同一会话里开新档时 `_want` 还是上个档留下的 true，
        ///   于是走进「瞬态重放」分支把口袋保留了。
        ///   现在用存档里的 ModData 标记区分「换档」和「天赋商店重放」：
        ///     · 标记不存在 = 新档（或老存档第一次跑）→ 按当前特质重新定，并写标记；
        ///     · 标记存在 = 同一存档内的重放 → 沿用已定的状态，不摘口袋。
        /// </summary>
        internal static void OnGameReady()
        {
            try
            {
                _decided = true;
                bool active = Active;

                // ⚠ 诊断（2026-11-24 玩家「公孙老面包」报「更新后无人机的额外背包又没了」）：
                //   打印这一刻 `Active` 的值和 `startingPerks` 原始 id 列表，用来区分三种情况：
                //   ① 列表里有 dsp_scav_drone 但 Active=false → Has()/PlayerStoreReady 判错了；
                //   ② 列表里没有 dsp_scav_drone → 特质根本没被选进/被别的系统剥掉了；
                //   ③ 列表里有、Active=true → 判定没问题，问题在 SetupAfterhourInv / ApplyState 那一环。
                try
                {
                    var ps = PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null;
                    string ids = ps == null ? "（null）" : (ps.Count == 0 ? "（空）" : string.Join("、", ps.ConvertAll(p => p != null ? p.id : "null").ToArray()));
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机诊断：Active=" + active + "，startingPerks=" + ids);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机诊断：读列表失败 " + e.Message); }

                int stored = -1;
                try { stored = ModData.GetInt(WantKey, -1); } catch { }

                if (active)
                {
                    // ⚠ 2026-11-14 玩家集体报「额外两个口袋失效了，新旧存档都不生效」（Godbaiyi /
                    //   熬夜不睡觉 / SummersSirius / DeadRus GoodRus / изобретатель дживика）。
                    //   根因：0.9.500 起 `ApplySinglePerkStartEffect` 有一条 `StoreReadyRetry` 重试
                    //   （scav_drone 在白名单里），第一次调用发生在**特质还没进 `startingPerks`** 的时刻
                    //   → 那时 `Active` 是 false → 把存档标记 `WantKey` 写成 0；
                    //   等重试调用时标记已是 0，走进「按存档记录恢复」分支把 `_want` 改成 false
                    //   → 口袋被摘掉，而且标记一直是 0，**老存档再也回不来**。
                    //   现在：**只要特质在身就以特质为准**，并把标记自愈成 1。
                    bool healed = stored == 0;
                    _want = true;
                    if (stored != 1) { try { ModData.SetInt(WantKey, 1); } catch { } }
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：夜间多口袋=True"
                              + (healed ? "（自愈：存档标记是 0，按特质改回 1）"
                                        : (stored < 0 ? "（新存档判定，已记入存档）" : "")));
                }
                else if (stored == 1)
                {
                    // ⚠ 这里**不能摘口袋**。天赋商店（PerkShop）买天赋时会 `NewGameReplay`：
                    //   它把 `PlayerStore.startingPerks` 临时换成「只含新买那个天赋」的列表，
                    //   然后重放我们挂在开局管线 / 载入钩子上的回调（见 PerkShop 的
                    //   `NewGameReplay.Replay` + `PerkActivationPump.Announce`）。
                    //   所以在那一刻 `Has(dsp_scav_drone)` 必然是 false。
                    //   存档标记说「这个档确实有口袋」→ 这是瞬态，保留。
                    _want = true;
                }
                else
                {
                    _want = false;
                    if (stored < 0) { try { ModData.SetInt(WantKey, 0); } catch { } }
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：夜间多口袋=False（本档没有这个特质）");
                }

                if (RowAlive()) ApplyState();
                else RetryTakeover("判定完成");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：判定失败 " + e.Message); }
        }

        /// <summary>
        /// 判定结果是「要口袋」，但夜间面板是**原版**建的（原版 `SetupAfterhourInv` 跑在
        /// 开局特质结算之前，那一刻 `Active` 还是 false）→ 再触发一次 `SetupAfterhourInv`，
        /// 这次我们的 Prefix 判据已经为真，会把面板换成 4 列（口袋1+#3 / 口袋2+#4）。
        ///
        /// 只在**地面容器是空的**时候重触发：原版这个方法会把窗口和几个容器整个重建，
        /// 地面有玩家留下的东西时重建会把它们弄丢，所以那种情况放弃并打日志（下次重建再接管）。
        /// </summary>
        private static void RetryTakeover(string reason)
        {
            if (!_want || RowAlive()) return;
            var entry = EmporiumEntry.Instance;
            if (entry == null || entry.afterhourWindow == null) return;
            // 读档后旧夜间窗口会被复用：如果它已经是本模组上次并好的 1×2 口袋列，
            // 先把现有列/槽格重新认领回来（ResetSession 清了静态引用，但窗口没重建）。
            if (TryAdoptExisting(entry)) return;
            if (Alive(_window)) return;      // 我们的窗口还活着，不需要重建

            // ⚠ 2026-12-19（玩家「紫含雪」日志：Setup 那一刻 `_decided=False _want=False`）：
            //   判定晚于原版窗口建成时，窗口已经是「原版 + 第三方补丁」建好的 → 直接就地并入口袋，
            //   不重建窗口（重建会换掉整套容器，还要 snapshot/restore，平白多一层丢东西的风险）。
            if (ForeignPatchOnSetup())
            {
                MergeIntoExisting(entry);
                // 合并模式就地在原窗口上改口袋面板；失败也不该再走下面「重建整套窗口」那条路
                // （原版 + 对方补丁会建出同一个布局，重建只会白丢一次物品快照/放回）。
                return;
            }

            // ⚠⚠ 2026-12-16：判据从「只看地面」扩到「地面 + 原版三个容器全空」。
            //   原因：`BuildInstead` 会新建 `GameSlotInventory` 给口袋1/2/背包并覆写
            //   `entry.afterhourPocketSlotInvLeft/Right/Backpack`，**原版那几个容器会被孤儿化**，
            //   里面的东西随之丢失。以前只查地面，等于默认「口袋是空的」——不成立。
            //   现在任一容器非空就不重建，等玩家自己腾空后由换天/开门重试接手。
            // ⚠⚠ 2026-12-16 第二轮改（玩家 The Sheev：「拾荒无人机多口袋与『拾荒工具升级 /
            //   Scavenging Tool Upgrades』冲突，改了特质之后就失效」）。
            //   反编译该扩展（workshop `3854503694`，`ScavengerTools.dll`，128 个类型）核实：
            //     · 55 个补丁目标**没有一条补 `EmporiumEntry`**，不改夜间面板布局；
            //     · 它只**只读** `EmporiumEntry.Instance`，并通过 `PlayerBag.TryMove()` 在
            //       `MapUIManager.isOutside` 时 `GraphUtils.TryAcceptAll(afterhourInventory, item)`
            //       —— **把拾荒产出持续塞进垃圾场地面**。
            //   ⇒ 地面因此长期非空，而上一版「任一容器非空就不重建（免得丢东西）」会**每次都放弃**，
            //     换天/开门重试也永远等不到「腾空」那一刻 → 玩家整档停在原版两格。
            //   修法：不再放弃，改成**先存下旧容器里的东西 → 重建 → 再放回去**；
            //     只有「读旧容器就抛异常、连存都存不下来」时才退回旧的保守行为。
            List<GameItem> savedGround, savedP1, savedP2, savedBag;
            try
            {
                savedGround = Snapshot(entry.afterhourInventory);
                savedP1 = Snapshot(entry.afterhourPocketSlotInvLeft);
                savedP2 = Snapshot(entry.afterhourPocketSlotInvRight);
                savedBag = Snapshot(entry.afterhourPocketSlotInvBackpack);
            }
            catch (Exception se)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 拾荒无人机：读旧容器失败（连存都存不下来），这次不重建：" + se.Message);
                return;
            }
            int saved = savedGround.Count + savedP1.Count + savedP2.Count + savedBag.Count;
            if (saved > 0)
            {
                DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：面板是原版建的，先存下 " + saved + " 件"
                          + "（地面=" + savedGround.Count + " 口袋1=" + savedP1.Count
                          + " 口袋2=" + savedP2.Count + " 背包=" + savedBag.Count + "）再重建");
            }

            DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：面板是原版建的（特质在身）→ 重新触发一次 SetupAfterhourInv 接管（"
                      + reason + "）");
            try { entry.SetupAfterhourInv(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：重触发夜间面板失败 " + e.Message); }

            if (saved == 0) return;
            // 重建成功（字段已经指到我们新建的容器）→ 把东西放回去
            int lost = 0;
            try
            {
                lost += RestoreInto(savedGround, entry.afterhourInventory);
                lost += RestoreInto(savedP1, entry.afterhourPocketSlotInvLeft);
                lost += RestoreInto(savedP2, entry.afterhourPocketSlotInvRight);
                lost += RestoreInto(savedBag, entry.afterhourPocketSlotInvBackpack);
            }
            catch (Exception re) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：放回物品失败 " + re.Message); }
            if (lost > 0)
            {
                Debug.LogError(Plugin.LogTag + " 拾荒无人机：重建后仍有 " + lost + " / " + saved
                             + " 件没能放回容器（已尝试退回玩家背包），请让玩家检查是否少东西");
            }
            else
            {
                DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：重建后 " + saved + " 件全部放回");
            }
        }


        /// <summary>
        /// 读档后旧夜间窗口会被复用（`ResetSession` 清了静态引用，游戏却没有重新调
        /// `SetupAfterhourInv`）。如果窗口里还留着本模组上次并好的 1×2 口袋列，
        /// 就把列和四个槽格重新认领回来；否则回店结算只认原版三个容器，额外口袋
        /// 里的东西会永远留在槽里（2026-12-26 玩家 29121821「超级大王花」反馈）。
        ///
        /// 只认结构：pocket1/pocket2 面板 →（MachineryIntake →）GridPixelElement，
        /// 两个格子里一个是 `entry` 当前引用的原版口袋、另一个是额外口袋。
        /// 认不出就返回 false，走原来的合并/告警路径。
        /// </summary>
        private static bool TryAdoptExisting(EmporiumEntry entry)
        {
            if (!(_want || Active)) return false;
            if (entry == null) entry = EmporiumEntry.Instance;
            if (entry == null || entry.afterhourWindow == null) return false;
            if (RowAlive() && ReferenceEquals(_window, entry.afterhourWindow)) return true;

            var row = entry.afterhourWindow.childElement as MachineryPanelRow;
            if (row == null) return false;
            MachineryPanel panel1 = null, panel2 = null;
            var panels = row.Panels;
            foreach (var p in panels)
            {
                if (p == null) continue;
                if (p.role == "pocket1") panel1 = p;
                else if (p.role == "pocket2") panel2 = p;
            }
            if (panel1 == null || panel2 == null) return false;

            var col1 = UnwrapPocketColumn(panel1.content);
            var col2 = UnwrapPocketColumn(panel2.content);
            if (col1 == null || col2 == null) return false;

            var leftA = col1.GetElement(0, 0) as GameSlotInventory;
            var leftB = col1.GetElement(0, 1) as GameSlotInventory;
            var rightA = col2.GetElement(0, 0) as GameSlotInventory;
            var rightB = col2.GetElement(0, 1) as GameSlotInventory;
            if (leftA == null || leftB == null || rightA == null || rightB == null) return false;

            var p1 = entry.afterhourPocketSlotInvLeft;
            var p2 = entry.afterhourPocketSlotInvRight;
            var extra1 = ExtraPocketOf(leftA, leftB, p1);
            var extra2 = ExtraPocketOf(rightA, rightB, p2);
            if (extra1 == null || extra2 == null) return false;

            _row = row;
            _panel1 = panel1; _panel2 = panel2;
            _col1 = col1; _col2 = col2;
            _pocket1 = p1; _pocket2 = p2;
            _pocket3 = extra1; _pocket4 = extra2;
            _ground = entry.afterhourInventory;
            _bag = entry.afterhourPocketSlotInvBackpack;
            _window = entry.afterhourWindow;
            _mergedWindow = entry.afterhourWindow;
            _state = -1;
            HookPocketDistribution();
            SetAttached(_want || Active);
            FitColumnHeights();
            try { entry.afterhourWindow.Validate(); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：读档后复用旧窗口 —— 重新认领 1×2 口袋列（原版口袋1/2 + 额外口袋#3/#4）");
            return true;
        }

        private static GridPixelElement UnwrapPocketColumn(PixelElement content)
        {
            if (content == null) return null;
            var intake = content as MachineryIntake;
            var inner = intake != null ? intake.content : content;
            return inner as GridPixelElement;
        }

        private static GameSlotInventory ExtraPocketOf(GameSlotInventory a, GameSlotInventory b, GameSlotInventory vanilla)
        {
            if (vanilla == null) return null;
            if (ReferenceEquals(a, vanilla)) return ReferenceEquals(b, vanilla) ? null : b;
            if (ReferenceEquals(b, vanilla)) return a;
            return null;
        }

        private static GameSlotInventory NewPocket(string label)
        {
            var slot = new GameSlotInventory();
            try { SlotHighlightFix.StyleLikeVanillaSlot(slot); } catch { }
            try { slot.SetTooltipName("[" + label + "]"); } catch { }
            try { slot.SetBackgroundFadeSprite("Items/items_container", "pouch"); } catch { }
            try { ContainerHelper.AllowOnlyOwnedItems(slot); } catch { }
            // 玩家 2026-11-14「两个格子变成蓝色了还有红框」：自建槽的高亮层会残留
            // （HighlightManager 只清它自己记录过的节点），这里显式复位一次。
            // ⚠ 2026-11-17 owner 截图：只调 ClearHighlight() 还是会红 —— 它内部走
            //   `RenderHandler.current`，那个为空时静默失败。改用反射直关（见 SlotHighlightFix）。
            try { SlotHighlightFix.Clear(slot); } catch { }
            return slot;
        }

        /// <summary>
        /// 幂等：原版 `SetupAfterhourInv` 在装了「改夜间窗口/改天赋」的 mod 时会被重跑。
        /// 我们以前每次都 `new PixelWindow(...)` 重建一整张窗口，旧窗口留在界面上没人收 →
        /// 玩家反馈（2026-11-12，green light）：「配给站兑换一个天赋，拾荒的面板就往上加一块，
        /// 不加格子只是黑色的面板，现在完全看不见拾荒的格子」。
        /// 现在：窗口还活着就**复用**（只把原版那几个字段补回去），一张窗口都不多建。
        /// </summary>
        private static bool ReuseExisting(EmporiumEntry entry)
        {
            if (!Alive(_window)) return false;
            try
            {
                // 原版字段可能被别的东西重置/清空过 → 一律指回我们这套
                if (!ReferenceEquals(entry.afterhourWindow, _window)) entry.afterhourWindow = _window;
                if (!ReferenceEquals(entry.afterhourInventory, _ground)) entry.afterhourInventory = _ground;
                if (!ReferenceEquals(entry.afterhourPocketSlotInvLeft, _pocket1)) entry.afterhourPocketSlotInvLeft = _pocket1;
                if (!ReferenceEquals(entry.afterhourPocketSlotInvRight, _pocket2)) entry.afterhourPocketSlotInvRight = _pocket2;
                if (!ReferenceEquals(entry.afterhourPocketSlotInvBackpack, _bag)) entry.afterhourPocketSlotInvBackpack = _bag;
                if (_decided) ApplyState();
                DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：复用已有夜间窗口（第 " + _builds + " 次接管之后，没有再新建）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：复用窗口失败，改为重建 " + e.Message);
                return false;
            }
        }

        private static bool Alive(PixelWindow w)
        {
            try { return w != null && w.handler != null && w.handler.gameObject != null; }
            catch { return false; }
        }

        /// <summary>照抄原版 `SetupAfterhourInv` 的构建，外加两格口袋。返回 false 让原版那段不执行。</summary>
        private static bool BuildInstead(EmporiumEntry entry)
        {
            if (ReuseExisting(entry)) return true;
            // 复用失败但旧窗口还活着（字段被人重置过的情况）→ 重建之后要把旧窗口藏掉，
            // 否则它会一直留在界面上，就是玩家说的那块「黑色的面板」。
            var stale = Alive(_window) ? _window : null;
            string labelPocket1 = Loc.Item("item_expedition_box_label_pocket1", "Pocket 1");
            string labelPocket2 = Loc.Item("item_expedition_box_label_pocket2", "Pocket 2");
            string labelBackpack = Loc.Item("item_expedition_box_label_backpack", "Backpack");

            var window = new PixelWindow(canMove: false, Loc.Ui("ui_afterhour_ground_title", "Dumping Grounds"), WindowStyle.Machinery);

            var ground = new GameGridInventory(12, 9);

            var p1 = new GameSlotInventory();
            try { SlotHighlightFix.StyleLikeVanillaSlot(p1); } catch { }
            p1.SetTooltipName("[" + labelPocket1 + "]");
            p1.SetBackgroundFadeSprite("Items/items_container", "pouch");

            var bag = new GameSlotInventory(3, 3, stealUI: true);
            try { SlotHighlightFix.StyleLikeVanillaSlot(bag); } catch { }
            bag.SetBackgroundFadeSprite("Items/items_backpack2", "simple_backpack_medium");

            var p2 = new GameSlotInventory();
            try { SlotHighlightFix.StyleLikeVanillaSlot(p2); } catch { }
            p2.SetTooltipName("[" + labelPocket2 + "]");
            p2.SetBackgroundFadeSprite("Items/items_container", "pouch");

            try { SlotHighlightFix.Clear(p1); } catch { }
            try { SlotHighlightFix.Clear(bag); } catch { }
            try { SlotHighlightFix.Clear(p2); } catch { }

            ContainerHelper.AllowOnlyOwnedItems(ground);
            ContainerHelper.AllowOnlyOwnedItems(p1);
            ContainerHelper.AllowOnlyTaggedItem(bag, "BACKPACK_TAG", ownedOnly: true);
            ContainerHelper.AllowOnlyOwnedItems(p2);

            var p3 = NewPocket(Txt.Get(Pocket3Key));
            var p4 = NewPocket(Txt.Get(Pocket4Key));

            // ⚠ 玩家反馈（2026-11-14，DeadRus GoodRus）：「两个额外口袋会遮挡商店的一部分货物（1080p）」。
            //   以前每边是**两个独立面板竖叠**（口袋1 面板 + 口袋#3 面板），两层标题 + 两层外框把这一列
            //   顶得比地面（12×9）还高；而 `MachineryPanel.heightPixels = max(自然高度, requestedHeight)`
            //   **只能长不能缩**，行高一旦被撑大就回不去 → 整个夜间窗口变高、压住了后面的商店货架。
            //   现在每边只留**一个面板**，里面是 1×2 的格子（上=口袋1、下=口袋#3）：
            //   标题/外框只有一层，列的自然高度远小于地面，行高不会再被撑大。
            var slotCol1 = new GridPixelElement(1, 2);
            var slotCol2 = new GridPixelElement(1, 2);
            bool okP1 = slotCol1.Attach(p1);
            bool okP2 = slotCol2.Attach(p2);
            MachineryPanel panel1, panel2;
            if (!okP1 || !okP2)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 拾荒无人机：口袋格子没挂上，退回原版四列布局");
                panel1 = MachineHelper.Panel(labelPocket1, p1, "pocket1");
                panel2 = MachineHelper.Panel(labelPocket2, p2, "pocket2");
                window.Attach(new MachineryPanelRow(
                    MachineHelper.Panel(null, ground, "ground"),
                    panel1,
                    MachineHelper.Panel(labelBackpack, bag, "backpack"),
                    panel2));
                _col1 = null; _col2 = null;
            }
            else
            {
                panel1 = MachineHelper.Panel(labelPocket1, slotCol1, "pocket1");
                panel2 = MachineHelper.Panel(labelPocket2, slotCol2, "pocket2");
                window.Attach(new MachineryPanelRow(
                    MachineHelper.Panel(null, ground, "ground"),
                    panel1,
                    MachineHelper.Panel(labelBackpack, bag, "backpack"),
                    panel2));
                _col1 = slotCol1;
                _col2 = slotCol2;
            }

            // 原版剩下的那两段
            ground.mayInventoryAddItemFunc = delegate(GameItem item, GameInventory inv)
            {
                if (GeneralHelper.IsHazardousWaste(item)
                    && (MapUIManager.Instance.Current == null || !MapUIManager.Instance.Current.AllowsHazardousWaste))
                {
                    return false;
                }
                return GeneralHelper.IsItemOwned(item);
            };
            window.Validate();
            ground.slotPriorityFunc = (GameItem _, GameInventory _, SlotMarker _) => 4;

            // 回填到原版字段（后面所有原版代码都读这些）
            entry.afterhourWindow = window;
            entry.afterhourInventory = ground;
            entry.afterhourPocketSlotInvLeft = p1;
            entry.afterhourPocketSlotInvBackpack = bag;
            entry.afterhourPocketSlotInvRight = p2;

            _row = window.childElement as MachineryPanelRow;
            _panel1 = panel1;
            _panel2 = panel2;
            _pocket1 = p1;
            _pocket2 = p2;
            _pocket3 = p3;
            _pocket4 = p4;
            HookPocketDistribution();

            _ground = ground;
            _bag = bag;
            _window = window;
            _builds++;
            // 诊断（只打一次）：把口袋槽每个渲染节点的 sprite/颜色打出来，定位「红框是谁画的」
            try { SlotHighlightFix.DumpAll("夜间面板"); } catch { }
            if (stale != null && !ReferenceEquals(stale, window))
            {
                try
                {
                    stale.rectTransform.gameObject.SetActive(false);
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：旧的夜间窗口已隐藏（防止黑面板叠在界面上）");
                }
                catch (Exception se) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：隐藏旧窗口失败 " + se.Message); }
            }

            // 默认先摘掉 #3/#4；特质状态由 OnGameReady 在官方生命周期点判一次
            _state = 1;
            SetAttached(false);

            DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：夜间面板一次建好 地面 | 口袋1+#3 | 背包 | 口袋2+#4"
                      + "（本次会话第 " + _builds + " 次接管）");
            if (_builds > 4)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 拾荒无人机：夜间窗口已被重建 " + _builds
                                 + " 次。原版 SetupAfterhourInv 反复被调用（多半是别的 mod 在重载店铺/天赋），"
                                 + "多出来的旧窗口有可能就是玩家看到的「多一块黑面板」。");
            }

            // 生命周期点已经过了（顺序相反的情况）：当场落定
            if (_decided) ApplyState();
            return true;
        }

        /// <summary>
        /// 这个方法上有没有**别的 mod** 的补丁。有的话我们就不接管原版构建。
        ///
        /// ⚠ 2026-12-14 玩家：「Mod现在会和废料客扩展冲突」。
        ///   我们的 `SetupPrefix` 会 return false **整段跳过**原版 `SetupAfterhourInv`，
        ///   于是任何同样挂在这个方法上的第三方 mod（例如“废料客扩展”给夜间拾荒加格子/加槽）
        ///   都会被我们连坐跳过 —— 表现就是“和某某扩展冲突”。
        ///   现在只要检测到别人也补了这个方法就**让路**：原版 + 他们的补丁照跑，
        ///   我们不动布局，只留一条真警告说明“本局让路、多口袋没加”。
        ///
        /// ⚠ 2026-12-19 玩家：「更多特性（可能是神人）+ 拾荒工具升级 会导致额外口袋无法添加」。
        ///   实测：**拾荒工具升级**（工坊 `3829922293` v2.8.11，`ScavToolUpgrade.dll` 的
        ///   `FieldOptions`）在 `SetupAfterhourInv` 上挂的是 **Transpiler** —— 把地面
        ///   `new GameGridInventory(12, 9)` 换成可配置的 12~24 × 9~10（只改地面尺寸，不碰口袋）。
        ///   我们接管（Prefix 返回 false）时原版方法体不执行 ⇒ 它的设置会丢；但让它跑又会跳过我们。
        ///   另一个同方法的 **Postfix** 例子是 PerkPlus `3838252486`（只放宽背包槽准入 / 关 stealUI）——
        ///   Postfix 在跳过原版后**照样会执行**（见 `MethodCreator.cs:143-152`），本就不该算冲突。
        ///   现在判据只用来分流：别人的 **Prefix / Transpiler** ⇒ 走**合并模式**（不接管，事后并口袋）；
        ///   别人的 **Postfix** 不算冲突 ⇒ 照常接管，对方的 postfix 叠在我们回填的字段上。
        /// </summary>
        private static bool ForeignPatchOnSetup()
        {
            try
            {
                var m = AccessTools.Method(typeof(EmporiumEntry), nameof(EmporiumEntry.SetupAfterhourInv));
                if (m == null) return false;
                var info = Harmony.GetPatchInfo(m);
                if (info == null) return false;
                // 只认 Prefix / Transpiler：Postfix 在跳过原版后仍会执行，且读的是我们回填的字段。
                if (HasForeign(info.Prefixes) || HasForeign(info.Transpilers)) return true;
            }
            catch { }
            return false;
        }

        private static bool HasForeign(System.Collections.Generic.IEnumerable<Patch> patches)
        {
            if (patches == null) return false;
            System.Reflection.Assembly mine = null;
            try { mine = typeof(Plugin).Assembly; } catch { }
            foreach (var p in patches)
            {
                try
                {
                    if (p == null) continue;
                    // ⚠ 2026-12-14 玩家「Alive.」：「这版更新完，拾荒无人机失效啦」——
                    //   上一版我用 **Harmony owner 字符串前缀** 判断“是不是我们自己的补丁”：
                    //   `owner.StartsWith(Plugin.ModId)`。但 PatchAll 由 ModLoader 调用，
                    //   owner 不一定是 `Plugin.ModId`（可能带后缀、也可能是加载器自己的 id），
                    //   于是**我们自己的补丁也被判成“第三方”** ⇒ 永远让路 ⇒ 多口袋永远不加。
                    //   现在按**补丁方法所在程序集**判断：同一个 TraitsProbablyFun.dll 里的补丁算自己的，
                    //   与 Harmony owner 怎么写完全无关。
                    var method = p.PatchMethod;
                    // ⚠ 2026-12-16 深审 P2：`mine == null`（取不到程序集）或 `DeclaringType == null`
                    //   （动态方法/被改写的补丁）时，下面这行会让**我们自己的补丁**落到 `return true`
                    //   ⇒ 整局判定「有第三方补丁」⇒ 永远让路、多口袋永远不加；而警告只打一次
                    //   （`_loggedForeign` 已置位），玩家只能看到「多口袋又没有」。
                    //   查不清就当「没有第三方」：宁可不接管布局，也不能把自己的补丁误判成别人。
                    if (mine == null || method == null || method.DeclaringType == null) continue;
                    if (method.DeclaringType.Assembly == mine) continue;
                    return true;
                }
                // 异常同样按「查不清 ≠ 有第三方」处理（原先 return true 会让本特质整局永久失效）
                catch { continue; }
            }
            return false;
        }

        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetupAfterhourInv))]
        internal static class SetupPrefix
        {
            private static bool _loggedFirst;
            private static bool _loggedForeign;

            private static bool Prefix(EmporiumEntry __instance)
            {
                if (__instance == null) return true;
                // ⚠ 没选这个特质的玩家原样走原版构建：以前是无条件接管（手抄原版逻辑再外挂口袋），
                // 等于让所有玩家都跑我们的复制品（2026-11-13 审查 B9）—— 现在「判定完成且不要口袋」才让路。
                //
                // ⚠ 2026-11-14 第二次修「口袋失效」（owner 实测 0.9.504 仍然只有两个口袋）：
                //   日志证据：`拾荒无人机：夜间多口袋=True（新存档判定，已记入存档）` 有打，
                //   但 `夜间面板一次建好` **一次都没有** → 说明 SetupPrefix 根本没接管。
                //   原因是**原版建窗口比「开局特质结算」更早**：`OnNewGame`（我们的生命周期点）在
                //   `OnGameReady` 之后才跑，而 `startingPerks` 那一刻还没填 → `Active` 和 `_want` 同时为假，
                //   于是 `!Active && !_want` 直接放行，原版建成 4 列、我们的 `_row` 永远是 null，
                //   而且**原版不会为了我们再建一次**窗口 → 口袋整局都挂不上。
                //
                // ⚠ 2026-11-14 第三次修：owner 实测「**没选**拾荒无人机的情况下也用了我们的布局」——
                //   上一版判据 `!_decided || Active || _want` 会在「还没判定」时无条件接管，
                //   没有这个特质的玩家也一样跑我们的复制品（等于把 B9 又推回去了）。
                //   现在判据只认「特质在身 / 存档说要」；「原版建得比判定更早」这个时序问题
                //   改由 `RetryTakeover()` 在判定完成后补一刀（见 OnGameReady 末尾）。
                // 有第三方 mod 也补了这个方法 → 分两类（2026-12-19 修「误判」）：
                //   · 对方只是 Postfix：`ForeignPatchOnSetup` 已把它剔出冲突判定（Harmony 在 prefix
                //     跳过原版后仍会执行 postfix，0Harmony `MethodCreator.cs:143-152`）⇒ 照常接管，
                //     对方的 postfix 会叠在我们回填的字段上。
                //   · 对方是 Prefix / Transpiler：走**合并模式**——原版 + 对方照跑，我们的
                //     `SetupPostfix` 在对方建好的窗口上把 #3/#4 并进两个口袋面板。
                bool foreign = ForeignPatchOnSetup();
                if (foreign && !_loggedForeign)
                {
                    _loggedForeign = true;
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：检测到别的 mod 也补了 SetupAfterhourInv → 改为合并模式"
                              + "（原版 + 对方补丁照跑，我们只并入口袋 #3/#4）");
                }
                bool want = Active || _want;
                bool takeOver = want && !foreign;
                // 合并模式：不接管原版构建，交给原版 + 对方补丁；我们的 Postfix 收尾并口袋
                if (foreign && want) return true;
                if (!_loggedFirst)
                {
                    _loggedFirst = true;
                    int perkCount = -1;
                    try { perkCount = PlayerStore.Instance?.startingPerks?.Count ?? -1; } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：SetupAfterhourInv 判据 Active=" + Active
                              + " _want=" + _want + " _decided=" + _decided
                              + " startingPerks=" + perkCount + " → " + (takeOver ? "接管构建" : "让原版建"));
                }
                if (!takeOver) return true;
                try
                {
                    BuildInstead(__instance);
                    return false;     // 原版构建不执行
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：接管构建失败，退回原版构建 " + e.Message);
                    _row = null; _col1 = null; _col2 = null;
                    return true;
                }
            }
        }

        /// <summary>
        /// 合并模式（2026-12-19）：当 `SetupAfterhourInv` 上有别人的 **Prefix / Transpiler** 时，
        /// 我们不接管原版构建 —— 原版方法（含对方的改写）正常执行、对方的 postfix 也正常执行；
        /// 我们在这之后把 **原版建好的两个口袋面板** 就地改造成 1×2 格（上=原口袋、下=#3/#4）。
        /// 地面 / 背包 / 口袋 1、2 都沿用原对象，所以别的 mod 对它们的修改
        /// （例如 PerkPlus 放宽背包槽准入）不会被覆盖。
        /// </summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.SetupAfterhourInv))]
        internal static class SetupPostfix
        {
            [HarmonyPostfix]
            private static void Postfix(EmporiumEntry __instance)
            {
                try
                {
                    if (!(Active || _want)) return;
                    if (!ForeignPatchOnSetup()) return;   // 无第三方：Prefix 已接管，这里不做
                    MergeIntoExisting(__instance);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：合并口袋失败 " + e.Message); }
            }
        }

        /// <summary>把 #3/#4 并进原版（可能已被别的 mod 改过）的夜间窗口：只改两个口袋面板的内容。</summary>
        private static void MergeIntoExisting(EmporiumEntry entry)
        {
            if (entry == null) entry = EmporiumEntry.Instance;
            if (entry == null || entry.afterhourWindow == null) return;
            if (ReferenceEquals(_mergedWindow, entry.afterhourWindow) && _col1 != null) return;  // 同一窗口不重复并

            // 窗口如果已经是上次并好的 1×2 列（读档复用），先认领，不再当“不是槽格”告警。
            if (TryAdoptExisting(entry)) return;

            var row = entry.afterhourWindow.childElement as MachineryPanelRow;
            if (row == null)
            {
                WarnMergeOnce("拾荒无人机：合并模式下找不到夜间面板行（别的 mod 换掉了布局），本局多口袋不加");
                return;
            }

            MachineryPanel panel1 = null, panel2 = null;
            var panels = row.Panels;
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p == null) continue;
                if (p.role == "pocket1") panel1 = p;
                else if (p.role == "pocket2") panel2 = p;
            }
            if (panel1 == null || panel2 == null)
            {
                WarnMergeOnce("拾荒无人机：合并模式下找不到 pocket1/pocket2 面板，本局多口袋不加");
                return;
            }

            // ⚠ 2026-12-19 根因（玩家「紫含雪」：日志说已进合并模式，游戏里还是只有 2 个口袋）：
            //   原版口袋面板是 `MachineHelper.Panel(...)` 建的，它会把 `GameSlotInventory` 先包进一层
            //   `MachineryIntake`（MachineHelper.WrapInIntake）。所以 `panel.content` 是 `MachineryIntake`，
            //   不是 `GameSlotInventory` —— 旧代码 `panel.content as GameSlotInventory` 恒为 null → 直接
            //   return，#3/#4 永远没挂上；失败又只走 `DiagSwitch.Warn`（默认关），玩家日志里什么都看不到。
            //   这里先把外壳拆开（`MachineryIntake.content` 才是槽格），再把它从旧父级上摘下来。
            var raw1 = panel1.content;
            var raw2 = panel2.content;
            var intake1 = raw1 as MachineryIntake;
            var intake2 = raw2 as MachineryIntake;
            var old1 = (intake1 != null ? intake1.content : raw1) as GameSlotInventory;
            var old2 = (intake2 != null ? intake2.content : raw2) as GameSlotInventory;
            if (old1 == null || old2 == null)
            {
                WarnMergeOnce("拾荒无人机：合并模式下口袋面板里不是槽格（别的 mod 换过布局），本局多口袋不加");
                return;
            }

            var p3 = NewPocket(Txt.Get(Pocket3Key));
            var p4 = NewPocket(Txt.Get(Pocket4Key));

            var col1 = new GridPixelElement(1, 2);
            var col2 = new GridPixelElement(1, 2);
            // GameSlotInventory.AddParent 要求 parent == null（GameSlotInventory.cs:296）；原版槽格的
            // parent 是 MachineryPanelRow（不是那层 intake）→ 不先摘下来，col.Attach(old) 恒为 false。
            DetachFromParents(old1);
            DetachFromParents(old2);
            bool okOld1 = col1.Attach(old1);
            bool okP3 = okOld1 && col1.Attach(p3);
            bool okOld2 = col2.Attach(old2);
            bool okP4 = okOld2 && col2.Attach(p4);
            if (!okOld1 || !okP3 || !okOld2 || !okP4)
            {
                // 回滚：把已经拆下来的原口袋放回原处（旧外壳还在就放回旧外壳），不留半截布局
                try { if (okP3) col1.Detach(p3); } catch { }
                try { if (okP4) col2.Detach(p4); } catch { }
                try { if (okOld1) col1.Detach(old1); } catch { }
                try { if (okOld2) col2.Detach(old2); } catch { }
                try { if (intake1 != null) intake1.SetContent(old1); else panel1.SetContent(old1); } catch { }
                try { if (intake2 != null) intake2.SetContent(old2); else panel2.SetContent(old2); } catch { }
                // 上面 DetachFromParents 直接改了 parent，row 的 linked 缓存里还留着旧条目，
                // RelinkStorage 不会再把 parent 加回去 → 这里显式补回（成功路径 col.Attach 已接管）。
                try { if (old1 != null && old1.parent == null) old1.AddParent(row); } catch { }
                try { if (old2 != null && old2.parent == null) old2.AddParent(row); } catch { }
                try { panel1.Validate(); } catch { }
                try { panel2.Validate(); } catch { }
                WarnMergeOnce("拾荒无人机：合并模式下口袋格子没挂上（#3=" + okP3 + " #4=" + okP4 + "）");
                return;
            }

            // 外壳还在就用外壳装新的 1×2 列（和一次性接管路径同构：面板 → intake → 列 → 槽格）
            if (intake1 != null) intake1.SetContent(col1); else panel1.SetContent(col1);
            if (intake2 != null) intake2.SetContent(col2); else panel2.SetContent(col2);

            _row = row;
            _panel1 = panel1; _panel2 = panel2;
            _col1 = col1; _col2 = col2;
            _pocket1 = old1; _pocket2 = old2;
            _pocket3 = p3; _pocket4 = p4;
            _ground = entry.afterhourInventory;
            _bag = entry.afterhourPocketSlotInvBackpack;
            _window = entry.afterhourWindow;
            _mergedWindow = entry.afterhourWindow;
            _state = -1;
            HookPocketDistribution();
            SetAttached(_want);
            FitColumnHeights();
            try { entry.afterhourWindow.Validate(); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：与第三方补丁合并 —— 在对方建好的面板上并入口袋 #3/#4"
                      + "（地面 / 背包 / 口袋1、2 均沿用原对象）");
        }

        /// <summary>官方生命周期点到了就直接落定；没到就等它。</summary>
        internal static void ApplyIfDecided()
        {
            if (!_decided || _row == null) return;
            ApplyState();
        }

        private static void ApplyState()
        {
            if (_row == null || _col1 == null) return;
            SetAttached(_want);
            FitColumnHeights();
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry != null && entry.afterhourWindow != null) entry.afterhourWindow.Validate();
            }
            catch { }
        }

        /// <summary>没有这个特质时把 #3/#4 这两个槽格从 1×2 的列里摘掉（不是只隐藏，见类注释）。</summary>
        private static void SetAttached(bool on)
        {
            if (_col1 == null || _col2 == null) return;
            int want = on ? 1 : 0;
            if (_state == want) return;
            try
            {
                if (on)
                {
                    bool a = AttachedIn(_col1, _pocket3) || _col1.Attach(_pocket3);
                    bool b = AttachedIn(_col2, _pocket4) || _col2.Attach(_pocket4);
                    _state = (a && b) ? 1 : 0;
                    // ⚠ 排查用：a≠b 说明有一侧没挂上（格子被占 / parent 没清），按未生效处理。
                    if (a != b)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 拾荒无人机：口袋只挂上一侧（#3=" + a + " #4=" + b
                                         + "），按未生效处理");
                    }
                }
                else
                {
                    try { _col1.Detach(_pocket3); } catch { }
                    try { _col2.Detach(_pocket4); } catch { }
                    _state = 0;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：切换口袋失败 " + e.Message);
            }
        }

        /// <summary>这个东西（面板或槽格）现在是不是真的挂在这个 1×2 列里（不看 <c>_state</c> 缓存）。</summary>
        private static bool AttachedIn(GridPixelElement col, PixelElement item)
        {
            if (col == null || item == null) return false;
            try
            {
                return ReferenceEquals(col.GetElement(0, 0), item)
                       || ReferenceEquals(col.GetElement(0, 1), item);
            }
            catch { return false; }
        }

        /// <summary>把槽格从它当前的父级（原版是 MachineryPanelRow）上摘下来。AddParent 要求 parent==null。</summary>
        private static void DetachFromParents(GameSlotInventory slot)
        {
            if (slot == null) return;
            try
            {
                var parents = slot.parents;
                if (parents == null) return;
                for (int i = parents.Count - 1; i >= 0; i--)
                {
                    var p = parents[i];
                    if (p != null) slot.RemoveParent(p);
                }
            }
            catch { }
        }

        /// <summary>合并布局失败只打一条可见 WARN（不刷屏）；默认关的诊断日志玩家看不到。</summary>
        private static void WarnMergeOnce(string message)
        {
            if (!_mergeWarned)
            {
                _mergeWarned = true;
                Debug.LogWarning(Plugin.LogTag + " " + message);
            }
            else
            {
                DiagSwitch.Warn(Plugin.LogTag + " " + message);
            }
        }

        /// <summary>
        /// 每边现在是「**一个面板 + 1×2 的槽格**」，列的自然高度远小于地面（12×9），
        /// 所以不需要再像以前那样把两个独立面板各切成半个地面高。这里只把新挂上 / 摘掉的槽格
        /// 重排一次，其余交给 `MachineryPanelRow.Validate()`。
        ///
        /// ⚠ `MachineryPanel.heightPixels = max(自然高度, requestedHeight)` —— **只能长不能缩**。
        /// 所以这里**绝不**拿 `_row.heightPixels` 反喂 `ResizePixels`（以前那样会形成棘轮，行高只涨不跌）。
        /// </summary>
        private static void FitColumnHeights()
        {
            if (_row == null) return;
            try
            {
                try { if (_col1 != null) _col1.Validate(); } catch { }
                try { if (_col2 != null) _col2.Validate(); } catch { }
                _row.Validate();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：调整口袋高度失败 " + e.Message);
            }
        }

        private static int CountIn(GameInventory inv)
        {
            try
            {
                if (inv == null) return 0;
                var items = GraphUtils.FindAllChildrenType<GameItem>(inv);
                return items != null ? items.Count : 0;
            }
            catch { return 0; }
        }

        /// <summary>取一个容器里所有物品的快照（重建前用）。失败抛异常，由调用方决定保守放弃。</summary>
        private static List<GameItem> Snapshot(GameInventory inv)
        {
            var list = new List<GameItem>();
            if (inv == null) return list;
            var items = GraphUtils.FindAllChildrenType<GameItem>(inv);
            if (items == null) return list;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null) list.Add(items[i]);
            }
            return list;
        }

        /// <summary>
        /// 把快照里的物品放回（新）容器；放不进去的退回玩家背包。
        /// 返回**彻底放不下**的件数（正常应为 0）。
        /// </summary>
        private static int RestoreInto(List<GameItem> items, GameInventory target)
        {
            if (items == null || items.Count == 0) return 0;
            int lost = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                bool placed = false;
                if (target != null)
                {
                    try
                    {
                        GraphUtils.TryAcceptAll(target, it);
                        placed = ReferenceEquals(it.parentInventory, target);
                    }
                    catch { placed = false; }
                }
                if (!placed)
                {
                    // 兜底：退回玩家背包，宁可不在原处也不能凭空消失
                    try
                    {
                        var entry = EmporiumEntry.Instance;
                        if (entry != null) { entry.TryAddToPlayerInv(it); placed = it.parentInventory != null; }
                    }
                    catch { }
                }
                if (!placed) lost++;
            }
            return lost;
        }

        /// <summary>
        /// 换天 / 开门各补一次重试接管。
        ///
        /// ⚠⚠ 2026-12-16 多人报「scavenger drone perk is broken, the pocket is still 2 instead of 4」
        ///   （just like nicotineheroinmorphine / 彼阳 / leechongdan6869）。
        ///   查证过程记在此处，避免以后重走两条错路：
        ///     ① 曾怀疑「第三方补了 `SetupAfterhourInv` ⇒ 我们让路」。二进制扫工坊 180 个 DLL，
        ///        `SetupAfterhourInv` 命中 **0** 处（扫描器已用自己 DLL 验证可信）⇒ 不成立。
        ///     ② 曾怀疑「废料客扩展 Junker Expanded（`content\410\3855447551`，
        ///        `MaterialWorkshop.dll` v1.7.2）重建夜间面板把我们四列布局顶掉」。
        ///        全量反编译 262 个类型：**无** `afterhourWindow` 赋值、**无** `SetupAfterhourInv` 调用，
        ///        只**只读**引用 `afterhourInventory` / `afterhourPocketSlotInvLeft|Right|Backpack`
        ///        判「这件东西在不在店内某个库存」⇒ 也不成立。
        ///   **真病灶**：`RetryTakeover()` 有「容器还有东西就不重建（免得丢东西）」的保护，
        ///   日志说「下次重建时接管」——**而「下次」根本不存在**。`OnGameReady()` 只有三处调用：
        ///   `Plugin.cs` 读档、`StartingOptions.OnNewGame`、`ApplySinglePerkStartEffect`（天赋商店），
        ///   之后没有任何重试点。拾荒玩家把东西留在垃圾场地面/口袋恰恰是常态，
        ///   于是这一档永远停在原版两格。
        ///   修法：换天、开门各补一次。`RetryTakeover` 本身幂等
        ///   （`!_want || RowAlive()` 直接返回、我们的窗口活着也返回），腾空后自动长出口袋。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayRetryPatch
        {
            private static void Postfix()
            {
                try { RetryTakeover("换天"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：换天重试接管失败 " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OpenShutter))]
        internal static class OpenShutterRetryPatch
        {
            private static void Postfix()
            {
                try { RetryTakeover("开门"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 拾荒无人机：开门重试接管失败 " + e.Message); }
            }
        }

        /// <summary>回店结算：原版只搬 背包/口袋2/口袋1，这里补搬 #3、#4。</summary>
        [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.TransferAfterhourToInv))]
        internal static class TransferPatch
        {
            private static void Postfix()
            {
                // 2026-12-22 债 SS-2：以前无条件搬 `_pocket3/_pocket4`。这两个槽格在原版 entry 上
                // 没有对应字段、只有我们持有 ⇒ 同进程换档后 static 仍指着**上一档**的口袋，
                // 这一搬就把旧档残留塞进当前存档。两道闸：
                //   ① 本档既没特质也没有存档标记 → 什么都不搬；
                //   ② 拿 live 的 `EmporiumEntry` 比身份，证明这两个口袋确实长在**当前**夜间窗口里。
                if (!Active && !_want) return;
                if (!OursLive()) return;
                TryReturn(_pocket3);
                TryReturn(_pocket4);
            }

            /// <summary>
            /// 静态口袋是否属于**当前**这一档。口袋1/2 是原版 entry 的 live 字段、且和我们建的
            /// #3/#4 在同一行面板里 → 任一对上即可；对不上就退回「当前窗口的面板行 == `_row`」。
            /// 两种判定都不成立 = 静态字段已过期（换档），一律不搬。
            /// </summary>
            private static bool OursLive()
            {
                if (_pocket3 == null && _pocket4 == null) return false;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    if (entry == null) return false;
                    // ⚠ 两侧都非 null 才比（null 与 null 的 ReferenceEquals 也是 true，不能当证据）
                    if (_pocket1 != null && ReferenceEquals(entry.afterhourPocketSlotInvLeft, _pocket1)) return true;
                    if (_pocket2 != null && ReferenceEquals(entry.afterhourPocketSlotInvRight, _pocket2)) return true;
                    if (_row == null || entry.afterhourWindow == null) return false;
                    return ReferenceEquals(entry.afterhourWindow.childElement as MachineryPanelRow, _row);
                }
                catch { return false; }
            }

            private static void TryReturn(GameSlotInventory slot)
            {
                if (slot == null || slot.childItem == null) return;
                var item = slot.childItem;
                try { EmporiumEntry.Instance.TryAddToPlayerInv(item); } catch { }
                if (item != null && item.parentInventory == slot)
                {
                    try { GraphUtils.EmporiumTryAdd(item); } catch { }
                }
                if (item != null && item.parentInventory != slot)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 拾荒无人机：口袋里带回 " + item.identifier);
                }
            }
        }
    }
}
