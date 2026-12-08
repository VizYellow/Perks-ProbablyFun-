using System;
using System.Collections.Generic;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 全局键值持久化门面（替代 `SaveFiles.IndexLoad/IndexSave`）。
    ///
    /// ⚠ 2026-12-08 真实事故：游戏更新到 VERSION 101-Rev2 / Scanner 5 后，本 mod 被整包拒绝，
    ///   原因是我们帧里调了 `SaveFiles.IndexLoad/IndexSave`，新扫描器把它判成 `files`
    ///   （「读取或写入此电脑上任意位置的文件」）。owner 决定**不声明任何权限**，
    ///   所以把存储通道改成**游戏自己的 mod 配置**（`ModConfig`）：
    ///   · 持久化发生在游戏程序集里，我们帧里没有任何 SaveFiles / System.IO 调用；
    ///   · 它本身是**全局**的（跨存档、且在新游戏界面也能读写）——
    ///     这正是「开局预设」必须的：那个界面在存档建立之前就要用。
    ///
    /// 代价（owner 已同意）：这些 key 会作为设置项出现在模组设置里，统一归到一个 section。
    /// </summary>
    internal static class Persist
    {
        /// <summary>这些内部键在设置界面里的分组名（改它要同步 12 语？不需要——这是内部名）。</summary>
        private const string Section = "内部存档（请勿手动修改）";

        private static ModConfig _cfg;
        private static bool _cfgTried;

        private static ModConfig Cfg()
        {
            if (_cfg != null) return _cfg;
            if (_cfgTried) return null;
            _cfgTried = true;
            try { _cfg = ModHelper.GetConfig(Plugin.ModId); } catch { }
            return _cfg;
        }

        private static Func<string> LabelOf(string key)
        {
            return delegate { return key; };
        }

        internal static string LoadString(string key, string def)
        {
            try
            {
                var c = Cfg();
                if (c == null) return def;
                var e = c.Define(key, def, Section, LabelOf(key));
                if (e == null || e.Value == null) return def;
                return e.Value;
            }
            catch { return def; }
        }

        internal static void SaveString(string key, string value)
        {
            try
            {
                var c = Cfg();
                if (c == null) return;
                var e = c.Define(key, "", Section, LabelOf(key));
                // ConfigEntry<T>.Value 是只读的（=> value），写入口是 Set(T)（ConfigEntry_33555319.cs）
                if (e != null) e.Set(value ?? "");
            }
            catch { }
        }

        internal static int LoadInt(string key, int def)
        {
            var s = LoadString(key, null);
            int v;
            if (s != null && int.TryParse(s, out v)) return v;
            return def;
        }

        internal static void SaveInt(string key, int value)
        {
            SaveString(key, value.ToString());
        }
    }
}
