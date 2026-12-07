using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「稳定合作」的开关（owner 2026-11-16：先要「每一家分开结算」，随后又嫌夜间面板里四行太多）。
    ///
    /// 现在的形态：
    ///   · **夜间面板只显示一行**「稳定合作」＝总开关（勾上/去掉 = 四家一起开/关）；
    ///   · 四家的真实状态仍然**分开记**（每家一条行，`unlocked = false` → 面板不显示，见 `EndOfDayUIManager.InitUI`
    ///     的 `if (!item.unlocked) 跳过`），所以电话里可以单独停/开某一家；
    ///   · 电话改完任何一家，总开关那一行会跟着同步（任一家开着 = 总开关勾着）。
    ///
    /// 真理仍然只在 `PlayerStore.storeService` 的 `isUsing` 上（存档会带），电话与面板改的是同一批字段。
    /// </summary>
    internal static class StablePartnershipToggle
    {
        /// <summary>面板里那一行（总开关）。沿用旧版全局行的 id，老存档直接升级。</summary>
        internal const string MasterServiceId = "DSP_STABLE_PARTNERSHIP_TOGGLE";

        /// <summary>每家一条（隐藏行）：id = 前缀 + 电话号码（号码是原版常量，不会变）。</summary>
        internal static string ServiceIdFor(long number)
        {
            return "DSP_SP_TOGGLE_" + number;
        }

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkStablePartnership);

        private static StoreService Find(string id)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return null;
                foreach (var s in services)
                    if (s != null && s.id == id) return s;
            }
            catch { }
            return null;
        }

        /// <summary>这一家的开关是否开着（行还没建出来时视为开 = 原行为）。</summary>
        internal static bool Enabled(long number)
        {
            if (!Active) return false;   // 没这个特质，稳定合作整体不生效
            var svc = Find(ServiceIdFor(number));
            return svc == null || svc.isUsing;
        }

        /// <summary>电话里切换某一家；顺手同步面板那一行。</summary>
        internal static bool SetEnabled(long number, bool on, string reason)
        {
            try
            {
                if (!Active) return false;
                var services = PlayerStore.Instance?.storeService;
                if (services == null) return false;

                string id = ServiceIdFor(number);
                var svc = Find(id);
                if (svc == null)
                {
                    EnsureSetup(reason);   // 读档早期服务行可能还没建出来，先补上
                    svc = Find(id);
                }
                if (svc == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 稳定合作：这一家的服务行没建出来，电话切换失败（"
                                     + number + "，" + reason + "）");
                    return false;
                }

                bool changed = svc.isUsing != on;
                svc.isUsing = on;
                SyncMaster("电话切换后同步");
                DiagSwitch.Log(Plugin.LogTag + " 稳定合作：" + number + " 号改成"
                          + (on ? "周二/周五自动上门" : "电话下单（不再自动上门）")
                          + (changed ? "" : "（本来就是这个状态）") + "（" + reason + "）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作：电话切换失败 " + e.Message);
                return false;
            }
        }

        /// <summary>面板上那一行被勾/去勾 → 四家一起改。</summary>
        internal static void OnMasterToggled(bool on)
        {
            try
            {
                if (!Active) return;
                foreach (var sup in StablePartnership.Suppliers)
                {
                    var row = Find(ServiceIdFor(sup.Number));
                    if (row != null) row.isUsing = on;
                }
                var master = Find(MasterServiceId);
                if (master != null) master.isUsing = on;
                DiagSwitch.Log(Plugin.LogTag + " 稳定合作：面板总开关 → " + (on ? "四家都开" : "四家都关"));
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作：总开关同步失败 " + e.Message);
            }
        }

        /// <summary>总开关那一行 = 「任一家还开着」。</summary>
        private static void SyncMaster(string reason)
        {
            try
            {
                var master = Find(MasterServiceId);
                if (master == null) return;
                bool any = false;
                foreach (var sup in StablePartnership.Suppliers)
                {
                    var row = Find(ServiceIdFor(sup.Number));
                    if (row == null || row.isUsing) { any = true; break; }
                }
                if (master.isUsing != any)
                {
                    master.isUsing = any;
                    DiagSwitch.Log(Plugin.LogTag + " 稳定合作：总开关显示为 " + (any ? "开" : "关") + "（" + reason + "）");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作：同步总开关失败 " + e.Message);
            }
        }

        /// <summary>
        /// 夜间面板里那**一行**的名字（经销商名不再出现在面板上，四家的名字只在电话里用）。
        /// </summary>
        private static string MasterName()
        {
            string name = Txt.Get("dsp_service_stable_partnership");
            return string.IsNullOrEmpty(name) ? "Stable Partnership" : name;
        }

        /// <summary>
        /// 开门 / 读档 / 拿到特质时挂一次（幂等）：一行总开关 + 四行隐藏的逐家状态。
        /// 老存档（0.9.540 及以前的全局行）直接就是这一行；0.9.541–0.548 的四行可见行会被收回成隐藏行。
        /// </summary>
        internal static void EnsureSetup(string reason)
        {
            try
            {
                var services = PlayerStore.Instance?.storeService;
                if (services == null || services.Count == 0) return;

                if (!Active)
                {
                    int removed = 0;
                    foreach (var sup in StablePartnership.Suppliers)
                    {
                        var row = Find(ServiceIdFor(sup.Number));
                        if (row != null) { try { services.Remove(row); removed++; } catch { } }
                    }
                    var m = Find(MasterServiceId);
                    if (m != null) { try { services.Remove(m); removed++; } catch { } }
                    if (removed > 0)
                        DiagSwitch.Log(Plugin.LogTag + " 稳定合作：特质已不在，收掉 " + removed + " 条开关行（" + reason + "）");
                    return;
                }

                bool added = false;

                // ① 总开关那一行（面板可见）
                var master = Find(MasterServiceId);
                if (master == null)
                {
                    services.Add(new StoreService
                    {
                        id = MasterServiceId,
                        displayName = MasterName(),
                        cost = 0,
                        unlocked = true,
                        isUsing = true,
                        isMandatory = false,
                        tooltip = "",
                    });
                    added = true;
                }
                else
                {
                    if (!master.unlocked) master.unlocked = true;   // 老版本可能被收起来过
                    if (master.displayName != MasterName()) master.displayName = MasterName();
                }

                // ② 四家的隐藏状态行
                foreach (var sup in StablePartnership.Suppliers)
                {
                    string id = ServiceIdFor(sup.Number);
                    var row = Find(id);
                    if (row == null)
                    {
                        services.Add(new StoreService
                        {
                            id = id,
                            displayName = RowName(sup),
                            cost = 0,
                            unlocked = false,   // ← 面板不看它（InitUI 只画 unlocked 的行）
                            isUsing = true,
                            isMandatory = false,
                            tooltip = "",
                        });
                        added = true;
                    }
                    else if (row.unlocked)
                    {
                        row.unlocked = false;              // 0.9.541–0.548 建的四行可见行 → 收回隐藏
                        row.displayName = RowName(sup);
                    }
                }

                SyncMaster(reason);
                if (added) DiagSwitch.Log(Plugin.LogTag + " 稳定合作：夜间面板一行「稳定合作」+ 四家隐藏状态（" + reason + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 稳定合作：挂开关失败 " + e.Message);
            }
        }

        /// <summary>隐藏行的名字（只用于日志/电话，面板不显示）。</summary>
        private static string RowName(StablePartnership.Supplier sup)
        {
            string prefix = Txt.Get("dsp_service_stable_partnership");
            string name = Loc.Table("ClientName", sup.ClientNameKey, sup.ClientNameFallback);
            if (string.IsNullOrEmpty(name) || name == sup.ClientNameKey) name = sup.ClientNameFallback;
            return string.IsNullOrEmpty(prefix) ? name : prefix + " · " + name;
        }

        /// <summary>面板总开关的勾选回调（`EndOfDayUIManager.OnToggled` 是私有方法，按名字 + 参数类型挂）。</summary>
        [HarmonyPatch(typeof(EndOfDayUIManager), "OnToggled",
            new[] { typeof(StoreService), typeof(bool) })]
        internal static class MasterToggledPatch
        {
            private static void Postfix(StoreService storeService, bool on)
            {
                try
                {
                    if (storeService == null || storeService.id != MasterServiceId) return;
                    OnMasterToggled(on);
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 稳定合作：面板总开关失败 " + e.Message);
                }
            }
        }
    }
}
