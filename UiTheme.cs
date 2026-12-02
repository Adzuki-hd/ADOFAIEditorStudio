using UnityEngine;

namespace ADOFAIEditorStudio.Ui
{
    /// <summary>
    /// 一套主题的全部语义取值。控件只读 <see cref="Current"/>，绝不直接引用 UiPrimitives。
    ///
    /// **2026-12-03 起只剩「默认」黑色调一套**（用户要求删掉其余主题包）。
    /// 字段结构保持原样，控件代码不用改；以后再想加主题，照着
    /// <see cref="Mono"/> 再写一个实例并加进 <see cref="All"/> 即可。
    /// </summary>
    internal sealed class UiTheme
    {
        internal string Id;
        internal string DisplayName;

        // ── 表面 ──────────────────────────────────────────────────────────
        // 从最底到最上是 page → panel → raised → overlay，四档足够拉开层次；
        // well 是唯一往下沉的一档（输入框凹槽），比 page 还深。
        internal Color SurfacePage;
        internal Color SurfacePanel;
        internal Color SurfaceRaised;
        /// <summary>悬停态的凸起面。比 SurfaceRaised 再亮一档。</summary>
        internal Color SurfaceRaisedHover;
        /// <summary>
        /// 按下态的凸起面。比常态**再暗一档** —— 按下去要往下沉，
        /// 和主按钮「按下变深」是同一个方向。给次要按钮用。
        /// </summary>
        internal Color SurfaceRaisedPressed;
        internal Color SurfaceOverlay;
        internal Color SurfaceWell;
        /// <summary>比 Raised 更高一档，给凸起卡片内部的内容用（缩略图、色块）。</summary>
        internal Color SurfaceThumb;
        /// <summary>
        /// 面板标题条的实心底衬。比面板亮一档，四条横带才立得起来。
        /// </summary>
        internal Color SurfaceBand;
        /// <summary>
        /// 顶栏带（标题 / 菜单 / 标签条那三行）的底色。
        ///
        /// 全局背景已改纯黑，顶栏再纯黑就和内容糊成一片，所以这里单独留一档
        /// 极浅的灰（原来的 #0B0B0B）。**无边框、无圆角**，只是一块满宽矩形。
        /// </summary>
        internal Color SurfaceTopBand;

        // ── 输入框 ────────────────────────────────────────────────────────
        // 三件套：填充 / 描边 / 占位字。**只在这里定一次**，
        // 所有 TextField 共用 —— 之前每个调用点各写一遍，结果同一个界面里
        // 出现了三种输入框外观（有的有边、有的没边、占位字一栏深一栏浅）。
        /// <summary>
        /// 模块描边。1px，所有面板 / 卡片 / 浮层共用这一条。
        ///
        /// **比填充亮一档、比面板底亮两档** —— 深底上一条 1px 的线，
        /// 作用是「让相邻两块面在视觉上分开」，不是装饰。
        /// </summary>
        internal Color ModuleBorder;
        /// <summary>
        /// 药丸（装饰物名字 / 标签那两颗）的填充。**纯填充、无描边**。
        /// 比输入框再暗一点点 —— 它压在列表行上，不该比行更抢眼。
        /// </summary>
        internal Color PillFill;
        /// <summary>药丸的弱化填充（标签用）。比 PillFill 再低一档。</summary>
        internal Color PillFillSubtle;
        /// <summary>选中行里药丸的填充。跟着行的选中色走，但更实一点。</summary>
        internal Color PillSelectedFill;
        /// <summary>输入框填充。比面板再亮一档，凹下去的那块面才分得出来。</summary>
        internal Color FieldFill;
        /// <summary>输入框描边。1px，比填充亮两档。</summary>
        internal Color FieldBorder;
        /// <summary>占位文字（「请输入…」那一档）。比正文暗，但不至于读不见。</summary>
        internal Color FieldPlaceholder;

