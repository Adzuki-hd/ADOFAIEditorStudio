using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 一个待装箱的块：它在时间轴上占哪一段、属于哪类。
    ///
    /// **只有时间，没有像素。** 这是本次重做最关键的一条：
    /// 排版一旦读了像素，就会被缩放和 BPM 牵着走（见 `时间轴重构进度.md`）。
    /// </summary>
    internal struct RowPackingItem
    {
        /// <summary>类型优先级：**小的先占上面的行**。</summary>
        internal int Priority;

        /// <summary>起点（秒）。</summary>
        internal float Start;

        /// <summary>占位跨度（秒），必须 &gt; 0（零会让同位置的两块叠在一行）。</summary>
        internal float Span;

        /// <summary>同优先级、同起点时的次序（floorId / 源序）。</summary>
        internal int TieBreak;
    }

    /// <summary>
    /// 行装箱 —— **时间轴唯一的一处「块该放第几行」实现**。
    ///
    /// ## 算法（照搬 `RepackRowsByTypePriority`，一字不改）
    ///
    /// 1. 按「优先级 → 起点 → 次序 → 原下标」排序
    /// 2. 逐块做**全局首次适配**：从第 0 行往下扫，第一个放得下就放
    /// 3. 都放不下就新开一行
    ///
    /// **注意它不是"先给每个类型划一段行"** —— 注释里说的"按类型分带"
    /// 是**结果**：高优先级的类型先把上面的行占满，后面的类型只能往下走，
    /// 于是自然形成自上而下的分带。这个区别很重要：
    ///
    ///   · 显式分带 = 某类只用某段行，别的类**不许挤进来**
    ///   · 首次适配 = 任何类都可以用任何空位，只是高优先级先挑
    ///
    /// 后者更紧凑（同类型空隙能被别的类型用掉），也是现在的实际行为。
    ///
    /// ## 冲突判据
    ///
    /// **半开区间 `[start, end)`**：贴边不算撞（`ends[at-1] &gt; start` 是严格大于）。
    /// 这和 `TimelineRowLayout.Overlaps` 是同一套语义。
    ///
    /// ## 为什么不在这里算占位
    ///
    /// 「一块占多长」由调用方算（`Span` 字段）。这样排版和"占位口径"解耦 ——
    /// 换口径不用动装箱，装箱也不用认识 duration / 缩放 / BPM。
    /// </summary>
    internal static class RowPacking
    {
        /// <summary>
        /// 装箱。返回数组按**输入下标**给行号（`rows[i]` = 第 i 块放在第几行）。
        ///
        /// 行号从 0 开始，连续，越小越靠上。
        /// </summary>
        internal static int[] Pack(IList<RowPackingItem> items)
        {
            return Pack(items, null);
        }

        /// <summary>
        /// 装箱，带「钉住」的行号：`pinnedRows[i] >= 0` 表示第 i 块固定在该行，
        /// 不参与首次适配，只把它的时间区间先占进那一行。
        ///
        /// **用途：重置时间轴排版时模块整体不动** —— 成员保持当前行号，
        /// 非成员块绕开它们装箱（同一行里时间不重叠的话仍然可以共用）。
        /// `pinnedRows` 为 null 或长度对不上时退化成普通装箱。
        /// </summary>
        internal static int[] Pack(IList<RowPackingItem> items, IList<int> pinnedRows)
        {
            if (items == null || items.Count == 0)
            {
                return new int[0];
            }
            int count = items.Count;
            if (pinnedRows != null && pinnedRows.Count != count)
            {
                pinnedRows = null;
            }
            int[] rows = new int[count];

            // **排序：优先级 → 起点 → 次序 → 原下标。**
            //
            // 原下标兜底保证「完全相同的两块」也有确定先后（可复现）。
            int[] order = new int[count];
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
            }
            Array.Sort(order, delegate (int a, int b)
            {
                int byPriority = items[a].Priority.CompareTo(items[b].Priority);
                if (byPriority != 0)
                {
                    return byPriority;
                }
                int byStart = items[a].Start.CompareTo(items[b].Start);
                if (byStart != 0)
                {
                    return byStart;
                }
                int byTie = items[a].TieBreak.CompareTo(items[b].TieBreak);
                return byTie != 0 ? byTie : a.CompareTo(b);
            });

            // 每行维护一张「按起点排好」的区间表（二分插入，只比相邻两段）。
            var rowStarts = new List<List<float>>();
            var rowEnds = new List<List<float>>();

            // **钉住的行先占好。** 行号可能跳得很远（模块在下面），
            // 中间的空行也建出来 —— 首次适配会先填这些空行，不会浪费。
            int maxPinned = -1;
            if (pinnedRows != null)
            {
                for (int i = 0; i < count; i++)
                {
                    if (pinnedRows[i] > maxPinned)
                    {
                        maxPinned = pinnedRows[i];
                    }
                }
            }
            for (int r = 0; r <= maxPinned; r++)
            {
                rowStarts.Add(new List<float>());
                rowEnds.Add(new List<float>());
            }
            if (pinnedRows != null)
            {
                for (int i = 0; i < count; i++)
                {
                    int pinned = pinnedRows[i];
                    if (pinned < 0)
                    {
                        continue;
                    }
                    rows[i] = pinned;
                    float start = items[i].Start;
                    float span = items[i].Span;
                    if (span < 0f)
                    {
                        span = 0f;
                    }
                    int at = LowerBound(rowStarts[pinned], start);
                    rowStarts[pinned].Insert(at, start);
                    rowEnds[pinned].Insert(at, start + span);
                }
            }

            for (int k = 0; k < count; k++)
            {
                int index = order[k];
                if (pinnedRows != null && pinnedRows[index] >= 0)
                {
                    continue;
                }
                float start = items[index].Start;
                float span = items[index].Span;
                if (span < 0f)
                {
                    span = 0f;
                }
                float end = start + span;

                int row = -1;
                for (int r = 0; r < rowStarts.Count; r++)
                {
                    List<float> starts = rowStarts[r];
                    List<float> ends = rowEnds[r];
                    int at = LowerBound(starts, start);
                    bool clash = (at > 0 && ends[at - 1] > start)
                        || (at < starts.Count && starts[at] < end);
                    if (!clash)
                    {
                        starts.Insert(at, start);
                        ends.Insert(at, end);
                        row = r;
                        break;
                    }
                }
                if (row < 0)
                {
                    rowStarts.Add(new List<float> { start });
                    rowEnds.Add(new List<float> { end });
                    row = rowStarts.Count - 1;
                }
                rows[index] = row;
            }
            return rows;
        }

        /// <summary>
        /// **分组装箱：严格分带。**
        ///
        /// > [!warning] 当前**没有任何调用点**（2026-12-06 用户否掉了分带）
        /// > 保留是因为实现和测试都是对的，将来真要"按类型分段"时可以直接用。
        /// > **不要**把它接回排版主路径 —— 它会让每个类型各占一段，
        /// > 大类型在视口外时那一整段就是空行（用户截图里那些空行的来源）。
        ///
        /// 按 `Priority` 分组（组间顺序 = 优先级升序），每组只能从
        /// 「上一组用掉的最后一行之后」开始找位置 —— 于是 A 类全在上、
        /// B 类全在下，**永远不会交错**。
        ///
        /// ## 和 `Pack` 的区别（重要）
        ///
        /// | | `Pack`（全局首次适配） | `PackGrouped`（严格分带） |
        /// | --- | --- | --- |
        /// | 后一类的块能否用前一类的空隙 | **能** | 不能 |
        /// | 行数 | 少（紧凑） | 多（每类各占一段） |
        /// | 会不会交错 | **会** | 不会 |
        ///
        /// 2026-12-06 用户报的真实现象：`AAAABBBB` 缩放几下变成 `AAABA` ——
        /// 根因就是 `Pack` 允许 B 塞进 A 的空隙里。缩小时占位变小、空隙变大，
        /// B 就钻进去了。所谓"按类堆叠"只在时间分布凑巧时成立。
        ///
        /// ⇒ **要"从上往下按类堆叠"这个效果，就必须用这个函数**，不能用 `Pack`。
        /// </summary>
        internal static int[] PackGrouped(IList<RowPackingItem> items, int minGroupSize = 1)
        {
            if (items == null || items.Count == 0)
            {
                return new int[0];
            }
            int count = items.Count;
            int[] rows = new int[count];

            // 按优先级分桶。`SortedDictionary` 的键序就是"谁在上"的顺序。
            var groups = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < count; i++)
            {
                int priority = items[i].Priority;
                List<int> bucket;
                if (!groups.TryGetValue(priority, out bucket))
                {
                    bucket = new List<int>();
                    groups.Add(priority, bucket);
                }
                bucket.Add(i);
            }

            // **只让"块够多"的类型独占带**（阈值 `minGroupSize`）。
            //
            // 块数少的类型（1~2 个）如果也各占一段，一张谱几十种类型就会多出
            // 几十个「一行一个块」的空行 —— 视觉上非常稀疏（2026-12-06 用户报）。
            // 所以它们全部并进**最后一段「其他」**，带内仍按时间装箱。
            //
            // ⇒ 大类型（运镜、轨道这类几十上百个的）依然一眼能认出分带；
            //    零星类型不再制造空行。
            //
            // 阈值 = 1 时退化成"所有类型各自独占带"（旧行为）。
            var bandOrder = new List<List<int>>();
            var others = new List<int>();
            foreach (KeyValuePair<int, List<int>> pair in groups)
            {
                if (pair.Value.Count >= minGroupSize)
                {
                    bandOrder.Add(pair.Value);
                }
                else
                {
                    others.AddRange(pair.Value);
                }
            }
            if (others.Count > 0)
            {
                // 「其他」排在所有大类型之后 —— 大类型先占上面的行。
                bandOrder.Add(others);
            }

            var rowStarts = new List<List<float>>();
            var rowEnds = new List<List<float>>();

            foreach (List<int> group in bandOrder)
            {
                // 组内按「起点 → 次序 → 原下标」排（可复现）。
                group.Sort(delegate (int a, int b)
                {
                    int byStart = items[a].Start.CompareTo(items[b].Start);
                    if (byStart != 0)
                    {
                        return byStart;
                    }
                    int byTie = items[a].TieBreak.CompareTo(items[b].TieBreak);
                    return byTie != 0 ? byTie : a.CompareTo(b);
                });

                // **本组只能从这一行开始**（上一组用掉的行之后）。
                int bandStart = rowStarts.Count;

                for (int k = 0; k < group.Count; k++)
                {
                    int index = group[k];
                    float start = items[index].Start;
                    float span = items[index].Span;
                    if (span < 0f)
                    {
                        span = 0f;
                    }
                    float end = start + span;

                    int row = -1;
                    for (int r = bandStart; r < rowStarts.Count; r++)
                    {
                        List<float> starts = rowStarts[r];
                        List<float> ends = rowEnds[r];
                        int at = LowerBound(starts, start);
                        bool clash = (at > 0 && ends[at - 1] > start)
                            || (at < starts.Count && starts[at] < end);
                        if (!clash)
                        {
                            starts.Insert(at, start);
                            ends.Insert(at, end);
                            row = r;
                            break;
                        }
                    }
                    if (row < 0)
                    {
                        rowStarts.Add(new List<float> { start });
                        rowEnds.Add(new List<float> { end });
                        row = rowStarts.Count - 1;
                    }
                    rows[index] = row;
                }
            }
            return rows;
        }

        /// <summary>`list` 里第一个 &gt;= value 的下标（二分）。</summary>
        private static int LowerBound(List<float> list, float value)
        {
            int low = 0;
            int high = list.Count;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (list[mid] < value)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }
    }
}
