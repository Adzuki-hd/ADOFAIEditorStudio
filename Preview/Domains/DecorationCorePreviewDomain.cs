using System;
using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using ADOFAIEditorStudio.Preview.Timeline;
using DG.Tweening;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview.Domains
{
    /// <summary>
    /// 常见可视装饰物属性的绝对时间 MoveDecorations 求值。事件按
    /// 装饰物 tag 匹配，然后应用到游戏自己的 scrDecoration
    /// 实例上。
    /// </summary>
    internal sealed class DecorationCorePreviewDomain : IPreviewDomain
    {
        private sealed class MoveEvent
        {
            internal double Start;
            internal float Duration;

            /// <summary>
            /// 这条事件落在哪一格（`RepeatEvents` 展开出来的实例是**目标格**）。
            ///
            /// 同刻多条事件谁最后生效由它决定 —— 原生按 `scrVfxPlus.effects`
            /// 的顺序触发，而那个列表是 `PrepVfx` **按格号铺**出来的，
            /// 不是按事件数组顺序。见 `Evaluate` 里排序的注释。
            /// </summary>
            internal int Floor;
            internal Ease Ease;
            internal MaskingType Masking;
            internal bool HasMasking;
            internal bool HasUseMaskingDepth;
            internal bool UseMaskingDepth;
            internal bool HasMaskingFrontDepth;
            internal int MaskingFrontDepth;
            internal bool HasMaskingBackDepth;
            internal int MaskingBackDepth;
            internal bool HasVisible;
            internal bool Visible;
            internal bool HasPlacement;
            internal DecPlacementType Placement;
            internal bool HasPosition;
            internal Vector2 Position;
            internal bool HasPivot;
            internal Vector2 Pivot;
            internal bool HasRotation;
            internal float Rotation;
            internal bool HasScale;
            internal Vector2 Scale;
            internal bool HasColor;
            internal Color Color;
            internal bool HasOpacity;
            internal float Opacity;
            internal bool HasDepth;
            internal int Depth;
            internal bool HasParallax;
            internal Vector2 Parallax;
            internal bool HasParallaxOffset;
            internal Vector2 ParallaxOffset;

            /// <summary>
            /// 一次 decorationImage 换图。它属于原生事件，尽管不是
            /// MoveDecorations 式的 tween：谱面靠每帧发一个事件
            /// 来搭逐帧动画，每个事件指定下一张图，彼此用 angleOffset
            /// 隔开不到一拍。
            /// </summary>
            internal bool HasImage;
            internal string ImageFilename;

            /// <summary>
            /// 在谱面事件数组里的原始下标。
            ///
            /// 排序必须用它做第二键。原生是按数组顺序逐个
            /// 应用事件的（ApplyEventsToFloors 遍历 events 列表），
            /// 而开始时间相同的多条事件谁最后生效，就取决于那个顺序。
            ///
            /// 光按 Start 排序不够：Events 的填充是按 tag 分组的
            /// （一个装饰物的 tag 有多个时，先灌完第一个 tag 的桶
            /// 再灌第二个），所以同一时刻的"最后一条"会变成
            /// 某个 tag 桶里的最后一条，而不是数组里的最后一条。
            ///
            /// 在原版里量到：第 426 格上装饰物 rainbow.png 的 tag 是
            /// "flarer flare"，事件数组以 tag=flare 的 opacity=100 收尾，
            /// 但按 tag 分组会把 tag=flarer 的 opacity=5 排到后面，
            /// 于是那朵彩虹（5% 不透明度）一直显形，而原版看不见。
            /// </summary>
            internal int Order;
        }

        private sealed class DecorationState
        {
            internal scrDecoration Decoration;
            internal Vector2 Position;

            /// <summary>
            /// dec.startPos，原生效果 tween 位置的起点。不同于
            /// Position，后者镜像的是 dec.pivotPosVec。
            /// </summary>
            internal Vector2 Baseline;

            internal Vector2 Pivot;
            internal float Rotation;
            internal Vector2 Scale;
            internal Color Color;
            internal float Opacity;
            internal int Depth;
            internal DecPlacementType Placement;
            internal Vector2 Parallax;
            internal Vector2 ParallaxOffset;
            internal bool Visible;
            internal bool HasDepthState;

            // ── 连续量时间轴（纯函数，不是累加状态）──────────────────────
            //
            // **这是这一域最重要的一处结构。**
            //
            // 原来每个通道都写成 `value = Lerp(value, target, eased)` ——
            // 依赖上一轮的值，于是必须配一套折叠缓存来避免 O(n) 全量重放，
            // 而折叠态和当前态的一致性又成了新的 bug 源（2026-11-21 已整套删除）。
            //
            // 时间轴是 `t` 的纯函数：`TryEvaluate(t, fallback, out v)` 直接出结果，
            // 不读上一帧、不需要折叠，而且 `OriginValue` 取的是**前一条事件的
            // 终值** —— 恰好等于原版 `Kill(complete: true)` 的语义。
            //
            // 位置 / 视差偏移这几条存的是**绝对世界值**（Analyze 时把
            // `origin + offset × tileSize` 折算好）；其它通道存原始值。
            internal readonly ChannelTimeline PositionX = new ChannelTimeline();
            internal readonly ChannelTimeline PositionY = new ChannelTimeline();
            internal readonly ChannelTimeline PivotX = new ChannelTimeline();
            internal readonly ChannelTimeline PivotY = new ChannelTimeline();
            internal readonly ChannelTimeline RotationTrack = new ChannelTimeline();
            internal readonly ChannelTimeline ScaleXTrack = new ChannelTimeline();
            internal readonly ChannelTimeline ScaleYTrack = new ChannelTimeline();
            internal readonly ChannelTimeline ColorR = new ChannelTimeline();
            internal readonly ChannelTimeline ColorG = new ChannelTimeline();
            internal readonly ChannelTimeline ColorB = new ChannelTimeline();
            internal readonly ChannelTimeline ColorA = new ChannelTimeline();
            internal readonly ChannelTimeline OpacityTrack = new ChannelTimeline();
            internal readonly ChannelTimeline ParallaxX = new ChannelTimeline();
            internal readonly ChannelTimeline ParallaxY = new ChannelTimeline();
            internal readonly ChannelTimeline ParallaxOffsetX = new ChannelTimeline();
            internal readonly ChannelTimeline ParallaxOffsetY = new ChannelTimeline();

            /// <summary>遮罩目标 tag（`maskingTarget`），决定这片遮罩管谁。</summary>
            internal string MaskingTarget;

            internal string AppliedMaskingTarget;

            // ── 写入去重缓存 ────────────────────────────────────────────
            // Unity 对"被动过的对象"要付一次延迟处理成本，与改了几个属性无关。
            // 本谱 541 件装饰物里绝大多数整段没动，不去重就是每帧 541 × 6 次
            // setter，实测 DecorationCore 单帧 25ms（见日志 [PreviewCost]）。
            internal bool HasTransformApplied;
            internal Vector2 AppliedPosition;
            internal Vector2 AppliedPivot;
            internal float AppliedRotation;
            internal Vector2 AppliedScale;
            internal Color AppliedColor;
            internal Vector2 AppliedParallax;
            internal Vector2 AppliedParallaxOffset;
            internal DecPlacementType AppliedPlacement;
            internal bool MaskingApplied;
            internal MaskingType AppliedMasking;
            internal int LastMaskingResyncFrame = -100000;
            internal int LastMaskWriteFrame = -100000;
            /// <summary>该装饰物在 SettledAt 时刻之后直到 NextEventStart 都没有活动事件。</summary>
            internal bool Settled;
            internal float SettledAt;
            internal float NextEventStart;

            internal bool HasVisibleApplied;
            internal bool AppliedVisible;
            internal float AppliedOpacity;
            /// <summary>本帧求值出来的遮罩类型/可见性/透明度，供独立的遮罩通道使用。</summary>
            internal MaskingType FrameMasking;
            internal bool FrameVisible;
            internal float FrameOpacity;
            /// <summary>
            /// 本帧的遮罩深度范围。遮罩件的 SpriteMask 靠它决定「能裁到哪些
            /// 排序层上的图」，原版在 SetMaskingDepth 里按同样的值算。
            /// 不往下写的话，`VisibleOutsideMask` 会退化成「整片可见」——
            /// 一张铺满屏幕的大图就能把轨道整段盖住（杪夏第 214 格）。
            /// </summary>
            internal bool FrameUseMaskingDepth;
            internal int FrameMaskingFrontDepth = -1;
            internal int FrameMaskingBackDepth = -1;
            /// <summary>
            /// 作者到底写没写过这两个深度值。
            ///
            /// 原生 `SetMaskingDepth(front, back)` 对没写的那一端会取
            /// 「当前 SpriteMask 自己算出来的范围」，而不是当成 -1 ——
            /// 这个区别决定遮罩裁到哪一层，不能混。
            /// </summary>
            internal bool FrameHasMaskingFrontDepth;
            internal bool FrameHasMaskingBackDepth;
            /// <summary>
            /// 本帧算出来的视差（百分比）。种子可能是 0，事件才算数，
            /// 所以每帧都要把本帧值存下来给视差重算和探针用。
            /// </summary>
            internal Vector2 FrameParallax;


            /// <summary>上次驱动 AO 遮罩合成刷新的帧号。</summary>
            internal int LastAlphaMaskForceFrame = -1000;

            /// <summary>上次推给组件的排序层，只在真的变化时才重复写。</summary>
            internal bool DepthApplied;
            internal int AppliedDepth;

            /// <summary>
            /// 这件装饰物在谱面里的创建楼层（`decorations[i].floor`）。
            /// 早于这一格时它还不存在 —— 原生是走到那格才把它加进场景的。
            /// </summary>
            internal int CreationFloor;
            internal MaskingType Masking;
            internal bool HasMasking;
            internal bool UseMaskingDepth;
            internal int MaskingFrontDepth;
            internal int MaskingBackDepth;

            /// <summary>
            /// 本域上次通过 SetMaskingDepth 推下去的值，这样只在值
            /// 真正变化时才跑那个 setter。它会改写 SpriteMask 的排序层和
            /// 排序号，不是每帧都该重复做的事。
            /// </summary>
            internal bool MaskingDepthApplied;
            /// <summary>上次推下去的深度参数，用来去重（见 MaskingDepthApplied）。</summary>
            internal bool AppliedDepthUseMasking;
            internal int AppliedMaskingFrontDepth = int.MinValue;
            internal int AppliedMaskingBackDepth = int.MinValue;

            /// <summary>
            /// 本域是否把行星的世界坐标预加进了这个装饰物的 pivotPosVec。
            /// 退出预览时要还原，否则原生播放（那时 paused=false，原生自己
            /// 还会再加一次行星坐标）会偏移两遍。
            /// </summary>
            internal bool DisplacedForPlanet;

            /// <summary>
            /// 最近推给装饰物的图，这样只在活跃的图片事件变化时
            /// 才换图。sprite 加载不免费，而逐帧动画
            /// 每帧都有一个事件。
            /// </summary>
            internal string AppliedImage;
            /// <summary>上次记「换图失败」的时间（探针用，避免每帧刷屏）。</summary>
            internal float LastImageLogTime = -1000f;

            /// <summary>
            /// 装饰物创作时用的那张图，在有图片事件另行指定之前，
            /// 它就显示这张。每次求值都从这里起步，重放到当前
            /// 时间为止的事件，所以结果只取决于时间，而不取决于
            /// 播放头是从哪个方向过来的。
            ///
            /// 把 AppliedImage 跨求值留着，会让图片变成只写一次：
            /// 在 Factory 谱面上，pp4 装饰物在 567 格以 p4.1.png 创建，
            /// 在 615 格换成 p4.2.png，于是拖过 615 再拖回 567
            /// 它还显示 p4.2.png，因为 567 到 614 之间没有事件提到
            /// 图片，而带着的那个值从来没被重置。
            /// </summary>
            internal string DefaultImage;

            internal readonly List<MoveEvent> Events = new List<MoveEvent>();
        }

        private readonly List<DecorationState> states = new List<DecorationState>();

        /// <summary>
        /// `DecorationState.AppliedImage` 的初始哨兵：**还没有任何图被推过**。
        ///
        /// 必须不等于任何真实文件名，否则首帧的去重
        /// （`AppliedImage != imageFilename`）会把那次推送整个跳过 ——
        /// 装饰物就停在游戏初始化的默认贴图上，看起来就是「原版图标」。
        /// 文件名里不可能出现 NUL，拿它当哨兵最省事。
        /// </summary>
        private const string AppliedImageUnknown = "\0__none__";

        /// <summary>
        /// 「下一帧必须重算」。参数栏改勾选状态时置位 —— 求值器平时在播放头
        /// 不动的时候整帧早退，不置这一位就看不到改动。
        /// </summary>
        internal static bool PositionSeedDirty;

        /// <summary>行星跟随探针上一次输出的帧号，避免每帧刷屏。仅诊断时使用。</summary>
        private static int lastPlanetFollowProbeFrame = -1000;

        /// <summary>临时探针：1095 之后打一次「当前可见装饰物按原图分组」的汇总。</summary>

        /// <summary>是否按作者标记剔除隐藏的装饰物。</summary>
        private bool hiddenCulling;

        /// <summary>
        /// `SetText` 事件的时间表：给定 `t`，某个 tag 该显示什么字。
        ///
        /// 原版 `ffxSetTextPlus` 是一次性的状态切换（没有 duration），
        /// 所以这不是补间，是「查最后一条命中该 tag 的事件」。纯逻辑在
        /// <see cref="SetTextTrack"/> 里，这里只负责建表 + 写进组件。
        /// </summary>
        private readonly SetTextTrack setTextTrack = new SetTextTrack();

        /// <summary>
        /// 每件文字装饰物上一次推下去的文字。空串表示「还没写过」。
        ///
        /// **必须去重**：`SetText` 里 `text.text = newText` 会触发 TMP 重新
        /// 排版 + 一个协程算包围盒，几百件文字装饰物每帧重写一次就是灾难。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<scrTextDecoration, string> appliedText
            = new System.Collections.Generic.Dictionary<scrTextDecoration, string>();

        /// <summary>
        /// 每件文字装饰物**进入预览时**的文字（也就是 `AddText` 写的那个）。
        ///
        /// 回拖到第一条 `SetText` 之前时，原版显示的是初始文字 ——
        /// 没有这一份就只会「忘掉缓存」，组件上仍留着上一次推下去的字，
        /// 看起来就是"拖回去了字却变不回来"。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<scrTextDecoration, string> originalText
            = new System.Collections.Generic.Dictionary<scrTextDecoration, string>();

        /// <summary>只在预览里处理带遮罩的那几十件，避免在 500+ 件的主循环里逐件判断。</summary>
        private readonly System.Collections.Generic.List<DecorationState> maskCandidateStates
            = new System.Collections.Generic.List<DecorationState>(64);
        private readonly System.Collections.Generic.List<int> maskCandidates
            = new System.Collections.Generic.List<int>(64);

        // ── 装饰物探针 ────────────────────────────────────────────────────
        //
        // 只回答一个问题：**求值说该显示的装饰物，组件到底画没画？**
        //
        // 「不见了」有两种完全不同的原因：
        //   1. 求值把它判成隐藏（事件链 / 遮罩算错）；
        //   2. 求值要它显示，但 sprite 被清空、renderer 被关、mesh 路径没开。
        // 画面上看起来一模一样，日志里必须分开。所以这里只在「模型可见 + 实际没画」
        // 时记一行，恢复时再记一行，其余一概不写（否则 500 多件每帧都刷屏）。
        private sealed class ProbeEntry
        {
            internal bool Missing;
            internal float LastLogTime;
        }

        private readonly System.Collections.Generic.Dictionary<int, ProbeEntry> probeEntries
            = new System.Collections.Generic.Dictionary<int, ProbeEntry>();
        private float probeSummaryTime = -1000f;
        private bool lastLegacyMaskSetting = true;
        private bool simplifyMaskApplied;

        /// <summary>当前活着的预览实例。设置窗口那颗「导出装饰物状态」按钮要用。</summary>
        private static DecorationCorePreviewDomain activeInstance;

        /// <summary>
        /// 把当前这一帧所有装饰物的「模型状态 + 组件状态」整份写进日志。
        ///
        /// 探针只报异常，导出是给"某一段整片不见了"用的：拖到出问题的那一格，
        /// 点一次按钮，日志里就有 500 多行完整对照 —— 哪些是模型判了隐藏
        /// （opacity/scale/visible 是 0），哪些是模型要它显示但 sprite 已经是 null，
        /// 一眼能分开。
        /// </summary>
        internal static void DumpAll()
        {
            if (activeInstance == null)
            {
                Main.Logger.Log("[DecoProbe] 预览没在跑，无法导出装饰物状态。");
                return;
            }
            activeInstance.DumpStates();
        }

        private void DumpStates()
        {
            Main.Logger.Log("[DecoProbe] 导出：共 " + states.Count + " 件（模型 + 组件）");
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrDecoration decoration = state == null ? null : state.Decoration;
                if (decoration == null)
                {
                    continue;
                }
                scrVisualDecoration visual = decoration as scrVisualDecoration;
                SpriteRenderer renderer = visual == null ? null : visual.spriteRenderer;
                SpriteAlphaMask mask = visual == null ? null : visual.spriteAlphaMask;
                string tag = decoration.sourceLevelEvent == null
                    ? "?"
                    : AuthorString(decoration.sourceLevelEvent, "tag", "?");
                // 排序层 + 屏幕矩形：判断「谁压在轨道上」靠这两项，
                // 只看模型值分不出遮挡。
                string sorting = renderer == null
                    ? "-"
                    : renderer.sortingLayerName + ":" + renderer.sortingOrder;
                string screenRect = "-";
                Camera camera = scrCamera.instance == null ? null : scrCamera.instance.camobj;
                if (renderer != null && camera != null)
                {
                    Bounds worldBounds = renderer.bounds;
                    Vector3 minimum = camera.WorldToScreenPoint(worldBounds.min);
                    Vector3 maximum = camera.WorldToScreenPoint(worldBounds.max);
                    screenRect = minimum.x.ToString("0") + "," + minimum.y.ToString("0")
                        + "~" + maximum.x.ToString("0") + "," + maximum.y.ToString("0");
                }

                Main.Logger.Log("[DecoProbe] #" + i                    + " tag=" + tag
                    + " image=" + (state.AppliedImage ?? "")
                    + " floor=" + state.CreationFloor
                    + " 模型(visible=" + state.FrameVisible
                    + " opacity=" + state.FrameOpacity.ToString("F2")
                    + " scale=" + state.AppliedScale.x.ToString("F2") + "x"
                    + state.AppliedScale.y.ToString("F2")
                    + " depth=" + state.AppliedDepth
                    + " masking=" + state.FrameMasking
                    + " placement=" + state.AppliedPlacement + ")"
                    + " 组件(active=" + (decoration.gameObject != null
                        && decoration.gameObject.activeInHierarchy)
                    + " renderer=" + (renderer == null ? "无" : (renderer.enabled ? "开" : "关"))
                    + " sprite=" + (renderer == null || renderer.sprite == null
                        ? "null" : renderer.sprite.name)
                    + " mesh=" + (visual != null && visual.meshRendererObj != null
                        && visual.meshRendererObj.activeSelf ? "画" : "关")
                    + " spriteMask=" + (mask == null ? "无" : (mask.enabled ? "开" : "关"))
                    + " sort=" + sorting
                    + " rect=" + screenRect
                    + ").");
            }
        }

        /// <summary>单次求值允许改写的遮罩件数上限（分摊 O(n) 的缓存重算）。</summary>
        private const int MaskWritesPerEval = 8;

        // 统计累加器。真正输出走 PreviewDiagnostics（按帧聚合），
        // 这里只保留累加，方便以后接更细的分项。
        private int statDecorations;
        private long statImageTicks;
        private long statTransformTicks;
        private long statVisibleTicks;
        private long statModelTicks;
        private bool hasEvaluated;
        private float lastEvaluatedTime = float.NaN;
        private int lastEvaluatedFrame = -1000;

        // ── 整层消失看门狗 ─────────────────────────────────────────────
        //
        // 一个只回答「模型说要显示的东西，画面上到底有没有在画」的断言。
        // 它**不参与求值**：不改模型、不改组件，只在"整层都不见了"时
        // 报一行取证并做一次重分析。
        //
        // 为什么需要它：装饰物整层消失已经复现过多次，而每次的物理原因
        // 都不一样（组件被原生整批重建、被批量隐藏、渲染器被关掉、
        // 图被清空……），表现却完全一样。只靠逐个猜机制，
        // 一次复现要花掉几个会话。这里把"症状"变成一个可判定的信号：
        // 一旦成立，日志里就有当时的完整对账，同时自动重分析把它救回来
        // —— 用户不用删一个事件来恢复。
        private float lastLayerAuditTime = -1000f;
        private int layerGoneStreak;
        private bool layerGoneReported;
        private bool layerHealAttempted;
        private int lastLayerGoneLogFrame = -1000;

        /// <summary>
        /// 下一次求值开头先做一次重分析。由 <see cref="AuditWholeLayer"/> 置起，
        /// 在 <see cref="Evaluate"/> 开头消费 —— 不能在对账里直接调，
        /// 那会把正在遍历的 `states` 换掉。
        /// </summary>
        private static bool layerHealPending;

        /// <summary>每 0.25 秒对一次账。它只是几十次字段读，摊到帧上可忽略。</summary>
        private const float LayerAuditIntervalSeconds = 0.25f;

        /// <summary>连续两次对账都"整层不见了"才算成立，避开重建中的中间帧。</summary>
        private const int LayerGoneConfirmations = 2;

        /// <summary>模型说要显示的件数少于这个数就不判 —— 一两件太容易是巧合。</summary>
        private const int LayerGoneMinimum = 3;

        // 【临时探针】见求值主循环开头的说明，用来拆 `Deco.Model` 的两半。
        private static int probeBusy;
        private static int probeEventTicks;
        /// <summary>
        /// 【临时探针】本帧直接吃缓存、根本没重放的条数。
        /// 和 `Deco.Evts`（真正重放的条数）加起来才是「不做增量时要跑多少」。
        /// </summary>
        private static int probeCached;

        /// <summary>
        /// 【临时探针】本帧真正花在「回放历史事件」循环里的时间（Stopwatch 计数）。
        ///
        /// 为什么要单独量这一块：`Deco.Model` 把「读状态、查两次 AuthorHasKey、
        /// 二分定位、回放 cut 条事件、解析跟随行星」全算在一起。它涨到 2.9ms 时，
        /// 光看这个数分不清是**回放的条数太多**（482 件 × 平均上百条事件）还是
        /// 别的那几项贵。两种情况改法完全不同：前者要上增量游标 / 分段快照，
        /// 后者只要把 AuthorHasKey 之类挪到 Analyze 阶段预计算。
        /// 所以直接把这一段单独计时，和 `Deco.Evts`（回放条数）一比就有答案。
        /// </summary>
        private long statReplayTicks;

        // 临时：统计每帧各类工作量（定位 25ms 花在哪），修完删。

        // 临时诊断用（修完删）
        private string diagnosticSamples = string.Empty;

        /// <summary>是否剔除不透明度为 0 的装饰物（遮罩与粒子除外）。</summary>
        private bool cullTransparent;

        /// <summary>
        /// 这件装饰物的事件里有没有可能让它参与遮罩。
        ///
        /// 用来决定它要不要进 `maskCandidateStates`。判据取**保守**的一侧：
        /// 只要有一条事件可能写 `maskingType`，就登记。
        /// 多登记几件只是多几次遍历，漏登记则会让整类谱面的遮罩失效。
        ///
        /// **三种类型都算，不能只认 `Mask`。**
        ///
        /// `Mask` 是"当遮罩"，另外两种是"被遮"。写类型的那个循环
        /// （`ApplyMaskPass`）对三者一视同仁 —— 它写的是
        /// `spriteRenderer.maskInteraction`，`Mask` 走的是另一条
        /// `spriteMask.enabled` 分支。所以被遮的件同样必须进这张表。
        ///
        /// 只认 `Mask` 时，一件"作者初始 None、后来被设成
        /// VisibleOutsideMask"的装饰物永远进不了候选，`maskInteraction`
        /// 一直停在 `None` —— 它就不再被任何遮罩裁剪，整片压在画面上。
        ///
        /// 实测（`ViLLAGE OF CHRYSANTHEMUM`，309 格）：
        /// `Y_mg_st1_5` 被设成 `Mask`（深度 -30006），
        /// 同格 `Y_mg_st2_5` 被设成 `VisibleOutsideMask`。
        /// 前者进得了候选，后者进不了 —— 于是那几圈本该被挖空的地方
        /// 一直显示着 222 倍大的圆环，直到 336 格才被 opacity=0 收掉。
        /// </summary>
        private static bool MayBecomeMask(DecorationState state)
        {
            if (state == null || state.Events == null)
            {
                return false;
            }
            for (int i = 0; i < state.Events.Count; i++)
            {
                MoveEvent value = state.Events[i];
                if (value != null && value.HasMasking
                    && value.Masking != MaskingType.None)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>`maskingType` 是私有字段，反射结果缓存一次。</summary>
        private static System.Reflection.FieldInfo maskingTypeField;

        public string Name
        {
            get { return "DecorationCore"; }
        }

        public void Analyze(PreviewTimelineContext context)
        {
            activeInstance = this;
            // **把原生切到老遮罩管线，只切一次。**
            //
            // V15 管线对每件可见遮罩件逐帧重合成 RT（`ApplyAlphaMaskToRT`），
            // 杪夏 800 格附近几十件同时在画面里就是 4~9 帧。
            // 老管线只切 `spriteRenderer.enabled` / `spriteMask.enabled`。
            //
            // **必须只切一次**：这是全局位，逐帧对齐会让管理器反复重建装饰物的
            // 着色路径 —— 那是我之前引入过一次 120~150ms/帧的回归。
            ApplyLegacyMaskPipeline(Main.Settings == null || Main.Settings.UseLegacySpriteMask);
            lastLegacyMaskSetting = Main.Settings == null || Main.Settings.UseLegacySpriteMask;

            // **缺图装饰物的占位图，预览里不显示。**
            //
            // 原版对「名字写了但文件不存在」的处理是赋 `manager.defaultSprite`
            // （资源名 `DefaultNullDecoration`，一张占位图），专门用在编辑器里
            // 提醒作者"这件缺图"。它的显隐由 `ShowEmptyDecorations(bool)` 控制：
            // `scnEditor.Update` 进编辑器时 `show: true`，进播放时 `show: false`。
            //
            // 预览是"看着像播放"，该走后者那一档 —— 否则画面上会冒出一堆
            // 原版占位图标，看起来像渲染失败。用户报的就是这个。
            //
            // 只在第一次分析时切一次：它是全局开关，逐帧写会让管理器
            // 反复重建。
            ApplyEmptyDecorationVisibility(false);

            // **分析过就一定要重画一次。**
            //
            // 这两条早退状态（`hasEvaluated` / `lastEvaluatedTime`）属于实例，
            // 而重新分析的时候播放头往往没动。不重置的话第一次 Evaluate 就
            // 直接 return，新算出来的状态一份都没写下去 —— 用户看到的就是
            // 「勾回来了，位置没回，动一下播放头才瞬间归位」。
            hasEvaluated = false;
            lastEvaluatedTime = float.NaN;
            lastEvaluatedFrame = -1000;

            states.Clear();
            // **遮罩候选也要清。** 这个列表以前只增不清：每重分析一次就多塞
            // 一份同样内容的旧 state，里面还引用着上一次会话的组件。
            // ApplyMaskPass 每帧只有 8 次预算，旧条目越多，真正该更新的遮罩
            // 越可能轮不到 —— 表现就是遮罩件停在旧尺寸上。
            maskCandidateStates.Clear();
            probeEntries.Clear();
            simplifyMaskApplied = false;
            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null)
            {
                return;
            }

            Dictionary<string, List<MoveEvent>> taggedEvents = BuildTaggedEvents(context);
            BuildSetTextTrack(context);

            // **这条谱用不用遮罩深度范围？用就必须走 V15 管线。**
            //
            // 老 SpriteMask 管线（`disableV15Features = true`）只切
            // `spriteRenderer.enabled` / `spriteMask.enabled`，**不支持**
            // `maskingFrontDepth` / `maskingBackDepth` 那套自定义排序范围 ——
            // 用了这种参数的谱在老管线下是画错的（该裁的没裁、不该裁的裁了）。
            //
            // 而 V15 管线每帧对每件可见遮罩件重合成一张 RT（`ApplyAlphaMaskToRT`），
            // 杪夏实测单帧 140~280ms —— 又不能全局打开。
            //
            // 所以按谱面判断：**只有这条谱真写了深度范围才切 V15**。
            // 判据在 Analyse 阶段扫一遍就定，不用逐帧判断。
            // 见 `ADR-0009 预览还原度目标改为肉眼不可区分` 里「两条已拍板的取舍」。
            needsDepthRange = ScanForMaskingDepthRange(context);
            if (needsDepthRange && Main.Settings != null && Main.Settings.UseLegacySpriteMask)
            {
                // 用户在设置里开着「旧版遮罩」，但这条谱需要深度范围。
                // 以谱面正确性优先 —— 那几秒的卡顿比画错强。
                ApplyLegacyMaskPipeline(false);
                lastLegacyMaskSetting = false;
                Main.Logger.Log("[StaticPreview/DecorationCore] 这条谱用了遮罩深度范围，"
                    + "已切到 V15 管线（预览期间会有明显卡顿）。");
            }

            statDecorations = manager.allDecorations.Count;
            statImageTicks = 0L;
            statVisibleTicks = 0L;
            for (int i = 0; i < manager.allDecorations.Count; i++)
            {
                scrDecoration decoration = manager.allDecorations[i];
                // 文字装饰物的**原始文字**要在第一次分析时抓下来：
                // 它是「SetText 还没命中时该显示什么」的唯一来源，之后组件
                // 会被我们改写，就再也取不到了。
                scrTextDecoration textDecoration = decoration as scrTextDecoration;
                if (textDecoration != null && textDecoration.text != null
                    && !originalText.ContainsKey(textDecoration))
                {
                    originalText[textDecoration] = textDecoration.text.text;
                }
                if (decoration == null || decoration.sourceLevelEvent == null)
                {
                    continue;
                }

                DecorationState state = new DecorationState
                {
                    Decoration = decoration,
                    CreationFloor = decoration.sourceLevelEvent == null
                        ? 0
                        : decoration.sourceLevelEvent.floor,
                    // **位置也要从作者值起步，而且要认「禁用」。**
                    //
                    // 装饰物自己的位置由 `scrDecoration.Setup` 写死（它不看
                    // `disabled`），所以作者把「位置」勾掉之后，组件上还停在被
                    // 禁用的那个坐标上。谱面存盘时这个键不会写出去，重开后装饰物
                    // 回到落点；预览得跟上这一点，否则勾选框看起来毫无作用。
                    Position = AuthorPosition(decoration),
                    // **`Baseline` 就是 `startPos`，不要乘 `tileSize`。**
                    //
                    // 我一度在这里乘过 `tileSize`（想把 Camera 模式下的归一化
                    // 坐标"还原"成世界坐标），结果 `pivotPosVec` 被写成 `-2.247`
                    // 而不是原版的 `-1.500`：`screenRelativePos` 跟着偏，
                    // 两球间距从 13.333 变成 19.987。
                    //
                    // `startPos` 在 Camera 模式下就是 `screenRelativePos` 的
                    // 输入（`UpdateScreenClamp` 里 `/20 + 0.5`），原版全程用它，
                    // 不需要换算。
                    Baseline = decoration.startPos,
                    // **`Pivot` 也不能读组件当前值。**
                    //
                    // 这是和下面那三个种子（scale / color / opacity）同一条规矩，
                    // 只是它一直漏着，因为绝大多数装饰物的 pivotOffset 从来不变，
                    // 组件上的值和作者值永远相等 —— 直到有条 MoveDecorations
                    // 写了 `pivotOffset: [0, 0]`。
                    //
                    // 本谱（Chroma）`sed_starlgtwavf` 就是这种：
                    //
                    //     AddParticle   floor=2833  "pivotOffset": [0,120], relativeTo: Tile
                    //     MoveDecorations floor=2833  "pivotOffset": [0,0]
                    //
                    // 原版 Setup 按 [0,120]×tileSize 写出 Y=180（发射器在格子上方
                    // 180，屏幕外）；2833 那条事件再把它改成 0。
                    //
                    // 种子读组件的话：
                    //   · 第一次打开工作台 —— 组件还是原版 Setup 的 180，正确；
                    //   · 播过 2833 再拖回去 —— 组件已是 0，**种子被污染**，
                    //     发射器落回格子上，本该看不见的粒子就冒出来了。
                    // 用户实测的正是「第一次播放正常、拖回去再播放 Y 位置就错了」。
                    Pivot = AuthorPivot(decoration),
                    // **`rotation` 的种子恒为 0，不读组件上的 `rotAngle`。**
                    //
                    // 原生 `scrDecoration.Setup` 末尾是这么两句
                    // （反编译 `scrDecoration.cs:917`、`:931`）：
                    //
                    //     startRot = 作者写的 rotation;   // 绝对基准，由 SetRotation 那一层加
                    //     SetRotation(0f);               // ← rotAngle 从 0 起步
                    //
                    // 而 `SetRotation(a)` 的语义是 `pivotTrans.rotation = startRot + a`
                    // （`scrDecoration.cs:286`），所以模型里这个数就是 `rotAngle`
                    // 本身，创建时的原生值**与作者写的 rotation 无关，恒为 0**。
                    //
                    // 读组件会污染种子 —— 和 Pivot / Scale / Color / Opacity 是同一条规矩：
                    // `rotAngle` 是上一次求值或上一次原生播放留下来的值。
                    Rotation = 0f,
                    // **这三个必须从作者写的创建值起步，不能读组件上的当前值。**
                    //
                    // 组件上的值是「上一次求值/上一次播放留下的」：作者写的是
                    // `opacity: 0`（本谱的 5-hat.png 全是这样，等 1127 格才抬到
                    // 100），一旦播放曾经把它抬起来过，再拖回 1090 一带，种子就是
                    // 100 —— 帽子在它出场之前就画出来了。同一个原因还会让一堆
                    // 「创建时 scale 0 / color 透明」的装饰物提前露出来。
                    //
                    // 求值必须是时间的纯函数：种子取作者数据，事件链从 0 开始重放。
                    Scale = AuthorScale(decoration.sourceLevelEvent, decoration.scaleVec) / 100f,
                    Color = AuthorColor(decoration.sourceLevelEvent, "color", Color.white),
                    // **作者值里的 opacity 也不钳制上限。**
                    //
                    // 原生 `scrDecoration.SetOpacity` 是 `this.opacity = opacity;`
                    // 原样赋值，`ApplyColor` 再算 `color.a * opacity`，靠
                    // SpriteRenderer 的 alpha 自己饱和到 1。和轨道那套一样，
                    // `opacity: 400` + 半透明颜色 = 实心，作者用它拆亮度层。
                    // 钳到 1 会让这类装饰物比原版暗。
                    Opacity = Mathf.Max(0f, AuthorFloat(
                        decoration.sourceLevelEvent, "opacity", decoration.opacity * 100f) / 100f),
                    // **深度也要从作者值起步，而且第一帧就写下去。**
                    // 以前 HasDepthState 只在「深度事件走完」后才置真，
                    // 于是播放头从深度事件之后拖回前面时，组件还留着那条事件的
                    // 排序层 —— 一层错位就是「本该被挡住的东西跑到前面」。
                    Depth = (int)AuthorFloat(decoration.sourceLevelEvent, "depth", 0f),
                    HasDepthState = true,
                    Placement = decoration.placementType,
                    Parallax = decoration.parallax == null
                        ? Vector2.zero
                        : decoration.parallax.multiplier * 100f,
                    ParallaxOffset = decoration.parallaxOffset,
                    // 用事件逻辑上的可见性，不用实时渲染状态。
                    // scrDecoration.GetVisible() 把 alpha 折进了结果，所以一个
                    // 从不透明度 0 起步的装饰物会被快照成
                    // 不可见，然后被永久隐藏，因为之后只提高
                    // 不透明度的 MoveDecorations 事件并不会打开
                    // "visible" 属性。
                    Visible = decoration.sourceLevelEvent.visible,
                    // 装饰物自己的遮罩状态，从组件读，而不是
                    // 经过 isMask() 折叠。
                    //
                    // isMask() 只是「type == Mask」，所以把 VisibleInsideMask 和
                    // VisibleOutsideMask 播种成 None 会误报起始状态。这
                    // 在应用步骤也比较 isMask() 时无害——两端都读到
                    // false，setter 从没被调用，组件保持它的原生
                    // 值——但应用步骤一旦开始比较真实类型，这个
                    // 种子就每帧都和组件不一致，把遮罩剥掉了：
                    // 作者设定为被遮罩裁剪的背景，从关卡一开始就
                    // 完整画了出来。在 Factory 谱面上，p5c 装饰物是
                    // 深度 -9 处一个 260x700 的白色矩形，它的全部用途就是当遮罩，
                    // 没有真实值它就会渲染成一块白色遮挡物。
                    // **优先用作者写的 `maskingType`。**
                    //
                    // 从组件读有两个坑：组件上的私有字段可能是别的求值轮次留下的，
                    // 而且 `isMask()` 只折叠成 Mask / 非 Mask。一旦把作者写的
                    // `Mask` 读成了 `None`，那片遮罩就会被当成普通贴图**画出来**
                    // —— 它的图往往是一大块形状，直接盖住后面的东西（本谱 5-circle
                    // 的 `-m` 变体就是这样：depth -1 落在 Default 层，压在所有 Bg 层
                    // 的装饰物和轨道上）。
                    Masking = AuthorMasking(decoration.sourceLevelEvent)
                        ?? ReadMaskingType(decoration as scrVisualDecoration)
                        ?? (decoration is scrVisualDecoration maskSource && maskSource.isMask()
                            ? MaskingType.Mask
                            : MaskingType.None),
                    // 从作者写的值播种，跟 Masking 从组件播种的方式一致。
                    // SetMaskingDepth 从这些值重新推导 SpriteMask 的排序范围，
                    // 所以起始值错了就会裁剪错的那一段，直到某个事件
                    // 碰巧又把它重申一遍。
                    // `useMaskingDepth` 在谱面里写的是 **"Enabled" / "Disabled" 字符串**，
                    // `GetBool` 是硬转换，会失败并落回 false —— 于是「自定义遮罩深度」
                    // 被当成关闭，`spriteMask.isCustomRangeActive` 被写成 false，
                    // 遮罩范围从 1~1 变成默认全范围：本该只裁一小段深度的遮罩
                    // 变成到处都裁，后面整段画面异常。用解析器读字符串。
                    MaskingTarget = AuthorString(decoration.sourceLevelEvent, "maskingTarget", null),
                    UseMaskingDepth = AuthorBool(
                        decoration.sourceLevelEvent, "useMaskingDepth", false),
                    MaskingFrontDepth = AuthorInt(decoration.sourceLevelEvent, "maskingFrontDepth", -1),
                    MaskingBackDepth = AuthorInt(decoration.sourceLevelEvent, "maskingBackDepth", -1)
                };

                // 作者写的图是每次求值重放的起点，所以
                // 向后拖动和向前拖动落在同一个 sprite 上。
                state.DefaultImage = AuthorString(decoration.sourceLevelEvent, "decorationImage", string.Empty);

                // **`AppliedImage` 不能跟着初始化成作者图名。**
                //
                // 它记的是「上一次真的推给装饰物的图」，更新循环用
                //     if (AppliedImage != imageFilename) ApplyImage(...)
                // 做去重。初始值等于作者图名，首帧两者就相等 —— 那次
                // `ApplyImage` **永远不会被调用**，装饰物保持游戏初始化时
                // 的默认贴图。
                //
                // 这正是用户报的「装饰物显示成原版图标」：谱面引用了
                // `BG.png` / `Vignette_Black.png`，文件不在谱面目录里，
                // 本该被清空贴图，却因为这条去重一次都没走到。
                //
                // 用一个不可能等于任何文件名的哨兵，保证首帧必然推一次。
                state.AppliedImage = AppliedImageUnknown;

                string tag = AuthorString(decoration.sourceLevelEvent, "tag", string.Empty);
                string[] tags = string.IsNullOrEmpty(tag)
                    ? new[] { "NO TAG" }
                    : tag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                HashSet<MoveEvent> unique = new HashSet<MoveEvent>();
                for (int tagIndex = 0; tagIndex < tags.Length; tagIndex++)
                {
                    List<MoveEvent> bucket;
                    if (!taggedEvents.TryGetValue(tags[tagIndex], out bucket))
                    {
                        continue;
                    }

                    for (int eventIndex = 0; eventIndex < bucket.Count; eventIndex++)
                    {
                        if (unique.Add(bucket[eventIndex]))
                        {
                            state.Events.Add(bucket[eventIndex]);
                        }
                    }
                }

                // **同刻次序：先按格号，再按数组下标。**
                //
                // 「谁最后生效」决定交叠通道的起点（`OriginValue` 取前一条的终值），
                // 所以同一开始时刻的两条事件谁在后面，会决定这一段是
                // 「从 A 平滑走到 B」还是「先瞬跳到 A 再从 A 走到 B」。
                //
                // 原生的排序在 `scnGame.cs:1804-1806`（`PrepVfx` 末尾）：
                //
                //     effects = effects
                //         .OrderBy(fx => fx.startTime - fx.startEffectOffset)
                //         .ThenBy(fx => fx.floor.seqID);
                //
                // `OrderBy` 是稳定排序，同格同刻保持 `PrepVfx` 的添加顺序
                // （即事件数组顺序）。所以键序是：
                //
                //     键序 = (Start, Floor, Order)
                //
                // **曾经误以为这里是"按格号铺、单指针不排序"（`Update` 里的
                // `break` 看着像），据此加过一段"前缀累计 Start"的折算。
                // 那是错的：`PrepVfx` 确实排过序，折算把遮罩件的时间推乱，
                // `bfbfbf1.png`（`Spcbge0`）该被裁掉却露了出来。已回退。**
                //
                // 只用 (Start, Order) 在 China-混 上就会错：格 57 的展开实例
                // 和格 71 那条同刻（23.0 秒），桶下标恰好把 71 格那条排到前面，
                // 于是 clone 赢、起点变成 -3，画面是「+3 瞬跳到 -3 再往上爬」；
                // 原生是 71 格那条赢、起点 +3，平滑往下走。
                //
                // **注意 `MoveEvent` 是类（引用类型）**，`state.Events` 与
                // `taggedEvents` 的桶共享同一个对象。这里只排序引用、不改字段，
                // 所以安全；任何"改事件字段"的预处理都必须先 `Clone()`，
                // 否则会污染共用这条事件的其他装饰物（2026-12-02 已踩过一次）。
                PreviewStableSort.Sort(state.Events, (left, right) =>
                    PreviewEventOrder.Compare(
                        left.Start, left.Floor, left.Order,
                        right.Start, right.Floor, right.Order));

                BuildTimelines(state, context.TileSize);
                states.Add(state);
                // 只把可能变成遮罩的那几十件登记成候选，主循环不再逐件判断。
                //
                // **判据不能只看 `state.Masking`（作者初始值）。** 它只在
                // Analyze 时按作者写的 `maskingType` 播种一次，而遮罩类型
                // 是**可以被后续 MoveDecorations 改的**。Factory 谱面的 `p5c`
                // 就是这一种：作者初始写 `None`，722 格才设成 `Mask`。
                // 只看初始值的话它永远进不了这个列表，722 格之后即使模型
                // 算出了 `Mask`，那个写类型的循环也不会遍历到它 ——
                // 遮罩从来不存在，被它裁的 `pp4 / p4.3.1 / p4.3.2`
                // 就整片显示出来了。
                //
                // 所以再加一条：**只要它的事件里有任何一条可能写
                // `maskingType`，就得算候选。** 这个判据是保守的（多登记几件
                // 只多一点遍历，不会有副作用），但能覆盖"初始不是遮罩、
                // 后来变成遮罩"的整类谱面。
                if (decoration is scrVisualDecoration
                    && (state.Masking != MaskingType.None || MayBecomeMask(state)))
                {
                    maskCandidateStates.Add(state);
                }
            }

            int totalEvents = 0;
            int matchedDecorations = 0;
            for (int i = 0; i < states.Count; i++)
            {
                totalEvents += states[i].Events.Count;
                if (states[i].Events.Count > 0)
                {
                    matchedDecorations++;
                }
            }

            Main.Logger.Log("[StaticPreview/DecorationCore] analyzed " + states.Count
                + " decorations; taggedEvents=" + taggedEvents.Count
                + " matched=" + matchedDecorations
                + " totalBinding=" + totalEvents + ".");
        }

        public void Evaluate(PreviewEvaluationFrame frame)
        {

            // **同一时间点只算一次。**
            //
            // 求值器一帧会被调用 3~4 次（同一帧内多个调用点），而装饰物域是这里
            // 最重的域：每件装饰物要跑完事件表、写 6 类属性。实测同一帧重复计算
            // 占掉了全部装饰物开销的四分之三。
            float frameTime = frame.Time;

            // **看门狗要求重分析时，在这一帧的开头做。**
            //
            // 放在早退之前：整层不见了的时候播放头往往一动不动，
            // 正好是最容易被"时间没变"挡掉的情形。
            // 放在这里而不是在 `AuditWholeLayer` 里直接调：重分析会把
            // `states` 整个换掉，在遍历中途换数组是自找麻烦。
            if (layerHealPending)
            {
                layerHealPending = false;
                scnEditor healEditor = scnEditor.instance;
                if (healEditor == null
                    || !PreviewEvaluationEngine.TryReanalyze(healEditor))
                {
                    Main.Logger.Warning("[DecoWatch] 重分析自愈失败，装饰物可能仍然不显示。");
                }
                else
                {
                    Main.Logger.Log("[DecoWatch] 已重分析，等待下一帧重新写入装饰物状态。");
                }
                return;
            }

            // **勾选状态变了要能立刻重算。**
            //
            // 下面那两条早退（时间没变就不重算、两帧一推）是性能的命根子，
            // 可它们也意味着「播放头不动时，参数怎么改画面都不会更新」——
            // 用户看到的就是「勾回来位置不动，动一下播放头才瞬间归位」。
            // 所以参数栏改动时置一个脏位，这一帧绕过两条早退。
            bool reseed = PositionSeedDirty;
            if (reseed)
            {
                PositionSeedDirty = false;
            }
            if (!reseed
                && hasEvaluated
                && Mathf.Abs(frameTime - lastEvaluatedTime) <= 0.00001f)
            {
                return;
            }

            // **每帧推一次（2026-10-31：2 → 1）。**
            //
            // 这条门控是「装饰物域越玩越卡」那个时代的产物 —— 当时的账单是
            // 单次 79~99ms、105 件装饰物全量重放，所以隔帧跳过换来整体帧率翻倍。
            // 后来两条优化把那个问题的根换掉了：
            //   · 定型跳过 —— 没有活动事件的装饰物整件 `continue`；
            //   · 折叠缓存 —— 播完的前缀只算一次。
            // 现在同一段谱面（256.9s，正好是 2285 格之后）实测 `DecorationCore`
            // 只有 0.00~0.01ms；整份日志里中位 0.20ms、p90 0.51ms —— 而这**已经
            // 是隔帧之后减半的值**。也就是说这条门控现在能再省的只剩 0.2ms 上下，
            // 换来的是可见的画面缺陷：
            //
            // **装饰物位置每两帧才更新一次，而相机每帧都在走。** 单看装饰物是
            // 一顿一顿的，叠上相机就变成两者的相对抖动。谱面 2285 格之后的
            // `fg` / `fg1` / `fg2` 是 `duration=1000` 拍、`Linear` 的超长慢速移动
            // （1000 拍在 128 BPM 下是 468 秒，几乎铺满整个尾声），整段都在这种
            // 情况下播放 —— 用户看到的就是「一卡一卡类似步进，没有平缓」。
            //
            // 改成 1 以后「同一帧只算一次」这件事没有丢：求值器一帧会调这个域
            // 3~4 次，第二次进来时 `Time.frameCount - lastEvaluatedFrame == 0 < 1`，
            // 照样被挡掉。所以这条门控从「隔帧」退化成「同帧去重」，正好是它
            // 现在唯一还付得起的那部分价值。
            const int EvaluateStride = 1;
            if (!reseed && hasEvaluated && Time.frameCount - lastEvaluatedFrame < EvaluateStride)
            {
                return;
            }
            lastEvaluatedFrame = Time.frameCount;
            hasEvaluated = true;
            lastEvaluatedTime = frameTime;

            // 设置里切「旧版遮罩」要当场生效（否则得重开工作台）。
            // 只在值真的变化时切换全局位 —— 每帧对齐会让管理器重建着色路径。
            // **这条谱需要深度范围时，无论设置怎么选都不能走老管线。**
            // 见 `Analyze` 里 `needsDepthRange` 那段说明。
            bool wantLegacyMask = (Main.Settings == null || Main.Settings.UseLegacySpriteMask)
                && !needsDepthRange;
            if (wantLegacyMask != lastLegacyMaskSetting)
            {
                lastLegacyMaskSetting = wantLegacyMask;
                ApplyLegacyMaskPipeline(wantLegacyMask);
                for (int i = 0; i < states.Count; i++)
                {
                    states[i].HasVisibleApplied = false;
                    states[i].MaskingApplied = false;
                    states[i].MaskingDepthApplied = false;
                }
            }

            if (reseed)
            {
                // 起点按作者数据重算，并把「已经摆过」的标记清掉，
                // 让这一帧真的把新位置写下去。
                for (int i = 0; i < states.Count; i++)
                {
                    DecorationState dirty = states[i];
                    if (dirty.Decoration == null)
                    {
                        continue;
                    }
                    dirty.Position = AuthorPosition(dirty.Decoration);
                    dirty.HasTransformApplied = false;
                    dirty.Settled = false;
                }
            }

            // **预览期间切到老遮罩管线。**
            //
            // V15 管线：每件可见遮罩件每帧一张 RT（`ApplyAlphaMaskToRT`），
            // 杪夏实测单帧 140~280ms。
            // 老管线：只切 renderer / spriteMask 的 enabled，几十件也无压力。
            // 代价是不支持 maskingFrontDepth/BackDepth 那套自定义深度范围。
            // **不要改 `disableV15Features`。**
            //
            // 它是全局开关，原生各处都会读；预览里每帧去对齐它会让管理器重建
            // 装饰物的着色路径 —— 实测单帧 120~150ms，比遮罩本身还贵。
            // 老管线的选择只影响我们自己怎么写遮罩，不动这个全局位。
            bool legacyMask = Main.Settings != null && Main.Settings.UseLegacySpriteMask
                && ADOBase.controller != null && ADOBase.controller.disableV15Features;

            hiddenCulling = Main.Settings != null && Main.Settings.CullHiddenDecorations;
            cullTransparent = Main.Settings != null && Main.Settings.CullTransparentDecorations;

            // 【临时探针】把 `Deco.Model` 拆成两个可判定的量：
            //   Deco.Busy = 本帧真正参与求值的件数（越过定型跳过的那些）
            //   Deco.Evts = 这些件这一帧一共重放了多少条事件
            // 744 行那个回放循环是从第 0 条事件开始的 O(cut)，而每帧会求值多次。
            // 不先量出这两个数，就分不清 1.94ms 是「件数太多」还是「每件重放的历史太长」，
            // 也就不知道该改增量游标还是该改定型判定。
            probeBusy = 0;
            probeEventTicks = 0;
            probeCached = 0;
            statReplayTicks = 0;

            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrDecoration decoration = state.Decoration;
                if (decoration == null)
                {
                    continue;
                }

                // 种子不在这里逐个读出来 —— 连续量由 16 条时间轴按 t 求值，
                // 离散量由下面的反向扫描取「最近一条」。
                // 定型跳过的那件装饰物于是连这些字段读都省了。
                long modelStart = System.Diagnostics.Stopwatch.GetTimestamp();
                // **定型期整件跳过。**
                //
                // 装饰物域的固定开销几乎全是"读组件属性 + 写回组件属性"，
                // 与动画是否在跑无关。本谱 105 件装饰物里绝大多数整段不动，
                // 却每帧被读一遍、写一遍 —— 单帧 20ms 就是这么来的。
                // 上一轮已经算过"下一个事件的开始时刻"，在它到来之前没有任何
                // 属性会变，直接 continue。
                if (state.Settled
                    && frame.Time >= state.SettledAt
                    && frame.Time < state.NextEventStart)
                {
                    // 【临时探针】186 格之后那批小物件（o1~o4 / b1~b4）的动画
                    continue;
                }

                probeBusy++;

                // 作者是否写过这两个值：种子里读到的是"作者写的或默认 -1"，
                // 无法区分，所以直接查源事件有没有这个键。
                // （这两项是「作者写没写」的静态事实，不随求值变化。）
                bool hasMaskingFrontDepth = AuthorHasKey(
                    state.Decoration.sourceLevelEvent, "maskingFrontDepth");
                bool hasMaskingBackDepth = AuthorHasKey(
                    state.Decoration.sourceLevelEvent, "maskingBackDepth");

                // **先把"当前时刻之前的事件"用二分定位，再从后往前找仍在跑的那几条。**
                //
                // 原来是线性扫：播放头越靠后，扫过的历史事件越多 —— 本谱 3257 条动作，
                // 105 件装饰物各扫一遍，帧时随播放推进从 23ms 涨到 50ms，
                // 就是"越玩越卡"本身。事件表已按 Start 排序（Analyze 里排过），
                // 所以可以二分；活动判定只需回看最近若干条（缓动时长有限）。
                int eventCount = state.Events.Count;
                int cut = UpperBoundByStart(state.Events, frame.Time);
                float nextEventStart = cut < eventCount
                    ? (float)state.Events[cut].Start
                    : float.PositiveInfinity;

                // ── 连续量：16 条时间轴，纯函数求值 ───────────────────────
                //
                // **不再有回放循环，也不再有折叠缓存。**
                //
                // 每条通道一次 `TryEvaluate`（一次二分），起点由时间轴自己
                // 从「前一条事件的终值」取 —— 那正是原版 `Kill(complete:true)`
                // 的语义，且与播放头怎么走到这里无关。
                double t = frame.Time;
                Vector2 position;
                position.x = EvalTimeline(state.PositionX, t, state.Position.x);
                position.y = EvalTimeline(state.PositionY, t, state.Position.y);
                Vector2 pivot;
                pivot.x = EvalTimeline(state.PivotX, t, state.Pivot.x);
                pivot.y = EvalTimeline(state.PivotY, t, state.Pivot.y);

                float rotation = EvalTimeline(state.RotationTrack, t, state.Rotation);
                Vector2 scale;
                scale.x = EvalTimeline(state.ScaleXTrack, t, state.Scale.x);
                scale.y = EvalTimeline(state.ScaleYTrack, t, state.Scale.y);
                Color color;
                color.r = EvalTimeline(state.ColorR, t, state.Color.r);
                color.g = EvalTimeline(state.ColorG, t, state.Color.g);
                color.b = EvalTimeline(state.ColorB, t, state.Color.b);
                color.a = EvalTimeline(state.ColorA, t, state.Color.a);
                float opacity = EvalTimeline(state.OpacityTrack, t, state.Opacity);
                Vector2 parallax;
                parallax.x = EvalTimeline(state.ParallaxX, t, state.Parallax.x);
                parallax.y = EvalTimeline(state.ParallaxY, t, state.Parallax.y);
                Vector2 parallaxOffset;
                parallaxOffset.x = EvalTimeline(state.ParallaxOffsetX, t, state.ParallaxOffset.x);
                parallaxOffset.y = EvalTimeline(state.ParallaxOffsetY, t, state.ParallaxOffset.y);

                // ── 离散量：最后一条已开始的事件说了算 ──────────────────
                //
                // visible / depth / masking / image 没有缓动，语义就是
                // 「<= t 的最后一条写了该属性的事件」。仍然走 `state.Events`
                // （按 `(Start, Order)` 排好），但只做一次反向扫描，
                // 不做插值。
                int depth = state.Depth;
                bool hasDepthState = state.HasDepthState;
                DecPlacementType placement = state.Placement;
                bool visible = state.Visible;
                MaskingType masking = state.Masking;
                bool useMaskingDepth = state.UseMaskingDepth;
                int maskingFrontDepth = state.MaskingFrontDepth;
                int maskingBackDepth = state.MaskingBackDepth;
                string imageFilename = state.DefaultImage;
                // **每个通道各自「只取最近一条」，不能互相覆盖。**
                //
                // 这个循环必须从后往前走，而且某个通道一旦被最近的已开始事件
                // 写过，就不能再被更早的事件覆盖 —— 否则取到的是**最早**那条，
                // 遮罩类型会停在初始值上，该消失的装饰物全都不消失。
                bool visibleFound = false;
                bool placementFound = false;
                bool maskingFound = false;
                bool useMaskingDepthFound = false;
                bool frontFound = false;
                bool backFound = false;
                bool depthFound = false;
                bool imageFound = false;
                for (int scan = cut - 1; scan >= 0; scan--)
                {
                    MoveEvent scanEvent = state.Events[scan];
                    if (!visibleFound && scanEvent.HasVisible)
                    {
                        visible = scanEvent.Visible;
                        visibleFound = true;
                    }
                    if (!placementFound && scanEvent.HasPlacement)
                    {
                        placement = scanEvent.Placement;
                        placementFound = true;
                    }
                    if (!maskingFound && scanEvent.HasMasking)
                    {
                        masking = scanEvent.Masking;
                        maskingFound = true;
                    }
                    if (!useMaskingDepthFound && scanEvent.HasUseMaskingDepth)
                    {
                        useMaskingDepth = scanEvent.UseMaskingDepth;
                        useMaskingDepthFound = true;
                    }
                    if (!frontFound && scanEvent.HasMaskingFrontDepth)
                    {
                        maskingFrontDepth = scanEvent.MaskingFrontDepth;
                        frontFound = true;
                    }
                    if (!backFound && scanEvent.HasMaskingBackDepth)
                    {
                        maskingBackDepth = scanEvent.MaskingBackDepth;
                        backFound = true;
                    }
                    if (!depthFound && scanEvent.HasDepth)
                    {
                        depth = scanEvent.Depth;
                        hasDepthState = true;
                        depthFound = true;
                    }
                    if (!imageFound && scanEvent.HasImage)
                    {
                        imageFilename = scanEvent.ImageFilename;
                        imageFound = true;
                    }
                    if (visibleFound && placementFound && maskingFound
                        && useMaskingDepthFound && frontFound && backFound
                        && depthFound && imageFound)
                    {
                        break;
                    }
                }

                bool anyActive = false;
                const int ActiveLookBack = 256;
                int lookBackFrom = cut - 1;
                int lookBackTo = Mathf.Max(0, cut - ActiveLookBack);
                for (int probe = lookBackFrom; probe >= lookBackTo; probe--)
                {
                    MoveEvent candidate = state.Events[probe];
                    // **零时长事件不算"仍在活动"。**
                    // 原来写成 `Duration <= 0 || time <= Start + Duration`，
                    // 于是回看窗口里只要有一条零时长事件，anyActive 就恒为真，
                    // 定型判定永远不成立、整件跳过从不触发 —— 这是 12~16ms
                    // 固定开销的直接原因。零时长只在恰好落在该时刻时才算活动。
                    if (frame.Time <= candidate.Start + candidate.Duration)
                    {
                        anyActive = true;
                        break;
                    }
                }

                // 无条件写入。
                //
                // 试过为性能跳过「输入看起来没变」的 setter，
                // 两次都不得不回滚。这些 setter 不是纯赋值：
                // SetPosition 会跑 UpdatePosition，它还会刷新视差锚点
                // （parallax.SetNewStartPosition / posCamAtStart）并重新应用旋转、
                // 缩放和颜色。这些依赖相机和父格，所以
                // 「输入没变」并不等于「调用没必要」——相机移动时
                // 一个没变的装饰物仍然需要重新摆位。
                //
                // 此外 SetVisible 还是按类型分支的（renderer 标志、text 标志、
                // activeObject、particle 的 GameObject，或者干脆什么都不做），所以
                // 没有一个缓存值能预测它。
                // **`LastPosition` 不能真的改放置类型。**
                //
                // 原生 `ffxMoveDecorationsPlus.StartEffect` 里那句是有条件的：
                //     if (ADOBase.customLevel && movementTypeUsed
                //         && movementType != DecPlacementType.LastPosition)
                //         dec.SetPlacementType(movementType);
                // 特意把 `LastPosition` 排除了 —— 它的语义只是「用当前落点当基准」，
                // 不是「换成 LastPosition 模式」。
                //
                // 这里原来无条件调，于是写了 `relativeTo: LastPosition` 的
                // `MoveDecorations` 会把一颗 `relativeTo: Camera` 的装饰物
                // 从 Camera 改成 LastPosition：`parallax.clampToScreen` 掉成 false，
                // `screenRelativePos` 不再生效，位置改由 `startPos + 偏移` 算 ——
                // 换了一整套坐标系。实测原版间距 2.625、AES 4.475，且 AES
                // 还会先卡在 ±10 再跳回来。
                if (placement != decoration.placementType
                    && placement != DecPlacementType.LastPosition)
                {
                    decoration.SetPlacementType(placement);
                }

                // 两次剔除，都是关于「别去碰看不见的装饰物」。
                //
                // 给装饰物推 transform 的开销与它的 CPU 成本不成比例：
                // 从下面那块里去掉任意单个 setter 没带来任何变化，而
                // 整个去掉一个装饰物的写入块却有效果。开销来自 Unity 对
                // 被动过对象的延迟处理，每个装饰物只付一次，与改了多少个
                // 属性无关。所以真正的杠杆是「碰了多少个装饰物」，
                // 而不是「往每个里写了多少」。
                //
                // hidden：作者填的 `visible` 标记为隐藏，且当前没有在渲染。
                // currently rendering.
                // transparent：不透明度为 0。光看作者标记不够——在
                //   Not Too Long 谱面上，1253 个装饰物里有 1001 个作者标记为可见，而每帧写入的
                //   646 个里有 490 个不透明度是 0。
                bool skipHiddenWrites = hiddenCulling
                    && !visible
                    && !decoration.GetVisible();
                // transparent 剔除：不透明度为 0 就当它看不见，省掉这组 setter。
                //
                // **但粒子装饰物不适用**：`SetOpacity` 走的是 `ApplyColor`，
                // 对 `scrParticleDecoration` 只是改
                // `main.startColor = colorGradient` —— **已经在飞的粒子不受影响，
                // 系统照样在喷**。也就是说"opacity 0"对粒子根本不是"看不见"。
                //
                // 以前这里一视同仁，于是凡是「`opacity: 0` 和 `SetParticle Start`
                // 一起发」的谱面（本谱 739 / 754 的 `6-7 6-8 6-9 6-16` 正是），
                // 发射器的 position / rotation / scale **整段被跳过**：原生每帧
                // 都在跟着父格移动旋转，求值器却把它们冻在旧位置旧角度上，
                // 而粒子还在照常往外喷 —— 用户看到的就是"727 格之后角度和位置
                // 全都错了"。
                // **遮罩件同样不能按“不透明度 0”剔除。**
                //
                // 遮罩的失效方式只有三种：`visible` 关掉、缩放归零、移出遮罩深度范围。
                // 改不透明度对它没有任何作用 —— 但它的动画恰恰是**缩放**（圆圈从小放大
                // 去覆盖画面）。一旦按 opacity 跳过 transform 写入，遮罩就冻在某一帧的
                // 大小上：该收缩的不收缩、该消失的一直在裁，整段画面跟着错。
                //
                // 对比原生导出（1150 格）：183/244 件遮罩 opacity≈0，
                // 原生 scale=0.00，预览却停在 0.32 / 0.74 / 2.5 —— 就是这个剔除造成的。
                bool skipTransparentWrites = cullTransparent
                    && opacity <= 0.001f
                    && !(decoration is scrParticleDecoration)
                    && masking != MaskingType.Mask;

                // 不透明度无条件写入，放在下面那块之外。
                //
                // 它是 transparent 剔除所依据的值，所以把它留在块里会让
                // 那个剔除变成单向的：一个变透明的装饰物从此被跳过，
                // 再也淡不回来，因为唯一能把它不透明度重新抬起来的
                // 那次写入也会被跳过。
                // **只在值变时才写。** 原来是无条件写，510 件 × 每帧 3 次求值
                // 就是 1500 次 `SetOpacity`，而它内部走 `ApplyColor` → 材质写入。
                // 值没变时写入毫无意义（透明剔除依据的是本帧算出来的 opacity，
                // 不是组件上的旧值，所以去掉无条件写不影响那条剔除）。
                if (!state.HasTransformApplied
                    || Mathf.Abs(opacity - state.AppliedOpacity) > 0.0005f)
                {
                    decoration.SetOpacity(Mathf.Max(0f, opacity));
                    state.AppliedOpacity = opacity;
                }

                // relativeTo = Red/Blue/GreenPlanet 的装饰物跟着球走。
                //
                // 原生 scrDecoration.UpdatePosition 是这么算的：
                //
                //   vector2 = pivotPosVec + ((!controller.paused && followPlanet != null)
                //                            ? (Vector2)followPlanet.transform.position
                //                            : Vector2.zero);
                //
                // 编辑器里 controller.paused 恒为 true，那一项就恒为 0 —— 于是
                // 这类装饰物全塌到 pivotPosVec 上。而它们通常写的是
                // position: [0,0]，等于全部堆在世界原点。表现就是「作者把球缩成 0、
                // 用两个圆形装饰物代替球，工作台里两个圆一个都不在球身上」。
                //
                // 这里把行星当前的世界坐标**预加进传给 SetPosition 的坐标**：原生
                // 那一步再加 0，结果正好是「跟着球」。这一手是刻意的——
                // 另一条路（临时把 controller.paused 置 false 再调）只能让偏移落到
                // parallax 的 startPosition 上，而 scrDecorationManager.LateUpdate
                // 每帧都会拿 pivotPosVec 重算一次（暂停时加 0），两边交替写，
                // 装饰物会在球和原点之间来回弹。预加进 pivotPosVec，则不管谁后跑、
                // 跑几遍，算出来的都是同一个位置。
                Vector2 anchored = position;
                scrPlanet followPlanet = ResolveFollowPlanet(decoration, placement);
                scrController controller = ADOBase.controller;
                bool suppressPlanetFollow = controller != null && controller.paused;
                if (followPlanet != null && suppressPlanetFollow)
                {
                    // 只在原生自己会丢掉这段偏移的时候补（暂停 = 编辑器里的常态）。
                    // 万一工作台是在原生 transport 跑着的时候被打开的，paused 为
                    // false，原生 UpdatePosition 会自己加上行星位置，我们再补就是
                    // 加两遍——那种情况交给原生。
                    anchored += (Vector2)followPlanet.transform.position;
                }

                statModelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - modelStart;
                if (PreviewDiagnostics.Enabled)
                {
                    PreviewDiagnostics.RecordDomain("Deco.Model",
                        (System.Diagnostics.Stopwatch.GetTimestamp() - modelStart)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
                state.FrameMasking = masking;
                state.FrameVisible = visible;
                state.FrameOpacity = opacity;
                state.FrameParallax = parallax;
                // 遮罩深度范围也随帧更新：这几项由 AddDecoration / MoveDecorations
                // 的 useMaskingDepth / maskingFrontDepth / maskingBackDepth 驱动，
                // 遮罩件必须按它们重算 SpriteMask 的排序范围（见 WriteMaskingDepthFast）。
                state.FrameUseMaskingDepth = useMaskingDepth;
                state.FrameMaskingFrontDepth = maskingFrontDepth;
                state.FrameMaskingBackDepth = maskingBackDepth;
                state.FrameHasMaskingFrontDepth = hasMaskingFrontDepth;
                state.FrameHasMaskingBackDepth = hasMaskingBackDepth;

                // **PACL2 式脏值门控**：这一帧算出来的值和上次写下去的一样，
                // 就整件跳过 —— 后面所有写入（变换 / 可见性 / 遮罩）都不做。
                //
                // 参考 PACL2 的 `ApplyMoveDecorations`：它先算 visible/scale/opacity/color
                // 的变化位，全部没变就返回 `DecorationRefreshStatus.Invisible`，
                // 整段刷新直接跳过。我们原来是逐 setter 去重 —— 每个 setter 都还在跑，
                // 而 Unity 对"被碰过的对象"要付一次延迟处理成本，跟改了几个属性无关。
                // **Camera 相对的装饰物不能进这道脏值门。**
                //
                // 它的屏幕位置由 `scrParallax` 的 clampToScreen 分支决定，而自定义
                // 谱面里那个组件被 `scrDecoration.Awake` 主动禁用（没有 LateUpdate），
                // 只能靠 `SetPosition → UpdatePosition → SetTrans` 手动刷。
                //
                // 它的 `anchored` 是 `startPos - offset`，**不含相机** —— 相机移动时
                // 下面比较的每一个值都不变，正好命中脏值门被 `continue` 跳过。
                // 表现就是「球不跟相机、一直往左跑」。
                //
                // 判据用 `placementType` 而不是 `parallax.enabled`：后者在自定义
                // 谱面恒为 false，不能拿来判断需不需要刷。
                bool cameraRelative = placement == DecPlacementType.Camera
                    || placement == DecPlacementType.CameraAspect;
                if (!cameraRelative
                    && state.HasTransformApplied
                    && state.MaskingApplied
                    && state.MaskingDepthApplied
                    && (anchored - state.AppliedPosition).sqrMagnitude <= 1e-7f
                    // **`pivot` 必须比。**
                    // 下面那块里 `SetPosition(anchored, pivot)` 一次写两样，
                    // 而 `pivotOffset` 是作者可以单独动画的一根通道
                    // （MoveDecorations 的 `pivotOffset`）。
                    // 漏了这一项时，「位置不动、只动轴心」的动画整段失效：
                    // 门判"没变"，`SetPosition` 一次都不调，子节点偏移冻住。
                    // 本谱 1283 格的 `3.1.B`（`pivotOffset: [-2,-6]`）就是这个。
                    && Approximately(state.AppliedPivot, pivot)
                    && Mathf.Abs(rotation - state.AppliedRotation) <= 0.0005f
                    && (scale - state.AppliedScale).sqrMagnitude <= 1e-7f
                    && Mathf.Abs(opacity - state.AppliedOpacity) <= 0.0005f
                    && depth == state.AppliedDepth
                    && visible == state.AppliedVisible
                    // **`parallax` / `parallaxOffset` 也必须比。**
                    //
                    // 这两根只影响 `scrParallax.SetTrans()` 的落点，不碰
                    // position / rotation / scale 任何一项。所以一件**只做视差
                    // 位移**的装饰物，门判"全都没变"，`continue`，下面 1438 行
                    // 那次 `decoration.parallaxOffset = …; SetTrans()` 永远跑不到。
                    //
                    // 本谱 `3.1.MASK` / `3.1.MASK1`（`relativeTo: Tile`，不是
                    // Camera 相对，走不进 `cameraRelative` 那条豁免）：
                    //   1164 格 duration 6  `parallaxOffset: [11.5, null]`
                    //   1174 格 duration 2  `parallaxOffset: [0, null]`
                    //   1178 格 duration 8  `parallaxOffset: [-11, null]`
                    // 这三条之间其它通道一个都没动 —— 用户看到的就是
                    // 「遮罩装饰物原版从右往左扫，AES 全程钉在右边」。
                    && Approximately(state.AppliedParallax, parallax)
                    && Approximately(state.AppliedParallaxOffset, parallaxOffset)
                    // **`masking` 必须比。** 漏了这一项时，一件「作者初始写
                    // None、后来某条 MoveDecorations 才改成 Mask」的遮罩件
                    // 永远过不了这道门：它前面的所有属性都没变，于是每帧都
                    // `continue`，`WriteMaskingTypeFast` 一次都执行不到。
                    //
                    // Factory 谱面的 `p5c` 正是这一种 —— 初始 `maskingType: None`，
                    // 722 格才设成 `Mask`。遮罩从来没被创建，被它裁的
                    // `pp4 / p4.3.1 / p4.3.2` 就整片显示出来了。
                    && masking == state.AppliedMasking
                    && Mathf.Abs(color.r - state.AppliedColor.r) <= 0.002f
                    && Mathf.Abs(color.g - state.AppliedColor.g) <= 0.002f
                    && Mathf.Abs(color.b - state.AppliedColor.b) <= 0.002f
                    && Mathf.Abs(color.a - state.AppliedColor.a) <= 0.002f)
                {
                    continue;
                }

                long transformStart = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!skipHiddenWrites && !skipTransparentWrites)
                {
                    // **只在值变化时写。** 六个 setter 逐个比，未变的跳过：
                    // 静止的装饰物一帧只比较几次浮点，不再触发 Unity 的
                    // 变换/材质脏标记。这是 25ms 降下来的关键。
                    bool positionChanged = !state.HasTransformApplied
                        || !Approximately(state.AppliedPosition, anchored)
                        || !Approximately(state.AppliedPivot, pivot);
                    // 拖播放头期间**别写粒子装饰物的位置**：原生 `SetPosition`
                    // 会清空粒子系统，每帧清一次就永远是"刚发射"，看着像冻住。
                    // 拖动结束后这里会照常补写一次，位置不会丢。
                    //
                    // **但不能连 pivot 一起吞掉。** `SetPosition` 一次写两样：
                    // `pivotPosVec`（落点，真的会清粒子）和 `childTransform.localPosition`
                    // （= `(pivotOffset + croppedPivotOffset) / trueScaleMultiplier`，
                    // 只是子节点偏移，不碰粒子模拟）。
                    //
                    // 整段跳过之后 `AppliedPivot` 停在旧值，拖动结束补写的那一次
                    // 又正好落在事件之后（轴值已经是 0），于是组件被写成 0 再没人改回。
                    // 实测：Chroma 2833 的 `sed_starlgtwavf` 偏移是 Y=180（屏幕外），
                    // 拖过 2833 再往回播，那 180 永远回不来，本该看不见的粒子
                    // 就落到格子上冒出来。
                    //
                    // 所以拖动期间**只写 pivot、不写落点**，等价于把原版
                    // `SetPosition` 拆成两半，跳过会清粒子那一半。
                    bool holdParticle = ParticleWatch.ScrubbingActive
                        && decoration is scrParticleDecoration;
                    if (holdParticle)
                    {
                        if (!Approximately(state.AppliedPivot, pivot)
                            && decoration.childTransform != null)
                        {
                            decoration.childTransform.localPosition =
                                (pivot + decoration.croppedPivotOffset)
                                / decoration.trueScaleMultiplier;
                            state.AppliedPivot = pivot;
                        }
                    }
                    if ((positionChanged || cameraRelative) && !holdParticle)
                    {
                        // **`pivotPosVec` 只在位置真的变了时才写。**
                        //
                        // Camera / CameraAspect 相对的装饰物，屏幕位置由
                        // `parallax.SetTrans()` 的 clampToScreen 分支按
                        // `screenRelativePos` 现算，而 `screenRelativePos` 是
                        // `UpdateScreenClamp` 从 `pivotPosVec` 推出来的 ——
                        // 所以**不写 `pivotPosVec` 就等于冻住它的位置动画**。
                        //
                        // 但也不能无条件写：位置恒定的那种（比如作者画的两颗
                        // 钉在屏幕上的装饰球）每帧写会把 `screenRel` 一点点
                        // 推走，间距从原版的 13.333 漂到 20.010。
                        //
                        // 判据就是 `positionChanged` —— 和其它装饰物同一条。
                        if (cameraRelative && !positionChanged)
                        {
                            // 位置没变：只让视差按当前 `screenRelativePos` 重算一次。
                            if (decoration.parallax != null)
                            {
                                decoration.parallax.SetTrans();
                            }
                        }
                        else
                        {
                            decoration.SetPosition(anchored, pivot);
                        }
                        state.AppliedPosition = anchored;
                        state.AppliedPivot = pivot;
                    }
                    state.DisplacedForPlanet = followPlanet != null && suppressPlanetFollow;

                    if (!state.HasTransformApplied
                        || Mathf.Abs(state.AppliedRotation - rotation) > 0.001f)
                    {
                        decoration.SetRotation(rotation);
                        state.AppliedRotation = rotation;
                    }
                    if (!state.HasTransformApplied || !Approximately(state.AppliedScale, scale))
                    {
                        decoration.SetScale(scale);
                        state.AppliedScale = scale;
                    }
                    if (!state.HasTransformApplied || !Approximately(state.AppliedColor, color))
                    {
                        decoration.SetColor(color);
                        state.AppliedColor = color;
                    }
                    bool parallaxChanged = !state.HasTransformApplied
                        || !Approximately(state.AppliedParallax, parallax)
                        // **`placement` 不参与这个判断。**
                        //
                        // `SetParallax` 的第二个参数会直接写 `this.placementType`
                        // （反编译 56834），而 `LastPosition` 不是一种放置方式 ——
                        // 它只是「这次位移相对当前落点」。把模型里的 `placement`
                        // 原样传进去，回放到 `relativeTo: LastPosition` 的事件时
                        // 就会把一颗 `Camera` 装饰物改成 `LastPosition`：
                        // `parallax.clampToScreen` 掉成 false、`screenRelativePos`
                        // 失效，位置换了一整套坐标系。实测原版两球间距 2.667、
                        // AES 变成 4.5 甚至 0.5。
                        //
                        // 所以只在视差数值真的变了才重写，且改写时只传作者写的
                        // 那一档（`LastPosition` 一律换成装饰物当前类型，等于不动）。
                        ;
                    if (parallaxChanged)
                    {
                        DecPlacementType appliedType = placement == DecPlacementType.LastPosition
                            ? decoration.placementType
                            : placement;
                        decoration.SetParallax(parallax, appliedType);
                        state.AppliedParallax = parallax;
                        state.AppliedPlacement = placement;
                    }
                    if (!state.HasTransformApplied
                        || !Approximately(state.AppliedParallaxOffset, parallaxOffset))
                    {
                        decoration.parallaxOffset = parallaxOffset;
                        if (decoration.parallax != null)
                        {
                            decoration.parallax.SetTrans();
                        }
                        state.AppliedParallaxOffset = parallaxOffset;
                    }
                    state.HasTransformApplied = true;
                }
                if (PreviewDiagnostics.Enabled)
                {
                    PreviewDiagnostics.RecordDomain("Deco.SetTransform",
                        (System.Diagnostics.Stopwatch.GetTimestamp() - transformStart)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
                statTransformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - transformStart;

                if (hasDepthState && (!state.DepthApplied || state.AppliedDepth != depth))
                {
                    decoration.SetDepth(depth);
                    state.DepthApplied = true;
                    state.AppliedDepth = depth;
                }

                if (skipHiddenWrites)
                {
                    continue;
                }

                // 可见性**先不写**，挪到遮罩之后。
                //
                // 原生 SetVisible 是这样推的：
                //   spriteRenderer.enabled = !isMask() & visible;
                //   spriteMask.enabled     =  isMask() & visible;
                // 两行都读 maskingType。所以顺序反了的话，类型刚变的那一帧
                // 用的是**旧类型**：一个刚被设成 Mask 的装饰物会把 sprite 画出来、
                // 同时遮罩不启用——正好是"该被遮的没被遮、还多出一块"。
                // 排到遮罩之后，enabled 就总是按刚写下去的类型算。

                // 遮罩走原生 setter，它才是决定装饰物到底是否渲染的
                // 东西。它的实现是
                //
                //   switch (type) { ... spriteRenderer.maskInteraction = ...; }
                //   maskingType = type;                  // 无条件赋值
                //   if (wasMask == isMask()) return;     // 只跳过缓存刷新
                //
                // 所以只要 type 一变化 setter 就必须跑，不只是那些
                // 翻转了 isMask() 的变化。比较 isMask() 会跳过 "VisibleInsideMask -> None"，
                // 这种两端 isMask() 都是 false，但仍然必须重置
                // maskInteraction。Factory 谱面的 285 格就在关掉十几个背景层所裁剪的
                // 遮罩的同一帧里，对它们做了这件事
                // （curtain4, Mask -> None），于是整个背景消失了：遮罩
                // 没了，但每一层都还停在 VisibleInsideMask。
                //
                // 读组件自己的字段，而不是本域上次写了什么的本地
                // 副本，这让调用保持幂等，并且在原生那一趟或会话重启
                // 背着本域改动了它时能自我纠正。

                long visibleStart = System.Diagnostics.Stopwatch.GetTimestamp();
                long visibleWatch = System.Diagnostics.Stopwatch.GetTimestamp();
                bool wantedVisible = visible && !decoration.forceHide;
                if (!state.HasVisibleApplied || state.AppliedVisible != wantedVisible)
                {
                    decoration.SetVisible(wantedVisible);
                    state.HasVisibleApplied = true;
                    state.AppliedVisible = wantedVisible;
                }
                if (PreviewDiagnostics.Enabled)
                {
                    PreviewDiagnostics.RecordDomain("Deco.SetVisible",
                        (System.Diagnostics.Stopwatch.GetTimestamp() - visibleWatch)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
                statVisibleTicks += System.Diagnostics.Stopwatch.GetTimestamp() - visibleStart;

                // **把遮罩目标 tag 写下去 —— 这是遮罩能不能生效的总开关。**
                //
                // AO 的裁剪是按 tag 建的索引：
                //   SpriteAlphaMaskUtils.RefreshMaskCache()
                //     → taggedAlphaMaskCache[item.targetTag] = [遮罩…]
                //   装饰物 UpdateAlphaMaskCache()
                //     → 用自己 tags 去这张表里取，取不到就 = 不裁
                //
                // 而 `targetTag` 是遮罩自己身上那个字段，只有
                //   scrVisualDecoration.SetMaskingTarget(targetTag)
                // 会写它。我们的域从来没调过这个 —— 遮罩的目标 tag 停在加载
                // 时的默认值上，于是谁都匹配不到、遮罩等于不存在。
                if (decoration is scrVisualDecoration maskTargetVisual)
                {
                    string wantedTarget = state.MaskingTarget ?? "NO TAG";
                    if (!string.Equals(state.AppliedMaskingTarget, wantedTarget,
                            StringComparison.Ordinal))
                    {
                        maskTargetVisual.SetMaskingTarget(wantedTarget);
                        state.AppliedMaskingTarget = wantedTarget;
                    }
                }

                // **把 AO 自家的遮罩合成重新驱动起来。**
                //
                // 原版在 `SetMaskingType` 里做了一件我们一直没做的事：
                //   manager.ForceUpdateAlphaMaskCache(deco)
                // 它把装饰物塞进 `decorationsToUpdateAlphaMaskCache`，管理器的
                // LateUpdate 随后 `UpdateAlphaMaskCache(force:true)` 重算命中列表，
                // 再走 `ApplyAlphaMaskToRT` 把遮罩贴图合成进 RT。
                //
                // 不做这一步，`alphaMaskCache` 永远停在第一次构建的（空）结果上，
                // 裁剪等于不存在 —— 参数全对、画面却和原版不一样，差的就是这一环。
                //
                // 每 20 帧补一次：遮挡目标会随关卡加载/重建变化，一次性的写入不够。
                // **带遮罩的装饰物由 AO 的 meshRenderer 画，sprite 必须让位。**
                //
                // 原版这条路径（ApplyAlphaMaskToRT 之后）会做：
                //     if (spriteRenderer.enabled) spriteRenderer.enabled = false;
                //     meshRenderer.material = …合成好的 RT…
                // 我们每帧的 SetVisible 又把它重新打开，于是**未裁剪的整张贴图**
                // 压在裁剪结果上 —— 看起来就是“遮罩完全不生效”。
                // 只要 mesh 那条路在画，就把 sprite 关掉。
                if ((masking == MaskingType.VisibleInsideMask
                        || masking == MaskingType.VisibleOutsideMask)
                    && decoration is scrVisualDecoration maskedVisual
                    && maskedVisual.meshRendererObj != null
                    && maskedVisual.meshRendererObj.activeSelf
                    && maskedVisual.spriteRenderer != null
                    && maskedVisual.spriteRenderer.enabled)
                {
                    maskedVisual.spriteRenderer.enabled = false;
                }

                // **只在遮罩状态真的变了才通知管理器重算缓存。**
                //
                // 原来这里是「每 20 帧对所有带遮罩的装饰物补一次」：本谱 541 件装饰、
                // 其中 500 多件带遮罩，于是每 20 帧就有几百次
                // `ForceUpdateAlphaMaskCache` + 一次 `doRefreshMaskCache`，
                // 而 manager 的 LateUpdate 会对每一项做 HashSet 重建与 OBB 遍历 ——
                // 直接表现为疯狂掉帧。
                //
                // 缓存的内容是「这件装饰物可能被哪些遮罩裁」，只随 tag / 遮罩类型
                // 变化，不随遮罩每帧移动而变（OBB 在渲染时另算）。所以只在
                // masking / maskingTarget 改变（含首次）时刷新一次即可。
                // **行星相对的装饰物永远不定型。**
                //
                // 「定型」的前提是「这件装饰物在下一事件之前不会有任何属性变化」。
                // 但 relativeTo 是 Red/Blue/GreenPlanet 的那一类，位置是
                // `自己的坐标 + 球的世界坐标`，而球每帧都在动 —— 它们永不定型。
                //
                // 不排除的话：本谱的 planet 装饰物在第 272 格变可见、第 403 格
                // 变不可见，两条都是 `positionOffset: [null,null]` 的纯透明度事件。
                // 于是 272 一过，`NextEventStart` 指向 403，整段 130 格被判定
                // "没有活动事件" → 整件 continue → 位置不再跟随球 →
                // 玩家看到的就是「两个白色小球卡在原地不动」。
                bool followsPlanet = placement == DecPlacementType.RedPlanet
                    || placement == DecPlacementType.BluePlanet
                    || placement == DecPlacementType.GreenPlanet;
                state.Settled = !anyActive && !followsPlanet;
                state.SettledAt = frame.Time;
                state.NextEventStart = nextEventStart;

                // 每帧重试直到成功：sprite 可能还在加载。
                if (!string.Equals(state.AppliedImage, imageFilename, StringComparison.Ordinal))
                {
                    long imgStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool applied = ApplyImage(decoration, imageFilename);
                    if (applied)
                    {
                        state.AppliedImage = imageFilename;
                        state.LastImageLogTime = -1000f;
                    }
                    else if (Main.Settings != null && Main.Settings.DecorationProbe
                        && frame.Time - state.LastImageLogTime >= 2f)
                    {
                        // 换图失败 = 画面停在上一张，看起来就是「这件装饰物不见了」。
                        // 这里把「要的那张在 customSprites 里到底有没有」直接写出来，
                        // 省得再猜是加载失败还是求值没发事件。
                        state.LastImageLogTime = frame.Time;
                        scrDecorationManager imageManager = scrDecorationManager.instance;
                        TextureManager imageHolder = imageManager == null
                            ? null : imageManager.imageHolder;
                        bool present = imageHolder != null
                            && imageHolder.customSprites != null
                            && imageHolder.customSprites.ContainsKey(imageFilename);
                        Main.Logger.Log("[DecoProbe] 换图失败 t=" + frame.Time.ToString("F3")
                            + " tag=" + ProbeTag(state)
                            + " 需要=" + (imageFilename ?? "")
                            + " 已加载=" + present
                            + " 当前=" + (state.AppliedImage ?? "")
                            + " 图库=" + (imageHolder == null || imageHolder.customSprites == null
                                ? "无" : imageHolder.customSprites.Count.ToString()) + ".");
                    }
                    statImageTicks += System.Diagnostics.Stopwatch.GetTimestamp() - imgStart;
                }

                // 探针：确认行星相对的装饰物真的贴在球上（位置 ≈ 行星位置）。
                // 挂在 VerboseDiagnostics 后面，默认一条都不输出。
                //
                // **只打行星相关的**。整个谱面上千件装饰物，逐件打根本读不过来；
                // 要查的就是「relativeTo 是球、位置却没跟着球走」这一类。
                // 判据用 placement（事件的 relativeTo）而不是 followPlanet ——
                // 恰恰是「placement 是行星、followPlanet 却是 null」这种
                // 关联断掉的情况最需要看见。
                //
                // 这一行当初是为了查「两个白球替代行星却卡在原地」加的
                // （根因是定型跳过，见 state.Settled 那段）。留着不删：
                // 同类问题（换一张谱、换个 tag）还会再来，有它就不用重新搭探针。
                bool planetRelative = placement == DecPlacementType.RedPlanet
                    || placement == DecPlacementType.BluePlanet
                    || placement == DecPlacementType.GreenPlanet
                    || followPlanet != null;
                if (planetRelative
                    && Main.Settings != null
                    && Main.Settings.VerboseDiagnostics
                    && Time.frameCount - lastPlanetFollowProbeFrame >= 60)
                {
                    lastPlanetFollowProbeFrame = Time.frameCount;
                    scrController probeController = ADOBase.controller;
                    Main.Logger.Log("[DecorationCore/PlanetFollow] " + decoration.name
                        + " placement=" + placement
                        + " followPlanet=" + (followPlanet == null ? "null" : "有")
                        + " planet=" + (followPlanet == null ? "-" : (followPlanet.name ?? "?"))
                        + " planetPos=" + (followPlanet == null
                            ? "-" : ((Vector2)followPlanet.transform.position).ToString("0.00"))
                        + " decoPos=" + ((Vector2)decoration.transform.position).ToString("0.00")
                        + " anchored=" + anchored.ToString("0.00")
                        + " paused=" + suppressPlanetFollow
                        + " controller=" + (probeController == null ? "null" : "有")
                        + " red=" + (probeController == null || probeController.planetRed == null
                            ? "-" : ((Vector2)probeController.planetRed.transform.position).ToString("0.00"))
                        + " blue=" + (probeController == null || probeController.planetBlue == null
                            ? "-" : ((Vector2)probeController.planetBlue.transform.position).ToString("0.00"))
                        + " opacity=" + opacity.ToString("0.00")
                        + " visible=" + visible + ".");
                }
            }

            // 【临时探针】把上面三个量送进日志。
            PreviewDiagnostics.RecordFlag("Deco.Busy", probeBusy);
            PreviewDiagnostics.RecordFlag("Deco.Evts", probeEventTicks);
            PreviewDiagnostics.RecordFlag("Deco.Cache", probeCached);
            // 回放循环本身花的时间，单位毫秒，和 `Deco.Model` 同一口径（每次求值一份）。
            PreviewDiagnostics.RecordDomain("Deco.Replay",
                statReplayTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

            // **视差每帧都要重算。**
            //
            // 原生 `scrParallax` 在自定义谱面里被 `Awake` 关掉了组件，位置只在
            // `UpdatePosition()` 时算一次。相机一移动，挂在上面的装饰物就停在
            // 旧位置 —— 对 100% 视差的遮罩（本谱 p2.5）来说，它不再盖住画面，
            // 被它裁的 VisibleInsideMask 背景（p2.0.1 = cyan）就整片消失。
            //
            // 这里按原生 UpdatePosition 的同一组输入补一次 SetTrans：
            // startPosition / posCamAtStart 都是「这件装饰物的落点」，
            // 不是相机位置（原生那行就是这么写的，别被名字骗了）。
            // 【临时探针】这一整轮视差写入原来不在任何子项里，
            // 而它遍历全部 `states` 并逐件调 `SetTrans()` —— 那是会碰
            // material / transform 的调用，几十上百件加起来可能就是
            // 主循环之外那 1.1ms。
            long parallaxStart = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrDecoration decoration = state == null ? null : state.Decoration;
                if (decoration == null || decoration.parallax == null)
                {
                    continue;
                }
                if (state.FrameParallax.x == 0f && state.FrameParallax.y == 0f)
                {
                    continue;
                }
                Vector2 anchor = state.HasTransformApplied ? state.AppliedPosition : state.Position;

                // **这里试过跳过静止件，不成立。**
                //
                // 试过两种判据：
                //   · `(anchor, 相机位置)` 没变 → 跳过。命中 0 次。
                //   · 按式子算出落点、和上一帧比 → 跳过。也是 0 次。
                //
                // 原因都一样：跟拍类谱面里相机每帧都在跟随球移动，
                // 落点每帧都真的在变 —— 这个写 transform 不是浪费，是必需。
                //
                // 保留计时（`Deco.Parallax`），因为它原来没被算进任何子项，
                // 光看 `DecorationCore` 总数会以为主循环里在烧钱。
                decoration.parallax.SetNewStartPosition(anchor);
                decoration.parallax.posCamAtStart = anchor;
                decoration.parallax.SetTrans();
            }
            PreviewDiagnostics.RecordDomain("Deco.Parallax",
                (System.Diagnostics.Stopwatch.GetTimestamp() - parallaxStart)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

            // 遮罩通道单独计时（Deco.Mask 子项）：它只遍历真正带遮罩的那几十件，
            // 与主循环互不相干，混在 DecorationCore 总耗时里会互相掩盖。
            long maskStart = System.Diagnostics.Stopwatch.GetTimestamp();
            ApplyMaskPass(frame);
            PreviewDiagnostics.RecordDomain("Deco.Mask",
                (System.Diagnostics.Stopwatch.GetTimestamp() - maskStart)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            PreviewDiagnostics.RecordFlag("Deco.MaskCandidates", maskCandidateStates.Count);
            ApplySetTextPass(frame);
            ShowObjectDecorationTails();
            // **探针绝不能让求值器停摆。** 它抛一次异常，引擎就会把整个
            // DecorationCore 域停用，画面直接少一大片 —— 比它要查的 bug 更糟。
            try
            {
                ProbeDecorations(frame);
            }
            catch (Exception exception)
            {
                Main.Logger.Warning("[DecoProbe] 探针异常，已自动关闭：" + exception.Message);
                if (Main.Settings != null)
                {
                    Main.Settings.DecorationProbe = false;
                }
                probeEntries.Clear();
            }

            // 对账放在最后：它可能触发一次重建（`RequestEvaluatorRebuild`
            // 会 End 掉本域、清空 states），所以它之后不能再碰任何状态。
            try
            {
                AuditWholeLayer(frame);
            }
            catch (Exception exception)
            {
                Main.Logger.Warning("[DecoWatch] 对账异常，已跳过本帧：" + exception.Message);
            }
        }

        /// <summary>
        /// 「模型说要显示，画面上却一件都没画」的对账。
        ///
        /// **判据只看渲染结果**，和 `ProbeDecorations` 同一套口径
        /// （sprite 开着且有图，或者遮罩合成那条 mesh 路在画）；
        /// 不读 `GetVisible()` —— 它把 alpha 折进去了，会把
        /// 「不透明度 0」误报成「整层坏了」。
        ///
        /// 只在 `wantShown >= 3` 且**一件都没画**时成立，并且要连续两次
        /// 对账都成立。这样：
        ///   · 谱面本来这一段的装饰物就该淡出 / 还没出现 → wantShown 是 0，不触发；
        ///   · "全部隐藏"批量开关 → forceHide 的件直接跳过，不计入 wantShown；
        ///   · 重建途中那几帧 → 第一次对账后 streak 还不够。
        ///
        /// **自愈只试一次。** 重分析能解决的是「缓存/引用失配」这一类；
        /// 如果重分析之后还是整层不见，那说明是别的原因（图丢了、
        /// 被别的代码关掉……），这时再反复重建只会让画面每隔几秒卡一下，
        /// 所以只留日志、不再动手。
        /// </summary>
        private void AuditWholeLayer(PreviewEvaluationFrame frame)
        {
            if (Time.unscaledTime - lastLayerAuditTime < LayerAuditIntervalSeconds)
            {
                return;
            }
            lastLayerAuditTime = Time.unscaledTime;

            int wantShown = 0;
            int drawing = 0;
            int forceHidden = 0;
            int dead = 0;
            int spriteMissing = 0;
            int rendererOff = 0;
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrDecoration decoration = state == null ? null : state.Decoration;
                if (decoration == null)
                {
                    // 已销毁 / 引用失联：这本身就是"整层停摆"的一种，
                    // 记下来给日志判断用。
                    dead++;
                    continue;
                }
                if (decoration.forceHide)
                {
                    forceHidden++;
                    continue;
                }

                scrVisualDecoration visual = decoration as scrVisualDecoration;
                if (visual == null || visual.isMask())
                {
                    // 粒子 / 文字 / 对象装饰物、以及遮罩件都不按这张贴图判。
                    continue;
                }

                bool want = state.FrameVisible
                    && state.FrameOpacity > 0.02f
                    && Mathf.Abs(state.AppliedScale.x) > 0.001f
                    && Mathf.Abs(state.AppliedScale.y) > 0.001f;
                if (!want)
                {
                    continue;
                }
                wantShown++;

                bool active = visual.gameObject.activeInHierarchy;
                SpriteRenderer renderer = visual.spriteRenderer;
                bool spriteDrawing = active && renderer != null
                    && renderer.enabled && renderer.sprite != null;
                bool meshDrawing = active && visual.meshRendererObj != null
                    && visual.meshRendererObj.activeSelf;
                if (spriteDrawing || meshDrawing)
                {
                    drawing++;
                    continue;
                }
                if (renderer == null || renderer.sprite == null)
                {
                    spriteMissing++;
                }
                else
                {
                    rendererOff++;
                }
            }

            if (wantShown < LayerGoneMinimum || drawing > 0)
            {
                if (layerGoneReported)
                {
                    layerGoneReported = false;
                    Main.Logger.Log("[DecoWatch] 装饰物已恢复显示 t="
                        + frame.Time.ToString("F2") + " 现在在画=" + drawing + ".");
                }
                layerGoneStreak = 0;
                layerHealAttempted = false;
                return;
            }

            layerGoneStreak++;
            if (layerGoneStreak < LayerGoneConfirmations)
            {
                return;
            }

            if (Time.frameCount - lastLayerGoneLogFrame >= 20)
            {
                lastLayerGoneLogFrame = Time.frameCount;
                layerGoneReported = true;
                Main.Logger.Log("[DecoWatch] 整层装饰物不见了 t="
                    + frame.Time.ToString("F2")
                    + " 应显示=" + wantShown + " 在画=0"
                    + " | 销毁=" + dead + " 批量隐藏=" + forceHidden
                    + " 缺图=" + spriteMissing + " 渲染器关=" + rendererOff
                    + " | states=" + states.Count
                    + " 重分析过=" + layerHealAttempted + ".");
            }

            if (layerHealAttempted)
            {
                return;
            }
            layerHealAttempted = true;
            Main.Logger.Log("[DecoWatch] 触发重分析自愈（装饰物整层消失）。");
            layerHealPending = true;
        }

        private static bool ApplyImage(scrDecoration decoration, string filename)
        {
            if (string.IsNullOrEmpty(filename))
            {
                // 空文件名不是"没什么可设的"，而是作者在**清掉这张图**，
                // 好让装饰物消失——574 格那种"该消失的没消失"就是这么来的。
                //
                // 原生：SetSprite(customSprites.GetValueOrDefault(name ?? "", null))。
                // 名字为空时取到的是 null，SetSprite(null) 把 spriteRenderer
                // 和 spriteMask 一起清空。早先这里直接 return false，
                // 于是那条事件被当成空操作，装饰物保持上一张图。
                return ClearSprite(decoration);
            }

            scrDecorationManager manager = scrDecorationManager.instance;
            TextureManager holder = manager == null ? null : manager.imageHolder;
            if (holder == null || holder.customSprites == null)
            {
                return false;
            }

            TextureManager.CustomSprite sprite;
            holder.customSprites.TryGetValue(filename, out sprite);
            if (sprite == null)
            {
                // **文件名有、图库里没有 —— 保持原版的行为，别自己清空。**
                //
                // 我一开始判断错了：原版 `scrDecoration.Setup` 的 Image 分支是
                //     if (名字非空 && customSprites.TryGetValue(...)) { … }
                //     else if (dictionary == null) { sprite = manager.defaultSprite; }
                // 也就是**名字写了但文件不存在 → 赋 `manager.defaultSprite`**
                // （资源名 `DefaultNullDecoration`，一张占位图），再到
                // `SetSprite(sprite)`。所以清空是错的，画面会更空 ——
                // 正确做法是让占位图不显示（见 `SuppressEmptyDecorations`）。
                //
                // 「文件在、只是还没进图库」仍然要 `return false` 等下一帧。
                return FileMissingFromLevelDirectory(filename) ? true : false;
            }

            scrParticleDecoration particle = decoration as scrParticleDecoration;
            if (particle != null)
            {
                particle.SetSprite(sprite);
                return true;
            }

            scrVisualDecoration visual = decoration as scrVisualDecoration;
            if (visual != null)
            {
                // 签名来自发行版的程序集：SetSprite(CustomSprite,
                // bool)。反编译的源码树用的是旧的两参数形式，带一个
                // 已经不存在的 ImageOptions 枚举。
                visual.SetSprite(sprite);
                return true;
            }

            return false;
        }

        /// <summary>
        /// 这张图在不在谱面目录里。
        ///
        /// 用来区分「作者引用了不存在的文件」和「文件在、只是还没进图库」——
        /// 前者要清空贴图（原生语义），后者要等下一帧重试。判据只可能是磁盘。
        ///
        /// 谱面路径读不到时返回 **false**（当成"可能在加载"）：
        /// 那种情况宁可多等几帧，也不要把一件本来有图的装饰物清掉。
        /// </summary>
        private static bool FileMissingFromLevelDirectory(string filename)
        {
            scnGame game = scnGame.instance;
            string levelPath = game == null ? null : game.levelPath;
            if (string.IsNullOrEmpty(levelPath))
            {
                return false;
            }

            try
            {
                string directory = System.IO.Path.GetDirectoryName(levelPath);
                if (string.IsNullOrEmpty(directory))
                {
                    return false;
                }
                return !System.IO.File.Exists(System.IO.Path.Combine(directory, filename));
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 把装饰物身上的图清掉。走的是和 <see cref="ApplyImage"/> 同一条
        /// 原生 setter——对 scrVisualDecoration 它会同时清掉 spriteRenderer
        /// 和 spriteMask，这一点和原生传 null 时的行为一致。
        /// </summary>
        private static bool ClearSprite(scrDecoration decoration)
        {
            scrParticleDecoration particle = decoration as scrParticleDecoration;
            if (particle != null)
            {
                particle.SetSprite((TextureManager.CustomSprite)null);
                return true;
            }

            scrVisualDecoration visual = decoration as scrVisualDecoration;
            if (visual != null)
            {
                visual.SetSprite((TextureManager.CustomSprite)null);
                return true;
            }

            return false;
        }

        public void EndSession()
        {
            // **重建时不要还原视觉状态。**
            //
            // 全量重建是「先 End() 每个域、下一帧再 TryBegin()」，中间那一帧
            // 会被渲染出来。而这两句都是把画面切回**编辑器态**：
            //   · `ApplyLegacyMaskPipeline(false)` 把 V15 管线切回去
            //     → 遮罩件那一帧不裁剪，屏幕上闪一张大图；
            //   · `ApplyEmptyDecorationVisibility(true)` 放出缺图占位图
            //     → 一堆占位图标闪一下。
            // 对光敏用户这类整屏明暗跳变尤其难受，所以重建路径一个都不还原
            // （判据和 `RecolorTrackPreviewDomain` 同一套：`EndingForRebuild`）。
            // 下一帧的 `Analyze` 会立刻把这两项重新设成预览态。
            if (!PreviewEvaluationEngine.EndingForRebuild)
            {
                ApplyLegacyMaskPipeline(false);
                // 还原占位图显隐：退出预览要回到编辑器那一档（显示），
                // 否则关掉工作台后那批缺图装饰物会一直看不见，
                // 作者就不知道它们缺图了。
                ApplyEmptyDecorationVisibility(true);
            }
            // 行星相对的装饰物被预加过行星坐标（见 Evaluate），退出预览得把
            // 干净的 pivotPosVec 还给原生：原生播放时 paused=false，它自己还会
            // 再加一次行星位置，旧偏移留着就是加两遍——退出工作台后这两个
            // 装饰物会整体挪开一整个球的距离。
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                if (state == null || !state.DisplacedForPlanet || state.Decoration == null)
                {
                    continue;
                }

                state.Decoration.SetPosition(state.Position, state.Pivot);
                state.DisplacedForPlanet = false;
            }

            states.Clear();
            maskCandidateStates.Clear();
            probeEntries.Clear();
            if (activeInstance == this)
            {
                activeInstance = null;
            }
        }

        /// <summary>
        /// 建 `SetText` 的时间表。
        ///
        /// 原版 `scnGame.ApplyEvent` 对 `SetText` 挂 `ffxSetTextPlus`
        /// （`Assembly-CSharp.decompiled.cs:23543`），而 `Decode` 读两个字段
        /// （`:72844`）：
        ///
        ///     targetString = evnt.GetStringLocalized("decText");
        ///     targetTags   = evnt["tag"].Split(' ')  // 空数组 → "NO TAG"
        ///
        /// `StartEffect`（`:72824`）只做一件事：对命中的 `scrTextDecoration`
        /// 调 `SetText(targetString)`。**没有 duration、没有缓动** ——
        /// 所以求值就是「t 之前最后一条命中该 tag 的事件」。
        ///
        /// 缺了这一步，谱面里用 `SetText` 换字的段落会一直显示 `AddText`
        /// 写的初始文字。
        /// </summary>
        private void BuildSetTextTrack(PreviewTimelineContext context)
        {
            setTextTrack.Clear();
            IList<PreviewEventSnapshot> events = context.GetEvents(LevelEventType.SetText);
            for (int i = 0; i < events.Count; i++)
            {
                PreviewEventSnapshot levelEvent = events[i];
                string text = null;
                try
                {
                    // 原生读的是 `GetStringLocalized`（会过本地化表）。
                    // 这里和别处一样只取原始字符串：谱面的 decText 就是
                    // 作者写的字面值，本地化表命不中时原生也是原样返回。
                    text = levelEvent.GetString("decText");
                }
                catch (Exception)
                {
                    text = null;
                }

                setTextTrack.Add(
                    context.GetEventStartTime(levelEvent),
                    ReadAuthorTag(levelEvent),
                    text);
            }

            setTextTrack.Sort();
        }

        /// <summary>读事件作者写的 `tag`（原版字段名就是 `tag`）。</summary>
        private static string ReadAuthorTag(PreviewEventSnapshot levelEvent)
        {
            try
            {
                return levelEvent.GetString("tag");
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 这条谱面有没有任何装饰事件写了遮罩深度范围。
        ///
        /// **只查「写了并且启用」的键。** 属性栏的第三态语义是
        /// `canBeDisabled` + `disabled` + 键缺席 —— 作者把某一项关掉时
        /// 键还在但 `disabled` 为真，那种情况不算「用了深度范围」。
        /// </summary>
        private static bool ScanForMaskingDepthRange(PreviewTimelineContext context)
        {
            if (context == null)
            {
                return false;
            }

            if (ScanEventsForDepthRange(context.GetEvents(LevelEventType.AddDecoration))
                || ScanEventsForDepthRange(context.GetEvents(LevelEventType.MoveDecorations)))
            {
                return true;
            }

            // `useMaskingDepth` 也得查：作者可以只写这个布尔而不写具体范围，
            // 那时原生会按遮罩件自己算出来的范围走 —— 那同样是老管线做不到的。
            return false;
        }

        private static bool ScanEventsForDepthRange(IList<PreviewEventSnapshot> events)
        {
            if (events == null)
            {
                return false;
            }

            for (int i = 0; i < events.Count; i++)
            {
                PreviewEventSnapshot levelEvent = events[i];
                if (levelEvent == null)
                {
                    continue;
                }
                if (levelEvent.IsPropertyEnabled("useMaskingDepth")
                    || levelEvent.IsPropertyEnabled("maskingFrontDepth")
                    || levelEvent.IsPropertyEnabled("maskingBackDepth"))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 这条谱面需不需要 V15 遮罩管线。`Analyze` 里算一次，
        /// `wantLegacyMask` 判定要用它 —— 所以是字段而不是局部变量。
        /// </summary>
        private bool needsDepthRange;

        private static Dictionary<string, List<MoveEvent>> BuildTaggedEvents(PreviewTimelineContext context)
        {
            Dictionary<string, List<MoveEvent>> result = new Dictionary<string, List<MoveEvent>>();
            IList<PreviewEventSnapshot> source = context.GetEvents(LevelEventType.MoveDecorations);
            for (int i = 0; i < source.Count; i++)
            {
                PreviewEventSnapshot levelEvent = source[i];
                MoveEvent value = new MoveEvent
                {
                    Order = i,
                    Floor = levelEvent.Floor,
                    Start = context.GetEventStartTime(levelEvent),
                    Duration = context.GetEventDuration(levelEvent),
                    Ease = context.GetEase(levelEvent),
                    HasVisible = context.IsPropertyEnabled(levelEvent, "visible"),
                    Visible = context.GetValue(levelEvent, "visible", true),
                    HasMasking = context.HasPropertyKey(levelEvent, "maskingType"),
                    Masking = context.GetValue(levelEvent, "maskingType", MaskingType.None),
                    HasUseMaskingDepth = context.IsPropertyEnabled(levelEvent, "useMaskingDepth"),
                    UseMaskingDepth = context.GetValue(levelEvent, "useMaskingDepth", false),
                    HasMaskingFrontDepth = context.IsPropertyEnabled(levelEvent, "maskingFrontDepth"),
                    MaskingFrontDepth = context.GetValue(levelEvent, "maskingFrontDepth", -1),
                    HasMaskingBackDepth = context.IsPropertyEnabled(levelEvent, "maskingBackDepth"),
                    MaskingBackDepth = context.GetValue(levelEvent, "maskingBackDepth", -1),
                    HasPlacement = context.IsPropertyEnabled(levelEvent, "relativeTo"),
                    Placement = context.GetValue(levelEvent, "relativeTo", DecPlacementType.Tile),
                    HasPosition = context.IsPropertyEnabled(levelEvent, "positionOffset"),
                    Position = context.GetValue(levelEvent, "positionOffset", Vector2.zero),
                    HasPivot = context.IsPropertyEnabled(levelEvent, "pivotOffset"),
                    Pivot = context.GetValue(levelEvent, "pivotOffset", Vector2.zero),
                    HasRotation = context.IsPropertyEnabled(levelEvent, "rotationOffset"),
                    Rotation = context.GetValue(levelEvent, "rotationOffset", 0f),
                    HasScale = context.IsPropertyEnabled(levelEvent, "scale"),
                    Scale = context.GetValue(levelEvent, "scale", new Vector2(100f, 100f)),
                    HasColor = context.IsPropertyEnabled(levelEvent, "color"),
                    Color = ReadColor(levelEvent, "color", Color.white),
                    HasOpacity = context.IsPropertyEnabled(levelEvent, "opacity"),
                    Opacity = context.GetValue(levelEvent, "opacity", 100f),
                    HasDepth = context.IsPropertyEnabled(levelEvent, "depth"),
                    Depth = context.GetValue(levelEvent, "depth", 0),
                    HasParallax = context.IsPropertyEnabled(levelEvent, "parallax"),
                    Parallax = context.GetValue(levelEvent, "parallax", Vector2.zero),
                    HasParallaxOffset = context.IsPropertyEnabled(levelEvent, "parallaxOffset"),
                    ParallaxOffset = context.GetValue(levelEvent, "parallaxOffset", Vector2.zero),
                    HasImage = context.IsPropertyEnabled(levelEvent, "decorationImage"),
                    ImageFilename = context.GetValue(levelEvent, "decorationImage", string.Empty)
                };

                string tag = SafeString(levelEvent, "tag");
                string[] tags = string.IsNullOrEmpty(tag)
                    ? new[] { "NO TAG" }
                    : tag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int tagIndex = 0; tagIndex < tags.Length; tagIndex++)
                {
                    List<MoveEvent> bucket;
                    if (!result.TryGetValue(tags[tagIndex], out bucket))
                    {
                        bucket = new List<MoveEvent>();
                        result.Add(tags[tagIndex], bucket);
                    }
                    bucket.Add(value);
                }
            }

            return result;
        }

        /// <summary>
        /// 切换原生遮罩管线（V15 ↔ 老版 SpriteMask）。
        ///
        /// 只在进入/退出预览时各调一次。老管线不支持 maskingFrontDepth /
        /// maskingBackDepth 那套自定义深度范围，但不逐帧合成 RT。
        /// </summary>
        /// <summary>
        /// 独立遮罩通道：只遍历真正带遮罩的那几十件，不再放在 500+ 件的主循环里。
        ///
        /// 之前把遮罩判断塞在主循环里，即使一件都没应用，这段也能吃掉 150~280ms
        /// —— 主循环里每件装饰物都要过一遍，代价与件数成正比，与是否真的需要无关。
        /// 拆出来之后，判断次数从 510 降到 53，且带预算。
        /// </summary>
        /// <summary>
        /// 把 `SetText` 求出来的文字写进 `scrTextDecoration`。
        ///
        /// **只遍历文字装饰物**（本谱 541 件里可能一件都没有），
        /// 不在 500+ 件的主循环里判断 —— 和 `ApplyMaskPass` 是同一个理由。
        ///
        /// **按件去重。** `SetText` 里 `text.text = newText` 会触发 TMP
        /// 重新排版、并起一个协程算包围盒（`SetCollider`，`:62853`），
        /// 几百件每帧重写一次就是灾难。只有真的变了才写。
        /// </summary>
        private void ApplySetTextPass(PreviewEvaluationFrame frame)
        {
            if (setTextTrack.Count == 0)
            {
                return;
            }

            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrTextDecoration textDecoration = state == null
                    ? null : state.Decoration as scrTextDecoration;
                if (textDecoration == null)
                {
                    continue;
                }

                string tag = AuthorString(textDecoration.sourceLevelEvent, "tag", null);
                string wanted;
                bool hasText = setTextTrack.TryGetTextAt(tag, frame.Time, out wanted);
                if (!hasText)
                {
                    // 这一段之前没有 SetText 命中它 —— 原版显示的是 `AddText`
                    // 写的原始文字。**必须真的还原回去**：只「忘掉缓存」的话，
                    // 组件上仍留着上一次推下去的字，拖回来字变不回去。
                    string original;
                    if (originalText.TryGetValue(textDecoration, out original))
                    {
                        wanted = original;
                    }
                    else
                    {
                        appliedText.Remove(textDecoration);
                        continue;
                    }
                }

                string previous;
                if (appliedText.TryGetValue(textDecoration, out previous)
                    && string.Equals(previous, wanted, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    textDecoration.SetText(wanted);
                    appliedText[textDecoration] = wanted;
                }
                catch (Exception exception)
                {
                    Main.Logger.Error("[StaticPreview/DecorationCore] SetText 写入失败："
                        + exception.Message);
                }
            }
        }

        private void ApplyMaskPass(PreviewEvaluationFrame frame)
        {
            if (Main.Settings == null || Main.Settings.SimplifyDecorationMasks)
            {
                // **「简化遮罩」必须真的把裁剪关掉。**
                //
                // 原来这里只是 return，遮罩类型就不再写下去 —— 但组件上的
                // `maskInteraction` 还停在加载时的 VisibleInsideMask，
                // 等于什么都没简化：该被裁掉的照样被裁。
                if (!simplifyMaskApplied)
                {
                    simplifyMaskApplied = true;
                    for (int i = 0; i < states.Count; i++)
                    {
                        DecorationState state = states[i];
                        scrVisualDecoration visual = state == null
                            ? null : state.Decoration as scrVisualDecoration;
                        if (visual == null || visual.isMask())
                        {
                            continue;
                        }
                        if (visual.spriteRenderer != null)
                        {
                            visual.spriteRenderer.maskInteraction = SpriteMaskInteraction.None;
                        }
                    }
                    Main.Logger.Log("[StaticPreview/DecorationCore] 遮罩裁剪已整体关闭（简化遮罩）");
                }
                return;
            }
            if (simplifyMaskApplied)
            {
                // 关掉简化之后，让下一轮把每件的遮罩类型重新写一遍。
                simplifyMaskApplied = false;
                for (int i = 0; i < states.Count; i++)
                {
                    states[i].MaskingApplied = false;
                    states[i].MaskingDepthApplied = false;
                    states[i].HasVisibleApplied = false;
                }
            }
            int wrote = 0;
            for (int i = 0; i < maskCandidateStates.Count; i++)
            {
                DecorationState state = maskCandidateStates[i];
                scrVisualDecoration visual = state.Decoration as scrVisualDecoration;
                if (visual == null)
                {
                    continue;
                }

                // **遮罩类型只由作者值 / 事件决定，不看不透明度。**
                //
                // 原来这里有一句 `if (!FrameVisible || FrameOpacity <= 0.004f) wanted = None;`，
                // 它把「看不见的件」的 maskInteraction 抹成 None。对**被遮的件**
                // 来说这是错的：作者常用 `opacity: 0` 起步、后面再抬起来，
                // 类型一旦被抹掉，恢复写入又要排队（见下面预算那段），
                // 于是大图永远停在「不裁剪」——整片盖住轨道，小窗不出现
                // （杪夏第 214 格的两张 4-3.png 就是这个）。
                //
                // 原生语义也不是这样：`maskingType` 与不透明度无关，
                // opacity 只进 rendererColor；遮罩件不可见时由 SetVisible
                // 关 `spriteMask.enabled`，类型本身不变。
                MaskingType wanted = state.FrameMasking;

                // **遮罩件先写深度范围**（类型和深度是两个独立开关）。
                //
                // **必须去重**：`SetMaskingDepth` 对「作者没写的那一端」是拿
                // SpriteMask **当前**的排序号反推的（原生 `-frontSortingOrder - 1`）。
                // 每帧无脑调用会让范围自己往前爬（实测每轮 +2），
                // 裁出来的窗口越走越偏。只在参数真的变了时写。
                if (wanted == MaskingType.Mask)
                {
                    bool depthChanged = !state.MaskingDepthApplied
                        || state.AppliedDepthUseMasking != state.FrameUseMaskingDepth
                        || state.AppliedMaskingFrontDepth != state.FrameMaskingFrontDepth
                        || state.AppliedMaskingBackDepth != state.FrameMaskingBackDepth;
                    if (depthChanged)
                    {
                        WriteMaskingDepthFast(visual,
                            state.FrameUseMaskingDepth,
                            state.FrameHasMaskingFrontDepth, state.FrameMaskingFrontDepth,
                            state.FrameHasMaskingBackDepth, state.FrameMaskingBackDepth);
                        state.AppliedDepthUseMasking = state.FrameUseMaskingDepth;
                        state.AppliedMaskingFrontDepth = state.FrameMaskingFrontDepth;
                        state.AppliedMaskingBackDepth = state.FrameMaskingBackDepth;
                        state.MaskingDepthApplied = true;
                    }
                }

                // **和组件上的实际值比对，不只信自己的缓存。**
                //
                // 缓存会失配：简化遮罩开关、原生自己的可见性刷新、重新 Analyze
                // 都可能背着本域改组件。只信缓存就永远自愈不了。
                MaskingType actual = ReadMaskingType(visual) ?? MaskingType.None;
                if (actual == wanted && state.MaskingApplied && state.AppliedMasking == wanted)
                {
                    continue;
                }

                WriteMaskingTypeFast(visual, wanted);
                state.AppliedMasking = wanted;
                state.MaskingApplied = true;
                wrote++;

                // **类型变了要按新类型重算 enabled。**
                //
                // 原生 `SetMaskingType` 在 legacy 分支里会补
                //   spriteRenderer.enabled = !isMask();  spriteMask.enabled = isMask();
                // 我们绕开原生 setter 自己写字段，这两行必须自己补 ——
                // 否则遮罩件从 None 变成 Mask 时 `spriteMask` 永远是关的，
                // 小窗自然出不来。
                bool visibleNow = state.FrameVisible && !state.Decoration.forceHide;
                visual.SetVisible(visibleNow);
                state.HasVisibleApplied = true;
                state.AppliedVisible = visibleNow;
            }

            // 一轮写不完不该静默：这是"某段画面不对"最难查的一类。
            // 预算已经取消，正常情况下写完就是写完；这里只在真的超过阈值时报警。
            if (wrote > 64 && Main.VerboseLog)
            {
                Main.Logger.Log("[DecorationCore] 遮罩类型本轮改写 " + wrote + " 件（正常应只在状态切换时发生）");
            }
        }

        /// <summary>
        /// 装饰物探针：模型说该显示、组件却没画时记一行；恢复时再记一行。
        ///
        /// 判据刻意只看**渲染结果**（spriteRenderer 有没有开、sprite 在不在、
        /// mesh 路径有没有在画），不读 `GetVisible()` —— 后者把 alpha 折进去了，
        /// 正好会把「不透明度 0」误报成「组件坏了」。
        /// </summary>
        /// <summary>
        /// 预览里把 `AddObject` 装饰球的尾焰打开。
        ///
        /// 原生 `UpdateTailVisibility()`：
        ///     tailParticles.gameObject.SetActive(!ADOBase.isEditingLevel);
        ///     sparks.gameObject.SetActive(!ADOBase.isEditingLevel &amp;&amp; GetAlpha() != 0f);
        /// —— **编辑器里主动隐藏尾焰**（省得挡住轨道）。工作台预览挂在编辑器
        /// 场景上，`isEditingLevel` 恒为真，于是那颗球的尾焰一直是关的：
        /// 用户看到的就是「球在、尾焰没了」。
        ///
        /// 放在这个域而不是 `SetObjectPreviewDomain`：那个域的 `Evaluate`
        /// 第一句是 `if (keyframes.Count == 0) return;`，而这份谱面一条
        /// `SetObject` 都没有 —— 挂在那里一次都跑不到（实测日志 0 条）。
        /// 这个域无条件遍历所有装饰物，才是对的落点。
        /// </summary>
        private static void ShowObjectDecorationTails()
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null)
            {
                return;
            }
            for (int i = 0; i < manager.allDecorations.Count; i++)
            {
                scrObjectDecoration obj = manager.allDecorations[i] as scrObjectDecoration;
                if (obj == null || obj.objectType != ObjectDecorationType.Planet)
                {
                    continue;
                }
                PlanetRenderer renderer = obj.planetRenderer;
                if (renderer == null)
                {
                    continue;
                }
                if (renderer.tailParticles != null
                    && !renderer.tailParticles.gameObject.activeSelf)
                {
                    renderer.tailParticles.gameObject.SetActive(true);
                }
                if (renderer.sparks != null
                    && !renderer.sparks.gameObject.activeSelf
                    && obj.GetAlpha() != 0f)
                {
                    renderer.sparks.gameObject.SetActive(true);
                }
            }
        }

        private void ProbeDecorations(PreviewEvaluationFrame frame)
        {
            if (Main.Settings == null || !Main.Settings.DecorationProbe)
            {
                if (probeEntries.Count > 0)
                {
                    probeEntries.Clear();
                }
                return;
            }

            int visibleCount = 0;
            int drawnCount = 0;
            int missingCount = 0;
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState state = states[i];
                scrDecoration decoration = state == null ? null : state.Decoration;
                scrVisualDecoration visual = decoration as scrVisualDecoration;
                // 粒子没有 spriteRenderer；遮罩件本来就不画本体 —— 都不在这个判据里。
                if (visual == null || visual.isMask())
                {
                    continue;
                }

                bool wantShown = state.FrameVisible
                    && state.FrameOpacity > 0.02f
                    && state.AppliedScale.x > 0.001f
                    && state.AppliedScale.y > 0.001f;
                if (wantShown)
                {
                    visibleCount++;
                }

                SpriteRenderer renderer = visual.spriteRenderer;
                bool active = visual.gameObject.activeInHierarchy;
                bool spriteDrawing = active && renderer != null
                    && renderer.enabled && renderer.sprite != null;
                bool meshDrawing = active && visual.meshRendererObj != null
                    && visual.meshRendererObj.activeSelf;
                bool drawing = spriteDrawing || meshDrawing;
                if (drawing)
                {
                    drawnCount++;
                }

                int id = decoration.GetInstanceID();
                ProbeEntry entry;
                if (!probeEntries.TryGetValue(id, out entry))
                {
                    entry = new ProbeEntry { LastLogTime = -1000f };
                    probeEntries.Add(id, entry);
                }

                if (!wantShown || drawing)
                {
                    if (entry.Missing)
                    {
                        entry.Missing = false;
                        ProbeLog(frame, state, visual, renderer, meshDrawing, "恢复");
                    }
                    continue;
                }

                missingCount++;
                bool wasMissing = entry.Missing;
                entry.Missing = true;
                if (wasMissing && frame.Time - entry.LastLogTime < 1.5f)
                {
                    continue;
                }
                entry.LastLogTime = frame.Time;
                ProbeLog(frame, state, visual, renderer, meshDrawing, "缺失");
            }

            if (frame.Time - probeSummaryTime >= 2f)
            {
                probeSummaryTime = frame.Time;
                string visibleTags = string.Empty;
                string maskTags = string.Empty;
                string clipTags = string.Empty;
                for (int i = 0; i < states.Count; i++)
                {
                    DecorationState state = states[i];
                    bool summaryShown = state.FrameVisible
                        && state.FrameOpacity > 0.02f
                        && state.AppliedScale.x > 0.001f
                        && state.AppliedScale.y > 0.001f;
                    if (summaryShown)
                    {
                        scrVisualDecoration summaryVisual = state.Decoration as scrVisualDecoration;
                        SpriteRenderer summaryRenderer = summaryVisual == null
                            ? null : summaryVisual.spriteRenderer;
                        Vector3 world = state.Decoration.pivotTrans == null
                            ? Vector3.zero
                            : state.Decoration.pivotTrans.position;
                        // 第三个数字是 Unity 自己的 isVisible：0 表示模型要它显示、
                        // 引擎却判定它不在任何相机的画面里（位置飞了，或被裁掉）。
                        visibleTags += ProbeTag(state) + "("
                            + state.AppliedScale.x.ToString("0.##") + ","
                            + (summaryRenderer == null ? "无" : (summaryRenderer.isVisible ? "1" : "0"))
                            + "," + world.x.ToString("0") + "," + world.y.ToString("0")
                            // **`summaryVisual` 可能是 null。** 不是 scrVisualDecoration
                            // 的装饰物也能走到这里，原来直接 `.gameObject.layer` 解引用，
                            // 探针跑到中途就抛 NullReferenceException 并自动关闭 ——
                            // 那正是"探针只跑到 t≈75 就没了"的原因。
                            + ",L" + (summaryVisual == null ? "?" : summaryVisual.gameObject.layer.ToString())
                            + ":" + (summaryRenderer == null ? "?" : summaryRenderer.sortingLayerName)
                            + ":" + (summaryRenderer == null ? "?" : summaryRenderer.sortingOrder.ToString())
                            + ") ";
                        if (state.FrameMasking == MaskingType.VisibleInsideMask)
                        {
                            // 被遮罩裁的件：`isVisible` 看不出来（遮罩是 shader/RT 层的），
                            // 只能自己算它和每片遮罩的世界包围盒有没有交集。
                            clipTags += ProbeTag(state) + "(" + ProbeMaskCoverage(state) + ") ";
                        }
                    }
                    if (state.Masking != MaskingType.Mask || state.Decoration == null)
                    {
                        continue;
                    }
                    // 遮罩件自己也要对账：模型给的缩放 vs 组件上真实的缩放。
                    // 两者不一致 = 遮罩尺寸没写下去，被它裁的装饰物会整片消失。
                    Vector3 componentScale = state.Decoration.pivotTrans == null
                        ? Vector3.zero
                        : state.Decoration.pivotTrans.localScale;
                    bool? enabled = ProbeMaskEnabled(state.Decoration as scrVisualDecoration);
                    Vector3 maskWorld = state.Decoration.pivotTrans == null
                        ? Vector3.zero
                        : state.Decoration.pivotTrans.position;
                    maskTags += ProbeTag(state)
                        + "(模型=" + state.AppliedScale.x.ToString("0.##")
                        + " 组件=" + componentScale.x.ToString("0.##")
                        + " mask=" + (enabled.HasValue ? (enabled.Value ? "开" : "关") : "无")
                        + " pos=" + maskWorld.x.ToString("0") + "," + maskWorld.y.ToString("0")
                        + " par=" + state.FrameParallax.x.ToString("0.##")
                        + " visible=" + state.FrameVisible + ") ";
                }
                Main.Logger.Log("[DecoProbe] 汇总 t=" + frame.Time.ToString("F2")
                    + " 共" + states.Count + " 模型可见=" + visibleCount
                    + " 实际在画=" + drawnCount + " 缺失=" + missingCount
                    + " | 可见: " + visibleTags);
                if (maskTags.Length > 0)
                {
                    Main.Logger.Log("[DecoProbe] 遮罩 t=" + frame.Time.ToString("F2")
                        + " " + maskTags);
                }
                if (clipTags.Length > 0)
                {
                    Main.Logger.Log("[DecoProbe] 遮罩裁剪 t=" + frame.Time.ToString("F2")
                        + " " + clipTags);
                }
            }
        }

        private static string ProbeTag(DecorationState state)
        {
            return state == null || state.Decoration == null
                || state.Decoration.sourceLevelEvent == null
                ? "?"
                : AuthorString(state.Decoration.sourceLevelEvent, "tag", "?");
        }

        /// <summary>
        /// 算一件 VisibleInsideMask 装饰物和每片遮罩的世界包围盒关系。
        ///
        /// 遮罩裁剪发生在 shader / RT 层，`Renderer.isVisible` 完全看不出来，
        /// 所以只能自己比尺寸。返回「命中几片 + 最近那片的信息」，
        /// 命中 0 就是「模型说该显示、但没有任何遮罩会露出它」。
        /// </summary>
        private string ProbeMaskCoverage(DecorationState state)
        {
            scrVisualDecoration visual = state.Decoration as scrVisualDecoration;
            if (visual == null || visual.spriteRenderer == null
                || visual.spriteRenderer.sprite == null || visual.pivotTrans == null)
            {
                return "尺寸未知";
            }

            Vector3 decoScale = visual.pivotTrans.lossyScale;
            Vector3 decoBounds = visual.spriteRenderer.sprite.bounds.size;
            Vector2 decoCenter = visual.pivotTrans.position;
            Vector2 decoSize = new Vector2(
                Mathf.Abs(decoBounds.x * decoScale.x),
                Mathf.Abs(decoBounds.y * decoScale.y));

            int hits = 0;
            float best = float.MaxValue;
            string nearest = string.Empty;
            for (int i = 0; i < states.Count; i++)
            {
                DecorationState mask = states[i];
                if (mask == null || mask.Masking != MaskingType.Mask)
                {
                    continue;
                }
                scrVisualDecoration maskVisual = mask.Decoration as scrVisualDecoration;
                if (maskVisual == null || maskVisual.spriteRenderer == null
                    || maskVisual.spriteRenderer.sprite == null || maskVisual.pivotTrans == null)
                {
                    continue;
                }
                bool? enabled = ProbeMaskEnabled(maskVisual);
                if (enabled.HasValue && !enabled.Value)
                {
                    continue;
                }

                Vector3 maskScale = maskVisual.pivotTrans.lossyScale;
                Vector3 maskBounds = maskVisual.spriteRenderer.sprite.bounds.size;
                Vector2 maskCenter = maskVisual.pivotTrans.position;
                Vector2 maskSize = new Vector2(
                    Mathf.Abs(maskBounds.x * maskScale.x),
                    Mathf.Abs(maskBounds.y * maskScale.y));
                if (maskSize.x < 0.01f || maskSize.y < 0.01f)
                {
                    // 尺寸为 0 的遮罩什么都盖不住，不能算命中
                    // （之前 0x0 的遮罩因为中心重合被当成命中，掩盖了真问题）。
                    continue;
                }

                // 轴对齐矩形的最短距离（忽略旋转；这里只用来判断「有没有可能盖住」）。
                float gapX = Mathf.Max(0f,
                    Mathf.Abs(decoCenter.x - maskCenter.x) - (decoSize.x + maskSize.x) * 0.5f);
                float gapY = Mathf.Max(0f,
                    Mathf.Abs(decoCenter.y - maskCenter.y) - (decoSize.y + maskSize.y) * 0.5f);
                float distance = Mathf.Sqrt(gapX * gapX + gapY * gapY);
                if (distance <= 0f)
                {
                    hits++;
                }
                if (distance < best)
                {
                    best = distance;
                    nearest = ProbeTag(mask) + "@" + maskCenter.x.ToString("0") + ","
                        + maskCenter.y.ToString("0") + " 尺寸="
                        + maskSize.x.ToString("0") + "x" + maskSize.y.ToString("0");
                }
            }

            return "命中=" + hits + " " +
                (nearest.Length == 0 ? "无遮罩" : "最近=" + nearest + " 距=" + best.ToString("0"));
        }

        private static readonly FieldInfo SpriteMaskFieldInfo =
            typeof(scrVisualDecoration).GetField("spriteMask",
                BindingFlags.Public | BindingFlags.Instance);
        /// <summary>
        /// 读老管线那颗 SpriteMask 的 enabled。类型在 UnityEngine.SpriteMaskModule
        /// 里、本工程没有引用那个模块（直接写类型名会 CS1069），只能走反射。
        ///
        /// **必须按 Renderer 强转**：SpriteMask 继承的是 Renderer，不是 Behaviour；
        /// 走 PropertyInfo 或按 Behaviour 转都会失败（前者还会抛
        /// InvalidCastException，把整个装饰物域停掉）。
        /// </summary>
        private static bool? ProbeMaskEnabled(scrVisualDecoration visual)
        {
            if (visual == null || SpriteMaskFieldInfo == null)
            {
                return null;
            }
            try
            {
                Renderer maskRenderer = SpriteMaskFieldInfo.GetValue(visual) as Renderer;
                return maskRenderer == null ? (bool?)null : maskRenderer.enabled;
            }
            catch (Exception)
            {
                // 读不到就算了：这一格显示「无」，不影响别的诊断。
                return null;
            }
        }

        private static void ProbeLog(PreviewEvaluationFrame frame, DecorationState state,
            scrVisualDecoration visual, SpriteRenderer renderer, bool meshDrawing, string status)
        {
            string tag = state.Decoration.sourceLevelEvent == null
                ? "?"
                : AuthorString(state.Decoration.sourceLevelEvent, "tag", "?");
            SpriteAlphaMask mask = visual.spriteAlphaMask;
            Main.Logger.Log("[DecoProbe] " + status
                + " t=" + frame.Time.ToString("F3")
                + " tag=" + tag
                + " image=" + (state.AppliedImage ?? "")
                + " 模型(visible=" + state.FrameVisible
                + " opacity=" + state.FrameOpacity.ToString("F2")
                + " scale=" + state.AppliedScale.x.ToString("F2") + "x"
                + state.AppliedScale.y.ToString("F2")
                + " depth=" + state.AppliedDepth
                + " masking=" + state.FrameMasking + ")"
                + " 组件(active=" + visual.gameObject.activeInHierarchy
                + " renderer=" + (renderer == null ? "无" : (renderer.enabled ? "开" : "关"))
                + " sprite=" + (renderer == null || renderer.sprite == null
                    ? "null" : renderer.sprite.name)
                + " mesh=" + (meshDrawing ? "画" : "关")
                + " spriteMask=" + (mask == null ? "无" : (mask.enabled ? "开" : "关"))
                + ").");
        }

        /// <summary>
        /// 缺图装饰物的占位图（`DefaultNullDecoration`）显示 / 隐藏。
        ///
        /// 走游戏自己的 `scrDecorationManager.ShowEmptyDecorations` —— 那正是
        /// 原版在「进编辑器」和「开始播放」两处分别调 `true` / `false` 的方法。
        /// 自己遍历装饰物去改 sprite 是错的：管理器内部还有缓存的判断
        /// （`spriteRenderer.sprite == defaultSprite`），绕过它就再也切不回来。
        ///
        /// 预览期间调 `false`（隐藏），退出时调 `true` 还原成编辑器那一档。
        /// </summary>
        private static void ApplyEmptyDecorationVisibility(bool show)
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null)
            {
                return;
            }
            try
            {
                manager.ShowEmptyDecorations(show);
            }
            catch (Exception exception)
            {
                Main.Logger.Warning("[Deco] ShowEmptyDecorations(" + show + ") 失败："
                    + exception.Message);
            }
        }

        private static void ApplyLegacyMaskPipeline(bool legacy)
        {
            if (Main.Settings == null || !Main.Settings.UseLegacySpriteMask)
            {
                return;
            }
            scrController controller = ADOBase.controller;
            if (controller == null)
            {
                return;
            }
            if (legacy)
            {
                if (!legacyMaskApplied)
                {
                    legacyMaskOriginal = controller.disableV15Features;
                    legacyMaskApplied = true;
                }
                controller.disableV15Features = true;
                return;
            }
            if (legacyMaskApplied)
            {
                controller.disableV15Features = legacyMaskOriginal;
                legacyMaskApplied = false;
            }
        }

        private static bool legacyMaskApplied;
        private static bool legacyMaskOriginal;

        /// <summary>
        /// 把「遮罩类型」和「遮罩深度范围」一起写下去 —— **两个都得写**。
        ///
        /// 只写 `maskInteraction` 是不够的：遮罩件的 `SpriteMask` 还有一个
        /// 排序范围（`frontSortingOrder` ~ `backSortingOrder`），它决定这个
        /// 遮罩**能裁到哪些层上的图**。原版在创建装饰物和遮罩参数变化时都会调
        /// `SetMaskingDepth(customRange, frontDepth, backDepth)` 重算它。
        ///
        /// 不写这一项的后果（实测）：杪夏第 214 格有两张 `4-3.png`，
        /// `maskingType: VisibleOutsideMask` + `useMaskingDepth: true` +
        /// `maskingBackDepth: -100`，尺寸 500×500 铺满屏幕。原版靠深度范围
        /// 把它们裁在轨道之外；我们不写 → SpriteMask 用默认范围 →
        /// 「遮罩外可见」变成整片可见 → **整段轨道和装饰物被大图盖住**，
        /// 一直到 282 格那批 `opacity: 0` 把它们关掉才恢复。
        ///
        /// 公式照抄原生 `SetMaskingDepth`：深度按 `depth >= 0 → "Bg" : "Default"`
        /// 选层，排序号是 `-depth`（front 还要 +1）。
        /// </summary>
        private static void WriteMaskingTypeFast(scrVisualDecoration decoration, MaskingType type)
        {
            if (decoration == null)
            {
                return;
            }
            SpriteRenderer renderer = decoration.spriteRenderer;
            if (renderer != null)
            {
                switch (type)
                {
                    case MaskingType.VisibleInsideMask:
                        renderer.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
                        break;
                    case MaskingType.VisibleOutsideMask:
                        renderer.maskInteraction = SpriteMaskInteraction.VisibleOutsideMask;
                        break;
                    default:
                        renderer.maskInteraction = SpriteMaskInteraction.None;
                        break;
                }
            }
            ReadMaskingType(decoration);   // 保证字段缓存已初始化
            if (maskingTypeField != null)
            {
                maskingTypeField.SetValue(decoration, type);
            }
        }

        /// <summary>
        /// 写遮罩的排序深度范围。和 <see cref="WriteMaskingTypeFast"/> 配套，
        /// 参数语义和原生 `scrVisualDecoration.SetMaskingDepth(bool, int?, int?)` 一致：
        /// 传 null 表示"这一端沿用当前 SpriteMask 自己算出来的范围"。
        ///
        /// 只在值真的变了才写 —— `SpriteMask` 的这几个属性每帧写会触发
        /// 渲染状态重建，而本谱 500 多件装饰物里绝大多数整段不动。
        /// </summary>
        private static void WriteMaskingDepthFast(scrVisualDecoration decoration,
            bool customRange, bool useFront, int frontDepth, bool useBack, int backDepth)
        {
            if (decoration == null)
            {
                return;
            }
            SpriteMask mask = decoration.spriteMask;
            if (mask == null)
            {
                return;
            }

            mask.isCustomRangeActive = customRange;

            // 原生：没给的那一端取「当前 SpriteMask 自己算出来的范围」。
            int front = useFront
                ? frontDepth
                : -mask.frontSortingOrder - 1;
            int back = useBack
                ? backDepth
                : -mask.backSortingOrder;
            // 原生在这里会交换，保证 front <= back。
            if (back < front)
            {
                int swap = front;
                front = back;
                back = swap;
            }

            mask.frontSortingLayerID = SortingLayer.NameToID(front >= 0 ? "Bg" : "Default");
            mask.frontSortingOrder = -front + 1;
            mask.backSortingLayerID = SortingLayer.NameToID(back >= 0 ? "Bg" : "Default");
            mask.backSortingOrder = -back;
        }

        private static MaskingType? ReadMaskingType(scrVisualDecoration decoration)
        {
            // 粒子装饰物不是 scrVisualDecoration，而播种路径在调到这里之前
            // 会做强制转换，所以 null 是正常输入。对实例字段调
            // FieldInfo.GetValue(null) 会抛 TargetException 而不是返回 null，那会
            // 中断整个 Analyze，让预览一个装饰物都没有。
            if (decoration == null)
            {
                return null;
            }

            if (maskingTypeField == null)
            {
                maskingTypeField = typeof(scrVisualDecoration).GetField(
                    "maskingType",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (maskingTypeField == null)
                {
                    Main.Logger.Warning(
                        "[Decorations] scrVisualDecoration.maskingType not found; falling back"
                        + " to isMask(), which cannot see VisibleInside/OusideMask.");
                    return null;
                }
            }

            try
            {
                object raw = maskingTypeField.GetValue(decoration);
                return raw is MaskingType ? (MaskingType?)raw : null;
            }
            catch (Exception exception)
            {
                Main.Logger.Warning("[Decorations] could not read maskingType: " + exception.Message);
                maskingTypeField = null;
                return null;
            }
        }

        /// <summary>
        /// 读作者/事件里的布尔值。谱面用 `"Enabled" / "Disabled"` 字符串表示开关，
        /// 直接按 bool 强转会失败并静默取默认值，所以统一走这里。
        /// </summary>
        private static bool BoolOf(object raw, bool fallback)
        {
            if (raw == null)
            {
                return fallback;
            }
            if (raw is bool)
            {
                return (bool)raw;
            }
            string text = raw.ToString();
            if (string.Equals(text, "Enabled", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(text, "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            bool parsed;
            if (bool.TryParse(text, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static bool AuthorBool(ADOFAI.LevelEvent levelEvent, string key, bool fallback)
        {
            if (levelEvent == null)
            {
                return fallback;
            }
            object raw;
            return levelEvent.TryGet<object>(key, out raw) ? BoolOf(raw, fallback) : fallback;
        }

        /// <summary>
        /// 这个装饰物当前跟着哪颗行星；不是行星相对的装饰物返回 null。
        ///
        /// 原生在 `SetPlacementType` 里把控制器上那颗球记进 `followPlanet`，
        /// 并且在同一个方法的开头就把它清空，所以 `followPlanet` 永远和
        /// `placementType` 一致——它比我们自己按枚举去猜更可靠。兜底那条
        /// 分支只照顾"刚建出来、还没跑过 SetPlacementType"的装饰物。
        /// </summary>
        private static scrPlanet ResolveFollowPlanet(scrDecoration decoration, DecPlacementType placement)
        {
            if (decoration == null)
            {
                return null;
            }

            if (decoration.followPlanet != null)
            {
                return decoration.followPlanet;
            }

            scrController controller = ADOBase.controller;
            if (controller == null)
            {
                return null;
            }

            switch (placement)
            {
                case DecPlacementType.RedPlanet:
                    return controller.planetRed;
                case DecPlacementType.BluePlanet:
                    return controller.planetBlue;
                case DecPlacementType.GreenPlanet:
                    return controller.planetGreen;
                default:
                    return null;
            }
        }

        private static MaskingType? AuthorMasking(ADOFAI.LevelEvent levelEvent)
        {
            if (levelEvent == null)
            {
                return null;
            }
            object raw;
            if (!levelEvent.TryGet<object>("maskingType", out raw) || raw == null)
            {
                return null;
            }
            if (raw is MaskingType)
            {
                return (MaskingType)raw;
            }
            MaskingType parsed;
            if (System.Enum.TryParse(raw.ToString(), out parsed))
            {
                return parsed;
            }
            return null;
        }

        /// <summary>
        /// 读作者写的整数。**不能用 `LevelEvent.GetInt`** —— 那是硬转换
        /// （`(T)value`），谱面里同一个字段在不同作者手里可能是 int / float / 字符串，
        /// 类型对不上就抛 `InvalidCastException`，而这个异常发生在 `Analyze` 里，
        /// 会把**整个装饰物域**废掉：一件装饰物都不更新，画面上一片空白。
        /// 本谱（星相运轨）就是这么被打穿的。
        /// </summary>
        private static int AuthorInt(ADOFAI.LevelEvent levelEvent, string key, int fallback)
        {
            if (levelEvent == null)
            {
                return fallback;
            }
            object value;
            if (!levelEvent.TryGet<object>(key, out value) || value == null)
            {
                return fallback;
            }
            try
            {
                return System.Convert.ToInt32(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// 作者的这条事件里到底有没有这个键。
        ///
        /// 用在遮罩深度上：原生 `SetMaskingDepth(front, back)` 对**没写**的那一端
        /// 取「当前 SpriteMask 自己算出来的范围」，而不是当成 -1。所以必须能区分
        /// "作者写了 -1" 和 "作者根本没写"——只看读出来的值分不开（默认值也是 -1）。
        /// </summary>
        private static bool AuthorHasKey(ADOFAI.LevelEvent levelEvent, string key)
        {
            if (levelEvent == null || string.IsNullOrEmpty(key))
            {
                return false;
            }
            object value;
            return levelEvent.TryGet<object>(key, out value) && value != null;
        }

        /// <summary>
        /// 读作者写的字符串。理由同 <see cref="AuthorInt"/>：`GetString` 是硬转换，
        /// 字段类型不符会抛异常并连带废掉整个域。
        /// </summary>
        private static string AuthorString(ADOFAI.LevelEvent levelEvent, string key, string fallback)
        {
            if (levelEvent == null)
            {
                return fallback;
            }
            object value;
            if (!levelEvent.TryGet<object>(key, out value) || value == null)
            {
                return fallback;
            }
            string text = value as string;
            return text ?? value.ToString();
        }

        /// <summary>
        /// 读作者写的颜色。**不用 `Get<Color>`**：同一个 `color` 字段在不同谱面里
        /// 可能是 `"ffffff"` 这样的十六进制字符串，也可能是对象；硬转换遇到字符串
        /// 就抛 `InvalidCastException`，整个装饰物域在 `Analyze` 阶段就废掉。
        /// 本谱（星相运轨）510 件装饰物写的是字符串。
        /// </summary>
        private static Color AuthorColor(ADOFAI.LevelEvent levelEvent, string key, Color fallback)
        {
            if (levelEvent == null)
            {
                return fallback;
            }
            object raw;
            if (!levelEvent.TryGet<object>(key, out raw) || raw == null)
            {
                return fallback;
            }
            if (raw is Color)
            {
                return (Color)raw;
            }
            string text = raw as string;
            if (!string.IsNullOrEmpty(text))
            {
                string hex = text[0] == '#' ? text : "#" + text;
                Color parsed;
                if (ColorUtility.TryParseHtmlString(hex, out parsed))
                {
                    return parsed;
                }
            }
            return fallback;
        }

        /// <summary>读事件上的字符串字段，读不到就返回空串（不抛异常）。</summary>
        private static string SafeString(PreviewEventSnapshot levelEvent, string key)
        {
            if (levelEvent == null)
            {
                return string.Empty;
            }
            try
            {
                return levelEvent.GetString(key) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>把「遮罩类型 + 目标 tag」压成一个整数签名，用于判断是否需要重算缓存。</summary>
        /// <summary>向量近似相等（写入去重，容差 0.001 小于一个屏幕像素）。</summary>
        private static bool Approximately(Vector2 a, Vector2 b)
        {
            return Mathf.Abs(a.x - b.x) <= 0.001f && Mathf.Abs(a.y - b.y) <= 0.001f;
        }

        private static bool Approximately(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) <= 0.001f && Mathf.Abs(a.g - b.g) <= 0.001f
                && Mathf.Abs(a.b - b.b) <= 0.001f && Mathf.Abs(a.a - b.a) <= 0.001f;
        }

        /// <summary>事件表里第一条 Start &gt; time 的下标（表已按 Start 升序）。</summary>
        private static int UpperBoundByStart(System.Collections.Generic.List<MoveEvent> events, float time)
        {
            int low = 0;
            int high = events.Count;
            while (low < high)
            {
                int mid = (low + high) >> 1;
                if ((float)events[mid].Start <= time)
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

        private static float AuthorFloat(ADOFAI.LevelEvent levelEvent, string key, float fallback)
        {
            if (levelEvent == null)
            {
                return fallback;
            }
            object value;
            if (!levelEvent.TryGet<object>(key, out value) || value == null)
            {
                return fallback;
            }
            try
            {
                return System.Convert.ToSingle(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// 这个属性在作者那边是不是「启用」的。缺键按启用算 —— 和原生的
        /// `TryGetAndSet(..., onlyIfEnabled: true)` 同一套语义。
        /// </summary>
        private static bool AuthorEnabled(ADOFAI.LevelEvent levelEvent, string key)
        {
            bool value;
            return levelEvent == null || levelEvent.disabled == null
                || !levelEvent.disabled.TryGetValue(key, out value) || !value;
        }

        /// <summary>
        /// 装饰物该从哪儿起步。
        ///
        /// 「位置」被勾掉时用**落点**（`startPos` 减掉作者写的偏移）：`startPos`
        /// 是 `SetPlacementType` 里算出来的 `落点 + 位置×格宽`，减回去就是落点。
        /// 相机锚定的那两种放置方式，偏移不是按格宽算的，直接减。
        ///
        /// 没勾掉时仍读组件当前值 —— 那是 `Setup` 刚摆好、也是 MoveDecorations
        /// 一路改过来的位置，和以前完全一致。
        /// </summary>
        private static Vector2 AuthorPosition(scrDecoration decoration)
        {
            if (decoration == null)
            {
                return Vector2.zero;
            }
            // **起点一律按作者数据算，不读组件当前值。**
            //
            // `pivotPosVec` 是「上一次求值/上一次播放留下的」位置：我们的求值器
            // 自己每帧会写它，勾掉「位置」时又会把它写成落点。拿它当下一轮的
            // 起点，就成了「勾回来还是停在落点上」——必须等原生再跑一次 Setup
            // 才能纠正（用户看到的就是「动一下播放头才瞬间归位」）。
            //
            // **`startPos` 也不能直接用 —— 它的坐标系取决于当前的 `placementType`。**
            //
            // `SetPlacementType` 里先算 `vector = position * tileSize`，然后
            // `Camera` / `CameraAspect` 那两支要 `vector /= tileSize` 除回去。
            // 所以同一个 `position: [-1.5, 0]`：
            //     Camera 模式      → startPos = -1.5   （归一化屏幕坐标）
            //     LastPosition 模式 → startPos = -2.25  （世界坐标）
            //
            // 本谱面的球是 `AddObject` 写的 `relativeTo: Camera`，建出来 `startPos = -1.5`；
            // 回放第一条 `MoveDecorations`（`relativeTo: LastPosition`）时
            // `SetPlacementType` 才把它改成 `-2.25`。而播种发生在回放之前 ——
            // 抓到的是 `-1.5`，比真实锚点小了半个格宽，两球各向内缩 0.75，
            // 间距从 4.5 变成 3.0（用户报的「太近」）。
            //
            // 所以按**作者写的 `position`** 直接算世界坐标，绕开 `startPos`。
            ADOFAI.LevelEvent levelEvent = decoration.sourceLevelEvent;
            Vector2 offset = ReadListVector2(levelEvent, "position", Vector2.zero);
            float tile = ADOBase.controller == null ? 1f : ADOBase.controller.tileSize;
            bool camera = decoration.placementType == DecPlacementType.Camera
                || decoration.placementType == DecPlacementType.CameraAspect;
            Vector2 anchor = decoration.startPos;
            if (!AuthorEnabled(levelEvent, "position"))
            {
                // 位置勾掉了：锚点就是「落点」，把这层偏移减回去。
                return camera ? anchor - offset : anchor - offset * tile;
            }
            // 位置启用：锚点本身就是作者写的落点（已统一成世界坐标）。
            return anchor;
        }

        /// <summary>
        /// 装饰物该从哪儿起步**做 pivot 偏移**，按作者数据算，不读组件当前值。
        ///
        /// 倍率和原版逐字一致（`scrDecoration.cs:700-701`）：
        ///
        ///     bool flag5 = placementType == Camera || CameraAspect;
        ///     pivotOffset = ev["pivotOffset"] * (flag5 ? 1f : tileSize);
        ///
        /// **和 `AuthorPosition` 是同一套思路**：组件上的 `pivotOffsetVec`
        /// 是「上一次求值/上一次播放留下的」，会被 `pivotOffset: [0,0]`
        /// 这类事件永久改掉，不能再当种子。
        ///
        /// **不看 `disabled`** —— 原版那一行是无条件读的，`disabled` 只影响
        /// 编辑器显示，不影响 `Setup` 把它乘进 `pivotOffset`。
        /// （第一版加了 `AuthorEnabled` 门，结果勾掉 `pivotOffset` 的装饰物
        /// 全被按 0 处理、整批挪位，正是"改坏了装饰物"。）
        /// </summary>
        private static Vector2 AuthorPivot(scrDecoration decoration)
        {
            if (decoration == null)
            {
                return Vector2.zero;
            }

            ADOFAI.LevelEvent levelEvent = decoration.sourceLevelEvent;

            // 读不到作者值时退回组件当前值 —— 注意它**已经是世界单位**
            // （原版 `Setup` 写进去时就乘过了），不能再乘一遍。
            Vector2 author;
            if (levelEvent == null
                || !TryReadListVector2(levelEvent, "pivotOffset", out author))
            {
                return decoration.pivotOffsetVec;
            }

            DecPlacementType placement = decoration.placementType;
            bool camera = placement == DecPlacementType.Camera
                || placement == DecPlacementType.CameraAspect;
            if (camera)
            {
                return author;
            }
            float tile = ADOBase.controller == null ? 1f : ADOBase.controller.tileSize;
            return author * tile;
        }

        /// <summary>
        /// 读 `[x, y]`，**读不到时返回 false 而不是兜底值**。
        ///
        /// `AuthorPivot` 需要区分「作者写了 0」和「作者没写」—— 前者要乘
        /// tileSize 得到 0，后者要用组件当前值。用 `ReadListVector2` 的
        /// 兜底版会把两者混成一个。
        /// </summary>
        private static bool TryReadListVector2(ADOFAI.LevelEvent levelEvent,
            string key, out Vector2 value)
        {
            value = Vector2.zero;
            if (levelEvent == null)
            {
                return false;
            }

            // **先试 `Vector2`，再退回 `IList`。**
            //
            // 谱面里这个键存的是 `[x, y]`，但 `LevelEvent` 在加载时会把其中
            // 一部分键**提前转成 `Vector2`**（`AuthorScale` 就是先试 `Vector2`
            // 再退回列表，同一个文件里的既有写法）。只写列表一条分支的话，
            // `pivotOffset` 这种已被转换的键会读成"没有"，`AuthorPivot`
            // 于是永远走兜底，等于没改。
            Vector2 pair;
            if (levelEvent.TryGet<Vector2>(key, out pair))
            {
                value = pair;
                return true;
            }

            object raw;
            if (!levelEvent.TryGet<object>(key, out raw) || raw == null)
            {
                return false;
            }
            System.Collections.IList list = raw as System.Collections.IList;
            if (list == null || list.Count < 2)
            {
                return false;
            }
            try
            {
                value = new Vector2(
                    System.Convert.ToSingle(list[0], System.Globalization.CultureInfo.InvariantCulture),
                    System.Convert.ToSingle(list[1], System.Globalization.CultureInfo.InvariantCulture));
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>按 `[x, y]` 形态读一个二维值（谱面里存的是列表）。</summary>
        private static Vector2 ReadListVector2(ADOFAI.LevelEvent levelEvent, string key,
            Vector2 fallback)
        {
            object raw;
            if (levelEvent == null || !levelEvent.TryGet<object>(key, out raw) || raw == null)
            {
                return fallback;
            }
            System.Collections.IList list = raw as System.Collections.IList;
            if (list == null || list.Count < 2)
            {
                return fallback;
            }
            try
            {
                return new Vector2(
                    System.Convert.ToSingle(list[0], System.Globalization.CultureInfo.InvariantCulture),
                    System.Convert.ToSingle(list[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// 读作者写的 scale（`[x, y]`）。读不出来时退回组件当前值 —— 宁可这一次
        /// 不纯净，也不要让「作者写了 300×300」的装饰物在第一个 scale 事件之前
        /// 变成 100×100。
        /// </summary>
        private static Vector2 AuthorScale(ADOFAI.LevelEvent levelEvent, Vector2 fallbackRuntime)
        {
            Vector2 pair;
            if (levelEvent != null && levelEvent.TryGet<Vector2>("scale", out pair))
            {
                return pair;
            }
            object raw;
            if (levelEvent != null && levelEvent.TryGet<object>("scale", out raw) && raw != null)
            {
                System.Collections.IList list = raw as System.Collections.IList;
                if (list != null && list.Count >= 2)
                {
                    try
                    {
                        return new Vector2(
                            System.Convert.ToSingle(list[0], System.Globalization.CultureInfo.InvariantCulture),
                            System.Convert.ToSingle(list[1], System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch
                    {
                        return fallbackRuntime * 100f;
                    }
                }
            }
            return fallbackRuntime * 100f;
        }

        /// <summary>
        /// 把一件装饰物的事件表展开成 16 条时间轴（纯函数求值用）。
        ///
        /// **为什么在 Analyze 里做、而不是求值时做**：
        ///
        /// 位置 / 视差偏移这几条通道的事件值是**相对增量**
        /// （`target = origin + offset × tileSize`），而 `origin` 又取决于
        /// 上一个事件（`relativeTo: LastPosition`）或作者基线。
        /// `ChannelTimeline` 只接受绝对目标值，所以这个折算必须在
        /// 事件按时间排好之后、一次性算完。
        ///
        /// 好处：求值时就是 16 次 `TryEvaluate`（各一次二分），
        /// 不再有回放循环、不再有折叠缓存。
        /// </summary>
        private static void BuildTimelines(DecorationState state, float tileSize)
        {
            List<MoveEvent> events = state.Events;
            if (events.Count == 0)
            {
                return;
            }

            // 位置/视差的累进基点。`LastPosition` 取它，其它取作者基线。
            Vector2 positionOrigin = state.Baseline;
            Vector2 parallaxOrigin = state.Parallax;
            Vector2 parallaxOffsetOrigin = state.ParallaxOffset;

            for (int i = 0; i < events.Count; i++)
            {
                MoveEvent e = events[i];
                double start = e.Start;
                float duration = e.Duration;
                Func<float, float> ease = ToTimelineEase(e.Ease);

                if (e.HasPosition)
                {
                    // `relativeTo: LastPosition` 的基准是「上一条事件完成后停在哪」，
                    // 也就是当前累进值；其它模式一律锚作者基线。
                    float baseX = e.Placement == DecPlacementType.LastPosition
                        ? positionOrigin.x : state.Baseline.x;
                    float baseY = e.Placement == DecPlacementType.LastPosition
                        ? positionOrigin.y : state.Baseline.y;
                    if (!float.IsNaN(e.Position.x))
                    {
                        float targetX = baseX + e.Position.x * tileSize;
                        state.PositionX.Add(start, duration, targetX, ease);
                        positionOrigin.x = targetX;
                    }
                    if (!float.IsNaN(e.Position.y))
                    {
                        float targetY = baseY + e.Position.y * tileSize;
                        state.PositionY.Add(start, duration, targetY, ease);
                        positionOrigin.y = targetY;
                    }
                }
                if (e.HasPivot)
                {
                    if (!float.IsNaN(e.Pivot.x))
                    {
                        state.PivotX.Add(start, duration, e.Pivot.x * tileSize, ease);
                    }
                    if (!float.IsNaN(e.Pivot.y))
                    {
                        state.PivotY.Add(start, duration, e.Pivot.y * tileSize, ease);
                    }
                }
                if (e.HasRotation)
                {
                    state.RotationTrack.Add(start, duration, e.Rotation, ease);
                }
                if (e.HasScale)
                {
                    if (!float.IsNaN(e.Scale.x))
                    {
                        state.ScaleXTrack.Add(start, duration, e.Scale.x / 100f, ease);
                    }
                    if (!float.IsNaN(e.Scale.y))
                    {
                        state.ScaleYTrack.Add(start, duration, e.Scale.y / 100f, ease);
                    }
                }
                if (e.HasColor)
                {
                    state.ColorR.Add(start, duration, e.Color.r, ease);
                    state.ColorG.Add(start, duration, e.Color.g, ease);
                    state.ColorB.Add(start, duration, e.Color.b, ease);
                    state.ColorA.Add(start, duration, e.Color.a, ease);
                }
                if (e.HasOpacity)
                {
                    state.OpacityTrack.Add(start, duration, e.Opacity / 100f, ease);
                }
                if (e.HasParallax)
                {
                    if (!float.IsNaN(e.Parallax.x))
                    {
                        state.ParallaxX.Add(start, duration, e.Parallax.x, ease);
                        parallaxOrigin.x = e.Parallax.x;
                    }
                    if (!float.IsNaN(e.Parallax.y))
                    {
                        state.ParallaxY.Add(start, duration, e.Parallax.y, ease);
                        parallaxOrigin.y = e.Parallax.y;
                    }
                }
                if (e.HasParallaxOffset)
                {
                    if (!float.IsNaN(e.ParallaxOffset.x))
                    {
                        float targetX = e.ParallaxOffset.x * tileSize;
                        state.ParallaxOffsetX.Add(start, duration, targetX, ease);
                        parallaxOffsetOrigin.x = targetX;
                    }
                    if (!float.IsNaN(e.ParallaxOffset.y))
                    {
                        float targetY = e.ParallaxOffset.y * tileSize;
                        state.ParallaxOffsetY.Add(start, duration, targetY, ease);
                        parallaxOffsetOrigin.y = targetY;
                    }
                }
            }

            state.PositionX.Sort();
            state.PositionY.Sort();
            state.PivotX.Sort();
            state.PivotY.Sort();
            state.RotationTrack.Sort();
            state.ScaleXTrack.Sort();
            state.ScaleYTrack.Sort();
            state.ColorR.Sort();
            state.ColorG.Sort();
            state.ColorB.Sort();
            state.ColorA.Sort();
            state.OpacityTrack.Sort();
            state.ParallaxX.Sort();
            state.ParallaxY.Sort();
            state.ParallaxOffsetX.Sort();
            state.ParallaxOffsetY.Sort();
        }

        private static Func<float, float> ToTimelineEase(Ease ease)
        {
            return value => PreviewEase.EasedValue(0f, 1f, value, ease);
        }

        /// <summary>
        /// 一条时间轴在 `t` 时刻的值。没有事件影响过时用 `fallback`（作者值）。
        /// </summary>
        private static float EvalTimeline(ChannelTimeline timeline, double t, float fallback)
        {
            float value;
            timeline.TryEvaluate(t, fallback, out value);
            return value;
        }

        private static Color ReadColor(PreviewEventSnapshot levelEvent, string key, Color fallback)
        {
            try
            {
                return levelEvent.GetColor(key, fallback);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
