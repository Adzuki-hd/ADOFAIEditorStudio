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
        /// 在**已排序的锚点表**里找离 `time` 最近的一个。
        ///
        /// **没有半径门限。** 早先这里有个 `maxDistance`（屏幕 10 像素），
        /// 实测拖到别的块头上要来回瞄准好几次才吸得上 —— 门限一过就直接跳空。
        /// 现在改成「永远返回最近的那个」，谁该赢由调用方比距离决定：
        /// 锚点比最近的格线更近才吸锚点，否则吸格线（见
        /// `EditorTimelineView.SnapBlockMoveToAnchors`）。
        /// 于是锚点和格线的手感完全一致：不用瞄准，比的就是谁近。
        ///
        /// 用途：拖块时除了格线，还要能吸到**别的块的起止点**。事件时间不在格上
        /// （`angleOffset` 写的、或者变速推偏的），靠格线吸不准 —— 想把一个块的
        /// 结尾贴到另一个块的开头，只有把对方的时间当锚点才行。
        ///
        /// 二分找插入位置，只比左右两个邻居：有序表里最近的那个必定在「第一个
        /// 不小于 time 的」和「最后一个小于 time 的」之间。
        ///
        /// **平局归前一个**（和 `NearestBoundary` 的 `&lt;=` 同一条规矩），
        /// 否则两个事件贴在同一点时拖过去会左右乱跳。
        /// </summary>
        internal static bool TryNearestAnchor(float time, float[] sorted, int count,
            out float result)
        {
            result = time;
            if (sorted == null || count <= 0)
            {
                return false;
            }
            if (count > sorted.Length)
            {
                count = sorted.Length;
            }

            int lo = 0;
            int hi = count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (sorted[mid] < time)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            bool found = false;
            float best = time;
            float bestDistance = float.PositiveInfinity;

            // 后一条（第一个 >= time）。先算它，再算前一条 —— 后者用 <=，
            // 于是完全等距时前一条赢。
            if (lo < count)
            {
                float distance = sorted[lo] - time;
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = sorted[lo];
                    found = true;
                }
            }
            if (lo > 0)
            {
                float distance = time - sorted[lo - 1];
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = sorted[lo - 1];
                    found = true;
                }
            }

            if (found)
            {
                result = best;
            }
            return found;
        }

        /// <summary>
        /// 锚点和格线谁更近：**锚点严格更近才吸锚点**，平局归格线。
        ///
        /// 平局归格线的理由：格线是均匀网格，看得见、落在格上的事件才是常态；
        /// 锚点只在明显更近时才抢。反过来（平局归锚点）会让贴着格线放着的
        /// 事件块把旁边的块勾过去，看着像"格线不见了"。
        /// </summary>
        internal static bool AnchorPreferred(float rawTime, float anchorTime, float gridTime)
        {
            return Math.Abs(anchorTime - rawTime) < Math.Abs(gridTime - rawTime);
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
