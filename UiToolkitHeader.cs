using System;
using System.Collections.Generic;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 工作台顶栏 + 菜单栏 + 下拉浮层的 **UI Toolkit 版**。
    ///
    /// 和左栏、参数栏同一套并存策略：uGUI 那份原样留着，这里建不出来就返回
    /// false，调用方退回旧版。所以这个类**只读工作台的状态、只调公开入口**，
    /// 不碰任何写入路径。
    ///
    /// 版式数字一个都没改（顶栏 54、菜单栏 30、设计尺寸 1920×1080），
    /// 换的只是画法：uGUI 是「CreateImage + SetTopLeft 手摆」，
    /// 这里是绝对定位的 VisualElement。
    ///
    /// 几条这一块特有的坑：
    ///
    /// 1. **顶栏那条 uGUI 带子必须关掉。** UITK 层只比 uGUI 高一位
    ///    （30001 vs 30000），可那块 uGUI Header 是 raycastTarget = true
    ///    的实心 Image —— 不关它，点上去先被 uGUI 吃掉。调用方负责。
    ///
    /// 2. **品牌字的三色渐变走富文本。** Label 不支持 TMP 的顶点渐变，
    ///    但 TextElement.enableRichText 默认是 true（反编译确认），
    ///    <color=#RRGGBB> 逐字符上色和 TMP 那版**像素级等价** ——
    ///    uGUI 那边三色也是逐字硬切（见 UiTextGradient.BuildPerCharacter，
    ///    TMP 的顶点渐变只有四个角、只能表达两色）。
    ///
    /// 3. **用下划线表达「能点」，不用 TMP 的 <u>。** UI Toolkit 这个版本
    ///    没有 textDecorationLine（技能里记着），所以版本号下面画一条
    ///    1px 的 VisualElement。
    ///
    /// 4. **下拉浮层开着要关掉 uGUI 射线**（SetBlocksNativeInput）。
    ///    两套输入链互不知情，不关会点穿到下面的面板。
    /// </summary>
    internal sealed class UiToolkitHeader
    {
        // ── 版式常量：全部照抄 uGUI 版，换框架不动版式 ──────────────
        private const float DesignWidth = 1920f;
        private const float HeaderHeight = 54f;
        private const float MenuBarHeight = 30f;
        private const float BrandMarkX = 24f;
        private const float BrandMarkRuleWidth = 3f;
        private const float BrandMarkRuleHeight = 12f;
        private const float BrandMarkGap = 8f;
        private const float BrandMarkRight = BrandMarkX + BrandMarkRuleWidth + BrandMarkGap;

        private const float MenuButtonWidth = 68f;
        private const float MenuButtonGap = 2f;
        private const float MenuButtonInset = 18f;
        private const float MenuButtonTop = 3f;

        private const float DropdownWidth = 240f;
        private const float DropdownRowHeight = 28f;
        private const float DropdownPad = 6f;
        private const float DropdownSeparator = 9f;

        /// <summary>
        /// 浮层阻断 uGUI 射线时用的 owner。
        ///
        /// **必须给一个专属名字。** 裸 `SetBlocksNativeInput(true/false)` 走的
        /// 是同一个 "default" 槽位，和调色盘、设置窗口共用一个 ——
        /// 关菜单时会把别人还开着的射线一起恢复，点穿就回来了。
        /// </summary>
        private const string DropdownOwner = "MenuDropdown";

        /// <summary>模式切换那颗梯形：贴住顶边、去掉顶边描边，读成「从顶栏垂下来的标签」。</summary>
        /// <summary>
        /// 悬停 / 展开 / 选中 三种状态共用同一个底色。
        ///
        /// **为什么不区分**：这套界面的每一块面都是同一档灰，状态之间的差别
        /// 靠「有没有底色」而不是「底色深浅」表达 —— 和 macOS 的列表行一致。
        /// 三种状态各调一个色号，最后一定是三个几乎一样的灰，反而看不出区别。
        /// </summary>
        private static Color HoverFill { get { return UiTheme.Current.SurfaceRaised; } }

        private const float ModeWidth = 150f;
        private const float ModeHeight = 40f;
        private const float ModeSlant = 11f;
        private const float ModeStroke = 3f;

        /// <summary>用户 2026-11-07 指定：模式切换的字和图都用蓝色。</summary>
        private static Color ModeSwitchColor { get { return UiPrimitives.Hex("38BDF8"); } }

        // ── 状态 ────────────────────────────────────────────────
        private EditorStudioOverlay overlay;
        private VisualElement root;              // 顶栏 + 菜单栏，整块
        private Label brandLabel;
        private Label versionLabel;
        private Label modeLabel;
        private VisualElement modeView;
        private VisualElement dropdownLayer;
        private VisualElement blocker;
        private readonly List<Dropdown> dropdowns = new List<Dropdown>();
        private Dropdown openDropdown;
        private string openName;
        private bool visible = true;
        private string lastModeState;

        /// <summary>一个下拉浮层。懒建一次、之后复用（uGUI 版是 menuDropdowns 字典）。</summary>
        private sealed class Dropdown
        {
            internal string Name;
            internal VisualElement Body;
            internal VisualElement AnchorButton;
            /// <summary>
            /// 按钮在设计坐标里的左缘。
            ///
            /// **浮层位置用它算，不用 `worldBound`。** `worldBound` 要等布局
            /// 跑完才有值，而这里是「刚把浮层显示出来」的同一帧 —— 量到的
            /// 是上一帧的 0，浮层会先闪到最左边再跳回来。
            /// </summary>
            internal float AnchorLeft;
        }

        internal bool IsBuilt
        {
            get { return root != null; }
        }

        // ── 建立 ────────────────────────────────────────────────

        /// <summary>建整块。宿主拿不到时返回 false，调用方回退到 uGUI 版。</summary>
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

                root = new VisualElement { name = "HeaderBar" };
                root.style.position = Position.Absolute;
                root.style.left = 0f;
                root.style.top = 0f;
                root.style.width = DesignWidth;
                // 顶栏 + 菜单栏是同一条带子，合成一个容器。
                root.style.height = HeaderHeight + MenuBarHeight;
                root.style.flexDirection = FlexDirection.Column;
                root.style.flexShrink = 0f;
                layer.Add(root);

                BuildHeaderBand();
                BuildMenuBand();
                BuildDropdownLayer(layer);

                UiToolkitHost.Log("顶栏（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建顶栏失败：" + exception);
                Destroy();
                return false;
            }
        }

        /// <summary>整块拆掉。宿主重建时调。</summary>
        internal void Destroy()
        {
            CloseDropdown();
            if (root != null && root.parent != null)
            {
                root.parent.Remove(root);
            }
            if (dropdownLayer != null && dropdownLayer.parent != null)
            {
                dropdownLayer.parent.Remove(dropdownLayer);
            }
            root = null;
            dropdownLayer = null;
            blocker = null;
            brandLabel = null;
            versionLabel = null;
            modeLabel = null;
            modeView = null;
            dropdowns.Clear();
            openDropdown = null;
            openName = null;
            lastModeState = null;
            overlay = null;
        }

        // ── 品牌那一行（高 54）─────────────────────────────────

        private void BuildHeaderBand()
        {
            VisualElement band = new VisualElement { name = "HeaderBand" };
            band.style.height = HeaderHeight;
            band.style.flexShrink = 0f;
            // 不填充：透出来的是 uGUI 那层遮沿（#1c1c1e），
            // 于是整块工作台只有一种底色，层级靠 84px 处那条 1px 线来表达。
            // 顶栏那条带子自己吃点击：它底下是游戏画面，穿过去会误点到东西。
            band.pickingMode = PickingMode.Position;
            root.Add(band);

            // 装饰清零：品牌竖条已移除。

            // 品牌字：三色逐字符渐变（见类头注释第 2 条）。
            brandLabel = new Label(BuildBrandRichText("ADOFAI  EDITOR STUDIO"));
            brandLabel.name = "BrandTitle";
            brandLabel.style.position = Position.Absolute;
            brandLabel.style.left = BrandMarkRight;
            brandLabel.style.top = 9f;
            brandLabel.style.width = 360f;
            brandLabel.style.height = 36f;
            brandLabel.style.fontSize = UiType.TitleLg;
            brandLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            brandLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            brandLabel.style.whiteSpace = WhiteSpace.NoWrap;
            brandLabel.pickingMode = PickingMode.Ignore;
            band.Add(brandLabel);

            // 版本号：蓝色 + 下面一条 1px 下划线（UITK 没有 text-decoration）。
            // 位置按品牌字的**实际宽度**算，不写死 x —— 字体或文案一换就叠在一起。
            float brandWidth = MeasureWidth(brandLabel, 360f);
            float versionX = BrandMarkRight + brandWidth + 12f;
            Color link = overlay != null ? overlay.VersionLinkColor : UiTheme.Current.TextPrimary;

            versionLabel = MakeLabel("Version", "v" + EditorStudioOverlay.ModVersion,
                versionX, 9f, 220f, 36f, UiType.Body, link);
            versionLabel.style.whiteSpace = WhiteSpace.NoWrap;
            band.Add(versionLabel);

            // 装饰清零：版本号下划线已移除。

            // 点击层。**UI Toolkit 里不需要 uGUI 那个 workaround** ——
            // 那边「一个物体只能有一个 Graphic」，才逼出单独一个透明 Image
            // 去接点击；这里给 Label 直接挂回调就行，它是同一个元素、不冲突。
            versionLabel.pickingMode = PickingMode.Position;
            versionLabel.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null)
                {
                    overlay.ShowVersionWindow();
                }
            });

            // **「剪辑器工作台」那行副标题已删**（用户 2026-11-19 要求）。
            // 顶栏本来就窄，品牌字 + 版本号之后那条副标题只是重复了一遍
            // 同一件事，删掉反而清爽。

            // 模式切换（正中那颗倒梯形）。
            BuildModeSwitch(band);

            // 联机入口。**暂时还是封着** —— 和 uGUI 版同一句占位提示，
            // 等多人写谱真的开口了，把那句换成面板开关。
            BuildFlatButton(band, "Multiplayer", 1540f, 13f, 96f, 28f, "联机",
                delegate
                {
                    if (overlay != null)
                    {
                        overlay.SetTransientStatus("联机功能开发中，敬请期待");
                    }
                });

            // 「?」空心圆钮。
            BuildHelpButton(band);

            // 右下角快捷键提示。
            Label shortcut = MakeLabel("Shortcut", "左下角按钮  打开工作台  ·  Esc  关闭",
                DesignWidth - 230f, 13f, 206f, 28f, UiType.Body, UiTheme.Current.TextMuted);
            shortcut.style.unityTextAlign = TextAnchor.MiddleRight;
            shortcut.style.whiteSpace = WhiteSpace.NoWrap;
            band.Add(shortcut);
        }

        /// <summary>
        /// 品牌字的三色富文本。
        ///
        /// 取样规则和 UiTextGradient.BuildPerCharacter **完全同一份**：
        /// t = (i + 0.5) / 长度，在色标之间线性插值；空格不套标签
        /// （套了会多出标签本身的宽度误差）。
        /// </summary>
        private static string BuildBrandRichText(string text)
        {
            Color[] stops = UiTheme.Current.BrandGradient;
            if (stops == null || stops.Length == 0)
            {
                return text;
            }
            if (stops.Length == 1)
            {
                return "<color=#" + Hex(stops[0]) + ">" + text + "</color>";
            }

            System.Text.StringBuilder builder = new System.Text.StringBuilder(text.Length * 24);
            for (int i = 0; i < text.Length; i++)
            {
                char glyph = text[i];
                if (glyph == ' ')
                {
                    builder.Append(' ');
                    continue;
                }
                float t = text.Length == 1 ? 0f : (i + 0.5f) / text.Length;
                builder.Append("<color=#").Append(Hex(Sample(stops, t))).Append('>')
                    .Append(glyph).Append("</color>");
            }
            return builder.ToString();
        }

        private static Color Sample(Color[] stops, float t)
        {
            t = Mathf.Clamp01(t);
            float scaled = t * (stops.Length - 1);
            int index = Mathf.Min(Mathf.FloorToInt(scaled), stops.Length - 2);
            return Color.Lerp(stops[index], stops[index + 1], scaled - index);
        }

        private static string Hex(Color color)
        {
            Color32 c = color;
            return c.r.ToString("X2") + c.g.ToString("X2") + c.b.ToString("X2");
        }

        /// <summary>
        /// 量一段文字有多宽。
        ///
        /// 版本号要贴着品牌字后面站，而品牌字的宽度取决于字体 —— 写死数会叠。
        /// MeasureTextSize 走 TextCore 自己量字形，布局算完之前也能用。
        /// </summary>
        private static float MeasureWidth(TextElement element, float fallback)
        {
            if (element == null)
            {
                return fallback;
            }
            try
            {
                // MeasureMode 是 VisualElement 的嵌套枚举，要写全名。
                Vector2 size = element.MeasureTextSize(
                    element.text, float.NaN, VisualElement.MeasureMode.Undefined,
                    float.NaN, VisualElement.MeasureMode.Undefined);
                if (!float.IsNaN(size.x) && size.x > 0f)
                {
                    return size.x;
                }
            }
            catch (Exception)
            {
                // 量不出来就退回保守值，不至于叠字。
            }
            return fallback;
        }

        // ── 模式切换：Painter2D 画倒梯形 ────────────────────────

        /// <summary>
        /// 正中那颗倒梯形。**只描边、不填充**，和 uGUI 版一致：
        /// 内部透空，只有一圈纯黑描边，读成「从顶栏上沿垂下来的一枚标签」。
        ///
        /// uGUI 那边用运行时生成的一格贴图（GetTrapezoidSprite），
        /// 这里用 Painter2D 画：贴图在任何非 1:1 缩放下都会糊，几何不会。
        /// 形状按原定义 —— 底边窄、顶边宽，**顶边不画**（它贴着顶栏上沿，
        /// 画出来就是一条横穿画面的黑线）。
        /// </summary>
        private void BuildModeSwitch(VisualElement band)
        {
            modeView = new VisualElement { name = "ModeSwitch" };
            modeView.style.position = Position.Absolute;
            modeView.style.left = (DesignWidth - ModeWidth) * 0.5f;
            modeView.style.top = 0f;
            modeView.style.width = ModeWidth;
            modeView.style.height = ModeHeight;
            modeView.pickingMode = PickingMode.Position;
            band.Add(modeView);

            // 无边框实心圆角块。原来画的是梯形描边（三段黑线），
            // 那道线在深色底上读成一块脏污，而且和整套 UI 的圆角语言不一致。
            // 现在只用「底色 + 圆角」表达可点区域，不画任何线。
            modeView.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            Round(modeView, UiRadius.Sm);

            modeView.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null)
                {
                    overlay.OpenModeSwitchWindow();
                }
            });

            // 文字：写「当前模式」。
            modeLabel = new Label("只读模式");
            modeLabel.name = "ModeLabel";
            modeLabel.style.position = Position.Absolute;
            modeLabel.style.left = 0f;
            modeLabel.style.top = 0f;
            // 右边留出 26 给那枚双向箭头图标。
            modeLabel.style.width = ModeWidth - 26f;
            modeLabel.style.height = ModeHeight;
            modeLabel.style.fontSize = UiType.Body;
            modeLabel.style.color = ModeSwitchColor;
            modeLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            modeLabel.style.whiteSpace = WhiteSpace.NoWrap;
            modeLabel.pickingMode = PickingMode.Ignore;
            modeView.Add(modeLabel);

            // 右端那枚「双向切换」图标：纯几何画，不依赖任何运行时贴图
            // （uGUI 那边是 UiModeSwitchIcon 的白贴图 + Image.color 上蓝）。
            VisualElement icon = new VisualElement { name = "ModeIcon" };
            icon.style.position = Position.Absolute;
            icon.style.left = ModeWidth - 26f;
            icon.style.top = (ModeHeight - 16f) * 0.5f;
            icon.style.width = 16f;
            icon.style.height = 16f;
            icon.pickingMode = PickingMode.Ignore;
            icon.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                DrawSwapArrows(mgc.painter2D, 16f, ModeSwitchColor);
            };
            modeView.Add(icon);

            RefreshMode();
        }

        /// <summary>双向切换图标：上一排向右、下一排向左的两枚箭头。</summary>
        private static void DrawSwapArrows(Painter2D painter, float size, Color color)
        {
            float left = 1.5f;
            float right = size - 1.5f;
            float topRow = size * 0.32f;
            float bottomRow = size * 0.68f;
            float head = 3.2f;

            painter.fillColor = color;
            painter.strokeColor = color;
            painter.lineWidth = 1.4f;
            painter.lineCap = LineCap.Round;

            // 上一排：从左往右。
            painter.BeginPath();
            painter.MoveTo(new Vector2(left, topRow));
            painter.LineTo(new Vector2(right - head, topRow));
            painter.Stroke();
            painter.BeginPath();
            painter.MoveTo(new Vector2(right, topRow));
            painter.LineTo(new Vector2(right - head, topRow - head));
            painter.LineTo(new Vector2(right - head, topRow + head));
            painter.ClosePath();
            painter.Fill();

            // 下一排：从右往左。
            painter.BeginPath();
            painter.MoveTo(new Vector2(right, bottomRow));
            painter.LineTo(new Vector2(left + head, bottomRow));
            painter.Stroke();
            painter.BeginPath();
            painter.MoveTo(new Vector2(left, bottomRow));
            painter.LineTo(new Vector2(left + head, bottomRow - head));
            painter.LineTo(new Vector2(left + head, bottomRow + head));
            painter.ClosePath();
            painter.Fill();
        }

        /// <summary>顶栏那颗「?」：空心圆 + 白色问号。</summary>
        private void BuildHelpButton(VisualElement band)
        {
            VisualElement button = new VisualElement { name = "HelpButton" };
            button.style.position = Position.Absolute;
            button.style.left = 1656f;
            button.style.top = 10f;
            button.style.width = 34f;
            button.style.height = 34f;
            button.pickingMode = PickingMode.Position;
            button.generateVisualContent += delegate (MeshGenerationContext mgc)
            {
                Painter2D painter = mgc.painter2D;
                painter.strokeColor = Color.white;
                painter.lineWidth = 2.2f;
                painter.BeginPath();
                // 整圈 360°，从 0 度起。半径留出线宽的一半，描边才不会画到框外。
                painter.Arc(new Vector2(17f, 17f), 15.9f,
                    Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Stroke();
            };
            band.Add(button);

            Label question = new Label("?");
            question.name = "HelpLabel";
            question.style.position = Position.Absolute;
            question.style.left = 0f;
            question.style.top = 0f;
            question.style.width = 34f;
            question.style.height = 34f;
            question.style.fontSize = 26f;
            question.style.color = Color.white;
            question.style.unityTextAlign = TextAnchor.MiddleCenter;
            question.pickingMode = PickingMode.Ignore;
            button.Add(question);

            button.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null)
                {
                    overlay.ToggleHelpPanel();
                }
            });
        }

        /// <summary>
        /// 一颗平铺的小按钮（顶栏里的「联机」）。
        ///
        /// **不用 Button**：Button 是 TextElement，text 是它自己画出来的，
        /// 塞不进第二个元素（技能第 8 条）。这里要的是「一块底 + 一行字」，
        /// 直接搭个容器反而干净。
        /// </summary>
        private void BuildFlatButton(VisualElement band, string name,
            float x, float y, float width, float height, string text, Action onClick)
        {
            VisualElement box = new VisualElement { name = name };
            box.style.position = Position.Absolute;
            box.style.left = x;
            box.style.top = y;
            box.style.width = width;
            box.style.height = height;
            box.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            Round(box, 6f);
            box.pickingMode = PickingMode.Position;
            band.Add(box);

            Label label = new Label(text);
            label.style.flexGrow = 1f;
            label.style.fontSize = UiType.Body;
            label.style.color = UiTheme.Current.TextPrimary;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.pickingMode = PickingMode.Ignore;
            box.Add(label);

            box.RegisterCallback<MouseEnterEvent>(delegate
            {
                box.style.backgroundColor = UiTheme.Current.SurfaceRaisedHover;
            });
            box.RegisterCallback<MouseLeaveEvent>(delegate
            {
                box.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            });
            if (onClick != null)
            {
                box.RegisterCallback<MouseDownEvent>(delegate { onClick(); });
            }
        }

        // ── 菜单栏（高 30）────────────────────────────────────

        private void BuildMenuBand()
        {
            VisualElement band = new VisualElement { name = "MenuBand" };
            band.style.height = MenuBarHeight;
            band.style.flexShrink = 0f;
            // 和顶栏同一条面，同样不填充。
            band.pickingMode = PickingMode.Position;
            root.Add(band);

            // 菜单栏下沿一条 1px 横线，把顶栏与下面的工作区分开。
            // **必须画在这里**：走 UITK 时 uGUI 的 MenuBar 根本不建
            // （见 EditorStudioOverlay 的顶栏分支），线画在那边永远看不见。
            VisualElement rule = new VisualElement { name = "MenuRule" };
            rule.style.position = Position.Absolute;
            rule.style.left = 0f;
            rule.style.top = MenuBarHeight - 1f;
            rule.style.width = DesignWidth;
            rule.style.height = 1f;
            rule.style.backgroundColor = UiPrimitives.Hex("3D3D3E");
            rule.pickingMode = PickingMode.Ignore;
            band.Add(rule);

            // 三个按钮：文件 / 工程是下拉，「设置」点一下直接开窗。
            // （「偏好」已经并进设置窗口的左侧列表，这里不再保留。）
            float x = MenuButtonInset;
            x = AddMenuButton(band, "文件", x, true);
            x = AddMenuButton(band, "工程", x, true);
            x = AddMenuButton(band, "视图", x, true);
            AddMenuButton(band, "设置", x, false);
        }

        private float AddMenuButton(VisualElement band, string name, float x, bool dropdown)
        {
            VisualElement anchor = new VisualElement { name = "MenuButton_" + name };
            anchor.style.position = Position.Absolute;
            anchor.style.left = x;
            anchor.style.top = MenuButtonTop;
            anchor.style.width = MenuButtonWidth;
            anchor.style.height = MenuBarHeight - MenuButtonTop * 2f;
            Round(anchor, UiRadius.Sm);
            anchor.pickingMode = PickingMode.Position;
            band.Add(anchor);

            Label label = new Label(name);
            label.style.position = Position.Absolute;
            label.style.left = 0f;
            label.style.top = 0f;
            label.style.width = MenuButtonWidth;
            label.style.height = MenuBarHeight - MenuButtonTop * 2f;
            label.style.fontSize = UiType.Body;
            label.style.color = UiTheme.Current.TextPrimary;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.pickingMode = PickingMode.Ignore;
            anchor.Add(label);

            if (dropdown)
            {
                Dropdown entry = new Dropdown { Name = name, AnchorButton = anchor, AnchorLeft = x };
                dropdowns.Add(entry);
                anchor.RegisterCallback<MouseDownEvent>(delegate { ToggleDropdown(name); });
                anchor.RegisterCallback<MouseEnterEvent>(delegate
                {
                    anchor.style.backgroundColor = HoverFill;
                });
                anchor.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    // 开着的时候底色保持，否则读不出「哪一条菜单是展开的」。
                    anchor.style.backgroundColor = openName == name
                        ? HoverFill : Color.clear;
                });
            }
            else
            {
                // 「设置」：点一下直接开窗，不展开。
                anchor.RegisterCallback<MouseDownEvent>(delegate
                {
                    CloseDropdown();
                    if (overlay != null)
                    {
                        overlay.OpenSettingsWindow();
                    }
                });
                anchor.RegisterCallback<MouseEnterEvent>(delegate
                {
                    anchor.style.backgroundColor = HoverFill;
                });
                anchor.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    anchor.style.backgroundColor = Color.clear;
                });
            }

            return x + MenuButtonWidth + MenuButtonGap;
        }

        // ── 下拉浮层 ───────────────────────────────────────────

        /// <summary>
        /// 浮层那一层。
        ///
        /// **挂在 windowLayer 而不是顶栏下面**：顶栏是 54+30 的条子，
        /// 浮层要能画到它下面去。挂兄弟节点、最后 Add，天然压在其它面板之上。
        /// </summary>
        private void BuildDropdownLayer(VisualElement host)
        {
            dropdownLayer = new VisualElement { name = "MenuDropdownLayer" };
            dropdownLayer.style.position = Position.Absolute;
            dropdownLayer.style.left = 0f;
            dropdownLayer.style.top = 0f;
            dropdownLayer.style.right = 0f;
            dropdownLayer.style.bottom = 0f;
            dropdownLayer.pickingMode = PickingMode.Ignore;
            dropdownLayer.style.display = DisplayStyle.None;
            host.Add(dropdownLayer);

            // 全屏拦截层：点空白处关菜单，同时挡住下面板子的点击。
            // **让开顶栏那一条（54+30）** —— 盖住的话第二次点别的菜单会被它
            // 先接住，表现就是「点了没反应、要再点一下」。
            blocker = new VisualElement { name = "MenuBlocker" };
            blocker.style.position = Position.Absolute;
            blocker.style.left = 0f;
            blocker.style.right = 0f;
            blocker.style.top = HeaderHeight + MenuBarHeight;
            blocker.style.bottom = 0f;
            blocker.style.backgroundColor = new Color(0f, 0f, 0f, 0.001f);
            blocker.pickingMode = PickingMode.Position;
            dropdownLayer.Add(blocker);

            blocker.RegisterCallback<MouseDownEvent>(delegate (MouseDownEvent evt)
            {
                if (evt.target == blocker)
                {
                    CloseDropdown();
                }
            });
        }

        private void ToggleDropdown(string name)
        {
            if (openName == name)
            {
                CloseDropdown();
                return;
            }
            CloseDropdown();

            Dropdown dropdown = FindDropdown(name);
            if (dropdown == null)
            {
                return;
            }

            // 条目内容**每次打开都重算**（可用性、勾选状态只读模式一变就变）。
            // 只有几条，重建比「逐条改标记」更不容易漏。
            List<MenuEntry> entries = string.Equals(name, "文件", StringComparison.Ordinal)
                ? FileMenuEntries()
                : (string.Equals(name, "视图", StringComparison.Ordinal)
                    ? ViewMenuEntries() : ProjectMenuEntries());
            RebuildDropdown(dropdown, entries);

            dropdownLayer.style.display = DisplayStyle.Flex;
            dropdownLayer.BringToFront();
            dropdown.Body.style.display = DisplayStyle.Flex;
            // 贴锚点：按钮在设计坐标里的 x 就是浮层的 x，顶=54+30。
            // （用建按钮时记下的 AnchorLeft，理由见那个字段的说明。）
            dropdown.Body.style.left = dropdown.AnchorLeft;
            dropdown.Body.style.top = HeaderHeight + MenuBarHeight;

            openDropdown = dropdown;
            openName = name;
            dropdown.AnchorButton.style.backgroundColor = HoverFill;

            // **浮层开着必须关掉 uGUI 射线。** 两条独立的输入链，
            // 不关的话点在浮层空白处会穿透到下面的工作台按钮上。
            UiToolkitHost.SetBlocksNativeInput(DropdownOwner, true);
        }

        private void CloseDropdown()
        {
            if (openDropdown != null && openDropdown.Body != null)
            {
                openDropdown.Body.style.display = DisplayStyle.None;
                openDropdown.AnchorButton.style.backgroundColor = Color.clear;
            }
            if (dropdownLayer != null)
            {
                dropdownLayer.style.display = DisplayStyle.None;
            }
            if (openName != null)
            {
                // 按 owner 记账：只有「这个浮层」的那一票被撤掉，
                // 别人（调色盘、设置窗口）还开着的话射线仍然是关的。
                UiToolkitHost.SetBlocksNativeInput(DropdownOwner, false);
            }
            openDropdown = null;
            openName = null;
        }

        private Dropdown FindDropdown(string name)
        {
            for (int i = 0; i < dropdowns.Count; i++)
            {
                if (string.Equals(dropdowns[i].Name, name, StringComparison.Ordinal))
                {
                    return dropdowns[i];
                }
            }
            return null;
        }

        /// <summary>
        /// 重建一个下拉的内容。
        ///
        /// **七项都要照画**：Label / Shortcut / Action / EnabledWhen /
        /// CheckedWhen / SeparatorBefore / Placeholder。
        /// 漏 EnabledWhen 就是「点得动但没反应」，漏 CheckedWhen
        /// 就是「看不出哪个是开着的」。
        /// </summary>
        private void RebuildDropdown(Dropdown dropdown, List<MenuEntry> entries)
        {
            if (dropdown.Body == null)
            {
                dropdown.Body = new VisualElement { name = "Menu_" + dropdown.Name };
                dropdown.Body.style.position = Position.Absolute;
                dropdown.Body.style.width = DropdownWidth;
                // 浮层底面：比顶栏再亮一档，靠明度差浮起来。
                // 圆角走 macOS 规范的面板档（14），和对话框同一套。
                dropdown.Body.style.backgroundColor = UiPrimitives.Hex("2C2C2E");
                Round(dropdown.Body, UiRadius.Lg);
                dropdown.Body.pickingMode = PickingMode.Position;
                dropdownLayer.Add(dropdown.Body);
            }
            dropdown.Body.Clear();

            float height = DropdownPad * 2f;
            for (int i = 0; i < entries.Count; i++)
            {
                height += entries[i].SeparatorBefore
                    ? DropdownRowHeight + DropdownSeparator : DropdownRowHeight;
            }
            dropdown.Body.style.height = height;

            float y = DropdownPad;
            for (int i = 0; i < entries.Count; i++)
            {
                MenuEntry entry = entries[i];
                if (entry.SeparatorBefore)
                {
            // 装饰清零：分隔线已移除。
                    y += DropdownSeparator;
                }

                BuildDropdownRow(dropdown, entry, i, y);
                y += DropdownRowHeight;
            }
        }

        private void BuildDropdownRow(Dropdown dropdown, MenuEntry entry, int index, float y)
        {
            bool enabled = !entry.Placeholder
                && (entry.EnabledWhen == null || entry.EnabledWhen());
            bool on = entry.CheckedWhen != null && entry.CheckedWhen();

            VisualElement row = new VisualElement { name = "MenuRow_" + index };
            row.style.position = Position.Absolute;
            row.style.left = 4f;
            row.style.top = y;
            row.style.width = DropdownWidth - 8f;
            row.style.height = DropdownRowHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 8f;
            row.style.paddingRight = 8f;
            row.pickingMode = enabled ? PickingMode.Position : PickingMode.Ignore;
            Round(row, UiRadius.Xs);
            dropdown.Body.Add(row);

            // 勾选标记。uGUI 版是往文字前面塞「✓ 」，这里用一枚固定宽度的方块：
            // 塞进文字里会让「有勾 / 没勾」两行的字左缘对不齐。
            VisualElement mark = new VisualElement();
            mark.style.width = 14f;
            mark.style.flexShrink = 0f;
            mark.pickingMode = PickingMode.Ignore;
            if (on)
            {
                mark.generateVisualContent += delegate (MeshGenerationContext mgc)
                {
                    DrawCheck(mgc.painter2D, 14f, UiTheme.Current.TextPrimary);
                };
            }
            row.Add(mark);

            Label label = new Label(entry.Label);
            label.style.fontSize = UiType.Body;
            label.style.color = entry.Placeholder || !enabled
                ? UiTheme.Current.TextMuted : UiTheme.Current.TextPrimary;
            label.style.flexGrow = 1f;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.pickingMode = PickingMode.Ignore;
            row.Add(label);

            Label shortcut = new Label(entry.Shortcut ?? string.Empty);
            shortcut.style.fontSize = 12f;
            shortcut.style.color = UiTheme.Current.TextMuted;
            shortcut.style.flexShrink = 0f;
            shortcut.style.marginLeft = 8f;
            shortcut.style.whiteSpace = WhiteSpace.NoWrap;
            shortcut.pickingMode = PickingMode.Ignore;
            row.Add(shortcut);

            if (enabled)
            {
                MenuEntry captured = entry;
                row.RegisterCallback<MouseEnterEvent>(delegate
                {
                    row.style.backgroundColor = HoverFill;
                });
                row.RegisterCallback<MouseLeaveEvent>(delegate
                {
                    row.style.backgroundColor = Color.clear;
                });
                if (entry.Action != null)
                {
                    row.RegisterCallback<MouseDownEvent>(delegate
                    {
                        // **先关浮层再执行。** 动作里可能开窗口 / 弹确认框，
                        // 浮层留在最上面会盖住它们（uGUI 版也是这个顺序）。
                        CloseDropdown();
                        captured.Action();
                    });
                }
            }
        }

        /// <summary>菜单项前面那枚对勾。两条斜线，线帽圆头。</summary>
        private static void DrawCheck(Painter2D painter, float size, Color color)
        {
            painter.strokeColor = color;
            painter.lineWidth = 1.8f;
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;
            painter.BeginPath();
            painter.MoveTo(new Vector2(size * 0.18f, size * 0.52f));
            painter.LineTo(new Vector2(size * 0.42f, size * 0.76f));
            painter.LineTo(new Vector2(size * 0.84f, size * 0.24f));
            painter.Stroke();
        }

        // ── 菜单条目（照抄 uGUI 版，业务入口一个没动）─────────────

        /// <summary>一个菜单条目。字段和 uGUI 版 MenuEntry 一一对应。</summary>
        private sealed class MenuEntry
        {
            internal string Label;
            internal string Shortcut;
            internal Action Action;
            internal Func<bool> EnabledWhen;
            /// <summary>
            /// 打勾判据。**现在没有条目用它**（文件 / 工程菜单里没有开关项），
            /// 但保留：uGUI 版的「设置」下拉里那几个开发者开关还在等着搬回来
            /// （见 EditorStudioOverlay.SettingsMenuEntries 的说明），搬的时候
            /// 直接填这个字段即可，绘制那半边（DrawCheck）已经写好了。
            /// </summary>
#pragma warning disable 0649
            internal Func<bool> CheckedWhen;
#pragma warning restore 0649
            internal bool SeparatorBefore;
            internal bool Placeholder;
        }

        private List<MenuEntry> FileMenuEntries()
        {
            Func<bool> edit = delegate { return overlay != null && overlay.IsEditMode; };
            return new List<MenuEntry>
            {
                new MenuEntry { Label = "打开", Shortcut = "Ctrl+O", EnabledWhen = edit,
                    Action = delegate { overlay.MenuOpenLevel(); } },
                new MenuEntry { Label = "撤销", Shortcut = "Ctrl+Z", SeparatorBefore = true,
                    EnabledWhen = edit, Action = delegate { overlay.MenuUndo(); } },
                new MenuEntry { Label = "重做", Shortcut = "Ctrl+Y", EnabledWhen = edit,
                    Action = delegate { overlay.MenuRedo(); } },
                new MenuEntry { Label = "保存", Shortcut = "Ctrl+S", SeparatorBefore = true,
                    EnabledWhen = edit, Action = delegate { overlay.MenuSaveLevel(); } },
                new MenuEntry { Label = "另存为", Shortcut = "Ctrl+Shift+S", EnabledWhen = edit,
                    Action = delegate { overlay.MenuSaveLevelAs(); } },
            };
        }

        private List<MenuEntry> ProjectMenuEntries()
        {
            Func<bool> edit = delegate { return overlay != null && overlay.IsEditMode; };
            return new List<MenuEntry>
            {
                new MenuEntry { Label = "重置时间轴排版", EnabledWhen = edit,
                    Action = delegate { overlay.MenuResetTimelineLayout(); } },
                new MenuEntry { Label = "保存工程", SeparatorBefore = true, EnabledWhen = edit,
                    Action = delegate { overlay.MenuSaveProject(); } },
                new MenuEntry { Label = "另存工程（开发中）", Placeholder = true },
            };
        }

        private List<MenuEntry> ViewMenuEntries()
        {
            Func<bool> available = delegate { return overlay != null && overlay.TimelineView != null; };
            return new List<MenuEntry>
            {
                new MenuEntry
                {
                    Label = "放大",
                    EnabledWhen = available,
                    Action = delegate { overlay.MenuZoomTimeline(1.25f); },
                },
                new MenuEntry
                {
                    Label = "缩小",
                    EnabledWhen = available,
                    Action = delegate { overlay.MenuZoomTimeline(0.8f); },
                },
                new MenuEntry
                {
                    Label = "缩放复位（100%）",
                    EnabledWhen = available,
                    Action = delegate { overlay.MenuResetTimelineZoom(); },
                },
                new MenuEntry
                {
                    Label = "定位到播放头",
                    Shortcut = "Ctrl+K",
                    SeparatorBefore = true,
                    EnabledWhen = available,
                    Action = delegate { overlay.MenuLocateTimelinePlayhead(); },
                },
                new MenuEntry
                {
                    Label = "回原点",
                    Shortcut = "Ctrl+End",
                    EnabledWhen = available,
                    Action = delegate { overlay.MenuReturnToOrigin(); },
                },
            };
        }

        // ── 每帧 ────────────────────────────────────────────────

        /// <summary>每帧很便宜的一次同步：模式文字跟着 IsEditMode 走，变了才写。</summary>
        internal void Tick()
        {
            if (root == null)
            {
                return;
            }
            RefreshMode();
        }

        private void RefreshMode()
        {
            if (modeLabel == null || overlay == null)
            {
                return;
            }
            string state = overlay.IsEditMode ? "编辑模式" : "只读模式";
            if (state == lastModeState)
            {
                return;
            }
            lastModeState = state;
            modeLabel.text = state;
            modeLabel.style.color = ModeSwitchColor;
        }

        // ── 显隐 ────────────────────────────────────────────────

        /// <summary>
        /// 整块显隐。
        ///
        /// **和 uGUI 的显隐分开管**：工作台关掉时 UiToolkitHost.SetVisible
        /// 会把整层收掉（技能第 9 条：宿主挂着 DontDestroyOnLoad，
        /// 不主动收会留在屏幕上）。这个入口留给将来要单独藏顶栏的场合。
        /// </summary>
        internal void SetVisible(bool value)
        {
            visible = value;
            if (root != null)
            {
                root.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
            }
            if (!value)
            {
                CloseDropdown();
            }
        }

        /// <summary>现在有没有一个下拉是展开的。</summary>
        internal bool HasOpenDropdown
        {
            get { return openName != null; }
        }

        internal void CloseOpenDropdown()
        {
            CloseDropdown();
        }

        // ── 小工具 ──────────────────────────────────────────────

        /// <summary>
        /// 摆一个绝对定位的 Label。
        ///
        /// 坐标一律用 left / top 手摆，不用 flex —— 这套版式是照像素复刻
        /// uGUI 版的，交给 flex 反而会漂（同 UiToolkitColorPicker.MakeField）。
        /// </summary>
        private static Label MakeLabel(string name, string text,
            float x, float y, float width, float height, float fontSize, Color color)
        {
            Label label = new Label(text);
            label.name = name;
            label.style.position = Position.Absolute;
            label.style.left = x;
            label.style.top = y;
            label.style.width = width;
            label.style.height = height;
            label.style.fontSize = fontSize;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            label.pickingMode = PickingMode.Ignore;
            return label;
        }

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

        /// <summary>
        /// 宿主被拆掉时把静态持有者清掉。
        ///
        /// **不清的话下次拿到的是已销毁的宿主里的死元素**，而且
        /// `root != null` 的早退会让顶栏永远建不出来（技能「生命周期」那条）。
        /// 真正持有实例的是 EditorStudioOverlay.headerToolkit，那边自己会拆；
        /// 这里只是留个统一的收口点，将来加静态状态时有地方挂。
        /// </summary>
        internal static void Shutdown()
        {
        }
    }
}
