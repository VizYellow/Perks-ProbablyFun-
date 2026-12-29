using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 经销商专精：**解锁王尔德人脉网络里的行业项 → 获得对应卖家的电话**
    /// （owner 2026-12-10 逐条定稿）。
    ///
    /// 口径：每解锁一项行业升级，电话簿里就出现「卖这种东西的卖家」的电话，
    ///   次日可叫，冷却 **6 天**（`JobSupplierCooldownDays`）。
    ///
    /// 定稿映射（全部经 owner 逐条确认，角色 id 均为原版 `StoreClientListDict.storeClientDict` 里的真实键）：
    ///   RETIRED_FARMER          退休农夫        → retired_farmer        退休农夫
    ///   RETIRED_RANCHER         养殖            → wanted7               胡安
    ///   RETIRED_GUNSMITH        退休枪匠        → retired_gunsmith      退休枪匠（卖枪械零件）
    ///   RETIRED_CHEMIST         退休化学家      → shadyFarmer           可疑的农场主
    ///   AQUACULTURE             水产养殖        → retired_aquafarmer    退休水产养殖户
    ///   AQUACULTURE_II          水产养殖 II     → 不给（owner 明确）
    ///   RUINED_MACHINE_UNLOCK   废弃机器拆解    → rm_scav（原版灯牌访客；2026-12-29 owner 改：带废弃机器，按等级） 废料拆解工
    ///   WINEMAKER               退休酿酒师      → retired_winemaker     退休酿酒师
    ///   WATER_TRADER            水资源交易      → retired_water_merchant 退休水商（2026-12-21 owner 改回）
    ///   HYPERTECH_SMUGGLER / PLANT_DNA          → 不给（owner：不是职业）
    ///
    /// 实现要点：
    ///   · 电话联系人注册进 `PlayerStore.PhoneClientDict`（`dialedBefore = true`，
    ///     否则 `ShownInPhoneBook()` 返回 false，电话簿里看不见 —— 踩过）；
    ///   · 电话对话注册进 `PhoneClientList.DialogFuncs`（public static 字典）；
    ///   · 解锁判定：`PlayerStore.networkUpgrade[id].state == 2`（原版 Unlock() 写 2）；
    ///   · 到访复用原版该角色自己的工厂（`StoreClientListDict.storeClientDict[角色 id]`），
    ///     所以货单/对话天然和原版一致，不用我们另造；
    ///   · 每个升级项一个 ModData 标记，只发一次。
    /// </summary>
    internal static class DistributorJobPhones
    {
        /// <summary>这些职业电话的冷却（owner 稿：6 天）。</summary>
        internal const int CooldownDays = 6;

        /// <summary>号码段：91001 起，避开原版与经销商开局四位已占的号。</summary>
        internal const long FirstNumber = 91001;

        /// <summary>一行映射：升级项 id / 电话显示名 key / 到访角色 id / 玩家可见称呼。</summary>
        private sealed class Row
        {
            public string UpgradeId;
            public string NameKey;      // 本体 ClientName 表里的键（原版就有）
            public string ClientId;     // StoreClientListDict 的键
            public string Label;        // 日志用中文
            public long Number;
        }

        private static readonly Row[] Rows =
        {
            NewRow("RETIRED_FARMER",        "name_retired_farmer",     "retired_farmer",     "退休农夫"),
            NewRow("RETIRED_RANCHER",       "name_juan",               "wanted7",            "胡安（养殖）"),
            NewRow("RETIRED_GUNSMITH",      "name_retired_gunsmith",   "retired_gunsmith",   "退休枪匠"),
            NewRow("RETIRED_CHEMIST",       "name_shady_farmer",       "shadyFarmer",        "可疑的农场主"),
            NewRow("AQUACULTURE",           "name_retired_aquafarmer", "retired_aquafarmer", "退休水产养殖户"),
            // 2026-12-29 owner：电话叫来的「废料拆解工」应像原版「废料回收灯牌」（sign_ruined_machine）招来的
            //   rm_scav 一样携带废弃机器，并随废料回收等级提高（RUINED_MACHINE1/2/3）按原版 RM_SCAV_MACHINES 给货。
            //   旧映射 machine_scrapper → StoreClientList.CreateScrapper 带的是 broken_alarm/broken_furnace/
            //   broken_moisture_farm（熔炉等），对废料拆解没用，owner 报 bug。改成 rm_scav →
            //   StoreClientList.CreateRuinedMachineScav（原版按 NetworkUpgrade.GetRuinedMachineTier() 给
            //   ruined_machine_small/medium/large：I=2小；II=1小1中；III=1小1中1大）。
            NewRow("RUINED_MACHINE_UNLOCK", "name_scrapper",           "rm_scav",            "废料拆解工"),
            NewRow("WINEMAKER",             "name_retired_winemaker",  "retired_winemaker",  "退休酿酒师"),
            // 2026-12-21 owner 改回「退休水商」：原版 `StoreClientListSpec.CreateRetiredWaterMerchant`
            //   的 identifier 是 retired_water_merchant，显示名键 name_retired_water_merchant，
            //   `StoreClientListDict` 有该键；其货单是净水器/滤芯等水处理设备。
            //   （2026-12-14 曾一度改成 waterSeller，现按 owner 最新口径改回。）
            NewRow("WATER_TRADER",          "name_retired_water_merchant", "retired_water_merchant", "退休水商"),
        };

        private static int _nextNumber = 0;

        /// <summary>2026-12-21 Repulse：废料客(junker)职业 — 原版 `NetworkUpgrade.IsRuinedMachineUnlocked()` 也把 tier≥1 视为解锁（入口 UNLOCK 是 hidden 的）。</summary>
        private static readonly string[] RuinedMachineTierIds = { "RUINED_MACHINE1", "RUINED_MACHINE2", "RUINED_MACHINE3" };

        private static Row NewRow(string up, string nameKey, string clientId, string label)
        {
            var r = new Row();
            r.UpgradeId = up;
            r.NameKey = nameKey;
            r.ClientId = clientId;
            r.Label = label;
            r.Number = FirstNumber + (_nextNumber++);
            return r;
        }

        internal static bool Active
        {
            get { try { return StartingOptions.IsDistributorScenario(); } catch { return false; } }
        }

        // ---------------------------------------------------------------- 注册

        internal static void EnsureRegistered(string reason)
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store?.PhoneClientDict == null) return;

                // ⚠ 2026-12-11 玩家「粉肠龙哒」报「经销商开局会解锁一大堆的电话，除了写上去的四个
                //   还有特殊 NPC 和普通 NPC 的电话」——根因就在这里：
                //   原来无条件把 8 部职业电话全注册进电话簿且 dialedBefore = true，
                //   于是不管有没有解锁对应行业，电话全都看得见。
                //   规格要的是「**解锁**后才出现」，所以改成：
                //     ① 对话函数始终注册（解锁当天就能拨，不用等下次开门）；
                //     ② 电话**只在对应行业项已解锁时**才写进 PhoneClientDict。
                EnsureDialogFuncs();
                GrantUnlocked(reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 职业电话：注册失败 " + e.Message);
            }
        }

        private static void EnsureDialogFuncs()
        {
            try
            {
                var funcs = PhoneClientList.DialogFuncs;
                if (funcs == null) return;
                foreach (var row in Rows)
                {
                    string id = "dsp_job_" + row.ClientId;
                    if (funcs.ContainsKey(id)) continue;
                    var captured = row;
                    funcs[id] = delegate (StorePhoneClient client)
                    {
                        return BuildDialog(captured, client);
                    };
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 职业电话：注册对话失败 " + e.Message);
            }
        }

        /// <summary>
        /// 王尔德人脉网络里买下升级项的那一刻（`NetworkUpgrade.Unlock()` 末尾会
        /// `ModHook.FireOnNetworkUpgradeUnlocked(id)`，NetworkUpgrade.cs:963）。
        /// 以前职业电话只在开局 / 读档 / 每天开门补（EnsureUnlocks），玩家白天解锁酿酒、
        /// 枪匠后要等到下一次开门才在电话簿里看到，跟「没解锁」一样。这里立刻补一次。
        /// 幂等：EnsureRegistered 自己判经销商 / 判空，只给 state==2 的 Rows 写电话，
        /// 不会把其他未解锁职业的电话提前发出来；事件早于字典就绪时直接返回，由开门/读档兜底。
        /// </summary>
        internal static void OnNetworkUpgradeUnlocked(string upgradeId)
        {
            try
            {
                if (!Active || string.IsNullOrEmpty(upgradeId)) return;
                EnsureRegistered("OnNetworkUpgradeUnlocked:" + upgradeId);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 职业电话：解锁回执失败 " + e.Message);
            }
        }

        /// <summary>解锁校验：某一项行业升级已解锁且还没发过它的电话 → 标记（电话本来就一直在簿里）。</summary>
        private static void GrantUnlocked(string reason)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store?.networkUpgrade == null) return;

                foreach (var row in Rows)
                {
                    bool rowUnlocked = store.networkUpgrade.TryGetValue(row.UpgradeId, out var up) && up != null && up.state == 2;
                    if (!rowUnlocked && row.UpgradeId == "RUINED_MACHINE_UNLOCK")
                    {
                        // 废料客：玩家在「Junker」卡上点得到的是 RUINED_MACHINE1（UNLOCK 是 hidden、点不到）；
                        // 原版 IsRuinedMachineUnlocked() = UNLOCK∨tier≥1，照它同口径才算「解锁了职业」。
                        foreach (var alt in RuinedMachineTierIds)
                        {
                            if (store.networkUpgrade.TryGetValue(alt, out var altUp) && altUp != null && altUp.state == 2) { rowUnlocked = true; break; }
                        }
                    }
                    if (!rowUnlocked) continue;          // 原版 Unlock() 把 state 写成 2

                    // 解锁了 → 此刻才把这部电话写进电话簿（玩家要的是「解锁后出现」）
                    // ⚠ 2026-12-14：`ContainsKey` 短路会让**老存档永远停在旧配置** ——
                    //   水资源交易那部电话在 0.9.895 及以前注册的是「卖水者 / storyWaterVendor」，
                    //   老档里这条记录已经存在，只判断"在不在"就再也不会被纠正，
                    //   玩家改版后看到的还是旧名字、叫来的还是旧那位。
                    //   所以改成「存在但内容对不上就覆盖」（赋值型，幂等）。
                    var want = new StorePhoneClient
                    {
                        displayName = row.NameKey,
                        locID = row.NameKey,
                        cooldownDuration = CooldownDays,
                        dialogFuncId = "dsp_job_" + row.ClientId,
                        phoneClientType = StorePhoneClient.PhoneClientType.Supplier,
                        phoneState = StorePhoneClient.PhoneState.Regular,
                        dialedBefore = true,   // 不置 true 电话簿里看不见
                        // owner 2026-12-13：电话叫来的这些角色也要吃「电话相关特质」的效果。
                        //   随叫随到（`SummonAnytime.IsPhoneAlias`）与电话省钱/高昂话费
                        //   （`PhoneFrugal.IsPhoneClientAtStore`）都只认 `StorePhoneClient.alias` 里的客户 id，
                        //   这里把「这通电话叫上门的那位」写进去（原版角色自己的 id，如 retired_farmer）。
                        alias = new List<string> { row.ClientId },
                    };

                    StorePhoneClient existing = null;
                    try { store.PhoneClientDict.TryGetValue(row.Number, out existing); } catch { }
                    bool stale = existing == null
                                 || existing.locID != row.NameKey
                                 || existing.dialogFuncId != want.dialogFuncId
                                 || !AliasMatches(existing, row.ClientId);
                    if (stale)
                    {
                        store.PhoneClientDict[row.Number] = want;
                    }

                    string flag = "dsp_job_phone_" + row.UpgradeId;
                    if (!ModData.GetBool(flag, false))
                    {
                        ModData.SetBool(flag, true);
                        DiagSwitch.Log(Plugin.LogTag + " 职业电话：" + row.Label + "（" + row.UpgradeId
                                   + "）已解锁 → 电话进入电话簿（" + reason + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 职业电话：解锁校验失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 对话

        /// <summary>
        /// 这条电话记录的 `alias` 里是否已经含有期望的客户 id。
        /// `alias` 是原版 `StorePhoneClient` 上的可空列表，用来让「电话相关特质」认出叫来的是谁
        /// （见 `SummonAnytime.IsPhoneAlias` / `PhoneFrugal.IsPhoneClientAtStore`）。
        /// 为空 / 不含目标 id 都算「陈旧」，需要重写。
        /// </summary>
        private static bool AliasMatches(StorePhoneClient client, string clientId)
        {
            try
            {
                if (client == null || client.alias == null) return false;
                for (int i = 0; i < client.alias.Count; i++)
                {
                    if (string.Equals(client.alias[i], clientId, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 电话对话：「叫我过去」→ 进冷却 + 次日排原版那个角色上门。
        /// ⚠ 对话链必须显式 SetNextDialogue 串起来（`NextDialogue()` 是惰性创建、返回同一节点，
        ///   连写多次会互相覆盖 —— 反编译 Dialogue.cs 证实过）。
        /// ⚠ 进冷却放在 **AddChoice 的点击回调**里（不是 EndAction），玩家中途挂断也能进冷却。
        /// </summary>
        private static Dialogue BuildDialog(Row row, StorePhoneClient client)
        {
            var d = new Dialogue();
            string who = client != null ? client.GetLocalizedDisplayName() : "???";

            // 2026-12-29 玩家 Repulse：「卡特尔接头人和废料拆解工的CD失效了，冷却中也可以叫」。
            //   职业电话的 BuildDialog 从来没有检查 phoneState（原版 PhoneUIManager 也不拦 Cooldown），
            //   所以冷却中依然显示下单选项。这里按原版「对话工厂自己表达冷却」的惯例补上：
            //   Cooldown → 只给一句"还在忙，过 {0} 天再打"；NotResponding → 无应答。
            var pstate = client != null ? client.phoneState : StorePhoneClient.PhoneState.Regular;
            if (pstate == StorePhoneClient.PhoneState.Cooldown)
            {
                int left = 0;
                try { left = Math.Max(0, client.currentCooldown); } catch { }
                var cd = new Dialogue().SetText(who, Txt.Fmt(Txt.Get("dsp_supplier_cooldown"), left));
                cd.SetEndAction(delegate { try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { } });
                return cd;
            }
            if (pstate == StorePhoneClient.PhoneState.NotResponding)
                return new Dialogue().SetText(who, Txt.Get("dsp_supplier_no_answer"));

            var yes = new Dialogue().SetText("PLAYER", Txt.Get("dsp_job_phone_order"));
            var ready = new Dialogue().SetText(who, Txt.Get("dsp_job_phone_ready"));
            ready.SetEndAction(delegate
            {
                try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
            });

            d.SetText(who, Txt.Get("dsp_job_phone_greet"));
            d.AddChoice(DirectoryMaster.Item("$"), "", "", yes, delegate
            {
                DoOrder(row, client, ready);
            });

            // 「不必了」分支
            var no = new Dialogue().SetText("PLAYER", Txt.Get("dsp_job_phone_decline"));
            var bye = new Dialogue().SetText(who, Txt.Get("dsp_job_phone_bye"));
            bye.SetEndAction(delegate
            {
                try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
            });
            no.SetNextDialogue(bye);
            d.AddChoice(DirectoryMaster.Item("$"), "", "", no, null);

            return d;
        }

        private static void DoOrder(Row row, StorePhoneClient client, Dialogue ready)
        {
            try
            {
                client.UseService();                                   // 立刻进冷却
                // ⚠ 2026-12-19 Repulse 反馈：职业电话供货商同属经销商专精，也要吃原版
                //   「供货商人脉」的提前一天 —— 走原版统一入口（内部处理 -1 天）。
                StartingPerkContent.QueueSupplierDelivery(row.ClientId, 1); // 次日达（原版那个角色上门）
                DiagSwitch.Log(Plugin.LogTag + " 职业电话：叫来 " + row.Label
                           + "（冷却 " + client.currentCooldown + " 天）");
                try { PhoneUIManager.Instance.OnPhoneDialogEnd(); } catch { }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 职业电话：下单失败 " + e.Message);
            }
        }
    }
}
