namespace ADOFAIEditorStudio.Tests
{
    internal static class TimelineBlockRenderPolicyTests
    {
        internal static void Run()
        {
            TestReadableDetailsStayUnchanged();
            TestUnreadableDetailsDoNotCreateLayoutWork();
            TestMediumZoomKeepsLabelSpaceAndHidesIcon();
            TestTinyGeometrySkipsDecorativePaths();
            TestVisibleDensityDropsAuxiliaryDetailsBeforeBlocks();
        }

        private static void TestReadableDetailsStayUnchanged()
        {
            TimelineBlockDetailLayout layout = TimelineBlockRenderPolicy.ResolveDetail(100f, 20f, 120f, 20f, 1f, true);
            CheckTrue(layout.ShowsLabel && layout.ShowsIcon, "1× 必须同时显示事件名和事件图标");
            CheckClose(layout.FontSize, 11f, "1× 事件名字号保持 11px");
            CheckClose(layout.LabelLeft, 122f, "1× 带图标文字起点保持 22px 内缩");
            CheckClose(layout.LabelWidth, 94f, "1× 文字宽度保留右侧 4px 内缩");
            CheckClose(layout.IconLeft, 104f, "1× 图标保持左 4px");
            CheckClose(layout.IconTop, 22f, "1× 图标在 20px 行高内垂直居中");
            CheckClose(layout.IconSize, 16f, "1× 图标保持 16px");

            TimelineBlockDetailLayout plain = TimelineBlockRenderPolicy.ResolveDetail(100f, 20f, 120f, 20f, 2f, false);
            CheckTrue(plain.ShowsLabel && !plain.ShowsIcon, "无图标事件不得为图标留位或显示空图标");
            CheckClose(plain.LabelLeft, 112f, "无图标事件文字保持 6px 缩放内缩");
            CheckClose(plain.LabelWidth, 100f, "无图标事件文字使用省下的图标宽度");
            CheckClose(plain.FontSize, 22f, "2× 字号跟随缩放");
        }

        private static void TestUnreadableDetailsDoNotCreateLayoutWork()
        {
            TimelineBlockDetailLayout zoomedOut = TimelineBlockRenderPolicy.ResolveDetail(10f, 5f, 64f, 14f, 0.2f, true);
            CheckTrue(!zoomedOut.ShowsLabel && !zoomedOut.ShowsIcon,
                "极小缩放时事件名已低于 8px 且图标不足 12px，不应保留文字/图标元素参与排版与重绘");
            CheckClose(zoomedOut.FontSize, 2.2f, "被隐藏文字仍报告真实字号，供调试与后续缩放恢复");

            TimelineBlockDetailLayout belowText = TimelineBlockRenderPolicy.ResolveDetail(0f, 0f, 64f, 14f,
                TimelineBlockRenderPolicy.MinimumReadableFontPixels / TimelineBlockRenderPolicy.BaseFontSize - 0.001f, true);
            CheckTrue(!belowText.ShowsLabel && !belowText.ShowsIcon, "不能为了图标单独保留一整套细节元素");
        }

        private static void TestMediumZoomKeepsLabelSpaceAndHidesIcon()
        {
            TimelineBlockDetailLayout medium = TimelineBlockRenderPolicy.ResolveDetail(0f, 0f, 64f, 14f, 0.74f, true);
            CheckTrue(medium.ShowsLabel && !medium.ShowsIcon,
                "文字达到可读阈值但图标不足 12px 时只显示文字");
            CheckClose(medium.LabelLeft, 4.44f, "隐藏图标时文字从无图标起点开始");
            CheckTrue(medium.LabelWidth > medium.LabelLeft + 4f, "隐藏图标后腾出的宽度交给事件名");

            TimelineBlockDetailLayout atIconThreshold = TimelineBlockRenderPolicy.ResolveDetail(0f, 0f, 64f, 14f,
                TimelineBlockRenderPolicy.MinimumIconPixels / TimelineBlockRenderPolicy.BaseIconSize, true);
            CheckTrue(atIconThreshold.ShowsLabel && atIconThreshold.ShowsIcon, "图标达到 12px 时恢复显示");
            CheckClose(atIconThreshold.IconSize, 12f, "图标恢复点精确对应 12px");
        }

