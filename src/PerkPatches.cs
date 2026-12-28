using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特质的实际效果补丁。ModLoader 在 mod Init/OnEnable 之前已经对整份程序集 PatchAll，
    /// 所以这里只需要挂 [HarmonyPatch]，不用手动打。
    ///
    /// 已实现：心照不宣 / 电商（顾客数端）/ 没有垃圾（只拦垃圾桶清理）
    /// </summary>
    internal static class PerkPatches
    {
        // ---------------------------------------------------------------- 收掉旧版留下的「地下交易」服务行
        // 0.9.447 及以前，「没有垃圾」会自己往 storeService 里加一行
        // `DSP_UNDERGROUND_TRADE`（5 信用点）并在夜里替玩家结算。
        // 0.9.448 起清洁服务回归原版（原版清洁服务自带那条夜间地下交易），这行就成了
        // 「勾了扣钱但不干活」的死行。旧存档里它可能已经被存下来了，所以这里清掉。
        // 幂等：列表里没有就直接返回，一天扫十几行，成本可以忽略。
        internal static void RetireLegacyUndergroundService(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                var list = store != null ? store.storeService : null;
                if (list == null) return;
                int removed = 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var s = list[i];
                    if (s == null || s.id != "DSP_UNDERGROUND_TRADE") continue;
                    list.RemoveAt(i);
                    removed++;
                }
                if (removed > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：清掉旧版留下的「地下交易」服务行 " + removed
                              + " 条（清洁服务已回归原版，夜间地下交易走原版那条，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 没有垃圾：清理旧服务行失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 心照不宣
        // "只要治安部声望大于0，进行搜查的总会是腐败督查。"
        // StoreClientList.CreateInspectionClient(int personality, bool fromShowcase)
        //   personality 0 = 常规督查, 1 = 诡异督查(shady), 2 = 腐败督查(lazy, isLazyInspector = true)
        [HarmonyPatch(typeof(StoreClientList), "CreateInspectionClient")]
        internal static class TacitInspectorPatch
        {
            private static void Prefix(ref int personality, bool fromShowcase)
            {
                try
                {
                    bool active = StartingOptions.Has(StartingOptions.PerkTacit);
                    int secRep = StoreReputation.GetSecReputation();
                    // 诊断（owner 反馈：开了心照不宣还是来了「可靠的」盘查员，需要定位是哪一环断的）
                    DiagSwitch.Log(Plugin.LogTag + " 盘查生成：personality=" + personality
                              + " fromShowcase=" + fromShowcase
                              + " 心照不宣=" + (active ? "开" : "关")
                              + " 治安部声望=" + secRep);

                    if (!active) return;
                    if (secRep <= 0) return;   // 设计稿：必须「大于 0」才算
                    // 「腐败的检查员」= personality 1（可疑的治安部盘查员）：
                    // 只有 personality == 1 时对话里才会出现「提出贿赂」，可以花钱直接打发走。
                    // （personality 2 是「懒惰的」，只是不翻垃圾桶，不是腐败。）
                    if (personality == 1) return;

                    personality = 1;
                    DiagSwitch.Log(Plugin.LogTag + " 心照不宣：本次盘查改为可疑的盘查员（可贿赂）");
                }
                catch (Exception e)
                {
                    // ⚠ 前缀里抛异常会被 Harmony 吞掉、原方法带着**未修改**的参数继续跑
                    // （玩家 2026-11-15 报：声望 7.5>0 却来了「治安部盘查员」而不是「可疑盘查员」）。
                    // 所以这里必须自己兜住并留日志，配合下面的 Postfix 做二次纠正。
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：盘查员改写前缀异常 " + e);
                }
            }
        }

        /// <summary>
        /// 兜底：前缀万一没生效（异常 / 被别的 mod 覆盖），这里按 displayName 再纠正一次，
        /// 保证「心照不宣 + 治安部声望>0」时玩家看到的永远是「可疑盘查员」。
        /// </summary>
        [HarmonyPatch(typeof(StoreClientList), "CreateInspectionClient")]
        internal static class TacitInspectorPostfixPatch
        {
            private static void Postfix(ref StoreClient __result)
            {
                try
                {
                    if (__result == null) return;
                    if (!StartingOptions.Has(StartingOptions.PerkTacit)) return;
                    if (StoreReputation.GetSecReputation() <= 0) return;
                    if (__result.identifier != "securityInspector") return;

                    string normal = LocHelper.GetLocalizedClientName("name_security_inspector");
                    string shady = LocHelper.GetLocalizedClientName("name_shady_security_inspector");
                    if (string.IsNullOrEmpty(shady) || __result.displayName == shady) return;
                    if (__result.displayName != normal) return;   // 懒惰督查等别的形态，别动

                    __result.displayName = shady;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：盘查员兜底改名失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 心照不宣：展示柜里的赃物/违禁品也算
        // 原版 StoreClientManager.HandleShowCaseSecurity()：
        //     if (展示柜里有严重违禁品 || 严重赃物)
        //             AddClient(StoreClientList.CreateInspectionClient(0, fromShowcase: true));
        // 注意它**写死了 personality = 0（常规督查）**，根本没走上面的 CreateInspectionClient 补丁链路，
        // 所以心照不宣在这条路上不生效：展示柜摆了赃物，来的永远是正经督查，没法贿赂。
        // 这里直接接管：条件不变，但换成 personality = 1（可疑的盘查员 = 可贿赂）。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleShowCaseSecurity))]
        internal static class TacitShowcaseInspectorPatch
        {
            private static bool Prefix(StoreClientManager __instance)
            {
                bool active = StartingOptions.Has(StartingOptions.PerkTacit);
                try
                {
                    int secRep = StoreReputation.GetSecReputation();
                    // 注意：IsShowCaseContainSeriousStolen() 里有 SetHeat + RNG 掷骰，
                    // 所以整个判定只在这里做一次（拿不到就返回 false 跳过原版，避免重复掷骰）。
                    bool contraband = ShowcaseHelper.IsShowCaseContainSeriousContraband();
                    bool stolen = !contraband && ShowcaseHelper.IsShowCaseContainSeriousStolen();
                    DiagSwitch.Log(Plugin.LogTag + " 展示柜盘查判定：违禁品=" + (contraband ? "有" : "无")
                              + " 赃物=" + (stolen ? "有" : "无")
                              + " 心照不宣=" + (active ? "开" : "关")
                              + " 治安部声望=" + secRep);

                    if (!contraband && !stolen) return false;                  // 等价原版：什么都不做
                    if (!active || secRep <= 0) return true;                    // 交给原版（personality 0）
                    __instance.AddClient(StoreClientList.CreateInspectionClient(1, fromShowcase: true));
                    DiagSwitch.Log(Plugin.LogTag + " 心照不宣：展示柜里有严重赃物/违禁品，盘查也改成可贿赂的可疑盘查员");
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：展示柜盘查接管失败，回退原版 " + e.Message);
                    return true;
                }
            }
        }

        /// <summary>
        /// 诊断：盘查对话生成时，把"贿赂为什么没出现"的关键数字打出来（只关心可疑盘查员）。
        /// 原版规则：贿赂额 = clamp(100 + 天数×2 − 治安部声望×2, 40, 400)；
        /// 只有 `现金 ≥ 贿赂额` 时才会往对话里加"贿赂"选项 → 钱不够就只剩"接受盘查"。
        /// </summary>
        // ⚠ 不用 [HarmonyPatch] 属性：`StoreClientDialogList` 的静态构造里有 `LocalizedLines.Dialogue(...)`。
        internal static class InspectionBribeProbe
        {
            private static bool _installed;

            internal static bool InspectionProbeInstalled => _installed;

            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var target = AccessTools.Method(typeof(StoreClientDialogList), "SecurityDialogInspectionLastLine");
                    if (target == null) return;
                    var harmony = new Harmony(Plugin.HarmonyId);
                    harmony.Patch(target,
                        prefix: new HarmonyMethod(
                            typeof(InspectionBribeProbe).GetMethod(nameof(Prefix),
                                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)),
                        postfix: new HarmonyMethod(
                            typeof(InspectionBribeProbe).GetMethod(nameof(Postfix),
                                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    _installed = true;
                }
                catch (System.Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 挂盘查贿赂诊断补丁失败（下次再试）" + e.Message);
                }
            }

            private static void Prefix(ref int personality)
            {
                try
                {
                    if (personality != 0) return;
                    if (!StartingOptions.Has(StartingOptions.PerkTacit)) return;
                    if (StoreReputation.GetSecReputation() <= 0) return;
                    // 这里是「可疑盘查员才会加贿赂选项」的唯一开关；即使客户是被
                    // personality=0 造出来的，这里也把它掰回 1 —— 双保险。
                    personality = 1;
                    DiagSwitch.Log(Plugin.LogTag + " 心照不宣：盘查对话强制走可疑盘查员（可贿赂）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：盘查对话改写失败 " + e.Message);
                }
            }

            private static void Postfix(int personality, bool fromShowcase)
            {
                try
                {
                    if (personality != 1) return;
                    int bribe = ContrabandHelper.GetBribeAmount();
                    int cash = PlayerStore.Instance != null ? PlayerStore.Instance.playerCash : -1;
                    int secRep = StoreReputation.GetSecReputation();
                    DiagSwitch.Log(Plugin.LogTag + " 心照不宣：盘查 dialogue personality=" + personality
                              + " fromShowcase=" + fromShowcase
                              + " 贿赂额=" + bribe + " 现金=" + cash + " 治安部声望=" + secRep
                              + " → 贿赂选项" + (cash >= bribe ? "会出现" : "不会出现（现金不足）"));
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 电商
        // "每天会少来一位买家"（玩家 2026-11-16 报：「橱窗下面吸引的用户始终为一」）
        //
        // ⚠ 原来是对 `GetNormalCustomerCount()` 一律 -1，但它是**总预算**：
        //   `HandleNormalClient`（StoreClientManager.cs:1343-1388）先按它填「橱窗吸引来的顾客」，
        //   再用剩余额度（`normalCustomerCount - num`，:1375）填随机顾客。
        //   从总数里扣 1 → 橱窗把预算吃满时，被扣掉的是**橱窗那位**（玩家看到「始终一」）。
        //
        // 现在的口径：**橱窗那一份不动，只少一位随机顾客**。
        internal static class EcommerceCustomerPatch
        {
            /// <summary>正在跑 `HandleNormalClient`（= 生成今天顾客）的窗口内。</summary>
            private static bool _inNormalGen;

            /// <summary>今天已经少发过一位随机顾客了。</summary>
            private static bool _droppedRandom;

            [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.HandleNormalClient))]
            internal static class GenWindowPatch
            {
                private static void Prefix()
                {
                    _inNormalGen = StartingOptions.Has(StartingOptions.PerkEcommerce);
                    _droppedRandom = false;
                }

                private static void Postfix()
                {
                    _inNormalGen = false;
                }
            }

            /// <summary>面板显示仍按「少一位」显示；生成时给回原版预算，橱窗不受影响。</summary>
            [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))]
            internal static class CountPatch
            {
                private static void Postfix(ref int __result)
                {
                    if (!StartingOptions.Has(StartingOptions.PerkEcommerce)) return;
                    if (_inNormalGen) return;            // 生成阶段：交还原版预算
                    if (__result <= 0) return;
                    __result -= 1;                        // 面板显示口径
                }
            }

            /// <summary>生成阶段把**第一位随机顾客**置空（原版循环自带 null 判断，不会炸）。</summary>
            [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.PickClient))]
            internal static class DropOneRandomPatch
            {
                private static void Postfix(ref StoreClient __result)
                {
                    if (!_inNormalGen || _droppedRandom) return;
                    if (__result == null) return;
                    _droppedRandom = true;
                    __result = null;
                    DiagSwitch.Log(Plugin.LogTag + " 电商：今天少来一位随机顾客（橱窗吸引来的不受影响）");
                }
            }
        }

        // "多收到一个市场委托"：每天在原有随机委托之外，保底再塞一个
        [HarmonyPatch(typeof(StoreRequest), nameof(StoreRequest.StartDay))]
        internal static class EcommerceExtraRequestPatch
        {
            private static void Postfix()
            {
                // 统一入口：每天只加 1 个（开局那一次也走同一个去重标记）
                Ecommerce.AddDailyRequest();
            }
        }

        // ---------------------------------------------------------------- 心照不宣（盘查间隔 -1 天）
        // 清单 L222-224（2026-12-20 最终权威）：「盘查间隔减少一天。」
        // 原版 ComputeInspectionCooldownRange 算出的 min/max 就是盘查间隔的天数区间；
        // 这里用 Postfix 把它整体减 1（保底 min>=1 / max>=2，与原版钳制一致），不改犯罪值。
        [HarmonyPatch(typeof(StoreClientManager), "ComputeInspectionCooldownRange")]
        internal static class TacitInspectionRatePatch
        {
            private static void Postfix(ref int min, ref int max)
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkTacit)) return;
                    min -= 1;
                    max -= 1;
                    if (min < 1) min = 1;
                    if (max < 2) max = 2;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：盘查间隔 -1 天失败 " + e.Message);
                }
            }
        }

        // "小偷、扒手和食物窃贼的造访概率提高一半"（清单 L224）
        // 原版这三类只在黑市池 `StoreClientList.blackMarketPool` 里，权重分别是
        //   thief 50；pettyThief / foodThief 75/50/25（按吸引力档位）。
        //
        // 2026-12-22 债 F-06：旧实现是 Prefix 里自己算权重 + 自己调 create() 然后 `return false`
        //   —— 那会**绕过其它 mod 对 RandomClientPool.Pick 的 Prefix/Postfix**（结构风险），
        //   而且只认 `create.Method.Name` 三个名字（改名的条目匹配不到）。
        // 现在改成：Prefix 只**临时**把黑市池里窃贼条目的本轮权重 ×1.5（四舍五入），
        //   然后 `return true` 让**原版 Pick 照常跑**（别的 mod 的补丁照常生效）；
        //   Postfix/Finalizer 把权重原样写回（即使原版/别人抛异常或短路也会还原）。
        //   「谁算窃贼」用委托相等判定（`StoreClientList.CreateThief` 等三个静态方法），
        //   名字匹配只作兜底。
        [HarmonyPatch(typeof(RandomClientPool), nameof(RandomClientPool.Pick))]
        internal static class TacitThiefPatch
        {
            private const float ThiefWeightMultiplier = 1.5f;
            private static readonly string[] ThiefCreatorNames = { "CreateThief", "CreatePettyThief", "CreateFoodThief" };

            /// <summary>本轮被临时改过的权重（要还原）：(tierWeights 数组, 下标, 原值)。</summary>
            private sealed class Saved
            {
                public List<int[]> arrays = new List<int[]>();
                public List<int> indexes = new List<int>();
                public List<int> values = new List<int>();
                public void Add(int[] arr, int idx, int oldValue)
                {
                    arrays.Add(arr); indexes.Add(idx); values.Add(oldValue);
                }
                public void Restore()
                {
                    for (int i = 0; i < arrays.Count; i++)
                    {
                        try { arrays[i][indexes[i]] = values[i]; } catch { }
                    }
                }
            }

            private static bool Prefix(RandomClientPool __instance, int tier, out Saved __state)
            {
                __state = null;
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkTacit)) return true;
                    if (__instance == null || !ReferenceEquals(__instance, StoreClientList.blackMarketPool)) return true;
                    var entries = __instance.entries;
                    if (entries == null || entries.Count == 0) return true;
                    if (tier < 0 || tier > 2) return true;

                    Saved saved = null;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var entry = entries[i];
                        if (entry == null || entry.tierWeights == null || tier >= entry.tierWeights.Length) continue;
                        if (!IsThiefCreator(entry.create)) continue;
                        int w = entry.tierWeights[tier];
                        int nw = (int)Math.Round(w * ThiefWeightMultiplier, MidpointRounding.AwayFromZero);
                        if (nw == w) continue;
                        if (saved == null) saved = new Saved();
                        saved.Add(entry.tierWeights, tier, w);
                        entry.tierWeights[tier] = nw;
                    }
                    __state = saved;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：窃贼权重 ×1.5 临时改写失败（退回原版）" + e.Message);
                    // 若已经改了一半，这里也要还原
                    try { __state?.Restore(); } catch { }
                    __state = null;
                }
                return true;   // 始终让原版 Pick 跑（保留其它 mod 的补丁）
            }

            private static void Postfix(Saved __state)
            {
                try { __state?.Restore(); } catch { }
            }

            private static Exception Finalizer(Exception __exception, Saved __state)
            {
                try { __state?.Restore(); } catch { }
                return __exception;
            }

            private static bool IsThiefCreator(Func<StoreClient> create)
            {
                try
                {
                    if (create == null) return false;
                    // 直接比委托（同一静态方法、同一 target）：改名/包一层就不会命中，但这比按名字更可靠。
                    try
                    {
                        if (create == StoreClientList.CreateThief) return true;
                        if (create == StoreClientList.CreatePettyThief) return true;
                        if (create == StoreClientList.CreateFoodThief) return true;
                    }
                    catch { }
                    if (create.Method == null) return false;
                    return Array.IndexOf(ThiefCreatorNames, create.Method.Name) >= 0;
                }
                catch { return false; }
            }
        }

        // ---------------------------------------------------------------- 垃圾管道 / 走私垃圾桶：不再屏蔽清洁服务
        // owner 2026-12-18：「垃圾管道和走私垃圾桶现在都不应该屏蔽清洁服务了啊」「历史改动就有」。
        // 以前「建在垃圾场上（现已改名垃圾管道）」会把 JANITORIAL_SERVICE 从夜间列表里藏掉
        // （HideJanitorialServicePatch）并跳过整个 HandleJanitorial（JanitorialDisabledPatch），
        // 还跳过索耶的推销（SkipJanitorIntroductionPatch）。后果：同时带垃圾管道 + 走私垃圾桶时
        // 夜间根本没有清洁服务可勾 → 依赖清洁服务开启的「地下交易」也就做不了
        // （玩家 Repulse 反馈）。
        // 现在两个特质都**不**屏蔽清洁服务：这三个补丁整体删除，让原版：
        //   · 列表里正常出现「清洁服务」并可勾选；
        //   · HandleJanitorial 照常跑（肮脏度、清桶、地下交易都在它里面）；
        //   · 索耶的清洁服务介绍照常第 10 天上门（否则 JANITORIAL_SERVICE 永远 introduced=false）。
        // 垃圾管道的效果只剩 TrashChute：解锁垃圾场暗格 + 垃圾桶右键「倾倒」。
        // 「走私垃圾桶是否让清洁服务清空桶内物品」仍由「清垃圾」开关决定（见 NoTrashClearTrashPatch）。

        // ---------------------------------------------------------------- 没有垃圾：垃圾桶不被清洁服务清理
        // 原版 `HandleJanitorial()` 用了清洁服务时会调 `ClearTrash()`，而 `ClearTrash()` 是：
        //     garbageLevel = 0;
        //     foreach (垃圾桶里的东西) if (!危险废料 && !在走私暗格里) Destroy();
        // 这里只拦**销毁**这一步：肮脏度照旧归零（等于自己打扫），桶里的东西一件都不动。
        // 于是「垃圾桶被改造为走私暗格且不再被清洁服务清理」成立，而清洁服务本身、
        // 索耶的剧情、原版清洁服务里那条地下交易全都保持原样。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.ClearTrash))]
        internal static class NoTrashClearTrashPatch
        {
            private static bool Prefix(PlayerStore __instance)
            {
                if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return true;
                // 2026-12-25 owner 定稿（走私垃圾桶重做）：
                //   · 原垃圾桶 = 走私暗格 → 清洁服务**不再**清里面的东西（整段改由我们接手，返回 false）；
                //   · 右边新增的「丢弃&交易」格 → **2026-12-28 起不再自动清空**。
                // 玩家反馈（秋华夏叶）：放在右侧格准备交易的东西，次日早上打开垃圾箱突然消失。
                // 根因：原版 HandleJanitorial 勾了清洁服务时先 HandleExchange（只销毁匹配上的材料，
                // 未匹配的留在右侧格），随后调 ClearTrash → 本 Prefix 的 DiscardAll 把右侧格内
                // **所有**非危险废料物品一起销毁。该格现在同时承担「交易」用途，自动清空会连
                // 交易材料/没匹配上的成品一起清掉。现在只把 garbageLevel 归零并拦截原版销毁，
                // 格内物品原样保留（玩家要丢的垃圾不会在夜里被吞）。
                try
                {
                    if (__instance != null) __instance.garbageLevel = 0;
                    // 2026-12-28 玩家「垃圾桶无法销毁物品，无论哪边」：恢复原版「夜间清洁销毁垃圾」的通道，
                    // 但只销毁**玩家用 Discard 热键（默认 Delete）扔进垃圾桶**的带标记物品（见 NoTrashDiscard.MarkedKey）；
                    // 手动拖进右格准备交易的材料/成品不带标记，原样保留（0.9.1020 修复不回归）。
                    int n = NoTrashDiscard.ClearMarkedDiscards();
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：夜间清洁销毁「丢弃」标记物品 " + n + " 件；其余（含交易物）原样保留");
                }
                catch { }
                return false;
            }
        }

        // ---------------------------------------------------------------- 2026-12-28：Delete 热键在走私垃圾桶内的销毁语义
        // 原版 StoreUIManager.Update 里 `KeyBindHelper.GetKeyDown("trash_item")`（默认 Delete）调 private TryTrashHoveredItem：
        // 把鼠标悬停的拥有物 TryAcceptAll(trashcan.contentWindow.child) —— 只「扔进垃圾桶」，从来不会当场销毁。
        // 走私垃圾桶（NoTrash）里左侧主格=暗格、右侧=丢弃&交易，夜间原版 ClearTrash 又被我们拦截成只清标记物，
        // 所以玩家在桶内按 Delete 什么都不发生（「无论哪边」）。这里补两件事（只在 NoTrash 生效）：
        //   ① 悬停的物品**已在走私垃圾桶里**（左/右格）→ Prefix 当场销毁（危险废料/原版保留物除外），吃掉原版拖入；
        //   ② 悬停的物品在外面 → 让原版把它 TryAcceptAll 进主格，Postfix 给落进桶里的这件打「待丢弃」标记 → 夜里销毁。
        [HarmonyPatch(typeof(StoreUIManager), "TryTrashHoveredItem")]
        internal static class NoTrashTrashKeyPatch
        {
            // 2026-12-28 玩家「走私垃圾桶右侧侧边，无法丢弃物品」：
            //   · Ensure() 把垃圾桶窗口 child 包成了 MachineryStack（不是 GameInventory）→ 原版 TryTrashHoveredItem 里
            //     `trashcan.contentWindow?.child is GameInventory` 恒 false → 原版整段空转（外面按 Delete 丢不进、里面按也不管）；
            //   · 旧 Prefix 还先问 MayRemove()/MaxNumRemove()（挂在我们包出来的右格/垃圾桶 fixture 下会被原版持有权/
            //     可移除判据挡掉）→ 也不成立。
            // 现在这里完全接管（只在 NoTrash）：悬停拥有物 → 已在桶内（左/右格）按 Delete 直接销毁（DestroyIfInTrash 内已做
            // 危险废料/原版保留物豁免）；在桶外按 Delete → 自己 TryAcceptAll 进「丢弃&交易」右格（满则主格），并 MarkForDiscard，
            // 让当晚清洁销毁（ClearMarkedDiscards 只销毁带标记的；手动拖入右格做交易的不带标记，原样保留）。
            private static bool Prefix()
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return true;
                    var store = PlayerStore.Instance;
                    if (store == null || store.playerLocation != PlayerStore.PlayerLocation.IN_STORE) return true;
                    if (MapUIManager.Instance != null && MapUIManager.Instance.isOutside) return true;
                    var entry = EmporiumEntry.Instance;
                    if (entry == null || entry.trashcan == null) return true;
                    if (ItemMouseDragHandler.current != null && ItemMouseDragHandler.current.IsDraggingItem) return true;
                    if (UIDragHandler.isDraggingAnyUI) return true;
                    var hovered = RenderHandler.RaycastElement<GameItem>(UnityEngine.Input.mousePosition);
                    if (hovered == null || ReferenceEquals(hovered, entry.trashcan)) return true;
                    if (!GeneralHelper.IsItemOwned(hovered)) return true;   // 只处理自己的东西（与原版一致）

                    if (NoTrashDiscard.IsInsideSmugglerTrash(hovered))
                    {
                        // 已在桶内：按 Delete 直接销毁（不依赖 MayRemove：原版对垃圾桶 fixture 下的包装格会误判不可移除）
                        NoTrashDiscard.DestroyIfInTrash(hovered);
                        return false;
                    }

                    // 桶外：不靠原版（它的 contentWindow.child 检查已因包装失效）——自己塞进右边「丢弃&交易」格（优先）或主格
                    var target = NoTrashDiscard.Grid;
                    if (target == null) target = NoTrashDiscard.MainGridSafe();
                    if (target == null) return true;
                    string id0 = hovered.identifier;
                    var before = SnapshotStacks(target, id0);
                    int left = GraphUtils.TryAcceptAll(target, hovered);
                    bool accepted = left == 0 && (hovered.parentInventory != null || hovered.unitCount <= 0);
                    GameInventory used = target;
                    if (!accepted)
                    {
                        // 右格放不下（例如没有合法槽位）：换主格再试（并堆成功时源物品会被扣到 0）
                        var main = NoTrashDiscard.MainGridSafe();
                        if (main != null && !ReferenceEquals(main, target))
                        {
                            before = SnapshotStacks(main, id0);
                            left = GraphUtils.TryAcceptAll(main, hovered);
                            accepted = left == 0 && (hovered.parentInventory != null || hovered.unitCount <= 0);
                            used = main;
                        }
                    }
                    if (!accepted) return false;   // 吞掉：原版在包装桶下是空转，别让它再乱跑
                    // 并堆时源物品 uniqueId 会变成 0 份的空壳（被 Expel）——要标记的是被并进去的那一堆。
                    bool merged = hovered.parentInventory == null || hovered.unitCount <= 0;
                    if (merged)
                    {
                        GameItem host = null;
                        try
                        {
                            foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(used))
                            {
                                if (it == null || it.identifier != id0) continue;
                                int was;
                                if (!before.TryGetValue(it.uniqueId, out was) || it.unitCount > was) { host = it; break; }
                            }
                        }
                        catch { }
                        if (host != null) hovered = host;
                    }
                    NoTrashDiscard.MarkForDiscard(hovered);
                    try { AudioManager.Instance.TryPlayOne(hovered.soundDragEnd, hovered.soundDragStart); } catch { }
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：Delete 把桶外物品放进「丢弃&交易」格并打「待丢弃」标记（夜间清洁销毁） " + (hovered.identifier ?? "?"));
                    return false;
                }
                catch (Exception e)
                {
                    try { DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：Delete 丢弃处理失败 " + e.Message); } catch { }
                    return true;
                }
            }

            private static Dictionary<int, int> SnapshotStacks(GameInventory inv, string id)
            {
                var map = new Dictionary<int, int>();
                try
                {
                    if (inv == null || string.IsNullOrEmpty(id)) return map;
                    var all = GraphUtils.FindAllChildrenType<GameItem>(inv);
                    if (all != null) foreach (var it in all) if (it != null && it.identifier == id) map[it.uniqueId] = it.unitCount;
                }
                catch { }
                return map;
            }

            private static void Postfix()
            {
                // 兼容：万一原版路径还能跑（没被包装/其它情况），落进桶里的仍补标记。
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return;
                    var entry = EmporiumEntry.Instance;
                    if (entry == null || entry.trashcan == null) return;
                    var hovered = RenderHandler.RaycastElement<GameItem>(UnityEngine.Input.mousePosition);
                    if (hovered == null || ReferenceEquals(hovered, entry.trashcan)) return;
                    if (NoTrashDiscard.IsInsideSmugglerTrash(hovered)) NoTrashDiscard.MarkForDiscard(hovered);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 没有垃圾：夜间地下交易改成开关控制
        // 玩家 ardoursin2 / cinder4kimo（2026-11-15）报：
        //   「走私垃圾桶：清洁服务会导致内容物被弹到楼上，数目过多会触发物品无法拾取、物品消失」
        //   「使用清理选项会检查容器内和机器内的可被黑市交易的物品，想保存的物品被交换掉，容易损失重要模组」
        //
        // 反编译根因：`PlayerStore.HandleJanitorial()`（PlayerStore.cs:1958-1995）在用了清洁服务时依次做
        //   `exchangeManager.Reset(); exchangeManager.HandleExchange();`   ← 地下交易
        //   然后交付 `exchangeManager.TransferBuffer();`                    ← 成品塞进垃圾桶，满了直接销毁
        // 而 `ExchangeBarter.GetRequiredItems()` **只从 `emporium.trashcan` 里找交换材料**，
        // `Accept()` 会把这些材料 `Destroy()`。原版垃圾桶本来就该是「扔进去=丢掉」，没问题；
        // 但我们把垃圾桶改成了**暗格**，玩家的存货全在里面 → 每晚被当交换材料吃掉。
        //
        // owner 2026-11-15 裁决定稿：不一刀切关掉，改成一个**夜间服务开关**「地下交易」：
        //   · 只有带「没有垃圾」时才出现；· 只有打开清洁服务才能开；· 默认关（暗格安全）。
        // 开关状态由 `UndergroundTradeService` 维护，这里只问它「今晚跑不跑」。
        [HarmonyPatch(typeof(ExchangeManager), nameof(ExchangeManager.HandleExchange))]
        internal static class NoTrashSkipExchangePatch
        {
            private static bool Prefix()
            {
                // 2026-12-27 owner：地下交易不再看我们这个开关 —— 由原版 HandleJanitorial 的时间节点与
                // 判断（清洁服务勾选 + isExchangeUnlocked + 未 BM_DISTRUSTED）决定跑不跑。
                // 这里只在它真的跑时开「交易作用域」：材料/成品只认右侧「丢弃&交易」格。
                if (StartingOptions.Has(StartingOptions.PerkNoTrash))
                {
                    try { NoTrashDiscard.EnterTradeScope(); } catch { }
                }
                return true;
            }

            private static void Postfix()
            {
                try
                {
                    if (StartingOptions.Has(StartingOptions.PerkNoTrash)) NoTrashDiscard.ExitTradeScope();
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(ExchangeManager), nameof(ExchangeManager.TransferBuffer))]
        internal static class NoTrashSkipExchangeDeliveryPatch
        {
            private static bool Prefix(ExchangeManager __instance)
            {
                if (!StartingOptions.Has(StartingOptions.PerkNoTrash))
                {
                    return true;                              // 没带这个特质：照原版（垃圾桶主格）
                }
                // 2026-12-27 owner：「然后交易改在右边这边栏来而不是左边」—— 地下交易的成品
                //   （itemsBuffer）原先 GraphUtils.TryAcceptAllOrDestroy(trashcan, …) 会先塞进
                //   左边主暗格（甚至会挤满）。现在改投右侧「丢弃&交易」格。
                // 2026-12-28 玩家「消防酸」：「交易区域太小了，交易项目多了换出来的物品会直接卡掉」。
                //   根因：上面那句 TryAcceptAllOrDestroy 在右格（5×8=40 格）放不下时会直接 Destroy 成品；
                //   「地下交易所生效两次」又让产出翻倍，一晚多笔成交必然溢出。
                //   现改走 NoTrashDiscard.DeliverExchangeBuffer：右格按需**只涨不缩**地扩容（尺寸记档），
                //   到上限仍放不下就溢出到玩家主物品栏 → 左主暗格；都满才留在 itemsBuffer
                //   等下一晚重试 —— 全程不销毁任何成品，也不再无条件 buf.Clear()。
                try
                {
                    var buf = __instance != null ? __instance.itemsBuffer : null;
                    if (buf == null) return false;   // 缓冲为空/未初始化：不跑原版 foreach（原版对 null 会抛异常）
                    if (!NoTrashDiscard.DeliverExchangeBuffer(buf))
                        return true;    // 右侧格还没建好 → 退回原版，别丢东西
                    return false;
                }
                catch (Exception e)
                {
                    // ⚠ 绝不退回原版 TransferBuffer：它会对放不下的成品调 DestroyIfUnplaced 直接销毁。
                    //   这里出错时宁可让成品留在 itemsBuffer 里（下晚 TransferBuffer 再试），也不吞掉。
                    Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：成品交付出错，成品保留在交付缓冲不销毁（下晚重试） " + e.Message);
                    return false;
                }
            }
        }

        // ---------------------------------------------------------------- 走私垃圾桶：地下交易所「生效两次」
        // 2026-12-25 owner 定稿：「地下交易所生效两次。」「在第5轮检索完之后还会再检索一轮。」
        // 做法：原版 HandleExchange 在清洁服务开启时执行一遍；这里在它跑完后（特质生效 + 开关开着）
        // Reset() 一次再整轮跑一遍 —— 每条 barter 的 currentBarterCounter 恢复成 barterCounterPerNight，
        // 相当于把今晚的「检索」多跑一轮（原版 5 轮之外再补 1 轮）。用静态 _secondPass 防递归。
        [HarmonyPatch(typeof(ExchangeManager), nameof(ExchangeManager.HandleExchange))]
        internal static class NoTrashDoubleExchangePatch
        {
            private static bool _secondPass;

            private static void Postfix(ExchangeManager __instance)
            {
                try
                {
                    if (_secondPass) return;
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return;
                    _secondPass = true;
                    try
                    {
                        __instance.Reset();
                        __instance.HandleExchange();
                    }
                    finally { _secondPass = false; }
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：地下交易所再检索一轮（生效两次）");
                }
                catch (Exception e)
                {
                    _secondPass = false;
                    Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：地下交易所第二轮失败 " + e.Message);
                }
            }
        }

        // 2026-12-27 owner：地下交易改成**只从右侧「丢弃&交易」格**取材料（左边主暗格里的存货不动）。
        //   只在交易作用域（HandleExchange 进行中）限制：丢弃格里的物品照原版 BarterCondition 条件判定；
        //   不在丢弃格里的（主暗格 / 其它地方）一律不作数。
        //   ⚠ 不能在作用域外也动 IsItemValid —— 那会影响普通顾客的物物交换（BarterOffer）。
        [HarmonyPatch(typeof(BarterCondition), nameof(BarterCondition.IsItemValid))]
        internal static class NoTrashDiscardNotForExchangePatch
        {
            private static bool Prefix(GameItem gameItem, ref bool __result)
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return true;
                    if (!NoTrashDiscard.InTradeScope) return true;
                    if (gameItem != null && NoTrashDiscard.IsDiscardItem(gameItem)) return true;
                    __result = false;
                    return false;
                }
                catch { }
                return true;
            }
        }

        //  hacked keycard（FindStoredAccess 会直接遍历垃圾桶 list，不经过 IsItemValid）：
        //  交易作用域内只认右侧「丢弃&交易」格里的卡。
        [HarmonyPatch(typeof(HackedKeycardHelper), nameof(HackedKeycardHelper.IsHackedKeycard))]
        internal static class NoTrashDiscardNotHackedKeyPatch
        {
            private static bool Prefix(GameItem item, ref bool __result)
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return true;
                    if (!NoTrashDiscard.InTradeScope) return true;
                    if (item != null && NoTrashDiscard.IsDiscardItem(item)) return true;
                    __result = false;
                    return false;
                }
                catch { }
                return true;
            }
        }

    }
}

