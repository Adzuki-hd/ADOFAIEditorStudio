using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio.Preview.Timeline
{
    /// <summary>
    /// `SetText` 事件的求值：**「当前这一刻，哪些文字装饰物该显示什么字」**。
    ///
    /// ## 原版语义
    ///
    /// `ffxSetTextPlus.StartEffect`（`Assembly-CSharp.decompiled.cs:72824`）只做一件事：
    /// 对 `targetTags` 里每个 tag 命中的 `scrTextDecoration` 调 `SetText(targetString)`。
    /// 它**没有 duration** —— 是一次性的状态切换，不是补间。
    ///
    /// 所以给定 `t`，结果是「`t` 之前最后一条命中某 tag 的事件写下的字符串」。
    /// `t` 之前一条都没命中过 → 该 tag 保持装饰物创建时 `AddText` 的原始文字。
    ///
    /// ## 为什么单独一个类
    ///
    /// 它不依赖 Unity、不依赖 `scrTextDecoration`，能脱离游戏跑单元测试。
    /// 域那边只负责把结果写进组件。
    /// </summary>
    internal sealed class SetTextTrack
    {
        private sealed class Entry
        {
            internal double Start;
            internal string[] Tags;
            internal string Text;
        }

        private readonly List<Entry> entries = new List<Entry>();

        /// <summary>事件数量。诊断用。</summary>
        internal int Count
        {
            get { return entries.Count; }
        }

        /// <summary>加入一条 `SetText` 事件。加完要调一次 <see cref="Sort"/>。</summary>
        internal void Add(double start, string tagField, string text)
        {
            // 原生 `Decode`：tag 按空格切，**切不出东西就用 "NO TAG"**
            // （`Array.Length == 0` 那条分支，:72849）。
            // 这和 MoveDecorations 那套「空 tag 等于无标签装饰物」是同一条约定。
            string[] tags = string.IsNullOrEmpty(tagField)
                ? new[] { "NO TAG" }
                : tagField.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tags.Length == 0)
            {
                tags = new[] { "NO TAG" };
            }

            entries.Add(new Entry
            {
                Start = start,
                Tags = tags,
                Text = text ?? string.Empty
            });
        }

        /// <summary>按起始时间稳定排序（同一时刻后加的那条赢）。</summary>
        internal void Sort()
        {
            // 手写插入排序：事件数量是个位到几十的量级，
            // List.Sort 不保证稳定，而稳定是「同格多事件按书写顺序生效」的前提。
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
        /// `tag` 命中的文字在 `t` 时刻应该是什么。
        ///
        /// 返回 false = `t` 之前没有任何事件命中这个 tag，调用方保持装饰物原样
        /// （即 `AddText` 写的初始文字）。
        /// </summary>
        internal bool TryGetTextAt(string tag, double t, out string text)
        {
            text = null;
            string wanted = string.IsNullOrEmpty(tag) ? "NO TAG" : tag.Trim();

            // 从后往前找第一条「起始 <= t 且命中 tag」的。
            // 倒序是对的：我们要的是**最后**一条，而条目本身已按时间升序。
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                Entry entry = entries[i];
                if (entry.Start > t)
                {
                    continue;
                }

                for (int k = 0; k < entry.Tags.Length; k++)
                {
                    if (string.Equals(entry.Tags[k], wanted, StringComparison.Ordinal))
                    {
                        text = entry.Text;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>清空。`Analyze` 开头和 `EndSession` 都调。</summary>
        internal void Clear()
        {
            entries.Clear();
        }
    }
}
