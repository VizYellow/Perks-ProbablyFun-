using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特质/专精图标。
    ///
    /// 图标文件放在 Textures/Items/&lt;spriteKey&gt;.png（这一层会被当成 pixel-art sprite 载入，
    /// key 就是文件名），取的时候用 CustomUIManager.GetSprite("modId:spriteKey")。
    ///
    /// 坑：StartingPerkIconLoader.Start() 会 perkIcons.Clear() 再灌原版图标，
    /// 所以我们的图标必须在它之后补进去 —— 用一个 Harmony Postfix 挂在它的 Start 上。
    /// </summary>
    internal static class TraitIcons
    {
        private static readonly Dictionary<string, Sprite> Registered = new Dictionary<string, Sprite>();

        /// <summary>
        /// **原版特质**里我们要换图标的那几个：id 就是原版 `StartingPerk.id`，
        /// 图标文件名也用同一个 id（放在本 mod 的 `Textures/Items/<id>.png`）。
        /// 原版取值优先级见 `StartingPerkIconLoader.GetIcon`（StartingPerkIconLoader.cs:12-33）：
        /// `perk.iconKey`（本类没有）→ **`perkIcons[perk.id]`** → `perkIcons["default"]`，
        /// 且原版这几个特质的定义里没有 `iconKey`（如 `StartingPerkList.cs:706-711`），
        /// 所以**覆盖 `perkIcons[id]` 就够了**。
        /// 时机：`perkIcons` 只在 `StartingPerkIconLoader.Start()`（:35-45）里 Clear + 灌入，
        /// 此后全仓再无写入（只有 `GetIcon` 读它），我们的 Postfix 在其之后执行 ⇒ 不会被再覆盖。
        /// </summary>
        // owner 2026-11-26 澄清（#35）：**原版「心向革命军」的图标保持原样，不再覆盖。**
        // 之前那笔（a7945a3 / 0.9.759）理解反了 —— 把原版图标换成了「原版 rev 转 180°」，
        // 正确做法是：原版保持原图，那张「原版 rev 转 180°」归**我们自己的**
        // 「革命军的影响」（dsp_revolutionary_influence，见 Textures/Items/dsp_revolutionary_influence.png）。
        // 机制本身留着（以后真要覆盖原版图标时把 id 填回来即可），当前为空数组。
        private static readonly string[] VanillaOverrideIds = { };

        internal static void Register()
        {
            if (CustomUIManager.Instance == null) return;

            var perkIcons = StartingPerkIconLoader.perkIcons;

            foreach (var id in StartingOptions.PerkIds)
            {
                var sprite = CustomUIManager.Instance.GetModSprite(Plugin.ModId, id, quiet: true);
                if (sprite == null) continue;
                perkIcons[id] = sprite;
                Registered[id] = sprite;
            }

            // 原版特质的图标覆盖（见 VanillaOverrideIds 注释）：同样的口径写进 perkIcons[<原版id>]
            foreach (var vid in VanillaOverrideIds)
            {
                var vsprite = CustomUIManager.Instance.GetModSprite(Plugin.ModId, vid, quiet: true);
                if (vsprite == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 原版特质图标覆盖：找不到 Textures/Items/" + vid + ".png");
                    continue;
                }
                perkIcons[vid] = vsprite;
                Registered[vid] = vsprite;
            }

            // 已经摆在界面上的元素顺手刷新一下（新游戏界面可能先建好了）
            var elements = Resources.FindObjectsOfTypeAll<StartingPerkElement>();
            foreach (var element in elements)
            {
                if (element == null || element.perk == null || element.icon == null) continue;
                if (Registered.TryGetValue(element.perk.id, out var sprite) && sprite != null)
                {
                    element.icon.sprite = sprite;
                }
            }

            DiagSwitch.Log(Plugin.LogTag + " trait icons registered: " + Registered.Count);
        }

        internal static void Remove()
        {
            var perkIcons = StartingPerkIconLoader.perkIcons;
            foreach (var pair in Registered)
            {
                if (perkIcons.TryGetValue(pair.Key, out var current) && current == pair.Value)
                {
                    perkIcons.Remove(pair.Key);
                }
            }
            Registered.Clear();
        }
    }

    /// <summary>原版图标加载完之后，再把我们的图标补进去。</summary>
    [HarmonyPatch(typeof(StartingPerkIconLoader), "Start")]
    internal static class StartingPerkIconLoaderStartPatch
    {
        private static void Postfix()
        {
            try
            {
                TraitIcons.Register();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " trait icon registration deferred: " + e.Message);
            }
        }
    }
}
