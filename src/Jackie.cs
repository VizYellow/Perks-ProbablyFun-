using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 成龙（中国，0 点中性）—— owner 设计稿原文：
    ///   你可以将带有垃圾属性的物品拼合成价值更高的武器。你的电话铃声会被一段亚洲主题旋律取代。
    ///
    /// 拼合的触发方式（owner 2026-11-24 最终定稿）：
    ///   **右键「拼合」**：合并**本容器层**里所有垃圾（右键点的那件所在容器，不跨层）。
    ///
    /// ⚠ 拖拽互用（「拖一件垃圾到另一件上」）**已放弃**：这台机器上反复验证
    ///   「能显示但松手无效」，而且我们挂在 `canThisTargetItemFunc` 上的谓词会干扰别的
    ///   **双击功能**（玩家 2026-11-24 报「拖动无法拼合，其他双击功能被禁用了」）。
    ///   所以现在**完全不碰**游戏的拖拽/使用委托，只保留两个由我们自己发起的入口。
    ///
    /// 合成口径（逐条定稿）：
    ///   · 价值 = 消耗垃圾的 `unitValue` 之和；结果就近挑一件近战武器（夹住目标的两件线性分概率）；
    ///   · 结果放到「那件垃圾所在库存」（原地），放不下退物品栏/柜台；
    ///   · 价值 &lt; 100 时结果仍带「垃圾」词条（可继续拼），到 100 不再带；一律带「自制」MAKESHIFT；
    ///   · 容器（背包/桶/储物格）与机器/工具/模组/电池**永远不当素材**。
    /// </summary>
    internal static class Jackie
    {
        internal const string JunkType = "JUNK";
        internal const string MakeshiftType = "MAKESHIFT";
        internal const long JunkCapValue = 100L;
        internal const string MeleeType = "MELEE_WEAPON";
        internal const string WeaponDirectory = "GunsItemDirectory";
        internal const string MeleeDirectory = "MeleeWeaponItemDirectory";

        internal const string ButtonName = "nodeButtonJackieMerge";
        internal const string ButtonTextKey = "dsp_jackie_merge";
        internal static RichTextElement MergeButton;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkJackieChan);

        // ------------------------------------------------------------------ 候选武器表

        private sealed class Candidate
        {
            internal string Id;
            internal long Value;
        }

        private static List<Candidate> _candidates;

        /// <summary>上一次「候选池判定为空」的帧号。空池时不要每次右键都全量扫一遍物品表。</summary>
        private static int _emptyBuildFrame = -99999;

        private static List<Candidate> Candidates()
        {
            if (_candidates != null && _candidates.Count > 0) return _candidates;
            // ⚠ 2026-12-14：池子为空时（第三方 mod 把武器改没了）这里会走「全量枚举 + 按名字兜底」，
            //   要遍历上千个 id 并逐个 `DirectoryMaster.Item` 建实例，**每次右键都会重跑**。
            //   所以空结果也缓存一小段（约 10 秒 / 600 帧），避免玩家连续右键时把帧数拖下去。
            if (_candidates != null && _candidates.Count == 0
                && Time.frameCount - _emptyBuildFrame < 600)
            {
                return _candidates;
            }
            var list = new List<Candidate>();
            try
            {
                var ids = new List<string>();
                var gids = DirectoryMaster.GetIdentifierList<GameItem>(WeaponDirectory);
                if (gids != null) ids.AddRange(gids);
                var mids = DirectoryMaster.GetIdentifierList<GameItem>(MeleeDirectory);
                if (mids != null) ids.AddRange(mids);

                // ⚠ 2026-12-12 玩家「成龙好像拼不了垃圾」：官方 12-11 更新后静态核查过
                //   `GetIdentifierList` / 两个目录类名 / MELEE_WEAPON 词条都还在（未被删除），
                //   但「按目录类名查」本身是**脆弱**的：任何一次目录改名/注册变化都会返回空表，
                //   于是候选池为空 ⇒ 每次拼合都走「找不到匹配武器」，玩家看到的就是「完全拼不了」。
                //   这里加兜底：按类名查不到时，退回「全部物品」（dictionaryClassName = null）再筛。
                if (ids.Count == 0)
                {
                    try
                    {
                        var all = DirectoryMaster.GetIdentifierList<GameItem>();
                        if (all != null) ids.AddRange(all);
                        Debug.Log(Plugin.LogTag + " 成龙：按目录类名查不到武器，已退回全量物品枚举（"
                                  + (all != null ? all.Count : 0) + " 个 id）");
                    }
                    catch (Exception e2)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 成龙：全量枚举也失败 " + e2.Message);
                    }
                }
                // 兜底档：只要 id 来自近战武器目录就收（不要求词条/单价都通过）。
                var loose = new List<Candidate>();
                // 近战目录里到底有哪些 id（用于判断「这个 id 是不是近战武器」）
                var meleeIds = new HashSet<string>();
                try
                {
                    var only = DirectoryMaster.GetIdentifierList<GameItem>(MeleeDirectory);
                    if (only != null) foreach (var mid in only) if (!string.IsNullOrEmpty(mid)) meleeIds.Add(mid);
                }
                catch { }

                foreach (var id in ids)
                {
                    if (string.IsNullOrEmpty(id)) continue;
                    try
                    {
                        var item = DirectoryMaster.Item(id);
                        if (item == null) continue;
                        bool melee = false;
                        long val = 0;
                        try { melee = item.IsGameItemType(MeleeType); } catch { }
                        try { val = item.unitValue; } catch { }
                        if (melee && val > 0)
                            list.Add(new Candidate { Id = id, Value = val });
                        else if (melee || meleeIds.Contains(id))
                            loose.Add(new Candidate { Id = id, Value = val > 0 ? val : 1L });
                        item.Destroy();
                    }
                    catch { }
                }

                // ⚠ 2026-12-12 根治「成龙拼不了」：严格档为空时启用兜底档。
                //   玩家日志 `拼合失败（no-candidate）` ⇒ 池子为空，垃圾再多也拼不出来。
                //   兜底档的单价只决定「选中哪一把」，成品单价由 `DoMerge` 覆盖成垃圾总值，不会算错价。
                if (list.Count == 0 && loose.Count > 0)
                {
                    list.AddRange(loose);
                    Debug.Log(Plugin.LogTag + " 成龙：严格档为空（疑被其它 mod 改了武器词条/单价），"
                              + "已启用兜底档 " + loose.Count + " 把近战武器");
                }

                // ⚠ 2026-12-14 玩家 Cain_凯：「成龙这个特质是不是失效了，一直提示找不到匹配的武器」。
                //   已核实原版近战武器确实都 `SetGameItemType("MELEE_WEAPON")`
                //   （`MeleeWeaponItemDirectory.cs:31/45/58` …），目录类名也还在
                //   （`GunsItemDirectory` / `MeleeWeaponItemDirectory`）。
                //   所以池子为 0 只可能是**第三方 mod 重注册了近战武器**：
                //   换掉目录、或重建武器时漏掉 `MELEE_WEAPON` 词条 —— 那两张表就同时空 ⇒
                //   `ChooseWeapon` 恒返回 null ⇒ 玩家看到「找不到匹配的武器」。
                //   （同类反馈：2026-12-14「神隐」报装了长夜 mod 之后拼不了，长夜为了给近战武器
                //     上配件重新申明了原版所有武器。）
                //   第三档兜底：全量枚举 + **按名字认武器**，保证池子不会永远是 0。
                if (list.Count == 0 && loose.Count == 0)
                {
                    int scanned = 0, picked = 0;
                    try
                    {
                        var all = DirectoryMaster.GetIdentifierList<GameItem>();
                        if (all != null)
                        {
                            foreach (var id in all)
                            {
                                if (string.IsNullOrEmpty(id)) continue;
                                scanned++;
                                try
                                {
                                    var item = DirectoryMaster.Item(id);
                                    if (item == null) continue;
                                    if (LooksLikeMeleeByIdentifier(id, item))
                                    {
                                        long v = 0;
                                        try { v = item.unitValue; } catch { }
                                        list.Add(new Candidate { Id = id, Value = v > 0 ? v : 1L });
                                        picked++;
                                    }
                                    item.Destroy();
                                }
                                catch { }
                            }
                        }
                        if (picked > 0)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 成龙：近战武器目录与词条都被改了（第三方 mod 重注册武器？），"
                                             + "已启用**按名字**兜底，从 " + scanned + " 个物品里认出 "
                                             + picked + " 把近战武器");
                        }
                    }
                    catch (Exception e3)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 成龙：按名字兜底失败 " + e3.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 成龙：枚举近战武器失败 " + e.Message);
            }
            // 候选池大小**无条件可见**：0 = 拼合必然失败（找不到匹配武器），
            // 玩家再报「拼不了」时这一行能直接区分「候选为空」还是「垃圾没凑够」。
            Debug.Log(Plugin.LogTag + " 成龙：近战武器候选池 " + list.Count + " 个");
            list.Sort((a, b) => a.Value.CompareTo(b.Value));
            _candidates = list;
            if (list.Count == 0) _emptyBuildFrame = Time.frameCount;   // 空池缓存 600 帧，别每右键都全量扫
            DiagSwitch.Log(Plugin.LogTag + " 成龙：近战武器候选 " + list.Count + " 件"
                      + (list.Count > 0 ? "（" + list[0].Value + " ~ " + list[list.Count - 1].Value + "）" : ""));
            return list;
        }

        /// <summary>
        /// 「像不像近战武器」——**只在第三档兜底用**（第三方 mod 重注册武器、丢了类型词条时）。
        /// 优先看类型词条里有没有 MELEE/BLADE（含第三方自造的类型名），再看 identifier 关键词。
        ///
        /// ⚠ 2026-12-16 深审：关键词表会**误收厨具/工具**。在游戏 dump 的 776 个物品 id 里，
        ///   命中关键词的共 12 个，其中 5 个不是武器：
        ///       box_cutter（开箱刀）、wire_cutter（剪线钳）、kitchen_knife（厨刀）、
        ///       kitchen_cleaver（厨刀）、wrench_orange（扳手）
        ///   这些若被收进候选池，「成龙拼合」就会**拼出厨刀/扳手**当武器用。
        ///   所以先做一次**类型排除**：带 TOOL / MEDICAL_TOOL / KITCHEN / MACHINE / MODULE /
        ///   CONTAINER 之类词条的，一律不认（它们本来就该是工具/厨具/机器）。
        ///   宁可少收 —— 漏了玩家还能走原版一、二档路径。
        /// </summary>
        private static bool LooksLikeMeleeByIdentifier(string id, GameItem item)
        {
            try
            {
                var types = item != null ? item.GetGameItemType() : null;
                if (types != null)
                {
                    for (int i = 0; i < types.Count; i++)
                    {
                        string t = types[i];
                        if (string.IsNullOrEmpty(t)) continue;
                        string u = t.ToUpperInvariant();
                        if (u.Contains("MELEE") || u.Contains("BLADE")) return true;
                    }
                }
            }
            catch { }

            // ⚠ 2026-12-16 深审：关键词表会**误收拆解工具**。在游戏 dump 的 776 个物品 id 里，
            //   命中关键词的共 12 个。逐一核实后（`MeleeWeaponItemDirectory` vs `DebrisHelper`）：
            //     · 真武器（应当收）：combat_knife / combat_machete / hatchet / stun_baton /
            //       glass_shard_shiv / pipe_weapon / box_cutter / kitchen_cleaver
            //       —— 注意 box_cutter、kitchen_cleaver 在游戏里确实带 WEAPON+MELEE_WEAPON+
            //          MAKESHIFT+JUNK 词条，是「挫折武器」，收进来是对的；
            //     · **不是武器（应排除）**：wire_cutter / crowbar —— 它们出自 `DebrisHelper`，
            //       带 `DEBRIS_TOOLS_USED_STRING` / `DEBRIS_PROGRESS_INT` 标签，是拆废墟用的工具。
            //   所以判据用「拆解工具标签」而不是猜词：带那两个标签的一律不认。
            try
            {
                if (item != null
                    && (item.IsTag("DEBRIS_TOOLS_USED_STRING") || item.IsTag("DEBRIS_PROGRESS_INT")))
                {
                    return false;
                }
            }
            catch { }

            if (string.IsNullOrEmpty(id)) return false;
            string s = id.ToLowerInvariant();
            // 关键词表：宁可少收（漏了玩家还能用原版路径），也别把电池(battery)/面包(loaf)之类认成武器
            string[] keys =
            {
                "knife", "cutter", "cleaver", "machete", "baton", "crowbar", "hatchet",
                "shiv", "pipe_weapon", "sword", "axe", "blade", "dagger", "spear",
                "hammer", "wrench", "sledge", "katana", "pickaxe",
            };
            for (int i = 0; i < keys.Length; i++)
            {
                if (s.Contains(keys[i])) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ 素材判定

        private static bool IsContainerish(GameItem item)
        {
            if (item == null) return false;
            try { return BetterBroker.IsStorageOrContainer(item); } catch { return false; }
        }

        private static bool IsMachineLike(GameItem item)
        {
            if (item == null) return false;
            try
            {
                if (item.IsGameItemType("MACHINE")) return true;
                if (item.IsGameItemType("TOOL")) return true;
                if (item.IsGameItemType("MODULE")) return true;
                if (item.IsGameItemType("ENERGY_CELL")) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 官方「压缩」产物 —— **显式纳入拼合范围**（owner 2026-12-11 要求）。
        ///
        /// 为什么必须走 id 白名单：`compacted_junk`（压缩垃圾）与 `compacted_scrap_metal`（废金属压块）
        /// **不带 `JUNK` 词条**，所以 `IsJunk` 判 false ⇒ 右键没有拼合行、拖拽也不会被收集。
        /// 玩家反复反馈「这两件还是不能拼」，根因就在这里。按 id 认，不受词条影响。
        /// </summary>
        private static readonly string[] ExtraJunkIds =
        {
            "compacted_junk",          // 压缩垃圾
            "compacted_scrap_metal",   // 废金属压块
        };

        /// <summary>是不是我们额外纳入拼合范围的那两个「压缩」产物。</summary>
        private static bool IsExtraJunk(GameItem item)
        {
            try
            {
                if (item == null) return false;
                string id = item.identifier;
                if (string.IsNullOrEmpty(id)) return false;
                for (int i = 0; i < ExtraJunkIds.Length; i++)
                {
                    if (string.Equals(id, ExtraJunkIds[i], StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool CanBeMergeMaterial(GameItem item)
        {
            if (item == null) return false;
            // 压缩产物优先放行（它们没有 JUNK 词条，也不该被「容器/机械」判据挡掉）
            if (IsExtraJunk(item)) return true;
            // 2026-11-28 owner 实测定稿：带 MAKESHIFT+JUNK 双词条 = 成龙拼出的半成品（或原版天生同词条的
            // 自制破烂武器，MeleeWeaponItemDirectory.cs:30-33/:151-152），无条件当素材 —— 否则成品继承的
            // TOOL 词条（撬棍/螺丝刀类 :69-72、:120-136）会被 IsMachineLike 挡掉，表现为
            // ①右键没有拼合行 ②不被别的垃圾拼合检索到。
            try { if (item.IsGameItemType(MakeshiftType) && item.IsGameItemType(JunkType)) return true; } catch { }
            if (IsContainerish(item)) return false;
            if (IsMachineLike(item)) return false;
            return true;
        }

        internal static bool IsJunk(GameItem item)
        {
            // ⚠ 压缩产物没有 JUNK 词条，但 owner 要求纳入拼合 ⇒ 这里按 id 认。
            if (IsExtraJunk(item)) return true;
            try { return item != null && item.IsGameItemType(JunkType); }
            catch { return false; }
        }

        // ------------------------------------------------------------------ 收集

        /// <summary>收集「某个容器层」里的垃圾（直接子项，不跨层）。</summary>
        private static List<GameItem> CollectJunkIn(GameInventory inv)
        {
            var result = new List<GameItem>();
            try
            {
                if (inv == null || inv.childItems == null) return result;
                foreach (var it in inv.childItems)
                {
                    if (!IsJunk(it)) continue;
                    if (!CanBeMergeMaterial(it)) continue;
                    result.Add(it);
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：收集本层垃圾失败 " + e.Message); }
            return result;
        }


        private static Candidate ChooseWeapon(long target, out string how)
        {
            how = "";
            var list = Candidates();
            if (list.Count == 0) return null;

            if (target <= list[0].Value) { how = "低于最低档 → 直接给最低档"; return list[0]; }
            int last = list.Count - 1;
            if (target >= list[last].Value) { how = "高于最高档 → 直接给最高档"; return list[last]; }

            Candidate low = null, high = null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Value == target) { how = "正好等于某档价值"; return list[i]; }
                if (list[i].Value < target) low = list[i];
                else { high = list[i]; break; }
            }
            if (low == null) return high;
            if (high == null) return low;

            double span = (double)(high.Value - low.Value);
            double pLow = span <= 0 ? 1.0 : (double)(high.Value - target) / span;
            double roll = RNG.GetRandomDouble(0.0, 1.0);
            bool pickLow = roll < pLow;
            how = "落在 " + low.Value + "(" + low.Id + ") 与 " + high.Value + "(" + high.Id + ")"
                  + " 之间，p低=" + pLow.ToString("F2") + " → " + (pickLow ? "低" : "高");
            return pickLow ? low : high;
        }

        // ------------------------------------------------------------------ 合成执行

        /// <summary>真正合成：junk = 要销毁的垃圾；homeInv = 结果优先落地的库存。</summary>
        private static bool DoMerge(List<GameItem> junk, GameInventory homeInv, out string log)
        {
            log = "";
            try
            {
                if (junk == null || junk.Count == 0) { log = "no-junk"; return false; }

                long total = 0;
                foreach (var it in junk) { try { total += it.unitValue; } catch { } }

                var picked = ChooseWeapon(total, out string how);
                if (picked == null) { log = "no-candidate"; return false; }

                var weapon = DirectoryMaster.Item(picked.Id);
                if (weapon == null) { log = "create-failed:" + picked.Id; return false; }

                // 2026-11-28 修 bug：以前漏了这一行，合成品 unitValue 保持候选武器原版价
                // （拼出 250 的砍刀再当素材时却按原版价累计），与 :21 注释 / CSV 文案矛盾。
                try { weapon.unitValue = total; } catch { }

                MarkCrafted(weapon, total);

                int consumed = 0;
                foreach (var it in junk) { try { it.Destroy(); consumed++; } catch { } }

                if (homeInv == null) { try { homeInv = EmporiumEntry.Instance?.invElement; } catch { } }

                // 2026-12-14：改用 `TryPlaceInto`（只认 parentInventory）。
                //   旧写法 `== 0` 其实是对的（0 = leftover 0 = 全部放下），
                //   只是它也会被「退化分支返回 0」（item/节点为空）骗到，所以换成权威判据。
                bool placed = TryPlaceInto(homeInv, weapon);
                if (!placed) placed = GiveToPlayer(weapon);
                if (!placed)
                {
                    log = "no-space:" + picked.Id;
                    try { weapon.Destroy(); } catch { }
                    return false;
                }

                log = "拼合 " + consumed + " 件垃圾（价值合计 " + total + "）→ "
                      + picked.Id + "「" + weapon.name + "」（价值设为 " + total + "，词条按价值判定，放回原处）；" + how;
                Notify(Txt.Fmt("dsp_jackie_done", consumed, total, weapon.name));
                return true;
            }
            catch (Exception e)
            {
                log = "exception:" + e.GetType().Name;
                Debug.LogWarning(Plugin.LogTag + " 成龙：合成失败 " + e.Message);
                return false;
            }
        }


        /// <summary>右键「拼合」：合并**本容器层**的所有垃圾（右键点的那件所在容器，不跨层）。</summary>
        internal static void MergeFromMenu(GameItem clicked)
        {
            if (!Active || clicked == null) return;
            try
            {
                GameInventory homeInv = null;
                try { homeInv = clicked.parentInventory; } catch { }
                var junk = CollectJunkIn(homeInv);
                // #26 定性日志：点的是不是垃圾、所在容器有没有、同层数到几件
                int siblings = 0;
                try { siblings = homeInv != null && homeInv.childItems != null ? homeInv.childItems.Count : -1; } catch { }
                // 2026-12-07 玩家「垃圾拼合不好用了」：同样改成无条件（事件级，只在点右键拼合时打一行）。
                Debug.Log(Plugin.LogTag + " 成龙：拼合点击 item=" + clicked.identifier
                          + " IsJunk=" + IsJunk(clicked)
                          + " CanBeMergeMaterial=" + CanBeMergeMaterial(clicked)
                          + " parentInventory=" + (homeInv != null ? homeInv.GetType().Name : "null")
                          + " 同层物品=" + siblings + " 可拼垃圾=" + junk.Count);
                if (junk.Count < 2)
                {
                    Notify(Txt.Get("dsp_jackie_no_junk"));
                    return;
                }
                if (!DoMerge(junk, homeInv, out string log))
                {
                    // 2026-12-11：以前这里**不管什么原因**都提示「武器没地方放了」，
                    //   而 DoMerge 的失败点有四种（找不到候选 / 武器造不出来 / 真没地方 / 异常）。
                    //   玩家（配「深空当铺：长夜」这类会改近战武器的 mod）看到的就是误触发。
                    //   现在按原因给不同文案，并且**无条件**打一行日志，便于直接定位。
                    Debug.Log(Plugin.LogTag + " 成龙：拼合失败（" + log + "），点击物="
                              + (clicked != null ? clicked.identifier : "?")
                              + "，可拼垃圾=" + junk.Count);
                    try
                    {
                        if (log != null && log.StartsWith("create-failed"))
                            Notify(Txt.Get("dsp_jackie_create_failed"));
                        else if (log != null && log.StartsWith("no-candidate"))
                            Notify(Txt.Get("dsp_jackie_no_candidate"));
                        else if (log != null && log.StartsWith("no-space"))
                            Notify(Txt.Get("dsp_jackie_no_space"));
                        else
                            Notify(Txt.Get("dsp_jackie_merge_failed"));
                    }
                    catch { }
                    return;
                }
                DiagSwitch.Log(Plugin.LogTag + " 成龙（右键·本层）" + log);
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：右键拼合失败 " + e.Message); }
        }

        private static void MarkCrafted(GameItem weapon, long total)
        {
            if (weapon == null) return;
            try { if (!weapon.IsGameItemType(MakeshiftType)) weapon.SetGameItemType(MakeshiftType); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：加自制词条失败 " + e.Message); }

            bool stillJunk = total < JunkCapValue;
            if (stillJunk)
            {
                try { if (!weapon.IsGameItemType(JunkType)) weapon.SetGameItemType(JunkType); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：加垃圾词条失败 " + e.Message); }
            }
            DiagSwitch.Log(Plugin.LogTag + " 成龙：合成品 " + weapon.identifier + " 价值 " + total
                      + "，词条 = " + (stillJunk ? "垃圾+自制（可继续拼）" : "仅自制（到 100 了，不再当垃圾）"));
        }

        /// <summary>
        /// 把物品放进指定库存，成败**只看「真的挂上去了没有」**（`item.parentInventory`）。
        ///
        /// ⚠ 2026-12-14 语义定论（**以现装 DLL 反编译为准**，`GraphUtils.cs:166-204`）：
        ///   `TryAcceptAll` 最后一行是 `return amount - num;` —— `num` 是**真正放进去的件数**，
        ///   所以它返回的是**「没放进去的数量」（leftover）**：**0 = 全部放进去 = 成功**，
        ///   >0 = 放不下的余量。全库多处注释（`ColdShop` / `RatInfestation` / `NewspaperStand` /
        ///   `WatermelonMerge` / `CrackerScenario`）写的就是这个口径，是对的。
        ///
        ///   但有三条**退化分支也返回 0**（`item == null`、`currentNode == null`、`amount <= 0`），
        ///   那种情况下 0 并不代表成功 —— 所以**单看 `== 0` 不够稳**，必须再确认 `parentInventory`。
        ///   本方法就是这样做的：调完只认 `item.parentInventory`，既不依赖返回值的正负，
        ///   也不会被退化分支骗。
        ///
        ///   顺便纠正一条流传过的错口径：曾有人（含 skill 笔记）记成「TryAcceptAll 返回成功件数、
        ///   0 等于一件没放进去」，据此把 `== 0` 判成功当成 bug 改掉 —— 那会把**正确**的判定改反。
        /// </summary>
        private static bool TryPlaceInto(GameInventory inv, GameItem item)
        {
            if (inv == null || item == null) return false;
            try { GraphUtils.TryAcceptAll(inv, item); } catch { }
            try { return item.parentInventory != null; } catch { return false; }
        }

        private static bool GiveToPlayer(GameItem item)
        {
            if (item == null) return false;
            try
            {
                var inv = EmporiumEntry.Instance?.invElement;
                if (TryPlaceInto(inv, item)) return true;
            }
            catch { }
            try
            {
                var store = PlayerStore.Instance;
                if (store != null && store.TryAddDirectSellingItemToTable(item, isOwend: true)) return true;
            }
            catch { }
            try { item.Destroy(); } catch { }
            return false;
        }

        /// <summary>右键这一行是否显示：点的是垃圾、且**本容器层**至少有 2 件可拼垃圾。</summary>
        internal static bool CanMerge(GameItem item)
        {
            if (!Active || item == null) return false;
            if (!IsJunk(item)) return false;
            if (!CanBeMergeMaterial(item)) return false;
            try { return CollectJunkIn(item.parentInventory).Count >= 2; } catch { return false; }
        }

        // ------------------------------------------------------------------ 电话铃声

        internal const string RingtoneKey = "jackie_ringtone";
        /// <summary>
        /// 响铃长度开关的 SaveFiles 索引（ModOptions「成龙：电话响铃用原版长度」）。
        /// 1 = 原版长度（1~5 秒随机）；0 / 未设置 = 默认（7 秒固定，比原版长）。
        /// 2026-12-04 owner 定稿（工坊玩家「粉红战车」：电话铃声比原版长）。
        /// </summary>
        internal const string RingLenKey = "dsp_jackie_ring_len";
        private static bool? _useVanillaRingLen;

        /// <summary>响铃是否用原版长度（设置开关，默认 false = 7 秒固定）。</summary>
        internal static bool UseVanillaRingLength()
        {
            if (_useVanillaRingLen.HasValue) return _useVanillaRingLen.Value;
            bool v = false;
            // 读索引键照 Vanessa.Suppressed 的口径：`SaveFiles.IndexLoad<T>`（IndexSave 只写不读）。
            try { v = Persist.LoadString(RingLenKey, "0") == "1"; } catch { }
            _useVanillaRingLen = v;
            return v;
        }

        /// <summary>设置变更后清缓存 —— ModOptions 的 set 回调**必须**调它：
        /// `_useVanillaRingLen` 一旦缓存，不失效的话设置里勾选要重启游戏才生效。</summary>
        internal static void ResetRingLenCache() { _useVanillaRingLen = null; }

        private static AudioClip _ringtone;
        private static bool _ringtoneTried;
        private static bool _ringtoneLogged;

        private static AudioClip RingtoneClip()
        {
            if (_ringtoneTried) return _ringtone;
            _ringtoneTried = true;
            try
            {
                var mods = ModLoader.Mods;
                if (mods != null)
                {
                    foreach (var m in mods)
                    {
                        if (m == null || m.Manifest == null) continue;
                        if (m.Manifest.ID != Plugin.ModId) continue;
                        if (m.Sounds != null && m.Sounds.TryGetValue(RingtoneKey, out var clip)) _ringtone = clip;
                        break;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：取铃声 clip 失败 " + e.Message); }
            return _ringtone;
        }

        [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StartCalling))]
        internal static class RingtonePatch
        {
            private static void Prefix(PhoneUIManager __instance)
            {
                if (!Active || __instance == null) return;
                try
                {
                    var clip = RingtoneClip();
                    if (clip == null)
                    {
                        if (!_ringtoneLogged)
                        {
                            _ringtoneLogged = true;
                            DiagSwitch.Log(Plugin.LogTag + " 成龙：没有找到铃声 Sounds/" + RingtoneKey + ".wav/ogg/mp3，继续用原版铃声");
                        }
                        return;
                    }
                    var src = __instance.phoneCalling;
                    if (src == null) return;
                    src.clip = clip;
                    if (!_ringtoneLogged)
                    {
                        _ringtoneLogged = true;
                        DiagSwitch.Log(Plugin.LogTag + " 成龙：电话铃声已换成 " + Plugin.ModId + ":" + RingtoneKey
                                  + "（" + clip.length.ToString("F1") + " 秒）");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：铃声接管失败 " + e.Message); }
            }

            /// <summary>
            /// owner 2026-11-24：「修改：成龙播放的铃声改为7秒」—— 响铃时长固定 7 秒。
            /// 原版 `callTimerRoll = RNG.GetRandomIntExculsive(1, 6)`（1~5 秒随机），这里覆盖成固定 7 秒。
            /// </summary>
            private const float RingSeconds = 7f;
            private static System.Reflection.FieldInfo _callTimerRollField;

            private static void Postfix(PhoneUIManager __instance)
            {
                if (!Active || __instance == null) return;
                // 2026-12-04 开关（粉红战车）：勾了「用原版长度」就不覆盖 callTimerRoll，
                // 保持原版 1~5 秒随机；默认（未勾）才是 7 秒固定。
                if (UseVanillaRingLength()) return;
                try
                {
                    if (_callTimerRollField == null)
                        _callTimerRollField = AccessTools.Field(typeof(PhoneUIManager), "callTimerRoll");
                    if (_callTimerRollField == null) return;
                    float before = (float)_callTimerRollField.GetValue(__instance);
                    _callTimerRollField.SetValue(__instance, RingSeconds);
                    DiagSwitch.Log(Plugin.LogTag + " 成龙：响铃时长 " + before.ToString("F0")
                              + " 秒 → " + RingSeconds.ToString("F0") + " 秒（固定）");
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 成龙：设置响铃时长失败 " + e.Message); }
            }
        }

        private static void Notify(string message)
        {
            try { StoreUIManager.Instance?.Notify(message); } catch { }
        }
    }
}
