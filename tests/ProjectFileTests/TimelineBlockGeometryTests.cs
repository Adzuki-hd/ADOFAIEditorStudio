using System;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineBlockGeometry` 的块矩形与块宽度测试。
    ///
    /// ## 为什么抽它
    ///
    /// 搬移前，**一个块的像素矩形被算了四遍**：
    ///
    ///   · `UpdateBlocks`（画）        · `BurstDeletedBlocks`（删块粒子）
    ///   · `FindBlockEventAtLocal`（命中）· `SelectBlocksInRect`（框选）
    ///
    /// 前三处一字不差，**第四处少了一个 `- BlockGap`**。
    ///
    /// ## 那 4 像素差在哪
    ///
    /// `BlockGap`（4 像素）是**块与块之间留的空白**。老框选把这段空白
    /// 也算进了块的宽度里，于是框边界压在两个块之间的缝上时，
    /// 那个"没被碰到"的块也会被选中 —— 用户看着像"选了个看不见的东西"。
    ///
    /// 所以统一到**绘制那一版**（宽度含 gap 扣减）是修 bug，不是改行为。
    /// 这条差异由 `TestMarqueeUsesDrawnWidth` 钉住。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineBlockGeometryTests
    {
        internal static void Run()
        {
            TestWidthSubtractsGap();
            TestWidthHasMinimum();
            TestHeightFollowsRowStride();
            TestLeftAndTop();
            TestRightAndBottom();
            TestMatchesLegacyFormulasExactly();
            TestMarqueeUsesDrawnWidth();
            TestDrawnWidthMatchesComputeWidth();
            TestDrawnHeightMatchesComputeHeight();
            TestCameraZoomScalesGapAndMinimums();
        }

        /// <summary>
        /// 老公式里的 `Mathf.Max(1f, x)` / `Mathf.Max(a, b)` 的等价复刻。
        ///
        /// 纯函数类不引用 Unity，所以这里自己写。**NaN 行为和 `Mathf` 一致**
        /// （Unity 的 `Mathf.Max` 是 `a > b ? a : b`，NaN 参与比较恒假，
        /// 于是 `Mathf.Max(64f, NaN)` 返回 NaN；下面这个写法同样返回 NaN）。
        /// </summary>
        private static float Max(float a, float b)
        {
            return a > b ? a : b;
        }

        private static float Max1(float value)
        {
            return value < 1f ? 1f : value;
        }

        // ------------------------------------------------------------ 宽度

        private static void TestWidthSubtractsGap()
        {
            // 时长 1 秒、每秒 100 像素 → 100 像素，减掉 4 像素的缝 = 96。
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            TimelineBlockRect rect = TimelineBlockGeometry.Compute(0f, 1f, 0, viewport);
            Program.CheckNear(96f, rect.Width, 0.0001f,
                "宽度：时长×缩放 − 块间缝");
        }

        private static void TestWidthHasMinimum()
        {
            // 0 时长的事件也要看得见、点得着 → 有最小宽度 64。
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            TimelineBlockRect point = TimelineBlockGeometry.Compute(0f, 0f, 0, viewport);
            Program.CheckNear(64f, point.Width, 0.0001f, "零时长：取最小宽度 64");

            // 名义宽度不足 64 时也取 64。
            TimelineBlockRect tiny = TimelineBlockGeometry.Compute(0f, 0.1f, 0, viewport);
            Program.CheckNear(64f, tiny.Width, 0.0001f, "名义宽度不足：取最小宽度 64");

            // 名义宽度（扣 gap 之前）刚好越过 64 时用名义值。
            TimelineBlockRect justOver = TimelineBlockGeometry.Compute(0f, 0.7f, 0, viewport);
            Program.CheckNear(66f, justOver.Width, 0.0001f, "扣完缝还够 64：用实际值");
        }

        // ------------------------------------------------------------ 高度

        private static void TestHeightFollowsRowStride()
        {
            // 块高 = 行距 − 缝，缝固定 4。
            TimelineViewport tight = new TimelineViewport(0f, 100f, 0f, 24f);
            Program.CheckNear(20f, TimelineBlockGeometry.Compute(0f, 1f, 0, tight).Height,
                0.0001f, "行距 24 → 块高 20");

            TimelineViewport medium = new TimelineViewport(0f, 100f, 0f, 30f);
            Program.CheckNear(26f, TimelineBlockGeometry.Compute(0f, 1f, 0, medium).Height,
                0.0001f, "行距 30 → 块高 26");

            TimelineViewport loose = new TimelineViewport(0f, 100f, 0f, 48f);
            Program.CheckNear(44f, TimelineBlockGeometry.Compute(0f, 1f, 0, loose).Height,
                0.0001f, "行距 48 → 块高 44");
        }

        // ------------------------------------------------------------ 位置

        private static void TestLeftAndTop()
        {
            TimelineViewport viewport = new TimelineViewport(10f, 100f, 17f, 24f);
            TimelineBlockRect rect = TimelineBlockGeometry.Compute(12.5f, 1f, 3, viewport);

            // 左 = (时间 − 视口起点) × 缩放 = (12.5 − 10) × 100 = 250
            Program.CheckNear(250f, rect.Left, 0.0001f, "左边界按时间换算");
            // 顶 = 内容原点 + 行号 × 行距 = (28 − 17) + 3 × 24 = 83
            Program.CheckNear(83f, rect.Top, 0.0001f, "上边界按行号换算");
        }

        private static void TestRightAndBottom()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            TimelineBlockRect rect = TimelineBlockGeometry.Compute(1f, 1f, 2, viewport);
            Program.CheckNear(rect.Left + rect.Width, rect.Right, 0.0001f, "右边界");
            Program.CheckNear(rect.Top + rect.Height, rect.Bottom, 0.0001f, "下边界");
        }

        // ------------------------------------------------------------ 保真

        /// <summary>
        /// **最关键的一条：新类和搬移前的公式必须逐位相同。**
        ///
        /// 这里把 `UpdateBlocks` / `BurstDeletedBlocks` / `FindBlockEventAtLocal`
        /// 三处（它们一字不差）的公式原样抄过来当期望值。
        /// </summary>
        private static void TestMatchesLegacyFormulasExactly()
        {
            float[] viewStarts = new float[] { 0f, 7.5f };
            float[] speeds = new float[] { 1f, 42f, 160f, 640f };
            float[] scrolls = new float[] { 0f, 31f };
            float[] strides = new float[] { 24f, 36f, 48f };
            float[] durations = new float[] { 0f, 0.25f, 1f, 4f, 30f };

            for (int a = 0; a < viewStarts.Length; a++)
            {
                for (int b = 0; b < speeds.Length; b++)
                {
                    for (int c = 0; c < scrolls.Length; c++)
                    {
                        for (int d = 0; d < strides.Length; d++)
                        {
                            for (int e = 0; e < durations.Length; e++)
                            {
                                float viewStart = viewStarts[a];
                                float pixelsPerSecond = speeds[b];
                                float verticalScrollOffset = scrolls[c];
                                float blockStridePixels = strides[d];
                                float duration = durations[e];

                                TimelineViewport viewport = new TimelineViewport(
                                    viewStart, pixelsPerSecond, verticalScrollOffset,
                                    blockStridePixels);

                                float time = 3.25f;
                                int row = 5;

                                // 老：UpdateBlocks / BurstDeletedBlocks / FindBlockEventAtLocal
                                float legacyLeft = (time - viewStart) * Max1(pixelsPerSecond);
                                float legacyWidth = Max(64f,
                                    duration * Max1(pixelsPerSecond) - 4f);
                                float legacyTop = (28f - verticalScrollOffset)
                                    + row * blockStridePixels;
                                float legacyHeight = Max(14f, blockStridePixels - 4f);

                                TimelineBlockRect rect = TimelineBlockGeometry.Compute(
                                    time, duration, row, viewport);

                                Program.CheckNear(legacyLeft, rect.Left, 0.0001f,
                                    "保真：左边界");
                                Program.CheckNear(legacyWidth, rect.Width, 0.0001f,
                                    "保真：宽度");
                                Program.CheckNear(legacyTop, rect.Top, 0.0001f,
                                    "保真：上边界");
                                Program.CheckNear(legacyHeight, rect.Height, 0.0001f,
                                    "保真：高度");
                            }
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------ 那 4 像素

        /// <summary>
        /// **框选必须按「画出来的样子」判定。**
        ///
        /// 老框选（`SelectBlocksInRect`）的宽度是 `Max(64, 时长×缩放)` ——
        /// **少减了 4 像素的缝**。于是框边界落在块之间的空白里时，
        /// 那个没被碰到的块也会被选中。
        ///
        /// 这里断言：新实现给出的是**绘制那一版**的宽度，
        /// 并且明确记下老框选会多出 4 像素 —— 免得以后有人以为"改宽了"是回归。
        /// </summary>
        private static void TestMarqueeUsesDrawnWidth()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            TimelineBlockRect rect = TimelineBlockGeometry.Compute(0f, 1f, 0, viewport);

            // 绘制那一版：100 − 4 = 96
            Program.CheckNear(96f, rect.Width, 0.0001f, "框选宽度 = 绘制宽度");

            // 老框选那一版：100（多出 4 像素的空白）
            float legacyMarqueeWidth = Max(64f, 1f * 100f);
            Program.CheckNear(100f, legacyMarqueeWidth, 0.0001f,
                "对照：老框选宽度多出 4 像素的空白");
            Program.CheckNear(4f, legacyMarqueeWidth - rect.Width, 0.0001f,
                "对照：两版正好差一个块间缝");
        }

        // ------------------------------------------------------------ 宽度入口

        /// <summary>
        /// `DrawnWidth` 是「画出来的宽度」这一个概念的**唯一入口**。
        ///
        /// 搬移前它在 `EditorTimelineView` 里有 **13 份**（重叠判定、推挤、
        /// 占位换算……全都在自己算一遍）。它们全都得和绘制那一版一致 ——
        /// 不一致就会出现"画出来不重叠、判定说重叠"这类怪事。
        ///
        /// 所以这里断言：`DrawnWidth` 和 `Compute` 给出的宽度**逐位相同**。
        /// </summary>
        private static void TestDrawnWidthMatchesComputeWidth()
        {
            float[] speeds = new float[] { 1f, 42f, 160f, 640f };
            float[] durations = new float[] { 0f, 0.25f, 1f, 4f, 30f };

            for (int b = 0; b < speeds.Length; b++)
            {
                for (int e = 0; e < durations.Length; e++)
                {
                    TimelineViewport viewport = new TimelineViewport(0f, speeds[b], 0f, 24f);
                    TimelineBlockRect rect = TimelineBlockGeometry.Compute(
                        0f, durations[e], 0, viewport);
                    Program.CheckNear(rect.Width,
                        TimelineBlockGeometry.DrawnWidth(durations[e], speeds[b]),
                        0.0001f,
                        "宽度入口和绘制那一版一致：时长=" + durations[e]
                        + " 缩放=" + speeds[b]);
                }
            }

            // 缩放为 0 的病态情况：取 1，不让所有块塌成一点。
            Program.CheckNear(64f, TimelineBlockGeometry.DrawnWidth(1f, 0f), 0.0001f,
                "宽度入口：缩放为 0 时按 1 算");
        }

        /// <summary>
        /// `DrawnHeight` 是「画出来的高度」这一个概念的入口。
        /// 必须和 `Compute` 给出的高度逐位相同。
        /// </summary>
        private static void TestDrawnHeightMatchesComputeHeight()
        {
            float[] strides = new float[] { 14f, 18f, 24f, 30f, 48f };

            for (int d = 0; d < strides.Length; d++)
            {
                TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, strides[d]);
                TimelineBlockRect rect = TimelineBlockGeometry.Compute(0f, 1f, 0, viewport);
                Program.CheckNear(rect.Height,
                    TimelineBlockGeometry.DrawnHeight(strides[d]), 0.0001f,
                    "高度入口和绘制那一版一致：行距=" + strides[d]);
            }
        }

        /// <summary>
        /// 镜头倍率连块间缝与最小宽高一起缩放：画出来的块整体等比放大/缩小，
        /// 不是只把时长乘大、缝和下限留在屏幕像素上。
        /// </summary>
        private static void TestCameraZoomScalesGapAndMinimums()
        {
            TimelineViewport zoom4 = new TimelineViewport(0f, 400f, 0f, 96f, 4f);
            TimelineBlockRect full = TimelineBlockGeometry.Compute(0f, 1f, 0, zoom4);
            Program.CheckNear(384f, full.Width, 0.0001f,
                "4× 镜头：1 秒块宽 = 400 − 16 缝");
            Program.CheckNear(80f, full.Height, 0.0001f,
                "4× 镜头：块高 = 96 − 16 缝");

            TimelineBlockRect point = TimelineBlockGeometry.Compute(0f, 0f, 0, zoom4);
            Program.CheckNear(256f, point.Width, 0.0001f,
                "4× 镜头：最小块宽 64 × 4");

            TimelineViewport zoom02 = new TimelineViewport(0f, 20f, 0f, 4.8f, 0.2f);
            TimelineBlockRect tiny = TimelineBlockGeometry.Compute(0f, 0f, 0, zoom02);
            Program.CheckNear(12.8f, tiny.Width, 0.0001f,
                "0.2× 镜头：最小块宽 64 × 0.2");
            Program.CheckNear(4f, tiny.Height, 0.0001f,
                "0.2× 镜头：块高 = 4.8 − 0.8 缝");
        }
    }
}
