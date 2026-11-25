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

            Debug.Log(Plugin.LogTag + " trait icons registered: " + Registered.Count);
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
