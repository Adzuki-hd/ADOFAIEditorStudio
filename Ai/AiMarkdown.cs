using System;
using System.Text;
using System.Text.RegularExpressions;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// Markdown → UITK 富文本。**只做 Label 真能渲染的那几样。**
    ///
    /// 事实前提（反编译确认过）：
    ///   · `TextElement.enableRichText` 默认 **true**，所以 `<b>` `<i>` `<color>` `<size>` 能生效
    ///   · 但**一个 Label 只能有一种字体、一种行高、一种背景** ——
    ///     代码块、表格、缩进层级在 UILabel 里做不到，只能降级成纯文本
    ///
    /// 所以这里的策略是：**能保真的就保真，不能的降级但不丢内容**。
    /// </summary>
    internal static class AiMarkdown
    {
        /// <summary>行内代码 / 强调色。和正文区分开，但不用高饱和。</summary>
        private const string CodeColor = "#8FB8D8";
        /// <summary>标题色。比正文亮一档。</summary>
        private const string HeadingColor = "#F3F3F4";

        /// <summary>
        /// 把一段 Markdown 转成 UITK 富文本。
        ///
        /// **流式期间每帧都会调一次**，所以每个正则都是预编译的。
        /// </summary>
        internal static string ToRichText(string markdown)
        {
            if (string.IsNullOrEmpty(markdown))
            {
                return string.Empty;
            }

            // **先转义，再插标签。** 反过来的话我们自己插的 <b> 也会被转义掉。
            string text = EscapeUnsafe(markdown.Replace("\r\n", "\n").Replace('\r', '\n'));

            // ── 1) 代码围栏 ──
            // Label 做不了背景块，所以把三引号去掉、内容原样保留，
            // 前面加一行标记让人认得出这是代码。
            text = FenceRegex.Replace(text, delegate (Match match)
            {
                // **组 2 才是正文** —— 组 1 是语言标识（```json 里的 json）。
                string body = match.Groups[2].Value;
                return "─── 代码 ───\n" + body.Trim('\n') + "\n──────────";
            });

            // ── 2) 标题 ──
            // `## 标题` → 粗体 + 亮色，井号去掉（Label 不支持不同字号混排，
            // 所以靠字重和颜色区分层级）。
            text = HeadingRegex.Replace(text, delegate (Match match)
            {
                // **组 2 才是标题文字** —— 组 1 是井号本身。
                string title = match.Groups[2].Value.Trim();
                return "<b><color=" + HeadingColor + ">" + title + "</color></b>";
            });

            // ── 3) 列表 ──
            // `- ` / `* ` / `1. ` → 一个圆点或保留序号。缩进换成两个空格。
            text = ListRegex.Replace(text, delegate (Match match)
            {
                string indent = match.Groups[1].Value;
                string marker = match.Groups[2].Value;
                string body = match.Groups[3].Value;
                string bullet = marker.EndsWith(".") ? marker + " " : "· ";
                return indent.Replace("\t", "  ") + bullet + body;
            });

            // ── 4) 引用 ──
            text = QuoteRegex.Replace(text, delegate (Match match)
            {
                return "<color=#A5A49B>" + match.Groups[1].Value + "</color>";
            });

            // ── 5) 行内代码 ──
            // **必须排在粗体/斜体之前** —— 代码里的 `*` 不该被当成斜体。
            text = InlineCodeRegex.Replace(text, delegate (Match match)
            {
                string code = match.Groups[1].Value;
                return "<color=" + CodeColor + ">" + code + "</color>";
            });

            // ── 6) 粗体、斜体 ──
            text = BoldRegex.Replace(text, "<b>$1</b>");
            text = ItalicRegex.Replace(text, "<i>$1</i>");

            // ── 7) 分隔线 ──
            text = RuleRegex.Replace(text, "──────────────");

            // ── 8) 链接 ──
            // 点不了，只保留文字、把地址放在括号里。
            text = LinkRegex.Replace(text, delegate (Match match)
            {
                string label = match.Groups[1].Value;
                string url = match.Groups[2].Value;
                return label + "（" + url + "）";
            });

            // ── 9) 表格 ──
            // **Label 排不了表格**，横线行去掉，竖线换成全角分隔。
            text = TableSeparatorRegex.Replace(text, string.Empty);
            text = TableRowRegex.Replace(text, delegate (Match match)
            {
                string row = match.Value.Trim();
                row = row.TrimStart('|').TrimEnd('|');
                return row.Replace("|", " │ ");
            });

            return text;
        }

        // ── 预编译：流式期间每帧都会调，不能每次重新构造 ──

        /// <summary>
        /// ```lang ... ``` 围栏。**非贪婪 + 匹配结尾**，
        /// 否则两个代码块会被并成一段。
        /// </summary>
        private static readonly Regex FenceRegex = new Regex(
            "```([a-zA-Z0-9_-]*)\\n(.+?)```",
            RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>`# 标题` 到 `######`，行首。</summary>
        private static readonly Regex HeadingRegex = new Regex(
            "^[ \\t]*(#{1,6})[ \\t]+(.+?)[ \\t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>`- ` / `* ` / `+ ` / `1. ` 列表项。</summary>
        private static readonly Regex ListRegex = new Regex(
            "^([ \\t]*)([-*+]|\\d+\\.)[ \\t]+(.+)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>"> 引用"。</summary>
        private static readonly Regex QuoteRegex = new Regex(
            "^[ \\t]*>[ \\t]*(.+)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>`code` 行内代码。</summary>
        private static readonly Regex InlineCodeRegex = new Regex(
            "`([^`\\n]+)`",
            RegexOptions.Compiled);

        /// <summary>`**粗体**`。</summary>
        private static readonly Regex BoldRegex = new Regex(
            "\\*\\*([^\\*\\n]+)\\*\\*",
            RegexOptions.Compiled);

        /// <summary>`*斜体*`（单星，且不误吃粗体的第二颗）。</summary>
        private static readonly Regex ItalicRegex = new Regex(
            "\\*([^\\*\\n]+)\\*",
            RegexOptions.Compiled);

        /// <summary>`---` / `***` / `___` 分隔线。</summary>
        private static readonly Regex RuleRegex = new Regex(
            "^[ \\t]*[-*_]{3,}[ \\t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>`[文字](地址)`。</summary>
        private static readonly Regex LinkRegex = new Regex(
            "\\[([^\\]]+)\\]\\(([^\\)]+)\\)",
            RegexOptions.Compiled);

        /// <summary>表格的分隔行：`| --- | --- |`。</summary>
        private static readonly Regex TableSeparatorRegex = new Regex(
            "^[ \\t]*\\|?[ \\t]*:?-{3,}:?[ \\t]*(\\|[ \\t]*:?-{3,}:?[ \\t]*)+\\)?[ \\t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>表格的普通行。</summary>
        private static readonly Regex TableRowRegex = new Regex(
            "^[ \\t]*\\|[^\\n]*\\|[ \\t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>
        /// 转义富文本里的特殊字符。**ToRichText 的第一步就是它** ——
        /// 先转义原文，之后插进去的标签才是真的标签。
        ///
        /// `<` 和 `&` 在 TextCore 里是标签起点 —— AI 输出的内容里
        /// 万一带了 `<` 又没配对，整段后面的文字都不渲染。
        /// </summary>
        internal static string EscapeUnsafe(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }
            return text.Replace("&", "&amp;").Replace("<", "&lt;");
        }
    }
}
