using System;
using System.IO;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// 预览「确定性」的源码级断言。
    ///
    /// **为什么用源码扫描而不是跑代码：** 被测对象是 Unity 场景里的
    /// `CameraPreviewDomain`，它要 `scrFloor`、`scrCamera`、`Transform` ——
    /// 进不了这个不依赖 Unity 的测试工程。而这一组断言的本质是
    /// 「这段代码不许读某个东西」，它本来就只由源码文本决定。
    ///
    /// 这组断言把「拖到同一个 `t`，画面必须相同」这条验收口径钉在代码上：
    /// 相机跟随递推只要读一次 `Time.smoothDeltaTime`，同一格的进度就会
    /// 随帧率变，那么 60fps 和 144fps 下拖到同一个 `t` 算出的相机位置不同 ——
    /// 验收无从谈起。
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests`
    /// </summary>
    internal static class PreviewDeterminismTests
    {
        internal static void Run()
        {
            TestCameraFollowDoesNotReadFrameRate();
            TestScreenScrollWalksOffsetsForward();
            TestSetTextTakesLatestBeforeTime();
            TestSetTextEmptyTagBecomesNoTag();
            TestSetTextMultiTagMatchesAny();
            TestSetTextLaterWinsOnSameTime();
            TestDecorationDomainAppliesSetText();
            TestDecorationRotationSeedStartsAtZero();
            TestDecorationSameTimeOrderUsesFloor();
            TestPreviewEventOrder();
            TestSetObjectUsesCourseTags();
            TestSetObjectDoesNotRelyOnZeroDurationTween();
            TestMaskPipelineSwitchesOnDepthRange();
            TestEditorScaffoldingHasSingleHome();
            TestEditorScaffoldingSuppressesDecorationGizmos();
            TestFollowTrackUsesOneFormula();
        }

        /// <summary>
        /// 相机跟随的两条路径（预计算的递推 / 逐帧求值）必须用**同一个式子**。
        ///
        /// 这条钉的是一个真实 bug：「球走一格镜头就顿一下」。
        ///
        /// 递推里曾经把每格时长加了 `frameSeconds`（补"落地发生在帧尾"那一帧），
        /// 而逐帧求值用的是纯谱面时间 `t - 入场时间`。于是**每一格边界**
        /// 两边算出来的相机位置差 `frameSeconds / camspeed × 杠杆臂`：
        ///
        ///   · 格末（用 t）    = Lerp(入口值, 球锚点, D / camspeed)
        ///   · 下一格入口（递推）= Lerp(入口值, 球锚点, (D + fs) / camspeed)
        ///
        /// 差值就是那一次「顿」。camspeed 约两格时长、杠杆臂约两格距离，
        /// 60fps 下每跨格跳 2~3% 的位移 —— 肉眼就是卡一下。
        ///
        /// **修法是让两边同源**：递推直接调逐帧那条采样函数、不传预计算比例，
        /// 也不给 elapsed 加任何东西。
        /// </summary>
        private static void TestFollowTrackUsesOneFormula()
        {
            string source = ReadSource("Preview/Domains/CameraPreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("frameSeconds", StringComparison.Ordinal) < 0,
                "相机域不该再有任何 frameSeconds —— 它只加在递推而逐帧不加，"
                + "每格边界就会跳一下");

            Program.Check(
                code.IndexOf("FixedFrameSeconds", StringComparison.Ordinal) < 0,
                "上一轮定的 FixedFrameSeconds 常量必须一并删掉");

            // 递推必须调逐帧那条采样函数，而且**不传预计算的比例** ——
            // 传了自己算的比例，就等于又开了一条可以分叉的式子。
            Program.Check(
                code.IndexOf("SampleFollow(i - 1, floorDuration)",
                    StringComparison.Ordinal) >= 0,
                "递推必须调 SampleFollow(i - 1, floorDuration)，不传比例覆盖");

            Program.Check(
                code.IndexOf("ratioOverride", StringComparison.Ordinal) < 0,
                "SampleFollow 不该再有 ratioOverride 参数 —— 只剩一条求值式子");
        }

        /// <summary>
        /// 编辑器残留的压制必须**只有一个落点**。
        ///
        /// 以前它们散在 `PreviewEvaluationEngine` 的几个私有方法里，每发现
        /// 一个就补一个 if。而这份清单是无界的（原版在编辑器里藏了什么，
        /// 只能靠碰谱面发现），散着放就没法回答「这条压了吗」。
        ///
        /// 这一条钉的是「搬家之后旧的那份真的删了」—— 两份并存时，
        /// 后来的人不知道该改哪一份，而且两边会慢慢分叉。
        /// </summary>
        private static void TestEditorScaffoldingHasSingleHome()
        {
            string engine = ReadSource("Preview/PreviewEvaluationEngine.cs");
            string scaffolding = ReadSource("Preview/EditorScaffolding.cs");
            if (engine == null || scaffolding == null)
            {
                return;
            }

            Program.Check(
                StripComments(engine).IndexOf("private static void SuppressEditorScaffolding",
                    StringComparison.Ordinal) < 0,
                "引擎里不该再留 SuppressEditorScaffolding（已搬到 EditorScaffolding）");

            Program.Check(
                StripComments(engine).IndexOf("private static void SuppressParticleGizmos",
                    StringComparison.Ordinal) < 0,
                "引擎里不该再留 SuppressParticleGizmos（已搬到 EditorScaffolding）");

            Program.Check(
                StripComments(engine).IndexOf("floorConnectorsField",
                    StringComparison.Ordinal) < 0,
                "引擎里不该再留 floorConnectors 的反射字段");

            Program.Check(
                StripComments(scaffolding).IndexOf("ReleaseFloorConnectors",
                    StringComparison.Ordinal) >= 0,
                "EditorScaffolding 必须负责把格子连接线还原");
        }

        /// <summary>
        /// 装饰物的变换手柄与轴心十字必须被压住。
        ///
        /// 原生 `DecoTransformGizmoHolder.LateUpdate` 每帧按「当前选中什么」
        /// 重算显隐，而 AES 的装饰物列表和画面拾取都走原生 `SelectDecoration`
        /// —— 于是选中一件装饰物，预览画面上就多一圈缩放手柄加一个轴心十字。
        /// 原版播放时没有这些。
        /// </summary>
        private static void TestEditorScaffoldingSuppressesDecorationGizmos()
        {
            string scaffolding = ReadSource("Preview/EditorScaffolding.cs");
            if (scaffolding == null)
            {
                return;
            }

            string code = StripComments(scaffolding);

            Program.Check(
                code.IndexOf("decTransformGizmo", StringComparison.Ordinal) >= 0,
                "必须处理装饰物变换手柄 decTransformGizmo");

            Program.Check(
                code.IndexOf("decPivot", StringComparison.Ordinal) >= 0,
                "必须处理轴心十字 decPivot");

            Program.Check(
                code.IndexOf("SuppressDecorationGizmos", StringComparison.Ordinal) >= 0,
                "必须有一个专门的压制方法（不能混在别的 pass 里）");

            // **不许无脑 SetActive(true) 还原。** 原版的显隐是条件式的
            // （只在单选时点亮），无脑点亮会在没选中时也亮一圈手柄。
            Program.Check(
                code.IndexOf("ReleaseDecorationGizmos", StringComparison.Ordinal) >= 0,
                "必须有释放方法");
        }

        /// <summary>
        /// 谱面用了遮罩深度范围时，预览必须切到 V15 管线。
        ///
        /// 老 SpriteMask 管线不支持 `maskingFrontDepth` / `maskingBackDepth`
        /// 那套自定义深度范围 —— 用了这种参数的谱在老管线下是**画错的**
        /// （该裁的没裁、不该裁的裁了）。而 V15 单帧 140~280ms，
        /// 又不能全局打开。所以只能按谱面判断。
        ///
        /// 这一条钉的是「判断还在」：以后有人重构这一域时把它丢了，
        /// 那些谱会静默画错，没有任何警告。
        /// </summary>
        private static void TestMaskPipelineSwitchesOnDepthRange()
        {
            string source = ReadSource("Preview/Domains/DecorationCorePreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("needsDepthRange", StringComparison.Ordinal) >= 0,
                "装饰物域必须在 Analyze 里判断这个谱面需不需要深度范围");

            Program.Check(
                code.IndexOf("maskingFrontDepth", StringComparison.Ordinal) >= 0
                && code.IndexOf("maskingBackDepth", StringComparison.Ordinal) >= 0,
                "判断必须查 maskingFrontDepth / maskingBackDepth 两个键");
        }

        /// <summary>
        /// `SetObject` 域必须用**谱面 tag**，而不是 Unity 的 `Component.tag`。
        ///
        /// 这一条钉的是一个真实 bug：`SetObject` 事件读的是键 `targetTags`，
        /// 而谱面里写的键是 `tag`（原生 `ffxSetObjectPlus.Decode` 读 `evnt["tag"]`）。
        /// 于是取到的永远是空串，`Targets` 恒为 false —— **所有 SetObject 事件
        /// 静默失效**，不报错、不抛异常。
        ///
        /// 匹配那一侧同样踩过：读 `decoration.tag` 拿到的是 GameObject 上那个
        /// "Untagged"（`UnityEngine.Component.tag`），谱面 tag 在
        /// `scrDecoration.tags` 这个 HashSet 里。两处错叠在一起时画面完全没反应。
        ///
        /// 表现（Breakthrough the Mirrors，273~399 格）：那一批 `AddObject`
        /// 对象的创建色 `d0d0d000`（alpha 00）本来看不见，靠 1048 行的
        /// `SetObject` 抬成 `d0d0d0ff`；事件不生效，整段轨道消失。
        /// </summary>
        private static void TestSetObjectUsesCourseTags()
        {
            string source = ReadSource("Preview/Domains/SetObjectPreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("\"targetTags\"", StringComparison.Ordinal) < 0,
                "SetObject 不该读 `targetTags` —— 谱面里的键是 `tag`，"
                + "读错了就取到空串，所有 SetObject 静默失效");

            // 这一条同时挡住 `decoration.tag`（Unity 的 Component.tag，"Untagged"）：
            // 改回去的话 `decoration.tags` 就不存在了，断言立刻失败。
            Program.Check(
                code.IndexOf("decoration.tags", StringComparison.Ordinal) >= 0,
                "必须用 `decoration.tags`（HashSet，原生 Setup 里切好的）来匹配 —— "
                + "`decoration.tag` 是 Unity 的 Component.tag，永远是 Untagged");

            // 事件那边按空格切（原生 `evnt["tag"].Split(' ')`）。
            // 用逗号切时单个 tag 恰好也能命中，多 tag 整条失效 —— 同样是静默错。
            Program.Check(
                code.IndexOf(".Split(',')", StringComparison.Ordinal) < 0,
                "事件 tag 必须按空格切开（原生 Split(' ')），不是逗号");
        }

        /// <summary>
        /// `SetObject` 落轨道颜色**不能依赖零时长 tween**。
        ///
        /// 这一条钉的是一个真实 bug：拖动播放头时原版 `Time.timeScale` 是 0，
        /// 而 `SetFloorColor` → `scrFloor.ColorFloor` → `TweenColor(duration=0)`
        /// 那条 tween **没有 `.Done()`**，只挂进 `moveTweens` 等
        /// `TweenManager.Update` 推进。`TweenManager.Update` 第一道门是
        /// `if (num < 1E-06f && num > -1E-06f) return false;`，deltaTime 为 0
        /// 时一帧都不推进 —— 颜色永远写不进材质。
        ///
        /// 表现：从开头 shift+滚轮一直滚过去看不见对象轨道，一按空格立刻看见
        /// （timeScale 回到 1，下一帧就补上了）。
        /// </summary>
        private static void TestSetObjectDoesNotRelyOnZeroDurationTween()
        {
            string source = ReadSource("Preview/Domains/SetObjectPreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("TakeOverChannel", StringComparison.Ordinal) >= 0,
                "SetObject 落轨道颜色必须先把这条通道从游戏手里接过来 —— "
                + "否则零时长 tween 在 timeScale=0 时永远不跑");

            Program.Check(
                code.IndexOf("decoration.floor.SetColor", StringComparison.Ordinal) >= 0,
                "必须自己同步写一次颜色（SetColor），不能只靠 TweenColor");
        }

        /// <summary>
        /// 装饰物域必须真的把 `SetText` 接进去。
        ///
        /// `SetTextTrack` 本身有独立测试，但它躺在 `Timeline/` 里不会自动
        /// 生效 —— 得有人建表、有人每帧写进 `scrTextDecoration`。
        /// 这一条钉的是「接线还在」：域被重构时如果把这段丢了，
        /// 文字装饰物的 SetText 会静默失效（C# 不会报错，因为它只是没人调）。
        /// </summary>
        private static void TestDecorationDomainAppliesSetText()
        {
            string source = ReadSource("Preview/Domains/DecorationCorePreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("LevelEventType.SetText", StringComparison.Ordinal) >= 0,
                "装饰物域必须订阅 SetText 事件");

            Program.Check(
                code.IndexOf("SetTextTrack", StringComparison.Ordinal) >= 0,
                "装饰物域必须使用 SetTextTrack 求值");

            Program.Check(
                code.IndexOf("SetText(", StringComparison.Ordinal) >= 0,
                "装饰物域必须真的调用 scrTextDecoration.SetText");
        }

        /// <summary>
        /// 装饰物的 `rotation` 种子必须从原生的创建值起步，不能读组件 `rotAngle`。
        ///
        /// 这条钉的是一个真实 bug（China 混，57 格 `P3-ZZL`）：
        ///
        ///   · 原生 `scrDecoration.Setup` 末尾是
        ///     `startRot = 作者写的 rotation;` + `SetRotation(0f)` ——
        ///     模型里这个数（`rotAngle`）创建时恒为 0，作者写的角度由
        ///     `SetRotation` 内部的 `startRot + angle` 那一层承担。
        ///   · 于是 57 格 `rotationOffset: 3` 的原生语义是「从 0 摆到 3」。
        ///
        /// 种子读组件的话，只要预览曾经播/拖到过 +3 再重建上下文，种子就是 3；
        /// 而该事件被 `RepeatEvents` 重放，**每一条展开的目标都是 3** ——
        /// 「0 → 3」那一下整段消失，要到 71 格那条 `rotationOffset: -3`
        /// 才第一次看见变化（58 格到 74 格一动不动）。
        ///
        /// 这和 Pivot / Scale / Color / Opacity 的种子是同一条规矩，
        /// rotation 当初漏了。
        /// </summary>
        private static void TestDecorationRotationSeedStartsAtZero()
        {
            string source = ReadSource("Preview/Domains/DecorationCorePreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);

            Program.Check(
                code.IndexOf("= decoration.rotAngle", StringComparison.Ordinal) < 0,
                "装饰物 rotation 种子不许读组件 rotAngle —— 那是上一次求值留下的，"
                + "会把「0 → 3」那一下整段抹掉（见方法说明）");

            Program.Check(
                code.IndexOf("Rotation = 0f", StringComparison.Ordinal) >= 0,
                "装饰物 rotation 种子必须是 0（原生 Setup 末尾就是 SetRotation(0f)）");
        }

        /// <summary>
        /// 装饰物「同一开始时刻有多条事件」的次序必须是 (Start, Floor, Order)。
        ///
        /// 这条钉的是 China-混 上真实看到的 bug：57 格那条
        /// `MoveDecorations` 被 `RepeatEvents` 展开成 33 条，每条都带
        /// `angleOffset` 平移，于是有一份展开实例和 71 格那条**同刻**开始（23.0 秒）。
        ///
        /// 原生不是按事件数组顺序触发，而是走 `PrepVfx` 按**格号**铺出来的
        /// `scrVfxPlus.effects`：格 57 先、格 71 后，所以 71 格那条赢 ——
        /// 交叠通道的起点取它的终值，画面上是从 +3 平滑往 -3 走。
        ///
        /// 只用 (Start, Order) 时桶下标把那两条排反了，于是展开实例赢、
        /// 起点变成 -3：画面是「摇到 73 格突然跳 6° 再往反方向爬」。
        /// </summary>
        private static void TestDecorationSameTimeOrderUsesFloor()
        {
            string source = ReadSource("Preview/Domains/DecorationCorePreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            string code = StripComments(source);
            Program.Check(
                code.IndexOf("PreviewEventOrder.Compare(", StringComparison.Ordinal) >= 0,
                "装饰物域必须走共享的 PreviewEventOrder.Compare，不许自己再写一份次序");

            // 共享实现本身也钉一遍：这条断言挡的是「有人把格号那级删掉」。
            string shared = ReadSource("Preview/PreviewEventOrder.cs");
            if (shared == null)
            {
                return;
            }
            string sharedCode = StripComments(shared);
            Program.Check(
                sharedCode.IndexOf("floorA.CompareTo(floorB)", StringComparison.Ordinal) >= 0,
                "同刻次序的第二级必须是格号 —— 原生 scrVfxPlus 按格号铺列表触发，"
                + "少了它交叠通道的起点会反，画面会瞬跳");
        }

        /// <summary>
        /// `PreviewEventOrder.Compare` 的行为本身（纯函数，直接跑）。
        ///
        /// 真实案例（China-混，2026-12-01）：57 格那条 `MoveDecorations` 被
        /// `RepeatEvents` 展开，其中一份实例和 71 格那条**同刻**（23.000 秒），
        /// 原生按格号触发是 57 先、71 后 ⇒ 71 格那条的值最后生效。
        /// AES 之前按下标判，顺序反了，画面在 73 格瞬跳 6°。
        /// </summary>
        private static void TestPreviewEventOrder()
        {
            // 起始时刻不同：早的在前。
            Program.Check(
                Preview.PreviewEventOrder.Compare(18.0, 57, 19, 22.0, 57, 20) < 0,
                "起始时刻早的必须排在前面");

            // 起始时刻相同：格号小的在前（原生按格号触发）。
            Program.Check(
                Preview.PreviewEventOrder.Compare(23.0, 57, 54, 23.0, 71, 88) < 0,
                "同刻时格号小的先触发 —— 这条反了就是 73 格那次瞬跳");

            // 同格同刻：谱面数组顺序决定（下标小的先）。
            Program.Check(
                Preview.PreviewEventOrder.Compare(23.0, 57, 20, 23.0, 57, 54) < 0,
                "同格同刻按数组顺序");

            // 三键都相同 → 相等，交给稳定排序保原序。
            Program.CheckEqual(0,
                Preview.PreviewEventOrder.Compare(23.0, 57, 20, 23.0, 57, 20),
                "三键全同应视为相等");

            // 时刻差一点点（不是同刻）：仍按时刻，不受格号干扰。
            Program.Check(
                Preview.PreviewEventOrder.Compare(22.999, 71, 88, 23.000, 57, 54) < 0,
                "时刻不同就按时刻，格号不能越权");
        }

        /// <summary>
        /// 相机跟随递推不许读任何会随帧率变化的量。
        ///
        /// 原生 `scrCamera.Update` 用 `timer += Time.deltaTime` 推进跟随，
        /// 我们补的是「理想格间距漏掉的那一帧」。那一帧的长度**必须是常量**：
        /// 读实时帧长会让整条跟随轨道被烘进当前帧率里。
        /// </summary>
        private static void TestCameraFollowDoesNotReadFrameRate()
        {
            string source = ReadSource("Preview/Domains/CameraPreviewDomain.cs");
            if (source == null)
            {
                return;
            }

            // **必须剥掉注释再查。** 这份源码的注释里大段引用原版那句
            // `timer += Time.deltaTime`，直接扫全文会把说明文字当成违规 ——
            // 那会逼着后来的人为了过断言去改写注释，是本末倒置。
            // 断言管的是**代码**读没读帧率，不是注释提没提。
            string code = StripComments(source);

            Program.Check(
                code.IndexOf("Time.smoothDeltaTime", StringComparison.Ordinal) < 0,
                "相机域不得读 Time.smoothDeltaTime —— 它会让同一格进度随帧率变");

            Program.Check(
                code.IndexOf("Time.deltaTime", StringComparison.Ordinal) < 0,
                "相机域不得读 Time.deltaTime —— 同上");

            Program.Check(
                code.IndexOf("observedFrameSeconds", StringComparison.Ordinal) < 0,
                "相机域不得保留 observedFrameSeconds 那个可变帧长估计");
        }

        /// <summary>
        /// 把 `//` 行注释和 `/* */` 块注释从 C# 源码里去掉。
        ///
        /// 只处理注释 —— 字符串字面量里的 `//` 会被误伤，但这两个被测文件
        /// 里没有任何包含 `//` 的字符串，所以不值得为它写完整的词法分析。
        /// 真加进来再补。
        /// </summary>
        private static string StripComments(string source)
        {
            System.Text.StringBuilder result = new System.Text.StringBuilder(source.Length);
            bool inLineComment = false;
            bool inBlockComment = false;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';

                if (inLineComment)
                {
                    if (c == '\n')
                    {
                        inLineComment = false;
                        result.Append(c);
                    }
                    continue;
                }

                if (inBlockComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }
                    continue;
                }

                if (c == '/' && next == '/')
                {
                    inLineComment = true;
                    i++;
                    continue;
                }

                if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }

                result.Append(c);
            }
            return result.ToString();
        }

        /// <summary>
        /// 屏幕滚动的偏移必须按「累加」求值，不是按「本段起点」重算。
        ///
        /// 原版 `ScreenScroll.Update` 是 `scrollOffset += scrollSpeed * Time.deltaTime`，
        /// 而 `scrollSpeed` 是事件写下去的**持续值** —— 两条连续滚动事件之间
        /// 原版继续累加。按 `(t - 本段起点) * 本段速度` 重算会在交界处跳一下。
        ///
        /// 这一组测的是累加语义本身，用纯逻辑跑（不依赖 Unity）。
        /// </summary>
        private static void TestScreenScrollWalksOffsetsForward()
        {
            // 两条连续非零滚动：第二段的起点偏移 = 第一段跑过的量。
            //
            //   第 0 段：start=0.0, scroll=(1,0)
            //   第 1 段：start=2.0, scroll=(2,0)
            //
            // 第 1 段在 2.0 秒开始时，原版已经累加了 2.0 * 1 = (2,0)。
            // 按老写法（每段从零重算）这里会是 (0,0)，交界处画面就跳一下。
            float[] startX, startY;
            Preview.Timeline.ScreenScrollTrack.ComputeStartOffsets(
                new[] { 0.0, 2.0 },
                new[] { 1f, 2f },
                new[] { 0f, 0f },
                out startX, out startY);

            Program.CheckNear(0f, startX[0], 1e-6f, "滚动第一段起点偏移应为 0（组件刚启用）");
            Program.CheckNear(2f, startX[1], 1e-6f,
                "滚动第二段起点偏移应继承第一段：2.0 秒 × 速度 1 = 2");

            // 零滚动事件把累计归零。
            //
            // 原版零滚动是 `screenScroll.enabled = false`，而下一条非零事件
            // 重新启用组件时 `OnEnable` 会把 `scrollOffset` 清空。
            //
            //   第 0 段：start=0.0, scroll=(1,0)
            //   第 1 段：start=2.0, scroll=(0,0)   ← 停止，累计作废
            //   第 2 段：start=3.0, scroll=(5,0)   ← 重新启用，从 0 开始
            Preview.Timeline.ScreenScrollTrack.ComputeStartOffsets(
                new[] { 0.0, 2.0, 3.0 },
                new[] { 1f, 0f, 5f },
                new[] { 0f, 0f, 0f },
                out startX, out startY);

            Program.CheckNear(2f, startX[1], 1e-6f,
                "零滚动那一刻，组件里残留的偏移是上一段累计的 2（停用不清空，"
                + "只有重新启用时的 OnEnable 才清）");
            Program.CheckNear(0f, startX[2], 1e-6f,
                "零滚动之后的下一段必须从 0 重新开始（原版 OnEnable 会清空 offset）");

            // 求值：段内按 (t - 段起点) × 段速度，叠加在该段起始偏移上。
            Program.CheckNear(0.5f,
                Preview.Timeline.ScreenScrollTrack.EvaluateOffset(startX[2], 3.0, 5f, 0f, 3.1),
                1e-6f,
                "段内偏移 = 起始偏移 0 + (3.1 - 3.0) × 速度 5 = 0.5");

            // 零滚动的段，任何时刻偏移都是 0。
            Program.CheckNear(0f,
                Preview.Timeline.ScreenScrollTrack.EvaluateOffset(0f, 2.0, 0f, 0f, 2.5),
                1e-6f, "零滚动段内偏移恒为 0");
        }

        /// <summary>
        /// `SetText` 的求值：给定 `t`，某个 tag 该显示什么字。
        ///
        /// 原版 `ffxSetTextPlus.StartEffect` 是一次性的状态切换（没有 duration），
        /// 所以 `t` 时刻的文字 = `t` 之前**最后一条**命中该 tag 的事件写的字符串。
        /// `t` 之前一条都没命中 → 保持装饰物创建时的原始文字（调用方不写）。
        /// </summary>
        private static void TestSetTextTakesLatestBeforeTime()
        {
            Preview.Timeline.SetTextTrack track = new Preview.Timeline.SetTextTrack();
            track.Add(1.0, "A", "第一版");
            track.Add(3.0, "A", "第二版");
            track.Add(2.0, "B", "B 专用");
            track.Sort();

            string text;
            bool has = track.TryGetTextAt("A", 0.5, out text);
            Program.Check(!has, "t 在第一条事件之前：不应有文字（保持原始）");

            has = track.TryGetTextAt("A", 1.0, out text);
            Program.Check(has, "t 正好在事件起点：应命中");
            Program.CheckEqual("第一版", text, "t=1.0 时 A 应是第一版");

            has = track.TryGetTextAt("A", 2.9, out text);
            Program.Check(has, "t 在两条事件之间：应命中前一条");
            Program.CheckEqual("第一版", text, "t=2.9 时 A 仍是第一版");

            has = track.TryGetTextAt("A", 3.0, out text);
            Program.Check(has, "t 在第二条事件起点：应命中后一条");
            Program.CheckEqual("第二版", text, "t=3.0 时 A 应是第二版");

            has = track.TryGetTextAt("B", 1.0, out text);
            Program.Check(!has, "B 的事件在 t=2.0，t=1.0 时还未命中");

            has = track.TryGetTextAt("B", 2.0, out text);
            Program.Check(has, "t=2.0 时 B 应命中");
            Program.CheckEqual("B 专用", text, "B 的文字应正确");

            has = track.TryGetTextAt("C", 4.0, out text);
            Program.Check(!has, "没有任何事件命中 tag C");
        }

        /// <summary>
        /// 空 tag 按原版约定落到 "NO TAG"。
        ///
        /// 原生 `ffxSetTextPlus.Decode`：tag 按空格切，切不出东西就写 "NO TAG"
        /// （`Assembly-CSharp.decompiled.cs:72849`）。这和 MoveDecorations
        /// 那套「空 tag 等于无标签装饰物」是同一条约定。
        /// </summary>
        private static void TestSetTextEmptyTagBecomesNoTag()
        {
            Preview.Timeline.SetTextTrack track = new Preview.Timeline.SetTextTrack();
            track.Add(1.0, null, "无标签专用的字");
            track.Add(2.0, "   ", "同样无标签");
            track.Sort();

            string text;
            bool has = track.TryGetTextAt(null, 1.5, out text);
            Program.Check(has, "空 tag 应能命中 NO TAG 的事件");
            Program.CheckEqual("无标签专用的字", text, "空 tag 取的是 NO TAG 那条");

            has = track.TryGetTextAt("NO TAG", 3.0, out text);
            Program.Check(has, "查询 NO TAG 时应命中后写的那条");
            Program.CheckEqual("同样无标签", text, "t=3.0 时 NO TAG 应是第二条");
        }

        /// <summary>
        /// 一个事件可以带多个 tag（空格分隔），命中任意一个。
        /// </summary>
        private static void TestSetTextMultiTagMatchesAny()
        {
            Preview.Timeline.SetTextTrack track = new Preview.Timeline.SetTextTrack();
            track.Add(1.0, "A B", "多标签");
            track.Sort();

            string text;
            Program.Check(track.TryGetTextAt("A", 2.0, out text), "多 tag 事件应命中 A");
            Program.CheckEqual("多标签", text, "A 的文字应正确");
            Program.Check(track.TryGetTextAt("B", 2.0, out text), "多 tag 事件应命中 B");
            Program.CheckEqual("多标签", text, "B 的文字应正确");
            Program.Check(!track.TryGetTextAt("C", 2.0, out text), "多 tag 事件不该命中 C");
        }

        /// <summary>
        /// 同一时刻两条事件：**后加的那条赢**（谱面按书写顺序生效）。
        /// </summary>
        private static void TestSetTextLaterWinsOnSameTime()
        {
            Preview.Timeline.SetTextTrack track = new Preview.Timeline.SetTextTrack();
            track.Add(1.0, "A", "先写的");
            track.Add(1.0, "A", "后写的");
            track.Sort();

            string text;
            Program.Check(track.TryGetTextAt("A", 1.0, out text), "同刻两条应命中");
            Program.CheckEqual("后写的", text, "同一时刻后写的赢");
        }

        // ------------------------------------------------------------ 读源码

        /// <summary>
        /// 从测试程序的输出目录往上找仓库根，再读指定文件。
        ///
        /// 找不到就返回 null 并**报失败** —— 静默跳过等于断言失效，
        /// 而这个工程里"断言悄悄没跑"是比断言失败更糟的事。
        /// </summary>
        private static string ReadSource(string relativePath)
        {
            DirectoryInfo directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int depth = 0; directory != null && depth < 8; depth++)
            {
                string candidate = Path.Combine(directory.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }
                directory = directory.Parent;
            }

            Program.Check(false, "找不到被测源文件：" + relativePath
                + "（从 " + AppDomain.CurrentDomain.BaseDirectory + " 往上找）");
            return null;
        }
    }
}
