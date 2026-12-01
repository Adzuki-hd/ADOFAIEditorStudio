using System;
using System.Collections.Generic;
using ADOFAI;
using ADOFAIEditorStudio.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 粒子编辑器浮窗的 **UI Toolkit 版**。
    ///
    /// 左栏参数面板 + 右栏实时预览，和 uGUI 版（`UiParticleWindow`）同一个版式：
    /// 840×620、标题条 34、左栏 412。
    ///
    /// ## 预览这块换了实现
    ///
    /// uGUI 版用 `RawImage.texture = RenderTexture`；这里用
    /// **`Background.FromRenderTexture(rt)`**（反编译确认存在）。
    /// 这是这次迁移里唯一没实测过的 API —— 如果画面上下颠倒或颜色不对，
    /// 就是它，改动只会落在 `ApplyPreviewTexture` 这一个方法里。
    ///
    /// 相机 / RenderTexture / 装饰物副本仍然由 `ParticlePreviewHost` 管，
    /// 那一层不是 UI，原样保留。
    ///
    /// ## 关闭时必须写回
    ///
    /// 面板改的是**预览副本**，关窗前要把值 `ParticlePersistence.Apply` 到事件上
    /// 落盘 —— 少了这一步，用户调半天，一关窗全丢。
    /// </summary>
    internal sealed class UiToolkitParticleWindow
{
        // ── 版式：照抄 uGUI 版 ──────────────────────────────────
        private const float WindowWidth = 840f;
        private const float WindowHeight = 620f;
        private const float TitleHeight = 34f;
        private const float LeftWidth = 412f;
        private const float PreviewInset = 8f;

        private static UiToolkitParticleWindow instance;

        private EditorStudioOverlay overlay;
        private VisualElement layer;
        private VisualElement body;
        private VisualElement previewBox;
        private UiToolkitParticlePane pane;
        private LevelEvent target;
        private readonly ParticlePreviewHost previewHost = new ParticlePreviewHost();
        private int lastVersion;
        /// <summary>预览探针已打几条（上限 8）。</summary>
        private int previewProbeCount;
        private bool built;

        internal static bool IsOpen { get { return instance != null; } }

        /// <summary>
        /// 打开。**已经开着就先关掉再开** —— 面板在 Build 时绑定了具体装饰物，
        /// 换事件只能重建。
        /// </summary>
        internal static void Open(LevelEvent eventTarget)
        {
            if (eventTarget == null)
            {
                return;
            }
            if (instance != null)
            {
                instance.Close();
            }

            EditorStudioOverlay owner = Main.Overlay;
            if (owner == null)
            {
                return;
            }

            UiToolkitParticleWindow window = new UiToolkitParticleWindow();
            if (window.Build(owner, eventTarget))
            {
                instance = window;
            }
            else
            {
                window.Close();
            }
        }

        /// <summary>开着的话关掉，返回「关过」—— Esc 那条链的第一顺位。</summary>
        internal static bool CloseIfOpen()
        {
            if (instance == null)
            {
                return false;
            }
            instance.Close();
            return true;
        }

        /// <summary>由工作台每帧调一次：版本变了就重建预览。</summary>
        internal static void Tick()
        {
            if (instance != null)
            {
                instance.TickInstance();
            }
        }

        /// <summary>宿主被拆掉时清静态引用，否则下次拿到已销毁的元素。</summary>
        internal static void Shutdown()
        {
            if (instance != null)
            {
                instance.Close();
            }
            instance = null;
        }

        private bool Build(EditorStudioOverlay owner, LevelEvent eventTarget)
        {
            VisualElement host = UiToolkitHost.EnsureWindowLayer();
            if (host == null)
            {
                return false;
            }

            try
            {
                overlay = owner;
                target = eventTarget;

                layer = new VisualElement { name = "ParticleWindow" };
                layer.style.position = Position.Absolute;
                layer.style.left = 0f;
                layer.style.right = 0f;
                layer.style.top = 0f;
                layer.style.bottom = 0f;
                // 不吃点击：它是个能拖动的浮动窗，不做模态遮罩。
                layer.pickingMode = PickingMode.Ignore;
                host.Add(layer);

                body = new VisualElement { name = "Card" };
                body.style.position = Position.Absolute;
                // 位置和 uGUI 版一致：居中偏右下一点（那边是 pivot 居中的 380,40）。
                body.style.left = (1920f - WindowWidth) * 0.5f + 380f;
                body.style.top = (1080f - WindowHeight) * 0.5f - 40f;
                body.style.width = WindowWidth;
                body.style.height = WindowHeight;
                body.style.backgroundColor = new Color(0.043f, 0.043f, 0.043f, 1f);
                body.style.flexDirection = FlexDirection.Column;
                body.style.flexShrink = 0f;
                body.pickingMode = PickingMode.Position;
                layer.Add(body);

                BuildTitleBar();
                BuildContent();
                AttachDrag();

                built = true;
                UiToolkitHost.Log("粒子浮窗（UI Toolkit）已建");
                return true;
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("建粒子浮窗失败：" + exception);
                return false;
            }
        }

