using System.Collections.Generic;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 时间轴与工作台能用到的**全部**键盘动作。
    ///
    /// 一个动作只属于一个执行者（见 <see cref="TimelineKeyBinding.OwnedByTimeline"/>），
    /// 这样"同一个键被两处各做一遍"在结构上就不可能发生。
    /// </summary>
    internal enum TimelineKeyAction
    {
        // ---- 铅笔（绘制多边形模块）：只归时间轴 ----
        /// <summary>Esc：整次绘制作废并退出铅笔模式。</summary>
        PencilCancel,
        /// <summary>回车：闭合多边形（至少三个点）。</summary>
        PencilCommit,
        /// <summary>退格：撤掉最后一个点。</summary>
        PencilUndoPoint,

        // ---- 编辑：只归时间轴 ----
        /// <summary>选中模块时按 Delete / 退格：只去掉分组，里面的块留着并保持选中。</summary>
        DeleteModule,
        /// <summary>Ctrl+Alt+S：只写 <c>.aesprj</c>（谱面不存）。</summary>
        SaveLayoutOnly,

        // ---- 视图：只归时间轴 ----
        RowHeightUp,
        RowHeightDown,
        ZoomReset,
        ZoomIn,
        ZoomOut,
        MoveSelectionLeft,
        MoveSelectionRight,
        MoveSelectionUp,
        MoveSelectionDown,
        ReturnToOrigin,

        // ---- 其余：只归播放桥 ----
        ToggleFixedLayout,
        ToggleLocateOnClick,
        LocateToPlayhead,
        SaveProject,
        ClearSelection,
        CopySelection,
        CutSelection,
        PasteSelection,
        DeleteSelection,
        TogglePlayback,
        Undo,
        Redo,
    }

    /// <summary>
    /// 一帧的键盘快照。**纯数据、不依赖 Unity** —— 判定才能被单测钉住。
    ///
    /// 采集在 <c>EditorKeyInput.Capture</c>（那一层才读 <c>Input</c>），
    /// 判定在 <see cref="TimelineKeyBinding.Resolve"/>。
    /// </summary>
    internal struct TimelineKeySnapshot
    {
        // ---- 修饰键（按住，不是按下）----
        public bool Control;
        public bool Alt;
        public bool Shift;

        // ---- 这一帧按下的键 ----
        public bool Space;
        public bool Z;
        public bool Y;
        public bool C;
        public bool X;
        public bool V;
        public bool S;
        public bool J;
        public bool K;
        public bool L;
        public bool Delete;
        public bool Backspace;
        public bool Escape;
        public bool Return;
        /// <summary>等号 / 小键盘加号。</summary>
        public bool Plus;
        /// <summary>减号 / 小键盘减号。</summary>
        public bool Minus;
        /// <summary>主键盘 0 / 小键盘 0。</summary>
        public bool Zero;
        public bool LeftArrow;
        public bool RightArrow;
        public bool UpArrow;
        public bool DownArrow;
        public bool End;

        // ---- 上下文 ----
        /// <summary>铅笔模式正开着。</summary>
        public bool PencilActive;
        /// <summary>当前选中了一个模块。</summary>
        public bool ModuleSelected;
        /// <summary>某个输入框正占着键盘（uGUI / UI Toolkit 都算）。</summary>
        public bool TextInputFocused;
        /// <summary>指针在时间轴上。</summary>
        public bool PointerInsideTimeline;
    }

    /// <summary>
    /// 快捷键的**唯一判定**：这一帧按下的键该做哪些事，以及每件事归谁做。
    ///
    /// ## 为什么要有这个类
    ///
    /// 搬移前，一次按键会被两处各自读一遍 <c>Input</c>：
    /// <c>EditorTimelineView.HandleKeyboardShortcuts()</c> 和
    /// <c>EditorPlaybackBridge</c> 里包住 <c>scnEditor.Update</c> 的那个 Prefix。
    /// 两边各判各的，于是出现两类真实缺陷：
    ///
    /// 1. **同一个键被做两遍**。选中模块按 Delete，时间轴删掉分组、把成员塞进多选，
    ///    播放桥那边看到多选非空又删一遍 —— 表现是「删模块连里面的块一起删了」。
    ///    当时靠 <c>moduleDeleteHandledFrame</c> 这个帧号握手补救。
    /// 2. **某个键两边都不认，漏给了原生编辑器**。铅笔模式按退格是「撤掉最后一个点」，
    ///    而原生把 <c>Backspace</c> 绑在 <c>DeleteFloorsEditorAction(backwards: true)</c> 上
    ///    （<c>scnEditor.cs:1439</c>）—— 一次退格既撤点又删格。回车的
    ///    <c>CreateArbitraryFloor</c>、Esc 的 <c>ToggleFileActionsPanel</c> 同理。
    ///
    /// ## 判定规则（**顺序即优先级**）
    ///
    /// 1. 铅笔模式下的 Esc / 回车 / 退格 **独占**，不看焦点也不看鼠标位置
    ///    （画到一半把鼠标挪去点参数栏，按 Esc 也该退得掉）。
    /// 2. 选中模块时的 Delete / 退格 → <see cref="TimelineKeyAction.DeleteModule"/>，
    ///    并且**这一帧不再产生别的动作** —— 删分组与删块是同一个键，不能都跑。
    /// 3. 输入框占着焦点：除上面两条外一律不产生。这样播放桥那边拿到空清单就放行原生，
    ///    在框里打字不会顺手改谱面。
    /// 4. 视图键（缩放 / 行高 / 挪格挪行）要求指针在时间轴上。
    /// 5. 其余是播放桥那一族，与鼠标位置无关。
    ///
    /// ## 纯函数、不依赖 Unity
    ///
    /// 快照里没有 <c>KeyCode</c>，只有 bool。靠输入法拦键的历史坑
    /// （Ctrl+Alt+字母在本机会被输入法吃掉）不影响这里：那一层已经被
    /// 「只留 Ctrl+J/K/L」的决定绕开了，判定不需要知道。
    /// </summary>
    internal static class TimelineKeyBinding
    {
        /// <summary>
        /// 把一帧的快照翻成动作清单，**顺序即执行优先级**。
        ///
        /// 写进调用方给的 <paramref name="output"/> 而不返回新列表：
        /// 这个函数每帧都跑，不要每帧分配一个 List。
        /// </summary>
        internal static void Resolve(TimelineKeySnapshot keys, List<TimelineKeyAction> output)
        {
            output.Clear();

            // ① 铅笔模式独占这三个键。
            //
            // 这三个键原生也绑了东西（退格删格、回车建格、Esc 弹文件面板），
            // 所以**必须由这里认领**，否则播放桥那边看不到任何动作就会放行原生，
            // 一次按键做两件事。
            if (keys.PencilActive)
            {
                if (keys.Escape)
                {
                    output.Add(TimelineKeyAction.PencilCancel);
                    return;
                }
                if (keys.Return)
                {
                    output.Add(TimelineKeyAction.PencilCommit);
                    return;
                }
                if (keys.Backspace)
                {
                    output.Add(TimelineKeyAction.PencilUndoPoint);
                    return;
                }
            }

            // ② 选中模块时的 Delete / 退格：只去掉分组。
            //
            // 退格那一路要看焦点（打字时不该删分组），Delete 不需要 —— 原生那条
            // Delete 在 ImGui 输入框里本来就不该跑到这里，而 uGUI / UI Toolkit
            // 的输入框由第 ③ 步挡住。这一条**不看焦点也要认领 Delete**，
            // 是为了让播放桥那边别把同一个 Delete 又当成"删选中块"。
            if (!keys.PencilActive && keys.ModuleSelected
                && (keys.Delete || (keys.Backspace && !keys.TextInputFocused)))
            {
                output.Add(TimelineKeyAction.DeleteModule);
                return;
            }

            // ③ 输入框占着键盘：剩下的都不产生。
            if (keys.TextInputFocused)
            {
                return;
            }

            // ④ 视图键：要求指针在时间轴上。
            if (keys.PointerInsideTimeline)
            {
                // 单独的排版保存。**不能挂 Ctrl+Shift+S** —— 反编译里那是
                // scnEditor 注册的 SaveLevelAs（另存谱面），会同时触发两件事。
                if (keys.Control && keys.Alt && keys.S)
                {
                    output.Add(TimelineKeyAction.SaveLayoutOnly);
                    return;
                }


                // 互斥的一族，只产生一个。缩放快捷键和滚轮、右键拖动共用同一个镜头倍率入口。
                if (keys.Control && !keys.Alt && !keys.Shift
                    && (keys.Zero || keys.Plus || keys.Minus))
                {
                    if (keys.Zero)
                    {
                        output.Add(TimelineKeyAction.ZoomReset);
                    }
                    else if (keys.Plus)
                    {
                        output.Add(TimelineKeyAction.ZoomIn);
                    }
                    else
                    {
                        output.Add(TimelineKeyAction.ZoomOut);
                    }
                }
                else if (keys.Control && !keys.Alt && !keys.Shift && keys.End)
                {
                    output.Add(TimelineKeyAction.ReturnToOrigin);
                }
                else if (keys.Alt && keys.Plus)
                {
                    output.Add(TimelineKeyAction.RowHeightUp);
                }
                else if (keys.Alt && keys.Minus)
                {
                    output.Add(TimelineKeyAction.RowHeightDown);
                }
                else if (keys.Control && keys.LeftArrow)
                {
                    output.Add(TimelineKeyAction.MoveSelectionLeft);
                }
                else if (keys.Control && keys.RightArrow)
                {
                    output.Add(TimelineKeyAction.MoveSelectionRight);
                }
                else if (keys.Control && keys.UpArrow)
                {
                    output.Add(TimelineKeyAction.MoveSelectionUp);
                }
                else if (keys.Control && keys.DownArrow)
                {
                    output.Add(TimelineKeyAction.MoveSelectionDown);
                }
            }

            // ⑤ 播放桥那一族：与鼠标位置无关。
            //
            // 顺序与搬移前 Prefix 里的执行顺序一致（开关 → 保存 → 选区 → 播放 → 历史）。
            bool ctrlOnly = keys.Control && !keys.Alt && !keys.Shift;
            if (ctrlOnly && keys.J)
            {
                output.Add(TimelineKeyAction.ToggleLocateOnClick);
            }
            if (ctrlOnly && keys.K)
            {
                output.Add(TimelineKeyAction.LocateToPlayhead);
            }
            if (ctrlOnly && keys.L)
            {
                output.Add(TimelineKeyAction.ToggleFixedLayout);
            }

            // Ctrl+S 一次存两样（谱面 + 工程排版）。
            if (keys.Control && !keys.Shift && !keys.Alt && keys.S)
            {
                output.Add(TimelineKeyAction.SaveProject);
            }

            // Shift+C 清选中。原生把 C 绑成"用字符 C 建一格"，所以必须抢。
            if (keys.Shift && !keys.Control && !keys.Alt && keys.C)
            {
                output.Add(TimelineKeyAction.ClearSelection);
            }

            if (keys.Control && !keys.Shift && !keys.Alt && keys.C)
            {
                output.Add(TimelineKeyAction.CopySelection);
            }
            if (keys.Control && !keys.Shift && !keys.Alt && keys.X)
            {
                output.Add(TimelineKeyAction.CutSelection);
            }
            if (keys.Control && !keys.Shift && !keys.Alt && keys.V)
            {
                output.Add(TimelineKeyAction.PasteSelection);
            }

            // **只有 Delete 删块，退格不删。**
            //
            // ImGui 的输入框不在 IsTextInputFocused 的覆盖范围里，退格是打字时
            // 最常用的键，让它删块太容易误伤。原生自己那条退格删格由
            // PencilUndoPoint / DeleteModule 认领，退格其余情况下一律放行原生
            // —— 那本来就是它的键。
            if (!keys.Control && !keys.Alt && keys.Delete)
            {
                output.Add(TimelineKeyAction.DeleteSelection);
            }

            if (keys.Space)
            {
                output.Add(TimelineKeyAction.TogglePlayback);
            }

            if (keys.Control && !keys.Shift && keys.Z)
            {
                output.Add(TimelineKeyAction.Undo);
            }
            // Ctrl+Y 与 Ctrl+Shift+Z，与 scnEditor 原生注册的一致。
            if (keys.Control && ((!keys.Shift && keys.Y) || (keys.Shift && keys.Z)))
            {
                output.Add(TimelineKeyAction.Redo);
            }
        }

        /// <summary>
        /// 这个动作是不是时间轴执行的。
        ///
        /// 播放桥拿它当唯一依据：清单里**没有一个**属于时间轴的动作、
        /// 也没有它自己要做的，才放行原生（返回 true）。
        /// </summary>
        internal static bool OwnedByTimeline(TimelineKeyAction action)
        {
            switch (action)
            {
                case TimelineKeyAction.PencilCancel:
                case TimelineKeyAction.PencilCommit:
                case TimelineKeyAction.PencilUndoPoint:
                case TimelineKeyAction.DeleteModule:
                case TimelineKeyAction.SaveLayoutOnly:
                case TimelineKeyAction.RowHeightUp:
                case TimelineKeyAction.RowHeightDown:
                case TimelineKeyAction.ZoomReset:
                case TimelineKeyAction.ZoomIn:
                case TimelineKeyAction.ZoomOut:
                case TimelineKeyAction.MoveSelectionLeft:
                case TimelineKeyAction.MoveSelectionRight:
                case TimelineKeyAction.MoveSelectionUp:
                case TimelineKeyAction.MoveSelectionDown:
                case TimelineKeyAction.ReturnToOrigin:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 清单里有没有这一项。播放桥只有几个动作要问，用线性查找就够
        /// （清单长度个位数，每帧一次）。
        /// </summary>
        internal static bool Contains(List<TimelineKeyAction> actions, TimelineKeyAction action)
        {
            for (int i = 0; i < actions.Count; i++)
            {
                if (actions[i] == action)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
