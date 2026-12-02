using System.Text;
using ADOFAI;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview
{
    /// <summary>
    /// 粒子对拍探针：**求值器模式与原生播放模式输出同一格式**，
    /// 两边各跑一次就能逐项比对。
    ///
    /// 与 `[粒子出现]` 那条探针的分工：
    ///
    ///   · `[粒子出现]` 只记"播放状态跳变"，用来指认是谁点着了；
    ///   · 这一条按固定间隔输出**全部有存在感的粒子装饰物**的完整状态
    ///     （位置 / 缩放 / 可见 / 透明度 / 粒子数 / 发射速率 / 空间），
    ///     用来定位"某一格之后多出来一批粒子"到底是哪个参数开始不一样。
    ///
    /// 只输出"有存在感"的：激活的，或者虽然停了但场里还有粒子。
    /// 全部输出会把日志淹掉（这条谱面几十个发射器）。
    ///
    /// 开关是**详细诊断**（`VerboseDiagnostics`，设置 → 开发者），默认关。
    /// 它每 0.5 秒输出几十行，长期开着会把日志刷满，所以不挂在
    /// 常用的「装饰物探针」上。
    /// </summary>
    internal static class ParticleProbe
    {
        /// <summary>输出间隔（场景秒）。0.5 秒足够看出跃变，又不会刷屏。</summary>
        private const float Interval = 0.5f;

        // **两种模式各自记账。**
        //
        // 同一帧里 UMM 的 `OnUpdate` 会先输出 NATIVE，随后求值器的
        // `Evaluate` 再调 AES —— 共用一份"本帧已输出"的标记，
        // 后者会被前者的守卫挡掉，AES 那一半数据永远出不来。
        private static int lastNativeFrame = -1;
        private static int lastAesFrame = -1;

        /// <summary>
        /// 上一次输出的**真实**时间。
        ///
        /// **不能用场景时间做节流。** 播放头停住时 `songposition_minusi`
        /// 不再变化，差值恒为 0，永远小于间隔 —— 探针会彻底静默，
        /// 而"停在某格看状态"恰恰是最需要的场景。
        /// </summary>
        private static float lastNativeRealtime = float.NegativeInfinity;
        private static float lastAesRealtime = float.NegativeInfinity;

        /// <summary>
        /// 采样一次。`mode` 是 `AES` 或 `NATIVE`，原样写进日志前缀。
        /// </summary>
        internal static void Tick(string mode, float sceneTime)
        {
            if (Main.Settings == null || !Main.Settings.VerboseDiagnostics)
            {
                return;
            }
            bool aes = mode == "AES";
            if (aes ? Time.frameCount == lastAesFrame : Time.frameCount == lastNativeFrame)
            {
                return;
            }
            float realtime = Time.realtimeSinceStartup;
            if (aes
                ? realtime - lastAesRealtime < Interval
                : realtime - lastNativeRealtime < Interval)
            {
                return;
            }

            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null)
            {
                Main.Logger.Log("[PP][" + mode + "] t=" + sceneTime.ToString("F2")
                    + " summary manager=null.");
                return;
            }

            if (aes)
            {
                lastAesFrame = Time.frameCount;
                lastAesRealtime = realtime;
            }
            else
            {
                lastNativeFrame = Time.frameCount;
                lastNativeRealtime = realtime;
            }

            StringBuilder sb = new StringBuilder(8192);
            int emitted = 0;
            int particleDecorations = 0;

            for (int i = 0; i < manager.allDecorations.Count; i++)
            {
                scrParticleDecoration deco = manager.allDecorations[i] as scrParticleDecoration;
                if (deco == null || deco.particleSystem == null)
                {
                    continue;
                }

                ParticleSystem system = deco.particleSystem;
                bool active = system.gameObject.activeSelf;
                particleDecorations++;

                LevelEvent source = deco.sourceLevelEvent;
                string tag = "-";
                int floor = -1;
                bool autoPlay = false;
                if (source != null)
                {
                    try
                    {
                        string rawTag = source.GetString("tag");
                        if (!string.IsNullOrEmpty(rawTag))
                        {
                            tag = rawTag;
                        }
                        floor = source.floor;
                        autoPlay = source.GetBool("autoPlay");
                    }
                    catch
                    {
                        // 缺字段的装饰物按默认值输出即可，不影响对比。
                    }
                }

                Transform transform = system.transform;
                ParticleSystem.MainModule main = system.main;
                ParticleSystem.EmissionModule emission = system.emission;
                Vector3 position = transform.position;
                Vector3 scale = transform.lossyScale;

                sb.Append("[PP][").Append(mode).Append("] t=")
                  .Append(sceneTime.ToString("F2"))
                  .Append(" tag=").Append(tag)
                  .Append(" fl=").Append(floor)
                  .Append(" act=").Append(active ? 1 : 0)
                  .Append(" play=").Append(system.isPlaying ? 1 : 0)
                  .Append(" emit=").Append(system.isEmitting ? 1 : 0)
                  .Append(" cnt=").Append(system.particleCount)
                  .Append(" pos=").Append(position.x.ToString("F2"))
                  .Append(',').Append(position.y.ToString("F2"))
                  .Append(" scl=").Append(scale.x.ToString("F2"))
                  .Append(',').Append(scale.y.ToString("F2"))
                  .Append(" sim=").Append(
                      main.simulationSpace == ParticleSystemSimulationSpace.World ? "W" : "L")
                  .Append(" loop=").Append(main.loop ? 1 : 0)
                  .Append(" life=").Append(main.startLifetime.constant.ToString("F2"))
                  .Append(" rate=").Append(emission.rateOverTime.constant.ToString("F1"))
                  .Append(" vis=").Append(deco.GetVisible() ? 1 : 0)
                  .Append(" op=").Append(deco.opacity.ToString("F2"))
                  .Append(" ap=").Append(autoPlay ? 1 : 0)
                  .Append('\n');
                emitted++;
            }

            // **汇总行总是输出。** 没有它，"探针根本没被调用"和
            // "调用了但一个粒子装饰物都没拿到"分不清 —— 这两种情况
            // 在日志里都表现为零条 `[PP]`。
            Main.Logger.Log("[PP][" + mode + "] t=" + sceneTime.ToString("F2")
                + " summary decos=" + manager.allDecorations.Count
                + " particles=" + particleDecorations
                + " emitted=" + emitted + ".");

            if (emitted == 0)
            {
                return;
            }

            Main.Logger.Log(sb.ToString().TrimEnd('\n'));
        }

        /// <summary>
        /// 从 mod 的每帧回调采样原生那一路。
        ///
        /// **为什么需要这个入口**：`EditorPlaybackBridge.TickPreview` 只在
        /// 工作台可见时被调（`EditorStudioOverlay` 里 `!visible` 直接 return），
        /// 而全屏预览时工作台是隐藏的 —— 那条路一个字节都出不来。
        /// UMM 的 `ModEntry.OnUpdate` 与 UI 可见性无关，才是可靠的每帧入口。
        ///
        /// 求值器接管时跳过（那时由 `ParticlePreviewDomain.Evaluate` 输出 AES 行），
        /// 编辑器和主菜单里也跳过（没有播放就没有对比价值）。
        /// </summary>
        internal static void TickFromConductor()
        {
            if (Main.Settings == null || !Main.Settings.VerboseDiagnostics)
            {
                return;
            }
            if (scnEditor.instance == null)
            {
                return;
            }
            scrConductor conductor = scrConductor.instance;
            if (conductor == null || conductor.song == null)
            {
                return;
            }

            // **不要求"正在播放"，也不跳过求值器接管期。**
            //
            // 播放头停在某格观察粒子状态正是最需要的场景，而那时
            // `song.isPlaying` 为假。跳过求值器接管期则会漏掉
            // 「模型认为该播、组件实际没播」这种分歧 —— 那恰恰是要查的。
            // 两份数据同时在日志里，差别本身就是答案。
            Tick("NATIVE", (float)conductor.songposition_minusi);
        }

        /// <summary>丢弃节流状态，让下一次 `Tick` 立刻输出。</summary>
        internal static void Reset()
        {
            lastNativeFrame = -1;
            lastAesFrame = -1;
            lastNativeRealtime = float.NegativeInfinity;
            lastAesRealtime = float.NegativeInfinity;
        }
    }
}
