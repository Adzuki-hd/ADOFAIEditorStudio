using System;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 时间轴视口的坐标换算。
    ///
    /// ## 为什么把它抽出来
    ///
    /// 搬移前，时间轴里有 **40 多处**「时间 ↔ 像素」的换算，公式完全一样、
    /// 变量名各不相同：
    ///
    ///   · `ViewportPointToContent`（视口 → 内容）
    ///   · `ContentToViewportPoint`（内容 → 视口）
    ///   · `ModulePointToLocal`（模块 → 画布局部）
    ///   · `LocalToModulePoint`（画布局部 → 模块）
    ///   · `UpdateBlocks` / `BurstDeletedBlocks` / `FindBlockEventAtLocal`
    ///     / `SelectBlocksInRect` / `CollectRuler` ……
    ///
    /// 改一处忘三处**不会报错**，只会画歪。所以收成一个类，让它成为
    /// **时间轴唯一的一处换算入口**。
    ///
    /// ## 为什么它不依赖 Unity
    ///
    /// 这个类被 `tests/ProjectFileTests` 拉进独立的 net48 控制台工程做单测，
    /// 那边没有 UnityEngine。所以这里只用 `float` 和四则运算，`Mathf.Max`
    /// 也用三元表达式复刻（行为一致，连 NaN 都一致）。
    ///
    /// ## 它是快照，不是状态
    ///
    /// 存的是「这一帧的视口长什么样」，由调用方构造后传下去。
    /// 这样换算本身没有隐藏状态，可以单独断言。
    /// </summary>
    internal struct TimelineViewport
    {
        /// <summary>
        /// 标尺那一条的高度（像素）。
        ///
        /// 内容空间的 Y 是从它**下面**量起的 —— 少了这一项，整层会高一个
        /// 标尺高度、压在标尺上。
        /// </summary>
        internal const float RulerHeight = 28f;

        /// <summary>视口最左边对应的谱面时间（秒）。</summary>
        internal readonly float ViewStartTime;

        /// <summary>
        /// 一像素代表多少秒。**下限 1**，见构造。
        ///
        /// ## 为什么下限是 1
        ///
        /// 搬移前这里有**两版**：`ContentToViewportPoint` 那些写的是
        /// `Mathf.Max(1f, pixelsPerSecond)`，`CollectRuler` / 播放头 / 拖拽参考线
        /// 那些写的是**字段原值**（不取 max）。
        ///
        /// 查过了，两版在运行期**完全等价**：
        ///
        ///   · `ZoomAt` 用 `Mathf.Clamp` 把缩放钳在
        ///     `[MinimumPixelsPerSecond, MaximumPixelsPerSecond]`
        ///   · `MaximumPixelsPerSecond = MaxPixelsPerBeat(320) × BPM ÷ 60`
        ///   · `MinimumPixelsPerSecond = Maximum × MinZoomRatio(0.25)`
        ///
        /// 所以即使 BPM 低到 10，下限也有 `320×10÷60×0.25 ≈ 13.3` 像素/秒，
        /// **恒大于 1**。两版永远不会给出不同结果。
        ///
        /// 这里统一取 max(1) 是更稳的那一版：万一哪天哪个路径把缩放写成 0，
        /// 取 max 的版本不会把所有块压成同一点。
        /// </summary>
        internal readonly float PixelsPerSecond;

        /// <summary>纵向滚动了多少像素（往下滚为正）。</summary>
        internal readonly float VerticalScrollOffset;

        /// <summary>行距（像素）。行高最小 24，所以恒 ≥ 1。</summary>
        internal readonly float RowStride;

        internal TimelineViewport(float viewStartTime, float pixelsPerSecond,
            float verticalScrollOffset, float rowStride)
        {
            ViewStartTime = viewStartTime;
            // 缩放再小也不能让一像素代表零秒 —— 老公式是 `Mathf.Max(1f, pps)`。
            PixelsPerSecond = pixelsPerSecond < 1f ? 1f : pixelsPerSecond;
            VerticalScrollOffset = verticalScrollOffset;
            RowStride = rowStride;
        }

        // ------------------------------------------------------------ 横向

        /// <summary>
        /// 谱面时间（秒）→ 视口 X（像素）。
        ///
        /// 老公式（`ContentToViewportPoint` / `ModulePointToLocal`）：
        /// `(content.x - viewStartTime) * Mathf.Max(1f, pixelsPerSecond)`
        /// —— 下限在构造时就抬到 1 了，这里直接乘。
        /// </summary>
        internal float TimeToX(float time)
        {
            return (time - ViewStartTime) * PixelsPerSecond;
        }

        /// <summary>
        /// 视口 X（像素）→ 谱面时间（秒）。
        ///
        /// 老公式（`ViewportPointToContent` / `LocalToModulePoint`）：
        /// `viewStartTime + point.x / Mathf.Max(1f, pixelsPerSecond)`
        /// </summary>
        internal float XToTime(float x)
        {
            return ViewStartTime + x / PixelsPerSecond;
        }

        // ------------------------------------------------------------ 纵向

        /// <summary>
        /// 内容空间 Y（行）→ 视口 Y（像素）。
        ///
        /// 老公式（`ContentToViewportPoint` / `ModulePointToLocal`）：
        /// `RulerHeight + content.y * BlockStridePixels - verticalScrollOffset`
        ///
        /// **注意这里乘的是原始行距，没有下限** —— 反向那条却除以
        /// `Max(1f, 行距)`。行距最小 24，所以两者数值等价；这个不对称是
        /// 搬移前的现状，照搬过来，并由测试钉住（改它要改测试、说明为什么）。
        /// </summary>
        internal float ContentYToViewportY(float contentY)
        {
            return RulerHeight + contentY * RowStride - VerticalScrollOffset;
        }

        /// <summary>
        /// 视口 Y（像素）→ 内容空间 Y（行）。
        ///
        /// 老公式（`ViewportPointToContent` / `LocalToModulePoint`）：
        /// `(point.y - RulerHeight + verticalScrollOffset) / Mathf.Max(1f, BlockStridePixels)`
        /// </summary>
        internal float ViewportYToContentY(float viewportY)
        {
            float stride = RowStride < 1f ? 1f : RowStride;
            return (viewportY - RulerHeight + VerticalScrollOffset) / stride;
        }

        /// <summary>
        /// 内容空间原点在视口里的 Y。
        ///
        /// 老代码里这个值被**各自算了一遍**：`ContentYOffset`、
        /// `ModulePointToLocal`、`UpdateBlocks`、`BurstDeletedBlocks`、
        /// `FindBlockEventAtLocal` …… 现在只有这一处。
        /// </summary>
        internal float ContentTop
        {
            get { return RulerHeight - VerticalScrollOffset; }
        }
    }
}
