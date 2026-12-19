using System;
using System.Collections.Generic;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 时间轴的 **UI Toolkit 渲染层** —— 只管画，**不碰任何交互、不碰任何数据**。
    ///
    /// ## 为什么能这么切
    ///
    /// 时间轴现在的交互压根不走 uGUI 射线：`EditorTimelineView` 自己用
    /// `Input.mousePosition` + `RectTransformUtility` 做命中测试（`TryGetViewportPoint`）。
    /// 所以**换掉画法不影响交互**，只要这一层的 `pickingMode` 全是 `Ignore`，
    /// 指针事件照常穿到下面那块 uGUI 面板上。
    /// ## 为什么必须和块一起迁
    ///
    /// 格线要压在块**下面**、模块**上面**（`EditorTimelineView.cs` 里有明确理由）。
    /// UITK 只能整层盖在 uGUI 上面，插不进 uGUI 的子节点之间 ——
    /// 单独迁格线，它会盖住所有块。所以格线 / 模块 / 块 / 播放头**必须一起**。
    /// ## 这一版的范围
    ///
    /// 先做**格线 + 刻度**（数据现成：`RulerLines` / `RulerTicks`），
    /// 块和播放头留给下一版。理由是这两样最容易一眼比出对不对：
    /// 位置、疏密、颜色，和 uGUI 版摆在一起看就行。
    /// ## 坐标
    ///
    /// 全部**相对视口左上角**，和 `VerticalLineStripGraphic` 一个约定
    /// （那边局部 y 向下为正，顶点取负；UITK 的 `Painter2D` 原点也在左上、
    /// 向下为正，所以**这次反而不用翻**）。
    /// </summary>
    internal sealed class UiToolkitTimelineCanvas
    {
        private EditorStudioOverlay overlay;
        private VisualElement root;        // 整块画布，位置 = 视口在画布里的位置
        private VisualElement gridLayer;   // 格线（最底）
        /// <summary>标题行视觉层 —— 底衬、竖条、标题、三个读数。交互仍留在 uGUI。</summary>
        private VisualElement headerLayer;

        // ── 标题行按钮 ──────────────────────────────────────────
        //
        // **切法和事件块完全一致**：位置、图标、颜色、开关态全由
        // `EditorTimelineView` 算好送进来（那边有图标工厂、有设置项、有状态），
        // 画布只负责摆元素、吃点击、把 key 回传。
        //
        // 这样图标工厂那些 private 方法一个都不用改可见性，两边的真相也不会分叉。
        private VisualElement headerButtonLayer;
        /// <summary>
        /// 悬停提示气泡。**画在 UITK 自己的层上**，不退回 uGUI。
        ///
        /// uGUI 的 `UiHoverTip` 靠 `IPointerEnterHandler` 触发，而 UITK 元素
        /// 根本不是 uGUI 对象 —— 那套挂不上去。
        /// </summary>
        /// <summary>事件面板那一层的按钮（第二行 60 来个）。复用按钮池结构，独立一层。</summary>
        private VisualElement paletteLayer;
        /// <summary>跳转栏：输入框 + 跳转按钮，也在第二行。</summary>
        private VisualElement jumpLayer;
        private TextField jumpField;
        /// <summary>跳转栏按下回车时回调（参数是用户输入的原文）。</summary>
        internal Action<string> JumpSubmitted;
        private VisualElement tipLayer;
        private Label tipLabel;
        private bool tipVisible;
        /// <summary>当前鼠标停在哪颗按钮上（key），空表示没有。</summary>
        private string hotButtonKey;

        /// <summary>一颗标题行图标按钮要画的样子。</summary>
        internal struct HeaderButtonDraw
        {
            internal string Key;
            internal float Left;
            internal float Top;
            internal float Width;
            internal float Height;
            internal Sprite Icon;
            internal Color Tint;
            internal bool Active;
            internal string Tip;
        }

        private readonly List<HeaderButtonDraw> pendingHeaderButtons =
            new List<HeaderButtonDraw>();
        private readonly List<HeaderButtonDraw> headerButtons =
            new List<HeaderButtonDraw>();
        private int pendingHeaderButtonCount;
        private readonly List<VisualElement> headerButtonViews = new List<VisualElement>();
        private readonly List<VisualElement> headerButtonIcons = new List<VisualElement>();
        /// <summary>点击回调。参数是按钮的 key —— 由 `EditorTimelineView` 分发。</summary>
        internal Action<string> HeaderButtonClicked;
        private Label timeLabel;
        private Label summaryLabel;
        private Label zoomLabel;
        private string lastTimeText;
        private string lastSummaryText;
        private string lastZoomText;
        /// <summary>
        /// 标题区总高（标题行 42 + 事件按钮行 34 + 间隙 2 = 78）。
        ///
        /// **不能写 42。** 第一版我按「标题行 42」算，实际 `headerHeight` 是
        /// `42 + ToolRowHeight(34) + ToolRowGap(2) = 78` —— 差 36 像素，
        /// 于是标题整体压到标尺上（实测就是「下偏 + 和刻度重叠」）。
        /// 由 `SetRect` 每帧从 `EditorTimelineView` 取真实值。
        /// </summary>
        private float headerHeight = 78f;
        /// <summary>画布左上角在**设计空间**里的绝对坐标（提示层算坐标要用）。</summary>
        private float bodyLeft;
        private float bodyTop;
        private VisualElement tickLayer;   // 刻度齿标
        private VisualElement labelLayer;  // 刻度标签
        private VisualElement moduleLayer; // 模块多边形（块之下）
        /// <summary>事件块层。夹在模块之上、播放头之下 —— 和 uGUI 版同一个序。</summary>
        private VisualElement blockLayer;
        /// <summary>
        /// 标尺那一条的不透明底衬。**建在块层之后**，所以块滚进标尺带会被它挡住。
        /// 没有它时，走上去的块会盖掉 1 2 3 那些格号（用户报的层级 bug）。
        /// </summary>
        private VisualElement rulerLayer;
        /// <summary>
        /// 行线（视口内**最底层**）。每行一条淡横线。
        ///
        /// 必须在块**下面**：它是行内的横向参考线，块整行铺满、压在上面正好
        /// 收边。纵向格线是另一回事，那一层在块上面（见 `gridLayer`）。
        /// </summary>
        private VisualElement rowLineLayer;
        /// <summary>
        /// 左侧行号条。挂在**窗口层**上、定位在视口左边 ——
        /// 不挂在 `root` 下，因为 `root` 从视口左上角开始且裁剪，
        /// 挂在里面会被切掉；挂在宿主层就不用改任何现有坐标换算。
        /// </summary>
        private VisualElement rowGutterLayer;
        private readonly List<Label> rowLabels = new List<Label>();
        /// <summary>行号 / 行线的重算缓存：纵向滚动、行距、高度都没变就不重画。</summary>
        private float rowCacheScroll = float.NaN;
        private float rowCacheStride = -1f;
        private float rowCacheHeight = -1f;
        private float rowCacheRulerHeight = -1f;
        /// <summary>行线颜色。和格线同一档 —— 两套参考线不该一深一浅。</summary>
        private static Color RowLineColor { get { return new Color(1f, 1f, 1f, 0.06f); } }
        /// <summary>
        /// 拖动吸附时的「吸到哪根锚点」竖线。
        ///
        /// **必须建在块之上。** 块 70% 不透明，竖线留在块下面会被 70% 的填充
        /// 压成一条几乎看不见的淡痕（uGUI 版就是这么个结果）—— 吸附提示的意义
        /// 就是「看得见你贴上了谁」，看不见等于没有。
        ///
        /// 排在 `blockTextLayer` 之后、`rulerLayer` 之前：线不能压住块里的文字，
        /// 而标尺带要盖住滚上去的块（连同线一起），所以标尺仍在它上面。
        /// </summary>
        private VisualElement snapGuideLayer;
        private float snapGuideOriginX;
        private bool snapGuideOriginVisible;
        private float snapGuideX;
        private bool snapGuideVisible;
        private float snapGuideTop;
        private float snapGuideHeight;
        private static readonly Color SnapGuideColor = new Color(0.45f, 0.95f, 0.80f, 0.85f);
        private static readonly Color OriginGuideColor = new Color(0.62f, 0.78f, 0.95f, 0.70f);
        private VisualElement playheadLayer; // 播放头（最上）
        private VisualElement originLayer;
        private Label originLabel;
        private float originMarkerX;
        private float originMarkerY;
        private bool originMarkerVisible;
        private TimelineOriginMarkerGeometry originMarkerGeometry;
        private bool originMarkerGeometryInitialized;
        private static readonly Color OriginMarkerColor = new Color(1f, 0.79f, 0.32f, 0.95f);

        /// <summary>
        /// 一块事件块要画的样子。**位置由 `EditorTimelineView` 算好送进来**，
        /// 因为它那里已经有行池、拖尾插值、可见性剔除一整套，
        /// 搬过来只会多一处要维护的真相。
        /// </summary>
        internal struct BlockDraw
        {
            internal float Left;
            internal float Top;
            internal float Width;
            internal float Height;
            internal Color Fill;
            internal Color LabelColor;
            internal string Text;
            /// <summary>
            /// 描边色。**alpha = 0 表示不画描边** —— 用一个颜色顶掉原来的
            /// 布尔选中位，是因为删掉 uGUI marker 之后描边有两种来源：
            /// 选中（白）和「拖动中跟别人叠上了」（红）。一个布尔装不下。
            /// </summary>
            internal Color Outline;
            internal bool Active;
            internal float[] Curve;
            internal Sprite Icon;
        }

        private readonly List<BlockDraw> pendingBlocks = new List<BlockDraw>();
        private readonly List<BlockDraw> blocks = new List<BlockDraw>();
        private int pendingBlockCount;
        /// <summary>图标元素池。块数在变，元素按需建、之后复用。</summary>
        private readonly List<VisualElement> blockIcons = new List<VisualElement>();
        private readonly List<Label> blockLabels = new List<Label>();
        private VisualElement blockTextLayer;

        /// <summary>播放头的三个数：位置、可见、高度。它们由 EditorTimelineView 算好送进来。</summary>
        private float playheadX;
        private bool playheadVisible;
        private float playheadHeight;
        private bool playheadFixedToViewport;

        // ── 粒子拖尾 ────────────────────────────────────────────
        //
        // 用户 2026-11-19 定的做法：**不用楔形光带，改成粒子拖尾**。
        // 「粒子多了也有辉光的效果」—— 这比渐变带更接近真实的光：
        /// <summary>
        /// 一个要画的模块多边形。
        ///
        /// **顶点由 EditorTimelineView 算好送进来**（`ModulePointToLocal` 那套），
        /// 这里不碰任何换算 —— 换算是数据，画法是表现，混在一起两边都得跟着改。
        /// </summary>
        private sealed class ModuleShape
        {
            internal readonly List<Vector2> Points = new List<Vector2>();
            internal Color Fill;
            internal Color Stroke;
            internal float StrokeWidth;
        }

        private readonly List<ModuleShape> modules = new List<ModuleShape>();
        /// <summary>正在攒的那一批。模块数量是个位数，直接复用同一个列表池。</summary>
        private readonly List<ModuleShape> pendingModules = new List<ModuleShape>();
        private int pendingModuleCount;
        private readonly List<Label> tickLabels = new List<Label>();

        // 数据快照：每帧由 `Refresh` 从 EditorTimelineView 抄过来。
        private readonly List<float> gridXs = new List<float>();
        private readonly List<float> tickXs = new List<float>();
        private readonly List<string> tickTexts = new List<string>();

        private float cameraZoom = TimelineViewport.DefaultCameraZoom;
        private float rulerHeight = TimelineViewport.DefaultRulerHeight;
        private float rowGutterWidth = EditorTimelineView.RowGutterWidth;
        private float bodyWidth;
        private float bodyHeight;
        private float headerBarLeft;
        private float headerBarWidth;
        private bool dirty = true;
        private bool visible = true;

        // ── 版式常量：照抄 uGUI 版 ──────────────────────────────
        /// <summary>刻度齿标：从标尺下沿往上 9 像素处开始，8 像素高（乘镜头倍率）。</summary>
        private const float BaseTickTopInset = 9f;
        private const float BaseTickHeight = 8f;
        /// <summary>
        /// 格线 / 齿标的颜色。
        ///
        /// 格线从 6% 提到 10%（2026-12-07）：它现在画在事件块**上面**
        /// （块 70% 半透明，线留在下面透不出来）。压在彩色块上的线要比
        /// 压在纯黑背景上的亮一档才读得出来，10% 在深色块上刚好是一条能
        /// 对位、又不会把块切碎的白线。齿标仍是 55% —— 那条在标尺带上，
        /// 本来就是强参考线。
        /// </summary>
        private static Color GridColor { get { return new Color(1f, 1f, 1f, 0.10f); } }
        private static Color TickColor { get { return new Color(1f, 1f, 1f, 0.55f); } }

        internal bool IsBuilt { get { return root != null; } }

        /// <summary>
        /// 建。`x` / `y` / `w` / `h` 是**视口在 1920×1080 设计空间里的矩形** ——
        /// UITK 是画布级绝对定位，不是相对面板的局部坐标（技能「坐标」那条）。
        /// </summary>
        internal bool Build(EditorStudioOverlay owner, float x, float y, float w, float h)
        {
            if (root != null)
            {
                return true;
            }

            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return false;
            }

            try
            {
                overlay = owner;

                root = new VisualElement { name = "TimelineCanvas" };
                root.style.position = Position.Absolute;
                root.style.left = x;
                root.style.top = y;
                root.style.width = w;
                root.style.height = h;
                // **整层不吃点击。** 交互仍然归 EditorTimelineView 那套
                // 命中测试，这一层只是画上去的。
                root.pickingMode = PickingMode.Ignore;
                // **整块画布必须裁剪。** 拖尾会往播放头两边拖出几十像素，
                // 播放头走到视口边缘时那些像素会画到时间轴外面去。
                // 没有主题样式表时默认是 `overflow: visible`（技能第 5 条）。
                root.style.overflow = Overflow.Hidden;
                layer.Add(root);

                // **标题行必须挂在宿主层上，不能挂 root。**
                //
                // `root` 的 top 是**视口**的顶（= headerHeight），而标题行要画在
                // 视口**上面**那一条 42 高的带子里。挂在 root 下会整体下移
                // headerHeight —— 实测就是「标题、读数全部下偏、和标尺重叠」。
                //
                // 所以它单独挂 `windowLayer`，坐标用**画布级绝对定位**（和顶栏同一套）。
                headerLayer = MakeLayer("TimelineHeader", layer);
                headerLayer.style.left = x;
                headerLayer.style.top = y - headerHeight;
                headerLayer.style.width = w;
                headerLayer.style.height = headerHeight;
                headerLayer.style.right = StyleKeyword.Auto;
                headerLayer.style.bottom = StyleKeyword.Auto;
                BuildHeaderVisual();

                // 按钮层也在宿主层上（和底衬同一坐标系），并且在底衬**之后**建，
                // 这样它压在上面 —— 点击先落到按钮，落不到再穿透到 uGUI。
                headerButtonLayer = MakeLayer("TimelineHeaderButtons", layer);
                headerButtonLayer.style.left = x;
                headerButtonLayer.style.top = y - headerHeight;
                headerButtonLayer.style.width = w;
                headerButtonLayer.style.height = headerHeight;

                // **事件面板和跳转栏也在第二行**（和按钮层同一坐标系），
                // 它们各自独立一层，便于单独开关和落点击。
                paletteLayer = MakeLayer("TimelinePalette", layer);
                paletteLayer.style.left = x;
                paletteLayer.style.top = y - headerHeight;
                paletteLayer.style.width = w;
                paletteLayer.style.height = headerHeight;

                jumpLayer = MakeLayer("TimelineJumpBar", layer);
                jumpLayer.style.left = x;
                jumpLayer.style.top = y - headerHeight;
                jumpLayer.style.width = w;
                jumpLayer.style.height = headerHeight;

                // 行线在最底下。它是淡横线（白 6%），块压在它上面也没关系 ——
                // 用户要看的「块后面那条线」指的是**纵向格线**，见下面 gridLayer。
                rowLineLayer = MakeLayer("RowLines", root);
                moduleLayer = MakeLayer("Modules", root);
                blockLayer = MakeLayer("Blocks", root);
                // **纵向格线建在块之后 = 盖在块上面。**
                //
                // 块填充是 70% 不透明（见 `TimelineEventPalette.DefaultBlockAlpha`），
                // 把格线留在块下面的话，一条 alpha 只有 6% 的白线透过 70% 的块
                // 只剩不到 2%，等于没有 —— 用户报的「看不见后面的线」就是这个。
                // 提到块之上以后线是完整的 1 像素，时间位置一眼能对上。
                //
                // 它排在 `blockTextLayer` 之前：线不能压在块里的文字和图标上，
                // 那会读成「字被划掉了」。
                gridLayer = MakeLayer("GridLines", root);
                // 块的文字和图标单独一层放在上面：块的圆角底色用 `Painter2D` 画，
                // 文字和图标是真实元素，两者不能混在同一个 `generateVisualContent` 里。
                blockTextLayer = MakeLayer("BlockLabels", root);
                // 吸附锚点竖线：在块文字之上、标尺之下（见字段处注释）。
                snapGuideLayer = MakeLayer("SnapGuide", root);
                snapGuideLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawSnapGuide(mgc.painter2D);
                };
                // **标尺那一条必须整体压在事件块上面。**
                //
                // 块的纵向位置是 `RulerHeight - 滚动偏移 + 行号 × 行高`，
                // 往上滚的时候块会走进 0~28 那条标尺带里。原来刻度齿标和
                // 刻度数字两层建在模块/块**之前**，于是滚上去的块直接盖住
                // 1 2 3 —— 用户报的「尺标能被事件块盖住」就是这个。
                //
                // uGUI 版的顺序是「格线 → 模块 → 块 → marker → 标尺背板 → 播放头」，
                // 标尺背板在块之后建，天然挡在上面。这里照同一个序：
                // **先建块，再建标尺（底衬 + 齿标 + 数字）**。
                //
                // 底衬还得是**不透明**的：块是从底下滚过去的，没有底衬时
                // 半透明的刻度线下面会透出块的颜色，读起来像脏点。
                rulerLayer = MakeLayer("RulerBackdrop", root);
                tickLayer = MakeLayer("TickLines", root);
                labelLayer = MakeLayer("TickLabels", root);
                // **播放头最后建 = 最上层**，和 uGUI 版同一条意图（那个版本靠 markerLayer.SetAsLastSibling() 兜，marker 层已随 uGUI 后端删掉）。
                playheadLayer = MakeLayer("Playhead", root);
                // 内容原点标记压在播放头上：固定播放头回原点时两者同心，标记仍须可辨认。
                originLayer = MakeLayer("TimelineOrigin", root);
                originLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawOriginMarker(mgc.painter2D);
                };
                originMarkerGeometry = TimelineViewportNavigation.OriginMarkerGeometry(cameraZoom);
                originMarkerGeometryInitialized = true;
                originLabel = new Label("原点 0s");
                originLabel.style.position = Position.Absolute;
                originLabel.style.width = originMarkerGeometry.LabelWidth;
                originLabel.style.height = originMarkerGeometry.LabelHeight;
                originLabel.style.fontSize = originMarkerGeometry.FontSize;
                originLabel.style.color = OriginMarkerColor;
                originLabel.style.whiteSpace = WhiteSpace.NoWrap;
                originLabel.style.display = DisplayStyle.None;
                originLabel.pickingMode = PickingMode.Ignore;
                originLayer.Add(originLabel);

                // **行号条挂在窗口层**（不是 root）：它位于视口左侧，
                // 而 root 从视口左上角开始、并开了 `overflow: hidden`，
                // 挂在里面会被整条裁掉。位置和尺寸在 `SetRect` 里跟着视口走。
                rowGutterLayer = MakeLayer("TimelineRowGutter", layer);
                rowGutterLayer.style.right = StyleKeyword.Auto;
                rowGutterLayer.style.bottom = StyleKeyword.Auto;
                rowGutterLayer.style.overflow = Overflow.Hidden;

                // **提示气泡挂在宿主层最上面。** 它要能压过所有东西，
                // 又不能被 root 的 `overflow: hidden` 裁掉 —— 气泡常常要
                // 探到时间轴外面去。
                tipLayer = MakeLayer("TimelineHoverTip", layer);
                tipLayer.style.display = DisplayStyle.None;
                tipLayer.pickingMode = PickingMode.Ignore;

                VisualElement tipBody = new VisualElement { name = "TipBody" };
                tipBody.style.position = Position.Absolute;
                tipBody.style.left = 0f;
                tipBody.style.top = 0f;
                tipBody.style.height = 20f;
                tipBody.style.paddingLeft = 6f;
                tipBody.style.paddingRight = 6f;
                // 气泡底：用浮层表面那一档（`SurfaceOverlay`），比面板亮一点，
                // 在深色时间轴上读得出来。没有主题样式表，颜色必须自己给。
                // 气泡是浮层，实底才读得出来。
                tipBody.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
                tipBody.pickingMode = PickingMode.Ignore;
                tipLayer.Add(tipBody);

                tipLabel = new Label(string.Empty);
                tipLabel.style.position = Position.Absolute;
                tipLabel.style.left = 0f;
                tipLabel.style.top = 0f;
                tipLabel.style.height = 20f;
                tipLabel.style.fontSize = 11f;
                tipLabel.style.color = UiTheme.Current.TextPrimary;
                tipLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
                tipLabel.style.whiteSpace = WhiteSpace.NoWrap;
                tipLabel.pickingMode = PickingMode.Ignore;
                tipBody.Add(tipLabel);

                rowLineLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawRowLines(mgc.painter2D);
                };

                gridLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawVerticalLines(mgc.painter2D, gridXs, rulerHeight, bodyHeight - rulerHeight, GridColor);
                };

                rowGutterLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    // 顶部和标尺同色的一条，让标尺带在行号条上连续；
                    // 右缘一条分隔线，和视口分开。
                    Painter2D painter = mgc.painter2D;
                    painter.fillColor = EditorTimelineView.RulerStrip;
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(0f, 0f));
                    painter.LineTo(new Vector2(rowGutterWidth, 0f));
                    painter.LineTo(new Vector2(rowGutterWidth, rulerHeight));
                    painter.LineTo(new Vector2(0f, rulerHeight));
                    painter.ClosePath();
                    painter.Fill();

                    float separatorWidth = Mathf.Max(0.1f, cameraZoom);
                    painter.strokeColor = new Color(1f, 1f, 1f, 0.08f);
                    painter.lineWidth = separatorWidth;
                    painter.BeginPath();
                    float separatorX = rowGutterWidth - separatorWidth * 0.5f;
                    painter.MoveTo(new Vector2(separatorX, 0f));
                    painter.LineTo(new Vector2(separatorX, bodyHeight));
                    painter.Stroke();
                };

                rulerLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    // 标尺带 + 底部分隔线，和 uGUI 版 `RulerBottomBorder`
                    // 同一个位置、同一个透明度。
                    Painter2D painter = mgc.painter2D;
                    painter.fillColor = EditorTimelineView.RulerStrip;
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(0f, 0f));
                    painter.LineTo(new Vector2(bodyWidth, 0f));
                    painter.LineTo(new Vector2(bodyWidth, rulerHeight));
                    painter.LineTo(new Vector2(0f, rulerHeight));
                    painter.ClosePath();
                    painter.Fill();

                    float borderWidth = Mathf.Max(0.1f, cameraZoom);
                    painter.strokeColor = new Color(1f, 1f, 1f, 0.08f);
                    painter.lineWidth = borderWidth;
                    painter.BeginPath();
                    float borderY = rulerHeight - borderWidth * 0.5f;
                    painter.MoveTo(new Vector2(0f, borderY));
                    painter.LineTo(new Vector2(bodyWidth, borderY));
                    painter.Stroke();
                };

                tickLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawVerticalLines(mgc.painter2D, tickXs,
                        rulerHeight - BaseTickTopInset * cameraZoom,
                        BaseTickHeight * cameraZoom, TickColor);
                };

                moduleLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawModules(mgc.painter2D);
                };

                blockLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawBlocks(mgc.painter2D);
                };

                playheadLayer.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawPlayhead(mgc.painter2D);
                };

                bodyWidth = w;
                bodyHeight = h;
                headerBarLeft = x;
                headerBarWidth = w;
                dirty = true;

                UiToolkitHost.Log("时间轴画布（UI Toolkit）已建，rect="
                    + x.ToString("0") + "," + y.ToString("0")
                    + " " + w.ToString("0") + "x" + h.ToString("0"));
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建时间轴画布失败：" + exception);
                Destroy();
                return false;
            }
        }

        /// <summary>
        /// 标题行的纯展示部分：一条 42 高的底衬 + 金色竖条 + 「时间轴」+ 三个读数。
        ///
        /// **只画不改。** 读数由 `EditorTimelineView` 那边算好，通过
        /// `SetReadouts` 送进来 —— 时间/摘要/缩放的计算都在那一层
        /// （它攥着 `totalDuration`、`pixelsPerSecond`、选中集）。
        /// </summary>
        private void BuildHeaderVisual()
        {
            headerLayer.style.height = headerHeight;

            // 装饰清零：时间轴标题底带与竖条已移除。

            Label title = new Label("时间轴");
            title.style.position = Position.Absolute;
            title.style.left = 29f;
            title.style.top = 7f;
            title.style.width = 78f;
            title.style.height = 30f;
            title.style.fontSize = UiType.Title;
            title.style.color = UiTheme.Current.HeadingColor;
            title.style.unityTextAlign = TextAnchor.MiddleLeft;
            title.style.whiteSpace = WhiteSpace.NoWrap;
            title.pickingMode = PickingMode.Ignore;
            headerLayer.Add(title);

            // 三个读数：位置照抄 uGUI 版（时间居中、缩放在右、摘要在两者之间）。
            timeLabel = MakeHeaderLabel("Time", UiType.Body, UiTheme.Current.AccentSecondary,
                TextAnchor.MiddleCenter);
            summaryLabel = MakeHeaderLabel("Summary", 11f, UiTheme.Current.TextMuted,
                TextAnchor.MiddleRight);
            zoomLabel = MakeHeaderLabel("Zoom", 11f, UiTheme.Current.TextMuted,
                TextAnchor.MiddleCenter);
        }

        private Label MakeHeaderLabel(string name, float fontSize, Color color,
            TextAnchor align)
        {
            Label label = new Label(string.Empty);
            label.name = name;
            label.style.position = Position.Absolute;
            label.style.top = 8f;
            label.style.height = 28f;
            label.style.fontSize = fontSize;
            label.style.color = color;
            label.style.unityTextAlign = align;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.pickingMode = PickingMode.Ignore;
            headerLayer.Add(label);
            return label;
        }

        /// <summary>
        /// 一层满铺的绝对定位容器。
        ///
        /// `pickingMode = Ignore` 必须逐层设 —— 父节点 Ignore 不会传给子节点，
        /// 这是 UITK 和 CSS `pointer-events: none` 最不一样的地方。
        /// </summary>
        private static VisualElement MakeLayer(string name, VisualElement parent)
        {
            VisualElement element = new VisualElement { name = name };
            element.style.position = Position.Absolute;
            element.style.left = 0f;
            element.style.top = 0f;
            element.style.right = 0f;
            element.style.bottom = 0f;
            element.pickingMode = PickingMode.Ignore;
            parent.Add(element);
            return element;
        }

        /// <summary>
        /// 一整排竖线画进同一条路径。
        ///
        /// **这正是不再需要 `VerticalLineStripGraphic` 的原因**：
        /// uGUI 那边要手写 `OnPopulateMesh` 拼四边形，是因为每个 `Image`
        /// 都在付“按对象个数收的税”。`Painter2D` 本来就允许一个元素
        /// 画任意几何，两百根线就是两百个 `LineTo`。
        /// </summary>
        private void DrawVerticalLines(Painter2D painter,
            List<float> xs, float top, float height, Color color)
        {
            if (xs == null || xs.Count == 0 || height <= 0f)
            {
                return;
            }
            float width = Mathf.Max(0.1f, cameraZoom);
            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineCap = LineCap.Butt;
            painter.BeginPath();
            for (int i = 0; i < xs.Count; i++)
            {
                // 线中心对齐到整像素格，宽线才不会糊成多一像素。
                float px = Mathf.Floor(xs[i]) + width * 0.5f;
                painter.MoveTo(new Vector2(px, top));
                painter.LineTo(new Vector2(px, top + height));
            }
            painter.Stroke();
        }

        // ── 模块多边形 ──────────────────────────────────────────

        /// <summary>开一批模块。和 uGUI 的 `BeginShapes` / `SubmitShapes` 同一个形状。</summary>
        internal void BeginModules()
        {
            pendingModuleCount = 0;
        }

        /// <summary>加一个模块多边形。`points` 会被拷进来，调用方可以复用列表。</summary>
        internal void AddModule(List<Vector2> points, Color fill, Color stroke, float strokeWidth)
        {
            if (points == null || points.Count < 3)
            {
                return;
            }
            ModuleShape shape;
            if (pendingModuleCount < pendingModules.Count)
            {
                shape = pendingModules[pendingModuleCount];
                shape.Points.Clear();
            }
            else
            {
                shape = new ModuleShape();
                pendingModules.Add(shape);
            }
            pendingModuleCount++;
            for (int i = 0; i < points.Count; i++)
            {
                shape.Points.Add(points[i]);
            }
            shape.Fill = fill;
            shape.Stroke = stroke;
            shape.StrokeWidth = Mathf.Max(0.01f, strokeWidth);
        }

        /// <summary>提交这一批。内容没变就不重画（和 uGUI 版 `SameAsSubmitted` 一个意思）。</summary>
        internal void SubmitModules()
        {
            if (moduleLayer == null)
            {
                return;
            }
            if (!ModulesChanged())
            {
                return;
            }

            modules.Clear();
            for (int i = 0; i < pendingModuleCount; i++)
            {
                ModuleShape source = pendingModules[i];
                ModuleShape copy = new ModuleShape();
                copy.Points.AddRange(source.Points);
                copy.Fill = source.Fill;
                copy.Stroke = source.Stroke;
                copy.StrokeWidth = source.StrokeWidth;
                modules.Add(copy);
            }
            moduleLayer.MarkDirtyRepaint();
        }

        private bool ModulesChanged()
        {
            if (modules.Count != pendingModuleCount)
            {
                return true;
            }
            for (int i = 0; i < pendingModuleCount; i++)
            {
                ModuleShape a = modules[i];
                ModuleShape b = pendingModules[i];
                if (a.Points.Count != b.Points.Count
                    || a.Fill != b.Fill || a.Stroke != b.Stroke
                    || !Mathf.Approximately(a.StrokeWidth, b.StrokeWidth))
                {
                    return true;
                }
                for (int p = 0; p < a.Points.Count; p++)
                {
                    if (a.Points[p] != b.Points[p])
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 画所有模块。**一个 `generateVisualContent` 里画完** ——
        /// 这正是 `ModulePolygonGraphic` 当年手写 `OnPopulateMesh` 想达到的效果，
        /// `Painter2D` 天生就能这么写。
        /// </summary>
        private void DrawModules(Painter2D painter)
        {
            if (modules.Count == 0)
            {
                return;
            }
            painter.lineJoin = LineJoin.Miter;
            painter.lineCap = LineCap.Butt;

            for (int i = 0; i < modules.Count; i++)
            {
                ModuleShape shape = modules[i];
                if (shape.Points.Count < 3)
                {
                    continue;
                }

                painter.BeginPath();
                painter.MoveTo(shape.Points[0]);
                for (int p = 1; p < shape.Points.Count; p++)
                {
                    painter.LineTo(shape.Points[p]);
                }
                painter.ClosePath();

                if (shape.Fill.a > 0.001f)
                {
                    painter.fillColor = shape.Fill;
                    painter.Fill();
                }
                if (shape.Stroke.a > 0.001f && shape.StrokeWidth > 0f)
                {
                    painter.strokeColor = shape.Stroke;
                    painter.lineWidth = shape.StrokeWidth;
                    painter.Stroke();
                }
            }
        }

        // ── 事件块 ──────────────────────────────────────────────

        /// <summary>开一批块。和 uGUI 的 `UpdateBlocks` 同一个形状：先清、再塞、最后提交。</summary>
        internal void BeginBlocks()
        {
            pendingBlockCount = 0;
        }

        /// <summary>加一块。位置/尺寸/颜色全由调用方算好。</summary>
        internal void AddBlock(float left, float top, float width, float height,
            Color fill, Color labelColor, string text, Color outline, bool active,
            float[] curve, Sprite icon)
        {
            BlockDraw draw;
            if (pendingBlockCount < pendingBlocks.Count)
            {
                draw = pendingBlocks[pendingBlockCount];
            }
            else
            {
                draw = new BlockDraw();
                pendingBlocks.Add(draw);
            }
            draw.Left = left;
            draw.Top = top;
            draw.Width = width;
            draw.Height = height;
            draw.Fill = fill;
            draw.LabelColor = labelColor;
            draw.Text = text;
            draw.Outline = outline;
            draw.Active = active;
            draw.Curve = curve;
            draw.Icon = icon;
            // 结构体是值类型，改完必须写回列表 —— 这是 C# 最常见的坑之一。
            if (pendingBlockCount < pendingBlocks.Count)
            {
                pendingBlocks[pendingBlockCount] = draw;
            }
            pendingBlockCount++;
        }

        /// <summary>提交这一批。数量/内容/选中态没变就不重画。</summary>
        internal void SubmitBlocks()
        {
            if (blockLayer == null)
            {
                return;
            }
            if (!BlocksChanged())
            {
                return;
            }
            blocks.Clear();
            for (int i = 0; i < pendingBlockCount; i++)
            {
                blocks.Add(pendingBlocks[i]);
            }
            SyncBlockDecorations();
            blockLayer.MarkDirtyRepaint();
        }

        private bool BlocksChanged()
        {
            if (blocks.Count != pendingBlockCount)
            {
                return true;
            }
            for (int i = 0; i < pendingBlockCount; i++)
            {
                BlockDraw a = blocks[i];
                BlockDraw b = pendingBlocks[i];
                if (!Mathf.Approximately(a.Left, b.Left)
                    || !Mathf.Approximately(a.Top, b.Top)
                    || !Mathf.Approximately(a.Width, b.Width)
                    || !Mathf.Approximately(a.Height, b.Height)
                    || a.Outline != b.Outline
                    || a.Active != b.Active
                    || a.Fill != b.Fill
                    || !string.Equals(a.Text, b.Text, StringComparison.Ordinal)
                    || !ReferenceEquals(a.Curve, b.Curve)
                    || !ReferenceEquals(a.Icon, b.Icon))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 画所有块：圆角底 + 选中描边 + 缓速曲线。
        ///
        /// **文字和图标不在这里画** —— 它们是真实元素（`Label` / 背景图），
        /// 由 `SyncBlockDecorations` 摆在同一个位置上。`Painter2D` 画不出字形。
        /// </summary>
        private void DrawBlocks(Painter2D painter)
        {
            // 【临时探针】块层的重绘到底贵在矢量填充还是文字网格。
            // `UIElementsRepaintPanels` 在视图滚动时实测 7~9ms，它同时包含
            // 我们这个回调（圆角填充 + 描边 + 曲线）和 UITK 自己的文字/元素更新，
            // 不拆开就只能猜。这里只量回调这一半，另一半用总数相减。
            // 诊断关着时 RecordPart 第一行就返回，只剩两次取时间戳。
            long __drawWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            TimelineBlockDetailDensity detailDensity = TimelineBlockRenderPolicy.ResolveDensity(blocks.Count);
            for (int i = 0; i < blocks.Count; i++)
            {
                BlockDraw block = blocks[i];
                if (block.Width <= 0f || block.Height <= 0f)
                {
                    continue;
                }

                // **半径走项目统一的分档**（`UiRadius.ForSize`），不要自己拍系数。
                // 分档看未缩放的短边，结果再乘镜头倍率，缩放时形状才是等比的。
                float zoom = Mathf.Max(0.001f, cameraZoom);
                float baseSide = Mathf.Min(block.Width, block.Height) / zoom;
                float radius = UiRadius.ForSize(baseSide) * zoom;
                float alpha = block.Active ? 1f : 0.45f;
                Color fill = block.Fill;
                fill.a *= alpha;

                painter.fillColor = fill;
                bool rounded = !detailDensity.SimplifyGeometry
                    && TimelineBlockRenderPolicy.UsesRoundedRect(radius);
                if (rounded)
                {
                    RoundRect(painter, block.Left, block.Top, block.Width, block.Height, radius);
                }
                else
                {
                    RectPath(painter, block.Left, block.Top, block.Width, block.Height);
                }
                painter.Fill();

                // 描边：颜色由调用方给 —— 选中是白，拖动中叠上了是红。
                // 「不提亮底色」这条规则没变：选中只加边，不改填充。
                if (block.Outline.a > 0f)
                {
                    float outlineWidth = 1.5f * zoom;
                    float outlineInset = outlineWidth * 0.5f;
                    painter.strokeColor = block.Outline;
                    painter.lineWidth = outlineWidth;
                    float outlineX = block.Left + outlineInset;
                    float outlineY = block.Top + outlineInset;
                    float outlineW = Mathf.Max(0f, block.Width - outlineWidth);
                    float outlineH = Mathf.Max(0f, block.Height - outlineWidth);
                    if (rounded)
                    {
                        RoundRect(painter, outlineX, outlineY, outlineW, outlineH, radius);
                    }
                    else
                    {
                        RectPath(painter, outlineX, outlineY, outlineW, outlineH);
                    }
                    painter.Stroke();
                }

                // 缓速曲线：贴块底、左右各留 4 —— 和 uGUI 版同一个内缩。
                if (detailDensity.AllowCurves)
                {
                    DrawBlockCurve(painter, block);
                }
            }
            PreviewDiagnostics.RecordPart("Canvas.DrawBlocks",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __drawWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        /// <summary>
        /// 块上的缓速曲线。
        ///
        /// 阈值和 uGUI 版一致：块宽 < 44 或块高 < 26 时不画（再扁只剩一条贴中线的
        /// 细线，既读不出形状又和块名抢像素）。
        /// </summary>
        private void DrawBlockCurve(Painter2D painter, BlockDraw block)
        {
            float zoom = Mathf.Max(0.001f, cameraZoom);
            int curveCount = block.Curve == null ? 0 : block.Curve.Length;
            if (!TimelineBlockRenderPolicy.ShowsCurve(curveCount, block.Width, block.Height, zoom))
            {
                return;
            }
            float inset = 4f * zoom;
            float width = block.Width - inset * 2f;
            float height = block.Height - inset * 2f;
            if (width <= 2f * zoom || height <= 2f * zoom)
            {
                return;
            }

            // 曲线颜色比文字浅一档，免得和块名糊在一起（uGUI 版同一条）。
            painter.strokeColor = new Color(0.12f, 0.12f, 0.12f, 0.95f);
            painter.lineWidth = Mathf.Max(0.1f, zoom);
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;
            painter.BeginPath();
            int count = block.Curve.Length;
            for (int i = 0; i < count; i++)
            {
                float t = count == 1 ? 0f : (float)i / (count - 1);
                // 曲线值 0..1，画的时候 y 轴要翻（采样原点在左下，painter 在左上）。
                float x = block.Left + inset + t * width;
                float y = block.Top + inset + (1f - Mathf.Clamp01(block.Curve[i])) * height;
                if (i == 0)
                {
                    painter.MoveTo(new Vector2(x, y));
                }
                else
                {
                    painter.LineTo(new Vector2(x, y));
                }
            }
            painter.Stroke();
        }

        /// <summary>
        /// 一个文字/图标元素上一次写下去的那套值。
        ///
        /// **为什么要它**：UITK 的 `style.left/top/width/height` 每次赋值都会
        /// `IncrementVersion(Layout)`，跑一遍 Yoga 布局，然后才轮到重绘。
        /// 2620 格的谱面上，滚动时每个可见块的左边界每帧都在变 —— 几百个元素
        /// × 每帧一次布局，实测 `UIElementsRepaintPanels` 3.08ms/帧
        /// （548 格时只有 0.86ms，恰好是两段的格数比），而这一项与帧耗时的
        /// 相关系数是 **0.975**。
        ///
        /// 改法：位置走 `style.translate`（`ApplyStyleTranslate` 只写
        /// `transformData.translate`，不碰布局），其余项先比一次再写。
        /// </summary>
        private struct DecorCache
        {
            internal float X;
            internal float Y;
            internal float W;
            internal float H;
            internal string Text;
            internal Color Color;
            internal Sprite Icon;
            internal float TintAlpha;
            internal bool Valid;
            internal bool Visible;
        }

        private readonly List<DecorCache> labelCache = new List<DecorCache>();
        private readonly List<DecorCache> iconCache = new List<DecorCache>();
        private float decorationZoom = -1f;

        /// <summary>
        /// 块的文字与图标 —— 真实元素，按块的位置摆。
        ///
        /// 池化：块数在几十到几百之间浮动，每帧 `Clear` + 重建元素会让主线程卡住
        /// （技能「多行列表按指纹重建」那条）。元素只建不销毁，不够才补。
        /// </summary>
        private void SyncBlockDecorations()
        {
            if (blockTextLayer == null)
            {
                return;
            }
            // 【临时探针】滚动时每个可见块的文字/图标都要写一遍 left/top/width/height，
            // 这些写操作会置脏布局，真正的代价落在后面 `UIElementsRepaintPanels` 里。
            // 单独记一笔，才能分清「我们写的贵」还是「Painter2D 填充的贵」。
            long __syncWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            // 新补进池的标签也要以当前倍率出生：只等 decorationZoom 变化再刷，
            // 最小缩放之后才需要的块会先以 1× 字号挤在一起，直到下次缩放才恢复。
            float zoom = Mathf.Max(0.001f, cameraZoom);
            TimelineBlockDetailDensity detailDensity = TimelineBlockRenderPolicy.ResolveDensity(blocks.Count);
            while (blockLabels.Count < blocks.Count)
            {
                Label label = new Label(string.Empty);
                label.style.position = Position.Absolute;
                label.style.fontSize = 11f * zoom;
                label.style.display = DisplayStyle.None;
                label.style.unityTextAlign = TextAnchor.MiddleLeft;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.style.overflow = Overflow.Hidden;
                // **绝不能用 `TextOverflow.Ellipsis`。**
                //
                // 省掉的不只是一个省略号。反编译 `TextElement.ShouldElide()`
                // （TextElement.cs:1605）是 `textOverflow == Ellipsis && overflow == Hidden`，
                // 一旦为真，**每次重绘**都要走 `UpdateVisibleText` → `ElideText`，
                // 而那是一条**真二分查找**：每轮迭代都调一次 `MeasureTextSize`
                // 把整段文字重新量一遍（同文件 :1486-1560）。
                //
                // 滚动时间轴时每个可见块的左边界都在变 → 全部标脏 → 几百块 ×
                // 每块十几次全文本测量。实测这就是 `UIElementsRepaintPanels`
                // 那 5~9ms 的主要来源（`Canvas.SyncBlockLabels` 只有 0.9ms，
                // `Canvas.DrawBlocks` 只有 0.26ms，差额全在这里）。
                //
                // uGUI 版（EditorTimelineView.cs:16991）也写的是 Ellipsis，
                // 但 TMP 的省略是**渲染期属性**，不做任何测量，所以那边没有
                // 这个代价。不能照抄。
                //
                // 超出部分由上面那行 `overflow: Hidden` 硬裁，视觉上等于
                // 「没有省略号的截断」。
                label.style.textOverflow = TextOverflow.Clip;
                // 位置变化不重建网格，只更新 shader 里的变换表。
                // `NeedsTransformID`（反编译 RenderEvents.cs:911）要求
                // `renderHints` 带 `BoneTransform`，而 `UsageHints.DynamicTransform`
                // 正好映射到它（VisualElement.cs:2061）。之后位置变化走
                // `SetTransformValue` 而不是 `OnRenderDataVisualsChanged` 那条
                // 重建文字网格的路径（RenderEvents.cs:692-698）。
                // 元素没有子节点，所以 "改变祖先 → 子节点跳过" 那条支路不会咬到我们。
                label.usageHints = UsageHints.DynamicTransform;
                label.pickingMode = PickingMode.Ignore;
                // **位置一律走 `translate`，`left/top` 永远留在 0。**
                //
                // `style.left/top` 是布局属性：每写一次就置 Layout 脏，跑一遍
                // Yoga。滚动时间轴时每个可见块的左边界每帧都在变，几百个
                // `Label` 就是几百次布局 —— 实测 `UIElementsRepaintPanels`
                // 3.08ms/帧（2620 格），与帧耗时相关 0.975。
                //
                // `style.translate` 走另一条路：`ComputedStyle.ApplyStyleTranslate`
                // 只写 `transformData.translate`（ComputedStyle.cs:3149），
                // 而 `positionWithLayout = ResolveTranslate() + layoutPosition`
                // （VisualElement.cs:3178）—— 它进的是变换，不是布局。
                label.style.left = 0f;
                label.style.top = 0f;
                blockTextLayer.Add(label);
                blockLabels.Add(label);
                labelCache.Add(new DecorCache());

                VisualElement icon = new VisualElement();
                icon.style.position = Position.Absolute;
                icon.style.width = 16f * zoom;
                icon.style.height = 16f * zoom;
                icon.style.left = 0f;
                icon.style.top = 0f;
                // 同 Label：位置变化只更新变换表，不重建网格。
                icon.usageHints = UsageHints.DynamicTransform;
                icon.pickingMode = PickingMode.Ignore;
                // **图标的染色走 `unityBackgroundImageTintColor`。**
                //
                // 游戏的事件图标都是**白色剪影**，uGUI 那边靠 `Image.color`
                // 染色（原实现在 marker 的 Icon 上，随 uGUI 后端一起删了）。
                // `Background.FromSprite` 本身不带 tint，UITK 里对应的口子
                // 就是这个 unity 前缀的样式属性（反编译 `IStyle` 确认存在）。
                icon.style.unityBackgroundImageTintColor = Color.black;
                icon.style.display = DisplayStyle.None;
                blockTextLayer.Add(icon);
                blockIcons.Add(icon);
                iconCache.Add(new DecorCache());
            }

            if (!Mathf.Approximately(decorationZoom, zoom))
            {
                decorationZoom = zoom;
                float blockFontSize = 11f * zoom;
                float iconSize = 16f * zoom;
                for (int i = 0; i < blockLabels.Count; i++)
                {
                    blockLabels[i].style.fontSize = blockFontSize;
                }
                for (int i = 0; i < blockIcons.Count; i++)
                {
                    blockIcons[i].style.width = iconSize;
                    blockIcons[i].style.height = iconSize;
                }
            }

            for (int i = 0; i < blockLabels.Count; i++)
            {
                Label label = blockLabels[i];
                VisualElement icon = blockIcons[i];
                DecorCache lc = labelCache[i];
                DecorCache ic = iconCache[i];
                bool wantLabel = false;
                bool wantIcon = false;
                BlockDraw block = default(BlockDraw);
                TimelineBlockDetailLayout detail = default(TimelineBlockDetailLayout);
                if (i < blocks.Count)
                {
                    block = blocks[i];
                    detail = TimelineBlockRenderPolicy.ResolveDetail(
                        block.Left, block.Top, block.Width, block.Height, zoom,
                        block.Icon != null, detailDensity.AllowIcons);
                    wantLabel = detailDensity.AllowLabels && detail.ShowsLabel;
                    wantIcon = detailDensity.AllowIcons && detailDensity.AllowLabels && detail.ShowsIcon;
                }

                // 小于可读尺寸的细节直接退出渲染树；不占 UITK 的文字排版、图标纹理和变换表。
                if (lc.Visible != wantLabel)
                {
                    label.style.display = wantLabel ? DisplayStyle.Flex : DisplayStyle.None;
                    lc.Visible = wantLabel;
                }
                if (ic.Visible != wantIcon)
                {
                    icon.style.display = wantIcon ? DisplayStyle.Flex : DisplayStyle.None;
                    ic.Visible = wantIcon;
                }
                if (!wantLabel)
                {
                    labelCache[i] = lc;
                    iconCache[i] = ic;
                    continue;
                }

                Color labelColor = block.LabelColor;
                labelColor.a *= block.Active ? 1f : 0.45f;
                float tintAlpha = block.Active ? 1f : 0.45f;

                // 逐项比对再写。`float.Equals` 对 NaN 也安全（NaN.Equals(NaN) 为真），
                // 而 `==` 对 NaN 恒假 —— 这里用 Equals 正是为了不把 NaN 当成"变了"。
                float textLeft = detail.LabelLeft;
                float textTop = detail.LabelTop;
                float textWidth = detail.LabelWidth;
                float textHeight = detail.LabelHeight;
                if (!lc.Valid || !lc.X.Equals(textLeft) || !lc.Y.Equals(textTop))
                {
                    label.style.translate = new Translate(textLeft, textTop);
                    lc.X = textLeft;
                    lc.Y = textTop;
                }
                if (!lc.Valid || !lc.W.Equals(textWidth) || !lc.H.Equals(textHeight))
                {
                    label.style.width = textWidth;
                    label.style.height = textHeight;
                    lc.W = textWidth;
                    lc.H = textHeight;
                }
                string blockText = block.Text ?? string.Empty;
                if (!lc.Valid || !string.Equals(lc.Text, blockText, StringComparison.Ordinal))
                {
                    label.text = blockText;
                    lc.Text = blockText;
                }
                if (!lc.Valid || lc.Color != labelColor)
                {
                    label.style.color = labelColor;
                    lc.Color = labelColor;
                }
                lc.Valid = true;
                labelCache[i] = lc;
                if (!wantIcon)
                {
                    iconCache[i] = ic;
                    continue;
                }

                float iconLeft = detail.IconLeft;
                float iconTop = detail.IconTop;
                if (!ic.Valid || !ic.X.Equals(iconLeft) || !ic.Y.Equals(iconTop))
                {
                    icon.style.translate = new Translate(iconLeft, iconTop);
                    ic.X = iconLeft;
                    ic.Y = iconTop;
                }
                if (!ic.Valid || !ReferenceEquals(ic.Icon, block.Icon))
                {
                    icon.style.backgroundImage = Background.FromSprite(block.Icon);
                    ic.Icon = block.Icon;
                }
                if (!ic.Valid || !ic.TintAlpha.Equals(tintAlpha))
                {
                    // 和块、文字一起淡下去 —— 没激活的块整块都该弱一档。
                    Color tint = Color.black;
                    tint.a = tintAlpha;
                    icon.style.unityBackgroundImageTintColor = tint;
                    ic.TintAlpha = tintAlpha;
                }
                ic.Valid = true;
                iconCache[i] = ic;
            }
            PreviewDiagnostics.RecordPart("Canvas.SyncBlockLabels",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __syncWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        // ── 播放头 ──────────────────────────────────────────────

        /// <summary>
        /// 播放头。由 `EditorTimelineView.UpdatePlayhead` 每帧把数送进来。
        ///
        /// **不再需要那张运行时生成的辉光贴图。** uGUI 版的做法是造一张
        /// 64×1 的 alpha 渐变纹理、拉到 bodyHeight 高 —— 那正是“贴图拉伸会糊”
        /// 的典型场合（虽然 1px 高横向拉伸看不出，但它的存在理由只是
        /// “uGUI 的 Image 画不了渐变”）。`Painter2D` 直接画渐变，贴图整段可以删。
        ///
        /// 渐变口径照抄原实现：横向 `1-|t|` 再取三次方（能量集中在中心），
        /// 两侧收得比 smoothstep 更快，光不会铺成一片。
        /// </summary>
        /// <summary>
        /// 每帧喂一次播放头状态。
        ///
        /// `viewShiftPixels` 是**这一帧视图滚动了多少像素**（`viewStartTime` 的变化量 × 缩放）。
        ///
        /// **必须有这个参数。** 播放头的屏幕 X 同时受两件事影响：
        ///   · 播放头在谱面里往前走（时间变）—— 该撒粒子；
        ///   · 用户滚时间轴（视图变）—— **不该撒粒子，粒子要跟着内容一起移**。
        /// 只看屏幕 X 分不出这两者，所以滚轮一滚，播放头在屏上往左走，
        /// 粒子就朝右甩 —— 用户看到的就是「滚动时粒子方向是反的」。
        /// </summary>
        /// <summary>
        /// 每帧喂一次拖动竖线的状态（原位置 + 吸附锚点两根）。
        ///
        /// 位置由 `EditorTimelineView` 那边按视图换算好（它攥着 `viewStart` 与缩放），
        /// 这里只负责画。两根线合在同一层，是因为它们永远同进同出；
        /// 谁压谁由绘制顺序决定 —— 吸附那根后画，正好压在原位置那根上面。
        /// </summary>
        internal void SetDragGuides(float originX, bool originVisible,
            float anchorX, bool anchorVisible, float top, float height)
        {
            if (snapGuideLayer == null)
            {
                return;
            }

            bool changed = !Mathf.Approximately(snapGuideOriginX, originX)
                || snapGuideOriginVisible != originVisible
                || !Mathf.Approximately(snapGuideX, anchorX)
                || snapGuideVisible != anchorVisible
                || !Mathf.Approximately(snapGuideTop, top)
                || !Mathf.Approximately(snapGuideHeight, height);
            if (!changed)
            {
                return;
            }
            snapGuideOriginX = originX;
            snapGuideOriginVisible = originVisible;
            snapGuideX = anchorX;
            snapGuideVisible = anchorVisible;
            snapGuideTop = top;
            snapGuideHeight = height;
            snapGuideLayer.MarkDirtyRepaint();
        }

        /// <summary>
        /// 拖动竖线：1 像素宽，对齐到整像素 + 0.5，和格线同一套取整口径。
        ///
        /// **两根线的语义是分开的**：灰蓝那根是「你从哪来」（原位置），
        /// 青绿那根是「你贴上了谁」（吸附锚点）。颜色必须不同 —— 不然吸上的瞬间
        /// 用户会以为自己只是把块挪到了原位置的延长线上。
        /// </summary>
        private void DrawSnapGuide(Painter2D painter)
        {
            if (snapGuideHeight <= 0f)
            {
                return;
            }
            if (snapGuideOriginVisible)
            {
                FillGuideLine(painter, snapGuideOriginX, OriginGuideColor);
            }
            if (snapGuideVisible)
            {
                FillGuideLine(painter, snapGuideX, SnapGuideColor);
            }
        }

        private void FillGuideLine(Painter2D painter, float x, Color color)
        {
            float width = Mathf.Max(0.1f, cameraZoom);
            float left = Mathf.Floor(x) + 1f - width * 0.5f;
            painter.fillColor = color;
            painter.BeginPath();
            painter.MoveTo(new Vector2(left, snapGuideTop));
            painter.LineTo(new Vector2(left + width, snapGuideTop));
            painter.LineTo(new Vector2(left + width, snapGuideTop + snapGuideHeight));
            painter.LineTo(new Vector2(left, snapGuideTop + snapGuideHeight));
            painter.ClosePath();
            painter.Fill();
        }

        internal void SetPlayhead(float x, float viewShiftPixels, bool resetTrail,
            bool visible, float height, bool fixedToViewport)
        {
            if (playheadLayer == null)
            {
                return;
            }

            // 粒子拖尾已移除（用户 2026-11-19："可以删除辉光和粒子了"）。
            // 参数保留在签名里：将来想加别的视觉还能用上。模式变化也必须重画，
            // 即使占位 x 恰好相同，两种模式的芯线、手柄和缩放规则也不同。
            bool changed = !Mathf.Approximately(playheadX, x)
                || playheadVisible != visible
                || !Mathf.Approximately(playheadHeight, height)
                || playheadFixedToViewport != fixedToViewport;
            if (!changed)
            {
                return;
            }
            playheadX = x;
            playheadVisible = visible;
            playheadHeight = height;
            playheadFixedToViewport = fixedToViewport;
            playheadLayer.MarkDirtyRepaint();
        }

        internal void SetOriginMarker(float x, float y, bool visible)
        {
            if (originLayer == null)
            {
                return;
            }
            TimelineOriginMarkerGeometry geometry =
                TimelineViewportNavigation.OriginMarkerGeometry(cameraZoom);
            bool geometryChanged = !originMarkerGeometryInitialized
                || !Mathf.Approximately(originMarkerGeometry.FontSize, geometry.FontSize);
            bool changed = !Mathf.Approximately(originMarkerX, x)
                || !Mathf.Approximately(originMarkerY, y)
                || originMarkerVisible != visible
                || geometryChanged;
            if (!changed)
            {
                return;
            }
            originMarkerX = x;
            originMarkerY = y;
            originMarkerVisible = visible;
            originMarkerGeometry = geometry;
            originMarkerGeometryInitialized = true;
            originLabel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            // 标签与十字标记使用同一份镜头倍率派生的几何，缩放时不会一方先变大另一方滞后。
            originLabel.style.width = geometry.LabelWidth;
            originLabel.style.height = geometry.LabelHeight;
            originLabel.style.fontSize = geometry.FontSize;
            originLabel.style.left = x + geometry.LabelOffsetX;
            originLabel.style.top = y + geometry.LabelOffsetY;
            originLayer.MarkDirtyRepaint();
        }

        private void DrawOriginMarker(Painter2D painter)
        {
            if (!originMarkerVisible)
            {
                return;
            }
            float x = originMarkerX;
            float y = originMarkerY;
            TimelineOriginMarkerGeometry geometry = originMarkerGeometry;
            float arm = geometry.ArmHalfLength;
            float halfThickness = geometry.StrokeHalfThickness;
            float radius = geometry.DiamondRadius;
            painter.fillColor = OriginMarkerColor;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x - arm, y - halfThickness));
            painter.LineTo(new Vector2(x + arm, y - halfThickness));
            painter.LineTo(new Vector2(x + arm, y + halfThickness));
            painter.LineTo(new Vector2(x - arm, y + halfThickness));
            painter.ClosePath();
            painter.Fill();

            painter.BeginPath();
            painter.MoveTo(new Vector2(x - halfThickness, y - arm));
            painter.LineTo(new Vector2(x + halfThickness, y - arm));
            painter.LineTo(new Vector2(x + halfThickness, y + arm));
            painter.LineTo(new Vector2(x - halfThickness, y + arm));
            painter.ClosePath();
            painter.Fill();

            painter.BeginPath();
            painter.MoveTo(new Vector2(x, y - radius));
            painter.LineTo(new Vector2(x + radius, y));
            painter.LineTo(new Vector2(x, y + radius));
            painter.LineTo(new Vector2(x - radius, y));
            painter.ClosePath();
            painter.Fill();
        }

        /// <summary>
        /// 播放头。
        ///
        /// **辉光和粒子拖尾已移除**（用户 2026-11-19 要求）。
        ///
        /// 那两样是这一层每帧重画的唯一原因：播放头的 X 只在播放/拖动时才变，
        /// 而粒子每帧都在生死、所以每帧都要 `MarkDirtyRepaint` 整个
        /// `playheadLayer`（900 颗粒子分 8 档 Fill）。删掉之后这一层只在
        /// 播放头真的移动时重画，静止时一次都不画。
        ///
        /// 代码没有删干净留后路 —— 用户明确说"可以删除"，保留只会让
        /// `MarkDirtyRepaint` 的触发条件继续悬着。真要辉光，重新设计一个
        /// 不依赖每帧粒子的方案（比如一条静态渐变光带）。
        /// </summary>
        private void DrawPlayhead(Painter2D painter)
        {
            if (!playheadVisible || playheadHeight <= 0f)
            {
                return;
            }

            // 固定模式直接取视口中心的静态像素几何，时间与 cameraZoom 都不参与；
            // 自由模式仍按镜头倍率缩放。不要在绘制层再乘一次缩放，否则倍率变化会
            // 每帧重画粗细/圆角，手柄与芯线也会朝不同方向偏移，看起来就是抖动。
            TimelinePlayheadGeometry geometry = TimelineViewportNavigation.ResolvePlayheadGeometry(
                playheadFixedToViewport, playheadX, bodyWidth, cameraZoom);

            // ── 芯线 ────────────────────────────────────────
            painter.fillColor = PlayheadCoreColor;
            painter.BeginPath();
            painter.MoveTo(new Vector2(geometry.CoreLeft, 0f));
            painter.LineTo(new Vector2(geometry.CoreLeft + geometry.CoreWidth, 0f));
            painter.LineTo(new Vector2(geometry.CoreLeft + geometry.CoreWidth, playheadHeight));
            painter.LineTo(new Vector2(geometry.CoreLeft, playheadHeight));
            painter.ClosePath();
            painter.Fill();

            // ── 顶部手柄 ────────────────────────────────────
            painter.fillColor = PlayheadHandleColor;
            RoundRect(painter, geometry.HandleLeft, 0f, geometry.HandleWidth,
                geometry.HandleHeight, geometry.CornerRadius);
            painter.Fill();
        }
        /// <summary>圆角矩形路径（只建路径，不 Fill —— 调用方决定描边还是填充）。</summary>
        /// <summary>小到看不出圆角的块只画四条直边，避免为不可见的弧线细分路径。</summary>
        private static void RectPath(Painter2D painter, float x, float y, float width, float height)
        {
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, y));
            painter.LineTo(new Vector2(x + width, y));
            painter.LineTo(new Vector2(x + width, y + height));
            painter.LineTo(new Vector2(x, y + height));
            painter.ClosePath();
        }

        private static void RoundRect(Painter2D painter, float x, float y,
            float width, float height, float radius)
        {
            float r = Mathf.Min(radius, Mathf.Min(width, height) * 0.5f);
            painter.BeginPath();
            painter.MoveTo(new Vector2(x + r, y));
            painter.LineTo(new Vector2(x + width - r, y));
            painter.ArcTo(new Vector2(x + width, y), new Vector2(x + width, y + r), r);
            painter.LineTo(new Vector2(x + width, y + height - r));
            painter.ArcTo(new Vector2(x + width, y + height), new Vector2(x + width - r, y + height), r);
            painter.LineTo(new Vector2(x + r, y + height));
            painter.ArcTo(new Vector2(x, y + height), new Vector2(x, y + height - r), r);
            painter.LineTo(new Vector2(x, y + r));
            painter.ArcTo(new Vector2(x, y), new Vector2(x + r, y), r);
            painter.ClosePath();
        }

        // ── 播放头版式 ──────────────────────────────────────
        private const float PlayheadCoreWidth = 2f;
        /// <summary>芯线颜色。近白的淡紫，做光的「光源」。</summary>
        private static readonly Color PlayheadCoreColor = new Color(0.949f, 0.918f, 1f, 1f);
        /// <summary>手柄颜色。和芯线同色 —— 手柄是播放头的抓取区，看起来要是一体的。</summary>
        private static readonly Color PlayheadHandleColor = new Color(0.949f, 0.918f, 1f, 1f);
        private const float PlayheadHandleWidth = 11f;
        private const float PlayheadHandleHeight = 9f;

        /// <summary>
        /// 每帧同步一次数据。**照抄，不算数。**
        ///
        /// 摊平逻辑仍然归 EditorTimelineView 的 CollectRuler()：那是一堆按格、
        /// 按缩放、按缓存的数学，搬过来只会多一处要维护的真相。这里只把结果拉过来，
        /// 并判断有没有变。
        /// </summary>
        internal void Refresh(EditorTimelineView timeline)
        {
            if (root == null || timeline == null || !visible)
            {
                return;
            }

            // **行号 / 行线单独判脏。** 纵向滚动时横向数据（RulerLines）完全不变，
            // 走下面那套判等会直接早退，行号就会跟着不动。
            RefreshRowRuler(timeline.ViewportSnapshot);

            System.Collections.Generic.List<EditorTimelineView.RulerLine> lines = timeline.RulerLines;
            System.Collections.Generic.List<EditorTimelineView.RulerTick> ticks = timeline.RulerTicks;
            if (lines == null || ticks == null)
            {
                return;
            }

            bool changed = dirty
                || gridXs.Count != lines.Count
                || tickXs.Count != ticks.Count;

            if (!changed)
            {
                // 数量一样还要比内容 —— 滚动时数量常常不变、位置全变了。
                for (int i = 0; i < lines.Count && !changed; i++)
                {
                    if (!Mathf.Approximately(gridXs[i], lines[i].X))
                    {
                        changed = true;
                    }
                }
                for (int i = 0; i < ticks.Count && !changed; i++)
                {
                    if (!Mathf.Approximately(tickXs[i], ticks[i].X)
                        || !string.Equals(tickTexts[i], ticks[i].Label, System.StringComparison.Ordinal))
                    {
                        changed = true;
                    }
                }
            }

            if (!changed)
            {
                return;
            }

            // **整组平移：能用 `translate` 就别重画。**
            //
            // 时间轴滚动时格线和刻度是**刚体平移**——它们的间距、顺序、
            // 文字全不变，只是整体挪了 dx。而原来的做法是每帧把几百个
            // X 坐标重新塞进列表、`MarkDirtyRepaint` 让 Painter2D 全部
            // 重新三角化 —— 实测滚动窗口的 `UIElementsRepaintPanels`
            // 是 1.51ms，静止时只有 0.05ms。
            //
            // 判据：数量不变 + 每一项都正好移动了同一个 dx + 刻度文字没变。
            // **首元素必须还是同一条线**，否则说明左边界出去了一条、右边
            // 进来一条（集合换了，不是平移）。
            float shift = 0f;
            if (IsPureShift(lines, ticks, out shift))
            {
                ApplyGridShift(shift);
                if (PreviewDiagnostics.Enabled)
                {
                    PreviewDiagnostics.RecordFlag("Canvas.GridShift", 1);
                }
                return;
            }

            if (PreviewDiagnostics.Enabled)
            {
                PreviewDiagnostics.RecordFlag("Canvas.GridShift", 0);
            }

            dirty = false;

            gridXs.Clear();
            for (int i = 0; i < lines.Count; i++)
            {
                gridXs.Add(lines[i].X);
            }

            tickXs.Clear();
            tickTexts.Clear();
            for (int i = 0; i < ticks.Count; i++)
            {
                tickXs.Add(ticks[i].X);
                tickTexts.Add(ticks[i].Label);
            }

            SyncTickLabels();

            // 重画的时候平移量必须归零：新坐标是**绝对**的，还挂着旧偏移会双倍位移。
            // **不要先手动清 `gridOffset`** —— `ApplyGridShift` 靠它判等，
            // 提前清零会让它以为"已经是 0"而直接早退，那一层的 translate 就留在旧值上。
            ApplyGridShift(0f);

            // **手工标脏。** generateVisualContent 只在这个元素被标记为脏时重跑，
            // 而这里改的是 C# 列表、元素本身没变 —— 不标就永远画第一帧的样子。
            gridLayer.MarkDirtyRepaint();
            tickLayer.MarkDirtyRepaint();
        }

        /// <summary>当前挂在线条三层的横向平移量。0 表示坐标就是绝对位置。</summary>
        private float gridOffset;

        /// <summary>
        /// 这次变化是不是「整组一起平移了 shift 像素」。
        ///
        /// 和 `gridXs` / `tickXs`（上一次**真正重画**时的坐标）比，
        /// 不是和上一帧的平移结果比 —— 所以平移量是绝对偏移，不会累积漂移。
        /// </summary>
        private bool IsPureShift(
            System.Collections.Generic.List<EditorTimelineView.RulerLine> lines,
            System.Collections.Generic.List<EditorTimelineView.RulerTick> ticks,
            out float shift)
        {
            shift = 0f;
            if (dirty || gridXs.Count != lines.Count || tickXs.Count != ticks.Count)
            {
                return false;
            }
            if (lines.Count == 0 && ticks.Count == 0)
            {
                return false;
            }

            if (lines.Count > 0)
            {
                shift = lines[0].X - gridXs[0];
            }
            else
            {
                shift = ticks[0].X - tickXs[0];
            }

            for (int i = 0; i < lines.Count; i++)
            {
                if (!Mathf.Approximately(gridXs[i] + shift, lines[i].X))
                {
                    return false;
                }
            }
            for (int i = 0; i < ticks.Count; i++)
            {
                if (!Mathf.Approximately(tickXs[i] + shift, ticks[i].X)
                    || !string.Equals(tickTexts[i], ticks[i].Label, System.StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 把格线 / 齿标 / 刻度文字三层一起挪过去。
        ///
        /// 三层都要挪：只挪线不挪字，刻度数字会和齿标错开。
        /// 平移不进布局（`ApplyStyleTranslate` 只写 `transformData.translate`），
        /// 这是它能省下重绘的原因。
        /// </summary>
        private void ApplyGridShift(float shift)
        {
            if (Mathf.Approximately(gridOffset, shift))
            {
                return;
            }
            gridOffset = shift;
            Translate translate = new Translate(shift, 0f);
            if (gridLayer != null) { gridLayer.style.translate = translate; }
            if (tickLayer != null) { tickLayer.style.translate = translate; }
            if (labelLayer != null) { labelLayer.style.translate = translate; }
        }

        /// <summary>
        /// 刻度标签。和 uGUI 一样用池：一屏最多几十个，**不要每次删了重建**
        /// （UITK 里 Clear() 加新建几十个元素每帧跑，主线程会卡）。
        /// </summary>
        private void SyncTickLabels()
        {
            while (tickLabels.Count < tickXs.Count)
            {
                Label label = new Label(string.Empty);
                label.name = "TickLabel" + tickLabels.Count;
                label.style.position = Position.Absolute;
                label.style.width = 56f;
                label.style.height = 16f;
                label.style.fontSize = 10f;
                label.style.color = UiTheme.Current.TextPrimary;
                label.style.unityTextAlign = TextAnchor.MiddleLeft;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.pickingMode = PickingMode.Ignore;
                label.style.display = DisplayStyle.None;
                labelLayer.Add(label);
                tickLabels.Add(label);
            }

            float zoom = Mathf.Max(0.001f, cameraZoom);
            float labelWidth = 56f * zoom;
            float labelHeight = 16f * zoom;
            float fontSize = 10f * zoom;
            for (int i = 0; i < tickLabels.Count; i++)
            {
                Label label = tickLabels[i];
                if (i >= tickXs.Count)
                {
                    if (label.style.display != DisplayStyle.None)
                    {
                        label.style.display = DisplayStyle.None;
                    }
                    continue;
                }
                if (label.style.display != DisplayStyle.Flex)
                {
                    label.style.display = DisplayStyle.Flex;
                }
                label.style.width = labelWidth;
                label.style.height = labelHeight;
                label.style.fontSize = fontSize;
                label.text = tickTexts[i];
                // 标签贴在齿标右边 3 像素、顶到标尺上沿下 1 像素（随镜头缩放）。
                label.style.left = tickXs[i] + 3f * zoom;
                label.style.top = 1f * zoom;
            }
        }

        // ── 纵向行号条 / 行线 ──────────────────────────────────
        //
        // 数据只有一份来源：`TimelineViewport`（`ContentYToViewportY`）。
        // 画布这边只按它算「这一屏有哪些行」，不另外维护一套「行号 → Y」。

        /// <summary>
        /// 行号 / 行线变了就重算。**判据只看纵向那三项** ——
        /// 横向滚动、缩放、数据变化都不影响行号位置。
        /// </summary>
        private void RefreshRowRuler(TimelineViewport coord)
        {
            if (rowLineLayer == null)
            {
                return;
            }

            float stride = Mathf.Max(1f, coord.RowStride);
            if (!float.IsNaN(rowCacheScroll)
                && Mathf.Approximately(coord.VerticalScrollOffset, rowCacheScroll)
                && Mathf.Approximately(stride, rowCacheStride)
                && Mathf.Approximately(bodyHeight, rowCacheHeight)
                && Mathf.Approximately(rulerHeight, rowCacheRulerHeight))
            {
                return;
            }

            rowCacheScroll = coord.VerticalScrollOffset;
            rowCacheStride = stride;
            rowCacheHeight = bodyHeight;
            rowCacheRulerHeight = rulerHeight;

            rowLineLayer.MarkDirtyRepaint();
            SyncRowLabels(coord, stride);
        }

        /// <summary>每行底边一条横线，从视口左缘铺到右缘。</summary>
        private void DrawRowLines(Painter2D painter)
        {
            if (rowCacheStride < 0f || bodyHeight <= rulerHeight)
            {
                return;
            }

            float stride = rowCacheStride;
            TimelineRowRange rows =
                TimelineViewportNavigation.VisibleRowRange(rowCacheScroll, rulerHeight, bodyHeight, stride);
            if (rows.IsEmpty)
            {
                return;
            }

            float lineWidth = Mathf.Max(0.1f, cameraZoom);
            painter.strokeColor = RowLineColor;
            painter.lineWidth = lineWidth;
            painter.lineCap = LineCap.Butt;
            painter.BeginPath();
            bool any = false;
            for (int i = 0; i < rows.Count; i++)
            {
                int row = rows.FirstRow + i;
                float y = rulerHeight + (row + 1f) * stride - rowCacheScroll;
                if (y <= rulerHeight)
                {
                    continue;
                }
                if (y > bodyHeight)
                {
                    break;
                }
                painter.MoveTo(new Vector2(0f, y - lineWidth * 0.5f));
                painter.LineTo(new Vector2(bodyWidth, y - lineWidth * 0.5f));
                any = true;
            }

            if (any)
            {
                painter.Stroke();
            }
        }

        /// <summary>
        /// 行号条上的数字。**池化**：滚动时每帧都换文字，删了重建会让主线程卡。
        /// 原点上方行号为负，下方为正；上下都不钳边界。内部行号从 0 起，显示时加 1。
        /// </summary>
        private void SyncRowLabels(TimelineViewport coord, float stride)
        {
            if (rowGutterLayer == null)
            {
                return;
            }

            TimelineRowRange rows =
                TimelineViewportNavigation.VisibleRowRange(coord.VerticalScrollOffset, rulerHeight, bodyHeight, stride);
            int first = rows.FirstRow;
            int count = rows.Count;
            float zoom = Mathf.Max(0.001f, cameraZoom);

            while (rowLabels.Count < count)
            {
                Label label = new Label(string.Empty);
                label.name = "RowLabel" + rowLabels.Count;
                label.style.position = Position.Absolute;
                label.style.left = 4f * zoom;
                label.style.width = rowGutterWidth - 12f * zoom;
                label.style.fontSize = 10f * zoom;
                label.style.color = UiTheme.Current.TextMuted;
                label.style.unityTextAlign = TextAnchor.MiddleRight;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.pickingMode = PickingMode.Ignore;
                label.style.display = DisplayStyle.None;
                rowGutterLayer.Add(label);
                rowLabels.Add(label);
            }

            for (int i = 0; i < rowLabels.Count; i++)
            {
                Label label = rowLabels[i];
                if (i >= count)
                {
                    if (label.style.display != DisplayStyle.None)
                    {
                        label.style.display = DisplayStyle.None;
                    }
                    continue;
                }

                label.style.left = 4f * zoom;
                label.style.width = rowGutterWidth - 12f * zoom;
                label.style.fontSize = 10f * zoom;
                int row = first + i;
                float top = rulerHeight + row * stride - coord.VerticalScrollOffset;
                float bottom = top + stride;
                if (bottom <= rulerHeight + 0.5f * zoom)
                {
                    if (label.style.display != DisplayStyle.None)
                    {
                        label.style.display = DisplayStyle.None;
                    }
                    continue;
                }

                if (label.style.display != DisplayStyle.Flex)
                {
                    label.style.display = DisplayStyle.Flex;
                }

                // 上半截滚进标尺带时夹住，别让数字从标尺上面冒出来。
                float clampedTop = Mathf.Max(top, rulerHeight);
                label.text = (row + 1).ToString();
                label.style.top = clampedTop;
                label.style.height = Mathf.Max(1f * zoom, bottom - clampedTop);
            }
        }

        // ── 事件面板 ────────────────────────────────────────────

        private readonly List<HeaderButtonDraw> pendingPaletteButtons =
            new List<HeaderButtonDraw>();
        private readonly List<HeaderButtonDraw> paletteButtons =
            new List<HeaderButtonDraw>();
        private int pendingPaletteCount;
        private readonly List<VisualElement> paletteViews = new List<VisualElement>();
        private readonly List<VisualElement> paletteIcons = new List<VisualElement>();

        internal void BeginPalette()
        {
            pendingPaletteCount = 0;
        }

        internal void AddPaletteButton(string typeKey, float left, float top,
            float width, float height, Sprite icon, string tip)
        {
            HeaderButtonDraw draw;
            if (pendingPaletteCount < pendingPaletteButtons.Count)
            {
                draw = pendingPaletteButtons[pendingPaletteCount];
            }
            else
            {
                draw = new HeaderButtonDraw();
                pendingPaletteButtons.Add(draw);
            }
            draw.Key = typeKey;
            draw.Left = left;
            draw.Top = top;
            draw.Width = width;
            draw.Height = height;
            draw.Icon = icon;
            draw.Tint = Color.white;
            draw.Active = true;
            draw.Tip = tip;
            pendingPaletteButtons[pendingPaletteCount] = draw;
            pendingPaletteCount++;
        }

        internal void SubmitPalette()
        {
            if (paletteLayer == null)
            {
                return;
            }
            bool changed = paletteButtons.Count != pendingPaletteCount;
            if (!changed)
            {
                for (int i = 0; i < pendingPaletteCount; i++)
                {
                    HeaderButtonDraw a = paletteButtons[i];
                    HeaderButtonDraw b = pendingPaletteButtons[i];
                    if (!string.Equals(a.Key, b.Key, StringComparison.Ordinal)
                        || !Mathf.Approximately(a.Left, b.Left)
                        || !Mathf.Approximately(a.Top, b.Top)
                        || !Mathf.Approximately(a.Width, b.Width)
                        || !Mathf.Approximately(a.Height, b.Height)
                        || !ReferenceEquals(a.Icon, b.Icon))
                    {
                        changed = true;
                        break;
                    }
                }
            }
            if (!changed)
            {
                return;
            }
            paletteButtons.Clear();
            for (int i = 0; i < pendingPaletteCount; i++)
            {
                paletteButtons.Add(pendingPaletteButtons[i]);
            }
            SyncPaletteViews();
        }

        /// <summary>事件面板的按钮元素池。60 来个，建一次之后只改位置和图标。</summary>
        private void SyncPaletteViews()
        {
            while (paletteViews.Count < paletteButtons.Count)
            {
                int slot = paletteViews.Count;
                VisualElement view = new VisualElement { name = "Palette" + slot };
                view.style.position = Position.Absolute;
                view.pickingMode = PickingMode.Position;
                view.RegisterCallback<ClickEvent>(delegate (ClickEvent evt)
                {
                    VisualElement target = evt.currentTarget as VisualElement;
                    if (target == null)
                    {
                        return;
                    }
                    int index;
                    if (!int.TryParse(target.name.Replace("Palette", string.Empty), out index)
                        || index < 0 || index >= paletteButtons.Count)
                    {
                        return;
                    }
                    Action<string> handler = PaletteSlotClicked;
                    if (handler != null)
                    {
                        handler(paletteButtons[index].Key);
                    }
                    evt.StopPropagation();
                });
                view.RegisterCallback<PointerEnterEvent>(delegate (PointerEnterEvent evt)
                {
                    VisualElement target = evt.currentTarget as VisualElement;
                    int index;
                    if (target != null
                        && int.TryParse(target.name.Replace("Palette", string.Empty), out index)
                        && index >= 0 && index < paletteButtons.Count)
                    {
                        ShowTipAt(paletteButtons[index].Tip, paletteButtons[index].Left,
                            paletteButtons[index].Top + paletteButtons[index].Height);
                    }
                });
                view.RegisterCallback<PointerLeaveEvent>(delegate (PointerLeaveEvent evt)
                {
                    HideTip();
                });

                // 图标几乎铺满整颗按钮（只留 2px），留得越多位图被压得越狠。
                // **必须设 `backgroundSize = Contain`**：默认是拉伸填满，
                // 图标本身不是正方形，拉伸之后再缩就会糊成一片。
                VisualElement icon = new VisualElement();
                icon.style.position = Position.Absolute;
                icon.style.left = 2f;
                icon.style.top = 2f;
                icon.style.right = 2f;
                icon.style.bottom = 2f;
                icon.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                icon.pickingMode = PickingMode.Ignore;
                view.Add(icon);

                paletteLayer.Add(view);
                paletteViews.Add(view);
                paletteIcons.Add(icon);
            }

            for (int i = 0; i < paletteViews.Count; i++)
            {
                VisualElement view = paletteViews[i];
                VisualElement icon = paletteIcons[i];
                if (i >= paletteButtons.Count)
                {
                    if (view.style.display != DisplayStyle.None)
                    {
                        view.style.display = DisplayStyle.None;
                    }
                    continue;
                }
                HeaderButtonDraw draw = paletteButtons[i];
                if (view.style.display != DisplayStyle.Flex)
                {
                    view.style.display = DisplayStyle.Flex;
                }
                view.style.left = draw.Left;
                view.style.top = draw.Top;
                view.style.width = draw.Width;
                view.style.height = draw.Height;
                view.style.backgroundColor = UiTheme.Current.SurfaceWell;
                if (draw.Icon != null)
                {
                    icon.style.backgroundImage = Background.FromSprite(draw.Icon);
                    icon.style.unityBackgroundImageTintColor = Color.white;
                }
                else
                {
                    icon.style.backgroundImage = StyleKeyword.None;
                }
            }
        }

        /// <summary>事件面板某颗被点：参数是事件类型的名字（`LevelEventType.ToString()`）。</summary>
        internal Action<string> PaletteSlotClicked;

        // ── 跳转栏 ──────────────────────────────────────────────

        /// <summary>
        /// 跳转栏：格号输入框 + 跳转按钮。
        ///
        /// **输入框必须是真 `TextField`** —— 手写一个「看起来像输入框的框」
        /// 拿不到焦点、光标、退格，和 uGUI 那版差得远。
        /// 焦点那条线还要接 `UiToolkitHost.HasFocusedTextField()`，
        /// 否则在这儿按退格会把选中的格删掉（技能里那条硬教训）。
        /// </summary>
        internal void SetJumpBar(float left, float top, float fieldWidth, float fieldHeight,
            Sprite jumpIcon)
        {
            if (jumpLayer == null)
            {
                return;
            }
            if (jumpField == null)
            {
                jumpField = new TextField();
                jumpField.name = "JumpField";
                jumpField.style.position = Position.Absolute;
                UiToolkitHost.StyleTextField(jumpField);
                jumpField.style.height = fieldHeight;
                jumpField.style.fontSize = 12.5f;
                try
                {
                    jumpField.textEdition.placeholder = "格号";
                    jumpField.textEdition.hidePlaceholderOnFocus = true;
                }
                catch (Exception exception)
                {
                    UiToolkitHost.Log("跳转栏占位文字打不上：" + exception.Message);
                }
                // 数字键盘：只收整数，最长 5 位（和 uGUI 版一致）。
                jumpField.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
                {
                    if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                    {
                        Action<string> handler = JumpSubmitted;
                        if (handler != null)
                        {
                            handler(jumpField.value);
                        }
                        evt.StopPropagation();
                    }
                });
                jumpLayer.Add(jumpField);

                Button jumpButton = new Button();
                jumpButton.name = "JumpButton";
                jumpButton.style.position = Position.Absolute;
                jumpButton.style.width = 32f;
                jumpButton.style.height = 29f;
                jumpButton.style.backgroundColor = UiTheme.Current.SurfacePage;
                jumpButton.clicked += delegate
                {
                    Action<string> handler = JumpSubmitted;
                    if (handler != null && jumpField != null)
                    {
                        handler(jumpField.value);
                    }
                };
                jumpLayer.Add(jumpButton);

                if (jumpIcon != null)
                {
                    VisualElement icon = new VisualElement();
                    icon.style.position = Position.Absolute;
                    icon.style.left = 7f;
                    icon.style.top = 6f;
                    icon.style.width = 18f;
                    icon.style.height = 16f;
                    icon.style.backgroundImage = Background.FromSprite(jumpIcon);
                    icon.style.unityBackgroundImageTintColor = UiTheme.Current.TextSecondary;
                    icon.pickingMode = PickingMode.Ignore;
                    jumpButton.Add(icon);
                }
            }

            jumpField.style.left = left;
            jumpField.style.top = top;
            jumpField.style.width = fieldWidth;

            VisualElement button = jumpLayer.Q("JumpButton");
            if (button != null)
            {
                button.style.left = left + fieldWidth + 4f;
                button.style.top = top;
            }
        }

        /// <summary>
        /// 鼠标停到某颗按钮上：把它的说明摆出来。
        ///
        /// 位置 = 按钮左下外扩一点，并且**限制在屏幕内** —— 右边那几颗
        /// （缩放、车道）贴着屏幕右缘，气泡往右铺会整个跑到屏幕外。
        /// </summary>
        private void ShowTipFor(VisualElement view)
        {
            if (tipLayer == null || tipLabel == null)
            {
                return;
            }
            string key = view.name.Replace("HeaderButton", string.Empty);
            int index;
            if (!int.TryParse(key, out index) || index < 0 || index >= headerButtons.Count)
            {
                return;
            }
            HeaderButtonDraw draw = headerButtons[index];
            if (string.IsNullOrEmpty(draw.Tip))
            {
                return;
            }

            hotButtonKey = draw.Key;
            tipLabel.text = draw.Tip;

            // 气泡按文字量宽：先给一个宽松上限，量完再定。
            float maxWidth = 260f;
            Vector2 measured = tipLabel.MeasureTextSize(draw.Tip, 0f,
                VisualElement.MeasureMode.Undefined, maxWidth,
                VisualElement.MeasureMode.Undefined);
            float textWidth = Mathf.Ceil(Mathf.Min(measured.x, maxWidth)) + 12f;

            VisualElement body = tipLayer.Q("TipBody");
            if (body != null)
            {
                body.style.width = textWidth;
            }
            tipLabel.style.width = textWidth;

            // **坐标一律用画布级绝对坐标。**
            //
            // `tipLayer` 挂在 `windowLayer` 上，和标题行/按钮层同一坐标系
            // （都是「1920×1080 设计空间的左上原点」）。所以气泡位置直接
            // = 按钮在该空间里的位置，不需要再加层偏移。
            // 按钮的绝对位置 = 标题层原点 + 按钮在层内的位置。
            float tipX = bodyLeft + draw.Left;
            float tipY = bodyTop - headerHeight + draw.Top + draw.Height + 4f;

            // 右缘夹紧：气泡不能探出时间轴那块宽度之外（否则会压到左栏上）。
            float maxRight = bodyLeft + bodyWidth;
            tipX = Mathf.Max(4f, Mathf.Min(tipX, maxRight - textWidth - 4f));

            tipLayer.style.left = tipX;
            tipLayer.style.top = tipY;
            tipLayer.style.width = textWidth;
            tipLayer.style.height = 20f;
            tipLayer.style.display = DisplayStyle.Flex;
            tipVisible = true;
        }

        /// <summary>按「文字 + 按钮左下角」直接摆气泡（事件面板用）。</summary>
        private void ShowTipAt(string text, float left, float bottom)
        {
            if (tipLayer == null || tipLabel == null || string.IsNullOrEmpty(text))
            {
                return;
            }
            tipLabel.text = text;
            float maxWidth = 260f;
            Vector2 measured = tipLabel.MeasureTextSize(text, 0f,
                VisualElement.MeasureMode.Undefined, maxWidth,
                VisualElement.MeasureMode.Undefined);
            float textWidth = Mathf.Ceil(Mathf.Min(measured.x, maxWidth)) + 12f;
            VisualElement body = tipLayer.Q("TipBody");
            if (body != null)
            {
                body.style.width = textWidth;
            }
            tipLabel.style.width = textWidth;
            float tipX = bodyLeft + left;
            float tipY = bodyTop - headerHeight + bottom + 4f;
            float maxRight = bodyLeft + bodyWidth;
            tipX = Mathf.Max(4f, Mathf.Min(tipX, maxRight - textWidth - 4f));
            tipLayer.style.left = tipX;
            tipLayer.style.top = tipY;
            tipLayer.style.width = textWidth;
            tipLayer.style.height = 20f;
            tipLayer.style.display = DisplayStyle.Flex;
            tipVisible = true;
        }

        /// <summary>收起提示。</summary>
        private void HideTip()
        {
            hotButtonKey = null;
            tipVisible = false;
            if (tipLayer != null)
            {
                tipLayer.style.display = DisplayStyle.None;
            }
        }

        /// <summary>开一批标题行按钮。</summary>
        internal void BeginHeaderButtons()
        {
            pendingHeaderButtonCount = 0;
        }

        /// <summary>加一颗。位置/图标/染色/开关态全由调用方算好。</summary>
        internal void AddHeaderButton(string key, float left, float top, float width,
            float height, Sprite icon, Color tint, bool active, string tip)
        {
            HeaderButtonDraw draw;
            if (pendingHeaderButtonCount < pendingHeaderButtons.Count)
            {
                draw = pendingHeaderButtons[pendingHeaderButtonCount];
            }
            else
            {
                draw = new HeaderButtonDraw();
                pendingHeaderButtons.Add(draw);
            }
            draw.Key = key;
            draw.Left = left;
            draw.Top = top;
            draw.Width = width;
            draw.Height = height;
            draw.Icon = icon;
            draw.Tint = tint;
            draw.Active = active;
            draw.Tip = tip;
            // 结构体：改完必须写回。
            pendingHeaderButtons[pendingHeaderButtonCount] = draw;
            pendingHeaderButtonCount++;
        }

        /// <summary>提交这一批。内容没变就不动 DOM。</summary>
        internal void SubmitHeaderButtons()
        {
            if (headerButtonLayer == null)
            {
                return;
            }
            bool changed = headerButtons.Count != pendingHeaderButtonCount;
            if (!changed)
            {
                for (int i = 0; i < pendingHeaderButtonCount; i++)
                {
                    HeaderButtonDraw a = headerButtons[i];
                    HeaderButtonDraw b = pendingHeaderButtons[i];
                    if (!string.Equals(a.Key, b.Key, StringComparison.Ordinal)
                        || !Mathf.Approximately(a.Left, b.Left)
                        || !Mathf.Approximately(a.Top, b.Top)
                        || !Mathf.Approximately(a.Width, b.Width)
                        || !Mathf.Approximately(a.Height, b.Height)
                        || a.Active != b.Active
                        || a.Tint != b.Tint
                        || !ReferenceEquals(a.Icon, b.Icon))
                    {
                        changed = true;
                        break;
                    }
                }
            }
            if (!changed)
            {
                return;
            }
            headerButtons.Clear();
            for (int i = 0; i < pendingHeaderButtonCount; i++)
            {
                headerButtons.Add(pendingHeaderButtons[i]);
            }
            SyncHeaderButtonViews();
        }

        /// <summary>
        /// 按钮元素池。**只建不销毁** —— 车道数固定 7、模式开关 7 颗、缩放 3 颗，
        /// 总共就十七八个，建一次就够，之后只改位置和图标。
        /// </summary>
        private void SyncHeaderButtonViews()
        {
            while (headerButtonViews.Count < headerButtons.Count)
            {
                int slot = headerButtonViews.Count;
                VisualElement view = new VisualElement { name = "HeaderButton" + slot };
                view.style.position = Position.Absolute;
                // **必须 eating 点击。** 父层 Ignore，这里要 PickingMode.Position，
                // 否则点下去会穿透到下面（时间轴视图）→ 变成拖动视图。
                view.pickingMode = PickingMode.Position;
                // 圆角：没有主题样式表，`borderRadius` 得自己上。
                // **悬停提示走 UITK 自己的事件。** uGUI 的 `UiHoverTip` 靠
                // `IPointerEnterHandler`，而 UITK 元素不是 uGUI 对象 —— 那套挂不上。
                view.RegisterCallback<PointerEnterEvent>(delegate (PointerEnterEvent evt)
                {
                    VisualElement target = evt.currentTarget as VisualElement;
                    if (target == null)
                    {
                        return;
                    }
                    ShowTipFor(target);
                });
                view.RegisterCallback<PointerLeaveEvent>(delegate (PointerLeaveEvent evt)
                {
                    HideTip();
                });

                view.RegisterCallback<ClickEvent>(delegate (ClickEvent evt)
                {
                    VisualElement target = evt.currentTarget as VisualElement;
                    if (target == null)
                    {
                        return;
                    }
                    string key = target.name.Replace("HeaderButton", string.Empty);
                    int index;
                    if (!int.TryParse(key, out index) || index < 0 || index >= headerButtons.Count)
                    {
                        return;
                    }
                    Action<string> handler = HeaderButtonClicked;
                    if (handler != null)
                    {
                        handler(headerButtons[index].Key);
                    }
                    // 吃掉事件，别让它继续传到时间轴。
                    evt.StopPropagation();
                });

                VisualElement icon = new VisualElement();
                icon.style.position = Position.Absolute;
                icon.style.left = 5f;
                icon.style.top = 6f;
                icon.style.width = 18f;
                icon.style.height = 16f;
                icon.pickingMode = PickingMode.Ignore;
                view.Add(icon);

                headerButtonLayer.Add(view);
                headerButtonViews.Add(view);
                headerButtonIcons.Add(icon);
            }

            for (int i = 0; i < headerButtonViews.Count; i++)
            {
                VisualElement view = headerButtonViews[i];
                VisualElement icon = headerButtonIcons[i];
                if (i >= headerButtons.Count)
                {
                    if (view.style.display != DisplayStyle.None)
                    {
                        view.style.display = DisplayStyle.None;
                    }
                    continue;
                }
                HeaderButtonDraw draw = headerButtons[i];
                if (view.style.display != DisplayStyle.Flex)
                {
                    view.style.display = DisplayStyle.Flex;
                }
                view.style.left = draw.Left;
                view.style.top = draw.Top;
                view.style.width = draw.Width;
                view.style.height = draw.Height;
                view.style.backgroundColor = draw.Active
                    ? UiTheme.Current.SelectedFill
                    : UiTheme.Current.SurfacePage;

                if (draw.Icon != null)
                {
                    // 同一个坑：块上的图标也不能拉伸填满，否则非正方形的图标会变形。
                    icon.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                        icon.style.backgroundImage = Background.FromSprite(draw.Icon);
                    icon.style.unityBackgroundImageTintColor = draw.Tint;
                }
                else
                {
                    icon.style.backgroundImage = StyleKeyword.None;
                }
            }
        }

        /// <summary>
        /// 三个读数的文字。**变化才写** —— 时间读数每帧都在走，
        /// 无条件赋值会让整块 UI 每帧重建文本几何。
        /// </summary>
        internal void SetReadouts(string timeText, string summaryText, string zoomText)
        {
            if (timeLabel != null && !string.Equals(timeText, lastTimeText, StringComparison.Ordinal))
            {
                lastTimeText = timeText;
                timeLabel.text = timeText ?? string.Empty;
            }
            if (summaryLabel != null
                && !string.Equals(summaryText, lastSummaryText, StringComparison.Ordinal))
            {
                lastSummaryText = summaryText;
                summaryLabel.text = summaryText ?? string.Empty;
            }
            if (zoomLabel != null
                && !string.Equals(zoomText, lastZoomText, StringComparison.Ordinal))
            {
                lastZoomText = zoomText;
                zoomLabel.text = zoomText ?? string.Empty;
            }
        }

        /// <summary>
        /// 标题行宽度变了：三个读数按 uGUI 版那套位置重摆。
        ///
        /// 时间读数在**正中间**（用户要求，它是这一行的视觉锚点）；
        /// 缩放在右端；摘要在两者之间的空档里、右对齐贴住时间读数。
        /// </summary>
        private void LayoutHeaderReadouts()
        {
            if (timeLabel == null)
            {
                return;
            }
            const float timeWidth = 240f;
            const float stepSize = 28f;
            const float laneSize = 26f;
            const float laneGap = 4f;
            int laneCount = EditorTimelineView.LaneCount;
            float lanesWidth = laneCount * laneSize + (laneCount - 1) * laneGap;

            float width = headerBarWidth;
            float zoomInX = width - 16f - stepSize;
            float zoomOutX = zoomInX - 4f - stepSize;
            float rewindX = zoomOutX - 16f - 32f;
            float zoomTextX = rewindX - 12f - 52f;
            float lanesX = zoomTextX - 20f - lanesWidth;

            float timeX = Mathf.Max(200f, (width - timeWidth) * 0.5f);
            timeLabel.style.left = timeX;
            timeLabel.style.width = timeWidth;

            zoomLabel.style.left = Mathf.Max(0f, zoomTextX);
            zoomLabel.style.width = 52f;

            // 摘要让开「分组铅笔」那一格（358+32），再留 8 的缝。
            float summaryLeft = 398f;
            summaryLabel.style.left = summaryLeft;
            summaryLabel.style.width = Mathf.Max(60f, timeX - 12f - summaryLeft);
        }

        /// <summary>
        /// 面板尺寸变了：重贴整块画布。
        ///
        /// **必须由 EditorTimelineView 在重排时调** —— 拖时间轴高度会改视口尺寸，
        /// 不主动改就永远停在建它那一刻的大小（参数栏踩过同一个坑）。
        /// </summary>
        internal void SetRect(float x, float y, float w, float h, float header, float zoom,
            float headerBarLeft, float headerBarWidth)
        {
            if (root == null)
            {
                return;
            }

            // **这里不能早退。**
            //
            // 第一版抄了「尺寸没变就 return」，结果第一次调用就命中了：
            // `Build` 里已经把 `bodyWidth` 设成了同一个值，于是
            // `LayoutHeaderReadouts()` 从来没跑过，三个读数的 `left` 停在默认 0，
            // 全堆在左上角（实测就是「靠最左重叠」）。
            //
            // 现在拆成两段：**标题行布局每次都算**（三行样式赋值，可忽略），
            // 只有重绘那些昂贵动作才看尺寸有没有变。
            if (header > 0f)
            {
                headerHeight = header;
            }

            zoom = TimelineViewportNavigation.ClampCameraZoom(zoom);
            bool zoomChanged = !Mathf.Approximately(cameraZoom, zoom);
            if (zoomChanged)
            {
                cameraZoom = zoom;
                rulerHeight = TimelineViewport.DefaultRulerHeight * zoom;
                rowGutterWidth = EditorTimelineView.RowGutterWidth * zoom;
                rowCacheHeight = -1f;
                rowCacheStride = -1f;
                rowCacheRulerHeight = -1f;
                dirty = true;
                // 块文字/图标挂在独立 Label 层：它们按当前镜头字号和边距排版。
                // 倍率变化当帧就重排，避免等下一次块重绑才追上。
                SyncBlockDecorations();
                if (blockLayer != null)
                {
                    blockLayer.MarkDirtyRepaint();
                }
            }

            bool sizeChanged = !Mathf.Approximately(bodyWidth, w)
                || !Mathf.Approximately(bodyHeight, h);
            bodyWidth = w;
            bodyHeight = h;
            bodyLeft = x;
            bodyTop = y;
            this.headerBarLeft = headerBarLeft;
            this.headerBarWidth = Mathf.Max(0f, headerBarWidth);

            root.style.left = x;
            root.style.top = y;
            root.style.width = w;
            root.style.height = h;

            // 标题行跟着走，它在视口**上面**那一条。
            //
            // **这四层必须一起写。** 它们都是「挂在宿主层、坐标 = 视口顶 − headerHeight」
            // 的那一条带子，而 `SetRect` 每帧都会被调（拖动调高时间轴时 `y` 就变了）。
            // 第一版只更新了 `headerLayer` 一个，其余三个停在 Build 时的旧位置 ——
            // 表现就是「拖动调整时间轴高度，时间轴的按钮没跟着」。
            FollowHeader(headerLayer);
            FollowHeader(headerButtonLayer);
            FollowHeader(paletteLayer);
            FollowHeader(jumpLayer);
            LayoutHeaderReadouts();

            // **行号条跟着视口走**：贴在视口左边，宽度随镜头倍率，高与视口一致。
            // 每次 SetRect 都写（拖时间轴高度时 `y` 会变），不放进下面的
            // 尺寸变化分支。它挂在窗口层，所以坐标是画布级绝对值。
            if (rowGutterLayer != null)
            {
                rowGutterLayer.style.left = x - rowGutterWidth;
                rowGutterLayer.style.top = y;
                rowGutterLayer.style.width = rowGutterWidth;
                rowGutterLayer.style.height = h;
            }

            if (!sizeChanged && !zoomChanged)
            {
                return;
            }

            // 高度或镜头倍率变了，可见行数和尺寸就变了。把行号缓存作废，让下一帧强制重算。
            rowCacheHeight = -1f;
            if (rowLineLayer != null)
            {
                rowLineLayer.MarkDirtyRepaint();
            }
            if (rowGutterLayer != null)
            {
                rowGutterLayer.MarkDirtyRepaint();
            }
            dirty = true;
            if (gridLayer != null)
            {
                gridLayer.MarkDirtyRepaint();
            }
            if (tickLayer != null)
            {
                tickLayer.MarkDirtyRepaint();
            }
            // 标尺底衬的宽度跟着 `bodyWidth` 走，面板拉宽之后不重画会只铺一半。
            if (rulerLayer != null)
            {
                rulerLayer.MarkDirtyRepaint();
            }
            if (zoomChanged)
            {
                if (snapGuideLayer != null)
                {
                    snapGuideLayer.MarkDirtyRepaint();
                }
                // 固定模式的手柄/芯线尺寸是屏幕像素，不随倍率变化，镜头缩放触发的重画
                // 对它没有意义；让它在倍率动画期间保持完全不动。
                if (playheadLayer != null && !playheadFixedToViewport)
                {
                    playheadLayer.MarkDirtyRepaint();
                }
            }
        }
        /// <summary>
        /// 把标题行那一条带子挪到视口正上方。四个层共用同一套坐标，别分开写。
        /// </summary>
        private void FollowHeader(VisualElement element)
        {
            if (element == null)
            {
                return;
            }
            element.style.left = headerBarLeft;
            element.style.top = bodyTop - headerHeight;
            element.style.width = headerBarWidth;
            element.style.height = headerHeight;
        }

        internal void SetVisible(bool value)
        {
            visible = value;
            if (root != null)
            {
                root.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        internal void Destroy()
        {
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            // 行号条不在 root 下，得单独摘。
            if (rowGutterLayer != null && rowGutterLayer.parent != null)
            {
                rowGutterLayer.parent.Remove(rowGutterLayer);
            }
            root = null;
            rowLineLayer = null;
            rowGutterLayer = null;
            rowLabels.Clear();
            rowCacheScroll = float.NaN;
            rowCacheStride = -1f;
            rowCacheHeight = -1f;
            rowCacheRulerHeight = -1f;
            gridLayer = null;
            tickLayer = null;
            labelLayer = null;
            blockTextLayer = null;
            snapGuideLayer = null;
            snapGuideVisible = false;
            snapGuideOriginVisible = false;
            playheadLayer = null;
            tickLabels.Clear();
            gridXs.Clear();
            tickXs.Clear();
            tickTexts.Clear();
            overlay = null;
        }
    }
}
