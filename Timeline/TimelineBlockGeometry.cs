using System;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 一个块在画布上的像素矩形。
    ///
    /// 纯数据，**不含任何 Unity 类型** —— 所以能被
    /// `tests/ProjectFileTests` 拉进独立控制台工程做单测。
    /// </summary>
    internal struct TimelineBlockRect
    {
        /// <summary>左边界（视口 X）。</summary>
        internal float Left;

        /// <summary>上边界（视口 Y）。</summary>
        internal float Top;

        /// <summary>宽度（像素）。</summary>
        internal float Width;

        /// <summary>高度（像素）。</summary>
        internal float Height;

        /// <summary>右边界。</summary>
        internal float Right
        {
            get { return Left + Width; }
        }

        /// <summary>下边界。</summary>
        internal float Bottom
        {
            get { return Top + Height; }
        }
    }

    /// <summary>
    /// 块的几何 —— **时间轴唯一的一处块矩形计算**。
    ///
    /// ## 为什么抽它
    ///
    /// 搬移前，一个块的像素矩形被算了**四遍**：
    ///
    ///   · `UpdateBlocks`（画）         · `BurstDeletedBlocks`（删块粒子）
    ///   · `FindBlockEventAtLocal`（命中）· `SelectBlocksInRect`（框选）
    ///
    /// 前三处一字不差，**第四处少了一个 `- BlockGap`**。
    ///
    /// `BlockGap`（4 像素）是**块与块之间的空白**。老框选把这段空白也算进
    /// 块的宽度，于是框边界压在两个块之间的缝上时，那个"没被碰到"的块
    /// 也会被选中 —— 用户看着像"选了个看不见的东西"。
    ///
    /// 所以统一到**绘制那一版**是修 bug，不是改行为。
    ///
    /// ## 不依赖 Unity
    ///
    /// `Mathf.Max` 用三元表达式复刻（NaN 行为一致）。
    /// </summary>
    internal static class TimelineBlockGeometry
    {
        /// <summary>
        /// 块的最小宽度（像素）。
        ///
        /// 0 时长的事件要窄成一条竖线，既看不见也点不着 —— 所以给它兜个底。
        /// 试过收窄到 26，结果整条时间轴看着变碎了，所以恢复 64。
        /// </summary>
        internal const float MinimumWidth = 64f;

        /// <summary>
        /// 块与块之间留的缝（像素）。上下靠「行距 − 块高」，左右靠它。
        /// </summary>
        internal const float Gap = 4f;

        /// <summary>
        /// 块高至少留这么多，行距调到最小时也得看得见。
        /// </summary>
        internal const float MinimumHeight = 14f;

        /// <summary>
        /// 算一个块在画布上的矩形。
        ///
        /// 搬移前的公式（`UpdateBlocks` / `BurstDeletedBlocks` /
        /// `FindBlockEventAtLocal` 三处一字不差）：
        ///
        /// ```
        /// left  = (time - viewStartTime) * Mathf.Max(1f, pixelsPerSecond)
        /// width = Mathf.Max(BlockMinWidth, duration * pixelsPerSecond - BlockGap)
        /// top   = (RulerHeight - verticalScrollOffset) + row * BlockStridePixels
        /// height= Mathf.Max(BlockMinHeight, rowHeight - BlockGap)
        /// ```
        ///
        /// 横向换算交给 `TimelineViewport`（时间轴唯一的换算入口），
        /// 这里只管块自己的尺寸和纵向位置。
        /// </summary>
        internal static TimelineBlockRect Compute(float time, float duration, int row,
            TimelineViewport viewport)
        {
            TimelineBlockRect rect;
            rect.Left = viewport.TimeToX(time);
            rect.Top = viewport.ContentTop + row * viewport.RowStride;

            float zoom = viewport.CameraZoom;
            float gap = Gap * zoom;
            float minimumWidth = MinimumWidth * zoom;
            float minimumHeight = MinimumHeight * zoom;
            float width = duration * viewport.PixelsPerSecond - gap;
            rect.Width = width > minimumWidth ? width : minimumWidth;

            float height = viewport.RowStride - gap;
            rect.Height = height > minimumHeight ? height : minimumHeight;

            return rect;
        }

        /// <summary>
        /// 画出来的一个块有多宽（像素）。
        ///
        /// 搬移前这个公式在 `EditorTimelineView` 里有 **13 份**（重叠判定、
        /// 推挤、占位换算……各算一遍）。它们必须和绘制那一版一致 ——
        /// 不一致就会出现「画出来不重叠、判定说重叠」这类怪事。
        /// </summary>
        internal static float DrawnWidth(float duration, float pixelsPerSecond)
        {
            float speed = pixelsPerSecond < 1f ? 1f : pixelsPerSecond;
            float width = duration * speed - Gap;
            return width > MinimumWidth ? width : MinimumWidth;
        }

        /// <summary>画出来的一个块有多高（像素）。</summary>
        internal static float DrawnHeight(float rowStride)
        {
            float height = rowStride - Gap;
            return height > MinimumHeight ? height : MinimumHeight;
        }
    }
}
