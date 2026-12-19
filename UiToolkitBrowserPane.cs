using System;
using System.Collections.Generic;
using System.Text;
using ADOFAI;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 工作台左栏的 UI Toolkit 版：标签条 + 传送带（装饰物页 / 媒体页 / 六个设置页）。
    ///
    /// **数据和副作用一律走已有入口**，这里只画：
    ///   · 装饰物：`EditorDecorationList.FillImGuiEntries` 读快照，
    ///     增删改 / 搜索 / 批量走它那几个 `FromImGui` 入口；
    ///   · 媒体：`EditorStudioOverlay.VisibleMedia` + `TryGetMediaThumbnail` + `ArmMediaDrop`；
    ///   · 设置页：每个槽位里一个 `UiToolkitPropertyPane`，钉死在自己那页上。
    ///
    /// 版式和 uGUI 版（`UiBrowserPane`）用同一组数：标签行高 30、装饰物页
    /// 上半部分 120 高、媒体卡片 112 高。换框架不动尺寸。
    /// </summary>
    internal sealed class UiToolkitBrowserPane
    {

        // ── 装饰物页 ────────────────────────────────────────────────────
        private const float TileSize = 32f;
        private const float TileGap = 8f;
        private const float CountWidth = 64f;
        private const float SearchTop = 40f;
        private const float SearchHeight = 30f;
        private const float BatchTop = 78f;
        private const float BatchHeight = 32f;
        private const float ListTop = 120f;
        private const float CardPad = 12f;
        private const float CardGap = 16f;
        private const float TextLine = 24f;
        /// <summary>
        /// 行尾那三个操作按钮（可见 / 锁定 / 删除）的边长。**三者同尺寸**。
        ///
        /// 原来按面板宽度分两档（32 / 24），窄一点就换个大小，
        /// 于是同一个列表在不同宽度下图标大小不一。
        /// </summary>
        private const float RowActionSize = 24f;
        /// <summary>三个按钮之间的间隙。</summary>
        private const float RowActionGap = 4f;
        /// <summary>
        /// 锁图标的显示边长。比另外两颗小一档 —— 原生那张锁的笔画占得满，
        /// 同尺寸下它看着比眼睛和叉都重。
        /// </summary>
        private const float LockIconSize = 13f;
        /// <summary>删除图标的显示边长。比其余两颗都小一档。</summary>
        private const float DeleteIconSize = 12f;
        /// <summary>
        /// 名字 / 标签那两颗药丸的高度。圆角取它的一半 —— 这是真正的双圆头。
        /// **不能给一个大数让引擎夹**：border-radius 会被按轴夹到宽高的一半，
        /// 给 999 会渲染成椭圆而不是圆头。
        /// </summary>
        private const float PillHeight = 22f;
        /// <summary>药丸左右内边距。</summary>
        private const float PillPadX = 9f;
        /// <summary>两颗药丸之间的间隙。</summary>
        private const float PillGap = 5f;
        private const float IconSize = 16f;
        private const float NameFontSize = 13f;
        private const float ThumbSize = 22f;
        private const float ThumbGap = 8f;

        // ── 媒体页 ──────────────────────────────────────────────────────
        private const float MediaHeaderHeight = 30f;
        private const float MediaSearchInset = 12f;
        private const float MediaRefreshWidth = 44f;
        private const float MediaRowGap = 12f;
        private const float MediaCountWidth = 48f;
        private const float MediaLabelFontSize = 11f;
        private const float MediaGridTop = 42f;
        private const float MediaDragThreshold = 6f;

        /// <summary>卡片描边宽度。给"一行几个"一条能看见的边界，别让人靠间距猜。</summary>
        private const float MediaCardBorderWidth = 1f;

        /// <summary>
        /// 悬停时压在缩略图上的暗层透明度。
        ///
        /// 取 .45：再淡就看不出"这张被瞄准了"，再浓缩略图本身的信息就没了。
        /// （项目里固定的透明度档位是 .05/.1/.2/.4/.6/.8，这里就近取 .4~.6 之间。）
        /// </summary>
        private const float MediaHoverScrimAlpha = 0.45f;

        /// <summary>悬停图标的边长。缩略图约 57，24 既能看清图标、又不至于盖住整张图。</summary>
        private const float MediaHoverGlyphSize = 24f;

        /// <summary>悬停提示的文字。只在媒体页用，所以直接写在调用处。</summary>
        private const string MediaHoverHint = "可拖动至预览画面";

        /// <summary>拖动幻影的边长。比卡片上的缩略图大一档，像"正被拎着的那张图"。</summary>
        private const float MediaGhostSize = 88f;

        /// <summary>排序按钮的宽度。再窄"按时间"三个字就放不下了。</summary>
        private const float MediaSortWidth = 76f;

        /// <summary>反序按钮的宽度（两支细箭头并排，24 就够）。</summary>
        private const float MediaSortReverseWidth = 26f;

        /// <summary>媒体页第二行几颗控件之间的间隙。</summary>
        private const float MediaHeaderGap = 6f;

        /// <summary>反序按钮里"不是当前方向"那支箭头的透明度。</summary>
        private const float MediaSortIdleArrowAlpha = 0.28f;

        /// <summary>选中项 / 数据轮询的间隔。和参数栏同一个节拍。</summary>
        private const float PollInterval = 0.12f;

        private EditorStudioOverlay overlay;
        private EditorDecorationList model;
        private VisualElement root;
        private VisualElement strip;
        private VisualElement viewport;
        private readonly List<VisualElement> slotViews = new List<VisualElement>();

        private float width;
        private float height;

        private float stripOffset;
        private float stripTarget;
        private int stripIndex;

        private VisualElement decoPage;
        private ScrollView decoScroll;
        private VisualElement decoList;
        private Label decoCount;
        private TextField decoSearch;
        private Label hideAllLabel;
        private Label lockAllLabel;
        /// <summary>「标签」切换按钮的盒子，重排时要摆它。</summary>

        private VisualElement mediaPage;
        private ScrollView mediaScroll;
        private VisualElement mediaGrid;
        private Label mediaCount;
        private TextField mediaSearch;
        private Label mediaEmpty;
        /// <summary>「刷新」那颗按钮的盒子，重排时要摆它。</summary>
        private VisualElement refreshBox;


        /// <summary>左栏里那六个设置页各自的参数栏实例。</summary>
        /// <summary>装饰物页 / 媒体页的手动滚轮（滚轮事件进不了 UITK）。</summary>
        private Action decoWheel;
        private Action mediaWheel;
        private readonly List<UiToolkitPropertyPane> settingsPanes = new List<UiToolkitPropertyPane>();

        private readonly List<ImGuiDecorationEntry> entries = new List<ImGuiDecorationEntry>();
        private string lastDecoSignature = string.Empty;
        private string lastMediaSignature = string.Empty;
        private float nextPoll;

        /// <summary>
        /// 媒体卡片和它们元素的一一对应，供 <see cref="SyncMediaThumbnails"/> 增量补图。
        ///
        /// **不能靠"指纹变了才重建"来显示缩略图。** 见那个方法的说明。
        /// </summary>
        private readonly List<MediaCardView> mediaCards = new List<MediaCardView>();

        /// <summary>一张媒体卡的几个元素。补图时只改这一张，不动别的。</summary>
        private sealed class MediaCardView
        {
            internal EditorProjectMediaItem Item;
            internal VisualElement Well;
            internal VisualElement Thumb;
            /// <summary>已经贴上的是哪张贴图。null = 还没贴；同一张不重复设。</summary>
            internal Texture2D Applied;
            /// <summary>悬停时压在缩略图上的暗层。</summary>
            internal VisualElement Scrim;
            /// <summary>悬停时压在暗层上的「拖到预览画面」图标。</summary>
            internal VisualElement Glyph;
            /// <summary>这张卡建的时候是不是选中态（离开悬停要还原成它）。</summary>
            internal bool Selected;
        }

        /// <summary>当前被悬停的那张卡。null = 没有。</summary>
        private MediaCardView hoveredCard;

        /// <summary>媒体页的悬停提示气泡（挂在宿主层最上面，不受列表裁剪）。</summary>
        private VisualElement mediaTip;
        private Label mediaTipLabel;
        private bool mediaTipVisible;

        /// <summary>
        /// 拖动媒体时吸附在指针上的那张缩略图（"手里拎着图"的手感）。
        ///
        /// **只在指针还没进预览视口时显示。** 一进视口，
        /// `EditorSceneInteraction` 就把真装饰物建出来了 —— 那时再画幻影
        /// 就是同一张图两份，看着像重影。
        /// </summary>
        private VisualElement mediaGhost;
        private Texture2D mediaGhostTexture;
        private bool mediaGhostVisible;

        // ── 媒体页排序控件 ──────────────────────────────────────────────
        /// <summary>「按时间 / 按名称」那颗下拉按钮。</summary>
        private VisualElement mediaSortBox;
        private Label mediaSortLabel;
        /// <summary>反序按钮（两支箭头，亮的那支表示当前方向）。</summary>
        private VisualElement mediaSortReverse;
        private VisualElement mediaSortUpIcon;
        private VisualElement mediaSortDownIcon;
        /// <summary>排序下拉的弹层与它下面那层透明遮罩（点别处就收起）。</summary>
        private VisualElement mediaSortMenu;
        private VisualElement mediaSortBlocker;
        private bool mediaSortMenuOpen;
        /// <summary>按钮在左栏里的局部坐标，弹层要靠它定位。</summary>
        private float mediaSortLeft;
        private float mediaSortTop;
        /// <summary>上一次刷过的（排序方式, 反序）组合，没变就不动 UI。</summary>
        private int mediaSortVisualSignature = -1;

        /// <summary>左栏在画布里的绝对位置。提示气泡要夹在这一块里面。</summary>
        private float paneX;
        private float paneY;

        /// <summary>拖媒体的候选卡片（见 TickMediaDrag）。</summary>
        private EditorProjectMediaItem dragCandidate;
        private Vector2 dragPressScreen;
        private bool dragArmed;

        // ── 建 / 拆 ─────────────────────────────────────────────────────

        /// <summary>
        /// 建左栏。`parent` 留着是为了记录它属于哪个 uGUI 面板 —— 布局不走它，
        /// 坐标由 `SetPaneRect` 给（UI Toolkit 是画布级绝对定位）。
        /// </summary>
        internal static UiToolkitBrowserPane Build(RectTransform parent, EditorStudioOverlay owner,
            EditorDecorationList decorationModel)
        {
            UiToolkitBrowserPane pane = new UiToolkitBrowserPane();
            return pane.BuildInternal(owner, decorationModel) ? pane : null;
        }

        private bool BuildInternal(EditorStudioOverlay owner,
            EditorDecorationList decorationModel)
        {
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return false;
            }
            overlay = owner;
            model = decorationModel;

            root = new VisualElement { name = "BrowserPane" };
            root.style.position = Position.Absolute;
            root.style.flexDirection = FlexDirection.Column;
            root.style.backgroundColor = Color.clear;
            layer.Add(root);

            // **横向页签条已经迁到左侧竖排侧边栏**（见 UiToolkitSidebar）。
            // 这里只留内容区，不再有页签控件。

            // **遮罩和条带必须分开。** 遮罩挂在被平移的节点上会跟着移，
            // 等于没遮 —— 整条内容被裁到屏幕外，表现就是「后面的页全是空白」。
            viewport = new VisualElement { name = "PageViewport" };
            viewport.style.position = Position.Absolute;
            viewport.style.left = 0f;
            viewport.style.top = 0f;
            viewport.style.overflow = Overflow.Hidden;
            root.Add(viewport);

            strip = new VisualElement { name = "PageStrip" };
            strip.style.position = Position.Absolute;
            strip.style.left = 0f;
            strip.style.top = 0f;
            strip.style.flexDirection = FlexDirection.Row;
            viewport.Add(strip);

            decoPage = MakeSlot(0);
            mediaPage = MakeSlot(1);
            BuildDecorationPage();
            BuildMediaPage();
            // **设置页这里不建。** 左栏比右栏先建，那时 `overlay.PropertyPanel`
            // 还是 null；六个设置页要共用那个写入层。改在 `Tick` 里懒建。

            UiToolkitHost.Log("左栏（UI Toolkit）已建");
            return true;
        }

        internal void Destroy()
        {
            // 指针是全局的：拆栏时必须还回去，否则关掉工作台之后鼠标一直是抓手。
            EndMediaHover(null);
            HideMediaGhost();
            mediaGhostVisible = false;
            if (mediaTip != null && mediaTip.parent != null)
            {
                mediaTip.parent.Remove(mediaTip);
            }
            mediaTip = null;
            mediaTipLabel = null;
            mediaTipVisible = false;
            if (mediaGhost != null && mediaGhost.parent != null)
            {
                mediaGhost.parent.Remove(mediaGhost);
            }
            mediaGhost = null;
            mediaGhostTexture = null;

            // 排序弹层挂在宿主层上，也要一起摘掉。
            // 先走 `Hide` 把滚轮闸放掉，再摘元素。
            HideMediaSortMenu();
            if (mediaSortMenu != null && mediaSortMenu.parent != null)
            {
                mediaSortMenu.parent.Remove(mediaSortMenu);
            }
            mediaSortMenu = null;
            if (mediaSortBlocker != null && mediaSortBlocker.parent != null)
            {
                mediaSortBlocker.parent.Remove(mediaSortBlocker);
            }
            mediaSortBlocker = null;
            mediaSortBox = null;
            mediaSortLabel = null;
            mediaSortReverse = null;
            mediaSortUpIcon = null;
            mediaSortDownIcon = null;
            mediaSortVisualSignature = -1;

            for (int i = 0; i < settingsPanes.Count; i++)
            {
                if (settingsPanes[i] != null)
                {
                    settingsPanes[i].DestroyPane();
                }
            }
            settingsPanes.Clear();
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            root = null;
            strip = null;
            viewport = null;
            slotViews.Clear();
            decoPage = null;
            decoScroll = null;
            decoList = null;
            decoCount = null;
            decoSearch = null;
            hideAllLabel = null;
            lockAllLabel = null;
            mediaPage = null;
            mediaScroll = null;
            mediaGrid = null;
            mediaCount = null;
            mediaSearch = null;
            mediaEmpty = null;
            // 卡片和元素的对应表也要清 —— 元素已经销毁，留着是空指。
            mediaCards.Clear();
            lastDecoSignature = string.Empty;
            lastMediaSignature = string.Empty;
        }

        private VisualElement MakeSlot(int index)
        {
            while (slotViews.Count <= index)
            {
                VisualElement slot = new VisualElement { name = "Page" + slotViews.Count };
                slot.style.position = Position.Absolute;
                slot.style.top = 0f;
                strip.Add(slot);
                slotViews.Add(slot);
            }
            return slotViews[index];
        }

        // ── 尺寸 ────────────────────────────────────────────────────────

        internal void SetPaneRect(float x, float y, float paneWidth, float paneHeight)
        {
            if (root == null)
            {
                return;
            }
            width = Mathf.Max(80f, paneWidth);
            height = Mathf.Max(80f, paneHeight);
            paneX = x;
            paneY = y;
            root.style.left = x;
            root.style.top = y;
            root.style.width = width;
            root.style.height = height;

            // 页签条已迁走，内容区直接占满整块。


            viewport.style.width = width;
            viewport.style.height = height;
            // 条带宽度 = 页数 × 一屏。只给一屏的话后面的页会被父节点约束住。
            int pageCount = Mathf.Max(1, slotViews.Count);
            strip.style.width = width * pageCount;
            strip.style.height = height;
            for (int i = 0; i < slotViews.Count; i++)
            {
                slotViews[i].style.left = i * width;
                slotViews[i].style.width = width;
                slotViews[i].style.height = height;
            }

            LayoutDecorationPage();
            LayoutMediaPage();

            stripTarget = -stripIndex * width;
            stripOffset = stripTarget;
            strip.style.left = stripOffset;
        }

        // ── 标签条 ──────────────────────────────────────────────────────

        internal void ShowPage(EditorStudioOverlay.BrowserPane pane)
        {
            if (overlay == null)
            {
                return;
            }
            int target = overlay.CurrentBrowserTabIndex();
            if (target < 0 || target == stripIndex)
            {
                return;
            }
            // 切页时把弹层收掉：它是挂在宿主层上的，不会跟着页一起走。
            HideMediaSortMenu();
            stripIndex = target;
            stripTarget = -target * width;
            // 选中态由侧边栏自己刷（它持有那排页签）。
        }

        // ── 装饰物页 ────────────────────────────────────────────────────

        private void BuildDecorationPage()
        {
            for (int i = 0; i < EditorDecorationList.TypeCount; i++)
            {
                int slot = i;
                VisualElement tile = new VisualElement { name = "Create" + i };
                tile.style.position = Position.Absolute;
                tile.style.width = TileSize;
                tile.style.height = TileSize;
                Round(tile, 5f);
                decoPage.Add(tile);

                Sprite typeIcon = TypeIconOf(EditorDecorationList.TypeAt(i));
                if (typeIcon != null)
                {
                    VisualElement icon = new VisualElement();
                    icon.style.position = Position.Absolute;
                    icon.style.left = (TileSize - IconSize) * 0.5f;
                    icon.style.top = (TileSize - IconSize) * 0.5f;
                    icon.style.width = IconSize;
                    icon.style.height = IconSize;
                    icon.style.backgroundImage = Background.FromSprite(typeIcon);
                    icon.pickingMode = PickingMode.Ignore;
                    tile.Add(icon);
                }
                else
                {
                    // 没有图就退回首字，别留一个空方块。
                    Label word = new Label(FirstCharacter(EditorDecorationList.TypeNameAt(i)));
                    word.style.fontSize = 11f;
                    word.style.color = UiTheme.Current.TextPrimary;
                    word.style.unityTextAlign = TextAnchor.MiddleCenter;
                    word.style.flexGrow = 1f;
                    word.pickingMode = PickingMode.Ignore;
                    tile.Add(word);
                }

                tile.RegisterCallback<MouseEnterEvent>(delegate
                {
                    tile.style.backgroundColor = new Color(1f, 1f, 1f, 0.08f);
                });
                tile.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    tile.style.backgroundColor = Color.clear;
                });
                tile.RegisterCallback<MouseDownEvent>(delegate
                {
                    if (model != null)
                    {
                        model.CreateDecorationFromImGui(EditorDecorationList.TypeAt(slot));
                    }
                });
            }

            decoCount = new Label("0");
            decoCount.style.position = Position.Absolute;
            decoCount.style.fontSize = 12f;
            decoCount.style.color = UiTheme.Current.AccentSecondary;
            decoCount.style.unityTextAlign = TextAnchor.MiddleRight;
            decoCount.pickingMode = PickingMode.Ignore;
            decoPage.Add(decoCount);

            decoSearch = MakeSearchField("搜索（type: / tag: / floor:）");
            decoSearch.style.position = Position.Absolute;
            decoSearch.RegisterCallback<ChangeEvent<string>>(delegate (ChangeEvent<string> evt)
            {
                if (model != null)
                {
                    model.SetSearchText(evt.newValue);
                }
            });
            decoPage.Add(decoSearch);

            hideAllLabel = MakeBatchButton("全部隐藏", delegate
            {
                if (model != null)
                {
                    model.ToggleBatchHiddenFromImGui();
                }
            });
            lockAllLabel = MakeBatchButton("全部锁定", delegate
            {
                if (model != null)
                {
                    model.ToggleBatchLockedFromImGui();
                }
            });

            decoScroll = new ScrollView(ScrollViewMode.Vertical);
            decoScroll.style.position = Position.Absolute;
            decoScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            UiToolkitHost.MakeClipping(decoScroll);
            decoWheel = UiToolkitHost.MakeManualWheel(decoScroll, UiToolkitHost.ManualWheelStep);
            decoPage.Add(decoScroll);

            decoList = new VisualElement { name = "DecoList" };
            decoList.style.width = Length.Percent(100f);
            decoList.style.flexShrink = 0f;
            decoScroll.contentContainer.style.flexShrink = 0f;
            decoScroll.Add(decoList);
        }

        private Label MakeBatchButton(string text, Action action)
        {
            VisualElement box = new VisualElement();
            box.style.position = Position.Absolute;
            box.style.height = BatchHeight;
            Round(box, 6f);
            box.style.backgroundColor = UiTheme.Current.SurfacePage;
            decoPage.Add(box);

            Label label = new Label(text);
            label.style.fontSize = 13f;
            label.style.color = UiTheme.Current.TextSecondary;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.flexGrow = 1f;
            label.pickingMode = PickingMode.Ignore;
            box.Add(label);

            box.RegisterCallback<MouseEnterEvent>(delegate
            {
                box.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
            });
            box.RegisterCallback<MouseLeaveEvent>(delegate
            {
                box.style.backgroundColor = UiTheme.Current.SurfacePage;
            });
            box.RegisterCallback<MouseDownEvent>(delegate { action(); });
            return label;
        }

        private void LayoutDecorationPage()
        {
            if (decoPage == null)
            {
                return;
            }
            for (int i = 0; i < EditorDecorationList.TypeCount; i++)
            {
                VisualElement tile = decoPage[i];
                tile.style.left = i * (TileSize + TileGap);
                tile.style.top = 0f;
            }

            decoCount.style.left = width - CountWidth;
            decoCount.style.top = 0f;
            decoCount.style.width = CountWidth;
            decoCount.style.height = TileSize;

            decoSearch.style.left = 0f;
            decoSearch.style.top = SearchTop;
            decoSearch.style.width = width;
            decoSearch.style.height = SearchHeight;

            float half = Mathf.Max(40f, (width - 8f) * 0.5f);
            VisualElement hideBox = hideAllLabel.parent;
            VisualElement lockBox = lockAllLabel.parent;
            hideBox.style.left = 0f;
            hideBox.style.top = BatchTop;
            hideBox.style.width = half;
            lockBox.style.left = half + 8f;
            lockBox.style.top = BatchTop;
            lockBox.style.width = half;

            decoScroll.style.left = 0f;
            decoScroll.style.top = ListTop;
            decoScroll.style.width = width;
            decoScroll.style.height = Mathf.Max(32f, height - ListTop);
        }

        private static void SetBatchLabel(Label label, string name, bool on)
        {
            if (label == null)
            {
                return;
            }
            string text = on ? name + " ✓" : name;
            if (label.text != text)
            {
                label.text = text;
            }
            label.style.color = on
                ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextSecondary;
        }

        /// <summary>行尾的一个图标按钮。图拿不到时退回文字，别留空方块。</summary>
        /// <summary>
        /// 行尾一颗操作图标（可见 / 锁定 / 删除）。
        ///
        /// `tint` 是图标本身的颜色 —— 这三颗共用同一套尺寸与配色，
        /// 只有「可见」那一颗按开 / 关走两档（关掉的装饰物本来就该读得弱一些）。
        /// **不涂按钮底色**：三个色块并排会显得比行本身还重。
        /// </summary>
        /// <summary>
        /// 装饰物列表重建。
        ///
        /// **只在内容真的变了时重建**（指纹变了才动），不是每帧。
        /// 上百项每帧重建一次 UI Toolkit 元素会让主线程直接卡住。
        /// </summary>
        private void SyncDecorations()
        {
            if (model == null || decoList == null)
            {
                return;
            }
            model.FillImGuiEntries(entries);

            string countText = model.FilteredCount == model.TotalCount
                ? model.TotalCount.ToString()
                : model.FilteredCount + "/" + model.TotalCount;
            if (decoCount.text != countText)
            {
                decoCount.text = countText;
            }
            SetBatchLabel(hideAllLabel, "全部隐藏", model.BatchHidden);
            SetBatchLabel(lockAllLabel, "全部锁定", model.BatchLocked);

            StringBuilder signature = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                ImGuiDecorationEntry entry = entries[i];
                signature.Append(entry.Source == null ? 0 : entry.Source.GetHashCode());
                signature.Append(entry.Visible ? 'v' : 'V');
                signature.Append(entry.Locked ? 'l' : 'L');
                signature.Append(entry.Selected ? 's' : 'S');
                signature.Append(entry.Thumbnail == null ? '0' : '1');
            }
            string text = signature.ToString();
            if (text == lastDecoSignature)
            {
                return;
            }
            lastDecoSignature = text;
            RebuildDecorationRows();
        }

        private void RebuildDecorationRows()
        {
            decoList.Clear();
            float contentH = Mathf.Max(RowActionSize, TextLine);
            float cardH = CardPad * 2f + contentH;

            // 图标一帧只取一次：属性里带着「原版图标没就绪就重试」那一步。
            Sprite eyeOpen = model.EyeOpenSprite;
            Sprite eyeClosed = model.EyeClosedSprite;
            Sprite lockOpen = model.LockOpenSprite;
            Sprite lockClosed = model.LockClosedSprite;
            Sprite delete = model.DeleteSprite;

            for (int i = 0; i < entries.Count; i++)
            {
                ImGuiDecorationEntry entry = entries[i];
                ImGuiDecorationEntry captured = entry;

                VisualElement row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.height = cardH;
                row.style.marginBottom = CardGap;
                row.style.paddingLeft = CardPad;
                row.style.paddingRight = CardPad;
                Round(row, 6f);
                row.style.backgroundColor = entry.Selected
                    ? UiTheme.Current.SelectedFill : Color.clear;
                decoList.Add(row);

                if (entry.Thumbnail != null)
                {
                    VisualElement thumb = new VisualElement();
                    thumb.style.width = ThumbSize;
                    thumb.style.height = ThumbSize;
                    thumb.style.marginRight = ThumbGap;
                    thumb.style.flexShrink = 0f;
                    thumb.style.backgroundImage = Background.FromSprite(entry.Thumbnail);
                    thumb.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                    thumb.pickingMode = PickingMode.Ignore;
                    row.Add(thumb);
                }

                // 名字 + 标签：两颗**药丸**（双圆头矩形、纯填充、无描边）。
                //
                // **窄了要能换行。** 行宽只剩 210 的时候，名字和标签并排放不下，
                // 标签会被裁掉。`flexWrap = Wrap` 让它排不下时自动落到下一行 ——
                // 前提是容器给了确定宽度（flexGrow 1 + minWidth 0 那条已经满足），
                // 且每颗药丸 `flexShrink = 0`（否则它会先被压窄，永远不到换行）。
                VisualElement pills = new VisualElement();
                pills.style.flexDirection = FlexDirection.Row;
                pills.style.flexWrap = Wrap.Wrap;
                pills.style.alignItems = Align.Center;
                pills.style.flexGrow = 1f;
                pills.style.minWidth = 0f;
                // 换行后两行之间靠药丸自己的 marginBottom 隔开
                // （玩家的 UITK 没有 rowGap，见 AddPill）。
                pills.pickingMode = PickingMode.Ignore;
                row.Add(pills);

                AddPill(pills, entry.DisplayName,
                    entry.Selected
                        ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextPrimary,
                    entry.Selected ? UiTheme.Current.PillSelectedFill : UiTheme.Current.PillFill);
                if (!string.IsNullOrEmpty(entry.Tag))
                {
                    AddPill(pills, entry.Tag,
                        UiTheme.Current.TextSecondary, UiTheme.Current.PillFillSubtle);
                }

                // **「可见」那颗常驻**：它是状态，扫一眼列表就该知道
                // 哪些装饰物被藏了，不该要求先拿鼠标指上去。
                // 另外两颗（锁定 / 删除）才是操作，指针落到这一行才浮出来。
                VisualElement eyeActions = new VisualElement();
                eyeActions.style.flexDirection = FlexDirection.Row;
                eyeActions.style.alignItems = Align.Center;
                eyeActions.style.flexShrink = 0f;
                row.Add(eyeActions);

                AddIconSlot(eyeActions, entry.Visible ? eyeOpen : eyeClosed, RowActionSize,
                    entry.Visible ? UiTheme.Current.TextSecondary : UiTheme.Current.TextMuted,
                    delegate
                    {
                        if (model != null)
                        {
                            model.ToggleVisibleEntry(model.EntryFor(captured.Source));
                        }
                    });

                VisualElement hoverActions = new VisualElement();
                hoverActions.style.flexDirection = FlexDirection.Row;
                hoverActions.style.alignItems = Align.Center;
                hoverActions.style.flexShrink = 0f;
                hoverActions.style.display = DisplayStyle.None;
                row.Add(hoverActions);

                // 锁：**比另外两颗小一档**。原生那张锁的笔画更满，
                // 同尺寸下它看着比眼睛和叉都重。
                AddIconSlot(hoverActions, entry.Locked ? lockClosed : lockOpen, RowActionSize,
                    UiTheme.Current.TextSecondary, LockIconSize, delegate
                    {
                        if (model != null)
                        {
                            model.ToggleLockedEntry(model.EntryFor(captured.Source));
                        }
                    });
                // 垃圾桶：再小一档。
                AddIconSlot(hoverActions, delete, RowActionSize,
                    UiTheme.Current.TextSecondary, DeleteIconSize, delegate
                    {
                        if (model != null)
                        {
                            model.DeleteEntry(model.EntryFor(captured.Source));
                        }
                    });

                VisualElement capturedActions = hoverActions;

                row.RegisterCallback<MouseEnterEvent>(delegate
                {
                    row.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
                    capturedActions.style.display = DisplayStyle.Flex;
                });
                row.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    row.style.backgroundColor = entry.Selected
                        ? UiTheme.Current.SelectedFill : Color.clear;
                    capturedActions.style.display = DisplayStyle.None;
                });
                row.RegisterCallback<MouseDownEvent>(delegate
                {
                    if (model != null)
                    {
                        model.ActivateEntry(model.EntryFor(captured.Source));
                    }
                });
            }

            if (entries.Count == 0)
            {
                Label none = new Label("没有匹配的装饰物");
                none.style.fontSize = 12f;
                none.style.color = UiTheme.Current.TextMuted;
                none.style.marginTop = 8f;
                none.pickingMode = PickingMode.Ignore;
                decoList.Add(none);
            }
        }

        /// <summary>
        /// 一颗药丸：双圆头矩形、纯填充、无描边。
        ///
        /// 圆角取高度的一半 —— 这是「两端各是一个半圆」的唯一算法。
        /// 宽高夹取的上限就在那儿，多给没有意义。
        /// </summary>
        private void AddPill(VisualElement parent, string text, Color textColor, Color fillColor)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Label label = new Label(text);
            label.style.height = PillHeight;
            label.style.paddingLeft = PillPadX;
            label.style.paddingRight = PillPadX;
            label.style.fontSize = NameFontSize;
            label.style.color = textColor;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            // **不收缩。** 收缩的话它会先被压窄、永远走不到换行那一步。
            label.style.flexShrink = 0f;
            // 两颗之间靠右外边距隔开（比手写一个 gap 元素省一层）。
            label.style.marginRight = PillGap;
            label.style.marginBottom = PillGap;
            label.style.backgroundColor = fillColor;

            // 药丸：四角半径 = 高度的一半。**四个角都要写**，
            // 只写左上会让另外三个保持直角。
            float radius = PillHeight * 0.5f;
            label.style.borderTopLeftRadius = radius;
            label.style.borderTopRightRadius = radius;
            label.style.borderBottomLeftRadius = radius;
            label.style.borderBottomRightRadius = radius;
            label.pickingMode = PickingMode.Ignore;

            parent.Add(label);
        }

        private void AddIconSlot(VisualElement parent, Sprite sprite, float size,
            Color tint, Action action)
        {
            AddIconSlot(parent, sprite, size, tint, IconSize, action);
        }

        private void AddIconSlot(VisualElement parent, Sprite sprite, float size,
            Color tint, float iconSize, Action action)
        {
            VisualElement slot = new VisualElement();
            slot.style.width = size;
            slot.style.height = size;
            slot.style.flexShrink = 0f;
            slot.style.marginLeft = RowActionGap;
            parent.Add(slot);

            if (sprite != null)
            {
                VisualElement icon = new VisualElement();
                icon.style.position = Position.Absolute;
                // **固定 16×16 方框 + Contain**：三张原生图的原始尺寸不一样，
                // 各自的像素内容占比也不一样。用同一个方框 + Contain 缩放，
                // 至少保证「显示尺寸」这一层是统一的。
                icon.style.left = (size - iconSize) * 0.5f;
                icon.style.top = (size - iconSize) * 0.5f;
                icon.style.width = iconSize;
                icon.style.height = iconSize;
                icon.style.backgroundImage = Background.FromSprite(sprite);
                icon.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                icon.style.unityBackgroundImageTintColor = tint;
                icon.pickingMode = PickingMode.Ignore;
                slot.Add(icon);
            }

            slot.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                // **吃掉事件。** 冒泡到行上会顺带选中这一项，而这三个图标
                // 只该做自己那一件事。
                evt.StopPropagation();
                action();
            });
        }

        // ── 媒体页 ──────────────────────────────────────────────────────

        private void BuildMediaPage()
        {
            mediaSearch = MakeSearchField("搜索文件名");
            mediaSearch.style.position = Position.Absolute;
            mediaSearch.RegisterCallback<ChangeEvent<string>>(delegate (ChangeEvent<string> evt)
            {
                if (overlay != null)
                {
                    overlay.SetMediaSearch(evt.newValue);
                }
            });
            mediaPage.Add(mediaSearch);

            mediaCount = new Label("0");
            mediaCount.style.position = Position.Absolute;
            mediaCount.style.fontSize = 12f;
            mediaCount.style.color = UiTheme.Current.AccentSecondary;
            mediaCount.style.unityTextAlign = TextAnchor.MiddleRight;
            mediaCount.pickingMode = PickingMode.Ignore;
            mediaPage.Add(mediaCount);

            // 「刷新」是动作入口：链接蓝 + 下划线，和版本号同一套「能点」的视觉。
            refreshBox = new VisualElement();
            VisualElement refresh = refreshBox;
            refresh.style.position = Position.Absolute;
            refresh.style.height = MediaHeaderHeight;
            mediaPage.Add(refresh);
            Label refreshLabel = new Label("刷新");
            refreshLabel.style.fontSize = 12f;
            refreshLabel.style.color = overlay != null
                ? overlay.VersionLinkColor : new Color(0.55f, 0.72f, 1f, 1f);
            refreshLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            refreshLabel.style.flexGrow = 1f;
            refreshLabel.pickingMode = PickingMode.Ignore;
            refresh.Add(refreshLabel);

            // 下划线用一条 1px 的短横 —— UI Toolkit 这个版本没有
            // `textDecorationLine`（反编译确认过 IStyle 里没这个成员）。
            // 装饰清零：分隔线已移除。
            refresh.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null)
                {
                    overlay.RefreshMedia();
                }
            });

            // 排序下拉：一块实底圆角，点开是一个两项的弹层。
            //
            // **不做 UITK 的 `DropdownField`** —— 玩家的 UITK 没有主题样式表，
            // 它的弹层出来是一块没有边界的白板（`UiToolkitSettingsWindow`
            // 的「模型」那一行同样为这个理由没用真下拉）。
            mediaSortBox = new VisualElement { name = "MediaSortBox" };
            mediaSortBox.style.position = Position.Absolute;
            mediaSortBox.style.height = MediaHeaderHeight;
            mediaSortBox.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            // 所有下拉统一描边（用户 2026-12-03 指定 #3A3A3C 1px + 圆角）。
            mediaSortBox.style.borderLeftWidth = 1f;
            mediaSortBox.style.borderRightWidth = 1f;
            mediaSortBox.style.borderTopWidth = 1f;
            mediaSortBox.style.borderBottomWidth = 1f;
            mediaSortBox.style.borderLeftColor = UiTheme.Current.FieldBorder;
            mediaSortBox.style.borderRightColor = UiTheme.Current.FieldBorder;
            mediaSortBox.style.borderTopColor = UiTheme.Current.FieldBorder;
            mediaSortBox.style.borderBottomColor = UiTheme.Current.FieldBorder;
            Round(mediaSortBox, UiRadius.Sm);
            mediaPage.Add(mediaSortBox);

            mediaSortLabel = new Label("按时间");
            mediaSortLabel.style.position = Position.Absolute;
            mediaSortLabel.style.left = 8f;
            mediaSortLabel.style.top = 0f;
            mediaSortLabel.style.right = 16f;
            mediaSortLabel.style.height = MediaHeaderHeight;
            mediaSortLabel.style.fontSize = 12f;
            mediaSortLabel.style.color = UiTheme.Current.TextSecondary;
            mediaSortLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            mediaSortLabel.style.whiteSpace = WhiteSpace.NoWrap;
            mediaSortLabel.style.overflow = Overflow.Hidden;
            mediaSortLabel.pickingMode = PickingMode.Ignore;
            mediaSortBox.Add(mediaSortLabel);

            // 右边的下三角：不加的话这颗按钮看不出能点开。
            Label caret = new Label("▾");
            caret.style.position = Position.Absolute;
            caret.style.right = 4f;
            caret.style.top = 0f;
            caret.style.width = 12f;
            caret.style.height = MediaHeaderHeight;
            caret.style.fontSize = 10f;
            caret.style.color = UiTheme.Current.TextMuted;
            caret.style.unityTextAlign = TextAnchor.MiddleCenter;
            caret.pickingMode = PickingMode.Ignore;
            mediaSortBox.Add(caret);

            mediaSortBox.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                ToggleMediaSortMenu();
            });

            // 反序按钮：两支箭头并排，**亮的那支就是当前方向**。
            mediaSortReverse = new VisualElement { name = "MediaSortReverse" };
            mediaSortReverse.style.position = Position.Absolute;
            mediaSortReverse.style.width = MediaSortReverseWidth;
            mediaSortReverse.style.height = MediaHeaderHeight;
            mediaSortReverse.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            Round(mediaSortReverse, 4f);
            mediaPage.Add(mediaSortReverse);

            mediaSortUpIcon = MakeSortArrow(UiMediaGlyphs.SortArrowUp, 3f);
            mediaSortDownIcon = MakeSortArrow(UiMediaGlyphs.SortArrowDown, 13f);
            mediaSortReverse.Add(mediaSortUpIcon);
            mediaSortReverse.Add(mediaSortDownIcon);

            mediaSortReverse.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                if (overlay != null)
                {
                    overlay.ToggleMediaSortReversed();
                }
            });

            mediaScroll = new ScrollView(ScrollViewMode.Vertical);
            mediaScroll.style.position = Position.Absolute;
            mediaScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            UiToolkitHost.MakeClipping(mediaScroll);
            mediaWheel = UiToolkitHost.MakeManualWheel(mediaScroll, UiToolkitHost.ManualWheelStep);
            mediaPage.Add(mediaScroll);

            mediaGrid = new VisualElement { name = "MediaGrid" };
            mediaGrid.style.width = Length.Percent(100f);
            mediaGrid.style.flexShrink = 0f;
            mediaScroll.contentContainer.style.flexShrink = 0f;
            mediaScroll.Add(mediaGrid);

            mediaEmpty = new Label(string.Empty);
            mediaEmpty.style.fontSize = 12f;
            mediaEmpty.style.color = UiTheme.Current.TextMuted;
            mediaEmpty.style.paddingLeft = 4f;
            mediaEmpty.style.paddingTop = 8f;
            mediaEmpty.pickingMode = PickingMode.Ignore;
            mediaPage.Add(mediaEmpty);
        }

        private void LayoutMediaPage()
        {
            if (mediaPage == null)
            {
                return;
            }
            // **搜索框独占一行。**
            //
            // 原来搜索框、计数、刷新三者挤在同一行，面板一窄搜索框就被压到
            // 只剩几十像素 —— 连占位文字都放不下。现在改成：
            //   第 1 行：搜索框，左右各留 MediaSearchInset
            //   第 2 行：计数（左） + 刷新（右）
            mediaSearch.style.left = MediaSearchInset;
            mediaSearch.style.top = 0f;
            mediaSearch.style.width = Mathf.Max(40f, width - MediaSearchInset * 2f);
            mediaSearch.style.height = MediaHeaderHeight;

            float rowTop = MediaHeaderHeight + MediaRowGap;
            float refreshX = width - MediaSearchInset - MediaRefreshWidth;
            refreshBox.style.left = refreshX;
            refreshBox.style.top = rowTop;
            refreshBox.style.width = MediaRefreshWidth;
            refreshBox.style.height = MediaHeaderHeight;

            // 第二行从左到右：计数 · 排序 · 反序 · 刷新。
            // 排序那颗吃掉剩下的空间（52~76），窄面板上先压它，别去挤计数和刷新。
            float reverseX = refreshX - MediaHeaderGap - MediaSortReverseWidth;
            float sortRight = reverseX - MediaHeaderGap;
            float sortWidth = Mathf.Clamp(
                sortRight - MediaSearchInset - MediaCountWidth - MediaHeaderGap,
                48f, MediaSortWidth);
            mediaSortLeft = Mathf.Max(MediaSearchInset + MediaCountWidth + MediaHeaderGap,
                sortRight - sortWidth);
            mediaSortTop = rowTop;
            mediaSortBox.style.left = mediaSortLeft;
            mediaSortBox.style.top = rowTop;
            mediaSortBox.style.width = sortWidth;
            mediaSortBox.style.height = MediaHeaderHeight;

            mediaSortReverse.style.left = reverseX;
            mediaSortReverse.style.top = rowTop;
            mediaSortReverse.style.height = MediaHeaderHeight;

            mediaCount.style.left = MediaSearchInset;
            mediaCount.style.top = rowTop;
            mediaCount.style.width = MediaCountWidth;
            mediaCount.style.height = MediaHeaderHeight;
            mediaCount.style.unityTextAlign = TextAnchor.MiddleLeft;

            mediaScroll.style.left = 0f;
            mediaScroll.style.top = MediaGridTop + MediaHeaderHeight + MediaRowGap;
            mediaScroll.style.width = width;
            mediaScroll.style.height = Mathf.Max(32f,
                height - MediaGridTop - MediaHeaderHeight - MediaRowGap);

            mediaEmpty.style.left = 0f;
            mediaEmpty.style.top = 8f;
            mediaEmpty.style.width = Mathf.Max(40f, width);
        }

        private void SyncMedia()
        {
            if (overlay == null || mediaGrid == null)
            {
                return;
            }
            List<EditorProjectMediaItem> items = overlay.VisibleMedia;
            int count = items == null ? 0 : items.Count;

            string countText = string.IsNullOrEmpty(overlay.MediaSearchQuery)
                ? count.ToString()
                : count + " / " + overlay.MediaTotalCount;
            if (mediaCount.text != countText)
            {
                mediaCount.text = countText;
            }

            bool empty = count == 0;
            mediaEmpty.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            if (empty)
            {
                string message = string.IsNullOrEmpty(overlay.MediaSearchQuery)
                    ? "谱面目录里没有找到图片"
                    : "没有匹配的图片";
                if (mediaEmpty.text != message)
                {
                    mediaEmpty.text = message;
                }
            }

            StringBuilder signature = new StringBuilder();
            signature.Append(overlay.SelectedMediaPath ?? string.Empty).Append('|');
            for (int i = 0; i < count; i++)
            {
                signature.Append(items[i].RelativePath).Append(';');
            }
            string text = signature.ToString();
            if (text == lastMediaSignature)
            {
                return;
            }
            lastMediaSignature = text;
            RebuildMediaCards(items, count);
        }

        private void RebuildMediaCards(List<EditorProjectMediaItem> items, int count)
        {
            // 卡片要整批拆了：先把悬停态和指针收掉。
            // 不收拾的话，正悬停的那张卡被销毁时不会有 `MouseLeave`，
            // 指针会一直是抓手。
            EndMediaHover(null);
            mediaGrid.Clear();
            mediaCards.Clear();
            if (count == 0)
            {
                return;
            }
            int columns = EditorStudioOverlay.MediaColumnsFor(width);
            float cardWidth = (width
                - EditorStudioOverlay.MediaGridPadding * 2f
                - EditorStudioOverlay.MediaGridColumnGap * (columns - 1)) / Mathf.Max(1, columns);
            float labelTop = EditorStudioOverlay.MediaCardHeight
                - EditorStudioOverlay.MediaGridRowGap
                - EditorStudioOverlay.MediaCardLabelHeight;
            float thumbSize = Mathf.Max(16f, Mathf.Min(
                cardWidth - EditorStudioOverlay.MediaCardInset * 2f,
                labelTop - EditorStudioOverlay.MediaCardInset));

            VisualElement wrap = new VisualElement();
            wrap.style.flexDirection = FlexDirection.Row;
            wrap.style.flexWrap = Wrap.Wrap;
            wrap.style.paddingLeft = EditorStudioOverlay.MediaGridPadding;
            wrap.style.paddingTop = EditorStudioOverlay.MediaGridPadding;
            wrap.style.paddingRight = EditorStudioOverlay.MediaGridPadding;
            wrap.style.paddingBottom = EditorStudioOverlay.MediaGridPadding;
            mediaGrid.Add(wrap);

            for (int i = 0; i < count; i++)
            {
                EditorProjectMediaItem item = items[i];
                EditorProjectMediaItem captured = item;
                bool selected = string.Equals(overlay.SelectedMediaPath, item.RelativePath,
                    StringComparison.OrdinalIgnoreCase);

                VisualElement card = new VisualElement();
                card.style.width = cardWidth;
                card.style.height = EditorStudioOverlay.MediaCardHeight
                    - EditorStudioOverlay.MediaGridRowGap;
                card.style.marginRight = EditorStudioOverlay.MediaGridColumnGap;
                card.style.marginBottom = EditorStudioOverlay.MediaGridRowGap;
                Round(card, 6f);
                card.style.backgroundColor = selected
                    ? UiTheme.Current.SelectedFill : Color.clear;

                // **一格一条 1px 描边。**
                //
                // 媒体页是密排的小卡片，没有边框时一行到底排了几个只能靠眼睛量间距。
                // 用 `FieldBorder` 而不是 `BorderHairline`：后者是 8% 白，
                // 在深底上几乎看不见，起不到"分清一行几个"的作用。
                // 描边只表达结构，不表达状态 —— 选中态仍旧靠底色。
                card.style.borderTopWidth = MediaCardBorderWidth;
                card.style.borderBottomWidth = MediaCardBorderWidth;
                card.style.borderLeftWidth = MediaCardBorderWidth;
                card.style.borderRightWidth = MediaCardBorderWidth;
                card.style.borderTopColor = UiTheme.Current.FieldBorder;
                card.style.borderBottomColor = UiTheme.Current.FieldBorder;
                card.style.borderLeftColor = UiTheme.Current.FieldBorder;
                card.style.borderRightColor = UiTheme.Current.FieldBorder;
                wrap.Add(card);

                float thumbLeft = (cardWidth - thumbSize) * 0.5f;
                float thumbTop = EditorStudioOverlay.MediaCardInset;

                // 凹槽：缩略图还没解出来时占位。一圈极淡白，不做实心底。
                VisualElement well = new VisualElement();
                well.style.position = Position.Absolute;
                well.style.left = thumbLeft;
                well.style.top = thumbTop;
                well.style.width = thumbSize;
                well.style.height = thumbSize;
                well.style.backgroundColor = UiTheme.Current.BorderHairline;
                Round(well, 4f);
                well.pickingMode = PickingMode.Ignore;
                card.Add(well);

                // 缩略图元素**先建好、先藏起来**。
                //
                // 老写法是「解出来了才把 thumb 加进卡片」，于是首帧建卡片时
                // 一张都解不出来（解码是排队的、分帧做的），一个 thumb 都不会建；
                // 而卡片重建的指纹只看路径和选中项，**不看缩略图有没有解出来** ——
                // 结果就是图永远不出现（用户报「媒体栏的图片一个都没加载」）。
                // 现在缩略图是常驻元素，`SyncMediaThumbnails` 每帧把解出来的贴上去。
                VisualElement thumb = new VisualElement();
                thumb.style.position = Position.Absolute;
                thumb.style.left = thumbLeft;
                thumb.style.top = thumbTop;
                thumb.style.width = thumbSize;
                thumb.style.height = thumbSize;
                thumb.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                thumb.style.display = DisplayStyle.None;
                thumb.pickingMode = PickingMode.Ignore;
                card.Add(thumb);

                MediaCardView view = new MediaCardView
                {
                    Item = captured,
                    Well = well,
                    Thumb = thumb,
                    Applied = null,
                    Selected = selected
                };
                mediaCards.Add(view);

                Label label = new Label(item.FileName);
                label.style.position = Position.Absolute;
                label.style.left = EditorStudioOverlay.MediaCardInset;
                label.style.top = labelTop;
                label.style.width = Mathf.Max(16f,
                    cardWidth - EditorStudioOverlay.MediaCardInset * 2f);
                label.style.height = EditorStudioOverlay.MediaCardLabelHeight;
                label.style.fontSize = MediaLabelFontSize;
                label.style.color = selected
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
                label.style.unityTextAlign = TextAnchor.MiddleCenter;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.style.overflow = Overflow.Hidden;
                label.pickingMode = PickingMode.Ignore;
                card.Add(label);

                // **悬停暗层盖的是整张卡，不是只盖缩略图。**
                //
                // 原来只压缩略图那一块，图标也只能摆在图的中心 ——
                // 而卡片的中心比缩略图的中心低一截（下面还有文件名），
                // 于是图标看着像"贴在上面"，没落在整块圆角框的正中。
                //
                // 现在整张卡一起压暗、图标居中：一个悬停态只表达一件事，
                // 视觉重心也回到格子本身。压在文件名之上（建在 label 之后），
                // 名字跟着变暗是刻意的 —— 悬停时它本来就不是重点。
                float cardHeight = EditorStudioOverlay.MediaCardHeight
                    - EditorStudioOverlay.MediaGridRowGap;
                VisualElement scrim = new VisualElement();
                scrim.style.position = Position.Absolute;
                scrim.style.left = 0f;
                scrim.style.top = 0f;
                scrim.style.width = cardWidth;
                scrim.style.height = cardHeight;
                scrim.style.backgroundColor = new Color(0f, 0f, 0f, MediaHoverScrimAlpha);
                scrim.style.display = DisplayStyle.None;
                Round(scrim, 6f);
                scrim.pickingMode = PickingMode.Ignore;
                card.Add(scrim);

                // 图标压在整块圆角框的正中。按 64 栅格化、显示 24 ——
                // 降采样之后那圈虚线和箭头才不糊。
                float glyphSize = Mathf.Max(12f, Mathf.Min(MediaHoverGlyphSize, cardHeight - 8f));
                VisualElement glyph = new VisualElement();
                glyph.style.position = Position.Absolute;
                glyph.style.left = (cardWidth - glyphSize) * 0.5f;
                glyph.style.top = (cardHeight - glyphSize) * 0.5f;
                glyph.style.width = glyphSize;
                glyph.style.height = glyphSize;
                glyph.style.backgroundImage = Background.FromTexture2D(UiMediaGlyphs.MoveExportIcon);
                glyph.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
                glyph.style.display = DisplayStyle.None;
                glyph.pickingMode = PickingMode.Ignore;
                card.Add(glyph);

                view.Scrim = scrim;
                view.Glyph = glyph;

                // **收藏星标，和参数栏「缓速」下拉里那颗同款**（`★ / ☆`，
                // 收藏用强调色、未收藏用次要灰）。
                //
                // 建在暗层之后：悬停时它要压在最上面，既不跟着变暗、也能点到。
                bool favorite = overlay != null && overlay.IsMediaFavorite(captured);
                Label star = new Label(favorite ? "★" : "☆");
                star.style.position = Position.Absolute;
                star.style.right = 2f;
                star.style.top = 0f;
                star.style.width = 16f;
                star.style.height = 16f;
                star.style.fontSize = 13f;
                star.style.unityTextAlign = TextAnchor.MiddleCenter;
                star.style.color = favorite
                    ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextMuted;
                // **两颗事件都要吃掉。** PointerDown 会把这张卡变成拖动候选，
                // MouseDown 会在卡片上触发"选中这张图" —— 点星标只想切收藏。
                star.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
                {
                    evt.StopPropagation();
                });
                // **光标在星标上要变回普通箭头。**
                //
                // 卡片悬停时整张卡会换成抓手（那是"能拖走"的意思），
                // 但指着右上角那颗星时，用户要的是"点一下改收藏"，
                // 显示成抓手会让人以为能拖那颗星。
                star.RegisterCallback<MouseEnterEvent>(delegate
                {
                    UiMediaGlyphs.ClearCursor();
                });
                star.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    // 回到卡身上就把抓手还回去（卡片还悬停着才还）。
                    if (hoveredCard != null)
                    {
                        UiMediaGlyphs.ApplyGrabCursor();
                    }
                });
                star.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
                {
                    evt.StopPropagation();
                    if (overlay == null)
                    {
                        return;
                    }
                    overlay.ToggleMediaFavorite(captured);
                    bool nowFavorite = overlay.IsMediaFavorite(captured);
                    star.text = nowFavorite ? "★" : "☆";
                    star.style.color = nowFavorite
                        ? UiTheme.Current.AccentSecondary : UiTheme.Current.TextMuted;
                });
                card.Add(star);

                card.RegisterCallback<MouseEnterEvent>(delegate
                {
                    card.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
                    EnterMediaHover(view);
                });
                card.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    card.style.backgroundColor = view.Selected
                        ? UiTheme.Current.SelectedFill : Color.clear;
                    EndMediaHover(view);
                });
                // **按下记候选、拖过阈值才武装拖拽。** 落点判定和创建都在
                // `EditorSceneInteraction` 里，它读的是 `Input.mousePosition`。
                card.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
                {
                    if (evt.button != 0)
                    {
                        return;
                    }
                    dragCandidate = captured;
                    // **记屏幕坐标，不记 `evt.position`。** 那个是 panel 坐标
                    // （已按 PanelSettings 缩放），和 `Input.mousePosition`
                    // 不是一个坐标系，直接比会永远差着缩放倍数。
                    dragPressScreen = Input.mousePosition;
                    dragArmed = false;
                });
                card.RegisterCallback<PointerUpEvent>(delegate
                {
                    dragCandidate = null;
                    dragArmed = false;
                });
                card.RegisterCallback<MouseDownEvent>(delegate
                {
                    if (overlay != null && !dragArmed)
                    {
                        overlay.ActivateMediaIndex(IndexOfMedia(items, captured));
                    }
                });
            }
        }

        // ── 媒体卡悬停 ──────────────────────────────────────────────────
        //
        // 悬停要做四件事，缺一件用户就分不清"这张图能拖"：
        //   1. 缩略图压暗（只压图，文件名继续可读）；
        //   2. 暗层上压一颗「拖到预览画面」图标；
        //   3. 鼠标指针换成抓手；
        //   4. 跟出提示气泡「可拖动至预览画面」。
        //
        // 指针是**全局状态**，所以离开、重建、整栏销毁时都必须还原 ——
        // 否则关掉工作台之后鼠标会一直是个抓手。

        private void EnterMediaHover(MediaCardView view)
        {
            if (view == null)
            {
                return;
            }
            // 从一张卡直接滑到另一张卡时，先收掉上一张的态（指针不用还原）。
            if (hoveredCard != null && !ReferenceEquals(hoveredCard, view))
            {
                SetCardHoverVisual(hoveredCard, false);
            }
            hoveredCard = view;
            SetCardHoverVisual(view, true);
            UiMediaGlyphs.ApplyGrabCursor();
            ShowMediaTip();
        }

        /// <summary>
        /// 收掉悬停态。`view` 非 null 时只在它仍然是当前悬停卡时才动手 ——
        /// 指针从 A 滑到 B 时，A 的 `MouseLeave` 可能晚于 B 的 `MouseEnter`，
        /// 不判这一下就会把 B 刚点亮的态又灭掉。
        /// </summary>
        private void EndMediaHover(MediaCardView view)
        {
            if (view != null && !ReferenceEquals(hoveredCard, view))
            {
                return;
            }
            bool ownedCursor = hoveredCard != null;
            if (hoveredCard != null)
            {
                SetCardHoverVisual(hoveredCard, false);
                hoveredCard = null;
            }
            // **只还自己换过的指针。**
            // 这张方法在列表重建时也会被调到（那时可能压根没在悬停），
            // 无条件 `SetCursor(null)` 会把时间轴边缘的 resize 指针一起清掉。
            if (ownedCursor)
            {
                UiMediaGlyphs.ClearCursor();
            }
            HideMediaTip();
        }

        private static void SetCardHoverVisual(MediaCardView view, bool on)
        {
            if (view == null)
            {
                return;
            }
            DisplayStyle display = on ? DisplayStyle.Flex : DisplayStyle.None;
            if (view.Scrim != null)
            {
                view.Scrim.style.display = display;
            }
            if (view.Glyph != null)
            {
                view.Glyph.style.display = display;
            }
        }

        /// <summary>
        /// 气泡挂在**宿主层**最上面，不是挂在列表里。
        ///
        /// 列表是 `overflow: hidden` 的滚动区，气泡挂进去会被裁掉 ——
        /// 悬停第一行时什么都看不见。这和 `UiToolkitTimelineCanvas` 的提示
        /// 同一条道理（那边也是挂在 layer 上）。
        /// </summary>
        private void ShowMediaTip()
        {
            EnsureMediaTip();
            if (mediaTip == null || mediaTipLabel == null)
            {
                return;
            }

            Vector2 measured = mediaTipLabel.MeasureTextSize(MediaHoverHint, 0f,
                VisualElement.MeasureMode.Undefined, 260f,
                VisualElement.MeasureMode.Undefined);
            float textWidth = Mathf.Ceil(Mathf.Min(measured.x, 260f)) + 12f;
            mediaTip.style.width = textWidth;
            mediaTipLabel.style.width = textWidth;
            mediaTip.style.display = DisplayStyle.Flex;
            mediaTipVisible = true;
            TickMediaTip();
        }

        private void HideMediaTip()
        {
            mediaTipVisible = false;
            if (mediaTip != null)
            {
                mediaTip.style.display = DisplayStyle.None;
            }
        }

        private void EnsureMediaTip()
        {
            if (mediaTip != null)
            {
                return;
            }
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return;
            }

            mediaTip = new VisualElement { name = "MediaHoverTip" };
            mediaTip.style.position = Position.Absolute;
            mediaTip.style.height = 20f;
            mediaTip.style.paddingLeft = 6f;
            mediaTip.style.paddingRight = 6f;
            // 浮层要实底才读得出来；颜色和时间轴的提示气泡同一档。
            mediaTip.style.backgroundColor = UiTheme.Current.SurfaceOverlay;
            mediaTip.style.display = DisplayStyle.None;
            mediaTip.pickingMode = PickingMode.Ignore;
            Round(mediaTip, 4f);
            layer.Add(mediaTip);

            mediaTipLabel = new Label(MediaHoverHint);
            mediaTipLabel.style.position = Position.Absolute;
            mediaTipLabel.style.left = 6f;
            mediaTipLabel.style.top = 0f;
            mediaTipLabel.style.height = 20f;
            mediaTipLabel.style.fontSize = 11f;
            mediaTipLabel.style.color = UiTheme.Current.TextPrimary;
            mediaTipLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            mediaTipLabel.style.whiteSpace = WhiteSpace.NoWrap;
            mediaTipLabel.pickingMode = PickingMode.Ignore;
            mediaTip.Add(mediaTipLabel);
        }

        /// <summary>
        /// 气泡跟着指针走，并夹在左栏这一块里面。
        ///
        /// 每帧调（不受 0.12 秒轮询节流）—— 否则气泡会一跳一跳地追鼠标。
        /// </summary>
        private void TickMediaTip()
        {
            if (!mediaTipVisible && hoveredCard == null)
            {
                return;
            }
            VisualElement layer = mediaTip != null ? mediaTip.parent : UiToolkitHost.EnsureWindowLayer();
            Vector2 panel;
            if (!TryGetPointerPanelPosition(layer, out panel))
            {
                return;
            }

            // **兜底：指针已经不在左栏里了就收掉悬停态。**
            //
            // UITK 的 `MouseLeave` 在几种情况下收不到（整栏被藏起来、
            // 正在拖东西出画布、页被切走），那时指针会一直是个抓手。
            if (hoveredCard != null
                && (panel.x < paneX - 4f || panel.x > paneX + width + 4f
                    || panel.y < paneY - 4f || panel.y > paneY + height + 4f))
            {
                EndMediaHover(null);
                return;
            }

            if (!mediaTipVisible || mediaTip == null)
            {
                return;
            }
            float tipWidth = mediaTip.layout.width > 1f ? mediaTip.layout.width : 140f;
            float x = panel.x + 14f;
            float y = panel.y + 18f;

            float maxX = paneX + width - tipWidth - 2f;
            x = Mathf.Clamp(x, paneX + 2f, Mathf.Max(paneX + 2f, maxX));
            float maxY = paneY + height - 22f;
            y = Mathf.Clamp(y, paneY + 2f, Mathf.Max(paneY + 2f, maxY));

            mediaTip.style.left = x;
            mediaTip.style.top = y;
        }

        // ── 拖动幻影 ────────────────────────────────────────────────────
        //
        // 从媒体卡往预览画面拖的时候，指针经过的是时间轴、参数栏这些地方 ——
        // 那一段路上什么都没有，用户只看得到指针在飘，不确定"我到底拎起来没有"。
        // 这里在指针旁边挂一张缩略图，做出"手里拎着图"的手感。
        //
        // 一进预览视口就收掉：那时 `EditorSceneInteraction` 已经把**真的**
        // 装饰物建出来了，再画一张就是同一张图两份。

        /// <summary>现在该不该显示幻影。</summary>
        private bool CanShowMediaGhost()
        {
            if (!dragArmed || dragCandidate == null)
            {
                return false;
            }
            // **显不显示看按键，不看事件。**
            // 卡片没抓指针，指针拖到预览区再松手时卡片收不到 `PointerUp`；
            // 用 `Input.GetMouseButton` 才不会留下一个永远跟着鼠标的幻影。
            if (!Input.GetMouseButton(0))
            {
                return false;
            }
            if (overlay == null)
            {
                return false;
            }
            // **装饰物一旦建出来，就把画面交给它。**
            //
            // 这条不能只判"指针在不在预览视口里"：建出来之后指针可以拖出视口
            // 继续摆（摆到画面边缘之外是常见需求），那时幻影要是冒出来，
            // 就成了"手里拎着一张图、画面上还有一张"的重影。
            if (EditorSceneInteraction.HasActiveMediaDrop)
            {
                return false;
            }
            // 进了预览视口也交给真装饰物（下一帧就建出来了）。
            return !overlay.IsScreenPointInsidePreview(Input.mousePosition);
        }

        private void TickMediaGhost()
        {
            if (!mediaGhostVisible && !CanShowMediaGhost())
            {
                return;
            }
            if (!CanShowMediaGhost())
            {
                HideMediaGhost();
                return;
            }

            Texture2D texture;
            if (!overlay.TryGetMediaThumbnail(dragCandidate, out texture) || texture == null)
            {
                // 图还在解码队列里。先不画，解出来之后下一帧自然贴上。
                HideMediaGhost();
                return;
            }

            EnsureMediaGhost();
            if (mediaGhost == null)
            {
                return;
            }
            if (!ReferenceEquals(mediaGhostTexture, texture))
            {
                mediaGhostTexture = texture;
                mediaGhost.style.backgroundImage = Background.FromTexture2D(texture);
            }

            Vector2 panel;
            if (!TryGetPointerPanelPosition(mediaGhost.parent, out panel))
            {
                HideMediaGhost();
                return;
            }

            // **指针在幻影正中。**
            //
            // 一开始把幻影摆在指针右下角（避开指针），实际用起来是"图跟着指针跑"，
            // 落点要靠猜：手指明明指着一处，图却偏在另一边。居中之后指针就是
            // 这张图的中心，和"拖进去会落在这儿"的直觉一致。
            float x = panel.x - MediaGhostSize * 0.5f;
            float y = panel.y - MediaGhostSize * 0.5f;
            VisualElement host = mediaGhost.parent;
            float maxX = host.layout.width - MediaGhostSize - 2f;
            float maxY = host.layout.height - MediaGhostSize - 2f;
            x = maxX > 2f ? Mathf.Clamp(x, 2f, maxX) : 2f;
            y = maxY > 2f ? Mathf.Clamp(y, 2f, maxY) : 2f;
            mediaGhost.style.left = x;
            mediaGhost.style.top = y;

            if (!mediaGhostVisible)
            {
                mediaGhostVisible = true;
                mediaGhost.style.display = DisplayStyle.Flex;
                UiMediaGlyphs.ApplyGrabCursor();
            }
        }

        private void HideMediaGhost()
        {
            mediaGhostTexture = null;
            if (!mediaGhostVisible)
            {
                return;
            }
            mediaGhostVisible = false;
            if (mediaGhost != null)
            {
                mediaGhost.style.display = DisplayStyle.None;
            }
            // 还指针，但别把"正悬停在卡片上"的那只抓手也一起还掉。
            if (hoveredCard == null)
            {
                UiMediaGlyphs.ClearCursor();
            }
        }

        private void EnsureMediaGhost()
        {
            if (mediaGhost != null)
            {
                return;
            }
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return;
            }

            mediaGhost = new VisualElement { name = "MediaDragGhost" };
            mediaGhost.style.position = Position.Absolute;
            mediaGhost.style.width = MediaGhostSize;
            mediaGhost.style.height = MediaGhostSize;
            // **不带底板，就是那张图自己。**
            //
            // 垫一层半透明黑会读成"缩略图卡"，而不是"手里拎着的图"；
            // 图本身的边缘（尤其是透明 PNG）才是拖动的视觉线索。
            mediaGhost.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
            mediaGhost.style.display = DisplayStyle.None;
            mediaGhost.pickingMode = PickingMode.Ignore;
            Round(mediaGhost, 6f);
            layer.Add(mediaGhost);
        }

        /// <summary>
        /// 指针在面板（设计）坐标里的位置。
        ///
        /// `Input.mousePosition` 是屏幕像素、左下原点；`ScreenToPanel` 要左上原点，
        /// 所以先翻一次 y。拿不到面板就返回 false（工作台正在拆的那一帧）。
        /// </summary>
        private static bool TryGetPointerPanelPosition(VisualElement layer, out Vector2 panel)
        {
            panel = Vector2.zero;
            if (layer == null || layer.panel == null)
            {
                return false;
            }
            panel = RuntimePanelUtils.ScreenToPanel(layer.panel,
                new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
            return true;
        }

        // ── 媒体排序控件 ────────────────────────────────────────────────

        /// <summary>
        /// 指针是不是在媒体页（左栏）里。
        ///
        /// 剪贴板粘贴按这个分流：在媒体页上只把图存进目录，在时间轴上才建装饰物。
        ///
        /// 左栏是 UI Toolkit 的，坐标要用**面板坐标**比（面板坐标就是设计坐标，
        /// 参考分辨率 1920×1080），不能拿屏幕像素直接比。
        /// </summary>
        internal bool IsPointerOverMediaPage()
        {
            if (overlay == null || root == null || !overlay.IsMediaPane)
            {
                return false;
            }
            Vector2 panel;
            if (!TryGetPointerPanelPosition(root, out panel))
            {
                return false;
            }
            return panel.x >= paneX && panel.x <= paneX + width
                && panel.y >= paneY && panel.y <= paneY + height;
        }
        /// <summary>反序按钮里的一支箭头。</summary>
        private static VisualElement MakeSortArrow(Texture2D texture, float left)
        {
            VisualElement arrow = new VisualElement();
            arrow.style.position = Position.Absolute;
            arrow.style.left = left;
            arrow.style.top = 3f;
            arrow.style.width = 10f;
            arrow.style.height = MediaHeaderHeight - 6f;
            arrow.style.backgroundImage = Background.FromTexture2D(texture);
            arrow.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
            arrow.pickingMode = PickingMode.Ignore;
            return arrow;
        }

        /// <summary>
        /// 把"现在按什么排、是不是反序"画出来。
        ///
        /// 每帧调，但只有组合变了才动 UI（`mediaSortVisualSignature`）——
        /// 每帧写 label / opacity 会让 UITK 反复标记脏区。
        /// </summary>
        private void RefreshMediaSortVisuals()
        {
            if (overlay == null || mediaSortLabel == null)
            {
                return;
            }
            bool byName = overlay.MediaSorting == EditorStudioOverlay.MediaSortKind.Name;
            bool reversed = overlay.MediaSortReversed;
            int signature = (byName ? 2 : 0) | (reversed ? 1 : 0);
            if (signature == mediaSortVisualSignature)
            {
                return;
            }
            mediaSortVisualSignature = signature;
            mediaSortLabel.text = byName ? "按名称" : "按时间";
            // 亮的那支 = 当前方向：正序（默认）向上，反序向下。
            if (mediaSortUpIcon != null)
            {
                mediaSortUpIcon.style.opacity = reversed ? MediaSortIdleArrowAlpha : 1f;
            }
            if (mediaSortDownIcon != null)
            {
                mediaSortDownIcon.style.opacity = reversed ? 1f : MediaSortIdleArrowAlpha;
            }
        }

        private void ToggleMediaSortMenu()
        {
            if (mediaSortMenuOpen)
            {
                HideMediaSortMenu();
                return;
            }
            ShowMediaSortMenu();
        }

        private void ShowMediaSortMenu()
        {
            EnsureMediaSortMenu();
            if (mediaSortMenu == null || mediaSortBlocker == null || overlay == null)
            {
                return;
            }
            // 弹层挂在宿主层（设计坐标），所以要把左栏的局部坐标加上 pane 的绝对位置。
            mediaSortMenu.style.left = paneX + mediaSortLeft;
            mediaSortMenu.style.top = paneY + mediaSortTop + MediaHeaderHeight + 2f;
            mediaSortMenu.style.width = MediaSortWidth;
            RefreshMediaSortMenuRows();
            if (!mediaSortMenuOpen)
            {
                // 弹层开着时滚轮不能穿透去滚左栏 / 参数栏。
                UiToolkitHost.PushManualWheelBlock();
            }
            mediaSortBlocker.style.display = DisplayStyle.Flex;
            mediaSortMenu.style.display = DisplayStyle.Flex;
            mediaSortMenuOpen = true;
        }

        private void HideMediaSortMenu()
        {
            if (mediaSortMenuOpen)
            {
                mediaSortMenuOpen = false;
                UiToolkitHost.PopManualWheelBlock();
            }
            if (mediaSortMenu != null)
            {
                mediaSortMenu.style.display = DisplayStyle.None;
            }
            if (mediaSortBlocker != null)
            {
                mediaSortBlocker.style.display = DisplayStyle.None;
            }
        }

        private void EnsureMediaSortMenu()
        {
            if (mediaSortMenu != null && mediaSortBlocker != null)
            {
                return;
            }
            VisualElement layer = UiToolkitHost.EnsureWindowLayer();
            if (layer == null)
            {
                return;
            }

            // 透明遮罩：铺满整层，点任何地方都收起弹层。
            mediaSortBlocker = new VisualElement { name = "MediaSortBlocker" };
            mediaSortBlocker.style.position = Position.Absolute;
            mediaSortBlocker.style.left = 0f;
            mediaSortBlocker.style.top = 0f;
            mediaSortBlocker.style.right = 0f;
            mediaSortBlocker.style.bottom = 0f;
            mediaSortBlocker.style.backgroundColor = Color.clear;
            mediaSortBlocker.style.display = DisplayStyle.None;
            mediaSortBlocker.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                HideMediaSortMenu();
            });
            layer.Add(mediaSortBlocker);

            mediaSortMenu = new VisualElement { name = "MediaSortMenu" };
            mediaSortMenu.style.position = Position.Absolute;
            // 和参数栏的下拉弹层同一套：浮一档的实底 + #3A3A3C 描边。
            mediaSortMenu.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            mediaSortMenu.style.display = DisplayStyle.None;
            mediaSortMenu.style.paddingTop = 4f;
            mediaSortMenu.style.paddingBottom = 4f;
            mediaSortMenu.style.borderLeftWidth = 1f;
            mediaSortMenu.style.borderRightWidth = 1f;
            mediaSortMenu.style.borderTopWidth = 1f;
            mediaSortMenu.style.borderBottomWidth = 1f;
            mediaSortMenu.style.borderLeftColor = UiTheme.Current.FieldBorder;
            mediaSortMenu.style.borderRightColor = UiTheme.Current.FieldBorder;
            mediaSortMenu.style.borderTopColor = UiTheme.Current.FieldBorder;
            mediaSortMenu.style.borderBottomColor = UiTheme.Current.FieldBorder;
            Round(mediaSortMenu, UiRadius.Sm);
            layer.Add(mediaSortMenu);
        }

        private void RefreshMediaSortMenuRows()
        {
            if (mediaSortMenu == null || overlay == null)
            {
                return;
            }
            mediaSortMenu.Clear();
            AddMediaSortRow("按时间", EditorStudioOverlay.MediaSortKind.Time);
            AddMediaSortRow("按名称", EditorStudioOverlay.MediaSortKind.Name);
        }

        private void AddMediaSortRow(string text, EditorStudioOverlay.MediaSortKind kind)
        {
            bool selected = overlay.MediaSorting == kind;
            Label row = new Label(text);
            row.style.height = 26f;
            row.style.paddingLeft = 8f;
            row.style.fontSize = 12f;
            row.style.color = selected
                ? UiTheme.Current.TextPrimary : UiTheme.Current.TextSecondary;
            row.style.unityFontStyleAndWeight =
                selected ? FontStyle.Bold : FontStyle.Normal;
            row.style.unityTextAlign = TextAnchor.MiddleLeft;
            row.style.backgroundColor = selected
                ? UiTheme.Current.SelectedHoverFill : Color.clear;

            Color idle = row.style.backgroundColor.value;
            row.RegisterCallback<MouseEnterEvent>(delegate
            {
                row.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
            });
            row.RegisterCallback<MouseLeaveEvent>(delegate
            {
                row.style.backgroundColor = idle;
            });
            row.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                evt.StopPropagation();
                if (overlay != null)
                {
                    overlay.SetMediaSortKind(kind);
                }
                HideMediaSortMenu();
            });
            mediaSortMenu.Add(row);
        }

        private static int IndexOfMedia(List<EditorProjectMediaItem> items,
            EditorProjectMediaItem item)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], item))
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// 把已经解出来的缩略图贴到对应的卡片上。
        ///
        /// **这件事必须每帧做，不能挂在「指纹变了才重建」那条路上。**
        /// 解码是排队 + 分帧做的（`ProcessMediaThumbnailQueue` 有时间和数量预算），
        /// 首帧建卡片时一张都还没解出来。旧实现把「建缩略图元素」放在
        /// `TryGetMediaThumbnail` 成功那一刻，而卡片重建的指纹只看路径和选中项 ——
        /// 缩略图后来解出来了、指纹却没变，重建永远不触发，于是
        /// **媒体栏一张图都不显示**（用户报「媒体栏的图片一个都没加载」）。
        ///
        /// 现在缩略图元素常驻、只切 `display` 和 `backgroundImage`，
        /// 这段每 0.12 秒跑一次，几十上百张也只是比一下引用。
        /// </summary>
        /// <summary>
        /// 这些卡片是常驻的真实元素，<see cref="MediaCardView.Applied"/> 持有贴图直到整批重建。
        /// 缓存淘汰前必须问这里；只看旧的 uGUI 池会误以为 981 张图都没人用，销毁后补图又再次淘汰。
        /// </summary>
        private bool IsMediaPageVisible()
        {
            return root != null && overlay != null && overlay.IsVisible
                && overlay.CurrentBrowserTabIndex() == 1;
        }

        internal bool IsMediaThumbnailKeyBound(string key)
        {
            if (!IsMediaPageVisible() || string.IsNullOrWhiteSpace(key))
            {
                return false;
            }
            for (int i = 0; i < mediaCards.Count; i++)
            {
                if (string.Equals(EditorStudioOverlay.GetMediaThumbnailKey(mediaCards[i].Item), key,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private void SyncMediaThumbnails()
        {
            if (overlay == null || mediaCards.Count == 0)
            {
                return;
            }
            int appliedThisPass = 0;
            for (int i = 0; i < mediaCards.Count; i++)
            {
                MediaCardView view = mediaCards[i];
                if (view.Item == null || view.Thumb == null)
                {
                    continue;
                }
                Texture2D texture;
                if (!overlay.TryGetMediaThumbnail(view.Item, out texture) || texture == null)
                {
                    // **已经贴上过的贴图被缓存回收了。**
                    // 缓存有 512 条上限，图多的谱会把旧贴图 `Destroy` 掉；
                    // 用 `!= null` 判不出来（`UnityEngine.Object` 的假 null 让
                    // 已销毁对象也等于 null），所以拿 `ReferenceEquals` 认一下
                    // 「原来贴过、现在没了」。认出来就退回凹槽 ——
                    // 下一轮 `TryGetMediaThumbnail` 会重新排队解码。
                    if (!ReferenceEquals(view.Applied, null))
                    {
                        view.Applied = null;
                        view.Thumb.style.backgroundImage = null;
                        view.Thumb.style.display = DisplayStyle.None;
                        if (view.Well != null)
                        {
                            view.Well.style.display = DisplayStyle.Flex;
                        }
                    }
                    // 还没解出来（或这张本来就不给解，比如 .gif）：保持凹槽。
                    continue;
                }
                if (ReferenceEquals(view.Applied, texture))
                {
                    continue;
                }
                view.Applied = texture;
                view.Thumb.style.backgroundImage = Background.FromTexture2D(texture);
                view.Thumb.style.display = DisplayStyle.Flex;
                if (view.Well != null)
                {
                    view.Well.style.display = DisplayStyle.None;
                }
                appliedThisPass++;
            }

            // 只报一次「第一批贴上了几张」—— 这句是给「一张图都不显示」这类
            // 报告准备的：有它就能分清是"根本没解出来"还是"解出来了没贴上"。
            if (appliedThisPass > 0 && !reportedThumbnailApply)
            {
                reportedThumbnailApply = true;
                UiToolkitHost.Log("媒体缩略图已贴上 " + CountAppliedThumbnails()
                    + " / " + mediaCards.Count + " 张");
            }
        }

        /// <summary>这条探针只打一次，别刷屏。</summary>
        private bool reportedThumbnailApply;

        private int CountAppliedThumbnails()
        {
            int n = 0;
            for (int i = 0; i < mediaCards.Count; i++)
            {
                if (!ReferenceEquals(mediaCards[i].Applied, null))
                {
                    n++;
                }
            }
            return n;
        }

        /// <summary>
        /// 拖动媒体卡去预览区 = 建一个装饰物。
        ///
        /// 只负责在按下并移开超过阈值的那一刻告诉 `EditorSceneInteraction`，
        /// 调的是和 uGUI 版同一个入口（`ArmMediaDrop`）。
        /// </summary>
        private void TickMediaDrag()
        {
            if (dragCandidate == null || dragArmed || Input.GetMouseButton(0) == false)
            {
                if (!Input.GetMouseButton(0))
                {
                    dragCandidate = null;
                    dragArmed = false;
                }
                return;
            }
            if (EditorSceneInteraction.IsMediaDropActive)
            {
                return;
            }
            if (Vector2.Distance(dragPressScreen, Input.mousePosition) < MediaDragThreshold)
            {
                return;
            }
            if (!EditorSceneInteraction.ArmMediaDrop(
                    dragCandidate.FileName, dragCandidate.AbsolutePath))
            {
                dragCandidate = null;
                return;
            }
            dragArmed = true;
        }

        // ── 设置页 ──────────────────────────────────────────────────────

        /// <summary>
        /// 六个设置页各建一个钉死的参数栏实例，塞进对应槽位。
        ///
        /// **六个实例常驻**是传送带的前提：页一直活着、一直并排，
        /// 滑过去才有内容。代价是各自轮询，间隔 0.12 秒，很便宜。
        /// </summary>
        private void BuildSettingsPages()
        {
            LevelEventType[] pages = EditorStudioOverlay.SettingsPageTypes();
            if (pages == null || overlay == null || overlay.PropertyPanel == null)
            {
                return;
            }
            for (int i = 0; i < pages.Length; i++)
            {
                VisualElement slot = MakeSlot(2 + i);
                slot.style.flexDirection = FlexDirection.Column;
                UiToolkitPropertyPane pane = new UiToolkitPropertyPane();
                if (pane.BuildSettingsPage(slot, overlay, overlay.PropertyPanel, pages[i]))
                {
                    settingsPanes.Add(pane);
                }
                else
                {
                    Label failed = new Label("这一页建不起来：" + pages[i]);
                    failed.style.fontSize = 12f;
                    failed.style.color = UiTheme.Current.FeedbackDanger;
                    slot.Add(failed);
                }
            }
        }

        // ── 每帧 ────────────────────────────────────────────────────────

        /// <summary>
        /// 推手动滚轮。**只推当前那一页** —— 两页共用一个 `Tick`，
        /// 都推的话指针在一页上滚，另一页也会跟着动。
        /// </summary>
        private void TickWheels()
        {
            // 页签下标 0 = 装饰物、1 = 媒体（见 `CurrentBrowserTabIndex`）。
            int index = overlay == null ? 0 : overlay.CurrentBrowserTabIndex();
            Action wheel = index == 1 ? mediaWheel : decoWheel;
            if (wheel != null)
            {
                wheel();
            }
        }

        internal void Tick()
        {
            if (root == null)
            {
                return;
            }
            TickStrip();

            // **滚轮要在节流之前推。** 下面有 0.12 秒的轮询节流（重建用），
            // 滚轮挂到它后面会被压到 8fps，手感像卡住。
            TickWheels();

            // 气泡和拖动幻影都跟指针，同样不能挂到节流后面（会变成 8fps 的抽搐）。
            TickMediaTip();
            TickMediaGhost();
            // 排序控件那两处状态（文字 + 哪支箭头亮）跟着这里刷新。
            RefreshMediaSortVisuals();

            float now = Time.unscaledTime;
            if (now < nextPoll)
            {
                return;
            }
            nextPoll = now + PollInterval;


            SyncDecorations();
            if (IsMediaPageVisible())
            {
                SyncMedia();
                // **缩略图要在 SyncMedia 之后单独补。**
                // `SyncMedia` 只在"内容指纹变了"时重建卡片，而缩略图是解出来
                // 之后才有的，指纹不会因为这件事变 —— 不单独补就永远不显示。
                // 页签切回媒体时下一次轮询立即补齐，隐藏时 Queue 与解码都由别处停掉。
                SyncMediaThumbnails();
            }
            TickMediaDrag();
        }

        private void TickStrip()
        {
            if (strip == null)
            {
                return;
            }
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f)
            {
                // 指数收敛：越近越慢，落定不突兀。0.22 对应约 150ms 收敛到 95%。
                float t = 1f - Mathf.Exp(-14f * dt);
                stripOffset = Mathf.Lerp(stripOffset, stripTarget, t);
                if (Mathf.Abs(stripTarget - stripOffset) < 0.5f)
                {
                    stripOffset = stripTarget;
                }
                strip.style.left = stripOffset;
            }
        }

        /// <summary>每个设置页实例的每帧推进 —— 由 `EditorStudioOverlay` 统一驱动。</summary>
        internal void TickSettingsPanes()
        {
            // 懒建：右栏的参数栏比左栏晚建（`BuildInspector` 在 `BuildBrowser` 之后），
            // 六个设置页要共用那个写入层，所以这里等它出现。
            if (settingsPanes.Count == 0 && overlay != null && overlay.PropertyPanel != null)
            {
                BuildSettingsPages();
            }

            for (int i = 0; i < settingsPanes.Count; i++)
            {
                if (settingsPanes[i] != null)
                {
                    settingsPanes[i].TickPane();
                }
            }
        }

        // ── 小工具 ──────────────────────────────────────────────────────

        private static string FirstCharacter(string value)
        {
            return string.IsNullOrEmpty(value) ? string.Empty : value.Substring(0, 1);
        }

        private static Sprite TypeIconOf(LevelEventType type)
        {
            if (GCS.levelEventIcons == null)
            {
                return null;
            }
            Sprite sprite;
            return GCS.levelEventIcons.TryGetValue(type, out sprite) ? sprite : null;
        }

        /// <summary>
        /// 搜索框。**没有主题样式表时 `TextField` 是「空的」** —— 既没背景也没描边，
        /// 看上去就是一行灰字飘在面板里。这里把这几条补全。
        /// </summary>
        private static TextField MakeSearchField(string placeholder)
        {
            TextField field = new TextField();
            UiToolkitHost.StyleTextField(field);
            field.style.height = SearchHeight;
            try
            {
                field.textEdition.placeholder = placeholder;
                field.textEdition.hidePlaceholderOnFocus = true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.Log("左栏搜索框占位文字打不上去：" + exception.Message);
            }
            return field;
        }

        private static void Round(VisualElement element, float radius)
        {
            element.style.borderTopLeftRadius = radius;
            element.style.borderTopRightRadius = radius;
            element.style.borderBottomLeftRadius = radius;
            element.style.borderBottomRightRadius = radius;
        }
    }
}
