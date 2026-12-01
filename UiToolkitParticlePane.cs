using System;
using System.Collections.Generic;
using ADOFAI;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 粒子参数面板的 **UI Toolkit 版**：基本 / 形状 / 变换三页。
    ///
    /// 行名、顺序、单位、数据源**全部照搬** uGUI 版（`UiParticlePane`）：
    /// 数据不是事件属性，而是 `ParticleBinding` 包住的 `ParticleSystem` 各模块。
    /// 这里只换画法。
    ///
    /// ## 三条从 uGUI 版继承下来的规矩
    ///
    /// 1. **每改一个值都要 `RestartAll()`**：`binding.Restart()` 重跑一次
    ///    `Setup`，`MirrorToLive()` 再把结果抄回**活的**那个装饰物。
    ///    少了哪一步，用户都会看到「拖了滑块但画面上没变」。
    /// 2. **改完 `Version++`**，浮窗据此重建预览。
    /// 3. **只读闸走 `overlay.AllowEdit()`**，一处都不能漏。
    ///
    /// ## 模块是 struct
    ///
    /// `var m = system.main; m.startSize = …; system.main = m;`
    /// 这种「取-改-赋回」少写一步就什么都不变。全部集中在 `ParticleBinding`，
    /// 这里只调属性 —— 和 uGUI 版同一条纪律。
    /// </summary>
    internal sealed class UiToolkitParticlePane
{
        private const float TabHeight = 30f;
        private const float RowHeight = 32f;
        private const float LabelWidth = 118f;
        private const float FieldHeight = 24f;
        private const float PairGap = 4f;

        private static readonly string[] TabNames = { "基本", "形状", "变换" };

        private EditorStudioOverlay overlay;
        private ParticleBinding binding;
        private LevelEvent targetEvent;
        private VisualElement root;
        private VisualElement content;
        private readonly List<Label> tabLabels = new List<Label>();
        private readonly List<VisualElement> tabFills = new List<VisualElement>();
        private int page;

        /// <summary>参数改过几次。浮窗靠它决定要不要重建预览。</summary>
        internal int Version { get; private set; }

        internal bool IsBuilt { get { return root != null; } }

        /// <summary>
        /// 建。`decoration` 是**预览副本**，不是关卡里那个活对象 ——
        /// 绑活对象的话，拖时间轴触发 `Setup` 会把主预览的粒子一起打没。
        /// </summary>
        internal bool Build(VisualElement host, EditorStudioOverlay owner,
            scrParticleDecoration decoration, LevelEvent eventTarget)
        {
            if (root != null)
            {
                return true;
            }
            if (host == null)
            {
                return false;
            }

            try
            {
                overlay = owner;
                binding = new ParticleBinding(decoration);
                targetEvent = eventTarget;

                root = new VisualElement { name = "ParticlePane" };
                root.style.flexDirection = FlexDirection.Column;
                root.style.flexGrow = 1f;
                root.style.minHeight = 0f;
                host.Add(root);

                BuildTabs();
                BuildPage();
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建粒子参数面板失败：" + exception);
                Destroy();
                return false;
            }
        }

        private void BuildTabs()
        {
            VisualElement strip = new VisualElement { name = "Tabs" };
            strip.style.flexDirection = FlexDirection.Row;
            strip.style.height = TabHeight;
            strip.style.flexShrink = 0f;
            root.Add(strip);

            for (int i = 0; i < TabNames.Length; i++)
            {
                int index = i;
                VisualElement cell = new VisualElement { name = "Tab" + TabNames[i] };
                cell.style.flexGrow = 1f;
                cell.style.flexBasis = 0f;
                cell.style.height = TabHeight;
                cell.pickingMode = PickingMode.Position;
                cell.style.justifyContent = Justify.Center;
                strip.Add(cell);

                Label label = new Label(TabNames[i]);
                label.style.fontSize = 12f;
                label.style.unityTextAlign = TextAnchor.MiddleCenter;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.pickingMode = PickingMode.Ignore;
                label.style.color = i == page ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                cell.Add(label);
                tabLabels.Add(label);

            // 装饰清零：分隔线已移除。

                cell.RegisterCallback<MouseDownEvent>(delegate
                {
                    if (page == index)
                    {
                        return;
                    }
                    page = index;
                    RefreshTabs();
                    Rebuild();
                });
            }

            content = new VisualElement { name = "Content" };
            content.style.flexGrow = 1f;
            content.style.minHeight = 0f;
            content.style.paddingTop = 6f;
            content.style.paddingLeft = 6f;
            content.style.paddingRight = 8f;
            root.Add(content);
        }

