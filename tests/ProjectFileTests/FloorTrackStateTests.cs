using System;
using ADOFAIEditorStudio.Preview.Timeline;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `FloorTrackState` 的求值测试：一格的六个通道各自独立求值，
    /// 互不干扰。
    ///
    /// 为什么通道要拆开：谱面里一条 `positionOffset: [8, null]` 只动 X 轴，
    /// Y 轴要留给别的动画。把 Vector2 当一个整体处理，就得在每个用到的地方
    /// 单独判 null——那是现在这一批 bug 的来源之一。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// </summary>
    internal static class FloorTrackStateTests
    {
        private static float Linear(float t)
        {
            return t;
        }

        internal static void Run()
        {
            TestEmptyFloorUsesBaseline();
            TestEachChannelIsIndependent();
            TestChannelsCanDifferAtSameTime();
            TestSettledPoseIsCached();
            TestNativeResetRequiresReapplyingAnimatedPoses();
        }

        private static void TestNativeResetRequiresReapplyingAnimatedPoses()
        {
            Program.Check(FloorTrackState.MustWritePose(true, true, true),
                "动画格即使姿态与上帧相同，也必须重写原生复位后的变换");
            Program.Check(FloorTrackState.MustWritePose(false, false, true),
                "首次看到的静止格仍需写入");
            Program.Check(FloorTrackState.MustWritePose(false, true, false),
                "静止格被别的写入者改动后仍需纠正");
            Program.Check(!FloorTrackState.MustWritePose(false, true, true),
                "确认仍停在最近写入姿态的静止格可跳过");
        }

        /// <summary>
        /// 缓存判据是「此刻有没有事件正在插值」，不是「所有事件都跑完了」。
        ///
        /// 后者在本谱上一败涂地（域耗时 0.710→0.700）：绝大多数格的事件
        /// 都在播放头后面还没开始，按那个判据全算没收敛。
        /// </summary>
        private static void TestSettledPoseIsCached()
        {
            FloorTrackState state = new FloorTrackState();
            state.SetBaseline(0f, 0f, 0f, 100f, 100f, 1f);
            // 第 2 秒才开始、跑 2 秒的位移：0 → 10，第 4 秒到终值。
            state.PositionX.Add(2d, 2f, 10f, Linear);
            state.Sort();

            // 事件还没开始：常量（baseline），可缓存。
            Program.CheckNear(0f, state.EvaluatePose(0.5).X, 0.001f, "事件前应为基线");
            // 插值中：不可缓存，每个时间点都要给出不同的值。
            Program.CheckNear(2.5f, state.EvaluatePose(2.5f).X, 0.001f, "四分之一处应为 2.5");
            Program.CheckNear(5f, state.EvaluatePose(3f).X, 0.001f, "半程应为 5");
            Program.CheckNear(7.5f, state.EvaluatePose(3.5f).X, 0.001f, "四分之三处应为 7.5");
            // 跑完之后：常量，可缓存。
            Program.CheckNear(10f, state.EvaluatePose(4f).X, 0.001f, "跑完应为终值 10");
            Program.CheckNear(10f, state.EvaluatePose(99f).X, 0.001f, "远晚于终点也应是 10");
            // 退回插值区：缓存不能污染。
            Program.CheckNear(5f, state.EvaluatePose(3f).X, 0.001f, "退回半程仍应为 5");
            Program.CheckNear(0f, state.EvaluatePose(1f).X, 0.001f, "退回事件前应为基线");

            // 全部无事件的格子：任何时刻都是 baseline，全程命中缓存。
            FloorTrackState empty = new FloorTrackState();
            empty.SetBaseline(7f, 8f, 0f, 100f, 100f, 1f);
            Program.CheckNear(7f, empty.EvaluatePose(0.0).X, 0.001f, "空格：X 等于基线");
            Program.CheckNear(7f, empty.EvaluatePose(1234.5).X, 0.001f, "空格：任意时刻都是基线");

            // 两条事件中间的空隙：也是常量，取前一条的终值。
            FloorTrackState gap = new FloorTrackState();
            gap.SetBaseline(0f, 0f, 0f, 100f, 100f, 1f);
            gap.PositionX.Add(0d, 1f, 10f, Linear);
            gap.PositionX.Add(5d, 1f, 20f, Linear);
            gap.Sort();
            Program.CheckNear(10f, gap.EvaluatePose(2f).X, 0.001f, "两段之间应停在前一段终值");
            Program.CheckNear(10f, gap.EvaluatePose(4.9f).X, 0.001f, "空隙末尾仍是 10");
            Program.CheckNear(20f, gap.EvaluatePose(6f).X, 0.001f, "第二段跑完应为 20");
        }

        private static void TestEmptyFloorUsesBaseline()
        {
            FloorTrackState state = new FloorTrackState();
            state.SetBaseline(1f, 2f, 30f, 100f, 100f, 1f);

            FloorPose pose = state.Evaluate(0.0);
            Program.CheckNear(1f, pose.X, 0.001f, "空格：X 应等于基线");
            Program.CheckNear(2f, pose.Y, 0.001f, "空格：Y 应等于基线");
            Program.CheckNear(30f, pose.Rotation, 0.001f, "空格：旋转应等于基线");
            Program.CheckNear(100f, pose.ScaleX, 0.001f, "空格：X 缩放应等于基线");
            Program.CheckNear(100f, pose.ScaleY, 0.001f, "空格：Y 缩放应等于基线");
            Program.CheckNear(1f, pose.Opacity, 0.001f, "空格：不透明度应等于基线");
        }

        private static void TestEachChannelIsIndependent()
        {
            // 只给 X 轴和透明度加动画，其余通道必须保持在基线上。
            FloorTrackState state = new FloorTrackState();
            state.SetBaseline(1f, 2f, 30f, 100f, 100f, 1f);

            state.PositionX.Add(0.0, 2f, 5f, Linear);
            state.Opacity.Add(0.0, 2f, 0f, Linear);

            FloorPose pose = state.Evaluate(1.0);
            // X 从 1 插值到 5，走到一半 → 3
            Program.CheckNear(3f, pose.X, 0.001f, "通道独立：X 应在插值中途");
            // Y / 旋转 / 缩放从未被写，必须原样
            Program.CheckNear(2f, pose.Y, 0.001f, "通道独立：Y 不该被 X 的动画带动");
            Program.CheckNear(30f, pose.Rotation, 0.001f, "通道独立：旋转不该被动");
            Program.CheckNear(100f, pose.ScaleX, 0.001f, "通道独立：X 缩放不该被动");
            // 透明度从 1 插值到 0，走到一半 → 0.5
            Program.CheckNear(0.5f, pose.Opacity, 0.001f, "通道独立：透明度应在插值中途");
        }

        private static void TestChannelsCanDifferAtSameTime()
        {
            // 六个通道各自有自己的时间轴，同一时刻状态完全不同。
            FloorTrackState state = new FloorTrackState();
            state.SetBaseline(0f, 0f, 0f, 100f, 100f, 1f);

            state.PositionX.Add(0.0, 4f, 10f, Linear);
            state.Rotation.Add(2.0, 0f, 90f, Linear);
            state.ScaleY.Add(0.0, 4f, 0f, Linear);

            FloorPose pose = state.Evaluate(2.0);
            Program.CheckNear(5f, pose.X, 0.001f, "多通道：t=2 时 X 应到一半");
            Program.CheckNear(90f, pose.Rotation, 0.001f, "多通道：t=2 时旋转刚被设置，应立刻生效");
            Program.CheckNear(50f, pose.ScaleY, 0.001f, "多通道：t=2 时 Y 缩放应到一半");
        }
    }
}
