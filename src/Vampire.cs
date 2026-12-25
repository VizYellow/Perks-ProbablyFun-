using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 吸血鬼（1，红，送 1 点）—— 2026-11-21 国家特质设计稿「罗马尼亚」。
    ///
    /// owner 原文（照抄）：
    ///   吸血鬼 1
    ///   你需要定期吸取血袋，否则会受到-8%交易惩罚。吸取蓝血会使你获得舌灿莲花特质直到你再次饥渴。
    ///   （获得舌灿莲花不可叠加）（与舌灿莲花互斥）（开局送一个血袋）
    ///
    /// 反编译核实：
    ///   · 「舌灿莲花」= **原版**特质 `diplomatic`（_global\StartingPerkList.cs:473-482：
    ///     id="diplomatic", cost=2, POSITIVE；文案参数 _global\StartingPerk.cs:73 `ArgsDiplomatic = {33}`）。
    ///     ⚠ owner 2026-11-27 更正：早先误接成本模组的 `dsp_silvertongue`（油嘴滑舌），那是另一张牌，
    ///     已改回原版 `diplomatic`；互斥也随之改成「吸血鬼 ↔ 原版舌灿莲花 `diplomatic`」。
    ///   · 血袋 `blood_bag`（MedsItemDirectory.cs:159-170，33 信用点，MEDICAL）、蓝血 `blue_blood_bag`
    ///     （:172-186，250 信用点，MEDICAL+LUXURY_ITEM）—— 两者**都没有**原版的激活/食用动作，
    ///     所以这里给它们挂 `onActivateSlotItemFunc`（激活=吸食，走原版「使用」那条路，同啤酒的吃法）。
    ///   · 交易惩罚照抄「摇摆/千千静听」的 ItemFeature：饥渴时给柜台上的货挂
    ///     TemporaryBuying/TemporarySelling，卖出方向 −8%、买入方向 +8%。
    ///   · 授予「开门红」（2026-11-30 owner 新稿取代旧的舌灿莲花方案）：
    ///     `PlayerStore.Instance.startingPerks.Add(PerkDefs.Find("dsp_opening_bonus"))`，
    ///     按 **id** 判重（`StartingPerk` 没重写 Equals，存档反序列化后引用比对会 miss）。
    ///     **不收回**：开门红自己是「7% 起、每天 −1%、归零即消失」的一次性特质
    ///     （`OpeningBonus.Expire` 负责摘），饥渴不需要再动它。
    ///   · 吸血鬼**不再与舌灿莲花互斥**（新稿把蓝血的奖励从 tongue 换掉了，互斥前提消失）。
    ///
    /// ⚠ TODO（等 owner 拍板）：设计稿只写「定期」，没写间隔。这里先用 **3 天**（与成瘾戒断 debuff 同款）：
    ///     超过 3 天没吸血 → 饥渴（−8% 交易惩罚 + 收回舌灿莲花）。要改间隔只改 `ThirstDays`。
    /// </summary>
    internal static class Vampire
    {
        internal const int PenaltyPercent = 8;
        private const int ThirstDays = 3;
        private const string LastBloodDayKey = "dsp_vampire_last_blood_day";

        /// <summary>
        /// owner 2026-12-17 新稿：连续 14 天不熬夜（游戏里=夜里不外出，见 <see cref="AdvanceCureStreak"/>）
        /// 后治愈吸血鬼成瘾。
        /// </summary>
        private const int CureDays = 14;
        /// <summary>连续「不外出」的天数（存档键）。</summary>
        private const string DryStreakKey = "dsp_vampire_dry_streak";
        /// <summary>最近一次已计入连续天数的 dayCounter（防止同一天重复计数/读档重复计）。</summary>
        private const string DryDayKey = "dsp_vampire_dry_day";
        /// <summary>
        /// 2026-11-30 owner 新稿：吸蓝血给的是「**开门红**」。
        /// （旧版给原版「舌灿莲花」`diplomatic` 并于饥渴时收回；新稿换掉，互斥也随之取消。）
        /// </summary>
        private const string OpeningBonusPerkId = "dsp_opening_bonus";

        private const string FeatureBuy = "dspVampireBuy";
        private const string FeatureSell = "dspVampireSell";
        private const string BonusKey = "dsp_vampire_penalty";

        // 《状态播报》兼容用的三段文案（12 份 CSV 都有）。
        private const string BcSoonKey = "dsp_vampire_bc_soon";   // 「吸血鬼 {0}天后饥渴」
        private const string BcNowKey = "dsp_vampire_bc_now";     // 「吸血鬼 饥渴中」
        private const string BcBagsKey = "dsp_vampire_bc_bags";   // 「血袋 {0}」

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkVampire);

        private static int Today
        {
            get { try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; } catch { return 0; } }
        }

        private static int LastBloodDay
        {
            get { return ModData.GetInt(LastBloodDayKey, 0); }
            set { ModData.SetInt(LastBloodDayKey, value); }
        }

        // ---------------------------------------------------------------------------------------------
        // 2026-11-30 owner 加强：血袋多管 2 天、蓝血多管一周。
        //
        // 口径照**原版成瘾那一套**（`HealthData.cs:378-396`）：
        //   进食时 `daysSinceXxx = -value`（负值 = 欠着几天不犯瘾），判定是 `>= 3`（`:566/:575/:584`）
        //   ⇒ **实际能顶 N + 3 天**，N 就是那件东西的等级（尼古丁/酒精直接传 value，
        //   麻醉品读物品标签 `NARCOTIC_VALUE`，`HealthData.cs:400`）。
        //
        // 吸血鬼先前没有这个等级概念 —— `DrinkBlood` 一律 `LastBloodDay = Today`，
        // 不管吸哪种血都只顶 3 天。现在补上：
        //   血袋 `blood_bag`      → 等级 2 ⇒ 3 + 2 = **5 天**
        //   蓝血 `blue_blood_bag` → 等级 7 ⇒ 3 + 7 = **10 天**（一周）
        // ---------------------------------------------------------------------------------------------
        internal const int BagCover = 2;    // 血袋等级（3 + 2 = 5 天）
        internal const int BlueCover = 11;  // 蓝血等级（3 + 11 = 14 天；owner 2026-12-08 定稿）

        /// <summary>
        /// 哺乳类生肉 → 等级（能顶的天数 = 3 + 等级）。
        /// owner 2026-12-08 直接给的是**天数**：动物下水 3 / 动物脂肪 5 / 生肉（小）7 / 生肉（标准）10，
        /// 换算成等级就是 0 / 2 / 4 / 7（中文名从游戏本地化表核对过）。
        ///
        /// 2026-12-24 owner：「对一小口食物怎么没有吸血键？」→ 补上 morsel / small_morsel
        /// （「一口食物」「一小口食物」；`FoodItemDirectory.Morsel()/SmallMorsel()`，isMeat:true 的哺乳类生肉，
        /// 肉培养机的通用口粮；以前故意排除，玩家看到它同属生肉却没有右键「吸血」）。
        /// 这两样 owner 没给天数 → 按 unitValue 排序插进现有阶梯（15 → 3 天；30 → 4 天），
        /// 天数 = 3 + 等级：
        ///     meat_scrap 12 → 3 天；small_morsel 15 → 3 天；morsel 30 → 4 天；
        ///     fat_meat 40 → 5 天；small_raw_meat 65 → 7 天；raw_meat 159 → 10 天。
        /// 右键「吸血」按钮、夜食症自动吃肉的快照、ActivateSlotItem 兜底都读这张表，补进来三处一起生效。
        /// </summary>
        private static readonly Dictionary<string, int> MeatLevels = new Dictionary<string, int>
        {
            { "meat_scrap",     0 },   // 动物下水      3 天
            { "small_morsel",   0 },   // 一小口食物    3 天（owner 2026-12-24 补：按价值插入）
            { "morsel",         1 },   // 一口食物      4 天（同上）
            { "fat_meat",       2 },   // 动物脂肪      5 天
            { "small_raw_meat", 4 },   // 生肉（小）    7 天
            { "raw_meat",       7 },   // 生肉（标准） 10 天
        };

        private const string CoverKey = "dsp_vampire_cover";

        /// <summary>上次吸血给的等级（老档没有这个键 ⇒ 0，等价于旧行为的「管 3 天」）。</summary>
        private static int Cover
        {
            get { return ModData.GetInt(CoverKey, 0); }
            set { ModData.SetInt(CoverKey, value); }
        }

        /// <summary>距犯瘾还剩几天（&lt;= 0 表示已经饥渴）。播报与饥渴判定共用这一份。</summary>
        private static int DaysLeft()
        {
            try { return ThirstDays + Cover - (Today - LastBloodDay); }
            catch { return 0; }
        }

        /// <summary>饥渴 = 距上次吸血超过「3 + 上次那瓶的等级」天。</summary>
        internal static bool IsThirsty()
        {
            if (!Active) return false;
            try { return DaysLeft() <= 0; }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 《状态播报》兼容（2026-11-25）

        /// <summary>
        /// 给《状态播报》（PSBroadcast，工坊 3833026643）用的一段文字，格式照它自己那套
        /// （`成瘾：A &lt;status&gt; · B &lt;status&gt;` 用 ` · ` 分段，见 `CompatBroadcast.Merge`）。
        ///
        /// 内容 = **饥渴倒计时 + 血袋存货**：
        ///   · 还没到门槛 → 「吸血鬼 N天后饥渴」（N = 还差几天）；
        ///   · 已饥渴       → 「吸血鬼 饥渴中」（这是**惩罚态**，`CompatBroadcast` 会把整行提到红色）。
        /// 然后接一段「血袋 N」——把原版 `blood_bag` 和 `blue_blood_bag` 的数量一起数进去。
        ///
        /// 玩家 长春牛霸天 2026-11-25：「吸血鬼特质可以兼容一下状态播报嘛，之前兼容过零食成瘾」。
        /// 零食成瘾那套是 owner 2026-11-12 定调「并到对方那个模组」，这里沿用同一套做法。
        /// </summary>
        internal static string BroadcastSegment()
        {
            if (!Active) return null;
            try
            {
                int left = DaysLeft();
                string head = left > 0 ? Txt.Fmt(BcSoonKey, left) : Txt.Get(BcNowKey);

                string tail = Txt.Fmt(BcBagsKey, CountBloodBags());

                if (string.IsNullOrEmpty(head)) return tail;
                if (string.IsNullOrEmpty(tail)) return head;
                return head + " · " + tail;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：拼状态播报文字失败 " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 店里的血袋数量（红 + 蓝）。
        /// ⚠ `EmporiumEntry.GetItemCountById`（EmporiumEntry.cs:1631）只数**件**、不数堆叠数，
        ///   而且内部遍历的是 `GetAllItems()`（:1405），整店扫一遍 —— 这行只在状态面板/夜报
        ///   构建时算一次，不是每帧，可以接受。
        /// </summary>
        private static int CountBloodBags()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;
                return entry.GetItemCountById("blood_bag") + entry.GetItemCountById("blue_blood_bag");
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 吸食血袋

        /// <summary>给血袋 / 蓝血挂「激活=吸食」（原版没有食用动作）。</summary>
        [HarmonyPatch(typeof(MedsItemDirectory), "BloodBag")]
        internal static class BloodBagPatch
        {
            private static void Postfix(GameItem __result) { AttachDrink(__result, blue: false); }
        }

        [HarmonyPatch(typeof(MedsItemDirectory), "BlueBloodBag")]
        internal static class BlueBloodBagPatch
        {
            private static void Postfix(GameItem __result) { AttachDrink(__result, blue: true); }
        }

        private static void AttachDrink(GameItem item, bool blue)
        {
            if (item == null) return;
            try
            {
                item.canActivateSlotItemFunc = (GameItem it, GameInventory _, SlotMarker _) =>
                    Active && GeneralHelper.IsItemOwned(it);
                item.mayActivateSlotItemFunc = (GameItem it, GameInventory _, SlotMarker _) =>
                    Active && GeneralHelper.IsItemOwned(it);
                item.onActivateSlotItemFunc = (GameItem it, GameInventory inv, SlotMarker _) =>
                {
                    DrinkBlood(it, blue);
                    try { inv.Expel(it); } catch { }
                    try { it.Destroy(); } catch { }
                };
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：给血袋挂吸食失败 " + e.Message);
            }
        }

        private static void DrinkBlood(GameItem item, bool blue)
        {
            try
            {
                LastBloodDay = Today;
                Cover = blue ? BlueCover : BagCover;     // 等级：蓝血 7 / 血袋 2（见 BagCover/BlueCover 注释）
                DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：吸食" + (blue ? "蓝血" : "血袋")
                          + "（等级 " + Cover + "），可顶 " + (ThirstDays + Cover) + " 天（当前日 " + Today + "）");

                if (blue)
                {
                    GrantOpeningBonus();
                }

                // 吸完血，把柜台/物品栏上还挂着的 −8% 惩罚标签刷掉
                RescanCounters("吸完血");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：吸食处理失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 食用生肉（2026-12-08 新稿）

        /// <summary>右键菜单里的「食用生肉」行（与零食成瘾同一套菜单机制）。</summary>
        internal static RichTextElement MeatButton;
        internal const string MeatButtonName = "nodeButtonEatMeat";
        internal const string MeatTextKey = "dsp_vampire_eat_meat";

        /// <summary>能不能对这一件「食用生肉」：特质生效 + 是那四种肉之一 + 物品属于玩家。</summary>
        internal static bool CanEatMeat(GameItem item)
        {
            if (!Active || item == null) return false;
            try
            {
                if (item.identifier == null || !MeatLevels.ContainsKey(item.identifier)) return false;
                return GeneralHelper.IsItemOwned(item);
            }
            catch { return false; }
        }

        /// <summary>
        /// 右键点「食用生肉」：吃掉一份（数量 &gt;1 就减一，否则整件销毁），
        /// 记一次饥渴覆盖（等级见 `MeatLevels`），并刷新 −8% 惩罚标签。
        /// </summary>
        internal static void EatMeatFromMenu(GameItem item)
        {
            if (!CanEatMeat(item)) return;
            try
            {
                int level;
                if (!MeatLevels.TryGetValue(item.identifier, out level)) return;
                string id = item.identifier;

                try
                {
                    if (item.unitCount > 1)
                    {
                        item.unitCount--;
                        try { item.Validate(); } catch { }
                    }
                    else
                    {
                        item.parentInventory?.Expel(item);
                        item.Destroy();
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 吸血鬼：吃生肉消耗失败 " + e.Message); }

                ApplyMeatRelief(id, level, "吃了生肉");
                StoreUIManager.Instance?.Notify(Txt.Get("dsp_vampire_ate_meat"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：吃生肉失败 " + e.Message);
            }
        }

        /// <summary>
        /// 记一次生肉覆盖（等级见 <see cref="MeatLevels"/>）并刷新场上的惩罚标签。
        /// 右键「吸血」行与「夜食症」自动进食共用这一处——两边都只做「吃掉一件」，
        /// 计时与重算逻辑不能各写一份（2026-12-24：夜食自动吃生肉时也要走这里）。
        /// </summary>
        private static void ApplyMeatRelief(string id, int level, string reason)
        {
            LastBloodDay = Today;
            Cover = level;
            RescanCounters(reason);
            DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：" + reason + " " + id + "（等级 " + level + "），可顶 "
                      + (ThirstDays + level) + " 天（当前日 " + Today + "）");
        }

        // ---------------------------------------------------------------- 原版夜食症自动吃生肉（2026-12-24）
        //
        // 原版**没有**直接的「吃生肉」激活动作：FoodItemDirectory 里四种生肉只设了 FOOD / MEAT /
        // CALORIE 标签，没有 onActivateSlotItemFunc（整个文件只有 red_beer 有激活回调）；
        // ItemContextHandler 的「食用」按钮只会调 GameItem.ActivateSlotItem，MayActivate 无回调即 false。
        // 所以原版自己会消耗玩家生肉的唯一现成路径是「滥食夜游症」
        // `StartingPerkContent.HandleNightEating()`（PlayerStore.cs:2026 每晚调用）：
        // 它从自己拥有的带 CALORIE_VALUE_TAG 的物品里随机挑一件，数量>1 就 SetUnitCount(--)，否则 Destroy ——
        // 完全不经过我们的 EatMeatFromMenu。此前没接这条 ⇒ 夜里吃了生肉，饥渴/−8% 仍在。
        //
        // 做法：只在这一个方法 Prefix 拍下「自己的四种生肉各剩几件」，Postfix 对比 ——
        // 少了的（被 Destroy 或 unitCount 减少）就是它吃的那件，按 MeatLevels 记覆盖。
        private sealed class NightMeatEntry
        {
            public GameItem Item;
            public int Count;
            public string Id;
        }

        /// <summary>
        /// 2026-12-26 老版本游戏（1.0.1 稳定版）兼容：`HiddenStashHelper.GetAllOwnedItemsWithStash()`
        /// 是较新版本才有的（`_dump\game046` / `live1014_all` 都没有；12-18 起才出现）。
        /// 旧版直接引用它会让夜食钩子一 JIT 就抛 MissingMethodException —— 照它的实现自己拼：
        /// `EmporiumEntry.GetAllOwnedItems()` + `HiddenStashHelper.GetParkedItems()` 里 own 的那些。
        /// </summary>
        private static List<GameItem> AllOwnedWithStash()
        {
            try
            {
                var list = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.GetAllOwnedItems() : null;
                if (list == null) list = new List<GameItem>();
                var parked = HiddenStashHelper.GetParkedItems();
                if (parked != null)
                {
                    for (int i = 0; i < parked.Count; i++)
                    {
                        var p = parked[i];
                        if (p != null && GeneralHelper.IsItemOwned(p)) list.Add(p);
                    }
                }
                return list;
            }
            catch { return new List<GameItem>(); }
        }

        [HarmonyPatch(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNightEating))]
        internal static class NightEatingPatch
        {
            private static void Prefix(out List<NightMeatEntry> __state)
            {
                __state = null;
                if (!Active) return;
                try
                {
                    // 没选夜食症时原版进来就 return：不要每夜白扫一遍全店。
                    if (!StartingPerk.IsNightEating()) return;
                    var owned = AllOwnedWithStash();
                    if (owned == null) return;
                    var watch = new List<NightMeatEntry>();
                    for (int i = 0; i < owned.Count; i++)
                    {
                        var it = owned[i];
                        if (it == null || string.IsNullOrEmpty(it.identifier)) continue;
                        if (!MeatLevels.ContainsKey(it.identifier)) continue;
                        watch.Add(new NightMeatEntry { Item = it, Count = it.unitCount, Id = it.identifier });
                    }
                    if (watch.Count > 0) __state = watch;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 吸血鬼：夜食前拍生肉快照失败 " + e.Message);
                }
            }

            private static void Postfix(List<NightMeatEntry> __state)
            {
                var before = __state;
                if (before == null || before.Count == 0 || !Active) return;
                try
                {
                    var after = AllOwnedWithStash();
                    for (int i = 0; i < before.Count; i++)
                    {
                        var entry = before[i];
                        var item = entry.Item;
                        if (item == null) continue;

                        bool stillOwned = false;
                        if (after != null)
                        {
                            for (int j = 0; j < after.Count; j++)
                            {
                                if (ReferenceEquals(after[j], item)) { stillOwned = true; break; }
                            }
                        }

                        // 原版只吃一份：还在但 unitCount 少了 = 从堆里拿了一份；不在了 = 整件被吃。
                        if (stillOwned && item.unitCount >= entry.Count) continue;

                        int level;
                        if (!MeatLevels.TryGetValue(entry.Id, out level)) continue;
                        ApplyMeatRelief(entry.Id, level, "夜食自动吃了生肉");
                        break;   // 一晚只消耗一件（一份）
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 吸血鬼：夜食吃生肉对账失败 " + e.Message);
                }
            }
        }

        // 兜底：任何走「激活/使用」格来吃生肉的路（含别的 mod 给生肉挂的食用回调）都要计数。
        // 原版四种生肉没有 onActivateSlotItemFunc（见上），所以正常情况下这条不会被触发；
        // 但它没有副作用——只在物品确实是玩家拥有、特质生效的四种生肉之一时记一次覆盖。
        [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
        internal static class ActivateMeatPatch
        {
            private static void Prefix(GameItem __instance, out int __state)
            {
                __state = -1;   // 负数 = 这次不是「玩家拥有的四种生肉」，不跟踪
                try
                {
                    if (!CanEatMeat(__instance)) return;
                    __state = __instance.unitCount;
                }
                catch { __state = -1; }
            }

            // ⚠ 必须等原方法跑完、确认真的消耗了才记（不能 Prefix 无条件给）：ActivateSlotItem
            // 在 onActivateSlotItemFunc == null 时只是空调用，直接调用它（别的 mod 的入口）并不会吃。
            private static void Postfix(GameItem __instance, int __state)
            {
                if (__state < 0) return;
                try
                {
                    // 吃掉了（整件销毁 → parentInventory 已断；或从堆里减一 → unitCount 变小）才计数。
                    bool consumed = __instance.parentInventory == null || __instance.unitCount < __state;
                    if (!consumed) return;
                    int level;
                    if (!MeatLevels.TryGetValue(__instance.identifier, out level)) return;
                    ApplyMeatRelief(__instance.identifier, level, "使用生肉");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 吸血鬼：食用生肉判定失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 舌灿莲花

        /// <summary>
        /// 按 **id** 判断身上有没有某个特质。`StartingPerk` 没有重写 Equals（_global\StartingPerk.cs:4-14），
        /// `List&lt;StartingPerk&gt;.Contains(x)` 走引用比较：`PerkDefs.Find` 拿到的实例未必就是
        /// `PlayerStore.startingPerks` 里那一个（存档反序列化、心灵重编程器另建），拿它判重会判漏。
        /// </summary>
        private static bool HasPerkById(IEnumerable<StartingPerk> perks, string id)
        {
            if (perks == null || string.IsNullOrEmpty(id)) return false;
            foreach (var p in perks)
            {
                if (p != null && p.id == id) return true;
            }
            return false;
        }

        /// <summary>
        /// 吸蓝血 → 获得「开门红」。
        ///
        /// ⚠ 2026-11-30 owner 新稿：「吸取蓝血会使你获得**开门红**特质。」
        ///   旧版给的是原版「舌灿莲花」`diplomatic`，且与吸血鬼互斥；新稿换掉了这个奖励，
        ///   互斥也随之取消（`StartingOptions.AddPerk(PerkVampire, …)` 已不再列 `diplomatic`）。
        ///
        /// 为什么**不收回**：新稿只写「获得」，没写「直到再次饥渴」。
        /// 而开门红本身是「7% 起、每天 −1%、归零即消失」的一次性特质（见 `OpeningBonus.Expire`），
        /// 它自己会烧完，不需要我们再去摘 —— 再摘一次反而会和 Expire 抢。
        ///
        /// **已经有了就刷新回 7%**（owner 2026-11-30：「如果有了开门红，刷新其效果为 7%」）：
        /// 不叠加第二份，只把衰减起点重置到今天 ⇒ 立刻又是满值，并重贴场上已有的货。
        /// </summary>
        private static void GrantOpeningBonus()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;

                if (HasPerkById(store.startingPerks, OpeningBonusPerkId))
                {
                    OpeningBonus.RefreshToFull("吸蓝血刷新");
                    return;
                }

                var def = PerkDefs.Find(OpeningBonusPerkId);
                if (def == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 吸血鬼：找不到开门红定义 " + OpeningBonusPerkId);
                    return;
                }
                store.startingPerks.Add(def);
                OpeningBonus.MarkStart("蓝血授予");
                OpeningBonus.RefreshToFull("蓝血授予");
                DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：吸蓝血获得开门红（7% 交易奖励，逐日递减至消失）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：授予开门红失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 饥渴 −8% 交易惩罚（同摇摆/千千静听那套 ItemFeature）

        [HarmonyPatch(typeof(GameItem), nameof(GameItem.OnAddedToClientArea))]
        internal static class AddedToClientPatch
        {
            private static void Postfix(GameItem __instance) { ApplyOne(__instance, "摆上客户区"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
        internal static class NextClientPatch
        {
            private static void Postfix() { RescanCounters("叫下一位顾客"); }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SetupWaitingClient))]
        internal static class WaitingClientPatch
        {
            private static void Postfix() { RescanCounters("早晨客户到场"); }
        }

        private static GameInventory _hookedBackInv;

        /// <summary>
        /// 换存档/读档复位（2026-12-16 可靠性深检，手册 §67）：清掉上一档的
        /// `backInvinvElement` 引用（旧实例连同整条库存图被静态字段钉住）。
        /// 功能不受影响 —— 新档实例 `ReferenceEquals` 必为 false，本来就会重挂。
        /// </summary>
        internal static void ResetSession()
        {
            _hookedBackInv = null;
        }

        internal static void EnsureBackHook()
        {
            if (!Active) return;
            try
            {
                var back = EmporiumEntry.Instance?.backInvinvElement;
                if (back == null) return;
                if (ReferenceEquals(_hookedBackInv, back)) return;
                back.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                    back.onSlotAddItemEndFunc,
                    (Action<GameItem, GameInventory, SlotMarker>)((it, inv, mk) => ApplyOne(it, "摆上内柜台")));
                _hookedBackInv = back;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：挂内柜台钩子失败 " + e.Message);
            }
        }

        private static void RescanCounters(string reason)
        {
            if (!Active) return;
            try
            {
                // 2026-12-24：原版 `OnRemovedFromWeightedArea` / 背包 `onSlotAddItemFunc` 只清
                // TemporarySelling（且只清 owned）与 TemporaryBuying，**不保证**把我们挂的
                // dspVampireBuy/Sell 从「已经离开柜台、进了别的容器」的物品上摘掉。
                // 只扫前后柜台会把这类陈旧标签漏掉：吃完肉后玩家仍能在别处看到「饥渴 (+8%)」。
                // 先全店摘一遍（不判 Active，专清自家两个 id），再按当前饥渴状态扫柜台重挂。
                StripPenaltyFeatures();
                EnsureBackHook();
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;
                ScanCounter(entry.frontInvinvElement, reason);
                ScanCounter(entry.backInvinvElement, reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：重算柜台失败 " + e.Message);
            }
        }

        private static void ScanCounter(GameInventory inv, string reason)
        {
            try
            {
                if (inv == null || inv.childItems == null) return;
                foreach (var it in new List<GameItem>(inv.childItems))
                {
                    if (it != null) ApplyOne(it, reason);
                }
            }
            catch { }
        }

        private static void ApplyOne(GameItem item, string reason)
        {
            if (item == null || !Active) return;

            if (!IsThirsty())
            {
                try
                {
                    item.RemoveItemFeatureByID(FeatureBuy);
                    item.RemoveItemFeatureByID(FeatureSell);
                }
                catch { }
                return;
            }

            try
            {
                var blueprint = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                if (blueprint == null) return;

                bool buying = !GeneralHelper.IsItemOwned(item)
                              && (blueprint.clientIntent == StoreClient.ClientIntent.SELL
                                  || blueprint.clientIntent == StoreClient.ClientIntent.SELLNBUY);

                string id = buying ? FeatureBuy : FeatureSell;
                item.RemoveItemFeatureByID(id);

                var feature = new ItemFeature(buying
                    ? ItemFeature.FeatureType.TemporaryBuying
                    : ItemFeature.FeatureType.TemporarySelling);
                feature.identifier = id;
                feature.category = id;
                feature.valueStage = ItemFeature.ValueStage.Market;

                string display = Txt.Get(BonusKey).Replace("X", PenaltyPercent.ToString());
                feature.SetPublicDisplay(display);
                feature.SetActualDisplay(display);
                feature.isFeatureMatch = true;
                // 饥渴是惩罚：卖出方向 −8%、买入方向 +8%（双设，暴露后不回原价）
                feature.SetPreExposedValueMod(buying ? PenaltyPercent : -PenaltyPercent);
                feature.SetValueModifier(buying ? PenaltyPercent : -PenaltyPercent);

                item.AddItemFeature(feature);
                DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：[" + reason + "] 饥渴，给 " + item.identifier
                          + " 挂 " + PenaltyPercent + "% 交易惩罚（" + (buying ? "买入" : "卖出") + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：加交易惩罚失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 连续 14 天不熬夜治愈（owner 2026-12-17）

        /// <summary>
        /// 「熬夜」在本游戏里的现成口径 = **夜里外出**（去 AfterhourLocation）。
        /// 反编译依据（_global\MapUIManager.cs:276-277，`OnGoingOutside`）：
        ///   `PlayerStore.Instance.healthData.wentToAfterhoursLastNight = true;`
        ///   `PlayerStore.Instance.lastAfterhourOutingDay = StoreStation.Instance.dayCounter;`
        /// 而 `StoreShutterButton.EndAndClose`（_global\StoreShutterButton.cs:221）在每天关店时把
        /// `wentToAfterhoursLastNight = false` 清掉 —— 所以到睡觉那一刻（EndNight → healthData.OnSleep）
        /// 这个 bool 就是「今晚有没有外出」。
        ///
        /// 计数时机与**原版成瘾治愈同款**：`HealthData.OnSleep()`（_global\HealthData.cs:249-299，
        /// 原版 nicotine/alcohol/narcotic 的 20 天自愈就在这里做；由 EndNight 调，PlayerStore.cs:1750）。
        /// 一晚一次；再用 `DryDayKey` 记下已计入的 dayCounter，重复调用/读档不会重复计数。
        /// 中途外出一天 → 计数清零。
        /// </summary>
        [HarmonyPatch(typeof(HealthData), nameof(HealthData.OnSleep))]
        internal static class SleepCurePatch
        {
            private static void Postfix()
            {
                try { AdvanceCureStreak(); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 吸血鬼：治愈计数失败 " + e.Message); }
            }
        }

        private static void AdvanceCureStreak()
        {
            if (!Active) return;
            var store = PlayerStore.Instance;
            if (store == null) return;

            int today = Today;
            int lastCounted = ModData.GetInt(DryDayKey, int.MinValue);
            if (lastCounted == today) return;      // 这一天已经计过（防重复）

            bool wentOut = false;
            try
            {
                wentOut = store.healthData != null && store.healthData.wentToAfterhoursLastNight;
                if (!wentOut) wentOut = store.lastAfterhourOutingDay == today;
            }
            catch { }

            int streak = ModData.GetInt(DryStreakKey, 0);
            if (wentOut) streak = 0;
            else streak++;

            ModData.SetInt(DryStreakKey, streak);
            ModData.SetInt(DryDayKey, today);
            DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：连续不熬夜 " + streak + "/" + CureDays
                       + " 天（第 " + today + " 天，今晚" + (wentOut ? "外出→清零" : "未外出") + "）");

            if (streak >= CureDays) CureAddiction();
        }

        /// <summary>连续 14 天不熬夜 → 治愈：移除特质并清掉场上残留的惩罚特征。</summary>
        private static void CureAddiction()
        {
            try
            {
                // 先清场上惩罚特征：特质一摘 Active 变 false，ApplyOne 会提前 return，不清就永久残留。
                StripPenaltyFeatures();
                StartingPerk.RemovePerk(StartingOptions.PerkVampire);
                ModData.SetInt(DryStreakKey, 0);
                DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：连续 " + CureDays + " 天不熬夜，成瘾已治愈（特质已移除）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：治愈失败 " + e.Message);
            }
        }

        /// <summary>
        /// 把全店所有物品上的吸血鬼惩罚特征（只剩自家 <see cref="FeatureBuy"/> / <see cref="FeatureSell"/>）
        /// 摘掉，与 ApplyOne 的清理同源。**不判 `Active`**：这条必须在特质已被摘掉之后也能跑
        /// （`Active == false` 正是它的主要调用场景），否则等于没写。
        ///
        /// 调用方：
        ///   · <see cref="CureAddiction"/> —— 连续 14 天不熬夜治愈；
        ///   · <see cref="MindReprogrammerCompat.PerkRemovedPatch"/> —— 心灵重编程器摘掉 `dsp_vampire`
        ///     （TR-01，2026-12-22：`ApplyOne` 首句 `!Active` 提前 return，清理分支进不去 ⇒ 特征永久残留）。
        /// </summary>
        internal static void StripPenaltyFeatures()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                // isOwn:false —— 顾客柜台上未售出的货也可能挂着惩罚特征（ApplyOne 的 buying 分支）
                var all = store.FindAllItem(false);
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    var it = all[i];
                    if (it == null) continue;
                    try
                    {
                        it.RemoveItemFeatureByID(FeatureBuy);
                        it.RemoveItemFeatureByID(FeatureSell);
                    }
                    catch { }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：清理惩罚特征失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 换天对账饥渴

        /// <summary>换天：达到饥渴门槛就收回舌灿莲花 + 刷掉/挂上惩罚标签。</summary>
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
        internal static class BeginDayPatch
        {
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    // 2026-11-30 新稿：蓝血给的是「开门红」，它自己会烧完（OpeningBonus.Expire），
                    // 饥渴不再需要收回任何东西。
                    RescanCounters("换天");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 吸血鬼：换天对账失败 " + e.Message);
                }
            }
        }

        /// <summary>幂等标记：开局血袋 + 开局即饥渴只结算一次（owner 2026-11-29，同蛇油/洗钱口径）。</summary>
        private const string GrantedStartKey = "dsp_vampire_granted_start";

        /// <summary>开局送一个血袋并置开局即饥渴 —— 只结算一次（GrantedKey 短路，连 LastBloodDay 重置一起短路）。</summary>
        internal static void GrantAtStart()
        {
            if (!Active) return;
            if (ModData.GetBool(GrantedStartKey, false)) return;   // 局中雄星壮志/重编程器再拿到也不再发、也不重置饥渴（2026-11-29 修复重发 bug）
            try
            {
                var bag = ItemSpawner.Spawn("blood_bag");
                if (bag == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 吸血鬼：造不出血袋");
                    return;
                }
                // ⚠ 同 §60：`MoveItemToInventory` 是 void，只有 `parentInventory != null` 才算真放下。
                try { ModHelper.MoveItemToInventory(bag); } catch { }
                if (bag.parentInventory == null) { try { GraphUtils.EmporiumTryAdd(bag); } catch { } }
                // owner 2026-11-28 口径：开局即饥渴，与原版成瘾「开局即戒断」对齐
                // （HealthData.InitStartingAddictionWithdrawal 把 daysSince 直接设 3，HealthData.cs:233-248）。
                // 等价于「开局就是第 3 天没吸血」：Today - LastBloodDay >= ThirstDays 立即成立。
                LastBloodDay = Today - ThirstDays;
                DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：开局即饥渴（与开局即戒断对齐，吸掉开局送的血袋即解除）");
                if (bag.parentInventory != null)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 吸血鬼：开局发了一个血袋");
                }
                else
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 吸血鬼：开局血袋没放进任何容器（仓库满？），已销毁");
                    try { bag.Destroy(); } catch { }
                }
                ModData.SetBool(GrantedStartKey, true);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 吸血鬼：发血袋失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 血袋右键标签（owner 2026-12-24：也得叫「吸血」）

        /// <summary>
        /// 原版 `ItemContextHandler.SetButtonColor(buttonActivate, …)` 对带 MEDICAL 标签的物品写死
        /// `handler_btn_consume`（「食用」）；我们给血袋挂了激活回调（饮血）却没有自定义按钮文字。
        /// owner 口径：吸血鬼时血袋的右键标签也要叫「吸血」→ Postfix 在 buttonActivate 已设好文字和颜色之后，
        /// 把它换成本 mod 的 `dsp_vampire_eat_meat`（12 语已统一为「吸血 / Drink blood…」）。
        /// 只在 Vampire.Active 且物品是 blood_bag / blue_blood_bag 时生效，其它物品照原样。
        /// </summary>
        [HarmonyPatch(typeof(ItemContextHandler), "SetButtonColor")]
        internal static class BloodBagLabelPatch
        {
            private static AccessTools.FieldRef<ItemContextHandler, RichTextElement> _buttonActivate;
            private static AccessTools.FieldRef<ItemContextHandler, GameItem> _currentItem;

            private static void Postfix(ItemContextHandler __instance, RichTextElement button, RichTextElement selectedButton, bool isEnabled)
            {
                try
                {
                    if (!Active || __instance == null || button == null) return;
                    if (_buttonActivate == null) _buttonActivate = AccessTools.FieldRefAccess<ItemContextHandler, RichTextElement>("buttonActivate");
                    if (_currentItem == null) _currentItem = AccessTools.FieldRefAccess<ItemContextHandler, GameItem>("currentItem");
                    if (!ReferenceEquals(button, _buttonActivate(__instance))) return;
                    var item = _currentItem(__instance);
                    if (item == null) return;
                    string id = item.identifier;
                    if (id != "blood_bag" && id != "blue_blood_bag") return;

                    // 2026-12-25：去掉 Traverse 反射（工坊扫描器判 reflection-external：Traverse.Field）。
                    //   SetButtonColor 已经按 选中/禁用 状态把按钮文字和颜色设好了；这里只要把文字换成
                    //   「吸血」并保留原来的颜色：先记住当前文字颜色，SetText 重设文字，再把颜色写回去。
                    var textNode = button.GetText();
                    var textComp = textNode != null ? textNode.text : null;
                    bool hasColor = textComp != null;
                    var keepColor = hasColor ? textComp.color : UnityEngine.Color.white;
                    button.SetText(Txt.Get("dsp_vampire_eat_meat"), 10000, RenderHandler.ColorPalette.White);
                    if (hasColor && textComp != null) textComp.color = keepColor;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 吸血鬼：血袋右键标签替换失败 " + e.Message);
                }
            }
        }
    }
}
