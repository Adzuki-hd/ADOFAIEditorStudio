using System;

namespace ADOFAIEditorStudio.Preview.Timeline
{
    /// <summary>
    /// 一格在某一时刻的姿态。单位和谱面一致（缩放是百分点）。
    ///
    /// **不透明度不是 0~1，是没有上限的乘数因子。**
    /// 原生 `scrFloor.opacity` 原样写进 `material.SetFloat("_Alpha", opacity)`，
    /// 谱面写 `opacity: 400` 得到 4.0，和 `_Color.a` 相乘后被 GPU 饱和成 1.0
    /// —— 作者用这个手法把半透明颜色变成实心。钳到 1 会让轨道比原版暗。
    /// </summary>
    internal struct FloorPose
    {
        internal float X;
        internal float Y;
        internal float Rotation;
        internal float ScaleX;
        internal float ScaleY;
        internal float Opacity;
    }

    /// <summary>
    /// 一格的六个通道各自一条时间轴。
    ///
    /// **为什么要拆成六个。** 谱面里 `positionOffset: [8, null]` 这种写法
    /// 意思是「只改 X」，Y 轴要留给别的动画。把二维向量当一个整体处理，
    /// 就得在每个消费的地方单独判 null、单独决定「这个轴别动」——
    /// 那种散落各处的特判正是现在这一批 bug 的来源。
    ///
    /// 拆开之后，每个轴的行为和标量完全一样，`null` 在解析阶段就变成
    /// 「这个通道不加事件」，后面不需要再判。
    ///
    /// **这个类是纯函数。** 给定时间就出姿态，不读场景、不记历史。
    /// 拖动到任意位置、来回拖、跳着拖，同一个 `t` 永远同一个结果。
    /// </summary>
    internal sealed class FloorTrackState
    {
        internal readonly ChannelTimeline PositionX = new ChannelTimeline();
        internal readonly ChannelTimeline PositionY = new ChannelTimeline();
        internal readonly ChannelTimeline Rotation = new ChannelTimeline();
        internal readonly ChannelTimeline ScaleX = new ChannelTimeline();
        internal readonly ChannelTimeline ScaleY = new ChannelTimeline();
        internal readonly ChannelTimeline Opacity = new ChannelTimeline();

        private float baselineX;
        private float baselineY;
        private float baselineRotation;
        private float baselineScaleX = 100f;
        private float baselineScaleY = 100f;
        private float baselineOpacity = 1f;

        /// <summary>
        /// 这一格有没有任何事件。`Sort()` 里算一次，之后每帧读字段。
        ///
        /// 原来每帧调一次 <see cref="HasAnyEvent"/>，它要读六个 `Count` 属性；
        /// 2620 格 × 每帧 × 每帧好几次求值，这笔钱不值得重复付。
        /// </summary>
        private bool hasAnyEventCached;
        private bool hasAnyEventComputed;

        /// <summary>事件表变了没有 —— `Sort()` 之后要重算全部缓存。</summary>
        private void InvalidateCaches()
        {
            hasAnyEventComputed = false;
            hasCachedPose = false;
        }

        /// <summary>
        /// 设定基线：没有任何事件影响时这一格该有的样子。
        ///
        /// 基线来自游戏的烘焙结果（轨道本来摆在哪、原本多大），
        /// 所以在 Analyze 时抓一次，之后只读。
        /// </summary>
        internal void SetBaseline(float x, float y, float rotation,
            float scaleX, float scaleY, float opacity)
        {
            baselineX = x;
            baselineY = y;
            baselineRotation = rotation;
            baselineScaleX = scaleX;
            baselineScaleY = scaleY;
            baselineOpacity = opacity;
            // 基线进了求值，缓存里如果存过姿态就作废。
            hasCachedPose = false;
            hasAnyEventComputed = false;
        }

        // ---- 求值缓存 ----
        //
        // 播放头落在**事件间隙**里时，这一格的姿态是常量：一直是上一段
        // 跑完的终值，保持到下一条事件开始。本谱 2620 格里真正在插值的
        // 任何时候都只有几格，所以这个缓存能覆盖绝大部分求值。
        //
        // **为什么可以缓存**：这个类按设计是纯函数（见类注释），
        // `Sort()` 之后事件表不再变。缓存只存「某个常量区间内的输出」，
        // 换一个落在区间外的时间点进来照样走真求值。
        private FloorPose cachedPose;
        private bool hasCachedPose;
        private double cachedValidFrom;
        private double cachedValidUntil;

