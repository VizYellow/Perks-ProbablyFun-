using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 多充多送（-2 点，绿）：在王尔德的人脉网络中花费信用点，会获得**一半**的王尔德恩惠。
    /// （owner 2026-12-08 削弱：原为 1:1 全额返还，点数 -3 → -2）
    ///
    /// 两条返恩惠的路（2026-12-22 加第二条，修「第三方升级不生效」）：
    ///   1. 原版购买入口仍挂 `RunStats.OnWildUpgradeBought(int cashSpent)`（RunStats.cs:376）。
    ///      `WildNetworkUI.OnUseClicked`（573-586）与旧版 `WildUIManager.OnUnlockClicked`（142-159）
    ///      自己扣款后调用它（cashSpent = 实际从 playerCash 扣掉的金额，全用恩惠付时为 0），
    ///      紧接着调用 `value.Unlock()`。
    ///   2. 第三方升级如果**绕过原版购买入口**（自己的对话/UI 扣款后直调 `NetworkUpgrade.Unlock()`，
    ///      例如 Cargo Annex 的解锁方式），`OnWildUpgradeBought` 根本不会响。
    ///      `NetworkUpgrade.Unlock()`（948-964）本身不扣钱：只置 state=2、调用 mod 的 UnlockActions、
    ///      发 `ModHook.FireOnNetworkUpgradeUnlocked`。所以改在它身上再挂一层：
    ///      在 Unlock 前后比较 `PlayerStore.playerCash`，把「这次解锁前最近发生、还没被认领的现金下降」
    ///      当作实付 cashSpent（`playerCash` 是字段、没有 setter 可挂，只能每帧快照 + 小环形缓冲）。
    ///
    /// 口径不变：返还 = `cashSpent / 2`（整数除，向下取整）；恩惠抵扣的部分不返；免费/纯恩惠 unlock 不返。
    ///
    /// 防重复/防误返：
    ///   · 原版链路：`OnWildUpgradeBought` 里记下「本帧已按这个实付返过」；紧随其后的 Unlock 看到带
    ///     正数 pending 就只做重新基准、不再按余额差返第二遍。
    ///   · 同一次 unlock 只认一次：Postfix 结束即把余额基准更新到当前值、清空环形缓冲。
    ///   · 余额差必须 > 0 且 ≤ 该升级当时的 GetCost()（原版定价，含难度/折扣/专精/特质倍率），
    ///     所以租金、进货、别的消费不会被当成升级花费；纯恩惠支付（恩惠少了、现金没少）也不会返。
    ///   · 不按 id/source 硬编码任何 mod；对所有走 `NetworkUpgrade.Unlock()` 的升级一视同仁。
    ///
    /// 已知覆盖不到的：不经过 `NetworkUpgrade.Unlock()` 的实现（例如自己直接写 state=2、或另起一套
    /// 与 NetworkUpgrade 无关的升级系统）；以及模块先扣款、隔很久（超过 DropWindowFrames 帧）才调
    /// Unlock 的实现——这条会保守地不返，宁可不返也不误返。
    /// </summary>
    internal static class BulkRecharge
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBulkRecharge);

        /// <summary>返还比例：花费的信用点只给一半恩惠（owner 2026-12-08 削弱）。</summary>
        internal const int FavorPercent = 50;

        /// <summary>扣款与 Unlock 之间允许隔几帧（正常同一回调内是 0 帧；留一点给协程里 yield 的实现）。</summary>
        private const int DropWindowFrames = 3;

        private const int DropRingSize = 8;

        private struct CashDrop
        {
            public int Frame;
            public int Amount;
            public bool Claimed;
        }

        private static readonly CashDrop[] _drops = new CashDrop[DropRingSize];
        private static int _dropNext;

        /// <summary>每帧快照的基准（上一帧结束/本帧 Update 时的 playerCash）。</summary>
        private static int _lastCash;
        private static int _lastCashFrame = -1000;
        private static bool _baselineValid;
        private static PlayerStore _lastStore;

        /// <summary>`OnWildUpgradeBought` 刚报过一笔实付、等紧随其后的 Unlock 来认领。</summary>
        private static int _pendingCash = -1;
        private static int _pendingFrame = -1000;

        /// <summary>Unlock Prefix 算出的「这次实付」候选；Postfix 据它返。</summary>
        private static int _candidateCash;

        private static BulkRechargeTicker _ticker;
        private static bool _tickerWarned;

        /// <summary>由 DeferredPatches 在读档 / 开门时调用（幂等：装每帧快照宿主）。</summary>
        internal static bool EnsureInstalled(string reason)
        {
            EnsureTicker();
            return true;
        }

        private static void EnsureTicker()
        {
            if (_ticker != null) return;
            try
            {
                var go = new GameObject("DSP_BulkRechargeTicker");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.hideFlags = HideFlags.HideAndDontSave;
                _ticker = go.AddComponent<BulkRechargeTicker>();
            }
            catch (Exception e)
            {
                if (!_tickerWarned)
                {
                    _tickerWarned = true;
                    Debug.LogWarning(Plugin.LogTag + " 多充多送：每帧快照宿主挂载失败 " + e.Message);
                }
            }
        }

        /// <summary>每帧由 BulkRechargeTicker.Update 调用：维护 playerCash 基准，把现金下降记进环形缓冲。</summary>
        internal static void Tick()
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store == null)
                {
                    _baselineValid = false;
                    _lastStore = null;
                    return;
                }
                if (!object.ReferenceEquals(_lastStore, store) || !_baselineValid)
                {
                    Rebaseline();
                    return;
                }

                int drop = _lastCash - store.playerCash;
                if (drop > 0) RecordDrop(drop);

                _lastCash = store.playerCash;
                _lastCashFrame = Time.frameCount;
            }
            catch
            {
                // 每帧都要跑：绝不把异常抛进游戏循环。下一帧会自己重新基准。
                _baselineValid = false;
            }
        }

        private static void RecordDrop(int amount)
        {
            _drops[_dropNext] = new CashDrop
            {
                Frame = Time.frameCount,
                Amount = amount,
                Claimed = false
            };
            _dropNext = (_dropNext + 1) % _drops.Length;
        }

        /// <summary>把基准重置为当前余额；同时清掉未认领的环形缓冲（换了存档/刚处理完一次 unlock）。</summary>
        private static void Rebaseline()
        {
            var store = PlayerStore.Instance;
            _lastStore = store;
            _baselineValid = store != null;
            _lastCash = store != null ? store.playerCash : 0;
            _lastCashFrame = Time.frameCount;

            for (int i = 0; i < _drops.Length; i++) _drops[i] = default(CashDrop);
            _dropNext = 0;
        }

        private static int ExpectedCost(NetworkUpgrade up)
        {
            if (up == null) return 0;
            try
            {
                int c = up.GetCost();
                if (c > 0) return c;
            }
            catch
            {
                // 某些读档/场景切换中的半成品状态没有 Difficulty.Rules，退回标价
            }
            return up.cost > 0 ? up.cost : 0;
        }

        /// <summary>`OnWildUpgradeBought` 的 Postfix 入口：记账 pending + 按原版给的实付返。</summary>
        internal static void OnWildUpgradeBought(int cashSpent)
        {
            if (!Active) return;
            _pendingCash = cashSpent;
            _pendingFrame = Time.frameCount;
            GrantRefund(cashSpent, "OnWildUpgradeBought");
            EnsureTicker();
            // 原版这条链路已经按 cashSpent 返过：立刻把扣款后的余额记成新基准并清空缓冲，
            // 防止「先 OnWildUpgradeBought、隔一两帧才 Unlock」的 mod 实现又被余额差认一遍（双返）。
            Rebaseline();
        }

        /// <summary>
        /// `NetworkUpgrade.Unlock` 的 Prefix：算这次 unlock 的实付候选。
        /// 必须在 Unlock 方法体之前：此时 mod 自己的扣款已完成，而 UnlockActions 里的解锁奖励还没发，
        /// 余额差反映的纯粹是「买这一下花了多少现金」。只看现金（playerCash），不看恩惠。
        /// </summary>
        internal static void BeforeUnlock(NetworkUpgrade up)
        {
            _candidateCash = 0;
            if (up == null || !Active) return;

            var store = PlayerStore.Instance;
            if (store == null) return;
            EnsureTicker();

            // 紧挨着的 OnWildUpgradeBought 已经按原版传进来的实付返过（正数）→ 不重复返。
            // 传 0（全用恩惠/免费）则继续走余额差：正常差为 0 不返；若某个 mod 报 0 却真扣了现金，这里仍能补上。
            bool hasPending = _pendingFrame == Time.frameCount;
            int reported = hasPending ? _pendingCash : 0;
            if (hasPending) _pendingCash = -1;
            if (hasPending && reported > 0) return;

            // 已经解锁的条目再次 Unlock（非可重复、或重复解锁）不算一次新的购买。
            if (up.state == 2) return;

            int expected = ExpectedCost(up);
            if (expected <= 0) return;

            int now = Time.frameCount;
            if (_baselineValid && object.ReferenceEquals(_lastStore, store) && now - _lastCashFrame <= 1)
            {
                int sameFrameDrop = _lastCash - store.playerCash;
                if (sameFrameDrop > 0)
                {
                    // 同帧差额已经包含这笔扣款；大了说明还混着别的消费，保守不返。
                    if (sameFrameDrop <= expected) _candidateCash = sameFrameDrop;
                    return;
                }
            }

            // Tick 在本帧更早的时候已经跑过（基准已更新）或扣款在上一两帧：从环形缓冲里找未认领的下降。
            for (int i = 0; i < _drops.Length; i++)
            {
                var d = _drops[i];
                if (d.Claimed || d.Amount <= 0) continue;
                if (now - d.Frame > DropWindowFrames) continue;
                if (d.Amount > expected) continue;
                if (d.Amount > _candidateCash) _candidateCash = d.Amount;
            }
        }

        /// <summary>`NetworkUpgrade.Unlock` 的 Postfix：按 Prefix 算出的实付返一次，然后把基准归位。</summary>
        internal static void AfterUnlock(NetworkUpgrade up)
        {
            try
            {
                if (up != null && _candidateCash > 0)
                {
                    GrantRefund(_candidateCash, "NetworkUpgrade.Unlock");
                }
            }
            finally
            {
                _candidateCash = 0;
                _pendingCash = -1;
                // 关键：更新基准并清环形缓冲。这样同一次 unlock（或重复回调）不会把同一笔扣款认两遍。
                Rebaseline();
            }
        }

        /// <summary>按**实际花掉的信用点**一半返还王尔德恩惠（两条链路共用，唯一出口）。</summary>
        internal static void GrantRefund(int cashSpent, string via)
        {
            try
            {
                if (!Active) return;
                if (cashSpent <= 0) return;              // 全用恩惠付 / 免费解锁

                int favor = cashSpent * FavorPercent / 100;   // 2026-12-08：1:1 → 一半
                if (favor <= 0) return;                        // 只花 1 点时一半=0，不返

                var store = PlayerStore.Instance;
                if (store == null) return;

                store.wildFavor += favor;
                // 事件级（只有真买了网络升级才一行），故意不走 DiagSwitch —— 这句是玩家两次反馈
                // 「多充多送没效果」时唯一能定死「补丁到底有没有跑」的证据。
                Debug.Log(Plugin.LogTag + " 多充多送：王尔德网络消费 " + cashSpent
                          + " 信用点 → 恩惠 +" + favor + "（一半，现 " + store.wildFavor + "，来源 " + via + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 多充多送：返恩惠失败 " + e.Message);
            }
        }
    }

    /// <summary>
    /// 多充多送：`RunStats.OnWildUpgradeBought(int cashSpent)` 上的属性补丁（原版购买入口）。
    /// 原版顺序（WildNetworkUI.cs:573-586）：扣款/扣恩惠 → OnWildUpgradeBought → Unlock → RefreshAll，
    /// 所以 Postfix 在这里拿到的是「钱已经花掉」的准确时点。
    /// </summary>
    [HarmonyPatch(typeof(RunStats), nameof(RunStats.OnWildUpgradeBought))]
    internal static class BulkRechargeOnWildUpgradeBoughtPatch
    {
        private static void Postfix(int cashSpent)
        {
            BulkRecharge.OnWildUpgradeBought(cashSpent);
        }
    }

    /// <summary>
    /// 多充多送：`NetworkUpgrade.Unlock()` 上的属性补丁（第三方升级兜底，2026-12-22）。
    /// 只负责「绕开 OnWildUpgradeBought、自己扣款后直调 Unlock」的那些 mod 升级；
    /// 原版链路已经在 OnWildUpgradeBought 返过，这里由 pending 标记跳过，不会重复返。
    /// </summary>
    [HarmonyPatch(typeof(NetworkUpgrade), nameof(NetworkUpgrade.Unlock))]
    internal static class BulkRechargeUnlockPatch
    {
        private static void Prefix(NetworkUpgrade __instance)
        {
            BulkRecharge.BeforeUnlock(__instance);
        }

        private static void Postfix(NetworkUpgrade __instance)
        {
            BulkRecharge.AfterUnlock(__instance);
        }
    }

    /// <summary>每帧只读一次 playerCash 的小宿主（挂自己的 DontDestroyOnLoad 物体，不碰别人的 MonoBehaviour）。</summary>
    internal sealed class BulkRechargeTicker : MonoBehaviour
    {
        private void Update()
        {
            BulkRecharge.Tick();
        }
    }
}
