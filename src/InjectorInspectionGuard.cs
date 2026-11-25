using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 原版 `InspectionUIManager.OpenInjectorConfrontPanel` 的空引用保护。
    ///
    /// 玩家 Ephemeral 的日志里有 **452 条**同样的异常：
    /// ```
    /// NullReferenceException: Object reference not set to an instance of an object
    ///   at InspectionUIManager.OpenInjectorConfrontPanel (GameItem gameItem) [0x0001d]
    ///   at InspectionUIManager.HandleInjector (GameItem gameItem)
    ///   at ... InspectionUIManager.OnInspectItem_Patch2(...)
    ///   at ToolDirectory.&lt;&gt;c.&lt;CreateMagnifier&gt;b__14_4 (GameItem s, GameItem t)
    ///   at ... GameItem.Target_Patch13(GameItem,GameItem)
    /// ```
    /// 他本人确认**没装**任何鉴定类 mod，而且堆栈里全是原版方法（`OnInspectItem_Patch2` 只是
    /// Harmony 蹦床名字，不代表是我们补的）——所以这是**原版的坑**。
    ///
    /// 反编译核实（InspectionUIManager.cs:553-556）：
    /// ```
    /// public void OpenInjectorConfrontPanel(GameItem gameItem)
    /// {
    ///     confrontPanel.SetActive(value: true);
    ///     ResetAllToggle();
    ///     if (gameItem.FindItemFeatureByCategory("CATEGORY_GENUINE_INJECTOR")
    ///                 .GetCurrentItemCondition().identifier.Equals("genuineInjector"))   // ← 这里
    /// ```
    /// 只有当物品带 `INS_INJECTOR_TAG`（`InsInjectorHelper.Init`，MedsItemDirectory.cs:330）时才进这条；
    /// 而 `CATEGORY_GENUINE_INJECTOR` 特征只有 `PreBuiltItemHelper.CreateRandomInjector()` 那条路会挂
    /// （`EquipmentCondition.InjectorFeature`，EquipmentCondition.cs:968-987）。
    /// 于是任何「用普通工厂造出来的免疫宁系注射器」（`DirectoryMaster.Item("immunivax_injector")` 等，
    /// 很多 mod 都会这么做）都**有标签、没有特征** → 玩家拿放大镜一点就 NRE。
    ///
    /// 我们的处理：只在「确实缺这个特征」时把原方法**整段跳过**（不打开对抗面板），
    /// 其它情况一律照原版走。纯粹是把一个必崩的空引用挡掉，不改任何游戏判定。
    /// </summary>
    internal static class InjectorInspectionGuard
    {
        private static bool _logged;

        [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.OpenInjectorConfrontPanel))]
        internal static class OpenInjectorConfrontPanelPatch
        {
            private static bool Prefix(GameItem gameItem)
            {
                try
                {
                    if (gameItem == null) return true;
                    if (gameItem.FindItemFeatureByCategory("CATEGORY_GENUINE_INJECTOR") != null) return true;

                    if (!_logged)
                    {
                        _logged = true;
                        string id = null;
                        try { id = gameItem.identifier; } catch { }
                        Debug.LogWarning(Plugin.LogTag + " 鉴定保护：注射器 " + (id ?? "?")
                                         + " 带 INS_INJECTOR_TAG 但没有 CATEGORY_GENUINE_INJECTOR 特征 —— "
                                         + "原版这里会 NRE，已跳过对抗面板（不影响其它物品）");
                    }
                    return false;   // 跳过原版方法，避免 NRE
                }
                catch { return true; }
            }
        }
    }
}
