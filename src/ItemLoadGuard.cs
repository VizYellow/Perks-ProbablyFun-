using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 物品加载兜底（玩家 大鸟JOHN，2026-11-24）：
    ///   「显示公司增强的物品无法加载出来，后面所有物品都无法加载」。
    ///
    /// 分析（反编译核实）：
    ///   · `DirectoryMaster.Item(id)` → `DirectoryMaster.Create<GameItem>(id)` →
    ///     `Directory&lt;GameItem&gt;.Create(string)` → 具体目录的工厂 lambda。
    ///   · `Directory.Create` **完全不 catch**（Directory.cs:24-38）：工厂里任何一个异常
    ///     （包括物品类的 `TypeInitializationException`、别的 mod 在工厂上的 Prefix/Postfix 抛错）
    ///     都会原样抛给调用方。
    ///   · 而「从存档载入 / 物品总览 / 商店补货」这类批量创建循环都写在**同一个**方法里，
    ///     一件物品抛异常 → 循环中断 → 后面的物品一件都创建不出来。
    ///     这正是「第一个（公司增强的）物品失败，之后全部失败」的形状。
    ///
    /// 所以这里在**所有物品创建的唯一收口** `Directory&lt;GameItem&gt;.Create(string)` 上挂一个
    /// Finalizer：只记录日志 + 吞掉异常，并回一个原版的空壳物品（`ItemDirectory.CreateEmptyItem`，
    /// 与 `DirectoryMaster.Item` 找不到 identifier 时的兜底完全一致），让调用方继续往下走。
    ///
    /// ⚠ 「待玩家日志确认」（owner 2026-11-24 允许的兜底口径）：我们目前**没有**证据证明
    ///   是哪一个 hook 抛的，所以这里不猜嫌疑人，只保证「一个 hook 抛错不会带崩整条物品加载链」。
    ///   玩家下一次反馈时，日志里会出现
    ///     `物品加载兜底：创建 xxx 时抛异常…` + 完整堆栈，就能直接定位到具体那一条。
    ///   注意：如果崩点不在「创建物品」而在 UI 遍历，这条兜底覆盖不到 —— 那种情况日志里不会有
    ///   这一行，需要另外的 `Could not find GameItem identifier` / `TypeInitializationException` 行。
    ///
    /// ⚠ 2026-11-25 巡查组整改（两条，均已改）：
    ///   ① **日志要打全**：原先只打 `GetType().Name + Message + StackTrace`，遇到
    ///      `TypeInitializationException` 只能看到「The type initializer for 'X' threw an exception.」
    ///      这层外壳 —— 真正的内层异常（`InnerException`）全丢了，等于白挂（这条兜底存在的唯一
    ///      意义就是定位嫌疑人）。现在改成 `Debug.LogError` + `__exception.ToString()`：
    ///      `ToString()` 带内层异常链 + 完整堆栈。
    ///   ② **挂载改成懒挂**：原先用 `[HarmonyPatch]` 属性块，会被 ModLoader 在 `Init` 之前统一
    ///      `PatchAll` 扫到 —— 只要这个目标在当前游戏版本里签名变了/不存在，`PatchAll` 就抛异常，
    ///      **整个 mod 被判 running=False**（项目里已有的教训，见 JacksonNegociatedValuePatch
    ///      与 BetterBroker 的注）。现在和自家别的补丁统一口径：`Install()` 里手动 `Harmony.Patch`，
    ///      失败只警告这一条，其它钩子照常工作。由 `Plugin.OnEnable` 调用。
    /// </summary>
    internal static class ItemLoadGuard
    {
        private static bool _installed;
        private static bool _attempted;

        /// <summary>供 Plugin.OnEnable 调用：懒挂（幂等；目标找不到/挂不上只警告这一条）。</summary>
        internal static void Install()
        {
            if (_installed || _attempted) return;
            _attempted = true;
            try
            {
                var target = AccessTools.Method(typeof(global::Directory<GameItem>), "Create",
                    new[] { typeof(string) });
                if (target == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 物品加载兜底：找不到 Directory<GameItem>.Create(string)，跳过");
                    return;
                }
                var harmony = new Harmony(Plugin.ModId + ".itemloadguard");
                harmony.Patch(target, finalizer: new HarmonyMethod(
                    typeof(ItemLoadGuard).GetMethod(nameof(Finalizer),
                        BindingFlags.Static | BindingFlags.NonPublic)));
                _installed = true;
                Debug.Log(Plugin.LogTag + " 物品加载兜底：已挂（Directory<GameItem>.Create(string)）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 物品加载兜底：挂载失败（不影响其它功能）" + e);
            }
        }

        // Harmony 2 的 Finalizer：返回 null = 吞掉异常；返回原异常 = 继续上抛。
        private static Exception Finalizer(Exception __exception, string identifier, ref GameItem __result)
        {
            if (__exception == null) return null;
            try
            {
                // ⚠ 必须 `ToString()`（带 InnerException 链 + 完整堆栈），不能只打 Message：
                //   `TypeInitializationException` 的 Message 只有「The type initializer for 'X' threw
                //   an exception.」这一句外壳，真正抛在哪、谁抛的全在内层异常里。
                Debug.LogError(Plugin.LogTag + " 物品加载兜底：创建 " + (identifier ?? "(null)")
                               + " 时抛异常，已吞掉并回空壳物品（调用方继续往下走）\n" + __exception.ToString());
            }
            catch { }

            // 回原版同款空壳物品，保证调用方拿到的不是 null（= 不会在下一行 NRE 再炸一次）。
            try
            {
                if (__result == null) __result = ItemDirectory.CreateEmptyItem(identifier);
            }
            catch { }
            return null;
        }
    }
}
