using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
        // ⚠⚠ 2026-12-18 玩家「q11w2233e / 可能是工业（3837385053）」：
        //   「有这个特质（肖申克的救赎），MOD 商人就不来了，下掉特性就正常了」（手艺品商人 + 电池商人）。
        //   根因：这里以前是 **Prefix 直接算完 + return false**（整段替换原版 GetTypeTotalValue）。
        //   而「可能是工业」用 `BatteryDisplayValue`（Postfix）在 `ShowcaseHelper.CountsAsDisplayType`
        //   上自定义了两个**伪展示类型**：
        //       taotie.probably_industrial.battery_display / taotie.probably_industrial.luxury_display
        //   它的 `BatteryMarket.GetBatteryBuyerId()` / `CraftBuyerId()` 正是靠
        //   `ShowcaseHelper.GetTypeTotalValue("<伪类型>")` 的返回值决定来不来买家（<=0 直接 return null）。
        //   我们整段替换后用的是自己照抄的 `CountsAsDisplayType`，不认识这些伪类型 ⇒ 恒返回 0
        //   ⇒ 两种收购商人永远不生成。任何其它 mod 用同样的「自定义展示类型 + CountsAsDisplayType
        //   Postfix」写法都会中这一枪。
        //   修法：改回**后置累加** —— 先让原版（含其它 mod 的 CountsAsDisplayType 后置补丁）把展示柜
        //   那部分算完，我们只把**墙洞里**的同类物品金额补上去；判定也走原版（已被 mod 改过的）
        //   `CountsAsDisplayType`，不再用我们自己的副本。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetTypeTotalValue))]
        internal static class TypeTotalValuePatch
        {
            private static void Postfix(string type, ref int __result)
            {
                if (!Shawshank.Active) return;
                try
                {
                    long extra = 0;
                    foreach (var it in HoleItems())
                    {
                        if (it == null) continue;
                        if (CountsAsDisplayTypeReal(it, type)) extra += ValueOf(it);
                    }
                    if (extra > 0) __result = (int)Math.Min(int.MaxValue, __result + extra);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：展示金额追加失败 " + e.Message);
                }
            }
        }

        // 原版 `ShowcaseHelper.CountsAsDisplayType` 是 private static，而且可能被别的 mod 后置改过
        // （例如「可能是工业」给电池/手艺品伪类型加的分支）。墙洞要按**同一套被改过的口径**判定，
        // 所以走反射调用原方法，而不是再抄一份逻辑。找不到方法时才退回本地副本。
        private static MethodInfo _countsAsMethod;
        private static bool _countsAsMethodTried;
        private static bool CountsAsDisplayTypeReal(GameItem item, string type)
        {
            if (!_countsAsMethodTried)
            {
                _countsAsMethodTried = true;
                try { _countsAsMethod = AccessTools.Method(typeof(ShowcaseHelper), "CountsAsDisplayType"); }
                catch { _countsAsMethod = null; }
            }
            if (_countsAsMethod != null)
            {
                try { return (bool)_countsAsMethod.Invoke(null, new object[] { item, type }); }
                catch { }
            }
            return CountsAsDisplayType(item, type);
        }

        // ---------------------------------------------------------------- 件数
        // 同「金额」：改回后置累加，不再整段替换（保留其它 mod 对件数口径的改动）。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetTypeCount))]
        internal static class TypeCountPatch
        {
            private static void Postfix(string type, ref int __result)
            {
                if (!Shawshank.Active) return;
                try
                {
                    int n = 0;
                    foreach (var it in HoleItems())
                    {
                        if (it != null && it.GetGameItemType().Contains(type)) n++;
                    }
                    __result += n;
                }
                catch { }
            }
        }

        // 同「金额/件数」的教训（2026-12-18 可能是工业兼容）：不要整段替换。
        // 原版自己算展示柜，我们只把墙洞那一侧的票数追加进去；只有墙洞里**确实有同种水**时才接管，
        // 否则直接放行，避免把别的 mod 对水标签的改动顶掉。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.GetMostCommonWaterTypeInDisplay))]
        internal static class WaterTypePatch
        {
            private static void Postfix(ref string __result)
            {
                if (!Shawshank.Active) return;
                try
                {
                    var dict = new Dictionary<string, long>();
                    foreach (var it in HoleItems())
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
                    if (dict.Count == 0) return;
                    string holeBest = dict.OrderByDescending(kv => kv.Value).First().Key;
                    // 墙洞的最佳水种票数是否压过展示柜当前结果，需要把展示柜那一侧也算一遍；
                    // 这里只在墙洞**有票**时追加：若展示柜原本为空、或墙洞票数严格更大，就采用墙洞结果。
                    if (string.IsNullOrEmpty(__result)) { __result = holeBest; return; }
                    if (holeBest == __result) return;
                    // 比较两侧总价值（原版口径：按同种水的金额累计取最大）
                    long holeVal = dict[holeBest];
                    long shopVal = 0;
                    try
                    {
                        foreach (var it in EmporiumEntry.Instance.showcaseElement.childItems)
                        {
                            if (it == null || !it.IsTag("WATER")) continue;
                            var f = WaterFeatureHelper.GetWaterFeature(it);
                            string id = (f != null && f.fakeCondition != null) ? f.fakeCondition.identifier : null;
                            if (it.IsGameItemType("WATER_RATION")) id = WaterFeatureHelper.BASE_WATER_DISPLAY;
                            if (id != __result) continue;
                            shopVal += ValueOf(it);
                        }
                    }
                    catch { return; }
                    if (holeVal > shopVal) __result = holeBest;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 肖申克：水的标签追加失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 特殊陈列品（灯牌等）
        // 后置 **或** 运算：原版（含其它 mod 的后置）先判展示柜，我们只把墙洞补上，
        // 不再整段替换 —— 整段替换会把别的 mod 给展示柜加的特殊陈列品判定顶掉。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HasShowcaseSpecialItem))]
        internal static class SpecialItemPatch
        {
            private static void Postfix(ref bool __result)
            {
                if (__result || !Shawshank.Active) return;
                try
                {
                    __result = HoleItems().Any(it => it != null && it.IsTag("SHOWCASE_SPECIAL_ITEM_TAG"));
                }
                catch { }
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
            // 2026-12-18 玩家「盾斧猛爆之大解老贝榨」：开了肖申克后，靠「更合理的广告牌 / 灯牌」
            // （工坊 3830874694，`PawnshopBillboards.HangingStorage`）挂门帘上的货没法正常识别价格、
            // 只吸引来中档买家。owner 定：**挂件也算展示柜物品**（影响买家档次与收购商人）。
            // 该 mod 把挂件原件收进自己的 `GameGridInventory`（HangingStorage.Inventory），
            // 物品不在墙洞/展示柜格子里，原版和下面那套都扫不到；这里反射读取、追加进来。
            // 只在该 mod 存在时生效，没有它时一次反射失败后就不再尝试。
            try { list.AddRange(BillboardItems()); } catch { }
            return list;
        }

        // ---------------------------------------------------------------- 灯牌 mod 的挂件（兼容读取）
        // 反编译核实（`D:\psmod\_mods_src\billboards`）：`HangingStorage` 是 internal static，
        // `Inventory` 是 internal static GameGridInventory 字段，`childItems` 就是所有挂在墙上的原件。
        // 用反射而不是引用它的 DLL：没装该 mod 时不能因此让 PatchAll / 类型初始化失败。
        private static FieldInfo _billboardStorageField;
        private static bool _billboardTried;

        private static List<GameItem> BillboardItems()
        {
            var list = new List<GameItem>();
            try
            {
                if (!_billboardTried)
                {
                    _billboardTried = true;
                    // ⚠ 2026-12-19 线上事故（0.9.936 被扫描器整包拒载）：
                    //   原来先把 `AccessTools.TypeByName("…")` 的**结果存进静态字段**，再把那个
                    //   **变量**传给 `AccessTools.Field(变量, "Inventory")` —— 扫描器
                    //   （`ModScanner.cs:1472-1512 TryResolveTypeSource`）只认「静态可解析」的类型：
                    //   `typeof(X)`，或 `TypeByName("字面量")` / `Type.GetType("字面量")`，
                    //   而后者要求字面量**就在参数表达式里**（存进变量后就变成 computed type）。
                    //   代价是整份 mod 被拒绝激活（玩家连游戏都进不去），所以改成 "类型:字段" 字面量形态；
                    //   TypeByName 只留着判断对方 mod 在不在，不再参与取值。
                    try
                    {
                        if (AccessTools.TypeByName("PawnshopBillboards.HangingStorage") != null)
                            _billboardStorageField = AccessTools.Field("PawnshopBillboards.HangingStorage:Inventory");
                    }
                    catch { _billboardStorageField = null; }
                }
                if (_billboardStorageField == null) return list;

                var inv = _billboardStorageField.GetValue(null) as GameGridInventory;
                if (inv != null && inv.childItems != null)
                {
                    foreach (var it in inv.childItems)
                    {
                        if (it != null) list.Add(it);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 肖申克：读取灯牌挂件失败 " + e.Message);
            }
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
        // 同样是后置「或」：原版已有商品就别再算，避免把别的 mod 的判定整段顶掉。
        [HarmonyPatch(typeof(ShowcaseHelper), nameof(ShowcaseHelper.HasMerchandise))]
        internal static class MerchandisePatch
        {
            private static void Postfix(ref bool __result)
            {
                if (__result || !Shawshank.Active) return;
                try
                {
                    __result = HoleItems().Any(it => it != null && !it.IsTag("SHOWCASE_SPECIAL_ITEM_TAG"));
                }
                catch { }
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
