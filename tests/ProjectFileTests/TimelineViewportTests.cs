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
    }
}
