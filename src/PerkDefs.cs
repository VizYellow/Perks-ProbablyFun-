using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 按 id 找**特质定义**（原版 + 本 mod 都能找）。
    ///
    /// 为什么要有这个：游戏给的两个 API 都不够用，用错就会静默造出「0 点」的假定义，
    /// 表现成道具提示里「0 特性点数」+ 绿色（玩家 2026-11-13：「星际迷航的特质给的特质会变为绿色
    /// 并都为 0 点」「显示为 0」）：
    ///   · `StartingPerk.GetPerkById(id)`（StartingPerk.cs:251）只搜
    ///     `PlayerStore.Instance.startingPerks` —— **当前存档已经选中的特质**，
    ///     开局那一刻名单里只有玩家自己点的那几个，别的 id 一律返回 null；
    ///   · `StartingPerkList.AllPerkDefinitions()` **只有原版**，不含 mod 特质
    ///     （要含本 mod 得用 `AllPerkDefinitionsWithMods()`）。
    ///
    /// 所以顺序是：
    ///   ① `StartingPerkList.Perks`（原版 + mod；选特质界面 `NewGamePerksUI.Open()` 用的就是它，
    ///      返回的是 UI 正在用的同一批实例）；
    ///   ② `AllPerkDefinitionsWithMods()`（Perks 还没初始化时的兜底）；
    ///   ③ `StartingPerk.GetPerkById`（只有它能在「当前存档已选」这个窄场景里救回来）。
    /// 找不到就返回 null —— **绝不在这里硬造**，硬造出来的 cost/type 都是假的。
    /// </summary>
    internal static class PerkDefs
    {
        internal static StartingPerk Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;

            // ① 界面在用的那张活表（含 mod 特质）
            try
            {
                if (StartingPerkList.Perks == null) StartingPerkList.InitStartingPerk();
                var perks = StartingPerkList.Perks;
                if (perks != null)
                {
                    for (int i = 0; i < perks.Count; i++)
                    {
                        var p = perks[i];
                        if (p != null && p.id == id) return p;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 查特质定义：Perks 表失败 " + e.Message);
            }

            // ② 全量定义（原版 + mod）
            try
            {
                var all = StartingPerkList.AllPerkDefinitionsWithMods();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var p = all[i];
                        if (p != null && p.id == id) return p;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 查特质定义：AllPerkDefinitionsWithMods 失败 " + e.Message);
            }

            // ③ 当前存档已选中的
            try
            {
                var p = StartingPerk.GetPerkById(id);
                if (p != null) return p;
            }
            catch { }

            return null;
        }

        /// <summary>查不到时打一条日志（调用方自己决定怎么兜底）。</summary>
        internal static StartingPerk FindLogged(string id, string who)
        {
            var p = Find(id);
            if (p == null)
                Debug.LogWarning(Plugin.LogTag + " " + who + "：特质 " + id + " 在定义表里找不到（原版 + mod 都查了）");
            return p;
        }
    }
}
