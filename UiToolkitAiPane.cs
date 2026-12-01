using System;
using System.Text;
using System.Collections.Generic;
using System.IO;
using ADOFAIEditorStudio.Ai;
using Newtonsoft.Json.Linq;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 左侧 AI 对话窗。**第一版只做问答，不改谱面。**
    ///
    /// 布局（用户 2026-11-29 定的，见 layout-review.html）：
    /// AI 窗贴在屏幕最左，从顶栏下沿通到屏幕底；页签侧边栏在它右边。
    ///
    /// 这一版能做的：
    ///   · 聊天：消息列表 + 多行输入 + 发送
    ///   · 带上下文：谱面摘要 / 选中的事件参数 / 播放头附近的事件
    ///   · 带技能：内置那几条 + 用户丢进 `Skills/` 的 Markdown
    ///
    /// **不做的事**（下一期）：改谱面、生成段落、让 AI 自己调 skill。
    /// 先把「请求能通、上下文拼对、超长能截」这三件跑稳，其余建在这上面。
    /// </summary>
    internal sealed class UiToolkitAiPane
    {
        // ── 尺寸 ────────────────────────────────────────────────────────
        private const float Inset = 10f;
        private const float HeaderHeight = 26f;
        private const float StatusHeight = 16f;
        private const float InputHeight = 56f;
        private const float SendWidth = 48f;
        private const float Gap = 6f;
        /// <summary>工具条高度：思考强度 + 压缩上下文。</summary>
        private const float ToolRowHeight = 24f;
        /// <summary>左拉列表的宽度。</summary>
        private const float DrawerWidth = 210f;

        /// <summary>系统提示词里技能库最多占多少字符。</summary>
        private const int SkillBudget = 6000;
        /// <summary>历史消息最多保留几条 —— 多了会把上下文吃光。</summary>
        private const int MaxHistory = 12;

        private EditorStudioOverlay overlay;
        private VisualElement root;
        private ScrollView transcript;
        private TextField input;
        private VisualElement sendButton;
        private Label sendLabel;
        private Label statusLabel;

        private readonly AiClient client = new AiClient();
        private Action wheel;
        private bool sending;

        // 当前对话（存档实体）+ 本地历史缓存
        private AiChatStore.Chat currentChat;
        private readonly List<AiClient.Message> history = new List<AiClient.Message>();

        // 左拉列表
        private VisualElement drawer;
        private ScrollView drawerList;
        private bool drawerOpen;
        private Action drawerWheel;

        // 工具条
        private VisualElement listButton;
        private VisualElement newButton;
        private VisualElement effortLabel;
        private VisualElement compressLabel;

        internal bool IsBuilt { get { return root != null; } }

        internal bool Build(EditorStudioOverlay owner)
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

                root = new VisualElement { name = "AiPane" };
                root.style.position = Position.Absolute;
                root.pickingMode = PickingMode.Position;
                ApplyModuleOutline(root);
                // **必须自己裁剪。** 抽屉是从窗左缘往右滑进来的，
                // 关闭时它停在窗外——不裁的话那一条会压到左边的游戏画面上。
                root.style.overflow = Overflow.Hidden;
                layer.Add(root);

                BuildHeader();
                BuildTranscript();
                BuildToolRow();
                BuildInput();
                BuildDrawer();
                AttachOutsideClick();
                UiToolkitHost.Log("AI 对话窗（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建 AI 对话窗失败：" + exception);
                Destroy();
                return false;
            }
        }

        /// <summary>
        /// 页眉。**只放一枚居中图标** —— 用户要求把那四个字换成图形。
        ///
        /// 图标来源是 mod 目录下的 `AiIcon.rgba`（64×64 裸 RGBA，透明底白色）。
        /// 和 `AesIcon.rgba` 同一个路子：不用 PNG，因为 `Texture2D.LoadImage`
        /// 在 ImageConversion 模块里，那个程序集和本项目的 netstandard 2.0 冲突。
        /// 读不到时退回一个文字占位，不留空白。
        /// </summary>
        private void BuildHeader()
        {
            // 左边一颗「列表」——点开左拉抽屉。
            listButton = MakeSmallButton("列表", delegate { ToggleDrawer(); });
            root.Add(listButton);

            // 右边一颗「新建」。
            newButton = MakeSmallButton("新建", delegate { StartNewChat(); });
            root.Add(newButton);

            statusLabel = new Label(string.Empty);
            statusLabel.name = "AiStatus";
            statusLabel.style.position = Position.Absolute;
            statusLabel.style.height = StatusHeight;
            statusLabel.style.fontSize = 10f;
            statusLabel.style.color = UiTheme.Current.TextMuted;
            statusLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            statusLabel.pickingMode = PickingMode.Ignore;
            root.Add(statusLabel);
        }

        /// <summary>页眉和工具条共用的小按钮：实底 + 圆角 + 一行字。</summary>
        private VisualElement MakeSmallButton(string text, Action onClick)
        {
            VisualElement button = new VisualElement { name = "AiBtn_" + text };
            button.style.position = Position.Absolute;
            button.pickingMode = PickingMode.Position;
            button.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            float radius = 6f;
            button.style.borderTopLeftRadius = radius;
            button.style.borderTopRightRadius = radius;
            button.style.borderBottomLeftRadius = radius;
            button.style.borderBottomRightRadius = radius;

            Label label = new Label(text);
            label.style.fontSize = 10f;
            label.style.color = UiTheme.Current.TextSecondary;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.flexGrow = 1f;
            label.pickingMode = PickingMode.Ignore;
            button.Add(label);

            button.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                onClick();
            });
            return button;
        }

        /// <summary>
        /// 工具条：思考强度 + 压缩上下文。**放在消息区和输入框之间**，
        /// 因为这两样都作用于「接下来这一轮」，离输入框越近越好。
        /// </summary>
        private void BuildToolRow()
        {
            effortLabel = MakeSmallButton("思考：高", delegate { CycleEffort(); });
            compressLabel = MakeSmallButton("压缩上下文", delegate { CompressChat(); });
            root.Add(effortLabel);
            root.Add(compressLabel);
            RefreshEffortLabel();
        }

        /// <summary>
        /// 左拉抽屉：**叠在 AI 窗上、向左滑出**（用户指定的形态）。
        ///
        /// 它和 AI 窗同高，宽 210，左缘 = AI 窗左边 − 210（也就是盖住
        /// 左边那块，而不是往外推）。默认隐藏。
        /// </summary>
        private void BuildDrawer()
        {
            drawer = new VisualElement { name = "AiDrawer" };
            drawer.style.position = Position.Absolute;
            drawer.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            // **滑出用 translate，不用 left。**
            // left 不是可过渡属性，改它是硬跳；translate 在
            // `transitionProperty` 里能匹配上，才有"滑出来"这个动作。
            // 关闭态往左推一整个抽屉宽 —— 靠 root 的 overflow 裁掉。
            drawer.style.translate = new Translate(-DrawerWidth, 0f);
            drawer.style.transitionDuration = new List<TimeValue> { UiMotion.Base };
            drawer.style.transitionTimingFunction =
                new List<EasingFunction> { new EasingFunction(EasingMode.EaseOutCubic) };
            drawer.style.transitionProperty =
                new List<StylePropertyName> { new StylePropertyName("translate") };
            float radius = UiRadius.Lg;
            drawer.style.borderTopLeftRadius = radius;
            drawer.style.borderTopRightRadius = radius;
            drawer.style.borderBottomLeftRadius = radius;
            drawer.style.borderBottomRightRadius = radius;
            // **1px 描边**：抽屉和背后的内容都是深色，没有边就分不清
            // 哪一块是抽屉、哪一块是消息区。
            Color border = UiTheme.Current.ModuleBorder;
            drawer.style.borderLeftWidth = 1f;
            drawer.style.borderRightWidth = 1f;
            drawer.style.borderTopWidth = 1f;
            drawer.style.borderBottomWidth = 1f;
            drawer.style.borderLeftColor = border;
            drawer.style.borderRightColor = border;
            drawer.style.borderTopColor = border;
            drawer.style.borderBottomColor = border;
            drawer.pickingMode = PickingMode.Position;
            root.Add(drawer);

            drawerList = new ScrollView(ScrollViewMode.Vertical);
            drawerList.style.position = Position.Absolute;
            drawerList.verticalScrollerVisibility = ScrollerVisibility.Auto;
            UiToolkitHost.MakeClipping(drawerList);
            // 同一类问题：滚动内容要钉宽度，否则抽屉里的长标题会撑出去。
            drawerList.contentContainer.style.flexShrink = 0f;
            drawerList.contentContainer.style.width = Length.Percent(100f);
            drawerWheel = UiToolkitHost.MakeManualWheel(drawerList,
                UiToolkitHost.ManualWheelStep);
            drawer.Add(drawerList);

            // 抽屉自己吃点击，不穿到底下的消息区。
            drawer.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
            });
        }

        // ── 点别处收起 ────────────────────────────────────────────────

        /// <summary>
        /// 在 AI 窗这一层捕获**所有**按下事件，落在抽屉外面就收起。
        ///
        /// **用 `TrickleDown`（捕获阶段）而不是冒泡阶段** ——
        /// 冒泡要等所有子元素先处理完，那时行点击已经切完页面了；
        /// 捕获先跑，正好用来"判断要不要关"。
        ///
        /// 判据是 `evt.target` 是不是抽屉自己或它的子孙。
        /// </summary>
        private void AttachOutsideClick()
        {
            root.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
            {
                if (!drawerOpen || drawer == null)
                {
                    return;
                }
                VisualElement target = evt.target as VisualElement;
                if (target == null)
                {
                    return;
                }
                if (IsInsideDrawer(target))
                {
                    return;
                }
                // 抽屉外：收起。**不中止事件** —— 用户点的那一下
                // 该做什么还做什么（可能是在消息区选中文字）。
                drawerOpen = false;
                drawer.style.translate = new Translate(-DrawerWidth, 0f);
            }, TrickleDown.TrickleDown);
        }

        private bool IsInsideDrawer(VisualElement element)
        {
            VisualElement current = element;
            while (current != null)
            {
                if (current == drawer)
                {
                    return true;
                }
                current = current.parent;
            }
            return false;
        }

        // ── 抽屉：开合与内容 ──────────────────────────────────────────

        private void ToggleDrawer()
        {
            drawerOpen = !drawerOpen;
            if (drawer != null)
            {
                drawer.style.translate = drawerOpen
                    ? new Translate(0f, 0f)
                    : new Translate(-DrawerWidth, 0f);
            }
            // 探针：抽屉出不来时先看这一行，别猜。
            UiToolkitHost.Log("[AiDrawer] open=" + drawerOpen
                + " drawer=" + (drawer == null ? "null" : "ok")
                + " chats=" + AiChatStore.List().Count);
            if (drawerOpen)
            {
                RefreshDrawer();
            }
        }

        /// <summary>
        /// 重画抽屉里的对话列表。**每次打开都重读盘** —— 文件可能被
        /// 别的会话改过，缓存一份会显示过期标题。
        /// </summary>
        private void RefreshDrawer()
        {
            if (drawerList == null)
            {
                return;
            }
            drawerList.Clear();

            List<AiChatStore.Chat> chats = AiChatStore.List();
            if (chats.Count == 0)
            {
                Label empty = new Label("还没有对话");
                empty.style.fontSize = 10f;
                empty.style.color = UiTheme.Current.TextMuted;
                empty.style.marginLeft = 8f;
                empty.style.marginTop = 8f;
                drawerList.Add(empty);
                return;
            }

            for (int i = 0; i < chats.Count; i++)
            {
                AiChatStore.Chat chat = chats[i];
                VisualElement row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.height = 26f;
                row.style.marginLeft = 6f;
                row.style.marginRight = 6f;
                row.style.marginBottom = 2f;
                row.style.paddingLeft = 8f;
                row.pickingMode = PickingMode.Position;
                float rr = 5f;
                row.style.borderTopLeftRadius = rr;
                row.style.borderTopRightRadius = rr;
                row.style.borderBottomLeftRadius = rr;
                row.style.borderBottomRightRadius = rr;
                bool active = currentChat != null
                    && string.Equals(currentChat.Id, chat.Id, StringComparison.Ordinal);
                // **每行都有底**：常态用 PillFillSubtle，选中用 SelectedFill。
                // 空行读起来像"什么都没有"，加上底才像一条可点的项。
                row.style.backgroundColor = active
                    ? UiTheme.Current.SelectedFill : UiTheme.Current.PillFillSubtle;
                float rowRadius = 6f;
                row.style.borderTopLeftRadius = rowRadius;
                row.style.borderTopRightRadius = rowRadius;
                row.style.borderBottomLeftRadius = rowRadius;
                row.style.borderBottomRightRadius = rowRadius;

                Label title = new Label(chat.Title ?? chat.Id);
                title.style.flexGrow = 1f;
                title.style.minWidth = 0f;
                title.style.fontSize = 10f;
                title.style.color = active
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
                title.style.whiteSpace = WhiteSpace.NoWrap;
                title.style.overflow = Overflow.Hidden;
                title.pickingMode = PickingMode.Ignore;
                row.Add(title);

                Label archive = new Label(chat.Archived ? "已归档" : "归档");
                archive.style.fontSize = 9f;
                archive.style.color = UiTheme.Current.TextMuted;
                archive.style.flexShrink = 0f;
                archive.style.marginLeft = 4f;
                archive.pickingMode = PickingMode.Position;
                archive.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    evt.StopPropagation();
                    chat.Archived = !chat.Archived;
                    if (AiChatStore.Save(chat))
                    {
                        RefreshDrawer();
                    }
                });
                row.Add(archive);

                string id = chat.Id;
                row.RegisterCallback<MouseDownEvent>(delegate
                {
                    OpenChat(id);
                });
                row.RegisterCallback<MouseEnterEvent>(delegate
                {
                    row.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
                });
                row.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    row.style.backgroundColor = active
                        ? UiTheme.Current.SelectedFill : UiTheme.Current.PillFillSubtle;
                });
                drawerList.Add(row);
            }
        }

        // ── 对话切换 ───────────────────────────────────────────────────

        private void StartNewChat()
        {
            if (sending)
            {
                SetStatus("还在等回复");
                return;
            }
            HitogramPersistCurrent();
            currentChat = AiChatStore.Create();
            AiChatStore.Save(currentChat);
            LoadHistoryFrom(currentChat);
            RebuildTranscript();
            SetStatus("新对话");
            if (drawerOpen)
            {
                RefreshDrawer();
            }
        }

        private void OpenChat(string id)
        {
            if (sending || string.IsNullOrEmpty(id))
            {
                return;
            }
            HitogramPersistCurrent();
            AiChatStore.Chat chat = AiChatStore.Load(
                Path.Combine(AiChatStore.ChartDirectory() ?? string.Empty, id + ".json"));
            if (chat == null)
            {
                SetStatus("读不到这个对话");
                return;
            }
            currentChat = chat;
            LoadHistoryFrom(chat);
            RebuildTranscript();
            SetStatus(chat.Title);
            drawerOpen = false;
            if (drawer != null)
            {
                drawer.style.translate = new Translate(-DrawerWidth, 0f);
            }
        }

        /// <summary>把存档里的消息灌进本地历史 + 画成气泡。</summary>
        private void LoadHistoryFrom(AiChatStore.Chat chat)
        {
            history.Clear();
            if (chat == null || chat.Messages == null)
            {
                return;
            }
            for (int i = 0; i < chat.Messages.Count; i++)
            {
                AiChatStore.Entry entry = chat.Messages[i];
                history.Add(new AiClient.Message(entry.Role, entry.Content));
            }
        }

        private void HitogramPersistCurrent()
        {
            if (currentChat == null)
            {
                return;
            }
            currentChat.Messages.Clear();
            for (int i = 0; i < history.Count; i++)
            {
                currentChat.Messages.Add(new AiChatStore.Entry
                {
                    Role = history[i].Role,
                    Content = history[i].Content
                });
            }
            // 标题取第一条用户消息的头 20 字，比"新对话"有用。
            if (string.IsNullOrEmpty(currentChat.Title) || currentChat.Title == "新对话")
            {
                for (int i = 0; i < history.Count; i++)
                {
                    if (history[i].Role == "user" && !string.IsNullOrEmpty(history[i].Content))
                    {
                        string text = history[i].Content.Trim().Replace("\n", " ");
                        currentChat.Title = text.Length > 20 ? text.Substring(0, 20) + "…" : text;
                        break;
                    }
                }
            }
            AiChatStore.Save(currentChat);
        }

        private void RebuildTranscript()
        {
            if (transcript == null)
            {
                return;
            }
            transcript.Clear();
            for (int i = 0; i < history.Count; i++)
            {
                AiClient.Message message = history[i];
                if (message.Role == "system")
                {
                    continue;
                }
                AppendBubble(message.Role == "user" ? "你" : "AI", message.Content, false);
            }
        }

        // ── 思考强度 ───────────────────────────────────────────────────

        /// <summary>
        /// 循环切换 low → high → max → low。**官方只有这三档**
        /// （`/models` 返回的 `effort.supported_levels` 就是它们）。
        /// </summary>
        private void CycleEffort()
        {
            string current = Main.Settings == null ? string.Empty : Main.Settings.AiEffort;
            string next;
            if (string.IsNullOrEmpty(current) || current == "max")
            {
                next = "low";
            }
            else if (current == "low")
            {
                next = "high";
            }
            else
            {
                next = "max";
            }
            Main.Settings.AiEffort = next;
            Main.SaveSettings();
            RefreshEffortLabel();
        }

        private void RefreshEffortLabel()
        {
            if (effortLabel == null)
            {
                return;
            }
            Label label = effortLabel.Q<Label>();
            if (label == null)
            {
                return;
            }
            string current = Main.Settings == null ? string.Empty : Main.Settings.AiEffort;
            string name;
            switch (current)
            {
                case "low": name = "低"; break;
                case "high": name = "高"; break;
                case "max": name = "最高"; break;
                default: name = "默认"; break;
            }
            label.text = "思考：" + name;
        }

        // ── 压缩上下文 ─────────────────────────────────────────────────

        private void CompressChat()
        {
            if (currentChat == null)
            {
                SetStatus("还没有对话");
                return;
            }
            HitogramPersistCurrent();
            int before = history.Count;
            // 保留最近 4 条原文，其余压成一条摘要。
            AiChatStore.Compress(currentChat, 4);
            LoadHistoryFrom(currentChat);
            RebuildTranscript();
            HitogramPersistCurrent();
            SetStatus("已压缩 " + before + " → " + history.Count + " 条");
        }

        private void BuildTranscript()
        {
            transcript = new ScrollView(ScrollViewMode.Vertical);
            transcript.name = "AiTranscript";
            transcript.style.position = Position.Absolute;
            transcript.verticalScrollerVisibility = ScrollerVisibility.Auto;
            UiToolkitHost.MakeClipping(transcript);
            // **滚动内容必须钉死宽度。** ScrollView 的 contentContainer
            // 默认宽度随内容长，列里的 Label 于是被撑到内容宽 ——
            // 长行会一直往外长，看起来就是"字跑出框"。
            // 左栏那两个列表用的是同一个手法。
            transcript.contentContainer.style.flexShrink = 0f;
            transcript.contentContainer.style.width = Length.Percent(100f);
            // 滚轮事件进不了 UITK（取证过），每帧读原始输入喂进去。
            wheel = UiToolkitHost.MakeManualWheel(transcript, UiToolkitHost.ManualWheelStep);
            root.Add(transcript);
        }

        private void BuildInput()
        {
            input = new TextField();
            input.name = "AiInput";
            input.multiline = true;
            UiToolkitHost.StyleTextField(input);
            // 多行框和单行框的默认高度不一样，这里自己定。
            input.style.whiteSpace = WhiteSpace.Normal;
            input.style.position = Position.Absolute;
            input.pickingMode = PickingMode.Position;
            try
            {
                input.textEdition.placeholder = "问点什么…（Enter 发送）";
                input.textEdition.hidePlaceholderOnFocus = true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("AI 输入框占位文字打不上：" + exception.Message);
            }
            input.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
            {
                // Enter 发送、Shift+Enter 换行 —— 聊天框的常规约定。
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    if (!evt.shiftKey)
                    {
                        Submit();
                        evt.StopPropagation();
                    }
                }
            });
            root.Add(input);

            sendButton = new VisualElement { name = "AiSend" };
            sendButton.style.position = Position.Absolute;
            sendButton.pickingMode = PickingMode.Position;
            Pill(sendButton);
            root.Add(sendButton);

            sendLabel = new Label("发送");
            sendLabel.style.fontSize = 11f;
            sendLabel.style.color = UiTheme.Current.TextPrimary;
            sendLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            sendLabel.style.flexGrow = 1f;
            sendLabel.pickingMode = PickingMode.Ignore;
            sendButton.Add(sendLabel);

            sendButton.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                Submit();
            });
        }

        /// <summary>
        /// 定位。输入区固定在底部，消息区吃满剩下的。
        /// </summary>
        internal void SetRect(float x, float y, float w, float h)
        {
            if (root == null)
            {
                return;
            }
            root.style.left = x;
            root.style.top = y;
            root.style.width = w;
            root.style.height = h;

            float inner = Mathf.Max(40f, w - Inset * 2f);

            // 页眉两颗按钮：列表在左、新建在右。
            if (listButton != null)
            {
                listButton.style.left = Inset;
                listButton.style.top = 2f;
                listButton.style.width = 40f;
                listButton.style.height = 20f;
            }
            if (newButton != null)
            {
                newButton.style.left = Inset + inner - 40f;
                newButton.style.top = 2f;
                newButton.style.width = 40f;
                newButton.style.height = 20f;
            }
            if (statusLabel != null)
            {
                statusLabel.style.left = Inset + 44f;
                statusLabel.style.top = HeaderHeight - 6f;
                statusLabel.style.width = Mathf.Max(20f, inner - 88f);
            }

            float inputTop = h - Inset - InputHeight;

            // 工具条：贴着输入框上沿。
            float toolTop = inputTop - ToolRowHeight - Gap;
            if (effortLabel != null)
            {
                effortLabel.style.left = Inset;
                effortLabel.style.top = toolTop;
                effortLabel.style.width = 62f;
                effortLabel.style.height = ToolRowHeight;
            }
            if (compressLabel != null)
            {
                compressLabel.style.left = Inset + 68f;
                compressLabel.style.top = toolTop;
                compressLabel.style.width = 88f;
                compressLabel.style.height = ToolRowHeight;
            }

            if (transcript != null)
            {
                transcript.style.left = Inset;
                transcript.style.top = HeaderHeight + StatusHeight;
                transcript.style.width = inner;
                transcript.style.height = Mathf.Max(
                    40f, inputTop - ToolRowHeight - Gap
                        - (HeaderHeight + StatusHeight) - Gap);
            }
            if (drawer != null)
            {
                // **叠在 AI 窗上、从窗左缘滑入。**
                // 窗本身贴着屏幕最左（x=4），往左是墙 —— 所以"左拉"只能
                // 理解成"从左边滑进来"，抽屉左缘是窗内 0。
                drawer.style.left = 0f;
                drawer.style.top = 0f;
                drawer.style.width = DrawerWidth;
                drawer.style.height = h;
            }
            if (drawerList != null)
            {
                drawerList.style.left = 0f;
                drawerList.style.top = HeaderHeight;
                drawerList.style.width = DrawerWidth;
                drawerList.style.height = Mathf.Max(40f, h - HeaderHeight - Inset);
            }
            if (input != null)
            {
                input.style.left = Inset;
                input.style.top = inputTop;
                input.style.width = Mathf.Max(40f, inner - SendWidth - Gap);
                input.style.height = InputHeight;
            }
            if (sendButton != null)
            {
                sendButton.style.left = Inset + inner - SendWidth;
                sendButton.style.top = inputTop;
                sendButton.style.width = SendWidth;
                sendButton.style.height = InputHeight;
            }
        }

        // ── 每帧 ────────────────────────────────────────────────────────

        internal void Tick()
        {
            if (root == null)
            {
                return;
            }
            if (wheel != null)
            {
                wheel();
            }
            if (drawerOpen && drawerWheel != null)
            {
                drawerWheel();
            }
            EnsureCurrentChat();

            // **流式渲染**：还在跑的时候每帧看增量，有变化就重画那一段。
            if (sending)
            {
                RefreshStreaming();
            }

            AiClient.Result result;
            if (!client.Poll(out result))
            {
                return;
            }

            sending = false;
            SetSendEnabled(true);
            FinishStreaming(result.Reasoning);

            if (!result.Ok)
            {
                AppendBubble("错误", result.Text, true);
                SetStatus(string.Empty);
                return;
            }

            // **有工具调用就先执行，再自动续一轮。**
            //
            // 这是工具调用和"贴 JSON"的根本区别：模型看到执行结果之后
            // 会决定下一步 —— 可能继续调、可能修正参数、可能给出结论。
            // 不续这一轮的话，用户看到的永远是"我要去查一下"然后没下文。
            if (result.ToolCalls != null && result.ToolCalls.Count > 0)
            {
                RunToolCalls(result);
                return;
            }

            // 没有工具调用 = 这一轮就是最终回答。
            if (!string.IsNullOrEmpty(result.Text))
            {
                // **正文在流里已经显示过了**，这里只补一条落库记录。
                history.Add(new AiClient.Message("assistant", result.Text));
                TrimHistory();
                HitogramPersistCurrent();
            }
            SetStatus(string.Empty);
        }

        /// <summary>一轮工具调用的最大深度。防模型来回打转。</summary>
        private const int MaxToolRounds = 8;
        private int toolRound;

        /// <summary>
        /// 执行这一轮的工具调用，把结果作为 `tool` 消息回给模型，再发下一轮。
        /// </summary>
        private void RunToolCalls(AiClient.Result result)
        {
            toolRound++;
            if (toolRound > MaxToolRounds)
            {
                AppendBubble("提示", "工具调用轮数超限，停在这里。把回复发出来看看哪一步卡住了。", true);
                toolRound = 0;
                SetStatus(string.Empty);
                return;
            }

            EditorTimelineView timeline = overlay == null ? null : overlay.Timeline;
            EditorDecorationList decorations = overlay == null ? null : overlay.DecorationList;

            // assistant 那一轮带着 tool_calls，必须原样进历史，
            // 否则下一轮模型对不上是哪一次调用。
            // **思维链要一起进历史。** 带 tools 的请求必须回传它，
            // 否则服务端判 422（官方文档明确写了这条）。
            AiClient.Message assistantTurn =
                new AiClient.Message("assistant", result.Text ?? string.Empty)
                {
                    ToolCalls = result.ToolCalls
                };
            assistantTurn.ReasoningContent = result.Reasoning;
            history.Add(assistantTurn);

            StringBuilder summary = new StringBuilder();
            for (int i = 0; i < result.ToolCalls.Count; i++)
            {
                JObject call = result.ToolCalls[i] as JObject;
                if (call == null)
                {
                    continue;
                }
                string id = call.Value<string>("id");
                JObject function = call["function"] as JObject;
                string name = function == null ? null : function.Value<string>("name");
                string arguments = function == null ? null : function.Value<string>("arguments");

                JObject args = null;
                if (!string.IsNullOrEmpty(arguments))
                {
                    try
                    {
                        args = JObject.Parse(arguments);
                    }
                    catch (Exception exception)
                    {
                        Main.Logger.Log("[Ai] 工具参数解析失败 " + name + "：" + exception.Message);
                    }
                }

                string output = AiTools.Invoke(name, args, overlay, timeline, decorations);
                history.Add(new AiClient.Message("tool", output, id));

                summary.AppendLine("• " + (name ?? "?") + " → " + Shorten(output, 80));
            }

            HitogramPersistCurrent();

            // **状态行告诉用户在干活**，不然循环几轮界面像卡住。
            SetStatus("执行中（第 " + toolRound + " 轮）");

            // 续发下一轮。
            List<AiClient.Message> next = BuildMessages(null);
            sending = true;
            SetSendEnabled(false);
            BeginStreaming();
            if (!client.Send(Main.Settings.AiBaseUrl, Main.Settings.AiApiKey,
                    Main.Settings.AiModel, Main.Settings.AiEffort, next, AiTools.Schema()))
            {
                sending = false;
                SetSendEnabled(true);
                FinishStreaming(null);
                SetStatus(string.Empty);
                AppendBubble("提示", "续发失败（上一轮还没收完）", true);
            }
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            text = text.Replace("\n", " ");
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        // ── 流式显示 ───────────────────────────────────────────────────

        /// <summary>当前这一轮的两个气泡：思考（可折叠）+ 正文。</summary>
        private VisualElement reasoningBox;
        private Label reasoningLabel;
        private Label reasoningToggle;
        private bool reasoningExpanded;
        private VisualElement answerBox;
        private Label answerLabel;
        private string shownReasoning = string.Empty;
        private string shownAnswer = string.Empty;

        /// <summary>
        /// 开一轮新的流：先建「思考」和「正文」两个气泡，内容随增量长。
        ///
        /// **思考那块默认折叠**，标题行只显示一个字数和一行摘要 ——
        /// 思维链常常比正文长好几倍，默认展开会把正文挤到屏幕外。
        /// </summary>
        private void BeginStreaming()
        {
            if (transcript == null)
            {
                return;
            }
            shownReasoning = string.Empty;
            shownAnswer = string.Empty;
            reasoningExpanded = false;

            reasoningBox = MakeStreamBubble("思考");
            reasoningToggle = reasoningBox.Q<Label>("StreamHead");
            reasoningBox.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                reasoningExpanded = !reasoningExpanded;
                if (reasoningLabel != null)
                {
                    reasoningLabel.style.display = reasoningExpanded
                        ? DisplayStyle.Flex : DisplayStyle.None;
                }
            });

            reasoningLabel = new Label(string.Empty);
            // **思考内容也是 Markdown。** 开富文本，`**加粗**` 和反引号
            // 那类标记才会被解释，而不是原样显示一堆星号。
            reasoningLabel.enableRichText = true;
            reasoningLabel.style.fontSize = 10f;
            reasoningLabel.style.color = UiTheme.Current.TextMuted;
            reasoningLabel.style.whiteSpace = WhiteSpace.Normal;
            // minWidth 0 + overflow hidden：长行必须能在框内折下去，
            // 而不是把父容器撑宽。
            reasoningLabel.style.minWidth = 0f;
            reasoningLabel.style.overflow = Overflow.Hidden;
            reasoningLabel.style.display = DisplayStyle.None;
            reasoningLabel.pickingMode = PickingMode.Ignore;
            reasoningBox.Add(reasoningLabel);

            answerBox = MakeStreamBubble("AI");
            answerLabel = answerBox.Q<Label>("StreamBody");
        }

        /// <summary>滚到底。流式输出时每来一段就跟一次，否则要手动拖。</summary>
        private void ScrollToBottom()
        {
            if (transcript != null)
            {
                transcript.scrollOffset = new Vector2(0f, float.MaxValue);
            }
        }

        /// <summary>建一个流式气泡：顶部一行标题 + 正文 Label。</summary>
        private VisualElement MakeStreamBubble(string head)
        {
            VisualElement bubble = new VisualElement();
            // **占满可用宽。** 让它按内容宽的话，长行会顶出滚动区。
            bubble.style.width = Length.Percent(100f);
            bubble.style.marginBottom = 8f;
            bubble.style.paddingLeft = 8f;
            bubble.style.paddingRight = 8f;
            bubble.style.paddingTop = 6f;
            bubble.style.paddingBottom = 6f;
            bubble.style.backgroundColor = UiTheme.Current.PillFill;
            float radius = 8f;
            bubble.style.borderTopLeftRadius = radius;
            bubble.style.borderTopRightRadius = radius;
            bubble.style.borderBottomLeftRadius = radius;
            bubble.style.borderBottomRightRadius = radius;

            Label title = new Label(head);
            title.name = "StreamHead";
            title.style.fontSize = 10f;
            title.style.color = UiTheme.Current.TextMuted;
            title.pickingMode = PickingMode.Ignore;
            bubble.Add(title);

            Label body = new Label(string.Empty);
            body.name = "StreamBody";
            body.enableRichText = true;
            body.style.fontSize = 11.5f;
            body.style.color = UiTheme.Current.TextPrimary;
            body.style.whiteSpace = WhiteSpace.Normal;
            body.style.minWidth = 0f;
            body.style.overflow = Overflow.Hidden;
            body.pickingMode = PickingMode.Ignore;
            bubble.Add(body);

            transcript.Add(bubble);
            transcript.scrollOffset = new Vector2(0f, float.MaxValue);
            return bubble;
        }

        /// <summary>每帧把增量写进气泡。**只在变了才动**，否则每帧重排一次。</summary>
        private void RefreshStreaming()
        {
            string reasoning = client.StreamReasoning;
            string answer = client.StreamContent;

            if (reasoningBox == null && (reasoning.Length > 0 || answer.Length > 0))
            {
                BeginStreaming();
            }

            if (reasoning != shownReasoning)
            {
                shownReasoning = reasoning;
                if (reasoningLabel != null)
                {
                    reasoningLabel.text = AiMarkdown.ToRichText(reasoning);
                }
                if (reasoningToggle != null)
                {
                    reasoningToggle.text = "思考（" + reasoning.Length + " 字）"
                        + (reasoningExpanded ? "　▾" : "　▸");
                }
                ScrollToBottom();
            }
            if (answer != shownAnswer)
            {
                shownAnswer = answer;
                if (answerLabel != null)
                {
                    answerLabel.text = AiMarkdown.ToRichText(answer);
                }
                ScrollToBottom();
            }
        }

        /// <summary>这一轮收口：把思考块换成"总结 + 正文"的静态样子。</summary>
        private void FinishStreaming(string reasoning)
        {
            if (reasoningBox != null)
            {
                // **正文已经落在 answerBox 里了**，思考块留着可折叠。
                if (string.IsNullOrEmpty(shownReasoning) && !string.IsNullOrEmpty(reasoning))
                {
                    reasoningLabel.text = AiMarkdown.ToRichText(reasoning);
                    if (reasoningToggle != null)
                    {
                        reasoningToggle.text = "思考（" + reasoning.Length + " 字）　▸";
                    }
                }
            }

            // 收口后清引用 —— 下一轮重建。
            reasoningBox = null;
            reasoningLabel = null;
            reasoningToggle = null;
            answerBox = null;
            answerLabel = null;
            shownReasoning = string.Empty;
            shownAnswer = string.Empty;
        }

        // ── 发送 ────────────────────────────────────────────────────────

        private void Submit()
        {
            if (root == null || sending)
            {
                return;
            }

            string text = input == null ? null : input.value;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            Settings settings = Main.Settings;
            if (settings == null || string.IsNullOrEmpty(settings.AiApiKey))
            {
                AppendBubble("提示",
                    "还没填 API key。去设置窗口 → AI，把 key 填进去再来。", true);
                return;
            }

            string question = text.Trim();
            input.SetValueWithoutNotify(string.Empty);
            AppendBubble("你", question, false);
            history.Add(new AiClient.Message("user", question));
            TrimHistory();
            HitogramPersistCurrent();

            List<AiClient.Message> messages = BuildMessages(question);
            sending = true;
            toolRound = 0;
            SetSendEnabled(false);
            SetStatus("思考中…");
            // **每轮开头先建两个空气泡**，增量才有地方落。
            BeginStreaming();

            bool started = client.Send(settings.AiBaseUrl, settings.AiApiKey,
                settings.AiModel, settings.AiEffort, messages, AiTools.Schema());
            if (!started)
            {
                sending = false;
                SetSendEnabled(true);
                SetStatus(string.Empty);
                // 流开过头但它没真发出去 —— 把那两个空气泡收掉，
                // 否则它们会一直挂在消息列表底部。
                FinishStreaming(null);
                AppendBubble("提示", "上一个请求还没返回，等一下。", true);
            }
        }

        /// <summary>
        /// 拼这一轮要发的东西：系统提示词 + 历史 + 当前上下文 + 新问题。
        ///
        /// **上下文放在最靠近问题的地方**（系统提示词之后、user 之前），
        /// 因为「当前选中事件」每轮都可能在变 —— 放在历史里会让 AI 看到
        /// 一堆过期的参数。
        /// </summary>
        private List<AiClient.Message> BuildMessages(string question)
        {
            List<AiClient.Message> messages = new List<AiClient.Message>();

            string system = BuildSystemPrompt();
            messages.Add(new AiClient.Message("system", system));

            // **历史整段都带上**（包括 tool 角色和带 tool_calls 的 assistant）。
            // 少发一部分会让模型对不上哪次调用回了什么。
            for (int i = 0; i < history.Count; i++)
            {
                messages.Add(history[i]);
            }

            // 续轮（question 为空）时**不再重发上下文** —— 那一轮的
            // 上下文已经在工具结果里了，重发只会再花 token。
            if (!string.IsNullOrEmpty(question))
            {
                string context = BuildContextBlock();
                if (!string.IsNullOrEmpty(context))
                {
                    messages.Add(new AiClient.Message("user",
                        "【以下是当前工作台的实时状态，供你回答时参考】\n" + context));
                    messages.Add(new AiClient.Message("assistant", "收到，我已了解当前状态。"));
                }
                messages.Add(new AiClient.Message("user", question));
            }

            return messages;
        }

        private string BuildSystemPrompt()
        {
            // **工具调用版提示词。** 不再要求 AI 在回复里贴 JSON ——
            // 它通过 tools 参数直接调，结果再由系统回给它。
            string text = string.Join("\n", new[]
            {
                "你是《冰与火之舞》谱面编辑器（ADOFAI Editor Studio）里的助手。",
                "回答用中文，简洁。不确定的地方明说，不要编造参数名或事件名。",
                "",
                "## 你有一整套工具，可以直接操作谱面",
                "改参数、增删事件、改事件所在格、复制粘贴事件块、选中、撤销重做、",
                "跳转播放头、查事件、改装饰物 —— 都在工具列表里。",
                "",
                "**先查后改**：动手前如果不确定某条事件存不存在、参数叫什么，",
                "先用 list_events / find_events 查一遍，再改。别凭印象写。",
                "",
                "改完可以撤销，所以可以先做再报告 —— 但**每一步都要说清你改了什么**，",
                "用户要能对上号。",
                "",
                "## 事件怎么指代",
                "「格号 + 类型 + 序号」：floor 是格号，type 是事件类型名，",
                "ordinal 是同一格同一类型里的第几个（从 1 起，一般填 1）。",
                "",
                "## 不要做的事",
                "不要一次改几十条然后只说「已优化」——分批做，每批说清楚动的是什么。",
                "用户说「我要看看」时只给建议，不要动手。"
            });
            text += AiSkillStore.BuildPromptBlock(SkillBudget);
            return text;
        }

        private string BuildContextBlock()
        {
            Settings settings = Main.Settings;
            if (settings == null || !settings.AiSendChartSummary)
            {
                return string.Empty;
            }

            string summary = AiContext.BuildSummary(overlay);
            string selection = AiContext.BuildSelection(
                overlay == null ? null : overlay.PropertyPanel);

            if (string.IsNullOrEmpty(selection))
            {
                return summary;
            }
            return summary + "\n" + selection;
        }

        /// <summary>
        /// 截掉过老的历史。**只能从「安全边界」切。**
        ///
        /// 工具调用有硬性配对要求：带 `tool_calls` 的 assistant 消息，
        /// 后面必须紧跟它对应的 `tool` 消息。从头部无脑删会把这一对
        /// 拆散一半 —— 服务端立刻回 422 Unprocessable Entity，
        /// 表现出来就是「发什么都没反应」。
        ///
        /// 所以删的条件是**同时满足**：
        ///   1. 删掉之后的第一条不是 `tool`
        ///   2. 删掉之后的第一条不是那种「后面还跟着 tool」的 assistant
        /// 否则往后多删一条再试。
        /// </summary>
        private void TrimHistory()
        {
            while (history.Count > MaxHistory)
            {
                history.RemoveAt(0);

                // 继续往后切，直到切在一个安全位置上。
                int guard = 0;
                while (history.Count > 0 && IsUnsafeHead() && guard < 8)
                {
                    history.RemoveAt(0);
                    guard++;
                }
            }
        }

        /// <summary>历史的第一条是不是「切在这儿会坏」。</summary>
        private bool IsUnsafeHead()
        {
            if (history.Count == 0)
            {
                return false;
            }
            AiClient.Message head = history[0];

            // ① 第一条是 tool —— 它的发起者已经被删掉了。
            if (string.Equals(head.Role, "tool", System.StringComparison.Ordinal))
            {
                return true;
            }

            // ② 第一条是带 tool_calls 的 assistant，但它的 tool 回复
            //    也在它自己后面 —— 那种其实安全（配对完整）。
            //    真正不安全的是「assistant 带 tool_calls 却在历史里找不到
            //    对应的 tool」。这里靠下面那个统计判断。
            if (head.ToolCalls != null && head.ToolCalls.Count > 0
                && !AllToolsAnswered(head))
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// 这条 assistant 发出的每个 tool_call，后面都有对应的 tool 回复吗。
        /// </summary>
        private bool AllToolsAnswered(AiClient.Message assistant)
        {
            for (int c = 0; c < assistant.ToolCalls.Count; c++)
            {
                Newtonsoft.Json.Linq.JObject call =
                    assistant.ToolCalls[c] as Newtonsoft.Json.Linq.JObject;
                string id = call == null ? null : call.Value<string>("id");
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }
                bool answered = false;
                for (int i = 1; i < history.Count; i++)
                {
                    if (string.Equals(history[i].Role, "tool", System.StringComparison.Ordinal)
                        && string.Equals(history[i].ToolCallId, id, System.StringComparison.Ordinal))
                    {
                        answered = true;
                        break;
                    }
                }
                if (!answered)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 第一次打开时建（或恢复最近一个）对话。
        ///
        /// **只在 currentChat 为空时跑一次** —— 之后由用户点「新建」
        /// 或从抽屉里选。每帧都重建会把正在聊的东西冲掉。
        /// </summary>
        private void EnsureCurrentChat()
        {
            if (currentChat != null)
            {
                return;
            }
            List<AiChatStore.Chat> chats = AiChatStore.List();
            if (chats.Count > 0)
            {
                currentChat = chats[0];
            }
            else
            {
                currentChat = AiChatStore.Create();
                AiChatStore.Save(currentChat);
            }
            LoadHistoryFrom(currentChat);
            RebuildTranscript();
        }

        // ── 显示 ────────────────────────────────────────────────────────

        private void AppendBubble(string who, string text, bool isError)
        {
            if (transcript == null)
            {
                return;
            }

            VisualElement bubble = new VisualElement();
            bubble.style.width = Length.Percent(100f);
            bubble.style.marginBottom = 8f;
            bubble.style.paddingLeft = 8f;
            bubble.style.paddingRight = 8f;
            bubble.style.paddingTop = 6f;
            bubble.style.paddingBottom = 6f;
            // 消息是**纯填充圆角块**，无描边 —— 和列表面同一套语言。
            bubble.style.backgroundColor = isError
                ? UiTheme.Current.FeedbackDangerHover
                : UiTheme.Current.PillFill;
            float radius = 8f;
            bubble.style.borderTopLeftRadius = radius;
            bubble.style.borderTopRightRadius = radius;
            bubble.style.borderBottomLeftRadius = radius;
            bubble.style.borderBottomRightRadius = radius;
            bubble.pickingMode = PickingMode.Ignore;

            Label whoLabel = new Label(who);
            whoLabel.style.fontSize = 10f;
            whoLabel.style.color = UiTheme.Current.TextMuted;
            whoLabel.pickingMode = PickingMode.Ignore;
            bubble.Add(whoLabel);

            Label body = new Label(AiMarkdown.ToRichText(text ?? string.Empty));
            body.enableRichText = true;
            body.style.fontSize = 11.5f;
            body.style.color = isError
                ? UiTheme.Current.TextPrimary : UiTheme.Current.TextPrimary;
            // **必须允许换行**：AI 回复是多行的，NoWrap 会把整段挤成一行。
            body.style.whiteSpace = WhiteSpace.Normal;
            body.pickingMode = PickingMode.Ignore;
            bubble.Add(body);

            transcript.Add(bubble);
            // 滚到底：新消息永远在最下面。
            transcript.scrollOffset = new Vector2(0f, float.MaxValue);
        }

        private void SetSendEnabled(bool enabled)
        {
            if (sendButton == null)
            {
                return;
            }
            // **不给它涂灰。** 灰底读起来像"坏了"，实际只是"在跑"。
            // 只把字换掉，颜色不动。
            sendButton.style.backgroundColor = enabled
                ? UiTheme.Current.PillSelectedFill : UiTheme.Current.PillFillSubtle;
            if (sendLabel != null)
            {
                sendLabel.text = enabled ? "发送" : "…";
            }
        }

        private void SetStatus(string text)
        {
            if (statusLabel != null)
            {
                statusLabel.text = text ?? string.Empty;
            }
        }

        // ── 收口 ────────────────────────────────────────────────────────

        internal void Destroy()
        {
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            root = null;
            transcript = null;
            input = null;
            sendButton = null;
            sendLabel = null;
            statusLabel = null;
            listButton = null;
            newButton = null;
            effortLabel = null;
            compressLabel = null;
            drawer = null;
            drawerList = null;
            drawerWheel = null;
            drawerOpen = false;
            reasoningBox = null;
            reasoningLabel = null;
            reasoningToggle = null;
            answerBox = null;
            answerLabel = null;
            wheel = null;
            currentChat = null;
            history.Clear();
            overlay = null;
        }

        private static void Pill(VisualElement element)
        {
            float radius = 8f;
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }

        private static void ApplyModuleOutline(VisualElement element)
        {
            float radius = UiRadius.Lg;
            // **必须填底。** 只画描边的话这两条栏是透空的 ——
            // 背后是游戏画面，字直接浮在上面读不清，而且和右侧
            // 那几块有底的面板不成一套。
            element.style.backgroundColor = UiTheme.Current.SurfacePanel;
            Color color = UiTheme.Current.ModuleBorder;
            element.style.borderLeftWidth = 1f;
            element.style.borderRightWidth = 1f;
            element.style.borderTopWidth = 1f;
            element.style.borderBottomWidth = 1f;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }
    }
}
