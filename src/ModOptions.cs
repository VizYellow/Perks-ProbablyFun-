using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 本 mod 的设置项（owner 2026-11-13：「设置页面要有一个选项启用和关闭 UI 放大」）。
    ///
    /// 走游戏官方的选项注册表：`ModHelper.AddGameOptionToggle(modId, sectionId, optionId, …)` →
    /// `GameOptionRegistry` → 设置页自动出现这一条（我们挂在原版「显示 / Display」分区下）。
    /// 值存**全局**索引（`SaveFiles.IndexSave`），跨存档生效。
    /// </summary>
    internal static class ModOptions
    {
        internal const string UiScaleOptionId = "ui_scale";
        internal const string UiScalePercentOptionId = "ui_scale_percent";
        private const string StoreKey = "dsp_ui_scale_enabled";
        private const string StorePercentKey = "dsp_ui_scale_percent";

        private static bool _loaded;
        private static bool _uiScale = false;
        private static int _uiScalePercent = 115;

        /// <summary>界面放大是否启用（默认关，2026-11-29 owner 拍板）。</summary>
        internal static bool UIScaleEnabled
        {
            get { EnsureLoaded(); return _uiScale; }
        }

        /// <summary>放大百分比（100~150，默认 115）。</summary>
        internal static int UIScalePercent
        {
            get { EnsureLoaded(); return _uiScalePercent; }
        }

        /// <summary>实际用的缩放倍数（关掉时恒为 1）。</summary>
        internal static float UIScaleFactor
        {
            get
            {
                EnsureLoaded();
                if (!_uiScale) return 1f;
                int p = _uiScalePercent;
                if (p < 100) p = 100;
                if (p > 150) p = 150;
                return p / 100f;
            }
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string v = Persist.LoadString(StoreKey, "0");
                _uiScale = v != "0";
            }
            catch { _uiScale = false; }
            try
            {
                string p = Persist.LoadString(StorePercentKey, "115");
                int n;
                if (int.TryParse(p, out n)) _uiScalePercent = Mathf.Clamp(n, 100, 150);
            }
            catch { _uiScalePercent = 115; }
        }

        private static void SetUIScale(bool on)
        {
            EnsureLoaded();
            _uiScale = on;
            try { Persist.SaveString(StoreKey, on ? "1" : "0"); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 设置：界面放大 = " + (on ? "开" : "关"));
            try { PerkUIScale.Reapply(); } catch { }
        }

        private static void SetUIScalePercent(float pct)
        {
            EnsureLoaded();
            int n = Mathf.Clamp(Mathf.RoundToInt(pct), 100, 150);
            _uiScalePercent = n;
            try { Persist.SaveString(StorePercentKey, n.ToString()); } catch { }
            DiagSwitch.Log(Plugin.LogTag + " 设置：放大百分比 = " + n + "%");
            try { PerkUIScale.Reapply(); } catch { }
        }

        internal static void Register()
        {
            EnsureLoaded();
            try
            {
                ModHelper.AddGameOptionToggle(
                    Plugin.ModId,
                    GameOptionRegistry.SECTION_DISPLAY,
                    UiScaleOptionId,
                    delegate { return Text("dsp_option_ui_scale", "界面放大"); },
                    delegate { return UIScaleEnabled; },
                    SetUIScale,
                    delegate { return Text("dsp_option_ui_scale_tooltip", "放大选特质 / 选专精界面（+15%）。关掉就是原版大小。"); });

                ModHelper.AddGameOptionSlider(
                    Plugin.ModId,
                    GameOptionRegistry.SECTION_DISPLAY,
                    UiScalePercentOptionId,
                    delegate { return Text("dsp_option_ui_scale_percent", "放大百分比"); },
                    delegate { return UIScalePercent; },
                    delegate (float v) { SetUIScalePercent(v); },
                    100f, 150f, true,
                    delegate { return Text("dsp_option_ui_scale_percent_tooltip", "界面放大百分比（100% = 原版大小）。"); },
                    delegate (float v) { return Mathf.RoundToInt(v) + "%"; });

                // 玩家 hokaho2000（工坊 2026-11-27）：选了「百万大军」会跳出卖 AI 模组的商人（梵妮莎），
                // 想要一个关掉她的选项。写 SaveFiles 索引 `dsp_vanessa_off`（1=不要她来 / 0=正常）。
                //
                // ⚠ 2026-12-01 #93（玩家 Roy：「勾选了不要凡妮莎还是一直出现」）——
                //   这里以前**语义是反的**：标签写「不要梵妮莎」，但
                //     · get  = `!Vanessa.Suppressed()`  ⇒ 开关显示「开」= **她照常来**
                //     · set  = `on ? "0" : "1"`        ⇒ 勾上存 0（正常）
                //   于是玩家把「不要梵妮莎」勾上，她偏偏继续上门 —— 和标签字面意思完全相反。
                //   现在改成与标签 / 与索引含义（1=不要她来）一致：
                //     · get  = `Vanessa.Suppressed()`   ⇒ 勾上 = 已抑制
                //     · set  = `on ? "1" : "0"`         ⇒ 勾上存 1
                // 注意：老存档里如果玩家勾过这个开关，含义会跟着翻正（原来勾=要她，现在勾=不要她），
                //       这正是玩家想要的语义，不需要迁移。
                ModHelper.AddGameOptionToggle(
                    Plugin.ModId,
                    GameOptionRegistry.SECTION_DISPLAY,
                    Vanessa.OffKey,
                    delegate { return Text("dsp_option_vanessa_off", "不要梵妮莎（AI 模组商人）"); },
                    delegate { return Vanessa.Suppressed(); },
                    delegate (bool on)
                    {
                        try { Persist.SaveString(Vanessa.OffKey, on ? "1" : "0"); } catch { }
                        DiagSwitch.Log(Plugin.LogTag + " 设置：不要梵妮莎 = " + (on ? "开（她不再上门）" : "关（正常上门）"));
                    },
                    delegate { return Text("dsp_option_vanessa_off_tooltip", "开启=这位卖 AI 模组的商人不再上门；关闭=「百万大军」照常会来她。特质本身的改造人翻倍等效果不受影响。"); });

                // 2026-12-04（工坊玩家「粉红战车」）：成龙的电话响铃被固定成 7 秒（比原版 1~5 秒长），
                // 给一个开关让它回到原版长度。索引 `dsp_jackie_ring_len`：1=原版长度 / 0=默认（7 秒，更长）。
                ModHelper.AddGameOptionToggle(
                    Plugin.ModId,
                    GameOptionRegistry.SECTION_DISPLAY,
                    Jackie.RingLenKey,
                    delegate { return Text("dsp_option_jackie_ring_len", "成龙：电话响铃用原版长度"); },
                    delegate { return Jackie.UseVanillaRingLength(); },
                    delegate (bool on)
                    {
                        try { Persist.SaveString(Jackie.RingLenKey, on ? "1" : "0"); } catch { }
                        Jackie.ResetRingLenCache();   // 立即生效（StartCalling 每次重读开关）
                        DiagSwitch.Log(Plugin.LogTag + " 设置：成龙响铃长度 = " + (on ? "原版（1~5 秒随机）" : "默认（7 秒固定）"));
                    },
            delegate { return Text("dsp_option_jackie_ring_len_tooltip", "开启=响铃时长回到原版的 1~5 秒随机（铃声旋律不变）；关闭=默认的 7 秒固定响铃。只影响有「成龙」特质时的电话铃声。"); });

            // 2026-12-22 玩家反馈（29121821 / 猪皮 / farmerdark25 / 粉红战车）：无人机的自动拾荒
            // 节奏没法调、还会自己反复触发。索引 `dsp_scav_drone_auto`（1=开/0=关）与
            // `dsp_scav_drone_interval`（1~30 秒）。
            ModHelper.AddGameOptionToggle(
                Plugin.ModId,
                GameOptionRegistry.SECTION_DISPLAY,
                ScavDrone.AutoOnKey,
                delegate { return Text("dsp_option_scav_drone_auto", "拾荒无人机：自动拾荒"); },
                delegate { return ScavDrone.AutoOn; },
                delegate (bool on) { ScavDrone.SetAutoOn(on); },
                delegate { return Text("dsp_option_scav_drone_auto_tooltip", "开启=在垃圾倾倒场按下面的间隔自动拾荒并压块，压好的块直接放手上；关闭=无人机完全不动（压块也不做）。"); });

            ModHelper.AddGameOptionSlider(
                Plugin.ModId,
                GameOptionRegistry.SECTION_DISPLAY,
                ScavDrone.IntervalKey,
                delegate { return Text("dsp_option_scav_drone_interval", "拾荒无人机间隔（秒）"); },
                delegate { return ScavDrone.Interval; },
                delegate (float v) { ScavDrone.SetInterval(v); },
                1f, 30f, true,
                delegate { return Text("dsp_option_scav_drone_interval_tooltip", "自动拾荒的间隔秒数（1~30，默认 5）。间隔太短会频繁触发，消耗拾荒次数。"); },
                delegate (float v) { return Mathf.RoundToInt(v) + "s"; });

            // 2026-12-29 owner（玩家「大壮」反馈）：配给站分站送货员卖的水权重太高（400 块几乎全是优质水），
            //   给一个 0~100% 的「水的权重」滑条：水条目按价值加权后 × 这个百分比，默认 30%；0% = 完全不抽水。
            ModHelper.AddGameOptionSlider(
                Plugin.ModId,
                GameOptionRegistry.SECTION_DISPLAY,
                RationBranch.WaterWeightKey,
                delegate { return Text("dsp_option_ration_water_weight", "配给站分站：水的权重"); },
                delegate { return RationBranch.WaterWeightPercent; },
                delegate (float v) { RationBranch.SetWaterWeightPercent(v); },
                0f, 100f, true,
                delegate { return Text("dsp_option_ration_water_weight_tooltip", "配给站分站送货员给的食物里，水的抽取权重（0~100%，默认 30%）。越低水越少、食物越多；0% = 不抽水。"); },
                delegate (float v) { return Mathf.RoundToInt(v) + "%"; });

        }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 设置：注册开关失败 " + e.Message);
            }
        }

        private static string Text(string key, string fallback)
        {
            string s = null;
            try { s = Txt.Get(key); } catch { }
            return (string.IsNullOrEmpty(s) || s == key) ? fallback : s;
        }
    }
}
