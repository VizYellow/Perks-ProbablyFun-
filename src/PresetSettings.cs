using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>槽号显示成哪种数字（owner 2026-11-16：「槽 x 改为罗马数字，设置中可以改为阿拉伯数字」）。</summary>
    internal enum PresetNumeral
    {
        Roman = 0,
        Arabic = 1,
    }

    /// <summary>
    /// 开局预设的设置项：走游戏自己的 mod 配置系统（`ModHelper.GetConfig` → `ModConfig.DefineEnum`），
    /// 玩家在游戏的「mod 设置」里就能切换，不需要我们自建设置界面。
    /// </summary>
    internal static class PresetSettings
    {
        private static bool _init;
        private static ConfigEntry<PresetNumeral> _entry;

        internal static void Init()
        {
            if (_init) return;
            _init = true;
            try
            {
                var cfg = ModHelper.GetConfig(Plugin.ModId);
                if (cfg == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 开局预设：拿不到 mod 配置对象，槽号固定用罗马数字");
                    return;
                }
                _entry = cfg.DefineEnum(
                    "dsp_preset_numerals",
                    PresetNumeral.Roman,
                    "开局预设",
                    () => Txt.Get("dsp_preset_numeral_label"),
                    () => Txt.Get("dsp_preset_numeral_tooltip"));
                DiagSwitch.Log(Plugin.LogTag + " 开局预设：设置项已注册（槽号数字 = " + Mode + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 开局预设：注册设置项失败 " + e.Message);
            }
        }

        internal static PresetNumeral Mode
        {
            get
            {
                try { if (_entry != null) return _entry.Value; } catch { }
                return PresetNumeral.Roman;
            }
        }

        /// <summary>某个槽号要显示成什么（1 → I / 1）。</summary>
        internal static string SlotNumber(int slot)
        {
            return Mode == PresetNumeral.Arabic ? slot.ToString() : ToRoman(slot);
        }

        /// <summary>1..50 的罗马数字（设置里只有这两档，不需要 1000 以上）。</summary>
        internal static string ToRoman(int n)
        {
            if (n <= 0) return n.ToString();
            if (n >= 4000) return n.ToString();
            var vals = new[] { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            var syms = new[] { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            var sb = new System.Text.StringBuilder();
            int rest = n;
            for (int i = 0; i < vals.Length && rest > 0; i++)
            {
                while (rest >= vals[i]) { sb.Append(syms[i]); rest -= vals[i]; }
            }
            return sb.ToString();
        }
    }
}
