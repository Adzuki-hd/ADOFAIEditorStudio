namespace ADOFAIEditorStudio
{
    /// <summary>时间轴事件块在当前缩放下实际需要绘制的文字、图标和矩形几何。</summary>
    internal struct TimelineBlockDetailLayout
    {
        internal bool ShowsLabel;
        internal bool ShowsIcon;
        internal float FontSize;
        internal float LabelLeft;
        internal float LabelTop;
        internal float LabelWidth;
        internal float LabelHeight;
        internal float IconLeft;
        internal float IconTop;
        internal float IconSize;
    }

    /// <summary>按当前可见块总数决定的细节档位；视口密度越高，越先把屏幕留给块的形状。</summary>
    internal struct TimelineBlockDetailDensity
    {
        internal bool AllowLabels;
        internal bool AllowIcons;
        internal bool AllowCurves;
        internal bool SimplifyGeometry;
    }

    /// <summary>事件块细节的自适应显示策略；只计算像素和可见性，不依赖 Unity。</summary>
    internal static class TimelineBlockRenderPolicy
    {
        internal const float BaseFontSize = 11f;
        internal const float BaseIconSize = 16f;
        internal const float MinimumReadableFontPixels = 8f;
        internal const float MinimumIconPixels = 12f;
        internal const float LabelWithIconInset = 22f;
        internal const float LabelWithoutIconInset = 6f;
        internal const float LabelRightInset = 4f;
        internal const float IconLeftInset = 4f;
        internal const float MinimumCurveWidthPixels = 24f;
        internal const float MinimumCurveHeightPixels = 16f;
        internal const float MinimumRoundedCornerPixels = 1f;
        internal const int FullDetailMaximumBlocks = 160;
        internal const int CompactDetailMaximumBlocks = 320;

        internal static TimelineBlockDetailDensity ResolveDensity(int visibleBlockCount)
        {
            TimelineBlockDetailDensity density;
            if (visibleBlockCount <= FullDetailMaximumBlocks)
            {
                density.AllowLabels = true;
                density.AllowIcons = true;
                density.AllowCurves = true;
                density.SimplifyGeometry = false;
            }
            else if (visibleBlockCount <= CompactDetailMaximumBlocks)
            {
                density.AllowLabels = true;
                density.AllowIcons = false;
                density.AllowCurves = true;
                density.SimplifyGeometry = false;
            }
            else
            {
                density.AllowLabels = false;
                density.AllowIcons = false;
                density.AllowCurves = false;
                density.SimplifyGeometry = true;
            }
            return density;
        }

        internal static TimelineBlockDetailLayout ResolveDetail(float left, float top, float width, float height,
            float zoom, bool hasIcon, bool allowIcon = true)
        {
            if (float.IsNaN(zoom) || float.IsInfinity(zoom) || zoom <= 0f)
            {
                zoom = 0.001f;
            }
            float fontSize = BaseFontSize * zoom;
            float iconSize = BaseIconSize * zoom;
            bool showsLabel = fontSize >= MinimumReadableFontPixels;
            // 图标是文字旁的辅助定位；文字已经省略时不再单独留下没有语义的图标。
            bool showsIcon = allowIcon && hasIcon && showsLabel && iconSize >= MinimumIconPixels;
            float labelInset = (showsIcon ? LabelWithIconInset : LabelWithoutIconInset) * zoom;
            float labelLeft = left + labelInset;
            float labelWidth = width - labelInset - LabelRightInset * zoom;
            TimelineBlockDetailLayout layout;
            layout.ShowsLabel = showsLabel;
            layout.ShowsIcon = showsIcon;
            layout.FontSize = fontSize;
            layout.LabelLeft = labelLeft;
            layout.LabelTop = top;
            layout.LabelWidth = labelWidth > 0f ? labelWidth : 0f;
            layout.LabelHeight = height;
            layout.IconLeft = left + IconLeftInset * zoom;
            layout.IconTop = top + MathMax0((height - iconSize) * 0.5f);
            layout.IconSize = iconSize;
            return layout;
        }

        internal static bool UsesRoundedRect(float radiusPixels)
        {
            return radiusPixels >= MinimumRoundedCornerPixels;
        }

        internal static bool ShowsCurve(int pointCount, float width, float height, float zoom)
        {
            if (pointCount < 2 || float.IsNaN(zoom) || zoom <= 0f)
            {
                return false;
            }
            // 逻辑尺寸沿用旧阈值；再按最终屏幕像素挡住只剩几像素宽的装饰线。
            return width >= 44f * zoom && height >= 26f * zoom
                && width >= MinimumCurveWidthPixels && height >= MinimumCurveHeightPixels;
        }

        private static float MathMax0(float value)
        {
            return value > 0f ? value : 0f;
        }
    }
}
