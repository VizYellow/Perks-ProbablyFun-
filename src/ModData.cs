using System;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 存档内 mod 数据读写（带旧 ID 迁移）。
    ///
    /// 为什么要这一层：本 mod 原来的 ID 是 `deep_space_pawnshop`，和工坊里另一个
    /// mod「化学品净化器 / Chemical Purifier」(3832920196) 撞了同一个字符串 ——
    /// 游戏对同一个 mod ID 只加载一个，两位作者同时订阅就会静默丢掉一个。
    /// 所以从这一版起 ID 改成 `traits_probably_fun`（= 本 mod 的英文名
    /// "Traits: Probably Fun"），程序集与命名空间也一起改名，避免两边 DLL 同名。
    ///
    /// 改 ID 的副作用：ModHelper 的 per-save 数据是按 mod ID 分区的，老存档里
    /// 那些一次性标记（例如电商的开局奖励）会读不到 → 有重复发放的风险。
    /// 所以读取先查新 ID，没有再回落到旧 ID，并顺手把值迁到新 ID 下；
    /// 写入一律写新 ID。
    ///
    /// ⚠ 2026-12-22 审查 MD-06：所谓「有没有」只能看键在不在（ModHelper.HasModData），
    /// 不能看「值非空」。`Set(key, "")` 是工程里通用的「清空」写法（写入后键仍在、
    /// 值是空串），一旦把空串当缺失，就会继续去读旧 ID 把旧值复活。
    /// </summary>
    internal static class ModData
    {
        private const int MissingInt = int.MinValue;

        internal static int GetInt(string key, int fallback)
        {
            try
            {
                int v = ModHelper.GetModDataInt(Plugin.ModId, key, MissingInt);
                if (v != MissingInt) return v;

                int legacy = ModHelper.GetModDataInt(Plugin.LegacyModId, key, MissingInt);
                if (legacy != MissingInt)
                {
                    try { ModHelper.SetModDataInt(Plugin.ModId, key, legacy); } catch { }
                    return legacy;
                }
                return fallback;
            }
            catch { return fallback; }
        }

        internal static void SetInt(string key, int value)
        {
            try { ModHelper.SetModDataInt(Plugin.ModId, key, value); } catch { }
        }

        /// <summary>
        /// 布尔只用在「一次性做过没有」这类标记上，所以回落方向只能是 false → true：
        /// 新 ID 读到 false 时再看旧 ID，旧 ID 是 true 就迁移过来。
        /// </summary>
        internal static bool GetBool(string key, bool fallback)
        {
            try
            {
                // ⚠ 2026-12-21 审查 P2-1：必须先区分「新 ID 没写过这个键」和「新 ID 明确写了 false」。
                //   旧写法新 ID 读到 false 就回落旧 ID，旧 ID 为 true 时会把 false 翻回 true →
                //   SetBool(false) 永远清不掉（如 Tokyo3 的 rent_scaled）。新 ID 存在这个键就以新值为准。
                if (ModHelper.HasModData(Plugin.ModId, key))
                    return ModHelper.GetModDataBool(Plugin.ModId, key, false);

                bool legacy = ModHelper.GetModDataBool(Plugin.LegacyModId, key, false);
                if (legacy)
                {
                    try { ModHelper.SetModDataBool(Plugin.ModId, key, true); } catch { }
                    return true;
                }
                return fallback;
            }
            catch { return fallback; }
        }

        internal static void SetBool(string key, bool value)
        {
            try { ModHelper.SetModDataBool(Plugin.ModId, key, value); } catch { }
        }

        /// <summary>
        /// 读字符串。空串是合法值：`Set(key, "")` 就是「清空这个键」的语义。
        ///
        /// ⚠ 2026-12-22 审查 MD-06：旧写法是「值非空才算写过」，于是 `Set(key, "")`
        /// 清空后仍然回落旧 ID，旧 ID 里留着改 ID 前的旧值就把键复活了
        /// （如 Presbyopia 只自愈一次的 ortho 基线、SummonAnytime 的挂起召唤）。
        /// 现在判定存在与否一律用 HasModData：键在新 ID 下存在就以新 ID 为准，
        /// 值为空串 → 说明被主动清空，直接返回调用方的 fallback，绝不回落 legacy。
        /// </summary>
        internal static string Get(string key, string fallback)
        {
            try
            {
                if (ModHelper.HasModData(Plugin.ModId, key))
                {
                    string v = ModHelper.GetModData(Plugin.ModId, key, null);
                    return string.IsNullOrEmpty(v) ? fallback : v;
                }

                // 只有新 ID 真的没这个键，才回落到旧 ID 并把值迁过来。
                string legacy = ModHelper.GetModData(Plugin.LegacyModId, key, null);
                if (!string.IsNullOrEmpty(legacy))
                {
                    try { ModHelper.SetModData(Plugin.ModId, key, legacy); } catch { }
                    return legacy;
                }
                return fallback;
            }
            catch { return fallback; }
        }

        internal static void Set(string key, string value)
        {
            try { ModHelper.SetModData(Plugin.ModId, key, value); } catch { }
        }
    }
}
