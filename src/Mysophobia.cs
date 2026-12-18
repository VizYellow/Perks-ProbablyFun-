using System;
using System.Collections.Generic;
using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 洁癖（`dsp_mysophobia`，cost = -1 → 界面显示 +1，POSITIVE 绿框）。
    ///
    /// owner 2026-12-17 定稿：**与所有类型为 NEGATIVE 的起始特质互斥** ——
    /// 原版的、本 mod 的、其它 mod 的（如 TZ 特质合集的 `tz.trait_pack.*`）都算。
    ///
    /// 反编译依据（`D:\psmod\_dump\game\_global\`）：
    ///   · `NewGamePerksUI.LockedBy(perk)`（NewGamePerksUI.cs:211-228，`SlotView.cs:211-228` 同款）：
    ///     两个方向都查 ——
    ///       `selectedPerk.incompatiblePerks.Contains(perk.id)` 和
    ///       `perk.incompatiblePerks.Contains(selectedPerk.id)`。
    ///     所以把「所有 NEGATIVE 特质的 id」塞进**洁癖自己**的 `incompatiblePerks` 一份即可，
    ///     两个方向都会被锁住（先选洁癖 → 负面被锁；先选负面 → 洁癖被锁）。
    ///   · `StartingPerk.incompatiblePerks` 是 `List&lt;string&gt;`（StartingPerk.cs:23），
    ///     构造函数里默认 `new List&lt;string&gt;()`（StartingPerk.cs:217-220）。
    ///   · `StartingPerkList.AllPerkDefinitionsWithMods()`（StartingPerkList.cs:360-365）=
    ///     `AllPerkDefinitions()`（**每次都 new 一批原版实例**）+ `modPerks`（**持久实例**）。
    ///     ⇒ 不能指望在这里改原版实例（下次调用又是新的），但**只取 id** 没问题；
    ///     而我们洁癖自己的实例在 `modPerks` 里是持久的，改它就能改到 UI 用的那份
    ///     （`StartingPerkList.Perks` 在 `InitStartingPerk` 里 `AddRange(modPerks)`，
    ///     StartingPerkList.cs:248 —— 引用是同一份）。
    ///
    /// 时机：`AllPerkDefinitionsWithMods` 在反编译产物里**没有任何原版调用点**（2026-12-17 全 dump 检索），
    /// 不能指望它一定在 UI 打开前跑。所以同步挂在**特质界面重建**上：
    ///   `NewGamePerksUI.Rebuild` / `SlotView.Rebuild` 的 Prefix（与 `SpecPerkExclusion` 同款）。
    /// 那一刻所有 mod 都已加载、`modPerks` 已收齐，NEGATIVE 集合才是完整的。
    /// </summary>
    internal static class Mysophobia
    {
        /// <summary>
        /// 把「所有 NEGATIVE 特质的 id」同步进洁癖自己的 incompatiblePerks。
        /// 幂等：每次都整表重建，mods 卸载/增删后列表自动跟上，不会残留过期 id。
        /// 只动洁癖这一条的定义，**不碰任何其它特质（包括别的 mod）的互斥项**。
        ///
        /// ⚠⚠ 2026-12-18 修「游戏启动即闪退」（ntdll 0xc0000005，日志停在
        ///   `[ModLoader] Harmony: 297 method(s) patched`）：
        ///   本方法会调 `StartingPerkList.AllPerkDefinitionsWithMods()`，而下面
        ///   `SyncOnAllPerkDefinitionsWithModsPatch` 又是它的 **Postfix**，Postfix 里再调
        ///   `SyncIncompatibles` ⇒ 无限递归 → 栈溢出 → 原生闪退。
        ///   注册期 `StartingOptions.Register()` 里的第一次 `SyncIncompatibles` 就会踩中，
        ///   所以整包一加载就崩。加一层**重入闸**：同步进行中再被调用直接返回。
        /// </summary>
        private static bool _syncing;

        internal static void SyncIncompatibles(string reason)
        {
            if (_syncing) return;
            _syncing = true;
            try
            {
                if (StartingPerkList.Perks == null) StartingPerkList.InitStartingPerk();

                var all = StartingPerkList.AllPerkDefinitionsWithMods();
                if (all == null) return;

                // 1) 收集当前所有 NEGATIVE 的 id（原版 + 本 mod + 其它 mod）
                var negatives = new List<string>();
                StartingPerk mine = null;
                for (int i = 0; i < all.Count; i++)
                {
                    var p = all[i];
                    if (p == null || string.IsNullOrEmpty(p.id)) continue;
                    if (string.Equals(p.id, StartingOptions.PerkMysophobia, StringComparison.Ordinal))
                    {
                        mine = p;          // modPerks 里的持久实例
                        continue;          // 别把自己算进互斥表
                    }
                    if (p.type == StartingPerk.StartingPerkType.NEGATIVE) negatives.Add(p.id);
                }

                if (mine == null)
                {
                    // 理论上只会在「本 mod 还没注册完」时发生，打一行诊断方便排查
                    DiagSwitch.Warn(Plugin.LogTag + " 洁癖：特质表里找不到自己，互斥未同步（" + reason + "）");
                    return;
                }

                if (mine.incompatiblePerks == null) mine.incompatiblePerks = new List<string>();

                // 2) 整表重建（去重）：负面的全集就是洁癖的互斥全集
                mine.incompatiblePerks.Clear();
                for (int i = 0; i < negatives.Count; i++)
                {
                    if (!mine.incompatiblePerks.Contains(negatives[i])) mine.incompatiblePerks.Add(negatives[i]);
                }

                DiagSwitch.Log(Plugin.LogTag + " 洁癖：已与 " + mine.incompatiblePerks.Count
                           + " 个负面特质互斥（" + reason + "）");
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 洁癖：同步互斥失败 " + e.Message);
            }
            finally { _syncing = false; }
        }

        /// <summary>
        /// 特质界面重建前同步一次。这里能看到**全部** mod 的 modPerks（加载顺序晚于本 mod 的也在）。
        /// </summary>
        [HarmonyPatch(typeof(NewGamePerksUI), "Rebuild")]
        internal static class SyncOnPerksUIRebuildPatch
        {
            private static void Prefix()
            {
                SyncIncompatibles("特质界面重建");
            }
        }

        /// <summary>
        /// 另一张界面 `SlotView`（NewGamePerksUI 的 private 嵌套数据类，只有字段、没有 Rebuild）
        /// 的锁定判定与 NewGamePerksUI 同源（SlotView.cs:211-228 的 LockedBy 同款）——
        /// 它读的是同一批 `StartingPerk` 实例，所以上面 Rebuild Prefix 同步一次就同时生效，
        /// 不需要（也无法）单独给 SlotView 挂补丁。
        /// </summary>

        /// <summary>
        /// `AllPerkDefinitionsWithMods()` 的 Postfix：注册期/其它路径取定义时也保持同步。
        /// （原版没有调用点，但本 mod 的 `StarCrossed.PickCandidates` 会用，顺带保证一致。）
        /// </summary>
        [HarmonyPatch(typeof(StartingPerkList), nameof(StartingPerkList.AllPerkDefinitionsWithMods))]
        internal static class SyncOnAllPerkDefinitionsWithModsPatch
        {
            private static void Postfix()
            {
                SyncIncompatibles("取特质定义");
            }
        }
    }
}
