using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 开局预设窗口（owner：「一页 5 个槽位，一共 10 页」）。
    ///
    /// ⚠ 演进：
    ///   0.9.571 `PixelWindow`+`GridPixelElement` → 该界面里 NRE（框架依赖店内场景）。
    ///   0.9.572 自绘 uGUI，没底板。
    ///   0.9.573 克隆原版面板当底板 → 把整张「初始特性」面板（含绿色标题条）一起贴进小框，尺寸对不上；
    ///           翻页/导出/关闭因为 y 取正数被摆到屏幕上方（owner 两处反馈）。
    ///   本版：**不再克隆面板图**，改为手绘「原版风格」窗口（青色标题条 + 深色纸面 + 2px 描边），
    ///         所有控件（含翻页 / 导出 / 关闭）都排在框内，底栏固定在框底部。
    /// </summary>
    internal static class PresetWindow
    {
        private static RectTransform _root;
        private static RectTransform _box;
        private static readonly TextMeshProUGUI[] _rowNums = new TextMeshProUGUI[PerkPresets.SlotsPerPage];
        private static readonly TextMeshProUGUI[] _rowNames = new TextMeshProUGUI[PerkPresets.SlotsPerPage];
        private static readonly TextMeshProUGUI[] _rowCounts = new TextMeshProUGUI[PerkPresets.SlotsPerPage];
        private static RectTransform _rowHighlight;
        private static RectTransform _previewRow;
        private static RectTransform _tip;
        private static TextMeshProUGUI _tipText;
        private const float TipW = 340f;
        private static TextMeshProUGUI _previewTitle;
        private static readonly System.Collections.Generic.List<UnityEngine.Object> _previewObjs = new System.Collections.Generic.List<UnityEngine.Object>();
        private static int _selected = -1;
        private static RectTransform _renameRow;
        private static TMP_InputField _renameInput;
        private static int _renameSlot;
        private static TextMeshProUGUI _deleteLabel;
        private static readonly TextMeshProUGUI[] _rowDeleteLabels = new TextMeshProUGUI[PerkPresets.SlotsPerPage];
        private static int _pendingDelete;
        private static float _pendingDeleteAt;
        private static TextMeshProUGUI _pageText;
        private static int _page = 1;
        /// <summary>宿主面板（初始特性那个 CustomUIWindow 里的 panel）。窗口关掉后它会被销毁 —— Unity 的假 null
        /// 正好用来判断「我们这张浮层该不该跟着一起消失」。</summary>
        private static RectTransform _hostRoot;
        /// <summary>框内提示行。所有「存/取/删/导出」的结果都写这里 ——
        /// 以前写 `frame.instruction`，那行被我们自己的遮罩压掉 62% 黑，玩家等于什么都没看见。</summary>
        private static TextMeshProUGUI _msgText;
        private static bool _loggedTipOnce;
        /// <summary>这次窗口是在「找不到初始特性面板」的情况下自己搭的（没有宿主可依附）。</summary>
        private static bool _builtWithoutHost;
        // 字体兜底：模板缺失时从场景里任意一个 TMP 借字体，否则 TMP 没有字体会渲染成空白。
        private static TMP_FontAsset _fbFont;
        private static Material _fbMat;

        // 尺寸（改了这几行就能整体调形）
        private const float BoxW = 720f;
        private const float BoxH = 442f;   // 多出来的是带标题+两行图标的预览区
        private const float HeaderH = 34f;
        private const float RowH = 32f;
        private const float Pad = 14f;
        private const float BtnW = 60f;    // 行内按钮宽（存储/读取/命名）
        private const float DelW = 52f;    // 行内「删除」按钮宽
        private const float BtnH = 26f;
        private const float PrevH = 100f;                     // 预览区高度（标题 + 图标两行）
        // ⚠ 2026-11-17（审查 F6）：40 → 34。两行图标在 PrevH=100 里才装得下
        //   （28 + 34 + 4 + 34 = 100），40 的时候第二行会溢出预览底色 12px。
        private const float IconCell = 34f;   // 图标格子（图标本身贴 28px，够看清）
        private const float IconGap = 4f;
        private const float NumW = 74f;                       // 槽号列宽（够放 XXXVIII）
        // 名字列宽 = 数量列左边 - 名字起点 - 间隙；数量列在按钮左侧 42px
        private const float CountW = 42f;
        private const float NameW = BoxW - Pad - (DelW + BtnW * 3f + 18f) - CountW - (Pad + NumW + 8f) - 6f;

        // 原版配色（取自「初始特性」面板：青色标题条 + 深紫纸面）
        private static readonly Color HeaderColor = new Color(0.62f, 0.85f, 0.83f, 0.95f);
        private static readonly Color BodyColor = new Color(0.113f, 0.094f, 0.157f, 0.985f);
        private static readonly Color BorderColor = new Color(0.55f, 0.85f, 0.85f, 0.9f);
        // 标题画在**浅青标题条**（HeaderColor）上 ⇒ 必须是深墨色，白字会看不清。
        private static readonly Color TitleColor = new Color(0.10f, 0.14f, 0.14f, 1f);
        private static readonly Color DimColor = new Color(0f, 0f, 0f, 0.62f);

        private static int PageCount => PerkPresets.PageCount;
        private static int PageSize => PerkPresets.SlotsPerPage;
        private static int SlotOfRow(int row) { return (_page - 1) * PageSize + row + 1; }

        // ---------------------------------------------------------------- 打开 / 关闭

        internal static void Open()
        {
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                // ⚠ 2026-11-17 兼容性（玩家「蘿蔔」：「预设炸是因为原版特质扩展」）：
                //   那个 mod 会换掉/包装初始特性界面，我们通过 `NewGamePerksUI.frame` 拿到的
                //   面板可能是 null、或者根本不是我们以为的那个 prefab。以前这里直接放弃并报
                //   「找不到初始特性面板」，玩家看到的就是「预设炸了」。
                //   现在：拿不到面板也照样把窗口搭起来（自己找画布、自己画按钮和文字），
                //   只是记一条警告——预设的读写本身只依赖 `NewGameData.startingPerks`，
                //   不需要那个面板存在。
                if (frame == null || frame.panel == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：拿不到初始特性面板（多半是装了改动该界面的 mod）→ "
                                     + "改用自绘窗口（不依赖原版 prefab）");
                }
                // ⚠ 2026-11-17（玩家「蘿蔔」：预设似乎爆炸了）：浮层是挂在**画布**上的兄弟节点，
                //   不在初始特性那个 CustomUIWindow 底下，所以窗口一关（ESC / 开始游戏 / 换页）
                //   `CustomUIWindow.Close()` 的 Destroy(root) 带不走它 —— 全屏遮罩+框留在屏幕上吃点击。
                //   这里用宿主面板的 Unity 假 null 判「宿主已经没了」，先把自己拆干净再重建。
                try
                {
                    if (_root != null && _hostRoot == null && !_builtWithoutHost)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 开局预设：宿主窗口已经关掉，先拆掉残留浮层（避免挡住开始菜单）");
                        DestroyRoot();
                    }
                    else if (_root != null && _builtWithoutHost)
                    {
                        // 没有宿主面板可依附时（别的 mod 换了界面），改用「NewGamePerksUI.frame 还在不在」
                        // 判初始特性界面是否已经关掉（NewGamePerksUI.cs:180 关闭时会把 frame 置 null）。
                        // 否则我们的「关闭钩子」在对方改过界面后可能不触发，遮罩又会留在开始菜单上。
                        bool hostAlive = false;
                        try { hostAlive = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") != null; } catch { }
                        if (!hostAlive)
                        {
                            DiagSwitch.Log(Plugin.LogTag + " 开局预设：初始特性界面已关（frame 为空）→ 拆掉自绘浮层");
                            DestroyRoot();
                        }
                    }
                }
                catch { }

                if (_root != null && _root.gameObject != null)
                {
                    bool vis = _root.gameObject.activeSelf;
                    _root.gameObject.SetActive(!vis);
                    if (!vis)
                    {
                        _page = Mathf.Clamp((PerkPresets.LastSlot() - 1) / PageSize + 1, 1, PageCount);
                        Refresh();
                        _root.SetAsLastSibling();
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：窗口 " + (vis ? "已收起" : "已打开")
                              + "（第 " + _page + "/" + PageCount + " 页）");
                    return;
                }
                Build(frame);
                _selected = PerkPresets.FirstNonEmptySlot();
                Refresh();
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：窗口已建好并显示（" + PageSize + " 行/页 × " + PageCount
                          + " 页 = " + PerkPresets.SlotCount + " 个槽，" + BoxW + "x" + BoxH + "，第 "
                          + _page + "/" + PageCount + " 页）");
            }
            catch (Exception e)
            {
                PerkPresets.Say("打开预设窗口失败：" + e.Message);
                Debug.LogWarning(Plugin.LogTag + " 开局预设：打开窗口失败 " + e);
            }
        }

        internal static void Close()
        {
            try { if (_root != null) _root.gameObject.SetActive(false); } catch { }
        }

        /// <summary>宿主窗口关了就必须**销毁**（不是隐藏）：遮罩是全屏 raycast 目标，留着就会吃掉
        /// 开始菜单/专精界面的所有点击。由 `PresetPatches.PerksWindowClosedPatch` 调用。</summary>
        internal static void HardClose()
        {
            try
            {
                if (_root == null) return;
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：初始特性窗口关闭 → 拆掉预设浮层");
                DestroyRoot();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：拆浮层失败 " + e.Message); }
        }

        /// <summary>把浮层和所有缓存引用一起清空（下次 Open 会整套重建）。</summary>
        private static void DestroyRoot()
        {
            try { if (_root != null && _root.gameObject != null) UnityEngine.Object.Destroy(_root.gameObject); } catch { }
            _root = null; _box = null; _hostRoot = null; _msgText = null;
            _rowHighlight = null; _previewRow = null; _previewTitle = null;
            _tip = null; _tipText = null; _renameRow = null; _renameInput = null;
            _deleteLabel = null; _pageText = null;
            for (int i = 0; i < _rowNums.Length; i++)
            {
                _rowNums[i] = null; _rowNames[i] = null; _rowCounts[i] = null; _rowDeleteLabels[i] = null;
            }
            try { _previewObjs.Clear(); } catch { }
            _selected = -1; _renameSlot = 0; _pendingDelete = 0; _pendingDeleteAt = 0f;
        }

        /// <summary>框内提示行（见 `_msgText`）。窗口没建起来时返回 false，让调用方自己兜底。</summary>
        internal static bool Message(string msg)
        {
            try
            {
                if (_msgText == null) return false;
                _msgText.text = msg ?? "";
                if (_msgText.gameObject != null) _msgText.gameObject.SetActive(!string.IsNullOrEmpty(msg));
                return true;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 构建

        private static void Build(NewGamePerksFrame frame)
        {
            var panel = frame != null ? frame.panel : null;
            _hostRoot = panel;
            _builtWithoutHost = panel == null;
            var btnTpl = frame != null ? (frame.continueButton != null ? frame.continueButton : frame.backButton) : null;
            var textTpl = frame != null ? frame.instruction : null;
            if (textTpl != null) EnsureFontFallback(textTpl);
            else EnsureFontFallback(null);

            Transform parent = null;
            try
            {
                if (panel != null)
                {
                    var canvas = panel.GetComponentInParent<Canvas>();
                    if (canvas != null) parent = canvas.transform;
                }
            }
            catch { }
            if (parent == null && panel != null) { try { parent = panel.parent != null ? panel.parent : (Transform)panel; } catch { } }
            // 拿不到面板（被别的 mod 换掉 UI）→ 自己找一张画布当父节点
            if (parent == null)
            {
                try
                {
                    var cv = UnityEngine.Object.FindObjectOfType<Canvas>();
                    if (cv != null) parent = cv.transform;
                }
                catch { }
            }
            if (parent == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 开局预设：连画布都找不到，无法建窗口");
                return;
            }

            // 根：铺满父级（遮罩用），窗口框居中
            var go = new GameObject("dsp_preset_window");
            _root = go.AddComponent<RectTransform>();
            _root.SetParent(parent, false);
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = Vector2.one;
            _root.offsetMin = Vector2.zero;
            _root.offsetMax = Vector2.zero;
            _root.pivot = new Vector2(0.5f, 0.5f);

            // 模态遮罩（压暗 + 吃点击）
            MakeSolid("dim", _root, DimColor, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, true);

            // 窗口框
            var boxGo = new GameObject("dsp_preset_box");
            _box = boxGo.AddComponent<RectTransform>();
            _box.SetParent(_root, false);
            _box.anchorMin = new Vector2(0.5f, 0.5f);
            _box.anchorMax = new Vector2(0.5f, 0.5f);
            _box.pivot = new Vector2(0.5f, 0.5f);
            _box.anchoredPosition = Vector2.zero;
            _box.sizeDelta = new Vector2(BoxW, BoxH);

            // 框体：纸面 + 描边（描边在纸面之后画 → 盖在边缘上）
            MakeSolid("body", _box, BodyColor, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, true);
            MakeBorders(_box, BorderColor, 2f);

            // 标题条：用「顶部锚点铺满宽度」画一条，而不是克隆面板图
            MakeSolid("header", _box, HeaderColor, new Vector2(0f, 1f), new Vector2(1f, 1f),
                      new Vector2(2f, -(HeaderH - 2f)), new Vector2(-2f, -2f), true);
            var title = MakeText(textTpl, "title", new Vector2(Pad, -4f),
                                 new Vector2(BoxW - Pad * 2f, HeaderH - 8f), 24f,
                                 TextAlignmentOptions.Left,
                                 PerkPresets.PresetLabel("dsp_preset_window_title", "开局预设"));
            if (title != null) title.color = TitleColor;

            // 5 行（行内：说明文字 + 存储 / 读取 / 命名）
            float rowsTop = HeaderH + 10f;
            // 选中行的高亮条（先画 → 在文字/按钮下面，且不接收点击）
            _rowHighlight = MakeRect("rowHl", _box, Vector2.zero, new Vector2(BoxW - Pad * 2f + 12f, RowH));
            var hlImg = _rowHighlight.gameObject.AddComponent<Image>();
            hlImg.sprite = WhiteSprite();
            hlImg.color = new Color(0.62f, 0.85f, 0.83f, 0.20f);
            hlImg.raycastTarget = false;
            _rowHighlight.gameObject.SetActive(false);
            for (int i = 0; i < PageSize; i++)
            {
                int row = i;
                float y = -(rowsTop + RowH * i);
                // 三列文字：序号（右对齐）/ 名字（左对齐）/ 数量（右对齐）—— 列宽固定，保证每行对齐
                // ⚠ 罗马数字最宽到 XXXVIII（7 个字符），列宽必须给够，否则会糊到名字上（owner 截图）
                // ⚠ 2026-12-04 #110：行文字以前**完全靠模板继承颜色**，标题却显式设了 TitleColor。
                //   REV16 的模板是透明 / 隐藏的，继承过来就是「有字看不见」。这里给三列行文字
                //   一个明确的墨色（与 TitleColor 同一色系、略浅一点，区分标题和正文），
                //   不再依赖模板当时是什么颜色。
                _rowNums[i] = MakeText(textTpl, "num" + i, new Vector2(Pad, y), new Vector2(NumW, RowH - 6f), 16f,
                                       TextAlignmentOptions.Right, PerkPresets.NumberOf(SlotOfRow(i)));
                _rowNames[i] = MakeText(textTpl, "row" + i, new Vector2(Pad + NumW + 8f, y),
                                        new Vector2(NameW, RowH - 6f), 20f,
                                        TextAlignmentOptions.Left, PerkPresets.RowNameText(SlotOfRow(i)));
                _rowCounts[i] = MakeText(textTpl, "cnt" + i, new Vector2(BoxW - Pad - (DelW + BtnW * 3f + 18f) - CountW, y),
                                         new Vector2(38f, RowH - 6f), 20f, TextAlignmentOptions.Right,
                                         PerkPresets.RowCountText(SlotOfRow(i)));
                ApplyRowTextColor(_rowNums[i]);
                ApplyRowTextColor(_rowNames[i]);
                ApplyRowTextColor(_rowCounts[i]);

                float btnY = y - 2f;
                // 四个按钮，右端贴边排：删除 | 命名 | 读取 | 存储
                float bxDel = BoxW - Pad - DelW;
                float bxName = bxDel - 6f - BtnW;
                float bxLoad = bxName - 6f - BtnW;
                float bxSave = bxLoad - 6f - BtnW;
                MakeButton(btnTpl, "save" + i, new Vector2(bxSave, btnY), new Vector2(BtnW, BtnH),
                           PerkPresets.PresetLabel("dsp_preset_row_save", "存储"),
                           delegate { PerkPresets.SaveSlot(SlotOfRow(row)); Refresh(); });
                MakeButton(btnTpl, "load" + i, new Vector2(bxLoad, btnY), new Vector2(BtnW, BtnH),
                           PerkPresets.PresetLabel("dsp_preset_row_load", "读取"),
                           delegate { PerkPresets.LoadSlot(SlotOfRow(row)); Refresh(); });
                MakeButton(btnTpl, "name" + i, new Vector2(bxName, btnY), new Vector2(BtnW, BtnH),
                           PerkPresets.PresetLabel("dsp_preset_rename", "命名"),
                           delegate { OpenRename(SlotOfRow(row)); });
                _rowDeleteLabels[i] = MakeButton(btnTpl, "del" + i, new Vector2(bxDel, btnY), new Vector2(DelW, BtnH),
                           PerkPresets.PresetLabel("dsp_preset_delete", "删除"),
                           delegate { OnRowDeleteClicked(SlotOfRow(row), row); });

                // 这一行的「选中热区」：点行内空白处 → 选中这个槽并在下面预览它的特性
                MakeClickArea(_box, "pick" + i, new Vector2(Pad, y),
                              new Vector2(BoxW - Pad * 2f - (DelW + BtnW * 3f + 18f) - CountW - 6f, RowH - 4f),
                              row);
            }

            // 预览区：选中槽的「名字 + 特性（N）」标题一行，下面最多两行图标（悬停看效果）
            float prevY = -(HeaderH + 10f + RowH * PageSize + 6f);
            _previewRow = MakeRect("preview", _box, new Vector2(Pad, prevY),
                                   new Vector2(BoxW - Pad * 2f, PrevH));
            MakeSolidIn(_previewRow, "bg", new Color(1f, 1f, 1f, 0.06f), Vector2.zero, Vector2.one,
                        Vector2.zero, Vector2.zero, false);
            _previewTitle = MakeTextIn(_previewRow, textTpl, "prevTitle", new Vector2(8f, -4f),
                                       new Vector2(BoxW - Pad * 2f - 16f, 22f), 18f,
                                       TextAlignmentOptions.Left, "");
            // 提示行：预览区下方那条空带（重命名行在它上面一格，底栏分隔线在它下面）
            _msgText = MakeText(textTpl, "msg", new Vector2(Pad, prevY - PrevH - 2f),
                                new Vector2(BoxW - Pad * 2f, 20f), 16f,
                                TextAlignmentOptions.Left, "");
            if (_msgText != null)
            {
                _msgText.color = new Color(0.78f, 0.94f, 0.95f, 1f);
                _msgText.gameObject.SetActive(false);
            }
            // 底栏：分隔线 + 上页 / 页码 / 下页 …… 导出 / 关闭（全部在框内）
            float navY = -(BoxH - Pad - BtnH);
            MakeSolid("sep", _box, new Color(1f, 1f, 1f, 0.14f), new Vector2(0f, 1f), new Vector2(1f, 1f),
                      new Vector2(Pad, navY + BtnH + 6f + 1f), new Vector2(-Pad, navY + BtnH + 6f), false);

            MakeButton(btnTpl, "prev", new Vector2(Pad, navY), new Vector2(BtnW, BtnH),
                       PerkPresets.PresetLabel("dsp_preset_prev", "上页"), delegate { TurnPage(-1); });
            _pageText = MakeText(textTpl, "page", new Vector2(Pad + BtnW + 4f, navY - 2f),
                                 new Vector2(56f, 22f), 20f, TextAlignmentOptions.Center,
                                 _page + "/" + PageCount);
            MakeButton(btnTpl, "next", new Vector2(Pad + BtnW + 64f, navY), new Vector2(BtnW, BtnH),
                       PerkPresets.PresetLabel("dsp_preset_next", "下页"), delegate { TurnPage(+1); });
            MakeButton(btnTpl, "export", new Vector2(BoxW - Pad - BtnW * 2f - 8f, navY), new Vector2(BtnW, BtnH),
                       PerkPresets.PresetLabel("dsp_preset_export", "导出"),
                       delegate { PerkPresets.ExportAll(); Refresh(); });
            MakeButton(btnTpl, "close", new Vector2(BoxW - Pad - BtnW, navY), new Vector2(BtnW, BtnH),
                       PerkPresets.PresetLabel("dsp_preset_close", "关闭"), delegate { Close(); });

            _root.SetAsLastSibling();
            _page = Mathf.Clamp((PerkPresets.LastSlot() - 1) / PageSize + 1, 1, PageCount);
        }

        // ---------------------------------------------------------------- 基础图元

        private static void MakeBorders(RectTransform box, Color color, float thickness)
        {
            float t = Mathf.Max(1f, thickness);
            MakeSolid("borderTop", box, color, new Vector2(0f, 1f), new Vector2(1f, 1f),
                      new Vector2(0f, -t), new Vector2(0f, 0f), false);
            MakeSolid("borderBottom", box, color, new Vector2(0f, 0f), new Vector2(1f, 0f),
                      new Vector2(0f, 0f), new Vector2(0f, t), false);
            MakeSolid("borderLeft", box, color, new Vector2(0f, 0f), new Vector2(0f, 1f),
                      new Vector2(0f, 0f), new Vector2(t, 0f), false);
            MakeSolid("borderRight", box, color, new Vector2(1f, 0f), new Vector2(1f, 1f),
                      new Vector2(-t, 0f), new Vector2(0f, 0f), false);
        }

        private static Sprite _white;
        private static Sprite WhiteSprite()
        {
            if (_white != null) return _white;
            try
            {
                var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                tex.SetPixel(0, 0, Color.white);
                tex.Apply();
                _white = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：白色 sprite 造不出来 " + e.Message); }
            return _white;
        }

        private static Image MakeSolid(string name, RectTransform parent, Color color,
                                       Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax, bool raycast)
        {
            try
            {
                var g = new GameObject(name);
                var rt = g.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = aMin;
                rt.anchorMax = aMax;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = offMin;
                rt.offsetMax = offMax;
                rt.localScale = Vector3.one;
                var img = g.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = color;
                img.raycastTarget = raycast;
                return img;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开局预设：" + name + " 画不出来 " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 把克隆来的模板身上「别的 mod 塞进来的子物体」全部拆掉，只留根节点上的那个 TextMeshProUGUI。
        ///
        /// 玩家 2026-11-20 截图（同时装「基于原版的特性扩展」= StrangeTraits 3839416451）：
        /// 开局预设窗口里到处是「特性筛选：隐藏原版」的按钮，还叠在每一行的名字/数量上。
        ///
        /// 反编译核实（`D:\psmod\_dump\strangetraits\StrangeTraits\VanillaPerkFilterButton.cs`）：
        /// 那个 mod 用 `[HarmonyPatch(typeof(NewGamePerksUI), "Open")]` 的 Postfix，
        /// 往 **`frame.instruction`** 这个 RectTransform 底下挂了一个名为
        /// `strange_traits_vanilla_filter` 的按钮（246×30，挂 Image + Button + TMP 标签，
        /// 标签文字就是「特性筛选：隐藏原版」）。它没动 `frame` 里的其它控件。
        ///
        /// 而我们的文字模板正是 `frame.instruction`（`Build` 里 `textTpl`），`Object.Instantiate`
        /// 会把它的**所有子物体一起克隆**——于是我们每造一条文字（标题 / 每行序号、名字、数量 /
        /// 提示行 / 页码 / 预览标题…）就顺带复制一份那个按钮，一屏能复制出几十个。
        /// 现在克隆后先把子物体清空，只用根上的文字组件。
        /// </summary>
        private static void StripChildren(GameObject go)
        {
            if (go == null) return;
            try
            {
                var t = go.transform;
                for (int i = t.childCount - 1; i >= 0; i--)
                {
                    var child = t.GetChild(i);
                    if (child == null) continue;
                    child.SetParent(null, false);           // 先脱离，避免这一帧还画在框里
                    UnityEngine.Object.Destroy(child.gameObject);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：清理模板子物体失败 " + e.Message); }
        }

        /// <summary>克隆按钮时，把里面被别的 mod 挂进来的**交互控件**（Button）一并拆掉。</summary>
        private static void StripForeignButtons(GameObject go)
        {
            if (go == null) return;
            try
            {
                foreach (var b in go.GetComponentsInChildren<Button>(true))
                {
                    if (b == null) continue;
                    if (b.gameObject == go) continue;        // 自己这个按钮要留
                    var t = b.gameObject.transform;
                    t.SetParent(null, false);
                    UnityEngine.Object.Destroy(b.gameObject);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：清理模板外来按钮失败 " + e.Message); }
        }

        private static TextMeshProUGUI MakeText(TextMeshProUGUI tpl, string name, Vector2 pos, Vector2 size,
                                                float fontSize, TextAlignmentOptions align, string text)
        {
            TextMeshProUGUI txt = null;
            try
            {
                if (tpl != null)
                {
                    var tgo = UnityEngine.Object.Instantiate(tpl.gameObject, _box, false);
                    tgo.name = "dsp_preset_" + name;
                    txt = tgo.GetComponent<TextMeshProUGUI>();
                    StripChildren(tgo);      // 模板上别的 mod 挂的子控件不要跟着复制（见 StripChildren 注释）
                    var trt = tgo.GetComponent<RectTransform>();
                    if (trt != null)
                    {
                        trt.anchorMin = new Vector2(0f, 1f);
                        trt.anchorMax = new Vector2(0f, 1f);
                        trt.pivot = new Vector2(0f, 1f);
                        trt.anchoredPosition = pos;
                        trt.sizeDelta = size;
                        trt.localScale = Vector3.one;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：文字控件克隆失败 " + e.Message); }

            if (txt == null)
            {
                var tgo = new GameObject("dsp_preset_" + name);
                var trt = tgo.AddComponent<RectTransform>();
                trt.SetParent(_box, false);
                trt.anchorMin = new Vector2(0f, 1f);
                trt.anchorMax = new Vector2(0f, 1f);
                trt.pivot = new Vector2(0f, 1f);
                trt.anchoredPosition = pos;
                trt.sizeDelta = size;
                txt = tgo.AddComponent<TextMeshProUGUI>();
                if (tpl != null) { txt.font = tpl.font; txt.fontSharedMaterial = tpl.fontSharedMaterial; }
                ApplyFontFallback(txt);
            }
            if (txt == null) return null;       // 克隆失败且兜底也失败：别在下面解引用

            // ⚠ 2026-12-04 #110（REV16 测试版，玩家「大肥鱼」）：浮层能开、按钮有字，
            //   但**标题栏和每一行的槽号 / 名字 / 数量全是空的**，日志无异常。
            //   根因：REV16 重做了初始特性界面，模板控件 `frame.instruction`（NewGamePerksFrame.cs:8，字段没改名）
            //   **本身是隐藏的**。`Instantiate` 会把「隐藏 / 透明」一起复制过来 —— 克隆出来的文字控件
            //   创建成功、文本也设了，只是看不见。按钮走 `MakeButton`，那条路克隆后有 `go.SetActive(true)`
            //   （见下），所以按钮有字、文字没有。
            //   这里克隆后显式打开 + 透明度归 1 + 字体兜底，三条都做，不依赖模板当时的状态。
            EnsureTextVisible(txt);
            txt.text = text;
            txt.enableAutoSizing = false;
            txt.fontSize = fontSize;
            txt.alignment = align;
            txt.raycastTarget = false;
            return txt;
        }

        /// <summary>
        /// 保证克隆出来的文字控件**真的可见**（#110）。
        ///   · `SetActive(true)`：模板在 REV16 里是隐藏的，克隆件会继承隐藏；
        ///   · alpha 归 1：模板可能是 `color.a == 0` 的透明占位件；
        ///   · 字体兜底：模板可能没挂字体 / 字体材质。
        /// 只动这三样，不改颜色 RGB、不改字号、不对齐方式做任何假设。
        /// </summary>
        private static void EnsureTextVisible(TextMeshProUGUI txt)
        {
            if (txt == null) return;
            try
            {
                var tgo = txt.gameObject;
                if (tgo != null && !tgo.activeSelf) tgo.SetActive(true);
            }
            catch { }
            try
            {
                if (txt.color.a <= 0.01f)
                {
                    var c = txt.color;
                    txt.color = new Color(c.r <= 0.01f && c.g <= 0.01f && c.b <= 0.01f ? 1f : c.r,
                                          c.r <= 0.01f && c.g <= 0.01f && c.b <= 0.01f ? 1f : c.g,
                                          c.r <= 0.01f && c.g <= 0.01f && c.b <= 0.01f ? 1f : c.b, 1f);
                }
            }
            catch { }
            try
            {
                if (txt.font == null || txt.fontSharedMaterial == null) ApplyFontFallback(txt);
            }
            catch { }
        }

        /// <summary>行文字（序号 / 名字 / 数量）的墨色：与 TitleColor 同色系、略浅，用来区分标题与正文。</summary>
        private static readonly Color RowTextColor = new Color(0.88f, 0.93f, 0.92f, 1f);

        /// <summary>
        /// 给行文字一个**确定可见**的颜色（#110）。
        ///
        /// ⚠ 2026-12-07 玩家反馈「文字是灰色不是正常的白」：底色是**深紫黑**（BodyColor 0.113/0.094/0.157），
        ///   所以判据要反过来 —— **深色墨在深底上就是看不清**。现在：
        ///   · 模板颜色偏暗（亮度 &lt; 0.5）或透明 ⇒ 换成 RowTextColor（浅色，深底上清晰）；
        ///   · 模板颜色本身就是浅色且不透明 ⇒ 保留（尊重 tú 面板的既有配色）。
        /// </summary>
        private static void ApplyRowTextColor(TextMeshProUGUI txt)
        {
            if (txt == null) return;
            try
            {
                var c = txt.color;
                // 深底（BodyColor 深紫黑）⇒ 判据反转为「太暗就看不清」
                bool tooDark = (c.r + c.g + c.b) / 3f < 0.5f;
                if (c.a <= 0.01f || tooDark) txt.color = RowTextColor;
                else if (c.a < 0.999f) txt.color = new Color(c.r, c.g, c.b, 1f);
            }
            catch { }
        }

        private static TextMeshProUGUI MakeButton(Button tpl, string name, Vector2 pos, Vector2 size, string label, Action onClick)
        {
            TextMeshProUGUI result = null;
            if (tpl == null) return MakeSelfDrawnButton(_box, name, pos, size, label, onClick);
            try
            {
                var go = UnityEngine.Object.Instantiate(tpl.gameObject, _box, false);
                go.name = "dsp_preset_btn_" + name;
                go.SetActive(true);

                foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    t.text = "";
                    UnityEngine.Object.Destroy(t.gameObject);
                }
                StripForeignButtons(go);   // 模板按钮里被别的 mod 塞进来的按钮也别复制

                var rt = go.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0f, 1f);
                    rt.anchorMax = new Vector2(0f, 1f);
                    rt.pivot = new Vector2(0f, 1f);
                    rt.anchoredPosition = pos;
                    rt.sizeDelta = size;
                    try
                    {
                        var le = go.GetComponent<LayoutElement>();
                        if (le != null) le.ignoreLayout = true;
                        var cf = go.GetComponent<ContentSizeFitter>();
                        if (cf != null) cf.enabled = false;
                    }
                    catch { }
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

                var labelTpl = tpl.GetComponentInChildren<TextMeshProUGUI>(true);
                TextMeshProUGUI txt = null;
                if (labelTpl != null)
                {
                    try
                    {
                        var tgo = UnityEngine.Object.Instantiate(labelTpl.gameObject, go.transform, false);
                        txt = tgo.GetComponent<TextMeshProUGUI>();
                        StripChildren(tgo);
                    }
                    catch { }
                }
                if (txt == null)
                {
                    var tgo = new GameObject("label");
                    var trt = tgo.AddComponent<RectTransform>();
                    trt.SetParent(go.transform, false);
                    txt = tgo.AddComponent<TextMeshProUGUI>();
                    if (labelTpl != null) { txt.font = labelTpl.font; txt.fontSharedMaterial = labelTpl.fontSharedMaterial; }
                }
                txt.text = label;
                txt.fontSize = 18f;
                txt.enableAutoSizing = true;
                txt.fontSizeMin = 8f;
                txt.fontSizeMax = 18f;
                txt.alignment = TextAlignmentOptions.Center;
                txt.raycastTarget = false;
                // 2026-12-07 玩家反馈「浮层按钮字与入口按钮字颜色不一致」：入口按钮在原版面板上沿用原版字色，
                // 浮层内部是我们自画的深紫黑底，同一套字色在这里偏暗发灰 ⇒ 浮层按钮统一用行文字那套浅色。
                try { txt.color = RowTextColor; } catch { }
                var trt2 = txt.GetComponent<RectTransform>();
                if (trt2 != null)
                {
                    trt2.anchorMin = Vector2.zero;
                    trt2.anchorMax = Vector2.one;
                    trt2.offsetMin = Vector2.zero;
                    trt2.offsetMax = Vector2.zero;
                    trt2.localScale = Vector3.one;
                }

                var btn = go.GetComponent<Button>();
                if (btn != null)
                {
                    btn.interactable = true;
                    if (btn.targetGraphic != null) btn.targetGraphic.raycastTarget = true;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(delegate
                    {
                        try { onClick(); }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：按钮 " + name + " 异常 " + e); }
                    });
                }
                go.transform.SetAsLastSibling();
                result = txt;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：按钮 " + name + " 造不出来 " + e.Message); }
            return result;
        }

        // ---------------------------------------------------------------- 自绘改名条（标签笔那个输入面板在这个界面里不存在）

        private static void OpenRename(int slot)
        {
            try
            {
                _renameSlot = slot;
                if (_renameRow == null) BuildRenameRow();
                if (_renameRow == null)
                {
                    PerkPresets.Say("改不了名：输入框建不出来");
                    return;
                }
                _renameRow.gameObject.SetActive(true);
                _renameRow.SetAsLastSibling();
                _pendingDelete = 0;
                if (_deleteLabel != null)
                    _deleteLabel.text = PerkPresets.PresetLabel("dsp_preset_delete", "删除");
                if (_renameInput != null)
                {
                    _renameInput.text = PerkPresets.NameOf(slot);
                    try { _renameInput.Select(); _renameInput.ActivateInputField(); } catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：改名条已打开（槽 " + slot + "）");
            }
            catch (Exception e)
            {
                PerkPresets.Say("改不了名：" + e.Message);
                Debug.LogWarning(Plugin.LogTag + " 开局预设：打开改名条失败 " + e);
            }
        }

        private static void CloseRename()
        {
            try { if (_renameRow != null) _renameRow.gameObject.SetActive(false); } catch { }
        }

        private static void ConfirmRename()
        {
            try
            {
                string name = _renameInput != null ? _renameInput.text : null;
                PerkPresets.RenameSlotTo(_renameSlot, name);
                CloseRename();
                Refresh();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：确认改名失败 " + e); }
        }

        /// <summary>删除槽：第一次点变成「确认删除」，5 秒内再点一次才真删（防误触）。</summary>
        private static void OnDeleteClicked()
        {
            try
            {
                int slot = _renameSlot;
                bool armed = _pendingDelete == slot && (Time.time - _pendingDeleteAt) < 5f;
                if (!armed)
                {
                    _pendingDelete = slot;
                    _pendingDeleteAt = Time.time;
                    if (_deleteLabel != null)
                        _deleteLabel.text = PerkPresets.PresetLabel("dsp_preset_delete_ask", "确认删除");
                    PerkPresets.Say("再点一次「确认删除」就会删掉 " + PerkPresets.NumberOf(slot)
                                    + "「" + PerkPresets.NameOf(slot) + "」");
                    return;
                }
                _pendingDelete = 0;
                if (_deleteLabel != null)
                    _deleteLabel.text = PerkPresets.PresetLabel("dsp_preset_delete", "删除");
                PerkPresets.DeleteSlot(slot);
                CloseRename();
                _selected = slot;
                Refresh();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：删除流程异常 " + e); }
        }
        /// <summary>在 5 行与底栏之间画一条「改名条」：名字输入框 + 确定 / 取消。</summary>
        private static void BuildRenameRow()
        {
            var mgr = CustomUIManager.Instance;
            var btnTpl = null as Button;
            try
            {
                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                if (frame != null) btnTpl = frame.continueButton != null ? frame.continueButton : frame.backButton;
            }
            catch { }

            // ⚠ 2026-11-17（审查 F7）：原来 y = -(44+160+2) = -206、高 30，正好压在预览区标题
            //   （预览从 -210 开始）上。挪到预览区下方那条空带。
            // ⚠ 2026-11-18（owner 反馈截图：「已存到「…」」那行提示和命名条叠在一起）：
            //   提示行 `_msgText` 顶在 prevY-PrevH-2 = -312、高 20（占 -312 ~ -332），
            //   而命名条原来是 prevY-PrevH-6 = -316（占 -316 ~ -346）→ 上半截正好压在提示行上。
            //   这里把命名条再往下让 20px（+4px 间隙）：-336，占 -336 ~ -366，
            //   与提示行留 4px、与底栏分隔线（-369）留 3px，两边都不压。
            float y = -(HeaderH + 10f + RowH * PageSize + 6f + PrevH + 26f);
            var rowGo = new GameObject("dsp_preset_rename_row");
            _renameRow = rowGo.AddComponent<RectTransform>();
            _renameRow.SetParent(_box, false);
            _renameRow.anchorMin = new Vector2(0f, 1f);
            _renameRow.anchorMax = new Vector2(0f, 1f);
            _renameRow.pivot = new Vector2(0f, 1f);
            _renameRow.anchoredPosition = new Vector2(Pad, y);
            _renameRow.sizeDelta = new Vector2(BoxW - Pad * 2f, 30f);

            var bg = rowGo.AddComponent<Image>();
            bg.sprite = WhiteSprite();
            bg.color = new Color(1f, 1f, 1f, 0.06f);
            bg.raycastTarget = true;

            var frame2 = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
            var textTpl = frame2 != null ? frame2.instruction : null;
            var caption = MakeTextIn(_renameRow, textTpl, "renameCaption", new Vector2(6f, -4f),
                                     new Vector2(94f, 24f), 18f, TextAlignmentOptions.Left,
                                     PerkPresets.PresetLabel("dsp_preset_rename_label", "名字："));

            // ⚠ 输入框自己画一个框（owner：「重命名框没框」）：
            //   先铺一层深色底 + 1px 描边当「输入框」，再把游戏 prefab 塞进去铺满，
            //   prefab 自带的背景就算被裁/透明也不影响观感。
            const float fieldX = 104f, fieldW = 300f, fieldH = 28f;
            var fieldBg = MakeSolidIn(_renameRow, "fieldBg", new Color(0f, 0f, 0f, 0.35f),
                                      new Vector2(0f, 1f), new Vector2(0f, 1f),
                                      Vector2.zero, Vector2.zero, true);
            RectTransform fieldParent = null;
            if (fieldBg != null)
            {
                var frt = fieldBg.rectTransform;
                fieldParent = frt;
                frt.anchorMin = new Vector2(0f, 1f);
                frt.anchorMax = new Vector2(0f, 1f);
                frt.pivot = new Vector2(0f, 1f);
                frt.anchoredPosition = new Vector2(fieldX, 0f);
                frt.sizeDelta = new Vector2(fieldW, fieldH);
            }
            MakeSolidIn(_renameRow, "fieldBorder", new Color(0.55f, 0.85f, 0.85f, 0.55f),
                        new Vector2(0f, 1f), new Vector2(0f, 1f),
                        Vector2.zero, Vector2.zero, false);
            try
            {
                var last = _renameRow.GetChild(_renameRow.childCount - 1) as RectTransform;
                if (last != null)
                {
                    last.anchorMin = new Vector2(0f, 1f);
                    last.anchorMax = new Vector2(0f, 1f);
                    last.pivot = new Vector2(0f, 1f);
                    last.anchoredPosition = new Vector2(fieldX - 1f, 1f);
                    last.sizeDelta = new Vector2(fieldW + 2f, fieldH + 2f);
                }
            }
            catch { }

            // 输入框：实例化游戏自己的 inputFieldPrefab（和特质搜索框同一套外观）
            _renameInput = null;
            try
            {
                if (mgr == null || mgr.inputFieldPrefab == null) { DiagSwitch.Warn(Plugin.LogTag + " 开局预设：没有 inputFieldPrefab"); }
                else
                {
                    var inGo = UnityEngine.Object.Instantiate(mgr.inputFieldPrefab, (fieldParent != null ? (Transform)fieldParent : (Transform)_renameRow), false);
                    inGo.name = "dsp_preset_rename_input";
                    var inRt = inGo.GetComponent<RectTransform>();
                    if (inRt != null)
                    {
                        inRt.anchorMin = new Vector2(0f, 0f);
                        inRt.anchorMax = new Vector2(1f, 1f);
                        inRt.pivot = new Vector2(0.5f, 0.5f);
                        inRt.offsetMin = new Vector2(4f, 2f);
                        inRt.offsetMax = new Vector2(-4f, -2f);
                    }
                    var element = CustomUIElement.Bind(inGo, "dsp_preset_rename");
                    _renameInput = element != null ? element.input : inGo.GetComponentInChildren<TMP_InputField>(true);
                    if (_renameInput != null)
                    {
                        _renameInput.characterLimit = 16;
                        _renameInput.onSubmit.RemoveAllListeners();
                        _renameInput.onSubmit.AddListener(delegate (string s) { ConfirmRename(); });
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：输入框建不出来 " + e.Message); }

            if (caption != null) { }
            MakeButtonIn(_renameRow, btnTpl, "renameOk", new Vector2(414f, 0f), new Vector2(52f, 26f), "确定",
                         delegate { ConfirmRename(); });
            MakeButtonIn(_renameRow, btnTpl, "renameCancel", new Vector2(470f, 0f), new Vector2(52f, 26f), "取消",
                         delegate { CloseRename(); });
            _deleteLabel = MakeButtonIn(_renameRow, btnTpl, "renameDelete", new Vector2(532f, 0f), new Vector2(72f, 26f),
                         PerkPresets.PresetLabel("dsp_preset_delete", "删除"), delegate { OnDeleteClicked(); });

            _renameRow.gameObject.SetActive(false);
        }

        /// <summary>在任意父节点里造文字（和 MakeText 一样，但父节点可变）。</summary>
        private static TextMeshProUGUI MakeTextIn(Transform parent, TextMeshProUGUI tpl, string name, Vector2 pos,
                                                  Vector2 size, float fontSize, TextAlignmentOptions align, string text)
        {
            TextMeshProUGUI txt = null;
            try
            {
                if (tpl != null)
                {
                    var tgo = UnityEngine.Object.Instantiate(tpl.gameObject, parent, false);
                    tgo.name = "dsp_preset_" + name;
                    txt = tgo.GetComponent<TextMeshProUGUI>();
                    StripChildren(tgo);      // 同 MakeText：模板上别的 mod 挂的子控件不要跟着复制
                    var trt = tgo.GetComponent<RectTransform>();
                    if (trt != null)
                    {
                        trt.anchorMin = new Vector2(0f, 1f);
                        trt.anchorMax = new Vector2(0f, 1f);
                        trt.pivot = new Vector2(0f, 1f);
                        trt.anchoredPosition = pos;
                        trt.sizeDelta = size;
                        trt.localScale = Vector3.one;
                    }
                }
            }
            catch { }
            if (txt == null)
            {
                var tgo = new GameObject("dsp_preset_" + name);
                var trt = tgo.AddComponent<RectTransform>();
                trt.SetParent(parent, false);
                trt.anchorMin = new Vector2(0f, 1f);
                trt.anchorMax = new Vector2(0f, 1f);
                trt.pivot = new Vector2(0f, 1f);
                trt.anchoredPosition = pos;
                trt.sizeDelta = size;
                txt = tgo.AddComponent<TextMeshProUGUI>();
                if (tpl != null) { txt.font = tpl.font; txt.fontSharedMaterial = tpl.fontSharedMaterial; }
                ApplyFontFallback(txt);      // 兜底件没有字体来源，必须补（MakeText 一直有，这里以前漏了）
            }
            if (txt == null) return null;   // 克隆失败且兜底也失败：别在下面解引用

            // ⚠ 2026-12-04 #110：与 MakeText 同一处问题 —— REV16 把模板控件 `frame.instruction` 藏起来了，
            //   克隆件会继承「隐藏 / 透明」，文字创建了却看不见。克隆后统一显式打开（见 EnsureTextVisible）。
            EnsureTextVisible(txt);
            txt.text = text;
            txt.enableAutoSizing = false;
            txt.fontSize = fontSize;
            txt.alignment = align;
            txt.raycastTarget = false;
            return txt;
        }

        /// <summary>在任意父节点里造按钮（克隆原版「继续」键）。</summary>
        private static TextMeshProUGUI MakeButtonIn(Transform parent, Button tpl, string name, Vector2 pos, Vector2 size,
                                         string label, Action onClick)
        {
            if (tpl == null) return MakeSelfDrawnButton(parent, name, pos, size, label, onClick);
            TextMeshProUGUI result = null;
            try
            {
                var go = UnityEngine.Object.Instantiate(tpl.gameObject, parent, false);
                go.name = "dsp_preset_btn_" + name;
                go.SetActive(true);
                foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    t.text = "";
                    UnityEngine.Object.Destroy(t.gameObject);
                }
                StripForeignButtons(go);   // 模板按钮里被别的 mod 塞进来的按钮也别复制
                var rt = go.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0f, 1f);
                    rt.anchorMax = new Vector2(0f, 1f);
                    rt.pivot = new Vector2(0f, 1f);
                    rt.anchoredPosition = pos;
                    rt.sizeDelta = size;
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
                var labelTpl = tpl.GetComponentInChildren<TextMeshProUGUI>(true);
                TextMeshProUGUI txt = null;
                if (labelTpl != null)
                {
                    var tgo = UnityEngine.Object.Instantiate(labelTpl.gameObject, go.transform, false);
                    txt = tgo.GetComponent<TextMeshProUGUI>();
                    StripChildren(tgo);
                }
                if (txt == null)
                {
                    var tgo = new GameObject("label");
                    var trt = tgo.AddComponent<RectTransform>();
                    trt.SetParent(go.transform, false);
                    txt = tgo.AddComponent<TextMeshProUGUI>();
                    if (labelTpl != null) { txt.font = labelTpl.font; txt.fontSharedMaterial = labelTpl.fontSharedMaterial; }
                }
                txt.text = label;
                txt.fontSize = 18f;
                txt.enableAutoSizing = true;
                txt.fontSizeMin = 8f;
                txt.fontSizeMax = 18f;
                txt.alignment = TextAlignmentOptions.Center;
                txt.raycastTarget = false;
                // 2026-12-07 玩家反馈「浮层按钮字与入口按钮字颜色不一致」：入口按钮在原版面板上沿用原版字色，
                // 浮层内部是我们自画的深紫黑底，同一套字色在这里偏暗发灰 ⇒ 浮层按钮统一用行文字那套浅色。
                try { txt.color = RowTextColor; } catch { }
                var trt2 = txt.GetComponent<RectTransform>();
                if (trt2 != null)
                {
                    trt2.anchorMin = Vector2.zero;
                    trt2.anchorMax = Vector2.one;
                    trt2.offsetMin = Vector2.zero;
                    trt2.offsetMax = Vector2.zero;
                    trt2.localScale = Vector3.one;
                }
                var btn = go.GetComponent<Button>();
                if (btn != null)
                {
                    btn.interactable = true;
                    if (btn.targetGraphic != null) btn.targetGraphic.raycastTarget = true;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(delegate { try { onClick(); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：按钮 " + name + " 异常 " + e); } });
                }
                go.transform.SetAsLastSibling();
                result = txt;
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：按钮 " + name + " 造不出来 " + e.Message); }
            return result;
        }
        // ---------------------------------------------------------------- 选中 / 预览

        // ---------------------------------------------------------------- 兼容性兜底

        /// <summary>字体兜底：模板缺失时从场景里任意一个 TMP 借字体/材质。
        /// 没有字体时 TMP 会渲染成空白（不是报错），所以这一步是「无模板自绘」能看的前提。</summary>
        private static void EnsureFontFallback(TextMeshProUGUI tpl)
        {
            try
            {
                if (tpl != null && tpl.font != null) { _fbFont = tpl.font; _fbMat = tpl.fontSharedMaterial; return; }
                if (_fbFont != null) return;
                var all = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>();
                if (all == null) return;
                foreach (var t in all)
                {
                    if (t == null || t.font == null) continue;
                    _fbFont = t.font;
                    _fbMat = t.fontSharedMaterial;
                    return;
                }
            }
            catch { }
        }

        private static void ApplyFontFallback(TextMeshProUGUI txt)
        {
            if (txt == null) return;
            try
            {
                if (txt.font != null) return;
                EnsureFontFallback(null);
                if (_fbFont != null)
                {
                    txt.font = _fbFont;
                    if (_fbMat != null) txt.fontSharedMaterial = _fbMat;
                }
            }
            catch { }
        }

        /// <summary>自绘按钮：Image + Button + TMP 标签，**完全不依赖原版 prefab**。
        /// 用于「别的 mod 换掉了初始特性界面 / 没有按钮模板」的情况。</summary>
        private static TextMeshProUGUI MakeSelfDrawnButton(Transform parent, string name, Vector2 pos, Vector2 size,
                                                          string label, Action onClick)
        {
            try
            {
                var go = new GameObject("dsp_preset_btn_" + name);
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;
                rt.localScale = Vector3.one;

                var img = go.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = new Color(0.62f, 0.85f, 0.83f, 0.85f);
                img.raycastTarget = true;

                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                if (onClick != null)
                {
                    try { btn.onClick.AddListener(new UnityEngine.Events.UnityAction(onClick)); } catch { }
                }

                var labelGo = new GameObject("label");
                var lrt = labelGo.AddComponent<RectTransform>();
                lrt.SetParent(go.transform, false);
                lrt.anchorMin = Vector2.zero;
                lrt.anchorMax = Vector2.one;
                lrt.offsetMin = Vector2.zero;
                lrt.offsetMax = Vector2.zero;
                var txt = labelGo.AddComponent<TextMeshProUGUI>();
                txt.text = label;
                txt.fontSize = 18f;
                txt.enableAutoSizing = true;
                txt.fontSizeMin = 8f;
                txt.fontSizeMax = 18f;
                txt.alignment = TextAlignmentOptions.Center;
                txt.raycastTarget = false;
                // 深紫黑底上用浅色（原值 TitleColor 是深墨 ⇒ 深底上发灰，玩家所见）
                txt.color = RowTextColor;
                ApplyFontFallback(txt);
                return txt;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开局预设：自绘按钮失败 " + e.Message);
                return null;
            }
        }

        private static RectTransform MakeRect(string name, RectTransform parent, Vector2 pos, Vector2 size)
        {
            var g = new GameObject("dsp_preset_" + name);
            var rt = g.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;
            return rt;
        }

        private static Image MakeSolidIn(RectTransform parent, string name, Color color, Vector2 aMin, Vector2 aMax,
                                         Vector2 offMin, Vector2 offMax, bool raycast)
        {
            var g = new GameObject("dsp_preset_" + name);
            var rt = g.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax; rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = offMin; rt.offsetMax = offMax; rt.localScale = Vector3.one;
            var img = g.AddComponent<Image>();
            img.sprite = WhiteSprite();
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        /// <summary>行内透明热区：点一下就把这个槽设为「预览中」。</summary>
        private static void MakeClickArea(RectTransform parent, string name, Vector2 pos, Vector2 size, int row)
        {
            try
            {
                var g = new GameObject("dsp_preset_" + name);
                var rt = g.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;
                var img = g.AddComponent<Image>();
                img.sprite = WhiteSprite();
                img.color = new Color(1f, 1f, 1f, 0.001f);   // 几乎透明但仍能接收点击
                img.raycastTarget = true;
                var btn = g.AddComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.onClick.RemoveAllListeners();
                // ⚠ 2026-12-12 玩家 Hoksin：「切换页数后，点击任意一行，依然显示第一页对应行存储的特性组合」。
                //   根因就是这里：以前把 slot 作为参数**捕获**下来，而刷新只重建预览区、不重建热区，
                //   于是翻页后热区仍指向第 1 页的槽。改成存**行号**、点击时按当前 `_page` 现算。
                btn.onClick.AddListener(delegate { SelectSlot(SlotOfRow(row)); });
                // ⚠ 不要 SetAsFirstSibling：窗口底板（body）是 raycastTarget=true 的 Image，
                //   把它放到最底层就会被底板吃掉点击 → 表现为「点行没反应、预览永远不变」。
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：热区 " + name + " 失败 " + e.Message); }
        }

        /// <summary>行内「删除」：第一次点变「确认删除」，5 秒内再点同一行才真删。</summary>
        private static void OnRowDeleteClicked(int slot, int row)
        {
            try
            {
                var lbl = (row >= 0 && row < _rowDeleteLabels.Length) ? _rowDeleteLabels[row] : null;
                bool armed = _pendingDelete == slot && (Time.time - _pendingDeleteAt) < 5f;
                if (!armed)
                {
                    // 清掉其它行可能残留的「确认删除」字样
                    for (int k = 0; k < _rowDeleteLabels.Length; k++)
                        if (_rowDeleteLabels[k] != null && k != row)
                            _rowDeleteLabels[k].text = PerkPresets.PresetLabel("dsp_preset_delete", "删除");
                    _pendingDelete = slot;
                    _pendingDeleteAt = Time.time;
                    if (lbl != null) lbl.text = PerkPresets.PresetLabel("dsp_preset_delete_ask", "确认删除");
                    PerkPresets.Say("再点一次「确认删除」就会删掉 " + PerkPresets.NumberOf(slot)
                                    + "「" + PerkPresets.NameOf(slot) + "」");
                    return;
                }
                _pendingDelete = 0;
                if (lbl != null) lbl.text = PerkPresets.PresetLabel("dsp_preset_delete", "删除");
                PerkPresets.DeleteSlot(slot);
                _selected = slot;
                Refresh();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：行内删除异常 " + e); }
        }
        /// <summary>把高亮条移到「当前预览的槽」那一行（不在本页就隐藏）。</summary>
        private static void UpdateHighlight()
        {
            try
            {
                if (_rowHighlight == null) return;
                int sel = _selected > 0 ? _selected : PerkPresets.FirstNonEmptySlot();
                int pageOfSel = (sel - 1) / PageSize + 1;
                if (pageOfSel != _page) { _rowHighlight.gameObject.SetActive(false); return; }
                int idx = (sel - 1) % PageSize;
                float hy = -(HeaderH + 10f + RowH * idx) - 1f;
                _rowHighlight.anchoredPosition = new Vector2(Pad - 6f, hy);
                _rowHighlight.sizeDelta = new Vector2(BoxW - Pad * 2f + 12f, RowH);
                _rowHighlight.gameObject.SetActive(true);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：高亮更新失败 " + e.Message); }
        }
        private static void SelectSlot(int slot)
        {
            _selected = slot;
            UpdateHighlight();      // ⚠ 以前只调 RefreshPreview，高亮条就永远停在旧行（owner 报「点哪行都高亮第五行」）
            DiagSwitch.Log(Plugin.LogTag + " 开局预设：预览 " + PerkPresets.NumberOf(slot)
                      + "「" + PerkPresets.NameOf(slot) + "」（" + PerkPresets.CountOf(slot) + " 个特质）");
            RefreshPreview();
        }

        /// <summary>
        /// 把选中槽的**所有**特质图标铺到预览区（最多两行），每个图标悬停显示名字/点数/效果。
        /// 图标与配色都走游戏自己的加载器（`StartingPerkIconLoader` + `PerkUIController` 三种颜色）。
        /// </summary>
        private static void RefreshPreview()
        {
            try
            {
                if (_previewRow == null) return;
                for (int i = _previewObjs.Count - 1; i >= 0; i--)
                {
                    try { if (_previewObjs[i] != null) UnityEngine.Object.Destroy(_previewObjs[i]); } catch { }
                }
                _previewObjs.Clear();
                HideTip();

                int slot = _selected > 0 ? _selected : PerkPresets.LastSlot();
                string raw = PerkPresets.IdsOf(slot);
                var ids = new System.Collections.Generic.List<string>();
                if (!string.IsNullOrEmpty(raw)) foreach (var s in raw.Split(',')) if (!string.IsNullOrEmpty(s)) ids.Add(s);

                if (_previewTitle != null)
                {
                    string title = PerkPresets.NameOf(slot) + "    "
                                   + string.Format(PerkPresets.PresetLabel("dsp_preset_preview", "特性（{0}）"), ids.Count);
                    if (ids.Count == 0)
                        title += "    " + PerkPresets.PresetLabel("dsp_preset_preview_empty", "（这个预设是空的）");
                    _previewTitle.text = title;
                }
                if (ids.Count == 0) return;

                float availW = BoxW - Pad * 2f - 16f;
                int perRow = Mathf.Max(1, (int)Mathf.Floor((availW + IconGap) / (IconCell + IconGap)));
                int maxIcons = Mathf.Min(ids.Count, perRow * 2);
                for (int i = 0; i < maxIcons; i++)
                {
                    int col = i % perRow, rowI = i / perRow;
                    float x = 8f + col * (IconCell + IconGap);
                    float y = -(28f + rowI * (IconCell + IconGap));

                    StartingPerk def = null;
                    try { def = PerkDefs.Find(ids[i]); } catch { }

                    var cellRt = MakeRect("prev" + i, _previewRow, new Vector2(x, y), new Vector2(IconCell, IconCell));
                    _previewObjs.Add(cellRt.gameObject);
                    var bg = MakeSolidIn(cellRt, "bg", new Color(1f, 1f, 1f, 0.12f),
                                         Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, true);
                    _previewObjs.Add(bg.gameObject);

                    Sprite sp = null;
                    try { if (def != null) sp = StartingPerkIconLoader.GetIcon(def); } catch { }
                    if (sp != null)
                    {
                        var iconGo = new GameObject("icon");
                        var irt = iconGo.AddComponent<RectTransform>();
                        irt.SetParent(cellRt, false);
                        irt.anchorMin = new Vector2(0.5f, 0.5f);
                        irt.anchorMax = new Vector2(0.5f, 0.5f);
                        irt.pivot = new Vector2(0.5f, 0.5f);
                        irt.anchoredPosition = Vector2.zero;
                        irt.sizeDelta = new Vector2(IconCell - 6f, IconCell - 6f);
                        var img = iconGo.AddComponent<Image>();
                        img.sprite = sp;
                        img.raycastTarget = false;
                        img.color = ColorFor(def);
                        _previewObjs.Add(iconGo);
                    }

                    var hoverDef = def;
                    var hoverCellPos = new Vector2(x, y);   // 当场捕获这一格的布局坐标（见 ShowTip 里的说明）
                    try
                    {
                        var trig = cellRt.gameObject.AddComponent<UnityEngine.EventSystems.EventTrigger>();
                        var enter = new UnityEngine.EventSystems.EventTrigger.Entry
                        { eventID = UnityEngine.EventSystems.EventTriggerType.PointerEnter };
                        enter.callback.AddListener(delegate { ShowTip(hoverDef, hoverCellPos); });
                        trig.triggers.Add(enter);
                        var exit = new UnityEngine.EventSystems.EventTrigger.Entry
                        { eventID = UnityEngine.EventSystems.EventTriggerType.PointerExit };
                        exit.callback.AddListener(delegate { HideTip(); });
                        trig.triggers.Add(exit);
                    }
                    catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：图标悬停挂不上 " + e.Message); }
                }

                if (ids.Count > maxIcons && _previewTitle != null)
                {
                    _previewTitle.text += "    " + string.Format(
                        PerkPresets.PresetLabel("dsp_preset_preview_more", "+{0} 个"), ids.Count - maxIcons);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：刷新预览失败 " + e.Message); }
        }

        // ---------------------------------------------------------------- 悬停说明

        private static void EnsureTip()
        {
            if (_tip != null && _tip.gameObject != null) return;
            try
            {
                // ⚠ 必须挂在窗口框 _box 里、锚点居中：下面用 _box.InverseTransformPoint 算坐标，
                //   如果挂在整屏 _root 上（左上锚点），算出来的盒内坐标就被当成屏幕坐标 → 说明框跑到左上角（owner 报的 bug）。
                _tip = MakeRect("tip", _box, Vector2.zero, new Vector2(TipW, 120f));
                _tip.anchorMin = new Vector2(0.5f, 0.5f);
                _tip.anchorMax = new Vector2(0.5f, 0.5f);
                _tip.pivot = new Vector2(0.5f, 0.5f);
                var bg = _tip.gameObject.AddComponent<Image>();
                bg.sprite = WhiteSprite();
                bg.color = new Color(0.07f, 0.06f, 0.10f, 0.97f);
                bg.raycastTarget = false;

                var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
                var textTpl = frame != null ? frame.instruction : null;
                _tipText = MakeTextIn(_tip, textTpl, "tipText", new Vector2(10f, -8f),
                                      new Vector2(TipW - 20f, 200f), 16f, TextAlignmentOptions.TopLeft, "");
                _tip.gameObject.SetActive(false);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：说明框建不出来 " + e.Message); }
        }

        private static void ShowTip(StartingPerk def, Vector2 cellPos)
        {
            try
            {
                if (def == null) return;
                EnsureTip();
                if (_tip == null || _tipText == null) return;

                string name = null, desc = null;
                try { name = def.GetLocalizedDisplayName(); } catch { }
                try { desc = def.GetLocalizedDescription(); } catch { }
                if (string.IsNullOrEmpty(name)) name = def.id;
                string cost = def.cost > 0 ? ("-" + def.cost) : (def.cost < 0 ? ("+" + (-def.cost)) : "0");
                _tipText.text = "<b>" + name + "</b>    " + cost + "\n" + (desc ?? "");
                _tipText.ForceMeshUpdate();

                int lines = 1;
                try { lines += _tipText.textInfo.lineCount; } catch { lines += 3; }
                float h = Mathf.Clamp(18f + lines * 18f, 60f, 240f);
                _tip.sizeDelta = new Vector2(TipW, h);
                var trt = _tipText.GetComponent<RectTransform>();
                if (trt != null) trt.sizeDelta = new Vector2(TipW - 20f, h - 14f);

                _tip.SetAsLastSibling();
                _tip.gameObject.SetActive(true);

                // 贴着图标正上方显示（盒内坐标，原点=窗口中心），越界就往里挤。
                //
                // ⚠ 2026-11-20 玩家报「说明框位置取决于上一次悬停的图标，不是当前这个」：
                //   原来是 `_box.InverseTransformPoint(cell.position)` 拿**世界坐标**反算。
                //   图标是每次 `RefreshPreview()` 现造的，世界坐标要靠 RectTransform 变换链落定，
                //   刚造出来/刚重建的那一帧取到的值并不可靠，于是说明框会停在上一次算出的位置。
                //   现在改成**只依赖布局参数**的确定性算法（不碰世界坐标、不碰 RectTransform 变换）：
                //     _box       锚点/轴心都在正中 → 盒内原点 = 窗口中心
                //     _previewRow 左上锚点、anchoredPosition=(Pad, prevY)
                //     cell        左上锚点、anchoredPosition=(x, y)（RefreshPreview 里算好的格子坐标）
                //   cellPos 由挂悬停回调时**当场捕获**这一次的格子坐标传入，不再回读任何控件，
                //   所以不管当前悬停的是哪一个图标，算出来的永远是它自己的位置。
                Vector2 rowPos = _previewRow != null ? _previewRow.anchoredPosition : new Vector2(Pad, 0f);
                float rowLeft = -BoxW / 2f + rowPos.x;      // 预览区左上角（盒内，中心原点）
                float rowTop = BoxH / 2f + rowPos.y;
                float iconCx = rowLeft + cellPos.x + IconCell / 2f;
                float iconCy = rowTop + cellPos.y - IconCell / 2f;

                float x = iconCx;
                float y = iconCy + IconCell / 2f + h / 2f + 6f;
                float maxX = BoxW / 2f - TipW / 2f - 6f;
                float maxY = BoxH / 2f - h / 2f - 6f;
                x = Mathf.Clamp(x, -maxX, maxX);
                y = Mathf.Clamp(y, -maxY, maxY);
                _tip.anchoredPosition = new Vector2(x, y);
                if (!_loggedTipOnce)
                {
                    _loggedTipOnce = true;
                    DiagSwitch.Log(Plugin.LogTag + " 开局预设：说明框 pos=(" + x.ToString("0") + "," + y.ToString("0")
                              + ") 图标格=(" + cellPos.x.ToString("0") + "," + cellPos.y.ToString("0") + ") h=" + h.ToString("0")
                              + "（这条只打一次）");
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：显示说明失败 " + e.Message); }
        }

        private static void HideTip()
        {
            try { if (_tip != null && _tip.gameObject != null) _tip.gameObject.SetActive(false); } catch { }
        }

        /// <summary>图标染色：正面绿 / 负面红 / 中性橙，和选特质界面一致。</summary>
        private static Color ColorFor(StartingPerk def)
        {
            try
            {
                var ui = PerkUIController.Instance;
                if (ui != null)
                {
                    if (def != null && def.type == StartingPerk.StartingPerkType.POSITIVE) return ui.green;
                    if (def != null && def.type == StartingPerk.StartingPerkType.NEGATIVE) return ui.red;
                    return ui.orange;
                }
            }
            catch { }
            return Color.white;
        }


        private static void TurnPage(int delta)
        {
            _page += delta;
            if (_page < 1) _page = PageCount;
            if (_page > PageCount) _page = 1;
            Refresh();
            DiagSwitch.Log(Plugin.LogTag + " 开局预设：翻到第 " + _page + "/" + PageCount + " 页");
        }

        internal static void Refresh()
        {
            try
            {
                for (int i = 0; i < PageSize; i++)
                {
                    int slot = SlotOfRow(i);
                    if (_rowNums[i] != null) _rowNums[i].text = PerkPresets.NumberOf(slot);
                    if (_rowNames[i] != null) _rowNames[i].text = PerkPresets.RowNameText(slot);
                    if (_rowCounts[i] != null) _rowCounts[i].text = PerkPresets.RowCountText(slot);
                }
                if (_pageText != null) _pageText.text = _page + "/" + PageCount;

                UpdateHighlight();
                RefreshPreview();
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 开局预设：刷新窗口失败 " + e.Message); }
        }
    }
}
