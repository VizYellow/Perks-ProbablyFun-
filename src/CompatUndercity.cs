using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 墙洞扩建 / 肖申克的救赎 ×《下城区的救赎 / Undercity Redemption》(workshop 3831594948)
    /// 兼容。
    ///
    /// 对面那套（反编译 UndercityRedemption.dll 0.4.5 核实）把壁纸后的破洞整个换成了自己的
    /// 容器物品 `undercity_redemption.wallpaper_cache`：
    ///   · 网格固定 **6 宽 × 8 高**，但只有 `CacheLayout.BuildMask(容量)` 打开的那几格可用；
    ///   · 容量存在标签 `undercity_redemption.capacity`（初始 4、上限 48）；
    ///   · 扩容走 `CacheContainer.ApplyProgress(item, capacity, day)`（同时重算 mask 与 last day）；
    ///   · 原版那个 `EmporiumEntry.hiddenElement` 的 4×4 网格已经不是它用的那套。
    ///
    /// 所以装了它以后：
    ///   · **不能再** `hiddenElement.SetShape(4,4)` —— 会把 6×8 的布局打乱，对方的 mask 也会错位；
    ///   · 我们要的效果改成「把 cache 容量设成 16 格」（= 4×4 的格数），并跳过原版墙洞的贴图放大；
    ///   · 肖申克额外的「算作展示柜」那部分仍然照旧（它走 ShowcaseHelper / ContrabandHelper，
    ///     跟容器容量无关）。
    ///
    /// 对方那套的 cache 是在场景启动时创建的，我们的时机可能更早 → 找不到就静默等下一次
    /// （开门 / 读档 / 新开局都会再调一次，幂等）。
    /// </summary>
    internal static class CompatUndercity
    {
        internal const string CacheItemId = "undercity_redemption.wallpaper_cache";
        private const string CapacityTag = "undercity_redemption.capacity";

        /// <summary>4×4 的格数：设计稿「墙洞的大小变为 4×4」。</summary>
        internal const int HoleCells = 16;

        private static bool _probed;
        private static bool _present;
        private static int _warnedMissingCache;

        /// <summary>对面 mod 在不在（只看类型存不存在，不引用它的程序集）。</summary>
        internal static bool Present()
        {
            if (_probed) return _present;
            _probed = true;
            try
            {
                _present = AccessTools.TypeByName("UndercityRedemption.CacheContainer") != null;
                if (_present) DiagSwitch.Log(Plugin.LogTag + " 墙洞特质：检测到《下城区的救赎》，改用它的破洞容量系统");
            }
            catch { _present = false; }
            return _present;
        }

        /// <summary>
        /// 把壁纸破洞（对方那套的容器）里的物品追加到 `into` 里，返回追加了几件。
        /// 肖申克的「墙洞算展示柜」需要连破洞里的东西一起算 —— 原版读的是
        /// `EmporiumEntry.hiddenElement`，装了对方 mod 之后那已经不是真正的洞了。
        /// </summary>
        internal static int AddCacheContents(System.Collections.Generic.List<GameItem> into)
        {
            if (!Present() || into == null) return 0;
            int added = 0;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return 0;

                foreach (var item in entry.GetAllItems())
                {
                    if (item == null || item.identifier != CacheItemId) continue;
                    if (item.contentWindow == null || item.contentWindow.child == null) continue;
                    if (!(item.contentWindow.child is GameInventory inv) || inv.childItems == null) continue;
                    foreach (var child in inv.childItems)
                    {
                        if (child == null) continue;
                        into.Add(child);
                        added++;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 墙洞特质：读取破洞内容失败 " + e.Message);
            }
            return added;
        }

        /// <summary>把破洞容量拉到 16 格（= 4×4）。找不到 cache 就等下一次调用。</summary>
        internal static void ApplyHoleCapacity(string reason)
        {
            if (!Present()) return;
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return;

                var cacheType = AccessTools.TypeByName("UndercityRedemption.CacheContainer");
                // 「类型:方法名」字符串重载（见 CompatBroadcast / HydroHooch 里的说明）。
                var apply = cacheType != null
                    ? AccessTools.Method("UndercityRedemption.CacheContainer:ApplyProgress")
                    : null;
                if (apply == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 墙洞特质：下城区的救赎里没找到 ApplyProgress，跳过容量设置");
                    return;
                }

                int today = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                int found = 0, changed = 0;
                foreach (var item in entry.GetAllItems())
                {
                    if (item == null || item.identifier != CacheItemId) continue;
                    found++;

                    int current = 0;
                    try
                    {
                        if (item.IsTag(CapacityTag)) current = item.GetTagReadonly(CapacityTag).GetInt();
                    }
                    catch { }

                    if (current == HoleCells) continue;
                    if (current > HoleCells) continue;   // 玩家已经自己挖得更大，不缩回去

                    try
                    {
                        apply.Invoke(null, new object[] { item, HoleCells, today });
                        changed++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 墙洞特质：设置破洞容量失败 " + e.Message);
                    }
                }

                if (changed > 0)
                {
                    DiagSwitch.Log(Plugin.LogTag + " 墙洞特质：破洞容量已设为 " + HoleCells + " 格（"
                              + reason + "，改了 " + changed + " 个）");
                }
                else if (found == 0 && _warnedMissingCache < 2)
                {
                    _warnedMissingCache++;
                    DiagSwitch.Log(Plugin.LogTag + " 墙洞特质：还没找到壁纸后的破洞容器（" + reason + "），下次再试");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 墙洞特质：兼容下城区的救赎失败 " + e.Message);
            }
        }
    }
}
