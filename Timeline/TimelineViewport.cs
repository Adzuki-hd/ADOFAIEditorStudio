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
        /// <summary>默认（1×）标尺高度；实际快照按镜头倍率缩放。</summary>
        internal const float DefaultRulerHeight = 28f;

        /// <summary>镜头倍率的下限：0.2×。</summary>
        internal const float MinimumCameraZoom = 0.2f;

        /// <summary>镜头倍率的上限：6×。</summary>
        internal const float MaximumCameraZoom = 6f;

        /// <summary>镜头倍率默认值 / Ctrl+0 复位后的倍率。</summary>
        internal const float DefaultCameraZoom = 1f;

        /// <summary>视口最左边对应的谱面时间（秒）。</summary>
        internal readonly float ViewStartTime;

        /// <summary>
        /// 当前镜头下的有效像素比例（基础 pixelsPerSecond × cameraZoom）。
        /// **下限 1**，见构造。
        ///
        /// ## 为什么下限是 1
        ///
        /// 搬移前这里有**两版**：`ContentToViewportPoint` 那些写的是
        /// `Mathf.Max(1f, pixelsPerSecond)`，`CollectRuler` / 播放头 / 拖拽参考线
        /// 那些写的是**字段原值**（不取 max）。
        ///
        /// 查过了，两版在运行期**完全等价**：
        ///
        ///   · 基础 pixelsPerSecond 由 BPM 决定，镜头下限 0.2× 后仍大于 1。
        ///
        /// 这里统一取 max(1) 是更稳的那一版：万一哪天哪个路径把缩放写成 0，
        /// 取 max 的版本不会把所有块压成同一点。
        /// </summary>
        internal readonly float PixelsPerSecond;

        /// <summary>纵向滚动了多少像素（往下滚为正）。</summary>
        internal readonly float VerticalScrollOffset;

        /// <summary>行距（有效像素 = 基础行高 × 镜头倍率）。</summary>
        internal readonly float RowStride;

        /// <summary>当前镜头倍率（0.2×–6×）。</summary>
        internal readonly float CameraZoom;

        /// <summary>当前镜头下的标尺高度（默认 28 × 镜头倍率）。</summary>
        internal readonly float RulerHeight;

        internal TimelineViewport(float viewStartTime, float pixelsPerSecond,
            float verticalScrollOffset, float rowStride)
            : this(viewStartTime, pixelsPerSecond, verticalScrollOffset, rowStride, DefaultCameraZoom)
        {
        }

        internal TimelineViewport(float viewStartTime, float pixelsPerSecond,
            float verticalScrollOffset, float rowStride, float cameraZoom)
        {
            CameraZoom = cameraZoom > 0f ? cameraZoom : DefaultCameraZoom;
            RulerHeight = DefaultRulerHeight * CameraZoom;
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

    /// <summary>当前视口可见的纵向内容行区间，行号可为负、没有上下限。</summary>
    internal struct TimelineRowRange
    {
        internal readonly int FirstRow;
        internal readonly int LastRow;

        internal bool IsEmpty { get { return LastRow < FirstRow; } }

        internal int Count { get { return IsEmpty ? 0 : LastRow - FirstRow + 1; } }

        internal TimelineRowRange(int firstRow, int lastRow)
        {
            FirstRow = firstRow;
            LastRow = lastRow;
        }
    }

    /// <summary>
    /// 真正镜头缩放后的状态。只改镜头倍率和锚点换算出的平移位置，
    /// 基础 pixelsPerSecond / rowHeight 不在此结果里，也不会被改动。
    /// </summary>
    internal struct TimelineViewportCameraResult
    {
        internal readonly float ViewStartTime;
        internal readonly float VerticalScrollOffset;
        internal readonly float CameraZoom;

        internal TimelineViewportCameraResult(float viewStartTime, float verticalScrollOffset,
            float cameraZoom)
        {
            ViewStartTime = viewStartTime;
            VerticalScrollOffset = verticalScrollOffset;
            CameraZoom = cameraZoom;
        }
    }

    /// <summary>原点标记在二维镜头下的屏幕几何；倍率变化时文字、十字、菱形同倍率缩放。</summary>
    internal struct TimelineOriginMarkerGeometry
    {
        internal readonly float ArmHalfLength;
        internal readonly float StrokeHalfThickness;
        internal readonly float DiamondRadius;
        internal readonly float LabelOffsetX;
        internal readonly float LabelOffsetY;
        internal readonly float LabelWidth;
        internal readonly float LabelHeight;
        internal readonly float FontSize;

        internal TimelineOriginMarkerGeometry(float zoom)
        {
            ArmHalfLength = 9f * zoom;
            StrokeHalfThickness = 0.5f * zoom;
            DiamondRadius = 3f * zoom;
            LabelOffsetX = 12f * zoom;
            LabelOffsetY = -9f * zoom;
            LabelWidth = 64f * zoom;
            LabelHeight = 18f * zoom;
            FontSize = 11f * zoom;
        }
    }

    /// <summary>一帧指数平滑缩放的结果：本帧实际应用的对数倍率与剩余欠账。</summary>
    internal struct TimelineZoomSmoothingStep
    {
        internal readonly float AppliedLog;
        internal readonly float RemainingLog;

        internal TimelineZoomSmoothingStep(float appliedLog, float remainingLog)
        {
            AppliedLog = appliedLog;
            RemainingLog = remainingLog;
        }
    }

    /// <summary>一帧惯例性滚动：先按当前速度推进位移，再衰减出下一帧速度。</summary>
    internal struct TimelineInertialScrollStep
    {
        internal readonly float DisplacementPixels;
        internal readonly float Velocity;

        internal TimelineInertialScrollStep(float displacementPixels, float velocity)
        {
            DisplacementPixels = displacementPixels;
            Velocity = velocity;
        }
    }

    /// <summary>空白/中键平移后的视口快照（无边界）。</summary>
    internal struct TimelineViewportPanResult
    {
        internal readonly float ViewStartTime;
        internal readonly float VerticalScrollOffset;

        internal TimelineViewportPanResult(float viewStartTime, float verticalScrollOffset)
        {
            ViewStartTime = viewStartTime;
            VerticalScrollOffset = verticalScrollOffset;
        }
    }

    /// <summary>
    /// 画布式时间轴的二维镜头运算。纯函数，不依赖 Unity，由单测钉住：
    /// 单倍率同时作用于两轴、指针下的时间与内容行不变、镜头位置无边界。
    /// </summary>
    internal static class TimelineViewportNavigation
    {
        private static float Clamp(float value, float minimum, float maximum)
        {
            return value < minimum ? minimum : (value > maximum ? maximum : value);
        }

        private static float EffectivePixelsPerSecond(float pixelsPerSecond)
        {
            return pixelsPerSecond < 1f ? 1f : pixelsPerSecond;
        }

        private static float EffectiveRowStride(float rowStride)
        {
            return rowStride < 1f ? 1f : rowStride;
        }

        internal static float ClampCameraZoom(float cameraZoom)
        {
            return Clamp(cameraZoom, TimelineViewport.MinimumCameraZoom,
                TimelineViewport.MaximumCameraZoom);
        }

        internal const float OriginTopInset = 72f;

        internal static float OriginViewStartTime(float viewportWidthPixels,
            float effectivePixelsPerSecond)
        {
            return CenteredPlayheadViewStart(0f, viewportWidthPixels,
                effectivePixelsPerSecond);
        }

        internal static float OriginVerticalScrollOffset()
        {
            return -OriginTopInset;
        }

        internal static TimelineRowRange VisibleRowRange(float verticalScrollOffset,
            float rulerHeight, float bodyHeight, float rowStride)
        {
            float stride = EffectiveRowStride(rowStride);
            if (float.IsNaN(stride) || float.IsInfinity(stride)
                || float.IsNaN(verticalScrollOffset) || float.IsInfinity(verticalScrollOffset)
                || float.IsNaN(rulerHeight) || float.IsNaN(bodyHeight)
                || bodyHeight <= rulerHeight)
            {
                return new TimelineRowRange(0, -1);
            }
            double first = Math.Floor((double)verticalScrollOffset / stride);
            double last = Math.Ceiling(((double)verticalScrollOffset + bodyHeight - rulerHeight) / stride) - 1d;
            if (first < int.MinValue || last > int.MaxValue || last < int.MinValue || first > int.MaxValue)
            {
                return new TimelineRowRange(0, -1);
            }
            return new TimelineRowRange((int)first, (int)last);
        }

        /// <summary>
        /// 以屏幕锚点缩放镜头。指针下的谱面时间与内容行保持不变；镜头位置不夹边界。
        /// </summary>
        internal static TimelineViewportCameraResult ZoomAtPoint(
            float cameraZoom, float viewStartTime, float verticalScrollOffset,
            float basePixelsPerSecond, float baseRowHeight,
            float anchorX, float anchorY, float factor)
        {
            float oldZoom = ClampCameraZoom(cameraZoom);
            float newZoom = ClampCameraZoom(oldZoom * factor);
            if (newZoom == oldZoom)
            {
                return new TimelineViewportCameraResult(viewStartTime, verticalScrollOffset, oldZoom);
            }

            float oldPixels = EffectivePixelsPerSecond(basePixelsPerSecond * oldZoom);
            float newPixels = EffectivePixelsPerSecond(basePixelsPerSecond * newZoom);

            float anchorTime = viewStartTime + anchorX / oldPixels;
            float newStart = anchorTime - anchorX / newPixels;

            float oldStride = EffectiveRowStride(baseRowHeight * oldZoom);
            float newStride = EffectiveRowStride(baseRowHeight * newZoom);
            float oldRuler = TimelineViewport.DefaultRulerHeight * oldZoom;
            float newRuler = TimelineViewport.DefaultRulerHeight * newZoom;
            float anchorRow = (anchorY - oldRuler + verticalScrollOffset) / oldStride;
            float newScroll = newRuler + anchorRow * newStride - anchorY;

            return new TimelineViewportCameraResult(newStart, newScroll, newZoom);
        }

        /// <summary>
        /// 拖动画布平移镜头。方向与旧实现一致：向右拖内容跟着向右，纵向向下拖滚动偏移增大。
        /// 镜头位置允许移出内容范围，这里不做边界夹取。
        /// </summary>
        internal static TimelineViewportPanResult Pan(
            float viewStartTime, float verticalScrollOffset, float effectivePixelsPerSecond,
            float dragDeltaX, float dragDeltaY)
        {
            float newStart = viewStartTime - dragDeltaX
                / EffectivePixelsPerSecond(effectivePixelsPerSecond);
            float newScroll = verticalScrollOffset + dragDeltaY;
            return new TimelineViewportPanResult(newStart, newScroll);
        }

        /// <summary>固定播放头居中时视图起点（让播放头落在视口正中）。</summary>
        internal static float CenteredPlayheadViewStart(float playheadSeconds,
            float viewportWidthPixels, float effectivePixelsPerSecond)
        {
            float width = viewportWidthPixels < 1f ? 1f : viewportWidthPixels;
            return playheadSeconds - width / EffectivePixelsPerSecond(effectivePixelsPerSecond) * 0.5f;
        }

        /// <summary>
        /// 固定播放头是视图不变量：播放、暂停、手动导航和缩放中都必须居中。
        /// 鼠标拖动不改播放位置，也不能把它带离中心；只有播放、跳转与滚轮导航推进时间。
        /// </summary>
        internal static bool ShouldFollowFixedPlayhead(bool centeredPlayhead,
            bool playing, bool wasPlayingLastFrame, bool scrubbing)
        {
            return centeredPlayhead;
        }

        internal static TimelineOriginMarkerGeometry OriginMarkerGeometry(float cameraZoom)
        {
            if (float.IsNaN(cameraZoom) || float.IsInfinity(cameraZoom))
            {
                return new TimelineOriginMarkerGeometry(TimelineViewport.DefaultCameraZoom);
            }
            return new TimelineOriginMarkerGeometry(ClampCameraZoom(cameraZoom));
        }

        /// <summary>
        /// 按调用方给出的跟随状态把固定播放头放到视口正中；是否跟随由
        /// <see cref="ShouldFollowFixedPlayhead"/> 决定，不能仅凭固定模式就调用。
        /// </summary>
        internal static float ResolveFixedPlayheadViewStart(bool fixedPlayhead,
            float currentViewStart, float playheadSeconds, float viewportWidthPixels,
            float effectivePixelsPerSecond)
        {
            if (!fixedPlayhead)
            {
                return currentViewStart;
            }
            return CenteredPlayheadViewStart(playheadSeconds, viewportWidthPixels,
                effectivePixelsPerSecond);
        }

        /// <summary>固定模式下 Shift+横向滚轮的播放头目标时间；像素位移反向换算并夹在片头与末尾。</summary>
        internal static float FixedPlayheadScrubTarget(float playheadSeconds,
            float dragDeltaPixels, float effectivePixelsPerSecond,
            float maximumTimelineSeconds)
        {
            float secondsPerPixel = 1f / EffectivePixelsPerSecond(effectivePixelsPerSecond);
            float target = playheadSeconds - dragDeltaPixels * secondsPerPixel;
            float maximum = maximumTimelineSeconds < 0f ? 0f : maximumTimelineSeconds;
            if (target < 0f)
            {
                return 0f;
            }
            return target > maximum ? maximum : target;
        }

        /// <summary>
        /// 推进一帧滚轮惯性：位移读取本帧开始时的速度，速度只为下一帧做指数衰减。
        /// 只要视图发生了位移就绝不因此清零速度；是否停稳只由衰减后的收尾阈值决定。
        /// </summary>
        internal static TimelineInertialScrollStep AdvanceInertialScroll(float velocity,
            float deltaSeconds, float decayPerSecond, float stopVelocity)
        {
            if (float.IsNaN(velocity) || float.IsInfinity(velocity))
            {
                return new TimelineInertialScrollStep(0f, 0f);
            }
            if (velocity == 0f || float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds)
                || deltaSeconds <= 0f)
            {
                return new TimelineInertialScrollStep(0f, velocity);
            }
            float displacement = velocity * deltaSeconds;
            float nextVelocity = AdvanceScrollVelocity(
                velocity, deltaSeconds, decayPerSecond, stopVelocity);
            if (float.IsNaN(displacement) || float.IsInfinity(displacement)
                || float.IsNaN(nextVelocity) || float.IsInfinity(nextVelocity))
            {
                return new TimelineInertialScrollStep(0f, 0f);
            }
            return new TimelineInertialScrollStep(displacement, nextVelocity);
        }

        /// <summary>横向滚轮惯性的速度衰减与收尾阈值（像素/秒），负方向保持符号。</summary>
        internal static float AdvanceScrollVelocity(float velocity, float deltaSeconds,
            float decayPerSecond, float stopVelocity)
        {
            if (velocity == 0f)
            {
                return 0f;
            }
            if (deltaSeconds > 0f)
            {
                velocity *= (float)Math.Exp(-deltaSeconds * Math.Max(0f, decayPerSecond));
            }
            return Math.Abs(velocity) <= Math.Max(0f, stopVelocity) ? 0f : velocity;
        }

        /// <summary>普通滚轮相对旧 1.1×/格的比例，与 Ctrl+右键拖动共用 3× 灵敏度。</summary>
        internal const float WheelZoomSensitivity = CtrlRightDragZoomSensitivity;

        internal const float WheelZoomSmoothSpeed = 30f;
        internal const float WheelZoomSettleEpsilonLog = 0.0001f;

        internal static TimelineZoomSmoothingStep AdvanceZoomSmoothing(float pendingLog,
            float deltaSeconds, float speed, float maxStepLog, float settleEpsilonLog)
        {
            if (float.IsNaN(pendingLog) || float.IsInfinity(pendingLog))
            {
                return new TimelineZoomSmoothingStep(0f, 0f);
            }
            if (pendingLog == 0f)
            {
                return new TimelineZoomSmoothingStep(0f, 0f);
            }
            if (float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds)
                || deltaSeconds <= 0f)
            {
                return new TimelineZoomSmoothingStep(0f, pendingLog);
            }
            if (float.IsNaN(speed) || float.IsInfinity(speed) || speed <= 0f)
            {
                return new TimelineZoomSmoothingStep(0f, pendingLog);
            }
            float settle = float.IsNaN(settleEpsilonLog) || settleEpsilonLog < 0f
                ? 0f : settleEpsilonLog;
            if (Math.Abs(pendingLog) <= settle)
            {
                return new TimelineZoomSmoothingStep(pendingLog, 0f);
            }
            float fraction = 1f - (float)Math.Exp(-deltaSeconds * speed);
            if (float.IsNaN(fraction) || fraction <= 0f)
            {
                return new TimelineZoomSmoothingStep(0f, pendingLog);
            }
            float step = pendingLog * fraction;
            if (maxStepLog > 0f)
            {
                if (step > maxStepLog)
                {
                    step = maxStepLog;
                }
                else if (step < -maxStepLog)
                {
                    step = -maxStepLog;
                }
            }
            float remaining = pendingLog - step;
            if (Math.Abs(remaining) <= settle)
            {
                return new TimelineZoomSmoothingStep(pendingLog, 0f);
            }
            return new TimelineZoomSmoothingStep(step, remaining);
        }

        /// <summary>
        /// 普通滚轮每单位滚轮量的即时缩放倍率。向上滚（正值）放大、向下滚（负值）缩小；
        /// 对数指数按 WheelZoomSensitivity 等比放大，0 与非法输入不改变倍率。
        /// </summary>
        internal const float WheelZoomAccelerationWindow = 0.22f;
        internal const float WheelZoomAccelerationStepPerNotch = 0.25f;
        internal const float WheelZoomMaxAccelerationBoost = 2f;

        internal static float ZoomFactorForWheelDelta(float wheelDelta)
        {
            return ZoomFactorForWheelDelta(wheelDelta, 1f);
        }

        internal static float ZoomFactorForWheelDelta(float wheelDelta, float accelerationBoost)
        {
            if (float.IsNaN(wheelDelta) || float.IsInfinity(wheelDelta))
            {
                return 1f;
            }
            float boost = float.IsNaN(accelerationBoost) || float.IsInfinity(accelerationBoost)
                ? 1f : Math.Max(1f, Math.Min(WheelZoomMaxAccelerationBoost, accelerationBoost));
            double exponent = Math.Max(-40.0, Math.Min(40.0,
                wheelDelta * WheelZoomSensitivity * boost));
            return (float)Math.Pow(1.1, exponent);
        }

        /// <summary>
        /// 连续同向滚轮的响应增益（带方向）：首格为 1，短间隔内每滚一格加 0.25，
        /// 封顶 2；反向、停顿超过加速窗口或非法间隔立即回到 1。
        /// </summary>
        internal static float ResolveWheelZoomBoost(float previousSignedBoost,
            float wheelDelta, float elapsedSeconds)
        {
            if (float.IsNaN(wheelDelta) || float.IsInfinity(wheelDelta) || wheelDelta == 0f)
            {
                return 0f;
            }
            float direction = wheelDelta > 0f ? 1f : -1f;
            bool sameDirection = previousSignedBoost * direction > 0f
                && !float.IsNaN(previousSignedBoost) && !float.IsInfinity(previousSignedBoost);
            bool rapid = elapsedSeconds >= 0f && !float.IsNaN(elapsedSeconds)
                && elapsedSeconds <= WheelZoomAccelerationWindow;
            if (!sameDirection || !rapid)
            {
                return direction;
            }
            float previous = Math.Max(1f, Math.Abs(previousSignedBoost));
            float added = WheelZoomAccelerationStepPerNotch * Math.Abs(wheelDelta);
            float magnitude = Math.Min(WheelZoomMaxAccelerationBoost, previous + added);
            return direction * magnitude;
        }

        internal static float ZoomFactorForDragPixels(float dragDeltaPixels)
        {
            if (float.IsNaN(dragDeltaPixels) || float.IsInfinity(dragDeltaPixels))
            {
                return 1f;
            }
            double exponent = Math.Max(-40.0, Math.Min(40.0, dragDeltaPixels / 60.0));
            return (float)Math.Pow(1.1, exponent);
        }

        /// <summary>Ctrl+右键拖动相对中键拖动的灵敏度：原基线 3 倍（比 1.5 × 时再加一倍）。</summary>
        internal const float CtrlRightDragZoomSensitivity = 3f;

        internal static float ZoomFactorForCtrlRightDragPixels(float dragDeltaPixels)
        {
            if (float.IsNaN(dragDeltaPixels) || float.IsInfinity(dragDeltaPixels))
            {
                return 1f;
            }
            double exponent = Math.Max(-40.0, Math.Min(40.0,
                dragDeltaPixels / 60.0 * CtrlRightDragZoomSensitivity));
            return (float)Math.Pow(1.1, exponent);
        }

        /// <summary>
        /// 只有自由播放头才接受鼠标拖动定位；固定模式的播放位置由播放、跳转和滚轮导航推进，
        /// 鼠标在标尺或画布上拖动都不能改它。
        /// </summary>
        internal static bool AllowsPointerScrub(bool centeredPlayhead)
        {
            return !centeredPlayhead;
        }

        /// <summary>固定播放头在视口中的精确屏幕横坐标：只由可用宽度决定，不经过时间乘除。</summary>
        internal static float CenteredPlayheadX(float viewportWidth)
        {
            float width = viewportWidth < 1f || float.IsNaN(viewportWidth) || float.IsInfinity(viewportWidth)
                ? 1f
                : viewportWidth;
            return width * 0.5f;
        }

        /// <summary>
        /// 播放头绘制几何的唯一解析入口。固定模式是屏幕上的静态像素标识：位置与尺寸完全不读
        /// 播放时间和镜头倍率；自由模式保留原来的缩放绘制规则。
        /// </summary>
        internal static TimelinePlayheadGeometry ResolvePlayheadGeometry(
            bool fixedToViewport, float playheadX, float viewportWidth, float cameraZoom)
        {
            if (fixedToViewport)
            {
                float center = CenteredPlayheadX(viewportWidth);
                const float coreWidth = TimelinePlayheadGeometry.BaseCoreThickness;
                const float handleWidth = TimelinePlayheadGeometry.BaseHandleWidth;
                return new TimelinePlayheadGeometry(
                    center - coreWidth * 0.5f,
                    coreWidth,
                    center - handleWidth * 0.5f,
                    handleWidth,
                    TimelinePlayheadGeometry.BaseHandleHeight,
                    TimelinePlayheadGeometry.BaseHandleCornerRadius);
            }

            float zoom = cameraZoom < 0.1f ? 0.1f : cameraZoom;
            float anchor = (float)Math.Floor(playheadX);
            float scaledCoreWidth = TimelinePlayheadGeometry.BaseCoreThickness * zoom;
            float scaledHandleWidth = TimelinePlayheadGeometry.BaseHandleWidth * zoom;
            float coreLeft = anchor + 0.5f * zoom;
            return new TimelinePlayheadGeometry(
                coreLeft,
                scaledCoreWidth,
                anchor - (scaledHandleWidth - scaledCoreWidth) * 0.5f,
                scaledHandleWidth,
                TimelinePlayheadGeometry.BaseHandleHeight * zoom,
                TimelinePlayheadGeometry.BaseHandleCornerRadius * zoom);
        }
    }

    internal struct TimelinePlayheadGeometry
    {
        internal const float BaseCoreThickness = 2f;
        internal const float BaseHandleWidth = 11f;
        internal const float BaseHandleHeight = 9f;
        internal const float BaseHandleCornerRadius = 2.5f;

        internal readonly float CenterX;
        internal readonly float CoreLeft;
        internal readonly float CoreWidth;
        internal readonly float HandleLeft;
        internal readonly float HandleWidth;
        internal readonly float HandleHeight;
        internal readonly float CornerRadius;

        internal TimelinePlayheadGeometry(float coreLeft, float coreWidth, float handleLeft,
            float handleWidth, float handleHeight, float cornerRadius)
        {
            CenterX = coreLeft + coreWidth * 0.5f;
            CoreLeft = coreLeft;
            CoreWidth = coreWidth;
            HandleLeft = handleLeft;
            HandleWidth = handleWidth;
            HandleHeight = handleHeight;
            CornerRadius = cornerRadius;
        }
    }
}
