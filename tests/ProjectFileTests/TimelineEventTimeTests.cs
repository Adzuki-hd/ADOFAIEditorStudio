using System;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineEventTime` 的测试。
    ///
    /// 这个类收的是**事件的时间换算**：格内时间 ↔ 角度。
    /// 搬移前同样的算法散在三处，其中 `CommitFollowerDrag` 是**内联重算**的
    /// —— 一旦 bpm 口径变了，它就会和另外两处对不上。
    ///
    /// 这里的测试全部是**保真测试**：锁的是搬移前的公式。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineEventTimeTests
    {
        internal static void Run()
        {
            TestEffectiveBpm();
            TestEffectiveBpmFloor();
            TestStartTime();
            TestStartTimeClampsNegative();
            TestDuration();
            TestAngleDelta();
            TestMatchesLegacyFormulasExactly();
            TestNanBehaviourMatchesMathfMax();
        }

        /// <summary>
        /// `Mathf.Max(a, b)` 的等价复刻（Unity: `a &gt; b ? a : b`）。
        /// </summary>
        private static float Max(float a, float b)
        {
            return a > b ? a : b;
        }

        // ------------------------------------------------------------ bpm

        private static void TestEffectiveBpm()
        {
            Program.CheckNear(120f, TimelineEventTime.EffectiveBpm(120f, 1f), 0.0001f,
                "bpm：谱面 bpm × 变速 1");
            Program.CheckNear(60f, TimelineEventTime.EffectiveBpm(120f, 0.5f), 0.0001f,
                "bpm：变速 0.5 → 一半");
            Program.CheckNear(240f, TimelineEventTime.EffectiveBpm(120f, 2f), 0.0001f,
                "bpm：变速 2 → 两倍");
        }

        private static void TestEffectiveBpmFloor()
        {
            // 下限 0.001 —— 免得除零把时间算成天文数字。
            Program.CheckNear(0.001f, TimelineEventTime.EffectiveBpm(0f, 1f), 0.0001f,
                "bpm：谱面 bpm 为 0 → 取下限 0.001");
            Program.CheckNear(0.001f, TimelineEventTime.EffectiveBpm(120f, 0f), 0.0001f,
                "bpm：变速为 0 → 取下限 0.001");
        }

        // ------------------------------------------------------------ 起始时间

        private static void TestStartTime()
        {
            // 角度偏移 0 → 起始时间就是格进入时刻。
            Program.CheckNear(10f, TimelineEventTime.StartTime(10f, 120f, 0f), 0.0001f,
                "起始时间：没有偏移就落在格上");

            // **1 拍 = 180°**：bpm 120 时一拍是 0.5 秒。
            Program.CheckNear(10.5f, TimelineEventTime.StartTime(10f, 120f, 180f), 0.0001f,
                "起始时间：180° = 一拍 = 0.5 秒");
            // 360° = 两拍 = 1 秒。
            Program.CheckNear(11f, TimelineEventTime.StartTime(10f, 120f, 360f), 0.0001f,
                "起始时间：360° = 两拍 = 1 秒");
            // 90° = 半拍 = 0.25 秒。
            Program.CheckNear(10.25f, TimelineEventTime.StartTime(10f, 120f, 90f), 0.0001f,
                "起始时间：90° = 半拍 = 0.25 秒");
        }

        private static void TestStartTimeClampsNegative()
        {
            // 偏移为负、且格进入时刻为 0 → 钳到 0（谱面时间不能是负的）。
            Program.CheckNear(0f, TimelineEventTime.StartTime(0f, 120f, -180f), 0.0001f,
                "起始时间：负值被钳到 0");
            Program.CheckNear(0f, TimelineEventTime.StartTime(-5f, 120f, 0f), 0.0001f,
                "起始时间：负的格进入时刻被钳到 0");
        }

        // ------------------------------------------------------------ 时长

        private static void TestDuration()
        {
            // bpm 120 → 1 拍 = 0.5 秒。时长单位是拍。
            Program.CheckNear(0.5f, TimelineEventTime.Duration(1f, 120f), 0.0001f,
                "时长：1 拍 = 0.5 秒");
            Program.CheckNear(2f, TimelineEventTime.Duration(4f, 120f), 0.0001f,
                "时长：4 拍 = 2 秒");
            Program.CheckNear(1f, TimelineEventTime.Duration(1f, 60f), 0.0001f,
                "时长：bpm 60 时 1 拍 = 1 秒");
            Program.CheckNear(0f, TimelineEventTime.Duration(0f, 120f), 0.0001f,
                "时长：零时长");
        }

        // ------------------------------------------------------------ 角度

        private static void TestAngleDelta()
        {
            // **1 拍 = 180°** → bpm 120 时每秒 360°。
            Program.CheckNear(360f, TimelineEventTime.AngleDelta(1f, 120f), 0.0001f,
                "角度：bpm 120 时 1 秒 = 360°");
            Program.CheckNear(180f, TimelineEventTime.AngleDelta(1f, 60f), 0.0001f,
                "角度：bpm 60 时 1 秒 = 180°");
            Program.CheckNear(-180f, TimelineEventTime.AngleDelta(-0.5f, 120f), 0.0001f,
                "角度：往回拖是负角度");
            Program.CheckNear(0f, TimelineEventTime.AngleDelta(0f, 120f), 0.0001f,
                "角度：不动就是 0");
        }

        // ------------------------------------------------------------ 保真

        /// <summary>
        /// **最关键的一条：新类和搬移前的公式必须逐位相同。**
        ///
        /// 这里把 `GetEventStartTime` / `GetEventDuration` / `CommitFollowerDrag`
        /// 三处的原公式抄过来当期望值。
        /// </summary>
        private static void TestMatchesLegacyFormulasExactly()
        {
            float[] chartBpms = new float[] { 60f, 120f, 180f, 240f };
            float[] speeds = new float[] { 0.25f, 0.5f, 1f, 1.5f, 2f };
            float[] entryTimes = new float[] { 0f, 3.5f, 30.25f };
            float[] angleOffsets = new float[] { -360f, -90f, 0f, 90f, 180f, 360f };
            float[] durations = new float[] { 0f, 0.5f, 1f, 4f };

            for (int i = 0; i < chartBpms.Length; i++)
            {
                for (int j = 0; j < speeds.Length; j++)
                {
                    for (int k = 0; k < entryTimes.Length; k++)
                    {
                        for (int l = 0; l < angleOffsets.Length; l++)
                        {
                            // 老：GetEventStartTime
                            float legacyBpm = Max(0.001f, chartBpms[i] * speeds[j]);
                            float legacyStart = Max(0f,
                                entryTimes[k] + angleOffsets[l] / 180f * 60f / legacyBpm);

                            float bpm = TimelineEventTime.EffectiveBpm(
                                chartBpms[i], speeds[j]);
                            float start = TimelineEventTime.StartTime(
                                entryTimes[k], bpm, angleOffsets[l]);

                            Program.CheckNear(legacyStart, start, 0.0001f,
                                "保真：起始时间");
                        }
                    }
                }
            }

            for (int i = 0; i < chartBpms.Length; i++)
            {
                for (int j = 0; j < speeds.Length; j++)
                {
                    for (int l = 0; l < durations.Length; l++)
                    {
                        // 老：GetEventDuration
                        float legacyBpm = Max(0.001f, chartBpms[i] * speeds[j]);
                        float legacyDuration = durations[l] * 60f / legacyBpm;

                        float bpm = TimelineEventTime.EffectiveBpm(
                            chartBpms[i], speeds[j]);
                        float duration = TimelineEventTime.Duration(durations[l], bpm);

                        Program.CheckNear(legacyDuration, duration, 0.0001f,
                            "保真：时长");

                        // 老：CommitFollowerDrag 内联的角度折算
                        float legacyAngle = 1.25f * legacyBpm * 3f;
                        Program.CheckNear(legacyAngle,
                            TimelineEventTime.AngleDelta(1.25f, bpm), 0.0001f,
                            "保真：角度折算");
                    }
                }
            }
        }

        /// <summary>
        /// **NaN 行为必须和 `Mathf.Max` 一致。**
        ///
        /// Unity 的 `Mathf.Max(a, b)` 是 `a &gt; b ? a : b`，
        /// 所以 `Mathf.Max(0f, NaN)` 返回 **NaN**。
        /// 如果新类写成 `x &gt; 0f ? x : 0f`，NaN 会被悄悄变成 0 ——
        /// 谱面里出现一个 NaN 时间戳，从"看得见的怪"变成"看不见的怪"。
        /// </summary>
        private static void TestNanBehaviourMatchesMathfMax()
        {
            float nan = float.NaN;

            // 老：Mathf.Max(0.001f, bpm) —— NaN 时返回 NaN
            float legacyBpm = Max(0.001f, nan * 1f);
            float bpm = TimelineEventTime.EffectiveBpm(nan, 1f);
            Program.CheckEqual(legacyBpm, bpm, "NaN：bpm 与 Mathf.Max 一致");

            // 老：Mathf.Max(0f, entryTime + ...) —— NaN 时返回 NaN
            float legacyStart = Max(0f, 1f + nan);
            float start = TimelineEventTime.StartTime(1f, 120f, nan);
            Program.CheckEqual(legacyStart, start, "NaN：起始时间与 Mathf.Max 一致");
        }
    }
}
