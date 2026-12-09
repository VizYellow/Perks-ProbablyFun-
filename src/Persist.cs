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
    ///
    /// ⚠⚠ 2026-12-08 第二次事故（玩家「存储的预设突然间恢复出场设置了」）——
    ///   换成 `ModConfig` 之后有**三个**必须在这里兜住的性质，之前都没有：
    ///
    ///   ① **读失败 = 空**。以前 `Cfg()` 一旦某次 `ModHelper.GetConfig` 拿不到配置
    ///      （mod 还没登记完 / 目录还没建 / 抛异常），就把 `_cfgTried` 置真并**整局永久**返回 null
    ///      ⇒ 那一局所有预设都读成空 ⇒ 上层（`PerkPresets.EnsureDefaults`）以为「从来没存过」，
    ///      于是把**内置示例**写进去 = 玩家看到的「恢复出场设置」。现在：
    ///      · 失败可重试（不再永久锁死）；
    ///      · 新增 <see cref="Available"/> —— 调用方**必须先问一句**「存储到底通不通」，
    ///        不通就**一律不写**（见 PerkPresets.EnsureDefaults 的第一道闸）。
    ///
    ///   ② **「重置」会把玩家数据写成空**。设置页的「重置」按钮把 `ConfigEntry.BoxedDefault`
    ///      写回控件，「应用」再落盘（ModConfigWindow.cs:241-254 → :200-239）。
    ///      我们以前每个键都用**调用方给的空默认值**注册（`LoadString(key, null)` ⇒ Default=""），
    ///      ⇒ 一次「重置 + 应用」就把 50 个槽全清成「出厂」。
    ///      现在：注册时如果**盘上已经有值**，就把默认值改成**那个已有的值**（Default = 当前值），
    ///      「重置」最多把值写回原样，不可能清空玩家数据。
    ///
    ///   ③ **重复 Define 会换掉 entry**。以前每次读写都重新 `Define` 一遍，盘上的值虽然会被
    ///      `ModConfig.Register` 重新读进来，但 entry 对象被换掉、Default 被重置成空。
    ///      现在按键缓存 entry，一个键整局只注册一次（除非是上面 ② 那种需要改默认值的情况）。
    ///
    /// 另外：`ConfigEntry&lt;T&gt;.Value` 是只读的（=> value），写入口是 `Set(T)`（ConfigEntry_33555319.cs）。
    /// </summary>
    internal static class Persist
    {
        /// <summary>这些内部键在设置界面里的分组名（改它要同步 12 语？不需要——这是内部名）。</summary>
        private const string Section = "内部存档（请勿手动修改）";

        /// <summary>配置对象拿不到时最多再试几次（每次调用都会重试，但设一个上限避免热路径反复抛异常）。</summary>
        private const int MaxCfgAttempts = 8;

        private static ModConfig _cfg;
        private static int _cfgAttempts;

        /// <summary>键 → 已注册的配置项。整局复用，避免重复 Define 把默认值/entry 换掉。</summary>
        private static readonly Dictionary<string, ConfigEntry<string>> Entries =
            new Dictionary<string, ConfigEntry<string>>();

        private static ModConfig Cfg()
        {
            if (_cfg != null) return _cfg;
            // ⚠ 这里是 ①：**不**永久锁死。以前这里 `_cfgTried = true` 之后就永远返回 null，
            //   一次早期失败 = 整局所有预设读成空 = 触发「恢复出厂」。
            if (_cfgAttempts >= MaxCfgAttempts) return null;
            _cfgAttempts++;
            try { _cfg = ModHelper.GetConfig(Plugin.ModId); } catch { }
            return _cfg;
        }

        /// <summary>
        /// 存储通道当前是否可用。
        /// ⚠ **任何「读不到就当空、然后把空/出厂值写回去」的代码都必须先问这一句**
        ///   （2026-12-08 预设恢复出厂事故的第一道闸）。
        /// </summary>
        internal static bool Available
        {
            get
            {
                try { return Cfg() != null; }
                catch { return false; }
            }
        }

        private static Func<string> LabelOf(string key)
        {
            return delegate { return key; };
        }

        /// <summary>
        /// 取（必要时注册）某个键的配置项。
        ///
        /// <paramref name="defaultValue"/> 只在**第一次注册**时起作用：
        /// 之后它就成为设置页「重置」要写回的值。所以调用方给空默认值时，
        /// 这里会看盘上是否已有值 —— 有的话就把默认值改成**那个已有的值**（事故 ②）。
        /// </summary>
        private static ConfigEntry<string> Entry(string key, string defaultValue)
        {
            if (string.IsNullOrEmpty(key)) return null;

            ConfigEntry<string> cached;
            if (Entries.TryGetValue(key, out cached) && cached != null) return cached;

            var c = Cfg();
            if (c == null) return null;

            ConfigEntry<string> e = null;
            try { e = c.Define(key, defaultValue ?? "", Section, LabelOf(key)); }
            catch { }
            if (e == null) return null;

            // 事故 ②：盘上已有值、但默认值是空 ⇒ 把默认值改成正读到的值。
            // 代价是 ModConfig 会打一行「defined twice」warning；只在这种情况下打，
            // 而且这一行换掉的是「一次重置清空 50 个槽」的风险，值。
            try
            {
                if (e.Default == null || e.Default.Length == 0)
                {
                    string stored = e.Value;
                    if (!string.IsNullOrEmpty(stored))
                    {
                        var again = c.Define(key, stored, Section, LabelOf(key));
                        if (again != null) e = again;
                    }
                }
            }
            catch { }

            Entries[key] = e;
            return e;
        }

        internal static string LoadString(string key, string def)
        {
            try
            {
                var e = Entry(key, def);
                if (e == null) return def;
                string v = e.Value;
                return v == null ? def : v;
            }
            catch { return def; }
        }

        internal static void SaveString(string key, string value)
        {
            try
            {
                var e = Entry(key, value);
                if (e == null) return;
                // ConfigEntry<T>.Value 是只读的（=> value），写入口是 Set(T)（ConfigEntry_33555319.cs）
                // Set 内部：值没变就**不落盘**（ApplyValue 返回 false ⇒ 不 Save），所以重复写无成本。
                e.Set(value ?? "");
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
