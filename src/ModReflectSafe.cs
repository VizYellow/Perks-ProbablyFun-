using System;

namespace TraitsProbablyFun
{
    /// <summary>
    /// `ModReflect` 的**安全取值**包装。
    ///
    /// ⚠ 为什么要这个：`ModReflect`（`Assembly-CSharp` 里的游戏自带 modding API）**不吞异常**。
    ///   反编译核实：`Get` / `Set` / `GetStatic` / `SetStatic` / `Call` 全部先
    ///   `throw new ArgumentNullException` 再进 `ReadMember` / `WriteMember`（抛 `ModReflectAccessException`）。
    ///   而本项目多处写法是「先取、后判空」：
    ///   ```csharp
    ///   var frame = ModReflect.GetStatic(typeof(NewGamePerksUI), "frame") as NewGamePerksFrame;
    ///   if (frame == null) { Warn(...); return; }
    ///   ```
    ///   一旦游戏更新改了字段名（REV16 那种结构变动），**抛异常发生在那句判空之前**，
    ///   判空分支永远走不到 → 直接冒泡到补丁外层，界面控件整块不挂（玩家看到「筛选/搜索/页签不见了」），
    ///   而不是我们设计好的「打一条 Warn 然后跳过」。
    ///
    /// 这里统一成「失败即 null + 记一条 Warn」，把原来的判空分支变成真正可达的那条路。
    /// </summary>
    internal static class ModReflectSafe
    {
        /// <summary>读静态成员并转成 T；读不到（字段改名 / 类型变了 / API 抛异常）一律返回 null + Warn。</summary>
        internal static T GetStaticAs<T>(Type type, string member, string who) where T : class
        {
            if (type == null) return null;
            try { return ModReflect.GetStatic(type, member) as T; }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " " + who + "：读 " + type.Name + "." + member
                                + " 失败（游戏版本可能变了，本次跳过）：" + e.Message);
                return null;
            }
        }

        /// <summary>同 <see cref="GetStaticAs{T}"/>，给「按类名取」的调用点用。</summary>
        internal static T GetStaticAsByName<T>(string typeName, string member, string who) where T : class
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            try
            {
                var type = ModReflect.FindType(typeName);
                if (type == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " " + who + "：找不到类型 " + typeName + "，本次跳过");
                    return null;
                }
                return ModReflect.GetStatic(type, member) as T;
            }
            catch (Exception e)
            {
                DiagSwitch.Warn(Plugin.LogTag + " " + who + "：读 " + typeName + "." + member
                                + " 失败（游戏版本可能变了，本次跳过）：" + e.Message);
                return null;
            }
        }
    }
}