        private static void CheckTrue(bool condition, string what)
        {
            Program.Check(condition, what);
        }

        private static void CheckClose(float expected, float actual, string what)
        {
            Program.CheckNear(expected, actual, 0.0001f, what);
        }

        private static void TestTinyGeometrySkipsDecorativePaths()
        {
            CheckTrue(!TimelineBlockRenderPolicy.UsesRoundedRect(0.6f), "不足 1px 的圆角用直角路径绘制");
            CheckTrue(TimelineBlockRenderPolicy.UsesRoundedRect(1f), "达到 1px 的圆角保留圆角形状");
            CheckTrue(!TimelineBlockRenderPolicy.ShowsCurve(17, 20f, 12f, 0.2f),
                "缩到极小后曲线只有几像素，不再逐块采样描边");
            CheckTrue(!TimelineBlockRenderPolicy.ShowsCurve(17, 10f, 40f, 0.2f),
                "曲线屏幕宽度不足 24px 时省略");
            CheckTrue(!TimelineBlockRenderPolicy.ShowsCurve(17, 100f, 14f, 0.2f),
                "曲线屏幕高度不足 16px 时省略");
            CheckTrue(TimelineBlockRenderPolicy.ShowsCurve(17, 48f, 26f, 1f), "正常大小下仍绘制缓速曲线");
            CheckTrue(!TimelineBlockRenderPolicy.ShowsCurve(1, 100f, 40f, 1f), "只有一个采样点不构成曲线");
        }

        private static void TestVisibleDensityDropsAuxiliaryDetailsBeforeBlocks()
        {
            TimelineBlockDetailDensity full = TimelineBlockRenderPolicy.ResolveDensity(
                TimelineBlockRenderPolicy.FullDetailMaximumBlocks);
            CheckTrue(full.AllowLabels && full.AllowIcons && full.AllowCurves && !full.SimplifyGeometry,
                "常见密度下文字、图标、曲线和圆角全部保留");

            TimelineBlockDetailDensity compact = TimelineBlockRenderPolicy.ResolveDensity(
                TimelineBlockRenderPolicy.FullDetailMaximumBlocks + 1);
            CheckTrue(compact.AllowLabels && !compact.AllowIcons && compact.AllowCurves && !compact.SimplifyGeometry,
                "可见块进入密集档先去掉辅助图标，保留事件名、曲线和形状");
            TimelineBlockDetailDensity compactEdge = TimelineBlockRenderPolicy.ResolveDensity(
                TimelineBlockRenderPolicy.CompactDetailMaximumBlocks);
            CheckTrue(compactEdge.AllowLabels && !compactEdge.AllowIcons, "密集档上限仍保留文字");

            TimelineBlockDetailDensity overview = TimelineBlockRenderPolicy.ResolveDensity(
                TimelineBlockRenderPolicy.CompactDetailMaximumBlocks + 1);
            CheckTrue(!overview.AllowLabels && !overview.AllowIcons && !overview.AllowCurves && overview.SimplifyGeometry,
                "极密集档不再逐块创建文字/图标/曲线，并省去不可辨认的小圆角，只保留事件块轮廓");

            TimelineBlockDetailLayout suppressed = TimelineBlockRenderPolicy.ResolveDetail(
                0f, 0f, 120f, 20f, 1f, true, false);
            CheckTrue(suppressed.ShowsLabel && !suppressed.ShowsIcon, "密集档按参数关掉图标但保留文字");
            CheckClose(suppressed.LabelLeft, 6f, "图标关闭后文字立即使用省下的左侧空间");
            CheckClose(suppressed.LabelWidth, 110f, "图标关闭后文字获得完整可用宽度");
        }
    }
}
