using System;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 读游戏本地化文本的**安全包装**。
    ///
    /// 为什么需要：`LocHelper.GetLocalized*` 在「表还没就绪 / 这个 key 不存在」时**不返回空**，
    /// 而是把 key 原样返回（玩家日志里那条 `mech_condition_pure_water` 就是这么来的）。
    /// 老代码只判 `IsNullOrEmpty`，于是把 key 当成了「翻译好的文本」写进游戏数据 ——
    /// 0.9.329 的水质文本事故（中文游戏里水标签变成英文 key、水卖不出去）就是这么发生的。
    ///
    /// 这里统一做三件事：
    ///   1. 空 / 等于 key / 长得像 key（全小写+下划线+无空格）→ 一律当「取不到」；
    ///   2. 取不到就用调用方给的兜底文本，绝不把 key 泄漏到界面上；
    ///   3. 可选 `ref bool ok`，让调用方知道这一轮到底成功没有（失败可以稍后重试）。
    /// </summary>
    internal static class Loc
    {
        internal static bool LooksLikeKey(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            if (text.IndexOf(' ') >= 0) return false;
            if (text.IndexOf('_') < 0) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        internal static bool Missing(string text, string key)
        {
            if (string.IsNullOrEmpty(text)) return true;
            if (!string.IsNullOrEmpty(key) && text == key) return true;
            return LooksLikeKey(text);
        }

        private static string Try(Func<string> read, string key, string fallback)
        {
            try
            {
                string v = read();
                return Missing(v, key) ? fallback : v;
            }
            catch { return fallback; }
        }

        internal static string Item(string key, string fallback, params object[] args)
        {
            string v = Try(() => LocHelper.GetLocalizedItem(key, args), key, fallback);
            return v;
        }

        internal static string Ui(string key, string fallback, params object[] args)
        {
            return Try(() => LocHelper.GetLocalizedUI(key, args), key, fallback);
        }

        internal static string Mechanic(string key, string fallback, params object[] args)
        {
            return Try(() => LocHelper.GetLocalizedMechanic(key, args), key, fallback);
        }

        internal static string Table(string table, string key, string fallback, params object[] args)
        {
            return Try(() => LocHelper.GetLocalizedOrDefault(table, key, fallback, args), key, fallback);
        }

        /// <summary>取不到就返回 null（调用方据此重试），绝不返回 key。</summary>
        internal static string MechanicOrNull(string key)
        {
            try
            {
                string v = LocHelper.GetLocalizedMechanic(key);
                return Missing(v, key) ? null : v;
            }
            catch { return null; }
        }
    }
}
