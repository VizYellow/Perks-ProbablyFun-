using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 仇家（+1，红）：不携带武器就无法进行夜间行动；
    /// 可以在夜间服务里花钱请「专业人士」把这个特质移除。
    ///
    /// 原版口径（反编译核实）：
    ///   · 「夜间行动」= 打烊后出门（Afterhour）：点店门 → 挑一个背包带走 → `MapUIManager.OpenUI()`。
    ///     原版「屠夫猎杀」事件就是在挑背包这一步按 `GunHelper.HasGunInside(backpack)` 拦人的
    ///     （ResponseList.cs:20-64），本特质照抄这套口径 —— 背包里有 FIREARM / 电击枪才放行；
    ///   · 判定函数直接用原版的 `GunHelper.HasGunInside(背包)`：
    ///     递归找 `GunHelper.IsSelfDefenceGun` —— GameItemType 是 `FIREARM`，或 id 是 `stun_gun`。
    ///     近战武器（撬棍/砍刀/棒球棍）**不算**，这是原版屠夫事件的口径，不是我们发明的；
    ///   · 近战武器虽然 GameItemType 带 `MELEE_WEAPON`（MeleeWeaponItemDirectory 逐件打）、
    ///     手雷/C4 带 `WEAPON`（属于 MUNITION）、毒气罐 canister_mbs 还被误标成 WEAPON，
    ///     这些都不参与判定；
    ///   · 「移除本局特质」用原版 `StartingPerk.RemovePerk(id)`（StartingPerk.cs:239），
    ///     捕鼠人（RatInfestation）就是这套：夜间服务 + EndNight 后置干活 + 移除特质。
    /// </summary>
    internal static class Vendetta
    {
        internal const string FixerServiceId = "DSP_PROFESSIONAL_FIXER";

        /// <summary>「专业人士」的价格（owner 定为 250）。</summary>
        internal const int FixerCost = 250;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkVendetta);

        // ---------------------------------------------------------------- 拦：背包里没枪不许出门
        //
        // 挂点照抄原版「屠夫猎杀」事件（ResponseList.cs:20-64）：
        //   · 「出门」= 打烊后点店门 → StoreResponse.ShowAfterhourResponse() →
        //     ResponseList.CreateAfterhoursResponse() 让你**挑一个背包带走** → `MapUIManager.OpenUI()`；
        //   · 屠夫在盯着你时就卡在这一步（`!GunHelper.HasGunInside(backpack)` → 只弹提示），
        //     所以我们同样卡在 `MapUIManager.OpenUI()` 的 Prefix 上：
        //     整个工程里只有 ResponseList 那两处会调它，且调用时
        //     `EmporiumEntry.selectedBackpack` 已经赋值 —— 正好是「拎起背包要出门」那一刻。
        //
        // 判定口径（owner 定稿）：**带武器词条的都算**，不再限定原版屠夫的"火器/电击枪"。
        //   · SetGameItemType 会顺手 EnableTag（GameItem.cs:2279-2286），所以
        //     WEAPON / MELEE_WEAPON / FIREARM 这些类型同时也是词条，两者都查；
        //   · 近战（撬棍/砍刀/棒球棍 = MELEE_WEAPON）、火器（FIREARM）、
        //     手雷/C4/毒气罐这类标了 WEAPON 的，一律算数；
        //   · 有背包 → 只看你这个背包里（递归，含袋中袋）有没有武器词条；
        //     没背包（原版「塑料袋」选项就是不带包出门）→ 也算**没带武器**，直接拦截
        //     （owner 2026-11-28 方案 A 严格口径：不带包 = 不许夜里出门，不再退回看店里）。
        /// <summary>
        /// 「带武器词条」：WEAPON / MELEE_WEAPON / FIREARM。
        /// SetGameItemType 会顺手 EnableTag，所以类型和词条两边都查一遍（有些物品只挂词条）。
        /// </summary>
        private static bool IsWeaponTagged(GameItem item)
        {
            if (item == null) return false;
            try
            {
                return item.IsGameItemType("WEAPON") || item.IsTag("WEAPON")
                       || item.IsGameItemType("MELEE_WEAPON") || item.IsTag("MELEE_WEAPON")
                       || item.IsGameItemType("FIREARM") || item.IsTag("FIREARM");
            }
            catch { return false; }
        }

        /// <summary>背包里（递归，含袋中袋）有没有武器词条。</summary>
        private static bool BackpackHasWeapon(GameItem backpack)
        {
            if (backpack == null) return false;
            try
            {
                var found = GraphUtils.FindChildrenType(backpack, (GameItem item) => IsWeaponTagged(item));
                if (found != null && found.Count > 0) return true;
                return IsWeaponTagged(backpack);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 仇家：背包判定失败（放行）" + e.Message);
                return true;
            }
        }

        /// <summary>店里（所有已拥有的物品，含容器内）有没有武器词条。</summary>
        // ⚠ 2026-11-28（方案 A 严格口径）已删除 ShopHasWeapon()：没背包不再退回看店里，
        //    全仓唯一调用点就是 NoWeaponNoGoingOutPatch 的 else 分支，删调用后这段就是死代码。

        [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.OpenUI))]
        internal static class NoWeaponNoGoingOutPatch
        {
            private static bool Prefix()
            {
                if (!Active) return true;
                try
                {
                    var entry = EmporiumEntry.Instance;
                    var backpack = entry != null ? entry.selectedBackpack : null;

                    if (backpack != null)
                    {
                        if (BackpackHasWeapon(backpack)) return true;
                        DiagSwitch.Log(Plugin.LogTag + " 仇家：这个背包里没有武器词条，今晚不许出门");
                    }
                    else
                    {
                        // 不带背包出门（原版塑料袋选项）= 没带武器 —— 方案 A 严格口径（owner 2026-11-28）：
                        // 直接落到下面的拦截，不再退回看店里有没有武器。
                        DiagSwitch.Log(Plugin.LogTag + " 仇家：没背包 = 没带武器，今晚不许出门（方案 A 严格口径）");
                    }

                    try { if (entry != null) entry.selectedBackpack = null; } catch { }
                    try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_vendetta_no_weapon")); } catch { }
                    // 选中背包后原版已经把选择窗口关掉了，这里再开一次，
                    // 让玩家能换个背包重选（或者回店里去找把枪）。
                    try { StoreResponse.ShowAfterhourResponse(); } catch { }
                    return false;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 仇家：出门拦截失败（放行）" + e.Message);
                    return true;
                }
            }
        }

        // ---------------------------------------------------------------- 夜间服务：专业人士
        internal static void EnsureSetup()
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;   // 服务表还没建好，等下次

                // 2026-12-22 TR-02：特质被摘掉后这一行会留在存档里（`storeService` 随档走），
                // 原版 EndNight 对 `unlocked && isUsing` 无条件扣钱，效果侧却被 `!Active` 挡住
                // ⇒ 勾着就白扣钱。照 `UndergroundTradeService.cs:136-149` 的口径收行：
                // 幂等（找不到就跳过）、按 id 精确匹配（不碰别家的行）。
                if (!Active)
                {
                    int removed = 0;
                    for (int i = services.Count - 1; i >= 0; i--)
                    {
                        var row = services[i];
                        if (row == null || row.id != FixerServiceId) continue;
                        try { services.RemoveAt(i); removed++; } catch { }
                    }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 仇家：特质已不在，收掉「专业人士」夜间服务 " + removed + " 行");
                    return;
                }

                foreach (var s in services)
                {
                    if (s == null || s.id != FixerServiceId) continue;
                    if (s.cost != FixerCost)
                    {
                        int old = s.cost;
                        s.cost = FixerCost;
                        DiagSwitch.Log(Plugin.LogTag + " 仇家：专业人士价格 " + old + " → " + FixerCost);
                    }
                    return;
                }

                services.Add(new StoreService
                {
                    id = FixerServiceId,
                    displayName = Txt.Get("dsp_service_professional"),
                    cost = FixerCost,
                    unlocked = true,
                    isUsing = false,
                    isMandatory = false,
                    // 夜间面板的悬停提示走 LocHelper.GetLocalizedUI(tooltip)；
                    // 原版表里没有我们的 key，所以 LocBridge 会给 GetLocalizedUI 打前缀把 dsp_ 开头的
                    // key 直接解析成我们 CSV 里的文案（见 src/LocBridge.cs）。
                    tooltip = "dsp_service_professional_tooltip",
                });
                DiagSwitch.Log(Plugin.LogTag + " 仇家：夜间服务里挂上「专业人士」（" + FixerCost + " 信用点）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 仇家：挂服务失败 " + e.Message);
            }
        }

        internal static void HandleFixer()
        {
            if (!Active) return;
            try
            {
                var store = PlayerStore.Instance;
                var services = store?.storeService;
                if (services == null) return;

                StoreService svc = null;
                foreach (var s in services)
                {
                    if (s != null && s.id == FixerServiceId) { svc = s; break; }
                }
                if (svc == null || !svc.isUsing) return;

                // 费用已由原版 EndNight 的循环收过，这里只负责"干活"
                StartingPerk.RemovePerk(StartingOptions.PerkVendetta);

                svc.isUsing = false;
                services.Remove(svc);

                try { store.AddNightLog(Txt.Get("dsp_vendetta_removed"), "5c6f46"); } catch { }
                try { StoreUIManager.Instance?.Notify(Txt.Get("dsp_vendetta_removed")); } catch { }
                DiagSwitch.Log(Plugin.LogTag + " 仇家：专业人士上门，特质已移除");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 仇家：专业人士结算失败 " + e.Message);
            }
        }

        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
        internal static class EndNightPatch
        {
            private static void Postfix() { HandleFixer(); }
        }
    }
}
