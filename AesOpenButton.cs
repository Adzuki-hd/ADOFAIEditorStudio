using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using ADOFAIEditorStudio.Ui;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 编辑器入口：原生编辑器激活时，停在原版播放键右侧（或上次拖到的位置）的一颗星球悬浮球。
    ///
    /// 默认球把模组目录里的项目 Logo（Logo.rgba，128×128 裸 RGBA）铺到球面，
    /// 再叠球面明暗、边缘透光和高光；偏好页选了自定义图片时，同样把图片中心裁成正方形铺到球面。
    /// 内置 Logo 缺失或图片损坏时仍有程序生成的紫色备用球，不会让入口消失。
    /// 星球外有两条倾斜星环（远侧被星球遮住、近侧压在球面前）、沿轨道运行的双卫星、
    /// 脉冲光晕和闪烁星点；除 Logo 图案本身的颜色外，装饰只用黑白灰：
    /// 夜间主题是银白亮环配深灰远侧，日间主题自动压成炭黑/石墨灰，保证浅底上也看得清。
    /// 装饰贴图只在安装时生成一次，动画逐帧只改 Transform 与颜色。
    ///
    /// 输入防穿透：本画布带 GraphicRaycaster，球体本身是 uGUI 射线目标；按下后还会打开一张
    /// 铺满屏幕的透明接收层，直到松手后的下一帧才关闭。原生 scnEditor.HandleMouseActions 用
    /// EventSystem.IsPointerOverGameObject() 判断是否操作场景，所以按住、拖动、松手全程都会
    /// 被识别为点在 UI 上，不再穿透去拖谱面或取消选中。
    ///
    /// 纹理只在安装或换图时重建，Update 里不分配托管内存。
    /// </summary>
    internal sealed class AesOpenButton : MonoBehaviour
    {
        private const float PlaySizeRatio = 0.66f;
        private const float MinDiameter = 46f;
        private const float MaxDiameter = 108f;
        private const float GapRatio = 0.09f;
        private const float FallbackDiameter = 76f;
        private const float OrbRadius = 0.94f;
        private const float DragThreshold = 6f;
        private const int BallTextureSize = 160;
        private const int ShadowTextureSize = 128;
        private const int LogoSize = 128;
        private const string LogoFile = "Logo.rgba";

        // 星球装饰的比例都以球径 D 为基准；星环纹理是 256²，内缘椭圆用归一化半径描述。
        private const int DecorTextureSize = 256;
        private const int SparkTextureSize = 64;
        private const int AuraTextureSize = 128;
        private const int MoteTextureSize = 48;
        private const float AuraSpan = 1.60f;
        // 星环轨道半轴，以球径 D 为单位；卫星沿同一条椭圆轨道运行。
        private const float OuterOrbitRadiusX = 0.7568f;
        private const float OuterOrbitRadiusY = 0.2838f;
        private const float InnerOrbitRadiusX = 0.7544f;
        private const float InnerOrbitRadiusY = 0.2668f;
        // 星环纹理画布边长（以 D 为单位）。画布必须比星环本体大一圈，
        // 外圈柔光才能在碰到纹理边界前自然衰减到零；环线粗细仍按世界尺寸计算，不受留白影响。
        private const float OuterRingSpan = 2.28f;
        private const float InnerRingSpan = 2.28f;
        private const float RingGlowTailSigmas = 6.8f;
        private const float OuterRingTiltDeg = -22f;
        private const float InnerRingTiltDeg = 31f;
        private const float OrbiterSize = 0.235f;

        private static readonly Color OrbTop = new Color(0.78f, 0.78f, 0.78f, 1f);
        private static readonly Color OrbMiddle = new Color(0.46f, 0.46f, 0.46f, 1f);
        private static readonly Color OrbBottom = new Color(0.17f, 0.17f, 0.17f, 1f);
        private static readonly Color OrbRimColor = new Color(0.92f, 0.92f, 0.92f, 1f);
        private static readonly Color OrbSpecColor = new Color(0.985f, 0.985f, 0.985f, 1f);
        private static readonly Color IdleTint = Color.white;
        // 悬停只允许往下压一点亮度：Unity 的顶点色会钳到 1，写大于 1 的“提亮”不会生效。
        private static readonly Color HoverTint = new Color(0.955f, 0.955f, 0.955f, 1f);
        private static readonly Color PressTint = new Color(0.82f, 0.82f, 0.82f, 1f);

        private static AesOpenButton active;

        private RectTransform root;
        private Image bodyImage;
        private Image shadowImage;

        // ── 星球装饰层 ─────────────────────────────────────────────
        // 层次从后到前：软投影、星云光晕、远侧星环/远侧卫星、星球本体、近侧星环/近侧卫星/星点。
        private RectTransform artRoot;
        private RectTransform backDecorRoot;
        private RectTransform frontDecorRoot;
        private Image auraImage;
        private Image outerBackImage;
        private Image outerFrontImage;
        private Image innerBackImage;
        private Image innerFrontImage;
        private Image[] orbiterBackImages = new Image[0];
        private Image[] orbiterFrontImages = new Image[0];
        private Sparkle[] sparkles = new Sparkle[0];
        private Mote[] motes = new Mote[0];
        private Texture2D[] decorTextures;
        private Sprite[] decorSprites;
        private Image[] decorImages = new Image[0];
        private bool decorsReady;
        private float artDiameter = -1f;
        private float artClock;
        private float artFeedbackScale = 1f;

        // 手指/鼠标当前是否停在球面上；只用于悬停高亮，不改变按下判定。
        private bool pointerInside;

        // 铺满屏幕的透明 uGUI 接收层，只在一次按下到松手后的下一帧之间启用。
        private Image dragShieldImage;
        private bool dragShieldActive;
        private int dragShieldReleaseFrame = -1;

        private Texture2D ballTexture;
        private Texture2D shadowTexture;
        private Sprite ballSprite;
        private Sprite shadowSprite;

        // 一次按下只有三种结局：未过阈值就松手（点击）、过阈值后拖动（松手保存位置）、
        // 被隐藏或失焦打断（不触发点击）。pressed 与 dragging 不能同时为 true。
        private bool pressed;
        private bool dragging;
        private Vector2 pointerDownPosition;
        private Vector2 dragGrabOffset;

        private bool hasPlayRect;
        private float nextPlayRectRefresh;
        private int lastScreenWidth = -1;
        private int lastScreenHeight = -1;
        private Rect cachedPlayRect;

        /// <summary>一颗四芒星：固定位置，靠明暗、大小与轻摆表现闪烁。</summary>
        private sealed class Sparkle
        {
            internal Image image;
            internal Vector2 position;
            internal float size;
            internal Color color;
            internal float phase;
            internal float speed;
            internal float restDegrees;
            internal float swayDegrees;
        }

        /// <summary>一粒星尘：很小的高斯光点，缓慢绕自己的位置画小圈并明暗呼吸。</summary>
        private sealed class Mote
        {
            internal Image image;
            internal Vector2 position;
            internal float size;
            internal Color color;
            internal float phase;
            internal float speed;
            internal float driftSpeed;
            internal float driftAmplitude;
        }

        internal static void Install(Transform parent)
        {
            if (parent == null)
            {
                return;
            }
            GameObject canvasObject = new GameObject("ADOFAIEditorStudio.FloatingBall",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(parent, false);
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // 工作台是 30000，UITK 层是 30001；入口球贴在 uGUI 最上面、设置窗口下面。
            canvas.sortingOrder = 32000;
            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;

            AesOpenButton button = canvasObject.AddComponent<AesOpenButton>();
            button.Build(canvasObject.transform);
        }

        /// <summary>偏好页改完球图后调用；只换贴图，不重建画布和输入状态。</summary>
        internal static void NotifySkinChanged()
        {
            if (active != null)
            {
                active.ReloadSkin();
            }
        }

        private void Build(Transform canvasTransform)
        {
            GameObject rootObject = new GameObject("FloatingBall", typeof(RectTransform));
            root = rootObject.GetComponent<RectTransform>();
            root.SetParent(canvasTransform, false);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.zero;
            root.pivot = new Vector2(0.5f, 0.5f);
            root.sizeDelta = new Vector2(FallbackDiameter, FallbackDiameter);
            root.anchoredPosition = new Vector2(330f, 26f);

            // 所有会动的视觉都放在 artRoot 下，整体呼吸/悬停缩放不会改变 root 的命中矩形。
            GameObject artObject = new GameObject("ArtRoot", typeof(RectTransform));
            artRoot = artObject.GetComponent<RectTransform>();
            artRoot.SetParent(root, false);
            artRoot.anchorMin = Vector2.zero;
            artRoot.anchorMax = Vector2.one;
            artRoot.pivot = new Vector2(0.5f, 0.5f);
            artRoot.offsetMin = Vector2.zero;
            artRoot.offsetMax = Vector2.zero;

            // 投影比球体大一圈，中心压得略低，球体像是浮在界面上而不是贴纸。
            GameObject shadowObject = new GameObject("Shadow", typeof(RectTransform), typeof(Image));
            RectTransform shadowRect = shadowObject.GetComponent<RectTransform>();
            shadowRect.SetParent(artRoot, false);
            shadowRect.anchorMin = new Vector2(-0.16f, -0.22f);
            shadowRect.anchorMax = new Vector2(1.16f, 1.10f);
            shadowRect.offsetMin = Vector2.zero;
            shadowRect.offsetMax = Vector2.zero;
            shadowImage = shadowObject.GetComponent<Image>();
            shadowImage.raycastTarget = false;
            shadowImage.color = new Color(0.03f, 0.03f, 0.03f, 0.56f);

            backDecorRoot = CreateStretchRect("BackOrbit", artRoot);

            // Logo、自定义图和备用球都烘进这一张贴图，不再另外叠一层纯色徽标。
            GameObject bodyObject = new GameObject("Body", typeof(RectTransform), typeof(Image));
            RectTransform bodyRect = bodyObject.GetComponent<RectTransform>();
            bodyRect.SetParent(artRoot, false);
            bodyRect.anchorMin = Vector2.zero;
            bodyRect.anchorMax = Vector2.one;
            bodyRect.offsetMin = Vector2.zero;
            bodyRect.offsetMax = Vector2.zero;
            bodyImage = bodyObject.GetComponent<Image>();
            // 必须是真正的 uGUI 射线目标：指针第一次按下时 EventSystem 就会把球认成 UI。
            bodyImage.raycastTarget = true;
            bodyImage.color = Color.white;

            frontDecorRoot = CreateStretchRect("FrontOrbit", artRoot);

            // 防穿透接收层与 root 同级、铺满画布；隐藏时它也不接管任何点击。
            GameObject shieldObject = new GameObject("DragInputShield", typeof(RectTransform), typeof(Image));
            RectTransform shieldRect = shieldObject.GetComponent<RectTransform>();
            shieldRect.SetParent(canvasTransform, false);
            shieldRect.anchorMin = Vector2.zero;
            shieldRect.anchorMax = Vector2.one;
            shieldRect.offsetMin = Vector2.zero;
            shieldRect.offsetMax = Vector2.zero;
            dragShieldImage = shieldObject.GetComponent<Image>();
            dragShieldImage.color = new Color(0f, 0f, 0f, 0f);
            dragShieldImage.raycastTarget = true;
            shieldObject.SetActive(false);

            active = this;
            TryBuildDecor();
            ReloadSkin();
            RefreshPlayRect(true);
            ApplyLayout();
            rootObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (active == this)
            {
                active = null;
            }
            // 只清兼容层的观察记录，探测器本身是只读的，不必反注册。
            ModUiGuard.ResetObservation();
            if (bodyImage != null) bodyImage.sprite = null;
            if (shadowImage != null) shadowImage.sprite = null;
            if (dragShieldImage != null)
            {
                dragShieldImage.gameObject.SetActive(false);
            }
            ReleaseGenerated();
        }

        private void ReleaseGenerated()
        {
            for (int i = 0; i < decorImages.Length; i++)
            {
                if (decorImages[i] != null) decorImages[i].sprite = null;
            }
            if (decorSprites != null)
            {
                for (int i = 0; i < decorSprites.Length; i++)
                {
                    if (decorSprites[i] != null) Destroy(decorSprites[i]);
                }
            }
            if (decorTextures != null)
            {
                for (int i = 0; i < decorTextures.Length; i++)
                {
                    if (decorTextures[i] != null) Destroy(decorTextures[i]);
                }
            }
            decorSprites = null;
            decorTextures = null;
            decorImages = new Image[0];
            decorsReady = false;
            if (ballSprite != null) Destroy(ballSprite);
            if (shadowSprite != null) Destroy(shadowSprite);
            if (ballTexture != null) Destroy(ballTexture);
            if (shadowTexture != null) Destroy(shadowTexture);
            ballSprite = null;
            shadowSprite = null;
            ballTexture = null;
            shadowTexture = null;
        }

        /// <summary>
        /// 解码 PNG/JPG。ImageConversion 是按 netstandard 2.1 编的，项目不能直接引用，
        /// 所以复用工作台缩略图那套反射调用；返回的纹理保持可读，供球面采样。
        /// </summary>
        internal static bool TryDecodeCustomTexture(string path, out Texture2D texture, out string error)
        {
            texture = null;
            error = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "未指定图片路径";
                return false;
            }
            if (!File.Exists(path))
            {
                error = "找不到图片文件";
                return false;
            }
            Texture2D decoded = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0)
                {
                    error = "图片文件是空的";
                    return false;
                }
                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                bool ok = false;
                try
                {
                    ok = EditorStudioOverlay.TryLoadTextureImage(decoded, bytes);
                }
                catch (Exception exception)
                {
                    error = "图片解码失败：" + exception.Message;
                }
                if (!ok)
                {
                    Destroy(decoded);
                    if (string.IsNullOrEmpty(error))
                    {
                        error = "无法识别图片格式，请使用 PNG / JPG / JPEG";
                    }
                    return false;
                }
                if (decoded.width < 8 || decoded.height < 8)
                {
                    Destroy(decoded);
                    error = "图片尺寸太小，至少需要 8×8 像素";
                    return false;
                }
                texture = decoded;
                return true;
            }
            catch (Exception exception)
            {
                if (decoded != null) Destroy(decoded);
                error = "读取图片失败：" + exception.Message;
                return false;
            }
        }

        internal static bool ValidateCustomImage(string path, out string error)
        {
            Texture2D texture;
            if (!TryDecodeCustomTexture(path, out texture, out error))
            {
                return false;
            }
            if (texture != null)
            {
                Destroy(texture);
            }
            error = null;
            return true;
        }

        /// <summary>
        /// 读模组自带 Logo。文件是 128×128 的裸 RGBA32，行序与 PNG 一样从上到下；
        /// Unity 的 SetPixels 从底行开始，所以这里倒一次行，保证鸟翼在上、AES 字样在下。
        /// 不走 LoadRawTextureData，避免把行序交给平台图形后端决定。
        /// </summary>
        private static bool TryLoadBuiltInLogo(out Texture2D texture, out string error)
        {
            texture = null;
            error = null;
            Texture2D loaded = null;
            try
            {
                string modPath = Main.Mod == null ? null : Main.Mod.Path;
                if (string.IsNullOrEmpty(modPath))
                {
                    error = "没有拿到模组目录";
                    return false;
                }
                string path = Path.Combine(modPath, LogoFile);
                if (!File.Exists(path))
                {
                    error = "找不到内置 Logo：" + path;
                    return false;
                }
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length != LogoSize * LogoSize * 4)
                {
                    error = "内置 Logo 大小不对：" + bytes.Length + "，应为 " + (LogoSize * LogoSize * 4);
                    return false;
                }
                Color[] pixels = new Color[LogoSize * LogoSize];
                for (int y = 0; y < LogoSize; y++)
                {
                    int sourceRow = (LogoSize - 1 - y) * LogoSize * 4;
                    int targetRow = y * LogoSize;
                    for (int x = 0; x < LogoSize; x++)
                    {
                        int i = sourceRow + x * 4;
                        pixels[targetRow + x] = new Color(
                            bytes[i] / 255f, bytes[i + 1] / 255f, bytes[i + 2] / 255f, bytes[i + 3] / 255f);
                    }
                }
                loaded = new Texture2D(LogoSize, LogoSize, TextureFormat.RGBA32, false);
                loaded.name = "AesBuiltInLogoRgba";
                loaded.wrapMode = TextureWrapMode.Clamp;
                loaded.filterMode = FilterMode.Bilinear;
                loaded.SetPixels(pixels);
                loaded.Apply(false, false);
                texture = loaded;
                return true;
            }
            catch (Exception exception)
            {
                if (loaded != null) Destroy(loaded);
                error = "读取内置 Logo 失败：" + exception.Message;
                return false;
            }
        }

        private void ReloadSkin()
        {
            if (bodyImage == null || shadowImage == null)
            {
                return;
            }
            string configured = Main.Settings == null ? null : Main.Settings.FloatingBallImagePath;
            Texture2D artwork = null;
            bool usingCustom = false;
            bool usingDefaultLogo = false;
            if (!string.IsNullOrEmpty(configured))
            {
                string error;
                if (TryDecodeCustomTexture(configured, out artwork, out error))
                {
                    usingCustom = true;
                }
                else
                {
                    Main.Logger.Log("[AES悬浮球] 自定义图片不可用，已回退默认 Logo：" + error);
                }
            }
            if (!usingCustom)
            {
                Texture2D logo;
                string logoError;
                if (TryLoadBuiltInLogo(out logo, out logoError))
                {
                    artwork = logo;
                    usingDefaultLogo = true;
                }
                else
                {
                    Main.Logger.Log("[AES悬浮球] 内置 Logo 不可用，改用备用紫色球：" + logoError);
                }
            }

            Texture2D newBall = null;
            Texture2D newShadow = null;
            Sprite newBallSprite = null;
            Sprite newShadowSprite = null;
            try
            {
                newBall = BuildBallTexture(artwork, usingDefaultLogo);
                newShadow = BuildShadowTexture();
                newBallSprite = Sprite.Create(newBall, new Rect(0f, 0f, newBall.width, newBall.height),
                    new Vector2(0.5f, 0.5f), 100f);
                newBallSprite.name = usingCustom ? "AesCustomBall" : (usingDefaultLogo ? "AesDefaultLogoBall" : "AesFallbackBall");
                newShadowSprite = Sprite.Create(newShadow, new Rect(0f, 0f, newShadow.width, newShadow.height),
                    new Vector2(0.5f, 0.5f), 100f);
                newShadowSprite.name = "AesBallShadow";
            }
            catch (Exception exception)
            {
                if (newBallSprite != null) Destroy(newBallSprite);
                if (newShadowSprite != null) Destroy(newShadowSprite);
                if (newBall != null) Destroy(newBall);
                if (newShadow != null) Destroy(newShadow);
                if (artwork != null) Destroy(artwork);
                Main.Logger.Log("[AES悬浮球] 生成球体贴图失败：" + exception.Message);
                return;
            }
            // 采样已经结束；内置 Logo 的临时源纹理不留在内存里。
            if (artwork != null) Destroy(artwork);

            Texture2D oldBall = ballTexture;
            Texture2D oldShadow = shadowTexture;
            Sprite oldBallSprite = ballSprite;
            Sprite oldShadowSprite = shadowSprite;

            ballTexture = newBall;
            shadowTexture = newShadow;
            ballSprite = newBallSprite;
            shadowSprite = newShadowSprite;
            bodyImage.sprite = ballSprite;
            shadowImage.sprite = shadowSprite;

            // 旧贴图可能还被本帧的绘制命令引用，Destroy 会延后到帧末释放。
            if (oldBallSprite != null) Destroy(oldBallSprite);
            if (oldShadowSprite != null) Destroy(oldShadowSprite);
            if (oldBall != null) Destroy(oldBall);
            if (oldShadow != null) Destroy(oldShadow);
            Main.Logger.Log(usingCustom ? "[AES悬浮球] 已应用自定义球图"
                : (usingDefaultLogo ? "[AES悬浮球] 使用默认 Logo" : "[AES悬浮球] 使用备用紫色球"));
        }

        /// <summary>
        /// 生成球体 RGBA。坐标以左下为原点，y 向上；先铺底色（或图片），
        /// 再用球面法线做漫反射、边缘透光与高光。整个过程是纯像素运算，不依赖着色器文件。
        /// isDefaultLogo 时图片本身就是成品 Logo：略提亮度、收掉一半紫色边光，
        /// 保留玻璃球的手感，又不让品牌色被染暗。自定义图和备用球沿用原来的光照。
        /// </summary>
        private static Texture2D BuildBallTexture(Texture2D artwork, bool isDefaultLogo)
        {
            const int size = BallTextureSize;
            Color[] pixels = new Color[size * size];
            float twoOverSize = 2f / size;
            float edge = 2.5f / size;
            // 光源在左上前方，归一化后的方向。
            const float lx = -0.42f;
            const float ly = 0.52f;
            const float lz = 0.74f;
            float artGain = isDefaultLogo ? 1.14f : 1f;
            float rimScale = isDefaultLogo ? 0.5f : 1f;
            float specScale = isDefaultLogo ? 0.8f : 1f;

            for (int y = 0; y < size; y++)
            {
                float ny0 = (y + 0.5f) * twoOverSize - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx0 = (x + 0.5f) * twoOverSize - 1f;
                    float radius = Mathf.Sqrt(nx0 * nx0 + ny0 * ny0);
                    int index = y * size + x;
                    if (radius > OrbRadius + edge)
                    {
                        pixels[index] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }
                    float cover = Mathf.Clamp01((OrbRadius - radius) / edge + 0.5f);
                    if (cover <= 0f)
                    {
                        pixels[index] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }

                    float nx = Mathf.Clamp(nx0 / OrbRadius, -1f, 1f);
                    float ny = Mathf.Clamp(ny0 / OrbRadius, -1f, 1f);
                    float height = Mathf.Clamp01((ny + 1f) * 0.5f);
                    float z = Mathf.Sqrt(Mathf.Max(0f, 1f - nx * nx - ny * ny));

                    Color color;
                    if (height < 0.5f)
                    {
                        color = Color.Lerp(OrbBottom, OrbMiddle, height * 2f);
                    }
                    else
                    {
                        color = Color.Lerp(OrbMiddle, OrbTop, (height - 0.5f) * 2f);
                    }

                    if (artwork != null)
                    {
                        // 球内坐标 [-1,1] 映回 [0,1]；非正方形图按短边中心裁切，不拉伸脸或字。
                        float u = radius <= 0.00001f ? 0.5f : nx0 / (2f * OrbRadius) + 0.5f;
                        float v = radius <= 0.00001f ? 0.5f : ny0 / (2f * OrbRadius) + 0.5f;
                        u = Mathf.Clamp01(u);
                        v = Mathf.Clamp01(v);
                        float aspect = (float)artwork.width / artwork.height;
                        if (aspect > 1f)
                        {
                            u = 0.5f + (u - 0.5f) / aspect;
                        }
                        else if (aspect < 1f)
                        {
                            v = 0.5f + (v - 0.5f) * aspect;
                        }
                        Color source = artwork.GetPixelBilinear(u, v);
                        float a = Mathf.Clamp01(source.a);
                        color.r = color.r * (1f - a) + source.r * a * artGain;
                        color.g = color.g * (1f - a) + source.g * a * artGain;
                        color.b = color.b * (1f - a) + source.b * a * artGain;
                    }

                    float diffuse = Mathf.Max(0f, nx * lx + ny * ly + z * lz);
                    float shade = 0.58f + 0.50f * diffuse;
                    color.r *= shade;
                    color.g *= shade;
                    color.b *= shade;

                    // 菲涅耳边缘：越靠轮廓越亮，上缘透淡紫光，下缘只留一点反光。
                    float rim = Mathf.Pow(1f - z, 2.6f);
                    float rimWeight = rim * (0.12f + 0.28f * height) * rimScale;
                    color.r = color.r * (1f - rimWeight) + OrbRimColor.r * rimWeight;
                    color.g = color.g * (1f - rimWeight) + OrbRimColor.g * rimWeight;
                    color.b = color.b * (1f - rimWeight) + OrbRimColor.b * rimWeight;

                    // 左上前方的一团柔和高光，范围够小才像玻璃，不会把整颗球洗白。
                    float hdx = nx + 0.34f;
                    float hdy = ny - 0.42f;
                    float spec = Mathf.Exp(-(hdx * hdx + hdy * hdy) / (2f * 0.19f * 0.19f));
                    float specWeight = spec * 0.36f * specScale;
                    color.r = color.r * (1f - specWeight) + OrbSpecColor.r * specWeight;
                    color.g = color.g * (1f - specWeight) + OrbSpecColor.g * specWeight;
                    color.b = color.b * (1f - specWeight) + OrbSpecColor.b * specWeight;

                    color.r = Mathf.Clamp01(color.r);
                    color.g = Mathf.Clamp01(color.g);
                    color.b = Mathf.Clamp01(color.b);
                    color.a = cover;
                    pixels[index] = color;
                }
            }

            string textureName = isDefaultLogo ? "AesDefaultLogoBallRgba"
                : (artwork != null ? "AesCustomBallRgba" : "AesFallbackBallRgba");
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = textureName;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static Texture2D BuildShadowTexture()
        {
            const int size = ShadowTextureSize;
            Color[] pixels = new Color[size * size];
            float twoOverSize = 2f / size;
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * twoOverSize - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * twoOverSize - 1f;
                    float distance = Mathf.Sqrt(nx * nx + ny * ny);
                    float t = Mathf.Clamp01((0.96f - distance) / 0.60f);
                    float alpha = t * t * (3f - 2f * t);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "AesBallShadowRgba";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static RectTransform CreateStretchRect(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static Image CreateDecorImage(string name, Transform parent, Sprite sprite)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            rect.localRotation = Quaternion.identity;
            Image image = go.GetComponent<Image>();
            image.sprite = sprite;
            image.color = Color.white;
            image.raycastTarget = false;
            image.type = Image.Type.Simple;
            return image;
        }

        private static void SetSquareSize(RectTransform rect, float side)
        {
            if (rect != null)
            {
                rect.sizeDelta = new Vector2(side, side);
            }
        }

        /// <summary>
        /// 一次性生成全部装饰贴图并搭好图层。任何一步失败只退回普通球体，不影响点击和拖动。
        /// </summary>
        private void TryBuildDecor()
        {
            Texture2D[] textures = new Texture2D[8];
            Sprite[] sprites = new Sprite[8];
            try
            {
                textures[0] = BuildAuraTexture();
                sprites[0] = MakeDecorSprite(textures[0], "AesPlanetAura");
                textures[1] = BuildSparkTexture();
                sprites[1] = MakeDecorSprite(textures[1], "AesPlanetSparkle");
                textures[2] = BuildMoteTexture();
                sprites[2] = MakeDecorSprite(textures[2], "AesPlanetStarDust");
                textures[3] = BuildOrbiterTexture();
                sprites[3] = MakeDecorSprite(textures[3], "AesPlanetOrbiter");
                textures[4] = BuildRingTexture(false, false);
                sprites[4] = MakeDecorSprite(textures[4], "AesOuterRingBack");
                textures[5] = BuildRingTexture(true, false);
                sprites[5] = MakeDecorSprite(textures[5], "AesOuterRingFront");
                textures[6] = BuildRingTexture(false, true);
                sprites[6] = MakeDecorSprite(textures[6], "AesInnerRingBack");
                textures[7] = BuildRingTexture(true, true);
                sprites[7] = MakeDecorSprite(textures[7], "AesInnerRingFront");
            }
            catch (Exception exception)
            {
                for (int i = 0; i < sprites.Length; i++)
                {
                    if (sprites[i] != null) Destroy(sprites[i]);
                }
                for (int i = 0; i < textures.Length; i++)
                {
                    if (textures[i] != null) Destroy(textures[i]);
                }
                Main.Logger.Log("[AES悬浮球] 生成星球装饰失败，保留普通球体：" + exception.Message);
                return;
            }

            decorTextures = textures;
            decorSprites = sprites;
            BuildDecorImages();
            decorsReady = true;
            ApplyDecorGeometry(FallbackDiameter);
        }

        private void BuildDecorImages()
        {
            System.Collections.Generic.List<Image> images = new System.Collections.Generic.List<Image>();

            // 光晕插在投影之后、远侧星环之前；其他装饰直接挂在各自轨道层里。
            auraImage = CreateDecorImage("NebulaGlow", artRoot, decorSprites[0]);
            auraImage.rectTransform.SetSiblingIndex(1);
            images.Add(auraImage);

            outerBackImage = CreateDecorImage("OuterRingBack", backDecorRoot, decorSprites[4]);
            images.Add(outerBackImage);
            innerBackImage = CreateDecorImage("InnerRingBack", backDecorRoot, decorSprites[6]);
            images.Add(innerBackImage);

            // 每颗卫星各有远侧、近侧两张同源图片：穿过星球背后的那半圈由远侧层遮住，
            // 到达前面时切到近侧层，过渡处用透明度交叉淡化，避免在轨道最左/最右突然跳亮。
            orbiterBackImages = new Image[2];
            orbiterFrontImages = new Image[2];
            orbiterBackImages[0] = CreateDecorImage("BrightMoonBack", backDecorRoot, decorSprites[3]);
            orbiterBackImages[1] = CreateDecorImage("ShadeMoonBack", backDecorRoot, decorSprites[3]);
            images.Add(orbiterBackImages[0]);
            images.Add(orbiterBackImages[1]);

            outerFrontImage = CreateDecorImage("OuterRingFront", frontDecorRoot, decorSprites[5]);
            images.Add(outerFrontImage);
            innerFrontImage = CreateDecorImage("InnerRingFront", frontDecorRoot, decorSprites[7]);
            images.Add(innerFrontImage);
            orbiterFrontImages[0] = CreateDecorImage("BrightMoonFront", frontDecorRoot, decorSprites[3]);
            orbiterFrontImages[1] = CreateDecorImage("ShadeMoonFront", frontDecorRoot, decorSprites[3]);
            images.Add(orbiterFrontImages[0]);
            images.Add(orbiterFrontImages[1]);

            Vector2[] starPositions =
            {
                new Vector2(-0.60f, 0.40f), new Vector2(0.56f, 0.48f), new Vector2(0.69f, -0.14f),
                new Vector2(-0.64f, -0.28f), new Vector2(0.36f, -0.55f), new Vector2(-0.27f, 0.61f)
            };
            float[] starSizes = { 0.165f, 0.155f, 0.105f, 0.120f, 0.135f, 0.120f };
            Color[] starColors =
            {
                new Color(1.00f, 1.00f, 1.00f, 1f), new Color(0.78f, 0.78f, 0.78f, 1f),
                new Color(0.92f, 0.92f, 0.92f, 1f), new Color(0.70f, 0.70f, 0.70f, 1f),
                new Color(0.88f, 0.88f, 0.88f, 1f), new Color(0.74f, 0.74f, 0.74f, 1f)
            };
            float[] starPhases = { 0.35f, 2.10f, 4.30f, 3.10f, 5.20f, 1.25f };
            float[] starSpeeds = { 1.55f, 1.85f, 2.25f, 1.70f, 1.45f, 2.00f };
            float[] starRest = { 8f, 0f, 20f, 12f, 0f, 18f };
            float[] starSway = { 12f, 10f, 14f, 10f, 9f, 16f };
            sparkles = new Sparkle[starPositions.Length];
            for (int i = 0; i < sparkles.Length; i++)
            {
                Sparkle star = new Sparkle();
                star.image = CreateDecorImage("Sparkle" + i, frontDecorRoot, decorSprites[1]);
                star.position = starPositions[i];
                star.size = starSizes[i];
                star.color = starColors[i];
                star.phase = starPhases[i];
                star.speed = starSpeeds[i];
                star.restDegrees = starRest[i];
                star.swayDegrees = starSway[i];
                star.image.color = star.color;
                sparkles[i] = star;
                images.Add(star.image);
            }

            Vector2[] motePositions =
            {
                new Vector2(-0.72f, 0.10f), new Vector2(0.70f, 0.28f), new Vector2(0.14f, 0.69f),
                new Vector2(-0.13f, -0.70f), new Vector2(0.48f, 0.60f), new Vector2(-0.52f, -0.53f),
                new Vector2(0.74f, -0.26f)
            };
            float[] moteSizes = { 0.055f, 0.042f, 0.048f, 0.050f, 0.035f, 0.045f, 0.032f };
            Color[] moteColors =
            {
                new Color(0.72f, 0.72f, 0.72f, 1f), new Color(0.90f, 0.90f, 0.90f, 1f),
                new Color(0.60f, 0.60f, 0.60f, 1f), new Color(0.82f, 0.82f, 0.82f, 1f),
                new Color(0.96f, 0.96f, 0.96f, 1f), new Color(0.54f, 0.54f, 0.54f, 1f),
                new Color(0.86f, 0.86f, 0.86f, 1f)
            };
            float[] motePhases = { 0.20f, 1.70f, 3.60f, 4.90f, 2.90f, 0.80f, 5.80f };
            float[] moteSpeeds = { 2.40f, 2.90f, 2.10f, 2.60f, 3.20f, 2.00f, 2.80f };
            float[] moteDrift = { 0.60f, 0.50f, 0.44f, 0.55f, 0.70f, 0.42f, 0.62f };
            float[] moteAmplitude = { 0.014f, 0.012f, 0.016f, 0.018f, 0.010f, 0.015f, 0.012f };
            motes = new Mote[motePositions.Length];
            for (int i = 0; i < motes.Length; i++)
            {
                Mote mote = new Mote();
                mote.image = CreateDecorImage("StarDust" + i, frontDecorRoot, decorSprites[2]);
                mote.position = motePositions[i];
                mote.size = moteSizes[i];
                mote.color = moteColors[i];
                mote.phase = motePhases[i];
                mote.speed = moteSpeeds[i];
                mote.driftSpeed = moteDrift[i];
                mote.driftAmplitude = moteAmplitude[i];
                mote.image.color = mote.color;
                motes[i] = mote;
                images.Add(mote.image);
            }

            decorImages = images.ToArray();
        }

        private static Sprite MakeDecorSprite(Texture2D texture, string name)
        {
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f), 100f);
            sprite.name = name;
            return sprite;
        }

        private static Texture2D MakeDecorTexture(int size, string name, Color[] pixels)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = name;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>柔光光晕：由内侧银白向外过渡到深灰，透明度随半径平滑衰减到零；不含色相。</summary>
        private static Texture2D BuildAuraTexture()
        {
            const int size = AuraTextureSize;
            Color[] pixels = new Color[size * size];
            Color inner = new Color(0.98f, 0.98f, 0.98f, 1f);
            Color middle = new Color(0.78f, 0.78f, 0.78f, 1f);
            Color outer = new Color(0.46f, 0.46f, 0.46f, 1f);
            Color border = outer;
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * 2f / size - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * 2f / size - 1f;
                    float radius = Mathf.Sqrt(nx * nx + ny * ny);
                    if (radius >= 1f)
                    {
                        pixels[y * size + x] = new Color(border.r, border.g, border.b, 0f);
                        continue;
                    }
                    Color color = radius < 0.42f
                        ? Color.Lerp(inner, middle, radius / 0.42f)
                        : Color.Lerp(middle, outer, (radius - 0.42f) / 0.58f);
                    float alpha = Mathf.Pow(1f - radius, 1.45f);
                    pixels[y * size + x] = new Color(color.r, color.g, color.b, Mathf.Clamp01(alpha));
                }
            }
            return MakeDecorTexture(size, "AesPlanetAuraRgba", pixels);
        }

        /// <summary>四芒星：中心小光核、横竖长芒与很淡的斜芒；白色 RGB，着色由星点自己的颜色决定。</summary>
        private static Texture2D BuildSparkTexture()
        {
            const int size = SparkTextureSize;
            Color[] pixels = new Color[size * size];
            const float inverseSqrtTwo = 0.70710678f;
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * 2f / size - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * 2f / size - 1f;
                    float ax = Mathf.Abs(nx);
                    float ay = Mathf.Abs(ny);
                    float core = Mathf.Exp(-(nx * nx + ny * ny) / (2f * 0.14f * 0.14f));
                    float rayX = Mathf.Pow(Mathf.Max(0f, 1f - ax * 1.02f), 2.4f)
                        * Mathf.Exp(-(ay * ay) / (2f * 0.075f * 0.075f));
                    float rayY = Mathf.Pow(Mathf.Max(0f, 1f - ay * 1.02f), 2.4f)
                        * Mathf.Exp(-(nx * nx) / (2f * 0.075f * 0.075f));
                    float du = (nx + ny) * inverseSqrtTwo;
                    float dv = (-nx + ny) * inverseSqrtTwo;
                    float ad = Mathf.Abs(du);
                    float av = Mathf.Abs(dv);
                    float diagOne = Mathf.Pow(Mathf.Max(0f, 1f - ad * 2.35f), 2.3f)
                        * Mathf.Exp(-(av * av) / (2f * 0.060f * 0.060f));
                    float diagTwo = Mathf.Pow(Mathf.Max(0f, 1f - av * 2.35f), 2.3f)
                        * Mathf.Exp(-(du * du) / (2f * 0.060f * 0.060f));
                    float halo = Mathf.Exp(-(nx * nx + ny * ny) / (2f * 0.30f * 0.30f)) * 0.20f;
                    float alpha = Mathf.Clamp01(core * 0.94f + (rayX + rayY) * 0.92f
                        + (diagOne + diagTwo) * 0.30f + halo * (1f - core));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            return MakeDecorTexture(size, "AesPlanetSparkleRgba", pixels);
        }

        /// <summary>星尘：只有柔和圆形衰减的小光点，实际大小由 Image 的尺寸决定。</summary>
        private static Texture2D BuildMoteTexture()
        {
            const int size = MoteTextureSize;
            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * 2f / size - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * 2f / size - 1f;
                    float radius = Mathf.Sqrt(nx * nx + ny * ny);
                    float alpha = Mathf.Pow(Mathf.Clamp01(1f - radius), 2.1f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            return MakeDecorTexture(size, "AesPlanetStarDustRgba", pixels);
        }

        /// <summary>轨道卫星：中心亮核加柔和光晕，白色底图让一亮一灰两颗卫星共用，实际灰度由着色决定。</summary>
        private static Texture2D BuildOrbiterTexture()
        {
            const int size = SparkTextureSize;
            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * 2f / size - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * 2f / size - 1f;
                    float radiusSquared = nx * nx + ny * ny;
                    float radius = Mathf.Sqrt(radiusSquared);
                    if (radius >= 1f)
                    {
                        pixels[y * size + x] = new Color(1f, 1f, 1f, 0f);
                        continue;
                    }
                    float core = Mathf.Exp(-radiusSquared / (2f * 0.125f * 0.125f));
                    float halo = Mathf.Exp(-radiusSquared / (2f * 0.34f * 0.34f)) * 0.62f;
                    float alpha = Mathf.Clamp01(core + halo * (1f - core));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            return MakeDecorTexture(size, "AesPlanetOrbiterRgba", pixels);
        }

        /// <summary>
        /// 生成椭圆星环的两层贴图。底层是完整一圈，挂在星球后面且整体压暗；
        /// 近侧亮层只画 y&lt;0 的前半圈（y&gt;0 是绕到星球背后的后半圈），
        /// 并在两端赤道附近把透明度平滑淡到零，让亮环逐渐交还给底层的暗环，不再在接缝处一刀切。
        /// 纹理画布比星环本体大一圈：外圈柔光的尾部必须在碰到纹理边界前就衰减到零，
        /// 否则会被方形贴图切出直边。环线粗细与柔光宽度按球径 D 计算，只随画布缩放，不随留白变粗变细。
        /// 环线沿角度叠了疏密与亮度起伏，远看仍有星尘感。
        /// </summary>
        private static Texture2D BuildRingTexture(bool frontHalf, bool inner)
        {
            const int size = DecorTextureSize;
            Color[] pixels = new Color[size * size];
            float span = inner ? InnerRingSpan : OuterRingSpan;
            float orbitRadiusX = inner ? InnerOrbitRadiusX : OuterOrbitRadiusX;
            float orbitRadiusY = inner ? InnerOrbitRadiusY : OuterOrbitRadiusY;
            // 每单位球径占多少纹素；画布留白越大，同样的世界尺寸换算出的纹素越少。
            float texelsPerD = size / span;
            float rx = orbitRadiusX / (span * 0.5f);
            float ry = orbitRadiusY / (span * 0.5f);
            // 线宽/柔光宽度先按球径 D 定义，再换算成纹素：数值等于旧画布下的实测宽度，因此球上观感不变。
            float coreSigma = (inner ? 0.011140625f : 0.012765625f) * texelsPerD;
            float glowSigma = (inner ? 0.0416875f : 0.048375f) * texelsPerD;
            float coreGain = inner ? 0.98f : 1.00f;
            float glowGain = inner ? 0.44f : 0.46f;
            float wideGain = inner ? 0.16f : 0.18f;
            // 外环是明亮的铂银，内环压成较暗的锡灰；两环都只有亮度差，没有色温差。
            Color coreColor = inner ? new Color(0.90f, 0.90f, 0.90f, 1f) : new Color(0.97f, 0.97f, 0.97f, 1f);
            Color accentColor = inner ? new Color(0.72f, 0.72f, 0.72f, 1f) : new Color(0.82f, 0.82f, 0.82f, 1f);
            Color glowColor = inner ? new Color(0.36f, 0.36f, 0.36f, 1f) : new Color(0.49f, 0.49f, 0.49f, 1f);
            Color whiteHot = inner ? new Color(0.98f, 0.98f, 0.98f, 1f) : Color.white;
            // 宽柔光（wide）的尾巴最长，要到约 6.8σ 时才低于 8 位纹理的半个灰度级；
            // 旧版的 4.4σ 截止会在柔光边缘留下一圈生硬的断层。
            float reach = glowSigma * RingGlowTailSigmas;
            float fadeBand = inner ? 0.30f : 0.26f;
            float wavePhase = inner ? 1.30f : 0.40f;
            float beadPhase = inner ? 2.10f : 0.30f;
            float accentPhase = inner ? -0.80f : 0.50f;
            float beadCount = inner ? 9f : 7f;
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * 2f / size - 1f;
                // 只有近侧亮层按上下半圈裁开；底层保留完整椭圆，被星球挡住的中段自然不可见。
                if (frontHalf && ny > 0f)
                {
                    for (int x = 0; x < size; x++)
                    {
                        pixels[y * size + x] = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
                    }
                    continue;
                }
                for (int x = 0; x < size; x++)
                {
                    int index = y * size + x;
                    float nx = (x + 0.5f) * 2f / size - 1f;
                    float u = nx / rx;
                    float v = ny / ry;
                    float q = Mathf.Sqrt(u * u + v * v);
                    if (q < 0.0001f)
                    {
                        pixels[index] = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
                        continue;
                    }
                    // q 是到单位圆的相对距离；除以其梯度模长才得到沿法线方向的真实距离。
                    float gx = nx / (rx * rx);
                    float gy = ny / (ry * ry);
                    float gradient = Mathf.Sqrt(gx * gx + gy * gy) / q;
                    float distance = (q - 1f) / Mathf.Max(gradient, 0.00001f) * (size * 0.5f);
                    float absolute = Mathf.Abs(distance);
                    if (absolute > reach)
                    {
                        pixels[index] = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
                        continue;
                    }
                    float phi = Mathf.Atan2(v, u);
                    float core = Mathf.Exp(-(distance * distance) / (2f * coreSigma * coreSigma));
                    float glow = Mathf.Exp(-(distance * distance) / (2f * glowSigma * glowSigma));
                    float wideRadius = glowSigma * 1.90f;
                    float wide = Mathf.Exp(-(distance * distance) / (2f * wideRadius * wideRadius));
                    float wave = 0.5f + 0.5f * Mathf.Sin(phi * 3f + wavePhase);
                    float bead = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(phi * beadCount + beadPhase)), 18f);
                    float coreMod = (inner ? 0.76f : 0.80f) + (inner ? 0.22f : 0.16f) * wave
                        + (inner ? 0.30f : 0.22f) * bead;
                    float coreAlpha = Mathf.Clamp01(core * coreMod * coreGain);
                    float glowAlpha = Mathf.Clamp01(glow * glowGain + wide * wideGain);
                    float coreWeight = coreAlpha;
                    float glowWeight = glowAlpha * (1f - coreAlpha);
                    // 先用完整环的权重混出颜色，再对近侧层乘淡出系数；这样半透明边缘不会混进透明像素的底色。
                    float baseAlpha = coreWeight + glowWeight;
                    if (baseAlpha <= 0.0005f)
                    {
                        pixels[index] = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
                        continue;
                    }
                    float accent = Mathf.Clamp01(0.28f + 0.30f * Mathf.Sin(phi + accentPhase));
                    Color tint = Color.Lerp(coreColor, accentColor, accent);
                    tint = Color.Lerp(tint, whiteHot, bead * 0.52f);
                    float red = (tint.r * coreWeight + glowColor.r * glowWeight) / baseAlpha;
                    float green = (tint.g * coreWeight + glowColor.g * glowWeight) / baseAlpha;
                    float blue = (tint.b * coreWeight + glowColor.b * glowWeight) / baseAlpha;
                    float outAlpha = baseAlpha;
                    if (frontHalf)
                    {
                        // 本地 y<0 是靠近观察者的前半圈；v 从 0 向下到 -fadeBand 时平滑淡入，
                        // 赤道两端只剩底层的暗环，亮层与底层之间因此没有一刀切的分界。
                        float nearSide = Mathf.Clamp01(-v / fadeBand);
                        float frontWeight = nearSide * nearSide * (3f - 2f * nearSide);
                        outAlpha *= frontWeight;
                    }
                    if (outAlpha <= 0.0005f)
                    {
                        pixels[index] = new Color(glowColor.r, glowColor.g, glowColor.b, 0f);
                        continue;
                    }
                    pixels[index] = new Color(Mathf.Clamp01(red), Mathf.Clamp01(green), Mathf.Clamp01(blue),
                        Mathf.Clamp01(outAlpha));
                }
            }
            string textureName = (inner ? "AesInnerRing" : "AesOuterRing") + (frontHalf ? "FrontRgba" : "BaseRgba");
            return MakeDecorTexture(size, textureName, pixels);
        }

        private void Update()
        {
            long watch = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateMeasured();
            PreviewDiagnostics.RecordSince("Open.U", watch);
        }

        private void UpdateMeasured()
        {
            // 松手后的下一帧才收起接收层：让 EventSystem 与原生编辑器都完整看到这次手势属于 UI。
            TickShieldRelease();
            EditorStudioOverlay overlay = Main.Overlay;
            if (root == null)
            {
                return;
            }
            if (overlay == null)
            {
                CancelPointer(true);
                return;
            }
            bool show = !overlay.IsVisible && EditorBridge.IsEditorActive()
                && !EditorStudioOverlay.IsNativePlayModeRunning();
            // 出现条件再收紧两道：
            // ① AES 自己的加载遮罩（媒体预载 / 联机加入）盖着屏幕时不让路出来；
            // ② 其它 mod 的界面占着屏时隐藏：LevelLibrary 的主面板/模态/过场/公告等，
            //    CheryTools 的 ImGui 面板或浮窗，Overlayer 的 UMM 设置页。
            // 只认各家维护的状态，不按画布名字或对象存在判断（它们有常驻 active 的画布）。
            if (show && (overlay.IsLoadingScreenShowing || ModUiGuard.CurrentBlocker() != null))
            {
                show = false;
            }
            if (!show)
            {
                // 拖到一半工作台被别的入口打开、切进预览或离开编辑器：结束手势，不补一次点击。
                CancelPointer(true);
                if (root.gameObject.activeSelf)
                {
                    root.gameObject.SetActive(false);
                }
                return;
            }
            bool revealing = !root.gameObject.activeSelf;
            if (revealing)
            {
                root.gameObject.SetActive(true);
                // 每次重新出现都从轻盈的弹入开始，不沿用上次隐藏时的动画相位。
                artClock = 0f;
                artFeedbackScale = 1f;
            }
            RefreshPlayRect(false);
            ApplyLayout();
            UpdatePointer(overlay);
            AnimateDecor(Mathf.Max(0f, Mathf.Min(Time.unscaledDeltaTime, 0.05f)));
        }

        private void UpdatePointer(EditorStudioOverlay overlay)
        {
            Vector3 mouse = Input.mousePosition;
            Vector2 pointer = new Vector2(mouse.x, mouse.y);
            bool held = Input.GetMouseButton(0);
            bool inside = IsPointerInside();

            if (Input.GetMouseButtonDown(0) && inside && !pressed && !dragging)
            {
                pressed = true;
                pointerDownPosition = pointer;
                // 记住手指落在球的哪个位置，拖动时不让球心瞬移到指针正下方。
                dragGrabOffset = root.anchoredPosition - pointer;
                // 从按下的第一帧起就把指针交给本画布的透明接收层，原生层再也拿不到场景拖动或松手选中。
                dragShieldReleaseFrame = -1;
                SetDragShield(true);
            }
            if (pressed && held && !dragging)
            {
                float threshold = Mathf.Max(DragThreshold, root.sizeDelta.x * 0.07f);
                if ((pointer - pointerDownPosition).sqrMagnitude >= threshold * threshold)
                {
                    dragging = true;
                    pressed = false;
                }
            }
            if (dragging)
            {
                if (held)
                {
                    MoveTo(ClampToScreen(pointer + dragGrabOffset, root.sizeDelta.x));
                }
                else
                {
                    dragging = false;
                    SaveBallPosition();
                    ScheduleShieldRelease();
                }
            }
            else if (pressed && !held)
            {
                pressed = false;
                ScheduleShieldRelease();
                if (inside && overlay != null)
                {
                    overlay.OpenFromEditorButton();
                    inside = false;
                }
            }

            pointerInside = inside;
            Color tint = (pressed || dragging) && held ? PressTint : (inside ? HoverTint : IdleTint);
            if (bodyImage != null && bodyImage.color != tint)
            {
                bodyImage.color = tint;
            }
        }

        /// <summary>打开或关闭全屏透明接收层；只改 Canvas 子物体，不抢 GraphicRaycaster 的主权。</summary>
        private void SetDragShield(bool on)
        {
            dragShieldActive = on;
            dragShieldReleaseFrame = -1;
            if (dragShieldImage != null && dragShieldImage.gameObject.activeSelf != on)
            {
                dragShieldImage.gameObject.SetActive(on);
            }
        }

        /// <summary>手势结束时先记下下一帧再收层，保证松手这一帧 EventSystem 仍报指针在 UI 上。</summary>
        private void ScheduleShieldRelease()
        {
            if (dragShieldActive && dragShieldReleaseFrame < 0)
            {
                dragShieldReleaseFrame = Time.frameCount + 1;
            }
        }

        private void TickShieldRelease()
        {
            if (!dragShieldActive || pressed || dragging || dragShieldReleaseFrame < 0)
            {
                return;
            }
            if (Time.frameCount >= dragShieldReleaseFrame)
            {
                SetDragShield(false);
            }
        }

        /// <summary>球径随播放键尺寸或分辨率变化时，按 D 的固定比例重排所有装饰；只在尺寸真的变了才写。</summary>
        private void ApplyDecorGeometry(float diameter)
        {
            if (!decorsReady || Mathf.Abs(artDiameter - diameter) < 0.0005f)
            {
                return;
            }
            artDiameter = diameter;
            float D = diameter;
            if (auraImage != null) SetSquareSize(auraImage.rectTransform, AuraSpan * D);
            if (outerBackImage != null) SetSquareSize(outerBackImage.rectTransform, OuterRingSpan * D);
            if (outerFrontImage != null) SetSquareSize(outerFrontImage.rectTransform, OuterRingSpan * D);
            if (innerBackImage != null) SetSquareSize(innerBackImage.rectTransform, InnerRingSpan * D);
            if (innerFrontImage != null) SetSquareSize(innerFrontImage.rectTransform, InnerRingSpan * D);
            for (int i = 0; i < orbiterBackImages.Length; i++)
            {
                if (orbiterBackImages[i] != null) SetSquareSize(orbiterBackImages[i].rectTransform, OrbiterSize * D);
                if (orbiterFrontImages[i] != null) SetSquareSize(orbiterFrontImages[i].rectTransform, OrbiterSize * D);
            }
            for (int i = 0; i < sparkles.Length; i++)
            {
                RectTransform rect = sparkles[i].image.rectTransform;
                SetSquareSize(rect, sparkles[i].size * D);
                rect.anchoredPosition = sparkles[i].position * D;
            }
            for (int i = 0; i < motes.Length; i++)
            {
                RectTransform rect = motes[i].image.rectTransform;
                SetSquareSize(rect, motes[i].size * D);
                rect.anchoredPosition = motes[i].position * D;
            }
        }

        /// <summary>
        /// 每帧只做算术与 Transform/颜色赋值：弹入回弹、悬浮呼吸、悬停/按下反馈、
        /// 星环轻微摆动与明暗流动、双卫星沿各自椭圆轨道绕到前后、四芒星闪烁、星尘漂移。
        /// 装饰全部隐藏时 UpdateMeasured 不会调用这里，不占逐帧开销。
        /// </summary>
        private void AnimateDecor(float deltaTime)
        {
            if (!decorsReady || artRoot == null)
            {
                return;
            }
            artClock += deltaTime;
            float D = artDiameter > 0f ? artDiameter : FallbackDiameter;
            // 全部装饰只调明度，不引入任何色相；银白亮部与石墨灰暗部直接叠在深色工作台上。
            // Logo 球体贴图不参与这套灰度映射，保留原图和自定义图片自身的颜色。
            const float ornamentTone = 1f;
            const float auraTone = 1f;

            // 出现时从 0.72 倍弹回 1 倍（ease-out-back 稍微过冲），随后叠很轻的呼吸与交互缩放。
            float introT = Mathf.Clamp01(artClock / 0.52f);
            const float back = 1.70158f;
            float shifted = introT - 1f;
            float easeOutBack = 1f + (back + 1f) * shifted * shifted * shifted + back * shifted * shifted;
            float introScale = 0.72f + 0.28f * easeOutBack;
            bool engaged = pressed || dragging;
            float targetFeedback = engaged ? 0.935f : (pointerInside ? 1.05f : 1f);
            artFeedbackScale = Mathf.Lerp(artFeedbackScale, targetFeedback, 1f - Mathf.Exp(-18f * deltaTime));
            float breathe = 1f + 0.016f * Mathf.Sin(artClock * 1.45f);
            float wholeScale = introScale * breathe * artFeedbackScale;
            artRoot.localScale = new Vector3(wholeScale, wholeScale, 1f);
            float bob = D * 0.018f * Mathf.Sin(artClock * 1.20f + 0.4f);
            artRoot.anchoredPosition = new Vector2(0f, bob);

            // 柔光光晕：亮度与尺寸同相呼吸，悬停/按住时略亮，像星球在发能量。
            if (auraImage != null)
            {
                float auraWave = 0.5f + 0.5f * Mathf.Sin(artClock * 0.95f - 0.6f);
                float auraAlpha = 0.56f + 0.14f * auraWave + ((pointerInside || engaged) ? 0.08f : 0f);
                auraImage.color = new Color(auraTone, auraTone, auraTone, Mathf.Clamp01(auraAlpha));
                float auraPulse = 1f + 0.035f * auraWave;
                auraImage.rectTransform.localScale = new Vector3(auraPulse, auraPulse, 1f);
            }

            float tiltOuter = OuterRingTiltDeg + Mathf.Sin(artClock * 0.62f) * 4.2f;
            float tiltInner = InnerRingTiltDeg + Mathf.Sin(artClock * 0.49f + 1.3f) * 4.8f;
            Quaternion rotationOuter = Quaternion.Euler(0f, 0f, tiltOuter);
            Quaternion rotationInner = Quaternion.Euler(0f, 0f, tiltInner);
            if (outerBackImage != null) outerBackImage.rectTransform.localRotation = rotationOuter;
            if (outerFrontImage != null) outerFrontImage.rectTransform.localRotation = rotationOuter;
            if (innerBackImage != null) innerBackImage.rectTransform.localRotation = rotationInner;
            if (innerFrontImage != null) innerFrontImage.rectTransform.localRotation = rotationInner;

            // 底层用较暗的灰画完整椭圆，退到星球背后；近侧亮层压在球面前，
            // 在赤道两端由贴图的软淡出交还给底层，所以只调底层的明暗，不会切出生硬接缝。
            float shimmerOuter = 0.5f + 0.5f * Mathf.Sin(artClock * 1.15f);
            float shimmerInner = 0.5f + 0.5f * Mathf.Sin(artClock * 0.92f + 1.8f);
            float focusBoost = (pointerInside || engaged) ? 0.025f : 0f;
            const float outerBackTone = 0.80f;
            const float outerFrontTone = 0.99f;
            const float innerBackTone = 0.66f;
            const float innerFrontTone = 0.86f;
            if (outerBackImage != null)
            {
                outerBackImage.color = new Color(outerBackTone, outerBackTone, outerBackTone, 0.65f + 0.07f * shimmerOuter);
            }
            if (outerFrontImage != null)
            {
                outerFrontImage.color = new Color(outerFrontTone, outerFrontTone, outerFrontTone,
                    Mathf.Clamp01(0.93f + 0.07f * shimmerOuter + focusBoost));
            }
            if (innerBackImage != null)
            {
                innerBackImage.color = new Color(innerBackTone, innerBackTone, innerBackTone, 0.66f + 0.07f * shimmerInner);
            }
            if (innerFrontImage != null)
            {
                innerFrontImage.color = new Color(innerFrontTone, innerFrontTone, innerFrontTone,
                    Mathf.Clamp01(0.93f + 0.07f * shimmerInner + focusBoost));
            }

            // 亮银卫星顺行、灰银彗星逆行；角度用弧度，落点和当前摆动的环面共用同一个倾角。
            float moonBackTone = ornamentTone * 0.78f;
            float shadeMoonFrontTone = ornamentTone * 0.74f;
            float shadeMoonBackTone = ornamentTone * 0.54f;
            UpdateOrbiter(0, OuterOrbitRadiusX, OuterOrbitRadiusY,
                -0.78f + artClock * 0.68f, tiltOuter,
                new Color(ornamentTone, ornamentTone, ornamentTone, 1f), new Color(moonBackTone, moonBackTone, moonBackTone, 1f));
            UpdateOrbiter(1, InnerOrbitRadiusX, InnerOrbitRadiusY,
                2.30f - artClock * 0.54f, tiltInner,
                new Color(shadeMoonFrontTone, shadeMoonFrontTone, shadeMoonFrontTone, 1f),
                new Color(shadeMoonBackTone, shadeMoonBackTone, shadeMoonBackTone, 1f));

            for (int i = 0; i < sparkles.Length; i++)
            {
                Sparkle star = sparkles[i];
                float pulse = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(artClock * star.speed + star.phase), 1.6f);
                float starTone = star.color.r * ornamentTone;
                star.image.color = new Color(starTone, starTone, starTone, 0.26f + 0.74f * pulse);
                float side = star.size * D * (0.72f + 0.34f * pulse);
                RectTransform rect = star.image.rectTransform;
                rect.sizeDelta = new Vector2(side, side);
                float angle = star.restDegrees + star.swayDegrees * Mathf.Sin(artClock * 0.62f + star.phase * 1.31f);
                rect.localRotation = Quaternion.Euler(0f, 0f, angle);
            }

            for (int i = 0; i < motes.Length; i++)
            {
                Mote mote = motes[i];
                float pulse = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(artClock * mote.speed + mote.phase), 1.4f);
                float moteTone = mote.color.r * ornamentTone;
                mote.image.color = new Color(moteTone, moteTone, moteTone, 0.20f + 0.80f * pulse);
                float driftAngle = mote.phase + artClock * mote.driftSpeed;
                Vector2 drift = new Vector2(Mathf.Cos(driftAngle), Mathf.Sin(driftAngle)) * (mote.driftAmplitude * D);
                RectTransform rect = mote.image.rectTransform;
                rect.anchoredPosition = mote.position * D + drift;
                float side = mote.size * D * (0.80f + 0.25f * pulse);
                rect.sizeDelta = new Vector2(side, side);
            }
        }

        /// <summary>把一颗卫星放到椭圆轨道上；前半圈挂在前景层、后半圈退到背景层，交界处平滑交接透明度。</summary>
        private void UpdateOrbiter(int index, float orbitRadiusX, float orbitRadiusY,
            float phase, float tiltDegrees, Color frontTint, Color backTint)
        {
            if (index < 0)
            {
                return;
            }
            Image back = index < orbiterBackImages.Length ? orbiterBackImages[index] : null;
            Image front = index < orbiterFrontImages.Length ? orbiterFrontImages[index] : null;
            if (back == null || front == null)
            {
                return;
            }
            float D = artDiameter > 0f ? artDiameter : FallbackDiameter;
            // 轨道半轴直接以球径 D 为单位，与星环贴图绘制的世界尺寸共用同一组常量；
            // 不再乘纹理画布跨度，画布以后再加留白也不会把卫星带离星环。
            float localX = orbitRadiusX * Mathf.Cos(phase);
            float localY = orbitRadiusY * Mathf.Sin(phase);
            float tiltRadians = tiltDegrees * Mathf.Deg2Rad;
            float sinTilt = Mathf.Sin(tiltRadians);
            float cosTilt = Mathf.Cos(tiltRadians);
            float rotatedX = localX * cosTilt - localY * sinTilt;
            float rotatedY = localX * sinTilt + localY * cosTilt;
            Vector2 position = new Vector2(rotatedX * D, rotatedY * D);
            // sin(phase)>0 表示在椭圆局部上沿（远侧），<0 是下沿（近侧）；窄过渡带防止亮度跳变。
            float frontWeight = Mathf.Clamp01(0.5f - Mathf.Sin(phase) / 0.09f);
            float pulse = 1f + 0.08f * Mathf.Sin(artClock * 2.60f + index * 1.70f);
            Vector3 scale = new Vector3(pulse, pulse, 1f);
            back.rectTransform.anchoredPosition = position;
            back.rectTransform.localScale = scale;
            front.rectTransform.anchoredPosition = position;
            front.rectTransform.localScale = scale;
            front.color = new Color(frontTint.r, frontTint.g, frontTint.b, frontWeight);
            back.color = new Color(backTint.r, backTint.g, backTint.b, (1f - frontWeight) * 0.72f);
        }

        /// <summary>失焦时补不回来鼠标松开事件，主动收尾；拖动过的位置仍要记住。</summary>
        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                CancelPointer(true);
            }
        }

        private void CancelPointer(bool commitDraggedPosition)
        {
            bool commit = dragging && commitDraggedPosition;
            pressed = false;
            dragging = false;
            pointerInside = false;
            if (commit)
            {
                SaveBallPosition();
            }
            // 隐藏、切走或失焦时也要收尾；若之前已经排好下一帧关闭，不把期限一直往后推。
            if (dragShieldActive && dragShieldReleaseFrame < 0)
            {
                dragShieldReleaseFrame = Time.frameCount + 1;
            }
        }

        private bool IsPointerInside()
        {
            return root != null && RectTransformUtility.RectangleContainsScreenPoint(root, Input.mousePosition, null);
        }

        private void MoveTo(Vector2 center)
        {
            if ((root.anchoredPosition - center).sqrMagnitude > 0.0001f)
            {
                root.anchoredPosition = center;
            }
        }

        private static Vector2 ClampToScreen(Vector2 center, float diameter)
        {
            float width = Screen.width;
            float height = Screen.height;
            if (width <= 0f || height <= 0f)
            {
                return center;
            }
            float half = diameter * 0.5f;
            // 窗口小到装不下一整颗球时，至少让球心停在屏幕中心。
            center.x = Mathf.Clamp(center.x, Mathf.Min(half, width * 0.5f), Mathf.Max(half, width - half));
            center.y = Mathf.Clamp(center.y, Mathf.Min(half, height * 0.5f), Mathf.Max(half, height - half));
            return center;
        }

        /// <summary>把球心记成相对整块屏幕的 0~1 坐标；换分辨率后仍落在同一相对位置，并重新夹进可见区。</summary>
        private void SaveBallPosition()
        {
            if (root == null || Screen.width <= 0 || Screen.height <= 0)
            {
                return;
            }
            Settings settings = Main.Settings;
            if (settings == null)
            {
                return;
            }
            Vector2 center = root.anchoredPosition;
            settings.FloatingBallPositionSaved = true;
            settings.FloatingBallPositionX = Mathf.Clamp01(center.x / Screen.width);
            settings.FloatingBallPositionY = Mathf.Clamp01(center.y / Screen.height);
            try
            {
                Main.SaveSettings();
                Main.Logger.Log("[AES悬浮球] 已保存悬浮球位置：屏幕 " + Screen.width + "×" + Screen.height
                    + "，球心 (" + Mathf.RoundToInt(center.x) + ", " + Mathf.RoundToInt(center.y) + ")");
            }
            catch (Exception exception)
            {
                // 本次位置仍然留在内存里；写盘失败只记日志，不打断拖动或点击。
                Main.Logger.Log("[AES悬浮球] 保存悬浮球位置失败：" + exception.Message);
            }
        }

        private void RefreshPlayRect(bool force)
        {
            float now = Time.unscaledTime;
            bool screenChanged = Screen.width != lastScreenWidth || Screen.height != lastScreenHeight;
            if (!force && !screenChanged && now < nextPlayRectRefresh)
            {
                return;
            }
            nextPlayRectRefresh = now + 0.25f;
            lastScreenWidth = Screen.width;
            lastScreenHeight = Screen.height;
            hasPlayRect = false;
            try
            {
                scnEditor editor = scnEditor.instance;
                if (editor == null || editor.playPause == null)
                {
                    return;
                }
                RectTransform playRectTransform = editor.playPause.transform as RectTransform;
                if (playRectTransform == null)
                {
                    return;
                }
                Rect screenRect = GetScreenRect(playRectTransform);
                if (screenRect.width > 1f && screenRect.height > 1f)
                {
                    cachedPlayRect = screenRect;
                    hasPlayRect = true;
                }
            }
            catch (Exception)
            {
                hasPlayRect = false;
            }
        }

        private static Rect GetScreenRect(RectTransform rectTransform)
        {
            Vector3[] corners = new Vector3[4];
            rectTransform.GetWorldCorners(corners);
            Vector3 bottomLeft = RectTransformUtility.WorldToScreenPoint(null, corners[0]);
            Vector3 topRight = RectTransformUtility.WorldToScreenPoint(null, corners[2]);
            float left = Mathf.Min(bottomLeft.x, topRight.x);
            float bottom = Mathf.Min(bottomLeft.y, topRight.y);
            return new Rect(left, bottom, Mathf.Abs(topRight.x - bottomLeft.x), Mathf.Abs(topRight.y - bottomLeft.y));
        }

        private static bool TryGetSavedCenter(out Vector2 center)
        {
            center = Vector2.zero;
            Settings settings = Main.Settings;
            if (settings == null || !settings.FloatingBallPositionSaved)
            {
                return false;
            }
            float nx = settings.FloatingBallPositionX;
            float ny = settings.FloatingBallPositionY;
            if (float.IsNaN(nx) || float.IsInfinity(nx) || float.IsNaN(ny) || float.IsInfinity(ny))
            {
                return false;
            }
            center = new Vector2(Mathf.Clamp01(nx) * Screen.width, Mathf.Clamp01(ny) * Screen.height);
            return true;
        }

        private void ApplyLayout()
        {
            if (root == null || dragging)
            {
                return;
            }
            float diameter;
            Vector2 center;
            if (hasPlayRect)
            {
                diameter = Mathf.Clamp(cachedPlayRect.height * PlaySizeRatio, MinDiameter, MaxDiameter);
                // 默认位：球心放在原版播放键右边，先留 GapRatio 个球径的呼吸间距，再走半个球径到圆心。
                center = new Vector2(cachedPlayRect.xMax + diameter * (GapRatio + 0.5f),
                    cachedPlayRect.yMin + diameter * 0.5f);
            }
            else
            {
                diameter = FallbackDiameter;
                center = new Vector2(330f, 26f);
            }
            Vector2 savedCenter;
            if (TryGetSavedCenter(out savedCenter))
            {
                center = savedCenter;
            }
            center = ClampToScreen(center, diameter);
            Vector2 size = new Vector2(diameter, diameter);
            if ((root.sizeDelta - size).sqrMagnitude > 0.01f)
            {
                root.sizeDelta = size;
            }
            if ((root.anchoredPosition - center).sqrMagnitude > 0.01f)
            {
                root.anchoredPosition = center;
            }
            ApplyDecorGeometry(diameter);
        }
    }
}
