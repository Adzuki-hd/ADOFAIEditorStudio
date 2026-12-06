using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 同格事件重排 —— 「纵向行号写回 `actions` 顺序」的唯一判据。
    ///
    /// ## 为什么只重排同格内
    ///
    /// 取证结论（`.tmp-decomp/asm/scnGame.cs` 的 `ApplyEventsToFloors`）：
    /// 游戏**按 `floor` 分桶**，然后逐格把桶里的事件按数组顺序施加。
    ///
    /// ```
    /// for (num = 0; num < events.Count; num++)
    ///     array[levelEvent.floor].Add(levelEvent);   // 分桶
    /// // 之后逐格 foreach (LevelEvent e in obj2) 施加
    /// ```
    ///
    /// **⇒ 跨格的相对顺序对游戏毫无影响**，只有同格内的先后有意义。
    ///
    /// 而且游戏自己存盘时（`LevelData.Encode`）就用
    /// `levelEvents.OrderBy(x => x.floor)` —— `OrderBy` 是**稳定排序**，
    /// 同 `floor` 的元素保持原数组顺序。所以「同格内换序」是唯一能被
    /// 游戏存档保留下来的顺序信息，跨格重排会被游戏下次存盘直接抹掉。
    ///
    /// ## 为什么单独抽成一个类
    ///
    /// 这个函数决定「写回时把哪一行搬到哪一行」，搬错就是改坏用户的谱面。
    /// 它必须能在没有 Unity、没有游戏的情况下被单测逐个钉住 ——
    /// 所以只收 `int`，不碰 `LevelEvent`。
    /// </summary>
    internal static class TimelineActionOrder
    {
        /// <summary>
        /// 一条事件在 `actions` 里的身份：它在数组里的下标、它属于哪一格、它排第几行。
        ///
        /// **下标是唯一的权威来源**：写回时就是按它去原文里搬行，
        /// 所以这里不做任何「按值比较」的推断 —— 完全信任调用方给的这三样。
        /// </summary>
        internal struct Entry
        {
            /// <summary>在 `actions` 数组里的下标（0 起）。</summary>
            internal int Index;

            /// <summary>事件所属的格（`LevelEvent.floor`）。</summary>
            internal int Floor;

            /// <summary>在时间轴上排第几行（`BlockPlacement.Row`）。</summary>
            internal int Row;
        }

        /// <summary>
        /// 算出「同格内按行号重排」之后，每个下标应该搬到哪个下标的**位置**。
        ///
        /// 返回的数组 `perm` 长度等于 `entries.Count`，含义是：
        /// **重排后第 `i` 位放的是原来的 `perm[i]` 号**。
        /// 调用方拿它去搬 `actions` 的文本行即可。
        ///
        /// ## 具体规则
        ///
        /// 1. 每个格**各自独立**排序，跨格的位置一个都不动。
        ///    （格内的下标集合是固定的，所以重排后格子之间不会交错。）
        /// 2. 格内按 `Row` 升序 —— 行号小的排前面，就是「时间轴上靠上的先施加」。
        /// 3. `Row` 相同时**保持原数组顺序**（稳定排序）。
        ///    这一条不是可选的：同一行可能叠着时间上不重叠的多个事件，
        ///    没有行号能区分它们，退回原序是唯一不制造随机变化的选择。
        /// 4. `Floor` 相同但 `Row` 不同的，一定按 Row 排 —— 这正是要落地的语义。
        ///
        /// ## 为什么不用 LINQ 的 `OrderBy`
        ///
        /// 这个项目是 net48 / C# 7.3，`OrderBy` 稳定但要装箱比较器、
        /// 且在拖动每帧调用的路径上不合适。这里用 `List.Sort` 加**显式比较器**
        /// 自己保稳定：先比 Row，Row 相同再比**原下标** —— 原下标天然递增，
        /// 所以「按下标次序兜底」等价于稳定排序，且不依赖实现的稳定性。
        /// </summary>
        internal static int[] ComputePermutation(IList<Entry> entries)
        {
            if (entries == null || entries.Count == 0)
            {
                return new int[0];
            }

            int count = entries.Count;
            int[] perm = new int[count];
            for (int i = 0; i < count; i++)
            {
                perm[i] = i;
            }

            // **按格分组**：key = floor，value = 该格在 entries 里的下标清单。
            // 组内清单天然按 entries 顺序（也就是 actions 数组顺序）排好。
            var byFloor = new Dictionary<int, List<int>>();
            for (int i = 0; i < count; i++)
            {
                int floor = entries[i].Floor;
                List<int> group;
                if (!byFloor.TryGetValue(floor, out group))
                {
                    group = new List<int>();
                    byFloor.Add(floor, group);
                }
                group.Add(i);
            }

            // 组数 == 条目数（每格一个事件）时什么都不用做，直接原序返回。
            // 这是最常见的谱面形态，省掉一次字典分配。
            if (byFloor.Count == count)
            {
                return perm;
            }

            foreach (KeyValuePair<int, List<int>> pair in byFloor)
            {
                List<int> group = pair.Value;
                if (group.Count < 2)
                {
                    continue;
                }

                // **只在格内下标上排，排完填回 perm 的同几个位置。**
                //
                // 关键：重排后这些下标仍然落在这几个位置（只是内部换序），
                // 所以跨格的位置一个都不会动 —— 这正是要的语义。
                List<int> sorted = new List<int>(group);
                sorted.Sort(delegate (int a, int b)
                {
                    int byRow = entries[a].Row.CompareTo(entries[b].Row);
                    // Row 相同 → 退回原下标。原下标递增，等价于稳定排序。
                    return byRow != 0 ? byRow : a.CompareTo(b);
                });

                for (int k = 0; k < group.Count; k++)
                {
                    perm[group[k]] = sorted[k];
                }
            }

            return perm;
        }

        /// <summary>
        /// 这个排列是不是**不需要动**（每个位置都放回它自己）。
        ///
        /// 写回前用它短路：整张谱同格内已经是行号序时，一个字节都不用改。
        /// 这既省事，也让「写回」这件事在绝大多数情况下无副作用。
        /// </summary>
        internal static bool IsIdentity(int[] perm)
        {
            if (perm == null)
            {
                return true;
            }
            for (int i = 0; i < perm.Length; i++)
            {
                if (perm[i] != i)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 行号有变化时，**同格内**会不会真的改变顺序 —— 只读校验用。
        ///
        /// 返回受影响的格数。0 表示「怎么排都一样」，写入毫无意义。
        /// </summary>
        internal static int CountAffectedFloors(IList<Entry> entries)
        {
            int[] perm = ComputePermutation(entries);
            if (IsIdentity(perm))
            {
                return 0;
            }

            var affected = new HashSet<int>();
            for (int i = 0; i < perm.Length; i++)
            {
                if (perm[i] != i)
                {
                    affected.Add(entries[i].Floor);
                }
            }
            return affected.Count;
        }
    }
}
