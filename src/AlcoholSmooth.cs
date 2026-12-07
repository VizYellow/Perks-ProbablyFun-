using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 酒精畅通（0，中性）—— 2026-11-21 设计稿新增。
    ///
    /// 设计稿原文：「由于水管水培的盛行，供水系统已经被芦苇、营养果和发酵的荧光莓占领了。
    ///   水管供水中大部分的杂质被淀粉和酒精取代。」
    ///
    /// ============================================================ owner 2026-12-02 口径变更
    /// **改法换成「直接改各个等级下的水管产出水的成分」**，不再「接水后把杂质替换成淀粉/酒精」（老实现）。
    ///
    /// · 老实现在 `WaterHelper.AddWater` 的 Postfix 上做事：先让原版按分布表把杂质灌进瓶里，
    ///   再把刚灌进去的杂质按比例抠出来换成 starch / alcohol。缺点：
    ///     ① 只有「摇瓶子接水」这条路生效（`IsFaucetDraw` 签名门禁），水培隐藏水槽等
    ///        其它走 AddWater 的地方得各自补调；
    ///     ② 换出来的量是按 floor 一位一位搬的，瓶里会残留一堆 0 头杂质量；
    ///     ③ 只要原版哪天改了 AddWater 形状，门禁就失配（历史上反复报「没效果」）。
    /// · 新实现直接在**产水源头**改：把酒精畅通要取代的那些杂质，从各等级水管的
    ///   `WaterPremadeHelper` 分布表里搬到 starch / alcohol 名下。之后**水龙头接水**
    ///   出来的水，成分天然就是「酒精 + 淀粉」，不需要事后搬家，也不需要派发 delta。
    ///   非水龙头调用（`FillWith*` / 商人带来的水等）在调用期间临时换回原版表，保持原版。
    ///
    /// 改的是**分布表的条目比例**（把杂质那一份挪到 starch / alcohol 名下），总占比守恒 ——
    ///   因此 `AddWater` 里 `num10 = num5 - num9`（杂质总量）那一套分配不会被撑破。
    ///   `WaterPremadeHelper` 的 5 张表都是 `public static readonly`，指针不动、原地改值，
    ///   别的 mod 就算先拿到了引用也照样读到新值。
    ///
    /// 定稿比例（owner 2026-11-27，按类型分比例取代；换成新改法后比例口径不变）：
    ///   ① `heavy_metal`：**淀粉**取 90%（酒精不参与，余下重金属留在表里）；
    ///   ② `chemical_contaminant`：**淀粉 40% + 酒精 40%**（合计 80%，余 20% 仍算化学污染）；
    ///   ③ 其他杂质（`microbe` / `organic_waste` / `acid` / `base` / `physical_contaminant` / `mineral`）：
    ///      **酒精**取 50%（矿物也算，owner 明确要求）；
    ///   ④ 只动这 6 类有害杂质，`water` 自身、以及表里本来没有的项一律不碰。
    ///
    /// 覆盖的表（`AddWater` 的 grade → 表映射，见 `WaterHelper.cs:940-960` 的 switch）：
    ///   · `waterContaminantDistribution`        ← grade 0 / 1 / 3（纯净水 / 高品质水 / 幽靈水；
    ///      **水龙头接水用的就是 grade 1**，见 `WaterHelper.cs:152-161`）
    ///   · `rustWaterContaminantDistribution`    ← grade 4（`FillWithRustWater`，见 `WaterHelper.cs:1239-1241`）
    ///   · `gutterflowContaminantDistribution`   ← grade 5 / 默认（沟渠水）
    /// 刻意不改 `baseWaterContaminantDistribution`（grade 2 = 商人基础水 / 配给 / 酿酒）。
    /// water 表还和其它非水龙头路径（grade 0/1/3）共用，所以 `AddWater` 的 Prefix/Postfix
    /// 会在非水龙头调用期间临时换回原版表，调用结束再换回来（判据见 `AddWaterPatch`）。
    ///
    /// 生效条件：只在「本局开始前就勾了酒精畅通」时改（`StartingOptions.Has`）。
    ///   改完一直有效；新开一局若没勾该特质，会先把表还原成原版再重算（见 `Apply` 的 `enabled` 分支）。
    ///   原版值在第一次动手前快照进 `_vanilla`，还原不靠硬编码常量。
    /// </summary>
    internal static class AlcoholSmooth
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkAlcoholSmooth);

        /// <summary>重金属：改由淀粉承载的比例（owner 2026-11-27 定稿）。</summary>
        private const float HeavyMetalStarchShare = 0.9f;

        /// <summary>化学污染：改由淀粉承载的比例。</summary>
        private const float ChemicalStarchShare = 0.4f;

        /// <summary>化学污染：改由酒精承载的比例（与淀粉合计 80%）。</summary>
        private const float ChemicalAlcoholShare = 0.4f;

        /// <summary>其他杂质：改由酒精承载的比例。</summary>
        private const float OtherAlcoholShare = 0.5f;

        /// <summary>
        /// 「其他杂质」白名单（除 heavy_metal / chemical_contaminant 之外的**全部**杂质）：
        /// microbe / organic_waste / acid / base / physical_contaminant / mineral。
        /// owner 2026-11-27 明确：矿物质也要被取代。
        /// 注意 base / acid / microbe 这些在产水分布表里本来就很少出现，
        /// 表里没有的项自然跳过（见 `Migrate`），不会凭空造出杂质来转。
        /// </summary>
        private static readonly string[] OtherContaminants =
        {
            "microbe", "organic_waste", "acid", "base", "physical_contaminant", "mineral"
        };

        /// <summary>
        /// 被改写的分布表（懒取，取不到就跳过——本地化未就绪时静态构造会抛）。
        ///
        /// 覆盖三张表（`AddWater` 的 grade → 表映射，见 `WaterHelper.cs:940-960`）：
        ///   · `waterContaminantDistribution`      ← grade 0 / 1 / 3；水龙头接水走 grade 1
        ///     （`WaterHelper.cs:152-161`），**必须**改这张表，否则接水没有效果。
        ///   · `rustWaterContaminantDistribution`  ← grade 4（`FillWithRustWater`，`WaterHelper.cs:1239-1241`）。
        ///   · `gutterflowContaminantDistribution` ← grade 5 / 默认（沟渠水）。
        ///
        /// 刻意**不**改 `baseWaterContaminantDistribution`（grade 2）：商人基础水 / 配给倒瓶 /
        /// 酿酒加水都走这张表，必须保持原版分布。
        ///
        /// water 表同时被非水龙头路径（grade 0/1/3：商人纯净水 / 高品质水 / 配给等）共用，
        /// 那些调用不能吃到酒精畅通。为此 `AddWaterPatch` 在「本次调用不是水龙头接水」时
        /// （`useRange == false` 或 `lowPara != highPara`）把这张表的内容临时换成 `_vanilla`
        /// 快照，调用返回后再还原成改写后的版本。
        ///
        /// `ghostwaterContaminantDistribution` 不在此列：原版 `AddWater` 的 switch 从没用过它，
        /// 改它没有实际效果。
        /// </summary>
        private static readonly string[] TableNames =
        {
            "waterContaminantDistribution",          // grade 0 / 1 / 3（水龙头 = grade 1）
            "rustWaterContaminantDistribution",      // grade 4
            "gutterflowContaminantDistribution",     // grade 5 / 默认
        };

        /// <summary>原版分布表快照：表名 → (液体 currentPart → 原占比)。第一次动手前拍，之后只读。</summary>
        private static readonly Dictionary<string, Dictionary<string, float>> _vanilla =
            new Dictionary<string, Dictionary<string, float>>();

        /// <summary>`_appliedEnabled` = 当前这批表的形态是不是「已按酒精畅通改过」。</summary>
        private static bool _appliedEnabled;
        private static bool _applied;

        // ---------------------------------------------------------------- 对外入口

        /// <summary>
        /// 把各等级水管产水的杂质分布改写成「淀粉 / 酒精」。
        /// 幂等：同一局里重复调用只会重算一遍同样的值（成本极低，只在读档/开门/开局跑）。
        /// 只有勾了酒精畅通才改；没勾（例如新开一局没选）会把表还原成原版。
        /// </summary>
        internal static void Apply(string reason)
        {
            bool want = Active;
            if (_applied && _appliedEnabled == want) return;
            ApplyCore(want, reason);
        }

        /// <summary>
        /// 新局钩子用：**不信任** `_appliedEnabled` 缓存，无条件按当前特质重算一遍。
        /// 理由：新局里 `startingPerks` 是 `StartNewGame()` 方法体内才绑定上去的，
        ///   这之前跑到的那次 `Apply` 可能还没看到酒精畅通。只在 `StartNewGame` 后置调，成本可以忽略。
        /// </summary>
        internal static void ForceApply(string reason)
        {
            ApplyCore(Active, reason);
        }

        private static void ApplyCore(bool want, string reason)
        {
            try
            {
                int touched = 0;
                for (int i = 0; i < TableNames.Length; i++)
                {
                    var table = GetTable(TableNames[i]);
                    if (table == null) continue;            // 静态构造还没就绪 → 下次再来
                    Snapshot(TableNames[i], table);
                    RestoreFromSnapshot(TableNames[i], table);
                    if (want) Migrate(table);
                    touched++;
                }
                if (touched == 0) return;
                _applied = true;
                _appliedEnabled = want;
                DiagSwitch.Log(Plugin.LogTag + " 酒精畅通：水管产水分布已"
                          + (want ? "改写为淀粉/酒精" : "还原为原版（未勾该特质）")
                          + "（" + touched + " 张表；" + reason + "）" + RatioSummary());
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：改写产水分布失败 " + e.Message); }
        }

        /// <summary>
        /// 诊断尾巴：把改写后主要两张表里 starch / alcohol 的占比回读出来，拼进日志。
        /// 玩家第 5 次报「不生效」时，只要看这一行就知道是「特质没生效」还是「生效了但量太小」。
        /// </summary>
        private static string RatioSummary()
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("；Active=").Append(Active ? "1" : "0");
                for (int i = 0; i < TableNames.Length && i < 2; i++)      // 只报前两张（water / rust），别刷屏
                {
                    var t = GetTable(TableNames[i]);
                    if (t == null) { sb.Append("；").Append(TableNames[i]).Append("=null"); continue; }
                    sb.Append("；").Append(TableNames[i]).Append("=");
                    sb.Append(ReadPart(t, "starch").ToString("0.###")).Append('/')
                      .Append(ReadPart(t, "alcohol").ToString("0.###"));
                }
                return sb.ToString();
            }
            catch { return string.Empty; }
        }

        /// <summary>按液体 id 读表里的占比；取不到键或没这项就返回 0（只用于诊断日志）。</summary>
        private static float ReadPart(Dictionary<string, float> table, string liquidId)
        {
            if (table == null) return 0f;
            string key = PartKey(liquidId);
            if (string.IsNullOrEmpty(key)) return 0f;
            float v;
            return table.TryGetValue(key, out v) ? v : 0f;
        }

        /// <summary>
        /// 兼容旧调用：老实现是在接水后把瓶里的杂质搬成淀粉/酒精。
        /// 新实现已经在源头改了产水分布，这里**不再需要做事**，保留空实现只为不拆老调用点。
        /// </summary>
        internal static void ReplaceContaminants(GameItem bottle) { }

        /// <summary>同上，delta 版本（老 AddWater 钩子用）。</summary>
        internal static void ReplaceContaminants(GameItem bottle, int deltaHeavy, int deltaChem, int deltaOther) { }

        // ---------------------------------------------------------------- 改写核心

        /// <summary>
        /// 把一张分布表里 6 类有害杂质的占比按定稿比例搬到 starch / alcohol。
        /// 调用前表必须已还原成原版值；本方法只在「已还原」的干净表上工作，可重复调用。
        /// </summary>
        private static void Migrate(Dictionary<string, float> table)
        {
            if (table == null || table.Count == 0) return;

            float toStarch = 0f, toAlcohol = 0f;

            // ① 重金属：淀粉拿 90%
            toStarch += Take(table, "heavy_metal", HeavyMetalStarchShare);

            // ② 化学污染：淀粉 40% + 酒精 40%
            toStarch += Take(table, "chemical_contaminant", ChemicalStarchShare);
            toAlcohol += Take(table, "chemical_contaminant", ChemicalAlcoholShare);

            // ③ 其他杂质：酒精拿 50%
            for (int i = 0; i < OtherContaminants.Length; i++)
                toAlcohol += Take(table, OtherContaminants[i], OtherAlcoholShare);

            // ④ 搬出来的占比记到 starch / alcohol 名下（这两个键 AddWater 的分配循环照样认）
            Add(table, "starch", toStarch);
            Add(table, "alcohol", toAlcohol);
        }

        /// <summary>
        /// 从表里某杂质身上按比例抠出 share，返回抠出来的占比；表里没有该项就返回 0。
        /// 抠干净（占比归零）就把整条键删掉，免得 AddWater 分配时算出 0 体积的残渣。
        /// </summary>
        private static float Take(Dictionary<string, float> table, string liquidId, float share)
        {
            if (share <= 0f) return 0f;
            string key = PartKey(liquidId);
            if (key == null) return 0f;
            float cur;
            if (!table.TryGetValue(key, out cur) || cur <= 0f) return 0f;

            float move = cur * share;
            float left = cur - move;
            if (left <= 0.00005f) table.Remove(key);   // 抠干净了就把键删掉，别留 0 值条目
            else table[key] = left;
            return move;
        }

        /// <summary>液体 id → 表里的键（`CURRENT_PART_XXX`）。取不到（本地化未就绪）返回 null。</summary>
        private static string PartKey(string liquidId)
        {
            try { return Liquid.GetCurrentPartFromId(liquidId); } catch { return null; }
        }

        /// <summary>往表里某个液体名下加占比（不存在就新建）。</summary>
        private static void Add(Dictionary<string, float> table, string liquidId, float delta)
        {
            if (delta <= 0f) return;
            string key = PartKey(liquidId);
            if (string.IsNullOrEmpty(key)) return;
            float cur;
            table.TryGetValue(key, out cur);
            table[key] = cur + delta;
        }

        // ---------------------------------------------------------------- 快照 / 还原

        /// <summary>第一次见到这张表时，把它的原版占比抄一份（拷贝值，不拷贝引用）。</summary>
        private static void Snapshot(string name, Dictionary<string, float> table)
        {
            if (_vanilla.ContainsKey(name)) return;
            var copy = new Dictionary<string, float>(table.Count);
            foreach (var kv in table) copy[kv.Key] = kv.Value;
            _vanilla[name] = copy;
        }

        /// <summary>
        /// 用快照把表恢复成原版形态：先清空再抄回。
        /// 「清空再抄」而不是「逐键覆盖」——因为改写过之后 starch / alcohol 是新增的键，
        /// 只覆盖旧键的话它们会残留，还原就变成「原版杂质 + 上一局的淀粉酒精」。
        /// </summary>
        private static void RestoreFromSnapshot(string name, Dictionary<string, float> table)
        {
            Dictionary<string, float> copy;
            if (!_vanilla.TryGetValue(name, out copy)) return;
            table.Clear();
            foreach (var kv in copy) table[kv.Key] = kv.Value;
        }

        /// <summary>取某张分布表；静态构造未就绪（本地化没准备好）时返回 null，由调用方下次再试。</summary>
        private static Dictionary<string, float> GetTable(string fieldName)
        {
            try
            {
                var f = AccessTools.Field(typeof(WaterPremadeHelper), fieldName);
                return f == null ? null : f.GetValue(null) as Dictionary<string, float>;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- 安装 / 临时换表补丁
        //
        // 2026-12-02 起不再用 AddWater 钩子做 delta 替换：分布表一改，水龙头接水自动带上新成分。
        // 但 water 表（grade 0/1/3）同时被非水龙头路径共用，所以又挂回一个 `AddWaterPatch`：
        // 它只在「本次调用不是水龙头接水」时临时换回原版水表，调用结束再换回改写后的版本。
        // 老实现里的 AddWaterEntryDiagPatch / AddWaterOldDiagPatch 仍然不需要。
        //
        // ⚠ `Apply` / `EnsureInstalled` 仍然**不能**挪到 PatchAll 阶段：`WaterPremadeHelper` 的静态构造会调
        //   `Liquid.GetCurrentPartFromId` → `LocHelper`，本地化未就绪时 TypeInitializationException
        //   会被永久缓存，整个 mod 一起失效（2026-11-10 的 P0 事故）。所以照旧由
        //   `DeferredPatches.EnsureAll`（读档 / 开门）来调，内部自己兜异常、失败下次再来。
        //   （`AddWaterPatch` 本身只是 Harmony 方法钩子，不碰 `WaterPremadeHelper` 的静态构造。）
        //
        // ⚠ 但它**也绝不能**用 HarmonyPatch 属性把它挂到 WaterHelper.AddWater 上、交给 PatchAll：
        //   `WaterHelper.AddWater` 的方法体 IL 引用 `WaterPremadeHelper` 的静态字典，其静态构造会调
        //   `Liquid.GetCurrentPartFromId` → `LocHelper`；PatchAll 发生在 Init 之前，本地化未就绪时抛
        //   TypeInitializationException 且被永久缓存 ⇒ 整个 mod 本地化全废（0.9.791 的 P0 事故）。
        //   所以 `AddWaterPatch` 不带属性，改由下面 `EnsureInstalled` 在本地化就绪后反射懒挂。
        private static bool _installed;
        private static bool _addWaterHooked;
        internal static bool AlcoholPatchesInstalled => _installed;

        /// <summary>幂等；每次读档 / 开门都会调（`SaveLoaded` 后特质才一定已生效，所以不能只看第一次）。</summary>
        internal static void EnsureInstalled(string reason)
        {
            _installed = true;
            Apply(reason);
            try
            {
                if (_addWaterHooked) return;
                var target = AccessTools.Method(typeof(WaterHelper), "AddWater", new[]
                {
                    typeof(GameItem), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(int), typeof(bool)
                });
                if (target == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 酒精畅通：找不到 WaterHelper.AddWater，临时换表补丁跳过");
                    return;
                }
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                var prefix = typeof(AddWaterPatch).GetMethod("Prefix", flags);
                var postfix = typeof(AddWaterPatch).GetMethod("Postfix", flags);
                if (prefix == null || postfix == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 酒精畅通：找不到 AddWaterPatch 的 Prefix/Postfix，临时换表补丁跳过");
                    return;
                }
                var harmony = new Harmony(Plugin.ModId + ".alcoholsmooth");
                harmony.Patch(target,
                    prefix: new HarmonyMethod(prefix),
                    postfix: new HarmonyMethod(postfix));
                _addWaterHooked = true;
                DiagSwitch.Log(Plugin.LogTag + " 酒精畅通：临时换表补丁已挂上（WaterHelper.AddWater，懒挂，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 酒精畅通：挂临时换表补丁失败（不影响其它功能）" + e.Message);
            }
        }

        /// <summary>
        /// 新局开始后重算一次（`startingPerks` 在 `StartNewGame()` 方法体内才绑定，
        /// 只靠读档/开门那一次可能早于特质生效）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.StartNewGame))]
        internal static class StartNewGamePatch
        {
            private static void Postfix()
            {
                try { ForceApply("新局"); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：新局重算分布失败 " + e.Message); }
            }
        }

        /// <summary>
        /// `WaterHelper.AddWater`（7 参数原始签名）的临时换表补丁。
        ///
        /// water 表（grade 0/1/3）同时被两类调用共用：
        ///   · 水龙头接水：`AddWater(..., useRange: true, purity, purity)`，grade 恒为 1
        ///     （`WaterHelper.cs:152-161`），**要**读到改写后的表；
        ///   · 其它非水龙头路径（商人水 / 配给 / 酿酒等）：`useRange == false`，或 `lowPara != highPara`，
        ///     这些**必须**保持原版分布。
        /// 因此非水龙头调用期间，把 `WaterPremadeHelper.waterContaminantDistribution` 的内容
        /// 临时换成 `_vanilla` 里的原版快照；Postfix 再按「快照 + Migrate」还原成改写后的版本。
        /// 单线程 UI 调用，短暂换表安全。
        ///
        /// ⚠ 不用 `[HarmonyPatch]` 属性：目标方法 `WaterHelper.AddWater` 的 IL 会碰
        ///   `WaterPremadeHelper`（静态构造 → `Liquid` → `LocHelper`），PatchAll 早于本地化就绪会炸。
        ///   由 `EnsureInstalled` 反射懒挂，见上面的注释。
        /// </summary>
        internal static class AddWaterPatch
        {
            private const string WaterTable = "waterContaminantDistribution";

            /// <summary>本次调用是否临时换成了原版表（Prefix 置位，Postfix 清掉）。</summary>
            private static bool _swapped;

            internal static void Prefix(bool useRange, int lowPara, int highPara)
            {
                _swapped = false;
                try
                {
                    if (!Active) return;
                    // 水龙头接水：useRange 恒为 true 且低 / 高纯度相同，保持改写后的表。
                    if (useRange && lowPara == highPara) return;

                    var table = GetTable(WaterTable);
                    if (table == null) return;
                    Dictionary<string, float> vanilla;
                    if (!_vanilla.TryGetValue(WaterTable, out vanilla)) return;   // 还没跑过改写 → 不动

                    table.Clear();
                    foreach (var kv in vanilla) table[kv.Key] = kv.Value;
                    _swapped = true;
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：临时换回原版水表失败 " + e.Message); }
            }

            internal static void Postfix()
            {
                if (!_swapped) return;
                _swapped = false;
                try
                {
                    var table = GetTable(WaterTable);
                    if (table == null) return;
                    RestoreFromSnapshot(WaterTable, table);
                    Migrate(table);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 酒精畅通：恢复改写后的水表失败 " + e.Message); }
            }
        }

        /// <summary>调试用：把每张表当前的占比打进日志（排查「改了没生效」时调用）。</summary>
        internal static void DumpTables()
        {
            for (int i = 0; i < TableNames.Length; i++)
            {
                var table = GetTable(TableNames[i]);
                if (table == null) { DiagSwitch.Log(Plugin.LogTag + " 酒精畅通·表 " + TableNames[i] + "：取不到"); continue; }
                var sb = new System.Text.StringBuilder();
                sb.Append(Plugin.LogTag).Append(" 酒精畅通·表 ").Append(TableNames[i]).Append("：");
                float sum = 0f;
                foreach (var kv in table) { sb.Append(kv.Key).Append('=').Append(kv.Value.ToString("F4")).Append(' '); sum += kv.Value; }
                sb.Append("（合计 ").Append(sum.ToString("F4")).Append('）');
                DiagSwitch.Log(sb.ToString());
            }
        }

        // ⚠ 2026-11-24 owner 定稿：「淀粉+酒精不再算，而是改为原版」——
        //   早先这里还挂过一个 `HydroponicHelper.HandleContaminant` 的 Postfix，把 starch / alcohol
        //   也按原版分档公式扣植物血量（设计稿早期口径「两者都算污染」）。那段已整段删除：
        //   **污染结算完全回到原版**（原版只认那 6 种有害杂质），淀粉 / 酒精只体现在成分表里。
        //   所以这个特质的净效果 = 「水管产的水里，难处理的杂质变成不参与结算的成分」。
    }
}