        private void RefreshTabs()
        {
            for (int i = 0; i < tabLabels.Count; i++)
            {
                tabLabels[i].style.color = i == page
                    ? UiTheme.Current.TextPrimary : UiTheme.Current.TextMuted;
                tabFills[i].style.display = i == page ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        /// <summary>
        /// 重建当前页。**不销毁 root** —— 页签条留着，只换内容。
        ///
        /// 行数不多（一页最多十行上下），直接 `Clear` + 重建，不做指纹优化：
        /// 这在「改完一个值才重建一次」的频率下是安全的。
        /// </summary>
        private void Rebuild()
        {
            if (content == null)
            {
                return;
            }
            content.Clear();
            BuildPage();
        }

        // ── 页内容 ──────────────────────────────────────────────

        private void BuildPage()
        {
            if (!binding.Valid)
            {
                Label empty = new Label("这个事件还没有粒子对象");
                empty.style.fontSize = 12f;
                empty.style.color = UiTheme.Current.TextMuted;
                content.Add(empty);
                return;
            }
            switch (page)
            {
                case 0: BuildBasicPage(); break;
                case 1: BuildShapePage(); break;
                default: BuildTransformPage(); break;
            }
        }

        private void BuildBasicPage()
        {
            // **不要在这里取 `MainModule` 存局部变量。**
            //
            // `ParticleSystem.MainModule` 是 struct —— `var main = system.main;`
            // 拿到的是一份**副本**。闭包捕获它之后，读回来的永远是建行那一刻的值：
            // 写进去的新值下一帧又被旧副本刷回去，用户看到的就是「写不了，有回弹」。
            //
            // （uGUI 版每条都写 `binding.System.main.xxx`，每次重新取，所以没这个坑。）
            AddInt("最大粒子数",
                delegate { return binding.System.main.maxParticles; },
                delegate (int v) { ParticleSystem.MainModule m = binding.System.main; m.maxParticles = Mathf.Max(1, v); });
            AddFloat("模拟速度", "%",
                delegate { return binding.System.main.simulationSpeed * 100f; },
                delegate (float v) { ParticleSystem.MainModule m = binding.System.main; m.simulationSpeed = Mathf.Max(0.01f, v / 100f); });
            AddFloat("播放时长", "秒",
                delegate { return binding.System.main.duration; },
                delegate (float v) { ParticleSystem.MainModule m = binding.System.main; m.duration = Mathf.Max(0.1f, v); });
            AddToggle("循环",
                delegate { return binding.System.main.loop; },
                delegate (bool v) { ParticleSystem.MainModule m = binding.System.main; m.loop = v; });
            AddToggle("使用固定随机种子",
                delegate { return !binding.System.useAutoRandomSeed; },
                delegate (bool v) { binding.System.useAutoRandomSeed = !v; });
        }

        private void BuildShapePage()
        {
            AddImageRow("图片");
            AddPair("随机纹理平铺", string.Empty,
                delegate { return binding.TextureTiling; },
                delegate (Vector2 v) { binding.TextureTiling = v; });
            AddPair("开始旋转", "°",
                delegate { return Pair(binding.System.main.startRotation); },
                delegate (Vector2 v) { ParticleSystem.MainModule m = binding.System.main; m.startRotation = MakePair(v); });
            AddColor("颜色");
            AddPair("粒子持续时间", "秒",
                delegate { return Pair(binding.System.main.startLifetime); },
                delegate (Vector2 v) { ParticleSystem.MainModule m = binding.System.main; m.startLifetime = MakePair(v); });
            AddPair("粒子大小", "%",
                delegate
                {
                    Vector2 size = Pair(binding.System.main.startSize);
                    return new Vector2(size.x * 100f, size.y * 100f);
                },
                delegate (Vector2 v)
                {
                    ParticleSystem.MainModule m = binding.System.main;
                    m.startSize = MakePair(new Vector2(v.x / 100f, v.y / 100f));
                });
        }

        private void BuildTransformPage()
        {
            AddPair("随时间变速 X", "方块",
                delegate { return Pair(binding.System.velocityOverLifetime.x); },
                delegate (Vector2 v) { ParticleSystem.VelocityOverLifetimeModule m = binding.System.velocityOverLifetime; m.x = MakePair(v); });
            AddPair("随时间变速 Y", "方块",
                delegate { return Pair(binding.System.velocityOverLifetime.y); },
                delegate (Vector2 v) { ParticleSystem.VelocityOverLifetimeModule m = binding.System.velocityOverLifetime; m.y = MakePair(v); });
            AddPair("生命周期限速", "%",
                delegate { return Pair(binding.System.limitVelocityOverLifetime.limit); },
                delegate (Vector2 v) { ParticleSystem.LimitVelocityOverLifetimeModule m = binding.System.limitVelocityOverLifetime; m.limit = MakePair(v); });
            AddPair("随时间旋转", "°",
                delegate { return Pair(binding.System.rotationOverLifetime.z); },
                delegate (Vector2 v) { ParticleSystem.RotationOverLifetimeModule m = binding.System.rotationOverLifetime; m.z = MakePair(v); });
            AddToggle("随时间变色",
                delegate { return binding.ColorOverLifetimeEnabled; },
                delegate (bool v) { binding.ColorOverLifetimeEnabled = v; });
            AddToggle("随时间缩放",
                delegate { return binding.SizeOverLifetimeEnabled; },
                delegate (bool v) { binding.SizeOverLifetimeEnabled = v; });
            AddFloat("弧", "°",
                delegate { return binding.ArcDegrees; },
                delegate (float v) { binding.ArcDegrees = v; });
        }

        // ── 行工厂 ──────────────────────────────────────────────

        /// <summary>
        /// 一行的外壳：左边标签（固定宽），右边控件（撑满剩余）。
        /// 返回右侧容器，调用方往里塞控件。
        /// </summary>
        private VisualElement AddRow(string label)
        {
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.height = RowHeight;
            row.style.flexShrink = 0f;
            row.style.marginBottom = 2f;
            content.Add(row);

            Label caption = new Label(label);
            caption.style.width = LabelWidth;
            caption.style.flexShrink = 0f;
            caption.style.fontSize = 12f;
            caption.style.color = UiTheme.Current.TextSecondary;
            caption.style.whiteSpace = WhiteSpace.NoWrap;
            caption.pickingMode = PickingMode.Ignore;
            row.Add(caption);

            VisualElement slot = new VisualElement();
            slot.style.flexGrow = 1f;
            slot.style.flexDirection = FlexDirection.Row;
            slot.style.alignItems = Align.Center;
            slot.style.minWidth = 0f;
            row.Add(slot);

            return slot;
        }

        private void AddInt(string label, Func<int> read, Action<int> write)
        {
            VisualElement slot = AddRow(label);
            TextField field = MakeField(read().ToString(
                System.Globalization.CultureInfo.InvariantCulture));
            slot.Add(field);
            OnCommit(field, delegate (string text)
            {
                int parsed;
                if (!int.TryParse(text,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                CommitValue(delegate { write(parsed); });
            },
            delegate (string text)
            {
                int parsed;
                if (!int.TryParse(text,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                ApplySilent(delegate { write(parsed); });
            });
        }

        private void AddFloat(string label, string unit, Func<float> read, Action<float> write)
        {
            VisualElement slot = AddRow(label);
            TextField field = MakeField(EditorPropertyPanel.FormatFloat(read()));
            field.style.flexGrow = 1f;
            slot.Add(field);
            AddUnitBadge(slot, unit);
            OnCommit(field, delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                CommitValue(delegate { write(parsed); });
            },
            delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                ApplySilent(delegate { write(parsed); });
            });
        }

        private void AddPair(string label, string unit, Func<Vector2> read, Action<Vector2> write)
        {
            VisualElement slot = AddRow(label);
            Vector2 value = read();

            TextField low = MakeField(EditorPropertyPanel.FormatFloat(value.x));
            low.style.flexGrow = 1f;
            low.style.flexBasis = 0f;
            low.style.marginRight = 2f;
            slot.Add(low);

            Label dash = new Label("-");
            dash.style.width = 8f;
            dash.style.fontSize = 11f;
            dash.style.color = UiTheme.Current.TextMuted;
            dash.style.unityTextAlign = TextAnchor.MiddleCenter;
            dash.style.flexShrink = 0f;
            dash.pickingMode = PickingMode.Ignore;
            slot.Add(dash);

            TextField high = MakeField(EditorPropertyPanel.FormatFloat(value.y));
            high.style.flexGrow = 1f;
            high.style.flexBasis = 0f;
            high.style.marginLeft = 2f;
            slot.Add(high);

            AddUnitBadge(slot, unit);

            OnCommit(low, delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                Vector2 current = read();
                CommitValue(delegate { write(new Vector2(parsed, current.y)); });
            },
            delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                Vector2 current = read();
                ApplySilent(delegate { write(new Vector2(parsed, current.y)); });
            });
            OnCommit(high, delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                Vector2 current = read();
                CommitValue(delegate { write(new Vector2(current.x, parsed)); });
            },
            delegate (string text)
            {
                float parsed;
                if (!float.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
                {
                    return;
                }
                Vector2 current = read();
                ApplySilent(delegate { write(new Vector2(current.x, parsed)); });
            });
        }

        private void AddToggle(string label, Func<bool> read, Action<bool> write)
        {
            VisualElement slot = AddRow(label);
            bool value = read();

            VisualElement box = new VisualElement();
            box.style.width = 18f;
            box.style.height = 18f;
            box.style.backgroundColor = value
                ? UiTheme.Current.ActionPrimary : UiTheme.Current.SurfaceWell;
            box.pickingMode = PickingMode.Position;
            slot.Add(box);

            if (value)
            {
                Label check = new Label("✓");
                check.style.position = Position.Absolute;
                check.style.left = 0f;
                check.style.top = 0f;
                check.style.width = 18f;
                check.style.height = 18f;
                check.style.fontSize = 12f;
                check.style.color = UiTheme.Current.TextOnAccent;
                check.style.unityTextAlign = TextAnchor.MiddleCenter;
                check.pickingMode = PickingMode.Ignore;
                box.Add(check);
            }

            box.RegisterCallback<MouseDownEvent>(delegate
            {
                CommitValue(delegate { write(!value); });
                Rebuild();
            });
        }

        /// <summary>图片行：只读文件名 + 一颗「浏览」（走原生选图器）。</summary>
        private void AddImageRow(string label)
        {
            VisualElement slot = AddRow(label);

            string name = binding.TextureName;
            Label file = new Label(string.IsNullOrEmpty(name) ? "没有选中文件" : name);
            file.style.flexGrow = 1f;
            file.style.fontSize = 11f;
            file.style.color = UiTheme.Current.TextMuted;
            file.style.whiteSpace = WhiteSpace.NoWrap;
            file.style.overflow = Overflow.Hidden;
            file.pickingMode = PickingMode.Ignore;
            slot.Add(file);

            VisualElement browse = new VisualElement();
            browse.style.width = 48f;
            browse.style.height = FieldHeight;
            browse.style.flexShrink = 0f;
            browse.style.marginLeft = 6f;
            browse.style.backgroundColor = UiTheme.Current.SurfaceRaised;
            Round(browse, 4f);
            browse.pickingMode = PickingMode.Position;
            slot.Add(browse);

            Label browseLabel = new Label("浏览");
            browseLabel.style.fontSize = 12f;
            browseLabel.style.color = UiTheme.Current.TextPrimary;
            browseLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            browseLabel.style.whiteSpace = WhiteSpace.NoWrap;
            browseLabel.pickingMode = PickingMode.Ignore;
            browse.Add(browseLabel);

            browse.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null && !overlay.AllowEdit())
                {
                    return;
                }
                string picked = binding.PickImage();
                if (string.IsNullOrEmpty(picked))
                {
                    return;
                }
                // **必须写回事件数据。** 预览重建时会 `Setup(target)`，
                // 贴图是从事件里那个文件名重新取的 —— 只改材质，下次 Setup
                // 就被覆盖回去（用户看到的就是「选图没变化」）。
                CommitImage(picked);
                Version++;
                Rebuild();
            });
        }

        /// <summary>把选中的文件名写进事件的 File 型属性（预览靠它取图）。</summary>
        private void CommitImage(string filename)
        {
            if (targetEvent == null || targetEvent.info == null
                || targetEvent.info.propertiesInfo == null)
            {
                return;
            }
            foreach (KeyValuePair<string, ADOFAI.PropertyInfo> pair
                in targetEvent.info.propertiesInfo)
            {
                if (pair.Value == null || pair.Value.type != ADOFAI.PropertyType.File)
                {
                    continue;
                }
                if (!string.Equals(pair.Value.fileType.ToString(), "Image",
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                targetEvent[pair.Key] = filename;
            }
        }

        /// <summary>颜色行：HEX 输入框 + 一块可点的色块。</summary>
        private void AddColor(string label)
        {
            VisualElement slot = AddRow(label);

            Color value = binding.StartColor;
            TextField field = MakeField(EditorPropertyPanel.ColorToHex(value));
            field.style.flexGrow = 1f;
            slot.Add(field);

            VisualElement swatch = new VisualElement();
            swatch.style.width = FieldHeight;
            swatch.style.height = FieldHeight;
            swatch.style.flexShrink = 0f;
            swatch.style.marginLeft = 6f;
            swatch.style.backgroundColor = value;
            Round(swatch, 4f);
            swatch.pickingMode = PickingMode.Position;
            slot.Add(swatch);

            OnCommit(field, delegate (string text)
            {
                Color parsed;
                if (!EditorPropertyPanel.TryParseHex(text, out parsed))
                {
                    return;
                }
                CommitValue(delegate { binding.StartColor = parsed; });
                Rebuild();
            },
            delegate (string text)
            {
                Color parsed;
                if (!EditorPropertyPanel.TryParseHex(text, out parsed))
                {
                    return;
                }
                ApplySilent(delegate { binding.StartColor = parsed; });
            });

            // 点色块开调色盘 —— 和参数栏那里同一只 UITK 版（`UiToolkitColorPopup`）。
            swatch.RegisterCallback<MouseDownEvent>(delegate
            {
                if (overlay != null && !overlay.AllowEdit())
                {
                    return;
                }
                OpenColorPopup(swatch);
            });
        }

        private UiToolkitColorPopup colorPopup;

        /// <summary>
        /// 打开调色盘。**复用参数栏那只**（`UiToolkitColorPopup`）——
        /// uGUI 版的 `EditorColorPicker` 是 `MonoBehaviour`、自己建 uGUI 子节点，
        /// 挂不进 UI Toolkit 层。
        /// </summary>
        private void OpenColorPopup(VisualElement anchor)
        {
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
            float left = Mathf.Clamp(anchorRect.xMin - layerRect.xMin, 0f,
                Mathf.Max(0f, layerRect.width - UiToolkitColorPopup.BodyWidth));
            float spaceBelow = layerRect.yMax - anchorRect.yMax - 4f;
            float spaceAbove = anchorRect.yMin - layerRect.yMin - 4f;
            float top = spaceBelow >= UiToolkitColorPopup.BodyHeight || spaceBelow >= spaceAbove
                ? anchorRect.yMax - layerRect.yMin + 4f
                : anchorRect.yMin - layerRect.yMin - 4f - UiToolkitColorPopup.BodyHeight;

            colorPopup.Open(layer, left, top, binding.StartColor,
                delegate (Color preview)
                {
                    // 拖动途中只改颜色与预览，不重启粒子（每帧重启会闪）。
                    PreviewColor(preview);
                },
                delegate (Color picked)
                {
                    PreviewColor(picked);
                    Version++;
                },
                delegate
                {
                    Rebuild();
                });
        }

        /// <summary>调色盘预览：只改两边颜色值，不重启。</summary>
        private void PreviewColor(Color color)
        {
            if (overlay != null && !overlay.AllowEdit())
            {
                return;
            }
            binding.StartColor = color;
            if (targetEvent == null)
            {
                return;
            }
            scrParticleDecoration live =
                scrDecorationManager.GetDecoration(targetEvent) as scrParticleDecoration;
            if (live == null || live.particleSystem == null)
            {
                return;
            }
            ParticleSystem.MainModule main = live.particleSystem.main;
            main.startColor = new ParticleSystem.MinMaxGradient(color);
            ParticleSystemRenderer renderer =
                live.particleSystem.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && renderer.material != null)
            {
                if (renderer.material.HasProperty("_Color"))
                {
                    renderer.material.SetColor("_Color", color);
                }
                if (renderer.material.HasProperty("_TintColor"))
                {
                    renderer.material.SetColor("_TintColor", color);
                }
            }
        }

        // ── 小工具 ──────────────────────────────────────────────

        /// <summary>
        /// 改一个值的**唯一入口**：只读闸 → 写 → 重启粒子 → 镜像回活对象 → 版本号＋1。
        ///
        /// 抽出来的理由：uGUI 版这五步在六处行工厂里各写了一遍，
        /// 少一处就是「这一项改了没反应」，而且很难一眼看出来。
        /// </summary>
        /// <summary>
        /// **静默写入**：解析成功就立刻把值写进 binding，但不重启粒子、不加版本。
        ///
        /// 为什么需要它：现在的提交通道是 `FocusOut` / 回车，而**关窗时
        /// 文本框不一定发 `FocusOut`**（元素被销毁，UITK 不保证补发）。
        /// 于是「改完直接点 ×」这条路，值根本没进 binding —— 关窗写回时
        /// 读到的是旧值，再打开当然还是旧的。
        ///
        /// 改成边打字边写：值一定已经落到 binding 上，关窗就不会丢。
        /// 重启（`RestartAll`）和版本号仍留给 `CommitValue`，避免每敲一个字
        /// 就重跑一次粒子 `Setup`。
        /// </summary>
        private void ApplySilent(Action write)
        {
            if (overlay != null && !overlay.AllowEdit())
            {
                return;
            }
            write();
            // **边打字也要落盘。** 不落的话，用户改完最后一个字直接点 ×，
            // 值只在 binding 上、没进事件；而关窗那条路我们已经改成不写回了
            // （见 `CommitValue` 的说明）—— 那就会丢。
            //
            // 代价是每敲一个字符写一次事件。`ParticlePersistence.Commit` 内部
            // 有「值没变就不写」守卫，所以同一个值重复提交不会产生撤销记录。
            PersistNow();
        }

        /// <summary>
        /// 改一个值的**唯一入口**。
        ///
        /// **改完立刻落盘，不再攒到关窗。**
        ///
        /// 原来只在浮窗 `Close()` 里 `ParticlePersistence.Apply` 一次。
        /// 而关闭有**五种出口**：点 ×、Esc、换事件、`Shutdown`、场景重载 ——
        /// 任何一种漏掉都会丢值，而且丢得不规律（这就是「有时存得住有时存不住」）。
        ///
        /// 改成这里写一次事件：路径只有一条，且**每次改都即时生效**，
        /// 撤销历史也按用户的实际操作记（改三次就是三步）——
        /// 比原来「关窗时一次性写十来个键」更符合直觉。
        /// </summary>
        private void CommitValue(Action write)
        {
            if (overlay != null && !overlay.AllowEdit())
            {
                return;
            }
            write();
            RestartAll();
            Version++;
            PersistNow();
        }

        /// <summary>
        /// 立刻把 `binding` 上的当前值写回事件。
        ///
        /// 只写**这一个事件**；批量模式在这里不参与（粒子面板只服务单个事件，
        /// 它绑定的是一个具体的 `scrParticleDecoration`）。
        /// </summary>
        private void PersistNow()
        {
            if (!binding.Valid || targetEvent == null)
            {
                return;
            }
            try
            {
                ParticlePersistence.Apply(overlay, targetEvent, binding.System);
            }
            catch (Exception exception)
            {
                Main.Logger.Error("[粒子参数] 即时写回失败：" + exception);
            }
        }

        /// <summary>探针已打几条（上限 20，避免每次改都刷日志）。</summary>
        private int probeCount;

        private void RestartAll()
        {
            binding.Restart();
            MirrorToLive();
        }

        /// <summary>
        /// 把预览副本上的设置抄回**活的**装饰物。
        ///
        /// 面板改的是预览副本（`binding` 绑的那个），而画面上显示的是关卡里
        /// 那个活对象 —— 不抄回去，用户看到的就是「拖了但画面没变」。
        /// </summary>
        private void MirrorToLive()
        {
            if (targetEvent == null || !binding.Valid)
            {
                return;
            }
            scrParticleDecoration live =
                scrDecorationManager.GetDecoration(targetEvent) as scrParticleDecoration;
            if (live == null || live.particleSystem == null)
            {
                return;
            }
            ParticleSystem from = binding.System;
            ParticleSystem to = live.particleSystem;
            if (from == null || to == null || ReferenceEquals(from, to))
            {
                return;
            }

            ParticleSystem.MainModule fm = from.main;
            ParticleSystem.MainModule tm = to.main;
            tm.startColor = fm.startColor;
            tm.startSize = fm.startSize;
            tm.startLifetime = fm.startLifetime;
            tm.startRotation = fm.startRotation;
            tm.startSpeed = fm.startSpeed;

            ParticleSystem.EmissionModule fe = from.emission;
            ParticleSystem.EmissionModule te = to.emission;
            te.rateOverTime = fe.rateOverTime;

            ParticleSystemRenderer fromRenderer = from.GetComponent<ParticleSystemRenderer>();
            ParticleSystemRenderer toRenderer = to.GetComponent<ParticleSystemRenderer>();
            if (fromRenderer != null && toRenderer != null
                && toRenderer.material != null && fromRenderer.sharedMaterial != null)
            {
                Material material = toRenderer.material;
                material.mainTexture = fromRenderer.sharedMaterial.mainTexture;
                material.mainTextureScale = fromRenderer.sharedMaterial.mainTextureScale;
            }
        }


        /// <summary>
        /// 给输入框挂提交。**两条都挂**：
        ///   · `FocusOut` —— 用户点别处 / 按回车后离开；
        ///   · `KeyDown(Return)` —— 用户按回车但焦点没离开（比如点了别的地方又点回来）。
        ///
        /// 只挂 `FocusOut` 会漏掉一种情况：**UITK 的 TextField 在从未获得焦点时
        /// 不会发 `FocusOut`** —— 用户直接改字、直接点面板别处，一次都不触发，
        /// 表现就是「写不了」。
        /// </summary>
        private static void OnCommit(TextField field, Action<string> commit)
        {
            OnCommit(field, commit, null);
        }

        /// <summary>
        /// `silent` 每敲一次都会跑（只写值、不重启），`commit` 在失焦 / 回车时跑
        /// （写值 + 重启 + 版本号）。两条都要有：
        ///   · 只有 `commit` → **关窗前最后一次编辑会丢**（`FocusOut` 不保证发）；
        ///   · 只有 `silent` → 粒子永远不重跑，画面不更新。
        /// </summary>
        private static void OnCommit(TextField field, Action<string> commit,
            Action<string> silent)
        {
            if (silent != null)
            {
                field.RegisterCallback<ChangeEvent<string>>(delegate (ChangeEvent<string> evt)
                {
                    silent(evt.newValue);
                });
            }
            field.RegisterCallback<FocusOutEvent>(delegate { commit(field.value); });
            field.RegisterCallback<KeyDownEvent>(delegate (KeyDownEvent evt)
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    evt.StopPropagation();
                    commit(field.value);
                }
            });
        }
        /// <summary>一个数字输入框。样式走 `UiToolkitHost.StyleTextField`（主题缺省时它是空的）。</summary>
        private TextField MakeField(string value)
        {
            TextField field = new TextField();
            UiToolkitHost.StyleTextField(field);
            field.value = value;
            field.style.height = FieldHeight;
            field.style.flexShrink = 1f;
            // 16 字符上限和 uGUI 版一致 —— 粒子那些数字用不到更长。
            field.maxLength = 16;
            return field;
        }

        /// <summary>单位小字（% / 秒 / °）。**不给它排版空间就不要加** —— 空单位会被塞一颗空格。</summary>
        private void AddUnitBadge(VisualElement slot, string unit)
        {
            if (string.IsNullOrEmpty(unit))
            {
                return;
            }
            Label badge = new Label(unit);
            badge.style.width = 26f;
            badge.style.flexShrink = 0f;
            badge.style.marginLeft = 4f;
            badge.style.fontSize = 11f;
            badge.style.color = UiTheme.Current.TextMuted;
            badge.style.unityTextAlign = TextAnchor.MiddleLeft;
            badge.style.whiteSpace = WhiteSpace.NoWrap;
            badge.pickingMode = PickingMode.Ignore;
            slot.Add(badge);
        }

        // ── MinMaxCurve ↔ Vector2 ──────────────────────────────
        //
        // 大量字段是「最小 - 最大」两个值，用 `MinMaxCurve` 的
        // `constantMin / constantMax`（模式 TwoConstants）读写。
        // **这套转换和 uGUI 版逐字一致** —— 换实现不改语义。

        private static Vector2 Pair(ParticleSystem.MinMaxCurve curve)
        {
            return new Vector2(curve.constantMin, curve.constantMax);
        }

        private static ParticleSystem.MinMaxCurve MakePair(Vector2 value)
        {
            return new ParticleSystem.MinMaxCurve(value.x, value.y);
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
        /// 关窗前把**所有还挂在界面上的值**再写一遍。
        ///
        /// 边打字边写（`ApplySilent`）已经覆盖了绝大多数情况，但还有一条窄路：
        /// 用户改完最后一个字，**`ChangeEvent` 和关窗发生在同一帧**，
        /// 或者输入框里的文本被 IME 暂存还没提交。
        ///
        /// 这里不再读界面文本（那时元素可能已经不可靠），而是直接
        /// **把 binding 上当前的值重新写一遍事件** —— 值本来就该以 binding 为准。
        /// 真正的落盘由浮窗的 `ParticlePersistence.Apply` 完成，这里只是
        /// 保证 binding 已经是最新的。
        /// </summary>
        internal void FlushBeforeClose()
        {
            // binding 在边打字时就已经更新过，这里没有额外可做的；
            // 保留这个入口是为了将来加「暂存输入」时有个明确的落点。
        }

        internal void Destroy()
        {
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
            content = null;
            tabLabels.Clear();
            tabFills.Clear();
            binding = null;
            targetEvent = null;
        }
    }
}
