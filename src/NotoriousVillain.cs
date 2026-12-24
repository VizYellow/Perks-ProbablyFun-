using System;
using System.Collections.Generic;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 知名恶棍（owner 定稿：界面显示 **-1**（花 1 点），但必须是**红特质**）：
    ///   注册口径 cost = 1 + type = NEGATIVE —— 显示 -1，框是红的，且它自己算进「中性/负面」。
    ///   「开局时每个负面特质使你额外获得 60 信用点。本特质被视为负面特质。」（清单 L128-130，最终权威）
    ///
    /// 统计口径：新游戏里选中的所有特质（原版 + 本模组），只数 type == NEGATIVE 的，每个 +60。
    /// 本特质自身是 NEGATIVE，所以它自己也算一份。
    ///
    /// ⚠ 2026-11-15 修（玩家 伊尔果）：「伪人：机械飞升」的预设带「治安部声望 -15」这类负面特质，
    /// 别的 mod 的预设能吃知名恶棍的钱、它不能。根因：我们只在 `OnNewGameStarted` 里数
    /// `NewGameData.startingPerks`，而别的 mod 往运行列表里补预设特质可能**晚于**这个时点。
    /// 修法：
    ///   ① 统计优先用「运行时生效列表」`PlayerStore.startingPerks`（所有 mod 最终都加到这里），
    ///     空了才回退 `NewGameData.startingPerks`；
    ///   ② 改成「按已发过的人数补差」——开门时再算一次，只补发新增的那几个（幂等，不会重复发）。
    /// </summary>
    internal static class NotoriousVillain
    {
        internal const int CreditPerPerk = 60;   // 清单 L129（2026-12-20 最终权威）：每个负面特质 60

        private const string GrantedKey = "dsp_villain_granted_n";
        /// <summary>
        /// 累计**已发金额**（owner 2026-11-28 / SL 丢钱）：
        /// 只记「发过几个特质」不够——特质数会被别的 mod / 赛博精神病替换改动，而且 `_grantedN` 是静态的，
        /// 读档后仍留着上一局的值，会把 `n <= granted` 抬成真、静默跳过补发（钱就永久消失）。
        /// 改成按金额对账：`应发 = n × CreditPerPerk`、`已发 = 本键`，只补差额；新档没有本键时按旧计数迁移。
        /// </summary>
        private const string PaidCashKey = "dsp_villain_paid_cash";
        private static int _grantedN = -1;   // 仅会话内缓存（只用于日志/兼容），读档与新局都复位

        /// <summary>
        /// 这个特质在这一局里算不算生效。
        /// ⚠ 2026-11-16：不能只看 `PlayerStore.startingPerks`（`ModHelper.IsStartingPerkActive` 就只看它）——
        /// 玩家 648324476 报了「选了 74 个天赋、18 个中性/负面却一分钱没拿到」，那种情况下
        /// 运行时列表还没把选中的特质全填进去（或压根还没建好）→ `Has()` 恒 false →
        /// GrantAtStart 在门口就 return 了，连日志都没有。
        /// 现在两边都看：运行时列表**或** `NewGameData` 里出现就算生效。
        /// </summary>
        internal static bool Active
        {
            get
            {
                try { if (StartingOptions.Has(StartingOptions.PerkNotoriousVillain)) return true; } catch { }
                try
                {
                    var data = NewGameData.Instance;
                    var list = data != null ? data.startingPerks : null;
                    if (list != null)
                    {
                        foreach (var p in list)
                        {
                            if (p != null && p.id == StartingOptions.PerkNotoriousVillain) return true;
                        }
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>
        /// 数一下这一局选中的负面特质有几个（含本特质）。清单 L129：只数负面，不含中性。
        ///
        /// ⚠ 2026-11-16 修（玩家 648324476：「开局选了 74 个天赋，11 中立 7 负面（含知名恶棍），
        /// 一分钱没收到，应该 18×30 = 540」）：以前**只取一个列表** ——
        /// `PlayerStore.startingPerks` 非空就用它，空了才回退 `NewGameData.startingPerks`。
        /// 但装了别的 mod / 一次选很多特质时，两份列表内容可能不一样：运行时那份也许只有
        /// 原版真正实例化过的几个（甚至只剩 POSITIVE），数出来就是 0 或很少 →
        /// 打一条「没数到中性/负面特质，跳过」→ 一分不给。
        /// 现在改成**两个列表取并集**（按 id 去重，任一处判为非 POSITIVE 就算），并打出明细便于排查。
        /// </summary>
        internal static int CountNegative()
        {
            try
            {
                var seen = new HashSet<string>();
                var counted = new List<string>();
                var defs = LoadDefinitionTypes();
                CountFrom(PlayerStore.Instance != null ? PlayerStore.Instance.startingPerks : null, seen, counted, defs);
                CountFrom(NewGameData.Instance != null ? NewGameData.Instance.startingPerks : null, seen, counted, defs);

                if (counted.Count > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：负面特质 " + counted.Count + " 个 ["
                              + string.Join(",", counted.ToArray()) + "]");
                }
                return counted.Count;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 知名恶棍：统计特质失败 " + e.Message);
                return 0;
            }
        }

        /// <summary>
        /// 所有特质**定义**（原版 + 各 mod，`StartingPerkList.AllPerkDefinitionsWithMods` / `Perks`）的 id → type。
        /// 2026-12-24 玩家反馈「知名恶棍把别的 mod 的特质全当成负面的来结算」+ owner「应该要把特质按照
        /// 它到底是不是负面判，而不是一个一个看」：
        ///   以前直接读 `PlayerStore/NewGameData.startingPerks` 里那些**实例**的 `type` 字段算钱；
        ///   别的 mod 往列表里补的实例不一定是注册时的定义对象（复制/重建后 `type` 可能没带上），
        ///   所以改成**按 id 去定义表查它到底是哪种类型**（NEGATIVE 才算），查不到才退回实例自己的 type。
        ///   定义表每次现查（mod 可能在运行期加载/卸载），顺手记下实例与定义不一致的情况。
        /// </summary>
        private static Dictionary<string, StartingPerk.StartingPerkType> LoadDefinitionTypes()
        {
            var map = new Dictionary<string, StartingPerk.StartingPerkType>();
            try
            {
                var all = StartingPerkList.AllPerkDefinitionsWithMods();
                if (all != null)
                    foreach (var d in all)
                        if (d != null && !string.IsNullOrEmpty(d.id) && !map.ContainsKey(d.id)) map[d.id] = d.type;
            }
            catch { }
            try
            {
                var perks = StartingPerkList.Perks;
                if (perks != null)
                    foreach (var d in perks)
                        if (d != null && !string.IsNullOrEmpty(d.id) && !map.ContainsKey(d.id)) map[d.id] = d.type;
            }
            catch { }
            return map;
        }

        /// <summary>从一份列表里收集「按定义是 NEGATIVE」的特质 id（中性、正面不收；已收过的跳过）。</summary>
        private static void CountFrom(List<StartingPerk> src, HashSet<string> seen, List<string> into,
            Dictionary<string, StartingPerk.StartingPerkType> defs)
        {
            if (src == null) return;
            foreach (var perk in src)
            {
                if (perk == null || string.IsNullOrEmpty(perk.id)) continue;
                if (!seen.Add(perk.id)) continue;

                var type = perk.type;
                StartingPerk.StartingPerkType defType;
                if (defs != null && defs.TryGetValue(perk.id, out defType))
                {
                    if (defType != perk.type)
                        DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：特质 " + perk.id + " 的实例类型 " + perk.type
                                  + " 与定义 " + defType + " 不一致 → 以定义为准");
                    type = defType;
                }
                if (type != StartingPerk.StartingPerkType.NEGATIVE) continue;
                into.Add(perk.id);
            }
        }

        internal static void ResetSession()
        {
            _grantedN = -1;
            // ⚠ 这里**不再**复位 `_rockBottomSettled`（2026-12-16 深审）：
            //   `ResetSession()` 会被 `StartingOptions.OnNewGame` 中段调用，而同一局的
            //   `HandleNewGamePerk` 后置在那之后才跑。若在此刷掉标记，
            //   `if (!_rockBottomSettled)` 会再次成立 ⇒ ResetLedger + 全额再发一次 ⇒ 资金翻倍
            //   （玩家 Andrea 报的正是这个）。复位改由 `ResetForNewGame()` 在 StartNewGame 后置里做。
        }

        /// <summary>
        /// 一贫如洗开局的「清账本 + 全额发」本局是否已经做过（防 `HandleNewGamePerk` 重入导致翻倍）。
        ///
        /// ⚠⚠ 2026-12-16 深审：**不能让 `ResetSession()` 复位它**，否则守卫形同虚设。
        ///   反编译新开局时序（`EmporiumEntry.cs`）：
        ///       `PlayerStore.Instance.StartNewGame();`                      // ① StartNewGamePostfix
        ///       `StartingPerkContent.HandleNewGamePerkBeforeItems();`
        ///       `AddStartingItem();`        // ② 内部 FireOnNewGameStarted → StartingOptions.OnNewGame
        ///       `PlayerStore.Instance.HandleSkipIntro();`
        ///       `StartingPerkContent.HandleNewGamePerk();`                  // ③ HandleNewGamePerkPostfix
        ///       `PlayerStore.Instance.InitialSave();`
        ///   `StartingOptions.OnNewGame`（②）里既有 `NotoriousVillain.GrantAtStart("OnNewGame 补差")`（L854），
        ///   又有 `NotoriousVillain.ResetSession()`（L905）。以前 `ResetSession` 会把本标记刷成 false，
        ///   于是走到 ③ 时 `if (!_rockBottomSettled)` 又成立 ⇒ 再 `ResetLedger` + 再全额发一次 ⇒ **翻倍**。
        ///   这正是玩家 Andrea 报的「一贫如洗开局导致知名恶棍的资金结算被再结算一次」。
        ///   ⇒ 复位时机改到「真正的新局入口」：`ResetForNewGame()`（见 `StartNewGamePostfix` 里
        ///     ROCK_BOTTOM 分支之前那次调用），**不放进 `OnNewGame` 的中段**。
        /// </summary>
        private static bool _rockBottomSettled;
        /// <summary>
        /// 一贫如洗新局「等 HandleNewGamePerk 后置再发」的挂起标记（2026-12-24 玩家实测：
        /// StartNewGamePostfix 跳过 ResetLedger/发放，但 AddStartingItem → StartingOptions.OnNewGame
        /// 的 `GrantAtStart("OnNewGame 补差")` 先发了一次；随后 HandleNewGamePerkPostfix 又
        /// `ResetLedger + GrantAtStart` 再发一次 ⇒ 一贫如洗开局知名恶棍钱发两遍）。
        /// 置位期间 GrantAtStart 一律不发（账本保持未清），等 HandleNewGamePerk 后置清账本再发。
        /// </summary>
        private static bool _rockBottomPending;

        /// <summary>
        /// 真正的新局起点复位（只在 `PlayerStore.StartNewGame` 后置里调，且在任何发放之前）。
        /// 与 `ResetSession()` 分开：后者会被 `StartingOptions.OnNewGame` 中途调用，
        /// 若在那里刷掉 `_rockBottomSettled`，`HandleNewGamePerk` 后置就会重复全额发放（翻倍）。
        /// </summary>
        internal static void ResetForNewGame()
        {
            _grantedN = -1;
            _rockBottomSettled = false;
            _rockBottomPending = false;
        }

        /// <summary>读档 / 换存档只复位内存缓存，**不动** `_rockBottomSettled`（金额账本在存档里）。</summary>
        internal static void OnGameLoaded()
        {
            _grantedN = -1;
            _rockBottomPending = false;   // 读档不是新局，挂起标记不能留着（否则开门补差永远被挡）
        }

        /// <summary>
        /// 把「当前中性/负面特质数」对应的信用点发下去，但**只补发差额**（幂等，任何时机重调都安全）。
        ///
        /// ⚠ 2026-11-28（玩家 SL 后钱消失）改口径：
        ///   · 记账单位从「特质个数」改成**已发金额**（`dsp_villain_paid_cash`）；
        ///   · 不再让静态字段 `_grantedN` 参与判定（它读档后仍是上一局的值，会把补发静默挡住）；
        ///   · 老档迁移：有计数没账本时，`账本 = 计数 × 35`，视为已发，不会补发第二遍。
        /// </summary>
        internal static void GrantAtStart(string reason = "补差")
        {
            if (!Active) return;
            // 一贫如洗新局：HandleNewGamePerk 后置（playerCash 已被清零之后）才发；
            // 这之前 OnNewGame 的补差调用必须跳过，否则会先发一笔、再被后置 ResetLedger 后重发。
            if (_rockBottomPending)
            {
                DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：一贫如洗挂起中，跳过 " + reason + "（等 HandleNewGamePerk 后置）");
                return;
            }
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                int n = CountNegative();
                if (n <= 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：没数到负面特质，跳过（" + reason + "）");
                    return;
                }

                int due = n * CreditPerPerk;
                int paid = ReadPaidCash();
                // ⚠ 2026-12-24 玩家实测：ReadPaidCash 在「没有账本」时返回 -1 当哨兵，
                //   GrantAtStart 却拿它算差额：due - (-1) = due + 1 ⇒ **每次首次发钱都多 1**。
                //   没账本就是「已发 0」，不是「已发 -1」。
                if (paid < 0) paid = 0;
                int diff = due - paid;
                if (diff <= 0)
                {
                    _grantedN = n;
                    DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：8 项已结清（应发 " + due + " / 已发 " + paid
                              + "，特质 " + n + " 个，" + reason + "，现金 " + store.playerCash + "），不补发");
                    return;
                }

                store.playerCash += diff;
                _grantedN = n;
                try { ModData.SetInt(PaidCashKey, due); } catch { }
                try { ModData.SetInt(GrantedKey, n); } catch { }   // 旧键继续维护，便于回退/排查
                DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：负面特质 " + n + " 个（应发 " + due + " / 已发 " + paid
                          + "）→ 补发 " + diff + " 信用点，现在 " + store.playerCash + "（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 知名恶棍：发信用点失败 " + e.Message);
            }
        }

        /// <summary>已发金额；老档（只有 `dsp_villain_granted_n` 没有账本）按旧计数迁移一次。</summary>
        private static int ReadPaidCash()
        {
            int paid = -1;
            try { paid = ModData.GetInt(PaidCashKey, -1); } catch { paid = -1; }
            if (paid >= 0) return paid;

            // ⚠ 2026-11-29 修复「开局给不了钱」（工坊评论 ct001993）：旧迁移把 GrantedKey（旧计数）
            //   ×35 直接当成「已发金额」写回账本。但旧计数只在**成功发放**时才写，开局那次
            //   StartNewGame 后置若因时序没发成功，GrantedKey 根本没写（=0），迁移却会把账本
            //   写成 0——而 0 也是「已初始化」的合法值，之后永远走 `paid >= 0` 分支，diff 永远算不出。
            //   真正安全的迁移判据是「账本键压根不存在」：用 MissingInt 哨兵探测，而不是拿 0 当缺省。
            int legacyCount = 0;
            try { legacyCount = ModData.GetInt(GrantedKey, 0); } catch { }
            int migrated = Math.Max(0, legacyCount) * CreditPerPerk;
            if (legacyCount > 0)
            {
                // 只有旧计数确实记录过发放，才把它迁移成账本；否则留 -1，让 GrantAtStart 正常补差
                try { ModData.SetInt(PaidCashKey, migrated); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：老档迁移已发金额 " + migrated
                          + "（旧计数 " + legacyCount + " × " + CreditPerPerk + "）");
            }
            else
            {
                DiagSwitch.Log("知名恶棍：无账本且无旧计数，不做迁移（paid 留空，走正常补差）");
            }
            return migrated >= 0 && legacyCount > 0 ? migrated : -1;
        }

        /// <summary>
        /// 清掉金额账本。**只在真正的新局**调用（`StartNewGame` 后置），读档不要调。
        ///
        /// ⚠ 2026-12-02 #95（工坊「摸鱼人」报「知名恶棍不给钱」）：
        /// `ModData` 是**全局文件**（`persistentDataPath/ModData/&lt;modId&gt;/`，
        /// `ModHelper.GetModDataFolder`），**不按存档槽分区** ⇒ 账本跨局残留。
        /// 上一局记了 `dsp_villain_paid_cash = 630`，新局 `due` 还是 630、`diff == 0`，
        /// `GrantAtStart` 直接判「已结清」一分钱不发 —— 这才是「不给钱」的真因。
        ///
        /// 作者原先的解释是「钱给早了，被首次存档清零」，但核对反编译后不成立：
        /// `InitialSave`（`PlayerStore.cs:858-870`）只做 `SaveFiles.NextFreeSlotId()` +
        /// `SaveGame()`，**不碰 `playerCash`**；而 `StartNewGame` 里的 `playerCash = 600`
        /// （`PlayerStore.cs:821`）在 `EmporiumEntry.cs:387`，早于我们的 Postfix。
        /// </summary>
        private static void ResetLedger(string reason)
        {
            try
            {
                ModData.SetInt(PaidCashKey, -1);
                ModData.SetInt(GrantedKey, 0);
                _grantedN = -1;
                DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：金额账本已清空（" + reason + "），本局重新对账");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 知名恶棍：清账本失败 " + e.Message);
            }
        }

        /// <summary>
        /// 开局**存档之前**发钱（owner 2026-11-28：「发放的时间点要比存档早」）。
        ///
        /// 时序（反编译）：`EmporiumEntry.cs:385-393` 新局分支依次是
        /// `PlayerStore.StartNewGame()`(:387) → `StartingPerkContent.HandleNewGamePerkBeforeItems()`(:388) →
        /// `AddStartingItem()`(:389，内部 `NewGameData.HandleInitialItem()` → `FireOnNewGameStarted`(:453)，
        /// 我们的 `OnNewGame` 就是从这里进) → `HandleSkipIntro()`(:390) →
        /// `StartingPerkContent.HandleNewGamePerk()`(:391) → **`PlayerStore.InitialSave()`(:392) 首次存档**。
        /// 挂在 `StartNewGame` 后置就在 `InitialSave` 之前，且 `startPerks` 已在 `PlayerStore.cs:844` 赋好值。
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class StartNewGamePostfix
        {
            private static void Postfix()
            {
                try
                {
                    // ⚠ 2026-12-16：新局起点复位。必须在这里（任何发放之前）做，**不能**放进
                    //   `StartingOptions.OnNewGame` —— 那个方法在 `HandleNewGamePerk` 之前跑，
                    //   在中段刷掉 `_rockBottomSettled` 会让后置的守卫失效、导致全额发放两次（翻倍）。
                    ResetForNewGame();

                    // ⚠ 2026-12-04 #91+知名恶棍：一贫如洗开局（ROCK_BOTTOM）在 HandleInitialItem
                    //   （NewGameData.cs:300）里把 playerCash = 0，发生在我们的 Postfix 之后
                    //   （调用链：EmporiumEntry.cs:387 StartNewGame → :389 AddStartingItem →
                    //    NewGameData.HandleInitialItem）。如果在这里发钱会被那行清零，而账本已记
                    //   「已发」⇒ 后续不再补 ⇒ 玩家拿不到钱。一贫如洗时跳过此处发放，把全部发放
                    //   延迟到 HandleNewGamePerk Postfix（那是在 ROCK_BOTTOM = 0 之后、
                    //   InitialSave（EmporiumEntry.cs:392）之前，仍然满足「早于存档」）。
                    if (NewGameData.Instance != null && NewGameData.Instance.startType == NewGameData.StartType.ROCK_BOTTOM)
                    {
                        _rockBottomPending = true;   // 2026-12-24：挂起期间 GrantAtStart 一律跳过（包括 OnNewGame 那次）
                        DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：一贫如洗开局，延迟到 HandleNewGamePerk 后发钱");
                        return;   // 不清账本不发钱，让 HandleNewGamePerkPostfix 全权处理
                    }
                    // ⚠ 2026-12-17 玩家 SummersSirius：「知名恶棍对其他 mod 添加的开局无法起效」。
                    //   原来在这里（StartNewGame 后置）就发钱；紧接着 AddStartingItem → NewGameData.HandleInitialItem
                    //   会跑其它 mod 的 StartingScenario.onStart（NewGameData.cs:356-377）。若 onStart 重写
                    //   playerCash（例如直接赋值成固定的开局现金），先发的钱会被覆盖；而金额账本已记为「已发」，
                    //   之后 HandleNewGamePerk / 开门的补差都算出 diff=0，于是一分钱都拿不到。
                    //   改法：这里只清账本、不发钱；等 onStart 跑完，由 OnNewGameStarted →
                    //   StartingOptions.OnNewGame 的「OnNewGame 补差」发；HandleNewGamePerk 后置与
                    //   InitialSave 后置（新增）各再兜一次差额（GrantAtStart 按金额账本幂等）。
                    ResetLedger("新局开始（StartNewGame 后置）");
                    DiagSwitch.Log(Plugin.LogTag + " 知名恶棍：开局发放延迟到 OnNewGameStarted / HandleNewGamePerk / InitialSave（等其它 mod 的 onStart 先跑完）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 知名恶棍：开局发放失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 第三道兜底（2026-12-17）：`InitialSave` 前最后对一次账。
        /// 新局只有 `EmporiumEntry.cs:392` 这一处调 InitialSave，且它在 `HandleNewGamePerk()` 之后；
        /// 若别的 mod 在 HandleNewGamePerk 的 postfix 里才加特质/改现金，到这里也跑完了。
        /// `GrantAtStart` 按金额账本补差（幂等），diff=0 时什么都不做。
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.InitialSave))]
        internal static class InitialSavePostfix
        {
            private static void Postfix()
            {
                try { GrantAtStart("InitialSave 兜底（新局存档前）"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 知名恶棍：InitialSave 兜底失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 第二道保险（2026-11-29，工坊评论 ct001993「开局给不了钱」）：
        /// 原版时序里 `HandleNewGamePerk()`（含原版「存款」+150 这类开局现金改动）在
        /// `StartNewGame` 后置之后才跑（EmporiumEntry.cs:385-393），我们的 StartNewGame 后置
        /// 发钱时还没叠加，理论上不影响。但若任一时序/别的 mod 改动让那次没发成功，
        /// 这里在原版开局特质结算完后再补一次差额 —— GrantAtStart 本身幂等（金额账本），
        /// 安全。
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNewGamePerk))]
        internal static class HandleNewGamePerkPostfix
        {
            private static void Postfix()
            {
                try
                {
                    // ⚠ 2026-12-04：一贫如洗开局时 StartNewGamePostfix 跳过了发放（延迟到这里），
                    //   此时 ROCK_BOTTOM 已把 playerCash 清零（NewGameData.cs:300），这里发钱才留得住。
                    //   ResetLedger + GrantAtStart 不能无条件做：非 ROCK_BOTTOM 场景下
                    //   StartNewGamePostfix 已经清账本并全额发过，再 ResetLedger 会让 GrantAtStart
                    //   重复发一次全额。所以只在 ROCK_BOTTOM（即上面跳过的场景）才 ResetLedger。
                    bool rockBottom = false;
                    try { rockBottom = NewGameData.Instance != null && NewGameData.Instance.startType == NewGameData.StartType.ROCK_BOTTOM; } catch { }
                    if (rockBottom)
                    {
                        if (_rockBottomPending)
                        {
                            _rockBottomPending = false;   // 挂起解除，下面清账本后正式发这一次
                            _rockBottomSettled = true;
                            ResetLedger("HandleNewGamePerk 后置（ROCK_BOTTOM 延迟发放，本局仅一次）");
                        }
                        // ⚠ 2026-12-15 玩家 Andrea：「一贫如洗开局会导致知名恶棍的资金结算被再结算一次，
                        //   也就是知名恶棍带来的资金变成了两倍」。
                        //   根因：`HandleNewGamePerk` 这条后置**会被调用多次**（每个开局特质结算一次），
                        //   而这里每次都 `ResetLedger` + 全额发 ⇒ 清零、发全额、再清零、再发全额 = 翻倍。
                        //   修法：一贫如洗的「清账本 + 全额发」**每局只做一次**（`_rockBottomSettled`），
                        //   之后的重入只走 `GrantAtStart` 的差额补发（本身幂等，diff<=0 就直接返回）。
                        if (!_rockBottomSettled)
                        {
                            _rockBottomSettled = true;
                            ResetLedger("HandleNewGamePerk 后置（ROCK_BOTTOM 延迟发放，本局仅一次）");
                        }
                    }
                    GrantAtStart("开局补差（HandleNewGamePerk 后置）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 知名恶棍：HandleNewGamePerk 后置补差失败 " + e.Message); }
            }
        }


        /// <summary>调试用：列出这一局选中的特质及其类型。</summary>
        internal static List<string> Describe()
        {
            var list = new List<string>();
            try
            {
                var data = NewGameData.Instance;
                if (data?.startingPerks == null) return list;
                foreach (var perk in data.startingPerks)
                {
                    if (perk == null) continue;
                    list.Add(perk.id + ":" + perk.type);
                }
            }
            catch { }
            return list;
        }
    }
}
