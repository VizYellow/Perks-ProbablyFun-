using System;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 「美丽新世界」的派系改名（治安部 → 仁爱部）在**对话显示那一刻**再补一道。
    ///
    /// owner 2026-11-25 报的真 bug：埃莉诺剧情里有一处「治安部警官」没被改成「仁爱部」。
    ///
    /// **漏的根因（反编译核实）**：改名挂在 `LocHelper.Get(table, key, args)` 的 Postfix
    /// （NewWorld.cs:411-441），只覆盖「取值那一刻」。而对话正文走的是另一条链：
    ///   `Dialogue.plainText`（Dialogue.cs:17，**已经是构造好的字符串**）→
    ///   显示前由 `LocGenderHelper.ResolveDialogueLine` 把性别/敬称占位符解析完**写回** `plainText`
    ///   （LocGenderHelper.cs:379 `dialogue.plainText = Resolve(dialogue.plainText, …)`）→
    ///   `DialogUIManager.DisplayClientText :552 / DisplaySecText :580 / DisplayPlayerText :653`
    ///   直接 `typewriter.ShowText(dialogue.plainText)`，`DisplayChoice :492` 直接写 `TMP.text`。
    /// 这条链**从不经过 `LocHelper.Get`**，所以那一处永远改不到 —— 正是「加载时已构造/缓存的字符串」。
    ///
    /// **挂点**：`LocGenderHelper.ResolveDialogueLine(Dialogue)`（LocGenderHelper.cs:383-386）
    /// —— 1 参重载，内部转调 3 参版本（:375-381 里 `dialogue.plainText = Resolve(...)`），
    /// 所以挂 1 参的 **Postfix** 拿到的就是**已经解析完**的 `plainText`；
    /// `DisplayChoice` :491 也是逐个选项调这个 1 参重载。这是所有对话文本显示前的**唯一漏斗**，
    /// 一个 Postfix 同时覆盖**正文**和**选项**。
    ///
    /// **安全口径**（owner 三条要求）：
    ///   · 改名走现成的 `NewWorld.RenameFactionForText`，它内部是纯 `string.Replace`，
    ///     **幂等**（「仁爱部」里不含「治安部」，过一百遍还是仁爱部）；
    ///   · 只改 `dialogue.plainText` 这个**纯文本**字段，不重建/不解析 `RichTextBuilder`，
    ///     所以 `<color=…>` 之类的富文本标记不会被破坏（中文词替换动不到 ASCII 标签）；
    ///   · 只在 `NewWorld.ActiveCached` 为真时动手，且**只读缓存值、绝不碰 `PlayerStore`**
    ///     （原因见 NewWorld.cs 顶部 `ActiveCached` 的注释：那个静态构造会碰本地化）。
    /// </summary>
    internal static class NewWorldDialogueRename
    {
        /// <summary>对话正文 + 选项文字（所有显示路径的唯一前置漏斗）。</summary>
        [HarmonyPatch(typeof(LocGenderHelper), nameof(LocGenderHelper.ResolveDialogueLine),
            new[] { typeof(Dialogue) })]
        internal static class ResolveDialogueLinePatch
        {
            private static void Postfix(Dialogue dialogue)
            {
                try
                {
                    if (dialogue == null || !NewWorld.ActiveCached) return;
                    Rename(ref dialogue.plainText, "对话正文");
                }
                catch (Exception e)
                {
                    Debug.LogWarning(Plugin.LogTag + " 美丽新世界：对话正文改名失败 " + e.Message);
                }
            }
        }

        /// <summary>
        /// 说话人名牌（`clientNameTMP`）。它取自客户 blueprint 的 `displayName`（数据字段），
        /// 不经过 `LocHelper.Get`；`DisplaySecText` 那个 `GetLocalizedClientName("name_security_officer")`
        /// 是走原版 `LocHelper.Get` 的、已被原补丁覆盖。
        /// 这里用官方门面 `ModReflect.Get` 取私有字段（不写死字段可见性，也不会被判 reflection-external）。
        /// </summary>
        [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplayClientText))]
        internal static class ClientNamePatch
        {
            private static void Postfix(DialogUIManager __instance)
            {
                try
                {
                    if (__instance == null || !NewWorld.ActiveCached) return;
                    var tmp = ModReflect.Get(__instance, "clientNameTMP") as TextMeshProUGUI;
                    if (tmp == null || string.IsNullOrEmpty(tmp.text)) return;
                    RenameTmp(tmp, "客户名牌");
                }
                catch { /* 名牌是锦上添花，失败不影响正文 */ }
            }
        }

        /// <summary>选项气泡上已经写进去的文字（`DisplayChoice :492` 是直接赋值，没有可改的参数）。</summary>
        [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplayChoice))]
        internal static class ChoiceTextPatch
        {
            private static void Postfix(DialogUIManager __instance)
            {
                try
                {
                    if (__instance == null || !NewWorld.ActiveCached) return;
                    var bubbles = ModReflect.Get(__instance, "dialogChoiceBubbles") as System.Collections.IList;
                    if (bubbles == null) return;
                    for (int i = 0; i < bubbles.Count; i++)
                    {
                        var bubble = bubbles[i];
                        if (bubble == null) continue;
                        var tmp = ModReflect.Get(bubble, "TMP") as TextMeshProUGUI;
                        if (tmp == null || string.IsNullOrEmpty(tmp.text)) continue;
                        RenameTmp(tmp, "选项");
                    }
                }
                catch { /* 同上 */ }
            }
        }

        /// <summary>`TextMeshProUGUI.text` 是**属性**（不是字段），不能 `ref`；这里用局部变量走同样逻辑。</summary>
        private static void RenameTmp(TextMeshProUGUI tmp, string where)
        {
            if (tmp == null) return;
            string t = tmp.text;
            if (string.IsNullOrEmpty(t)) return;
            string after = NewWorld.RenameFactionForText(t);
            if (string.IsNullOrEmpty(after) || after == t) return;
            tmp.text = after;
            DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：显示时改名（" + where + "）「" + t + "」→「" + after + "」");
        }

        /// <summary>统一的「改名 + 只在真的变了才记日志」，避免每条对话都刷一行。</summary>
        private static void Rename(ref string text, string where)
        {
            if (string.IsNullOrEmpty(text)) return;
            string before = text;
            string after = NewWorld.RenameFactionForText(text);
            if (after == null || after == before) return;
            text = after;
            DiagSwitch.Log(Plugin.LogTag + " 美丽新世界：显示时改名（" + where + "）「" + before + "」→「" + after + "」");
        }
    }
}
