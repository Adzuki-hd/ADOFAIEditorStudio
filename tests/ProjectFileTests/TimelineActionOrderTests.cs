using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineActionOrder` 的同格重排测试。
    ///
    /// 这个纯函数决定「写回 `.adofai` 时把哪一行搬到哪一行」，搬错就是
    /// 改坏用户的谱面 —— 所以每一条规则都单独钉住：
    ///
    /// 1. 跨格不动（游戏按 floor 分桶，跨格顺序无意义，重排上去也会被游戏存盘抹掉）
    /// 2. 格内按 Row 升序
    /// 3. Row 相同保持原序（稳定）
    /// 4. 已经是行号序时返回恒等排列（写回可以短路）
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests -c Release`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineActionOrderTests
    {
        internal static void Run()
        {
            TestSingleFloorSortedAlready();
            TestSingleFloorNeedsReorder();
            TestCrossFloorNeverMoves();
            TestStableWhenRowsEqual();
            TestEmptyAndNull();
            TestOneEntryPerFloorIsIdentity();
            TestCountAffectedFloors();
            TestInterleavedFloorsStayInPlace();
        }

        private static TimelineActionOrder.Entry E(int index, int floor, int row)
        {
            return new TimelineActionOrder.Entry { Index = index, Floor = floor, Row = row };
        }

        /// <summary>同格内已经是行号序 —— 不该动。</summary>
        private static void TestSingleFloorSortedAlready()
        {
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 5, 0), E(1, 5, 1), E(2, 5, 2)
            };
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            Program.CheckEqual("0,1,2", Join(perm), "同格已按行号序时保持恒等");
            Program.Check(TimelineActionOrder.IsIdentity(perm), "同格已按行号序时 IsIdentity 为真");
        }

        /// <summary>同格内行号是反的 —— 要翻过来，但位置集合不变。</summary>
        private static void TestSingleFloorNeedsReorder()
        {
            // 文件里是 row 2, 1, 0，重排后应该是 row 0, 1, 2
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 5, 2), E(1, 5, 1), E(2, 5, 0)
            };
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            // 重排后第 0 位放原来的 2 号（row 0），第 1 位放 1 号，第 2 位放 0 号
            Program.CheckEqual("2,1,0", Join(perm), "同格内按行号升序重排");
            Program.Check(!TimelineActionOrder.IsIdentity(perm), "真的变了，IsIdentity 为假");
        }

        /// <summary>**最要紧的一条**：跨格的相对位置一个都不许动。</summary>
        private static void TestCrossFloorNeverMoves()
        {
            // 交错：floor 1, floor 2, floor 1, floor 2
            // floor 1 的两个事件行号反着，floor 2 的正着
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 1, 9),   // floor 1, 后面的行
                E(1, 2, 0),   // floor 2
                E(2, 1, 3),   // floor 1, 前面的行 → 应该换到下标 0 的位置
                E(3, 2, 1),   // floor 2
            };
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            // 位置 0 和 2 属于 floor 1，之间换序；位置 1 和 3 属于 floor 2，不动
            Program.CheckEqual(2, perm[0], "跨格不动：位置 0 换成 floor1 的 row3（原下标 2）");
            Program.CheckEqual(0, perm[2], "跨格不动：位置 2 换成 floor1 的 row9（原下标 0）");
            Program.CheckEqual(1, perm[1], "floor2 在下标 1 的位置不动");
            Program.CheckEqual(3, perm[3], "floor2 在下标 3 的位置不动");
        }

        /// <summary>行号相同时必须保持原序 —— 否则同一行的块每次写回都会乱跳。</summary>
        private static void TestStableWhenRowsEqual()
        {
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 7, 4), E(1, 7, 4), E(2, 7, 4)
            };
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            Program.CheckEqual("0,1,2", Join(perm), "行号全相同保持原序（稳定）");

            // 混合：两个同行 + 一个不同行
            var mixed = new List<TimelineActionOrder.Entry>
            {
                E(0, 7, 4), E(1, 7, 2), E(2, 7, 4)
            };
            int[] perm2 = TimelineActionOrder.ComputePermutation(mixed);
            // row 2 的（下标 1）排最前；两个 row 4 的（下标 0、2）保持原序跟在后面
            Program.CheckEqual("1,0,2", Join(perm2), "行号不同按行号、相同保持原序");
        }

        private static void TestEmptyAndNull()
        {
            Program.CheckEqual(0, TimelineActionOrder.ComputePermutation(null).Length,
                "null 返回空数组");
            Program.CheckEqual(0, TimelineActionOrder.ComputePermutation(
                new List<TimelineActionOrder.Entry>()).Length, "空表返回空数组");
            Program.Check(TimelineActionOrder.IsIdentity(null), "null 排列视为恒等");
            Program.Check(TimelineActionOrder.IsIdentity(new int[0]), "空排列视为恒等");
        }

        /// <summary>每格只有一个事件 —— 最常见的谱面形态，必须直接恒等。</summary>
        private static void TestOneEntryPerFloorIsIdentity()
        {
            var entries = new List<TimelineActionOrder.Entry>();
            for (int i = 0; i < 20; i++)
            {
                entries.Add(E(i, i, 19 - i)); // 行号全反着，但每格只有一个
            }
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            Program.Check(TimelineActionOrder.IsIdentity(perm),
                "每格一个事件时，行号再怎么乱也不动");
        }

        private static void TestCountAffectedFloors()
        {
            // 两格需要重排，一格本来就对
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 1, 2), E(1, 1, 0),   // floor 1 要翻
                E(2, 2, 0), E(3, 2, 1),   // floor 2 本来就对
                E(4, 3, 5), E(5, 3, 4),   // floor 3 要翻
            };
            Program.CheckEqual(2, TimelineActionOrder.CountAffectedFloors(entries),
                "受影响格数只数真的变了的格");

            var allGood = new List<TimelineActionOrder.Entry>
            {
                E(0, 1, 0), E(1, 1, 1), E(2, 2, 0), E(3, 2, 1)
            };
            Program.CheckEqual(0, TimelineActionOrder.CountAffectedFloors(allGood),
                "全都对时受影响格数为 0（写回可短路）");
        }

        /// <summary>交错格重排后，每个下标仍然落在自己那一格的位子上（不串格）。</summary>
        private static void TestInterleavedFloorsStayInPlace()
        {
            var entries = new List<TimelineActionOrder.Entry>
            {
                E(0, 1, 5), E(1, 2, 5), E(2, 1, 1), E(3, 2, 1), E(4, 1, 3), E(5, 2, 3)
            };
            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            for (int i = 0; i < perm.Length; i++)
            {
                Program.CheckEqual(entries[i].Floor, entries[perm[i]].Floor,
                    "重排后位置 " + i + " 的格不变（不串格）");
            }
        }

        private static string Join(int[] values)
        {
            string result = "";
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    result += ",";
                }
                result += values[i];
            }
            return result;
        }
    }
}
