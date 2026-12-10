using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 时间轴事件块的一种颜色：RGBA。
    ///
    /// 不用 UnityEngine.Color，因为测试工程（tests/ProjectFileTests）里没有 Unity。
    /// 调用方拿到之后自己转成 Color，一次四行赋值的事。
    /// </summary>
    internal struct TimelinePaletteColor
    {
        internal float R;
        internal float G;
        internal float B;
        internal float A;

        internal TimelinePaletteColor(float r, float g, float b, float a)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }
    }

    /// <summary>
    /// 一个类型的覆盖色。
    ///
    /// **两种形态：只覆盖色相 / 完整 HSV。**
    ///
    /// - 只覆盖色相（17=0.25）是旧格式。落地时色相换掉，饱和度和明度仍由
    ///   亮度线解出来 —— 旧配置文件的行为一个字不变。
    /// - 完整 HSV（17=0.25,0.62,0.80）是调色盘挑出来的整色。落地就是作者挑的
    ///   那个色，不再压回亮度线。
    ///
    /// 为什么要有后者：用户原话「松手后有回弹，颜色改不了」。旧的提交端只取色相、
    /// 把 S/V 丢掉，于是拖 SatVal 方块（只改 S/V）松手后色块必然弹回原样；
    /// 拖色条换色相也会被重新解到 0.32 亮度线上，看上去「没变多少」。
    /// 覆盖表存得下 S/V，这条路才断得掉。
    /// </summary>
    internal struct TimelinePaletteOverride
    {
        internal float Hue;
        internal float Saturation;
        internal float Value;

        /// <summary>
        /// 饱和度和明度是不是作者给的。false = 只有色相，落地仍走亮度线。
        /// </summary>
        internal bool HasSaturationValue;
    }

    /// <summary>
    /// 用户对「某个事件类型用什么颜色」的覆盖。
    ///
    /// ## 为什么是字符串
    ///
    /// Main.Settings 是 ModSettings，走 XmlSerializer。这个类对集合字段一向只认
    /// 字符串（先例：FavoriteEases / FavoriteFilters / FavoriteMedia），
    /// Dictionary&lt;int,float&gt; 会直接抛
    /// 「There was an error reflecting type」。所以持久化形态是
    /// **一行一条覆盖**，换行分隔。行内是逗号分隔的两段或四段。
    ///
    /// ## 坏行怎么办
    ///
    /// 一条坏行不能让整份配置作废 —— 那是用户手改过设置文件之后的常态。
    /// 坏行跳过，好行照收。
    /// </summary>
    internal sealed class TimelinePaletteOverrides
    {
        private readonly Dictionary<int, TimelinePaletteOverride> entries =
            new Dictionary<int, TimelinePaletteOverride>();

        /// <summary>覆盖了多少个类型。</summary>
        internal int Count
        {
            get { return entries.Count; }
        }

        /// <summary>
        /// 设一个类型的色相（旧签名，落地仍走亮度线）。
        ///
        /// 调色盘走三参重载；这个是给「只想换色相」的地方和旧测试留的。
        /// </summary>
        internal void Set(int eventType, float hue)
        {
            TimelinePaletteOverride entry = new TimelinePaletteOverride();
            entry.Hue = Wrap(hue);
            entry.Saturation = 0f;
            entry.Value = 0f;
            entry.HasSaturationValue = false;
            entries[eventType] = entry;
        }

        /// <summary>
        /// 设一个类型的完整颜色。饱和度和明度会被夹到 [0,1]。
        ///
        /// **这是调色盘的提交口**：作者拖到什么色就存什么色，落地不再加工。
        /// </summary>
        internal void Set(int eventType, float hue, float saturation, float value)
        {
            TimelinePaletteOverride entry = new TimelinePaletteOverride();
            entry.Hue = Wrap(hue);
            entry.Saturation = Clamp01(saturation);
            entry.Value = Clamp01(value);
            entry.HasSaturationValue = true;
            entries[eventType] = entry;
        }

        /// <summary>取一个类型的覆盖色相；没有就返回 false。</summary>
        internal bool TryGet(int eventType, out float hue)
        {
            TimelinePaletteOverride entry;
            if (entries.TryGetValue(eventType, out entry))
            {
                hue = entry.Hue;
                return true;
            }

            hue = 0f;
            return false;
        }

        /// <summary>取一个类型的完整覆盖；没有就返回 false。</summary>
        internal bool TryGetOverride(int eventType, out TimelinePaletteOverride entry)
        {
            return entries.TryGetValue(eventType, out entry);
        }

        /// <summary>
        /// 删掉一个类型的覆盖，让它回到默认配色。
        ///
        /// **这是盘面上「恢复默认」按钮的落点。** 设置窗口那个「恢复默认配色」是整表清空，
        /// 为了一条覆盖把作者其它调整一起删掉不合理 —— 所以要有单条撤掉的入口。
        /// 返回 true 表示本来就有覆盖、真删掉了。
        /// </summary>
        internal bool Remove(int eventType)
        {
            return entries.Remove(eventType);
        }

        /// <summary>清空，用于「恢复默认」。</summary>
        internal void Clear()
        {
            entries.Clear();
        }

        /// <summary>
        /// 序列化成一行一条的换行分隔文本。按类型号排序，
        /// 这样同一份配置两次保存出来的字节一样（diff 干净）。
        ///
        /// 只有色相的条目写成 `17=0.25`，作者挑了整色的写成
        /// `17=0.25,0.62,0.8` —— 旧配置文件往返一次之后字节不变。
        /// </summary>
        internal string Serialize()
        {
            if (entries.Count == 0)
            {
                return string.Empty;
            }

            List<int> keys = new List<int>(entries.Keys);
            keys.Sort();

            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append('\n');
                }

                TimelinePaletteOverride entry = entries[keys[i]];
                builder.Append(keys[i].ToString(CultureInfo.InvariantCulture));
                builder.Append('=');
                builder.Append(entry.Hue.ToString("0.######", CultureInfo.InvariantCulture));
                // 只有作者真的挑了整色（三段）才写后两段。旧格式的行往返后
                // 字节必须一模一样，否则每次保存都会把用户的设置文件改一遍。
                if (entry.HasSaturationValue)
                {
                    builder.Append(',');
                    builder.Append(entry.Saturation.ToString("0.######", CultureInfo.InvariantCulture));
                    builder.Append(',');
                    builder.Append(entry.Value.ToString("0.######", CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// 从文本解析。支持两段式 `类型号=色相`（旧）与四段式
        /// `类型号=色相,饱和,明度`（调色盘写的整色）。
        ///
        /// **null 原样返回 null** —— 它表示「根本没有覆盖表」，
        /// 和「有一张空表」是两件事：前者走默认表，后者也是走默认表，
        /// 但调用方可以据此省掉一次查表。
        /// </summary>
        internal static TimelinePaletteOverrides Parse(string text)
        {
            if (text == null)
            {
                return null;
            }

            TimelinePaletteOverrides result = new TimelinePaletteOverrides();
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                int split = line.IndexOf('=');
                if (split <= 0 || split == line.Length - 1)
                {
                    continue;
                }

                int eventType;
                if (!int.TryParse(line.Substring(0, split).Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out eventType))
                {
                    continue;
                }

                string[] parts = line.Substring(split + 1).Split(',');
                if (parts.Length != 1 && parts.Length != 3)
                {
                    // 两段（写了色相和饱和却漏了明度）是半截数据，按坏行丢掉：
                    // 猜一个明度填进去只会让人以为配置生效了。
                    continue;
                }

                float hue;
                if (!float.TryParse(parts[0].Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out hue))
                {
                    continue;
                }

                // 越界的色相按坏行处理：3.7 灌进 HSV 会绕成一团，不如丢掉。
                if (float.IsNaN(hue) || float.IsInfinity(hue) || hue < 0f || hue >= 1f)
                {
                    continue;
                }

                if (parts.Length == 1)
                {
                    TimelinePaletteOverride single = new TimelinePaletteOverride();
                    single.Hue = hue;
                    single.Saturation = 0f;
                    single.Value = 0f;
                    single.HasSaturationValue = false;
                    result.entries[eventType] = single;
                    continue;
                }

                float saturation;
                float value;
                if (!float.TryParse(parts[1].Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out saturation)
                    || !float.TryParse(parts[2].Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out value))
                {
                    continue;
                }

                // 饱和/明度越界不丢行 —— 夹进 [0,1] 就行，那仍是作者的意思。
                // 只有 NaN / 无穷才是坏数据（float.TryParse 已经挡掉 "abc"，
                // 但 "nan"/"inf" 这种写法能过）。
                if (float.IsNaN(saturation) || float.IsInfinity(saturation)
                    || float.IsNaN(value) || float.IsInfinity(value))
                {
                    continue;
                }

                TimelinePaletteOverride entry = new TimelinePaletteOverride();
                entry.Hue = hue;
                entry.Saturation = Clamp01(saturation);
                entry.Value = Clamp01(value);
                entry.HasSaturationValue = true;
                result.entries[eventType] = entry;
            }

            return result;
        }

        private static float Wrap(float hue)
        {
            if (float.IsNaN(hue) || float.IsInfinity(hue))
            {
                return 0f;
            }

            float wrapped = hue - (float)Math.Floor(hue);
            return wrapped < 0f ? 0f : wrapped;
        }

        /// <summary>
        /// 夹到 [0,1]。
        ///
        /// 这里自带一份而不是调 `TimelineEventPalette.Clamp01`：那个是外部类
        /// 的私有实现，覆盖表不该为了这一个算术依赖它 —— 下面那个类以后换
        /// 实现也不会牵连到这里。
        /// </summary>
        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value <= 0f)
            {
                return 0f;
            }

            return value >= 1f ? 1f : value;
        }
    }

    /// <summary>
    /// 时间轴事件块的配色 —— 全工程唯一的「事件类型 → 颜色」口径。
    ///
    /// ## 为什么抽它
    ///
    /// 搬移前，这条链有三个问题，用户都能看见：
    ///
    ///   1. **同一泳道里不同类型看着一个色。** 色相是
    ///      「泳道基础色相 + 按类型 id 的黄金分割抖动 ±0.05」，
    ///      SetSpeed / Twirl / RecolorTrack 这类近邻 id 的偏移量差得极小，
    ///      落在同一个色相区间里就分不开了。用户原话是「拖了 RecolorTrack
    ///      结果跟旁边那个看不出区别」。
    ///   2. **块是不透明的。** 填充 a=1，格线和行线全被盖住，
    ///      想对齐时间只能靠数格子。用户要的是「能看见后面的线」。
    ///   3. **没有一个地方能改。** 色相表、亮度、饱和度全是
    ///      EditorTimelineView 里的 private const，改一个数要重新编译。
    ///
    /// 现在的做法：**高频/易混类型写死一张显式色相表**（20 个，两两至少隔 0.05
    /// —— 在 0.85 饱和 + 固定亮度下，0.05 是肉眼还能分开的下限），
    /// 其余类型按泳道锚点 + 黄金分割抖动兜底；填充默认 70% 不透明；
    /// 用户覆盖值存进 Main.Settings。
    ///
    /// ## 不依赖 Unity
    ///
    /// HSV→RGB、相对亮度、二分求解全在这里自己实现（UnityEngine.Color.HSVToRGB
    /// 和 Mathf 在测试工程里都没有）。算法逐行照抄 Unity 的实现，
    /// 保证换回来之后像素级一致 —— 见 TestEveryBlockSitsOnOneLuminanceLine。
    ///
    /// ## 亮度是解出来的，不是写死的
    ///
    /// HSV 的 V 不是感知亮度，同一个 V 下蓝紫天生比黄绿暗得多。所以流程是：
    /// 能提饱和就提饱和，提到该色相能达到目标亮度的上限为止（黄绿先撞上限），
    /// 剩下的靠 V 收。**这样每个家族都落在同一条亮度线上，色相各自又保住了。**
    /// 旧配色能并排看，靠的就是这条线；换配色不能把它弄丢。
    /// </summary>
    internal static class TimelineEventPalette
    {
        /// <summary>
        /// 块填充的默认不透明度。**0.7 是用户点名的那个数** ——
        /// 再低事件块发灰、看不清边界；再高后面的格线就透不出来。
        ///
        /// 注意画布那边 DrawBlocks 还会再乘一次「非 Active 块 0.45」，
        /// 所以一个被停用的事件块最终是 0.315 —— 这是有意的：
        /// 停用状态本来就该更淡。
        /// </summary>
        internal const float DefaultBlockAlpha = 0.70f;

        /// <summary>块的目标相对亮度（WCAG 口径）。六个家族并排看齐就靠它。</summary>
        internal const float BlockLuminance = 0.32f;

        /// <summary>块上文字的色相参考饱和度。</summary>
        internal const float LabelSaturation = 0.80f;

        /// <summary>块上文字的目标相对亮度。极深，压在块上才读得清。</summary>
        internal const float LabelLuminance = 0.020f;

        /// <summary>块的饱和度上限。超过这个数，某些色相会艳得刺眼。</summary>
        internal const float MaxBlockSaturation = 0.85f;

        /// <summary>二分求解的迭代次数。20 步已经收敛到 float 精度。</summary>
        private const int LuminanceSearchSteps = 20;

        /// <summary>
        /// 块色低于这个相对亮度就算「深块」。深块上的字必须改成浅色，
        /// 否则同色相的深字压在深块上读不出来。
        /// </summary>
        private const float DarkBlockLuminance = 0.15f;

        /// <summary>深块上的字用这个参考饱和度（再取和块色较小的那个）。</summary>
        private const float LightLabelSaturation = 0.40f;

        /// <summary>深块上的字的目标亮度 —— 明显亮过 DarkBlockLuminance。</summary>
        private const float LightLabelLuminance = 0.72f;

        /// <summary>
        /// 兜底（未列表类型）的抖动幅度。±0.05 —— 意思是同泳道的未列表类型
        /// 在锚点两侧散开，但**不会跑出这个泳道的家族色**。
        /// </summary>
        private const float FallbackHueJitter = 0.10f;

        /// <summary>
        /// 泳道锚点色相，下标 = 泳道号：
        /// 0 Camera, 1 Visual, 2 Decoration, 3 Audio, 4 Gameplay, 5 Other, 6 Track。
        ///
        /// **这张表不能重排。** 泳道枚举的数值顺序和它对位，
        /// 而且未列表类型的兜底色相全靠它。
        /// </summary>
        private static readonly float[] LaneAnchorHues =
        {
            0.53f, 0.72f, 0.42f, 0.94f, 0.10f, 0.58f, 0.26f
        };

        /// <summary>
        /// 显式色相表：**类型号 → 色相**。用类型号而不是枚举，是因为纯函数层
        /// 不能 using ADOFAI（那会把 Assembly-CSharp 拖进测试工程）。
        /// 类型号来自 LevelEventType，改动它的序号 = 改动这张表，两处必须一起看。
        ///
        /// ## 摆放原则
        ///
        /// 1. **两两至少隔 0.05。** 0.05 约 18 度，是 0.85 饱和、亮度 0.32 时
        ///    肉眼还能分开的下限。间隔小于它，并排的两个块就开始糊。
        /// 2. **同泳道里挨着排。** 同泳道的类型最容易混淆，所以先把它们摊开。
        /// 3. **一格不放的类型不占位。** SetSpeed / Twirl / Hide 这些不进时间轴
        ///    （TryClassify 返回 false），表里给它们留位置没有意义。
        ///
        /// ## 为什么不用哈希
        ///
        /// 哈希（黄金分割抖动）的问题是**相邻 id 的间距不可控**：
        /// 14 x 0.6180339 的小数部分是 0.652，15 x 0.6180339 是 0.270；
        /// 两者在色相环上绕回来只隔 0.382 —— 又因为抖动幅度只有 ±0.05，
        /// 实际落点是 0.26 与 0.27，**看着就是一个色**。写死才有
        /// 「相邻两个一定分开」这个保证。
        /// </summary>
        private static readonly Dictionary<int, float> ExplicitHues = new Dictionary<int, float>
        {
            { 17, 0.00f }, // RecolorTrack   —— 最常拖的一个，占正北
            { 30, 0.05f }, // PositionTrack
            { 15, 0.10f }, // ColorTrack
            { 34, 0.15f }, // SetHoldSound
            { 18, 0.20f }, // MoveTrack
            { 24, 0.25f }, // SetFilter
            { 14, 0.30f }, // ChangeTrack
            { 27, 0.35f }, // HallOfMirrors
            { 16, 0.40f }, // AnimateTrack
            { 32, 0.45f }, // Bloom
            { 21, 0.50f }, // SetText
            { 28, 0.55f }, // ShakeScreen
            { 20, 0.60f }, // AddText
            { 19, 0.65f }, // AddDecoration
            { 22, 0.70f }, // Flash
            { 29, 0.75f }, // MoveDecorations
            { 12, 0.80f }, // MoveCamera
            { 3,  0.85f }, // Checkpoint
            { 23, 0.95f }  // SetHitsound
        };

        /// <summary>
        /// 事件类型的色相（不含透明度）。
        ///
        /// 查找顺序：**用户覆盖 → 显式表 → 泳道锚点 + 抖动**。
        ///
        /// colourByType 为 false 时直接返回泳道锚点，同一泳道全一个色 ——
        /// 这是给「我只想看时间，不想看类型」的人留的开关。
        /// </summary>
        internal static float HueFor(int eventType, int lane, bool colourByType,
            TimelinePaletteOverrides overrides)
        {
            float hue;
            if (overrides != null && overrides.TryGet(eventType, out hue))
            {
                return hue;
            }

            if (!colourByType)
            {
                return AnchorFor(lane);
            }

            if (ExplicitHues.TryGetValue(eventType, out hue))
            {
                return hue;
            }

            // 兜底：锚点 + 黄金分割抖动。
            //
            // 类型号永远是非负的，取绝对值只是不想让负数 id（理论上不该有）
            // 把色相算飞。
            int id = eventType < 0 ? -eventType : eventType;
            float variation = Repeat(id * 0.6180339f, 1f);
            return Repeat(AnchorFor(lane) + (variation - 0.5f) * FallbackHueJitter, 1f);
        }

        /// <summary>
        /// 事件块的填充色。
        ///
        /// alpha 会被夹到 [0,1]；调用方传 DefaultBlockAlpha 就是用户要的 70%。
        /// 色相、饱和度、V 的求解过程见类头。
        /// </summary>
        internal static TimelinePaletteColor BlockColor(int eventType, int lane,
            bool colourByType, float alpha, TimelinePaletteOverrides overrides)
        {
            TimelinePaletteColor color;
            TimelinePaletteOverride full;
            if (overrides != null && overrides.TryGetOverride(eventType, out full)
                && full.HasSaturationValue)
            {
                // **作者挑了整色：原样落地，不再压回亮度线。**
                //
                // 之前这里对覆盖也只取色相、再按 0.32 亮度线重新解 S/V，
                // 于是「拖 SatVal 方块松手」必然弹回原色 —— 那是用户报的
                // 「松手后有回弹，颜色改不了」的直接成因。
                color = Hsv(full.Hue, full.Saturation, full.Value);
            }
            else
            {
                float hue = HueFor(eventType, lane, colourByType, overrides);
                float saturation = MaxBlockSaturation;

                // 饱和拉满到这个色相能到的亮度还不够，就退而求其次压饱和 ——
                // 黄绿这类先撞上限的色相，压饱和反而会变灰，所以只在不够亮时压。
                if (Luminance(Hsv(hue, saturation, 1f)) < BlockLuminance)
                {
                    saturation = SaturationForLuminance(hue, BlockLuminance);
                }

                float value = ValueForLuminance(hue, saturation, BlockLuminance);
                color = Hsv(hue, saturation, value);
            }

            color.A = Clamp01(alpha);
            return color;
        }

        /// <summary>
        /// 块上文字的颜色：同色相的深色。缓速曲线和选中描边也用这个。
        ///
        /// 也不写死一个深色，同样反解出来 —— 深色比浅色更受色相影响，
        /// 固定值会让某几个家族的字明显比别的浅。
        /// </summary>
        internal static TimelinePaletteColor LabelColor(int eventType, int lane,
            bool colourByType, TimelinePaletteOverrides overrides)
        {
            TimelinePaletteOverride full;
            if (overrides != null && overrides.TryGetOverride(eventType, out full)
                && full.HasSaturationValue)
            {
                // 作者挑的整色会把块压暗（黑、深蓝、暗红都是常见选择）。
                // 深块上再压一行更深的字，等于看不见 —— 那种情况下字改成
                // 同色相的浅色，靠亮度差读，不靠颜色差。
                float blockLuminance = RelativeLuminance(
                    Hsv(full.Hue, full.Saturation, full.Value));
                if (blockLuminance < DarkBlockLuminance)
                {
                    float labelSaturation = Math.Min(full.Saturation, LightLabelSaturation);
                    TimelinePaletteColor light = Hsv(full.Hue, labelSaturation,
                        ValueForLuminance(full.Hue, labelSaturation, LightLabelLuminance));
                    light.A = 1f;
                    return light;
                }
            }

            float hue = HueFor(eventType, lane, colourByType, overrides);
            TimelinePaletteColor color = Hsv(hue, LabelSaturation,
                ValueForLuminance(hue, LabelSaturation, LabelLuminance));
            color.A = 1f;
            return color;
        }

        /// <summary>
        /// sRGB 相对亮度（WCAG 那个定义）。
        ///
        /// 用它而不是 RGB 均值来给配色排序深浅：均值会把蓝色算得比实际亮得多，
        /// 几个家族就排不齐了。
        /// </summary>
        internal static float RelativeLuminance(TimelinePaletteColor color)
        {
            return 0.2126f * Linearize(color.R)
                + 0.7152f * Linearize(color.G)
                + 0.0722f * Linearize(color.B);
        }

        /// <summary>
        /// HSV → RGB，**逐行照抄 UnityEngine.Color.HSVToRGB**。
        ///
        /// 抄而不是调，是因为测试工程没有 UnityEngine；抄要保证换回来之后
        /// 一个像素都不差，所以连 H 的区间划分和 S 为 0 时返回 (V,V,V) 的特例都照搬。
        /// </summary>
        internal static TimelinePaletteColor Hsv(float h, float s, float v)
        {
            if (s <= 0f)
            {
                return new TimelinePaletteColor(v, v, v, 1f);
            }

            float hue = Repeat(h, 1f) * 6f;
            int sector = (int)Math.Floor(hue);
            if (sector > 5)
            {
                sector = 5;
            }

            float fraction = hue - sector;
            float p = v * (1f - s);
            float q = v * (1f - s * fraction);
            float t = v * (1f - s * (1f - fraction));

            switch (sector)
            {
                case 0:
                    return new TimelinePaletteColor(v, t, p, 1f);
                case 1:
                    return new TimelinePaletteColor(q, v, p, 1f);
                case 2:
                    return new TimelinePaletteColor(p, v, t, 1f);
                case 3:
                    return new TimelinePaletteColor(p, q, v, 1f);
                case 4:
                    return new TimelinePaletteColor(t, p, v, 1f);
                default:
                    return new TimelinePaletteColor(v, p, q, 1f);
            }
        }

        /// <summary>
        /// Mathf.Repeat 的复刻：t - floor(t / length) * length。
        ///
        /// 和取模不同，负数也返回 [0, length) 内的值（-0.3 → 0.7）。
        /// </summary>
        internal static float Repeat(float t, float length)
        {
            float wrapped = t - (float)Math.Floor(t / length) * length;
            return wrapped < 0f ? 0f : wrapped;
        }

        private static float AnchorFor(int lane)
        {
            if (lane < 0 || lane >= LaneAnchorHues.Length)
            {
                return LaneAnchorHues[5];
            }

            return LaneAnchorHues[lane];
        }

        /// <summary>
        /// 在给定饱和度下，二分出使相对亮度等于 target 的 V。
        ///
        /// 亮度随 V 单调递增，所以二分必定收敛。用迭代而不是解析解，
        /// 是因为相对亮度里夹了一段 sRGB 的幂函数，反解出来一样是近似值，还更难读。
        /// </summary>
        private static float ValueForLuminance(float hue, float saturation, float target)
        {
            float low = 0f;
            float high = 1f;
            for (int i = 0; i < LuminanceSearchSteps; i++)
            {
                float mid = (low + high) * 0.5f;
                if (Luminance(Hsv(hue, saturation, mid)) < target)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return (low + high) * 0.5f;
        }

        /// <summary>
        /// 使 HSV(hue, s, 1) 的相对亮度正好等于 target 的饱和度。
        ///
        /// 亮度随饱和度单调递减，同样二分。求出来的值可能超过上限，
        /// 那说明该色相本身够亮、不该再提饱和（黄绿一类），夹到上限是调用方的事。
        /// </summary>
        private static float SaturationForLuminance(float hue, float target)
        {
            float low = 0f;
            float high = 1f;
            for (int i = 0; i < LuminanceSearchSteps; i++)
            {
                float mid = (low + high) * 0.5f;
                if (Luminance(Hsv(hue, mid, 1f)) > target)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return (low + high) * 0.5f;
        }

        private static float Luminance(TimelinePaletteColor color)
        {
            return RelativeLuminance(color);
        }

        private static float Linearize(float channel)
        {
            return channel <= 0.04045f
                ? channel / 12.92f
                : (float)Math.Pow((channel + 0.055f) / 1.055f, 2.4);
        }

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value < 0f)
            {
                return 0f;
            }

            return value > 1f ? 1f : value;
        }
    }
}
