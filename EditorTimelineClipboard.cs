using System.Collections.Generic;
using ADOFAI;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 时间轴事件的剪贴板。
    ///
    /// **存的是属性的副本，不是 `LevelEvent` 对象本身。** 粘贴要造出**新的**
    /// 事件：把同一个对象同时挂在两处，两边会互相改；而且撤销掉的旧对象被
    /// 粘到别处之后，就没法单独撤销那一边了。
    ///
    /// 只在工作台内部用，不走系统剪贴板 —— 跨进程要序列化，还得处理媒体引用，
    /// 而这里要的全部就是"同一张谱里复制一段再粘到别处"。
    ///
    /// **普通事件和装饰物存同一份表，靠 <see cref="Entry.IsDecoration"/> 分流。**
    /// 两边的落库方式不同：事件是 `editor.events.Add`，装饰物必须走
    /// `editor.AddDecoration`（它还要顺带把场景里的可见对象建出来）。
    /// </summary>
    internal static class EditorTimelineClipboard
    {
        internal sealed class Entry
        {
            internal LevelEventType Type;

            /// <summary>这一条是不是装饰物。粘贴时据此选落库方式。</summary>
            internal bool IsDecoration;

            /// <summary>
            /// 相对被复制集合里**最小格号**的偏移。
            ///
            /// 粘贴时保留这个相对关系，所以复制相邻几格的一串事件再粘到别处，
            /// 它们之间的先后不会被压平。
            ///
            /// **装饰物恒为 0**：挂格上的装饰物按粘贴格重挂，世界坐标的那些
            /// 根本没有"格偏移"这回事（floor = -1）。
            /// </summary>
            internal int FloorOffset;

            internal Dictionary<string, object> Data;
            internal Dictionary<string, bool> Disabled;
        }

        private static readonly List<Entry> entries = new List<Entry>();

        internal static int Count
        {
            get { return entries.Count; }
        }

        internal static bool HasContent
        {
            get { return entries.Count > 0; }
        }

        internal static void Clear()
        {
            entries.Clear();
        }

        /// <summary>
        /// 复制一批事件，返回实际收下的条数。
        ///
        /// 装饰物和普通事件一起收：**空选集不动旧内容** —— 复制失败时
        /// 上一次的剪贴板还在，作者不会莫名其妙丢掉刚复制的东西。
        /// </summary>
        internal static int Copy(IEnumerable<LevelEvent> source)
        {
            if (source == null)
            {
                return 0;
            }

            List<LevelEvent> ordered = new List<LevelEvent>();
            foreach (LevelEvent levelEvent in source)
            {
                if (levelEvent != null)
                {
                    ordered.Add(levelEvent);
                }
            }

            if (ordered.Count == 0)
            {
                return 0;
            }

            // 基准格只按**普通事件**取。装饰物的 floor 要么跟着粘贴格走、
            // 要么是 -1（世界坐标），把它算进最小值会把整批事件的格号带偏。
            int baseFloor = int.MaxValue;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (!ordered[i].IsDecoration && ordered[i].floor < baseFloor)
                {
                    baseFloor = ordered[i].floor;
                }
            }
            if (baseFloor == int.MaxValue)
            {
                baseFloor = 0;
            }

            // 按格号排一遍：复制的是**集合**，顺序不该取决于用户先框到谁。
            ordered.Sort(delegate (LevelEvent left, LevelEvent right)
            {
                return left.floor.CompareTo(right.floor);
            });

            entries.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                LevelEvent levelEvent = ordered[i];
                Dictionary<string, object> data = levelEvent.GetData();
                entries.Add(new Entry
                {
                    Type = levelEvent.eventType,
                    IsDecoration = levelEvent.IsDecoration,
                    FloorOffset = levelEvent.IsDecoration
                        ? 0
                        : levelEvent.floor - baseFloor,
                    Data = data == null
                        ? new Dictionary<string, object>()
                        : CloneData(data),
                    Disabled = levelEvent.disabled == null
                        ? new Dictionary<string, bool>()
                        : new Dictionary<string, bool>(levelEvent.disabled)
                });
            }

            return entries.Count;
        }

        /// <summary>
        /// 复制一份数据字典，**里面的列表也要复制**。
        ///
        /// `new Dictionary&lt;string, object&gt;(data)` 只是新建了字典本身：
        /// 键值对里那个 `List&lt;object&gt;` 还是同一个对象。粘贴时再把它塞进
        /// 新事件，原事件和粘出来的事件就共享同一个列表——改任何一个，
        /// 另一个跟着变。
        ///
        /// 实测后果：粘一次之后谱面里出现「两份位置轨道事件」，看着像粘了两遍；
        /// 而且原生编辑器会因为这个状态用不了。
        ///
        /// 只处理 `List&lt;object&gt;`：谱面数据里的容器就这一种（`positionOffset`、
        /// `startTile` 这些），元素是标量或 null，不需要再往下递归。
        /// </summary>
        private static Dictionary<string, object> CloneData(Dictionary<string, object> source)
        {
            Dictionary<string, object> clone = new Dictionary<string, object>(source.Count);
            foreach (KeyValuePair<string, object> pair in source)
            {
                List<object> list = pair.Value as List<object>;
                clone[pair.Key] = list == null
                    ? pair.Value
                    : new List<object>(list);
            }
            return clone;
        }

        /// <summary>
        /// 把剪贴板里的内容粘到 targetFloor（相对最小格号的那一格），
        /// 返回造出来的事件。
        ///
        /// 普通事件走 `editor.events.Add`，建法和原生 `scnEditor.AddEvent` 一致：
        /// `new LevelEvent(floor, type)` → 补属性 → `events.Add`。
        /// **原生也是直接 Add、不按格号排序**，所以这里照办 ——
        /// 自己排一遍反而会和原生存出来的顺序不一样。
        ///
        /// 装饰物必须走 `editor.AddDecoration`：它除了往 `levelData.decorations`
        /// 里插入，还会让 `scrDecorationManager` 把场景里的可见对象建出来。
        /// 只 Insert 的话，数据里有、画面上没有，存盘之后重载才冒出来。
        /// </summary>
        internal static List<LevelEvent> Paste(scnEditor editor, int targetFloor)
        {
            List<LevelEvent> created = new List<LevelEvent>();
            if (editor == null || entries.Count == 0)
            {
                return created;
            }
            if (editor.events == null)
            {
                return created;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                Entry entry = entries[i];
                int floor = entry.IsDecoration
                    ? DecorationFloor(entry, targetFloor)
                    : targetFloor + entry.FloorOffset;
                LevelEvent levelEvent = new LevelEvent(floor, entry.Type);

                foreach (KeyValuePair<string, object> pair in entry.Data)
                {
                    // floor 在构造时就定了，再按索引器写它只会往 data 里塞一个
                    // 没人读的副本（原生 ApplyEvent 走的是字段）。
                    if (string.Equals(pair.Key, "floor", System.StringComparison.Ordinal))
                    {
                        continue;
                    }
                    levelEvent[pair.Key] = pair.Value;
                }

                if (levelEvent.disabled != null)
                {
                    foreach (KeyValuePair<string, bool> pair in entry.Disabled)
                    {
                        if (levelEvent.disabled.ContainsKey(pair.Key))
                        {
                            levelEvent.disabled[pair.Key] = pair.Value;
                        }
                    }
                }

                if (entry.IsDecoration)
                {
                    editor.AddDecoration(levelEvent);
                }
                else
                {
                    editor.events.Add(levelEvent);
                }
                created.Add(levelEvent);
            }

            if (created.Count > 0)
            {
                // **这一批里只要有一个会动格状态，就得老老实实烘焙。**
                //
                // 以前这里一律传"必须烘焙"，于是粘一个滤镜也会走
                // `evaluatorBackend.End()` 的慢通道：每个域跑 `EndSession()`，
                // 画面在重建那一帧整体弹回编辑器状态，播放头也跟着换回
                // 原生 transport 的时间 —— 用户看到的就是
                // 「粘贴时播放头跳一下再回到正常位置」。
                //
                // 反过来，全是相机/滤镜/装饰物这类不碰格的类型时，走的是
                // 「只重新分析、不销毁会话」的快通道：新事件照样进各域的
                // 时间表（`TryReanalyze` 会重新 `Analyze`），画面一帧都不跳。
                bool needsFloorBake = false;
                for (int i = 0; i < created.Count; i++)
                {
                    if (EditorPlaybackBridge.EventNeedsFloorBake(created[i]))
                    {
                        needsFloorBake = true;
                        break;
                    }
                }
                EditorPlaybackBridge.RequestEvaluatorRebuild("event-paste", needsFloorBake);
            }

            return created;
        }

        /// <summary>
        /// 粘贴出来的装饰物该挂在哪个格。
        ///
        /// **跟着格子走的（`Tile`）挂到粘贴格**，这样粘完看得见它换了地方。
        /// **世界坐标的（`Global` 等）保持 -1** —— 它们的 `position` 是世界坐标，
        /// 强行改挂格会让位置当场跳掉。代价是粘在原地、看着像没反应，
        /// 所以粘贴之后要把它们选中，让框提示"确实多了一个"。
        /// </summary>
        private static int DecorationFloor(Entry entry, int targetFloor)
        {
            object relativeTo;
            if (entry.Data != null
                && entry.Data.TryGetValue("relativeTo", out relativeTo)
                && relativeTo is DecPlacementType
                && (DecPlacementType)relativeTo != DecPlacementType.Tile)
            {
                return -1;
            }
            return targetFloor;
        }
    }
}
