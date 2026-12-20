using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 美丽新世界（英国，2 点绿）—— owner 设计稿《设计稿-国家特质-20261121》原文：
    ///
    ///   治安部更名为仁爱部。仁爱部拥有和原版不同的声望奖励和惩罚而且不会"检查"。
    ///   （因为检查被更名为"友好谈话"）
    ///   100 忠诚          其他派系的声望惩罚无法生效。
    ///   60  计划内        友好谈话只在周一进行。
    ///   40  集会场所      其他派系的20和0点声望奖励总会生效。
    ///   20  仁爱部盈余    仁爱部盈余物资商人偶尔造访，出售退役装备。
    ///   0   征用令        仁爱部征用官偶尔造访，收购食物、医疗物资。
    ///   -20 悔过机会      获得50%举报声望奖励。
    ///   -40 受限交流      电话不可用。
    ///   -60 思想改造      首次到达这一等级时，获得模范公民和大嘴巴特质。
    ///   -80 否决          每天减少5点所有其他派系声望。
    ///   -100 2+2=
    ///
    /// 实现口径（反编译核实）：
    ///   · 派系表在 `StoreReputation.InitReputation()`（StoreReputation.cs:257-318）里建，
    ///     治安部那一条是 :278-286，名字取 `LocHelper.GetLocalizedClientName("faction_name_security")`；
    ///   · 每档 perk 由 `StoreReputation.CreatePerks(factionId)`（:320-389）返回 `StoreReputationPerk` 列表，
    ///     阈值写在 perk 上，`UpdateReputation()`（:139-166）按 `amount` 与 `perkThreshold` 翻 `isUnlocked`；
    ///   · 读档补齐走 `AddMissingPerksAfterLoad()`（:391-414，只会补、不会删）。
    ///   所以这里：CreatePerks 后置换掉整张表 → AddMissingPerksAfterLoad 后置把存档里旧的
    ///   `SEC_*` 档位剔掉 → 重新 UpdateReputation。
    ///
    ///   · 「仁爱部盈余」(20) / 「征用令」(0) 两档原版已有现成机制
    ///     （`StoreClientManager.HandlePerkClient()` :1281-1288 按 `SEC_SURPLUS` / `SEC_REQUISITION`
    ///     在每周固定两天派盈余商人 / 征用官），所以这两档**保留原版 perk id**，只换显示文案。
    ///   · 「不会检查」= 撞 `StoreClientManager.HandleInspectionClient()`（:717-746）不让它排检查。
    ///   · 「计划内」(60) = 检查换成"友好谈话"：只在周一放行，且不搜东西
    ///     （`ContrabandHelper.SecurityCheckCounter/SecurityCheckDisplayCase` 直接返回 null）。
    /// </summary>
    internal static class NewWorld
    {
        internal const string FactionId = "FACTION_SECURITY";
        internal const string NameKey = "dsp_new_world_name";
        internal const string FactionNameKey = "dsp_new_world_faction";

        /// <summary>我们自己造的档位：id / 阈值 / 正负（1 正面、-1 负面）。</summary>
        private static readonly (string Id, int Threshold, int Type)[] OwnTiers =
        {
            ("NW_LOYAL",        100,  1),
            ("NW_SCHEDULED",     60,  1),
            ("NW_ASSEMBLY",      40,  1),
            ("NW_REPENTANCE",   -20, -1),
            ("NW_RESTRICTED",   -40, -1),
            ("NW_REEDUCATION",  -60, -1),
            ("NW_VETO",         -80, -1),
            ("NW_TWOPLUSTWO",  -100, -1),
        };

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkNewWorld);

        /// <summary>
        /// ⚠ 2026-11-23 事故（0.9.704/0.9.705）：`LocHelper.Get` 的后置里直接读 `Active`，
        /// 而 `Active` → `ModHelper.IsStartingPerkActive` → `PlayerStore.Instance`（会触发构造）。
        /// 游戏里 `WaterFeatureHelper` 的**静态构造**也会调 `LocHelper.GetLocalizedMechanic`：
        ///   我们的补丁 → PlayerStore 构造 → 构造里又碰 `WaterFeatureHelper`（其 cctor 正在运行）
        ///   → TypeInitializationException → NRE → Harmony 打补丁抛异常 → **整个模组加载失败**
        ///   （`ShowcaseHelper::GetMostCommonWaterTypeInDisplay` patching exception）。
        /// 所以：文案补丁一律只看**缓存值**，绝不碰 PlayerStore；缓存在安全点刷新
        /// （开局 OnNewGame / 开门 / 读档 / BeginDay）。
        /// </summary>
        private static bool _activeCached;
        private static bool _renameBusy;

        internal static bool ActiveCached => _activeCached;

        internal static void RefreshActiveCache(string reason)
        {
            try
            {
                bool v = StartingOptions.Has(StartingOptions.PerkNewWorld);
                if (v != _activeCached)
                {
                    _activeCached = v;
                    DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：文案改写开关 = " + v + "（" + reason + "）");
                }
            }
            catch { }
        }

        private static string NameKeyOf(string perkId) => "dsp_new_world_rep_" + SuffixOf(perkId) + "_name";
        private static string DescKeyOf(string perkId) => "dsp_new_world_rep_" + SuffixOf(perkId) + "_desc";
        private static string FlavorKeyOf(string perkId) => "dsp_new_world_rep_" + SuffixOf(perkId) + "_flavor";

        private static string SuffixOf(string perkId)
        {
            switch (perkId)
            {
                case "NW_LOYAL": return "loyal";
                case "NW_SCHEDULED": return "scheduled";
                case "NW_ASSEMBLY": return "assembly";
                case "SEC_SURPLUS": return "surplus";
                case "SEC_REQUISITION": return "requisition";
                case "NW_REPENTANCE": return "repentance";
                case "NW_RESTRICTED": return "restricted";
                case "NW_REEDUCATION": return "reeducation";
                case "NW_VETO": return "veto";
                case "NW_TWOPLUSTWO": return "twoplustwo";
                default: return null;
            }
        }

        private static bool IsOurTier(string perkId) => SuffixOf(perkId) != null;

        /// <summary>某档是否已解锁（特质没选就一律 false）。</summary>
        internal static bool Unlocked(string perkId)
        {
            if (!Active) return false;
            try { return StoreReputation.IsPerkUnlocked(perkId); }
            catch { return false; }
        }

        // ------------------------------------------------------------------ 派系改名 / 档位表

        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.InitReputation))]
        internal static class InitPatch
        {
            private static void Postfix() { Repaint("新档"); }
        }

        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.CreatePerks))]
        internal static class CreatePerksPatch
        {
            private static void Postfix(string factionId, ref List<StoreReputationPerk> __result)
            {
                if (!Active || factionId != FactionId) return;
                try
                {
                    var list = new List<StoreReputationPerk>();
                    // 20 仁爱部盈余 / 0 征用令：沿用原版 perk（原版派商人的代码认这两个 id）
                    list.Add(StoreReputationPerk.SecSurplus());
                    list.Add(StoreReputationPerk.SecRequisition());
                    foreach (var t in OwnTiers)
                    {
                        list.Add(new StoreReputationPerk
                        {
                            perkId = t.Id,
                            perkThreshold = t.Threshold,
                            perkType = t.Type,
                            iconName = "Referal",
                        });
                    }
                    __result = list;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 美丽新世界：重排仁爱部档位失败 " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.AddMissingPerksAfterLoad))]
        internal static class AfterLoadPatch
        {
            private static void Postfix() { Repaint("读档"); }
        }

        /// <summary>把存档里那张旧表换掉：剔掉原版 SEC_* 档位（保留我们这两个），补上新档位，再改名。</summary>
        private static void Repaint(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.storeReputations == null) return;
                int removed = 0, added = 0;

                foreach (var rep in store.storeReputations)
                {
                    if (rep == null || rep.factionId != FactionId) continue;

                    // 本地化没取到（返回 key）就**别覆盖**：宁可先留着原版名字等下一次重刷，
                    // 也不能把 `dsp_new_world_faction` 这种键写进 factionDisplay（会被存档序列化）。
                    string renamed = Txt.Get(FactionNameKey);
                    if (!string.IsNullOrEmpty(renamed) && renamed != FactionNameKey) rep.factionDisplay = renamed;

                    if (rep.perks == null) rep.perks = new List<StoreReputationPerk>();
                    removed += rep.perks.RemoveAll(p => p != null && p.perkId != null
                                                       && p.perkId.StartsWith("SEC_", StringComparison.Ordinal)
                                                       && !IsOurTier(p.perkId));

                    foreach (var t in OwnTiers)
                    {
                        if (rep.perks.Exists(p => p != null && p.perkId == t.Id)) continue;
                        rep.perks.Add(new StoreReputationPerk
                        {
                            perkId = t.Id,
                            perkThreshold = t.Threshold,
                            perkType = t.Type,
                            iconName = "Referal",
                        });
                        added++;
                    }
                    foreach (var vanilla in new[] { StoreReputationPerk.SecSurplus(), StoreReputationPerk.SecRequisition() })
                    {
                        if (rep.perks.Exists(p => p != null && p.perkId == vanilla.perkId)) continue;
                        rep.perks.Add(vanilla);
                        added++;
                    }
                }

                StoreReputation.UpdateReputation();
                ApplyAssembly();
                SpawnEducation(reason);
                if (removed > 0 || added > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 美丽新世界（" + reason + "）：仁爱部档位重排，剔掉原版 " + removed
                              + " 档、补上 " + added + " 档");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：整理仁爱部档位失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------------ 档位文案

        [HarmonyPatch(typeof(StoreReputationPerk), nameof(StoreReputationPerk.GetLocalizedPerkName))]
        internal static class PerkNamePatch
        {
            private static void Postfix(StoreReputationPerk __instance, ref string __result)
            {
                OverrideLocalized(__instance, NameKeyOf, ref __result);
            }
        }

        [HarmonyPatch(typeof(StoreReputationPerk), nameof(StoreReputationPerk.GetLocalizedDescription))]
        internal static class PerkDescPatch
        {
            private static void Postfix(StoreReputationPerk __instance, ref string __result)
            {
                OverrideLocalized(__instance, DescKeyOf, ref __result);
            }
        }

        /// <summary>原版档位没有 flavor 文案；我们自己的档位用 owner 2026-11-23 给的原文
        /// （`dsp_new_world_rep_*_flavor`），读不到才退回空串（不留原始 key）。</summary>
        [HarmonyPatch(typeof(StoreReputationPerk), nameof(StoreReputationPerk.GetLocalizedFlavorText))]
        internal static class PerkFlavorPatch
        {
            private static void Postfix(StoreReputationPerk __instance, ref string __result)
            {
                if (!Active || __instance == null) return;
                if (!IsOurTier(__instance.perkId)) return;
                OverrideLocalized(__instance, FlavorKeyOf, ref __result);
            }
        }

        private static void OverrideLocalized(StoreReputationPerk perk, Func<string, string> keyOf, ref string result)
        {
            if (!Active || perk == null) return;
            // ⚠ 2026-11-23：`SuffixOf` 返回 null 时 keyOf 会拼出 `dsp_new_world_rep__name` 这种空档位键，
            // 游戏本地化每次都要报一条 `Localization key ... not found`（日志噪音 + 白查一次表）。
            // 先判掉「不是我们这一档」再拼键。
            if (!IsOurTier(perk.perkId)) return;
            string key = keyOf(perk.perkId);
            if (key == null) return;
            try
            {
                string text = Txt.Get(key);
                if (!string.IsNullOrEmpty(text) && text != key) result = text;
            }
            catch { }
        }

        // ------------------------------------------------------------------ 100 忠诚

        /// <summary>别家的负声望一律不生效（含原版自带的惩罚入口）。</summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputation), new[] { typeof(double) })]
        internal static class LoyalInstancePatch
        {
            private static bool Prefix(StoreReputation __instance, double modValue)
            {
                return !BlockNegative(__instance, modValue);
            }
        }

        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModReputationRaw), new[] { typeof(double) })]
        internal static class LoyalRawPatch
        {
            private static bool Prefix(StoreReputation __instance, double modValue)
            {
                return !BlockNegative(__instance, modValue);
            }
        }

        /// <summary>我们自己的「否决」扣声望也要走实例方法，用一个开关放行，别被「忠诚」自己拦掉。</summary>
        private static bool _bypassLoyal;

        private static bool BlockNegative(StoreReputation rep, double modValue)
        {
            if (_bypassLoyal || rep == null || modValue >= 0.0) return false;
            if (!Unlocked("NW_LOYAL")) return false;
            return rep.factionId != FactionId;
        }

        // ------------------------------------------------------------------ 40 集会场所

        /// <summary>别家 0 点 / 20 点的档位一律常开（原版那些档位只在声望够时才 isUnlocked）。</summary>
        private static void ApplyAssembly(bool log = false)
        {
            if (!Unlocked("NW_ASSEMBLY")) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.storeReputations == null) return;
                int n = 0;
                foreach (var rep in store.storeReputations)
                {
                    if (rep == null || rep.factionId == FactionId || rep.perks == null) continue;
                    foreach (var perk in rep.perks)
                    {
                        if (perk == null) continue;
                        if (perk.perkThreshold != 0 && perk.perkThreshold != 20) continue;
                        if (perk.isAlwaysActive) continue;
                        perk.isAlwaysActive = true;
                        n++;
                    }
                }
                if (n > 0 || log)
                    DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：集会场所生效，其他派系 0/20 档常开（" + n + " 条）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：集会场所处理失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------------ -80 否决

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                RefreshActiveCache("换天");
                if (!ActiveCached) return;
                Repaint("换天");
                TryVeto("换天");
            }
        }

        private const string VetoDayKey = "dsp_new_world_veto_day";

        private static void TryVeto(string reason)
        {
            if (!Unlocked("NW_VETO")) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.storeReputations == null) return;
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                if (today >= 0 && ModData.GetInt(VetoDayKey, -1) == today) return;   // 一天只扣一次

                _bypassLoyal = true;   // 「忠诚」不拦我们自己这一刀
                try
                {
                    foreach (var rep in store.storeReputations)
                    {
                        if (rep == null || rep.factionId == FactionId) continue;
                        rep.ModReputationRaw(-5.0);
                    }
                }
                finally { _bypassLoyal = false; }

                if (today >= 0) ModData.SetInt(VetoDayKey, today);
                StoreReputation.UpdateReputation();
                DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：否决生效，其他派系各 -5 声望（" + reason + "）");
            }
            catch (Exception e)
            {
                _bypassLoyal = false;
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：否决结算失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------------ 不会检查 / 60 计划内

        /// <summary>「不会检查」：正常一律不排检查；解锁「计划内」(60) 后，只在周一放行「友好谈话」。</summary>

        // ──────────────────────────────────────────────────────────── 检查 → 友好谈话

        /// <summary>
        /// owner 2026-11-23：「选取的时候要将文本中的检查都改为友好谈话」。
        ///
        /// 做法：后置游戏文案的唯一入口 `LocHelper.Get(table, key, arguments)`（LocHelper.cs:24）。
        /// **只改「治安部盘查 / 检查员」那几条**（按 key 白名单），不能无脑全局换字：
        /// 游戏里「检查」还有很多无关用法（放大镜检查物品、贝品鉴定、模组扫描、右键菜单的「检查」按钮、
        /// 戒严事件里的「检查站」……），全换会变成「对香烟盒进行友好谈话」这种病句。
        /// 所以白名单只收：盘查对话、检查员名号、王尔德情报/豁免服务、师傅关于盘查的笔记、SEC_* 声望档。
        /// 中文/繁中先生效，其他语种等 owner 给词。
        /// </summary>
        /// <summary>供 `ModText` 用的包装：把我们自己的文案也过一遍派系名改写。</summary>
        internal static string RenameFactionForText(string text)
        {
            string t = text;
            FriendlyTalkRenamePatch.RenameFactionInText(ref t);
            return t;
        }

        [HarmonyPatch(typeof(LocHelper), "Get", new[] { typeof(string), typeof(string), typeof(object[]) })]
        internal static class FriendlyTalkRenamePatch
        {
            private static void Postfix(string key, ref string __result)
            {
                // 只读缓存值，绝不碰 PlayerStore（见 ActiveCached 的注释）
                if (string.IsNullOrEmpty(__result) || !ActiveCached || _renameBusy) return;
                _renameBusy = true;
                try
                {
                    RenameFactionInText(ref __result);

                    if (!ShouldRename(key)) return;
                    if (__result.IndexOf("检查", StringComparison.Ordinal) >= 0)
                    {
                        __result = __result.Replace("突击检查", "突击谈话")
                                           .Replace("检查员", "谈话员")
                                           .Replace("检查官", "谈话官")
                                           .Replace("检查", "友好谈话");
                    }
                    else if (__result.IndexOf("檢查", StringComparison.Ordinal) >= 0)
                    {
                        __result = __result.Replace("突擊檢查", "突擊談話")
                                           .Replace("檢查員", "談話員")
                                           .Replace("檢查官", "談話官")
                                           .Replace("檢查", "友好談話");
                    }
                }
                catch { }
                finally { _renameBusy = false; }
            }

            /// <summary>
            /// 派系名改写：游戏里「治安部」在各语种的官方叫法 → 1984 官方译本里的「仁爱部」。
            /// 官方译本（已核）：zh 仁爱部 / zh-Hant 仁愛部 / en Ministry of Love / de Ministerium der Liebe /
            /// es Ministerio del Amor / fr Ministère de l'Amour / it Ministero dell'Amore / ja 愛情省（新庄哲夫译）/
            /// ko 애정부 / pl Ministerstwo Miłości / ptBR Ministério do Amor / ru Министерство любви。
            ///
            /// 只换**作为专有名词能安全匹配**的语种：
            ///   zh 治安部、ru Служба безопасности、pl Ochrona、es Seguridad、fr Sécurité、ja 警察。
            /// en/de 的部门名就是普通单词 「Security」，盲换会把 Security Department 变成
            /// 「Ministry of Love Department」这种怪句，所以只换固定搭配；it/ko/ptBR 没抓到官方部门名数据，
            /// 只靠派系显示名（\(factionDisplay\)）已经是官方译名。
            /// </summary>
            internal static void RenameFactionInText(ref string text)
            {
                if (string.IsNullOrEmpty(text)) return;
                string code = "";
                try { code = (LocHelper.GetCurrentLocaleCode() ?? "").ToLowerInvariant(); } catch { }
                if (code.Length == 0) code = "zh";

                if (code.StartsWith("zh"))
                {
                    if (text.IndexOf("治安部", StringComparison.Ordinal) >= 0) text = text.Replace("治安部", "仁爱部");
                    return;
                }
                if (code.StartsWith("ru"))
                {
                    if (text.IndexOf("Служба безопасности", StringComparison.Ordinal) >= 0)
                        text = text.Replace("Служба безопасности", "Министерство любви");
                    return;
                }
                if (code.StartsWith("pl"))
                {
                    if (text.IndexOf("Ochrona", StringComparison.Ordinal) >= 0) text = text.Replace("Ochrona", "Ministerstwo Miłości");
                    return;
                }
                if (code.StartsWith("es"))
                {
                    if (text.IndexOf("Seguridad", StringComparison.Ordinal) >= 0) text = text.Replace("Seguridad", "Ministerio del Amor");
                    return;
                }
                if (code.StartsWith("fr"))
                {
                    if (text.IndexOf("Sécurité", StringComparison.Ordinal) >= 0) text = text.Replace("Sécurité", "Ministère de l'Amour");
                    return;
                }
                if (code.StartsWith("ja"))
                {
                    if (text.IndexOf("警察", StringComparison.Ordinal) >= 0) text = text.Replace("警察", "愛情省");
                    return;
                }
                if (code.StartsWith("en"))
                {
                    text = ReplaceCompound(text, "Security Department", "Ministry of Love", "Ministry of Love Department");
                    text = ReplaceCompound(text, "Security Officer", "Ministry of Love Officer", "Ministry of Love Officer");
                    text = ReplaceCompound(text, "Security Inspector", "Ministry of Love Inspector", "Ministry of Love Inspector");
                    return;
                }
                if (code.StartsWith("de"))
                {
                    text = ReplaceCompound(text, "Sicherheitsbehörde", "Ministerium der Liebe", "Ministerium der Liebe");
                    text = ReplaceCompound(text, "Security-Officer", "Offizier des Ministeriums der Liebe", "Offizier des Ministeriums der Liebe");
                    text = ReplaceCompound(text, "Security-Inspektor", "Inspektor des Ministeriums der Liebe", "Inspektor des Ministeriums der Liebe");
                    text = ReplaceCompound(text, "die Security", "das Ministerium der Liebe", "das Ministerium der Liebe");
                    return;
                }
            }

            private static string ReplaceCompound(string text, string from, string to, string fallback)
            {
                if (string.IsNullOrEmpty(text) || text.IndexOf(from, StringComparison.Ordinal) < 0) return text;
                return text.Replace(from, string.IsNullOrEmpty(to) ? fallback : to);
            }

            /// <summary>
            /// 只换「治安部盘查」这一家子的 key。
            /// （已排除：放大镜/贝品鉴定（`*visual_inspection*`、`*_inspection_slip_*`、`ui_inspection_panel_*`、
            ///  `item_*inspection*`）、模组扫描（`ui_mods_*`、`ui_tooltip_*`）、右键菜单的 `handler_btn_examine`、
            ///  戒严/巡逻事件里的「检查站」（`event_op_*`）、铝盘查个人（`sec_shoot_check_aug`）。）
            /// </summary>
            private static bool ShouldRename(string key)
            {
                if (string.IsNullOrEmpty(key)) return false;
                if (key.StartsWith("dialog_inspection_", StringComparison.Ordinal)) return true;
                if (key.StartsWith("dialog_sec_inspect_", StringComparison.Ordinal)) return true;
                if (key.StartsWith("dialog_lun_duty", StringComparison.Ordinal)) return true;
                if (key.StartsWith("dialog_morning_sec", StringComparison.Ordinal)) return true;
                if (key.StartsWith("rep_perk_SEC_", StringComparison.Ordinal)) return true;
                if (key.StartsWith("sec_inspection_", StringComparison.Ordinal)) return true;
                if (key == "network_SEC_GRACE_desc") return true;
                if (key == "network_INSPECTION_INFORMANT_desc") return true;
                if (key == "intel_mentor_note_inspection_body") return true;
                if (key == "mech_end_sec_reason" || key == "mech_end_sec_desc") return true;
                // 审计 2026-11-26（台账 #32）：夜间日志那三条「明天/两天后/马上要盘查」也走
                // GetLocalizedMechanic → LocHelper.Get（LocHelper.cs:177-180），但 key 不在白名单里，
                // 导致夜里那句「盘查」没被换成「友好谈话」。对应 NightLog.cs:28-41
                // （mech_nightlog_inspection_tomorrow / _2days / _imminent）。
                if (key.StartsWith("mech_nightlog_inspection_", StringComparison.Ordinal)) return true;
                // 审计 2026-11-26 补：同族漏掉的原版键（都走 LocHelper.Get 家族，加白名单即生效）
                if (key.StartsWith("dialog_lun_inspect_", StringComparison.Ordinal)) return true;          // 卢「突击盘查」对白
                if (key.StartsWith("name_", StringComparison.Ordinal)
                    && key.EndsWith("security_inspector", StringComparison.Ordinal)) return true;          // 盘查员名号（普通/可疑/懒惰）
                if (key == "service_inspection") return true;                                             // 盘查预警服务
                if (key.StartsWith("sec_data_action_", StringComparison.Ordinal)) return true;            // 可靠盘查员/额外盘查
                if (key.StartsWith("sec_data_officer_", StringComparison.Ordinal)) return true;           // 治安官页面/卡尔森
                if (key.StartsWith("network_INSPECTION_INFORMANT_", StringComparison.Ordinal)) return true; // 含 title
                if (key.StartsWith("intel_mentor_note_inspection_", StringComparison.Ordinal)) return true;  // 含 title
                return false;
            }
        }

        /// <summary>
        /// 另一条检查入口：`StoreClientManager.HandleShowCaseSecurity()`（StoreClientManager.cs:780-786）——
        /// 展示柜里有严重违禁品 / 赃物时它也会排一名检查员（`CreateInspectionClient(0, fromShowcase: true)`）。
        /// 「不会检查」要算数，这条也得拦住。
        /// </summary>
        private static int _schedLoggedDay = -1;

        /// <summary>
        /// 排期诊断（每天只打一次）：`[DSP] 美丽新世界：检查排期（计划内=…，周一=…）`。
        /// `scheduled` = 是否已取得「计划内」那一档（rep perk id `NW_SCHEDULED`）；
        /// `monday`   = 今天是不是周一（周日为 %7==0）。
        /// </summary>
        private static void LogSchedule(bool scheduled, bool monday)
        {
            try
            {
                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                if (today == _schedLoggedDay) return;
                _schedLoggedDay = today;
                DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：检查排期（计划内=" + (scheduled ? "已取得" : "未取得")
                          + "，周一=" + (monday ? "是" : "否") + "，第 " + today + " 天）");
            }
            catch { }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleShowCaseSecurity))]
        internal static class NoShowcaseInspectionPatch
        {
            // owner 2026-11-26：只有**已取得「计划内」这一档**（NW_SCHEDULED）时才拦展示柜检查；
            // 没取得 → 完全放行原版，让原版按自己的节奏排检查员（到店后仍会被
            // `FriendlyTalkInspectionPatch` 转成「友好谈话」那一支对白）。
            private static bool Prefix() => !Active || !Unlocked("NW_SCHEDULED");
        }
        /// <summary>
        /// 审计 2026-11-26（台账 #33）**改法②**：不再整方法 `return false`。
        ///
        /// 原来整方法拦 ⇒ `dayUntilInspection--`（StoreClientManager.cs:733）根本不执行，倒计时**卡死**在 2，
        /// 于是「线人天天说明天有盘查」。
        /// 现在只拦「塞检查员」那一步：`HandleInspectionClient()` 照常跑完
        /// （递减 + 归零后 `ResetInspection()` 重摇），只是 `AddClient(CreateInspectionClient(...))`
        /// （StoreClientManager.cs:734-745）被我们吞掉。
        /// 检查员特征：`CreateInspectionClient` 造出来的 client `identifier="securityInspector"`、
        /// `clientIntent=INSPECTION`（StoreClientList.cs，CreateInspectionClient 开头几行）。
        ///
        /// ⚠ 只拦本方法内部那两次 AddClient：用 `_inInspectionClient` 标记进出，避免误伤
        /// 展示柜检查（`HandleShowCaseSecurity`，另有自己的补丁）或别的检查员来源。
        /// ⚠ 没取得「计划内」（NW_SCHEDULED）时**完全放行原版节奏**（owner 2026-11-26 修正）。
        /// </summary>
        private static bool _inInspectionClient;

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleInspectionClient))]
        internal static class NoInspectionPatch
        {
            private static void Prefix()
            {
                _inInspectionClient = true;
            }

            private static void Finalizer()
            {
                _inInspectionClient = false;
            }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class NoInspectorAddPatch
        {
            private static int _suppressedDay = -1;

            private static bool Prefix(StoreClient storeClient)
            {
                if (!_inInspectionClient) return true;                 // 不是 HandleInspectionClient 里塞的人
                if (storeClient == null) return true;
                try
                {
                    if (storeClient.clientIntent != StoreClient.ClientIntent.INSPECTION) return true;
                }
                catch { return true; }
                if (!Active) return true;
                try
                {
                    if (!Unlocked("NW_SCHEDULED")) return true;         // 没取得「计划内」→ 原版节奏
                    int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (today < 0) return true;
                    if (DayMath.WeekdayOf(today) == 1) return true;                    // 周一放一名来「友好谈话」
                    if (_suppressedDay != today)
                    {
                        _suppressedDay = today;
                        DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：今天不排检查员（计划内=已取得，周一=否，第 "
                                  + today + " 天）—— 倒计时照常递减，只是不生成检查员");
                    }
                    return false;                                       // 吞掉这一次 AddClient
                }
                catch { return true; }
            }
        }

        /// <summary>
        /// 审计 2026-11-26（台账 #33）：线人「明天有盘查」误报。
        ///
        /// 链条：`NoInspectionPatch` 把 `HandleInspectionClient` 拦了（计划内 + 非周一 → return false）
        ///   ⇒ `dayUntilInspection` 不再递减（StoreClientManager.cs:733），卡在 2；
        ///   而预告 `PlayerStore.HandleInspectionEarlyWarning()`（PlayerStore.cs:1856-1873）读
        ///   `dayUntilInspection == 2` 且 `IsInspectionCountdownActive()`（StoreClientManager.cs:704-715）
        ///   ⇒ 每天都打「明天有盘查」，实际上检查员永远不会来。
        ///
        /// 修法（按审计要求拦「预告入口」本身，而不是只改倒计时递减）：
        /// 给 `IsInspectionCountdownActive()` 加 Postfix —— 在我们会拦检查员的同一条件下（计划内已取得 + 非周一）
        /// 把结果压成 false。这样预告与检查员同步消失；没取得「计划内」时完全放行原版节奏。
        /// 倒计时本身照旧（它只影响这一处判定与面板，不影响别的逻辑）。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.IsInspectionCountdownActive))]
        internal static class NoInspectionWarningPatch
        {
            private static int _warnSuppressedDay = -1;

            private static void Postfix(ref bool __result)
            {
                if (!__result) return;
                if (!Active) return;
                try
                {
                    if (!Unlocked("NW_SCHEDULED")) return;            // 没取得「计划内」→ 原版节奏，不动
                    int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1;
                    if (today < 0) return;
                    bool monday = DayMath.WeekdayOf(today) == 1;
                    if (monday) return;                                // 周一放人 → 预告照打
                    __result = false;
                    if (_warnSuppressedDay != today)
                    {
                        _warnSuppressedDay = today;
                        DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：拦掉盘查预告（计划内=已取得，周一=否，第 " + today
                                  + " 天）—— 检查员已按同一条件拦下，避免「明天有盘查」误报");
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// 「友好谈话」（owner 2026-11-23 定的机制）：
        ///   · 它**照旧走检查流程**，但对白一定走「检查没有问题」那一支（`SecurityDialogInspectionCleared()`），
        ///     不会弹查到违禁品的剧情；
        ///   · 真查到违禁品时，按它们**价值的 20%** 计犯罪度，罪名显示「在谈话中表现不佳」
        ///     （自定义 crime id `dsp_friendly_talk_poor`，`SecData.GetCrimeString` 后置换成我们的文案）。
        ///
        /// 为什么直接拦 `ContrabandHelper.StartInspection(...)`（ContrabandHelper.cs:117）：
        ///   它内部用 `RecursiveInspect` 自己扫盘子（**不经过** `SecurityCheckCounter/DisplayCase`），
        ///   光把那两个取证函数置空截不住它。
        /// </summary>
        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.StartInspection))]
        internal static class FriendlyTalkInspectionPatch
        {
            private static bool Prefix(int personality, bool fromShowcase)
            {
                if (!Active) return true;
                try
                {
                    RunFriendlyTalk(personality, fromShowcase);
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 美丽新世界：友好谈话处理失败，退回原版检查 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>自定义罪名 id（显示文案走 `dsp_new_world_crime_poor`）。</summary>
        internal const string PoorTalkCrimeId = "dsp_friendly_talk_poor";
        private const string PoorTalkCrimeKey = "dsp_new_world_crime_poor";
        private const float PoorTalkCrimeRate = 0.2f;

        private static void RunFriendlyTalk(int personality, bool fromShowcase)
        {
            var items = CollectContraband(personality);
            var sec = PlayerStore.Instance != null ? PlayerStore.Instance.secData : null;
            int found = 0, crimeTotal = 0;
            long valueTotal = 0;

            foreach (var item in items)
            {
                found++;
                long value = 0;
                try { value = item.GetNegociatedValue(); } catch { }
                valueTotal += value;
                int crime = Mathf.RoundToInt(value * PoorTalkCrimeRate);
                if (crime <= 0) continue;
                try { sec?.CommitCrime(PoorTalkCrimeId, crime); crimeTotal += crime; }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 美丽新世界：记犯罪度失败 " + e.Message); }
            }

            // 完事就走：原版「没查到」分支会把客户设成可辞退
            try
            {
                var bp = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();
                if (bp != null) bp.dismissable = true;
            }
            catch { }

            DialogUIManager.Instance.StartDialogue(StoreClientDialogList.SecurityDialogInspectionCleared());

            DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：友好谈话完毕（fromShowcase=" + fromShowcase
                      + "，personality=" + personality + (personality == 2 ? "（懒检查员，未翻垃圾桶）" : "")
                      + "），查到违禁品 " + found + " 件、价值合计 " + valueTotal
                      + "，计入犯罪度 " + crimeTotal + "（罪名：在谈话中表现不佳）");
        }

        /// <summary>按原版检查的目录扫一遍违禁品：主物品栏、柜台、后柜、展示柜、垃圾桶（海报拉下时连暗格）。</summary>
        /// <param name="personality">
        /// 原版检查员性格；**2 = 懒检查员**（`StartInspection` :130 里 `isLazyInspector` 强制置 2）。
        /// 原版 :159 是 `if (personality != 2)` 才扫垃圾桶 —— 懒检查员不翻垃圾。
        /// 这里沿用同一口径，否则友好谈话会比原版多查到垃圾桶里的东西，玩家被判「表现不佳」。
        /// </param>
        private static System.Collections.Generic.List<GameItem> CollectContraband(int personality)
        {
            var result = new System.Collections.Generic.List<GameItem>();
            try
            {
                var emp = EmporiumEntry.Instance;
                if (emp == null) return result;
                ScanContainer(emp.invElement, result);
                ScanContainer(emp.frontInvinvElement, result);
                ScanContainer(emp.backInvinvElement, result);
                ScanContainer(emp.showcaseElement, result);
                // 原版 ContrabandHelper.cs:159-165：性格 2（懒检查员）不翻垃圾桶
                if (personality != 2) ScanContainer(emp.trashInvElement, result);
                bool posterPulled = false;
                try { posterPulled = StorePoster.Instance != null && StorePoster.Instance.isPulled; } catch { }
                if (posterPulled) ScanContainer(emp.hiddenElement, result);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：扫违禁品失败 " + e.Message);
            }
            return result;
        }

        /// <summary>
        /// ⚠ 这里**不能**用 `inventory.GetType().GetProperty("childItems")`：
        /// 那是对「运行时才知道的类型」做反射，模组扫描器会判成 `reflection-external`
        /// （玩家侧直接弹「无法激活此模组 / 使用了清单文件中未声明的权限」，0.9.704 真实事故）。
        /// `GameGridInventory` 与 `GameSlotInventory` 都继承 `GameInventory`，基类上有
        /// `public abstract List<GameItem> childItems { get; }`（GameInventory.cs:17）→ 直接按类型用。
        /// </summary>
        private static void ScanContainer(GameInventory inventory, System.Collections.Generic.List<GameItem> result)
        {
            if (inventory == null) return;
            try
            {
                var children = inventory.childItems;
                if (children == null) return;
                foreach (var item in children) WalkItem(item, result);
            }
            catch { }
        }

        private static void WalkItem(GameItem item, System.Collections.Generic.List<GameItem> result)
        {
            if (item == null) return;
            try
            {
                // ⚠ 2026-12-02 #87：原版 `RecursiveInspect`（ContrabandHelper.cs:355-361）遇到
                //   阻断搜索的容器（走私暗格 / `ITEM_HIDDEN_TAG` / 「没有垃圾」改造后的垃圾桶）是
                //   `CollectConcealed` 之后**直接 return**，根本不进内容。我们以前只豁免了容器**本体**
                //   （`CountsAsContraband` 里的 `IsBlockSearchContainer`），却仍然对子件逐个判 ⇒
                //   「藏起来的东西」照样计 20% 犯罪度，正是玩家报的原始症状（#87 只修了壳）。
                //
                //   ① 顶层就是阻断容器 → 整棵跳过（连本体都不判）；
                if (ContrabandHelper.IsBlockSearchContainer(item)) return;

                //   ② 嵌套在别的物品里的阻断容器 → 把它和它下面的所有后代整批标出来，平铺判定时跳过。
                var blocked = new System.Collections.Generic.HashSet<GameItem>();
                var all = GraphUtils.FindAllChildrenType<GameItem>(item);
                if (all != null)
                {
                    foreach (var c in all)
                    {
                        if (c == null || ReferenceEquals(c, item)) continue;
                        try
                        {
                            if (!ContrabandHelper.IsBlockSearchContainer(c)) continue;
                            blocked.Add(c);
                            var sub = GraphUtils.FindAllChildrenType<GameItem>(c);
                            if (sub == null) continue;
                            foreach (var s in sub)
                            {
                                if (s != null) blocked.Add(s);
                            }
                        }
                        catch { }
                    }
                }

                try { if (!blocked.Contains(item) && CountsAsContraband(item)) result.Add(item); } catch { }

                if (all == null) return;
                foreach (var child in all)
                {
                    if (child == null || ReferenceEquals(child, item)) continue;
                    if (blocked.Contains(child)) continue;
                    try { if (CountsAsContraband(child)) result.Add(child); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// 这一件算不算「友好谈话里的违禁品」。
        ///
        /// ⚠ 2026-12-01 #87：以前只看 `IsTag("CONTRABAND_ITEM_TAG")`，把原版
        /// `ContrabandHelper.RecursiveInspect`（ContrabandHelper.cs:355-373）配的**整套豁免**全丢了。
        /// 而且我们的 `FriendlyTalkInspectionPatch`（NewWorld.cs:703-720）是 Prefix `return false`，
        /// **原版流程整个被跳过** —— `NoTrashInspection` 那两道豁免补丁根本没机会跑，于是
        /// 走私暗格 / 改造垃圾桶 / 锁着的东西全被照计进犯罪度。
        ///
        /// 这里直接复用原版的两个公开判据，不自己重写规则：
        ///   · `ContrabandHelper.IsBlockSearchContainer`（:826-833）—— `ITEM_HIDDEN_TAG` + 走私暗格
        ///     （`IsSmugglerBay`）。⚠ 它还**带着我们的 Postfix**（`NoTrashInspection.BlockSearchPatch`），
        ///     所以「没有垃圾」把垃圾桶改造成暗格时，这里会自动跟着豁免 —— 和原版完全同口径。
        ///   · `ContrabandHelper.InspectItem`（:504-526）—— 逐条实现 `ITEM_BEHIND_LOCK_TAG` /
        ///     `ITEM_HIDDEN_TAG` / `LOCKED_TAG` / `CONTRABAND_LEVEL_NONE` 四条 false 分支。
        ///
        /// 海报暗格（`hiddenElement`）**照旧计入**：`isPulled` 时只是多扫一个容器
        /// （`CollectContraband` :774-776，owner 口径：检查海报暗格本身是对的），
        /// 单个物品身上的 `ITEM_HIDDEN_TAG` 与否仍按原版判。
        ///
        /// ⚠ 赃物（`STOLEN_TAG`）目前我们**不收**（原版收），owner 未定 ⇒ 保持现状：
        ///   下面第一道闸要求必须带 `CONTRABAND_ITEM_TAG`，所以纯赃物仍然不计。
        /// </summary>
        private static bool CountsAsContraband(GameItem item)
        {
            if (item == null) return false;
            try
            {
                // ① 我们不收赃物（owner 未定），所以仍然要求本体的违禁品标签
                if (!item.IsTag("CONTRABAND_ITEM_TAG")) return false;

                // ② 阻断搜索的容器（走私暗格 / 隐藏 / 「没有垃圾」改造后的垃圾桶）→ 原版只记藏匿、不计罪
                if (ContrabandHelper.IsBlockSearchContainer(item)) return false;

                // ③ 原版逐条豁免（闸后 / 上锁 / CONTRABAND_LEVEL_NONE 等）
                if (!ContrabandHelper.InspectItem(item)) return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：违禁品判定失败（按不计入处理）" + e.Message);
                return false;
            }
            return true;
        }

        /// <summary>自定义 crime id 显示成「在谈话中表现不佳」（原版对未知 id 一律显示「其他」）。</summary>
        [HarmonyPatch(typeof(SecData), nameof(SecData.GetCrimeString))]
        internal static class PoorTalkCrimeNamePatch
        {
            private static void Postfix(string crimeID, ref string __result)
            {
                if (crimeID != PoorTalkCrimeId) return;
                try
                {
                    string text = Txt.Get(PoorTalkCrimeKey);
                    if (!string.IsNullOrEmpty(text) && text != PoorTalkCrimeKey) __result = text;
                }
                catch { }
            }
        }


        // ------------------------------------------------------------------ -20 悔过机会

        /// <summary>举报拿到的治安部声望 ×1.5（原版：`CreateStolenReportReward` → `ModSecReputation(contrabandLevel)`）。</summary>
        [HarmonyPatch(typeof(StoreReputation), nameof(StoreReputation.ModSecReputation))]
        internal static class RepentancePatch
        {
            private static void Prefix(ref int amount)
            {
                if (!Unlocked("NW_REPENTANCE") || amount <= 0) return;
                amount = Mathf.RoundToInt(amount * 1.5f);
            }
        }

        // ------------------------------------------------------------------ -40 受限交流

        /// <summary>电话不可用：直接拦掉电话面板的打开。</summary>
        [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.OpenUI))]
        internal static class RestrictedPhonePatch
        {
            private static bool Prefix()
            {
                if (!Unlocked("NW_RESTRICTED")) return true;
                try { StoreUIManager.Instance?.Notify(Txt.Get(DescKeyOf("NW_RESTRICTED"))); } catch { }
                return false;
            }
        }

        // ------------------------------------------------------------------ -60 思想改造

        private const string EducatedKey = "dsp_new_world_educated";

        /// <summary>首次到达 -60 这一档：送「模范公民」+「大嘴巴」两个特质（只送一次）。
        ///
        /// owner 2026-11-23 追加要求：「-60 思想改造触发时，要触发模范公民的 +声望效果」。
        /// 原版「模范公民」那一条 +30 声望写在 `StartingPerkContent.HandleNewGamePerk()`
        /// 的 `if (StartingPerk.IsModelCitizen()) StoreReputation.ModReputationRaw("FACTION_SECURITY", 30);
        /// （`StartingPerkContent.cs:34-37`）—— 只往 `startingPerks` 里塞对象不会触发它，
        /// 所以用「临时列表重放」把那一段单独跑一遍（和 `StarCrossed.GrantRuntime` 同一招）。
        /// </summary>
        private static void SpawnEducation(string reason)
        {
            if (!Unlocked("NW_REEDUCATION")) return;
            try
            {
                if (ModData.GetInt(EducatedKey, 0) == 1) return;
                var store = PlayerStore.Instance;
                if (store == null || store.startingPerks == null) return;

                bool gainedModelCitizen = false;
                foreach (var id in new[] { "model_citizen", "blabbermouth" })
                {
                    if (store.startingPerks.Exists(p => p != null && p.id == id)) continue;
                    var def = PerkDefs.Find(id);
                    if (def == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 美丽新世界：思想改造要送的特质找不到定义 " + id);
                        continue;
                    }
                    store.startingPerks.Add(def);
                    if (id == "model_citizen") gainedModelCitizen = true;
                    DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：思想改造送出特质 " + id + "（" + reason + "）");
                }
                ModData.SetInt(EducatedKey, 1);

                if (gainedModelCitizen) ReplayModelCitizenEffect(reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：思想改造送特质失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把原版「模范公民」的一次性效果单独结算一遍（+30 声望，落在治安部/仁爱部）。
        /// 做法：把 `startingPerks` 临时换成只含这一件的列表 → 调原版那两段结算 → 换回来。
        /// 两段本来就是「按列表里有哪些特质逐个结算」，只含这一件就只会加这一份，不会重复给别的。
        /// </summary>
        private static void ReplayModelCitizenEffect(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.startingPerks == null) return;
                var def = PerkDefs.Find("model_citizen");
                if (def == null) return;

                var saved = store.startingPerks;
                try
                {
                    store.startingPerks = new List<StartingPerk> { def };
                    try { StartingPerkContent.HandleNewGamePerkBeforeItems(); } catch { }
                    try { StartingPerkContent.HandleNewGamePerk(); } catch { }
                }
                finally
                {
                    store.startingPerks = saved;
                }
                DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：模范公民的开局效果已结算（仁爱部声望 +30）（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：结算模范公民 +声望 失败 " + e.Message);
            }
        }

        // ------------------------------------------------------------------ -100 2+2=？

        private const string ExecutedKey = "dsp_new_world_executed";

        /// <summary>
        /// owner 2026-11-23 新稿：「-100 2+2=？ …（到负 100 时触发处决）」。
        ///
        /// 声望变动的唯一漏斗是实例 `StoreReputation.CheckReputation()`（`SetReputation` / `ModReputation`
        /// 改完 `amount` 都会调它，里面还会 clamp 到 [-200,200]），所以挂它的后置就能覆盖所有来源。
        /// 处决直接复用原版结局 `PlayerStore.ExecuteGameOver("execution")`
        /// （`PlayerStore.cs:1533` 那条分支 → `mech_end_execution_reason`），一局只触发一次（ModData 记）。
        /// </summary>
        private static void CheckExecution(string reason)
        {
            if (!Unlocked("NW_TWOPLUSTWO")) return;
            try
            {
                if (ModData.GetInt(ExecutedKey, 0) == 1) return;
                var rep = StoreReputation.GetStoreReputation(FactionId);
                if (rep == null) return;
                int value = rep.GetReputation();
                if (value > -100) return;
                ModData.SetInt(ExecutedKey, 1);
                DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：仁爱部声望 " + value + " ≤ -100（2+2=？）→ 触发处决（" + reason + "）");
                var store = PlayerStore.Instance;
                if (store != null) store.ExecuteGameOver("execution");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 美丽新世界：处决判定失败 " + e.Message); }
        }

        /// <summary>私有方法，按名字挂（无重载）。</summary>
        [HarmonyPatch(typeof(StoreReputation), "CheckReputation")]
        internal static class ExecutionPatch
        {
            private static void Postfix(StoreReputation __instance)
            {
                if (__instance == null || __instance.factionId != FactionId) return;
                CheckExecution("声望变化");
            }
        }

        /// <summary>
        /// 「没选美丽新世界」时把仁爱部改回治安部（owner 2026-11-23 报的 bug：
        /// 本机没选这个特质也会显示仁爱部）。两个来源都要治：
        ///
        ///   ① **进程级静态缓存** `_activeCached`：它只在 `Ensure()` 里刷新，而 Plugin 的
        ///      「开门 / 读档」两处原来用 `if (Has(PerkNewWorld))` 把 `Ensure()` 整个挡掉了 ——
        ///      没选特质的档永远刷不到 false。同一进程里先玩带特质的档、再开/读没选的档，
        ///      所有文案改写补丁（`LocHelper.Get` 后置、`ModText`）就继续把治安部翻成仁爱部。
        ///      → 现在 Plugin 无条件调 `Ensure()`，这里负责把缓存刷成 false。
        ///   ② **存档里的 `StoreReputation.factionDisplay`** 是序列化字段，改名后会被写进档；
        ///      带着这串文字的档（换档、预设、旧档）读进来还是「仁爱部」。
        ///      → 只在「当前显示名 == 我们那句仁爱部」时才改回原版，不碰别的 mod 的改名。
        ///
        /// 另外把档位表也换回原版（存档里带着我们的 NW_* 档时）。
        /// </summary>
        private static void RestoreVanilla(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null || store.storeReputations == null) return;

                string ours = null;
                try { ours = Txt.Get(FactionNameKey); } catch { }
                if (string.IsNullOrEmpty(ours) || ours == FactionNameKey) ours = null;

                string vanilla = null;
                try { vanilla = LocHelper.GetLocalizedClientName("faction_name_security"); } catch { }
                if (string.IsNullOrEmpty(vanilla) || vanilla == "faction_name_security") vanilla = null;

                foreach (var rep in store.storeReputations)
                {
                    if (rep == null || rep.factionId != FactionId) continue;

                    if (ours != null && vanilla != null && rep.factionDisplay == ours)
                    {
                        rep.factionDisplay = vanilla;
                        DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：没选这个特质 → 派系名改回原版「"
                                  + vanilla + "」（" + reason + "）");
                    }

                    bool oursTiers = rep.perks != null && rep.perks.Exists(p => p != null && p.perkId != null
                                                                             && p.perkId.StartsWith("NW_", StringComparison.Ordinal));
                    if (oursTiers)
                    {
                        rep.perks = StoreReputation.CreatePerks(FactionId);
                        StoreReputation.UpdateReputation();
                        DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：没选这个特质 → 档位表换回原版（" + reason + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 美丽新世界：还原原版派系名失败 " + e.Message);
            }
        }

        /// <summary>开局/读档后把该做的都做一遍（Plugin 里调；**没选特质也要调**，见 RestoreVanilla）。</summary>
        internal static void Ensure(string reason)
        {
            RefreshActiveCache(reason);
            if (!ActiveCached)
            {
                RestoreVanilla(reason);
                return;
            }
            Repaint(reason);
            TryVeto(reason);
        }
    }
}
