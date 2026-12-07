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

        /// <summary>门控入口：诊断模式开着才真正打日志。散落的诊断 Debug.Log 一律改调这个。
        /// ⚠ 2026-12-07 全库降噪（调用点 293 → 1176）后改为**直接读 `_enabled` 字段**，不再走
        ///   `Enabled` 属性。原因：属性每次都会 `Init()`，而 `Init()` 一旦被**早于 Plugin.OnEnable**
        ///   的某个调用触发（补丁体 / 静态构造链里），就会把 `_init` 置真、真正的注册被跳过 ⇒
        ///   设置项永久缺失。改成裸字段读没有这个时序依赖：OnEnable 之前一律 false（=静默），
        ///   与「默认关」的语义一致。</summary>
        internal static void Log(string message)
        {
            if (!_enabled) return;
            try { Debug.Log(Plugin.LogTag + " " + message); } catch { }
        }

        /// <summary>
        /// 预期内的 WARN 门控（2026-12-07 owner「有些没必要的东西就不用 log 了」）：
        /// 这类警告（第三方 mod 没装 / 找不到入口下次再试 / 幂等跳过 / 已拉黑不再重试 /
        /// 存档未就绪…）在正常玩家那里只是噪音，还要付磁盘写入成本。
        /// 默认**完全不打**；诊断模式开启时降级成 Debug.Log（不污染 WARN 语义）。
        /// ⚠ 真异常（catch (Exception e) 里的 LogWarning）**不走这里**，必须保持原样。
        /// </summary>
        internal static void Warn(string message)
        {
            if (!_enabled) return;   // 同 Log：裸字段读，避免早期调用把 Init 提前消费掉
            try { Debug.Log(Plugin.LogTag + " (诊断)" + message); } catch { }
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
                    DiagSwitch.Warn(Plugin.LogTag + " 诊断模式：拿不到 mod 配置对象，固定关闭");
                    return;
                }
                _entry = cfg.Define(
                    Key,
                    false,
                    "诊断",
                    () => Txt.Get("dsp_option_diag_mode"),
                    () => Txt.Get("dsp_option_diag_mode_tooltip"));
                _enabled = _entry.Value;
                _entry.OnChanged += OnChanged;
                DiagSwitch.Log(Plugin.LogTag + " 诊断模式：设置项已注册（当前=" + (_enabled ? "开" : "关") + "）");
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
                if (on)
                {
                    string ver = Plugin.Manifest != null ? Plugin.Manifest.ModVersion : "?";
                    Debug.Log(Plugin.LogTag + " 诊断模式已开启 v" + ver);
                }
                else
                {
                    Debug.Log(Plugin.LogTag + " 诊断模式已关闭（此后只输出关键 WARN/ERROR）");
                }
            }
            catch { }
        }

        /// <summary>每次读档/开局时打一次横幅（要求④：勾上时日志开头有一行带版本号）。只打一次，避免刷屏。</summary>
        internal static void AnnounceOnce(string where)
        {
            if (_announced) return;
            _announced = true;
            if (!Enabled) return;
            try
            {
                string ver = Plugin.Manifest != null ? Plugin.Manifest.ModVersion : "?";
                Debug.Log(Plugin.LogTag + " 诊断模式已开启 v" + ver + "（" + where + "）");
            }
            catch { }
        }
    }
}
