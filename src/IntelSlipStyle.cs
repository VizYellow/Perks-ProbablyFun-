using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「革命军的情报」那张纸条用手写体渲染。
    ///
    /// 设计稿里写「字体要用奥丁的字体」——游戏**没有**按 NPC 绑字体的机制
    /// （`StoreClient` / `DialogUIManager` 零 font 字段；`CreateHandnote(font)` 的 font
    /// 写进 `HANDNOTE_FONT` 标签但 `HandnoteUIManager.OpenPanel` 从不读它，是死参数）。
    /// 所以这里退一步：整张纸条用游戏自带的**手写体**（`FontLoader` 里每个语言都有
    /// 手写字体字段：简中 `simplifiedChineseHandwrittenFont`、日 `japaneseHandwrittenFont`、
    /// 韩 `koreanHandwrittenFont`、其它 `caveat`），至少读起来像"别人手写塞给你的纸条"。
    ///
    /// 注入点：`PaperUIManager.OpenGeneralSlipUI(GameItem)`（PaperUIManager.cs:369），
    /// 打开纸条时才设字体，只对他那一张生效（按 SLIP_TITLE 认）。
    /// 工程没引用 Unity.TextMeshPro，所以 `font` 属性走反射赋值。
    /// </summary>
    internal static class IntelSlipStyle
    {
        [HarmonyPatch(typeof(PaperUIManager), nameof(PaperUIManager.OpenGeneralSlipUI))]
        internal static class HandwrittenPatch
        {
            private static void Postfix(PaperUIManager __instance, GameItem gameItem)
            {
                try
                {
                    if (__instance == null || gameItem == null) return;
                    if (!gameItem.IsTag("SLIP_TITLE")) return;

                    var title = gameItem.GetTagReadonly("SLIP_TITLE").GetString();
                    if (string.IsNullOrEmpty(title)) return;
                    if (title != Txt.Get("dsp_revolutionary_influence_slip_title")) return;

                    var font = HandwrittenFont();
                    if (font == null) return;

                    var body = __instance.generalSlipBody;
                    if (body == null) return;

                    // 走游戏的 ModReflect（新版官方反射门面）：
                    // body.GetType() 这种"运行时才知道的类型"喂给 AccessTools 会被扫描器判成
                    // reflection-external（12 月 10 日起直接拒绝加载），ModReflect 才是许可通道。
                    // 缓存原字体（`generalSlipBody` 是**共享**的同一个 TMP 组件，
                    // 不还原的话这一局后面所有纸条都会变手写体）
                    if (_originalFont == null) _originalFont = ModReflect.Get(body, "font");
                    ModReflect.Set(body, "font", font);

                    // 换字体后强制重排一次，避免个别情况下还按旧字形渲染
                    ModReflect.Call(body, "ForceMeshUpdate");
                    DiagSwitch.Log(Plugin.LogTag + " 革命军的影响：情报纸条改用手写体（" + LocaleCode() + "）");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 革命军的影响：纸条字体设置失败 " + e.Message);
                }
            }
        }

        private static object _originalFont;

        /// <summary>关掉纸条时把字体还原，别污染原版和其它 mod 的纸条。</summary>
        [HarmonyPatch(typeof(PaperUIManager), nameof(PaperUIManager.CloseGeneralSlipUI))]
        internal static class RestoreFontPatch
        {
            private static void Postfix(PaperUIManager __instance)
            {
                try
                {
                    if (_originalFont == null || __instance == null) return;
                    var body = __instance.generalSlipBody;
                    if (body == null) return;
                    ModReflect.Set(body, "font", _originalFont);
                    ModReflect.Call(body, "ForceMeshUpdate");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 革命军的影响：还原纸条字体失败 " + e.Message);
                }
            }
        }

        /// <summary>按当前语言挑手写字体（反射取字段，避免引用 TMPro）。</summary>
        private static object HandwrittenFont()
        {
            try
            {
                var loader = FontLoader.Instance;
                if (loader == null) return null;

                string code = LocaleCode();
                string field;
                if (code.StartsWith("zh", StringComparison.Ordinal)) field = "simplifiedChineseHandwrittenFont";
                else if (code.StartsWith("ja", StringComparison.Ordinal)) field = "japaneseHandwrittenFont";
                else if (code.StartsWith("ko", StringComparison.Ordinal)) field = "koreanHandwrittenFont";
                else field = "caveat";

                // 字段名是变量 → AccessTools.Field 会被判 "computed name"，所以走 ModReflect。
                // 注意：这些字体字段是 FontLoader 的**实例**字段（只有 Instance 是 static），
                // 必须用 Get(loader, …) 而不是 GetStatic(typeof(FontLoader), …)，否则会抛 TargetException
                // 然后静默退化成"取手写字体失败"。
                var font = ModReflect.Get(loader, field);
                if (font == null) font = ModReflect.Get(loader, "caveat");
                return font;
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 革命军的影响：取手写字体失败 " + e.Message);
                return null;
            }
        }

        /// <summary>当前 locale code（工程没引用 Unity.Localization，走 ModHelper 的现成方法）。</summary>
        private static string LocaleCode()
        {
            try
            {
                // 直接用游戏的现成 API（原来走反射纯粹是历史原因）
                return LocHelper.GetCurrentLocaleCode() ?? "";
            }
            catch { return ""; }
        }
    }
}
