using System;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 调色盘弹层（UI Toolkit 版）。
    ///
    /// 照着 uGUI 版 <see cref="EditorColorPicker"/> 做：**饱和/明度方块 + 色相条 +
    /// 透明度条 + HEX + RGBA 四格**。那个是 `MonoBehaviour`，自己
    /// `AddComponent&lt;RawImage&gt;()` / `AddComponent&lt;TMP_InputField&gt;()` 建 uGUI 子节点，
    /// 是 uGUI 画布里的东西 —— **挂不进 UI Toolkit 层**（两套渲染，不是父子关系
    /// 能解决的）。所以这一份是重写的，色彩模型和交互决策照搬，画法全换。
    ///
    /// 几条照搬过来的决策，别自己发明：
    ///
    /// 1. **以 HSV 为主状态**，RGB / HEX 只是它的几种写法。
    /// 2. **拖动只预览、松手才写。** `onPreview` 只染料块，`onCommit` 才落数据。
    ///    每帧都写的话，参数栏那边每帧要重跑一次装饰物 Setup 和求值器 ——
    ///    那才是拖动卡顿的来源。
    /// 3. **SV 方块那张贴图只由色相决定**，色相没变就不重建。
    ///    118² 个像素每个算一次 HSVToRGB，是 uGUI 版当年拖动卡顿的主因。
    /// 4. **灰阶时保留原色相。** `RGBToHSV` 对灰给不出色相，直接采用会把色相条
    ///    打回最左 —— 作者把明度拖到 0 只是想变暗，不该顺手丢掉色相。
    /// 5. **`Color.HSVToRGB` 返回的 alpha 恒为 1**，覆盖时得自己护住原 alpha。
    /// 6. 透明度条和几个输入框**按 ~0.06 秒节流刷新，而且要带尾**。
    ///
    /// **打开时必须 `UiToolkitHost.SetBlocksNativeInput(true)`，关时恢复 false** ——
    /// UI Toolkit 和 uGUI 是两条独立的输入链，不关会点穿到下面的工作台按钮上。
    /// 这一步在 <see cref="Open"/> / <see cref="Close"/> 里做了，调用方不用管。
    /// </summary>
    internal sealed class UiToolkitColorPopup
    {
        // ── 尺寸（全部照 uGUI 版那套数字）────────────────────────────

        internal const float SquareSize = 118f;
        private const float BarHeight = 14f;
        private const float FieldHeight = 22f;
        private const float Gap = 6f;
        private const float ChannelLabelWidth = 16f;
        private const float ChannelBoxWidth = 36f;
        private const float ResetButtonHeight = 22f;

        /// <summary>盘面宽高。调用方按这个摆弹层。</summary>
        internal const float BodyWidth = 180f;

        /// <summary>
        /// 盘面高度。`const` 表达不了算式，所以是 `static readonly` ——
        /// 但它只在建面板时读一次，等价于常量。
        /// </summary>
        internal static readonly float BodyHeight =
            FieldHeight + Gap + SquareSize + Gap + BarHeight + Gap + BarHeight
            + Gap + ResetButtonHeight;

        private const float SquareTop = FieldHeight + Gap;
        private const float HueTop = SquareTop + SquareSize + Gap;
        private const float AlphaTop = HueTop + BarHeight + Gap;
        private const float ResetTop = AlphaTop + BarHeight + Gap;
        private const float ChannelLeft = SquareSize + 8f;

        /// <summary>透明度条和输入框的最小刷新间隔（秒）。见 <see cref="FlushSecondaryDisplays"/>。</summary>
        private const float SecondaryInterval = 0.06f;

        // ── 元素 ──────────────────────────────────────────────────

        private VisualElement layer;
        private VisualElement blocker;
        private VisualElement body;
        private VisualElement square;
        private VisualElement alphaChecker;
        private VisualElement alphaBar;
        private VisualElement svMarker;
        private VisualElement hueMarker;
        private VisualElement alphaMarker;
        private VisualElement previewSwatch;
        private TextField hexField;
        private TextField[] channels;
        private Label resetButton;

        // ── 贴图 ──────────────────────────────────────────────────

        private Texture2D svTexture;
        /// <summary>方块贴图是按哪个色相画的。NaN = 还没画过。见 <see cref="RefreshSvTexture"/>。</summary>
        private float svTextureHue = float.NaN;
        private Texture2D alphaTexture;

        /// <summary>色相条那张贴图全场只有一张，不随颜色变，所以按静态缓着。</summary>
        private static Texture2D sharedHueTexture;

        // ── 状态 ──────────────────────────────────────────────────

        /// <summary>当前颜色。它由 hue/sat/val/alpha 推出来，反过来只有输入框会直接写它。</summary>
        private Color color = Color.white;
        private float hue;
        private float sat;
        private float val;

        private Action<Color> onPreview;
        private Action<Color> onCommit;
        private Action onReset;
        private Action onClose;

        /// <summary>
        /// 输入屏蔽记账用的 owner。null = 走裸版（"default"），
        /// 由调用方决定要不要独立记一笔。见 <see cref="Open(VisualElement,float,float,Color,Action{Color},Action{Color},Action,string)"/>。
        /// </summary>
        private string blockingOwner;

        /// <summary>回填控件时置位：免得「改控件 → 又触发一次回调」绕成环。</summary>
        private bool syncing;

        private float nextSecondaryUpdate;
        private bool secondaryDirty;

        /// <summary>弹层开着没有。关掉之后是 null，调用方据此决定要不要重开。</summary>
        internal bool IsOpen
        {
            get { return body != null; }
        }

        // ── 开关 ──────────────────────────────────────────────────

        /// <summary>
        /// 打开（或重开）弹层。
        ///
        /// `left` / `top` 是相对 `layer` 左上角的坐标 —— `PanelSettings` 已按
        /// 1920×1080 缩放，和 uGUI 那套设计尺寸是同一套数字，能直接对照。
        /// </summary>
        internal void Open(VisualElement host, float left, float top, Color initial,
            Action<Color> previewCallback, Action<Color> commitCallback, Action closeCallback)
        {
            Open(host, left, top, initial, previewCallback, commitCallback, closeCallback, null, null);
        }

        /// <summary>
        /// 带输入屏蔽 owner 的版本。
        ///
        /// **什么时候要传**：调用方自己也占着输入屏蔽的时候（设置窗口就是
        /// 这样，它用 "default" 占着）。裸版会往 "default" 上再加一次，
        /// 关盘时减掉一次 —— 两个浮层叠在一起时后关的那个把前一个还开着的
        /// 射线一起恢复，点穿就回来了。给盘一个自己的 owner，两边各记各的账。
        /// </summary>
        internal void Open(VisualElement host, float left, float top, Color initial,
            Action<Color> previewCallback, Action<Color> commitCallback, Action closeCallback,
            string inputOwner)
        {
            Open(host, left, top, initial, previewCallback, commitCallback, closeCallback, inputOwner,
                null);
        }

        /// <summary>
        /// 完整版：多一个「恢复默认」回调。
        ///
        /// **为什么这个按钮必须长在盘面上**：覆盖表现在能存整色（色相+饱和+明度），
        /// 一个类型被覆盖之后就没有任何界面入口能把它退回默认 —— 设置窗口那边的
        /// 「恢复默认配色」是整表清空，为了一条覆盖把别人的调整一起删掉不合理。
        /// resetCallback 为 null 时不画这个按钮（其它调用方不需要）。
        /// </summary>
        internal void Open(VisualElement host, float left, float top, Color initial,
            Action<Color> previewCallback, Action<Color> commitCallback, Action closeCallback,
            string inputOwner, Action resetCallback)
        {
            Close();
            onReset = resetCallback;
            blockingOwner = string.IsNullOrEmpty(inputOwner) ? null : inputOwner;

            if (host == null)
            {
                return;
            }

            layer = host;
            onPreview = previewCallback;
            onCommit = commitCallback;
            onClose = closeCallback;

            // **先把 uGUI 的射线关掉。** 两套输入链互不知情，不关的话
            // 在盘面上拖动会同时点到底下的工作台按钮（技能里有这条）。
            // 有独立 owner 就用自己的，没有才走裸版（"default"）。
            if (blockingOwner == null)
            {
                UiToolkitHost.SetBlocksNativeInput(true);
            }
            else
            {
                UiToolkitHost.SetBlocksNativeInput(blockingOwner, true);
            }

            // 遮罩：接住「点在盘面外面」这一下，用来收起。
            // 几乎全透明 —— 它只需要接住指针，不需要被看见。
            blocker = new VisualElement();
            blocker.style.position = Position.Absolute;
            blocker.style.left = 0f;
            blocker.style.right = 0f;
            blocker.style.top = 0f;
            blocker.style.bottom = 0f;
            blocker.style.backgroundColor = new Color(0f, 0f, 0f, 0.001f);
            layer.Add(blocker);

            // **只有点在遮罩自己身上才关。** 盘面里冒泡上来的不该关。
            blocker.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.target == blocker)
                {
                    RequestClose();
                }
            });

            body = new VisualElement();
            body.style.position = Position.Absolute;
            body.style.left = left;
            body.style.top = top;
            body.style.width = BodyWidth;
            body.style.height = BodyHeight;
            // 调色盘是浮层：实底 + 描边，才分得清它和背后的参数栏。
            body.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            body.style.paddingLeft = 0f;
            body.style.paddingTop = 0f;
            Round(body, 6f);
            Border(body, UiTheme.Current.ModuleBorder);
            // 盘面自己的点击不再往外冒，免得被遮罩当成「点空白」。
            body.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
            });
            // Esc 收起。焦点默认给盘面自己，这样一打开就能按 Esc ——
            // 点进某个输入框之后，KeyDown 会先从输入框冒泡上来，照样命中。
            body.focusable = true;
            body.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    evt.StopPropagation();
                    RequestClose();
                }
            });
            blocker.Add(body);

            BuildSquare();
            BuildBars();
            BuildMarkers();
            BuildFields();
            BuildResetButton();

            // 节流刷新用一个 16 毫秒的定时器推：`Every` 会一直跑，
            // 元素销毁时自动停（定时器绑在元素上）。
            body.schedule.Execute(delegate (TimerState state)
            {
                FlushSecondaryDisplays();
            }).Every(16);

            SetColor(initial, false);

            body.Focus();
        }

        /// <summary>外部要求收起（点外面、按 Esc）。走回调，由调用方决定要不要重建参数栏。</summary>
        private void RequestClose()
        {
            Action callback = onClose;
            Close();
            if (callback != null)
            {
                callback();
            }
        }

        internal void Close()
        {
            bool wasOpen = body != null;
            if (blocker != null && blocker.parent != null)
            {
                blocker.parent.Remove(blocker);
            }
            blocker = null;
            body = null;
            layer = null;
            square = null;
            alphaChecker = null;
            alphaBar = null;
            svMarker = null;
            hueMarker = null;
            alphaMarker = null;
            previewSwatch = null;
            resetButton = null;
            hexField = null;
            channels = null;
            onPreview = null;
            onCommit = null;
            onReset = null;
            // **`onClose` 不在这里清。** `RequestClose` 先取出回调再调 Close，
            // 就是为了让它活到这一句之后；提前清掉会让收起变成静默的。
            onClose = null;

            DestroyTexture(ref svTexture);
            DestroyTexture(ref alphaTexture);
            svTextureHue = float.NaN;
            secondaryDirty = false;
            nextSecondaryUpdate = 0f;
            syncing = false;

            if (wasOpen)
            {
                if (blockingOwner == null)
                {
                    UiToolkitHost.SetBlocksNativeInput(false);
                }
                else
                {
                    UiToolkitHost.SetBlocksNativeInput(blockingOwner, false);
                }
            }
            blockingOwner = null;
        }

        /// <summary>外部塞一个颜色进来（数据被别处改了时）。</summary>
        internal void SetColor(Color next)
        {
            SetColor(next, false);
        }

        /// <summary>外部塞一个颜色进来（打开时用，或输入框改完回填）。</summary>
        private void SetColor(Color next, bool notify)
        {
            float h;
            float s;
            float v;
            Color.RGBToHSV(next, out h, out s, out v);

            // 灰阶（含纯黑纯白）时 RGBToHSV 给不出色相，会把色相条打回最左。
            // 这种时候**保留原来的色相**：作者把明度拖到 0 只是想变暗，
            // 不该顺手把色相一起丢掉 —— 再拖回亮处颜色就变了。
            if (s > 0.0001f)
            {
                hue = h;
            }
            sat = s;
            val = v;
            color = next;
            // 清掉节流窗口：外部塞进来的颜色要**立刻**全刷 ——
            // 作者刚打完一个十六进制，色条和那几个框必须马上是对的。
            nextSecondaryUpdate = 0f;
            PushColor(notify);
        }

        // ── 搭 ────────────────────────────────────────────────────

        private void BuildSquare()
        {
            square = NewChild(body, "SatVal", 0f, SquareTop, SquareSize, SquareSize);
            square.style.overflow = Overflow.Hidden;
            // 按下 → 抓住指针；拖动 → 改饱和度/明度；抬起 → 松手提交。
            AddDrag(square, delegate (Vector2 local)
            {
                sat = Mathf.Clamp01(local.x / SquareSize);
                val = Mathf.Clamp01(1f - local.y / SquareSize);
                Push(false);
            });
        }

        private void BuildBars()
        {
            // **两条色带都是横的，摆在方块下面。**
            //
            // 原版就是这个排法，而且它同时定死了拖动的映射：横条上
            // 「拖动的方向」和「取值的方向」都是 x，`localPosition.x` 才成立。
            // 竖着摆的话 x 落到条子的**十几像素宽度**上，拖长度方向几乎不动 ——
            // 那就是「不跟手」。
            VisualElement hueBar = NewChild(body, "Hue", 0f, HueTop, BodyWidth, BarHeight);
            hueBar.style.backgroundImage = Background.FromTexture2D(HueTexture());
            AddDrag(hueBar, delegate (Vector2 local)
            {
                hue = Mathf.Clamp01(local.x / BodyWidth);
                Push(false);
            });

            // 透明度条底下先垫一层棋盘：不垫的话「透明」和「深色」在这条上
            // 分不出来，半透明的颜色看着就是一块脏色。
            alphaChecker = NewChild(body, "AlphaChecker", 0f, AlphaTop, BodyWidth, BarHeight);
            alphaChecker.pickingMode = PickingMode.Ignore;
            alphaChecker.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                DrawCheckerboard(mgc.painter2D, BodyWidth, BarHeight);
            };

            alphaBar = NewChild(body, "Alpha", 0f, AlphaTop, BodyWidth, BarHeight);
            AddDrag(alphaBar, delegate (Vector2 local)
            {
                color.a = Mathf.Clamp01(local.x / BodyWidth);
                Push(false);
            });
        }

        /// <summary>
        /// 透明度条底下那张棋盘。
        ///
        /// 用 `Painter2D` 画格子而不是贴图：一块 180×14 的小条，
        /// 贴图得自己管 tiling 和销毁，画格子就是二十来个矩形。
        /// </summary>
        private static void DrawCheckerboard(Painter2D painter, float width, float height)
        {
            const float cell = 7f;
            painter.fillColor = new Color(1f, 1f, 1f, 0.18f);
            int cols = Mathf.CeilToInt(width / cell);
            int rows = Mathf.CeilToInt(height / cell);
            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    if (((row + col) & 1) == 0)
                    {
                        continue;
                    }
                    float x = col * cell;
                    float y = row * cell;
                    float w = Mathf.Min(cell, width - x);
                    float h = Mathf.Min(cell, height - y);
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(x, y));
                    painter.LineTo(new Vector2(x + w, y));
                    painter.LineTo(new Vector2(x + w, y + h));
                    painter.LineTo(new Vector2(x, y + h));
                    painter.ClosePath();
                    painter.Fill();
                }
            }
        }

        private void BuildMarkers()
        {
            // 方块上的环：位置是 (饱和度, 明度)，y 从上往下所以要翻。
            svMarker = NewChild(body, "SatValMarker", 0f, 0f, 10f, 10f);
            svMarker.pickingMode = PickingMode.Ignore;
            svMarker.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                Painter2D painter = mgc.painter2D;
                painter.strokeColor = Color.white;
                painter.lineWidth = 2f;
                painter.BeginPath();
                painter.Arc(new Vector2(5f, 5f), 4f,
                    Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Stroke();
                // 环心再垫一圈深色描边，浅色底上才看得见（uGUI 版是白色精灵，
                // 压在浅色方块顶部时其实也是糊的，这里补一手）。
                painter.strokeColor = new Color(0f, 0f, 0f, 0.45f);
                painter.lineWidth = 1f;
                painter.BeginPath();
                painter.Arc(new Vector2(5f, 5f), 5f,
                    Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Stroke();
            };

            hueMarker = MakeBarMarker("HueMarker");
            alphaMarker = MakeBarMarker("AlphaMarker");
        }

        /// <summary>色条上的指示线是**竖**的：细高一条，横着跟着取值走。</summary>
        private VisualElement MakeBarMarker(string name)
        {
            VisualElement marker = NewChild(body, name, 0f, 0f, 4f, BarHeight + 4f);
            marker.pickingMode = PickingMode.Ignore;
            marker.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                Painter2D painter = mgc.painter2D;
                painter.strokeColor = Color.white;
                painter.lineWidth = 2f;
                painter.BeginPath();
                painter.MoveTo(new Vector2(2f, 0f));
                painter.LineTo(new Vector2(2f, BarHeight + 4f));
                painter.Stroke();
            };
            return marker;
        }

        private void BuildFields()
        {
            const float swatchSize = 22f;
            hexField = MakeField(body, "Hex", 0f, 0f, BodyWidth - swatchSize - 6f, false);
            hexField.style.fontSize = 12f;
            hexField.RegisterCallback<FocusOutEvent>(delegate
            {
                if (syncing)
                {
                    return;
                }
                Color parsed;
                if (EditorPropertyPanel.TryParseHex(hexField.value, out parsed))
                {
                    SetColor(parsed, true);
                }
                else
                {
                    // 打错了就把真值写回去，别留一个非法字符串在框里。
                    syncing = true;
                    hexField.SetValueWithoutNotify(EditorPropertyPanel.ColorToHex(color));
                    syncing = false;
                }
            });

            // 盘里自己也要有一块预览。它是**唯一**每帧跟着拖动的那个可见反馈 ——
            // 画面要等松手才变，没有它拖的时候就没有参照。
            previewSwatch = NewChild(body, "Preview", BodyWidth - swatchSize, 0f,
                swatchSize, swatchSize);
            previewSwatch.pickingMode = PickingMode.Ignore;
            Round(previewSwatch, 4f);
            Border(previewSwatch, UiTheme.Current.ModuleBorder);

            // R/G/B/A 竖排在方块右边，**字母在左、数字框在右** —— 原版就是这个
            // 排法。横排成一溜、没有字母的话，光看四个数字分不清谁是谁。
            string[] names = { "R", "G", "B", "A" };
            channels = new TextField[names.Length];
            float rowStep = (SquareSize - FieldHeight) / (names.Length - 1);
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                float y = SquareTop + i * rowStep;

                Label label = new Label(names[i]);
                label.style.position = Position.Absolute;
                label.style.left = ChannelLeft;
                label.style.top = y + 3f;
                label.style.width = ChannelLabelWidth;
                label.style.height = FieldHeight;
                label.style.fontSize = 11f;
                label.style.color = UiTheme.Current.TextSecondary;
                label.pickingMode = PickingMode.Ignore;
                body.Add(label);

                TextField field = MakeField(body, names[i],
                    ChannelLeft + ChannelLabelWidth, y, ChannelBoxWidth, true);
                field.style.fontSize = 11f;
                field.RegisterCallback<FocusOutEvent>(delegate
                {
                    if (syncing)
                    {
                        return;
                    }
                    int parsed;
                    if (!int.TryParse(field.value, out parsed))
                    {
                        WriteFields();
                        return;
                    }
                    Color next = color;
                    next[index] = Mathf.Clamp01(parsed / 255f);
                    SetColor(next, true);
                });
                channels[i] = field;
            }
        }

        /// <summary>
        /// 一个绝对定位的输入框。
        ///
        /// **坐标一律用 `left` / `top` 手摆**，不用 flex —— 这套盘面是照像素
        /// 复刻 uGUI 版的（118 / 14 / 180 都是量出来的），交给 flex 反而会漂。
        /// </summary>
        private TextField MakeField(VisualElement parent, string name, float x, float y,
            float width, bool narrow)
        {
            TextField field = new TextField();
            field.name = name;
            field.style.position = Position.Absolute;
            field.style.left = x;
            field.style.top = y;
            field.style.width = width;
            UiToolkitHost.StyleTextField(field);
            field.style.height = FieldHeight;
            if (narrow)
            {
                field.style.paddingLeft = 4f;
                field.style.paddingRight = 2f;
            }
            parent.Add(field);
            return field;
        }

        private static VisualElement NewChild(VisualElement parent, string name,
            float x, float y, float width, float height)
        {
            VisualElement child = new VisualElement { name = name };
            child.style.position = Position.Absolute;
            child.style.left = x;
            child.style.top = y;
            child.style.width = width;
            child.style.height = height;
            parent.Add(child);
            return child;
        }

        // ── 拖动 ──────────────────────────────────────────────────

        /// <summary>
        /// 给一块区域接上「按下 → 拖动 → 松手」。
        ///
        /// **必须抓指针。** 不抓的话指针一移出这块区域就收不到 `PointerMove`，
        /// 拖着拖着就断线（尤其是拖到色条两端的时候）。
        /// `PointerCaptureHelper.CapturePointer` 是 `IEventHandler` 上的
        /// **public 扩展方法**（反编译确认过），所以直接 `element.CapturePointer(id)`。
        ///
        /// 松手才提交：`Commit()` 走 <see cref="ReportCommit"/>，
        /// 拖动途中只走 `onPreview`。
        /// </summary>
        private void AddDrag(VisualElement area, Action<Vector2> onGrab)
        {
            int activePointer = -1;

            area.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                activePointer = evt.pointerId;
                area.CapturePointer(evt.pointerId);
                onGrab(evt.localPosition);
                evt.StopPropagation();
            });

            area.RegisterCallback<PointerMoveEvent>(delegate (PointerMoveEvent evt)
            {
                if (activePointer != evt.pointerId)
                {
                    return;
                }
                onGrab(evt.localPosition);
                evt.StopPropagation();
            });

            EventCallback<PointerUpEvent> release = delegate (PointerUpEvent evt)
            {
                if (activePointer != evt.pointerId)
                {
                    return;
                }
                activePointer = -1;
                if (area.HasPointerCapture(evt.pointerId))
                {
                    area.ReleasePointer(evt.pointerId);
                }
                // 松手这一下要**先补掉节流窗口里还没刷出去的那一次**，
                // 否则数字框停在上一个值上（色条对了、框不对）。
                nextSecondaryUpdate = 0f;
                FlushSecondaryDisplays();
                ReportCommit();
                evt.StopPropagation();
            };
            area.RegisterCallback(release);
        }

        // ── 颜色 ──────────────────────────────────────────────────

        private void Push(bool commit)
        {
            // **alpha 要自己护住。** `Color.HSVToRGB` 返回的 Color alpha 恒为 1，
            // 而这里每次都是整个覆盖 —— 不护的话，拖透明度条设进去的值会被
            // 这一行当场抹回 1（条子和指示线都不动，看着就是「拉不动」），
            // 而且设好透明度再去拖方块或色相条，透明度同样会被冲掉。
            float alpha = color.a;
            color = Color.HSVToRGB(hue, sat, val, false);
            color.a = alpha;
            PushColor(commit);
        }

        /// <summary>松手 / 输入框改完：把定下来的颜色报出去。拖动途中不报。</summary>
        private void ReportCommit()
        {
            if (onCommit != null)
            {
                onCommit(color);
            }
        }

        private void PushColor(bool commit)
        {
            RefreshSvTexture();
            RefreshAlphaTexture();
            LayoutMarkers();
            UpdateSecondaryDisplays();

            // 每帧都要：调用方那边只是把**色块**染一下色，一个元素的背景色，
            // 便宜；而盘面可能把那一行盖住，不给这个反馈就没处看颜色了。
            if (previewSwatch != null)
            {
                previewSwatch.style.backgroundColor = color;
            }
            if (onPreview != null)
            {
                onPreview(color);
            }

            if (commit)
            {
                ReportCommit();
            }
        }

        /// <summary>
        /// 透明度条和那几个输入框**按节流刷新**。
        ///
        /// 这几样每次都要重做一遍：透明度条是一次贴图上传，四个数字框是
        /// 四次文本重建。拖动时每秒会来六十次，而肉眼分不出 16 次和 60 次的差别。
        ///
        /// 色块和三个指示标记**不节流** —— 那只是几个矩形的位置和颜色，
        /// 便宜，而且拖起来跟手才像在调色。
        /// </summary>
        private void UpdateSecondaryDisplays()
        {
            secondaryDirty = true;
            FlushSecondaryDisplays();
        }

        /// <summary>
        /// 节流的执行端。**必须带尾**：定时器每 16 毫秒来一次，
        /// 窗口一过就把积压的那次刷出去。少了这一手，松手后最后那一点变化会
        /// 停在半路（色条对了，数字框还是上一个值）。
        /// </summary>
        private void FlushSecondaryDisplays()
        {
            if (!secondaryDirty)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (now < nextSecondaryUpdate)
            {
                return;
            }
            secondaryDirty = false;
            nextSecondaryUpdate = now + SecondaryInterval;
            WriteFields();
        }

        private void RefreshSvTexture()
        {
            // **方块那张贴图只由色相决定。**
            //
            // 拖饱和度/明度时它一个字都不用改 —— uGUI 版原来每帧无条件重建
            // （118² ≈ 1.4 万个像素、每个像素一次 HSVToRGB），那是拖动卡顿的
            // 主要来源之一。这里比一下色相，没变就直接返回。
            if (svTexture != null && Mathf.Abs(svTextureHue - hue) < 0.0005f)
            {
                return;
            }
            svTextureHue = hue;

            // 64 而不是 118：这是一块**平滑**渐变，双线性放大之后肉眼分不出来，
            // 而像素数只有三分之一不到。
            const int size = 64;
            if (svTexture == null)
            {
                svTexture = NewTexture(size, size);
            }

            // 贴图第 0 行在**下**边，UI Toolkit 的贴图 v=0 也对应纹理底部，
            // 所以元素底部 = 低明度、顶部 = 高明度，y 直接就是明度、x 直接就是
            // 饱和度，不用翻。和 uGUI 版（`RawImage` 的 uv(0,0) 在左下）一致。
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1);
                for (int x = 0; x < size; x++)
                {
                    float s = x / (float)(size - 1);
                    pixels[y * size + x] = Color.HSVToRGB(hue, s, v, false);
                }
            }
            svTexture.SetPixels32(pixels);
            svTexture.Apply(false);
            // 贴图内容换了要重新指一次：`Apply` 不一定会让已经生成过的
            // 背景网格重画。
            square.style.backgroundImage = Background.FromTexture2D(svTexture);
            square.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
        }

        private void RefreshAlphaTexture()
        {
            if (alphaBar == null)
            {
                return;
            }
            if (alphaTexture == null)
            {
                alphaTexture = NewTexture(2, 1);
                alphaTexture.wrapMode = TextureWrapMode.Clamp;
            }

            Color low = color;
            low.a = 0f;
            Color high = color;
            high.a = 1f;
            alphaTexture.SetPixels(new[] { low, high });
            alphaTexture.Apply(false);
            alphaBar.style.backgroundImage = Background.FromTexture2D(alphaTexture);
        }

        private void LayoutMarkers()
        {
            // 方块上的环：位置就是 (饱和度, 明度)，y 从上往下所以要翻。
            //
            // **要加上 SquareTop。** 环的父节点是 body，而方块在 body 里是从
            // SquareTop 处开始的 —— 漏掉它环就永远偏高那一截，看着像
            // 「跟鼠标差一点」（uGUI 版踩过同一个坑）。
            float x = Mathf.Clamp01(sat) * SquareSize;
            float y = SquareTop + (1f - Mathf.Clamp01(val)) * SquareSize;
            Place(svMarker, x - 5f, y - 5f, 10f, 10f);

            float hueX = Mathf.Clamp01(hue) * BodyWidth;
            Place(hueMarker, hueX - 2f, HueTop - 2f, 4f, BarHeight + 4f);

            float alphaX = Mathf.Clamp01(color.a) * BodyWidth;
            Place(alphaMarker, alphaX - 2f, AlphaTop - 2f, 4f, BarHeight + 4f);
        }

        private void Place(VisualElement element, float x, float y, float width, float height)
        {
            if (element == null)
            {
                return;
            }
            element.style.left = x;
            element.style.top = y;
            element.style.width = width;
            element.style.height = height;
        }

        private void WriteFields()
        {
            if (hexField == null || channels == null)
            {
                return;
            }
            syncing = true;
            try
            {
                hexField.SetValueWithoutNotify(EditorPropertyPanel.ColorToHex(color));
                for (int i = 0; i < channels.Length; i++)
                {
                    channels[i].SetValueWithoutNotify(
                        Mathf.RoundToInt(Mathf.Clamp01(color[i]) * 255f).ToString());
                }
            }
            finally
            {
                syncing = false;
            }
        }

        // ── 资源 ──────────────────────────────────────────────────

        private static Texture2D NewTexture(int width, int height)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.hideFlags = HideFlags.HideAndDontSave;
            return texture;
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(texture);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
            texture = null;
        }

        /// <summary>
        /// 色相条那张贴图：全场只有一张，不随颜色变，所以按静态缓着。
        /// **不销毁** —— 销毁它会让之后开出来的盘拿到一张已经没了的贴图。
        /// </summary>
        private static Texture2D HueTexture()
        {
            if (sharedHueTexture != null)
            {
                return sharedHueTexture;
            }

            const int steps = 128;
            sharedHueTexture = NewTexture(steps, 1);
            Color[] pixels = new Color[steps];
            for (int i = 0; i < steps; i++)
            {
                pixels[i] = Color.HSVToRGB(i / (float)(steps - 1), 1f, 1f, false);
            }
            sharedHueTexture.SetPixels(pixels);
            sharedHueTexture.Apply(false);
            return sharedHueTexture;
        }

        /// <summary>
        /// 卸载 / 切场景时清静态缓存。
        /// **不清的话下次开出来的盘会拿到已销毁的贴图**，画面上就是一条黑条
        /// （`UnityEngine.Object` 的假 null 语义让 `!= null` 也判不出来）。
        /// </summary>
        internal static void Shutdown()
        {
            if (sharedHueTexture != null)
            {
                UnityEngine.Object.Destroy(sharedHueTexture);
                sharedHueTexture = null;
            }
        }

        /// <summary>
        /// 盘面底部的「恢复默认」按钮。
        ///
        /// **不做成默认 `Button`**：游戏里没有 UI Toolkit 主题样式表，默认 Button 会变成
        /// 一块没字没底的透明矩形（uGUIToolkit 那套坑记在 adofai-uitoolkit 技能里）。所以这里
        /// 跟设置窗口的胶囊按钮一样，自己拿 `Label` 搭一个：自己换底色、自己接 ClickEvent。
        ///
        /// 只有调用方传了 resetCallback 才建 —— 参数栏那几个复用点没有「恢复默认」这个概念。
        /// </summary>
        private void BuildResetButton()
        {
            if (onReset == null)
            {
                return;
            }

            Label button = new Label("恢复默认");
            button.name = "Reset";
            resetButton = button;
            button.style.position = Position.Absolute;
            button.style.left = 0f;
            button.style.top = ResetTop;
            button.style.width = BodyWidth;
            button.style.height = ResetButtonHeight;
            button.style.fontSize = 12f;
            button.style.color = UiTheme.Current.TextPrimary;
            button.style.backgroundColor = UiTheme.Current.PillFill;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            Round(button, 6f);

            // 底色三态：按下 / 抬起 / 指针离开都回到常态色。不做 hover 高亮 ——
            // 这套主题没有专门给胶囊按钮留 hover 色，硬编一个会和别处不一致。
            button.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                button.style.backgroundColor = UiTheme.Current.PillFillSubtle;
            });
            button.RegisterCallback<MouseUpEvent>(delegate (MouseUpEvent evt)
            {
                evt.StopPropagation();
                button.style.backgroundColor = UiTheme.Current.PillFill;
            });
            button.RegisterCallback<MouseLeaveEvent>(delegate
            {
                button.style.backgroundColor = UiTheme.Current.PillFill;
            });
            button.RegisterCallback<ClickEvent>(delegate (ClickEvent evt)
            {
                evt.StopPropagation();
                Action callback = onReset;
                if (callback != null)
                {
                    callback();
                }
                // **点完就收起。** 恢复默认之后盘面显示的是「默认色」，继续留着它只会让人
                // 以为还能在旧的覆盖值上接着改。
                RequestClose();
            });

            body.Add(button);
        }

        private void Round(VisualElement element, float radius)
        {
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }

        private void Border(VisualElement element, Color borderColor)
        {
            element.style.borderLeftWidth = 1f;
            element.style.borderRightWidth = 1f;
            element.style.borderTopWidth = 1f;
            element.style.borderBottomWidth = 1f;
            element.style.borderLeftColor = borderColor;
            element.style.borderRightColor = borderColor;
            element.style.borderTopColor = borderColor;
            element.style.borderBottomColor = borderColor;
        }
    }
}