        /// <summary>标题条：整条可拖窗，右边一颗 ×。</summary>
        private void BuildTitleBar()
        {
            VisualElement bar = new VisualElement { name = "TitleBar" };
            bar.style.height = TitleHeight;
            bar.style.flexShrink = 0f;
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.paddingLeft = 12f;
            bar.style.paddingRight = 8f;
            bar.style.backgroundColor = new Color(1f, 1f, 1f, 0.04f);
            bar.pickingMode = PickingMode.Position;
            body.Add(bar);

            Label title = new Label("粒子编辑器");
            title.style.fontSize = 13f;
            title.style.color = UiTheme.Current.TextPrimary;
            title.style.flexGrow = 1f;
            title.style.whiteSpace = WhiteSpace.NoWrap;
            title.pickingMode = PickingMode.Ignore;
            bar.Add(title);

            Label close = new Label("×");
            close.style.fontSize = 16f;
            close.style.color = new Color(0.72f, 0.72f, 0.72f, 1f);
            close.style.width = 28f;
            close.style.height = 26f;
            close.style.unityTextAlign = TextAnchor.MiddleCenter;
            close.pickingMode = PickingMode.Position;
            close.RegisterCallback<MouseEnterEvent>(delegate
            {
                close.style.color = UiTheme.Current.TextPrimary;
            });
            close.RegisterCallback<MouseLeaveEvent>(delegate
            {
                close.style.color = new Color(0.72f, 0.72f, 0.72f, 1f);
            });
            close.RegisterCallback<MouseDownEvent>(delegate { Close(); });
            bar.Add(close);
        }

        /// <summary>左栏参数面板 + 右栏预览。</summary>
        private void BuildContent()
        {
            VisualElement row = new VisualElement { name = "Content" };
            row.style.flexDirection = FlexDirection.Row;
            // **不要只给 flexGrow。** 父容器（body）是 Column + 固定高，
            // row 用 flexGrow 拿到的宽度在某些情况下会算成 NaN，
            // 之后子元素的百分比/增长全变 NaN —— 预览框就是这么变成 NaN 的。
            // 浮窗宽是常量，直接写死最稳。
            row.style.width = WindowWidth;
            row.style.height = WindowHeight - TitleHeight;
            row.style.flexShrink = 0f;
            row.style.minHeight = 0f;
            row.style.paddingLeft = PreviewInset;
            row.style.paddingRight = PreviewInset;
            row.style.paddingBottom = PreviewInset;
            body.Add(row);

            // ── 左栏：参数面板 ────────────────────────────────
            VisualElement left = new VisualElement { name = "Left" };
            left.style.width = LeftWidth - PreviewInset * 2f;
            left.style.flexShrink = 0f;
            left.style.flexDirection = FlexDirection.Column;
            left.style.minHeight = 0f;
            row.Add(left);

            float previewWidth = WindowWidth - LeftWidth - PreviewInset * 2f;
            float previewHeight = WindowHeight - TitleHeight - PreviewInset * 2f;

            // 预览宿主先建：面板要绑它产出的那个副本。
            previewHost.Ensure(target, Mathf.RoundToInt(previewWidth),
                Mathf.RoundToInt(previewHeight));
            scrParticleDecoration decoration = previewHost.Decoration;

            pane = new UiToolkitParticlePane();
            if (!pane.Build(left, overlay, decoration, target))
            {
                UiToolkitHost.LogError("粒子参数面板没建起来");
            }
            lastVersion = pane.Version;

            // ── 右栏：预览 ────────────────────────────────────
            previewBox = new VisualElement { name = "Preview" };
            // **必须给确定的宽高，不能让 flex 算。**
            //
            // 探针实测：`flexGrow: 1` + 无 `flexBasis` + 内容只有一个背景图
            // （没有子元素）时，UITK 算出的宽度是 **NaN** ——
            // 没有尺寸的元素贴什么都是黑的。这不是原版的老 bug，
            // 是 UITK 版特有的（uGUI 那边 RawImage 有自己的 rect）。
            //
            // 浮窗尺寸是常量，预览区宽度直接算得出来：
            // 总宽 − 左栏 − 左右内缩 ×2。写死最稳，也不依赖对 flex 实现的理解。
            previewBox.style.width = WindowWidth - LeftWidth - PreviewInset * 2f;
            previewBox.style.height = previewHeight;
            previewBox.style.flexShrink = 0f;
            previewBox.style.marginLeft = PreviewInset;
            previewBox.pickingMode = PickingMode.Ignore;
            row.Add(previewBox);

            ApplyPreviewTexture();
        }

