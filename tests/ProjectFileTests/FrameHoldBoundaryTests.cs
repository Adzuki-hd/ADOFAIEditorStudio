using ADOFAIEditorStudio.Preview;

namespace ADOFAIEditorStudio.Tests
{
    internal static class FrameHoldBoundaryTests
    {
        internal static void Run()
        {
            TestTimeBeforeIsStrictlyEarlierAndPreservesNormalKeys();
            TestTimeBeforeNeverMovesBackwardWithinNormalWindow();
        }

        private static void TestTimeBeforeIsStrictlyEarlierAndPreservesNormalKeys()
        {
            double[] starts =
            {
                212.000001d,
                212.000008d,
                512.000012d,
                1024.00002d
            };
            for (int i = 0; i < starts.Length; i++)
            {
                double start = starts[i];
                float before = FrameHoldBoundary.TimeBefore(start);
                Program.Check((double)before < start,
                    "定格边界必须严格早于远端事件起点 #" + i);
                Program.Check((double)before > start - 0.0001d,
                    "定格边界只退一个相邻 float，不能跳回整段开头 #" + i);
            }
        }

        private static void TestTimeBeforeNeverMovesBackwardWithinNormalWindow()
        {
            const double normalStart = 212.000001d;
            const double farStart = normalStart + 5d / 180d * 60d / 95d;
            float held = FrameHoldBoundary.TimeBefore(farStart);
            Program.Check((double)held >= normalStart,
                "远端帧定格在正常窗口末端时，正常窗口的 opacity/位置关键帧仍须已开始");
            Program.Check((double)held < farStart,
                "远端事件尚未开始，不能把远端相机或透明目标算进定格帧");
            Program.Check(!((double)(float)farStart < farStart),
                "此样例确实覆盖了直接转 float 会向下舍入的边界");
        }
    }
}
