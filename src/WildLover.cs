using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 王尔德的情人（0 点，绿）：开局解锁王尔德的电话。每天一次，当你致电王尔德时，会获得 10 点王尔德的恩惠。
    ///
    /// owner 的几条额外口径：
    ///   · 选了这个特质，电话簿里那条要备注成「王尔德」，而不是「王尔德的助手」
    ///   · 打电话会有随机对话 + 选项，每天只有**第一次**致电才有特殊对话（当天再打走原版）
    ///   · 对话要短句、不要 AI 味；可以带游戏里的地名、物品名（下层区、红魔鬼、零嚼、熔炉…）
    ///
    /// 实现：Postfix 换掉 PhoneDialogList.PhoneWild() 的返回值；恩惠在接通那一刻发。
    /// </summary>
    internal static class WildLover
    {
        internal const int DailyFavor = 10;

        private const string KeyDay = "dsp_wild_lover_day";
        private const string KeyContact = "dsp_wild_lover_contact";   // 对话里的说话人：王尔德 / Wilde
        private const string KeyRemark = "dsp_wild_lover_remark";     // 电话簿备注：亲爱的 / Darling

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkWildLover);

        private static int Today
        {
            get
            {
                try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0; }
                catch { return 0; }
            }
        }

        /// <summary>开局：解锁王尔德电话（和原版「解锁」同一写法）+ 改备注。</summary>
        internal static void UnlockAtStart()
        {
            if (!Active) return;
            try
            {
                var wild = StorePhoneClient.GetWildPhoneClient();
                if (wild != null)
                {
                    wild.phoneState = StorePhoneClient.PhoneState.Regular;
                    wild.dialedBefore = true;
                }
                RenameContact();
                Debug.Log(Plugin.LogTag + " 王尔德的情人：王尔德电话已解锁，备注改为王尔德");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 王尔德的情人：解锁失败 " + e.Message);
            }
        }

        /// <summary>读档后电话簿可能被重建，补一次备注。</summary>
        internal static void OnGameLoaded()
        {
            if (!Active) return;
            RenameContact();
        }

        private static void RenameContact()
        {
            try
            {
                var wild = StorePhoneClient.GetWildPhoneClient();
                if (wild == null) return;
                // 电话簿的名字是 ContactElement 里 LocHelper.GetLocalizedClientName(locID) 查原版
                // ClientName 表得到的 —— mod 的 key 不在那张表里，直接塞 dsp_* 会显示
                // Translation Error。所以 locID 换成原版就有的 name_joe_wild（= 王尔德 / Joe Wild）
                // 当兜底；真正显示的名字由 ContactNamePatch 盖成 mod 文案「亲爱的」。
                wild.locID = "name_joe_wild";
                wild.displayName = Remark();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 王尔德的情人：改备注失败 " + e.Message);
            }
        }

        /// <summary>电话簿上显示的名字（备注）：亲爱的 / Darling。</summary>
        private static string Remark()
        {
            string s = Txt.Get(KeyRemark);
            return string.IsNullOrEmpty(s) || s == KeyRemark ? Txt.Get(KeyContact) : s;
        }

        // ---------------------------------------------------------------- 电话对话

        /// <summary>
        /// 兜底：老存档里 locID 已经被写坏成 dsp_wild_lover_contact，
        /// 这里直接把电话簿显示名盖成 mod 文案，避免任何情况下冒 Translation Error。
        /// </summary>
        [HarmonyPatch(typeof(StorePhoneClient), nameof(StorePhoneClient.GetLocalizedDisplayName))]
        internal static class ContactNamePatch
        {
            private static void Postfix(StorePhoneClient __instance, ref string __result)
            {
                if (!Active || __instance == null) return;
                try
                {
                    if (!string.Equals(__instance.dialogFuncId, "Wild", StringComparison.Ordinal)) return;
                    string name = Remark();
                    if (!string.IsNullOrEmpty(name)) __result = name;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PhoneDialogList), nameof(PhoneDialogList.PhoneWild))]
        internal static class PhoneWildPatch
        {
            private static void Postfix(ref Dialogue __result)
            {
                try
                {
                    int day = Today;
                    int sent = -1;
                    try { sent = ModData.GetInt(KeyDay, -1); } catch { }

                    // 诊断（玩家 2026-11-12：「现在不知道为什么不给恩惠了」）：
                    // 「王尔德的线人」是**每天第一次**致电给 10 恩惠；当天第二次起走原版对话、没有恩惠。
                    // 这一行日志能直接分辨：特质没激活 / 今天已经发过 / 正常该发。
                    if (!Active)
                    {
                        Debug.Log(Plugin.LogTag + " 王尔德的情人：本存档没有「王尔德的线人」特质，走原版对话（无每日恩惠）"
                                  + "（若是「王尔德的人情」，那是开局一次性 300，没有每日恩惠）");
                        return;
                    }

                    if (sent == day)
                    {
                        Debug.Log(Plugin.LogTag + " 王尔德的情人：第 " + day + " 天的每日恩惠已经发过（记录=" + sent
                                  + "），这次走原版对话、不再给恩惠");
                        return;
                    }

                    ModData.SetInt(KeyDay, day);

                    var store = PlayerStore.Instance;
                    if (store != null)
                    {
                        store.wildFavor += DailyFavor;
                        Debug.Log(Plugin.LogTag + " 王尔德的情人：第 " + day + " 天首次致电，恩惠 +" + DailyFavor
                                  + "（当前 " + store.wildFavor + "）");
                    }

                    __result = BuildDialogue();
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的情人：电话对话失败 " + e.Message);
                }
            }
        }

        private static string Tr(string key) => Txt.Get(key);

        private static string PickGreeting()
        {
            int i = UnityEngine.Random.Range(1, GreetingCount + 1);
            return Tr("dsp_wild_lover_greet_" + i);
        }

        private const int GreetingCount = 12;
        // 2026-11-29 冗余清查：OptionCount 常量已删（:192 直接写死 List{1..6}）
        private const int ReplyPerOption = 3;

        private static Dialogue BuildDialogue()
        {
            string name = Tr(KeyContact);
            var root = new Dialogue();
            string special;
            string pickedId;
            special = WildLoverTalks.PickLine(out pickedId);
            // 诊断用：报「台词不对/重复/顺序怪」时，从日志能看出这一通电话选了哪条（池子 id），
            // 空 = 没有可触发的特殊台词，这次走的是问候语
            if (!string.IsNullOrEmpty(special))
            {
                Debug.Log(Plugin.LogTag + " 王尔德：本次台词 " + pickedId);
            }
            else
            {
                Debug.Log(Plugin.LogTag + " 王尔德：今天没有可触发的特殊台词，走问候语");
            }
            root.SetText(name, string.IsNullOrEmpty(special) ? PickGreeting() : special);

            // 从 6 组话题里随机抽 3 个
            var options = new List<int> { 1, 2, 3, 4, 5, 6 };
            for (int i = 0; i < 3; i++)
            {
                int idx = UnityEngine.Random.Range(0, options.Count);
                int opt = options[idx];
                options.RemoveAt(idx);

                int reply = UnityEngine.Random.Range(1, ReplyPerOption + 1);
                var replyDialogue = new Dialogue();
                replyDialogue.SetText(name, Tr("dsp_wild_lover_reply_" + opt + "_" + reply))
                    .SetEndAction(delegate
                    {
                        try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
                    });

                root.AddChoice(DirectoryMaster.Item("$"), Tr("dsp_wild_lover_opt_" + opt), "", replyDialogue, null);
            }

            // 必须保留原版那条「浏览王尔德服务」的入口 —— 恩惠（wildFavor）**只在王尔德网络界面里显示**
            // （WildNetworkUI.cs:541-542），而原版唯一的日常入口就是 PhoneDialogList.PhoneWild 的这个选项。
            // 我们原来把整天第一次通话整段换掉了、又没带这个选项，于是玩家当天想花/想看恩惠时
            // 第一次打电话进不去界面，很容易误判成「王尔德不给恩惠了」。
            // 原版结构：choice → PLAYER 说 browse_wild_service → 助手说 wild3 → 打开 WildNetworkUI。
            try
            {
                var browseLabel = LocHelper.GetLocalizedDialoguePhone("browse_wild_service");
                if (!string.IsNullOrEmpty(browseLabel))
                {
                    var openUi = new Dialogue();
                    openUi.SetText(name, LocHelper.GetLocalizedDialoguePhone("wild3"))
                        .SetStartAction(delegate
                        {
                            try
                            {
                                WildNetworkUI.Open();
                                PhoneUIManager.Instance.CloseUI();
                                PhoneUIManager.Instance.OnPhoneDialogEnd(playEndSound: false);
                            }
                            catch { }
                        });
                    var browse = new Dialogue();
                    browse.SetText("PLAYER", browseLabel).SetNextDialogue(openUi);
                    root.AddChoice(DirectoryMaster.Item("$"), browseLabel, "", browse, null);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 王尔德的情人：挂「浏览服务」选项失败 " + e.Message);
            }
            return root;
        }
    }
}
