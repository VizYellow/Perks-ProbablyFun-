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

        /// <summary>还有没同步成功的语言（等下一帧再试）。</summary>
        internal static bool Pending { get; private set; }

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

        /// <summary>幂等：语言没变就直接返回（只是两次短字符串比较）。</summary>
        internal static void EnsureSynced()
        {
            if (_inHook) return;
            _inHook = true;
            try
            {
                string code = CurrentLocale;
                if (string.IsNullOrEmpty(code)) { Pending = true; return; }
                if (!LocReady()) { Pending = true; return; }      // 本地化没就绪：什么都别碰，等下一次
                if (code == _syncedLocale) { Pending = false; return; }

                if (Apply(code))
                {
                    Pending = false;
                    _errorCount = 0;
                    _warnedLocale = null;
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
                        Debug.Log(Plugin.LogTag + " 水质文本同步：本地化表暂时不可用（多半是别的 mod 在换表），"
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
                    Debug.Log(Plugin.LogTag + " 水质文本同步失败（会自动重试）: " + e.Message);
                }
            }
            finally
            {
                _inHook = false;
            }
        }

        private static int _errorCount;
        private static string _warnedLocale;

        /// <summary>按 key 限流：同一 key 只打一次日志（口径同 EnsureSynced 里的 `_warnedLocale`）。</summary>
        private static void WarnOnce(string key, string message)
        {
            if (_warnedLocale == key) return;
            _warnedLocale = key;
            Debug.Log(Plugin.LogTag + " " + message);
        }

        /// <summary>每语言「上次成功取到的那 6 条文本」。本地化表被别的 mod 换坏时用它顶上。</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string[]> Cache =
            new System.Collections.Generic.Dictionary<string, string[]>();

        /// <summary>
        /// 这条文本是不是「英文兜底」（#82 第二版，2026-11-30）。
        ///
        /// 第一版用「全 ASCII ⇒ 当英文兜底」，0.9.798 上线后误伤两类语言、把日志刷爆：
        ///   · 英语变体（`en-US` / `en-GB`…）：第一版只对精确的 "en" 短路 → 变体进不了短路，
        ///     英文文本当然全是 ASCII → 判成兜底 → `Apply` 永远返回 false → `Pending` 恒 true
        ///     → `WaterLocaleTicker` 每 ~0.5 秒重试并打一条日志。
        ///   · 纯 ASCII 译名的语言（德语 `Reines Wasser` / `Basiswasser` 这类）：同样被误判，
        ///     那 6 个静态字段永远不写 + 同样刷屏。
        ///
        /// 现在的判据跟「是不是 ASCII」彻底脱钩：
        ///   ① 语言码以 `en` 开头（`en` / `en-US` / `en-GB`…）→ 直接放行，英文本来就该是英文；
        ///   ② 否则与**英文表** `Cache["en"]` 逐条 `string.Equals` 比对，**全部相同**才算英文兜底；
        ///   ③ `Cache["en"]` 不存在（英文从没同步成功过）→ **放行**：
        ///      宁可把一个可能是英文的文本写进去，也不要卡死在这儿永远不写。
        /// </summary>
        private static bool LooksLikeEnglishFallback(string code, string[] texts)
        {
            try
            {
                if (IsEnglish(code)) return true;
                if (texts == null || texts.Length == 0) return false;

                string[] en;
                if (!Cache.TryGetValue("en", out en) || en == null) return true;   // 没有对照 → 放行

                int n = Math.Min(texts.Length, en.Length);
                if (n <= 0) return true;
                for (int i = 0; i < n; i++)
                {
                    if (!string.Equals(texts[i], en[i], StringComparison.Ordinal)) return true; // 有条不同 ⇒ 不是兜底
                }
                return false;                          // 六条字面完全等于英文表 ⇒ 英文兜底
            }
            catch { return true; }                     // 判不了就当没问题，别卡住同步
        }

        /// <summary>语言码是否英文族（`en` / `en-US` / `en-GB` / `en_US`…）。</summary>
        private static bool IsEnglish(string code)
        {
            return code != null && code.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>把六个纯度文本按当前语言取齐再写；任何一条取不到就整轮放弃（返回 false）。</summary>
        private static bool Apply(string code)
        {
            if (!LocReady()) return false;      // 未就绪时连读都不要读（碰脆弱的静态字段会永久损坏类型初始化）

            // ---------------------------------------------------------------- #82 语言闸（2026-11-30）
            // 玩家报「光谱仪里原版成分变英文」：只要同步那一刻表停在英文，我们就把英文写死进
            // WaterFeatureHelper.*_DISPLAY + 共享 ItemCondition，之后 _syncedLocale 已置位、ticker 不再重试
            // ⇒ 中文环境永久英文。LocReady() 只判「取不到/等于键名」，挡不住「取到的是英文兜底」。
            // 两道闸：①code 必须仍等于当前语言；②非英文时探测文本不能是英文兜底。
            // 不满足就整轮放弃（返回 false）⇒ EnsureSynced 会把 Pending 置回 true，ticker 继续重试。
            try
            {
                string now = LocHelper.GetCurrentLocaleCode();
                if (!string.IsNullOrEmpty(now) && !string.Equals(now, code, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log(Plugin.LogTag + " 水质文本同步：语言已变（" + code + " → " + now + "），本轮放弃、稍后重试");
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
                Debug.Log(Plugin.LogTag + " 水质文本同步：本地化表暂不可用，改用上次成功缓存；locale=" + code);
            }

            // ② 非英文语言：文本必须「不是英文兜底」，否则不写、保持 Pending 让 ticker 重试
            if (!LooksLikeEnglishFallback(code, texts))
            {
                // 这条日志按 locale 只打一次（ticker 每 ~0.5 秒重试一次，每轮都打会把日志刷爆）
                WarnOnce("fallback:" + code, "水质文本同步：locale=" + code + " 取到的是英文兜底文本，"
                                             + "本轮不写、稍后重试（避免把英文写死）");
                return false;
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

            _syncedLocale = code;
            _texts = texts;
            Cache[code] = texts;
            // 英文表是 #82 语言闸的对照基准：英文族同步成功时补记一份 "en"，任何语言同步成功后
            // 用它的 6 条作为「英文兜底长什么样」的样本（同一台机器上表只有一份，值是一样的）。
            if (IsEnglish(code))
            {
                Cache["en"] = texts;
            }
            else if (!Cache.ContainsKey("en"))
            {
                Cache["en"] = texts;
            }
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
                            Debug.LogWarning(Plugin.LogTag + " 水质文本同步：第 " + i + " 条取到的是 key 本身（'"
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
                Debug.Log(Plugin.LogTag + " 水质文本同步: locale=" + code
                          + " os=" + Application.systemLanguage
                          + " pure='" + texts[0] + "'");
            }
            else
            {
                Debug.Log(Plugin.LogTag + " 水质文本跟着语言切换重新同步: locale=" + code);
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
                    Debug.Log(Plugin.LogTag + " 水质文本：修复被写成 key 的物品 " + fixedCount + " 件（" + reason + "）");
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
                        Debug.LogWarning(Plugin.LogTag + " 水质文案：找不到 WaterFeatureHelper 的入口方法，下次再试");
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
                    Debug.Log(Plugin.LogTag + " 水质文案：入口补丁已挂上（" + reason + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 水质文案：挂入口补丁失败（下次再试）" + e.Message);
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
