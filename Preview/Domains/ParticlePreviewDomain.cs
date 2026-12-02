using System.Collections.Generic;
using System.Text;
using ADOFAI;
using ADOFAI.FloorFX;
using DG.Tweening;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview.Domains
{
    /// <summary>
    /// 粒子装饰物：SetParticle 和 EmitParticle。
    ///
    /// AddParticle 事件本身在这里不用做事——编辑器在关卡加载时
    /// 就实例化了那些装饰物，跟游戏完全一样，所以它们
    /// 早就在屏上了。只有那两个会在某个时间点改变粒子系统的
    /// 事件类型需要求值。
    ///
    /// 原生效果动画了大约三十个属性，但这里只覆盖谱面
    /// 真正驱动的三个：targetMode（play/stop/clear）、simulationSpeed
    /// 和 EmitParticle.count。其余的在效果触发时由原来的 tween
    /// 应用，重新实现没人用的通道只是死重。
    ///
    /// targetMode 和 Emit 是一次性动作，而求值器是绝对时间的纯函数，
    /// 同一个时刻可能被反复调用。所以它们相对上一次
    /// 求值的时刻做边沿触发，否则拖动定位会每帧都
    /// 喷一发。
    /// </summary>
    internal sealed class ParticlePreviewDomain : IPreviewDomain, IHistoryResettable
    {
        private enum ParticleActionKind
        {
            TargetMode,
            SimulationSpeed,
            Emit
        }

        private sealed class ParticleAction : IPreviewTimedKeyframe
        {
            internal double StartTime;
            internal float Duration;
            internal Ease Ease;
            internal ParticleActionKind Kind;
            internal ParticlePlayMode Mode;
            internal float SimulationSpeed;
            internal int EmitCount;

            // 来源格和 tag，仅诊断用。
            internal int SourceFloor;
            internal string SourceTag;

            public double Start
            {
                get { return StartTime; }
            }
        }

        private sealed class DecoState
        {
            internal scrParticleDecoration Deco;
            internal string Tag;
            internal List<ParticleAction> Actions = new List<ParticleAction>();

            // 最近一次真正跑过的单次动作，这样它不会被重放。
            internal ParticleAction AppliedTargetMode;

            /// <summary>
            /// 上一次求值时这个系统是不是被装饰物域藏起来的。
            ///
            /// 用来抓住"重新被放出来"的那一帧：在隐藏状态下系统即使调过
            /// Play()，isPlaying 也可能报 true（标志置了位，但没有真正模拟），
            /// 光看 isPlaying 会以为"已经在播了"而不再启动，于是这个
            /// 发射器永远起不来。
            /// </summary>
            internal bool WasHidden;

            /// <summary>
            /// 这个装饰物的 `autoPlay` 还没来得及「烧掉」。
            ///
            /// 原版 `scrParticleDecoration.Update()`：
            ///
            ///     if (atStart) {
            ///         if (autoPlay &amp;&amp; !ADOBase.controller.paused) particleSystem.Play();
            ///         autoPlay = false;   // ← 不管播没播，无条件清掉
            ///     }
            ///
            /// **关键在最后那句是无条件的。**
            ///
            /// 这里踩过两次反方向的坑，都记在下面：
            ///
            /// 第一次：以为「编辑器和预览里 `paused` 恒为真，所以原版从不
            /// 自播」，于是这个闩一直保留、等物体第一次露面就补一次
            /// `Play()`。**补错了方向** —— 编辑模式下原版确实不播。
            ///
            /// 第二次：改读 `controller.paused` 想「跟着原版走」，结果
            /// AES 静态预览冻结原生时 `paused` 一直是 true，判据永远落到
            /// 「不播」，`测试1` 一颗都喷不出来（实测取证）。
            ///
            /// 现在的判据是 `scnEditor.playMode`：它把
            /// `pausedInPlayMode` 与 `controller.paused` 合成一个答案，
            /// 编辑模式为 false、播放态为 true。见 `ApplyAutoPlay`。
            ///
            /// `ViLLAGE OF CHRYSANTHEMUM` 那 20 件 `autoPlay=True`
            /// （`p4_tjsfud*` / `oe_ccccc`）曾经在预览 `t=0.000` 就被点着，
            /// 而原版编辑模式下同段画面是干净的 —— 那条献疑现在由
            /// 「编辑模式不自播」这条判据保住。
            /// </summary>
            internal bool AutoPlayPending;

            /// <summary>
            /// 作者写的 `autoPlay` 原值（不是闩）。
            ///
            /// `AutoPlayPending` 会被烧掉，烧掉之后就再也看不出「这件
            /// 谱面上写了 autoPlay」了 —— 而首次露面那一次判断之后，
            /// 后面还可能有别的地方要问「它到底是不是自播件」（比如
            /// 恢复隐藏再放出来的情况）。所以原值单独存一份。
            /// </summary>
            internal bool AutoPlay;

            /// <summary>
            /// 已经因为「这一刻没有任何 mode 动作」把它停了。
            ///
            /// 只是去重：`ApplyTargetMode` 每帧都会走，没这个标记就会
            /// 每帧 `Stop()` 一次。真正的判据是"当前没有动作"，
            /// 见那里的注释。
            /// </summary>
            internal bool ParticlesStoppedForNoAction;

            /// <summary>
            /// 最近一条已经炸过的 emit 事件。只用来挡"同一条事件重复炸"，
            /// 真正的触发条件是播放头跨过它的起始时刻（见 ApplyEmit）。
            /// </summary>
            internal ParticleAction EmittedLast;

            /// <summary>
            /// 上一帧这个粒子系统是不是在播。只给"出现/停止"探针用：
            /// 992/993 多出不该有的发射器时，靠它定位"是谁在那一刻点着的"。
            /// </summary>
            internal bool WasPlaying;

            /// <summary>
            /// 这个发射器刚被装饰物域放出来，启动要推迟到下一帧。
            ///
            /// 同一帧 `SetActive(true)` 之后立刻 `Play()` 不生效 ——
            /// 系统报 `isPlaying=True` 但 `particleCount` 恒为 0。
            /// 见 `ApplyTargetMode` 里 `justRevealed` 那段实测日志。
            /// </summary>
            internal bool RestartPending;
        }

        /// <summary>
        /// 判断"这一步是不是真的跨过了事件"允许的最大跨度（谱面秒）。
        ///
        /// 一帧能挪出这么多秒，说明用户在快拖或者直接跳位置，而不是在
        /// 一帧一帧地走过事件。那种情况下原生也不会补这次爆发——粒子早该散了。
        /// 和求值引擎自己识别"跳转"用的阈值保持一致。
        /// </summary>
        private const float EmitCrossingMaxStep = 0.25f;

        private readonly List<DecoState> states = new List<DecoState>();
        private int particleLogCount;

        // 上一次求值的时刻。用来察觉"向后拖动"——时间倒退说明用户在
        // 回拖定位，此时必须丢掉所有"已经应用过"的闩，否则向前重放时
        // 那些 Start 不会再跑一次。
        private float lastEvaluatedTime = float.NegativeInfinity;
        private int lastDirection;

        /// <summary>
        /// 丢掉所有"已经应用过"的闩，让播放头回拖之后能重新推导。
        ///
        /// **只清闩，不动粒子系统。**
        ///
        /// 粒子只有两种由谱面决定的状态：被事件触发（Start）、被事件停止
        /// （Stop/Clear）。**没有「重置」这第三种动作** —— 拖动播放头只是
        /// 把时间挪个位置，不该让已经在飞的粒子凭空消失或重新开始。
        /// 这里曾经每帧 `StopEmittingAndClear`（理由见 git 历史：
        /// 担心回拖后未来才该出现的粒子留在画面上），那条理由已被否决：
        /// 粒子按自己的 lifetime 自然消散，本来就是「已经发射过」的正确表现。
        ///
        /// 清掉闩之后，同一帧 `ApplyTargetMode` 会按当前时间重新推导：
        /// 事件范围内 → 启动（若已在播则保持不动），范围外 → 停止发射
        /// （`StopEmitting`，不抹掉已飞的）。
        /// </summary>
        private void ResetLatches()
        {
            for (int i = 0; i < states.Count; i++)
            {
                DecoState state = states[i];
                state.AppliedTargetMode = null;
                state.EmittedLast = null;
                // 时间倒回去了：这条发射器可能又回到"还没有任何动作"的状态，
                // 允许再停一次（见 ApplyTargetMode）。
                state.ParticlesStoppedForNoAction = false;
                // 清的时候系统刚被 Clear 过，下一次该启动；待办跟着作废，
                // 由"系统没在播"那条判据自然重新拉起来。
                state.RestartPending = false;
                // **自播闩要重新挂上。**
                //
                // 这个闩是一次性的（原版 `autoPlay` 烧掉就不管了），可
                // `ResetLatches` 刚刚把系统 `Clear` 成空的了。只清系统不重挂闩，
                // `ApplyTargetMode` 里那句 `if (state.AutoPlay) return;` 会一直
                // 放着它不管 —— 表现就是「拖一下播放头，再播就再也没有粒子」。
                // 原生拖动会重建装饰物对象，等于把 `autoPlay` 重新读一遍；
                // 这里等价的还原就是重挂闩。
                if (state.AutoPlay)
                {
                    state.AutoPlayPending = true;
                    state.WasHidden = false;
                }
                // **这里不再动系统状态。**
                //
                // 以前这里 `StopEmittingAndClear`，等于每次回拖都把整批粒子
                // 抹掉重来 —— 用户明确不要这个：粒子要么被事件触发、要么被
                // 事件停止，**没有「重置」这第三种动作**。拖动只是把播放头
                // 挪个位置，不该改变画面里已经存在的粒子。
                //
                // 清闩记就够了：下一帧 `ApplyTargetMode` 按当前时间重新推导
                // 该 Start 还是该 Stop，而已飞的粒子按自己的 lifetime 继续走。
            }
        }

        public string Name
        {
            get { return "Particle"; }
        }

        public void Analyze(PreviewTimelineContext context)
        {
            states.Clear();

            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null)
            {
                Main.Logger.Log("[StaticPreview/Particle] no decoration manager.");
                return;
            }

            Collect(context, manager, LevelEventType.SetParticle, ParticleActionKind.TargetMode);
            Collect(context, manager, LevelEventType.SetParticle, ParticleActionKind.SimulationSpeed);
            Collect(context, manager, LevelEventType.EmitParticle, ParticleActionKind.Emit);

            // 没有事件的粒子装饰物也要收进来——它们靠 autoPlay 自己起，
            // 而那个自动播放写在原生的 paused 闸之后，预览里永远不会发生。
            CollectAutoPlayDecorations(manager);

            int actionCount = 0;
            int withSystem = 0;
            int playing = 0;
            for (int i = 0; i < states.Count; i++)
            {
                PreviewStableSort.Sort(states[i].Actions,
                    (left, right) => left.Start.CompareTo(right.Start));
                actionCount += states[i].Actions.Count;
                if (states[i].Deco != null && states[i].Deco.particleSystem != null)
                {
                    withSystem++;
                    if (states[i].Deco.particleSystem.isPlaying)
                    {
                        playing++;
                    }
                }
            }

            Main.Logger.Log("[StaticPreview/Particle] analyzed " + actionCount
                + " actions over " + states.Count + " decorations; withSystem=" + withSystem
                + " alreadyPlaying=" + playing + ".");
        }

        private void Collect(PreviewTimelineContext context, scrDecorationManager manager,
            LevelEventType eventType, ParticleActionKind kind)
        {
            IList<PreviewEventSnapshot> events = context.GetEvents(eventType);
            for (int i = 0; i < events.Count; i++)
            {
                PreviewEventSnapshot levelEvent = events[i];
                bool hasSpeed = context.IsPropertyEnabled(levelEvent, "simulationSpeed");

                // 一个 SetParticle 事件一次带好几个通道；只给正在
                // 收集的那个通道建动作，谱面没碰过的通道就跳过。
                // 那个通道就保持不动。
                var action = new ParticleAction
                {
                    StartTime = context.GetEventStartTime(levelEvent),
                    Duration = context.GetEventDuration(levelEvent),
                    Ease = context.GetEase(levelEvent),
                    Kind = kind,
                    SourceFloor = levelEvent.Floor,
                    SourceTag = context.GetValue(levelEvent, "tag", string.Empty)
                };

                switch (kind)
                {
                    case ParticleActionKind.TargetMode:
                        if (!context.IsPropertyEnabled(levelEvent, "targetMode"))
                        {
                            continue;
                        }
                        action.Mode = context.GetValue(levelEvent, "targetMode", ParticlePlayMode.Start);
                        break;
                    case ParticleActionKind.SimulationSpeed:
                        if (!hasSpeed)
                        {
                            continue;
                        }
                        // 原生 ffxSetParticlePlus.Decode 直接赋这个原值：
                        //   simulationSpeed = evnt.GetFloat("simulationSpeed");
                        // 只有装饰物自己的 decode 才除以 100。对事件值也做缩放
                        // 让每个事件驱动的速度都小了 100 倍。
                        action.SimulationSpeed = context.GetValue(levelEvent, "simulationSpeed", 100f);
                        break;
                    case ParticleActionKind.Emit:
                        action.EmitCount = context.GetValue(levelEvent, "count", 0);
                        break;
                }

                foreach (scrParticleDecoration dec in ResolveTargets(context, manager, levelEvent))
                {
                    DecoState state = GetOrCreateState(dec);
                    state.Actions.Add(action);
                }
            }
        }

        /// <summary>
        /// 把声明了 `autoPlay` 的粒子装饰物登记下来，好让
        /// <see cref="ApplyAutoPlay"/> 按原版时机把这个闩**烧掉**。
        ///
        /// 走 `allDecorations` 而不是 `GetTaggedDecorations`：自动播放和 tag
        /// 无关，每个粒子装饰物都有自己的 `autoPlay` 标记。
        ///
        /// **这里不播任何东西。** 原版在编辑器里（`paused` 为真）同样不播 ——
        /// 详见 `AutoPlayPending` 与 `ApplyAutoPlay` 的注释。
        /// </summary>
        private void CollectAutoPlayDecorations(scrDecorationManager manager)
        {
            List<scrDecoration> all = manager.allDecorations;
            if (all == null)
            {
                return;
            }

            int autoPlayCount = 0;
            for (int i = 0; i < all.Count; i++)
            {
                scrParticleDecoration particle = all[i] as scrParticleDecoration;
                if (particle == null)
                {
                    continue;
                }

                DecoState state = GetOrCreateState(particle);
                LevelEvent source = particle.sourceLevelEvent;
                if (source == null)
                {
                    continue;
                }

                try
                {
                    if (source.GetBool("autoPlay"))
                    {
                        state.AutoPlayPending = true;
                        state.AutoPlay = true;
                        autoPlayCount++;
                    }
                }
                catch
                {
                    // 没声明 autoPlay 的装饰物读不出这个键，跳过即可。
                }
            }

            if (autoPlayCount > 0)
            {
                Main.Logger.Log("[StaticPreview/Particle] " + autoPlayCount
                    + " decorations declare autoPlay; they will self-start on their"
                    + " first reveal unless the controller is paused at that moment.");
            }
        }

        private static IEnumerable<scrParticleDecoration> ResolveTargets(
            PreviewTimelineContext context, scrDecorationManager manager,
            PreviewEventSnapshot levelEvent)
        {
            string tag = context.GetValue(levelEvent, "tag", string.Empty);
            if (string.IsNullOrEmpty(tag))
            {
                yield break;
            }

            string[] tags = tag.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (tags.Length == 0)
            {
                yield break;
            }

            foreach (scrDecoration decoration in manager.GetTaggedDecorations(tags))
            {
                scrParticleDecoration particle = decoration as scrParticleDecoration;
                if (particle != null)
                {
                    yield return particle;
                }
            }
        }

        private DecoState GetOrCreateState(scrParticleDecoration deco)
        {
            for (int i = 0; i < states.Count; i++)
            {
                if (states[i].Deco == deco)
                {
                    return states[i];
                }
            }

            var state = new DecoState { Deco = deco, Tag = TagOf(deco) };
            states.Add(state);
            return state;
        }

        /// <summary>
        /// 装饰物作者写的 tag 列表，仅诊断用。
        /// </summary>
        private static string TagOf(scrParticleDecoration deco)
        {
            scrDecoration decoration = deco;
            LevelEvent source = decoration == null ? null : decoration.sourceLevelEvent;
            if (source == null)
            {
                return "?";
            }

            try
            {
                return source.GetString("tag");
            }
            catch
            {
                return "?";
            }
        }

        public void Evaluate(PreviewEvaluationFrame frame)
        {
            float time = frame.Time;

            // 上一帧的播放头时刻。Emit 要靠它判断"这一步是不是真的跨过了事件"，
            // 所以必须在下面把 lastEvaluatedTime 覆盖掉之前取出来。
            float previousTime = lastEvaluatedTime;

            // 时间方向翻转 = 用户在回拖定位。
            //
            // 必须清掉所有"这个动作已经跑过了"的闩。闩记的是"我跑过"，
            // 不是"系统现在是什么状态"；而回拖时装饰物域会把手里的装饰物
            // 藏起来（SetVisible(false) 对粒子装饰物就是 SetActive(false)），
            // 系统实际已经停了。不清闩的话，向前重放时这里认为
            // "Start 早就跑过了"而不动手，粒子再也回不来。
            //
            // 只在**翻转的那一帧**清，不是每个后退帧都清：持续回拖时
            // 每帧都清会让 StartFresh 每帧重跑一遍，粒子系统被反复重启。
            int direction = time > lastEvaluatedTime ? 1 : (time < lastEvaluatedTime ? -1 : 0);
            if (direction == -1 && lastDirection == 1)
            {
                ResetLatches();
            }
            if (direction != 0)
            {
                lastDirection = direction;
            }
            lastEvaluatedTime = time;

            for (int i = 0; i < states.Count; i++)
            {
                DecoState state = states[i];
                if (state.Deco == null)
                {
                    continue;
                }

                ParticleAction currentSpeed = null;
                ParticleAction previousSpeed = null;
                ParticleAction currentMode = null;
                ParticleAction currentEmit = null;

                for (int j = 0; j < state.Actions.Count; j++)
                {
                    ParticleAction action = state.Actions[j];
                    if (action.Start > time)
                    {
                        break;
                    }

                    if (action.Kind == ParticleActionKind.SimulationSpeed)
                    {
                        previousSpeed = currentSpeed;
                        currentSpeed = action;
                    }
                    else if (action.Kind == ParticleActionKind.TargetMode)
                    {
                        currentMode = action;
                    }
                    else
                    {
                        currentEmit = action;
                    }
                }

                ApplyAutoPlay(state);
                ApplyTargetMode(state, currentMode, time);
                ApplySimulationSpeed(state, previousSpeed, currentSpeed, time);
                ApplyEmit(state, currentEmit, previousTime, time);

                // **粒子不受 `Time.timeScale` 影响，永远按真实时间跑。**
                //
                // 拖动播放头时桥那层把 `timeScale` 设成 0 冻结原生循环，
                // 播放头停在某一格时同样是 0。粒子系统默认跟随缩放时间，
                // 于是整批发射器被冻在半空 —— 用户看到的就是「一拖就定住」。
                // 粒子是纯表现层，不参与任何判定，跟着真实时间走才符合观感。
                //
                // 写在这里而不是 `StartFresh` 里：这条要覆盖**每一个**发射器，
                // 包括那些从来没被 Start 事件碰过的（autoPlay 件、只由
                // EmitParticle 驱动的一次性爆发件）。这是唯一的写入点。
                ParticleSystem liveSystem = state.Deco.particleSystem;
                if (liveSystem != null)
                {
                    KeepSimulating(liveSystem);
                }
                // 探针：播放状态跳变（起 / 停）各记一行。
                //
                // 992/993 那种"多出来的发射器"，本质就是某个系统在那一刻
                // 由停变播。记下当时的 tag、时间、当前生效的 mode 动作、
                // autoPlay 还挂没挂 —— 三者能直接指认是谁点着的。
                ParticleSystem probeSystem = state.Deco == null ? null : state.Deco.particleSystem;
                if (probeSystem != null && Main.Logger != null
                    && Main.Settings != null && Main.Settings.VerboseDiagnostics)
                {
                    bool playing = probeSystem.isPlaying;
                    if (playing != state.WasPlaying)
                    {
                        state.WasPlaying = playing;
                        ParticleAction applied = state.AppliedTargetMode;
                        Main.Logger.Log("[粒子出现] tag=" + state.Tag
                            + " t=" + time.ToString("0.000")
                            + " playing=" + playing
                            + " active=" + probeSystem.gameObject.activeSelf
                            + " 域内可见=" + state.Deco.GetVisible()
                            + " 事件visible=" + state.Deco.sourceLevelEvent.visible
                            + " mode=" + (applied == null ? "-" : applied.Mode.ToString())
                            + " 事件格=" + (applied == null ? "-" : applied.SourceFloor.ToString())
                            + " 事件时间=" + (applied == null ? "-" : applied.StartTime.ToString("0.000"))
                            + " autoPlay待播=" + state.AutoPlayPending + ".");
                    }
                }
            }

            // 粒子对拍探针：与原生模式输出同一格式（见 ParticleProbe）。
            ParticleProbe.Tick("AES", time);
        }

        /// <summary>
        /// 发射器第一次露面时该不该自己起来。
        ///
        /// 与游戏悬停机制对照：`scrParticleDecoration` 在每帧更新里，
        /// 如果「还没起过」，就检查谱面写的 `autoPlay` 与当时的暂停状态；
        /// 两个条件都满足才起，然后**不管起没起**都把这个一次性机会用掉。
        ///
        /// 我们的预览没有那套「每帧更新」，所以自己维护一个等价的一次性闩
        /// （`AutoPlayPending`），在系统第一次处于激活状态时判断一次。
        ///
        /// **以前这里一律不播。** 理由是「编辑器里 `paused` 恒为真，
        /// 原生也不会播」。这条假设对原生成立，但对**预览**不适用：
        /// 原生进播放模式时会把 `paused` 置回 false（`scnGame.cs:1586`），
        /// 而 AES 冻结原生时 `paused` 一直是 true，只置 `pausedInPlayMode`。
        /// 于是照 `paused` 判一发，`测试1` 这种只靠 autoPlay 的发射器
        /// 在预览里一颗也喷不出来。
        ///
        /// 判据换成 `scnEditor.playMode`（它把两种状态合成一个答案），
        /// 细节见下面的注释。编辑模式下静默，播放态下自播。
        /// </summary>
        private static void ApplyAutoPlay(DecoState state)
        {
            if (!state.AutoPlayPending)
            {
                return;
            }

            ParticleSystem system = state.Deco == null ? null : state.Deco.particleSystem;
            if (system == null)
            {
                return;
            }

            // 还没露面就先不动：原生同样是在物体激活时才跑那一帧更新。
            if (!system.gameObject.activeSelf)
            {
                return;
            }

            // 这个一次性机会用掉了，无论下面播没播 —— 与原生「无条件清掉」
            // 的语义一致：它只会在第一次露面那一帧判断一次。
            state.AutoPlayPending = false;

            // **判据是 `scnEditor.playMode`，不是 `controller.paused`。**
            //
            // 原生 `Update()` 读的确实是 `paused`，但那个值只在**原生自己**
            // 进入播放模式时才是 false（`scnGame.cs:1586`
            // `scrController2.paused = false;`）。AES 的静态预览刻意让
            // `paused` 保持 true（原生循环被冻结），只把
            // `pausedInPlayMode` 置真 —— 于是读 `paused` 必然落到
            // 「暂停中不播」那一支，`测试1` 这种只有 autoPlay 的发射器
            // 一颗也喷不出来。
            //
            // 实测取证（`测试1`，只一条 `AddParticle autoPlay:true`）：
            //     paused=True pausedInPlay=True playMode=True tScale=1
            //     active=True emission启用=True isPlaying=False
            //
            // `playMode` 是编辑器自己合成的「现在是播放态」的答案
            // （`scnEditor.cs:1065`：暂停中看 `pausedInPlayMode`，
            // 否则看 `!paused`），三种进入方式都对：
            //   · 编辑模式           → false → 不播（与原版一致）
            //   · 原版播放模式       → true  → 播
            //   · AES 冻结中的预览   → true  → 播（预览演的就是播放态画面）
            scnEditor editorNow = scnEditor.instance;
            bool playModeNow = editorNow != null && editorNow.playMode;
            if (!playModeNow)
            {
                // 编辑模式就是原生的「不播」那一支。
                return;
            }

            // 谱面写了 autoPlay 的才自播；没写的（该字段为 false）保持静默。
            if (!state.AutoPlay)
            {
                return;
            }

            KeepSimulating(system);
            system.Play();
            state.WasHidden = false;
            state.ParticlesStoppedForNoAction = false;
        }

        /// <summary>
        /// 让粒子系统不受 `Time.timeScale` 影响。
        ///
        /// 拖动播放头时 `EditorPlaybackBridge.ApplyPausedState` 会把
        /// `Time.timeScale` 设成 0（冻结原生循环）。粒子系统默认跟随缩放时间，
        /// 于是整个发射器被冻在半空 —— 表现就是「一拖就定住，拖着看是静止的」。
        ///
        /// 粒子是纯表现层、没有物理参与，不受暂停影响才是和画面一致的做法。
        /// `ParticlePreviewHost`（粒子参数面板的实时预览）早就这么设了。
        /// </summary>
        private static void KeepSimulating(ParticleSystem system)
        {
            ParticleSystem.MainModule main = system.main;
            if (!main.useUnscaledTime)
            {
                main.useUnscaledTime = true;
            }
        }

        /// <summary>
        /// 应用当前活跃的 targetMode 动作。
        ///
        /// 每帧重跑同一个动作会让发射持续重启，
        /// 所以正常只应用一次。Start 是例外：如果
        /// 系统实际上没在播放，那么这个动作必须重跑，不管
        /// 记住的标记是什么。向后拖动定位会让装饰物事件把物体
        /// 藏起来（SetVisible 映射到 SetActive），那会停止并清空系统，
        /// 而标记还指向那个 Start——于是向前重放时看到一个已停止的
        /// 系统和一个对得上的标记，粒子就再也回不来了。
        /// </summary>
        private void ApplyTargetMode(DecoState state, ParticleAction current, float time)
        {
            if (current == null)
            {
                // **写了 `autoPlay` 的发射器不归这里管。**
                //
                // 它的起停只由 `ApplyAutoPlay` 那一次判断决定：谱面既没有
                // `SetParticle` 去启动它，也没有 `SetParticle` 去停止它，
                // 那么"没有 mode 动作"对它来说完全正常 —— 它本来就该一直喷。
                // 不排除的话，下面那支会把刚自播起来的系统每帧 `Stop()` 掉，
                // 表现就是「原版一直在发射，AES 一颗粒子都没有」。
                //
                // 反过来，写了 `autoPlay` 但**又有** `SetParticle Stop/Clear`
                // 的谱面不受影响：那些事件的 `current` 不为 null，走正常分支。
                if (state.AutoPlay)
                {
                    return;
                }

                // **没有任何 mode 动作作用在这一刻 = 这个发射器必须静默。**
                //
                // 原版的粒子只有两条启动路径：`SetParticle Start`，或者
                // `autoPlay`（编辑器里被 `paused` 挡掉、且标志会被烧掉）。
                // 两者都没有的发射器，在原版编辑器里就是停着的。
                //
                // 以前这里直接 `return`，等于"不管它"——只要别的地方把它点着了，
                // 就再没人负责让它停下，画面上于是多出一堆本该 1800 格才登场的
                // 粒子。在这里收口：没动作就停。
                //
                // **只停发射，不抹掉已飞的粒子。**
                //
                // 这里曾经用 `StopEmittingAndClear`：理由是「从事件之后回拖到
                // 事件之前，在飞的那批本不该存在」。那条已按用户的明确要求
                // 否决 —— 粒子没有「重置」这第三种动作，要么被事件触发、
                // 要么被事件停止。回拖只是挪时间，已经在飞的按 lifetime
                // 自己消散，这就是「发射过」的正确表现。
                //
                // 判据 `AppliedTargetMode != null` 保留：它只用来决定
                // 要不要把闩归零（让下一次 Start 能重跑），不影响系统状态。
                ParticleSystem idle = state.Deco.particleSystem;
                if (idle != null && idle.isPlaying)
                {
                    idle.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                }
                state.AppliedTargetMode = null;
                state.ParticlesStoppedForNoAction = true;
                return;
            }

            // 之后一旦真有动作作用，允许下一次"无动作"再停一回。
            state.ParticlesStoppedForNoAction = false;

            ParticleSystem system = state.Deco.particleSystem;
            if (system == null)
            {
                return;
            }

            bool alreadyApplied = state.AppliedTargetMode == current;

            // 回拖到"这个动作生效之前"：闩必须作废。
            //
            // 闩记的是"我跑过这个动作"，而现在时间已经退到它之前了，
            // 装饰物域把系统藏了起来。只靠"时间倒退的那一帧清闩"不够——
            // 拖动可能是从更早的位置朝这个动作前进的，那样根本没有
            // 倒退的那一帧。这里按时间判断，两个方向都覆盖。
            if (alreadyApplied && time < current.StartTime)
            {
                state.AppliedTargetMode = null;
                alreadyApplied = false;
            }

            // 系统没在播（或被藏起来了）时，Start 必须重跑，不管闩记着什么。
            //
            // 但**不能**顺手把它 SetActive(true)——那是装饰物域的职责。
            // 谱面会让一个 MoveDecorations visible:false 把一批粒子装饰物
            // 连同它们的 tag 一起藏掉（本谱 2106 格正是如此，藏的是
            // 1947 格 SetParticle Start 起来的那两个）。装饰物域把
            // GameObject 关掉，这里如果每帧再给它打开，两边就每帧
            // 打一次架、净结果是粒子常亮——用户看到的就是"该关的
            // 发射器没关"。
            //
            // 这里只承认"藏"这个事实：系统被关着就不再重复 Start，
            // 等装饰物域把它放出来（visible 重新为真）时再重新播。
            bool hidden = !system.gameObject.activeSelf;

            // 刚刚从隐藏变回可见：必须强制重启一次。
            //
            // 在隐藏状态下系统即使调过 Play()，isPlaying 也可能报 true——
            // 标志置了位但没有真正模拟。直接看 isPlaying 会得出
            // "已经在播了"的结论而跳过启动，这个发射器就再也起不来了。
            // 所以用"上一帧还藏着"这个事实来判定，比任何标志都可靠。
            bool justRevealed = state.WasHidden && !hidden;
            state.WasHidden = hidden;

            // **刚被放出来的那一帧不要立刻启动 —— 推迟一帧。**
            //
            // 实测（Chroma 2833 的 `sed_starlgtwavf`，逐帧判定探针）：
            //
            //     t=212.566 变化 justRevealed=True  isPlaying=False needsRestart=True → StartFresh
            //     t=212.566 变化 justRevealed=False isPlaying=True  needsRestart=False
            //     t=211.535 脉搏    justRevealed=False isPlaying=True  needsRestart=False  n=0
            //     t=210.456 脉搏 ...                                                 n=0
            //     t=209.363 脉搏 ...                                                 n=0
            //     t=208.283 脉搏 ...                                                 n=0
            //     t=207.174 脉搏 ...                                                 n=0     ← 5 秒一颗粒子都没有
            //
            // 同一帧 `Play()` 之后 `isPlaying` 立刻变 True，但系统**不模拟**：
            // `particleCount` 五秒内恒为 0。而 `needsRestart` 之后是 False，
            // 所以不会再重试 —— 这个发射器整段静默，直到下一次时间跳跃清闩。
            //
            // 对照同一会话里另一段（退出隐藏之后再启动，非 reveal 路径）：
            //
            //     t=208.120 脉搏 n=40   t=209.128 n=59   t=210.128 n=60
            //
            // 同一个 `StartFresh`、同一份事件参数，唯一差别就是**系统是不是
            // 刚被 `SetActive(true)`**。所以推迟一帧，让 Play() 落在系统已经
            // 激活并完成一次初始化之后。
            //
            // 这一帧不启动，也不留下"已应用"以外的任何状态：`RestartPending`
            // 会在下一帧把 `needsRestart` 拉起来。
            if (justRevealed)
            {
                state.RestartPending = true;
                state.AppliedTargetMode = current;
                return;
            }

            bool needsRestart = current.Mode == ParticlePlayMode.Start
                && !hidden
                && (state.RestartPending || !system.isPlaying);

            if (alreadyApplied && !needsRestart)
            {
                return;
            }
            if (hidden)
            {
                // 系统被装饰物域藏着。记下这个动作已经"处理过"，
                // 免得每帧重进这个分支；等它被放出来时 needsRestart
                // 会自然成立，Start 会重新跑。
                state.AppliedTargetMode = current;
                return;
            }

            state.AppliedTargetMode = current;
            // 走到这里就是要真启动了，待办清掉。
            state.RestartPending = false;

            switch (current.Mode)
            {
                case ParticlePlayMode.Start:
                    // 复用游戏自己的重新初始化，而不是裸调 Play()。
                    // ResetParticle 会停止并清空系统，把它的时间倒回，
                    // 重设随机种子，并从来源事件重写那约 25 个属性
                    // （duration、loop、颜色、尺寸、生命周期、形状、速度、发射
                    // 率……）。参考预览器在 Start 上做的正是这些。
                    // 只调 Play() 会留下上一轮的粒子，并让系统
                    // 停在陈旧设置上，于是喷发不断累积。
                    StartFresh(state.Deco, system);
                    break;
                case ParticlePlayMode.Stop:
                    system.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                    break;
                case ParticlePlayMode.Clear:
                    system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    break;
            }

            // 在动作之后记日志，这样状态反映的是实际应用的结果；
            // 放在之前的话，一个未激活的系统永远读成 active=False，哪怕
            // 处理器刚刚把它打开。
            // 只记报告粒子缺陷的那几个格，而且上限放宽，这样
            // 谱面开头的事件挤不掉真正有意思的那些。
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics
                && current.SourceFloor >= 700 && particleLogCount < 200)
            {
                particleLogCount++;
                ParticleSystem.MainModule main = system.main;
                ParticleSystem.EmissionModule emission = system.emission;
                Main.Logger.Log("[ParticleMode] f" + current.SourceFloor
                    + " tag=" + current.SourceTag
                    + " mode=" + current.Mode
                    + " t=" + time.ToString("0.000")
                    + " start=" + current.StartTime.ToString("0.000")
                    + " playing=" + system.isPlaying
                    + " count=" + system.particleCount
                    + " max=" + main.maxParticles
                    + " rate=" + emission.rateOverTime.constantMax.ToString("0.0")
                    + " loop=" + main.loop
                    + " active=" + system.gameObject.activeInHierarchy
                    + " rndEnabled=" + (system.GetComponent<ParticleSystemRenderer>() != null
                        && system.GetComponent<ParticleSystemRenderer>().enabled)
                    + " pos=" + system.transform.position.x.ToString("0.0") + ","
                    + system.transform.position.y.ToString("0.0")
                    + " scale=" + system.transform.lossyScale.x.ToString("0.000") + ","
                    + system.transform.lossyScale.y.ToString("0.000")
                    + " startSize=" + main.startSize.constantMax.ToString("0.000")
                    + " camOrtho=" + (scrCamera.instance == null || scrCamera.instance.camobj == null
                        ? -1f
                        : scrCamera.instance.camobj.orthographicSize).ToString("0.0") + ".");
            }
        }

        /// <summary>
        /// 应用一条 `SetParticle Start`。
        ///
        /// **只 `Play()`，不 `ResetParticle`。**
        ///
        /// 原生就只是 `Play()`（`AdobeAI.FloorFX/ffxSetParticlePlus.cs:117`）：
        ///
        ///     case ParticlePlayMode.Start: particleSystem.Play(); break;
        ///
        /// `ResetParticle` 只在装饰物 `Setup` 里调用一次
        /// （`scrDecoration.cs:912`），也就是对象被**创建**的时候；
        /// 播放过程中按 Start 从不重置系统。
        ///
        /// 这里以前每次 Start 都调 `ResetParticle(restart:true)`，它内部是
        /// `StopEmittingAndClear` + `time=0` + 重设随机种子 + 重写 25 个属性。
        /// 后果：播放时钟每抖一下（实测回退量 0.001～0.209 秒）方向翻转、
        /// 清闩、重跑 Start，整批粒子就被清空重来 —— 用户看到的就是
        /// 「播一会重置一下，播一会又重置」。而原生在同一时刻只是
        /// `Play()` 一个已经在播的系统，等于什么都不做。
        /// </summary>
        private static void StartFresh(scrParticleDecoration deco, ParticleSystem system)
        {
            // 只处理"系统存在但不播"的情况。
            //
            // 以前这里还会 SetActive(true)——那是**越权**：可见性归装饰物域
            // （它按 MoveDecorations 的 visible 调 SetVisible，对粒子装饰物
            // 就是 SetActive）。两个域都去动同一个开关，就会每帧打架，
            // 表现为"该关的发射器关不掉"。这里不再碰激活状态，
            // 调用方已经确认过系统是活的。
            // **不调 `ResetParticle`。** 原生只在装饰物 `Setup`（对象创建）时
            // 调它（`scrDecoration.cs:912`），播放中按 Start 只 `Play()`。
            // 重置会清空已经在飞的粒子并把时间倒回 0，播放时钟每抖一下
            // 就重来一次 —— 那正是「播一会重置一下」的来源。
            //
            // 发射形状的尺寸仍然要补一次：`Setup` 之后没有任何人写过
            // 它，求值器这边会在装饰物透明/隐藏时跳过 `SetScale` 剔除，
            // 于是 100 倍大的发射面留了下来（详见历史注释）。
            deco.SetScale(deco.scaleVec);
            deco.SetRotation(deco.rotAngle);

            // 原生的 Start 就是这一句。
            system.Play();
        }

        /// <summary>
        /// tween 驱动的通道：装饰物存一个普通乘数，每次 update
        /// 把它应用到系统上，所以写入插值后的值就够了。
        /// </summary>
        private static void ApplySimulationSpeed(DecoState state, ParticleAction previous,
            ParticleAction current, float time)
        {
            if (current == null)
            {
                return;
            }

            float from = previous == null ? 1f : previous.SimulationSpeed;
            float ratio = current.Duration <= 0f
                ? 1f
                : Mathf.Clamp01((time - (float)current.StartTime) / current.Duration);
            float value = PreviewEase.EasedValue(from, current.SimulationSpeed, ratio, current.Ease);
            if (!Mathf.Approximately(state.Deco.simulationSpeed, value))
            {
                state.Deco.simulationSpeed = value;
            }
        }

        /// <summary>
        /// 触发当前这条 emit 事件，规则只有一条：**播放头一步一步跨过它的起始时刻**。
        ///
        /// 原生的 EmitParticle 是个一次性事件——`ffxEmitParticlePlus.StartEffect`
        /// 只做一件事：对每个 tag 命中的粒子装饰物调一次
        /// `particleSystem.Emit(count)`。它没有 duration、没有"持续喷"的语义，
        /// 谱面里这条事件的字段也只有 tag / count / eventTag。
        ///
        /// 以前这里挂了两条额外的重复规则，都会让已经炸过的发射器再炸一次：
        ///
        ///   ① 同一条事件"已经活跃了一阵子、又有一秒没触发过"就重来一次
        ///      （墙钟时间 1 秒 + 谱面时间在事件起点后 1 秒内）。人停在事件附近
        ///      看画面，一秒后就是平地一声雷。
        ///   ② 回拖会 `ResetLatches()` 把 `EmittedLast` 清空，而这里只看
        ///      "闩是空的、且现在在事件之后"——于是回拖一点点再往前，
        ///      所有已经炸过的发射器会在**当前这个位置**同时补炸一次，
        ///      看起来就是"在后面突然又炸了"。
        ///
        /// 现在只按跨过判定：`previousTime < 起点 <= time`。回拖到事件之前
        /// 会把闩清掉，再往前跨过时自然会重炸；停在事件之后则一概不补。
        /// 另外要求这一步的跨度不超过 <see cref="EmitCrossingMaxStep"/>：
        /// 拖得飞快、或者直接跳到事件之后，原生也不会补这一次爆发
        /// （粒子早该散了），补了反而是凭空多一炸。
        /// </summary>
        private void ApplyEmit(DecoState state, ParticleAction current, float previousTime, float time)
        {
            // 回到事件之前：清闩，下次再跨过时重新炸。
            if (current == null)
            {
                state.EmittedLast = null;
                return;
            }

            if (state.EmittedLast == current)
            {
                return;
            }

            state.EmittedLast = current;

            bool crossed = previousTime < (float)current.StartTime && (float)current.StartTime <= time;
            bool stepIsContiguous = time - previousTime <= EmitCrossingMaxStep;
            if (!crossed || !stepIsContiguous)
            {
                return;
            }

            ParticleSystem system = state.Deco.particleSystem;
            if (system != null && current.EmitCount > 0)
            {
                system.Emit(current.EmitCount);
            }

            // 探针：每次真的补了一次爆发都记一行，用来核对"同一事件只炸一次"。
            if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                Main.Logger.Log("[ParticleEmit] f" + current.SourceFloor
                    + " tag=" + current.SourceTag
                    + " count=" + current.EmitCount
                    + " start=" + current.StartTime.ToString("0.000")
                    + " prev=" + previousTime.ToString("0.000")
                    + " t=" + time.ToString("0.000")
                    + " deco=" + (state.Deco == null ? "?" : state.Deco.name)
                    + ".");
            }
        }

        /// <summary>
        /// 播放头跳转（快拖 / 瞬间点击）时引擎回调：历史作废的**同一套**处理。
        ///
        /// 没有这一条时，「跳回事件之前」全靠 `Evaluate` 里那行
        /// `direction == -1 &amp;&amp; lastDirection == 1` 才触发。而 `Evaluate`
        /// 记的 `lastEvaluatedTime` 是**上一次被求值的时间** —— 跳转那一帧
        /// 求值器会先在原地跑一遍（同一个时间，direction 记 0），落点那一帧
        /// 才出现 -1。那两帧之间装饰物域有可能已经按落点重算、粒子已经
        /// 发出来了，于是「拖回去还很亮」。
        ///
        /// 引擎的跳转判定（`HistoryJumpSeconds`，一帧挪出 0.25 秒以上）
        /// 比这里只靠方向翻转更早、更可靠：一帧挪得那么远就是跳转，
        /// 不需要等方向翻转。
        /// </summary>
        public void ResetHistory()
        {
            ResetLatches();
            lastEvaluatedTime = float.NegativeInfinity;
            lastDirection = 0;
        }

        public void EndSession()
        {
            states.Clear();
        }
    }
}
