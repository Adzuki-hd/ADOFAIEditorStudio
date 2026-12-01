using UnityEngine;

namespace ADOFAIEditorStudio.Ui
{
    /// <summary>
    /// 一套主题的全部语义取值。控件只读 <see cref="Current"/>，绝不直接引用 UiPrimitives。
    ///
    /// 加一套新主题 = 再写一个 UiTheme 实例 + 调一次 <see cref="Select"/>，
    /// **控件代码一行都不用改**。这是整个 token 分层存在的唯一理由。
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
        /// 将来想在某一类上分开调色时不必再去改控件。雾蓝这一版刻意只留
        /// 一个彩色——全屏只有一种蓝，界面才不会花。
        /// </summary>
        internal Color AccentSecondary;

        // ── 选中 ──────────────────────────────────────────────────────────
        internal Color SelectedFill;
        internal Color SelectedHoverFill;

        // ── 反馈 ──────────────────────────────────────────────────────────
        /// <summary>
        /// 危险（删除 / 断开 / 清空）的常态色。
        ///
        /// 它**必须和主色区分开**。2026-11-26 之前 Dijkstra 这套里
        /// `FeedbackDanger` 与 `ActionPrimary` 都是 `E8E8E8`，
        /// 删除按钮和确认按钮长得一模一样 —— 那次改成了真正的红。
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
        /// 用户给的：E60013 → BF442E → 78141B，朱红到暗红。
        /// </summary>
        internal Color[] BrandGradient;

        /// <summary>
        /// 面板标题（预览 / 参数 / 媒体 / 时间轴 …）的颜色。
        /// 用户指定纯色 FB1F07（2026-11-06）。原来是双色渐变，改回单色。
        /// </summary>
        internal Color HeadingColor;

        // ── 阴影 ──────────────────────────────────────────────────────────
        internal Color Shadow;

        /// <summary>完全透明。用于「这一层不再自己画底色」的表面。</summary>
        private static readonly Color Transparent = new Color(0f, 0f, 0f, 0f);

        /// <summary>
        /// 黑白 —— **默认主题**（用户 2026-11-06 定的）。
        ///
        /// 就是加暖色之前那一版：纯灰阶，不带任何色相。
        ///
        /// **logo 和面板标题也必须是灰的**：它们是两套主题差别最明显的地方，
        /// 留着红色的话"切到黑白"就只换了个底，看着像没生效。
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

            // 加暖色之前那一版：正文近白、标题也近白。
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

            // 黑白主题里危险色**仍然是灰的** —— 这是它「纯灰阶」的定义。
            // 靠「更暗 + 边框」和主按钮区分，见 UiButtonSkin 的 Danger 变体。
            FeedbackDanger = UiPrimitives.Hex("A8A8A8"),
            FeedbackDangerHover = UiPrimitives.Hex("C4C4C4"),
            FeedbackDangerPressed = UiPrimitives.Hex("8A8A8A"),
            TextOnDanger = UiPrimitives.Hex("151515"),
            FeedbackWarning = UiPrimitives.Hex("C4C4C4"),
            FeedbackSuccess = UiPrimitives.Hex("FFFFFF"),

            // 品牌渐变收敛成灰阶：三档白 → 浅灰 → 中灰。
            // 仍然保留**三档**而不是合并成纯白，是为了让渐变那条路
            // 在两套主题下走同一段代码，不用为黑白再分支。
            BrandGradient = new[]
            {
                UiPrimitives.Hex("F2F2F2"),
                UiPrimitives.Hex("C4C4C4"),
                UiPrimitives.Hex("8A8A8A")
            },
            HeadingColor = UiPrimitives.Hex("F2F2F2"),

