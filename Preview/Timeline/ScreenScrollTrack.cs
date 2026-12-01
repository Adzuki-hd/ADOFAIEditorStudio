using System;

namespace ADOFAIEditorStudio.Preview.Timeline
{
    /// <summary>
    /// 屏幕滚动的偏移求值：**按事件序列正向累加**，不是每段从零重算。
    ///
    /// ## 为什么必须累加
    ///
    /// 原版 `ScreenScroll`（`Assembly-CSharp.decompiled.cs:88191`）是一个常驻组件：
    ///
    ///     private void Update() { scrollOffset += scrollSpeed * Time.deltaTime; }
    ///     private void OnEnable() { scrollOffset = Vector2.zero; }
    ///
    /// 而 `ffxScreenScrollPlus.StartEffect` 只做一件事（`:71536`）：
    ///
    ///     screenScroll.enabled = scrollX != 0 || scrollY != 0;
    ///     screenScroll.scrollSpeed = new Vector2(scrollX, scrollY) * cond.song.pitch;
    ///
    /// 所以 `scrollSpeed` 是**持续值** —— 两条连续的非零滚动事件之间，
    /// 原版一直在按上一条的速度累加，不会因为"新事件开始了"就把偏移归零。
    ///
    /// 按 `(t - 本段起点) * 本段速度` 逐段重算会在每个事件交界处把偏移
    /// 打回 0 再重新长起来 —— 画面上一跳一跳。这是可以看见的 bug，不是
    /// 精度问题。
    ///
    /// ## 零滚动的语义
    ///
    /// 零速度事件把 `enabled` 置 false（组件停渲染），**下一条非零事件
    /// 重新启用时 `OnEnable` 会把 `scrollOffset` 清空**。所以累计值在
    /// 零滚动处作废，之后从 0 重新开始。
    ///
    /// 这个类不依赖 Unity，能脱离游戏跑单元测试。
    /// </summary>
    internal static class ScreenScrollTrack
    {
        /// <summary>
        /// 预先算好每一段的**起始偏移**（进入这一段那一刻，画面上已经累计了多少）。
        ///
        /// 传进来的三个数组必须已按时间升序、且长度一致。`speedX` / `speedY`
        /// 是每段的持续速度（已经除过 100 并乘过 pitch，和原版
        /// `SetScreenScroll` 的 `scrollSpeed` 同单位）。
        /// </summary>
        internal static void ComputeStartOffsets(
            double[] startTimes,
            float[] speedX,
            float[] speedY,
            out float[] startOffsetX,
            out float[] startOffsetY)
        {
            int count = startTimes == null ? 0 : startTimes.Length;
            startOffsetX = new float[count];
            startOffsetY = new float[count];
            if (count == 0)
            {
                return;
            }

            // 第一条事件之前组件是停着的（`OnEnable` 还没跑过），偏移为 0。
            startOffsetX[0] = 0f;
            startOffsetY[0] = 0f;

            for (int i = 1; i < count; i++)
            {
                float previousSpeedX = speedX[i - 1];
                float previousSpeedY = speedY[i - 1];

                if (previousSpeedX == 0f && previousSpeedY == 0f)
                {
                    // 上一条是零滚动：组件停用。这一条重新启用时会走
                    // `OnEnable`，那条会把 offset 清空 —— 所以从 0 开始。
                    startOffsetX[i] = 0f;
                    startOffsetY[i] = 0f;
                    continue;
                }

                // 上一条还在滚：从那一刻到这一刻，原版一直在累加。
                double elapsed = startTimes[i] - startTimes[i - 1];
                if (elapsed < 0d)
                {
                    elapsed = 0d;
                }

                startOffsetX[i] = startOffsetX[i - 1] + (float)elapsed * previousSpeedX;
                startOffsetY[i] = startOffsetY[i - 1] + (float)elapsed * previousSpeedY;
            }
        }

        /// <summary>
        /// 求某一时刻的偏移：该段起始偏移 + 段内已经滚过的量。
        ///
        /// 零速度的段返回 0 —— 那时组件是停用的，画面不偏移，
        /// 返回什么值都不会被画出来；返回 0 是最简单的一致选择。
        ///
        /// `time` 用 double：谱面时间本身就是 double，而 `angleOffset`
        /// 换算出来的差能小到 3.9e-6 秒（85bpm、offset -0.001），
        /// float 在几百秒量级的 ULP 比它还大，会把两条事件压成同一时刻。
        /// </summary>
        internal static float EvaluateOffset(
            float segmentStartOffset,
            double segmentStartTime,
            float segmentSpeed,
            float unusedAxisSpeed,
            double time)
        {
            if (segmentSpeed == 0f)
            {
                return 0f;
            }

            double elapsed = time - segmentStartTime;
            if (elapsed < 0d)
            {
                elapsed = 0d;
            }

            return segmentStartOffset + (float)elapsed * segmentSpeed;
        }
    }
}
