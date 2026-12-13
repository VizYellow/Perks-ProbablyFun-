using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 肖申克的救赎：让「墙洞当作展示柜」真正享受原版展示柜的全部判定。
    ///
    /// 反馈的 bug（B 站评论）：贴了纯水标签的小水瓶引不来上层人、61 的优质水只来最低档 100 块的客人、
    /// 右边放灯牌无效、「像是只检索到出售物的具体类型，但没有获取标签和金额」。
    ///
    /// 根因（已反编译核实，ShowcaseHelper）：
    ///   · `GetDisplayCaseType()` 我们已经改成"展示柜 + 墙洞"一起算类型，所以**类型**是对的；
    ///   · 但选客档次靠的是 `GetTypeTotalValue(type)`（按金额挑客户），
    ///     挑水客靠的是 `GetMostCommonWaterTypeInDisplay()`（按水的**标签**认纯水/优质水），
    ///     这两个方法原版**只扫 showcaseElement.childItems**，墙洞里的东西一件都没算 →
    ///     金额恒为 0、标签恒为空 → 永远只来最便宜那一档的客人；
    ///   · `HasShowcaseSpecialItem()` / `HasMerchandise()` / `GetTypeCount()` 同样只扫展示柜，
    ///     所以灯牌（SHOWCASE_SPECIAL_ITEM_TAG）放在墙洞里等于没放。
    ///
    /// 这里把这些判定统统改成「展示柜 + 墙洞」，其余逻辑保持原版口径不变。
    /// </summary>
    internal static class ShawshankShowcase
    {
        /// <summary>
        /// 展示柜 + 墙洞里的所有物品（墙洞只在肖申克生效时算进来）。
        ///
        /// ⚠ 2026-12-13 玩家「。。」报「右边的墙没法吸引顾客」——**墙洞那一侧读错了对象**。
        ///   以前这里读 `entry.hiddenElement`（字段），而墙洞在 `ResizeHole()` 放大到 4×4 / 读档重建之后，
        ///   那个字段指向的是**旧对象**（组件注释里早就写过这个坑，`HoleItems()` 因此改用 `Shawshank.HoleGrid()`）——
        ///   于是金额（`GetTypeTotalValue`）、件数（`GetTypeCount`）、水标签（`GetMostCommonWaterTypeInDisplay`）、
        ///   灯牌（`HasShowcaseSpecialItem`）、有没有货（`HasMerchandise`）全都读到「墙洞里空空如也」，
        ///   表现出来就是「放在墙洞那一侧引不来客人 / 引来的还是最便宜那档」。
        ///   现在统一走 `HoleItems()`（= `Shawshank.HoleGrid()`，活引用，取不到才回退字段）。
        /// </summary>
        internal static List<GameItem> AllDisplayItems()
        {
            var list = new List<GameItem>();
            var entry = EmporiumEntry.Instance;
            if (entry == null) return list;
            try
            {
                if (entry.showcaseElement?.childItems != null) list.AddRange(entry.showcaseElement.childItems);
            }
            catch { }
            if (Shawshank.Active)
            {
                foreach (var it in HoleItems()) if (it != null) list.Add(it);
            }
            return list;
        }

        /// <summary>原版 ShowcaseHelper.CountsAsDisplayType 的等价实现（私有方法，照抄逻辑）。</summary>
        private static bool CountsAsDisplayType(GameItem item, string type)
        {
            if (item == null) return false;
            if (item.GetGameItemType().Contains(type)) return true;
            if (type.Equals("MATERIAL")) return item.IsGameItemType("ENERGY_CELL");
            return false;
        }

        private static long ValueOf(GameItem item)
        {
            try
            {
                return item.GetCurrentValue(useRetailMarkup: false, withChild: true,
                    includeEvents: true, forceMarkup: false, 0L);
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 墙洞算展示柜 ⇒ 也要被查
        // 原版 `ContrabandHelper.StartInspection`（ContrabandHelper.cs:117-160）只在
        // `StorePoster.Instance.isPulled`（海报被掀开）时才 `RecursiveInspect` 墙洞，否则走
        // `CollectConcealed` 当成藏起来的。肖申克把墙洞变成「展示柜」，摆出来的东西就该被查，
        // 否则往墙洞塞违禁品永远不被收缴（B 站评论反馈）。
        // 做法：搜查期间临时把海报置为「已掀开」，搜完立刻还原（不影响画面与存档）。
        [HarmonyPatch(typeof(ContrabandHelper), nameof(ContrabandHelper.StartInspection))]
        internal static class InspectionPatch
        {
            private static bool _prevPulled;
            private static bool _applied;

            private static void Prefix()
            {
                // ⚠ 2026-11-17 玩家「羽丘最速伝説」：「墙洞扩建好像有点问题，如果在里面塞容器的话还是会被发现」。
                //   先把「这次搜查我们是按哪条规则处理的」打出来：
                //     · 肖申克的救赎 → 墙洞视为展示柜 ⇒ 强制掀海报、里面全部按正常搜查（这是特质的既定 downsides）
                //     · 墙洞扩建（SizeOnly）→ **不掀海报**，走原版 `CollectConcealed`，里面算隐藏
                try
                {
                    // ⚠ 2026-12-13：这里以前读 `hiddenElement` 字段（放大到 4×4 / 读档后是旧对象），
                    //   日志会打出「洞里顶层=0」骗人。改读活引用 `Shawshank.HoleGrid()`。
                    var grid = Shawshank.HoleGrid();
                    int holeCount = grid != null ? grid.childItems.Count : -1;
                    bool pulled = false;
                    try { pulled = StorePoster.Instance != null && StorePoster.Instance.isPulled; } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 肖申克：搜查开始 肖申克=" + Shawshank.Active
                              + " 仅扩建=" + Shawshank.SizeOnly + " 海报已掀=" + pulled
                              + " 洞里顶层=" + holeCount + " 件");
                }
                catch { }
                if (!Shawshank.Active) return;
                try
                {
                    var poster = StorePoster.Instance;
                    if (poster == null) return;
                    _prevPulled = poster.isPulled;
                    if (!_prevPulled)
                    {
                        poster.isPulled = true;
                        _applied = true;
                        DiagSwitch.Log(Plugin.LogTag + " 肖申克的救赎：搜查时把墙洞按展示柜处理");
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 肖申克的救赎：搜查前处理失败 " + e.Message); }
            }

            private static void Postfix()
            {
                if (!_applied) return;
                _applied = false;
                try { StorePoster.Instance.isPulled = _prevPulled; } catch { }
            }
        }

        // ---------------------------------------------------------------- 金额（决定客人档次）
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetTypeTotalValue))]
        internal static class TypeTotalValuePatch
        {
            private static bool Prefix(string type, ref int __result)
            {
                if (!Shawshank.Active) return true;
                try
                {
                    long sum = 0;
                    foreach (var it in AllDisplayItems())
                    {
                        if (CountsAsDisplayType(it, type)) sum += ValueOf(it);
                    }
                    __result = (int)sum;
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：展示金额计算失败，回退原版 " + e.Message);
                    return true;
                }
            }
        }

        // ---------------------------------------------------------------- 件数
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetTypeCount))]
        internal static class TypeCountPatch
        {
            private static bool Prefix(string type, ref int __result)
            {
                if (!Shawshank.Active) return true;
                try
                {
                    int n = 0;
                    foreach (var it in AllDisplayItems())
                    {
                        if (it != null && it.GetGameItemType().Contains(type)) n++;
                    }
                    __result = n;
                    return false;
                }
                catch { return true; }
            }
        }

        // ---------------------------------------------------------------- 水的标签（决定来哪种水客）
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetMostCommonWaterTypeInDisplay))]
        internal static class WaterTypePatch
        {
            private static bool Prefix(ref string __result)
            {
                if (!Shawshank.Active) return true;
                try
                {
                    var dict = new Dictionary<string, long>();
                    foreach (var it in AllDisplayItems())
                    {
                        if (it == null || !it.IsTag("WATER")) continue;
                        var feature = WaterFeatureHelper.GetWaterFeature(it);
                        if (feature != null && feature.fakeCondition != null)
                        {
                            string id = feature.fakeCondition.identifier;
                            if (!string.IsNullOrEmpty(id))
                            {
                                if (!dict.ContainsKey(id)) dict[id] = 0;
                                dict[id] += ValueOf(it);
                            }
                        }
                        if (it.IsGameItemType("WATER_RATION"))
                        {
                            if (!dict.ContainsKey(WaterFeatureHelper.BASE_WATER_DISPLAY))
                                dict[WaterFeatureHelper.BASE_WATER_DISPLAY] = 0;
                            dict[WaterFeatureHelper.BASE_WATER_DISPLAY] += ValueOf(it);
                        }
                    }
                    __result = dict.Count == 0
                        ? ""
                        : dict.OrderByDescending(kv => kv.Value).First().Key;
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：水的标签判定失败，回退原版 " + e.Message);
                    return true;
                }
            }
        }

        // ---------------------------------------------------------------- 特殊陈列品（灯牌等）
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HasShowcaseSpecialItem))]
        internal static class SpecialItemPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (!Shawshank.Active) return true;
                try
                {
                    __result = AllDisplayItems().Any(it => it != null && it.IsTag("SHOWCASE_SPECIAL_ITEM_TAG"));
                    return false;
                }
                catch { return true; }
            }
        }

        // ---------------------------------------------------------------- 客人真的要从洞里买东西
        // 玩家反馈：「多吸引一个客户正常生效，但是得放在原有展示柜里面，放在右侧不生效」。
        // 根因：`GetDisplayCaseType()` 我们把墙洞的类型追加进去了（所以"多来一个买家"有了），
        // 但客人**挑货**用的是 `IsShowcaseContainItemById` / `GetShowCaseContainItemCount`
        // （ShowcaseHelper.cs:619-642），这两个原版只遍历 `showcaseElement.childItems` ——
        // 墙洞里的东西它一件都看不见 → 客人来了却买不到东西 → 玩家体感就是「放在右侧不生效」。
        // 这两个后置改成「展示柜里的 + 墙洞里的」，其余口径不变。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.IsShowcaseContainItemById))]
        internal static class ContainItemByIdPatch
        {
            private static void Postfix(string id, ref bool __result)
            {
                if (__result || !Shawshank.Active || string.IsNullOrEmpty(id)) return;
                try
                {
                    foreach (var it in HoleItems())
                    {
                        if (it == null) continue;
                        if (it.identifier != null && it.identifier.Equals(id)) { __result = true; return; }
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetShowCaseContainItemCount))]
        internal static class ContainItemCountPatch
        {
            private static void Postfix(string id, ref int __result)
            {
                if (!Shawshank.Active || string.IsNullOrEmpty(id)) return;
                try
                {
                    foreach (var it in HoleItems())
                    {
                        if (it == null) continue;
                        if (it.identifier != null && it.identifier.Equals(id)) __result++;
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// 墙洞里的物品 —— **必须走 `Shawshank.HoleGrid()`（现取 `hiddenWindow.child`）**，不能读
        /// `EmporiumEntry.hiddenElement` 这个字段。
        ///
        /// owner 2026-11-15 复现定案：「展示牌（霓虹灯牌）放在墙洞无效，普通物品放墙洞有效」。
        /// 根因就是这里：普通物品走 `GetDisplayCaseType()` → 用 `HoleGrid()`（活引用，正常）；
        /// 而展示牌走 `GetDisplayCasePrediction()` → `IsShowcaseContainItemById()` → `HoleItems()`，
        /// 这个方法读的是 **`hiddenElement` 字段**——墙洞被 `ResizeHole()` 重设形状 / 读档重建后，
        /// 那个字段指向的是旧对象，`childItems` 是空的 → 展示牌永远找不到 → 顾客群体里只剩「随机顾客」。
        /// </summary>
        private static List<GameItem> HoleItems()
        {
            var list = new List<GameItem>();
            try
            {
                var grid = Shawshank.HoleGrid();   // 活引用：hiddenWindow.child，取不到才回退字段
                if (grid != null && grid.childItems != null) list.AddRange(grid.childItems);
            }
            catch { }
            return list;
        }

        // ---------------------------------------------------------------- 鉴定客：墙洞里的鉴定书也算「摆出来了」
        // 原版 ShowcaseHelper.cs:263 只在 `GetDisplayedCertificate() != null` 时才把
        // `scavAppraisalRandom` 加进今日来访池；而那个方法（AppraisalRankHelper.cs:369-372）
        // 只扫 `EmporiumEntry.showcaseElement.childItems` —— 墙洞里的证书一件都看不见。
        // 玩家「cinder4kimo」2026-11-18 报：「展示橱窗没有效果，鉴定书放了一周了没人来鉴定」。
        [HarmonyPatch(typeof(AppraisalRankHelper), nameof(AppraisalRankHelper.GetDisplayedCertificate))]
        internal static class DisplayedCertificatePatch
        {
            private static void Postfix(ref GameItem __result)
            {
                if (__result != null || !Shawshank.Active) return;
                try
                {
                    foreach (var it in HoleItems())
                    {
                        if (it == null) continue;
                        bool isCert = false;
                        try { isCert = AppraisalRankHelper.IsCertificate(it); } catch { }
                        if (!isCert) continue;
                        __result = it;
                        DiagSwitch.Log(Plugin.LogTag + " 肖申克：鉴定书放在墙洞里，也按「已陈列」算（"
                                  + (it.identifier ?? "?") + "）");
                        return;
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 肖申克：墙洞鉴定书判定失败 " + e.Message); }
            }
        }

        /// <summary>有没有「真正的商品」（非特殊陈列品）。墙洞里的货也算。</summary>
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HasMerchandise))]
        internal static class MerchandisePatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (!Shawshank.Active) return true;
                try
                {
                    __result = AllDisplayItems().Any(it => it != null && !it.IsTag("SHOWCASE_SPECIAL_ITEM_TAG"));
                    return false;
                }
                catch { return true; }
            }
        }

        // ---------------------------------------------------------------- 暗灯（black_lamp）：墙洞里的暗灯也算
        // 工坊玩家「Alive」2026-12-07：「海报后面只能放商品有买家吸引效果，灯牌、信物、鉴定证书、暗灯这些都没有用」。
        // 排查结论（ShowcaseHelper.GetDisplayCasePrediction 全链路核对）：
        //   · 灯牌（sign_water/food/material/medical/household/firearm…）→ IsShowcaseContainItemById ⇒ 已被 ContainItemByIdPatch 覆盖；
        //   · 信物（scav_token，引来拾荒客 scavGeneral，每件 +20%）→ GetShowCaseContainItemCount ⇒ 已被 ContainItemCountPatch 覆盖；
        //   · 鉴定证书 → AppraisalRankHelper.GetDisplayedCertificate ⇒ 已被 DisplayedCertificatePatch 覆盖；
        //   · **暗灯（black_lamp，引来小偷）→ BlackLampHelper 的三个方法全部只扫 `showcaseElement.childItems`
        //     （BlackLampHelper.cs:93/:127/:161），墙洞里的暗灯一件都看不见 ⇒ 这是真正的漏网**，下面三个补丁补上。
        // 暗灯机制（BlackLampHelper.cs:90-139）：按 LAMP_TARGET_TAG（foodThief/pettyThief/thief）计数，
        //   来访概率 = 盏数 × 基础概率(30/20/10) + 黑市声望/2，封顶 95。补丁只把墙洞的盏数并进去，口径不动。

        /// <summary>墙洞里的暗灯也计入「对某目标的有效盏数」（概率公式的乘数）。</summary>
        [HarmonyPatch(typeof(BlackLampHelper), nameof(BlackLampHelper.GetLampCountForTarget))]
        internal static class LampCountPatch
        {
            private static void Postfix(string targetId, ref int __result)
            {
                if (!Shawshank.Active || string.IsNullOrEmpty(targetId)) return;
                try
                {
                    foreach (var it in HoleItems())
                    {
                        if (it == null || it.identifier != BlackLampHelper.BLACK_LAMP_ID) continue;
                        if (BlackLampHelper.GetTarget(it).Equals(targetId)) __result++;
                    }
                }
                catch { }
            }
        }

        /// <summary>墙洞里的暗灯也生成「邀请」条目（原版只遍历展示柜，墙洞暗灯连条目都不会有）。</summary>
        [HarmonyPatch(typeof(BlackLampHelper), nameof(BlackLampHelper.GetActiveInvitations))]
        internal static class LampInvitationsPatch
        {
            private static void Postfix(List<(string, int)> __result)
            {
                if (!Shawshank.Active || __result == null) return;
                try
                {
                    var seen = new HashSet<string>();
                    foreach (var e in __result) seen.Add(e.Item1);
                    foreach (var it in HoleItems())
                    {
                        if (it == null || it.identifier != BlackLampHelper.BLACK_LAMP_ID) continue;
                        string target = BlackLampHelper.GetTarget(it);
                        if (!seen.Add(target)) continue;   // 同一目标只发一条（原版口径）
                        __result.Add((target, BlackLampHelper.GetChanceForTarget(target)));
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 肖申克：墙洞暗灯邀请判定失败 " + e.Message); }
            }
        }

        /// <summary>tooltip 里「(xx%)」的显示判定：墙洞里的暗灯也算「在陈列位」。</summary>
        // ⚠ IsInDisplayCase 是 private，nameof 引不到，只能写字符串名。
        [HarmonyPatch(typeof(BlackLampHelper), "IsInDisplayCase")]
        internal static class LampDisplayCasePatch
        {
            private static void Postfix(GameItem item, ref bool __result)
            {
                if (__result || !Shawshank.Active || item == null) return;
                try
                {
                    foreach (var it in HoleItems())
                    {
                        if (it == item) { __result = true; return; }
                    }
                }
                catch { }
            }
        }
    }
}
