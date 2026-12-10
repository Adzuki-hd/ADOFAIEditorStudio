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
            TestNearestAnchorHitsNeighbour();
            TestNearestAnchorHasNoRadiusGate();
            TestNearestAnchorTieGoesToPrevious();
            TestNearestAnchorEmptyAndClampedCount();
            TestAnchorPreferred();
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

        // ------------------------------------------------------------ 块起止点锚点

        /// <summary>
        /// **只比左右两个邻居，且都能命中。**
        ///
        /// 有序表里离 `time` 最近的那个必定落在「第一个 ≥ time」和
        /// 「最后一个 &lt; time」之间，所以二分之后只需要看这两个下标 ——
        /// 这条测的就是「没漏看」和「取对了」。
        /// </summary>
        private static void TestNearestAnchorHitsNeighbour()
        {
            float[] anchors = new float[] { 0f, 5f, 12.5f, 20f, 33.25f };
            float hit;

            Program.Check(TimelineSnapping.TryNearestAnchor(13.4f, anchors, 5, out hit),
                "锚点：13.4 应命中 12.5");
            Program.CheckNear(12.5f, hit, 0.0001f, "锚点：13.4 → 12.5");

            Program.Check(TimelineSnapping.TryNearestAnchor(18.6f, anchors, 5, out hit),
                "锚点：18.6 应命中 20");
            Program.CheckNear(20f, hit, 0.0001f, "锚点：18.6 → 20");

            // 正好踩在锚点上：距离 0，必中。
            Program.Check(TimelineSnapping.TryNearestAnchor(33.25f, anchors, 5, out hit),
                "锚点：正好踩中应命中");
            Program.CheckNear(33.25f, hit, 0.0001f, "锚点：踩中 → 原值");

            // 比所有锚点都小 / 都大：二分落在两端，仍要能吸到最近的端点。
            Program.Check(TimelineSnapping.TryNearestAnchor(-0.5f, anchors, 5, out hit),
                "锚点：早于全部仍吸第一个");
            Program.CheckNear(0f, hit, 0.0001f, "锚点：-0.5 → 0");
            Program.Check(TimelineSnapping.TryNearestAnchor(40f, anchors, 5, out hit),
                "锚点：晚于全部仍吸最后一个");
            Program.CheckNear(33.25f, hit, 0.0001f, "锚点：40 → 33.25");
        }

        /// <summary>
        /// **没有半径门限。** 离得再远也返回最近的那个，是否真的吸由调用方
        /// 拿它和格线比距离决定 —— 这是「拖到别的块头上不用瞄准」的地基。
        ///</summary>
        private static void TestNearestAnchorHasNoRadiusGate()
        {
            float[] anchors = new float[] { 0f, 10f };
            float hit;

            // 远远超过任何像素窗口也照样命中（5 离 0 和 10 一样远，平局归前）。
            Program.Check(TimelineSnapping.TryNearestAnchor(5f, anchors, 2, out hit),
                "锚点：超远距离仍命中");
            Program.CheckNear(0f, hit, 0.0001f, "锚点：5 平局取前一个 0");

            // 空表不命中时 result 原样返回（= 输入），调用方可以无条件拿来兜底。
            TimelineSnapping.TryNearestAnchor(5f, new float[0], 0, out hit);
            Program.CheckNear(5f, hit, 0.0001f, "锚点：空表 result 原样");
        }

        // ------------------------------------------------------------ 锚点 vs 格线

        /// <summary>
        /// **锚点严格更近才吸锚点，平局归格线。**
        ///
        /// 这条决定了手感：拖到别人块头上时锚点明显更近 → 吸锚点；
        /// 拖在格线上时格线更近（或等距）→ 吸格线，不会莫名被旁边的块勾走。
        /// </summary>
        private static void TestAnchorPreferred()
        {
            // raw 12.55：到锚点 0.05，到格线 0.45 —— 锚点更近。
            Program.Check(TimelineSnapping.AnchorPreferred(12.55f, 12.5f, 13f),
                "锚点更近 → 吸锚点");
            // raw 12.9：到锚点 0.4，到格线 0.1 —— 格线更近。
            Program.Check(!TimelineSnapping.AnchorPreferred(12.9f, 12.5f, 13f),
                "格线更近 → 吸格线");
            Program.Check(!TimelineSnapping.AnchorPreferred(12.75f, 12.5f, 13f),
                "等距 → 归格线");
            Program.Check(TimelineSnapping.AnchorPreferred(12.5f, 12.5f, 13f),
                "正踩锚点 → 吸锚点");
        }

        /// <summary>
        /// **完全等距取前一个**（和 `NearestBoundary` 的 `&lt;=` 同一条规矩）。
        ///
        /// 两个事件贴在同一点时，拖到正中间随手一抖就左右乱跳是多选题里
        /// 最常见的"手感飘"。钉死一条：等距归前。
        /// </summary>
        private static void TestNearestAnchorTieGoesToPrevious()
        {
            float[] anchors = new float[] { 10f, 20f };
            float hit;
            Program.Check(TimelineSnapping.TryNearestAnchor(15f, anchors, 2, out hit),
                "锚点：居中也算命中");
            Program.CheckNear(10f, hit, 0.0001f, "锚点：正好居中取前一个");
        }

        /// <summary>
        /// **空表 / count 越界都不能炸。**
        ///
        /// `count` 是外部传进来的有效长度（数组按需扩容，尾部是脏的），
        /// 传大了要钳到数组长度，不能读出去。
        /// </summary>
        private static void TestNearestAnchorEmptyAndClampedCount()
        {
            float hit;
            Program.Check(!TimelineSnapping.TryNearestAnchor(1f, null, 0, out hit),
                "锚点：null 表不命中");
            Program.Check(!TimelineSnapping.TryNearestAnchor(1f, new float[0], 0, out hit),
                "锚点：空表不命中");
            Program.Check(!TimelineSnapping.TryNearestAnchor(1f, new float[4], 0, out hit),
                "锚点：count=0 不命中");

            float[] anchors = new float[] { 1f, 2f };
            Program.Check(TimelineSnapping.TryNearestAnchor(1.1f, anchors, 99, out hit),
                "锚点：count 超过数组长度应被钳住");
            Program.CheckNear(1f, hit, 0.0001f, "锚点：钳住后仍取 1");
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
