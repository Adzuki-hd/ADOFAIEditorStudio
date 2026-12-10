using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `RowPacking` 的行装箱测试。
    ///
    /// 这个纯函数是时间轴唯一一处「块该放第几行」的实现，四个入口
    /// （打开谱面 / 重置排版 / 缩放后 / 切固定排版）都要走它。
    ///
    /// 所以测试钉的不是"某些具体行号"，而是**四条不变量** ——
    /// 只要它们成立，排布就是对的，换实现也不会破坏语义：
    ///
    /// 1. **不重叠**：同一行里任意两块的时间区间不相交
    /// 2. **贴顶**：每块都放在"它此刻能放的最高行"
    /// 3. **优先级**：优先级高的块，行号不会比"本来能更靠上的低优先级块"更大
    /// 4. **可复现**：同样输入任意次调用，结果逐位相同
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests -c Release`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class RowPackingTests
    {
        internal static void Run()
        {
            TestEmpty();
            TestSingleItem();
            TestNonOverlappingShareRow();
            TestOverlappingGoDifferentRows();
            TestTouchingEdgesShareRow();
            TestPriorityDecidesWhoGetsTop();
            TestSamePrioritySortedByStart();
            TestDeterministic();
            TestPackInvariants();
            TestPinnedKeepsRow();
            TestPinnedOccupiesRow();
            TestPinnedRowGapShared();
            TestPinnedNegativeFallsBack();
            TestGroupedBands();
            TestGroupedMergesSmallTypes();
        }

        /// <summary>
        /// **钉住的行号原样保留。** 「重置时间轴排版」时模块整体不动就靠它：
        /// 成员保持当前行，非成员块绕开。
        /// </summary>
        private static void TestPinnedKeepsRow()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 0f, 1f, 1),
            };
            // 不钉：两块同一时段，分到 0 / 1 两行。
            int[] free = RowPacking.Pack(items);
            Program.Check(free[0] != free[1], "不钉：同时段两块不同行");

            // 钉第二块到第 5 行：它必须留在 5，第一块照常贴顶。
            int[] pinned = RowPacking.Pack(items, new[] { -1, 5 });
            Program.CheckEqual(0, pinned[0], "钉住：非成员照常贴顶");
            Program.CheckEqual(5, pinned[1], "钉住：成员保持在原行");
        }

        /// <summary>钉住的行已经被占了：非成员块不许挤进去。</summary>
        private static void TestPinnedOccupiesRow()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 0f, 1f, 1),
            };
            int[] rows = RowPacking.Pack(items, new[] { 0, -1 });
            Program.CheckEqual(0, rows[0], "钉住：成员在第 0 行");
            Program.CheckEqual(1, rows[1], "钉住：同时段的非成员被挤到下一行");
        }

        /// <summary>同一行里时间不重叠的话，非成员块仍然可以和钉住的成员共用。</summary>
        private static void TestPinnedRowGapShared()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 10f, 1f, 0),   // 钉在第 0 行
                Item(0, 0f, 1f, 1),    // 在它前面，能共用第 0 行
                Item(0, 11f, 1f, 2),   // 贴着它后面，也能共用
            };
            int[] rows = RowPacking.Pack(items, new[] { 0, -1, -1 });
            Program.CheckEqual(0, rows[0], "钉住：成员在第 0 行");
            Program.CheckEqual(0, rows[1], "钉住：前面的空档可以共用");
            Program.CheckEqual(0, rows[2], "钉住：后面的贴边可以共用");
        }

        /// <summary>`-1` 表示不钉；全是 `-1` 时和普通装箱完全一致。</summary>
        private static void TestPinnedNegativeFallsBack()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 0f, 1f, 1),
                Item(1, 5f, 1f, 2),
            };
            int[] free = RowPacking.Pack(items);
            int[] allFree = RowPacking.Pack(items, new[] { -1, -1, -1 });
            for (int i = 0; i < free.Length; i++)
            {
                Program.CheckEqual(free[i], allFree[i], "钉住：全 -1 等价于普通装箱[" + i + "]");
            }

            // 长度对不上时退化成普通装箱（防御坏调用）。
            int[] bad = RowPacking.Pack(items, new[] { 9 });
            for (int i = 0; i < free.Length; i++)
            {
                Program.CheckEqual(free[i], bad[i], "钉住：长度不符退化成普通装箱[" + i + "]");
            }
        }

        /// <summary>
        /// **严格分带：大类型之间不许交错。**
        ///
        /// 用户 2026-12-06 报的现象：`AAAABBBB` 缩放几下变成 `AAABA`。
        /// 根因是全局首次适配允许后一类钻前一类的空隙。
        /// </summary>
        private static void TestGroupedBands()
        {
            // A 类（priority 0）三个块时间分散，B 类（priority 1）两个块正好落在 A 的空隙里。
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 10f, 1f, 1),
                Item(0, 20f, 1f, 2),
                Item(1, 5f, 1f, 3),    // 落在 A 的空隙里 —— Pack 会把它塞进 A 的行
                Item(1, 15f, 1f, 4),
            };
            int[] rows = RowPacking.PackGrouped(items, 1);

            int maxA = Math.Max(rows[0], Math.Max(rows[1], rows[2]));
            int minB = Math.Min(rows[3], rows[4]);
            Program.Check(minB > maxA,
                "分带：B 类整体在 A 类下面（minB=" + minB + " > maxA=" + maxA + "）");
        }

        /// <summary>
        /// **块少的类型并入「其他」段**，不各占一行。
        ///
        /// 否则一张谱几十种零星类型 = 几十个「一行一个块」的空行。
        /// </summary>
        private static void TestGroupedMergesSmallTypes()
        {
            // A 类 3 块（≥ 阈值 3，独占带）；B、C 各 1 块（并入「其他」）。
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 10f, 1f, 1),
                Item(0, 20f, 1f, 2),
                Item(1, 100f, 1f, 3),   // B 类，1 块
                Item(2, 200f, 1f, 4),   // C 类，1 块
            };
            int[] rows = RowPacking.PackGrouped(items, 3);

            int maxBig = Math.Max(rows[0], Math.Max(rows[1], rows[2]));
            Program.Check(rows[3] > maxBig, "并入：B 类排在 A 类之后");
            Program.Check(rows[4] > maxBig, "并入：C 类排在 A 类之后");
            // 「其他」段内按时间装箱：B(100s) 和 C(200s) 不重叠 → 应该共用同一行。
            Program.CheckEqual(rows[3], rows[4],
                "并入：两个零星类型在「其他」段里共用一行（不各占一行）");
        }

        private static RowPackingItem Item(int priority, float start, float span, int tie)
        {
            return new RowPackingItem
            {
                Priority = priority,
                Start = start,
                Span = span,
                TieBreak = tie,
            };
        }

        private static void TestEmpty()
        {
            Program.CheckEqual(0, RowPacking.Pack(null).Length, "空输入：返回空数组");
            Program.CheckEqual(0, RowPacking.Pack(new List<RowPackingItem>()).Length,
                "空列表：返回空数组");
        }

        private static void TestSingleItem()
        {
            var items = new List<RowPackingItem> { Item(0, 5f, 1f, 0) };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(1, rows.Length, "单块：一个结果");
            Program.CheckEqual(0, rows[0], "单块：放在第 0 行");
        }

        /// <summary>时间上不重叠的两块应该共用一行 —— 这是"一屏摊开整张谱"的前提。</summary>
        private static void TestNonOverlappingShareRow()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 1f, 0),
                Item(0, 5f, 1f, 1),
            };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(0, rows[0], "不重叠：第一块在第 0 行");
            Program.CheckEqual(0, rows[1], "不重叠：第二块也挤进第 0 行");
        }

        private static void TestOverlappingGoDifferentRows()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 3f, 0),
                Item(0, 1f, 3f, 1),
            };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(0, rows[0], "重叠：第一块在第 0 行");
            Program.CheckEqual(1, rows[1], "重叠：第二块被挤到第 1 行");
        }

        /// <summary>**贴边不算撞** —— 和 `TimelineRowLayout.Overlaps` 同一套半开区间语义。</summary>
        private static void TestTouchingEdgesShareRow()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 0f, 2f, 0),   // [0, 2)
                Item(0, 2f, 2f, 1),   // [2, 4) —— 正好贴边
            };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(0, rows[1], "贴边：第二块仍然能挤进第 0 行");
        }

        /// <summary>优先级小的先挑行 —— 高优先级占上面，低优先级往下去。</summary>
        private static void TestPriorityDecidesWhoGetsTop()
        {
            var items = new List<RowPackingItem>
            {
                Item(9, 0f, 2f, 0),   // 低优先级，但时间更早
                Item(1, 0f, 2f, 1),   // 高优先级，时间相同
            };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(0, rows[1], "优先级：高优先级（1）拿第 0 行");
            Program.CheckEqual(1, rows[0], "优先级：低优先级（9）被挤到第 1 行");
        }

        /// <summary>同优先级按起点先后 —— 早的占上面。</summary>
        private static void TestSamePrioritySortedByStart()
        {
            var items = new List<RowPackingItem>
            {
                Item(0, 10f, 2f, 0),
                Item(0, 0f, 2f, 1),
            };
            int[] rows = RowPacking.Pack(items);
            Program.CheckEqual(0, rows[0], "同优先级：早的在第 0 行");
            Program.CheckEqual(0, rows[1], "同优先级不重叠：也能挤进第 0 行");
        }

        /// <summary>同样输入，多次调用结果必须逐位相同（可复现 = 这次重做的核心目标）。</summary>
        private static void TestDeterministic()
        {
            var items = new List<RowPackingItem>();
            for (int i = 0; i < 40; i++)
            {
                items.Add(Item(i % 5, (i * 7) % 23, 1f + (i % 3), i));
            }
            int[] first = RowPacking.Pack(items);
            for (int round = 0; round < 5; round++)
            {
                int[] again = RowPacking.Pack(items);
                Program.CheckEqual(first.Length, again.Length, "可复现：长度一致");
                for (int i = 0; i < first.Length; i++)
                {
                    if (first[i] != again[i])
                    {
                        Program.Check(false, "可复现：第 " + i + " 块行号变了（"
                            + first[i] + " → " + again[i] + "）");
                        return;
                    }
                }
            }
            Program.Check(true, "可复现：5 轮调用结果逐位相同");
        }

        /// <summary>
        /// 两条**结构性不变量**（不依赖具体输入）：
        ///   · 不重叠：同一行里任意两块的时间区间不相交
        ///   · 贴顶：每块的行号 = 它放到那一步时"能放的最高行"
        /// </summary>
        private static void TestPackInvariants()
        {
            var items = new List<RowPackingItem>();
            // 造一批带交错的块，覆盖"同类型密集"和"跨类型重叠"两种情况。
            for (int i = 0; i < 60; i++)
            {
                items.Add(Item(i % 4, (i * 3) % 17 * 0.5f, 0.4f + (i % 5) * 0.7f, i));
            }
            int[] rows = RowPacking.Pack(items);

            // ① 不重叠
            var byRow = new Dictionary<int, List<int>>();
            for (int i = 0; i < rows.Length; i++)
            {
                List<int> bucket;
                if (!byRow.TryGetValue(rows[i], out bucket))
                {
                    bucket = new List<int>();
                    byRow.Add(rows[i], bucket);
                }
                bucket.Add(i);
            }
            int overlaps = 0;
            foreach (KeyValuePair<int, List<int>> pair in byRow)
            {
                List<int> bucket = pair.Value;
                for (int a = 0; a < bucket.Count; a++)
                {
                    for (int b = a + 1; b < bucket.Count; b++)
                    {
                        RowPackingItem x = items[bucket[a]];
                        RowPackingItem y = items[bucket[b]];
                        bool clash = x.Start < y.Start + y.Span
                            && y.Start < x.Start + x.Span;
                        if (clash)
                        {
                            overlaps++;
                        }
                    }
                }
            }
            Program.CheckEqual(0, overlaps, "不变量：同一行里没有任何两块时间重叠");

            // ② 贴顶：行号连续且没有空行（空行 = 有块没贴到最高）
            int maxRow = -1;
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i] > maxRow)
                {
                    maxRow = rows[i];
                }
            }
            bool[] used = new bool[maxRow + 1];
            for (int i = 0; i < rows.Length; i++)
            {
                used[rows[i]] = true;
            }
            int holes = 0;
            for (int r = 0; r <= maxRow; r++)
            {
                if (!used[r])
                {
                    holes++;
                }
            }
            Program.CheckEqual(0, holes, "不变量：行号没有空洞（每块都贴到最高可用行）");
        }
    }
}