        // ── 预览：RT → Texture2D 镜像 ────────────────────────────
        //
        // **不再直接用 `Background.FromRenderTexture`。**
        //
        // 那个 API 我在反编译里确认它存在，但实测在这作游戏里贴上去是黑的 ——
        // 而 `Background.FromTexture2D` 是**这个项目里已经验证过**的路径
        // （左栏媒体缩略图、调色盘的色相条、SV 方块全在用它）。
        //
        // 所以这里改成：相机照旧渲进 RenderTexture（`ParticlePreviewHost`，
        // uGUI 版早就验证过它没问题），再用 `Graphics.CopyTexture` 把 RT
        // **GPU 侧原样拷进一张 Texture2D**，最后贴 Texture2D。
        //
        // 为什么不用 `ReadPixels`：那是 GPU→CPU 回读，每次要等一次同步，
        // 一分钟几十次会把帧率拖垮。`CopyTexture` 只在显存里搬，几乎免费。
        //
        // 只有 `CopyTexture` 不被支持时（格式/平台限制）才退到 `ReadPixels`，
        // 而且只退一次就记住，不会每帧都试。
        private Texture2D previewMirror;
        private RenderTexture previewSource;
        private bool copyTextureUnsupported;
        private float nextPreviewCopy;
        /// <summary>预览镜像的拷贝频率。30fps 足够 —— 粒子本身也不是每帧都在变。</summary>
        private const float PreviewCopyInterval = 1f / 30f;

