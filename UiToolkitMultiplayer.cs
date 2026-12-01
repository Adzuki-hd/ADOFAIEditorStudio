using System;
using System.Collections.Generic;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio.Multiplayer
{
    /// <summary>
    /// 联机面板的 **UI Toolkit 版**：开房 / 加入 / 成员表 / 同步按钮。
    ///
    /// 和 uGUI 版（MultiplayerPanel.cs）并存：这边建不出来就返回 false，
    /// 调用方退回那边。**会话逻辑一行没动** —— 所有网络动作仍然走
    /// MultiplayerSession 的静态入口，这里只负责把状态画出来、把点击转过去。
    ///
    /// 几条从 uGUI 版继承下来的规矩：
    ///
    /// 1. **会话必须每帧驱动，跟面板开没开着无关。** 关掉面板不等于断开联机；
    ///    网络读线程一直在收，主线程不取队列只进不出。所以 Tick 无条件调
    ///    MultiplayerSession.Tick()，界面刷新才看可见性。
    ///
    /// 2. **错误和端口提示共用开房那一行右边。** 有错误显示错误，没有才显示
    ///    端口 —— 两者同时显示会叠在一起。
    ///
    /// 3. **成员表变了才重建。** 用指纹（人数 + 每人 Id 和名字的哈希）比对，
    ///    每帧重建那些元素是白烧。
    /// 
    /// 4. **打开时关掉 uGUI 射线**（按 owner 记账，见 UiToolkitHost）。
    /// </summary>
    internal sealed class UiToolkitMultiplayerPanel
    {
        // ── 面板尺寸：照抄 uGUI 版 ──────────────────────────────
        private const float PanelWidth = 560f;
        private const float PanelHeight = 520f;
        private const float Pad = 20f;
        private const float RowHeight = 34f;
        private const float Gap = 10f;
        private const float MemberRowHeight = 30f;
        private const int MaxMemberRows = 8;

        private const string OwnerKey = "Multiplayer";

        private EditorStudioOverlay overlay;
        private VisualElement layer;
        private VisualElement card;
        private VisualElement hostGroup;
        private VisualElement joinGroup;
        private VisualElement memberGroup;
        private TextField nameField;
        private TextField portField;
        private TextField addressField;
        private Label pickLabel;
        private Label portLabel;
        private Label statusLabel;
        private readonly List<Label> memberLabels = new List<Label>();
        private int lastMemberFingerprint = -1;
        private bool built;

        internal bool IsBuilt { get { return built && layer != null; } }

        internal bool IsVisible
        {
            get { return layer != null && layer.style.display == DisplayStyle.Flex; }
        }

        // ── 建立 ────────────────────────────────────────────────

        /// <summary>建。宿主拿不到返回 false，调用方退回 uGUI 版。</summary>
        internal bool Build(EditorStudioOverlay owner)
        {
            if (built)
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
                this.overlay = owner;

                // 遮罩：压暗后面的工作台，也顺手吃掉点击。点它关面板。
                layer = new VisualElement { name = "MultiplayerLayer" };
                layer.style.position = Position.Absolute;
                layer.style.left = 0f;
                layer.style.right = 0f;
                layer.style.top = 0f;
                layer.style.bottom = 0f;
                layer.style.backgroundColor = new Color(0f, 0f, 0f, 0.55f);
                layer.style.alignItems = Align.Center;
                layer.style.justifyContent = Justify.Center;
                layer.style.display = DisplayStyle.None;
                layer.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    if (evt.target == layer)
                    {
                        SetVisible(false);
                    }
                });
                host.Add(layer);

                card = new VisualElement { name = "MultiplayerCard" };
                card.style.width = PanelWidth;
                card.style.height = PanelHeight;
                // 联机卡片是独立窗口，必须有实底。
                card.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
                Round(card, 12f);
                Border(card, UiTheme.Current.ModuleBorder);
                card.style.flexDirection = FlexDirection.Column;
                // 卡片自己的点击不再往外冒，免得被遮罩当成「点空白」。
                card.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    evt.StopPropagation();
                });
                layer.Add(card);

                BuildTitleRow();
                BuildIdentityRows();
                BuildHostRow();
                BuildJoinRow();
                BuildMemberGroup();

                built = true;
                UiToolkitHost.Log("联机面板（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建联机面板失败：" + exception);
                Destroy();
                return false;
            }
        }

        private void BuildTitleRow()
        {
            VisualElement row = new VisualElement { name = "TitleRow" };
            row.style.height = 52f;
            row.style.flexShrink = 0f;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = Pad + 4f;
            row.style.paddingRight = Pad;
            card.Add(row);

            Label title = new Label("联机做谱");
            title.style.fontSize = 16f;
            title.style.color = UiTheme.Current.TextPrimary;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.flexGrow = 1f;
            title.style.whiteSpace = WhiteSpace.NoWrap;
            row.Add(title);

            Label close = new Label("×");
            close.style.fontSize = 20f;
            close.style.color = UiTheme.Current.TextMuted;
            close.style.width = 30f;
            close.style.height = 30f;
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
            close.RegisterCallback<MouseDownEvent>(delegate { SetVisible(false); });
            row.Add(close);
        }

        /// <summary>身份：名字 + 端口。开房和加入都要用，所以放最上面共用。</summary>
        private void BuildIdentityRows()
        {
            VisualElement nameRow = MakeRow(Pad + 4f, Pad, 0f);
            nameRow.Add(MakeCaption("名字", 56f));
            nameField = MakeField("给自己起个名字", 0f);
            nameField.style.flexGrow = 1f;
            nameRow.Add(nameField);

            VisualElement portRow = MakeRow(Pad + 4f, Pad, Gap);
            portRow.Add(MakeCaption("端口", 56f));
            portField = MakeField(MultiplayerPanel.DefaultPort.ToString(), 96f);
            portField.style.flexShrink = 0f;
            portRow.Add(portField);

            Label hint = new Label("开房用这个端口；加入时地址里没写端口也用它");
            hint.style.fontSize = 11f;
            hint.style.color = UiTheme.Current.TextMuted;
            hint.style.marginLeft = 8f;
            hint.style.flexGrow = 1f;
            hint.style.whiteSpace = WhiteSpace.NoWrap;
            portRow.Add(hint);
        }

        /// <summary>未联机那一组：开房按钮 + 右边那块「错误 / 端口」共用的位置。</summary>
        private void BuildHostRow()
        {
            hostGroup = MakeRow(Pad + 4f, Pad, Gap);

            hostGroup.Add(MakeButton("开房", 120f, 34f, delegate { DoHost(); }));

            // **错误和端口提示共用同一块地方。** 有错误显示错误（比如
            // 「先打开一张谱面再开房」），没有才显示端口 —— 同时显示会叠。
            VisualElement slot = new VisualElement { name = "HostHint" };
            slot.style.flexGrow = 1f;
            slot.style.marginLeft = 10f;
            slot.style.height = 34f;
            slot.style.justifyContent = Justify.Center;
            hostGroup.Add(slot);

            pickLabel = new Label(string.Empty);
            pickLabel.style.fontSize = 13f;
            pickLabel.style.color = UiTheme.Current.FeedbackDanger;
            pickLabel.style.whiteSpace = WhiteSpace.Normal;
            pickLabel.style.display = DisplayStyle.None;
            slot.Add(pickLabel);

            portLabel = new Label(string.Empty);
            portLabel.style.fontSize = 13f;
            portLabel.style.color = UiTheme.Current.TextMuted;
            portLabel.style.whiteSpace = WhiteSpace.Normal;
            slot.Add(portLabel);
        }

        private void BuildJoinRow()
        {
            joinGroup = MakeRow(Pad + 4f, Pad, Gap);

            addressField = MakeField("主机地址，如 192.168.1.5:7777", 0f);
            addressField.style.flexGrow = 1f;
            joinGroup.Add(addressField);

            VisualElement join = MakeButton("加入", 90f, 34f, delegate { DoJoin(); });
            join.style.marginLeft = 10f;
            joinGroup.Add(join);
        }

        /// <summary>已联机那一组：状态行 + 成员表 + 两个按钮。</summary>
        private void BuildMemberGroup()
        {
            memberGroup = new VisualElement { name = "MemberGroup" };
            memberGroup.style.marginLeft = Pad + 4f;
            memberGroup.style.marginRight = Pad;
            memberGroup.style.flexGrow = 1f;
            memberGroup.style.minHeight = 0f;
            memberGroup.style.flexDirection = FlexDirection.Column;
            memberGroup.style.display = DisplayStyle.None;
            card.Add(memberGroup);

            statusLabel = new Label(string.Empty);
            statusLabel.style.fontSize = 13f;
            statusLabel.style.color = UiTheme.Current.TextMuted;
            statusLabel.style.whiteSpace = WhiteSpace.Normal;
            statusLabel.style.marginTop = 6f;
            statusLabel.style.marginBottom = 6f;
            memberGroup.Add(statusLabel);

            for (int i = 0; i < MaxMemberRows; i++)
            {
                Label member = new Label(string.Empty);
                member.name = "Member" + i;
                member.style.height = 24f;
                member.style.fontSize = 12.5f;
                member.style.color = UiTheme.Current.TextSecondary;
                member.style.whiteSpace = WhiteSpace.NoWrap;
                member.style.display = DisplayStyle.None;
                memberGroup.Add(member);
                memberLabels.Add(member);
            }

            VisualElement buttons = new VisualElement { name = "MemberButtons" };
            buttons.style.flexDirection = FlexDirection.Row;
            buttons.style.marginTop = 10f;
            buttons.style.flexShrink = 0f;
            memberGroup.Add(buttons);

            // **没有「推送谱面」按钮。** 改值走增量、结构改动自动整份推。
            // 保留「重新同步」：两边真分叉了，拿房主那份覆盖回来是唯一的修法。
            VisualElement pull = MakeButton("重新同步", 120f, 32f,
                delegate { MultiplayerSession.PullChart(); });
            pull.style.marginRight = 10f;
            buttons.Add(pull);
            // 「断开」会中断联机 —— 走危险变体，和「重新同步」区分开。
            buttons.Add(MakeButton("断开", 90f, 32f, UiButtonVariant.Danger,
                delegate { MultiplayerSession.Stop(); }));
        }

        // ── 小零件 ──────────────────────────────────────────────

        /// <summary>一行：横向、高 RowHeight（34）、两侧内缩由调用方给。</summary>
        private VisualElement MakeRow(float left, float right, float top)
        {
            VisualElement row = new VisualElement();
            row.style.height = RowHeight;
            row.style.flexShrink = 0f;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginLeft = left - Pad;
            row.style.marginRight = right - Pad;
            row.style.marginTop = top;
            card.Add(row);
            return row;
        }

        private static Label MakeCaption(string text, float width)
        {
            Label label = new Label(text);
            label.style.fontSize = 13f;
            label.style.color = UiTheme.Current.TextSecondary;
            label.style.width = width;
            label.style.flexShrink = 0f;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            return label;
        }

        /// <summary>
        /// 一个输入框。
        ///
        /// **样式统一走 `UiToolkitHost.StyleTextField`**：没有主题样式表时
        /// TextField 是「空的」—— 没背景没描边没文字色，看上去就是一行黑字
        /// 飘在深色面板上（技能第 6 条）。这里只补高度、圆角和描边。
        /// </summary>
        private TextField MakeField(string placeholder, float width)
        {
            TextField field = new TextField();
            UiToolkitHost.StyleTextField(field);
            field.style.height = 34f;
            if (width > 0f)
            {
                field.style.width = width;
            }
            try
            {
                field.textEdition.placeholder = placeholder;
                field.textEdition.hidePlaceholderOnFocus = true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("联机面板占位文字打不上去：" + exception.Message);
            }
            return field;
        }

        /// <summary>
        /// 联机面板的小按钮。外观与状态矩阵交给
        /// <see cref="UiButtonSkin"/>，这里只管尺寸和字号 ——
        /// 和弹窗那颗的差别只有 12.5 号字、34 高。
        /// </summary>
        private static VisualElement MakeButton(string text, float width, float height,
            Action onClick)
        {
            return MakeButton(text, width, height, UiButtonVariant.Secondary, onClick);
        }

        private static VisualElement MakeButton(string text, float width, float height,
            UiButtonVariant variant, Action onClick)
        {
            VisualElement box = new VisualElement { name = "Button_" + text };
            box.style.width = width;
            box.style.height = height;
            box.style.flexShrink = 0f;
            Round(box, UiRadius.Sm);
            box.pickingMode = PickingMode.Position;
            box.style.flexDirection = FlexDirection.Row;
            box.style.alignItems = Align.Center;
            box.style.justifyContent = Justify.Center;
            Border(box, UiTheme.Current.ModuleBorder);

            Label label = new Label(text);
            label.style.fontSize = 12.5f;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.pickingMode = PickingMode.Ignore;
            box.Add(label);

            UiButtonSkin.Attach(box, variant, onClick);
            return box;
        }

        // ── 显隐 ────────────────────────────────────────────────

        internal void Toggle()
        {
            SetVisible(!IsVisible);
        }

        internal void SetVisible(bool value)
        {
            if (layer == null)
            {
                return;
            }

            layer.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
            if (value)
            {
                layer.BringToFront();
                // 挡住底下的 uGUI，否则点在空白处会穿透到工作台上。
                UiToolkitHost.SetBlocksNativeInput(OwnerKey, true);
                if (nameField != null && Main.Settings != null)
                {
                    nameField.SetValueWithoutNotify(Main.Settings.MultiplayerName ?? string.Empty);
                }
                if (addressField != null && Main.Settings != null)
                {
                    addressField.SetValueWithoutNotify(Main.Settings.MultiplayerAddress ?? string.Empty);
                }
                if (portField != null)
                {
                    int saved = Main.Settings == null ? 0 : Main.Settings.MultiplayerPort;
                    // 0 表示还没设置过，回落到默认端口。
                    portField.SetValueWithoutNotify(
                        (saved >= 1 && saved <= 65535 ? saved : MultiplayerPanel.DefaultPort).ToString());
                }
                // 打开时成员表指纹强制失效，下一次 Tick 一定重画一遍。
                lastMemberFingerprint = -1;
                Refresh();
            }
            else
            {
                UiToolkitHost.SetBlocksNativeInput(OwnerKey, false);
            }
        }

        // ── 每帧 ────────────────────────────────────────────────

        /// <summary>
        /// 会话每帧驱动一次。**跟面板开没开着无关** —— 关掉面板不等于断开联机。
        /// 界面刷新只在可见时做：关着没人看，每帧刷那些 Label 是白烧。
        /// </summary>
        internal void Tick()
        {
            if (!built)
            {
                return;
            }
            MultiplayerSession.Tick();
            if (IsVisible)
            {
                Refresh();
            }
        }

        private void Refresh()
        {
            bool active = MultiplayerSession.IsActive;

            if (hostGroup != null)
            {
                hostGroup.style.display = active ? DisplayStyle.None : DisplayStyle.Flex;
            }
            if (joinGroup != null)
            {
                joinGroup.style.display = active ? DisplayStyle.None : DisplayStyle.Flex;
            }
            if (memberGroup != null)
            {
                memberGroup.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            }

            string offlineError = active ? null : MultiplayerSession.LastError;
            bool showError = !string.IsNullOrEmpty(offlineError);

            if (pickLabel != null)
            {
                pickLabel.style.display = showError ? DisplayStyle.Flex : DisplayStyle.None;
                if (showError)
                {
                    pickLabel.text = offlineError;
                }
            }

            if (portLabel != null)
            {
                portLabel.style.display = showError ? DisplayStyle.None : DisplayStyle.Flex;
                // 没在联机时显示「用哪个端口开房」，联机后显示实际监听端口。
                portLabel.text = active && MultiplayerSession.Role == MultiplayerRole.Host
                    ? "监听端口 " + MultiplayerSession.ListenPort + "（把它配到内网穿透上）"
                    : "端口 " + CurrentPortOrEmpty();
            }

            if (statusLabel != null)
            {
                string status = MultiplayerSession.StatusText;
                string error = MultiplayerSession.LastError;
                string media = MultiplayerSession.MediaStatus;

                // 媒体进度优先显示：它是**正在发生的事**，而 StatusText
                // 是上一件事的结果。传音乐/贴图时用户最需要知道的就是进度。
                if (!string.IsNullOrEmpty(media))
                {
                    statusLabel.text = media;
                    statusLabel.style.color = UiTheme.Current.TextMuted;
                }
                else
                {
                    statusLabel.text = string.IsNullOrEmpty(error) ? (status ?? string.Empty) : error;
                    statusLabel.style.color = string.IsNullOrEmpty(error)
                        ? UiTheme.Current.TextMuted : UiTheme.Current.FeedbackDanger;
                }
            }

            RefreshMembers();
        }

        private void RefreshMembers()
        {
            ICollection<PeerInfo> members = MultiplayerSession.Members;

            int fingerprint = members.Count;
            foreach (PeerInfo peer in members)
            {
                unchecked
                {
                    fingerprint = fingerprint * 31 + peer.Id;
                    fingerprint = fingerprint * 31 + (peer.Name == null ? 0 : peer.Name.GetHashCode());
                }
            }
            if (fingerprint == lastMemberFingerprint)
            {
                return;
            }
            lastMemberFingerprint = fingerprint;

            int index = 0;
            foreach (PeerInfo peer in members)
            {
                if (index >= memberLabels.Count)
                {
                    break;
                }
                Label row = memberLabels[index++];
                row.style.display = DisplayStyle.Flex;
                row.text = peer.Name + (peer.IsHost ? "（主机）" : string.Empty);
            }
            for (int i = index; i < memberLabels.Count; i++)
            {
                memberLabels[i].style.display = DisplayStyle.None;
            }
        }

        // ── 交互 ────────────────────────────────────────────────

        private void DoHost()
        {
            SaveIdentity();
            // 端口从输入框读，默认就是 DefaultPort —— 不能随机，
            // 端口一随机，主机每次开房都得回内网穿透控制台改隧道配置。
            MultiplayerSession.StartHosting(CurrentName(), CurrentPort());
            Refresh();
        }

        private void DoJoin()
        {
            SaveIdentity();

            string address = addressField == null ? string.Empty : (addressField.value ?? string.Empty);
            if (string.IsNullOrWhiteSpace(address))
            {
                return;
            }

            string host = address.Trim();
            int port = CurrentPort();
            int colon = host.LastIndexOf(':');
            if (colon > 0)
            {
                int parsed;
                if (int.TryParse(host.Substring(colon + 1), out parsed)
                    && parsed >= 1 && parsed <= 65535)
                {
                    port = parsed;
                    host = host.Substring(0, colon);
                }
            }

            MultiplayerSession.JoinHost(CurrentName(), host, port);
            Refresh();
        }

        private string CurrentPortOrEmpty()
        {
            return portField == null ? string.Empty : (portField.value ?? string.Empty);
        }

        /// <summary>端口框里的端口。空着或填了非法值就回落默认端口。</summary>
        private int CurrentPort()
        {
            string typed = portField == null ? string.Empty : (portField.value ?? string.Empty);
            int parsed;
            if (!string.IsNullOrWhiteSpace(typed)
                && int.TryParse(typed.Trim(), out parsed)
                && parsed >= 1 && parsed <= 65535)
            {
                return parsed;
            }
            return MultiplayerPanel.DefaultPort;
        }

        private string CurrentName()
        {
            string typed = nameField == null ? string.Empty : (nameField.value ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(typed))
            {
                return typed.Trim();
            }
            return "成员";
        }

        private void SaveIdentity()
        {
            if (Main.Settings == null)
            {
                return;
            }
            Main.Settings.MultiplayerName = CurrentName();
            Main.Settings.MultiplayerPort = CurrentPort();
            Main.Settings.MultiplayerAddress = addressField == null ? string.Empty : (addressField.value ?? string.Empty);
            Main.SaveSettings();
        }

        // ── 拆除 ────────────────────────────────────────────────

        internal void Destroy()
        {
            if (layer != null)
            {
                UiToolkitHost.SetBlocksNativeInput(OwnerKey, false);
                if (layer.parent != null)
                {
                    layer.parent.Remove(layer);
                }
            }
            layer = null;
            card = null;
            hostGroup = null;
            joinGroup = null;
            memberGroup = null;
            nameField = null;
            portField = null;
            addressField = null;
            pickLabel = null;
            portLabel = null;
            statusLabel = null;
            memberLabels.Clear();
            lastMemberFingerprint = -1;
            built = false;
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
    }
}
