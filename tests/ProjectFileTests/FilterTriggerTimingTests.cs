using System;
using ADOFAIEditorStudio.Preview;

namespace ADOFAIEditorStudio.Tests
{
    internal static class FilterTriggerTimingTests
    {
        internal static void Run()
        {
            TestTriggerStaysInactiveOnRoundedDownHoldBoundary();
            TestTriggerSuppressesOnlyAfterExactStart();
        }

        private static void TestTriggerStaysInactiveOnRoundedDownHoldBoundary()
        {
            const double triggerStart = 52.8d;
            const double ownStart = 52.782456d;
            float boundary = FrameHoldBoundary.TimeBefore(triggerStart);
            Program.Check((double)(float)triggerStart < triggerStart && (double)boundary == (double)(float)triggerStart,
                "样例必须覆盖原生 start 转 float 向下舍入、恰好与定格边界相等的情况");
            Program.Check(!FilterTriggerTiming.Suppresses(triggerStart, ownStart, boundary),
                "定格边界严格早于 disableOthers 原生起点，不能因 float 向下舍入就提前关闭其他滤镜");
        }

        private static void TestTriggerSuppressesOnlyAfterExactStart()
        {
            const double triggerStart = 52.8d;
            const double earlierOwnStart = 52.782456d;
            float boundary = FrameHoldBoundary.TimeBefore(triggerStart);
            Program.Check(!FilterTriggerTiming.Suppresses(triggerStart, earlierOwnStart, boundary),
                "triggerStart 尚未到达时，较早已开启的其他滤镜必须保持启用");
            float after = NextFloat(boundary);
            Program.Check((double)after > triggerStart,
                "下一相邻 float 必须已越过原生起点，作为真正触发后的对照");
            Program.Check(FilterTriggerTiming.Suppresses(triggerStart, earlierOwnStart, after),
                "帧时间越过 disableOthers 原生起点后，才应抑制较早开启的其他滤镜");
            Program.Check(!FilterTriggerTiming.Suppresses(triggerStart, triggerStart, after),
                "同一原生起点的开启事件与 disableOthers 不分先后，不能误压制同刻开启者");
        }

        private static float NextFloat(float value)
        {
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            return BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0);
        }
    }
}
