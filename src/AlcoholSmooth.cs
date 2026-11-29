using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 酒精畅通（0，中性）—— 2026-11-21 设计稿新增，2026-11-27 owner 改成**按类型分比例取代**。
    ///
    /// 设计稿原文：「由于水管水培的盛行，供水系统已经被芦苇、营养果和发酵的荧光莓占领了。
    ///   水管供水中大部分的杂质被淀粉和酒精取代。」
    ///
    /// 定稿口径（owner 2026-11-27，体积守恒、逐类型按比例搬）：
    ///   ① `heavy_metal`：**淀粉**取代 **90%**（酒精不参与，剩 10% 仍是重金属）；
    ///   ② `chemical_contaminant`：**淀粉 40% + 酒精 40%**（合计最多 80%，剩 20% 仍是化学污染）；
    ///   ③ 其他杂质（`microbe` / `organic_waste` / `acid` / `base` / `physical_contaminant` / `mineral`）：
    ///      **酒精**取代 **50%**（矿物也算，owner 明确要求）；
    ///   ④ 只处理**水龙头出水**的瓶装水（`AddWaterPatch.IsFaucetDraw` 门禁不变），
    ///      绝不动 `water` / `starch` / `alcohol` 自身体积。
    ///   **老逻辑作废**：以前是「6 种有害杂质全清零、总体积对半搬进淀粉/酒精」。
    ///
    /// 触发点：原版取水入口 `WaterHelper.AddWater` 的 Postfix（7 参数原始签名），
    ///   只有 `WaterHelper.cs:155/161` 两个 faucet 分支形状匹配（purity = 当天铁锈水/沟渠水纯度）。
    ///
    /// 为什么「其他杂质」是显式列表而不是遍历 `Liquid.Liquids`：液体表里还有 water/starch/alcohol
    /// 等非杂质项，用白名单更稳，也避免以后游戏加新液体时被误搬。
    /// </summary>
    internal static class AlcoholSmooth
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkAlcoholSmooth);

        /// <summary>重金属：淀粉取代比例（owner 2026-11-27 定稿）。</summary>
        private const float HeavyMetalStarchShare = 0.9f;

        /// <summary>化学污染：淀粉取代比例。</summary>
        private const float ChemicalStarchShare = 0.4f;

        /// <summary>化学污染：酒精取代比例（与淀粉合计 80%）。</summary>
        private const float ChemicalAlcoholShare = 0.4f;

        /// <summary>其他杂质：酒精取代比例。</summary>
        private const float OtherAlcoholShare = 0.5f;

        /// <summary>
        /// 「其他杂质」白名单（除 heavy_metal / chemical_contaminant 之外的**全部**杂质）：
        /// microbe / organic_waste / acid / base / physical_contaminant / mineral。
        /// owner 2026-11-27 明确：矿物质也要被取代。
        /// </summary>
        private static readonly string[] OtherContaminants =
        {
            "microbe", "organic_waste", "acid", "base", "physical_contaminant", "mineral"
        };

        /// <summary>
        /// 把 6 种有害杂质换成 starch + alcohol。只由水龙头（tap）出水触发
        /// （`AddWaterPatch.IsFaucetDraw` 门禁），其它取水路径不调用。
        /// 读体积用和 `WaterHelper.RemoveContaminantFromContainer`（WaterHelper.cs:869）同一个 tag 通道。
        ///
        /// ⚠ 2026-11-29 修复（owner 转玩家反馈「半瓶水再接水，原有半瓶也被重新取代」）：
        ///   旧版对**整瓶**杂质按比例搬。原版 `AddWater`（WaterHelper.cs:941-1070）每次只往瓶里
        ///   新增 `num5 = min(addAmount, 容量-现有)` 的体积，其中杂质占比由当天水纯度决定——
        ///   老瓶里的存量不属于这次新增。所以转换范围必须限定在**本次 delta** 上：
        ///   `delta = 接水后总杂质 - 接水前总杂质`（Prefix 记前值、Postfix 算差），
        ///   只对 delta 里的杂质按比例搬，瓶里原有存量（含之前已转出来的 starch/alcohol）不动。
        /// </summary>
        /// <summary>兼容旧调用（整瓶转换，仅供非 faucet 路径手动触发时使用；faucet 路径走带 delta 的重载）。</summary>
        internal static void ReplaceContaminants(GameItem bottle)
        {
            if (!Active || bottle == null) return;
            ReplaceContaminants(bottle,
                ReadPart(bottle, "heavy_metal"),
                ReadPart(bottle, "chemical_contaminant"),
                ReadOtherTotal(bottle));
        }

        internal static void ReplaceContaminants(GameItem bottle, int deltaHeavy, int deltaChem, int deltaOther)
        {
            if (!Active || bottle == null) return;
            if (deltaHeavy <= 0 && deltaChem <= 0 && deltaOther <= 0) return;
            try
            {
                int starchAdd = 0, alcoholAdd = 0;

                // ① 重金属：淀粉取代 90%（只吃本次新增的 deltaHeavy）
                int heavyMove = (int)Math.Floor(deltaHeavy * HeavyMetalStarchShare);
                if (heavyMove > 0)
                {
                    SetPart(bottle, "heavy_metal", Math.Max(0, ReadPart(bottle, "heavy_metal") - heavyMove));
                    starchAdd += heavyMove;
                }

                // ② 化学污染：淀粉 40% + 酒精 40%（只吃 deltaChem）
                int chemStarch = (int)Math.Floor(deltaChem * ChemicalStarchShare);
                int chemAlcohol = (int)Math.Floor(deltaChem * ChemicalAlcoholShare);
                if (chemStarch + chemAlcohol > deltaChem) chemAlcohol = Math.Max(0, deltaChem - chemStarch);   // 兜底：不超过本次新增量
                if (chemStarch + chemAlcohol > 0)
                {
                    SetPart(bottle, "chemical_contaminant", Math.Max(0, ReadPart(bottle, "chemical_contaminant") - chemStarch - chemAlcohol));
                    starchAdd += chemStarch;
                    alcoholAdd += chemAlcohol;
                }

                // ③ 其他杂质：酒精取代 50%。deltaOther 是 6 种合计的本次新增量；
                //   按各项当前瓶内存量占「其他类现有总量」的比例分摊搬出量（存量≈历史累计，足够近似），
                //   保证 moved ≤ otherMoveTotal 且每项不超过自身现有存量（不会把历史存量当本次新增吃掉）。
                int otherMoveTotal = (int)Math.Floor(deltaOther * OtherAlcoholShare);
                if (otherMoveTotal > 0)
                {
                    int otherNow = 0;
                    for (int j = 0; j < OtherContaminants.Length; j++) otherNow += ReadPart(bottle, OtherContaminants[j]);
                    int moved = 0;
                    for (int i = 0; i < OtherContaminants.Length && moved < otherMoveTotal; i++)
                    {
                        string id = OtherContaminants[i];
                        int cur = ReadPart(bottle, id);
                        if (cur <= 0) continue;
                        int share = otherNow > 0 ? (int)((long)otherMoveTotal * cur / otherNow) : 0;
                        share = Math.Min(share, cur);
                        share = Math.Min(share, otherMoveTotal - moved);
                        if (share <= 0) continue;
                        moved += share;
                        SetPart(bottle, id, cur - share);
                    }
                    alcoholAdd += moved;
                }

                // ④ 把搬出来的量加进淀粉 / 酒精（不动 water 自身）
                if (starchAdd > 0) AddPart(bottle, "starch", starchAdd);
                if (alcoholAdd > 0) AddPart(bottle, "alcohol", alcoholAdd);
                if (starchAdd <= 0 && alcoholAdd <= 0) return;

                // 成分变了必须刷新水质特性（WaterHelper.cs:889/:915/:936 同款口径）
                try { WaterFeatureHelper.UpdateWaterFeature(bottle, false); } catch { }

                Debug.Log(Plugin.LogTag + " 酒精畅通：按本次新增量取代（" + (bottle != null ? bottle.identifier : "?") + "）"
                          + " delta重金属=" + deltaHeavy + "→淀粉 +" + starchAdd
                          + "，delta化学=" + deltaChem + "→淀粉/酒精 共 +" + (chemStarch + chemAlcohol)
                          + "，delta其他=" + deltaOther + "→酒精 +" + (alcoholAdd - chemAlcohol)
                          + "；瓶内原有存量未动");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：替换杂质失败 " + e.Message); }
        }

        /// <summary>读某种液体在瓶里的体积（tag 通道与 `WaterHelper.RemoveContaminantFromContainer` 同一套）。</summary>
        private static int ReadPart(GameItem bottle, string liquidId)
        {
            try { return bottle.GetTagReadonly(Liquid.GetCurrentPartFromId(liquidId)).GetInt(); }
            catch { return 0; }
        }

        /// <summary>写某种液体的体积（负值一律按 0 处理）。</summary>
        private static void SetPart(GameItem bottle, string liquidId, int value)
        {
            if (value < 0) value = 0;
            try { bottle.ModifyTag(Liquid.GetCurrentPartFromId(liquidId), st => st.Enable().SetInt(value)); } catch { }
        }

        /// <summary>在某液体现有体积上加。</summary>
        private static void AddPart(GameItem bottle, string liquidId, int delta)
        {
            if (delta <= 0) return;
            try
            {
                bottle.ModifyTag(Liquid.GetCurrentPartFromId(liquidId),
                    st => st.Enable().SetInt(Math.Max(0, st.GetInt() + delta)));
            }
            catch { }
        }

        /// <summary>
        /// 原版取水入口 `WaterHelper.AddWater`（7 参数原始签名，WaterHelper.cs:941）。
        /// **只在「水管水 / 水龙头（tap）出水」时替换杂质** —— 原版唯一两个调用点是
        /// `WaterHelper.cs:155/161` 的 `IsFaucet(t)` 分支：
        ///   `AddWater(s, 1, 9999999, useRange: true, purity, purity)`
        /// 其中 `purity` = `StoreStation.todayRustwaterPurity` 或 `todayGutterflowPurity`。
        /// 其它调用形状（水培机/水瓶/售水机的 `AddWater(container, grade[, amount])`、
        /// 制水分支 `addAmount=-1, useRange:true` 且区间不等、酿酒 `WineHelper.cs:110/158`）
        /// 都不同，因此四个条件同时成立即可认定是水龙头出水。
        /// ⚠ `ReplaceContaminants` 内部**绝不能**再调 `AddWater`，否则递归。
        /// </summary>
        /// <summary>
        /// 诊断开关（2026-11-28，玩家「豹」报「酒精畅通没效果」）：
        /// 这个钩子以前**静默** return，日志里什么都看不到，所以分不清是
        /// 「重载没走到」/「门禁判据过严」/「体积太小 floor 成 0」。
        /// 这里按「结果类型」各打最多 3 条（ModData 计数，不刷屏）。
        /// </summary>
        private const string DiagKey = "dsp_alcohol_smooth_diag";
        private const int DiagPerKind = 3;

        /// <summary>本次 AddWater 调用前，瓶内三组杂质的体积（Prefix 记、Postfix 算 delta）。线程内静态，单线程 UI 调用安全。</summary>
        private static GameItem _pendingBottle;
        private static int _preHeavy, _preChem, _preOther;

        private static int ReadOtherTotal(GameItem bottle)
        {
            int n = 0;
            for (int i = 0; i < OtherContaminants.Length; i++) n += ReadPart(bottle, OtherContaminants[i]);
            return n;
        }

        // ---------------------------------------------------------------- 延迟安装（P0，2026-11-29）
        // ⚠ WaterHelper.AddWater 的 IL 首行 switch 引用 WaterPremadeHelper 静态字典 → 其 cctor →
        //   Liquid.GetCurrentPartFromId → Liquid.cctor → LocHelper → Addressables 未就绪 →
        //   TypeInitializationException 永久缓存。PatchAll 阶段解析它会把整个 mod 拖死（主菜单全空白）。
        //   所以这三个补丁**不挂 [HarmonyPatch] 属性**，改由 DeferredPatches.EnsureAll 在读档/开门时懒挂。
        private static bool _installed;
        internal static bool AlcoholPatchesInstalled => _installed;

        internal static void EnsureInstalled(string reason)
        {
            if (_installed) return;
            try
            {
                var mAdd = AccessTools.Method(typeof(WaterHelper), "AddWater",
                    new[] { typeof(GameItem), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(int), typeof(bool) });
                var mOld = AccessTools.Method(typeof(WaterHelper), nameof(WaterHelper.AddWaterOld));
                if (mAdd == null || mOld == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 酒精畅通：找不到 WaterHelper.AddWater 入口，下次再试");
                    return;
                }
                var harmony = new Harmony(Plugin.ModId + ".alcoholsmooth");
                var bf = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                // AddWaterPatch：Prefix + Postfix 双挂
                harmony.Patch(mAdd,
                    prefix: new HarmonyMethod(typeof(AddWaterPatch).GetMethod(nameof(AddWaterPatch.Prefix), bf)),
                    postfix: new HarmonyMethod(typeof(AddWaterPatch).GetMethod(nameof(AddWaterPatch.Postfix), bf)));
                // EntryDiagPatch：只 Prefix
                harmony.Patch(mAdd,
                    prefix: new HarmonyMethod(typeof(AddWaterEntryDiagPatch).GetMethod(nameof(AddWaterEntryDiagPatch.Prefix), bf)));
                // OldDiagPatch：只 Postfix
                harmony.Patch(mOld,
                    postfix: new HarmonyMethod(typeof(AddWaterOldDiagPatch).GetMethod(nameof(AddWaterOldDiagPatch.Postfix), bf)));
                _installed = true;
                Debug.Log(Plugin.LogTag + " 酒精畅通：AddWater 补丁已懒挂（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 酒精畅通：懒挂失败（下次再试）" + e.Message);
            }
        }

        internal static class AddWaterPatch
        {
            /// <summary>Prefix：只在命中 faucet 签名时记录「接水前」的杂质体积，供 Postfix 算本次 delta。</summary>
            internal static void Prefix(GameItem waterContainer, int grade, int addAmount,
                                       bool useRange, int lowPara, int highPara)
            {
                _pendingBottle = null;
                _preHeavy = _preChem = _preOther = -1;   // -1 = 读取失败标记（见 Postfix 回退）
                try
                {
                    if (!Active || waterContainer == null) return;
                    string why;
                    if (!IsFaucetDraw(grade, addAmount, useRange, lowPara, highPara, out why)) return;
                    _pendingBottle = waterContainer;
                    // ⚠ 2026-11-29 防御性改造：不要在 catch 里清 _pendingBottle——
                    //   一旦 ReadPart 抛异常，旧代码清瓶会导致 Postfix 回退分支把 before 读成 after
                    //   → delta 全 0 → 静默不转换。现在保留瓶子引用，_pre 置 -1 当标记，
                    //   Postfix 发现 -1 就退回整瓶转换（宁可多转存量，不能不转）。
                    //   （审计核查：water_tank 与 6L 水桶走同一个 InitLiquidContainerItem，tag 结构一致，
                    //   ReadPart 实际不会抛异常——这层是防御性兜底。20L 水箱失效的真因仍待玩家日志，
                    //   f6181b4 的三路诊断会暴露。新嫌疑（未证）：water_tank 容量 20,000,000 part
                    //   > AddWater 接满哨兵 9,999,999（WaterHelper.cs:976 num5 = min(addAmount, num4)），
                    //   所以 20L 水箱一次只能接约 10L、永远接不满；但这不破坏 delta 计算，不是根因。）
                    _preHeavy = ReadPart(waterContainer, "heavy_metal");
                    _preChem = ReadPart(waterContainer, "chemical_contaminant");
                    _preOther = ReadOtherTotal(waterContainer);
                }
                catch { /* 保留 _pendingBottle，_pre 留 -1 作为读取失败标记 */ }
            }

            internal static void Postfix(GameItem waterContainer, int grade, int addAmount,
                                        bool useRange, int lowPara, int highPara)
            {
                try
                {
                    if (!Active || waterContainer == null) return;

                    int todayRust = -1, todayGutter = -1;
                    try
                    {
                        var station = StoreStation.Instance;
                        if (station != null)
                        {
                            todayRust = station.todayRustwaterPurity;
                            todayGutter = station.todayGutterflowPurity;
                        }
                    }
                    catch { }

                    string why;
                    if (!IsFaucetDraw(grade, addAmount, useRange, lowPara, highPara, out why))
                    {
                        Diag("未命中（" + why + "）", grade, addAmount, useRange, lowPara, highPara, todayRust, todayGutter, null);
                        return;
                    }

                    // 命中：用 Prefix 记下的「接水前」体积算本次新增 delta（只转换这次接进来的水里的杂质）
                    bool pendingOk = _pendingBottle == waterContainer && _preHeavy >= 0 && _preChem >= 0 && _preOther >= 0;
                    int heavyBefore, chemBefore, otherBefore;
                    if (pendingOk)
                    {
                        heavyBefore = _preHeavy;
                        chemBefore = _preChem;
                        otherBefore = _preOther;
                    }
                    else
                    {
                        // 回退分支：_pendingBottle 对不上（别的 mod 插队/静态残留）或 _pre=-1（Prefix 读取失败）。
                        // ⚠ 2026-11-29：_pre=-1 时绝不能把当前值当 before（那样 delta 永远 0、静默不转换），
                        //   改为退回整瓶转换（旧版行为：宁可多转存量，不能不转）。
                        heavyBefore = ReadPart(waterContainer, "heavy_metal");
                        chemBefore = ReadPart(waterContainer, "chemical_contaminant");
                        otherBefore = ReadOtherTotal(waterContainer);
                        if (_pendingBottle == waterContainer && _preHeavy < 0)
                        {
                            Debug.LogWarning(Plugin.LogTag + " 酒精畅通：接水前杂质读取失败（容器 tag 结构异常？），退回整瓶转换（"
                                           + waterContainer.identifier + "）");
                            _pendingBottle = null;
                            ReplaceContaminants(waterContainer);   // 整瓶重载 = 旧版语义
                            return;
                        }
                        Debug.Log(Plugin.LogTag + " 酒精畅通：Prefix 前值缺失（_pendingBottle 不匹配），按当前值算 delta=0 兜底");
                    }
                    _pendingBottle = null;

                    int deltaHeavy = Math.Max(0, ReadPart(waterContainer, "heavy_metal") - heavyBefore);
                    int deltaChem = Math.Max(0, ReadPart(waterContainer, "chemical_contaminant") - chemBefore);
                    int deltaOther = Math.Max(0, ReadOtherTotal(waterContainer) - otherBefore);

                    Diag("命中", grade, addAmount, useRange, lowPara, highPara, todayRust, todayGutter,
                         "接水前 重金属=" + heavyBefore + "、化学=" + chemBefore + "、其他=" + otherBefore
                         + "；本次新增 delta 重金属=" + deltaHeavy + "、化学=" + deltaChem + "、其他=" + deltaOther);

                    ReplaceContaminants(waterContainer, deltaHeavy, deltaChem, deltaOther);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：取水挂钩失败 " + e.Message); }
            }
        }

        /// <summary>
        /// 诊断①：确认「这个 7 参数重载到底有没有被调用」。
        /// 只有 Prefix 能证明它进过方法体——如果**别的 mod 用 Prefix 把原方法 skip 了**，
        /// 我们的 Postfix 就永远不会跑，玩家看到的正是「完全没反应」。
        /// 所以：看到 Prefix 行但看不到上面的「酒精畅通诊断：AddWater(...)」行 ⇒ 被别人截断了。
        /// </summary>
        internal static class AddWaterEntryDiagPatch
        {
            internal static void Prefix(int grade, int addAmount, bool useRange, int lowPara, int highPara)
            {
                try
                {
                    if (!Active) return;
                    Diag("进入（Prefix 确认调用到达）", grade, addAmount, useRange, lowPara, highPara, -1, -1, null);
                }
                catch { }
            }
        }

        /// <summary>
        /// 诊断②：有些 mod 会改走旧入口 `WaterHelper.AddWaterOld(container, grade, amount)`（WaterHelper.cs:1089）。
        /// 那条路我们**没有**替换逻辑（原版里它已不被 faucet 分支调用），但能帮我们判断
        /// 「水是不是被别的 mod 绕到旧路径了」。
        /// </summary>
        internal static class AddWaterOldDiagPatch
        {
            internal static void Postfix(GameItem waterContainer, int grade, int addAmount)
            {
                try
                {
                    if (!Active) return;
                    Diag("走了 AddWaterOld（旧入口，本特质不覆盖）", grade, addAmount, false, -1, -1, -1, -1,
                         waterContainer != null ? ("容器 " + waterContainer.identifier) : null);
                }
                catch { }
            }
        }

        /// <summary>一次性诊断日志（同类最多 3 条）。</summary>
        private static void Diag(string outcome, int grade, int addAmount, bool useRange,
                                 int lowPara, int highPara, int todayRust, int todayGutter, string extra)
        {
            try
            {
                string key = DiagKey + "|" + outcome;
                int n = ModData.GetInt(key, 0);
                if (n >= DiagPerKind) return;
                ModData.SetInt(key, n + 1);

                // 2026-11-29：从 DiagSwitch 门控放出来——诊断开关默认关，玩家不主动打开的话
                // 这三路一行都没有，「等日志」的排障路被默认配置堵死（第 3 次报「不生效」）。
                // 本身已按同类限次（DiagPerKind=3），无条件打不会刷屏。
                Debug.Log(Plugin.LogTag + " 酒精畅通诊断：AddWater(grade=" + grade + ", addAmount=" + addAmount
                          + ", useRange=" + useRange + ", low=" + lowPara + ", high=" + highPara
                          + ", todayRust=" + todayRust + ", todayGutter=" + todayGutter + ") → " + outcome
                          + (string.IsNullOrEmpty(extra) ? "" : "；" + extra));
            }
            catch { }
        }

        /// <summary>
        /// 水龙头出水的唯一签名（见上方注释）。`9999999` 是原版给「把瓶子接满」的哨兵值，
        /// 只有那两处 faucet 分支用；同时再核对当天的两种水管纯度，避免别的 mod
        /// 恰好用同样形状调 `AddWater` 时误判。`why` 用于诊断日志。
        /// </summary>
        private static bool IsFaucetDraw(int grade, int addAmount, bool useRange, int lowPara, int highPara, out string why)
        {
            why = null;
            if (grade != 1) { why = "grade=" + grade + "，不是 1"; return false; }
            if (addAmount != 9999999) { why = "addAmount=" + addAmount + "，不是接满哨兵 9999999"; return false; }
            if (!useRange) { why = "useRange=false"; return false; }
            if (lowPara != highPara) { why = "low=" + lowPara + " ≠ high=" + highPara; return false; }
            try
            {
                var station = StoreStation.Instance;
                if (station != null
                    && lowPara != station.todayRustwaterPurity
                    && lowPara != station.todayGutterflowPurity)
                {
                    why = "low=" + lowPara + " 既不等于 todayRustwaterPurity(" + station.todayRustwaterPurity
                          + ") 也不等于 todayGutterflowPurity(" + station.todayGutterflowPurity + ")";
                    return false;
                }
            }
            catch { }
            return true;
        }

        // ⚠ 2026-11-24 owner 定稿：「淀粉+酒精不再算，而是改为原版」——
        //   原来这里还挂了一个 `HydroponicHelper.HandleContaminant` 的 Postfix，
        //   把 starch / alcohol 也按原版分档公式扣植物血量（设计稿早期口径「两者都算污染」）。
        //   那条 Postfix 已整段删除：**污染结算完全回到原版**（原版只认那 6 种有害杂质），
        //   淀粉 / 酒精只体现在成分表里，不再扣血、不再压低生长。
        //   于是这个特质的净效果 = 「把难处理的杂质换成不结算的成分」（比早期版本更强，owner 已确认口径）。
    }
}
