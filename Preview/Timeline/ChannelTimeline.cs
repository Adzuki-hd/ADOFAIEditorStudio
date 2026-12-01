using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio.Preview.Timeline
{
    /// <summary>
    /// 单个通道的事件时间轴：一堆 (起始时间, 时长, 目标值, 缓动)，
    /// 给一个绝对时间，算出那一刻该是哪个值。
    ///
    /// **这个类是纯函数。** 它不读场景、不读别的域、不记上一帧算过什么。
    /// 同一个 `t` 调几次都是同一个结果——这是「拖动到任意位置画面都对」
    /// 的前提，也是为什么它被单独拆出来、能脱离 Unity 跑单元测试。
    ///
    /// 不依赖 Unity 和 DOTween：缓动走 `Func&lt;float, float&gt;`，
    /// 由调用方传进来。这样测试工程不需要引用游戏程序集。
    ///
    /// ## 求值规则
    ///
    /// 事件按起始时间升序。给定 `t`：
    ///
    ///   1. 二分找最后一个 `起始 &lt;= t` 的事件，记作 `cur`；
    ///   2. 没有这样的事件 → 返回 false，值用 fallback；
    ///   3. `cur` 的起始是负无穷（散开段）→ 直接返回它的目标值，不插值；
    ///   4. 时长 &lt;= 0，或者 `t` 已过 `cur.起始 + cur.时长` → 返回 `cur` 的目标值；
    ///   5. 否则 → 从起点插值到 `cur` 的目标值。
    ///
    /// **第 4 条是关键。** 一次性的补间跑完停在终点，不会自己弹回去；
    /// 求值器每帧重算，所以「已经结束」也必须继续按终值写。
    ///
    /// **时长 &lt;= 0 当作「立刻跑完」**，不是「永久插值」。谱面里
    /// `opacity: 0, duration: 0` 这种写法就是用来越过一切、当场生效的。
    /// </summary>
    internal sealed class ChannelTimeline
    {
        private struct Entry
        {
            internal double Start;
            internal float Duration;
            internal float Value;
            /// <summary>把 0..1 的进度映射成 0..1 的曲线值。null 等于线性。</summary>
            internal Func<float, float> Ease;
        }

        private readonly List<Entry> entries = new List<Entry>();

        /// <summary>事件数量。诊断用。</summary>
        internal int Count
        {
            get { return entries.Count; }
        }

        /// <summary>
        /// `t` 时刻这个通道是不是**常量**，以及这个常量能保持到什么时候。
        ///
        /// **这才是能缓存的那个判据。** 一开始我用的是「最后一个事件跑完的时刻」
        /// （`t >= 全部结束`），在本谱上等于白改：2620 格里绝大多数格的事件
        /// 都在播放头**后面**还没开始，按那个判据全算「没收敛」，
        /// 缓存一次都命中不了 —— 实测域耗时 0.710 → 0.700，纹丝不动。
        ///
        /// 真正的判据是「此刻有没有事件正在跑」：
        ///   · 有 → 值随 t 连续变化，不能缓存；
        ///   · 没有 → 值是上一段跑完的终值（或事件还没开始时的 baseline），
        ///     一直保持到下一条事件开始。
        ///
        /// 所以返回两样：能不能缓存，以及缓存到哪个时刻为止。
        /// 播放头在事件间隙里扫过去时全是命中，只有真正经过事件窗口才现算。
        /// </summary>
        internal bool TryGetConstantUntil(double t, out double until)
        {
            until = double.PositiveInfinity;
            if (entries.Count == 0)
            {
                // 一条事件都没有：这个通道永远等于 baseline。
                return true;
            }

            int index = FindLastStarted(t);
            if (index < 0)
            {
                // 第一条事件还没开始：等于 fallback，保持到那条事件开始。
                until = entries[0].Start;
                return true;
            }

            Entry current = entries[index];
            // 散开段从负无穷开始、时长 0 —— 它本身就是常量。
            if (!double.IsNegativeInfinity(current.Start)
                && t < current.Start + current.Duration)
            {
                // 正在插值：值每帧都在变。
                return false;
            }

            until = index + 1 < entries.Count
                ? entries[index + 1].Start
                : double.PositiveInfinity;
            return true;
        }

        /// <summary>加入一个事件。加完要调一次 <see cref="Sort"/>。</summary>
        internal void Add(double start, float duration, float value, Func<float, float> ease)
        {
            entries.Add(new Entry
            {
                Start = start,
                Duration = duration,
                Value = value,
                Ease = ease
            });
        }

        /// <summary>
        /// 按起始时间稳定排序。
        ///
        /// 稳定是必要的：同一时刻有多条事件时，后加的那条应当赢
        /// （谱面里同一格上多条事件按书写顺序生效）。`List.Sort` 不保证
        /// 稳定，所以这里手写插入排序——每个通道的事件是个位数量级，
        /// 不值得为它引入额外的排序设施。
        /// </summary>
        internal void Sort()
        {
            for (int i = 1; i < entries.Count; i++)
            {
                Entry current = entries[i];
                int j = i - 1;
                while (j >= 0 && entries[j].Start > current.Start)
                {
                    entries[j + 1] = entries[j];
                    j--;
                }
                entries[j + 1] = current;
            }
        }

        /// <summary>
        /// 求 `t` 时刻的值。没有任何事件影响时返回 false，值用 `fallback`。
        /// </summary>
        internal bool TryEvaluate(double t, float fallback, out float value)
        {
            value = fallback;
            if (entries.Count == 0)
            {
                return false;
            }

            int index = FindLastStarted(t);
            if (index < 0)
            {
                return false;
            }

            Entry current = entries[index];

            // 散开段：起始是负无穷，代表「在格出现之前一直保持这个状态」。
            // 它的目标值就是绝对位置，不该再往前插值。
            if (double.IsNegativeInfinity(current.Start))
            {
                value = current.Value;
                return true;
            }

            float duration = current.Duration;
            if (duration <= 0f)
            {
                value = current.Value;
                return true;
            }

            double elapsed = t - current.Start;
            if (elapsed >= duration)
            {
                value = current.Value;
                return true;
            }

            float origin = OriginValue(index, fallback);
            if (elapsed <= 0d)
            {
                value = origin;
                return true;
            }

            float ratio = (float)(elapsed / duration);
            Func<float, float> ease = current.Ease;
            float eased = ease == null ? ratio : ease(ratio);
            value = origin + (current.Value - origin) * eased;
            return true;
        }

        /// <summary>
        /// 二分找最后一个 `起始 &lt;= t` 的下标。没有则返回 -1。
        /// </summary>
        private int FindLastStarted(double t)
        {
            int low = 0;
            int high = entries.Count - 1;
            int result = -1;
            while (low <= high)
            {
                int mid = low + ((high - low) >> 1);
                if (entries[mid].Start <= t)
                {
                    result = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }
            return result;
        }

        /// <summary>
        /// 第 `index` 条事件的插值起点：**紧邻的那一条的终值**，没有就用 `fallback`。
        ///
        /// **不要加「前一条已经跑完」这个条件。** 那是错的，而且错得能看见。
        ///
        /// 原生 `ffxMoveDecorationsPlus.StartEffect` 建新 tween 之前会先
        ///     value.Kill(complete: true);
        /// 而 `Kill(complete:true)` 在 DOTween 里是**同步**执行 OnComplete 的
        /// （`TweenManager.Complete` → `Tween.DoGoto(→∞)` → 写终值并回调），
        /// 于是紧接着读的 `dec.pivotPosVec` / `dec.rotAngle` / `dec.scaleVec`
        /// 已经是**前一条事件的终值**——前一条跑没跑完都一样，没跑完就被
        /// 强行拽到终点。
        ///
        /// 所以重叠事件的语义是「后一条从前一条的**终点**起步」。
        /// 原来写成「往回找最近一条已经跑完的」，于是一段重叠里它会越过
        /// 所有还在插值的前驱、接上更早那条留下的值，起点整个错掉。
        /// 杪夏实测（767 万个采样点，对比原生语义）：现状偏 1407 点、
        /// 最大差 150°（tag `p2.2` 的三重重叠旋转：原生 60，旧写法 -90）。
        /// </summary>
        private float OriginValue(int index, float fallback)
        {
            return index <= 0 ? fallback : entries[index - 1].Value;
        }
    }
}
