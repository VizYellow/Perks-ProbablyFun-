using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 预设浮层的生命周期补丁。
    ///
    /// 玩家「蘿蔔」2026-11-17：「预设似乎爆炸了」。
    /// 根因（审查 F1）：预设窗口是挂在**画布**上的兄弟节点（`PresetWindow.Build` 里
    /// `panel.GetComponentInParent&lt;Canvas&gt;().transform`），不在初始特性那个
    /// `CustomUIWindow` 底下，所以 `CustomUIWindow.Close()` 的 `Destroy(root)` 带不走它。
    /// 而 `_root` 上铺着一张全屏的压暗 `Image`（alpha 0.62、raycastTarget=true），
    /// 初始特性窗口一关（ESC / 开始游戏 / 换页），游戏紧接着 `NewGameSpecializationUI.Open()`
    /// （NewGamePerksUI.cs:175-186 `OnWindowClosed`），我们的黑幕+框就压在专精界面上吃点击 ——
    /// 看起来就是「开始菜单/专精界面点不动了」。
    ///
    /// 这里在 `OnWindowClosed`（private static，无参，单一重载）之后把浮层**销毁**，
    /// 而不是只 `SetActive(false)`。
    /// </summary>
    internal static class PresetPatches
    {
        [HarmonyPatch(typeof(NewGamePerksUI), "OnWindowClosed")]
        internal static class PerksWindowClosedPatch
        {
            private static void Postfix()
            {
                try { PresetWindow.HardClose(); }
                catch (System.Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 开局预设：关闭钩子失败 " + e.Message);
                }
            }
        }
    }
}
