using System.Collections.Generic;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `TimelineEventPalette` 的判定测试。
    ///
    /// 这张网钉四样东西：
    ///
    /// 1. **类型 → 色相是显式表，不是哈希抖动。** 用户报的原话是「同一泳道里
    ///    不同类型看着一个色」。表里那些高频类型两两色相至少隔 0.05（约 18°），
    ///    这是它们在 0.85 饱和、固定亮度下还能一眼分开的下限。
    /// 2. **块的填充是 70% 不透明。** 用户要「能看见后面的格线」，这就是那个 0.7。
    /// 3. **所有类型仍落在同一条亮度线上（0.32）。** 旧的六个家族之所以能并排看，
    ///    靠的就是这条线；换配色不能把它弄丢。
    /// 4. **配置能改、能存、能读回来。** 覆盖表走 `id=色相` 换行分隔的字符串
    ///    （`ModSettings` 只认字符串），坏行要跳过而不是整份作废。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// 退出码 0 = 全过。
    /// </summary>
    internal static class TimelineEventPaletteTests
    {
        // 泳道号与 LevelEventType 号都在这里写死成数字：纯函数层不认识游戏枚举，
        // 测试也不能引用 Assembly-CSharp，所以只能按 int 约定。数字变了 = 枚举变了，
        // 那种时候本来就该改这张表。
        private const int LaneCamera = 0;
        private const int LaneVisual = 1;
        private const int LaneDecoration = 2;
        private const int LaneAudio = 3;
        private const int LaneGameplay = 4;
        private const int LaneOther = 5;
        private const int LaneTrack = 6;

        private const int TypeSetSpeed = 1;
        private const int TypeChangeTrack = 14;
        private const int TypeColorTrack = 15;
        private const int TypeAnimateTrack = 16;
        private const int TypeRecolorTrack = 17;
        private const int TypeMoveTrack = 18;
        private const int TypeAddText = 20;
        private const int TypeSetText = 21;
        private const int TypeFlash = 22;
        private const int TypeMoveCamera = 12;
        private const int TypeSetFrameRate = 61;
        private const int TypeInputEvent = 65;

        internal static void Run()
        {
            TestHighFrequencyTypesAreSpelledOut();
            TestKnownTypesAreFarApart();
            TestUnknownTypesFallBackToFamily();
            TestFallbackIsStable();
            TestSameLaneWhenColourByTypeIsOff();
            TestBlockFillIsSeventyPercent();
            TestOpacityIsHonoured();
            TestEveryBlockSitsOnOneLuminanceLine();
            TestLabelIsMuchDarkerThanBlock();
            TestOverridesReplaceTable();
            TestOverridesRoundTrip();
            TestBadOverrideLinesAreSkipped();
            TestFullColourOverrideLandsVerbatim();
            TestSingleValueOverrideKeepsLuminanceLine();
            TestDarkOverrideFlipsLabelToLight();
            TestSaturationValueRoundTrip();
        }

        // ------------------------------------------------------------ 辅助

        private static float HueOf(int type, int lane)
        {
            return TimelineEventPalette.HueFor(type, lane, true, null);
        }

        private static TimelinePaletteColor Block(int type, int lane)
        {
            return TimelineEventPalette.BlockColor(type, lane, true,
                TimelineEventPalette.DefaultBlockAlpha, null);
        }

        private static float HueDistance(float a, float b)
        {
            float d = a - b;
            if (d < 0f)
            {
                d = -d;
            }

            return d > 0.5f ? 1f - d : d;
        }

        private static bool Near(float expected, float actual, float tolerance)
        {
            float d = expected - actual;
            if (d < 0f)
            {
                d = -d;
            }

            return d <= tolerance;
        }

        // ------------------------------------------------------------ 用例

        private static void TestHighFrequencyTypesAreSpelledOut()
        {
            // RecolorTrack 是这个编辑器里最常拖的事件，它必须有自己的一格；
            // 若它落回兜底哈希，这条会失败。
            float recolor = HueOf(TypeRecolorTrack, LaneTrack);
            float change = HueOf(TypeChangeTrack, LaneTrack);
            Program.Check(!Near(recolor, change, 0.02f),
                "RecolorTrack 与 ChangeTrack 的色相必须明显不同（显式表未命中？）");
        }

        private static void TestKnownTypesAreFarApart()
        {
            List<KeyValuePair<string, int>> known = new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("RecolorTrack", TypeRecolorTrack),
                new KeyValuePair<string, int>("ColorTrack", TypeColorTrack),
                new KeyValuePair<string, int>("MoveTrack", TypeMoveTrack),
                new KeyValuePair<string, int>("ChangeTrack", TypeChangeTrack),
                new KeyValuePair<string, int>("AnimateTrack", TypeAnimateTrack),
                new KeyValuePair<string, int>("SetText", TypeSetText),
                new KeyValuePair<string, int>("AddText", TypeAddText),
                new KeyValuePair<string, int>("Flash", TypeFlash),
                new KeyValuePair<string, int>("MoveCamera", TypeMoveCamera),
            };

            for (int i = 0; i < known.Count; i++)
            {
                for (int j = i + 1; j < known.Count; j++)
                {
                    float a = HueOf(known[i].Value, LaneOther);
                    float b = HueOf(known[j].Value, LaneOther);
                    Program.Check(HueDistance(a, b) >= 0.05f - 1e-4f,
                        known[i].Key + " 与 " + known[j].Key + " 的色相间隔不足 0.05（差 "
                        + HueDistance(a, b).ToString("0.000") + "）");
                }
            }
        }

        private static void TestUnknownTypesFallBackToFamily()
        {
            // SetFrameRate 不在显式表里，应当落在 Visual 家族的锚点 0.72 附近。
            float hue = HueOf(TypeSetFrameRate, LaneVisual);
            Program.Check(HueDistance(hue, 0.72f) <= 0.05f + 1e-4f,
                "未列表的类型必须落在自己泳道的家族色相 ±0.05 内（实测 " + hue.ToString("0.000") + "）");

            // SetInputEvent（65）同样未列表，但它在 Other 泳道。换个泳道就该换族。
            float other = HueOf(TypeInputEvent, LaneOther);
            Program.Check(HueDistance(other, 0.58f) <= 0.05f + 1e-4f,
                "未列表类型换泳道后必须换回该泳道的家族色相（实测 " + other.ToString("0.000") + "）");
        }

        private static void TestFallbackIsStable()
        {
            float first = HueOf(TypeSetFrameRate, LaneVisual);
            float second = HueOf(TypeSetFrameRate, LaneVisual);
            Program.CheckEqual(first, second, "同一入参两次取色相必须完全相等（不能引入随机）");

            // 同一泳道里两个未列表类型的色相不能因为哈希撞成一样。
            float other = HueOf(TypeInputEvent, LaneVisual);
            Program.Check(HueDistance(first, other) > 0.001f,
                "同泳道两个未列表类型不该撞成同一个色相");
        }

        private static void TestSameLaneWhenColourByTypeIsOff()
        {
            float a = TimelineEventPalette.HueFor(TypeRecolorTrack, LaneTrack, false, null);
            float b = TimelineEventPalette.HueFor(TypeMoveTrack, LaneTrack, false, null);
            Program.CheckEqual(a, b, "关掉「按类型上色」后，同泳道的块必须是同一个色相");
            Program.Check(Near(a, 0.26f, 1e-4f),
                "关掉按类型上色后该泳道用回家族锚点 0.26（实测 " + a.ToString("0.000") + "）");
        }

        private static void TestBlockFillIsSeventyPercent()
        {
            TimelinePaletteColor c = Block(TypeRecolorTrack, LaneTrack);
            Program.CheckNear(0.70f, c.A, 1e-4f, "块填充默认必须是 70% 不透明");
            Program.CheckNear(0.70f, TimelineEventPalette.DefaultBlockAlpha, 1e-4f,
                "默认透明度常量必须是 0.70");
        }

        private static void TestOpacityIsHonoured()
        {
            TimelinePaletteColor c = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, 0.5f, null);
            Program.CheckNear(0.5f, c.A, 1e-4f, "传进去的透明度必须原样写进 A");

            // 超范围要夹住，不能把 a=1.8 交给渲染。
            TimelinePaletteColor high = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, 1.8f, null);
            Program.CheckNear(1f, high.A, 1e-4f, "透明度超过 1 必须夹到 1");
            TimelinePaletteColor low = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, -0.4f, null);
            Program.CheckNear(0f, low.A, 1e-4f, "透明度低于 0 必须夹到 0");
        }

        private static void TestEveryBlockSitsOnOneLuminanceLine()
        {
            int[] types = { TypeRecolorTrack, TypeColorTrack, TypeMoveTrack, TypeChangeTrack,
                TypeAnimateTrack, TypeSetText, TypeFlash, TypeMoveCamera, TypeSetFrameRate,
                TypeInputEvent, TypeSetSpeed };
            int[] lanes = { LaneTrack, LaneTrack, LaneTrack, LaneTrack, LaneTrack,
                LaneDecoration, LaneVisual, LaneCamera, LaneVisual, LaneOther, LaneGameplay };

            for (int i = 0; i < types.Length; i++)
            {
                TimelinePaletteColor c = Block(types[i], lanes[i]);
                float luminance = TimelineEventPalette.RelativeLuminance(c);
                Program.CheckNear(0.32f, luminance, 0.02f,
                    "类型 " + types[i] + " 的块亮度必须落在 0.32 线上，实测 "
                    + luminance.ToString("0.000"));
            }
        }

        private static void TestLabelIsMuchDarkerThanBlock()
        {
            TimelinePaletteColor block = Block(TypeRecolorTrack, LaneTrack);
            TimelinePaletteColor label = TimelineEventPalette.LabelColor(
                TypeRecolorTrack, LaneTrack, true, null);
            Program.CheckNear(1f, label.A, 1e-4f, "块上文字必须不透明");

            float blockLum = TimelineEventPalette.RelativeLuminance(block);
            float labelLum = TimelineEventPalette.RelativeLuminance(label);
            Program.Check(labelLum < blockLum * 0.25f,
                "块上文字必须明显比块暗（块 " + blockLum.ToString("0.000")
                + " / 字 " + labelLum.ToString("0.000") + "）");
        }

        private static void TestOverridesReplaceTable()
        {
            TimelinePaletteOverrides overrides = new TimelinePaletteOverrides();
            overrides.Set(TypeSetText, 0.5f);

            float hue = TimelineEventPalette.HueFor(TypeSetText, LaneDecoration, true, overrides);
            Program.CheckNear(0.5f, hue, 1e-4f, "覆盖表里的类型必须用覆盖的色相");

            // 没被覆盖的类型仍走默认表。
            float other = TimelineEventPalette.HueFor(TypeRecolorTrack, LaneTrack, true, overrides);
            Program.CheckNear(HueOf(TypeRecolorTrack, LaneTrack), other, 1e-4f,
                "没被覆盖的类型必须保持默认色相");

            // 覆盖也要能塞给未列表的类型。
            overrides.Set(TypeSetFrameRate, 0.11f);
            Program.CheckNear(0.11f,
                TimelineEventPalette.HueFor(TypeSetFrameRate, LaneVisual, true, overrides), 1e-4f,
                "覆盖表对未列表类型同样生效");
        }

        private static void TestOverridesRoundTrip()
        {
            TimelinePaletteOverrides source = new TimelinePaletteOverrides();
            source.Set(TypeRecolorTrack, 0.031f);
            source.Set(TypeSetText, 0.5f);

            string text = source.Serialize();
            TimelinePaletteOverrides parsed = TimelinePaletteOverrides.Parse(text);
            Program.Check(parsed != null && parsed.Count == 2,
                "覆盖表序列化后必须能原样解析回来（实际 " + (parsed == null ? "null" : parsed.Count.ToString()) + " 条）");
            Program.CheckNear(0.031f,
                TimelineEventPalette.HueFor(TypeRecolorTrack, LaneTrack, true, parsed), 1e-4f,
                "往返之后色相值不变");
            Program.CheckNear(0.5f,
                TimelineEventPalette.HueFor(TypeSetText, LaneDecoration, true, parsed), 1e-4f,
                "往返之后第二个色相值不变");

            // 空串代表「没有任何覆盖」，不能变成一个解析失败的空表。
            TimelinePaletteOverrides empty = TimelinePaletteOverrides.Parse(string.Empty);
            Program.Check(empty != null && empty.Count == 0, "空串必须解析成 0 条覆盖");
            Program.Check(TimelinePaletteOverrides.Parse(null) == null,
                "null 表示根本没有覆盖表，必须原样返回 null");
        }

        private static void TestBadOverrideLinesAreSkipped()
        {
            string text = "17=0.25\n坏行\n21=abc\n=bogus\n22=0.75\n";
            TimelinePaletteOverrides parsed = TimelinePaletteOverrides.Parse(text);
            Program.Check(parsed != null && parsed.Count == 2,
                "坏行必须跳过而不是整份作废（实际 " + (parsed == null ? "null" : parsed.Count.ToString()) + " 条）");
            Program.CheckNear(0.25f,
                TimelineEventPalette.HueFor(TypeRecolorTrack, LaneTrack, true, parsed), 1e-4f,
                "坏行之后的合法行仍要生效（前一条）");
            Program.CheckNear(0.75f,
                TimelineEventPalette.HueFor(TypeFlash, LaneVisual, true, parsed), 1e-4f,
                "坏行之后的合法行仍要生效（后一条）");

            // 色相超出 [0,1) 的行也按坏行处理 —— 不能把 3.7 灌进 HSV。
            TimelinePaletteOverrides clamped = TimelinePaletteOverrides.Parse("17=3.7\n");
            Program.Check(clamped != null && clamped.Count == 0,
                "色相越界的行必须丢掉（实际 " + (clamped == null ? "null" : clamped.Count.ToString()) + " 条）");

            // 两段（写了色相和饱和、漏了明度）是半截数据，按坏行丢掉。
            // 猜一个明度填进去，作者会以为配置生效了。
            TimelinePaletteOverrides half = TimelinePaletteOverrides.Parse("17=0.3,0.5\n");
            Program.Check(half != null && half.Count == 0,
                "两段式（缺明度）必须按坏行丢掉（实际 "
                + (half == null ? "null" : half.Count.ToString()) + " 条）");
        }

        /// <summary>
        /// 整色覆盖必须原样落地 —— 这是「松手后有回弹」那个 bug 的钉子。
        ///
        /// 旧实现里 BlockColor 对覆盖也只取色相、再按 0.32 亮度线反解，于是
        /// 拖 SatVal 方块（只改 S/V）松手后色值完全不变。现在覆盖带 S/V 时
        /// 直接 Hsv 出来，挑什么就是什么。
        /// </summary>
        private static void TestFullColourOverrideLandsVerbatim()
        {
            TimelinePaletteOverrides overrides = new TimelinePaletteOverrides();
            overrides.Set(TypeRecolorTrack, 0.33f, 0.40f, 0.95f);

            TimelinePaletteColor block = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, TimelineEventPalette.DefaultBlockAlpha, overrides);

            TimelinePaletteColor expected = TimelineEventPalette.Hsv(0.33f, 0.40f, 0.95f);
            Program.CheckNear(expected.R, block.R, 1e-4f, "整色覆盖的 R 必须原样落地");
            Program.CheckNear(expected.G, block.G, 1e-4f, "整色覆盖的 G 必须原样落地");
            Program.CheckNear(expected.B, block.B, 1e-4f, "整色覆盖的 B 必须原样落地");
            Program.CheckNear(TimelineEventPalette.DefaultBlockAlpha, block.A, 1e-4f,
                "整色覆盖仍要用调用方给的透明度");

            // 同色相、不同明度必须是两个不同的颜色 —— 这正是旧实现丢掉的那部分。
            TimelinePaletteOverrides dark = new TimelinePaletteOverrides();
            dark.Set(TypeRecolorTrack, 0.33f, 0.40f, 0.30f);
            TimelinePaletteColor darkBlock = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, TimelineEventPalette.DefaultBlockAlpha, dark);
            Program.Check(!Near(block.B, darkBlock.B, 0.05f),
                "同色相下明度不同必须产生不同的块色（旧实现会丢掉明度）");
        }

        /// <summary>
        /// 只写色相的旧格式必须继续落在 0.32 亮度线上 —— 老配置的观感不能变。
        /// </summary>
        private static void TestSingleValueOverrideKeepsLuminanceLine()
        {
            TimelinePaletteOverrides overrides = new TimelinePaletteOverrides();
            overrides.Set(TypeRecolorTrack, 0.62f);

            TimelinePaletteColor block = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, TimelineEventPalette.DefaultBlockAlpha, overrides);
            float luminance = TimelineEventPalette.RelativeLuminance(block);
            Program.CheckNear(TimelineEventPalette.BlockLuminance, luminance, 0.02f,
                "只写色相的覆盖仍要落在亮度线上，实测 " + luminance.ToString("0.000"));

            float hue = TimelineEventPalette.HueFor(TypeRecolorTrack, LaneTrack, true, overrides);
            Program.CheckNear(0.62f, hue, 1e-4f, "只写色相时色相仍是覆盖值");
        }

        /// <summary>
        /// 作者挑了很暗的块色时，块上文字改成同色相浅色 —— 否则深字压深块看不见。
        /// </summary>
        private static void TestDarkOverrideFlipsLabelToLight()
        {
            TimelinePaletteOverrides overrides = new TimelinePaletteOverrides();
            overrides.Set(TypeRecolorTrack, 0.60f, 0.70f, 0.15f);

            TimelinePaletteColor block = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, TimelineEventPalette.DefaultBlockAlpha, overrides);
            TimelinePaletteColor label = TimelineEventPalette.LabelColor(
                TypeRecolorTrack, LaneTrack, true, overrides);

            float blockLum = TimelineEventPalette.RelativeLuminance(block);
            float labelLum = TimelineEventPalette.RelativeLuminance(label);
            Program.Check(labelLum > blockLum,
                "深块上的字必须比块亮（块 " + blockLum.ToString("0.000")
                + " / 字 " + labelLum.ToString("0.000") + "）");

            // 浅色块仍走原来的深字口径。
            TimelinePaletteColor lightLabel = TimelineEventPalette.LabelColor(
                TypeColorTrack, LaneTrack, true, null);
            Program.CheckNear(TimelineEventPalette.LabelLuminance,
                TimelineEventPalette.RelativeLuminance(lightLabel), 0.02f,
                "没有覆盖时字仍是最深的那一档");
        }

        /// <summary>
        /// 三段式的往返：存进去什么读回来什么，旧单段行往返后字节不变。
        /// </summary>
        private static void TestSaturationValueRoundTrip()
        {
            TimelinePaletteOverrides source = new TimelinePaletteOverrides();
            source.Set(TypeRecolorTrack, 0.031f, 0.62f, 0.80f);
            source.Set(TypeSetText, 0.5f);

            string text = source.Serialize();
            Program.Check(text.IndexOf(",") >= 0, "整色条目必须写成三段（实际 " + text + "）");

            TimelinePaletteOverrides parsed = TimelinePaletteOverrides.Parse(text);
            Program.Check(parsed != null && parsed.Count == 2,
                "三段式序列化后必须能解析回来（实际 "
                + (parsed == null ? "null" : parsed.Count.ToString()) + " 条）");

            TimelinePaletteColor block = TimelineEventPalette.BlockColor(
                TypeRecolorTrack, LaneTrack, true, TimelineEventPalette.DefaultBlockAlpha, parsed);
            TimelinePaletteColor expected = TimelineEventPalette.Hsv(0.031f, 0.62f, 0.80f);
            Program.CheckNear(expected.R, block.R, 1e-3f, "往返之后整色不变（R）");
            Program.CheckNear(expected.G, block.G, 1e-3f, "往返之后整色不变（G）");

            // 旧格式：只有一个值的行，往返后仍然只有一个值。
            TimelinePaletteOverrides legacy = TimelinePaletteOverrides.Parse("17=0.25\n");
            string legacyText = legacy.Serialize();
            Program.Check(legacyText == "17=0.25",
                "只写色相的旧行往返后必须字节不变（实际 " + legacyText + "）");
        }
    }
}
