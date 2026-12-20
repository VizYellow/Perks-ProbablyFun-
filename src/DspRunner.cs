using System.Collections;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 本 mod 自己的协程宿主。
    ///
    /// 为什么要这个：游戏从 1.0.0.x 的「Modding 安全更新」起，扫描器把
    /// **在别人的 MonoBehaviour 上起协程**算成 `threads` 能力（`ModScanner.cs:664-680`：
    /// 只要 `StartCoroutine` 的 this 不是 `ldarg.0`，就报
    /// `Retiring("threads", ..., allowCapability: false)`）。
    /// 这个能力是「12 月 10 日」之后会被直接拒绝的 4 个之一（另外三个是
    /// reflection-external / native / dynamic-code），且**不能靠 manifest 声明换来豁免**
    /// （`allowCapability: false`）。所以协程必须跑在**我们自己**的 MonoBehaviour 上：
    /// `Run()` 里 调 `_instance.Start(routine)`，真正的 `StartCoroutine` 写在实例方法 `Start()` 里
    /// （那时 this 就是 ldarg.0，扫描器认这个形状）。
    /// </summary>
    internal sealed class DspRunner : MonoBehaviour
    {
        private static DspRunner _instance;

        /// <summary>
        /// 宿主还活着吗（被销毁的 MonoBehaviour 走 Unity 的 == 会判成 null）。
        /// 用途：我们有几个「一次性启动的轮询协程」，靠静态 bool 防重入。若宿主的 GameObject 被销毁
        /// （读档 / 回主菜单重建场景），协程跟着死，但静态 bool 还是 true → 永远不会重启，
        /// 表现就是「开局有效果，读档就没用了」（玩家 2026-11-13 报「建在垃圾场上」）。
        /// </summary>
        internal static bool Alive
        {
            get { return _instance != null; }
        }

        internal static void Install()
        {
            if (_instance != null) return;
            try
            {
                var go = new GameObject("DSP_Runner");
                DontDestroyOnLoad(go);
                go.hideFlags = HideFlags.HideAndDontSave;
                _instance = go.AddComponent<DspRunner>();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 协程宿主挂载失败 " + e.Message);
            }
        }

        /// <summary>跑一个协程（内部会挂到我们自己的宿主上）。</summary>
        internal static void Run(IEnumerator routine)
        {
            if (routine == null) return;
            Install();
            if (_instance == null) return;
            _instance.Host(routine);
        }

        /// <summary>唯一的 StartCoroutine 调用点（实例方法里 this=本组件）：this == 本组件，扫描器不会判成 threads。</summary>
        private void Host(IEnumerator routine)
        {
            StartCoroutine(routine);
        }

        /// <summary>
        /// 调试热键：**Ctrl + Alt + R** 把「开箱者」开场戏的进度标记清掉，下一天开门会重新安排第 3 天那段。
        ///
        /// 为什么需要：开场戏一旦走完就把 `dsp_cracker_buddy_intro_done=1` 写进存档，
        /// 之后同一份存档**再也看不到那段剧情**（owner 2026-11-11：「使开箱者专精无法游玩开场部分」）。
        /// 有了这个热键就能在原有存档上反复验证，不必每轮都开新局。
        /// </summary>
        private void Update()
        {
            try
            {
                if (!DiagSwitch.Enabled) return;   // 2026-12-21 审查 P3-4：调试热键只在诊断模式开着时生效
                if (!Input.GetKey(KeyCode.LeftControl) || !Input.GetKey(KeyCode.LeftAlt)) return;
                if (Input.GetKeyDown(KeyCode.R)) { CrackerBuddy.DebugResetIntro(); return; }
            }
            catch { }
        }
    }
}
