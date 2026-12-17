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
                    var harmony = new Harmony(Plugin.ModId + ".bribeprobe");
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

        // ---------------------------------------------------------------- 心照不宣（盘查频率）
        // "盘查更加频繁" —— 只在「计算盘查频率」时把犯罪值当多 100 点（不改真实的犯罪记录）。
        // 原版 ComputeInspectionCooldownRange 一开头就读 GetTotalTraffickingCrimes()，没有可注入的入口，
        // 所以这里 Prefix 直接接管整段分档计算（逻辑与 StoreClientManager.cs:590-641 一致，仅 crimes +100）。
        [HarmonyPatch(typeof(StoreClientManager), "ComputeInspectionCooldownRange")]
        internal static class TacitInspectionRatePatch
        {
            private const int VIRTUAL_CRIMES = 100;

            private static bool Prefix(ref int min, ref int max)
            {
                if (!StartingOptions.Has(StartingOptions.PerkTacit)) return true;
                if (PlayerStore.Instance == null || PlayerStore.Instance.secData == null) return true;

                int crimes = PlayerStore.Instance.secData.GetTotalTraffickingCrimes() + VIRTUAL_CRIMES;
                if (crimes >= 750)      { min = 1; max = 2; }
                else if (crimes >= 600) { min = 2; max = 2; }
                else if (crimes >= 450) { min = 2; max = 3; }
                else if (crimes >= 300) { min = 3; max = 3; }
                else if (crimes >= 150) { min = 3; max = 4; }
                else                    { min = 3; max = 5; }

                if (StoreReputation.IsPerkUnlocked("SEC_TRUSTED"))            { min += 2; max += 4; }
                if (StoreReputation.IsPerkUnlocked("SEC_THOROUGH_INSPECTION")) { min--;    max--;    }
                if (min < 1) min = 1;
                if (max < 2) max = 2;
                return false;   // 用我们的结果，跳过原方法
            }
        }

        // "小偷、扒手和食物窃贼的造访频率提高" → owner 改口径：每个普通客人有 5% 概率直接生成为这三类之一
        //   （原来是借黑灯那套「展示柜邀请」把三条概率 ×1.5，配合销赃开局会变成一夜全是黑市的人，
        //     观众反馈过强，所以改成固定 5% 的逐客判定，且只影响普通客人，不动展示柜/黑灯）。
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.PickClient))]
        internal static class TacitThiefPatch
        {
            private const int ThiefChancePercent = 5;

            private static readonly string[] ThiefIds = { "thief", "pettyThief", "foodThief" };

            private static void Postfix(ref StoreClient __result)
            {
                if (!StartingOptions.Has(StartingOptions.PerkTacit)) return;

                try
                {
                    if (!RNG.Roll(ThiefChancePercent)) return;

                    var id = ThiefIds[RNG.GetRandomIntExculsive(0, ThiefIds.Length)];
                    var client = StoreClientListDict.CreateStoreClient(id);
                    if (client == null) return;

                    DiagSwitch.Log(Plugin.LogTag + " 心照不宣：这位客人被生成为 " + id
                              + "（" + ThiefChancePercent + "% 判定命中，原为 "
                              + (__result != null ? __result.identifier : "null") + "）");
                    __result = client;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 心照不宣：生成窃贼失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 夜间服务列表里隐藏"清洁服务"
        // owner 2026-11-11 定稿：「没有垃圾」**不再**动清洁服务（文案只剩「垃圾桶=走私暗格 /
        // 不被清洁服务清理 / 仍可把东西放柜台外被捡走」三句），所以隐藏服务只留给
        // 「建在垃圾场上」——那个特质的文案才是「清洁服务无法生效、自己打扫」。
        // 真正的列表是 EndOfDayUIManager.InitUI() 动态生成的：
        //     foreach (StoreService item in PlayerStore.Instance.storeService)
        //         if (!(!item.unlocked || flag)) BuildServiceRow(item);
        // 所以只要在生成之前把 JANITORIAL_SERVICE 标记成未解锁，它就不会出现在列表里。
        // （原版会在剧情/读档时把 unlocked 重新置 true，所以每次开面板前都要压一次。）
        [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI))]
        internal static class HideJanitorialServicePatch
        {
            private static void Prefix()
            {
                bool noClean = StartingOptions.Has(StartingOptions.PerkOnDump);
                if (!noClean) return;

                try
                {
                    var service = StoreService.GetJanitorialService();
                    if (service == null) return;
                    service.unlocked = false;
                    service.isUsing = false;
                    DiagSwitch.Log(Plugin.LogTag + " 清洁服务：已从夜间服务列表隐藏（建在垃圾场上）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 清洁服务：隐藏失败 " + e.Message);
                }
            }
        }
        // ---------------------------------------------------------------- 清洁服务失效（只给「建在垃圾场上」）
        // 「建在垃圾场上」的描述是「夜间清洁服务和任何相关内容无法生效。你会自行打扫卫生。」
        // → 不但不清理，也不累积 garbageLevel（原版未使用清洁服务时是 +2/+晚）。
        //
        // ⚠「没有垃圾」以前共用这段（连带隐藏服务、改写索耶台词、另开一个 5 信用点的
        //   地下交易服务）。owner 2026-11-11 把它的文案改成「垃圾桶被改造为走私暗格且
        //   不再被清洁服务清理。你仍然可以将物品在闭店前放到柜台外以使其被捡走。」→
        //   清洁服务、索耶剧情、原版清洁服务里那条地下交易全部回归原样，
        //   我们只拦「清理垃圾桶」这一步（见下面的 NoTrashClearTrashPatch）。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleJanitorial))]
        internal static class JanitorialDisabledPatch
        {
            private static bool Prefix()
            {
                bool onDump = StartingOptions.Has(StartingOptions.PerkOnDump);
                if (!onDump) return true;
                if (PlayerStore.Instance == null) return false;

                // 明确要求：肮脏度一直为 0（不涨也不掉）
                PlayerStore.Instance.garbageLevel = 0;

                // 原版这段清理逻辑里还兼着「消掉店铺被砸的状态」（isVandalized）。
                // 我们跳过了整个方法，就必须自己补这一句，否则被砸过一次就永远是"被砸"，
                // 展示柜访客数等会一直吃惩罚。
                if (PlayerStore.Instance.isVandalized)
                {
                    PlayerStore.Instance.isVandalized = false;
                    PlayerStore.Instance.daySinceLastVandalism = 0;
                    DiagSwitch.Log(Plugin.LogTag + " 清洁服务失效：顺手清掉被砸状态（自己打扫）");
                }

                // ⚠ 必须自己补一次「清桶」。原版全工程只有这里的 `HandleJanitorial()`（PlayerStore.cs:1979）
                // 会调 `PlayerStore.ClearTrash()`（定义在 :1990），我们返回 false 跳过整段，
                // 等于让垃圾桶永久不清 —— 2026-11-19 玩家实测：0.9.674 改成「只在垃圾场才铺到地面」之后，
                // 桶里的剩货再没有出口，几天塞满 10×10 桶格，之后连「拿出来再放回去」也送不走。
                BuiltOnDump.ClearNightTrash("建在垃圾场上：自己打扫");

                DiagSwitch.Log(Plugin.LogTag + " 清洁服务失效（建在垃圾场上）：肮脏度固定为 0");
                return false;   // 跳过原方法：不清理、也不累积垃圾
            }
        }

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
                // 2026-12-17 owner：夜间服务新增「清垃圾」开关（见 UndergroundTradeService）——
                //   勾上后走原版 ClearTrash 正常清桶（危险废料与 smuggler_bay_mod 照旧保留）。
                if (UndergroundTradeService.ClearTrashEnabledNow()) return true;
                // 「没有垃圾」与「建在垃圾场上」互斥（StartingOptions 里两边都排了对方），正常不会同时为真。
                // 万一同时为真：让清桶照常执行 —— 「建在垃圾场上」那一套（桶=垃圾场的入口、过夜清桶）
                // 必须有出口，否则桶会永久塞满（2026-11-19 玩家实测的死锁）。
                // ⚠ 2026-12-11：owner 定稿 D 解除了两者的互斥，于是「同时有垃圾管道」这条绕过**不能再无条件放行** ——
                //   那会让走私暗格里的东西被清洁服务清掉（走私垃圾桶的核心效果直接失效）。
                //   但也不能直接删：垃圾管道原本靠「清桶」当出口，删了会永久塞满（2026-11-19 实测死锁）。
                //   暂定口径：**只要选了走私垃圾桶就保留桶内物品**（尊重它的效果）；桶的出口由
                //   「清垃圾」开关负责（2026-12-17 起），不靠原版清桶兜。
                try
                {
                    if (__instance != null) __instance.garbageLevel = 0;
                    DiagSwitch.Log(Plugin.LogTag + " 没有垃圾：清洁服务不清理垃圾桶（走私暗格），桶里的东西原样保留");
                }
                catch { }
                return false;
            }
        }

        // ---------------------------------------------------------------- 没有垃圾：夜间「清垃圾」开关（独立于清洁服务）
        // owner 2026-12-17（玩家林曦：「暗格垃圾桶不能倒垃圾是bug吗」「夜间服务有没有一个独立于清洁服务之外的，
        // 是否清垃圾的选项？@Viz 选了还是没用」）：
        //   · 勾了「清垃圾」且清洁服务**没开**时，原版 HandleJanitorial 会直接 return（只加肮脏度），
        //     不会调 ClearTrash —— 所以这里在 Postfix 里补清桶内容（只清桶，不动 garbageLevel）。
        //   · 清洁服务开着时由原版 HandleJanitorial → ClearTrash 清（上面 Prefix 已放行）。
        // 销毁口径照原版 ClearTrash：跳过危险废料与 IsKeptInTrash（smuggler_bay_mod 及其子物品）。
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleJanitorial))]
        internal static class NoTrashNightClearPatch
        {
            private static void Postfix(PlayerStore __instance)
            {
                try
                {
                    if (!StartingOptions.Has(StartingOptions.PerkNoTrash)) return;
                    if (!UndergroundTradeService.ClearTrashEnabledNow()) return;
                    var jan = StoreService.GetJanitorialService();
                    if (jan != null && jan.isUsing) return;      // 清洁服务开着：原版已经清过了
                    var entry = EmporiumEntry.Instance;
                    if (entry == null || entry.trashcan == null) return;
                    var list = GraphUtils.FindAllChildrenType<GameItem>(entry.trashcan);
                    int n = 0;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var it = list[i];
                        if (it == null) continue;
                        if (GeneralHelper.IsHazardousWaste(it) || IsKeptInTrash(it)) continue;
                        try { it.CloseContentWindow(includeChildren: true); it.Destroy(); n++; } catch { }
                    }
                    if (n > 0) DiagSwitch.Log(Plugin.LogTag + " 清垃圾：夜间独立清桶 " + n + " 件（清洁服务未开）");
                }
                catch (Exception e) { DiagSwitch.Warn(Plugin.LogTag + " 清垃圾：夜间清桶失败 " + e.Message); }
            }

            private static bool IsKeptInTrash(GameItem item)
            {
                try
                {
                    if (item.IsID("smuggler_bay_mod")) return true;
                    return GraphUtils.FindParentType(item, (GameItem parent) => parent.IsID("smuggler_bay_mod")) != null;
                }
                catch { return false; }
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
                if (UndergroundTradeService.EnabledNow()) return true;
                DiagSwitch.Log(Plugin.LogTag + " 地下交易：开关没开（或清洁服务没开），跳过硬垃圾桶换货");
                return false;
            }
        }

        [HarmonyPatch(typeof(ExchangeManager), nameof(ExchangeManager.TransferBuffer))]
        internal static class NoTrashSkipExchangeDeliveryPatch
        {
            private static bool Prefix()
            {
                return UndergroundTradeService.EnabledNow();
            }
        }

        // ---------------------------------------------------------------- 别再让索耶上门推销清洁服务
        // 原版第 10 天（StoreClientManager 里 dayCounter == 10 那段）会派 janitorIntroduction：
        // 索耶上门说「不能自己打扫，必须花钱雇我，不然砸店」，并顺带把 JANITORIAL_SERVICE 置为
        // introduced/unlocked。「建在垃圾场上」的文案就是「清洁服务无法生效、自己打扫」，
        // 这段剧情和它的威胁对玩家纯属误导，所以直接不让他上门。
        // （「没有垃圾」不再拦——它的清洁服务是正常可用的，索耶该来推销。）
        [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.AddClient))]
        internal static class SkipJanitorIntroductionPatch
        {
            // 参数名必须和原方法一致（L: AddClient(StoreClient storeClient)），
            // 写成 client 会在挂补丁时抛 "Parameter client not found"。
            private static bool Prefix(StoreClient storeClient)
            {
                if (storeClient == null) return true;
                if (storeClient.identifier != "janitorIntroduction") return true;

                if (!StartingOptions.Has(StartingOptions.PerkOnDump)) return true;

                DiagSwitch.Log(Plugin.LogTag + " 建在垃圾场上：跳过索耶的清洁服务介绍（第 10 天那段）");
                return false;
            }
        }
    }
}










