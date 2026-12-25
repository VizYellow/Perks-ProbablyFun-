using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 禁酒令（0，中性）：所有酒水都被视为初级违禁品；
    /// **发酵中的酒不是违禁品**（清单 L184-187），售价 50 且视为烟酒类。
    ///
    /// 原版口径（已反编译核实 ContrabandHelper.cs）：
    ///   · 违禁品 = `CONTRABAND_ITEM_TAG` 标签 + `CONTRABAND_LEVEL` 标签（字符串 LOW/MID/HIGH/CRITICAL，
    ///     同时写一份 int 1/2/3/4），外加 `CONTRABAND` 这个 GameItemType；
    ///   · `ContrabandHelper.InitContrabandItem(item, level)` 就是原版"把它变成 N 级违禁品"的入口
    ///     （`ContrabandHelper.cs:45-54`：level 1 → CONTRABAND_LEVEL_LOW = 初级）。
    ///   · 盘查、查抄、罚款、展示柜引来的买家全都读这几个标签，所以只要打上就不用再管别的。
    ///
    /// 实现：
    ///   1. 后置 `GameItem.SetGameItemType(string)`：任何物品被标成 `ALCOHOL` 的那一刻立刻
    ///      补上初级违禁（酒瓶、成箱的酒、mod 加的酒都走这条路，不用维护 id 白名单）；
    ///   2. 读档/新开局时扫一遍已有物品，把老存档里已经在手上的酒补上。
    /// </summary>
    internal static class Prohibition
    {
        internal const int Level = 1;   // 1 = CONTRABAND_LEVEL_LOW（初级）；2026-11-23 按 owner 新稿 2 → 1

        /// <summary>owner 新稿：发酵中的酒售价 50。</summary>
        internal const long FermentingValue = 50L;

        private static bool _busy;

        // ---------------------------------------------------------------------------------------------
        // P0 热修（2026-11-27，审计定性：0.9.776 上线版卡死）
        //
        // 根因：`AlcoholIsContrabandPatch` 挂在 `GameItem.SetGameItemType` 的 **Postfix** 上
        // （GameItem.cs:2279-2286，超热路径）。第三方探针物品 `ds_stocking_probe` 每帧被重设 ALCOHOL 类型，
        // 而它的 `CONTRABAND_ITEM_TAG` 不持久（每帧新实例/被剥）⇒ `ContrabandHelper.IsContraband`
        // （只认标签，ContrabandHelper.cs:868-875）恒 false ⇒ 每帧 `InitContrabandItem` + 每帧一行日志
        // ⇒ 主线程被日志写满（实测 ~869 行/秒），游戏直接卡死。
        //
        // 三道闸（都不影响「同种酒多瓶各自标记」——不同实例各自记账）：
        //   ① 日志按 identifier 只打一次（`_loggedIds`）——最紧急，先把日志止血；
        //   ② 已成功标记过的**实例**直接跳过（`_done`，引用比较；GameItem 没重写 Equals）；
        //   ③ 兜底：Init 之后回读 `IsContraband`，仍 false ⇒ 按 identifier 记一次 warning 并**拉黑该 id**，
        //      绝不对「标签系统完全不生效」的物品无限自旋。
        // ---------------------------------------------------------------------------------------------
        private static readonly HashSet<string> _loggedIds = new HashSet<string>();
        private static readonly HashSet<string> _blacklist = new HashSet<string>();
        private static readonly HashSet<GameItem> _done = new HashSet<GameItem>();

        // 2026-12-25 审计：摘除回滚要认得「哪些物品是本模组动过的」——
        // 在物品上留自定义标签（TagSystem 支持任意字符串键，随 GameItem.state 进存档：SaveManager.cs:79/184）。
        private const string TaggedMarkerTag = "DSP_PROHIBITION_TAGGED";
        private const string FermentMarkerTag = "DSP_PROHIBITION_FERMENT_TAGGED";
        private const string FermentSavedValueTag = "DSP_PROHIBITION_FERMENT_SAVED_VALUE";
        private const long UnknownOriginalValue = -1L;      // 老存档：发酵中酒的原售价未知
        private const long VanillaWineBottleValue = 12L;    // 原版 wine_bottle 目录价（WineDirectory.cs:73；空瓶重置后是 15，WineHelper.cs:421）

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkProhibition);

        /// <summary>「发酵中」= WINE_CONTAINER_TAG 且 WINE_CONTAINER_STATE == 1（同 ApplyFermenting）。</summary>
        private static bool IsFermentingWine(GameItem item)
        {
            try
            {
                return item != null
                    && item.IsTag("WINE_CONTAINER_TAG")
                    && item.GetTagReadonly("WINE_CONTAINER_STATE").GetInt() == 1;
            }
            catch { return false; }
        }

        /// <summary>清单 L187：发酵中的酒不是违禁品（清掉旧版本/其它路径打上的初级违禁标记）。</summary>
        private static void ClearFermentingContraband(GameItem item)
        {
            try
            {
                if (ContrabandHelper.IsContraband(item)) ContrabandHelper.RemoveContrabandStatus(item);
            }
            catch { }
        }

        /// <summary>把一件物品按「酒 → 初级违禁品」处理（已经是违禁品的跳过，不降级也不升级）。</summary>
        internal static void Apply(GameItem item)
        {
            if (!Active || item == null || _busy) return;
            try
            {
                if (!item.IsGameItemType("ALCOHOL")) return;
                // 清单 L187：发酵中的酒虽被标成烟酒类（ALCOHOL），但**不是违禁品**。
                // 不加入 _done：等它发酵完成（state 2）后再获得 ALCOHOL 时仍要被接住。
                if (IsFermentingWine(item))
                {
                    ClearFermentingContraband(item);
                    return;
                }

                string id = null;
                try { id = item.identifier; } catch { }
                if (!string.IsNullOrEmpty(id) && _blacklist.Contains(id)) return;   // ③ 已被拉黑
                if (_done.Contains(item)) return;                                   // ② 这个实例已处理过

                // ⚠ 2026-11-29 #77（owner 报「装箱啤酒卖出时犯罪嫌疑度结算两次」）：
                //   只让**真正会被卖出去的那一层**当违禁品，**含货的容器本体一律不算**（不给它打违禁品标签）。
                //
                //   原版 `PlayerStore.PerformOnSoldCheck`（PlayerStore.cs:2768-2787）卖货时把
                //   「本体 + FindAllChildItems() 的全部子物品」摊成一个 list，逐个调
                //   `SecData.CheckSoldContraband`（:585-624）→ `CommitCrime(…, GetNegociatedValue())`，
                //   而 `CommitCrime`（:536-558）是**累加**。
                //   禁酒令若把 `beerCase` 本体和箱内 8 个 `red_beer` 都打上 `CONTRABAND_ITEM_TAG`，
                //   卖一箱 = 1（整箱打包价）+ 8（单价）= 约等于整箱总价 ×2 —— 玩家说的「两次」。
                //
                //   判据与 `ContainerSaleDedup.ShouldSkipBody` 同口径（单一真相）：
                //   本体含任意子物品且本体没打 IGNORE_CHILD_VALUE ⇒ 不给本体打标签
                //   （物品本体价已摊入子物品价，再打标就是重复计；盘查时箱子不被当违禁品也更干净）。
                if (ContainerSaleDedup.ShouldSkipBody(item)) { Remember(item); return; }

                if (ContrabandHelper.IsContraband(item)) { Remember(item); return; }

                _busy = true;
                try { ContrabandHelper.InitContrabandItem(item, Level); }
                finally { _busy = false; }

                // ③ 回读校验：标签系统对这件物品不生效时不要反复重试
                bool ok = false;
                try { ok = ContrabandHelper.IsContraband(item); } catch { }
                if (!ok)
                {
                    if (!string.IsNullOrEmpty(id) && _loggedIds.Add("fail:" + id))
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 禁酒令：标记后仍不是违禁品（" + id
                                         + "）—— 该 id 已拉黑，不再重试（可能是第三方物品每帧重置类型）");
                    }
                    if (!string.IsNullOrEmpty(id)) _blacklist.Add(id);
                    return;
                }

                Remember(item);
                // 2026-12-25：留个「本模组打的违禁」记号（随物品进存档），摘除特质时只回滚带记号的物品。
                try { item.EnableTag(TaggedMarkerTag); } catch { }
                if (!string.IsNullOrEmpty(id) && _loggedIds.Add(id))
                {
                    DiagSwitch.Log(Plugin.LogTag + " 禁酒令：酒水判为初级违禁品（" + id + "，同类只记一次）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：标记违禁失败（" + (item != null ? item.identifier : "?")
                                 + "）" + e.Message);
            }
        }

        /// <summary>把实例记进「已处理」集合（有上限，防长局物品销毁后引用堆积）。</summary>
        private static void Remember(GameItem item)
        {
            if (item == null) return;
            if (_done.Count > 4096) _done.Clear();
            _done.Add(item);
        }

        /// <summary>
        /// owner 新稿：**发酵中的酒售价 50 且视为烟酒类**。
        ///
        /// 2026-11-18 按设计稿：以前写成「麻醉品」（`SetGameItemType("NARCOTIC")`），稿里是「视为烟酒类」。
        /// 游戏里没有 TOBACCO 这个物品类型（反编译里 `SetGameItemType(...)` 用到的类型共 52 种，
        /// 只有 ALCOHOL / NARCOTIC / SUBSTANCE 等，没有「烟」），所以「烟酒类」按 **ALCOHOL（酒类）**
        /// 落地。清单 L187 明确「发酵中的酒不是违禁品」→ Apply 对发酵中的酒跳过并清掉违禁标记。
        /// 「发酵中」= `WINE_CONTAINER_TAG` 且 `WINE_CONTAINER_STATE == 1`
        /// （`WineHelper.StartFermentation` 置 1；`FinishFermentation` 置 2 并把它变回 100 块的成品酒）。
        /// </summary>
        internal static void ApplyFermenting(GameItem item)
        {
            if (!Active || item == null) return;
            try
            {
                if (!item.IsTag("WINE_CONTAINER_TAG")) return;
                if (item.GetTagReadonly("WINE_CONTAINER_STATE").GetInt() != 1) return;
                // 2026-12-25 审计：摘除回滚要还原发酵中酒的售价/类型 —— 先把原售价记在物品上。
                RememberFermentOriginal(item);
                item.unitValue = FermentingValue;
                // 2026-12-03 owner 定性：只打 ALCOHOL 不够 —— 「烟酒类」在顾客口径里是 SUBSTANCE
                // （`StoreClientList.cs:135/243/311` 的 `clientBuyingTagList.Add("SUBSTANCE")`），
                // 只打 ALCOHOL 的发酵酒不会被要烟酒类的顾客选中。
                // 照成品口径补齐：`WineHelper.FinishFermentation`（WineHelper.cs:565-566）
                // 也是 SUBSTANCE + ALCOHOL 两个都打。
                try { item.SetGameItemType("SUBSTANCE"); } catch { }
                try { item.SetGameItemType("ALCOHOL"); } catch { }
                ClearFermentingContraband(item);
                DiagSwitch.Log(Plugin.LogTag + " 禁酒令：发酵中的酒售价 " + FermentingValue
                          + "、视为烟酒类、非违禁品（" + item.identifier + "）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 禁酒令：发酵酒处理失败 " + e.Message); }
        }

        /// <summary>
        /// 2026-12-25 审计：发酵中的酒被本模组改成 50 元并补了 ALCOHOL/SUBSTANCE —— 摘除特质时要还原，
        /// 先把改价前的原售价记在物品上（只在第一次改价时记；老存档已经改成 50 的记为 -1 = 未知）。
        /// </summary>
        private static void RememberFermentOriginal(GameItem item)
        {
            try
            {
                // 已记过且现在仍是我们改的 50（读档后重复进 ApplyFermenting）→ 保留第一次记下的原值。
                if (item.IsTag(FermentMarkerTag) && item.unitValue == FermentingValue) return;

                long original = item.unitValue;
                if (original == FermentingValue) original = UnknownOriginalValue;

                item.ModifyTag(FermentMarkerTag, delegate(TagState s) { s.Enable(); });
                item.ModifyTag(FermentSavedValueTag, delegate(TagState s) { s.Enable().SetLong(original); });
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：记录发酵酒原价失败（"
                                 + (item != null ? item.identifier : "?") + "）" + e.Message);
            }
        }

        /// <summary>读档 / 新开局：把已经在手上的酒补上（老存档兼容）。</summary>
        internal static void SweepOwned(string reason)
        {
            if (!Active) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                int tagged = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null) continue;
                    ApplyFermenting(item);   // 发酵中的酒：售价 50 + 麻醉品
                    if (!item.IsGameItemType("ALCOHOL")) continue;
                    if (ContrabandHelper.IsContraband(item)) continue;
                    Apply(item);
                    tagged++;
                }
                if (tagged > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 禁酒令：已把 " + tagged + " 件酒水补成初级违禁品（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：扫描存量酒水失败 " + e.Message);
            }
        }

        /// <summary>
        /// 2026-12-25 审计：禁酒令被摘除（保护性失忆 / 心灵重编程器）后的回滚。
        ///   1) 发酵中的酒：还原被本模组改掉的售价（50）与补上的 ALCOHOL/SUBSTANCE 类型；
        ///   2) 存量酒上的违禁：调原版公开的 `ContrabandHelper.RemoveContrabandStatus(item)`，它清掉
        ///      CONTRABAND_ITEM_TAG / CONTRABAND_LEVEL 并 RemoveGameItemType("CONTRABAND")（ContrabandHelper.cs:35-44）；
        ///      同时清掉 `contrabandMarkUp` 加价特征（GameItem.RemoveContrabandFeature，GameItem.cs:2065-2068）。
        ///
        /// 只回滚本模组动过的物品：
        ///   · Apply 真正打标成功后在物品上留了 `DSP_PROHIBITION_TAGGED` 记号（随存档走）；
        ///   · 老存档（这个记号上线前打标的）没有记号 → 保守判据：
        ///       - 违禁：只有「ALCOHOL 类型 + 违禁等级 == 1（LOW）」才认。本模组只打 1 级，且 Apply 会跳过
        ///         已经是违禁品的物品；反编译里唯一的原版「酒 + 违禁」是假酒（FinishCounterfeitWine，2 级，
        ///         WineHelper.cs:576-591），不在判据里。若第三方 mod 给酒打 1 级违禁，这里会一并摘掉（已知风险）。
        ///       - 发酵酒：WINE_CONTAINER_STATE == 1 且 unitValue == 50 才认（原版发酵中酒既不是 ALCOHOL/SUBSTANCE，
        ///         售价也不是 50；原版 wine_bottle 目录价 12，WineDirectory.cs:73）。
        /// 不判 Active（调用时特质已经不在）。重复调用无害（第一次就把记号摘了、把值还原了）。
        /// 只扫 `EmporiumEntry.GetAllItems()`（EmporiumEntry.cs:1442-1457：10 个容器）；不在这些容器里的物品不回滚。
        /// </summary>
        internal static void RemoveAllContraband()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                var items = entry.GetAllItems();
                if (items == null) return;

                int contrabandCleared = 0;
                int fermentRestored = 0;

                foreach (var item in items)
                {
                    if (item == null) continue;
                    try
                    {
                        bool marked = item.IsTag(TaggedMarkerTag);
                        bool wasAlcohol = item.IsGameItemType("ALCOHOL");

                        // ---- ① 发酵中的酒：还原售价 + 去掉本模组补的类型 ----
                        if (IsFermentingWine(item))
                        {
                            bool fermentOurs = item.IsTag(FermentMarkerTag);
                            if (!fermentOurs && item.unitValue == FermentingValue
                                && (wasAlcohol || item.IsGameItemType("SUBSTANCE")))
                            {
                                fermentOurs = true;   // 老存档：旧版没留记号
                            }
                            if (fermentOurs)
                            {
                                long original = VanillaWineBottleValue;
                                try
                                {
                                    if (item.IsTag(FermentSavedValueTag))
                                        original = item.GetTagReadonly(FermentSavedValueTag).GetLong();
                                }
                                catch { }
                                if (original < 0) original = VanillaWineBottleValue;   // -1 = 老存档原值未知

                                item.unitValue = original;
                                // 原版 StartFermentation（WineHelper.cs:463-543）不补 ALCOHOL/SUBSTANCE，
                                // 只去掉 HOUSEHOLD_GOOD；这两个类型是本模组 ApplyFermenting 补的，摘掉即可。
                                try { item.RemoveGameItemType("ALCOHOL"); } catch { }
                                try { item.RemoveGameItemType("SUBSTANCE"); } catch { }
                                fermentRestored++;
                            }
                        }
                        // 发酵结束（state 2）/ 被倒空后，旧记号失效：只清记号，绝不动已经正常陈化好的酒。
                        try { if (item.IsTag(FermentMarkerTag)) item.DisableTag(FermentMarkerTag); } catch { }
                        try { if (item.IsTag(FermentSavedValueTag)) item.DisableTag(FermentSavedValueTag); } catch { }

                        // ---- ② 违禁标记 ----
                        if (ContrabandHelper.IsContraband(item))
                        {
                            bool ours = marked;
                            if (!ours)
                            {
                                // 老存档保守判据：酒 + 1 级违禁
                                int level = 0;
                                try { level = ContrabandHelper.GetContrabandLevelInInt(item); } catch { }
                                if (wasAlcohol && level == Level) ours = true;
                            }
                            if (ours)
                            {
                                ContrabandHelper.RemoveContrabandStatus(item);
                                try { item.RemoveContrabandFeature(); } catch { }
                                contrabandCleared++;
                            }
                        }
                        // 记号用完就摘（幂等；下次再拿到禁酒令会重新打标、重新记）。
                        try { if (item.IsTag(TaggedMarkerTag)) item.DisableTag(TaggedMarkerTag); } catch { }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 禁酒令：回滚单件酒失败（"
                                         + (item != null ? item.identifier : "?") + "）" + e.Message);
                    }
                }

                if (contrabandCleared > 0 || fermentRestored > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 禁酒令：特质已摘除，回滚 " + contrabandCleared
                              + " 件违禁标记、" + fermentRestored + " 件发酵中酒");
                }

                // 之后若再拿到禁酒令（心灵重编程器 / 雄星壮志），SweepOwned 与后置钩子要能重新处理这些物品。
                _done.Clear();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 禁酒令：回滚存量酒失败 " + e.Message);
            }
        }

        /// <summary>刚开始发酵的那一刻：立刻改成 50 块 + 麻醉品。</summary>
        [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.StartFermentation))]
        internal static class FermentingWinePatch
        {
            private static void Postfix(GameItem item) { ApplyFermenting(item); }
        }

        /// <summary>物品刚获得 ALCOHOL 类型的那一刻（原版所有酒都这么来的）。</summary>
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.SetGameItemType))]
        internal static class AlcoholIsContrabandPatch
        {
            private static void Postfix(GameItem __instance, string gameItemType)
            {
                if (!Active || __instance == null) return;
                if (!string.Equals(gameItemType, "ALCOHOL", StringComparison.Ordinal)) return;
                Apply(__instance);
            }
        }

        // ---------------------------------------------------------------------------------------------
        // 卖酒的罪名另立一项：非法走私（酒水）（owner 2026-12-05）
        //
        // 原版口径（反编译 SecData.cs:585-624 `CheckSoldContraband`）：带 `CONTRABAND_ITEM_TAG` 的物品
        // 被卖出去时按**类型**分支计罪 —— `SUBSTANCE` → `DRUG_TRAFFICKING`（毒品交易）、
        // `WEAPON` → 武器、`ACCESS_CARD` → 证件、其余 → `CONTRABAND_TRAFFICKING`。
        // 而禁酒令把酒打成了违禁品，同时酒**本来就是 SUBSTANCE**（`WineHelper` 完成时同时标
        // ALCOHOL + SUBSTANCE，见本文件 :146 的注释）⇒ 卖酒被算成「毒品交易」。
        //
        // 现在改成：禁酒令生效时，卖的是**酒**（ALCOHOL 类型）就走我们自己的罪名 id
        // `dsp_illicit_alcohol`，界面上显示「非法走私（酒水）」（`GetCrimeString` Postfix）。
        // 其它物品的罪名一律不动。
        // ---------------------------------------------------------------------------------------------
        internal const string AlcoholCrimeId = "dsp_illicit_alcohol";
        internal const string AlcoholCrimeKey = "dsp_prohibition_crime_alcohol";

        [HarmonyPatch(typeof(SecData), nameof(SecData.CheckSoldContraband))]
        internal static class AlcoholCrimeRenamePatch
        {
            /// <summary>
            /// 记账前拦截：`CheckSoldContraband` 内部只会记**一个**罪名，
            /// 所以这里在 Prefix 里把「酒」这一笔记成我们自己的罪名，再 return false 跳过原版的分支判断，
            /// 其它物品照旧走原版（返回 true）。
            /// </summary>
            private static bool Prefix(SecData __instance, GameItem gameItem, StoreClient client)
            {
                if (!Active || __instance == null || gameItem == null) return true;
                try
                {
                    // 只接管「卖酒」：必须有违禁标签（禁酒令刚打的）+ ALCOHOL 类型
                    if (!gameItem.IsTag("CONTRABAND_ITEM_TAG")) return true;
                    if (!gameItem.IsGameItemType("ALCOHOL")) return true;
                    // 原版对被标记「不计入调查」的客户直接不计罪，这里保持同样口径
                    if (client != null && client.isNoContributeToEvidence) return true;

                    int amount = (int)gameItem.GetNegociatedValue();
                    try { amount = __instance.ApplyCrimeModifier(client, amount); } catch { }

                    // 赃物那一笔（STOLEN_TAG → FENCING）原版是**另外记**的，这里保留
                    // —— 我们的 Prefix 拦掉的是「违禁品」那一段，所以先把 FENCING 补上。
                    try
                    {
                        if (gameItem.IsTag("STOLEN_TAG"))
                        {
                            int pct = gameItem.GetTagReadonly("STOLEN_VALUE_INT").GetInt();
                            int stolen = RNG.MultiplyAndRound(amount, (float)pct / 100f);
                            stolen = __instance.ApplyCrimeModifier(client, stolen);
                            __instance.CommitCrime("FENCING", stolen);
                        }
                    }
                    catch { }

                    __instance.CommitCrime(AlcoholCrimeId, amount);
                    DiagSwitch.Log(Plugin.LogTag + " 禁酒令：卖酒计罪 —— 非法走私（酒水）"
                                     + amount + "（" + gameItem.identifier + "）");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 禁酒令：改写卖酒罪名失败（退回原版口径）" + e.Message);
                    return true;
                }
            }
        }

        /// <summary>把自定义罪名 id 显示成「非法走私（酒水）」（原版对未知 id 一律显示「其他」）。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.GetCrimeString))]
        internal static class AlcoholCrimeNamePatch
        {
            private static void Postfix(string crimeID, ref string __result)
            {
                if (crimeID != AlcoholCrimeId) return;
                try
                {
                    string text = Txt.Get(AlcoholCrimeKey);
                    if (!string.IsNullOrEmpty(text) && text != AlcoholCrimeKey) __result = text;
                }
                catch { }
            }
        }
    }
}
