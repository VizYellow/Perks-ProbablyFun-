namespace TraitsProbablyFun
{
    /// <summary>
    /// 星期 / 周期计算的小工具（负天数安全）。
    ///
    /// ⚠ 「装修」开局会把 StoreStation.dayCounter 压到 -6（Trait34.RenovationStartPatch），
    ///   而 C# 的 % 对负数是向零截断：-6 % 7 == -6（不是 1）。所以直接拿 `dayCounter % 7`
    ///   和「周一=1 / 周四=4」这类非零值比较时，装修首周（-6..-1）永远不命中
    ///   （2026-12-21 全量代码审查 P1-1）。
    ///   `== 0`（周日/交租日）不受影响（-7、0 都仍然是 0），但凡 `== 1..6` 的比较都要走这里。
    /// </summary>
    internal static class DayMath
    {
        /// <summary>0=周日、1=周一 … 6=周六（同 AfterhourWeekday / 原版 dayCounter%7 口径）；负数归一到 0..6。</summary>
        internal static int WeekdayOf(int day) => ((day % 7) + 7) % 7;
    }
}