        // ── 文字 ──────────────────────────────────────────────────────────
        // 三级足够：正文 / 次要 / 弱化。等级再多就分不出主次了。
        internal Color TextPrimary;
        internal Color TextSecondary;
        internal Color TextMuted;
        internal Color TextDisabled;
        /// <summary>
        /// 强调文字：把关键词从正文里拎出来（快捷键的键名、条目的功能名、小节标题）。
        ///
        /// 它**比主色暗一档**。主色是给"能点的东西"用的，文字上再用一次整屏就吵了 ——
        /// 而且强调色是撒在正文里的，用量比按钮大得多。取的是恰好还过得了对比度的
        /// 那一档（见 Slate 里的取值说明），再暗就不该用来印正文了。
        /// </summary>
        internal Color TextEmphasis;
        /// <summary>压在亮色填充上的文字（比如主按钮）。</summary>
        internal Color TextOnAccent;

        // ── 边框 ──────────────────────────────────────────────────────────
        /// <summary>发丝描边。装饰用，不承担「必须看得见」的职责，对比度可以很低。</summary>
        internal Color BorderHairline;
        /// <summary>需要被辨识的控件边框（复选框勾选态、输入框聚焦态）。对比度需 ≥ 3:1。</summary>
        internal Color BorderStrong;
        /// <summary>聚焦环。</summary>
        internal Color BorderFocus;

        // ── 操作 ──────────────────────────────────────────────────────────
        internal Color ActionPrimary;
        internal Color ActionPrimaryHover;
        internal Color ActionPrimaryPressed;

        /// <summary>
        /// 第二强调色。这一套里它和主色**是同一个值**。
        ///
        /// 存在的理由只是让"标题/读数"和"按钮/选中"这两类位置各有一个名字，
        /// 将来想在某一类上分开调色时不必再去改控件。黑白这一版刻意只留
        /// 一个彩色——全屏没有彩色，界面才不会花。
        /// </summary>
        internal Color AccentSecondary;

        // ── 选中 ──────────────────────────────────────────────────────────
        internal Color SelectedFill;
        internal Color SelectedHoverFill;

        // ── 反馈 ──────────────────────────────────────────────────────────
        /// <summary>
        /// 危险（删除 / 断开 / 清空）的常态色。
        ///
        /// 黑白主题里它**仍然是灰的** —— 这是它「纯灰阶」的定义，靠
        /// 「更暗 + 边框」和主按钮区分。
        /// </summary>
        internal Color FeedbackDanger;
        internal Color FeedbackDangerHover;
        internal Color FeedbackDangerPressed;
        /// <summary>压在危险色填充上的文字。</summary>
        internal Color TextOnDanger;
        internal Color FeedbackWarning;
        internal Color FeedbackSuccess;

        // ── 品牌渐变（2026-11-06）──────────────────────────────────────────
        /// <summary>
        /// 顶栏 logo（「ADOFAI EDITOR STUDIO」）的左→右三色渐变。
        /// 黑白主题里收敛成三档白 → 浅灰 → 中灰，仍然保留三档是为了让渐变
        /// 那条路在两套主题下走同一段代码。
        /// </summary>
        internal Color[] BrandGradient;

        /// <summary>
        /// 面板标题（预览 / 参数 / 媒体 / 时间轴 …）的颜色。
        /// 黑白主题里是近白。
        /// </summary>
        internal Color HeadingColor;

        // ── 阴影 ──────────────────────────────────────────────────────────
        internal Color Shadow;

