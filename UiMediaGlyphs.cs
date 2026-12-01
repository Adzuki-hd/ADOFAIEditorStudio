using UnityEngine;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 媒体页悬停时用的两只自绘图标（抓手 / 拖到画面）。
    ///
    /// **为什么不用 PNG：** 和项目里其它自绘图标同一条理由 ——
    /// `Texture2D.LoadImage` 在 `ImageConversion` 模块里，那个模块在打包裁剪
    /// 过的运行时里不一定存在，一旦没有就是"图标全空"。所以沿用
    /// `EditorTimelineView.GetTimelineResizeCursorTexture` 那套：
    /// 把用户给的 SVG 路径展平成多边形（坐标见 `UiMediaGlyphData`），
    /// 再用扫描线 + 超采样填成 `Texture2D`。
    ///
    /// 两张图都给**白色**：卡片上的字形压在压暗层上，光标也是白色最稳
    /// （原 SVG 是近黑的 `#000333`，在深色 UI 上等于看不见）。
    /// </summary>
    internal static class UiMediaGlyphs
    {
        /// <summary>原 SVG 的视框。多边形坐标都是这个尺度。</summary>
        private const float ViewBox = 1024f;

        /// <summary>
        /// 卡片上那颗图标按 64 栅格化、显示 24 —— 降采样之后虚线才不会糊成一片。
        /// </summary>
        private const int IconSize = 64;

        /// <summary>光标贴图 32×32（Windows 上抓手指针的常见尺寸）。</summary>
        private const int CursorSize = 32;

        /// <summary>每像素 4×4 次采样，边缘才不锯齿。</summary>
        private const int SuperSample = 4;

        private static Texture2D moveExportIcon;
        private static Texture2D grabHandIcon;

        /// <summary>
        /// 「拖到预览画面」图标：实心圆角方块 + 一圈虚线框 + 一支指向右下的箭头。
        /// 悬停在媒体卡上时压在缩略图上。
        /// </summary>
        internal static Texture2D MoveExportIcon
        {
            get
            {
                if (moveExportIcon == null)
                {
                    moveExportIcon = Rasterize(UiMediaGlyphData.MoveExportPolygons, IconSize);
                }
                return moveExportIcon;
            }
        }

        /// <summary>抓手。卡片上的图标和鼠标指针用的是同一张。</summary>
        internal static Texture2D GrabHandIcon
        {
            get
            {
                if (grabHandIcon == null)
                {
                    grabHandIcon = Rasterize(UiMediaGlyphData.GrabHandPolygons, CursorSize);
                }
                return grabHandIcon;
            }
        }

        /// <summary>
        /// 抓手指针的"抓住点"（贴图坐标，原点左下）。
        ///
        /// 取手掌中心偏下那一块 —— 手指朝上、拇指在左，真正的落点在掌心，
        /// 用正中会把指针摆得比实际抓的地方高半个手掌。
        /// </summary>
        internal static Vector2 GrabHandHotspot
        {
            get { return new Vector2(CursorSize * 0.5f, CursorSize * 0.24f); }
        }

        /// <summary>指针换成抓手。</summary>
        internal static void ApplyGrabCursor()
        {
            Texture2D texture = GrabHandIcon;
            if (texture != null)
            {
                Cursor.SetCursor(texture, GrabHandHotspot, CursorMode.Auto);
            }
        }

        /// <summary>指针还回系统默认。</summary>
        internal static void ClearCursor()
        {
            // 传 null 是 Unity 的"恢复默认"，不是错误用法。
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }

        // ── 排序反序按钮的两支箭头 ──────────────────────────────────────
        //
        // 用户给的原图是一对箭头（上 + 下）并排。按钮要表达"现在是正序还是反序"，
        // 所以拆成两张：**亮的那支就是当前方向**，另一支压到 35% 当背景。
        //
        // 这两支是纯几何形状（竖直箭杆 + 三角箭头），直接算比走 SVG 展平省事，
        // 而且任意尺寸都清晰。形状照原图的比例：杆细、头宽约三倍杆宽。

        private static Texture2D sortArrowUp;
        private static Texture2D sortArrowDown;

        /// <summary>正序箭头（朝上）。</summary>
        internal static Texture2D SortArrowUp
        {
            get
            {
                if (sortArrowUp == null)
                {
                    sortArrowUp = BuildArrow(true);
                }
                return sortArrowUp;
            }
        }

        /// <summary>反序箭头（朝下）。</summary>
        internal static Texture2D SortArrowDown
        {
            get
            {
                if (sortArrowDown == null)
                {
                    sortArrowDown = BuildArrow(false);
                }
                return sortArrowDown;
            }
        }

        /// <summary>箭头的边长。24 够清楚，又不至于在按钮里挤成一团。</summary>
        private const int ArrowSize = 24;

        /// <summary>
        /// 画一支箭头。`up = true` 朝上。
        ///
        /// 逐像素按"到箭杆中心线的距离 / 到三角形边的距离"算覆盖，
        /// 边缘给一像素过渡，免得 24px 上出现硬锯齿。
        /// </summary>
        private static Texture2D BuildArrow(bool up)
        {
            const int size = ArrowSize;
            float centerX = size * 0.5f;
            // 箭头高约 2/3，剩下的是杆。这些比例是照原图的箭头调出来的。
            float headHeight = size * 0.42f;
            float shaftWidth = size * 0.16f;
            float headHalfWidth = size * 0.34f;
            float margin = size * 0.10f;

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                // 贴图行是从下往上的；这里统一按"从上往下"的思路算，y 先翻一次。
                float py = size - (y + 0.5f);

                float headTop = margin;
                float headBottom = margin + headHeight;
                // 杆的区间、箭头三角形的区间，两个方向各自算好，像素循环里只查表。
                float shaftTop = up ? headBottom : margin;
                float shaftBottom = up ? size - margin : size - headBottom;
                float headFrom = up ? headTop : size - headBottom;
                float headTo = up ? headBottom : size - headTop;

                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float inShaft = 0f;
                    // 竖杆：中心线在正中，宽度 shaftWidth。
                    float shaftDist = Mathf.Abs(px - centerX) - shaftWidth * 0.5f;
                    if (py >= shaftTop - 0.5f && py <= shaftBottom + 0.5f)
                    {
                        inShaft = Mathf.Clamp01(0.5f - shaftDist);
                    }

                    float inHead = 0f;
                    // 三角形：`t` 从头部区间的上沿（0）走到下沿（1）。
                    //   · 朝上：尖在**上**沿 → 越往下越宽 → 宽度正比于 t；
                    //   · 朝下：尖在**下**沿 → 越往上越宽 → 宽度正比于 (1 - t)。
                    //
                    // 原来两支都用了 t，于是右边那支（朝下）画成了
                    // "上窄下宽"，三角尖朝上 —— 看着就像整个箭头反了。
                    if (py >= headFrom - 0.5f && py <= headTo + 0.5f)
                    {
                        float t = Mathf.Clamp01(
                            (py - headFrom) / Mathf.Max(0.001f, headTo - headFrom));
                        float taper = up ? t : 1f - t;
                        float headDist = Mathf.Abs(px - centerX) - headHalfWidth * taper;
                        inHead = Mathf.Clamp01(0.5f - headDist);
                    }

                    float alpha = Mathf.Clamp01(Mathf.Max(inHead, inShaft));
                    pixels[y * size + x] = new Color32(255, 255, 255,
                        (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            // 这里不需要 CPU 端（只当背景图用），可以丢掉。
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>
        /// 多边形 → 贴图。和 `EditorTimelineView.GetTimelineResizeCursorTexture`
        /// 同一套扫描线填充：逐行找多边形与该行的交点，配对后按 x 方向的重叠长度
        /// 累加覆盖率，最后除采样数得到 alpha。
        ///
        /// 交点按**每个多边形各自**配对（不是整条路径混在一起），
        /// 所以由"多个互不相交的子图形"组成的图标（那圈虚线、那只手）
        /// 都能正确填出来。
        /// </summary>
        private static Texture2D Rasterize(float[][] polygons, int size)
        {
            float scale = size / ViewBox;
            var coverage = new float[size * size];
            var crossings = new System.Collections.Generic.List<float>(16);

            for (int y = 0; y < size; y++)
            {
                for (int sub = 0; sub < SuperSample; sub++)
                {
                    // SVG 的 y 轴向下，贴图的 y 轴向上 —— 这里翻一次。
                    float sampleY = (y + (sub + 0.5f) / SuperSample) / scale;
                    float svgY = ViewBox - sampleY;

                    for (int poly = 0; poly < polygons.Length; poly++)
                    {
                        float[] flat = polygons[poly];
                        int count = flat.Length / 2;
                        crossings.Clear();
                        for (int i = 0, j = count - 1; i < count; j = i++)
                        {
                            float ax = flat[i * 2];
                            float ay = flat[i * 2 + 1];
                            float bx = flat[j * 2];
                            float by = flat[j * 2 + 1];
                            if ((ay > svgY) == (by > svgY))
                            {
                                continue;
                            }
                            float t = (svgY - ay) / (by - ay);
                            crossings.Add(ax + t * (bx - ax));
                        }
                        if (crossings.Count < 2)
                        {
                            continue;
                        }

                        crossings.Sort();
                        for (int c = 0; c + 1 < crossings.Count; c += 2)
                        {
                            float x0 = crossings[c] * scale;
                            float x1 = crossings[c + 1] * scale;
                            if (x1 <= x0)
                            {
                                continue;
                            }
                            int from = Mathf.Max(0, Mathf.FloorToInt(x0));
                            int to = Mathf.Min(size - 1, Mathf.CeilToInt(x1) - 1);
                            for (int px = from; px <= to; px++)
                            {
                                float left = Mathf.Max(x0, px);
                                float right = Mathf.Min(x1, px + 1f);
                                float overlap = right - left;
                                if (overlap > 0f)
                                {
                                    coverage[y * size + px] += overlap;
                                }
                            }
                        }
                    }
                }
            }

            var pixels = new Color32[size * size];
            float perSample = 1f / SuperSample;
            for (int i = 0; i < coverage.Length; i++)
            {
                byte alpha = (byte)Mathf.RoundToInt(
                    Mathf.Clamp01(coverage[i] * perSample) * 255f);
                pixels[i] = new Color32(255, 255, 255, alpha);
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            // 第二个参数（makeNoLongerReadable）必须是 false：
            // `Cursor.SetCursor` 要求贴图 CPU 可读，置 true 之后每次调用都静默失败，
            // 表现就是"贴上去光标不变"。这条在时间轴那个 resize 指针上踩过。
            texture.Apply(false, false);
            return texture;
        }
    }
}
