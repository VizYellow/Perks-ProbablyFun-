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
    /// 所以这里挂一个常驻的空 GameObject，每 30 帧问一次「还欠一次同步吗」，欠就再试。
    /// 同步成功一次就彻底安静（`Pending` 变 false），没有任何常驻开销。
    /// </summary>
    internal sealed class WaterLocaleTicker : MonoBehaviour
    {
        private int _cooldown;

        private void Update()
        {
            try
            {
                if (!WaterLocaleFix.Pending) return;
                if (_cooldown-- > 0) return;
                _cooldown = 30;                 // 约半秒试一次，失败也不刷屏
                WaterLocaleFix.EnsureSynced();
            }
            catch { }
        }
    }
}
