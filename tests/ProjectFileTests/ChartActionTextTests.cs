using System;
using System.Collections.Generic;
using System.Text;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `ChartActionText` 的文本层搬行测试。
    ///
    /// 这一层比 `TimelineActionOrder` 更危险：它直接改 `.adofai` 的字节。
    /// 所以每一条都钉住「**除了搬动的那几行，一个字节都不许变**」：
    ///
    /// 1. 恒等排列 → 输出与输入**逐字节相同**（含 BOM、混用换行、缩进）
    /// 2. 换序 → 只有事件行换位，换行符留在原位
    /// 3. 格式不符（一条 event 跨多行 / 解析不出 floor）→ 拒绝，返回 false
    /// 4. 数组外的内容（settings / decorations）完全不受影响
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests -c Release`
    /// </summary>
    internal static class ChartActionTextTests
    {
        internal static void Run()
        {
            TestIdentityIsByteExact();
            TestSwapKeepsEverythingElse();
            TestMixedNewlinesStayInPlace();
            TestBomPreserved();
            TestRejectsMultiLineEvent();
            TestRejectsWhenNoActions();
            TestEmptyActionsArray();
            TestNestedBracketsInStrings();
        }

        /// <summary>真实文件形态的缩样：BOM + CRLF 开头 + 数组内 LF。</summary>
        private static string Sample()
        {
            var sb = new StringBuilder();
            sb.Append('﻿');
            sb.Append("{\r\n");
            sb.Append("  \"settings\": {\r\n");
            sb.Append("    \"bpm\": 180\r\n");
            sb.Append("  },\r\n");
            sb.Append("  \"actions\": [\n");
            sb.Append("    {\"floor\":0,\"eventType\":\"MoveCamera\",\"zoom\":150},\n");
            sb.Append("    {\"floor\":0,\"eventType\":\"RecolorTrack\",\"trackColor\":\"ffa830d1\"},\n");
            sb.Append("    {\"floor\":1,\"eventType\":\"MoveTrack\",\"opacity\":0},\n");
            sb.Append("    {\"floor\":1,\"eventType\":\"Twirl\"}\n");
            sb.Append("  ],\r\n");
            sb.Append("  \"decorations\": [\n");
            sb.Append("    {\"floor\":1,\"eventType\":\"AddDecoration\"}\n");
            sb.Append("  ]\r\n");
            sb.Append("}");
            return sb.ToString();
        }

        private static void TestIdentityIsByteExact()
        {
            string text = Sample();
            ChartActionText.Layout layout;
            bool located = ChartActionText.TryLocate(text, out layout);
            Program.Check(located, "能定位示例的 actions 数组");
            Program.CheckEqual(4, layout.Count, "示例里 4 条事件");
            Program.CheckEqual(0, layout.Floors[0], "第 0 条 floor");
            Program.CheckEqual(1, layout.Floors[3], "第 3 条 floor");

            string rebuilt = ChartActionText.ApplyPermutation(text, layout, new[] { 0, 1, 2, 3 });
            Program.Check(rebuilt == text, "恒等排列 → 输出与输入逐字节相同");
        }

        /// <summary>把前两条（同格）换序，其余一个字节都不许变。</summary>
        private static void TestSwapKeepsEverythingElse()
        {
            string text = Sample();
            ChartActionText.Layout layout;
            ChartActionText.TryLocate(text, out layout);

            string rebuilt = ChartActionText.ApplyPermutation(text, layout, new[] { 1, 0, 2, 3 });

            Program.Check(rebuilt.Contains("\"trackColor\":\"ffa830d1\"},\n    {\"floor\":0,\"eventType\":\"MoveCamera\""),
                "前两条同格事件换了序");
            Program.Check(rebuilt.Contains("\"eventType\":\"Twirl\"}\n  ],"),
                "原来最后一条（无尾逗号）换位后仍是数组末尾且不带逗号");
            Program.Check(rebuilt.StartsWith("﻿{\r\n  \"settings\"", StringComparison.Ordinal),
                "BOM 和 settings 段原样保留");
            Program.Check(rebuilt.Contains("  ],\r\n  \"decorations\": [\n"),
                "数组结束后的 decorations 段原样保留");
            Program.Check(rebuilt.EndsWith("\r\n}", StringComparison.Ordinal), "结尾原样保留");

            // 长度不该变：换序只是搬行，一个字符都不增删。
            Program.CheckEqual(text.Length, rebuilt.Length, "换序不改变总长度");
        }

        /// <summary>混用换行时，换行符跟位置走，不跟事件走。</summary>
        private static void TestMixedNewlinesStayInPlace()
        {
            var sb = new StringBuilder();
            sb.Append("{\"actions\": [\n");
            sb.Append("    {\"floor\":0,\"eventType\":\"A\"},");
            sb.Append("\r\n"); // 这一条后面是 CRLF
            sb.Append("    {\"floor\":0,\"eventType\":\"B\"}\n");
            sb.Append("  ]}");

            string text = sb.ToString();
            ChartActionText.Layout layout;
            bool mixedOk = ChartActionText.TryLocate(text, out layout);
            Program.Check(mixedOk, "混用换行能定位");

            string rebuilt = ChartActionText.ApplyPermutation(text, layout, new[] { 1, 0 });
            // 第 0 位现在是 B，后面要跟原来「第 0 位」的分隔符 —— 也就是 CRLF
            Program.Check(rebuilt.Contains("\"eventType\":\"B\"},\r\n    {\"floor\":0,\"eventType\":\"A\"}\n"),
                "换行符留在原位（不跟事件跑）");
            Program.CheckEqual(text.Length, rebuilt.Length, "混用换行下长度也不变");
        }

        private static void TestBomPreserved()
        {
            string text = Sample();
            ChartActionText.Layout layout;
            ChartActionText.TryLocate(text, out layout);
            string rebuilt = ChartActionText.ApplyPermutation(text, layout, new[] { 3, 2, 1, 0 });
            Program.CheckEqual(0xFEFF, (int)rebuilt[0], "BOM 还在首位");
        }

        /// <summary>一条 event 跨多行 —— 必须拒绝，绝不能猜着搬。</summary>
        private static void TestRejectsMultiLineEvent()
        {
            var sb = new StringBuilder();
            sb.Append("{\"actions\": [\n");
            sb.Append("    {\"floor\":0,\n");        // 这一条跨了行
            sb.Append("     \"eventType\":\"A\"},\n");
            sb.Append("    {\"floor\":0,\"eventType\":\"B\"}\n");
            sb.Append("  ]}");

            ChartActionText.Layout layout;
            Program.Check(!ChartActionText.TryLocate(sb.ToString(), out layout),
                "一条 event 跨多行时拒绝（返回 false）");
        }

        private static void TestRejectsWhenNoActions()
        {
            ChartActionText.Layout layout;
            Program.Check(!ChartActionText.TryLocate("{\"decorations\":[]}", out layout),
                "没有 actions 时返回 false");
            Program.Check(!ChartActionText.TryLocate("", out layout), "空文本返回 false");
            Program.Check(!ChartActionText.TryLocate(null, out layout), "null 返回 false");
        }

        private static void TestEmptyActionsArray()
        {
            string text = "{\"actions\": [\n  ],\n\"x\":1}";
            ChartActionText.Layout layout;
            bool emptyOk = ChartActionText.TryLocate(text, out layout);
            Program.Check(emptyOk, "空数组能定位");
            Program.CheckEqual(0, layout.Count, "空数组 0 条事件");
            Program.Check(ChartActionText.ApplyPermutation(text, layout, new int[0]) == text,
                "空数组恒等输出逐字节相同");
        }

        /// <summary>字符串里的方括号不能把数组结束位置算错。</summary>
        private static void TestNestedBracketsInStrings()
        {
            var sb = new StringBuilder();
            sb.Append("{\"actions\": [\n");
            sb.Append("    {\"floor\":0,\"eventType\":\"SetText\",\"text\":\"a[b]c\"}\n");
            sb.Append("  ],\"after\":\"[x]\"}");

            ChartActionText.Layout layout;
            bool bracketsOk = ChartActionText.TryLocate(sb.ToString(), out layout);
            Program.Check(bracketsOk, "字符串里的方括号不影响数组边界");
            Program.CheckEqual(1, layout.Count, "只算出 1 条事件");
        }
    }
}
