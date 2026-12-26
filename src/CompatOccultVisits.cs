using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 哥斯拉 / 漫游癖 ×《深空密教：神秘学扩展》(occult_expansion, workshop 3862732770) 兼容。
    ///
    /// 对方怎么动 `PlayerStore.visitLeftTonight`（反编译 OccultExpansion.dll 0.1.4，_tmp\occult-dec）：
    ///   · `OccultModEntry.OnShutterClosedLate()`（ModHook.OnShutterClosedLate 订阅）：
    ///       `n = CountVitalityCards()`（桌面上的「活力」张数）；`SetVitalityVisitsAppliedTonight(day, n)`；
    ///       然后 `visitLeftTonight += n`。——基础 1 次是原版 EndAndClose 写的，它再加 n。
    ///   · `OnAfterhourLeaveLate(locationId)`（每次离开夜间地点回程时）：
    ///       `n = CountVitalityCards()`；`delta = n - AppliedTonight`；`visitLeftTonight = clamp(visitLeftTonight + delta, 0, ∞)`；
    ///       `SetVitalityVisitsAppliedTonight(day, n)`。
    ///   · `OnGameLoadedLate()` → `SyncNightOutingsOnEveningLoad()`：闭店状态读档时同样按 `delta = n - AppliedTonight` 写。
    ///
    /// 这三处的共同前提是「`visitLeftTonight` 里除了原版基础 1 次，只包含它加的 n」。
    /// 但我方的加成在它之后才加进去：
    ///   · 哥斯拉：闭店后吃核废料 `visitLeftTonight += 3`（Godzilla.cs:176）；或闭店前吃、闭店/EndNight 时补 +3（:204）；
    ///   · 漫游癖：闭店时跳客 → `visitLeftTonight += 1`（Wanderlust.cs:67）。
    /// 于是下一次「离开地点 / 读档」时，它用 `n - AppliedTonight`（多数为负）覆盖式写回，把我们的 +3 / +1 吃掉：
    ///   例：闭店后基础 1、加载满 2 张活力 → 1+2=3；吃核废料 → 6；离开地点时 n=2、Applied=2 → delta=0，
    ///   但这里如果曾经被重置/Applied 未对齐，delta=-2 → 6-2=4 / 0 →「只剩一次 / 只加一次」。
    ///
    /// 修法：**在它每次重写之前把我们该有的那部分加回来**——不直接改它的状态（对方没暴露 setter），
    /// 而是在三个时机上挂 Harmony 补丁，调用它的原方法（保留其全部逻辑）之后做一次「差值校准」：
    ///   · 记录「我们最后一次让它看到的 visitLeftTonight」`_lastSeen` 与当晚、店状态（闭店/非闭店）；
    ///   · 它跑完后的 `now`；若 `now < _lastSeen`（它把我们加的次数吃掉了）→ `store.visitLeftTonight += _lastSeen - now`；
    ///   · 同时把 `_lastSeen` 更新到 `now`（或校准后的值），并把对方 `State.VitalityVisitsAppliedTonight` 之后
    ///     再叠加我方加成的差值算清楚（这样下一次它的 `delta = n - Applied` 也就是基于校准后的值）。
    ///
    /// 另外在哥斯拉 / 漫游癖加次数的地方同步问一下本类（`NoteVisitBonus`），把「加完后的应有值」记下来。
    /// 没装深空密教就什么都不做（`EnsureInstalled` 找不到 `OccultExpansion.OccultModEntry` 直接返回）。
    /// </summary>
    internal static class CompatOccultVisits
    {
        private const string EntryType = "OccultExpansion.OccultModEntry";
        private const string EngineType = "OccultExpansion.OccultEngine";

        private static bool _probed;
        private static bool _present;
        private static bool _installed;
        private static bool _warned;

        // 上次让我们「校准过」的 visitLeftTonight 值（按存档日区分，读档/换日都重置）。
        private static int _lastSeen = -1;
        private static int _lastSeenDay = -1;
        private static bool _lastSeenClosed;

        internal static bool Installed => _installed;

        /// <summary>对方 mod 在不在（只看类型存不存在；不引用它的程序集）。</summary>
        internal static bool Present()
        {
            if (_probed) return _present;
            _probed = true;
            try
            {
                _present = AccessTools.TypeByName(EntryType) != null;
                if (_present) DiagSwitch.Log(Plugin.LogTag + " 哥斯拉/漫游癖：检测到《深空密教：神秘学扩展》，启用夜间外出次数兼容");
            }
            catch { _present = false; }
            return _present;
        }

        /// <summary>幂等；由 DeferredPatches.EnsureAll 在读档/开门时懒挂（与其它第三方补丁同一切口）。</summary>
        internal static void EnsureInstalled(string reason)
        {
            if (_installed) return;
            try
            {
                if (!Present())
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Log(Plugin.LogTag + " 哥斯拉/漫游癖：没检测到《深空密教：神秘学扩展》（" + EntryType + "），跳过外出次数兼容");
                    }
                    return;
                }

                var harmony = new Harmony(Plugin.HarmonyId);
                int patched = 0;

                // OnShutterClosedLate()（无参）
                var mShutter = AccessTools.Method(EntryType + ":OnShutterClosedLate");
                if (mShutter != null)
                {
                    harmony.Patch(mShutter,
                        postfix: new HarmonyMethod(typeof(CompatOccultVisits)
                            .GetMethod(nameof(AfterShutterClosedLate), BindingFlags.Static | BindingFlags.NonPublic)));
                    patched++;
                }

                // OnAfterhourLeaveLate(string)
                var mLeave = AccessTools.Method(EntryType + ":OnAfterhourLeaveLate", new[] { typeof(string) });
                if (mLeave != null)
                {
                    harmony.Patch(mLeave,
                        postfix: new HarmonyMethod(typeof(CompatOccultVisits)
                            .GetMethod(nameof(AfterLeaveLate), BindingFlags.Static | BindingFlags.NonPublic)));
                    patched++;
                }

                // SyncNightOutingsOnEveningLoad()（无参）
                var mSync = AccessTools.Method(EntryType + ":SyncNightOutingsOnEveningLoad");
                if (mSync != null)
                {
                    harmony.Patch(mSync,
                        postfix: new HarmonyMethod(typeof(CompatOccultVisits)
                            .GetMethod(nameof(AfterEveningSync), BindingFlags.Static | BindingFlags.NonPublic)));
                    patched++;
                }

                if (patched == 0)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Warn(Plugin.LogTag + " 哥斯拉/漫游癖：深空密教的外出次数钩子一个都没找到，本次不接管");
                    }
                    return;
                }

                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 哥斯拉/漫游癖：已挂深空密教外出次数兼容（" + patched + " 个钩子，" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 哥斯拉/漫游癖：挂深空密教外出次数兼容失败 " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 校准核心

        /// <summary>我方加/减 visitLeftTonight 之后立刻调：记下「现在该是多少」。</summary>
        internal static void NoteVisitBonus(string reason)
        {
            if (!_installed) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                _lastSeen = store.visitLeftTonight;
                _lastSeenDay = Today();
                _lastSeenClosed = store.storeState == PlayerStore.StoreState.CLOSED;
                DiagSwitch.Log(Plugin.LogTag + " 深空密教兼容：" + reason + " 后记应得次数=" + _lastSeen + "（第 " + _lastSeenDay + " 天）");
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 深空密教兼容：记录外出次数失败 " + e.Message); }
        }

        /// <summary>它的钩子跑完后：如果它把我们的加成吃掉了（now &lt; 应有值）→ 补回来。</summary>
        private static void RestoreAfterOccult(string where)
        {
            if (!_installed) return;
            try
            {
                var store = PlayerStore.Instance;
                if (store == null) return;
                int day = Today();
                bool closed = store.storeState == PlayerStore.StoreState.CLOSED;
                // 换日 / 店状态变了（比如读档回到白天、或已经开新的一天）→ 上一晚的记录作废。
                if (day != _lastSeenDay || closed != _lastSeenClosed)
                {
                    _lastSeen = -1;
                    _lastSeenDay = day;
                    _lastSeenClosed = closed;
                    return;
                }
                int now = store.visitLeftTonight;
                if (_lastSeen > now)
                {
                    int add = _lastSeen - now;
                    store.visitLeftTonight = now + add;
                    _lastSeen = store.visitLeftTonight;
                    DiagSwitch.Log(Plugin.LogTag + " 深空密教兼容：它在「" + where + "」把次数从 " + now
                              + " 覆盖成了 " + now + "(" + _lastSeen + "−" + add + ") → 我们补回 +" + add
                              + " → " + store.visitLeftTonight);
                }
                else
                {
                    // 它没吃（或它自己加得更多，如吃了新的活力/卷动）→ 以它写后的值为新基准。
                    _lastSeen = now;
                }
            }
            catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 深空密教兼容：校准外出次数失败 " + e.Message); }
        }

        private static void AfterShutterClosedLate() { RestoreAfterOccult("闭店 Late"); }
        private static void AfterLeaveLate() { RestoreAfterOccult("离开夜间地点"); }
        private static void AfterEveningSync() { RestoreAfterOccult("读档同步"); }

        private static int Today()
        {
            try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; }
            catch { return -1; }
        }
    }
}
