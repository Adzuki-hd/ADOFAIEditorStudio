using System;
using System.Collections.Generic;
using ADOFAI;
using DG.Tweening;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview
{
    internal sealed class PreviewTimelineContext
    {
        /// <summary>
        /// TimeVerify 的总开关，默认关。
        ///
        /// 它是查「事件时间解析」bug 的一次性工具，不是常驻诊断，所以
        /// 不跟 VerboseDiagnostics 共用开关——总闸一开，它就在每次重建里
        /// 多跑 1.1 万次比较加一条同步日志。要复查那个 bug 时，
        /// 连同 Settings.xml 的 VerboseDiagnostics 一起打开即可。
        /// </summary>
        private const bool EnableTimeVerify = false;

        private static readonly PreviewEventSnapshot[] EmptyEvents = new PreviewEventSnapshot[0];
        private readonly Dictionary<LevelEventType, List<PreviewEventSnapshot>> eventsByType =
            new Dictionary<LevelEventType, List<PreviewEventSnapshot>>();
        private readonly PreviewFloorSnapshot[] floors;
        private readonly scrFloor[] floorBindings;

        /// <summary>
        /// 快照建立那一刻，装饰物管理器里**组件对象**的绑定。
        ///
        /// **为什么必须存这份：** 下面那几个 `eventCount` / `decorationCount` /
        /// 签名检查看的都是 `LevelEvent` —— 而原生 `scnEditor.UpdateDecorationObjects()`
        /// （`refreshDecSprites`、设置页 `affectsPath`、`EnableEvent` 那条
        /// `ApplyEventsToFloors` 都会触发）是
        /// `decManager.ClearDecorations()` + 每件 `CreateDecoration()`：
        /// **所有 `scrDecoration` 组件被销毁再新建一遍，`LevelEvent` 一个没变。**
        /// 而 `DecorationCorePreviewDomain` 把组件引用缓存在自己的 `state` 里，
        /// 于是重建之后整层装饰物不再被驱动，停在作者创建值上 ——
        /// 绝大多数装饰物创建时是 `opacity: 0` / `scale: 0` / `visible: false`，
        /// 画面上就是「装饰物全部没了」，而轨道、滤镜（别的域）照常。
        /// 只有一次重新 Analyze 才能恢复，这就是「删掉一个事件又好了」。
        /// </summary>
        private readonly scrDecoration[] decorationBindings;
        // 按格预算好的计时表，用不可变的谱面数据构建一次，
        // 之后从不重读实时场景：SetSpeed 运行期间 conductor.bpm 会变，
        // 实时推导时间会把后面每个事件都挪位。
        private readonly float[] floorBpm;
        private readonly double[] floorTravelAngle;
        private readonly int eventCount;
        private readonly int decorationCount;
        private readonly int eventSignature;
        private readonly int decorationSignature;

        /// <summary>
        /// 原版烘焙好的事件起始时间（`ffxPlusBase.startTime`），按源事件分组。
        ///
        /// **为什么不再自己算**：原生 `ApplyEventsToFloors` 已经把每个事件
        /// （含 `RepeatEvents` 的每个副本）变成格上的效果组件，`SetStartTime`
        /// 按它那套 `bpm × speed` 烤好了绝对秒数。求值器再用
        /// `levelData.bpm × floor.speed` 重算一次，只要有一处折算和原版不同，
        /// 就会差出零点几秒 —— 实测（NeruNeru-Chan travels to the Luminous
        /// Stars，916 格）一条 `RepeatEvents` 副本因此落到 1093 的
        /// `visible: false` 之后 0.14 秒，把已经藏掉的光斑又放回画面。
        ///
        /// 能对上原版效果对象的事件一律直接用烘焙值；对不上的
        /// （`AddDecoration`、`Pause` 这类不产生效果的）保留公式结果。
        /// 目前只对 `MoveDecorations` 启用：它的可见性/不透明度是"最后一条
        /// 已开始事件说了算"，对几十分之一秒的偏差最敏感，而其他域先保持
        /// 现有行为，避免一次改动波及全部通道。
        /// </summary>
        private readonly Dictionary<LevelEvent, List<double>> bakedStartTimes
            = new Dictionary<LevelEvent, List<double>>();

        /// <summary>每个源事件已经消费了几个烘焙值（与 `plusEffects` 的顺序对齐）。</summary>
        private readonly Dictionary<LevelEvent, int> bakedStartCursor
            = new Dictionary<LevelEvent, int>();

        internal PreviewTimelineContext(scnEditor editor)
        {
            Editor = editor;
            EditorInstanceId = editor.GetInstanceID();

            // 【临时探针·重建耗时】把构造函数拆成五段计时。
            //
            // 实测一次重建里「上下文快照」要 545~573ms，而它内部到底
            // 是格快照慢、事件索引慢、还是签名慢，光看总数分不出来。
            // 这里只在构造时写一行日志（一次重建一行）。
            long ctxStart = System.Diagnostics.Stopwatch.GetTimestamp();

            floorBindings = editor.floors == null ? new scrFloor[0] : editor.floors.ToArray();
            decorationBindings = BindDecorations();
            floors = new PreviewFloorSnapshot[floorBindings.Length];
            for (int i = 0; i < floorBindings.Length; i++)
            {
                floors[i] = new PreviewFloorSnapshot(floorBindings[i], i);
            }
            long afterFloors = System.Diagnostics.Stopwatch.GetTimestamp();

            scrController controller = scrController.instance;
            TileSize = controller == null ? 1f : controller.tileSize;



            // 事件时间是按谱面基准 BPM 定义的，不是按实时的
            // conductor 读数。SetSpeed 事件跑起来时 conductor.bpm 会变，
            // 而它并不是原生 SetStartTime 当初烤入起始时间时用的值，
            // 所以在这里读它会让任何变速之后的事件时间都偏移。
            LevelData levelData = scnGame.instance == null ? null : scnGame.instance.levelData;
            BaseBpm = levelData != null && levelData.bpm > 0f
                ? levelData.bpm
                : (scrConductor.instance != null && scrConductor.instance.bpm > 0f
                    ? scrConductor.instance.bpm
                    : 100f);

            // 计时表只建一次。下面每个事件时间都读这些
            // 数组，而不是从场景重新算。
            floorBpm = new float[floors.Length];
            floorTravelAngle = new double[floors.Length];
            for (int i = 0; i < floors.Length; i++)
            {
                PreviewFloorSnapshot floor = floors[i];
                float speed = floor.Speed <= 0f ? 1f : floor.Speed;
                floorBpm[i] = Mathf.Max(0.001f, BaseBpm * speed);
                floorTravelAngle[i] = floorBpm[i] * 3d
                    * (floor.NextEntryTime - floor.EntryTime);
            }

            // 原版烘焙的起始时间要在建索引之前收齐 —— 事件快照会直接用它。
            CollectBakedStartTimes(editor.floors);

            int sequence = 0;
            long afterTables = System.Diagnostics.Stopwatch.GetTimestamp();
            AddEventsToIndex(editor.events, ref sequence);
            long afterEvents = System.Diagnostics.Stopwatch.GetTimestamp();
            AddEventsToIndex(editor.decorations, ref sequence);
            long afterDecorations = System.Diagnostics.Stopwatch.GetTimestamp();
            eventCount = editor.events == null ? 0 : editor.events.Count;
            decorationCount = editor.decorations == null ? 0 : editor.decorations.Count;
            eventSignature = ComputeSourceSignature(editor.events);
            decorationSignature = ComputeSourceSignature(editor.decorations);
            long afterSignatures = System.Diagnostics.Stopwatch.GetTimestamp();

            Main.Logger.Log("[RebuildCost] 上下文分解 格=" + MsBetween(ctxStart, afterFloors)
                + "ms 计时表=" + MsBetween(afterFloors, afterTables)
                + "ms 事件=" + MsBetween(afterTables, afterEvents)
                + "ms 装饰=" + MsBetween(afterEvents, afterDecorations)
                + "ms 签名=" + MsBetween(afterDecorations, afterSignatures)
                + "ms 合计=" + MsBetween(ctxStart, afterSignatures) + "ms");

            // 0 格是倒计时格。原生 FirstFloorAngleSetup 把
            // 行星放在 pi * (0.5 - adjustedCountdownTicks) 处，而不是格的
            // 进入角，在这张谱面上两者差了半圈。这里读一次，
            // 好让行星预览能对上原生的开场姿态。
            scrConductor conductor = scrConductor.instance;
            AdjustedCountdownTicks = conductor == null ? 0f : conductor.adjustedCountdownTicks;

            // **纯诊断，默认不跑。** 这段每次重建都要做 1.1 万次比较
            // （实测 compared=11597），末尾还无条件写一条日志——UMM 的
            // Logger 内部是同步 Console.WriteLine，等于一次同步 I/O。
            // 它还报出 mismatched=8903（77% 不匹配），可能指向一个真实的
            // 时间解析 bug，但尚未确认；原始证据已由取证留档
            // （取证-TimeVerify留档-2026-10-28.md）。将来要查那个 bug 时，
            // 把下面的 EnableTimeVerify 改成 true 即可复现。
            //
            // 2026-10-31 起它有自己的开关，不再挂在 VerboseDiagnostics 上。
            // 原因：VerboseDiagnostics 是看帧率诊断（[诊断] 行、逐域耗时）
            // 的总闸，而 TimeVerify 是查时间解析 bug 的一次性工具，两者
            // 用途无关。它跟着总闸走，就会在查拖动卡顿时被顺带打开——
            // 实测这次拖一次要重建 3 次，等于白付 3 遍 1.1 万次比较。
            if (EnableTimeVerify && Main.Settings != null && Main.Settings.VerboseDiagnostics)
            {
                VerifyEventTimesAgainstNative(editor);
            }
        }

        /// <summary>把两个 Stopwatch 时间戳之差换算成毫秒（【临时探针】用）。</summary>
        private static string MsBetween(long from, long to)
        {
            return ((to - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency)
                .ToString("0.0");
        }

        internal scnEditor Editor { get; private set; }
        internal int EditorInstanceId { get; private set; }
        internal float TileSize { get; private set; }
        internal float BaseBpm { get; private set; }
        internal float AdjustedCountdownTicks { get; private set; }
        internal int FloorCount { get { return floors.Length; } }
        internal IList<PreviewFloorSnapshot> Floors { get { return floors; } }

        internal bool MatchesCurrentEditor()
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.GetInstanceID() != EditorInstanceId
                || editor.floors == null || editor.floors.Count != floorBindings.Length
                || (editor.events == null ? 0 : editor.events.Count) != eventCount
                || (editor.decorations == null ? 0 : editor.decorations.Count) != decorationCount)
            {
                return false;
            }

            // **装饰物组件也要对账，而且必须排在格的早退之前。**
            //
            // 上面那三个数量/签名检查看的全是 `LevelEvent`，它们看不出
            // 「事件没动、组件被整批换掉」—— 而原生重建装饰物正是这种情况
            // （见 `decorationBindings` 的说明）。这条一旦漏掉，
            // `DecorationCore` 域会一直握着已销毁的组件引用，整层装饰物停摆。
            if (!DecorationBindingsMatch(out int decoBindCached, out int decoBindLive))
            {
                LogDecorationBindingLost(decoBindCached, decoBindLive);
                return false;
            }

            // 格引用扫描是增量的，不是一次扫完。
            //
            // scrFloor 是 UnityEngine.Object，所以每个 `!=` 都会进原生代码做
            // 已销毁对象检查。走完 3516 个格实测 7.2ms，比所有
            // 预览域加起来还多，单它就超过一个 165fps 的整帧。
            // 把扫描并进内容哈希所在的同一个 15 帧槽位只是把开销挪了个地方：
            // 毛刺变成 7.2ms + 1.7ms 一起出现，对它落到的那一帧来说
            // 比摊开更糟。
            //
            // 每帧只查一个有界的切片只要约 0.15ms，几个零点几秒内
            // 仍然能走完整张谱面，所以一个换了格但没改数量的编辑
            // 照样能及时抓到，且没有任何一帧要付全部代价。
            // 上面的数量检查每帧都跑，所以增删——常见的
            // 编辑——仍然立刻可见。
            if (floorBindings.Length == 0)
            {
                return true;
            }

            if (floorCheckCursor >= floorBindings.Length)
            {
                floorCheckCursor = 0;
            }
            int floorCheckEnd = Mathf.Min(floorCheckCursor + FloorChecksPerFrame, floorBindings.Length);
            for (int i = floorCheckCursor; i < floorCheckEnd; i++)
            {
                if (editor.floors[i] != floorBindings[i])
                {
                    return false;
                }
            }

            bool sweptWholeChart = floorCheckEnd >= floorBindings.Length;
            floorCheckCursor = sweptWholeChart ? 0 : floorCheckEnd;

            // 内容哈希是唯一能抓住「数量不变、格引用也不变」这种编辑的
            // 检查，但它要走遍每个事件的每个字段并对字符串值做哈希，
            // 而 .NET 不缓存字符串哈希。它每完成一次格扫描跑一次
            // ——而且绝不比这个间隔更频繁——所以两者
            // 永远不会落在同一帧上。
            if (!sweptWholeChart
                || Time.frameCount - lastSignatureCheckFrame < SignatureCheckIntervalFrames)
            {
                return true;
            }
            lastSignatureCheckFrame = Time.frameCount;

            if (eventSignature != ComputeSourceSignature(editor.events)
                || decorationSignature != ComputeSourceSignature(editor.decorations))
            {
                return false;
            }

            return true;
        }

        // ---------------------------------------------------------------- 装饰物绑定

        private int decorationCheckCursor;
        private int lastDecorationBindingLogFrame = -1000;

        /// <summary>
        /// 抓一份当前装饰物组件的绑定。管理器还没起来时给空数组 ——
        /// 那等于「这一刻没有装饰物可驱动」，和列表真是空的没有区别。
        /// </summary>
        private static scrDecoration[] BindDecorations()
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            System.Collections.Generic.List<scrDecoration> live =
                manager == null ? null : manager.allDecorations;
            return live == null || live.Count == 0
                ? new scrDecoration[0]
                : live.ToArray();
        }

        /// <summary>
        /// 实时场景里的装饰物组件，还是不是快照建的那一批。
        ///
        /// 数量每帧查（一次 `List.Count`，重建一发生就立刻抓到）；
        /// 引用按切片查，理由和格引用扫描一样：Unity 的 `!=` 会走原生
        /// 已销毁检查，几百件一次扫完没必要让单帧付全部代价。
        /// 这里用 `ReferenceEquals`，绕开 UnityEngine.Object 的
        /// 「假 null」重载 —— 销毁过的对象引用照样能比。
        /// </summary>
        private bool DecorationBindingsMatch(out int cached, out int live)
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            System.Collections.Generic.List<scrDecoration> all =
                manager == null ? null : manager.allDecorations;
            live = all == null ? 0 : all.Count;
            cached = decorationBindings.Length;
            if (live != cached)
            {
                return false;
            }
            if (live == 0)
            {
                return true;
            }

            if (decorationCheckCursor >= live)
            {
                decorationCheckCursor = 0;
            }
            int end = Mathf.Min(decorationCheckCursor + DecorationChecksPerFrame, live);
            for (int i = decorationCheckCursor; i < end; i++)
            {
                if (!ReferenceEquals(all[i], decorationBindings[i]))
                {
                    return false;
                }
            }
            decorationCheckCursor = end >= live ? 0 : end;
            return true;
        }

        /// <summary>
        /// 装饰物被原生整批重建时报一行。
        ///
        /// **这不是噪音探针，是这套自愈唯一的取证口。**
        /// 同类 bug 以前只能靠"删一个事件又好了"这种间接现象猜，
        /// 第一次坏、隔多久坏、坏的是哪条路（原生 `refreshDecSprites`
        /// 重建 / 设置页 `affectsPath` / 面板改生效状态）全都看不见。
        /// 有这一行，下次复现时日志直接点名。
        /// </summary>
        private void LogDecorationBindingLost(int cached, int live)
        {
            if (Time.frameCount - lastDecorationBindingLogFrame < 30)
            {
                return;
            }
            lastDecorationBindingLogFrame = Time.frameCount;
            Main.Logger.Log("[DecoBind] 装饰物组件被原生重建（缓存=" + cached
                + " 实际=" + live + "），作废快照并重新分析 —— 否则整层装饰物会停在作者创建值上。");
        }

        // 32 件/帧：500 件的谱面约 16 帧走完一遍。
        private const int DecorationChecksPerFrame = 32;

        // 同时约束了每帧开销（64 个时约 0.15ms）和一个被换掉的格最多
        // 藏多久不被发现（3516 / 64 = 55 帧，165fps 下约三分之一秒）。
        //
        // **2026-10-31：64 → 32。** 补上 `Ev.Validate` 这条探针之后第一次
        // 拿到实测值：这一项恒定 **0.12ms/帧**，不随谱面位置变，也不随
        // 播放/暂停变 —— 等于每帧白付 165Hz 预算的 2%。而它防的是
        // 「格数量不变、但某个格对象被换掉」这一种编辑，检出延迟从
        // 0.35 秒变 0.7 秒（2600 格 / 32 / 150fps）没有实际差别：
        // 增删格由上面的数量检查立刻抓到，内容改动由下面的哈希抓到。
        private const int FloorChecksPerFrame = 32;
        private int floorCheckCursor;

        // 60fps 下约 0.25s。上面那些便宜的引用/数量检查仍然每帧都跑，
        // 所以改动这些的重建会立刻被抓到。
        private const int SignatureCheckIntervalFrames = 15;
        private int lastSignatureCheckFrame = -1000;

        /// <summary>
        /// 仅诊断用：把我们的事件起始时间跟游戏烤进它自己
        /// ffxPlusBase 组件的起始时间作对比。任何不一致都意味着
        /// 求值器会把效果放在错误的时间上，用户看到的就是
        /// 效果提前触发。只读，绝不修改场景状态。
        ///
        /// **2026-10-30 修：这个校验器本身写错过，77% 的「不匹配」是它的锅。**
        ///
        /// 旧实现拿 `effect.sourceLevelEvent.floor`（**作者写事件的原始格号**）
        /// 去 `eventsByType` 桶里找第一条 `Floor` 相等的快照。可是原生
        /// `scnGame.ApplyEvent(evnt, bpm, pitch, floors, offset, customFloorID)`
        /// 被 RepeatEvents 循环调用时，传进去的 `customFloorID` 是**目标格**
        /// （`scnGame.cs:1059`），组件建在那个目标格上，`SetStartTime` 用的
        /// 也是目标格的 `entryTime`。于是：
        ///
        ///   · 展开实例的格号 = 目标格，而 `sourceLevelEvent.floor` 仍是原格；
        ///   · 拿原格去桶里找，命中的是**没展开的那一条**，它的时间当然对不上。
        ///
        /// 证据：原报告 `compared=11597`，而这张谱作者只写了 936 个事件 ——
        /// 多出来的近万次比较全部是 RepeatEvents 展开出来的实例，
        /// 而它们一条都不可能匹配成功。8903/11597 ≈ 77% 正好是展开项占比。
        ///
        /// 现在改成三件事：
        ///   1. 用 `effect.floorID`（原生实际建在哪个格）而不是原始格号；
        ///   2. 同一格同类型可能有多条展开实例，**取时间差最小的一条**，
        ///      而不是拿桶里第一条了事；
        ///   3. 额外统计「找不到候选」的条数 —— 它是一个独立的信号：
        ///      候选缺失说明我们的索引比原生少建了东西，和「时间算错」
        ///      是两种不同的问题，混在一个数字里没法归因。
        /// </summary>
        private void VerifyEventTimesAgainstNative(scnEditor editor)
        {
            if (editor == null || editor.floors == null)
            {
                return;
            }

            int compared = 0;
            int unmatched = 0;
            int mismatched = 0;
            float worstDelta = 0f;
            string worstDetail = "none";

            for (int i = 0; i < editor.floors.Count; i++)
            {
                scrFloor floor = editor.floors[i];
                if (floor == null || floor.plusEffects == null)
                {
                    continue;
                }

                foreach (ffxPlusBase effect in floor.plusEffects)
                {
                    if (effect == null || effect.sourceLevelEvent == null
                        || effect.runManually || effect.runOnHit)
                    {
                        continue;
                    }

                    List<PreviewEventSnapshot> bucket;
                    if (!eventsByType.TryGetValue(effect.sourceLevelEvent.eventType, out bucket))
                    {
                        unmatched++;
                        continue;
                    }

                    // **按原生真正的落格取候选。** floorID 是 ApplyEvent 写进去的
                    // 「这个组件建在哪一格」，对 RepeatEvents 展开实例它是目标格；
                    // 对普通事件它等于作者写的格。用 sourceLevelEvent.floor 会
                    // 把展开实例和它的原始事件错配到一起（根因见上面的说明）。
                    int nativeFloor = effect.floorID;
                    float native = Convert.ToSingle(effect.startTime);

                    // 同格同类型可能有多条（RepeatEvents 展开 + 作者本就写了多条）。
                    // 取时间差最小的一条：我们和原生是各自独立算的，唯一合理的
                    // 判据是「有没有算到同一个值」，不是「桶里第一条长什么样」。
                    PreviewEventSnapshot match = null;
                    float bestDelta = float.MaxValue;
                    for (int j = 0; j < bucket.Count; j++)
                    {
                        if (bucket[j].Floor != nativeFloor)
                        {
                            continue;
                        }
                        float candidateDelta = Mathf.Abs(native - (float)bucket[j].StartTime);
                        if (candidateDelta < bestDelta)
                        {
                            bestDelta = candidateDelta;
                            match = bucket[j];
                        }
                    }
                    if (match == null)
                    {
                        unmatched++;
                        continue;
                    }

                    compared++;
                    float mine = (float)match.StartTime;
                    float delta = Mathf.Abs(native - mine);
                    if (delta > 0.02f)
                    {
                        mismatched++;
                        if (delta > worstDelta)
                        {
                            worstDelta = delta;
                            worstDetail = effect.sourceLevelEvent.eventType + "@f" + nativeFloor
                                + " native=" + native.ToString("F3")
                                + " mine=" + mine.ToString("F3");
                        }
                    }
                }
            }

            Main.Logger.Log("[TimeVerify] compared=" + compared
                + " unmatched=" + unmatched
                + " mismatched=" + mismatched
                + " worstDelta=" + worstDelta.ToString("F3")
                + " worst=" + worstDetail + ".");
        }
        internal scrFloor GetFloorBinding(int index)
        {
            return index < 0 || index >= floorBindings.Length ? null : floorBindings[index];
        }

        /// <summary>
        /// 球在这一格上真正绕着的中心。
        ///
        /// 原生 scrPlanet 是二选一：
        ///   stickToFloor → scrFloor.transform.position（**活的**）
        ///   否则         → scrFloor.startPos（作者摆的布局位）
        ///
        /// 快照里的 BallPosition 是**静态近似**——它把活位置写成
        /// startPos + offsetPos，那对 PositionTrack 是对的（原生正是把格摆到
        /// 那里、并把同一个值写进 offsetPos）。但 MoveTrack 不是：
        /// ffxMoveFloorPlus 直接对 transform.position 起 DOTween，从不碰
        /// offsetPos。而快照建一次就定下来，装不下随时间变的位置，
        /// 所以粘住的格必须现读活位置——不读的话，轨道动到哪，
        /// 球都还停在快照拍下它的那一刻。
        ///
        /// 定义只留这一份：球从这里取，免得又多一处各算一遍。
        /// </summary>
        internal Vector3 ResolveBallCentre(int index)
        {
            PreviewFloorSnapshot floor = GetFloor(index);
            if (floor == null)
            {
                return Vector3.zero;
            }

            if (floor.StickToFloor)
            {
                scrFloor bound = GetFloorBinding(index);
                if (bound != null)
                {
                    return PreviewEvaluationEngine.FloorPositionThisFrame(bound);
                }
            }

            return floor.BallPosition;
        }

        internal PreviewFloorSnapshot GetFloor(int index)
        {
            return index < 0 || index >= floors.Length ? null : floors[index];
        }

        internal IList<PreviewEventSnapshot> GetEvents(LevelEventType eventType)
        {
            List<PreviewEventSnapshot> events;
            if (!eventsByType.TryGetValue(eventType, out events))
            {
                return EmptyEvents;
            }
            return events;
        }

        internal double GetEventStartTime(PreviewEventSnapshot levelEvent)
        {
            return levelEvent == null ? 0d : levelEvent.StartTime;
        }

        internal float GetEventDuration(PreviewEventSnapshot levelEvent)
        {
            return levelEvent == null ? 0f : levelEvent.Duration;
        }

        internal Ease GetEase(PreviewEventSnapshot levelEvent)
        {
            return levelEvent == null ? Ease.Linear : levelEvent.GetValue("ease", Ease.Linear);
        }

        internal bool IsPropertyEnabled(PreviewEventSnapshot levelEvent, string key)
        {
            return levelEvent != null && levelEvent.IsPropertyEnabled(key);
        }

        internal bool HasPropertyKey(PreviewEventSnapshot levelEvent, string key)
        {
            return levelEvent != null && levelEvent.HasPropertyKey(key);
        }

        internal Vector2 GetVector2WithNaN(PreviewEventSnapshot levelEvent, string key, Vector2 fallback)
        {
            return levelEvent == null ? fallback : levelEvent.GetVector2WithNaN(key, fallback);
        }

        internal T GetValue<T>(PreviewEventSnapshot levelEvent, string key, T fallback)
        {
            return levelEvent == null ? fallback : levelEvent.GetValue(key, fallback);
        }

        internal Color GetColor(PreviewEventSnapshot levelEvent, string key, Color fallback)
        {
            return levelEvent == null ? fallback : levelEvent.GetColor(key, fallback);
        }

        internal int ResolveTile(Tuple<int, TileRelativeTo> tile, int eventFloor)
        {
            if (floors.Length == 0)
            {
                return 0;
            }
            if (tile == null)
            {
                return ClampFloor(eventFloor);
            }

            int resolved;
            switch (tile.Item2)
            {
                case TileRelativeTo.Start:
                    resolved = tile.Item1;
                    break;
                case TileRelativeTo.End:
                    resolved = floors.Length - 1 + tile.Item1;
                    break;
                default:
                    resolved = eventFloor + tile.Item1;
                    break;
            }
            return ClampFloor(resolved);
        }

        internal int FindFloorAtOrBefore(float time)
        {
            int low = 0;
            int high = floors.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (floors[middle].EntryTime <= time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return Mathf.Clamp(low - 1, 0, floors.Length - 1);
        }

        private int ClampFloor(int floor)
        {
            return Mathf.Clamp(floor, 0, floors.Length - 1);
        }

        /// <summary>
        /// 把原版烘焙好的起始时间按源事件收集起来。
        ///
        /// 顺序必须与 `ApplyEventsToFloors` 创建效果对象的顺序一致：按格号
        /// 遍历 `floor.plusEffects`，同格内按列表顺序。原版对 `RepeatEvents`
        /// 的每个副本都单独建一个组件，所以同一事件的多个副本在这个列表里
        /// 是连续的，和 `AddEventsToIndex` 里「原件 + rep 1..N」的顺序对齐。
        ///
        /// `sourceLevelEvent` 是原版 `LevelEvent` 的引用，AES 的事件快照
        /// 也持有同一个对象，所以直接按引用分组即可，不需要格号/序号匹配。
        /// </summary>
        private void CollectBakedStartTimes(IList<scrFloor> floorsSource)
        {
            if (floorsSource == null)
            {
                return;
            }
            for (int i = 0; i < floorsSource.Count; i++)
            {
                scrFloor floor = floorsSource[i];
                if (floor == null || floor.plusEffects == null)
                {
                    continue;
                }
                for (int j = 0; j < floor.plusEffects.Count; j++)
                {
                    ffxPlusBase effect = floor.plusEffects[j];
                    if (effect == null || effect.sourceLevelEvent == null)
                    {
                        continue;
                    }
                    List<double> list;
                    if (!bakedStartTimes.TryGetValue(effect.sourceLevelEvent, out list))
                    {
                        list = new List<double>(4);
                        bakedStartTimes.Add(effect.sourceLevelEvent, list);
                    }
                    list.Add(effect.startTime);
                }
            }
        }

        /// <summary>
        /// 按顺序取一个烘焙好的起始时间；取不到返回 false，调用方保留公式结果。
        ///
        /// 每个源事件独立消费自己的游标，所以即使某个事件的副本数量对不上，
        /// 也只会影响它自己，不会让别的装饰物拿到错位的时间。
        /// </summary>
        private bool TryTakeBakedStartTime(LevelEvent source, out double startTime)
        {
            startTime = 0d;
            if (source == null)
            {
                return false;
            }
            List<double> list;
            if (!bakedStartTimes.TryGetValue(source, out list) || list.Count == 0)
            {
                return false;
            }
            int cursor;
            bakedStartCursor.TryGetValue(source, out cursor);
            if (cursor >= list.Count)
            {
                return false;
            }
            bakedStartCursor[source] = cursor + 1;
            startTime = list[cursor];
            return true;
        }

        private void AddEventsToIndex(IList<LevelEvent> source, ref int sequence)
        {
            if (source == null)
            {
                return;
            }

            Dictionary<int, Dictionary<string, RepeatRule>> repeatRules = BuildRepeatRules(source);
            for (int i = 0; i < source.Count; i++)
            {
                LevelEvent levelEvent = source[i];
                int currentSequence = sequence++;
                if (levelEvent == null || !levelEvent.active)
                {
                    continue;
                }

                PreviewEventSnapshot snapshot = new PreviewEventSnapshot(levelEvent, currentSequence);
                snapshot.StartTime = CalculateEventStartTime(snapshot);
                snapshot.Duration = CalculateEventDuration(snapshot);
                // `MoveDecorations` 的可见性/不透明度是「最后一条已开始事件
                // 说了算」，对起始时间的几十毫秒偏差最敏感 —— 优先用原版
                // `ffxPlusBase.startTime` 的烘焙值（见字段说明）。
                double bakedStart;
                if (levelEvent.eventType == LevelEventType.MoveDecorations
                    && TryTakeBakedStartTime(levelEvent, out bakedStart))
                {
                    snapshot.StartTime = bakedStart;
                }
                AddEventToBucket(snapshot);

                // RepeatEvents：原生 ApplyEvent 循环把作者写的一个
                // 事件重放到后面的格或拍上。跳过这一步让 936 个事件里有 446 个
                // 起始时间错误（最坏差 38.4 秒），这就是为什么拖动之后
                // 轨道消失动画一直回不来。
                //
                // **装饰物也要展开。** 原生 `ApplyEvent` 的 switch 对
                // `MoveDecorations` 同样 `AddComponent<ffxMoveDecorationsPlus>()`，
                // 而 `runManually` 只在标签命中「点击热区」时置位
                // （`hitboxEventTagDecorations.TryGetValue` 命中才设，
                // 本谱没有任何 hitbox 字段）——所以原生里带 eventTag 的
                // MoveDecorations 会照常重复。这里原来把整个装饰物类别都跳过，
                // 结果第 1045 格那批 `fps` / `3` / `4` 的闪色、换图只触发一次，
                // 相机被甩开的那 0.06 秒里画面比原生空。
                //
                // 只放开 `MoveDecorations`（动画类）：`AddDecoration` 被重复
                // 会凭空多出装饰物实例，那不是原生做的事。
                if (snapshot.EventType == LevelEventType.RepeatEvents
                    || (levelEvent.IsDecoration
                        && snapshot.EventType != LevelEventType.MoveDecorations))
                {
                    continue;
                }

                string eventTag = levelEvent.GetString("eventTag");
                if (string.IsNullOrEmpty(eventTag))
                {
                    continue;
                }

                Dictionary<string, RepeatRule> byTag;
                if (!repeatRules.TryGetValue(snapshot.Floor, out byTag))
                {
                    continue;
                }

                RepeatRule rule = null;
                string[] tags = eventTag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int t = 0; t < tags.Length; t++)
                {
                    if (byTag.TryGetValue(tags[t], out rule))
                    {
                        break;
                    }
                    rule = null;
                }
                if (rule == null)
                {
                    continue;
                }

                for (int rep = 1; rep <= rule.Count; rep++)
                {
                    bool beatMode = rule.Interval > 0f;
                    int targetFloor = beatMode
                        ? snapshot.Floor
                        : snapshot.Floor + rep * rule.GapLength;
                    if (targetFloor < 0 || targetFloor >= floors.Length)
                    {
                        break;
                    }

                    float offsetDegrees = beatMode
                        ? rule.Interval * rep * 180f
                        : (rule.ExecuteOnCurrentFloor
                            ? 0f
                            : Convert.ToSingle(floors[targetFloor].EntryBeat - floors[snapshot.Floor].EntryBeat) * 180f);

                    PreviewEventSnapshot expanded = snapshot.CreateExpanded(
                        targetFloor, sequence++, snapshot.StartTime);
                    // 原生 ApplyEvent 在它「目标」格上构建每个重放，
                    // 然后做：
                    //   evnt.TryGet<float>("angleOffset", out var a);
                    //   SetStartTime(bpm, a + offset);
                    // 所以起始时间是事件「自己」的 angleOffset 「加上」重放
                    // 偏移。漏掉事件自己的 angleOffset 会让重放晚整整一个
                    // 前导——谱面 2 开头那个被重复的 MoveTrack 带着 angleOffset -1440
                    // （八拍），于是每块都在游戏摆放位置之后
                    // 八拍才出现。
                    float eventAngleOffset = snapshot.GetValue("angleOffset", 0f);
                    double targetEntryTime = floors[targetFloor].EntryTime;
                    float degrees = eventAngleOffset + offsetDegrees;
                    expanded.StartTime = Mathf.Max(0f, Convert.ToSingle(targetEntryTime)
                        + degrees / 180f * 60f / GetFloorBpm(floors[targetFloor]));
                    // 展开副本的顺序与 `plusEffects` 里同一事件的连续效果对齐，
                    // 所以游标取到的就是这条副本原版烤出来的时间。
                    double expandedBaked;
                    if (levelEvent.eventType == LevelEventType.MoveDecorations
                        && TryTakeBakedStartTime(levelEvent, out expandedBaked))
                    {
                        expanded.StartTime = expandedBaked;
                    }
                    AddEventToBucket(expanded);

                    if (IsSoloType(snapshot.EventType))
                    {
                        break;
                    }
                }
            }
        }

        private void AddEventToBucket(PreviewEventSnapshot snapshot)
        {
            List<PreviewEventSnapshot> bucket;
            if (!eventsByType.TryGetValue(snapshot.EventType, out bucket))
            {
                bucket = new List<PreviewEventSnapshot>();
                eventsByType.Add(snapshot.EventType, bucket);
            }
            bucket.Add(snapshot);
        }

        private sealed class RepeatRule
        {
            internal int Count;
            internal float Interval;
            internal bool ExecuteOnCurrentFloor;
            internal int GapLength;
        }

        private static Dictionary<int, Dictionary<string, RepeatRule>> BuildRepeatRules(
            IList<LevelEvent> source)
        {
            Dictionary<int, Dictionary<string, RepeatRule>> rules =
                new Dictionary<int, Dictionary<string, RepeatRule>>();
            for (int i = 0; i < source.Count; i++)
            {
                LevelEvent levelEvent = source[i];
                if (levelEvent == null || !levelEvent.active
                    || levelEvent.eventType != LevelEventType.RepeatEvents
                    || levelEvent.GetData() == null)
                {
                    continue;
                }

                bool beatMode = (RepeatType)levelEvent["repeatType"] == RepeatType.Beat;
                RepeatRule rule = new RepeatRule
                {
                    Count = beatMode ? levelEvent.GetInt("repetitions") : levelEvent.GetInt("floorCount"),
                    Interval = beatMode ? levelEvent.GetFloat("interval") : -1f,
                    ExecuteOnCurrentFloor = levelEvent.GetBool("executeOnCurrentFloor"),
                    GapLength = Mathf.Max(1, levelEvent.GetInt("gapLength"))
                };

                string tag = levelEvent.GetString("tag");
                if (string.IsNullOrEmpty(tag))
                {
                    continue;
                }

                Dictionary<string, RepeatRule> byTag;
                if (!rules.TryGetValue(levelEvent.floor, out byTag))
                {
                    byTag = new Dictionary<string, RepeatRule>();
                    rules.Add(levelEvent.floor, byTag);
                }

                string[] tags = tag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int t = 0; t < tags.Length; t++)
                {
                    byTag[tags[t]] = rule;
                }

                // gapLength 在很多谱面里是缺的，而它解出来的值决定
                // 重放是堆在同一格上还是每格铺一个。记日志是为了让
                // 这个问题由游戏自己的读取器来回答，而不是靠假定。
                if (Main.Settings != null && Main.Settings.VerboseDiagnostics)
                {
                    bool gapDisabled;
                    bool gapAbsent = levelEvent.disabled != null
                        && levelEvent.disabled.TryGetValue("gapLength", out gapDisabled)
                        && gapDisabled;
                    Main.Logger.Log("[RepeatRule] floor=" + levelEvent.floor
                        + " tag=" + tag
                        + " beat=" + beatMode
                        + " count=" + rule.Count
                        + " gap=" + rule.GapLength
                        + " rawGap=" + levelEvent.GetInt("gapLength")
                        + " gapAbsent=" + gapAbsent
                        + " executeOnCurrent=" + rule.ExecuteOnCurrentFloor + ".");
                }
            }
            return rules;
        }

        private static bool IsSoloType(LevelEventType eventType)
        {
            switch (eventType)
            {
                case LevelEventType.Twirl:
                case LevelEventType.Multitap:
                case LevelEventType.Checkpoint:
                case LevelEventType.SetHitsound:
                case LevelEventType.ChangeTrack:
                case LevelEventType.ColorTrack:
                case LevelEventType.AnimateTrack:
                case LevelEventType.SetPlanetRotation:
                case LevelEventType.KillPlayer:
                case LevelEventType.Hold:
                case LevelEventType.SetHoldSound:
                case LevelEventType.SetConditionalEvents:
                case LevelEventType.MultiPlanet:
                case LevelEventType.FreeRoam:
                case LevelEventType.Pause:
                case LevelEventType.AutoPlayTiles:
                case LevelEventType.Hide:
                case LevelEventType.ScaleMargin:
                case LevelEventType.ScaleRadius:
                case LevelEventType.TileDimensions:
                case LevelEventType.Bookmark:
                    return true;
                default:
                    return false;
            }
        }

        private double CalculateEventStartTime(PreviewEventSnapshot levelEvent)
        {
            int floorIndex = ClampFloor(levelEvent.Floor);
            PreviewFloorSnapshot floor = floors[floorIndex];
            float angleOffset = levelEvent.GetValue("angleOffset", 0f);
            // **不要再按「格的行程角」做 0.01° 的修正。**
            //
            // 这里原来有一句
            //     if (angleOffset >= travelAngle) angleOffset -= 0.01f;
            // 折到时间上只有 ~3e-5 秒（120BPM、180°/拍），看着无害，
            // 但它会破坏**同刻事件**的判等 —— 而「同刻几条谁最后生效」
            // 决定交叠通道的起点（`ChannelTimeline.OriginValue` 取前一条的终值）。
            //
            // 原生 `ffxPlusBase.SetStartTime` 是
            //     entryTime + degreeOffset/180 * 60/(bpm*speed)
            // 没有这一步。实测（`[P3Comp]` 转储原生 `startTime`，China-混）：
            //     floor 57 P3-ZZL angleOffset 360 → 19.000   （行程角 180）
            //     floor 71 P3-ZZL angleOffset 180 → 23.000   （行程角  90）
            // 都是精确值；我们减 0.01° 就成了 18.99997 / 22.99997，
            // 于是和另一条同刻实例（57 格展开的第 1 个，23.000）不再相等，
            // 排序把「71 格那条」排到前面，起点从 +3 变成 -3 ——
            // 画面在第 73 格瞬跳 6° 再往反方向爬。
            //
            // 30 微秒的偏差不可能被看见，它唯一的实际作用就是这次判等。

            // 整条式子留在 double 里算，不要 Convert.ToSingle。
            //
            // 原版 ffxPlusBase.SetStartTime 就是
            //   entryTime + (degreeOffset * (PI/180) / PI * (60/(bpm*speed)))
            // 且 startTime 是 double。这不是"精度更高"而已——作者会用
            // 极小的 angleOffset 指定同一格上两个事件的先后，换算成时间只有
            // 几微秒；先截成 float 再相加，那点差值会被 ULP 直接吃掉，
            // 两个事件时间相等，顺序就交给排序算法了。
            // 详见 IPreviewTimedKeyframe.Start 的说明。
            double seconds = angleOffset / 180d * 60d / GetFloorBpm(floor);
            return Math.Max(0d, Convert.ToDouble(floor.EntryTime) + seconds);
        }

        internal float GetFloorTravelAngle(PreviewFloorSnapshot floor)
        {
            if (floor == null || floor.Index < 0 || floor.Index >= floorTravelAngle.Length)
            {
                return 0f;
            }
            return Convert.ToSingle(floorTravelAngle[floor.Index]);
        }

        private float CalculateEventDuration(PreviewEventSnapshot levelEvent)
        {
            int floorIndex = ClampFloor(levelEvent.Floor);
            float beats = levelEvent.GetValue("duration", 0f);
            return Mathf.Max(0f, beats * 60f / GetFloorBpm(floors[floorIndex]));
        }

        private float GetFloorBpm(PreviewFloorSnapshot floor)
        {
            if (floor == null || floor.Index < 0 || floor.Index >= floorBpm.Length)
            {
                return Mathf.Max(0.001f, BaseBpm);
            }
            return floorBpm[floor.Index];
        }

        private static int ComputeSourceSignature(IList<LevelEvent> source)
        {
            unchecked
            {
                int hash = 17;
                if (source == null)
                {
                    return hash;
                }

                for (int i = 0; i < source.Count; i++)
                {
                    LevelEvent levelEvent = source[i];
                    if (levelEvent == null)
                    {
                        hash = hash * 31;
                        continue;
                    }

                    hash = hash * 31 + levelEvent.floor;
                    hash = hash * 31 + (int)levelEvent.eventType;
                    hash = hash * 31 + (levelEvent.active ? 1 : 0);
                    Dictionary<string, object> data = levelEvent.GetData();
                    if (data == null)
                    {
                        continue;
                    }
                    foreach (KeyValuePair<string, object> pair in data)
                    {
                        hash = hash * 31 + pair.Key.GetHashCode();
                        hash = hash * 31 + (pair.Value == null ? 0 : pair.Value.GetHashCode());
                    }
                }
                return hash;
            }
        }
    }
}