        /// <summary>
        /// 建/换 RT 时调一次：准备好镜像纹理并贴上去。
        /// 之后的**内容更新**由 `CopyPreviewFrame` 每帧做。
        /// </summary>
        private void ApplyPreviewTexture()
        {
            if (previewBox == null)
            {
                return;
            }

            RenderTexture texture = previewHost.Texture;

            // **探针无条件打。** 原来放在 `texture == null` 的早退之后，
            // 结果是「RT 没建起来」这种情况一个字都不打 —— 恰恰是最需要日志的那种。
            if (previewProbeCount < 6 && Main.VerboseLog)
            {
                previewProbeCount++;
                UiToolkitHost.Log("[粒子预览] RT="
                    + (texture == null ? "null" : texture.width + "x" + texture.height)
                    + (texture != null ? " 已创建=" + texture.IsCreated() : string.Empty)
                    + " 装饰物=" + (previewHost.Decoration != null)
                    + " 预览框=" + previewBox.worldBound.ToString()
                    + " 镜像=" + (previewMirror == null ? "null"
                        : previewMirror.width + "x" + previewMirror.height));
            }

            if (texture == null)
            {
                previewBox.style.backgroundImage = StyleKeyword.None;
                previewBox.style.backgroundColor = UiTheme.Current.SurfaceWell;
                return;
            }

            EnsureMirror(texture);
            CopyPreviewFrame();

            previewBox.style.backgroundColor = Color.clear;
            previewBox.style.backgroundImage = Background.FromTexture2D(previewMirror);
            // `Contain`：RT 是方的（476×476），而预览区可能是任意长宽比。
            // 用 Stretch 会把粒子拉扁，用 Contain 才是「黑边留着、比例不变」。
            previewBox.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);

        }

        /// <summary>镜像纹理按 RT 尺寸建一次；尺寸变了才重建。</summary>
        private void EnsureMirror(RenderTexture texture)
        {
            if (previewMirror != null
                && previewMirror.width == texture.width
                && previewMirror.height == texture.height
                && ReferenceEquals(previewSource, texture))
            {
                return;
            }
            if (previewMirror != null)
            {
                UnityEngine.Object.Destroy(previewMirror);
                previewMirror = null;
            }
            // 格式跟 RT 对齐（ARGB32）—— `CopyTexture` 要求两边格式兼容，
            // 不一致会直接抛。linear=false 和游戏的颜色空间同一档。
            previewMirror = new Texture2D(texture.width, texture.height,
                TextureFormat.ARGB32, false, false)
            {
                name = "ADOFAIEditorStudio.ParticlePreviewMirror",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            previewSource = texture;
            copyTextureUnsupported = false;
        }

        /// <summary>
        /// 把当前帧的 RT 内容拷进镜像。节流到 30fps —— 粒子预览不需要 60，
        /// 而每帧 `CopyTexture` 也是一次多余的绘制调用。
        /// </summary>
        private bool CopyPreviewFrame()
        {
            if (previewMirror == null || previewSource == null)
            {
                return false;
            }
            float now = Time.unscaledTime;
            if (now < nextPreviewCopy)
            {
                return false;
            }
            nextPreviewCopy = now + PreviewCopyInterval;

            if (!copyTextureUnsupported)
            {
                try
                {
                    Graphics.CopyTexture(previewSource, previewMirror);
                    return true;
                }
                catch (Exception exception)
                {
                    // **只报一次**，之后改走回读路径，别每帧刷日志。
                    copyTextureUnsupported = true;
                    UiToolkitHost.LogError("[粒子预览] CopyTexture 不可用，改走 ReadPixels："
                        + exception.Message);
                }
            }

            // 退路：GPU→CPU 回读。慢，但一定能拿到内容。
            try
            {
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = previewSource;
                previewMirror.ReadPixels(
                    new Rect(0f, 0f, previewMirror.width, previewMirror.height), 0, 0);
                previewMirror.Apply(false, false);
                RenderTexture.active = previous;
                return true;
            }
            catch (Exception exception)
            {
                if (previewProbeCount < 8)
                {
                    previewProbeCount++;
                    UiToolkitHost.LogError("[粒子预览] 回读也失败：" + exception.Message);
                }
            }
            return false;
        }

        /// <summary>
        /// **一次性诊断**：RT 里到底有没有像素、拷贝到底成不成。
        ///
        /// 之前一直在猜「黑是因为贴图 API 不行」，但没验证过 RT 本身有没有内容。
        /// 这一条把问题切成两半：
        ///   · RT 全黑 → 相机/层级/装饰物的问题（和 UITK 无关）；
        ///   · RT 有内容但镜像黑 → 拷贝的问题；
        ///   · 镜像有内容但窗口黑 → 贴图/布局的问题。
        /// </summary>
        private void DiagnoseOnce()
        {
            if (diagnosed)
            {
                return;
            }

            // **必须等相机渲染过。** 相机在帧末渲染，同一帧 `ReadPixels`
            // 读到的是刚创建、还没画过的 RT —— 全是 0。
            // 之前那条「非黑=0」很可能只是测量得太早，不是真的黑。
            diagnoseWaitFrames++;
            if (diagnoseWaitFrames < 3)
            {
                return;
            }

            RenderTexture rt = previewHost.Texture;
            if (rt == null || !rt.IsCreated())
            {
                return;
            }
            diagnosed = true;

            try
            {
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = rt;
                Texture2D probe = new Texture2D(rt.width, rt.height, TextureFormat.ARGB32, false);
                probe.ReadPixels(new Rect(0f, 0f, rt.width, rt.height), 0, 0);
                probe.Apply(false, false);
                RenderTexture.active = previous;

                Color32[] pixels = probe.GetPixels32();
                int nonBlack = 0;
                int nonTransparent = 0;
                Color32 sample = default(Color32);
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 c = pixels[i];
                    if (c.r > 8 || c.g > 8 || c.b > 8)
                    {
                        nonBlack++;
                        if (nonTransparent == 0)
                        {
                            sample = c;
                        }
                    }
                    if (c.a > 8)
                    {
                        nonTransparent++;
                    }
                }
                UiToolkitHost.Log("[粒子预览诊断] RT=" + rt.width + "x" + rt.height
                    + " 总像素=" + pixels.Length
                    + " 非黑=" + nonBlack
                    + " 不透明=" + nonTransparent
                    + " 首个非黑样本=" + sample.r + "," + sample.g + "," + sample.b + "," + sample.a);

                UnityEngine.Object.Destroy(probe);
            }
            catch (Exception exception)
            {
                UiToolkitHost.LogError("[粒子预览诊断] 读 RT 失败：" + exception.Message);
            }
        }

        private bool diagnosed;
        /// <summary>诊断前等了几帧 —— 相机帧末才渲染，太早读到的是空 RT。</summary>
        private int diagnoseWaitFrames;

        /// <summary>每帧把 RT 的最新内容镜像过来，并让预览框重绘。</summary>
        private void TickPreview()
        {
            if (previewBox == null || previewMirror == null)
            {
                return;
            }
            if (CopyPreviewFrame())
            {
                // **只在真拷了才标脏。** UITK 的重绘是「有变化才重建」，
                // 背景纹理内容在显存里静默更新它感知不到 —— 但我们也不想
                // 每帧无条件标脏（那会让整块 UI 每帧重建网格）。
                previewBox.MarkDirtyRepaint();
            }
        }
        /// <summary>
        /// 标题条拖动整窗。
        ///
        /// UITK 里拖动的标准做法是「按下 `CapturePointer`，移动改 `style.left/top`，
        /// 松手 `ReleasePointer`」—— **必须抓指针**，否则指针一移出标题条就收不到
        /// `PointerMove`，拖着拖着就断线（调色盘那边踩过同一个坑）。
        /// </summary>
        private void AttachDrag()
        {
            VisualElement handle = body.Q<VisualElement>("TitleBar");
            if (handle == null)
            {
                return;
            }
            bool dragging = false;
            int pointerId = -1;
            Vector2 grabbed = Vector2.zero;

            handle.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                dragging = true;
                pointerId = evt.pointerId;
                handle.CapturePointer(evt.pointerId);
                grabbed = new Vector2(evt.position.x, evt.position.y);
                evt.StopPropagation();
            });

            handle.RegisterCallback<PointerMoveEvent>(delegate (PointerMoveEvent evt)
            {
                if (!dragging || evt.pointerId != pointerId)
                {
                    return;
                }
                // `evt.position` 是 panel 坐标（已按 PanelSettings 缩放），
                // `body.style.left/top` 也是 panel 坐标 —— 同一套，直接相减。
                float dx = evt.position.x - grabbed.x;
                float dy = evt.position.y - grabbed.y;
                body.style.left = body.resolvedStyle.left + dx;
                body.style.top = body.resolvedStyle.top + dy;
                grabbed = new Vector2(evt.position.x, evt.position.y);
                evt.StopPropagation();
            });

            EventCallback<PointerUpEvent> release = delegate (PointerUpEvent evt)
            {
                if (!dragging || evt.pointerId != pointerId)
                {
                    return;
                }
                dragging = false;
                if (handle.HasPointerCapture(evt.pointerId))
                {
                    handle.ReleasePointer(evt.pointerId);
                }
                pointerId = -1;
            };
            handle.RegisterCallback(release);
        }

        /// <summary>
        /// 每帧：参数版本变了就重建预览。
        ///
        /// 判据是 `pane.Version` —— 它只在真正写入成功后自增，
        /// 所以拖滑块、点下拉都能跟上，而把光标移进移出不会白重建
        /// （重建一次要重跑粒子 `Setup`，很贵）。
        /// </summary>
        private void TickInstance()
        {
            if (!built || pane == null || target == null)
            {
                return;
            }
            if (pane.Version != lastVersion)
            {
                lastVersion = pane.Version;
                previewHost.Rebuild(target);
                // **重建会换 RT 尺寸吗？** 不会（尺寸只跟浮窗大小有关），
                // 但 `Rebuild` 里 `Setup` 之后内容全变，镜像要立刻跟上。
                ApplyPreviewTexture();
            }

            DiagnoseOnce();

            // **每帧都要刷镜像。** 粒子在动，RT 每帧都在变；
            // 只在参数改动时才拷一次的话，预览会冻在第一帧。
            TickPreview();
        }

        /// <summary>
        /// 关窗。**先把面板改过的值写回事件（落盘）**，再收相机和贴图。
        ///
        /// 顺序反了的话，`previewHost.Release()` 之后 `Decoration` 就没了，
        /// 用户调半天一关窗全丢。
        /// </summary>
        /// <summary>写回取证已经打过几次（上限 2）。</summary>
        private int saveProbeCount;

        /// <summary>
        /// 写回取证：打三个东西。
        ///
        /// 1. 四个前提（目标 / 装饰物 / 粒子系统 / 写权限 / PropertyPanel）；
        /// 2. `ParticlePersistence` 会写的那几个键**在事件里存不存在**；
        /// 3. **事件的全部键名** —— 补映射要用它。
        ///
        /// 只打前两次，之后不再输出。
        /// </summary>
        private void ProbePersistence()
        {
            bool allowEdit = overlay != null && overlay.AllowEdit();
            bool hasPanel = overlay != null && overlay.PropertyPanel != null;
            UiToolkitHost.Log("[粒子写回] 取证 目标=" + (target != null)
                + " 装饰物=" + (previewHost.Decoration != null)
                + " 粒子系统=" + (previewHost.Decoration != null
                    && previewHost.Decoration.particleSystem != null)
                + " 可编辑=" + allowEdit
                + " 写入层=" + hasPanel);

            if (target == null || target.info == null
                || target.info.propertiesInfo == null)
            {
                UiToolkitHost.LogError("[粒子写回] 事件没有属性表");
                return;
            }

            // 映射表里的键，逐个看在不在这个事件上。
            string[] mapped =
            {
                "maxParticles", "simulationSpeed", "playDuration", "loop",
                "particleLifetime", "particleSize", "startRotation",
                "emissionRate", "arc", "color", "randomTextureTiling",
            };
            System.Text.StringBuilder present = new System.Text.StringBuilder();
            System.Text.StringBuilder absent = new System.Text.StringBuilder();
            for (int i = 0; i < mapped.Length; i++)
            {
                if (target.info.propertiesInfo.ContainsKey(mapped[i]))
                {
                    present.Append(mapped[i]).Append(' ');
                }
                else
                {
                    absent.Append(mapped[i]).Append(' ');
                }
            }
            UiToolkitHost.Log("[粒子写回] 映射键 存在=[" + present
                + "] 不存在=[" + absent + "]");

            // **全部键名。** 有了它才能把未映射的参数补进映射表。
            System.Text.StringBuilder all = new System.Text.StringBuilder();
            foreach (KeyValuePair<string, ADOFAI.PropertyInfo> pair in target.info.propertiesInfo)
            {
                all.Append(pair.Key).Append(' ');
            }
            UiToolkitHost.Log("[粒子写回] 全部键 " + all);
        }

        private void Close()
        {
            if (instance == this)
            {
                instance = null;
            }

            if (pane != null)
            {
                pane.FlushBeforeClose();
            }

            // **写回前先取证。**
            //
            // 用户报「改完关窗、再开还是旧值」——可能的三条断点：
            //   ① `AllowEdit()` 为假（只读模式），整段写回被拦；
            //   ② `PropertyPanel` 为 null，`Commit` 静默失败；
            //   ③ **这个键根本不在 `ParticlePersistence` 的映射表里**
            //      （变换页的「随时间变速 / 限速 / 旋转 / 变色 / 缩放」都不在）。
            // 这一条把三者一次分开，并且**顺便把事件的全部键打出来** ——
            // 有了键名才能把缺的映射补全。
            if (saveProbeCount < 2)
            {
                saveProbeCount++;
                ProbePersistence();
            }

            try
            {
                if (target != null && previewHost.Decoration != null
                    && previewHost.Decoration.particleSystem != null)
                {
                    // **兜底**：正常情况下改一次就已经写过了（见 `CommitValue`），
                    // 这里再写一遍只是防御 —— `Commit` 内部有「值没变就不写」守卫，
                    // 重复调用不会产生多余的撤销记录。
                    ParticlePersistence.Apply(overlay, target,
                        previewHost.Decoration.particleSystem);
                }
            }
            catch (Exception exception)
            {
                Main.Logger.Error("[粒子浮窗] 写回失败：" + exception);
            }

            previewHost.Release();

            if (previewMirror != null)
            {
                UnityEngine.Object.Destroy(previewMirror);
                previewMirror = null;
            }
            previewSource = null;
            nextPreviewCopy = 0f;

            if (pane != null)
            {
                pane.Destroy();
                pane = null;
            }
            if (layer != null && layer.parent != null)
            {
                layer.parent.Remove(layer);
            }
            layer = null;
            body = null;
            previewBox = null;
            target = null;
            built = false;
        }
    }
}