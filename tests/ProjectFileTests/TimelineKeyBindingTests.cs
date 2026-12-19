using System.Collections.Generic;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineKeyBinding` 的判定测试。
    ///
    /// 这张网钉两样东西：
    ///
    /// 1. **搬移前的语义不能变。** 视图键要求指针在时间轴上、视图那一族互斥、
    ///    退格不删块、空格切播放 —— 这些都是用户手上的肌肉记忆。
    /// 2. **收口时修掉的两个真 bug 不再复发。** 铅笔模式按退格 / 回车 / Esc
    ///    以前会漏给原生（原生把这三个键绑在删格、建格、弹文件面板上），
    ///    一次按键做两件事；选中模块按 Delete 以前要跟播放桥对帧号。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineKeyBindingTests
    {
        internal static void Run()
        {
            TestPencilTakesThreeKeys();
            TestDeleteModuleWinsOverDeleteSelection();
            TestTextInputSwallowsEverything();
            TestViewKeysNeedPointerInside();
            TestViewKeysAreExclusive();
            TestBridgeFamily();
            TestOwnershipTable();
        }

        // ------------------------------------------------------------ 辅助

        private static TimelineKeySnapshot Snapshot()
        {
            TimelineKeySnapshot keys = new TimelineKeySnapshot();

            // 默认：指针在时间轴上、没有输入框、没选中模块、没开铅笔。
            keys.PointerInsideTimeline = true;
            return keys;
        }

        private static List<TimelineKeyAction> Resolve(TimelineKeySnapshot keys)
        {
            List<TimelineKeyAction> output = new List<TimelineKeyAction>();
            TimelineKeyBinding.Resolve(keys, output);
            return output;
        }

        private static void Expect(List<TimelineKeyAction> actions, TimelineKeyAction expected,
            string what)
        {
            Program.Check(TimelineKeyBinding.Contains(actions, expected),
                what + "（判定清单缺 " + expected + "）");
        }

        private static void ExpectNot(List<TimelineKeyAction> actions, TimelineKeyAction unexpected,
            string what)
        {
            Program.Check(!TimelineKeyBinding.Contains(actions, unexpected),
                what + "（判定清单多了 " + unexpected + "）");
        }

        private static void ExpectEmpty(List<TimelineKeyAction> actions, string what)
        {
            Program.Check(actions.Count == 0,
                what + "（应为空，实际 " + actions.Count + " 项）");
        }

        // ------------------------------------------------------------ 铅笔模式

        private static void TestPencilTakesThreeKeys()
        {
            // 原生：Backspace → 删格、Return → 建格、Escape → 文件面板 / 清选中。
            // 铅笔模式必须整帧认领，否则一次按键做两件事。
            TimelineKeySnapshot keys = Snapshot();
            keys.PencilActive = true;
            keys.Backspace = true;
            List<TimelineKeyAction> actions = Resolve(keys);
            Program.Check(actions.Count == 1, "铅笔按退格只产生一个动作");
            Expect(actions, TimelineKeyAction.PencilUndoPoint, "铅笔按退格 = 撤最后一个点");

            keys = Snapshot();
            keys.PencilActive = true;
            keys.Return = true;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1, "铅笔按回车只产生一个动作");
            Expect(actions, TimelineKeyAction.PencilCommit, "铅笔按回车 = 闭合");

            keys = Snapshot();
            keys.PencilActive = true;
            keys.Escape = true;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1, "铅笔按 Esc 只产生一个动作");
            Expect(actions, TimelineKeyAction.PencilCancel, "铅笔按 Esc = 作废退出");

            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.PencilUndoPoint),
                "退格归时间轴独占（原生不许再删格）");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.PencilCommit),
                "回车归时间轴独占（原生不许再建格）");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.PencilCancel),
                "Esc 归时间轴独占（原生不许弹文件面板）");

            // 铅笔那三键不看鼠标位置、不看焦点：画到一半点去参数栏，
            // Esc 也该退得掉（原先第一道门是 ContainsScreenPoint，退出后就失灵了）。
            keys = Snapshot();
            keys.PencilActive = true;
            keys.PointerInsideTimeline = false;
            keys.TextInputFocused = true;
            keys.Escape = true;
            Expect(Resolve(keys), TimelineKeyAction.PencilCancel,
                "铅笔 Esc 不受鼠标位置与焦点限制");

            // 铅笔没开时，Esc / 回车 / 退格一概不认领 —— 那是原生的事。
            keys = Snapshot();
            keys.Escape = true;
            ExpectEmpty(Resolve(keys), "没开铅笔时 Esc 不产生动作");
        }

        // ------------------------------------------------------------ 删模块

        private static void TestDeleteModuleWinsOverDeleteSelection()
        {
            TimelineKeySnapshot keys = Snapshot();
            keys.ModuleSelected = true;
            keys.Delete = true;
            List<TimelineKeyAction> actions = Resolve(keys);
            Program.Check(actions.Count == 1, "选中模块按 Delete 只产生一个动作");
            Expect(actions, TimelineKeyAction.DeleteModule, "选中模块按 Delete = 删分组");
            ExpectNot(actions, TimelineKeyAction.DeleteSelection,
                "同一个 Delete 不能再被当成「删选中块」");

            // 退格在没输入框时同样删分组（Mac 习惯）。以前这条被
            // 「退格不删块」挡着，只能靠 Delete。
            keys = Snapshot();
            keys.ModuleSelected = true;
            keys.Backspace = true;
            Expect(Resolve(keys), TimelineKeyAction.DeleteModule, "选中模块按退格 = 删分组");

            // 但正在打字时退格只属于输入框。
            keys = Snapshot();
            keys.ModuleSelected = true;
            keys.Backspace = true;
            keys.TextInputFocused = true;
            ExpectEmpty(Resolve(keys), "输入框里按退格不删分组");

            // 铅笔模式优先于删模块：画到一半选中旧模块，退格该撤点而不是删模块。
            keys = Snapshot();
            keys.PencilActive = true;
            keys.ModuleSelected = true;
            keys.Backspace = true;
            Expect(Resolve(keys), TimelineKeyAction.PencilUndoPoint, "铅笔模式优先于删模块");
        }

        // ------------------------------------------------------------ 焦点

        private static void TestTextInputSwallowsEverything()
        {
            TimelineKeySnapshot keys = Snapshot();
            keys.TextInputFocused = true;
            keys.Delete = true;
            keys.Control = true;
            keys.S = true;
            ExpectEmpty(Resolve(keys), "输入框里 Ctrl+Delete 不产生动作");

            keys = Snapshot();
            keys.TextInputFocused = true;
            keys.Control = true;
            keys.Z = true;
            ExpectEmpty(Resolve(keys), "输入框里 Ctrl+Z 不产生动作（该由输入框自己撤销）");

            keys = Snapshot();
            keys.TextInputFocused = true;
            keys.Space = true;
            ExpectEmpty(Resolve(keys), "输入框里空格不切播放");
        }

        // ------------------------------------------------------------ 视图键

        private static void TestViewKeysNeedPointerInside()
        {
            // Ctrl+0 / Ctrl+= / Ctrl+- 与滚轮、拖动共用同一个镜头倍率。
            TimelineKeySnapshot keys = Snapshot();
            keys.Control = true;
            keys.Zero = true;
            Expect(Resolve(keys), TimelineKeyAction.ZoomReset, "Ctrl+0 = 缩放复位");

            keys = Snapshot();
            keys.Control = true;
            keys.Plus = true;
            Expect(Resolve(keys), TimelineKeyAction.ZoomIn, "Ctrl+= = 放大");

            keys = Snapshot();
            keys.Control = true;
            keys.Minus = true;
            Expect(Resolve(keys), TimelineKeyAction.ZoomOut, "Ctrl+- = 缩小");

            keys = Snapshot();
            keys.Alt = true;
            keys.Plus = true;
            Expect(Resolve(keys), TimelineKeyAction.RowHeightUp, "Alt+= = 行高加一档");

            keys = Snapshot();
            keys.Alt = true;
            keys.Minus = true;
            Expect(Resolve(keys), TimelineKeyAction.RowHeightDown, "Alt+- = 行高减一档");

            keys = Snapshot();
            keys.Control = true;
            keys.LeftArrow = true;
            Expect(Resolve(keys), TimelineKeyAction.MoveSelectionLeft, "Ctrl+左 = 挪前一格");

            keys = Snapshot();
            keys.Control = true;
            keys.End = true;
            List<TimelineKeyAction> origin = Resolve(keys);
            Program.Check(origin.Count == 1 && origin[0] == TimelineKeyAction.ReturnToOrigin,
                "Ctrl+End = 回原点，且只产生这一个动作");

            keys = Snapshot();
            keys.End = true;
            ExpectEmpty(Resolve(keys), "单独按 End 不触发回原点");

            keys = Snapshot();
            keys.Control = true;
            keys.End = true;
            keys.PointerInsideTimeline = false;
            ExpectEmpty(Resolve(keys), "指针不在时间轴上时 Ctrl+End 不触发回原点");

            keys = Snapshot();
            keys.Control = true;
            keys.End = true;
            keys.TextInputFocused = true;
            ExpectEmpty(Resolve(keys), "输入框占用键盘时 Ctrl+End 不触发回原点");

            keys = Snapshot();
            keys.Control = true;
            keys.RightArrow = true;
            Expect(Resolve(keys), TimelineKeyAction.MoveSelectionRight, "Ctrl+右 = 挪后一格");

            keys = Snapshot();
            keys.Control = true;
            keys.UpArrow = true;
            Expect(Resolve(keys), TimelineKeyAction.MoveSelectionUp, "Ctrl+上 = 挪上一行");

            keys = Snapshot();
            keys.Control = true;
            keys.DownArrow = true;
            Expect(Resolve(keys), TimelineKeyAction.MoveSelectionDown, "Ctrl+下 = 挪下一行");

            // 指针不在时间轴上 → 视图键一律不产生（搬移前第一道门就是 ContainsScreenPoint）。
            keys = Snapshot();
            keys.PointerInsideTimeline = false;
            keys.Control = true;
            keys.Zero = true;
            ExpectEmpty(Resolve(keys), "指针不在时间轴上时 Ctrl+0 不触发缩放复位");

            keys = Snapshot();
            keys.PointerInsideTimeline = false;
            keys.Control = true;
            keys.LeftArrow = true;
            ExpectEmpty(Resolve(keys), "指针不在时间轴上时 Ctrl+左 不产生动作");
        }

        private static void TestViewKeysAreExclusive()
        {
            // 视图那一族是 else-if 链：一次按键只能落一个分支。
            TimelineKeySnapshot keys = Snapshot();
            keys.Alt = true;
            keys.Plus = true;
            keys.Minus = true;
            List<TimelineKeyAction> actions = Resolve(keys);
            Program.Check(actions.Count == 1, "互斥的视图键只产生一个动作");
            Expect(actions, TimelineKeyAction.RowHeightUp, "Alt+加号排在 Alt+减号前面");

            keys = Snapshot();
            keys.Control = true;
            keys.Zero = true;
            keys.Plus = true;
            keys.Minus = true;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1 && actions[0] == TimelineKeyAction.ZoomReset,
                "缩放键同按只产生复位，优先级 0 → 加 → 减");
            keys.Zero = false;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1 && actions[0] == TimelineKeyAction.ZoomIn,
                "加号与减号同按时放大优先");
            keys.Plus = false;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1 && actions[0] == TimelineKeyAction.ZoomOut,
                "只按 Ctrl+- 时缩小");

            keys = Snapshot();
            keys.Control = true;
            keys.LeftArrow = true;
            keys.RightArrow = true;
            actions = Resolve(keys);
            Program.Check(actions.Count == 1, "左移与右移同按只产生一个");
            Expect(actions, TimelineKeyAction.MoveSelectionLeft, "左移排在右移前面");
        }

        // ------------------------------------------------------------ 播放桥那一族

        private static void TestBridgeFamily()
        {
            TimelineKeySnapshot keys = Snapshot();
            keys.Control = true;
            keys.S = true;
            List<TimelineKeyAction> actions = Resolve(keys);
            Expect(actions, TimelineKeyAction.SaveProject, "Ctrl+S = 保存谱面");
            ExpectNot(actions, TimelineKeyAction.SaveLayoutOnly, "Ctrl+S 不是「只存排版」");

            // Ctrl+Alt+S 排在 Ctrl+S 前面，且不重复产生保存谱面。
            keys = Snapshot();
            keys.Control = true;
            keys.Alt = true;
            keys.S = true;
            actions = Resolve(keys);
            Expect(actions, TimelineKeyAction.SaveLayoutOnly, "Ctrl+Alt+S = 只存排版");
            ExpectNot(actions, TimelineKeyAction.SaveProject, "Ctrl+Alt+S 不重复存谱面");


            keys = Snapshot();
            keys.Shift = true;
            keys.C = true;
            Expect(Resolve(keys), TimelineKeyAction.ClearSelection, "Shift+C = 清选中");

            keys = Snapshot();
            keys.Control = true;
            keys.C = true;
            Expect(Resolve(keys), TimelineKeyAction.CopySelection, "Ctrl+C = 复制");

            keys = Snapshot();
            keys.Control = true;
            keys.X = true;
            Expect(Resolve(keys), TimelineKeyAction.CutSelection, "Ctrl+X = 剪切");

            keys = Snapshot();
            keys.Control = true;
            keys.V = true;
            Expect(Resolve(keys), TimelineKeyAction.PasteSelection, "Ctrl+V = 粘贴");

            keys = Snapshot();
            keys.Delete = true;
            actions = Resolve(keys);
            Expect(actions, TimelineKeyAction.DeleteSelection, "Delete = 删选中块");
            ExpectNot(actions, TimelineKeyAction.DeleteModule, "没选中模块时不删分组");

            // **退格不删块。** ImGui 的输入框不在 IsTextInputFocused 的覆盖范围里
            // （它只认 UiToolkitHost 与 TMP_InputField），所以退格不能承担删块，
            // 否则在 ImGui 输入框里改一个数字就会顺手删掉选中的块。
            keys = Snapshot();
            keys.Backspace = true;
            ExpectEmpty(Resolve(keys), "光标不在输入框时，退格也不删块");

            keys = Snapshot();
            keys.Space = true;
            Expect(Resolve(keys), TimelineKeyAction.TogglePlayback, "空格 = 播放 / 暂停");

            keys = Snapshot();
            keys.Control = true;
            keys.Z = true;
            Expect(Resolve(keys), TimelineKeyAction.Undo, "Ctrl+Z = 撤销");

            keys = Snapshot();
            keys.Control = true;
            keys.Y = true;
            Expect(Resolve(keys), TimelineKeyAction.Redo, "Ctrl+Y = 重做");

            keys = Snapshot();
            keys.Control = true;
            keys.Shift = true;
            keys.Z = true;
            actions = Resolve(keys);
            Expect(actions, TimelineKeyAction.Redo, "Ctrl+Shift+Z = 重做");
            ExpectNot(actions, TimelineKeyAction.Undo, "Ctrl+Shift+Z 不是撤销");

            keys = Snapshot();
            keys.Control = true;
            keys.J = true;
            Expect(Resolve(keys), TimelineKeyAction.ToggleLocateOnClick, "Ctrl+J = 定位开关");

            keys = Snapshot();
            keys.Control = true;
            keys.K = true;
            Expect(Resolve(keys), TimelineKeyAction.LocateToPlayhead, "Ctrl+K = 定位到播放头");

            keys = Snapshot();
            keys.Control = true;
            keys.L = true;
            Expect(Resolve(keys), TimelineKeyAction.ToggleFixedLayout, "Ctrl+L = 切换固定排版");

            // 什么都没按时清单为空 —— 播放桥据此放行原生。
            ExpectEmpty(Resolve(Snapshot()), "没按键时不产生动作");
        }

        // ------------------------------------------------------------ 归属

        private static void TestOwnershipTable()
        {
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.DeleteModule),
                "删模块归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.SaveLayoutOnly),
                "只存排版归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.RowHeightUp),
                "行高归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.ZoomReset),
                "缩放复位归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.ZoomIn),
                "放大归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.ZoomOut),
                "缩小归时间轴执行");
            Program.Check(TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.ReturnToOrigin),
                "回原点归时间轴执行，播放桥不重复处理");
            Program.Check(!TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.SaveProject),
                "存谱面归播放桥执行");
            Program.Check(!TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.Undo),
                "撤销归播放桥执行");
            Program.Check(!TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.ToggleLocateOnClick),
                "定位开关归播放桥执行");
            Program.Check(!TimelineKeyBinding.OwnedByTimeline(TimelineKeyAction.TogglePlayback),
                "播放 / 暂停归播放桥执行");

            // 归属表与判定表是同一份：所有权就是「时间轴自己会执行的那几个动作」。
            // 只要 Resolve 产出它们，播放桥就必须整帧让路，否则会重复做一次。
            TimelineKeySnapshot keys = Snapshot();
            keys.Control = true;
            keys.Alt = true;
            keys.S = true;
            Program.Check(TimelineKeyBinding.OwnedByTimeline(
                    Resolve(keys)[0]), "Ctrl+Alt+S 判出来的动作归时间轴");
        }
    }
}
