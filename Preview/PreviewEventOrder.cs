namespace ADOFAIEditorStudio.Preview
{
    /// <summary>
    /// 「同一开始时刻有多条事件时，谁最后生效」—— **全工程唯一口径**。
    ///
    /// 为什么需要它：谱面里两条事件可以落在完全相同的起始时刻（作者写同一个
    /// `angleOffset`，或者 `RepeatEvents` 展开出来的实例正好撞上另一格的事件）。
    /// 每个通道的求值都按「后一条从前一条的**终值**起步」来模拟原生
    /// `Kill(complete: true)`，所以**谁排最后**直接决定这一段是
    /// 「平滑走过去」还是「先瞬跳再走」。
    ///
    /// 原生不是按事件数组顺序触发的 —— `scrVfxPlus` 走的是 `PrepVfx`
    /// 按**格号**铺出来的 `effects` 列表，同格内才是 `floor.plusEffects`
    /// 的创建顺序（即谱面数组顺序）。所以键序是：
    ///
    ///     1. 起始时刻（`ffxPlusBase.startTime`）
    ///     2. 格号（`ffxPlusBase.floorID`，`RepeatEvents` 展开实例是**目标格**）
    ///     3. 数组下标（同一格上的书写顺序）
    ///
    /// 三条都要，缺一条就会在某个谱面上判反。实例（China-混，2026-12-01）：
    ///
    ///     57 格 P3-ZZL 展开实例  startTime=23.000  floor=57
    ///     71 格 P3-ZZL           startTime=23.000  floor=71
    ///
    /// 只看时刻和下标时，桶下标恰好把 71 格那条排到前面 ⇒ 展开实例赢 ⇒
    /// 起点取 71 格那条的 `-3`，画面在 73 格「瞬跳 6° 再往反方向爬」。
    /// 原生按格号触发是 57 先、71 后 ⇒ 71 格那条赢 ⇒ 起点 `+3`、平滑下降。
    ///
    /// **这个类是纯函数**，不依赖 Unity，单测在 `tests/ProjectFileTests`。
    /// </summary>
    internal static class PreviewEventOrder
    {
        // 原生 PrepVfx 用 OrderBy 直接比较 double 时间，只有数值真正相等
        // 才轮到格号。微秒容差会把实际不同刻的事件反排，比较器也会失去传递性。

        /// <summary>
        /// 升序比较：返回负数表示 <paramref name="startA"/> 那条先触发。
        /// 按原生 `PrepVfx` 的 (起始时刻, 格号, 格内创建顺序) 逐级比较；
        /// 起始时刻严格按 double 大小，不设近似同刻容差，保证结果传递且可复现。
        /// </summary>
        internal static int Compare(
            double startA, int floorA, int orderA,
            double startB, int floorB, int orderB)
        {
            int byStart = startA.CompareTo(startB);
            if (byStart != 0)
            {
                return byStart;
            }

            int byFloor = floorA.CompareTo(floorB);
            return byFloor != 0 ? byFloor : orderA.CompareTo(orderB);
        }
    }
}
