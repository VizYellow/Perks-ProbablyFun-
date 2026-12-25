using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 千千静听 / A Thousand Miles（纪念 2026/11/8 达成 1000 订阅）：**播放音乐时获得 5% 交易奖励**。
    ///
    /// 「在放音乐」的判定（已反编译核实）：`EmporiumEntry.Instance.cassettePlayer` 这台磁带机，
    /// 标签 `CASETTE_PLAYER_STATE_INT`：0 = 停止、1 = 播放中、2 = 暂停
    /// （`MachineCassettePlayer.cs:13/143-169/205-209`，播放时它调 `AudioManager.PlayMusic`）。
    ///
    /// 交易奖励的算法照抄本模组的「开门红」：在物品摆进客户区那一刻
    /// （`GameItem.OnAddedToClientArea`）给它挂一个 `TemporaryBuying` / `TemporarySelling` 特性，
    /// 数值走 `SetPreExposedValueMod(±百分比)` —— 和原版特质加价/让价是同一套东西。
    ///
    /// ⚠ 2026-11-13 玩家「小米智能收割机」报「千千静听有时无法生效」。原来的写法**只在物品进入客户区那一刻**
    /// 判一次音乐状态和顾客意图，而 `currentClientInstance` 可能还没来（blueprint 为 null 就直接 return）：
    ///   · 先把货摆好、再叫顾客 → 摆的时候没有顾客 → 一个奖励都没挂；
    ///   · 顾客已经站在柜台、再把磁带机打开 → 物品早摆好了 → 也不会补。
    /// 现在改成「三处触发、同一套幂等逻辑」：
    ///   ① `GameItem.OnAddedToClientArea`（摆上去那一瞬）；
    ///   ② `StoreClientInstance.CreateClientInstance`（顾客到场 → 客户区已有的货重算）；
    ///   ③ `MachineCassettePlayer.OnPlayButtonPressed`（开/暂停/恢复音乐 → 客户区整片重算）。
    /// 三者都走 `ApplyOne()`，重复调用只是重设同一个 `dspThousandMiles*` 特性，不会叠加。
    /// </summary>
    internal static class ThousandMiles
    {
        internal const int BonusPercent = 5;
        private const string StateTag = "CASETTE_PLAYER_STATE_INT";
        private const string FeatureBuy = "dspThousandMilesBuy";
        private const string FeatureSell = "dspThousandMilesSell";
        /// <summary>「未检测到音乐源」只提示一次（避免每件物品刷一行）。</summary>
        private static bool _loggedNoMusic;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkThousandMiles);

        /// <summary>
        /// 现在是不是在放音乐。判定放宽成「磁带机在放」**或**「全局音乐源在放」：
        ///   · 磁带机状态：0 停 / 1 放 / 2 暂停（`CASETTE_PLAYER_STATE_INT`）；
        ///   · 全局音乐源：`AudioManager.Instance.audioSourceMusic.isPlaying`。
        /// 原版里会调 `AudioManager.PlayMusic` 的只有磁带机（MachineCassettePlayer.cs:209），
        /// 所以不会误判成常驻；而任何第三方 mod（如「黑洞电台」）只要走这个通道放音，
        /// 千千静听的 5% 交易奖励也会跟着算进去（2026-11-20 玩家「我先跑路了」请求联动）。
        /// </summary>
        internal static bool MusicPlaying
        {
            get
            {
                try
                {
                    var entry = EmporiumEntry.Instance;
                    var machine = entry != null ? entry.cassettePlayer : null;
                    if (machine != null && machine.GetTagReadonly(StateTag).GetInt() == 1) return true;
                }
                catch { }

                try
                {
                    // 只读 mInstance，别触发 Instance 的懒建（场景没就绪时它内部会 GameObject.Find → NRE）。
                    if (!AudioManager.Exists) return false;
                    var src = AudioManager.Instance.audioSourceMusic;
                    if (src != null && src.isPlaying) return true;
                }
                catch { }

                // ⚠ 2026-11-28（owner：千千静听要兼容「Frequency Radio / Frequency TV」）：
                //   黑洞频率那两个 mod 的声音走**自己的 AudioSource**（网页台甚至走 SteamHTMLSurface），
                //   全仓 0 处 `audioSourceMusic`；而且开始播音前还会调 `OnStopButtonPressed` 把磁带机状态清零
                //   ⇒ 上面两条都 false ⇒ 特征被静默摘掉，玩家看到「放了歌也没有 +5%」。
                //   兜底：扫场景里「像音乐」的 AudioSource（循环、或 clip 够长、且不是近场点音效）。
                return AnyMusicSourcePlaying();
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class TradeBonusPatch
        {
            private static void Postfix(GameItem __instance) { ApplyOne(__instance, "摆上客户区"); }
        }

        /// <summary>
        /// 顾客到场：客户区里已经摆好的货按这位顾客的意图重算一次。
        ///
        /// ⚠ 必须挂在 `PlayerStore.GetNextClient()`（PlayerStore.cs:1331-1345）的 Postfix 上，**不能**挂
        /// `StoreClientInstance.CreateClientInstance`：后者只是工厂方法，`currentClientInstance` 是在
        /// `GetNextClient()` 里 `CreateClientInstance(...)` **返回之后**才赋值的（:1343），
        /// 在工厂的 Postfix 里读 `currentClientInstance` 还是 null（`CanNextClient` 也要求它为 null）
        /// → 整段重算直接 return。玩家 2026-11-13 复现「和空间站工程师交易稳定触发不了千千静听」：
        /// 材料早就摆在柜台上（那时没顾客），叫来工程师后又不重算 → 一次奖励都没挂上。
        /// 早晨那几位特殊客户（mob/sec/hitman/cartel/lou）走 `SetupWaitingClient(string)`，同样补一份。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class NextClientPatch
        {
            private static void Postfix() { RescanFront("叫下一位顾客"); }
        }

        /// <summary>早晨的特殊客户（`SetupWaitingClient` 里直接给 currentClientInstance 赋值）。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SetupWaitingClient))]
        internal static class WaitingClientPatch
        {
            private static void Postfix() { RescanFront("早晨客户到场"); }
        }

        // ---- 「音乐中」的场景级兜底（兼容第三方电台/电视 mod，2026-11-28） ----
        private static bool _scanResult;

        /// <summary>命中音源的日志去重（对象路径+clip），一次会话每种只打一行。</summary>
        private static System.Collections.Generic.HashSet<string> _hitLogged;

        /// <summary>「这是音乐」的关键词（A'：白名单优先，命中即算音乐）。</summary>
        private static readonly string[] MusicWords =
            { "theme", "music", "bgm", "radio", "station", "tv", "frequency" };

        /// <summary>「这是环境音」的关键词（A'：不含音乐词时命中即排除）。</summary>
        private static readonly string[] AmbientWords =
            { "ambience", "ambient", "vent", "fan", "loop", "step", "door", "hum" };

        /// <summary>忽略环境音的日志去重。</summary>
        private static System.Collections.Generic.HashSet<string> _ambientLogged;

        /// <summary>
        /// A'（owner 2026-11-27）：这段音频名字像不像**环境音**（是环境音就**不算音乐**）。
        /// 规则：
        ///   · 带音乐词（theme/music/bgm/radio/station/tv/frequency）⇒ **算音乐**（白名单优先，
        ///     `collection_theme_loop` / `workroom_theme_loop` 这种带 loop 也要能命中）；
        ///   · 否则带环境音词（ambience/ambient/vent/fan/loop/step/door/hum）⇒ 不算音乐；
        ///   · 两边都没有（未知名）⇒ 保持原来的宽松口径（算音乐，避免误杀第三方电台）。
        /// 依据：`pcexpansion` 的 `RoomAudioRuntime.cs:142-143` 把 `music` 与 `ambience` 两组都设
        /// `loop = true`，环境音 clip 叫 `workroom_loop` / `ventilation_loop` / `fan_loop`
        /// （音量默认 RoomAmbienceVolume 35%），天然满足 isPlaying+loop+vol&gt;0.01 ⇒ 被误判成音乐。
        /// </summary>
        internal static bool LooksLikeAmbience(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return false;
            string s = rawName.ToLowerInvariant();
            for (int i = 0; i < MusicWords.Length; i++) if (s.Contains(MusicWords[i])) return false;   // 白名单优先
            for (int i = 0; i < AmbientWords.Length; i++) if (s.Contains(AmbientWords[i])) return true;
            return false;
        }
        private static float _scanAt = -999f;

        /// <summary>
        /// 场景里有没有「像音乐」的 AudioSource 在播。
        /// 判据（宁严不松，避免把我们的音效/环境音当成音乐）：
        ///   · `isPlaying` 且未静音、音量 > 0.01；
        ///   · 且「循环播放」**或** `clip.length >= 20s`（一次性音效/UI 音都很短）；
        ///   · 且不是纯 3D 近场点音效（`spatialBlend > 0.5 && maxDistance < 5` 的排除）。
        ///
        /// ⚠ 2026-11-27 待定（owner 报「电台没播放也有 +5%」）——**候选收紧方案（当前未启用，按稳度排序）**：
        ///   A. **排除只挂无线电/环境音的对象**：命中源的对象名或父对象名匹配不到
        ///      「Radio/TV/Station/Frequency/Cassette/Player/Music/Boom/视频台」这类关键词就不算音乐。
        ///      → 最稳、改动最小：环境音/UI 循环音的名字基本不会是这些词；副作用是别的 mod 若用别的命名会漏判。
        ///   B. **要求连续播放 ≥ N 秒**（例如同一源连续 isPlaying 3 秒才认）：能挡「按钮点一下的短暂 loop」，
        ///      但挡不住「一直 loop 的静音源」，而且会让开局/切台前 3 秒不给加成。
        ///   C. **提高音量门槛**（vol < 0.2 不算）：挡「几乎静音的常驻源」，但玩家把音乐音量调小也会误伤。
        ///   D. **clip 名匹配音乐命名**（含 music/bgm/radio/station 等）：依赖素材命名，最不可靠。
        ///   ✅ 2026-11-27 已按 A' 落地：`LooksLikeAmbience()` —— 音乐词白名单优先，其次按环境音词排除；
        ///   未知名仍按原来的宽松口径（算音乐），避免误杀第三方电台。
        /// 结果缓存 1 秒（这个属性会被柜台重算高频调用）。
        /// </summary>
        private static bool AnyMusicSourcePlaying()
        {
            try
            {
                if (Time.realtimeSinceStartup - _scanAt < 1f) return _scanResult;
                _scanAt = Time.realtimeSinceStartup;
                _scanResult = false;

                var sources = UnityEngine.Object.FindObjectsOfType<AudioSource>();
                if (sources != null)
                {
                    for (int i = 0; i < sources.Length; i++)
                    {
                        var a = sources[i];
                        if (a == null || !a.isPlaying) continue;
                        try
                        {
                            if (a.mute || a.volume <= 0.01f) continue;
                            float len = a.clip != null ? a.clip.length : 0f;
                            bool musicLike = a.loop || len >= 20f;
                            if (!musicLike) continue;
                            if (a.spatialBlend > 0.5f && a.maxDistance < 5f) continue;   // 近场点音效

                            // A'：名字像环境音就不算音乐（带 theme/music/radio 这类词的仍然算）
                            string nameForJudge = (a.clip != null ? a.clip.name : "") + "|"
                                                  + (a.gameObject != null ? a.gameObject.name : "") + "|"
                                                  + (a.transform != null && a.transform.parent != null ? a.transform.parent.name : "");
                            if (LooksLikeAmbience(nameForJudge))
                            {
                                try
                                {
                                    string ambKey = (a.clip != null ? a.clip.name : "?") + "/"
                                                    + (a.gameObject != null ? a.gameObject.name : "?");
                                    if (_ambientLogged == null) _ambientLogged = new System.Collections.Generic.HashSet<string>();
                                    if (_ambientLogged.Count > 256) _ambientLogged.Clear();
                                    if (_ambientLogged.Add(ambKey))
                                        DiagSwitch.Log("千千静听：忽略环境音 " + ambKey);
                                }
                                catch { }
                                continue;
                            }

                            _scanResult = true;

                            // ---- 诊断（owner 2026-11-27：玩家说「电台没播也有 +5%」）----
                            // 命中时把这个源是谁打清楚：对象名 / 父对象名 / clip / 时长 / 循环 / 音量 / 空间参数。
                            // 只打日志，**不改判定**；等玩家复现一次拿日志再决定收紧到哪一档。
                            // 去重：同一「对象路径+clip」一次会话只打一次，避免每秒刷屏。
                            try
                            {
                                string goName = a.gameObject != null ? a.gameObject.name : "?";
                                string parentName = (a.transform != null && a.transform.parent != null)
                                    ? a.transform.parent.name : "(无父)";
                                string clipName = a.clip != null ? a.clip.name : "(null)";
                                string key = goName + "/" + parentName + "/" + clipName;
                                if (_hitLogged == null) _hitLogged = new System.Collections.Generic.HashSet<string>();
                                if (_hitLogged.Count > 256) _hitLogged.Clear();
                                if (_hitLogged.Add(key))
                                {
                                    DiagSwitch.Log("千千静听：命中音源 " + goName
                                              + "（父=" + parentName + ", clip=" + clipName
                                              + ", len=" + len.ToString("0.##") + "s, loop=" + a.loop
                                              + ", vol=" + a.volume.ToString("0.###")
                                              + ", mute=" + a.mute
                                              + ", spatial=" + a.spatialBlend.ToString("0.##")
                                              + ", maxDist=" + a.maxDistance.ToString("0.#") + "）");
                                }
                            }
                            catch { }
                            break;
                        }
                        catch { }
                    }
                }
                return _scanResult;
            }
            catch { return false; }
        }

        /// <summary>开 / 暂停 / 恢复音乐：客户区整片重算（该挂的挂、该摘的摘）。</summary>
        [HarmonyPatch(typeof(MachineCassettePlayer), nameof(MachineCassettePlayer.OnPlayButtonPressed))]
        internal static class CassetteButtonPatch
        {
            private static void Postfix() { RescanFront("磁带机按钮"); }
        }

        /// <summary>
        /// 顾客区 / 柜台整片重算。
        ///
        /// ⚠ 玩家反馈（2026-11-14，RUST流风）：「千千静听只在收购时生效……把物品放到**外**柜台获得 +5%
        /// 奖励的标签，**内**柜台没有（可以手快拖到外面吃标签再卖）」。
        /// 根因就是这里以前**只扫 `frontInvinvElement`（外柜台）**：顾客拿过来卖的货落在外柜台 → 有标签；
        /// 我们自己摆在内柜台（`backInvinvElement`）待卖的货从来没被扫过 → 一个标签都不挂，
        /// 于是「只有收购方向生效」，而且还能靠「拖到外柜台蹭一下标签」白嫖。
        /// 现在两个柜台都扫，买卖两个方向、内外两个柜台都吃这个 5%，蹭标签的路子也随之失效。
        /// </summary>
        private static void RescanFront(string reason)
        {
            if (!Active) return;
            try
            {
                EnsureBackHook();   // 内柜台的「放上去立刻挂标签」钩子（幂等，换实例重挂）
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                int n = ScanCounter(entry.frontInvinvElement, reason, "外柜台")
                      + ScanCounter(entry.backInvinvElement, reason, "内柜台");
                if (n > 0)
                    DiagSwitch.Log("千千静听：[" + reason + "] 重算柜台 " + n
                              + " 件（音乐=" + MusicPlaying + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 千千静听：重算柜台失败 " + e.Message);
            }
        }

        private static GameInventory _hookedBackInv;

        /// <summary>我方回调：**只创建一次**（判重要靠它的引用，每次现 new 一个新委托就没法比了）。</summary>
        private static readonly Action<GameItem, GameInventory, SlotMarker> BackSlotAddCallback =
            (it, inv, mk) => ApplyOne(it, "摆上内柜台");

        /// <summary>
        /// `onSlotAddItemEndFunc` 的委托链里是不是已经有我方回调（按引用比，同 `BuiltOnDump.HasOurCallback` 的写法）。
        /// 光比实例引用不够：`ResetSession()` 会清掉 `_hookedBackInv`，同一实例再挂一次就会叠第二份。
        /// </summary>
        private static bool HasBackCallback(Action<GameItem, GameInventory, SlotMarker> chain)
        {
            if (chain == null) return false;
            var list = chain.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
                if (ReferenceEquals(list[i], BackSlotAddCallback)) return true;
            return false;
        }

        /// <summary>
        /// 换存档/读档复位（2026-12-16 可靠性深检，手册 §67）：
        /// `_hookedBackInv` 持有的是**上一档**的 `EmporiumEntry.backInvinvElement` 实例。
        /// 换档后新实例的 `ReferenceEquals` 为 false ⇒ 会重新 Combine（行为本身正确），
        /// 但旧实例被这个静态字段钉住不放（连同整条库存图）。清掉即可。
        /// ⚠ 清空之后判重**不能**只看这个字段：同一实例再进一次 `EnsureBackHook` 会再 Combine 一份
        /// （`ApplyOne` 被调两次，双份日志；2026-12-22 技术债 DEL-3）⇒ 现在判重看委托链，这个字段只当快速路径。
        /// 挂 `Plugin` 的读档入口那一排。
        /// </summary>
        internal static void ResetSession()
        {
            _hookedBackInv = null;
        }

        /// <summary>
        /// 内柜台（`backInvinvElement`）的「放上去立刻挂标签」钩子。
        ///
        /// ⚠ 玩家 2026-11-14 再报（赛博猫娘）：「并没修复，千千静听还是需要先到上半边蹭一下才能看到 buff」。
        /// 上一版只改了 `RescanFront` 扫两个柜台，但 `RescanFront` 只在「叫下一位顾客 / 开音乐」时跑；
        /// 顾客已经在柜台、玩家再往内柜台放货的那一刻，没有任何触发 → 标签还是不挂。
        /// 这里给内柜台的 `onSlotAddItemEndFunc` 追加回调：放进去就 `ApplyOne`（有顾客在就立刻挂；
        /// 没顾客在 `ApplyOne` 会 return，等「叫下一位」那次整片重算兜住）。
        /// 反编译核实（2026-12-22）：原版只 `new` 出 `backInvinvElement`，**从不**给它的
        /// `onSlotAddItemEndFunc` 赋任何值（纯原版里这个字段一直是 null），不存在「原版赋值式覆盖我们」这回事；
        /// 真正的风险来自我们自己 —— `ResetSession()` 清空 `_hookedBackInv` 后同一实例再挂一次会叠第二份，
        /// 所以判重改成看**委托链**（`HasBackCallback`），`_hookedBackInv` 只当快速路径。
        /// </summary>
        internal static void EnsureBackHook()
        {
            if (!Active) return;
            try
            {
                var back = EmporiumEntry.Instance?.backInvinvElement;
                if (back == null) return;
                var chain = back.onSlotAddItemEndFunc;
                bool hooked = HasBackCallback(chain);
                if (hooked && ReferenceEquals(_hookedBackInv, back)) return;   // 快速路径：同一实例、链里还有我们那份
                if (hooked) { _hookedBackInv = back; return; }                 // 链里已有（实例换了/刚复位过）→ 只补记，不再叠加
                back.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    chain, BackSlotAddCallback);
                _hookedBackInv = back;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 千千静听：挂内柜台钩子失败 " + e.Message);
            }
        }

        private static int ScanCounter(GameInventory inv, string reason, string where)
        {
            try
            {
                if (inv == null || inv.childItems == null) return 0;
                var items = new List<GameItem>(inv.childItems);
                int n = 0;
                foreach (var it in items)
                {
                    if (it == null) continue;
                    ApplyOne(it, reason + "/" + where);
                    n++;
                }
                return n;
            }
            catch { return 0; }
        }

        /// <summary>给一件物品挂 / 摘 5% 交易奖励（幂等）。</summary>
        private static void ApplyOne(GameItem item, string reason)
        {
            if (item == null || !Active) return;

            if (!MusicPlaying)
            {
                // 没在放音乐 → 顺手把之前挂的奖励摘掉（关机/暂停后不该还有加价）
                try
                {
                    item.RemoveItemFeatureByID(FeatureBuy);
                    item.RemoveItemFeatureByID(FeatureSell);
                }
                catch { }
                // 定性日志（审计要求）：只在「真的摘了」时记一行，避免刷屏
                if (!_loggedNoMusic)
                {
                    _loggedNoMusic = true;
                    DiagSwitch.Log("千千静听：未检测到音乐源 → 摘除 +5% 特征（" + reason + "）");
                }
                return;
            }

            try
            {
                var blueprint = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                if (blueprint == null) return;   // 顾客还没来 → 判不出买卖方向，等 ② / ③ 触发

                // ⚠ 2026-12-17 玩家报「千千静听有时提供的 5% 交易奖励会反过来变成惩罚」。
                //   旧写法把「不是买入分支」一律当卖出（+5%），但原版的价格修正对买入/卖出同号累加
                //   （AccumulateFeatureStages：marketMult += GetCurrentValueMod()，不分 featureType），
                //   所以只要 intent 与持有状态不匹配——BUY 顾客 + 非自有物品、SELL 顾客 + 自有物品、
                //   或 DIALOGUE/BARTER 等其它 intent——就会给实际被买入的物品挂上 TemporarySelling +5%，
                //   价格反而涨 5%（= 惩罚）。
                //   现在照原版成瘾/不善议价惩罚的分支口径（GameItem.cs:2044-2052 / 2116-2120）：
                //     · 买入（我方买）：!自有 && (SELL || SELLNBUY) → TemporaryBuying，-5%（更便宜）
                //     · 卖出（我方卖）： 自有 && (BUY  || SELLNBUY) → TemporarySelling，+5%（卖更多）
                //     · 其余不进任何分支：不挂（有旧特征就摘掉）。
                bool owned;
                try { owned = GeneralHelper.IsItemOwned(item); } catch { owned = false; }
                var intent = blueprint.clientIntent;
                bool sellBranch = owned && (intent == StoreClient.ClientIntent.BUY
                                            || intent == StoreClient.ClientIntent.SELLNBUY);
                bool buyBranch = !owned && (intent == StoreClient.ClientIntent.SELL
                                            || intent == StoreClient.ClientIntent.SELLNBUY);
                if (!sellBranch && !buyBranch)
                {
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                    }
                    catch { }
                    return;
                }
                bool buying = buyBranch;

                string id = buying ? FeatureBuy : FeatureSell;
                // 两个方向的特征都先摘掉，避免方向切换时旧特征残留（两个同号累加会变成 ±10%）。
                item.RemoveItemFeatureByID(FeatureBuy);
                item.RemoveItemFeatureByID(FeatureSell);

                var feature = new ItemFeature(buying
                    ? ItemFeature.FeatureType.TemporaryBuying
                    : ItemFeature.FeatureType.TemporarySelling);
                feature.identifier = id;
                feature.category = id;
                feature.valueStage = ItemFeature.ValueStage.Market;

                string display = Txt.Get(buying
                        ? "dsp_thousand_miles_bonus_buy"
                        : "dsp_thousand_miles_bonus_sell")
                    .Replace("X", BonusPercent.ToString());
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;
                // ⚠ 双设（同梵妮莎友情价的教训）：ItemFeature.GetCurrentValueMod()（ItemFeature.cs:380-399）
                // 未暴露读 preExposeValueModifier，一旦被放大镜/顾客**暴露**就改读 valueModifier ——
                // 只设前者的话，暴露之后 ±5% 会悄悄变回原价。
                feature.SetPreExposedValueMod(buying ? -BonusPercent : BonusPercent);
                feature.SetValueModifier(buying ? -BonusPercent : BonusPercent);

                item.AddItemFeature(feature);
                DiagSwitch.Log("千千静听：[" + reason + "] 音乐中 → " + item.identifier
                          + " 带 " + BonusPercent + "% 交易奖励（" + (buying ? "买入" : "卖出") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 千千静听：加交易奖励失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把场上所有物品上的千千静听交易奖励特征摘干净（特质被摘除时用；不看 Active）。
        /// </summary>
        internal static void StripAll(string reason)
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;
                int scanned = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null) continue;
                    try
                    {
                        item.RemoveItemFeatureByID(FeatureBuy);
                        item.RemoveItemFeatureByID(FeatureSell);
                        scanned++;
                    }
                    catch { }
                }
                DiagSwitch.Log(Plugin.LogTag + " 千千静听：[" + reason + "] 扫描 " + scanned
                          + " 件并摘除场上的交易奖励特征");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 千千静听：摘除场上交易奖励特征失败 " + e.Message);
            }
        }
    }
}
