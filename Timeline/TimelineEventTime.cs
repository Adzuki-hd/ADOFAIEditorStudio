using System;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 事件的时间换算 —— 时间轴唯一的「格内时间 ↔ 角度」口径。
    ///
    /// ## 为什么抽它
    ///
    /// 搬移前，事件的时间换算散在好几处，**其中一处是内联重算的**：
    ///
    ///   · `GetEventStartTime`（权威）—— `floor.entryTime + angleOffset/180×60÷bpm`
    ///   · `GetEventDuration` —— `duration × 60 ÷ bpm`
    ///   · `CommitFollowerDrag`（**内联**）—— `Δ秒 × bpm × 3`（位移折算成角度）
    ///
    /// 第三处自己又写了一遍 bpm 的算法（`Mathf.Max(0.001f, bpm × speed)`），
    /// 一旦 bpm 的口径变了（比如加了别的变速来源），它就会和前两处对不上 ——
    /// 表现出来是「拖跟随者时角度偏了一点，但参数栏的数字是对的」。
    ///
    /// ## 不依赖 Unity
    ///
    /// 测试工程（`tests/ProjectFileTests`）里没有 `scnEditor` / `LevelEvent`，
    /// 所以这里只收**已经取出来的数值**（格进入时刻、bpm、角度偏移），
    /// 游戏类型的转换留在 `EditorTimelineView` 那一层。
    ///
    /// ## `Mathf.Max` 的 NaN 语义
    ///
    /// 搬移前用的是 `Mathf.Max(0f, x)`。Unity 的实现是 `a &gt; b ? a : b`，
    /// 所以 `Mathf.Max(0f, NaN)` 返回 **NaN**（不是 0）。
    /// 这里用 `x &lt; 0f ? 0f : x` 复刻 —— NaN 参与 `&lt;` 恒假 → 返回 x = NaN，
    /// **和 `Mathf.Max` 一致**。写成 `x &gt; 0f ? x : 0f` 就错了（NaN 会变成 0）。
    /// </summary>
    internal static class TimelineEventTime
    {
        /// <summary>
        /// 这一格的实际 bpm = 谱面 bpm × 该格变速。
        ///
        /// **下限 0.001** —— 避免除零把时间算成天文数字。
        /// </summary>
        internal static float EffectiveBpm(float chartBpm, float floorSpeed)
        {
            float bpm = chartBpm * floorSpeed;
            return bpm < 0.001f ? 0.001f : bpm;
        }

        /// <summary>
        /// 事件的起始时间（秒）。
        ///
        /// 搬移前：`Mathf.Max(0f, floor.entryTime + angleOffset / 180f * 60f / bpm)`
        ///
        /// 角度与时间的换算是 **1 拍 = 180°**：一拍的时间是 `60 / bpm` 秒，
        /// 所以 `angleOffset` 度对应 `angleOffset / 180 × 60 / bpm` 秒。
        /// </summary>
        internal static float StartTime(float floorEntryTime, float bpm, float angleOffset)
        {
            float time = floorEntryTime + angleOffset / 180f * 60f / bpm;
            return time < 0f ? 0f : time;
        }

        /// <summary>
        /// 事件的持续时长（秒）。
        ///
        /// 搬移前：`duration × 60f / bpm`（`duration` 已被上游钳到 ≥ 0）。
        /// </summary>
        internal static float Duration(float duration, float bpm)
        {
            return duration * 60f / bpm;
        }

        /// <summary>
        /// 秒数折算成角度。
        ///
        /// 搬移前：`deltaSeconds × bpm × 3f` —— 因为 **1 拍 = 180°**，
        /// 而一拍是 `60 / bpm` 秒，所以每秒对应 `bpm × 3` 度。
        ///
        /// **两种场合都用这个公式**（数学一样）：
        ///
        ///   · **增量**：`CommitFollowerDrag` 算「拖动折算成多少度」
        ///   · **绝对偏移**：`ResolveAngleOffsetOnFloor` 算「落点离格线多少度」
        /// </summary>
        internal static float AngleDelta(float deltaSeconds, float bpm)
        {
            return deltaSeconds * bpm * 3f;
        }
    }
}