            Shadow = Transparent
        };

        /// <summary>
        /// 录音室 —— 暗紫底 + 橙强调（2026-11-26 从配色库里挑的第 5 套）。
        ///
        /// 底子取 DAW（音乐工作站）那一族的暗紫，强调色取橙 —— 橙是
        /// ADOFAI 谱面里最常出现的色，放在 UI 上不和画面抢。
        ///
        /// **这一套是「表面可见」的**：`SurfaceRaised` 有实体色（不是透明），
        /// 次要按钮因此能看出是个按钮。Mono/Ember 那两套继续保持透明底，
        /// 那是它们原本的设计。
        /// </summary>
        internal static readonly UiTheme Studio = new UiTheme
        {
            Id = "studio",
            DisplayName = "录音室",

            SurfacePage = UiPrimitives.Hex("1c1c1e"),
            SurfacePanel = UiPrimitives.Hex("1B1B30"),
            SurfaceRaised = UiPrimitives.Hex("27273B"),
            SurfaceRaisedHover = UiPrimitives.Hex("33334C"),
            SurfaceRaisedPressed = UiPrimitives.Hex("1E1E30"),
            SurfaceOverlay = UiPrimitives.Hex("131326"),
            SurfaceWell = UiPrimitives.Hex("0B0B1B"),
            SurfaceThumb = UiPrimitives.Hex("27273B"),
            SurfaceBand = UiPrimitives.Hex("1B1B30"),
            SurfaceTopBand = UiPrimitives.Hex("1B1B30"),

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
            TextDisabled = UiPrimitives.Hex("64748B"),
            TextEmphasis = UiPrimitives.Hex("FFFFFF"),
            TextOnAccent = UiPrimitives.Hex("0F0F23"),

            BorderHairline = UiPrimitives.Hex("312E81"),
            BorderStrong = UiPrimitives.Hex("4338CA"),
            BorderFocus = UiPrimitives.Hex("F97316"),

            ActionPrimary = UiPrimitives.Hex("F97316"),
            ActionPrimaryHover = UiPrimitives.Hex("EA580C"),
            ActionPrimaryPressed = UiPrimitives.Hex("C2410C"),

            AccentSecondary = UiPrimitives.Hex("F97316"),

            SelectedFill = UiPrimitives.Hex("2D2D4A"),
            SelectedHoverFill = UiPrimitives.Hex("3A3A5C"),

            FeedbackDanger = UiPrimitives.Hex("EF4444"),
            FeedbackDangerHover = UiPrimitives.Hex("DC2626"),
            FeedbackDangerPressed = UiPrimitives.Hex("B91C1C"),
            TextOnDanger = UiPrimitives.Hex("FFFFFF"),
            FeedbackWarning = UiPrimitives.Hex("F59E0B"),
            FeedbackSuccess = UiPrimitives.Hex("22C55E"),

            BrandGradient = new[]
            {
                UiPrimitives.Hex("F97316"),
                UiPrimitives.Hex("EA580C"),
                UiPrimitives.Hex("9A3412")
            },
            HeadingColor = UiPrimitives.Hex("F97316"),

            Shadow = new Color(0f, 0f, 0f, 0.45f)
        };

        /// <summary>
        /// 暖色 —— 2026-11-06 那一套：橙红正文、红色标题、朱红 logo 渐变。
        /// 用户在设置里手动切过来才用；默认是 <see cref="Mono"/>。
        /// </summary>
        internal static readonly UiTheme Ember = new UiTheme
        {
            Id = "ember",
            DisplayName = "烈炎",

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

            // 危险色保留一点暖红 —— 这一套本来就是暖色主题，红不算破格。
            FeedbackDanger = UiPrimitives.Hex("D9534F"),
            FeedbackDangerHover = UiPrimitives.Hex("E86B67"),
            FeedbackDangerPressed = UiPrimitives.Hex("B03A36"),
            TextOnDanger = UiPrimitives.Hex("FFFFFF"),
            FeedbackWarning = UiPrimitives.Hex("C4C4C4"),
            FeedbackSuccess = UiPrimitives.Hex("FFFFFF"),

            BrandGradient = new[]
            {
                UiPrimitives.Hex("E60013"),
                UiPrimitives.Hex("BF442E"),
                UiPrimitives.Hex("78141B")
            },
            HeadingColor = UiPrimitives.Hex("FB1F07"),

            Shadow = Transparent
        };

        /// <summary>按 Id 找主题；找不到返回 null（调用方负责回落到默认）。</summary>
        internal static UiTheme ById(string id)
        {
            if (string.Equals(id, Mono.Id, System.StringComparison.OrdinalIgnoreCase))
            {
                return Mono;
            }
            if (string.Equals(id, Ember.Id, System.StringComparison.OrdinalIgnoreCase))
            {
                return Ember;
            }
            if (string.Equals(id, Studio.Id, System.StringComparison.OrdinalIgnoreCase))
            {
                return Studio;
            }
            return null;
        }

        /// <summary>
        /// 全部可选主题，顺序即设置里下拉的显示顺序。
        ///
        /// 加一套新主题 = 在 <see cref="All"/> 里加一项，两处下拉
        /// （uGUI 设置页与 UITK 设置窗）都从这份表取 —— 不各自写一份数组，
        /// 否则加第三套时必有一处漏掉。
        /// </summary>
        internal static readonly UiTheme[] All = { Mono, Studio, Ember };

        private static UiTheme current;

        /// <summary>当前主题。**默认录音室**（用户 2026-11-26 挑的第 5 套）。</summary>
        internal static UiTheme Current
        {
            get { return current ?? (current = Studio); }
        }

        /// <summary>
        /// 切换主题。**调用方必须重建整个工作台** —— 颜色是在建控件那一刻
        /// 读进去的，改 `Current` 不会让已经建好的控件变色。
        /// 见 `EditorStudioOverlay.RebuildWorkbench()`。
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
