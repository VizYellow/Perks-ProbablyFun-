using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 补丁自检：扫本程序集所有带 [HarmonyPatch] 的类，凡「当前没有任何一条补丁方法来自它」的，
    /// 尝试单独补挂，并**如实记录**结果。
    ///
    /// ⚠⚠ 2026-12-16 可靠性深检：**本类救不了它最初想救的那个场景，注释已按实测改正。**
    ///
    ///   原注释的说法是「PatchAll 顺序执行，一个类失败会让后面都不装，所以这里补偿」。
    ///   但反编译核实（两边都查了原文）：
    ///
    ///   ① `Harmony.PatchAll(Assembly)`（0Harmony.dll）：
    ///        `AccessTools.GetTypesFromAssembly(assembly).DoIf(
    ///            t => t.HasHarmonyAttribute(), t => CreateClassProcessor(t).Patch());`
    ///      `DoIf` / `Do` **没有任何 try/catch** ⇒ 任何一个类 `Patch()` 抛出，
    ///      异常都会直接冒出去，后面一个都不装。
    ///
    ///   ② `ModLoader.LoadModDll`（ModLoader.cs）：
    ///        `try { harmony.PatchAll(assembly); mod.Init(manifest); mod.OnEnable(); flag = true; }
    ///         catch { harmony.UnpatchAll(text); harmony = null; }`
    ///      也就是说 PatchAll 一抛，**`OnEnable` 根本不会被调用**（并且已装的补丁被全部撤掉）。
    ///
    ///   结论：本类挂在 `OnEnable` 里，**恰恰在那个失败场景下一次都跑不到**。
    ///   那个场景的玩家表现也不是「一部分特性失效」，而是**整个模组不加载**（模组列表黄三角、
    ///   `running=False`）—— 与「特性失效」是两种完全不同的症状，不要再用这条去解释后者。
    ///
    ///   那么它还有用吗？有，但只对**另一类**情况：`PatchAll` 整体成功、但个别补丁类
    ///   没有产出任何补丁方法（例如写漏了 Prefix/Postfix、或类上的 [HarmonyPatch] 目标在
    ///   当前游戏版本里已不存在而 Harmony 静默跳过）。这时补挂是有效的，日志也是有效证据。
    ///   所以保留代码、保留补挂行为，只把「能救 PatchAll 失败」这个错误承诺删掉。
    ///
    ///   · 已经挂上的类会被跳过（按「这个类的 Prefix/Postfix/Transpiler 是否已出现在 PatchInfo 里」判断），
    ///     重复调用 `OnEnable` 不会叠加双份效果；`_ran` 保证一个进程内只跑一次。
    ///   · 只做「补挂」，不改任何已有补丁的行为。
    /// </summary>
    internal static class PatchSelfHeal
    {
        private static bool _ran;

        internal static void Run()
        {
            if (_ran) return;
            // 2026-12-22 债 P3-1：以前先 `_ran = true` 再收集；收集/枚举失败（返回/异常）时
            //   `_ran` 可能留在 true ⇒ 本进程再也不重试。现在只有「跑完且没有失败类」才锁死；
            //   有失败（或半途返回）就保持可重试，下一次生命周期点（读档）再试一次。
            try
            {
                if (RunOnce()) _ran = true;
            }
            catch (Exception e)
            {
                _ran = false;
                Debug.LogWarning(Plugin.LogTag + " 补丁自检：异常 " + e.Message);
            }
        }

        /// <returns>true = 本次已跑完且没有补挂失败的类（可锁死）。</returns>
        private static bool RunOnce()
        {
            Assembly asm;
            try { asm = typeof(PatchSelfHeal).Assembly; }
            catch { return false; }

            HashSet<Type> applied;
            try { applied = CollectAppliedPatchTypes(); }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 补丁自检：读取已装补丁表失败 " + e.Message);
                return false;
            }

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 补丁自检：枚举类型失败 " + e.Message);
                return false;
            }
            if (types == null) return false;

            Harmony harmony = null;
            int candidates = 0, healed = 0, failed = 0;

            foreach (var t in types)
            {
                if (t == null) continue;
                bool hasAttr;
                try { hasAttr = t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0; }
                catch { continue; }
                if (!hasAttr) continue;

                candidates++;
                if (applied.Contains(t)) continue;

                try
                {
                    if (harmony == null) harmony = new Harmony(Plugin.HarmonyId);
                    harmony.CreateClassProcessor(t).Patch();
                    healed++;
                    Debug.LogWarning(Plugin.LogTag + " 补丁自检：补挂了 " + t.FullName
                                     + "（它本该被 PatchAll 装上，但没有）");
                }
                catch (Exception e)
                {
                    failed++;
                    if (failed <= 20)
                    {
                        Debug.LogWarning(Plugin.LogTag + " 补丁自检：补挂失败 " + t.FullName + " —— " + e.Message);
                    }
                }
            }

            if (healed > 0 || failed > 0)
            {
                Debug.LogWarning(Plugin.LogTag + " 补丁自检：候选 " + candidates + " 类，补挂 " + healed
                                 + " 个，失败 " + failed + " 个（失败的通常意味着该目标在当前游戏版本不存在）");
            }
            else
            {
                DiagSwitch.Log(Plugin.LogTag + " 补丁自检：候选 " + candidates + " 类，全部已由 PatchAll 正常装上");
            }
            // 2026-12-22 债 P3-1：明确说明本类覆盖不到 PatchAll 失败（那会让 OnEnable 根本不跑）。
            // 这里只返回「是否可锁死」。
            return failed == 0;
        }

        /// <summary>把「当前已经装上的补丁」按**补丁类**收集起来（不依赖 Harmony 的 owner 字符串）。</summary>
        private static HashSet<Type> CollectAppliedPatchTypes()
        {
            var set = new HashSet<Type>();
            var methods = Harmony.GetAllPatchedMethods();
            if (methods == null) return set;

            foreach (var m in methods)
            {
                if (m == null) continue;
                var info = Harmony.GetPatchInfo(m);   // 本版本返回 HarmonyLib.Patches（不是 PatchInfo）
                if (info == null) continue;

                AddAll(set, info.Prefixes);
                AddAll(set, info.Postfixes);
                AddAll(set, info.Transpilers);
                AddAll(set, info.Finalizers);
            }
            return set;
        }

        private static void AddAll(HashSet<Type> set, IEnumerable<Patch> patches)
        {
            if (patches == null) return;
            foreach (var p in patches)
            {
                try
                {
                    var pm = p != null ? p.PatchMethod : null;
                    if (pm != null && pm.DeclaringType != null) set.Add(pm.DeclaringType);
                }
                catch { }
            }
        }
    }
}