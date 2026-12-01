using System;
using System.Collections.Generic;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 左侧那条竖排页签栏。**取代原来左栏顶上那条横排页签条**。
    ///
    /// 用户 2026-11-29 的要求与布局：
    ///   · 每个页签**一个字占一整行**（八组共十六行：装/饰/媒/体/歌/曲/关/卡/轨/道/背/景/摄/像/杂/项）
    ///   · 字比原来小
    ///   · 栏身**从顶栏下沿通到屏幕底**（不是只占上排那一段）
    ///   · 栏底预留一块常用开关区，这一轮留空
    ///   · 位置在 **AI 对话窗的右边**（AI 窗贴最左）
    ///
    /// 页签切换仍然走 `EditorStudioOverlay.SwitchBrowserTabByIndex` —— 这里
    /// 只负责入口，不碰页面内容本身。
    /// </summary>
    internal sealed class UiToolkitSidebar
    {
        // ── 尺寸 ────────────────────────────────────────────────────────
        /// <summary>栏宽。窄到只能放一个字。</summary>
        private const float BarWidth = 46f;
        /// <summary>一行的行高。16 行（8 个页签 × 2 字）加上下留白要装得下。</summary>
        private const float RowHeight = 24f;
        /// <summary>
        /// 页签块之间的间距。**块是「一个字一个页签块」** ——
        /// 用户 2026-11-29 改了口径：不再是 16 行各占一格，
        /// 而是 8 个块、每块两个字上下叠，块与块之间留缝。
        /// </summary>
        private const float BlockGap = 6f;
        /// <summary>字号。比原页签的 13 小两档。</summary>
        private const float FontSize = 11f;
        /// <summary>栏内左右边距（让药丸的圆角不贴边）。</summary>
        private const float RowInsetX = 6f;
        /// <summary>顶部留白：让第一行不贴着顶栏。</summary>
        private const float TopInset = 12f;
        /// <summary>底部预留开关区的高度。这一轮留空。</summary>
        private const float PinnedHeight = 56f;

        /// <summary>
        /// 每个页签拆成两行显示（一个字一行）。
        /// 顺序必须和 `EditorStudioOverlay.BrowserTabTitles()` 一致 ——
        /// 索引就是页号，错一位就点错页。
        /// </summary>
        private static readonly string[] TabChars =
        {
            "装", "饰",   // 0 装饰物
            "媒", "体",   // 1 媒体
            "歌", "曲",   // 2 歌曲设置
            "关", "卡",   // 3 关卡设置
            "轨", "道",   // 4 轨道设置
            "背", "景",   // 5 背景设置
            "摄", "像",   // 6 摄像头设置
            "杂", "项",   // 7 杂项设置
        };

        private EditorStudioOverlay overlay;
        private VisualElement root;
        private VisualElement rowsHost;
        /// <summary>每个页签一个块（药丸底 + 两个字上下叠）。</summary>
        private readonly List<VisualElement> blockViews = new List<VisualElement>();
        private readonly List<Label> blockLabels = new List<Label>();

        internal bool IsBuilt { get { return root != null; } }

        /// <summary>
        /// 建。返回 false 表示宿主拿不到，调用方可以什么都不做（栏是纯入口，
        /// 没有它就退回「从菜单里切页」，不影响主体功能）。
        /// </summary>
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

                root = new VisualElement { name = "Sidebar" };
                root.style.position = Position.Absolute;
                // 描边 + 圆角：和另外几块模块同一套。
                ApplyModuleOutline(root);
                layer.Add(root);

                rowsHost = new VisualElement { name = "SidebarRows" };
                rowsHost.style.position = Position.Absolute;
                rowsHost.style.left = 0f;
                rowsHost.style.right = 0f;
                rowsHost.style.overflow = Overflow.Hidden;
                root.Add(rowsHost);

                BuildBlocks();
                UiToolkitHost.Log("侧边栏（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建侧边栏失败：" + exception);
                Destroy();
                return false;
            }
        }

        /// <summary>
        /// 建 8 个页签块。**一块就是一个页签**：两个字上下叠，
        /// 外面套一个药丸底（常态透明、选中时实心）。
        /// </summary>
        private void BuildBlocks()
        {
            for (int tab = 0; tab < TabChars.Length / 2; tab++)
            {
                VisualElement block = new VisualElement { name = "SidebarBlock" + tab };
                block.style.position = Position.Absolute;
                block.style.left = RowInsetX;
                block.style.right = RowInsetX;
                block.style.height = RowHeight * 2f;
                block.style.justifyContent = Justify.Center;
                block.style.alignItems = Align.Center;
                // **药丸形**：半径取块高的一半 —— 这就是「两端各一个半圆」。
                Pill(block);
                block.pickingMode = PickingMode.Position;
                rowsHost.Add(block);
                blockViews.Add(block);

                // 两个字之间用换行分隔 —— Label 支持多行文本。
                Label label = new Label(TabChars[tab * 2] + "\n" + TabChars[tab * 2 + 1]);
                label.style.fontSize = FontSize;
                label.style.color = UiTheme.Current.TextMuted;
                label.style.unityTextAlign = TextAnchor.MiddleCenter;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.pickingMode = PickingMode.Ignore;
                block.Add(label);
                blockLabels.Add(label);

                int captured = tab;
                block.RegisterCallback<MouseDownEvent>(delegate
                {
                    if (overlay != null)
                    {
                        overlay.SwitchBrowserTabByIndex(captured);
                    }
                });
                block.RegisterCallback<MouseEnterEvent>(delegate
                {
                    if (!IsCurrentTab(captured))
                    {
                        block.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
                    }
                });
                block.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    if (!IsCurrentTab(captured))
                    {
                        block.style.backgroundColor = Color.clear;
                    }
                });
            }
        }

        /// <summary>
        /// 药丸底：四角半径 = **块的短边的一半**。
        ///
        /// **不是长边。** 块是 34 宽 × 48 高，站在纵向的条子里 ——
        /// 「药丸」指的是顶和底各一个半圆，圆的直径等于宽度，
        /// 所以半径取宽的一半（17），不是高的一半（24）。
        ///
        /// 取 24 会被引擎按轴夹：横向夹到 17、纵向留 24，
        /// 两个轴的半径不等，渲染出来就是一个**椭圆**。
        /// （上一版就是这么错的。）
        /// </summary>
        private static void Pill(VisualElement element)
        {
            float radius = (BarWidth - RowInsetX * 2f) * 0.5f;
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }

        /// <summary>
        /// 定位。**整条栏从顶栏下沿一直通到屏幕底**。
        ///
        /// 纵向不跟着上排面板走 —— 它盖住「上排 + 时间轴」两层，
        /// 这是用户明确要求的样子（对应 `layout-review.html` 第二稿）。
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

            rowsHost.style.left = 0f;
            rowsHost.style.top = TopInset;
            rowsHost.style.height = Mathf.Max(0f, h - TopInset - PinnedHeight);
            LayoutBlocks();
        }

        private void LayoutBlocks()
        {
            float step = RowHeight * 2f + BlockGap;
            for (int i = 0; i < blockViews.Count; i++)
            {
                blockViews[i].style.top = i * step;
            }
        }

        /// <summary>
        /// 刷选中态。页切换后必须调 —— 否则高亮留在旧页上。
        /// 两行都跟着一起亮，因为它们属于同一个页签。
        /// </summary>
        internal void Refresh()
        {
            int current = overlay == null ? 0 : overlay.CurrentBrowserTabIndex();
            for (int i = 0; i < blockViews.Count; i++)
            {
                bool on = i == current;
                blockViews[i].style.backgroundColor = on
                    ? UiTheme.Current.SurfaceRaised : Color.clear;
                blockLabels[i].style.color = on
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                blockLabels[i].style.unityFontStyleAndWeight =
                    on ? FontStyle.Bold : FontStyle.Normal;
            }
        }

        private bool IsCurrentTab(int tabIndex)
        {
            return overlay != null && overlay.CurrentBrowserTabIndex() == tabIndex;
        }

        internal void Destroy()
        {
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            root = null;
            rowsHost = null;
            blockViews.Clear();
            blockLabels.Clear();
            overlay = null;
        }

        /// <summary>模块描边 + 圆角。和其余几块面板同一套取值。</summary>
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
