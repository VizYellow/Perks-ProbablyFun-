using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 开局预设：多槽 + 命名 + 导出（owner 2026-11-16）。
    ///
    /// 2026-11-16 第二版（owner：「存读预设应该打开一个游戏内窗口，里面一页 5 个槽位，一共 10 页」）：
    ///   · 选特质界面右上只留**一个**按钮「存读预设」，点了弹出 <see cref="PresetWindow"/> 那扇窗口；
    ///   · 50 个槽（每页 5 个 × 10 页），每个槽可存 / 取 / 命名；
    ///   · 数据存**全局**键值（`Persist` 门面 → 游戏自己的 `ModConfig`）：内容 `dsp_preset_N`、
    ///     名字 `dsp_preset_name_N`（老版只有一个 `dsp_preset_1`，天然落在 1 号槽）。
    ///     ⚠ 0.9.855 起不再用 `SaveFiles.IndexSave/IndexLoad`（扫描器判 files → 整包被拒，见 Persist.cs 头注释）；
    ///   · 导出：所有非空槽连名字写成 txt，走游戏给 mod 的合规通道
    ///     `ModHelper.WriteModDataFileText`（⚠ 绝不能用 System.IO：会被 ModScanner 判成 files 能力 → 拒绝加载），
    ///     同时把当前槽写进剪贴板便于分享。
    /// </summary>
    internal static class PerkPresets
    {
        /// <summary>一页几个槽（owner 定稿：5）。</summary>
        internal const int SlotsPerPage = 5;

        /// <summary>一共几页（owner 定稿：10）→ 50 个槽。</summary>
        internal const int PageCount = 10;

        internal const int SlotCount = SlotsPerPage * PageCount;

        /// <summary>第 N 号槽（1-based）在全局索引里的键。</summary>
        internal static string PresetKey(int slot) { return "dsp_preset_" + slot; }

        /// <summary>第 N 号槽的名字。</summary>
        internal static string NameKey(int slot) { return "dsp_preset_name_" + slot; }

        /// <summary>内置示例预设是否已经播种过（只播一次，绝不覆盖玩家自己存的）。</summary>
        // v2（2026-11-16）：之前测试时点「存储」把内置示例覆盖成空槽了 → 升一版，只把**空槽**重新补上示例内容。
        private const string SeededKey = "dsp_preset_seeded_v2";

        /// <summary>
        /// 老档单向迁移的幂等键（`Persist` 门面里，全局一份）。
        /// 记的是「本机已经做过一次 SaveFiles → ModConfig 的搬迁」，不是「每档一次」——
        /// 这些预设本来就是**跨存档全局**的，搬一次就够。
        /// </summary>
        private const string MigratedKey = "dsp_preset_migrated_from_index_v1";

        /// <summary>导出目录（相对 ModData\<modId>\）。</summary>
        private const string ExportDir = "dsp_presets";

        /// <summary>上一次操作的槽（给「导出时优先导这个槽」和窗口打开时定位页面用）。</summary>
        private const string LastSlotKey = "dsp_preset_last";

        // ---------------------------------------------------------------- 界面：一个入口按钮

        /// <summary>选特质窗口建好后再挂按钮（Open 是 static，Postfix 每次窗口重开都补）。</summary>
        [HarmonyPatch(typeof(NewGamePerksUI), nameof(NewGamePerksUI.Open))]
        internal static class OpenPatch
        {
            private static void Postfix()
            {
                try { AddButtons(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：挂按钮失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 挂「存读预设」按钮（幂等：先清后建，重复调用也只有一个按钮）。
        ///
        /// ⚠ 2026-12-07 审计：本类与 PerkTabs 都挂 NewGamePerksUI.Open 的 Postfix、先后不受控，
        /// 所以改成**双入口收敛**——本类的 Postfix 调它；PerkTabs 在 BuildTabBar（RightSlot 必然就绪）
        /// 之后也调它。RightSlot 未就绪时这里直接跳过（不回退 panel，坐标语义不同会错位），
        /// 两个方向最终都恰好挂一个按钮、且必然挂在 RightSlot 上。
        /// </summary>
        internal static void AddButtons()
        {
            var frame = ModReflectSafe.GetStaticAs<NewGamePerksFrame>(typeof(NewGamePerksUI), "frame", "开局预设");
            if (frame == null) return;
            var btnTemplate = frame.continueButton != null ? frame.continueButton : frame.backButton;
            if (btnTemplate == null) return;
            var labelTemplate = frame.continueLabel;
            var parent = frame.panel != null ? (Transform)frame.panel : frame.transform;

            // 幂等：先清掉上次挂的按钮（Open 会 Postfix 多次，否则窗口重开一次叠一个）。
            // ⚠ 2026-12-07：按钮现在挂在 PerkTabs.RightSlot（panel 的**孙子**）上，
            //   `parent.GetChild(i)` 只查直接子节点会漏掉 ⇒ 两个容器都查一遍。
            try
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    var holder = pass == 0 ? parent : (PerkTabs.RightSlot != null ? (Transform)PerkTabs.RightSlot : null);
                    if (holder == null) continue;
                    for (int i = holder.childCount - 1; i >= 0; i--)
                    {
                        var c = holder.GetChild(i);
                        if (c != null && c.name.StartsWith("dsp_preset_btn_")) UnityEngine.Object.Destroy(c.gameObject);
                    }
                }
            }
            catch { }

            float panelW = 0f;
            try { if (frame.panel != null) panelW = frame.panel.rect.width; } catch { }

            const float btnW = PerkFilters.PresetButtonWidth, btnH = PerkFilters.PresetButtonHeight;

            // 最终位置（owner 2026-12-07「存读预设按键位置调整：放到特质分类的那一行的最右边」）：
            //   · 父容器 = PerkTabs.RightSlot（右锚点容器：右边缘 = 内容框右边缘、顶边 = 原标题行顶边，
            //     与分类标签/来源/类型/搜索同一套坐标系）。RightSlot **跨 Open 持久存在**
            //     （EnsureRightSlot 只在父变化时销毁重建）。
            //   · 纵向：与分类标签**同行** —— 标签行高 30（PerkTabs.TabRowHeight），按钮高 26
            //     ⇒ 顶边 y = -2 居中（标签行 y 0..-30，按钮 y -2..-28）。
            //   · 横向：右锚点（pivot=(1,1)），右边缘 = 容器右边缘 - RightMargin(10)，与搜索框同边距
            //     ⇒ anchoredPosition.x = -(10 + 78) = -88。
            //     分类标签只占左侧 ~682px，右端整段空闲；下一行的筛选链（来源/类型/点数/搜索）
            //     在 y -34 以下，与本按钮不同行，不碰撞。
            //
            // ⚠ 2026-12-07 审计修复（挂载时序）：本类与 PerkTabs 都挂 NewGamePerksUI.Open 的 Postfix，
            //   先后由 PatchAll 的类型枚举顺序决定、不受我们控制。若本类先跑，此刻 RightSlot 可能
            //   还是 Unity-null（上个窗口关闭时随面板销毁）——**旧代码这时回退挂到 panel 上**，
            //   坐标语义变成「panel 顶边」而非「标题行顶边」⇒ 按钮纵向错位且每次打开都错。
            //   现在改成：RightSlot 未就绪就**不挂**（不再回退），由 PerkTabs 的 Open Postfix 在
            //   BuildTabBar（RightSlot 必然就绪）之后回调 AddButtons() 补挂。两个方向都收敛：
            //     · PerkTabs 先跑：建好 RightSlot → 回调补挂 → 本类 Postfix 再跑一次 = 清理重建（幂等）；
            //     · 本类先跑：RightSlot 未就绪 → 跳过 → PerkTabs 后跑时回调补挂。
            if (PerkTabs.RightSlot == null)
            {
                return;
            }
            Transform host = (Transform)PerkTabs.RightSlot;
            Vector2 pos = new Vector2(-(PerkFilters.RightMargin + btnW), -2f);

            // ⚠⚠ 2026-12-08「预设恢复出厂」事故的修复顺序，别调换：
            //   ① MigrateLegacy：接上老版的播种标记 / 手工放的旧索引（绝不清除、绝不写空）；
            //   ② RestoreFromBackup：新通道整个空了但 ModData 里有备份 ⇒ 原样搬回来（只填空槽）；
            //   ③ EnsureDefaults：才允许「真的一个都没有」时播出厂示例，且带三重闸（见该方法）。
            try { MigrateLegacy(); } catch { }
            try { if (RestoreFromBackup() > 0) { /* 已在方法里打日志 */ } } catch { }
            EnsureDefaults();   // 第一次用：槽 1~3 塞三套示例组合（只塞空槽）

            AddButton(host, btnTemplate, labelTemplate, PresetLabel("dsp_preset_open", "存读预设"), pos, btnW, btnH, PresetWindow.Open);
            try
            {
                DiagSwitch.Log(Plugin.LogTag + " 界面几何：panel=" + RectInfo(frame.panel)
                          + " 可用格=" + RectInfo(frame.availableSlots)
                          + " 已选格=" + RectInfo(frame.selectedSlots)
                          + " 继续键=" + (frame.continueButton != null ? RectInfo(frame.continueButton.transform as RectTransform) : "null"));
            }
            catch { }
        }

        /// <summary>诊断用：把一个 RectTransform 的屏幕矩形打成「左上(w,h)」这种简短形式。</summary>
        private static string RectInfo(RectTransform rt)
        {
            if (rt == null) return "null";
            var c = new Vector3[4];
            rt.GetWorldCorners(c);
            return string.Format("({0:F0},{1:F0})-({2:F0},{3:F0})", c[1].x, c[1].y, c[2].x, c[2].y);
        }

        /// <summary>取本地化文案；查不到就退回写死的短词。</summary>
        internal static string PresetLabel(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
        }

        /// <summary>
        /// 克隆模板建一个按钮。
        /// <paramref name="leftAnchor"/> = false（默认）：右锚点 anchorMin=anchorMax=(1,1)、pivot=(1,1)，
        ///   anchoredPos.x 为负、从父容器右边缘往左排（预设浮层里的按钮沿用这套）。
        /// = true：左锚点 anchorMin=anchorMax=(0,1)、pivot=(0,1)，anchoredPos.x 为正、从父容器左边缘往右排
        ///   （选特质界面本行最左的「存读预设」用这一种）。
        /// </summary>
        private static void AddButton(Transform parent, Button template, TextMeshProUGUI labelTemplate,
                                      string label, Vector2 anchoredPos, float width, float height, Action onClick,
                                      bool leftAnchor = false)
        {
            var go = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
            go.name = "dsp_preset_btn_" + label;
            go.SetActive(true);

            // 清掉底板自带的文字（否则会出现「取预设继续」这种叠字）
            try
            {
                foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    t.text = "";
                    UnityEngine.Object.Destroy(t.gameObject);
                }
            }
            catch { }

            var rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                float ax = leftAnchor ? 0f : 1f;
                rt.anchorMin = new Vector2(ax, 1f);
                rt.anchorMax = new Vector2(ax, 1f);
                rt.pivot = new Vector2(ax, 1f);
                rt.anchoredPosition = anchoredPos;
                rt.sizeDelta = new Vector2(width, height);
                try
                {
                    var le = go.GetComponent<LayoutElement>();
                    if (le != null) le.ignoreLayout = true;
                    var cf = go.GetComponent<ContentSizeFitter>();
                    if (cf != null) cf.enabled = false;
                }
                catch { }
            }

            // ⚠ 模板的子元素带自己的固定尺寸，不会跟着根节点缩 → 一律拉满根节点
            try
            {
                foreach (var crt in go.GetComponentsInChildren<RectTransform>(true))
                {
                    if (crt == null || crt == rt) continue;
                    crt.anchorMin = Vector2.zero;
                    crt.anchorMax = Vector2.one;
                    crt.offsetMin = Vector2.zero;
                    crt.offsetMax = Vector2.zero;
                    crt.localScale = Vector3.one;
                }
            }
            catch { }

            // 自己的文字：克隆「继续」的文本对象（new GameObject 的写法拿不到 TMP 材质 → 不显示）
            TextMeshProUGUI txt = null;
            if (labelTemplate != null)
            {
                try
                {
                    var tgo = UnityEngine.Object.Instantiate(labelTemplate.gameObject, go.transform, false);
                    txt = tgo.GetComponent<TextMeshProUGUI>();
                }
                catch { }
            }
            if (txt == null)
            {
                var tgo = new GameObject("label");
                tgo.transform.SetParent(go.transform, false);
                txt = tgo.AddComponent<TextMeshProUGUI>();
                try
                {
                    if (labelTemplate != null)
                    {
                        txt.font = labelTemplate.font;
                        txt.fontSharedMaterial = labelTemplate.fontSharedMaterial;
                    }
                }
                catch { }
            }
            txt.text = label;
            txt.fontSize = 22f;
            txt.enableAutoSizing = true;
            txt.fontSizeMin = 8f;
            txt.fontSizeMax = 22f;
            txt.alignment = TextAlignmentOptions.Center;
            var trt = txt.GetComponent<RectTransform>();
            if (trt != null)
            {
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;
                trt.localScale = Vector3.one;
            }

            var btn = go.GetComponent<Button>();
            if (btn != null)
            {
                // ⚠ 克隆的是原版「继续」键，它在没选好特质时 interactable = false，会连累我们点不动
                btn.interactable = true;
                if (btn.targetGraphic != null) btn.targetGraphic.raycastTarget = true;
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(delegate
                {
                    try { onClick(); }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：" + label + " 失败 " + e.Message); }
                });
            }
            try { go.transform.SetAsLastSibling(); } catch { }
        }

        // ---------------------------------------------------------------- 槽位数据

        /// <summary>槽的显示名（owner 2026-11-16：「不需要槽这个字」「未命名的槽位叫未命名」）。</summary>
        internal static string NameOf(int slot)
        {
            string n = null;
            try { n = Persist.LoadString(NameKey(slot), null); } catch { }
            if (!string.IsNullOrEmpty(n)) return n;
            return PresetLabel("dsp_preset_unnamed", "未命名");
        }

        /// <summary>槽号（罗马数字 / 阿拉伯数字，见 PresetSettings）。</summary>
        internal static string NumberOf(int slot) { return PresetSettings.SlotNumber(slot); }

        private static void SetName(int slot, string name)
        {
            try { Persist.SaveString(NameKey(slot), string.IsNullOrEmpty(name) ? "" : name.Trim()); } catch { }
        }

        internal static string IdsOf(int slot)
        {
            try { return Persist.LoadString(PresetKey(slot), null); } catch { return null; }
        }

        internal static int CountOf(int slot)
        {
            string raw = IdsOf(slot);
            if (string.IsNullOrEmpty(raw)) return 0;
            int n = 0;
            foreach (var s in raw.Split(',')) if (!string.IsNullOrEmpty(s)) n++;
            return n;
        }

        /// <summary>槽在窗口里那一行的「名字」列（owner：不要「·」分隔号）。</summary>
        internal static string RowNameText(int slot) { return NameOf(slot); }

        /// <summary>槽在窗口里那一行的「数量」列。</summary>
        internal static string RowCountText(int slot) { return CountOf(slot).ToString(); }

        /// <summary>第一个有内容的槽（预览默认选中它；都是空就退回上次操作的槽）。</summary>
        internal static int FirstNonEmptySlot()
        {
            try
            {
                int last = LastSlot();
                if (CountOf(last) > 0) return last;
                for (int i = 1; i <= SlotCount; i++) if (CountOf(i) > 0) return i;
            }
            catch { }
            return LastSlot();
        }
        internal static int LastSlot()
        {
            int v = 1;
            try { v = Persist.LoadInt(LastSlotKey, 1); } catch { }
            if (v < 1 || v > SlotCount) v = 1;
            return v;
        }

        private static void TouchSlot(int slot)
        {
            try { Persist.SaveInt(LastSlotKey, slot); } catch { }
        }

        // ---------------------------------------------------------------- 内置示例

        private static readonly string[][] DefaultPresetIds =
        {
            // 1) 稳健经营：市场委托 + 掮客 + 固定经销商 + 王尔德人情（现金流/交易侧）
            new[] { "dsp_ecommerce", "dsp_better_broker", "dsp_stable_partnership", "dsp_wild_favor" },
            // 2) 黑市走私：走私垃圾桶 + 清标签免疫盘查 + 禁酒令 + 烟草税（脏货一条龙）
            new[] { "dsp_no_trash", "dsp_no_questions", "dsp_prohibition", "dsp_tobacco_tax" },
            // 3) 夜间拾荒：百万大军狂潮 + 拾荒无人机 + 贼不走空
            new[] { "dsp_theyre_millions", "dsp_scav_drone", "dsp_never_empty_handed" },
        };

        /// <summary>内置示例的名字（owner：槽 1 叫「感谢游玩」；其余可改名）。</summary>
        private static string[] DefaultPresetNames
        {
            get
            {
                return new[]
                {
                    PresetLabel("dsp_preset_thanks", "感谢游玩"),
                    PresetLabel("dsp_preset_default2", "黑市走私"),
                    PresetLabel("dsp_preset_default3", "夜间拾荒"),
                };
            }
        }

        /// <summary>
        /// 第一次用：槽 1~3 塞三套示例组合（只塞空槽）。
        ///
        /// ⚠⚠ 2026-12-08 玩家「存储的预设突然间恢复出场设置了」——**根因就在这个方法**。
        ///   它在每次打开选特质界面时都会被 <see cref="AddButtons"/> 调一次，而它写入的正是
        ///   「槽 1~3 = 出厂示例 + 播种标记」。触发链（任何一条都能让玩家预设**凭空变回出厂**）：
        ///     ① `Persist` 读不到值（配置对象那一局没拿到 ⇒ 见 Persist.cs 的 ①）
        ///        ⇒ `IdsOf(1..3)` 全是空 ⇒ 三个槽全被判定「玩家没东西」⇒ 写回出厂示例；
        ///     ② 盘上真有值、但 `LoadInt(SeededKey,0)` 因为任何原因不是 1
        ///        ⇒ 播种标记被当成「没播过」⇒ 同样写回出厂示例；
        ///     ③ 玩家其实只清掉了其中某一个槽 ⇒ 下次开界面它又被示范内容填回来（看起来像「没删掉」）。
        ///   所以现在三道闸：**存储不通就绝不写** / **盘上只要有任何一个非空槽就绝不写** /
        ///   **磁盘上有原始值可回读时，绝不拿空值当依据**。并且播种标记不再由这里写死，
        ///   而是先做老档迁移（<see cref="MigrateFromIndex"/>）再判断。
        /// </summary>
        private static void EnsureDefaults()
        {
            try
            {
                // 闸 ①：存储通道不通（拿不到 ModConfig）⇒ **一个字节都不写**。
                //   这时候读到的「空」不代表玩家没存过，只代表我们看不见。
                if (!Persist.Available)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：全局存储不可用，跳过内置示例播种（绝不写回出厂值）");
                    return;
                }

                // 闸 ②：已经播种过就什么都不做（正常路径）。
                if (Persist.LoadInt(SeededKey, 0) == 1) return;

                // 闸 ③：播种标记不是 1，但**盘上已经有任何非空槽** ⇒ 说明玩家本来就有预设，
                //   标记丢了/是旧版本键/是别的版本写的。这时候补标记，**绝不**拿示例覆盖玩家数据。
                //   （旧版 `dsp_preset_seeded_v1` 也可能存在，一并认，见 MigrateFromIndex。）
                int nonEmpty = 0;
                for (int i = 1; i <= SlotCount; i++)
                {
                    if (!string.IsNullOrEmpty(IdsOf(i))) nonEmpty++;
                }
                if (nonEmpty > 0)
                {
                    PreserveSeedFlag("盘上已有 " + nonEmpty + " 个非空槽");
                    return;
                }

                int added = 0;
                for (int i = 0; i < DefaultPresetIds.Length && i < SlotCount; i++)
                {
                    int slot = i + 1;
                    string existing = IdsOf(slot);
                    if (!string.IsNullOrEmpty(existing)) continue;   // 玩家自己有东西 → 不动
                    Persist.SaveString(PresetKey(slot), string.Join(",", DefaultPresetIds[i]));
                    SetName(slot, DefaultPresetNames[i]);
                    added++;
                }
                Persist.SaveInt(SeededKey, 1);
                if (added > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：已内置 " + added + " 套示例组合（"
                              + string.Join(" / ", DefaultPresetNames) + "），可覆盖或改名");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：写入内置示例失败 " + e.Message); }
        }

        /// <summary>
        /// 「本来就播种过，只是标记没读到/被旧版本写成了别的键」时补齐标记，
        /// 这样下次打开界面不会又走播种分支。只在**盘上确实有玩家数据**时调用。
        /// </summary>
        private static void PreserveSeedFlag(string why)
        {
            try
            {
                Persist.SaveInt(SeededKey, 1);
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：播种标记缺失但" + why + " → 补标记，保留玩家预设不动");
            }
            catch { }
        }

        // ---------------------------------------------------------------- 备份 / 恢复 / 老档迁移

        /// <summary>
        /// 预设备份文件（在**我们自己的** `ModData\&lt;modId&gt;\` 里，走 `ModHelper.WriteModDataFileText`）。
        /// 它是这条事故链的**最后一道保险**：`ModConfigs\traits_probably_fun.json` 会被游戏设置页的
        /// 「重置」按钮改写（见 Persist.cs ②），但下面这个文件**不在** ModConfig 里，设置页碰不到它。
        /// 于是哪怕真的被清空，下次开界面也能从这里把玩家的槽原样搬回去。
        /// </summary>
        private const string BackupRel = "dsp_presets/preset-backup.txt";

        /// <summary>备份文件头（用来认版本；解析时忽略以 # 开头的行）。</summary>
        private const string BackupHeader = "# Probably Stolen — perk preset backup v1";

        /// <summary>
        /// 手工迁移入口：把旧版（≤0.9.854，数据在 `persistentDataPath\saves_index.es3`）里
        /// `dsp_preset_*` 那几段贴成 JSON 放到这个路径，本方法会把它们搬进新通道。
        ///
        /// ⚠ **为什么只能手工**（重要，别再试自动读）：老数据在任意路径的 ES3 文件里，而
        ///   · `SaveFiles` 整个类上挂着 `[ModRestricted("files", …)]`（反编译 SaveFiles.cs:14），
        ///     调它的任何方法（含 `IndexLoad`）都会被扫描器判成未声明的 `files` 权限 ⇒ **整包被拒**；
        ///   · `ES3.Load/Save` 只要带第二个字符串参数（文件名）就同样判 `files`（ModScanner CheckCall：
        ///     `typeName=="ES3"` 且 `num>=2` ⇒ files）；
        ///   · `System.IO.File/Directory` 更是命中即 files。
        ///   在「`<Capabilities />` 必须保持空」的前提下，**没有任何合法途径**在 mod 帧里读那个文件。
        ///   所以：能自动做的只有「读写我们自己 ModData 目录里的明文」，其余交给人工。
        /// </summary>
        private const string LegacyImportRel = "dsp_presets/legacy-index.json";

        /// <summary>旧版（早期）的播种标记键 —— 迁移时要认它，否则会误判「从没播过」。</summary>
        private const string SeededKeyV1 = "dsp_preset_seeded_v1";

        /// <summary>所有的槽是不是全空（= 看起来像「恢复出厂」）。</summary>
        internal static bool AllSlotsEmpty()
        {
            try
            {
                for (int i = 1; i <= SlotCount; i++) if (!string.IsNullOrEmpty(IdsOf(i))) return false;
            }
            catch { }
            return true;
        }

        /// <summary>
        /// 把当前所有非空槽写成备份文本（内容变更后调用；幂等，且**全空时绝不覆盖**已有备份 ——
        /// 那正是要防的「拿空值盖掉好数据」）。
        /// </summary>
        internal static void BackupNow()
        {
            try
            {
                if (!Persist.Available) return;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine(BackupHeader);
                sb.AppendLine("# updated " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                int filled = 0;
                for (int i = 1; i <= SlotCount; i++)
                {
                    string raw = IdsOf(i);
                    if (string.IsNullOrEmpty(raw)) continue;
                    filled++;
                    sb.AppendLine("[" + i + "] " + NameOf(i) + " | " + raw);
                }
                if (filled == 0)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：当前没有任何非空槽 → 不写备份（避免拿空盖掉旧备份）");
                    return;
                }
                ModHelper.WriteModDataFileText(Plugin.ModId, BackupRel, sb.ToString());
            }
            catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 开局预设：写备份失败 " + e.Message); }
        }

        /// <summary>
        /// **恢复**：新通道里一个槽都没有、但备份文件里有 ⇒ 把备份搬回来。
        /// 只在「全空」时出手，绝不覆盖任何已有数据。返回恢复了几个槽。
        /// 这就是玩家「预设突然恢复出场设置」那次事故的自动兜底：设置页重置把 ModConfig 清了，
        /// 我们下次开界面时从 ModData 里的备份原样恢复。
        /// </summary>
        internal static int RestoreFromBackup()
        {
            try
            {
                if (!Persist.Available) return 0;
                if (!AllSlotsEmpty()) return 0;

                string txt = null;
                try
                {
                    if (ModHelper.ModDataFileExists(Plugin.ModId, BackupRel))
                        txt = ModHelper.ReadModDataFileText(Plugin.ModId, BackupRel);
                }
                catch { }
                if (string.IsNullOrEmpty(txt)) return 0;

                int moved = 0;
                foreach (var line in txt.Split('\n'))
                {
                    var s = line.Trim();
                    if (s.Length == 0 || s[0] == '#') continue;
                    // 形状：[槽号] 名字 | id,id,id
                    if (s[0] != '[') continue;
                    int close = s.IndexOf(']');
                    if (close < 0) continue;
                    int slot;
                    if (!int.TryParse(s.Substring(1, close - 1).Trim(), out slot)) continue;
                    if (slot < 1 || slot > SlotCount) continue;
                    int bar = s.IndexOf('|');
                    if (bar < 0 || bar <= close) continue;
                    string name = s.Substring(close + 1, bar - close - 1).Trim();
                    string ids = s.Substring(bar + 1).Trim();
                    if (string.IsNullOrEmpty(ids)) continue;
                    if (!string.IsNullOrEmpty(IdsOf(slot))) continue;   // 有了就绝不动
                    Persist.SaveString(PresetKey(slot), ids);
                    if (!string.IsNullOrEmpty(name)) Persist.SaveString(NameKey(slot), name.Trim());
                    moved++;
                }
                if (moved > 0)
                {
                    // 从备份恢复 ⇒ 这些是玩家自己的数据，绝不能再拿出厂示例覆盖。
                    Persist.SaveInt(SeededKey, 1);
                    Persist.SaveInt(SeededKeyV1, 1);
                    Persist.SaveInt(MigratedKey, 1);
                    Debug.LogWarning(Plugin.LogTag + " 开局预设：预设曾被清空，已从备份恢复 " + moved + " 个槽");
                }
                return moved;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开局预设：从备份恢复失败（已跳过，不影响使用）" + e.Message);
                return 0;
            }
        }

        /// <summary>
        /// 老档单向迁移（0.9.855 把存储通道从 `SaveFiles.IndexSave` 换成 `Persist`/`ModConfig` 时
        /// **没有**做搬迁，老玩家的数据还留在 `saves_index.es3` 里）。
        ///
        /// 自动部分做不到（见 <see cref="LegacyImportRel"/> 的注释：读那个文件必然触发 files 权限）。
        /// 这里做能做的两件事：
        ///   ① 新通道为空 + 我们 ModData 目录里有手工放的 `legacy-index.json` ⇒ 搬进来；
        ///   ② 老播种标记（`dsp_preset_seeded_v1/v2`）存在 ⇒ 认下它，避免再播一遍出厂示例。
        /// **老数据本身不删、不碰**（回退版本时还在）。
        /// </summary>
        internal static void MigrateLegacy()
        {
            try
            {
                if (!Persist.Available) return;

                // ② 老播种标记：盘上/v1 里有 ⇒ 直接认，别让 EnsureDefaults 再播示例。
                if (Persist.LoadInt(SeededKey, 0) != 1 && Persist.LoadInt(SeededKeyV1, 0) == 1)
                {
                    Persist.SaveInt(SeededKey, 1);
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：接到老版播种标记 dsp_preset_seeded_v1 → 视为已播种");
                }

                if (Persist.LoadInt(MigratedKey, 0) == 1) return;
                if (!AllSlotsEmpty())
                {
                    Persist.SaveInt(MigratedKey, 1);
                    return;
                }

                string payload = null;
                try
                {
                    if (ModHelper.ModDataFileExists(Plugin.ModId, LegacyImportRel))
                        payload = ModHelper.ReadModDataFileText(Plugin.ModId, LegacyImportRel);
                }
                catch { }
                if (string.IsNullOrEmpty(payload))
                {
                    // 没有手工放的文件 ⇒ 什么也不写（不落幂等标记，以后放了还能搬）。
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：新通道为空且没有 " + LegacyImportRel
                                     + "，跳过老档迁移（不写任何值）");
                    return;
                }

                int moved = 0;
                for (int slot = 1; slot <= SlotCount; slot++)
                {
                    if (!string.IsNullOrEmpty(IdsOf(slot))) continue;
                    string ids = FindJsonValue(payload, PresetKey(slot));
                    if (string.IsNullOrEmpty(ids)) continue;
                    Persist.SaveString(PresetKey(slot), ids);
                    string name = FindJsonValue(payload, NameKey(slot));
                    if (!string.IsNullOrEmpty(name)) Persist.SaveString(NameKey(slot), name);
                    moved++;
                }
                if (moved > 0)
                {
                    Persist.SaveInt(MigratedKey, 1);
                    Persist.SaveInt(SeededKey, 1);
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：老索引 → 新通道 单向迁移完成，共 " + moved + " 个槽");
                }
                else
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：" + LegacyImportRel + " 里没有可用的预设数据");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开局预设：老档迁移失败（已跳过，不影响使用）" + e.Message);
            }
        }

        /// <summary>
        /// 在旧索引 JSON 里找某个键的字符串值。老文件形状是
        /// `{"dsp_preset_1":{"__type":"string","value":"dsp_ecommerce,…"}, …}`（ES3 明文 JSON）。
        /// 只认**确切的键名**，找不到返回 null。
        /// </summary>
        private static string FindJsonValue(string json, string key)
        {
            if (json == null || key == null) return null;
            string needle = "\"" + key + "\":";
            int at = json.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return null;

            int valueTag = json.IndexOf("\"value\":", at + needle.Length, StringComparison.Ordinal);
            if (valueTag < 0) return null;
            // 中间不允许插进另一个键（说明这条没有 value 字段）
            int nextKey = json.IndexOf("\"dsp_preset", at + needle.Length, StringComparison.Ordinal);
            if (nextKey >= 0 && nextKey < valueTag) return null;

            int colon = valueTag + "\"value\":".Length;
            int q1 = json.IndexOf('"', colon);
            if (q1 < 0) return null;
            var sb = new System.Text.StringBuilder();
            for (int i = q1 + 1; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '\\' && i + 1 < json.Length)
                {
                    char esc = json[i + 1];
                    if (esc == 'n') { sb.Append('\n'); i++; continue; }
                    if (esc == 't') { sb.Append('\t'); i++; continue; }
                    if (esc == '"') { sb.Append('"'); i++; continue; }
                    if (esc == '\\') { sb.Append('\\'); i++; continue; }
                    i++;
                    continue;
                }
                if (ch == '"') break;
                sb.Append(ch);
            }
            string v = sb.ToString();
            return string.IsNullOrEmpty(v) ? null : v;
        }

        // ---------------------------------------------------------------- 存 / 取 / 命名 / 导出

        private static StartingPerk FindPerk(string id) => PerkDefs.Find(id);

        internal static void SaveSlot(int slot)
        {
            try
            {
                // ⚠ 2026-12-08：存储不通时不假装存上了（否则玩家以为存好了、下次却读不出来）。
                if (!Persist.Available) { Say("存储暂不可用，这次没有保存"); return; }
                var list = NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null;
                if (list == null) { Say("当前没有可选中的特质列表"); return; }
                var ids = new List<string>();
                foreach (var p in list) if (p != null && !string.IsNullOrEmpty(p.id)) ids.Add(p.id);

                // 2026-11-16 保护：当前一个特质都没选时**不要**覆盖原有预设
                //（owner 测试时误点「存储」把槽清空过，别再让玩家踩）
                if (ids.Count == 0)
                {
                    Say("当前没有选中任何特质，未覆盖「" + NameOf(slot) + "」");
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：" + NumberOf(slot)
                              + " 没有覆盖（当前没选特质，已存在 " + CountOf(slot) + " 个）");
                    return;
                }

                Persist.SaveString(PresetKey(slot), string.Join(",", ids));
                TouchSlot(slot);
                BackupNow();   // 每次变动都刷新备份（全空时 BackupNow 自己拒绝写）
                Say("已存到 " + NumberOf(slot) + "「" + NameOf(slot) + "」：" + ids.Count + " 个特质");
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：" + NumberOf(slot) + " 已保存 [" + string.Join(",", ids) + "]");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：存槽失败 " + e.Message); }
        }

        internal static void LoadSlot(int slot)
        {
            try
            {
                string raw = IdsOf(slot);
                if (string.IsNullOrEmpty(raw))
                {
                    Say(NumberOf(slot) + "「" + NameOf(slot) + "」还没有预设");
                    return;
                }

                var defs = new List<StartingPerk>();
                var missing = new List<string>();
                foreach (var id in raw.Split(','))
                {
                    if (string.IsNullOrEmpty(id)) continue;
                    StartingPerk p = null;
                    try { p = FindPerk(id); } catch { }
                    if (p == null) { missing.Add(id); continue; }
                    bool dup = false;
                    foreach (var d in defs) if (d.id == p.id) { dup = true; break; }
                    if (dup) continue;
                    defs.Add(p);
                }

                // ⚠ 2026-11-17（审查 F4/F5）：以前只要有一个 id 认不出来就整槽放弃，
                //   而版本更迭改名/删掉的特质会让老预设永久读不出来（玩家只会看到「点了没反应」）。
                //   现在能装几个装几个；一个都不剩才放弃，并且**不碰**玩家当前的选择。
                if (defs.Count == 0)
                {
                    Say("这个槽里没有能用的特质（缺：" + string.Join("、", missing) + "），没有改动当前选择");
                    return;
                }

                // 点数/槽位不拦（owner 2026-11-13 定调），只拦互斥（会让存档进入矛盾状态）
                for (int i = 0; i < defs.Count; i++)
                {
                    for (int j = i + 1; j < defs.Count; j++)
                    {
                        var a = defs[i]; var b = defs[j];
                        if ((a.incompatiblePerks != null && a.incompatiblePerks.Contains(b.id))
                            || (b.incompatiblePerks != null && b.incompatiblePerks.Contains(a.id)))
                        {
                            Say("预设里有互斥特质：" + a.id + " ↔ " + b.id);
                            return;
                        }
                    }
                }

                // ⚠ 审查 F10：原版第一局禁止选初始特质（NewGamePerksUI.cs:91 `firstRun`，
                //   `OnSlotClicked` :261-263 直接 return）。我们是直接往列表里写，绕过了那道闸，
                //   于是全新档第一局就能带一套特质开局。这里补上同样的判断。
                try
                {
                    object fr = ModReflect.GetStatic(typeof(NewGamePerksUI), "firstRun");
                    if (fr is bool && (bool)fr)
                    {
                        Say("第一局不能选开局特性（原版限制），先打完一局再来");
                        return;
                    }
                }
                catch { }

                NewGameData.Instance.startingPerks.Clear();
                foreach (var p in defs) NewGameData.Instance.startingPerks.Add(p);
                TouchSlot(slot);

                try { ModReflect.CallStatic(typeof(NewGamePerksUI), "Rebuild"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：刷新界面失败 " + e.Message); }

                string tail = "";
                if (missing.Count > 0) tail += "；缺 " + missing.Count + " 个（" + string.Join("、", missing) + "）";
                int pts = 0;
                foreach (var d in defs) { try { pts += d.cost; } catch { } }
                if (pts > 3) tail += "；⚠ 共 " + pts + " 点，超过 3 点，继续键会锁住";
                Say("已载入 " + NumberOf(slot) + "「" + NameOf(slot) + "」：" + defs.Count + " 个特质" + tail);
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：" + NumberOf(slot) + " 已载入 ["
                          + string.Join(",", defs.ConvertAll(p => p.id)) + "]");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：取槽失败 " + e.Message); }
        }

        /// <summary>删掉某个槽（内容 + 名字一起清掉，回到「未命名」空槽）。</summary>
        internal static void DeleteSlot(int slot)
        {
            try
            {
                // ⚠ 2026-12-08：存储不通时**不删**。删除本来就把值写成空串，一旦写入通道其实是断的，
                //   就会出现「界面上删掉了、其实没删」或者更糟的「读不到 ⇒ 以为删空了 ⇒ 顺手把备份也弄坏」。
                if (!Persist.Available)
                {
                    Say("存储暂不可用，这次没有删除（避免误删）");
                    return;
                }
                string old = NameOf(slot);
                int n = CountOf(slot);
                // ⚠ 写空串而不是 null（审查 F9）：ConfigEntry<string> 的 value 落成 null 时
                //   `TryDeserialize` 会把它变成 ""（ConfigEntry_33555319.cs），但空串更明确、也免掉解析歧义。
                Persist.SaveString(PresetKey(slot), "");
                Persist.SaveString(NameKey(slot), "");
                BackupNow();   // 删完之后备份要跟着变（只剩其它槽）
                Say(PresetLabel("dsp_preset_deleted", "已删除") + "：" + old);
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：已删除 " + NumberOf(slot) + "「" + old + "」（原有 " + n + " 个特质）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：删除失败 " + e.Message); }
        }
        /// <summary>直接把某个槽改成这个名字（窗口里自绘输入框用）。</summary>
        internal static void RenameSlotTo(int slot, string name)
        {
            try
            {
                // 2026-11-16 保护：确认空白名字 = 取消（不再把名字清成空 → 变回「未命名」）
                if (string.IsNullOrEmpty(name) || name.Trim().Length == 0)
                {
                    Say("名字没有改动（输入框是空的）");
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：改名为空 → 当作取消，保持「" + NameOf(slot) + "」");
                    return;
                }
                SetName(slot, name);
                BackupNow();   // 名字也是玩家数据，备份一起刷新
                Say("已改名为「" + NameOf(slot) + "」");
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：改名为「" + NameOf(slot) + "」");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：改名失败 " + e.Message); }
        }
        /// <summary>给某个槽改名 —— 复用游戏自带的文本输入面板（标签笔那个）。</summary>
        internal static void RenameSlot(int slot)
        {
            try
            {
                var ui = LabelerBlueUIManager.Instance;
                if (ui == null || ui.panel == null)
                {
                    Say("当前界面没法输入名字（改不了名）");
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：LabelerBlueUIManager 不可用，改名为空操作");
                    return;
                }
                ui.OpenUI(NameOf(slot), delegate (string text)
                {
                    try
                    {
                        SetName(slot, text);
                        BackupNow();
                        Say("已改名为「" + NameOf(slot) + "」");
                        DiagSwitch.Log(Plugin.LogTag + " 开局预设：改名为「" + NameOf(slot) + "」");
                        try { PresetWindow.Refresh(); } catch { }
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：改名回调失败 " + e.Message); }
                    try { LabelerBlueUIManager.Instance.CloseUI(); } catch { }
                }, null, 16);
            }
            catch (Exception e)
            {
                Say("改不了名：" + e.Message);
                Debug.LogWarning(Plugin.LogTag + " 开局预设：打开改名输入框失败 " + e);
            }
        }

        /// <summary>
        /// 导出：所有非空槽连名字写成 txt（走 `ModHelper.WriteModDataFileText`，零 System.IO），
        /// 并把**最近操作的槽**写进剪贴板。
        /// </summary>
        internal static void ExportAll()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# Probably Stolen — starting perk presets (mod: traits_probably_fun)");
                sb.AppendLine("# exported " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                              + "  slots=" + SlotCount);
                sb.AppendLine("# format: [slot] name | id,id,id");
                int filled = 0;
                int last = LastSlot();
                string current = null;
                for (int i = 1; i <= SlotCount; i++)
                {
                    string raw = IdsOf(i);
                    if (string.IsNullOrEmpty(raw)) continue;
                    filled++;
                    if (i == last) current = raw;
                    sb.AppendLine("[" + i + "] " + NameOf(i) + " | " + raw);
                }
                if (filled == 0)
                {
                    Say("没有可导出的预设");
                    return;
                }

                // ⚠ 这里绝不能出现 System.IO（File/Directory/Path 都算）：会被 ModScanner 判成
                // 「files = 读写这台电脑上任意位置的文件」（Severe）→ 玩家侧「未加载：未声明的权限」（0.9.569 事故）。
                string rel = ExportDir + "/presets_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
                ModHelper.WriteModDataFileText(Plugin.ModId, rel, sb.ToString());

                string modDataDir = "";
                try { modDataDir = ModHelper.GetModDataFolder(Plugin.ModId) ?? ""; } catch { }
                string file = modDataDir.Length > 0
                    ? modDataDir.Replace('\\', '/') + "/" + rel
                    : "ModData/" + Plugin.ModId + "/" + rel;

                if (string.IsNullOrEmpty(current))
                {
                    for (int i = 1; i <= SlotCount && string.IsNullOrEmpty(current); i++) current = IdsOf(i);
                }
                bool clip = false;
                try
                {
                    if (!string.IsNullOrEmpty(current))
                    {
                        UnityEngine.GUIUtility.systemCopyBuffer = current;
                        clip = true;
                    }
                }
                catch (Exception ce) { Debug.LogWarning(Plugin.LogTag + " 开局预设：写剪贴板失败 " + ce.Message); }

                Say("已导出 " + filled + " 个槽到 " + file + (clip ? "（当前槽已复制到剪贴板）" : ""));
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：已导出 " + filled + " 个槽 → " + file
                          + "；剪贴板=" + (clip ? "已写入" : "未写"));
            }
            catch (Exception e)
            {
                Say("导出失败：" + e.Message);
                Debug.LogWarning(Plugin.LogTag + " 开局预设：导出失败 " + e);
            }
        }

        internal static void Say(string msg)
        {
            // ⚠ 2026-11-17（审查 F2）：以前只写 `frame.instruction`，可那行在被我们自己的遮罩
            //   压暗 62% 的层底下 —— 玩家点「读取」失败时什么都看不到，就会报「点了没反应 / 预设爆炸了」。
            //   现在优先写到预设框内那行提示（亮色、不被遮挡），写不了才退回原版那行。
            bool shown = false;
            try { shown = PresetWindow.Message(msg); } catch { }
            if (!shown)
            {
                try
                {
                    var frame = ModReflectSafe.GetStaticAs<NewGamePerksFrame>(typeof(NewGamePerksUI), "frame", "开局预设");
                    if (frame != null && frame.instruction != null) frame.instruction.text = msg;
                }
                catch { }
            }
            DiagSwitch.Log(Plugin.LogTag + " 开局预设：" + msg);
        }
    }
}
