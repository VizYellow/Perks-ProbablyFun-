using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 建在垃圾场上（0 点）：放入垃圾桶的物品会被移动到垃圾场的地上，你可以在过夜前将其取回。
    ///
    /// 关键发现（实机截图 + 代码确认，行号以 0.46D 反编译结果为准）：
    ///   · 垃圾场那块「地面」面板 = `EmporiumEntry.afterhourInventory`
    ///     （`EmporiumEntry.cs:1967` `MachineHelper.Panel(null, afterhourInventory, "ground")`，
    ///      容器本体在 `:1954` `new GameGridInventory(12, 9)`，窗口标题 ui_afterhour_ground_title）。
    ///     它**所有下班后地点共用**：`DrJacksonLocation.cs:143-150` 离开博士店时会把里面的东西
    ///     全塞回后仓，`MapUIManager.OnReturning()`（:293 `TransferAfterhourToInv`）干脆把它们 Expel 掉。
    ///   · 垃圾桶内容容器 = `EmporiumEntry.Instance.trashcanInvElement`（`MiscItemDirectory.cs` 创建时赋值）。
    ///   · 夜里清垃圾 = `PlayerStore.ClearTrash()`（`PlayerStore.cs:1990`：销毁内容 + garbageLevel 归零），
    ///     唯一调用点是 `HandleJanitorial()` 内的 `:1979`。
    ///
    /// 实现（owner 2026-11-20 定稿 B：描述里写的是「立刻」，所以丢进去就得离开垃圾桶）：
    ///   1. 物品一进垃圾桶 → 立刻搬进我们自己的暂存货架 `_stash`
    ///      （`new GameGridInventory(12, 9)`，不挂任何窗口，玩家看不见，也就不占垃圾桶的格子）；
    ///   2. 玩家**走进垃圾场**（`DumpingGroundLocation.Arrive`）→ 货架铺到垃圾场地面（= afterhourInventory）；
    ///   3. 玩家**离开垃圾场**（`Leave`）→ 没拿走的收回货架，其它下班后地点的地面永远是空的；
    ///   4. 过夜（`HandleJanitorial` 的 Prefix，由 `PerkPatches.JanitorialDisabledPatch` 调
    ///      `ClearNightTrash`）→ 货架倒回垃圾桶，再走原版 `ClearTrash()` 销毁，
    ///      危险废料 / 装在走私暗格里的按原版保留 —— 对应描述里的「过夜前取回」。
    /// </summary>
    internal static class BuiltOnDump
    {
        private static bool _hooked;
        private static bool _sweeping;
        private static bool _moving;
        private static GameInventory _hookedInv;
        private static int _misses;
        private static int _sweepErrors;
        private static int _ensureDiag;
        private static string _lastDiag = "";
        private static string _lastSeen = "";

        /// <summary>夜里把货架倒回垃圾桶的那一小段：期间别让我们的回调又把它们搬回货架。</summary>
        private static bool _nightClearing;

        /// <summary>我们自己那条「放入垃圾桶后搬运」的回调（存一份引用，才能判断原版有没有把我们顶掉）。</summary>
        private static readonly Action<GameItem, GameInventory, SlotMarker> _onAdded = OnTrashItemAdded;

        /// <summary>
        /// ⚠ 2026-12-13 **整体停用**（退休旧行为）。
        ///
        /// owner 2026-12-11 已把这个特质改成「**垃圾管道**」：开局解锁并修好垃圾场暗格 +
        /// 垃圾桶右键多一个「倾倒」，玩家手动把桶里的东西倒进暗格（见 `TrashChute`）。
        /// 但这一套旧的「建在垃圾场上」——**东西一进桶就自动搬走**（放进桶即搬 + 0.5 秒轮询兜底）——
        /// 一直还在跑，而且两者共用同一个 `PerkOnDump` 判据 ⇒ 玩家
        /// （Mr. Bator 2026-12-13：「Trash chute perk is not working. The trash can automatically
        /// transports items to the dump still and have no 'dump' option or toggle.」）
        /// 看到的正是「桶里的东西还是自动被送去垃圾场」——自动搬运把「倾倒」这个手动动作变成了空操作。
        /// 现在恒 false：本类的自动搬运 / 轮询 / Arrive·Leave / ClearTrash 补丁全部走不进来，
        /// 该特质的行为只剩 `TrashChute`（手动倾倒）。留着代码是为了以后要查旧逻辑时有据可依。
        /// </summary>
        private static bool Active
        {
            get { return false; }
        }

        /// <summary>旧判据（停用期间不再调用，保留以便回溯）。</summary>
        private static bool ActiveByPerk()
        {
            // ⚠ 读档 / 回主菜单的瞬间 `PlayerStore.Instance` 是 null，
            // `ModHelper.IsStartingPerkActive` 会触发 `new PlayerStore()` 构造
            // （里面 `new GameGridInventory` → `TreeNodeRender.Instantiate` → NRE）。
            // 所以这里必须兜住：场景没就绪就返回 false，静默跳过。
            try { return StartingOptions.Has(StartingOptions.PerkOnDump); }
            catch { return false; }
        }

        /// <summary>
        /// 取「当前真正在用的垃圾桶内容 inventory」。
        /// 读档后 `trashcanInvElement` 可能还是上一局的旧实例（玩家 2026-11-14「扔了但 mod 看不见」），
        /// 所以以垃圾桶**物品**的 contentWindow 子节点为准：那才是玩家拖进去的那个容器。
        /// </summary>
        private static GameInventory LiveTrashInv(EmporiumEntry entry)
        {
            try
            {
                var win = entry?.trashcan?.contentWindow;
                return win?.child as GameInventory;
            }
            catch { return null; }
        }

        /// <summary>诊断：把「活桶 / trashcanInvElement」两条线索一起打出来（refs=True 表示同一个实例）。</summary>
        private static string TrashDiag(EmporiumEntry entry)
        {
            try
            {
                var live = LiveTrashInv(entry);
                var old = entry?.trashcanInvElement;
                var tc = entry?.trashcan;
                return " live=" + (live == null ? "null" : live.GetHashCode().ToString())
                     + " trashcanInv=" + (old == null ? "null" : old.GetHashCode().ToString())
                     + " same=" + ReferenceEquals(live, old)
                     + " tcItem=" + (tc == null ? "null" : tc.uniqueId.ToString())
                     + " tcWin=" + (tc?.contentWindow == null ? "null" : tc.contentWindow.GetHashCode().ToString());
            }
            catch { return " diag-failed"; }
        }

        /// <summary>
        /// 幂等：挂回调 + 起轮询兜底。
        ///
        /// ⚠ 两个必须这样写的地方（玩家反馈「建在垃圾场上突然失效、垃圾桶满到没法处理」）：
        ///   1) **轮询要无条件启动**，不能等「垃圾桶已经存在」。读档那一刻垃圾桶物件往往还没生成
        ///      （`trashcanInvElement` 是 `MiscItemDirectory.Trashcan()` 创建时赋值的），
        ///      早期写法直接 return，结果整局都没有人把垃圾桶里的东西搬走；
        ///   2) 回调要按**实例**重挂：原版对 `onSlotAddItemEndFunc` 是赋值不是追加，
        ///      换档/重建后旧回调就没了，所以只要发现当前垃圾桶不是上次挂的那个就重挂一次。
        /// </summary>
        internal static void EnsureHook()
        {
            try
            {
                // 诊断（玩家 Ice Crystal 2026-11-14 再报「读档后失效」）：把关键状态打出来定位。
                // 只在头 6 次打，避免刷屏（`_misses` 恒 0 时旧写法每 15 秒刷一条）。
                try
                {
                    var e0 = EmporiumEntry.Instance;
                    if (_ensureDiag < 6 || !DspRunner.Alive)
                    {
                        _ensureDiag++;
                        DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：EnsureHook Active=" + Active
                                  + " 宿主活=" + DspRunner.Alive + " 轮询中=" + _sweeping
                                  + " 垃圾桶=" + (e0 != null && e0.trashcanInvElement != null)
                                  + " 地面=" + (e0 != null && e0.afterhourInventory != null));
                    }
                }
                catch { }

                if (!Active) return;

                // ① 轮询兜底：先起，不看垃圾桶在不在（循环里每 0.5 秒自己会查）
                //    ⚠ 判据里必须带上「宿主还活着」：读档 / 回主菜单会把 DspRunner 的物体销毁，
                //    协程跟着死，可静态 `_sweeping` 还是 true —— 只用它做判据就再也起不来了
                //    （玩家 2026-11-13：「建在垃圾场上 开局有效果，读档就没用了」）。
                if (!_sweeping || !DspRunner.Alive)
                {
                    _sweeping = true;
                    if (ModHook.Instance != null)
                    {
                        DspRunner.Run(SweepTrash());
                        DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：已启动垃圾桶轮询兜底"
                                  + (DspRunner.Alive ? "" : "（宿主重建）"));
                    }
                    else
                    {
                        _sweeping = false;       // 宿主还没就绪，下次再试
                    }
                }

                // ② 回调：按实例重挂；即使实例没换，原版赋值式写法也可能已经把我们顶掉
                var entry = EmporiumEntry.Instance;
                var live = LiveTrashInv(entry);
                var trash = live ?? entry?.trashcanInvElement;
                // 诊断：活桶 vs trashcanInvElement —— 只在「两条线索变化」时打一条，不刷屏。
                try
                {
                    string d = TrashDiag(entry);
                    if (!string.Equals(d, _lastDiag, StringComparison.Ordinal))
                    {
                        _lastDiag = d;
                        DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：桶取证" + d);
                    }
                }
                catch { }
                if (trash == null)
                {
                    if (++_misses <= 3)
                        DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：垃圾桶还没生成，靠轮询先顶着（第 " + _misses + " 次）");
                    return;
                }
                if (!_hooked || !ReferenceEquals(_hookedInv, trash) || !HasOurCallback(trash))
                {
                    try
                    {
                        trash.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)
                            Delegate.Combine(trash.onSlotAddItemEndFunc, _onAdded);
                        _hooked = true;
                        _hookedInv = trash;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：挂回调异常（靠轮询兜底）" + e);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：挂回调失败 " + e);
            }
        }

        /// <summary>
        /// 兜底轮询：每 0.5 秒扫一次垃圾桶内容，有东西就搬到地面。
        /// 之所以要轮询：原版会对 trashcanInvElement.onSlotAddItemEndFunc 直接赋值，可能覆盖我们追加的回调。
        /// </summary>
        private static IEnumerator SweepTrash()
        {
            var wait = new WaitForSeconds(0.5f);
            int tick = 0;
            try
            {
                while (true)
                {
                    yield return wait;
                    try
                    {
                        // 每 15 秒重挂一次回调：原版换档/重建会把 onSlotAddItemEndFunc 整个覆盖掉
                        if (++tick % 30 == 0) EnsureHook();
                        var entry = EmporiumEntry.Instance;
                        if (entry == null) continue;   // 场景切换中，先别碰 PlayerStore（否则会 new 一个把读档搞坏）
                        if (!Active) continue;
                        var trash = LiveTrashInv(entry) ?? entry.trashcanInvElement;
                        if (trash == null || entry.afterhourInventory == null) continue;
                        if (trash.childItems == null || trash.childItems.Count == 0) continue;

                        // 诊断：轮询到底看到桶里有几件、是哪几件（内容变了才打，避免刷屏）。
                        // 玩家「第二次留在桶里」时，这行能直接说明轮询到底看没看见它。
                        try
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (var it in trash.childItems) sb.Append(it == null ? "?" : it.identifier).Append('|');
                            string sig = trash.childItems.Count + ":" + sb;
                            if (!string.Equals(sig, _lastSeen, StringComparison.Ordinal))
                            {
                                _lastSeen = sig;
                                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：轮询看到桶里 " + trash.childItems.Count + " 件 → " + sb
                                          + " trash=" + trash.GetHashCode());
                            }
                        }
                        catch { }

                        // 桶里有东西就立刻搬走（不管人在店里还是垃圾场）。
                        // 不能等「走到垃圾场」才搬 —— 描述写的是「立刻」，而且桶的 10×10 格子很容易被塞满。
                        // 正常路径 = 进货架（人不在垃圾场）或直接落地（人在垃圾场），都由 MoveToStash 处理。
                        var items = new List<GameItem>(trash.childItems);
                        foreach (var item in items)
                        {
                            if (item == null) continue;
                            if (Stash() != null)
                            {
                                MoveToStash(item, trash, "轮询");
                                continue;
                            }
                            // 货架建不出来（极少见）：退回老办法，别把东西困在桶里
                            trash.Expel(item);
                            if (PlaceOnGround(entry, item))
                                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：把 " + item.identifier + " 放到垃圾场地面（无货架兜底）");
                            else
                                GraphUtils.TryAcceptAll(entry.backInvinvElement, item);
                        }
                        _sweepErrors = 0;   // 这一圈走通就复位
                    }
                    catch (Exception e)
                    {
                        // 读档后这里持续抛异常（owner 2026-11-14 复现）：打全量异常（类型+堆栈）定位，
                        // 只在前 5 次、之后每 30 次打一次，避免 0.5s 刷屏。
                        _sweepErrors++;
                        if (_sweepErrors <= 5 || _sweepErrors % 30 == 0)
                            Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：轮询搬运失败（第 " + _sweepErrors + " 次）" + e);
                    }
                }
            }
            finally
            {
                // 宿主被销毁（读档 / 回主菜单）时协程会走到这里 → 允许下一次 EnsureHook 重新启动
                _sweeping = false;
                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：轮询协程结束，下次挂载会重启");
            }
        }

        /// <summary>原版对 onSlotAddItemEndFunc 是**赋值**（`{ get; set; }`），会把我们顶掉 —— 这里看我们的委托还在不在。</summary>
        private static bool HasOurCallback(GameInventory inv)
        {
            try
            {
                var d = inv.onSlotAddItemEndFunc;
                if (d == null) return false;
                foreach (var one in d.GetInvocationList())
                    if (ReferenceEquals(one, _onAdded)) return true;
            }
            catch { }
            return false;
        }

        private static void OnTrashItemAdded(GameItem item, GameInventory inv, SlotMarker slot)
        {
            if (!Active || item == null) return;
            // 夜里我们自己把货架倒回桶里，会触发这个回调 —— 那一下必须无视，否则又搬回货架、清不掉。
            if (_nightClearing) return;
            // 诊断：回调到底在哪个 inventory 上触发？和当前 trashcanInvElement 是同一个吗？
            // 玩家 Ice Crystal 2026-11-14「第一次消失、第二次留在桶里」——怀疑读档后回调挂在旧/别的 inventory 上。
            try
            {
                var cur = EmporiumEntry.Instance?.trashcanInvElement;
                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：回调收到 " + item.identifier
                          + " inv=" + (inv == null ? "null" : inv.GetHashCode().ToString())
                          + " curTrash=" + (cur == null ? "null" : cur.GetHashCode().ToString())
                          + " match=" + ReferenceEquals(inv, cur));
            }
            catch { }
            // 延后一帧再搬，避免在"加入完成"回调里直接改同一个容器
            if (ModHook.Instance != null) DspRunner.Run(MoveNextFrame(item, inv));
        }

        private static IEnumerator MoveNextFrame(GameItem item, GameInventory from)
        {
            yield return null;
            if (_nightClearing) yield break;
            if (item == null) yield break;
            // 已经不在桶里了（玩家拖走了 / 被别的东西搬了 / 已经被销毁）就别动它
            try { if (from == null || !from.childItems.Contains(item)) yield break; } catch { }
            MoveToStash(item, from, "放入垃圾桶");
        }

        /// <summary>
        /// 把一件东西从垃圾桶搬走：平时进货架（玩家看不见，等于「丢进去就消失」），
        /// 人正在垃圾场时就**直接铺到地面**（当场就能捡回来，符合直觉）。
        /// 返回 false 表示货架建不出来 / 放不进 —— 调用方需要自己决定往哪塞，别把物品丢掉。
        /// </summary>
        private static bool MoveToStash(GameItem item, GameInventory from, string reason)
        {
            if (_moving || item == null) return false;
            // 只搬「确实还在源容器里」的东西（玩家已经拖走 / 已被销毁的别再动）
            if (from != null)
            {
                try { if (!from.childItems.Contains(item)) return false; } catch { }
            }

            // ① 人就在垃圾场：直接落到地面（这时共用地面只有垃圾场看得见）
            if (_atDump)
            {
                var entry = EmporiumEntry.Instance;
                if (entry?.afterhourInventory != null)
                {
                    _moving = true;
                    try
                    {
                        try { from?.Expel(item); } catch { }
                        if (PlaceOnGround(entry, item))
                        {
                            _oursOnGround.Add(item);
                            DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：把 " + item.identifier + " 直接放到垃圾场地面（" + reason + "）");
                            return true;
                        }
                        // 地面放不下 → 继续走下面的货架
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：直接放地面失败 " + e.Message);
                    }
                    finally
                    {
                        _moving = false;
                    }
                }
            }

            // ② 平时：进货架
            var stash = Stash();
            if (stash == null) return false;

            _moving = true;
            try
            {
                try { from?.Expel(item); } catch { }
                bool ok = GraphUtils.TryAcceptAll(stash, item) == 0;
                if (!ok)
                {
                    // 货架也是隐藏窗口，TryAcceptAll 常常找不到槽位 → 直接 UncheckedAccept（等价"塞进去"）
                    try { ok = stash.UncheckedAccept(item); } catch { ok = false; }
                }
                if (ok)
                {
                    // 塞尔皮科线路：食物「送到垃圾场」就记账（物品会被打标记，本体结算时去重）
                    SerpicoDumpFood.OnFoodMovedToGround(item);
                    DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：把 " + item.identifier + " 送进货架（" + reason + "）");
                }
                else
                {
                    // 货架放不进：退回原容器，绝不销毁
                    try { if (from != null) GraphUtils.TryAcceptAll(from, item); } catch { }
                    DiagSwitch.Warn(Plugin.LogTag + " 建在垃圾场上：货架放不进，" + item.identifier + " 先留在桶里");
                }
                return ok;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：搬进货架失败 " + e);
                return false;
            }
            finally
            {
                _moving = false;
            }
        }

        /// <summary>
        /// 暂存货架：`new GameGridInventory(12, 9)`，不挂任何面板/窗口，所以玩家看不到、
        /// 也就不会像共用地面那样「在博士店地板上出现」。懒建（建的时候场景必须已经就绪）。
        /// </summary>
        private static GameGridInventory Stash()
        {
            if (_stash != null) return _stash;
            try
            {
                _stash = new GameGridInventory(12, 9);
                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：暂存货架已建好 12×9（" + _stash.GetHashCode() + "）");
            }
            catch (Exception e)
            {
                _stash = null;
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：暂存货架建不出来（退回桶里憋着）" + e.Message);
            }
            return _stash;
        }

        /// <summary>读档 / 开新档：上一局的货架和地面记账全部作废（货架本来就不进存档）。</summary>
        internal static void ResetSession(string reason)
        {
            // 先把旧货架的 UI 物件收掉（它没挂窗口，不销毁会一直飘在内存里）
            try
            {
                var old = _stash;
                var go = old?.rectTransform != null ? old.rectTransform.gameObject : null;
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            catch { }

            _atDump = false;
            _nightClearing = false;
            _stash = null;
            _oursOnGround.Clear();
            _hooked = false;
            _hookedInv = null;
            _lastSeen = "";
            _lastDiag = "";
            _misses = 0;
            DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：暂存货架与地面记账已重置（" + reason + "）");
        }

        /// <summary>
        /// 把物品放到「地面」。注意 GraphUtils.TryAcceptAll 返回的是 **没放进去的数量**（0 = 成功）。
        /// 而且店内地面的窗口是隐藏的，TryAcceptAll 找不到槽位，所以失败时退回 UncheckedAccept
        /// （原版也用 UcheckedAccept 做后仓搬运，等价于"直接塞进去"）。
        /// </summary>
        private static bool PlaceOnGround(EmporiumEntry entry, GameItem item)
        {
            int leftover = GraphUtils.TryAcceptAll(entry.afterhourInventory, item);
            if (leftover == 0) SerpicoDumpFood.OnFoodMovedToGround(item);
            if (leftover == 0) return true;
            return entry.afterhourInventory.UncheckedAccept(item);
        }

        // ---------------------------------------------------------------- 货架 ⇄ 垃圾场地面（owner 2026-11-20 定稿 B）
        //
        // 玩家 Selector_tama 报：「我开了新档同时有残疾和住在垃圾场，然后每次去博士家队伍徽发现左下角的
        //   地上有之前扔的所有垃圾，然后一会去就同时带回去了，包括文档和核废料。」
        //
        // 根因（反编译核实）：垃圾场的「地面」面板用的就是 `EmporiumEntry.afterhourInventory`
        //   （`EmporiumEntry.cs:1967` 建 "ground" 面板），而这个容器是**所有下班后地点共用**的；
        //   `DrJacksonLocation.cs:143-150` 更狠：离开博士店时会把 afterhourInventory 里的**所有东西**
        //   塞回后仓（日志 "Adding item left on ground to back inv"）；
        //   `MapUIManager.OnReturning()`（:293）则把地面上的东西 Expel 掉。
        //
        // 所以不能像 0.9.673 那样「一丢就塞进共用地面」。现在：
        //   · 物品一进垃圾桶 → 立刻进**我们自己的货架**（`_stash`，见 `MoveToStash`），玩家看不见；
        //   · 进垃圾场（`DumpingGroundLocation.Arrive`）→ 货架铺到垃圾场地面（共用容器，但此刻只有这里看）；
        //   · 离开垃圾场（`Leave`，排在 Serpico 那个 handler 之后）→ 把**我们铺上去、玩家没拿走**的收回货架；
        //   · 其它下班后地点 / 回店时不铺任何东西 → 博士家等地的地面永远是空的；
        //   · 过夜 → `ClearNightTrash` 把货架倒回桶再走原版 `ClearTrash`，对应「过夜前取回」。
        private static bool _atDump;

        /// <summary>暂存「已经送走、等玩家去垃圾场取」的垃圾。不挂窗口，所以玩家看不见；也不进存档。</summary>
        private static GameGridInventory _stash;

        /// <summary>我们铺到地面、还没被玩家拿走的东西（只收我们放的，不动玩家自己丢的）。</summary>
        private static readonly HashSet<GameItem> _oursOnGround = new HashSet<GameItem>();

        [HarmonyPatch(typeof(DumpingGroundLocation), nameof(DumpingGroundLocation.Arrive))]
        internal static class DumpArrivePatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                _atDump = true;
                MaterializeStash("进垃圾场");
            }
        }

        [HarmonyPatch(typeof(DumpingGroundLocation), nameof(DumpingGroundLocation.Leave))]
        internal static class DumpLeavePatch
        {
            private static void Postfix()
            {
                _atDump = false;
                if (!Active) return;
                RetrieveGroundToStash("离开垃圾场");
            }
        }

        /// <summary>进垃圾场时，把货架里的垃圾铺到地面（这就是描述里「垃圾场的地上」）。</summary>
        internal static void MaterializeStash(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                var stash = _stash;
                if (entry?.afterhourInventory == null || stash == null) return;
                var items = new List<GameItem>(stash.childItems);
                int moved = 0;
                foreach (var item in items)
                {
                    if (item == null) continue;
                    stash.Expel(item);
                    if (PlaceOnGround(entry, item)) { _oursOnGround.Add(item); moved++; }
                    else
                    {
                        // 地面放不下：退回货架，别丢
                        try { if (stash.UncheckedAccept(item)) continue; } catch { }
                        try { GraphUtils.TryAcceptAll(entry.backInvinvElement, item); } catch { }
                        DiagSwitch.Warn(Plugin.LogTag + " 建在垃圾场上：地面放不下，退到后仓 " + item.identifier);
                    }
                }
                if (moved > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：把货架上 " + moved + " 件铺到垃圾场地面（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：铺到地面失败 " + e.Message); }
        }

        /// <summary>离开垃圾场时，把玩家没拿走的、我们铺上去的东西收回货架。</summary>
        internal static void RetrieveGroundToStash(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry?.afterhourInventory == null) { _oursOnGround.Clear(); return; }
                int moved = 0, kept = 0, failed = 0;
                foreach (var item in new List<GameItem>(_oursOnGround))
                {
                    if (item == null) continue;
                    if (!entry.afterhourInventory.childItems.Contains(item)) { kept++; continue; }   // 玩家拿走了
                    entry.afterhourInventory.Expel(item);
                    if (MoveToStash(item, null, "离开垃圾场收回")) moved++;
                    else
                    {
                        failed++;
                        try { GraphUtils.TryAcceptAll(entry.backInvinvElement, item); } catch { }
                    }
                }
                _oursOnGround.Clear();
                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：离开垃圾场，收回货架 " + moved + " 件（玩家拿走 " + kept
                          + " 件，货架放不下转后仓 " + failed + " 件）（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：收回失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 夜间清桶（桶里的剩货过夜销毁）
        /// <summary>
        /// 夜间结算时把「货架 + 垃圾桶」里的垃圾按原版规则销毁掉，保证「过夜前取回、剩下的过夜清掉」成立。
        ///
        /// 两个必须由我们主动做的原因：
        ///   1) 清桶：全工程**只有** `PlayerStore.HandleJanitorial()`（`PlayerStore.cs:1990` 的
        ///      `ClearTrash()`，调用点在 `:1979`）会清桶；另一处是 `DebugPanel.ForceClearTrashcan()` 那个
        ///      调试命令。而且 `HandleJanitorial` 只有走到「服务已解锁且正在使用」那一支才会清 ——
        ///      没开清洁服务的原版存档本来就不清桶（桶要靠玩家自己买服务才倒）。
        ///      「建在垃圾场上」为了不涨肮脏度把整个 `HandleJanitorial()` 拦掉了
        ///      （`PerkPatches.JanitorialDisabledPatch` 返回 false）→ ClearTrash 一夜都不会执行。
        ///      玩家 2026-11-19 实测的死锁就是这么来的：桶里的东西没有出口，几天塞满 10×10 桶格，
        ///      塞满之后连「拿出来再放回去」也送不走。
        ///   2) 清货架：垃圾现在一进桶就进我们的货架（`MoveToStash`），所以「过夜销毁」必须连货架一起清，
        ///      否则货架会无限攒，下次进垃圾场铺出一座垃圾山。
        ///
        /// 做法：先把货架里的东西倒回垃圾桶（原版 `ClearTrash` 只认桶里的东西），再调 `ClearTrash()`。
        /// 按原版规则，危险废料（`HAZARDOUS_WASTE_TAG`）和装在走私暗格里的东西**不销毁**，这两种会留在桶里
        /// （原版行为：要么玩家自己搬走，要么一直占格子）。
        ///
        /// 调用时机：`PlayerStore.HandleJanitorial()` 的 Prefix 里（夜间结算），此时玩家在店里、不在垃圾场。
        /// </summary>
        internal static void ClearNightTrash(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null || entry.trashcan == null || entry.trashcanInvElement == null) return;
                var trash = LiveTrashInv(entry) ?? entry.trashcanInvElement;

                // ① 货架先倒回桶里（期间把回调关掉，免得它又搬回货架）
                int stashed = 0, returned = 0;
                var stash = _stash;
                if (stash != null && trash != null)
                {
                    _nightClearing = true;
                    try
                    {
                        foreach (var item in new List<GameItem>(stash.childItems))
                        {
                            if (item == null) continue;
                            stashed++;
                            stash.Expel(item);
                            bool ok = GraphUtils.TryAcceptAll(trash, item) == 0;
                            if (!ok) { try { ok = trash.UncheckedAccept(item); } catch { ok = false; } }
                            if (ok) returned++;
                            else { try { stash.UncheckedAccept(item); } catch { } }   // 桶也满：留在货架，下晚再试
                        }
                    }
                    finally { _nightClearing = false; }
                }

                // ② 先把**非自有**物品救出桶外（地下交易的材料），否则原版 ClearTrash 会把它们销毁。
                // ⚠⚠ 2026-12-16 玩家 Leeking247：
                //   「The "Smuggling Trash Can" trait throws out your trade items when you turn both
                //     empty trash and under ground trade on」
                //   机制：走私垃圾桶（`PerkNoTrash`）把垃圾桶容器改成了暗格，**地下交易的材料
                //   （非自有货）就放在这个容器里**；而 `ClearNightTrash` 走原版 `ClearTrash()`
                //   销毁「桶里所有东西」⇒ 交易材料被当成垃圾清掉。
                //   原版对「装在走私暗格里的东西」有豁免，但这些材料是**直接放在**暗格容器里，
                //   不是套在暗格道具内部，豁免判据命中不了。
                //   修法：清桶前把非自有物品搬进货架（`_stash`），搬不进去就退回玩家背包；
                //   若仍有非自有物品留在桶里，**这一晚不清桶**（宁可垃圾多留一晚，也绝不销毁交易材料）。
                int rescued = 0, rescuedFail = 0;
                if (trash != null)
                {
                    var leaked = new List<GameItem>();
                    try
                    {
                        var all = GraphUtils.FindAllChildrenType<GameItem>(trash);
                        if (all != null)
                        {
                            for (int i = 0; i < all.Count; i++)
                            {
                                var it = all[i];
                                if (it == null) continue;
                                bool owned = true;
                                try { owned = GeneralHelper.IsItemOwned(it); } catch { }
                                if (!owned) leaked.Add(it);
                            }
                        }
                    }
                    catch { }

                    for (int i = 0; i < leaked.Count; i++)
                    {
                        var it = leaked[i];
                        bool saved = false;
                        if (stash != null)
                        {
                            try { stash.Expel(it); saved = stash.UncheckedAccept(it); }
                            catch { saved = false; }
                        }
                        if (!saved)
                        {
                            try
                            {
                                var em = EmporiumEntry.Instance;
                                if (em != null) { em.TryAddToPlayerInv(it); saved = it.parentInventory != null; }
                            }
                            catch { saved = false; }
                        }
                        if (saved) rescued++; else rescuedFail++;
                    }
                }
                if (rescued > 0 || rescuedFail > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：清桶前救出非自有物品（交易材料）" + rescued
                              + " 件" + (rescuedFail > 0 ? "，救不出 " + rescuedFail + " 件" : ""));
                }
                if (rescuedFail > 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 建在垃圾场上：桶里还有 " + rescuedFail
                              + " 件非自有物品搬不走 → **今晚不清桶**（宁可垃圾多留一晚，也不销毁交易材料）");
                    return;
                }

                // ③ 原版清桶（销毁 + garbageLevel 归零）
                int before = GraphUtils.FindAllChildrenType<GameItem>(entry.trashcan).Count;
                if (before > 0 && PlayerStore.Instance != null) PlayerStore.Instance.ClearTrash();
                int after = GraphUtils.FindAllChildrenType<GameItem>(entry.trashcan).Count;
                if (before > 0 || stashed > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：夜间清桶 货架 " + stashed + " 件（倒回桶 " + returned
                              + " 件）→ 桶 " + before + " 件 → 剩 " + after
                              + " 件（危险废料 / 走私暗格里的按原版保留）（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                _nightClearing = false;
                Debug.LogWarning(Plugin.LogTag + " 建在垃圾场上：夜间清桶失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 夜间兜底
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.ClearTrash))]
        internal static class ClearTrashPatch
        {
            /// <summary>
            /// `ClearTrash` 是原版唯一的「倒垃圾桶」入口，它只清**桶里**的东西。
            ///
            /// 我们的垃圾平时在货架里（`_stash`），所以真正的稀释在 `ClearNightTrash`：
            /// 先把货架倒回桶，再让它调到这里。这个 Prefix 只做两件事：
            ///   · 把「不在垃圾场」的状态复位（夜里在店里）；
            ///   · 补一次 `EnsureHook()`（幂等），保证回调与轮询还挂着。
            /// 绝不在这里往`afterhourInventory`（共用地面）搬东西 —— 那正是 Selector_tama 报的 bug。
            /// </summary>
            private static void Prefix()
            {
                _atDump = false;          // 夜里在店里，肯定不在垃圾场
                if (!Active) return;
                EnsureHook();
            }
        }
    }
}


