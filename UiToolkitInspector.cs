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

        private const float PollInterval = 0.12f;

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
                target = anchor;
                lastEditMode = editMode;
                RebuildOrDefer();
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
            if (root == null)
            {
                return false;
            }
            IPanel panel = root.panel;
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
                if (ReferenceEquals(focused, root))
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
                VisualElement check = new VisualElement();
                check.style.width = 18f;
                check.style.height = 18f;
                check.style.marginRight = 8f;
                check.style.flexShrink = 0f;
                Color borderColor = disabled
                    ? UiTheme.Current.BorderHairline : UiTheme.Current.BorderStrong;
                check.style.backgroundColor = disabled
                    ? Color.clear : UiTheme.Current.SelectedFill;
                check.style.alignItems = Align.Center;
                check.style.justifyContent = Justify.Center;
                // **勾是画出来的，不是靠底色。** 只给底色时「启用」和「禁用」
                // 只是深浅不同，扫一眼分不清是勾上了还是没勾。
                Label tick = new Label(disabled ? string.Empty : "✓");
                tick.style.fontSize = 12f;
                tick.style.color = UiTheme.Current.TextSecondary;
                tick.style.unityTextAlign = TextAnchor.MiddleCenter;
                tick.pickingMode = PickingMode.Ignore;
                check.Add(tick);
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
                if (!(overlay != null && overlay.IsEditMode))
                {
                    // 只读下连「生效勾选框」也点不动 —— 那一项同样改谱面数据。
                    check.style.opacity = 0.5f;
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
            host.Add(field);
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
            // 参数栏的弹层（下拉 / 搜索候选）：实底。
            panel.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            panel.style.paddingTop = padding;
            panel.style.paddingBottom = padding;
            panel.style.paddingLeft = padding;
            panel.style.paddingRight = padding;
            Round(panel, 6f);
            // 描边只用来把浮层从深色画布上分出来，和 uGUI 版一样是 10% 白，
            // 用 `BorderStrong` 那种浅灰会显得像一块按键。
            Border(panel, UiTheme.Current.ModuleBorder);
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
                    row.style.backgroundColor = selected
                        ? UiTheme.Current.SelectedFill : Color.clear;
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

            EventCallback<FocusOutEvent> commit = delegate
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
            xField.RegisterCallback(commit);
            yField.RegisterCallback(commit);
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
            EventCallback<FocusOutEvent> commit = delegate
            {
                Tuple<float, float> current =
                    EditorPropertyPanel.SafeGet<Tuple<float, float>>(target, info, null)
                    ?? new Tuple<float, float>(0f, 0f);
                float a = ParseOrNaN(low.value, current.Item1);
                float b = ParseOrNaN(high.value, current.Item2);
                Commit(key, new Tuple<float, float>(a, b));
            };
            low.RegisterCallback(commit);
            high.RegisterCallback(commit);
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

                Label dash = new Label("-");
                dash.style.width = 12f;
                dash.style.fontSize = 11f;
                dash.style.color = UiTheme.Current.TextMuted;
                dash.style.unityTextAlign = TextAnchor.MiddleCenter;
                dash.pickingMode = PickingMode.Ignore;
                row.Add(dash);

                TextField high = new TextField();
                high.value = EditorPropertyPanel.FormatFloat(
                    axis == 0 ? range.Item2.x : range.Item2.y);
                UiToolkitHost.StyleTextField(high);
                high.style.flexGrow = 1f;
                row.Add(high);

                fields[axis * 2] = low;
                fields[axis * 2 + 1] = high;
            }

            EventCallback<FocusOutEvent> commit = delegate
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
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i].RegisterCallback(commit);
            }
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
            // 分段按钮组的轨道：**沉下去**的一档，和选中块区分开。
            group.style.backgroundColor = UiTheme.Current.SurfaceWell;
            group.style.paddingTop = 2f;
            group.style.paddingBottom = 2f;
            group.style.paddingLeft = 2f;
            group.style.paddingRight = 2f;
            Round(group, 7f);
            parent.Add(group);

            for (int i = 0; i < options.Length; i++)
            {
                int index = i;
                bool on = i == selected;
                Label chip = new Label(options[i]);
                chip.style.height = 24f;
                chip.style.paddingLeft = 12f;
                chip.style.paddingRight = 12f;
                chip.style.fontSize = 12f;
                chip.style.unityTextAlign = TextAnchor.MiddleCenter;
                chip.style.backgroundColor = on
                    ? UiTheme.Current.SelectedFill : Color.clear;
                chip.style.color = on
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                chip.style.unityFontStyleAndWeight = on ? FontStyle.Bold : FontStyle.Normal;
                Round(chip, 5f);
                chip.pickingMode = PickingMode.Position;
                chip.RegisterCallback<MouseDownEvent>(delegate { onPick(index); });
                group.Add(chip);
            }
            return group;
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
