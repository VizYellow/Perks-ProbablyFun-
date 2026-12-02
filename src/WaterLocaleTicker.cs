using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 水质文本兜底的「重试心跳」。
    ///
    /// 为什么会需要它：`WaterLocaleFix` 只在「语言变化 / 开门 / 读档」这些时机尝试同步，
    /// 而某些 mod（例如农业扩展 Agri Expansion）会**重建 Unity 本地化表** —— 换表那一帧
    /// `LocHelper.GetLocalizedMechanic` 抛 invalid operation handle。如果就此放弃，
    /// 水质文本会永远停在错的语言（玩家反馈：第一次同步失败就出 bug，之后也没恢复）。
    ///
    /// 早先这里只认 `Pending`：`if (!WaterLocaleFix.Pending) return;`。
    /// 但 `Pending` 是**被动**置位的 —— 玩家在游戏设置里改语言时游戏未必会调
    /// `LocHelper.GetCurrentLocaleCode`（`EmporiumEntry.ChangeLanguage` 走 `LocHelper.SetLocale`
    /// 协程，只写 `LocalizationSettings.SelectedLocale`），于是永远不重试、
    /// 水质文本停在启动时那一次（2026-12-01 工坊玩家 Dog 第 4 次报同一条）。
    ///
    /// 现在改成每 30 帧调 `WaterLocaleFix.Poll()`：
    ///   · `Pending` 亮着 → 照旧重试；
    ///   · `Pending` 灭着 → 主动比一次「当前 locale vs 已同步 locale」，不一致就补一轮。
    /// 成本只是每 30 帧一次 `GetCurrentLocaleCode()` + 一次字符串比较，没有常驻分配。
    /// </summary>
    internal sealed class WaterLocaleTicker : MonoBehaviour
    {
        private int _cooldown;

        private void Update()
        {
            try
            {
                if (_cooldown-- > 0) return;
                _cooldown = 30;                 // 约半秒一次，失败也不刷屏
                WaterLocaleFix.Poll();
            }
            catch { }
        }
    }
}
