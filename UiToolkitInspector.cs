using System;
using System.Collections.Generic;
using ADOFAI;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 参数栏的 UI Toolkit 版。
    ///
    /// **写入一律走 `EditorPropertyPanel`** —— 只读拦截、批量合成一条撤销、
    /// 装饰物活对象刷新、设置页副作用都在那里，另写一条写路径迟早两边不一样。
    /// 这里只负责「怎么摆、画成什么样」。
    ///
    /// 和 uGUI 版的差别全在布局上：那一版手算每一行的 y（`y += rowHeight + CardGap`），
    /// 这一版把行丢进一个纵向 flex 容器，间距靠 `marginBottom`，高度靠内容。
    /// 面板宽了窄了都不用改代码。
    /// </summary>
    internal sealed class UiToolkitPropertyPane
    {
        private VisualElement root;
        private VisualElement header;
        private VisualElement headingLayer;
        private float headingLeft;
        private float headingTop;
        private float headingWidth;
        private VisualElement rowHost;
        private ScrollView scroll;
        /// <summary>每帧推一次的手动滚轮（滚轮事件进不了 UITK，见 MakeManualWheel）。</summary>
        private Action mainWheel;
        private Label emptyLabel;

        private EditorStudioOverlay overlay;
        private EditorPropertyPanel panel;
        private LevelEvent target;
        private float nextPoll;
        private bool visible;
        /// <summary>上一次建行时是不是编辑模式。切模式要整表重建，否则控件状态不跟。</summary>
        private bool lastEditMode;

        /// <summary>
        /// 有一次重建被推迟了（因为焦点还在输入框里）。
        ///
        /// 见 <see cref="RebuildOrDefer"/>：重建会把子节点 `Clear()` 掉，
        /// 正在编辑的 `TextField` 连人带字一起没 —— 所以打字期间只记待办，
        /// 失焦后由 `TickPane` 补上。
        /// </summary>
        private bool rebuildPending;

        // ---- 拖动装饰物时的实时联动 ------------------------------------
        //
        // 状态源在 `EditorSceneInteraction`：它记录「现在拖的是哪个事件 /
        // 滚轮正在改哪个键 / 改过几次」。这里只负责把这三样画出来：
        //   · 面板临时跟到被拖的那个事件上（不切走时间轴选中）；
        //   · 把被改的那一行滚到视口正中；
        //   · 那一行的文字变绿；
        //   · 每次值变化就重建一次，数字跟着滚轮走。
        private static readonly Color ActiveAdjustGreen = new Color32(0x5B, 0xD9, 0x73, 0xFF);
        private static readonly Color ActiveAdjustRowTint = new Color(0.36f, 0.85f, 0.45f, 0.10f);
        /// <summary>快捷键改参后的绿色保留时间。</summary>
        private const float ShortcutHighlightSeconds = 1.2f;
        /// <summary>高亮前这一行原来是什么样；收掉高亮时原样还回去。</summary>
        private sealed class HighlightSnapshot
        {
            public VisualElement Row;
            public StyleColor Background;
            public StyleLength RadiusTopLeft;
            public StyleLength RadiusTopRight;
            public StyleLength RadiusBottomLeft;
            public StyleLength RadiusBottomRight;
            public readonly List<TextElement> Texts = new List<TextElement>();
            public readonly List<StyleColor> TextColors = new List<StyleColor>();
        }
        private readonly Dictionary<string, HighlightSnapshot> highlightSnapshots =
            new Dictionary<string, HighlightSnapshot>();
        /// <summary>当前要标绿的参数键集合，可以同时有多项。</summary>
        private readonly HashSet<string> highlightedKeys =
            new HashSet<string>(StringComparer.Ordinal);
        /// <summary>拖块期间已经改过的参数键，松手后整组清掉。</summary>
        private readonly HashSet<string> blockDragHighlightKeys =
            new HashSet<string>(StringComparer.Ordinal);
        /// <summary>快捷键改参后短暂高亮的参数键与截止时间。</summary>
        private readonly HashSet<string> pulseHighlightKeys =
            new HashSet<string>(StringComparer.Ordinal);
        private LevelEvent pulseHighlightTarget;
        private float pulseHighlightUntil;
        /// <summary>拖动装饰物时最近一次改的参数键。空 = 没有正在调的项。</summary>
        private string highlightedKey;
        /// <summary>建完行之后要滚到中间的那一行（布局算好才能滚，见 CenterPendingRow）。</summary>
        private string pendingCenterKey;
        /// <summary>上一次画进面板的调整次数。和它不相等就说明值变了。</summary>
        private int shownAdjustRevision = -1;
        /// <summary>面板此刻显示的是不是「正在拖的事件」，而不是时间轴选中。</summary>
        private bool showingTransient;
        /// <summary>实时刷新的时间下限（最多 20fps，拖动期间别整帧重建）。</summary>
        private float nextTransientRefresh;
        /// <summary>拖动事件块期间只改数字框文字，不整表重建，否则每帧重建会卡且抢焦点。</summary>
        private struct TimelineDragNumberBinding
        {
            public string Key;
            public ADOFAI.PropertyInfo Info;
            public bool IsFloat;
            public TextField Field;
        }
        private readonly List<TimelineDragNumberBinding> timelineDragBindings =
            new List<TimelineDragNumberBinding>();
        private bool showingBlockDrag;
        private float nextBlockDragRefresh;
        /// <summary>键 → 行根节点。滚到中间和标色都靠它。</summary>
        private readonly Dictionary<string, VisualElement> rowVisuals =
            new Dictionary<string, VisualElement>();

        private const float PollInterval = 0.12f;

        // 双输入框之间「Tab 复制」胶囊的配色。和标签胶囊同一个深灰（用户指定）。
        private static readonly Color CopyHintFill = new Color32(0x43, 0x43, 0x46, 0xFF);
        private static readonly Color CopyHintText = new Color32(0xF3, 0xF3, 0xF4, 0xFF);

        /// <summary>
        /// 钉死在某一个设置页上（左栏传送带里的 6 个实例各钉一页）。
        ///
        /// `None` = 跟着时间轴的选中走（右侧那一个参数栏就是这种）。
        /// 钉死时内容只看 `overlay.FindSettingsPageOf(pinnedPage)`，
        /// 不受全局选中影响 —— 否则六个实例会同时显示同一页。
        /// </summary>
        private LevelEventType pinnedPage = LevelEventType.None;

        /// <summary>
        /// 在给定容器里建一个「钉死某设置页」的参数栏（左栏用）。
        ///
        /// 和右侧那个 `BuildPane` 的区别只有两处：不自己算绝对坐标
        /// （容器已经摆好了），以及内容钉死在 `page` 上。
        /// </summary>
        internal bool BuildSettingsPage(VisualElement parent, EditorStudioOverlay owner,
            EditorPropertyPanel writePanel, LevelEventType page)
        {
            if (root != null)
            {
                return true;
            }
            if (parent == null)
            {
                return false;
            }

            try
            {
                overlay = owner;
                panel = writePanel;
                pinnedPage = page;

                root = new VisualElement { name = "SettingsPageBody" };
                // 钉死页不定位：父容器已经把它摆在槽位里了。
                root.style.flexGrow = 1f;
                root.style.minHeight = 0f;
                root.style.flexDirection = FlexDirection.Column;
                parent.Add(root);

                BuildHeader();
                BuildScroll();

                visible = true;
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建设置页参数栏失败（" + page + "）：" + exception);
                root = null;
                return false;
            }
        }

        /// <summary>建面板。宿主拿不到时返回 false，调用方回退到 uGUI 版。</summary>
        internal bool BuildPane(EditorStudioOverlay owner, EditorPropertyPanel writePanel)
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
                panel = writePanel;

                float x, y, width, height;
                FloatRect(owner, out x, out y, out width, out height);

                // **标题行单独挂宿主层。**
                //
                // `root` 的 top 已经是「标题行之下」（`GetInspectorPaneRect` 里让开了
                // `PanelHeadingRule + 8`）。标题要画在 root 上面那一条，
                // 挂 root 下会跟着内容区一起下沉 —— 时间轴那边刚踩过同一个坑。
                headingLeft = x - HeadingInset;
                headingTop = y - HeadingHeight - 1f;
                headingWidth = width + HeadingInset * 2f;

                root = new VisualElement { name = "InspectorPane" };
                root.style.position = Position.Absolute;
                root.style.left = x;
                root.style.top = y;
                root.style.width = width;
                root.style.height = height;
                root.style.flexDirection = FlexDirection.Column;
                // 底透明：右栏的底色块由 uGUI 那层铺，这里只画内容。
                root.style.backgroundColor = Color.clear;
                layer.Add(root);

                BuildHeader();
                BuildScroll();
                BuildHeadingRowOnHost(layer);

                visible = true;
                UiToolkitHost.Log("参数栏（UI Toolkit）已建，rect="
                    + x.ToString("0") + "," + y.ToString("0")
                    + " " + width.ToString("0") + "x" + height.ToString("0"));
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建参数栏失败：" + exception);
                root = null;
                return false;
            }
        }

        private void FloatRect(EditorStudioOverlay owner,
            out float x, out float y, out float width, out float height)
        {
            x = 0f;
            y = 0f;
            width = 320f;
            height = 600f;
            try
            {
                owner.GetInspectorPaneRect(out x, out y, out width, out height);
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("取参数栏矩形失败，用默认值：" + exception.Message);
            }
        }
        /// 面板标题行：底衬 + 金色竖条 + 「参数」。
        ///
        /// **这一行原来是 uGUI 画的**（`BuildInspector` 里的 `CreateHeadingBand`
        /// + `CreateText`），而 uGUI 的 `CreateText` 统一走 `ApplyTextShadow`
        /// —— TMP 的 underlay 投影（近黑 alpha 0.72、softness 0.30）。
        /// 17 号字叠一层投影，看起来就是「字发糊」。
        ///
        /// 时间轴和左栏的标题迁到 UITK 之后都清楚了，只剩这一个 ——
        /// 迁过来就一致了。
        ///
        /// **必须挂宿主层，不能挂 root。** `root` 的 top 已经是「标题行之下」
        /// （`GetInspectorPaneRect` 里让开了 `PanelHeadingRule + 8`），
        /// 挂 root 下会跟着内容区一起下沉 —— 时间轴那边刚踩过同一个坑。
        /// </summary>
        private void BuildHeadingRowOnHost(VisualElement host)
        {
            if (host == null || root == null)
            {
                return;
            }

            headingLayer = new VisualElement { name = "InspectorHeading" };
            headingLayer.style.position = Position.Absolute;
            headingLayer.style.left = headingLeft;
            headingLayer.style.top = headingTop;
            headingLayer.style.width = headingWidth;
            headingLayer.style.height = HeadingHeight;
            headingLayer.pickingMode = PickingMode.Ignore;
            host.Add(headingLayer);

            // 装饰清零：标题底带与竖条已移除。

            Label title = new Label("参数");
            title.name = "InspectorHeadingText";
            title.style.position = Position.Absolute;
            title.style.left = HeadingTextInset;
            title.style.top = 0f;
            title.style.width = 120f;
            title.style.height = HeadingHeight;
            title.style.fontSize = UiType.Title;
            title.style.color = UiTheme.Current.HeadingColor;
            title.style.unityTextAlign = TextAnchor.MiddleLeft;
            title.style.whiteSpace = WhiteSpace.NoWrap;
            title.pickingMode = PickingMode.Ignore;
            headingLayer.Add(title);
        }

        private const float HeadingHeight = 28f;
        /// <summary>
        /// 标题左缘距描边框的距离。**等于模块内缩** —— 竖条已经删了，
        /// 不再需要「竖条宽 + 间距」那段累加。
        /// </summary>
        private const float HeadingInset = 16f;
        /// <summary>标题文字左缘。和其它内容一样，就是模块内缩。</summary>
        private const float HeadingTextInset = HeadingInset;

        private void BuildHeader()
        {
            header = new VisualElement { name = "Header" };
            header.style.flexShrink = 0f;
            header.style.paddingLeft = 12f;
            header.style.paddingRight = 12f;
            header.style.paddingTop = 8f;
            header.style.paddingBottom = 8f;
            root.Add(header);
        }

        private void BuildScroll()
        {
            scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1f;
            scroll.style.minHeight = 0f;
            scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            // **没有主题时视口不裁剪**，内容会画到面板外面。
            // 官方主题里这是默认行为，缺了它参数栏就会「全部参数突出来」。
            UiToolkitHost.MakeClipping(scroll);
            mainWheel = UiToolkitHost.MakeManualWheel(scroll, UiToolkitHost.ManualWheelStep);
            root.Add(scroll);

            rowHost = new VisualElement { name = "Rows" };
            rowHost.style.paddingLeft = 12f;
            rowHost.style.paddingRight = 12f;
            rowHost.style.paddingBottom = 12f;
            scroll.Add(rowHost);

            emptyLabel = new Label("没有选中事件");
            emptyLabel.style.fontSize = 13f;
            emptyLabel.style.color = UiTheme.Current.TextMuted;
            emptyLabel.style.marginTop = 8f;
            emptyLabel.style.display = DisplayStyle.None;
            rowHost.Add(emptyLabel);
        }

        internal void SetVisiblePane(bool on)
        {
            visible = on;
            if (root != null)
            {
                root.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        internal bool IsBuiltPane
        {
            get { return root != null; }
        }

        /// <summary>
        /// 面板矩形变了，重新贴一次位置。
        ///
        /// **必须由 `ApplyWorkspaceLayout` 调**：拖时间轴高度会改
        /// `BlockRowBottom`，参数栏的可用高度跟着变。uGUI 那版靠
        /// `SetPaneRect` 跟着走，UI Toolkit 这边是绝对定位的元素，
        /// 不主动改就永远停在建它那一刻的尺寸上（实测：「拖高度参数栏没反应」）。
        /// </summary>
        internal void RelayoutPane()
        {
            // 钉死页是 flex 撑满父容器的，父容器自己会重排，这里没坐标要改。
            if (root == null || overlay == null || pinnedPage != LevelEventType.None)
            {
                return;
            }
            float x, y, width, height;
            FloatRect(overlay, out x, out y, out width, out height);
            root.style.left = x;
            root.style.top = y;
            root.style.width = width;
            root.style.height = height;
        }

        internal void DestroyPane()
        {
            // **调色盘弹层要跟着拆。** 它是 `windowLayer` 上的独立元素，
            // 不随参数栏一起没；留着的话参数栏重建之后那块盘还悬在原处，
            // 而且 `SetBlocksNativeInput(true)` 会一直挂着，整个 uGUI 层点不动。
            if (colorPopup != null)
            {
                colorPopup.Close();
                colorPopup = null;
            }
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            root = null;
            header = null;
            rowHost = null;
            scroll = null;
            emptyLabel = null;
            target = null;
            // **`visible` 也要复位。** 宿主拆了之后 `TickPane` 仍然按它判断，
            // 留着 true 会让下一轮重建立刻进轮询，而那时 `root` 还没建好。
            visible = false;
        }

        /// <summary>每帧调一次。只在这里读选中项，别处不读。</summary>
        internal void TickPane()
        {
            if (root == null || !visible)
            {
                return;
            }
            // **滚轮要在节流之前推。** 下面有个 0.12 秒的轮询节流（重建用），
            // 滚轮挂到它后面会被压到 8fps，手感像卡住。
            if (mainWheel != null)
            {
                mainWheel();
            }
            // **拖动装饰物期间参数栏归手势独占。**
            //
            // 放在 0.12 秒节流之前：这期间要跟着滚轮实时重画数字，
            // 节流会把「实时」压成 8fps。设置页（钉死的那几份）不参与。
            if (pinnedPage == LevelEventType.None)
            {
                TickShortcutHighlight();
                TickBlockDragPreview();
                if (TickTransientAdjustment())
                {
                    return;
                }
            }
            float now = Time.unscaledTime;
            if (now < nextPoll)
            {
                return;
            }
            nextPoll = now + PollInterval;

            // **上轮因为"正在打字"被推迟的重建，这一轮补上。**
            // 焦点一离开（点别处 / 回车 / Esc），下一轮 0.12 秒内就追平。
            if (rebuildPending && !IsFieldFocusedInside())
            {
                Rebuild();
                return;
            }

            // **设置页不走批量那套。** 它挂在 `levelData` 上、不在时间轴的
            // 选中集里，走 `PanelSelectionWithDecorations` 永远拿不到。
            if (pinnedPage != LevelEventType.None)
            {
                LevelEvent pageTarget = overlay == null
                    ? null : overlay.FindSettingsPageOf(pinnedPage);
                // 设置页要的副作用（路径/格位重算、背景重铺）靠这个标记认人，
                // 见 `EditorPropertyPanel.MarkSettingsPage`。
                if (pageTarget != null && pageTarget.info != null
                    && pageTarget.info.propertiesInfo != null)
                {
                    panel.MarkSettingsPage(pageTarget);
                }
                bool pageEditMode = overlay != null && overlay.IsEditMode;
                if (!ReferenceEquals(pageTarget, target) || pageEditMode != lastEditMode)
                {
                    target = pageTarget;
                    lastEditMode = pageEditMode;
                    RebuildOrDefer();
                }
                return;
            }

            List<LevelEvent> selection = overlay == null || overlay.Timeline == null
                ? null : overlay.Timeline.PanelSelectionWithDecorations();
            bool batch = selection != null && selection.Count > 1 && panel.EnterBatch(selection);
            if (!batch)
            {
                panel.ExitBatch();
            }

            LevelEvent single = selection != null && selection.Count == 1 ? selection[0] : null;
            LevelEvent anchor = batch && panel.BatchEvents != null && panel.BatchEvents.Count > 0
                ? panel.BatchEvents[0] : single;

            // **切模式也要重建。** 只读下所有控件要整块禁用，
            // 光靠写入时拦是不够的 —— 输入框照样能敲、下拉照样能翻，
            // 用户会以为改了（原话：「只读能改参数」）。
            bool editMode = overlay != null && overlay.IsEditMode;
            if (!ReferenceEquals(anchor, target) || editMode != lastEditMode)
            {
                bool targetChanged = !ReferenceEquals(anchor, target);
                if (targetChanged)
                {
                    CancelShortcutPulse();
                    if (!showingBlockDrag)
                    {
                        ClearHighlightKeys();
                    }
                }
                target = anchor;
                lastEditMode = editMode;
                RebuildOrDefer();
            }
        }

        /// <summary>
        /// 拖动装饰物期间接管参数栏。返回 true = 这一帧别再走选中轮询。
        ///
        /// 三种变化各触发一次重建：
        ///   · 拖的对象换了（新媒体落进画面 / 开始拖另一个装饰物）；
        ///   · 修饰键换了（滚轮 → Alt+滚轮…），高亮行要跟着换；
        ///   · 滚轮改过值（`AdjustRevision` 变了），数字要实时刷新。
        /// 重建会把 text 元素都换新，所以颜色和居中在重建之后重新做。
        /// </summary>
        private bool TickTransientAdjustment()
        {
            LevelEvent transientEvent = EditorSceneInteraction.ActiveAdjustEvent;
            if (transientEvent == null)
            {
                if (!showingTransient)
                {
                    return false;
                }

                // 手势结束（松手 / Esc 取消）：立刻回到正常选中。
                // 不等到下一次 0.12 秒轮询，否则绿色那一行会多留一会儿、
                // 显示的还是刚取消掉的那个事件。
                showingTransient = false;
                highlightedKey = null;
                ClearHighlightKeys();
                pendingCenterKey = null;
                shownAdjustRevision = -1;
                nextTransientRefresh = 0f;
                nextPoll = 0f;
                return false;
            }

            showingTransient = true;
            // 上一轮因为「面板里有输入框在打字」被推迟的重建：焦点一旦离开，
            // 这里要补上（拖动期间 TickPane 后面那段轮询分支不会跑到）。
            if (rebuildPending && !IsFieldFocusedInside())
            {
                Rebuild();
            }
            string key = EditorSceneInteraction.ActiveAdjustKey;
            int revision = EditorSceneInteraction.AdjustRevision;
            CancelShortcutPulse();
            SetSingleHighlightKey(key);

            bool targetChanged = !ReferenceEquals(transientEvent, target);
            bool keyChanged = !string.Equals(key, highlightedKey, StringComparison.Ordinal);
            bool valueChanged = revision != shownAdjustRevision;

            if (targetChanged)
            {
                // **新拖进来的装饰物不会被原生选中**（`selectedDecorations`
                // 还是上一个），所以不能等选中轮询 —— 面板要直接显示它，
                // 否则滚轮调的是这张图，参数栏里却是上一个事件的数字。
                target = transientEvent;
                lastEditMode = overlay != null && overlay.IsEditMode;
                // 批量模式会按「每个事件都有」的键集过滤行，拖进来的新装饰物
                // 会被滤得只剩几项。临时显示它之前先退出批量。
                panel.ExitBatch();
                highlightedKey = key;
                shownAdjustRevision = revision;
                RebuildOrDefer();
                MarkCenter(key);
                return true;
            }

            if (keyChanged)
            {
                // 换了修饰键 = 换了一行：颜色和居中都要重新来。
                highlightedKey = key;
                shownAdjustRevision = revision;
                RebuildOrDefer();
                MarkCenter(key);
                return true;
            }

            if (valueChanged && Time.unscaledTime >= nextTransientRefresh)
            {
                // 数字随滚轮在变。重建一次把新值画出来；最多 20fps ——
                // 每格滚轮都整表重建会把拖动本身拖慢。
                nextTransientRefresh = Time.unscaledTime + 0.05f;
                shownAdjustRevision = revision;
                RebuildOrDefer();
                MarkCenter(key);
            }

            CenterPendingRow();
            return true;
        }

        private void MarkCenter(string key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                pendingCenterKey = key;
            }
        }

        /// <summary>
        /// 把待居中的那一行滚到视口正中（用户要求：正在改的参数显示在正中间）。
        ///
        /// 重建出来的新行，`layout` 要到下一次布局阶段才有值，所以不在这里硬算：
        /// 每帧试一次，等高度量出来再滚。
        /// </summary>
        private void CenterPendingRow()
        {
            if (string.IsNullOrEmpty(pendingCenterKey) || rebuildPending
                || scroll == null || scroll.contentViewport == null)
            {
                return;
            }
            VisualElement row;
            if (!rowVisuals.TryGetValue(pendingCenterKey, out row) || row == null)
            {
                // 这个键在面板上没有对应的行（隐藏属性等）—— 没有可居中的目标。
                pendingCenterKey = null;
                return;
            }
            // **新建的行在布局算完之前是 NaN。**
            //
            // 实测（2026-12-09）：重建发生在同一帧时，`row.layout.height`
            // 还是 NaN；而 `NaN < 1f` 是 false，旧判断放行，于是把 NaN
            // 写进 `scrollOffset` —— 滚动条被夹回 0，表现就是「绿色闪一下
            // 又弹回顶部」。这里必须显式挡 NaN/Infinity，并且**不清待办**：
            // 等下一帧布局算好再居中。
            float rowY = row.layout.y;
            float rowHeight = row.layout.height;
            float viewportHeight = scroll.contentViewport.layout.height;
            if (float.IsNaN(rowY) || float.IsNaN(rowHeight) || float.IsNaN(viewportHeight)
                || float.IsInfinity(rowY) || float.IsInfinity(rowHeight)
                || float.IsInfinity(viewportHeight)
                || rowHeight < 1f || viewportHeight < 1f)
            {
                return;
            }
            float wanted = rowY - (viewportHeight - rowHeight) * 0.5f;
            scroll.scrollOffset = new Vector2(
                scroll.scrollOffset.x, Mathf.Max(0f, wanted));
            pendingCenterKey = null;
        }

        /// <summary>
        /// 把正在调的那一行标绿。
        ///
        /// 只改颜色、不动布局；每次重建后都要重涂 —— 行是新建的，
        /// 不重涂的话滚一格滚轮（值变 → 重建）绿色就消失了。
        /// </summary>
        private void ApplyAdjustHighlight()
        {
            SyncHighlightRows();
        }

        private void SetSingleHighlightKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                ClearHighlightKeys();
                return;
            }
            if (highlightedKeys.Count == 1 && highlightedKeys.Contains(key))
            {
                return;
            }
            highlightedKeys.Clear();
            highlightedKeys.Add(key);
            SyncHighlightRows();
        }

        private void SetBlockDragHighlightKeys(HashSet<string> keys)
        {
            if (highlightedKeys.SetEquals(keys))
            {
                return;
            }
            highlightedKeys.Clear();
            foreach (string key in keys)
            {
                highlightedKeys.Add(key);
            }
            SyncHighlightRows();
        }

        private void ClearHighlightKeys()
        {
            if (highlightedKeys.Count == 0 && highlightSnapshots.Count == 0)
            {
                return;
            }
            highlightedKeys.Clear();
            SyncHighlightRows();
        }

        /// <summary>
        /// 把 highlightedKeys 同步到行上：先还原本来的样式，再给当前所有键上绿色。
        /// 只改样式、不动布局；每次重建后由 ApplyAdjustHighlight 再调一次。
        /// </summary>
        private void SyncHighlightRows()
        {
            foreach (HighlightSnapshot snapshot in highlightSnapshots.Values)
            {
                if (snapshot.Row == null)
                {
                    continue;
                }
                snapshot.Row.style.backgroundColor = snapshot.Background;
                snapshot.Row.style.borderTopLeftRadius = snapshot.RadiusTopLeft;
                snapshot.Row.style.borderTopRightRadius = snapshot.RadiusTopRight;
                snapshot.Row.style.borderBottomLeftRadius = snapshot.RadiusBottomLeft;
                snapshot.Row.style.borderBottomRightRadius = snapshot.RadiusBottomRight;
                for (int i = 0; i < snapshot.Texts.Count; i++)
                {
                    if (snapshot.Texts[i] != null)
                    {
                        snapshot.Texts[i].style.color = snapshot.TextColors[i];
                    }
                }
            }
            highlightSnapshots.Clear();

            foreach (string key in highlightedKeys)
            {
                VisualElement row;
                if (!rowVisuals.TryGetValue(key, out row) || row == null)
                {
                    continue;
                }
                HighlightSnapshot snapshot = new HighlightSnapshot();
                snapshot.Row = row;
                snapshot.Background = row.style.backgroundColor;
                snapshot.RadiusTopLeft = row.style.borderTopLeftRadius;
                snapshot.RadiusTopRight = row.style.borderTopRightRadius;
                snapshot.RadiusBottomLeft = row.style.borderBottomLeftRadius;
                snapshot.RadiusBottomRight = row.style.borderBottomRightRadius;
                row.Query<TextElement>().ForEach(delegate (TextElement element)
                {
                    snapshot.Texts.Add(element);
                    snapshot.TextColors.Add(element.style.color);
                });
                row.style.backgroundColor = ActiveAdjustRowTint;
                // 圆角：和参数栏里的小控件同一档（6），免得绿色底色是个生硬的直角块。
                Round(row, UiRadius.Sm);
                // 标签、输入框里的字、单位一起变 —— 用户说的是「控件文字等从白色改成绿色」。
                for (int i = 0; i < snapshot.Texts.Count; i++)
                {
                    snapshot.Texts[i].style.color = ActiveAdjustGreen;
                }
                highlightSnapshots[key] = snapshot;
            }
        }

        private void CancelShortcutPulse()
        {
            pulseHighlightTarget = null;
            pulseHighlightUntil = 0f;
            pulseHighlightKeys.Clear();
        }

        /// <summary>快捷键改完参数后，把受影响的行短暂标绿；重复触发会重新计时。</summary>
        internal void FlashShortcutAdjustment(IList<LevelEvent> changedEvents, IList<string> keys)
        {
            if (!visible || root == null || pinnedPage != LevelEventType.None || target == null
                || changedEvents == null || keys == null || keys.Count == 0
                || showingBlockDrag || EditorSceneInteraction.ActiveAdjustEvent != null)
            {
                return;
            }
            bool targetAffected = false;
            for (int i = 0; i < changedEvents.Count; i++)
            {
                if (ReferenceEquals(changedEvents[i], target))
                {
                    targetAffected = true;
                    break;
                }
            }
            if (!targetAffected)
            {
                return;
            }
            pulseHighlightKeys.Clear();
            for (int i = 0; i < keys.Count; i++)
            {
                if (!string.IsNullOrEmpty(keys[i]))
                {
                    pulseHighlightKeys.Add(keys[i]);
                }
            }
            if (pulseHighlightKeys.Count == 0)
            {
                return;
            }
            pulseHighlightTarget = target;
            pulseHighlightUntil = Time.unscaledTime + ShortcutHighlightSeconds;
            highlightedKeys.Clear();
            foreach (string key in pulseHighlightKeys)
            {
                highlightedKeys.Add(key);
            }
            RefreshPulseBindingValues();
            SyncHighlightRows();
        }

        /// <summary>快捷键改的是谱面数据，面板没重建：把对应的数字框先同步成新值。</summary>
        private void RefreshPulseBindingValues()
        {
            if (target == null || timelineDragBindings.Count == 0 || pulseHighlightKeys.Count == 0)
            {
                return;
            }
            for (int i = 0; i < timelineDragBindings.Count; i++)
            {
                TimelineDragNumberBinding binding = timelineDragBindings[i];
                if (binding.Field == null || !pulseHighlightKeys.Contains(binding.Key)
                    || IsFocusedInside(binding.Field))
                {
                    continue;
                }
                float value = EditorPropertyPanel.SafeGet(target, binding.Info, 0f);
                string text = binding.IsFloat
                    ? EditorPropertyPanel.FormatFloat(value)
                    : EditorPropertyPanel.FormatInt(value);
                if (!string.Equals(binding.Field.value, text, StringComparison.Ordinal))
                {
                    binding.Field.SetValueWithoutNotify(text);
                }
            }
        }

        private void TickShortcutHighlight()
        {
            if (pulseHighlightTarget == null)
            {
                return;
            }
            if (ReferenceEquals(pulseHighlightTarget, target)
                && Time.unscaledTime < pulseHighlightUntil)
            {
                return;
            }
            CancelShortcutPulse();
            if (!showingBlockDrag && EditorSceneInteraction.ActiveAdjustEvent == null)
            {
                ClearHighlightKeys();
            }
        }

        /// <summary>强制重建（外部改了数据时用）。</summary>
        internal void RequestRebuildPane()
        {
            if (root != null && visible)
            {
                RebuildOrDefer();
            }
        }

        private void Rebuild()
        {
            if (rowHost == null)
            {
                return;
            }
            rebuildPending = false;
            // **调色盘要跟着重建一起收。**
            //
            // 它挂在 `windowLayer` 上、锚点是某一行里的色块；行一 `Clear()`
            // 锚点就没了，盘会孤零零悬在原处，而且它按着
            // `SetBlocksNativeInput(true)`，整个 uGUI 层会一直点不动。
            // `Close()` 不回调 `onClose`，所以这里不会递归回重建。
            if (colorPopup != null)
            {
                colorPopup.Close();
            }
            rowHost.Clear();
            // 行都销毁了，键→行的映射必须跟着清，否则定位/标色会摸到已销毁的元素。
            rowVisuals.Clear();
            timelineDragBindings.Clear();
            highlightSnapshots.Clear();
            rowHost.Add(emptyLabel);
            header.Clear();

            bool hasTarget = target != null && target.info != null
                && target.info.propertiesInfo != null;
            emptyLabel.style.display = hasTarget ? DisplayStyle.None : DisplayStyle.Flex;
            if (!hasTarget)
            {
                return;
            }

            BuildDecorationPreview();
            BuildHeaderContent();
            BuildRows();
            // 拖动装饰物时，重建后要把「正在调的那一行」重新标绿。
            ApplyAdjustHighlight();
        }

        /// <summary>
        /// 面板里的输入框现在有没有占着键盘焦点。
        ///
        /// 判据直接问 `focusController.focusedElement`，不经过
        /// `UiToolkitHost.HasFocusedTextField` —— 那个只回答「整块 UITK 层里
        /// 有没有人打字」，而这里要知道的是「**是不是我在打**」：
        /// 别的面板（比如左栏搜索框）在打字时，本面板该重建就重建。
        ///
        /// 焦点实际落在输入框内部那个 `TextElement` 上，所以一路往上找
        /// 到 `root` 为止（`VisualElement.parent` 是 public，链式上溯即可）。
        /// </summary>
        private bool IsFieldFocusedInside()
        {
            return IsFocusedInside(root);
        }

        /// <summary>键盘焦点是否落在指定元素自身或它里面（输入框内部是子 TextElement）。</summary>
        private static bool IsFocusedInside(VisualElement element)
        {
            if (element == null)
            {
                return false;
            }
            IPanel panel = element.panel;
            if (panel == null)
            {
                return false;
            }
            FocusController controller = panel.focusController;
            if (controller == null)
            {
                return false;
            }
            VisualElement focused = controller.focusedElement as VisualElement;
            while (focused != null)
            {
                if (ReferenceEquals(focused, element))
                {
                    return true;
                }
                focused = focused.parent;
            }
            return false;
        }

        /// <summary>
        /// 该重建的时候先看一眼焦点。
        ///
        /// **正在框里打字时不能重建。** `Rebuild()` 会把整棵子节点
        /// `Clear()` 掉，正在编辑的那个 `TextField` 连人带字一起没了 ——
        /// 表现就是「敲了一半的字自己消失、值退回旧的」。
        ///
        /// 所以真需要重建但焦点还在框里时，只记一个待办，等失焦那一帧
        /// 再补。不会永远不重建：点别处、按回车、按 Esc 都会让焦点离开，
        /// 下一轮轮询（0.12 秒）就把积压的那次补上。
        /// </summary>
        private void RebuildOrDefer()
        {
            if (IsFieldFocusedInside())
            {
                rebuildPending = true;
                return;
            }
            Rebuild();
        }

        /// <summary>
        /// 装饰物的预览图。
        ///
        /// **uGUI 版的照片读法照搬**（`panel.TryGetDecorationPreview`：
        /// 从 `scrDecorationManager.imageHolder.customSprites` 取 sprite），
        /// 差别只在怎么画 —— 这里用 `style.backgroundImage = Background.FromSprite`。
        ///
        /// 结构照旧：图 + 文件名。无图时画一条凹槽，和旧版一致
        /// （旧版注释：「无图：凹槽 + 文字，不画空图」）。
        /// </summary>
        private void BuildDecorationPreview()
        {
            if (panel == null || target == null)
            {
                return;
            }
            Sprite sprite;
            string filename;
            bool applicable;
            try
            {
                applicable = panel.TryGetDecorationPreview(target, out sprite, out filename);
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("取装饰物预览失败：" + exception.Message);
                return;
            }
            // 不是装饰物：没有预览这一块，什么都不画。
            if (!applicable)
            {
                return;
            }

            const float boxHeight = 96f;
            VisualElement box = new VisualElement();
            box.style.height = boxHeight;
            box.style.marginBottom = 10f;
            box.style.flexShrink = 0f;
            box.style.backgroundColor = new Color(1f, 1f, 1f, 0.04f);
            Round(box, 6f);

            if (sprite != null)
            {
                box.style.backgroundImage = Background.FromSprite(sprite);
                box.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
            }
            else
            {
                Label none = new Label("(无图)");
                none.style.flexGrow = 1f;
                none.style.fontSize = 12f;
                none.style.color = UiTheme.Current.TextMuted;
                none.style.unityTextAlign = TextAnchor.MiddleCenter;
                none.pickingMode = PickingMode.Ignore;
                box.Add(none);
            }
            header.Add(box);

            if (!string.IsNullOrEmpty(filename))
            {
                Label name = new Label(filename);
                name.style.fontSize = 11f;
                name.style.color = UiTheme.Current.TextMuted;
                name.style.marginBottom = 8f;
                name.style.whiteSpace = WhiteSpace.Normal;
                name.pickingMode = PickingMode.Ignore;
                header.Add(name);
            }
        }

        // ── 顶部 ─────────────────────────────────────────────────────

        private void BuildHeaderContent()
        {
            bool isDecoration = target.info.isDecoration;

            // 装饰物没有「生效」开关 —— 原版 `EnableEvent` 会把对象物理删掉。
            if (!isDecoration)
            {
                VisualElement row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginBottom = 8f;
                header.Add(row);

                Label label = new Label(target.active ? "生效" : "不生效");
                label.style.fontSize = 13f;
                label.style.color = target.active
                    ? UiTheme.Current.TextSecondary : UiTheme.Current.TextMuted;
                label.style.flexGrow = 1f;
                label.pickingMode = PickingMode.Ignore;
                row.Add(label);

                VisualElement activeGroup = null;
                activeGroup = AddSegment(row, new[] { "不生效", "生效" }, target.active ? 1 : 0,
                    delegate (int index)
                    {
                        panel.SetEventActive(target, index == 1);
                        Rebuild();
                    });
                // 顶部这一行是 Row：`AddSegment` 里的靠左只是给参数值列用的，
                // 这里要的是垂直居中。
                activeGroup.style.alignSelf = Align.Center;
                if (!(overlay != null && overlay.IsEditMode))
                {
                    activeGroup.style.opacity = 0.5f;
                    activeGroup.SetEnabled(false);
                }
            }

            if (panel.InBatch)
            {
                Label batchNote = new Label("已选 " + panel.BatchEvents.Count + " 项，改动会写到全部");
                batchNote.style.fontSize = 12f;
                batchNote.style.color = UiTheme.Current.TextMuted;
                batchNote.style.marginBottom = 8f;
                header.Add(batchNote);
            }
        }

        // ── 行 ───────────────────────────────────────────────────────

        private void BuildRows()
        {
            List<KeyValuePair<string, ADOFAI.PropertyInfo>> rows = CollectRows();
            for (int i = 0; i < rows.Count; i++)
            {
                BuildRow(rows[i].Key, rows[i].Value);
            }
        }

        /// <summary>
        /// 这一屏要画哪些行。过滤规则照搬 uGUI 版，一处不少：
        /// invisible / Hidden 跳过、`ToggleGroup` 只留 Bool、
        /// FilterProperties 展开成子项、`showIf`/`hideIf` 不成立的不画。
        /// </summary>
        private List<KeyValuePair<string, ADOFAI.PropertyInfo>> CollectRows()
        {
            List<KeyValuePair<string, ADOFAI.PropertyInfo>> result =
                new List<KeyValuePair<string, ADOFAI.PropertyInfo>>();

            foreach (KeyValuePair<string, ADOFAI.PropertyInfo> pair in target.info.propertiesInfo)
            {
                ADOFAI.PropertyInfo info = pair.Value;
                if (info == null || string.IsNullOrEmpty(info.name))
                {
                    continue;
                }

                // 滤镜容器：自己不画，把 `filter_*` 子项铺出来。
                if (info.type == PropertyType.FilterProperties)
                {
                    List<KeyValuePair<string, ADOFAI.PropertyInfo>> expanded =
                        EditorPropertyPanel.ExpandFilterProperties(target);
                    if (expanded != null && expanded.Count > 0)
                    {
                        for (int i = 0; i < expanded.Count; i++)
                        {
                            if (panel.InBatch && !panel.BatchHasKey(expanded[i].Key))
                            {
                                continue;
                            }
                            result.Add(expanded[i]);
                        }
                        continue;
                    }
                }

                if (info.invisible || info.controlType == ControlType.Hidden
                    || (info.controlType == ControlType.ToggleGroup
                        && info.type != PropertyType.Bool))
                {
                    continue;
                }
                if (panel.InBatch && !panel.BatchHasKey(pair.Key))
                {
                    continue;
                }
                if (!RowShown(info))
                {
                    continue;
                }
                result.Add(pair);
            }
            return result;
        }

        private bool RowShown(ADOFAI.PropertyInfo info)
        {
            if (info == null || target == null)
            {
                return true;
            }
            try
            {
                return info.CheckIfShown(target, info.groupName);
            }
            catch (Exception)
            {
                // 元数据引用了不存在的键时会抛。宁可多画一行，也别把参数藏掉。
                return true;
            }
        }

        private void BuildRow(string key, ADOFAI.PropertyInfo info)
        {
            // Note 是整行说明文字，没有标签列也没有勾选框。
            if (info.type == PropertyType.Note)
            {
                Label note = new Label(ReadNoteText(info));
                note.style.fontSize = 12f;
                note.style.color = UiTheme.Current.TextMuted;
                note.style.whiteSpace = WhiteSpace.Normal;
                note.style.marginBottom = 10f;
                rowHost.Add(note);
                return;
            }

            bool canDisable = info.canBeDisabled;
            bool disabled = canDisable && EditorPropertyPanel.IsDisabled(target, info.name);
            bool byCondition = !CheckEnabled(info);
            bool partial = panel.InBatch && panel.BatchIsPartial(info.name);

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginBottom = 8f;
            row.style.minHeight = 32f;
            if (partial)
            {
                // 批量里只有部分事件有这一项：整行压暗，改之前就能看出来。
                row.style.opacity = 0.6f;
            }
            rowHost.Add(row);

            // 勾选框（canBeDisabled 才有）
            if (canDisable)
            {
                // 统一勾选框：未勾选也有可见描边（见 `UiToolkitHost.MakeCheckBox`）。
                bool checkEnabled = overlay != null && overlay.IsEditMode;
                VisualElement check = UiToolkitHost.MakeCheckBox(!disabled, checkEnabled);
                check.style.marginRight = 8f;
                if (checkEnabled)
                {
                    check.RegisterCallback<MouseDownEvent>(delegate
                    {
                        if (overlay != null && !overlay.AllowEdit())
                        {
                            return;
                        }
                        panel.SetDisabled(target, info.name,
                            !EditorPropertyPanel.IsDisabled(target, info.name));
                        Rebuild();
                    });
                }
                else
                {
                    // 只读下连「生效勾选框」也点不动 —— 那一项同样改谱面数据。
                    check.SetEnabled(false);
                }
                row.Add(check);
            }

            // 标签
            Label label = new Label(EditorPropertyPanel.ResolveLabel(target, info));
            label.style.fontSize = 13f;
            label.style.flexGrow = 1f;
            label.style.minWidth = 0f;
            label.style.marginRight = 8f;
            label.style.whiteSpace = WhiteSpace.Normal;
            bool dim = disabled || byCondition || partial;
            label.style.color = dim
                ? UiTheme.Current.TextMuted : UiTheme.Current.TextSecondary;
            label.pickingMode = PickingMode.Ignore;
            row.Add(label);

            // 参数栏的实时联动要按属性键找到这一行（滚到中间 / 标绿）。
            if (!string.IsNullOrEmpty(key))
            {
                rowVisuals[key] = row;
            }

            // 值控件
            //
            // **宽度按比例，不写死像素。** 原来固定 150px：面板拖宽了输入框
            // 还是那么长，右边空一大截；拖窄了它会挤掉标签。
            // 现在给它一个百分比 + 最小宽度，剩下的由标签列吃掉。
            VisualElement valueHost = new VisualElement();
            valueHost.style.flexShrink = 0f;
            valueHost.style.flexBasis = Length.Percent(48f);
            valueHost.style.minWidth = 90f;
            valueHost.style.maxWidth = Length.Percent(62f);
            bool readOnly = !(overlay != null && overlay.IsEditMode);
            if (disabled || byCondition)
            {
                valueHost.style.opacity = 0.45f;
                valueHost.SetEnabled(false);
            }
            else if (readOnly)
            {
                // 只读模式：控件整个点不动，而且压暗 —— 让作者一眼看出现在不能改。
                // 光靠写入时拦是不够的，输入框照样能敲、下拉照样能翻。
                valueHost.style.opacity = 0.5f;
                valueHost.SetEnabled(false);
            }
            row.Add(valueHost);

            BuildValue(valueHost, info, key);

            // 单位
            string unit = ResolveUnit(info);
            if (!string.IsNullOrEmpty(unit))
            {
                Label unitLabel = new Label(unit);
                unitLabel.style.fontSize = 11f;
                unitLabel.style.color = UiTheme.Current.TextMuted;
                unitLabel.style.marginLeft = 6f;
                unitLabel.style.flexShrink = 0f;
                unitLabel.pickingMode = PickingMode.Ignore;
                row.Add(unitLabel);
            }
        }

        // ── 控件 ─────────────────────────────────────────────────────

        private void BuildValue(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            switch (info.type)
            {
                case PropertyType.Bool:
                    BuildBool(host, info, key);
                    break;
                case PropertyType.Int:
                    BuildNumber(host, info, key, false);
                    break;
                case PropertyType.Float:
                    BuildNumber(host, info, key, true);
                    break;
                case PropertyType.String:
                case PropertyType.LongString:
                case PropertyType.File:
                    BuildText(host, info, key);
                    break;
                case PropertyType.Enum:
                    BuildEnum(host, info, key);
                    break;
                case PropertyType.Color:
                    BuildColor(host, info, key);
                    break;
                case PropertyType.Vector2:
                    BuildVector2(host, info, key);
                    break;
                case PropertyType.FloatPair:
                    BuildFloatPair(host, info, key);
                    break;
                case PropertyType.Vector2Range:
                    BuildVector2Range(host, info, key);
                    break;
                case PropertyType.MinMaxGradient:
                    BuildGradient(host, info, key);
                    break;
                case PropertyType.Tile:
                    BuildTile(host, info, key);
                    break;
                case PropertyType.Rating:
                    BuildRating(host, info, key);
                    break;
                case PropertyType.Note:
                    // 纯说明文字（原生 `PropertyControl_Note`）：没有输入框、没有按钮，
                    // 只是给作者看的一句提示 —— 高级滤镜页顶那条「警告！…」就是它。
                    BuildNote(host, info);
                    break;
                case PropertyType.ParticlePlayback:
                    // **这一条一直是漏的。** uGUI 参数栏（`UiInspectorPane.BuildParticle`）
                    // 和共享写入层（`EditorPropertyPanel.BuildParticlePlayback`）都做了，
                    // 只有 UITK 版没接 —— 于是迁过来之后，粒子事件的参数栏里
                    // 那一行显示的是「暂不支持」，**编辑粒子浮窗的入口就没了**。
                    BuildParticlePlayback(host, info, key);
                    break;
                case PropertyType.Export:
                    BuildExportButton(host);
                    break;
                case PropertyType.Array:
                case PropertyType.List:
                    // 这两个在用户能碰到的面板上从没出现过（原版也不在这里画），
                    // 留着明确的占位，别静默消失。
                    AddPlaceholder(host, "列表型参数，暂不支持");
                    break;
                default:
                    AddPlaceholder(host, "暂不支持");
                    break;
            }
        }

        /// <summary>
        /// 粒子那一行：播放 / 停止 / 重置 / 编辑 四颗按钮。
        ///
        /// **「编辑」是粒子浮窗的唯一入口** —— 少了这一行，用户就再也打不开那个窗。
        /// uGUI 版有两份实现（`UiInspectorPane.BuildParticle` 是纯 UI，
        /// `EditorPropertyPanel.BuildParticlePlayback` 是共享写入层那份），
        /// 这里照后者的语义重画一遍：**按钮状态直接读 ParticleSystem**，
        /// 不经过 `panel`（那一层的数据是事件属性，不是粒子状态）。
        ///
        /// 没有粒子对象时显示一行说明 —— 和 uGUI 版同一句话，用户看到的反馈一致。
        /// </summary>
        /// <summary>
        /// `PropertyType.Note` —— 一行说明文字。
        ///
        /// **不是可编辑的值。** 原生 `PropertyControl_Note` 就一句
        /// `noteText.text = RDString.Get(propertyInfo.noteKey)`。
        ///
        /// 以前这里走 default，显示成「暂不支持」—— 那个「暂不支持」是我方没实现，
        /// 不是游戏的问题。这句提示有时候很重要（比如高级滤镜里的警告）。
        ///
        /// 取不到本地化时退回键名本身，至少能看出「这里本来有一条提示」。
        /// </summary>
        private void BuildNote(VisualElement host, ADOFAI.PropertyInfo info)
        {
            string key = info == null ? null : info.noteKey;
            string text = null;
            if (!string.IsNullOrEmpty(key))
            {
                try
                {
                    text = RDString.Get(key);
                    // 查不到时 `RDString.Get` 会把键原样返回，那种情况当作没有。
                    if (string.Equals(text, key, StringComparison.Ordinal))
                    {
                        text = null;
                    }
                }
                catch (Exception)
                {
                    text = null;
                }
            }
            if (string.IsNullOrEmpty(text))
            {
                text = key ?? string.Empty;
            }

            Label note = new Label(text);
            note.style.fontSize = 12f;
            note.style.color = UiTheme.Current.TextMuted;
            // **允许折行。** 提示一般比一行长，截断等于把说明藏掉一半。
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.flexShrink = 0f;
            note.pickingMode = PickingMode.Ignore;
            host.Add(note);
        }

        private void BuildParticlePlayback(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            scrParticleDecoration decoration = null;
            try
            {
                if (target != null && scrDecorationManager.instance != null)
                {
                    decoration = scrDecorationManager.GetDecoration(target) as scrParticleDecoration;
                }
            }
            catch (Exception)
            {
                decoration = null;
            }

            ParticleSystem system = decoration == null ? null : decoration.particleSystem;
            if (system == null)
            {
                Label empty = new Label("（还没有对应的粒子对象）");
                empty.style.fontSize = 12f;
                empty.style.color = UiTheme.Current.TextMuted;
                empty.style.whiteSpace = WhiteSpace.NoWrap;
                host.Add(empty);
                return;
            }

            // 四颗按钮横排平分。**需求里要「编辑」**，而共享写入层那份只有三颗 ——
            // 因为那是给「参数栏里顺手控一下播放」用的；浮窗入口在 uGUI 的另一份里。
            // 这里四颗都放，UI Toolkit 只有一个参数栏，两种用途合一。
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexGrow = 1f;
            host.Add(row);

            string[] labels = { system.isPlaying ? "暂停" : "播放", "停止", "重置", "编辑" };
            for (int i = 0; i < labels.Length; i++)
            {
                int slot = i;
                VisualElement button = new VisualElement();
                button.style.flexGrow = 1f;
                button.style.flexBasis = 0f;
                button.style.height = 24f;
                button.style.marginRight = i == labels.Length - 1 ? 0f : 6f;
                button.style.backgroundColor = UiTheme.Current.SurfaceRaised;
                button.pickingMode = PickingMode.Position;
                Round(button, 4f);

                Label caption = new Label(labels[i]);
                caption.style.fontSize = 12f;
                caption.style.color = UiTheme.Current.TextPrimary;
                caption.style.unityTextAlign = TextAnchor.MiddleCenter;
                caption.style.whiteSpace = WhiteSpace.NoWrap;
                caption.pickingMode = PickingMode.Ignore;
                button.Add(caption);

                button.RegisterCallback<MouseEnterEvent>(delegate
                {
                    button.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
                });
                button.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    button.style.backgroundColor = UiTheme.Current.SurfaceRaised;
                });
                button.RegisterCallback<MouseDownEvent>(delegate { HandleParticleSlot(slot); });
                row.Add(button);
            }
        }

        /// <summary>
        /// 粒子行的四个动作。**权限判断走 `overlay.AllowEdit()`** ——
        /// 和 uGUI 版同一条闸：只读模式下按「编辑」也要能开窗（那只是看），
        /// 但播放/停止/重置会改运行时状态，所以整体拦在同一个入口。
        /// </summary>
        private void HandleParticleSlot(int slot)
        {
            if (target == null)
            {
                return;
            }

            // 「编辑」只看不改，不受只读闸门限制 —— 和 uGUI 版同一个语义。
            if (slot == 3)
            {
                // **先试 UI Toolkit 版**，建不出来才退回 uGUI 那扇。
                UiToolkitParticleWindow.Open(target);
                if (!UiToolkitParticleWindow.IsOpen)
                {
                    UiParticleWindow.Open(target);
                }
                return;
            }

            if (overlay != null && !overlay.AllowEdit())
            {
                return;
            }

            scrParticleDecoration particle = null;
            try
            {
                if (scrDecorationManager.instance != null)
                {
                    particle = scrDecorationManager.GetDecoration(target) as scrParticleDecoration;
                }
            }
            catch (Exception)
            {
                particle = null;
            }
            ParticleSystem system = particle == null ? null : particle.particleSystem;
            if (system == null)
            {
                return;
            }

            switch (slot)
            {
                case 0:
                    ParticleSystem.MainModule main = system.main;
                    main.useUnscaledTime = true;
                    if (system.isPlaying)
                    {
                        system.Pause();
                    }
                    else
                    {
                        system.Play();
                    }
                    break;
                case 1:
                    system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    break;
                case 2:
                    system.Clear();
                    break;
            }

            // 按钮上的「暂停 / 播放」要跟着变，下一轮轮询会重建。
            rebuildPending = true;
        }

        private void BuildBool(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            bool value = EditorPropertyPanel.SafeGet(target, info, false);
            AddSegment(host, new[] { "关", "开" }, value ? 1 : 0,
                delegate (int index) { Commit(key, index == 1); });
        }

        /// <summary>
        /// 数字框探针打过几次（上限 12，避免每次失焦都刷一行）。
        ///
        /// 用途只有一个：下次再报「清空回弹」，日志里能直接看到
        /// **是哪个字段、什么事件、当时框里是什么**，
        /// 不用再从现象往回猜（用户明确要求过：
        /// 「下次再遇到回弹，别描述现象，直接告诉我是哪个事件、哪个字段」）。
        /// </summary>
        private static int numberProbeCount;

        private void BuildNumber(VisualElement host, ADOFAI.PropertyInfo info,
            string key, bool isFloat)
        {
            float raw = EditorPropertyPanel.SafeGet(target, info, 0f);
            EditorTimelineView timeline = overlay == null ? null : overlay.Timeline;
            if (timeline != null && timeline.BlockDragActive
                && timeline.TryGetBlockDragPreview(target, key, out float preview))
            {
                raw = preview;
            }
            string text = isFloat
                ? EditorPropertyPanel.FormatFloat(raw)
                : EditorPropertyPanel.FormatInt(raw);

            TextField field = new TextField();
            field.value = text;
            StyleField(field);
            field.RegisterCallback<FocusOutEvent>(delegate (FocusOutEvent evt)
            {
                if (Main.VerboseLog && numberProbeCount < 12)
                {
                    numberProbeCount++;
                    UiToolkitHost.Log("[NumProbe] key=" + key
                        + " float=" + isFloat
                        + " empty=" + string.IsNullOrEmpty(field.value)
                        + " value=\"" + field.value + "\""
                        + " data=\"" + text + "\""
                        + " target=" + evt.target.GetType().Name
                        + " evt=" + evt.GetType().Name
                        + " back=" + Input.GetKeyDown(KeyCode.Backspace)
                        + " nativeFocus="
                        + (overlay != null && overlay.IsTextInputFocused()));
                }

                // **空值 / 解析不了：回落到属性默认值，照原版。**
                //
                // 原版 `PropertyControl_Text.Validate()` 就是这么写的：
                // 解析失败就 `result = (float)propertyInfo.value_default`，
                // 然后 `ValidateInput()` 把算出来的数写回输入框、再写进事件。
                // 也就是说原版**没有哪个数字框允许留空** ——
                // 用户核对了原版行为，选的是「完全照原版」。
                //
                // 这里和旧实现的差别只在**落点**：
                // 旧实现遇到空值时 Float 写 NaN、Int 什么都不写，
                // 但两个分支都不动框里的文字；下一轮轮询按数据重建面板时，
                // 框里的空串被数据的旧值填回去，看起来就是「清空又弹回来」。
                // 现在改成明确写入默认值并同步刷框，回弹就成了一次正常的提交。
                float parsed;
                if (string.IsNullOrEmpty(field.value)
                    || !EditorPropertyPanel.TryParseNumber(field.value, out parsed))
                {
                    float fallback = ResolveNumberDefault(info, isFloat);
                    Commit(key, isFloat ? (object)fallback : Mathf.RoundToInt(fallback));
                    // **框里的字也要立刻换成默认值。**
                    // 只写数据不刷框的话，这一帧还停在空串上，下一轮重建才变 ——
                    // 那正是用户说的「回弹」，只是晚了几十毫秒。
                    field.SetValueWithoutNotify(isFloat
                        ? EditorPropertyPanel.FormatFloat(fallback)
                        : EditorPropertyPanel.FormatInt(fallback));
                    return;
                }
                Commit(key, isFloat ? (object)parsed : Mathf.RoundToInt(parsed));
            });
            if (string.Equals(key, "floor", StringComparison.Ordinal)
                || string.Equals(key, "angleOffset", StringComparison.Ordinal)
                || string.Equals(key, "duration", StringComparison.Ordinal))
            {
                TimelineDragNumberBinding binding = new TimelineDragNumberBinding();
                binding.Key = key;
                binding.Info = info;
                binding.IsFloat = isFloat;
                binding.Field = field;
                timelineDragBindings.Add(binding);
            }
            host.Add(field);
        }

        /// <summary>
        /// 拖动事件块时数字框跟着预览值走。这里只 SetValueWithoutNotify 改文字，
        /// 不重建参数栏；松手后立刻回读提交后的真实数据。
        /// </summary>
        private void TickBlockDragPreview()
        {
            EditorTimelineView timeline = overlay == null ? null : overlay.Timeline;
            bool dragging = timeline != null && timeline.BlockDragActive;
            if (!dragging && !showingBlockDrag)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (dragging && now < nextBlockDragRefresh)
            {
                return;
            }
            nextBlockDragRefresh = dragging ? now + 0.05f : 0f;
            if (dragging && !showingBlockDrag)
            {
                CancelShortcutPulse();
                blockDragHighlightKeys.Clear();
                ClearHighlightKeys();
            }
            else if (!dragging)
            {
                blockDragHighlightKeys.Clear();
                ClearHighlightKeys();
            }
            showingBlockDrag = dragging;
            if (dragging)
            {
                blockDragHighlightKeys.Clear();
            }
            if (target == null || timelineDragBindings.Count == 0)
            {
                return;
            }

            for (int i = 0; i < timelineDragBindings.Count; i++)
            {
                TimelineDragNumberBinding binding = timelineDragBindings[i];
                float value;
                if (dragging)
                {
                    if (!timeline.TryGetBlockDragPreview(target, binding.Key, out value))
                    {
                        continue;
                    }
                }
                else
                {
                    value = EditorPropertyPanel.SafeGet(target, binding.Info, 0f);
                }

                string text = binding.IsFloat
                    ? EditorPropertyPanel.FormatFloat(value)
                    : EditorPropertyPanel.FormatInt(value);
                if (dragging)
                {
                    float committed = EditorPropertyPanel.SafeGet(target, binding.Info, 0f);
                    string committedText = binding.IsFloat
                        ? EditorPropertyPanel.FormatFloat(committed)
                        : EditorPropertyPanel.FormatInt(committed);
                    if (!string.Equals(committedText, text, StringComparison.Ordinal))
                    {
                        blockDragHighlightKeys.Add(binding.Key);
                    }
                }
                if (binding.Field == null || IsFocusedInside(binding.Field))
                {
                    continue;
                }
                if (!string.Equals(binding.Field.value, text, StringComparison.Ordinal))
                {
                    binding.Field.SetValueWithoutNotify(text);
                }
            }
            if (dragging)
            {
                SetBlockDragHighlightKeys(blockDragHighlightKeys);
            }
        }

        /// <summary>
        /// 一个数字属性「清空时该回落成什么」。
        ///
        /// 取 `PropertyInfo.value_default`（原版 `PropertyControl_Text.Validate`
        /// 用的就是它），再过一遍 `Validate` 夹进 min/max —— 默认值本身也可能
        /// 落在范围外（元数据里写的是原始默认值，不是夹过的值）。
        ///
        /// 取不到就退到当前值：宁可不动，也不要凭空写一个 0 进去。
        /// </summary>
        private float ResolveNumberDefault(ADOFAI.PropertyInfo info, bool isFloat)
        {
            float fallback = info == null
                ? 0f : EditorPropertyPanel.SafeGet(target, info, 0f);
            if (info == null || info.value_default == null)
            {
                return fallback;
            }
            try
            {
                float value = Convert.ToSingle(info.value_default,
                    System.Globalization.CultureInfo.InvariantCulture);
                if (float.IsNaN(value) || float.IsInfinity(value))
                {
                    return fallback;
                }
                return isFloat ? info.Validate(value) : info.Validate(Mathf.RoundToInt(value));
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>
        /// 高级滤镜的「滤镜」值是完整类名（`CameraFilterPack_XXX`），
        /// 只能从原生滤镜表里挑，手打几乎不可能对。
        /// 判据和 uGUI 版同一份（`IsAdvancedFilterKey`），别各写一遍 ——
        /// 少了这一条它会被当成普通字符串画成输入框（实测）。
        /// </summary>
        private void BuildText(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            // `tag` 是「空格分隔的多个标签」，不是一整串自由文本：
            // 非编辑态画成一排胶囊，编辑态才退回普通输入框。
            if (IsTagField(info, key))
            {
                BuildTagValue(host, info, key);
                return;
            }

            if (UiInspectorPane.IsAdvancedFilterKey(target, key))
            {
                BuildEnum(host, info, key);
                return;
            }

            TextField field = new TextField();
            field.value = EditorPropertyPanel.SafeGet(target, info, string.Empty);
            StyleField(field);
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                Commit(key, field.value ?? string.Empty);
            });

            // **`File` 类型要带「浏览」。** 原来它和 `String` 共用这一支，
            // 于是文件类参数只能手打文件名 —— 而原生那个 `_File` 控件
            // 一直是有选择器入口的（`RDEditorUtils.ShowFileSelectorFor*`）。
            if (info.type != PropertyType.File)
            {
                host.Add(field);
                return;
            }

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexGrow = 1f;
            field.style.flexGrow = 1f;
            field.style.flexShrink = 1f;
            row.Add(field);

            Button browse = new Button();
            browse.text = "浏览";
            StyleButton(browse);
            browse.style.width = 52f;
            browse.style.flexShrink = 0f;
            browse.style.marginLeft = 6f;
            browse.style.unityTextAlign = TextAnchor.MiddleCenter;
            browse.clicked += delegate
            {
                if (overlay != null && !overlay.AllowEdit())
                {
                    return;
                }
                PickAndCommitFile(key, info, delegate (string picked)
                {
                    field.SetValueWithoutNotify(picked);
                });
            };
            row.Add(browse);
            host.Add(row);
        }

        // ── 标签胶囊 ─────────────────────────────────────────────────
        //
        // `tag` 的值是「空格分隔的多个标签」（原生解码同一条约定：
        // `ffxMoveDecorationsPlus.Decode` 里的 `evnt["tag"].Split(' ')`）。
        // 一整串文本看不出边界、也删不掉单个标签，所以这里换一种画法：
        //   · 非编辑态：一颗标签一个胶囊，hover 出 `×`（删除不进编辑态）；
        //   · 点值区域：换成普通 TextField，可以整串改；
        //   · 编辑态按 Tab：按前缀补全，浅蓝小胶囊提示，再按 Tab 循环候选。
        //
        // 写入**只走 `owner.Commit`**（参数栏唯一的写入路径），不另开一条。

        private static bool IsTagField(ADOFAI.PropertyInfo info, string key)
        {
            // 只收字符串类：`tag` 在游戏元数据里是 String / LongString 两种之一，
            // 不是文件、颜色、枚举（那些即使同键也不该按标签处理）。
            if (info == null
                || (info.type != PropertyType.String && info.type != PropertyType.LongString))
            {
                return false;
            }
            string name = string.IsNullOrEmpty(key) ? info.name : key;
            // 游戏侧事件、装饰物、粒子都用 `tag` 这个键。将来出现 `xxxTags`
            // 之类的多标签字段，在这里放宽判定即可，不要在每个调用点各判一次。
            return string.Equals(name, "tag", StringComparison.OrdinalIgnoreCase);
        }

        private void BuildTagValue(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            TagFieldEditor editor = new TagFieldEditor(this, info, key);
            editor.Build(host);
        }

        /// <summary>
        /// 一个 `tag` 字段的整套视图。**状态是局部的**：编辑态、补全循环都在
        /// 这一个控件里，面板重建（切换选中）时整体丢掉重来，不需要外部同步。
        /// </summary>
        private sealed class TagFieldEditor
        {
            private const float PillHeight = 20f;
            private const float FieldHeight = 24f;
            private const float RemoveWidth = 13f;
            private const float LoopSize = 11f;

            // 标签胶囊：用户指定的深灰 #434346。hover 提亮一档，
            // 文字用近白、`×` 用次要灰，删除态用深底上的红。
            private static readonly Color PillFillColor =
                new Color32(0x43, 0x43, 0x46, 0xFF);
            private static readonly Color PillHoverColor =
                new Color32(0x4E, 0x4E, 0x52, 0xFF);
            private static readonly Color PillTextColor =
                new Color32(0xF3, 0xF3, 0xF4, 0xFF);
            private static readonly Color PillMutedColor =
                new Color32(0xA5, 0xA4, 0x9B, 0xCC);
            private static readonly Color PillDeleteHot =
                new Color32(0xEF, 0x44, 0x44, 0xFF);

            // 补全提示的浅蓝。**半透明**，和上面的实心标签胶囊区分开。
            private static readonly Color SuggestFill = new Color(0.42f, 0.69f, 1f, 0.24f);
            private static readonly Color SuggestBorder = new Color(0.56f, 0.78f, 1f, 0.50f);
            private static readonly Color SuggestTextColor = new Color(0.80f, 0.91f, 1f, 1f);

            private readonly UiToolkitPropertyPane owner;
            private readonly ADOFAI.PropertyInfo info;
            private readonly string key;

            private VisualElement root;
            private VisualElement pillLayer;
            private VisualElement emptyBox;
            private TextField field;

            // 输入时的自动下拉。**挂在 `rowHost` 上**（不是本行里）：
            // 挂在本行里会被后面的行盖住，也画不出输入框的范围。
            private VisualElement dropdown;
            private readonly List<string> candidates = new List<string>(6);
            private int dropdownIndex;

            private bool editing;
            /// <summary>
            /// 上一次画胶囊时数据里的那个值。撤回 / 联机修改不会重建面板，
            /// 靠定时比较它和 `ReadValue()` 来发现变化。
            /// </summary>
            private string shownValue;

            internal TagFieldEditor(UiToolkitPropertyPane owner,
                ADOFAI.PropertyInfo info, string key)
            {
                this.owner = owner;
                this.info = info;
                this.key = key;
            }

            internal void Build(VisualElement host)
            {
                root = new VisualElement();
                root.style.flexGrow = 1f;
                root.style.flexShrink = 1f;
                root.style.minHeight = FieldHeight;
                root.style.justifyContent = Justify.Center;

                // 编辑态：就是参数栏里那个普通输入框，外观和别的字符串字段一致。
                field = new TextField();
                owner.StyleField(field);
                field.style.display = DisplayStyle.None;
                field.style.flexGrow = 1f;
                field.style.flexShrink = 1f;
                field.RegisterCallback<FocusOutEvent>(delegate { EndEdit(); });
                field.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
                field.RegisterCallback<ChangeEvent<string>>(delegate
                {
                    if (!editing)
                    {
                        return;
                    }
                    // 用户自己改了字：按新的前缀重新拉一次下拉。
                    RefreshDropdown();
                });
                field.RegisterCallback<KeyUpEvent>(delegate (KeyUpEvent evt)
                {
                    // Tab / 上下 / 回车在 KeyDown 里已经处理过，别再重算把
                    // 循环位置冲掉；其余键（打字、退格、左右移动）都重算。
                    if (!editing || evt.keyCode == KeyCode.Tab
                        || evt.keyCode == KeyCode.UpArrow
                        || evt.keyCode == KeyCode.DownArrow
                        || evt.keyCode == KeyCode.Return
                        || evt.keyCode == KeyCode.KeypadEnter)
                    {
                        return;
                    }
                    RefreshDropdown();
                });
                field.RegisterCallback<PointerDownEvent>(delegate
                {
                    // 点一下换了光标位置：候选按新位置重新算。
                    if (editing)
                    {
                        RefreshDropdown();
                    }
                });
                root.Add(field);

                // 非编辑态：**输入框外框 + 框内一排标签胶囊**。空值时框里放占位字。
                pillLayer = new VisualElement();
                pillLayer.style.flexDirection = FlexDirection.Row;
                pillLayer.style.flexWrap = Wrap.Wrap;
                pillLayer.style.alignItems = Align.Center;
                pillLayer.style.minHeight = FieldHeight;
                // 和 TextField 同一套外观（FieldFill / FieldBorder / Sm 圆角），
                // 切进编辑态时只换内容、不换框，视觉上不跳。
                pillLayer.style.paddingLeft = 5f;
                pillLayer.style.paddingRight = 5f;
                pillLayer.style.backgroundColor = UiTheme.Current.FieldFill;
                Border(pillLayer, UiTheme.Current.FieldBorder);
                owner.Round(pillLayer, UiRadius.Sm);
                // 点胶囊层的任意空白 / 胶囊本身都进入编辑（`×` 会自己截停事件）。
                pillLayer.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    if (evt.button == 0)
                    {
                        BeginEdit();
                    }
                });
                root.Add(pillLayer);

                emptyBox = BuildEmptyHint();
                pillLayer.Add(emptyBox);

                // 下拉先建好，等编辑态第一次有候选时再挂到 rowHost（见 ShowDropdown）。
                dropdown = BuildDropdown();

                RefreshPills();
                host.Add(root);

                // **撤回 / 联机改值不会重建面板**：`TickPane` 只比较选中项引用，
                // 数据被外部改回时同一个 `LevelEvent` 还在，面板不会动。
                // 胶囊自己盯一下数据：变了就重画（只重画胶囊层，不重建行）。
                root.schedule.Execute(delegate (TimerState state)
                {
                    if (editing)
                    {
                        return;
                    }
                    string current = ReadValue();
                    if (!string.Equals(current, shownValue, StringComparison.Ordinal))
                    {
                        RefreshPills();
                    }
                }).Every(150);
            }

            // ── 非编辑态 ─────────────────────────────────────────────

            /// <summary>
            /// 空值占位。**它只负责一行字** —— 输入框外框已经由 `pillLayer`
            /// 自己画好了，再套一层框会变成双边框。
            /// </summary>
            private VisualElement BuildEmptyHint()
            {
                Label hint = new Label("点击添加标签");
                hint.style.height = FieldHeight;
                hint.style.flexGrow = 1f;
                // 占位也按编辑态字号来，否则点进去字会「变大一档」。
                hint.style.fontSize = 13f;
                hint.style.color = UiTheme.Current.FieldPlaceholder;
                hint.style.unityTextAlign = TextAnchor.MiddleLeft;
                hint.style.paddingLeft = 1f;
                hint.pickingMode = PickingMode.Ignore;
                return hint;
            }

            private void RefreshPills()
            {
                if (pillLayer == null)
                {
                    return;
                }
                // 标签数量很少，整层重建比做差量更不容易漏状态。
                pillLayer.Clear();
                string value = ReadValue();
                shownValue = value;
                string[] tags = TagText.Split(value);
                emptyBox.style.display = tags.Length == 0
                    ? DisplayStyle.Flex : DisplayStyle.None;
                pillLayer.Add(emptyBox);
                for (int i = 0; i < tags.Length; i++)
                {
                    pillLayer.Add(BuildPill(tags[i], i));
                }
            }

            private VisualElement BuildPill(string tag, int index)
            {
                VisualElement pill = new VisualElement();
                pill.style.height = PillHeight;
                pill.style.flexDirection = FlexDirection.Row;
                pill.style.alignItems = Align.Center;
                pill.style.paddingLeft = 8f;
                pill.style.marginRight = 4f;
                // 上下各 2：20 高的胶囊 + 4 = 24，正好贴满输入框内高。
                pill.style.marginTop = 2f;
                pill.style.marginBottom = 2f;
                pill.style.backgroundColor = PillFillColor;
                // 不收缩：flex 默认会先把它压窄，永远走不到换行那一步。
                pill.style.flexShrink = 0f;
                owner.Round(pill, PillHeight * 0.5f);

                Label text = new Label(tag);
                // **和编辑态 TextField 同字号**：切进切出时文字不能跳大小。
                text.style.fontSize = 13f;
                text.style.color = PillTextColor;
                text.style.maxWidth = 200f;
                text.style.overflow = Overflow.Hidden;
                text.style.textOverflow = TextOverflow.Ellipsis;
                text.style.whiteSpace = WhiteSpace.NoWrap;
                text.style.flexShrink = 0f;
                text.pickingMode = PickingMode.Ignore;
                pill.Add(text);

                // `×` 平时**隐藏但保留宽度**：不留宽度的话鼠标一进胶囊就变宽，
                // 整排标签会跟着抖一下。删除动作自己截停事件，不进入编辑态。
                VisualElement remove = new VisualElement();
                remove.style.width = RemoveWidth;
                remove.style.height = PillHeight;
                remove.style.alignItems = Align.Center;
                remove.style.justifyContent = Justify.Center;
                remove.style.flexShrink = 0f;
                remove.style.visibility = Visibility.Hidden;
                remove.pickingMode = PickingMode.Position;

                Label cross = new Label("×");
                cross.style.fontSize = 13f;
                cross.style.color = PillMutedColor;
                cross.style.unityTextAlign = TextAnchor.MiddleCenter;
                cross.pickingMode = PickingMode.Ignore;
                remove.Add(cross);
                pill.Add(remove);

                pill.RegisterCallback<MouseEnterEvent>(delegate
                {
                    remove.style.visibility = Visibility.Visible;
                    cross.style.color = PillDeleteHot;
                    pill.style.backgroundColor = PillHoverColor;
                });
                pill.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    remove.style.visibility = Visibility.Hidden;
                    cross.style.color = PillMutedColor;
                    pill.style.backgroundColor = PillFillColor;
                });
                remove.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    // 关键：停在这里，不能再冒泡到 pillLayer —— 否则删完标签
                    // 顺手把输入框也切进了编辑态。
                    evt.StopPropagation();
                    RemoveTag(index);
                });
                return pill;
            }

            private void RemoveTag(int index)
            {
                if (owner.overlay != null && !owner.overlay.AllowEdit())
                {
                    return;
                }
                List<string> tags = new List<string>(TagText.Split(ReadValue()));
                if (index < 0 || index >= tags.Count)
                {
                    return;
                }
                tags.RemoveAt(index);
                owner.Commit(key, TagText.Join(tags));
                RefreshPills();
            }

            // ── 编辑态 ───────────────────────────────────────────────

            private void BeginEdit()
            {
                if (editing)
                {
                    return;
                }
                if (owner.overlay != null && !owner.overlay.AllowEdit())
                {
                    return;
                }
                editing = true;
                dropdownIndex = 0;
                candidates.Clear();
                field.SetValueWithoutNotify(ReadValue() ?? string.Empty);
                field.style.display = DisplayStyle.Flex;
                pillLayer.style.display = DisplayStyle.None;
                HideDropdown();
                // 点击事件还在派发，等这一帧过完再抢焦点；同一帧里抢会被
                // 点击的默认处理顶掉（光标不出现，只能再点一次）。
                // 参数写成 `TimerState`：`IVisualElementScheduler` 有两个 `Execute`
                // 重载，无参的委托会报 CS0121 二义性（实测）。
                field.schedule.Execute(delegate (TimerState state)
                {
                    if (!editing)
                    {
                        return;
                    }
                    field.Focus();
                    SelectCaret(field.value == null ? 0 : field.value.Length);
                    RefreshDropdown();
                }).ExecuteLater(16);
            }

            /// <summary>
            /// 退出编辑态：把文本规范化后写回，再换回胶囊。
            ///
            /// **主路径是失焦**（用户原话「改完点下一个参数栏的」），Enter 也走这里；
            /// 点进来又原样点出去时值没变，不写、不占撤销。
            /// </summary>
            private void EndEdit()
            {
                if (!editing)
                {
                    return;
                }
                string raw = ReadValue() ?? string.Empty;
                string entered = field.value ?? string.Empty;
                string value = TagText.Normalize(entered);
                editing = false;
                candidates.Clear();
                dropdownIndex = 0;
                HideDropdown();
                field.style.display = DisplayStyle.None;
                pillLayer.style.display = DisplayStyle.Flex;

                // **文本一个字都没动就不写**：只是点进来看一眼再点出去，
                // 不该因为「顺手把双空格规范成单空格」白占一步撤销。
                if (!string.Equals(entered, raw, StringComparison.Ordinal))
                {
                    owner.Commit(key, value);
                }
                RefreshPills();

                // 元素已经藏起来了，但键盘焦点可能还挂在它身上 ——
                // 不主动放掉的话，退出编辑后继续敲字会改到隐藏的框里。
                try
                {
                    field.Blur();
                }
                catch (Exception)
                {
                    // 已经失焦（本次就是 FocusOut 触发的）时会走到这里，忽略。
                }
            }

            private void OnKeyDown(KeyDownEvent evt)
            {
                if (evt.keyCode == KeyCode.Tab && !evt.shiftKey)
                {
                    // 下拉里有候选：Tab = 接受当前选中项，并把选中项移到下一个
                    // （连续 Tab 就是循环）。没有候选时不拦截，让 Tab 正常移焦点。
                    if (TryAcceptSuggestion())
                    {
                        // 捕获阶段就截停：事件到不了 `__input`，TextField 那套
                        // 「Tab 移焦点 / 插入制表符」的处理因此不会跑。
                        // （不需要 `PreventDefault`，它在 UITK 里已标过时。）
                        evt.StopPropagation();
                        evt.StopImmediatePropagation();
                    }
                    return;
                }
                if (evt.keyCode == KeyCode.DownArrow && candidates.Count > 0)
                {
                    // 上下键只移动下拉的选中项，不写文本；Tab 才真正落下去。
                    dropdownIndex = (dropdownIndex + 1) % candidates.Count;
                    RenderDropdown();
                    evt.StopPropagation();
                    evt.StopImmediatePropagation();
                    return;
                }
                if (evt.keyCode == KeyCode.UpArrow && candidates.Count > 0)
                {
                    dropdownIndex = (dropdownIndex - 1 + candidates.Count) % candidates.Count;
                    RenderDropdown();
                    evt.StopPropagation();
                    evt.StopImmediatePropagation();
                    return;
                }
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    // 回车：有候选先接受，再提交并结束编辑。
                    if (candidates.Count > 0)
                    {
                        AcceptCandidate(dropdownIndex);
                    }
                    evt.StopPropagation();
                    evt.StopImmediatePropagation();
                    EndEdit();
                    return;
                }
                if (evt.keyCode == KeyCode.Escape && candidates.Count > 0)
                {
                    // 第一次 Esc 只收下拉；再按一次才走 UITK 默认的「恢复文本并退出」。
                    candidates.Clear();
                    HideDropdown();
                    evt.StopPropagation();
                    evt.StopImmediatePropagation();
                }
            }

            // ── 补全 ─────────────────────────────────────────────────

            /// <summary>
            /// 按 Tab：接受下拉里当前高亮的候选。
            ///
            /// **高亮不预先跳到下一项**：补完后高亮仍停在刚补的那一项，
            /// 这样「输入框里的值」和「下拉里高亮的行」永远是同一条。
            /// 只有当前 token 已经等于高亮项时（刚补过），这一下才轮到下一项 ——
            /// 连续 Tab 仍然能循环，只是高亮跟着结果走。
            ///
            /// 返回 false = 没有可补全的，调用方不要拦截 Tab（让焦点正常走）。
            /// </summary>
            private bool TryAcceptSuggestion()
            {
                if (candidates.Count == 0)
                {
                    return false;
                }
                int index = Mathf.Clamp(dropdownIndex, 0, candidates.Count - 1);

                // 上一次 Tab 刚把这一项补进去：这次换下一个（循环）。
                if (candidates.Count > 1
                    && string.Equals(CurrentToken(), candidates[index],
                        StringComparison.Ordinal))
                {
                    index = (index + 1) % candidates.Count;
                }

                AcceptCandidate(index);
                dropdownIndex = index;
                if (candidates.Count <= 1)
                {
                    // 只有一个候选：补完就没什么可循环的，收起下拉。
                    candidates.Clear();
                    HideDropdown();
                    return true;
                }
                RenderDropdown();
                return true;
            }

            /// <summary>光标所在的那一段（空格分隔的 token），用于判断「刚补过没有」。</summary>
            private string CurrentToken()
            {
                string text = field.value ?? string.Empty;
                int caret = GetCaret(text.Length);
                int start = caret;
                while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                {
                    start--;
                }
                int end = caret;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }
                return text.Substring(start, end - start);
            }

            /// <summary>
            /// 把候选写进输入框，替换光标所在的那个 token。
            /// **不重算候选**：连续 Tab 要在同一批候选里循环。
            /// </summary>
            private void AcceptCandidate(int index)
            {
                if (index < 0 || index >= candidates.Count)
                {
                    return;
                }
                string candidate = candidates[index];
                string text = field.value ?? string.Empty;
                int caret = GetCaret(text.Length);
                int start = caret;
                while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                {
                    start--;
                }
                int end = caret;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }
                string updated = text.Substring(0, start) + candidate + text.Substring(end);
                field.SetValueWithoutNotify(updated);
                SelectCaret(start + candidate.Length);
            }

            /// <summary>
            /// 重算候选并显示下拉。文本变化、光标移动、进入编辑态时都会调。
            ///
            /// 和 `AcceptCandidate` 分开：接受候选后不重算，才能连续 Tab 循环。
            /// </summary>
            private void RefreshDropdown()
            {
                if (!editing || dropdown == null)
                {
                    HideDropdown();
                    return;
                }
                string text = field.value ?? string.Empty;
                int caret = GetCaret(text.Length);
                int start = caret;
                while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                {
                    start--;
                }
                int end = caret;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }
                string typed = text.Substring(start, caret - start);
                string whole = text.Substring(start, end - start);

                candidates.Clear();
                dropdownIndex = 0;
                if (typed.Length > 0)
                {
                    candidates.AddRange(MatchCandidates(typed, whole));
                }
                if (candidates.Count == 0)
                {
                    HideDropdown();
                    return;
                }
                ShowDropdown();
            }

            /// <summary>
            /// 前缀匹配。**当前事件的第一个标签置顶**（用户要的「上次点击的
            /// 事件的标签，取首标签」），其余按全谱出现次数从多到少。
            /// </summary>
            private List<string> MatchCandidates(string typed, string whole)
            {
                // 最多 6 个：下拉只显示 6 行，列表本身也截到 6，
                // 高亮索引永远不会因为「超出行数被重置」而跳回第一项。
                List<string> result = new List<string>(6);
                string primary = TagText.First(ReadValue());
                if (!string.IsNullOrEmpty(primary)
                    && primary.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(primary, whole, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(primary);
                }

                List<string> order = TagVocabulary.Ordered();
                for (int i = 0; i < order.Count && result.Count < 6; i++)
                {
                    string candidate = order[i];
                    if (string.Equals(candidate, primary, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!candidate.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.Equals(candidate, whole, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    result.Add(candidate);
                }
                return result;
            }

            /// <summary>
            /// 下拉浮层。**挂在 `owner.rowHost` 上**（不是本行里）：
            /// 挂行里会被后面的参数行盖住。宽度跟输入框一致，位置由 `ShowDropdown` 算。
            /// </summary>
            private VisualElement BuildDropdown()
            {
                VisualElement box = new VisualElement();
                box.style.position = Position.Absolute;
                box.style.backgroundColor = UiTheme.Current.SurfaceRaised;
                Border(box, UiTheme.Current.ModuleBorder);
                owner.Round(box, UiRadius.Sm);
                box.style.paddingTop = 3f;
                box.style.paddingBottom = 3f;
                box.style.display = DisplayStyle.None;
                // **不接鼠标**：点它会把焦点从输入框抢走（FocusOut 直接退出编辑）。
                // 选择和接受都在键盘上完成（上下键 / Tab / 回车）。
                box.pickingMode = PickingMode.Ignore;
                return box;
            }

            private void ShowDropdown()
            {
                if (dropdown == null || owner.rowHost == null || candidates.Count == 0)
                {
                    HideDropdown();
                    return;
                }
                if (dropdown.parent == null)
                {
                    // 追加到 rowHost 末尾：绘制顺序在最后，才能盖住下面的参数行。
                    owner.rowHost.Add(dropdown);
                }

                Rect host = owner.rowHost.worldBound;
                Rect fieldRect = root.worldBound;
                if (fieldRect.width < 1f || host.width < 1f)
                {
                    // 布局还没跑完：等一帧再摆，别把下拉放到错误的位置。
                    root.schedule.Execute(delegate (TimerState state)
                    {
                        if (editing)
                        {
                            ShowDropdown();
                        }
                    }).ExecuteLater(16);
                    return;
                }
                // 绝对定位的 `left/top` 相对**父元素 padding box**，
                // 而 `worldBound` 是 border box —— 要减掉 rowHost 的 padding。
                dropdown.style.left = fieldRect.x - host.x - owner.rowHost.resolvedStyle.paddingLeft;
                dropdown.style.top = fieldRect.y - host.y - owner.rowHost.resolvedStyle.paddingTop
                    + FieldHeight + 2f;
                dropdown.style.width = Mathf.Max(150f, fieldRect.width);
                dropdown.style.display = DisplayStyle.Flex;
                RenderDropdown();
            }

            private void RenderDropdown()
            {
                if (dropdown == null)
                {
                    return;
                }
                dropdown.Clear();
                int limit = candidates.Count; // MatchCandidates 已截到 6
                // 绝对定位元素的 auto 高度不稳，显式给：行数 × 24 + 上下 3。
                dropdown.style.height = limit * 24f + 6f;
                for (int i = 0; i < limit; i++)
                {
                    bool selected = i == dropdownIndex;
                    VisualElement row = new VisualElement();
                    row.style.height = 24f;
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.alignItems = Align.Center;
                    row.style.paddingLeft = 8f;
                    row.style.paddingRight = 6f;
                    row.style.marginLeft = 2f;
                    row.style.marginRight = 2f;
                    if (selected)
                    {
                        row.style.backgroundColor = UiTheme.Current.SelectedFill;
                        owner.Round(row, 4f);
                    }

                    Label name = new Label(candidates[i]);
                    name.style.fontSize = 13f;
                    name.style.color = UiTheme.Current.TextPrimary;
                    name.style.flexGrow = 1f;
                    name.style.minWidth = 0f;
                    name.style.whiteSpace = WhiteSpace.NoWrap;
                    name.style.overflow = Overflow.Hidden;
                    name.style.textOverflow = TextOverflow.Ellipsis;
                    name.pickingMode = PickingMode.Ignore;
                    row.Add(name);

                    // 每一行都有 Tab 提示；当前选中项带循环图标
                    // （表示再按 Tab 会换下一个，连续 Tab 就是循环）。
                    row.Add(BuildTabHint(selected));
                    dropdown.Add(row);
                }
            }

            private VisualElement BuildTabHint(bool selected)
            {
                VisualElement pill = new VisualElement();
                pill.style.height = 14f;
                pill.style.flexDirection = FlexDirection.Row;
                pill.style.alignItems = Align.Center;
                pill.style.paddingLeft = 5f;
                pill.style.paddingRight = 5f;
                pill.style.marginLeft = 6f;
                pill.style.flexShrink = 0f;
                pill.style.backgroundColor = selected
                    ? SuggestFill
                    : new Color(SuggestFill.r, SuggestFill.g, SuggestFill.b, 0.10f);
                Border(pill, selected
                    ? SuggestBorder
                    : new Color(SuggestBorder.r, SuggestBorder.g, SuggestBorder.b, 0.20f));
                owner.Round(pill, 7f);
                pill.pickingMode = PickingMode.Ignore;

                Label tab = new Label("Tab");
                tab.style.fontSize = 9f;
                tab.style.color = selected
                    ? SuggestTextColor
                    : new Color(SuggestTextColor.r, SuggestTextColor.g,
                        SuggestTextColor.b, 0.55f);
                tab.style.whiteSpace = WhiteSpace.NoWrap;
                tab.pickingMode = PickingMode.Ignore;
                pill.Add(tab);

                if (selected)
                {
                    // 循环图标：用 `Painter2D` 画，不引图片资源。
                    VisualElement loop = new VisualElement();
                    loop.style.width = LoopSize;
                    loop.style.height = LoopSize;
                    loop.style.marginLeft = 3f;
                    loop.style.flexShrink = 0f;
                    loop.pickingMode = PickingMode.Ignore;
                    loop.generateVisualContent += DrawLoopGlyph;
                    pill.Add(loop);
                }
                return pill;
            }

            private void HideDropdown()
            {
                if (dropdown == null)
                {
                    return;
                }
                dropdown.style.display = DisplayStyle.None;
                if (dropdown.parent != null)
                {
                    dropdown.RemoveFromHierarchy();
                }
            }

            /// <summary>
            /// 上横线 + 右箭头、下横线 + 左箭头（用户给的 SVG 语义）。
            /// 坐标都按 11×11 的小方格算，不随字号变。
            /// </summary>
            private static void DrawLoopGlyph(MeshGenerationContext mgc)
            {
                Painter2D painter = mgc.painter2D;
                painter.strokeColor = SuggestTextColor;
                painter.fillColor = SuggestTextColor;
                painter.lineWidth = 1.2f;

                painter.BeginPath();
                painter.MoveTo(new Vector2(1.5f, 3.2f));
                painter.LineTo(new Vector2(8.6f, 3.2f));
                painter.Stroke();

                painter.BeginPath();
                painter.MoveTo(new Vector2(9.6f, 3.2f));
                painter.LineTo(new Vector2(6.6f, 1.4f));
                painter.LineTo(new Vector2(6.6f, 5.0f));
                painter.ClosePath();
                painter.Fill();

                painter.BeginPath();
                painter.MoveTo(new Vector2(2.4f, 7.8f));
                painter.LineTo(new Vector2(9.5f, 7.8f));
                painter.Stroke();

                painter.BeginPath();
                painter.MoveTo(new Vector2(1.4f, 7.8f));
                painter.LineTo(new Vector2(4.4f, 6.0f));
                painter.LineTo(new Vector2(4.4f, 9.6f));
                painter.ClosePath();
                painter.Fill();
            }

            // ── 取值 / 光标 ──────────────────────────────────────────

            private string ReadValue()
            {
                return EditorPropertyPanel.SafeGet(owner.target, info, string.Empty) ?? string.Empty;
            }

            private ITextSelection Selection()
            {
                // 真正装字的是 `__input` 里那个 TextElement；直接 Q<TextElement>()
                // 会先命中外面那个标签（见 UiToolkitHost.FieldTextElement 的注释）。
                TextElement text = UiToolkitHost.FieldTextElement(field);
                return text as ITextSelection;
            }

            private int GetCaret(int fallback)
            {
                ITextSelection selection = Selection();
                int caret = selection == null ? fallback : selection.cursorIndex;
                if (caret < 0 || caret > fallback)
                {
                    caret = fallback;
                }
                return caret;
            }

            private void SelectCaret(int position)
            {
                ITextSelection selection = Selection();
                if (selection == null)
                {
                    return;
                }
                try
                {
                    // 参数是 (cursorIndex, selectIndex)：两个都给同一位 = 光标。
                    selection.SelectRange(position, position);
                }
                catch (Exception)
                {
                    // 元素还没进面板时会抛，忽略（下一帧还有机会）。
                }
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

        /// <summary>
        /// 标签文本的拆分 / 合并。游戏侧按空格切，这里读的时候宽容一点
        /// （制表符、全角空格都算分隔），写回去统一用单个半角空格。
        /// </summary>
        private static class TagText
        {
            internal static string[] Split(string value)
            {
                if (string.IsNullOrEmpty(value))
                {
                    return new string[0];
                }
                List<string> parts = new List<string>();
                int i = 0;
                while (i < value.Length)
                {
                    while (i < value.Length && char.IsWhiteSpace(value[i]))
                    {
                        i++;
                    }
                    int start = i;
                    while (i < value.Length && !char.IsWhiteSpace(value[i]))
                    {
                        i++;
                    }
                    if (i > start)
                    {
                        parts.Add(value.Substring(start, i - start));
                    }
                }
                return parts.ToArray();
            }

            internal static string Join(List<string> tags)
            {
                if (tags == null || tags.Count == 0)
                {
                    return string.Empty;
                }
                return string.Join(" ", tags.ToArray());
            }

            internal static string Normalize(string value)
            {
                return Join(new List<string>(Split(value)));
            }

            /// <summary>取第一个标签（当前事件的「首标签」，补全时置顶的那一个）。</summary>
            internal static string First(string value)
            {
                string[] tags = Split(value);
                return tags.Length == 0 ? null : tags[0];
            }
        }

        /// <summary>
        /// 全谱标签词库。**缓存 1 秒**：每敲一个键都遍历几千个事件不划算，
        /// 而补全对「刚刚在别处新增的标签」晚一个键出现完全可以接受。
        /// </summary>
        private static class TagVocabulary
        {
            private static List<string> ordered;
            private static int eventCount = -1;
            private static object cacheOwner;
            private static float expire;

            internal static List<string> Ordered()
            {
                scnEditor editor = scnEditor.instance;
                if (editor == null || editor.events == null)
                {
                    return new List<string>();
                }
                float now = Time.unscaledTime;
                if (ordered != null && ReferenceEquals(cacheOwner, editor)
                    && eventCount == editor.events.Count && now < expire)
                {
                    return ordered;
                }

                Dictionary<string, int> frequency =
                    new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < editor.events.Count; i++)
                {
                    LevelEvent item = editor.events[i];
                    if (item == null)
                    {
                        continue;
                    }
                    string raw;
                    if (!item.TryGet<string>("tag", out raw) || string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }
                    string[] tags = TagText.Split(raw);
                    for (int t = 0; t < tags.Length; t++)
                    {
                        int uses;
                        frequency.TryGetValue(tags[t], out uses);
                        frequency[tags[t]] = uses + 1;
                    }
                }

                List<KeyValuePair<string, int>> pairs =
                    new List<KeyValuePair<string, int>>(frequency);
                pairs.Sort(delegate (KeyValuePair<string, int> a, KeyValuePair<string, int> b)
                {
                    // 用得多的优先；同样多时按字典序，保证每次顺序一致
                    // （顺序不稳的话 Tab 循环会「跳来跳去」）。
                    int byCount = b.Value.CompareTo(a.Value);
                    return byCount != 0 ? byCount : string.CompareOrdinal(a.Key, b.Key);
                });

                List<string> next = new List<string>(pairs.Count);
                for (int i = 0; i < pairs.Count; i++)
                {
                    next.Add(pairs[i].Key);
                }
                ordered = next;
                eventCount = editor.events.Count;
                cacheOwner = editor;
                expire = now + 1f;
                return ordered;
            }
        }

        /// <summary>
        /// 选一个文件进来 —— **包括原生 `BrowseButton` 那两件我们之前漏掉的事**。
        ///
        /// 反编译 `BrowseButton.BrowseFile` / `PropertyControl_Toggle.ProcessFile`
        /// 之后对齐过来的三件事，缺一件都会静默失败：
        ///
        /// 1. **谱面没存过就不许选。** 选择器会把文件**复制进谱面目录**，
        ///    那个目录还不存在时游戏会弹 `SaveBeforeSongImport` /
        ///    `…ImageImport` / `…VideoImport` 并中止 —— 我们如果直接开选择器，
        ///    文件会落到上一张谱的目录里。
        /// 2. **音频选到 mp3 要先转 ogg。** 游戏只认 ogg；直接写 mp3 路径
        ///    会变成「选了但播不出声」的静默失败。原生走 `PopupType.OggEncode`，
        ///    转完由回调写值。
        /// 3. 用户取消（返回空）时**不写数据**，否则会把原值冲成空串。
        /// </summary>
        private void PickAndCommitFile(string key, ADOFAI.PropertyInfo info,
            Action<string> applyToUi)
        {
            if (info == null)
            {
                return;
            }
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return;
            }

            // ── ① 谱面必须已经存过 ────────────────────────────
            // `ADOBase.levelPath` 为空 = 还没存过，选文件无处可落。
            if (string.IsNullOrEmpty(ADOBase.levelPath))
            {
                try
                {
                    scnEditor.PopupType popup = scnEditor.PopupType.SaveBeforeSongImport;
                    switch (info.fileType)
                    {
                        case ADOFAI.FileType.Image:
                            popup = scnEditor.PopupType.SaveBeforeImageImport;
                            break;
                        case ADOFAI.FileType.Video:
                            popup = scnEditor.PopupType.SaveBeforeVideoImport;
                            break;
                    }
                    editor.ShowPopup(true, popup);
                }
                catch (Exception exception)
                {
                    Main.Logger.Warning("[参数栏] 打开「先存盘」提示失败：" + exception.Message);
                }
                return;
            }

            // ── ② 拉起选择器 ──────────────────────────────────
            string picked = null;
            try
            {
                switch (info.fileType)
                {
                    case ADOFAI.FileType.Audio:
                        picked = RDEditorUtils.ShowFileSelectorForAudio(
                            RDString.Get("editor.dialog.selectSound"), -1L);
                        break;
                    case ADOFAI.FileType.Image:
                        picked = RDEditorUtils.ShowFileSelectorForImage(
                            RDString.Get("editor.dialog.selectImage"), -1L);
                        break;
                    case ADOFAI.FileType.Video:
                        picked = RDEditorUtils.ShowFileSelectorForVideo(
                            RDString.Get("editor.dialog.selectVideo"), -1L);
                        break;
                }
            }
            catch (Exception exception)
            {
                Main.Logger.Error("[参数栏] 打开文件选择器失败：" + exception);
                return;
            }
            if (string.IsNullOrEmpty(picked))
            {
                // 用户取消：**不要写数据**。
                return;
            }

            // ── ③ mp3 先转 ogg ────────────────────────────────
            // 原生：`editor.soundToConvert = filename; soundConversionCallback = …;
            //        ShowPopup(true, PopupType.OggEncode)`
            // 转完弹窗会把**新文件名**交给回调，那时才写值。
            if (info.fileType == ADOFAI.FileType.Audio
                && string.Equals(System.IO.Path.GetExtension(picked), ".mp3",
                    StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    editor.soundToConvert = picked;
                    editor.soundConversionCallback = delegate (string converted)
                    {
                        if (string.IsNullOrEmpty(converted))
                        {
                            return;
                        }
                        Commit(key, converted);
                        if (applyToUi != null)
                        {
                            applyToUi(converted);
                        }
                    };
                    editor.ShowPopup(true, scnEditor.PopupType.OggEncode);
                }
                catch (Exception exception)
                {
                    Main.Logger.Error("[参数栏] 启动 ogg 转码失败：" + exception);
                }
                return;
            }

            Commit(key, picked);
            if (applyToUi != null)
            {
                applyToUi(picked);
            }
        }

        /// <summary>
        /// 一个下拉的选项集。
        ///
        /// 三路来源在这里收成一种形状（显示名 + 写入值 + 是否走枚举解析），
        /// 下面建列表的代码就只用管一套逻辑。
        /// </summary>
        private sealed class OptionSource
        {
            internal string[] Displays;
            internal string[] Values;
            /// <summary>true = 写入值是枚举名，提交时要 `ParseEnumValue`。</summary>
            internal bool IsEnum;
            /// <summary>带收藏星标（只有缓速和高级滤镜有；搜索框是每个下拉都有）。</summary>
            internal bool Rich;
            /// <summary>收藏存哪一份。</summary>
            internal EditorFavoriteKind FavoriteKind;
        }

        private void BuildEnum(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            OptionSource source = ResolveOptions(info, key);
            string current = ReadCurrent(key, info, source);

            // **按钮里不放 `text`，改成「文字 + 图标」的一行。**
            // 指示图标要贴在按钮右端，而 `Button.text` 是 TextElement 自己
            // 画出来的画，不参与排版 —— 里面塞不进第二个元素。
            Button button = new Button();
            StyleButton(button);
            // **所有下拉（枚举 / 缓速 / 滤镜）统一描边。** 用户 2026-12-03 指定：
            // 1px `#3A3A3C` + 圆角，和输入框同一套；补全下拉是另一套浮层，不在这里。
            ApplyFieldOutline(button);
            button.text = string.Empty;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;

            VisualElement line = new VisualElement();
            line.style.flexDirection = FlexDirection.Row;
            line.style.alignItems = Align.Center;
            line.style.flexGrow = 1f;
            line.style.height = Length.Percent(100f);
            line.pickingMode = PickingMode.Ignore;
            button.Add(line);

            Label text = new Label(DisplayFor(source, current));
            text.style.flexGrow = 1f;
            text.style.minWidth = 0f;
            text.style.fontSize = 13f;
            text.style.color = UiTheme.Current.TextPrimary;
            text.style.unityTextAlign = TextAnchor.MiddleLeft;
            text.style.paddingLeft = 8f;
            // 名字长的（滤镜那种「电影模糊 · 变体」）截断，别把图标挤出去。
            text.style.whiteSpace = WhiteSpace.NoWrap;
            text.style.overflow = Overflow.Hidden;
            text.pickingMode = PickingMode.Ignore;
            line.Add(text);

            CaretSpin caret = MakeCaretIcon(CaretSize, UiTheme.Current.TextMuted);
            caret.Icon.style.marginLeft = 2f;
            caret.Icon.style.marginRight = 4f;
            line.Add(caret.Icon);

            button.clicked += delegate
            {
                ShowOptionPopup(source, current, key, info, button, caret);
            };

            // **`browsable` 的枚举要带「浏览」。** 游戏里有几个枚举的选项就是
            // 文件（比如音频那几项），uGUI 版为此在枚举右边多挂了一颗按钮。
            // 少了它，这类参数只能从下拉里挑已有的，没法引入新文件。
            if (!info.browsable)
            {
                host.Add(button);
                return;
            }

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexGrow = 1f;
            button.style.flexGrow = 1f;
            button.style.flexShrink = 1f;
            row.Add(button);

            Button browse = new Button();
            browse.text = "浏览";
            StyleButton(browse);
            browse.style.width = 52f;
            browse.style.flexShrink = 0f;
            browse.style.marginLeft = 6f;
            browse.style.unityTextAlign = TextAnchor.MiddleCenter;
            browse.clicked += delegate
            {
                if (overlay != null && !overlay.AllowEdit())
                {
                    return;
                }
                // 枚举这一支没有输入框要回填，值改完下一轮重建会显示出来。
                PickAndCommitFile(key, info, null);
            };
            row.Add(browse);
            host.Add(row);
        }

        /// <summary>
        /// 缓速下拉里一项左边那条缩略曲线。
        ///
        /// **采样和 uGUI 版同一份**（`EditorPropertyPanel.SampleEaseCurve`，
        /// 100 点、按曲线最大值归一化），换的只是画法：uGUI 那边用
        /// 游戏的 `UILineRenderer`，这里用 `Painter2D` 折线 —— 22×21 这种
        /// 尺寸下贴图会出锯齿，几何不会。
        ///
        /// **y 轴要翻。** 采样给的坐标原点在左下（和 uGUI 一致），
        /// UI Toolkit 的绘制原点在左上，不翻的话曲线是倒的。
        ///
        /// 负值段（Back / Elastic 的冲过头）会被画到框外 —— 那是原版就有的行为，
        /// 照搬；所以这个元素**不能裁剪**，也不能给它 border。
        /// </summary>
        private VisualElement MakeEaseGraph(DG.Tweening.Ease ease, bool selected)
        {
            const float width = EditorPropertyPanel.OptionGraphWidth;
            const float height = EditorPropertyPanel.EaseGraphHeight;

            VisualElement graph = new VisualElement();
            graph.style.width = width;
            graph.style.height = height;
            graph.style.flexShrink = 0f;
            graph.style.marginLeft = 0f;
            graph.style.marginRight = 8f;
            graph.pickingMode = PickingMode.Ignore;

            // uGUI 版 `CurveLine` 是 TextPrimary 的 90% —— 曲线和文字同色系，
            // 才能读成"这一项的形状"，而不是一条装饰线。
            Color line = selected
                ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
            line.a = 0.9f;

            Vector2[] points = EditorPropertyPanel.SampleEaseCurve(
                ease, EditorPropertyPanel.EaseGraphPoints, width, height);

            graph.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                if (points == null || points.Length < 2)
                {
                    return;
                }
                Painter2D painter = mgc.painter2D;
                painter.strokeColor = line;
                painter.lineWidth = 1f;
                painter.lineJoin = LineJoin.Bevel;
                painter.lineCap = LineCap.Butt;
                painter.BeginPath();
                painter.MoveTo(new Vector2(points[0].x, height - points[0].y));
                for (int i = 1; i < points.Length; i++)
                {
                    painter.LineTo(new Vector2(points[i].x, height - points[i].y));
                }
                painter.Stroke();
            };
            return graph;
        }

        /// <summary>箭头的显示边长。uGUI 版是 22（行高 26），这里按钮高 24 所以取 20。</summary>
        private const float CaretSize = 20f;

        /// <summary>展开 / 收起的一次旋转时长。和 uGUI 版同一个数。</summary>
        private const float ArrowSpinSeconds = 0.22f;

        /// <summary>
        /// OutBack 的过冲系数。1.70158 是 Penner 的经典值，弹得明显；
        /// 这个图标只有 20px，过冲太猛像抖了一下，取 1.2。
        /// 和 `UiArrowSpin` 同源 —— 那边是 uGUI 版，这里是 UI Toolkit 版。
        /// </summary>
        private const float ArrowOvershoot = 1.2f;

        /// <summary>
        /// 下拉按钮右端那个指示图标：一枚圆角下三角，开合时带弹性旋转。
        ///
        /// **几何和 uGUI 版同一份规格**（`UiTriangleIcon` + `UiArrowSpin`）：
        /// 扁宽的三角（宽高比 1.73，量自 2026-11-09 用户给的那枚 SVG）、
        /// 圆角、展开转到 −90°、OutBack 过冲。换框架只换绘制方式，手感不变。
        ///
        /// 用 `Painter2D` 画成网格几何，不贴图：20 像素下贴图会出锯齿。
        /// </summary>
        private CaretSpin MakeCaretIcon(float size, Color color)
        {
            VisualElement icon = new VisualElement();
            icon.style.width = size;
            icon.style.height = size;
            icon.style.flexShrink = 0f;
            icon.pickingMode = PickingMode.Ignore;

            // 三角画成方框的一半（用户要求缩小 50%）。
            // 方框本身不变，留着旋转的余量：转到 −90° 时宽度变高度。
            float halfBase = size * 0.24f;
            float height = halfBase * 2f / 1.73f;
            float left = size * 0.5f - halfBase;
            float right = size * 0.5f + halfBase;
            float top = (size - height) * 0.5f;
            float bottom = top + height;

            Vector2 a = new Vector2(left, top);
            Vector2 b = new Vector2(right, top);
            Vector2 c = new Vector2(size * 0.5f, bottom);
            // **圆角开到几何允许的最大值。** 三角能圆到什么程度由内切半径封顶：
            // 超过它，三条圆弧会互相吃掉，整个形状塌成一个点。
            // 取 0.65 倍内切半径 —— 和 uGUI 版量出来的比例一致
            // （那边 32px 纹理上半径 4 / 内切半径 7 ≈ 0.57，视觉上等价）。
            float radius = Inradius(a, b, c) * 0.65f;

            icon.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                Painter2D painter = mgc.painter2D;
                painter.fillColor = color;
                painter.strokeColor = color;
                painter.lineJoin = LineJoin.Round;
                painter.lineCap = LineCap.Round;

                RoundedTriangle(painter, a, b, c, radius);
                painter.Fill();
            };

            return new CaretSpin(icon);
        }

        /// <summary>三角内切圆半径 = 面积 / 半周长。圆角半径不能超过它。</summary>
        private float Inradius(Vector2 a, Vector2 b, Vector2 c)
        {
            float ab = Vector2.Distance(a, b);
            float bc = Vector2.Distance(b, c);
            float ca = Vector2.Distance(c, a);
            float area = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
            float semi = (ab + bc + ca) * 0.5f;
            return semi <= 0f ? 0f : area / semi;
        }

        /// <summary>
        /// 圆角三角：三个角都用 `ArcTo(控制点, 下一点, 半径)` 磨成圆弧。
        ///
        /// **切点由 `ArcTo` 自己按半径算，不要手动沿着边退 radius。**
        /// 圆弧的切点到顶点的距离是 `r / tan(θ/2)`，只有 90° 角才恰好等于 r ——
        /// 三角的角不是 90°，手动退会让三个角磨得不一样大。
        /// </summary>
        private void RoundedTriangle(Painter2D painter, Vector2 a, Vector2 b, Vector2 c,
            float radius)
        {
            painter.BeginPath();
            painter.MoveTo(a);
            painter.LineTo(b);
            painter.ArcTo(b, c, radius);
            painter.LineTo(c);
            painter.ArcTo(c, a, radius);
            painter.LineTo(a);
            painter.ArcTo(a, b, radius);
            painter.ClosePath();
        }

        /// <summary>
        /// 一枚带旋转状态的下拉箭头。
        ///
        /// UI Toolkit 的 `style.rotate` 是即时生效的，没有 tween ——
        /// 这里自己用 `schedule` 每帧推进一次，缓动沿用 uGUI 版那条 OutBack，
        /// 两边的手感才对得上（`UiArrowSpin` 是 C#7.3 的老实现，不能直接复用：
        /// 它挂在 MonoBehaviour 上，只认 RectTransform）。
        /// </summary>
        private sealed class CaretSpin
        {
            internal readonly VisualElement Icon;

            private bool spinning;
            private float fromAngle;
            private float toAngle;
            private float elapsed;
            private float duration;
            /// <summary>当前实际角度（度）。连续开合时新的起点取它，不会跳回 0。</summary>
            private float currentAngle;
            private IVisualElementScheduledItem ticker;

            internal CaretSpin(VisualElement icon)
            {
                Icon = icon;
            }

            /// <summary>转到指定角度（度）。起点永远是当前实际角度。</summary>
            internal void SpinTo(float targetAngle, float seconds)
            {
                fromAngle = currentAngle;
                toAngle = targetAngle;
                elapsed = 0f;
                duration = Mathf.Max(0.01f, seconds);
                spinning = true;
                if (ticker == null)
                {
                    ticker = Icon.schedule.Execute(Step).Every(16);
                }
                else
                {
                    ticker.Resume();
                }
            }

            private void Step()
            {
                if (!spinning)
                {
                    if (ticker != null)
                    {
                        ticker.Pause();
                    }
                    return;
                }

                elapsed += 1f / 60f;
                float t = Mathf.Clamp01(elapsed / duration);
                float c1 = ArrowOvershoot;
                float c3 = c1 + 1f;
                float u = t - 1f;
                float eased = 1f + c3 * u * u * u + c1 * u * u;
                currentAngle = Mathf.LerpUnclamped(fromAngle, toAngle, eased);
                Icon.style.rotate = new Rotate(Angle.Degrees(currentAngle));

                if (t >= 1f)
                {
                    spinning = false;
                    currentAngle = toAngle;
                    Icon.style.rotate = new Rotate(Angle.Degrees(toAngle));
                    ticker.Pause();
                }
            }
        }

        /// <summary>
        /// 这个属性该用哪套选项。
        ///
        /// **高级滤镜不是普通枚举**：它有几百项、值是完整类名、
        /// 显示名要走原版那套本地化。判据和 uGUI 版同一份
        /// （`IsAdvancedFilterKey`），别各写一遍。
        /// </summary>
        private OptionSource ResolveOptions(ADOFAI.PropertyInfo info, string key)
        {
            if (UiInspectorPane.IsAdvancedFilterKey(target, key))
            {
                string[] values;
                string[] displays;
                UiInspectorPane.GetFilterOptions(out values, out displays);
                return new OptionSource
                {
                    Values = values,
                    Displays = displays,
                    IsEnum = false,
                    Rich = true,
                    FavoriteKind = EditorFavoriteKind.Filters
                };
            }

            bool ease = EditorPropertyPanel.IsEaseEnum(info);
            string[] names = info.enumType == null
                ? new string[0] : Enum.GetNames(info.enumType);
            string[] nameDisplays = new string[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                nameDisplays[i] = EditorPropertyPanel.DisplayEnumName(target, info, names[i]);
            }
            return new OptionSource
            {
                Values = names,
                Displays = nameDisplays,
                IsEnum = true,
                // **只有缓速带搜索和收藏。** 两三项的枚举加上这两样只会更难用。
                Rich = ease,
                FavoriteKind = EditorFavoriteKind.Eases
            };
        }

        private string ReadCurrent(string key, ADOFAI.PropertyInfo info, OptionSource source)
        {
            if (!source.IsEnum)
            {
                // 滤镜：值是类名字符串，直接从事件数据读。
                return EditorPropertyPanel.SafeGet<string>(target, info, null) ?? string.Empty;
            }
            return EditorPropertyPanel.ReadEnumName(target, info);
        }

        private string DisplayFor(OptionSource source, string value)
        {
            for (int i = 0; i < source.Values.Length; i++)
            {
                if (string.Equals(source.Values[i], value, StringComparison.Ordinal))
                {
                    return source.Displays[i];
                }
            }
            return string.IsNullOrEmpty(value) ? string.Empty : value;
        }

        /// <summary>选型弹层的几条尺度。摆位逻辑和 uGUI 版同一套脾气，数值留一份别各写。</summary>
        private const float PopupMargin = 8f;
        private const float PopupGap = 2f;
        private const float PopupMinHeight = 120f;

        /// <summary>
        /// 选项弹层。
        ///
        /// 和 uGUI 版对齐的几条规则：
        ///   1. **只有缓速和高级滤镜带搜索框与收藏星标。**
        ///   2. **搜索时不留收藏分组** —— 把收藏压在最上面会让人以为搜索没生效。
        ///   3. **高亮比的是写入值**，不是显示名。滤镜那一路显示中文、写类名，
        ///      比显示名的话一个都不会高亮。
        ///   4. **贴着触发按钮弹**：左边缘对齐、从按钮下沿往下展开，下面是空的就翻上去。
        ///   5. **行本身不描边不加底色** —— 每行都套一圈就成了「一排卡片」，
        ///      只有当前项该有一块实底。
        /// </summary>
        private void ShowOptionPopup(OptionSource source, string current, string key,
            ADOFAI.PropertyInfo info = null, VisualElement anchor = null,
            CaretSpin caret = null)
        {
            if (source == null || source.Values == null || source.Values.Length == 0)
            {
                return;
            }

            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return;
            }

            VisualElement blocker = new VisualElement();
            blocker.style.position = Position.Absolute;
            blocker.style.left = 0f;
            blocker.style.right = 0f;
            blocker.style.top = 0f;
            blocker.style.bottom = 0f;
            blocker.style.backgroundColor = new Color(0f, 0f, 0f, 0.001f);
            layer.Add(blocker);

            // **弹层打开期间挡住手动滚轮。** 滚轮不走 UITK 事件链，
            // 透明遮罩只能挡点击、挡不住 `Input.mouseScrollDelta` ——
            // 不加这道闸，滚轮会穿透弹层继续滚下面的参数栏。
            UiToolkitHost.PushManualWheelBlock();
            bool wheelReleased = false;
            Action releaseWheel = delegate
            {
                if (wheelReleased)
                {
                    return;
                }
                wheelReleased = true;
                UiToolkitHost.PopManualWheelBlock();
            };
            // 兜底：blocker 被任何路径摘下（关层 / 宿主销毁）都要放闸，
            // 否则滚轮会永久停住。
            blocker.RegisterCallback<DetachFromPanelEvent>(delegate { releaseWheel(); });

            if (caret != null)
            {
                // 箭头转到 −90°（尖朝右，即「已展开」）。关弹层时转回去。
                caret.SpinTo(-90f, ArrowSpinSeconds);
            }

            // 关弹层的唯一出口：三条路径（点外面 / 选中一项 / 面板重建）
            // 都走这里，箭头才不会停在 −90°。
            Action close = delegate
            {
                if (caret != null)
                {
                    caret.SpinTo(0f, ArrowSpinSeconds);
                }
                releaseWheel();
                layer.Remove(blocker);
            };

            // **只有点在遮罩自己身上才关。** 点在弹层里（含搜索框、空白处）
            // 冒泡上来的 MouseDown 不该把弹层关掉。
            blocker.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.target == blocker)
                {
                    close();
                }
            });

            Rect layerRect = layer.worldBound;
            Rect anchorRect = anchor == null ? default(Rect) : anchor.worldBound;
            bool hasAnchor = anchor != null && anchorRect.width > 1f;

            float padding = 8f;
            // **宽度跟着触发按钮走，但不缩到看不清字。** 参数栏的值列只有一百多像素，
            // 按它取宽的话「缓速/滤镜」那些名字会被挤成一坨；
            // 所以取「按钮宽」和一套下限里更大的那个，再夹进屏幕。
            float width = hasAnchor ? Mathf.Max(anchorRect.width, source.Rich ? 380f : 280f)
                : (source.Rich ? 380f : 300f);
            width = Mathf.Min(width, Mathf.Max(160f, layerRect.width - 16f));
            float desiredHeight = source.Rich ? 460f : 380f;

            float left;
            float top;
            float maxHeight;
            if (hasAnchor)
            {
                float spaceBelow = layerRect.yMax - anchorRect.yMax - PopupGap - PopupMargin;
                float spaceAbove = anchorRect.yMin - layerRect.yMin - PopupGap - PopupMargin;
                bool dropUp = spaceBelow < PopupMinHeight && spaceAbove > spaceBelow;
                maxHeight = Mathf.Max(PopupMinHeight,
                    Mathf.Min(desiredHeight, dropUp ? spaceAbove : spaceBelow));
                top = dropUp
                    ? anchorRect.yMin - layerRect.yMin - PopupGap - maxHeight
                    : anchorRect.yMax - layerRect.yMin + PopupGap;
                left = anchorRect.xMin - layerRect.xMin;
            }
            else
            {
                maxHeight = desiredHeight;
                top = 140f;
                left = (layerRect.width - width) * 0.5f;
            }
            left = Mathf.Clamp(left, PopupMargin,
                Mathf.Max(PopupMargin, layerRect.width - width - PopupMargin));

            VisualElement panel = new VisualElement();
            panel.style.position = Position.Absolute;
            panel.style.left = left;
            panel.style.top = top;
            panel.style.width = width;
            panel.style.maxHeight = maxHeight;
            // 参数栏的弹层（下拉 / 搜索候选）：**比面板亮一档的实底**。
            // 原来用 `SurfaceOverlay`（Studio 下几乎是黑色），在暗紫参数栏旁边
            // 看起来像上一套主题；`SurfaceRaised` 才是「浮在当前面板之上」那一档。
            panel.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            panel.style.paddingTop = padding;
            panel.style.paddingBottom = padding;
            panel.style.paddingLeft = padding;
            panel.style.paddingRight = padding;
            Round(panel, 6f);
            // 描边和下拉按钮、输入框统一（#3A3A3C），不再用 10% 白那种旧规格。
            Border(panel, UiTheme.Current.FieldBorder);
            blocker.Add(panel);
            // 弹层自己的点击不再往外冒泡，免得被遮罩当成「点空白」关掉。
            panel.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
            });

            // ── 搜索框 ────────────────────────────────────────────
            //
            // **每个下拉都有，不挑属性**：缓速几十项、滤镜几百项，普通枚举
            // 也有十几项的（缓速、相机、图层）。多一个空输入框不碍事，
            // 少了就得靠眼睛在长列表里爬。
            TextField search = MakeSearchField("搜索…");
            // 浮层比输入框亮一档，搜索框要再「沉下去」才看得出是个输入框。
            search.style.backgroundColor = UiTheme.Current.SurfaceWell;
            search.style.marginBottom = 6f;
            panel.Add(search);

            ScrollView listScroll = new ScrollView(ScrollViewMode.Vertical);
            // 扣掉面板上下内边距，以及搜索框（26 高 + 6 下边距）占掉的那一截。
            listScroll.style.maxHeight = maxHeight - padding * 2f - 32f;
            // 面板高度到底时把列表压下去，而不是让整层顶出外框。
            listScroll.style.flexShrink = 1f;
            listScroll.style.minHeight = 0f;
            // 没有主题样式时滚动条默认是 Hidden，项多到滚不动就是「挤」的另一个来源。
            listScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            UiToolkitHost.MakeClipping(listScroll);
            panel.Add(listScroll);

            // 弹层自己的长列表也要能用滚轮滚。背景滚动区已经被闸门挡住，
            // 这里用 `bypassBlock = true` 单独放行。
            Action popupWheel = UiToolkitHost.MakeManualWheel(
                listScroll, UiToolkitHost.ManualWheelStep, true);
            if (popupWheel != null)
            {
                // 弹层没有自己的 Tick：挂一个每帧调度，元素销毁时自动停。
                blocker.schedule.Execute(delegate (TimerState state)
                {
                    popupWheel();
                }).Every(16);
            }

            VisualElement list = new VisualElement();
            // **宽度必须显式撑满。** 没有主题样式表时滚动视图的内容层宽度是
            // 「跟内容走」而不是跟视口，行就会缩成一条条长短不一的短块 ——
            // 看上去像给每一项套了个卡片，其实就是没撑满。
            list.style.width = Length.Percent(100f);
            // **整条链路上每层都必须 `flexShrink = 0`。**
            // flex 的默认 shrink 是 1，内容比视口高时会被逐层等比压缩：
            // 41 行写 30 高、实测只有 11 高，就是行被压扁了（探针实测：
            // `rows=41` 的列表里 `row0=(…x8)`）。不关掉这一项，写多高都没用。
            list.style.flexShrink = 0f;
            listScroll.contentContainer.style.flexShrink = 0f;
            listScroll.Add(list);

            // 每次过滤都整段重建。行数是几十到几百，重建一次远比维护
            // 「哪一行该显示、该在第几位」这套增量逻辑便宜，也不会出错。
            // 先声明再赋值：星标的回调里要递归调它（点星之后重排顺序）。
            Action<string> rebuild = null;
            rebuild = delegate (string filter)
            {
                list.Clear();
                string trimmed = filter == null ? string.Empty : filter.Trim();
                bool searching = trimmed.Length > 0;

                // 先攒成条目再决定顺序。
                List<OptionEntry> visible = new List<OptionEntry>();
                for (int i = 0; i < source.Values.Length; i++)
                {
                    string value = source.Values[i];
                    string display = source.Displays[i];
                    if (searching
                        && display.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) < 0
                        && value.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    visible.Add(new OptionEntry
                    {
                        Display = display,
                        Value = value,
                        Favorite = source.Rich
                            && EditorFavoriteStore.Contains(source.FavoriteKind, value)
                    });
                }

                // 搜索时保持原顺序；不搜索时收藏项提到前面。
                if (!searching)
                {
                    visible.Sort(delegate (OptionEntry a, OptionEntry b)
                    {
                        if (a.Favorite == b.Favorite)
                        {
                            return 0;
                        }
                        return a.Favorite ? -1 : 1;
                    });
                }

                for (int i = 0; i < visible.Count; i++)
                {
                    OptionEntry entry = visible[i];
                    bool selected = string.Equals(entry.Value, current, StringComparison.Ordinal);

                    VisualElement row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.alignItems = Align.Center;
                    // **行自己不许被压。** flex 布局默认会等比压缩超出的子项，
                    // 几十行塞进一屏高度时每行都被挤成一条，字直接叠在一起。
                    row.style.height = 30f;
                    row.style.minHeight = 30f;
                    row.style.flexShrink = 0f;
                    row.style.paddingLeft = 12f;
                    row.style.paddingRight = 8f;
                    // **行底透明、不加边框。** 每行都套一圈底色/圆角就成了一排卡片，
                    // 几十行叠起来比什么都不画更乱。只有当前项给一块实底。
                    // 弹层提到 `SurfaceRaised` 之后，选中行也要跟着提亮一档，
                    // 否则紫底紫行几乎分不出来。
                    row.style.backgroundColor = selected
                        ? UiTheme.Current.SelectedHoverFill : Color.clear;
                    list.Add(row);

                    // **缓速枚举每项左边配一条自己的缩略曲线。**
                    // 照 uGUI 版 `TryAddEaseGraph`：不逐项点开也能看出
                    // InSine 和 OutSine 差在哪。曲线在勾选列后面、文字前面。
                    if (info != null && EditorPropertyPanel.IsEaseEnum(info))
                    {
                        DG.Tweening.Ease optionEase;
                        if (EditorPropertyPanel.TryParseEase(entry.Value, out optionEase))
                        {
                            row.Add(MakeEaseGraph(optionEase, selected));
                        }
                    }

                    Label label = new Label(entry.Display);
                    label.style.flexGrow = 1f;
                    label.style.minWidth = 0f;
                    label.style.fontSize = 13f;
                    label.style.color = selected
                        ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
                    label.style.unityFontStyleAndWeight =
                        selected ? FontStyle.Bold : FontStyle.Normal;
                    label.style.unityTextAlign = TextAnchor.MiddleLeft;
                    label.pickingMode = PickingMode.Ignore;
                    row.Add(label);

                    // 星标：点它只切收藏，**不选中这一项**。
                    if (source.Rich)
                    {
                        bool favorite = entry.Favorite;
                        Label star = new Label(favorite ? "★" : "☆");
                        star.style.width = 26f;
                        star.style.fontSize = 15f;
                        star.style.unityTextAlign = TextAnchor.MiddleCenter;
                        star.style.color = favorite
                            ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextMuted;
                        string capturedValue = entry.Value;
                        star.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                        {
                            // 吃掉事件，别让它冒泡到行上去触发选中。
                            evt.StopPropagation();
                            EditorFavoriteStore.Toggle(source.FavoriteKind, capturedValue);
                            rebuild(search.value);
                        });
                        row.Add(star);
                    }

                    // 悬停换底色：没有它，鼠标划过几十行一点反馈都没有。
                    Color idle = selected ? UiTheme.Current.SelectedFill : Color.clear;
                    Color hover = selected
                        ? UiTheme.Current.SelectedHoverFill : UiTheme.Current.SurfaceRaisedHover;
                    row.RegisterCallback<MouseEnterEvent>(delegate
                    {
                        row.style.backgroundColor = hover;
                    });
                    row.RegisterCallback<MouseLeaveEvent>(delegate
                    {
                        row.style.backgroundColor = idle;
                    });

                    string pickedValue = entry.Value;
                    bool pickedEnum = source.IsEnum;
                    row.RegisterCallback<MouseDownEvent>(delegate
                    {
                        close();
                        if (pickedEnum)
                        {
                            object parsed = EditorPropertyPanel.ParseEnumValue(info, pickedValue);
                            if (parsed != null)
                            {
                                Commit(key, parsed);
                            }
                        }
                        else
                        {
                            Commit(key, pickedValue);
                        }
                        Rebuild();
                    });
                }

                if (visible.Count == 0)
                {
                    Label none = new Label("没有匹配项");
                    none.style.fontSize = 12f;
                    none.style.color = UiTheme.Current.TextMuted;
                    none.style.marginTop = 8f;
                    none.style.unityTextAlign = TextAnchor.MiddleCenter;
                    list.Add(none);
                }
            };

            search.RegisterCallback<ChangeEvent<string>>(delegate (ChangeEvent<string> evt)
            {
                rebuild(evt.newValue);
            });
            rebuild(null);
            // 打开就能直接打字过滤 —— 搜索框存在的意义就是这个。
            panel.schedule.Execute(delegate (TimerState state)
            {
                search.Focus();
            }).ExecuteLater(16);
        }

        /// <summary>弹层里一项的中间形状。</summary>
        private sealed class OptionEntry
        {
            internal string Display;
            internal string Value;
            internal bool Favorite;
        }

        private void BuildColor(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            Color color = EditorPropertyPanel.SafeGetColor(target, info);
            string hex = EditorPropertyPanel.ColorToHex(color);

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            host.Add(row);

            VisualElement swatch = new VisualElement();
            swatch.style.width = 28f;
            swatch.style.height = 24f;
            swatch.style.flexShrink = 0f;
            swatch.style.marginRight = 6f;
            swatch.style.backgroundColor = color;
            Color b = UiTheme.Current.BorderHairline;
            // **色块现在能点。** 以前这里只能改右边的 hex 文本，
            // 想调颜色得自己算十六进制 —— 用户原话「调色盘没迁」。
            // 点开的是 `UiToolkitColorPopup`（uGUI 那个 `EditorColorPicker`
            // 是 MonoBehaviour，挂不进这一层）。
            swatch.pickingMode = PickingMode.Position;
            swatch.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                evt.StopPropagation();
                OpenColorPopup(swatch, info, key);
            });
            row.Add(swatch);

            TextField field = new TextField();
            field.value = hex;
            StyleField(field);
            field.style.flexGrow = 1f;
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                Color parsed;
                if (!EditorPropertyPanel.TryParseHex(field.value, out parsed))
                {
                    field.SetValueWithoutNotify(hex);
                    return;
                }
                Commit(key, parsed);
            });
            row.Add(field);
        }

        /// <summary>每个参数栏一个调色盘弹层（左栏那六个设置页各一，不能共用一个）。</summary>
        private UiToolkitColorPopup colorPopup;

        /// <summary>
        /// 点色块时弹出调色盘（普通 `Color` 属性）。
        ///
        /// 摆位照下拉那套：贴着色块、从上沿往下展开；下面放不下就翻上去。
        /// 拖动只染料块（`onPreview`），松手才写数据（`onCommit`）——
        /// 每帧写的话每次拖动都要重跑装饰物 Setup 和求值器，那是卡顿的来源。
        /// </summary>
        private void OpenColorPopup(VisualElement anchor, ADOFAI.PropertyInfo info, string key)
        {
            if (!(overlay != null && overlay.AllowEdit()))
            {
                return;
            }
            Color initial = EditorPropertyPanel.SafeGetColor(target, info);
            OpenColorPopup(anchor, initial,
                delegate (Color picked)
                {
                    Commit(key, EditorPropertyPanel.ColorToHex(picked));
                });
        }

        /// <summary>
        /// 点色块时弹出调色盘（落点由调用方给）。
        ///
        /// 粒子渐变那两半用它 —— 那一项存的是 `SerializedMinMaxGradient`，
        /// 改一半必须把另一半一起写回去，不能直接写 `Color`。
        /// </summary>
        private void OpenColorPopup(VisualElement anchor, Color initial, Action<Color> onPick)
        {
            if (!(overlay != null && overlay.AllowEdit()))
            {
                return;
            }
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null || anchor == null)
            {
                return;
            }
            if (colorPopup == null)
            {
                colorPopup = new UiToolkitColorPopup();
            }

            Rect layerRect = layer.worldBound;
            Rect anchorRect = anchor.worldBound;
            float left = anchorRect.xMin - layerRect.xMin;
            float spaceBelow = layerRect.yMax - anchorRect.yMax - 4f;
            float spaceAbove = anchorRect.yMin - layerRect.yMin - 4f;
            float top = spaceBelow >= UiToolkitColorPopup.BodyHeight || spaceBelow >= spaceAbove
                ? anchorRect.yMax - layerRect.yMin + 4f
                : anchorRect.yMin - layerRect.yMin - 4f - UiToolkitColorPopup.BodyHeight;
            // 右边会出界就左移，别让盘面贴着屏幕外。
            left = Mathf.Clamp(left, 0f,
                Mathf.Max(0f, layerRect.width - UiToolkitColorPopup.BodyWidth));

            colorPopup.Open(layer, left, top, initial,
                delegate (Color preview)
                {
                    // 只染料块，不写数据。
                    anchor.style.backgroundColor = preview;
                },
                onPick,
                delegate
                {
                    // 收起后重建一次：hex 框和色块回到数据里的真值。
                    RebuildOrDefer();
                });
        }

        private void BuildVector2(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            Vector2 value = EditorPropertyPanel.SafeGet(target, info, Vector2.zero);

            // 两个框横排平分宿主的宽度；宿主宽度由 `BuildRow` 给，
            // 这里不要再写死 —— 写死了面板一变它就脱节。
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            host.Add(row);

            TextField xField = new TextField();
            xField.value = EditorPropertyPanel.FormatFloat(value.x);
            StyleField(xField);
            xField.style.flexGrow = 1f;
            xField.style.marginRight = 4f;
            row.Add(xField);

            TextField yField = new TextField();
            yField.value = EditorPropertyPanel.FormatFloat(value.y);
            StyleField(yField);
            yField.style.flexGrow = 1f;
            row.Add(yField);

            Action commit = delegate
            {
                float x, y;
                if (!EditorPropertyPanel.TryParseNumber(xField.value, out x))
                {
                    x = value.x;
                }
                if (!EditorPropertyPanel.TryParseNumber(yField.value, out y))
                {
                    y = value.y;
                }
                Commit(key, new Vector2(x, y));
            };
            xField.RegisterCallback<FocusOutEvent>(delegate { commit(); });
            yField.RegisterCallback<FocusOutEvent>(delegate { commit(); });
            AttachCopyHint(row, xField, yField, commit);
        }

        /// <summary>
        /// 两个浮点（`Tuple&lt;float,float&gt;`）—— 缓速、时长区间这类。
        /// 空输入存 NaN，和 uGUI 版一致（「这一项没设过」）。
        /// </summary>
        private void BuildFloatPair(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            Tuple<float, float> pair = EditorPropertyPanel.SafeGet<Tuple<float, float>>(
                target, info, null) ?? new Tuple<float, float>(0f, 0f);

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            host.Add(row);

            TextField low = new TextField();
            low.value = EditorPropertyPanel.FormatFloat(pair.Item1);
            UiToolkitHost.StyleTextField(low);
            low.style.flexGrow = 1f;
            low.style.marginRight = 4f;
            row.Add(low);

            TextField high = new TextField();
            high.value = EditorPropertyPanel.FormatFloat(pair.Item2);
            UiToolkitHost.StyleTextField(high);
            high.style.flexGrow = 1f;
            row.Add(high);

            // **提交时另一头现读，不用建行时的快照。**
            // 连续改两格时，后一格会把前一格刚写进去的值覆写回旧值。
            Action commit = delegate
            {
                Tuple<float, float> current =
                    EditorPropertyPanel.SafeGet<Tuple<float, float>>(target, info, null)
                    ?? new Tuple<float, float>(0f, 0f);
                float a = ParseOrNaN(low.value, current.Item1);
                float b = ParseOrNaN(high.value, current.Item2);
                Commit(key, new Tuple<float, float>(a, b));
            };
            low.RegisterCallback<FocusOutEvent>(delegate { commit(); });
            high.RegisterCallback<FocusOutEvent>(delegate { commit(); });
            AttachCopyHint(row, low, high, commit);
        }

        /// <summary>
        /// 两对 Vector2（`Tuple&lt;Vector2,Vector2&gt;`）—— 遮罩深度范围这类。
        /// 四格排成两行两列：X 一行、Y 一行，每行「最小 - 最大」。
        /// </summary>
        private void BuildVector2Range(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            Tuple<Vector2, Vector2> range =
                EditorPropertyPanel.SafeGet<Tuple<Vector2, Vector2>>(target, info, null)
                ?? new Tuple<Vector2, Vector2>(Vector2.zero, Vector2.zero);

            // 宽度交给 `BuildRow` 的宿主，这里不写死。
            TextField[] fields = new TextField[4];

            // 先定义提交：`fields` 在循环里才填满，但闭包捕获的是数组引用，
            // 回调真正执行时（失焦 / Tab 复制）四个框都已经就位。
            Action commit = delegate
            {
                Tuple<Vector2, Vector2> current =
                    EditorPropertyPanel.SafeGet<Tuple<Vector2, Vector2>>(target, info, null)
                    ?? new Tuple<Vector2, Vector2>(Vector2.zero, Vector2.zero);
                Vector2 a = current.Item1;
                Vector2 b = current.Item2;
                a.x = ParseOrNaN(fields[0].value, a.x);
                b.x = ParseOrNaN(fields[1].value, b.x);
                a.y = ParseOrNaN(fields[2].value, a.y);
                b.y = ParseOrNaN(fields[3].value, b.y);
                Commit(key, new Tuple<Vector2, Vector2>(a, b));
            };

            string[] axes = { "X", "Y" };
            for (int axis = 0; axis < 2; axis++)
            {
                VisualElement row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginBottom = axis == 0 ? 3f : 0f;
                host.Add(row);

                Label axisLabel = new Label(axes[axis]);
                axisLabel.style.width = 14f;
                axisLabel.style.fontSize = 11f;
                axisLabel.style.color = UiTheme.Current.TextMuted;
                axisLabel.pickingMode = PickingMode.Ignore;
                row.Add(axisLabel);

                TextField low = new TextField();
                low.value = EditorPropertyPanel.FormatFloat(
                    axis == 0 ? range.Item1.x : range.Item1.y);
                UiToolkitHost.StyleTextField(low);
                low.style.flexGrow = 1f;
                row.Add(low);

                TextField high = new TextField();
                high.value = EditorPropertyPanel.FormatFloat(
                    axis == 0 ? range.Item2.x : range.Item2.y);
                UiToolkitHost.StyleTextField(high);
                high.style.flexGrow = 1f;
                row.Add(high);

                fields[axis * 2] = low;
                fields[axis * 2 + 1] = high;
                // 中间原来的 `-` 换成「Tab 复制」胶囊：左值 → 右值。
                AttachCopyHint(row, low, high, commit);
            }

            for (int i = 0; i < fields.Length; i++)
            {
                fields[i].RegisterCallback<FocusOutEvent>(delegate { commit(); });
            }
        }

        /// <summary>
        /// 给一对输入框接上「Tab 把左边复制到右边」的提示。
        ///
        /// 中间的 `Tab` 胶囊**常驻占位**（只切 `visibility`，不改布局），
        /// 右边框内右对齐叠一个暗色 ghost，值随左边实时更新。
        /// 只有**左边聚焦且有内容**时提示才出现；Tab 复制完保持提示，
        /// 方便连续改左值再复制。
        ///
        /// `apply` 是调用方自己的提交动作（读两个框现值再写数据），
        /// 复制时不走 `FocusOut`，所以必须手动调一次。
        /// </summary>
        private void AttachCopyHint(VisualElement row, TextField source, TextField destination,
            Action apply)
        {
            if (row == null || source == null || destination == null)
            {
                return;
            }

            // ── ① 中间固定的空位：胶囊显隐都不改两个框的宽度 ──
            VisualElement gap = new VisualElement();
            gap.style.width = 34f;
            gap.style.flexShrink = 0f;
            gap.style.alignItems = Align.Center;
            gap.style.justifyContent = Justify.Center;
            gap.pickingMode = PickingMode.Ignore;
            int sourceIndex = row.IndexOf(source);
            row.Insert(sourceIndex + 1, gap);

            VisualElement pill = new VisualElement();
            pill.style.height = 18f;
            pill.style.paddingLeft = 6f;
            pill.style.paddingRight = 6f;
            pill.style.backgroundColor = CopyHintFill;
            pill.style.alignItems = Align.Center;
            pill.style.justifyContent = Justify.Center;
            pill.style.visibility = Visibility.Hidden;
            pill.pickingMode = PickingMode.Ignore;
            Round(pill, 9f);

            Label tab = new Label("Tab");
            tab.style.fontSize = 9f;
            tab.style.color = CopyHintText;
            tab.style.whiteSpace = WhiteSpace.NoWrap;
            tab.pickingMode = PickingMode.Ignore;
            pill.Add(tab);
            gap.Add(pill);

            // ── ② 右边框外面套一层，ghost 右对齐叠在框内 ──
            VisualElement wrap = new VisualElement();
            wrap.style.flexGrow = 1f;
            wrap.style.flexShrink = 1f;
            wrap.style.flexDirection = FlexDirection.Row;
            int destinationIndex = row.IndexOf(destination);
            row.Remove(destination);
            wrap.Add(destination);
            row.Insert(destinationIndex, wrap);

            Label ghost = new Label();
            ghost.style.position = Position.Absolute;
            ghost.style.right = 6f;
            ghost.style.top = 0f;
            ghost.style.height = 24f;
            ghost.style.fontSize = 13f;
            Color ghostColor = UiTheme.Current.TextSecondary;
            ghostColor.a = 0.55f;
            ghost.style.color = ghostColor;
            ghost.style.unityTextAlign = TextAnchor.MiddleRight;
            ghost.style.whiteSpace = WhiteSpace.NoWrap;
            ghost.style.display = DisplayStyle.None;
            ghost.pickingMode = PickingMode.Ignore;
            wrap.Add(ghost);

            bool focused = false;
            Action refresh = delegate
            {
                string value = source.value ?? string.Empty;
                bool show = focused && !string.IsNullOrEmpty(value);
                pill.style.visibility = show ? Visibility.Visible : Visibility.Hidden;
                ghost.text = value;
                ghost.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            };

            source.RegisterCallback<FocusInEvent>(delegate
            {
                focused = true;
                refresh();
            });
            source.RegisterCallback<FocusOutEvent>(delegate
            {
                focused = false;
                refresh();
            });
            // 边打边更新 ghost：提示里的值必须是「现在按下 Tab 会复制过去的东西」。
            source.RegisterCallback<ChangeEvent<string>>(delegate { refresh(); });

            source.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
            {
                if (evt.keyCode != KeyCode.Tab || evt.shiftKey)
                {
                    return;
                }
                if (!focused || string.IsNullOrEmpty(source.value))
                {
                    return;
                }
                // 复制到右边框，再手动提交一次（不是失焦，FocusOut 不会来）。
                destination.SetValueWithoutNotify(source.value);
                if (apply != null)
                {
                    apply();
                }
                // 复制完直接把焦点交给右边框（进它的输入态），光标放末尾。
                // 左边框随之失焦，上面的 FocusOut 会把胶囊和 ghost 收掉。
                destination.Focus();
                string copied = destination.value ?? string.Empty;
                ITextSelection selection =
                    UiToolkitHost.FieldTextElement(destination) as ITextSelection;
                if (selection != null)
                {
                    try
                    {
                        selection.SelectRange(copied.Length, copied.Length);
                    }
                    catch (Exception)
                    {
                        // 元素还没进面板时会抛，忽略。
                    }
                }
                refresh();
                // 捕获阶段截停，TextField 不会把 Tab 当成「移焦点」。
                evt.StopPropagation();
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
        }

        /// <summary>
        /// 粒子渐变色。原版存的是 `SerializedMinMaxGradient`（两个 hex），
        /// 不是 `Color` —— 提交的也必须是它，写 Color 上去改不动。
        /// </summary>
        private void BuildGradient(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            ParticleSystem.MinMaxGradient gradient;
            try
            {
                gradient = target.GetMinMaxGradient(info.name);
            }
            catch (Exception)
            {
                gradient = default(ParticleSystem.MinMaxGradient);
            }
            bool two = gradient.mode == ParticleSystemGradientMode.TwoColors;
            Color low = two ? gradient.colorMin : gradient.color;
            Color high = two ? gradient.colorMax : gradient.color;

            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            host.Add(row);

            AddColorSwatchField(row, low, delegate (Color picked) { CommitGradient(key, picked, high); });
            Label gap = new Label("→");
            gap.style.width = 16f;
            gap.style.fontSize = 11f;
            gap.style.color = UiTheme.Current.TextMuted;
            gap.style.unityTextAlign = TextAnchor.MiddleCenter;
            gap.pickingMode = PickingMode.Ignore;
            row.Add(gap);
            AddColorSwatchField(row, high, delegate (Color picked) { CommitGradient(key, low, picked); });
        }

        private void CommitGradient(string key, Color low, Color high)
        {
            ADOFAI.Editor.Models.SerializedMinMaxGradient value =
                new ADOFAI.Editor.Models.SerializedMinMaxGradient
                {
                    mode = ParticleSystemGradientMode.TwoColors,
                    color1 = EditorPropertyPanel.ColorToHex(low),
                    color2 = EditorPropertyPanel.ColorToHex(high)
                };
            Commit(key, value);
        }

        /// <summary>
        /// 色块 + hex 输入框（粒子渐变那两半用）。
        ///
        /// **色块现在也能点。** 注释原来是「不弹原生调色板」——
        /// `EditorColorPicker` 是 MonoBehaviour、建的是 uGUI 子节点，
        /// 挂不进这一层。现在换成 <see cref="UiToolkitColorPopup"/>：
        /// 它提交的是一个 `Color`，而这里两半各自的落点由 `onPick` 决定
        /// （渐变要一起写 `SerializedMinMaxGradient`，不能只写一半）。
        /// </summary>
        private void AddColorSwatchField(VisualElement parent, Color value,
            Action<Color> onPick)
        {
            VisualElement swatch = new VisualElement();
            swatch.style.width = 24f;
            swatch.style.height = 24f;
            swatch.style.flexShrink = 0f;
            swatch.style.backgroundColor = value;
            Round(swatch, 4f);
            Border(swatch, UiTheme.Current.ModuleBorder);
            swatch.pickingMode = PickingMode.Position;
            swatch.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                evt.StopPropagation();
                OpenColorPopup(swatch, value, onPick);
            });
            parent.Add(swatch);

            string hex = EditorPropertyPanel.ColorToHex(value);
            TextField field = new TextField();
            field.value = hex.Substring(0, 6);
            UiToolkitHost.StyleTextField(field);
            // hex 是定长 6 位，给个下限就够；多出来的宽度留给它自己长。
            field.style.minWidth = 62f;
            field.style.flexGrow = 1f;
            field.style.marginLeft = 4f;
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                Color parsed;
                if (!EditorPropertyPanel.TryParseHex(field.value, out parsed))
                {
                    field.SetValueWithoutNotify(hex.Substring(0, 6));
                    return;
                }
                onPick(parsed);
            });
            parent.Add(field);
        }

        /// <summary>评分：一排可点的星。再点同一颗归零 —— 否则 0 星没法表达。</summary>
        private void BuildRating(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            const int maxStars = 10;
            int current = Mathf.RoundToInt(EditorPropertyPanel.SafeGet(target, info, 0f));

            VisualElement strip = new VisualElement();
            strip.style.flexDirection = FlexDirection.Row;
            host.Add(strip);

            for (int i = 0; i < maxStars; i++)
            {
                int starIndex = i + 1;
                bool filled = starIndex <= current;
                Label star = new Label(filled ? "★" : "☆");
                star.style.width = 20f;
                star.style.fontSize = 15f;
                star.style.unityTextAlign = TextAnchor.MiddleCenter;
                star.style.color = filled
                    ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextMuted;
                star.RegisterCallback<MouseDownEvent>(delegate
                {
                    int next = starIndex == current ? 0 : starIndex;
                    Commit(key, next);
                    Rebuild();
                });
                strip.Add(star);
            }
        }

        /// <summary>导出：转调游戏自己的导出窗口，不自己实现。</summary>
        private void BuildExportButton(VisualElement host)
        {
            Button button = new Button();
            button.text = "导出…";
            StyleButton(button);
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            button.clicked += delegate
            {
                scnEditor editor = scnEditor.instance;
                if (editor == null)
                {
                    return;
                }
                try
                {
                    editor.ShowExportWindow(0);
                }
                catch (Exception exception)
                {
                    Main.Logger.Error("[参数栏] 打开导出窗口失败：" + exception);
                }
            };
            host.Add(button);
        }

        private void AddPlaceholder(VisualElement host, string text)
        {
            Label todo = new Label(text);
            todo.style.fontSize = 11f;
            todo.style.color = UiTheme.Current.TextMuted;
            host.Add(todo);
        }

        /// <summary>空字符串 → NaN（「没设过」），解析不了 → 保留原值。</summary>
        private float ParseOrNaN(string text, float fallback)
        {
            if (string.IsNullOrEmpty(text))
            {
                return float.NaN;
            }
            float parsed;
            return EditorPropertyPanel.TryParseNumber(text, out parsed) ? parsed : fallback;
        }

        private void Border(VisualElement element, Color color)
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

        private void BuildTile(VisualElement host, ADOFAI.PropertyInfo info, string key)
        {
            Tuple<int, TileRelativeTo> tile =
                EditorPropertyPanel.SafeGet(target, info,
                    new Tuple<int, TileRelativeTo>(0, TileRelativeTo.ThisTile));

            TextField field = new TextField();
            field.value = tile.Item1.ToString();
            StyleField(field);
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                int parsed;
                if (!int.TryParse(field.value, out parsed))
                {
                    field.SetValueWithoutNotify(tile.Item1.ToString());
                    return;
                }
                Commit(key, new Tuple<int, TileRelativeTo>(parsed, tile.Item2));
            });
            host.Add(field);
        }

        // ── 小工具 ───────────────────────────────────────────────────

        /// <summary>提交一个值。只读拦截和撤销都在 `panel.Commit` 里。</summary>
        private void Commit(string key, object value)
        {
            if (target == null || panel == null || overlay == null)
            {
                return;
            }
            if (!overlay.AllowEdit())
            {
                // 只读下拦住了。**要把已经敲进去的字退回去** ——
                // 拦在写入那一刻的话，输入框里还留着用户刚打的数字，
                // 看起来像"改了但没生效"，实际上一次都没写。
                Rebuild();
                return;
            }
            panel.Commit(target, key, value);
        }

        private bool CheckEnabled(ADOFAI.PropertyInfo info)
        {
            try
            {
                return info.CheckIfEnabled(target, info.groupName);
            }
            catch (Exception)
            {
                return true;
            }
        }

        private string ResolveUnit(ADOFAI.PropertyInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.unit))
            {
                return string.Empty;
            }
            try
            {
                string localized = RDString.Get("editor.unit." + info.unit);
                if (!string.IsNullOrEmpty(localized)
                    && !string.Equals(localized, "editor.unit." + info.unit, StringComparison.Ordinal))
                {
                    return localized;
                }
            }
            catch (Exception)
            {
                // 查不到就用元数据里的原名。
            }
            return info.unit;
        }

        private string ReadNoteText(ADOFAI.PropertyInfo info)
        {
            string key = info == null ? null : info.noteKey;
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }
            try
            {
                string text = RDString.Get(key);
                if (string.Equals(text, key, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
                return text ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>分段按钮组。选中项实底 + 加粗，其余透明。</summary>
        private VisualElement AddSegment(VisualElement parent, string[] options, int selected,
            Action<int> onPick)
        {
            VisualElement group = new VisualElement();
            group.style.flexDirection = FlexDirection.Row;
            group.style.flexShrink = 0f;
            // **不要被父容器在交叉轴上拉满。** 参数栏值列是 Column，
            // 默认 `alignItems: stretch` 会把轨道拉到整行宽 ——
            // 右边就多出一大块空轨道。按内容宽就够了。
            group.style.alignSelf = Align.FlexStart;
            // 分段按钮组的轨道：**沉下去**的一档，和选中块区分开。
            group.style.backgroundColor = UiTheme.Current.SurfaceWell;
            group.style.paddingTop = 2f;
            group.style.paddingBottom = 2f;
            group.style.paddingLeft = 2f;
            group.style.paddingRight = 2f;
            Round(group, 7f);
            parent.Add(group);

            Label[] chips = new Label[options.Length];
            for (int i = 0; i < options.Length; i++)
            {
                int index = i;
                Label chip = new Label(options[i]);
                chip.style.height = 24f;
                chip.style.paddingLeft = 12f;
                chip.style.paddingRight = 12f;
                chip.style.fontSize = 12f;
                chip.style.unityTextAlign = TextAnchor.MiddleCenter;
                // 不被压窄：窄面板下宁可整组换行，也别把「关/开」挤成一坨。
                chip.style.flexShrink = 0f;
                Round(chip, 5f);
                chip.pickingMode = PickingMode.Position;
                chip.RegisterCallback<MouseDownEvent>(delegate
                {
                    // **先改外观、再提交。** `Commit` 只写数据，UITK 参数栏
                    // 不会因此重建 —— 原来点完「关」看着还是「开」在选中，
                    // 用户以为没生效（2026-12-03 实测）。
                    ApplySegmentSelection(chips, index);
                    if (onPick != null)
                    {
                        onPick(index);
                    }
                });
                group.Add(chip);
                chips[i] = chip;
            }
            ApplySegmentSelection(chips, selected);
            return group;
        }

        /// <summary>把一组分段按钮的选中态刷成第 `selected` 项。</summary>
        private void ApplySegmentSelection(Label[] chips, int selected)
        {
            if (chips == null)
            {
                return;
            }
            for (int i = 0; i < chips.Length; i++)
            {
                bool on = i == selected;
                chips[i].style.backgroundColor = on
                    ? UiTheme.Current.SelectedFill : Color.clear;
                chips[i].style.color = on
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                chips[i].style.unityFontStyleAndWeight =
                    on ? FontStyle.Bold : FontStyle.Normal;
            }
        }

        private void StyleField(TextField field)
        {
            UiToolkitHost.StyleTextField(field);
        }

        private void StyleButton(Button button)
        {
            button.style.height = 24f;
            button.style.fontSize = 13f;
            button.style.color = UiTheme.Current.TextPrimary;
            button.style.backgroundColor = UiTheme.Current.SurfacePage;
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            Round(button, 5f);
        }

        /// <summary>
        /// 弹层顶上的搜索框。
        ///
        /// **没有主题样式表时 `TextField` 是「空的」**：Unity 的 TextField 用
        /// `TextField` 自带的白色占位文字，但默认主题被剥掉之后既没有背景也没有
        /// 边框，看上去就是一行灰字飘在弹层里（用户原话「顶上加个搜索」——
        /// 其实它一直在，只是看不出来是个框）。
        /// 这里把背景、描边、占位文字补全，让它一看就是个输入框。
        /// </summary>
        private TextField MakeSearchField(string placeholder)
        {
            TextField field = new TextField();
            UiToolkitHost.StyleTextField(field);
            field.style.height = 26f;
            // 占位文字走 `textEdition.placeholder`（Unity 2022+ 的正规入口），
            // 不要自己塞 Label —— 塞了之后不会随输入消失。
            try
            {
                field.textEdition.placeholder = placeholder;
                field.textEdition.hidePlaceholderOnFocus = true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("搜索框占位文字打不上去：" + exception.Message);
            }
            return field;
        }

        private void Round(VisualElement element, float radius)
        {
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }

        /// <summary>
        /// 输入框那一套 1px 描边 + Sm 圆角。下拉这类「看起来该是输入框」的
        /// 控件直接复用，别各写一份颜色。
        /// </summary>
        private void ApplyFieldOutline(VisualElement element)
        {
            Color border = UiTheme.Current.FieldBorder;
            element.style.borderLeftWidth = 1f;
            element.style.borderRightWidth = 1f;
            element.style.borderTopWidth = 1f;
            element.style.borderBottomWidth = 1f;
            element.style.borderLeftColor = border;
            element.style.borderRightColor = border;
            element.style.borderTopColor = border;
            element.style.borderBottomColor = border;
            Round(element, UiRadius.Sm);
        }
    }

    /// <summary>
    /// 右侧那一个参数栏的门面。
    ///
    /// **面板本体已经是实例类**（`UiToolkitPropertyPane`）—— 左栏传送带上那
    /// 六个设置页各要一份独立状态，静态字段做不到。右侧只有一个，
    /// 这里留一个单实例和同名的静态方法，调用点一行都不用改。
    /// </summary>
    internal static class UiToolkitInspector
    {
        private static UiToolkitPropertyPane pane;

        internal static bool TryBuild(EditorStudioOverlay owner, EditorPropertyPanel writePanel)
        {
            if (pane == null || !pane.IsBuiltPane)
            {
                pane = new UiToolkitPropertyPane();
            }
            return pane.BuildPane(owner, writePanel);
        }

        internal static void Tick()
        {
            if (pane != null)
            {
                pane.TickPane();
            }
        }

        internal static void FlashShortcutAdjustment(IList<LevelEvent> changedEvents, IList<string> keys)
        {
            if (pane != null)
            {
                pane.FlashShortcutAdjustment(changedEvents, keys);
            }
        }

        internal static void Relayout()
        {
            if (pane != null)
            {
                pane.RelayoutPane();
            }
        }

        /// <summary>宿主拆掉时连这个单实例一起丢 —— 它持有的元素已经销毁了。</summary>
        internal static void Shutdown()
        {
            pane = null;
            // 调色盘那张静态色相贴图也要清：`windowLayer` 已经销毁，
            // 留着的话下次开出来的盘会拿到一张已销毁的贴图（画面上是黑条，
            // 而且 `UnityEngine.Object` 的假 null 让 `!= null` 判不出来）。
            UiToolkitColorPopup.Shutdown();
        }
    }
}
