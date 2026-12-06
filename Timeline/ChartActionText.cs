using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// `.adofai` 里 `actions` 数组的**文本层**搬行。
    ///
    /// ## 为什么只能搬行，不能 JSON 往返
    ///
    /// 项目硬约束：解析再序列化会改坏数字格式（`3.201651E-06`）、属性顺序和尾逗号。
    /// 所以这里**不解析 JSON** —— 只做三件事：
    ///
    /// 1. 用正则找出 `actions` 数组里每一条事件的**原始文本行**（不做任何改写）
    /// 2. 按 `TimelineActionOrder` 给的排列重排这些行
    /// 3. 原样拼回去 —— 包括缩进、空格、换行符、BOM
    ///
    /// 除被搬到别的行的那些事件外，**一个字节都不动**。
    ///
    /// ## 实测格式（`E:\谱子\Factory\Factory\level.adofai`）
    ///
    /// ```
    ///   "actions": [
    ///     {"floor":0,"eventType":"MoveCamera",...},
    ///     {"floor":0,"eventType":"RecolorTrack",...}
    ///   ],
    /// ```
    ///
    /// - 文件带 **BOM**，换行**混用**（数组内是 LF，数组外有多处 CRLF）
    /// - 每条 event 独占一行、四空格缩进，行尾逗号**除最后一条外**都有
    /// - 实测 2534 条事件，`floor` 严格非降（游戏存盘用 `OrderBy(floor)` 稳定排序）
    ///
    /// 因为每条 event 一定独占一行，搬行不会破坏 JSON 结构。若某天格式变成
    /// 一条 event 跨多行，`TryLocate` 的自检会拒绝动手（返回 false）。
    /// </summary>
    internal static class ChartActionText
    {
        /// <summary>
        /// `actions` 数组在原文里的位置与每条事件的行范围。
        /// </summary>
        internal sealed class Layout
        {
            /// <summary>`"actions"` 这个键在原文里的起始下标。</summary>
            internal int ArrayStart;

            /// <summary>数组 `]` 之后的下标（即数组结束位置，不含）。</summary>
            internal int ArrayEnd;

            /// <summary>数组开头到第一条事件之间的原文（含 `"actions": [` 与换行）。</summary>
            internal string Head;

            /// <summary>最后一条事件到数组结束之间的原文（含换行与 `]`）。</summary>
            internal string Tail;

            /// <summary>
            /// 每条事件的**完整原始行**，下标与 `actions` 数组下标一一对应。
            ///
            /// 元素**不含行尾换行符**；分隔符另存于 `Separators` —— 这样搬行时
            /// 换行符跟着「位置」走而不是跟着「事件」走，混用换行也不会被打乱。
            /// </summary>
            internal List<string> EventLines = new List<string>();

            /// <summary>
            /// 每条事件行**去掉逗号之后**的尾部空白（通常为空串）。
            ///
            /// 逗号本身不存 —— 它按「位置」重新加：除最后一条外都要有。
            /// 见 `ApplyPermutation` 里的说明。
            /// </summary>
            internal List<string> TrailingSpaces = new List<string>();

            /// <summary>
            /// 原文每个**位置**上后面有没有逗号。
            ///
            /// 逗号跟着位置走、不跟事件走 —— 见 `ApplyPermutation` 的说明。
            /// </summary>
            internal List<bool> PositionCommas = new List<bool>();

            /// <summary>
            /// 每两条事件之间、以及最后一条之后的换行符（原样，可能是 `\n` 或 `\r\n`）。
            ///
            /// 长度 = `EventLines.Count`（最后一项是数组 `]` 前面那个换行）。
            /// </summary>
            internal List<string> Separators = new List<string>();

            /// <summary>每条事件的 `floor`，与 `EventLines` 同下标。</summary>
            internal List<int> Floors = new List<int>();

            internal int Count { get { return EventLines.Count; } }
        }

        /// <summary>
        /// `    {"floor":123,` 这类行首 —— 四空格缩进 + `{` + `"floor":` 数字。
        ///
        /// 刻意收紧到「行首只有缩进和 `{`」，这样事件体里像
        /// `"position":[null,null]` 这种内容绝不会被误认成一条新事件。
        /// </summary>
        private static readonly Regex EventLinePattern = new Regex(
            @"^(?<indent>[ \t]*)\{\s*""floor""\s*:\s*(?<floor>-?\d+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex ActionsKeyPattern = new Regex(
            @"""actions""\s*:",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// 在原文里定位 `actions` 数组，并把每条事件拆成「原始行 + 换行符」。
        ///
        /// 返回 false 表示**这份文本不符合可搬行的格式** —— 调用方必须放弃写回，
        /// 绝不能退化成 JSON 往返。被拒绝的情形：
        ///
        /// - 找不到 `actions` 或它的 `[`
        /// - 数组里有非空白字符却不构成一整行（说明格式变了，比如一条 event 跨多行）
        /// - 某行解析不出 `floor`
        /// </summary>
        internal static bool TryLocate(string text, out Layout layout)
        {
            layout = null;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            Match keyMatch = ActionsKeyPattern.Match(text);
            if (!keyMatch.Success)
            {
                return false;
            }

            int bracketStart = text.IndexOf('[', keyMatch.Index + keyMatch.Length);
            if (bracketStart < 0)
            {
                return false;
            }

            // 数组结束位置：从这里开始数括号深度，字符串里的括号要跳过。
            int arrayEnd = FindArrayEnd(text, bracketStart);
            if (arrayEnd < 0)
            {
                return false;
            }

            var result = new Layout
            {
                ArrayStart = keyMatch.Index,
                ArrayEnd = arrayEnd + 1,
            };

            // 数组内部：`[` 之后到 `]` 之前。
            int bodyStart = bracketStart + 1;
            string body = text.Substring(bodyStart, arrayEnd - bodyStart);

            // 逐行拆，保留每行的换行符。
            int cursor = 0;
            bool seenFirstEvent = false;
            StringBuilder headBuilder = new StringBuilder();
            StringBuilder tailBuilder = new StringBuilder();

            while (cursor < body.Length)
            {
                int lineEnd = body.IndexOf('\n', cursor);
                string rawLine;
                string separator;
                if (lineEnd < 0)
                {
                    rawLine = body.Substring(cursor);
                    separator = "";
                    cursor = body.Length;
                }
                else
                {
                    // 把 `\r\n` 也当作行的一部分剥掉，换行符单独存。
                    int contentEnd = lineEnd;
                    if (contentEnd > cursor && body[contentEnd - 1] == '\r')
                    {
                        contentEnd--;
                    }
                    rawLine = body.Substring(cursor, contentEnd - cursor);
                    separator = body.Substring(contentEnd, lineEnd + 1 - contentEnd);
                    cursor = lineEnd + 1;
                }

                Match eventMatch = EventLinePattern.Match(rawLine);
                if (eventMatch.Success)
                {
                    if (!seenFirstEvent)
                    {
                        seenFirstEvent = true;
                    }
                    // **行尾逗号要剥掉、按位置重新加。**
                    //
                    // 原文里除最后一条外都有逗号。搬行时如果逗号跟着事件走，
                    // 最后一条被搬到前面就少了逗号、第一条被搬到最后就多了个
                    // 尾逗号 —— 两种都是坏 JSON。逗号属于「位置」不属于「事件」。
                    int trimmedEnd = rawLine.Length;
                    while (trimmedEnd > 0 && char.IsWhiteSpace(rawLine[trimmedEnd - 1]))
                    {
                        trimmedEnd--;
                    }
                    string trailingSpace = rawLine.Substring(trimmedEnd);
                    bool hadComma = trimmedEnd > 0 && rawLine[trimmedEnd - 1] == ',';
                    if (hadComma)
                    {
                        trimmedEnd--;
                    }
                    result.EventLines.Add(rawLine.Substring(0, trimmedEnd));
                    result.TrailingSpaces.Add(trailingSpace);
                    result.PositionCommas.Add(hadComma);
                    result.Separators.Add(separator);
                    result.Floors.Add(int.Parse(eventMatch.Groups["floor"].Value,
                        System.Globalization.CultureInfo.InvariantCulture));
                    continue;
                }

                bool isBlank = rawLine.Trim().Length == 0;
                // 第一条事件之前的东西属于 head（`[` 后那个换行）；最后一条之后的属于 tail。
                if (!seenFirstEvent)
                {
                    headBuilder.Append(rawLine);
                    headBuilder.Append(separator);
                }
                else if (isBlank)
                {
                    // 事件之间的空行：并进上一个分隔符，保持原样。
                    int lastIndex = result.Separators.Count - 1;
                    result.Separators[lastIndex] = result.Separators[lastIndex]
                        + rawLine + separator;
                }
                else
                {
                    // 数组里出现了「不是整条事件」的实质内容 —— 格式不符合假设，拒绝。
                    return false;
                }
            }

            // 最后一条事件之后的换行 / 空白已并进 Separators 的最后一项，但
            // 数组 `]` 前面那段的原文还得原样留住。这里把它归到 tail 的开头。
            if (result.EventLines.Count == 0)
            {
                // 空数组：head 就是全部内容。
                result.Head = headBuilder.ToString();
                result.Tail = "";
                layout = result;
                return true;
            }

            result.Head = headBuilder.ToString();

            // Separators[last] 是最后一条事件之后的换行 —— 它属于 tail 的起始。
            result.Tail = result.Separators[result.Separators.Count - 1];
            result.Separators[result.Separators.Count - 1] = "";
            // 其余分隔符对应「第 i 条事件之后、第 i+1 条之前」。
            // 为了让 Count 对齐，末尾补一个空串给最后一条用（它后面直接接 tail）。
            result.Separators.Add("");

            layout = result;
            return true;
        }

        /// <summary>
        /// 从 `[` 开始找配对的 `]`，跳过字符串字面量里的括号。
        /// 返回 `]` 的下标，找不到返回 -1。
        /// </summary>
        private static int FindArrayEnd(string text, int bracketStart)
        {
            int depth = 0;
            bool inString = false;
            bool escaped = false;
            for (int i = bracketStart; i < text.Length; i++)
            {
                char c = text[i];
                if (escaped)
                {
                    escaped = false;
                    continue;
                }
                if (inString && c == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = !inString;
                    continue;
                }
                if (inString)
                {
                    continue;
                }
                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        /// <summary>
        /// 按排列重排事件行，拼回整份文本。
        ///
        /// `perm[i]` = 重排后第 `i` 位放原来的第几号（见
        /// `TimelineActionOrder.ComputePermutation`）。
        ///
        /// **换行符按位置保留**：第 `i` 个 Separators 跟着第 `i` 个位置走，
        /// 不跟事件走 —— 否则原文件里混用的 CRLF/LF 会跟着事件乱跑，
        /// diff 里会出现一堆「内容没变但换行变了」的噪声。
        /// </summary>
        internal static string ApplyPermutation(string text, Layout layout, int[] perm)
        {
            if (layout == null || layout.EventLines.Count == 0)
            {
                return text;
            }
            if (perm == null || perm.Length != layout.EventLines.Count)
            {
                return text;
            }

            // 数组 `[` 的下标 —— `ArrayStart` 指向的是 `"actions"` 这个键。
            int bracketStart = text.IndexOf('[', layout.ArrayStart);
            if (bracketStart < 0)
            {
                return text;
            }

            // 三明治：`"actions": [` 之前 + 重建后的数组 + `]` 之后。
            // 前缀带上 `[` 本身，后缀从 `ArrayEnd`（`]` 之后一位）开始。
            var rebuilt = new StringBuilder();
            rebuilt.Append(text, 0, bracketStart + 1);
            rebuilt.Append(layout.Head);
            for (int i = 0; i < perm.Length; i++)
            {
                rebuilt.Append(layout.EventLines[perm[i]]);
                rebuilt.Append(layout.TrailingSpaces[i]);
                // 逗号属于「位置」不属于「事件」：第 i 位的逗号状态照抄原文第 i 位。
                // 正常目录里最后一位没有逗号、其余都有；万一原文宽容地给了尾逗号，
                // 这里也原样保留，不做 "纠正"。
                if (layout.PositionCommas[i])
                {
                    rebuilt.Append(',');
                }
                rebuilt.Append(layout.Separators[i]);
            }
            rebuilt.Append(layout.Tail);
            rebuilt.Append(']');
            rebuilt.Append(text, layout.ArrayEnd, text.Length - layout.ArrayEnd);
            return rebuilt.ToString();
        }
    }
}
