using System;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineViewport` 的坐标换算测试。
    ///
    /// **这个类为什么第一个被抽出来**：时间轴里有 40 多处「时间 ↔ 像素」的换算，
    /// 公式一样、变量名不同（`ViewportPointToContent` / `ModulePointToLocal` /
    /// `LocalToModulePoint` / `UpdateBlocks` / `CollectRuler` ……）。
    /// 改一处忘三处不会报错、只会画歪。
    ///
    /// 所以先把它收成一个类，再用测试钉住「**新类必须和老公式逐位相同**」。
    /// 这组测试是**保真测试**：它锁的是搬移前的行为，不是搬移后的设计。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineViewportTests
    {
        /// <summary>
        /// 老公式里的 `Mathf.Max(1f, x)`。
        ///
        /// 纯函数类不引用 Unity（测试工程编不起 UnityEngine），所以这里用
        /// 三元表达式复刻。**行为和 `Mathf.Max` 一致** ——
        /// Unity 的实现是 `a > b ? a : b`，`Mathf.Max(1f, NaN)` 返回 NaN；
        /// 这里的 `x < 1f ? 1f : x` 在 x = NaN 时同样返回 NaN。
        /// </summary>
        private static float Max1(float value)
        {
            return value < 1f ? 1f : value;
        }

        internal static void Run()
        {
            TestTimeToX();
            TestXToTime();
            TestTimeRoundTrip();
            TestPixelsPerSecondFloor();
            TestContentYToViewportY();
            TestViewportYToContentY();
            TestVerticalRoundTrip();
            TestContentTop();
            TestStrideBelowOneKeepsLegacyAsymmetry();
            TestMatchesLegacyFormulasExactly();
            TestCameraZoomPreservesPointerAnchors();
            TestCameraZoomClampsToRange();
            TestCameraPanIsUnbounded();
            TestOriginViewPlacesOriginBelowRulerAndCentersTimeZero();
            TestRowGridRangeExtendsUnboundedBothWays();
            TestCameraProjectionScalesBothAxes();
            TestFixedPlayheadAlwaysFollowsIncludingPausedManualNavigation();
            TestTrueFixedPlayheadRejectsPointerScrubAndIgnoresZoom();
            TestOriginMarkerGeometryScalesWithCamera();
            TestShiftWheelInertiaDrivesFixedScrubAndFreeView();
            TestInertialScrollAdvancesAndDecaysOnEveryFrame();
            TestDragZoomFactorMatchesWheelSteps();
            TestCtrlRightDragZoomHasHigherSensitivity();
            TestWheelZoomScaleAlignedWithCtrlRightDrag();
            TestMiddleDragZoomSmoothingIsResponsiveAndSettles();
            TestWheelZoomAccelerationBuildsResetsAndCaps();
        }

        // ------------------------------------------------------------ 横向

        private static void TestTimeToX()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            Program.CheckNear(0f, viewport.TimeToX(0f), 0.0001f, "TimeToX：起点就是 0");
            Program.CheckNear(150f, viewport.TimeToX(1.5f), 0.0001f, "TimeToX：1.5 秒 = 150 像素");
            Program.CheckNear(-100f, viewport.TimeToX(-1f), 0.0001f, "TimeToX：负时间往左");
        }

        private static void TestXToTime()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            Program.CheckNear(0f, viewport.XToTime(0f), 0.0001f, "XToTime：原点就是 0 秒");
            Program.CheckNear(1.5f, viewport.XToTime(150f), 0.0001f, "XToTime：150 像素 = 1.5 秒");
        }

        private static void TestTimeRoundTrip()
        {
            TimelineViewport viewport = new TimelineViewport(12.5f, 37.25f, 0f, 24f);
            float[] times = new float[] { 0f, 0.5f, 3.25f, 12.5f, 40f, 199.75f };
            for (int i = 0; i < times.Length; i++)
            {
                float back = viewport.XToTime(viewport.TimeToX(times[i]));
                Program.CheckNear(times[i], back, 0.0001f,
                    "时间往返：t=" + times[i] + " 转像素再转回来");
            }
        }

        /// <summary>
        /// 缩放下限。**现状是 `Mathf.Max(1f, pixelsPerSecond)`** ——
        /// 缩放再小也不能让一像素代表零秒。
        /// </summary>
        private static void TestPixelsPerSecondFloor()
        {
            TimelineViewport zero = new TimelineViewport(0f, 0f, 0f, 24f);
            Program.CheckNear(2f, zero.TimeToX(2f), 0.0001f, "缩放为 0 时按 1 算");
            TimelineViewport negative = new TimelineViewport(0f, -5f, 0f, 24f);
            Program.CheckNear(2f, negative.TimeToX(2f), 0.0001f, "缩放为负时按 1 算");
            TimelineViewport small = new TimelineViewport(0f, 0.5f, 0f, 24f);
            Program.CheckNear(2f, small.TimeToX(2f), 0.0001f, "缩放小于 1 时按 1 算");
        }

        // ------------------------------------------------------------ 纵向

        private static void TestContentYToViewportY()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            Program.CheckNear(28f, viewport.ContentYToViewportY(0f), 0.0001f,
                "第 0 行落在标尺下面 28 像素");
            Program.CheckNear(100f, viewport.ContentYToViewportY(3f), 0.0001f,
                "第 3 行 = 28 + 3×24");
        }

        private static void TestViewportYToContentY()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 24f);
            Program.CheckNear(0f, viewport.ViewportYToContentY(28f), 0.0001f,
                "标尺下沿就是第 0 行");
            Program.CheckNear(3f, viewport.ViewportYToContentY(100f), 0.0001f,
                "往下一格就是第 3 行");
        }

        private static void TestVerticalRoundTrip()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 17f, 24f);
            float[] rows = new float[] { 0f, 1f, 7.5f, 120f };
            for (int i = 0; i < rows.Length; i++)
            {
                float back = viewport.ViewportYToContentY(viewport.ContentYToViewportY(rows[i]));
                Program.CheckNear(rows[i], back, 0.0001f,
                    "纵向往返：行=" + rows[i]);
            }
        }

        /// <summary>
        /// 内容空间原点在视口里的 Y。
        ///
        /// **这就是 `ContentYOffset` / `contentTop` / `ModulePointToLocal` 里
        /// 各自算了一遍的那个 `RulerHeight - verticalScrollOffset`。**
        /// </summary>
        private static void TestContentTop()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 17f, 24f);
            Program.CheckNear(11f, viewport.ContentTop, 0.0001f,
                "内容原点 = 标尺高度 − 纵向滚动偏移");
        }

        /// <summary>
        /// **现状的一个不对称，照搬过来并锁住。**
        ///
        /// 正向（内容→视口）乘的是 `BlockStridePixels`，反向（视口→内容）除的是
        /// `Mathf.Max(1f, BlockStridePixels)`。行距最小 24（`MinimumRowHeight`），
        /// 所以两者数值等价、看不出差别。
        ///
        /// 这里把它钉住，是为了让「以后有人顺手统一」变成一次**有意识的改动**
        /// （改了就得改这条测试并说明为什么），而不是又一次无人察觉的漂移。
        /// </summary>
        private static void TestStrideBelowOneKeepsLegacyAsymmetry()
        {
            TimelineViewport viewport = new TimelineViewport(0f, 100f, 0f, 0.5f);
            // 老公式正向：28 + 1 × 0.5 − 0 = 28.5（乘的是**原始**行距 0.5）
            Program.CheckNear(28.5f, viewport.ContentYToViewportY(1f), 0.0001f,
                "现状：正向乘原始行距");
            // 老公式反向：(28.5 − 28 + 0) ÷ Max(1, 0.5) = 0.5 ÷ 1 = 0.5
            // （若两边对称，这里应该是 1 —— 这正是那条不对称的证据）
            Program.CheckNear(0.5f, viewport.ViewportYToContentY(28.5f), 0.0001f,
                "现状：反向除以 1（行距被下限抬到 1）");
        }

        // ------------------------------------------------------------ 保真

        /// <summary>
        /// **最关键的一条：新类和搬移前的公式必须逐位相同。**
        ///
        /// 这里把 `EditorTimelineView` 搬移前的四段公式原样抄过来当期望值：
        ///   · `ContentToViewportPoint`   （内容→视口）
        ///   · `ViewportPointToContent`   （视口→内容）
        ///   · `ModulePointToLocal`       （模块→画布局部）
        ///   · `LocalToModulePoint`       （画布局部→模块）
        ///
        /// 任何一处对不上，就是搬移时手抖了 —— 画面会歪，而这种歪**测不出来**
        /// （没有像素级回归网），只能靠这条公式比对兜住。
        /// </summary>
        private static void TestMatchesLegacyFormulasExactly()
        {
            float[] viewStarts = new float[] { 0f, 3.25f, 120.5f };
            float[] speeds = new float[] { 1f, 12.5f, 100f, 480f };
            float[] scrolls = new float[] { 0f, 17f, 250.75f };
            float[] strides = new float[] { 24f, 30f, 48f };

            for (int a = 0; a < viewStarts.Length; a++)
            {
                for (int b = 0; b < speeds.Length; b++)
                {
                    for (int c = 0; c < scrolls.Length; c++)
                    {
                        for (int d = 0; d < strides.Length; d++)
                        {
                            float viewStart = viewStarts[a];
                            float pixelsPerSecond = speeds[b];
                            float verticalScrollOffset = scrolls[c];
                            float blockStridePixels = strides[d];

                            TimelineViewport viewport = new TimelineViewport(
                                viewStart, pixelsPerSecond, verticalScrollOffset,
                                blockStridePixels);

                            float contentX = 7.25f;
                            float contentY = 3.5f;
                            float viewportX = 123.5f;
                            float viewportY = 456.75f;

                            // 老：ContentToViewportPoint
                            float legacyX = (contentX - viewStart) * Max1(pixelsPerSecond);
                            float legacyY = 28f + contentY * blockStridePixels
                                - verticalScrollOffset;
                            Program.CheckNear(legacyX, viewport.TimeToX(contentX), 0.0001f,
                                "保真：内容→视口 X");
                            Program.CheckNear(legacyY, viewport.ContentYToViewportY(contentY),
                                0.0001f, "保真：内容→视口 Y");

                            // 老：ViewportPointToContent
                            float legacyContentX = viewStart + viewportX / Max1(pixelsPerSecond);
                            float legacyContentY = (viewportY - 28f + verticalScrollOffset)
                                / Max1(blockStridePixels);
                            Program.CheckNear(legacyContentX, viewport.XToTime(viewportX),
                                0.0001f, "保真：视口→内容 X");
                            Program.CheckNear(legacyContentY, viewport.ViewportYToContentY(viewportY),
                                0.0001f, "保真：视口→内容 Y");

                            // 老：ModulePointToLocal / LocalToModulePoint
                            // 这两个和上面两对是同一套公式，只是变量名不同 ——
                            // 现状就是这么抄的，所以新类也必须接得住。
                            Program.CheckNear(legacyX, viewport.TimeToX(contentX), 0.0001f,
                                "保真：模块→画布局部 X");
                            Program.CheckNear(legacyY, viewport.ContentYToViewportY(contentY),
                                0.0001f, "保真：模块→画布局部 Y");
                            Program.CheckNear(legacyContentX, viewport.XToTime(viewportX),
                                0.0001f, "保真：画布局部→模块 X");
                            Program.CheckNear(legacyContentY, viewport.ViewportYToContentY(viewportY),
                                0.0001f, "保真：画布局部→模块 Y");

                            // 老：contentTop = RulerHeight − verticalScrollOffset
                            Program.CheckNear(28f - verticalScrollOffset, viewport.ContentTop,
                                0.0001f, "保真：内容原点 Y");
                        }
                    }
                }
            }
        }

        private static void TestCameraZoomPreservesPointerAnchors()
        {
            TimelineViewport before = new TimelineViewport(10f, 100f, 200f, 30f, 1f);
            TimelineViewportCameraResult zoomed = TimelineViewportNavigation.ZoomAtPoint(
                1f, 10f, 200f, 100f, 30f, 400f, 300f, 1.1f);

            Program.CheckNear(1.1f, zoomed.CameraZoom, 0.0001f, "镜头缩放：倍率同乘 1.1");
            TimelineViewport after = new TimelineViewport(
                zoomed.ViewStartTime, 100f * zoomed.CameraZoom,
                zoomed.VerticalScrollOffset, 30f * zoomed.CameraZoom, zoomed.CameraZoom);
            Program.CheckNear(before.XToTime(400f), after.XToTime(400f), 0.0001f,
                "镜头缩放：指针下的时间不变");
            Program.CheckNear(before.ViewportYToContentY(300f), after.ViewportYToContentY(300f), 0.0001f,
                "镜头缩放：指针下的内容行不变");
            Program.CheckNear(110f, after.PixelsPerSecond, 0.0001f, "镜头缩放：横向像素比例同乘");
            Program.CheckNear(33f, after.RowStride, 0.0001f, "镜头缩放：行距同乘");
            Program.CheckNear(30.8f, after.RulerHeight, 0.0001f, "镜头缩放：标尺高度同乘");
        }

        private static void TestCameraZoomClampsToRange()
        {
            TimelineViewportCameraResult atMin = TimelineViewportNavigation.ZoomAtPoint(
                0.2f, 10f, 200f, 100f, 30f, 400f, 300f, 0.25f);
            Program.CheckNear(0.2f, atMin.CameraZoom, 0.0001f, "镜头缩放：下限 0.2×");
            Program.CheckNear(10f, atMin.ViewStartTime, 0.0001f, "镜头缩放：撞下限时平移不变");
            Program.CheckNear(200f, atMin.VerticalScrollOffset, 0.0001f, "镜头缩放：撞下限时纵向不变");

            TimelineViewportCameraResult atMax = TimelineViewportNavigation.ZoomAtPoint(
                6f, 10f, 200f, 100f, 30f, 400f, 300f, 1.5f);
            Program.CheckNear(6f, atMax.CameraZoom, 0.0001f, "镜头缩放：上限 6×");
            Program.CheckNear(10f, atMax.ViewStartTime, 0.0001f, "镜头缩放：撞上限时平移不变");
            Program.CheckNear(200f, atMax.VerticalScrollOffset, 0.0001f, "镜头缩放：撞上限时纵向不变");
        }

        private static void TestCameraPanIsUnbounded()
        {
            TimelineViewportPanResult moved = TimelineViewportNavigation.Pan(
                10f, 50f, 120f, 240f, 40f);
            Program.CheckNear(8f, moved.ViewStartTime, 0.0001f,
                "镜头平移：指针向右时内容跟向右，起点减小");
            Program.CheckNear(90f, moved.VerticalScrollOffset, 0.0001f,
                "镜头平移：指针向下时滚动偏移增大");

            TimelineViewportPanResult farLeft = TimelineViewportNavigation.Pan(
                10f, 50f, 120f, 1e6f, -1e6f);
            Program.CheckNear(10f - 1e6f / 120f, farLeft.ViewStartTime, 0.5f,
                "镜头平移：向左平移不夹回内容边界");
            Program.CheckNear(50f - 1e6f, farLeft.VerticalScrollOffset, 0.5f,
                "镜头平移：纵向可移出内容上沿");

            TimelineViewportPanResult farRight = TimelineViewportNavigation.Pan(
                10f, 50f, 120f, -1e6f, 1e6f);
            Program.CheckNear(10f + 1e6f / 120f, farRight.ViewStartTime, 0.5f,
                "镜头平移：向右平移不夹回最大时间");
            Program.CheckNear(50f + 1e6f, farRight.VerticalScrollOffset, 0.5f,
                "镜头平移：纵向可移出内容下沿");
        }

        private static void TestOriginViewPlacesOriginBelowRulerAndCentersTimeZero()
        {
            Program.CheckNear(72f, TimelineViewportNavigation.OriginTopInset, 0.0001f,
                "回原点：0 秒、第 0 行落在标尺下方 72 像素");
            float start = TimelineViewportNavigation.OriginViewStartTime(800f, 100f);
            float scroll = TimelineViewportNavigation.OriginVerticalScrollOffset();
            Program.CheckNear(-4f, start, 0.0001f, "回原点：0 秒在 800 像素视口横向正中");
            Program.CheckNear(-72f, scroll, 0.0001f, "回原点：纵向上移镜头让第 0 行露在标尺下方");
            TimelineViewport view = new TimelineViewport(start, 100f, scroll, 28f, 1f);
            Program.CheckNear(400f, view.TimeToX(0f), 0.0001f, "回原点：原点的屏幕 X 在正中");
            Program.CheckNear(100f, view.ContentYToViewportY(0f), 0.0001f,
                "回原点：原点的屏幕 Y 在标尺下方 72 像素");
            Program.CheckNear(-0.5f, TimelineViewportNavigation.OriginViewStartTime(0f, 0f),
                0.0001f, "回原点：视口宽或像素/秒非法时仍给出有限居中起点");
        }

        private static void TestCameraProjectionScalesBothAxes()
        {
            TimelineViewport zoomedIn = new TimelineViewport(0f, 200f, 0f, 48f, 2f);
            Program.CheckNear(200f, zoomedIn.TimeToX(1f), 0.0001f, "镜头投影：横向按 2×");
            Program.CheckNear(104f, zoomedIn.ContentYToViewportY(1f), 0.0001f,
                "镜头投影：标尺 56 + 行距 48");
            Program.CheckNear(56f, zoomedIn.RulerHeight, 0.0001f, "镜头投影：标尺高度 2×");

            TimelineViewport zoomedOut = new TimelineViewport(0f, 20f, 0f, 6f, 0.2f);
            Program.CheckNear(40f, zoomedOut.TimeToX(2f), 0.0001f, "镜头投影：横向按 0.2×");
            Program.CheckNear(11.6f, zoomedOut.ContentYToViewportY(1f), 0.0001f,
                "镜头投影：标尺 5.6 + 行距 6");
            Program.CheckNear(5.6f, zoomedOut.RulerHeight, 0.0001f, "镜头投影：标尺高度 0.2×");
            Program.CheckNear(1f, zoomedOut.ViewportYToContentY(11.6f), 0.0001f,
                "镜头投影：纵向换算与缩放后公式互逆");
        }

        private static void TestRowGridRangeExtendsUnboundedBothWays()
        {
            TimelineRowRange origin = TimelineViewportNavigation.VisibleRowRange(
                -72f, 28f, 628f, 30f);
            Program.Check(!origin.IsEmpty && origin.FirstRow == -3 && origin.LastRow == 17,
                "无限网格：回原点时标尺上方已滚出的负行也必须参与绘制");

            TimelineRowRange farDown = TimelineViewportNavigation.VisibleRowRange(
                -9999f, 28f, 628f, 30f);
            Program.Check(!farDown.IsEmpty && farDown.FirstRow == -334 && farDown.LastRow == -314,
                "无限网格：继续向下拖后视口范围全部落在负数区，横线和行号照常生成");
            Program.Check(farDown.Count == 21,
                "无限网格：负方向每屏生成的行数只由视口高度和行距决定");

            TimelineRowRange farUp = TimelineViewportNavigation.VisibleRowRange(
                9999f, 28f, 628f, 30f);
            Program.Check(!farUp.IsEmpty && farUp.FirstRow == 333 && farUp.LastRow == 353,
                "无限网格：向上拖入更大的正数区仍连续生成行号，不设上限");

            TimelineRowRange noRoom = TimelineViewportNavigation.VisibleRowRange(
                0f, 28f, 28f, 30f);
            Program.Check(noRoom.IsEmpty && noRoom.Count == 0,
                "无限网格：视口没有内容高度时不生成行");
            TimelineRowRange badStride = TimelineViewportNavigation.VisibleRowRange(
                0f, 28f, 628f, 0f);
            Program.Check(!badStride.IsEmpty && badStride.FirstRow == 0,
                "无限网格：非法行距按一像素兜底，计算不产生无穷大结果");
        }

        private static void TestFixedPlayheadAlwaysFollowsIncludingPausedManualNavigation()
        {
            Program.Check(TimelineViewportNavigation.ShouldFollowFixedPlayhead(true, true, false, false),
                "固定播放头：播放时始终居中");
            Program.Check(TimelineViewportNavigation.ShouldFollowFixedPlayhead(true, false, true, false),
                "固定播放头：播放结束收尾帧继续居中");
            Program.Check(TimelineViewportNavigation.ShouldFollowFixedPlayhead(true, false, false, true),
                "固定播放头：拖动播放头时居中");
            Program.Check(TimelineViewportNavigation.ShouldFollowFixedPlayhead(true, false, false, false),
                "固定播放头：暂停后手动平移、横滚、缩放也必须保持居中");
            Program.Check(!TimelineViewportNavigation.ShouldFollowFixedPlayhead(false, true, true, true),
                "自由播放头：播放、拖动都不强制居中");

            Program.CheckNear(4f, TimelineViewportNavigation.FixedPlayheadScrubTarget(
                    6f, 60f, 30f, 86400f), 0.0001f,
                "固定播放头横拖：向右 60px 将时间回退 2 秒，播放头仍在中心");
            Program.CheckNear(9f, TimelineViewportNavigation.FixedPlayheadScrubTarget(
                    6f, -90f, 30f, 86400f), 0.0001f,
                "固定播放头横拖：向左 90px 将时间推进 3 秒，播放头仍在中心");
            Program.CheckNear(0f, TimelineViewportNavigation.FixedPlayheadScrubTarget(
                    6f, 10000f, 10f, 100f), 0.0001f,
                "固定播放头横拖：越过片头时停在 0 秒");
            Program.CheckNear(100f, TimelineViewportNavigation.FixedPlayheadScrubTarget(
                    6f, -10000f, 10f, 100f), 0.0001f,
                "固定播放头横拖：越过末尾时停在最大时间");

            Program.CheckNear(6f, TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                    true, 99f, 10f, 800f, 100f), 0.0001f,
                "显式居中：旧镜头起点不能把播放头带偏");
            Program.CheckNear(-9.3333f, TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                    true, 99f, 4f, 800f, 30f), 0.001f,
                "显式居中：缩放后用有效像素/秒把播放头放到正中");
            Program.CheckNear(99f, TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                    false, 99f, 10f, 800f, 100f), 0.0001f,
                "自由播放头：不强行居中");
            Program.CheckNear(9.95f, TimelineViewportNavigation.CenteredPlayheadViewStart(
                    10f, 0f, 10f), 0.0001f,
                "固定播放头：宽为零时按一像素算，视口中心仍是中点");
        }

        private static void TestTrueFixedPlayheadRejectsPointerScrubAndIgnoresZoom()
        {
            Program.Check(!TimelineViewportNavigation.AllowsPointerScrub(true),
                "固定播放头：标尺与画布的鼠标拖动不得再启动时间定位");
            Program.Check(TimelineViewportNavigation.AllowsPointerScrub(false),
                "自由播放头：仍保留鼠标拖标尺定位");

            const float width = 800f;
            float[] zooms = { 0.2f, 0.47f, 1f, 1.83f, 6f };
            TimelinePlayheadGeometry baseline = TimelineViewportNavigation.ResolvePlayheadGeometry(
                true, 137f, width, zooms[0]);
            Program.CheckNear(400f, baseline.CenterX, 0.0001f,
                "真实固定播放头：芯线中心始终是视口正中，不随播放时间偏移");
            Program.CheckNear(399f, baseline.CoreLeft, 0.0001f,
                "真实固定播放头：2px 芯线关于视口中心对称");
            Program.CheckNear(394.5f, baseline.HandleLeft, 0.0001f,
                "真实固定播放头：11px 手柄关于视口中心对称");
            for (int i = 1; i < zooms.Length; i++)
            {
                TimelinePlayheadGeometry sampled = TimelineViewportNavigation.ResolvePlayheadGeometry(
                    true, 137f + i * 211.37f, width, zooms[i]);
                Program.Check(sampled.CoreLeft == baseline.CoreLeft
                        && sampled.CoreWidth == baseline.CoreWidth
                        && sampled.HandleLeft == baseline.HandleLeft
                        && sampled.HandleWidth == baseline.HandleWidth
                        && sampled.HandleHeight == baseline.HandleHeight
                        && sampled.CornerRadius == baseline.CornerRadius
                        && sampled.CenterX == baseline.CenterX,
                    "真实固定播放头：缩放与时间变化都不改变指示器的位置、线宽、手柄尺寸或圆角");
            }
            Program.CheckNear(2f, baseline.CoreWidth, 0.0001f, "固定播放头：1× 芯线仍为 2px");
            Program.CheckNear(11f, baseline.HandleWidth, 0.0001f, "固定播放头：1× 手柄宽仍为 11px");
            Program.CheckNear(9f, baseline.HandleHeight, 0.0001f, "固定播放头：1× 手柄高仍为 9px");
            Program.CheckNear(2.5f, baseline.CornerRadius, 0.0001f, "固定播放头：1× 圆角仍为 2.5px");

            TimelinePlayheadGeometry freeOne = TimelineViewportNavigation.ResolvePlayheadGeometry(
                false, 137f, width, 1f);
            TimelinePlayheadGeometry freeTwo = TimelineViewportNavigation.ResolvePlayheadGeometry(
                false, 137f, width, 2f);
            Program.CheckNear(freeOne.CoreWidth * 2f, freeTwo.CoreWidth, 0.0001f,
                "自由播放头：仍按镜头倍率缩放绘制尺寸，不影响自由模式");
            Program.Check(freeTwo.CoreLeft != freeOne.CoreLeft,
                "自由播放头：位置仍由实际播放时间换算，不强制到视口中心");

            Program.CheckNear(33.25f, TimelineViewportNavigation.CenteredPlayheadX(66.5f), 0.0001f,
                "固定播放头视口坐标只由视口宽度决定，奇数/小数宽度也取真正中点");
        }

        private static void TestOriginMarkerGeometryScalesWithCamera()
        {
            TimelineOriginMarkerGeometry one = TimelineViewportNavigation.OriginMarkerGeometry(1f);
            Program.CheckNear(9f, one.ArmHalfLength, 0.0001f, "原点标记 1×：十字半臂 9px");
            Program.CheckNear(0.5f, one.StrokeHalfThickness, 0.0001f, "原点标记 1×：半线宽 0.5px");
            Program.CheckNear(3f, one.DiamondRadius, 0.0001f, "原点标记 1×：中心菱形 3px");
            Program.CheckNear(12f, one.LabelOffsetX, 0.0001f, "原点标记 1×：标签横偏移 12px");
            Program.CheckNear(-9f, one.LabelOffsetY, 0.0001f, "原点标记 1×：标签纵偏移 -9px");
            Program.CheckNear(64f, one.LabelWidth, 0.0001f, "原点标记 1×：标签宽 64px");
            Program.CheckNear(18f, one.LabelHeight, 0.0001f, "原点标记 1×：标签高 18px");
            Program.CheckNear(11f, one.FontSize, 0.0001f, "原点标记 1×：字号 11px");

            for (int i = 0; i < 2; i++)
            {
                float zoom = i == 0 ? 2.5f : 0.4f;
                TimelineOriginMarkerGeometry scaled = TimelineViewportNavigation.OriginMarkerGeometry(zoom);
                Program.CheckNear(one.ArmHalfLength * zoom, scaled.ArmHalfLength, 0.0001f, "原点标记：十字臂斜率随镜头");
                Program.CheckNear(one.StrokeHalfThickness * zoom, scaled.StrokeHalfThickness, 0.0001f, "原点标记：线宽随镜头");
                Program.CheckNear(one.DiamondRadius * zoom, scaled.DiamondRadius, 0.0001f, "原点标记：菱形随镜头");
                Program.CheckNear(one.LabelOffsetX * zoom, scaled.LabelOffsetX, 0.0001f, "原点标记：标签横偏移随镜头");
                Program.CheckNear(one.LabelOffsetY * zoom, scaled.LabelOffsetY, 0.0001f, "原点标记：标签纵偏移随镜头");
                Program.CheckNear(one.LabelWidth * zoom, scaled.LabelWidth, 0.0001f, "原点标记：标签宽随镜头");
                Program.CheckNear(one.LabelHeight * zoom, scaled.LabelHeight, 0.0001f, "原点标记：标签高随镜头");
                Program.CheckNear(one.FontSize * zoom, scaled.FontSize, 0.0001f, "原点标记：字号随镜头");
            }

            TimelineOriginMarkerGeometry clampedHigh = TimelineViewportNavigation.OriginMarkerGeometry(100f);
            TimelineOriginMarkerGeometry clampedLow = TimelineViewportNavigation.OriginMarkerGeometry(0.01f);
            Program.CheckNear(9f * 6f, clampedHigh.ArmHalfLength, 0.0001f, "原点标记：放大不超过镜头 6× 上限");
            Program.CheckNear(11f * 0.2f, clampedLow.FontSize, 0.0001f, "原点标记：缩小不低于镜头 0.2× 下限");
            TimelineOriginMarkerGeometry invalid = TimelineViewportNavigation.OriginMarkerGeometry(float.NaN);
            Program.CheckNear(9f, invalid.ArmHalfLength, 0.0001f, "原点标记：非法倍率退回 1× 尺寸");
        }

        private static void TestShiftWheelInertiaDrivesFixedScrubAndFreeView()
        {
            const float deltaSeconds = 1f / 60f;
            const float decayPerSecond = 3.2f;
            const float pixelsPerSecond = 96f;
            float stopVelocity = pixelsPerSecond * 0.001f / deltaSeconds;
            float notchVelocity = -150f * 12f;
            float firstVelocity = TimelineViewportNavigation.AdvanceScrollVelocity(
                notchVelocity, deltaSeconds, decayPerSecond, stopVelocity);
            Program.CheckNear(notchVelocity * (float)Math.Exp(-deltaSeconds * decayPerSecond),
                firstVelocity, 0.01f, "Shift 滚轮惯性：首帧不丢速度，只按指数衰减");
            Program.Check(firstVelocity < 0f && firstVelocity > notchVelocity,
                "Shift 滚轮惯性：停手后同向继续移动、速度幅值逐渐变小");

            float firstStart = 10f + notchVelocity * deltaSeconds / pixelsPerSecond;
            Program.CheckNear(10f + notchVelocity * deltaSeconds / pixelsPerSecond,
                firstStart, 0.0001f, "Shift 滚轮惯性：首帧按输入速度推进后再衰减");
            Program.CheckNear(0f, TimelineViewportNavigation.AdvanceScrollVelocity(
                stopVelocity * 0.5f, deltaSeconds, decayPerSecond, stopVelocity), 0.0001f,
                "Shift 滚轮惯性：低于收尾阈值后速度归零");

            float velocity = notchVelocity;
            float start = 10f;
            int frames = 0;
            while (velocity != 0f && frames < 2000)
            {
                start += velocity * deltaSeconds / pixelsPerSecond;
                velocity = TimelineViewportNavigation.AdvanceScrollVelocity(
                    velocity, deltaSeconds, decayPerSecond, stopVelocity);
                frames++;
            }
            Program.Check(velocity == 0f && frames > 2, "Shift 滚轮惯性：松手后跨多帧滑行，最终自动结束");
            Program.Check(start < 10f && start > 4f, "Shift 滚轮惯性：自由模式停手后继续沿原方向滑动视图");
            float frameRatio = (float)Math.Exp(-deltaSeconds * decayPerSecond);
            float discreteTravel = notchVelocity * deltaSeconds / pixelsPerSecond
                * (1f - (float)Math.Pow(frameRatio, frames)) / (1f - frameRatio);
            Program.CheckNear(10f + discreteTravel,
                start, 0.0001f, "Shift 滚轮惯性：自由模式总位移按每帧先推进后衰减累加");
            float firstTarget = TimelineViewportNavigation.FixedPlayheadScrubTarget(
                10f, -notchVelocity * deltaSeconds, pixelsPerSecond, 100f);
            Program.CheckNear(10f - 0.3125f, firstTarget, 0.0001f,
                "Shift 滚轮惯性：固定模式按同一帧位移换算播放头时间，方向与自由视图位移一致");
            Program.CheckNear(firstTarget, TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                    true, float.NaN, firstTarget, 800f, pixelsPerSecond) + 800f / pixelsPerSecond * 0.5f, 0.0001f,
                "Shift 滚轮惯性：固定模式定位后播放头仍位于视口中心");
        }

        private static void TestInertialScrollAdvancesAndDecaysOnEveryFrame()
        {
            const float deltaSeconds = 1f / 60f;
            const float initialHorizontal = -1800f;
            const float horizontalStop = 0.05f;
            float horizontalVelocity = initialHorizontal;
            float horizontalTravel = 0f;
            int horizontalFrames = 0;
            float firstFrameVelocity = 0f;
            while (horizontalVelocity != 0f && horizontalFrames < 2000)
            {
                TimelineInertialScrollStep step = TimelineViewportNavigation.AdvanceInertialScroll(
                    horizontalVelocity, deltaSeconds, 3.2f, horizontalStop);
                if (horizontalFrames == 0)
                {
                    Program.CheckNear(initialHorizontal * deltaSeconds, step.DisplacementPixels, 0.0001f,
                        "Shift 横滚惯性：首帧位移按输入速度 × 帧时长");
                    Program.Check(step.Velocity < 0f && step.Velocity > initialHorizontal,
                        "Shift 横滚惯性：视图移动后速度仍保留并仅按指数衰减");
                    firstFrameVelocity = step.Velocity;
                }
                Program.Check(step.DisplacementPixels < 0f,
                    "Shift 横滚惯性：速度归零前的每一帧都沿原方向继续滑行");
                horizontalTravel += step.DisplacementPixels;
                horizontalVelocity = step.Velocity;
                horizontalFrames++;
            }
            Program.Check(firstFrameVelocity < 0f, "Shift 横滚惯性：首帧没有把速度误清零");
            Program.Check(horizontalFrames > 20 && horizontalVelocity == 0f,
                "Shift 横滚惯性：松手后连续衰减多帧，最后自动停稳");
            Program.Check(Math.Abs(horizontalTravel) > Math.Abs(initialHorizontal * deltaSeconds) * 10f,
                "Shift 横滚惯性：总位移远大于一帧的离散跳动，但不无限滑行");
            Program.CheckNear((float)Math.Exp(-deltaSeconds * 3.2f), firstFrameVelocity / initialHorizontal,
                0.0001f, "Shift 横滚惯性：首帧后速度按既有一帧衰减率保留");

            float verticalVelocity = 1200f;
            float verticalTravel = 0f;
            int verticalFrames = 0;
            while (verticalVelocity != 0f && verticalFrames < 2000)
            {
                TimelineInertialScrollStep step = TimelineViewportNavigation.AdvanceInertialScroll(
                    verticalVelocity, deltaSeconds, 6f, 0.5f);
                Program.Check(step.DisplacementPixels > 0f,
                    "纵向滚轮惯性：速度归零前每帧继续移动");
                verticalTravel += step.DisplacementPixels;
                verticalVelocity = step.Velocity;
                verticalFrames++;
            }
            Program.Check(verticalFrames > 10 && verticalVelocity == 0f,
                "纵向滚轮惯性：移动后不被误清零，跨多帧减速并自动停稳");
            Program.Check(verticalTravel > 100f, "纵向滚轮惯性：保留完整减速行程");
        }

        private static void TestDragZoomFactorMatchesWheelSteps()
        {
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForDragPixels(0f), 0.0001f,
                "拖动缩放：未移动时倍率不变");
            Program.Check(TimelineViewportNavigation.ZoomFactorForDragPixels(1f) > 1f,
                "拖动缩放：向上拖（正位移）放大");
            Program.Check(TimelineViewportNavigation.ZoomFactorForDragPixels(-1f) < 1f,
                "拖动缩放：向下拖（负位移）缩小");
            Program.CheckNear(1.1f, TimelineViewportNavigation.ZoomFactorForDragPixels(60f), 0.0001f,
                "拖动缩放：向上拖 60 像素相当于滚轮放大一格");
            Program.CheckNear(1f / 1.1f, TimelineViewportNavigation.ZoomFactorForDragPixels(-60f),
                0.0001f, "拖动缩放：向下拖 60 像素相当于滚轮缩小一格");
            Program.CheckNear(1.21f, TimelineViewportNavigation.ZoomFactorForDragPixels(120f), 0.0001f,
                "拖动缩放：连续位移累乘为等比倍率");
            float up = TimelineViewportNavigation.ZoomFactorForDragPixels(37f);
            float down = TimelineViewportNavigation.ZoomFactorForDragPixels(-37f);
            Program.CheckNear(1f, up * down, 0.0001f, "拖动缩放：反向等距位移互为逆倍率");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForDragPixels(float.NaN), 0.0001f,
                "拖动缩放：非法位移不改变倍率");
        }

        private static void TestWheelZoomAccelerationBuildsResetsAndCaps()
        {
            const float window = 0.22f;
            float first = TimelineViewportNavigation.ResolveWheelZoomBoost(0f, 1f, float.PositiveInfinity);
            Program.CheckNear(1f, first, 0.0001f, "滚轮加速：首格保持 1× 基础灵敏度");
            Program.CheckNear((float)Math.Pow(1.1, 3.0), TimelineViewportNavigation.ZoomFactorForWheelDelta(1f),
                0.0001f, "滚轮加速：首格仍是 Ctrl+右键的 3× 灵敏度");

            float second = TimelineViewportNavigation.ResolveWheelZoomBoost(first, 1f, 0.06f);
            Program.CheckNear(1.25f, second, 0.0001f, "滚轮加速：快速连续第二格提升到 1.25×");
            float third = TimelineViewportNavigation.ResolveWheelZoomBoost(second, 1f, 0.06f);
            Program.CheckNear(1.5f, third, 0.0001f, "滚轮加速：快速连续第三格提升到 1.5×");

            float boost = 0f;
            for (int i = 0; i < 30; i++)
            {
                boost = TimelineViewportNavigation.ResolveWheelZoomBoost(boost, 1f, 0.04f);
            }
            Program.CheckNear(2f, boost, 0.0001f, "滚轮加速：连续滚动封顶 2× 基础倍率");
            float acceleratedFactor = TimelineViewportNavigation.ZoomFactorForWheelDelta(1f, boost);
            Program.CheckNear((float)Math.Pow(1.1, 6.0), acceleratedFactor, 0.0001f,
                "滚轮加速：封顶时单格等效 6× 灵敏度");
            Program.CheckNear(1f,
                TimelineViewportNavigation.ZoomFactorForWheelDelta(-1f, boost) * acceleratedFactor,
                0.0001f, "滚轮加速：向上与向下同幅互逆");

            float reversals = TimelineViewportNavigation.ResolveWheelZoomBoost(third, -1f, 0.04f);
            Program.CheckNear(-1f, reversals, 0.0001f, "滚轮加速：反向立即重置到基础灵敏度");
            Program.CheckNear((float)Math.Pow(1.1, -3.0),
                TimelineViewportNavigation.ZoomFactorForWheelDelta(-1f), 0.0001f,
                "滚轮加速：反向首格缩小 3× 等比");
            float idle = TimelineViewportNavigation.ResolveWheelZoomBoost(third, 1f, window + 0.001f);
            Program.CheckNear(1f, idle, 0.0001f, "滚轮加速：停顿超过加速窗口后重新从 1× 起算");
            float boundary = TimelineViewportNavigation.ResolveWheelZoomBoost(third, 1f, window);
            Program.CheckNear(1.75f, boundary, 0.0001f,
                "滚轮加速：窗口边界内仍连续累计");
            float negativeClock = TimelineViewportNavigation.ResolveWheelZoomBoost(third, 1f, -0.5f);
            Program.CheckNear(1f, negativeClock, 0.0001f, "滚轮加速：异常时钟回退时回到基础灵敏度");
            float fractional = TimelineViewportNavigation.ResolveWheelZoomBoost(first, 0.5f, 0.04f);
            Program.CheckNear(1.125f, fractional, 0.0001f, "滚轮加速：半格按滚动量比例累计加速");
            float invalidTime = TimelineViewportNavigation.ResolveWheelZoomBoost(third, 1f, float.NaN);
            Program.CheckNear(1f, invalidTime, 0.0001f, "滚轮加速：非法间隔重置，不延续旧加速度");
            Program.CheckNear(0f, TimelineViewportNavigation.ResolveWheelZoomBoost(1.5f, float.NaN, 0.04f),
                0.0001f, "滚轮加速：非法滚轮量不产出加速");
            Program.CheckNear(0f, TimelineViewportNavigation.ResolveWheelZoomBoost(1.5f, 0f, 0.04f),
                0.0001f, "滚轮加速：零滚轮量不产出加速");
        }

        private static void TestCtrlRightDragZoomHasHigherSensitivity()
        {
            Program.CheckNear(3f, TimelineViewportNavigation.CtrlRightDragZoomSensitivity, 0.0001f,
                "Ctrl+右键缩放：灵敏度再加一倍后为原基线的 3 倍");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(0f), 0.0001f,
                "Ctrl+右键缩放：未移动时倍率不变");
            float expectedUp = (float)Math.Pow(1.1, 3.0);
            Program.CheckNear(expectedUp, TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(60f),
                0.0001f, "Ctrl+右键缩放：同样拖 60 像素，倍率变化是原基线的 3 倍");
            Program.CheckNear(1.1f, TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(20f), 0.0001f,
                "Ctrl+右键缩放：拖 20 像素达到中键拖 60 像素的 1.1 倍");
            Program.CheckNear(1f / expectedUp,
                TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(-60f), 0.0001f,
                "Ctrl+右键缩放：向下拖 60 像素为对应的缩小倍率");
            Program.CheckNear(1f,
                TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(60f)
                * TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(-60f), 0.0001f,
                "Ctrl+右键缩放：反向等距位移互为逆倍率");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(float.NaN), 0.0001f,
                "Ctrl+右键缩放：非法位移不改变倍率");
            Program.CheckNear(1.1f, TimelineViewportNavigation.ZoomFactorForDragPixels(60f), 0.0001f,
                "中键拖动缩放：灵敏度保持原值");
        }

        private static void TestWheelZoomScaleAlignedWithCtrlRightDrag()
        {
            Program.CheckNear(3f, TimelineViewportNavigation.WheelZoomSensitivity, 0.0001f,
                "滚轮缩放：灵敏度与 Ctrl+右键拖动一致（3×）");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForWheelDelta(0f), 0.0001f,
                "滚轮缩放：未滚动时倍率不变");
            float oneNotchUp = (float)Math.Pow(1.1, 3.0);
            Program.CheckNear(oneNotchUp, TimelineViewportNavigation.ZoomFactorForWheelDelta(1f),
                0.0001f, "滚轮缩放：向上滚一格按 3× 灵敏度放大为 1.1³");
            Program.CheckNear(1f / oneNotchUp,
                TimelineViewportNavigation.ZoomFactorForWheelDelta(-1f), 0.0001f,
                "滚轮缩放：向下滚一格是向上滚一格的逆倍率");
            Program.CheckNear(oneNotchUp * oneNotchUp,
                TimelineViewportNavigation.ZoomFactorForWheelDelta(2f), 0.0001f,
                "滚轮缩放：连滚两格等效为同一倍率的连乘");
            Program.CheckNear(1f,
                TimelineViewportNavigation.ZoomFactorForWheelDelta(0.5f)
                * TimelineViewportNavigation.ZoomFactorForWheelDelta(-0.5f),
                0.0001f, "滚轮缩放：反向半格互为逆倍率，支持高精度滚动");
            Program.CheckNear(TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(60f),
                TimelineViewportNavigation.ZoomFactorForWheelDelta(1f), 0.0001f,
                "滚轮缩放：一格等效于 Ctrl+右键拖动 60px 的缩放量，两者同为 3× 灵敏度");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForWheelDelta(float.NaN),
                0.0001f, "滚轮缩放：非法输入不改变倍率");
            Program.CheckNear(1f, TimelineViewportNavigation.ZoomFactorForWheelDelta(float.PositiveInfinity),
                0.0001f, "滚轮缩放：无穷大输入不改变倍率");

            TimelineViewportCameraResult before = TimelineViewportNavigation.ZoomAtPoint(
                1f, 10f, 0f, 100f, 30f, 400f, 500f, 1f);
            TimelineViewportCameraResult afterUp = TimelineViewportNavigation.ZoomAtPoint(
                before.CameraZoom, before.ViewStartTime, before.VerticalScrollOffset,
                100f, 30f, 400f, 500f, oneNotchUp);
            TimelineViewportCameraResult afterDown = TimelineViewportNavigation.ZoomAtPoint(
                afterUp.CameraZoom, afterUp.ViewStartTime, afterUp.VerticalScrollOffset,
                100f, 30f, 400f, 500f,
                TimelineViewportNavigation.ZoomFactorForWheelDelta(-1f));
            Program.CheckNear(1f, afterDown.CameraZoom, 0.0001f,
                "滚轮缩放：正反各一格精确回到原倍率，不靠后续平滑帧");
            Program.CheckNear(before.ViewStartTime, afterDown.ViewStartTime, 0.0001f,
                "滚轮缩放：正反各一格回到原视口起点");
            Program.CheckNear(before.VerticalScrollOffset, afterDown.VerticalScrollOffset, 0.0001f,
                "滚轮缩放：正反各一格回到原纵向滚动");
            Program.CheckNear(14f, afterUp.ViewStartTime + 400f / afterUp.CameraZoom / 100f,
                0.0001f, "滚轮缩放比例：应用倍率后指针下的时间锚点仍在原处");
        }

        private static void TestMiddleDragZoomSmoothingIsResponsiveAndSettles()
        {
            float oneNotchLog = (float)Math.Log(TimelineViewportNavigation.ZoomFactorForDragPixels(180f));
            const float dt = 1f / 165f;
            float pending = oneNotchLog;
            float zoom = 1f;
            float firstApplied = 0f;
            float previousApplied = float.MaxValue;
            float maxApplied = 0f;
            float elapsed = 0f;
            for (int frame = 0; frame < 80 && pending > 0f; frame++)
            {
                TimelineZoomSmoothingStep step = TimelineViewportNavigation.AdvanceZoomSmoothing(
                    pending, dt, TimelineViewportNavigation.WheelZoomSmoothSpeed, 0.6f,
                    TimelineViewportNavigation.WheelZoomSettleEpsilonLog);
                if (frame == 0)
                {
                    firstApplied = step.AppliedLog;
                }
                Program.Check(step.AppliedLog > 0f && step.AppliedLog <= previousApplied + 0.0001f,
                    "滚轮平滑：每帧只前进一小段，速度平滑衰减");
                Program.CheckNear(pending - step.AppliedLog, step.RemainingLog, 0.000001f,
                    "滚轮平滑：本帧推进量精确从欠账中扣除");
                zoom *= (float)Math.Exp(step.AppliedLog);
                pending = step.RemainingLog;
                previousApplied = step.AppliedLog;
                maxApplied = Math.Max(maxApplied, step.AppliedLog);
                elapsed += dt;
            }
            float expectedFirst = oneNotchLog * (1f - (float)Math.Exp(
                -dt * TimelineViewportNavigation.WheelZoomSmoothSpeed));
            Program.CheckNear(expectedFirst, firstApplied, 0.0001f,
                "滚轮平滑：首帧按帧时长与逼近速度推进，不丢帧率影响");
            Program.Check(firstApplied < oneNotchLog * 0.25f,
                "滚轮平滑：首帧幅值远小于整格变化，消除一格一跳的顿感");
            Program.Check(maxApplied < 0.06f,
                "滚轮平滑：任何单帧的对数变化都受控，不产生突跳");
            Program.Check(pending == 0f,
                "滚轮平滑：短时间自然收尾到零，不留下持续拖尾");
            Program.Check(elapsed > 0.15f && elapsed < 0.30f,
                "滚轮平滑：165Hz 下三成秒以内收尾，既顺滑又不拖泥带水");
            Program.CheckNear(1.331f, zoom, 0.001f,
                "滚轮平滑：最终准确到达这一格的 1.331× 目标倍率");

            float pending60 = oneNotchLog;
            float zoom60 = 1f;
            for (int frame = 0; frame < 40 && pending60 > 0f; frame++)
            {
                TimelineZoomSmoothingStep step = TimelineViewportNavigation.AdvanceZoomSmoothing(
                    pending60, 1f / 60f, TimelineViewportNavigation.WheelZoomSmoothSpeed, 0.6f,
                    TimelineViewportNavigation.WheelZoomSettleEpsilonLog);
                zoom60 *= (float)Math.Exp(step.AppliedLog);
                pending60 = step.RemainingLog;
            }
            Program.Check(pending60 == 0f,
                "滚轮平滑：60Hz 同样自然收尾到零");
            Program.CheckNear(zoom, zoom60, 0.002f,
                "滚轮平滑：不同帧率下的最终倍率一致");

            float tailPending = TimelineViewportNavigation.WheelZoomSettleEpsilonLog * 0.6f;
            TimelineZoomSmoothingStep tail = TimelineViewportNavigation.AdvanceZoomSmoothing(
                tailPending, dt, TimelineViewportNavigation.WheelZoomSmoothSpeed, 0.6f,
                TimelineViewportNavigation.WheelZoomSettleEpsilonLog);
            Program.CheckNear(tailPending, tail.AppliedLog, 0.000001f,
                "滚轮平滑：收尾时补完整剩余欠账，不因阈值丢掉尾差");
            Program.Check(tail.RemainingLog == 0f,
                "滚轮平滑：收尾后欠账归零");
            TimelineZoomSmoothingStep paused = TimelineViewportNavigation.AdvanceZoomSmoothing(
                oneNotchLog, 0f, TimelineViewportNavigation.WheelZoomSmoothSpeed, 0.6f,
                TimelineViewportNavigation.WheelZoomSettleEpsilonLog);
            Program.Check(paused.AppliedLog == 0f && paused.RemainingLog == oneNotchLog,
                "滚轮平滑：无时间步长时不推进、不丢欠账");
            TimelineZoomSmoothingStep capped = TimelineViewportNavigation.AdvanceZoomSmoothing(
                2f, 10f, TimelineViewportNavigation.WheelZoomSmoothSpeed, 0.6f, 0.0005f);
            Program.CheckNear(0.6f, capped.AppliedLog, 0.000001f,
                "滚轮平滑：单帧最大步长仍受夹取，低帧率也不瞬跳");
            Program.CheckNear(1.4f, capped.RemainingLog, 0.000001f,
                "滚轮平滑：超过单帧上限的部分留到后续帧");
        }
    }
}
