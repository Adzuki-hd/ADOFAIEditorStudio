using System;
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

        /// <summary>页签标题。**AI 模块关掉时这一页整个不列出来**，页签也就没有入口。</summary>
        private static string[] PageTitles
        {
            get
            {
                return Main.AiModuleEnabled
                    ? new[] { "常规设置", "偏好", "AI", "开发者" }
                    : new[] { "常规设置", "偏好", "开发者" };
            }
        }
        private static ScrollView scroll;
        /// <summary>每帧推一次的手动滚轮（滚轮事件进不了 UITK，见 MakeManualWheel）。</summary>
        private static Action scrollWheel;
        private static VisualElement page;
        private static VisualElement pageGeneral;
        private static VisualElement pagePrefs;
        private static VisualElement pageDeveloper;
        private static VisualElement pageAi;
        private static Label pageTitle;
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
            pagePrefs = null;
            pageAi = null;
            pageDeveloper = null;
            pageTitle = null;
            scroll = null;
            scrollWheel = null;
            open = false;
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
            pagePrefs = new VisualElement();
            pageDeveloper = new VisualElement();
            page.Add(pageGeneral);
            page.Add(pagePrefs);

            BuildGeneralPage(pageGeneral);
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
            page.Add(pageDeveloper);
            BuildDeveloperPage(pageDeveloper);

            SelectPage(0);
        }

        /// <summary>「常规设置」页：三行会天天改的。</summary>
        private static void BuildGeneralPage(VisualElement page)
        {
            // ── 三个设置项 ────────────────────────────────────────
            AddChoiceRow(page, "时间轴排版",
                "固定：按事件类型自动分层，自由：行号完全由你拖。",
                new[] { "固定", "自由" },
                delegate
                {
                    return Main.Settings != null && Main.Settings.FixedTimelineLayout ? 0 : 1;
                },
                delegate (int index)
                {
                    if (Main.Settings == null)
                    {
                        return;
                    }
                    Main.Settings.FixedTimelineLayout = index == 0;
                    Main.SaveSettings();
                    if (Main.Overlay != null)
                    {
                        Main.Overlay.ApplyLayoutModeFromUiToolkit(index == 0);
                    }
                });

            // 选项与当前值都从 `UiTheme.All` 取 —— 加新主题时这里不用改。
            string[] themeNames = new string[UiTheme.All.Length];
            for (int i = 0; i < UiTheme.All.Length; i++)
            {
                themeNames[i] = UiTheme.All[i].DisplayName;
            }
            AddChoiceRow(page, "界面主题",
                "录音室是暗紫底配橙色强调（默认）；烈炎是暖橙正文；默认是纯灰阶。",
                themeNames,
                delegate
                {
                    for (int i = 0; i < UiTheme.All.Length; i++)
                    {
                        if (UiTheme.Current != null
                            && UiTheme.Current.Id == UiTheme.All[i].Id)
                        {
                            return i;
                        }
                    }
                    return 0;
                },
                delegate (int index)
                {
                    if (Main.Overlay != null)
                    {
                        Main.Overlay.ApplyUiThemeFromUiToolkit(index);
                    }
                });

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

        /// <summary>「偏好」页：暂时没有内容，留一句说明。</summary>
        private static void BuildPrefsPage(VisualElement page)
        {
            Label note = new Label("偏好暂时不收任何东西。");
            note.style.fontSize = 13f;
            note.style.color = UiTheme.Current.TextMuted;
            note.style.whiteSpace = WhiteSpace.Normal;
            page.Add(note);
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
        private static void AddSwitchRow(VisualElement parent, string title, string note,
            Func<bool> read, Action<bool> write)
        {
            AddChoiceRow(parent, title, note, new[] { "开", "关" },
                delegate { return read() ? 0 : 1; },
                delegate (int index) { write(index == 0); });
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
                ? new[] { pageGeneral, pagePrefs, pageAi, pageDeveloper }
                : new[] { pageGeneral, pagePrefs, pageDeveloper };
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
