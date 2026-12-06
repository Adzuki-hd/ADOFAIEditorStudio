using System;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineRowLayout` 的行布局测试。
    ///
    /// 这个类目前只有一个函数：`Overlaps` —— 时间轴唯一的
    /// 「两个占位是否撞」判据。搬移前同样的判断被写了 5 遍
    /// （`RowHasConflict` / `RowIsOccupied` / `BlockOverlapsOthers` /
    /// `TimeOverlaps` / `BottomRowNear`），数学一样、排除规则不同。
    ///
    /// 这里钉住它的**数学**：半开区间、贴边不算撞。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineRowLayoutTests
    {
        internal static void Run()
        {
            TestDisjointDoesNotOverlap();
            TestTouchingEdgesDoNotOverlap();
            TestPartialOverlap();
            TestFullContainment();
            TestIdenticalIntervals();
            TestMatchesLegacyExpressions();
        }

        private static void TestDisjointDoesNotOverlap()
        {
            Program.Check(!TimelineRowLayout.Overlaps(0f, 10f, 20f, 30f),
                "完全分开：不撞");
            Program.Check(!TimelineRowLayout.Overlaps(20f, 30f, 0f, 10f),
                "完全分开（反过来）：不撞");
        }

        /// <summary>
        /// **贴边不算撞** —— 这是现状五处写法共同的语义。
        ///
        /// 两块正好贴在一起（`aEnd == bStart`）时，画面上是"挨着"而不是
        /// "叠着"，所以判为不撞。改动这一点会让整张谱的行数变。
        /// </summary>
        private static void TestTouchingEdgesDoNotOverlap()
        {
            Program.Check(!TimelineRowLayout.Overlaps(0f, 10f, 10f, 20f),
                "右边正好贴左边：不撞");
            Program.Check(!TimelineRowLayout.Overlaps(10f, 20f, 0f, 10f),
                "左边正好贴右边：不撞");
        }

        private static void TestPartialOverlap()
        {
            Program.Check(TimelineRowLayout.Overlaps(0f, 10f, 5f, 15f),
                "右边压住左边一半：撞");
            Program.Check(TimelineRowLayout.Overlaps(5f, 15f, 0f, 10f),
                "左边压住右边一半：撞");
            Program.Check(TimelineRowLayout.Overlaps(0f, 10f, 9f, 20f),
                "只压住 1 像素：撞");
        }

        private static void TestFullContainment()
        {
            Program.Check(TimelineRowLayout.Overlaps(0f, 100f, 10f, 20f),
                "大区间套住小区间：撞");
            Program.Check(TimelineRowLayout.Overlaps(10f, 20f, 0f, 100f),
                "小区间在大区间里：撞");
        }

        private static void TestIdenticalIntervals()
        {
            Program.Check(TimelineRowLayout.Overlaps(0f, 10f, 0f, 10f),
                "两个完全一样的区间：撞");
        }

        /// <summary>
        /// **保真**：和搬移前的五种写法逐位等价。
        ///
        /// 这五种在现状里是同一个数学的三种写法（正向 / 返回式 / 反向），
        /// 统一成一种之后必须保证结果一模一样。
        /// </summary>
        private static void TestMatchesLegacyExpressions()
        {
            float[] starts = new float[] { 0f, 5f, 10f, 37.5f, 100f };
            float[] ends = new float[] { 1f, 10f, 20f, 40f, 101f };

            for (int i = 0; i < starts.Length; i++)
            {
                for (int j = 0; j < ends.Length; j++)
                {
                    float aStart = starts[i];
                    float aEnd = ends[j];
                    float bStart = ends[i];
                    float bEnd = starts[j] + 20f;

                    // 老写法一：三个重叠判定用的正向判定
                    bool legacyForward = aStart < bEnd && bStart < aEnd;
                    // 老写法二：TimeOverlaps 的返回式
                    bool legacyReturn = aStart < bEnd && bStart < aEnd;
                    // 老写法三：BottomRowNear 的反向判定（不撞就跳过）
                    bool legacyReverse = !(aStart >= bEnd || bStart >= aEnd);

                    bool actual = TimelineRowLayout.Overlaps(aStart, aEnd, bStart, bEnd);

                    Program.CheckEqual(legacyForward, actual,
                        "保真：与正向判定一致");
                    Program.CheckEqual(legacyReturn, actual,
                        "保真：与返回式判定一致");
                    Program.CheckEqual(legacyReverse, actual,
                        "保真：与反向判定一致");
                }
            }
        }
    }
}
