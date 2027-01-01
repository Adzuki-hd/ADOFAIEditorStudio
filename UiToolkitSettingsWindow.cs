using System;
using System.Collections.Generic;
using System.IO;
using ADOFAIEditorStudio.Ai;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 设置窗口的 UI Toolkit 版 —— 迁移的第一个面板。
    ///
    /// 选它开刀的理由：内容最少、和游戏状态零耦合（只读写 `Main.Settings`
    /// 和几个 `UiTheme`），迁完之后能和旧的 uGUI 版并存做 A/B 对比。
    ///
    /// **写法上是一个示范**：所有位置都由 flex 分摊，代码里没有一处坐标。
    /// 对照旧版 `BuildSettingsWindow`（手算每一行的 y：0、44、88、134、238…）。
    /// </summary>
    internal static class UiToolkitSettingsWindow
    {
        private static VisualElement layer;
        private static VisualElement card;
        private static bool open;
        /// <summary>
        /// 打开这个窗口的工作台。
        ///
        /// **只为一件事存在：改完时间轴配色要立刻重算块颜色。**
        /// 颜色是 `TimelineItem` 上的快照（不是每帧现算），设置改完必须
        /// 让时间轴重建一遍 item 表，否则用户改完得等下一次数据变化才看见效果。
        /// </summary>
        private static EditorStudioOverlay hostOverlay;

        /// <summary>
        /// 页签标题。**AI 模块关掉时这一页整个不列出来**，页签也就没有入口。
        ///
        /// 2026-12-03：开发者页关闭 —— 探针入口不再给用户，排查时由代码里直接开。
        /// </summary>
        private static string[] PageTitles
        {
            get
            {
                // 「事件配色」紧跟常规设置：一个是天天改的手感，一个是天天看的颜色。
                return Main.AiModuleEnabled
                    ? new[] { "常规设置", "事件配色", "偏好", "AI" }
                    : new[] { "常规设置", "事件配色", "偏好" };
            }
        }
        private static ScrollView scroll;
        /// <summary>每帧推一次的手动滚轮（滚轮事件进不了 UITK，见 MakeManualWheel）。</summary>
        private static Action scrollWheel;
        private static VisualElement page;
        private static VisualElement pageGeneral;
        private static VisualElement pagePalette;
        private static VisualElement pagePrefs;
        private static VisualElement pageAi;
        private static Label pageTitle;
        private static Label ballSkinName;
        private static Label ballSkinFeedback;
        private static Label ballSkinRestore;
        private static int pageIndex;
        private static readonly System.Collections.Generic.List<VisualElement> navFills =
            new System.Collections.Generic.List<VisualElement>();
        private static readonly System.Collections.Generic.List<Label> navLabels =
            new System.Collections.Generic.List<Label>();

        internal static bool IsOpen
        {
            get { return open; }
        }

        /// <summary>打开。宿主建不起来时返回 false，调用方回退到旧的 uGUI 窗口。</summary>
        internal static bool TryOpen(EditorStudioOverlay overlay)
        {
            if (open)
            {
                return true;
            }

            VisualElement host = UiToolkitHost.EnsureWindowLayer();
            if (host == null)
            {
                return false;
            }
            hostOverlay = overlay;

            try
            {
                if (layer == null)
                {
                    Build(host);
                }
                layer.style.display = DisplayStyle.Flex;
                layer.BringToFront();
                open = true;
                // 挡住底下的 uGUI，否则点在空白处会穿透。
                UiToolkitHost.SetBlocksNativeInput(true);
                UiToolkitHost.Log("设置窗口已打开");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建设置窗口失败：" + exception);
                return false;
            }
        }

        /// <summary>
        /// 每帧推一次手动滚轮。
        ///
        /// **滚轮事件进不了 UI Toolkit**（取证过，见 `UiToolkitHost.MakeManualWheel`），
        /// 所以窗口开着时得由工作台每帧喂一次。窗口关着时那句 `IsOpen` 早退，
        /// 顺手把「关着还在读鼠标」也挡掉。
        /// </summary>
        internal static void Tick()
        {
            // 模型列表是后台线程抓的，这里负责落地 ——
            // **排在早退之前**：窗没开的时候抓到的结果也要收掉，
            // 不然下次打开还挂着上一轮的超时状态。
            TickModelFetch();

            if (!open || scrollWheel == null)
            {
                return;
            }
            scrollWheel();
        }

        internal static void Close()
        {
            // 调色盘是挂在**共用的窗口层**上的独立浮层，不随设置窗口一起隐藏。
            // 不先收掉它，用户关掉设置窗口后盘面还飘在那儿，而且它占着自己的
            // 输入屏蔽 owner（"settings-palette"），会一直挡着 uGUI 射线。
            if (palettePopup != null)
            {
                palettePopup.Close();
            }

            if (layer != null)
            {
                layer.style.display = DisplayStyle.None;
            }
            open = false;
            UiToolkitHost.SetBlocksNativeInput(false);
        }

        /// <summary>
        /// 宿主被拆掉时把静态引用一起清掉。
        ///
        /// **不清的话下次重建会 `layer != null` 早退**，于是新建的窗口层里
        /// 什么都没有，设置窗口永远打不开（宿主和这里的静态字段是两条命）。
        /// </summary>
        internal static void Shutdown()
        {
            layer = null;
            card = null;
            page = null;
            pageGeneral = null;
            pagePalette = null;
            pagePrefs = null;
            pageAi = null;
            pageTitle = null;
            ballSkinName = null;
            ballSkinFeedback = null;
            ballSkinRestore = null;
            paletteRows = null;
            paletteList = null;
            paletteTypes = null;
            // 盘面是独立浮层，宿主要拆了必须一起收（它还占着输入屏蔽）。
            if (palettePopup != null)
            {
                palettePopup.Close();
                palettePopup = null;
            }
            scroll = null;
            scrollWheel = null;
            open = false;
            hostOverlay = null;
        }

        private static void Build(VisualElement host)
        {
            // ── 遮罩层：全屏，吃点击 ──────────────────────────────
            layer = new VisualElement { name = "SettingsOverlay" };
            layer.style.position = Position.Absolute;
            layer.style.left = 0f;
            layer.style.right = 0f;
            layer.style.top = 0f;
            layer.style.bottom = 0f;
            layer.style.backgroundColor = new Color(0f, 0f, 0f, 0.55f);
            layer.style.alignItems = Align.Center;
            layer.style.justifyContent = Justify.Center;
            // 点遮罩空白处关窗口 —— 和旧版一致。
            layer.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.target == layer)
                {
                    Close();
                }
            });
            host.Add(layer);

            // ── 卡片 ──────────────────────────────────────────────
            card = new VisualElement { name = "SettingsCard" };
            card.style.width = 1040f;
            card.style.height = 700f;
            // 设置窗是整块大窗口，盖住整个工作台 —— 实底。
            card.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            Color border = UiTheme.Current.BorderHairline;
            // 纵向：标题行 / 分隔线 / 正文（横向两列）
            card.style.flexDirection = FlexDirection.Column;
            layer.Add(card);

            BuildHeader();
            BuildDivider(card);
            BuildBody();
        }

        private static void BuildHeader()
        {
            VisualElement header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.height = 56f;
            header.style.paddingLeft = 28f;
            header.style.paddingRight = 20f;
            header.style.flexShrink = 0f;
            card.Add(header);

            Label title = new Label("设置");
            title.style.fontSize = 20f;
            title.style.color = UiTheme.Current.HeadingColor;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.flexGrow = 1f;
            header.Add(title);

            // 关闭按钮：不做成默认 Button（那要主题样式），自己搭一个。
            Label close = new Label("×");
            close.style.fontSize = 20f;
            close.style.color = UiTheme.Current.TextMuted;
            close.style.width = 32f;
            close.style.height = 32f;
            close.style.unityTextAlign = TextAnchor.MiddleCenter;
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
            close.RegisterCallback<MouseDownEvent>(delegate { Close(); });
            header.Add(close);
        }

        private static void BuildDivider(VisualElement parent)
        {
            // 装饰清零：分隔线已移除。
        }

        private static void BuildBody()
        {
            VisualElement body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1f;
            // 左右两列都撑满高度，滚动留给右列自己。
            body.style.minHeight = 0f;
            card.Add(body);

            // ── 左列：页签 ────────────────────────────────────────
            VisualElement nav = new VisualElement();
            nav.style.width = 200f;
            nav.style.flexShrink = 0f;
            nav.style.paddingLeft = 16f;
            nav.style.paddingRight = 16f;
            nav.style.paddingTop = 16f;
            nav.style.paddingBottom = 16f;
            body.Add(nav);

            VisualElement navWell = new VisualElement();
            navWell.style.flexGrow = 1f;
            // 左列导航是卡片里的一块凹槽，比卡片暗一档。
            navWell.style.backgroundColor = UiTheme.Current.SurfaceWell;
            navWell.style.paddingTop = 8f;
            navWell.style.paddingBottom = 8f;
            navWell.style.paddingLeft = 8f;
            navWell.style.paddingRight = 8f;
            nav.Add(navWell);

            navLabels.Clear();
            navFills.Clear();
            for (int i = 0; i < PageTitles.Length; i++)
            {
                BuildNavItem(navWell, PageTitles[i], i);
            }

            BuildDividerVertical(body);

            // ── 右列：正文（可滚动）────────────────────────────
            VisualElement content = new VisualElement();
            content.style.flexGrow = 1f;
            content.style.minWidth = 0f;
            body.Add(content);

            scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1f;
            scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            // 没有主题时视口不裁剪 —— 内容会长到卡片外面去。
            UiToolkitHost.MakeClipping(scroll);
            scrollWheel = UiToolkitHost.MakeManualWheel(scroll, UiToolkitHost.ManualWheelStep);
            content.Add(scroll);

            page = new VisualElement();
            // **滚动内容钉死宽度。** 不钉的话长文本会把内容撑宽，
            // 表现出来就是横向溢出（AI 窗那边已经踩过）。
            page.style.width = Length.Percent(100f);
            page.style.paddingLeft = 28f;
            page.style.paddingRight = 28f;
            page.style.paddingTop = 20f;
            page.style.paddingBottom = 20f;
            scroll.Add(page);

            pageTitle = new Label(string.Empty);
            pageTitle.style.fontSize = 17f;
            pageTitle.style.color = UiTheme.Current.TextPrimary;
            pageTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            pageTitle.style.marginBottom = 16f;
            page.Add(pageTitle);

            // 各页的内容一次建好，切页只换显示 —— **切页不重建**，
            // 这样来回点不会丢焦点、不会重新拉数据。
            // **顺序必须和 PageTitles 一致**，见 Pages()。
            pageGeneral = new VisualElement();
            pagePalette = new VisualElement();
            pagePrefs = new VisualElement();
            // 开发者页已关闭（2026-12-03）：内容不再建，页签也不列。
            page.Add(pageGeneral);
            page.Add(pagePalette);
            page.Add(pagePrefs);

            BuildGeneralPage(pageGeneral);
            BuildPalettePage(pagePalette);
            BuildPrefsPage(pagePrefs);
            if (Main.AiModuleEnabled)
            {
                pageAi = new VisualElement();
                page.Add(pageAi);
                BuildAiPage(pageAi);
            }
            else
            {
                pageAi = null;
            }

            SelectPage(0);
        }

        /// <summary>「常规设置」页：三行会天天改的。</summary>
        private static void BuildGeneralPage(VisualElement page)
        {
            // ── 常规设置 ──────────────────────────────────────────
            // 时间轴配色的三项（类型上色 / 块透明度 / 覆盖颜色）2026-12-08 全搬走了：
            // 逐类型挑颜色、块透明度都在「事件配色」页，
            // 「类型上色」开关本身删掉（用户原话「没什么用，多此一举」）。
            //
            // 「时间轴排版：固定 / 自由」已删除（2026-12-06）。
            //
            // 它唯一的作用是"切换后要不要重排"，而缩放触发的重排已经被删掉，
            // 排版现在只由「打开谱面」和「工程 → 重置时间轴排版」决定 ——
            // 这个开关切了也没有任何可见效果。

            // 2026-12-03：只剩「录音室」一套主题，主题设置在用户要求下移除。

            AddChoiceRow(page, "滚轮灵敏度",
                "拖动装饰物时滚轮每一格的步子。1× 是原手感。",
                EditorStudioOverlay.DecorationSensitivityLabels,
                delegate
                {
                    float value = Main.Settings == null
                        ? 1f : Main.Settings.DecorationScrollSensitivity;
                    float[] values = EditorStudioOverlay.DecorationSensitivityValues;
                    int best = 0;
                    for (int i = 1; i < values.Length; i++)
                    {
                        if (Mathf.Abs(values[i] - value) < Mathf.Abs(values[best] - value))
                        {
                            best = i;
                        }
                    }
                    return best;
                },
                delegate (int index)
                {
                    if (Main.Settings == null)
                    {
                        return;
                    }
                    float[] values = EditorStudioOverlay.DecorationSensitivityValues;
                    Main.Settings.DecorationScrollSensitivity =
                        values[Mathf.Clamp(index, 0, values.Length - 1)];
                    Main.SaveSettings();
                });
        }

        /// <summary>
        /// 时间轴配色改完立刻生效。
        ///
        /// 颜色存在 `TimelineItem` 上而不是每帧算，所以走的是"重建 item 表"
        /// 那条路（`RefreshDataNow`）。窗口关着时 `hostOverlay` 可能是空的，
        /// 那种情况下什么都不做 —— 下次打开谱面自然会用新配色。
        /// </summary>
        private static void RefreshTimelinePalette()
        {
            if (hostOverlay == null)
            {
                return;
            }
            EditorTimelineView timeline = hostOverlay.TimelineView;
            if (timeline == null)
            {
                return;
            }
            timeline.RefreshDataNow();
        }

        // ------------------------------------------------------------ 事件配色页

        /// <summary>配色页一行。</summary>
        private sealed class PaletteRow
        {
            internal int Type;
            internal int Lane;
            internal string Key;
            internal string Name;
            internal VisualElement Root;
            internal VisualElement Swatch;
        }

        private static VisualElement paletteList;
        private static System.Collections.Generic.List<EditorTimelineView.TimelinePaletteTypeInfo> paletteTypes;
        private static List<PaletteRow> paletteRows;
        private static string paletteFilter = string.Empty;

        /// <summary>
        /// 「事件配色」页：逐类型挑颜色 + 块透明度。
        ///
        /// 列表口径来自 `EditorTimelineView.BuildPaletteTypeList()`（时间轴上
        /// 真会出现的类型），顺序由那边写死的 `PaletteOrder` 决定 —— 常用的在上，
        /// 翻到下面才见得到 FreeRoam 这种。这里不再按任何统计量重排。
        /// </summary>
        private static void BuildPalettePage(VisualElement page)
        {
            Label intro = new Label(
                "点色块挑颜色，改完松手立刻生效。挑什么颜色，时间轴上的块就是什么颜色；"
                + "想退回自动配色，点调色盘底部的「重置」。");
            intro.style.fontSize = 13f;
            intro.style.color = UiTheme.Current.TextMuted;
            intro.style.whiteSpace = WhiteSpace.Normal;
            intro.style.marginBottom = 14f;
            page.Add(intro);

            // ── 搜索框 ──────────────────────────────────────────
            TextField search = new TextField();
            search.style.marginBottom = 10f;
            UiToolkitHost.StyleTextField(search);
            try
            {
                search.textEdition.placeholder = "搜索事件名或类型号";
                search.textEdition.hidePlaceholderOnFocus = true;
            }
            catch (Exception)
            {
                // 占位文字打不上不影响功能。
            }
            search.RegisterCallback<ChangeEvent<string>>(delegate (ChangeEvent<string> evt)
            {
                paletteFilter = evt.newValue == null ? string.Empty : evt.newValue.Trim();
                ApplyPaletteFilter();
            });
            page.Add(search);

            AddChoiceRow(page, "块透明度",
                "事件块填充的不透明度。调低能看见块后面的竖线，调高颜色更实。"
                + "（不活动的事件块另外压到 45%。）",
                EditorStudioOverlay.TimelineOpacityLabels,
                delegate
                {
                    float value = Main.Settings == null
                        ? TimelineEventPalette.DefaultBlockAlpha
                        : Main.Settings.TimelineBlockOpacity;
                    float[] values = EditorStudioOverlay.TimelineOpacityValues;
                    int best = 0;
                    for (int i = 1; i < values.Length; i++)
                    {
                        if (Mathf.Abs(values[i] - value) < Mathf.Abs(values[best] - value))
                        {
                            best = i;
                        }
                    }
                    return best;
                },
                delegate (int index)
                {
                    if (Main.Settings == null)
                    {
                        return;
                    }
                    float[] values = EditorStudioOverlay.TimelineOpacityValues;
                    Main.Settings.TimelineBlockOpacity =
                        values[Mathf.Clamp(index, 0, values.Length - 1)];
                    Main.SaveSettings();
                    RefreshTimelinePalette();
                });

            BuildPaletteList(page);

            // ── 底部按钮 ────────────────────────────────────────
            VisualElement footer = new VisualElement();
            footer.style.flexDirection = FlexDirection.Row;
            footer.style.marginTop = 16f;
            footer.style.marginBottom = 8f;
            page.Add(footer);

            footer.Add(MakePaletteButton("恢复默认配色", delegate
            {
                if (Main.Settings == null)
                {
                    return;
                }
                Main.Settings.TimelineEventColorOverrides = string.Empty;
                Main.SaveSettings();
                ReloadPaletteOverrides();
                RefreshAllSwatches();
                RefreshTimelinePalette();
            }));
        }

        /// <summary>
        /// 建列表：一行一个类型。**行只在第一次建，之后重排 / 过滤只动顺序与可见性**
        /// —— 每帧重建几百个 VisualElement 是没意义的开销。
        /// </summary>
        private static void BuildPaletteList(VisualElement page)
        {
            paletteList = new VisualElement();
            page.Add(paletteList);

            paletteTypes = EditorTimelineView.BuildPaletteTypeList();
            paletteRows = new List<PaletteRow>();
            ReloadPaletteOverrides();

            // 挂的顺序就是 paletteTypes 的顺序（常用在前），之后不再动 ——
            // 搜索只改可见性，不重排。
            for (int i = 0; i < paletteTypes.Count; i++)
            {
                EditorTimelineView.TimelinePaletteTypeInfo info = paletteTypes[i];
                PaletteRow row = BuildPaletteRow(info);
                paletteRows.Add(row);
                paletteList.Add(row.Root);
            }
        }

        private static PaletteRow BuildPaletteRow(EditorTimelineView.TimelinePaletteTypeInfo info)
        {
            PaletteRow row = new PaletteRow();
            row.Type = info.Type;
            row.Lane = info.Lane;
            row.Key = info.Key;
            row.Name = info.Name;

            VisualElement root = new VisualElement();
            root.style.flexDirection = FlexDirection.Row;
            root.style.alignItems = Align.Center;
            root.style.paddingTop = 5f;
            root.style.paddingBottom = 5f;
            row.Root = root;

            VisualElement swatch = new VisualElement();
            swatch.style.width = 26f;
            swatch.style.height = 18f;
            swatch.style.flexShrink = 0f;
            swatch.style.marginRight = 12f;
            Round(swatch, 4f);
            row.Swatch = swatch;
            root.Add(swatch);

            Label name = new Label(info.Name);
            name.style.fontSize = 14f;
            name.style.color = UiTheme.Current.TextPrimary;
            name.style.minWidth = 150f;
            name.style.flexShrink = 0f;
            name.pickingMode = PickingMode.Ignore;
            root.Add(name);

            Label key = new Label("#" + info.Type + " · " + info.Key);
            key.style.fontSize = 12f;
            key.style.color = UiTheme.Current.TextMuted;
            key.style.flexGrow = 1f;
            key.pickingMode = PickingMode.Ignore;
            root.Add(key);

            swatch.RegisterCallback<MouseDownEvent>(delegate
            {
                OpenPalettePopup(row);
            });

            RefreshSwatch(row);
            return row;
        }

        /// <summary>当前生效的覆盖表（改设置后要重新解析，别捧着旧对象）。</summary>
        private static TimelinePaletteOverrides ReloadPaletteOverrides()
        {
            return TimelinePaletteOverrides.Parse(
                Main.Settings == null ? null : Main.Settings.TimelineEventColorOverrides);
        }

        /// <summary>当前块不透明度（给色块预览用，和画布同一口径）。</summary>
        private static float PaletteAlpha()
        {
            if (Main.Settings == null)
            {
                return TimelineEventPalette.DefaultBlockAlpha;
            }
            float value = Main.Settings.TimelineBlockOpacity;
            if (float.IsNaN(value) || value < 0.25f)
            {
                return TimelineEventPalette.DefaultBlockAlpha;
            }
            return value > 1f ? 1f : value;
        }

        /// <summary>
        /// 一行的真实块色。**必须和画布上那个色一模一样** —— 用户报过「设置页
        /// 挑的颜色像没生效」，根因就是页面上给的是原始色、画布给的是压过亮度
        /// 线的色。所以这里直接调画布同一个函数。
        /// </summary>
        private static Color PaletteRowColor(PaletteRow row)
        {
            TimelinePaletteOverrides overrides = ReloadPaletteOverrides();
            TimelinePaletteColor tint = TimelineEventPalette.BlockColor(
                row.Type, row.Lane, true, PaletteAlpha(), overrides);
            return new Color(tint.R, tint.G, tint.B, 1f);
        }

        private static void RefreshSwatch(PaletteRow row)
        {
            if (row == null || row.Swatch == null)
            {
                return;
            }
            // 色块本身画不透明色：半透明的方块在设置页里读不出色相。
            row.Swatch.style.backgroundColor = PaletteRowColor(row);
        }

        private static void RefreshAllSwatches()
        {
            if (paletteRows == null)
            {
                return;
            }
            for (int i = 0; i < paletteRows.Count; i++)
            {
                RefreshSwatch(paletteRows[i]);
            }
        }

        /// <summary>搜索过滤：按显示名或类型名/号包含即显示。</summary>
        private static void ApplyPaletteFilter()
        {
            if (paletteRows == null)
            {
                return;
            }
            string filter = paletteFilter == null ? string.Empty : paletteFilter;
            for (int i = 0; i < paletteRows.Count; i++)
            {
                PaletteRow row = paletteRows[i];
                bool match = filter.Length == 0
                    || row.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                    || row.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                    || row.Type.ToString().IndexOf(filter, StringComparison.Ordinal) >= 0;
                row.Root.style.display = match ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        /// <summary>点色块：开调色盘，挑颜色。</summary>
        private static void OpenPalettePopup(PaletteRow row)
        {
            if (row == null)
            {
                return;
            }
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null || row.Swatch == null)
            {
                return;
            }

            if (palettePopup == null)
            {
                palettePopup = new UiToolkitColorPopup();
            }

            Rect layerRect = layer.worldBound;
            Rect anchorRect = row.Swatch.worldBound;
            float left = Mathf.Clamp(anchorRect.xMin - layerRect.xMin, 0f,
                Mathf.Max(0f, layerRect.width - UiToolkitColorPopup.BodyWidth));
            float spaceBelow = layerRect.yMax - anchorRect.yMax - 4f;
            float spaceAbove = anchorRect.yMin - layerRect.yMin - 4f;
            float top = spaceBelow >= UiToolkitColorPopup.BodyHeight || spaceBelow >= spaceAbove
                ? anchorRect.yMax - layerRect.yMin + 4f
                : anchorRect.yMin - layerRect.yMin - 4f - UiToolkitColorPopup.BodyHeight;

            /// 初值：以「加工后的真实色」开盘（Q8 拍板），不是原始色相。
            Color initial = PaletteRowColor(row);

            palettePopup.Open(layer, left, top, initial,
                delegate (Color preview)
                {
                    // 拖动途中只改色块，不写盘、不重建时间轴。
                    //
                    // **预览显示的就是松手后落地的色**：提交端现在存整色
                    // （色相+饱和+明度），不再有「灰阶被丢掉」「重新压回亮度线」
                    // 这两道加工，所以这里直接照实画 —— 拖动时不回退、松手不弹跳。
                    if (row.Swatch == null)
                    {
                        return;
                    }

                    row.Swatch.style.backgroundColor = preview;
                },
                delegate (Color picked)
                {
                    ApplyPaletteHue(row, picked);
                },
                delegate { },
                PaletteInputOwner,
                delegate
                {
                    ApplyPaletteReset(row);
                });
        }

        /// <summary>调色盘的输入屏蔽 owner，和设置窗口的 "default" 分开记账。</summary>
        private const string PaletteInputOwner = "settings-palette";

        private static UiToolkitColorPopup palettePopup;

        /// <summary>
        /// 松手才走这里：**把整色写进覆盖表**（色相 + 饱和 + 明度）。
        ///
        /// 2026-12-08 改口径。旧实现只存色相、把 S/V 丢掉，理由是「所有块都得
        /// 落在同一条亮度线上」。用户报「松手后有回弹，颜色改不了」——拖 SatVal
        /// 方块本来就只改 S/V，丢掉之后落地值与原值完全一样，松手必然弹回；
        /// 拖色条也会被重新解到 0.32 亮度线，看着几乎没变。
        ///
        /// 现在的口径：**作者挑什么色，块就是什么色。**亮度线只约束没有覆盖的
        /// 类型（默认配色），以及旧的「只写色相」行 —— 那是向后兼容。
        /// 灰阶也是合法选择（saturation 可以是 0），不再有任何静默丢弃。
        /// </summary>
        private static void ApplyPaletteHue(PaletteRow row, Color picked)
        {
            if (Main.Settings == null || row == null)
            {
                return;
            }

            float hue, saturation, value;
            Color.RGBToHSV(picked, out hue, out saturation, out value);

            TimelinePaletteOverrides overrides = ReloadPaletteOverrides();
            if (overrides == null)
            {
                overrides = TimelinePaletteOverrides.Parse(string.Empty);
            }

            overrides.Set(row.Type, hue, saturation, value);

            Main.Settings.TimelineEventColorOverrides = overrides.Serialize();
            Main.SaveSettings();
            RefreshSwatch(row);
            RefreshTimelinePalette();
        }

        /// <summary>
        /// 盘面上「恢复默认」：**只撤掉这一个类型的覆盖**。
        ///
        /// 设置页底部那个「恢复默认配色」是整表清空 —— 作者通常只嫌弃其中一个类型的
        /// 颜色，把其它十几个调整一起删掉是不可接受的。所以这个按钮按类型号删一条。
        /// </summary>
        private static void ApplyPaletteReset(PaletteRow row)
        {
            if (Main.Settings == null || row == null)
            {
                return;
            }

            TimelinePaletteOverrides overrides = ReloadPaletteOverrides();
            if (overrides == null)
            {
                return;
            }

            if (!overrides.Remove(row.Type))
            {
                // 本来就没覆盖，等于已经是默认色 —— 不用写盘，也不用重建时间轴。
                RefreshSwatch(row);
                return;
            }

            Main.Settings.TimelineEventColorOverrides = overrides.Serialize();
            Main.SaveSettings();
            RefreshSwatch(row);
            RefreshTimelinePalette();
        }

        /// <summary>设置页里那种胶囊按钮（项目里没有现成辅助，各处都是手搭的）。</summary>
        private static Label MakePaletteButton(string text, Action onClick)
        {
            Label button = new Label(text);
            button.style.fontSize = 13f;
            button.style.color = UiTheme.Current.TextPrimary;
            button.style.backgroundColor = UiTheme.Current.PillFill;
            button.style.paddingLeft = 16f;
            button.style.paddingRight = 16f;
            button.style.paddingTop = 7f;
            button.style.paddingBottom = 7f;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            Round(button, 6f);
            button.RegisterCallback<MouseDownEvent>(delegate
            {
                button.style.backgroundColor = UiTheme.Current.PillFillSubtle;
            });
            button.RegisterCallback<MouseUpEvent>(delegate
            {
                button.style.backgroundColor = UiTheme.Current.PillFill;
            });
            button.RegisterCallback<MouseLeaveEvent>(delegate
            {
                button.style.backgroundColor = UiTheme.Current.PillFill;
            });
            button.RegisterCallback<ClickEvent>(delegate
            {
                onClick();
            });
            return button;
        }

        private static void Round(VisualElement element, float radius)
        {
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }
        /// <summary>「偏好」页。</summary>
        private static void BuildPrefsPage(VisualElement page)
        {
            // actions 的书写顺序属于谱面语义，时间轴行号只决定显示位置。
            // 已移除旧的「自动重排 actions 顺序」开关，避免任何排版操作改动事件先后。

            // ── 悬浮球图片 ──────────────────────────────────────────
            // 入口球本身归 AesOpenButton 管；这里只负责选图、校验并持久化路径。
            // 选完立刻通知那颗球重建贴图，不需要重开工作台或重启游戏。
            VisualElement card = new VisualElement();
            card.name = "BallSkinCard";
            card.style.backgroundColor = UiTheme.Current.SurfaceWell;
            card.style.borderTopColor = UiTheme.Current.ModuleBorder;
            card.style.borderBottomColor = UiTheme.Current.ModuleBorder;
            card.style.borderLeftColor = UiTheme.Current.ModuleBorder;
            card.style.borderRightColor = UiTheme.Current.ModuleBorder;
            card.style.borderTopWidth = 1f;
            card.style.borderBottomWidth = 1f;
            card.style.borderLeftWidth = 1f;
            card.style.borderRightWidth = 1f;
            Round(card, 10f);
            card.style.paddingLeft = 18f;
            card.style.paddingRight = 18f;
            card.style.paddingTop = 16f;
            card.style.paddingBottom = 16f;
            page.Add(card);

            Label heading = new Label("悬浮球图片");
            heading.style.fontSize = 16f;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.color = UiTheme.Current.TextPrimary;
            heading.style.marginBottom = 6f;
            heading.pickingMode = PickingMode.Ignore;
            card.Add(heading);

            Label note = new Label("悬浮球默认以项目 Logo 作星球，外面绕着双星环、小卫星与闪烁星点；装饰只用黑白灰，保留 Logo 自身颜色。也可以换成自己的图片，支持 PNG / JPG / JPEG，"
                + "正方形以外的图片会按中心裁切，再铺到星球表面加上明暗与高光；选完立即生效。"
                + "按住球拖动可调整位置，松手后自动记住。");
            note.style.fontSize = 13f;
            note.style.color = UiTheme.Current.TextSecondary;
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.marginBottom = 14f;
            note.pickingMode = PickingMode.Ignore;
            card.Add(note);

            VisualElement currentRow = new VisualElement();
            currentRow.style.flexDirection = FlexDirection.Row;
            currentRow.style.alignItems = Align.Center;
            currentRow.pickingMode = PickingMode.Ignore;
            card.Add(currentRow);

            Label currentCaption = new Label("当前星球图");
            currentCaption.style.fontSize = 13f;
            currentCaption.style.color = UiTheme.Current.TextMuted;
            currentCaption.style.marginRight = 12f;
            currentCaption.pickingMode = PickingMode.Ignore;
            currentRow.Add(currentCaption);

            ballSkinName = new Label(string.Empty);
            ballSkinName.name = "BallSkinCurrent";
            ballSkinName.style.fontSize = 14f;
            ballSkinName.style.color = UiTheme.Current.TextPrimary;
            ballSkinName.style.flexShrink = 1f;
            ballSkinName.style.whiteSpace = WhiteSpace.Normal;
            ballSkinName.pickingMode = PickingMode.Ignore;
            currentRow.Add(ballSkinName);

            VisualElement buttonRow = new VisualElement();
            buttonRow.style.flexDirection = FlexDirection.Row;
            buttonRow.style.alignItems = Align.Center;
            buttonRow.style.marginTop = 14f;
            card.Add(buttonRow);

            Label choose = MakeBallSkinButton("选择图片…", true, delegate { ChooseBallSkinImage(); });
            choose.name = "BallSkinChoose";
            choose.style.marginRight = 10f;
            buttonRow.Add(choose);

            ballSkinRestore = MakeBallSkinButton("恢复默认", false, delegate { RestoreDefaultBallSkin(); });
            ballSkinRestore.name = "BallSkinRestore";
            buttonRow.Add(ballSkinRestore);

            ballSkinFeedback = new Label(string.Empty);
            ballSkinFeedback.name = "BallSkinFeedback";
            ballSkinFeedback.style.fontSize = 13f;
            ballSkinFeedback.style.color = UiTheme.Current.TextSecondary;
            ballSkinFeedback.style.whiteSpace = WhiteSpace.Normal;
            ballSkinFeedback.style.marginTop = 12f;
            ballSkinFeedback.pickingMode = PickingMode.Ignore;
            card.Add(ballSkinFeedback);

            RefreshBallSkinLabels();
        }

        private static string BallSkinPath()
        {
            return Main.Settings == null ? string.Empty
                : (Main.Settings.FloatingBallImagePath ?? string.Empty);
        }

        private static void RefreshBallSkinLabels()
        {
            string configured = BallSkinPath();
            bool custom = !string.IsNullOrWhiteSpace(configured);
            if (ballSkinName != null)
            {
                string display = "项目 Logo（默认星球）";
                if (custom)
                {
                    try
                    {
                        display = Path.GetFileName(configured);
                    }
                    catch (Exception)
                    {
                        display = configured;
                    }
                    if (string.IsNullOrEmpty(display))
                    {
                        display = configured;
                    }
                }
                ballSkinName.text = display;
                ballSkinName.tooltip = custom ? configured : string.Empty;
            }
            if (ballSkinRestore != null)
            {
                // 已经是默认球时弱化「恢复默认」，但不禁用回调：误点也只是重复设回默认值。
                ballSkinRestore.style.opacity = custom ? 1f : 0.45f;
            }
        }

        private static void SetBallSkinFeedback(string message, bool error)
        {
            if (ballSkinFeedback == null)
            {
                return;
            }
            ballSkinFeedback.text = message ?? string.Empty;
            ballSkinFeedback.style.color = error
                ? UiTheme.Current.FeedbackDanger : UiTheme.Current.FeedbackSuccess;
        }

        private static void ChooseBallSkinImage()
        {
            string picked;
            string error;
            if (!NativeImagePicker.TryPickImage(BallSkinPath(), out picked, out error))
            {
                // 用户取消不改任何设置；只有对话框本身失败才提示。
                if (!string.IsNullOrEmpty(error))
                {
                    SetBallSkinFeedback(error, true);
                }
                return;
            }
            string validation;
            if (!AesOpenButton.ValidateCustomImage(picked, out validation))
            {
                SetBallSkinFeedback("这张图片不能用：" + validation + "。当前球图未改动。", true);
                return;
            }
            if (Main.Settings == null)
            {
                SetBallSkinFeedback("设置尚未加载，无法保存球图。", true);
                return;
            }
            Main.Settings.FloatingBallImagePath = picked;
            Main.SaveSettings();
            AesOpenButton.NotifySkinChanged();
            RefreshBallSkinLabels();
            SetBallSkinFeedback("已换上新球图，回到编辑器即可看到星球表面更新。", false);
        }

        private static void RestoreDefaultBallSkin()
        {
            if (string.IsNullOrWhiteSpace(BallSkinPath()))
            {
                SetBallSkinFeedback("当前已经是默认 Logo 星球。", false);
                return;
            }
            if (Main.Settings == null)
            {
                SetBallSkinFeedback("设置尚未加载，无法恢复默认球图。", true);
                return;
            }
            Main.Settings.FloatingBallImagePath = string.Empty;
            Main.SaveSettings();
            AesOpenButton.NotifySkinChanged();
            RefreshBallSkinLabels();
            SetBallSkinFeedback("已恢复默认 Logo 星球。", false);
        }

        /// <summary>偏好页的胶囊按钮：选择图片用深色主按钮，恢复默认用弱一档的普通按钮。</summary>
        private static Label MakeBallSkinButton(string text, bool primary, Action onClick)
        {
            Label button = new Label(text);
            button.style.fontSize = 13f;
            button.style.color = primary ? UiTheme.Current.TextOnAccent : UiTheme.Current.TextPrimary;
            button.style.backgroundColor = primary ? UiTheme.Current.ActionPrimary : UiTheme.Current.PillFill;
            button.style.paddingLeft = 16f;
            button.style.paddingRight = 16f;
            button.style.paddingTop = 8f;
            button.style.paddingBottom = 8f;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            Round(button, 6f);
            Color normal = primary ? UiTheme.Current.ActionPrimary : UiTheme.Current.PillFill;
            Color hover = primary ? UiTheme.Current.ActionPrimaryHover : UiTheme.Current.PillFillSubtle;
            Color down = primary ? UiTheme.Current.ActionPrimaryPressed : UiTheme.Current.SurfaceRaisedPressed;
            button.RegisterCallback<MouseEnterEvent>(delegate
            {
                button.style.backgroundColor = hover;
            });
            button.RegisterCallback<MouseDownEvent>(delegate
            {
                button.style.backgroundColor = down;
            });
            button.RegisterCallback<MouseUpEvent>(delegate
            {
                button.style.backgroundColor = hover;
            });
            button.RegisterCallback<MouseLeaveEvent>(delegate
            {
                button.style.backgroundColor = normal;
            });
            button.RegisterCallback<ClickEvent>(delegate
            {
                if (onClick != null)
                {
                    onClick();
                }
            });
            return button;
        }

        /// <summary>「开发者」页：探针和遮罩逃生通道。</summary>
        /// <summary>
        /// 「AI」页：端点 / key / 模型 三行文本框 + 一个「是否带上谱面摘要」开关。
        ///
        /// **key 存在 `Settings.xml`（mod 目录）**，不写进谱面目录 ——
        /// 那条「只读打开谱面不许产生文件」的约定管的是谱面那边。
        /// </summary>
        private static void BuildAiPage(VisualElement page)
        {
            // ── 预设按钮：一点就把端点 + 模型填好 ──
            // 用户只填 key，其余不用记。
            AddPresetRow(page, "服务商",
                "点一下自动填好接口地址和模型，你只需要再填 API Key。",
                new string[] { "DeepSeek", "OpenAI", "自定义" },
                delegate () { return PresetIndexOf(Main.Settings.AiBaseUrl); },
                delegate (int index) { ApplyPreset(index); });

            AddTextInputRow(page, "接口地址",
                "留空用内置的 DeepSeek 默认值。换成任何 OpenAI 兼容的 chat/completions 端点都行。",
                delegate () { return Main.Settings.AiBaseUrl; },
                delegate (string value) { Main.Settings.AiBaseUrl = value; });

            AddTextInputRow(page, "API Key",
                "存在 mod 目录的 Settings.xml 里。空的话 AI 窗会提示去填。",
                delegate () { return Main.Settings.AiApiKey; },
                delegate (string value) { Main.Settings.AiApiKey = value; });

            AddModelRow(page);

            AddChoiceRow(page, "随问随带谱面摘要",
                "开：每条消息带上当前谱面摘要和选中事件参数，AI 能答具体问题。\n"
                + "关：纯聊天，答不出和谱面有关的任何东西。",
                new string[] { "开", "关" },
                delegate () { return Main.Settings.AiSendChartSummary ? 0 : 1; },
                delegate (int index)
                {
                    Main.Settings.AiSendChartSummary = index == 0;
                    Main.SaveSettings();
                });
        }

        /// <summary>
        /// 一行「标题 + 说明 + 单行输入框」。输入框失焦时才写回设置 ——
        /// 每敲一个字就写一次会把 Settings.xml 刷烂。
        /// </summary>
        // ── AI 页的服务商预设 ──────────────────────────────────────────

        private const string DeepSeekUrl = "https://api.deepseek.com/chat/completions";
        private const string OpenAiUrl = "https://api.openai.com/v1/chat/completions";

        private static readonly string[] PresetNames = { "DeepSeek", "OpenAI", "自定义" };

        /// <summary>当前端点属于哪一档预设。认不出来就是「自定义」。</summary>
        private static int PresetIndexOf(string url)
        {
            string value = (url ?? string.Empty).Trim();
            if (value.Length == 0 || string.Equals(value, DeepSeekUrl,
                    StringComparison.OrdinalIgnoreCase))
            {
                // 空 == 用内置默认值 == DeepSeek。
                return 0;
            }
            if (string.Equals(value, OpenAiUrl, StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            return 2;
        }

        /// <summary>
        /// 点预设：**只改端点和模型，不动 key**。
        ///
        /// 换服务商时 key 必然要重填，但清空它会让用户以为"我刚填的怎么没了"
        /// —— 留着，让用户自己决定覆盖。
        /// </summary>
        private static void ApplyPreset(int index)
        {
            Settings settings = Main.Settings;
            if (settings == null)
            {
                return;
            }
            switch (index)
            {
                case 0:
                    settings.AiBaseUrl = DeepSeekUrl;
                    // deepseek-chat 已下线，官方现在给的是 deepseek-flash。
                    settings.AiModel = "deepseek-flash";
                    break;
                case 1:
                    settings.AiBaseUrl = OpenAiUrl;
                    settings.AiModel = "gpt-4o-mini";
                    break;
                default:
                    // 自定义：不清空，用户自己填。端点留着看不影响。
                    break;
            }
            Main.SaveSettings();
        }

        /// <summary>
        /// 「服务商」那一行：三个 chip，和别的设置行同一个样子。
        /// </summary>
        private static void AddPresetRow(VisualElement parent, string title, string note,
            string[] options, Func<int> read, Action<int> write)
        {
            AddChoiceRow(parent, title, note, options, read, delegate (int index)
            {
                write(index);
                // 预设变了要把模型下拉同步一下（这个值刚被写掉）。
                RefreshModelRow();
            });
        }

        // ── 模型下拉 ──────────────────────────────────────────────────

        private static TextField modelField;

        /// <summary>
        /// 「模型」那一行：一个下拉 + 一颗「获取列表」。
        ///
        /// **不做真下拉**：玩家的 UITK 没有主题样式表，`DropdownField` 的
        /// 弹层样式是空的，出来是一块没有边界的白板。这里用
        /// 「输入框 + 一行候选 chip」代替 —— 候选是抓回来的模型名。
        /// </summary>
        private static void AddModelRow(VisualElement page)
        {
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingTop = 14f;
            row.style.paddingBottom = 14f;
            page.Add(row);

            VisualElement labels = new VisualElement();
            labels.style.flexGrow = 1f;
            labels.style.minWidth = 0f;
            labels.style.marginRight = 24f;
            labels.pickingMode = PickingMode.Ignore;
            row.Add(labels);

            Label titleLabel = new Label("模型");
            titleLabel.style.fontSize = 15f;
            titleLabel.style.color = UiTheme.Current.TextPrimary;
            titleLabel.style.marginBottom = 4f;
            titleLabel.pickingMode = PickingMode.Ignore;
            labels.Add(titleLabel);

            Label noteLabel = new Label("点「获取列表」从服务端拉可用模型；也可以直接手填。");
            noteLabel.style.fontSize = 13f;
            noteLabel.style.color = UiTheme.Current.TextMuted;
            noteLabel.style.whiteSpace = WhiteSpace.Normal;
            noteLabel.pickingMode = PickingMode.Ignore;
            labels.Add(noteLabel);

            modelField = new TextField();
            modelField.style.width = 240f;
            modelField.style.flexShrink = 0f;
            UiToolkitHost.StyleTextField(modelField);
            modelField.SetValueWithoutNotify(Main.Settings.AiModel ?? string.Empty);
            modelField.RegisterCallback<FocusOutEvent>(delegate
            {
                Main.Settings.AiModel = modelField.value ?? string.Empty;
                Main.SaveSettings();
            });
            row.Add(modelField);

            Label fetch = new Label("获取列表");
            fetch.style.height = 24f;
            fetch.style.paddingLeft = 10f;
            fetch.style.paddingRight = 10f;
            fetch.style.marginLeft = 8f;
            fetch.style.fontSize = 12f;
            fetch.style.unityTextAlign = TextAnchor.MiddleCenter;
            fetch.style.color = UiTheme.Current.TextSecondary;
            fetch.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            float radius = 6f;
            fetch.style.borderTopLeftRadius = radius;
            fetch.style.borderTopRightRadius = radius;
            fetch.style.borderBottomLeftRadius = radius;
            fetch.style.borderBottomRightRadius = radius;
            fetch.RegisterCallback<MouseDownEvent>(delegate
            {
                FetchModels(fetch);
            });
            row.Add(fetch);

            // 候选列表：获取回来之后才出现，点一下填进模型框。
            modelChips = new VisualElement();
            modelChips.style.flexDirection = FlexDirection.Row;
            modelChips.style.flexWrap = Wrap.Wrap;
            modelChips.style.marginTop = 6f;
            modelChips.style.marginLeft = 0f;
            page.Add(modelChips);
        }

        private static VisualElement modelChips;

        /// <summary>
        /// **同步请求 + 后台线程**：设置窗是静态页，不好挂每帧 Tick。
        /// 这里起一个线程，回来之后靠一个静态待办让 `Tick` 落地。
        /// 和 `AiClient` 里那套轮询同构 —— 只是这里结果更简单。
        /// </summary>
        private static bool modelFetchPending;
        private static string[] modelFetchResult;
        private static Label modelFetchButton;

        private static void FetchModels(Label button)
        {
            if (modelFetchPending)
            {
                return;
            }
            Settings settings = Main.Settings;
            if (settings == null || string.IsNullOrEmpty(settings.AiApiKey))
            {
                if (modelChips != null)
                {
                    modelChips.Clear();
                    Label tip = new Label("先填 API Key");
                    tip.style.fontSize = 12f;
                    tip.style.color = UiTheme.Current.TextMuted;
                    modelChips.Add(tip);
                }
                return;
            }

            modelFetchPending = true;
            modelFetchResult = null;
            modelFetchButton = button;
            button.text = "…";

            string baseUrl = settings.AiBaseUrl;
            string key = settings.AiApiKey;
            System.Threading.Thread thread = new System.Threading.Thread(delegate()
            {
                string[] names = AiClient.FetchModels(baseUrl, key);
                modelFetchResult = names;
                modelFetchPending = false;
            }) { IsBackground = true };
            thread.Start();
        }

        /// <summary>
        /// 设置窗每帧调（已有 Tick 在跑）。把后台抓到的模型列表落地成 chip。
        /// </summary>
        private static void TickModelFetch()
        {
            if (modelFetchPending || modelFetchResult == null)
            {
                return;
            }

            string[] names = modelFetchResult;
            modelFetchResult = null;
            if (modelFetchButton != null)
            {
                modelFetchButton.text = "获取列表";
            }
            if (modelChips == null)
            {
                return;
            }

            modelChips.Clear();
            if (names.Length == 0)
            {
                Label tip = new Label("没拿到模型列表（检查 key 和端点）");
                tip.style.fontSize = 12f;
                tip.style.color = UiTheme.Current.TextMuted;
                modelChips.Add(tip);
                return;
            }

            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                Label chip = new Label(name);
                chip.style.height = 22f;
                chip.style.paddingLeft = 8f;
                chip.style.paddingRight = 8f;
                chip.style.marginRight = 6f;
                chip.style.marginBottom = 6f;
                chip.style.fontSize = 11f;
                chip.style.unityTextAlign = TextAnchor.MiddleCenter;
                chip.style.color = UiTheme.Current.TextSecondary;
                chip.style.backgroundColor = UiTheme.Current.SurfaceRaised;
                float radius = 6f;
                chip.style.borderTopLeftRadius = radius;
                chip.style.borderTopRightRadius = radius;
                chip.style.borderBottomLeftRadius = radius;
                chip.style.borderBottomRightRadius = radius;
                chip.RegisterCallback<MouseDownEvent>(delegate
                {
                    Main.Settings.AiModel = name;
                    Main.SaveSettings();
                    RefreshModelRow();
                });
                modelChips.Add(chip);
            }
        }

        /// <summary>模型列表变了之后重画候选 chip。</summary>
        private static void RefreshModelRow()
        {
            if (modelField != null)
            {
                modelField.SetValueWithoutNotify(Main.Settings.AiModel ?? string.Empty);
            }
        }

        private static void AddTextInputRow(VisualElement parent, string title, string note,
            Func<string> read, Action<string> write)
        {
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingTop = 14f;
            row.style.paddingBottom = 14f;
            parent.Add(row);

            VisualElement labels = new VisualElement();
            labels.style.flexGrow = 1f;
            labels.style.minWidth = 0f;
            labels.style.marginRight = 24f;
            labels.pickingMode = PickingMode.Ignore;
            row.Add(labels);

            Label titleLabel = new Label(title);
            titleLabel.style.fontSize = 15f;
            titleLabel.style.color = UiTheme.Current.TextPrimary;
            titleLabel.style.marginBottom = 4f;
            titleLabel.pickingMode = PickingMode.Ignore;
            labels.Add(titleLabel);

            Label noteLabel = new Label(note);
            noteLabel.style.fontSize = 13f;
            noteLabel.style.color = UiTheme.Current.TextMuted;
            noteLabel.style.whiteSpace = WhiteSpace.Normal;
            noteLabel.pickingMode = PickingMode.Ignore;
            labels.Add(noteLabel);

            TextField field = new TextField();
            field.style.width = 320f;
            field.style.flexShrink = 0f;
            UiToolkitHost.StyleTextField(field);
            field.SetValueWithoutNotify(read() ?? string.Empty);
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                write(field.value ?? string.Empty);
                Main.SaveSettings();
            });
            row.Add(field);
        }

        private static void BuildDeveloperPage(VisualElement page)
        {
            AddSwitchRow(page, "装饰物探针",
                "把「该显示却没画出来」的装饰物写进日志。",
                delegate { return Main.Settings == null || Main.Settings.DecorationProbe; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.DecorationProbe = on; }); });

            AddSwitchRow(page, "简化遮罩",
                "不裁剪，所有装饰物直接画。遮罩极多的谱面卡顿时用。",
                delegate { return Main.Settings != null && Main.Settings.SimplifyDecorationMasks; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.SimplifyDecorationMasks = on; }); });

            AddSwitchRow(page, "旧版遮罩",
                "开 = SpriteMask，关 = V15 合成。",
                delegate { return Main.Settings == null || Main.Settings.UseLegacySpriteMask; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.UseLegacySpriteMask = on; }); });

            AddSwitchRow(page, "轨道探针",
                "每 0.5 秒记录一遍轨道格的渲染器与屏幕坐标。",
                delegate { return Main.Settings != null && Main.Settings.TrackProbe; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.TrackProbe = on; }); });

            AddSwitchRow(page, "轨道覆盖探针",
                "播放头每进一格，列出覆盖它的 MoveTrack 事件。",
                delegate { return Main.Settings != null && Main.Settings.TrackCoverageProbe; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.TrackCoverageProbe = on; }); });

            AddSwitchRow(page, "指针探针",
                "左键按下的那一帧打一行，查「点穿」时 uGUI 怎么判的。",
                delegate { return Main.Settings != null && Main.Settings.PointerProbe; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.PointerProbe = on; }); });

            AddSwitchRow(page, "帧率日志",
                "每秒三行，含平均帧率、最差帧、掉帧数。",
                delegate { return Main.Settings != null && Main.Settings.FrameRateLog; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.FrameRateLog = on; }); });

            // 诊断总闸：上面那些探针的**共同输出开关**。
            // 它原来只在一个没有入口的旧菜单项里，想开只能手改 Settings.xml。
            AddSwitchRow(page, "诊断总闸",
                "上面那些探针写日志的总开关。排查画面问题时先开它。",
                delegate { return Main.Settings != null && Main.Settings.VerboseDiagnostics; },
                delegate (bool on) { WriteSetting(delegate { Main.Settings.VerboseDiagnostics = on; }); });
        }

        /// <summary>写一个设置项并落盘。`Main.Settings` 为空时什么都不做。</summary>
        private static void WriteSetting(Action apply)
        {
            if (Main.Settings == null)
            {
                return;
            }
            apply();
            Main.SaveSettings();
        }

        /// <summary>开关行：标签 + 说明在左，开/关两个分段按钮在右。</summary>
        /// <summary>
        /// 一行「开 / 关」开关。
        ///
        /// **左关右开** —— 全项目统一约定（2026-12-06 用户定）。
        ///
        /// 原来这里写的是 `{ "开", "关" }`，于是所有走这个方法的开关左右都反着：
        /// 左边是「开」、右边是「关」，想关掉要往右点 —— 和人的直觉相反。
        /// 参数栏的 `UiToolkitInspector.BuildBool` 一直是 `{ "关", "开" }`，
        /// 两处不一致，这里对齐到参数栏那一套。
        /// </summary>
        private static void AddSwitchRow(VisualElement parent, string title, string note,
            Func<bool> read, Action<bool> write)
        {
            AddChoiceRow(parent, title, note, new[] { "关", "开" },
                delegate { return read() ? 1 : 0; },
                delegate (int index) { write(index == 1); });
        }

        private static void BuildNavItem(VisualElement parent, string text, int index)
        {
            // **外层一圈透明块当点击区，文字只是它的子节点。**
            //
            // `Label` 在 UI Toolkit 里默认 `pickingMode = Position`（吃射线），
            // 但整块高亮要跟着变，所以点击挂在容器上、文字设成 Ignore，
            // 免得点到字上时事件目标是 Label 而不是容器。
            VisualElement item = new VisualElement();
            item.style.height = 36f;
            item.style.marginBottom = 4f;
            item.RegisterCallback<MouseDownEvent>(delegate { SelectPage(index); });
            parent.Add(item);

            Label label = new Label(text);
            label.style.flexGrow = 1f;
            label.style.paddingLeft = 12f;
            label.style.paddingRight = 12f;
            label.style.fontSize = 15f;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            label.pickingMode = PickingMode.Ignore;
            item.Add(label);

            navFills.Add(item);
            navLabels.Add(label);
        }

        /// <summary>
        /// 切页。只改三块内容的 display 和页签的高亮，**不重建**。
        /// </summary>
        private static void SelectPage(int index)
        {
            if (index < 0 || index >= PageTitles.Length)
            {
                return;
            }
            pageIndex = index;
            if (pageTitle != null)
            {
                pageTitle.text = PageTitles[index];
            }
            VisualElement[] pages = Main.AiModuleEnabled
                ? new[] { pageGeneral, pagePalette, pagePrefs, pageAi }
                : new[] { pageGeneral, pagePalette, pagePrefs };
            for (int i = 0; i < pages.Length; i++)
            {
                if (pages[i] != null)
                {
                    pages[i].style.display = i == index
                        ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }
            for (int i = 0; i < navFills.Count; i++)
            {
                bool on = i == index;
                navFills[i].style.backgroundColor = on
                    ? UiTheme.Current.SelectedFill : Color.clear;
                navLabels[i].style.color = on
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
                navLabels[i].style.unityFontStyleAndWeight =
                    on ? FontStyle.Bold : FontStyle.Normal;
            }
            if (scroll != null)
            {
                scroll.scrollOffset = Vector2.zero;
            }
        }

        private static void BuildDividerVertical(VisualElement parent)
        {
            // 装饰清零：分隔线已移除。
        }

        /// <summary>
        /// 一行设置：上面是标题 + 说明，右下角是一组互斥的选项。
        ///
        /// **没有坐标。** 只有 flex 的四个方向：行内横向排、标签列撑满、
        /// 选项组固定宽。换任何面板尺寸都不会错位 —— 这正是换框架的目的。
        /// </summary>
        private static void AddChoiceRow(VisualElement parent, string title, string note,
            string[] options, Func<int> read, Action<int> write)
        {
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingTop = 14f;
            row.style.paddingBottom = 14f;
            parent.Add(row);

            VisualElement labels = new VisualElement();
            labels.style.flexGrow = 1f;
            labels.style.minWidth = 0f;
            labels.style.marginRight = 24f;
            labels.pickingMode = PickingMode.Ignore;
            row.Add(labels);

            Label titleLabel = new Label(title);
            titleLabel.style.fontSize = 15f;
            titleLabel.style.color = UiTheme.Current.TextPrimary;
            titleLabel.style.marginBottom = 4f;
            titleLabel.pickingMode = PickingMode.Ignore;
            labels.Add(titleLabel);

            Label noteLabel = new Label(note);
            noteLabel.style.fontSize = 13f;
            noteLabel.style.color = UiTheme.Current.TextMuted;
            noteLabel.style.whiteSpace = WhiteSpace.Normal;
            noteLabel.pickingMode = PickingMode.Ignore;
            labels.Add(noteLabel);

            // 选项组：每个选项一块，选中态实底。
            VisualElement group = new VisualElement();
            group.style.flexDirection = FlexDirection.Row;
            group.style.flexShrink = 0f;
            // 选项组的轨道：凹槽。
            group.style.backgroundColor = UiTheme.Current.SurfaceWell;
            group.style.paddingTop = 3f;
            group.style.paddingBottom = 3f;
            group.style.paddingLeft = 3f;
            group.style.paddingRight = 3f;
            row.Add(group);

            int count = options.Length;
            Label[] chips = new Label[count];
            for (int i = 0; i < count; i++)
            {
                int index = i;
                Label chip = new Label(options[i]);
                chip.style.height = 26f;
                chip.style.paddingLeft = 14f;
                chip.style.paddingRight = 14f;
                chip.style.fontSize = 13f;
                chip.style.unityTextAlign = TextAnchor.MiddleCenter;
                chip.RegisterCallback<MouseDownEvent>(delegate
                {
                    write(index);
                    Refresh(chips, options.Length, read);
                });
                chips[i] = chip;
                group.Add(chip);
            }
            Refresh(chips, count, read);
        }

        private static void Refresh(Label[] chips, int count, Func<int> read)
        {
            int current = Mathf.Clamp(read(), 0, count - 1);
            for (int i = 0; i < chips.Length; i++)
            {
                bool on = i == current;
                chips[i].style.backgroundColor = on
                    ? UiTheme.Current.SelectedFill : Color.clear;
                chips[i].style.color = on
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                chips[i].style.unityFontStyleAndWeight =
                    on ? FontStyle.Bold : FontStyle.Normal;
            }
        }
    }
}
