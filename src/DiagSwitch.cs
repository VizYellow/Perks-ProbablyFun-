using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 诊断模式总开关（owner 2026-11-29 派单）。
    ///
    /// 背景：这条 mod 里散落着大量排障用的详细日志（「随叫随到：」「心灵重编程器：」「千千静听：」
    /// 「自建槽位诊断」「红框扫描」「水培入口探针」「囤货居奇诊断」…），正常玩家日志里全是噪音。
    /// 现在集中一个开关：默认关，关掉时只有关键 ERROR/WARN（所有 Debug.LogWarning 不受影响），
    /// 勾上才输出详细诊断（Debug.Log 走这里门控）。
    ///
    /// 落点：游戏自己的 mod 配置系统 `ModHelper.GetConfig(modId).Define(key, false, …)`，
    /// 复选框出现在游戏的「mod 设置」里；`ConfigEntry&lt;bool&gt;.OnChanged` 事件在改设置的**当下**
    /// 触发（ConfigEntry_33555319.cs:58-75），所以即时生效、不用重启。
    /// 值落盘在 `persistentDataPath/ModConfigs/traits_probably_fun.json`，跨存档、全局一份。
    /// </summary>
    internal static class DiagSwitch
    {
        /// <summary>配置键（落盘文件里的 key）。</summary>
        internal const string Key = "dsp_diag_mode";

        private static bool _init;
        private static ConfigEntry<bool> _entry;
        private static bool _enabled;
        private static bool _announced;

        /// <summary>诊断模式是否开启（默认关）。任何时候读都先确保已从配置加载。</summary>
        internal static bool Enabled
        {
            get
            {
                Init();
                return _enabled;
            }
        }

        /// <summary>门控入口：诊断模式开着才真正打日志。散落的诊断 Debug.Log 一律改调这个。</summary>
        internal static void Log(string message)
        {
            if (!Enabled) return;
            try { Debug.Log(Plugin.LogTag + " " + message); } catch { }
        }

        /// <summary>注册设置项（Plugin.OnEnable 里调一次，幂等）。</summary>
        internal static void Init()
        {
            if (_init) return;
            _init = true;
            try
            {
                var cfg = ModHelper.GetConfig(Plugin.ModId);
                if (cfg == null)
                {
                    Debug.LogWarning(Plugin.LogTag + " 诊断模式：拿不到 mod 配置对象，固定关闭");
                    return;
                }
                // ⚠ section 是**立即求值**的（ModConfig.Define 的 string 参数，不是 Func<string>），
                //   而 ModConfigWindow 拿 section 原文当小标题显示 —— 所以这里不能写 `Txt.Get(...)`：
                //   OnEnable 时本地化未必就绪，一旦取不到就会把 key 烤进分区名，之后再也变不回来。
                //   沿用 `PresetSettings` 的既有约定：分区名用固定中文串。
                //   （如需本地化，要在 ModConfig 支持 Func<string> 分区名之后再做，别在这里硬改。）
                _entry = cfg.Define(
                    Key,
                    false,
                    "诊断",
                    () => Txt.Get("dsp_option_diag_mode"),
                    () => Txt.Get("dsp_option_diag_mode_tooltip"));
                _enabled = _entry.Value;
                _entry.OnChanged += OnChanged;
                Debug.Log(Plugin.LogTag + " 诊断模式：设置项已注册（当前=" + (_enabled ? "开" : "关") + "）");
                // 要求④：勾上时「日志开头」就要有一行带版本号的横幅（玩家直接截日志开头即可对版本）
                AnnounceOnce("启用");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 诊断模式：注册设置项失败 " + e.Message);
            }
        }

        /// <summary>改设置即时生效：翻开关立刻更新缓存，并打一行开关状态（勾上时带版本号横幅）。</summary>
        private static void OnChanged(bool on)
        {
            _enabled = on;
            try
            {
                // 重新勾上时也允许再打一次横幅（玩家可能刚清过日志再复现）
                _announced = false;
                if (on)
                {
                    Debug.Log(Plugin.LogTag + " 诊断模式已开启 v" + Version);
                }
                else
                {
                    _announced = true;   // 关着的时候 AnnounceOnce 没必要再判定
                    Debug.Log(Plugin.LogTag + " 诊断模式已关闭（此后只输出关键 WARN/ERROR）");
                }
            }
            catch { }
        }

        /// <summary>DLL 里的版本串，拿不到就用 manifest 的。</summary>
        private static string Version
        {
            get
            {
                try
                {
                    if (Plugin.Manifest != null && !string.IsNullOrEmpty(Plugin.Manifest.ModVersion))
                        return Plugin.Manifest.ModVersion;
                }
                catch { }
                return "?";
            }
        }

        /// <summary>
        /// 打一次横幅：`[DSP] 诊断模式已开启 vX.Y.Z（读档）`（要求④：勾上时日志开头有一行带版本号，
        /// 玩家报 bug 时截日志开头就能对齐版本）。
        ///
        /// 触发点：①Init（模组加载那一刻，即日志最开头）②每次读档（HandleGameLoaded）。
        /// ⚠ 2026-11-29 审计修：原实现 `_announced` 是**每进程只置一次**，而玩家一次会话里会
        /// 反复读档/换档 —— 第二个档起就再也看不到横幅，「日志开头有版本行」这条要求落空。
        /// 现在由 `ResetAnnounce()` 在每次读档前复位，保证**每个档都能看到一次**。
        /// 开门（每天一次）**不**复位，否则会变成每天刷一行。
        /// </summary>
        internal static void AnnounceOnce(string where)
        {
            if (!Enabled) return;
            if (_announced) return;
            _announced = true;
            try
            {
                Debug.Log(Plugin.LogTag + " 诊断模式已开启 v" + Version + "（" + where + "）");
            }
            catch { }
        }

        /// <summary>读档前复位「已打过横幅」标记，让每一档读档后都还能看到版本行（见 AnnounceOnce）。</summary>
        internal static void ResetAnnounce()
        {
            _announced = false;
        }
    }
}
