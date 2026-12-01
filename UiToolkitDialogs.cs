using System;
using System.Collections.Generic;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 三扇弹窗的 **UI Toolkit 版**：通用文本窗（说明 / 更新日志）、
    /// 创建工程、保存确认。
    ///
    /// 和顶栏、左栏、参数栏同一套并存策略：uGUI 那份原样留着，
    /// 这里建不出来就返回 false，调用方退回旧版。
    ///
    /// 三扇窗的共同形状（都是照 uGUI 版量出来的）：
    ///   遮罩（全屏、压暗 55%、吃点击但不关窗）+ 居中实心卡片
    ///   + 标题行（标题 + 右上角 ×）+ 1px 分隔线 + 正文 / 按钮。
    ///
    /// 两条这一块特有的规矩：
    ///
    /// 1. **打开时必须关掉 uGUI 射线。** 两套输入链互不知情，不关的话
    ///    点在遮罩空白处会穿透到下面的工作台，在窗口底下偷偷改东西。
    ///    （设置窗口、调色盘都是这么做的。）
    ///
    /// 2. **uGUI 那个「一个物体只能有一个 Graphic」的坑这里不存在。**
    ///    那边要给标题再叠一层透明 Image 才收得到点击，因为 TMP 已经占了
    ///    那唯一的 Graphic；UI Toolkit 里 Label 自己就能收事件，别照抄
    ///    那个 workaround。
    /// </summary>
    internal static class UiToolkitDialogs
    {
        // ── 通用尺寸 ────────────────────────────────────────────
        private const float TextCardWidth = 920f;
        private const float TextCardHeight = 780f;
        private const float ProjectCardWidth = 620f;
        private const float ProjectCardHeight = 300f;
        private const float ConfirmCardWidth = 640f;
        private const float ConfirmCardHeight = 260f;

        /// <summary>
        /// 遮罩那一层。三扇窗共用同一个形状，只是内容不同。
        ///
        /// 抽出来的理由和 uGUI 版一样：滚动、射线、层级这几处踩过的坑
        /// 各修一遍总会漏一处。
        /// </summary>
        private static VisualElement MakeShell(VisualElement host, string name,
            float cardWidth, float cardHeight, Action onShadeClick)
        {
            VisualElement layer = new VisualElement { name = name };
            layer.style.position = Position.Absolute;
            layer.style.left = 0f;
            layer.style.right = 0f;
            layer.style.top = 0f;
            layer.style.bottom = 0f;
            layer.style.backgroundColor = new Color(0f, 0f, 0f, 0.55f);
            layer.style.alignItems = Align.Center;
            layer.style.justifyContent = Justify.Center;
            layer.style.display = DisplayStyle.None;
            host.Add(layer);

            if (onShadeClick != null)
            {
                // **只有点在遮罩自己身上才算。** 卡片里冒泡上来的不该关。
                layer.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    if (evt.target == layer)
                    {
                        onShadeClick();
                    }
                });
            }

            VisualElement card = new VisualElement { name = name + "Card" };
            card.style.width = cardWidth;
            card.style.height = cardHeight;
            // **实心底**：底色本身不透明就是实心，不需要圆角贴图。
            // **弹窗必须有实底。** 它是浮在画布最上层的一块窗口，
            // 底下是游戏画面和整个工作台 —— 没有底就是一块透空区，
            // 字直接叠在下面的内容上。
            card.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            card.style.flexDirection = FlexDirection.Column;
            if (onShadeClick != null)
            {
                card.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    evt.StopPropagation();
                });
            }
            layer.Add(card);

            return layer;
        }

        /// <summary>取一张壳里的卡片。MakeShell 按名字放进去的那个。</summary>
        private static VisualElement CardOf(VisualElement layer, string name)
        {
            return layer == null ? null : layer.Q<VisualElement>(name + "Card");
        }

        /// <summary>标题行：标题 + 右上角 ×，下面一条 1px 分隔线。</summary>
        private static Label MakeHeader(VisualElement card, string title,
            Action onClose)
        {
            VisualElement header = new VisualElement { name = "Header" };
            header.style.height = 56f;
            header.style.flexShrink = 0f;
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.paddingLeft = 28f;
            header.style.paddingRight = 20f;
            card.Add(header);

            Label label = new Label(title);
            label.style.fontSize = UiType.Title;
            label.style.color = UiTheme.Current.HeadingColor;
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.flexGrow = 1f;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            // **整条标题可点**（说明窗点标题是复制群号 / 打开加群页）。
            // UI Toolkit 里没那个 workaround，直接挂在 Label 上就行。
            label.pickingMode = PickingMode.Position;
            header.Add(label);

            Label close = new Label("×");
            close.style.fontSize = UiType.Title;
            close.style.color = UiTheme.Current.TextMuted;
            close.style.width = 32f;
            close.style.height = 32f;
            close.style.unityTextAlign = TextAnchor.MiddleCenter;
            Round(close, 6f);
            close.pickingMode = PickingMode.Position;
            close.RegisterCallback<MouseEnterEvent>(delegate
            {
                close.style.color = UiTheme.Current.TextPrimary;
                close.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
            });
            close.RegisterCallback<MouseLeaveEvent>(delegate
            {
                close.style.color = UiTheme.Current.TextMuted;
                close.style.backgroundColor = Color.clear;
            });
            if (onClose != null)
            {
                close.RegisterCallback<MouseDownEvent>(delegate { onClose(); });
            }
            header.Add(close);

            // 装饰清零：分隔线已移除。
            return label;
        }

        /// <summary>
        /// 一颗弹窗按钮。
        ///
        /// 状态矩阵（常态 / 悬停 / 按下 / 抬起才触发）全部交给
        /// <see cref="UiButtonSkin"/>，这里只摆布局。**别在这里再挂
        /// 悬停或点击回调** —— 两处都挂就是两个写入方，颜色会打架。
        /// </summary>
        private static VisualElement MakeButton(string text, float width, float height,
            bool primary, Action onClick)
        {
            return MakeButton(text, width, height,
                primary ? UiButtonVariant.Primary : UiButtonVariant.Secondary, onClick);
        }

        /// <summary>同上，显式指定变体（危险按钮走这个重载）。</summary>
        private static VisualElement MakeButton(string text, float width, float height,
            UiButtonVariant variant, Action onClick)
        {
            VisualElement box = new VisualElement { name = "Button_" + text };
            box.style.width = width;
            box.style.height = height;
            box.style.flexShrink = 0f;
            Round(box, UiRadius.Md);
            box.pickingMode = PickingMode.Position;
            box.style.flexDirection = FlexDirection.Row;
            box.style.alignItems = Align.Center;
            box.style.justifyContent = Justify.Center;
            Border(box, UiTheme.Current.ModuleBorder);

            Label label = new Label(text);
            label.style.fontSize = UiType.BodyLg;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.pickingMode = PickingMode.Ignore;
            box.Add(label);

            UiButtonSkin.Attach(box, variant, onClick);
            return box;
        }

        // ══════════════════════════════════════════════════════════
        //  一、通用文本窗
        // ══════════════════════════════════════════════════════════

        /// <summary>
        /// 说明窗口 / 更新日志窗口。**同一个外壳，差别只有标题、正文，
        /// 以及「点标题干什么」**（说明窗点标题是复制群号，更新窗没有这一手）。
        /// </summary>
        internal sealed class TextWindow
        {
            private VisualElement layer;
            private Label bodyLabel;
            private ScrollView scroll;
            private Action onClose;
            private string name;
            /// <summary>正文高度是否已经估过一次。只估一次 —— 估完就别再覆盖用户的滚动位置。</summary>
            private bool bodyHeightSettled;
            /// <summary>每帧推一次的手动滚轮。见 <see cref="UiToolkitHost.MakeManualWheel"/>。</summary>
            private Action manualWheel;
            /// <summary>卡片宽度 —— 等宽表格比正文宽得多，所以按调用方给的来。</summary>
            private float cardWidth;
            /// <summary>卡片高度。</summary>
            private float cardHeight;

            internal bool IsBuilt { get { return layer != null; } }

            internal bool IsOpen
            {
                get { return layer != null && layer.style.display == DisplayStyle.Flex; }
            }

            /// <summary>
            /// 建。宿主拿不到返回 false，调用方回退到 uGUI 版。
            ///
            /// 页脚是「去哪儿找我们」那一行，**在滚动区之外**、不跟着正文滚走 ——
            /// 否则读到底才看得见它，而它是随时可能要点的。
            /// </summary>
            internal bool Build(string windowName, string title, string body,
                Action titleClick, string footer, Action footerClick, Action closed,
                float width, float height)
            {
                VisualElement host = UiToolkitHost.EnsureWindowLayer();
                if (host == null)
                {
                    return false;
                }

                try
                {
                    name = windowName;
                    onClose = closed;

                    cardWidth = width > 0f ? width : TextCardWidth;
                    cardHeight = height > 0f ? height : TextCardHeight;
                    layer = MakeShell(host, windowName, cardWidth, cardHeight, null);
                    VisualElement card = CardOf(layer, windowName);

                    Label titleLabel = MakeHeader(card, title, delegate { Hide(); });
                    if (titleClick != null)
                    {
                        titleLabel.RegisterCallback<MouseDownEvent>(delegate { titleClick(); });
                    }

                    const float inset = 24f;
                    const float footerHeight = 32f;
                    float footerSpace = string.IsNullOrEmpty(footer) ? 0f : footerHeight + 12f;

                    VisualElement bodyHost = new VisualElement { name = "Body" };
                    bodyHost.style.flexGrow = 1f;
                    bodyHost.style.minHeight = 0f;
                    bodyHost.style.paddingLeft = inset;
                    bodyHost.style.paddingRight = inset;
                    bodyHost.style.paddingTop = 12f;
                    bodyHost.style.paddingBottom = 12f + footerSpace;
                    card.Add(bodyHost);

                    scroll = new ScrollView(ScrollViewMode.Vertical);
                    scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
                    // **高度写死，不用 flexGrow。**
                    //
                    // 滚动区滚不动的两条成因，这里一次排除掉：
                    //   ① 父容器高度不受限 → `flexGrow` 把它撑到内容那么高，
                    //      它自己就「正好装得下」，永远没有可滚的部分；
                    //   ② 内容层被 flex 压扁 → 见 `UiToolkitHost.MakeClipping`。
                    // 卡片高是已知常量，直接算给它是唯一不会有歧义的做法。
                    scroll.style.height = Mathf.Max(80f,
                        cardHeight - 56f /*标题行*/ - 1f /*分隔线*/
                        - 12f - (12f + footerSpace));
                    scroll.style.flexShrink = 0f;
                    scroll.style.minHeight = 0f;
                    manualWheel = UiToolkitHost.MakeManualWheel(scroll, UiToolkitHost.ManualWheelStep);
                    // **滚轮走 `Tick` 里的手动路径，不注册 `WheelEvent`。**
                    // 取证结果：滚轮事件**根本进不了 UI Toolkit 这一层**
                    // （挂在 windowLayer 上的入层探针一次都没触发）。
                    // 所以这里只能自己每帧读 `Input.mouseScrollDelta` —— 见 `Tick`。
                    // **没有主题时视口不裁剪**，正文会画到卡片外面（技能第 5 条）。
                    UiToolkitHost.MakeClipping(scroll);
                    bodyHost.Add(scroll);

                    bodyLabel = new Label(body);
                    bodyLabel.name = "BodyText";
                    bodyLabel.style.fontSize = 16f;
                    bodyLabel.style.color = UiTheme.Current.TextPrimary;
                    bodyLabel.style.whiteSpace = WhiteSpace.Normal;
                    // **内容层不跟视口宽时每行会缩成短块**（技能第 4 条）。
                    bodyLabel.style.width = Length.Percent(100f);
                    bodyLabel.style.flexShrink = 0f;
                    scroll.Add(bodyLabel);
                    bodyLabel.RegisterCallback<GeometryChangedEvent>(OnBodyGeometryChanged);

                    if (!string.IsNullOrEmpty(footer))
                    {
                        VisualElement bar = new VisualElement { name = "Footer" };
                        bar.style.position = Position.Absolute;
                        bar.style.left = inset;
                        bar.style.right = inset;
                        bar.style.bottom = inset;
                        bar.style.height = footerHeight;
                        bar.style.flexDirection = FlexDirection.Row;
                        bar.style.alignItems = Align.Center;
                        bar.pickingMode = PickingMode.Position;
                        card.Add(bar);

                        Label footerLabel = new Label(footer);
                        footerLabel.style.fontSize = UiType.Body;
                        footerLabel.style.color = UiTheme.Current.TextPrimary;
                        footerLabel.style.whiteSpace = WhiteSpace.NoWrap;
                        footerLabel.style.flexGrow = 1f;
                        footerLabel.pickingMode = PickingMode.Ignore;
                        bar.Add(footerLabel);

                        if (footerClick != null)
                        {
                            bar.RegisterCallback<MouseEnterEvent>(delegate
                            {
                                footerLabel.style.color = UiTheme.Current.ActionPrimary;
                            });
                            bar.RegisterCallback<MouseLeaveEvent>(delegate
                            {
                                footerLabel.style.color = UiTheme.Current.TextPrimary;
                            });
                            bar.RegisterCallback<MouseDownEvent>(delegate { footerClick(); });
                        }
                    }

                    // **Esc 这里不接。** 工作台那边 `UpdateCore` 有一条统一的
                    // Esc 链（铅笔 → 粒子 → 菜单浮层 → 创建工程 → 保存确认 →
                    // 设置 → 说明/更新 → 关工作台），两处都处理会一帧关两次 ——
                    // 弹窗收起后那条链立刻继续往下走，把工作台一起关了。
                    layer.focusable = true;

                    UiToolkitHost.Log("文本窗「" + windowName + "」（UI Toolkit）已建");
                    return true;
                }
                catch (Exception exception)
                {
                    UiToolkitHost.LogError("建文本窗「" + windowName + "」失败：" + exception);
                    Destroy();
                    return false;
                }
            }

            internal void Show()
            {
                if (layer == null)
                {
                    return;
                }
                layer.style.display = DisplayStyle.Flex;
                layer.BringToFront();
                UiToolkitHost.SetBlocksNativeInput(name, true);
                layer.Focus();
                // 尺寸可能变了（改分辨率会重建），让正文重新估一次高度。
                bodyHeightSettled = false;
                if (bodyLabel != null)
                {
                    bodyLabel.style.height = StyleKeyword.Auto;
                }
                ProbeBodyHeight();
            }

            internal void Hide()
            {
                if (layer == null)
                {
                    return;
                }
                layer.style.display = DisplayStyle.None;
                UiToolkitHost.SetBlocksNativeInput(name, false);
                // 关掉更新窗口就算「这个版本看过了」—— 下次进来不再自动弹。
                if (onClose != null)
                {
                    onClose();
                }
            }

            /// <summary>
            /// 由工作台每帧调一次：把手动滚轮转给 <see cref="UiToolkitHost.MakeManualWheel"/>。
            ///
            /// **滚轮事件进不了 UI Toolkit**（取证过），所以这里读原始输入。
            /// 具体判据和坐标系转换都在那个通用件里写着。
            /// </summary>
            internal void Tick()
            {
                if (manualWheel != null)
                {
                    manualWheel();
                }
            }
            private const float MouseWheelStep = 60f;

            /// <summary>
            /// **正文量不出来就先给它一个高度，让它自己有东西可滚。**
            ///
            /// 没有 `ThemeStyleSheet` 时 `Label` 的测量会退化成「一行那么高」：
            /// `whiteSpace: Normal` 本该按宽度自动折行并回报总高度，但量出来的
            /// `worldBound.height` 和视口一样（探针里 `视口h≈内容h`，差不到 1px）。
            /// 内容层高度等于视口，`ScrollView.scrollableHeight` 就是 0 ——
            /// 滚轮按下去什么都不会发生。
            ///
            /// 这里在**第一次拿到真实宽度之后**按行数估算一个高度顶上去：
            /// 中文 16 号字在 1130 宽的正文区里每行约 47 个字，行高 24。
            /// 估得不准只是多留或少留一点空白，**不会让正文被裁掉**（内容层不裁剪）；
            /// 但只要估得比视口高，滚动就活了。
            /// </summary>
            private void OnBodyGeometryChanged(GeometryChangedEvent evt)
            {
                if (bodyHeightSettled || bodyLabel == null || scroll == null)
                {
                    return;
                }
                float width = bodyLabel.layout.width;
                if (width < 40f)
                {
                    // 还没排过版，等下一次几何变化。
                    return;
                }
                bodyHeightSettled = true;

                string text = bodyLabel.text ?? string.Empty;
                int perLine = Mathf.Max(12, (int)(width / 8f));
                int lines = 0;
                string[] rows = text.Split('\n');
                for (int i = 0; i < rows.Length; i++)
                {
                    string plain = StripTags(rows[i]);
                    lines += Mathf.Max(1, Mathf.CeilToInt(plain.Length / (float)perLine));
                }
                float estimated = Mathf.Max(60f, lines * 24f + 16f);
                bodyLabel.style.height = estimated;
                UiToolkitHost.Log("[窗口正文] " + name + " 宽=" + width.ToString("0")
                    + " 行数=" + lines + " 估算高=" + estimated.ToString("0"));
            }

            /// <summary>去掉富文本标签，只留可见字符 —— 估算行数要用。</summary>
            private static string StripTags(string value)
            {
                if (string.IsNullOrEmpty(value) || value.IndexOf('<') < 0)
                {
                    return value;
                }
                System.Text.StringBuilder builder = new System.Text.StringBuilder(value.Length);
                bool inside = false;
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    if (c == '<')
                    {
                        inside = true;
                    }
                    else if (c == '>')
                    {
                        inside = false;
                    }
                    else if (!inside)
                    {
                        builder.Append(c);
                    }
                }
                return builder.ToString();
            }

            /// <summary>
            /// 一次性探针：**窗口真正显示出来之后**再量一次。
            ///
            /// 建的时候量是没用的 —— 整层 `display: none`，`worldBound` 全是 0，
            /// 日志里那堆 `视口h=0.0 内容h=0.0` 就是这么来的。这里延后两帧，
            /// 等这一帧的布局跑完再读，才是用户看到的那一份数。
            /// </summary>
            private void ProbeBodyHeight()
            {
                if (scroll == null || !UiToolkitHost.VerboseOn)
                {
                    return;
                }
                scroll.schedule.Execute(delegate (TimerState state)
                {
                    VisualElement content = scroll.contentContainer;
                    VisualElement viewport = scroll.contentViewport;
                    if (content == null || viewport == null)
                    {
                        return;
                    }
                    UiToolkitHost.Log("[窗口探针] " + name
                        + " 视口h=" + viewport.worldBound.height.ToString("0.0")
                        + " 内容h=" + content.worldBound.height.ToString("0.0")
                        + " 正文h=" + (bodyLabel != null
                            ? bodyLabel.worldBound.height.ToString("0.0") : "-")
                        + " 滚动区h=" + scroll.worldBound.height.ToString("0.0")
                        + " 文字数=" + (bodyLabel != null && bodyLabel.text != null
                            ? bodyLabel.text.Length.ToString() : "-")
                        + " offset=" + scroll.scrollOffset.y.ToString("0.0"));
                }).StartingIn(120);
            }

            internal void Toggle()
            {
                if (IsOpen)
                {
                    Hide();
                }
                else
                {
                    Show();
                }
            }

            internal void Destroy()
            {
                if (layer != null)
                {
                    UiToolkitHost.SetBlocksNativeInput(name, false);
                    if (layer.parent != null)
                    {
                        layer.parent.Remove(layer);
                    }
                }
                layer = null;
                bodyLabel = null;
                scroll = null;
                manualWheel = null;
                onClose = null;
            }
        }

        // ══════════════════════════════════════════════════════════
        //  二、创建工程
        // ══════════════════════════════════════════════════════════

        /// <summary>
        /// 「这张谱还没有工程」时推开。名字给默认值（谱面文件名）可以改，
        /// 路径只读展示。**Esc / × / 取消 都算「不建」。**
        /// </summary>
        internal sealed class ProjectCreateWindow
        {
            private const string Name = "ProjectCreate";

            private VisualElement layer;
            private TextField nameField;
            private Label pathLabel;
            private Action onCancel;
            private Action onConfirm;

            internal bool Confirmed;
            internal bool Cancelled;

            internal bool IsBuilt { get { return layer != null; } }

            internal bool IsOpen
            {
                get { return layer != null && layer.style.display == DisplayStyle.Flex; }
            }

            internal bool Build(Action cancel, Action confirm)
            {
                VisualElement host = UiToolkitHost.EnsureWindowLayer();
                if (host == null)
                {
                    return false;
                }

                try
                {
                    onCancel = cancel;
                    onConfirm = confirm;

                    layer = MakeShell(host, Name, ProjectCardWidth, ProjectCardHeight,
                        delegate { Cancel(); });
                    VisualElement card = CardOf(layer, Name);

                    MakeHeader(card, "创建工程", delegate { Cancel(); });

                    Label intro = new Label(
                        "这张谱还没有工作台工程。起个名字就行 —— 布局、时间轴摆放都会存在工程目录里。");
                    intro.style.fontSize = 14f;
                    intro.style.color = UiTheme.Current.TextSecondary;
                    intro.style.whiteSpace = WhiteSpace.Normal;
                    intro.style.marginLeft = 28f;
                    intro.style.marginRight = 28f;
                    intro.style.marginTop = 12f;
                    intro.style.marginBottom = 10f;
                    card.Add(intro);

                    nameField = new TextField();
                    nameField.name = "NameField";
                    UiToolkitHost.StyleTextField(nameField);
                    nameField.style.height = 40f;
                    nameField.style.marginLeft = 28f;
                    nameField.style.marginRight = 28f;
                    nameField.style.backgroundColor = UiTheme.Current.SurfaceWell;
                    Round(nameField, 6f);
                    Border(nameField, UiTheme.Current.ModuleBorder);
                    try
                    {
                        nameField.textEdition.placeholder = "工程名";
                        nameField.textEdition.hidePlaceholderOnFocus = true;
                    }
                    catch (Exception exception)
                    {
                        UiToolkitHost.Log("创建工程弹窗占位文字打不上去：" + exception.Message);
                    }
                    // 回车 = 创建。
                    nameField.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
                    {
                        if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                        {
                            evt.StopPropagation();
                            Confirm();
                        }
                    });
                    card.Add(nameField);

                    pathLabel = new Label(string.Empty);
                    pathLabel.name = "PathLabel";
                    pathLabel.style.fontSize = 12.5f;
                    pathLabel.style.color = UiTheme.Current.TextMuted;
                    pathLabel.style.whiteSpace = WhiteSpace.Normal;
                    pathLabel.style.marginLeft = 28f;
                    pathLabel.style.marginRight = 28f;
                    pathLabel.style.marginTop = 10f;
                    card.Add(pathLabel);

                    // 按钮行贴在卡片底部，和 uGUI 版同一条 y（cardHeight - 68）。
                    VisualElement buttons = new VisualElement { name = "Buttons" };
                    buttons.style.position = Position.Absolute;
                    buttons.style.left = 0f;
                    buttons.style.right = 0f;
                    buttons.style.bottom = 28f;
                    buttons.style.height = 40f;
                    buttons.style.flexDirection = FlexDirection.Row;
                    buttons.style.justifyContent = Justify.FlexEnd;
                    buttons.style.paddingRight = 28f;
                    card.Add(buttons);

                    VisualElement create = MakeButton("创建", 100f, 40f, true, Confirm);
                    create.style.marginRight = 12f;
                    buttons.Add(create);
                    buttons.Add(MakeButton("取消", 100f, 40f, false, Cancel));

                    // **Esc 这里不接。** 工作台那边 `UpdateCore` 有一条统一的
                    // Esc 链（铅笔 → 粒子 → 菜单浮层 → 创建工程 → 保存确认 →
                    // 设置 → 说明/更新 → 关工作台），两处都处理会一帧关两次 ——
                    // 弹窗收起后那条链立刻继续往下走，把工作台一起关了。
                    layer.focusable = true;

                    UiToolkitHost.Log("创建工程弹窗（UI Toolkit）已建");
                    return true;
                }
                catch (Exception exception)
                {
                    UiToolkitHost.LogError("建创建工程弹窗失败：" + exception);
                    Destroy();
                    return false;
                }
            }

            /// <summary>推开。默认名和路径由工作台算好传进来 —— 只有它知道谱面在哪。</summary>
            internal void Show(string defaultName, string path)
            {
                if (layer == null)
                {
                    return;
                }
                Confirmed = false;
                Cancelled = false;
                if (nameField != null)
                {
                    nameField.SetValueWithoutNotify(
                        string.IsNullOrEmpty(defaultName) ? "新建工程" : defaultName);
                }
                if (pathLabel != null)
                {
                    pathLabel.text = "会建到：" + (path ?? string.Empty);
                }
                layer.style.display = DisplayStyle.Flex;
                layer.BringToFront();
                UiToolkitHost.SetBlocksNativeInput(Name, true);
                // 打开就把光标放进输入框 —— 名字大多是要改的。
                if (nameField != null)
                {
                    nameField.Focus();
                }
            }

            internal string CurrentName
            {
                get { return nameField == null ? string.Empty : (nameField.value ?? string.Empty); }
            }

            internal void Cancel()
            {
                if (!IsOpen)
                {
                    return;
                }
                Cancelled = true;
                Close();
                if (onCancel != null)
                {
                    onCancel();
                }
            }

            internal void Confirm()
            {
                if (!IsOpen)
                {
                    return;
                }
                Confirmed = true;
                Close();
                if (onConfirm != null)
                {
                    onConfirm();
                }
            }

            private void Close()
            {
                if (layer == null)
                {
                    return;
                }
                layer.style.display = DisplayStyle.None;
                UiToolkitHost.SetBlocksNativeInput(Name, false);
            }

            internal void Destroy()
            {
                if (layer != null)
                {
                    UiToolkitHost.SetBlocksNativeInput(Name, false);
                    if (layer.parent != null)
                    {
                        layer.parent.Remove(layer);
                    }
                }
                layer = null;
                nameField = null;
                pathLabel = null;
                onCancel = null;
                onConfirm = null;
            }
        }

        // ══════════════════════════════════════════════════════════
        //  三、保存确认
        // ══════════════════════════════════════════════════════════

        /// <summary>
        /// 「布局还没保存」：关工作台 / 切只读之前拦一下。
        /// 三个回答：保存（1）、不保存（2）、取消（3）。
        /// </summary>
        internal sealed class ConfirmSaveWindow
        {
            private const string Name = "ConfirmSave";

            private VisualElement layer;
            private Action<int> onAnswer;

            internal int Answer;

            internal bool IsBuilt { get { return layer != null; } }

            internal bool IsOpen
            {
                get { return layer != null && layer.style.display == DisplayStyle.Flex; }
            }

            internal bool Build(Action<int> answer)
            {
                VisualElement host = UiToolkitHost.EnsureWindowLayer();
                if (host == null)
                {
                    return false;
                }

                try
                {
                    onAnswer = answer;

                    layer = MakeShell(host, Name, ConfirmCardWidth, ConfirmCardHeight,
                        delegate { AnswerWith(3); });
                    VisualElement card = CardOf(layer, Name);

                    MakeHeader(card, "布局还没保存", delegate { AnswerWith(3); });

                    Label body = new Label(
                        "时间轴的摆放改过、还没存进工程。现在离开，这次的调整会丢。");
                    body.style.fontSize = 15f;
                    body.style.color = UiTheme.Current.TextSecondary;
                    body.style.whiteSpace = WhiteSpace.Normal;
                    body.style.marginLeft = 28f;
                    body.style.marginRight = 28f;
                    body.style.marginTop = 14f;
                    card.Add(body);

                    VisualElement buttons = new VisualElement { name = "Buttons" };
                    buttons.style.position = Position.Absolute;
                    buttons.style.left = 0f;
                    buttons.style.right = 0f;
                    buttons.style.bottom = 28f;
                    buttons.style.height = 40f;
                    buttons.style.flexDirection = FlexDirection.Row;
                    buttons.style.justifyContent = Justify.FlexEnd;
                    buttons.style.paddingRight = 28f;
                    card.Add(buttons);

                    VisualElement save = MakeButton("保存", 96f, 40f, true,
                        delegate { AnswerWith(1); });
                    save.style.marginRight = 12f;
                    buttons.Add(save);
                    // 「不保存」会丢改动 —— 走危险变体，不能和「取消」长得一样。
                    VisualElement discard = MakeButton("不保存", 96f, 40f,
                        UiButtonVariant.Danger, delegate { AnswerWith(2); });
                    discard.style.marginRight = 12f;
                    buttons.Add(discard);
                    buttons.Add(MakeButton("取消", 96f, 40f, false,
                        delegate { AnswerWith(3); }));

                    // **Esc 这里不接。** 工作台那边 `UpdateCore` 有一条统一的
                    // Esc 链（铅笔 → 粒子 → 菜单浮层 → 创建工程 → 保存确认 →
                    // 设置 → 说明/更新 → 关工作台），两处都处理会一帧关两次 ——
                    // 弹窗收起后那条链立刻继续往下走，把工作台一起关了。
                    layer.focusable = true;

                    UiToolkitHost.Log("保存确认弹窗（UI Toolkit）已建");
                    return true;
                }
                catch (Exception exception)
                {
                    UiToolkitHost.LogError("建保存确认弹窗失败：" + exception);
                    Destroy();
                    return false;
                }
            }

            internal void Show()
            {
                if (layer == null)
                {
                    return;
                }
                Answer = 0;
                layer.style.display = DisplayStyle.Flex;
                layer.BringToFront();
                UiToolkitHost.SetBlocksNativeInput(Name, true);
                layer.Focus();
            }

            internal void AnswerWith(int value)
            {
                if (!IsOpen)
                {
                    return;
                }
                Answer = value;
                layer.style.display = DisplayStyle.None;
                UiToolkitHost.SetBlocksNativeInput(Name, false);
                if (onAnswer != null)
                {
                    onAnswer(value);
                }
            }

            internal void Destroy()
            {
                if (layer != null)
                {
                    UiToolkitHost.SetBlocksNativeInput(Name, false);
                    if (layer.parent != null)
                    {
                        layer.parent.Remove(layer);
                    }
                }
                layer = null;
                onAnswer = null;
            }
        }

        // ══════════════════════════════════════════════════════════
        //  四、模式切换（顶栏那颗梯形点开的）
        // ══════════════════════════════════════════════════════════

        /// <summary>
        /// 模式选择窗。**占屏幕 70%** —— 和 uGUI 版同一个比例。
        ///
        /// 为什么不是「点一下直接切」：切回只读会顺带弹「布局存了没有」，
        /// 两个对话框叠在一起读不出因果关系。先让用户明确选一档。
        ///
        /// **打开时自己就关掉旧的确认框**（`SetEditMode(false)` 可能把它挂出来），
        /// 顺序由调用方 `ApplyModeFromWindow` 保证 —— 这里是纯 UI，不碰模式。
        /// </summary>
        internal sealed class ModeSwitchWindow
        {
            private const string Name = "ModeSwitch";
            private const float WidthRatio = 0.7f;

            private VisualElement layer;
            private Action closeCallback;

            internal bool IsBuilt { get { return layer != null; } }

            internal bool IsOpen
            {
                get { return layer != null && layer.style.display == DisplayStyle.Flex; }
            }

            /// <summary>建一次，之后每次只换两行的选中态 —— 它不像文本窗那样内容会变。</summary>
            private bool Build(Action onClose)
            {
                VisualElement host = UiToolkitHost.EnsureWindowLayer();
                if (host == null)
                {
                    return false;
                }

                try
                {
                    closeCallback = onClose;
                    float cardWidth = 1920f * WidthRatio;
                    float cardHeight = 1080f * WidthRatio;

                    layer = MakeShell(host, Name, cardWidth, cardHeight,
                        delegate { Hide(); });
                    VisualElement card = CardOf(layer, Name);

                    MakeHeader(card, "模式", delegate { Hide(); });

                    // 两行选项：只读 / 编辑。**横贯整张卡片**，点击区够大。
                    VisualElement rows = new VisualElement { name = "Rows" };
                    rows.style.paddingLeft = 32f;
                    rows.style.paddingRight = 32f;
                    rows.style.paddingTop = 16f;
                    card.Add(rows);

                    BuildRow(rows, "ReadOnly", "只读模式", "只看不改，块拖不动、参数改不了",
                        false, delegate { Choose(false); });
                    BuildRow(rows, "EditMode", "编辑模式", "可以拖块、改参数、存工程",
                        true, delegate { Choose(true); });

                    // 记下两行，开窗时按当前模式刷高亮。
                    readOnlyRow = rows.Q<VisualElement>("ReadOnlyRow");
                    editRow = rows.Q<VisualElement>("EditModeRow");

                    UiToolkitHost.Log("模式切换窗（UI Toolkit）已建");
                    return true;
                }
                catch (Exception exception)
                {
                    UiToolkitHost.LogError("建模式切换窗失败：" + exception);
                    Destroy();
                    return false;
                }
            }

            private VisualElement readOnlyRow;
            private VisualElement editRow;

            /// <summary>弹窗里的一档。当前选中的那档左边一条蓝色竖条 + 亮一档的底。</summary>
            private static void BuildRow(VisualElement parent, string name,
                string title, string subtitle, bool editChoice, Action onClick)
            {
                VisualElement row = new VisualElement { name = name + "Row" };
                row.style.height = 64f;
                row.style.flexShrink = 0f;
                row.style.marginBottom = 12f;
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingLeft = 24f;
                Round(row, 8f);
                row.pickingMode = PickingMode.Position;
                parent.Add(row);

                // 左边那条竖条：当前那一档才有 —— 不用颜色也能读出来是哪一个。
                VisualElement mark = new VisualElement { name = name + "Mark" };
                mark.style.position = Position.Absolute;
                mark.style.left = 0f;
                mark.style.top = 0f;
                mark.style.bottom = 0f;
                mark.style.width = 4f;
                mark.style.backgroundColor = ModeColor();
                mark.style.display = DisplayStyle.None;
                mark.pickingMode = PickingMode.Ignore;
                row.Add(mark);

                VisualElement texts = new VisualElement();
                texts.style.flexGrow = 1f;
                texts.style.flexDirection = FlexDirection.Column;
                texts.style.justifyContent = Justify.Center;
                row.Add(texts);

                Label titleLabel = new Label(title);
                titleLabel.name = name + "Title";
                titleLabel.style.fontSize = UiType.BodyLg;
                titleLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
                titleLabel.style.whiteSpace = WhiteSpace.NoWrap;
                titleLabel.pickingMode = PickingMode.Ignore;
                texts.Add(titleLabel);

                Label subLabel = new Label(subtitle);
                subLabel.style.fontSize = UiType.Body;
                subLabel.style.color = UiTheme.Current.TextMuted;
                subLabel.style.whiteSpace = WhiteSpace.NoWrap;
                subLabel.pickingMode = PickingMode.Ignore;
                texts.Add(subLabel);

                row.RegisterCallback<MouseEnterEvent>(delegate
                {
                    if (row.userData == null)
                    {
                        row.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
                    }
                });
                row.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    if (row.userData == null)
                    {
                        row.style.backgroundColor = new Color(1f, 1f, 1f, 0.03f);
                    }
                });
                row.RegisterCallback<MouseDownEvent>(delegate { onClick(); });

                // `userData` 留空 = 未选中；由 `SetCurrent` 打标记。
                row.style.backgroundColor = new Color(1f, 1f, 1f, 0.03f);
            }

            /// <summary>把某一档标成「当前」。另一档恢复常态。</summary>
            private static void SetCurrent(VisualElement row, bool current)
            {
                if (row == null)
                {
                    return;
                }
                row.userData = current ? (object)true : null;
                row.style.backgroundColor = new Color(1f, 1f, 1f, current ? 0.10f : 0.03f);

                VisualElement mark = row.Q<VisualElement>();
                // 子元素顺序是 [mark, texts]，mark 永远是第一个。
                VisualElement first = null;
                if (row.childCount > 0)
                {
                    first = row[0];
                }
                if (first != null && first.name != null && first.name.EndsWith("Mark"))
                {
                    first.style.display = current ? DisplayStyle.Flex : DisplayStyle.None;
                }

                Label title = row.Q<Label>();
                if (title != null)
                {
                    title.style.color = current
                        ? ModeColor() : UiTheme.Current.TextPrimary;
                }
            }

            private static Color ModeColor()
            {
                // 和顶栏那颗梯形同一个蓝（用户 2026-11-07 指定）。
                return UiPrimitives.Hex("38BDF8");
            }

            /// <summary>开窗。`edit` 决定哪一档高亮 —— 调用方把当前模式传进来。</summary>
            internal void Show(bool edit, Action onClose)
            {
                if (!IsBuilt && !Build(onClose))
                {
                    return;
                }
                closeCallback = onClose;
                SetCurrent(readOnlyRow, !edit);
                SetCurrent(editRow, edit);
                layer.style.display = DisplayStyle.Flex;
                layer.BringToFront();
                UiToolkitHost.SetBlocksNativeInput(Name, true);
                layer.Focus();
            }

            private void Choose(bool edit)
            {
                // **先关窗再切。** `SetEditMode(false)` 可能弹「布局还没存」，
                // 那个框要压在空画面上，不能和模式窗叠在一起。
                Hide();
                if (chooseCallback != null)
                {
                    chooseCallback(edit);
                }
            }

            private Action<bool> chooseCallback;

            /// <summary>点某一档之后干什么。由工作台在开窗时塞进来。</summary>
            internal void SetChooseCallback(Action<bool> callback)
            {
                chooseCallback = callback;
            }

            private void Hide()
            {
                if (layer == null)
                {
                    return;
                }
                layer.style.display = DisplayStyle.None;
                UiToolkitHost.SetBlocksNativeInput(Name, false);
                if (closeCallback != null)
                {
                    closeCallback();
                }
            }

            internal void Close()
            {
                Hide();
            }

            internal void Destroy()
            {
                if (layer != null)
                {
                    UiToolkitHost.SetBlocksNativeInput(Name, false);
                    if (layer.parent != null)
                    {
                        layer.parent.Remove(layer);
                    }
                }
                layer = null;
                readOnlyRow = null;
                editRow = null;
                closeCallback = null;
                chooseCallback = null;
            }
        }

        // ── 小工具 ──────────────────────────────────────────────

        private static void Round(VisualElement element, float radius)
        {
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }

        private static void Border(VisualElement element, Color color)
        {
            element.style.borderLeftWidth = 1f;
            element.style.borderRightWidth = 1f;
            element.style.borderTopWidth = 1f;
            element.style.borderBottomWidth = 1f;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
        }

        /// <summary>
        /// 宿主被拆掉时统一收口。
        ///
        /// 三扇窗的实例由 EditorStudioOverlay 持有、那边自己会拆；
        /// 这里清掉的是宿主层面的输入阻断记账，否则下次开界面时
        /// uGUI 的射线会一直关着（点什么都不灵）。
        /// </summary>
        internal static void Shutdown()
        {
            UiToolkitHost.SetBlocksNativeInput("ProjectCreate", false);
            UiToolkitHost.SetBlocksNativeInput("ConfirmSave", false);
            UiToolkitHost.SetBlocksNativeInput("Help", false);
            UiToolkitHost.SetBlocksNativeInput("VersionNotes", false);
        }
    }
}
