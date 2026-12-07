using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 前地质学家（0，绿）：你可以尝一口任意容器内的物质来判断其成分。
    /// （消耗 50ml 对应物质，效果和化学成分检测器完全一致）
    ///
    /// 原版口径（已反编译核实）：
    ///   · 化学检测器的面板 = `ChemScannerUIManager.Instance.Open(scanner, water)`，
    ///     它其实**只用到第二个参数**（scanner 参数没用），所以不需要手里有检测器，
    ///     直接传 null 打开就是一模一样的面板（RefreshChemMode 走 `CHEM_ITEM_TAG` 分支）。
    ///   · 取走液体 = `WaterHelper.RemoveMl(container, volumeInMl)`。
    ///
    /// 交互：右键菜单里多一行「尝一口」，只在液体容器上出现。
    /// </summary>
    internal static class FormerGeologist
    {
        /// <summary>一口的量（ml）。</summary>
        internal const int SipMl = 50;

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkFormerGeologist);

        // 右键菜单那一行（由 SharedCigarette 的菜单扩容负责挂上去）
        internal static RichTextElement SipButton;
        internal const string SipButtonName = "nodeButtonSipSample";
        internal const string ButtonTextKey = "dsp_former_geologist_menu";

        internal static bool CanSip(GameItem item)
        {
            if (!Active || item == null) return false;
            try
            {
                // ⚠ 2026-11-27 owner 拍板（问题清单 #21）：**「尝一口」不能喝别人的东西**。
                //   以前这里只判「是液体容器 / 化学品」，没有任何归属判定 ⇒ 能喝店员/顾客的容器、
                //   甚至把对方喝成空瓶。口径照 `SharedCigarette.CanShare`（SharedCigarette.cs:144-149）：
                //   只允许对自己**拥有**的东西生效。
                if (!GeneralHelper.IsItemOwned(item)) return false;
                // 只对"装着液体"的容器开放
                if (item.IsTag("LIQUID_CONTAINER_TAG")) return true;
                return item.IsTag("CHEM_ITEM_TAG");
            }
            catch { return false; }
        }

        internal static void SipFromMenu(GameItem item)
        {
            if (!CanSip(item)) return;
            try
            {
                int before = GetMl(item);
                if (before < SipMl)
                {
                    StoreUIManager.Instance?.Notify(Txt.Get("dsp_former_geologist_too_little"));
                    return;
                }

                WaterHelper.RemoveMl(item, SipMl);

                var scanner = ChemScannerUIManager.Instance;
                if (scanner == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 前地质学家：化学检测器面板还没初始化");
                    return;
                }
                scanner.Open(null, item);

                DiagSwitch.Log(Plugin.LogTag + " 前地质学家：尝了一口 " + item.identifier
                          + "（" + before + "ml → " + GetMl(item) + "ml），显示成分分析");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 前地质学家：尝一口失败 " + e.Message);
            }
        }

        private static int GetMl(GameItem item)
        {
            try
            {
                return WaterHelper.GetTotalVolume(item);
            }
            catch { return 0; }
        }
    }
}

