using System.Collections.Generic;
using ADOFAI;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview.Domains
{
    /// <summary>
    /// 把「球已经踩过的格」点亮。
    ///
    /// 为什么需要：轨道的辉度（glow）**不是由 glowMultiplier 决定显示与否的**。
    /// scrFloor.Start() 里算过一次：
    ///
    ///     active = tileFlashStyle == AlwaysOn
    ///           || (hasLit && tileFlashStyle != AlwaysBlack);
    ///     topGlow.gameObject.SetActive(active);
    ///
    /// 而格子刚建出来时 hasLit 是 false，所以辉度精灵默认是关着的；
    /// 之后只有 LightUp() 会把 hasLit 置位并重新打开它——那是
    /// 球落到这一格上时调的。
    ///
    /// 求值器驱动了球的位置，却没走过这条路，于是预览里没有任何格
    /// 是「已点亮」的，glowMultiplier 写得再对也没东西去渲染——
    /// 表现就是「重新设置轨道颜色里的辉度完全没生效」。
    ///
    /// **只做到「点亮」为止，不调 SetToRandomColor()。** LightUp() 里
    /// 紧跟的那句会给格子随机上色，那是原版踩格子时的效果；
    /// 在这里跑会和 RecolorTrack 求出来的颜色打架。
    /// </summary>
    internal sealed class LightedTrackPreviewDomain : IPreviewDomain
    {
        public string Name
        {
            get { return "LightedTrack"; }
        }

        private PreviewTimelineContext context;
        private int floorCount;

        // 上一帧点亮到哪一格。只在它变化时处理两端之间的差，
        // 不每帧扫全部格——谱面动辄几千格。
        private int litThrough = -1;

        // 每个已点亮格上一次写下去的辉光 alpha。用来跳过没变的写入：
        // Unity 对「被动过的对象」要付一次延迟处理成本，而这一层要扫
        // 几千格，不比较就是每帧几千次 setter。
        private float[] appliedGlowAlpha = new float[0];
        private bool[] appliedGlowValid = new bool[0];

        public void Analyze(PreviewTimelineContext source)
        {
            context = source;
            floorCount = source == null ? 0 : source.Floors.Count;
            litThrough = -1;
            appliedGlowAlpha = new float[floorCount];
            appliedGlowValid = new bool[floorCount];
        }

        public void Evaluate(PreviewEvaluationFrame frame)
        {
            if (context == null || floorCount == 0)
            {
                return;
            }

            int target = Mathf.Clamp(context.FindFloorAtOrBefore(frame.Time), -1, floorCount - 1);
            if (target != litThrough)
            {
                if (target > litThrough)
                {
                    for (int i = Mathf.Max(0, litThrough + 1); i <= target; i++)
                    {
                        SetLit(i, true);
                    }
                }
                else
                {
                    for (int i = litThrough; i > target; i--)
                    {
                        SetLit(i, false);
                    }
                }
                litThrough = target;
            }

            // **颜色每帧都要刷一遍。**
            //
            // `opacity` / `glowMultiplier` 是随时间变的（MoveTrack 的透明度、
            // RecolorTrack 的辉度），只在「点亮范围变了」的那一刻写一次，
            // 之后整段都会停在旧 alpha 上 —— 正是 832 格那段辉度忽亮忽暗、
            // 且整段偏亮的原因。
            //
            // 代价是每条已点亮格一次 float 比较：没变就跳过，不碰 Unity 对象。
            // 已点亮范围最多到播放头所在格，几千次比较在整帧预算里可以忽略。
            //
            // **`glowMultiplier` 会晚一帧。** 本域在 `RecolorTrackPreviewDomain`
            // 之前跑（注册顺序决定的），所以这里读到的是上一帧它写的值。
            // 165fps 下一帧的滞后看不出来，不值得为它调换注册顺序 ——
            // 那个顺序是刻意的（辉光对象要先开，Recolor 才有时序基础）。
            RefreshGlowColors();
        }

        /// <summary>
        /// 把已点亮范围内的辉光 alpha 对齐到当前 `opacity × glowMultiplier`。
        /// 只写变化了的那些 —— Unity 对「被动过的对象」按对象数收费。
        /// </summary>
        private void RefreshGlowColors()
        {
            int end = Mathf.Min(litThrough, floorCount - 1);
            for (int i = 0; i <= end; i++)
            {
                scrFloor floor = context.GetFloorBinding(i);
                if (floor == null || floor.topGlow == null
                    || !floor.topGlow.gameObject.activeSelf)
                {
                    continue;
                }

                float alpha = Mathf.Max(0f, floor.opacity * floor.glowMultiplier * 0.8f);
                if (i < appliedGlowValid.Length && appliedGlowValid[i]
                    && Mathf.Abs(appliedGlowAlpha[i] - alpha) <= 0.0005f)
                {
                    continue;
                }

                floor.topGlow.color = new Color(1f, 1f, 1f, alpha);
                if (i < appliedGlowAlpha.Length)
                {
                    appliedGlowAlpha[i] = alpha;
                    appliedGlowValid[i] = true;
                }
            }
        }

        /// <summary>
        /// 复现 LightUp() 里点亮那一段（跳过着色）。反向着走时熄灭。
        /// </summary>
        private void SetLit(int floorIndex, bool lit)
        {
            scrFloor floor = floorIndex >= 0 && floorIndex < floorCount
                ? context.GetFloorBinding(floorIndex)
                : null;
            if (floor == null)
            {
                return;
            }

            floor.hasLit = lit;
            if (floorIndex >= 0 && floorIndex < appliedGlowValid.Length)
            {
                appliedGlowValid[floorIndex] = false;
            }

            scrVfx vfx = scrVfx.instance;
            if (vfx == null)
            {
                return;
            }

            // 与原版 Start() 里那条判定保持一致：AlwaysBlack 是「永不发光」，
            // MoveToTopLayer 走的是另一条（改排序层，不动辉度精灵）。
            bool glowAllowed = vfx.tileFlashStyle != TileFlashStyle.AlwaysBlack
                && vfx.tileFlashStyle != TileFlashStyle.MoveToTopLayer
                && !floor.disableGlow;

            bool active = glowAllowed
                && (lit || vfx.tileFlashStyle == TileFlashStyle.AlwaysOn);

            if (floor.topGlow != null && floor.topGlow.gameObject.activeSelf != active)
            {
                floor.topGlow.gameObject.SetActive(active);
            }
            if (floor.bottomGlow != null && floor.bottomGlow.gameObject.activeSelf != active)
            {
                floor.bottomGlow.gameObject.SetActive(active);
            }

            // **颜色也要写，不能只开关对象。**
            //
            // 原版 `scrFloor.LateUpdate` 是唯一给 `topGlow.color` 赋值的地方
            // （`scrFloor.cs:1342` / `:1362`）：
            //
            //     if (isFading)            { ... topGlow.color = new Color(1,1,1, opacity*glowMultiplier*0.8f); }
            //     else if (isChangingGlowMult) { topGlow.color = ... 同一个式子 }
            //
            // **是 `else if`** —— 两者都不成立时一个字节都不写。而预览里那
            // 两个条件基本不成立：格子的 `opacity` / `glowMultiplier` 都是
            // 求值器直接赋值的，`LateUpdate` 里上一次的 `opacityLastFrame`
            // 早就被追平了。于是 `topGlow.color` 停在**预制体默认值**
            // （白、alpha≈1）或者某个过去时刻的值 —— 前者整段过亮。
            //
            // 原版不会暴露这个问题，因为它还有一条兜底：球落地时
            // `LightUp() → SetToRandomColor()`，末尾夹一次
            //     topGlow.color = topGlow.color.WithAlpha(Min(color.a, renderer.color.a))
            // （`scrFloor.cs:1520`）。而预览里那条兜底被两个独立原因掐掉：
            //   · `PropagateOnBeat` 要求 `controller.enabled && !paused`，预览把
            //     `controller.enabled` 关了，所以格的 `OnBeat` 一次都不跑；
            //   · `SetToRandomColor` 第一句是 `if (dontChangeMySprite) return;`，
            //     而 `dontChangeMySprite` 被 `SetOpacity → TweenOpacity`（`scrFloor.cs:1722`）
            //     **无条件置位**，只有重建地板时的 `Reset()` 才清 —— 预览不重建地板。
            //
            // 所以颜色所有权收进本域：每次点亮/熄灭都按原版那个式子算一遍。
            // `opacity` 由 `NativeBackedTrackDomain` 写、`glowMultiplier` 由
            // `RecolorTrackPreviewDomain` 写，两个都是求值器自己的值，所以
            // 这里仍然是时间的纯函数，不读场景、不跨帧记状态。
            //
            // 熄灭时也写：alpha 归零，下次重新点亮时不会闪一下旧值。
            WriteGlowColor(floor, active);
        }

        /// <summary>
        /// 按原版式子写 `topGlow.color`。
        ///
        /// 公式逐字取自 `scrFloor.cs:1342`：
        ///     new Color(1f, 1f, 1f, opacity * glowMultiplier * 0.8f)
        ///
        /// **不夹紧上限**：作者用 `glow` 超过 100 让辉光饱和是合法写法，
        /// 和轨道 `opacity` 那一批是同一类「原版本来就没有上限」的量。
        /// 只挡负数。
        /// </summary>
        private static void WriteGlowColor(scrFloor floor, bool active)
        {
            if (floor == null || floor.topGlow == null)
            {
                return;
            }

            float alpha = active
                ? Mathf.Max(0f, floor.opacity * floor.glowMultiplier * 0.8f)
                : 0f;
            floor.topGlow.color = new Color(1f, 1f, 1f, alpha);
        }

        public void EndSession()
        {
            context = null;
            floorCount = 0;
            litThrough = -1;
            appliedGlowAlpha = new float[0];
            appliedGlowValid = new bool[0];
        }
    }
}
