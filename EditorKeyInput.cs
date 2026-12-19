using System.Collections.Generic;
using UnityEngine;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 键盘快照的**唯一采集点**，以及「这一帧已经判定过什么」的缓存。
    ///
    /// ## 为什么采集要点单点
    ///
    /// 判定本身是纯函数（<see cref="TimelineKeyBinding.Resolve"/>），但判定
    /// 依赖几个会**在同一帧里变化**的状态：铅笔模式开着没有、选中模块没有。
    /// 时间轴的 <c>Update</c> 一旦因为 Esc 退出了铅笔模式，之后再采一次快照
    /// 就采到"铅笔没开"，于是 <c>PencilCancel</c> 凭空消失 —— 播放桥那边
    /// 看不到任何动作，就把 Esc 放行给原生，原生弹出文件面板。
    ///
    /// 所以规则是：**一帧只判定一次**。先跑的那个人判定并缓存，后跑的复用。
    /// 顺序因此不再影响结果：<c>scnEditor.Update</c> 的 Prefix 和
    /// <c>EditorTimelineView.Update</c> 谁先谁后都行。
    ///
    /// ## 为什么执行不在这里
    ///
    /// 清单里混着两边的活。执行端各认各的，见
    /// <see cref="TimelineKeyBinding.OwnedByTimeline"/>。这个类只管"按了什么"。
    /// </summary>
    internal static class EditorKeyInput
    {
        /// <summary>本帧的判定结果。**别在别处清它** —— 后跑的那方还要读。</summary>
        private static readonly List<TimelineKeyAction> frameActions =
            new List<TimelineKeyAction>();

        /// <summary>上面那份清单是哪一帧判出来的（<c>-1</c> = 还没有）。</summary>
        private static int frameActionsStamp = -1;

        /// <summary>
        /// 采集这一帧的键盘快照。
        ///
        /// <paramref name="timeline"/> 可以为空（工作台刚建、时间轴还没就绪），
        /// 那时铅笔与模块两条都按 false 算。
        /// </summary>
        internal static TimelineKeySnapshot Capture(EditorTimelineView timeline)
        {
            TimelineKeySnapshot keys = new TimelineKeySnapshot();

            keys.Control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            keys.Alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            keys.Shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            keys.Space = Input.GetKeyDown(KeyCode.Space);
            keys.Z = Input.GetKeyDown(KeyCode.Z);
            keys.Y = Input.GetKeyDown(KeyCode.Y);
            keys.C = Input.GetKeyDown(KeyCode.C);
            keys.X = Input.GetKeyDown(KeyCode.X);
            keys.V = Input.GetKeyDown(KeyCode.V);
            keys.S = Input.GetKeyDown(KeyCode.S);
            keys.J = Input.GetKeyDown(KeyCode.J);
            keys.K = Input.GetKeyDown(KeyCode.K);
            keys.L = Input.GetKeyDown(KeyCode.L);
            keys.Delete = Input.GetKeyDown(KeyCode.Delete);
            keys.Backspace = Input.GetKeyDown(KeyCode.Backspace);
            keys.Escape = Input.GetKeyDown(KeyCode.Escape);
            keys.Return = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
            keys.Plus = Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus);
            keys.Minus = Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus);
            keys.Zero = Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.Keypad0);
            keys.LeftArrow = Input.GetKeyDown(KeyCode.LeftArrow);
            keys.RightArrow = Input.GetKeyDown(KeyCode.RightArrow);
            keys.UpArrow = Input.GetKeyDown(KeyCode.UpArrow);
            keys.DownArrow = Input.GetKeyDown(KeyCode.DownArrow);
            keys.End = Input.GetKeyDown(KeyCode.End);

            keys.PencilActive = timeline != null && timeline.IsPencilModeActive;
            keys.ModuleSelected = timeline != null && timeline.HasSelectedModule;

            EditorStudioOverlay overlay = Main.Overlay;
            // **焦点要先问。** 判据集中在 EditorStudioOverlay.IsTextInputFocused
            // 一处（uGUI 的 TMP_InputField + UI Toolkit 的 FocusController）。
            keys.TextInputFocused = overlay != null && overlay.IsTextInputFocused();
            keys.PointerInsideTimeline = overlay != null
                && overlay.IsPointerInsideTimeline(Input.mousePosition);

            return keys;
        }

        /// <summary>
        /// 时间轴这一帧该做什么。判定一次、缓存，供播放桥复用。
        ///
        /// 返回的清单**只读**：执行端照单做，不要往里加或删。
        /// </summary>
        internal static List<TimelineKeyAction> ResolveForFrame(EditorTimelineView timeline)
        {
            TimelineKeyBinding.Resolve(Capture(timeline), frameActions);
            frameActionsStamp = Time.frameCount;
            return frameActions;
        }

        /// <summary>
        /// 播放桥要问的清单。本帧已经判过就复用，否则自己判一次
        /// （那说明时间轴这一帧还没跑）。
        /// </summary>
        internal static List<TimelineKeyAction> PeekForFrame(EditorTimelineView timeline)
        {
            if (frameActionsStamp == Time.frameCount)
            {
                return frameActions;
            }
            return ResolveForFrame(timeline);
        }
    }
}