        /// <summary>
        /// 黑白 —— **默认主题**（用户 2026-11-06 定的，2026-12-03 成为唯一一套）。
        ///
        /// 纯灰阶，不带任何色相。logo 和面板标题也是灰的。
        /// </summary>
        internal static readonly UiTheme Mono = new UiTheme
        {
            Id = "mono",
            DisplayName = "默认",

            SurfacePage = UiPrimitives.Hex("1c1c1e"),
            SurfacePanel = UiPrimitives.Hex("151515"),
            SurfaceRaised = UiPrimitives.Hex("323234"),
            SurfaceRaisedHover = UiPrimitives.Hex("3A3A40"),
            SurfaceRaisedPressed = new Color(1f, 1f, 1f, 0.04f),
            SurfaceOverlay = UiPrimitives.Hex("131313"),
            SurfaceWell = UiPrimitives.Hex("242428"),
            SurfaceThumb = UiPrimitives.Hex("2A2A2E"),
            SurfaceBand = UiPrimitives.Hex("2C2C2E"),
            SurfaceTopBand = UiPrimitives.Hex("151515"),

            ModuleBorder = UiPrimitives.Hex("2D2D30"),
            PillFill = UiPrimitives.Hex("34343A"),
            PillFillSubtle = UiPrimitives.Hex("26262A"),
            PillSelectedFill = UiPrimitives.Hex("3A3A42"),
            FieldFill = UiPrimitives.Hex("29292C"),
            FieldBorder = UiPrimitives.Hex("3A3A3C"),
            FieldPlaceholder = UiPrimitives.Hex("676768"),
            TextPrimary = UiPrimitives.Hex("F3F3F4"),
            TextSecondary = UiPrimitives.Hex("A5A49B"),
            TextMuted = UiPrimitives.Hex("605F55"),
            TextDisabled = UiPrimitives.Hex("5C5C5C"),
            TextEmphasis = UiPrimitives.Hex("FFFFFF"),
            TextOnAccent = UiPrimitives.Hex("151515"),

            BorderHairline = new Color(1f, 1f, 1f, 0.08f),
            BorderStrong = UiPrimitives.Hex("8A8A8A"),
            BorderFocus = UiPrimitives.Hex("FFFFFF"),

            ActionPrimary = UiPrimitives.Hex("E8E8E8"),
            ActionPrimaryHover = UiPrimitives.Hex("FFFFFF"),
            ActionPrimaryPressed = UiPrimitives.Hex("C4C4C4"),

            AccentSecondary = UiPrimitives.Hex("E8E8E8"),

            SelectedFill = new Color(1f, 1f, 1f, 0.14f),
            SelectedHoverFill = new Color(1f, 1f, 1f, 0.22f),

            FeedbackDanger = UiPrimitives.Hex("A8A8A8"),
            FeedbackDangerHover = UiPrimitives.Hex("C4C4C4"),
            FeedbackDangerPressed = UiPrimitives.Hex("8A8A8A"),
            TextOnDanger = UiPrimitives.Hex("151515"),
            FeedbackWarning = UiPrimitives.Hex("C4C4C4"),
            FeedbackSuccess = UiPrimitives.Hex("FFFFFF"),

            BrandGradient = new[]
            {
                UiPrimitives.Hex("F2F2F2"),
                UiPrimitives.Hex("C4C4C4"),
                UiPrimitives.Hex("8A8A8A")
            },
            HeadingColor = UiPrimitives.Hex("F2F2F2"),

            Shadow = new Color(0f, 0f, 0f, 0f)
        };

        /// <summary>
        /// 按 Id 找主题。只剩一套：认不认识都回落到默认黑。
        /// 保留这个方法是为了不改调用点，也不让旧配置里的 `"studio"` / `"ember"`
        /// 把界面搞成一套不存在的颜色。
        /// </summary>
        internal static UiTheme ById(string id)
        {
            return Mono;
        }

        /// <summary>
        /// 全部可选主题。现在只有一套；保留数组形状，调用点不用改。
        /// </summary>
        internal static readonly UiTheme[] All = { Mono };

        private static UiTheme current;

        /// <summary>当前主题。只剩默认黑白。</summary>
        internal static UiTheme Current
        {
            get { return current ?? (current = Mono); }
        }

        /// <summary>
        /// 切换主题。**调用方必须重建整个工作台** —— 颜色是在建控件那一刻
        /// 读进去的，改 `Current` 不会让已经建好的控件变色。
        /// </summary>
        internal static void Select(UiTheme theme)
        {
            if (theme != null)
            {
                current = theme;
            }
        }
    }
}
