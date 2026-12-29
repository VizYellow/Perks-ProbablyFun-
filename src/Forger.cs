using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 造赝师（-2，绿，owner 2026-12-27 设计稿）：
    ///   拖材料到三种鉴定物品（机械手 / 肋明治 / 燃料匣）上，改造其「特征」：
    ///     机械手  ：3D打印耗材→修复受损和磨损；废金属→加装装甲；金属锭→加装刀刃；电子元件→加装神经接口
    ///     肋明治  ：生肉（标准/小）→肉饼；填料草→酸黄瓜；梦尘→芝麻
    ///     燃料匣  ：金属锭→加固；等离子切割机→移除加固；螺丝刀→维修螺丝外露；碎玻璃→维修磨损和裂纹
    ///   · 工具（等离子切割机、螺丝刀）不消耗；其余消耗 1 个；消耗的材料按市场价（unitValue）由「受鉴定的人」付信用点。
    ///   · 每次改造成功后，标签/包装特征按最高价值组合匹配（机械手印记、肋明治日期/工厂/标志/包装、燃料匣颜色/封条）。
    ///   · 已是目标特征 → Notify「叉叉叉已经是叉叉叉了。」不消耗。
    ///   · 开局加入鉴定委员会（SetRank(0)）+ 发相关物品（指南 / 放大镜 / 材料与工具一份）。
    ///   · 每次成功改造：顾客从 10 句称赞里随机说一句。
    /// </summary>
    internal static class Forger
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkForger);

        private const string AlreadyKey = "dsp_forger_already_";   // 2026-12-28 owner：改成「大类 + 状态」的整句（dsp_forger_already_<op>）；旧 dsp_forger_already 留给修理工
        private const string PraisePrefix = "dsp_forger_praise_";
        private const string GrantedKey = "dsp_forger_started_v1";

        private enum Kind { None, Hand, Ribwich, Fuel }

        private enum Op
        {
            None, HandRepair, HandArmor, HandBlade, HandNeural,
            RibMeat, RibPickles, RibSesame,
            FuelReinforce, FuelUnreinforce, FuelScrew, FuelCrack
        }

        // 操作 → 已有该修饰时提示的**大类**文案 key（owner 2026-12-28：不再说「该修饰已经是该修饰」，
        //   而是「大类已经是某某了 / 某某组件已经被附加了」，如 品相已经是修复了、控制接口已经是神经接口了、
        //   装甲组件已经被附加了、刀刃组件已经被附加了）。整句在 CSV 的 dsp_forger_already_<op> 里。
        private static string AlreadyKeyFor(Op op)
        {
            switch (op)
            {
                case Op.HandRepair: return AlreadyKey + "repair";
                case Op.HandArmor: return AlreadyKey + "armor";
                case Op.HandBlade: return AlreadyKey + "blade";
                case Op.HandNeural: return AlreadyKey + "neural";
                case Op.RibMeat: return AlreadyKey + "meat";
                case Op.RibPickles: return AlreadyKey + "pickles";
                case Op.RibSesame: return AlreadyKey + "sesame";
                case Op.FuelReinforce: return AlreadyKey + "reinforce";
                case Op.FuelUnreinforce: return AlreadyKey + "unreinforce";
                case Op.FuelScrew: return AlreadyKey + "screw";
                case Op.FuelCrack: return AlreadyKey + "crack";
                default: return "";
            }
        }

        private static Kind KindOf(GameItem it)
        {
            if (it == null) return Kind.None;
            try
            {
                if (it.IsTag("HAND_TAG")) return Kind.Hand;
                if (it.IsTag("RIBWICH_TAG")) return Kind.Ribwich;
                if (it.IsTag("PLASMA_CELL_TAG")) return Kind.Fuel;
            }
            catch { }
            return Kind.None;
        }

        private static Op OpFor(GameItem src, Kind k)
        {
            if (src == null) return Op.None;
            try
            {
                string id = src.identifier;
                switch (k)
                {
                    case Kind.Hand:
                        if (id == "printer_plastic") return Op.HandRepair;
                        if (id == "scrap_metal") return Op.HandArmor;
                        if (id == "metal_ingot") return Op.HandBlade;
                        if (id == "common_electronic" || id == "rare_electronic" || id == "hypertech_electronic")
                            return Op.HandNeural;
                        break;
                    case Kind.Ribwich:
                        if (id == "raw_meat" || id == "small_raw_meat") return Op.RibMeat;
                        if (id == "fillerweed") return Op.RibPickles;
                        if (id == "dream_dust") return Op.RibSesame;
                        break;
                    case Kind.Fuel:
                        if (id == "metal_ingot") return Op.FuelReinforce;
                        // 2026-12-29 owner：新增可用工具——「等离子切割机或废料压块机」「螺丝刀或零件整理器」。
                        //   两者都是原版工具（scrap_compactor = 废料压块机、parts_organizer = 零件整理器，ToolDirectory），
                        //   按原版等价关系处理：切割机/压块机都可以移除加固；螺丝刀/零件整理器都可以修螺丝外露。
                        //   工具不消耗（IsTool 仍按 op 判）。
                        if (id == "welder" || id == "scrap_compactor") return Op.FuelUnreinforce;
                        if (id == "screwdriver" || id == "parts_organizer") return Op.FuelScrew;
                        // 2026-12-28 owner：材料要求里的「碎玻璃料」是 glass_cullet（玻璃料/Glass Cullet），
                        // 不是 glass_shard（碎玻璃，可缠绷带做玻璃刀的那个武器材料）——两者是两个物品。
                        if (id == "glass_cullet") return Op.FuelCrack;
                        break;
                }
            }
            catch { }
            return Op.None;
        }

        private static bool IsTool(Op op)
        {
            return op == Op.FuelUnreinforce || op == Op.FuelScrew;   // 等离子切割机 / 螺丝刀
        }

        private static string TagStr(GameItem it, string tag)
        {
            try { return it.GetTagReadonly(tag).GetString(); } catch { return ""; }
        }

        private static int TagInt(GameItem it, string tag)
        {
            try { return it.GetTagReadonly(tag).GetInt(); } catch { return -999; }
        }

        private static void SetStr(GameItem it, string tag, string val)
        {
            it.ModifyTag(tag, delegate (TagState s) { s.Enable().SetString(val); });
        }

        private static void SetInt(GameItem it, string tag, int val)
        {
            it.ModifyTag(tag, delegate (TagState s) { s.Enable().SetInt(val); });
        }

        /// <summary>这个操作要达成的特征是否已经在了（already 就不消耗、只弹提示）。</summary>
        private static bool IsSatisfied(GameItem t, Op op)
        {
            try
            {
                switch (op)
                {
                    case Op.HandRepair: return TagStr(t, "HAND_CONDITION") == "NONE";
                    case Op.HandArmor: return TagStr(t, "HAND_ADDON_ARMORED") == "ARMORED";
                    case Op.HandBlade: return TagStr(t, "HAND_ADDON_BLADED") == "BLADED";
                    case Op.HandNeural: return TagStr(t, "HAND_INTERFACE") == "NEURAL";
                    case Op.RibMeat: return TagInt(t, "RIBWICH_MEAT_TAG") == 1;
                    case Op.RibPickles: return TagInt(t, "RIBWICH_PICKLES_TAG") == 1;
                    case Op.RibSesame: return TagInt(t, "RIBWICH_BUN_TAG") == 1;
                    case Op.FuelReinforce: return TagStr(t, "PLASMA_CASING_CONDITION_REINFORCED") == "REINFORCED";
                    case Op.FuelUnreinforce: return TagStr(t, "PLASMA_CASING_CONDITION_REINFORCED") != "REINFORCED";
                    case Op.FuelScrew: return TagStr(t, "PLASMA_CASING_CONDITION_UNCOVERED") == "NONE";
                    case Op.FuelCrack:
                        return TagStr(t, "PLASMA_CASING_CONDITION_WEAR") == "NONE"
                               && TagStr(t, "PLASMA_CASING_CONDITION_CRACK") == "NONE";
                    default: return false;
                }
            }
            catch { return false; }
        }

        private static void Apply(GameItem t, Op op)
        {
            switch (op)
            {
                case Op.HandRepair: SetStr(t, "HAND_CONDITION", "NONE"); break;
                case Op.HandArmor: SetStr(t, "HAND_ADDON_ARMORED", "ARMORED"); break;
                case Op.HandBlade: SetStr(t, "HAND_ADDON_BLADED", "BLADED"); break;
                case Op.HandNeural: SetStr(t, "HAND_INTERFACE", "NEURAL"); break;
                case Op.RibMeat: SetInt(t, "RIBWICH_MEAT_TAG", 1); break;
                case Op.RibPickles: SetInt(t, "RIBWICH_PICKLES_TAG", 1); break;
                case Op.RibSesame: SetInt(t, "RIBWICH_BUN_TAG", 1); break;
                case Op.FuelReinforce: SetStr(t, "PLASMA_CASING_CONDITION_REINFORCED", "REINFORCED"); break;
                case Op.FuelUnreinforce: SetStr(t, "PLASMA_CASING_CONDITION_REINFORCED", "NONE"); break;
                case Op.FuelScrew: SetStr(t, "PLASMA_CASING_CONDITION_UNCOVERED", "NONE"); break;
                case Op.FuelCrack:
                    SetStr(t, "PLASMA_CASING_CONDITION_WEAR", "NONE");
                    SetStr(t, "PLASMA_CASING_CONDITION_CRACK", "NONE");
                    break;
            }
        }

        // ---------------------------------------------------------------- 成功后的「最高价值特征组合」
        // 「标签和包装特征」：机械手=印记；肋明治=包装/日期/工厂/标志；燃料匣=颜色/封条。
        private static void ApplyBestIdentity(GameItem t, Kind k)
        {
            try
            {
                if (k == Kind.Hand)
                {
                    // FULL / SYMBOL 同价：取 FULL（最高价值集合里的「默认完整印记」）
                    SetStr(t, "HAND_INTERFACE_MARKING", "FULL");
                }
                else if (k == Kind.Ribwich)
                {
                    // 最高价值：双层肉饼 + 豪华版 + 首批首月 + 高质工厂 + 无错标
                    // 月份 1 / 年份 425 = 首批首月（+50、+80）；工厂 1 = 高品质工厂（+50）
                    SetInt(t, "RIBWICH_PRODUCTION_MONTH_TAG", 1);
                    SetInt(t, "RIBWICH_PRODUCTION_YEAR_TAG", 425);
                    SetInt(t, "RIBWICH_FACILITY_NUMBER_TAG", 1);
                    SetInt(t, "RIBWICH_WRAP_TAG", 0);
                    SetInt(t, "RIBWICH_DAVRE_LOGO_TAG", 0);
                    SetInt(t, "RIBWICH_RIBWICH_LOGO_TAG", -1);   // 首批（period 1）要求 -1
                    SetInt(t, "RIBWICH_PRODUCTION_TAG", 0);
                    SetInt(t, "RIBWICH_FACILITY_TAG", 0);
                }
                else if (k == Kind.Fuel)
                {
                    // 2026-12-29 owner 澄清：「每次修复之后，按当前情况做一轮匹配，能匹配触发到的厂商中
                    //   选择收益最高那个」。即按当前品相状态（磨损/裂纹/螺丝外露/加固）判断哪些厂商配方
                    //   能真正触发加成，在其中选加成最高者，并把颜色配成该配方需要的颜色：
                    //     IGNITION_LAB：+750，要求 无磨损/无裂纹/无外露/未加固 + 颜色 HIGH_QUALITY
                    //     ZHONGHUA    ：+120，要求 无磨损/无裂纹/无外露 + 颜色 STANDARD
                    //     REPUBLIC    ：+120，要求 无裂纹 + 颜色 STANDARD
                    //     LL          ：+60 ，颜色 STANDARD（或低级色；标准色价值最高）
                    //   用原版 GetCorrectValue 实测「同颜色、封条 NONE」与「该封条」的差值作为加成，
                    //   加成 > 0 才算触发；不触发加成的高价值颜色组合不参与（避免配成不存在的厂商配方）。
                    //   同加成（ZHONGHUA vs REPUBLIC 都是 +120）时取 GetCorrectValue 更高者。
                    string[][] recipes =
                    {
                        new[] { "HIGH_QUALITY", "IGNITION_LAB" },
                        new[] { "STANDARD", "ZHONGHUA" },
                        new[] { "STANDARD", "REPUBLIC" },
                        new[] { "STANDARD", "LL" },
                    };
                    int bestBonus = 0, bestVal = -1;
                    string bc = null, bs = null;
                    foreach (var rec in recipes)
                    {
                        string c = rec[0], s = rec[1];
                        SetStr(t, "PLASMA_COLOR", c);
                        SetStr(t, "PLASMA_SEAL", "NONE");
                        int baseVal = 0;
                        try { baseVal = PlasmaHelper.GetCorrectValue(t); } catch { }
                        SetStr(t, "PLASMA_SEAL", s);
                        int v = 0;
                        try { v = PlasmaHelper.GetCorrectValue(t); } catch { }
                        int bonus = v - baseVal;
                        if (bonus > bestBonus || (bonus == bestBonus && v > bestVal))
                        {
                            bestBonus = bonus; bestVal = v; bc = c; bs = s;
                        }
                    }
                    if (bc != null) SetStr(t, "PLASMA_COLOR", bc);
                    if (bs != null) SetStr(t, "PLASMA_SEAL", bs);
                    DiagSwitch.Log(Plugin.LogTag + " 造赝师：燃料匣按当前品相匹配触发厂商 → 颜色 " + (bc ?? "?") + " / 封条 " + (bs ?? "?")
                                   + "（触发加成 +" + bestBonus + "，原版正确价值 " + bestVal + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 造赝师：ApplyBestIdentity 失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 2026-12-28 玩家「添加芝麻时贴图没加芝麻」
        // 原版 `RibwichUI.OnInit`（鉴定窗口的肋明治剖面图）先按 RIBWICH_BUN_TAG 打开 topBun[index]、
        // 按 RIBWICH_PICKLES_TAG 打开 pickles[index]，但随后 `switch(meat)` 在 RIBWICH_MEAT_TAG==1（双层肉饼）时
        // 会把 topBun 和 pickles 整个 DisableList —— 于是我们用造赝师给肋明治「加芝麻」（BUN_TAG=1）后，
        // 如果这件肋明治同时是双层肉饼（先加肉 或 原版随机到双层肉），芝麻面包顶/酸黄瓜永远不显示（重新打开鉴定窗口也一样）。
        // Postfix 在原版逻辑之后把带芝麻（及酸黄瓜）的部件按 tag 重新打开。
        [HarmonyPatch(typeof(RibwichUI), nameof(RibwichUI.OnInit))]
        internal static class RibwichSesameVisualPatch
        {
            private static void Postfix(RibwichUI __instance, GameItem gameItem)
            {
                try
                {
                    if (!Active || __instance == null || gameItem == null || !gameItem.IsTag("RIBWICH_TAG")) return;
                    int meat = TagInt(gameItem, "RIBWICH_MEAT_TAG");
                    int bun = TagInt(gameItem, "RIBWICH_BUN_TAG");
                    int pickles = TagInt(gameItem, "RIBWICH_PICKLES_TAG");
                    // 只在原版 double-meat 分支会隐藏 topBun/pickles 的情况下补回；正常肉饼时原版本来就显示了。
                    if (meat != 1) return;
                    // 2026-12-29 owner 追加：只 SetActive 不够 —— prefab 里 Top_Bun / Pickles 是 DoubleMeat 之前的兄弟层，
                    // DoubleMeat 精灵把后面（x 轴右侧 = 画在上层）整个盖住，重新启用后依然看不见！
                    // 把对应的父层挪到 DoubleMeat 之后（Wrap 之前），芝麻面包顶/加量酸黄瓜才会真正画在双层肉饼上方。
                    Transform anchor = __instance.meatDouble != null ? __instance.meatDouble.transform : null;
                    if (bun >= 0 && __instance.topBun != null && bun < __instance.topBun.Count && __instance.topBun[bun] != null)
                    {
                        __instance.topBun[bun].SetActive(true);
                        if (anchor != null && __instance.topBun[bun].transform.parent != null)
                            __instance.topBun[bun].transform.parent.SetSiblingIndex(anchor.GetSiblingIndex() + 1);
                    }
                    if (pickles > 0 && __instance.pickles != null && pickles < __instance.pickles.Count && __instance.pickles[pickles] != null)
                    {
                        __instance.pickles[pickles].SetActive(true);
                        if (anchor != null && __instance.pickles[pickles].transform.parent != null)
                            __instance.pickles[pickles].transform.parent.SetSiblingIndex(anchor.GetSiblingIndex() + 1);
                    }
                    DiagSwitch.Log(Plugin.LogTag + " 造赝师：肋明治剖面图补回芝麻/配料显示并置顶到双层肉饼之上（meat=" + meat + " bun=" + bun + " pickles=" + pickles + "）");
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 拖拽：材料 → 鉴定物品

        private static bool CanUse(GameItem src, GameItem tgt)
        {
            if (!Active || src == null || tgt == null) return false;
            if (ReferenceEquals(src, tgt)) return false;
            var k = KindOf(tgt);
            if (k == Kind.None) return false;
            var op = OpFor(src, k);
            if (op == Op.None) return false;
            if (src.parentInventory == null) return false;
            // 2026-12-28 玩家「造赝师无法对鉴定物品改造」：不能要求 src/tgt 在同一个库存。
            // 材料在玩家物品栏 invElement，顾客的鉴定物品在前柜 frontInvinvElement（两个独立
            // GameGridInventory）→ 旧判据恒 false。原版放大镜也是跨容器拖到非自有鉴定物品上的
            // （ToolDirectory.cs:285 CAN_USE_ON_NON_OWNED_TAG）；拖放系统本身支持跨窗口命中。
            // 这里只保留源必须有宿主（否则不是可拖的实体）。
            return true;
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.MayTarget))]
        internal static class MayTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanUse(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.CanTarget))]
        internal static class CanTargetPatch
        {
            private static void Postfix(GameItem __instance, GameItem targetItem, ref bool __result)
            {
                if (__result) return;
                try { if (CanUse(__instance, targetItem)) __result = true; } catch { }
            }
        }

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
        internal static class TargetPatch
        {
            private static bool Prefix(GameItem __instance, GameItem targetItem)
            {
                if (!CanUse(__instance, targetItem)) return true;
                try
                {
                    if (Use(__instance, targetItem)) return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 造赝师：拖拽改造失败 " + e.Message);
                }
                return true;
            }
        }

        private static bool Use(GameItem src, GameItem tgt)
        {
            var k = KindOf(tgt);
            var op = OpFor(src, k);
            if (op == Op.None) return false;

            if (IsSatisfied(tgt, op))
            {
                try
                {
                    string key = AlreadyKeyFor(op);
                    string msg = Txt.Get(key);
                    if (string.IsNullOrEmpty(msg) || msg == key)
                        msg = Txt.Get("dsp_forger_already");   // 极端兜底（缺键时）
                    if (!string.IsNullOrEmpty(msg)) StoreUIManager.Instance?.Notify(msg);
                }
                catch { }
                return true;   // 吃掉这次拖放（不消耗材料）
            }

            // 2026-12-28：被消耗的材料在 src 自己的容器里（之前拿的是 tgt 的前柜，堆叠剩料会被搬进顾客的柜台）。
            var inv = src != null ? src.parentInventory : null;
            int price = 0;
            try { price = (int)src.unitValue; } catch { }

            Apply(tgt, op);
            ApplyBestIdentity(tgt, k);

            if (!IsTool(op))
            {
                ConsumeOne(inv, src);
                try
                {
                    if (price > 0 && PlayerStore.Instance != null) PlayerStore.Instance.ModCash(price);
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 造赝师：加信用点失败 " + e.Message); }
            }

            // 顾客随机称赞一句（2026-12-28 owner：不是弹窗，是让对面说出来的话 → 走对话气泡）
            try { SayPraise(); }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 造赝师：顾客称赞说话失败 " + e.Message); }

            DiagSwitch.Log(Plugin.LogTag + " 造赝师：" + (src != null ? src.identifier : "?") + " → " + op
                           + "（" + (IsTool(op) ? "工具不消耗" : "消耗 1，付 " + price + "）"));
            return true;
        }

        /// <summary>
        /// 顾客随机称赞一句：用 `DialogUIManager.PlayQuickDialogue` 让顾客本人在对话气泡里说出来
        /// （原版黑针奖励等台词就是这么说的）；不再用右下角 Notify 弹窗。
        /// 拿不到当前顾客/对话管理器就退回 Notify，不让赞美丢失。
        /// </summary>
        private static void SayPraise()
        {
            int n = UnityEngine.Random.Range(1, 11);
            string line = Txt.Get(PraisePrefix + n);
            if (string.IsNullOrEmpty(line) || line == PraisePrefix + n) return;
            string speaker = null;
            try
            {
                var store = PlayerStore.Instance;
                var c = store != null ? store.currentClientInstance : null;
                if (c != null)
                {
                    try { var bp = c.GetClientBlueprint(); if (bp != null) speaker = bp.displayName; } catch { }
                }
            }
            catch { }
            if (string.IsNullOrEmpty(speaker)) speaker = LocHelper.GetLocalizedClientName("name_appraiser_board_member");
            bool said = false;
            try
            {
                if (DialogUIManager.Instance != null && !string.IsNullOrEmpty(speaker))
                {
                    DialogUIManager.PlayQuickDialogue(5, speaker, line);
                    said = true;
                }
            }
            catch { said = false; }
            if (!said)
            {
                try { StoreUIManager.Instance?.Notify(line); } catch { }
            }
        }

        private static void ConsumeOne(GameInventory inv, GameItem item)
        {
            if (item == null) return;
            try
            {
                if (item.unitCount > 1 && inv != null)
                {
                    item.unitCount--;
                    // 堆叠剩料留在原容器：减量后 Validate（与 SharedCigarette 的 unitCount-- + Validate 一致），
                    // 只有 Validate 把物品从宿主踢掉时才尝试放回 src 的原容器。
                    try { item.Validate(); } catch { }
                    try { if (item.parentInventory == null) GraphUtils.TryAcceptAll(inv, item); } catch { }
                    return;
                }
            }
            catch { }
            try { item.Destroy(); } catch { }
        }

        // ---------------------------------------------------------------- 开局：入鉴定委员会 + 相关物品
        internal static void GrantAtStart(string reason = "开局")
        {
            if (!Active) return;
            try { if (ModData.GetBool(GrantedKey, false)) return; } catch { }

            try
            {
                if (PlayerStore.Instance != null && !PlayerStore.Instance.isAppraisalIntroduced)
                {
                    try { AppraisalRankHelper.SetRank(0); } catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 造赝师：入会失败 " + e.Message); }
                }
            }
            catch { }

            // 2026-12-28 owner 定稿：开局不再发其它鉴定指南、材料和工具——只发三件「相关物品」：
            //   ① 鉴定委员会证书（等级 0 的 cert1）② 放大镜 magnifier ③ 仿生手鉴定指南 hand_guide，
            //   并且三件都放进主物品栏 invElement（不是前柜，也不发 ribwich_guide / fuel_guide——
            //   后两种是以后等级提高时鉴定委员会自己发的）。
            try
            {
                var entry = EmporiumEntry.Instance;
                var inv = entry != null ? entry.invElement : null;
                if (entry != null && inv != null)
                {
                    // ① 证书：SetRank(0) 的 ReplaceCertificate 已放进主物品栏；若此前已入会但没证书则补一张。
                    bool hasCert = false;
                    foreach (var it in entry.GetAllItems())
                    {
                        if (it != null && AppraisalRankHelper.IsCertificate(it) && GeneralHelper.IsItemOwned(it)) { hasCert = true; break; }
                    }
                    if (!hasCert)
                    {
                        try
                        {
                            var cert = AppraisalRankHelper.CreateCertificate(0);
                            if (cert != null) GraphUtils.TryAcceptAll(inv, cert);
                        }
                        catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 造赝师：补发证书失败 " + e.Message); }
                    }

                    // ② 仿生手鉴定指南 hand_guide：SetRank(0) 会把它放到前柜，这里统一挪进主物品栏；没有就造一个。
                    GameItem guide = null;
                    foreach (var it in entry.GetAllItems())
                    {
                        if (it != null && it.identifier == "hand_guide") { guide = it; break; }
                    }
                    if (guide == null)
                    {
                        guide = DirectoryMaster.Item("hand_guide");
                        if (guide != null) { try { GeneralHelper.SetItemOwned(guide); } catch { } }
                    }
                    if (guide != null && !ReferenceEquals(guide.parentInventory, inv))
                    {
                        try { if (guide.parentInventory != null) guide.parentInventory.Expel(guide); } catch { }
                        try { GraphUtils.TryAcceptAll(inv, guide); } catch { }
                    }

                    // ③ 放大镜 magnifier：只补这一件，主物品栏已有就不再发。
                    bool hasMag = false;
                    foreach (var it in entry.GetAllItems())
                    {
                        if (it != null && it.identifier == "magnifier") { hasMag = true; break; }
                    }
                    if (!hasMag)
                    {
                        var mag = DirectoryMaster.Item("magnifier");
                        if (mag != null)
                        {
                            try { GeneralHelper.SetItemOwned(mag); } catch { }
                            try { GraphUtils.TryAcceptAll(inv, mag); } catch { }
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 造赝师：发放开局三件相关物品失败 " + e.Message); }

            try { ModData.SetBool(GrantedKey, true); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 造赝师：开局入鉴定委员会并发相关物品（" + reason + "）");
        }

        // ---------------------------------------------------------------- 已入会 → 不再让鉴定委员会「初次到访」剧情上门
        // 玩家 2026-12-28 反馈：造赝师开局已由 SetRank(0) 直接入会（isAppraisalIntroduced=true、cert1/放大镜/手指导已发），
        // 但原版 `StoreClientManager.HandleClientFromIntro()` 在 dayCounter==8 仍无条件 `AddClient(CreateStoryAppraisalBoard())`
        // （skipIntro 档在 HandleSkipClient day==5 同样无条件），于是鉴定委员会成员仍会来演一遍「初次到访/邀请入会」对话。
        // 修法：AddClient Prefix 拦掉 identifier=="appraisalBoardIntro"（初次到访）——仅在造赝师生效且已入会时。
        // `appraisalBoardIntro2`（当初选了「晚点再来」才排的回访）与后续 `scavAppraisal` 鉴定顾客不受影响。
        /// <summary>
        /// 2026-12-28 owner：造赝师 + 跳过序章 → 第 5 天（skipIntro 档）原版委员会照样来。
        /// 根因：新局顺序是 `StartNewGame → AddStartingItem(触发 OnNewGameStarted → GrantAtStart → SetRank(0) 置 isAppraisalIntroduced=true)
        /// → HandleSkipIntro()`；而原版 `PlayerStore.HandleSkipIntro` 在 skipIntro 档会把 `isAppraisalIntroduced = false`
        /// （PlayerStore.cs:4071-4082），于是我们 AddClient Prefix 的 introduced 判定为 false 而放行。
        /// 这里在 `HandleSkipIntro` 之后只把被清掉的入会标志改回 true（不重调 SetRank，免销毁/重造证书；只对造赝师生效，其它特质不碰）。
        /// </summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleSkipIntro))]
        internal static class ReassertAfterSkipIntroPatch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active) return;
                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    if (!store.skipIntro) return;                 // 非跳过序章：原版本来就不重置
                    if (!ModData.GetBool(GrantedKey, false)) return;   // 本局还没发过造赝师开局内容：交给 GrantAtStart
                    if (!store.isAppraisalIntroduced)
                    {
                        // 只把被 HandleSkipIntro 清掉的入会标志改回来；**不**重调 SetRank（那会销毁并重造证书、可能清掉鉴定进度/放大镜），
                        // 证书/指南/放大镜已在 GrantAtStart 发过并留着了。
                        store.isAppraisalIntroduced = true;
                        DiagSwitch.Log(Plugin.LogTag + " 造赝师：跳过序章会把入会标志清掉 → HandleSkipIntro 后已恢复鉴定委员会成员状态（isAppraisalIntroduced=true）");
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class SkipAppraisalIntroPatch
        {
            private static bool Prefix(StoreClient storeClient)
            {
                try
                {
                    if (!Active || storeClient == null) return true;
                    string id = null;
                    try { id = storeClient.identifier; } catch { return true; }
                    if (!string.Equals(id, "appraisalBoardIntro", StringComparison.Ordinal)) return true;
                    bool introduced = false;
                    try { introduced = PlayerStore.Instance != null && PlayerStore.Instance.isAppraisalIntroduced; } catch { }
                    if (!introduced) return true;   // 没入会（理论上不会）就照原版走
                    DiagSwitch.Log(Plugin.LogTag + " 造赝师：开局已入鉴定委员会 → 跳过原版「鉴定委员会初次到访」appraisalBoardIntro");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 造赝师：跳过鉴定委员会初见到访失败 " + e.Message);
                    return true;
                }
            }
        }
    }
}
