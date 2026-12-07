using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 王尔德的线人（0 点，绿）。
    ///
    /// owner 2026-12-07 定稿（**重做**）：
    ///   「每个事件发生时，获得10点王尔德的恩惠。」
    ///
    /// ⚠ 原效果已全部删除 —— 以前这里做的是「开局解锁王尔德电话 + 改电话簿备注 +
    ///   一大套自定义随机暗语对话（12 条问候 + 6 组话题 × 3 条回复）」，owner 2026-12-07
    ///   要求删掉，理由有二：
    ///     ① 那套对话把原版 `PhoneDialogList.PhoneWild()` 整段换掉，第一屏就塞了 4 个选项，
    ///        而对话气泡是固定数量的 ⇒ 排在最后的「浏览王尔德服务」渲染不出来，
    ///        玩家「只能闲聊、进不去服务页」（工坊 NEW II 报）。
    ///     ② 恩惠来源已改成事件驱动，那套对话已经没有存在意义。
    ///
    /// 所以现在：**电话完全走原版**（不再 patch PhoneWild、不改备注、不动 locID），
    /// 本特质只剩一件事 —— 店里每发生一个事件，给 10 点王尔德恩惠。
    ///
    /// 附带的 CSV 清理：`dsp_wild_lover_greet_1..12`、`_opt_1..6`、`_reply_1_1..6_3`、
    /// `_contact`、`_remark` 这些对话/备注键已不再被引用（属于孤儿键，留在 CSV 无害，
    /// 由文件处理侧统一清理）。
    /// </summary>
    internal static class WildLover
    {
        /// <summary>每个事件发生时给的恩惠（owner 2026-12-07 定稿）。</summary>
        internal const int EventFavor = 10;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkWildLover);

        /// <summary>
        /// 每个事件 **开始生效** 时给 10 点王尔德恩惠。
        ///
        /// 挂 `StoreEventManager.ActivateEvent` 的 Postfix：这是所有事件（原版定期事件、
        /// 事件扩展塞进来的、我们自己的狂潮之类）共同的入口，一次激活一个事件发一次。
        ///
        /// ⚠ 去重：`ActivateEvent` 对**已激活事件**会走 `ExtendActiveEvent` 后直接 return
        ///   （StoreEventManager.cs:176-219），那种重复投递不该再给一份恩惠。用 `_rewarded`
        ///   按事件实例记一次（同一次激活只发一次），事件移除时不需要清（实例不复用）。
        /// </summary>
        [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.ActivateEvent))]
        internal static class EventFavorPatch
        {
            private static readonly HashSet<StoreEvent> _rewarded = new HashSet<StoreEvent>();

            internal static void ResetSession() { _rewarded.Clear(); }

            private static void Postfix(StoreEvent storeEvent)
            {
                if (!Active || storeEvent == null) return;
                try
                {
                    if (!_rewarded.Add(storeEvent)) return;   // 同一事件实例只发一次

                    var store = PlayerStore.Instance;
                    if (store == null) return;
                    store.wildFavor += EventFavor;
                    DiagSwitch.Log(Plugin.LogTag + " 王尔德的线人：事件「" + Name(storeEvent)
                              + "」发生，恩惠 +" + EventFavor + "（当前 " + store.wildFavor + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 王尔德的线人：事件恩惠发放失败 " + e.Message);
                }
            }

            private static string Name(StoreEvent ev)
            {
                try
                {
                    if (!string.IsNullOrEmpty(ev.displayName)) return ev.displayName;
                    if (!string.IsNullOrEmpty(ev.newsName)) return ev.newsName;
                    return ev.identifier ?? "?";
                }
                catch { return "?"; }
            }
        }
    }
}
