using System;
using System.Collections.Generic;
using System.Text;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// 把「现在在做什么」压成一段 AI 看得懂的文字。
    ///
    /// **绝不喂整张谱。** 实测一张 4252 事件的谱面 JSON 约 664 KB
    /// ≈ 17 万 token —— 直接送进去必然爆上下文，而且大部分事件对
    /// 「我正在改这一条」这个问题毫无帮助。
    ///
    /// 所以只给三类信息：
    ///   1. **摘要**：多少格、多少事件、按类型聚合的数量、BPM / 采样率这些外生量
    ///   2. **选中项**：当前选中的那一两条事件的**全量参数**（这才是问题的主体）
    ///   3. **附近**：播放头前后几秒的事件名（只给名字和类型，不给参数）
    ///
    /// 用户如果真要看全谱，以后做 skill 让 AI 自己申请 —— 那时由调用方
    /// 按它的请求再拼一段，而不是每轮都无脑全送。
    /// </summary>
    internal static class AiContext
    {
        /// <summary>附近事件的时间窗（秒）。前后各这么多。</summary>
        private const float NearbySeconds = 3f;
        /// <summary>附近事件最多列多少条 —— 高速段落里 3 秒能有上百个。</summary>
        private const int NearbyLimit = 40;

        /// <summary>
        /// 拼一段谱面摘要。拿不到编辑器就返回说明「没打开谱面」，
        /// 这样 AI 不会对着空白瞎编。
        /// </summary>
        internal static string BuildSummary(EditorStudioOverlay overlay)
        {
            StringBuilder builder = new StringBuilder();

            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                builder.Append("【谱面】编辑器未就绪（还没打开任何谱面）");
                return builder.ToString();
            }

            ADOFAI.LevelData data = editor.levelData;
            if (data == null)
            {
                builder.Append("【谱面】没有加载的谱面数据");
                return builder.ToString();
            }

            float bpm = 0f;
            try
            {
                bpm = data.bpm;
            }
            catch (Exception)
            {
                // bpm 读不到就当 0，不因为一条可选信息把整段摘要废掉。
            }

            int floorCount = editor.floors == null ? 0 : editor.floors.Count;
            int eventCount = data.levelEvents == null ? 0 : data.levelEvents.Count;
            int decorationCount = data.decorations == null ? 0 : data.decorations.Count;

            builder.AppendLine("【谱面摘要】");
            builder.AppendLine("- BPM: " + bpm.ToString("0.##"));
            builder.AppendLine("- 格数: " + floorCount);
            builder.AppendLine("- 事件数: " + eventCount);
            builder.AppendLine("- 装饰物数: " + decorationCount);

            AppendEventTypeBreakdown(builder, data);
            AppendNearbyEvents(builder, editor, data);

            return builder.ToString();
        }

        /// <summary>
        /// 按事件类型聚合成「类型 × 数量」，不逐条列。
        /// 一段谱里几十种类型、每种只出现一两次的情况很少见，聚合后信息量
        /// 比逐条列高得多，而体积小两个数量级。
        /// </summary>
        private static void AppendEventTypeBreakdown(StringBuilder builder, ADOFAI.LevelData data)
        {
            if (data.levelEvents == null || data.levelEvents.Count == 0)
            {
                return;
            }

            Dictionary<string, int> counts = new Dictionary<string, int>();
            for (int i = 0; i < data.levelEvents.Count; i++)
            {
                ADOFAI.LevelEvent item = data.levelEvents[i];
                if (item == null)
                {
                    continue;
                }
                string key = item.eventType.ToString();
                int value;
                counts.TryGetValue(key, out value);
                counts[key] = value + 1;
            }

            // 数量多的排前面 —— 决定「这段谱是什么风格」的就是那些高频类型。
            List<KeyValuePair<string, int>> ordered =
                new List<KeyValuePair<string, int>>(counts);
            ordered.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b)
            {
                return b.Value.CompareTo(a.Value);
            });

            builder.Append("【事件类型分布】");
            int shown = 0;
            for (int i = 0; i < ordered.Count && shown < 24; i++)
            {
                if (i > 0)
                {
                    builder.Append("、");
                }
                builder.Append(ordered[i].Key).Append("×").Append(ordered[i].Value);
                shown++;
            }
            if (ordered.Count > shown)
            {
                builder.Append("（另有 ").Append(ordered.Count - shown).Append(" 种）");
            }
            builder.AppendLine();
        }

        /// <summary>
        /// 播放头附近的事件名。**只给类型和时间，不给参数** ——
        /// 参数留给「选中项」那一段，那里才是必须精确的地方。
        /// </summary>
        private static void AppendNearbyEvents(StringBuilder builder,
            scnEditor editor, ADOFAI.LevelData data)
        {
            // 播放时间走现有那个快照入口 —— `EditorPlaybackBridge` 是静态类，
            // 没有实例可拿（第一版写成 Instance 直接编译不过）。
            EditorPlaybackSnapshot snapshot = EditorPlaybackBridge.ReadSnapshot();
            if (!snapshot.Available)
            {
                return;
            }
            float now = snapshot.CurrentTime;
            if (now < 0f)
            {
                return;
            }

            List<string> lines = new List<string>();
            for (int i = 0; i < data.levelEvents.Count && lines.Count < NearbyLimit; i++)
            {
                ADOFAI.LevelEvent item = data.levelEvents[i];
                if (item == null || item.floor < 0)
                {
                    continue;
                }
                float at = FloorStartTime(item.floor);
                if (at < 0f)
                {
                    continue;
                }
                if (at < now - NearbySeconds || at > now + NearbySeconds)
                {
                    continue;
                }
                lines.Add("  - " + at.ToString("0.00") + "s  "
                    + item.eventType + "（格 " + item.floor + "）");
            }

            if (lines.Count == 0)
            {
                return;
            }
            builder.AppendLine("【播放头前后 " + NearbySeconds.ToString("0") + " 秒内的事件】");
            for (int i = 0; i < lines.Count; i++)
            {
                builder.AppendLine(lines[i]);
            }
            if (lines.Count >= NearbyLimit)
            {
                builder.AppendLine("（已达上限 " + NearbyLimit + " 条，附近还有更多）");
            }
        }

        /// <summary>
        /// 某一格的开始时间（秒）。读不到返回 -1。
        ///
        /// 不走 `editor.floors[i]` 那套位置索引 —— 事件上的 `floor` 是格号，
        /// 两者在变速 / 假格谱里不一定一一对应。这里用原生 floor 列表按
        /// 序号找，找不到就当没有。
        /// </summary>
        private static float FloorStartTime(int floorIndex)
        {
            try
            {
                scnEditor editor = scnEditor.instance;
                if (editor == null || editor.floors == null)
                {
                    return -1f;
                }
                if (floorIndex < 0 || floorIndex >= editor.floors.Count)
                {
                    return -1f;
                }
                scrFloor floor = editor.floors[floorIndex];
                return floor == null ? -1f : (float)floor.entryTime;
            }
            catch (Exception)
            {
                return -1f;
            }
        }

        /// <summary>
        /// 当前选中事件的**全量参数**。这是 AI 最需要的那一段 ——
        /// 问「这条为什么不对」时，参数是全部依据。
        /// </summary>
        internal static string BuildSelection(EditorPropertyPanel panel)
        {
            if (panel == null)
            {
                return null;
            }

            StringBuilder builder = new StringBuilder();
            ADOFAI.LevelEvent target = panel.PrimaryEvent;
            if (target == null)
            {
                return null;
            }

            builder.AppendLine("【当前选中事件】");
            builder.AppendLine("- 类型: " + target.eventType);
            builder.AppendLine("- 格号: " + target.floor);
            if (target.floor >= 0)
            {
                float at = FloorStartTime(target.floor);
                if (at >= 0f)
                {
                    builder.AppendLine("- 时间: " + at.ToString("0.00") + "s");
                }
            }
            if (!target.active)
            {
                builder.AppendLine("- **已禁用**");
            }
            if (!target.visible)
            {
                builder.AppendLine("- **已隐藏**");
            }
            if (target.locked)
            {
                builder.AppendLine("- **已锁定**");
            }

            Dictionary<string, object> data = target.GetData();
            if (data != null && data.Count > 0)
            {
                builder.AppendLine("- 参数:");
                foreach (KeyValuePair<string, object> pair in data)
                {
                    object value = pair.Value;
                    string text = value == null ? "null" : value.ToString();
                    if (text != null && text.Length > 120)
                    {
                        text = text.Substring(0, 120) + "…";
                    }
                    builder.Append("    · ").Append(pair.Key).Append(" = ").AppendLine(text);
                }
            }

            return builder.ToString();
        }
    }
}
