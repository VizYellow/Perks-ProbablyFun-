using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「Pen 的便利性优化」（Pen_mod_QoL_Tweaks，工坊 3829957165）兼容：
    ///   它有一排「自动丢弃」选项（鉴定单 / 活动收据 / 治安收据 / 手写便条 / 探险日志）：
    ///   前台柜台上一出现这些废纸就自动塞进「垃圾桶」。
    ///   owner 2026-12-25：「开启了 pen 的优化里面自动把东西放到垃圾桶的那些选项，且选择了
    ///   走私垃圾桶的时候，把扔那些乱七八糟的垃圾的位置重定向到垃圾桶的丢弃那一栏，
    ///   而不是原有的栏位」。
    ///
    /// 它怎么丢（反编译 `PenLabelerAssist.AutoDiscard.Consider`）：
    ///   ```csharp
    ///   gameInventory = trashcan.contentWindow.child as GameInventory;   // ← 包过之后 = 主垃圾桶格
    ///   ...
    ///   parentInventory.Expel(item);
    ///   GraphUtils.TryAcceptAll(gameInventory, item);
    ///   ```
    ///   所以它永远只认「主格」。我们在它 `Consider(GameItem)` 上挂一对补丁：
    ///   · Prefix：这件东西**已经在「丢弃」格里** → 直接跳过它（否则它会被 Consider 又搬回主格，来回弹）；
    ///   · Postfix：Consider 把它塞进主格之后，把它挪到「丢弃」格（放不下就留在主格）。
    ///   另外安装时扫一遍主格：之前已经被它丢进去的废纸也挪到「丢弃」格。
    ///
    /// 没装 Pen 的优化就静静跳过；它是别的 mod 的 internal 类型，只按名字反射，不做编译期依赖。
    /// </summary>
    internal static class NoTrashPenRedirect
    {
        private const string AutoDiscardType = "PenLabelerAssist.AutoDiscard";
        private const string ModSettingsType = "PenLabelerAssist.ModSettings";

        private static bool _installed;
        private static bool _warned;
        private static bool _swept;

        internal static bool Installed => _installed;

        /// <summary>幂等；读档 / 开门时懒挂（与 DeferredPatches 里其它第三方补丁同一时机）。</summary>
        internal static void EnsureInstalled(string reason)
        {
            if (_installed) return;
            try
            {
                var t = AccessTools.TypeByName(AutoDiscardType);
                if (t == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：没检测到 Pen 的便利性优化（" + AutoDiscardType
                                  + "），跳过自动丢弃重定向");
                    }
                    return;
                }
                // 字面量形态（反射门禁只认静态可解析的类型名；不要把 Type 变量传给 AccessTools）
                var target = AccessTools.Method("PenLabelerAssist.AutoDiscard:Consider", new[] { typeof(GameItem) });
                if (target == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：Pen 的自动丢弃 Consider(GameItem) 没找到，本次不接管");
                    }
                    return;
                }
                var harmony = new Harmony(Plugin.HarmonyId);
                harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(NoTrashPenRedirect)
                        .GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic)),
                    postfix: new HarmonyMethod(typeof(NoTrashPenRedirect)
                        .GetMethod(nameof(Postfix), BindingFlags.Static | BindingFlags.NonPublic)));
                _installed = true;
                DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：已接管 Pen 的自动丢弃 → 废纸改丢到「丢弃」格（" + reason + "）");
                TrySweep();
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：挂 Pen 自动丢弃重定向失败 " + e.Message);
            }
        }

        /// <summary>已经在「丢弃」格里的东西：跳过 Pen 的 Consider（防止它把我们挪进去的又搬回主格）。</summary>
        private static bool Prefix(GameItem item)
        {
            try
            {
                if (!NoTrashDiscard.Active) return true;
                if (item == null) return true;
                return !NoTrashDiscard.IsDiscardItem(item);
            }
            catch { return true; }
        }

        /// <summary>Pen 把废纸塞进主垃圾桶格之后：挪进「丢弃」格。</summary>
        private static void Postfix(GameItem item)
        {
            try
            {
                if (!NoTrashDiscard.Active) return;
                if (item == null) return;
                var main = TrashInv.Live(EmporiumEntry.Instance);
                if (main == null || !ReferenceEquals(item.parentInventory, main)) return;
                NoTrashDiscard.MoveToDiscard(item, "Pen 自动丢弃");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 走私垃圾桶：Pen 自动丢弃重定向失败 " + e.Message);
            }
        }

        /// <summary>
        /// 安装时补扫一次：Pen 在 `OnGameLoadedLate` 里会 `ScanExisting()`，若它比我们早跑，
        /// 废纸已经被丢进主格了 —— 这里按它自己的判据（IsDocumentItem + 任一自动丢弃开关开着）捞回来。
        /// </summary>
        private static void TrySweep()
        {
            if (_swept) return;
            try
            {
                if (!NoTrashDiscard.Active) return;   // 还没选这个特质：以后再说
                _swept = true;
                var main = TrashInv.Live(EmporiumEntry.Instance) as GameGridInventory;
                if (main == null) return;
                var t = AccessTools.TypeByName(AutoDiscardType);
                if (t == null) return;
                var isDoc = AccessTools.Method("PenLabelerAssist.AutoDiscard:IsDocumentItem", new[] { typeof(GameItem) });
                if (isDoc == null) return;
                var any = AccessTools.PropertyGetter("PenLabelerAssist.ModSettings:AnyAutoDiscardEnabled");
                bool anyOn = false;
                if (any != null) { try { anyOn = (bool)any.Invoke(null, null); } catch { anyOn = false; } }
                if (!anyOn) return;
                var list = GraphUtils.FindAllChildrenType<GameItem>(main);
                if (list == null) return;
                int moved = 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var it = list[i];
                    if (it == null) continue;
                    bool doc = false;
                    try { doc = (bool)isDoc.Invoke(null, new object[] { it }); } catch { doc = false; }
                    if (!doc) continue;
                    if (NoTrashDiscard.MoveToDiscard(it, "Pen 自动丢弃（补扫）")) moved++;
                }
                if (moved > 0)
                    DiagSwitch.Log(Plugin.LogTag + " 走私垃圾桶：补扫主格，把 " + moved + " 件 Pen 自动丢弃的废纸挪到「丢弃」格");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 走私垃圾桶：Pen 自动丢弃补扫失败 " + e.Message);
            }
        }
    }
}
