using HarmonyLib;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 市场订单「未拥有物品可交付」的原版漏洞修复（无条件生效，与特质无关）。
    ///
    /// 玩家报告：工坊玩家 Behold the Robes 2026-12-07 —— 屠夫的挎包里装着几瓶能量饮料，
    /// 饮料还没买，却可以直接拿来交付市场订单。
    ///
    /// 原版漏洞链（反编译核实）：
    ///   ① `DirectoryMaster.Item(string, bool isOwned = true)`（DirectoryMaster.cs:246-266）
    ///      **默认 `isOwned = true`**，内部 `GeneralHelper.SetItemOwned(gameItem, isOwned)`；
    ///      屠夫 `wanted2` 的 `SetEndAction` 里写的是 `DirectoryMaster.Item("energy_drink")`，
    ///      所以饮料出厂就带着 `IS_OWNED_TAG`。
    ///   ② 装进挎包后 `PlayerStore.AddDirectSellingItemToTable(gameItem)`（默认 `isOwend = false`）
    ///      只对**挎包本体**调 `SetItemOwned`（关掉挎包自己的 `IS_OWNED_TAG`），
    ///      **不传播到子物品** ⇒ 挎包未拥有，但里面的饮料仍然是 `IS_OWNED_TAG`。
    ///   ③ `StoreRequest.CanThisItemFillRequest` / `FillRequest` 枚举的是
    ///      `EmporiumEntry.GetAllOwnedItems()` —— 只按**自身** tag 过滤，不看父容器，
    ///      于是「未拥有挎包里的饮料」被当成已拥有，可以交付订单（`FillRequest` 会直接销毁它）。
    ///
    /// 修法：只加一道后置判定 —— `CanThisItemFillRequest` 返回 true 时，再要求
    /// `GeneralHelper.IsItemEffectivelyOwned(item)`（原版现成方法：自身 owned **且**沿父容器链全部 owned）。
    ///   · `CanFillRequest()`（按钮亮不亮）和 `FillRequest()`（实际交付消耗）都经过这个方法，一刀同时管住；
    ///   · 不碰 `GetAllOwnedItems()` 本体 —— 它有十几个原版调用方，改它会波及别的系统。
    /// </summary>
    [HarmonyPatch(typeof(StoreRequest), nameof(StoreRequest.CanThisItemFillRequest))]
    internal static class RequestOwnedStrictPatch
    {
        private static void Postfix(GameItem item, ref bool __result)
        {
            if (!__result || item == null) return;
            try
            {
                if (!GeneralHelper.IsItemEffectivelyOwned(item)) __result = false;
            }
            catch { }
        }
    }
}
