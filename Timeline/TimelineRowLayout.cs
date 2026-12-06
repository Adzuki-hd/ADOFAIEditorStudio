using System;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 行布局 —— 时间轴唯一的「两个占位是否撞」判据。
    ///
    /// ## 为什么只放这一个函数
    ///
    /// 搬移前，**"两个块画出来会不会叠"这个判断被写了 5 遍**：
    ///
    ///   · `RowHasConflict`（6970）  · `RowIsOccupied`（9195）
    ///   · `BlockOverlapsOthers`（12426）· `TimeOverlaps`（9156）
    ///   · `BottomRowNear`（2410，反向写法）
    ///
    /// 五处的**数学**完全一样（半开区间、贴边不算撞），只是**排除规则**不同。
    /// 数学统一到 `Overlaps`，排除规则留在各自的调用点 —— 这样行为一字不变。
    ///
    /// ## 明确**不**合并的东西（别再来"统一"它们）
    ///
    /// 现状里的「占位模型」有**四种不同的语义**，它们不是重复实现，
    /// 是四种不同的排版口径，强行合并就是改行为：
    ///
    /// | 模型 | 在哪 | 占位跨度 |
    /// | --- | --- | --- |
    /// | **像素域** | 三个重叠判定、`BottomRowNear`、`TimeOverlaps` | `max(64, 时长×缩放 − 4)` 像素 |
    /// | **画宽 + 一道缝** | `AssignInitialRows`（8734） | `(max(64, 时长×缩放 − 4) + 4) ÷ 缩放` 秒 |
    /// | **最小跨度 + 一道缝** | `RepackRowsByTypePriority`（12283） | `max((64+4)÷缩放, 时长 + 4÷缩放)` 秒 |
    /// | **`EventGap` 口径** | `RebuildDynamicRows`（11197，旧排版模型） | `max(时长, (64+3)÷缩放)` 秒 |
    ///
    /// 第三种用 `BlockGap`(4) 且换算成秒，第四种用 `EventGap`(3) 且**不减** gap ——
    /// 数值确实不同。第四种属**旧排版模型**（`RebuildDynamicRows` 那条路），
    /// 等旧模型整体清掉时一起处理。
    ///
    /// ## 为什么"三个行重叠判定"也不合并
    ///
    /// `RowHasConflict` / `RowIsOccupied` / `BlockOverlapsOthers` 的排除规则
    /// 语义真的不同，合并会改行为：
    ///
    /// | 方法 | 折叠模块里看不见的块 | 候选让路（movable/settled） | 自己排除自己 |
    /// | --- | --- | --- | --- |
    /// | `RowHasConflict` | 排除 | 排除（未 settled 的候选会让路） | 排除 |
    /// | `RowIsOccupied` | **不排除** | 无此机制 | **不排除** |
    /// | `BlockOverlapsOthers` | 排除 | 无此机制 | 排除 |
    ///
    /// `RowIsOccupied` 那两处"不排除"是**有原因的**：它跑在重绑途中，
    /// `blockPlacements` 边建边填，"已经定好位"的那批就是全部已加入的。
    /// </summary>
    internal static class TimelineRowLayout
    {
        /// <summary>
        /// 两个像素占位区间是否重叠。
        ///
        /// **半开区间 `[start, end)`** —— 贴边不算撞。
        ///
        /// 搬移前的五处写法：
        ///
        /// ```
        /// // 正向（三个重叠判定）
        /// if (selfLeft < otherRight && otherLeft < selfRight) { ... }
        ///
        /// // TimeOverlaps
        /// return aLeft < bRight && bLeft < aRight;
        ///
        /// // BottomRowNear（反过来写：不撞就跳过）
        /// if (selfLeft >= otherRight || otherLeft >= selfRight) { continue; }
        /// ```
        ///
        /// 三种写法数学上完全等价（贴边都不算撞），所以统一成一种。
        /// </summary>
        internal static bool Overlaps(float aStart, float aEnd, float bStart, float bEnd)
        {
            return aStart < bEnd && bStart < aEnd;
        }
    }
}
