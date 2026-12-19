using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ADOFAI;
using ADOFAIEditorStudio.Preview.Domains;
using ADOFAIEditorStudio.Ui;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ADOFAIEditorStudio
{
    internal sealed class EditorTimelineView : MonoBehaviour, IScrollHandler,
        IPointerDownHandler, IPointerUpHandler,
        IPointerMoveHandler, IPointerExitHandler,
        IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private enum TimelineLane
        {
            Camera,
            Visual,
            Decoration,
            Audio,
            Gameplay,
            Other,
            /// <summary>
            /// 轨道类事件。**追加在最后**，不插在中间：LaneBaseHues、
            /// LaneIconEventTypes、laneVisible 这些表都是按下标对齐的，
            /// 插在中间会把后面每一条的下标都推走。
            /// </summary>
            Track
        }

        private sealed class TimelineItem
        {
            internal LevelEvent Event;
            internal TimelineLane Lane;
            internal float StartTime;
            internal float Duration;
            internal int FloorId;
            internal int SourceOrder;

            /// <summary>
            /// 事件身份：**类型 : 格 : 起点时间 : 参数哈希**（见 `EnsureEventKeys`）。
            /// 工程文件就是按它存行号的。
            ///
            /// 要等全部事件到齐、时间也定下来才算得出，所以在 `EnsureEventKeys`
            /// 里补算，`AddTimelineItem` 那会儿还轮不上。**算过就不再变** ——
            /// `TimelineItem` 只在重新分析谱面时整个重建（换一批新对象），
            /// 所以缓存安全。
            /// </summary>
            internal string Key;

            /// <summary>
            /// 下面三个是「算一次就够」的派生值。
            ///
            /// 它们只取决于事件自己的参数，而 `TimelineItem` 只在重新分析谱面时
            /// 重建（同 `Key` 那段的理由），所以在这里存一份，别放进每帧的
            /// `CollectBlocks` 里现算 —— 那三个函数每帧每块都要查一遍字典
            /// （`duration` 属性 / 图标表 / `ease`），4237 个块就是每帧两万多次
            /// 字符串哈希，实测占了「构建块视图」2.6ms 的大头。
            /// </summary>
            internal bool Resizable;
            internal Sprite Icon;
            internal Ease Ease;

            internal bool IsDecoration;
            internal bool Active;
            internal string Name;
            internal Color BlockColor;
            // 紧挨着块存着，而不是绘制时从块推导：两者在调色板上各占一端，
            // 块是浅的、标签是深的，靠一方推导另一方，
            // 会随调色板整体反转而失效。
            internal Color LabelColor;
            internal int DisplayRow;
        }

        private struct RowInterval
        {
            internal float StartTime;
            internal float EndTime;
            internal TimelineItem Item;
        }

        internal const int LaneCount = 7;
        private static Color ChevronColor { get { return UiTheme.Current.TextSecondary; } }
        // 工具栏占两行，给后续要加的小按钮留位置。
        // 第一行放时间轴自己的控件（筛选、缩放、播放模式…），
        // 第二行预留给后续功能。主体从两行之下开始。
        private const float ToolRowHeight = 28f;
        private const float ToolRowGap = 2f;
        // 工具区高度不是常量：放置事件面板的按钮放不下时会多占一行，
        // 这里跟着变高，时间轴可视区相应变矮。见 RefreshEventPalette。
        private float headerHeight = 36f + ToolRowHeight + ToolRowGap;
        /// <summary>
        /// 视口左缘距面板描边框的距离。**等于模块内缩 5** ——
        /// 原来这里写 12，和左右两栏的内容左缘对不齐。
        /// </summary>
        private const float GutterWidth = 16f;
        /// <summary>
        /// 左侧**行号条**的宽度（像素）。
        ///
        /// 行号条占宽度、视口相应变窄 —— 用户 2026-12-07 定的形态：
        /// 左侧一条 1、2、3…（随纵向滚动），每行底部一条淡横线贯穿画布。
        /// **不做浮层**：浮层会在指针滑到左边缘时盖住块。
        ///
        /// 它和 `GutterWidth` 不是一回事：`GutterWidth` 是视口到面板描边框的
        /// 留白，行号条是**有内容**的一条，位置在留白右侧、视口左侧。
        /// </summary>
        internal const float RowGutterWidth = 30f;
        /// <summary>
        /// 时间轴内容整体右移的量。顶部那排按钮、标题、事件按钮、
        /// 视口都用它定位——改竖条宽度时只要改这一处，不会漏。
        ///
        /// 现在是 0：装饰物竖条已经搬到左栏，时间轴不再需要给它让位，
        /// 内容直接铺满整块面板的宽度。保留这个常量而不是删掉它的引用，
        /// 是因为上面那句话依然成立——将来若再要往左边塞东西，
        /// 改这一处就够了。
        /// </summary>
        private const float ContentShift = 0f;
        /// <summary>
        /// 竖条顶端离面板顶的距离。
        ///
        /// 它**不**从 headerHeight 起——headerHeight 是事件按钮占了几行之后
        /// 才定下来的，跟着它走的话，竖条顶端会随调色板行数上下跳，
        /// 而且一开始就比「时间轴」标题低一大截。竖条是整块面板的一个
        /// 兄弟区域，顶端贴面板顶、底端铺到面板下沿，跟调色板占几行无关。
        /// </summary>
        private const float DecoPaneTop = 16f;
        private const float DefaultRulerHeight = TimelineViewport.DefaultRulerHeight;
        // 播放头：青色发光，由三层叠出来（外辉光 / 内辉光 / 实心芯线）。
        private const float PlayheadCoreWidth = 2f;
        // 辉光只比芯线宽一点点。铺太开会把播放头读成一条粗带子，
        // 而不是「一条细线带着一层薄光」。
        private const float PlayheadGlowWidth = 8f;
        private const float PlayheadHandleWidth = 11f;
        private static Color PlayheadColor { get { return UiTheme.Current.ActionPrimary; } }
        private static Color PlayheadGlowInnerColor { get { return WithAlpha(UiTheme.Current.ActionPrimary, 0.35f); } }
        private static Color PlayheadGlowOuterColor { get { return WithAlpha(UiTheme.Current.ActionPrimary, 0.14f); } }

        private static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }
        private const float DefaultRowHeight = 30f;
        private const float MinimumRowHeight = 24f;
        private const float MaximumRowHeight = 48f;
        private const float RowHeightStep = 3f;

        // 默认缩放下可见跨度是十二秒，让分类框打开时显示的是一段
        // 事件而不是整张谱面——时间轴是用来处理某一段的，
        // 全局概览交给标尺和滚动条。缩放读数的基准就是
        // 这个值，所以默认视图显示 100%。
        // **缩放的三档（默认 / 上限 / 下限）全部按谱面 BPM 算** —— 见下面那组属性。
        // 旧的是写死的 192 / 96 / 640：快谱缩到最长也看不清一拍，
        // 慢谱缩到最挤又挤成一片。现在三档都换算成「一拍占多少像素」，
        // 于是不同 BPM 的谱看起来是一致的。

        /// <summary>
        /// 默认缩放下，一拍占多少像素。**也是「100%」的基准。**
        /// 96 这个数让 BPM 120 的谱算出来正好是旧的固定值 192，
        /// 老谱子的手感不变。
        /// </summary>
        private const float DefaultPixelsPerBeat = 96f;

        /// <summary>
        /// 缩放到最长时，一拍占多少像素。
        /// 取 320 是为了让 BPM 120 时正好等于旧的固定上限 640。
        /// </summary>
        private const float MaxPixelsPerBeat = 320f;

        /// <summary>最挤能缩到上限的几分之一。</summary>
        private const float MinZoomRatio = 0.25f;

        /// <summary>
        /// 谱面的基础 BPM。读不到就退回 120（最常见的值）。
        ///
        /// **只取 `levelData.bpm`，不乘每格的 `speed`** —— 变速段不该改变
        /// 整张谱的缩放范围。
        /// </summary>
        private static float ChartBpm
        {
            get
            {
                scnEditor editor = scnEditor.instance;
                if (editor == null || editor.levelData == null)
                {
                    return 120f;
                }
                return Mathf.Max(1f, editor.levelData.bpm);
            }
        }

        /// <summary>
        /// 时间轴能走到的最大时刻（秒）。**这是防溢出的安全网，不是业务边界。**
        ///
        /// **时间轴是自由坐标，不是「内容 + 边上一点余量」。**
        ///
        /// 以前所有边界都拿 `navigationDuration`（内容终点）当上限，于是
        /// 谱面末尾之后的空白既滚不过去、也预览不了 —— 特效师要在那里
        /// 摆一串收尾动画时没处下手。
        ///
        /// 后来照 PACL2 的思路改成固定上界 86400（24 小时），仍然不够：
        /// 最后一个格子上的结算特效会用极大的 `offset`（用户现场：几千到
        /// 几十万秒量级），播放头滚到 24 小时就被夹住，长动画看不到。
        /// 所以抬到 1e8 秒（约 3.2 年）—— 任何谱面的偏移都够不着，
        /// 业务上等于**无边界**。
        ///
        /// 仍保留有限值而不是 `float.MaxValue`：float 在 1e8 附近的 ULP
        /// 已经有 8 秒，极端值上 `time * pixelsPerSecond` 会算出天文数字；
        /// 留一个有限上界，溢出问题才有处兜底。真正决定画布宽度的是
        /// `navigationDuration`（内容终点）而不是这个值，所以抬大它
        /// 不会让画布变宽。
        /// </summary>
        private const float MaximumTimelineSeconds = 1e8f;

        /// <summary>打开谱面时的默认缩放，也是缩放读数里「100%」的基准。</summary>
        private static float DefaultPixelsPerSecond
        {
            get { return DefaultPixelsPerBeat * ChartBpm / 60f; }
        }

        /// <summary>缩放上限：让「每拍像素」固定，所以快谱的上限更大。</summary>
        /// <summary>
        /// 缩放上限：视口里最少显示 `MinVisibleSeconds` 秒。
        /// 用"看到多少秒"定，而不是拿 BPM 推像素 —— 换谱面/BPM 变化时范围不会飘。
        /// </summary>
        private const float MinVisibleSeconds = 1.2f;

private static float MaximumPixelsPerSecond
        {
            get { return MaxPixelsPerBeat * ChartBpm / 60f; }
        }


        /// <summary>
        /// 缩放下限，取上限的一个固定比例。
        ///
        /// 块宽另有 `BlockMinWidth`（64 像素）兜底，所以这里管的不是「块别太窄」，
        /// 而是「整条轴别挤成一片」—— 再小下去块虽然不会窄过 64 像素，
        /// 但彼此贴到一起，名字和缓速曲线都读不出来。
        /// </summary>
        /// <summary>
        /// 缩放下限：视口里最多显示 `MaxVisibleSeconds` 秒。
        /// 再缩下去一块就要占好几秒，同行必然叠住。
        /// </summary>
        private const float MaxVisibleSeconds = 45f;

private static float MinimumPixelsPerSecond
        {
            get { return MaximumPixelsPerSecond * MinZoomRatio; }
        }

        private const float DataRefreshInterval = 0.5f;
        private const float SelectionRefreshInterval = 0.12f;
        private const float EventGap = 3f;
        internal const float MinimumPointEventWidth = TimelineBlockGeometry.MinimumWidth;
        internal const float ResizeHandleHeight = 9f;

        // 与工作台的调色板保持一致；时间轴是块大面积的表面，两者之间任何
        // 偏差都会读成「贴了另一款程序的界面」。
        // 与工作台的灰阶一致：以 #151515 为基准的中性灰，不带任何色偏。
        // 时间轴是屏幕上最大的表面，所以与工作台其余部分的任何偏差
        // 都会读成来自另一款程序的面板。
        private static readonly Color PanelAlt = Palette.PanelAlt;
        private static readonly Color ButtonNormal = Palette.ButtonNormal;
        private static readonly Color ButtonHover = Palette.ButtonHover;
        private static readonly Color Selected = Palette.Selected;
        // 主体卡片：比面板亮，略带透明。
        // 比面板（0.082）高一步，合成后约 0.134——足够让主体读成
        // 独立表面而不是一个洞，又足够柔和，不会和面板抢眼。
        // 0.196 是第一次尝试，结果读成白色；现在行条纹近乎透明，
        // 所以这个值就是卡片的最终观感，而不是被覆盖层盖住后露出的底色。
        // 纯平背景：时间轴视口不再铺一层 90% 的凸起面，
        // 露出的就是工作台那一层底色（与「参数」栏一致）。
        private static Color TimelineCard { get { return new Color(0f, 0f, 0f, 0f); } }
        // 标尺条铺在卡片上，颜色刻意更深，好让时间标签
        // 有自己的底带。
        // 标尺条同样不再铺底色，只保留刻度线与数字。
        /// <summary>
        /// 标尺那一条的底色。**必须不透明。**
        ///
        /// 之前给的是全透明（后来改成 3% 白），依赖模块底色透上来；但标尺
        /// 这一段实际没有东西垫底，结果是游戏画面直接透过来 —— 齿标在、
        /// 背后是空的。这里直接铺模块那一档 #0B0B0B。
        /// </summary>
        internal static Color RulerStrip { get { return new Color(0.043f, 0.043f, 0.043f, 1f); } }
        // 分类框窗口的填充色：不透明，且与卡片同值，让各窗口读成
        // 一整块表面，而不是一排瓷砖。
        private static Color WindowFill { get { return UiTheme.Current.SurfacePanel; } }
        // 标尺线和格线是参考线，不是内容：淡到能待在事件
        // 块后面，又不至于和它们抢注意力。
        // 标尺刻度和格线。从 0.16 的 alpha 提上来，那个值在面板上直接消失了，
        // 但仍远低于面板边框，让时间轴仍读成内容而不是
        // 又一层边框。
        private static Color GridLineColor { get { return WithAlpha(Color.white, 0.10f); } }
        private static readonly Color TextPrimary = Palette.TextPrimary;
        private static readonly Color TextSecondary = Palette.TextSecondary;
        private static readonly Color TextMuted = Palette.TextMuted;
        // 事件块的配色（泳道锚点色相、显式类型色相表、亮度、饱和度、透明度）
        // 全部在 TimelineEventPalette 里 —— **那是全工程唯一的「事件类型 → 颜色」口径。**
        //
        // 为什么搬出去：这套算法要能被单测钉住（相邻类型必须分得开、所有块必须落在
        // 同一条亮度线上、填充必须真的是 70%）。留在视图类里就只能靠肉眼验收，
        // 而眼睛是看不出一块填充是 0.7 还是 0.68 的。
        //
        // 这里只剩「从设置读一次」和「转成 UnityEngine.Color」两件视图该干的事。

        // 配色覆盖表的解析缓存。设置里存的是一段「类型号=色相」的文本，
        // 取颜色时会密集访问（每个事件块两次），所以解析一次就留着；
        // 靠原文比对失效，用户改了设置下次取色就拿到新的。
        private static string cachedOverridesText;
        private static TimelinePaletteOverrides cachedOverrides;
        private static bool cachedOverridesReady;

        private readonly List<TimelineItem>[] laneItems = new List<TimelineItem>[LaneCount];
        private readonly List<List<RowInterval>> layoutRows = new List<List<RowInterval>>();
        /// <summary>
        /// 事件 → 它在排版里的那一格。**这是把 `FindItemForEvent` 从 O(总事件数)
        /// 降到 O(1) 的那张表。**
        ///
        /// 为什么必须建：`UpdateBlocks` 里每个可见块每帧都要 `FindItemForEvent`
        /// 找回自己对应的 `TimelineItem`，而那个函数以前是**遍历全部行、全部区间**
        /// 逐个 `ReferenceEquals` 比。静止时这一整段被视图快照早退挡掉，所以看不出
        /// 问题；一旦开了「固定播放头」，视口每帧都在滚，早退永远不成立，
        /// 这笔成本就变成「可见块数 × 总事件数」——本谱面量级是几百乘几千，
        /// 每帧几十万次引用比较。实测固定播放头让 `Timeline.U` 从 0.22ms
        /// 涨到 0.73ms，涨的这 0.51ms 主要就是它。
        ///
        /// 表在 `RebuildDynamicRows` 末尾重建（`layoutRows` 只有那里会改），
        /// 所以和排版始终同步。查不到时仍走一次线性扫描兜底 —— 宁可偶尔慢，
        /// 不能因为漏登记就返回 null 把块画错。
        /// </summary>
        private readonly Dictionary<LevelEvent, TimelineItem> itemByEvent
            = new Dictionary<LevelEvent, TimelineItem>();
        /// <summary>
        /// 旧的 uGUI「块层」。
        ///
        /// 块本身和两根拖动竖线都不在这里了（全在 UI Toolkit 画布上）。
        /// 这层现在只剩「旧格线 Graphic 的兜底父节点」这一个用处，见
        /// `EnsureGridGraphic`。名字保留「块层」是因为它在层级里仍然占着
        /// 「模块之下」那个位置，换名字反而不好对着看。
        /// </summary>
        private RectTransform blockLayer;
        /// <summary>模块多边形的绘制层。垫在事件块下面。</summary>
        private RectTransform moduleLayer;
        private ModulePolygonGraphic moduleGraphic;
        /// <summary>格线层（uGUI 后台残留；实际在用的是 UI Toolkit 画布那侧，那一层在块<em>上面</em>）。</summary>
        private RectTransform gridLayer;
        private EditorStudioOverlay owner;
        private RectTransform root;
        private RectTransform viewport;

        /// <summary>下一次重建时要不要重排（载入 / 换谱 / 固定排版）。</summary>
        private bool repackOnNextRebuild = true;

        private RectTransform rulerBackdrop;
        private RectTransform rulerBottomBorder;
        private RectTransform playhead;
        private RectTransform originMarker;
        // 播放头的三个可见子节点。必须自己存着——它们的高度是按
        // 构建时的 bodyHeight 定死的，而那一帧 root 的尺寸往往还是
        // 占位值。只改父节点的高度是没用的：父节点自己没有像素，
        // 线看上去永远停在最初那个偏矮的高度上（表现就是"被切了一半"）。
        private Image playheadGlow;
        private Image playheadCore;
        private Graphic playheadHandle;
        private TextMeshProUGUI summaryText;
        private TextMeshProUGUI timeText;
        private TextMeshProUGUI zoomText;
        private TMP_InputField jumpField;
        private TMP_FontAsset font;
        private Sprite roundedSprite;
        private EditorDecorationList decoPane;
        private Texture2D roundedTexture;
        // 选中事件用的空心环形 sprite。做成九宫格切片，拉伸时四角保持
        // 圆角、四边不糊——和 roundedSprite 一样的做法，只是中间挖空。
        private Sprite outlineSprite;
        private Texture2D outlineTexture;
        private Button viewLockButton;
        /// <summary>「点轨道跟随」与「定位到播放头」两颗按钮（图标自绘）。</summary>
        private Button locateButton;
        private Button locatePlayheadButton;
        /// <summary>标题行里的车道筛选按钮与图标（原来在预览工具栏上）。</summary>
        /// <summary>
        /// 播放时视图怎么跟随。
        /// </summary>
        private enum TimelineFollowMode
        {
            /// <summary>播放头自由走，视图归用户手动滚。</summary>
            FreePlayhead,
            /// <summary>播放头钉在时间轴正中，内容从它下面滑过。</summary>
            CenteredPlayhead
        }

        private TimelineFollowMode followMode = TimelineFollowMode.FreePlayhead;

        internal bool IsCenteredPlayhead
        {
            get { return followMode == TimelineFollowMode.CenteredPlayhead; }
        }

        /// <summary>“定位到播放头”平滑滑动的每秒指数逼近速率。</summary>
        private const float CenterLerpSpeed = 10f;

        /// <summary>「定位到播放头」的滑动目标与开关（滑过去而不是瞬移）。</summary>
        private float viewGlideTarget;
        private bool viewGliding;

        /// <summary>纵向滚动速度（像素/秒）。滚轮往上叠，每帧自己衰减。</summary>
        private float verticalScrollVelocity;

        /// <summary>横向滚动速度（像素/秒）。</summary>
        private float horizontalScrollVelocity;

        /// <summary>拖动提交的最小时间差；小于它的定位既不动画面，也不值得保持会话。</summary>
        private const float ScrubTimeEpsilon = 0.001f;
        /// <summary>
        /// 滚轮一格给速度加多少。**手感主旋钮**：一格约 150px 的距离感，
        /// 乘 12 得到 1800 px/s 的初速度，配合下面的衰减大约滑 150~200px，
        /// 和原来"一格 150px"的观感对得上。
        /// </summary>
        private const float WheelVelocityGain = 12f;

        /// <summary>
        /// 纵向速度衰减率（每秒）。`e^(-6·dt)` 对应时间常数 0.17 秒，
        /// 松手后约 0.5 秒停稳 —— 有惯性但不拖沓。
        /// </summary>
        private const float VerticalScrollDecay = 6f;

        /// <summary>
        /// 横向衰减更慢（`e^(-3.2·dt)`，时间常数 0.31 秒），惯性更长。
        /// 用户明确要求横滚"惯性再久点"。
        /// </summary>
        private const float HorizontalScrollDecay = 3.2f;

        /// <summary>
        /// 缩放欠账，单位是**倍率的自然对数**。
        ///
        /// 倍率是乘性的：连滚一次"放大 1.25"、一次"缩小 0.8"应该回到原处。
        /// 直接累加倍率会算成 1.25 + 0.8（错得离谱）；记对数之后
        /// `ln(1.25) + ln(0.8) = 0`，线性累加正好抵消。
        /// </summary>
        private float zoomPendingLog;

        /// <summary>连续滚轮的带符号响应增益；只有下一次滚轮事件读取，停顿或反向会归零重来。</summary>
        private float wheelZoomAccelerationSignedBoost;
        private float wheelZoomLastInputTime = -1f;

        /// <summary>中键拖动缩放欠账的逼近速度（普通滚轮已即时生效，不使用欠账）。</summary>
        private const float ZoomSmoothSpeed = 14f;

        /// <summary>当前欠账对应的逼近速度，由最近一次缩放输入决定。</summary>
        private float zoomSmoothSpeed = ZoomSmoothSpeed;

        /// <summary>
        /// 行高欠账（像素）。Alt+滚轮一格记 `RowHeightStep`，由
        /// `ApplyRowHeightSmoothing` 每帧花掉一点 —— 于是"调行高"是一段连续的
        /// 变高/变矮，而不是一格一跳。
        /// </summary>
        private float rowHeightPending;

        /// <summary>行高欠账的逼近速度。和缩放同档，两个手势观感一致。</summary>
        private const float RowHeightSmoothSpeed = 14f;

        /// <summary>平滑行高期间攒下的持久化待办 —— 花完才写一次设置文件。</summary>
        private bool rowHeightPersistPending;

        /// <summary>
        /// 滚轮去抖：当前认定的滚动方向（+1 正向、-1 反向、0 未定）。
        ///
        /// **滚轮硬件会抖。** 用户一直往一个方向滚时，机械编码器偶尔会吐一两个
        /// 反向刻度（用户实测「一直正向滚动也有一瞬反向」）。在平滑滚动里这特别
        /// 明显：欠账是慢慢花掉的，一个反向刻度会把正在推进的位移往回拽一截。
        /// </summary>
        private float wheelDirection;

        /// <summary>上一次有效滚轮刻度的时刻（`Time.unscaledTime`）。</summary>
        private float wheelDirectionTime;

        /// <summary>
        /// 反向刻度的容忍窗口（秒）。超过这个时间没再收到同向刻度，
        /// 说明用户停手了，下一个刻度无论哪个方向都当新的一段。
        /// </summary>
        private const float WheelReversalWindow = 0.12f;

        /// <summary>
        /// 窗口内反向刻度的权重。**只阻尼，不丢弃、也不翻倍。**
        ///
        /// 这里踩过一次坑：上一版是"反向刻度先丢掉，连续 2 个才认并翻倍补上"，
        /// 结果正是用户报的「有时突然减慢有时突然加快」——
        /// 丢掉的时候慢了一格，确认换向的时候又一次性补两格，速度忽快忽慢。
        ///
        /// 现在的做法：反向刻度照单全收，只是在窗口内打个折（0.2 倍）。
        /// 于是抖动只留下一个几乎看不见的小回弹，而**每一个刻度的总量守恒**
        /// —— 不会凭空少一格或多一格，速度就匀了。
        ///
        /// 真要换方向时：停手超过窗口后第一下就是全权重，之后同向也都是全权重，
        /// 所以换向照样跟手。
        /// </summary>
        private const float WheelReversalDamping = 0.2f;

        /// <summary>
        /// 滚轮去抖：反向刻度在窗口内打折，其余原样返回。
        ///
        /// **不做任何计数和补偿** —— 这是关键。任何"攒够了再补"的做法都会让
        /// 单位时间内的滚动量忽多忽少，而用户滚轮的手感正是靠"每格走一样远"。
        /// </summary>
        private float FilterWheelDelta(float raw)
        {
            if (Mathf.Approximately(raw, 0f))
            {
                return 0f;
            }
            float direction = raw > 0f ? 1f : -1f;
            float now = Time.unscaledTime;

            // 没有方向、或者上一刻度已经过去很久 —— 这是一段新的滚动，直接认。
            if (wheelDirection == 0f || now - wheelDirectionTime > WheelReversalWindow)
            {
                wheelDirection = direction;
                wheelDirectionTime = now;
                return raw;
            }

            if (direction == wheelDirection)
            {
                wheelDirectionTime = now;
                return raw;
            }

            // 反向：打折收下，但**不改方向**，也不更新时间戳 ——
            // 时间戳不动，窗口会自然过期，一次抖动不会把方向锁死。
            return raw * WheelReversalDamping;
        }

        /// <summary>
        /// 这一轮平滑缩放围绕哪个横坐标缩放（视口坐标，像素）。
        ///
        /// **必须记住**：欠账是分几十帧花掉的，每帧都拿"当前鼠标位置"当锚点的话，
        /// 手一抖锚点就变，画面会跟着左右漂。锚点在滚轮那一刻定死，整段用完为止。
        /// </summary>
        private float zoomAnchorX;

        /// <summary>双轴缩放时固定的纵向锚点（视口像素），和 zoomAnchorX 同一段欠账。</summary>
        private float zoomAnchorY;

        /// <summary>右键已按下、尚未拖成时间轴平移；松手时折成菜单。</summary>
        private bool rightPanPending;

        /// <summary>右键拖动中：自由模式平移画布，固定模式只纵向滚动内容；鼠标不能拖改播放位置。</summary>
        private bool rightPanActive;

        // 右键平移逐帧记录未夹取的视口局部坐标，用位置差而不是屏幕像素 delta。
        private bool rightPanPointerValid;
        private float rightPanPointerX;
        private float rightPanPointerY;

        /// <summary>Ctrl+右键已按下、尚未拖成缩放；或正在直接缩放（无惯性，松开 Ctrl 即切回平移）。</summary>
        private bool ctrlZoomPending;

        private bool ctrlZoomActive;

        /// <summary>Ctrl+右键上下拖动缩放时固定的视口锚点。</summary>
        private float zoomDragAnchorX;

        private float zoomDragAnchorY;

        /// <summary>拖动缩放时钉住的系统鼠标坐标（user32 的屏幕像素，原点在左上）。</summary>
        private bool heldZoomCursorActive;

        private int heldZoomCursorX;
        private int heldZoomCursorY;

        // 首选把系统光标夹进 1×1 像素矩形：Win32 在输入层就拦截位移，
        // 光标不会在两次 SetCursorPos 之间先跑开几像素再被拉回，避免可见抖动。
        private bool heldZoomCursorClipped;
        private bool heldZoomCursorHadPreviousClip;
        private NativeCursorRect heldZoomPreviousClip;
        private bool heldZoomUseMouseYAxis;
        private int heldZoomAxisFrame = -1;
        private float heldZoomAxisDragPixels;

        // Unity 默认 Mouse Y 轴灵敏度 0.1；GetAxisRaw 的轴值乘这个系数还原为拖拽像素量。
        private const float UnityMouseAxisPixelsPerUnit = 10f;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeCursorPoint
        {
            internal int X;
            internal int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeCursorRect
        {
            internal int Left;
            internal int Top;
            internal int Right;
            internal int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetCursorPos(out NativeCursorPoint point);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetClipCursor(out NativeCursorRect rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ClipCursor(ref NativeCursorRect rect);

        [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)]
        private static extern bool ReleaseClipCursor(IntPtr rect);

        /// <summary>固定模式由 Shift+横向滚轮持有的定位会话，松手或切换手势后统一收尾。</summary>
        private bool panScrubbing;

        /// <summary>固定播放头下由 Shift+滚轮惯性持有的定位会话，松手后由衰减曲线收尾。</summary>
        private bool wheelPanScrubbing;

        /// <summary>Alt+滚轮改基础行高时锚定的指针 Y（视口局部坐标）。</summary>
        private float rowHeightAnchorY;

        /// <summary>切换「自由 / 固定播放头」。</summary>
        internal void ToggleFollowMode()
        {
            FinishPanScrub();
            horizontalScrollVelocity = 0f;
            verticalScrollVelocity = 0f;
            viewGliding = false;
            followMode = followMode == TimelineFollowMode.FreePlayhead
                ? TimelineFollowMode.CenteredPlayhead
                : TimelineFollowMode.FreePlayhead;
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                RecenterFixedPlayhead();
            }
            // 只切「视口跟随谁」：行表与块数据都没变，块重绑由 `UpdateBlocks`
            // 的视图快照识别，这里不需要任何脏标记。
            if (Main.Overlay != null)
            {
                Main.Overlay.SetTransientStatus(followMode == TimelineFollowMode.CenteredPlayhead
                    ? "固定播放头：开（内容从中间滑过）"
                    : "固定播放头：关（视图归你手动滚）");
            }
        }

        private readonly List<Button> laneButtons = new List<Button>();
        private readonly List<Image> laneIcons = new List<Image>();
        private Image locateIcon;
        private Image locatePlayheadIcon;
        private Sprite locateSprite;
        private Sprite locatePlayheadSprite;
        private Button followModeButton;
        private Button selectionFollowButton;
        private Button snapDragButton;
        private Sprite followModeSprite;
        private Sprite selectionFollowSprite;
        private Sprite snapDragSprite;
        private Sprite viewLockSprite;
        /// <summary>右侧三颗（缩放 ±、回到开头）的图标缓存 —— 它们没有开/关态，造一次就够。</summary>
        private Sprite zoomInSprite;
        private Sprite zoomOutSprite;
        private Sprite rewindSprite;
        /// <summary>跳转按钮那张「文档 + 放大镜」图标，只生成一次。</summary>
        private static Sprite jumpIconSprite;
        // 筛选改成多选：每个车道一个可见标志，而不是一个单选值。
        // 按钮挂在预览面板的工具栏上（见 EditorStudioOverlay.BuildPreview），
        // 由它调用 ToggleLane / SetAllLanes，状态仍然由时间轴持有。
        private readonly bool[] laneVisible = new bool[LaneCount];

        private readonly List<Image> laneFilterIcons = new List<Image>();
        private bool laneFilterStateInitialized;
        private LevelEvent selectedEvent;
        private float bodyWidth;
        private float bodyHeight;
        /// <summary>时间轴上方工具条的横向范围（按 1× 行号栏算），不随镜头缩放变化。</summary>
        private float HeaderBarLeft
        {
            get { return GutterWidth + ContentShift + RowGutterWidth; }
        }
        private float HeaderBarWidth
        {
            get
            {
                float rootWidth = root == null ? 0f : Mathf.Max(100f, root.rect.width);
                return Mathf.Max(0f, rootWidth - (GutterWidth + ContentShift) - GutterWidth - RowGutterWidth);
            }
        }
        private float pixelsPerSecond = DefaultPixelsPerSecond;
        /// <summary>
        /// 镜头倍率（0.2×–6×，默认 1×）。只影响画面的坐标投影，不改基础
        /// `pixelsPerSecond` / `rowHeight`，也不写设置文件、不触发重排。
        /// </summary>
        private float cameraZoom = TimelineViewport.DefaultCameraZoom;
        /// <summary>当前镜头倍率（只读，供画布取用）。</summary>
        internal float CameraZoom { get { return cameraZoom; } }
        /// <summary>镜头作用后的有效横向像素比例。</summary>
        private float EffectivePixelsPerSecond
        {
            get { return Mathf.Max(1f, pixelsPerSecond * cameraZoom); }
        }
        /// <summary>镜头作用后的有效行距（基础行高 × 镜头倍率）。</summary>
        private float EffectiveRowHeight
        {
            get { return rowHeight * cameraZoom; }
        }
        /// <summary>镜头作用后的标尺高度。</summary>
        private float EffectiveRulerHeight
        {
            get { return TimelineViewport.DefaultRulerHeight * cameraZoom; }
        }
        /// <summary>镜头作用后的行号条宽度。</summary>
        private float EffectiveRowGutterWidth
        {
            get { return RowGutterWidth * cameraZoom; }
        }
        /// <summary>
        /// 打开谱面后，第一次排版完成时把横向缩放拉到最大（= Ctrl+上滚轮到顶）。
        ///
        /// **为什么不在"打开"那一刻直接设**：那一刻 `ChartBpm` 可能还是上一张谱
        /// 残留的值，而缩放上限 = `MaxPixelsPerBeat × BPM ÷ 60` —— 用错 BPM 算出来的
        /// 值，等真实 BPM 到了就落在合法区间外面，用户一滚轮反而会往下跳。
        /// 所以先记一笔，等排版完成（那时 BPM 已经对了）再设。
        /// </summary>
        private bool pendingZoomToMaximum;
        private float viewStartTime;
        private float totalDuration;

        /// <summary>
        /// 块内容的最右端（最后一个块的起点 + 2 秒余量）。`CollectBlocks` 每次
        /// 真跑时重算 —— 横向范围取它和播放位置的较大值，不再跟谱面总时长走
        /// （谱面末尾可能挂着两百万秒的空档，见 `CollectBlocks` 那段的说明）。
        /// </summary>
        private float blockContentEnd;
        private float navigationDuration;
        private float nextDataRefresh;
        private float nextSelectionRefresh;
        private float manualNavigationUntil;
        private float lastRootHeight;
        private float lastRootWidth;
        private float pendingScrubTime;
        private float lastSubmittedScrubTime = float.NaN;
        private float nextScrubSubmitTime;
        private float verticalScrollOffset;
        private float rowHeight;
        private int dataFingerprint;
        private int selectionFingerprint;
        private bool dataFingerprintValid;
        private bool viewInitialized;
        private bool layoutDirty = true;

        /// <summary>
        /// 时间读数上一次**已经拼好**的两段毫秒整数（当前 / 总长）。
        ///
        /// 两个都没变就直接跳过格式化与赋值：静止时这个读数每帧都被赋同一个
        /// 字符串（旧实现每帧 5 个短字符串），而 `timeText.text` 一赋值还会
        /// 连带 TMP 重新排版——纯白烧。
        ///
        /// **判等用毫秒整数而不是 float**：浮点抖动在第 4 位小数以后，
        /// 直接比 float 会让缓存几乎每帧都失效，等于没缓存。
        /// </summary>
        private int timeTextCurrentMs = int.MinValue;
        private int timeTextTotalMs = int.MinValue;

        /// <summary>
        /// `UpdateBlocks` 的「视图快照」：绑定时用的那几个几何量 + 数据/选中指纹
        /// + 脏标记版本。全都没变就整个块绑定阶段直接早退。
        ///
        /// 为什么要这层：`UpdateBlocks` 每帧要把可见块重新绑一遍（TMP 文本、
        /// 颜色、图标、缓速曲线、RectTransform），而静止时这些输入一个都没变。
        /// 实测它是时间轴每帧最大的一块固定开销。
        /// </summary>
        private float boundViewStart;
        private float boundPixelsPerSecond;
        private float boundScrollOffset;
        private float boundRowHeight;
        private float boundBodyWidth;
        private float boundViewportWidth;
        private float boundViewportHeight;
        private int boundBlockCount;
        private int boundDataFingerprint;
        private int boundSelectionFingerprint;

        /// <summary>`blocksDirtyVersion` 上次绑定时的值；对不上就说明有人置脏了。</summary>
        private int boundDirtyVersion;

        /// <summary>
        /// 脏标记的自增版本号。**每次置脏 +1**，早退判等只比它，不用清位——
        /// 省掉"清脏"这一步，就不会出现"置脏和清脏在同一帧互相覆盖"。
        ///
        /// **谁会 +1**：所有「只改 `BlockPlacement.Row` / `BlockPlacement.Time`、
        /// 不改谱面」的入口 —— 拖行号（`ApplyBlockRows`）、缩放后重排
        /// （`RepackRowsByTypePriority`）、拖动预览、行快照回滚，以及
        /// `MarkBlocksDirty()` 这个唯一封装。它们改的量 `dataFingerprint` 和
        /// `externalChartDirtyVersion` 都看不见，不 +1 的话早退会把块冻在旧位置，
        /// 只能等 30 帧兜底才动。
        ///
        /// 改谱面的那些入口不用碰它：它们会让 `dataFingerprint` 或
        /// `externalChartDirtyVersion` 变，早退自然失效。
        /// </summary>
        private int blocksDirtyVersion;

        /// <summary>视图快照是否已经建立过（首帧必须完整跑一遍）。</summary>
        private bool blocksBoundOnce;

        /// <summary>
        /// 越过早退的连续帧数。**兜底指纹**：脏标记万一漏挂，最多连跳
        /// `BlocksForceRefreshFrames` 帧就强制重刷一次，绝不会永久停在旧画面上
        /// （这是明确的回归要求——宁可偶尔多刷一帧，也不能"改了不刷新"）。
        /// </summary>
        private int blocksSkippedFrames;
        private const int BlocksForceRefreshFrames = 30;

        // ---- CollectBlocks 整体早退的快照与兜底 ----
        //
        // `CollectBlocks` 主循环每帧固定花 1.92ms，其中 93% 是每块一次的
        // `GetEventStartTime` / `GetEventDuration`（各自一次
        // `LevelEvent.TryGet<float>` 字符串字典查找 + 拆箱）。做法不是逐项优化，
        // 而是**静止帧整体早退**：输入一样，跑出来的 `blockViews` 也一样。
        /// <summary>上一帧真正跑完 `CollectBlocks` 时记下的判等快照（首次必跑）。</summary>
        private bool collectBoundOnce;
        private int collectBoundDataFingerprint;
        private int collectBoundDirtyVersion;
        private int collectBoundExternalVersion;
        private int collectBoundPlacementCount;

        /// <summary>
        /// 连续跳过 `CollectBlocks` 的帧数。攒到 `BlocksForceRefreshFrames` 就强制
        /// 真跑一次 —— 和第 1 轮 `UpdateBlocks` 的兜底同理：脏点万一漏挂，
        /// 最多错半秒，不会永久停在旧画面上。
        /// </summary>
        private int blocksSkippedCollectFrames;

        /// <summary>
        /// 谱面数据被**外部**改动的全局版本号。
        ///
        /// 为什么需要它：`CollectBlocks` 早退不能只看 `dataFingerprint` ——
        /// 那个要等 `RefreshData` 轮询（0.5s 一次）才更新，而撤销/属性提交是
        /// **同一帧**就把谱面改回去的。只看指纹的话，撤销之后块的位置最多会错
        /// 半秒 —— 正是那段"必须现算、不能抄 `item.StartTime`"的注释在防的竞态。
        ///
        /// 改谱面的入口分散在多个类里（撤销/重做、属性提交、粘贴、媒体拖放、
        /// 联机远端编辑、原生撤销），但它们**全部汇聚到**
        /// `EditorPlaybackBridge.RequestEvaluatorRebuild` —— 在那里置脏，
        /// 一处覆盖全部，避免"发现一个补一个"。
        /// </summary>
        private static int externalChartDirtyVersion;

        /// <summary>
        /// 由 `EditorPlaybackBridge.RequestEvaluatorRebuild` 调用：谱面被改了，
        /// 时间轴下一次 `CollectBlocks` 必须重算（不能早退）。
        /// </summary>
        internal static void NotifyChartChangedExternally()
        {
            externalChartDirtyVersion++;
        }


        // 只滚动分类框时用它，避免为一格滚动重建整个布局。
        // 布局本身没变，变的只是各行在窗口里的纵向偏移。
        private bool middleDragging;
        private bool scrubbing;
        // 拖动时指针相对视口的横向位置，用来判断要不要边缘自动滚动。
        private float scrubPointerX;
        private bool scrubPointerValid;
        private bool scrubPending;

        /// <summary>
        /// 左键或中键在时间轴上**按下还没松**。
        ///
        /// 它只是「时间轴正拿着指针」的三项事实之一（另两项是 <see cref="scrubbing"/>
        /// 与 <see cref="middleDragging"/>），对外的结论由 <see cref="RefreshPointerCapture"/>
        /// 合成 —— 别再往它身上挂别的语义。
        /// </summary>
        private bool pointerPressed;

        /// <summary>
        /// 有没有指针被时间轴捕获（拖拽相机补丁读它：捕获期间不许转相机）。
        ///
        /// **只由 <see cref="RefreshPointerCapture"/> 写。** 以前它是散在十几处的
        /// 手工镜像（每设一个交互布尔就顺手同步一次），漏一处就少一处，
        /// 而且没人看得出哪一处才是事实。
        /// </summary>
        private static bool anyPointerCapture;

        internal static bool IsAnyPointerCapture
        {
            get { return anyPointerCapture; }
        }

        /// <summary>
        /// 从四项事实重算 <see cref="anyPointerCapture"/>。
        ///
        /// **约定：改完任何一项之后立刻调一次**，不要在外面自己拼表达式 ——
        /// 判据只写在这里，以后要改判据就只改这里。
        ///
        /// 四项是「或」而不是「取其一」：中键平移（<see cref="middleDragging"/>）、
        /// 拖播放头（<see cref="scrubbing"/>）与中键/右键缩放手势相互独立，
        /// 任何一个成立都要捕获指针；<see cref="pointerPressed"/> 覆盖按下但还没拖动那一段。
        /// </summary>
        private void RefreshPointerCapture()
        {
            anyPointerCapture = pointerPressed || scrubbing || middleDragging || panScrubbing;
        }

        private void ApplyBlankPan(Vector2 delta)
        {
            ApplyViewPan(delta.x, delta.y);
        }

        /// <summary>
        /// 中键上下拖动：缩放锚点锁定在按下时的时间轴点，拖动中不跟随指针移动。
        /// </summary>
        private void ApplyMiddleDragZoom(float dragDeltaPixels)
        {
            ResetWheelZoomAcceleration();
            float factor = TimelineViewportNavigation.ZoomFactorForDragPixels(dragDeltaPixels);
            QueueSmoothZoom(factor, zoomDragAnchorX, zoomDragAnchorY, ZoomSmoothSpeed);
        }

        private void ResetWheelZoomAcceleration()
        {
            wheelZoomAccelerationSignedBoost = 0f;
            wheelZoomLastInputTime = -1f;
        }

        /// <summary>
        /// 普通滚轮先计算本格的加速目标，再交给短时平滑逐帧逼近。
        /// 短间隔连续同向滚动时按滚轮量加速，最高 2 倍基础灵敏度；
        /// 首格仍是 3×，停顿或反向立即重置加速，平滑只追目标，不额外累加滑行速度。
        /// </summary>
        private void QueueWheelZoomWithAcceleration(float wheelDelta, float anchorX, float anchorY)
        {
            if (!viewInitialized)
            {
                return;
            }
            float now = Time.unscaledTime;
            float elapsed = wheelZoomLastInputTime < 0f
                ? float.PositiveInfinity : now - wheelZoomLastInputTime;
            float signedBoost = TimelineViewportNavigation.ResolveWheelZoomBoost(
                wheelZoomAccelerationSignedBoost, wheelDelta, elapsed);
            if (signedBoost == 0f)
            {
                return;
            }
            wheelZoomAccelerationSignedBoost = signedBoost;
            wheelZoomLastInputTime = now;
            float factor = TimelineViewportNavigation.ZoomFactorForWheelDelta(
                wheelDelta, Mathf.Abs(signedBoost));
            if (Mathf.Approximately(factor, 1f))
            {
                return;
            }
            QueueSmoothZoom(factor, anchorX, anchorY, TimelineViewportNavigation.WheelZoomSmoothSpeed);
        }

        /// <summary>
        /// Ctrl+右键拖动的缩放直接落到镜头上，不记滚轮欠账：
        /// 停止拖动就停止缩放，并且不会把上一段滚轮惯性带进来。
        /// </summary>
        private void ApplyCtrlRightDragZoom(float dragDeltaPixels)
        {
            ResetWheelZoomAcceleration();
            zoomPendingLog = 0f;
            if (!viewInitialized)
            {
                return;
            }
            float factor = TimelineViewportNavigation.ZoomFactorForCtrlRightDragPixels(dragDeltaPixels);
            if (Mathf.Approximately(factor, 1f))
            {
                return;
            }
            // ZoomCameraAt 会按照行号栏宽度变化修正锚点的视口横坐标；
            // 拖动期间每帧都沿用修正后的锚点，下一次缩放才不会拿旧位置定位。
            zoomAnchorX = zoomDragAnchorX;
            zoomAnchorY = zoomDragAnchorY;
            ZoomCameraAt(factor, zoomDragAnchorX, zoomDragAnchorY, false);
            zoomDragAnchorX = zoomAnchorX;
        }

        /// <summary>系统光标锁定期间是否尝试用 Unity 原始 Mouse Y 轴读取纵向位移。</summary>
        private static bool CanReadMouseYAxis()
        {
            try
            {
                Input.GetAxisRaw("Mouse Y");
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>解除本组件加上的 1×1 光标裁剪，恢复之前的系统裁剪范围。</summary>
        private void ReleaseHeldZoomClip()
        {
            if (!heldZoomCursorClipped)
            {
                return;
            }
            if (heldZoomCursorHadPreviousClip)
            {
                ClipCursor(ref heldZoomPreviousClip);
            }
            else
            {
                ReleaseClipCursor(IntPtr.Zero);
            }
            heldZoomCursorClipped = false;
        }

        /// <summary>
        /// 记录系统鼠标当前位置。优先用 ClipCursor 把光标限制在 1×1 像素内，从输入层钉住光标；
        /// 位移改从 Unity 原始 Mouse Y 轴读取，不再每帧 SetCursorPos 追着指针拉回。
        /// </summary>
        private void BeginHeldZoomCursor()
        {
            if (heldZoomCursorActive)
            {
                return;
            }
            NativeCursorPoint point;
            if (!GetCursorPos(out point))
            {
                return;
            }
            heldZoomCursorX = point.X;
            heldZoomCursorY = point.Y;
            heldZoomCursorActive = true;
            heldZoomCursorClipped = false;
            heldZoomUseMouseYAxis = CanReadMouseYAxis();
            heldZoomAxisFrame = Time.frameCount;
            heldZoomAxisDragPixels = 0f;
            if (!heldZoomUseMouseYAxis)
            {
                return;
            }
            heldZoomCursorHadPreviousClip = GetClipCursor(out heldZoomPreviousClip);
            NativeCursorRect clip = new NativeCursorRect
            {
                Left = heldZoomCursorX,
                Top = heldZoomCursorY,
                Right = heldZoomCursorX + 1,
                Bottom = heldZoomCursorY + 1,
            };
            if (ClipCursor(ref clip))
            {
                heldZoomCursorClipped = true;
            }
            else
            {
                // 裁剪失败时退回旧的 GetCursorPos/SetCursorPos 读位移方式。
                heldZoomUseMouseYAxis = false;
            }
        }

        /// <summary>
        /// 每帧只取一次纵向位移（向上为正）驱动缩放。裁剪成功后光标由系统留在锚点，
        /// 不再靠 SetCursorPos 回拨；裁剪或原生轴不可用时才退回旧回拨方式。
        /// </summary>
        private void TickHeldZoomCursor()
        {
            if (!heldZoomCursorActive)
            {
                return;
            }
            if (!ctrlZoomActive && !middleDragging)
            {
                EndHeldZoomCursor(false);
                return;
            }
            if (heldZoomCursorClipped && heldZoomUseMouseYAxis)
            {
                if (heldZoomAxisFrame != Time.frameCount)
                {
                    heldZoomAxisFrame = Time.frameCount;
                    try
                    {
                        heldZoomAxisDragPixels = Input.GetAxisRaw("Mouse Y") * UnityMouseAxisPixelsPerUnit;
                    }
                    catch (ArgumentException)
                    {
                        heldZoomAxisDragPixels = 0f;
                        heldZoomUseMouseYAxis = false;
                        ReleaseHeldZoomClip();
                    }
                }
                if (heldZoomCursorClipped)
                {
                    if (heldZoomAxisDragPixels != 0f)
                    {
                        if (ctrlZoomActive)
                        {
                            ApplyCtrlRightDragZoom(heldZoomAxisDragPixels);
                        }
                        else if (middleDragging)
                        {
                            ApplyMiddleDragZoom(heldZoomAxisDragPixels);
                        }
                    }
                    return;
                }
            }
            NativeCursorPoint point;
            if (!GetCursorPos(out point))
            {
                EndHeldZoomCursor(false);
                return;
            }
            int dragDeltaY = heldZoomCursorY - point.Y;
            if ((point.X != heldZoomCursorX || point.Y != heldZoomCursorY)
                && !SetCursorPos(heldZoomCursorX, heldZoomCursorY))
            {
                // 放不回锚点就不能继续按“累计位移”读，否则光标会持续放大同一段移动。
                EndHeldZoomCursor(false);
                return;
            }
            if (dragDeltaY != 0)
            {
                if (ctrlZoomActive)
                {
                    ApplyCtrlRightDragZoom(dragDeltaY);
                }
                else if (middleDragging)
                {
                    ApplyMiddleDragZoom(dragDeltaY);
                }
            }
        }

        private void EndHeldZoomCursor(bool restorePosition)
        {
            if (!heldZoomCursorActive)
            {
                return;
            }
            heldZoomCursorActive = false;
            heldZoomUseMouseYAxis = false;
            ReleaseHeldZoomClip();
            if (restorePosition)
            {
                SetCursorPos(heldZoomCursorX, heldZoomCursorY);
            }
        }

        /// <summary>
        /// 按视口局部坐标的拖动量移动视图。固定模式下鼠标只滚内容行，横纵位移都不改
        /// 播放位置，并始终把播放头钉在视口中心；自由模式仍可平移断开时间与屏幕的绑定。
        /// </summary>
        private void ApplyViewPan(float deltaX, float deltaY)
        {
            viewGliding = false;
            horizontalScrollVelocity = 0f;
            verticalScrollVelocity = 0f;
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                if (deltaX != 0f)
                {
                    ApplyFixedPlayheadDrag(deltaX);
                }
                if (Mathf.Abs(deltaY) > 0f)
                {
                    TimelineViewportPanResult panned = TimelineViewportNavigation.Pan(
                        viewStartTime, verticalScrollOffset, EffectivePixelsPerSecond, 0f, deltaY);
                    verticalScrollOffset = panned.VerticalScrollOffset;
                    ClampVerticalScroll();
                }
                RecenterFixedPlayhead();
                return;
            }

            TimelineViewportPanResult moved = TimelineViewportNavigation.Pan(
                viewStartTime, verticalScrollOffset, EffectivePixelsPerSecond,
                deltaX, deltaY);
            viewStartTime = moved.ViewStartTime;
            verticalScrollOffset = moved.VerticalScrollOffset;
            ClampViewStart();
            ClampVerticalScroll();
        }

        /// <summary>重新以当前指针位置作为右键平移的抓取锚点。</summary>
        private void ResetRightPanPointer(Vector2 screenPosition)
        {
            float px;
            float py;
            rightPanPointerValid = TryGetViewportPointer(screenPosition, out px, out py);
            if (!rightPanPointerValid)
            {
                return;
            }
            rightPanPointerX = px;
            rightPanPointerY = py;
        }

        /// <summary>按原始视口局部坐标跟踪右键平移，指针拖出视口也保持一比一跟手。</summary>
        private void TrackRightPanPointer(Vector2 screenPosition)
        {
            float px;
            float py;
            if (!TryGetViewportPointer(screenPosition, out px, out py))
            {
                rightPanPointerValid = false;
                return;
            }
            if (rightPanPointerValid)
            {
                // 局部 Y 是自上而下，ApplyViewPan 沿用 Unity 指针增量（向上为正），
                // 所以纵向取反号：向下拖内容跟着向下，向上拖内容跟着向上。
                float dx = px - rightPanPointerX;
                float dy = rightPanPointerY - py;
                if (dx != 0f || dy != 0f)
                {
                    ApplyViewPan(dx, dy);
                }
            }
            rightPanPointerX = px;
            rightPanPointerY = py;
            rightPanPointerValid = true;
        }

        /// <summary>固定播放头始终居中；定位中优先采用本帧刚提交的时间，避免回退一帧而弹动。</summary>
        private void RecenterFixedPlayhead()
        {
            float centerTime = panScrubbing && !float.IsNaN(lastSubmittedScrubTime)
                ? lastSubmittedScrubTime
                : PlayheadSeconds;
            viewStartTime = TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                true, viewStartTime, centerTime, bodyWidth, EffectivePixelsPerSecond);
            viewGliding = false;
            horizontalScrollVelocity = 0f;
        }

        /// <summary>开启固定模式 Shift+横向滚轮的定位会话；已有会话直接复用，鼠标拖动不经过这里。</summary>
        private bool StartPanScrub()
        {
            if (panScrubbing)
            {
                return true;
            }
            string status;
            if (!EditorPlaybackBridge.TryBeginTimelineScrub(out status))
            {
                return false;
            }
            panScrubbing = true;
            lastSubmittedScrubTime = float.NaN;
            scrubPending = false;
            RefreshPointerCapture();
            return true;
        }

        /// <summary>固定头仍居中；右键横拖改播放时间而不直接抓动屏幕上的播放头几何。</summary>
        private void ApplyFixedPlayheadDrag(float deltaX)
        {
            if (!StartPanScrub())
            {
                RecenterFixedPlayhead();
                return;
            }
            float baseTime = !float.IsNaN(lastSubmittedScrubTime)
                ? lastSubmittedScrubTime
                : PlayheadSeconds;
            pendingScrubTime = TimelineViewportNavigation.FixedPlayheadScrubTarget(
                baseTime, deltaX, EffectivePixelsPerSecond, MaximumTimelineSeconds);
            scrubPending = true;
            SubmitPendingScrub(true);
            RecenterFixedPlayhead();
        }

        /// <summary>结束固定模式 Shift+横向滚轮的定位会话；顺序清标志防止重入重复提交。</summary>
        private void FinishPanScrub()
        {
            bool wasWheel = wheelPanScrubbing;
            wheelPanScrubbing = false;
            if (wasWheel)
            {
                horizontalScrollVelocity = 0f;
            }
            if (!panScrubbing)
            {
                return;
            }
            if (scrubPending)
            {
                SubmitPendingScrub(true);
            }
            panScrubbing = false;
            scrubPending = false;
            EditorPlaybackBridge.EndTimelineScrub();
            RecenterFixedPlayhead();
            RefreshPointerCapture();
        }

        /// <summary>破坏性取消固定模式的横向拖动定位，不把未确认的滚动提交为编辑动作。</summary>
        private void AbortPanScrub()
        {
            bool wasWheel = wheelPanScrubbing;
            wheelPanScrubbing = false;
            if (wasWheel)
            {
                horizontalScrollVelocity = 0f;
            }
            if (!panScrubbing)
            {
                return;
            }
            panScrubbing = false;
            scrubPending = false;
            EditorPlaybackBridge.EndTimelineScrub(false);
            RefreshPointerCapture();
        }

        /// <summary>
        /// 当前选择集的只读视图，供参数面板跟随。
        /// 面板轮询它而不是订阅回调：分辨率一变，工作台就会
        /// 拆除重建，订阅会在身后留下
        /// 悬空的监听者。轮询本来也是本文件对游戏编辑器
        /// 自身选择集的做法，走 ComputeSelectionFingerprint。
        /// </summary>
        /// <summary>
        /// AI 选中一条事件。**和粘贴后选中走同一条路** ——
        /// 设 selectedEvent + 多选清空 + 置脏，界面立刻跟上。
        /// </summary>
        internal void SelectEventFromAi(LevelEvent target)
        {
            if (target == null)
            {
                return;
            }
            multiSelection.Clear();
            multiSelection.Add(target);
            selectedEvent = target;
            // 只改选中：块描边交给 `MarkBlocksDirty()`，行表不用重建。
            MarkBlocksDirty();
            // 滚到它那儿 —— 不然用户看不到选中了什么。
            // 用 `viewGlideTarget` 而不是直接写 `viewStartTime`：
            // 后者是硬跳，前者有缓动（和拖时间轴那套一致）。
            try
            {
                float at = 0f;
                if (target.floor >= 0)
                {
                    scnEditor editor = scnEditor.instance;
                    if (editor != null && editor.floors != null
                        && target.floor < editor.floors.Count)
                    {
                        scrFloor floor = editor.floors[target.floor];
                        if (floor != null)
                        {
                            at = (float)floor.entryTime;
                        }
                    }
                }
                float visible = Mathf.Max(1f, bodyWidth) / Mathf.Max(1f, EffectivePixelsPerSecond);
                viewGlideTarget = Mathf.Max(0f, at - visible * 0.34f);
            }
            catch (Exception)
            {
                // 滚不过去就算了 —— 选中本身已经生效，位置不对只是次要问题。
            }
        }

        /// <summary>
        /// AI 把播放头跳到某个时间。**走的是拖播放头那套**（`TryScrubTimelineToTime`），
        /// 这样求值器 / 预览 / 时间读数会一起跟上，不会只动一条线。
        /// </summary>
        internal void SeekToTimeFromAi(float seconds)
        {
            if (seconds < 0f)
            {
                return;
            }
            string ignored;
            if (!EditorPlaybackBridge.TryScrubTimelineToTime(seconds, out ignored))
            {
                Main.Logger.Log("[Ai] 跳转被拒：" + ignored);
                return;
            }
            // 视口跟着滚到它 —— 起止都留三分之一的余量，播放头不贴边。
            float visible = Mathf.Max(1f, bodyWidth) / Mathf.Max(1f, EffectivePixelsPerSecond);
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                viewGliding = false;
                viewStartTime = seconds - visible * 0.5f;
            }
            else
            {
                viewGlideTarget = Mathf.Max(0f, seconds - visible * 0.33f);
            }
            lastSubmittedScrubTime = seconds;
            // 只挪播放头 + 视口滑动：块描边交给 `MarkBlocksDirty()`，行表不用重建。
            MarkBlocksDirty();
        }

        internal LevelEvent SelectedEvent
        {
            get { return selectedEvent; }
        }

        /// <summary>
        /// 清掉时间轴自己的选中。游戏侧的 floor / decoration 选中由调用方
        /// 负责（见 EditorPlaybackBridge 的清除选中热键）——本视图的
        /// 高亮大部分是从那边轮询出来的，两边都清才是真的「没选中」。
        /// </summary>
        internal void ClearSelection()
        {
            // **模块也算选中。**
            //
            // 这里原来只清事件和多选 —— 展开的模块框仍然算选中（描边亮着，
            // 按 Del 会去删它），而 Shift+C 的用途就是"什么都不选"。
            bool hadModule = selectedModule != null;
            selectedModule = null;
            selectedModules.Clear();

            if (selectedEvent == null && multiSelection.Count == 0 && !hadModule)
            {
                return;
            }

            selectedEvent = null;
            multiSelection.Clear();
            // 只改选中：块描边交给 `MarkBlocksDirty()`，行表不用重建。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 点空白处：清掉**全部**选中 —— 时间轴的多选、主选中，以及原生那份
        /// 装饰物选中。
        ///
        /// 装饰物必须一起清。它们在时间轴里同样是块（框选、Ctrl 点都能选进来），
        /// 只清前两样会留下一个还高亮着的装饰物 —— 「清除所有选中」就只做了
        /// 一半，而且那个高亮还指着已经不在面板里的东西。
        ///
        /// 这和 <see cref="ClearSelection"/> 是两件事：那个只清时间轴自己的
        /// 两份状态，用在"工作台收起"这类场合；这个是用户主动取消选择。
        /// </summary>
        private void ClearAllSelection()
        {
            scnEditor editor = scnEditor.instance;
            bool hadDecorations = false;
            if (editor != null && editor.selectedDecorations != null)
            {
                hadDecorations = editor.selectedDecorations.Count > 0;
                if (hadDecorations)
                {
                    editor.DeselectAllDecorations();
                }

                // **不能只清列表，必须再无条件清一次框。**
                //
                // 原版 `DeselectAllDecorations` 的第一句是
                // `if (SelectionDecorationIsEmpty()) return;` —— 列表一旦被
                // 我们从下面直接 `Clear()` 掉，那条 API 就永远清不到框。
                // 而框是装饰物对象自己的 `selectionBordersObject`，
                // 跟我们的面板无关：列表空了、框还开着，就成了谁都清不掉的
                // 孤儿态（退出工作台、播放都不会碰它）。
                //
                // `ClearDecorationBorders` 是原生公开方法、幂等、无守卫，
                // 这一点补上是唯一能把孤儿框收掉的地方。
                scrDecorationManager manager = scrDecorationManager.instance;
                if (manager != null)
                {
                    manager.ClearDecorationBorders();
                }
            }

            // **模块也算选中，一起清。**
            //
            // 原来这里只清事件和装饰物 —— 于是点空白处之后，模块**仍然算选中**：
            // 折叠条上的选中描边一直亮着，而且按 Del 会去删那个模块，
            // 而用户以为自己只是点了一下空白。实测报的就是
            // 「点别处取消选中 → 描边没消失」。
            bool hadModule = selectedModule != null;
            selectedModule = null;
            selectedModules.Clear();

            if (selectedEvent == null && multiSelection.Count == 0
                && !hadDecorations && !hadModule)
            {
                return;
            }

            selectedEvent = null;
            multiSelection.Clear();
            // 只改选中。`multiSelection` 不进 `selectionFingerprint`，所以必须
            // 显式重绑块：不然"只选了多选里的几个、主选中本来就空"时描边不灭。
            // 行表不用重建。
            MarkBlocksDirty();

            if (owner != null)
            {
                owner.SetSceneSelectionStatus(string.Empty);
            }
        }

        // ---------------------------------------------------------------- 多选与框选

        /// <summary>
        /// 时间轴自己的**多选**集合。
        ///
        /// `selectedEvent` 仍然是"主选中"—— 参数栏显示的那一个、同步给原生
        /// 编辑器的也是那一个。这个集合是它旁边的补充，两者都算"选中"
        /// （见 IsTimelineItemSelected）。
        ///
        /// **装饰物不走这里**：原生编辑器自己就有一份 `selectedDecorations`
        /// 列表，装饰物天然多选，本视图只负责把它读出来判断。
        /// </summary>
        private readonly HashSet<LevelEvent> multiSelection = new HashSet<LevelEvent>();

        private bool marqueePending;
        private Vector2 marqueePressPoint;
        private bool marqueeActive;
        /// <summary>
        /// 框选的**起点，存内容坐标**（X = 秒，Y = 行）。
        ///
        /// 原来存的是视口像素坐标 —— 于是拖框的过程中滚一下时间轴，
        /// 起点钉在屏幕上不动，框就跟着视口走，永远选不到"滚过去"的那些块。
        /// 用户原话：「有时想滚动时间轴一起选上后面的都选不了」。
        ///
        /// 存内容坐标之后，滚动 / 缩放时起点跟着谱面走，框自然越拉越长。
        /// 这正是本文件那条硬规矩：跨帧保留的几何一律存内容坐标。
        /// </summary>
        private Vector2 marqueeStartContent;
        /// <summary>框的另一角（鼠标位置）。**这个存视口坐标是对的** —— 鼠标不随滚动移动。</summary>
        private Vector2 marqueeCurrent;
        private RectTransform marqueeBand;

        private static readonly Color MarqueeFill = new Color(0.45f, 0.75f, 1f, 0.16f);
        private static readonly Color MarqueeBorder = new Color(0.45f, 0.75f, 1f, 0.55f);

        /// <summary>Ctrl 是否按住：Ctrl+右键上下拖动用于缩放。</summary>
        private static bool ControlDragZoomHeld
        {
            get
            {
                return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            }
        }

        /// <summary>当前多选里的条目（框选 / Shift+点击选的）。拖动、删除、复制都读它。</summary>
        internal ICollection<LevelEvent> MultiSelection
        {
            get { return multiSelection; }
        }

        /// <summary>
        /// 视图局部坐标 → **以视口左上角为原点**的坐标（x 向右、y 向下）。
        ///
        /// 统一成这一套是因为代码里其它地方（SetTopLeftRect、TryGetViewportPoint）
        /// 都是这个约定；而 `ScreenPointToLocalPointInRectangle` 给的是以
        /// **轴心**为原点的坐标，轴心在哪不确定，所以这里用 rect 的边界换算，
        /// 和轴心无关。
        /// </summary>
        private Vector2 ToViewportTopLeft(Vector2 local)
        {
            Rect rect = viewport.rect;
            return new Vector2(local.x - rect.xMin, rect.yMax - local.y);
        }

        /// <summary>
        /// <see cref="TryGetViewportPoint(Vector2, out float, out float)"/> 的
        /// Vector2 版本，只为了框选时写起来短一点。**坐标约定必须和那边一致**
        /// （左上角为原点、y 向下），否则框的位置会和判断用的位置对不上。
        /// </summary>
        private bool TryGetViewportPoint(Vector2 screenPosition, out Vector2 point)
        {
            float x;
            float y;
            if (!TryGetViewportPoint(screenPosition, out x, out y))
            {
                point = Vector2.zero;
                return false;
            }

            point = new Vector2(x, y);
            return true;
        }


        private void BeginMarquee(Vector2 point,
            [System.Runtime.CompilerServices.CallerMemberName] string from = "")
        {
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] BeginMarquee from=" + from);
            }
            marqueeActive = true;
            marqueeStartContent = ViewportPointToContent(point);
            marqueeCurrent = point;
            EnsureMarqueeBand();
            UpdateMarqueeBand();
        }

        private void EnsureMarqueeBand()
        {
            if (marqueeBand != null || viewport == null)
            {
                return;
            }

            GameObject band = new GameObject("MarqueeBand", typeof(RectTransform));
            band.transform.SetParent(viewport, false);
            marqueeBand = band.GetComponent<RectTransform>();
            // 左上角锚点 + 左上角轴心，和 SetTopLeftRect 一套；这样
            // anchoredPosition 就是"距视口左上角的距离"。
            marqueeBand.anchorMin = new Vector2(0f, 1f);
            marqueeBand.anchorMax = new Vector2(0f, 1f);
            marqueeBand.pivot = new Vector2(0f, 1f);

            Image fill = band.AddComponent<Image>();
            // 用现成的两张：实心圆角做底、空心圆角做边 —— 都是本视图
            // 已有的 sprite，不必为框选再生成一套。
            if (roundedSprite != null)
            {
                fill.sprite = roundedSprite;
                fill.type = Image.Type.Sliced;
            }
            fill.color = MarqueeFill;
            fill.raycastTarget = false;

            GameObject borderObject = new GameObject("Border", typeof(RectTransform));
            borderObject.transform.SetParent(band.transform, false);
            RectTransform border = borderObject.GetComponent<RectTransform>();
            border.anchorMin = Vector2.zero;
            border.anchorMax = Vector2.one;
            border.offsetMin = Vector2.zero;
            border.offsetMax = Vector2.zero;
            Image borderImage = borderObject.AddComponent<Image>();
            if (outlineSprite != null)
            {
                borderImage.sprite = outlineSprite;
                borderImage.type = Image.Type.Sliced;
            }
            borderImage.color = MarqueeBorder;
            borderImage.raycastTarget = false;

            band.SetActive(false);
        }

        private void UpdateMarqueeBand()
        {
            if (marqueeBand == null)
            {
                return;
            }

            Vector2 start = ContentToViewportPoint(marqueeStartContent);
            Vector2 min = Vector2.Min(start, marqueeCurrent);
            Vector2 max = Vector2.Max(start, marqueeCurrent);
            SetTopLeft(marqueeBand, min.x, min.y, max.x - min.x, max.y - min.y);
            if (!marqueeBand.gameObject.activeSelf)
            {
                marqueeBand.gameObject.SetActive(true);
            }
            // 拉出来的框必须在所有块之上，否则扫过时会被块盖住。
            marqueeBand.SetAsLastSibling();
        }

        private Rect MarqueeViewportRect()
        {
            Vector2 start = ContentToViewportPoint(marqueeStartContent);
            Vector2 min = Vector2.Min(start, marqueeCurrent);
            Vector2 max = Vector2.Max(start, marqueeCurrent);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        /// <summary>
        /// 视口坐标（左上原点、y 向下）→ **内容坐标**（X = 秒，Y = 行）。
        ///
        /// 和 `LocalToModulePoint` 同一套换算 —— 行高和 `EffectiveRulerHeight` 都算进去，
        /// 所以改行高、滚视口之后起点仍然贴在谱面的同一处。
        /// </summary>
        private Vector2 ViewportPointToContent(Vector2 point)
        {
            TimelineViewport coord = CurrentViewport;
            return new Vector2(
                coord.XToTime(point.x),
                coord.ViewportYToContentY(point.y));
        }

        /// <summary>内容坐标 → 视口坐标。`ViewportPointToContent` 的反向。</summary>
        private Vector2 ContentToViewportPoint(Vector2 content)
        {
            TimelineViewport coord = CurrentViewport;
            return new Vector2(
                coord.TimeToX(content.x),
                coord.ContentYToViewportY(content.y));
        }

        private void FinishMarquee(
            [System.Runtime.CompilerServices.CallerMemberName] string from = "")
        {
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] FinishMarquee from=" + from
                    + " active=" + marqueeActive);
            }
            if (!marqueeActive)
            {
                return;
            }
            marqueeActive = false;
            if (marqueeBand != null)
            {
                marqueeBand.gameObject.SetActive(false);
            }

            Rect band = MarqueeViewportRect();
            // 左键空白拖动即使只拉出很小的框，也只是点了一下空白：清选中，不切换某颗块。
            if (band.width < 4f && band.height < 4f)
            {
                ClearAllSelection();
                return;
            }

            ApplyMarqueeSelection(band);
        }

        /// <summary>
        /// 按住 Ctrl 点一下**空白处**：光标下没有块就清空多选。
        /// 点在块上的那条路不在这里 —— 见 <see cref="ToggleSelectionOf"/>。
        /// </summary>
        private void ToggleSelectionAt(Vector2 point)
        {
            ToggleSelectionOf(FindItemAtViewportPoint(point));
        }

        /// <summary>
        /// 把一个块**切换**进出多选；传 null（点在空白处）则清空多选。
        ///
        /// 两条路都汇到这里：
        ///   · 视图那条 —— Ctrl 从**空白处**按下、几乎没动就松手，框太小，
        ///     当成"点了一下"（见 <see cref="FinishMarquee"/>）。
        ///   · 块那条（**主路**）—— 直接 Ctrl 点在块身上（见 <see cref="ActivateBlock"/>）。
        ///
        /// 块已经不再有 GameObject，两条路都在视图里，共用同一套视口坐标命中。
        /// </summary>
        private void ToggleSelectionOf(TimelineItem hit)
        {
            if (hit == null || hit.Event == null)
            {
                multiSelection.Clear();
                // 只改选中。`multiSelection` 不进 `selectionFingerprint`，
                // 补一次块重绑；行表不用重建。
                MarkBlocksDirty();
                return;
            }

            // **第一次 Ctrl+点击要把主选中那一个也收进来。**
            //
            // 不然「普通点一下 A，再 Ctrl 点 B、C」得到的是 {B, C} ——
            // A 还高亮着却不在这一批里，删除、复制、批量改参全都会漏掉它。
            // 明明看着选上了，实际没算数。
            //
            // 加选最常见的起手就是「先点一个，再 Ctrl 加」，所以第一次
            // Ctrl+点击的时候先把当前主选中并进来，后续各次就都是纯切换了。
            if (multiSelection.Count == 0 && selectedEvent != null
                && !selectedEvent.IsDecoration)
            {
                multiSelection.Add(selectedEvent);
            }

            if (!multiSelection.Add(hit.Event))
            {
                multiSelection.Remove(hit.Event);

                // 反选到空：连主选中一起清掉。
                //
                // 不清的话，对一个单独选中的块 Ctrl 点两下会「第一下没反应、
                // 第二下也没反应」—— 因为它每次都被并回来又拿掉。清掉之后
                // Ctrl 点两下就是彻底的取消选中。
                if (multiSelection.Count == 0)
                {
                    selectedEvent = null;
                    if (owner != null)
                    {
                        owner.SetSceneSelectionStatus(string.Empty);
                    }
                }

            }

            // 多选集合变了，块描边要立刻重绑；行表不用重建。
            MarkBlocksDirty();
        }

        /// <summary>框选：把与框相交的块全部放进多选。</summary>
        private void ApplyMarqueeSelection(Rect band)
        {
            // **和 ImGui 那条框选走同一个实现。** 以前这里遍历 marker 池
            // 拿 uGUI 的矩形判交，删掉 marker 之后只剩一份几何真相
            // （`TimelineBlockGeometry`），没有第二套可借了。
            SelectBlocksInRect(band.xMin, band.yMin, band.xMax, band.yMax);
            if (owner != null)
            {
                owner.SetSceneSelectionStatus(multiSelection.Count == 0
                    ? string.Empty
                    : "框选 " + multiSelection.Count + " 个事件");
            }
        }

        /// <summary>
        /// 视口坐标下最上面那一块。没有则 null。
        ///
        /// **几何和绘制同源**：`blockViews` 是画布拿去摆块的那份数据，
        /// 命中判定照 `TimelineBlockGeometry.Compute` 重算一遍 —— 所以
        /// "看得见就点得中"。视口外的块直接跳过（画布也不画它们）。
        /// </summary>
        private TimelineItem FindItemAtViewportPoint(Vector2 point)
        {
            TimelineItem item;
            TimelineBlockRect ignoredRect;
            return TryHitBlock(point, out item, out ignoredRect) ? item : null;
        }

        /// <summary>
        /// 视口坐标下最上面那一块，顺带把它的矩形也带出来。
        ///
        /// 矩形是调用方马上要用的东西（判左右边缘、算抓取偏移），
        /// 让命中再算一遍等于把同一份几何算两遍 —— 而且两次之间视图
        /// 可能已经动过，拿到的是两个不同的矩形。
        /// </summary>
        private bool TryHitBlock(Vector2 point, out TimelineItem item, out TimelineBlockRect blockRect)
        {
            item = null;
            blockRect = default(TimelineBlockRect);
            TimelineViewport coord = CurrentViewport;
            // 后摆的块画在上面，所以从后往前找第一个命中的。
            for (int i = blockViews.Count - 1; i >= 0; i--)
            {
                BlockView block = blockViews[i];
                if (block.Event == null)
                {
                    continue;
                }
                TimelineBlockRect candidate = TimelineBlockGeometry.Compute(
                    block.Time, block.Duration, block.Row, coord);
                if (!BlockRectIsOnScreen(candidate))
                {
                    continue;
                }
                if (point.x < candidate.Left || point.x > candidate.Right)
                {
                    continue;
                }
                if (point.y < candidate.Top || point.y > candidate.Bottom)
                {
                    continue;
                }
                item = FindItemForEvent(block.Event);
                blockRect = candidate;
                return item != null;
            }
            return false;
        }

        /// <summary>
        /// 指针在块的哪个边缘上。
        ///
        /// 判据和原来 `TimelineBlockDrag.DetectEdges` 等价，只是坐标从块的
        /// 局部空间换成了视口空间：块左端滑出视口时 `Left` 是负的，
        /// 光标自然落不进那 6 像素，也就不会误判成"抓左边缘"。
        /// </summary>
        private static void ResolveBlockEdgeZone(Vector2 point, TimelineBlockRect blockRect,
            out bool onLeftEdge, out bool onRightEdge)
        {
            onLeftEdge = point.x - blockRect.Left <= BlockEdgeZone;
            onRightEdge = blockRect.Right - point.x <= BlockEdgeZone;
            // 块被压得很窄时两边都会命中，此时按光标离哪边近算 ——
            // 否则左边缘永远优先，右边的块没法改时长。
            if (onLeftEdge && onRightEdge)
            {
                if (point.x - blockRect.Left <= blockRect.Right - point.x)
                {
                    onRightEdge = false;
                }
                else
                {
                    onLeftEdge = false;
                }
            }
        }

        /// <summary>
        /// 这个块在视口里露出来了吗。
        ///
        /// 判据和 `UpdateBlocks` 的绘制剔除**逐条对齐**：横向整块滑出、
        /// 纵向被标尺带盖住或掉到视口下面，都不算露出来。
        /// 不这么判的话，滚出屏幕的块也能被点中 —— 用户按在空白处却
        /// 打开了别处的菜单。
        /// </summary>
        private bool BlockRectIsOnScreen(TimelineBlockRect blockRect)
        {
            if (blockRect.Right <= 0f || blockRect.Left >= bodyWidth)
            {
                return false;
            }
            if (blockRect.Bottom <= EffectiveRulerHeight || blockRect.Top >= bodyHeight)
            {
                return false;
            }
            return true;
        }

        // ---------------------------------------------------------------- 删除 / 复制 / 粘贴

        /// <summary>
        /// 时间轴自己的选集：**多选优先，否则主选中那一个**，装饰物也在内。
        ///
        /// 删除 / 复制 / 剪切 / 参数栏都走这一份。装饰物块在框选、Ctrl 点选
        /// 时只会进 `multiSelection`，游戏那侧的 `selectedDecorations` 不会被填，
        /// 所以任何"按选中做事"的操作都得以这份为准。
        ///
        /// 参数栏必须走这个而不是 `TimelineSelection`：那个只认主选中，
        /// Ctrl 只选了一个、或反选到只剩一个的时候它还是 null，
        /// 面板会整个空掉，看着像"选中了却没反应"。
        /// </summary>
        internal List<LevelEvent> PanelSelection()
        {
            List<LevelEvent> targets = new List<LevelEvent>();
            if (multiSelection.Count > 0)
            {
                foreach (LevelEvent levelEvent in multiSelection)
                {
                    if (levelEvent != null)
                    {
                        targets.Add(levelEvent);
                    }
                }
                return targets;
            }

            if (selectedEvent != null)
            {
                targets.Add(selectedEvent);
            }
            return targets;
        }

        /// <summary>
        /// 这一帧参数栏该看谁（带装饰物那份）。
        ///
        /// <see cref="PanelSelection"/> 只看时间轴自己的两套选中（多选 / 主选中），
        /// 而**左栏那个装饰物列表点一行走的是游戏那一侧**——
        /// `editor.SelectDecoration`，它一个字都不碰时间轴的主选中。
        /// 于是"从左栏选一个装饰物，参数栏没反应"。
        ///
        /// 合并规则取"谁更像最新一次明确的动作"：
        ///   · 时间轴多选有东西 → 听它（那是框选/批量）
        ///   · 否则游戏那一侧有装饰物选中 → 听它
        ///   · 再否则 → 主选中那一个
        ///
        /// **必须在游戏那份非空时优先于主选中**：从时间轴上点一个普通事件之后
        /// 主选中会更新，但装饰物那份不会自己消失 —— 反过来优先的话，
        /// 参数栏会一直停在那个装饰物上。
        /// </summary>
        internal List<LevelEvent> PanelSelectionWithDecorations()
        {
            List<LevelEvent> targets = new List<LevelEvent>();
            if (multiSelection.Count > 0)
            {
                return PanelSelection();
            }

            scnEditor editor = scnEditor.instance;
            if (editor != null && editor.selectedDecorations != null
                && editor.selectedDecorations.Count > 0)
            {
                for (int i = 0; i < editor.selectedDecorations.Count; i++)
                {
                    if (editor.selectedDecorations[i] != null)
                    {
                        targets.Add(editor.selectedDecorations[i]);
                    }
                }
                if (targets.Count > 0)
                {
                    return targets;
                }
            }

            return PanelSelection();
        }

        /// <summary>
        /// 删掉选中的东西，记成**一条**撤销记录。
        ///
        /// 选中来自两处：时间轴的多选（事件）、以及**画面里选中的**
        /// （原生编辑器的 `selectedDecorations`）。用户按一次 Delete 就是
        /// 一次操作，所以两边合成一条命令 —— 撤销按一次就全回来。
        /// </summary>
        internal bool DeleteSelection(out string status)
        {
            status = null;

            // **只读模式：删除也是改谱面，拦住。**
            //
            // 顺带说一声 —— 同"加事件"那条：工作台每次打开都回到只读（那个状态
            // 没存进设置），静默拦住会让人以为"按钮坏了"。
            // 剪切（`CutSelection`）走的就是这个入口，一并挡住。
            if (owner != null && !owner.AllowEdit())
            {
                // 把原因回传（**文案取自同一处**）：热键处理要靠"有没有原因"决定
                // 吃不吃掉这个键，见 `EditorPlaybackBridge` 里那段。
                // 提示那边 `AllowEdit` 已经发过了。
                status = EditorStudioOverlay.ReadOnlyEditMessage;
                return false;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null)
            {
                return false;
            }

            // **删除要用不滤装饰物的那份选集。**
            //
            // 装饰物（`AddDecoration` / `AddText`）块只有"在时间轴上直接点一下"
            // 才会被 `SyncSceneSelection` 填进游戏那侧的 `selectedDecorations` ——
            // **框选和 Ctrl 点选都不填**，于是那些装饰物块看着选中了，按 Delete
            // 却一个都不删。
            //
            // `RemoveSelection` 本来就会按"目标实际躺在 events 还是 decorations 里"
            // 分类，所以这里直接把全都交给它，重复的它自己会去重。
            List<LevelEvent> targets = PanelSelection();

            List<LevelEvent> decorations = new List<LevelEvent>();
            if (editor.selectedDecorations != null)
            {
                for (int i = 0; i < editor.selectedDecorations.Count; i++)
                {
                    if (editor.selectedDecorations[i] != null)
                    {
                        decorations.Add(editor.selectedDecorations[i]);
                    }
                }
            }

            if (targets.Count == 0 && decorations.Count == 0)
            {
                return false;
            }

            // **删之前先炸一遍粒子** —— 删完块就从 `blockViews` 里消失了，
            // 那时再找位置和颜色已经来不及。
            BurstDeletedBlocks(targets, decorations);

            int removed;
            if (!EditorCommandHistory.RemoveSelection(editor, targets, decorations, out removed))
            {
                return false;
            }

            // 装饰物已经不在谱面里了，原生那份选中还指着它们 —— 不清掉
            // 面板会拿着一批死引用继续显示。
            if (editor.selectedDecorations != null)
            {
                editor.selectedDecorations.Clear();
            }
            multiSelection.Clear();
            selectedEvent = null;

            // **立刻把这些块从视图里摘掉，别等下一次重新分析谱面。**
            //
            // 原来只标视图脏，而块真正消失要等 `RefreshData`
            // （0.5 秒一轮）。表现就是「粒子先炸、块还在原地愣一下才消失」——
            // 用户看到的延迟感就是这个。
            //
            // **光从 `blockViews` 里剔除不够**：`CollectBlocks` 重建时
            // 用的是缓存的 `cachedOrdered`（按 `laneItemsVersion` 判失效），
            // 而版本号要等 `RefreshData` 重建完 `laneItems` 才自增 ——
            // 剔掉的块下一帧又回来了。所以必须强制刷新一次数据源。
            RemoveBlocksFromView(targets, decorations);
            // `RefreshData(true)` 自己会置 `layoutDirty` + `MarkBlocksDirty`，
            // 这里不再重复置脏。
            RefreshData(true);
            status = "已删除 " + removed + " 项";
            return true;
        }

        /// <summary>
        /// 把一批事件对应的块从 `blockViews` 里摘掉，并让下一帧强制重绑。
        ///
        /// 删完立刻生效，不等 `RefreshData` —— 那个要 0.5 秒一轮，
        /// 期间块还画在屏幕上，和已经炸掉的粒子对不上。
        /// </summary>
        private void RemoveBlocksFromView(List<LevelEvent> targets,
            List<LevelEvent> decorations)
        {
            if (blockViews.Count == 0)
            {
                return;
            }
            for (int i = blockViews.Count - 1; i >= 0; i--)
            {
                BlockView block = blockViews[i];
                if (block.Event == null)
                {
                    continue;
                }
                if (targets.Contains(block.Event) || decorations.Contains(block.Event))
                {
                    blockViews.RemoveAt(i);
                }
            }
            // 强制下一帧重绑：`BlocksViewUnchanged` 会看这个版本号。
            blocksDirtyVersion++;
        }

        /// <summary>
        /// 被删的块炸成粒子。**必须在真正删除之前调** —— 删完
        /// `blockViews` 里就没有这些块了，位置和颜色都找不回来。
        ///
        /// 粒子颜色取自**块自己的底色**，所以不同车道的事件炸出来是不同颜色，
        /// 一眼能看出刚才删的是什么。
        /// </summary>
        private void BurstDeletedBlocks(List<LevelEvent> targets,
            List<LevelEvent> decorations)
        {
            if (particleLayer == null)
            {
                EnsureParticleLayer();
            }
            if (particleLayer == null || particleBurst == null)
            {
                return;
            }

            // 用块当前在画布上的矩形和颜色。`blockViews` 是绘制用的那一份，
            // 和肉眼看到的位置一致。
            // 换算统一走 `TimelineViewport` —— 时间轴唯一的一处坐标入口。
            TimelineViewport coord = CurrentViewport;
            float blockHeight = BlockHeightPixels;
            int burstCount = 0;

            for (int i = 0; i < blockViews.Count; i++)
            {
                BlockView block = blockViews[i];
                if (block.Event == null)
                {
                    continue;
                }
                if (!targets.Contains(block.Event) && !decorations.Contains(block.Event))
                {
                    continue;
                }
                TimelineBlockRect blockRect = TimelineBlockGeometry.Compute(
                    block.Time, block.Duration, block.Row, coord);
                float left = blockRect.Left;
                float width = blockRect.Width;
                float top = blockRect.Top;

                Color color = block.BlockColor;
                color.a = 1f;
                particleBurst.Burst(
                    new Rect(left, top, width, blockHeight),
                    color, ParticlePerBlock);
                burstCount++;
                // 一次删太多块时别把粒子堆爆 —— 前 40 块有粒子就够了。
                if (burstCount >= MaxBurstBlocks)
                {
                    break;
                }
            }

            if (burstCount > 0)
            {
                particleBurstActive = true;
            }
        }

        /// <summary>每个块炸几颗粒子。用户选的「少」那一档。</summary>
        private const int ParticlePerBlock = 10;

        /// <summary>一次最多给多少块炸粒子（防批量删除时卡顿）。</summary>
        private const int MaxBurstBlocks = 40;

        /// <summary>
        /// 建粒子层。挂在视口下面，**在块层之上** —— 粒子要盖住正在消失的块。
        /// </summary>
        private void EnsureParticleLayer()
        {
            if (particleLayer != null || viewport == null)
            {
                return;
            }
            particleLayer = CreateRect("ParticleLayer", viewport,
                0f, 0f, bodyWidth, bodyHeight);
            particleBurst = particleLayer.gameObject.AddComponent<UiParticleBurst>();
            particleBurst.raycastTarget = false;
            particleLayer.SetAsLastSibling();
        }

        /// <summary>每帧推进粒子。没有活粒子时把层收起来，不占绘制。</summary>
        private void TickParticles()
        {
            if (!particleBurstActive || particleBurst == null)
            {
                return;
            }
            if (particleBurst.Step(Time.unscaledDeltaTime))
            {
                return;
            }
            // 全死光了：停掉，别每帧再问一次。
            particleBurstActive = false;
        }

        internal int CopySelection()
        {
            // 走不滤装饰物的那一份：装饰物同样能复制粘贴（落库方式不同，
            // 由剪贴板按 `IsDecoration` 分流）。
            return EditorTimelineClipboard.Copy(PanelSelection());
        }

        /// <summary>剪切 = 复制 + 删除。复制没成功就不删 —— 否则东西没了还没得粘。</summary>
        internal bool CutSelection(out string status)
        {
            status = null;
            int copied = CopySelection();
            if (copied == 0)
            {
                return false;
            }

            string deleteStatus;
            if (!DeleteSelection(out deleteStatus))
            {
                return false;
            }

            status = "已剪切 " + copied + " 项";
            return true;
        }

        /// <summary>
        /// 把剪贴板粘到**播放头所在格**。
        ///
        /// 落点用播放头而不是鼠标：位置是可预期的，而鼠标在拖动/滚动时
        /// 会飘。事件表用 `seqID` 当格号（原生 AddEventAtSelected 就是
        /// 拿 `selectedFloors[0].seqID` 当 floor 的）。
        /// </summary>
        internal bool PasteAtPlayhead(out string status)
        {
            status = null;

            // 只读模式：粘贴会往谱面里加事件，拦住（原因回传，见删除那条的说明）。
            if (owner != null && !owner.AllowEdit())
            {
                status = EditorStudioOverlay.ReadOnlyEditMessage;
                return false;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null || editor.floors == null
                || editor.floors.Count == 0 || !EditorTimelineClipboard.HasContent)
            {
                return false;
            }

            int floorIndex = Mathf.Clamp(
                LowerBoundFloors(editor.floors,
                    EditorPlaybackBridge.ReadSnapshot().CurrentTime) - 1,
                0, editor.floors.Count - 1);
            int seq = editor.floors[floorIndex].seqID;

            int firstIndex = editor.events.Count;
            List<LevelEvent> created = EditorTimelineClipboard.Paste(editor, seq);
            if (created.Count == 0)
            {
                return false;
            }

            // **撤销分两种记法。** 事件走批量插入；装饰物走
            // `RecordDecorationCreate`（记的是"插在 decorations 的第几项"），
            // 混用会让撤销指向错误的位置。
            //
            // 装饰物没有批量接口，用 BeginBatch 攒成一条复合命令 ——
            // 粘五个装饰物不该要按五次 Ctrl+Z。
            List<LevelEvent> createdEvents = new List<LevelEvent>();
            List<LevelEvent> createdDecorations = new List<LevelEvent>();
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i].IsDecoration)
                {
                    createdDecorations.Add(created[i]);
                }
                else
                {
                    createdEvents.Add(created[i]);
                }
            }

            if (createdEvents.Count > 0)
            {
                EditorCommandHistory.RecordEventCreates(editor, createdEvents, firstIndex);
            }
            if (createdDecorations.Count > 0)
            {
                EditorCommandHistory.BeginBatch(
                    "粘贴 " + createdDecorations.Count + " 个装饰物");
                try
                {
                    for (int i = 0; i < createdDecorations.Count; i++)
                    {
                        LevelEvent decoration = createdDecorations[i];
                        EditorCommandHistory.RecordDecorationCreate(
                            editor, decoration, editor.decorations.IndexOf(decoration));
                    }
                }
                finally
                {
                    EditorCommandHistory.EndBatch();
                }
            }

            // 粘完就选中它们 —— 用户要能立刻看见粘到了哪、接着改。
            multiSelection.Clear();
            for (int i = 0; i < created.Count; i++)
            {
                multiSelection.Add(created[i]);
            }
            selectedEvent = created[0];
            // 粘贴后选中集换了，块上的描边要立刻跟上。
            // 行表与块清单等随后的 `RefreshData` 轮询重建（它自己会置 `layoutDirty`）——
            // 此刻 `laneItems` 还是旧的，提前置也排不出正确的行号。
            MarkBlocksDirty();

            status = "已粘贴 " + created.Count + " 项到第 " + seq + " 格";

            // **滚到粘出来的块那儿。**
            //
            // 新块的行号会被 `RebindBlockPlacements` 的防重叠兜底顶到很下面
            // （它会一路 `++maxRow` 找到空行）—— 数据是对的，但早就滚出视口，
            // 用户看到的就是"粘贴没生效"。滚过去才看得见。
            //
            // 行号要等重绑之后才有，而重绑在下一帧的 `EnsureBlockPlacements`，
            // 所以这里只记一个待办，由 `Update` 收尾。
            pendingRevealEvent = created[0];

            // **落的行：留到重绑时现算**（那时其他块已经定好位）。
            // 见 `pendingPasteEvents` 的说明。
            for (int i = 0; i < created.Count; i++)
            {
                pendingPasteEvents.Add(created[i]);
            }
            return true;
        }

        /// <summary>粘贴之后要滚过去看的那一个事件。null = 没有待办。</summary>
        private LevelEvent pendingRevealEvent;

        /// <summary>为了滚到那个块已经重试了几次（新事件要等求值器重建才进清单）。</summary>
        private int revealAttempts;

        /// <summary>
        /// 这一块该落在第几行：**同一时间位置上最底那块的下方一格**。
        ///
        /// 判「同一时间位置」用画出来的宽度（和重叠判定同一套），所以零时长块
        /// 也按它实际占的横向空间算。时间上完全不重叠的那些块不算 ——
        /// 它们本来就在别的时段，把粘贴块塞到它们下面没有意义。
        ///
        /// **必须在重绑途中调用**：那时 `blockPlacements` 里已经定好位的就是
        /// "这一段时间现有的块"，算出来的才是真正的下方。
        ///
        /// 一个都找不到（这段时间本来就没块）就落第 0 行。
        /// </summary>
        private int BottomRowNear(TimelineItem item)
        {
            if (item == null)
            {
                return 0;
            }
            float speed = Mathf.Max(1f, pixelsPerSecond);
            float selfLeft = item.StartTime * speed;
            float selfRight = selfLeft + TimelineBlockGeometry.DrawnWidth(
                item.Duration, speed);

            int bottom = -1;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement other = blockPlacements[i];
                if (other == null || other.Item == null)
                {
                    continue;
                }
                float otherLeft = other.Time * speed;
                float otherRight = otherLeft + TimelineBlockGeometry.DrawnWidth(
                other.Item.Duration, speed);
                if (!TimelineRowLayout.Overlaps(selfLeft, selfRight, otherLeft, otherRight))
                {
                    continue;
                }
                if (other.Row > bottom)
                {
                    bottom = other.Row;
                }
            }
            return bottom + 1;
        }

        /// <summary>把视图滚动到某个事件块那儿（横向 + 纵向）。找不到块就返回 false。</summary>
        /// <remarks>
        /// **只滚真的看不见的那一维。**
        ///
        /// 这个入口唯一的用途是「粘贴之后让用户看见粘出来的块」，而粘贴的
        /// 落点就是**播放头所在的格** —— 它本来就在视口里。以前无条件
        /// 「纵向居中 + 横向挪到左边三分之一」，于是每次粘贴都把视图整体推一下；
        /// 而跟随播放头的模式下一帧又会把它拉回原位，
        /// 用户看到的就是「粘贴时播放头（时间轴）跳一下再回到正常位置」。
        ///
        /// 现在改成：在视口里就一个字都不动；只有新块真的落在视口外
        /// （粘贴到很下面某一行、或者横向离得远）才滚过去。
        /// </remarks>
        internal bool RevealEvent(LevelEvent target)
        {
            if (target == null)
            {
                return false;
            }
            EnsureBlockPlacements();
            BlockPlacement placement = FindPlacementForEvent(target);
            if (placement == null)
            {
                return false;
            }

            // 纵向：整块都在可视带里就不动。判据和 `ScrollVerticallyToRow`
            // 用的是同一套（行号的 y = row * 步距，块高 = BlockHeightPixels）。
            float rowTop = placement.Row * BlockStridePixels;
            float rowBottom = rowTop + BlockHeightPixels;
            float bandTop = verticalScrollOffset;
            float bandBottom = verticalScrollOffset + Mathf.Max(1f, bodyHeight - EffectiveRulerHeight);
            if (rowTop < bandTop - 1f || rowBottom > bandBottom + 1f)
            {
                ScrollVerticallyToRow(placement.Row);
            }

            // 横向：块的左右边缘都留在这条带里就不动。
            // 留一点余量，贴着边的块也算"看不清"，还是要滚。
            float scale = cameraZoom;
            float visible = bodyWidth / EffectivePixelsPerSecond;
            float margin = Mathf.Min(Mathf.Max(BlockMinWidth * scale, visible * 0.08f),
                visible * 0.4f);
            float blockLeft = placement.Time;
            TimelineBlockRect blockRect = TimelineBlockGeometry.Compute(
                placement.Time,
                placement.Item == null ? 0f : placement.Item.Duration,
                placement.Row,
                CurrentViewport);
            float blockRight = placement.Time + (blockRect.Width / EffectivePixelsPerSecond);
            if (followMode != TimelineFollowMode.CenteredPlayhead
                && (blockLeft < viewStartTime + margin
                    || blockRight > viewStartTime + visible - margin))
            {
                // 自由模式把它放到左侧三分之一处；固定模式横向只能由播放头位置决定。
                viewStartTime = placement.Time - visible * 0.33f;
            }

            // 只是把视图滚到这块：行表不用重建，块重绑交给 `MarkBlocksDirty()`。
            MarkBlocksDirty();
            return true;
        }

        internal void Initialize(RectTransform timelineRoot, TMP_FontAsset timelineFont, EditorStudioOverlay timelineOwner)
        {
            owner = timelineOwner;
            root = timelineRoot;
            if (!laneFilterStateInitialized)
            {
                laneFilterStateInitialized = true;
                for (int i = 0; i < LaneCount; i++)
                {
                    laneVisible[i] = true;
                }
            }
            font = timelineFont;
            rowHeight = Mathf.Clamp(
                Main.Settings == null ? DefaultRowHeight : Main.Settings.TimelineRowHeight,
                MinimumRowHeight,
                MaximumRowHeight
            );
            if (Main.Settings != null)
            {
                Main.Settings.TimelineRowHeight = rowHeight;
            }
            for (int i = 0; i < laneItems.Length; i++)
            {
                laneItems[i] = new List<TimelineItem>();
            }

            roundedSprite = CreateRoundedSprite();
            outlineSprite = CreateOutlineSprite();
            BuildUi();
            viewInitialized = true;
            // 第一张谱排完版后，横向缩放直接给到最大（见 `pendingZoomToMaximum`）。
            pendingZoomToMaximum = true;
            UpdateZoomText();
            RefreshData(true);
        }

        private void OnDestroy()
        {
            EndHeldZoomCursor(true);
            AbortPanScrub();
            rightPanPointerValid = false;
            rightPanPending = false;
            rightPanActive = false;
            ctrlZoomPending = false;
            ctrlZoomActive = false;
            if (toolkitCanvas != null)
            {
                toolkitCanvas.Destroy();
                toolkitCanvas = null;
            }
            // 销毁时把三项交互事实全清，再让唯一写入者刷新一次对外结论。
            // （以前这里直接写 anyPointerCapture，等于绕过判据另开一条写入路径。）
            pointerPressed = false;
            scrubbing = false;
            middleDragging = false;
            RefreshPointerCapture();
            // 装饰物列表的批量隐藏/锁定只改运行时对象，销毁前必须让它收回去
            // （它的 OnDestroy 会处理，但那个组件的 GameObject 是 root 的子节点，
            // 顺序上不保证先于这里）。
            decoPane = null;
            EditorPlaybackBridge.CancelTimelineScrub();
            if (roundedSprite != null)
            {
                Destroy(roundedSprite);
            }
            if (roundedTexture != null)
            {
                Destroy(roundedTexture);
            }
            if (outlineSprite != null)
            {
                Destroy(outlineSprite);
            }
            if (outlineTexture != null)
            {
                Destroy(outlineTexture);
            }

            // 拖动指针交给 Cursor 之后，Unity 不持有它；不在这里销毁
            // 就是每次重建工作台泄漏一张纹理。它挂在静态字段上，
            // 所以销毁后要把引用也清掉，否则下次会去用一个已销毁的对象。
            if (resizeCursorTexture != null)
            {
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
                Destroy(resizeCursorTexture);
                resizeCursorTexture = null;
                cursorIsResize = false;
            }
        }

        private void OnDisable()
        {
            EndHeldZoomCursor(true);
            AbortPanScrub();
            scrubbing = false;
            middleDragging = false;
            scrubPending = false;
            rightPanPending = false;
            rightPanActive = false;
            rightPanPointerValid = false;
            ctrlZoomPending = false;
            ctrlZoomActive = false;
            marqueePending = false;
            marqueeActive = false;
            if (marqueeBand != null)
            {
                marqueeBand.gameObject.SetActive(false);
            }
            pointerPressed = false;
            RefreshPointerCapture();
            EditorPlaybackBridge.CancelTimelineScrub();
        }

        internal bool ContainsScreenPoint(Vector2 screenPosition)
        {
            return root != null
                && gameObject.activeInHierarchy
                && RectTransformUtility.RectangleContainsScreenPoint(root, screenPosition, null);
        }


        internal void Relayout()
        {
            if (root == null || viewport == null)
            {
                return;
            }

            float rootWidth = Mathf.Max(100f, root.rect.width);
            float rootHeight = Mathf.Max(1f, root.rect.height);
            // 宽度也得重算。放置事件面板按可用宽度决定按钮大小、以及
            // 要不要多占一行，而 UI 刚建好那一帧 root 的宽度往往还不是
            // 最终值。只认高度变化的话，那次偏差会一直留着，直到用户
            // 缩放窗口高度才被纠正——表现出来就是面板「要点一下才出来」。
            lastRootWidth = rootWidth;
            lastRootHeight = rootHeight;
            bodyWidth = rootWidth - (GutterWidth + ContentShift) - GutterWidth - EffectiveRowGutterWidth;
            bodyHeight = Mathf.Max(32f, rootHeight - headerHeight - 8f);

            SetTopLeft(viewport, GutterWidth + ContentShift + EffectiveRowGutterWidth, headerHeight,
                bodyWidth, bodyHeight);

            SetTopLeft(rulerBackdrop, 0f, 0f, bodyWidth, EffectiveRulerHeight);
            // 底边线是背板的子节点，不会跟着父节点高度走；镜头改标尺高度时
            // 必须单独重摆，否则缩小时它会留在 27px 处成为内容区的残线。
            SetTopLeft(rulerBottomBorder, 0f, EffectiveRulerHeight - 1f, bodyWidth, 1f);

            // 工具区高度可能因为面板换行而变过，按钮要重新摆。
            RefreshEventPalette();

            ClampViewStart();
            ClampVerticalScroll();
            // 面板尺寸变了，块的位置/宽度全得重算 —— 立即置脏，别等 30 帧兜底。
            // 行号只由时间与缩放决定、与面板尺寸无关，所以不置 `layoutDirty`。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 面板每帧自检尺寸。以前只比高度，宽度变了不重排——而 UI 第一次
        /// 构建时 root 的宽度常常还是默认值，于是放置事件面板按错的可用
        /// 宽度算了一遍按钮大小就再没人管，看着像「不点一下不显示」。
        /// </summary>
        private void RelayoutIfResized()
        {
            float width = Mathf.Max(100f, root.rect.width);
            float height = Mathf.Max(1f, root.rect.height);
            if (!Mathf.Approximately(lastRootWidth, width)
                || !Mathf.Approximately(lastRootHeight, height))
            {
                Relayout();
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus && heldZoomCursorActive)
            {
                // 焦点离开时立刻解除系统裁剪，下一次回焦后从头开始。
                EndHeldZoomCursor(false);
            }
        }

        private void Update()
        {
            if (root == null || viewport == null)
            {
                return;
            }
            // 光标锁定期间由系统光标位移驱动缩放。放在本帧任何视图刷新之前，
            // 缩放结果当帧就能落到块与标尺上，不靠 EventSystem 的回拨事件。
            if (heldZoomCursorActive)
            {
                if (ctrlZoomActive)
                {
                    if (!Application.isFocused)
                    {
                        EndHeldZoomCursor(false);
                    }
                    else if (Input.GetMouseButton(1) && ControlDragZoomHeld)
                    {
                        TickHeldZoomCursor();
                    }
                    else if (!Input.GetMouseButton(1) || !ControlDragZoomHeld)
                    {
                        // 松开 Ctrl 后交给右键拖动的平移分支；先把物理光标留在原地，避免回位造成跳抓。
                        EndHeldZoomCursor(Input.GetMouseButton(1));
                    }
                }
                else if (middleDragging)
                {
                    if (!Application.isFocused)
                    {
                        EndHeldZoomCursor(false);
                    }
                    else if (Input.GetMouseButton(2))
                    {
                        TickHeldZoomCursor();
                    }
                    else
                    {
                        EndHeldZoomCursor(true);
                    }
                }
                else
                {
                    EndHeldZoomCursor(false);
                }
            }
            // **时间轴每帧耗时（诊断）。** 之前这里是最大测量盲区：整帧里那笔
            // "说不清在哪"的时间很可能就在时间轴。下面三段（块收集 / 块重绑 /
            // 标尺）各自包一层计时，由 RecordPart 的内部门控决定是否真正记录。
            long __timelineWatch = System.Diagnostics.Stopwatch.GetTimestamp();

            float now = Time.unscaledTime;
            // 供预览层判断"现在是拖动定位"：那期间不写粒子装饰物的位置，
            // 否则原生 SetPosition 每帧清一次粒子，看着就是冻住。
            //
            // **粒子该不该播只由 `ParticlePreviewDomain` 决定。** 拖动期间
            // 这里曾经还会拍一张「谁在播」的快照、每帧把快照里的实例 Play()
            // 一遍 —— 那是和域并行的第二个写入方，判据还跟播放头时间无关，
            // 拖回去重播就会把事件之前的发射器提前点亮（见 ParticleWatch）。
            ParticleWatch.ScrubbingActive = scrubbing;

            // **下面这些以前没有单独计时。** 实测 Timeline.U 能到 7.15ms，
            // 而 Collect / UpdateBlocks / Ruler 三项加起来只有 0.02ms ——
            // 剩下 7ms 全落在这几段"看不见"的代码里，不做拆解就永远只能猜。
            // 逐段计时的开关在 RecordPart 内部，诊断关着时只剩取时间戳。
            long __segWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            RelayoutIfResized();
            PreviewDiagnostics.RecordPart("T.Resize", Since(__segWatch));

            __segWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            RecoverLostDrag();
            PreviewDiagnostics.RecordPart("T.StuckDrag", Since(__segWatch));

            __segWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            HandleKeyboardShortcuts();
            PreviewDiagnostics.RecordPart("T.Keys", Since(__segWatch));

            __segWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            RefreshFeatureButtons();
            RefreshLaneButtons();
            RefreshPaletteAvailability();
            PreviewDiagnostics.RecordPart("T.Buttons", Since(__segWatch));

            // **块数据每帧重建。**
            long __collectWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            CollectBlocks();
            PreviewDiagnostics.RecordPart("Timeline.Collect",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __collectWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            long __updateBlocksWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateBlocks();
            PreviewDiagnostics.RecordPart("Timeline.UpdateBlocks",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __updateBlocksWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            // 模块画在块下面，所以必须在块之后刷（顺序上先画块再盖上会挡住块）。
            // 实际生效的是节点顺序（moduleLayer 在 blockLayer 之前建的），
            // 这里只是刷新几何。
            // 铅笔预览：橡皮筋要跟着鼠标走，所以每帧刷一次。
            if (modulePencilActive)
            {
                TickPencilCursor();
            }

            // 右键菜单：Esc 收起（点别处由 OnPointerDown 处理）。
            TickModuleContextMenu();

            // **布局脏了就定时自动存。**
            //
            // 部署脚本是 `taskkill` 硬杀游戏，优雅退出的自动保存根本不会跑 ——
            // 只要模块没手动 Ctrl+S，一次重启就全丢（实测：连画几轮之后
            // 工程文件里 `0 个模块`，用户以为右键菜单坏了，其实是模块没了）。
            TickAutoSaveLayout(now);

            // 粘贴之后滚过去看那个块。**要重试** —— 新事件要等求值器重建
            // （0.5 秒一轮）才会出现在 `ordered` 里，下一帧就找是找不到的。
            if (pendingRevealEvent != null)
            {
                revealAttempts++;
                if (RevealEvent(pendingRevealEvent) || revealAttempts > 120)
                {
                    pendingRevealEvent = null;
                    revealAttempts = 0;
                }
            }

            long __modulesWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateModules();
            TickParticles();
            PreviewDiagnostics.RecordPart("Timeline.Modules",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __modulesWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            long __rulerWatch = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateRuler();
            PreviewDiagnostics.RecordPart("Timeline.Ruler",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __rulerWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

            // 拖播放头期间粒子的播放状态归 `ParticlePreviewDomain` 管，
            // 这里以前每帧还额外把快照里的发射器 Play() 一遍 —— 已删除。
            TickEdgeAutoScroll();
            // 拖块贴住视口上下边缘时自动纵向滚动（横向那套在 TickEdgeAutoScroll）。
            TickDragVerticalAutoScroll();
            // 拖块贴住视口左右边缘时自动横向滚动（滚的是时间轴）。
            TickDragHorizontalAutoScroll();
            if (scrubPending && now >= nextScrubSubmitTime)
            {
                SubmitPendingScrub(false);
            }
            if (now >= nextDataRefresh)
            {
                long __refreshWatch = System.Diagnostics.Stopwatch.GetTimestamp();
                RefreshData(false);
                PreviewDiagnostics.RecordPart("T.DataRefresh", Since(__refreshWatch));
                nextDataRefresh = now + DataRefreshInterval;
                if (decoPane != null)
                {
                    decoPane.MarkDataDirty();
                }
            }
            if (now >= nextSelectionRefresh)
            {
                long __selWatch = System.Diagnostics.Stopwatch.GetTimestamp();
                int fingerprint = ComputeSelectionFingerprint();
                if (fingerprint != selectionFingerprint)
                {
                    selectionFingerprint = fingerprint;
                    // 选中变了要重画描边：置脏让下一帧就重绑，
                    // 而不是等这条 0.12s 粒度的轮询下一次才发现。
                    MarkBlocksDirty();
                }
                if (decoPane != null)
                {
                    decoPane.MarkSelectionDirty();
                }
                nextSelectionRefresh = now + SelectionRefreshInterval;
                PreviewDiagnostics.RecordPart("T.SelRefresh", Since(__selWatch));
            }

            EditorPlaybackSnapshot snapshot = EditorPlaybackBridge.ReadSnapshot();
            totalDuration = Mathf.Max(totalDuration, snapshot.Duration);
            float visibleDuration = bodyWidth / Mathf.Max(1f, EffectivePixelsPerSecond);
            // **每帧重算，不累积。**
            //
            // 横向范围取「块内容到哪儿」和「播放头在哪儿」的较大值。
            // 不并 `totalDuration`：谱面末尾可能挂着两百万秒的空档，
            // 并进来右边就是一片滚不到头的空白（见 `CollectBlocks` 那一段）。
            //
            // **必须是重算**：原来用 `Mathf.Max(navigationDuration, ...)` 只增不减，
            // 一旦被撑大就再也缩不回来。而刷新时那两处把它清零的写法更糟 ——
            // 清零之后只要 `CollectBlocks` 早退一次（静止帧就会早退），
            // `ClampViewStart` 当场把 `viewStartTime` 夹到 0，**时间轴跳回开头**。
            // 实测：拖完模块松手就跳回开头，就是这么来的。
            navigationDuration = Mathf.Max(blockContentEnd, snapshot.CurrentTime);
            if (snapshot.State == EditorPlaybackState.Playing)
            {
                navigationDuration = Mathf.Max(navigationDuration, snapshot.CurrentTime + visibleDuration);
            }

            // 「定位到播放头」的滑动（自由模式用；固定模式由帧末跟随代劳）。
            if (viewGliding)
            {
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * CenterLerpSpeed);
                viewStartTime = Mathf.Lerp(viewStartTime, viewGlideTarget, k);
                // 纯视口滑动：视图快照会识别，行表不用重建。
                if (Mathf.Abs(viewStartTime - viewGlideTarget) < 0.002f)
                {
                    viewStartTime = viewGlideTarget;
                    viewGliding = false;
                }
            }

            long __segWatch2 = System.Diagnostics.Stopwatch.GetTimestamp();
            ApplyZoomSmoothing();
            ApplyRowHeightSmoothing();
            ApplyScrollSmoothing();
            // 固定播放头是镜头不变量：暂停、缩放、平移和横滚都以同一最新时间居中。
            // 本帧刚提交的定位结果优先，不能再拿旧快照把刚拖到的位置拉回去。
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                float centerTime = snapshot.CurrentTime;
                // 固定播放头的拖动会话里，已提交的定位时间是本帧唯一可信的目标：
                // 播放桥快照可能还落后一帧，若拿它居中，下一帧就会先弹回旧位置。
                if ((panScrubbing || scrubbing) && !float.IsNaN(lastSubmittedScrubTime))
                {
                    centerTime = lastSubmittedScrubTime;
                }
                viewStartTime = TimelineViewportNavigation.ResolveFixedPlayheadViewStart(
                    true, viewStartTime, Mathf.Max(0f, centerTime),
                    bodyWidth, EffectivePixelsPerSecond);
                viewGliding = false;
            }
            PreviewDiagnostics.RecordPart("T.Scroll", Since(__segWatch2));

            // **拉框中每帧重画一次框。**
            //
            // 起点存的是内容坐标（秒 + 行），视图一滚它就该换算成新的屏幕位置。
            // 但 `UpdateMarqueeBand` 原来只在**鼠标移动**时被调（OnDrag）
            // —— 于是 Shift+滚轮或滚轮滚视图时框不动，
            // 看起来就是"锚点又钉在屏幕上了"，一松 Shift 才恢复。
            //
            // 放在滚动之后：换算用的是这一帧最新的 `viewStartTime` 和
            // `verticalScrollOffset`，框和块才不会差一帧。
            if (marqueeActive)
            {
                UpdateMarqueeBand();
            }

            __segWatch2 = System.Diagnostics.Stopwatch.GetTimestamp();
            // **行表重建只有一个判据：`layoutDirty`。**
            //
            // 原来这里还有一张 `visualsDirty` 门票 —— 那是旧排版模型「摆位」
            // （把 marker / 分类框 / 表头一个个摆到 RectTransform 上）的开关。
            // 摆位那段删掉之后，`RefreshGeometry` 里只剩这一句装箱，门票跟判据
            // 合并成同一个量，于是字段、清位、那 34 处置脏全部去掉了。
            //
            // 视图几何（起点 / 缩放 / 滚动 / 行高）不归这里管：块位置由
            // `BlocksViewUnchanged` 的快照判等兜着，变化时它自己会重绑。
            if (layoutDirty && viewInitialized && bodyWidth > 1f)
            {
                RebuildDynamicRows();
            }
            PreviewDiagnostics.RecordPart("T.Geometry", Since(__segWatch2));

            __segWatch2 = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdatePlayhead(snapshot);
            UpdateOriginMarker();
            PreviewDiagnostics.RecordPart("T.Playhead", Since(__segWatch2));

            PreviewDiagnostics.RecordPart("Timeline.U",
                (System.Diagnostics.Stopwatch.GetTimestamp() - __timelineWatch)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        /// <summary>
        /// 从某个时间戳到现在多少毫秒。和别处 `RecordPart` 的写法统一，
        /// 只是把那段重复的换算收成一句，免得八处各写一遍容易抄错。
        /// </summary>
        private static double Since(long timestamp)
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - timestamp)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (!ContainsScreenPoint(eventData.position) || Mathf.Approximately(eventData.scrollDelta.y, 0f))
            {
                return;
            }

            // **拖动事件块期间，滚轮一概不参与滚动。**
            //
            // 拖动中滚一下滚轮，分节卷帘会把行挪走，而被拖的块是按"光标 − 抓取偏移"
            // 摆的、不跟着挪 —— 于是它当场和轨道错位，看着像"拖动被打断了"。
            // 这里把滚轮整个让给拖动（Ctrl 缩放、Alt 行高那几个也一并停掉，
            // 免得拖到一半整个视图跳一下）。
            if (blockDragActive)
            {
                return;
            }

            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            float anchorX = Mathf.Max(1f, bodyWidth) * 0.5f;
            float anchorY = Mathf.Max(0f, bodyHeight) * 0.5f;
            float pointerX;
            float pointerY;
            if (TryGetViewportPoint(eventData.position, out pointerX, out pointerY))
            {
                anchorX = pointerX;
                anchorY = pointerY;
            }
            ScrollBy(eventData.scrollDelta.y, control, alt, shift, anchorX, anchorY);
            eventData.Use();
        }

        /// <summary>
        /// 滚轮的核心。**和 OnScroll 是同一份实现**，只是不经过 uGUI 的
        /// `PointerEventData` —— ImGui 接管之后滚轮是它给的。
        ///
        /// 原来这里还有一支"在分类框盒子里滚"的分支，随分类卷帘模式一起删了。
        /// </summary>
        /// <summary>
        /// 拖动中「贴边自动横滚」用：把一个像素位移加进视图起点。
        ///
        /// **刻意不走 `PanBy`** —— 那个在居中模式下会把横向平移翻译成
        /// scrubbing（改当前时间）。这里只是想看看更远的地方，
        /// 不该顺手把谱面的时间也改了。
        /// </summary>
        /// <summary>uGUI 那条路正在拖块吗（探针用）。</summary>
        // shortcut: moduleDeleteHandledFrame 这个帧号握手已经不需要了 ——
        // 删模块与删选中块现在都由 TimelineKeyBinding.Resolve 统一判定，
        // 同一帧只会产生 DeleteModule 一条，播放桥那边根本不会再判一次。
        // 若将来又出现"两个执行者看同一个键"，回来读「批 5 快捷键唯一归属」。

        /// <summary>当前能不能改谱面（只读模式返回 false，并弹统一提示）。</summary>
        internal bool CanEditChart()
        {
            return owner == null || owner.AllowEdit();
        }

        internal bool BlockDragActive
        {
            get { return blockDragActive; }
        }

        /// <summary>
        /// 铅笔模式开着没有。
        ///
        /// 给 <c>EditorKeyInput</c> 采集键盘快照用 —— 那个快照必须在
        /// **判定之前**取，否则同一帧里 Esc 先退出铅笔模式、再采一次就成了
        /// 「铅笔没开」，<c>PencilCancel</c> 凭空消失，Esc 会被漏给原生。
        /// </summary>
        internal bool IsPencilModeActive
        {
            get { return modulePencilActive; }
        }

        /// <summary>
        /// 有没有选中模块（含多选）。
        ///
        /// 同上，只给键盘快照用。判据和 <c>DeleteSelectedModule</c> 的入口一致：
        /// 它只看 <c>selectedModule</c>，所以这里也只问它。
        /// </summary>
        internal bool HasSelectedModule
        {
            get { return selectedModule != null; }
        }

        /// <summary>
        /// 当前纵向滚动偏移（像素）。
        ///
        /// 拖动中要读它：行号是按「鼠标位移」算的，而滚动会把整块画布挪走 ——
        /// 不把这个偏移补偿掉，鼠标原地不动、块也会越滚越偏。
        /// </summary>
        internal float VerticalScrollOffset
        {
            get { return verticalScrollOffset; }
        }

        /// <summary>纵向最多能滚多少（0 = 一屏放得下、没得滚）。探针用。</summary>
        internal float MaxVerticalScroll
        {
            get { return GetMaximumVerticalScroll(); }
        }

        internal void ScrollBy(float wheelDelta, bool control, bool alt, bool shift)
        {
            ScrollBy(wheelDelta, control, alt, shift,
                Mathf.Max(1f, bodyWidth) * 0.5f,
                Mathf.Max(0f, bodyHeight) * 0.5f);
        }

        internal void ScrollBy(float wheelDelta, bool control, bool alt, bool shift,
            float anchorX, float anchorY)
        {
            if (Mathf.Approximately(wheelDelta, 0f))
            {
                return;
            }

            // **先去抖。** 滚轮编码器会吐反向刻度，平滑之后特别明显
            // （见 `FilterWheelDelta` 的说明）。所有分支共用同一个方向判定，
            // 因为用户一次滚轮动作里的修饰键不会变。
            wheelDelta = FilterWheelDelta(wheelDelta);
            if (Mathf.Approximately(wheelDelta, 0f))
            {
                return;
            }

            // **拖动中只放开纵向滚动。**
            //
            // 长事件往右铺得远，拖的时候本来就要上下找行，一律禁掉太难用。
            // 但缩放 / 行高 / 横向那三条**不能放开** —— 它们会改坐标的基准
            // （每秒多少像素、行多高、视图起点），而拖动中的行号是拿
            // 「起点 + 位移」现算的，基准一动，鼠标下的那块就跳。
            // 纵向滚动只挪视口、不参与行号换算，所以它是安全的那个。
            if (blockDragActive)
            {
                if (control || alt || shift)
                {
                    return;
                }
                AddVerticalScrollDelta(-wheelDelta * EffectiveRowHeight * 1.7f);
                return;
            }

            if (control)
            {
                // Ctrl+滚轮已取消：Ctrl 组合不触发任何视口动作。
                return;
            }
            else if (alt)
            {
                // **Alt+滚轮走平滑行高**：只记欠账，由 `ApplyRowHeightSmoothing`
                // 每帧花掉，行高才是一段连续变化而不是一格一跳。
                rowHeightAnchorY = anchorY;
                rowHeightPending += wheelDelta > 0f ? RowHeightStep : -RowHeightStep;
                rowHeightPersistPending = true;
            }
            else if (shift)
            {
                // 两种跟随模式下 Shift+滚轮都只横移镜头画布，不再扫时间。
                float pixels = wheelDelta * 150f;
                AddHorizontalScrollDelta(-pixels);
            }
            else
            {
                // 普通滚轮先累计本格目标，再由短时平滑追上去；没有松手后的速度惯性。
                QueueWheelZoomWithAcceleration(wheelDelta, anchorX, anchorY);
            }

            // 滚轮的四条分支都只动视图（缩放 / 行高 / 横滚 / 纵滚）：
            // 视图几何由块绑定的快照识别，行表与块清单都不受影响。
        }

        /// <summary>
        /// 纵向滚轮：**只记欠账，不产生惯性**。
        ///
        /// 滚一格记一笔"还要走多少像素"，由 `ApplyScrollSmoothing` 按指数逼近
        /// 花掉；花完即停。这样既不顿（不是一格一跳），也不会像惯性那样松手
        /// 之后还滑几秒（触控板会连发动量事件，速度叠起来停不下来）。
        /// </summary>
        /// <summary>
        /// 中键拖动或普通滚轮的平滑缩放共用入口：按倍率记一笔对数欠账。
        /// 普通滚轮用更快的逼近速度，在约 0.1 秒内走掉绝大部分并很快精确收尾，
        /// 既没有整格瞬跳的顿感，也不会像速度惯性那样松手后持续滑行。
        /// `anchorX` 是这一段缩放固定的锚点；第一次记账时定下，
        /// 之后连续滚轮只在锚点移动超过一小段时更新。
        /// </summary>
        private void QueueSmoothZoom(float factor, float anchorX, float anchorY, float smoothSpeed)
        {
            if (float.IsNaN(factor) || float.IsInfinity(factor) || factor <= 0f
                || Mathf.Approximately(factor, 1f))
            {
                return;
            }
            if (Mathf.Abs(zoomPendingLog) < 1e-5f)
            {
                zoomAnchorX = anchorX;
                zoomAnchorY = anchorY;
            }
            else if (Mathf.Abs(anchorX - zoomAnchorX) > 4f
                || Mathf.Abs(anchorY - zoomAnchorY) > 4f)
            {
                zoomAnchorX = anchorX;
                zoomAnchorY = anchorY;
            }
            zoomPendingLog += Mathf.Log(factor);
            zoomSmoothSpeed = smoothSpeed;
        }

        /// <summary>
        /// 每帧花掉缩放欠账：由纯函数按帧时长、逼近速度和单帧上限算出本帧的对数增量。
        /// 剩余量到收尾阈值时一次补齐并归零，不留持续拖尾；Ctrl+右键仍直接缩放不经过这里。
        /// </summary>
        private void ApplyZoomSmoothing()
        {
            if (zoomPendingLog == 0f)
            {
                return;
            }
            float delta = Time.unscaledDeltaTime;
            if (delta <= 0f)
            {
                return;
            }
            TimelineZoomSmoothingStep step = TimelineViewportNavigation.AdvanceZoomSmoothing(
                zoomPendingLog, delta, zoomSmoothSpeed, 0.6f,
                TimelineViewportNavigation.WheelZoomSettleEpsilonLog);
            if (float.IsNaN(step.RemainingLog) || float.IsInfinity(step.RemainingLog)
                || step.AppliedLog == 0f)
            {
                if (float.IsNaN(step.RemainingLog) || float.IsInfinity(step.RemainingLog))
                {
                    zoomPendingLog = 0f;
                }
                return;
            }
            float beforeZoom = cameraZoom;
            ApplyWheelZoom(Mathf.Exp(step.AppliedLog));
            // 撞到上下限时倍率会被夹住，此时欠账必须清掉，
            // 否则它一直"想"缩，用户反方向滚一下要先抵消掉这段欠账。
            if (Mathf.Approximately(beforeZoom, cameraZoom))
            {
                zoomPendingLog = 0f;
                return;
            }
            zoomPendingLog = step.RemainingLog;
        }

        /// <summary>
        /// 滚轮一格：**往速度上叠**，不是往欠账里加距离。
        ///
        /// 这是手感的关键区别 —— 连续滚时速度一路累加，读起来是"越滚越快"
        /// 而不是"一格一冲"。
        /// </summary>
        private void AddVerticalScrollDelta(float pixels)
        {
            verticalScrollVelocity += pixels * WheelVelocityGain;
            // 只改纵向滚动速度：视图快照（`boundScrollOffset`）会识别。
        }

        /// <summary>Shift+横向滚轮：只给视图横移叠速度，不改播放时间。</summary>
        private void AddHorizontalScrollDelta(float pixels)
        {
            viewGliding = false;
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                if (scrubbing || Mathf.Abs(pixels) <= 0.001f)
                {
                    return;
                }
                horizontalScrollVelocity += pixels * WheelVelocityGain;
                if (!wheelPanScrubbing || !panScrubbing)
                {
                    wheelPanScrubbing = false;
                    if (!StartPanScrub())
                    {
                        horizontalScrollVelocity = 0f;
                        RecenterFixedPlayhead();
                        return;
                    }
                    wheelPanScrubbing = true;
                }
                MarkManualNavigation();
                return;
            }
            horizontalScrollVelocity += pixels * WheelVelocityGain;
            MarkManualNavigation();
        }

        /// <summary>
        /// 每帧推进滚动：**位移 = 速度 × dt**，速度按 `e^(-decay·dt)` 衰减。
        ///
        /// 横向与纵向共用同一个纯函数步骤：本帧先按当前速度移动，再为下一帧减速。
        /// 视图移动不是停稳条件，只有速度衰减到阈值以下才归零。这样连续滚轮会累加速度，
        /// 停手后还会沿原方向滑行一段，既不把每格变成一次离散跳动，也不会无限滑行。
        /// </summary>
        private void ApplyScrollSmoothing()
        {
            float delta = Time.unscaledDeltaTime;
            if (delta <= 0f)
            {
                return;
            }

            if (verticalScrollVelocity != 0f)
            {
                TimelineInertialScrollStep step = TimelineViewportNavigation.AdvanceInertialScroll(
                    verticalScrollVelocity, delta, VerticalScrollDecay, 0.5f);
                verticalScrollOffset += step.DisplacementPixels;
                verticalScrollVelocity = step.Velocity;
            }

            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                if (!wheelPanScrubbing)
                {
                    horizontalScrollVelocity = 0f;
                    return;
                }
                if (!panScrubbing)
                {
                    wheelPanScrubbing = false;
                    horizontalScrollVelocity = 0f;
                    return;
                }
                float pixelsPerSecond = Mathf.Max(1f, EffectivePixelsPerSecond);
                TimelineInertialScrollStep step = TimelineViewportNavigation.AdvanceInertialScroll(
                    horizontalScrollVelocity, delta, HorizontalScrollDecay, 0.05f);
                float stepSeconds = step.DisplacementPixels / pixelsPerSecond;
                if (Mathf.Abs(stepSeconds) < ScrubTimeEpsilon)
                {
                    horizontalScrollVelocity = 0f;
                    FinishPanScrub();
                    return;
                }
                float baseTime = !float.IsNaN(lastSubmittedScrubTime)
                    ? lastSubmittedScrubTime
                    : PlayheadSeconds;
                float targetTime = TimelineViewportNavigation.FixedPlayheadScrubTarget(
                    baseTime, -step.DisplacementPixels, pixelsPerSecond,
                    MaximumTimelineSeconds);
                if (Mathf.Abs(targetTime - baseTime) < 0.0000001f)
                {
                    horizontalScrollVelocity = 0f;
                    FinishPanScrub();
                    return;
                }
                pendingScrubTime = targetTime;
                scrubPending = true;
                SubmitPendingScrub(true);
                horizontalScrollVelocity = step.Velocity;
                if (horizontalScrollVelocity == 0f)
                {
                    FinishPanScrub();
                }
                return;
            }

            if (horizontalScrollVelocity != 0f)
            {
                TimelineInertialScrollStep step = TimelineViewportNavigation.AdvanceInertialScroll(
                    horizontalScrollVelocity, delta, HorizontalScrollDecay, 0.05f);
                viewStartTime += step.DisplacementPixels
                    / Mathf.Max(1f, EffectivePixelsPerSecond);
                horizontalScrollVelocity = step.Velocity;
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            PointerEventData.InputButton button = eventData.button;
            if ((button != PointerEventData.InputButton.Left
                    && button != PointerEventData.InputButton.Middle
                    && button != PointerEventData.InputButton.Right)
                || scrubbing)
            {
                return;
            }

            // 新的鼠标按下一律结束上一段 Shift+滚轮惯性定位，避免松手后还被旧速度带走。
            if (wheelPanScrubbing)
            {
                horizontalScrollVelocity = 0f;
                FinishPanScrub();
            }

            // 右键：Ctrl+右键上下拖动缩放；不按 Ctrl 时先记账，拖起来是固定平移，没拖才在抬起时弹菜单。
            if (button == PointerEventData.InputButton.Right)
            {
                if (modulePencilActive)
                {
                    eventData.Use();
                    return;
                }
                CloseModuleContextMenu();
                if (ControlDragZoomHeld)
                {
                    rightPanPending = false;
                    rightPanActive = false;
                    rightPanPointerValid = false;
                    ctrlZoomPending = true;
                    ctrlZoomActive = false;
                    viewGliding = false;
                    horizontalScrollVelocity = 0f;
                    verticalScrollVelocity = 0f;
                    zoomPendingLog = 0f;
                }
                else
                {
                    ctrlZoomPending = false;
                    ctrlZoomActive = false;
                    rightPanPending = true;
                    rightPanActive = false;
                    ResetRightPanPointer(eventData.position);
                }
                pointerPressed = true;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // 中键：按住上下拖动做镜头缩放。锚点由 OnBeginDrag 从按下位置取。
            if (button == PointerEventData.InputButton.Middle)
            {
                horizontalScrollVelocity = 0f;
                verticalScrollVelocity = 0f;
                viewGliding = false;
                zoomPendingLog = 0f;
                pointerPressed = true;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            pointerPressed = true;
            RefreshPointerCapture();

            // **按下这一刻先清掉上一颗按下的块。** 上一次的按下如果没有对应的
            // 抬起（切窗口、指针甩出去），`pressedBlockItem` 会一直挂着，
            // 下一次在空白处松手就会把它当成"点了那个块"。
            pressedBlockItem = null;
            marqueePending = false;
            ctrlZoomPending = false;
            ctrlZoomActive = false;

            float x;
            float y;
            if (!TryGetViewportPoint(eventData.position, out x, out y))
            {
                return;
            }

            // **铅笔模式优先于一切。**
            //
            // 开着铅笔时，时间轴上的左键只做两件事：落节点、或者拖动已有节点。
            // 绝不能落到下面的"框选/拖播放头/清选中"任何一支上 —— 那样边画边
            // 触发别的操作，画出来的东西根本不可控。
            if (modulePencilActive)
            {
                HandlePencilPointerDown(new Vector2(x, y));
                eventData.Use();
                return;
            }

            // **点块 = 先记下来，松手再决定这是点击还是拖动。**
            //
            // 原来这一整段由块自己身上的 `Button` 承担：按下被 Button 的
            // IPointerDownHandler 吃掉（视图根本收不到），抬起且没离开块就
            // 触发 `onClick` → `ActivateMarker`。uGUI marker 删掉之后，按下
            // 直接落到视图（视口自己 raycastTarget），于是「按下 → 起拖 →
            // 松手」这三步必须由视图记账：
            //
            //   · `pressedBlockItem` 就是这颗"按下的块"，松手时若没拖成，
            //     当成一次点击交给 `ActivateBlock`；
            //   · **按下这一下不碰选中。** 多选状态下拖其中一个块，整批跟着走
            //     靠的就是选中没被清掉；而且原来的 click 本来就是"按下和抬起
            //     都没离开"才触发，拖块从不动选中。
            //
            // 命中事件块直接吞下：按下不改选中，松手没拖才算点击。框选只能在空白处起手。
            TimelineItem hitBlock;
            TimelineBlockRect hitBlockRect;
            if (TryHitBlock(new Vector2(x, y), out hitBlock, out hitBlockRect))
            {
                pressedBlockItem = hitBlock;
                pressedBlockPoint = new Vector2(x, y);
                pressedBlockRect = hitBlockRect;
                eventData.Use();
                return;
            }

            // **点模块 = 选中它并开始拖整组。**
            //
            // 放在标尺/播放头判断之前：模块区域里的点击一律归模块，
            // 不然在模块上拖会变成拖播放头。
            TimelineModule hitModule = ModuleAtLocal(new Vector2(x, y));
            if (hitModule != null)
            {
                // **Shift + 点模块 = 加选（只允许相邻的）。** Ctrl 已被缩放占用。
                //
                // 用户要的语义：相邻的几个模块能一起选中，接着右键合并；
                // 不相邻的不让加选 —— 合并到一半发现隔着老远，那个操作没有意义。
                bool additive = Input.GetKey(KeyCode.LeftShift)
                    || Input.GetKey(KeyCode.RightShift);
                if (additive)
                {
                    if (IsModuleSelected(hitModule))
                    {
                        // 已经选着：再点一次就摘掉（反选）。
                        selectedModules.Remove(hitModule);
                        selectedModule = selectedModules.Count > 0
                            ? selectedModules[selectedModules.Count - 1]
                            : null;
                    }
                    else if (CanAddToModuleSelection(hitModule))
                    {
                        SetSelectedModule(hitModule, true);
                    }
                    else
                    {
                        SetTransientStatus("只能加选相邻的模块", 2f);
                    }
                    // 只改模块选中：模块框每帧按选择集现画，块与行表都不受影响。
                    eventData.Use();
                    return;
                }

                // 双击模块 = 折叠 / 展开。
                //
                // uGUI 没有内建双击，自己按下两次点击的时间差判（0.35 秒内、
                // 同一个模块）。放在拖动之前：否则双击的第一下就已经把
                // 模块拖起来了（虽然没位移不会提交，但状态会乱）。
                float now = Time.unscaledTime;
                bool doubleClick = ReferenceEquals(hitModule, lastModuleClickTarget)
                    && now - lastModuleClickTime <= 0.35f;
                lastModuleClickTarget = hitModule;
                lastModuleClickTime = now;

                if (doubleClick)
                {
                    ToggleModuleCollapsed(hitModule);
                    SetSelectedModule(hitModule, false);
                    eventData.Use();
                    return;
                }

                SetSelectedModule(hitModule, false);
                BeginModuleDrag(hitModule, new Vector2(x, y));
                eventData.Use();
                return;
            }

            bool rulerHit = y >= 0f && y <= EffectiveRulerHeight;

            // **播放头本身不再是鼠标入口（两种模式都一样）。**
            //
            // 固定模式下它钉在视口正中，只是一条指示线；自由模式下用户也
            // 明确要求"只有点 / 滑标尺才能改时间"。所以这里不再判
            // `|x - playheadX| <= 7`，点在竖线上按普通空白处理。
            if (!rulerHit)
            {
                // 空白左键按下只记起点；真正拖起来才成框，不拖就是点空白清选中。
                marqueePending = true;
                marqueePressPoint = new Vector2(x, y);
                eventData.Use();
                return;
            }

            // 只有自由模式可以用鼠标拖标尺定位。固定模式的播放头是屏幕上的定位基准，
            // 标尺只作刻度读数；不能拖动它改变播放位置，也不启动任何定位会话。
            if (!TimelineViewportNavigation.AllowsPointerScrub(
                followMode == TimelineFollowMode.CenteredPlayhead))
            {
                eventData.Use();
                return;
            }
            string status;
            if (!EditorPlaybackBridge.TryBeginTimelineScrub(out status))
            {
                return;
            }

            scrubbing = true;
            lastSubmittedScrubTime = float.NaN;
            scrubPointerX = x;
            scrubPointerValid = true;
            QueueScrubAtX(x);
            eventData.Use();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Right)
            {
                if (heldZoomCursorActive)
                {
                    TickHeldZoomCursor();
                    EndHeldZoomCursor(true);
                }
                bool wasCtrlZoom = ctrlZoomPending || ctrlZoomActive;
                bool wasPending = rightPanPending;
                bool wasActive = rightPanActive;
                if (wasActive)
                {
                    FinishPanScrub();
                }
                ctrlZoomPending = false;
                ctrlZoomActive = false;
                rightPanPending = false;
                rightPanActive = false;
                rightPanPointerValid = false;
                pointerPressed = false;
                RefreshPointerCapture();
                if (wasCtrlZoom)
                {
                    eventData.Use();
                    return;
                }
                if (wasPending && !modulePencilActive
                    && Time.frameCount != moduleRightClickHandledFrame)
                {
                    float rx;
                    float ry;
                    if (TryGetViewportPoint(eventData.position, out rx, out ry))
                    {
                        ResetModuleRightClickWatch();
                        ShowTimelineContextMenu(eventData.position, new Vector2(rx, ry));
                    }
                    else
                    {
                        CloseModuleContextMenu();
                    }
                }
                eventData.Use();
                return;
            }

            if (eventData.button != PointerEventData.InputButton.Left
                && eventData.button != PointerEventData.InputButton.Middle)
            {
                return;
            }

            // 铅笔模式：松手只是结束节点拖动，不做任何选中/播放头操作。
            if (modulePencilActive && eventData.button == PointerEventData.InputButton.Left)
            {
                HandlePencilPointerUp();
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // **块拖动收尾。** 放在模块拖动之前：拖动一个属于某模块的块时，
            // 走的是块这条路（`draggingModule` 只在拖模块框本身时才置）。
            //
            // 松手和 `OnEndDrag` 都会走到这里 —— `EndBlockDrag` 开头自带
            // `if (!blockDragActive) return;`，重复调用是幂等的。两边都收
            // 是为了防"拖事件缺失"（快速甩动、指针移出窗口）时状态永久挂着。
            if (eventData.button == PointerEventData.InputButton.Left && blockDragActive)
            {
                EndBlockDrag(blockDragStartTime, blockDragStartDuration);
                RestoreCursor();
                pressedBlockItem = null;
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // **这次按下是点块、而且没拖成 → 当成一次点击。**
            //
            // 这是原来 `Button.onClick` 的位置。判据是"抬起时指针还在
            // 同一个块里"（换来换去不算点击），和 uGUI 的默认行为一致。
            if (pressedBlockItem != null && eventData.button == PointerEventData.InputButton.Left)
            {
                TimelineItem pressed = pressedBlockItem;
                pressedBlockItem = null;
                Vector2 upPoint;
                bool stillOnBlock = TryGetViewportPoint(eventData.position, out upPoint)
                    && upPoint.x >= pressedBlockRect.Left && upPoint.x <= pressedBlockRect.Right
                    && upPoint.y >= pressedBlockRect.Top && upPoint.y <= pressedBlockRect.Bottom;
                if (stillOnBlock)
                {
                    ActivateBlock(pressed);
                }
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // 模块拖动收尾：提交并恢复状态。
            if (draggingModule != null && eventData.button == PointerEventData.InputButton.Left)
            {
                EndModuleDrag();
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // 框选收尾。松手那一帧要用最终位置，所以先更新再做判定 ——
            // 否则"拉出去又收回来"会按上一帧的框去选。
            if (marqueeActive && eventData.button == PointerEventData.InputButton.Left)
            {
                Vector2 marqueePoint;
                if (TryGetViewportPoint(eventData.position, out marqueePoint))
                {
                    marqueeCurrent = marqueePoint;
                }
                FinishMarquee();
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // 空白处按下左键却没起拖：这只是一次点击空白，清掉选择。
            if (eventData.button == PointerEventData.InputButton.Left && marqueePending)
            {
                marqueePending = false;
                pointerPressed = false;
                RefreshPointerCapture();
                ClearAllSelection();
                eventData.Use();
                return;
            }

            // 选框拖动已经收尾；这里不再有空白左键平移分支。
            if (eventData.button == PointerEventData.InputButton.Left && marqueeActive)
            {
                marqueePending = false;
            }

            pointerPressed = false;
            if (eventData.button == PointerEventData.InputButton.Middle)
            {
                if (heldZoomCursorActive)
                {
                    TickHeldZoomCursor();
                    EndHeldZoomCursor(true);
                }
                FinishPanScrub();
                middleDragging = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }
            RefreshPointerCapture();
            if (!scrubbing)
            {
                return;
            }

            float x;
            float ignoredY;
            if (TryGetViewportPoint(eventData.position, out x, out ignoredY))
            {
                QueueScrubAtX(x);
            }
            FinishScrub();
            eventData.Use();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (scrubbing && eventData.button == PointerEventData.InputButton.Left)
            {
                eventData.Use();
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Right
                && (ctrlZoomPending || rightPanPending))
            {
                // 按下时的修饰键不是结论：拖动真正开始时再按当前 Ctrl 状态选模式。
                bool zoomMode = ControlDragZoomHeld;
                Vector2 anchorPoint = Vector2.zero;
                if (zoomMode
                    && !TryGetViewportPoint(eventData.pressPosition, out anchorPoint)
                    && !TryGetViewportPoint(eventData.position, out anchorPoint))
                {
                    return;
                }
                ctrlZoomPending = false;
                rightPanPending = false;
                ctrlZoomActive = zoomMode;
                rightPanActive = !zoomMode;
                if (zoomMode)
                {
                    zoomDragAnchorX = anchorPoint.x;
                    zoomDragAnchorY = anchorPoint.y;
                    zoomAnchorX = anchorPoint.x;
                    zoomAnchorY = anchorPoint.y;
                    rightPanPointerValid = false;
                    BeginHeldZoomCursor();
                }
                else
                {
                    // 按住到超过拖拽门槛这段位移也要算进抓取位移，不能用 eventData.delta。
                    if (!rightPanPointerValid)
                    {
                        ResetRightPanPointer(eventData.pressPosition);
                    }
                    TrackRightPanPointer(eventData.position);
                }
                zoomPendingLog = 0f;
                viewGliding = false;
                horizontalScrollVelocity = 0f;
                verticalScrollVelocity = 0f;
                pointerPressed = true;
                RefreshPointerCapture();
                MarkManualNavigation();
                eventData.Use();
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Left && marqueePending)
            {
                marqueePending = false;
                BeginMarquee(marqueePressPoint);
                viewGliding = false;
                horizontalScrollVelocity = 0f;
                verticalScrollVelocity = 0f;
                pointerPressed = true;
                RefreshPointerCapture();
                MarkManualNavigation();
                eventData.Use();
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Middle)
            {
                Vector2 anchorPoint;
                if (!TryGetViewportPoint(eventData.pressPosition, out anchorPoint)
                    && !TryGetViewportPoint(eventData.position, out anchorPoint))
                {
                    return;
                }
                zoomDragAnchorX = anchorPoint.x;
                zoomDragAnchorY = anchorPoint.y;
                zoomPendingLog = 0f;
                middleDragging = true;
                BeginHeldZoomCursor();
                viewGliding = false;
                horizontalScrollVelocity = 0f;
                verticalScrollVelocity = 0f;
                pointerPressed = true;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // **拖块 / 拖整组模块。** 这一段原来长在 `TimelineBlockDrag.OnBeginDrag` 里：
            // marker 自己实现了 IBeginDragHandler，`ExecuteHierarchy` 只调第一个命中的，
            // 所以从块上起拖时视图的 OnBeginDrag 根本不会被调用。删掉 marker 之后
            // 视图是唯一的接收者，判据原样搬过来。
            if (pressedBlockItem != null
                && eventData.button == PointerEventData.InputButton.Left)
            {
                TimelineItem item = pressedBlockItem;
                pressedBlockItem = null;
                // **这里不能清 `pressedBlockPoint` / `pressedBlockRect`。**
                //
                // 下面判左右边缘（`ResolveBlockEdgeZone`）用的正是**按下那一刻**的
                // 坐标和块矩形 —— 拖起来之后块会跟着走，实时坐标就判不出边缘了。
                //
                // 2026-12-06 的 bug 就出在这：这行原本写了 `pressedBlockPoint =
                // Vector2.zero;`，点变成 (0,0) 之后 `0 - Left <= 6` 恒真，
                // 于是**任何位置起拖都被判成「抓左边缘」**，拖块全变成了改时长
                // （而光标提示是对的 —— 那一路用的是实时坐标，所以看着更莫名其妙）。
                //
                // 这两个值跟着 `pressedBlockItem` 走：它为 null 就没人读它们，
                // 所以不需要额外清理。
                if (item.Event == null)
                {
                    return;
                }

                // **模块内的块：默认拖整组。**
                //
                // 两条豁免 —— 按 Shift、或者这个块刚被双击「拎出来」
                // （`DetachedEvent`）—— 才只拖它自己。用户要单独微调某个块时
                // 不必先把模块拆开。
                bool shiftDown = Input.GetKey(KeyCode.LeftShift)
                    || Input.GetKey(KeyCode.RightShift);
                if (!shiftDown && !ReferenceEquals(item.Event, detachedEvent))
                {
                    TimelineModule owner = ModuleOfBlock(item);
                    if (owner != null)
                    {
                        Vector2 modulePoint;
                        if (TryGetViewportPoint(eventData.pressPosition, out modulePoint))
                        {
                            BeginModuleDrag(owner, modulePoint);
                            eventData.eligibleForClick = false;
                            eventData.Use();
                            return;
                        }
                    }
                }

                if (!CanEditChart())
                {
                    return;
                }

                // **判左右边缘：抓边 = 改时长，抓中间 = 移动。**
                // 没有 `duration` 属性的块改不了时长，两条边一律作废。
                bool onLeftEdge;
                bool onRightEdge;
                ResolveBlockEdgeZone(pressedBlockPoint, pressedBlockRect,
                    out onLeftEdge, out onRightEdge);
                if (!CanResizeItem(item))
                {
                    onLeftEdge = false;
                    onRightEdge = false;
                }

                blockDragMode = onLeftEdge ? BlockDragResizeLeft
                    : onRightEdge ? BlockDragResizeRight : BlockDragMove;
                blockDragStartTime = item.StartTime;
                blockDragStartDuration = item.Duration;

                BeginBlockDrag(item, blockDragMode != BlockDragMove,
                    blockDragMode == BlockDragResizeLeft);
                BeginBlockDragPointer(eventData.pressPosition, pressedBlockRect);
                pointerPressed = true;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // 下面三件都是**正常路径的副作用**，原先整段被套在 VerboseDiagnostics 里：
            // 诊断关着时既不标记捕获、也不标记手动导航、也不吃事件 ——
            // 等于只有开了诊断才走得对。诊断只该决定"要不要多打日志"，不该决定行为。
            pointerPressed = true;
            RefreshPointerCapture();
            MarkManualNavigation();
            eventData.Use();
        }

        public void OnDrag(PointerEventData eventData)
        {
            // 铅笔模式：拖动只用来挪节点、以及更新那条橡皮筋。
            if (modulePencilActive && eventData.button == PointerEventData.InputButton.Left)
            {
                Vector2 pencilPoint;
                if (TryGetViewportPoint(eventData.position, out pencilPoint))
                {
                    HandlePencilPointerDrag(pencilPoint);
                }
                eventData.Use();
                return;
            }

            // 右键按住拖动：Ctrl 按住时上下缩放，松开时平移/定位。
            // 拖动途中按下或松开 Ctrl 也在下一次拖动事件立刻切换，不锁死在按下时的模式。
            if (eventData.button == PointerEventData.InputButton.Right
                && (ctrlZoomActive || rightPanActive))
            {
                if (ControlDragZoomHeld)
                {
                    // 缩放会改变行号栏宽度与视口左缘，切换到缩放后不再沿用平移抓取点。
                    rightPanPointerValid = false;
                    if (!ctrlZoomActive)
                    {
                        Vector2 anchorPoint;
                        if (!TryGetViewportPoint(eventData.position, out anchorPoint)
                            && !TryGetViewportPoint(eventData.pressPosition, out anchorPoint))
                        {
                            eventData.Use();
                            return;
                        }
                        // 从平移切到缩放：结束平移可能开着的固定播放头定位会话，
                        // 清掉旧缩放欠账，并以当前指针位置作为新的缩放锚点。
                        FinishPanScrub();
                        rightPanActive = false;
                        ctrlZoomActive = true;
                        zoomPendingLog = 0f;
                        zoomDragAnchorX = anchorPoint.x;
                        zoomDragAnchorY = anchorPoint.y;
                        zoomAnchorX = anchorPoint.x;
                        zoomAnchorY = anchorPoint.y;
                        BeginHeldZoomCursor();
                    }
                    if (!heldZoomCursorActive)
                    {
                        BeginHeldZoomCursor();
                    }
                    if (heldZoomCursorActive)
                    {
                        TickHeldZoomCursor();
                    }
                    else
                    {
                        ApplyCtrlRightDragZoom(eventData.delta.y);
                    }
                }
                else
                {
                    if (!rightPanActive)
                    {
                        // 松开 Ctrl：立即停掉直接缩放，回到平移 / 横拖定位播放头。
                        // 从当前指针位置起抓，避免把行号栏位移或缩放期间的鼠标位移算进来。
                        EndHeldZoomCursor(false);
                        ctrlZoomActive = false;
                        rightPanActive = true;
                        zoomPendingLog = 0f;
                        ResetRightPanPointer(eventData.position);
                    }
                    TrackRightPanPointer(eventData.position);
                }
                eventData.Use();
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Middle && middleDragging)
            {
                if (!heldZoomCursorActive)
                {
                    BeginHeldZoomCursor();
                }
                if (heldZoomCursorActive)
                {
                    TickHeldZoomCursor();
                }
                else
                {
                    ApplyMiddleDragZoom(eventData.delta.y);
                }
                eventData.Use();
                return;
            }

            // **拖块：三支 —— 移动 / 拉右边缘 / 拉左边缘。**
            //
            // 公式原样搬自 `TimelineBlockDrag.OnDrag`，一个系数都没动：
            // 位移全部从 `dragPointerLocal.x - dragPressPointerLocal.x` 算，
            // 两套指针坐标现在都是视口坐标，所以和原来在 markerLayer 里
            // 算出来的像素数完全一样。
            if (blockDragActive && eventData.button == PointerEventData.InputButton.Left)
            {
                UpdateBlockDragPointer(eventData.position);
                if (blockDragItem == null)
                {
                    CancelBlockDrag();
                    RestoreCursor();
                    eventData.Use();
                    return;
                }

                // 时间预览统一从这里算 —— 贴边横滚时指针不动、内容在滚，
                // 那种帧不会触发 `OnDrag`，必须由 `TickDragHorizontalAutoScroll`
                // 每帧自己再调一次。
                ApplyBlockDragTimeFromPointer();
                eventData.Use();
                return;
            }

            // 模块拖动：只挪整组，不参与播放头/平移。
            if (draggingModule != null && eventData.button == PointerEventData.InputButton.Left)
            {
                // 这里以前有一句无条件的 Main.Logger.Log（"OnDrag 进入 draggingModule=..."）。
                // OnDrag 是每帧路径，拖一次模块就往日志里灌几十行，而且这条信息
                // 与上面那个 `draggingModule != null` 判据完全重复 —— 删掉。
                Vector2 modulePoint;
                if (TryGetViewportPoint(eventData.position, out modulePoint))
                {
                    DragModule(modulePoint);
                }
                eventData.Use();
                return;
            }

            // 框选优先：拉框中时其它拖动都不参与。
            if (marqueeActive && eventData.button == PointerEventData.InputButton.Left)
            {
                Vector2 marqueePoint;
                if (TryGetViewportPoint(eventData.position, out marqueePoint))
                {
                    marqueeCurrent = marqueePoint;
                    UpdateMarqueeBand();
                }
                eventData.Use();
                return;
            }

            if (scrubbing && eventData.button == PointerEventData.InputButton.Left)
            {
                float x;
                float ignoredY;
                if (TryGetViewportPoint(eventData.position, out x, out ignoredY))
                {
                    scrubPointerX = x;
                    scrubPointerValid = true;
                    QueueScrubAtX(x);
                }
                eventData.Use();
                return;
            }

}

        public void OnEndDrag(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Right
                && (ctrlZoomPending || ctrlZoomActive || rightPanPending || rightPanActive))
            {
                if (heldZoomCursorActive)
                {
                    TickHeldZoomCursor();
                    EndHeldZoomCursor(true);
                }
                bool wasPanActive = rightPanActive;
                bool wasZoom = ctrlZoomPending || ctrlZoomActive;
                if (wasPanActive)
                {
                    FinishPanScrub();
                }
                ctrlZoomPending = false;
                ctrlZoomActive = false;
                rightPanPending = false;
                rightPanActive = false;
                rightPanPointerValid = false;
                if (wasZoom)
                {
                    zoomPendingLog = 0f;
                }
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            // **块拖动收尾。** 放在最前，理由和 OnPointerUp 里那段一样：
            // 「拖事件真的来了」和「拖事件丢了、只来了松手」两条路都必须收，
            // 而 `EndBlockDrag` 开头自带 `if (!blockDragActive) return;`，
            // 两处都调是幂等的。
            if (blockDragActive && eventData.button == PointerEventData.InputButton.Left)
            {
                EndBlockDrag(blockDragStartTime, blockDragStartDuration);
                RestoreCursor();
                pressedBlockItem = null;
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            if (scrubbing && eventData.button == PointerEventData.InputButton.Left)
            {
                scrubPointerValid = false;
                FinishScrub();
                eventData.Use();
                return;
            }

            // 松开鼠标不立刻结束框选：OnPointerUp 才有最终位置，并负责应用选择。
            if (eventData.button == PointerEventData.InputButton.Left
                && (marqueeActive || marqueePending))
            {
                eventData.Use();
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Middle && middleDragging)
            {
                if (heldZoomCursorActive)
                {
                    TickHeldZoomCursor();
                    EndHeldZoomCursor(true);
                }
                FinishPanScrub();
                middleDragging = false;
                pointerPressed = false;
                RefreshPointerCapture();
                eventData.Use();
                return;
            }

            pointerPressed = false;
            // 这里不能直接写 anyPointerCapture = false：scrubbing 也可能还挂着
            // （中键结束拖动时第一个分支不会进），直接写死会把它的捕获状态抹掉。
            RefreshPointerCapture();
        }

        /// <summary>
        /// 悬停到块的左右边缘时把指针换成左右箭头。
        ///
        /// 这段原来长在 `TimelineBlockDrag.OnPointerMove` 里 —— marker 自己是
        /// 射线命中的对象，悬停事件天然只落在被指着的那一块上。marker 删掉后
        /// 整块区域只有视口一个接收者，于是必须自己算「现在指着谁、指着它的哪边」。
        /// </summary>
        public void OnPointerMove(PointerEventData eventData)
        {
            // 拖动中不改光标：这时候手上正抓着东西，箭头应该在拖的过程中
            // 保持抓取时的形状，来回闪会让人以为抓空了。
            if (blockDragActive || draggingModule != null || marqueeActive || marqueePending
                || modulePencilActive || rightPanPending || rightPanActive
                || ctrlZoomPending || ctrlZoomActive || middleDragging)
            {
                return;
            }

            Vector2 point;
            if (!TryGetViewportPoint(eventData.position, out point))
            {
                RestoreCursor();
                return;
            }

            TimelineItem item;
            TimelineBlockRect blockRect;
            if (!TryHitBlock(point, out item, out blockRect) || !CanResizeItem(item))
            {
                RestoreCursor();
                return;
            }

            bool onLeftEdge;
            bool onRightEdge;
            ResolveBlockEdgeZone(point, blockRect, out onLeftEdge, out onRightEdge);
            ApplyBlockDragCursor(onLeftEdge, onRightEdge);
        }

        /// <summary>
        /// 指针离开时间轴：把边缘光标收回去。
        ///
        /// 少了这一条，光标从块边缘直接划出视口时会卡在左右箭头上 ——
        /// 之后再没有 OnPointerMove 能把它改回来（指针已经不在射线里了）。
        /// </summary>
        public void OnPointerExit(PointerEventData eventData)
        {
            if (blockDragActive)
            {
                return;
            }
            RestoreCursor();
        }

        /// <summary>
        /// 时间轴这一帧该做的键盘动作。
        ///
        /// **判定不在这里。** 按了什么、该归谁，全部由
        /// <see cref="TimelineKeyBinding.Resolve"/> 一处说了算（纯函数、有单测）；
        /// 采集在 <see cref="EditorKeyInput.ResolveForFrame"/>。
        /// 这个方法只负责把清单里属于自己的那几条执行掉。
        ///
        /// ## 为什么必须收口
        ///
        /// 搬移前这里是第二份 `Input` 判据：自己做铅笔的三键、自己做模块的
        /// Delete / 退格、自己做视图那一片。播放桥那边另有完整的一份。
        /// 两份各自判，于是有了两个真实缺陷：
        ///
        /// 1. **同一个键做两遍** —— 选中模块按 Delete，这里删分组、把成员塞进
        ///    多选，播放桥看到多选非空又删一遍。补救办法是 `moduleDeleteHandledFrame`
        ///    这个帧号握手（已随这次收口删掉）。
        /// 2. **某个键两边都不认，漏给原生** —— 铅笔模式按退格是"撤掉最后一个点"，
        ///    原生把 Backspace 绑在 `DeleteFloorsEditorAction(backwards: true)`
        ///    上（`scnEditor.cs:1439`），一次退格既撤点又删格；回车建格、
        ///    Esc 弹文件面板同理。这份代码以前完全不认识这几个键和原生的冲突。
        ///
        /// 现在这一点改动不需要再和播放桥对表：清单是同一份，谁执行什么由
        /// `TimelineKeyBinding.OwnedByTimeline` 静态决定。
        /// </summary>
        private void HandleKeyboardShortcuts()
        {
            List<TimelineKeyAction> actions = EditorKeyInput.ResolveForFrame(this);
            for (int i = 0; i < actions.Count; i++)
            {
                switch (actions[i])
                {
                    // ---- 铅笔：三个键都独占，且不受鼠标位置与焦点限制 ----
                    //
                    // 画到一半把鼠标挪出去（比如去点一下参数栏）再按 Esc 也应该
                    // 取消 —— 否则只能把鼠标挪回来才退得掉。
                    case TimelineKeyAction.PencilCancel:
                        SetModulePencilActive(false);
                        return;

                    case TimelineKeyAction.PencilCommit:
                        if (pencilPoints.Count >= 3)
                        {
                            FinishModulePolygon();
                        }
                        return;

                    case TimelineKeyAction.PencilUndoPoint:
                        if (pencilPoints.Count > 0)
                        {
                            pencilPoints.RemoveAt(pencilPoints.Count - 1);
                            RebuildPencilNodes();
                            RedrawPencilDraft();
                        }
                        return;

                    // ---- 删模块：只去分组，块留着并保持选中 ----
                    case TimelineKeyAction.DeleteModule:
                        DeleteSelectedModule();
                        return;

                    // ---- 只写 .aesprj ----
                    case TimelineKeyAction.SaveLayoutOnly:
                        SaveProjectInteractive();
                        return;


                    // ---- 视图 ----
                    case TimelineKeyAction.RowHeightUp:
                        AdjustRowHeight(1f);
                        break;

                    case TimelineKeyAction.RowHeightDown:
                        AdjustRowHeight(-1f);
                        break;

                    case TimelineKeyAction.ZoomReset:
                        ResetCameraZoom();
                        break;

                    case TimelineKeyAction.ZoomIn:
                        ZoomAtCenter(1.25f);
                        break;

                    case TimelineKeyAction.ZoomOut:
                        ZoomAtCenter(0.8f);
                        break;

                    case TimelineKeyAction.MoveSelectionLeft:
                        // 左减右加，一格一步。
                        MoveSelectionByFloor(-1);
                        break;

                    case TimelineKeyAction.MoveSelectionRight:
                        MoveSelectionByFloor(1);
                        break;

                    case TimelineKeyAction.MoveSelectionUp:
                        MoveSelectionByRow(-1);
                        break;

                    case TimelineKeyAction.MoveSelectionDown:
                        MoveSelectionByRow(1);
                        break;

                    case TimelineKeyAction.ReturnToOrigin:
                        ReturnToOrigin();
                        break;
                }
            }
        }

        /// <summary>
        /// 把选中的块整体上下挪一行。
        ///
        /// **只改显示行，不动谱面数据。** 事件还是那些事件、时间还是那些时间，
        /// 变的只是「块画在第几行」。所以这一步不碰 `floor` / `angleOffset`，
        /// 也就不需要重建求值器。
        ///
        /// 行号有两条载体（`BlockPlacement.Row` 和 `TimelineItem.DisplayRow`），
        /// 必须一起写 —— 只改一边的话下一次重绑会被另一条拽回去。
        /// 撤销走 `RecordBlockRows`，和模块推挤那套共用。
        /// </summary>
        private void MoveSelectionByRow(int delta)
        {
            // 只读模式：虽然只改显示行、不动谱面数据，但它会写排版文件，
            // 和"不能改"的语义一致，一并拦住。
            if (delta == 0 || multiSelection.Count == 0 || blockPlacements.Count == 0
                || !CanEditChart())
            {
                return;
            }

            // 先收集要动的块，并确认它们都能往下/往上走。
            List<BlockPlacement> targets = new List<BlockPlacement>();
            int minRow = int.MaxValue;
            int maxRow = int.MinValue;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement.Item == null || placement.Item.Event == null)
                {
                    continue;
                }
                if (!multiSelection.Contains(placement.Item.Event))
                {
                    continue;
                }
                targets.Add(placement);
                if (placement.Row < minRow) { minRow = placement.Row; }
                if (placement.Row > maxRow) { maxRow = placement.Row; }
            }

            if (targets.Count == 0)
            {
                return;
            }

            // 夹住：最上一行不许再往上，最下一行不许再往下。
            // 下界用 0；上界不设死数——和拖到空白处一样，行多出去就是多出去。
            if (delta < 0 && minRow + delta < 0)
            {
                return;
            }

            LevelEvent[] events = new LevelEvent[targets.Count];
            int[] oldRows = new int[targets.Count];
            int[] newRows = new int[targets.Count];
            for (int i = 0; i < targets.Count; i++)
            {
                BlockPlacement placement = targets[i];
                events[i] = placement.Item.Event;
                oldRows[i] = placement.Row;
                newRows[i] = placement.Row + delta;
                placement.Row = newRows[i];
                placement.Item.DisplayRow = newRows[i];
            }

            EditorCommandHistory.RecordBlockRows(ApplyBlockRows, events, oldRows, newRows);
            // 只改「块在第几行」：块要重绑（`MarkBlocksDirty`），但**行表不能重建** ——
            // `RebuildDynamicRows` 会按装箱重新分配 `DisplayRow`，把用户手调的行号盖掉。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 把选中的事件整体前后挪一格。
        ///
        /// **和拖动落点是同一套语义**：目标时间取「目标格的 entryTime」，
        /// 再走 <see cref="CommitBlockDrag"/> 反解出 floor 和 angleOffset。
        /// 所以键盘挪和鼠标拖出来的结果一样，不会出现两种操作产生不同数据。
        ///
        /// 多选时整体平移：全部按同一个格数位移，相互之间的间距不变。
        /// 边界处夹住——最左那个已经到第 0 格就不动，避免挤出谱面。
        /// </summary>
        private void MoveSelectionByFloor(int delta)
        {
            // 只读模式下不能改谱面 —— 和拖动、删除、粘贴共用同一条判据，
            // 免得这里绕开那道闸。
            if (!CanEditChart())
            {
                return;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0
                || multiSelection.Count == 0)
            {
                return;
            }

            // 先算出每个事件当前落在哪一格，再整体平移。
            // 用格号做基准而不是时间：键盘移动的语义就是「换一格」。
            List<scrFloor> floors = editor.floors;
            List<LevelEvent> targets = new List<LevelEvent>(multiSelection);
            List<int> currentFloors = new List<int>(targets.Count);
            int minFloor = int.MaxValue;
            int maxFloor = int.MinValue;
            for (int i = 0; i < targets.Count; i++)
            {
                int index = Mathf.Clamp(targets[i].floor, 0, floors.Count - 1);
                currentFloors.Add(index);
                if (index < minFloor) { minFloor = index; }
                if (index > maxFloor) { maxFloor = index; }
            }

            // 夹住：整批都不许冲出首尾。
            if (delta < 0 && minFloor + delta < 0)
            {
                return;
            }
            if (delta > 0 && maxFloor + delta > floors.Count - 1)
            {
                return;
            }

            // CommitBlockDrag 内部自己记撤销；这里包一层批处理，
            // 让多选的整批移动合成一步，而不是一步一格。
            bool batched = targets.Count > 1;
            if (batched)
            {
                EditorCommandHistory.BeginBatch("键盘移动");
            }

            bool floorChanged = false;
            bool angleChanged = false;
            bool durationChanged = false;
            for (int i = 0; i < targets.Count; i++)
            {
                LevelEvent target = targets[i];
                if (target == null || !IsEventStillLive(editor, target))
                {
                    continue;
                }

                int newFloorIndex = Mathf.Clamp(currentFloors[i] + delta, 0, floors.Count - 1);
                float newTime = Convert.ToSingle(floors[newFloorIndex].entryTime);

                TimelineItem item = FindItemForEvent(target);
                if (item == null)
                {
                    continue;
                }

                int oldFloor = target.floor;
                float oldAngleOffset = target.GetFloat("angleOffset");
                bool hadDuration = target.GetData() != null
                    && target.GetData().ContainsKey("duration");
                float oldDuration = target.GetFloat("duration");

                item.StartTime = newTime;
                CommitBlockDrag(editor, item, newTime, item.Duration,
                    oldFloor, oldAngleOffset, oldDuration, hadDuration);

                if (target.floor != oldFloor)
                {
                    floorChanged = true;
                }
                if (Mathf.Abs(target.GetFloat("angleOffset") - oldAngleOffset) > 0.0001f)
                {
                    angleChanged = true;
                }
                if (hadDuration && Mathf.Abs(target.GetFloat("duration") - oldDuration) > 0.0001f)
                {
                    durationChanged = true;
                }
            }

            if (batched)
            {
                EditorCommandHistory.EndBatch();
            }
            if (floorChanged || angleChanged || durationChanged)
            {
                List<string> changedKeys = new List<string>(3);
                if (floorChanged) { changedKeys.Add("floor"); }
                if (angleChanged) { changedKeys.Add("angleOffset"); }
                if (durationChanged) { changedKeys.Add("duration"); }
                UiToolkitInspector.FlashShortcutAdjustment(targets, changedKeys);
            }
            MarkBlocksDirty();
            // 谱面数据变了（floor / angleOffset）：行表由随后的 `RefreshData`
            // 轮询重建（它看数据指纹），不在这里置 `layoutDirty` ——
            // 此刻 `laneItems` 还没换，排出来的是旧数据。
        }


        private void AdjustRowHeight(float direction)
        {
            rowHeightAnchorY = Mathf.Max(0f, bodyHeight) * 0.5f;
            SetRowHeight(rowHeight + direction * RowHeightStep, true);
        }

        /// <summary>
        /// 每帧把行高欠账花掉一点，走的是和 `ApplyScrollSmoothing` 同一套
        /// 指数逼近 —— 所以"调行高"是一段连续变化，松手后还会滑一小截。
        ///
        /// **这里不能加"步子太小就先攒着"的门槛。** 行高只有 24~48 像素，
        /// 滚一格才 3px，按 14 的速度每帧步长只有 0.6px —— 门槛一旦设成
        /// "攒到 1px 才动"，欠账在门槛里不递减就永远够不到，单格滚轮完全
        /// 不动、滚几格才突然跳一下（用户报的"卡、有延迟"）。
        ///
        /// 卡顿的根源不在这个频率，而在 `SetRowHeight` 里那次全量重排 ——
        /// 已经改成行高不再触发重排了，所以每帧照实花是安全的。
        /// </summary>
        private void ApplyRowHeightSmoothing()
        {
            if (Mathf.Abs(rowHeightPending) < 0.005f)
            {
                if (rowHeightPending != 0f)
                {
                    rowHeightPending = 0f;
                }
                // 收尾：行高平滑结束，落一次基础行高设置。
                if (rowHeightPersistPending)
                {
                    rowHeightPersistPending = false;
                    if (Main.Settings != null)
                    {
                        Main.Settings.TimelineRowHeight = rowHeight;
                    }
                    Main.SaveSettings();
                }
                return;
            }
            float delta = Time.unscaledDeltaTime;
            if (delta <= 0f)
            {
                return;
            }
            float k = 1f - Mathf.Exp(-delta * RowHeightSmoothSpeed);
            float step = rowHeightPending * k;
            float before = rowHeight;
            SetRowHeight(rowHeight + step, false);
            float applied = rowHeight - before;
            rowHeightPending -= applied;
            if (Mathf.Abs(rowHeightPending) < 0.01f)
            {
                rowHeightPending = 0f;
            }
            // 撞到上下限时行高没变，欠账作废 —— 否则反方向滚要先抵消这段。
            if (Mathf.Approximately(applied, 0f))
            {
                rowHeightPending = 0f;
            }
        }

        private void SetRowHeight(float value, bool persist)
        {
            float requested = Mathf.Clamp(value, MinimumRowHeight, MaximumRowHeight);
            bool changed = false;
            if (!Mathf.Approximately(requested, rowHeight))
            {
                // 锚定指针下的内容行：基础行高 × 镜头倍率才是屏幕行距，
                // 改基础行高时保持 `rowHeightAnchorY` 指向的内容行不跳。
                float oldStride = Mathf.Max(1f, EffectiveRowHeight);
                float oldRuler = EffectiveRulerHeight;
                float anchorRow = (rowHeightAnchorY - oldRuler + verticalScrollOffset) / oldStride;
                rowHeight = requested;
                changed = true;
                // 行高是块绑定的几何输入（行距/块高），必须置脏；
                // 但它不是行表的输入，所以不置 `layoutDirty`。
                MarkBlocksDirty();
                verticalScrollOffset = EffectiveRulerHeight
                    + anchorRow * Mathf.Max(1f, EffectiveRowHeight)
                    - rowHeightAnchorY;
                ClampVerticalScroll();
                // 改行高时位置是重算出来的，把滚动速度清掉，否则两边抢。
                verticalScrollVelocity = 0f;
                if (Main.Settings != null)
                {
                    Main.Settings.TimelineRowHeight = rowHeight;
                }
            }

            if (persist && changed)
            {
                Main.SaveSettings();
            }
        }

        private float GetPointerAnchorX(Vector2 screenPosition)
        {
            float x;
            float ignoredY;
            return TryGetViewportPoint(screenPosition, out x, out ignoredY)
                ? x
                : bodyWidth * 0.5f;
        }

        /// <summary>把屏幕坐标换成未夹取的视口局部坐标（右键平移用）。</summary>
        private bool TryGetViewportPointer(Vector2 screenPosition, out float x, out float y)
        {
            x = 0f;
            y = 0f;
            if (viewport == null)
            {
                return false;
            }

            Vector2 local;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, screenPosition, null, out local))
            {
                return false;
            }

            x = local.x + viewport.rect.width * viewport.pivot.x;
            y = -local.y + viewport.rect.height * (1f - viewport.pivot.y);
            return true;
        }

        private bool TryGetViewportPoint(Vector2 screenPosition, out float x, out float y)
        {
            if (!TryGetViewportPointer(screenPosition, out x, out y))
            {
                return false;
            }

            x = Mathf.Clamp(x, 0f, bodyWidth);
            return true;
        }

        /// <summary>边缘多宽算「贴边」。</summary>
        private const float EdgeScrollZone = 56f;
        /// <summary>顶到最边上时的最大滚动速度（像素/秒）。</summary>
        private const float EdgeScrollMaxSpeed = 1400f;

        /// <summary>
        /// 拖动播放头时，指针贴近视口左右边缘就让时间轴朝那个方向持续滚动。
        /// 速度按指针进入边缘区的深度平方递增。
        /// </summary>
        private void TickEdgeAutoScroll()
        {
            if (!scrubPointerValid || !scrubbing)
            {
                return;
            }

            float direction = 0f;
            if (scrubPointerX < EdgeScrollZone)
            {
                direction = -1f;
            }
            else if (scrubPointerX > bodyWidth - EdgeScrollZone)
            {
                direction = 1f;
            }
            if (direction == 0f)
            {
                return;
            }

            // 0（刚进边缘区）→ 1（顶到最边）
            float depth = direction < 0f
                ? 1f - Mathf.Clamp01(scrubPointerX / EdgeScrollZone)
                : Mathf.Clamp01((scrubPointerX - (bodyWidth - EdgeScrollZone)) / EdgeScrollZone);
            float speed = EdgeScrollMaxSpeed * depth * depth;

            float step = direction * speed * Time.unscaledDeltaTime
                / Mathf.Max(1f, EffectivePixelsPerSecond);

            float before = viewStartTime;
            viewStartTime += step;
            ClampViewStart();
            if (!Mathf.Approximately(before, viewStartTime))
            {
                // 视图挪了，播放头也要跟上，否则它会停在后面不动。
                QueueScrubAtX(scrubPointerX);
                MarkManualNavigation();
            }
        }

        private void QueueScrubAtX(float x)
        {
            pendingScrubTime = Mathf.Clamp(
                viewStartTime + Mathf.Clamp(x, 0f, bodyWidth) / Mathf.Max(1f, EffectivePixelsPerSecond),
                0f,
                MaximumTimelineSeconds
            );
            scrubPending = true;
            manualNavigationUntil = float.PositiveInfinity;
        }

        private void SubmitPendingScrub(bool force)
        {
            if (!scrubPending && !force)
            {
                return;
            }

            if (!float.IsNaN(lastSubmittedScrubTime)
                && Mathf.Abs(lastSubmittedScrubTime - pendingScrubTime) < ScrubTimeEpsilon)
            {
                scrubPending = false;
                return;
            }

            string scrubStatus;
            if (EditorPlaybackBridge.TryScrubTimelineToTime(pendingScrubTime, out scrubStatus))
            {
                lastSubmittedScrubTime = pendingScrubTime;
                // 每个渲染帧的 Update 只提交一次。播放桥会做一次
                // 只含视觉的精确采样，所以指针慢速移动也能保持顺滑。
                nextScrubSubmitTime = Time.unscaledTime;
            }
            scrubPending = false;
        }

        private void FinishScrub()
        {
            SubmitPendingScrub(true);
            scrubbing = false;
            scrubPending = false;
            pointerPressed = false;
            RefreshPointerCapture();
            manualNavigationUntil = Time.unscaledTime + 2.4f;
            EditorPlaybackBridge.EndTimelineScrub();
        }

        /// <summary>标题行的时间读数（"00:00.000 / 00:00.000"）。</summary>
        internal string TimeReadout        {
            get { return timeText == null ? null : timeText.text; }
        }

        /// <summary>标题行中段那条摘要（事件数、当前格之类，每秒被覆写一次）。</summary>
        internal string SummaryReadout
        {
            get { return summaryText == null ? null : summaryText.text; }
        }

        /// <summary>缩放读数的当前文字（"100%"）。</summary>
        internal string ZoomReadout
        {
            get { return zoomText == null ? null : zoomText.text; }
        }

        internal void GoToStart() { ReturnToStart(); }

        /// <summary>
        /// 视图回原点（0 秒、第 0 行）：横向把 0 秒居中，纵向把第 0 行放在标尺下方
        /// 72 像素。固定播放头模式同样保持播放头居中；桥可用时播放头回到 0 秒。
        /// </summary>
        internal void ReturnToOrigin()
        {
            viewGliding = false;
            horizontalScrollVelocity = 0f;
            verticalScrollVelocity = 0f;
            zoomPendingLog = 0f;
            viewStartTime = followMode == TimelineFollowMode.CenteredPlayhead
                ? TimelineViewportNavigation.CenteredPlayheadViewStart(
                    0f, bodyWidth, EffectivePixelsPerSecond)
                : TimelineViewportNavigation.OriginViewStartTime(
                    bodyWidth, EffectivePixelsPerSecond);
            verticalScrollOffset = TimelineViewportNavigation.OriginVerticalScrollOffset();
            MarkManualNavigation();

            string status;
            if (!EditorPlaybackBridge.TryReturnToStart(out status)
                && owner != null
                && !string.IsNullOrEmpty(status))
            {
                owner.SetSceneSelectionStatus(status);
            }
        }

        // ------------------------------------------------- ImGui 版车道区的口子
        //
        // 只摊平**静态层**（分类表头 + 每一行），事件块那层留给后面的堆叠方案。

        /// <summary>
        /// **这一帧的视口快照** —— 时间轴所有坐标换算的唯一入口。
        ///
        /// 搬移前，「时间 ↔ 像素」「行 ↔ 像素」这些换算散在 30 多处，
        /// 公式一样、变量名不同。改一处忘三处不会报错、只会画歪。
        /// 现在全部收进 `TimelineViewport`（`Timeline/TimelineViewport.cs`），
        /// 那边有单测钉住公式。
        /// </summary>
        private TimelineViewport CurrentViewport
        {
            get
            {
                return new TimelineViewport(viewStartTime, EffectivePixelsPerSecond,
                    verticalScrollOffset, BlockStridePixels, cameraZoom);
            }
        }

        /// <summary>
        /// 给 UITK 画布读的当前视口快照。**行号条和行线只认这一份换算** ——
        /// 行号 / 行线的 Y 由 `TimelineViewport.ContentYToViewportY` 给出，
        /// 画布那边不另写公式。
        /// </summary>
        internal TimelineViewport ViewportSnapshot { get { return CurrentViewport; } }

        internal float RowHeightPixels { get { return EffectiveRowHeight; } }

        // -------------------------------------------- 自由画布的口子
        //
        // **这是一套新模型，和上面的排版模型（layoutRows）不是一回事。**
        // 那一套是"按格分组 + 自动打包成行"，是旧时间轴的骨架，ImGui 这边不读它。
        // 这一套是玩家自己摆的自由画布：每块有自己的行和时间，
        // **垂直顺序就是执行优先级**（ADOFAI 从上往下执行事件）。
        //
        // 现在只活在这次会话里 —— 落盘（.aes）和写回 .adofai 都还没做。

        private sealed class BlockPlacement
        {
            internal TimelineItem Item;
            internal int Row;
            internal float Time;
            /// <summary>
            /// 拖动中临时用的时长（NaN = 用 item 自己的）。
            ///
            /// 拉长/缩短时画布要立刻跟着变，而 item.Duration 是提交之后才更新的，
            /// 所以拖动期间先记在这儿。松手就清掉。
            /// </summary>
            internal float PreviewDuration = float.NaN;
        }

        /// <summary>ImGui 那边读的一个块（摊平出来，不暴露 TimelineItem）。</summary>
        internal struct BlockView
        {
            /// <summary>
            /// 稳定 ID = `blockPlacements` 里的下标。**拖动一律靠它定位**，
            /// 不靠行号 —— 行号会随着别的块被拖走而变。
            /// </summary>
            internal int Id;
            internal int Row;

            /// <summary>
            /// 这一块能不能拉时长。**不能拉的就不要给左右边缘区** ——
            /// 给了的话按在边上会走"改时长"，而它根本没有 `duration` 可改，
            /// 结果是什么都不发生（表现就是"这块拖不动"）。
            /// 最小宽度 64 的块，边缘区就占掉 12，将近五分之一是死区。
            /// </summary>
            internal bool Resizable;
            internal float Time;
            internal float Duration;
            internal string Name;
            internal Color BlockColor;
            internal Color LabelColor;
            internal bool Active;
            internal bool Selected;
            /// <summary>事件类型图标（白色剪影）。没有就是 null。</summary>
            internal Sprite Icon;
            /// <summary>
            /// 缓速曲线的采样值（0..1）。时长为 0 的事件没有缓速可言，是 null。
            ///
            /// **数组是按缓速类型缓存的**（见 GetEaseCurveValues），
            /// 每帧取一次不会分配 —— 否则几百个块每帧各分一个数组，
            /// GC 会被拖垮。
            /// </summary>
            internal float[] Curve;
            /// <summary>
            /// 这个块对应的那个事件。**撤销命令靠它定位**，不靠 Id ——
            /// Id 是位置表里的下标，谱面一重载整张表就重建了，
            /// 拿旧下标回去会挪错块。
            /// </summary>
            internal LevelEvent Event;
        }

        private readonly List<BlockPlacement> blockPlacements = new List<BlockPlacement>();
        private readonly List<BlockView> blockViews = new List<BlockView>();

        /// <summary>删除块的爆炸粒子层。按需创建，挂在视口下、块层之上。</summary>
        private RectTransform particleLayer;
        /// <summary>粒子绘制组件（和 `particleLayer` 同生共死）。</summary>
        private UiParticleBurst particleBurst;
        /// <summary>还有活粒子吗。全死光就停掉推进，别每帧空跑。</summary>
        private bool particleBurstActive;

        /// <summary>
        /// 拖动中的块**画在哪儿**（屏幕坐标）。键是块的 Id。
        ///
        /// **只影响绘制，不影响数据。** 块的真实时间/行号照常即时更新，
        /// 这里只是让屏幕上的位置慢一拍追上去 —— 看起来有"重量"。
        /// 松手时不提交这个值，提交的是真实位置。
        ///
        /// 拖动结束就把对应的项删掉，下次拖动从实际位置重新开始。
        /// </summary>
        private readonly Dictionary<int, Vector2> dragTrailPositions =
            new Dictionary<int, Vector2>();

        /// <summary>
        /// 拖尾的追赶速度（每秒收敛比例）。越小越"黏"。
        ///
        /// 0.35 对应大约 60ms 的滞后：肉眼看得出块"跟得有点慢"，
        /// 但不会慢到影响精确落点判断。
        /// </summary>
        private const float DragTrailFollowRate = 0.35f;

        /// <summary>
        /// `EnsureBlockPlacements` 每帧要的「按 SourceOrder 排序的全量事件清单」缓存。
        ///
        /// 为什么缓存它：这个列表（`ordered`）在谱面没变时每一帧都一模一样，
        /// 但原来每帧都重新 `new` 一个、把 7 个车道各 AddRange 一遍、再跑一趟
        /// 3000 元素排序 —— 实测这一块占掉了时间轴每帧 2.7ms 里的大头。
        /// `laneItems` 只在 `RefreshData` 重建，所以这个缓存跟着 `laneItemsVersion`
        /// 走就稳 —— **不要改回按 `dataFingerprint` 判**，理由见下面那个字段的注释。
        /// </summary>
        private readonly List<TimelineItem> cachedOrdered = new List<TimelineItem>();
        /// <summary>构建 cachedOrdered 时 `laneItems` 的版本；对不上就重建缓存。</summary>
        private int cachedOrderedLaneVersion;
        /// <summary>cachedOrdered 是否已构建过（首次是 false，逼它先排一次）。</summary>
        private bool cachedOrderedValid;

        /// <summary>
        /// `laneItems` 被 `RefreshData` 重建过几次。
        ///
        /// **缓存失效要看它，不能看 `dataFingerprint`。** 这里原来按指纹判：
        /// 「指纹变了 = `RefreshData` 重建过 `laneItems`」，所以指纹没变缓存一定有效。
        /// 那个等价有个洞 —— **重建 `laneItems` 不等于指纹变了**：换配色、
        /// 调块透明度这类**不碰谱面**的刷新走的是 `RefreshData(true)`，
        /// 指纹一个字节都不变，于是 `cachedOrdered` 带着**上一批 `TimelineItem`**
        /// 活了下来。`RebindBlockPlacements` 的 `SamePlacementOrder` 按引用一比
        /// 「完全一样」就早退，位置表里始终握着旧颜色的 item，
        /// `CollectBlocks` 抄的也是旧 item 的 `BlockColor` ——
        /// 用户看到的就是「设置页里点了颜色，时间轴不变」。
        /// </summary>
        private int laneItemsVersion;

        /// <summary>
        /// 刚**消失**的事件记着它最后一次待的行号，撤销回来时按这张表领回去。
        ///
        /// 不记的话：删除 → 下一次刷新位置表里那一条被丢掉 → 撤销把**同一个**
        /// `LevelEvent` 放回来，但它对现在的表来说是个"新块"，前缀也查不到，
        /// 只能领 `++maxRow`，也就是掉到最下面 —— 用户看到的就是
        /// "撤回后没回到之前的位置"。
        ///
        /// 按**事件对象**记（引用比较），因为撤销插回来的就是被删的那个对象；
        /// 换个对象的一般是换谱面 / 原生撤销，那种走前缀兜底，不该套这张表。
        /// </summary>
        private readonly Dictionary<LevelEvent, int> removedRows =
            new Dictionary<LevelEvent, int>(ReferenceComparer<LevelEvent>.Instance);

        /// <summary>画布上摆着的块，**按行升序**（上面的先画，下面的盖住它）。</summary>
        internal List<BlockView> BlockViews { get { return blockViews; } }

        /// <summary>画布上一共有多少行（拖到更下面的行就是新建行）。</summary>
        internal int BlockRowCount { get; private set; }

        /// <summary>
        /// 自由画布的几何：行距、块高、块最小宽度。
        ///
        /// **放在模型这边而不是渲染那边** —— 滚动上限要用行距算，两边各存一份
        /// 迟早对不上（一边改了另一边没改，表现是滚不到底）。
        /// 块比行距高，所以相邻两块是**叠着**的，这就是"一层层往下盖"。
        /// </summary>
        /// <summary>块高至少留这么多，行距调到最小时也得看得见。</summary>
        internal const float BlockMinHeight = TimelineBlockGeometry.MinimumHeight;
        /// <summary>
        /// 块的最小宽度。**就是旧模型那个数**（`MinimumPointEventWidth`）——
        /// 0 时长的事件要窄成一条竖线，既看不见也点不着。
        ///
        /// 试过收窄到 26，结果整条时间轴看着变碎了，所以恢复。
        /// 0 时长的事件不再特殊对待，只是**不画缓速曲线**（没缓速可言）。
        /// </summary>
        internal const float BlockMinWidth = MinimumPointEventWidth;
        /// <summary>块与块之间留的缝。上下靠 `BlockStride − BlockHeight`，左右靠它。</summary>
        internal const float BlockGap = TimelineBlockGeometry.Gap;

        /// <summary>
        /// 画布的行距。**就是 `rowHeight`**，不是另写一个常量。
        ///
        /// 这样 Alt+± / Ctrl+0 那几个改行高的快捷键、以及存在设置里的
        /// `TimelineRowHeight` 都直接作用到画布上 —— 我一开始把行距写死成常量，
        /// 结果那几个快捷键全成了空转（按了没反应，看着像"快捷键失效"）。
        /// </summary>
        internal float BlockStridePixels { get { return EffectiveRowHeight; } }

        /// <summary>块高 = 行距 − 缝，全部随镜头倍率缩放。</summary>
        internal float BlockHeightPixels
        {
            get
            {
                return Mathf.Max(BlockMinHeight, rowHeight - BlockGap) * cameraZoom;
            }
        }

        /// <summary>画布末尾固定留出的空行数 —— 给「往下拖」留落点。</summary>
        private const int ExtraRowsBelow = 10;

        /// <summary>
        /// 自由画布的内容总高。
        ///
        /// **末尾固定多留 `ExtraRowsBelow` 行**（10 行）。不留的话这个高度正好等于
        /// "整张谱里堆得最高的那一处"—— 滚动到底时最后一行紧贴面板下沿，
        /// 想把它往更下面拖根本没有落点（用户的原话就是"按最高的那一格定高度"）。
        ///
        /// 这些空行不占内存、也不画任何东西，纯粹是给拖拽留地方。
        /// </summary>
        internal float BlockContentHeight
        {
            get
            {
                return (Mathf.Max(0, BlockRowCount) + ExtraRowsBelow) * BlockStridePixels
                    + BlockStridePixels;
            }
        }

        /// <summary>垂直滚动位置（正数向下）。</summary>
        internal float ScrollOffsetY { get { return verticalScrollOffset; } }

        /// <summary>
        /// 没摆过就自动排一次：**按文件顺序，一个块一行**。
        ///
        /// 为什么不按时间打包成紧凑的几行：那样垂直顺序就不等于文件顺序了，
        /// 而"从上往下 = 执行优先级"整个方案的前提就是这一条。
        ///
        /// **只在块数对不上时重排**（第一次进、或者换了谱面）。玩家摆过的位置
        /// 不能因为切个车道、折叠一下就被冲掉。
        /// </summary>
        /// <summary>上次自动排列时用的是哪张谱面。**换谱面才重排，清单重建只重新绑定。**</summary>
        private object placementsChart;

        /// <summary>
        /// 当前工程里存的行号（事件身份 → 行号）。**null = 这张谱还没有工程**，
        /// 那就整张走自动装箱。
        ///
        /// 只在初次排列（`AssignInitialRows`）里被读一次：有记录的块直接归位，
        /// 没记录的（新加的事件、名册对不上的）才轮到贪心装箱。
        /// </summary>
        private Dictionary<string, int> projectRows;

        /// <summary>
        /// 时间轴模块（分组）。
        ///
        /// 每个模块用一圈多边形做**视觉标记**，成员是显式存下来的事件引用
        /// （见 `TimelineModule.Members`）。多边形顶点用**时间轴内容坐标**
        /// （X = 秒，Y = 行空间像素）—— 和框选同一套坐标约定，
        /// 滚动和缩放之后形状还能对得上块。
        ///
        /// 成员不存块下标：下标会随删除 / 排序变化。事件被别的途径删掉之后，
        /// 下次对齐成员表时会自动清掉（见 `EnsureModuleMembersReady`）。
        /// </summary>
        private readonly List<TimelineModule> modules = new List<TimelineModule>();

        /// <summary>
        /// 当前选中的模块们（点模块条/圈选中）。空 = 没有选中模块。
        ///
        /// **为什么是集合而不是单个：** 用户要能同时选中几个**相邻**的模块
        /// 再合并成一个。`selectedModule` 保留成"主选中"（拖动、改名、
        /// 删除这些单模块操作用的），这里存的是完整的选择集。
        /// </summary>
        private readonly List<TimelineModule> selectedModules = new List<TimelineModule>();

        /// <summary>
        /// 主选中的模块 —— **只在单模块操作里用**（拖动、重命名、Del 删模块）。
        ///
        /// 多选时的约定：它是 `selectedModules` 里最后点中的那个。
        /// 老代码全在读它，所以没改成"到处遍历集合" —— 那是几十处改动，
        /// 收益却只在多选的时候体现。多选只影响两件事：**画描边**和**右键菜单**。
        /// </summary>
        private TimelineModule selectedModule;

        /// <summary>每帧重算出的模块多边形（局部坐标），供绘制与命中测试共用。</summary>
        private readonly List<Vector2> moduleScratch = new List<Vector2>();

        /// <summary>把某个模块并进模块选择集（或换掉整个选择集）。</summary>
        private void SetSelectedModule(TimelineModule module, bool additive)
        {
            if (!additive)
            {
                selectedModules.Clear();
            }
            selectedModule = module;
            if (module == null)
            {
                return;
            }
            if (!selectedModules.Contains(module))
            {
                selectedModules.Add(module);
            }
        }

        /// <summary>这个模块在不在当前选择集里。</summary>
        private bool IsModuleSelected(TimelineModule module)
        {
            return module != null && selectedModules.Contains(module);
        }

        /// <summary>
        /// 两个模块**相邻**吗：包围盒在**行**上相接或重叠，而且在时间上
        /// 中间没有别的模块把间隔填满。
        ///
        /// 判据取「行范围 + 时间范围」的矩形相交（或紧邻一行的容差）——
        /// 这正是用户能看出来的"挨在一起"。时间上隔得老远、行也不挨的
        /// 两个模块不叫相邻。
        /// </summary>
        private static bool ModulesAdjacent(TimelineModule a, TimelineModule b)
        {
            if (a == null || b == null || a.Points.Count < 3 || b.Points.Count < 3)
            {
                return false;
            }
            GetModuleBounds(a, out float aMinX, out float aMaxX,
                out float aMinY, out float aMaxY);
            GetModuleBounds(b, out float bMinX, out float bMaxX,
                out float bMinY, out float bMaxY);

            // 行方向：允许差一格（贴着的两条也算挨着）。
            bool rowTouch = aMinY <= bMaxY + 1f && bMinY <= aMaxY + 1f;
            // 时间方向：允许差一格（含折叠条的宽度，别太苛刻）。
            bool timeTouch = aMinX <= bMaxX + 1f && bMinX <= aMaxX + 1f;
            return rowTouch && timeTouch;
        }

        /// <summary>模块多边形的包围盒（内容坐标）。</summary>
        private static void GetModuleBounds(TimelineModule module,
            out float minX, out float maxX, out float minY, out float maxY)
        {
            minX = float.MaxValue;
            maxX = float.MinValue;
            minY = float.MaxValue;
            maxY = float.MinValue;
            for (int i = 0; i < module.Points.Count; i++)
            {
                Vector2 point = module.Points[i];
                minX = Mathf.Min(minX, point.x);
                maxX = Mathf.Max(maxX, point.x);
                minY = Mathf.Min(minY, point.y);
                maxY = Mathf.Max(maxY, point.y);
            }
            if (minX == float.MaxValue)
            {
                minX = maxX = minY = maxY = 0f;
            }
        }

        /// <summary>
        /// 这个模块能不能并进当前选择集：**要么集合是空的，要么和集合里
        /// 至少一个模块相邻**。不相邻的不让选 —— 用户要的就是"相邻的能多选，
        /// 不相邻的不行"，那是为了接下来合并（合并只对连成一片的有意义）。
        /// </summary>
        private bool CanAddToModuleSelection(TimelineModule module)
        {
            if (module == null || selectedModules.Count == 0)
            {
                return true;
            }
            if (selectedModules.Contains(module))
            {
                return true;
            }
            for (int i = 0; i < selectedModules.Count; i++)
            {
                if (ModulesAdjacent(selectedModules[i], module))
                {
                    return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------ 铅笔绘制

        /// <summary>铅笔模式开着没有。</summary>
        private bool modulePencilActive;

        /// <summary>
        /// 分组铅笔入口是否开放。**2026-12-11 用户要求关闭**（本阶段收尾，暂不开放）。
        ///
        /// 改这一处就同时恢复 uGUI 和 UITK 两边的按钮 —— 不要再各自写一份。
        /// 关闭的只是入口：已有的模块照常显示、拖动、折叠、右键操作，
        /// Esc 取消绘制那条链也还在（见 `CancelModulePencilIfActive`）。
        /// </summary>
        private const bool ModulePencilEntryEnabled = false;

        /// <summary>铅笔按钮（标题行那颗）。</summary>
        private Button moduleButton;

        /// <summary>正在落点的多边形（模块坐标）。空 = 还没开始画。</summary>
        private readonly List<Vector2> pencilPoints = new List<Vector2>();

        /// <summary>正在拖的那个节点下标。-1 = 没在拖节点。</summary>
        private int pencilDragIndex = -1;

        /// <summary>铅笔预览层的绘制组件（和正式模块分开，画半透明虚线感）。</summary>
        private ModulePolygonGraphic pencilGraphic;

        /// <summary>铅笔预览层。</summary>
        private RectTransform pencilLayer;

        /// <summary>节点小圆点，画在预览层最上面。</summary>
        private readonly List<GameObject> pencilNodes = new List<GameObject>();


        /// <summary>判定「点在已有节点上、要拖它」的吸附半径（像素）。</summary>
        private const float PencilNodeGrabRadius = 10f;

        // ------------------------------------------------------------ 右键菜单
        //
        // **时间轴上右键 = 上下文菜单**，目标有三种：
        //   · 点中模块（多边形/折叠条里）→ 模块操作（复制整组 / 删除模块 / 折叠 / 改名）
        //   · 点中事件块 → 单块操作（复制 / 剪切 / 删除这个块）
        //   · 点在空白处 → 时间轴操作（粘贴 / 全选之类）
        //
        // 菜单浮在**浮层画布**上（排序 32000），下面垫一层全屏透明挡板：
        // 鼠标左键点任何地方先被挡板接住，收起菜单、不穿透到下面的块。

        /// <summary>右键菜单的根节点。null = 当前没开。</summary>
        private RectTransform moduleMenuRoot;

        /// <summary>菜单下面那层全屏挡板（点它 = 关菜单）。</summary>
        private RectTransform contextMenuBlocker;

        /// <summary>菜单当前作用的模块（点中模块或点中块所属的模块时才有）。</summary>
        private TimelineModule moduleMenuTarget;

        /// <summary>菜单当前作用的事件块（点中块时才有）。</summary>
        private LevelEvent contextMenuEvent;

        private const float ModuleMenuRowHeight = 26f;
        private const float ModuleMenuPadding = 6f;
        private const float ModuleMenuWidth = 168f;

        /// <summary>
        /// 把模块整组的成员并进多选集。
        ///
        /// 菜单里的复制 / 剪切都靠它 —— 那两个函数读的是 `PanelSelection()`，
        /// 而右键模块那一刻选中集可能还是空的（或者还是上一次点中的块）。
        /// </summary>
        private void SelectModuleMembers(TimelineModule module)
        {
            multiSelection.Clear();
            selectedEvent = null;
            if (module == null)
            {
                return;
            }
            EnsureModuleMembersReady();
            foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
            {
                if (pair.Key != null)
                {
                    multiSelection.Add(pair.Key);
                }
            }
            // 主选中给第一个，参数栏和单块操作都能立刻有落点。
            foreach (LevelEvent levelEvent in multiSelection)
            {
                selectedEvent = levelEvent;
                break;
            }
            // 只改选中（整组成员进多选）：块描边重绑即可，行表不用重建。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 时间轴上右键：按点中的东西弹不同的菜单。
        ///
        /// 判定顺序和点击一致：**先模块、再块、最后空白** ——
        /// 模块的框通常比块大，先问它才不会出现"点在块上却弹了模块菜单"。
        /// </summary>
        private void ShowTimelineContextMenu(Vector2 screenPosition,
            Vector2 localPoint)
        {
            TimelineModule module = ModuleAtLocal(localPoint);
            LevelEvent blockEvent = FindBlockEventAtLocal(localPoint);

            // **点中的模块在已选集合里 → 菜单针对整个选择集。**
            //
            // 用户的操作流：Ctrl 加选出几个相邻的，然后在其中任意一个上
            // 右键，期望看到的是"对这几个一起做什么"。不在集合里就按单模块。
            if (module != null && IsModuleSelected(module) && selectedModules.Count > 1)
            {
                ShowContextMenuFor(null, null, screenPosition, /*multiModules*/ true);
                return;
            }

            if (module == null && blockEvent == null)
            {
                // 空白处也弹菜单 —— 至少要有粘贴。
                ShowContextMenuFor(null, null, screenPosition);
                return;
            }
            ShowContextMenuFor(module, blockEvent, screenPosition);
        }

        /// <summary>
        /// 时间轴局部坐标下，最上面那一块的 LevelEvent。没有则 null。
        ///
        /// 宏观看的是 `blockViews`：它和绘制用的是同一份几何（时间 + 行号 + 最小宽度），
        /// 所以"看得见就点得中"。
        /// </summary>
        private LevelEvent FindBlockEventAtLocal(Vector2 local)
        {
            // 换算统一走 `TimelineViewport` —— 时间轴唯一的一处坐标入口。
            TimelineViewport coord = CurrentViewport;
            float blockHeight = BlockHeightPixels;

            LevelEvent found = null;
            // 后画的在上，所以从后往前找第一个命中的。
            for (int i = blockViews.Count - 1; i >= 0; i--)
            {
                BlockView block = blockViews[i];
                TimelineBlockRect blockRect = TimelineBlockGeometry.Compute(
                    block.Time, block.Duration, block.Row, coord);
                if (local.x < blockRect.Left || local.x > blockRect.Right)
                {
                    continue;
                }
                if (local.y < blockRect.Top || local.y > blockRect.Bottom)
                {
                    continue;
                }
                found = block.Event;
                break;
            }
            return found;
        }

        /// <summary>
        /// 按目标种类建菜单。`module` 和 `evt` 都可以为 null（空白处）。
        /// </summary>
        /// <param name="multiModules">
        /// true = 针对**整个模块选择集**建菜单（右键点在已选中的模块上时）。
        /// 这时 `module` / `evt` 都传 null，菜单项从 `selectedModules` 取。
        /// </param>
        private void ShowContextMenuFor(TimelineModule module, LevelEvent evt,
            Vector2 screenPosition, bool multiModules = false)
        {
            CloseModuleContextMenu();
            moduleMenuTarget = module;
            contextMenuEvent = evt;

            EditorStudioOverlay overlay = Main.Overlay;
            RectTransform layer = overlay == null ? null : overlay.PopupLayer;
            if (layer == null)
            {
                return;
            }

            // **全屏挡板先建。** 它盖住整个浮层画布，左键点它就关菜单 ——
            // 用户要的"右键后左键点任何地方都能取消"就是它。
            contextMenuBlocker = CreateRect("ContextMenuBlocker", layer,
                0f, 0f, layer.rect.width, layer.rect.height);
            Image blockerImage = contextMenuBlocker.gameObject.AddComponent<Image>();
            blockerImage.color = new Color(0f, 0f, 0f, 0f);
            blockerImage.raycastTarget = true;
            Button blockerButton = contextMenuBlocker.gameObject.AddComponent<Button>();
            blockerButton.transition = Selectable.Transition.None;
            blockerButton.onClick.AddListener(delegate { CloseModuleContextMenu(); });
            // 中键在挡板上也要能收菜单。Button 只响应左键，所以补一个
            // 中键的按下处理 —— 否则挡板会把中键吞掉（菜单不关、平移也不动）。
            UiBlockerMiddleClick middleClick =
                contextMenuBlocker.gameObject.AddComponent<UiBlockerMiddleClick>();
            middleClick.OnPressed = delegate { CloseModuleContextMenu(); };
            contextMenuBlocker.SetAsLastSibling();

            moduleMenuRoot = CreateRect("ContextMenu", layer, 0f, 0f,
                ModuleMenuWidth, 10f);
            // 弹层背景用矢量圆角：菜单会随内容长高，贴图拉伸在高度变化时
            // 边缘会跟着糊。
            UiShapeGraphic menuBackground =
                moduleMenuRoot.gameObject.AddComponent<UiShapeGraphic>();
            menuBackground.color = Palette.Panel;
            menuBackground.raycastTarget = true;
            menuBackground.BeginShapes();
            menuBackground.AddRoundedRect(
                new Rect(0f, 0f, ModuleMenuWidth, 10f),
                UiRadius.Md, Color.white, Color.clear, 0f);
            menuBackground.SubmitShapes();

            float y = ModuleMenuPadding;
            // **目标从闭包捕获** —— 菜单一关字段就清空了，而动作在关菜单之后跑。
            TimelineModule targetModule = module;
            LevelEvent targetEvent = evt;
            // 多选时的快照 —— 动作执行前选择集可能已经被菜单关闭清掉。
            List<TimelineModule> targetModules =
                multiModules ? new List<TimelineModule>(selectedModules) : null;

            if (multiModules && targetModules != null && targetModules.Count > 1)
            {
                // **多选模块的菜单：合并 / 复制整组 / 删除。**
                int count = targetModules.Count;
                AddModuleMenuRow("合并为 1 个模块（" + count + " 个）", ref y, false,
                    delegate { MergeModules(targetModules); });
                AddModuleMenuRow("复制这些模块的事件", ref y, false,
                    delegate { DoModulesCopy(targetModules); });
                AddModuleMenuRow("粘贴", ref y, false,
                    delegate { DoModulePaste(); });
                AddModuleMenuRow(string.Empty, ref y, true, null);
                AddModuleMenuRow("删除这 " + count + " 个模块", ref y, true,
                    delegate { DoModulesDelete(targetModules); });
                AddModuleMenuRow(string.Empty, ref y, true, null);
            }

            if (targetModule != null)
            {
                AddModuleMenuRow("复制模块", ref y, false,
                    delegate { DoModuleCopy(targetModule); });
                AddModuleMenuRow("剪切模块", ref y, false,
                    delegate { DoModuleCut(targetModule); });
                AddModuleMenuRow("粘贴", ref y, false,
                    delegate { DoModulePaste(); });
                AddModuleMenuRow(string.Empty, ref y, true, null);
                AddModuleMenuRow(targetModule.Collapsed ? "展开" : "折叠", ref y, false,
                    delegate { ToggleModuleCollapsed(targetModule); });
                AddModuleMenuRow("重命名", ref y, false,
                    delegate { BeginModuleRename(targetModule); });
                AddModuleMenuRow("删除模块", ref y, true,
                    delegate
                    {
                        selectedModule = targetModule;
                        DeleteSelectedModule();
                    });
                AddModuleMenuRow(string.Empty, ref y, true, null);
            }

            if (targetEvent != null)
            {
                // **成员增删。** 双击是快捷方式（永久移出），这里给显式入口：
                // 已经在组里 → 移除；不在组里 → 加进鼠标下 / 选中的那个组。
                TimelineModule memberOf = ModuleOf(targetEvent);
                if (memberOf != null)
                {
                    TimelineModule owner = memberOf;
                    AddModuleMenuRow("从「" + ShortModuleName(owner) + "」移除", ref y, false,
                        delegate { RemoveEventFromModule(owner, targetEvent); });
                }
                else
                {
                    TimelineModule addTarget = targetModule != null
                        ? targetModule : selectedModule;
                    if (addTarget != null)
                    {
                        TimelineModule destination = addTarget;
                        AddModuleMenuRow("加入「" + ShortModuleName(destination) + "」", ref y, false,
                            delegate { AddEventToModule(destination, targetEvent); });
                    }
                }
                AddModuleMenuRow("复制此事件", ref y, false,
                    delegate { DoEventCopy(targetEvent); });
                AddModuleMenuRow("剪切此事件", ref y, false,
                    delegate { DoEventCut(targetEvent); });
                if (targetModule == null)
                {
                    AddModuleMenuRow("粘贴", ref y, false,
                        delegate { DoModulePaste(); });
                }
                AddModuleMenuRow("删除此事件", ref y, true,
                    delegate { DoEventDelete(targetEvent); });
            }
            else if (targetModule == null)
            {
                // 空白处：至少要能粘贴。
                AddModuleMenuRow("粘贴到播放头", ref y, false,
                    delegate { DoModulePaste(); });
                AddModuleMenuRow("全选事件块", ref y, false,
                    delegate { SelectAllBlocks(); });
            }

            moduleMenuRoot.sizeDelta = new Vector2(ModuleMenuWidth,
                y + ModuleMenuPadding);

            // 高度定下来了，圆角形状跟着重画一次 —— 创建时还不知道最终多高。
            UiShapeGraphic menuShape = moduleMenuRoot.GetComponent<UiShapeGraphic>();
            if (menuShape != null)
            {
                menuShape.BeginShapes();
                menuShape.AddRoundedRect(
                    new Rect(0f, 0f, ModuleMenuWidth, y + ModuleMenuPadding),
                    UiRadius.Md, Color.white, Color.clear, 0f);
                menuShape.SubmitShapes();
            }

            // 位置：跟着鼠标，别出屏幕。
            Vector2 local;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                layer, screenPosition, null, out local))
            {
                local = Vector2.zero;
            }
            Rect layerRect = layer.rect;
            float x = local.x - layerRect.xMin;
            float top = layerRect.yMax - local.y;
            float width = ModuleMenuWidth;
            float height = moduleMenuRoot.sizeDelta.y;
            if (x + width > layerRect.width - 6f)
            {
                x = Mathf.Max(6f, layerRect.width - 6f - width);
            }
            if (x < 6f)
            {
                x = 6f;
            }
            if (top + height > layerRect.height - 6f)
            {
                top = Mathf.Max(6f, layerRect.height - 6f - height);
            }
            SetTopLeft(moduleMenuRoot, x, top, width, height);
            moduleMenuRoot.SetAsLastSibling();

            // 弹出过渡：淡入 + 轻微放大。菜单是"从鼠标位置长出来"的东西，
            // 直接出现太生硬。
            UiTransition menuTransition = UiTransition.Attach(moduleMenuRoot.gameObject);
            if (menuTransition != null)
            {
                menuTransition.PlayShow(UiMotion.Fast);
            }
        }

        /// <summary>全选当前时间轴上所有可见车道的块。</summary>
        private void SelectAllBlocks()
        {
            multiSelection.Clear();
            selectedEvent = null;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement != null && placement.Item != null
                    && placement.Item.Event != null)
                {
                    multiSelection.Add(placement.Item.Event);
                }
            }
            foreach (LevelEvent levelEvent in multiSelection)
            {
                selectedEvent = levelEvent;
                break;
            }
            SetTransientStatus("已选中 " + multiSelection.Count + " 个事件", 3f);
            // 全选只改选中：块描边重绑即可，行表不用重建。
            MarkBlocksDirty();
        }

        private void DoEventCopy(LevelEvent target)
        {
            if (target == null)
            {
                return;
            }
            multiSelection.Clear();
            multiSelection.Add(target);
            selectedEvent = target;
            MarkBlocksDirty();
            int copied = CopySelection();
            SetTransientStatus(copied <= 0
                ? (owner != null && !owner.AllowEdit()
                    ? EditorStudioOverlay.ReadOnlyEditMessage
                    : "复制失败")
                : "已复制 1 个事件", 3f);
        }

        private void DoEventCut(LevelEvent target)
        {
            if (target == null)
            {
                return;
            }
            multiSelection.Clear();
            multiSelection.Add(target);
            selectedEvent = target;
            MarkBlocksDirty();
            string status;
            if (!CutSelection(out status))
            {
                SetTransientStatus(status == null ? "剪切失败" : status, 3f);
                return;
            }
            SetTransientStatus(status, 3f);
        }

        private void DoEventDelete(LevelEvent target)
        {
            if (target == null)
            {
                return;
            }
            multiSelection.Clear();
            multiSelection.Add(target);
            selectedEvent = target;
            string status;
            if (!DeleteSelection(out status))
            {
                SetTransientStatus(status == null ? "删除失败" : status, 3f);
                return;
            }
            SetTransientStatus(status, 3f);
        }

        /// <summary>往菜单里加一行。`danger` 用危险色，空标题 = 一条分割线。</summary>
        private void AddModuleMenuRow(string label, ref float y,
            bool danger, Action action)
        {
            if (string.IsNullOrEmpty(label))
            {
                CreateImage("ModuleMenuSep", moduleMenuRoot, 8f,
                    y + 4f, ModuleMenuWidth - 16f, 1f, Palette.PanelRule);
                y += 9f;
                return;
            }

            Button row = CreateButton("ModuleMenu_" + label, moduleMenuRoot, 4f, y,
                ModuleMenuWidth - 8f, ModuleMenuRowHeight, label,
                delegate
                {
                    // **先关菜单，再执行动作。** 反过来的话菜单一直挡在屏幕上，
                    // 而重命名要往同一位置盖输入框、删除要改选择集 —— 都会互相打架。
                    CloseModuleContextMenu();
                    if (action != null)
                    {
                        action();
                    }
                });
            TextMeshProUGUI text = row.GetComponentInChildren<TextMeshProUGUI>();
            if (text != null)
            {
                text.fontSize = 12.5f;
                text.alignment = TextAlignmentOptions.MidlineLeft;
                text.color = danger ? UiTheme.Current.FeedbackDanger : Palette.TextPrimary;
            }
            y += ModuleMenuRowHeight;
        }

        private void CloseModuleContextMenu()
        {
            if (moduleMenuRoot != null)
            {
                Destroy(moduleMenuRoot.gameObject);
                moduleMenuRoot = null;
            }
            if (contextMenuBlocker != null)
            {
                Destroy(contextMenuBlocker.gameObject);
                contextMenuBlocker = null;
            }
            moduleMenuTarget = null;
            contextMenuEvent = null;
        }

        /// <summary>菜单开着的时候点别处 / 按 Esc 就收起。</summary>
        private void TickModuleContextMenu()
        {
            // 右键兜底：OnPointerDown 收不到右键时仍要走同一条“按下记账、松开才弹菜单”
            // 的路径，避免右键拖动一按下就被菜单抢走。
            if (Input.GetMouseButtonDown(1)
                && !rightPanPending
                && !rightPanActive
                && !ctrlZoomPending
                && !ctrlZoomActive
                && !scrubbing
                && !modulePencilActive
                && viewport != null
                && RectTransformUtility.RectangleContainsScreenPoint(
                    viewport, Input.mousePosition, null))
            {
                CloseModuleContextMenu();
                if (ControlDragZoomHeld)
                {
                    ctrlZoomPending = true;
                    ctrlZoomActive = false;
                    rightPanPending = false;
                    rightPanActive = false;
                    rightPanPointerValid = false;
                    viewGliding = false;
                    horizontalScrollVelocity = 0f;
                    verticalScrollVelocity = 0f;
                    zoomPendingLog = 0f;
                }
                else
                {
                    ctrlZoomPending = false;
                    ctrlZoomActive = false;
                    rightPanPending = true;
                    rightPanActive = false;
                    ResetRightPanPointer(Input.mousePosition);
                }
                pointerPressed = true;
                RefreshPointerCapture();
            }

            // 没有拖动过的右键在松开时弹菜单；拖过的右键已经由 OnBeginDrag 清掉 pending，
            // 不会走到这里，因此不会拖完又弹菜单。
            if (Input.GetMouseButtonUp(1)
                && rightPanPending
                && !rightPanActive
                && Time.frameCount != moduleRightClickHandledFrame
                && !modulePencilActive
                && viewport != null
                && RectTransformUtility.RectangleContainsScreenPoint(
                    viewport, Input.mousePosition, null))
            {
                float rx;
                float ry;
                if (TryGetViewportPoint(Input.mousePosition, out rx, out ry))
                {
                    ResetModuleRightClickWatch();
                    ShowTimelineContextMenu(Input.mousePosition, new Vector2(rx, ry));
                }
                rightPanPending = false;
                pointerPressed = false;
                RefreshPointerCapture();
            }

            // **左键 / 中键点任何地方都关菜单，但点在菜单自己身上要放行。**
            //
            // 这里踩过一次坑：原来无条件关，结果 `Update` 比 `EventSystem` 早跑，
            // 鼠标一按下菜单就被销毁 —— 而 `Button.onClick` 是在**松手**时才触发的，
            // 到那时按钮已经不存在了，所以**菜单项一次都点不中**
            // （症状就是「右键无法复制，状态栏啥都没打」）。
            //
            // 现在先判"点在不在菜单矩形里"：在就交给 Button 自己处理；
            // 不在才关。
            if (moduleMenuRoot != null
                && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(2)))
            {
                bool overMenu = RectTransformUtility.RectangleContainsScreenPoint(
                    moduleMenuRoot, Input.mousePosition, null);
                if (!overMenu)
                {
                    CloseModuleContextMenu();
                }
            }

            if (moduleMenuRoot == null)
            {
                return;
            }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CloseModuleContextMenu();
            }
        }

        /// <summary>这一帧的右键已经由 `OnPointerDown` 处理过了，兜底那条别再跑。</summary>
        private int moduleRightClickHandledFrame = -1;

        private void ResetModuleRightClickWatch()
        {
            moduleRightClickHandledFrame = Time.frameCount;
        }

        // ------------------------------------------------- 菜单动作
        //
        // **模块目标一律从参数传进来**，不从字段读 —— 菜单一关就会清字段，
        // 而这些动作都是在关菜单之后才跑的。

        /// <summary>
        /// 右键「加入组」：把一个事件加进模块。
        ///
        /// **一个块只属于一个组** —— 从别的组里摘掉；之后整组拖动 / 复制 /
        /// 删除都会把它算进去。
        /// </summary>
        private void AddEventToModule(TimelineModule module, LevelEvent levelEvent)
        {
            if (module == null || levelEvent == null || !modules.Contains(module))
            {
                return;
            }
            EnsureModuleMembersReady();
            if (module.Members.ContainsKey(levelEvent))
            {
                return;
            }
            List<EditorCommandHistory.ModuleSnapshot> snapshotBefore =
                CaptureModuleSnapshot();
            AddModuleMember(module, levelEvent, null);
            // 重新进组之后，之前"双击拎出来"的豁免要失效，否则拖它还是只拖自己。
            if (ReferenceEquals(detachedEvent, levelEvent))
            {
                detachedEvent = null;
            }
            projectDirty = true;
            layoutDirty = true;
            MarkBlocksDirty();
            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "加入模块",
                snapshotBefore, CaptureModuleSnapshot());
            SetTransientStatus("已加入「" + DisplayNameOf(module) + "」", 2f);
        }

        /// <summary>右键「从组移除」：把事件从模块里摘掉（块本身不动）。</summary>
        private void RemoveEventFromModule(TimelineModule module, LevelEvent levelEvent)
        {
            if (module == null || levelEvent == null || !modules.Contains(module))
            {
                return;
            }
            EnsureModuleMembersReady();
            if (!module.Members.ContainsKey(levelEvent))
            {
                return;
            }
            List<EditorCommandHistory.ModuleSnapshot> snapshotBefore =
                CaptureModuleSnapshot();
            module.Members.Remove(levelEvent);
            projectDirty = true;
            layoutDirty = true;
            MarkBlocksDirty();
            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "移出模块",
                snapshotBefore, CaptureModuleSnapshot());
            SetTransientStatus("已从「" + DisplayNameOf(module) + "」移出", 2f);
        }

        private void DoModuleCopy(TimelineModule module)
        {
            if (module == null)
            {
                return;
            }
            SelectModuleMembers(module);
            int copied = CopySelection();
            SetTransientStatus(copied <= 0
                ? "模块里没有可复制的事件"
                : "已复制 " + copied + " 个事件", 3f);
        }

        private void DoModuleCut(TimelineModule module)
        {
            if (module == null)
            {
                return;
            }
            SelectModuleMembers(module);
            string status;
            if (!CutSelection(out status))
            {
                SetTransientStatus(status == null ? "剪切失败" : status, 3f);
                return;
            }
            SetTransientStatus(status, 3f);
        }

        private void DoModulePaste()
        {
            string status;
            if (!PasteAtPlayhead(out status))
            {
                SetTransientStatus(status == null ? "剪贴板是空的" : status, 3f);
                return;
            }
            SetTransientStatus(status, 3f);
        }

        /// <summary>状态条提示（走面板那份，和时间轴其它提示同一个位置）。</summary>
        private void SetTransientStatus(string status, float seconds)
        {
            if (owner != null && !string.IsNullOrEmpty(status))
            {
                owner.SetTransientStatus(status, seconds);
            }
        }

        // ------------------------------------------------------------ 模块拖动

        /// <summary>正在拖的模块。</summary>
        private TimelineModule draggingModule;

        /// <summary>拖动起点（局部坐标）。</summary>
        private Vector2 moduleDragStart;

        /// <summary>拖动开始时每个成员的原始状态（走现有的 DragOrigin，撤销靠它）。</summary>
        private readonly List<DragOrigin> moduleDragOrigins = new List<DragOrigin>();

        /// <summary>拖动起点处模块所有多边形顶点的副本（模块坐标）。</summary>
        private readonly List<Vector2> moduleDragPolygonOrigin = new List<Vector2>();

        /// <summary>
        /// 按下时整张模块表的快照。松手时和当前状态一起入撤销栈 ——
        /// 块的位移本身已经有记录，但**框的位移没有**，所以整表快照补上这一块。
        /// </summary>
        private List<EditorCommandHistory.ModuleSnapshot> moduleDragSnapshotBefore;

        /// <summary>拖出这个像素数才算拖动，避免点击时手抖被判成拖动。</summary>
        private const float ModuleDragThreshold = 3f;

        private bool moduleDragMoved;


        /// <summary>上一次点中的模块与时刻 —— 用来判双击（折叠/展开）。</summary>
        private TimelineModule lastModuleClickTarget;
        private float lastModuleClickTime = float.NegativeInfinity;

        /// <summary>
        /// 被「双击拎出来」的那个事件 —— 拖它时只拖它自己，不拖整个模块。
        ///
        /// 模块里的块默认是"拖一个 = 拖整组"，那样永远没法单独微调某一个。
        /// 双击某个块就把这一个从组拖里摘出来，直到下一次选中变化。
        /// </summary>
        private LevelEvent detachedEvent;

        /// <summary>上一次点中的块与时刻 —— 用来判双击（把块从模块里拎出来）。</summary>
        private LevelEvent lastBlockClickEvent;
        private float lastBlockClickTime = float.NegativeInfinity;

        internal LevelEvent DetachedEvent
        {
            get { return detachedEvent; }
        }



        /// <summary>一个模块的运行时状态。</summary>
        internal sealed class TimelineModule
        {
            internal string Name = "";

            /// <summary>多边形顶点，时间轴内容坐标。X = 秒，Y = 行空间像素。</summary>
            internal readonly List<Vector2> Points = new List<Vector2>();

            internal bool Collapsed;

            /// <summary>
            /// 成员事件 —— **成员即真相，多边形只是视觉标记。**
            ///
            /// 键是 `LevelEvent` 引用（`ReferenceComparer`），值是**最近一次算出的
            /// 身份键**（`TimelineItem.Key`）。引用保证本会话内精确认人：拖动、
            /// 改参数、粘贴都不换对象，成员就不会漂；身份键只在两种时候用：
            ///   · 写盘（引用没法序列化）；
            ///   · 事件被整体替换之后（原生撤销）按旧键认回来。
            ///
            /// **归属只在明确的操作里变**：画圈、右键加入 / 移除、双击移出、
            /// 合并、事件被删。拖动（整组或单块）不改成员 —— 以前按几何每帧
            /// 重算，缩放一变成员就漂进漂出，那正是历史 bug 的来源。
            /// </summary>
            internal readonly Dictionary<LevelEvent, string> Members =
                new Dictionary<LevelEvent, string>(ReferenceComparer<LevelEvent>.Instance);

            /// <summary>
            /// 从工程文件读出来、还没认回事件的成员键。加载 / 撤销恢复时填，
            /// `EnsureModuleMembersReady` 解析成功后清空。
            /// </summary>
            internal readonly List<string> PendingMemberKeys = new List<string>();

            /// <summary>
            /// 版本 2 及更早的工程：成员表不可信，加载后按多边形圈选一次重建。
            /// </summary>
            internal bool NeedsLegacyClaim;

            /// <summary>
            /// 画布上的可见框（屏幕/视口坐标），每帧由多边形重新算。
            ///
            /// 折叠时用它画那条「一行高」的横条，展开时用来判断点击/悬停落没落在
            /// 模块里。为空表示这一帧还没算（不可见）。
            /// </summary>
            internal Rect ScreenBounds;
            internal bool ScreenBoundsValid;

            /// <summary>折叠后那条横条的名字文本，指向模块自己。</summary>
            internal GameObject CollapsedLabel;
            internal TextMeshProUGUI CollapsedText;

            /// <summary>
            /// 折叠后那块**实心圆角矩形**。展开时收掉。
            ///
            /// 单独一个 `Image` 而不是走 `moduleGraphic` 的多边形：那个组件只能
            /// 填多边形 + 描边，画不出圆角。折叠条本来就是个矩形，用 Image
            /// 还能直接吃 `roundedSprite` 的九宫格，圆角不会随宽度拉伸变形。
            /// </summary>
            internal RectTransform CollapsedBar;
            internal Image CollapsedBarImage;

            /// <summary>折叠条常驻的那圈描边（饱和橙）。</summary>
            internal Image CollapsedBarEdge;

            /// <summary>折叠条选中时那圈亮边（子节点，叠在上面）。</summary>
            internal Image CollapsedBarOutline;
        }

        /// <summary>
        /// 上一次认的谱面路径。用来判断「换谱面了没有」—— 见 `EnsureBlockPlacements`。
        /// </summary>
        private string projectChartPath;

        /// <summary>
        /// 布局有没有**没写进工程**的改动。
        ///
        /// 只算布局（块的行号），不算谱面参数 —— 改透明度、改颜色那些属于
        /// 谱面本身，归游戏自己的保存管，不该混进这个提示里。
        /// </summary>
        private bool projectDirty;

        /// <summary>有没有未保存的布局改动（关工作台 / 切回只读时问它）。</summary>
        internal bool ProjectDirty
        {
            get { return projectDirty; }
        }

        /// <summary>
        /// 下一次 `EnsureBlockPlacements` **强制整张重排**，不许走"按事件搬旧位置"。
        ///
        /// 「重置时间轴排版」用它：那条路上谱面路径没有变，而判据是"按路径认
        /// 还是不是同一张谱"，光清 `projectRows` 判不出来 —— 会走重绑、
        /// 等于什么都没重置（实测症状：重置完位置原样不动）。
        /// </summary>
        private bool forcePlacementRebuild;

        /// <summary>
        /// 「重置时间轴排版」时要保持不动的模块成员：事件 → 当前行号。
        ///
        /// 用户 2026-12-11 的要求：**重置排版只重排不在任何模块里的事件，
        /// 模块整体不动**（框本来就不跟块走，成员行号也保持原样）。
        /// `AssignInitialRows` 会把这些行先占住，非成员块绕开它们装箱；
        /// 用完即清，只对一次重置生效。
        /// </summary>
        private Dictionary<LevelEvent, int> pendingFixedModuleRows;

        /// <summary>
        /// 上次**自动**排列时用的 BPM。
        ///
        /// 用来发现「排得太早、参数还没定下来」：打开谱面的头几帧里
        /// `levelData.bpm` 还是上一张谱的值，按它算出来的占位时长是错的
        /// （见 `EnsureBlockPlacements` 里那段说明）。只对**还没有工程**的谱面
        /// 生效 —— 有工程就说明位置是玩家的，一律不碰。
        /// </summary>
        private float autoArrangedBpm;

        /// <summary>自动排列跑过几次。用来抓"每帧重排把拖动冲掉"那类问题。</summary>
        private int placementArranges;

        /// <summary>
        /// 从工程文件加载位置表。**换谱面（或者第一次打开）时调一次。**
        /// 找不到工程就把 `projectRows` 清成 null —— 整张自动装箱，
        /// 这正是「只读模式打开一张没做过的谱」的正常路径。
        /// </summary>
        internal void LoadProjectRows(string chartPath)
        {
            projectRows = null;

            // **不管有没有工程，都要先把「认过的谱面」清掉。**
            //
            // 这里原来是"载入成功才清 placementsChart"，于是换到一张**没有工程**
            // 的新谱面时：两个 early return 之一直接出去、标记还留着旧的，
            // `EnsureBlockPlacements` 就以为"还是同一张谱"，走按事件重绑那条路 ——
            // 新谱的事件在旧表里一个都找不到，全被当成新事件逐个 `++maxRow`，
            // 行号一路涨到几百。表现就是**换谱之后事件全没了**（全排到下面去了）。
            placementsChart = null;

            // **换谱面必须先把模块清掉。**
            //
            // 上一张谱的模块是按它的块身份建的，挂到新谱上只会对不上。
            // 这一句要放在两个 early return **之前** —— 放在载入成功那条路上
            // 的话，换到一张没有工程的谱时旧模块会原样留着。
            ClearModuleViews();
            modules.Clear();
            selectedModule = null;
            selectedModules.Clear();
            // 换谱面了：上一张谱里删掉的事件不会再回来，别留着它们的引用。
            removedModuleMembers.Clear();
            // 上一张谱的重置锁也跟着作废 —— 新谱的模块还没加载。
            pendingFixedModuleRows = null;

            if (string.IsNullOrEmpty(chartPath))
            {
                return;
            }

            string path = EditorProjectFile.FindProjectFile(chartPath);
            EditorProjectFile.Project project;
            if (!EditorProjectFile.TryLoad(path, out project))
            {
                // **这张谱还没有工程 —— 首次打开，直接排一次干净的。**
                //
                // 位置是玩家的资产，但那要等**第一次存下来**之后才算数。没有工程
                // 的时候，手上这份位置表要么是空的、要么是上一次会话的残留，照搬
                // 毫无意义 —— 而"新谱一打开块就叠在一起、非得手动重置排版才好"
                // 就是从这儿来的。
                //
                // 这里**显式**置一次重排标记，不再指望 `sameChart` 恰好为 false
                // 那个副作用把流程带到初次排列上去：那是隐式的，中间任何一环
                // 变了都会悄悄失效。
                forcePlacementRebuild = true;
                return;
            }
            projectRows = project.Rows;
            LoadModulesFrom(project);
            Main.Logger.Log("[工程] 载入 " + project.Rows.Count + " 条位置记录、"
                + modules.Count + " 个模块：" + path);
        }

        /// <summary>
        /// 从工程对象里把模块搬进运行时状态。
        ///
        /// 换谱面时必须先清空 —— 否则上一张谱的模块会挂到新谱的块上。
        /// </summary>
        private void LoadModulesFrom(EditorProjectFile.Project project)
        {
            ClearModuleViews();
            modules.Clear();

            if (project == null || project.Modules == null)
            {
                moduleMembersDirty = true;
                return;
            }

            // 版本 2 及更早：`Members` 是旧模型的遗留，成员不可信 ——
            // 加载后按多边形圈选一次重建（见 `ClaimModuleMembersByGeometry`）。
            bool legacy = project.Version < EditorProjectFile.CurrentFormatVersion;

            for (int i = 0; i < project.Modules.Count; i++)
            {
                EditorProjectFile.ProjectModule source = project.Modules[i];
                if (source == null || source.PointsX == null || source.PointsY == null)
                {
                    continue;
                }
                int count = Mathf.Min(source.PointsX.Count, source.PointsY.Count);
                if (count < 3)
                {
                    // 少于三点围不成区域（`TryLoad` 已经筛过一遍，
                    // 这里再挡一道，防止运行时手动构造出来的坏数据）。
                    continue;
                }

                TimelineModule module = new TimelineModule
                {
                    Name = source.Name ?? string.Empty,
                    Collapsed = source.Collapsed,
                    NeedsLegacyClaim = legacy
                };
                for (int p = 0; p < count; p++)
                {
                    module.Points.Add(new Vector2(source.PointsX[p], source.PointsY[p]));
                }
                if (!legacy && source.MemberKeys != null)
                {
                    for (int k = 0; k < source.MemberKeys.Count; k++)
                    {
                        string key = source.MemberKeys[k];
                        if (!string.IsNullOrEmpty(key))
                        {
                            module.PendingMemberKeys.Add(key);
                        }
                    }
                }
                modules.Add(module);
            }
            // 模块表换了：下一次用到成员时统一解析（老文件按几何圈，新文件按键认）。
            moduleMembersDirty = true;
        }

        /// <summary>把运行时模块塞进工程对象，准备写盘。</summary>
        private void WriteModulesTo(EditorProjectFile.Project project)
        {
            if (project == null)
            {
                return;
            }
            // 待解析的成员键先认完，否则刚加载 / 刚撤销的模块会写出一张空成员表。
            EnsureModuleMembersReady();
            // 写盘这一刻把成员键刷成最新的（拖动 / 改参数之后键会变）。
            Dictionary<LevelEvent, string> currentKeys = BuildEventKeyMap();
            project.Modules = new List<EditorProjectFile.ProjectModule>(modules.Count);
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module == null || module.Points.Count < 3)
                {
                    continue;
                }
                EditorProjectFile.ProjectModule target = new EditorProjectFile.ProjectModule
                {
                    Name = module.Name ?? string.Empty,
                    Collapsed = module.Collapsed
                };
                for (int p = 0; p < module.Points.Count; p++)
                {
                    target.PointsX.Add(module.Points[p].x);
                    target.PointsY.Add(module.Points[p].y);
                }
                foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
                {
                    if (pair.Key == null)
                    {
                        continue;
                    }
                    string key;
                    if (!currentKeys.TryGetValue(pair.Key, out key) || string.IsNullOrEmpty(key))
                    {
                        key = pair.Value;
                    }
                    if (!string.IsNullOrEmpty(key))
                    {
                        target.MemberKeys.Add(key);
                    }
                }
                project.Modules.Add(target);
            }
        }

        // ------------------------------------------------------------ 铅笔工具

        /// <summary>
        /// 开关铅笔模式。
        ///
        /// 切换时把半成品清掉 —— 画到一半切走再切回来，留着几个孤零零的节点
        /// 只会让人困惑（"这些点哪来的"）。
        /// </summary>
        /// <summary>
        /// 铅笔开着就退出，返回 true 表示这一下 Esc 已经被吃掉了。
        ///
        /// 给 `EditorStudioOverlay` 的 Esc 链最前面用 —— 那个链的最后一支是
        /// 「关工作台」，铅笔不先吃掉的话，画到一半按 Esc 会连工作台一起关掉。
        /// </summary>
        internal bool CancelModulePencilIfActive()
        {
            if (!modulePencilActive)
            {
                return false;
            }
            SetModulePencilActive(false);
            return true;
        }

        private void ToggleModulePencil()
        {
            // 模块要存进 `.aesprj`，而工程只在编辑模式下才有 —— 只读时
            // 画出来的分组没地方落盘，等于白画。拦在这里并说一声。
            if (!modulePencilActive && !CanEditChart())
            {
                return;
            }
            SetModulePencilActive(!modulePencilActive);
        }

        private void SetModulePencilActive(bool active)
        {
            if (modulePencilActive == active)
            {
                return;
            }
            modulePencilActive = active;
            ClearPencilDraft();
            ApplyModulePencilIcon();

            if (active)
            {
                // 进铅笔就先把普通选中清掉：那时候左键已经不选块了，
                // 留着旧选中只会让参数栏显示一批"动不了"的东西。
                ClearAllSelection();
                selectedModule = null;
                selectedModules.Clear();
            }
        }

        /// <summary>
        /// 铅笔按钮：底色跟着开/关变，图标是运行时按矢量路径生成的那支笔。
        ///
        /// 图标以**白色**生成，这里只改 `Image.color` 上色 —— 换调色板时
        /// 不用重新生成贴图。
        /// </summary>
        private void ApplyModulePencilIcon()
        {
            if (moduleButton == null)
            {
                return;
            }
            Image background = moduleButton.targetGraphic as Image;
            if (background != null)
            {
                background.color = modulePencilActive ? Selected : ButtonNormal;
            }

            if (modulePencilImage == null)
            {
                // 第一次进来时把图标挂上去：居中、按比例缩放、不接射线。
                RectTransform host = moduleButton.GetComponent<RectTransform>();
                Image icon = CreateImage("ModulePencilIcon", host, 6f, 6f,
                    Mathf.Max(8f, host.sizeDelta.x - 12f),
                    Mathf.Max(8f, host.sizeDelta.y - 12f), Palette.TextSecondary);
                icon.preserveAspect = true;
                icon.raycastTarget = false;
                icon.sprite = UiTimelineModuleIcon.Get();
                modulePencilImage = icon;
            }

            modulePencilImage.color = modulePencilActive
                ? Palette.TextPrimary
                : Palette.TextSecondary;
            // 关着时压一点，开的时候满亮 —— 和旁边几颗模式按钮同一套明暗关系。
            modulePencilImage.color = modulePencilActive
                ? Palette.TextPrimary
                : new Color(Palette.TextSecondary.r, Palette.TextSecondary.g,
                    Palette.TextSecondary.b, 0.85f);
        }

        /// <summary>铅笔图标的那张 Image（生成一次就复用）。</summary>
        private Image modulePencilImage;

        /// <summary>
        /// 每帧让铅笔预览跟上鼠标：橡皮筋从最后一个节点连到光标。
        ///
        /// 没在时间轴上就不画橡皮筋（不传光标），但已落的点和折线照旧 ——
        /// 用户抬头看别处时不该整圈消失。
        /// </summary>
        private void TickPencilCursor()
        {
            EnsurePencilLayer();
            if (pencilLayer == null)
            {
                return;
            }
            // 视图层级要跟上：面板变宽变高之后，预览层还按旧尺寸建的。
            if (pencilLayer.sizeDelta.x < bodyWidth - 0.5f
                || pencilLayer.sizeDelta.y < bodyHeight - 0.5f)
            {
                pencilLayer.sizeDelta = new Vector2(
                    Mathf.Max(pencilLayer.sizeDelta.x, bodyWidth),
                    Mathf.Max(pencilLayer.sizeDelta.y, bodyHeight));
            }

            Vector2 cursor;
            bool valid = TryGetViewportPoint(Input.mousePosition, out cursor)
                && cursor.x >= 0f && cursor.y >= EffectiveRulerHeight
                && cursor.x <= bodyWidth;
            RedrawPencilDraft(valid ? (Vector2?)cursor : null);

            if (pencilPoints.Count > 0)
            {
                RebuildPencilNodes();
            }
        }

        /// <summary>丢掉正在进行的那一圈点。</summary>
        private void ClearPencilDraft()
        {
            pencilPoints.Clear();
            pencilDragIndex = -1;
            ClearPencilNodes();
            if (pencilGraphic != null)
            {
                pencilGraphic.BeginShapes();
                pencilGraphic.SubmitShapes();
            }
        }

        private void ClearPencilNodes()
        {
            for (int i = 0; i < pencilNodes.Count; i++)
            {
                if (pencilNodes[i] != null)
                {
                    Destroy(pencilNodes[i]);
                }
            }
            pencilNodes.Clear();
        }

        /// <summary>
        /// 把一个自由坐标**吸到格子上**。
        ///
        /// 用户反馈：自由落点画出来常常尖尖的、歪歪扭扭，很难看。改成逐格步进 ——
        /// X 吸到最近的格边界（走现成的 `SnapBlockTime`），Y 吸到最近的整行。
        /// 于是不管手怎么抖，落下来的点永远在格线上。
        /// </summary>
        /// <summary>
        /// 铅笔落点吸附：**横向按四分之一格、纵向按四分之一行**。
        ///
        /// 原来横向吸到整格边界（`SnapBlockTime`），画出来的框只能贴着格线走 ——
        /// 想框住半格里的东西就得把框画得特别大。用户要"一格能分四格步进"，
        /// 所以这里在相邻两格之间再插三个点。
        ///
        /// 纵向同理：行号是浮点，原来 `Round` 成整数，只能落在行边界上；
        /// 现在按 1/4 行取整。
        ///
        /// **只在铅笔这里细分**，块拖动 / 模块拖动的吸附不受影响 ——
        /// 那些是"把东西放在格子上"，本来就该整数；这里是"画一个框"，
        /// 边界位置没有必须落在格线上的理由。
        ///
        /// 吸附之后再走 `ConstrainPencilPoint` 做正交约束：吸附决定"落在哪条格线"，
        /// 约束决定"这条边横着走还是竖着走"。两步分开，各自职责清楚。
        /// </summary>
        private Vector2 SnapPencilPoint(Vector2 modulePoint)
        {
            float snappedTime = SnapPencilTime(modulePoint.x);
            float snappedRow = Mathf.Round(modulePoint.y * PencilRowSteps) / PencilRowSteps;
            return new Vector2(snappedTime, snappedRow);
        }

        /// <summary>格子细分度：一格分四格。</summary>
        private const int PencilCellSteps = 4;

        /// <summary>行的细分度：一行分四格。</summary>
        private const float PencilRowSteps = 4f;

        /// <summary>
        /// 把一个时间吸到**四分之一格**的边界上。
        ///
        /// 找前后相邻两格，在它们之间按 1/4 等分，取最近的那个分界点。
        /// 关掉吸附（`SnapDragEnabled == false`）时原样返回。
        /// </summary>
        private float SnapPencilTime(float time)
        {
            if (!SnapDragEnabled)
            {
                return Mathf.Max(0f, time);
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return Mathf.Max(0f, time);
            }

            List<scrFloor> floors = editor.floors;
            int index = LowerBoundFloors(floors, time);
            if (index <= 0)
            {
                return 0f;
            }
            if (index >= floors.Count)
            {
                return Convert.ToSingle(floors[floors.Count - 1].entryTime);
            }

            float before = Convert.ToSingle(floors[index - 1].entryTime);
            float after = Convert.ToSingle(floors[index].entryTime);
            // 在这两格之间按 1/4 等分，取最接近的那一条。
            return TimelineSnapping.QuarterCell(time, before, after, PencilCellSteps);
        }

        /// <summary>
        /// 铅笔的**正交约束**：模块只能由横平竖直的边围起来，不许出现斜线。
        ///
        /// 给定「上一个节点」和「这次想落的位置」，把候选点压到与上一个节点
        /// 同一条横线或同一条竖线上 —— 哪边像素距离大就归哪边。这样手一歪
        /// 也不会画出斜边，而连着点两下仍然能拐出阶梯。
        ///
        /// **比较的是像素距离，不是秒和行的数值。** 两边的单位根本不同
        /// （X 是秒、Y 是行号），直接比数值等于拿厘米比公斤。`ModulePointToLocal`
        /// 换到同一个屏幕坐标系里再比，结果才和眼睛看到的一致。
        ///
        /// 传进来的点**必须已经吸过格**：约束只是把其中一个坐标替换成锚点的
        /// 坐标，而锚点本身就在格线上，所以约束之后仍然落在格线上。
        /// </summary>
        private Vector2 ConstrainPencilPoint(Vector2 anchor, Vector2 point)
        {
            Vector2 anchorLocal = ModulePointToLocal(anchor);
            Vector2 pointLocal = ModulePointToLocal(point);
            if (Mathf.Abs(pointLocal.x - anchorLocal.x)
                >= Mathf.Abs(pointLocal.y - anchorLocal.y))
            {
                // 横向为主：只改 X，Y 拉回锚点那一行。
                return new Vector2(point.x, anchor.y);
            }
            // 竖直为主：只改 Y，X 拉回锚点那一列。
            return new Vector2(anchor.x, point.y);
        }

        /// <summary>
        /// 多边形闭合时，最后一条边（最后一点 → 第一点）也必须是横平竖直的。
        ///
        /// 用户逐点落下去时，每条边在落点那一刻就被约束过了，但**收口这条边
        /// 没有经历过任何一次约束** —— 它天然最容易是斜的。这里补一个拐点
        /// `(第一点.x, 最后一点.y)`：于是「最后一点 → 拐点」是横的、
        /// 「拐点 → 第一点」是竖的，两边都正交。
        ///
        /// 只在两个坐标都不相等时才补，避免多出一个和现有节点重合的点。
        /// </summary>
        private void ClosePencilOrthogonally()
        {
            if (pencilPoints.Count < 3)
            {
                return;
            }
            Vector2 first = pencilPoints[0];
            Vector2 last = pencilPoints[pencilPoints.Count - 1];
            const float tolerance = 1e-4f;
            if (Mathf.Abs(first.x - last.x) <= tolerance
                || Mathf.Abs(first.y - last.y) <= tolerance)
            {
                // 已经在同一条横线/竖线上，直接收口就是正交的。
                return;
            }
            pencilPoints.Add(new Vector2(first.x, last.y));
        }

        /// <summary>
        /// 铅笔模式下按下左键：拿到已有节点上就拖它，否则落一个新节点；
        /// 落在第一个节点附近则视为闭合、生成模块。
        /// </summary>
        private void HandlePencilPointerDown(Vector2 local)
        {
            // 先看有没有踩到已落的节点上（含第一个 —— 那是"闭合"）。
            for (int i = 0; i < pencilPoints.Count; i++)
            {
                Vector2 nodeLocal = ModulePointToLocal(pencilPoints[i]);
                if ((nodeLocal - local).sqrMagnitude
                    > PencilNodeGrabRadius * PencilNodeGrabRadius)
                {
                    continue;
                }

                if (i == 0 && pencilPoints.Count >= 3)
                {
                    // 点回第一个节点 = 闭合。至少三个点才围得出区域。
                    FinishModulePolygon();
                    return;
                }

                // 其它节点：开始拖它。
                pencilDragIndex = i;
                return;
            }

            // 空处：落一个新节点（先吸格，再按上一个节点做正交约束）。
            Vector2 candidate = SnapPencilPoint(LocalToModulePoint(local));
            if (pencilPoints.Count > 0)
            {
                candidate = ConstrainPencilPoint(
                    pencilPoints[pencilPoints.Count - 1], candidate);
            }
            pencilPoints.Add(candidate);
            RebuildPencilNodes();
            RedrawPencilDraft();
        }

        /// <summary>铅笔模式下拖动：正在拖节点就改它的位置，否则只更新预览线。</summary>
        private void HandlePencilPointerDrag(Vector2 local)
        {
            if (pencilDragIndex >= 0 && pencilDragIndex < pencilPoints.Count)
            {
                // 拖节点也吸格 —— 用户要的是"逐格步进"，不是"能拖到任意位置"。
                // 而且**拖哪条边就约束哪条边**：节点 i 有两个邻居（i-1 与 i+1），
                // 但正在改的是它和前一个节点之间那条边，所以锚点取 i-1。
                // 第 0 个节点没有前驱，原样跟随鼠标（它只影响收口那条边，
                // 而收口由 `ClosePencilOrthogonally` 补拐点）。
                Vector2 dragged = SnapPencilPoint(LocalToModulePoint(local));
                if (pencilDragIndex > 0)
                {
                    dragged = ConstrainPencilPoint(
                        pencilPoints[pencilDragIndex - 1], dragged);
                }
                pencilPoints[pencilDragIndex] = dragged;
                RebuildPencilNodes();
            }
            RedrawPencilDraft(local);
        }

        /// <summary>铅笔模式下松手：结束节点拖动。</summary>
        private void HandlePencilPointerUp()
        {
            pencilDragIndex = -1;
            RedrawPencilDraft();
        }

        /// <summary>
        /// 重画铅笔预览：已落的点连成折线，再加一条从最后一点到鼠标的橡皮筋。
        /// </summary>
        private void RedrawPencilDraft()
        {
            RedrawPencilDraft(null);
        }

        private void RedrawPencilDraft(Vector2? cursorLocal)
        {
            if (pencilGraphic == null || pencilLayer == null)
            {
                return;
            }

            pencilGraphic.BeginShapes();
            if (pencilPoints.Count >= 2)
            {
                moduleScratch.Clear();
                for (int i = 0; i < pencilPoints.Count; i++)
                {
                    moduleScratch.Add(ModulePointToLocal(pencilPoints[i]));
                }
                Color accent = Palette.Accent;
                Color stroke = new Color(accent.r, accent.g, accent.b, 0.9f);
                // 用"描边宽、填充近乎没有"来表达"这还不是模块"。
                Color fill = new Color(accent.r, accent.g, accent.b, 0.04f);
                pencilGraphic.AddShape(moduleScratch, fill, stroke, 2f);
            }

            // 橡皮筋：从最后一个节点到鼠标（也吸格，再正交约束 ——
            // 让人看见下一步真的会落在哪条横线/竖线上，而不是一条斜线）。
            if (cursorLocal.HasValue && pencilPoints.Count > 0)
            {
                Vector2 from = ModulePointToLocal(pencilPoints[pencilPoints.Count - 1]);
                Vector2 snapped = SnapPencilPoint(LocalToModulePoint(cursorLocal.Value));
                snapped = ConstrainPencilPoint(
                    pencilPoints[pencilPoints.Count - 1], snapped);
                Vector2 to = ModulePointToLocal(snapped);
                if ((to - from).sqrMagnitude > 4f)
                {
                    moduleScratch.Clear();
                    // 一条细长四边形（宽 2）—— 复用同一个 Graphic，不再建 Image。
                    Vector2 delta = to - from;
                    float length = delta.magnitude;
                    Vector2 normal = new Vector2(-delta.y, delta.x) / length * 1f;
                    moduleScratch.Add(from - normal);
                    moduleScratch.Add(from + normal);
                    moduleScratch.Add(to + normal);
                    moduleScratch.Add(to - normal);
                    Color accent = Palette.Accent;
                    Color dashed = new Color(accent.r, accent.g, accent.b, 0.4f);
                    pencilGraphic.AddShape(moduleScratch, dashed, dashed, 1f);
                }
            }

            pencilGraphic.SubmitShapes();
        }

        /// <summary>每个节点画一个小圆点，好让人看清落点在哪。</summary>
        private void RebuildPencilNodes()
        {
            EnsurePencilLayer();
            while (pencilNodes.Count < pencilPoints.Count)
            {
                RectTransform dot = CreateRect("PencilNode" + pencilNodes.Count,
                    pencilLayer, 0f, 0f, 10f, 10f);
                Image image = dot.gameObject.AddComponent<Image>();
                image.color = Palette.Accent;
                image.raycastTarget = false;
                pencilNodes.Add(dot.gameObject);
            }
            while (pencilNodes.Count > pencilPoints.Count)
            {
                int last = pencilNodes.Count - 1;
                if (pencilNodes[last] != null)
                {
                    Destroy(pencilNodes[last]);
                }
                pencilNodes.RemoveAt(last);
            }

            for (int i = 0; i < pencilPoints.Count; i++)
            {
                Vector2 local = ModulePointToLocal(pencilPoints[i]);
                SetTopLeft(pencilNodes[i].GetComponent<RectTransform>(),
                    local.x - 5f, local.y - 5f, 10f, 10f);
            }
        }

        private void EnsurePencilLayer()
        {
            if (pencilLayer != null || viewport == null)
            {
                return;
            }
            pencilLayer = CreateRect("PencilLayer", viewport, 0f, 0f, bodyWidth, bodyHeight);
            pencilGraphic = pencilLayer.gameObject.AddComponent<ModulePolygonGraphic>();
            pencilGraphic.raycastTarget = false;
            pencilLayer.SetAsLastSibling();
        }

        /// <summary>
        /// 闭合了：把这一圈点变成一个模块。
        ///
        /// **圈完一次性固化成员** —— 判据是「块矩形四角都在圈内」
        /// （`BlockFullyInModule`）。之后归属不再跟几何走。
        /// </summary>
        private void FinishModulePolygon()
        {
            // **先把收口那条边也变正交**（补一个拐点），再判够不够三个点 ——
            // 有些"两个点 + 收口"的圈补完拐点就够数了。
            ClosePencilOrthogonally();

            if (pencilPoints.Count < 3)
            {
                ClearPencilDraft();
                return;
            }

            // 画之前的模块表 —— 这次操作要能整条撤回去。
            List<EditorCommandHistory.ModuleSnapshot> moduleSnapshotBefore =
                CaptureModuleSnapshot();

            // **原样保留多边形**（和 PS 钢笔一样），只是每个点都已经吸到格上 ——
            // 所以边框该直的直、该拐的拐，只是不会再有歪歪扭扭的小尖角。
            TimelineModule module = new TimelineModule
            {
                Name = string.Empty,
                Collapsed = false
            };
            for (int i = 0; i < pencilPoints.Count; i++)
            {
                module.Points.Add(pencilPoints[i]);
            }

            // **压扁到零面积就没法用了，撑开一点。**
            //
            // 点都吸到整行之后，横向画一圈（或者只在一行里点）会让全部顶点的
            // Y 变成同一个整数 —— 多边形退化成一条线，`PointInPolygon` 判不进
            // 任何块，模块就是空的（表现：拖不动，因为没成员可拖）。
            // 这里给纵向兜一个最小值：至少一行高。
            ExpandDegenerateModule(module);

            modules.Add(module);

            // **画圈是唯一按几何认领成员的入口。**
            //
            // 圈完就固化成引用集合；之后缩放怎么变、块怎么拖，归属都不再动
            // （拖动整组时框和成员一起平移）。这条替代了原来"每帧按几何重建"，
            // 成员不会再因为块矩形宽度随缩放变化而漂进漂出。
            EnsureBlockPlacements();
            ClaimModuleMembersByGeometry(module);

            ClearPencilDraft();
            selectedModule = module;

            // 画完自动退回选择模式 —— 用户要的是"画一个"，不是"一直画"。
            SetModulePencilActive(false);

            // **画圈本身要能撤销。** 成员表也跟着一起记 —— 撤销之后
            // 再重做，圈和它认下的块必须是同一份状态。
            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "新建模块",
                moduleSnapshotBefore, CaptureModuleSnapshot());
        }

        // ------------------------------------------------------------ 模块交互

        /// <summary>
        /// 画布局部坐标落在哪个模块上。后画的优先（和成员判定的「后画的赢」一致）。
        ///
        /// 折叠的模块用矩形判（它就是一条横条），展开的用多边形判。
        /// </summary>
        private TimelineModule ModuleAtLocal(Vector2 local)
        {
            for (int i = modules.Count - 1; i >= 0; i--)
            {
                TimelineModule module = modules[i];
                if (module == null || module.Points.Count < 3)
                {
                    continue;
                }

                if (module.Collapsed)
                {
                    if (!module.ScreenBoundsValid)
                    {
                        continue;
                    }
                    if (module.ScreenBounds.Contains(local))
                    {
                        return module;
                    }
                    continue;
                }

                // 展开：把局部点换回模块坐标再问多边形。
                //
                // **用严格版。** `PointInPolygon` 的边界容差是 0.5，而这里的
                // 坐标单位是「秒」和「行」—— 0.5 秒是半个大格子、0.5 行是半行。
                // 拿它判"点没点在框里"，点在框外半秒的地方也算命中，
                // 用户看到的就是「点模块外围附近居然能选中模块」。
                //
                // `PointStrictlyInPolygon` 的容差是 1e-4，只把"正好压在边上"
                // 算在内（沿边画框时确实会点在线上）。
                Vector2 modulePoint = LocalToModulePoint(local);
                if (PointStrictlyInPolygon(module.Points, modulePoint))
                {
                    return module;
                }
            }
            return null;
        }

        /// <summary>
        /// 按成员表把每个成员块的原值收进 `moduleDragOrigins`。
        ///
        /// 成员表必须先是最新的 —— 调用方负责调 `EnsureModuleMembersReady`。
        /// </summary>
        private void CollectModuleDragOrigins(TimelineModule module)
        {
            moduleDragOrigins.Clear();
            if (module == null)
            {
                return;
            }
            EnsureModuleMembersReady();
            foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
            {
                if (pair.Key == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(pair.Key);
                if (placement == null || placement.Item == null)
                {
                    continue;
                }
                moduleDragOrigins.Add(CaptureDragOrigin(placement.Item));
            }
        }

        /// <summary>开始拖一个模块：记下每个成员的原始状态，以及多边形的原样。</summary>
        private void BeginModuleDrag(TimelineModule module, Vector2 local)
        {
            // 用户手动拖模块 = 明确的行号意图，重置排版留下的"锁"作废。
            pendingFixedModuleRows = null;
            draggingModule = module;
            selectedModule = module;
            moduleDragStart = local;
            moduleDragMoved = false;

            moduleDragOrigins.Clear();
            moduleDragPolygonOrigin.Clear();
            for (int i = 0; i < module.Points.Count; i++)
            {
                moduleDragPolygonOrigin.Add(module.Points[i]);
            }
            moduleDragSnapshotBefore = CaptureModuleSnapshot();

            // 成员的原值走现成的 `CaptureDragOrigin` —— 撤销记录要用它。
            EnsureBlockPlacements();

            // **先让成员表是最新的，再照它收原值。**
            //
            // 成员是显式引用集合，这里只需要把加载 / 撤销留下的待解析键认完；
            // 拖动本身不改成员。
            EnsureModuleMembersReady();
            CollectModuleDragOrigins(module);

            // **描边和重叠判定按这份名单认人。**
            //
            // 和单块拖动共用 `dragMembers` —— 块绘制那边只认这一个集合，
            // 不填的话拖模块时一块红边都不显示，松手作废也没有任何提示。
            dragMembers.Clear();
            for (int i = 0; i < moduleDragOrigins.Count; i++)
            {
                TimelineItem member = moduleDragOrigins[i].Item;
                if (member != null && member.Event != null)
                {
                    dragMembers.Add(member.Event);
                }
            }

            // 锚点表在拖动开始时建一次，和单块拖动同一套（见 `BuildSnapAnchors`
            // 的注释：拖动期间每帧重建等于让锚点跟着自己跑）。
            BuildSnapAnchors(dragMembers);

            // 选中这一组，参数栏就能像多选一样统一改。
            ApplyModuleSelection(module);

            // 拖不动时先看这一行：成员为 0 就说明是"圈里没块"，
            // 而不是拖动逻辑坏了。
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[ModuleDrag] begin 模块=" + DisplayNameOf(module)
                    + " 成员=" + module.Members.Count
                    + " 抓到原值=" + moduleDragOrigins.Count
                    + " 顶点=" + module.Points.Count
                    + " local=" + local.ToString("0.0"));
            }
        }

        /// <summary>拖动中：按位移改成员的时间/行号和模块多边形。</summary>
        private void DragModule(Vector2 local)
        {
            if (draggingModule == null)
            {
                return;
            }

            Vector2 delta = local - moduleDragStart;
            if (!moduleDragMoved
                && delta.sqrMagnitude <= ModuleDragThreshold * ModuleDragThreshold)
            {
                return;
            }
            moduleDragMoved = true;

            float speed = EffectivePixelsPerSecond;

            // **横向吸附格子。**
            //
            // 参考点取模块多边形的**左边界**：拖到哪儿，左边界就吸到最近的那条
            // 格线。`SnapBlockTime` 找的正是格边界（和块拖动的吸附是同一套），
            // 所以框对齐之后，一眼就能看出它压住了哪几格。
            //
            // 行号那边本来就用 `RoundToInt`，天然是整行。
            // **块起止点锚点优先于格线**，和单块拖动同一套规则：框的左右边界
            // 各试一次锚点，取吸得更近的那个；都没吸中才回落格线。
            // 喂进去的必须是**原始时间**（吸过格线再找锚点等于白找）。
            float rawTimeDelta = delta.x / speed;
            float timeDelta = rawTimeDelta;
            float moduleMinX = float.MaxValue;
            float moduleMaxX = float.MinValue;
            for (int i = 0; i < moduleDragPolygonOrigin.Count; i++)
            {
                float px = moduleDragPolygonOrigin[i].x;
                moduleMinX = Mathf.Min(moduleMinX, px);
                moduleMaxX = Mathf.Max(moduleMaxX, px);
            }
            if (moduleMinX != float.MaxValue)
            {
                // **和单块拖动同一条规矩：锚点和格线比距离，谁近用谁**
                // （见 `SnapBlockMoveTime`）。这里把三个候选都换算成「整组该横移
                // 多少秒」，选离 `rawTimeDelta` 最近的那个：
                //   · 左边界贴最近的块起止点
                //   · 右边界贴最近的块起止点
                //   · 左边界贴最近的格线
                snapAnchorHit = float.NaN;
                float plainShift = SnapBlockTime(moduleMinX + rawTimeDelta) - moduleMinX;
                float bestShift = plainShift;
                float bestDelta = Mathf.Abs(plainShift - rawTimeDelta);
                float bestHit = float.NaN;
                if (SnapDragEnabled)
                {
                    // 左边界对齐「别人从哪开始」，右边界对齐「别人在哪结束」。
                    float snapped;
                    if (TrySnapToAnchor(moduleMinX + rawTimeDelta, out snapped))
                    {
                        float shift = snapped - moduleMinX;
                        float candidate = Mathf.Abs(shift - rawTimeDelta);
                        if (candidate < bestDelta)
                        {
                            bestHit = snapped;
                            bestShift = shift;
                            bestDelta = candidate;
                        }
                    }
                    if (moduleMaxX != float.MinValue
                        && TrySnapToAnchor(moduleMaxX + rawTimeDelta, out snapped))
                    {
                        float shift = snapped - moduleMaxX;
                        float candidate = Mathf.Abs(shift - rawTimeDelta);
                        if (candidate < bestDelta)
                        {
                            bestHit = snapped;
                            bestShift = shift;
                            bestDelta = candidate;
                        }
                    }
                    // 两次 `TrySnapToAnchor` 都会顺手写 `snapAnchorHit`，互相覆盖，
                    // 所以按最终选中的那个统一重写一遍（同 `SnapBlockMoveTime`）。
                    snapAnchorHit = bestHit;
                }
                timeDelta = bestShift;
            }

            int rowDelta = Mathf.RoundToInt(delta.y / Mathf.Max(1f, BlockStridePixels));

            // **多边形跟着一起挪** —— 框和成员是同一组，拖动时一起平移。
            // （成员集合是显式引用，不会因为框的位置变化而改变归属。）
            for (int i = 0; i < draggingModule.Points.Count; i++)
            {
                draggingModule.Points[i] = moduleDragPolygonOrigin[i]
                    + new Vector2(timeDelta, rowDelta);
            }

            // 成员块：时间按位移、行号按取整后的行差。只改预览值，
            // 真正的提交在松手时一次做完（那样才是一条撤销记录）。
            for (int i = 0; i < moduleDragOrigins.Count; i++)
            {
                DragOrigin origin = moduleDragOrigins[i];
                if (origin.Item == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(origin.Item.Event);
                if (placement == null)
                {
                    continue;
                }
                placement.Time = origin.Start + timeDelta;
                placement.Row = Mathf.Max(0, origin.Row + rowDelta);
                origin.Item.StartTime = placement.Time;
                origin.Item.DisplayRow = placement.Row;
            }

            // **块要真的跟手。**
            //
            // 上面改的是 `placement.Time / Row`，而绘制的两条早退
            // （`CollectBlocks` 的指纹、`UpdateBlocks` 的视图快照）看的都不是
            // 这两个字段 —— 不置脏的话拖框时块纹丝不动，松手才跳到新位置。
            // 只改块的预览位置，行表（行号归属）不动。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 松手：把成员的新位置**提交进谱面**，整批记成一条撤销记录。
        ///
        /// 没拖动过（只是点了一下）就什么都不提交 —— 点选不该产生撤销记录。
        /// </summary>
        private void EndModuleDrag()
        {
            TimelineModule module = draggingModule;
            draggingModule = null;
            // 锚点表在这条路上有多个提前 return（空框、没拖动、重叠作废…），
            // 逐个补 ClearSnapAnchors() 迟早漏一个。松手之后到提交之间不再需要
            // 锚点（提交用的是已经抓下来的 finalStarts），所以在入口一次清掉。
            ClearSnapAnchors();

            if (module == null)
            {
                moduleDragOrigins.Clear();
                moduleDragPolygonOrigin.Clear();
                moduleDragSnapshotBefore = null;
                return;
            }

            // **空模块也要能拖。**
            //
            // 框本身是个能摆放的物件 —— 里面一个块都没有，也不该被钉死在原地。
            // **拖框不会顺手认领块**：成员只在画圈和右键「加入组」时变，
            // 否则又退回"几何决定归属"那套。
            if (moduleDragOrigins.Count == 0)
            {
                bool polygonMoved = moduleDragMoved;
                moduleDragOrigins.Clear();
                moduleDragPolygonOrigin.Clear();
                if (polygonMoved)
                {
                    projectDirty = true;
                    // 空框这次只挪了框本身（模块框每帧按多边形现画，
                    // 块和行表都没动，所以不置任何脏标记）—— 撤销就是把它放回去。
                    EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "拖动模块",
                        moduleDragSnapshotBefore, CaptureModuleSnapshot());
                }
                moduleDragSnapshotBefore = null;
                dragMembers.Clear();
                return;
            }

            if (!moduleDragMoved)
            {
                moduleDragOrigins.Clear();
                moduleDragPolygonOrigin.Clear();
                moduleDragSnapshotBefore = null;
                dragMembers.Clear();
                return;
            }

            // **松手前查重叠，和多选拖动同一套规则。**
            //
            // 只要有一块和别的块在像素上叠了，整批作废 —— 不然松手之后
            // 两块挤在同一行，谁也看不清谁压着谁，撤销还会像"跳错地方"。
            // 拖动过程中那些块会描红边（见 `UpdateBlocks` 里的 `dragMember`），
            // 红边就是"松手会作废"的提示。
            if (RevertDragIfOverlapping(moduleDragOrigins))
            {
                // 框也要退回原位：块已经退回去了，框留在新位置就对不上。
                for (int i = 0; i < module.Points.Count
                    && i < moduleDragPolygonOrigin.Count; i++)
                {
                    module.Points[i] = moduleDragPolygonOrigin[i];
                }
                moduleDragPolygonOrigin.Clear();
                moduleDragSnapshotBefore = null;
                dragMembers.Clear();
                projectDirty = true;
                // 块已经退回原位：`RevertDragIfOverlapping` 里 `blocksDirtyVersion++`
                // 会让下一帧重绑，这里不用再置。
                return;
            }

            scnEditor editor = scnEditor.instance;
            if (editor != null && editor.floors != null && editor.floors.Count > 0)
            {
                // 先把每个成员**最终**的时间抓下来，再把 item 还原成原值 ——
                // `CommitBlockDrag` 要用真实的 old 值判断有没有真的改动。
                List<float> finalStarts = new List<float>(moduleDragOrigins.Count);
                for (int i = 0; i < moduleDragOrigins.Count; i++)
                {
                    TimelineItem target = moduleDragOrigins[i].Item;
                    finalStarts.Add(target == null ? 0f : target.StartTime);
                }
                List<float> restoreStarts = new List<float>(moduleDragOrigins.Count);
                for (int i = 0; i < moduleDragOrigins.Count; i++)
                {
                    restoreStarts.Add(moduleDragOrigins[i].Item == null
                        ? 0f : moduleDragOrigins[i].Item.StartTime);
                }
                for (int i = 0; i < moduleDragOrigins.Count; i++)
                {
                    TimelineItem target = moduleDragOrigins[i].Item;
                    if (target != null)
                    {
                        target.StartTime = moduleDragOrigins[i].Start;
                        target.Duration = moduleDragOrigins[i].StartDuration;
                    }
                }

                // 整批一条撤销记录。
                EditorCommandHistory.BeginBatch(
                    "拖动模块 " + Mathf.Max(1, moduleDragOrigins.Count) + " 个事件");
                try
                {
                    for (int i = 0; i < moduleDragOrigins.Count; i++)
                    {
                        DragOrigin origin = moduleDragOrigins[i];
                        TimelineItem item = origin.Item;
                        if (item == null || item.Event == null)
                        {
                            continue;
                        }
                        float deltaSeconds = finalStarts[i] - origin.Start;
                        // **时间只改 angleOffset、不动 floor。**
                        //
                        // 模块拖动是"整组平移"，不是"拖到某一格上"。改 floor 会
                        // 让同一个模块里的块各自吸附到不同格，相对关系就散了。
                        // 跟随者那条路（CommitFollowerDrag）本来就是干这个的。
                        if (Mathf.Abs(deltaSeconds) > 0.0001f)
                        {
                            CommitFollowerDrag(editor, origin, deltaSeconds);
                        }
                    }

                    // 行号也记进同一批：一次 Ctrl+Z 把横竖一起退回。
                    RecordModuleRowMove(editor);

                    // **框的位移也进同一批。** 块那边有 `CommitFollowerDrag` /
                    // `RecordModuleRowMove` 记着，但模块多边形是工作台自己的数据，
                    // 不记的话撤销只把块退回去、框还留在新位置 —— 用户报的
                    // "能撤回事件块，框撤不回来"就是这个。
                    EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "拖动模块",
                        moduleDragSnapshotBefore, CaptureModuleSnapshot());
                }
                finally
                {
                    EditorCommandHistory.EndBatch();
                }
            }

            moduleDragOrigins.Clear();
            moduleDragPolygonOrigin.Clear();
            moduleDragSnapshotBefore = null;
            dragMembers.Clear();

            // **不要在这里重算成员。**
            //
            // 拖模块时多边形和块是**同一个位移**，成员集合本来就不该变。
            // 以前每帧按几何重算，松手这一帧重算很危险：`RecordModuleRowMove`
            // 只记撤销、不落盘，下一次 `EnsureBlockPlacements` 有可能把行号复位；
            // 只要块的纵坐标差一点点落在圈外，重算就会把成员**清空** ——
            // 于是第二次拖动时 `moduleDragOrigins` 是空的、整个拖动直接失效。
            // 实测就是这个现象："第一次能拖，第二次拖不动"。
            //
            // 现在成员是显式引用集合，拖动根本碰不到它，这个坑从结构上消失了。
            // 块的起点时间已由 `CommitFollowerDrag` 写进谱面：数据指纹一变，
            // `RefreshData` 就会置 `layoutDirty` 重建行表；块的显示位置在拖动中
            // 已经是最终值，这里不需要额外的视觉脏标记。
            projectDirty = true;
        }

        /// <summary>把模块各成员的新行号记进撤销栈（和拖行号同一条路）。</summary>
        private void RecordModuleRowMove(scnEditor editor)
        {
            if (editor == null || moduleDragOrigins.Count == 0)
            {
                return;
            }
            List<LevelEvent> targets = new List<LevelEvent>(moduleDragOrigins.Count);
            List<int> oldRows = new List<int>(moduleDragOrigins.Count);
            List<int> newRows = new List<int>(moduleDragOrigins.Count);
            for (int i = 0; i < moduleDragOrigins.Count; i++)
            {
                DragOrigin origin = moduleDragOrigins[i];
                if (origin.Item == null || origin.Item.Event == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(origin.Item.Event);
                if (placement == null || placement.Row == origin.Row)
                {
                    continue;
                }
                targets.Add(origin.Item.Event);
                oldRows.Add(origin.Row);
                newRows.Add(placement.Row);
            }
            if (targets.Count == 0)
            {
                return;
            }
            EditorCommandHistory.RecordBlockRows(ApplyBlockRows,
                targets.ToArray(), oldRows.ToArray(), newRows.ToArray());
        }

        /// <summary>把某个模块的成员并进多选集，参数栏就能统一改。</summary>
        private void ApplyModuleSelection(TimelineModule module)
        {
            multiSelection.Clear();
            if (module == null)
            {
                return;
            }
            EnsureModuleMembersReady();
            foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
            {
                if (pair.Key != null)
                {
                    multiSelection.Add(pair.Key);
                }
            }
        }

        /// <summary>
        /// 删掉选中的模块 —— **只删分组，不动里面的块**。
        ///
        /// 删完之后那些块**保持选中**：用户要的是"把这一层框去掉，
        /// 但这批事件我还想接着操作"，所以选中集必须留着。
        /// </summary>
        private void DeleteSelectedModule()
        {
            TimelineModule module = selectedModule;
            if (module == null)
            {
                return;
            }

            // 删之前的模块表 —— 这一步要能撤回去。
            List<EditorCommandHistory.ModuleSnapshot> moduleSnapshotBefore =
                CaptureModuleSnapshot();

            // 先按成员表把对应的事件收进多选集 —— 删模块之前收，
            // 因为删完 Members 就没了。
            EnsureModuleMembersReady();
            multiSelection.Clear();
            foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
            {
                if (pair.Key != null)
                {
                    multiSelection.Add(pair.Key);
                }
            }

            if (module.CollapsedLabel != null)
            {
                Destroy(module.CollapsedLabel);
                module.CollapsedLabel = null;
                module.CollapsedText = null;
            }
            modules.Remove(module);
            selectedModule = null;
            selectedModules.Clear();

            projectDirty = true;
            // 模块没了，行表要重建（它原来藏起来的块要重新参与装箱）。
            layoutDirty = true;
            // 同时这些块要重新画出来（同 `ToggleModuleCollapsed`）。
            MarkBlocksDirty();

            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "删除模块",
                moduleSnapshotBefore, CaptureModuleSnapshot());
        }

        /// <summary>模块重命名用的内联输入框。null = 没在改。</summary>
        private TMP_InputField moduleRenameField;
        private TimelineModule moduleRenameTarget;

        /// <summary>
        /// 就地改名：在模块条/多边形上盖一个输入框。
        ///
        /// 回车提交、Esc 取消、点别处也算提交（和搜索框同一种手感）。
        /// 位置取模块的屏幕包围盒，所以展开和折叠两种形态都能用。
        /// </summary>
        private void BeginModuleRename(TimelineModule module)
        {
            if (module == null)
            {
                return;
            }
            EndModuleRename(true);

            if (!module.ScreenBoundsValid)
            {
                return;
            }

            moduleRenameTarget = module;

            Rect bounds = module.ScreenBounds;
            float width = Mathf.Clamp(bounds.width, 120f, 320f);
            float height = Mathf.Max(24f, Mathf.Min(BlockStridePixels, 30f));
            float x = bounds.xMin;
            float y = bounds.yMin;

            RectTransform host = CreateRect("ModuleRename", viewport, x, y, width, height);
            Image background = host.gameObject.AddComponent<Image>();
            background.color = Palette.FieldWell;
            background.raycastTarget = true;

            TextMeshProUGUI text = CreateStretchedInputText("Text", host, 8f,
                DisplayNameOf(module), 12.5f, Palette.TextPrimary);
            TextMeshProUGUI placeholder = CreateStretchedInputText("Placeholder", host, 8f,
                "模块名", 12.5f, Palette.TextMuted);

            TMP_InputField field = host.gameObject.AddComponent<TMP_InputField>();
            field.targetGraphic = background;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.contentType = TMP_InputField.ContentType.Standard;
            field.characterLimit = 40;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.richText = false;
            field.customCaretColor = true;
            field.caretColor = new Color(0.96f, 0.96f, 0.96f, 1f);
            field.caretWidth = 2;
            field.caretBlinkRate = 0.85f;
            field.textViewport = host;
            field.textComponent = text;
            field.placeholder = placeholder;
            field.restoreOriginalTextOnEscape = false;
            field.text = DisplayNameOf(module);
            field.onSubmit.AddListener(delegate(string value) { EndModuleRename(true); });
            field.onEndEdit.AddListener(delegate(string value) { EndModuleRename(true); });

            // 点别处提交：输入框自己会触发 onEndEdit，这里不用额外挂。
            field.ActivateInputField();
            field.Select();
            moduleRenameField = field;
        }

        /// <summary>结束改名。`commit` 为假表示放弃（Esc）。</summary>
        private void EndModuleRename(bool commit)
        {
            TMP_InputField field = moduleRenameField;
            TimelineModule module = moduleRenameTarget;
            moduleRenameField = null;
            moduleRenameTarget = null;

            if (field == null)
            {
                return;
            }

            string value = field.text == null ? string.Empty : field.text.Trim();
            if (field.gameObject != null)
            {
                Destroy(field.gameObject);
            }

            if (commit && module != null)
            {
                // 名字和默认的「模块 N」一样就当没自定义，保持默认更省心。
                if (string.Equals(value, "模块 " + (modules.IndexOf(module) + 1),
                        StringComparison.Ordinal))
                {
                    value = string.Empty;
                }
                List<EditorCommandHistory.ModuleSnapshot> moduleSnapshotBefore =
                    CaptureModuleSnapshot();
                RenameModule(module, value);
                EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "重命名模块",
                    moduleSnapshotBefore, CaptureModuleSnapshot());
            }
        }

        /// <summary>折叠 / 展开一个模块。</summary>
        private void ToggleModuleCollapsed(TimelineModule module)
        {
            if (module == null)
            {
                return;
            }
            List<EditorCommandHistory.ModuleSnapshot> moduleSnapshotBefore =
                CaptureModuleSnapshot();

            bool expanding = module.Collapsed;
            module.Collapsed = !module.Collapsed;
            if (!module.Collapsed)
            {
                if (module.CollapsedLabel != null)
                {
                    Destroy(module.CollapsedLabel);
                    module.CollapsedLabel = null;
                    module.CollapsedText = null;
                }
                HideCollapsedBar(module);
            }
            projectDirty = true;
            // **折叠 / 展开改的是"哪些块画不画"**：行表要重排（参与装箱的集合变了）。
            layoutDirty = true;
            // **同时必须让块重新收集一遍。**
            //
            // `CollectBlocks` 只在数据指纹 / 脏版本变化时才真跑；不置脏的话，
            // 折叠时藏起来的块在展开后仍然不画 —— 用户看到的就是
            // 「展开后下面的事件不见了」。
            MarkBlocksDirty();

            EditorCommandHistory.BeginBatch(expanding ? "展开模块" : "折叠模块");
            try
            {
                // **展开之后，模块框盖住的那些"外人"块要让路。**
                //
                // 模块展开会占住一整片区域；本来在那片区域里的、不属于这个模块的
                // 事件块就压在框底下了 —— 既看不清，也不好点。用户要的是
                // 「展开时只要有事件被遮挡，就把它们挪到下面合适的格子」。
                if (expanding)
                {
                    PushOutOverlappingBlocks(module);
                }

                EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot,
                    expanding ? "展开模块" : "折叠模块",
                    moduleSnapshotBefore, CaptureModuleSnapshot());
            }
            finally
            {
                EditorCommandHistory.EndBatch();
            }
        }

        /// <summary>
        /// 把模块框范围里、**不属于这个模块**的事件块挪到模块下方去。
        ///
        /// 触发时机：展开模块时（折叠时看不见内容，不需要让路）。
        ///
        /// 挪的依据是**行**：块和模块框在行方向上有交叠、在时间上也有交叠，
        /// 就算"被遮挡"。目标行从模块底行下面开始，往下找**第一个放得下**的行
        /// （那一行在这个时间区间上没有别的块）。
        ///
        /// 移动会记进撤销栈，和"展开模块"合成一步。
        /// </summary>
        private void PushOutOverlappingBlocks(TimelineModule module)
        {
            if (module == null || module.Points.Count < 3)
            {
                return;
            }
            EnsureBlockPlacements();

            // 成员是显式集合，这里只需把待解析的键认完 —— 下面靠它分"自己人 / 外人"。
            EnsureModuleMembersReady();

            float minRow = float.MaxValue, maxRow = float.MinValue;
            float minTime = float.MaxValue, maxTime = float.MinValue;
            for (int i = 0; i < module.Points.Count; i++)
            {
                Vector2 point = module.Points[i];
                minRow = Mathf.Min(minRow, point.y);
                maxRow = Mathf.Max(maxRow, point.y);
                minTime = Mathf.Min(minTime, point.x);
                maxTime = Mathf.Max(maxTime, point.x);
            }
            if (minRow == float.MaxValue)
            {
                return;
            }

            int firstRow = Mathf.FloorToInt(minRow);
            int lastRow = Mathf.CeilToInt(maxRow) - 1;
            if (lastRow < firstRow)
            {
                lastRow = firstRow;
            }


            List<LevelEvent> targets = new List<LevelEvent>();
            List<int> oldRows = new List<int>();
            List<int> newRows = new List<int>();

            // **候选 = 框里的所有块，成员也算。**
            //
            // 原来把成员整个跳过 —— 那是按"成员本来就在框里，不用管"想的。
            // 实测不成立：同一格上的几个事件（同类型、同时刻）会被排到**同一行**，
            // 画出来完全重合，谁后画谁在上面。用户看到的就是
            // 「模块里最下面那个块被另一个块替换了」。
            //
            // 所以遮挡要在全体之间解决，不分成員/外人。
            // 「画出来的宽度」参与判定：零时长块也占 `BlockMinWidth`，
            // 用原始时长比会把紧贴框沿的重叠漏掉。
            float minVisibleSeconds = BlockMinWidth / Mathf.Max(1f, pixelsPerSecond);
            List<BlockPlacement> candidates = new List<BlockPlacement>();
            HashSet<BlockPlacement> movable = new HashSet<BlockPlacement>();
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null
                    || placement.Item.Event == null)
                {
                    continue;
                }
                if (placement.Row < firstRow || placement.Row > lastRow)
                {
                    continue;
                }
                float left = placement.Time;
                float right = placement.Time + Mathf.Max(minVisibleSeconds,
                    Mathf.Max(0f, placement.Item.Duration));
                if (right < minTime || left > maxTime)
                {
                    continue;
                }
                candidates.Add(placement);
                movable.Add(placement);
            }

            // **成员优先。** 它们本来就该待在框里，让外人给它们让路；
            // 成员之间撞了，才按行号/时间决定谁往下挪。
            candidates.Sort(delegate(BlockPlacement a, BlockPlacement b)
            {
                bool aMember = IsModuleMember(module, a);
                bool bMember = IsModuleMember(module, b);
                if (aMember != bMember)
                {
                    return aMember ? -1 : 1;
                }
                if (a.Row != b.Row)
                {
                    return a.Row.CompareTo(b.Row);
                }
                return a.Time.CompareTo(b.Time);
            });

            HashSet<BlockPlacement> settled = new HashSet<BlockPlacement>();
            for (int i = 0; i < candidates.Count; i++)
            {
                BlockPlacement placement = candidates[i];

                if (!RowHasConflict(placement, placement.Row, movable, settled))
                {
                    settled.Add(placement);
                    continue;
                }

                int targetRow = FindFreeRowFor(placement, lastRow + 1, movable, settled);
                if (targetRow == placement.Row)
                {
                    settled.Add(placement);
                    continue;
                }
                targets.Add(placement.Item.Event);
                oldRows.Add(placement.Row);
                newRows.Add(targetRow);
                placement.Row = targetRow;
                // 行号有两条载体（位置表 + item），两边一起写 ——
                // 只改一边的话下一次重绑会被 `DisplayRow` 拽回去。
                placement.Item.DisplayRow = targetRow;
                settled.Add(placement);
            }


            if (targets.Count == 0)
            {
                return;
            }

            EditorCommandHistory.RecordBlockRows(ApplyBlockRows,
                targets.ToArray(), oldRows.ToArray(), newRows.ToArray());
            blocksDirtyVersion++;
        }

        /// <summary>
        /// 这一块是不是这个模块的成员。
        ///
        /// **只查显式成员集合**，不做任何几何判定 —— 归属在画圈 / 右键增删时
        /// 就定下来了，之后缩放、拖动都不改它。
        /// </summary>
        private bool IsModuleMember(TimelineModule module, BlockPlacement placement)
        {
            if (module == null || placement == null || placement.Item == null
                || placement.Item.Event == null)
            {
                return false;
            }
            return module.Members.ContainsKey(placement.Item.Event);
        }

        /// <summary>
        /// 这一块待在 `row` 上会不会和**已经安顿好的**块画出重叠。
        ///
        /// 只看 `settled`：还没轮到的不算 —— 它们自己会往下让。
        /// 候选之外的块（框外的）也算占位，否则会把块挪到别人头上。
        /// </summary>
        private bool RowHasConflict(BlockPlacement self, int row,
            HashSet<BlockPlacement> movable, HashSet<BlockPlacement> settled)
        {
            if (self == null || self.Item == null)
            {
                return false;
            }
            float speed = Mathf.Max(1f, pixelsPerSecond);
            float selfLeft = self.Time * speed;
            float selfRight = selfLeft + TimelineBlockGeometry.DrawnWidth(
                self.Item.Duration, speed);

            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement other = blockPlacements[i];
                if (other == null || other == self || other.Item == null
                    || other.Row != row)
                {
                    continue;
                }
                // 折叠模块里看不见的块不算占位（同 `BlockOverlapsOthers`）。
                if (IsBlockHiddenByCollapsedModule(other.Item))
                {
                    continue;
                }
                // 还没安顿的候选先不管 —— 它们会让开。
                if (movable.Contains(other) && !settled.Contains(other))
                {
                    continue;
                }
                float otherLeft = other.Time * speed;
                float otherRight = otherLeft + TimelineBlockGeometry.DrawnWidth(
                other.Item.Duration, speed);
                if (TimelineRowLayout.Overlaps(selfLeft, selfRight, otherLeft, otherRight))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 从 `fromRow` 开始往下找第一个能放下这一块的行。
        ///
        /// 「放下」= 这一行上与它在**像素**上不重叠（块有最小宽度，
        /// 所以按画出来的宽度比，和 `BlockOverlapsOthers` 同一套）。
        /// </summary>
        private int FindFreeRowFor(BlockPlacement self, int fromRow,
            HashSet<BlockPlacement> movable, HashSet<BlockPlacement> settled)
        {
            if (self == null || self.Item == null)
            {
                return fromRow;
            }

            int row = Mathf.Max(0, fromRow);
            // 兜底上限：一张谱的行数再多也就几百，跑飞了说明数据坏了，别死循环。
            int guard = blockPlacements.Count + 256;
            while (guard-- > 0)
            {
                if (!RowHasConflict(self, row, movable, settled))
                {
                    return row;
                }
                row++;
            }
            return row;
        }

        /// <summary>重命名模块。空串 = 回到默认的「模块 N」。</summary>
        internal void RenameModule(TimelineModule module, string name)
        {
            if (module == null)
            {
                return;
            }
            module.Name = name ?? string.Empty;
            if (module.CollapsedText != null)
            {
                module.CollapsedText.text = DisplayNameOf(module);
            }
            projectDirty = true;
            // 名字不经过任何脏标记：`UpdateModules` 每帧按 `DisplayNameOf` 重画
            // 模块框和折叠条，块本身不带名字。
        }

        // ------------------------------------------------------------ 模块绘制

        /// <summary>
        /// 每帧把模块画出来。填充半透明、描边用强调色；选中的加粗。
        ///
        /// 折叠的模块画成一条一行高的横条（宽度 = 多边形在时间轴上的跨度），
        /// 名字写在上面 —— 用户选的形态就是这样：折叠后看不见里面的块，
        /// 只留一条纯色的模块条。
        /// </summary>
        private void UpdateModules()
        {
            if (moduleGraphic == null || moduleLayer == null)
            {
                return;
            }

            // **有 UI Toolkit 画布就画到那边去。**
            // 顶点换算（`ModulePointToLocal`）还在本地算，只是换个地方画。
            bool useToolkit = toolkitCanvas != null;
            if (useToolkit)
            {
                toolkitCanvas.BeginModules();
            }
            else
            {
                moduleGraphic.BeginShapes();
            }

            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module == null || module.Points.Count < 3)
                {
                    continue;
                }

                bool selected = IsModuleSelected(module);

                if (module.Collapsed)
                {
                    DrawCollapsedModule(module, selected);
                    continue;
                }

                // 展开：按多边形原样画。
                moduleScratch.Clear();
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                for (int p = 0; p < module.Points.Count; p++)
                {
                    Vector2 local = ModulePointToLocal(module.Points[p]);
                    moduleScratch.Add(local);
                    min = Vector2.Min(min, local);
                    max = Vector2.Max(max, local);
                }
                module.ScreenBounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
                module.ScreenBoundsValid = true;

                Color fill = ModuleFillColor(selected);
                Color stroke = ModuleStrokeColor(selected);
                float strokeWidth = cameraZoom;
                if (useToolkit)
                {
                    toolkitCanvas.AddModule(moduleScratch, fill, stroke, (selected ? 2.5f : 1.5f) * strokeWidth);
                }
                else
                {
                    moduleGraphic.AddShape(moduleScratch, fill, stroke, (selected ? 2.5f : 1.5f) * strokeWidth);
                }

                EnsureCollapsedLabel(module, false);
                // 展开形态不画折叠条 —— 收掉（展开那一刻 `ToggleModuleCollapsed`
                // 已经收过一次，这里兜住"先折叠后展开、但状态被撤销改回去"那种）。
                HideCollapsedBar(module);
            }

            if (useToolkit)
            {
                toolkitCanvas.SubmitModules();
                // **只关图形组件，不关 GameObject。**
                //
                // `moduleGraphic` 就挂在 `moduleLayer` 上，`SetActive(false)`
                // 会把整层一起关掉 —— 而折叠模块的横条和名字还是 uGUI 的、
                // 挂在同一层下面，于是双击折叠之后模块当场消失
                // （用户报的「双击折叠模块后不见了」就是这个）。
                if (moduleGraphic.enabled)
                {
                    moduleGraphic.enabled = false;
                }
            }
            else
            {
                if (!moduleGraphic.enabled)
                {
                    moduleGraphic.enabled = true;
                }
                moduleGraphic.SubmitShapes();
            }
        }

        /// <summary>折叠模块：画一条从多边形左沿到右沿的横条，上面写名字。</summary>
        private void DrawCollapsedModule(TimelineModule module, bool selected)
        {
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 max = new Vector2(float.MinValue, float.MinValue);
            for (int p = 0; p < module.Points.Count; p++)
            {
                Vector2 local = ModulePointToLocal(module.Points[p]);
                min = Vector2.Min(min, local);
                max = Vector2.Max(max, local);
            }

            // **折叠条占两行高。**
            //
            // 一行太窄：模块名读起来挤，而且和大号事件块视觉上不成比例。
            // 用户要的就是两格（"默认 2 个 Y 的高度"）。
            float height = BlockStridePixels * 2f;
            float top = min.y;
            Rect bounds = Rect.MinMaxRect(min.x, top, max.x, top + height);
            module.ScreenBounds = bounds;
            module.ScreenBoundsValid = true;

            // **折叠条：圆角 + 半透明填充 + 描边。**
            //
            // 用独立的 `Image` 而不是 `moduleGraphic` 的多边形：那个组件只会
            // 填多边形和描边，画不了圆角。折叠条本来就是个矩形，换成 Image
            // 还能直接复用 `roundedSprite`（九宫格缩放，圆角不随宽度变形）。
            //
            // **填充是半透明的**（和展开态的多边形一个观感）—— 折叠只是
            // "把里面的块藏起来、收成一条"，不是"盖一块实心板在时间轴上"。
            // 实心那条压在格线上太抢眼，整条时间轴的层次就乱了。
            RectTransform bar = EnsureCollapsedBar(module);
            if (bar != null)
            {
                // 折叠条是 uGUI 九宫格图：按 1× 尺寸排版后整体缩放，圆角、
                // 描边厚度和子节点偏移才会和事件块一样随镜头等比变化。
                float scale = Mathf.Max(0.01f, cameraZoom);
                float invScale = 1f / scale;
                float baseWidth = bounds.width * invScale;
                float baseHeight = bounds.height * invScale;
                SetTopLeft(bar, bounds.xMin, bounds.yMin, baseWidth, baseHeight);
                Vector3 localScale = new Vector3(scale, scale, 1f);
                if (bar.localScale != localScale)
                {
                    bar.localScale = localScale;
                }
                float edgeWidth = baseWidth + 2f;
                float edgeHeight = baseHeight + 2f;
                if (module.CollapsedBarEdge != null)
                {
                    SetTopLeft(module.CollapsedBarEdge.rectTransform,
                        -1f, -1f, edgeWidth, edgeHeight);
                }
                if (module.CollapsedBarOutline != null)
                {
                    SetTopLeft(module.CollapsedBarOutline.rectTransform,
                        -1f, -1f, edgeWidth, edgeHeight);
                }
            }

            // 名字：贴左，高度按行高夹一下别超出条外。
            TextMeshProUGUI label = EnsureCollapsedLabel(module, true);
            if (label != null)
            {
                float scale = Mathf.Max(0.01f, cameraZoom);
                RectTransform rect = label.rectTransform;
                SetTopLeft(rect, bounds.xMin + 8f * scale, bounds.yMin,
                    Mathf.Max(40f * scale, bounds.width - 16f * scale), height);
                label.fontSize = 11f * scale;
                label.text = DisplayNameOf(module);
            }
        }

        /// <summary>
        /// 折叠条那块圆角矩形。按需创建，展开时由 `HideCollapsedBar` 收掉。
        ///
        /// **填充走 `ModuleFillColor`（半透明），描边走 `ModuleStrokeColor`** ——
        /// 和展开态的多边形是同一套观感。选中时描边加粗、填充加深一档
        /// （`ModuleFillColor/ModuleStrokeColor` 里已经按 selected 分了档），
        /// 另外再叠一圈 `outlineSprite` 的亮边 —— 那个是"选中"的强信号，
        /// 事件块选中用的也是同一张。
        /// </summary>
        private RectTransform EnsureCollapsedBar(TimelineModule module)
        {
            if (module == null)
            {
                return null;
            }
            if (module.CollapsedBar == null)
            {
                RectTransform rect = CreateRect("ModuleBar", moduleLayer, 0f, 0f, 100f,
                    BlockStridePixels * 2f);
                Image image = rect.gameObject.AddComponent<Image>();
                image.raycastTarget = false;
                if (roundedSprite != null)
                {
                    image.sprite = roundedSprite;
                    // 九宫格：圆角固定 7 像素，不随条宽变形。
                    image.type = Image.Type.Sliced;
                }
                module.CollapsedBar = rect;
                module.CollapsedBarImage = image;

                // **常驻描边** —— 折叠条要有边框，不然半透明填充在深色底上
                // 就是一团糊。用 `outlineSprite` 那张圆角描边贴图，九宫格缩放。
                RectTransform edge = CreateRect("ModuleBarEdge", rect,
                    -1f, -1f, 102f, BlockStridePixels * 2f + 2f);
                Image edgeImage = edge.gameObject.AddComponent<Image>();
                edgeImage.raycastTarget = false;
                if (outlineSprite != null)
                {
                    edgeImage.sprite = outlineSprite;
                    edgeImage.type = Image.Type.Sliced;
                }
                edgeImage.color = ModuleCollapsedStrokeColor;
                module.CollapsedBarEdge = edgeImage;

                // 选中时再叠一圈更亮的（白色），压在常驻描边上面。
                RectTransform outline = CreateRect("ModuleBarOutline", module.CollapsedBar,
                    -1f, -1f, 102f, BlockStridePixels * 2f + 2f);
                Image outlineImage = outline.gameObject.AddComponent<Image>();
                outlineImage.raycastTarget = false;
                if (outlineSprite != null)
                {
                    outlineImage.sprite = outlineSprite;
                    outlineImage.type = Image.Type.Sliced;
                }
                outlineImage.color = Color.white;
                module.CollapsedBarOutline = outlineImage;
                outline.gameObject.SetActive(false);
            }

            bool selected = IsModuleSelected(module);
            // 饱和橙 + 半透明 —— 折叠条要在时间轴上一眼认出来，格线还要能透出来。
            module.CollapsedBarImage.color = ModuleCollapsedFillColor;
            if (module.CollapsedBarEdge != null)
            {
                module.CollapsedBarEdge.color = ModuleCollapsedStrokeColor;
            }
            if (module.CollapsedBarOutline != null)
            {
                if (module.CollapsedBarOutline.gameObject.activeSelf != selected)
                {
                    module.CollapsedBarOutline.gameObject.SetActive(selected);
                }
            }
            module.CollapsedBar.gameObject.SetActive(true);
            return module.CollapsedBar;
        }

        /// <summary>把折叠条收掉（展开 / 删模块时调）。</summary>
        private void HideCollapsedBar(TimelineModule module)
        {
            if (module == null || module.CollapsedBar == null)
            {
                return;
            }
            Destroy(module.CollapsedBar.gameObject);
            module.CollapsedBar = null;
            module.CollapsedBarImage = null;
            module.CollapsedBarEdge = null;
            module.CollapsedBarOutline = null;
        }

        /// <summary>折叠模块的名字文本。按需创建/销毁。</summary>
        private TextMeshProUGUI EnsureCollapsedLabel(TimelineModule module, bool wanted)
        {
            if (!wanted)
            {
                if (module.CollapsedLabel != null)
                {
                    Destroy(module.CollapsedLabel);
                    module.CollapsedLabel = null;
                    module.CollapsedText = null;
                }
                return null;
            }

            if (module.CollapsedLabel == null)
            {
                // 高度和 `DrawCollapsedModule` 里的折叠条一致（两行），
                // 免得建出来的第一帧是一条细缝。
                RectTransform rect = CreateRect("ModuleLabel", moduleLayer, 0f, 0f, 100f,
                    BlockStridePixels * 2f);
                TextMeshProUGUI text = CreateText("Text", rect, 0f, 0f, 100f,
                    BlockStridePixels * 2f, string.Empty, 11f, Palette.TextPrimary,
                    TextAlignmentOptions.MidlineLeft, false);
                text.overflowMode = TextOverflowModes.Ellipsis;
                text.raycastTarget = false;
                module.CollapsedLabel = rect.gameObject;
                module.CollapsedText = text;
            }
            return module.CollapsedText;
        }

        /// <summary>
        /// 模块的强调色：**橙**。
        ///
        /// 不跟 `Palette.Accent` 走 —— 那个是整套界面的主色（绿/蓝），
        /// 事件块也是那一套。模块是"框住一批块"的另一层语义，用同一族颜色
        /// 会让人以为它也是某种事件块。橙色在这儿没有别的东西用，一眼能分开。
        /// </summary>
        private static readonly Color ModuleAccentColor = new Color(1f, 0.55f, 0.12f, 1f);

        /// <summary>
        /// 折叠条的强调色：**比展开态更艳一档**。
        ///
        /// 折叠之后这一条是"整组东西"的唯一标识，要在时间轴上一眼认出来 ——
        /// 用展开态那种淡橙（alpha 0.12）根本看不见。这里换成饱和橙，
        /// 靠 alpha 保持在半透明（格线还能透出来），不靠发灰降存在感。
        /// </summary>
        private static readonly Color ModuleCollapsedFillColor =
            new Color(1f, 0.62f, 0.18f, 0.62f);

        /// <summary>折叠条的描边色：饱和橙，比填充更实。</summary>
        private static readonly Color ModuleCollapsedStrokeColor =
            new Color(1f, 0.70f, 0.30f, 1f);

        private Color ModuleFillColor(bool selected)
        {
            return new Color(ModuleAccentColor.r, ModuleAccentColor.g,
                ModuleAccentColor.b, selected ? 0.22f : 0.12f);
        }

        private Color ModuleStrokeColor(bool selected)
        {
            return new Color(ModuleAccentColor.r, ModuleAccentColor.g,
                ModuleAccentColor.b, selected ? 0.95f : 0.60f);
        }

        /// <summary>
        /// 把当前模块表整份拷下来（深拷贝）。撤销记录用。
        /// 空槽位原样保留成 null，这样下标和 `modules` 一一对应。
        /// </summary>
        internal List<EditorCommandHistory.ModuleSnapshot> CaptureModuleSnapshot()
        {
            // 先把待解析的成员键认完 —— 否则快照会漏掉刚加载 / 刚撤销回来的成员，
            // 撤销到这一步时成员就丢了。
            EnsureModuleMembersReady();

            // 键刷成最新的 —— 拖动 / 改参数之后 `TimelineItem.Key` 会变，
            // 快照里的旧键在"事件被整体替换"时认不回人。
            Dictionary<LevelEvent, string> currentKeys = BuildEventKeyMap();
            List<EditorCommandHistory.ModuleSnapshot> snapshot =
                new List<EditorCommandHistory.ModuleSnapshot>(modules.Count);
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module == null)
                {
                    snapshot.Add(null);
                    continue;
                }
                List<LevelEvent> members = new List<LevelEvent>(module.Members.Count);
                List<string> memberKeys = new List<string>(module.Members.Count);
                foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
                {
                    if (pair.Key == null)
                    {
                        continue;
                    }
                    members.Add(pair.Key);
                    string key;
                    if (!currentKeys.TryGetValue(pair.Key, out key) || string.IsNullOrEmpty(key))
                    {
                        key = pair.Value;
                    }
                    memberKeys.Add(key ?? string.Empty);
                }
                snapshot.Add(new EditorCommandHistory.ModuleSnapshot
                {
                    Name = module.Name,
                    Collapsed = module.Collapsed,
                    Points = new List<Vector2>(module.Points),
                    Members = members,
                    MemberKeys = memberKeys
                });
            }
            return snapshot;
        }

        /// <summary>
        /// 把模块表整份换回快照里的样子。撤销 / 重做都走这里。
        ///
        /// **模块对象是重建的，不是原地改字段** —— 旧对象上挂着折叠标签之类的
        /// UI 引用，原地改容易留下孤儿。重建前先把可见对象收掉。
        /// </summary>
        internal bool RestoreModuleSnapshot(List<EditorCommandHistory.ModuleSnapshot> snapshot)
        {
            if (snapshot == null)
            {
                return false;
            }
            ClearModuleViews();
            modules.Clear();
            selectedModule = null;
            selectedModules.Clear();
            draggingModule = null;
            // 事件可能在这次撤销里被整体换掉（原生撤销）—— 引用优先，认不回
            // 再按键排进待解析队列，由 `EnsureModuleMembersReady` 稍后认。
            HashSet<LevelEvent> live = BuildLiveEventSet();
            for (int i = 0; i < snapshot.Count; i++)
            {
                EditorCommandHistory.ModuleSnapshot source = snapshot[i];
                if (source == null)
                {
                    continue;
                }
                TimelineModule module = new TimelineModule
                {
                    Name = source.Name ?? string.Empty,
                    Collapsed = source.Collapsed
                };
                if (source.Points != null)
                {
                    module.Points.AddRange(source.Points);
                }
                if (source.Members != null)
                {
                    for (int m = 0; m < source.Members.Count; m++)
                    {
                        LevelEvent member = source.Members[m];
                        string key = source.MemberKeys != null
                            && m < source.MemberKeys.Count ? source.MemberKeys[m] : null;
                        if (member != null && live.Contains(member))
                        {
                            module.Members[member] = key ?? string.Empty;
                        }
                        else if (!string.IsNullOrEmpty(key))
                        {
                            module.PendingMemberKeys.Add(key);
                        }
                    }
                }
                modules.Add(module);
            }
            projectDirty = true;
            layoutDirty = true;
            // 折叠状态可能变了 —— 块该不该画要重新判一次。
            MarkBlocksDirty();
            // 有待解析的成员键：下次用到成员时统一认。
            moduleMembersDirty = true;
            return true;
        }

        /// <summary>清掉模块的可见对象（折叠横条 / 高亮框 / 顶点）。模块数据本身不动。</summary>
        private void ClearModuleViews()
        {
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module == null)
                {
                    continue;
                }
                if (module.CollapsedLabel != null)
                {
                    Destroy(module.CollapsedLabel);
                    module.CollapsedLabel = null;
                    module.CollapsedText = null;
                }
                HideCollapsedBar(module);
            }
        }

        /// <summary>
        /// 点是否落在多边形内（射线法，奇偶规则）。
        ///
        /// 用的是**时间轴内容坐标** —— 调用方先把屏幕点换算过来再问。
        /// 换算是必要的：多边形是按内容坐标存的，滚动/缩放之后同一个屏幕点
        /// 对应的内容坐标是变的。
        ///
        /// 边界上的点按「在内部」算 —— 用户很难精确点在线上，
        /// 而"差一点点没选中"比"多选了一块"更让人困惑。
        /// </summary>
        internal static bool PointInPolygon(List<Vector2> points, Vector2 test)
        {
            if (points == null || points.Count < 3)
            {
                return false;
            }

            bool inside = false;
            int count = points.Count;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                Vector2 a = points[i];
                Vector2 b = points[j];

                // 先判是不是正好压在边上。
                if (PointOnSegment(a, b, test))
                {
                    return true;
                }

                bool crosses = (a.y > test.y) != (b.y > test.y);
                if (!crosses)
                {
                    continue;
                }
                float denominator = b.y - a.y;
                if (Mathf.Abs(denominator) < 1e-6f)
                {
                    continue;
                }
                float intersectX = a.x + (test.y - a.y) * (b.x - a.x) / denominator;
                if (test.x < intersectX)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>
        /// 严格版「点在多边形内」：**不带任何吸附容差**。
        ///
        /// 为什么要单独一个：`PointInPolygon` 走的是 `PointOnSegment`，那里的容差
        /// 是 **0.5**。这对"用户点到边界附近"是好事，但在模块的内容坐标里
        /// X 的单位是**秒** —— 0.5 秒是半个大格子，足以把框外一大截的块
        /// 判成"压在边框上"。实测：框右边界 25.955，块右端 26.292（超了 0.337 秒）
        /// 照样算成员，拖模块时跟着跑。
        ///
        /// 这里只判射线交点，容差 1e-4（边界重合时算在内）。
        /// </summary>
        private static bool PointStrictlyInPolygon(List<Vector2> points, Vector2 test)
        {
            if (points == null || points.Count < 3)
            {
                return false;
            }
            bool inside = false;
            int count = points.Count;
            // **边界上的点算在内**，但容差只有 1e-4 秒。
            //
            // 这一步不能省：块的左上角经常正好压在框的左上角上（用户画框时
            // 就是沿着块边画的），射线法对"点恰好在顶点上"的结果是不确定的
            // —— 实测会判成在外，于是框里的块一个都不算成员。
            const float edgeTolerance = 1e-4f;

            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                Vector2 a = points[i];
                Vector2 b = points[j];
                if (PointOnSegment(a, b, test, edgeTolerance))
                {
                    return true;
                }
                bool crosses = (a.y > test.y) != (b.y > test.y);
                if (!crosses)
                {
                    continue;
                }
                float denominator = b.y - a.y;
                if (Mathf.Abs(denominator) < 1e-6f)
                {
                    continue;
                }
                float intersectX = a.x + (test.y - a.y) * (b.x - a.x) / denominator;
                if (test.x <= intersectX + edgeTolerance)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>
        /// 点是否落在线段上。
        ///
        /// `tolerance` 默认 0.5（给"鼠标点到边界附近"用）；模块的严格判定会传
        /// 一个极小值 —— 那里的坐标单位是秒，0.5 就是半秒。
        /// </summary>
        private static bool PointOnSegment(Vector2 a, Vector2 b, Vector2 test,
            float tolerance = 0.5f)
        {
            Vector2 ab = b - a;
            Vector2 at = test - a;
            float lengthSquared = ab.sqrMagnitude;
            if (lengthSquared < 1e-6f)
            {
                return (test - a).sqrMagnitude <= tolerance * tolerance;
            }
            float t = Vector2.Dot(at, ab) / lengthSquared;
            if (t < 0f || t > 1f)
            {
                return false;
            }
            Vector2 projection = a + ab * t;
            return (test - projection).sqrMagnitude <= tolerance * tolerance;
        }

        /// <summary>
        /// 一个块是否**完整地**落在模块的多边形里。
        ///
        /// **只给「画圈圈选」和版本 2 老工程迁移用** —— 归属一旦固化，之后
        /// 缩放、拖动、改参数都不再走这个判据（见 `TimelineModule.Members`）。
        ///
        /// **判据是「整块包含」，不是「块中心在里面」。** 用户明确要的是这个：
        /// 原来按中心判，一个块只要中心压在圈里就算成员 —— 于是紧贴框外、
        /// 只探进来一个角的块也会被算进去，拖模块时跟着一起动，看着莫名其妙。
        ///
        /// 做法：取块在内容坐标里的矩形（X = 起点~起点+时长，Y = 行~行+1），
        /// 四个角都在多边形内才算命中。凹多边形下四角在内理论上还不能保证
        /// 全包含，但模块框基本是凸的矩形/多边形，够用了。
        /// </summary>
        private bool BlockFullyInModule(BlockPlacement placement, TimelineModule module)
        {
            if (placement == null || module == null || module.Points.Count < 3
                || placement.Item == null)
            {
                return false;
            }

            float duration = placement.Item.Duration;
            if (!float.IsNaN(placement.PreviewDuration))
            {
                duration = placement.PreviewDuration;
            }
            if (duration < 0f)
            {
                duration = 0f;
            }

            // **按「画出来的宽度」判，不是按数据时长判。**
            //
            // 零时长事件（SetFilter / MoveTrack 这一类）数据上就是一个点，
            // 但时间轴上照样画成 `BlockMinWidth` 那么宽。只按数据判的话，
            // 视觉上明明探到框外、贴着右沿的块，矩形退化成一个点、稳稳在框里，
            // 于是被判成成员 —— 用户看到的就是"右边有几个事件贴着框，却被
            // 算进模块、跟着一起拖了"。
            //
            // 这里换算成「当前缩放下那一块最少占多少秒」，和肉眼看到的一致。
            float minVisibleSeconds = BlockMinWidth / Mathf.Max(1f, pixelsPerSecond);
            if (duration < minVisibleSeconds)
            {
                duration = minVisibleSeconds;
            }

            float left = placement.Time;
            float right = placement.Time + duration;
            float top = placement.Row;
            float bottom = placement.Row + 1f;

            // **必须用严格版。** `PointInPolygon` 的边界容差是 0.5，在这里
            // 等于"半秒"，框外半秒以内的块全会被当成压在边框上。
            return PointStrictlyInPolygon(module.Points, new Vector2(left, top))
                && PointStrictlyInPolygon(module.Points, new Vector2(right, top))
                && PointStrictlyInPolygon(module.Points, new Vector2(right, bottom))
                && PointStrictlyInPolygon(module.Points, new Vector2(left, bottom));
        }

        /// <summary>模块坐标 → 画布局部坐标（相对 viewport 左上角）。</summary>
        private Vector2 ModulePointToLocal(Vector2 modulePoint)
        {
            TimelineViewport coord = CurrentViewport;
            return new Vector2(
                coord.TimeToX(modulePoint.x),
                coord.ContentYToViewportY(modulePoint.y));
        }

        /// <summary>画布局部坐标 → 模块坐标。`ModulePointToLocal` 的反向。</summary>
        private Vector2 LocalToModulePoint(Vector2 local)
        {
            TimelineViewport coord = CurrentViewport;
            return new Vector2(
                coord.XToTime(local.x),
                coord.ViewportYToContentY(local.y));
        }


        /// <summary>
        /// 成员表需要和当前事件清单对一次。
        ///
        /// **只在「成员可能变了」的时候置起来**：加载工程、撤销恢复、事件清单变化
        /// （删除 / 撤销 / 联机覆盖）。拖动块、缩放、改参数都**不**置它 ——
        /// 成员是显式引用集合，那些操作不碰归属。
        /// </summary>
        private bool moduleMembersDirty = true;

        /// <summary>
        /// 正在解析成员。**防重入，不能省。**
        ///
        /// 解析过程会调 `EnsureBlockPlacements`，而那条路会反过来把
        /// `moduleMembersDirty` 重新置起来 —— 没有这个闸的话，热路径上
        /// 每问一个块就解析一次整表。
        /// </summary>
        private bool rebuildingModuleMembers;

        /// <summary>
        /// 刚被删掉、但可能被撤销还回来的成员关系：事件 → 原来所在的模块。
        ///
        /// 删除事件会把它从成员表里摘掉；撤销插回的是**同一个 `LevelEvent` 对象**
        /// （见 `EditorCommandHistory.ReinsertEvent`），所以按引用记住就够了。
        /// 模块被重建之后引用会失效，恢复时用 `modules.Contains` 挡掉。
        /// </summary>
        private readonly Dictionary<LevelEvent, TimelineModule> removedModuleMembers =
            new Dictionary<LevelEvent, TimelineModule>(ReferenceComparer<LevelEvent>.Instance);

        /// <summary>记住一条"成员被删掉了"，撤销还回来时恢复。有上限，防止长会话攒垃圾。</summary>
        private void RememberRemovedModuleMember(LevelEvent levelEvent, TimelineModule module)
        {
            if (levelEvent == null || module == null)
            {
                return;
            }
            if (removedModuleMembers.Count >= 16384)
            {
                removedModuleMembers.Clear();
            }
            removedModuleMembers[levelEvent] = module;
        }

        /// <summary>撤销把事件还回来了 —— 恢复之前记住的成员关系。</summary>
        private void RestoreRemovedModuleMembers(Dictionary<LevelEvent, TimelineItem> live)
        {
            if (removedModuleMembers.Count == 0)
            {
                return;
            }
            List<LevelEvent> done = null;
            foreach (KeyValuePair<LevelEvent, TimelineModule> pair in removedModuleMembers)
            {
                LevelEvent levelEvent = pair.Key;
                if (!live.ContainsKey(levelEvent))
                {
                    continue;
                }
                if (done == null)
                {
                    done = new List<LevelEvent>();
                }
                done.Add(levelEvent);

                TimelineModule module = pair.Value;
                if (module == null || !modules.Contains(module)
                    || module.Members.ContainsKey(levelEvent))
                {
                    continue;
                }
                // 已经被别的组认走了就不再抢（用户后来画圈 / 加入过）。
                if (ModuleIndexOwning(levelEvent) >= 0)
                {
                    continue;
                }
                TimelineItem item = live[levelEvent];
                module.Members[levelEvent] = item.Key ?? string.Empty;
            }
            if (done != null)
            {
                for (int i = 0; i < done.Count; i++)
                {
                    removedModuleMembers.Remove(done[i]);
                }
            }
        }

        /// <summary>
        /// 把成员表和当前事件清单对齐一次。**每次用到成员之前先调它**
        /// （干净时只是一次布尔判断）。
        ///
        /// 做四件事：
        ///   1. 老工程（版本 &lt; 3）：按多边形圈选一次，固化成引用；
        ///   2. 新工程 / 撤销恢复：把待解析的身份键认回事件；
        ///   3. 丢掉已经不在谱面里的事件引用（事件被删了）；
        ///   4. 把成员的缓存键刷成当前值（写盘、以及"事件被整体替换"时要用）。
        ///
        /// **不做几何重算** —— 归属只在画圈、右键增删、合并、删除时变。
        /// </summary>
        private void EnsureModuleMembersReady()
        {
            if (!moduleMembersDirty || rebuildingModuleMembers)
            {
                return;
            }
            moduleMembersDirty = false;
            rebuildingModuleMembers = true;
            try
            {
                EnsureBlockPlacements();

                // 位置表还没建起来（谱面没加载完）—— 什么都别动，
                // 更别把成员当成"已经不在谱面上"清掉。
                if (blockPlacements.Count == 0)
                {
                    moduleMembersDirty = modules.Count > 0;
                    return;
                }

                Dictionary<string, TimelineItem> byKey;
                Dictionary<string, List<TimelineItem>> byTypeFloor;
                Dictionary<LevelEvent, TimelineItem> live;
                BuildMemberIndex(out byKey, out byTypeFloor, out live);

                // 0) 撤销把事件还回来了 —— 恢复之前记住的成员关系。
                RestoreRemovedModuleMembers(live);

                // 1) 老工程：按几何圈一次（后画的模块优先）。
                for (int i = modules.Count - 1; i >= 0; i--)
                {
                    TimelineModule module = modules[i];
                    if (module == null || !module.NeedsLegacyClaim)
                    {
                        continue;
                    }
                    module.NeedsLegacyClaim = false;
                    ClaimModuleMembersByGeometry(module);
                }

                // 2) 待解析的身份键。
                for (int i = 0; i < modules.Count; i++)
                {
                    TimelineModule module = modules[i];
                    if (module == null || module.PendingMemberKeys.Count == 0)
                    {
                        continue;
                    }
                    for (int k = 0; k < module.PendingMemberKeys.Count; k++)
                    {
                        LevelEvent member = ResolveMemberKey(module.PendingMemberKeys[k],
                            byKey, byTypeFloor);
                        if (member != null)
                        {
                            AddModuleMember(module, member, null);
                        }
                    }
                    module.PendingMemberKeys.Clear();
                }

                // 3) 清理失效引用 + 4) 刷新缓存键。
                for (int i = 0; i < modules.Count; i++)
                {
                    TimelineModule module = modules[i];
                    if (module == null || module.Members.Count == 0)
                    {
                        continue;
                    }
                    List<LevelEvent> stale = null;
                    List<LevelEvent> refresh = null;
                    foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
                    {
                        TimelineItem item;
                        if (!live.TryGetValue(pair.Key, out item))
                        {
                            if (stale == null)
                            {
                                stale = new List<LevelEvent>();
                            }
                            stale.Add(pair.Key);
                            continue;
                        }
                        if (!string.Equals(pair.Value, item.Key, StringComparison.Ordinal))
                        {
                            if (refresh == null)
                            {
                                refresh = new List<LevelEvent>();
                            }
                            refresh.Add(pair.Key);
                        }
                    }
                    if (stale != null)
                    {
                        for (int s = 0; s < stale.Count; s++)
                        {
                            LevelEvent staleEvent = stale[s];
                            string key = module.Members[staleEvent];
                            module.Members.Remove(staleEvent);
                            // 事件被整体换掉了（原生撤销）：**只认精确键** ——
                            // 同一份谱面数据算出来的键必然一致。用前缀猜的话，
                            // 删掉一个事件之后剩下的同格同类型兄弟会被误认成它。
                            TimelineItem replacement;
                            if (!string.IsNullOrEmpty(key)
                                && byKey.TryGetValue(key, out replacement)
                                && replacement != null && replacement.Event != null
                                && ModuleIndexOwning(replacement.Event) < 0)
                            {
                                module.Members[replacement.Event] = replacement.Key ?? key;
                                continue;
                            }
                            // 认不回来：多半是被删了。记住它，撤销还回来时恢复。
                            RememberRemovedModuleMember(staleEvent, module);
                        }
                    }
                    if (refresh != null)
                    {
                        for (int r = 0; r < refresh.Count; r++)
                        {
                            TimelineItem item;
                            if (live.TryGetValue(refresh[r], out item))
                            {
                                module.Members[refresh[r]] = item.Key;
                            }
                        }
                    }
                }
            }
            finally
            {
                rebuildingModuleMembers = false;
            }
        }

        /// <summary>
        /// 把当前位置表编成三张表：精确键 → 事件、`类型:格` → 候选、事件 → item。
        /// </summary>
        private void BuildMemberIndex(
            out Dictionary<string, TimelineItem> byKey,
            out Dictionary<string, List<TimelineItem>> byTypeFloor,
            out Dictionary<LevelEvent, TimelineItem> live)
        {
            byKey = new Dictionary<string, TimelineItem>(StringComparer.Ordinal);
            byTypeFloor = new Dictionary<string, List<TimelineItem>>(StringComparer.Ordinal);
            live = new Dictionary<LevelEvent, TimelineItem>(ReferenceComparer<LevelEvent>.Instance);
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null
                    || placement.Item.Event == null)
                {
                    continue;
                }
                TimelineItem item = placement.Item;
                live[item.Event] = item;
                if (string.IsNullOrEmpty(item.Key))
                {
                    continue;
                }
                if (!byKey.ContainsKey(item.Key))
                {
                    byKey[item.Key] = item;
                }
                string prefix = KeyPrefix2(item.Key);
                List<TimelineItem> bucket;
                if (!byTypeFloor.TryGetValue(prefix, out bucket))
                {
                    bucket = new List<TimelineItem>();
                    byTypeFloor[prefix] = bucket;
                }
                bucket.Add(item);
            }
        }

        /// <summary>
        /// 按身份键认回事件。**和行号表的重绑是同一套身份：精确键 + 前三段前缀。**
        ///
        ///   1. 精确键（谱面没被外部改过，绝大多数情况）；
        ///   2. `类型:格:时间` 前缀一致（参数改过，时间没变）。
        ///
        /// **不用「参数哈希」或「同格同类型的第一个候选」兜底。** 那会把
        /// 同格同类型的**另一个**事件误认成"被替换的那个" —— 删掉一个事件之后
        /// 尤其明显：剩下的那个兄弟事件会被当成本模块的成员，凭空多出一个。
        ///
        /// 认不出来返回 null —— 成员丢掉，和行号表"认不出就重新装箱"的取向一致。
        /// 删除事件之后撤销回来时，成员关系由 `removedModuleMembers` 记住。
        /// </summary>
        private static LevelEvent ResolveMemberKey(string key,
            Dictionary<string, TimelineItem> byKey,
            Dictionary<string, List<TimelineItem>> byTypeFloor)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }
            TimelineItem exact;
            if (byKey.TryGetValue(key, out exact) && exact != null)
            {
                return exact.Event;
            }

            List<TimelineItem> candidates;
            if (!byTypeFloor.TryGetValue(KeyPrefix2(key), out candidates)
                || candidates.Count == 0)
            {
                return null;
            }
            string timePrefix = KeyPrefix(key);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Key != null
                    && string.Equals(KeyPrefix(candidates[i].Key), timePrefix,
                        StringComparison.Ordinal))
                {
                    return candidates[i].Event;
                }
            }
            return null;
        }

        /// <summary>
        /// 把某个模块的多边形范围内、还没有被更后面的模块认走的块，一次性
        /// 固化成成员。**只给画圈和版本 2 老工程迁移用。**
        ///
        /// 后画的模块优先：已经被后面的模块认走的块不再抢。
        /// </summary>
        private void ClaimModuleMembersByGeometry(TimelineModule module)
        {
            if (module == null || module.Points.Count < 3)
            {
                return;
            }
            if (blockPlacements.Count == 0)
            {
                // 谱面还没排好版 —— 记下来，等位置表建好再圈一次。
                // （画圈那一刻一般都有块；这是切换谱面 / 刚打开时的兜底。）
                module.NeedsLegacyClaim = true;
                moduleMembersDirty = true;
                return;
            }
            int selfIndex = modules.IndexOf(module);
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null
                    || placement.Item.Event == null)
                {
                    continue;
                }
                if (!BlockFullyInModule(placement, module))
                {
                    continue;
                }
                int owner = ModuleIndexOwning(placement.Item.Event);
                if (owner > selfIndex)
                {
                    continue;
                }
                if (owner >= 0 && owner != selfIndex)
                {
                    modules[owner].Members.Remove(placement.Item.Event);
                }
                module.Members[placement.Item.Event] = placement.Item.Key ?? string.Empty;
            }
        }

        /// <summary>这个事件当前属于哪个模块（下标）。不属于返回 -1。后画的优先。</summary>
        private int ModuleIndexOwning(LevelEvent levelEvent)
        {
            if (levelEvent == null)
            {
                return -1;
            }
            for (int i = modules.Count - 1; i >= 0; i--)
            {
                TimelineModule module = modules[i];
                if (module != null && module.Members.ContainsKey(levelEvent))
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// 把一个事件加进模块。**一个块只属于一个组** —— 先从别的组里摘掉。
        /// `key` 为空时现查一次位置表。
        /// </summary>
        private void AddModuleMember(TimelineModule module, LevelEvent levelEvent, string key)
        {
            if (module == null || levelEvent == null)
            {
                return;
            }
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule other = modules[i];
                if (other != null && !ReferenceEquals(other, module))
                {
                    other.Members.Remove(levelEvent);
                }
            }
            if (string.IsNullOrEmpty(key))
            {
                BlockPlacement placement = FindPlacementForEvent(levelEvent);
                key = placement == null || placement.Item == null
                    ? string.Empty : placement.Item.Key;
            }
            module.Members[levelEvent] = key ?? string.Empty;
        }

        /// <summary>事件 → 当前身份键。写盘 / 拍快照时用。</summary>
        private Dictionary<LevelEvent, string> BuildEventKeyMap()
        {
            Dictionary<LevelEvent, string> map =
                new Dictionary<LevelEvent, string>(ReferenceComparer<LevelEvent>.Instance);
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null
                    || placement.Item.Event == null)
                {
                    continue;
                }
                map[placement.Item.Event] = placement.Item.Key ?? string.Empty;
            }
            return map;
        }

        /// <summary>当前谱面里还活着的事件（按引用）。撤销恢复时判断成员引用还有没有效。</summary>
        private HashSet<LevelEvent> BuildLiveEventSet()
        {
            HashSet<LevelEvent> live =
                new HashSet<LevelEvent>(ReferenceComparer<LevelEvent>.Instance);
            for (int lane = 0; lane < LaneCount; lane++)
            {
                List<TimelineItem> items = laneItems[lane];
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && items[i].Event != null)
                    {
                        live.Add(items[i].Event);
                    }
                }
            }
            return live;
        }


        /// <summary>
        /// 多边形压成零面积时把它撑成矩形。
        ///
        /// 触发条件很常见：横向画一圈、只在一行里点、或者 Y 吸附之后全部顶点
        /// 落到同一行。这时多边形退化成一条线，`PointInPolygon` 圈不进任何块 ——
        /// 用户看到的是"画了个框，但拖不动"（其实是一个成员都没有）。
        ///
        /// **只在退化时才动形状**：正常的多边形原样保留（用户要的钢笔感觉）。
        /// 退化的话没别的选择 —— 一条线本来就没法定义区域，撑成细条反而能用。
        /// </summary>
        private void ExpandDegenerateModule(TimelineModule module)
        {
            if (module == null || module.Points.Count < 3)
            {
                return;
            }

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < module.Points.Count; i++)
            {
                Vector2 p = module.Points[i];
                minX = Mathf.Min(minX, p.x);
                maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y);
                maxY = Mathf.Max(maxY, p.y);
            }

            // 一格宽。
            float needX = 0.1f;
            scnEditor editor = scnEditor.instance;
            if (editor != null && editor.floors != null && editor.floors.Count >= 2)
            {
                float first = Convert.ToSingle(editor.floors[0].entryTime);
                float second = Convert.ToSingle(editor.floors[1].entryTime);
                float delta = Mathf.Abs(second - first);
                if (delta > 0.0001f)
                {
                    needX = delta;
                }
            }
            // 一行高。
            const float needY = 1f;

            // **判据只有一条：真的塌成零。**
            //
            // 原来拿「一格时长」当 X 的阈值 —— 那等于说"窄于一格的框算退化"，
            // 于是谱面 BPM 低的时候（实测一格 2.696 秒）用户画一个两秒宽的框
            // 就被判成退化、硬撑到一格宽，**右边凭空多出一截**。
            // 实测：四个顶点 x=6.404..8.427（宽 2.02 秒），闭合后变成 6.40..9.10。
            //
            // 真正的退化是"所有顶点共线"（吸附之后横向画一条线、Y 全相同）。
            // 那种情况差值是 0，所以判 0 就够。
            bool flatY = maxY - minY <= 0.0001f;
            bool flatX = maxX - minX <= 0.0001f;
            if (!flatY && !flatX)
            {
                // 形状本来就撑得开，一个字都不改。
                return;
            }

            if (flatY)
            {
                maxY = minY + needY;
            }
            if (flatX)
            {
                maxX = minX + needX;
            }

            module.Points.Clear();
            module.Points.Add(new Vector2(minX, minY));
            module.Points.Add(new Vector2(maxX, minY));
            module.Points.Add(new Vector2(maxX, maxY));
            module.Points.Add(new Vector2(minX, maxY));
        }

        /// <summary>
        /// 这一块属于哪个模块。**只查显式成员集合** —— 不再按几何兜底。
        ///
        /// 成员是 `LevelEvent` 引用，拖动 / 改参数都不会让它过期，
        /// 所以不会再有"在模块里的块上拖，有时拖整组、有时只拖一个"。
        /// </summary>
        private TimelineModule ModuleOfBlock(TimelineItem item)
        {
            if (item == null)
            {
                return null;
            }
            EnsureModuleMembersReady();
            return ModuleOf(item.Event);
        }

        /// <summary>这个事件属于哪个模块。不属于任何模块时返回 null。后画的优先。</summary>
        internal TimelineModule ModuleOf(LevelEvent levelEvent)
        {
            if (levelEvent == null)
            {
                return null;
            }
            EnsureModuleMembersReady();
            for (int i = modules.Count - 1; i >= 0; i--)
            {
                TimelineModule module = modules[i];
                if (module != null && module.Members.ContainsKey(levelEvent))
                {
                    return module;
                }
            }
            return null;
        }

        /// <summary>
        /// 这个块是不是被「已折叠」的模块藏起来了。
        ///
        /// 折叠 = 整块不画，只留模块那一条横条。
        ///
        /// **这里是热路径**（每帧每块都问一次），所以只查成员集合、不做几何运算。
        /// </summary>
        private bool IsBlockHiddenByCollapsedModule(TimelineItem item)
        {
            if (item == null || item.Event == null || modules.Count == 0)
            {
                return false;
            }
            bool anyCollapsed = false;
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module != null && module.Collapsed)
                {
                    anyCollapsed = true;
                    break;
                }
            }
            if (!anyCollapsed)
            {
                return false;
            }
            EnsureModuleMembersReady();
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module != null && module.Collapsed
                    && module.Members.ContainsKey(item.Event))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 把选中的几个模块合并成一个。
        ///
        /// **做法是"并成一个更大的多边形"** —— 取所有顶点的凸包。
        ///
        /// 为什么不是"保留第一个、把别人删掉"：那样只有第一个的框还在，
        /// 其余几块区域就成了"不属于任何模块"的空地，视觉上和预期不符
        /// （用户想的是"这几个合起来算一块"）。
        ///
        /// 为什么是凸包而不是并集轮廓：并集轮廓要处理凹凸边、自相交、
        /// 顶点合并，代码量是凸包的十倍，而这个场景（几个相邻的矩形框）
        /// 用凸包包出来就是对的形状。凸包在凹多边形组合下的代价是
        /// **会多圈进一点空白区域**，但那片区域本来就在相邻模块之间，
        /// 视觉效果可以接受。
        /// </summary>
        private void MergeModules(List<TimelineModule> targets)
        {
            if (targets == null || targets.Count < 2)
            {
                return;
            }

            // 只留下还活着的（撤销 / 换谱面都可能让列表里的引用失效）。
            List<TimelineModule> live = new List<TimelineModule>();
            for (int i = 0; i < targets.Count; i++)
            {
                TimelineModule module = targets[i];
                if (module != null && module.Points.Count >= 3
                    && modules.Contains(module))
                {
                    live.Add(module);
                }
            }
            if (live.Count < 2)
            {
                SetTransientStatus("没有可合并的模块", 2f);
                return;
            }

            List<EditorCommandHistory.ModuleSnapshot> snapshotBefore =
                CaptureModuleSnapshot();

            // 1) 收集全部顶点，求凸包。
            List<Vector2> all = new List<Vector2>();
            bool anyCollapsed = false;
            for (int i = 0; i < live.Count; i++)
            {
                all.AddRange(live[i].Points);
                anyCollapsed |= live[i].Collapsed;
            }
            List<Vector2> hull = ConvexHull(all);
            if (hull.Count < 3)
            {
                SetTransientStatus("合并失败：顶点共线，围不出区域", 3f);
                return;
            }

            // 2) 新模块：名字沿用第一个的（有自定义名就保留，没有就空着走默认）。
            TimelineModule merged = new TimelineModule
            {
                Name = live[0].Name ?? string.Empty,
                // 合并后的形态：**展开**。折叠起来看不见里面合并了什么，
                // 而且用户刚做完合并动作，接着要看的就是结果。
                Collapsed = false
            };
            merged.Points.AddRange(hull);
            _ = anyCollapsed;

            // 成员 = 各组成员引用的并集。快照已经确保待解析的键认完了，
            // 这里直接并。
            for (int i = 0; i < live.Count; i++)
            {
                TimelineModule source = live[i];
                foreach (KeyValuePair<LevelEvent, string> pair in source.Members)
                {
                    if (pair.Key == null || merged.Members.ContainsKey(pair.Key))
                    {
                        continue;
                    }
                    merged.Members[pair.Key] = pair.Value ?? string.Empty;
                }
                for (int k = 0; k < source.PendingMemberKeys.Count; k++)
                {
                    merged.PendingMemberKeys.Add(source.PendingMemberKeys[k]);
                }
                merged.NeedsLegacyClaim |= source.NeedsLegacyClaim;
            }

            // 3) 位置：在原列表中第一个模块的位置插入（保持"后画的赢"的次序）。
            int insertIndex = modules.IndexOf(live[0]);
            if (insertIndex < 0)
            {
                insertIndex = modules.Count;
            }

            // 4) 移除被合并的，插入新的。
            for (int i = 0; i < live.Count; i++)
            {
                if (live[i].CollapsedLabel != null)
                {
                    Destroy(live[i].CollapsedLabel);
                    live[i].CollapsedLabel = null;
                    live[i].CollapsedText = null;
                }
                HideCollapsedBar(live[i]);
                modules.Remove(live[i]);
            }
            if (insertIndex > modules.Count)
            {
                insertIndex = modules.Count;
            }
            modules.Insert(insertIndex, merged);

            selectedModules.Clear();
            SetSelectedModule(merged, true);
            projectDirty = true;
            layoutDirty = true;
            MarkBlocksDirty();

            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "合并模块",
                snapshotBefore, CaptureModuleSnapshot());
            SetTransientStatus("已合并 " + live.Count + " 个模块", 3f);
        }

        /// <summary>
        /// 求一组点的**凸包**（Andrew 单调链）。返回逆时针排列的顶点。
        ///
        /// 用于合并模块：把几个相邻模块的多边形顶点拢在一起求凸包，
        /// 得到一个把它们都包住的框。
        /// </summary>
        private static List<Vector2> ConvexHull(List<Vector2> points)
        {
            List<Vector2> result = new List<Vector2>();
            if (points == null || points.Count < 3)
            {
                return result;
            }

            List<Vector2> sorted = new List<Vector2>(points);
            sorted.Sort(delegate(Vector2 a, Vector2 b)
            {
                if (!Mathf.Approximately(a.x, b.x))
                {
                    return a.x.CompareTo(b.x);
                }
                return a.y.CompareTo(b.y);
            });

            // 去掉完全重合的点 —— 否则叉积恒为 0，单调链会退化成一条线。
            List<Vector2> unique = new List<Vector2>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                if (unique.Count == 0
                    || (unique[unique.Count - 1] - sorted[i]).sqrMagnitude > 1e-8f)
                {
                    unique.Add(sorted[i]);
                }
            }
            if (unique.Count < 3)
            {
                return result;
            }

            List<Vector2> lower = new List<Vector2>();
            for (int i = 0; i < unique.Count; i++)
            {
                while (lower.Count >= 2
                    && Cross(lower[lower.Count - 2], lower[lower.Count - 1], unique[i]) <= 0f)
                {
                    lower.RemoveAt(lower.Count - 1);
                }
                lower.Add(unique[i]);
            }

            List<Vector2> upper = new List<Vector2>();
            for (int i = unique.Count - 1; i >= 0; i--)
            {
                while (upper.Count >= 2
                    && Cross(upper[upper.Count - 2], upper[upper.Count - 1], unique[i]) <= 0f)
                {
                    upper.RemoveAt(upper.Count - 1);
                }
                upper.Add(unique[i]);
            }

            // 两条链首尾各有一个重复点，去掉。
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            result.AddRange(lower);
            result.AddRange(upper);
            return result;
        }

        /// <summary>三点叉积（正 = 逆时针）。</summary>
        private static float Cross(Vector2 origin, Vector2 a, Vector2 b)
        {
            return (a.x - origin.x) * (b.y - origin.y)
                - (a.y - origin.y) * (b.x - origin.x);
        }

        /// <summary>把几个模块的成员事件一起复制。</summary>
        private void DoModulesCopy(List<TimelineModule> targets)
        {
            multiSelection.Clear();
            selectedEvent = null;
            if (targets == null)
            {
                return;
            }
            EnsureModuleMembersReady();
            for (int m = 0; m < targets.Count; m++)
            {
                TimelineModule module = targets[m];
                if (module == null || !modules.Contains(module))
                {
                    continue;
                }
                foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
                {
                    if (pair.Key != null)
                    {
                        multiSelection.Add(pair.Key);
                    }
                }
            }
            int copied = CopySelection();
            SetTransientStatus(copied <= 0
                ? "这些模块里没有可复制的事件"
                : "已复制 " + copied + " 个事件", 3f);
        }

        /// <summary>把几个模块一起删掉（**只删框，块留着并选中**）。</summary>
        private void DoModulesDelete(List<TimelineModule> targets)
        {
            if (targets == null || targets.Count == 0)
            {
                return;
            }
            EnsureModuleMembersReady();

            List<EditorCommandHistory.ModuleSnapshot> snapshotBefore =
                CaptureModuleSnapshot();

            // 先把成员收进多选 —— 和单模块删除同一个语义。
            multiSelection.Clear();
            for (int m = 0; m < targets.Count; m++)
            {
                TimelineModule module = targets[m];
                if (module == null || !modules.Contains(module))
                {
                    continue;
                }
                foreach (KeyValuePair<LevelEvent, string> pair in module.Members)
                {
                    if (pair.Key != null)
                    {
                        multiSelection.Add(pair.Key);
                    }
                }
                if (module.CollapsedLabel != null)
                {
                    Destroy(module.CollapsedLabel);
                    module.CollapsedLabel = null;
                    module.CollapsedText = null;
                }
                HideCollapsedBar(module);
                modules.Remove(module);
            }

            selectedModules.Clear();
            selectedModule = null;
            selectedModules.Clear();
            foreach (LevelEvent levelEvent in multiSelection)
            {
                selectedEvent = levelEvent;
                break;
            }

            projectDirty = true;
            layoutDirty = true;
            MarkBlocksDirty();

            EditorCommandHistory.RecordModuleChange(RestoreModuleSnapshot, "删除模块",
                snapshotBefore, CaptureModuleSnapshot());
            SetTransientStatus("已删除 " + targets.Count + " 个模块（事件保留）", 3f);
            // 这里以前要记一个帧号让外面那条 Delete 别再删一遍。
            // 现在键盘归属收在 TimelineKeyBinding 一处，这条入口来自右键菜单、
            // 不经过键盘判定，握手整个不需要了。
        }

        /// <summary>某个模块的显示名：没自定义就用「模块 N」。</summary>
        internal string DisplayNameOf(TimelineModule module)
        {
            if (module == null)
            {
                return string.Empty;
            }
            if (!string.IsNullOrEmpty(module.Name))
            {
                return module.Name;
            }
            int index = modules.IndexOf(module);
            return "模块 " + (index < 0 ? 1 : index + 1);
        }

        /// <summary>
        /// 菜单行里用的短名。模块名最多 40 字，整串塞进 168 宽的菜单会顶出去。
        /// </summary>
        private string ShortModuleName(TimelineModule module)
        {
            string name = DisplayNameOf(module);
            if (!string.IsNullOrEmpty(name) && name.Length > 8)
            {
                return name.Substring(0, 8) + "…";
            }
            return name;
        }

        /// <summary>
        /// 把当前布局写进工程文件。返回空串表示成功，否则是失败原因（给弹窗用）。
        /// 写之前先确保位置表是最新的 —— 拖动过但还没重排的那种情况。
        /// </summary>
        internal string SaveProjectRows(string projectPath, string chartName)
        {
            EnsureBlockPlacements();

            // **存之前把身份键重算一遍。**
            //
            // 键里带着"起点时间"和"参数哈希"，而拖动改的正是这两样。用的是
            // 上一次 `RefreshData` 留下的旧键就会把行号存到旧身份下 —— 重开谱面
            // 时键对不上，位置就"自己没了"。
            List<TimelineItem> items = new List<TimelineItem>(blockPlacements.Count);
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement != null && placement.Item != null)
                {
                    items.Add(placement.Item);
                }
            }
            EnsureEventKeys(items);

            var project = new EditorProjectFile.Project { Chart = chartName };
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null
                    || string.IsNullOrEmpty(placement.Item.Key))
                {
                    continue;
                }
                project.Rows[placement.Item.Key] = placement.Row;
            }
            // **模块必须一起写。**
            //
            // 这里原来是只填 Rows 就落盘 —— 因为那时候还没有模块。加了模块之后
            // 忘了这一句的话，每存一次排版就把所有模块抹掉，而用户完全察觉不到
            // （界面上模块还好好的，重开谱面才没）。
            WriteModulesTo(project);
            string error = EditorProjectFile.Save(projectPath, project);
            if (string.IsNullOrEmpty(error))
            {
                // 存下去了，「未保存」的标记跟着清掉。
                projectDirty = false;
                Main.Logger.Log("[工程] 保存 " + project.Rows.Count + " 条位置记录：" + projectPath);
            }
            return error;
        }

        /// <summary>上一次自动保存的时刻（`Time.unscaledTime`）。</summary>
        private float lastAutoSaveTime;

        /// <summary>
        /// 工程脏了之后，安静一会儿就自动写盘。
        ///
        /// **为什么需要它：** 部署脚本是 `taskkill` 硬杀游戏，`SaveProjectBeforeQuit`
        /// 那条优雅退出的自动保存永远不会触发。模块只在内存里，一次重启全丢 ——
        /// 实测连画几轮之后工程文件里 `0 个模块`，用户看着像"右键菜单坏了"，
        /// 其实是模块根本没存下来。
        ///
        /// **为什么是"安静一会儿"而不是每帧：** 拖动时 `projectDirty` 一直是 true，
        /// 每帧写盘会卡。等 2 秒没新改动再写，既跟得上又不打断操作。
        ///
        /// 只在**已经有工程文件**时写：这张谱还没有工程就什么都不做 ——
        /// 自动建工程目录超出了"自动保存"该做的事。
        /// </summary>
        private void TickAutoSaveLayout(float now)
        {
            if (!projectDirty)
            {
                lastAutoSaveTime = now;
                return;
            }
            if (now - lastAutoSaveTime < AutoSaveIdleSeconds)
            {
                return;
            }
            lastAutoSaveTime = now;

            string chartPath = EditorProjectSession.GetCurrentLevelPath();
            if (string.IsNullOrEmpty(chartPath))
            {
                return;
            }
            if (EditorProjectFile.FindProjectFile(chartPath) == null)
            {
                // 没有工程文件：不自动建。用户得先切到编辑模式建一个。
                return;
            }
            string directory = EditorProjectFile.GetProjectDirectory(chartPath);
            string fileName = System.IO.Path.GetFileNameWithoutExtension(chartPath)
                + EditorProjectFile.FileExtension;
            string error = SaveProjectRows(
                System.IO.Path.Combine(directory, fileName),
                System.IO.Path.GetFileName(chartPath));
            if (!string.IsNullOrEmpty(error))
            {
                Main.Logger.Warning("[工程] 自动保存失败：" + error);
                return;
            }
            Main.Logger.Log("[工程] 自动保存 " + modules.Count + " 个模块");
        }

        /// <summary>布局改动停手多久之后自动存盘（秒）。</summary>
        private const float AutoSaveIdleSeconds = 2f;

        /// <summary>
        /// 保存工程（开发期挂在 `Ctrl+Shift+S` 上）。
        /// 路径按约定算：`<谱面目录>/<谱面名>_AES/<谱面名>.aesprj`。
        ///
        /// 现在只写一条日志 —— 保存成功的提示、未保存的拦截，那些跟菜单栏一起做。
        /// </summary>
        private void SaveProjectInteractive()
        {
            string chartPath = EditorProjectSession.GetCurrentLevelPath();
            if (string.IsNullOrEmpty(chartPath))
            {
                Main.Logger.Warning("[工程] 拿不到谱面路径，没保存。");
                return;
            }
            string directory = EditorProjectFile.GetProjectDirectory(chartPath);
            string fileName = System.IO.Path.GetFileNameWithoutExtension(chartPath)
                + EditorProjectFile.FileExtension;
            string projectPath = System.IO.Path.Combine(directory, fileName);
            string error = SaveProjectRows(projectPath, System.IO.Path.GetFileName(chartPath));
            if (!string.IsNullOrEmpty(error))
            {
                Main.Logger.Warning("[工程] 保存失败：" + error);
            }
        }

        /// <summary>旧菜单入口已停用；同格 actions 的先后决定事件覆盖语义，不随行号改写。</summary>
        internal string WriteActionOrderInteractive()
        {
            const string message = "此功能已停用：actions 的先后决定事件效果，时间轴行号只用于排版";
            Main.Logger.Log("[工程] " + message);
            return message;
        }

        /// <summary>
        /// 丢掉工程里存的位置，强制整张**重新自动装箱**。
        /// 「工程 → 重置时间轴排版」用它。
        ///
        /// 两个字段都要清：`projectRows` 是那份表，`placementsChart` 是
        /// 「已经认过谱面了」的标记 —— 只清前者的话，下一次
        /// `EnsureBlockPlacements` 会认为"还是同一张谱"、只按事件重绑旧位置，
        /// 等于什么都没发生。
        ///
        /// **模块整体不动**（用户 2026-12-11 的要求）：先把成员当前的行号记下来，
        /// 装箱时原样占住 —— 重置只重排不在任何模块里的事件。模块框的位置本来
        /// 就只跟多边形走，不会被重排改写。
        /// </summary>
        internal void ResetPlacementsToAuto()
        {
            EnsureModuleMembersReady();
            pendingFixedModuleRows = CaptureModuleMemberRows();

            projectRows = null;
            placementsChart = null;
            // **必须强制走重排。**
            //
            // 判据是「按路径认还是不是同一张谱」，而重置排版时路径根本没变 ——
            // 不清这个标志的话会走 `RebindBlockPlacements`（按事件搬旧位置），
            // 等于什么都没重置，清掉 `projectRows` 也白搭。
            forcePlacementRebuild = true;
            blockPlacements.Clear();
            // 整张重排，之前删掉那些事件的行号对新布局没有意义。
            removedRows.Clear();
            EnsureBlockPlacements();
            // **立刻算出最终排布，不留给下一次重绑。**
            //
            // 原来 `repackOnNextRebuild` 要等下一次数据刷新才消费 —— 重置完
            // 过一会儿（编辑一下 / 撤销一下）整张又按类型重排一次，模块被再搬
            // 一次，用户看到的就是"重置后模块又跑了"。
            // 现在当场排完并清掉标记；成员行号由 `pendingFixedModuleRows` 锁住。
            if (blockPlacements.Count > 0)
            {
                RepackRowsByTypePriority();
                repackOnNextRebuild = false;
            }
            // 整张重排过了：每个块的行号和纵向位置全变了，块绑定必须立即重刷
            // （这符合规格里"布局重排要置脏"，别依赖 30 帧兜底）。
            MarkBlocksDirty();
            // 整张重排过了，这就是一份没存过的新布局。
            projectDirty = true;
        }

        /// <summary>
        /// 模块成员当前所在的行号（事件 → 行）。重置排版时用来把模块"锁"在原位。
        /// </summary>
        private Dictionary<LevelEvent, int> CaptureModuleMemberRows()
        {
            Dictionary<LevelEvent, int> rows = null;
            for (int i = 0; i < modules.Count; i++)
            {
                TimelineModule module = modules[i];
                if (module == null)
                {
                    continue;
                }
                foreach (LevelEvent levelEvent in module.Members.Keys)
                {
                    if (levelEvent == null)
                    {
                        continue;
                    }
                    BlockPlacement placement = FindPlacementForEvent(levelEvent);
                    if (placement == null)
                    {
                        continue;
                    }
                    if (rows == null)
                    {
                        rows = new Dictionary<LevelEvent, int>(
                            ReferenceComparer<LevelEvent>.Instance);
                    }
                    rows[levelEvent] = placement.Row;
                }
            }
            return rows;
        }

        private void EnsureBlockPlacements()
        {
            // **谱面换了就重新认工程。**
            //
            // 这个方法是每帧都跑的，所以这里只能比路径、不能每次读盘。
            // 路径变了（打开了别的谱面）才去工程目录找一次 —— 找到就把位置表装进来，
            // 找不到就是「这张谱还没做过工程」，整张自动装箱。
            //
            // **空路径不算"变了"**：`GetCurrentLevelPath()` 在场景切换的中间态
            // 会返回 null（它自己的注释就写着这事）。一旦让 null 覆盖掉记下的路径，
            // 下一帧拿到真路径时又会被判成"换谱面了" → `placementsChart` 清掉 →
            // 整张重新自动装箱，**玩家摆好的位置（含刚撤销回去的）当场没了**。
            // 实测症状就是「拖到第 6 行、撤销回到第 1 行，一眨眼又跑到第 2 行」。
            string chartPath = EditorProjectSession.GetCurrentLevelPath();
            bool sameChart;
            if (string.IsNullOrEmpty(chartPath))
            {
                // 场景切换的中间态拿不到路径 —— **当作还是同一张谱**，
                // 别趁这一下重排（那会把玩家摆好的位置冲掉）。
                sameChart = true;
            }
            else
            {
                sameChart = string.Equals(projectChartPath, chartPath,
                    StringComparison.OrdinalIgnoreCase);
                if (!sameChart)
                {
                    projectChartPath = chartPath;
                    LoadProjectRows(chartPath);

                    // **换谱面了：旧谱的位置表对新谱没有意义。**
                    //
                    // 不清掉的话，下面那句「blockPlacements.Count > 0 就走重绑」
                    // 会让新谱的事件去套旧谱的行号；套不上的一律 `++maxRow`
                    // 补到最下面 —— 表现就是「一换谱面排版就乱」。
                    //
                    // 清掉之后，下面「还没排过版就先确认清单是最新的」那道检查
                    // 才会生效：新谱的事件清单还没刷进来时先不排，等刷好再排。
                    blockPlacements.Clear();
                    // 换谱面了：上一张谱里删掉那些事件的行号不能套到新谱上。
                    removedRows.Clear();

                    // 换了一张谱：排完版后横向缩放重新给到最大。
                    pendingZoomToMaximum = true;
                }
            }

            // **清单取自全部车道，不按车道可见性过滤。**
            //
            // 原来取的是一份"只拼可见车道"的清单。于是关掉一个车道，
            // 那些事件就从清单里消失 —— `RebindBlockPlacements` 找不到它们，把行号
            // 丢了；再打开时按 `++maxRow` 补到最底下。玩家摆好的位置当场作废。
            //
            // 位置是玩家的资产（自动排列只在初次加载谱面跑一次），所以清单必须完整。
            // "看不见"改在 `CollectBlocks` 里滤 —— 那只是画不画的问题。
            //
            // **缓存 `ordered`**：谱面没变（`dataFingerprint` 没动）时，这份按
            // SourceOrder 排序的全量清单上一帧是什么、这一帧还是什么。原来每帧
            // 重新拼 + 排序 3000 个引用，实测占掉时间轴每帧 2.7ms 里的大头。
            //
            // **失效判据是 `laneItemsVersion`，不是 `dataFingerprint`。**
            // 原来是按指纹判，理由是「指纹变了 = `RefreshData` 重建过 `laneItems`」。
            // 那个等价不成立：**重建 `laneItems` 不等于谱面变了** ——
            // 换配色 / 调块透明度走的是 `RefreshData(true)`，谱面一个字节没动，
            // 指纹当然还是老值。于是这份缓存带着上一批 `TimelineItem`
            // （旧颜色）活下来，`RebindBlockPlacements` 的 `SamePlacementOrder`
            // 按引用一比「完全一样」就早退，位置表继续握着旧 item，
            // `CollectBlocks` 抄到的是旧 `BlockColor` ——
            // 表现就是「设置页里点了颜色，时间轴不变」。
            // 版本号由 `RefreshData` 每次重建 `laneItems` 时自增，
            // 只跟「清单被换掉」有关，不跟谱面有没有变有关。
            // 首次（cachedOrderedValid == false）先强制拼一次。
            if (!cachedOrderedValid || cachedOrderedLaneVersion != laneItemsVersion)
            {
                cachedOrdered.Clear();
                for (int lane = 0; lane < LaneCount; lane++)
                {
                    cachedOrdered.AddRange(laneItems[lane]);
                }
                // 上面是按车道拼的，不是文件序 —— 必须按 SourceOrder 重排。
                cachedOrdered.Sort(delegate(TimelineItem a, TimelineItem b)
                {
                    return a.SourceOrder.CompareTo(b.SourceOrder);
                });

                // 身份要在**按时间重排之前**算好 —— 再往下 `ordered` 就被按时间排序了。
                EnsureEventKeys(cachedOrdered);

                cachedOrderedLaneVersion = laneItemsVersion;
                cachedOrderedValid = true;
            }
            List<TimelineItem> ordered = cachedOrdered;

            // **工程认不出来，就当没有工程。**
            //
            // 工程的键是「类型:格:时间:参数」，而时间/参数这两段跟着代码版本走
            // （早期构建只存了「类型:格:序号」三段）。格式一变，旧文件**一个键都
            // 对不上** —— 玩家的摆放被静默丢掉，界面上只表现为"排版不对"。
            //
            // 更糟的是 `projectRows != null` 会让下面那条
            // 「还没有工程时，BPM 变了就重排一次」的防护失效：第一次装箱要是读到
            // 了上一张谱残留的 BPM，排错之后就**再也不会自己纠正**。
            //
            // 判据取「一条都对不上」：只要还有一条能对上，就说明这份工程是有用的，
            // 玩家的位置照旧保留（哪怕谱面改过、只剩一部分能认）。
            // 真的一条都对不上时，它本来也提供不了任何位置。
            if (projectRows != null && projectRows.Count > 0)
            {
                bool anyProjectRowMatched = false;
                for (int i = 0; i < ordered.Count; i++)
                {
                    TimelineItem candidate = ordered[i];
                    if (candidate != null && !string.IsNullOrEmpty(candidate.Key)
                        && projectRows.ContainsKey(candidate.Key))
                    {
                        anyProjectRowMatched = true;
                        break;
                    }
                }
                if (!anyProjectRowMatched)
                {
                    Main.Logger.Log("[工程] 位置记录一条都对不上（" + projectRows.Count
                        + " 条）：" + projectChartPath + " —— 按没有工程处理，重新自动排版");
                    projectRows = null;
                    if (owner != null)
                    {
                        owner.SetTransientStatus("工程的位置记录与当前版本不兼容，已重新自动排版", 5f);
                    }
                }
            }

            scnEditor editor = scnEditor.instance;
            object chart = editor == null ? null : editor.levelData;

            // **清单必须和谱面对得上，否则不许排版。**
            //
            // 实测（大谱首次打开）：自动排版拿的是上一次 `RefreshData` 留下的清单 ——
            // 那张谱实际有 2826 个事件，清单里只有 357 个（打开过程中事件是边填边长的，
            // 每 0.5 秒才刷一次）。剩下的两千来个后来才被刷新进来，走
            // `RebindBlockPlacements` 的「新事件」分支被 `++maxRow` 补到最下面 ——
            // 用户看到的就是「首次打开排版有问题」。
            //
            // 所以：**还没有位置表**（= 这张谱还没排过版）时，先比一次指纹；
            // 对不上就先刷新、这一帧先不排，下一帧拿新清单再来。
            // 只有在"第一次排"这一步做，正常拖动 / 编辑时每帧都会走原来的分支。
            if (blockPlacements.Count == 0 && editor != null)
            {
                int currentFingerprint = ComputeDataFingerprint(editor);
                if (!dataFingerprintValid || currentFingerprint != dataFingerprint)
                {
                    RefreshData(true);
                    return;
                }
            }

            // **数量对得上、而且还是同一张谱面 —— 就只重新绑定，不重排。**
            //
            // 这里踩过大坑：原来判的是"手上这个块还在清单里"，而时间轴的清单
            // 在**每次重新分析谱面时都会整个重建**（TimelineItem 换成一批新对象）。
            // 于是那个判据每帧为假 → 每帧重排 → **玩家刚拖的块当场被抹平**，
            // 表现就是"拖不动"。（清单重建和"换谱面"是两回事，分开判。）
            // **同一张谱面：只重新绑定，绝不重排。**
            //
            // 判据不能看数量。实测日志里数量在 395/396 之间来回跳（事件集合
            // 每帧重建时偶尔差一个），那时按数量判就会**每跳一次重排一次** ——
            // 玩家摆好的布局被反复冲掉，还白跑几百次。
            // 现在不管数量变没变，都按事件把旧位置搬过去。
            // **按路径认「还是不是同一张谱」，不按 `levelData` 对象。**
            //
            // 撤销会把 `levelData` 换成新对象（它恢复的就是整套谱面状态），
            // 按对象认的话每次撤销都被判成"换谱面"→ 下面整张重新装箱，
            // 玩家摆好的位置**连同刚撤销回去的那个**当场被冲掉。
            // 实测症状：拖到第 6 行、撤销回到第 1 行，一眨眼又跑到第 2 行
            // （第 2 行正是自动装箱会给它的位置）。
            // **排得太早、BPM 还没定下来的那一次，要跟着重排。**
            //
            // 装箱的「占位时长」= max(最小块宽, 事件时长) 换算成秒，而换算要除以 BPM
            // —— 也就是占位固定从 0.8 拍起步。可打开谱面的头几帧里 `levelData.bpm`
            // 还是**上一张谱残留的值**：实测这张谱真实 BPM 123.333，首次装箱读到的是
            // 160。占位算错，行数和排布就跟着错 —— 同一张谱、同样的块和时间，
            // 实测一次 90 行、一次 93 行，样子完全不同。
            //
            // 而且它**排完就再也不会自己纠正**，只能靠玩家手动重置排版 —— 那正是
            // 「首次进去排版乱、重置一下就对了」的由来（玩家以为两条路不同，其实是
            // 同一条路、只是喂进去的 BPM 一个有对一个错）。
            //
            // 所以：只要**还没有工程**（布局还是我们自动生成的、没被玩家的位置覆盖
            // 过），发现 BPM 变了就重排一次。**有工程之后一律不碰** —— 位置是玩家的
            // 资产，好坏都听文件里的（见 `LoadProjectRows` 那段）。
            if (projectRows == null && autoArrangedBpm > 0f
                && Mathf.Abs(ChartBpm - autoArrangedBpm) > 0.5f)
            {
                forcePlacementRebuild = true;
            }

            if (!forcePlacementRebuild && sameChart && blockPlacements.Count > 0)
            {
                // **成员不跟位置走。** 重绑只搬行号 / 时间，不改归属 ——
                // 成员是显式引用集合，拖动块、缩放、改参数都不碰它。
                // （以前这里要置脏整表重建，那正是"缩放一变成员就漂"的来源。）
                RebindBlockPlacements(ordered);
                return;
            }
            // 强制重排是一次性的：这次用掉就清掉，别让它一直生效
            // （那样每帧都会重排，玩家拖好的位置会被反复冲掉）。
            forcePlacementRebuild = false;
            repackOnNextRebuild = true;

            placementsChart = chart;
            blockPlacements.Clear();

            // **初次排列：按时间装箱，每一块都贴到最上面那个放得下的行。**
            //
            // 目标是**一屏能看全整张谱**，而且**不留空**：
            //
            //   · 原来是一块一行 —— 400 个块就是 400 行，一屏只看得见十来个。
            //   · 中间试过"按类别分段"（装饰物一段、运镜一段…），但那和"不留空"
            //     是互斥的：某一类如果只在谱面开头出现，它那一段到中后段就整片
            //     空着，而别的类的块明明可以挪上来，却被类压在下面十几行。
            //   · 现在只按时间装箱：时间上不重叠的块共用一个行，每个块都放进
            //     **第一个此刻空着的行**。纵向高度 = 同时重叠的事件数。
            //
            // 只影响**初次**排列：玩家自己拖过的位置由 `RebindBlockPlacements`
            // 按事件搬过去，一个都不动。
            ordered.Sort(CompareInitialPlacement);
            AssignInitialRows(ordered);
            placementArranges++;
            // 记下这次用的是哪个 BPM —— 它要是和真实值不一样（谱面还没加载完就读了），
            // 下一帧会被上面那段补一次重排。见 `autoArrangedBpm` 的说明。
            autoArrangedBpm = ChartBpm;

            // 排版完成 = BPM 已经是这张谱的真实值，这时才能安全地把缩放拉到最大。
            // **只动横向（X），行高（Y）保持用户自己的设置。**
            if (pendingZoomToMaximum)
            {
                pendingZoomToMaximum = false;
                pixelsPerSecond = MaximumPixelsPerSecond;
                viewStartTime = 0f;
                ClampViewStart();
                UpdateZoomText();
            }

            // 块刚全部重新装箱 —— 位置变了，但**归属不变**（成员是显式集合）。
        }

        /// <summary>
        /// 把排好序的清单摆成"每个行一串在时间上不相撞的块"。
        ///
        /// 贪心装箱（first fit）：清单已按**时间升序**排好，所以每个块只要找
        /// 第一个"已占用到的时间 ≤ 它的起点"的行放进去就行；**都放不下**才新开一行。
        /// 于是每一块都贴在"最上面那个此刻放得下的行"上，纵向高度 = 谱面里同时
        /// 重叠的事件数 —— 不会出现"上面空着一大片、块却压在下面十几行"。
        ///
        /// **新加的事件也走同一套**：从上往下找到第一个空位就放下，
        /// 不特意堆到最下面，也不抢视口滚过去。
        ///
        /// 零长事件也要占地方，**而且占多少要按"画出来多宽"算**（见下）。
        /// </summary>
        /// <returns>用掉的行数 —— 打日志用（想一屏看全，就靠这个数衡量）。</returns>
        private int AssignInitialRows(List<TimelineItem> ordered)
        {
            // 每个行"已经占到哪个时间"。行号就是下标 —— 从 0 开始，
            // 所以"找第一个放得下的"天然就是"贴到最上面"。
            var rowEnds = new List<float>();

            // 工程行号也按「一个身份只认领一次」用 —— 见下面读取行号那段的说明。
            var claimedProjectKeys = new HashSet<string>();

            // **占位时间按画出来的宽度换算，不能用一个名义的常数。**
            //
            // 画的时候块有个最小宽度（`BlockMinWidth`，64 像素），零时长的事件
            // 也画这么宽。所以两个相距 0.1 秒的点事件要是放进同一行，画出来就是
            // 两个 64 像素的块叠在一起 —— 用户看到的就是"很多块重叠了"。
            //
            // **按最小缩放（最挤的情况）算占位**，不是按当前缩放。
            //
            // 这样之后不管用户怎么缩，块之间的间距只会更大、不会更小 ——
            // 永远不会叠。所以「缩放时重排」那条路就不需要了，
            // 玩家摆好的位置从头到尾都是他自己的。
            // 代价是行数按最坏情况给（缩放下限越大，这个数越小）。
            float speed = MinimumPixelsPerSecond;

            // 「重置时间轴排版」锁住的模块成员行号。**只读** ——
            // 真正生成最终排布的是 `RepackRowsByTypePriority`（下一次重绑时跑），
            // 由它消费并清空。这里先用同一份锁让中间态也是对的。
            Dictionary<LevelEvent, int> fixedRows = pendingFixedModuleRows;

            // **先把成员占的行走一遍。** 非成员块在时间上可能排在成员前面，
            // 等轮到成员才占位就晚了 —— 前面那些块已经塞进这一行。
            if (fixedRows != null)
            {
                for (int i = 0; i < ordered.Count; i++)
                {
                    TimelineItem item = ordered[i];
                    int fixedRow;
                    if (item.Event == null
                        || !fixedRows.TryGetValue(item.Event, out fixedRow)
                        || fixedRow < 0)
                    {
                        continue;
                    }
                    float fixedPixels = TimelineBlockGeometry.DrawnWidth(
                        item.Duration, speed);
                    float fixedEnd = item.StartTime + (fixedPixels + BlockGap) / speed;
                    while (rowEnds.Count <= fixedRow)
                    {
                        rowEnds.Add(float.NegativeInfinity);
                    }
                    rowEnds[fixedRow] = Mathf.Max(rowEnds[fixedRow], fixedEnd);
                }
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                TimelineItem item = ordered[i];
                float start = item.StartTime;

                // 画出来的宽度（像素）再换回秒，末尾补一道 `BlockGap` 的缝，
                // 免得两个正好贴着的块画出来连成一条。
                float drawnPixels = TimelineBlockGeometry.DrawnWidth(
                    item.Duration, speed);
                float end = start + (drawnPixels + BlockGap) / speed;

                int row = -1;

                // **模块成员：保持当前行号不动。**
                //
                // 「重置时间轴排版」只重排不在任何模块里的事件（用户 2026-12-11）。
                // 先把成员的行号占住，后面的 first-fit 会绕开它们；
                // 模块框的位置本来就只跟多边形走，不会被重排改写。
                int fixedRow;
                if (fixedRows != null && item.Event != null
                    && fixedRows.TryGetValue(item.Event, out fixedRow) && fixedRow >= 0)
                {
                    row = fixedRow;
                    while (rowEnds.Count <= row)
                    {
                        rowEnds.Add(float.NegativeInfinity);
                    }
                    rowEnds[row] = Mathf.Max(rowEnds[row], end);
                }
                else
                {
                    // **工程里存了这一块的行号就用它。** 位置是玩家的资产 ——
                    // 只有他没摆过的（新加的事件、或者名册对不上的）才轮到自动装箱。
                    //
                    // （这里曾经试过"行号会撞就退到 first-fit"的避让，撤掉了：它没能消掉
                    // 工程里已有的重叠，还把行数从 300 撑到 764、被自动保存写回工程，
                    // 越修越坏。工程要是坏的，正路是让用户按「重置排版」重建。）
                    //
                    // **同一个身份只让认领一次**（同 `RebindBlockPlacements` 里那条）：
                    // 工程里存着两个一模一样的事件时，两条记录的身份键相同，照搬会叠在
                    // 同一行。第二个起改走下面的 first-fit。
                    int saved = -1;
                    bool savedUsable = projectRows != null && !string.IsNullOrEmpty(item.Key)
                        && claimedProjectKeys.Add(item.Key)
                        && projectRows.TryGetValue(item.Key, out saved) && saved >= 0;
                    if (savedUsable)
                    {
                        row = saved;
                        // 把这一行的「已占到哪」推到这一块之后，后面那些没存行号的块
                        // 才不会撞进同一行。和已有值取 Max，是为了不把那一行更晚的占用拉回来。
                        while (rowEnds.Count <= row)
                        {
                            rowEnds.Add(float.NegativeInfinity);
                        }
                        rowEnds[row] = Mathf.Max(rowEnds[row], end);
                    }
                    else
                    {
                        // 从上往下找第一个放得下的行（first fit）——
                        // 每一行记的是"已经占到哪个时间"，占到的时间早于本块起点就能放。
                        int candidate = 0;
                        while (candidate < rowEnds.Count && rowEnds[candidate] > start)
                        {
                            candidate++;
                        }
                        if (candidate == rowEnds.Count)
                        {
                            rowEnds.Add(end);
                        }
                        else
                        {
                            rowEnds[candidate] = end;
                        }
                        row = candidate;
                    }
                }

                blockPlacements.Add(new BlockPlacement
                {
                    Item = item,
                    Row = row,
                    Time = item.StartTime
                });
            }

            return rowEnds.Count;
        }

        /// <summary>
        /// 同一张谱面里事件集合变了（加了一个、删了一个、或者清单被整个重建）：
        /// **按事件把旧的行/时间搬过去，玩家摆过的一个都不动。**
        ///
        /// 新出现的排到末尾（用文件顺序当行号），消失的直接丢掉。
        /// 清单顺序仍然按 `SourceOrder` 排 —— 这样和"一块一行"的初始排列一致，
        /// 索引也就稳定，拖动中的 Id 不会指到别的块上。
        /// </summary>
        /// <summary>
        /// 粘贴出来、还没定行的那些事件。
        ///
        /// **为什么不能记行号、也不能用"下一次重绑用"的单值字段：**
        /// 粘贴之后要过几帧新事件才进 `ordered`（求值器重建是异步的），
        /// 中间任何一次重绑都会把单值消耗掉 —— 等新事件真到了它已经是 0。
        /// 实测症状：粘一次还行，**粘几次就全堆到最下面**。
        ///
        /// 而**行号也不能在粘贴那一刻算**：那时新块还不在 `blockPlacements` 里，
        /// 拿它自己的时间去问「这一段时间最底是第几行」根本问不到（上一版就是
        /// 这样算错的，落到了全谱末尾）。
        ///
        /// 所以这里只记"哪些事件是粘贴出来的"，**行号留到重绑时现算** ——
        /// 那一刻其他块都已经定好位，算出来的才是真·这一段的下方。
        /// </summary>
        private readonly HashSet<LevelEvent> pendingPasteEvents =
            new HashSet<LevelEvent>(ReferenceComparer<LevelEvent>.Instance);

        /// <returns>true = 位置表真的动过。**模块成员不再跟它联动** ——
        /// 成员是显式引用集合，重绑只搬位置。</returns>
        private bool RebindBlockPlacements(List<TimelineItem> ordered)
        {
            // **一模一样就一个字都别动。**
            //
            // 这个方法每一帧都会被 `EnsureBlockPlacements` 调到（谱面没变也调）。
            // 重建一次就有两个副作用，而且都不报错、只表现为"手感不对"：
            //   · `PreviewDuration` **没被带过去**（那是新对象，默认 NaN）——
            //     拉动块两端时画布没有实时预览，松手才跳；
            //   · `Id` 是位置表里的下标，重建等于把 ID 重发一遍。顺序本来
            //     是确定的，但 `List.Sort` 对**相同的 `SourceOrder` 不保证稳定**，
            //     一有并列就可能逐帧抖，`Id` 跟着指到别的块上。
            // 没变就早退，这两个问题一起消失。
            if (SamePlacementOrder(ordered))
            {
                return false;
            }

            // **按事件身份（`Key`）搬位置，不是按 `LevelEvent` 对象。**
            //
            // 这里是"再打开事件全没了"的根因：谱面一重新分析，`LevelEvent` 就换成
            // 一批新对象，按对象匹配**全部对不上**，于是每个块都被当成"新事件"、
            // 逐个 `++maxRow` —— 行号一路涨到几百，块全被排到下面很远的行上。
            // 而 `Ctrl+Shift+S` 存的就是这份被撑坏的表。
            var times = new Dictionary<string, float>();
            // **旧行号再按「位置」存一份**，给下面"键对不上"时兜底。
            //
            // 为什么要它：键里含参数（为了分开"同格、同类型、同时刻"的多个事件，
            // 比如同一格上叠着的几个滤镜），而**改参数会让键变** —— 只按键找的话，
            // 改一个透明度那一块就"找不到"、被补到最下面，看着就是"改个参数块就跑了"。
            // 按位置兜底之后它保持原样，那个矛盾就不存在了。
            // 旧表的行号按**身份键的前三段**（类型:格:时间）分组排队。
            //
            // **为什么不按键、也不按下标：**
            //   · 只按键 —— 键的第四段是参数，一改参数键就变，"找不到"就被补到
            //     最下面（用户看到的是"改个透明度块就跑了"）；
            //   · 只按下标 —— 清单长度一变（加了事件）下标就整体错位，新加的块会
            //     套用别人的行号、挤在同一行。实测就是这么叠的：
            //     「行0 时间 3.84 vs 3.84 身份相同=否」——身份不同却撞在一行。
            //
            // 按**前三段**排队，三种情况一次都照顾到：
            //   · 改过参数的块，前三段没变 → 照样认得出，位置保住；
            //   · 真·新事件的前缀在旧表里没有 → 补到最下面；
            //   · 一模一样的那对（前三段当然也一样）→ 一人领一个旧行号，
            //     旧表里只有一个的话，第二个自然去补 → 不会再叠。
            var oldRowsByPrefix = new Dictionary<string, Queue<int>>();

            // **再按事件对象存一份行号**，给「身份键的前三段也被改掉」的情况兜底。
            //
            // 键的前三段是 `类型 : 格 : 起点时间`，而**横向拖动改的正是后两样**。
            // 松手提交后谱面指纹变化、下一次轮询重建 `TimelineItem`，重算出来的
            // 键就再也对不上旧表 —— 于是走到下面那句 `row = ++maxRow`，
            // 块当场掉到最下面一行。用户看到的就是「拖完 Y 轴突然往下跳很多」。
            //
            // 增量刷新时事件对象是**同一批**（`RefreshData` 只是重新遍历
            // `editor.events`），所以按引用能精确认回来。只有撤销 / 换谱面那种
            // 整体替换才会认不出，那时照旧补到最下面。
            var oldRowsByEvent = new Dictionary<LevelEvent, int>(ReferenceComparer<LevelEvent>.Instance);
            int maxRow = -1;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null)
                {
                    continue;
                }
                // 事件对象 → 旧行号。键可能是空的（还没算出身份），
                // 但对象本身照样能用来认「这是同一个事件」。
                if (placement.Item.Event != null)
                {
                    oldRowsByEvent[placement.Item.Event] = placement.Row;
                }
                string oldKey = placement.Item.Key;
                if (string.IsNullOrEmpty(oldKey))
                {
                    continue;
                }
                times[oldKey] = placement.Time;

                string prefix = KeyPrefix(oldKey);
                Queue<int> queue;
                if (!oldRowsByPrefix.TryGetValue(prefix, out queue))
                {
                    queue = new Queue<int>();
                    oldRowsByPrefix[prefix] = queue;
                }
                queue.Enqueue(placement.Row);

                if (placement.Row > maxRow)
                {
                    maxRow = placement.Row;
                }
            }

            blockPlacements.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                TimelineItem item = ordered[i];
                int row = -1;
                float time = item.StartTime;

                // **先按事件对象认。** 同一个对象就是同一个事件，比身份键更准：
                // 键里带着格和时间，而拖动 / 改格刚好会改掉它们（见上面那段说明）。
                if (item.Event != null)
                {
                    int oldRow;
                    if (oldRowsByEvent.TryGetValue(item.Event, out oldRow))
                    {
                        row = oldRow;
                        // 一个事件只领一次，领完就摘掉。
                        oldRowsByEvent.Remove(item.Event);
                    }
                }

                if (row < 0 && item.Event != null)
                {
                    // **刚才被删掉、现在又回来了的事件。**
                    //
                    // 撤销插回的就是当初删掉的那个对象（见 `RemoveEvents`），
                    // 所以能按引用认出来，把它原来的行号还给它。
                    //
                    // **必须排在前缀兜底之前。** 这里是按**对象引用**查的，
                    // 精确到"就是这一个事件"；而前缀是 `类型:格:时间`，
                    // 同一格同一时刻的一批同类事件（比如叠着的几个 SetFilter）
                    // 前缀完全一样，队列里排的是**别人的行号**。
                    //
                    // 实测（多选删除 → 撤销）：记住 4 个行号，只领回 2 个 ——
                    // 另外两个被前缀队列抢先领走了别人的行，真正的主人排在
                    // 后面时 `RowIsOccupied` 还查不到它（那块还没摆），于是
                    // 主人被挤到最下面。用户看到的就是「撤回了一部分、位置乱飞」。
                    int restoredRow;
                    if (removedRows.TryGetValue(item.Event, out restoredRow))
                    {
                        row = restoredRow;
                        removedRows.Remove(item.Event);
                        if (row > maxRow)
                        {
                            maxRow = row;
                        }
                    }
                }

                if (row < 0 && !string.IsNullOrEmpty(item.Key))
                {
                    Queue<int> queue;
                    if (oldRowsByPrefix.TryGetValue(KeyPrefix(item.Key), out queue)
                        && queue.Count > 0)
                    {
                        row = queue.Dequeue();
                        // 时间只认**同一个身份**记下的那个；前缀对上但身份变了
                        // （改过参数）就用它这次算出来的起点。
                        float savedTime;
                        if (times.TryGetValue(item.Key, out savedTime))
                        {
                            time = savedTime;
                        }

                        // **前缀领到的行号可能已经被别人占了 —— 那就不能用。**
                        //
                        // 前缀是 `类型:格:时间`，而**粘贴出来的新事件前三段和原事件
                        // 一模一样**。原事件在第 1 步已经按对象认回了自己的行号，
                        // 而前缀队列是**独立的一份**、不会因为它被领走而消耗 ——
                        // 于是这里把同一个行号又发给新块，两块当场叠在一起。
                        //
                        // 上面那段注释里「第二个自然去补 → 不会再叠」的推理只在
                        // 「新块是旧块的替代」时成立；粘贴是**净增**，前提不成立。
                        if (RowIsOccupied(item, row))
                        {
                            row = -1;
                        }
                    }
                }

                if (row < 0 && item.Event != null
                    && pendingPasteEvents.Remove(item.Event))
                {
                    // **粘贴出来的块：行号在这里现算。**
                    //
                    // 粘贴那一刻还算不了 —— 那时它自己都还没进 `blockPlacements`，
                    // 拿它自己的时间去问"这一段最底是第几行"问不到（上一版就是
                    // 这样算错的，落到了全谱末尾）。
                    // 现在这个位置表里前面那些块**已经定好位**了，算出来才准。
                    row = BottomRowNear(item);
                }

                // ----------------------------------------------------------
                // **唯一的行号出口。**
                //
                // 走到这里 `row` 可能来自五条完全不同的路：
                //   ① `oldRowsByEvent`  —— 按事件对象认回的旧行号
                //   ② `removedRows`     —— 撤销时还回去的行号
                //   ③ `oldRowsByPrefix` —— 按「类型:格:时间」队列认领的行号
                //   ④ `BottomRowNear`   —— 粘贴时现算的"这一段下面"
                //   ⑤ `-1`              —— 真·新块，还没定行
                //
                // **最后这条 `FirstFreeRow` 是它们共同的汇合点。**
                // 以前每条路自己判（或者干脆不判），于是每加一个功能就多一处
                // 漏判：改了三回分别落在三条不同的路上，用户看到的就是
                // 「这类问题怎么老修不完」。
                //
                // 现在不管上面算出什么，都在这儿过一遍"这一行现在还空不空"：
                //   · 5 条路给出的行号如果空着 → 原样采用（尊重玩家摆好的位置、
                //     尊重粘贴的"落在这一段下面"）；
                //   · 一旦撞了 → 从这个行号往下找第一个空位。
                //
                // 判据只有一条，就是 `RowIsOccupied`：**同一行 + 画出来的像素相交**。
                // 以后新增任何"给块定行"的功能，只要走这里就不会叠。
                // ----------------------------------------------------------
                int desiredRow = row;
                row = FirstFreeRow(item, row < 0 ? 0 : row);
                if (desiredRow >= 0 && row != desiredRow)
                {
                    Main.Logger.Log("[排版] 行 " + desiredRow + " 已占用，"
                        + item.Name + " 格" + item.FloorId + " 改放第 " + row + " 行");
                }
                if (row > maxRow)
                {
                    maxRow = row;
                }

                blockPlacements.Add(new BlockPlacement { Item = item, Row = row, Time = time });
            }

            // **只在载入 / 换谱时排一次。**
            //
            // 原来这里还带着「固定排版模式下每次改动都重排」，而重排是
            // O(块数 × 行数) 的全量装箱（这张谱 3400+ 块、上百行），
            // 一次就要几百毫秒 —— 拖动/缩放时每次重建都跑，直接把主线程卡死。
            // 等块表真的有内容再排：第一次重建常常发生在事件清单还没刷进来时，
            // 那一次重排是空跑，标记却被清掉 —— 首次进谱面就用了老规则。
            if (repackOnNextRebuild && BlockTableLooksComplete())
            {
                repackOnNextRebuild = false;
                RepackRowsByTypePriority();
            }


            // **这一轮没被任何块领走的旧行号 = 刚刚消失的事件。**
            //
            // 记起来给撤销用。上限只是防长期不关工作台时无限攒 ——
            // 真到了这一步，说明删掉的量已经远超一次撤销能覆盖的范围，
            // 丢掉最旧的那批行号用户也看不出来。
            foreach (KeyValuePair<LevelEvent, int> leftover in oldRowsByEvent)
            {
                RememberRemovedRow(leftover.Key, leftover.Value);
            }

            VerifyNoOverlap();
            return true;
        }

        /// <summary>
        /// 自检：**同一行上有没有两块在画面上叠着**。
        ///
        /// 这不是修复，是**体检** —— 行号的所有写入都应该走上面那个统一出口，
        /// 真走了就不该查出东西。查出来说明有路径绕过了出口（或者
        /// `RowIsOccupied` 的判据和这里不一致），那正是最需要立刻知道的事。
        ///
        /// 只在 `RebindBlockPlacements` 真跑完时调（那个方法本身在顺序没变时
        /// 就早退了），所以代价是每次重建 O(块数 log 块数)，不是每帧。
        ///
        /// **只用行号分组 + 相邻比较**：同一行内按 `Time` 排好序之后，
        /// 只有相邻两块可能相交（宽度都是正的），一趟线性扫完。
        /// </summary>
        private void VerifyNoOverlap()
        {
            if (blockPlacements.Count < 2)
            {
                return;
            }
            // 按行分组。行号可能很稀疏（几百行），用字典而不是数组。
            Dictionary<int, List<BlockPlacement>> byRow =
                new Dictionary<int, List<BlockPlacement>>();
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null)
                {
                    continue;
                }
                List<BlockPlacement> bucket;
                if (!byRow.TryGetValue(placement.Row, out bucket))
                {
                    bucket = new List<BlockPlacement>();
                    byRow.Add(placement.Row, bucket);
                }
                bucket.Add(placement);
            }

            float speed = Mathf.Max(1f, pixelsPerSecond);
            int reported = 0;
            foreach (KeyValuePair<int, List<BlockPlacement>> pair in byRow)
            {
                List<BlockPlacement> bucket = pair.Value;
                if (bucket.Count < 2)
                {
                    continue;
                }
                bucket.Sort(delegate (BlockPlacement a, BlockPlacement b)
                {
                    return a.Time.CompareTo(b.Time);
                });
                for (int i = 1; i < bucket.Count; i++)
                {
                    BlockPlacement left = bucket[i - 1];
                    BlockPlacement right = bucket[i];
                    // 折叠模块里不画的块不算占位 —— 和拖动判据保持一致，
                    // 否则每次重建都会刷一堆"看得见的假重叠"。
                    if (IsBlockHiddenByCollapsedModule(left.Item)
                        || IsBlockHiddenByCollapsedModule(right.Item))
                    {
                        continue;
                    }
                    if (TimeOverlaps(left, right, speed))
                    {
                        // 最多报 5 组：数据真坏的时候可能上百组，刷屏没有意义。
                        if (reported++ < 5)
                        {
                            Main.Logger.Warning("[排版自检] 第 " + pair.Key + " 行重叠："
                                + left.Item.Name + " 格" + left.Item.FloorId + " ↔ "
                                + right.Item.Name + " 格" + right.Item.FloorId);
                        }
                    }
                }
            }
            if (reported > 0)
            {
                Main.Logger.Warning("[排版自检] 共 " + reported
                    + " 处重叠 —— 有路径绕过了行号统一出口");
            }
        }

        /// <summary>两块在**画出来的像素**上是否相交。判据同 `RowIsOccupied`。</summary>
        private static bool TimeOverlaps(BlockPlacement a, BlockPlacement b, float speed)
        {
            float aLeft = a.Time * speed;
            float aRight = aLeft + TimelineBlockGeometry.DrawnWidth(a.Item.Duration, speed);
            float bLeft = b.Time * speed;
            float bRight = bLeft + TimelineBlockGeometry.DrawnWidth(b.Item.Duration, speed);
            return TimelineRowLayout.Overlaps(aLeft, aRight, bLeft, bRight);
        }

        /// <summary>
        /// 这一块如果坐在 `row` 上，会不会和**已经定好位**的块在画面上叠着。
        ///
        /// 用「画出来的宽度」比（零时长块也占 `BlockMinWidth`），
        /// 和 `BlockOverlapsOthers` 同一套判据 —— 就是肉眼看得到的那种叠。
        ///
        /// `blockPlacements` 在重绑过程中是**边建边填**的，已经加进去的就是
        /// "已经定好位"的那批，正好拿它比。
        /// </summary>
        /// <summary>
        /// 从 `fromRow` 起往下找第一个放得下这一块的行。
        ///
        /// 「放得下」= 那一行上已经定好位的块和它在**画出来的像素**上都不相交
        /// （判据同 `RowIsOccupied`，所以零时长块也按 `BlockMinWidth` 占位）。
        ///
        /// **必须在重绑途中调用**：`blockPlacements` 是边建边填的，
        /// 里面那些就是"已经定好位"的块。
        /// </summary>
        private int FirstFreeRow(TimelineItem item, int fromRow)
        {
            int row = Mathf.Max(0, fromRow);
            // 兜底上限：行数再多也就几百，跑飞了说明数据坏了，别死循环。
            int guard = blockPlacements.Count + 256;
            while (guard-- > 0 && RowIsOccupied(item, row))
            {
                row++;
            }
            return row;
        }

        private bool RowIsOccupied(TimelineItem item, int row)
        {
            if (item == null || row < 0)
            {
                return false;
            }
            float speed = Mathf.Max(1f, pixelsPerSecond);
            float selfLeft = item.StartTime * speed;
            float selfRight = selfLeft + TimelineBlockGeometry.DrawnWidth(
                item.Duration, speed);

            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement other = blockPlacements[i];
                if (other == null || other.Item == null || other.Row != row)
                {
                    continue;
                }
                float otherLeft = other.Time * speed;
                float otherRight = otherLeft + TimelineBlockGeometry.DrawnWidth(
                other.Item.Duration, speed);
                if (TimelineRowLayout.Overlaps(selfLeft, selfRight, otherLeft, otherRight))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>记下"这个事件消失前待在第几行"。见 <see cref="removedRows"/>。</summary>
        private void RememberRemovedRow(LevelEvent levelEvent, int row)        {
            if (levelEvent == null)
            {
                return;
            }
            if (removedRows.Count >= 16384)
            {
                removedRows.Clear();
            }
            removedRows[levelEvent] = row;
        }

        /// <summary>
        /// 身份键的「前三段」：`类型:格:时间`。
        ///
        /// 第四段是参数哈希 —— 改参数会让整个键变掉，但前三段不变，所以拿它认
        /// 「还是不是同一个块」（见 `RebindBlockPlacements` 里那段说明）。
        /// 前三段里不会有冒号（两个整数 + 一个定点小数），数到第三个冒号就够了。
        /// </summary>
        private static string KeyPrefix(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return key;
            }
            int seen = 0;
            for (int i = 0; i < key.Length; i++)
            {
                if (key[i] != ':')
                {
                    continue;
                }
                seen++;
                if (seen == 3)
                {
                    return key.Substring(0, i);
                }
            }
            return key;
        }

        /// <summary>
        /// 身份键的「前两段」：`类型:格`。
        ///
        /// 模块成员认人时的第一层兜底 —— 时间改过、参数改过都还能落在这一层，
        /// 同格同类型通常只有一个候选。
        /// </summary>
        private static string KeyPrefix2(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return key;
            }
            int seen = 0;
            for (int i = 0; i < key.Length; i++)
            {
                if (key[i] != ':')
                {
                    continue;
                }
                seen++;
                if (seen == 2)
                {
                    return key.Substring(0, i);
                }
            }
            return key;
        }

        /// <summary>
        /// 按**引用**比较的字典键 —— 给「用事件对象反查旧行号」用。
        ///
        /// .NET Framework 4.8 没有 `ReferenceEqualityComparer`（那是 .NET 5 才有的），
        /// 而默认的 `Equals` 万一被 `LevelEvent` 重写过，就会把两个不同的事件
        /// 当成同一个 —— 那正好是这里最不能出的事（两块会被塞进同一行）。
        /// </summary>
        private sealed class ReferenceComparer<T> : IEqualityComparer<T>
            where T : class
        {
            internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();

            public bool Equals(T a, T b)
            {
                return ReferenceEquals(a, b);
            }

            public int GetHashCode(T value)
            {
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
            }
        }

        /// <summary>
        /// 清单和位置表是不是**一一对应**（同一批对象、同一个顺序）。
        ///
        /// 比的是**对象引用**而不是个数：谱面一重新分析，`TimelineItem` 就是
        /// 一批新对象了（那正是"要重新绑定"的信号），而平时逐帧跑过来的是
        /// 同一批对象。
        /// </summary>
        private bool SamePlacementOrder(List<TimelineItem> ordered)
        {
            if (ordered == null || ordered.Count != blockPlacements.Count)
            {
                return false;
            }
            for (int i = 0; i < ordered.Count; i++)
            {
                if (!ReferenceEquals(blockPlacements[i].Item, ordered[i]))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 初次排列的比较：**按起点时间**，起点相同的按类别，最后用文件序兜底。
        ///
        /// 顺序必须是**时间序** —— 装箱是贪心的，乱序会让它白白多开好几行。
        /// </summary>
        private static int CompareInitialPlacement(TimelineItem a, TimelineItem b)
        {
            int byTime = a.StartTime.CompareTo(b.StartTime);
            if (byTime != 0)
            {
                return byTime;
            }
            int byLane = LaneDisplayOrder(a.Lane).CompareTo(LaneDisplayOrder(b.Lane));
            return byLane != 0 ? byLane : a.SourceOrder.CompareTo(b.SourceOrder);
        }

        /// <summary>
        /// 类别在时间轴上的先后（**只用来给"起点相同"的块定序**）。
        ///
        /// 这里曾经靠它把画布**分段**（装饰物一段、运镜一段…）。分段后来去掉了：
        /// 某一类的事件如果只在谱面开头出现过，它那一段到中后段就整片空着，
        /// 而别的类的块明明可以挪上来却被类压在下面 —— 用户圈出来的正是那两片空。
        /// **"严格分段"和"不留空"是互斥的**，选了后者。
        ///
        /// **这张表和 `TimelineLane` 的数值仍然故意解耦**：那个枚举的数值顺序
        /// 是喂给 `LaneBaseHues` / `LaneIconEventTypes` / `laneVisible` 那几张
        /// **按下标对齐**的表的，动一下会连带把颜色和图标错位。
        /// </summary>
        private static int LaneDisplayOrder(TimelineLane lane)
        {
            switch (lane)
            {
                case TimelineLane.Decoration: return 0;
                case TimelineLane.Camera: return 1;
                case TimelineLane.Visual: return 2;
                case TimelineLane.Track: return 3;
                case TimelineLane.Audio: return 4;
                case TimelineLane.Gameplay: return 5;
                default: return 6;
            }
        }

        /// <summary>
        /// 这一帧能不能整体跳过 `CollectBlocks`。
        ///
        /// 判据必须覆盖「谱面内容变了、但 `dataFingerprint` 还没被轮询更新」的那些
        /// 路径 —— 撤销 / 属性提交 / 粘贴 / 增删 / 联机全都经过
        /// `RequestEvaluatorRebuild`，那条线由 `externalChartDirtyVersion` 兜着。
        ///
        /// **不确定的一律按"不早退"处理**：宁可多跑一帧，也不能"改了不刷新"。
        /// </summary>
        private bool CollectBlocksUnchanged()
        {
            if (!collectBoundOnce || blockDragActive || draggingModule != null)
            {
                return false;
            }
            // 兜底：连跳够多帧强制真跑一次（漏挂的脏点最多错半秒）。
            if (blocksSkippedCollectFrames >= BlocksForceRefreshFrames)
            {
                return false;
            }
            // **位置表还是空的 = 首次排版还没发生。**
            // `EnsureBlockPlacements` 里那条「清单必须和谱面对得上才许排版」的
            // 分支要靠连续调用推进；跳过会让首次排版被拖到 30 帧兜底之后，
            // 甚至排在清单到位之前（那正是"首次进去排版乱"的老 bug）。
            if (blockPlacements.Count == 0)
            {
                return false;
            }
            if (collectBoundDataFingerprint != dataFingerprint
                || collectBoundDirtyVersion != blocksDirtyVersion
                || collectBoundExternalVersion != externalChartDirtyVersion
                || collectBoundPlacementCount != blockPlacements.Count)
            {
                return false;
            }
            // `EnsureBlockPlacements` 自己的「该重排 / 该应用缩放」标志：为真时
            // 它要做装箱或改缩放，不能跳过。
            //
            // `repackOnNextRebuild` **故意不算在内**：它只在
            // `RebindBlockPlacements` 的尾部被消费，而那个函数在「顺序没变」时
            // 自己就早退（`SamePlacementOrder`），也就是说这个待办本来就要等
            // 下一次真重绑（= 数据变了、我们不会早退的那一帧）才生效 ——
            // 而且它在首次排版后会一直为 true，算进来等于让早退永远不生效。
            if (forcePlacementRebuild || pendingZoomToMaximum)
            {
                return false;
            }
            // 换谱面：路径变了 `EnsureBlockPlacements` 要清位置表重新装箱。
            // 空路径是场景切换的中间态，按"还是同一张谱"处理（同那边的判据）。
            string chartPath = EditorProjectSession.GetCurrentLevelPath();
            if (!string.IsNullOrEmpty(chartPath)
                && !string.Equals(projectChartPath, chartPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            // BPM 变了而且还没有工程时，`EnsureBlockPlacements` 要补一次重排
            // （首次打开读到的可能是上一张谱残留的 BPM，见那边的说明）。
            if (projectRows == null && autoArrangedBpm > 0f
                && Mathf.Abs(ChartBpm - autoArrangedBpm) > 0.5f)
            {
                return false;
            }
            return true;
        }

        /// <summary>摊平给 ImGui 画。按行升序排，因为画的时候是"一层层往下盖"。</summary>
        internal void CollectBlocks()
        {
            // ===== 整体早退（第 2 轮真优化）：静止帧整个跳过 =====
            // 输入（谱面/选中/视图/位置表/外部改动版本）全都没变时，
            // 跑主循环只会算出和上一帧一模一样的 `blockViews` —— 白烧 1.92ms。
            // 拖动中永不早退（块要跟手），30 帧兜底在 `CollectBlocksUnchanged` 里。
            if (CollectBlocksUnchanged())
            {
                blocksSkippedCollectFrames++;
                return;
            }
            blocksSkippedCollectFrames = 0;

            EnsureBlockPlacements();
            blockViews.Clear();
            int rows = 0;
            // **提到循环外。** `scnEditor.instance` 是属性，每访问一次都要查一遍，
            // 而它在一帧里不会变 —— 4237 个块就是白查 4237 次。
            scnEditor chartEditor = scnEditor.instance;
            // 两条拖动路径都要算「正在拖」：`blockDragActive` 是拖单个/一批块那条，
            // `draggingModule` 是拖整个模块那条。少判一个，拖动期间位置表就会被谱面
            // （还没提交的旧值）覆盖回去，块不跟手 —— 拖模块时就是这么全军覆没的：
            // `DragModule` 刚写好的 `placement.Time`，下一句就被这里的
            // `GetEventStartTime` 按旧谱面算回去了，块纹丝不动。
            bool liveTimeBase = !blockDragActive
                && draggingModule == null && chartEditor != null
                && chartEditor.floors != null && chartEditor.floors.Count > 0;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                TimelineItem item = placement.Item;

                // **车道被关掉的块只是不画，位置表里原样留着。**
                // 滤在这里而不是滤在清单里，切换车道才不会再动玩家的摆放。
                if (item != null && !LaneIsVisible(item.Lane))
                {
                    continue;
                }

                // **折叠的模块里，那些块整块不画。**
                //
                // 用户选的形态：折叠后看不见时间块，只留一行纯色的模块条。
                // 这里只是不画 —— 位置表、选中集、撤销全都照旧，展开就回来。
                if (IsBlockHiddenByCollapsedModule(item))
                {
                    continue;
                }

                // **不在拖动时，横向位置直接问谱面。**
                //
                // 横向的真相就是 `floor` + `angleOffset`（拖动提交写的是它们，
                // 见 CommitBlockDrag）。这里必须**现算**，不能抄 `item.StartTime`：
                // 那个字段是上一次重新分析谱面时的快照，而 `RefreshData` 由脏标记
                // 驱动、下一帧才跑（有时干脆不跑）。撤销却是**同一帧**把谱面改回去的
                // —— 抄快照的话，行号（纵向）当场复位，下一帧横向又按着过期快照弹回
                // 拖动后的位置，等真刷新了才跳回来。表现就是"先复位 Y 再复位 X"，
                // 而且刷不刷得动看运气，有时 X 就再也不回来了。
                //
                // 现算没有这个竞态，而且和拖动提交用的是**同一个函数**
                // （CommitBlockDrag 也是读 GetEventStartTime 回填 item 的），
                // 块和参数栏的数值因此严丝合缝，不会一个在这个位置、一个写另一个值。
                //
                // 拖动中例外：那时位置表就是"手底下这一份"，必须听它的。
                bool liveTime = liveTimeBase && item != null && item.Event != null;
                if (liveTime)
                {
                    // 写回位置表，不只是给这一帧画 —— `TryGetBlockPlacement` 也是
                    // 从这里读的（松手记录撤销要用它），留着过期值就会记错。
                    placement.Time = GetEventStartTime(chartEditor, item.Event);
                }

                if (placement.Row + 1 > rows)
                {
                    rows = placement.Row + 1;
                }
                blockViews.Add(new BlockView
                {
                    Id = i,
                    Row = placement.Row,
                    // 这三个改用 item 上现成的（建 item 时就算好了，见那边的说明）——
                    // 原来是每帧每块现查字典，4237 个块就是每帧两万多次字符串哈希。
                    Resizable = item.Resizable,
                    Time = placement.Time,
                    Duration = float.IsNaN(placement.PreviewDuration)
                        // 时长同理：拖右边缘改的就是 `duration`，撤销时同一类过期。
                        ? (liveTime ? GetEventDuration(chartEditor, item.Event) : item.Duration)
                        : placement.PreviewDuration,
                    Name = item.Name,
                    BlockColor = item.BlockColor,
                    LabelColor = item.LabelColor,
                    Active = item.Active,
                    Selected = IsBlockSelected(item),
                    Event = item.Event,
                    Icon = item.Icon,
                    Curve = item.Event != null && item.Duration > 0.01f
                        ? GetEaseCurveValues(item.Ease)
                        : null
                });
            }
            BlockRowCount = rows;





            // **可用横向范围必须覆盖到最靠后的块。**
            //
            // `navigationDuration` 原来只取谱面时长 / 播放位置，遇到"块的时间
            // 超出谱面时长"（长事件、末尾的装饰物事件等）就会被算小 —— 于是
            // 横向滚动在某个位置被卡住，后面的块**永远滚不到**，看起来就是
            // "第 N 格之后的事件块全消失了"。
            //
            // **只按「起点时间」算，不按「起点 + 时长」。**
            //
            // 谱面里有种常见写法：给 `MoveDecorations` 写一个巨大的 duration
            // （实测量到 5000000 拍），让装饰物"永久"停在场上。按右边算的话
            // 时间轴的横向长度会被顶到两百多万秒（实测 navDur=2247330），
            // 滚到最右边整整一大片空白 —— 用户报的"右边面积多了很多"就是这个。
            //
            // 导航要看的是"这个块在哪儿"，起点就够；块右端长得没意义，该裁就裁。
            float latestBlockTime = 0f;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null)
                {
                    continue;
                }
                if (placement.Time > latestBlockTime)
                {
                    latestBlockTime = placement.Time;
                }
            }
            // 只记「块内容到哪儿」。横向范围在 `Update` 里和播放位置一起算 ——
            // 那里能拿到 `snapshot.CurrentTime`，而且每次**重算**而不是累积
            // （累积的话内容变短之后永远缩不回来，右边会留一片空白）。
            blockContentEnd = latestBlockTime > 0f ? latestBlockTime + 2f : 0f;
            // **这里原来要把 blockViews 按（行号, Id）排一遍，去掉了。**
            //
            // 排序唯一的用途，是让绘制那边能「画到屏幕底下就 break」提前收工。
            // 代价却是每帧对 4237 个 struct 跑一整趟内省排序 —— 实测 1.4ms，而且
            // `blockPlacements` 是按事件源序存的、不是按行，所以顺序每帧都是乱的，
            // "缓存顺序"那条路走不通，只能每次真排。
            //
            // 改成让绘制那边遍历到底、靠它本来就有的两个 `continue` 跳过看不见的
            // 块：多空转 4000 次约 0.2ms，比排序便宜一个数量级。
            //
            // **顺序从此没有意义 —— 谁都不能再假设 `BlockViews` 是按行号有序的。**

            // **记下这一帧真正跑完时的判等快照**，下一帧整体早退就看它。
            // 放在方法最末尾：中途任何 return（包括上面 drag 分支之外的所有路径）
            // 都不会被误记成"已跑完"。
            collectBoundOnce = true;
            blocksSkippedCollectFrames = 0;
            collectBoundDataFingerprint = dataFingerprint;
            collectBoundDirtyVersion = blocksDirtyVersion;
            collectBoundExternalVersion = externalChartDirtyVersion;
            collectBoundPlacementCount = blockPlacements.Count;
        }

        private BlockPlacement FindPlacementForEvent(LevelEvent target)
        {
            if (target == null)
            {
                return null;
            }
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement.Item != null && ReferenceEquals(placement.Item.Event, target))
                {
                    return placement;
                }
            }
            return null;
        }

        /// <summary>
        /// <summary>纯视图横向平移 dx 像素；两种跟随模式都不触碰播放时间。</summary>
        internal void PanBy(float dxPixels)
        {
            if (Mathf.Approximately(dxPixels, 0f))
            {
                return;
            }
            viewGliding = false;
            viewStartTime += dxPixels / EffectivePixelsPerSecond;
            ClampViewStart();
            MarkManualNavigation();
        }

        /// <summary>画布上选中的块数（排查框选用）。</summary>
        internal int SelectedBlockCount { get { return multiSelection.Count; } }

        /// <summary>当前播放头的位置（秒）。</summary>
        internal float PlayheadSeconds
        {
            get { return Mathf.Max(0f, EditorPlaybackBridge.ReadSnapshot().CurrentTime); }
        }

        /// <summary>
        /// 框选：把与这个框（**视口坐标，像素**）相交的块全选进多选。
        ///
        /// **直接算画布上的块**，不走旧的那套 marker 框选 —— 那套依赖 uGUI
        /// 的矩形和激活状态，而画布的块在另一套坐标里，借不过来。
        /// </summary>
        internal void SelectBlocksInRect(float left, float top, float right, float bottom)
        {
            SelectBlocksInRect(left, top, right, bottom, false);
        }

        /// <summary>
        /// 框选的完整版本：`additive` 为真时把框到的块**并进**已有的多选，
        /// 而不是先清空。
        ///
        /// Ctrl 是起框键，所以"加选框"只能借 Shift 区分 —— 见
        /// `EditorImGuiTimelineBody.BeginMarquee`。不分开的话，第二次框选
        /// 会把第一次那一批整个清掉（用户看到的就是"框完第二段，第一段没了"）。
        /// </summary>
        internal void SelectBlocksInRect(float left, float top, float right, float bottom,
            bool additive)
        {
            EnsureBlockPlacements();
            TimelineViewport coord = CurrentViewport;
            if (!additive)
            {
                multiSelection.Clear();
            }
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement.Item == null || placement.Item.Event == null)
                {
                    continue;
                }
                // **宽度含块间缝的扣减** —— 旧框选那版少减了 4 像素，
                // 会把「框边界压在块之间的空白上」也算成命中。这里和绘制对齐。
                TimelineBlockRect blockRect = TimelineBlockGeometry.Compute(
                    placement.Time, placement.Item.Duration, placement.Row, coord);
                if (blockRect.Right < left || blockRect.Left > right)
                {
                    continue;
                }
                if (blockRect.Bottom < top || blockRect.Top > bottom)
                {
                    continue;
                }
                multiSelection.Add(placement.Item.Event);
            }

            // **把主选中那一个也并进来。**
            //
            // 框选只往 `multiSelection` 里塞，主选中那一个不在里面 —— 于是
            // "先点一个、再 Ctrl 框选几个"会得到"看着选中了 5 个、实际只有 4 个"：
            // 那个块还高亮着（高亮走的是 `IsBlockSelected`，主选中也算），
            // 但批量改参 / 启用停用 / 删除 / 复制都不带它。
            // 第一次 Ctrl+点击那条路早就为同一个原因做了这件事
            // （见 ToggleSelectionOf），框选这条路一直漏着。
            if (selectedEvent != null && !selectedEvent.IsDecoration)
            {
                multiSelection.Add(selectedEvent);
            }

            // **多选集合不进 `selectionFingerprint`，所以要显式重绑块。**
            // 不然"只框了几个、主选中本来就是空"时描边不灭（同 ToggleSelectionOf）。
            // 行表不用重建 —— 框选只改选中，不动任何事件的时间。
            MarkBlocksDirty();
        }

        /// <summary>这个块在不在选中集里。选中状态归时间轴所有，ImGui 只是读。</summary>
        /// <summary>
        /// 按画布 ID 选中一个块。`additive` 为真就是 Ctrl 加选。
        ///
        /// **复用现有的选中语义**（`ToggleSelectionOf`）—— 那里面"第一次 Ctrl
        /// 点击要把主选中并进来"之类的边界条件是踩出来的，不值得推第二遍。
        ///
        /// 参数栏每 0.12 秒问一次 `PanelSelection()`，所以只改这两个字段就够，
        /// 不用额外通知谁。
        /// </summary>
        internal void SelectBlock(int id, bool additive)
        {
            if (id < 0 || id >= blockPlacements.Count)
            {
                return;
            }
            TimelineItem item = blockPlacements[id].Item;
            if (item == null || item.Event == null)
            {
                return;
            }
            if (additive)
            {
                ToggleSelectionOf(item);
                return;
            }

            // **已经在选中里就不要替换选中。**
            //
            // 多选之后想整批拖动，第一步就是按在其中一个上 —— 那一下要是
            // 把选中换成"只有它一个"，随后的拖动就只剩一个块了
            // （表现是"框选了几个、拖其中一个却只有它动"）。
            // 想收窄成单选，点别处或者点另一个块都行，这是编辑器里的常规做法。
            if (multiSelection.Contains(item.Event)
                || ReferenceEquals(selectedEvent, item.Event))
            {
                return;
            }

            selectedEvent = item.Event;
            multiSelection.Clear();
            // **游戏那一侧的选择也要跟上。**（装饰物和格子各有一份，
            // 见 SyncSceneSelection —— ImGui 点块这条路上原来漏了这一步。）
            SyncSceneSelection(item);
            // 单选换了块，描边要立刻重绑。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 画布上这一块算不算"选中"。
        ///
        /// **直接复用 `IsTimelineItemSelected`。** 这两个判据曾经各写一份，于是
        /// 画布这一份漏了 `IsDecorationSelected`：从左栏那个装饰物列表选一个，
        /// 时间轴上对应的块**不高亮**。一份判据、一个地方改。
        /// </summary>
        private bool IsBlockSelected(TimelineItem item)
        {
            return IsTimelineItemSelected(item);
        }

        /// <summary>标尺上的一条刻度（格号）。</summary>
        internal struct RulerTick
        {
            /// <summary>视口内的 X。纵坐标固定是标尺那一条，不用给。</summary>
            internal float X;
            internal string Label;
        }

        /// <summary>一条格线（从标尺下沿一直落到视口底部）。</summary>
        internal struct RulerLine
        {
            internal float X;
        }

        private readonly List<RulerTick> rulerTickMarks = new List<RulerTick>();
        private readonly List<RulerLine> rulerLines = new List<RulerLine>();

        internal List<RulerTick> RulerTicks { get { return rulerTickMarks; } }
        internal List<RulerLine> RulerLines { get { return rulerLines; } }

        /// <summary>标尺那一屏的左右边界（时间轴单位：秒）。</summary>
        internal float ViewStartSeconds { get { return viewStartTime; } }

        internal float PixelsPerSecond { get { return EffectivePixelsPerSecond; } }

        internal float BodyWidthPixels { get { return bodyWidth; } }

        internal float BodyHeightPixels { get { return bodyHeight; } }

        /// <summary>
        /// 摊平这一屏的标尺：刻度（格号）和格线。
        ///
        /// **数学是从 RefreshGrid 原样搬过来的，一个字没改** —— 刻度按「格子」走
        /// 而不是按时间均分（变速谱里格子之间的时长不相等，按时间均分就对不上
        /// 格线）；格宽用「可视区里的格数」均摊而不是全谱总格数（全谱平均在放大
        /// 之后会严重低估格宽，刻度糊成一片）。这两条都是踩出来的，别再推一遍。
        /// </summary>
        // 标尺缓存：视口（起点 / 宽 / 缩放 / 总格数）没变就不重算。
        private double rulerCacheViewStart = double.NaN;
        private float rulerCacheBodyWidth = -1f;
        private float rulerCachePixelsPerSecond = -1f;
        private float rulerCacheCameraZoom = -1f;
        private int rulerCacheFloorCount = -1;

        internal void CollectRuler()
        {
            // **每帧重算标尺是白花的。**
            // 它按可视格数循环两遍并给每个刻度 `seqID.ToString()`，
            // 一屏两三百格就是几百次分配 —— 实测标尺占 3ms/帧。
            // 视口没动时直接用上一次的结果。
            scnEditor rulerEditor = scnEditor.instance;
            int rulerFloorCount = (rulerEditor != null && rulerEditor.floors != null)
                ? rulerEditor.floors.Count : 0;
            float scale = cameraZoom;
            if (rulerCacheViewStart == viewStartTime
                && rulerCacheBodyWidth == bodyWidth
                && rulerCachePixelsPerSecond == EffectivePixelsPerSecond
                && rulerCacheCameraZoom == cameraZoom
                && rulerCacheFloorCount == rulerFloorCount)
            {
                return;
            }
            rulerCacheViewStart = viewStartTime;
            rulerCacheBodyWidth = bodyWidth;
            rulerCachePixelsPerSecond = EffectivePixelsPerSecond;
            rulerCacheCameraZoom = cameraZoom;
            rulerCacheFloorCount = rulerFloorCount;

            rulerTickMarks.Clear();
            rulerLines.Clear();

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            float viewEnd = CurrentViewport.XToTime(bodyWidth);

            int firstVisible = LowerBoundFloors(editor.floors, viewStartTime);
            int lastVisible = LowerBoundFloors(editor.floors, viewEnd);
            int visibleFloors = Mathf.Max(1, lastVisible - firstVisible + 1);
            float pixelsPerFloor = bodyWidth / (float)visibleFloors;
            int step = Mathf.Max(1, Mathf.RoundToInt(84f * scale / Mathf.Max(1f, pixelsPerFloor)));

            for (int f = firstVisible; f < editor.floors.Count; f++)
            {
                scrFloor floor = editor.floors[f];
                float floorTime = Convert.ToSingle(floor.entryTime);
                if (floorTime > viewEnd)
                {
                    break;
                }
                if (f % step != 0)
                {
                    continue;
                }
                rulerTickMarks.Add(new RulerTick
                {
                    X = CurrentViewport.TimeToX(floorTime),
                    Label = floor.seqID.ToString()
                });
            }

            // 格线比刻度密得多：**挤到 5 像素以内就不画**，否则放大后会糊成一片灰。
            int floorIndex = LowerBoundFloors(editor.floors, viewStartTime);
            float lastX = float.NegativeInfinity;
            while (floorIndex < editor.floors.Count)
            {
                scrFloor floor = editor.floors[floorIndex++];
                float floorTime = Convert.ToSingle(floor.entryTime);
                if (floorTime > viewEnd)
                {
                    break;
                }
                float x = CurrentViewport.TimeToX(floorTime);
                if (x - lastX < 5f * scale)
                {
                    continue;
                }
                rulerLines.Add(new RulerLine { X = x });
                lastX = x;
            }
        }

        private void BuildUi()
        {
            float rootWidth = Mathf.Max(100f, root.rect.width);
            float rootHeight = Mathf.Max(1f, root.rect.height);
            bodyWidth = rootWidth - (GutterWidth + ContentShift) - GutterWidth - EffectiveRowGutterWidth;
            bodyHeight = Mathf.Max(32f, rootHeight - headerHeight - 8f);
            lastRootHeight = rootHeight;

            // 标题条实心底衬。高度取整个标题行（42）而不是别的面板那 28——
            // 这一行右边还要并排放缩放读数和几个开关，底衬得把它们一起罩住，
            // 才读成"一条横带"而不是"标题后面垫了块布"。
            CreateRoundedImage("HeadingBand", root, 0f, 0f, rootWidth, 42f, Palette.SurfaceBand);

            // 标题和它右边那排模式按钮整体右移，给左侧的装饰物列表让位。
            // 标题用第二强调色（金），和"能点的"紫色分开——四个面板的标题
            // 因此连成一条金色的信息层；左边那条实心竖条是这层共有的标记。
            // 条高 16、标题行 30 且从 7 起，所以条放在 14 才是居中的。
            const float barX = 18f;
            CreateImage("HeadingBar", root, barX + ContentShift, 14f,
                EditorStudioOverlay.HeadingBarWidth, EditorStudioOverlay.HeadingBarHeight,
                Palette.AccentSecondary);
            CreateText("Heading", root,
                barX + EditorStudioOverlay.HeadingBarWidth + EditorStudioOverlay.HeadingBarGap + ContentShift,
                7f - EditorStudioOverlay.HeadingTextLift, 78f, 30f, "时间轴", UiType.Title, UiTheme.Current.HeadingColor,
                TextAlignmentOptions.MidlineLeft, true);

            // 车道筛选按钮原来在这里，是一排文字按钮（全部/镜头/视效/…）。
            // 现在改成原生图标、无文字、多选，挂在预览面板的工具栏上——
            // 也就是预览画面上方那条，离它们控制的东西更近。

            followModeButton = CreateButton(
                "FollowMode", root, 136f + ContentShift, 7f, 32f, 29f, string.Empty,
                delegate { ToggleFollowMode(); ApplyFollowModeIcon(); });
            ApplyFollowModeIcon();

            // 点事件时要不要把画面和时间轴一起挪过去。默认关，
            // 因为点一下通常只是想改参数，画面跟着跳会打断正在看的那段。
            selectionFollowButton = CreateButton(
                "SelectionFollow", root, 172f + ContentShift, 7f, 32f, 29f, string.Empty,
                delegate { ToggleSelectionFollow(); ApplySelectionFollowIcon(); });
            ApplySelectionFollowIcon();

            // 拖动事件块时是否吸附到格边界。
            snapDragButton = CreateButton(
                "SnapDrag", root, 208f + ContentShift, 7f, 32f, 29f, string.Empty,
                delegate { ToggleSnapDrag(); });
            ApplySnapDragIcon();

            // 图标按钮没有文字，靠悬停提示说明自己是谁。
            UiHoverTip.Attach(followModeButton,
                "固定播放头：开 = 播放头钉在正中、内容从中间滑过；关 = 视图归你手动滚");
            // 和旁边那颗「点轨道跟随」（准星）区分开：这一颗画的是
            // 「指针指着一个事件块」，一眼能看出触发对象是**事件块**。
            UiHoverTip.Attach(selectionFollowButton,
                "点事件跟随：在时间轴上点事件块，画面 1 秒内加速走过去");
            UiHoverTip.Attach(snapDragButton, "拖动吸附：拖块时吸附到格边界");

            // **「定位」「翻页」两颗模式按钮。**
            //
            // ImGui 那版把它们画在四个图标开关后面（也是 32×29 的方钮，只是
            // 里面写字）。迁回 uGUI 时漏了这两颗，现在补回来。
            locateButton = CreateButton(
                "LocateOnClick", root, 248f + ContentShift, 7f, 32f, 29f, string.Empty,
                delegate { ToggleLocateOnTrackClick(); RefreshFeatureButtons(); });
            HideButtonLabel(locateButton);
            locateIcon = CreateImage("LocateIcon", locateButton.GetComponent<RectTransform>(),
                5f, 6f, 18f, 16f, TextMuted);
            locateIcon.raycastTarget = false;

            // 「定位到播放头」：把视图横向滚到播放头位置（一次性的动作）。
            // 原来这颗是「自动翻页」开关，功能已取消 —— 视图不再自己跟着播放头跑。
            locatePlayheadButton = CreateButton(
                "LocatePlayhead", root, 284f + ContentShift, 7f, 32f, 29f, string.Empty,
                delegate { LocateToPlayhead(); RefreshFeatureButtons(); });
            HideButtonLabel(locatePlayheadButton);
            locatePlayheadIcon = CreateImage("PlayheadIcon",
                locatePlayheadButton.GetComponent<RectTransform>(),
                5f, 6f, 18f, 16f, TextSecondary);
            locatePlayheadIcon.raycastTarget = false;

            // **排版模式那颗按钮已搬进「设置窗口 → 常规设置」。**
            //
            // 时间轴标题行只留「跟随 / 吸附 / 定位」这类操作，模式开关归到设置里。
            // 快捷键 Ctrl+L 仍然保留（见 EditorPlaybackBridge），不占按钮位置。

            RefreshFeatureButtons();
            UiHoverTip.Attach(locateButton,
                "点轨道跟随：在预览里点轨道，画面 1 秒内加速走过去（Ctrl+J）");
            UiHoverTip.Attach(locatePlayheadButton,
                "定位到播放头：把时间轴横向滚到播放头位置（Ctrl+K）");

            BuildEventPalette(root);

            // **右侧那一串从右往左排**：缩放 +/− → 回到开头 → 缩放读数 →
            // 车道筛选。各自按右边距硬算会互相压（ImGui 那边也踩过）。
            const float stepSize = 24f;
            const float laneSize = 22f;
            const float laneGap = 4f;
            int laneCount = LaneCount;
            float lanesWidth = laneCount * laneSize + (laneCount - 1) * laneGap;

            float zoomInX = rootWidth - 16f - stepSize;
            float zoomOutX = zoomInX - 4f - stepSize;
            float rewindX = zoomOutX - 16f - 32f;
            float zoomTextX = rewindX - 12f - 52f;
            float lanesX = zoomTextX - 20f - lanesWidth;

            zoomText = CreateText("Zoom", root, zoomTextX, 8f, 52f, 28f, "100%", 11f, TextMuted, TextAlignmentOptions.Center, false);

            Button rewindButton = CreateIconButton("GoToStart", root, rewindX, 32f,
                CreateRewindSprite(), TextSecondary, ReturnToStart, "回到开头");
            rewindButton.name = "GoToStart";

            CreateIconButton("ZoomOut", root, zoomOutX, stepSize,
                CreateMinusSprite(), TextSecondary,
                delegate { ZoomAtCenter(0.8f); }, "缩小");
            CreateIconButton("ZoomIn", root, zoomInX, stepSize,
                CreatePlusSprite(), TextSecondary,
                delegate { ZoomAtCenter(1.25f); }, "放大");

            // 车道筛选：从预览工具栏搬回时间轴第一行（ImGui 版就在这里）。
            laneButtons.Clear();
            laneIcons.Clear();
            for (int lane = 0; lane < laneCount; lane++)
            {
                int index = lane;
                RectTransform host = CreateRect("LaneFilter" + lane, root,
                    lanesX + lane * (laneSize + laneGap), 7f, laneSize, 29f);
                Image hit = host.gameObject.AddComponent<Image>();
                hit.color = Color.clear;
                hit.raycastTarget = true;
                Button laneButton = host.gameObject.AddComponent<Button>();
                laneButton.targetGraphic = hit;
                laneButton.transition = Selectable.Transition.None;
                laneButton.onClick.AddListener(delegate { ToggleLane(index); });
                UiHoverTip.Attach(laneButton, "筛选：显示 / 隐藏这一类");

                Sprite icon = GetLaneIcon(lane);
                Image iconImage = CreateImage("Icon", host, 4f, 6f, 18f, 16f,
                    IsLaneVisible(lane) ? Palette.Accent : TextSecondary);
                iconImage.sprite = icon;
                iconImage.preserveAspect = true;
                iconImage.raycastTarget = false;
                laneButtons.Add(laneButton);
                laneIcons.Add(iconImage);
            }

            // 视图锁：一个按钮同时管相机位置和缩放。
            //
            // 就放在筛选按钮之后，摘要列从它之后开始。这排条的
            // 右端已经排满了——时间读数右对齐，
            // 最后几位数字一直顶到播放控件——所以早先尝试把锁放在
            // 那里，结果被「00:00.000」盖住了。
            // 和前面几颗模式开关排在一起（原来钉在 550，孤零零挂在中间）。
            viewLockButton = CreateButton(
                "ViewLock",
                root,
                322f + ContentShift,
                7f,
                32f,
                29f,
                string.Empty,
                delegate { ToggleViewLock(); }
            );
            ApplyViewLockIcon();
            UiHoverTip.Attach(viewLockButton, "视图锁：锁住预览的相机位置和缩放");

            // **铅笔：时间轴分组。**
            //
            // 像 PS 的钢笔工具：点一下落一个节点，节点之间自动连成多边形；
            // 已落的节点可以拖。按 Esc 取消整次绘制。
            // 闭合（点回第一个节点附近）才生成模块，没闭合就什么都不生成。
            //
            // **2026-12-11 收尾：入口关闭**（`ModulePencilEntryEnabled = false`）。
            // 按钮建出来但立刻隐藏 —— 和以前一样保留代码，重新开放只改那一个常量。
            moduleButton = CreateButton(
                "ModulePencil",
                root,
                358f + ContentShift,
                7f,
                32f,
                29f,
                string.Empty,
                delegate { ToggleModulePencil(); }
            );
            moduleButton.gameObject.SetActive(ModulePencilEntryEnabled);
            ApplyModulePencilIcon();

            // 这个设置会持久化，所以启动时必须告知求值器——
            // 否则会出现一开始实际未锁、按钮却已显示为锁定状态的情况。
            if (Main.Settings != null)
            {
                EditorPlaybackBridge.ApplyPreviewPositionLock(Main.Settings.LockPreviewPosition);
            }

            // 时间读数摆在**整条时间轴的正中**（用户要求）。原来贴右缘，
            // 和缩放/筛选挤成一串；居中之后它是这一行的视觉锚点。
            const float timeWidth = 240f;
            float timeX = Mathf.Max(200f, (rootWidth - timeWidth) * 0.5f);
            timeText = CreateText("Time", root, timeX, 8f, timeWidth, 28f,
                "00:00.000 / 00:00.000", 13f, Palette.AccentSecondary,
                TextAlignmentOptions.Center, false);

            // 摘要放到读数左边那段空档里，右对齐贴住读数。
            // 起点让开分组铅笔（358 + 32）那一格，再留 8 的缝。
            float summaryLeft = 398f + ContentShift;
            summaryText = CreateText("Summary", root, summaryLeft, 8f,
                Mathf.Max(60f, timeX - 12f - summaryLeft), 28f, string.Empty, 11f,
                TextMuted, TextAlignmentOptions.MidlineRight, false);
            summaryText.overflowMode = TextOverflowModes.Ellipsis;

            // **跳转栏：输入格号 + 点击跳过去。**
            //
            // 放在时间读数右边那段空档里（左侧 1/3 落点、滑过去），不挤占
            // 摘要和右侧的缩放/车道筛选。窄窗口里塞不下就整条不建 ——
            // 让它压住时间读数或车道筛选比没有更糟。
            const float jumpWidth = 128f;
            float jumpRoom = lanesX - 12f - (timeX + timeWidth + 16f);
            if (jumpRoom >= jumpWidth)
            {
                float jumpX = Mathf.Min(
                    timeX + timeWidth + 24f,
                    lanesX - 12f - jumpWidth);
                BuildJumpBar(root, jumpX);
            }

            // 时间轴主体是浮在面板上的一张卡片，不是面板上的凹槽。它曾经用 PanelAlt
            // ——比面板暗——那会把它压到表面之下；而设计稿要求
            // 模块的内容区读成一张浮起的卡片，所以改用较亮的取值和
            // 圆角 sprite。略带透明，免得一大块平板矩形读成
            // 面板上凿的洞。
            //
            // 它的尺寸已经通过 Relayout 跟随面板高度，所以缩放手柄
            // 这里不需要额外处理。
            // **主视图用矢量圆角。** 这是界面上面积最大的一块圆角，
            // 贴图拉伸在这里最容易看出糊边 —— 换成现算几何之后边缘是干净的。
            RectTransform viewportRect = CreateRect("Viewport", root,
                GutterWidth + ContentShift + EffectiveRowGutterWidth, headerHeight, bodyWidth, bodyHeight);
            UiShapeGraphic viewportShape = viewportRect.gameObject.AddComponent<UiShapeGraphic>();
            viewportShape.color = TimelineCard;
            viewportShape.raycastTarget = true;
            viewportShape.BeginShapes();
            viewportShape.AddRoundedRect(new Rect(0f, 0f, bodyWidth, bodyHeight),
                UiRadius.Lg, Color.white, Color.clear, 0f);
            viewportShape.SubmitShapes();
            viewport = viewportRect;
            viewport.gameObject.AddComponent<RectMask2D>();
            // 格线单独一层。**这一套 uGUI 版已经整体隐藏**（见 `HideLegacyRulerLayers`），
            // 真正在画的是 UI Toolkit 画布里的 `gridLayer`，那一层建在块**之后**、
            // 压在块上面（块 70% 半透明，线留在下面会透不出来）。这里的先后顺序
            // 只为保持旧结构不散架，不再参与显示。
            gridLayer = CreateRect("GridLayer", viewport, 0f, 0f, bodyWidth, bodyHeight);
            // **模块层要垫在块下面。**
            //
            // 模块是半透明的色块，压在事件块上面会糊掉文字；垫在下面则像
            // 一条带颜色的底板，块照常可读。
            moduleLayer = CreateRect("ModuleLayer", viewport, 0f, 0f, bodyWidth, bodyHeight);
            moduleGraphic = moduleLayer.gameObject.AddComponent<ModulePolygonGraphic>();
            moduleGraphic.raycastTarget = false;
            // 旧的块层：夹在模块之下。
            //
            // 事件块和拖动竖线都不再有 uGUI 实体（全画在 UI Toolkit 画布上），
            // 这一层现在只剩旧格线 Graphic 的兜底父节点，没有任何交互组件 ——
            // 于是既不需要 RectMask2D，也不需要铅笔模式下的 CanvasGroup 让路。
            blockLayer = CreateRect("BlockLayer", viewport, 0f, 0f, bodyWidth, bodyHeight);
            // 播放头建在这一层之后，所以仍在它上面。

            Image rulerImage = CreateImage("RulerBackdrop", viewport, 0f, 0f, bodyWidth, EffectiveRulerHeight, RulerStrip);
            rulerImage.raycastTarget = true;
            rulerBackdrop = rulerImage.rectTransform;
            Image rulerBorder = CreateImage(
                "RulerBottomBorder",
                rulerBackdrop,
                0f,
                EffectiveRulerHeight - 1f,
                bodyWidth,
                1f,
                WithAlpha(Color.white, 0.08f)
            );
            rulerBorder.raycastTarget = false;
            rulerBottomBorder = rulerBorder.rectTransform;

            // 播放头做成青色发光。
            //
            // 辉光是一张横向 alpha 渐变的贴图，不是几层硬边矩形——硬边的
            // 矩形叠出来，最外那条会有清晰边界，看着就是「光被剪掉了」。
            // 渐变贴图让亮度从中心向外平滑衰减，才读得出光晕。
            //
            // 芯线单独画在最上层，保持 2px 锐利：有锐利的芯、有散开的光，
            // 才像一支发光的指示线，而不是一团糊。
            //
            // 辉光层是 playhead 的子节点，拖动时整体一起走，不必另外同步位置。
            playhead = CreateRect("Playhead", viewport, 0f, 0f, PlayheadCoreWidth, bodyHeight);
            playheadGlow = CreateImage("PlayheadGlow", playhead,
                -(PlayheadGlowWidth - PlayheadCoreWidth) * 0.5f, 0f,
                PlayheadGlowWidth, bodyHeight, Color.white);
            playheadGlow.sprite = GetPlayheadGlowSprite();
            playheadGlow.type = Image.Type.Simple;
            playheadGlow.color = PlayheadColor;
            playheadGlow.raycastTarget = false;
            playheadCore = CreateImage("PlayheadCore", playhead,
                0f, 0f, PlayheadCoreWidth, bodyHeight, PlayheadColor);
            playheadCore.raycastTarget = false;
            // 顶部的手柄也跟着发光色走。
            playheadHandle = CreateRoundedImage("PlayheadHandle", playhead,
                -(PlayheadHandleWidth - PlayheadCoreWidth) * 0.5f, 0f,
                PlayheadHandleWidth, 9f, PlayheadColor);
            playheadHandle.raycastTarget = false;

            Color originColor = new Color(1f, 0.79f, 0.32f, 0.95f);
            originMarker = CreateRect("OriginMarker", viewport, 0f, 0f, 84f, 22f);
            CreateImage("OriginCrossH", originMarker, 0f, 7f, 16f, 1f, originColor).raycastTarget = false;
            CreateImage("OriginCrossV", originMarker, 7f, 0f, 1f, 16f, originColor).raycastTarget = false;
            CreateImage("OriginDot", originMarker, 6f, 6f, 3f, 3f, originColor).raycastTarget = false;
            CreateText("OriginLabel", originMarker, 19f, 0f, 62f, 18f, "原点 0s",
                11f, originColor, TextAlignmentOptions.Left, false);

            // **整条顶边都能拖高度。** 原来只有中间 48 像素一小段有抓握感，
            // 用户得瞄着找；现在整条都是热区，光标一进来就换成上下箭头。
            Image resizeHandleImage = CreateImage(
                "ResizeHandle",
                root,
                0f,
                0f,
                rootWidth,
                ResizeHandleHeight,
                new Color(0f, 0f, 0f, 0.001f)
            );
            // **一条细细的淡灰线**：告诉用户「这里能拖」。
            //
            // 原来中间有一段 48×3 的短横杠当抓握提示 —— 那读起来像
            // "只有这一段能拖"。改成整条贯通的 1 像素发丝线，
            // 既标出热区的上沿，又不会像一段控件。
            CreateImage(
                "GripLine",
                resizeHandleImage.rectTransform,
                0f,
                0f,
                rootWidth,
                1f,
                UiTheme.Current.BorderHairline
            ).raycastTarget = false;
            TimelineResizeHandle resizeHandle = resizeHandleImage.gameObject.AddComponent<TimelineResizeHandle>();
            resizeHandle.Initialize(owner, root);
            resizeHandleImage.transform.SetAsLastSibling();

            UpdateFilterVisuals();
        }

        /// <summary>
        /// 标题行右侧的跳转栏：输入格号 + 一颗「跳过去」按钮。
        ///
        /// 长谱面里想精确回到某一格，拖动播放头是在几千格、几千像素里找一个
        /// 点；输入格号再点一下才是稳的。回车和按钮走同一条路。
        /// </summary>
        private void BuildJumpBar(RectTransform root, float x)
        {
            const float fieldWidth = 92f;

            // **有 UITK 画布就让画布画** —— 那里的 `TextField` 是真控件。
            // uGUI 那条 TMP_InputField 整条不建（它和画布的输入框会重叠）。
            if (toolkitCanvas != null)
            {
                if (jumpIconSprite == null)
                {
                    jumpIconSprite = GetJumpIconSprite();
                }
                toolkitCanvas.SetJumpBar(x, 7f, fieldWidth, 29f, jumpIconSprite);
                return;
            }
            const float fieldHeight = 29f;
            const float gap = 4f;
            const float buttonWidth = 32f;

            RectTransform host = CreateRect("JumpField", root, x, 7f, fieldWidth, fieldHeight);
            Image background = host.gameObject.AddComponent<Image>();
            background.color = Palette.FieldWell;
            // 输入框自己要能接住点击 —— 标题条那块底衬铺满整行，
            // 不显式要射线的话，点下去只会落到后面那层底衬上。
            background.raycastTarget = true;

            TextMeshProUGUI text = CreateStretchedInputText("Text", host, 8f,
                string.Empty, 12.5f, Palette.TextPrimary);
            TextMeshProUGUI placeholder = CreateStretchedInputText("Placeholder", host, 8f,
                "格号", 12.5f, Palette.TextMuted);

            TMP_InputField field = host.gameObject.AddComponent<TMP_InputField>();
            field.targetGraphic = background;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.contentType = TMP_InputField.ContentType.IntegerNumber;
            field.characterLimit = 5;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.richText = false;
            field.customCaretColor = true;
            field.caretColor = new Color(0.96f, 0.96f, 0.96f, 1f);
            field.caretWidth = 2;
            field.caretBlinkRate = 0.85f;
            field.textViewport = host;
            field.textComponent = text;
            field.placeholder = placeholder;
            // 打错字按回车只是回退到原值，不要把框清空。
            field.restoreOriginalTextOnEscape = true;
            field.onSubmit.AddListener(delegate { JumpToFloorFromInput(); });
            jumpField = field;

            // 图标按钮和别的工具按钮同一规格（32 宽、29 高、图标内缩 4/6），
            // 这样这一排读起来是一条线，而不是中间突然插了个陌生的控件。
            CreateIconButton(
                "JumpToFloor",
                root,
                x + fieldWidth + gap,
                buttonWidth,
                GetJumpIconSprite(),
                Palette.TextSecondary,
                JumpToFloorFromInput,
                "跳转到指定格（输入后按回车也行）");
        }

        /// <summary>
        /// 输入框里的文字：横向铺满父级、上下留 1 像素，左边留出内边距。
        ///
        /// TMP_InputField 会按自己的 caret 位置去摆 textComponent，所以这层
        /// 必须是「拉伸锚点」而不是固定尺寸 —— 否则光标和文字会各走各的。
        /// </summary>
        private TextMeshProUGUI CreateStretchedInputText(string name, RectTransform parent,
            float padding, string value, float size, Color color)
        {
            RectTransform rect = CreateRect(name, parent, 0f, 0f, 0f, 0f);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(padding, 1f);
            rect.offsetMax = new Vector2(-padding, -1f);

            TextMeshProUGUI text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.text = value;
            text.fontSize = size;
            text.color = color;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.raycastTarget = false;
            EditorStudioOverlay.ApplyTextShadow(text);
            return text;
        }

        /// <summary>
        /// 从输入框读格号并跳过去。空着或者不是数字就只提示，不乱跳。
        /// </summary>
        internal void JumpToFloorFromInput()
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            string raw = jumpField == null || jumpField.text == null
                ? string.Empty
                : jumpField.text.Trim();
            int wanted;
            if (!int.TryParse(raw, out wanted))
            {
                if (Main.Overlay != null)
                {
                    Main.Overlay.SetTransientStatus("请输入要跳转的格号");
                }
                if (jumpField != null)
                {
                    // 回到输入状态，省得用户再点一次。
                    jumpField.ActivateInputField();
                    jumpField.Select();
                }
                return;
            }

            JumpToFloor(wanted);
        }

        /// <summary>
        /// 跳到指定格：选中它、让预览播放头走过去、再把时间轴滑到那一格。
        ///
        /// 三件事得一起做 —— 只滑时间轴不动播放头，画面还停在原处；
        /// 只动播放头不滑时间轴，落点在视口外，等于没看见。
        /// </summary>
        internal void JumpToFloor(int floorId)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            // 超出范围就夹到两端：用户输入 99999 时应该落在最后一格，
            // 而不是什么都不发生。
            int clamped = Mathf.Clamp(floorId, 0, editor.floors.Count - 1);
            scrFloor target = editor.floors[clamped];
            if (target == null)
            {
                return;
            }

            // 和「从面板加事件」同一条路：只把选中挪过去，别让原版
            // SelectFloor 的跟随逻辑再动一次镜头（cameraJump:false）。
            EditorPlaybackBridge.MarkNextFloorSelect(
                EditorPlaybackBridge.FloorSelectPlayheadSync);
            editor.SelectFloor(target, cameraJump: false);

            // 播放头加速走过去。预览会话没起来时它返回 false ——
            // 那种情况下时间轴照样滑，至少能让用户看到那一格。
            EditorPlaybackBridge.JumpPreviewToFloor(target);

            if (viewInitialized && pixelsPerSecond > 0f)
            {
                float targetTime = (float)target.entryTime;
                if (followMode == TimelineFollowMode.CenteredPlayhead)
                {
                    // 固定播放头：跳转后把镜头摆到跳转格居中。
                    viewGliding = false;
                    viewStartTime = TimelineViewportNavigation.CenteredPlayheadViewStart(
                        targetTime, bodyWidth, EffectivePixelsPerSecond);
                }
                else
                {
                    // 和「定位到播放头」用同一个落点：视口左侧 1/3，
                    // 跳过去之后右边还留着大部分可看的空间。
                    viewGlideTarget = targetTime - bodyWidth * 0.34f
                        / Mathf.Max(1f, EffectivePixelsPerSecond);
                    viewGliding = true;
                }
                MarkManualNavigation();
            }

            if (jumpField != null)
            {
                // 夹过之后就写回夹过的值，用户一眼能看出实际跳到了哪。
                jumpField.SetTextWithoutNotify(clamped.ToString());
            }
            if (Main.Overlay != null)
            {
                Main.Overlay.SetTransientStatus("已跳转到第 " + clamped + " 格");
            }
        }

        /// <summary>跳转按钮的图标，只生成一次。</summary>
        private static Sprite GetJumpIconSprite()
        {
            if (jumpIconSprite != null)
            {
                return jumpIconSprite;
            }
            jumpIconSprite = CreatePinIconSprite(false);
            return jumpIconSprite;
        }

        /// <summary>
        /// 「定位到播放头」的图标：同一枚定位针，但针尖下面多一条短横线
        /// （落点/基线）。整根针相应缩到 88%，给那条线腾出位置 ——
        /// 两个按钮挨着，靠“有没有基线”一眼区分，比换色更稳。
        /// </summary>
        private static Sprite CreateLocatePlayheadIconSprite()
        {
            return CreatePinIconSprite(true);
        }

        /// <summary>
        /// 定位针图标：**map pin**（中间一个圆环）。
        ///
        /// 直接按用户给的 SVG 描：1024×1024 坐标系里四个子路径 ——
        /// 定位针外沿、内沿、圆环外圈、圆环内圈 —— 采样成多边形后用
        /// 奇偶规则填充，等价于 SVG 的填充结果。外框和圆环都是实心带，
        /// 不是描边，所以水滴的尖端是尖的、圆环宽度处处一致。
        ///
        /// `withBaseline` 为真时再加一条针尖下方的横线（定位到播放头用）。
        /// </summary>
        private static Sprite CreatePinIconSprite(bool withBaseline)
        {
            const int size = 24;
            const int samples = 4;
            const int big = size * samples;

            // 三次贝塞尔采样。步数按 96×96 的采样网格定：24 步在
            // 最大的一圈上每步约 7 个采样像素，肉眼已经看不出多边形。
            void AddCubic(List<Vector2> points, Vector2 start, Vector2 control1,
                Vector2 control2, Vector2 end)
            {
                const int steps = 24;
                for (int i = 1; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    float u = 1f - t;
                    points.Add(u * u * u * start
                        + 3f * u * u * t * control1
                        + 3f * u * t * t * control2
                        + t * t * t * end);
                }
            }

            void AddCircle(List<Vector2> points, float centerX, float centerY, float radius)
            {
                const int steps = 64;
                for (int i = 0; i < steps; i++)
                {
                    float angle = i * Mathf.PI * 2f / steps;
                    points.Add(new Vector2(centerX + Mathf.Cos(angle) * radius,
                        centerY + Mathf.Sin(angle) * radius));
                }
            }

            // ---- 子路径 1：定位针外沿（尖端朝下）----
            var pinOuter = new List<Vector2>(96);
            pinOuter.Add(new Vector2(512f, 0f));
            AddCubic(pinOuter, new Vector2(512f, 0f),
                new Vector2(744.374857f, 0f), new Vector2(928.914286f, 195.072f),
                new Vector2(928.914286f, 427.008f));
            AddCubic(pinOuter, new Vector2(928.914286f, 427.008f),
                new Vector2(928.914286f, 656.530286f), new Vector2(761.417143f, 883.2f),
                new Vector2(537.526857f, 1009.6f));
            pinOuter.Add(new Vector2(512f, 1024f)); // 针尖
            pinOuter.Add(new Vector2(486.473143f, 1009.6f));
            AddCubic(pinOuter, new Vector2(486.473143f, 1009.6f),
                new Vector2(262.582857f, 883.2f), new Vector2(95.085714f, 656.530286f),
                new Vector2(95.085714f, 427.008f));
            AddCubic(pinOuter, new Vector2(95.085714f, 427.008f),
                new Vector2(95.085714f, 195.072f), new Vector2(279.625143f, 0f),
                new Vector2(512f, 0f));

            // ---- 子路径 2：定位针内沿（外沿内缩约 101.7）----
            var pinInner = new List<Vector2>(96);
            var innerStart = new Vector2(512f, 101.668571f);
            pinInner.Add(innerStart);
            AddCubic(pinInner, innerStart,
                new Vector2(340.699429f, 101.668571f), new Vector2(198f, 246.930285f),
                new Vector2(198f, 427.008f));
            AddCubic(pinInner, new Vector2(198f, 427.008f),
                new Vector2(198f, 601.673143f), new Vector2(323.659429f, 790.235429f),
                new Vector2(512f, 906.313143f));
            AddCubic(pinInner, new Vector2(512f, 906.313143f),
                new Vector2(700.342857f, 790.235429f), new Vector2(826f, 601.673143f),
                new Vector2(826f, 427.008f));
            AddCubic(pinInner, new Vector2(826f, 427.008f),
                new Vector2(826f, 246.857143f), new Vector2(683.300571f, 101.668571f),
                new Vector2(512f, 101.668571f));

            // ---- 子路径 3 / 4：中间圆环的外圈与内圈 ----
            // 圆心在定位针头部中心，半径 177.81 / 76.215。
            var ringOuter = new List<Vector2>(64);
            var ringInner = new List<Vector2>(64);
            AddCircle(ringOuter, 512f, 420.425f, 177.81f);
            AddCircle(ringInner, 512f, 420.425f, 76.215f);

            List<Vector2>[] contours = { pinOuter, pinInner, ringOuter, ringInner };

            // 「定位到播放头」那版：整根针缩到 88%、往下挪一点，
            // 针尖停在横线上方而不是压住它。这里只算缩放参数 ——
            // 采样时做逆变换，省得把两百多个顶点再复制一遍。
            float pinScale = withBaseline ? 0.88f : 1f;
            float pinTop = withBaseline ? 12.8f : 0f;

            // 奇偶规则：落在这几个子路径里的次数是奇数就填。
            // 针身带 = 外沿里 + 内沿外（1 次）；圆环带 = 外沿 + 内沿 +
            // 圆环外圈（3 次）；圆环的孔 = 4 次，不填。
            bool Inside(List<Vector2> polygon, float x, float y)
            {
                bool inside = false;
                for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
                {
                    Vector2 a = polygon[i];
                    Vector2 b = polygon[j];
                    if ((a.y > y) != (b.y > y))
                    {
                        float t = (y - a.y) / (b.y - a.y);
                        if (x < a.x + t * (b.x - a.x))
                        {
                            inside = !inside;
                        }
                    }
                }
                return inside;
            }

            bool[] on = new bool[big * big];
            const float scale = 1024f / big;
            for (int y = 0; y < big; y++)
            {
                // 纹理第 0 行是底边，而 SVG 的 y 轴朝下 —— 采样时翻一下，
                // 针尖才会落在图标底部。
                float sy = 1024f - (y + 0.5f) * scale;
                for (int x = 0; x < big; x++)
                {
                    float sx = (x + 0.5f) * scale;
                    // 逆变换回“未缩放的 1024 空间”再测子路径。
                    float px = 512f + (sx - 512f) / pinScale;
                    float py = (sy - pinTop) / pinScale;
                    bool filled = false;
                    for (int c = 0; c < contours.Length; c++)
                    {
                        if (Inside(contours[c], px, py))
                        {
                            filled = !filled;
                        }
                    }
                    // 横线不参与缩放，直接在真实坐标里测；它和针身
                    // 不重叠，所以异或不会抵消。
                    if (withBaseline && sx >= 280f && sx <= 744f
                        && sy >= 954f && sy <= 998f)
                    {
                        filled = !filled;
                    }
                    on[y * big + x] = filled;
                }
            }

            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            Color32[] pixels = new Color32[size * size];
            const int perPixel = samples * samples;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int hits = 0;
                    for (int sy = 0; sy < samples; sy++)
                    {
                        int row = (y * samples + sy) * big + x * samples;
                        for (int sx = 0; sx < samples; sx++)
                        {
                            if (on[row + sx])
                            {
                                hits++;
                            }
                        }
                    }
                    byte alpha = (byte)Mathf.RoundToInt(255f * hits / perPixel);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();
            texture.filterMode = FilterMode.Bilinear;
            return Sprite.Create(texture, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>
        /// 左侧那块竖条：装饰物列表。
        ///
        /// 它挂在 root 上、而不是 viewport 里——viewport 上有 RectMask2D，
        /// 会把画到它边界外的东西裁掉，而竖条本来就落在 viewport 左边。
        /// 背景用 TimelineCard，跟事件画布同一档，两块读起来是同一层表面。
        ///
        /// 高度按整块面板算，跟事件按钮占几行无关——见 DecoPaneTop。
        /// </summary>
        /// <summary>
        /// 接上外部建好的装饰物竖条。
        ///
        /// 它原本由本视图建在自己的面板里（贴着左边一条竖的），现在搬到
        /// 左栏、和媒体网格上下分栏——时间轴因此腾出了整宽。
        ///
        /// 但**通知关系不能断**：数据什么时候变、选中什么时候变，只有本视图
        /// 知道（它持有事件表），所以竖条由宿主建、建好后注入回来。
        /// </summary>
        internal void AttachDecorationPane(EditorDecorationList pane)
        {
            decoPane = pane;
        }


        private void RefreshData(bool force)
        {
            // 拖动期间绝不能重建 TimelineItem。
            //
            // 拖动中的操作对象是 marker.Item，而这个方法会把所有 item
            // 换成新造的一批，手上的引用当场变成孤儿——后续 OnDrag 改的是
            // 一个已经不在任何行里的对象，表现为「拖到一半块就不动了」。
            // 松手提交后 dataFingerprint 会变，紧接着的那次轮询
            // 自然会重建，所以这里直接跳过不会漏掉刷新。
            if (blockDragActive && !force)
            {
                return;
            }

            scnEditor editor = scnEditor.instance;
            int fingerprint = ComputeDataFingerprint(editor);
            if (!force && dataFingerprintValid && fingerprint == dataFingerprint)
            {
                return;
            }

            // 保住纵向滚动位置。
            //
            // 下面那句 verticalScrollOffset = 0f 是给「换了一张谱面」
            // 准备的，但这个方法也会被「同一次编辑的增量刷新」调用
            // （比如刚加了一个事件）。两者都清零，会让用户每加一个
            // 事件，时间轴就跳回顶部——他正在看下面那些行的时候尤其烦。
            float keptScroll = verticalScrollOffset;

            dataFingerprint = fingerprint;
            dataFingerprintValid = true;
            for (int i = 0; i < LaneCount; i++)
            {
                laneItems[i].Clear();
            }
            // **清单被换掉了，版本必须记上。**
            //
            // 下面 AddTimelineItem 造的全是**新对象**（颜色也是新算的），
            // 但 dataFingerprint 只反映谱面内容 —— 换配色这种「谱面没动、
            // 只是重算颜色」的刷新指纹不变。EnsureBlockPlacements 的
            // cachedOrdered 缓存要是只看指纹，就会一直抱着上一批旧 item
            // （见那边字段上的长注释）。版本号单独记，才分得清
            // 「清单换了」和「谱面变了」这两件事。
            laneItemsVersion++;
            verticalScrollOffset = 0f;

            totalDuration = 0f;
            // **这里不清 `navigationDuration`。**
            // 清了之后只要 `CollectBlocks` 早退一帧（静止帧就会早退），
            // `ClampViewStart` 会把视图夹到 0 —— 时间轴当场跳回开头。
            // 它现在由 `Update` 每帧按 `blockContentEnd` 重算，不需要在这里重置。
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                // 空谱面也把滚动位置装回去，否则退出到这里时它会
                // 停在零，而 keptScroll 白留一份。
                verticalScrollOffset = keptScroll;
                layoutDirty = true;
                // 谱面数据重建成空集了，块清单也得跟着重绑。
                MarkBlocksDirty();
                return;
            }

            int order = 0;
            foreach (LevelEvent levelEvent in editor.events)
            {
                AddTimelineItem(editor, levelEvent, false, order++);
            }
            foreach (LevelEvent decoration in editor.decorations)
            {
                AddTimelineItem(editor, decoration, true, order++);
            }
            for (int i = 0; i < LaneCount; i++)
            {
                laneItems[i].Sort(CompareTimelineItems);
            }

            totalDuration = Mathf.Max(totalDuration, Convert.ToSingle(editor.floors[editor.floors.Count - 1].entryTime));
            // **横向范围不取 `totalDuration`。**
            //
            // 它跟的是"最后一格"，而谱面末尾完全可能挂着一大段没有事件的空档
            // （那种两百万秒级的时长就这么来的）。拿它当滚动上限，右边就是一整片
            // 空白。范围交给 `CollectBlocks` 按最后一个块的**起点**去定 ——
            // **这里不要清 `navigationDuration`**，清了而 `CollectBlocks`
            // 又早退的话，`ClampViewStart` 会把视图夹回 0（时间轴跳回开头）。
            if (selectedEvent != null && !ContainsEventReference(selectedEvent))
            {
                selectedEvent = null;
            }

            // 多选里也要清掉**已经不在谱面里**的条目 —— 撤销 / 联机覆盖都会
            // 把事件对象换掉，留着旧引用会让"选中 N 个"一直报着已删除的东西。
            if (multiSelection.Count > 0)
            {
                multiSelection.RemoveWhere(delegate (LevelEvent candidate)
                {
                    return candidate == null || !ContainsEventReference(candidate);
                });
            }

            // 装回刚才保住的滚动位置，再按新的内容高度夹一次——
            // 谱面变短时它会把值收进合法范围。
            verticalScrollOffset = keptScroll;
            ClampViewStart();
            ClampVerticalScroll();
            UpdateSummary();
            layoutDirty = true;

            // **事件清单变了，成员表要跟它对一次。**
            //
            // 块被别的途径删掉（原生面板、撤销、联机远端）之后，它还挂在
            // 成员表里 —— 不对齐的话成员计数和"选中整组"都会带上一个
            // 不存在的块。用户选的语义是"自动从模块里移除，不弹提示"。
            //
            // 只置脏、不做几何重算：`EnsureModuleMembersReady` 会清掉失效引用，
            // 并把被整体替换过的事件（原生撤销）按身份键认回来。
            moduleMembersDirty = true;

            // 车道图标是在预览面板建按钮时取的，而那时谱面数据可能还没进来。
            // 数据一刷新就让那边再取一次：GetLaneIcon 的回退分支依赖事件已就绪。
            if (owner != null)
            {
                owner.RefreshLaneFilterIcons();
                // 放置事件面板的图标同样依赖谱面数据，一并刷新。
                RefreshEventPalette();
            }

            // **真正重建完 laneItems 了，块绑定必须立即置脏。**
            // 不能只靠 dataFingerprint：那个判等虽然也变了，但把这一笔显式记上，
            // 脏标记的语义才是完整的（数据变了 = 必须重绑），也免得哪天
            // 指纹的算法改动把这层保障带走。
            MarkBlocksDirty();
        }

        // ==== 以下方法从备份原样拼回（英文注释）====

        private void AddTimelineItem(scnEditor editor, LevelEvent levelEvent, bool isDecoration, int order)
        {
            if (levelEvent == null)
            {
                return;
            }

            TimelineLane lane;
            if (!TryClassify(levelEvent.eventType, isDecoration, out lane))
            {
                return;
            }
            float startTime = GetEventStartTime(editor, levelEvent);
            float duration = GetEventDuration(editor, levelEvent);
            var item = new TimelineItem
            {
                Event = levelEvent,
                Lane = lane,
                StartTime = startTime,
                Duration = duration,
                FloorId = levelEvent.floor,
                SourceOrder = order,
                IsDecoration = isDecoration,
                Active = levelEvent.active,
                Name = GetTimelineItemName(levelEvent, lane),
                BlockColor = GetEventTypeColor(levelEvent.eventType, lane),
                LabelColor = GetEventLabelColor(levelEvent.eventType, lane),
                // 这三个每帧每块都要用 —— 在这里算一次，别留到 CollectBlocks。
                Resizable = GetCanResize(levelEvent),
                Icon = GetEventIcon(levelEvent),
                Ease = GetTimelineEase(levelEvent)
            };
            laneItems[(int)lane].Add(item);
            totalDuration = Mathf.Max(totalDuration, startTime + duration);
        }

        /// <summary>
        /// 这个事件能不能拉时长 —— 判据和 `CanResizeItem` 完全一样，只是按事件问。
        /// 建 `TimelineItem` 那一步要用这个答案，那时 item 还没造出来。
        /// </summary>
        private static bool GetCanResize(LevelEvent levelEvent)
        {
            if (levelEvent == null || levelEvent.info == null)
            {
                return false;
            }
            Dictionary<string, ADOFAI.PropertyInfo> properties = levelEvent.info.propertiesInfo;
            return properties != null && properties.ContainsKey("duration");
        }

        /// <summary>
        /// 给每个事件补算身份（`Key`）：**类型 + 格 + 同类型同格里的序号**。
        ///
        /// **为什么序号要按「同类型同格」分组数**：只用「类型 + 格」的话，
        /// 同一格上的两个 MoveCamera 会算出同一个身份、在工程表里互相覆盖，
        /// 布局就串了。加了组内序号才分得开。
        ///
        /// **组内按文件序数**（调用方给的清单已经按 `SourceOrder` 排好），
        /// 所以稳定性来自「在谱面文件里的先后」，而不是会被外部编辑搅乱的数组下标。
        ///
        /// 什么会改这个身份：在 AES **之外**往同一格插/删同类型事件 ——
        /// 那之后的序号整体挪一位，就是约定的「名册对不上」。
        /// 改参数、改别的格、加别的类型，都不动它。
        /// </summary>
        private void EnsureEventKeys(List<TimelineItem> ordered)
        {
            if (ordered == null)
            {
                return;
            }

            // **身份 = `类型 : 格 : 起点时间 : 参数`**（不碰谱面，不写任何字段）。
            //
            // 为什么这个组合在这一版是稳的：
            //   · **改参数**（透明度、颜色、缓速…）→ 键确实会变，但重绑那边
            //     有"按位置兜底"（见 `RebindBlockPlacements`），改完块**留在原地**；
            //   · **拖动** → `PreviewBlockDrag` 只写 `placement`（画布预览），
            //     事件数据要等 `EndBlockDrag` 才提交 —— 拖动**全程**键不变；
            //     但**提交之后**格和时间都变了，键跟着变，所以重绑那边还留了一手
            //     「按事件对象认」（见 `RebindBlockPlacements` 里的 `oldRowsByEvent`），
            //     否则拖完块会掉到最下面一行；
            //   · **撤销 / 重做** → 事件回到哪个状态，键就是那个状态的键；
            //   · **加 / 删事件** → 只有那一个的键消失，别的照旧。
            //
            // **第四段（参数）是不能省的**：同一格上可以叠着好几个同类型、
            // 同时刻的事件 —— 最常见的是一格挂三个 SetFilter。前三段对它们
            // 完全一样，不靠参数就分不开，保存时互相覆盖、重绑时全挤回同一行。
            // 实测症状：「三个滤镜叠在一起，手动分开又自动叠回去」。
            for (int i = 0; i < ordered.Count; i++)
            {
                TimelineItem item = ordered[i];
                if (item == null)
                {
                    continue;
                }
                if (item.Event == null)
                {
                    item.Key = null;
                    continue;
                }
                // **算过一次就别再算。**
                //
                // 这个方法挂在每帧都会跑的 `EnsureBlockPlacements` 上，而 `item`
                // 只在**重新分析谱面**时才重建（见那边的注释：换一批新对象），
                // 不是每帧新造的 —— 所以重复计算纯属浪费。偏偏它一点都不便宜：
                // 每个事件都要取一遍参数字典、把 `键=值` 拼成字符串、**再对这些
                // 字符串排序**、最后 join 起来。
                //
                // 大规模实测（2286 个块）：`CollectBlocks` 一共 37.5ms，而真正的
                // 绘制只占 0.1ms —— 钱基本都花在这儿。加上这一句，它只在必要时算。
                if (item.Key != null)
                {
                    continue;
                }
                item.Key = (int)item.Event.eventType + ":" + item.FloorId
                    + ":" + item.StartTime.ToString("F4")
                    + ":" + HashEventData(item.Event);
            }
        }

        /// <summary>
        /// 把一个事件的参数拼成一个可用于比较的字符串。
        ///
        /// **按键排序之后再拼**：字典的遍历顺序不保证，不排序的话同一个事件
        /// 两次算出来的串可能不同，键就会自己抖。
        ///
        /// 只用来**区分同一批里的事件**，不要求它完美 —— 值里的复合类型
        /// （数组之类）`ToString()` 出来是一样的，那种情况下两个事件会被当成
        /// 同一个键、互相覆盖。实测那不影响：位置一样、它们本来就该在同一行。
        /// </summary>
        private static string HashEventData(LevelEvent levelEvent)
        {
            Dictionary<string, object> data = levelEvent.GetData();
            if (data == null || data.Count == 0)
            {
                return "";
            }
            var parts = new List<string>(data.Count);
            foreach (KeyValuePair<string, object> pair in data)
            {
                parts.Add(pair.Key + "="
                    + (pair.Value == null ? "null" : pair.Value.ToString()));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join("|", parts);
        }

        private void RebuildDynamicRows()
        {
            // 参与装箱的只有可见车道的块。这份清单是**纯局部量**：装完箱就没人
            // 再读它的顺序了（原来最后还有一次按时间重排的 `Sort`，那是喂给已删的
            // 分类框池的），所以不挂字段。
            var layoutItems = new List<TimelineItem>();
            for (int lane = 0; lane < LaneCount; lane++)
            {
                if (LaneIsVisible((TimelineLane)lane))
                {
                    layoutItems.AddRange(laneItems[lane]);
                }
            }
            layoutItems.Sort(CompareTimelineItemsForLayout);

            layoutRows.Clear();
            float minimumDuration = (MinimumPointEventWidth + EventGap)
                / Mathf.Max(1f, pixelsPerSecond);
            // **所有可见事件按时间重叠全局装箱**，不再按事件类型分桶 ——
            // 分组装箱是旧「分类卷帘」模型的骨架，那一整套（分类框、折叠、
            // 每框独立滚动）已经删掉，分类收窄现在靠预览工具栏那排车道图标。
            //
            // 每个事件贪心放进第一个放得下的行，行高固定。
            for (int itemIndex = 0; itemIndex < layoutItems.Count; itemIndex++)
            {
                TimelineItem item = layoutItems[itemIndex];

                float layoutDuration = Mathf.Max(item.Duration, minimumDuration);
                var interval = new RowInterval
                {
                    StartTime = item.StartTime,
                    EndTime = item.StartTime + layoutDuration,
                    Item = item
                };

                // 每行的区间按 StartTime 有序，从上往下扫到第一个放得下的就停 ——
                // 长块先占住上面的行，和它重叠的都被挤到下面去。
                int rowIndex = 0;
                int insertionIndex = 0;
                for (; rowIndex < layoutRows.Count; rowIndex++)
                {
                    if (TryFindRowInsertion(layoutRows[rowIndex], interval, out insertionIndex))
                    {
                        break;
                    }
                }
                if (rowIndex == layoutRows.Count)
                {
                    layoutRows.Add(new List<RowInterval>());
                    insertionIndex = 0;
                }

                item.DisplayRow = rowIndex;
                layoutRows[rowIndex].Insert(insertionIndex, interval);
            }

            // 这里原来还有一次 `BuildRowTable()` —— 它把 marker 池、分类框池、
            // 表头池、行底衬池、标尺池全建出来。现在时间轴是 ImGui 画的，
            // 那些池子一个都不用了，连创建一起删了。
            //
            // 紧随其后的那次 `layoutItems.Sort(CompareTimelineItems)` 也一起删了：
            // 它喂的就是那几个池子的遍历顺序，池子没了之后这一句排的是个再也没人
            // 读的局部清单 —— 纯空转。

            // **重建「事件 → 排版格」索引。** `layoutRows` 只在这里被改，所以放在
            // 这里就永远同步（见 `itemByEvent` 的说明）。同一个事件在同一帧里
            // 只会有一段区间，重复时保留先出现的那一个，行为和原来的线性扫描一致
            // （线性扫描也是返回第一个命中的）。
            itemByEvent.Clear();
            for (int r = 0; r < layoutRows.Count; r++)
            {
                List<RowInterval> intervals = layoutRows[r];
                for (int i = 0; i < intervals.Count; i++)
                {
                    TimelineItem indexed = intervals[i].Item;
                    if (indexed == null || indexed.Event == null)
                    {
                        continue;
                    }
                    if (!itemByEvent.ContainsKey(indexed.Event))
                    {
                        itemByEvent.Add(indexed.Event, indexed);
                    }
                }
            }

            layoutDirty = false;
            ClampVerticalScroll();
            UpdateSummary();
        }

        /// <summary>
        /// The editor icon for an event type, straight from the sprite table the game
        /// fills when the editor opens. Also used by the lane filter icons.
        /// </summary>
        private static Sprite GetTypeIcon(LevelEventType eventType)
        {
            if (GCS.levelEventIcons == null)
            {
                return null;
            }

            Sprite icon;
            return GCS.levelEventIcons.TryGetValue(eventType, out icon) ? icon : null;
        }

        /// <summary>
        /// The band a row belongs to, by the full row table (headers included). Only
        /// meaningful for rows that belong to a band; a row a collapsed band hides
        /// still resolves, which keeps a stale DisplayRow harmless.
        /// </summary>

        private static bool TryFindRowInsertion(
            List<RowInterval> intervals,
            RowInterval candidate,
            out int insertionIndex)
        {
            int low = 0;
            int high = intervals.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (intervals[middle].StartTime < candidate.StartTime)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            insertionIndex = low;
            bool overlapsPrevious = insertionIndex > 0
                && intervals[insertionIndex - 1].EndTime > candidate.StartTime + 0.0001f;
            bool overlapsNext = insertionIndex < intervals.Count
                && intervals[insertionIndex].StartTime < candidate.EndTime - 0.0001f;
            return !overlapsPrevious && !overlapsNext;
        }

        /// <summary>
        /// Content-space Y of the last row a band shows, in the band's current state.
        /// </summary>

        /// <summary>
        /// How many of a band's visible rows start below the viewport. Counted from the
        /// far end so a band with thousands of rows does not walk all of them.
        /// </summary>

        /// <summary>
        /// The editor icon the game uses for an event type. The table is filled by
        /// scnEditor when the editor opens, so it is normally present; a missing entry
        /// just means the block is laid out without an icon.
        /// </summary>

        /// <summary>
        /// The editor icon the game uses for an event type. The table is filled by
        /// scnEditor when the editor opens, so it is normally present; a missing entry
        /// just means the block is laid out without an icon.
        /// </summary>
        private static Sprite GetEventIcon(LevelEvent levelEvent)
        {
            if (levelEvent == null || GCS.levelEventIcons == null)
            {
                return null;
            }

            Sprite icon;
            return GCS.levelEventIcons.TryGetValue(levelEvent.eventType, out icon) ? icon : null;
        }

        /// <summary>
        /// Reads the ease a timeline item animates with. Returns Linear when the
        /// property is absent or disabled, matching how the evaluator treats an
        /// unspecified ease.
        /// </summary>

        /// <summary>
        /// Reads the ease a timeline item animates with. Returns Linear when the
        /// property is absent or disabled, matching how the evaluator treats an
        /// unspecified ease.
        /// </summary>
        internal static Ease GetTimelineEase(LevelEvent levelEvent)
        {
            if (levelEvent == null || levelEvent.GetData() == null
                || !levelEvent.GetData().ContainsKey("ease"))
            {
                return Ease.Linear;
            }

            bool disabled;
            if (levelEvent.disabled != null
                && levelEvent.disabled.TryGetValue("ease", out disabled) && disabled)
            {
                return Ease.Linear;
            }

            object value;
            if (!levelEvent.GetData().TryGetValue("ease", out value) || value == null)
            {
                return Ease.Linear;
            }

            if (value is Ease)
            {
                return (Ease)value;
            }

            try
            {
                return (Ease)Enum.Parse(typeof(Ease), value.ToString(), true);
            }
            catch
            {
                return Ease.Linear;
            }
        }

        // Curvature of each ease, sampled once over the normalised domain. The view
        // mirrors the game's own EaseGraphRenderer: sample DOVirtual.EasedValue, then
        // normalise by the peak so overshooting eases such as Back and Elastic fit
        // inside the block instead of being clipped.
        private static readonly Dictionary<Ease, float[]> EaseCurveValues = new Dictionary<Ease, float[]>();

        // The curve is drawn as a line strip of this many segments. Block widths vary
        // by a factor of ~30, so a fixed segment count would leave the widest blocks
        // visibly faceted; 128 keeps a 1800px block under 7px per segment.
        private const int EaseCurveSamples = 128;

        // Stroke width in UI pixels, and how far the curve stays clear of the block
        // outline. Linear and Quad rest flat against the top and bottom edges, so
        // without the inset the stroke merges into the block border.
        // Feathering spreads the stroke's apparent weight, so the solid core is set a
        // little wider than a plain hairline to end up reading as the same thickness.
        // 1.4 → 2.4：块变小/变暗之后 1.4 的线几乎看不见。

        internal const float EaseCurveThickness = 2.4f;

        // Width of the feathered edge drawn outside the stroke, in UI pixels. A hard
        // edged strip stair-steps once a steep ease is squeezed into a block only ~18
        // pixels tall; fading the outermost band to transparent lets those steps blend
        // into each other. The strip is then cut back by the whole feathered width so
        // even the faint outer edge stays inside its rect.
        private const float EaseCurveFeather = 0.75f;

        // Radius of the dot capping each end of the curve, and the width of its feathered
        // rim. The dot needs its own, thinner feather: the stroke's is proportionally
        // large enough that reusing it would leave a core barely wider than the stroke
        // itself, and the dot would read as a blunt line end rather than a marker.
        // 2.2 → 3.4：端点圆点原来和线同宽，视觉上读不出"这里有端点"。
        internal const float EaseCurveDotRadius = 3.4f;
        private const float EaseCurveDotFeather = 0.6f;

        /// <summary>
        /// 把所有缓速类型的采样点先算出来。
        ///
        /// 每种 `Ease` 第一次被画到时要现算 `EaseCurveSamples`（128）个采样点，
        /// 每个都是一次 `DOVirtual.EasedValue`。一张用了好几种缓速的谱，
        /// 这些计算全挤在进时间轴的头几帧里 —— 用户看到的就是
        /// "事件块上的缓速曲线加载很慢"。
        ///
        /// 放这里给加载页调（F8 打开工作台时），逐帧摊不摊开都无所谓：
        /// 全部算一遍也就几十次 × 128，加载页本来就压着最短 0.35 秒。
        /// </summary>
        internal static void PrecomputeEaseCurves()
        {
            System.Array all = System.Enum.GetValues(typeof(Ease));
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    GetEaseCurveValues((Ease)all.GetValue(i));
                }
                catch
                {
                    // 个别占位档（`Unset` / `INTERNAL_*`）算不出来不影响别的，跳过。
                }
            }
        }

        private static float[] GetEaseCurveValues(Ease ease)
        {
            float[] cached;
            if (EaseCurveValues.TryGetValue(ease, out cached))
            {
                return cached;
            }

            float[] values = new float[EaseCurveSamples];
            float peak = 0f;
            for (int i = 0; i < EaseCurveSamples; i++)
            {
                float ratio = (float)i / (EaseCurveSamples - 1);
                float value = DOVirtual.EasedValue(0f, 1f, ratio, ease);
                values[i] = value;
                if (value > peak)
                {
                    peak = value;
                }
            }

            if (peak > 1f)
            {
                float scale = 1f / peak;
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] *= scale;
                }
            }

            EaseCurveValues[ease] = values;
            return values;
        }
        /// <summary>
        /// An Image whose geometry is a curve instead of a quad. Subclassing is what
        /// makes this reliable: CanvasUpdateRegistry rebuilds every graphic each time it
        /// is marked dirty, so a mesh pushed straight onto the canvas renderer would be
        /// overwritten by the next layout or filter pass.
        /// </summary>
        private sealed class EaseCurveImage : Image
        {
            /// <summary>当前块高对应的缩放系数（OnPopulateMesh 里算，画端点球用）。</summary>
            private float _dotScale = 1f;
            private float[] _values;

            internal void SetCurve(float[] values)
            {
                _values = values;
                // 换了数据必须标脏，否则网格还是上一条曲线的样子。
                SetVerticesDirty();
            }

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (_values == null || _values.Length < 2)
                {
                    return;
                }

                Rect rect = GetPixelAdjustedRect();
                int segments = _values.Length - 1;

                // Two nested strips make up the stroke: a solid core of the requested
                // thickness, and a feathered band around it that fades to transparent.
                // The end dots reach further out than the stroke, so the whole mesh is
                // inset by their radius as well and they still sit inside the block.
                // **粗细/留白跟着块高自适应。**
                //
                // 原来线宽 2.4、羽化 0.75、端点半径 3.4 都是写死的，
                // 三者加起来 inset≈5.35；行高被 ALT+滚轮压到最扁时曲线框只剩
                // 十几像素，上下各让掉 5 像素之后有效高度接近 0 ——
                // 表现就是「所有曲线都拉成一条直线」。
                // 现在按短边等比缩放，并把 inset 压到短边的 28% 以内。
                float shortSide = Mathf.Min(rect.width, rect.height);
                float scale = Mathf.Clamp(shortSide / 42f, 0.45f, 1f);
                _dotScale = scale;
                // **线宽给下限**：最扁一档按比例只剩不到 1px，看起来像断线。
                float thickness = Mathf.Max(1.2f, EaseCurveThickness * scale);
                float inner = thickness * 0.5f;
                float outer = inner + Mathf.Max(0.4f, EaseCurveFeather * scale);
                float inset = Mathf.Min(outer + EaseCurveDotRadius * scale,
                    shortSide * 0.28f);
                float left = rect.xMin + inset;
                float right = rect.xMax - inset;
                float width = right - left;
                float bottom = rect.yMin + inset;
                float height = Mathf.Max(0.01f, rect.height - inset * 2f);

                Color fade = new Color(color.r, color.g, color.b, 0f);
                var vertex = UIVertex.simpleVert;
                float previousX = left;
                float previousY = bottom;
                float startX = left;
                float startY = bottom;
                float endX = left;
                float endY = bottom;
                for (int i = 0; i <= segments; i++)
                {
                    float x = left + width * i / segments;
                    float y = bottom + height * Mathf.Clamp01(_values[i]);
                    if (i == 0)
                    {
                        startX = x;
                        startY = y;
                    }
                    if (i == segments)
                    {
                        endX = x;
                        endY = y;
                    }

                    // Scale the normal by the half thickness so each quad between two
                    // stations spans the stroke's exact width, instead of inheriting
                    // the angle of the segment it belongs to.
                    float normalX = 0f;
                    float normalY = 1f;
                    if (i > 0)
                    {
                        float tangentX = x - previousX;
                        float tangentY = y - previousY;
                        float length = Mathf.Sqrt(tangentX * tangentX + tangentY * tangentY);
                        if (length > 0.0001f)
                        {
                            normalX = -tangentY / length;
                            normalY = tangentX / length;
                        }
                    }

                    vertex.color = fade;
                    vertex.position = new Vector3(x + normalX * outer, y + normalY * outer, 0f);
                    vh.AddVert(vertex);
                    vertex.color = color;
                    vertex.position = new Vector3(x + normalX * inner, y + normalY * inner, 0f);
                    vh.AddVert(vertex);
                    vertex.position = new Vector3(x - normalX * inner, y - normalY * inner, 0f);
                    vh.AddVert(vertex);
                    vertex.color = fade;
                    vertex.position = new Vector3(x - normalX * outer, y - normalY * outer, 0f);
                    vh.AddVert(vertex);

                    previousX = x;
                    previousY = y;
                }

                // Each station contributes four vertices in the order outer+, inner+,
                // inner-, outer-, so one segment is the solid core between the two
                // inner edges plus one feathered band on each side.
                for (int i = 0; i < segments; i++)
                {
                    int current = i * 4;
                    int next = current + 4;
                    vh.AddTriangle(current, next, current + 1);
                    vh.AddTriangle(current + 1, next, next + 1);
                    vh.AddTriangle(current + 1, next + 1, current + 2);
                    vh.AddTriangle(current + 2, next + 1, next + 2);
                    vh.AddTriangle(current + 2, next + 2, current + 3);
                    vh.AddTriangle(current + 3, next + 2, next + 3);
                }

                AddDot(vh, startX, startY);
                AddDot(vh, endX, endY);
            }

            /// <summary>
            /// Caps an end of the curve with a small filled disc, built from a centre
            /// vertex ringed by a feathered rim so it antialiases like the stroke does.
            /// </summary>
            private void AddDot(VertexHelper vh, float centreX, float centreY)
            {
                const int wedges = 12;
                int centre = vh.currentVertCount;
                var vertex = UIVertex.simpleVert;
                vertex.color = color;
                vertex.position = new Vector3(centreX, centreY, 0f);
                vh.AddVert(vertex);

                // **端点球也跟着块高缩。** 下限 1.6px，最扁时仍看得见一个点。
                float radius = Mathf.Max(1.6f, EaseCurveDotRadius * _dotScale);
                float feather = Mathf.Max(0.35f, EaseCurveDotFeather * _dotScale);
                float inner = Mathf.Max(0.6f, radius - feather);
                Color fade = new Color(color.r, color.g, color.b, 0f);
                for (int i = 0; i < wedges; i++)
                {
                    float angle = Mathf.PI * 2f * i / wedges;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);

                    vertex.color = color;
                    vertex.position = new Vector3(
                        centreX + cos * inner, centreY + sin * inner, 0f);
                    vh.AddVert(vertex);

                    vertex.color = fade;
                    vertex.position = new Vector3(
                        centreX + cos * radius,
                        centreY + sin * radius,
                        0f);
                    vh.AddVert(vertex);
                }

                for (int i = 0; i < wedges; i++)
                {
                    int innerCurrent = centre + 1 + i * 2;
                    int outerCurrent = innerCurrent + 1;
                    int innerNext = centre + 1 + (i + 1) % wedges * 2;
                    int outerNext = innerNext + 1;
                    vh.AddTriangle(centre, innerCurrent, innerNext);
                    vh.AddTriangle(innerCurrent, outerCurrent, outerNext);
                    vh.AddTriangle(innerCurrent, outerNext, innerNext);
                }
            }
        }
        // ---------------------------------------------------------------- 块拖动
        //
        // 拖动分两段：拖的时候只改内存里的 TimelineItem（视觉上块跟着橡皮筋
        // 走），松手时才算一次真实编辑——写回 angleOffset / duration / floor，
        // 记一步撤销，并重排布局。
        //
        // 为什么拖动中不写数据：RefreshData 每 0.5 秒轮询一次，而它的指纹
        // 已经把 angleOffset 和 duration 算进去了。拖动中一旦写数据，
        // 下一次轮询就会重建 TimelineItem，把手上这个 marker.Item 变成孤儿，
        // 后续 OnDrag 改的就是一个没人看的对象。
        //
        // 为什么拖动中不置 layoutDirty：RebuildDynamicRows 是贪心装箱，
        // 途中重排会让块在手指底下跳行。只让它在原行内伸缩，松手再整理。

        private bool blockDragActive;

        /// <summary>
        /// 这一轮「收尾丢失」是否已经报过（<see cref="RecoverLostBlockDrag"/> 与
        /// 拖动提交路径共用）。
        ///
        /// 收尾丢失会持续很多帧（每帧都满足判据），不设这个会把日志刷爆。
        /// </summary>
        private bool diagStuckLogged;

        /// <summary>收尾丢失已连续成立几帧（见 <see cref="RecoverLostDrag"/>）。</summary>
        private int lostDragFrames;

        /// <summary>跟随者越界报过几条（限流，免得刷爆日志）。</summary>
        private int diagClampLogged;

        /// <summary>
        /// 兜底：块拖动该收没收，就在这里收掉。
        ///
        /// **为什么要兜底。** 退出拖动本来只有 `marker.OnEndDrag` 一条路 ——
        /// marker 故意不实现 `IPointerUpHandler`（它和 Button 抢事件，见类头注释）。
        /// 那条路会丢的情况是真实存在的：被拖的块滑出视口时如果落进回收循环，
        /// GameObject 一 inactive，Unity 就派发不到 OnEndDrag。拖动中的 marker
        /// 已经被排除在回收之外，但别的路径（重建工作台、切换谱面、切场景）
        /// 同样能让事件到不了。
        ///
        /// 一旦漏掉，`blockDragActive` 就永久挂着，后果是连锁的：块按
        /// `dragPointerLocal` 停在空中（CollectBlocks 的拖动分支）、滚轮被
        /// OnScroll 挡掉、RefreshData 也被跳过（撤回后画面不动）。
        ///
        /// **判据只有一条：左键松了但拖动还挂着。** 拖块只能由左键发起，
        /// 拖动期间左键必然一直按着 —— 不成立就说明收尾丢了。
        ///
        /// 用 `CancelBlockDrag` 而不是 `EndBlockDrag`：事件已经丢了，这一下算
        /// 没拖成，把行表和预览退回起点，不要凭空提交一次用户没松手确认的编辑。
        /// </summary>
        private void RecoverLostDrag()
        {
            bool lostLeft = (blockDragActive || draggingModule != null
                || marqueeActive || marqueePending) && !Input.GetMouseButton(0);
            bool lostRight = (rightPanPending || rightPanActive) && !Input.GetMouseButton(1);
            bool lostCtrlZoom = (ctrlZoomPending || ctrlZoomActive) && !Input.GetMouseButton(1);
            bool lostMiddle = middleDragging && !Input.GetMouseButton(2);
            bool lost = lostLeft || lostRight || lostCtrlZoom || lostMiddle;
            if (!lost)
            {
                lostDragFrames = 0;
                diagStuckLogged = false;
                return;
            }

            // **必须连续两帧都成立才动手。** 事件派发（EventSystem.Update）与
            // 组件 Update 之间的先后没有保证：若本帧 Update 先跑、OnEndDrag 后派发，
            // 只看一帧就会在用户还按着的时候误取消。第二帧还挂着才是真没人来收。
            lostDragFrames++;
            if (lostDragFrames < 2)
            {
                return;
            }

            if (!diagStuckLogged)
            {
                diagStuckLogged = true;
                Main.Logger.Log("[TimelineDrag] 拖动收尾丢失，已自动收掉："
                    + " block=" + blockDragActive
                    + " module=" + (draggingModule == null ? "null" : draggingModule.Name)
                    + " marqueeActive=" + marqueeActive
                    + " members=" + dragOrigins.Count
                    + " item=" + (blockDragItem == null ? "null" : blockDragItem.Name));
            }

            if (lostCtrlZoom || lostMiddle)
            {
                EndHeldZoomCursor(true);
            }
            // **两者收法不同。**
            //   · 块拖动是「预览未提交」—— 取消，行表和预览退回起点，
            //     绝不凭空写一次用户没松手确认的编辑。
            //   · 模块拖动时多边形已经实时挪到位了 —— 走 EndModuleDrag 收
            //     （没真正移动过它内部什么都不记），取消会让框跳回原处。
            if (blockDragActive)
            {
                CancelBlockDrag();
            }
            if (draggingModule != null)
            {
                EndModuleDrag();
            }
            if (lostLeft)
            {
                if (marqueeActive)
                {
                    FinishMarquee("RecoverLostDrag");
                }
                marqueePending = false;
                pointerPressed = false;
                RefreshPointerCapture();
            }
            if (lostCtrlZoom)
            {
                ctrlZoomPending = false;
                ctrlZoomActive = false;
                rightPanPointerValid = false;
                pointerPressed = false;
                RefreshPointerCapture();
            }
            if (lostRight)
            {
                AbortPanScrub();
                rightPanPending = false;
                rightPanPointerValid = false;
                rightPanActive = false;
                pointerPressed = false;
                RefreshPointerCapture();
            }
            if (lostMiddle)
            {
                middleDragging = false;
                pointerPressed = false;
                RefreshPointerCapture();
            }
        }

        /// <summary>
        /// 正在拖的那个 item。
        ///
        /// 用它把拖动中的块**提到最上层**：块同一行里还排着别的块，横向滑动时
        /// 会钻到它们后面，看起来像"拖没了"（松手重排后就又出现了）。
        /// 每帧摆块时都要重提一次 —— marker 是**池化**的，同一个 marker 对象
        /// 下一帧可能被分配给别的 item，只在开始拖时提一次会提错人。
        /// </summary>
        private TimelineItem blockDragItem;

        /// <summary>
        /// 拖动中块要跟的光标位置（**视口坐标：左上原点、y 向下**），
        /// 以及"抓取偏移" —— 按下时块的左上角相对光标的位移。
        ///
        /// 有了抓取偏移，块才是"被拎着走"而不是"左上角吸到光标上"。
        /// </summary>
        private Vector2 dragPointerLocal;
        private Vector2 dragGrabOffset;
        private bool dragPointerValid;

        /// <summary>
        /// 按下时光标的位置。跟随者的**垂直**位移就按它算：
        /// 被拖的那个自由跟光标，跟随者跟同一个垂直偏移 —— 只跟水平的话，
        /// 整组会散成一条斜线（实测就是这个报告）。
        /// </summary>
        private Vector2 dragPressPointerLocal;

        /// <summary>
        /// 拖动开始时，**每个参与拖动的事件**的快照。
        ///
        /// 多选一起拖时每个事件的原始值都不同，而 `blockDragOriginal*` 那几个
        /// 字段只装得下被拖的那一个。所以整批的原始值收在这里，提交时逐个
        /// 传给 CommitBlockDrag。
        ///
        /// **第 0 个永远是被拖的那一个** —— 整批的位移以它为基准算。
        /// </summary>
        private struct DragOrigin
        {
            internal TimelineItem Item;
            internal float Start;

            /// <summary>拖动前 item 上的时长 —— **秒**。只用来说明"要保住多长"。</summary>
            internal float StartDuration;

            /// <summary>
            /// 拖动前**事件数据里的** `duration` —— **拍数**。
            ///
            /// 撤销要还原的是它。这两个千万不能混：数据里存的是拍数，
            /// 而 item 上的 Duration 是秒。拿秒当拍数写回撤销记录，
            /// 撤销之后那个事件的时长就彻底错了（实测：块的长度变了）。
            /// </summary>
            internal float DataDuration;

            internal int Floor;
            internal float AngleOffset;
            internal bool HadDuration;

            /// <summary>
            /// 拖动前块在第几行（纵向）。整批一起拖时，跟随者要按**同一个行位移**
            /// 走，所以每一项都得记下自己的起点。
            /// </summary>
            internal int Row;
        }

        private readonly List<DragOrigin> dragOrigins = new List<DragOrigin>();

        /// <summary>
        /// 拖动开始：记下抓取偏移。有了它，块才是"被拎着走"，
        /// 而不是左上角吸到光标上。
        ///
        /// **坐标系是视口左上角、y 向下那一套。** 以前这里换算到 `markerLayer`，
        /// 而 marker 层已经随 uGUI 后端删掉了；块矩形本来就由
        /// `TimelineBlockGeometry.Compute` 在视口坐标里算出来，两套坐标没有
        /// 再对齐一次的必要 —— 少一层换算就少一处能算错的地方。
        /// </summary>
        private void BeginBlockDragPointer(Vector2 screenPoint, TimelineBlockRect blockRect)
        {
            Vector2 point;
            if (!TryGetViewportPoint(screenPoint, out point))
            {
                dragPointerValid = false;
                return;
            }

            dragPointerLocal = point;
            dragPressPointerLocal = dragPointerLocal;
            dragGrabOffset = dragPointerLocal - new Vector2(blockRect.Left, blockRect.Top);
            dragPointerValid = true;
        }

        private void UpdateBlockDragPointer(Vector2 screenPoint)
        {
            if (!blockDragActive)
            {
                return;
            }

            Vector2 point;
            if (!TryGetViewportPoint(screenPoint, out point))
            {
                return;
            }
            dragPointerLocal = point;
            dragPointerValid = true;

            // **纵向也跟手。**
            //
            // 纵轴不是"改数据"而是"改行号"：这里的行号就是执行优先级
            // （ADOFAI 从上往下执行事件），所以拖动时直接把人挪到目标行、
            // 其余块顺势上下让位 —— 松手不需要再补一次提交。
            //
            // 拉长/缩短不动行：那是改时长，纵向跟着跑会顺手把行号也改了。
            if (blockDragResizing || blockDragItem == null)
            {
                return;
            }

            ApplyBlockDragRowFromPointer();
        }

        /// <summary>
        /// 按当前指针位置 + `blockDragTimeShift` 算块的目标时间并预览。
        ///
        /// **拆出来是为了贴边自动横向滚动**：那种帧指针不动、内容在滚，
        /// 不会触发 `OnDrag`，得每帧自己再算一次 —— 和纵向
        /// `ApplyBlockDragRowFromPointer` 完全同构。
        /// </summary>
        private void ApplyBlockDragTimeFromPointer()
        {
            if (!blockDragActive || blockDragItem == null || !dragPointerValid)
            {
                return;
            }

            float deltaX = dragPointerLocal.x - dragPressPointerLocal.x;
            // 移动要过 3 像素才起效（防手抖）；拉边缘不做这个延时 ——
            // 抓边本身就已经是精确意图了。
            if (blockDragMode == BlockDragMove && Mathf.Abs(deltaX) < BlockDragThreshold)
            {
                return;
            }

            // **贴边横滚换算出来的时间要一起算进来。**
            // 块时间是「指针位移 ÷ 每秒像素」，而视图平移不会改指针坐标；
            // 不把滚动量记在这里，块就停在原处、内容却越滚越远 ——
            // 表现就是「块只能拖一部分，有边界」。见 `blockDragTimeShift`。
            float deltaTime = blockDragTimeShift
                + deltaX / EffectivePixelsPerSecond;
            if (blockDragMode == BlockDragMove)
            {
                float rawStart = blockDragStartTime + deltaTime;
                // **锚点和格线比距离，谁近吸谁**（见 `SnapBlockMoveTime`）。
                // 格线是均匀网格，事件时间却常常不在格上（作者写的
                // angleOffset、或者变速推偏的）；要把这块贴到那块身上，
                // 只有对方的起止时刻吸得准。两种都无条件参与比距离。
                //
                // 喂进去的必须是**原始时间**，不能是吸过格线的值：吸上格线
                // 的那一刻就已经离锚点远了，再用它去找锚点等于白找。
                float start;
                if (!SnapDragEnabled)
                {
                    // Alt 按住 = 临时关吸附（`SnapDragEnabled` 会反转）。
                    // **这一支必须最先判**：原位/锚点两处都不检查它，
                    // 漏掉就等于「按住 Alt 还照样吸」，禁用键形同虚设。
                    start = Mathf.Max(0f, rawStart);
                    snapAnchorHit = float.NaN;
                }
                else if (IsWithinOriginSnap(rawStart, blockDragStartTime,
                    EffectivePixelsPerSecond))
                {
                    // **原位压过锚点。** 竖线已经画在屏幕上了，块拖回去
                    // 却被吸到旁边的锚点上，等于骗人。
                    start = blockDragStartTime;
                    snapAnchorHit = float.NaN;
                }
                else
                {
                    start = SnapBlockMoveTime(rawStart, blockDragStartDuration);
                }
                PreviewBlockDrag(blockDragItem, start, blockDragStartDuration);
            }
            else if (blockDragMode == BlockDragResizeRight)
            {
                float rawEnd = blockDragStartTime + blockDragStartDuration + deltaTime;
                float end = SnapEdgeTime(rawEnd);
                if (end <= blockDragStartTime)
                {
                    // 缩到 0 以下时直接用原始像素值：吸附会把它钉在原地，
                    // 手感上就是"拉到最短之后拽不动了"。
                    end = Mathf.Max(blockDragStartTime, rawEnd);
                    // 这里用的是像素值而不是吸附值了，竖线不能再亮着。
                    snapAnchorHit = float.NaN;
                }
                PreviewBlockDrag(blockDragItem, blockDragStartTime,
                    end - blockDragStartTime);
            }
            else if (blockDragMode == BlockDragResizeLeft)
            {
                float end = blockDragStartTime + blockDragStartDuration;
                float start = SnapEdgeTime(blockDragStartTime + deltaTime);
                if (start >= end)
                {
                    start = Mathf.Clamp(blockDragStartTime + deltaTime, 0f, end);
                    snapAnchorHit = float.NaN;
                }
                PreviewBlockDrag(blockDragItem, start, Mathf.Max(0f, end - start));
            }
        }

        /// <summary>
        /// 按当前指针位置算目标行并整批挪过去。
        ///
        /// 单独拆出来是因为**贴边自动滚动**时指针没动、但内容在滚 —— 那种情况
        /// 不会触发 `OnDrag`，得每帧自己再算一次，否则块停在原地、视口越滚越远。
        /// </summary>
        private void ApplyBlockDragRowFromPointer()
        {
            if (!blockDragActive || blockDragResizing || blockDragItem == null
                || !dragPointerValid)
            {
                return;
            }
            float stride = Mathf.Max(1f, BlockStridePixels);
            float desiredTop = dragPointerLocal.y - dragGrabOffset.y;
            int row = Mathf.Max(0, Mathf.RoundToInt(
                (desiredTop - CurrentViewport.ContentTop) / stride));
            if (blockDragRow >= 0 && row == blockDragRow)
            {
                return;
            }
            blockDragRow = row;

            // **整批一起挪。** 位移以被拖那个为基准（和横向组拖同一套心智）：
            // 抓手落到第几行，其余按各自原来的行号加上同一个位移。
            int deltaRows = dragOrigins.Count > 0 ? row - dragOrigins[0].Row : 0;
            MoveDragGroupRows(deltaRows);
        }

        /// <summary>
        /// 拖块时贴到视口上/下边缘 → 自动纵向滚动。
        ///
        /// 和横向贴边滚动同一套手感：越往边上顶越快（深度平方），松手即停。
        /// 滚完立刻按指针重算目标行，块才跟着一起往下走。
        /// </summary>
        private void TickDragVerticalAutoScroll()
        {
            if (!blockDragActive || blockDragResizing || !dragPointerValid)
            {
                return;
            }
            float zone = EdgeScrollZone;
            float height = Mathf.Max(1f, bodyHeight);
            float y = dragPointerLocal.y;
            float direction = 0f;
            if (y < zone)
            {
                direction = -(1f - Mathf.Clamp01(y / zone));
            }
            else if (y > height - zone)
            {
                direction = 1f - Mathf.Clamp01((height - y) / zone);
            }
            if (Mathf.Abs(direction) < 0.02f)
            {
                return;
            }
            float depth = Mathf.Abs(direction);
            verticalScrollOffset += direction * 900f * depth * depth * Time.unscaledDeltaTime;
            ClampVerticalScroll();
            ApplyBlockDragRowFromPointer();
        }

        /// <summary>
        /// 拖块时贴到视口左/右边缘 → 自动横向滚动（滚的是**时间轴**）。
        ///
        /// 纵向那套（`TickDragVerticalAutoScroll`）早就有，横向一直没有：
        /// 拖动期间横向滚动被禁掉，块就只能走到当前视口的时间范围。
        /// 谱面末尾挂长结算特效（偏移几千到几万秒）时，块永远拖不过去。
        ///
        /// 和纵向同一套手感：越往边上顶越快（深度平方），松手即停。
        /// **滚出来的秒数必须记进 `blockDragTimeShift`** —— 块时间是从
        /// 指针位移算的，只挪视图的话块不跟，等于没滚。
        /// </summary>
        private void TickDragHorizontalAutoScroll()
        {
            if (!blockDragActive || !dragPointerValid)
            {
                return;
            }
            float zone = EdgeScrollZone;
            float x = dragPointerLocal.x;
            float direction = 0f;
            if (x < zone)
            {
                direction = -(1f - Mathf.Clamp01(x / zone));
            }
            else if (x > bodyWidth - zone)
            {
                direction = 1f - Mathf.Clamp01((bodyWidth - x) / zone);
            }
            if (Mathf.Abs(direction) < 0.02f)
            {
                return;
            }
            float depth = Mathf.Abs(direction);
            float seconds = direction * EdgeScrollMaxSpeed * depth * depth
                * Time.unscaledDeltaTime / EffectivePixelsPerSecond;
            float before = viewStartTime;
            viewStartTime += seconds;
            ClampViewStart();
            float moved = viewStartTime - before;
            if (Mathf.Approximately(moved, 0f))
            {
                return;
            }
            // 块跟着视图走同样的秒数，否则块停在原地、内容越滚越远。
            blockDragTimeShift += moved;
            MarkManualNavigation();
            ApplyBlockDragTimeFromPointer();
        }

        /// <summary>
        /// 把排版模式拨到指定值；固定时立刻重排一次。
        ///
        /// 设置窗口的两个分段按钮要能**直接指定**（而不是只能翻转），
        /// 所以真正的活在这里，`ToggleFixedTimelineLayout` 只是包一层。
        /// </summary>
        internal void SetFixedTimelineLayout(bool fixedLayout)
        {
            if (Main.Settings == null || Main.Settings.FixedTimelineLayout == fixedLayout)
            {
                return;
            }
            Main.Settings.FixedTimelineLayout = fixedLayout;
            Main.SaveSettings();
            // **切模式不再重排**（2026-12-06）。固定 / 自由这个开关已经删了，
            // 但 Ctrl+L 和标题行按钮还可能走到这里 —— 保留它们的"翻转"语义，
            // 不保留"翻转即重排"（那会让排版又变成"随手一按就变"）。
            // 真要重排请用「工程 → 重置时间轴排版」。
            if (Main.Overlay != null)
            {
                Main.Overlay.SetTransientStatus(fixedLayout
                    ? "排版：固定（按类型自动分层，Ctrl+L）"
                    : "排版：自由（行号归你，Ctrl+L）");
            }
        }

        /// <summary>切换「固定排版 / 自由排版」（Ctrl+L 走这里）。</summary>
        internal void ToggleFixedTimelineLayout()
        {
            if (Main.Settings == null)
            {
                return;
            }
            SetFixedTimelineLayout(!Main.Settings.FixedTimelineLayout);
        }

        /// <summary>当前是不是「固定排版」（类型优先级自动排）。</summary>
        private static bool FixedTimelineLayout
        {
            get { return Main.Settings != null && Main.Settings.FixedTimelineLayout; }
        }

        /// <summary>
        /// 事件类型的排版优先级（越小越靠上）。
        ///
        /// 用**名字**而不是枚举成员：这样写错一个名字只是排到最后，
        /// 不会编译不过；以后游戏加新事件类型也自动落到"其它"里。
        /// </summary>
        private static readonly string[] LayoutPriorityNames =
        {
            "MoveDecorations",
            "MoveCamera",
            "SetFilter",
            "SetFilterAdvanced",
            "MoveTrack",
            "SetSpeed",
            "Twirl",
            "SetHitsound",
            "Pause",
            "RecolorTrack",
            "AnimateTrack",
            "Bloom",
            "ScreenTile",
            "RepeatEvents",
            "Flash",
            "SetConditionalEvents",
        };

        private static int LayoutPriorityOf(LevelEvent levelEvent)
        {
            if (levelEvent == null)
            {
                return LayoutPriorityNames.Length;
            }
            string name = levelEvent.eventType.ToString();
            for (int i = 0; i < LayoutPriorityNames.Length; i++)
            {
                if (string.Equals(LayoutPriorityNames[i], name, StringComparison.Ordinal))
                {
                    return i;
                }
            }
            return LayoutPriorityNames.Length;
        }

        /// <summary>
        /// 块表是否已经把这一轮事件全建好了。
        ///
        /// 首次打开时 `EnsureBlockPlacements` 会先被调一次（事件清单还没刷完），
        /// 那时块表只有一部分；如果这时就重排，排的是残缺数据，之后再进就
        /// 走老规则 —— 表现就是"首次排版和手动重置的结果不一样"。
        /// </summary>
        private bool BlockTableLooksComplete()
        {
            if (blockPlacements.Count == 0)
            {
                return false;
            }
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return true;
            }
            int expected = 0;
            if (editor.events != null)
            {
                expected += editor.events.Count;
            }
            if (editor.decorations != null)
            {
                expected += editor.decorations.Count;
            }
            // 一块对应一个事件；留一点余量（有些事件不上时间轴）。
            return expected == 0 || blockPlacements.Count >= expected - 1;
        }


        /// <summary>
        /// 按类型优先级重排行号（固定排版）。
        ///
        /// 和旧模型一样**允许同排共用**：同类型里时间不重叠的块会挤进同一行，
        /// 所以 1400+ 个块仍然只占几十行。差别只在"谁先挑行"——
        /// 优先级高的类型先挑，于是自然形成自上而下的分带。
        /// </summary>
        /// <summary>
        /// 按事件类型优先级重排行号（保留给「固定排版」开关用）。
        ///
        /// 每类从上往下分带，同类内按时间先后贪心装箱：能塞进第一排就塞，
        /// 塞不下才新开一排。
        /// </summary>
        internal void RepackRowsByTypePriority()
        {
            if (blockPlacements.Count == 0)
            {
                return;
            }

            // **「重置时间轴排版」锁住的模块成员行号。**
            //
            // 重置之后真正生成最终排布的是这里（`RebindBlockPlacements` 末尾调），
            // 所以锁必须在这里消费 —— 只在 `AssignInitialRows` 用会被这一遍覆盖掉，
            // 用户看到的就是「重置完模块又跑了」。
            // 成员保持原行，非成员块绕开它们装箱；用完即清，只对一次重置生效。
            Dictionary<LevelEvent, int> fixedRows = pendingFixedModuleRows;
            pendingFixedModuleRows = null;

            List<BlockPlacement> ordered = new List<BlockPlacement>(blockPlacements.Count);
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement != null && placement.Item != null)
                {
                    ordered.Add(placement);
                }
            }
            ordered.Sort(delegate (BlockPlacement a, BlockPlacement b)
            {
                int priorityA = LayoutPriorityOf(a.Item.Event);
                int priorityB = LayoutPriorityOf(b.Item.Event);
                if (priorityA != priorityB)
                {
                    return priorityA.CompareTo(priorityB);
                }
                int byTime = a.Time.CompareTo(b.Time);
                return byTime != 0 ? byTime : a.Item.FloorId.CompareTo(b.Item.FloorId);
            });

            // 占位口径**暂时原样保留**（步 3 才改成纯时间，那一步会让缩放彻底退出排版）。
            //
            // 现在仍然是「像素宽换算成秒」：块画出来是
            // `max(BlockMinWidth, 时长×pps − BlockGap)`，两块贴边时若只按
            // 最小块宽占位，视觉上还会蹭在一起（最小缩放档最明显）。
            float perSecond = Mathf.Max(1f, pixelsPerSecond);
            float minSpan = (BlockMinWidth + BlockGap) / perSecond;

            // **装箱交给纯函数**（`Timeline/RowPacking.cs`）。
            //
            // 它内部按「优先级 → 起点 → 次序 → 原下标」排序再做全局首次适配，
            // 和上面 `ordered` 的排序口径一致。多一层**原下标兜底**是为了
            // 可复现 —— `List.Sort` 不稳定，完全相同的两块先后本来不确定。
            var items = new List<RowPackingItem>(ordered.Count);
            int[] pinnedRows = fixedRows == null ? null : new int[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                BlockPlacement placement = ordered[i];
                items.Add(new RowPackingItem
                {
                    Priority = LayoutPriorityOf(placement.Item.Event),
                    Start = placement.Time,
                    Span = Mathf.Max(minSpan,
                        placement.Item.Duration + BlockGap / perSecond),
                    TieBreak = placement.Item.FloorId,
                });
                if (pinnedRows != null)
                {
                    int fixedRow;
                    pinnedRows[i] = placement.Item.Event != null
                        && fixedRows.TryGetValue(placement.Item.Event, out fixedRow)
                        ? fixedRow : -1;
                }
            }
            // **严格分带**（`PackGrouped`），不是全局首次适配 —— 后者会让
            // 后一类的块钻进前一类的空隙里，看起来就是"A 类里混进一个 B"。
            // **全局首次适配**（`Pack`）—— 就是用户 2026-12-06 之前满意的那份效果。
            //
            // 曾经试过两版"严格分带"（`PackGrouped`），都不行：
            //
            //   · 全类型分带 → 几十种类型各占一行，纵向全是空行
            //   · 阈值 3 分带 → 大类型独占一段，但它的块若都在别的时段，
            //     那段在视口里就是几行空白（用户截图里的"很多空行"）
            //
            // 全局首次适配虽然允许后一类的块钻进前一类的空隙（看起来偶尔"交错"），
            // 但**最紧凑、没有空行**，而且这正是用户说"很满意"的那份效果。
            //
            // 交错只在"缩放后重排"时才会显现（每次用新缩放重算）；
            // 那个触发点已经删掉了 —— 现在排版只在「打开谱面」和
            // 「工程 → 重置时间轴排版」时发生。
            int[] packedRows = RowPacking.Pack(items, pinnedRows);
            for (int i = 0; i < ordered.Count && i < packedRows.Length; i++)
            {
                ordered[i].Row = packedRows[i];
            }

            // **脚底置脏。** 早退判据只比 `blocksDirtyVersion`；不 +1 的话
            // 缩放重排完照样早退，块位置要等 30 帧兜底才更新（见字段声明处的说明）。
            blocksDirtyVersion++;
        }

        /// <summary>`list` 里第一个 >= value 的下标（二分）。</summary>
        private static int LowerBound(List<float> list, float value)
        {
            int low = 0;
            int high = list.Count;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (list[mid] < value)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }

        /// <summary>
        /// 把整批选中的块按同一行位移挪过去。
        ///
        /// **行是共享的** —— 1468 个块只占 0~73 行（时间不重叠的块同排一行），
        /// 所以这里只改这一组的行号，**绝不动别人的**。
        /// （早先按"一块一行"整体重排过一次，把 1468 个块摊成 1468 行，
        ///   全滚到视口外，看起来就是"块全没了"。）
        ///
        /// 上下界：不小于 0，不越过现有最后一行 —— 拖出很远的话块会掉到视口外，
        /// 用户既看不见也拖不回来。
        /// </summary>
        private void MoveDragGroupRows(int deltaRows)
        {
            if (dragOrigins.Count == 0)
            {
                return;
            }
            int maxRow = 0;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                if (blockPlacements[i] != null)
                {
                    maxRow = Mathf.Max(maxRow, blockPlacements[i].Row);
                }
            }
            for (int i = 0; i < dragOrigins.Count; i++)
            {
                DragOrigin origin = dragOrigins[i];
                if (origin.Item == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(origin.Item.Event);
                if (placement == null)
                {
                    continue;
                }
                // **下界 0，上界放宽到「最后一行 + 末尾预留行」。**
                //
                // 原来夹在 `maxRow`（当前最靠下的那块），于是只有两行时往第三行
                // 拖不动 —— 手感上就是"最多拖到现有层数"。末尾本来就预留了
                // `ExtraRowsBelow` 行空白（内容高度也按它算），块落进去既看得见
                // 也滚得回来。
                int upperRow = maxRow + ExtraRowsBelow;
                int row = Mathf.Clamp(origin.Row + deltaRows, 0, upperRow);
                if (placement.Row != row)
                {
                    placement.Row = row;
                    // **行号是工程数据。** 不置这个位，Ctrl+S 不会写、关工作台
                    // 也不会提示保存 —— 重开谱面时位置就"自己没了"。
                    projectDirty = true;
                }
            }
        }


        /// <summary>
        /// 这个块按它**当前的行号和时间**，会不会跟别的块撞上。
        ///
        /// 判据和画的时候一致：**同一行 + 画出来的像素区间相交**。不能拿"名义
        /// 时长"比 —— 块有最小宽度（`BlockMinWidth`），两个点事件时间上并不重叠、
        /// 画出来却是叠着的。
        ///
        /// 拖动中拿它做「这一下能不能放下」的判据，也用来决定要不要描红。
        /// 只查这一块（不两两比），代价 O(块数)。
        /// </summary>
        internal bool BlockOverlapsOthers(LevelEvent target)
        {
            BlockPlacement self = FindPlacementForEvent(target);
            if (self == null || self.Item == null)
            {
                return false;
            }
            float speed = Mathf.Max(1f, pixelsPerSecond);
            float selfLeft = self.Time * speed;
            float selfWidth = TimelineBlockGeometry.DrawnWidth(self.Item.Duration, speed);
            float selfRight = selfLeft + selfWidth;

            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement other = blockPlacements[i];
                if (other == self || other == null || other.Item == null
                    || other.Row != self.Row)
                {
                    continue;
                }
                // **折叠模块里那些"不画"的块不算占位。**
                //
                // 它们在数据上还占着一行，但屏幕上根本看不见 —— 拿它们判重叠，
                // 用户会把块拖到一片看着空空的区域里，红框一路亮着、松手就作废
                // （用户说的"幽灵格导致红框拖不了"）。看不见的东西不该挡路。
                if (IsBlockHiddenByCollapsedModule(other.Item))
                {
                    continue;
                }
                float otherLeft = other.Time * speed;
                float otherWidth = TimelineBlockGeometry.DrawnWidth(
                    other.Item.Duration, speed);
                float otherRight = otherLeft + otherWidth;
                if (TimelineRowLayout.Overlaps(selfLeft, selfRight, otherLeft, otherRight))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 松手前检查：这批块里只要有一块和别的块叠着，就整批**作废**并返回 true。
        ///
        /// 为什么要作废而不是放任：块的**最小宽度**让两个时间上并不重叠的事件
        /// 画出来也会叠；叠在一起之后用户既看不出谁压着谁，撤销也会像"跳错地方"。
        ///
        /// **必须在记录行号撤销之前调** —— 退回之后每块的行号都等于起点行，
        /// 那一步自然会认为"一个都没动"、不记撤销。
        /// </summary>
        internal bool RevertDragIfOverlapping()
        {
            return RevertDragIfOverlapping(dragOrigins);
        }

        /// <summary>
        /// 同上，但按传进来的名单判 —— **拖模块要用这个**：那一批块存在
        /// `moduleDragOrigins` 里，不是 `dragOrigins`。
        /// </summary>
        private bool RevertDragIfOverlapping(List<DragOrigin> origins)
        {
            if (origins == null)
            {
                return false;
            }
            bool overlapping = false;
            for (int i = 0; i < origins.Count; i++)
            {
                DragOrigin origin = origins[i];
                if (origin.Item == null || origin.Item.Event == null)
                {
                    continue;
                }
                if (BlockOverlapsOthers(origin.Item.Event))
                {
                    overlapping = true;
                    break;
                }
            }
            if (!overlapping)
            {
                return false;
            }

            for (int i = 0; i < origins.Count; i++)
            {
                DragOrigin origin = origins[i];
                if (origin.Item == null || origin.Item.Event == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(origin.Item.Event);
                if (placement != null)
                {
                    placement.Row = origin.Row;
                    // 横向要退在 `placement.Time` 上：拖动中的预览就写在那儿，
                    // 而 `EndBlockDrag` 也是读它去提交的 —— 退错字段等于没退。
                    placement.Time = origin.Start;
                    placement.PreviewDuration = float.NaN;
                }
                origin.Item.StartTime = origin.Start;
                origin.Item.Duration = origin.StartDuration;
            }

            // 起点表清掉：横纵都不再提交。
            origins.Clear();
            // 行号已退回原值，得让 `CollectBlocks` 重跑（它只看指纹与脏版本）。
            blocksDirtyVersion++;
            return true;
        }

        /// <summary>某个事件当前在第几行；找不到这个块返回 -1。</summary>
        internal int BlockRowOf(LevelEvent target)
        {
            BlockPlacement placement = FindPlacementForEvent(target);
            return placement == null ? -1 : placement.Row;
        }

        /// <summary>
        /// 直接把一批块放回指定行（撤销 / 重做用）。
        ///
        /// **不做让位。** 撤销要复原的是"当时那一份布局"，逐块做插入让位
        /// 会把其它块再推一遍，结果和撤销前的样子对不上。
        /// </summary>
        internal void ApplyBlockRows(LevelEvent[] targets, int[] rows)
        {
            if (targets == null || rows == null)
            {
                return;
            }
            for (int i = 0; i < targets.Length && i < rows.Length; i++)
            {
                BlockPlacement placement = FindPlacementForEvent(targets[i]);
                if (placement != null)
                {
                    int row = Mathf.Max(0, rows[i]);
                    if (placement.Row != row)
                    {
                        placement.Row = row;
                        projectDirty = true;
                    }
                }
            }
            // 行号变了就得让 `CollectBlocks` 重跑一遍（见字段声明处的说明）。
            //
            // **走 `MarkBlocksDirty()` 而不是直接 `blocksDirtyVersion++`**：
            // 撤销 / 重做也是"行号变了"，要顺带把内存里的事件顺序同步回来
            // （用户 2026-12-06 定的：撤销后也重排一次）。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 拖动结束时把"行号怎么变的"记进撤销栈。
        ///
        /// **记的是整张行表**（拖动开始时的快照 vs 现在的值），不是只记本组：
        /// 整组插入会让其它块顺势上/下移一行，只把自己的行号记回去的话，
        /// 撤销后那些被让位的块会留下空档，布局和拖动前对不上。
        ///
        /// 只有真的变了才记 —— 纯横向拖动不该多出一条撤销记录。
        /// </summary>
        private void RecordRowMoveIfChanged()
        {
            if (dragOrigins.Count == 0)
            {
                return;
            }
            // **按事件记，不按下标记。** 拖动期间位置表可能被重绑（`RefreshData`），
            // 下标和快照对不上就会把行号记到别的块头上 —— 撤销之后位置自然不对。
            // 只记本组：现在纵向移动只改这一组的行号，别人的一行都没动。
            List<LevelEvent> targets = new List<LevelEvent>(dragOrigins.Count);
            List<int> fromRows = new List<int>(dragOrigins.Count);
            List<int> toRows = new List<int>(dragOrigins.Count);
            for (int i = 0; i < dragOrigins.Count; i++)
            {
                TimelineItem item = dragOrigins[i].Item;
                if (item == null || item.Event == null)
                {
                    continue;
                }
                int now = BlockRowOf(item.Event);
                if (now < 0 || now == dragOrigins[i].Row)
                {
                    continue;
                }
                targets.Add(item.Event);
                fromRows.Add(dragOrigins[i].Row);
                toRows.Add(now);
            }
            if (targets.Count == 0)
            {
                return;
            }
            EditorCommandHistory.RecordBlockRows(ApplyBlockRows,
                targets.ToArray(), fromRows.ToArray(), toRows.ToArray());
        }

        /// <summary>把整张行表恢复到快照（取消拖动时用）。</summary>
        private void RestoreRowSnapshot()
        {
            if (dragRowSnapshot == null || dragRowSnapshot.Length != blockPlacements.Count)
            {
                return;
            }
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                if (blockPlacements[i] != null)
                {
                    blockPlacements[i].Row = Mathf.Max(0, dragRowSnapshot[i]);
                }
            }
            // 整张行表换回快照了，`CollectBlocks` 必须重跑。
            blocksDirtyVersion++;
        }

        private DragOrigin CaptureDragOrigin(TimelineItem item)
        {
            // 纵向的起点从位置表读 —— 它是"最终摆在哪"的事实来源，
            // 和横向的 `Start` 一样，都属于拖动要还原的那一份。
            int row = 0;
            BlockPlacement placement = item == null ? null : FindPlacementForEvent(item.Event);
            if (placement != null)
            {
                row = placement.Row;
            }
            return new DragOrigin
            {
                Item = item,
                Row = row,
                // **起点要现算，不能抄 `item.StartTime`。**
                //
                // `StartTime` 是上次重新分析谱面时的快照，而块**画出来**的位置
                // 是每帧现算的（见 `CollectBlocks` 那条注释）—— 两者会差一截，
                // 于是拖动时那条标原位的竖线画在过期位置、看着像"跑到别处"。
                // 这里必须和画的时候用同一个来源。
                Start = GetEventStartTime(scnEditor.instance, item.Event),
                StartDuration = item.Duration,
                // 和原来的单例字段 blockDragOriginalDuration 取的是同一个东西：
                // **事件数据里的拍数**，撤销要还原的就是它。
                DataDuration = GetEnabledFloat(item.Event, "duration"),
                Floor = item.FloorId,
                AngleOffset = GetEnabledFloat(item.Event, "angleOffset"),
                HadDuration = CanResizeItem(item)
            };
        }

        private TimelineItem FindItemForEvent(LevelEvent target)
        {
            if (target == null)
            {
                return null;
            }

            // 快路径：索引命中就是一次字典查找。`UpdateBlocks` 每帧每个可见块都
            // 要调这里，固定播放头下几百块 × 几千事件，线性扫是每帧几十万次比较
            // （见 `itemByEvent` 的说明）。
            TimelineItem indexed;
            if (itemByEvent.TryGetValue(target, out indexed))
            {
                return indexed;
            }

            // 兜底：索引里没有（理论上不该发生）就退回线性扫描，
            // 保证「查得到就是查得到」，不会因为漏登记把块画错。
            for (int r = 0; r < layoutRows.Count; r++)
            {
                List<RowInterval> intervals = layoutRows[r];
                for (int i = 0; i < intervals.Count; i++)
                {
                    TimelineItem candidate = intervals[i].Item;
                    if (candidate != null && ReferenceEquals(candidate.Event, target))
                    {
                        return candidate;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// 拖动中的块描红：和别人的像素区间叠上了，松手会作废。
        ///
        /// 画布（UiToolkitTimelineCanvas）只认一个描边色，所以「选中白边」
        /// 和「重叠红边」要靠 OutlineColorFor 先把优先级合成一个颜色再传下去。
        /// </summary>
        private static readonly Color DragOverlapColor = new Color(0.92f, 0.26f, 0.28f, 1f);

        /// <summary>这次拖动涉及的块（描边和重叠判定要按它认人）。</summary>
        private readonly HashSet<LevelEvent> dragMembers = new HashSet<LevelEvent>();

        /// <summary>这次拖动是不是在拉边缘（拉边缘不挪行）。</summary>
        private bool blockDragResizing;
        /// <summary>拖动中当前落到的行号；-1 = 还没算过。</summary>
        private int blockDragRow = -1;

        // ── 拖动吸附锚点 ────────────────────────────────────────────────
        //
        // 光吸格线不够用：事件时间不一定落在格上（`angleOffset` 写的、或者
        // 变速推偏的），想把这个块的结尾贴到另一个块的开头，只有把**别的块的
        // 起止时刻**也当锚点才吸得住。
        //
        // 表在**拖动开始那一刻**建一次，之后整场拖动都用它：拖动期间块的时间
        // 在变（预览值），每帧重建等于让锚点跟着自己跑，块会追着自己吸、甩不掉。
        // 所以建表时排除**这次拖动带的所有块**（`dragMembers`）。
        //
        // **锚点没有独立的触发半径**，和格线用同一把尺子比距离（见
        // `TrySnapToAnchor`）。早先这里是「屏幕 10 像素」的硬窗口，快速拖动
        // 一帧就跳过去了，拖到别的块头上要来回瞄准好几次才吸得上。
        private float[] snapAnchorTimes = new float[0];
        private int snapAnchorCount;
        /// <summary>本帧吸中的锚点时刻；NaN = 没吸中（画竖线要用它）。</summary>
        private float snapAnchorHit = float.NaN;
        /// <summary>
        /// 拖动中钉在「原位置」的那条竖线。</summary>
        ///
        /// 横向是按格吸附的，拖动时块和鼠标会一段一段错开，光看块本身分不清
        /// 离原处多远了；这条线就是那个原点，拖回它附近会吸回去。松手即隐藏。
        ///
        /// **两根线（原位 + 吸中锚点）都画在 UI Toolkit 画布的 `SnapGuide` 层上**，
        /// 不再用 uGUI 的 Image：uGUI 画布的 sortingOrder 是 30000，UI Toolkit 宿主是
        /// 30001，挂在 uGUI 上的线会被 70% 不透明的块整根盖住（搭建时实测的层序）。
        /// 颜色也搬到了画布那侧，和绘制代码放在一起。
        /// </summary>

        /// <summary>
        /// 建拖动用的锚点表：**所有块的起点、以及有时长那些块的终点**。
        ///
        /// `exclude` 是这次拖动带走的块 —— 不排除的话它们自己就是锚点，
        /// 拖起来会原地打转（每帧吸到自己上一帧的位置）。
        /// </summary>
        private void BuildSnapAnchors(HashSet<LevelEvent> exclude)
        {
            EnsureBlockPlacements();

            int capacity = Mathf.Max(16, blockPlacements.Count * 2);
            if (snapAnchorTimes.Length < capacity)
            {
                snapAnchorTimes = new float[capacity];
            }

            int count = 0;
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                BlockPlacement placement = blockPlacements[i];
                if (placement == null || placement.Item == null)
                {
                    continue;
                }
                if (exclude != null && placement.Item.Event != null
                    && exclude.Contains(placement.Item.Event))
                {
                    continue;
                }

                count = PushSnapAnchor(placement.Time, count);

                // 终点也是锚点 —— 「把结尾对到别人开头」是最常用的一种对齐。
                // 只有有时长的块才有终点；零时长的块终点就是起点，重复了没意义。
                float duration = float.IsNaN(placement.PreviewDuration)
                    ? placement.Item.Duration : placement.PreviewDuration;
                if (duration > 0.0001f)
                {
                    count = PushSnapAnchor(placement.Time + duration, count);
                }
            }

            snapAnchorCount = count;
            if (count > 1)
            {
                // 二分要求有序。**必须真排序** —— 块是按行排的，时间并不单调。
                Array.Sort(snapAnchorTimes, 0, count);
            }
            snapAnchorHit = float.NaN;
        }

        private int PushSnapAnchor(float time, int count)
        {
            if (float.IsNaN(time) || float.IsInfinity(time) || time < 0f)
            {
                return count;
            }
            if (count >= snapAnchorTimes.Length)
            {
                return count;
            }
            snapAnchorTimes[count] = time;
            return count + 1;
        }

        /// <summary>
        /// 找离 `time` 最近的块起止点，命中时把时刻写进 `snapAnchorHit`（画竖线用）。
        ///
        /// **这里不设半径，也不判「该不该吸」** —— 它只回答「最近的锚点在哪」。
        /// 吸不吸由调用方拿它和格线比距离决定（见 `SnapBlockMoveToAnchors` /
        /// `SnapResizeEdgeToAnchors`）。早先是「屏幕 10 像素内才吸」，快速拖动
        /// 一帧跨过去就跳空，拖到别的块头上得来回瞄准好几次 —— 那是用户实测
        /// 的毛病，不要退回去。
        /// </summary>
        private bool TrySnapToAnchor(float time, out float snapped)
        {
            snapped = time;
            snapAnchorHit = float.NaN;
            if (!SnapDragEnabled || snapAnchorCount <= 0)
            {
                return false;
            }

            float hit;
            if (!TimelineSnapping.TryNearestAnchor(time, snapAnchorTimes, snapAnchorCount,
                out hit))
            {
                return false;
            }

            snapped = Mathf.Max(0f, hit);
            snapAnchorHit = snapped;
            return true;
        }

        private void ClearSnapAnchors()
        {
            snapAnchorCount = 0;
            snapAnchorHit = float.NaN;
            // **这里要直接通知画布把线灭掉。** 松手之后 `UpdateBlocks` 可能因为
            // 视图快照没变而早退，这一帧就轮不到 `UpdateDragGuides` —— 竖线会
            // 一直挂在屏幕上，看着像「吸附住了没松开」。
            if (toolkitCanvas != null)
            {
                toolkitCanvas.SetDragGuides(0f, false, 0f, false, EffectiveRulerHeight, 1f);
            }
        }

        /// <summary>
        /// 移动一个块落哪儿：**锚点和格线比距离，谁近用谁。**
        ///
        /// 三个候选（都换算成「块起点应该在哪」）：
        ///   · 起点贴最近的块起止点
        ///   · 终点贴最近的块起止点（整块平移过去，补「接着别人结尾」那种操作）
        ///   · 起点贴最近的格线
        ///
        /// **不再有「锚点窗口内才吸、否则吸格线」的两级结构。** 早先锚点带
        /// 10 像素硬窗口，而格线是无条件吸最近一条 —— 于是格线总赢，拖到别的
        /// 块头上要来回瞄准好几次才吸得上。现在两边都无条件吸最近，纯比距离：
        /// 手感一致，不用瞄准。
        ///
        /// 只有一格、没有别的块时，第二个候选和第一个是同一个点（锚点=格线），
        /// 谁赢都一样。
        /// </summary>
        private float SnapBlockMoveTime(float start, float duration)
        {
            float plainStart = SnapBlockTime(start);
            if (!SnapDragEnabled || snapAnchorCount <= 0)
            {
                return plainStart;
            }

            // 离「原始位置」最近的候选；距离统一按「块起点被推了多少」算，
            // 终点对齐时那块起点也是被推了同样多。
            float bestStart = plainStart;
            float bestHit = float.NaN;
            float bestDelta = Mathf.Abs(plainStart - start);

            float snapped;
            if (TrySnapToAnchor(start, out snapped))
            {
                float delta = Mathf.Abs(snapped - start);
                if (delta < bestDelta)
                {
                    bestStart = snapped;
                    bestHit = snapped;
                    bestDelta = delta;
                }
            }

            if (duration > 0.0001f)
            {
                // 终点贴上锚点 = 整块平移「锚点 - 原终点」那么多。
                float endTarget = start + duration;
                if (TrySnapToAnchor(endTarget, out snapped))
                {
                    float delta = Mathf.Abs(snapped - endTarget);
                    if (delta < bestDelta)
                    {
                        bestStart = Mathf.Max(0f, snapped - duration);
                        bestHit = snapped;
                        bestDelta = delta;
                    }
                }
            }

            // TrySnapToAnchor 会顺手写 snapAnchorHit，上面几次调用互相覆盖，
            // 所以这里统一按最终选中的那个重写一遍（选格线时清掉）。
            snapAnchorHit = bestHit;
            return bestStart;
        }

        /// <summary>
        /// 拉边缘落哪儿：**锚点和格线比距离，谁近用谁。**
        ///
        /// 和 `SnapBlockMoveTime` 同一条规矩（见那边的注释）。拉边缘只有一个
        /// 候选点，所以就是「锚点近吸锚点，格线近吸格线」，永远给得出值 ——
        /// 不再用 NaN 当哨兵。
        /// </summary>
        private float SnapEdgeTime(float time)
        {
            float plain = SnapBlockTime(time);
            if (!SnapDragEnabled || snapAnchorCount <= 0)
            {
                return plain;
            }

            float snapped;
            if (!TrySnapToAnchor(time, out snapped))
            {
                return plain;
            }

            if (TimelineSnapping.AnchorPreferred(time, snapped, plain))
            {
                return snapped;
            }
            // 格线赢：竖线不能再亮着，否则等于画了条假的吸附线。
            snapAnchorHit = float.NaN;
            return plain;
        }

        /// <summary>
        /// 拖动开始时的**整张行表**（按 `blockPlacements` 下标）。撤销和取消都靠它
        /// 精确复原：整组插入会让其它块跟着上下移，只记本组不够。
        /// </summary>
        private int[] dragRowSnapshot;

        // 拖动开始时的原始值，松手时用来做「有没有真的改动」的判断
        // 和撤销的 old 值。
        private int blockDragOriginalFloor;
        private float blockDragOriginalAngleOffset;
        private float blockDragOriginalDuration;
        private bool blockDragHadDuration;

        /// <summary>没有时长的事件不给拉长：它只有一个时间点，没有长度可改。</summary>
        private bool CanResizeItem(TimelineItem item)
        {
            if (item == null || item.Event == null || item.Event.info == null)
            {
                return false;
            }

            // 事件必须声明了 duration 这个属性。往未声明的键上写值，
            // 游戏的解析器可能直接忽略，用户会看到「拖了但没反应」。
            Dictionary<string, ADOFAI.PropertyInfo> properties = item.Event.info.propertiesInfo;
            return properties != null && properties.ContainsKey("duration");
        }

        /// <summary>拉边缘时抓的是左边缘吗 —— 整批跟随者的起点要不要一起平移。</summary>
        private bool blockDragResizeFromLeft;

        /// <summary>块的左右边缘各留多宽算"抓边"（改时长）。</summary>
        private const float BlockEdgeZone = 6f;

        /// <summary>块身上横拖不到这个距离就不算拖动，只当一次点击。</summary>
        private const float BlockDragThreshold = 3f;

        // ── 块按压 ────────────────────────────────────────────────────────
        //
        // 删掉 uGUI marker 之后，块身上不再有 Button / TimelineBlockDrag，
        // 所有指针事件直接落到视图自己身上。于是"按下 → 起拖 → 松手"
        // 这三步必须由视图自己记住：
        //
        //   · `pressedBlockItem` 是这次按下命中的块，松手时如果没拖成，
        //     就把它当成一次点击（这正是原来 `Button.onClick` 干的事）；
        //   · 按下那一刻**不改选中**。原来的 click 只在"按下和抬起都没离开
        //     这个块"时才触发，拖块从来不动选中 —— 多选状态下拖其中一个，
        //     整批跟着走靠的就是选中没被清掉。所以选中要等到松手才做。
        //   · `pressedBlockRect` 是按下那一刻的块矩形，用来判左右边缘。
        private TimelineItem pressedBlockItem;
        private Vector2 pressedBlockPoint;
        private TimelineBlockRect pressedBlockRect;

        // ── 块拖动的方式 ──────────────────────────────────────────────────
        //
        // 原来这是 `TimelineBlockDrag.Mode` 私有枚举，跟着交互类一起删。
        // 枚举搬进视图没必要，三个常量足够，也省得再引一层类型。
        private const int BlockDragNone = 0;
        private const int BlockDragMove = 1;
        private const int BlockDragResizeLeft = 2;
        private const int BlockDragResizeRight = 3;

        private int blockDragMode = BlockDragNone;
        /// <summary>起拖那一刻的时间 / 时长，拖动换算全以它为基准。</summary>
        private float blockDragStartTime;
        private float blockDragStartDuration;

        /// <summary>
        /// 拖块期间贴边自动横滚累计的**时间位移（秒）**。
        ///
        /// 拖动期间横向滚动被禁掉（见 `ScrollBy`：横向会改坐标基准，让鼠标
        /// 下的块跳），而块时间本来只认「指针位移 ÷ 每秒像素」，于是块只能
        /// 在被拖到的那个视口里移动 —— 谱面末尾挂着几十秒到几万秒的结算特效
        /// 时，块永远拖不过去（用户实测：「只能拖一部分，有边界」、
        /// 「拖到 411.43 偏移就拖不动了」）。
        ///
        /// 贴边横滚时视图平移了 Δ 秒，块就该跟着走 Δ 秒，记在这里；
        /// `ApplyBlockDragTimeFromPointer` 把它加进 `deltaTime`。
        /// </summary>
        private float blockDragTimeShift;

        private void BeginBlockDrag(TimelineItem item, bool resizing, bool fromLeft = false)
        {
            if (item == null || item.Event == null)
            {
                return;
            }

            // 拖块也取锁。这是最容易和别人撞上的操作——两个人拖同一个块，
            // 谁先松手谁说了算，另一个人的努力白费，而且双方都不知道。

            blockDragActive = true;
            // 拖动开始：块从这一刻起要跟着光标走，置脏让本帧就重绑一次
            // （之后拖动期间 `BlocksViewUnchanged` 里那条"拖动中永早退"会接管）。
            MarkBlocksDirty();
            blockDragItem = item;
            // 拉长/缩短不参与纵向挪行（见 UpdateBlockDragPointer）。
            blockDragResizing = resizing;
            blockDragResizeFromLeft = resizing && fromLeft;
            blockDragRow = -1;
            blockDragTimeShift = 0f;
            EnsureBlockPlacements();
            dragRowSnapshot = new int[blockPlacements.Count];
            for (int i = 0; i < blockPlacements.Count; i++)
            {
                dragRowSnapshot[i] = blockPlacements[i] == null ? 0 : blockPlacements[i].Row;
            }
            blockDragOriginalFloor = item.FloorId;
            blockDragOriginalAngleOffset = GetEnabledFloat(item.Event, "angleOffset");
            blockDragOriginalDuration = GetEnabledFloat(item.Event, "duration");
            blockDragHadDuration = CanResizeItem(item);

            // 多选一起拖的名单。
            //
            // **移动和改时长都组队**，但规则不同：
            //   · 移动：整批按同一个时间位移走（见 PreviewBlockDrag）。
            //   · 改时长：整批按同一个**时长增量**变，各自保住自己的原长度；
            //     拖左边缘时起点也一起平移（用户要的"时长 + 负偏移"）。
            //
            // 被拖的那个必须**在选中里**才组队 —— 否则拖一个没被选中的块
            // 会把旁边选中的一批也带走。
            //
            // 改时长时只带**自己有时长可改**的块：没有 `duration` 属性的块
            // 跟着变会写进一个数据里不存在的键。
            diagClampLogged = 0;
            dragOrigins.Clear();
            dragOrigins.Add(CaptureDragOrigin(item));
            if (multiSelection.Count > 1 && multiSelection.Contains(item.Event))
            {
                foreach (LevelEvent selected in multiSelection)
                {
                    if (selected == null || ReferenceEquals(selected, item.Event))
                    {
                        continue;
                    }

                    TimelineItem other = FindItemForEvent(selected);
                    if (other == null)
                    {
                        continue;
                    }
                    if (resizing && !CanResizeItem(other))
                    {
                        continue;
                    }
                    dragOrigins.Add(CaptureDragOrigin(other));
                }
            }

            // 描边和重叠判定按这份名单认人。
            dragMembers.Clear();
            for (int i = 0; i < dragOrigins.Count; i++)
            {
                TimelineItem member = dragOrigins[i].Item;
                if (member != null && member.Event != null)
                {
                    dragMembers.Add(member.Event);
                }
            }

            // 锚点表在**这一刻**建一次，整场拖动不再重建。
            //
            // 不能每帧重建：拖动中块的时间一直在变（预览值），重建等于让锚点
            // 跟着自己跑 —— 手一松它就跑了，永远吸不住。
            BuildSnapAnchors(dragMembers);

            // 拖动期间必须让 RefreshData 站住：它会重建 TimelineItem，
            // 而重建之后手上这个引用就指着孤儿了。
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] begin " + item.Name
                    + " mode=" + (resizing ? "resize" : "move")
                    + " floor=" + item.FloorId
                    + " start=" + item.StartTime.ToString("0.000")
                    + " dur=" + item.Duration.ToString("0.000"));
            }
        }

        /// <summary>
        /// 拖动中的视觉预览。只改内存里的 TimelineItem，不碰谱面数据。
        /// </summary>
        private void PreviewBlockDrag(TimelineItem item, float startTime, float duration)
        {
            if (item == null)
            {
                return;
            }

            float newStart = Mathf.Max(0f, startTime);
            float newDuration = Mathf.Max(0f, duration);

            item.StartTime = newStart;
            item.Duration = newDuration;

            // **同时写进位置表。**
            //
            // 画布摆块读的是 `placement.Time`，不是 `item.StartTime`；而拖动期间
            // `CollectBlocks` 又会让位置表“听位置表自己的”（见 `liveTimeBase`）。
            // 只改 item 的话，位置表里还是拖动前那一份 —— 表现就是**块不跟手，
            // 松手提交之后才落到新位置**。
            BlockPlacement preview = FindPlacementForEvent(item.Event);
            if (preview != null)
            {
                preview.Time = newStart;
                preview.PreviewDuration = newDuration;
            }

            // **改时长：整批按同一个增量变。**
            //
            // 各块**保住自己的原长度**，一起变长或变短同样的秒数 ——
            // 组内的相对结构不变，这是用户选定的语义。
            //
            // 拖左边缘时起点也一起平移（时长反向变），也就是"右边钉住"：
            // 被拖那块往左拉 0.5 秒，其余每一块的起点也往左 0.5 秒、
            // 时长跟着加 0.5 秒。
            if (blockDragResizing && dragOrigins.Count > 1
                && ReferenceEquals(dragOrigins[0].Item, item))
            {
                float deltaDuration = newDuration - dragOrigins[0].StartDuration;
                float deltaStart = newStart - dragOrigins[0].Start;
                for (int i = 1; i < dragOrigins.Count; i++)
                {
                    DragOrigin origin = dragOrigins[i];
                    if (origin.Item == null)
                    {
                        continue;
                    }

                    float followerStart = blockDragResizeFromLeft
                        ? origin.Start + deltaStart
                        : origin.Start;
                    float followerDuration = origin.StartDuration
                        + (blockDragResizeFromLeft ? -deltaStart : deltaDuration);

                    origin.Item.StartTime = Mathf.Max(0f, followerStart);
                    origin.Item.Duration = Mathf.Max(0f, followerDuration);

                    BlockPlacement followerPlacement = FindPlacementForEvent(origin.Item.Event);
                    if (followerPlacement != null)
                    {
                        followerPlacement.Time = origin.Item.StartTime;
                        followerPlacement.PreviewDuration = origin.Item.Duration;
                    }
                }
            }

            // **整批跟着走**，位移以被拖的那个（dragOrigins[0]）为准。
            //
            // 只在拖动中改时间、不动 layoutRows，所以整批留在原来的行里 ——
            // 松手才重排（否则块会在手指底下跳行）。
            if (!blockDragResizing && dragOrigins.Count > 1
                && ReferenceEquals(dragOrigins[0].Item, item))
            {
                // **跟随者：时间同步，但只改 angleOffset、不动 floor。**
                //
                // 两条要求要同时成立：
                //   · 整组在**时间**上同步（各移同样的秒数）。只按"格"移的话，
                //     一格的长度可能远大于这次的位移 —— 实测被拖的移了 0.48 秒，
                //     跟随者却跳了整整一格 1.92 秒（因为被拖那个正好停在
                //     格边界上，0.48 秒就让它跨了一格）。整组当场散开。
                //   · 每项**留在原来那一格**。跨格重新锚定会把作者写的偏移
                //     改写成另一个数字（实测 532° 变成 82°）。
                //
                // 兼顾的办法：位移全部折算进 `angleOffset`，允许它超出 360
                // （`532` 这种值本来就在谱面里存在）。于是时间步调一致、
                // 格归属不变。
                // **整组按同一个"吸附后的位移"走。**
                //
                // 关键是这个位移来自**被拖那个吸附之后**的位置，跟随者不再各自
                // 吸附。各自吸附会把它们**各自的格内偏移抹平** —— 一个偏移很大的
                // 项会被直接吸到最近的格边界上、落到第 0 格（实测就是这个）。
                //
                // 这也正是"组拖"的常规做法：**抓手吸附到格，其余保持相对位置**。
                // 于是既吸上了格，作者写的偏移又一个字不动。
                float delta = newStart - dragOrigins[0].Start;
                for (int i = 1; i < dragOrigins.Count; i++)
                {
                    DragOrigin origin = dragOrigins[i];
                    if (origin.Item == null)
                    {
                        continue;
                    }

                    float wanted = origin.Start + delta;

                    // 诊断：跟随者越界。拖到左边缘时 delta 固定、各自被钳到 0
                    // （组内间距丢失），拖到右边缘时被推出谱面末尾（滑出视口、
                    // CollectBlocks 里 continue 掉，不再跟随）。
                    if (Main.Settings != null && Main.Settings.VerboseDiagnostics
                        && diagClampLogged < 8)
                    {
                        float lastFloor = -1f;
                        scnEditor diagnosticEditor = scnEditor.instance;
                        if (diagnosticEditor != null && diagnosticEditor.floors != null
                            && diagnosticEditor.floors.Count > 0)
                        {
                            lastFloor = Convert.ToSingle(
                                diagnosticEditor.floors[diagnosticEditor.floors.Count - 1].entryTime);
                        }
                        if (wanted < 0f || (lastFloor >= 0f && wanted > lastFloor))
                        {
                            diagClampLogged++;
                            Main.Logger.Log("[TimelineDrag] 跟随者越界 " + origin.Item.Name
                                + " start=" + origin.Start.ToString("0.000")
                                + " delta=" + delta.ToString("0.000")
                                + " wanted=" + wanted.ToString("0.000")
                                + " 允许区间=[0," + lastFloor.ToString("0.000") + "]"
                                + " members=" + dragOrigins.Count);
                        }
                    }

                    origin.Item.StartTime = Mathf.Max(0f, wanted);
                    // 跟随者也一样：位置表不跟着改，整组就只有被拖那个在动。
                    BlockPlacement followerPlacement = FindPlacementForEvent(origin.Item.Event);
                    if (followerPlacement != null)
                    {
                        followerPlacement.Time = origin.Item.StartTime;
                    }
                }
            }

            // 松手前块要跟着光标动，靠 `BlocksViewUnchanged` 的「拖动中永不早退」
            // 每帧重绑；这里不碰 layoutRows，所以它留在原来的行里。
            UpdateSummary();
        }

        /// <summary>
        /// 松手：把拖动结果转换成一次真实编辑并提交。
        /// </summary>
        private void EndBlockDrag(float originalStart, float originalDuration)
        {
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] EndBlockDrag active=" + blockDragActive
                    + " members=" + dragOrigins.Count);
            }
            if (!blockDragActive)
            {
                return;
            }
            blockDragActive = false;
            // 手动拖过块（含 Shift 单块微调）= 明确的行号意图，
            // 重置排版留下的"锁"作废，别再拿旧行号去覆盖。
            pendingFixedModuleRows = null;
            // 拖动结束：松手后块要落回提交/还原后的位置，立即重绑。
            // 放在这个赋值之后就置脏，下面的几条提前 return 也都被覆盖到。
            MarkBlocksDirty();
            // **被拖的那个块要在下面清零之前先抓下来。** 原先这里一直是
            // `marker.Item`，而 marker 在删掉 uGUI 后端之后已经不存在了；
            // `blockDragItem` 就是同一份东西，但下一条语句会把它置 null，
            // 所以顺序不能动。
            TimelineItem item = blockDragItem;
            // 提交要不要写时长，取决于这一下是移动还是拉边缘 ——
            // 下面几行会把它清掉，所以先留一份。
            bool wasResizing = blockDragResizing;
            blockDragItem = null;
            dragPointerValid = false;
            blockDragResizing = false;
            blockDragResizeFromLeft = false;
            blockDragRow = -1;

            // **叠上了就整批作废**（描红已经提示过）。放在记录行号撤销之前 ——
            // 退回之后行号等于起点行，那一步自然会认为"一个都没动"。
            if (RevertDragIfOverlapping())
            {
                dragRowSnapshot = null;
                dragMembers.Clear();
                return;
            }

            scnEditor editor = scnEditor.instance;
            if (item == null || item.Event == null || editor == null
                || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            // 整批的**最终**时间先抓下来 —— 下面会把 item 全部还原成原值，
            // 而 CommitBlockDrag 要用真实的 old 值判断"有没有真的改动"。
            List<float> finalStarts = new List<float>(dragOrigins.Count);
            List<float> finalDurations = new List<float>(dragOrigins.Count);
            for (int i = 0; i < dragOrigins.Count; i++)
            {
                TimelineItem target = dragOrigins[i].Item;
                finalStarts.Add(target == null ? 0f : target.StartTime);
                finalDurations.Add(target == null ? 0f : target.Duration);
            }

            float finalStart = dragOrigins.Count > 0 ? finalStarts[0] : originalStart;

            // 被拖的那个的**最终秒数**（拉长/缩短改的就是它），必须在还原之前抓。
            float finalDuration = dragOrigins.Count > 0 && dragOrigins[0].HadDuration
                ? Mathf.Max(0f, item.Duration)
                : (dragOrigins.Count > 0 ? dragOrigins[0].StartDuration : originalDuration);

            for (int i = 0; i < dragOrigins.Count; i++)
            {
                TimelineItem target = dragOrigins[i].Item;
                if (target != null)
                {
                    target.StartTime = dragOrigins[i].Start;
                    target.Duration = dragOrigins[i].StartDuration;
                }
            }

            // 整批记成**一条**撤销记录 —— 见 EditorCommandHistory.BeginBatch。
            // 放 try/finally 里：中途抛异常会让攒下的命令永远不入栈，
            // 那样东西改了却撤不回来。
            EditorCommandHistory.BeginBatch(
                "拖动 " + Mathf.Max(1, dragOrigins.Count) + " 个事件");
            try
            {
                if (dragOrigins.Count > 0)
                {
                    // 被拖的那个排在最前，它带着时长的变化。
                    // **鼠标拖动一律钉死 floor、只改偏移**（keepFloor: true）——
                    // 吸附、抓原值、写回撤销全走同一套 `CaptureDragOrigin` / `CommitBlockDrag`。
                    CommitBlockDrag(editor, item, finalStart, finalDuration,
                        dragOrigins[0].Floor, dragOrigins[0].AngleOffset,
                        dragOrigins[0].DataDuration, dragOrigins[0].HadDuration,
                        keepFloor: true);

                    // 跟随者：和整批同一个**时间**位移，但只改 `angleOffset`、
                    // 不动 `floor`。见 CommitFollowerDrag。
                    for (int i = 1; i < dragOrigins.Count; i++)
                    {
                        // **每项用它自己的最终时间算位移**，不用被拖那个的 ——
                        // 吸附之后各自对到了不同的格边界，位移不再相同。
                        // 用被拖那个的位移，写进数据的值会和画面上看到的位置对不上。
                        float followDelta = finalStarts[i] - dragOrigins[i].Start;

                        if (wasResizing)
                        {
                            // 拉边缘：除了时间，时长也要跟着变，
                            // 而且按**它自己那一格**的 bpm 换算。
                            CommitFollowerResize(editor, dragOrigins[i], followDelta,
                                finalDurations[i]);
                        }
                        else
                        {
                            CommitFollowerDrag(editor, dragOrigins[i], followDelta);
                        }
                    }
                }
                else
                {
                    CommitBlockDrag(editor, item, finalStart, finalDuration,
                        blockDragOriginalFloor, blockDragOriginalAngleOffset,
                        blockDragOriginalDuration, blockDragHadDuration,
                        keepFloor: true);
                }

                // **行号也记进同一批。** 放在 try 里才和上面的时间改动合成一条
                // 撤销记录 —— 一次 Ctrl+Z 把横向和纵向一起退回，块不会只回一半。
                RecordRowMoveIfChanged();
            }
            finally
            {
                EditorCommandHistory.EndBatch();
                // 松手之后位置表的预览时长作废：下一帧按谱面重新算
                // （提交时可能被钳过，留着预览值会让块比数据长一截）。
                ClearDragPreview(dragOrigins);
                dragRowSnapshot = null;
                dragMembers.Clear();
                dragOrigins.Clear();
                ClearSnapAnchors();
            }
        }

        /// <summary>把这一批块的拖动预览清掉（只清时长，时间下一帧会重算）。</summary>
        private void ClearDragPreview(List<DragOrigin> origins)
        {
            if (origins == null)
            {
                return;
            }
            for (int i = 0; i < origins.Count; i++)
            {
                TimelineItem target = origins[i].Item;
                if (target == null)
                {
                    continue;
                }
                BlockPlacement placement = FindPlacementForEvent(target.Event);
                if (placement != null)
                {
                    placement.PreviewDuration = float.NaN;
                }
            }
        }

        /// <summary>拖动被中断（块被回收等），丢弃这次操作。</summary>
        private void CancelBlockDrag()
        {
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] CancelBlockDrag active=" + blockDragActive
                    + " members=" + dragOrigins.Count);
            }
            blockDragActive = false;
            // 拖动被取消：位置已经退回快照，块要按退回后的位置重绑。
            MarkBlocksDirty();
            blockDragItem = null;
            dragPointerValid = false;
            blockDragResizing = false;
            blockDragResizeFromLeft = false;
            blockDragRow = -1;
            // 取消也要把预览清掉，否则位置表会一直停在半路那个位置。
            ClearDragPreview(dragOrigins);
            // 纵向是拖动中实时改的，取消得把整张行表退回快照。
            RestoreRowSnapshot();
            dragRowSnapshot = null;
            dragMembers.Clear();
            dragOrigins.Clear();
            // 锚点表只服务这一场拖动；留着会在下一次拖动前被误用（虽然
            // BeginBlockDrag 一定会重建，但漏一处就是一个隐形的旧数据源）。
            ClearSnapAnchors();
        }

        /// <summary>
        /// 提交一次拖动。
        ///
        /// **原始值由调用方传进来**，不读本视图那几个 `blockDragOriginal*` 字段 ——
        /// 多选一起拖时每个事件的原始值都不一样，那几个字段只装得下被拖的那一个。
        /// </summary>
        /// <param name="keepFloor">
        /// true = **钉死 floor，只改 `angleOffset`**（鼠标拖动走这条）。
        /// false = 按落点反解出新的 floor（键盘按格移动走这条）。
        /// 见 <see cref="ResolveAngleOffsetOnFloor"/> 的说明。
        /// </param>
        private void CommitBlockDrag(
            scnEditor editor,
            TimelineItem item,
            float finalStart,
            float finalDuration,
            int oldFloor,
            float oldAngleOffset,
            float oldDuration,
            bool hadDuration,
            bool keepFloor = false)
        {
            LevelEvent levelEvent = item.Event;
            if (!TryResolveBlockDragFields(editor, item, finalStart, finalDuration,
                oldFloor, oldAngleOffset, oldDuration, hadDuration, keepFloor,
                out int newFloor, out float newAngleOffset, out float newDurationValue))
            {
                return;
            }

            bool floorChanged = newFloor != oldFloor;
            bool angleChanged = !Mathf.Approximately(newAngleOffset, oldAngleOffset);
            bool durationChanged = hadDuration
                && !Mathf.Approximately(newDurationValue, oldDuration);

            if (!floorChanged && !angleChanged && !durationChanged)
            {
                // 原地按下去又原样放开，不占一步撤销。
                layoutDirty = true;
                return;
            }

            var keys = new List<string>(3);
            var oldValues = new List<object>(3);
            var newValues = new List<object>(3);
            var oldDisabled = new List<bool>(3);
            var newDisabled = new List<bool>(3);

            AddKey(levelEvent, "floor", keys, oldValues, newValues, oldDisabled, newDisabled,
                oldFloor, newFloor, floorChanged);
            AddKey(levelEvent, "angleOffset", keys, oldValues, newValues, oldDisabled, newDisabled,
                oldAngleOffset, newAngleOffset, angleChanged);

            // 用参数而不是本视图那个字段：多选一起拖时，只有被拖的那个
            // 带时长变化，其余的是 hadDuration=false。
            if (hadDuration)
            {
                AddKey(levelEvent, "duration", keys, oldValues, newValues, oldDisabled, newDisabled,
                    oldDuration, newDurationValue, durationChanged);
            }

            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                if (string.Equals(key, "floor", StringComparison.Ordinal))
                {
                    levelEvent.floor = Convert.ToInt32(newValues[i]);
                }
                else
                {
                    levelEvent[key] = newValues[i];
                }

                // 属性被 disable 时读取一律按 0 算（GetEnabledFloat）。
                // 不清掉的话，刚写进去的值会被当成没写，块瞬间跳回格首。
                if (levelEvent.disabled != null && levelEvent.disabled.ContainsKey(key))
                {
                    levelEvent.disabled[key] = false;
                    newDisabled[i] = false;
                }
            }

            if (levelEvent.info != null && levelEvent.info.isDecoration)
            {
                editor.UpdateDecorationObject(levelEvent);
            }

            // 写完之后才把 item 同步到**落点**的等价时间。
            //
            // 不能直接沿用 finalStart：它和写进 floor/angleOffset 再读回来的
            // 时间会差一点点（角度有 360 度取整）。用读数回填，块和参数栏
            // 的数值就严丝合缝，不会出现"块在这个位置、参数栏写另一个值"。
            //
            // 这一步必须在置 layoutDirty 之前：重排是拿 item.StartTime
            // 装箱的，用还原后的旧值排，块会先跳回旧位置待半秒，
            // 等下一轮轮询才纠正。
            item.FloorId = newFloor;
            item.StartTime = GetEventStartTime(editor, levelEvent);
            item.Duration = GetEventDuration(editor, levelEvent);

            // 带上事件本身：相机、滤镜、粒子这类事件不会改动格的烘焙状态，
            // 重建时可以直接跳过那 1.7 秒的全量烘焙（见 IsFloorStateNeutral）。
            EditorPlaybackBridge.RequestEvaluatorRebuild("timeline-drag", levelEvent);
            EditorCommandHistory.RecordBlockDrag(
                editor,
                levelEvent,
                keys.ToArray(),
                oldValues.ToArray(),
                newValues.ToArray(),
                oldDisabled.ToArray(),
                newDisabled.ToArray());

            // 松手才重排：拖动中不排，否则块会在手指底下跳行。
            layoutDirty = true;
            UpdateSummary();

            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[TimelineDrag] commit " + item.Name
                    + " type=" + levelEvent.eventType
                    + (levelEvent.info != null && levelEvent.info.isDecoration ? "(装饰)" : "")
                    + " 需烘焙=" + (EditorPlaybackBridge.EventNeedsFloorBake(levelEvent) ? "是" : "否")
                    + " floor " + oldFloor + "->" + newFloor
                    + " angle " + oldAngleOffset.ToString("0.###") + "->" + newAngleOffset.ToString("0.###")
                    + (hadDuration
                        ? " dur " + oldDuration.ToString("0.###") + "->" + newDurationValue.ToString("0.###")
                        : ""));
            }
        }

        /// <summary>
        /// 拖动提交和拖动中的参数栏预览共用同一套反解，避免松手后数字跳一下。
        /// </summary>
        private static bool TryResolveBlockDragFields(
            scnEditor editor,
            TimelineItem item,
            float finalStart,
            float finalDuration,
            int oldFloor,
            float oldAngleOffset,
            float oldDuration,
            bool hadDuration,
            bool keepFloor,
            out int newFloor,
            out float newAngleOffset,
            out float newDurationValue)
        {
            newFloor = oldFloor;
            newAngleOffset = oldAngleOffset;
            newDurationValue = oldDuration;
            LevelEvent levelEvent = item == null ? null : item.Event;
            if (levelEvent == null || !IsEventStillLive(editor, levelEvent)
                || editor.floors == null || editor.floors.Count == 0)
            {
                return false;
            }

            if (keepFloor && CanOffsetOnFloor(levelEvent, oldFloor))
            {
                // **鼠标拖动钉死 floor。**
                //
                // 原来按落点二分成"哪一格"，跨格就换 floor —— 于是拖一个装饰物
                // 横着走两拍，它的 `floor` 归属就换了，接着 `position`/`relativeTo`
                // 这些"挂在哪一格"的语义跟着变，看着像块自己跑到了别的事件上。
                // 现在时间位移全部记在 `angleOffset` 里，`floor` 一个字不动。
                newFloor = oldFloor;
                ResolveAngleOffsetOnFloor(editor, newFloor, finalStart, out newAngleOffset);
            }
            else
            {
                ResolveFloorAndAngleOffset(editor, levelEvent, finalStart, out newFloor, out newAngleOffset);
            }

            if (hadDuration)
            {
                newDurationValue = ConvertDurationToData(editor, newFloor, finalDuration);
            }
            return true;
        }

        /// <summary>
        /// 跟随者拖动/缩放的数据反解：提交与参数栏预览共用，按跟随者自己那一格的
        /// bpm 把时间位移折算成角度。
        /// </summary>
        private static bool TryResolveFollowerBlockDragFields(
            scnEditor editor,
            DragOrigin origin,
            float deltaSeconds,
            float finalDuration,
            bool resizing,
            out float newAngleOffset,
            out float newDurationValue)
        {
            newAngleOffset = origin.AngleOffset;
            newDurationValue = origin.DataDuration;
            TimelineItem item = origin.Item;
            LevelEvent levelEvent = item == null ? null : item.Event;
            if (levelEvent == null || !IsEventStillLive(editor, levelEvent)
                || editor.floors == null || editor.floors.Count == 0)
            {
                return false;
            }

            int floorIndex = Mathf.Clamp(origin.Floor, 0, editor.floors.Count - 1);
            scrFloor floor = editor.floors[floorIndex];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            newAngleOffset = origin.AngleOffset
                + TimelineEventTime.AngleDelta(deltaSeconds, bpm);
            if (resizing)
            {
                newDurationValue = origin.HadDuration
                    ? ConvertDurationToData(editor, origin.Floor, finalDuration)
                    : origin.DataDuration;
            }
            return true;
        }

        /// <summary>
        /// 给参数栏读拖动中的临时数值。只读，不写谱面；松手提交后回落到真实数据。
        /// </summary>
        internal bool TryGetBlockDragPreview(LevelEvent levelEvent, string key, out float value)
        {
            value = 0f;
            if (!blockDragActive || levelEvent == null || dragOrigins.Count == 0)
            {
                return false;
            }

            bool wantsFloor = string.Equals(key, "floor", StringComparison.Ordinal);
            bool wantsAngle = string.Equals(key, "angleOffset", StringComparison.Ordinal);
            bool wantsDuration = string.Equals(key, "duration", StringComparison.Ordinal);
            if (!wantsFloor && !wantsAngle && !wantsDuration)
            {
                return false;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return false;
            }

            for (int i = 0; i < dragOrigins.Count; i++)
            {
                DragOrigin origin = dragOrigins[i];
                if (origin.Item == null || !ReferenceEquals(origin.Item.Event, levelEvent))
                {
                    continue;
                }

                int floor;
                float angleOffset;
                float duration;
                if (i == 0)
                {
                    if (!TryResolveBlockDragFields(editor, origin.Item,
                        origin.Item.StartTime, origin.Item.Duration,
                        origin.Floor, origin.AngleOffset, origin.DataDuration, origin.HadDuration,
                        true, out floor, out angleOffset, out duration))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!TryResolveFollowerBlockDragFields(editor, origin,
                        origin.Item.StartTime - origin.Start, origin.Item.Duration, blockDragResizing,
                        out angleOffset, out duration))
                    {
                        return false;
                    }
                    floor = origin.Floor;
                }

                value = wantsFloor ? floor : (wantsAngle ? angleOffset : duration);
                return true;
            }
            return false;
        }

        /// <summary>
        /// 批量拖动里**跟随者**的提交：按**时间**跟整批同步，但**只改
        /// `angleOffset`、不动 `floor`**。
        ///
        /// 位移折算成角度：格内时间与角度是 `1 拍 = 180°` 的关系，
        /// 所以 Δ度 = Δ秒 × bpm × 3，其中 bpm 取**它自己那一格**的。
        ///
        /// 只写这一个键，撤销记录里也就只有它 —— 撤回去时精确还原，
        /// 而 `floor` 从头到尾没被动过。
        /// </summary>
        private bool CommitFollowerDrag(scnEditor editor, DragOrigin origin, float deltaSeconds)
        {
            TimelineItem item = origin.Item;
            if (item == null || !TryResolveFollowerBlockDragFields(editor, origin,
                    deltaSeconds, 0f, false, out float newAngle, out _))
            {
                return false;
            }
            LevelEvent levelEvent = item.Event;

            item.FloorId = origin.Floor;

            bool changed = !Mathf.Approximately(newAngle, origin.AngleOffset);
            bool oldDisabled = IsDisabledKey(levelEvent, "angleOffset");

            if (changed)
            {
                levelEvent["angleOffset"] = newAngle;
                if (levelEvent.disabled != null && levelEvent.disabled.ContainsKey("angleOffset"))
                {
                    levelEvent.disabled["angleOffset"] = false;
                }
            }

            // item 的时间用**数据**回填，块的位置和面板的数字才是同一个值。
            item.StartTime = GetEventStartTime(editor, levelEvent);
            item.Duration = GetEventDuration(editor, levelEvent);

            if (changed)
            {
                EditorCommandHistory.RecordBlockDrag(
                    editor,
                    levelEvent,
                    new[] { "angleOffset" },
                    new object[] { origin.AngleOffset },
                    new object[] { newAngle },
                    new[] { oldDisabled },
                    new[] { false });
            }
            return changed;
        }

        /// <summary>
        /// 批量**改时长**里跟随者的提交：和 <see cref="CommitFollowerDrag"/> 走同一套
        /// 折算（时间位移计入 `angleOffset`、不动 `floor`），再多写一个 `duration`。
        ///
        /// 时长要按**它自己那一格**换算成拍数 —— 不同格的 speed 不一样，
        /// 拿被拖那个的 bpm 换算会差出一截。
        /// </summary>
        private void CommitFollowerResize(scnEditor editor, DragOrigin origin,
            float deltaSeconds, float finalDuration)
        {
            TimelineItem item = origin.Item;
            if (item == null || !TryResolveFollowerBlockDragFields(editor, origin,
                    deltaSeconds, finalDuration, true, out float newAngle, out float newDuration))
            {
                return;
            }
            LevelEvent levelEvent = item.Event;

            item.FloorId = origin.Floor;

            bool angleChanged = !Mathf.Approximately(newAngle, origin.AngleOffset);
            bool durationChanged = origin.HadDuration
                && !Mathf.Approximately(newDuration, origin.DataDuration);

            if (!angleChanged && !durationChanged)
            {
                item.StartTime = GetEventStartTime(editor, levelEvent);
                item.Duration = GetEventDuration(editor, levelEvent);
                return;
            }

            var keys = new List<string>(2);
            var oldValues = new List<object>(2);
            var newValues = new List<object>(2);
            var oldDisabled = new List<bool>(2);
            var newDisabled = new List<bool>(2);

            AddKey(levelEvent, "angleOffset", keys, oldValues, newValues, oldDisabled, newDisabled,
                origin.AngleOffset, newAngle, angleChanged);
            AddKey(levelEvent, "duration", keys, oldValues, newValues, oldDisabled, newDisabled,
                origin.DataDuration, newDuration, durationChanged);

            for (int i = 0; i < keys.Count; i++)
            {
                levelEvent[keys[i]] = newValues[i];
                if (levelEvent.disabled != null
                    && levelEvent.disabled.ContainsKey(keys[i]))
                {
                    levelEvent.disabled[keys[i]] = false;
                }
            }

            item.StartTime = GetEventStartTime(editor, levelEvent);
            item.Duration = GetEventDuration(editor, levelEvent);

            EditorCommandHistory.RecordBlockDrag(
                editor,
                levelEvent,
                keys.ToArray(),
                oldValues.ToArray(),
                newValues.ToArray(),
                oldDisabled.ToArray(),
                newDisabled.ToArray());
        }

        private static void AddKey(
            LevelEvent levelEvent,
            string key,
            List<string> keys,
            List<object> oldValues,
            List<object> newValues,
            List<bool> oldDisabled,
            List<bool> newDisabled,
            object oldValue,
            object newValue,
            bool changed)
        {
            if (!changed)
            {
                return;
            }

            keys.Add(key);
            oldValues.Add(oldValue);
            newValues.Add(newValue);
            oldDisabled.Add(IsDisabledKey(levelEvent, key));
            // 这里写 false 是有意的：提交时会把 disabled 清掉，
            // 所以重做之后它也应该是不禁用的状态。
            newDisabled.Add(false);
        }

        private static bool IsDisabledKey(LevelEvent levelEvent, string key)
        {
            bool disabled;
            return levelEvent.disabled != null
                && levelEvent.disabled.TryGetValue(key, out disabled)
                && disabled;
        }

        /// <summary>
        /// 这一块能不能"钉死 floor、只改偏移"。
        ///
        /// 两个条件：
        ///
        /// · **它得真有 `angleOffset` 这个属性。** 没有的话，偏移根本没处写，
        ///   拖了也不会动 —— 只能退回按落点换格。
        /// · **不能是 `SetSpeed`。** 它的 `angleOffset` 在原版里有专门含义：
        ///   必须是**本格转角以内**的值，换算成"这一格从哪个角度开始变速"。
        ///   原版输入框那条钳制（见 `ClampSetSpeedAngleOffset`）会把它夹回
        ///   转角内，我们写超了下次读回来就被改掉 —— 表现是"拖完又弹回去"。
        ///   所以它仍旧走换格那条路。
        /// </summary>
        private static bool CanOffsetOnFloor(LevelEvent levelEvent, int oldFloor)
        {
            if (levelEvent == null)
            {
                return false;
            }
            if (levelEvent.eventType == LevelEventType.SetSpeed)
            {
                return false;
            }
            if (levelEvent.info == null || levelEvent.info.propertiesInfo == null
                || !levelEvent.info.propertiesInfo.ContainsKey("angleOffset"))
            {
                return false;
            }
            scnEditor editor = scnEditor.instance;
            return editor != null && editor.floors != null
                && oldFloor >= 0 && oldFloor < editor.floors.Count;
        }

        /// <summary>
        /// 把绝对时间反解成 `angleOffset`，**`floor` 固定不动**。
        ///
        /// 这是 <see cref="GetEventStartTime"/> 在同一格上的逆运算：
        ///
        ///     start = floor.entryTime + angleOffset / 180 * 60 / bpm
        ///     ⇒ angleOffset = (start − floor.entryTime) * bpm * 3
        ///
        /// **不取模、不夹取** —— 拖过这一格的末尾时 `angleOffset` 就是大于
        /// 该格转角的值（比如拖出去两拍就是 360 以上）。游戏按
        /// `entryTime + 角度换算` 读时间，超出部分照样落在正确时刻；
        /// 而 `floor` 留在原地，`position` / `relativeTo` / `tag`
        /// 那些"挂在哪一格"的语义就不受影响。
        ///
        /// 负值也一样：拖到格首之前 `angleOffset` 是负的，时间落在这一格
        /// 之前。**不夹到 0**，否则拖到格里最左边就顶住不动了。
        /// </summary>
        private static void ResolveAngleOffsetOnFloor(
            scnEditor editor, int floorId, float time, out float angleOffset)
        {
            int index = Mathf.Clamp(floorId, 0, editor.floors.Count - 1);
            scrFloor floor = editor.floors[index];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            float secondsIntoFloor = time - Convert.ToSingle(floor.entryTime);
            angleOffset = TimelineEventTime.AngleDelta(secondsIntoFloor, bpm);
        }

        /// <summary>
        /// 把一个绝对时间反解成「哪一格 + 格内角度偏移」。
        ///
        /// 这是 <see cref="GetEventStartTime"/> 的逆运算，必须和它保持
        /// 同一套公式（同一份 bpm、同一套 entryTime），否则拖完松手
        /// 块会轻微跳一下——反解出来的值再正着算一遍对不上原时间。
        ///
        /// 跨格是允许的：目标时间落到哪一格，事件就挂到哪一格上，
        /// 这也是「拖到另一格」这个操作的实现方式。
        ///
        /// **鼠标拖动已经不走这条路了**（见 <see cref="CommitBlockDrag"/> 的
        /// `keepFloor`）：那条路钉死 `floor`、只改偏移。这条路现在留给
        /// 「按格移动」的键盘操作，以及 `SetSpeed` 这种 `angleOffset`
        /// 必须落在本格转角内的特例。
        /// </summary>
        private static void ResolveFloorAndAngleOffset(
            scnEditor editor, LevelEvent levelEvent, float time, out int floorId, out float angleOffset)
        {
            int last = editor.floors.Count - 1;
            floorId = Mathf.Clamp(levelEvent.floor, 0, last);

            // 先确定落在哪一格：格的进入时间单调递增，二分即可。
            int low = 0;
            int high = editor.floors.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (Convert.ToSingle(editor.floors[middle].entryTime) <= time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            floorId = Mathf.Clamp(low - 1, 0, last);

            scrFloor floor = editor.floors[floorId];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            float secondsIntoFloor = time - Convert.ToSingle(floor.entryTime);
            angleOffset = secondsIntoFloor * bpm * 180f / 60f;

            // 角度是周期量：一格最多转 360 度。夹进 [0, 360) 免得写出
            // 一个越界的值（游戏能读，但和原生编辑器里显示的对不上）。
            angleOffset = Mathf.Repeat(angleOffset, 360f);
        }

        /// <summary>把一个时长（秒）反解成 duration 字段的值（拍）。</summary>
        private static float ConvertDurationToData(scnEditor editor, int floorId, float seconds)
        {
            if (seconds <= 0f)
            {
                return 0f;
            }
            int clamped = Mathf.Clamp(floorId, 0, editor.floors.Count - 1);
            scrFloor floor = editor.floors[clamped];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            return Mathf.Max(0f, seconds * bpm / 60f);
        }

        /// <summary>
        /// 吸附：把时间对到**最近的格的边界**上。
        ///
        /// 不是对"以 t=0 为原点的拍网格"取整。这两者只有在每格都是
        /// 180 度、且中途没有变速时才恰好重合——360 度的格、SetSpeed
        /// 都会让拍网格和真实格边界错开。用户看的是时间轴上那些
        /// 格子线和格号刻度，所以吸附必须对着它们来。
        ///
        /// 做法：二分找出前后相邻的两格，看目标时间离哪一格的进入
        /// 时刻更近。原版取格号也是对 FloorsTime 做二分，区别只是
        /// 我们同时看左右两边，好判断"更近的是哪边"。
        /// </summary>
        private float SnapBlockTime(float time)
        {
            if (!SnapDragEnabled)
            {
                return Mathf.Max(0f, time);
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return Mathf.Max(0f, time);
            }

            List<scrFloor> floors = editor.floors;
            int index = LowerBoundFloors(floors, time);
            if (index <= 0)
            {
                return 0f;
            }
            if (index >= floors.Count)
            {
                // **超过最后一格之后不再钉回末格。**
                //
                // 旧实现直接返回最后一格的 `entryTime`，注释写的是「不让事件
                // 掉出谱面」。但谱面末尾的长结算特效本来就靠**末格的大
                // `angleOffset`** 挂到谱面之外（用户现场：偏移几千到几万秒，
                // 或者在末格上挂 411.43 秒的收尾动画）—— 把这类块往右拖，
                // 只要越过末格就被拽回来，表现就是「块只能拖一部分，有边界」。
                //
                // 末格之后没有格线可吸（网格只存在于谱面内），所以这里原样
                // 返回，只挡掉负数。落点写回数据的正确性由
                // `ResolveAngleOffsetOnFloor` 保证：它钉住 `floor`、只改
                // `angleOffset`，不夹取、不取模，时间落在哪就是哪。
                return Mathf.Max(0f, time);
            }

            float before = Convert.ToSingle(floors[index - 1].entryTime);
            float after = Convert.ToSingle(floors[index].entryTime);
            return TimelineSnapping.NearestBoundary(time, before, after);
        }

        /// <summary>
        /// 拖动时「回到原位」的吸附半径（像素），和屏幕上那条竖线配套。
        /// 比格吸附优先：看得见原点的线，就该吸得回原点。
        /// </summary>
        private const float OriginSnapPixels = 14f;

        /// <summary>
        /// `time` 是否还在「原位吸附」半径内。
        ///
        /// 拖动主循环用：**原位压过锚点和格线**。原位那条竖线已经画在屏幕上了，
        /// 块拖回去却被吸到旁边的锚点上，等于骗人。
        ///
        /// `SnapBlockTimeKeepingPhase`（"整拍移动、保住格内偏移"那条 90° 偏移
        /// 吸附）已经删了 —— 实测它抢在格线前面生效，块动不动就跳到隔壁的偏移
        /// 线上，用户判定鸡肋。现在只有三条线：原位、块起止点锚点、格线。
        /// </summary>
        private bool IsWithinOriginSnap(float time, float referenceStart, float perSecond)
        {
            return Mathf.Abs(time - referenceStart) <= OriginSnapPixels / perSecond;
        }

        /// <summary>吸附开关：设置项，拖的时候按住 Alt 临时反转。</summary>
        private bool SnapDragEnabled
        {
            get
            {
                bool snap = Main.Settings == null || Main.Settings.SnapTimelineDrag;
                if (IsAltHeld())
                {
                    return !snap;
                }
                return snap;
            }
        }

        /// <summary>
        /// Alt 按住没有。**直接问 Unity，不问 `io.KeyAlt`。**
        ///
        /// 和 `EditorImGuiTimelineBody.CtrlHeld` 是同一条教训：实测
        /// `io.KeyCtrl` 一直是 false（桥那边 LeftCtrl/RightCtrl 都喂了也无效），
        /// Alt 同一个机制、同一个下场 —— Alt+滚轮调行高就是这么哑掉的。
        /// 项目里其余地方一律读 `Input.GetKey`，这里也照那个来。
        ///
        /// **两个入口共用这一个**（`SnapDragEnabled` 的临时反转、滚轮调行高），
        /// 免得一处修好一处还哑着。
        /// </summary>
        internal static bool IsAltHeld()
        {
            return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        }

        // ---------------------------------------------------------- 拖动指针

        /// <summary>时间轴顶边拖高度用的上下箭头。</summary>
        private static Texture2D resizeCursorTexture;

        /// <summary>事件块左右边缘拖宽用的左右箭头。</summary>
        private static Texture2D blockResizeCursorTexture;

        /// <summary>
        /// 「上下双向箭头」指针 —— 时间轴顶边可拖高度时用。
        ///
        /// Unity 没有内置的 resize 指针，`Cursor.SetCursor` 只吃自定义
        /// `Texture2D`，所以按用户给的 SVG 描出来（1024 视框，上下两个箭头
        /// 夹一根横杠）。和项目里其它自绘图标同一套做法：把路径展平成多边形，
        /// 再用扫描线填充成贴图。
        ///
        /// **和事件块边缘那个左右箭头是两回事**（见 `GetBlockResizeCursorTexture`）。
        /// 两者都叫"拖大小"，但方向不同，共用一个纹理会让其中一边指错方向。
        /// </summary>
        internal static Texture2D GetTimelineResizeCursorTexture()
        {
            if (resizeCursorTexture != null)
            {
                return resizeCursorTexture;
            }

            const int size = 32;
            const float viewBox = 1024f;
            float scale = size / viewBox;
            const int superSample = 4;

            // 三块：上箭头、下箭头、中间横杠。**分开填再累加** ——
            // 它们互不相交，取并集即可。
            float[][] polygons = BuildResizeCursorPolygons();
            var coverage = new float[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int sub = 0; sub < superSample; sub++)
                {
                    float sampleY = (y + (sub + 0.5f) / superSample) / scale;
                    float svgY = viewBox - sampleY;

                    for (int poly = 0; poly < polygons.Length; poly++)
                    {
                        float[] flat = polygons[poly];
                        int count = flat.Length / 2;
                        var crossings = new List<float>(8);
                        for (int i = 0, j = count - 1; i < count; j = i++)
                        {
                            float ax = flat[i * 2];
                            float ay = flat[i * 2 + 1];
                            float bx = flat[j * 2];
                            float by = flat[j * 2 + 1];
                            if ((ay > svgY) == (by > svgY))
                            {
                                continue;
                            }
                            float t = (svgY - ay) / (by - ay);
                            crossings.Add(ax + t * (bx - ax));
                        }
                        if (crossings.Count < 2)
                        {
                            continue;
                        }
                        crossings.Sort();
                        for (int c = 0; c + 1 < crossings.Count; c += 2)
                        {
                            float x0 = crossings[c] * scale;
                            float x1 = crossings[c + 1] * scale;
                            if (x1 <= x0)
                            {
                                continue;
                            }
                            int from = Mathf.Max(0, Mathf.FloorToInt(x0));
                            int to = Mathf.Min(size - 1, Mathf.CeilToInt(x1) - 1);
                            for (int px = from; px <= to; px++)
                            {
                                float left = Mathf.Max(x0, px);
                                float right = Mathf.Min(x1, px + 1f);
                                float overlap = right - left;
                                if (overlap > 0f)
                                {
                                    coverage[y * size + px] += overlap;
                                }
                            }
                        }
                    }
                }
            }

            var pixels = new Color32[size * size];
            float perSample = 1f / superSample;
            for (int i = 0; i < coverage.Length; i++)
            {
                float alpha = Mathf.Clamp01(coverage[i] * perSample);
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
            }

            resizeCursorTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            resizeCursorTexture.SetPixels32(pixels);
            // 第二个参数是 makeNoLongerReadable，必须是 false。
            // 置 true 会把纹理的 CPU 端丢掉，而 Cursor.SetCursor 恰恰
            // 要求纹理 CPU 可读——否则每次调用都静默失败，日志里只留
            // 一句 "the specified texture was not CPU accessible"，
            // 表现就是「鼠标贴到边缘光标不变」。
            resizeCursorTexture.Apply(false, false);
            return resizeCursorTexture;
        }

        /// <summary>
        /// 用户给的 SVG 展平后的三段多边形（每段是 `[x0,y0, x1,y1, …]`）。
        ///
        /// 原路径（1024×1024 视框，圆弧按 6 段采样）：
        /// `M545.184 416h-64V229.92H314.08l175.296-175.296a32 32 0 0 1 45.248 0
        /// l175.296 175.296h-164.736V416z m0 192v177.312h173.504l-184.064 184.064
        /// a32 32 0 0 1-45.248 0L305.28 785.28h175.872V608h64z M96.064 544
        /// a32 32 0 0 1 0-64h827.296a32 32 0 0 1 0 64H96.064z`
        /// </summary>
        private static float[][] BuildResizeCursorPolygons()
        {
            return new[]
            {
                // 上箭头
                new[]
                {
                    545.1840f, 416.0000f, 481.1840f, 416.0000f, 481.1840f, 229.9200f,
                    314.0800f, 229.9200f, 489.3760f, 54.6240f, 496.0028f, 49.5404f,
                    503.7193f, 46.3448f, 512.0000f, 45.2548f, 520.2807f, 46.3448f,
                    527.9972f, 49.5404f, 534.6240f, 54.6240f, 709.9200f, 229.9200f,
                    545.1840f, 229.9200f
                },
                // 下箭头
                new[]
                {
                    545.1840f, 608.0000f, 545.1840f, 785.3120f, 718.6880f, 785.3120f,
                    534.6240f, 969.3760f, 527.9972f, 974.4596f, 520.2807f, 977.6552f,
                    512.0000f, 978.7452f, 503.7193f, 977.6552f, 496.0028f, 974.4596f,
                    489.3760f, 969.3760f, 305.2800f, 785.2800f, 481.1520f, 785.2800f,
                    481.1520f, 608.0000f
                },
                // 中间横杠
                new[]
                {
                    96.0640f, 544.0000f, 80.0640f, 539.7128f, 68.3512f, 528.0000f,
                    64.0640f, 512.0000f, 68.3512f, 496.0000f, 80.0640f, 484.2872f,
                    96.0640f, 480.0000f, 923.3600f, 480.0000f, 939.3600f, 484.2872f,
                    951.0728f, 496.0000f, 955.3600f, 512.0000f, 951.0728f, 528.0000f,
                    939.3600f, 539.7128f, 923.3600f, 544.0000f
                }
            };
        }

        private bool cursorIsResize;

        /// <summary>
        /// 「左右双向箭头」指针 —— 事件块左右边缘拖宽时用。
        ///
        /// 画成左右两个三角 + 中间一根横杠，边缘做一像素羽化 ——
        /// 硬边的斜线在大屏上锯齿很明显。
        ///
        /// **别和 `GetTimelineResizeCursorTexture`（上下箭头）混用。**
        /// 两者都叫"拖大小"，但一个改宽度、一个改高度，共用一个纹理
        /// 会让其中一边指错方向。
        /// </summary>
        internal static Texture2D GetBlockResizeCursorTexture()
        {
            if (blockResizeCursorTexture != null)
            {
                return blockResizeCursorTexture;
            }

            const int size = 24;
            const float halfStroke = 1.6f;
            var pixels = new Color32[size * size];
            var clear = new Color32(0, 0, 0, 0);

            float mid = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;

                    // 中间那根横杠。
                    float bar = Mathf.Max(
                        Mathf.Abs(py - mid) - 1.1f,
                        Mathf.Abs(px - mid) - (size * 0.22f));
                    float barAlpha = Mathf.Clamp01(0.5f - bar);

                    // 左右两个箭头（三角形），用「点到三段线段的距离」描边，
                    // 这样和项目里其它自绘图标是同一套画法。
                    float left = DistanceToSegment(px, py, 2.5f, mid, 8f, mid - 5.5f);
                    left = Mathf.Min(left, DistanceToSegment(px, py, 2.5f, mid, 8f, mid + 5.5f));
                    left = Mathf.Min(left, DistanceToSegment(px, py, 2.5f, mid, 8f, mid));

                    float right = DistanceToSegment(px, py, size - 2.5f, mid, size - 8f, mid - 5.5f);
                    right = Mathf.Min(right, DistanceToSegment(px, py, size - 2.5f, mid, size - 8f, mid + 5.5f));
                    right = Mathf.Min(right, DistanceToSegment(px, py, size - 2.5f, mid, size - 8f, mid));

                    float alpha = Mathf.Max(barAlpha, Mathf.Clamp01(halfStroke - Mathf.Min(left, right) + 0.5f));
                    if (alpha <= 0f)
                    {
                        pixels[y * size + x] = clear;
                        continue;
                    }

                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            blockResizeCursorTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            blockResizeCursorTexture.SetPixels32(pixels);
            // 第二个参数必须是 false —— 见 `GetTimelineResizeCursorTexture` 里的说明。
            blockResizeCursorTexture.Apply(false, false);
            return blockResizeCursorTexture;
        }

        /// <summary>
        /// 悬停在块的左/右边缘时切换成左右箭头。**ImGui 那边也调这个** ——
        /// 换指针这件事只有一份实现（连"纹理必须 CPU 可读"那个坑都在里面）。
        /// </summary>
        internal void ApplyBlockDragCursor(bool onLeftEdge, bool onRightEdge)
        {
            bool wantResize = onLeftEdge || onRightEdge;
            if (wantResize == cursorIsResize)
            {
                return;
            }
            if (wantResize)
            {
                Texture2D texture = GetBlockResizeCursorTexture();
                if (texture != null)
                {
                    Cursor.SetCursor(texture, new Vector2(texture.width * 0.5f, texture.height * 0.5f),
                        CursorMode.Auto);
                    cursorIsResize = true;
                }
            }
            else
            {
                RestoreCursor();
            }
        }

        private void RestoreCursor()
        {
            if (!cursorIsResize)
            {
                return;
            }
            cursorIsResize = false;
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }

        /// <summary>事件还在编辑器的事件表里。原生撤销会整体换掉数据，旧引用会失效。</summary>
        private static bool IsEventStillLive(scnEditor editor, LevelEvent levelEvent)
        {
            if (editor == null || levelEvent == null)
            {
                return false;
            }
            if (editor.events != null)
            {
                for (int i = 0; i < editor.events.Count; i++)
                {
                    if (ReferenceEquals(editor.events[i], levelEvent))
                    {
                        return true;
                    }
                }
            }
            if (editor.decorations != null)
            {
                for (int i = 0; i < editor.decorations.Count; i++)
                {
                    if (ReferenceEquals(editor.decorations[i], levelEvent))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 只有「这一个事件本身」被选中才算。
        ///
        /// 以前这里还带一条「它所在的格被选中也算」，而 ActivateMarker 点一个
        /// 事件时会调 SelectFloor 选中整格，于是同一行上的每个事件都被判成
        /// 选中、一起描边，看不出点的是哪一个。格那一档降级到
        /// IsTimelineItemInSelectedFloor，只给轻微提亮。
        /// </summary>
        private bool IsTimelineItemSelected(TimelineItem item)
        {
            if (item == null)
            {
                return false;
            }
            return ReferenceEquals(item.Event, selectedEvent)
                || multiSelection.Contains(item.Event)
                || IsDecorationSelected(item);
        }

        /// <summary>
        /// 只是「所在格被选中」，不是「这个事件本身被选中」。
        /// 只给一点轻微提亮，白色描边留给精确选中的那一个。
        /// </summary>
        private bool IsTimelineItemInSelectedFloor(TimelineItem item)
        {
            if (item == null || item.IsDecoration)
            {
                return false;
            }

            scnEditor editor = scnEditor.instance;
            return editor != null
                && editor.floors != null
                && item.FloorId >= 0
                && item.FloorId < editor.floors.Count
                && editor.selectedFloors != null
                && editor.selectedFloors.Contains(editor.floors[item.FloorId]);
        }
        /// <summary>
        /// 把播放头的三个可见子节点拉满当前的内容高度。
        ///
        /// 它们是构建时按当时的 bodyHeight 建的，而那一帧 root 的尺寸
        /// 往往还不是最终值（面板刚建出来），所以启动后线会一直停在
        /// 那个偏矮的高度上，看着像被切掉一截。父节点每帧都在改尺寸，
        /// 但父节点自己没有像素——真正要改的是这三层。
        ///
        /// 横向偏移和纵向起点都沿用构建时的取值（起点 0，也就是从
        /// 视口最顶端、标尺之上开始），这里只更新高度。
        /// </summary>
        private void SyncPlayheadHeight()
        {
            if (playhead == null)
            {
                return;
            }

            if (playheadGlow != null)
            {
                SetTopLeft(playheadGlow.rectTransform,
                    -(PlayheadGlowWidth - PlayheadCoreWidth) * 0.5f, 0f,
                    PlayheadGlowWidth, bodyHeight);
            }
            if (playheadCore != null)
            {
                SetTopLeft(playheadCore.rectTransform, 0f, 0f, PlayheadCoreWidth, bodyHeight);
            }
            if (playheadHandle != null)
            {
                SetTopLeft(playheadHandle.rectTransform,
                    -(PlayheadHandleWidth - PlayheadCoreWidth) * 0.5f, 0f,
                    PlayheadHandleWidth, 9f);
            }
        }

        private void UpdatePlayhead(EditorPlaybackSnapshot snapshot)
        {
            // **时间读数先更新，别受下面那个提前返回影响。**
            //
            // ImGui 版接管之后这个方法在开头就 `return` 了（uGUI 那条播放头不摆，
            // 免得和 ImGui 画的叠成两条）—— 而 `timeText` 的赋值原来落在它后面，
            // 于是读数永远停在初始的 "00:00.000 / 00:00.000"，一动不动。
            //
            // 这个文本对象现在只是**数据的载体**（ImGui 那边读它的 `.text` 去画），
            // 和"摆不摆 uGUI 播放头"是两件不相干的事。
            float current = Mathf.Max(0f, snapshot.CurrentTime);
            // 嵌套 Max 而不是三参 `Mathf.Max(a, b, c)`：那个重载是 params，
            // 每帧都要多分配一个 float[]（D5 顺手清掉的一笔）。
            float total = Mathf.Max(totalDuration, Mathf.Max(snapshot.Duration, current));
            int currentMs = Mathf.RoundToInt(current * 1000f);
            int totalMs = Mathf.RoundToInt(total * 1000f);
            // **没变就不重拼、不重赋值。** 静止不动时这两个毫秒数一帧一个样，
            // 旧实现照样每帧拼 5 个短字符串再写一次 text。
            if (currentMs != timeTextCurrentMs || totalMs != timeTextTotalMs)
            {
                timeTextCurrentMs = currentMs;
                timeTextTotalMs = totalMs;
                TimeTextBuilder.Length = 0;
                AppendTime(TimeTextBuilder, current);
                TimeTextBuilder.Append(" / ");
                AppendTime(TimeTextBuilder, total);
                timeText.text = TimeTextBuilder.ToString();
            }

            bool centeredPlayhead = followMode == TimelineFollowMode.CenteredPlayhead;
            // 固定模式直接使用屏幕中心，不能先用高精度秒数换算成浮点像素再反推位置。
            float x = centeredPlayhead
                ? TimelineViewportNavigation.CenteredPlayheadX(bodyWidth)
                : CurrentViewport.TimeToX(current);
            bool inside = viewInitialized && x >= 0f && x <= bodyWidth;

            // **位置计算一个字没改，只是换个地方画。**
            //
            // UITK 画布建起来了就交给它：那边用 `Painter2D` 直接画渐变，
            // 不再需要那张运行时生成的 64×1 辉光贴图。旧的三层对象整体关掉，
            // 但不销毁 —— 退回 uGUI 版时加一句 `toolkitCanvas = null` 就恢复。
            if (toolkitCanvas != null)
            {
                // **粒子拖尾已删，`viewShift` / `resetTrail` 这两个参数现在没人用。**
                //
                // 保留签名是为了不动调用形状（将来想加别的跟着谱面走的视觉还能用上），
                // 但不再为了它们算像素差 —— 那是每帧两次浮点乘除加一次分支，
                // 而结果已经没人读。
                toolkitCanvas.SetPlayhead(x, 0f, false, inside, bodyHeight, centeredPlayhead);
                if (playhead != null && playhead.gameObject.activeSelf)
                {
                    playhead.gameObject.SetActive(false);
                }
                return;
            }

            playhead.gameObject.SetActive(inside);
            if (inside)
            {
                SetTopLeft(playhead, x, 0f, 2f, bodyHeight);
                SyncPlayheadHeight();
            }
        }

        private void UpdateOriginMarker()
        {
            TimelineViewport view = CurrentViewport;
            float x = view.TimeToX(0f);
            float y = view.ContentYToViewportY(0f);
            bool visible = viewInitialized && bodyWidth > 1f && bodyHeight > 1f
                && x >= 0f && x <= bodyWidth && y >= 0f && y <= bodyHeight;
            if (toolkitCanvas != null)
            {
                toolkitCanvas.SetOriginMarker(x, y, visible);
                if (originMarker != null && originMarker.gameObject.activeSelf)
                {
                    originMarker.gameObject.SetActive(false);
                }
                return;
            }
            if (originMarker == null)
            {
                return;
            }
            originMarker.gameObject.SetActive(visible);
            if (visible)
            {
                SetTopLeft(originMarker, x - 8f, y - 8f, 84f, 22f);
            }
        }

        /// <summary>
        /// Toggle one lane's visibility. Called by the icon buttons on the
        /// preview toolbar. Turning every lane off is left alone -- that is the
        /// user's own choice, not a state to correct.
        /// </summary>
        internal void ToggleLane(int lane)
        {
            if (lane < 0 || lane >= LaneCount)
            {
                return;
            }
            laneVisible[lane] = !laneVisible[lane];
            ApplyLaneFilterChange();
        }

        /// <summary>Show every lane. Used by the "all" button on the toolbar.</summary>
        internal void SetAllLanes(bool visible)
        {
            for (int i = 0; i < LaneCount; i++)
            {
                laneVisible[i] = visible;
            }
            ApplyLaneFilterChange();
        }

        internal bool IsLaneVisible(int lane)
        {
            return lane >= 0 && lane < LaneCount && laneVisible[lane];
        }

        /// <summary>
        /// The native icon to stand for each lane. GCS.levelEventIcons is keyed
        /// by event type and has no notion of a lane, so each lane is represented
        /// by one event type that belongs to it.
        /// </summary>
        internal static readonly LevelEventType[] LaneIconEventTypes =
        {
            LevelEventType.MoveCamera,
            LevelEventType.SetFilter,
            LevelEventType.AddDecoration,
            LevelEventType.PlaySound,
            LevelEventType.SetSpeed,
            LevelEventType.EditorComment,
            LevelEventType.MoveTrack
        };

        /// <summary>
        /// A lane's representative icon. The preferred type is tried first;
        /// GCS.levelEventIcons does not cover every type, so it falls back to
        /// the first event that actually occurs in this lane and has an icon.
        /// That fallback only works once a chart is loaded, which is why the
        /// toolbar buttons are refreshed again from RefreshData.
        /// </summary>
        internal Sprite GetLaneIcon(int lane)
        {
            if (lane < 0 || lane >= LaneIconEventTypes.Length)
            {
                return null;
            }

            Sprite preferred = GetTypeIcon(LaneIconEventTypes[lane]);
            if (preferred != null)
            {
                return preferred;
            }

            List<TimelineItem> items = laneItems[lane];
            for (int i = 0; i < items.Count; i++)
            {
                Sprite fallback = GetTypeIcon(items[i].Event.eventType);
                if (fallback != null)
                {
                    return fallback;
                }
            }
            return null;
        }

        /// <summary>Applies a visibility change and syncs the toolbar icons.</summary>
        private void ApplyLaneFilterChange()
        {
            verticalScrollOffset = 0f;
            layoutDirty = true;
            // **车道切换必须立即置脏。** 关掉一个车道后那些块要从 `BlockViews`
            // 里消失，而几何量（viewStart/缩放/滚动/行高）一个都没变 ——
            // 不置脏的话要等 30 帧兜底才会重绑。
            // 挂在这里而不是 `ToggleLane`：`ToggleLane` / `SetAllLanes`
            // 两条路都汇到这一个函数，挂一次就全覆盖。
            MarkBlocksDirty();
            UpdateFilterVisuals();
        }

        /// <summary>Registers a toolbar icon so visibility changes can tint it.</summary>
        internal void RegisterLaneFilterButton(int lane, Image icon)
        {
            while (laneFilterIcons.Count <= lane)
            {
                laneFilterIcons.Add(null);
            }
            laneFilterIcons[lane] = icon;
            if (icon != null)
            {
                icon.color = laneVisible[lane] ? Color.white : new Color(1f, 1f, 1f, 0.28f);
            }
        }

        /// <summary>Syncs the toolbar lane icons with the current visibility.</summary>
        private void UpdateFilterVisuals()
        {
            for (int i = 0; i < laneFilterIcons.Count && i < LaneCount; i++)
            {
                if (laneFilterIcons[i] != null)
                {
                    laneFilterIcons[i].color = laneVisible[i]
                        ? Color.white
                        : new Color(1f, 1f, 1f, 0.28f);
                }
            }
        }

        private void UpdateSummary()
        {
            if (summaryText == null)
            {
                return;
            }
            if (selectedEvent != null)
            {
                summaryText.text = GetEventName(selectedEvent.eventType) + "  ·  第 " + selectedEvent.floor + " 格  ·  " + FormatTime(FindEventTime(selectedEvent));
                return;
            }
            summaryText.text = GetFilteredItemCount() + " 个事件";
        }

        /// <summary>
        /// 点中一个块。
        ///
        /// 这是原来 `ActivateMarker` 的整段逻辑，只是入口从 uGUI 的
        /// `Button.onClick` 换成了视图自己的 OnPointerUp —— 删掉 marker 之后
        /// 块身上没有任何组件能替我们把"按下 + 抬起都没离开"这件事判出来，
        /// 所以由 `pressedBlockItem` 记账、在松手时调到这里。
        /// </summary>
        private void ActivateBlock(TimelineItem item)
        {
            scnEditor editor = scnEditor.instance;
            if (item == null || editor == null)
            {
                return;
            }

            // **双击块 = 把它从模块里永久移出。**
            //
            // 2026-12-11 决策：双击不再是"本次拖动临时脱离"，而是直接改成员表
            // （可撤销）。单块微调仍然可以用 Shift+拖动，不依赖双击。
            float now = Time.unscaledTime;
            if (ReferenceEquals(item.Event, lastBlockClickEvent)
                && now - lastBlockClickTime <= 0.35f)
            {
                TimelineModule owner = ModuleOf(item.Event);
                if (owner != null)
                {
                    RemoveEventFromModule(owner, item.Event);
                }
                detachedEvent = item.Event;
                // 双击同时也把选中收敛到这一个（用户说的"选单个"）。
                multiSelection.Clear();
            }
            else
            {
                detachedEvent = null;
            }
            lastBlockClickEvent = item.Event;
            lastBlockClickTime = now;

            // 普通点击 = **替换**选择，所以先把多选清掉。
            //
            // 不清的话，多选建好之后点别的块会得到一种各说各话的状态：
            // 主选中是刚点的那个（高亮在它身上），而参数栏「多选优先」
            // 画的还是旧的那一批，删除也只删旧的那一批。
            multiSelection.Clear();

            selectedEvent = item.Event;
            SyncSceneSelection(item);
            UpdateSummary();
            // 点击换选中，描边要立刻重绑。
            MarkBlocksDirty();
        }

        /// <summary>
        /// 把游戏那一侧的选择跟到刚点的这个块上。
        ///
        /// **装饰物和格子的选中都不在 `selectedEvent` 那一套里** —— 原生编辑器
        /// 自己各有一份（`editor.selectedDecorations`，以及 `SelectFloor` 管的
        /// 那份）。只设 `selectedEvent` 的话，画面里的高亮、游戏自己那套刷新、
        /// 以及靠 `ComputeSelectionFingerprint` 认人的地方都走不到它。
        ///
        /// 这段原来长在 `ActivateMarker` 里。ImGui 接管之后点块改走 `SelectBlock`，
        /// 只搬了"记下主选中"那一半，这一半漏了 —— 表现就是
        /// **"在时间轴上点装饰物，参数栏/画面没反应"**。
        /// </summary>
        private void SyncSceneSelection(TimelineItem item)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || item == null || item.Event == null)
            {
                return;
            }

            if (item.IsDecoration)
            {
                editor.SelectDecoration(
                    item.Event,
                    jumpToDecoration: false,
                    showPanel: false,
                    ignoreDeselection: false,
                    ignoreAdjustRect: true
                );
                return;
            }

            if (editor.floors != null && editor.floors.Count > 0)
            {
                int floorId = Mathf.Clamp(item.FloorId, 0, editor.floors.Count - 1);
                // **先把装饰物那份清掉。** 两份选中是彼此独立的，点一个普通事件
                // 不清的话，参数栏会一直显示上一次选中的那个装饰物
                // （`PanelSelection` 现在会去看 `selectedDecorations`）。
                editor.DeselectAllDecorations();
                // 标来源：这是"点事件块"引起的选中同步，只听「选中跟随」，
                // 不要被「定位」当成点轨道去做 1 秒加速走位。
                EditorPlaybackBridge.MarkNextFloorSelect(
                    EditorPlaybackBridge.FloorSelectTimelineEvent);
                editor.SelectFloor(editor.floors[floorId], cameraJump: false);
            }
        }

        private void ReturnToStart()
        {
            viewStartTime = followMode == TimelineFollowMode.CenteredPlayhead
                ? TimelineViewportNavigation.CenteredPlayheadViewStart(
                    0f, bodyWidth, EffectivePixelsPerSecond)
                : 0f;
            viewGliding = false;
            horizontalScrollVelocity = 0f;
            MarkManualNavigation();

            string status;
            if (!EditorPlaybackBridge.TryReturnToStart(out status)
                && owner != null
                && !string.IsNullOrEmpty(status))
            {
                owner.SetSceneSelectionStatus(status);
            }
        }

        /// <summary>缩放复位到 100%：以视口中心为锚，保持中心处的时间与内容行不漂走。</summary>
        internal void ResetCameraZoom()
        {
            ResetWheelZoomAcceleration();
            zoomPendingLog = 0f;
            if (!viewInitialized || Mathf.Approximately(cameraZoom, TimelineViewport.DefaultCameraZoom))
            {
                UpdateZoomText();
                return;
            }
            float factor = TimelineViewport.DefaultCameraZoom / cameraZoom;
            ZoomCameraAt(factor, Mathf.Max(1f, bodyWidth) * 0.5f,
                Mathf.Max(0f, bodyHeight) * 0.5f, true);
        }

        /// <summary>以视口中心为锚平滑步进缩放（顶栏 ± 与「视图」菜单用）。</summary>
        internal void ZoomAtCenter(float factor)
        {
            ResetWheelZoomAcceleration();
            zoomPendingLog = 0f;
            ZoomCameraAt(factor, Mathf.Max(1f, bodyWidth) * 0.5f,
                Mathf.Max(0f, bodyHeight) * 0.5f, true);
        }

        /// <summary>
        /// 缩放镜头。anchorX 为视口局部横坐标；纵坐标取视口中心。
        /// **只改镜头倍率与画面投影**，不动基础 pps / 行高 / 排版 / 设置。
        /// </summary>
        private void ZoomAt(float factor, float anchorX)
        {
            ResetWheelZoomAcceleration();
            if (!viewInitialized)
            {
                return;
            }
            ZoomCameraAt(factor, anchorX, Mathf.Max(0f, bodyHeight) * 0.5f, false);
        }

        private void ApplyWheelZoom(float factor)
        {
            if (!viewInitialized)
            {
                return;
            }
            ZoomCameraAt(factor, zoomAnchorX, zoomAnchorY, false);
        }

        private void ZoomCameraAt(float factor, float anchorX, float anchorY, bool centerAnchor)
        {
            float beforeZoom = cameraZoom;
            TimelineViewportCameraResult zoomed = TimelineViewportNavigation.ZoomAtPoint(
                cameraZoom, viewStartTime, verticalScrollOffset,
                pixelsPerSecond, rowHeight, anchorX, anchorY, factor);
            if (Mathf.Approximately(beforeZoom, zoomed.CameraZoom))
            {
                return;
            }

            // 行号条宽度随镜头变化，视口左缘会跟着移动。指针锚定要保持同一
            // 屏幕点下的内容，中心锚定要把基准时间留在新视口的中心。
            float deltaGutter = (zoomed.CameraZoom - beforeZoom) * RowGutterWidth;
            float newPixelsPerSecond = Mathf.Max(1f, pixelsPerSecond * zoomed.CameraZoom);
            float startAdjust = centerAnchor ? deltaGutter * 0.5f : deltaGutter;
            cameraZoom = zoomed.CameraZoom;
            verticalScrollOffset = zoomed.VerticalScrollOffset;
            if (followMode != TimelineFollowMode.CenteredPlayhead)
            {
                viewStartTime = zoomed.ViewStartTime + startAdjust / newPixelsPerSecond;
            }
            if (!centerAnchor)
            {
                zoomAnchorX -= deltaGutter;
                if (middleDragging)
                {
                    // 中键拖动期间把锁定锚点随行号栏位移换算到新视口，屏幕上的时间轴点保持不动。
                    zoomDragAnchorX = zoomAnchorX;
                }
            }
            Relayout();
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                // 缩放后视口宽度同帧变化；立即重定基准，避免绘制沿用旧中心而下一帧追回。
                RecenterFixedPlayhead();
            }
            UpdateZoomText();
        }

        private void UpdateZoomText()
        {
            if (zoomText != null)
            {
                zoomText.text = Mathf.RoundToInt(cameraZoom * 100f) + "%";
            }
        }

        /// <summary>
        /// 镜头不设视图边界：左右、上下都可移出谱面内容范围。
        /// 保留调用点，避免各操作入口对边界行为产生分歧。
        /// </summary>
        private void ClampViewStart()
        {
        }

        private int GetViewportContentRows()
        {
            return Mathf.Max(0, BlockRowCount) + ExtraRowsBelow + 1;
        }

        private float GetMaximumVerticalScroll()
        {
            float contentRows = Mathf.Max(0, GetViewportContentRows());
            return Mathf.Max(0f,
                contentRows * EffectiveRowHeight + EffectiveRulerHeight - bodyHeight);
        }

        /// <summary>纵向也不夹边界：滚到第一行上方可留出空间，回原点时可把第 0 行摆在标尺下。</summary>
        private void ClampVerticalScroll()
        {
        }

        private void MarkManualNavigation()
        {
            manualNavigationUntil = Time.unscaledTime + 1.6f;
        }

        private bool LaneIsVisible(TimelineLane lane)
        {
            return laneVisible[(int)lane];
        }

        private int GetFilteredItemCount()
        {
            int total = 0;
            for (int i = 0; i < LaneCount; i++)
            {
                if (laneVisible[i])
                {
                    total += laneItems[i].Count;
                }
            }
            return total;
        }

        private bool IsDecorationSelected(TimelineItem item)
        {
            scnEditor editor = scnEditor.instance;
            return item.IsDecoration
                && editor != null
                && editor.selectedDecorations != null
                && editor.selectedDecorations.Contains(item.Event);
        }

        private int ComputeSelectionFingerprint()
        {
            unchecked
            {
                int hash = selectedEvent == null ? 17 : RuntimeHelpers.GetHashCode(selectedEvent);
                scnEditor editor = scnEditor.instance;
                if (editor == null)
                {
                    return hash;
                }
                if (editor.selectedFloors != null)
                {
                    foreach (scrFloor floor in editor.selectedFloors)
                    {
                        hash = hash * 31 + (floor == null ? 0 : floor.GetInstanceID());
                    }
                }
                if (editor.selectedDecorations != null)
                {
                    foreach (LevelEvent decoration in editor.selectedDecorations)
                    {
                        hash = hash * 31 + (decoration == null ? 0 : RuntimeHelpers.GetHashCode(decoration));
                    }
                }
                return hash;
            }
        }

        private static int ComputeDataFingerprint(scnEditor editor)
        {
            if (editor == null)
            {
                return 0;
            }
            unchecked
            {
                int hash = editor.GetInstanceID();
                hash = HashCollection(hash, editor.events);
                hash = HashCollection(hash, editor.decorations);
                if (editor.floors != null)
                {
                    hash = hash * 31 + editor.floors.Count;
                    foreach (scrFloor floor in editor.floors)
                    {
                        hash = hash * 31 + (floor == null ? 0 : floor.GetInstanceID());
                        hash = hash * 31 + (floor == null ? 0 : Convert.ToSingle(floor.entryTime).GetHashCode());
                    }
                }
                return hash;
            }
        }

        private static int HashCollection(int hash, IEnumerable<LevelEvent> events)
        {
            unchecked
            {
                int count = 0;
                foreach (LevelEvent levelEvent in events)
                {
                    count++;
                    if (levelEvent == null)
                    {
                        hash *= 31;
                        continue;
                    }
                    hash = hash * 31 + RuntimeHelpers.GetHashCode(levelEvent);
                    hash = hash * 31 + levelEvent.floor;
                    hash = hash * 31 + (int)levelEvent.eventType;
                    hash = hash * 31 + levelEvent.active.GetHashCode();
                    hash = hash * 31 + GetEnabledFloat(levelEvent, "angleOffset").GetHashCode();
                    hash = hash * 31 + GetEnabledFloat(levelEvent, "duration").GetHashCode();
                    // The ease drives the curve drawn inside the block, so changing it
                    // must invalidate the layout. Without this the fingerprint stayed
                    // the same and the curve kept showing the previous easing.
                    hash = hash * 31 + (int)GetTimelineEase(levelEvent);
                    string tag;
                    if (levelEvent.TryGet<string>("tag", out tag) && tag != null)
                    {
                        hash = hash * 31 + StringComparer.Ordinal.GetHashCode(tag);
                    }
                    // **滤镜值也算进指纹。**
                    //
                    // 滤镜块的名字就是滤镜名（见 `GetTimelineItemName`）。
                    // 不带上这个值的话，换滤镜之后指纹不变、`RefreshData` 直接早退，
                    // 块名会一直停在旧滤镜上，直到别的什么改动把指纹带动。
                    //
                    // **必须按原始值 `ToString()`，不能 `TryGet<string>`：**
                    // 基础滤镜（`SetFilter`）存的是枚举值、高级滤镜（`SetFilterAdvanced`）
                    // 存的才是类名字符串。按字符串取的话前者取不到，
                    // 哈希等于没加 —— 实测就是「改了滤镜块名还是旧的」。
                    Dictionary<string, object> eventData = levelEvent.GetData();
                    object rawFilter;
                    if (eventData != null
                        && eventData.TryGetValue("filter", out rawFilter)
                        && rawFilter != null)
                    {
                        hash = hash * 31
                            + StringComparer.Ordinal.GetHashCode(rawFilter.ToString());
                    }
                }
                return hash * 31 + count;
            }
        }

        private bool ContainsEventReference(LevelEvent target)
        {
            for (int lane = 0; lane < LaneCount; lane++)
            {
                foreach (TimelineItem item in laneItems[lane])
                {
                    if (ReferenceEquals(item.Event, target))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private float FindEventTime(LevelEvent target)
        {
            for (int lane = 0; lane < LaneCount; lane++)
            {
                foreach (TimelineItem item in laneItems[lane])
                {
                    if (ReferenceEquals(item.Event, target))
                    {
                        return item.StartTime;
                    }
                }
            }
            return 0f;
        }

        private static int CompareTimelineItems(TimelineItem left, TimelineItem right)
        {
            int result = left.StartTime.CompareTo(right.StartTime);
            if (result != 0)
            {
                return result;
            }
            result = left.Duration.CompareTo(right.Duration);
            return result != 0 ? result : left.SourceOrder.CompareTo(right.SourceOrder);
        }

        private static int CompareTimelineItemsForLayout(TimelineItem left, TimelineItem right)
        {
            int result = right.Duration.CompareTo(left.Duration);
            if (result != 0)
            {
                return result;
            }
            result = left.StartTime.CompareTo(right.StartTime);
            return result != 0 ? result : left.SourceOrder.CompareTo(right.SourceOrder);
        }

        private static int LowerBoundFloors(List<scrFloor> floors, float time)
        {
            int low = 0;
            int high = floors.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (Convert.ToSingle(floors[middle].entryTime) < time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        private static float GetEventStartTime(scnEditor editor, LevelEvent levelEvent)
        {
            int floorId = Mathf.Clamp(levelEvent.floor, 0, editor.floors.Count - 1);
            scrFloor floor = editor.floors[floorId];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            float angleOffset = GetEnabledFloat(levelEvent, "angleOffset");
            return TimelineEventTime.StartTime(
                Convert.ToSingle(floor.entryTime), bpm, angleOffset);
        }

        private static float GetEventDuration(scnEditor editor, LevelEvent levelEvent)
        {
            float duration = Mathf.Max(0f, GetEnabledFloat(levelEvent, "duration"));
            if (duration <= 0f)
            {
                return 0f;
            }
            int floorId = Mathf.Clamp(levelEvent.floor, 0, editor.floors.Count - 1);
            scrFloor floor = editor.floors[floorId];
            float bpm = TimelineEventTime.EffectiveBpm(editor.levelData.bpm, floor.speed);
            return TimelineEventTime.Duration(duration, bpm);
        }

        private static float GetEnabledFloat(LevelEvent levelEvent, string key)
        {
            bool disabled;
            if (levelEvent.disabled != null
                && levelEvent.disabled.TryGetValue(key, out disabled)
                && disabled)
            {
                return 0f;
            }
            float value;
            return levelEvent.TryGet<float>(key, out value) ? value : 0f;
        }

        private static string GetTimelineItemName(LevelEvent levelEvent, TimelineLane lane)
        {
            if (lane == TimelineLane.Decoration)
            {
                string tag;
                if (levelEvent.TryGet<string>("tag", out tag) && !string.IsNullOrWhiteSpace(tag))
                {
                    return NormalizeTimelineLabel(tag);
                }
            }

            // **滤镜块用滤镜名当名字，而且必须是原生那套中文名。**
            //
            // 全叫「滤镜」的话，一排滤镜块长得一模一样，只能靠点开参数栏才知道
            // 哪个是哪个 —— 而这恰恰是排布时最需要一眼看出来的信息。
            //
            // 名字走 `EditorPropertyPanel.DisplayEnumName`：它内部是
            // `RDString.GetEnumValue(...)`，和参数栏下拉框、原生属性面板同一条
            // 本地化路径，所以中文名一定和原版一模一样（不会出现我们自造的译名）。
            if (levelEvent.eventType == LevelEventType.SetFilter)
            {
                ADOFAI.PropertyInfo filterInfo;
                if (levelEvent.info != null && levelEvent.info.propertiesInfo != null
                    && levelEvent.info.propertiesInfo.TryGetValue("filter", out filterInfo))
                {
                    string raw = EditorPropertyPanel.ReadEnumName(levelEvent, filterInfo);
                    string localized = EditorPropertyPanel.DisplayEnumName(
                        levelEvent, filterInfo, raw);
                    if (!string.IsNullOrWhiteSpace(localized))
                    {
                        return NormalizeTimelineLabel(localized);
                    }
                }
            }

            // **高级滤镜的值是类名字符串**，走不了枚举那条路 ——
            // 用参数栏下拉的同一套映射（去前缀 → RDString → 拆驼峰兜底），
            // 保证块名、下拉、原生面板三处显示的是同一个中文名。
            if (levelEvent.eventType == LevelEventType.SetFilterAdvanced)
            {
                string rawFilter;
                if (levelEvent.TryGet<string>("filter", out rawFilter)
                    && !string.IsNullOrWhiteSpace(rawFilter))
                {
                    string localized = UiInspectorPane.FilterDisplayFor(rawFilter);
                    if (!string.IsNullOrWhiteSpace(localized))
                    {
                        return NormalizeTimelineLabel(localized);
                    }
                }
            }

            return GetEventName(levelEvent.eventType);
        }

        private static string NormalizeTimelineLabel(string value)
        {
            return value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        /// <summary>
        /// 事件块的填充色。色相、饱和度、亮度、透明度全部来自
        /// `TimelineEventPalette` —— 这里只负责把设置读一次、
        /// 把纯数据转成 UnityEngine.Color。
        ///
        /// **填充是 70% 不透明**（用户要：块后面那条格线得看得见）。
        /// 停用的事件块在画布那侧还会再乘 0.45，所以最终更淡。
        /// </summary>
        private static Color GetEventTypeColor(LevelEventType eventType, TimelineLane lane)
        {
            TimelinePaletteColor tint = TimelineEventPalette.BlockColor(
                (int)eventType,
                (int)lane,
                TimelineColourByType,
                TimelineBlockOpacity,
                TimelineEventHueOverrides
            );
            return new Color(tint.R, tint.G, tint.B, tint.A);
        }

        /// <summary>
        /// 块上文字的颜色：同色相的极深色。缓速曲线和选中描边也用这个。
        ///
        /// 深色比浅色更受色相影响，固定值会让某几个家族的字明显比别的浅，
        /// 所以和块色一样是反解出来的 —— 那边（TimelineEventPalette）负责算。
        /// </summary>
        private static Color GetEventLabelColor(LevelEventType eventType, TimelineLane lane)
        {
            TimelinePaletteColor tint = TimelineEventPalette.LabelColor(
                (int)eventType,
                (int)lane,
                TimelineColourByType,
                TimelineEventHueOverrides
            );
            return new Color(tint.R, tint.G, tint.B, tint.A);
        }

        // ------------------------------------------------------------ 配色设置

        /// <summary>
        /// 「按事件类型上色」—— **固定开**。
        ///
        /// 2026-12-08：设置页上那个开关被删了（用户原话「没什么用，多此一举」）。
        /// 现在配色页逐类型挑色相，关掉这个开关只会让那些调整全部失效，
        /// 所以这里不再读 Main.Settings.TimelineColourByType。
        ///
        /// **字段本身留着**：旧的 uGUI 设置窗口（实际看不到，只当退路）还在
        /// 读写它，删字段会连带编译错。纯函数层 TimelineEventPalette 的
        /// colourByType 参数也留着 —— 那是「按泳道分色」的能力，单测在验它。
        /// </summary>
        private static bool TimelineColourByType
        {
            get { return true; }
        }

        /// <summary>
        /// 块填充的不透明度。夹在 [0.25, 1]：低于 0.25 事件块几乎看不见，
        /// 那不是「看穿」，那是丢掉。
        /// </summary>
        private static float TimelineBlockOpacity
        {
            get
            {
                if (Main.Settings == null)
                {
                    return TimelineEventPalette.DefaultBlockAlpha;
                }

                float value = Main.Settings.TimelineBlockOpacity;
                if (float.IsNaN(value))
                {
                    return TimelineEventPalette.DefaultBlockAlpha;
                }

                if (value < 0.25f)
                {
                    return 0.25f;
                }

                return value > 1f ? 1f : value;
            }
        }

        /// <summary>
        /// 用户手调的类型色相覆盖表。
        ///
        /// 每次取都拿原始文本比一次，变了才重新解析 —— 设置是
        /// `RefreshDataNow` 时才读一遍的，不在每帧路径上，这点字符串比较
        /// 比「改了设置却要重启才生效」便宜得多。
        /// </summary>
        private static TimelinePaletteOverrides TimelineEventHueOverrides
        {
            get
            {
                string text = Main.Settings == null ? null : Main.Settings.TimelineEventColorOverrides;
                if (text == cachedOverridesText && cachedOverridesReady)
                {
                    return cachedOverrides;
                }

                cachedOverridesText = text;
                cachedOverrides = TimelinePaletteOverrides.Parse(text);
                cachedOverridesReady = true;
                return cachedOverrides;
            }
        }

        private static bool TryClassify(LevelEventType eventType, bool isDecoration, out TimelineLane lane)
        {
            lane = TimelineLane.Other;
            if (isDecoration)
            {
                lane = TimelineLane.Decoration;
                return true;
            }
            switch (eventType)
            {
                case LevelEventType.SetSpeed:
                case LevelEventType.Twirl:
                case LevelEventType.Pause:
                case LevelEventType.Hold:
                case LevelEventType.Multitap:
                case LevelEventType.Hide:
                case LevelEventType.ScaleMargin:
                case LevelEventType.ScaleRadius:
                case LevelEventType.TileDimensions:
                case LevelEventType.SetFloorIcon:
                    return false;

                // 轨道类事件以前整条被排除在时间轴之外。它们不播任何东西，
                // 改的是轨道本身——移动、变色、出现消失。做谱时
                // 「这一格轨道动了」和「这一格有个滤镜」一样值得看得见。
                case LevelEventType.MoveTrack:
                case LevelEventType.PositionTrack:
                case LevelEventType.ChangeTrack:
                case LevelEventType.ColorTrack:
                case LevelEventType.AnimateTrack:
                case LevelEventType.RecolorTrack:
                    lane = TimelineLane.Track;
                    return true;

                case LevelEventType.MoveCamera:
                case LevelEventType.ShakeScreen:
                    lane = TimelineLane.Camera;
                    return true;

                case LevelEventType.CustomBackground:
                case LevelEventType.Flash:
                case LevelEventType.SetFilter:
                case LevelEventType.SetFilterAdvanced:
                case LevelEventType.Bloom:
                case LevelEventType.SetPlanetRotation:
                case LevelEventType.ScalePlanets:
                case LevelEventType.SetFrameRate:
                case LevelEventType.ScreenTile:
                case LevelEventType.ScreenScroll:
                case LevelEventType.HallOfMirrors:
                    lane = TimelineLane.Visual;
                    return true;

                case LevelEventType.AddDecoration:
                case LevelEventType.AddText:
                case LevelEventType.SetText:
                case LevelEventType.MoveDecorations:
                case LevelEventType.AddObject:
                case LevelEventType.SetObject:
                case LevelEventType.SetDefaultText:
                case LevelEventType.AddParticle:
                case LevelEventType.SetParticle:
                case LevelEventType.EmitParticle:
                    lane = TimelineLane.Decoration;
                    return true;

                case LevelEventType.SetHitsound:
                case LevelEventType.SetHoldSound:
                case LevelEventType.PlaySound:
                    lane = TimelineLane.Audio;
                    return true;

                case LevelEventType.Checkpoint:
                case LevelEventType.MultiPlanet:
                case LevelEventType.FreeRoam:
                case LevelEventType.FreeRoamTwirl:
                case LevelEventType.FreeRoamRemove:
                case LevelEventType.FreeRoamWarning:
                case LevelEventType.AutoPlayTiles:
                case LevelEventType.KillPlayer:
                    lane = TimelineLane.Gameplay;
                    return true;

                default:
                    lane = TimelineLane.Other;
                    return true;
            }
        }

        /// <summary>
        /// 配色页的一行：类型号、显示名、泳道号。
        ///
        /// **为什么是 struct 而不是直接把枚举递出去**：设置窗口那头只需要
        /// 「有哪些类型、各叫什么、属于哪条泳道」，不该为了这三样去 include
        /// 游戏枚举的细节。泳道用 int（TimelineLane 是私有枚举，递不出去），
        /// 顺序和 LaneAnchorHues 的下标一致。
        /// </summary>
        internal struct TimelinePaletteTypeInfo
        {
            internal int Type;
            /// <summary>枚举名（MoveTrack 这种），即谱面 JSON 里 eventType 的字面量。</summary>
            internal string Key;
            internal string Name;
            internal int Lane;
        }

        /// <summary>
        /// 配色页的固定顺序：**常用的事件在前**，其余按枚举自然顺序接在末尾。
        ///
        /// 这张表是人工判断的结果，不是运行时统计出来的。
        /// 判据是 2026-12-08 对 905 个真实谱面做过的一次性统计（只此一次，读完就删），
        /// 前几名是：MoveTrack 54.6 万、MoveDecorations 51.0 万、MoveCamera 29.6 万、
        /// AddDecoration 20.9 万、SetFilter 18.0 万、Flash 6.8 万、RecolorTrack 6.4 万、
        /// PositionTrack 4.5 万、ColorTrack 4.1 万、AddObject 3.6 万、SetFilterAdvanced 3.2 万。
        /// 统计不能每次启动重跑（要读五百多兆的谱面文本），而这份榜单半年都不会变 ——
        /// 所以结论冻结成表，游戏侧不再有扫描器。
        ///
        /// **表里没列的类型不会被漏掉**：枚举里有、这张表没有的（游戏以后加的新事件），
        /// 按枚举顺序排在末尾 —— 配色页照样能给它挑色。
        /// **表里列了但 TryClassify 说不该上轴的**（SetSpeed 之类）会被跳过，
        /// 所以这张表可以放心按「用得多」的顺序写，不用管时间轴口径。
        /// </summary>
        private static readonly LevelEventType[] PaletteOrder =
        {
            // ── 制谱日常：几乎每个谱都会用到 ──────────────────
            LevelEventType.MoveTrack,
            LevelEventType.MoveDecorations,
            LevelEventType.MoveCamera,
            LevelEventType.AddDecoration,
            LevelEventType.SetFilter,

            // ── 常见 ────────────────────────────────────────
            LevelEventType.Flash,
            LevelEventType.RecolorTrack,
            LevelEventType.PositionTrack,
            LevelEventType.ColorTrack,
            LevelEventType.AddObject,
            LevelEventType.SetFilterAdvanced,
            LevelEventType.Bloom,
            LevelEventType.ShakeScreen,
            LevelEventType.SetObject,
            LevelEventType.SetHitsound,
            LevelEventType.RepeatEvents,
            LevelEventType.PlaySound,
            LevelEventType.CustomBackground,
            LevelEventType.AddText,
            LevelEventType.ScalePlanets,
            LevelEventType.AnimateTrack,
            LevelEventType.SetText,

            // ── 偶尔用到 ────────────────────────────────────
            LevelEventType.AddParticle,
            LevelEventType.EditorComment,
            LevelEventType.HallOfMirrors,
            LevelEventType.SetParticle,
            LevelEventType.SetFrameRate,
            LevelEventType.ScreenTile,
            LevelEventType.Bookmark,
            LevelEventType.EmitParticle,
            LevelEventType.SetPlanetRotation,
            LevelEventType.ScreenScroll,
            LevelEventType.SetConditionalEvents,
            LevelEventType.Checkpoint,
            LevelEventType.SetInputEvent,
            LevelEventType.MultiPlanet,
            LevelEventType.AutoPlayTiles,
            LevelEventType.SetDefaultText,
            LevelEventType.SetHoldSound,

            // ── 冷门 / 特殊玩法 ─────────────────────────────
            LevelEventType.FreeRoam,
            LevelEventType.FreeRoamRemove,
            LevelEventType.FreeRoamTwirl,
            LevelEventType.FreeRoamWarning,
            LevelEventType.ChangeTrack,
            LevelEventType.KillPlayer,
            LevelEventType.CallMethod,
            LevelEventType.AddComponent
        };

        /// <summary>
        /// 时间轴上会出现的事件类型清单 —— 口径就是 TryClassify：
        /// 上不了轴的类型（SetSpeed / Twirl / Pause 之类）这里也一个不列，
        /// 用户在配色页看到的每一项在时间轴上都能找到活的块。
        ///
        /// 顺序走 <see cref="PaletteOrder"/>（常用在前）；表里没有的类型按枚举顺序补在末尾。
        /// </summary>
        internal static List<TimelinePaletteTypeInfo> BuildPaletteTypeList()
        {
            List<TimelinePaletteTypeInfo> list = new List<TimelinePaletteTypeInfo>();
            Dictionary<int, bool> added = new Dictionary<int, bool>();

            for (int i = 0; i < PaletteOrder.Length; i++)
            {
                AppendPaletteType(PaletteOrder[i], added, list);
            }

            // 兜底：枚举里有、顺序表没写的类型（游戏加了新事件就是这样）。
            Array values = Enum.GetValues(typeof(LevelEventType));
            for (int i = 0; i < values.Length; i++)
            {
                AppendPaletteType((LevelEventType)values.GetValue(i), added, list);
            }

            return list;
        }

        private static void AppendPaletteType(LevelEventType type, Dictionary<int, bool> added,
            List<TimelinePaletteTypeInfo> list)
        {
            int key = (int)type;
            if (added.ContainsKey(key))
            {
                // 顺序表里重复写了同一个类型：只认第一次出现的位置。
                return;
            }

            added[key] = true;

            TimelineLane lane;
            if (!TryClassify(type, false, out lane))
            {
                return;
            }

            TimelinePaletteTypeInfo info = new TimelinePaletteTypeInfo();
            info.Type = key;
            info.Key = type.ToString();
            info.Name = GetEventName(type);
            info.Lane = (int)lane;
            list.Add(info);
        }

        /// <summary>按类型号取显示名（配色页刷新时用，和块上的标题同一个来源）。</summary>
        internal static string GetEventDisplayName(int eventType)
        {
            return GetEventName((LevelEventType)eventType);
        }

        private static string GetEventName(LevelEventType eventType)
        {
            string key = "editor." + eventType;
            try
            {
                string localized = RDString.Get(key);
                if (!string.IsNullOrWhiteSpace(localized) && !string.Equals(localized, key, StringComparison.Ordinal))
                {
                    return localized;
                }
            }
            catch
            {
                // Custom or newly introduced events may not have a localization key.
            }
            return eventType.ToString();
        }

        private static string FormatTime(float seconds)
        {
            TimeTextBuilder.Length = 0;
            AppendTime(TimeTextBuilder, Mathf.Max(0f, seconds));
            return TimeTextBuilder.ToString();
        }

        /// <summary>
        /// 时间读数专用的 StringBuilder（`FormatTime` 和"当前 / 总长"那条
        /// 一次性拼接共用）。
        ///
        /// 为什么不每次拼字符串：这个格式每帧都要用，旧实现一次格式化要
        /// new 两个中间字符串、一次拼接再 new 一个——60fps 下就是 12~30KB/s
        /// 的持续 GC 垃圾。`RulerTimeBuilder` 已经是这个先例。
        /// </summary>
        private static readonly System.Text.StringBuilder TimeTextBuilder =
            new System.Text.StringBuilder(24);

        /// <summary>
        /// 把一段秒数按 `mm:ss.000` 追加到 builder 末尾。
        ///
        /// 不用 `minutes.ToString("00")` / `remainder.ToString("00.000")`：
        /// 那两条每次各 new 一个中间字符串，而且 `ToString` 的格式串会吃
        /// 系统区域设置里的小数点符号——时间读数必须固定是 `:` 和 `.`。
        /// 按十进制位直接 Append，零中间分配、符号也固定。
        /// </summary>
        private static void AppendTime(System.Text.StringBuilder builder, float seconds)
        {
            int minutes = Mathf.FloorToInt(seconds / 60f);
            float remainder = seconds - minutes * 60f;
            // 毫秒取整和上面缓存判等用的是同一个换算，两边才对得上。
            // 59.9995 以上会进位成 60.000——旧实现 `ToString("00.000")`
            // 也是这个结果，照旧保留，免得读数在临界点上和以前不一样。
            int milliseconds = Mathf.RoundToInt(remainder * 1000f);
            int wholeSeconds = milliseconds / 1000;
            int fraction = milliseconds % 1000;

            if (minutes < 10)
            {
                builder.Append('0');
            }
            builder.Append(minutes);
            builder.Append(':');
            if (wholeSeconds < 10)
            {
                builder.Append('0');
            }
            builder.Append(wholeSeconds);
            builder.Append('.');
            builder.Append((char)('0' + fraction / 100));
            builder.Append((char)('0' + fraction / 10 % 10));
            builder.Append((char)('0' + fraction % 10));
        }

        private static readonly System.Text.StringBuilder RulerTimeBuilder =
            new System.Text.StringBuilder(8);

        private Image CreateImage(string name, RectTransform parent, float x, float y, float width, float height, Color color)
        {
            RectTransform rect = CreateRect(name, parent, x, y, width, height);
            Image image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        /// <summary>
        /// 圆角矩形。**用矢量绘制，不再拿贴图九宫格拉伸。**
        ///
        /// 原来这里挂一张 32×32 的 `roundedSprite` 做 Sliced 拉伸，半径写死
        /// 7 像素 —— 大面板的角显得钝、小控件的角显得圆，而且贴图在非整数
        /// 像素位置会糊边。这些正是界面「有像素感」的来源。
        ///
        /// 现在交给 `UiShapeGraphic`：按实际宽高现算圆角几何，半径按控件
        /// 短边自动分档（见 `UiRadius.ForSize`）。返回类型放宽成 `Graphic`
        /// 就够了 —— 调用方只用 `color` / `raycastTarget` / `targetGraphic`，
        /// 全是基类成员。
        /// </summary>
        private Graphic CreateRoundedImage(string name, RectTransform parent,
            float x, float y, float width, float height, Color color)
        {
            RectTransform rect = CreateRect(name, parent, x, y, width, height);
            UiShapeGraphic shape = rect.gameObject.AddComponent<UiShapeGraphic>();
            shape.color = color;
            shape.BeginShapes();
            shape.AddRoundedRect(new Rect(0f, 0f, width, height),
                UiRadius.ForSize(Mathf.Min(width, height)),
                Color.white, Color.clear, 0f);
            shape.SubmitShapes();
            return shape;
        }

        private readonly Dictionary<long, Texture2D> chevronTextures = new Dictionary<long, Texture2D>();
        private readonly Dictionary<long, Sprite> chevronSprites = new Dictionary<long, Sprite>();

        /// <summary>
        /// A downward chevron drawn into a texture: two strokes meeting at the bottom centre.
        /// Drawn rather than typed, because the workbench font has no arrow glyph.
        ///
        /// The stroke is measured against the hint's real width in pixels, so it keeps the same
        /// drawn thickness however far the timeline is zoomed. Baking one sprite would make the
        /// stroke thin out at high zoom and fatten at low zoom, because the sprite is stretched
        /// across a fixed-time hint rather than a fixed-width one.
        /// </summary>

        /// <summary>
        /// A downward chevron drawn into a texture: two strokes meeting at the bottom centre.
        /// Drawn rather than typed, because the workbench font has no arrow glyph.
        ///
        /// The stroke is measured against the hint's real width in pixels, so it keeps the same
        /// drawn thickness however far the timeline is zoomed. Baking one sprite would make the
        /// stroke thin out at high zoom and fatten at low zoom, because the sprite is stretched
        /// across a fixed-time hint rather than a fixed-width one.
        /// </summary>
        private Sprite GetChevronSprite(float hintPixels, float hintHeight)
        {
            int width = Mathf.Clamp(Mathf.RoundToInt(hintPixels), 8, 128);
            int height = Mathf.Clamp(Mathf.RoundToInt(hintHeight), 3, 64);
            // 2px stroke, no matter the size. Scaled by the box the arrow has been given instead
            // it would ride the aspect: two source pixels on the diagonal cover 2*sqrt(2) of
            // vertical, so a thin box fattens the stroke and a tall one starves it.
            const float halfStroke = 1f;
            long key = (long)width * 10000L + height;

            Sprite cached;
            if (chevronSprites.TryGetValue(key, out cached) && cached != null)
            {
                return cached;
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
            {
                name = "ADOFAIEditorStudio.Chevron",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float d1 = DistanceToSegment(px, py, 0f, height * 0.80f, width * 0.5f, height * 0.20f);
                    float d2 = DistanceToSegment(px, py, width, height * 0.80f, width * 0.5f, height * 0.20f);
                    float d = Mathf.Min(d1, d2);
                    byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(halfStroke - d + 0.5f) * 255f);
                    pixels[y * width + x] = new Color32(255, 255, 255, alpha);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);

            Sprite sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.HideAndDontSave;

            chevronTextures[key] = texture;
            chevronSprites[key] = sprite;
            return sprite;
        }

        private static float DistanceToSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax;
            float vy = by - ay;
            float wx = px - ax;
            float wy = py - ay;
            float len2 = vx * vx + vy * vy;
            float t = len2 <= 0.0001f ? 0f : Mathf.Clamp01((wx * vx + wy * vy) / len2);
            float dx = wx - vx * t;
            float dy = wy - vy * t;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private Sprite CreateRoundedSprite()
        {
            const int size = 32;
            const float radius = 7f;
            roundedTexture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "ADOFAIEditorStudio.RoundedRect",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float nearestX = Mathf.Clamp(px, radius, size - radius);
                    float nearestY = Mathf.Clamp(py, radius, size - radius);
                    float distance = Vector2.Distance(new Vector2(px, py), new Vector2(nearestX, nearestY));
                    byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(radius + 0.5f - distance) * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }
            roundedTexture.SetPixels32(pixels);
            roundedTexture.Apply(false, true);

            Sprite sprite = Sprite.Create(
                roundedTexture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(8f, 8f, 8f, 8f)
            );
            sprite.name = "ADOFAIEditorStudio.RoundedRect";
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        /// <summary>
        /// 空心圆角矩形，用来给选中的事件描一圈白边。
        ///
        /// 和 CreateRoundedSprite 同一套距离场算法，区别只在内侧：
        /// 距离落在 [radius - thickness, radius] 之间的像素才不透明，
        /// 中间挖空。这样它就是一条固定粗细的环，拉伸到任意块宽都不会
        /// 把边框拉粗——块宽由事件时长决定，能相差几十倍。
        ///
        /// 九宫格边界取 8，和圆角半径 7 对齐，于是只有四角和四边的
        /// 一小段被拉伸，圆角始终是圆的。
        /// </summary>
        private Sprite CreateOutlineSprite()
        {
            const int size = 32;
            const float radius = 7f;
            const float thickness = 2.4f;
            outlineTexture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "ADOFAIEditorStudio.OutlineRect",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float nearestX = Mathf.Clamp(px, radius, size - radius);
                    float nearestY = Mathf.Clamp(py, radius, size - radius);
                    float distance = Vector2.Distance(new Vector2(px, py), new Vector2(nearestX, nearestY));
                    // 只有贴着边缘那一圈带宽度的像素保留，其余全透明。
                    float coverage = Mathf.Min(radius + 0.5f - distance, distance - (radius - thickness));
                    byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(coverage) * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }
            outlineTexture.SetPixels32(pixels);
            outlineTexture.Apply(false, true);

            Sprite sprite = Sprite.Create(
                outlineTexture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(8f, 8f, 8f, 8f)
            );
            sprite.name = "ADOFAIEditorStudio.OutlineRect";
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        /// <summary>
        /// Toggles both view locks together.
        ///
        /// They are exposed as one control because the useful states are "the preview shows what
        /// the chart says" and "let me look around", and having position and zoom disagree left
        /// an ambiguous middle state that only produced confusion.
        /// </summary>

        /// <summary>
        /// Toggles both view locks together.
        ///
        /// They are exposed as one control because the useful states are "the preview shows what
        /// the chart says" and "let me look around", and having position and zoom disagree left
        /// an ambiguous middle state that only produced confusion.
        /// </summary>
        /// <summary>
        /// 切换「选中事件时是否跟随跳转」。
        ///
        /// 关闭时点事件只选中、不挪画面，适合连续改一批事件的参数；
        /// 打开时点哪跳哪，适合顺着谱面逐个检查。
        /// </summary>
        internal void ToggleSelectionFollow()
        {
            if (Main.Settings == null)
            {
                return;
            }

            Main.Settings.FollowSelectionOnClick = !Main.Settings.FollowSelectionOnClick;
            Main.SaveSettings();
        }

        /// <summary>
        /// 定位模式：预览画面里点轨道，播放头立刻跳到那一格。
        ///
        /// 开关只改一个设置项 —— 真正的跳转挂在 `SelectFloor` 补丁那条路上
        /// （点轨道 → 原生 `SelectFloor` → `EditorPlaybackBridge.OnFloorSelected`
        /// → `FollowSelectedFloor(force: 定位模式)`），所以这里没有第二套拾取逻辑。
        /// </summary>
        internal void ToggleLocateOnTrackClick()
        {
            if (Main.Settings == null)
            {
                return;
            }

            Main.Settings.LocateOnTrackClick = !Main.Settings.LocateOnTrackClick;
            Main.SaveSettings();
            if (Main.Overlay != null)
            {
                Main.Overlay.SetTransientStatus(Main.Settings.LocateOnTrackClick
                    ? "定位：开（点轨道跳画面，Ctrl+J）"
                    : "定位：关（Ctrl+J）");
            }
        }

        /// <summary>
        /// 把视图横向滚到播放头位置（一次性动作，取代原来的「自动翻页」开关）。
        ///
        /// 落点放在视口左侧 1/3 处 —— 这样"跳过去"之后，播放头右侧还留着
        /// 大部分可看的空间。
        /// </summary>
        internal void LocateToPlayhead()
        {
            if (!viewInitialized || pixelsPerSecond <= 0f)
            {
                return;
            }
            float current = PlayheadSeconds;
            if (followMode == TimelineFollowMode.CenteredPlayhead)
            {
                // 固定播放头：按下定位直接摆正到播放头。
                viewGliding = false;
                viewStartTime = TimelineViewportNavigation.CenteredPlayheadViewStart(
                    current, bodyWidth, EffectivePixelsPerSecond);
            }
            else
            {
                // **滑过去，不是瞬移** —— 瞬移在长谱面上很容易丢失方位感。
                viewGlideTarget = current - bodyWidth * 0.34f
                    / Mathf.Max(1f, EffectivePixelsPerSecond);
                viewGliding = true;
            }
            MarkManualNavigation();
            if (Main.Overlay != null)
            {
                Main.Overlay.SetTransientStatus(
                    "已定位到播放头 " + current.ToString("0.000") + "s");
            }
        }

        /// <summary>
        /// 吸附开关的图标：两块一样大的圆角方块中间夹一条对齐线。
        ///
        /// 开：两块**吸在一起**，中间那条线正好落在它们的接缝上，方块染强调色。
        /// 关：两块**分开**，中间留出明显的缝。
        /// 两态的差别是"缝的有无"，比换个符号更容易一眼认出来。
        /// </summary>
        private static Sprite CreateSnapDragSprite(bool on)
        {
            const int w = 32;
            const int h = 28;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            var px = new Color32[w * h];

            const float cx = 16f;
            const float cy = 14f;

            void FillRoundedRect(float left, float top, float right, float bottom, float radius)
            {
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        float pxc = x + 0.5f;
                        float pyc = y + 0.5f;
                        // 到圆角矩形边界的距离：把采样点夹进"核心矩形"
                        // 之后剩下的偏移，就是到最近圆角中心的距离。
                        float qx = Mathf.Clamp(pxc, left + radius, right - radius);
                        float qy = Mathf.Clamp(pyc, top + radius, bottom - radius);
                        float dx = pxc - qx;
                        float dy = pyc - qy;
                        float a = Mathf.Clamp01(radius + 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                        if (a <= 0f)
                        {
                            continue;
                        }
                        int o = y * w + x;
                        byte v = (byte)Mathf.RoundToInt(a * 255f);
                        if (v > px[o].a)
                        {
                            px[o] = new Color32(255, 255, 255, v);
                        }
                    }
                }
            }

            void FillDisc(float cx0, float cy0, float radius)
            {
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        float dx = x + 0.5f - cx0;
                        float dy = y + 0.5f - cy0;
                        float a = Mathf.Clamp01(radius + 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                        if (a <= 0f)
                        {
                            continue;
                        }
                        int o = y * w + x;
                        byte v = (byte)Mathf.RoundToInt(a * 255f);
                        if (v > px[o].a)
                        {
                            px[o] = new Color32(255, 255, 255, v);
                        }
                    }
                }
            }

            // 两块方块。开态两块贴在一起（缝隙 1px，视觉上就是一条接缝线），
            // 关态拉开 7px。方块本身够大够圆，缩到 18px 显示时不会糊成一坨。
            const float gapOpen = 1.5f;
            const float gapClosed = 7f;
            float gap = on ? gapOpen : gapClosed;
            const float boxW = 8.5f;
            const float boxH = 15f;

            FillRoundedRect(cx - gap - boxW, cy - boxH * 0.5f, cx - gap, cy + boxH * 0.5f, 2.6f);
            FillRoundedRect(cx + gap, cy - boxH * 0.5f, cx + gap + boxW, cy + boxH * 0.5f, 2.6f);

            // 对齐线。开态它落在接缝上（就是那条缝本身），关态则穿在两块
            // 中间的空隙里——两种情况下它都在"本该吸合的位置"，所以
            // 用户看的是方块有没有贴上去。
            FillDisc(cx, cy, 1.7f);
            FillRoundedRect(cx - 0.9f, 2f, cx + 0.9f, cy - 3f, 0.9f);
            FillRoundedRect(cx - 0.9f, cy + 3f, cx + 0.9f, h - 2f, 0.9f);

            tex.SetPixels32(px);
            tex.Apply(false, true);
            Sprite sprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, w, h),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        private void ApplySnapDragIcon()
        {
            if (snapDragButton == null)
            {
                return;
            }
            TextMeshProUGUI label = snapDragButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = string.Empty;
            }
            Transform existing = snapDragButton.transform.Find("SnapDragIcon");
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
            if (snapDragSprite != null)
            {
                UnityEngine.Object.Destroy(snapDragSprite);
            }

            bool on = Main.Settings == null || Main.Settings.SnapTimelineDrag;
            snapDragSprite = CreateSnapDragSprite(on);
            Image icon = CreateImage("SnapDragIcon", snapDragButton.GetComponent<RectTransform>(),
                5f, 6f, 18f, 16f, on ? Palette.Accent : TextMuted);
            icon.sprite = snapDragSprite;
            icon.raycastTarget = false;
        }

        private void ToggleSnapDrag()
        {
            if (Main.Settings == null)
            {
                return;
            }
            Main.Settings.SnapTimelineDrag = !Main.Settings.SnapTimelineDrag;
            ApplySnapDragIcon();
            // 时间轴自己没有状态栏，摘要列每秒都会被 UpdateSummary 覆写，
            // 所以借工作台页眉那行读数报一下开关状态。
            if (owner != null)
            {
                owner.SetSceneSelectionStatus(
                    Main.Settings.SnapTimelineDrag ? "拖动吸附：开" : "拖动吸附：关");
            }
        }

        /// <summary>图标按钮：清掉文字、塞一张自绘图标，并挂上悬停提示。</summary>
        private Button CreateIconButton(string name, RectTransform parent, float x,
            float width, Sprite sprite, Color tint, System.Action action, string tip)
        {
            Button button = CreateButton(name, parent, x, 7f, width, 29f,
                string.Empty, delegate { action(); });
            HideButtonLabel(button);
            Image icon = CreateImage("Icon", button.GetComponent<RectTransform>(),
                4f, 6f, width - 8f, 16f, tint);
            icon.sprite = sprite;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            UiHoverTip.Attach(button, tip);
            return button;
        }

        /// <summary>车道筛选按钮的图标/颜色每帧对齐一次（切车道、数据刷新都会变）。</summary>
        private void RefreshLaneButtons()
        {
            for (int i = 0; i < laneButtons.Count && i < laneIcons.Count; i++)
            {
                Image icon = laneIcons[i];
                if (icon == null)
                {
                    continue;
                }
                Color wanted = IsLaneVisible(i) ? Palette.Accent : TextSecondary;
                if (icon.color != wanted)
                {
                    icon.color = wanted;
                }
                Sprite sprite = GetLaneIcon(i);
                if (sprite != null && icon.sprite != sprite)
                {
                    icon.sprite = sprite;
                }
            }
        }

        /// <summary>回到开头：一条竖线 + 向左的三角。</summary>
        private static Sprite CreateRewindSprite()
        {
            const int w = 24;
            const int h = 22;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];
            Color32 on = new Color32(255, 255, 255, 255);
            Color32 off = new Color32(0, 0, 0, 0);
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = off;
            }

            int midY = h / 2;
            for (int y = 4; y < h - 4; y++)
            {
                for (int x = 4; x <= 5; x++)
                {
                    px[y * w + x] = on;
                }
            }
            for (int i = 0; i <= 7; i++)
            {
                for (int t = -i; t <= i; t++)
                {
                    int x = 16 - i;
                    int y = midY + t;
                    if (x >= 0 && x < w && y >= 0 && y < h)
                    {
                        px[y * w + x] = on;
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply();
            tex.filterMode = FilterMode.Bilinear;
            return Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>缩小：一条横杠。</summary>
        private static Sprite CreateMinusSprite()
        {
            const int w = 24;
            const int h = 22;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];
            Color32 on = new Color32(255, 255, 255, 255);
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = new Color32(0, 0, 0, 0);
            }
            int midY = h / 2;
            for (int x = 5; x <= 18; x++)
            {
                px[(midY - 1) * w + x] = on;
                px[midY * w + x] = on;
            }
            tex.SetPixels32(px);
            tex.Apply();
            tex.filterMode = FilterMode.Bilinear;
            return Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>放大：一个加号。</summary>
        private static Sprite CreatePlusSprite()
        {
            const int w = 24;
            const int h = 22;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];
            Color32 on = new Color32(255, 255, 255, 255);
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = new Color32(0, 0, 0, 0);
            }
            int midY = h / 2;
            int midX = w / 2;
            for (int x = 5; x <= 18; x++)
            {
                px[(midY - 1) * w + x] = on;
                px[midY * w + x] = on;
            }
            for (int y = 4; y <= h - 5; y++)
            {
                px[y * w + (midX - 1)] = on;
                px[y * w + midX] = on;
            }
            tex.SetPixels32(px);
            tex.Apply();
            tex.filterMode = FilterMode.Bilinear;
            return Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>
        /// 把事件面板的按钮喂给画布。
        ///
        /// **坐标复用 `LayoutPaletteRows` 那套**：它已经把「按分类分行、
        /// 放不下就换行」算好了，并且把结果写进了每个 `paletteButtons` 的
        /// RectTransform。这里直接读那些位置 —— 不重算，免得两处公式迟早分叉。
        /// </summary>
        private void FeedToolkitPalette()
        {
            if (toolkitCanvas == null)
            {
                return;
            }
            toolkitCanvas.BeginPalette();
            for (int i = 0; i < paletteButtons.Count; i++)
            {
                Button button = paletteButtons[i];
                if (button == null)
                {
                    continue;
                }
                RectTransform rect = button.GetComponent<RectTransform>();
                if (rect == null)
                {
                    continue;
                }
                string name = i < paletteEntries.Count ? PaletteSlotName(i) : null;
                Sprite icon = i < paletteIcons.Count && paletteIcons[i] != null
                    ? paletteIcons[i].sprite : null;
                toolkitCanvas.AddPaletteButton(
                    i < paletteTypes.Count ? paletteTypes[i].ToString() : string.Empty,
                    rect.anchoredPosition.x, -rect.anchoredPosition.y,
                    rect.sizeDelta.x, rect.sizeDelta.y,
                    icon, name);
                // 喂完把 uGUI 那颗藏掉 —— 视觉和点击都在画布上了。
                if (button.gameObject.activeSelf)
                {
                    button.gameObject.SetActive(false);
                }
            }
            toolkitCanvas.SubmitPalette();
        }

        /// <summary>
        /// 刷新那两颗按钮的图标：左边那颗是开关（开 = 强调色、关 = 弱化色），
        /// 右边那颗是「定位到播放头」的一次性动作（恒为主文字色）。
        /// 键盘（Ctrl+J / Ctrl+K）也能触发，所以放在 Update 里跑。
        /// </summary>
        /// <summary>
        /// 把标题行那排图标按钮喂给 UI Toolkit 画布。
        ///
        /// **位置/图标/染色/开关态全在这里算**，画布只摆元素、吃点击。
        /// 这和事件块同一个切法：uGUI 那边的图标工厂（`CreateFollowModeSprite`
        /// 之类）一个都不用改可见性，状态读的还是同一批字段。
        ///
        /// 点击回来落到 <see cref="OnToolkitHeaderButton"/>，按 key 分发。
        /// </summary>
        private void FeedToolkitHeaderButtons()
        {
            if (toolkitCanvas == null)
            {
                return;
            }
            toolkitCanvas.BeginHeaderButtons();

            // **左侧那几颗模式开关。** 用户 2026-11-29 要求整行缩小：
            // 按钮 32x29 → 28x26，步进 36 → 34，起点 136 → 108。
            const float rowY = 5f;
            const float btnW = 28f;
            const float btnH = 26f;
            const float step = 34f;
            float btnX = 108f;
            AddToolkitHeaderButton("followMode", btnX, rowY, btnW, btnH, followModeSprite,
                followMode == TimelineFollowMode.CenteredPlayhead ? Palette.Accent : TextMuted,
                "固定播放头：开 = 播放头钉在正中、内容从中间滑过；关 = 视图归你手动滚");
            btnX += step;
            AddToolkitHeaderButton("selectionFollow", btnX, rowY, btnW, btnH, selectionFollowSprite,
                Main.Settings != null && Main.Settings.FollowSelectionOnClick
                    ? Palette.Accent : TextMuted,
                "点事件跟随：在时间轴上点事件块，画面 1 秒内加速走过去");
            btnX += step;
            AddToolkitHeaderButton("snapDrag", btnX, rowY, btnW, btnH, snapDragSprite,
                Main.Settings == null || Main.Settings.SnapTimelineDrag
                    ? Palette.Accent : TextMuted,
                "拖动吸附：拖块时吸附到格边界");
            btnX += step + 4f;
            AddToolkitHeaderButton("locate", btnX, rowY, btnW, btnH, locateSprite,
                Main.Settings != null && Main.Settings.LocateOnTrackClick
                    ? Palette.Accent : TextMuted,
                "点轨道跟随：在预览里点轨道，画面 1 秒内加速走过去（Ctrl+J）");
            btnX += step;
            AddToolkitHeaderButton("locatePlayhead", btnX, rowY, btnW, btnH, locatePlayheadSprite,
                TextSecondary,
                "定位到播放头：把时间轴横向滚到播放头位置（Ctrl+K）");
            btnX += step;
            AddToolkitHeaderButton("viewLock", btnX, rowY, btnW, btnH, viewLockSprite,
                Main.Settings != null && Main.Settings.LockPreviewPosition
                    ? Palette.Accent : TextSecondary,
                "视图锁：锁住预览的相机位置和缩放");
            btnX += step;
            // **分组铅笔。** 和 uGUI 那颗同一个开关、同一个图标
            // （`UiTimelineModuleIcon.Get()` 自己带缓存，不用在这里再存一份）。
            // 2026-12-11 收尾：入口关闭，和 uGUI 一样由 `ModulePencilEntryEnabled` 控制。
            if (ModulePencilEntryEnabled)
            {
                AddToolkitHeaderButton("modulePencil", btnX, rowY, btnW, btnH,
                    UiTimelineModuleIcon.Get(),
                    modulePencilActive ? Palette.Accent : TextSecondary,
                    "分组铅笔：在时间轴上画一圈，把圈里的块归成一个模块");
            }

            // 右边三颗没有开/关态，图标惰性造一次。
            if (zoomInSprite == null)
            {
                zoomInSprite = CreatePlusSprite();
            }
            if (zoomOutSprite == null)
            {
                zoomOutSprite = CreateMinusSprite();
            }
            if (rewindSprite == null)
            {
                rewindSprite = CreateRewindSprite();
            }

            // **右侧从右往左排**：缩放 +/− → 回到开头。公式和 uGUI 版一致。
            const float stepSize = 28f;
            float zoomInX = HeaderBarWidth - 16f - stepSize;
            float zoomOutX = zoomInX - 4f - stepSize;
            float rewindX = zoomOutX - 16f - 28f;
            AddToolkitHeaderButton("zoomIn", zoomInX, rowY, stepSize, btnH, zoomInSprite, TextSecondary, "放大");
            AddToolkitHeaderButton("zoomOut", zoomOutX, rowY, stepSize, btnH, zoomOutSprite, TextSecondary, "缩小");
            AddToolkitHeaderButton("goToStart", rewindX, rowY, 28f, btnH, rewindSprite, TextSecondary, "回到开头");

            // **车道筛选那七颗**，接在缩放读数左边。
            const float laneSize = 26f;
            const float laneGap = 4f;
            float lanesWidth = LaneCount * laneSize + (LaneCount - 1) * laneGap;
            float zoomTextX = rewindX - 12f - 52f;
            float lanesX = zoomTextX - 20f - lanesWidth;
            for (int lane = 0; lane < LaneCount; lane++)
            {
                AddToolkitHeaderButton("lane" + lane,
                    lanesX + lane * (laneSize + laneGap), rowY, laneSize, btnH,
                    GetLaneIcon(lane),
                    IsLaneVisible(lane) ? Palette.Accent : TextSecondary,
                    "筛选：显示 / 隐藏这一类");
            }

            toolkitCanvas.SubmitHeaderButtons();
        }

        private void AddToolkitHeaderButton(string key, float left, float top,
            float width, float height, Sprite sprite, Color tint, string tip)
        {
            if (toolkitCanvas == null)
            {
                return;
            }
            bool active = tint == Palette.Accent;
            toolkitCanvas.AddHeaderButton(key, left, top, width, height, sprite, tint, active, tip);
        }

        /// <summary>画布回来的一次点击：按 key 分发到原来的处理函数。</summary>
        private void OnToolkitHeaderButton(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }
            if (key.StartsWith("lane", StringComparison.Ordinal))
            {
                int lane;
                if (int.TryParse(key.Substring(4), out lane))
                {
                    ToggleLane(lane);
                }
                return;
            }
            switch (key)
            {
                case "followMode":
                    ToggleFollowMode();
                    break;
                case "selectionFollow":
                    ToggleSelectionFollow();
                    break;
                case "snapDrag":
                    ToggleSnapDrag();
                    break;
                case "locate":
                    ToggleLocateOnTrackClick();
                    break;
                case "locatePlayhead":
                    LocateToPlayhead();
                    break;
                case "viewLock":
                    ToggleViewLock();
                    break;
                case "modulePencil":
                    ToggleModulePencil();
                    break;
                case "zoomIn":
                    ZoomAtCenter(1.25f);
                    break;
                case "zoomOut":
                    ZoomAtCenter(0.8f);
                    break;
                case "goToStart":
                    ReturnToStart();
                    break;
            }
            RefreshFeatureButtons();
            RefreshLaneButtons();
        }

        private void RefreshFeatureButtons()
        {
            bool locate = Main.Settings != null && Main.Settings.LocateOnTrackClick;

            if (locateIcon != null)
            {
                if (locateSprite == null)
                {
                    locateSprite = CreateLocateSprite();
                }
                if (locateIcon.sprite != locateSprite)
                {
                    locateIcon.sprite = locateSprite;
                }
                Color wanted = locate ? Palette.Accent : Palette.TextMuted;
                if (locateIcon.color != wanted)
                {
                    locateIcon.color = wanted;
                }
            }

            if (locatePlayheadIcon != null)
            {
                if (locatePlayheadSprite == null)
                {
                    // 同一枚定位针 + 针尖下一条横线：和跳转按钮成对，
                    // 但一眼能看出这颗是“定位到播放头”。
                    locatePlayheadSprite = CreateLocatePlayheadIconSprite();
                }
                if (locatePlayheadIcon.sprite != locatePlayheadSprite)
                {
                    locatePlayheadIcon.sprite = locatePlayheadSprite;
                }
                // 一次性动作，没有开/关状态 —— 恒为次要文字色（中性灰）。
                // **不能用 TextPrimary**：那是正文的暖橙，图标用它会显得"已激活"，
                // 和旁边那些真正有开关状态的按钮混成一片。
                if (locatePlayheadIcon.color != TextSecondary)
                {
                    locatePlayheadIcon.color = TextSecondary;
                }
            }
        }

        private static void HideButtonLabel(Button button)
        {
            if (button == null)
            {
                return;
            }
            TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = string.Empty;
            }
        }

        /// <summary>定位图标：一个靶环 + 中心点 + 四个刻度。</summary>
        private static Sprite CreateLocateSprite()
        {
            const int w = 24;
            const int h = 22;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];
            Color32 on = new Color32(255, 255, 255, 255);
            Color32 off = new Color32(0, 0, 0, 0);
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = off;
            }

            float cx = (w - 1) * 0.5f;
            float cy = (h - 1) * 0.5f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = x - cx;
                    float dy = y - cy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    // 环：7±1
                    if (Mathf.Abs(dist - 7f) <= 1f)
                    {
                        px[y * w + x] = on;
                    }
                    // 中心点
                    if (dist <= 1.6f)
                    {
                        px[y * w + x] = on;
                    }
                    // 四个刻度
                    if ((Mathf.Abs(dx) <= 0.6f && Mathf.Abs(dy) >= 9f)
                        || (Mathf.Abs(dy) <= 0.6f && Mathf.Abs(dx) >= 9f))
                    {
                        px[y * w + x] = on;
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply();
            tex.filterMode = FilterMode.Bilinear;
            return Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>
        /// 「点事件跟随」的图标：**一个事件块（横条）+ 指着它的指针**。
        ///
        /// 原来的图标是"准星 + 四角括弧"，和旁边那颗「点轨道跟随」（真准星）
        /// 几乎一样，两颗按钮并排时根本分不出谁是谁。现在画的是触发对象本身：
        /// 指针尖头**贴着**横条 = 开，**留一道缝** = 关。
        /// </summary>
        private static Sprite CreateEventFollowSprite(bool follow)
        {
            const int w = 32;
            const int h = 28;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];

            void Plot(int x, int y, float alpha)
            {
                if (x < 0 || y < 0 || x >= w || y >= h || alpha <= 0f)
                {
                    return;
                }
                int index = y * w + x;
                byte value = (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255f);
                if (value > px[index].a)
                {
                    px[index] = new Color32(255, 255, 255, value);
                }
            }

            // 事件块：一条圆角横条
            const float left = 5f;
            const float right = 27f;
            const float top = 4f;
            const float bottom = 12f;
            const float corner = 2.5f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float cx = x + 0.5f;
                    float cy = y + 0.5f;
                    if (cx < left || cx > right || cy < top || cy > bottom)
                    {
                        // 圆角外侧：按到圆心的距离给抗锯齿
                        float dx = Mathf.Max(0f, Mathf.Max(left + corner - cx, cx - (right - corner)));
                        float dy = Mathf.Max(0f, Mathf.Max(top + corner - cy, cy - (bottom - corner)));
                        float outside = Mathf.Sqrt(dx * dx + dy * dy);
                        Plot(x, y, Mathf.Clamp01(corner - outside + 0.5f));
                    }
                    else
                    {
                        Plot(x, y, 1f);
                    }
                }
            }

            // 指针：向下的实心箭头。开着的时候尖头贴住横条，关着留 3.5px 缝。
            float gap = follow ? 0f : 3.5f;
            float tipY = bottom + 1.5f + gap;
            float baseY = tipY + 7f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float cx = x + 0.5f;
                    float cy = y + 0.5f;
                    if (cy < tipY - 0.5f || cy > baseY + 0.5f)
                    {
                        continue;
                    }
                    float t = Mathf.InverseLerp(tipY, baseY, cy);
                    float half = Mathf.Lerp(0.7f, 4.4f, t);
                    Plot(x, y, Mathf.Clamp01(half - Mathf.Abs(cx - 16f) + 0.5f));
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false, true);
            Sprite sprite = Sprite.Create(tex, new Rect(0f, 0f, w, h),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        /// <summary>刷新「固定播放头」那颗按钮的图标：开 = 强调色，关 = 弱化色。</summary>
        private void ApplyFollowModeIcon()
        {
            if (followModeButton == null)
            {
                return;
            }
            HideButtonLabel(followModeButton);
            Transform existing = followModeButton.transform.Find("FollowIcon");
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
            if (followModeSprite != null)
            {
                UnityEngine.Object.Destroy(followModeSprite);
            }
            bool centered = followMode == TimelineFollowMode.CenteredPlayhead;
            followModeSprite = CreateFollowModeSprite(centered);
            Image icon = CreateImage("FollowIcon", followModeButton.GetComponent<RectTransform>(),
                5f, 6f, 18f, 16f, centered ? Palette.Accent : TextMuted);
            icon.sprite = followModeSprite;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
        }

        /// <summary>
        /// 图标：一条竖线（播放头）+ 两侧内容条。
        /// 关 = 内容条靠右（自由滚动）；开 = 内容条在竖线两侧（居中）。
        /// </summary>
        private static Sprite CreateFollowModeSprite(bool centered)
        {
            const int w = 32;
            const int h = 28;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            Color32[] px = new Color32[w * h];

            void Fill(int x0, int y0, int x1, int y1)
            {
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        if (x < 0 || y < 0 || x >= w || y >= h)
                        {
                            continue;
                        }
                        px[y * w + x] = new Color32(255, 255, 255, 255);
                    }
                }
            }

            // 播放头竖线
            Fill(15, 4, 16, 23);
            // 内容条：开 → 左右各一条；关 → 只在右侧
            Fill(6, 9, 13, 11);
            Fill(6, 16, 13, 18);
            Fill(18, 9, 25, 11);
            Fill(18, 16, 25, 18);
            if (!centered)
            {
                // 关：把左边两条擦掉，只留右边
                for (int y = 9; y <= 18; y++)
                {
                    for (int x = 6; x <= 13; x++)
                    {
                        px[y * w + x] = new Color32(0, 0, 0, 0);
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false, true);
            Sprite sprite = Sprite.Create(tex, new Rect(0f, 0f, w, h),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        private void ApplySelectionFollowIcon()
        {
            if (selectionFollowButton == null)
            {
                return;
            }
            TextMeshProUGUI label = selectionFollowButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = string.Empty;
            }
            Transform existing = selectionFollowButton.transform.Find("SelectionFollowIcon");
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
            if (selectionFollowSprite != null)
            {
                UnityEngine.Object.Destroy(selectionFollowSprite);
            }
            bool on = Main.Settings != null && Main.Settings.FollowSelectionOnClick;
            selectionFollowSprite = CreateEventFollowSprite(on);
            Image icon = CreateImage("SelectionFollowIcon", selectionFollowButton.GetComponent<RectTransform>(),
                5f, 6f, 18f, 16f, TextSecondary);
            icon.sprite = selectionFollowSprite;
            icon.raycastTarget = false;
        }

        private void ToggleViewLock()
        {
            if (Main.Settings == null)
            {
                return;
            }

            bool locked = !(Main.Settings.LockPreviewPosition && Main.Settings.LockPreviewZoom);
            Main.Settings.LockPreviewPosition = locked;
            Main.Settings.LockPreviewZoom = locked;

            if (locked)
            {
                // Snap back rather than waiting for the per-frame enforcement, so the click has
                // a visible effect even when nothing is currently pressing the view around.
                EditorPlaybackBridge.ResetPreviewZoom();
                CameraPreviewDomain.ResetUserPan();
            }

            EditorPlaybackBridge.ApplyPreviewPositionLock(locked);
            ApplyViewLockIcon();
            Main.SaveSettings();
        }

        /// <summary>
        /// Repaints the padlock for the current lock state. Both settings are kept in step by
        /// ToggleViewLock, so either one tells the whole story.
        /// </summary>

        // ---------------------------------------------------------------- 放置事件面板

        /// <summary>第二行顶部相对面板顶部的偏移。第一行占 0..34，这里接在后面。</summary>
        private const float PaletteRowY = 36f;
        /// <summary>事件按钮之间的间隔。</summary>
        private const float PaletteGap = 2f;
        /// <summary>不同分类之间额外留出的间隔——分组靠它读出来。</summary>
        private const float PaletteMinGroupGap = 12f;
        /// <summary>按钮最大边长。事件面板保持这个尺寸，放不下就换行。</summary>
        /// <summary>
        /// 事件按钮边长。用户 2026-11-29 要求整行缩小，26 → 20。
        /// **再小就认不出图标了** —— 游戏自带的图标是位图，
        /// 缩到 20 以下只剩一团色块。
        /// </summary>
        private const float PaletteMaxButtonSize = 20f;
        /// <summary>第二行左右两边各留的空。</summary>
        private const float PaletteMargin = 12f;

        private readonly List<Button> paletteButtons = new List<Button>();
        private readonly List<Image> paletteIcons = new List<Image>();
        private readonly List<LevelEventType> paletteTypes = new List<LevelEventType>();
        private bool paletteBuilt;

        internal LevelEventType PaletteSlotType(int index)
        {
            return index >= 0 && index < paletteEntries.Count
                ? paletteEntries[index]
                : LevelEventType.None;
        }

        /// <summary>槽位对应的中文事件名（做悬停提示）。</summary>
        internal string PaletteSlotName(int index)
        {
            LevelEventType type = PaletteSlotType(index);
            return type == LevelEventType.None ? null : GetEventName(type);
        }

        /// <summary>
        /// 第二行的放置事件面板：按分类分组，所有可用事件平铺在一行里。
        ///
        /// 原版是「一排分类页签 + 一页按钮 + 翻页」，那是因为它的面板窄。
        /// 这里时间轴的宽度足够铺下全部六十来个事件，所以不做分页——直接一行
        /// 铺到底、分类之间留大间隔，找事件不用来回翻页，一眼扫完。
        ///
        /// 图标直接取游戏自己的贴图表（GCS.levelEventIcons），不自己画：
        /// 原版按钮用的就是它们，同一套图标才一眼认得出是哪个事件。这些表由
        /// 编辑器打开时填充，所以谱面加载完成前可能是空的；那种情况下按钮
        /// 先留空，等数据就绪由 RefreshEventPalette 补上。
        ///
        /// 点击一律转给 scnEditor.AddEventAtSelected：它已经处理了全部校验
        /// （Hold/Pause 与 FreeRoam/Twirl 的互斥、末格不能再放 FreeRoam、
        /// 可切换类型是移除还是新增）以及撤销快照。自己插事件会漏掉这些。
        /// </summary>
        private void BuildEventPalette(RectTransform parent)
        {
            paletteBuilt = true;
            RefreshEventPalette();
        }

        /// <summary>
        /// 事件的平铺顺序：按分类分组。分类顺序固定，不随谱面变化，
        /// 否则每次打开按钮位置都不一样。
        /// </summary>
        private static readonly LevelEventCategory[] PaletteCategoryOrder =
        {
            LevelEventCategory.Gameplay,
            LevelEventCategory.TrackFx,
            LevelEventCategory.DecorationFx,
            LevelEventCategory.VisualFx,
            LevelEventCategory.FxModifiers,
            LevelEventCategory.Conveniences,
            LevelEventCategory.Jank
        };

        private readonly List<LevelEventType> paletteEntries = new List<LevelEventType>();
        private readonly List<bool> paletteGroupStart = new List<bool>();

        /// <summary>
        /// 当前应该显示的事件，按分类分组、组内保持枚举顺序。
        /// 过滤规则照抄原版：只留启用的（isActive 会滤掉 pro / DLC 事件）、
        /// 排除 ChangeTrack、以及只能放在第一格之外的事件在选中第一格时隐藏。
        /// </summary>
        private void CollectPaletteEvents()
        {
            paletteEntries.Clear();
            paletteGroupStart.Clear();
            if (GCS.levelEventsInfo == null)
            {
                return;
            }

            for (int c = 0; c < PaletteCategoryOrder.Length; c++)
            {
                LevelEventCategory category = PaletteCategoryOrder[c];
                bool firstOfGroup = true;
                foreach (LevelEventInfo info in GCS.levelEventsInfo.Values)
                {
                    if (info == null)
                    {
                        continue;
                    }
                    if (info.type == LevelEventType.ChangeTrack)
                    {
                        continue;
                    }
                    if (!info.isActive)
                    {
                        continue;
                    }
                    if (info.categories == null)
                    {
                        continue;
                    }
                    if (!info.categories.Contains(category))
                    {
                        continue;
                    }
                    paletteEntries.Add(info.type);
                    paletteGroupStart.Add(firstOfGroup);
                    firstOfGroup = false;
                }
            }
        }

        /// <summary>
        /// 让第二行与当前谱面、选中格同步：重建按钮集合、算尺寸、摆位置。
        /// 谱面没加载时 GCS 的贴图表是空的，按钮会留空——这是预期行为。
        /// </summary>
        internal void RefreshEventPalette()
        {
            if (!paletteBuilt || root == null)
            {
                return;
            }

            CollectPaletteEvents();
            EnsurePaletteButtons(paletteEntries.Count);

            // 一行排不下就换行，而不是把按钮缩到看不清。
            //
            // 原来是「宽度够就一行铺满，不够就等比缩小到下限」——下限只有
            // 14px，事件多的时候会挤成一条几乎点不准的细格，而且一旦算出的
            // 行高超过预留的那一行，最右边几个就被裁掉，看着像「没显示
            // 完全、要点一下才出来」。现在保持按钮的正常尺寸，放不下就往
            // 下排，工具区跟着变高。
            float available = Mathf.Max(80f, root.rect.width - ContentShift - PaletteMargin * 2f);
            int layoutRows = LayoutPaletteRows(available);

            // **有 UITK 画布就喂过去，不摆 uGUI 按钮。**
            if (toolkitCanvas != null)
            {
                FeedToolkitPalette();
                return;
            }

            // 每个事件按钮挂上「悬停显示事件名」——和标题行那排图标按钮一致。
            for (int i = 0; i < paletteButtons.Count; i++)
            {
                string name = i < paletteEntries.Count ? PaletteSlotName(i) : null;
                UiHoverTip.Attach(paletteButtons[i], name);
            }

        }

        /// <summary>
        /// 把事件按钮按分类分行摆放，返回一共占了几行。
        ///
        /// 分类之间的大间隔是这一行里唯一允许被打断的地方：一行已经排到
        /// 装不下下一个按钮时，如果前面还有没放完的按钮，就换到下一行。
        /// 按分类断行而不是按固定数量，分组的读数才不会跨行断开。
        /// </summary>
        private int LayoutPaletteRows(float available)
        {
            float size = PaletteMaxButtonSize;
            float groupGap = Mathf.Max(PaletteMinGroupGap, size * 0.6f);

            float x = PaletteMargin + ContentShift;
            float y = PaletteRowY;
            int rows = 1;

            for (int i = 0; i < paletteEntries.Count; i++)
            {
                bool groupStart = i > 0 && paletteGroupStart[i];
                float advance = size + PaletteGap + (groupStart ? groupGap : 0f);

                // 换行判定：这一行已经放了东西，再加这个就超宽。
                if (x > PaletteMargin + ContentShift + 0.01f
                    && x + advance - PaletteGap > PaletteMargin + ContentShift + available)
                {
                    x = PaletteMargin + ContentShift;
                    y += size + PaletteGap;
                    rows++;
                    groupStart = false;
                }

                if (groupStart)
                {
                    x += groupGap;
                }

                Button button = paletteButtons[i];
                LevelEventType type = paletteEntries[i];
                paletteTypes[i] = type;
                button.gameObject.SetActive(true);
                SetTopLeft(button.GetComponent<RectTransform>(), x, y, size, size);

                Image icon = paletteIcons[i];
                if (icon != null)
                {
                    float inset = Mathf.Max(2f, size * 0.16f);
                    SetTopLeft(icon.rectTransform, inset, inset, size - inset * 2f, size - inset * 2f);
                    Sprite sprite = null;
                    if (GCS.levelEventIcons != null)
                    {
                        GCS.levelEventIcons.TryGetValue(type, out sprite);
                    }
                    icon.sprite = sprite;
                    icon.enabled = sprite != null;
                }
                x += size + PaletteGap;
            }

            // 这次没用到的按钮收起来。
            for (int i = paletteEntries.Count; i < paletteButtons.Count; i++)
            {
                paletteTypes[i] = LevelEventType.None;
                paletteButtons[i].gameObject.SetActive(false);
            }

            // 工具区高度跟着行数走，时间轴可视区让位。
            float wantedHeader = PaletteRowY + rows * (size + PaletteGap) + 6f;
            if (!Mathf.Approximately(headerHeight, wantedHeader))
            {
                headerHeight = wantedHeader;
                float rootHeight = root == null ? 0f : Mathf.Max(1f, root.rect.height);
                bodyHeight = Mathf.Max(32f, rootHeight - headerHeight - 8f);
                // viewport 可能还不存在：BuildEventPalette 跑在 BuildUi 里
                // 创建 viewport 之前。那次调用只需要把 headerHeight 定下来，
                // 紧跟其后的 viewport 创建会直接读到新值；这里硬写会空引用，
                // 把整个 UI 构建打挂（F8 没反应就是这么来的）。
                if (viewport != null)
                {
                    SetTopLeft(viewport, GutterWidth + ContentShift + EffectiveRowGutterWidth, headerHeight,
                        bodyWidth, bodyHeight);
                }
            }
            return rows;
        }

        /// <summary>
        /// 工具条上每颗按钮现在能不能用 —— 不能就压暗并且点不动。
        ///
        /// 判定照原版那唯一一条规则来（`LevelEventButton.enableButton`，
        /// 反编译 44107-44109）：**第 0 格放不了没有声明 `allowFirstFloor`
        /// 的事件**。格号用播放头所在格，因为点下去就是往那一格加。
        ///
        /// 每帧跑一遍：播放头会移动，按钮的可用性跟着变。只在状态真的变了
        /// 才写属性，免得每帧无谓地刷 UI 组件。
        /// </summary>
        private void RefreshPaletteAvailability()
        {
            scnEditor editor = scnEditor.instance;
            bool ready = editor != null && editor.floors != null && editor.floors.Count > 0;
            int floor = ready ? PlayheadFloorIndex() : -1;

            for (int i = 0; i < paletteButtons.Count; i++)
            {
                LevelEventType type = i < paletteTypes.Count
                    ? paletteTypes[i] : LevelEventType.None;
                bool usable = ready && CanPlacePaletteEvent(type, floor);

                Button button = paletteButtons[i];
                if (button != null && button.interactable != usable)
                {
                    button.interactable = usable;
                }

                Image icon = i < paletteIcons.Count ? paletteIcons[i] : null;
                if (icon != null)
                {
                    // 原版置灰只改图标颜色（白 / 灰），按钮底本来就是暗的，够用。
                    Color wanted = usable ? Color.white : PaletteDisabledIconColor;
                    if (icon.color != wanted)
                    {
                        icon.color = wanted;
                    }
                }
            }
        }

        /// <summary>原版置灰用的图标色：灰 + 六成不透明。</summary>
        private static readonly Color PaletteDisabledIconColor =
            new Color(0.5f, 0.5f, 0.5f, 0.6f);

        /// <summary>
        /// 这个事件能不能放在这一格。只认原版那一条：第 0 格要求
        /// `allowFirstFloor`（元数据里没写时看它有没有 `angleOffset`）。
        ///
        /// 元数据取不到就放行 —— 少拦一次只是多一个事件，错拦会让人以为按钮坏了。
        /// </summary>
        private static bool CanPlacePaletteEvent(LevelEventType type, int floor)
        {
            if (type == LevelEventType.None)
            {
                return false;
            }
            if (floor > 0)
            {
                return true;
            }
            try
            {
                if (GCS.levelEventsInfo == null || GCS.levelEventTypeString == null)
                {
                    return true;
                }
                ADOFAI.LevelEventInfo info;
                if (GCS.levelEventsInfo.TryGetValue(GCS.levelEventTypeString[type], out info)
                    && info != null)
                {
                    return info.allowFirstFloorCheck;
                }
            }
            catch (Exception)
            {
                // 落到放行。
            }
            return true;
        }

        /// <summary>按钮不够就补建。只增不减——事件少了只是隐藏，不销毁重建。</summary>
        private void EnsurePaletteButtons(int count)
        {
            while (paletteButtons.Count < count)
            {
                int index = paletteButtons.Count;
                Button button = CreateButton(
                    "PaletteEvent" + index, root, 0f, PaletteRowY,
                    PaletteMaxButtonSize, PaletteMaxButtonSize, string.Empty,
                    delegate { ActivatePaletteEvent(index); });
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                {
                    label.text = string.Empty;
                }
                Image icon = CreateImage("EventIcon", button.GetComponent<RectTransform>(),
                    0f, 0f, PaletteMaxButtonSize, PaletteMaxButtonSize, Color.white);
                icon.preserveAspect = true;
                icon.raycastTarget = false;

                paletteButtons.Add(button);
                paletteIcons.Add(icon);
                paletteTypes.Add(LevelEventType.None);
            }
        }

        // 齿标：一条竖线 + 一个格号文字。
        //
        // **文字仍然是每个刻度一个 TMP 对象**（文字没法并进一个网格里而不丢
        // 字形缓存的批处理），**线已经不是了** —— 全部并进下面的自绘 Graphic。
        private readonly List<TextMeshProUGUI> tickLabelPool = new List<TextMeshProUGUI>();

        // **格线和刻度线各自只留一个 Graphic。**
        //
        // 原来它们是 220 个 + 64 个 Image。uGUI 的 CanvasUpdateRegistry
        // 每帧无条件跑一遍 ClipperRegistry.Cull()，而视口上挂着 RectMask2D，
        // 于是每一个 MaskableGraphic 每帧都要做 4 次 GetWorldCorners 加
        // 4 次矩阵乘 —— **和它脏没脏无关**，纯按对象个数计费。两百多条
        // 1 像素宽的线就是两百多份。
        //
        // 合并之后这两个数变成 2。绘制结果逐像素不变：同样是那些四边形、
        // 同样的颜色和 1 像素线宽、同样的层序，只是从"两百个对象各画一条"
        // 变成"一个对象里两百个四边形"。
        /// <summary>时间轴画布的 UI Toolkit 版。null = 没建起来（见 UiToolkitTimelineCanvas）。</summary>
        private UiToolkitTimelineCanvas toolkitCanvas;
        /// <summary>上一帧喂给画布的 viewStartTime —— 用来算「这一帧视图滚了多少像素」。</summary>
        /// <summary>上一帧喂给画布的缩放。缩放变了要清粒子（像素单位对不上）。</summary>
        private VerticalLineStripGraphic gridLineGraphic;
        private VerticalLineStripGraphic tickLineGraphic;

        /// <summary>
        /// 画标尺：**刻度写的是格子编号**（`floor.seqID`），不是秒。
        ///
        /// 数据来自 `CollectRuler()` —— 它按可视格数均摊格宽、按 seqID 出标签，
        /// 这套数学是从原生 `RefreshGrid` 搬来的（变速谱里格子时长不等，
        /// 按时间均分会对不上格线）。原来它只被 ImGui 的 `DrawRuler` 调，
        /// 主体停掉后标尺就空了。
        /// </summary>
        private void UpdateRuler()
        {
            if (rulerBackdrop == null || viewport == null)
            {
                return;
            }
            CollectRuler();

            // **摊平还是这里算，画法换成 UI Toolkit。**
            //
            // 先试一下能不能建：建不起来就一路落到下面那套 uGUI 绘制，
            // 旧代码一行没动。`overlay` 为空（单测 / 异常路径）时同样走旧路。
            if (toolkitCanvas == null && owner != null)
            {
                UiToolkitTimelineCanvas canvas = new UiToolkitTimelineCanvas();
                // **点击回调必须在 Build 之前绑**：Build 里就建好了按钮层，
                // 晚绑的话第一次点击会落空。
                canvas.HeaderButtonClicked = OnToolkitHeaderButton;
                canvas.PaletteSlotClicked = OnToolkitPaletteSlot;
                canvas.JumpSubmitted = OnToolkitJumpSubmitted;
                if (canvas.Build(owner, ViewportCanvasX, ViewportCanvasY, bodyWidth, bodyHeight))
                {
                    toolkitCanvas = canvas;
                }
                else
                {
                    canvas.Destroy();
                }
            }
            if (toolkitCanvas != null)
            {
                toolkitCanvas.SetRect(ViewportCanvasX, ViewportCanvasY, bodyWidth, bodyHeight,
                    headerHeight, cameraZoom, HeaderBarLeft, HeaderBarWidth);
                toolkitCanvas.Refresh(this);
                // 三个读数一起推 —— 它们和标尺同一帧刷新，不会出现
                // 「时间走了读数没动」那种错位。
                toolkitCanvas.SetReadouts(TimeReadout, SummaryReadout, ZoomReadout);
                FeedToolkitHeaderButtons();
                HideLegacyHeaderButtons();
                HideLegacyRulerLayers();
                return;
            }

            List<RulerTick> ticks = RulerTicks;
            EnsureTickGraphic();
            // 自绘 Graphic 的 rect 只是给它一个合理的包围盒（面板拉高后会变），
            // 顶点坐标全都落在这块 rect 里。值没变时 SetTopLeft 自己会跳过写入。
            SetTopLeft(tickLineGraphic.rectTransform, 0f, 0f,
                viewport.rect.width, viewport.rect.height);
            tickLineGraphic.BeginLines();
            int used = 0;
            for (int i = 0; i < ticks.Count && used < 64; i++)
            {
                RulerTick tick = ticks[i];
                if (tick.X < -40f || tick.X > viewport.rect.width + 40f)
                {
                    continue;
                }
                EnsureRulerLabelSlot(used + 1);

                // 竖线不再是单个 Image，直接塞进这个 Graphic 的待画列表。
                tickLineGraphic.AddLine(tick.X, EffectiveRulerHeight - 9f, 1f, 8f);

                TextMeshProUGUI label = tickLabelPool[used];
                if (!label.gameObject.activeSelf)
                {
                    label.gameObject.SetActive(true);
                }
                label.text = tick.Label;
                SetTopLeft(label.rectTransform, tick.X + 3f, 1f, 56f, 16f);
                used++;
            }
            tickLineGraphic.SubmitLines();

            for (int i = used; i < tickLabelPool.Count; i++)
            {
                if (tickLabelPool[i].gameObject.activeSelf)
                {
                    tickLabelPool[i].gameObject.SetActive(false);
                }
            }

            // 格线：比刻度密，铺满从标尺下沿到视口底。
            List<RulerLine> lines = RulerLines;
            EnsureGridGraphic();
            SetTopLeft(gridLineGraphic.rectTransform, 0f, 0f,
                viewport.rect.width, viewport.rect.height);
            gridLineGraphic.BeginLines();
            float gridHeight = Mathf.Max(0f, viewport.rect.height - EffectiveRulerHeight);
            if (gridHeight > 0f)
            {
                int gridUsed = 0;
                for (int i = 0; i < lines.Count && gridUsed < 220; i++)
                {
                    float x = lines[i].X;
                    if (x < 0f || x > viewport.rect.width)
                    {
                        continue;
                    }
                    gridLineGraphic.AddLine(x, EffectiveRulerHeight, 1f, gridHeight);
                    gridUsed++;
                }
            }
            gridLineGraphic.SubmitLines();
        }

        /// <summary>视口在 1920×1080 设计空间里的左上角 X。</summary>
        ///
        /// 面板本身在 `OuterMargin` 处、宽 `TimelinePanelWidth`；视口在面板里
        /// 又让开了 `GutterWidth + ContentShift`、并从 `headerHeight` 起。
        /// UITK 是画布级绝对定位，所以要的是这两个数相加。
        private float ViewportCanvasX
        {
            get
            {
                Vector3[] corners = new Vector3[4];
                viewport.GetWorldCorners(corners);
                // 世界坐标 → 设计空间：画布是 ScaleWithScreenSize + Expand，
                // 用左上角那个角除以缩放即可。
                Canvas canvas = root == null ? null : root.GetComponentInParent<Canvas>();
                float scale = canvas == null ? 1f : canvas.scaleFactor;
                RectTransform canvasRect = canvas == null
                    ? null : canvas.GetComponent<RectTransform>();
                if (canvasRect == null || scale <= 0f)
                {
                    return 0f;
                }
                Vector3[] canvasCorners = new Vector3[4];
                canvasRect.GetWorldCorners(canvasCorners);
                return (corners[0].x - canvasCorners[0].x) / scale;
            }
        }

        /// <summary>视口在 1920×1080 设计空间里的左上角 Y（向下为正）。</summary>
        private float ViewportCanvasY
        {
            get
            {
                Vector3[] corners = new Vector3[4];
                viewport.GetWorldCorners(corners);
                Canvas canvas = root == null ? null : root.GetComponentInParent<Canvas>();
                float scale = canvas == null ? 1f : canvas.scaleFactor;
                RectTransform canvasRect = canvas == null
                    ? null : canvas.GetComponent<RectTransform>();
                if (canvasRect == null || scale <= 0f)
                {
                    return 0f;
                }
                Vector3[] canvasCorners = new Vector3[4];
                canvasRect.GetWorldCorners(canvasCorners);
                // 画布世界坐标的**上沿**是 corners[1].y；视口的上沿是 corners[1].y。
                return (canvasCorners[1].y - corners[1].y) / scale;
            }
        }

        /// <summary>
        /// 藏掉旧的 uGUI 标尺绘制层。
        ///
        /// **只藏不删。** 退回 uGUI 版（把 `toolkitCanvas` 那一段删掉）时它还在；
        /// 真删了的话下拉一退就得重建，而且层的兄弟序会变。
        /// </summary>
        private void HideLegacyRulerLayers()
        {
            if (gridLineGraphic != null && gridLineGraphic.gameObject.activeSelf)
            {
                gridLineGraphic.gameObject.SetActive(false);
            }
            if (tickLineGraphic != null && tickLineGraphic.gameObject.activeSelf)
            {
                tickLineGraphic.gameObject.SetActive(false);
            }
            for (int i = 0; i < tickLabelPool.Count; i++)
            {
                if (tickLabelPool[i] != null && tickLabelPool[i].gameObject.activeSelf)
                {
                    tickLabelPool[i].gameObject.SetActive(false);
                }
            }

            // 旧标尺背板连同它的底边线一起让位给工具栏画布。底边线是背板的
            // 子节点，之前只更新背板高度会把底边线永久留在 27px 处；即使这里
            // 补了底边线位置，uGUI 背板也不该继续叠在同名画布层下面。点击仍由
            // viewport 的圆角底板接收，不受隐藏影响。
            if (rulerBackdrop != null && rulerBackdrop.gameObject.activeSelf)
            {
                rulerBackdrop.gameObject.SetActive(false);
            }

            // **标题行的纯展示部分也让位给画布。**
            //
            // 底衬、金色竖条、「时间轴」标题、三个读数 —— 这些都没有交互，
            // 藏掉不会影响任何按钮（按钮挂在 root 上，各自独立）。
            // 藏而不删：退回 uGUI 版时删掉这一句就恢复。
            HideLegacyHeaderVisual();
        }

        /// <summary>
        /// 藏掉 uGUI 标题行里**纯展示**的那几样（底衬 / 竖条 / 标题 / 三个读数）。
        ///
        /// **只碰没有交互的对象。** 按钮、事件面板、跳转栏都留着 ——
        /// 它们有 `Button` / `TMP_InputField`，藏了就等于把功能关掉。
        /// 对象按名字找，因为这几个引用从来没存成字段（它们只在 BuildUi 里出现过一次）。
        /// </summary>
        /// <summary>
        /// 藏掉 uGUI 那 17 颗标题行按钮 —— **但保留它们的 GameObject**。
        ///
        /// 和事件块那轮同一个教训：`Button` 一 disabled 就不再参与 GraphicsRaycaster，
        /// 而这里反过来了 —— 我们**就是要**让它不参与，因为画布那层已经接管点击。
        ///
        /// 所以直接 `SetActive(false)` 是对的：既关掉渲染，也关掉射线。
        /// （事件块那次问题是「marker 是交互的唯一载体」，这次交互已经搬走了。）
        ///
        /// **不删对象**：退回 uGUI 版时删掉这一句就恢复。
        /// </summary>
        private void HideLegacyHeaderButtons()
        {
            string[] names =
            {
                "FollowMode", "SelectionFollow", "SnapDrag", "LocateOnClick",
                "LocatePlayhead", "ViewLock", "ModulePencil",
                "GoToStart", "ZoomOut", "ZoomIn",
            };
            for (int i = 0; i < names.Length; i++)
            {
                if (root == null)
                {
                    return;
                }
                Transform child = root.Find(names[i]);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }
            // 车道筛选那七颗名字是 LaneFilter0..6。
            for (int lane = 0; lane < LaneCount; lane++)
            {
                Transform child = root.Find("LaneFilter" + lane);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }
        }

        private void HideLegacyHeaderVisual()
        {
            if (root == null)
            {
                return;
            }
            string[] names =
            {
                "HeadingBand", "HeadingBar", "Heading",
                "Time", "Summary", "Zoom",
            };
            for (int i = 0; i < names.Length; i++)
            {
                Transform child = root.Find(names[i]);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }
        }

        private void EnsureGridGraphic()
        {
            if (gridLineGraphic != null)
            {
                return;
            }

            // 挂在 gridLayer 下面（这一套 uGUI 版已随 `HideLegacyRulerLayers` 整体隐藏，
            // 实际显示的是 UI Toolkit 画布里的格线层）。
            RectTransform rect = CreateRect("GridLines",
                gridLayer != null ? gridLayer : blockLayer,
                0f, 0f, bodyWidth, bodyHeight);
            gridLineGraphic = rect.gameObject.AddComponent<VerticalLineStripGraphic>();
            gridLineGraphic.color = new Color(1f, 1f, 1f, 0.06f);
            gridLineGraphic.raycastTarget = false;
        }

        private void EnsureTickGraphic()
        {
            if (tickLineGraphic != null)
            {
                return;
            }

            // **挂在 viewport 下，而且是"用到才建"。** 原来那批 Tick Image 就是
            // 第一次跑到标尺时才逐个 append 到 viewport 末尾的，没有
            // SetAsLastSibling —— 所以这个 Graphic 也必须在同一时机懒建，
            // 才能拿到同一个兄弟位置，不至于被压到播放头下面去。
            RectTransform rect = CreateRect("TickLines", viewport,
                0f, 0f, bodyWidth, bodyHeight);
            tickLineGraphic = rect.gameObject.AddComponent<VerticalLineStripGraphic>();
            // **齿标要够亮。** 标尺底色是全透明的（靠模块底色透上来），
            // 1px / 22% 白 + 弱化文字叠在 #0B0B0B 上几乎看不见 ——
            // 用户反馈「齿标变透明了」就是这个。线和字都提一档。
            tickLineGraphic.color = new Color(1f, 1f, 1f, 0.55f);
            tickLineGraphic.raycastTarget = false;
        }

        private void EnsureRulerLabelSlot(int count)
        {
            while (tickLabelPool.Count < count)
            {
                TextMeshProUGUI label = CreateText("TickLabel" + tickLabelPool.Count,
                    viewport, 0f, 0f, 56f, 16f, string.Empty, 10f,
                    Palette.TextPrimary, TextAlignmentOptions.MidlineLeft, false);
                label.raycastTarget = false;
                tickLabelPool.Add(label);
            }
        }

        /// <summary>
        /// 拖动时那两根竖线：灰蓝「原位置」+ 青绿「吸中的锚点」。
        ///
        /// 没有吸附线，吸附是隐形的 —— 块突然跳一下，作者只会觉得「手抖了」。
        /// 两根颜色必须不同：一根是「你从哪来」，一根是「你贴上了谁」；
        /// 同色的话吸上的瞬间会被误读成「只是挪到了原位置的延长线上」。
        ///
        /// **两根都交给 UI Toolkit 画布画**（`SetDragGuides`）。uGUI 画布
        /// sortingOrder 30000、UI Toolkit 宿主 30001，挂在 uGUI 上的线会被
        /// 70% 不透明的块整根压住 —— 那是这一版之前的做法，实测看不见。
        /// </summary>
        private void UpdateDragGuides(float viewStart, float pixelsPerSecond,
            float viewHeight)
        {
            if (viewport == null)
            {
                return;
            }

            // 原位置线只在整体平移时给。改时长时两端都在动，钉住任何一端都会
            // 误导 —— 那时用户看的是「边缘贴到哪」，由吸附线负责。
            bool originShow = blockDragActive && !blockDragResizing
                && dragOrigins.Count > 0 && dragOrigins[0].Item != null;
            // 拖块和拖模块都会写 snapAnchorHit，两种都画。
            bool show = (blockDragActive || draggingModule != null)
                && !float.IsNaN(snapAnchorHit) && snapAnchorCount > 0;
            // 画布不在时两根线都不画 —— 这时块本身也画不出来（块早在
            // UI Toolkit 那侧了），单独留一条 uGUI 竖线只会指向空处。
            if (toolkitCanvas == null)
            {
                return;
            }

            float originX = originShow
                ? (dragOrigins[0].Start - viewStart) * pixelsPerSecond
                : 0f;
            float anchorX = show ? (snapAnchorHit - viewStart) * pixelsPerSecond : 0f;
            toolkitCanvas.SetDragGuides(originX, originShow, anchorX, show,
                EffectiveRulerHeight, Mathf.Max(1f, viewHeight - EffectiveRulerHeight));
        }

        /// <summary>
        /// 把块绑定标记为过期（下一帧必须重绑）。
        ///
        /// 挂点：`RefreshData` 结束、拖动开始/结束、车道切换、`Relayout`、
        /// 行高调整、选中变化。**漏挂不会永久卡死**——`UpdateBlocks` 那边
        /// 有每 `BlocksForceRefreshFrames` 帧一次的强制重刷兜底。
        /// </summary>
        private void MarkBlocksDirty()
        {
            blocksDirtyVersion++;
            // 行号只决定块画在哪一行，绝不能改写谱面 actions 的先后。
            // actions 的同格顺序决定事件如何互相覆盖；排版、缩放、撤销和重置都只碰视图与工程行号。
        }

        /// <summary>
        /// 这一帧能不能跳过 `UpdateBlocks`：视图几何、数据指纹、选中指纹、
        /// 脏标记版本全都和上次绑定时一致，就说明绑出来的结果一定一样。
        ///
        /// **拖动中永远返回 false**：拖动时块要跟着光标走，而它改的是
        /// `blockPlacements[i].Time`，上面这些量全都不变——只靠快照会把块冻住。
        /// </summary>
        private bool BlocksViewUnchanged()
        {
            // **模块拖动也算「拖动中」。**
            //
            // 拖模块改的是 `blockPlacements[i].Time / Row`（和多选拖动同一条路），
            // 视图几何、数据指纹、选中指纹全都不变 —— 只靠快照会把块冻在原地，
            // 拖框的时候块不跟手，松手后才"啪"地跳过去。
            if (!blocksBoundOnce || blockDragActive || draggingModule != null)
            {
                return false;
            }
            // 兜底：连跳够多帧就强制重刷一次，防止哪个置脏点漏了。
            if (blocksSkippedFrames >= BlocksForceRefreshFrames)
            {
                return false;
            }
            return Mathf.Approximately(boundViewStart, viewStartTime)
                && Mathf.Approximately(boundPixelsPerSecond, EffectivePixelsPerSecond)
                && Mathf.Approximately(boundScrollOffset, verticalScrollOffset)
                && Mathf.Approximately(boundRowHeight, EffectiveRowHeight)
                && Mathf.Approximately(boundBodyWidth, bodyWidth)
                && Mathf.Approximately(boundViewportWidth, viewport.rect.width)
                && Mathf.Approximately(boundViewportHeight, viewport.rect.height)
                && boundBlockCount == blockViews.Count
                && boundDataFingerprint == dataFingerprint
                && boundSelectionFingerprint == selectionFingerprint
                && boundDirtyVersion == blocksDirtyVersion;
        }

        /// <summary>
        /// 一块该配什么描边色。**画布只认一个颜色**，所以这里先把两种语义合成一个：
        /// 拖动重叠（红，松手会作废）压过选中（白），都不是就返回全透明表示不画。
        ///
        /// 删掉 uGUI marker 之前这是两套东西：选中靠 marker 的 Image 描边、重叠靠
        /// marker.Outline 换色。现在两者都走画布的同一次 RoundRect + Stroke。
        /// </summary>
        private Color OutlineColorFor(BlockView block)
        {
            bool dragging = blockDragActive || draggingModule != null;
            bool dragMember = dragging && block.Event != null && dragMembers.Contains(block.Event);
            if (dragMember && BlockOverlapsOthers(block.Event))
            {
                return DragOverlapColor;
            }

            return block.Selected || dragMember ? Color.white : Color.clear;
        }

        /// <summary>
        /// 把这一帧可见的块交给画布画。几何直接照 ImGui 主体那套公式：
        /// 横轴按 `PixelsPerSecond`，纵轴按行号 × 行距，标尺高度以上被裁掉。
        ///
        /// uGUI 的 marker 池删掉之后，这个方法只剩两件事：算几何 + 调
        /// `toolkitCanvas.AddBlock`。命中、选中、拖动全在本类自己的指针回调里，
        /// 块不再有 GameObject，所以这里也不再需要「复用 / 回收」。
        /// </summary>
        private void UpdateBlocks()
        {
            if (blockLayer == null || viewport == null)
            {
                return;
            }

            // **视图快照早退。** 静止时几何、数据、选中一样没变，
            // 重绑出来的东西和上一帧一模一样，整段可以跳过。
            if (BlocksViewUnchanged())
            {
                blocksSkippedFrames++;
                return;
            }
            blocksSkippedFrames = 0;

            TimelineViewport coord = CurrentViewport;
            float pixelsPerSecond = coord.PixelsPerSecond;
            float viewStart = coord.ViewStartTime;
            float blockHeight = BlockHeightPixels;
            float viewWidth = viewport.rect.width;
            float viewHeight = viewport.rect.height;

            UpdateDragGuides(viewStart, pixelsPerSecond, viewHeight);

            // 位置/尺寸/颜色全在本方法里算好（行池、拖尾插值、可见性剔除都在这一层），
            // 只是换个地方画。**画布不存在时什么也不画** —— 原来 uGUI 那套 marker
            // 兜底已经删了：标尺、模块、播放头早就全在画布上，块单独留一条旧渲染
            // 路径只会让它和别的东西对不齐。
            bool useToolkitBlocks = toolkitCanvas != null;
            if (useToolkitBlocks)
            {
                toolkitCanvas.BeginBlocks();
            }

            for (int i = 0; i < blockViews.Count; i++)
            {
                BlockView block = blockViews[i];
                // 块矩形由 `TimelineBlockGeometry` 算 —— 时间轴唯一的一处。
                TimelineBlockRect blockRect = TimelineBlockGeometry.Compute(
                    block.Time, block.Duration, block.Row, coord);
                float left = blockRect.Left;
                float width = blockRect.Width;
                float top = blockRect.Top;

                // **拖尾：拖动中的块，屏幕位置慢一拍追上去。**
                //
                // 只改画在哪儿，不改数据 —— 块的 `Time` / `Row` 照常即时更新，
                // 松手提交的也是真实值。所以这个滞后纯粹是观感，不会让落点
                // 变得不准（用户要求"不影响落下"）。
                if (blockDragActive && dragMembers.Contains(block.Event))
                {
                    Vector2 target = new Vector2(left, top);
                    Vector2 current;
                    if (dragTrailPositions.TryGetValue(block.Id, out current))
                    {
                        // 指数收敛：每帧走剩余距离的一部分，越快越跟手。
                        float t = 1f - Mathf.Exp(-DragTrailFollowRate * 60f
                            * Time.unscaledDeltaTime);
                        current = Vector2.Lerp(current, target, Mathf.Clamp01(t));
                    }
                    else
                    {
                        // 第一帧直接对齐，否则块会从屏幕左上角飞过来。
                        current = target;
                    }
                    dragTrailPositions[block.Id] = current;
                    left = current.x;
                    top = current.y;
                }
                else if (dragTrailPositions.Count > 0)
                {
                    // 不是拖动中的块：清掉残留，免得下次拖动从旧位置开始。
                    dragTrailPositions.Remove(block.Id);
                }

                if (left + width <= 0f || left >= viewWidth
                    || top + blockHeight <= EffectiveRulerHeight || top >= viewHeight)
                {
                    continue;
                }
                if (useToolkitBlocks)
                {
                    toolkitCanvas.AddBlock(left, top, width, blockHeight,
                        block.BlockColor, Color.black, block.Name,
                        OutlineColorFor(block), block.Active,
                        block.Curve, block.Icon);
                }
            }

            // **记下这一帧的视图快照**，下一帧早退就靠它判等。
            // 放在整段最后：中途任何一处 return 都不会误记成"已绑定"。
            blocksBoundOnce = true;
            blocksSkippedFrames = 0;
            boundViewStart = viewStartTime;
            boundPixelsPerSecond = EffectivePixelsPerSecond;
            boundScrollOffset = verticalScrollOffset;
            boundRowHeight = EffectiveRowHeight;
            boundBodyWidth = bodyWidth;
            if (useToolkitBlocks)
            {
                toolkitCanvas.SubmitBlocks();
            }

            boundViewportWidth = viewport.rect.width;
            boundViewportHeight = viewport.rect.height;
            boundBlockCount = blockViews.Count;
            boundDataFingerprint = dataFingerprint;
            boundSelectionFingerprint = selectionFingerprint;
            boundDirtyVersion = blocksDirtyVersion;
        }

        /// <summary>跳转栏回车 / 点按钮：解析格号并跳过去。</summary>
        private void OnToolkitJumpSubmitted(string raw)
        {
            string text = raw == null ? string.Empty : raw.Trim();
            int wanted;
            if (!int.TryParse(text, out wanted))
            {
                if (Main.Overlay != null)
                {
                    Main.Overlay.SetTransientStatus("请输入要跳转的格号");
                }
                return;
            }
            JumpToFloor(wanted);
        }

        /// <summary>画布回来的一次事件面板点击：按类型名找回 slot 再走原逻辑。</summary>
        private void OnToolkitPaletteSlot(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
            {
                return;
            }
            for (int i = 0; i < paletteTypes.Count; i++)
            {
                if (paletteTypes[i].ToString() == typeName)
                {
                    ActivatePaletteEvent(i);
                    return;
                }
            }
        }

        private void ActivatePaletteEvent(int slot)
        {
            if (slot < 0 || slot >= paletteTypes.Count)
            {
                return;
            }
            // 只读模式：点面板图标是**新建事件**（底下转的
            // `scnEditor.AddEventAtSelected`），会往谱面里加东西 —— 拦住。
            // 提示由 `AllowEdit` 统一发（工作台每次打开都回到只读，静默拦住
            // 会让人以为"按钮坏了"—— 这个误会已经骗了我们两回）。
            if (owner != null && !owner.AllowEdit())
            {
                return;
            }

            LevelEventType type = paletteTypes[slot];
            if (type == LevelEventType.None)
            {
                return;
            }

            // 原版 `LevelEventButton.OnClicky` 只有 `enableButton` 为真才加事件
            // （反编译 158306-158321），而 `AddEventAtSelected` 自己**不查**
            // 第一格 —— 不做这道闸，第 0 格照样能加进原版加不进去的事件。
            if (!CanPlacePaletteEvent(type, PlayheadFloorIndex()))
            {
                if (owner != null)
                {
                    owner.SetSceneSelectionStatus("第 0 格放不了这个事件");
                }
                return;
            }
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return;
            }

            // 原版 AddEventAtSelected 加在「游戏里当前选中的格」上
            // （scnEditor.AddEventAtSelected: selectedFloors[0].seqID），
            // 而时间轴的播放头位置从来不写回那个选中——它只在点某个
            // 事件块时被同步过。所以从面板加事件会落到上次点过的那一格，
            // 而不是播放头停着的位置。
            //
            // 先把选中挪到播放头所在的格，再交给原版。这样它自己
            // 那套校验和撤销快照照旧生效，落点也对。
            int playheadFloor = PlayheadFloorIndex();
            if (playheadFloor >= 0)
            {
                // 纯粹是"把选中挪到播放头"，不该带动画面（否则定位开着会回环）。
                EditorPlaybackBridge.MarkNextFloorSelect(
                    EditorPlaybackBridge.FloorSelectPlayheadSync);
                editor.SelectFloor(editor.floors[playheadFloor], cameraJump: false);
            }

            // 交给原版：它带全部校验与撤销快照。
            editor.AddEventAtSelected(type);
            RefreshEventPalette();

            // 立刻重读谱面数据，别等那个 0.5 秒的轮询。
            //
            // 时间线的刷新是每帧检查一次「到点了没」，到了才走
            // RefreshData；而 RefreshData 内部还要靠指纹比对才知道
            // 事件数变了。两者叠加，一个新加的事件最坏要等半个周期
            // 才出现在时间线上——用户点完按钮盯着屏幕不动，会以为
            // 没生效。
            //
            // force: true 跳过指纹比对直接重建。这里刚改过谱面，
            // 重建是必然要做的，比对只会多花一次哈希。
            RefreshData(true);
            nextDataRefresh = Time.unscaledTime + DataRefreshInterval;
        }

        /// <summary>
        /// 让时间轴**立刻**重读谱面，不等轮询。
        ///
        /// 给"从别的模块改了谱面"的入口用（装饰物列表那四个新建按钮就是）——
        /// 时间线自己那条路本来就会调 `RefreshData`，不用重复。轮询虽然也会发现，
        /// 但最坏要等半个周期，用户点完按钮盯着屏幕会以为没生效。
        /// </summary>
        internal void RefreshDataNow()
        {
            RefreshData(true);
            nextDataRefresh = Time.unscaledTime + DataRefreshInterval;
        }

        /// <summary>
        /// 把时间轴**纵向**滚到某一行，让它落在可视区**正中**（横向一个字都不碰）。
        ///
        /// 贴顶的话它上下都看不到东西 —— 而这个入口的用途就是"我新加的那个块
        /// 在哪儿"，要看的正是它周围那一片。可用高度＝内容区高减去标尺那一条，
        /// 再减掉块自身高度的一半，就是居中所需的偏移。
        ///
        /// 夹取交给 `ClampVerticalScroll` —— 别在这儿另算上下边界。
        /// </summary>
        internal void ScrollVerticallyToRow(int row)
        {
            if (row < 0)
            {
                return;
            }
            float visible = Mathf.Max(1f, bodyHeight - EffectiveRulerHeight);
            verticalScrollOffset = row * BlockStridePixels
                - (visible - BlockHeightPixels) * 0.5f;
            ClampVerticalScroll();
        }

        /// <summary>
        /// 播放头当前停在哪一格。没有播放头（谱面为空）时返回 -1。
        ///
        /// LowerBoundFloors 给的是第一个 entryTime &gt;= time 的下标，
        /// 所以所在格要减一。
        ///
        /// **新建事件的入口都要先拿它把选中挪过去** —— 原版 `AddEventAtSelected` /
        /// `AddDecoration` 建在"游戏当前选中的格"上，而那个选中只在点事件块时
        /// 同步过；不挪的话新建的东西会落在上次点过的格（多半是 0）上，
        /// 而不是用户正看着的那一格。
        /// </summary>
        internal int PlayheadFloorIndex()
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return -1;
            }
            float time = EditorPlaybackBridge.ReadSnapshot().CurrentTime;
            int index = LowerBoundFloors(editor.floors, time);
            return Mathf.Clamp(index - 1, 0, editor.floors.Count - 1);
        }

        private Sprite playheadGlowSprite;

        /// <summary>
        /// 播放头的辉光贴图：一块横向的 alpha 渐变。
        ///
        /// 中心不透明、向两侧用 smoothstep 衰减到 0，所以拉成任意高度的
        /// 细条都是一条干净的光带，没有硬边。用 1px 高即可——纵向不需要
        /// 渐变，整个高度维持同一个亮度。
        ///
        /// smoothstep 而不是线性：线性渐变在最外侧会以固定斜率撞到 0，
        /// 留下一道能看出来的边界；smoothstep 两端导数为 0，收得干净。
        /// </summary>
        private Sprite GetPlayheadGlowSprite()
        {
            if (playheadGlowSprite != null)
            {
                return playheadGlowSprite;
            }

            const int size = 64;
            var tex = new Texture2D(size, 1, TextureFormat.RGBA32, false, true)
            {
                name = "ADOFAIEditorStudio.PlayheadGlow",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            var px = new Color32[size];
            for (int x = 0; x < size; x++)
            {
                float t = Mathf.Abs((x + 0.5f) / size * 2f - 1f);
                float falloff = 1f - t;
                // 幂次衰减：能量集中在中心附近，边缘收得比 smoothstep 更快，
                // 光就不会铺成一片。
                falloff = falloff * falloff * falloff;
                px[x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(falloff * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);

            playheadGlowSprite = Sprite.Create(tex, new Rect(0f, 0f, size, 1),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            playheadGlowSprite.hideFlags = HideFlags.HideAndDontSave;
            return playheadGlowSprite;
        }

        private void ApplyViewLockIcon()
        {
            if (viewLockButton == null)
            {
                return;
            }

            bool locked = Main.Settings != null && Main.Settings.LockPreviewPosition;

            TextMeshProUGUI label = viewLockButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = string.Empty;
            }

            Transform existing = viewLockButton.transform.Find("ViewLockIcon");
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
            if (viewLockSprite != null)
            {
                UnityEngine.Object.Destroy(viewLockSprite);
            }

            viewLockSprite = CreateLockSprite(locked);
            Image icon = CreateImage(
                "ViewLockIcon",
                viewLockButton.GetComponent<RectTransform>(),
                7f,
                5f,
                18f,
                18f,
                // 开 = 主色（和旁边那些开关按钮同一套语义），关 = 次要文字色。
                // **不能用 TextPrimary**：那是正文的暖橙，锁定态会跟着变橙，
                // 和"已激活"的强调色混成一片。
                locked ? Palette.Accent : TextSecondary
            );
            icon.sprite = viewLockSprite;
            icon.raycastTarget = false;
        }

        /// <summary>
        /// 绘制视图锁按钮的挂锁。
        ///
        /// 生成出来而不是取字体字形：工作区字体没有可靠的
        /// 挂锁码位，缺字会渲染成空白或方块。形状是
        /// 实心锁体加锁梁，解锁时锁梁画成打开并偏移，
        /// 状态一眼可见。
        /// </summary>
        private Sprite CreateLockSprite(bool locked)
        {
            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = locked ? "ADOFAIEditorStudio.LockClosed" : "ADOFAIEditorStudio.LockOpen",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            // 锁体占下半部分；锁梁在它上方弯成弧。
            const float bodyLeft = 14f;
            const float bodyRight = 50f;
            const float bodyBottom = 8f;
            const float bodyTop = 34f;
            const float corner = 4f;

            // 锁梁是一段圆环。解锁时它被抬起并平移，
            // 不再把锁体闭合起来。
            float shackleCenterX = locked ? 32f : 40f;
            float shackleCenterY = locked ? 34f : 40f;
            const float shackleOuter = 15f;
            const float shackleInner = 9f;

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;

                    // 锁体的圆角矩形。
                    float nearestX = Mathf.Clamp(px, bodyLeft + corner, bodyRight - corner);
                    float nearestY = Mathf.Clamp(py, bodyBottom + corner, bodyTop - corner);
                    float bodyDistance = Vector2.Distance(new Vector2(px, py), new Vector2(nearestX, nearestY));
                    float bodyAlpha = Mathf.Clamp01(corner + 0.5f - bodyDistance);

                    // 锁梁用的圆环上半部分。
                    float ringDistance = Vector2.Distance(
                        new Vector2(px, py), new Vector2(shackleCenterX, shackleCenterY));
                    float shackleAlpha = 0f;
                    if (py >= shackleCenterY)
                    {
                        float band = Mathf.Abs(ringDistance - (shackleOuter + shackleInner) * 0.5f);
                        float halfThickness = (shackleOuter - shackleInner) * 0.5f;
                        shackleAlpha = Mathf.Clamp01(halfThickness + 0.5f - band);
                    }

                    float alpha = Mathf.Clamp01(bodyAlpha + shackleAlpha);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);

            Sprite sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect
            );
            sprite.name = texture.name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        private TextMeshProUGUI CreateText(
            string name,
            RectTransform parent,
            float x,
            float y,
            float width,
            float height,
            string value,
            float size,
            Color color,
            TextAlignmentOptions alignment,
            bool bold)
        {
            RectTransform rect = CreateRect(name, parent, x, y, width, height);
            TextMeshProUGUI text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.text = value;
            text.fontSize = size;
            text.color = color;
            text.alignment = alignment;
            text.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.raycastTarget = false;
            EditorStudioOverlay.ApplyTextShadow(text);
            return text;
        }

        private Button CreateButton(
            string name,
            RectTransform parent,
            float x,
            float y,
            float width,
            float height,
            string label,
            Action action)
        {
            Graphic image = CreateRoundedImage(name, parent, x, y, width, height, ButtonNormal);
            Button button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(delegate { action(); });
            CreateText("Label", image.rectTransform, 0f, 0f, width, height, label, 11f, TextSecondary, TextAlignmentOptions.Center, false);
            SetButtonPalette(button, false);
            return button;
        }

        private static void SetButtonPalette(Button button, bool selected)
        {
            ColorBlock colors = button.colors;
            colors.normalColor = selected ? Selected : ButtonNormal;
            colors.highlightedColor = selected ? UiTheme.Current.SelectedHoverFill : ButtonHover;
            colors.pressedColor = selected ? UiTheme.Current.SelectedFill : ButtonHover * 0.85f;
            colors.selectedColor = colors.highlightedColor;
            colors.disabledColor = new Color(ButtonNormal.r, ButtonNormal.g, ButtonNormal.b, 0.45f);
            colors.colorMultiplier = 1f;
            button.colors = colors;
        }

        private static RectTransform CreateRect(string name, RectTransform parent, float x, float y, float width, float height)
        {
            GameObject gameObject = new GameObject(name, typeof(RectTransform));
            gameObject.transform.SetParent(parent, false);
            RectTransform rect = gameObject.GetComponent<RectTransform>();
            SetTopLeft(rect, x, y, width, height);
            return rect;
        }

        private static readonly Vector2 TopLeftAnchor = new Vector2(0f, 1f);

        /// <summary>
        /// 按左上轴心摆放一个 rect。
        ///
        /// 写入前先比对，值没变就不碰。这不是微优化：拖动时每帧要对
        /// 五百个以上的 rect 调用它（刻度标签、格子线、行斑纹、时间块
        /// 及其图标/文字/圆头/曲线），而写 RectTransform 的属性会让它变脏，
        /// 进而把所在的 Canvas 标脏。绝大多数情况下位置本来就没变——
        /// 只有正在移动的那一层在变——所以这一步跳掉的正是绝大部分写入。
        /// </summary>
        private static void SetTopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            if (rect.anchorMin != TopLeftAnchor)
            {
                rect.anchorMin = TopLeftAnchor;
            }
            if (rect.anchorMax != TopLeftAnchor)
            {
                rect.anchorMax = TopLeftAnchor;
            }
            if (rect.pivot != TopLeftAnchor)
            {
                rect.pivot = TopLeftAnchor;
            }

            Vector2 position = new Vector2(x, -y);
            if (rect.anchoredPosition != position)
            {
                rect.anchoredPosition = position;
            }

            Vector2 size = new Vector2(width, height);
            if (rect.sizeDelta != size)
            {
                rect.sizeDelta = size;
            }
        }
    }

    /// <summary>
    /// 把一整排竖线画进**同一个**网格的 Graphic。
    ///
    /// 为什么要有它：时间轴遮罩下原本挂着 220 条格线 + 64 条刻度线，每条都是
    /// 一个独立的 `Image`。uGUI 的 `CanvasUpdateRegistry.PerformUpdate` 每帧
    /// 无条件跑一遍 `ClipperRegistry.Cull()`，视口上挂着 `RectMask2D`，于是
    /// 每一个 `MaskableGraphic` 每帧都要做 4 次 `GetWorldCorners` 加 4 次矩阵
    /// 乘 —— **跟脏没脏完全无关**，纯按对象个数收费。两百多个 1 像素宽的线
    /// 就交了两百多份这种税，外加两百多次合批重算。
    ///
    /// 合并成一个 Graphic 之后，那个数量变成 1，而画出来的东西一个像素都不差：
    /// 同样的四边形（左上角 x、上边 y、宽、高），同样的 1 像素线宽，同样的
    /// 颜色和 alpha，同样的兄弟层序，同样被 `RectMask2D` 裁。
    ///
    /// 用法：`BeginLines()` → 若干次 `AddLine(...)` → `SubmitLines()`。
    /// 每帧都可以这么来一次，但 `SubmitLines()` 会跟上次提交的比一遍，
    /// 一模一样就不标脏 —— 视口没动时不会白白重建网格。
    /// </summary>
    internal sealed class VerticalLineStripGraphic : MaskableGraphic
    {
        // 每条线是 (左上角 x, 上边 y, 宽, 高)，坐标系和 SetTopLeft 一致：
        // 原点在父节点左上角，y 向下为正。
        private readonly List<Vector4> pending = new List<Vector4>();
        private readonly List<Vector4> submitted = new List<Vector4>();

        internal void BeginLines()
        {
            pending.Clear();
        }

        internal void AddLine(float x, float top, float width, float height)
        {
            pending.Add(new Vector4(x, top, width, height));
        }

        internal void SubmitLines()
        {
            if (SameAsSubmitted())
            {
                return;
            }

            submitted.Clear();
            submitted.AddRange(pending);
            SetVerticesDirty();
        }

        private bool SameAsSubmitted()
        {
            if (submitted.Count != pending.Count)
            {
                return false;
            }
            for (int i = 0; i < pending.Count; i++)
            {
                if (submitted[i] != pending[i])
                {
                    return false;
                }
            }
            return true;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Color32 tint = color;
            for (int i = 0; i < submitted.Count; i++)
            {
                Vector4 line = submitted[i];
                if (line.z <= 0f || line.w <= 0f)
                {
                    continue;
                }

                // 左上轴心：局部原点就是左上角，x 向右为正、y 向下为负。
                float left = line.x;
                float right = line.x + line.z;
                float top = -line.y;
                float bottom = -(line.y + line.w);

                // 顶点顺序照抄 Image.GenerateSimpleSprite（左下 → 左上 →
                // 右上 → 右下），三角形绕向才不会和 uGUI 其它网格相反。
                int start = vh.currentVertCount;
                vh.AddVert(new Vector3(left, bottom, 0f), tint, Vector2.zero);
                vh.AddVert(new Vector3(left, top, 0f), tint, Vector2.zero);
                vh.AddVert(new Vector3(right, top, 0f), tint, Vector2.zero);
                vh.AddVert(new Vector3(right, bottom, 0f), tint, Vector2.zero);
                vh.AddTriangle(start, start + 1, start + 2);
                vh.AddTriangle(start + 2, start + 3, start);
            }
        }
    }

    /// <summary>
    /// 画时间轴模块的多边形：半透明填充 + 一圈描边。
    ///
    /// 为什么自己写 Graphic 而不是拼 Image：
    /// 模块是任意多边形（用户点几个点围出来），uGUI 的 Image 只会画矩形。
    /// 而 `MaskableGraphic` 一个组件就能把全部模块画进同一张网格 ——
    /// 十个模块也只是多几十个顶点，不会多出十几个 GameObject。
    ///
    /// **坐标约定和 `VerticalLineStripGraphic` 一致**：父节点左上角是原点，
    /// x 向右、y 向下。填充用扇形三角化（以第一个顶点为中心），对凸多边形
    /// 正确、对凹多边形在某些形状下会露出缺口 —— 用户画的基本都是凸的，
    /// 这里按够用来做，不引入完整的耳切法三角化。
    /// </summary>
    internal sealed class ModulePolygonGraphic : MaskableGraphic
    {
        /// <summary>一个要画的多边形。顶点已换算成「相对本组件原点」的局部坐标。</summary>
        internal sealed class Shape
        {
            internal readonly List<Vector2> Points = new List<Vector2>();
            internal Color Fill = Color.white;
            internal Color Stroke = Color.white;
            internal float StrokeWidth = 2f;
        }

        private readonly List<Shape> pending = new List<Shape>();
        private readonly List<Shape> submitted = new List<Shape>();
        private bool forceDirty = true;

        internal void BeginShapes()
        {
            pending.Clear();
        }

        /// <summary>加一个形状。`points` 会被拷进来，调用方可以复用列表。</summary>
        internal void AddShape(List<Vector2> points, Color fill, Color stroke, float strokeWidth)
        {
            if (points == null || points.Count < 3)
            {
                return;
            }
            Shape shape = new Shape
            {
                Fill = fill,
                Stroke = stroke,
                StrokeWidth = Mathf.Max(1f, strokeWidth)
            };
            for (int i = 0; i < points.Count; i++)
            {
                shape.Points.Add(points[i]);
            }
            pending.Add(shape);
        }

        internal void SubmitShapes()
        {
            if (!forceDirty && SameAsSubmitted())
            {
                return;
            }
            forceDirty = false;

            submitted.Clear();
            // 这里不做复用池 —— 模块数量是个位数，每帧新建几个 Shape 可以接受；
            // 真要优化时再上池子，现在上只会让代码更难读。
            for (int i = 0; i < pending.Count; i++)
            {
                submitted.Add(pending[i]);
            }
            SetVerticesDirty();
        }

        private bool SameAsSubmitted()
        {
            if (submitted.Count != pending.Count)
            {
                return false;
            }
            for (int i = 0; i < pending.Count; i++)
            {
                Shape a = submitted[i];
                Shape b = pending[i];
                if (!SameColor(a.Fill, b.Fill) || !SameColor(a.Stroke, b.Stroke)
                    || !Mathf.Approximately(a.StrokeWidth, b.StrokeWidth)
                    || a.Points.Count != b.Points.Count)
                {
                    return false;
                }
                for (int p = 0; p < a.Points.Count; p++)
                {
                    // 0.05 像素的容差：滚动偏移是浮点累加，逐帧有微小抖动，
                    // 严格相等会让它每帧都判定"变了"、每帧重建网格。
                    if ((a.Points[p] - b.Points[p]).sqrMagnitude > 0.0025f)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool SameColor(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) <= 0.004f
                && Mathf.Abs(a.g - b.g) <= 0.004f
                && Mathf.Abs(a.b - b.b) <= 0.004f
                && Mathf.Abs(a.a - b.a) <= 0.004f;
        }

        /// <summary>多边形的有向面积。正 = 逆时针，负 = 顺时针。</summary>
        private static float SignedArea(List<Vector2> points)
        {
            float sum = 0f;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                sum += (points[j].x * points[i].y) - (points[i].x * points[j].y);
            }
            return sum * 0.5f;
        }

        /// <summary>
        /// 这三个连续顶点能不能切下来当"耳朵"。
        ///
        /// 条件：prev→cur→next 是凸的（叉积为正，前提是逆时针），
        /// 且这个三角形里不含多边形其它顶点。少了后一条，凹多边形会切错。
        /// </summary>
        private static bool IsEar(List<Vector2> points, int prev, int cur, int next)
        {
            Vector2 a = points[prev];
            Vector2 b = points[cur];
            Vector2 c = points[next];

            // 叉积判凸：逆时针多边形里，凸顶点的叉积为正。
            float cross = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            if (cross <= 0f)
            {
                return false;
            }

            for (int i = 0; i < points.Count; i++)
            {
                if (i == prev || i == cur || i == next)
                {
                    continue;
                }
                if (PointInTriangle(points[i], a, b, c))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>点是否在三角形内（含边界）。</summary>
        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(hasNeg && hasPos);
        }

        /// <summary>往网格里加一个三角形（y 取负，和这个组件其它地方的换算一致）。</summary>
        private static void AddTriangle(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c,
            Color32 color)
        {
            int start = vh.currentVertCount;
            vh.AddVert(new Vector3(a.x, -a.y, 0f), color, Vector2.zero);
            vh.AddVert(new Vector3(b.x, -b.y, 0f), color, Vector2.zero);
            vh.AddVert(new Vector3(c.x, -c.y, 0f), color, Vector2.zero);
            vh.AddTriangle(start, start + 1, start + 2);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            for (int s = 0; s < submitted.Count; s++)
            {
                Shape shape = submitted[s];
                List<Vector2> points = shape.Points;
                if (points.Count < 3)
                {
                    continue;
                }

                // 局部 y 向下为正 → 顶点 y 取负（和 VerticalLineStripGraphic 同一换算）。
                Color32 fill = shape.Fill;
                Color32 stroke = shape.Stroke;

                // ── 填充：耳切法三角形化 ──
                //
                // **不能用扇形（fan）三角化**：那只对凸多边形成立。用户画的是
                // 任意多边形，凹进去的地方会被填到外面去 —— 实测就是"画了个
                // 方框，结果多出一块三角形，看起来像梯形"。
                //
                // 耳切法对任意简单多边形都正确：每次找一个"耳朵"（凸顶点，
                // 且它和相邻两点构成的三角形里不含其它顶点）切掉，直到只剩一个三角形。
                List<Vector2> work = new List<Vector2>(points);
                // 先统一成逆时针，凸凹判据才有一致的符号。
                if (SignedArea(work) < 0f)
                {
                    work.Reverse();
                }
                int guard = work.Count * work.Count + 8;
                while (work.Count >= 3 && guard-- > 0)
                {
                    bool clipped = false;
                    for (int i = 0; i < work.Count; i++)
                    {
                        int prev = (i + work.Count - 1) % work.Count;
                        int next = (i + 1) % work.Count;
                        if (!IsEar(work, prev, i, next))
                        {
                            continue;
                        }
                        AddTriangle(vh, work[prev], work[i], work[next], fill);
                        work.RemoveAt(i);
                        clipped = true;
                        break;
                    }
                    if (!clipped)
                    {
                        // 退化/自相交的数据：切不动了就停，剩下的不画。
                        // 宁可少填一块，也不要往界外糊一大片。
                        break;
                    }
                }
                if (work.Count == 3)
                {
                    AddTriangle(vh, work[0], work[1], work[2], fill);
                }

                // ── 描边：每段两条线拼一个矩形 ──
                float half = shape.StrokeWidth * 0.5f;
                for (int i = 0; i < points.Count; i++)
                {
                    Vector2 from = points[i];
                    Vector2 to = points[(i + 1) % points.Count];
                    Vector2 delta = to - from;
                    float length = delta.magnitude;
                    if (length < 0.001f)
                    {
                        continue;
                    }
                    // 法线：垂直于这一段，长度是半个线宽。
                    Vector2 normal = new Vector2(-delta.y, delta.x) / length * half;
                    Vector2 p0 = from - normal;
                    Vector2 p1 = from + normal;
                    Vector2 p2 = to + normal;
                    Vector2 p3 = to - normal;

                    int start = vh.currentVertCount;
                    vh.AddVert(new Vector3(p0.x, -p0.y, 0f), stroke, Vector2.zero);
                    vh.AddVert(new Vector3(p1.x, -p1.y, 0f), stroke, Vector2.zero);
                    vh.AddVert(new Vector3(p2.x, -p2.y, 0f), stroke, Vector2.zero);
                    vh.AddVert(new Vector3(p3.x, -p3.y, 0f), stroke, Vector2.zero);
                    vh.AddTriangle(start, start + 1, start + 2);
                    vh.AddTriangle(start + 2, start + 3, start);
                }
            }
        }
    }

    /// <summary>
    /// 浮层挡板上的「中键按下」回调。
    ///
    /// uGUI 的 `Button` 只吃左键，中键按在挡板上没人接 —— 菜单不关，
    /// 而中键平移也被挡板吞掉，表现就是"点了中键什么都没发生"。
    /// 这里补一个最小的处理器，按下就调 `OnPressed`（顺带把事件收掉，
    /// 不让它漏到下面去）。
    /// </summary>
    internal sealed class UiBlockerMiddleClick : MonoBehaviour, IPointerDownHandler
    {
        internal Action OnPressed;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Middle)
            {
                return;
            }
            if (OnPressed != null)
            {
                OnPressed();
            }
            eventData.Use();
        }
    }
}
