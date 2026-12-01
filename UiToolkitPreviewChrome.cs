using System;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 预览模块「工具栏那一行」的 **UI Toolkit 版**：竖条 + 标题 + 状态读数。
    ///
    /// **窗口本体不归这里管。** 预览视口是「透着看游戏画面的那扇窗」——
    /// 它必须留在 uGUI 那一层（UITK 压在上面会把画面盖住）。所以这次只换外壳，
    /// 视口、四条遮沿、`previewToolbar` 那块吃射线的底都还在 `BuildPreview` 里。
    ///
    /// 和另几块面板同一套并存策略：建不出来就返回 null，调用方退回 uGUI 版
    /// （`UiPreviewChrome`，1852 行那份没动）。
    /// </summary>
    internal sealed class UiToolkitPreviewChrome
    {
        // 版式照抄 uGUI 版 `UiPreviewChrome`：竖条 16/3/16，标题 27，状态 118。
        private const float BarWidth = 3f;
        private const float BarHeight = 16f;
        /// <summary>标题左缘距描边框的距离（模块内缩）。竖条已删。</summary>
        private const float TextX = 16f;
        private const float StatusOffsetX = 118f;
        private const float HeadingHeight = 28f;

        private EditorStudioOverlay overlay;
        private VisualElement root;
        private Label statusLabel;
        private string statusCache;
        private float width;
        private bool visible = true;

        internal VisualElement Heading { get { return root; } }

        /// <summary>建。宿主拿不到返回 false，调用方退回 uGUI 版。</summary>
        internal bool Build(EditorStudioOverlay owner, float chromeWidth, float toolbarX, float toolbarY)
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
                width = chromeWidth;

                root = new VisualElement { name = "PreviewChrome" };
                root.style.position = Position.Absolute;
                // **坐标是画布级的绝对位置**，不是相对工具栏的局部坐标
                // （技能「坐标」那条）。调用方给的就是工具栏在设计空间里的左上角。
                root.style.left = toolbarX;
                root.style.top = toolbarY;
                root.style.width = chromeWidth;
                root.style.height = HeadingHeight;
                root.pickingMode = PickingMode.Ignore;
                layer.Add(root);

                // 装饰清零：标题竖条已移除。

                Label title = new Label("预览");
                title.name = "Heading";
                title.style.position = Position.Absolute;
                title.style.left = TextX;
                title.style.top = 0f;
                title.style.width = 80f;
                title.style.height = HeadingHeight;
                title.style.fontSize = UiType.BodyLg;
                title.style.color = UiTheme.Current.HeadingColor;
                title.style.unityTextAlign = TextAnchor.MiddleLeft;
                title.style.whiteSpace = WhiteSpace.NoWrap;
                title.pickingMode = PickingMode.Ignore;
                root.Add(title);

                statusLabel = new Label(string.Empty);
                statusLabel.name = "Status";
                statusLabel.style.position = Position.Absolute;
                statusLabel.style.left = StatusOffsetX;
                statusLabel.style.top = 0f;
                statusLabel.style.width = Mathf.Max(80f, chromeWidth - StatusOffsetX - 24f);
                statusLabel.style.height = HeadingHeight;
                statusLabel.style.fontSize = 12.5f;
                statusLabel.style.color = UiTheme.Current.ActionPrimary;
                statusLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
                statusLabel.style.whiteSpace = WhiteSpace.NoWrap;
                statusLabel.style.overflow = Overflow.Hidden;
                statusLabel.style.textOverflow = TextOverflow.Ellipsis;
                statusLabel.pickingMode = PickingMode.Ignore;
                root.Add(statusLabel);

                UiToolkitHost.Log("预览页眉（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建预览页眉失败：" + exception);
                Destroy();
                return false;
            }
        }

        /// <summary>
        /// 重定位。**只在 Build 时定一次位是不够的** —— 换分辨率、拖时间轴高度
        /// 都会改 `StageX`，标题栏留在旧位置就成了第二个「字飞出去」。
        /// `ApplyWorkspaceLayout` 每次重排都要调这个。
        /// </summary>
        internal void SetRect(float toolbarX, float toolbarY, float chromeWidth)
        {
            if (root == null)
            {
                return;
            }
            width = chromeWidth;
            root.style.left = toolbarX;
            root.style.top = toolbarY;
            root.style.width = chromeWidth;
            statusLabel.style.left = StatusOffsetX;
            statusLabel.style.width = Mathf.Max(80f, chromeWidth - StatusOffsetX - 24f);
        }

        /// <summary>状态文本变了才写（每帧调用也安全）。</summary>
        internal void Refresh(string status)
        {
            if (statusLabel == null)
            {
                return;
            }
            string text = status ?? string.Empty;
            if (string.Equals(text, statusCache, StringComparison.Ordinal))
            {
                return;
            }
            statusCache = text;
            statusLabel.text = text;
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
            root = null;
            statusLabel = null;
            statusCache = null;
            overlay = null;
        }
    }
}
