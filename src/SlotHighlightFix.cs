using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 自建 `GameSlotInventory` 的「红框高亮」清除工具 —— 现在是**根治版**，不再是事后灭火。
    ///
    /// owner 2026-11-24 追问：「无人机额外口袋和水管水培的种子槽边框显示为红色」是不是由调用的东西决定的。
    /// 反编译把机制查清了（结论见下，代码在最后）：
    ///
    /// ① **红色本身来自游戏的拖拽反馈，不是我们的代码**：
    ///    `ItemMouseDragHandler` / `ItemSelectHandler` 里有 6 处
    ///    `HighlightSlot(slot, numTransfer > 0 ? Green : Red, doReplace: true)`
    ///    （dump 里 `__c__DisplayClass48_0_33557000.cs:495/506/516/669/679/794`），
    ///    它们把返回的 `List&lt;TreeNodeRender&gt;` **丢掉**，没有任何人负责关。
    ///    我们的槽拒收那件物品时 `numTransfer == 0` → 传的就是 **Red**。
    ///    所以「红还是绿」确实由**槽的接收过滤**决定（我们设的 `mayInventoryAddItemFunc` /
    ///    `ContainerHelper.AllowOnly*`），但红本身不是我们画的。
    ///
    /// ② **为什么红框一直留着**：我们的自建槽不在 `HighlightManager` 的记账链里。
    ///    `HighlightManager.Try()`（HighlightManager.cs:6-17）= `Clear(); HighlightSlot(slot, color, doReplace: false);`
    ///    而 `GameSlotInventory.HighlightSlot`（GameSlotInventory.cs:321-338）只在
    ///    `!highlight.image.enabled || doReplace` 时才写色并返回节点。
    ///    一旦被①那条 `doReplace:true` 点亮，`enabled` 就是 true →
    ///    `Try()` 什么都不写、返回空 list → 什么都没记账 → `HighlightManager.Clear()` 没得清
    ///    → **永远不会自己关掉**。原版槽的红走 `Try()`：同一次拖拽里先 Clear 再点、且记了账，拖拽结束即关。
    ///
    /// ③ **空槽更没人回访**：槽里没有 `GameItem`，游戏的悬停/选中检测命中不了它，
    ///    连「重新上一次色」的机会都没有 —— 只有我们主动关才行。
    ///
    /// 根治办法（本文件）：把自建槽登记进 `_registry`，再 **Postfix `HighlightManager.Clear()`**，
    /// 每次游戏清理高亮记账时把我们自建槽的 highlight 层一并关掉。
    /// `Try()` 的顺序是 `Clear()` → 重新点亮，所以：
    ///   · 拖拽经过时**绿框照常亮**（我们先关，`HighlightSlot(doReplace:false)` 再写色并记账）；
    ///   · 被 `doReplace:true` 写死的红框，下一次鼠标移动 / 拖拽结束就被清掉。
    ///
    /// 原来的反射兜底（`Clear` 直接把 `image.enabled` 置 false）保留：`RenderHandler.current`
    /// 为空时 `ClearHighlight()` 会静默失败，反射那条路不依赖它。
    /// </summary>
    internal static class SlotHighlightFix
    {
        private static readonly FieldInfo HighlightField =
            typeof(GameSlotInventory).GetField("highlight", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo BackgroundField =
            typeof(GameSlotInventory).GetField("background", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo InsideBorderField =
            typeof(GameSlotInventory).GetField("insideBorder", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo StolenInnerField =
            typeof(GameSlotInventory).GetField("stolenInner", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo BackgroundImageField =
            typeof(GameSlotInventory).GetField("backgroundImage", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CellNodeField =
            typeof(GameSlotInventory).GetField("cellNode", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>
        /// 2026-11-28 红框定性突破：构造里还有三层从没被 dump 过 —— `inner`、`stolenUI`（私有字段）、
        /// `handler`（public 属性）。原版所有面板组件都显式关自己的 inner（MachineryPanel.cs:63 等），
        /// 我们手造 `new GameSlotInventory()` 没人关 ⇒ inner 可能默认亮着，红大概率在这层。
        /// </summary>
        private static readonly FieldInfo InnerField =
            typeof(GameSlotInventory).GetField("inner", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo StolenUIField =
            typeof(GameSlotInventory).GetField("stolenUI", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>我们自建的、需要「高亮记账补刀」的槽（引用比较）。</summary>
        private static readonly List<GameSlotInventory> _registry = new List<GameSlotInventory>();

        private static bool _logged;
        private static bool _loggedSweep;
        private static bool _loggedHook;

        /// <summary>
        /// 诊断开关（2026-11-28，红框复发）：原来 `_loggedDump` 是**全局一次**，导致「登记那一刻」
        /// dump 完就再也不打了，看不到「窗口真正 Show 之后」的六层状态 —— 而玩家报的是
        /// 「一进面板就红」，红可能是 Show/layout 期间才写上的。改成**每个 tag 各打一次**、总数封顶。
        /// </summary>
        private static readonly HashSet<string> _dumpTags = new HashSet<string>();
        private static int _dumpCount;
        private const int DumpMax = 8;

        /// <summary>
        /// 2026-11-30 红框根治：把自建 `GameSlotInventory` 按**原版机械面板**的样子打扮一遍。
        ///
        /// 为什么以前会红：我们裸建 `new GameSlotInventory()` 直接塞进窗口，从没走过原版
        /// `MachineHelper.Panel(...)` → `WrapInIntake`（MachineHelper.cs:90-97）→
        /// `MachineryStyle.ApplyInventoryStyle`（MachineryStyle.cs:294-348）→
        /// `GameSlotInventory.SetMachineryStyle()`（GameSlotInventory.cs:138-152）这条链，
        /// 于是 `background`（构造里 :116 就是 enabled=true、上了 Tan 色 :104）和 `insideBorder`（:117）
        /// 一直亮着，`inner` 也从没人关 ⇒ 拖拽高亮 `doReplace:true` 一点就留下红边。
        /// 对齐第三方「三头六臂」（DspTraits FourArmsTrait.cs:42-53 走 MachineHelper.Panel）与
        /// 原版口袋的做法：这里手动补 `SetMachineryStyle()`（它会把 background alpha 打成 0、
        /// 关掉 insideBorder、补一层 `cellNode` 平底），并把 `inner` 也关掉。
        /// </summary>
        internal static void StyleLikeVanillaSlot(GameSlotInventory slot)
        {
            if (slot == null) return;
            try { slot.SetMachineryStyle(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建槽样式：套机械面板失败 " + e.Message); }
            try
            {
                // inner 层：原版 MachineryPanel 组件会显式关（MachineHelper.WrapInIntake 那条链），
                // 裸建槽没人关 —— 关掉能再少一层可能的红。
                var f = typeof(GameSlotInventory).GetField("inner",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var tr = f != null ? f.GetValue(slot) as TreeNodeRender : null;
                if (tr != null && tr.image != null) tr.image.enabled = false;
            }
            catch { }
        }


        private static string Node(TreeNodeRender tr)
        {
            if (tr == null) return "null";
            try
            {
                var img = tr.image;
                if (img == null) return "无image";
                string sprite = img.sprite != null ? img.sprite.name : "无sprite";
                var c = img.color;
                return "存在=" + (tr.gameObject != null && tr.gameObject.activeSelf ? "1" : "0")
                       + " 开=" + (img.enabled ? "1" : "0")
                       + " 图=" + sprite
                       + " 色=(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")";
            }
            catch (System.Exception e) { return "读失败:" + e.GetType().Name; }
        }

        /// <summary>
        /// 诊断：把每个登记槽的渲染节点全部打出来（2026-11-28 加了 inner / handler / stolenUI 三层，
        /// 以前只 dump 六层，红框盲区就在这三层）。格式：存在=/开=/图=/色=。
        /// </summary>
        internal static void DumpAll(string tag)
        {
            if (!DiagSwitch.Enabled) return;   // 诊断模式关着时整段 dump 都不做（省性能）
            if (_dumpCount >= DumpMax) return;
            if (!string.IsNullOrEmpty(tag) && !_dumpTags.Add(tag)) return;
            _dumpCount++;
            try
            {
                DiagSwitch.Log("自建槽位诊断[" + tag + "]：登记 " + _registry.Count + " 个自建槽；"
                          + "RenderHandler.current=" + (RenderHandler.current == null ? "**null**（取不到图集，上色会静默失败）" : "有"));
                for (int i = 0; i < _registry.Count; i++)
                {
                    var slot = _registry[i];
                    if (slot == null) continue;
                    string bg = Node(BackgroundField != null ? BackgroundField.GetValue(slot) as TreeNodeRender : null);
                    string ib = Node(InsideBorderField != null ? InsideBorderField.GetValue(slot) as TreeNodeRender : null);
                    string inner = Node(InnerField != null ? InnerField.GetValue(slot) as TreeNodeRender : null);
                    string st = Node(StolenInnerField != null ? StolenInnerField.GetValue(slot) as TreeNodeRender : null);
                    string stui = Node(StolenUIField != null ? StolenUIField.GetValue(slot) as TreeNodeRender : null);
                    string bi = Node(BackgroundImageField != null ? BackgroundImageField.GetValue(slot) as TreeNodeRender : null);
                    string hl = Node(HighlightField != null ? HighlightField.GetValue(slot) as TreeNodeRender : null);
                    string cn = Node(CellNodeField != null ? CellNodeField.GetValue(slot) as TreeNodeRender : null);
                    string hd = "null";
                    try { hd = Node(slot.handler as TreeNodeRender); } catch { }
                    DiagSwitch.Log("自建槽位诊断[" + tag + "] #" + i + " transparency=" + slot.transparency
                              + "\n    handler        ：" + hd
                              + "\n    background     ：" + bg
                              + "\n    inner          ：" + inner
                              + "\n    insideBorder   ：" + ib
                              + "\n    stolenInner    ：" + st
                              + "\n    stolenUI       ：" + stui
                              + "\n    backgroundImage：" + bi
                              + "\n    highlight      ：" + hl
                              + "\n    cellNode       ：" + cn);
                    TreeDump(tag, i, slot);
                }
            }
            catch (System.Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建槽位诊断失败 " + e.Message); }
        }

        /// <summary>
        /// 2026-11-28 新增：整棵子树兜底 dump。遍历登记槽 `handler.transform` 下每个 **enabled 的 Image**，
        /// 打 `gameObject.name + sprite.name + color` —— 不管红藏在哪一层、哪张图、还是我们不知道的子节点，
        /// 一网打尽。与 DumpAll 同触发（面板打开后那一帧），同 tag 限制 3 次（_treeDumpTags）。
        /// </summary>
        private static readonly HashSet<string> _treeDumpTags = new HashSet<string>();

        private static void TreeDump(string tag, int slotIndex, GameSlotInventory slot)
        {
            try
            {
                if (string.IsNullOrEmpty(tag)) return;
                if (!_treeDumpTags.Add(tag)) return;                 // 同 tag 只打一次
                if (_treeDumpTags.Count > 3) return;                 // 总量封顶 3
                var handler = slot != null ? slot.handler : null;
                if (handler == null || handler.gameObject == null) return;

                var sb = new System.Text.StringBuilder();
                sb.Append(Plugin.LogTag).Append(" 自建槽位树dump[").Append(tag).Append("] #").Append(slotIndex)
                  .Append("（handler=").Append(handler.gameObject.name).Append("）enabled 的 Image：");
                int found = 0;
                foreach (var img in handler.GetComponentsInChildren<UnityEngine.UI.Image>(true))
                {
                    if (img == null || !img.enabled) continue;
                    var go = img.gameObject;
                    var c = img.color;
                    sb.Append("\n    ").Append(go != null ? go.name : "?")
                      .Append(" | 图=").Append(img.sprite != null ? img.sprite.name : "无sprite")
                      .Append(" | 色=(").Append(c.r.ToString("F2")).Append(',').Append(c.g.ToString("F2"))
                      .Append(',').Append(c.b.ToString("F2")).Append(',').Append(c.a.ToString("F2")).Append(')')
                      .Append(" | active=").Append(go != null && go.activeSelf ? "1" : "0");
                    found++;
                }
                if (found == 0) sb.Append("（没有 enabled 的 Image）");
                DiagSwitch.Log(sb.ToString().Substring(Plugin.LogTag.Length));   // sb 自带 LogTag，去掉避免双份
            }
            catch (System.Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建槽位树dump失败 " + e.Message); }
        }

        /// <summary>登记一个自建槽（幂等）。</summary>
        internal static void Register(GameSlotInventory slot)
        {
            if (slot == null) return;
            try
            {
                for (int i = 0; i < _registry.Count; i++)
                {
                    if (ReferenceEquals(_registry[i], slot)) return;
                }
                _registry.Add(slot);
            }
            catch { }
        }

        /// <summary>关掉某个槽的高亮层（并顺手登记，以后由 HighlightManager 补刀）。</summary>
        internal static void Clear(GameSlotInventory slot)
        {
            if (slot == null) return;
            Register(slot);
            try { if (slot.handler != null && slot.handler.gameObject != null) slot.ClearHighlight(); } catch { }
            try
            {
                if (HighlightField == null) return;
                var tr = HighlightField.GetValue(slot) as TreeNodeRender;
                if (tr == null || tr.image == null) return;
                if (!tr.image.enabled) return;
                tr.image.enabled = false;
                if (!_logged)
                {
                    _logged = true;
                    DiagSwitch.Log("自建槽位：红框高亮已强制关闭（ClearHighlight 关不掉的那种）");
                }
            }
            catch { }
        }

        /// <summary>把所有登记过的槽的高亮层关掉（不依赖 `RenderHandler.current`）。</summary>
        internal static void ClearRegistered()
        {
            if (_registry.Count == 0) return;
            int on = 0;
            for (int i = _registry.Count - 1; i >= 0; i--)
            {
                var slot = _registry[i];
                if (slot == null || slot.handler == null || slot.handler.gameObject == null)
                {
                    _registry.RemoveAt(i);       // 已销毁的槽摘掉，别一直留着
                    continue;
                }
                try
                {
                    if (HighlightField == null) continue;
                    var tr = HighlightField.GetValue(slot) as TreeNodeRender;
                    if (tr == null || tr.image == null) continue;
                    if (!tr.image.enabled) continue;
                    tr.image.enabled = false;
                    on++;
                }
                catch { }
            }
            if (on > 0 && !_loggedSweep)
            {
                _loggedSweep = true;
                DiagSwitch.Log("自建槽位：高亮记账补刀生效，关掉 " + on + " 个残留红框");
            }
        }

        /// <summary>
        /// 关键一刀：`HighlightManager.Clear()` 收尾时把我们自建槽的高亮一起关掉。
        /// 「被 doReplace:true 点亮、返回的 List 被丢掉」留下的红框，会在下一次鼠标移动 /
        /// 拖拽结束时被这条清掉（原版槽靠记账，我们的槽靠它）。
        /// </summary>
        [HarmonyPatch(typeof(HighlightManager), nameof(HighlightManager.Clear))]
        internal static class HighlightManagerClearPatch
        {
            private static void Postfix()
            {
                // 先证明这条补丁真的挂上了（否则「没有日志」会被误读成「没问题」）
                if (!_loggedHook)
                {
                    _loggedHook = true;
                    DiagSwitch.Log("自建槽位：HighlightManager.Clear 补刀已接管（登记槽 "
                              + _registry.Count + " 个）");
                }
                ClearRegistered();
            }
        }

        /// <summary>
        /// 第二道兜底：**松开鼠标**那一帧扫一次。
        ///
        /// 为什么还要这一道：`HighlightManager.Clear()` 只在游戏自己认为"该清"的时候才被调；
        /// 而拖拽里那几处 `HighlightSlot(…, doReplace: true)` 是**把返回的 List 丢掉**的，
        /// 一旦那一帧之后再没有 Clear（例如鼠标直接移出窗口、立刻松手），红框就留在那儿了。
        /// 这里改成「没按住鼠标时」每帧扫一次：拖拽过程中不动（绿框照常亮），
        /// 一松手最多一帧就清干净。
        /// </summary>
        internal static void TickWhenNotDragging()
        {
            if (_registry.Count == 0) return;
            try { if (Input.GetMouseButton(0)) return; } catch { }
            ClearRegistered();
        }

        /// <summary>松开鼠标就扫一次（`StoreUIManager.Update` 每帧都会走）。</summary>
        [HarmonyPatch(typeof(StoreUIManager), "Update")]
        internal static class ReleaseSweepPatch
        {
            private static void Postfix()
            {
                TickWhenNotDragging();
                DumpOnceAfterOpen();
                RedScanTick();     // 红框持续扫描（纯诊断）
            }
        }

        /// <summary>
        /// 诊断（2026-11-28 红框复发）：面板打开后再 dump 一次六层。
        /// 玩家报的是「一进面板就红」，如果红是 Show / layout 期间写上的，登记那一刻的 dump 看不到；
        /// 这一条补上时间点——`StoreUIManager.Update` 每帧都走（`ReleaseSweepPatch` 已挂在这里），
        /// 登记后第一帧就 dump。只在有登记槽时打、每个 tag 一次、总数封顶（见 DumpAll）。
        /// ⚠ 这里**只观察不动作**：不再加任何高亮补刀（旧补刀已证明猜错层）。
        /// </summary>
        private static void DumpOnceAfterOpen()
        {
            if (_registry.Count == 0) return;
            DumpAll("面板打开后");
        }

        // ---------------------------------------------------------------- 红框持续扫描（纯诊断，2026-11-28）

        private static float _nextRedScan;
        private static bool _redSnapshotDone;
        private static int _redHitCount;

        /// <summary>
        /// 红框持续扫描（纯诊断，不改任何行为）：面板可见时每秒扫一次 ——
        ///   ① 从每个登记槽向上打父链到窗口根，逐级打印 name/active/每个 Image(sprite,color,enabled)；
        ///   ② 全树筛「偏红」的 Image（r &gt; g+0.1 &amp;&amp; r &gt; b+0.1 &amp;&amp; a &gt; 0.1），打印节点路径+sprite+颜色+enabled；
        ///   ③ 只在**首次**发现红色时打完整快照，之后只计数。
        /// 目的：直接抓到「包住两格的那一整圈」到底是谁画的（玩家 0.9.787 日志里我们六层全白、树 dump 只有 tan/inside）。
        /// </summary>
        private static void RedScanTick()
        {
            try
            {
                if (!DiagSwitch.Enabled) return;   // 诊断模式关着时整段红框扫描不跑（省性能）
                if (_registry.Count == 0) return;
                if (Time.unscaledTime < _nextRedScan) return;
                _nextRedScan = Time.unscaledTime + 1f;   // 每秒一次

                // 面板可见才扫（省性能，也更贴近玩家看到红框的时刻）
                bool anyVisible = false;
                foreach (var s in _registry)
                {
                    try
                    {
                        if (s != null && s.handler != null && s.handler.gameObject != null && s.handler.gameObject.activeInHierarchy)
                        {
                            anyVisible = true;
                            break;
                        }
                    }
                    catch { }
                }
                if (!anyVisible) return;

                var reds = new List<string>();
                for (int i = 0; i < _registry.Count; i++)
                {
                    var slot = _registry[i];
                    if (slot == null || slot.handler == null) continue;
                    CollectRedAndParents(slot.handler.gameObject, reds);
                }

                if (reds.Count == 0) return;
                _redHitCount += reds.Count;

                if (!_redSnapshotDone)
                {
                    _redSnapshotDone = true;
                    var sb = new System.Text.StringBuilder();
                    sb.Append(Plugin.LogTag).Append(" 红框快照（首次发现偏红 Image，共 ").Append(reds.Count).Append(" 个）：");
                    foreach (var r in reds) sb.Append("\n    ").Append(r);
                    // 同时把父链打出来，看「包住两格的整圈」在哪一级
                    foreach (var s in _registry)
                    {
                        if (s == null || s.handler == null) continue;
                        sb.Append("\n  父链 ").Append(s.handler.gameObject.name).Append(":");
                        AppendParentChain(s.handler.gameObject, sb);
                    }
                    DiagSwitch.Log(sb.ToString().Substring(Plugin.LogTag.Length));   // sb 自带 LogTag，去掉避免双份
                }
                else
                {
                    DiagSwitch.Log("红框扫描：本次又发现 " + reds.Count + " 个偏红 Image（累计 " + _redHitCount + "），已打过首次快照不再展开");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 红框扫描失败 " + e.Message); }
        }

        /// <summary>从节点向上到根，把每级的 name/active/每个 enabled Image 的 (sprite,color,enabled) 拼进 sb。</summary>
        private static void AppendParentChain(GameObject go, System.Text.StringBuilder sb)
        {
            var t = go != null ? go.transform : null;
            int depth = 0;
            while (t != null && depth < 40)
            {
                var imgs = t.GetComponents<UnityEngine.UI.Image>();
                var parts = new List<string>();
                foreach (var im in imgs)
                {
                    if (im == null || !im.enabled) continue;
                    var c = im.color;
                    parts.Add((im.sprite != null ? im.sprite.name : "无sprite")
                              + "(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")");
                }
                sb.Append("\n      ").Append(new string(' ', depth * 2))
                  .Append(t.name).Append(" active=").Append(t.gameObject.activeSelf ? "1" : "0")
                  .Append(parts.Count > 0 ? "  img=[" + string.Join(" | ", parts.ToArray()) + "]" : "");
                t = t.parent;
                depth++;
            }
        }

        /// <summary>
        /// 收集偏红 Image：槽子子树（递归）+ 父链逐级（红可能在槽外父级容器 —— owner 2026-11-29
        /// 本机实测九层+TreeDump 全白、红在父级，若只扫子树 reds 永远为空、首次快照永不触发）。
        /// 纯观察，不改任何行为。多个槽共享同一父面板时同一父级红 Image 会重复计入，
        /// 这里用路径字符串去重（快照更可读）。
        /// </summary>
        private static void CollectRedAndParents(GameObject root, List<string> into)
        {
            if (root == null) return;
            var seen = new HashSet<string>();
            // ① 槽子子树（原有逻辑）
            foreach (var im in root.GetComponentsInChildren<UnityEngine.UI.Image>(true))
            {
                if (im == null) continue;
                var c = im.color;
                if (c.r > c.g + 0.1f && c.r > c.b + 0.1f && c.a > 0.1f)
                {
                    string path = PathOf(im.transform);
                    if (!seen.Add(path)) continue;
                    into.Add(path + " sprite=" + (im.sprite != null ? im.sprite.name : "无sprite")
                             + " color=(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")"
                             + " enabled=" + (im.enabled ? "1" : "0") + " active=" + (im.gameObject.activeSelf ? "1" : "0"));
                }
            }
            // ② 父链逐级（红在槽外时兜底；逐级 GetComponents 不递归，避免和①重复扫子树）
            var t = root.transform;
            int depth = 0;
            while (t != null && depth < 40)
            {
                foreach (var im in t.GetComponents<UnityEngine.UI.Image>())
                {
                    if (im == null) continue;
                    var c = im.color;
                    if (c.r > c.g + 0.1f && c.r > c.b + 0.1f && c.a > 0.1f)
                    {
                        string path = "[父链] " + PathOf(im.transform);
                        if (!seen.Add(path)) continue;
                        into.Add(path + " sprite=" + (im.sprite != null ? im.sprite.name : "无sprite")
                                 + " color=(" + c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + "," + c.a.ToString("F2") + ")"
                                 + " enabled=" + (im.enabled ? "1" : "0") + " active=" + (im.gameObject.activeSelf ? "1" : "0"));
                    }
                }
                t = t.parent;
                depth++;
            }
        }

        private static string PathOf(Transform t)
        {
            var sb = new System.Text.StringBuilder();
            int depth = 0;
            while (t != null && depth < 40)
            {
                if (sb.Length > 0) sb.Insert(0, "/");
                sb.Insert(0, t.name);
                t = t.parent;
                depth++;
            }
            return sb.ToString();
        }

        /// <summary>启动自检：确认这两条补丁的目标方法都找得到（找不到会静默不生效）。</summary>
        internal static void SelfCheck()
        {
            try
            {
                var clear = AccessTools.Method(typeof(HighlightManager), nameof(HighlightManager.Clear));
                var update = AccessTools.Method(typeof(StoreUIManager), "Update");
                DiagSwitch.Log("自建槽位自检：HighlightManager.Clear="
                          + (clear != null ? "找到" : "**没找到**")
                          + "，StoreUIManager.Update="
                          + (update != null ? "找到" : "**没找到**")
                          + "，highlight 字段=" + (HighlightField != null ? "找到" : "**没找到**"));
            }
            catch (System.Exception e) { Debug.LogWarning(Plugin.LogTag + " 自建槽位自检失败 " + e.Message); }
        }
    }
}
