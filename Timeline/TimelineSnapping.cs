using System;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 吸附 —— 时间轴唯一的「吸到格线上」判据。
    ///
    /// ## 为什么抽它
    ///
    /// 搬移前，吸附有**两套**：拖块吸到**格边界**（`SnapBlockTime`）、
    /// 铅笔画圈吸到**四分之一格**（`SnapPencilTime`）。两套的骨架一模一样
    /// （二分找前后相邻两格 → 越界兜底 → 取边界），只有最后的数学不同：
    ///
    /// ```
    /// // 拖块：吸到更近的那条边界
    /// return (time - before) <= (after - time) ? before : after;
    ///
    /// // 铅笔：在两格之间按 1/4 等分，取最近的分界点
    /// float ratio = (time - before) / span;
    /// int step = Mathf.RoundToInt(ratio * steps);
    /// step = Mathf.Clamp(step, 0, steps);
    /// return before + span * step / steps;
    /// ```
    ///
    /// ## 为什么**不**把边界查找也收进来
    ///
    /// 二分（`LowerBoundFloors`）留在 `EditorTimelineView` —— 拖动时**每帧**
    /// 都要吸附，一次谱面几百上千格；纯函数要是接数组，就得每帧拷贝一份边界
    /// 数组进去，拖动时直接进 GC。所以这里只收「已经知道前后两条边界之后，
    /// 该吸到哪儿」。
    ///
    /// ## 纯函数、不依赖 Unity
    ///
    /// `Mathf.RoundToInt` 用 `(int)Math.Round(...)` 复刻：Unity 的实现就是
    /// `(int)Math.Round(f)`，而 `Math.Round` 默认是 **MidpointRounding.ToEven**
    /// （0.5 → 0、1.5 → 2、2.5 → 2）。所以 `1/4` 等分的中间点落点一致。
    /// </summary>
    internal static class TimelineSnapping
    {
        /// <summary>
        /// 吸到前后两条边界里**更近**的那一条。
        ///
        /// 正好居中时取**前一条**（老代码是 `&lt;=`，所以平局归前）。
        /// </summary>
        internal static float NearestBoundary(float time, float before, float after)
        {
            return (time - before) <= (after - time) ? before : after;
        }

        /// <summary>
        /// 吸到两格之间按 `steps` 等分的分界点上。
        ///
        /// `steps = 4` 就是「四分之一格」。老代码用 `Mathf.RoundToInt` 取整
        /// （**ToEven**：0.5 → 0、1.5 → 2），再把档位钳在 `[0, steps]`。
        /// 两格之间太近（`span ≤ 1e-5`）时直接落回前一条边界。
        /// </summary>
        internal static float QuarterCell(float time, float before, float after, int steps)
        {
            float span = after - before;
            if (span <= 1e-5f)
            {
                return before;
            }
            float ratio = (time - before) / span;
            int step = (int)Math.Round(ratio * steps);
            if (step < 0)
            {
                step = 0;
            }
            if (step > steps)
            {
                step = steps;
            }
            return before + span * step / steps;
        }
    }
}
