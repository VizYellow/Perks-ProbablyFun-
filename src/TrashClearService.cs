using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 走私垃圾桶（`dsp_no_trash`，-2）的**可选清桶**：一项夜间服务「清除垃圾桶内物品」。
    ///
    /// owner 2026-12-11 定稿（方案 A：放在夜间服务里）：
    ///   · **默认关闭**；
    ///   · 打开后**当晚生效，次日自动关闭**（不保持打开）；
    ///   · **需要夜间清洁服务开着才能打开**；清洁服务一关，这一项**自动关**。
    ///
    /// 为什么不能直接放行原版 `ClearTrash`：
    ///   原版清桶只在 `PlayerStore.HandleJanitorial()` 里执行（`PlayerStore.cs:1990`），
    ///   而「垃圾管道（原建在垃圾场上）」为不涨肮脏度把整个 `HandleJanitorial()` 拦掉了
    ///   （`PerkPatches.JanitorialDisabledPatch` 返回 false）——两者现在**不再互斥**（owner 定稿 D），
    ///   所以同时拥有时原版清桶一夜都不会跑。这里因此自己清，不依赖原版那一条链。
    /// </summary>
    internal static class TrashClearService
    {
        internal const string ServiceId = "DSP_TRASH_CLEAR";
        internal const string JanitorialId = "JANITORIAL_SERVICE";

        internal static bool Active
        {
            get { try { return StartingOptions.Has(StartingOptions.PerkNoTrash); } catch { return false; } }
        }

        /// <summary>清洁服务是否「已解锁且正在使用」——这是本项能不能打开的前提。</summary>
        internal static bool JanitorialOn()
        {
            try
            {
                var services = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                if (services == null) return false;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s == null) continue;
                    if (!string.Equals(s.id, JanitorialId, StringComparison.Ordinal)) continue;
                    return s.unlocked && s.isUsing;
                }
            }
            catch { }
            return false;
        }

        /// <summary>把服务挂进夜间服务表 / 同步它的可选项状态。幂等，挂在 BeginDay。</summary>
        internal static void EnsureService(string reason, bool resetUsing)
        {
            if (!Active)
            {
                // 2026-12-11：特质被移除（例如用心灵重编程器卸掉「走私垃圾桶」）时，
                // 把我们加的夜间服务从列表里**摘掉**，不留一行永远不可用的脏服务。
                try
                {
                    var svcs = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                    if (svcs != null)
                    {
                        for (int i = svcs.Count - 1; i >= 0; i--)
                        {
                            var s = svcs[i];
                            if (s != null && s.id == ServiceId)
                            {
                                svcs.RemoveAt(i);
                                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：特质已移除，摘掉夜间服务「清除垃圾桶内物品」");
                            }
                        }
                    }
                }
                catch { }
                return;
            }
            try
            {
                var services = PlayerStore.Instance != null ? PlayerStore.Instance.storeService : null;
                if (services == null || services.Count == 0) return;

                bool janitor = JanitorialOn();

                StoreService svc = null;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s != null && s.id == ServiceId) { svc = s; break; }
                }

                if (svc == null)
                {
                    services.Add(new StoreService
                    {
                        id = ServiceId,
                        displayName = Txt.Get("dsp_no_trash_clear_service"),
                        description = "",
                        cost = 0,
                        unlocked = janitor,
                        introduced = true,
                        isUsing = false,          // 默认关闭
                        isMandatory = false,
                        tooltip = "",
                    });
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：新增夜间服务「清除垃圾桶内物品」（可用=" + janitor + "，" + reason + "）");
                    return;
                }

                // 可用性跟着清洁服务走
                if (svc.unlocked != janitor) svc.unlocked = janitor;
                // 清洁关了 ⇒ 这一项自动关
                if (!janitor && svc.isUsing) svc.isUsing = false;
                // 复位语义按调用点区分：
                //   · 换天（resetUsing=true）：一律复位成「关」 —— 默认关闭、次日不保持；
                //   · 面板刷新（resetUsing=false）：**绝不动玩家的勾选**，
                //     否则玩家点一下、RefreshUI 立刻把它清掉，这个选项就永远打不开。
                if (resetUsing && janitor && svc.isUsing && !_runningTonight)
                {
                    svc.isUsing = false;
                }
                svc.cost = 0;

            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：挂夜间服务失败 " + e.Message);
            }
        }

        private static bool _runningTonight;

        /// <summary>
        /// 夜间结算：服务被勾选 ⇒ 清空垃圾桶内的物品。
        /// 口径沿用原版 ClearTrash 的「清空销毁」，但**跳过危险废料与暗格物品**（那两类原版也不动）。
        /// </summary>
        internal static void RunIfRequested()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var services = store != null ? store.storeService : null;
                if (services == null) return;

                StoreService mine = null;
                for (int i = 0; i < services.Count; i++)
                {
                    var s = services[i];
                    if (s != null && s.id == ServiceId) { mine = s; break; }
                }
                if (mine == null) return;

                // 只有「今晚被勾选 + 清洁服务也开着」才清
                // ⚠ 2026-12-13：不加日志的话「没清」永远查不出来是勾选没生效还是判据跳过，
                //   所以每条提前返回都留一行（玩家再报时直接看这三行）。
                if (!mine.unlocked)
                {
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：今晚没清 —— 清洁服务没开（本项未解锁）");
                    return;
                }
                if (!mine.isUsing)
                {
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：今晚没清 —— 玩家没勾选「清除垃圾桶内物品」（默认关、只当晚生效）");
                    return;
                }
                if (!JanitorialOn())
                {
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：今晚没清 —— 夜间清洁服务当前没有开启");
                    return;
                }

                _runningTonight = true;
                try
                {
                    int n = ClearTrashcanContents();
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：按玩家选择清空垃圾桶 " + n + " 件（仅此一晚，明天自动关闭）");
                }
                finally
                {
                    _runningTonight = false;
                    // 立刻关掉自己：做到「打开后不会保持打开」
                    try { mine.isUsing = false; } catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：清桶失败 " + e.Message);
            }
        }

        /// <summary>
        /// 清空垃圾桶内容物；危险废料与走私暗格本体跳过（与原版 `ClearTrash` 同口径）。
        ///
        /// ⚠ 2026-12-13 玩家無垢 / 做减求空：「選了走私垃圾桶 + 清潔服務 + 清潔垃圾桶還是不會清理，
        ///   本來想玩開箱的，但現在沒辦法清理報廢的箱子了」。
        ///   根因：以前对**容器**（开箱者开完的报废箱子 `loot_crate_*`、背包等）直接 `it.Destroy()`，
        ///   而「还有内含物的容器」这一下会失败（或者只把外壳删掉留下内含物），异常被吞掉 ⇒
        ///   玩家看到的就是「清完还是原样、件数 0」。现在改成**先清容器内的东西、再删容器本身**。
        ///   顺带每次都打一行「看到 N 件 / 清掉 M 件 / 跳过 K 件（危险废料 a、暗格 b、失败 c）」，
        ///   下次再报同类问题时一眼能定性。
        /// </summary>
        private static int ClearTrashcanContents()
        {
            int n = 0, seen = 0, hazard = 0, kept = 0, failed = 0;
            try
            {
                var entry = EmporiumEntry.Instance;

                // ⚠ 2026-12-14 玩家「無垢」排查结论（反编译已复核）：不要用 `entry.trashcanInvElement`。
                //   那是**只在造桶那一刻写一次**的缓存（唯一写入点 `MiscItemDirectory.cs:997`），
                //   读档/换场景重建垃圾桶后它指向**上一局的旧实例**，枚举出来通常是空的
                //   ⇒ 表现就是「清桶没反应」。原版 `PlayerStore.ClearTrash()`（:1996）自己也是
                //   从 `EmporiumEntry.Instance.trashcan` **物品**往下遍历，而不是这个缓存。
                //   统一走 `TrashInv`（活引用优先，且按原版口径从物品遍历）。
                var items = TrashInv.Items(entry);
                if (items == null)
                {
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：取不到垃圾桶内容物列表，今晚没清");
                    return 0;
                }
                if (items.Count == 0)
                {
                    Debug.Log(Plugin.LogTag + " 走私垃圾桶：垃圾桶本来就是空的，今晚没清");
                    return 0;
                }

                // 倒序删，避免边遍历边改集合
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    var it = items[i];
                    if (it == null) continue;
                    seen++;
                    try
                    {
                        // ⚠ 判据**照抄原版** `PlayerStore.ClearTrash`（:2004）：
                        //     if (!GeneralHelper.IsHazardousWaste(item) && !IsKeptInTrash(item)) { Destroy(); }
                        //   我第一版自己猜了 RADIOACTIVE 类型 + 暗格库存 id，两处都不对：
                        //   危险废料的真判据是 `GeneralHelper.IsHazardousWaste`；而「保留」判据
                        //   `IsKeptInTrash`（:2012-2020）认的是 **`smuggler_bay_mod`**（走私暗格那个 mod
                        //   本体及其子物品），不是暗格库存 id。用错会把危险废料和暗格本体一起清掉。
                        if (GeneralHelper.IsHazardousWaste(it)) { hazard++; continue; }
                        // ⚠ 2026-12-16 深审补漏：原版「永不清理」白名单是**两条**，不是一条。
                        //   反编译 `PlayerStore.IsNeverCleared`（PlayerStore.cs:2210-2216）：
                        //       `if (!item.IsID("smuggler_bay_mod")) return HackedKeycardHelper.IsHackedKeycard(item); return true;`
                        //   即：走私暗格本体 **或** 被黑钥匙卡（`HACKED_KEYCARD_TAG`）。
                        //   而且 `IsKeptInTrash`（:2195-2208）还会**扫子项**：
                        //       `foreach (child in FindAllChildrenType(item)) if (IsNeverCleared(child)) return true;`
                        //   我们以前只认暗格本体 ⇒ 玩家丢进垃圾桶的**被黑钥匙卡会被直接销毁**（丢进度物品）。
                        if (IsNeverCleared(it)) { kept++; continue; }
                        var keptParent = GraphUtils.FindParentType(it,
                            (GameItem parent) => parent.IsID("smuggler_bay_mod"));
                        if (keptParent != null) { kept++; continue; }
                        // 子项里的「永不清理」物：整件都跳过（原版 IsKeptInTrash 同一口径）
                        if (HasNeverClearedChild(it)) { kept++; continue; }
                        if (DestroyWithContents(it)) n++;
                        else failed++;
                    }
                    catch { failed++; }
                }
                Debug.Log(Plugin.LogTag + " 走私垃圾桶：清桶 —— 看到 " + seen + " 件，清掉 " + n
                          + " 件；跳过 " + hazard + " 件危险废料 / " + kept + " 件暗格本体，失败 " + failed + " 件");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：清桶异常 " + e.Message);
            }
            return n;
        }

        /// <summary>
        /// 删掉一件物品**连同它的内含物**：容器（报废的箱子 / 背包 / 储藏格子）直接删会失败，
        /// 所以先把里面的东西递归删掉，再删容器本身。返回是否删除成功。
        /// </summary>
        /// <summary>
        /// 原版「永不清理」判据（`PlayerStore.IsNeverCleared`，PlayerStore.cs:2210-2216 反编译原件）：
        ///   `!item.IsID("smuggler_bay_mod") ? HackedKeycardHelper.IsHackedKeycard(item) : true`
        /// 即：走私暗格本体 **或** 被黑钥匙卡（`HACKED_KEYCARD_TAG`）。
        /// </summary>
        private static bool IsNeverCleared(GameItem it)
        {
            if (it == null) return false;
            try { if (it.IsID("smuggler_bay_mod")) return true; } catch { }
            try { if (HackedKeycardHelper.IsHackedKeycard(it)) return true; } catch { }
            return false;
        }

        /// <summary>
        /// 内部有没有「永不清理」物（原版 `IsKeptInTrash` 的第三段：扫子项，命中一件就整件保留）。
        /// </summary>
        private static bool HasNeverClearedChild(GameItem it)
        {
            if (it == null) return false;
            System.Collections.Generic.List<GameItem> kids = null;
            try { kids = GraphUtils.FindAllChildrenType<GameItem>(it); } catch { kids = null; }
            if (kids == null || kids.Count == 0) return false;
            for (int i = 0; i < kids.Count; i++)
            {
                var kid = kids[i];
                if (kid == null || ReferenceEquals(kid, it)) continue;
                if (IsNeverCleared(kid)) return true;
            }
            return false;
        }

        private static bool DestroyWithContents(GameItem it)
        {
            if (it == null) return false;
            int guard = 0;
            try
            {
                // 递归上限防环（容器套容器，正常不会超过 8 层）
                while (guard++ < 8)
                {
                    System.Collections.Generic.List<GameItem> kids = null;
                    try { kids = GraphUtils.FindAllChildrenType<GameItem>(it); } catch { kids = null; }
                    if (kids == null || kids.Count == 0) break;
                    bool removed = false;
                    for (int k = kids.Count - 1; k >= 0; k--)
                    {
                        var kid = kids[k];
                        if (kid == null || ReferenceEquals(kid, it)) continue;
                        // ⚠ 2026-12-13：递归清内含物时也要**保留**走私暗格本体与危险废料 ——
                        //   否则「把走私暗格塞进垃圾桶里的箱子、再清桶」会把整个暗格一起销毁（玩家丢东西）。
                        //   顶层判据已经跳过它们，但容器一旦被销毁，容器里的暗格就没人保护了。
                        try { if (kid.IsID("smuggler_bay_mod")) continue; } catch { }
                        try { if (GeneralHelper.IsHazardousWaste(kid)) continue; } catch { }
                        // 递归里同样要保住「永不清理」的第二类（被黑钥匙卡）；原版
                        // `IsKeptInTrash` 扫子项时用的就是 `IsNeverCleared`，口径必须一致。
                        try { if (IsNeverCleared(kid)) continue; } catch { }
                        try { kid.Destroy(); removed = true; } catch { }
                    }
                    if (!removed) break;
                }
            }
            catch { }
            try { it.Destroy(); return true; }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：销毁 " + (it.identifier ?? "?")
                                 + " 失败（多半是容器还有内含物） " + e.Message);
                return false;
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayServicePatch
        {
            private static void Postfix() { EnsureService("换天刷新", true); }
        }

        /// <summary>
        /// 夜间服务面板每次刷新时同步可用性。
        /// 为什么需要：`unlocked`（= 清洁服务是否开着）原来只在**换天**同步，
        /// 玩家若在当天晚上才把夜间清洁服务勾上，我们这一项要等到第二天才变可用 —— 体感是「勾了没反应」。
        /// ⚠ 这里用 `resetUsing: false`：面板刷新会在玩家点复选框之后触发（OnToggled → RefreshUI），
        ///   若一并复位 isUsing，玩家刚勾上的选择会被立刻清掉。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.RefreshUI))]
        internal static class RefreshUiAvailabilityPatch
        {
            private static void Postfix() { EnsureService("夜间面板刷新", false); }
        }

        /// <summary>
        /// ⚠ 2026-12-14 玩家「無垢」二次反馈「垃圾桶清理好像并没有修复」的**真正根因**：
        ///
        /// `EndOfDayUIManager.RefreshUI()`（反编译 :102-137）**只更新金额与按钮状态，完全不重建服务行**；
        /// 服务行是 `InitUI()`（:165-192）里一次性建的，而且建之前有一道
        /// `if (!(!item.unlocked || flag)) BuildServiceRow(item);` —— **`unlocked == false` 的行直接不建**。
        ///
        /// 于是真实场景是：玩家晚上打开夜间面板时清洁服务还没勾 ⇒ 我们这一项 `unlocked=false`
        /// ⇒ **那一行根本没被建出来**；玩家随后勾上清洁服务，`OnToggled → RefreshUI`
        /// 只把 `unlocked` 改成 true，**行不会补建** ⇒ 玩家永远看不到「清除垃圾桶内物品」这个勾选框，
        /// 自然「清理没生效」。换天再进来时才恢复正常（这也是它看起来"时好时坏"的原因）。
        ///
        /// 修法：在 `InitUI` 建行**之前**（Prefix）先把我们的服务与可用性同步好，
        /// 这样每次打开面板，行都按当时的真实状态建出来。`EnsureService` 本身幂等。
        /// </summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class InitUiSyncPatch
        {
            private static void Prefix() { EnsureService("夜间面板打开", false); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightClearPatch
        {
            private static void Postfix() { RunIfRequested(); }
        }
    }
}
