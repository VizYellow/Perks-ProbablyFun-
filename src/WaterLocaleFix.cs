using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 修原版 bug：水质文本被"启动时那一次"的语言缓存死，导致水卖不掉。
    ///
    /// 反编译核对（_dump\game\_global）：
    ///   · `WaterFeatureHelper.cs:5-17` —— 六个纯度文本是 **static 字段**，
    ///     类型初始化时用 `LocHelper.GetLocalizedMechanic("mech_condition_pure_water")` 之类只取一次。
    ///   · `ItemConditionList.cs:39-47` —— `conditionWaterPurity` 是 6 个**共享** ItemCondition，
    ///     也是在类型初始化时建好（`display` 和 `identifier` 都是那一刻的语言文本）。
    ///   · 但运行时判定用的是"**现取**"的文本：
    ///       `WaterFeatureHelper.cs:315 GetCurrentWaterDisplay()` → `GetWaterDisplayName(customValue)`
    ///       → `LocHelper.GetLocalizedMechanic(...)`（每次调用都重新查当前语言），
    ///     然后跟**缓存**的静态常量做字符串相等比较：
    ///       `WaterFeatureHelper.cs:512-558`、`SecData.cs:719-744`、`ShowcaseHelper.cs:498`、`ItemFeature.cs:607`。
    ///   · `LocHelper.cs:299-327 DetectPlayerLocale()` 的兜底顺序是
    ///     存档 locale → Steam 游戏语言 → **`Application.systemLanguage`（操作系统语言）** → en。
    ///
    /// 所以：系统语言 ≠ 游戏内语言（例如波兰语 Windows 上玩英文）时，
    /// 静态字段抓到的是波兰语、后取到的是英语（或反过来），字符串一对就不等 →
    /// 纯度判定永远走"不认识的水"分支 → 水质对话/收购全部失效，水卖不出去。
    /// 玩家反馈原文："it switches the water quality to polish, which prevents water from being sold"。
    ///
    /// 修法：语言一旦确定（以及之后每次切换），就把这两处缓存
    /// （`WaterFeatureHelper` 的 6 个静态字段 + `ItemConditionList.conditionWaterPurity`
    /// 里 6 个共享 condition 的 display/identifier）**原地重新按当前语言赋值**。
    /// 因为 condition 是共享对象，读档里已经存下来的水质特征也会跟着一起被修正，不需要扫物品。
    ///
    /// 这是原版 bug 的通用兜底，不依赖任何特质，始终生效。
    ///
    /// ⚠ 和「农业扩展 / Agri Expansion」这类**会重建 Unity 本地化表**的 mod 共存时：
    /// 它们换表的那一帧，`LocHelper.GetLocalizedMechanic` 会抛
    /// `Attempting to use an invalid operation handle`（本地化表句柄失效）。
    /// 关键点：**这一帧失败不能当成永久失败** —— 一失败就把这套兜底关掉，水质文本就永远
    /// 停在错误语言（玩家反馈"第一次同步失败就出 bug，后面再多次也没差"）。
    /// 所以现在的做法：
    ///   · `Apply` 先**把所有文本都取齐**，任何一个失败就整轮放弃（绝不写半套）；
    ///   · 失败不熔断，交给 `WaterLocaleTicker` **下一帧继续重试**（表换完就好了）；
    ///   · 日志限流：同一个 locale 只报一次。
    /// </summary>
    internal static class WaterLocaleFix
    {
        /// <summary>顺序必须与 ItemConditionList.conditionWaterPurity / WaterFeatureHelper.WATER_DISPLAY 一致。</summary>
        private static readonly string[] Keys =
        {
            "mech_condition_pure_water",
            "mech_condition_high_quality_water",
            "mech_condition_basewater",
            "mech_condition_ghostwater",
            "mech_condition_rustwater",
            "mech_condition_gutterflow",
        };

        private static string _syncedLocale;
        private static string _syncedSource;
        private static bool _inHook;
        private static bool _loggedOnce;
        private static string[] _texts = new string[6];

        internal static string CurrentLocale
        {
            get
            {
                try { return LocHelper.GetCurrentLocaleCode(); }
                catch { return null; }
            }
        }

        /// <summary>
        /// 当前语言是**从哪一档**定下来的 —— 只用来判「要不要再同步一次」，不参与写值。
        ///
        /// 原版 `DetectPlayerLocale()`（`LocHelper.cs:299-327`）的兜底顺序是
        /// 存档 locale → Steam 游戏语言 → `Application.systemLanguage` → en。
        /// 启动早期前两档可能还没就位，于是先落到「系统语言 / en」，等存档和 Steam 语言读出来再往下落。
        /// 如果两个时刻的 code 撞成同一个串（英文档最容易），只比 code 就会以为「已同步」而永不重写 ——
        /// 「光谱仪里原版成分变英文」就是踩在这儿。所以把能看到的几档**现状**拼成一个来源指纹一起比，
        /// 指纹一变就再同步一次。
        ///
        /// 只用两个够得着的信号：存档里记的起始语言（`PlayerStore.startLocale`，`PlayerStore.cs:633`，
        /// 开局时由 `LocHelper.GetCurrentLocaleCode()` 写入 :826）+ 操作系统语言。
        /// Steam 那一档不取：本工程没引用 Steamworks 程序集，为一行「来源指纹」去加程序集引用不值得
        /// （Steam 语言和存档 locale 在正常启动后是同步的）。全部只读，取不到就退化成空串。
        /// </summary>
        private static string LocaleSource()
        {
            string saved = "";
            try
            {
                var store = PlayerStore.Instance;
                if (store != null) saved = store.startLocale;
            }
            catch { }
            string sys = "";
            try { sys = Application.systemLanguage.ToString(); } catch { }
            return (saved ?? "") + "|" + (sys ?? "");
        }

        /// <summary>还有没同步成功的语言（等下一帧再试）。</summary>
        internal static bool Pending { get; private set; }

        /// <summary>
        /// 已经成功写进去的那个 locale（`Apply` 成功时更新）。
        /// ⚠ 2026-12-02 审计：目前**没有调用方**，是留给排查用的只读探针
        /// （例如在 `/dsp_diag` 面板或临时日志里读一眼）。不要据此判断同步状态 ——
        /// 真正的判据是 `Pending` 与 `_syncedSource`。
        /// </summary>
        internal static string SyncedLocale => _syncedLocale;

        /// <summary>
        /// 心跳入口（`WaterLocaleTicker` 每 30 帧调一次）。
        ///
        /// 为什么不能只靠 `Pending`：`Pending` 是**被动**置位的 —— 只有在有人调
        /// `LocHelper.GetCurrentLocaleCode()`（`LocaleCodePatch`）、开门、读档时才亮。
        /// 玩家**在游戏设置里改语言**时，游戏不一定会再调那个函数（`EmporiumEntry.ChangeLanguage`
        /// 走的是 `LocHelper.SetLocale` 协程，里面只写 `LocalizationSettings.SelectedLocale`），
        /// 于是 `Pending` 一直是 false、ticker 直接 return ⇒ 水质文本停在启动时那一次
        /// （2026-12-01 工坊玩家 Dog 第 4 次报：「按系统区域语言而不是游戏内设置」）。
        ///
        /// 所以这里在 `Pending == false` 时也**主动比一次**：当前 locale 和已同步的不一样就补一轮。
        /// 成本只是每 30 帧一次 `LocHelper.GetCurrentLocaleCode()` + 一次字符串比较。
        /// </summary>
        internal static void Poll()
        {
            try
            {
                if (!Pending)
                {
                    string code = CurrentLocale;
                    if (string.IsNullOrEmpty(code)) return;
                    if (code == _syncedLocale) return;
                    // 语言被换掉了（游戏内设置 / 别的 mod 换表）：登记待办，下面走正常同步。
                    Pending = true;
                    DiagSwitch.Log(Plugin.LogTag + " 水质文本：检测到语言变化（" + (_syncedLocale ?? "未定")
                              + " → " + code + "），重新同步");
                }
                EnsureSynced();
            }
            catch { }
        }

        /// <summary>
        /// 只登记「等会儿要同步一次」，**什么都不做**。
        ///
        /// 为什么需要它：语言变化时是**别的 mod 在自己的协程里**调 `LocHelper.GetCurrentLocaleCode`
        /// （日志里是 `AgriExpansion.&lt;AfterChange&gt;MoveNext()`），如果我们在那个 Postfix 里直接
        /// 去查本地化文本，一旦抛异常就会**把对方的协程打断** —— 农业扩展的本地化第一次同步失败就
        /// 再也没恢复，玩家看到的就是"第一次失败就出 bug，后面多少次也没差"。
        /// 所以 patch 里只置一个标记，真正的同步交给 `WaterLocaleTicker` 在下一帧做。
        /// </summary>
        internal static void RequestSync()
        {
            Pending = true;
        }

        /// <summary>
        /// 本地化「真的能用了吗」的探测。
        ///
        /// 为什么必须有：`WaterFeatureHelper` / `ItemConditionList` 的**静态构造**里就调
        /// `LocHelper.GetLocalizedMechanic(...)`。模组加载阶段本地化还没就绪，这时只要碰一下这两个类型，
        /// 它们的 cctor 就会抛 `invalid operation handle` —— 而 C# 会把**类型初始化失败永久缓存**，
        /// 于是整局游戏里 `ItemConditionList` / `WaterFeatureHelper` 全都不可用（不只是我们的水质文案）。
        /// 所以先用一个「不依赖任何脆弱类型」的探测：直接查一条 mechanic 文案，成功才算就绪。
        /// </summary>
        private static bool LocReady()
        {
            if (_locReady) return true;
            try
            {
                string probeKey = Keys[2];                      // mech_condition_basewater
                string v = LocHelper.GetLocalizedMechanic(probeKey);
                if (!Loc.Missing(v, probeKey)) { _locReady = true; return true; }
            }
            catch { }
            return false;
        }

        private static bool _locReady;

        /// <summary>启动时只登记「欠一次同步」，绝不在本地化就绪前碰脆弱类型。</summary>
        internal static void MarkPending() { Pending = true; }

        /// <summary>
        /// 幂等：语言没变就直接返回（只是两次短字符串比较）。
        ///
        /// 「语言」的判据是 **code + 语言来源**（`LocaleSource`）两段。只看 code 是不够的：
        /// 原版 `DetectPlayerLocale()` 的兜底顺序是 存档 → Steam → `Application.systemLanguage` → en
        /// （`LocHelper.cs:299-327`），启动早期可能先落到「系统语言/en」这一档，等存档和 Steam 语言
        /// 就位再落到真正那一档。两个时刻的 code 有可能撞成同一个串（尤其英文档），
        /// 只比 code 就会认为「已经同步过」而永远不再写 —— 这正是「光谱仪成分变英文」的成因。
        /// 把来源一起比，来源一变就再同步一次，错误的那一次自然被覆盖。
        /// </summary>
        internal static void EnsureSynced()
        {
            if (_inHook) return;
            _inHook = true;
            try
            {
                string code = CurrentLocale;
                if (string.IsNullOrEmpty(code)) { Pending = true; return; }
                if (!LocReady()) { Pending = true; return; }      // 本地化没就绪：什么都别碰，等下一次
                string source = LocaleSource();
                if (code == _syncedLocale && source == _syncedSource) { Pending = false; return; }

                if (Apply(code))
                {
                    Pending = false;
                    _errorCount = 0;
                    _warnedLocale = null;
                    _syncedSource = source;
                }
                else
                {
                    // 本地化表正在被别的 mod 重建（句柄失效）→ 标记待办，下一帧再试。
                    // 绝不在这里放弃：一放弃水质文本就永远停在错的语言。
                    Pending = true;
                    _errorCount++;
                    if (_warnedLocale != code)
                    {
                        _warnedLocale = code;
                        DiagSwitch.Log(Plugin.LogTag + " 水质文本同步：本地化表暂时不可用（多半是别的 mod 在换表），"
                                  + "稍后自动重试；locale=" + code);
                    }
                }
            }
            catch (Exception e)
            {
                Pending = true;
                _errorCount++;
                if (_warnedLocale != "?" + e.Message)
                {
                    _warnedLocale = "?" + e.Message;
                    DiagSwitch.Log(Plugin.LogTag + " 水质文本同步失败（会自动重试）: " + e.Message);
                }
            }
            finally
            {
                _inHook = false;
            }
        }

        private static int _errorCount;
        private static string _warnedLocale;

        /// <summary>每语言「上次成功取到的那 6 条文本」。本地化表被别的 mod 换坏时用它顶上。</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string[]> Cache =
            new System.Collections.Generic.Dictionary<string, string[]>();

        /// <summary>把六个纯度文本按当前语言取齐再写；任何一条取不到就整轮放弃（返回 false）。</summary>
        private static bool Apply(string code)
        {
            if (!LocReady()) return false;      // 未就绪时连读都不要读（碰脆弱的静态字段会永久损坏类型初始化）

            // ---------------------------------------------------------- 写前时机闸（2026-11-30，取代原 #82 兜底闸）
            // 玩家报「光谱仪里原版成分变英文」的真实链条是：
            //   同步那一刻语言还没定 → 取到英文 → 写进静态字段 → 成功 → **从此不再重新同步** → 永久英文。
            // 致命的从来不是「这一轮取到了英文」，而是「这一轮之后没有回头路」。
            // 所以这里只守时机：code 必须仍等于当下语言，变了就整轮放弃、让 ticker 带新 code 重来；
            // 写入成功后也不再把这个语言永久锁死（见下面 _syncedLocale / _applied 的说明）。
            // 曾经在这里加的「猜这 6 条是不是英文兜底」判据已删除：那是给一次写坏做事后识别，
            // 判据本身在语言边界上必然出错（英语变体 / 纯 ASCII 译名全被误伤、刷屏）。
            try
            {
                string now = LocHelper.GetCurrentLocaleCode();
                if (!string.IsNullOrEmpty(now) && !string.Equals(now, code, StringComparison.OrdinalIgnoreCase))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 水质文本同步：语言已变（" + code + " → " + now + "），本轮放弃、稍后重试");
                    return false;
                }
            }
            catch { }

            string[] texts = ReadFromGame();
            if (texts == null)
            {
                // 表还没好 / 句柄失效（别的 mod 正在重建 Unity 本地化表）。
                // 这个语言以前成功取到过就直接用缓存顶上 —— 玩家反馈的
                // 「第一次同步失败就再也修不好」就是死在这里。
                if (!Cache.TryGetValue(code, out texts)) return false;
                DiagSwitch.Log(Plugin.LogTag + " 水质文本同步：本地化表暂不可用，改用上次成功缓存；locale=" + code);
            }

            WaterFeatureHelper.PURE_WATER_DISPLAY = texts[0];
            WaterFeatureHelper.HIGH_QUALITY_WATER_DISPLAY = texts[1];
            WaterFeatureHelper.BASE_WATER_DISPLAY = texts[2];
            WaterFeatureHelper.GHOSTWATER_DISPLAY = texts[3];
            WaterFeatureHelper.RUST_WATER_DISPLAY = texts[4];
            WaterFeatureHelper.GUTTERFLOW_WATER_DISPLAY = texts[5];
            WaterFeatureHelper.WATER_DISPLAY = new[]
            {
                texts[0], texts[1], texts[2], texts[3], texts[4], texts[5],
            };

            // 共享 condition 原地改（读档里引用的就是这几个对象，改完全局一致）
            var shared = ItemConditionList.conditionWaterPurity;
            if (shared != null)
            {
                for (int i = 0; i < shared.Count && i < texts.Length; i++)
                {
                    var condition = shared[i];
                    if (condition == null) continue;
                    condition.display = texts[i];
                    condition.identifier = texts[i];
                }
            }

            // 「这个语言已经写对了」—— 只是省掉重复写入，**不阻止重新同步**：
            // 语言一变（EnsureSynced 里 code != _syncedLocale）或语言来源被改（下文 LocaleSource）
            // 都会再走一遍，所以踩在错误语言上的那一次不会被永久缓存。
            _syncedLocale = code;
            _texts = texts;
            Cache[code] = texts;
            LogApplied(code, texts);

            return true;
        }

        /// <summary>
        /// 从游戏里取那 6 条文本；任何一条「取不到」就返回 null（整轮放弃，绝不写半套）。
        ///
        /// ⚠ 事故复盘（0.9.329，玩家 menghengli97）：`LocHelper.GetLocalizedMechanic` 在
        /// 「本地化表还没就绪」或「这个 key 不存在」时**返回 key 本身**，不是空串。
        /// 旧代码只判 `IsNullOrEmpty`，于是把 `mech_condition_pure_water` 这类 key 当成译文，
        /// 写进了 `WaterFeatureHelper.*_DISPLAY` 和共享 `ItemCondition.display/identifier`，
        /// 还把这一轮缓存成「同步成功」——结果中文游戏里水的标签全变成英文 key，水卖不出去。
        ///
        /// 现在两道保险：
        ///   1. 优先读 `WaterFeatureHelper.WATER_DISPLAY_LOCALIZED`（LocalizedLines 的索引器 =
        ///      `LocHelper.GetLocalized("Mechanic", key)`，和游戏判定水质用的是同一个来源）；
        ///   2. 无论从哪儿读，都过一遍 `Loc.Missing()`：空 / 等于 key / 长得像 key → 当失败，返回 null，
        ///      交给 `WaterLocaleTicker` 下一帧重试（表就绪后自然成功）。
        /// </summary>
        private static string[] ReadFromGame()
        {
            var texts = new string[Keys.Length];

            // 首选：**逐条直接查**（只经过 LocHelper，不碰 WaterFeatureHelper 的静态字段）
            {
                bool ok = true;
                for (int i = 0; i < Keys.Length; i++)
                {
                    string v = Loc.MechanicOrNull(Keys[i]);
                    if (v == null) { ok = false; break; }
                    texts[i] = v;
                }
                if (ok) return texts;
            }

            // 次选：游戏自己判定时用的那组本地化行（同样拒绝 key）
            try
            {
                var live = WaterFeatureHelper.WATER_DISPLAY_LOCALIZED;
                if (live != null && live.Count >= Keys.Length)
                {
                    for (int i = 0; i < Keys.Length; i++)
                    {
                        string v = live[i];
                        if (Loc.Missing(v, live.KeyAt(i)))
                        {
                            DiagSwitch.Warn(Plugin.LogTag + " 水质文本同步：第 " + i + " 条取到的是 key 本身（'"
                                             + v + "'），这一轮放弃、稍后重试");
                            return null;
                        }
                        texts[i] = v;
                    }
                    return texts;
                }
            }
            catch { /* 表没就绪会抛，走下面的兜底 */ }

            // 兜底：逐条查，同样拒绝 key
            for (int i = 0; i < Keys.Length; i++)
            {
                string v = Loc.MechanicOrNull(Keys[i]);
                if (v == null) return null;
                texts[i] = v;
            }
            return texts;
        }

        private static void LogApplied(string code, string[] texts)
        {
            if (!_loggedOnce)
            {
                _loggedOnce = true;
                DiagSwitch.Log(Plugin.LogTag + " 水质文本同步: locale=" + code
                          + " os=" + Application.systemLanguage
                          + " pure='" + texts[0] + "'");
            }
            else
            {
                DiagSwitch.Log(Plugin.LogTag + " 水质文本跟着语言切换重新同步: locale=" + code);
            }
        }

        // ------------------------------------------------- 修复已经被写坏的存档

        private static bool _repairedOnce;

        /// <summary>
        /// 0.9.329 那版事故会把 `mech_condition_*` 这种 key 写进物品的水质显示文本（存在存档里）。
        /// 代码修好只保证以后不再写坏，**已经坏掉的档**得把显示文本重算一次：
        /// 只挑「显示文本长得像 key」的液体容器，调用游戏自己的 `UpdateWaterFeature` 重算，
        /// 其余物品一律不碰（避免无谓地改动别人的价格/扫描状态）。
        /// </summary>
        internal static void RepairDamagedSaves(string reason)
        {
            if (_repairedOnce) return;
            if (_texts == null || string.IsNullOrEmpty(_texts[0])) return;   // 文本还没取齐，等下次
            _repairedOnce = true;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int fixedCount = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    try
                    {
                        if (!item.IsTag("LIQUID_CONTAINER_TAG")) continue;
                        var feature = WaterFeatureHelper.GetWaterFeature(item);
                        if (feature == null) continue;
                        string shown = feature.GetActualDisplay();
                        string shownPublic = feature.GetPublicDisplay();
                        bool bad = Loc.LooksLikeKey(shown) || Loc.LooksLikeKey(shownPublic);
                        if (!bad)
                        {
                            // 条件文本也可能被写坏
                            var cond = feature.realCondition;
                            if (cond != null && Loc.LooksLikeKey(cond.display)) bad = true;
                        }
                        if (!bad) continue;
                        WaterFeatureHelper.UpdateWaterFeature(item, feature.IsExposed());
                        fixedCount++;
                    }
                    catch { }
                }
                if (fixedCount > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 水质文本：修复被写成 key 的物品 " + fixedCount + " 件（" + reason + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 水质文本修复失败 " + e.Message); }
        }

        // ------------------------------------------------- 存档里那份 condition 副本

        /// <summary>
        /// ItemCondition 带 [ES3Serializable]，读档拿到的是复制品：
        /// 只改 conditionWaterPurity 里的共享对象治不到老存档，所以在这里按纯度身份重写成当前语言。
        /// </summary>
        private static void Normalize(ItemFeature feature)
        {
            if (feature == null || _texts == null || string.IsNullOrEmpty(_texts[0])) return;
            NormalizeCondition(feature.fakeCondition);
            NormalizeCondition(feature.realCondition);
        }

        private static void NormalizeCondition(ItemCondition condition)
        {
            if (condition == null) return;
            int index = IndexOf(condition);
            if (index < 0 || index >= _texts.Length) return;
            string text = _texts[index];
            if (string.IsNullOrEmpty(text)) return;
            if (!string.Equals(condition.display, text)) condition.display = text;
            if (!string.Equals(condition.identifier, text)) condition.identifier = text;
        }

        /// <summary>靠 modValue（纯度修正值）认身份，认不出再用 customValue 兜底。</summary>
        private static int IndexOf(ItemCondition condition)
        {
            switch (condition.modValue)
            {
                case 100: return 0;   // 纯净
                case 50: return 1;    // 优质
                case 0: return 2;     // 普通
                case -33: return 3;   // 幽灵水
                case -75: return 4;   // 锈水
                case -90: return 5;   // 阴沟水
            }
            switch (condition.customValue)
            {
                case 9990: return 0;
                case 9900: return 1;
                case 9800: return 2;
                case 9600: return 3;
                case 9000: return 4;
                case 3500: return 5;
            }
            return -1;
        }

        // ------------------------------------------------------------ 入口补丁

        /// <summary>
        /// 语言查询入口：**只登记待办**，绝不在别人的调用栈里做本地化查询
        /// （否则异常会把调用方协程打断，见 RequestSync 的说明）。
        /// </summary>
        [HarmonyPatch(typeof(LocHelper), nameof(LocHelper.GetCurrentLocaleCode))]
        internal static class LocaleCodePatch
        {
            private static void Postfix()
            {
                try { RequestSync(); } catch { }
            }
        }

        /// <summary>
        /// 纯度判定的入口：先把静态常量对齐当前语言，再修物品身上那份**存档里存下来的副本**
        /// （ItemCondition 是 [ES3Serializable]，读档拿到的是复制品，改共享列表治不到它）。
        ///
        /// ⚠ 这两处**不能用 [HarmonyPatch] 属性**：`WaterFeatureHelper` 的静态构造里有 7 次
        /// `LocHelper.GetLocalizedMechanic(...)`，而 ModLoader 在本 mod `Init` 之前就 `PatchAll`，
        /// 那时本地化还没就绪 → 抛 `Attempting to use an invalid operation handle` →
        /// **整个 PatchAll 失败、整个 mod 不加载**（2026-11-10 玩家反馈的 `running=False` 就是这么来的，
        /// 同一类问题先炸在 `IngotPurityHelper` 上）。所以改为读档/开门时懒挂。
        /// </summary>
        internal static class GetWaterFeaturePatch
        {
            private static bool _installed;

            internal static bool WaterLocalePatchesInstalled => _installed;

            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var m1 = AccessTools.Method(typeof(WaterFeatureHelper), "GetWaterFeature");
                    var m2 = AccessTools.Method(typeof(WaterFeatureHelper), "GetCurrentWaterDisplay");
                    if (m1 == null || m2 == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 水质文案：找不到 WaterFeatureHelper 的入口方法，下次再试");
                        return;
                    }
                    var harmony = new Harmony(Plugin.ModId + ".waterlocale");
                    harmony.Patch(m1, postfix: new HarmonyMethod(
                        typeof(GetWaterFeaturePatch).GetMethod(nameof(Postfix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    harmony.Patch(m2, postfix: new HarmonyMethod(
                        typeof(GetCurrentWaterDisplayPatch).GetMethod(nameof(Postfix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    _installed = true;
                    DiagSwitch.Log(Plugin.LogTag + " 水质文案：入口补丁已挂上（" + reason + "）");
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 水质文案：挂入口补丁失败（下次再试）" + e.Message);
                }
            }

            private static void Postfix(ItemFeature __result)
            {
                EnsureSynced();
                Normalize(__result);
            }
        }

        /// <summary>水质对话/收购判定的另一种入口（挂载由 GetWaterFeaturePatch.EnsureInstalled 一起做）。</summary>
        internal static class GetCurrentWaterDisplayPatch
        {
            private static void Postfix() => EnsureSynced();
        }
    }
}