        internal FloorPose EvaluatePose(double t)
        {
            // **先查缓存区间，再谈判据。**
            //
            // 上一版把顺序弄反了：先跑 `TryGetConstantUntil`（六个通道各一次
            // 二分）判「能不能缓存」，再查缓存。于是每个**命中**的格仍然要
            // 付六次二分 —— 2620 格 × 6 = 15720 次/帧，和优化前几乎一样贵。
            // 实测 0.710 → 0.650，命中率 2619/2620 却几乎没省下东西。
            //
            // 正确的顺序是：缓存区间覆盖当前时刻就直接返回，判据一次都不跑。
            // 播放头在事件间隙里扫过时，每格的区间早就记好了，这里只剩
            // 两次比较 + 一次结构体拷贝。
            if (hasCachedPose && t >= cachedValidFrom && t < cachedValidUntil)
            {
                return cachedPose;
            }

            double until;
            if (TryGetConstantUntil(t, out until))
            {
                cachedPose = Evaluate(t);
                // 区间下界**不能**用精确的「上一条事件结束」—— 那要再走一次
                // 判据，得不偿失。播放头本来就在前进，从 `t` 起算已经够用；
                // 倒退时最多多算一次。
                cachedValidFrom = t;
                cachedValidUntil = until;
                hasCachedPose = true;
                return cachedPose;
            }

            // 有通道正在插值：值随 t 变，不缓存。**顺手把旧缓存作废** ——
            // 否则下一次查询可能落进一个已经不对的旧区间。
            hasCachedPose = false;
            return Evaluate(t);
        }

        /// <summary>这一格有没有任何通道被事件碰过。</summary>
        internal bool HasAnyEvent
        {
            get
            {
                if (!hasAnyEventComputed)
                {
                    hasAnyEventCached = PositionX.Count > 0 || PositionY.Count > 0
                        || Rotation.Count > 0 || ScaleX.Count > 0
                        || ScaleY.Count > 0 || Opacity.Count > 0;
                    hasAnyEventComputed = true;
                }
                return hasAnyEventCached;
            }
        }

        /// <summary>
        /// `t` 时刻这一格的姿态是不是常量，以及能保持到什么时候。
        ///
        /// 六个通道各自给出自己的「常量到何时」，取最小值 —— 只要有一个
        /// 通道还在插值，整格就不能缓存（姿态是六个通道一起决定的）。
        /// </summary>
        internal bool TryGetConstantUntil(double t, out double until)
        {
            until = double.PositiveInfinity;
            double channelUntil;
            if (!PositionX.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            if (!PositionY.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            if (!Rotation.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            if (!ScaleX.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            if (!ScaleY.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            if (!Opacity.TryGetConstantUntil(t, out channelUntil)) { return false; }
            if (channelUntil < until) { until = channelUntil; }
            return true;
        }

        /// <summary>
        /// 动画格每帧都要重写：原生效果会在求值之后覆盖变换，缓存值相等
        /// 并不能证明场景里现在还是那一份姿态。
        /// </summary>
        internal static bool MustWritePose(bool hasAnyEvent, bool hasLastPose, bool sameAsLastPose)
        {
            return hasAnyEvent || !hasLastPose || !sameAsLastPose;
        }

        /// <summary>所有通道排序。加完事件后调一次。</summary>
        internal void Sort()
        {
            PositionX.Sort();
            PositionY.Sort();
            Rotation.Sort();
            ScaleX.Sort();
            ScaleY.Sort();
            Opacity.Sort();
            InvalidateCaches();
        }

        /// <summary>这一格在 `t` 时刻的姿态。</summary>
        internal FloorPose Evaluate(double t)
        {
            FloorPose pose = default(FloorPose);
            pose.X = EvaluateChannel(PositionX, t, baselineX);
            pose.Y = EvaluateChannel(PositionY, t, baselineY);
            pose.Rotation = EvaluateChannel(Rotation, t, baselineRotation);
            pose.ScaleX = EvaluateChannel(ScaleX, t, baselineScaleX);
            pose.ScaleY = EvaluateChannel(ScaleY, t, baselineScaleY);
            pose.Opacity = EvaluateChannel(Opacity, t, baselineOpacity);
            return pose;
        }

        /// <summary>
        /// 求单个通道。没有事件影响时用基线。
        ///
        /// 这里用 `TryEvaluate` 的返回值而不是「值为零」，是因为零是
        /// 合法值（透明度 0、缩放 0 都常见），不能拿它当「没有事件」。
        /// </summary>
        private static float EvaluateChannel(ChannelTimeline channel, double t, float baseline)
        {
            float value;
            channel.TryEvaluate(t, baseline, out value);
            return value;
        }
    }
}
