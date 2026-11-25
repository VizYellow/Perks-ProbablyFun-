using System;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 张娟 / Jane Smith（+1，红）：所有人的名字都显示为张伟 / 张娟。
    ///
    /// 原版口径（反编译核实）：
    ///   · 顾客显示名就是 `StoreClient.displayName`（StoreClient.cs:48），对话名气泡、
    ///     对话历史、谈判/排队行、成交记录全都直接读它；通缉汇报读 `realName`（:196）；
    ///   · 创建后再加工名字的唯一入口是 `LocGenderHelper.ResolveClientNames(StoreClient)`
    ///     （LocGenderHelper.cs:364-373），唯一调用点 `StoreClientInstance.CreateClientInstance`
    ///     （StoreClientInstance.cs:18）—— 每次顾客进店都会走，是最末位，改这里最干净；
    ///   · 性别没有字段，是从立绘推的：`LocGenderHelper.GetClientGender(StoreClient)`
    ///     （LocGenderHelper.cs:249）；
    ///   · 男/女名都用**我们自己的键**：`dsp_jane_smith_male_name` / `dsp_jane_smith_name`。
    ///     ⚠ 以前男名借的是原版键 `name_john_smith` 并直接用 `Loc.Table` 读表 —— 原版中文本来就是
    ///     「约翰·史密斯」，「张伟」是另一个 mod（`dsp_john_rename` 约翰·史密斯改名）后置改写
    ///     `LocHelper.GetLocalizedClientName` 的结果；直接读表绕过了它，于是男角色显示成约翰·史密斯
    ///     （玩家 2026-11-12 反馈）。现在不依赖原版键、也不依赖别人装没装。
    ///
    /// 不覆盖：电话专属角色（走 PhoneClientType）、治安部「SEC」说话时的名字、通缉海报静态文本。
    /// </summary>
    internal static class JaneSmith
    {
        internal const string MaleKey = "dsp_jane_smith_male_name";
        internal const string FemaleKey = "dsp_jane_smith_name";

        internal static bool Active => StartingOptions.Has(StartingOptions.PerkJaneSmith);

        [HarmonyPatch(typeof(LocGenderHelper), nameof(LocGenderHelper.ResolveClientNames))]
        internal static class AllNamesPatch
        {
            private static void Postfix(StoreClient storeClient)
            {
                if (!Active || storeClient == null) return;
                try
                {
                    bool female = false;
                    try
                    {
                        female = LocGenderHelper.GetClientGender(storeClient) == LocGenderHelper.LocGender.Female;
                    }
                    catch { }

                    string name = female
                        ? Txt.Get(FemaleKey)
                        : Txt.Get(MaleKey);
                    // 兜底：文案缺失时退回原版键（至少不会是 key 本身）
                    if (string.IsNullOrEmpty(name) || name == MaleKey || name == FemaleKey)
                        name = Loc.Table("ClientName", "name_john_smith", "John Smith");

                    if (string.IsNullOrEmpty(name)) return;
                    storeClient.displayName = name;
                    storeClient.realName = name;      // 通缉汇报 / 治安部文案也统一
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 张娟：改名字失败 " + e.Message);
                }
            }
        }
    }
}
