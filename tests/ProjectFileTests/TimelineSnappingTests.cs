using System;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineSnapping` 的吸附测试。
    ///
    /// 搬移前吸附有**两套**（拖块吸格边界 / 铅笔吸四分之一格），
    /// 骨架一样、最后的数学不同。这里把两套的数学都钉住。
    ///
    /// **最要紧的是「正好居中时取哪一条」和「四分之一格的中间点落哪」** ——
    /// 这两个都是 `&lt;=` 和 ToEven 取整决定的，差一像素用户就能感觉到。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineSnappingTests
    {
        internal static void Run()
        {
            TestNearestBoundary();
            TestNearestBoundaryTieGoesToPrevious();
            TestQuarterCell();
            TestQuarterCellClampsStep();
            TestQuarterCellWithTinySpan();
            TestMatchesLegacyExpressionsExactly();
        }

        // ------------------------------------------------------------ 格边界

        private static void TestNearestBoundary()
        {
            Program.CheckNear(10f, TimelineSnapping.NearestBoundary(12f, 10f, 20f), 0.0001f,
                "吸附：离前一条更近 → 吸前一条");
            Program.CheckNear(20f, TimelineSnapping.NearestBoundary(18f, 10f, 20f), 0.0001f,
                "吸附：离后一条更近 → 吸后一条");
            Program.CheckNear(10f, TimelineSnapping.NearestBoundary(0f, 10f, 20f), 0.0001f,
                "吸附：在前一条之前 → 吸前一条");
            Program.CheckNear(20f, TimelineSnapping.NearestBoundary(100f, 10f, 20f), 0.0001f,
                "吸附：在后一条之后 → 吸后一条");
        }

        /// <summary>
        /// **正好居中时取前一条。**
        ///
        /// 老代码写的是 `(time - before) &lt;= (after - time)` —— ���是 `&lt;`，
        /// 平局归**前**一条。这条一旦改成 `&lt;`，用户拖块时"吸过去还是吸回来"
        /// 的手感会反。
        /// </summary>
        private static void TestNearestBoundaryTieGoesToPrevious()
        {
            Program.CheckNear(10f, TimelineSnapping.NearestBoundary(15f, 10f, 20f), 0.0001f,
                "居中：取前一条（老代码是 &lt;=）");
        }

        // ------------------------------------------------------------ 四分之一格

        private static void TestQuarterCell()
        {
            // 两格之间 10 秒，分 4 份 → 每份 2.5 秒。
            Program.CheckNear(10f, TimelineSnapping.QuarterCell(10f, 10f, 20f, 4), 0.0001f,
                "四分之一格：正好在起点");
            Program.CheckNear(12.5f, TimelineSnapping.QuarterCell(12.5f, 10f, 20f, 4), 0.0001f,
                "四分之一格：正好落在一个分界点上");
            Program.CheckNear(15f, TimelineSnapping.QuarterCell(14f, 10f, 20f, 4), 0.0001f,
                "四分之一格：14 秒吸到 15 秒那一档");
            Program.CheckNear(20f, TimelineSnapping.QuarterCell(20f, 10f, 20f, 4), 0.0001f,
                "四分之一格：正好在终点");
        }

        /// <summary>
        /// **中间点（0.5 档）取整是 ToEven** —— 和 `Mathf.RoundToInt` 一致。
        ///
        /// 老代码用 `Mathf.RoundToInt(ratio × 4)`，Unity 内部是
        /// `(int)Math.Round(f)`，而 `Math.Round` 默认 **MidpointRounding.ToEven**：
        /// 0.5 → 0、1.5 → 2、2.5 → 2。
        ///
        /// 换成"四舍五入到最近"（0.5 → 1）会让 1/4 格的落点整体偏移半档。
        /// </summary>
        private static void TestQuarterCellClampsStep()
        {
            // ratio 0.125 → ×4 = 0.5 → ToEven → 0 → 落回 10
            Program.CheckNear(10f, TimelineSnapping.QuarterCell(11.25f, 10f, 20f, 4), 0.0001f,
                "四分之一格：0.5 档按 ToEven 落到 0 档");
            // ratio 0.375 → ×4 = 1.5 → ToEven → 2 → 15
            Program.CheckNear(15f, TimelineSnapping.QuarterCell(13.75f, 10f, 20f, 4), 0.0001f,
                "四分之一格：1.5 档按 ToEven 落到 2 档");
            // ratio 2.5 → ×4 = 10 → 钳到 4 → 20
            Program.CheckNear(20f, TimelineSnapping.QuarterCell(25f, 10f, 20f, 4), 0.0001f,
                "四分之一格：超出范围 → 钳到最后一档");
            // ratio 负 → 钳到 0 → 10
            Program.CheckNear(10f, TimelineSnapping.QuarterCell(5f, 10f, 20f, 4), 0.0001f,
                "四分之一格：早于起点 → 钳到第 0 档");
        }

        private static void TestQuarterCellWithTinySpan()
        {
            // 两格几乎重合 → 直接落回前一条边界（老代码 `span <= 1e-5`）。
            Program.CheckNear(10f, TimelineSnapping.QuarterCell(10.000001f, 10f, 10.000001f, 4),
                0.0001f, "四分之一格：两格几乎重合 → 落回前一条");
        }

        // ------------------------------------------------------------ 保真

        /// <summary>
        /// **保真**：和搬移前的两套写法逐位等价。
        ///
        /// 这里把老代码抄过来当期望值，包括 `Mathf.RoundToInt` 的 ToEven 语义。
        /// </summary>
        private static void TestMatchesLegacyExpressionsExactly()
        {
            float[] times = new float[] { 0f, 5f, 9.99f, 10f, 10.01f, 12.5f,
                14.99f, 15f, 15.01f, 19.99f, 20f, 25f };
            float[] befores = new float[] { 10f, 0f, 30f };
            float[] afters = new float[] { 20f, 11f, 40.5f };

            for (int i = 0; i < times.Length; i++)
            {
                for (int j = 0; j < befores.Length; j++)
                {
                    for (int k = 0; k < afters.Length; k++)
                    {
                        float time = times[i];
                        float before = befores[j];
                        float after = afters[k];

                        // 老：SnapBlockTime
                        float legacyBoundary = (time - before) <= (after - time)
                            ? before : after;
                        Program.CheckNear(legacyBoundary,
                            TimelineSnapping.NearestBoundary(time, before, after), 0.0001f,
                            "保真：格边界");

                        // 老：SnapPencilTime
                        float legacySpan = after - before;
                        float legacyQuarter;
                        if (legacySpan <= 1e-5f)
                        {
                            legacyQuarter = before;
                        }
                        else
                        {
                            float legacyRatio = (time - before) / legacySpan;
                            int legacyStep = RoundToIntEven(legacyRatio * 4f);
                            if (legacyStep < 0)
                            {
                                legacyStep = 0;
                            }
                            if (legacyStep > 4)
                            {
                                legacyStep = 4;
                            }
                            legacyQuarter = before + legacySpan * legacyStep / 4f;
                        }
                        Program.CheckNear(legacyQuarter,
                            TimelineSnapping.QuarterCell(time, before, after, 4), 0.0001f,
                            "保真：四分之一格");
                    }
                }
            }
        }

        /// <summary>
        /// `Mathf.RoundToInt` 的等价复刻。
        ///
        /// Unity 的实现是 `(int)Math.Round(f)`，而 `Math.Round` 默认
        /// **MidpointRounding.ToEven**（0.5 → 0、1.5 → 2、2.5 → 2）。
        /// </summary>
        private static int RoundToIntEven(float value)
        {
            return (int)Math.Round(value);
        }
    }
}
