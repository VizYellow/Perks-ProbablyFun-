using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 前助理（-1）：
    ///   ① 和杰克逊博士交易时获得 10% 的交易奖励
    ///   ② 每 4 天可以通过电话联系博士上门收购
    ///   ③ 初始解锁「杰克逊投资 I」
    ///
    /// 现成接口：
    ///   · 杰克逊上门 = StoreClientList.CreateInventor()（identifier "inventor"，意图 SELLNBUY，收 MATERIAL/损坏模组）
    ///   · 电话簿 = PlayerStore.Instance.PhoneClientDict（Dictionary&lt;long, StorePhoneClient&gt;）
    ///   · 对话表 = PhoneClientList.DialogFuncs（Dictionary&lt;string, Func&lt;StorePhoneClient, Dialogue&gt;&gt;）
    ///   · 冷却 = StorePhoneClient.cooldownDuration / currentCooldown，OnNewDay() 每天 -1
    /// </summary>
    internal static class FormerAssistant
    {
        /// <summary>自定义电话号码（避开 vanilla 的 8376/8815/56371/4615/3319/51189）。</summary>
        internal const long JacksonNumber = 4471L;
        private const string DialogFuncId = "DspJackson";
        private const int CallCooldownDays = 3;

        /// <summary>
        /// 杰克逊博士在店里出现过的所有 client id（原版没有 drJackson 这类 id，全部叫 inventor*）：
        ///   inventor            上门收购（SELLNBUY，收 MATERIAL / 损坏模组）
        ///   inventorStorage     上门卖仓储（SELL，卖 storage_bay_large / machine_bay_ext 等）
        ///   inventorIntro       剧情首次见面
        ///   inventorModuleIntro 剧情：模组介绍
        /// 电话 alias 与「+10% 交易奖励」都用这一份表。
        /// </summary>
        internal static readonly string[] JacksonClientIds =
        {
            "inventor",
            "inventorStorage",
            "inventorIntro",
            "inventorModuleIntro",
        };

        internal static bool IsJackson(string clientIdentifier)
        {
            if (string.IsNullOrEmpty(clientIdentifier)) return false;
            for (int i = 0; i < JacksonClientIds.Length; i++)
            {
                if (JacksonClientIds[i] == clientIdentifier) return true;
            }
            return false;
        }

        /// <summary>新游戏时调用：解锁杰克逊投资 I、+10 交易奖励、注册电话簿。</summary>
        internal static void Setup()
        {
            // ① 初始解锁「杰克逊投资 I」——走 Unlock() 才会执行它的效果（jacksonInvestment += 10）
            if (PlayerStore.Instance != null && PlayerStore.Instance.networkUpgrade != null
                && PlayerStore.Instance.networkUpgrade.TryGetValue("JACKSON1", out var up) && up != null)
            {
                up.Unlock();
                DiagSwitch.Log(Plugin.LogTag + " 前助理：解锁 JACKSON1（杰克逊投资 I）");
            }
            else
            {
                DiagSwitch.Warn(Plugin.LogTag + " 前助理：找不到 JACKSON1 升级项");
            }

            // ② 交易奖励 +10%：与「成瘾惩罚 / 不善议价惩罚」同一套机制 ——
            //    在 GameItem.OnAddedToClientArea 里给商品挂一个 Market 阶段的临时 ItemFeature，
            //    买入 -10（更便宜）、卖出 +10（卖更多）。见下方 JacksonTradeBonusPatch。

            // ③ 注册电话联系人
            RegisterPhoneContact();
        }

        /// <summary>供 Plugin.OnEnable 调用：挂价格漏斗补丁（幂等、失败不致命）。</summary>
        internal static void InstallTradeBonusPatch() { JacksonNegociatedValuePatch.Install(); JacksonDisplayPatch.Install(); }

        /// <summary>读档后电话簿可能被重建，这里补注册一次（幂等）。</summary>
        internal static void OnGameLoaded()
        {
            RegisterPhoneContact();
        }

        private static void RegisterPhoneContact()
        {
            try
            {
                PhoneClientList.DialogFuncs[DialogFuncId] = client => BuildDialog(client);

                var dict = PlayerStore.Instance?.PhoneClientDict;
                if (dict == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 前助理：PhoneClientDict 为空，跳过电话注册");
                    return;
                }
                if (dict.ContainsKey(JacksonNumber)) return;

                dict[JacksonNumber] = new StorePhoneClient
                {
                    displayName = Txt.Get("dsp_former_assistant_contact"),
                    locID = "name_dr._jackson",
                    dialogFuncId = DialogFuncId,
                    cooldownDuration = CallCooldownDays,
                    currentCooldown = 0,
                    phoneState = StorePhoneClient.PhoneState.Regular,
                    // ShownInPhoneBook() = (Cooldown 或 Regular) && dialedBefore
                    // → 置 true 才会直接出现在电话簿里，玩家不用手动背号码
                    dialedBefore = true,
                    alias = new List<string>(JacksonClientIds),
                };
                DiagSwitch.Log(Plugin.LogTag + " 前助理：电话簿已注册 " + JacksonNumber);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前助理：电话注册失败 " + e);
            }
        }

        private static Dialogue BuildDialog(StorePhoneClient client)
        {
            string name = client.GetLocalizedDisplayName();

            if (client.phoneState == StorePhoneClient.PhoneState.Cooldown)
            {
                return PhoneDialogList.GenericCooldown(name);
            }

            // ⚠ 2026-12-05（玩家 Zero-Player）：以前是线性对话（无选项），一打电话就直接排次日上门，
            //   没有「打错了挂掉」的退路。现在照原版供货商模式改成**两个选项**：
            //   ① 请过来 → 排次日 + 进冷却（原有行为）
            //   ② 没事了 → 挂断，不排上门、不进冷却
            //   选项气泡 2 个 ≤ 原版上限 3（dialogChoiceBubbles 定长列表）。

            var root = new Dialogue();
            root.SetText(name, Txt.Get("dsp_former_assistant_call_1"));

            // ── 选项 ①：请过来 ──
            var come = new Dialogue();
            come.SetText("PLAYER", Txt.Get("dsp_fa_call_come"));
            root.AddChoice(ChoiceIcon(), "", "", come, delegate
            {
                // 排到「次日」（与原版供货商一致，不插今天队列）
                PlayerStore.Instance.QueueFuturClient("inventor", 1);
                client.phoneState = StorePhoneClient.PhoneState.Cooldown;
                client.currentCooldown = CallCooldownDays;
                // 杰克逊确认
                come.NextDialogue().SetText(name, Txt.Get("dsp_former_assistant_call_2")).SetEndAction(delegate
                {
                    PhoneUIManager.Instance.OnPhoneDialogEnd();
                });
                DiagSwitch.Log(Plugin.LogTag + " 前助理：已排入次日杰克逊上门收购，冷却 " + CallCooldownDays + " 天");
            });

            // ── 选项 ②：打错了 ──
            var quit = new Dialogue();
            quit.SetText("PLAYER", Txt.Get("dsp_fa_call_quit"));
            root.AddChoice(ChoiceIcon(), "", "", quit, delegate
            {
                quit.NextDialogue().SetText(name, Txt.Get("dsp_fa_call_quit_reply")).SetEndAction(delegate
                {
                    PhoneUIManager.Instance.OnPhoneDialogEnd();
                });
            });

            return root;
        }

        /// <summary>选项图标（照原版所有选项一样用 "$" 那一件，同 StablePartnership.ChoiceIcon）。</summary>
        private static GameItem ChoiceIcon()
        {
            try { return DirectoryMaster.Item("$"); } catch { return null; }
        }
    }

    /// <summary>
    /// 前助理的「+10% 交易奖励」—— owner 2026-11-24 反馈：
    /// 「只有在柜台买博士的东西才有 10%，去博士家里买、或在自己柜台卖东西都没加成」。
    ///
    /// **为什么原来会漏**：旧实现是给商品挂一个 Market 阶段的临时 ItemFeature（+7 月那套），
    /// 只能挂到「已经进过客户区的物品」上 —— 客户区事件只覆盖「博士站你柜台、货摆在外柜台」这一条路：
    ///   · 内柜台（backInvinvElement）我方待售货：走的是 `onSlotAddItemEndFunc`，客户区事件不触发；
    ///   · 去博士家/供货商那边买：那条路根本不是客户区（没有 `OnAddedToClientArea` 可言）。
    ///
    /// **现在改成挂价格的唯一漏斗**：`GameItem.GetNegociatedValue()`
    /// （`GameItem.cs:1740`；`NegociationUIManager.GetFinalOfferValue` 和
    /// `SumNegociatedValue`（一键全卖）都走它），Postfix 里按 ±10% 修正：
    ///   · 物品**不是我们的**（`!IsItemOwned`）→ 我们买 → **−10%**（更便宜）
    ///   · 物品是我们的 → 我们卖 → **+10%**（卖更多）
    /// 只要当前谈价对象是博士（`JacksonClientIds` 任一），不论哪个界面、哪张柜台都吃得到。
    /// 原来那套 ItemFeature 已删除，避免和新逻辑叠成 ±20%。
    /// </summary>
    internal static class JacksonTradeBonus
    {
        internal const int BonusPercent = 10;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFormerAssistant);

        /// <summary>诊断用：记下「谈价时见过的非博士对象」，便于玩家回报「某条路没加成」时定位。</summary>
        private static readonly HashSet<string> _loggedClients = new HashSet<string>();

        internal static bool TryJackson(out StoreClient blueprint)
        {
            blueprint = null;
            try
            {
                var current = PlayerStore.Instance?.currentClientInstance;
                if (current == null) return false;
                blueprint = current.GetClientBlueprint();
                if (blueprint == null) return false;
                return FormerAssistant.IsJackson(blueprint.identifier);
            }
            catch { return false; }
        }

        internal static void ApplyToValue(GameItem item, ref long value)
        {
            if (!Active || item == null || value <= 0) return;
            try
            {
                if (!TryJackson(out _))
                {
                    LogSeenClient();
                    return;
                }

                bool ours;
                try { ours = GeneralHelper.IsItemOwned(item); } catch { ours = false; }
                int pct = ours ? BonusPercent : -BonusPercent;
                long delta = (long)Math.Round(value * (pct / 100.0), MidpointRounding.AwayFromZero);
                long result = value + delta;
                if (result < 1) result = 1;
                if (result != value)
                {
                    // #79：这行在议价面板刷新路径上会被 5Hz × 每行物品反复调用（约 12k 行/分，玩家日志爆掉）。
                    // 闸必须放在**字符串拼接之前**——DiagSwitch.Log(string) 是参数先求值再判 Enabled，
                    // 直接换 Log("…" + …) 仍会每次拼 3~4 个字符串 + 装箱。诊断开时输出文本与原来逐字一致。
                    if (DiagSwitch.Enabled)
                    {
                        DiagSwitch.Log(Plugin.LogTag + " 前助理：谈价 " + item.identifier + " " + value + " → " + result
                                  + "（" + (ours ? "+" : "-") + BonusPercent + "%）");
                    }
                }
                value = result;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前助理：算交易奖励失败 " + e.Message);
            }
        }

        private static void LogSeenClient()
        {
            try
            {
                var bp = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
                if (bp == null) return;
                string id = bp.identifier ?? "(null)";
                if (_loggedClients.Contains(id)) return;
                _loggedClients.Add(id);
                DiagSwitch.Log(Plugin.LogTag + " 前助理：谈价对手不是博士（" + id + "），本单不给交易奖励");
            }
            catch { }
        }
    }

    /// <summary>
    /// 价格的唯一漏斗（`GetFinalOfferValue` / `SumNegociatedValue` 都走它）。
    ///
    /// ⚠ 这里**不用 `[HarmonyPatch]` 属性**：那是 ModLoader 在 `Init` 之前统一 `PatchAll` 的，
    /// 只要有一个补丁目标在当前游戏版本里不存在/签名变了，`PatchAll` 就抛异常 →
    /// **整个 mod 被判 running=False**（玩家 Maven 2026-11-24 报 "mod won't run, shows a invalid operation handle"）。
    /// 改成手动挂（同 BetterBroker 的懒挂写法），失败只警告这一条，其它钩子照常工作。
    /// </summary>
    internal static class JacksonNegociatedValuePatch
    {
        private static bool _installed;
        private static bool _attempted;

        internal static void Install()
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var target = AccessTools.Method(typeof(GameItem), "GetNegociatedValue");
                if (target == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 前助理：找不到 GameItem.GetNegociatedValue，跳过交易奖励补丁");
                    return;
                }
                var harmony = new Harmony(Plugin.ModId + ".jacksonvalue");
                harmony.Patch(target, postfix: new HarmonyMethod(
                    typeof(JacksonNegociatedValuePatch).GetMethod("Postfix",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 前助理：交易奖励补丁已挂（GameItem.GetNegociatedValue）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前助理：挂交易奖励补丁失败（不影响其它功能）" + e.Message);
            }
        }

        private static void Postfix(GameItem __instance, ref long __result)
        {
            JacksonTradeBonus.ApplyToValue(__instance, ref __result);
        }
    }

    /// <summary>
    /// 前助理折扣的**界面显示**补丁。
    ///
    /// 为什么需要：实际价格已经在 `JacksonNegociatedValuePatch`（挂 `GameItem.GetNegociatedValue`，
    /// GameItem.cs:1740）上统一修正，但议价界面的「价格因素」列表只渲染 `item.itemFeatures` 里
    /// 登记过的因素（NegociationUIManager.cs:1148 `BuildExpandedRow` → :1241 `AddFeatureSection`），
    /// 我们的漏斗修正在那里没有落点，于是玩家看到「实际付的钱便宜了 / 卖得多了，但界面一行都没写」。
    ///
    /// 做法：给 `AddFeatureSection`（private static）挂 Postfix，当 `stage == Market`（对应「市场」段）时
    /// 往 sections 塞一个**纯显示**的 ItemFeature：
    ///   · 它**不**加进 `item.itemFeatures`，`AccumulateFeatureStages` 看不到它 → 价格一分不动；
    ///   · 它的 `preExposeValueModifier` 设成 ±10，只为让 `GetPublicDisplay()`（ItemFeature.cs:190）
    ///     自动拼出「-前助理 (-10%)」这种和原版因素行一致的「(±N%)」后缀；
    ///   · 买卖方向与 `JacksonTradeBonus.ApplyToValue` 同口径：我方物品=卖=+10%，对方物品=买=-10%。
    /// </summary>
    internal static class JacksonDisplayPatch
    {
        private static bool _installed;
        private static bool _attempted;

        internal static void Install()
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var target = AccessTools.Method(typeof(NegociationUIManager), "AddFeatureSection");
                if (target == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 前助理：找不到 NegociationUIManager.AddFeatureSection，跳过折扣显示补丁");
                    return;
                }
                var harmony = new Harmony(Plugin.ModId + ".jacksondisplay");
                harmony.Patch(target, postfix: new HarmonyMethod(
                    typeof(JacksonDisplayPatch).GetMethod("Postfix",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 前助理：折扣显示补丁已挂（NegociationUIManager.AddFeatureSection）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前助理：挂折扣显示补丁失败（不影响实际价格）" + e.Message);
            }
        }

        private static void Postfix(GameItem item, ItemFeature.ValueStage stage, string title,
            List<(string, List<ItemFeature>)> sections)
        {
            if (stage != ItemFeature.ValueStage.Market) return;
            if (item == null || sections == null) return;

            ItemFeature feature = BuildDisplayFeature(item);
            if (feature == null) return;

            // 原方法刚把「市场」段加进 sections（若有市场因素）；找到它就把本行塞进去，
            // 否则自建一段（沿用原版市场段标题）。
            for (int i = sections.Count - 1; i >= 0; i--)
            {
                if (string.Equals(sections[i].Item1, title, StringComparison.Ordinal))
                {
                    sections[i].Item2.Add(feature);
                    return;
                }
            }
            sections.Add((title, new List<ItemFeature> { feature }));
        }

        private static ItemFeature BuildDisplayFeature(GameItem item)
        {
            try
            {
                if (!JacksonTradeBonus.Active) return null;
                if (!JacksonTradeBonus.TryJackson(out _)) return null;

                bool ours;
                try { ours = GeneralHelper.IsItemOwned(item); } catch { ours = false; }
                int pct = ours ? JacksonTradeBonus.BonusPercent : -JacksonTradeBonus.BonusPercent;

                string name = Txt.Get("dsp_former_assistant_discount_name");
                if (string.IsNullOrEmpty(name) || name == "dsp_former_assistant_discount_name")
                    name = Txt.Get("dsp_former_assistant_name");

                var feature = new ItemFeature();
                feature.valueStage = ItemFeature.ValueStage.Market;
                feature.SetPublicDisplay(name);
                feature.SetActualDisplay(name);
                // 只给界面一行文字；数值仍走 GetNegociatedValue 漏斗，这里不碰 item.itemFeatures。
                // 双设（同 §46.1）：GetPublicDisplay() 读 preExposeValueModifier，暴露路径读 valueModifier。
                feature.SetPreExposedValueMod(pct);
                feature.SetValueModifier(pct);
                return feature;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前助理：构建折扣显示行失败 " + e.Message);
                return null;
            }
        }
    }
}