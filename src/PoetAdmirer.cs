using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 诗人仰慕者（0，绿）：秘密仰慕者送来的纸条变成**价值 50 信用点的奢侈品**，
    /// 纸条正文换成知名爱情诗选句（40 句，随机）。
    ///
    /// 前置：原版《秘密仰慕者》（`StartingPerkList.SECRET_ADMIRER` = "secret_admirer"）。
    /// 只有同时开着那个特质，每天开卷帘门时才会有人塞纸条；本特质不额外发东西，
    /// 只是把纸条改头换面 —— 所以没前置时它不产生任何效果（`Full` 为 false）。
    ///
    /// 挂点：`PreBuiltItemHelper.CreateSecretAdmirerNote()`（PreBuiltItemHelper.cs:1639）
    ///   它 = `CreateHandnote(SecretAdmirerMessages[随机])`，纸条内容写在物品标签
    ///   `HANDNOTE_BODY` 上（`HandnoteUIManager.cs:43` 直接读它），
    ///   所以 Postfix 里改标签、改 `unitValue`、再 `SetGameItemType("LUXURY_ITEM")`
    ///   （`GameItem.SetGameItemType` 只是 `EnableTag`，不会破坏纸条的阅读逻辑）。
    /// </summary>
    internal static class PoetAdmirer
    {
        internal const int PoemCount = 40;
        internal const int NoteValue = 50;
        internal const string LuxuryType = "LUXURY_ITEM";

        /// <summary>前置：原版《秘密仰慕者》的特质 id。</summary>
        internal const string AdmirerPerkId = "secret_admirer";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkPoetAdmirer);

        /// <summary>原版《秘密仰慕者》是否也开着（前置）。</summary>
        internal static bool HasAdmirer()
        {
            try { return StartingPerk.IsSecretAdmirer(); }
            catch { return false; }
        }

        internal static bool Full => Active && HasAdmirer();

        internal static string RandomPoem()
        {
            try
            {
                int i = UnityEngine.Random.Range(1, PoemCount + 1);
                string key = "dsp_admirer_poem_" + i;
                string s = Txt.Get(key);
                if (!string.IsNullOrEmpty(s) && s != key) return s;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 纸条改写。
        ///
        /// ⚠ 不能用 [HarmonyPatch] 属性：`PreBuiltItemHelper` 的静态构造里有 `LocalizedLines.Mechanic(...)`
        /// （本地化对象），ModLoader 在 Init 之前 `PatchAll` 时可能因本地化未就绪抛
        /// `Attempting to use an invalid operation handle` → 整个 mod 不加载。改为读档/开门时懒挂。
        /// </summary>
        internal static class CreateNotePatch
        {
            private static bool _installed;

            internal static bool PoetNotePatchInstalled => _installed;

            internal static void EnsureInstalled(string reason)
            {
                if (_installed) return;
                try
                {
                    var target = AccessTools.Method(typeof(PreBuiltItemHelper), "CreateSecretAdmirerNote");
                    if (target == null)
                    {
                        DiagSwitch.Warn(Plugin.LogTag + " 诗人仰慕者：找不到 CreateSecretAdmirerNote，下次再试");
                        return;
                    }
                    var harmony = new Harmony(Plugin.ModId + ".poetnote");
                    harmony.Patch(target, postfix: new HarmonyMethod(
                        typeof(CreateNotePatch).GetMethod(nameof(Postfix),
                            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                    _installed = true;
                    DiagSwitch.Log(Plugin.LogTag + " 诗人仰慕者：纸条补丁已挂上（" + reason + "）");
                }
                catch (Exception e)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 诗人仰慕者：挂纸条补丁失败（下次再试）" + e.Message);
                }
            }

            private static void Postfix(ref GameItem __result)
            {
                try
                {
                    if (!Full || __result == null) return;

                    string poem = RandomPoem();
                    if (!string.IsNullOrEmpty(poem))
                    {
                        __result.ModifyTag("HANDNOTE_BODY", state => state.Enable().SetString(poem));
                    }
                    try { __result.unitValue = NoteValue; } catch { }
                    try { __result.SetGameItemType(LuxuryType); } catch { }

                    DiagSwitch.Log(Plugin.LogTag + " 诗人仰慕者：纸条已改写（价值 " + NoteValue + " 信用点，奢侈品）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 诗人仰慕者：改纸条失败 " + e.Message);
                }
            }
        }

        // ---------------------------------------------------------------- 前置：必须先选《秘密仰慕者》
        /// <summary>
        /// 原版特质面板没有「前置」这个概念（`StartingPerk` 只有 `incompatiblePerks`，语义是互斥），
        /// 所以前置由我们自己实现（owner 定稿 0.9.351：**没选前置就不可选**，不是自动带上）：
        ///   · `IsLocked(perk)` 的后置里，把「诗人仰慕者」在没选 `secret_admirer` 时判成锁定
        ///     → 面板会画锁图标、变暗、点击直接 return（`OnSlotClicked` 里第一道判断就是 IsLocked）；
        ///   · `LockedBy(perk)` 的后置里返回前置特质，工具提示就显示原版那句
        ///     「Locked by perk: 神秘仰慕者」（`new_perk_locked_by`），玩家能看懂为什么锁着；
        ///   · 取消「神秘仰慕者」时把「诗人仰慕者」一并取消，避免留一个什么都不做的死特质。
        /// 两个方法都是 `NewGamePerksUI` 的私有静态方法，形参名都是 `perk`。
        /// </summary>
        [HarmonyPatch(typeof(NewGamePerksUI), "IsLocked")]
        internal static class PrerequisiteLockPatch
        {
            private static void Postfix(StartingPerk perk, ref bool __result)
            {
                try
                {
                    if (__result || perk == null) return;
                    if (perk.id != StartingOptions.PerkPoetAdmirer) return;
                    if (IsAdmirerSelected()) return;
                    __result = true;      // 没选前置 → 锁住
                }
                catch { }
            }
        }

        /// <summary>锁住时告诉面板「被谁锁的」，工具提示才能显示前置的名字。</summary>
        [HarmonyPatch(typeof(NewGamePerksUI), "LockedBy")]
        internal static class PrerequisiteLockedByPatch
        {
            private static void Postfix(StartingPerk perk, ref StartingPerk __result)
            {
                try
                {
                    if (__result != null || perk == null) return;
                    if (perk.id != StartingOptions.PerkPoetAdmirer) return;
                    if (IsAdmirerSelected()) return;
                    // 选特质界面里 PlayerStore 可能还没建好，GetPerkById（搜当前存档已选）会落空 → 用 PerkDefs.Find
                    __result = PerkDefs.Find(AdmirerPerkId);
                }
                catch { }
            }
        }

        /// <summary>选点列表就是 `NewGameData.Instance.startingPerks`（面板里的 `SelectedPerks` 是它的只读属性）。</summary>
        private static bool IsAdmirerSelected()
        {
            var data = NewGameData.Instance;
            var list = data != null ? data.startingPerks : null;
            if (list == null) return false;
            foreach (var p in list)
            {
                if (p != null && p.id == AdmirerPerkId) return true;
            }
            return false;
        }

        /// <summary>取消前置时连带取消诗人仰慕者（否则会留下一个什么都不做的死特质）。</summary>
        [HarmonyPatch(typeof(NewGamePerksUI), "OnSlotClicked")]
        internal static class PrerequisitePatch
        {
            private static void Prefix(string id)
            {
                try
                {
                    if (id != AdmirerPerkId) return;
                    var data = NewGameData.Instance;
                    var list = data != null ? data.startingPerks : null;
                    if (list == null) return;

                    bool poetSelected = false;
                    foreach (var p in list)
                    {
                        if (p != null && p.id == StartingOptions.PerkPoetAdmirer) { poetSelected = true; break; }
                    }
                    if (!poetSelected) return;

                    list.RemoveAll(p => p != null && p.id == StartingOptions.PerkPoetAdmirer);
                    DiagSwitch.Log(Plugin.LogTag + " 诗人仰慕者：前置被取消，连带取消诗人仰慕者");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 诗人仰慕者：前置判定失败 " + e.Message);
                }
            }
        }
    }
}
