using System.Collections.Generic;
using ADOFAI;
using ADOFAIEditorStudio.Preview.Timeline;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview.Domains
{
    internal sealed class ScreenScrollPreviewDomain : IPreviewDomain
    {
        private sealed class ScreenScrollKeyframe : IPreviewTimedKeyframe
        {
            internal double StartTime;
            internal Vector2 Scroll;

            /// <summary>
            /// 进入这一段那一刻，画面上已经累计了多少偏移。
            ///
            /// 原版 `ScreenScroll.scrollOffset` 是**一直累加**的
            /// （`scrollOffset += scrollSpeed * Time.deltaTime`），不是每段
            /// 从零重算 —— 所以每条事件除了自己的速度，还得背着前面
            /// 攒下的量。见 <see cref="ScreenScrollTrack"/>。
            /// </summary>
            internal Vector2 StartOffset;

            /// <summary>这一段的速度是否为零（等于「停住」）。</summary>
            internal bool IsZero
            {
                get { return Scroll.x == 0f && Scroll.y == 0f; }
            }

            public double Start
            {
                get { return StartTime; }
            }
        }

        private readonly List<ScreenScrollKeyframe> keyframes = new List<ScreenScrollKeyframe>();
        private ScreenScroll component;

        public string Name
        {
            get { return "ScreenScroll"; }
        }

        public void Analyze(PreviewTimelineContext context)
        {
            keyframes.Clear();
            scrCamera camera = scrCamera.instance;
            component = camera == null ? null : camera.GetComponent<ScreenScroll>();
            IList<PreviewEventSnapshot> events = context.GetEvents(LevelEventType.ScreenScroll);
            for (int i = 0; i < events.Count; i++)
            {
                PreviewEventSnapshot levelEvent = events[i];
                // 原版 `ffxScreenScrollPlus.SetScreenScroll` 写的是
                //     new Vector2(scrollX, scrollY) * cond.song.pitch
                // 而 scrollX/Y 是事件里的 scroll 除以 100。漏掉 pitch
                // 那一乘，变速谱上的滚动速度整体偏慢。
                Vector2 scroll = context.GetValue(levelEvent, "scroll", Vector2.zero) / 100f;
                keyframes.Add(new ScreenScrollKeyframe
                {
                    StartTime = context.GetEventStartTime(levelEvent),
                    Scroll = scroll * SongPitch()
                });
            }

            PreviewStableSort.Sort(keyframes, (left, right) => left.Start.CompareTo(right.Start));

            // 每段的起始偏移：第一条是 0，之后的继承上一段跑过的量。
            // 零滚动的段作废累计（组件停用 → 再启用时 OnEnable 清空）。
            double[] starts = new double[keyframes.Count];
            float[] speedX = new float[keyframes.Count];
            float[] speedY = new float[keyframes.Count];
            for (int i = 0; i < keyframes.Count; i++)
            {
                starts[i] = keyframes[i].StartTime;
                speedX[i] = keyframes[i].Scroll.x;
                speedY[i] = keyframes[i].Scroll.y;
            }

            float[] startOffsetX, startOffsetY;
            ScreenScrollTrack.ComputeStartOffsets(starts, speedX, speedY,
                out startOffsetX, out startOffsetY);
            for (int i = 0; i < keyframes.Count; i++)
            {
                keyframes[i].StartOffset = new Vector2(startOffsetX[i], startOffsetY[i]);
            }

            if (component != null)
            {
                // 先把速度清零：`Analyze` 跑完到第一次 `Evaluate` 之间，
                // 组件自己的 `Update` 会按旧速度累加偏移（它是墙钟驱动的）。
                // 不归零的话，那段空隙里的偏移会和我们的计算叠加成两份。
                component.scrollSpeed = Vector2.zero;
                component.scrollOffset = Vector2.zero;
                component.enabled = true;
            }
            Main.Logger.Log("[StaticPreview/ScreenScroll] analyzed " + keyframes.Count
                + " events; component=" + (component != null) + ".");
        }

        /// <summary>
        /// 歌曲 pitch。取不到时用 1 —— 原版乘的就是这个值，
        /// 而 `song` 在极早期还没初始化。
        /// </summary>
        private static float SongPitch()
        {
            scrConductor conductor = scrConductor.instance;
            if (conductor == null || conductor.song == null)
            {
                return 1f;
            }
            float pitch = conductor.song.pitch;
            return pitch <= 0.001f ? 1f : pitch;
        }

        public void Evaluate(PreviewEvaluationFrame frame)
        {
            if (component == null)
            {
                return;
            }

            int index = PreviewKeyframeSearch.FindLastAtOrBefore(keyframes, frame.Time);
            if (index < 0)
            {
                // 第一条事件还没开始：组件没启用过，偏移是 0。
                component.scrollOffset = Vector2.zero;
                return;
            }

            ScreenScrollKeyframe current = keyframes[index];
            float x = ScreenScrollTrack.EvaluateOffset(
                current.StartOffset.x, current.Start, current.Scroll.x, current.Scroll.y, frame.Time);
            float y = ScreenScrollTrack.EvaluateOffset(
                current.StartOffset.y, current.Start, current.Scroll.y, current.Scroll.x, frame.Time);
            component.scrollOffset = new Vector2(x, y);
        }

        public void EndSession()
        {
            keyframes.Clear();
            component = null;
        }
    }
}
