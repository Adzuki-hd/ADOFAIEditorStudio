using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ADOFAIEditorStudio
{
    internal static class EditorSceneInteraction
    {
        private enum SceneTargetKind
        {
            None,
            Decoration,
            Floor
        }

        private const float DragThresholdPixels = 6f;
        private static readonly Vector3[] viewportCorners = new Vector3[4];
        private static readonly List<Collider2D> temporaryFloorColliders = new List<Collider2D>();
        private static readonly List<GameObject> temporaryFloorObjects = new List<GameObject>();

        private static SceneTargetKind pendingKind;
        private static Vector2 pointerDownScreen;
        private static Vector2 dragOriginWorld;
        private static bool dragging;
        private static bool resumeAfterDrag;
        private static float dragTime;
        private static scrDecoration pendingDecoration;
        private static scrFloor pendingFloor;
        private static LevelEvent decorationSource;
        private static LevelEvent decorationKeyframe;

        // ---------------------------------------------------------------- 装饰物静态拖动
        //
        // 场景里拖**已经放好的**装饰物，改的是它**自己那个** AddDecoration
        // 事件的 `position`（格内偏移），**不动 `floor`**。
        //
        // 为什么不学着时间轴那样也改 floor：装饰物归属于某一格，画面里的拖动
        // 只是在格内挪它。改 floor 的话，时间轴上的块会跟着换格乱跳，
        // 而用户只是在画面里挪一个装饰物。（要和原版一样"挪到哪格就归哪格"，
        // 那是另一套，需要时再改 —— 见 DecorationKeyframesEnabled 那段。）

        /// <summary>静态拖动改的那个事件。</summary>
        private static LevelEvent decorationMoveSource;
        /// <summary>拖动前的 `position`（格内偏移，单位是格）。撤销要还原它。</summary>
        private static Vector2 decorationMoveOriginalPosition;
        private static bool decorationMoveActive;

        /// <summary>
        /// 此刻是不是**正在调一块装饰物**（媒体拖放中，或拖着已放好的装饰物）。
        ///
        /// 滚轮缩放相机的那个补丁要读它：调装饰物时滚轮归装饰物用，
        /// 否则纯滚轮会被原生拿走变成缩放画面 —— 实测就是
        /// "Alt / Ctrl 那几档能用，纯滚轮却在缩放画面"。
        /// </summary>
        internal static bool IsAdjustingDecoration
        {
            get { return mediaDropActive || decorationMoveActive; }
        }

        // 静态拖动时的**滚轮微调**值。和媒体拖放用的是同一套修饰键映射
        // （见 ApplyDecorationMoveAdjustments），区别只在于初值是从
        // **这个装饰物自己的事件**里读出来的，而不是从 100 起。
        private static float decorationMoveScale = 100f;
        private static float decorationMoveRotation;
        private static float decorationMoveOpacity = 100f;
        private static int decorationMoveDepth;
        private static float decorationMoveParallax;

        // 上面五个的**原始值**，撤销要还原的就是它们。
        private static float decorationMoveOriginalScale = 100f;
        private static float decorationMoveOriginalRotation;
        private static float decorationMoveOriginalOpacity = 100f;
        private static int decorationMoveOriginalDepth;
        private static float decorationMoveOriginalParallax;
        private static Vector2 decorationPositionAtDragStart;
        private static Vector2 decorationPivotOffsetAtDragStart;

        // ------------------------------------------------------------------ 媒体拖放
        //
        // 把缩略图从工作台的媒体面板拖进预览区，
        // 会即时创建一个装饰物。指针一进入 viewport 就立刻把装饰物建出来，
        // 好让用户看到的是真实对象而不是一个
        // 幻影；指针在别处松开就把它移除。滚轮
        // 修饰键可以在它还按着的时候微调（见 ApplyDropAdjustments）。
        private static bool mediaDropArmed;
        private static bool mediaDropActive;
        private static string mediaDropImage;
        private static string mediaDropAbsolutePath;
        private static LevelEvent mediaDropEvent;
        private static scrDecoration mediaDropDecoration;
        private static int mediaDropFloor = -1;

        /// <summary>
        /// 这次媒体拖动**锁定的那一格**。第一次进入画面时定下，之后不变。
        ///
        /// 原来每帧都按光标重新取格，于是光标每跨一格、事件的 floor 就变一次，
        /// 时间轴上的块跟着一格一格地跳 —— 而用户只是在画面里挪这个装饰物。
        /// 现在只在**第一次点到画面**时定一次，之后只改格内偏移。
        /// </summary>
        private static scrFloor mediaDropLockedFloor;

        // 滚轮累积出来的微调值，每次变化都写到事件上。
        private static float mediaDropScale = 100f;
        private static float mediaDropRotation;
        private static float mediaDropOpacity = 100f;
        private static int mediaDropDepth;
        // 视差是同时作用于两个轴的单一值：这个手势就是要让
        // 图片以不同速率跟随相机，而 X、Y 一起驱动，
        // 才能让图片移动时不发生错切。
        //
        // 默认 0，不是 100。scrParallax.SetTrans 算的是
        //   (camera - posCamAtStart) * multiplier + startPosition
        // 其中 multiplier = 0.01 * parallax，所以 100 得到的 multiplier 是 1，装饰物
        // 与相机一比一跟随 —— 这会把图片钉在屏幕上，完全忽略
        // 指针。原生拖动路径也依赖这一点：当 multiplier 是 1 时它会
        // 把该拖动轴清零。0 让装饰物固定在世界空间，正是
        // 「把它拖到我指着的地方」的含义。
        private static float mediaDropParallax;

        // ---- 参数栏联动（拖动预览时） ----------------------------------
        //
        // 拖动装饰物（媒体拖放 / 拖动已有装饰物）期间，滚轮 + 修饰键会实时改
        // 一个属性。参数栏要跟着：
        //   · 显示**正在拖的这个事件**（不切走时间轴的选中）；
        //   · 滚到被改的那一行并居中；
        //   · 那一行文字变绿；
        //   · 数字实时刷新。
        //
        // 这两项就是给它读的状态：正在改哪个键、值改过几次。
        // `adjustRevision` 每改一次 +1 —— 参数栏靠它判断「值变了要重画」，
        // 不能只靠 0.12 秒一次的选中轮询（那期间数字是旧的）。
        private static string activeAdjustKey;
        private static int adjustRevision;

        /// <summary>
        /// 这一帧的 Esc 是不是已经被「取消拖放」用掉了。
        ///
        /// **场景 Tick 和工作台 overlay 是两个 MonoBehaviour，执行顺序不保证。**
        /// 两边各自看 `Input.GetKeyDown(Escape)`：谁先取消掉拖放，后一个就看到
        /// 「没在拖」，于是把同一个 Esc 当成「退出工作台」—— 用户实测
        /// 「拖动媒体过程中 Esc 是退出 AES」。所以取消时把帧号记下来，
        /// 两边共用 `TryCancelDragWithEscape`，同一帧只消费一次。
        /// </summary>
        private static int dragEscapeConsumedFrame = -1;

        /// <summary>
        /// 此刻正在被拖动调整的事件；没在拖就返回 null。
        ///
        /// 媒体拖放读的是刚要落下的那个新装饰物，静态拖动读的是已有装饰物。
        /// 参数栏的临时显示以它为准。
        /// </summary>
        internal static LevelEvent ActiveAdjustEvent
        {
            get
            {
                if (mediaDropActive)
                {
                    return mediaDropEvent;
                }
                return decorationMoveActive ? decorationMoveSource : null;
            }
        }

        /// <summary>正在用滚轮调的那个属性键（`scale` / `rotation` / …）。</summary>
        internal static string ActiveAdjustKey
        {
            get { return activeAdjustKey; }
        }

        /// <summary>滚轮调整次数。参数栏每次看到它变化就重画一次数字。</summary>
        internal static int AdjustRevision
        {
            get { return adjustRevision; }
        }

        // 每格用固定倍数，而不是速度斜坡：这样快拨和慢拨
        // 落在同一个值上，滚轮才适合精调。
        // Input.GetAxis("Mouse ScrollWheel") 每格大约报 0.1，所以下面的格数
        // 是把那个原始值放大了；没有这步，一格只把缩放移动
        // 5%、旋转半度，用起来就像滚轮没反应。
        private const float ScrollNotchesPerUnit = 10f;
        private const float DropScalePerNotch = 1.12f;
        private const float DropRotatePerNotch = 5f;
        private const float DropOpacityPerNotch = 8f;
        private const int DropDepthPerNotch = 5;
        // 实际谱面里视差都写在 -100..100 内，所以每格 1 个单位：
        // 步子再大一点，两下就把整个可用范围越过去了。
        private const float DropParallaxPerNotch = 1f;

        /// <summary>
        /// 滚轮格数：原始轴值 × 放大系数 × 设置里的灵敏度。
        ///
        /// 两条施加路径（媒体拖放 / 拖动已有装饰物）都只从这里取 ——
        /// 它们是逐行对称的两份代码，各自乘一遍迟早漏一处，表现成
        /// 「拖进来的能调、拖已有的调不动」。
        ///
        /// 灵敏度收紧在 0.1~5：设置是从 XML 读进来的，写个 0 会把滚轮
        /// 整条关掉，而且现象看起来像坏了。
        /// </summary>
        private static float ScrollNotches(float scroll)
        {
            float sensitivity = Main.Settings == null
                ? 1f : Main.Settings.DecorationScrollSensitivity;
            return scroll * ScrollNotchesPerUnit * Mathf.Clamp(sensitivity, 0.1f, 5f);
        }

        /// <summary>
        /// 深度那一档要推几整步。
        ///
        /// 深度是整数属性，原先直接 `Mathf.RoundToInt(notches)`。灵敏度调到
        /// 1 以下时单格 notches 不到 0.5，取整成 0 —— 滚一整圈深度一动不动，
        /// 而且没有任何提示，看起来像「深度坏了」。这里改成不足一格也按一格
        /// 算，方向跟着滚轮走。
        /// </summary>
        private static int DepthSteps(float notches)
        {
            int steps = Mathf.RoundToInt(notches);
            if (steps != 0)
            {
                return steps;
            }
            return notches > 0f ? 1 : -1;
        }

        /// <summary>
        /// 工作台在媒体缩略图上开始拖动时调用。此时什么都不
        /// 创建；指针到达预览区后装饰物才出现。
        ///
        /// **只读模式直接不武装。** 投放的落点动作是"在预览视口里建一个装饰物"，
        /// 那是改谱面的动作 —— 只读模式本就该挡住，可这条链一路到场景交互都没查过
        /// `IsEditMode`（别的编辑入口都查了：时间轴拖动、参数栏、属性面板）。
        ///
        /// 挡在这里是因为两条入口都汇到这一个函数：uGUI 的媒体列表
        /// （`EditorStudioOverlay`）和 ImGui 的媒体面板（`EditorImGuiMediaPanel`）。
        ///
        /// 返回**有没有真的武装**。uGUI 那边靠它决定要不要停掉列表滚动 ——
        /// 不然只读模式下拖着卡片也只是把手势吞掉、什么都不发生。
        /// </summary>
        internal static bool ArmMediaDrop(string imageFilename, string absolutePath)
        {
            if (string.IsNullOrEmpty(imageFilename))
            {
                return false;
            }

            EditorStudioOverlay overlay = Main.Overlay;
            if (overlay != null && !overlay.AllowEdit())
            {
                return false;
            }

            CancelMediaDrop();
            mediaDropArmed = true;
            mediaDropImage = imageFilename;
            mediaDropAbsolutePath = absolutePath;
            return true;
        }

        internal static bool IsMediaDropActive
        {
            get { return mediaDropArmed || mediaDropActive; }
        }

        // ------------------------------------------------------------------ 剪贴板粘贴
        //
        // 把剪贴板里的图片落到谱面目录；`createDecoration` 为真时，
        // 再在播放头那一格建一个装饰物事件并绑上这张图。

        /// <summary>
        /// 粘剪贴板里的图片。
        ///
        /// `createDecoration = false` 时只把图片存进谱面目录（媒体页那一条路）。
        /// </summary>
        internal static bool PasteClipboardImage(bool createDecoration, out string status)
        {
            status = null;
            EditorStudioOverlay overlay = Main.Overlay;
            if (overlay != null && !overlay.AllowEdit())
            {
                // 只读模式：连文件都不落地 —— 往作者的谱面目录里写文件
                // 本身就是改他的东西，不该绕过只读闸。
                status = "只读模式不能粘贴";
                return false;
            }
            string directory = overlay == null ? null : overlay.ChartMediaDirectory;
            string relativeName;
            string error;
            if (!EditorClipboardImage.SaveToDirectory(directory, out relativeName, out error))
            {
                status = "剪贴板里没有可粘贴的图片"
                    + (string.IsNullOrEmpty(error) ? string.Empty : "：" + error);
                return false;
            }

            bool created = false;
            if (createDecoration)
            {
                int floorSeqID = FloorSeqIdAtPlayhead();
                created = CreateDecorationFromImage(relativeName, floorSeqID, out error);
            }

            // 媒体库要重扫一遍，新图才会出现在媒体页里。
            if (overlay != null)
            {
                overlay.RefreshMedia();
            }

            if (!createDecoration)
            {
                status = "已把图片存进谱面目录：" + relativeName;
            }
            else if (created)
            {
                status = "已粘贴图片到播放头所在格（" + relativeName + "）";
            }
            else
            {
                status = "图片已存进谱面目录，但建装饰物失败：" + error;
            }

            EditorPlaybackBridge.RequestEvaluatorRebuild("clipboard-paste");
            return true;
        }

        /// <summary>播放头现在停在哪一格（返回格号）。谱面为空时返回 0。</summary>
        private static int FloorSeqIdAtPlayhead()
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return 0;
            }
            float time = EditorPlaybackBridge.ReadSnapshot().CurrentTime;
            int index = 0;
            for (int i = 0; i < editor.floors.Count; i++)
            {
                if (editor.floors[i].entryTime <= time)
                {
                    index = i;
                }
                else
                {
                    break;
                }
            }
            scrFloor floor = editor.floors[index];
            return floor == null ? 0 : floor.seqID;
        }

        /// <summary>
        /// 在指定格上建一个装饰物事件，并绑上刚粘进来的图。
        ///
        /// 字段和拖放建的那一套（`TryCreateMediaDrop`）保持一致 ——
        /// 两条路建出来的装饰物不该有差别。
        /// </summary>
        internal static bool CreateDecorationFromImage(string relativeImage, int floorSeqID,
            out string error)
        {
            error = null;
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                error = "编辑器未就绪";
                return false;
            }
            if (!CanCreateDecorationCommand())
            {
                error = "只读模式不能改谱面";
                return false;
            }
            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null)
            {
                error = "装饰物管理器没就绪";
                return false;
            }

            LevelEvent decoration = new LevelEvent(floorSeqID, LevelEventType.AddDecoration);
            SetEnabled(decoration, "decorationImage", relativeImage);
            SetEnabled(decoration, "tag", CreateUniqueDecorationTag(manager));
            SetEnabled(decoration, "relativeTo", DecPlacementType.Tile);
            // 落点：播放头那一格的正中（position 是相对格原点的格单位）。
            SetEnabled(decoration, "position", Vector2.zero);
            SetEnabled(decoration, "scale", new Vector2(100f, 100f));
            SetEnabled(decoration, "rotation", 0f);
            SetEnabled(decoration, "opacity", 100f);
            SetEnabled(decoration, "depth", 0);
            SetEnabled(decoration, "parallax", Vector2.zero);
            SetEnabled(decoration, "syncFloorDepth", false);

            editor.AddDecoration(decoration);
            if (!ContainsDecoration(editor, decoration))
            {
                error = "创建失败";
                return false;
            }
            EditorCommandHistory.RecordDecorationCreate(editor, decoration,
                editor.decorations.IndexOf(decoration));
            return true;
        }

        /// <summary>
        /// 这次媒体拖动**已经真的把装饰物建出来了**（指针进过画面）。
        ///
        /// 和 `IsMediaDropActive` 差一个"只是武装了、还没建"。
        /// 媒体页要靠它决定还画不画吸附指针的缩略图幻影：
        /// 建出来之后画面上已经有真图在跟着指针动，幻影再出来就是重影。
        /// </summary>
        internal static bool HasActiveMediaDrop
        {
            get { return mediaDropActive; }
        }

        /// <summary>
        /// 驱动媒体拖放手势。从 Tick 驱动，这样它与现有的场景拖动
        /// 共用同一套 viewport 几何和指针状态。
        /// </summary>
        private static void TickMediaDrop(RectTransform viewport)
        {
            if (!mediaDropArmed && !mediaDropActive)
            {
                return;
            }

            // Esc 取消这次拖放：在 `Tick` 里统一先判（见 `TryCancelDragWithEscape`），
            // 这里不再重复处理。

            // 松开按键即提交或丢弃（判据见下面那段说明）。
            if (Input.GetMouseButtonUp(0))
            {
                // **建出来之后，在哪儿松手都算落下。**
                //
                // 原来是「松手时不在视口里就丢弃」。可这个手势建出来的装饰物
                // 经常要摆到画面边缘之外（一张大背景图只露一角就是常见写法），
                // 那时指针必须能拖出视口 —— 旧规则等于一拖出去就把刚摆好的东西删了，
                // 用户只能改参数去凑。
                //
                // 现在"丢弃"只剩一条路：**从没进过视口**（那时压根没建）。
                // 建出来之后想反悔用 Ctrl+Z —— 提交时记了撤销记录。
                bool kept = mediaDropActive;
                if (kept)
                {
                    // 已提交：记下这次创建，好让 Ctrl+Z 能再把它删掉。记在这里
                    // 而不是创建时记，这样被放弃的拖动不留记录。
                    scnEditor dropEditor = scnEditor.instance;
                    if (dropEditor != null && dropEditor.decorations != null && mediaDropEvent != null)
                    {
                        EditorCommandHistory.RecordDecorationCreate(
                            dropEditor,
                            mediaDropEvent,
                            dropEditor.decorations.IndexOf(mediaDropEvent));
                    }

                    // **探针：松手那一刻，事件的 position、组件的 startPos、
                    // 组件的 pivotPosVec 各自在哪。**
                    //
                    // 这三者只要不一致，「松手后位置变了」就一定会出现：
                    // 松手会触发求值器重建，重建的起点读的是 `startPos`，
                    // 而不是拖动时写进去的 `pivotPosVec`。
                    if (Main.VerboseLog && mediaDropEvent != null && mediaDropDecoration != null)
                    {
                        object rawPosition;
                        mediaDropEvent.TryGet<object>("position", out rawPosition);
                        Main.Logger.Log("[MediaDrop] 松手：event.floor=" + mediaDropEvent.floor
                            + " event.position=" + rawPosition
                            + " startPos=" + mediaDropDecoration.startPos
                            + " pivotPosVec=" + mediaDropDecoration.pivotPosVec
                            + " placement=" + mediaDropDecoration.placementType);
                    }
                }

                bool wasDropping = mediaDropActive;
                // **重建要带上刚建的那个事件**（下面清引用之前先留一份）。
                // 它决定这次重建走快通道还是全量重建，见下面那段说明。
                LevelEvent droppedEvent = mediaDropEvent;
                mediaDropArmed = false;
                mediaDropActive = false;
                mediaDropDecoration = null;
                mediaDropEvent = null;
                mediaDropFloor = -1;
                mediaDropLockedFloor = null;
                // 手势结束：参数栏回到正常选中，绿色高亮撤掉。
                ClearAdjustTracking();

                // 关卡的装饰物数量变了，求值器缓存的快照随之
                // 失效。现在才重建 —— 而不是在装饰物
                // 创建的那一刻 —— 有两重意义：重建会重跑 Analyze，
                // 它会重新读取每个装饰物自己的缩放/透明度/视差，作为新的
                // 基线，于是拖动时用滚轮做的微调就成了
                // 求值器驱动所用的值。在拖动中途做还会把播放头
                // 弹回去，因为新会话会重置时钟。
                //
                // **必须把事件传进去（不能像以前那样传 null）。**
                // `AddDecoration` 被 `IsFloorStateNeutral` 判为「不动格状态」，
                // 于是 `RequestEvaluatorRebuild` 走「只重新分析、不销毁会话」的
                // 快通道。传 null 会强制全量重建 —— 那要 `End()` 每个域：
                // `DecorationCore.EndSession` 会把老遮罩管线还原，画面在那一帧
                // 退回编辑器态（用户看到的就是「松手后一瞬遮罩没裁剪 /
                // 大图闪一下」），播放头也会跳一下。
                if (wasDropping || kept)
                {
                    EditorPlaybackBridge.RequestEvaluatorRebuild("media-drop", droppedEvent);
                }
                return;
            }

            // **建出来之前：只有指针真的进了画面才开始。**
            //
            // 这一步同时是"从缩略图起手、到时间轴上松手不该留下东西"的保证。
            // 建出来之后（`mediaDropActive`）就再也不看 inside 了 ——
            // 摆到画面边缘之外正是这个手势要支持的动作，见上面松手那段。
            if (!mediaDropActive)
            {
                if (!IsScreenPointInside(viewport, Input.mousePosition))
                {
                    return;
                }
                if (!TryCreateMediaDrop(viewport))
                {
                    return;
                }
            }

            ApplyDropAdjustments();
            MoveMediaDropToPointer(viewport);
        }

        private static bool IsScreenPointInside(RectTransform viewport, Vector2 screenPoint)
        {
            return viewport != null
                && RectTransformUtility.RectangleContainsScreenPoint(viewport, screenPoint, null);
        }

        private static bool TryCreateMediaDrop(RectTransform viewport)
        {
            if (!CanCreateDecorationCommand())
            {
                return false;
            }

            scnEditor editor = scnEditor.instance;

            // 先构造 event，填好内容，最后才交给编辑器。
            //
            // AddDecoration(LevelEventType) 自己把两半都做了 —— 它创建事件，
            // 紧接着调用 scrDecorationManager.CreateDecoration，其 Setup() 会读
            // decorationImage。所以之后才赋图片就太晚了：
            // 装饰物已经带着空图片建好了，于是它存在、会被保存，
            // 重载后也会出现，但工作台开着时它什么都不画。
            // floor 由 MoveMediaDropToPointer 在同一帧赋值；事件只需要一个
            // 合法的起始值，好让 CreateDecoration 能解析出父 floor。
            LevelEvent decoration = new LevelEvent(0, LevelEventType.AddDecoration);

            // LevelEvent(floor, type) 已经用 propertiesInfo 的 value_default
            // 播种了每个属性，所以这里只碰这个手势驱动的那些。手工
            // 全列一遍既多余又错误 —— 它猜了根本不存在的
            // 枚举名（FailHitboxType），还会把本来正常的默认值标成禁用。
            SetEnabled(decoration, "decorationImage", mediaDropImage);
            SetEnabled(decoration, "tag", CreateUniqueDecorationTag(scrDecorationManager.instance));
            SetEnabled(decoration, "relativeTo", DecPlacementType.Tile);
            SetEnabled(decoration, "position", Vector2.zero);
            SetEnabled(decoration, "scale", new Vector2(100f, 100f));
            SetEnabled(decoration, "rotation", 0f);
            SetEnabled(decoration, "opacity", 100f);
            SetEnabled(decoration, "depth", 0);
            SetEnabled(decoration, "parallax", Vector2.zero);

            // 这个开着时，SetDepth 提前返回并复制父 floor 的排序，
            // 完全忽略 depth 值 —— 于是对任何保留它的装饰物，Shift+滚轮
            // 微调都毫无作用。谱面都把它写成 false
            // （两个测试谱都显式这么写），所以跟着写，别信默认值。
            SetEnabled(decoration, "syncFloorDepth", false);

            // 不用 scnEditor.undoStates 做门槛：它可能已经被替换掉，
            // 快照被挪到别处，所以那个字段说明不了编辑器是否可用。
            // 丢弃提交之后才把撤销记录写进工作台自己的历史，
            // 而不是在这里 —— 被取消的拖动不能留下历史。
            editor.AddDecoration(decoration);
            if (!ContainsDecoration(editor, decoration))
            {
                ReportSelection("无法创建装饰物");
                mediaDropArmed = false;
                return false;
            }

            // **让时间轴立刻重读谱面。**
            //
            // 媒体拖放时用户正看着预览画面，而时间轴的刷新是 0.5 秒一轮的轮询，
            // 不催一下会以为"拖进来了但时间轴上没有"。
            // 只重读数据，**不滚动** —— 新块就近填空落下，抢视口反而添乱。
            RefreshTimelineAfterDrop();

            mediaDropEvent = decoration;
            mediaDropActive = true;
            mediaDropScale = 100f;
            mediaDropRotation = 0f;
            mediaDropOpacity = 100f;
            mediaDropDepth = 0;

            // 这里不调 UpdateDecorationObjects()。这个装饰物已由 AddDecoration
            // 经 scrDecorationManager.CreateDecoration 创建，而批量刷新开头就是
            // decManager.ClearDecorations() —— 它会销毁每一个装饰物再重建。
            // 预览求值器按状态缓存着 scrDecoration 引用（见
            // DecorationCorePreviewDomain.Evaluate），不会重新解析，所以一次重建会让
            // 其余每个装饰物都绑定到已销毁对象上，全都不再被
            // 驱动 —— 这就是拖放时它们消失的原因。
            mediaDropDecoration = FindDecorationFor(decoration);
            ReportSelection("新装饰物 · " + mediaDropImage
                + "     滚轮 缩放  ·  Alt 旋转  ·  Ctrl 透明度  ·  Shift 深度  ·  Ctrl+Shift 平行");
            return true;
        }

        private static bool ContainsDecoration(scnEditor editor, LevelEvent decoration)
        {
            if (editor == null || editor.decorations == null || decoration == null)
            {
                return false;
            }

            return editor.decorations.Contains(decoration);
        }

        private static scrDecoration FindDecorationFor(LevelEvent source)
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null || source == null)
            {
                return null;
            }

            for (int i = 0; i < manager.allDecorations.Count; i++)
            {
                scrDecoration decoration = manager.allDecorations[i];
                if (decoration != null && ReferenceEquals(decoration.sourceLevelEvent, source))
                {
                    return decoration;
                }
            }

            return null;
        }

        /// <summary>
        /// 把滚轮修饰键施加到活装饰物上。每个分支都写整套
        /// 属性，好让单个事件带上全部四项调整。
        /// </summary>
        private static void ApplyDropAdjustments()
        {
            LevelEvent decoration = mediaDropEvent;
            if (decoration == null)
            {
                return;
            }

            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.0001f)
            {
                float notches = ScrollNotches(scroll);
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                {
                    mediaDropRotation += notches * DropRotatePerNotch;
                    ReportAdjustment("rotation", "旋转  " + mediaDropRotation.ToString("0.#") + "°");
                }
                else if (shift && control)
                {
                    // 先于任何单修饰键分支检查：Shift+Ctrl 是视差那一对，
                    // 否则下面那两个单修饰键分支会把它吞掉。
                    mediaDropParallax = Mathf.Clamp(
                        mediaDropParallax + notches * DropParallaxPerNotch, -200f, 200f);
                    ReportAdjustment("parallax", "平行  X/Y  " + mediaDropParallax.ToString("0"));
                }
                else if (control)
                {
                    mediaDropOpacity = Mathf.Clamp(
                        mediaDropOpacity + notches * DropOpacityPerNotch, 0f, 100f);
                    ReportAdjustment("opacity", "透明度  " + mediaDropOpacity.ToString("0") + "%");
                }
                else if (shift)
                {
                    mediaDropDepth += DepthSteps(notches) * DropDepthPerNotch;
                    ReportAdjustment("depth", "深度  " + mediaDropDepth);
                }
                else
                {
                    mediaDropScale = Mathf.Clamp(
                        mediaDropScale * Mathf.Pow(DropScalePerNotch, notches), 1f, 20000f);
                    ReportAdjustment("scale", "缩放  " + mediaDropScale.ToString("0") + "%");
                }
            }

            decoration["scale"] = new Vector2(mediaDropScale, mediaDropScale);
            decoration["rotation"] = mediaDropRotation;
            decoration["opacity"] = mediaDropOpacity;
            decoration["depth"] = mediaDropDepth;
            decoration["parallax"] = new Vector2(mediaDropParallax, mediaDropParallax);
        }

        /// <summary>
        /// 把装饰物的旋转设成**作者写的那个绝对值**。
        ///
        /// **不能直接 `SetRotation(value)`。** 原生 `scrDecoration.Setup` 的语义是
        ///
        ///     startRot = 作者写的 rotation;   // 绝对基准
        ///     SetRotation(0f);               // rotAngle 从 0 起步
        ///
        /// 而 `SetRotation(a)` 算的是 `startRot + a`（反编译 `scrDecoration.cs:283-286`）。
        /// 于是 `SetRotation(75)` 得到的是「`startRot` + 75」：拖动时看着对，
        /// 只是因为 `startRot` 还停在创建时的 0；一旦求值器重建（它按原生语义
        /// 以 `Rotation = 0` 播种、再 `SetRotation(0)`），画面就回到 `startRot` ——
        /// 用户看到的就是「松手后旋转被重置」。
        ///
        /// 2026-12-07 的探针日志证实了这一点：松手时事件 `rotation=75`、
        /// 组件 `rot=75`；重建后事件仍是 75，组件 `rot=0`。
        ///
        /// 正确写法是把绝对值写进 `startRot`，再 `SetRotation(0f)` ——
        /// 和原生 `Setup` 逐字一致，之后求值器叠上来的相对旋转也在同一基准上。
        /// </summary>
        private static void ApplyAuthorRotation(scrDecoration decoration, float authorRotation)
        {
            if (decoration == null)
            {
                return;
            }
            decoration.startRot = authorRotation;
            decoration.SetRotation(0f);
        }

        /// <summary>
        /// 滚轮调整的实时读数。读的就是事件写入所用的那些值，
        /// 所以屏幕上的数字就是会被保存的数字。
        ///
        /// `key` 是参数栏里对应的属性键：参数栏要靠它滚到那一行、把那一行标绿。
        /// `adjustRevision` 每次 +1，参数栏据此知道「值变了，该重画了」。
        /// </summary>
        private static void ReportAdjustment(string key, string value)
        {
            activeAdjustKey = key;
            adjustRevision++;
            if (Main.Overlay != null)
            {
                Main.Overlay.SetAdjustmentStatus(value);
            }
        }

        /// <summary>
        /// 手势结束（松手 / Esc 取消）时清掉「正在调哪一项」。
        ///
        /// **也要让 revision 变一次**：参数栏读到变化才会重画，
        /// 把绿色的那一行恢复成正常颜色。
        /// </summary>
        private static void ClearAdjustTracking()
        {
            if (activeAdjustKey == null)
            {
                return;
            }
            activeAdjustKey = null;
            adjustRevision++;
        }

        private static void MoveMediaDropToPointer(RectTransform viewport)
        {
            // **允许落点在视口外。** 见 `TryScreenToWorld` 的 `allowOutside`：
            // 把图摆到画面边缘之外时指针会离开视口，这里不夹才有得摆。
            if (mediaDropEvent == null
                || !TryScreenToWorld(viewport, Input.mousePosition, out Vector2 world, true))
            {
                return;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            // **落格 = 播放头所在的那一格**，而且只在第一次进入画面时定一次。
            //
            // 原来按光标取格：光标每跨一格，事件的 floor 就变一次，时间轴上
            // 的块跟着一格一格地跳 —— 而用户只是在画面里挪这个装饰物。
            // 改成绑播放头之后，拖到哪里都落在同一格上，块**不会动**，
            // 画面里的移动只体现为**格内偏移**。
            bool firstBind = mediaDropLockedFloor == null;
            scrFloor floor = mediaDropLockedFloor;
            if (firstBind)
            {
                int floorIndex = FindFloorIndexAtTime(editor,
                    EditorPlaybackBridge.ReadSnapshot().CurrentTime);
                if (floorIndex < 0)
                {
                    return;
                }

                floor = editor.floors[floorIndex];
                if (floor == null)
                {
                    return;
                }

                mediaDropLockedFloor = floor;
                mediaDropFloor = floor.seqID;
                mediaDropEvent.floor = floor.seqID;
                mediaDropEvent["relativeTo"] = DecPlacementType.Tile;
            }

            if (floor == null)
            {
                return;
            }

            // **锚点永远是锁定那一格的位置**，不能跟着光标走 ——
            // 否则格内偏移每帧都算出 0，图就贴在光标上、不跟轨道了。
            float tileSize = Mathf.Max(0.0001f, ADOBase.controller.tileSize);
            Vector3 anchor = floor.transform.position;
            Vector2 local = new Vector2(
                (world.x - anchor.x) / tileSize,
                (world.y - anchor.y) / tileSize);

            mediaDropEvent["position"] = local;

            scrDecoration decoration = mediaDropDecoration;
            if (decoration == null)
            {
                mediaDropDecoration = FindDecorationFor(mediaDropEvent);
                decoration = mediaDropDecoration;
                if (decoration == null)
                {
                    return;
                }
            }

            // **锚点 `startPos` 每帧都要按当前的 `position` 重算一次。**
            //
            // 这是「拖进预览、松手之后位置不对」的根因。
            //
            // `startPos` 由 `SetPlacementType` 从
            // `(Vector2)sourceLevelEvent["position"] * tileSize + 格世界坐标` 算出来，
            // 原来**只在锁格那一帧算过一次**。之后整个拖动过程只改事件的
            // `position` 和组件的 `pivotPosVec`，`startPos` 一直停在「指针刚进入
            // 预览视口」那个位置。
            //
            // 而松手后 `RequestEvaluatorRebuild("media-drop")` 会让求值器重建，
            // 重建的起点是按作者数据算的（`DecorationCorePreviewDomain.AuthorPosition`
            // → `decoration.startPos`）。于是重建一跑，图就跳回入场点 ——
            // 拖动时明明跟着指针，松手却跑到别处。
            //
            // 重算一次是廉价的（一次列表下标 + 两次向量运算），所以每帧都做，
            // 不只在松手那一帧 —— 中途任何一次求值器重建都不会再让图跳走。
            decoration.SetPlacementType(DecPlacementType.Tile);
            // 和事件一样用 seqID —— 它俩是同一个格号的两种表示。
            decoration.parentFloorNum = floor.seqID;
            decoration.parentFloor = floor;

            // 与 DecorationCorePreviewDomain 施加的顺序一致，这样预览自己的写入器
            // 和这里对装饰物的位置看法一致。
            Vector2 worldPosition = new Vector2(
                anchor.x + local.x * tileSize,
                anchor.y + local.y * tileSize);
            // 事件值是百分比，而 SetScale 收的是倍数：
            // DecorationCorePreviewDomain 算的是 `target = value.Scale.x / 100f`，
            // 装饰物自己的 scaleVec 本来就在同一倍数空间。把百分比
            // 原样透传会把图片画成 100 倍，刚拖下来的装饰物
            // 填满整个屏幕就是这个原因。
            decoration.SetPosition(worldPosition, decoration.pivotOffsetVec);
            // **旋转走 `startRot`，不能直接交给 SetRotation**（见 ApplyAuthorRotation）。
            ApplyAuthorRotation(decoration, mediaDropRotation);
            decoration.SetScale(new Vector2(mediaDropScale / 100f, mediaDropScale / 100f));
            decoration.SetOpacity(Mathf.Clamp01(mediaDropOpacity / 100f));

            // depth 必须过一遍 setter，和原生效果的做法一模一样
            // （"if (depthUsed) dec.SetDepth(targetDepth)"）。只写事件数据会
            // 让值存下来却从不绘制，于是 Shift+滚轮改的是一个没人看得见的
            // 数字。SetDepth 把 depth 映射到排序层和 order，负值进
            // "Default" 层，正值进 "Bg"，所以负 depth
            // 会把图片放到轨道后面。
            decoration.SetDepth(mediaDropDepth);

            // 视差同理：真正写 multiplier_x/y 的是 SetParallax（按 value * 0.01），
            // 它还会重跑屏幕夹取，所以光改事件值屏幕上什么都不会变。
            decoration.SetParallax(
                new Vector2(mediaDropParallax, mediaDropParallax),
                DecPlacementType.Tile);
        }

        /// <summary>
        /// **播放头所在的那一格**（返回 `editor.floors` 里的下标）。
        ///
        /// 判定和时间轴 / 参数栏一致：最后一个 `entryTime ≤ 播放头` 的格。
        ///
        /// 媒体的落格用它，而**不再按光标取** —— 按光标取的话，光标每跨一格
        /// 事件的 floor 就变一次，时间轴上的块跟着一格一格地跳，
        /// 而用户只是在画面里挪这个装饰物。绑播放头之后拖到哪都落在同一格，
        /// 块不会动，画面里的移动只体现为格内偏移。
        /// </summary>
        private static int FindFloorIndexAtTime(scnEditor editor, float time)
        {
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return -1;
            }

            int low = 0;
            int high = editor.floors.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                scrFloor floor = editor.floors[middle];
                if (floor != null && Convert.ToSingle(floor.entryTime) <= time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return Mathf.Clamp(low - 1, 0, editor.floors.Count - 1);
        }

        /// <summary>
        /// 丢弃进行中的装饰物。用编辑器自己的移除方式，好让关卡数据、
        /// 装饰物管理器和选中状态保持一致。
        /// </summary>
        internal static void RemoveMediaDrop()
        {
            LevelEvent decoration = mediaDropEvent;
            scrDecoration doomed = mediaDropDecoration;
            mediaDropEvent = null;
            mediaDropActive = false;
            mediaDropDecoration = null;
            mediaDropFloor = -1;
            mediaDropLockedFloor = null;
            // 手势没了，「正在调哪一项」也要清，否则参数栏会一直保持绿色的那一行。
            ClearAdjustTracking();

            if (decoration == null)
            {
                return;
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.decorations == null)
            {
                return;
            }

            scrDecorationManager manager = scrDecorationManager.instance;

            try

            {
                // skipDecorationUpdate: true 至关重要。默认路径会调
                // UpdateDecorationObjects()，它以 decManager.ClearDecorations() 开头，
                // 从关卡数据重建每一个装饰物 —— 销毁了预览求值器
                // 仍持有引用的那些对象，结果屏幕上其他每个
                // 装饰物都被干掉。改为只拆除这一个。
                editor.RemoveEvent(decoration, skipDecorationUpdate: true);
            }
            catch (Exception exception)
            {
                Main.Logger.Error("[MediaDrop] could not remove decoration: " + exception.Message);
            }

            if (doomed != null)
            {
                if (manager != null && manager.allDecorations != null)
                {
                    manager.allDecorations.Remove(doomed);
                    if (manager.taggedDecorations != null && doomed.tags != null)
                    {
                        foreach (string tag in doomed.tags)
                        {
                            List<scrDecoration> bucket;
                            if (manager.taggedDecorations.TryGetValue(tag, out bucket) && bucket != null)
                            {
                                bucket.Remove(doomed);
                            }
                        }
                    }
                }
                if (doomed.gameObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(doomed.gameObject);
                }
            }
        }

        internal static void CancelMediaDrop()
        {
            mediaDropArmed = false;
            RemoveMediaDrop();
        }

        /// <summary>
        /// 让时间轴立刻重读一遍谱面。
        ///
        /// 拖放会增删装饰物，而时间轴自己只是 0.5 秒轮询一次；不催的话
        /// 用户会看到「图已经放下/取消了，时间轴上还挂着/还空着」。
        /// 只重读数据，**不滚动** —— 抢视口反而添乱。
        /// </summary>
        private static void RefreshTimelineAfterDrop()
        {
            EditorStudioOverlay dropOverlay = Main.Overlay;
            EditorTimelineView dropTimeline = dropOverlay == null ? null : dropOverlay.Timeline;
            if (dropTimeline != null)
            {
                dropTimeline.RefreshDataNow();
            }
        }

        /// <summary>
        /// 这一帧的 Esc 如果是在拖放/拖动途中按的，就用来取消它，并返回 true。
        ///
        /// **调用方有两个**（场景 Tick、工作台 overlay 的逐层退出），顺序不定，
        /// 所以这里用帧号记账：同一帧只消费一次，第二个调用方直接拿到 true，
        /// 不会再把这次 Esc 当成「退出工作台」。
        ///
        /// - 媒体拖放：删掉新建的装饰物，**不留撤销记录**（记录只在松手时写）；
        /// - 拖动已有装饰物：位置和滚轮微调五项全部还原，同样不写撤销记录。
        /// </summary>
        internal static bool TryCancelDragWithEscape()
        {
            if (dragEscapeConsumedFrame == Time.frameCount)
            {
                return true;
            }
            if (!Input.GetKeyDown(KeyCode.Escape))
            {
                return false;
            }

            if (mediaDropArmed || mediaDropActive)
            {
                bool hadDecoration = mediaDropActive;
                CancelMediaDrop();
                RefreshTimelineAfterDrop();
                ReportSelection(hadDecoration
                    ? "已取消拖放，装饰物已移除"
                    : "已取消拖放");
                dragEscapeConsumedFrame = Time.frameCount;
                return true;
            }

            if (decorationMoveActive)
            {
                CancelDecorationMove();
                dragEscapeConsumedFrame = Time.frameCount;
                return true;
            }

            return false;
        }

        internal static void ReportMediaRefresh()
        {
            ReportSelection("媒体列表已刷新");
        }

        internal static bool IsCapturingPointer
        {
            get { return pendingKind != SceneTargetKind.None && Input.GetMouseButton(0); }
        }

        internal static void Reset()
        {
            pendingKind = SceneTargetKind.None;
            dragging = false;
            resumeAfterDrag = false;
            pendingDecoration = null;
            pendingFloor = null;
            decorationSource = null;
            decorationKeyframe = null;
            decorationMoveSource = null;
            decorationMoveOriginalPosition = Vector2.zero;
            decorationMoveActive = false;
            // 静态拖动结束也走这里：参数栏要撤掉绿色高亮并从临时事件上退回。
            ClearAdjustTracking();
            CleanupTemporaryFloorColliders();
        }

        internal static void Tick(RectTransform viewport, EditorPlaybackSnapshot snapshot)
        {
            if (viewport == null || scnEditor.instance == null)
            {
                CancelMediaDrop();
                Reset();
                return;
            }

            // 指针探针（设置 → 开发者，默认关）：左键按下的那一帧记一行。
            //
            // 查的是「拖时间轴顶边时点穿选中装饰物」。原生 `scnEditor.HandleMouseActions`
            // 用 `EventSystem.current.IsPointerOverGameObject()` 决定要不要走选中
            // （反编译 44294 / 44501 行），所以这里必须把**那个值**一起打出来 ——
            // 只看我们自己的矩形判定推不出结论。
            if (Main.Settings != null && Main.Settings.PointerProbe
                && Input.GetMouseButtonDown(0) && Main.Overlay != null)
            {
                Vector2 down = Input.mousePosition;
                EventSystem events = EventSystem.current;
                Main.Logger.Log("[PointerProbe] down=" + down
                    + " overUI=" + (events != null && events.IsPointerOverGameObject())
                    + " inViewport=" + RectTransformUtility.RectangleContainsScreenPoint(
                        viewport, down, null)
                    + " inTimeline=" + Main.Overlay.IsPointerInsideTimeline(down)
                    + " timelineCapture=" + EditorTimelineView.IsAnyPointerCapture
                    + " sceneCapture=" + IsCapturingPointer
                    + " " + Main.Overlay.DescribePointerRects(down));
            }

            // **有模态弹窗盖着时，指针一概不归预览。**
            //
            // 这里直读 `Input.GetMouseButtonDown`，绕开了 uGUI 的事件系统 ——
            // 窗口遮罩虽然吃 uGUI 射线，却拦不住这条路径。于是开着设置窗口
            // 点预览区域会选中最底下的装饰物（用户报的"点穿"）。
            //
            // 判据放在最前面、并且**顺手 Reset**：弹窗是这一帧才开的，
            // 上一帧可能已经按下去了（`pendingKind` 有值），不 Reset 的话
            // 松手时还会走完那一次选中。
            if (Main.Overlay != null && Main.Overlay.IsModalWindowOpen)
            {
                Reset();
                return;
            }

            // **拖放/拖动途中的 Esc 先用来取消它。**
            //
            // 放在模态弹窗判断之后、`TickMediaDrop` 之前：媒体拖放可能是
            // 「已武装未建图」，也可能已经建了；两种都要在这里掐断。
            // 这一帧的 Esc 记账后，工作台 overlay 那一层就不会再当成退出。
            if (TryCancelDragWithEscape())
            {
                return;
            }

            TickMediaDrop(viewport);

            // 媒体拖放活着时独占指针；否则下面那段场景拖动
            // 也会去抓刚创建的那个装饰物。
            if (mediaDropArmed || mediaDropActive)
            {
                return;
            }

            // `TryCancelDragWithEscape`（本函数开头）已经处理了拖动已有装饰物的 Esc：
            // 位置和滚轮微调五项全部还原，且不写撤销记录。

            bool pointerInside = RectTransformUtility.RectangleContainsScreenPoint(viewport, Input.mousePosition, null);
            if (Input.GetMouseButtonDown(0) && pointerInside)
            {
                BeginPointer(viewport);
            }

            if (Input.GetMouseButton(0) && pendingKind != SceneTargetKind.None)
            {
                float distance = Vector2.Distance(pointerDownScreen, Input.mousePosition);
                if (!dragging && distance >= DragThresholdPixels)
                {
                    BeginDrag(viewport, snapshot);
                }
                if (dragging)
                {
                    UpdateDrag(viewport);
                }
            }

            if (Input.GetMouseButtonUp(0) && pointerInside)
            {
                // **定位模式的回退路径。**
                //
                // 正常那条是：点轨道 → 原生 `SelectFloor` → `SelectFloor` 补丁
                // → 跳转。但它依赖 `PickObject` 命中格子的碰撞体 —— 预览期间
                // 那些碰撞体是临时生成的（`GenerateNearbyFloorColliders`），
                // 命中不了就什么都不会发生，表现就是「点了没反应」。
                //
                // 所以这里不再依赖拾取：只要没命中格子、也没在拖东西，
                // 就按**指针的世界坐标**找最近的一格（半径和临时碰撞体用的
                // 同一个 range），命中就直接跳过去。两条路最终都走同一次走位。
                if (!dragging
                    && pendingKind != SceneTargetKind.Floor
                    && Main.Settings != null
                    && Main.Settings.LocateOnTrackClick)
                {
                    TryLocateAtPointer(viewport);
                }
            }

            if (Input.GetMouseButtonUp(0) && pendingKind != SceneTargetKind.None)
            {
                EndPointer();
            }
        }

        private static void BeginPointer(RectTransform viewport)
        {
            Reset();
            pointerDownScreen = Input.mousePosition;
            GameObject target = PickObject(viewport, pointerDownScreen);
            if (target == null)
            {
                return;
            }

            scrDecoration decoration = target.GetComponentInParent<scrDecoration>();
            if (decoration != null && decoration.sourceLevelEvent != null && decoration.GetVisible())
            {
                pendingKind = SceneTargetKind.Decoration;
                pendingDecoration = decoration;
                scnEditor.instance.SelectDecoration(
                    decoration.sourceLevelEvent,
                    jumpToDecoration: false,
                    showPanel: false,
                    ignoreDeselection: false,
                    ignoreAdjustRect: true
                );
                ReportSelection("装饰物 · " + GetDecorationLabel(decoration.sourceLevelEvent));
                return;
            }

            scrFloor floor = target.GetComponent<scrFloor>() ?? target.GetComponentInParent<scrFloor>();
            if (floor != null)
            {
                pendingKind = SceneTargetKind.Floor;
                pendingFloor = floor;
                scnEditor.instance.SelectFloor(floor, cameraJump: false);
                ReportSelection("轨道 · 第 " + floor.seqID + " 格");
            }
        }

        private static void BeginDrag(RectTransform viewport, EditorPlaybackSnapshot snapshot)
        {
            if (pendingKind != SceneTargetKind.Decoration || !CanDragPendingDecoration())
            {
                return;
            }

            if (!CanCreateDecorationCommand())
            {
                return;
            }

            Vector2 world;
            if (!TryScreenToWorld(viewport, Input.mousePosition, out world))
            {
                return;
            }

            resumeAfterDrag = snapshot.State == EditorPlaybackState.Playing;
            if (resumeAfterDrag)
            {
                string pauseStatus;
                if (!EditorPlaybackBridge.TrySetPaused(true, out pauseStatus))
                {
                    dragging = false;
                    ReportSelection(pauseStatus);
                    return;
                }
            }

            EditorPlaybackSnapshot frozenSnapshot = EditorPlaybackBridge.ReadSnapshot();
            dragTime = frozenSnapshot.CurrentTime;
            dragOriginWorld = world;
            dragging = true;
            bool dragStarted;
            try
            {
                dragStarted = BeginDecorationDrag();
            }
            catch (Exception exception)
            {
                dragStarted = false;
                ReportSelection("无法开始装饰物拖动，详情见 Mod 日志");
                if (Main.Logger != null)
                {
                    Main.Logger.Error("Failed to begin decoration drag: "
                        + exception.GetType().Name + " - " + exception.Message);
                }
            }

            if (!dragStarted)
            {
                bool shouldResume = resumeAfterDrag;
                dragging = false;
                resumeAfterDrag = false;
                pendingKind = SceneTargetKind.None;
                pendingDecoration = null;
                if (shouldResume)
                {
                    EditorPlaybackBridge.TrySetPaused(false, out _);
                }
            }
        }

        /// <summary>
        /// 装饰物拖动（关键帧）的开关。**现在是关的。**
        ///
        /// 那套会为每一次拖动新建一个 `MoveDecorations` 关键帧 —— 它是
        /// "做装饰物动画"的机制，而用户当下要的只是"把这个装饰物挪个位置"。
        /// 两者混在一起表现很怪：拖一次就多一个事件块，并且**不知不觉地**
        /// 给这个装饰物加了一段动画。关键帧那套还没正式设计过。
        ///
        /// 关掉的方式是**不让拖动开始**：调用方看到 false 会直接取消这次拖动
        /// （不会落到"拖格子"那条路上）。代码整段留着，等设计好了把这里
        /// 改成 true 就能开。
        /// </summary>
        private const bool DecorationKeyframesEnabled = false;

        private static bool BeginDecorationDrag()
        {
            // 开关是 `const false`，编译器会说这个分支「无法访问」—— 那是刻意的，
            // 关键帧那套留在这儿等设计定了再打开。
#pragma warning disable CS0162
            if (DecorationKeyframesEnabled)
            {
                return BeginDecorationKeyframeDrag();
            }
#pragma warning restore CS0162

            // 关键帧那套关着的时候，拖已放好的装饰物走"静态拖动"这条路 ——
            // 只改它自己事件的格内偏移，不新建任何事件。
            return BeginDecorationMoveDrag();
        }

        /// <summary>
        /// 拖动**已经放好的**装饰物：改它自己那个事件的 `position`（格内偏移），
        /// **不动 `floor`**。见上面那段说明。
        /// </summary>
        private static bool BeginDecorationMoveDrag()
        {
            if (pendingDecoration == null || pendingDecoration.sourceLevelEvent == null)
            {
                return false;
            }

            LevelEvent source = pendingDecoration.sourceLevelEvent;
            if (!source.IsDecoration)
            {
                return false;
            }

            decorationMoveSource = source;
            decorationMoveOriginalPosition = source["position"] is Vector2 position
                ? position
                : Vector2.zero;
            decorationMoveActive = true;

            // 滚轮微调那五个的初值：**从这个装饰物自己的事件里读**，
            // 而不是像媒体拖放那样从 100 起 —— 那是给"新拖进来的"用的。
            decorationMoveScale = ReadNumber(source, "scale", 100f);
            decorationMoveRotation = ReadNumber(source, "rotation", 0f);
            decorationMoveOpacity = ReadNumber(source, "opacity", 100f);
            decorationMoveDepth = Mathf.RoundToInt(ReadNumber(source, "depth", 0f));
            decorationMoveParallax = ReadNumber(source, "parallax", 0f);

            decorationMoveOriginalScale = decorationMoveScale;
            decorationMoveOriginalRotation = decorationMoveRotation;
            decorationMoveOriginalOpacity = decorationMoveOpacity;
            decorationMoveOriginalDepth = decorationMoveDepth;
            decorationMoveOriginalParallax = decorationMoveParallax;

            decorationPositionAtDragStart = pendingDecoration.pivotPosVec;
            decorationPivotOffsetAtDragStart = pendingDecoration.pivotOffsetVec;
            KillPositionTweens(pendingDecoration.eventTweens);

            // 拖动一开始就在状态栏说明这一套修饰键 —— 不然用户根本不知道
            // 滚轮能改尺寸、Alt 能转。滚轮一动它就会被具体读数顶掉。
            // 这只是一句提示，不是一次调整 —— 不能走 `ReportAdjustment`
            // （那会把「正在调哪一项」写成 null，参数栏会误以为手势在切换）。
            if (Main.Overlay != null)
            {
                Main.Overlay.SetAdjustmentStatus(
                    "拖动装饰物 · 滚轮缩放 / Alt 旋转 / Ctrl 透明度 / Shift 深度 / Shift+Ctrl 视差");
            }
            return true;
        }

        /// <summary>
        /// 从事件数据里读一个数。`scale` / `parallax` 在装饰物上是 Vector2，
        /// 取它的 x（这两个一直是等值的，媒体拖放写的时候也是 (v, v)）。
        /// 缺失或类型不认识就退回 fallback。
        /// </summary>
        private static float ReadNumber(LevelEvent levelEvent, string key, float fallback)
        {
            object value = levelEvent == null ? null : levelEvent[key];
            if (value == null)
            {
                return fallback;
            }
            if (value is Vector2 vector)
            {
                return vector.x;
            }
            if (value is float single)
            {
                return single;
            }
            if (value is int integer)
            {
                return integer;
            }
            if (value is double number)
            {
                return (float)number;
            }

            try
            {
                return Convert.ToSingle(value);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// 静态拖动时的**滚轮微调**。修饰键映射和媒体拖放完全相同
        /// （见 ApplyDropAdjustments），差别只在初值 —— 这几个数是从
        /// 这个装饰物自己的事件里读出来的，不是从 100 起。
        ///
        /// 每帧都要跑：它既是"读滚轮"，也是"把五个值写回事件并施加到装饰物上"。
        /// </summary>
        private static void ApplyDecorationMoveAdjustments()
        {
            LevelEvent decoration = decorationMoveSource;
            if (decoration == null)
            {
                return;
            }

            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.0001f)
            {
                float notches = ScrollNotches(scroll);
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                {
                    decorationMoveRotation += notches * DropRotatePerNotch;
                    ReportAdjustment("rotation", "旋转  " + decorationMoveRotation.ToString("0.#") + "°");
                }
                else if (shift && control)
                {
                    decorationMoveParallax = Mathf.Clamp(
                        decorationMoveParallax + notches * DropParallaxPerNotch, -200f, 200f);
                    ReportAdjustment("parallax", "平行  X/Y  " + decorationMoveParallax.ToString("0"));
                }
                else if (control)
                {
                    decorationMoveOpacity = Mathf.Clamp(
                        decorationMoveOpacity + notches * DropOpacityPerNotch, 0f, 100f);
                    ReportAdjustment("opacity", "透明度  " + decorationMoveOpacity.ToString("0") + "%");
                }
                else if (shift)
                {
                    decorationMoveDepth += DepthSteps(notches) * DropDepthPerNotch;
                    ReportAdjustment("depth", "深度  " + decorationMoveDepth);
                }
                else
                {
                    decorationMoveScale = Mathf.Clamp(
                        decorationMoveScale * Mathf.Pow(DropScalePerNotch, notches), 1f, 20000f);
                    ReportAdjustment("scale", "缩放  " + decorationMoveScale.ToString("0") + "%");
                }
            }

            decoration["scale"] = new Vector2(decorationMoveScale, decorationMoveScale);
            decoration["rotation"] = decorationMoveRotation;
            decoration["opacity"] = decorationMoveOpacity;
            decoration["depth"] = decorationMoveDepth;
            decoration["parallax"] = new Vector2(decorationMoveParallax, decorationMoveParallax);

            ApplyDecorationMoveValues();
        }

        /// <summary>
        /// 把当前那五个值实时施加到装饰物上。
        ///
        /// 每一步都得过 setter：只写事件数据的话值存下来了却从不绘制
        /// （深度映射到排序层、视差要重跑屏幕夹取），屏幕上一点变化都没有。
        /// 顺序和媒体拖放一致。
        /// </summary>
        private static void ApplyDecorationMoveValues()
        {
            scrDecoration decoration = pendingDecoration;
            if (decoration == null)
            {
                return;
            }

            // 同媒体拖放：绝对值写 `startRot`，否则 Alt+滚轮的旋转在重建后会弹回。
            ApplyAuthorRotation(decoration, decorationMoveRotation);
            decoration.SetScale(new Vector2(decorationMoveScale / 100f, decorationMoveScale / 100f));
            decoration.SetOpacity(Mathf.Clamp01(decorationMoveOpacity / 100f));
            decoration.SetDepth(decorationMoveDepth);
            decoration.SetParallax(
                new Vector2(decorationMoveParallax, decorationMoveParallax),
                DecPlacementType.Tile);
        }

        /// <summary>
        /// 一次拖动里某个键真的变了就收进撤销记录，并把它的 `disabled` 清掉 ——
        /// 值写进去但键是禁用的，游戏会当没写。
        /// </summary>
        private static void AddDecorationMoveChange(LevelEvent target, string key,
            object oldValue, object newValue,
            List<string> keys, List<object> oldValues, List<object> newValues,
            List<bool> oldDisabled, List<bool> newDisabled)
        {
            if (Equals(oldValue, newValue))
            {
                return;
            }

            bool wasDisabled = target.disabled != null
                && target.disabled.ContainsKey(key)
                && target.disabled[key];

            keys.Add(key);
            oldValues.Add(oldValue);
            newValues.Add(newValue);
            oldDisabled.Add(wasDisabled);
            newDisabled.Add(false);

            if (target.disabled != null && target.disabled.ContainsKey(key))
            {
                target.disabled[key] = false;
            }
        }

        private static bool BeginDecorationKeyframeDrag()
        {
            if (pendingDecoration == null || pendingDecoration.sourceLevelEvent == null)
            {
                return false;
            }

            scnEditor editor = scnEditor.instance;

            string originalTag = pendingDecoration.sourceLevelEvent.GetString("tag");
            bool originalTagDisabled = pendingDecoration.sourceLevelEvent.disabled.ContainsKey("tag")
                && pendingDecoration.sourceLevelEvent.disabled["tag"];
            var originalRuntimeTags = pendingDecoration.tags == null
                ? new HashSet<string>()
                : new HashSet<string>(pendingDecoration.tags);
            scrDecorationManager manager = scrDecorationManager.instance;
            string uniqueTag = CreateUniqueDecorationTag(manager);
            int floorId;
            float angleOffset;
            ResolveEventTime(dragTime, out floorId, out angleOffset);
            LevelEvent keyframe = new LevelEvent(floorId, LevelEventType.MoveDecorations);
            DisableAllProperties(keyframe);
            SetEnabled(keyframe, "duration", 0f);
            SetEnabled(keyframe, "tag", uniqueTag);
            SetEnabled(keyframe, "relativeTo", DecPlacementType.LastPosition);
            SetEnabled(keyframe, "positionOffset", Vector2.zero);
            SetEnabled(keyframe, "angleOffset", angleOffset);
            SetEnabled(keyframe, "ease", Ease.Linear);
            SetEnabled(keyframe, "eventTag", string.Empty);

            // 这里不取编辑器快照。撤销归工作台自己的历史，
            // 它不依赖 scnEditor.undoStates —— 那个方法可能已被替换、
            // 快照被挪到别处，所以编辑器那个栈既不能用来验证什么，
            // 也不能用来驱动什么。
            decorationSource = pendingDecoration.sourceLevelEvent;
            decorationPositionAtDragStart = pendingDecoration.pivotPosVec;
            decorationPivotOffsetAtDragStart = pendingDecoration.pivotOffsetVec;
            KillPositionTweens(pendingDecoration.eventTweens);

            string taggedValue = ApplyUniqueDecorationTag(pendingDecoration, uniqueTag);
            decorationKeyframe = keyframe;
            editor.events.Add(decorationKeyframe);
            EditorCommandHistory.RecordDecorationMove(
                editor,
                pendingDecoration,
                decorationSource,
                decorationKeyframe,
                originalTag,
                originalTagDisabled,
                taggedValue,
                uniqueTag,
                originalRuntimeTags,
                decorationPositionAtDragStart,
                decorationPivotOffsetAtDragStart
            );
            ReportSelection("当前帧关键帧 · " + GetDecorationLabel(decorationSource));
            return true;
        }

        private static void UpdateDrag(RectTransform viewport)
        {
            Vector2 world;
            if (!TryScreenToWorld(viewport, Input.mousePosition, out world))
            {
                return;
            }

            // 先跑滚轮微调（它也会把缩放/旋转/透明度/深度/视差施加到装饰物上），
            // 再跑位置 —— 位置那一步会把装饰物摆到指针处，放最后不会被覆盖。
            ApplyDecorationMoveAdjustments();

            Vector2 translation = world - dragOriginWorld;
            UpdateDecorationDrag(translation);
        }

        private static void UpdateDecorationDrag(Vector2 translation)
        {
            if (pendingDecoration == null)
            {
                return;
            }

            if (!decorationMoveActive && decorationKeyframe == null)
            {
                return;
            }

            Vector2 adjusted = scnEditor.instance.GetDecorationDragDelta(translation, pendingDecoration);
            Vector2 parallaxMultiplier = pendingDecoration.parallax.multiplier;
            if (Mathf.Approximately(parallaxMultiplier.x, 1f))
            {
                adjusted.x = 0f;
            }
            if (Mathf.Approximately(parallaxMultiplier.y, 1f))
            {
                adjusted.y = 0f;
            }

            float tileSize = Mathf.Max(0.0001f, ADOBase.controller.tileSize);
            if (decorationMoveActive)
            {
                // 静态拖动：写回**它自己那个**事件的 `position`。
                // 单位是格，所以位移要除以 tileSize。
                decorationMoveSource["position"] = decorationMoveOriginalPosition + adjusted / tileSize;
                // 原生 startPos 是 Setup 时算出的缓存，松手后的求值器全量重建会从它重新播种。
                // 这里与媒体拖放共用同一条同步规则：每次写 position 后按当前 placement 重算落点。
                pendingDecoration.SetPlacementType(pendingDecoration.placementType);
            }
            else
            {
                decorationKeyframe["positionOffset"] = adjusted / tileSize;
            }

            pendingDecoration.SetPosition(
                decorationPositionAtDragStart + adjusted, decorationPivotOffsetAtDragStart);
        }

        /// <summary>
        /// Esc 取消「拖动已有的装饰物」：位置和滚轮微调的五项全还原。
        ///
        /// **不走 `EndPointer`。** 那条路会把拖动期间的改动收成一条撤销记录，
        /// 而取消的语义是「什么都没发生」—— 数据、画面都要回到按下之前，
        /// 历史里也不能多一步。
        /// </summary>
        private static void CancelDecorationMove()
        {
            bool shouldResume = dragging && resumeAfterDrag;
            LevelEvent source = decorationMoveSource;
            if (source != null)
            {
                source["position"] = decorationMoveOriginalPosition;
                source["scale"] = new Vector2(decorationMoveOriginalScale, decorationMoveOriginalScale);
                source["rotation"] = decorationMoveOriginalRotation;
                source["opacity"] = decorationMoveOriginalOpacity;
                source["depth"] = decorationMoveOriginalDepth;
                source["parallax"] = new Vector2(
                    decorationMoveOriginalParallax, decorationMoveOriginalParallax);
            }

            scrDecoration decoration = pendingDecoration;
            if (decoration != null)
            {
                // 拖动中 startPos 一直跟着临时 position 刷新；取消后也必须回到作者位置，
                // 否则下一次全量重建会把拖动中的临时落点当成起点。
                decoration.SetPlacementType(decoration.placementType);
                decoration.SetPosition(decorationPositionAtDragStart, decorationPivotOffsetAtDragStart);
                decorationMoveScale = decorationMoveOriginalScale;
                decorationMoveRotation = decorationMoveOriginalRotation;
                decorationMoveOpacity = decorationMoveOriginalOpacity;
                decorationMoveDepth = decorationMoveOriginalDepth;
                decorationMoveParallax = decorationMoveOriginalParallax;
                ApplyDecorationMoveValues();
            }

            Reset();
            if (shouldResume)
            {
                EditorPlaybackBridge.TrySetPaused(false, out _);
            }
            ReportSelection("已取消拖动，已还原到拖动前");
        }

        private static void EndPointer()
        {
            bool shouldResume = dragging && resumeAfterDrag;
            bool changed = dragging && decorationKeyframe != null;

            // **静态拖动**（改已放好装饰物的格内偏移）。
            //
            // 这是一次**值改动** —— 事件本来就在谱面里，只是 `position` 变了 ——
            // 所以撤销走增量那条路，也**不需要**整份重推。
            bool movedStatically = dragging && decorationMoveActive;
            if (movedStatically)
            {
                scnEditor editor = scnEditor.instance;
                if (editor != null && decorationMoveSource != null)
                {
                    Vector2 finalPosition = decorationMoveSource["position"] is Vector2 position
                        ? position
                        : decorationMoveOriginalPosition;

                    // 一次拖动可能同时改了位置**和**滚轮微调的那几项，
                    // 所以收成**一条多键**撤销记录 —— 撤销按一次全回来。
                    List<string> keys = new List<string>();
                    List<object> oldValues = new List<object>();
                    List<object> newValues = new List<object>();
                    List<bool> oldDisabled = new List<bool>();
                    List<bool> newDisabled = new List<bool>();

                    AddDecorationMoveChange(decorationMoveSource, "position",
                        decorationMoveOriginalPosition, finalPosition,
                        keys, oldValues, newValues, oldDisabled, newDisabled);
                    AddDecorationMoveChange(decorationMoveSource, "scale",
                        new Vector2(decorationMoveOriginalScale, decorationMoveOriginalScale),
                        new Vector2(decorationMoveScale, decorationMoveScale),
                        keys, oldValues, newValues, oldDisabled, newDisabled);
                    AddDecorationMoveChange(decorationMoveSource, "rotation",
                        decorationMoveOriginalRotation, decorationMoveRotation,
                        keys, oldValues, newValues, oldDisabled, newDisabled);
                    AddDecorationMoveChange(decorationMoveSource, "opacity",
                        decorationMoveOriginalOpacity, decorationMoveOpacity,
                        keys, oldValues, newValues, oldDisabled, newDisabled);
                    AddDecorationMoveChange(decorationMoveSource, "depth",
                        decorationMoveOriginalDepth, decorationMoveDepth,
                        keys, oldValues, newValues, oldDisabled, newDisabled);
                    AddDecorationMoveChange(decorationMoveSource, "parallax",
                        new Vector2(decorationMoveOriginalParallax, decorationMoveOriginalParallax),
                        new Vector2(decorationMoveParallax, decorationMoveParallax),
                        keys, oldValues, newValues, oldDisabled, newDisabled);

                    // 原地按下去又原样放开（一个键都没变）不占一步撤销。
                    if (keys.Count > 0)
                    {
                        EditorCommandHistory.RecordBlockDrag(
                            editor,
                            decorationMoveSource,
                            keys.ToArray(),
                            oldValues.ToArray(),
                            newValues.ToArray(),
                            oldDisabled.ToArray(),
                            newDisabled.ToArray());
                        EditorPlaybackBridge.RequestEvaluatorRebuild("decoration-move");
                        changed = true;
                    }
                }
            }

            Reset();
            if (changed)
            {
                if (!movedStatically)
                {
                    // 关键帧那条路是**结构性改动**（往 events 里追加了一个事件），
                    // 只能整份重推。静态拖动只是改了个值，增量同步就够了，
                    // 那条路由 RecordPropertyEdit 自己报出去。
                    Multiplayer.MultiplayerSession.OnLocalStructuralChange();
                }

                ReportSelection(movedStatically
                    ? "装饰物已更新，可按 Ctrl+Z 撤回"
                    : "当前帧关键帧已写入"
                        + (Multiplayer.MultiplayerSession.IsLinked
                            ? "，会自动同步给其他人" : "，可按 Ctrl+Z 撤回"));
            }
            if (shouldResume)
            {
                EditorPlaybackBridge.TrySetPaused(false, out _);
            }
        }

        /// <summary>
        /// 定位模式的回退：按指针的世界坐标找最近的一格，命中就跳。
        ///
        /// 半径用 `scrFloor.LongDimensions.magnitude` —— 和
        /// `GenerateNearbyFloorColliders` 给临时碰撞体划定的范围同一个值，
        /// 所以"算不算点在轨道上"这判断和拾取那条路是一致的。
        ///
        /// 命中不了（离轨道太远）就什么都不做：空白处点击不该把画面拽走。
        /// </summary>
        private static void TryLocateAtPointer(RectTransform viewport)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count == 0)
            {
                return;
            }

            Vector2 world;
            if (!TryScreenToWorld(viewport, Input.mousePosition, out world))
            {
                return;
            }

            float range = scrFloor.LongDimensions.magnitude;
            scrFloor nearest = null;
            float nearestDistance = float.PositiveInfinity;
            for (int i = 0; i < editor.floors.Count; i++)
            {
                scrFloor floor = editor.floors[i];
                if (floor == null)
                {
                    continue;
                }

                float distance = Vector2.Distance(floor.transform.position, world);
                if (distance <= range && distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = floor;
                }
            }

            if (nearest == null)
            {
                return;
            }

            if (Main.VerboseLog)
            {
                Main.Logger.Log("[定位] 回退定位：f" + nearest.seqID
                    + " 距离=" + nearestDistance.ToString("0.00")
                    + " range=" + range.ToString("0.00") + ".");
            }

            EditorPlaybackBridge.JumpPreviewToFloor(nearest);
        }

        private static GameObject PickObject(RectTransform viewport, Vector2 screenPoint)
        {
            Vector2 world;
            if (!TryScreenToWorld(viewport, screenPoint, out world))
            {
                return null;
            }

            GenerateNearbyFloorColliders(world);
            try
            {
                Physics2D.SyncTransforms();
                int mask = LayerMask.GetMask("Foreground", "Floor");
                RaycastHit2D[] hits = Physics2D.RaycastAll(world, Vector2.zero, 0f, mask);
                IEnumerable<GameObject> candidates = hits
                    .Where(hit => hit.collider != null)
                    .Select(hit => hit.collider.name == "Parent" && hit.collider.transform.parent != null
                        ? hit.collider.transform.parent.gameObject
                        : hit.collider.gameObject)
                    .OrderByDescending(GetSortingOrder);

                // **已经选中的那件优先。**
                //
                // 原来只按 sortingOrder 取最上面那个，完全不管当前选中的是谁 ——
                // 两件装饰物叠着（或其中一件命中框很大）时，选中 A 再按下去
                // 拿到的是 B，拖起来就变成"拖到别的装饰物"。
                //
                // **按住 Ctrl 时不优先**：两件完全重叠时总得有个办法选到下面那件。
                bool preferSelected = !Input.GetKey(KeyCode.LeftControl)
                    && !Input.GetKey(KeyCode.RightControl);
                if (preferSelected)
                {
                    foreach (GameObject candidate in candidates)
                    {
                        if (IsSelectedDecoration(candidate))
                        {
                            return candidate;
                        }
                    }
                }

                foreach (GameObject candidate in candidates)
                {
                    scrDecoration decoration = candidate.GetComponentInParent<scrDecoration>();
                    if (decoration != null
                        && decoration.sourceLevelEvent != null
                        && decoration.GetVisible())
                    {
                        return candidate;
                    }

                    scrFloor floor = candidate.GetComponent<scrFloor>()
                        ?? candidate.GetComponentInParent<scrFloor>();
                    if (floor != null)
                    {
                        return candidate;
                    }
                }
                return null;
            }
            finally
            {
                CleanupTemporaryFloorColliders();
            }
        }

        /// <summary>
        /// 这个命中物是不是**当前已选中**的装饰物。
        ///
        /// 拾取时用它做优先级：选中的那件在指针下就先用它，
        /// 免得两件叠着时按下拿到的是上面另一件。
        /// </summary>
        private static bool IsSelectedDecoration(GameObject candidate)
        {
            if (candidate == null)
            {
                return false;
            }
            scrDecoration decoration = candidate.GetComponentInParent<scrDecoration>();
            if (decoration == null || decoration.sourceLevelEvent == null)
            {
                return false;
            }
            scnEditor editor = scnEditor.instance;
            return editor != null && editor.selectedDecorations != null
                && editor.selectedDecorations.Contains(decoration.sourceLevelEvent);
        }

        /// <summary>
        /// 屏幕点 → 画面里的世界坐标。
        ///
        /// `allowOutside` 决定指针出了视口之后还跟不跟：
        ///   · **false（默认）**：uv 夹在 [0,1]，指针在视口外时落点贴住边缘。
        ///     装饰物拖动、创建等"必须落在画面里"的路径要这个。
        ///   · **true**：不夹，线性外推。媒体拖放用它 —— 要把一张图摆到
        ///     画面边缘之外（只露一角）时，指针本来就必须能拖到视口外面，
        ///     夹住的话图会黏在边上不动。
        /// </summary>
        private static bool TryScreenToWorld(RectTransform viewport, Vector2 screenPoint,
            out Vector2 world, bool allowOutside = false)
        {
            world = Vector2.zero;
            Camera camera = EditorBridge.GetEditorCamera();
            if (camera == null || viewport == null)
            {
                return false;
            }

            viewport.GetWorldCorners(viewportCorners);
            float width = Mathf.Max(1f, viewportCorners[2].x - viewportCorners[0].x);
            float height = Mathf.Max(1f, viewportCorners[2].y - viewportCorners[0].y);
            float u = (screenPoint.x - viewportCorners[0].x) / width;
            float v = (screenPoint.y - viewportCorners[0].y) / height;
            if (!allowOutside)
            {
                u = Mathf.Clamp01(u);
                v = Mathf.Clamp01(v);
            }
            float depth = Mathf.Abs(camera.transform.position.z);
            world = camera.ViewportToWorldPoint(new Vector3(u, v, depth));
            return true;
        }

        private static bool CanDragPendingDecoration()
        {
            if (pendingDecoration == null || pendingDecoration.sourceLevelEvent == null)
            {
                return false;
            }

            LevelEvent source = pendingDecoration.sourceLevelEvent;
            if (source.locked || pendingDecoration.forceLock)
            {
                ReportSelection("该装饰物已锁定，只能选择");
                return false;
            }

            DecPlacementType placement;
            if (source.TryGet<DecPlacementType>("relativeTo", out placement)
                && (placement == DecPlacementType.RedPlanet
                    || placement == DecPlacementType.BluePlanet
                    || placement == DecPlacementType.GreenPlanet))
            {
                ReportSelection("行星相对装饰物暂时只能选择");
                return false;
            }

            return true;
        }

        private static bool CanCreateDecorationCommand()
        {
            // **只读模式一律不放行。**
            //
            // 这个函数是「能不能下发改动命令」的共用闸门：场景里拖装饰物
            // （`BeginDrag`）和把媒体投进预览（`TryCreateMediaDrop`）都先走它。
            // 只读模式本就该挡住这两件事，可这一层在此之前**一次都没查过
            // `IsEditMode`**（时间轴拖动、参数栏、属性面板那几个编辑入口都查了），
            // 于是只读下照样能拖、能投 —— 实测就是「只读模式还能把图片拖进预览
            // 建装饰物」。
            //
            // 挡在这里而不是各处撒判断：两条路本来就共用着同一个闸门。
            // 提示由 `AllowEdit` 统一发（见它的说明）。
            EditorStudioOverlay overlay = Main.Overlay;
            if (overlay != null && !overlay.AllowEdit())
            {
                return false;
            }

            scnEditor editor = scnEditor.instance;
            scrDecorationManager manager = scrDecorationManager.instance;

            // 这里刻意不检查 scnEditor.undoStates。它不是就绪
            // 信号：那个栈可能已经被替换掉、快照被挪进别人的私有静态列表，
            // 于是编辑器完全可以正常工作，而它自己那个字段是 null
            // usable. Requiring it made every drop report "编辑器正在重建" and refuse.
            if (editor == null
                || !editor.initialized
                || editor.changingState != 0
                || editor.events == null
                || editor.decorations == null
                || editor.floors == null
                || editor.floors.Count == 0
                || scrConductor.instance == null
                || ADOBase.controller == null
                || manager == null
                || manager.taggedDecorations == null)
            {
                ReportSelection("编辑器正在重建，暂时不能拖动装饰物");
                return false;
            }
            return true;
        }

        private static void GenerateNearbyFloorColliders(Vector2 world)
        {
            CleanupTemporaryFloorColliders();
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null)
            {
                return;
            }

            float range = scrFloor.LongDimensions.magnitude;
            foreach (scrFloor floor in editor.floors)
            {
                if (floor == null || Vector2.Distance(floor.transform.position, world) > range)
                {
                    continue;
                }

                FloorMesh mesh = floor.GetComponent<FloorMesh>();
                if (mesh != null)
                {
                    mesh.GenerateCollider();
                    mesh.polygonCollider.enabled = true;
                    temporaryFloorColliders.Add(mesh.polygonCollider);
                }

                if (floor.GetComponent<FloorSpriteRenderer>() != null)
                {
                    GameObject generated = floor.GenerateCollider();
                    generated.name = "Parent";
                    temporaryFloorColliders.Add(generated.GetComponent<Collider2D>());
                    temporaryFloorObjects.Add(generated);
                }
            }
        }

        private static void CleanupTemporaryFloorColliders()
        {
            foreach (Collider2D collider in temporaryFloorColliders)
            {
                if (collider != null)
                {
                    collider.enabled = false;
                }
            }
            foreach (GameObject temporary in temporaryFloorObjects)
            {
                if (temporary != null)
                {
                    UnityEngine.Object.DestroyImmediate(temporary);
                }
            }
            temporaryFloorColliders.Clear();
            temporaryFloorObjects.Clear();
        }

        private static int GetSortingOrder(GameObject gameObject)
        {
            Renderer renderer = gameObject.GetComponentInParent<Renderer>();
            if (renderer != null)
            {
                return renderer.sortingOrder;
            }
            Canvas canvas = gameObject.GetComponentInParent<Canvas>();
            return canvas == null ? gameObject.layer : canvas.sortingOrder;
        }

        private static string CreateUniqueDecorationTag(scrDecorationManager manager)
        {
            string tag;
            do
            {
                tag = "aes_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            }
            while (manager.taggedDecorations.ContainsKey(tag));
            return tag;
        }

        private static string ApplyUniqueDecorationTag(scrDecoration decoration, string tag)
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            LevelEvent source = decoration.sourceLevelEvent;
            string existing = source.GetString("tag");
            source["tag"] = string.IsNullOrWhiteSpace(existing) ? tag : existing.Trim() + " " + tag;
            source.disabled["tag"] = false;
            EditorCommandHistory.ReplaceRuntimeTags(manager, decoration, ParseRuntimeTags(source.GetString("tag")));
            return source.GetString("tag");
        }

        private static HashSet<string> ParseRuntimeTags(string value)
        {
            var tags = new HashSet<string>(
                (value ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
            );
            if (tags.Count == 0)
            {
                tags.Add("NO TAG");
            }
            return tags;
        }

        private static void ResolveEventTime(float time, out int floorId, out float angleOffset)
        {
            scnEditor editor = scnEditor.instance;
            floorId = 0;
            for (int i = 0; i < editor.floors.Count; i++)
            {
                if (editor.floors[i].entryTime > time)
                {
                    break;
                }
                floorId = i;
            }

            scrFloor floor = editor.floors[Mathf.Clamp(floorId, 0, editor.floors.Count - 1)];
            float secondsPerHalfBeat = 60f / Mathf.Max(0.001f, scrConductor.instance.bpm * floor.speed);
            angleOffset = (time - Convert.ToSingle(floor.entryTime)) / secondsPerHalfBeat * 180f;
        }

        private static void DisableAllProperties(LevelEvent levelEvent)
        {
            foreach (string key in levelEvent.disabled.Keys.ToList())
            {
                levelEvent.disabled[key] = true;
            }
        }

        private static void SetEnabled(LevelEvent levelEvent, string key, object value)
        {
            if (!levelEvent.disabled.ContainsKey(key))
            {
                return;
            }
            levelEvent[key] = value;
            levelEvent.disabled[key] = false;
        }

        private static void KillPositionTweens(Dictionary<TweenType, Tween> tweens)
        {
            if (tweens == null)
            {
                return;
            }
            Tween tween;
            if (tweens.TryGetValue(TweenType.PositionX, out tween))
            {
                tween?.Kill();
                tweens.Remove(TweenType.PositionX);
            }
            if (tweens.TryGetValue(TweenType.PositionY, out tween))
            {
                tween?.Kill();
                tweens.Remove(TweenType.PositionY);
            }
        }

        private static string GetDecorationLabel(LevelEvent levelEvent)
        {
            string image;
            if (levelEvent.TryGet<string>("decorationImage", out image) && !string.IsNullOrEmpty(image))
            {
                return image;
            }
            string tag;
            levelEvent.TryGet<string>("tag", out tag);
            return string.IsNullOrEmpty(tag) ? levelEvent.eventType.ToString() : tag;
        }

        private static void ReportSelection(string value)
        {
            if (Main.Overlay != null)
            {
                Main.Overlay.SetSceneSelectionStatus(value);
            }
        }
    }
}
