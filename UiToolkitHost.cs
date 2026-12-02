using System;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// UI Toolkit 的宿主：一块 `PanelSettings` + 一个 `UIDocument` + 若干层。
    ///
    /// **和 uGUI 并存**，不是替换。旧的 Canvas 还在 30000 层，这边压到 30001，
    /// 两块互不干扰；迁移是一个面板一个面板地换，随时能退回。
    ///
    /// 几条已经踩过的坑，写在最前面：
    ///
    /// 1. **字体必须挂到元素自己的 `style.unityFontDefinition`。**
    ///    只设 `PanelTextSettings.defaultFontAsset` 是不够的 ——
    ///    `TextUtilities.IsFontAssigned` 只看 `computedStyle`，不看 `defaultFontAsset`，
    ///    于是量测返回 NaN、一个字都不画。（2026-11-17 实测）
    ///
    /// 2. **主题样式表不用管。** 游戏没打包 `ThemeStyleSheet`，
    ///    `ApplyThemeStyleSheet` 在 null 时只打一条警告，渲染照常；
    ///    颜色一律用内联 `style.*` 写死，不依赖主题。
    ///
    /// 3. **字体回退是自动的。** 实测把 LiberationSans 挂上去之后，
    ///    日志里 `TryAddCharacters("亚中")` 报缺字，但真实渲染中文正常 ——
    ///    TextCore 在 Dynamic 模式下会走 OS 字体回退。所以不需要自己拼 fallback 链。
    /// </summary>
    internal static class UiToolkitHost
    {
        private const string LogPrefix = "[UITK] ";
        private const float SortingOrder = 30001f;

        private static GameObject rootObject;
        private static PanelSettings panelSettings;
        private static UIDocument document;
        private static VisualElement windowLayer;
        private static bool failed;
        private static string lastError;

        /// <summary>
        /// 手动滚轮的临时闸门。滚轮是我们每帧读 `Input.mouseScrollDelta` 自己推的，
        /// **UITK 的透明遮罩挡不住它** —— 下拉弹层打开时不加这道闸，
        /// 滚轮会穿透弹层继续滚下面的参数栏。
        /// </summary>
        private static int manualWheelBlockers;

        internal static void PushManualWheelBlock()
        {
            manualWheelBlockers++;
        }

        internal static void PopManualWheelBlock()
        {
            if (manualWheelBlockers > 0)
            {
                manualWheelBlockers--;
            }
        }

        internal static bool IsReady
        {
            get { return document != null && document.rootVisualElement != null; }
        }

        /// <summary>
        /// 探针总闸。跟工作台那个 `VerboseLog` 走 —— 用户关掉诊断时这里也不吵。
        ///
        /// 每次读 `Main.Settings` 而不是缓存：设置窗口里当场改就该当场生效。
        /// </summary>
        internal static bool VerboseOn
        {
            get
            {
                return Main.Settings != null && Main.Settings.VerboseDiagnostics;
            }
        }

        internal static string LastError
        {
            get { return lastError; }
        }

        /// <summary>
        /// 确保宿主存在。失败返回 null，并把原因写进 `LastError`。
        ///
        /// 惰性创建：只有真的用到 UI Toolkit 的面板才付这份钱。
        /// </summary>
        internal static VisualElement EnsureWindowLayer()
        {
            if (windowLayer != null)
            {
                return windowLayer;
            }
            if (failed)
            {
                return null;
            }

            try
            {
                panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
                panelSettings.name = "AES.UITK.PanelSettings";
                panelSettings.hideFlags = HideFlags.HideAndDontSave;

                // 和 uGUI 的 Canvas 同一套设计尺寸，两边的字号能直接对照。
                panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
                panelSettings.referenceResolution = new Vector2Int(1920, 1080);
                panelSettings.screenMatchMode = PanelScreenMatchMode.Expand;
                panelSettings.sortingOrder = SortingOrder;

                rootObject = new GameObject("AES.UITK");
                UnityEngine.Object.DontDestroyOnLoad(rootObject);
                // **先关掉再接组件。** UIDocument 在 OnEnable 里就去拿
                // `panelSettings`，活着的对象上 AddComponent 会立刻跑 OnEnable，
                // 那时还没赋值 —— 面板根本不会建。
                rootObject.SetActive(false);
                document = rootObject.AddComponent<UIDocument>();
                document.panelSettings = panelSettings;
                rootObject.SetActive(true);

                VisualElement tree = document.rootVisualElement;
                if (tree == null)
                {
                    Fail("UIDocument 没建出根节点");
                    return null;
                }

                tree.style.flexGrow = 1f;
                // 根节点自己不吃点击，让下面各层决定。
                tree.pickingMode = PickingMode.Ignore;
                ApplyFont(tree);
                ApplyBaseStyles(tree);

                windowLayer = MakeLayer(tree, "WindowLayer");

                // **一次性诊断：文字清晰度到底受什么影响。**
                //
                // 「uGUI 清楚、UITK 糊」说明不是屏幕分辨率的问题（同一块像素）。
                // 剩下两个变量：面板缩放（scale≠1 时字形被拉伸）和字体采样点
                // （SDF 在远低于采样尺寸处渲染会发虚）。这条把两个数一起打出来。
                Log("[诊断] 屏幕=" + Screen.width + "x" + Screen.height
                    + " scaleMode=" + panelSettings.scaleMode
                    + " 参考分辨率=" + panelSettings.referenceResolution.x
                    + "x" + panelSettings.referenceResolution.y
                    + " panel.scale=" + panelSettings.scale.ToString("0.000")
                    + " 字体=" + (cachedFont != null ? cachedFont.name : "null")
                    + " 采样点=" + (cachedFont != null ? cachedFont.faceInfo.pointSize.ToString("0") : "-"));
                AttachWheelIntakeProbe(tree);
                Log("宿主就绪，sortingOrder=" + SortingOrder);
                return windowLayer;
            }
            catch (Exception exception)
            {
                Fail("建宿主失败：" + exception);
                return null;
            }
        }

        /// <summary>
        /// 整层显示 / 隐藏。
        ///
        /// **收起工作台时必须调这个。** UITK 根节点挂着 `DontDestroyOnLoad`，
        /// 和 uGUI 画布不是一条命：uGUI 那边 `uiRoot.SetActive(false)` 就没了，
        /// 这边不主动藏的话，参数栏会继续印在屏幕上（实测）。
        /// 隐藏整层而不是清空子节点 —— 重新打开时不用重建，选中项和滚动位置都还在。
        /// </summary>
        private static bool windowVisible = true;

        internal static void SetVisible(bool visible)
        {
            if (windowLayer == null)
            {
                return;
            }
            windowVisible = visible;
            windowLayer.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        /// 现在有没有一个 **UI Toolkit 的输入框**占着键盘焦点。
        ///
        /// **这条判据必须单独存在。** UI Toolkit 的焦点归它自己的
        /// `FocusController` 管，和 uGUI 的 `EventSystem.currentSelectedGameObject`
        /// 是两条完全不相干的线 —— 所以在 UITK 输入框里打字时，
        /// `EventSystem` 那边是**空的**，`EditorStudioOverlay.IsTextInputFocused()`
        /// 那句只认 `TMP_InputField` 的实现根本看不见它。
        ///
        /// 结果就是：退格、Delete 这类键被漏给了原生编辑器（原生那边的门
        /// `scnEditor.userIsEditingAnInputField` 同样只认 uGUI），
        /// 于是「在数字框里按退格清空」会顺手触发原生的删格 / 删装饰物。
        ///
        /// 取的是 `panel.focusController.focusedElement`（两个都是 public，
        /// 见反编译 `IPanel` / `FocusController`）。焦点实际落在输入框内部那个
        /// `TextElement` 上，所以要往上找一层 `TextField`。
        /// </summary>
        internal static bool HasFocusedTextField()
        {
            if (!windowVisible || windowLayer == null)
            {
                // 整层藏起来时焦点还挂在旧元素上（display:none 不会主动 blur），
                // 不挡住的话关掉工作台以后快捷键会一直被当成"正在打字"。
                return false;
            }
            IPanel panel = windowLayer.panel;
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
            if (focused == null)
            {
                return false;
            }
            if (focused is TextField)
            {
                return true;
            }
            return focused.GetFirstAncestorOfType<TextField>() != null;
        }

        /// <summary>
        /// 补上「默认主题」本该提供的那几条规则。
        ///
        /// **游戏没有打包 `ThemeStyleSheet`**，所以 UI Toolkit 的默认 USS 全是空的。
        /// 官方主题里那些看起来理所当然的东西 —— `ScrollView` 视口裁剪、
        /// 输入框背景与文字颜色、按钮圆角和内边距 —— 一条都不存在。
        /// 不管就表现为：面板内容溢出到屏幕外、输入框里的字是黑色的看不见。
        ///
        /// 这里按根节点一次性写死，所有 UI Toolkit 界面共用。
        /// </summary>
        private static void ApplyBaseStyles(VisualElement root)
        {
            // 根节点自己也要裁：绝对定位的子元素超出屏幕范围时不能画出去。
            root.style.overflow = Overflow.Hidden;
        }

        /// <summary>
        /// 给一个新建的 `TextField` 上默认主题缺的那几条样式。
        ///
        /// **必须逐个字段调**，不能在宿主建好时统一扫一遍 —— 宿主那时
        /// 一个 `TextField` 都还没有（界面是后面才建的）。
        ///
        /// 文字颜色要打在**真正装字的 `TextElement`** 上，
        /// 打在 `TextField` 或它的 `__input` 容器上都不生效 ——
        /// 这就是「输入文字但显示不出来」的原因。
        /// </summary>
        /// <summary>
        /// 统一的勾选框：18×18、4 圆角。
        ///
        /// **未勾选也必须有可见的边框。** 原来只给一块 `SurfaceWell` 深底，
        /// 在参数栏的深色面板上几乎看不见（用户原话「跟隐身一样」）。
        /// 现在未勾选 = 深底 + `FieldBorder` 描边；勾选 = 选中紫 + 亮边框 + 勾。
        /// 悬停时边框提亮成 `BorderFocus`，明确告诉用户这里能点。
        /// </summary>
        internal static VisualElement MakeCheckBox(bool on, bool enabled)
        {
            VisualElement box = new VisualElement();
            box.style.width = 18f;
            box.style.height = 18f;
            box.style.flexShrink = 0f;
            box.style.alignItems = Align.Center;
            box.style.justifyContent = Justify.Center;
            box.pickingMode = PickingMode.Position;
            float radius = 4f;
            box.style.borderTopLeftRadius = radius;
            box.style.borderTopRightRadius = radius;
            box.style.borderBottomLeftRadius = radius;
            box.style.borderBottomRightRadius = radius;
            box.style.borderLeftWidth = 1f;
            box.style.borderRightWidth = 1f;
            box.style.borderTopWidth = 1f;
            box.style.borderBottomWidth = 1f;

            Color idleBorder = on
                ? UiTheme.Current.BorderStrong : UiTheme.Current.FieldBorder;
            box.style.backgroundColor = on
                ? UiTheme.Current.SelectedHoverFill : UiTheme.Current.SurfaceWell;
            box.style.borderLeftColor = idleBorder;
            box.style.borderRightColor = idleBorder;
            box.style.borderTopColor = idleBorder;
            box.style.borderBottomColor = idleBorder;

            if (on)
            {
                Label tick = new Label("✓");
                tick.style.fontSize = 12f;
                tick.style.color = UiTheme.Current.TextPrimary;
                tick.style.unityTextAlign = TextAnchor.MiddleCenter;
                tick.pickingMode = PickingMode.Ignore;
                box.Add(tick);
            }

            if (!enabled)
            {
                box.style.opacity = 0.5f;
                return box;
            }

            Color hotBorder = UiTheme.Current.BorderFocus;
            box.RegisterCallback<MouseEnterEvent>(delegate
            {
                box.style.borderLeftColor = hotBorder;
                box.style.borderRightColor = hotBorder;
                box.style.borderTopColor = hotBorder;
                box.style.borderBottomColor = hotBorder;
            });
            box.RegisterCallback<MouseLeaveEvent>(delegate
            {
                box.style.borderLeftColor = idleBorder;
                box.style.borderRightColor = idleBorder;
                box.style.borderTopColor = idleBorder;
                box.style.borderBottomColor = idleBorder;
            });
            return box;
        }

        internal static void StyleTextField(TextField field)
        {
            if (field == null)
            {
                return;
            }
            // ── 输入框三件套：填充 / 描边 / 圆角 ──
            // 值全部取自 UiTheme，调用点不要再各写一遍（历史上因此漂出三种外观）。
            field.style.backgroundColor = UiTheme.Current.FieldFill;
            field.style.borderLeftWidth = 1f;
            field.style.borderRightWidth = 1f;
            field.style.borderTopWidth = 1f;
            field.style.borderBottomWidth = 1f;
            field.style.borderLeftColor = UiTheme.Current.FieldBorder;
            field.style.borderRightColor = UiTheme.Current.FieldBorder;
            field.style.borderTopColor = UiTheme.Current.FieldBorder;
            field.style.borderBottomColor = UiTheme.Current.FieldBorder;
            // 圆角按规矩：输入框属于「小件」，用 Sm（6）。
            float radius = UiRadius.Sm;
            field.style.borderTopLeftRadius = radius;
            field.style.borderTopRightRadius = radius;
            field.style.borderBottomLeftRadius = radius;
            field.style.borderBottomRightRadius = radius;

            field.style.height = 24f;
            field.style.fontSize = 13f;
            field.style.paddingLeft = 6f;
            field.style.paddingRight = 6f;

            // ── 文字垂直居中 ──
            //
            // 没有主题样式表时，输入层 `__input` 按**内容高度**贴在 TextField 顶部。
            // 24 高的框里，13 号字只占上面十几像素 —— 文字整体偏上，
            // 和旁边 `MiddleLeft` 的 Label（非编辑态的标签胶囊）对不齐。
            // 让输入层撑满高度并在垂直方向居中；单行输入框都适用。
            VisualElement input = field.Q(className: TextField.inputUssClassName);
            if (input != null)
            {
                // 明确写成纵向：`justifyContent` 只在主轴上生效，
                // 不写方向的话换一个默认值就变成「水平居中」了。
                input.style.flexDirection = FlexDirection.Column;
                input.style.flexGrow = 1f;
                input.style.justifyContent = Justify.Center;
                input.style.paddingTop = 0f;
                input.style.paddingBottom = 0f;
            }

            TextElement text = FieldTextElement(field);
            if (text != null)
            {
                text.style.fontSize = 13f;
                text.style.color = UiTheme.Current.TextPrimary;
            }

            // 占位文字的颜色。
            //
            // **没有直接的 API。** 实测（2026-11-28 读 UIElementsModule.dll）：
            // `ITextEdition` 只有 `placeholder` 这个字符串属性，没有对应的
            // 样式入口；占位和正文是同一个 `TextElement` 渲染的，
            // 颜色只能来自它自己的 `style.color`。
            //
            // 所以换一条可行的路：**按当前状态决定这一个颜色**。
            // 空值且没有焦点 = 界面正在显示占位 → 用占位色；
            // 其余情况 = 有内容或有光标 → 用正文色。
            // 三个事件（值变 / 获得焦点 / 失去焦点）都触发一次重算。
            RefreshFieldTextColor(field);

            field.RegisterCallback<ChangeEvent<string>>(delegate
            {
                RefreshFieldTextColor(field);
            });
            field.RegisterCallback<FocusInEvent>(delegate
            {
                RefreshFieldTextColor(field);
            });
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                RefreshFieldTextColor(field);
            });

            AttachCaretBlink(field, text);
        }

        /// <summary>
        /// 让输入光标闪起来。
        ///
        /// **UI Toolkit 的运行时版没有光标闪烁。** 反编译 `TextElement` 看过：
        /// `OnGenerateTextOver` 里只要 `revealCursor` 为真就画一条实心竖线，
        /// 而这个标志只在聚焦那一刻被置成 true，之后没人再动它 ——
        /// 整个 `UnityEngine.UIElementsModule.dll` 里搜不到任何 blink 标识符
        /// （`CaretBlink` 只以 Win32 `GetCaretBlinkTime` 的形式出现在
        /// `UnityPlayer.dll`，那是编辑器侧的东西）。
        /// 所以表现为「一根不动的竖线」，得自己按约 530 毫秒（Windows 默认）翻一次。
        ///
        /// 用 `ITextSelection.cursorColor` 的透明度翻，不碰布局也不重建元素。
        /// </summary>
        private const long CaretBlinkMs = 530;

        private static void AttachCaretBlink(TextField field, TextElement text)
        {
            if (field == null || text == null)
            {
                return;
            }
            ITextSelection selection = text as ITextSelection;
            if (selection == null)
            {
                return;
            }

            // `cursorColor` 在 Unity 里被标了 [Obsolete]（建议改用 USS 的
            // `--unity-cursor-color`），但 USS 自定义属性没有公开的写入 API，
            // 运行时只能走这个口子。
#pragma warning disable 618
            Color on = selection.cursorColor;
            bool visible = true;
            IVisualElementScheduledItem blink = null;

            // 每次翻转为「亮」都要重新计时：人刚敲字时看到的第一帧应该是光标在。
            Action restart = delegate
            {
                visible = true;
                selection.cursorColor = on;
                if (blink != null)
                {
                    blink.Pause();
                }
                blink = field.schedule.Execute(delegate (TimerState state)
                {
                    visible = !visible;
                    Color color = on;
                    if (!visible)
                    {
                        color.a = 0f;
                    }
                    selection.cursorColor = color;
                }).Every(CaretBlinkMs);
            };

            field.RegisterCallback<FocusInEvent>(delegate { restart(); });
            field.RegisterCallback<PointerDownEvent>(delegate { restart(); });
            field.RegisterCallback<KeyDownEvent>(delegate { restart(); });
            field.RegisterCallback<FocusOutEvent>(delegate
            {
                if (blink != null)
                {
                    blink.Pause();
                    blink = null;
                }
                selection.cursorColor = on;
            });
#pragma warning restore 618
        }

        /// <summary>
        /// 按「当前是不是在显示占位」来定输入框里那行字的颜色。
        ///
        /// 判据和 UITK 自己判断要不要画占位的那条一致
        /// （见反编译 `TextElement.showPlaceholderText`）：
        ///   有占位文案 && 内容为空 && 不满足「有焦点就藏」。
        /// 这里是简化版 —— 我们所有输入框都开了 hidePlaceholderOnFocus，
        /// 所以等价于「空值 && 没有焦点」。
        /// </summary>
        private static void RefreshFieldTextColor(TextField field)
        {
            if (field == null)
            {
                return;
            }
            TextElement text = FieldTextElement(field);
            if (text == null)
            {
                return;
            }
            bool showingPlaceholder = string.IsNullOrEmpty(field.value) && !IsFieldFocused(field);
            text.style.color = showingPlaceholder
                ? UiTheme.Current.FieldPlaceholder
                : UiTheme.Current.TextPrimary;
        }

        /// <summary>
        /// 这个输入框现在是不是拿着键盘焦点。
        ///
        /// **`VisualElement.hasFocus` 在玩家包里不存在**（编译期实测：
        /// CS1061）。能用的只有 `panel.focusController.focusedElement` +
        /// 往上找祖先 —— 焦点实际落在输入框内层的 `TextElement` 上，
        /// 和 `HasFocusedTextField` 是同一条判据。
        /// </summary>
        private static bool IsFieldFocused(TextField field)
        {
            IPanel panel = field.panel;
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
            if (focused == null)
            {
                return false;
            }
            return focused == field
                || focused.GetFirstAncestorOfType<TextField>() == field;
        }

        /// <summary>
        /// 输入框里那个真正写字的 `<TextElement>`。
        ///
        /// 结构是 `TextField` → `visualInput(.__input)` → `TextElement`。
        /// 直接 `Q<TextElement>()` 会先命中标签（`labelElement` 也是 TextElement），
        /// 所以必须先定位到 `__input` 那一层再往下找。
        /// </summary>
        internal static TextElement FieldTextElement(TextField field)
        {
            if (field == null)
            {
                return null;
            }
            VisualElement input = field.Q(className: TextField.inputUssClassName);
            return input == null ? null : input.Q<TextElement>();
        }

        /// <summary>
        /// 让一个 `ScrollView` 真的裁剪视口。
        ///
        /// 有主题时这是默认样式，没主题时视口是 `overflow: visible` ——
        /// 内容会直接画到面板外面去（实测就是「参数栏全突出来了」）。
        /// </summary>
        /// <summary>
        /// 给一个滚动区接上**手动滚轮**。
        ///
        /// **别指望 `WheelEvent`。** 2026-11-19 取证：滚轮事件根本进不了
        /// UI Toolkit 这一层 —— 挂在 `windowLayer` 上的入层探针一次都没触发过。
        /// 输入链在 `EventSystem` 那边就断了（`SetBlocksNativeInput` 关掉
        /// `GraphicRaycaster` 之后，`StandaloneInputModule` 拿不到射线结果，
        /// `scrollDelta` 就没往下发）。
        ///
        /// 所以统一改成每帧读 `Input.mouseScrollDelta`。判据是「指针在视口里」，
        /// 坐标系用 `RuntimePanelUtils.ScreenToPanel` 转一次 ——
        /// `Input.mousePosition` 是屏幕像素（左下原点），`worldBound` 是
        /// panel 坐标（左上原点），直接比会整体偏掉。
        ///
        /// 返回一个「每帧调一次」的委托；调用方把它接到自己的 `Tick` 里。
        /// 传 null 表示这个滚动区不需要手动滚（比如外层已经有）。
        /// </summary>
        internal static Action MakeManualWheel(ScrollView scroll, float step)
        {
            return MakeManualWheel(scroll, step, false);
        }

        /// <summary>
        /// 同上，`bypassBlock = true` 时**不受弹层闸门影响**。
        ///
        /// 弹层自己的列表就靠它：弹层打开时背景滚动区被闸住，
        /// 但弹层里的长列表（缓速几十项）还得能用滚轮滚。
        /// </summary>
        internal static Action MakeManualWheel(ScrollView scroll, float step, bool bypassBlock)
        {
            if (scroll == null)
            {
                return null;
            }

            return delegate
            {
                // 弹层打开时统一停掉背景滚动区（见 `PushManualWheelBlock`）。
                if (!bypassBlock && manualWheelBlockers > 0)
                {
                    return;
                }
                if (scroll.panel == null)
                {
                    return;
                }
                float delta = Input.mouseScrollDelta.y;
                if (Mathf.Abs(delta) < 0.01f)
                {
                    return;
                }

                VisualElement content = scroll.contentContainer;
                VisualElement viewport = scroll.contentViewport;
                if (content == null || viewport == null)
                {
                    return;
                }

                Vector2 pointer;
                try
                {
                    pointer = RuntimePanelUtils.ScreenToPanel(scroll.panel,
                        new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
                }
                catch (Exception)
                {
                    return;
                }
                if (!viewport.worldBound.Contains(pointer))
                {
                    return;
                }

                float scrollable = content.worldBound.height - viewport.worldBound.height;
                if (scrollable <= 1f)
                {
                    return;
                }

                // **滚动条上限先摆正。** `scrollOffset` 的 setter 会把值夹在
                // `[lowValue, highValue]` 之间；highValue 停在 0 的话，
                // 写进去的任何值都会被夹回 0 —— 表现就是「滚了但没动」。
                if (scroll.verticalScroller.highValue < scrollable - 0.5f)
                {
                    scroll.verticalScroller.lowValue = 0f;
                    scroll.verticalScroller.highValue = scrollable;
                }

                // Unity 的滚轮向下是负的；向下滚 = 内容往上走 = offset 增大。
                float target = Mathf.Clamp(
                    scroll.scrollOffset.y - delta * step, 0f, scrollable);
                if (!Mathf.Approximately(target, scroll.scrollOffset.y))
                {
                    scroll.scrollOffset = new Vector2(scroll.scrollOffset.x, target);
                }
            };
        }

        /// <summary>滚轮一格走多远。60 ≈ 默认 18 的 3 倍，和 uGUI 版 `scrollSensitivity = 40` 的手感对齐。</summary>
        internal const float ManualWheelStep = 60f;

        internal static void MakeClipping(ScrollView scroll)
        {
            if (scroll == null)
            {
                return;
            }
            scroll.style.overflow = Overflow.Hidden;
            VisualElement viewport = scroll.contentViewport;
            if (viewport != null)
            {
                viewport.style.overflow = Overflow.Hidden;
            }
            // **内容层也要关掉 flex 压缩。**
            //
            // flex 默认 `flexShrink = 1`：内容比视口高时会被**等比压扁**，
            // 而不是溢出。压得下就不需要有滚动条，`ScrollView` 于是认为
            // 「没得滚」—— 表现就是滚轮转了半天画面一动不动。
            // 左栏和参数栏当初都是各自手动补了这一句才好的（技能第 3 条），
            // 现在收进这里，以后新开的滚动区不用再各踩一遍。
            VisualElement content = scroll.contentContainer;
            if (content != null)
            {
                content.style.flexShrink = 0f;
                // **内容层宽度也要撑满视口。**
                //
                // 没有主题样式表时，内容层按**内容**定宽、不跟视口 ——
                // 每一行缩成一条长短不一的短块，看起来像给每项套了个卡片
                // （技能第 4 条，用户当初的原话是「每项像一张卡片」）。
                content.style.width = Length.Percent(100f);
            }
            // 滚动视图自己也要能让出高度：不给 `minHeight = 0`，
            // 它在纵向 flex 里会按内容撑高、把父容器顶开，滚轮就没目标可滚。
            scroll.style.minHeight = 0f;

            // ══ 滚轮必须显式给步长，否则在这台游戏里**滚一下崩一次** ══
            //
            // 2026-11-18 实测：滚轮往说明窗口里一转，日志里就是
            //   NullReferenceException at ScrollView.ReadSingleLineHeight()
            //     at ScrollView.OnScrollWheel()
            // —— 事件吞掉了，画面一动不动，看起来就是「滚不动」。
            //
            // 链条（反编译 ScrollView.OnScrollWheel 看出来的）：
            //   · 滚轮步长默认取 `m_SingleLineHeight`，它来自 USS 自定义属性
            //     `--unity-metrics-single_line-height`；
            //   · **游戏没打包 ThemeStyleSheet**，这条自定义属性根本不存在，
            //     于是走 `ReadSingleLineHeight()` 的兜底分支；
            //   · 兜底分支要拿 `m_AttachedRootVisualContainer`，而它在
            //     `OnAttachToPanel` 里才赋值 —— 我们的 `ScrollView` 是先建好、
            //     隔几帧才 `display: flex` 露出来的，那条路上它是 null，
            //     于是 `m_AttachedRootVisualContainer.UnregisterCallback(...)` 直接 NRE。
            //
            // **给 `mouseWheelScrollSize` 赋一次值就绕开了**：setter 会把
            // `m_MouseWheelScrollSizeIsInline` 置真，`OnScrollWheel` 里那句
            // `if (!m_MouseWheelScrollSizeIsInline) ReadSingleLineHeight();`
            // 就不再进。副作用是我们自己定义滚轮步长（默认 18 太黏）。
            //
            // 60 ≈ 默认的 3 倍，和 uGUI 版 `ScrollRect.scrollSensitivity = 40`
            // 的手感对上（UITK 的 delta 口径比 uGUI 大，按实测比例取）。
            scroll.mouseWheelScrollSize = 60f;
            AttachScrollProbe(scroll);
        }

        /// <summary>
        /// 一次性探针：把滚动区的高度和滚得动 / 滚不动的关系打出来。
        ///
        /// 判读方法（写在日志里，出问题时照着看）：
        ///   · `内容=视口` → 被 flex 压扁了，滚不动是应该的；
        ///   · `内容>视口` 且 `offset=0` 还滚不动 → 不是压缩问题，
        ///     要看 `ScrollView` 的滚轮有没有被上层元素吃掉。
        ///
        /// 延后一帧打：布局没算完之前 `worldBound` 全是 0，读到的是假数。
        /// </summary>
        private static void AttachScrollProbe(ScrollView scroll)
        {
            if (scroll == null || !VerboseOn)
            {
                return;
            }
            scroll.schedule.Execute(delegate (TimerState state)
            {
                VisualElement content = scroll.contentContainer;
                VisualElement viewport = scroll.contentViewport;
                if (content == null || viewport == null)
                {
                    return;
                }
                Log("[滚动探针] 名字=" + (scroll.name ?? "-")
                    + " 步长=" + scroll.mouseWheelScrollSize.ToString("0.0")
                    + " 视口h=" + viewport.worldBound.height.ToString("0.0")
                    + " 内容h=" + content.worldBound.height.ToString("0.0")
                    + " shrink=" + content.resolvedStyle.flexShrink.ToString("0.00")
                    + " offset=" + scroll.scrollOffset.y.ToString("0.0")
                    + " 模式=" + scroll.verticalScrollerVisibility);
            }).StartingIn(500);
        }

        /// <summary>
        /// 把字体挂上去。**这一步不做就等于没字体。**
        ///
        /// 走的是 EditorTweaks 那条路：系统字体 → `Font` 对象 → TextCore 资源 →
        /// `FontDefinition.FromSDFFont`。缺字由 TextCore 的 OS 回退补上。
        /// </summary>
        private static void ApplyFont(VisualElement tree)
        {
            UnityEngine.TextCore.Text.FontAsset asset = ResolveFont();
            if (asset == null)
            {
                LogError("拿不到任何字体，文字不会显示");
                return;
            }
            tree.style.unityFontDefinition = FontDefinition.FromSDFFont(asset);
            Log("字体已挂上：" + asset.name);
        }

        private static UnityEngine.TextCore.Text.FontAsset cachedFont;

        /// <summary>
        /// SDF 字体的**采样字号**。
        ///
        /// **为什么从 90 提到 160**：SDF 字形的清晰度取决于「采样点大小 / 实际渲染大小」
        /// 这个比值。采样点只有 90 时，一旦界面按 1.33 倍缩放（2560×1440 屏幕配
        /// 1920×1080 参考分辨率），字形实际要画到约 17px×1.33 ≈ 23px ——
        /// 已经逼近采样上限，边缘就会糊。
        ///
        /// 提到 160 之后同样的字号有近 7 倍余量，代价是图集更大、内存多一点。
        /// </summary>
        private const int FontSamplingPointSize = 160;
        /// <summary>SDF 边缘留白。采样点变大后按比例放宽，否则轮廓会被裁掉。</summary>
        private const int FontPadding = 12;
        /// <summary>字图集边长。2048 才能装下 160 号采样 + 中文字符集。</summary>
        private const int FontAtlasSize = 2048;

        private static UnityEngine.TextCore.Text.FontAsset ResolveFont()
        {
            if (cachedFont != null)
            {
                return cachedFont;
            }

            // A：系统字体。用户机器上第一顺位是微软雅黑，中文字形齐全。
            string[] families =
            {
                "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑",
                "PingFang SC", "Noto Sans CJK SC", "Source Han Sans SC", "SimHei"
            };
            for (int i = 0; i < families.Length; i++)
            {
                try
                {
                    Font osFont = Font.CreateDynamicFontFromOSFont(families[i], 90);
                    if (osFont == null)
                    {
                        continue;
                    }
                    var asset = UnityEngine.TextCore.Text.FontAsset.CreateFontAsset(
                        osFont, FontSamplingPointSize, FontPadding,
                        UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                        FontAtlasSize, FontAtlasSize,
                        UnityEngine.TextCore.Text.AtlasPopulationMode.Dynamic, true);
                    if (asset == null)
                    {
                        continue;
                    }
                    asset.name = "AES.UITK.OS_" + families[i];
                    asset.hideFlags = HideFlags.HideAndDontSave;
                    cachedFont = asset;
                    Log("字体来源：系统 " + families[i]);
                    return asset;
                }
                catch (Exception exception)
                {
                    Log("系统字体 " + families[i] + " 失败：" + exception.Message);
                }
            }

            // B：游戏自己加载过的 TMP 字体。那个 Font 对象一定能用。
            try
            {
                TMPro.TMP_FontAsset[] fonts =
                    Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>();
                for (int i = 0; i < fonts.Length && i < 40; i++)
                {
                    if (fonts[i] == null || fonts[i].sourceFontFile == null)
                    {
                        continue;
                    }
                    var asset = UnityEngine.TextCore.Text.FontAsset.CreateFontAsset(
                        fonts[i].sourceFontFile, FontSamplingPointSize, FontPadding,
                        UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                        FontAtlasSize, FontAtlasSize,
                        UnityEngine.TextCore.Text.AtlasPopulationMode.Dynamic, true);
                    if (asset == null)
                    {
                        continue;
                    }
                    // 只要拉丁字形能加进去就算可用 —— 中文交给 OS 回退。
                    string missing;
                    if (!asset.TryAddCharacters("UI", out missing))
                    {
                        continue;
                    }
                    asset.name = "AES.UITK.TMP_" + fonts[i].name;
                    asset.hideFlags = HideFlags.HideAndDontSave;
                    cachedFont = asset;
                    Log("字体来源：游戏 TMP " + fonts[i].name);
                    return asset;
                }
            }
            catch (Exception exception)
            {
                Log("游戏 TMP 字体路径失败：" + exception.Message);
            }

            return null;
        }

        /// <summary>
        /// **滚轮到没到 UI Toolkit 这一层** —— 前 10 次无条件取证。
        ///
        /// 2026-11-19 用它定了性：**一次都没触发** → 滚轮事件根本进不了 UITK，
        /// 原因在 `EventSystem` 那条链（`SetBlocksNativeInput` 关掉 `GraphicRaycaster`
        /// 之后 `StandaloneInputModule` 拿不到射线结果）。结论已经落成
        /// `MakeManualWheel`，这套滚轮改走 `Input.mouseScrollDelta`。
        ///
        /// **探针留着不删**：以后有人再把「浮层开着」和「要滚」放到同一个界面上，
        /// 这条能立刻回答「事件到底进没进来」。平时不输出。
        /// </summary>
        private static void AttachWheelIntakeProbe(VisualElement tree)
        {
            if (tree == null)
            {
                return;
            }
            int[] seen = new int[1];
            tree.RegisterCallback<WheelEvent>(delegate (WheelEvent evt)
            {
                if (seen[0] >= 10)
                {
                    return;
                }
                seen[0]++;
                Log("[滚轮入层] 第" + seen[0] + "次 delta="
                    + evt.delta.x.ToString("0.00") + ","
                    + evt.delta.y.ToString("0.00")
                    + " 目标=" + (evt.target != null
                        ? ((VisualElement)evt.target).name ?? evt.target.GetType().Name
                        : "null"));
            }, TrickleDown.TrickleDown);
        }

        internal static VisualElement MakeLayer(VisualElement parent, string name)
        {
            VisualElement layer = new VisualElement { name = name };
            layer.style.position = Position.Absolute;
            layer.style.left = 0f;
            layer.style.right = 0f;
            layer.style.top = 0f;
            layer.style.bottom = 0f;
            // 层本身不吃点击，由层里的内容决定。
            layer.pickingMode = PickingMode.Ignore;
            parent.Add(layer);
            return layer;
        }

        /// <summary>
        /// 开 / 关「挡住底下 uGUI 的点击」。
        ///
        /// **UI Toolkit 和 uGUI 是两条独立的输入链**，两边的射线互不知情。
        /// 所以浮层开着时必须显式关掉 uGUI 的 `GraphicRaycaster`，
        /// 否则点在浮层空白处会穿透到下面的工作台按钮上。
        /// </summary>
        internal static void SetBlocksNativeInput(bool block)
        {
            SetBlocksNativeInput("default", block);
        }

        /// <summary>
        /// 带 owner 的版本。**浮层是可以叠的**（设置窗口里开调色盘、
        /// 菜单下拉开着再点版本号），用裸 bool 会互相踩：
        /// 后关的那个把前一个还开着的射线一起恢复，点穿就回来了。
        ///
        /// 所以按 owner 记账：只要有任何一个还开着，uGUI 射线就是关的。
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<string> blockingOwners
            = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);

        internal static void SetBlocksNativeInput(string owner, bool block)
        {
            if (string.IsNullOrEmpty(owner))
            {
                owner = "default";
            }
            if (block)
            {
                blockingOwners.Add(owner);
            }
            else
            {
                blockingOwners.Remove(owner);
            }

            EditorStudioOverlay overlay = Main.Overlay;
            if (overlay == null)
            {
                return;
            }
            overlay.SetNativeRaycastEnabled(blockingOwners.Count == 0);
        }

        /// <summary>宿主拆掉时把记账一起清 —— 否则下次开界面射线永远是关的。</summary>
        private static void ClearBlockingOwners()
        {
            blockingOwners.Clear();
            EditorStudioOverlay overlay = Main.Overlay;
            if (overlay != null)
            {
                overlay.SetNativeRaycastEnabled(true);
            }
        }

        internal static void Log(string message)
        {
            if (Main.Logger != null)
            {
                Main.Logger.Log(LogPrefix + message);
            }
        }

        internal static void LogError(string message)
        {
            lastError = message;
            if (Main.Logger != null)
            {
                Main.Logger.Error(LogPrefix + message);
            }
        }

        private static void Fail(string message)
        {
            failed = true;
            LogError(message);
        }

        /// <summary>整个拆掉。切场景 / 卸载时用。</summary>
        internal static void Shutdown()
        {
            if (rootObject != null)
            {
                UnityEngine.Object.Destroy(rootObject);
            }
            rootObject = null;
            document = null;
            windowLayer = null;
            if (panelSettings != null)
            {
                UnityEngine.Object.Destroy(panelSettings);
            }
            panelSettings = null;
            cachedFont = null;
            failed = false;
            lastError = null;

            // 各面板自己的静态引用也一起清。
            // 不清的话下次 `EnsureWindowLayer` 建出新宿主，它们还拿着旧层里的
            // 已销毁元素，而且 `root != null` / `layer != null` 的早退会让界面
            // 永远建不出来。
            UiToolkitInspector.Shutdown();
            UiToolkitSettingsWindow.Shutdown();
            UiToolkitHeader.Shutdown();
            UiToolkitParticleWindow.Shutdown();
            UiToolkitDialogs.Shutdown();
            ClearBlockingOwners();
        }
    }
}
