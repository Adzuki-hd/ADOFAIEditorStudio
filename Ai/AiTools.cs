using System;
using System.Collections.Generic;
using System.Text;
using ADOFAI;
using Newtonsoft.Json.Linq;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// AI 能调用的**全部工具**。
    ///
    /// 换成工具调用（function calling）而不是"回复里贴 JSON"之后，
    /// AI 可以连续调多个、可以按上一轮结果决定下一步、也可以自己申请
    /// 读它需要的数据 —— 这才是能干活的形态。
    ///
    /// 每个工具都走**已经存在的那条路**（参数栏 Commit / 撤销栈 / 剪贴板 /
    /// 时间轴选中），不新开写入通道。这条和「写入只有一条路」那条硬规矩一致。
    /// </summary>
    internal static class AiTools
    {
        /// <summary>工具的 JSON schema 列表，直接塞进请求的 `tools`。</summary>
        internal static JArray Schema()
        {
            JArray tools = new JArray();
            tools.Add(Tool("set_event_param",
                "改某个事件的某个参数。先读上下文确认这个参数确实存在。",
                new Dictionary<string, object>
                {
                    { "floor", "格号（整数）" },
                    { "type", "事件类型名，例如 MoveTrack" },
                    { "ordinal", "同格同类型里的第几个，从 1 起，一般填 1" },
                    { "key", "参数名" },
                    { "value", "新值。类型要和原参数一致" }
                },
                new[] { "floor", "type", "key", "value" }));

            tools.Add(Tool("add_floor",
                "在当前选中的格后面新增一格。angle 是角度（如 0/90/180/270），"
                + "或传 char 用方向符（如 'R' 'L' 'U' 'D' '?' 表示中旋）。自带原生撤销。",
                new Dictionary<string, object>
                {
                    { "angle", "新格相对上一格的角度（数字）" },
                    { "char", "方向符（可省略，填了就优先用）" },
                    { "fullSpin", "true = 转满一圈（可省略）" }
                },
                new string[0]));

            tools.Add(Tool("delete_floor",
                "删掉一整格。**挂在这一格上的事件会一起没**。",
                new Dictionary<string, object>
                {
                    { "floor", "要删的格号" },
                    { "backwards", "true = 删这一格本身；false = 删这一格后面那格（默认 true）" }
                },
                new[] { "floor" }));

            tools.Add(Tool("delete_floor_range",
                "删掉一段格（A 到 B）。**上面的所有事件一起没**。",
                new Dictionary<string, object>
                {
                    { "fromFloor", "起始格号（含）" },
                    { "toFloor", "结束格号（含）" }
                },
                new[] { "fromFloor", "toFloor" }));

            tools.Add(Tool("rotate_floor",
                "旋转当前选中的格。degrees 取 90 / 180 / 270（顺时针）。",
                new Dictionary<string, object>
                {
                    { "degrees", "90 / 180 / 270" }
                },
                new[] { "degrees" }));

            tools.Add(Tool("flip_floor",
                "翻转当前选中的格。axis 取 horizontal 或 vertical。",
                new Dictionary<string, object>
                {
                    { "axis", "horizontal 或 vertical" }
                },
                new[] { "axis" }));

            tools.Add(Tool("select_floor",
                "选中某一格（会让参数栏和预览都切过去）。",
                new Dictionary<string, object>
                {
                    { "floor", "格号" }
                },
                new[] { "floor" }));

            tools.Add(Tool("count_floors",
                "当前谱面一共多少格。动手前先看这个，免得越界。",
                new Dictionary<string, object>(), new string[0]));

            tools.Add(Tool("add_event",
                "在指定格新增一个事件。",
                new Dictionary<string, object>
                {
                    { "floor", "格号（整数）" },
                    { "type", "事件类型名" },
                    { "data", "初始参数的 JSON 对象（可省略）" }
                },
                new[] { "floor", "type" }));

            tools.Add(Tool("delete_event",
                "删掉一个事件。",
                new Dictionary<string, object>
                {
                    { "floor", "格号" },
                    { "type", "事件类型名" },
                    { "ordinal", "同格同类型里的第几个，从 1 起" }
                },
                new[] { "floor", "type" }));

            tools.Add(Tool("move_event",
                "把一个事件挪到另一格。",
                new Dictionary<string, object>
                {
                    { "floor", "原格号" },
                    { "type", "事件类型名" },
                    { "ordinal", "同格同类型里的第几个，从 1 起" },
                    { "newFloor", "目标格号" }
                },
                new[] { "floor", "type", "newFloor" }));

            tools.Add(Tool("copy_events",
                "把事件复制到内部剪贴板。scope 选 selection（当前选中）或 range（按格号范围）。复制后可以 paste_events。",
                new Dictionary<string, object>
                {
                    { "scope", "selection 或 range" },
                    { "fromFloor", "scope=range 时的起始格号" },
                    { "toFloor", "scope=range 时的结束格号" }
                },
                new[] { "scope" }));

            tools.Add(Tool("paste_events",
                "把剪贴板里的内容粘到指定格。复制的相对格距会保留。",
                new Dictionary<string, object>
                {
                    { "targetFloor", "粘贴到哪一格" }
                },
                new[] { "targetFloor" }));

            tools.Add(Tool("select_events",
                "选中指定事件（会让参数栏显示它）。可传多个。",
                new Dictionary<string, object>
                {
                    { "targets", "数组：每项是 {floor, type, ordinal}" }
                },
                new[] { "targets" }));

            tools.Add(Tool("clear_selection", "清空选中。",
                new Dictionary<string, object>(), new string[0]));

            tools.Add(Tool("undo", "撤销一步。", new Dictionary<string, object>(), new string[0]));
            tools.Add(Tool("redo", "重做一步。", new Dictionary<string, object>(), new string[0]));

            tools.Add(Tool("seek_to",
                "把播放头跳到指定时间（秒）。",
                new Dictionary<string, object> { { "seconds", "目标时间（秒）" } },
                new[] { "seconds" }));

            tools.Add(Tool("list_events",
                "列出指定格号范围的事件（带全量参数）。AI 看不到某个事件时用它查。",
                new Dictionary<string, object>
                {
                    { "fromFloor", "起始格号" },
                    { "toFloor", "结束格号" },
                    { "type", "只看这个类型（可省略）" },
                    { "limit", "最多返回几条，默认 30" }
                },
                new[] { "fromFloor", "toFloor" }));

            tools.Add(Tool("find_events",
                "按参数值搜索事件。例如找所有 duration 大于 3 的 MoveTrack。",
                new Dictionary<string, object>
                {
                    { "type", "事件类型名（可省略）" },
                    { "key", "参数名" },
                    { "value", "要找的值" },
                    { "limit", "最多返回几条，默认 30" }
                },
                new[] { "key" }));

            tools.Add(Tool("add_decoration",
                "新建一个装饰物。type 可选 AddDecoration(图片) / AddText(文本) / AddObject(对象) / AddParticle(粒子)。",
                new Dictionary<string, object>
                {
                    { "type", "装饰物类型：AddDecoration / AddText / AddObject / AddParticle" },
                    { "floor", "放在哪一格（-1 = 播放头那一格）" },
                    { "data", "初始参数的 JSON 对象，例如 {\"tag\":\"bg\",\"position\":[0,0]}（可省略）" }
                },
                new[] { "type" }));

            tools.Add(Tool("set_decoration_param",
                "改装饰物的任意参数（位置 / 标签 / 缩放 / 颜色…）。先 list_decorations 查有哪些参数。",
                new Dictionary<string, object>
                {
                    { "name", "装饰物的显示名或标签" },
                    { "key", "参数名" },
                    { "value", "新值" }
                },
                new[] { "name", "key", "value" }));

            tools.Add(Tool("list_decorations",
                "列出全部装饰物（名字、标签、格号、可见/锁定、参数）。",
                new Dictionary<string, object>
                {
                    { "limit", "最多返回几条，默认 40" }
                },
                new string[0]));

            tools.Add(Tool("delete_events",
                "一次删掉多个事件。比逐条 delete_event 快，且只占一步撤销。",
                new Dictionary<string, object>
                {
                    { "targets", "数组：每项是 {floor, type, ordinal}" }
                },
                new[] { "targets" }));

            tools.Add(Tool("get_selection",
                "读当前选中了什么（事件或装饰物）。动手前先用它确认。",
                new Dictionary<string, object>(), new string[0]));

            tools.Add(Tool("set_event_active",
                "启用/禁用一个事件（不改参数，只开关它）。",
                new Dictionary<string, object>
                {
                    { "floor", "格号" },
                    { "type", "事件类型名" },
                    { "ordinal", "同格同类型里的第几个，从 1 起" },
                    { "active", "true/false" }
                },
                new[] { "floor", "type", "active" }));

            tools.Add(Tool("set_decoration",
                "改某个装饰物的可见 / 锁定状态。",
                new Dictionary<string, object>
                {
                    { "name", "装饰物的显示名或标签" },
                    { "visible", "true/false（可省略）" },
                    { "locked", "true/false（可省略）" }
                },
                new[] { "name" }));

            tools.Add(Tool("delete_decoration",
                "删掉一个装饰物。",
                new Dictionary<string, object> { { "name", "装饰物的显示名或标签" } },
                new[] { "name" }));

            return tools;
        }

        private static JObject Tool(string name, string description,
            Dictionary<string, object> properties, string[] required)
        {
            JObject tool = new JObject();
            tool["type"] = "function";

            JObject function = new JObject();
            function["name"] = name;
            function["description"] = description;

            JObject parameters = new JObject();
            parameters["type"] = "object";

            JObject props = new JObject();
            foreach (KeyValuePair<string, object> pair in properties)
            {
                JObject prop = new JObject();
                // 类型靠名字猜：格号 / 序号 / 秒数是 number，其余 string。
                string key = pair.Key;
                bool numeric = key == "floor" || key == "newFloor" || key == "fromFloor"
                    || key == "toFloor" || key == "ordinal" || key == "limit"
                    || key == "seconds" || key == "targetFloor";
                bool boolean = key == "visible" || key == "locked";
                bool array = key == "targets";
                prop["type"] = array ? "array" : (numeric ? "number" : (boolean ? "boolean" : "string"));
                prop["description"] = pair.Value.ToString();
                if (array)
                {
                    JObject item = new JObject();
                    item["type"] = "object";
                    prop["items"] = item;
                }
                props[key] = prop;
            }
            parameters["properties"] = props;

            // **一定要给 required**，否则模型会把参数写成空对象。
            if (required != null && required.Length > 0)
            {
                JArray req = new JArray();
                for (int i = 0; i < required.Length; i++)
                {
                    req.Add(required[i]);
                }
                parameters["required"] = req;
            }

            function["parameters"] = parameters;
            tool["function"] = function;
            return tool;
        }

        // ──────────────────────────────────────────────────────────────
        //  分发
        // ──────────────────────────────────────────────────────────────

        /// <summary>执行一次工具调用，返回给模型的结果文本。</summary>
        internal static string Invoke(string name, JObject args,
            EditorStudioOverlay overlay, EditorTimelineView timeline,
            EditorDecorationList decorations)
        {
            try
            {
                if (string.IsNullOrEmpty(name))
                {
                    return Error("工具名为空");
                }

                if (name == "set_event_param") return SetEventParam(overlay, args);
                if (name == "add_floor") return AddFloor(args);
                if (name == "delete_floor") return DeleteFloor(args);
                if (name == "delete_floor_range") return DeleteFloorRange(args);
                if (name == "rotate_floor") return RotateFloor(args);
                if (name == "flip_floor") return FlipFloor(args);
                if (name == "select_floor") return SelectFloor(args);
                if (name == "count_floors") return CountFloors();
                if (name == "add_event") return AddEvent(overlay, args);
                if (name == "delete_event") return DeleteEvent(overlay, args);
                if (name == "move_event") return MoveEvent(overlay, args);
                if (name == "copy_events") return CopyEvents(timeline, args);
                if (name == "paste_events") return PasteEvents(overlay, args);
                if (name == "select_events") return SelectEvents(timeline, args);
                if (name == "clear_selection") return ClearSelection(timeline);
                if (name == "undo") return UndoRedo(true);
                if (name == "redo") return UndoRedo(false);
                if (name == "seek_to") return SeekTo(overlay, args);
                if (name == "list_events") return ListEvents(args);
                if (name == "find_events") return FindEvents(args);
                if (name == "add_decoration") return AddDecoration(decorations, args);
                if (name == "set_decoration_param") return SetDecorationParam(decorations, args);
                if (name == "list_decorations") return ListDecorations(decorations, args);
                if (name == "delete_events") return DeleteEvents(args);
                if (name == "get_selection") return GetSelection(timeline, decorations);
                if (name == "set_event_active") return SetEventActive(args);
                if (name == "set_decoration") return SetDecoration(decorations, args);
                if (name == "delete_decoration") return DeleteDecoration(decorations, args);

                return Error("不认识的工具：" + name);
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[AiTools] " + name + " 失败：" + exception);
                return Error(name + " 执行异常：" + exception.Message);
            }
        }

        private static string Error(string text)
        {
            JObject root = new JObject();
            root["ok"] = false;
            root["error"] = text;
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string Ok(string text)
        {
            JObject root = new JObject();
            root["ok"] = true;
            root["result"] = text;
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }

        // ── 格（floor）────────────────────────────────────────────────

        private static string AddFloor(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return Error("编辑器不可用");
            }
            // `CreateFloorWithCharOrAngle` 内部用 SaveStateScope，
            // 也就是**自带原生撤销** —— 不用我们补记录。
            float angle = Float(args, "angle", -999f);
            string charText = Str(args, "char");
            char chara = string.IsNullOrEmpty(charText) ? '?' : charText[0];
            bool fullSpin = Bool(args, "fullSpin");

            if (angle == -999f && string.IsNullOrEmpty(charText))
            {
                return Error("angle 和 char 都没有");
            }
            editor.CreateFloorWithCharOrAngle(angle, chara, true, fullSpin);
            return Ok("已新增一格（当前共 " + FloorCount() + " 格）");
        }

        private static string DeleteFloor(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null)
            {
                return Error("编辑器不可用");
            }
            int floor = Int(args, "floor");
            if (floor < 0 || floor >= editor.floors.Count)
            {
                return Error("格号越界：共 " + editor.floors.Count + " 格");
            }

            // 先选中它 —— DeleteSingleSelection 是删"选中的那一格"。
            SelectFloorInternal(editor, floor);

            bool backwards = args["backwards"] == null || Bool(args, "backwards");
            // 走了原生入口，撤销由它自己的 SaveStateScope 负责。
            editor.DeleteSingleSelection(backwards);
            return Ok("已删除（当前共 " + FloorCount() + " 格）");
        }

        private static string DeleteFloorRange(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null)
            {
                return Error("编辑器不可用");
            }
            int from = Int(args, "fromFloor");
            int to = Int(args, "toFloor");
            if (from < 1)
            {
                // 第 0 格是起点，删不掉（原生也拦这个）。
                return Error("不能删第 0 格");
            }
            if (from > to)
            {
                int swap = from;
                from = to;
                to = swap;
            }
            if (to >= editor.floors.Count)
            {
                return Error("结束格号越界：共 " + editor.floors.Count + " 格");
            }

            // **从后往前删。** 先删小的会把后面的大下标整体前移，
            // 再按原下标去删就删错了人 —— 这个坑原生注释里写过。
            int removed = 0;
            for (int index = to; index >= from; index--)
            {
                if (index < 1 || index >= editor.floors.Count)
                {
                    continue;
                }
                SelectFloorInternal(editor, index);
                editor.DeleteSingleSelection(true);
                removed++;
            }
            return Ok("已删除 " + removed + " 格（当前共 " + FloorCount() + " 格）");
        }

        private static string RotateFloor(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.selectedFloors == null
                || editor.selectedFloors.Count == 0)
            {
                return Error("先选中一格（用 select_floor）");
            }
            int degrees = Int(args, "degrees", 90);
            if (degrees == 180)
            {
                editor.RotateFloor180(editor.selectedFloors[0]);
            }
            else
            {
                // 270 顺时针 = 90 逆时针。
                bool cw = degrees != 270;
                if (editor.selectedFloors.Count == 1)
                {
                    editor.RotateFloor(editor.selectedFloors[0], cw);
                }
                else
                {
                    editor.RotateSelection(cw);
                }
            }
            return Ok("已旋转 " + degrees + "°");
        }

        private static string FlipFloor(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.selectedFloors == null
                || editor.selectedFloors.Count == 0)
            {
                return Error("先选中一格（用 select_floor）");
            }
            bool horizontal = !string.Equals(Str(args, "axis"), "vertical",
                StringComparison.OrdinalIgnoreCase);
            if (editor.selectedFloors.Count == 1)
            {
                editor.FlipFloor(editor.selectedFloors[0], horizontal);
            }
            else
            {
                editor.FlipSelection(horizontal);
            }
            return Ok("已" + (horizontal ? "水平" : "垂直") + "翻转");
        }

        private static string SelectFloor(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null)
            {
                return Error("编辑器不可用");
            }
            int floor = Int(args, "floor");
            if (floor < 0 || floor >= editor.floors.Count)
            {
                return Error("格号越界：共 " + editor.floors.Count + " 格");
            }
            SelectFloorInternal(editor, floor);
            return Ok("已选中第 " + floor + " 格");
        }

        /// <summary>
        /// 选中某一格。**不带动画面** —— AI 只是要一个操作目标，
        /// 镜头跟着跳会让用户失去正在看的位置。
        /// </summary>
        private static void SelectFloorInternal(scnEditor editor, int floor)
        {
            if (editor.floors == null || floor < 0 || floor >= editor.floors.Count)
            {
                return;
            }
            try
            {
                // 这个标记告诉播放桥「这次选中是脚本行为，别跟着挪镜头」。
                // 装饰物列表的新建也是这么处理的。
                EditorPlaybackBridge.MarkNextFloorSelect(
                    EditorPlaybackBridge.FloorSelectPlayheadSync);
                editor.SelectFloor(editor.floors[floor], cameraJump: false);
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 选中格失败：" + exception.Message);
            }
        }

        private static int FloorCount()
        {
            scnEditor editor = scnEditor.instance;
            return editor == null || editor.floors == null ? 0 : editor.floors.Count;
        }

        private static string CountFloors()
        {
            return Ok("共 " + FloorCount() + " 格");
        }



        private static LevelEvent Find(int floor, string type, int ordinal)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null || floor < 0 || string.IsNullOrEmpty(type))
            {
                return null;
            }
            int seen = 0;
            for (int i = 0; i < editor.events.Count; i++)
            {
                LevelEvent item = editor.events[i];
                if (item == null || item.floor != floor)
                {
                    continue;
                }
                if (!string.Equals(item.eventType.ToString(), type, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                seen++;
                if (seen == Math.Max(1, ordinal))
                {
                    return item;
                }
            }
            return null;
        }

        private static string SetEventParam(EditorStudioOverlay overlay, JObject args)
        {
            LevelEvent target = Find(Int(args, "floor"), Str(args, "type"), Int(args, "ordinal", 1));
            if (target == null)
            {
                return Error("找不到事件：格 " + Int(args, "floor") + " 的 " + Str(args, "type"));
            }
            string key = Str(args, "key");
            if (string.IsNullOrEmpty(key))
            {
                return Error("缺少 key");
            }
            object value = ConvertValue(target, key, args["value"]);
            EditorPropertyPanel panel = overlay == null ? null : overlay.PropertyPanel;
            if (panel == null)
            {
                return Error("参数栏不可用");
            }

            // **按真实结果回报。** 三种情况会写不进去：
            //   · 只读模式被 AllowEdit 拦下
            //   · 新值和旧值一样（SameValue 早退）
            //   · 这个事件根本没有这个参数
            // 以前无条件返回 Ok，AI 就会对着用户说"已写入"而实际没变。
            bool written = panel.Commit(target, key, value);
            if (!written)
            {
                return Error("没写进去：" + key + " = " + value
                    + "。可能是只读模式、值本来就一样、或者这个事件没有该参数。");
            }
            return Ok("已写入 " + key + " = " + value
                + "（格 " + target.floor + " 的 " + target.eventType + "）");
        }

        private static string AddEvent(EditorStudioOverlay overlay, JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null)
            {
                return Error("编辑器未就绪");
            }
            int floor = Int(args, "floor");
            string type = Str(args, "type");
            LevelEventType kind;
            if (!TryEnum(type, out kind))
            {
                return Error("不认识的事件类型：" + type);
            }

            LevelEvent created = new LevelEvent(floor, kind);
            JObject data = args["data"] as JObject;
            if (data != null)
            {
                foreach (KeyValuePair<string, JToken> pair in data)
                {
                    if (pair.Key == "floor")
                    {
                        continue;
                    }
                    created[pair.Key] = ConvertValue(created, pair.Key, pair.Value);
                }
            }
            int index = editor.events.Count;
            editor.events.Add(created);
            EditorCommandHistory.RecordEventCreates(editor,
                new List<LevelEvent> { created }, index);
            // **验证真的进了列表。** 只 Add 不校验的话，某个前置条件
            // 静默失败时 AI 会以为加成功了。
            if (!editor.events.Contains(created))
            {
                return Error("新增失败：事件没有进列表");
            }
            return Ok("已在格 " + floor + " 新增 " + type
                + "（当前共 " + editor.events.Count + " 个事件）");
        }

        private static string DeleteEvent(EditorStudioOverlay overlay, JObject args)
        {
            scnEditor editor = scnEditor.instance;
            LevelEvent target = Find(Int(args, "floor"), Str(args, "type"), Int(args, "ordinal", 1));
            if (target == null)
            {
                return Error("找不到要删的事件");
            }
            int index = editor.events.IndexOf(target);
            bool removed = EditorCommandHistory.RemoveEvent(editor, target, index);
            if (!removed)
            {
                return Error("删除失败");
            }
            if (editor.events.Contains(target))
            {
                return Error("删除报告成功，但事件还在列表里");
            }
            return Ok("已删除（当前共 " + editor.events.Count + " 个事件）");
        }

        private static string MoveEvent(EditorStudioOverlay overlay, JObject args)
        {
            LevelEvent target = Find(Int(args, "floor"), Str(args, "type"), Int(args, "ordinal", 1));
            if (target == null)
            {
                return Error("找不到要移动的事件");
            }
            int newFloor = Int(args, "newFloor");
            if (newFloor < 0)
            {
                return Error("缺少 newFloor");
            }
            EditorPropertyPanel panel = overlay == null ? null : overlay.PropertyPanel;
            if (panel == null)
            {
                return Error("参数栏不可用");
            }
            if (!panel.Commit(target, "floor", newFloor))
            {
                return Error("没移成功（只读模式，或目标格和原来一样）");
            }
            return Ok("已移到格 " + newFloor);
        }

        // ── 剪贴板 ────────────────────────────────────────────────────

        private static string CopyEvents(EditorTimelineView timeline, JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || timeline == null)
            {
                return Error("编辑器未就绪");
            }

            string scope = Str(args, "scope");
            List<LevelEvent> source = new List<LevelEvent>();
            if (string.Equals(scope, "range", StringComparison.OrdinalIgnoreCase))
            {
                int from = Int(args, "fromFloor");
                int to = Int(args, "toFloor");
                for (int i = 0; i < editor.events.Count; i++)
                {
                    LevelEvent item = editor.events[i];
                    if (item != null && item.floor >= from && item.floor <= to)
                    {
                        source.Add(item);
                    }
                }
            }
            else
            {
                source.AddRange(timeline.PanelSelection());
            }

            if (source.Count == 0)
            {
                return Error("没有可复制的事件");
            }
            int copied = EditorTimelineClipboard.Copy(source);
            return Ok("已复制 " + copied + " 个事件");
        }

        private static string PasteEvents(EditorStudioOverlay overlay, JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return Error("编辑器未就绪");
            }
            if (!EditorTimelineClipboard.HasContent)
            {
                return Error("剪贴板是空的");
            }
            int target = Int(args, "targetFloor");
            List<LevelEvent> created = EditorTimelineClipboard.Paste(editor, target);
            return Ok("已粘贴 " + created.Count + " 个事件到格 " + target);
        }

        // ── 选中 ──────────────────────────────────────────────────────

        private static string SelectEvents(EditorTimelineView timeline, JObject args)
        {
            if (timeline == null)
            {
                return Error("时间轴不可用");
            }
            JArray targets = args["targets"] as JArray;
            if (targets == null || targets.Count == 0)
            {
                return Error("缺少 targets");
            }
            LevelEvent first = null;
            int count = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                JObject item = targets[i] as JObject;
                if (item == null)
                {
                    continue;
                }
                LevelEvent target = Find(Int(item, "floor"), Str(item, "type"),
                    Int(item, "ordinal", 1));
                if (target != null)
                {
                    if (first == null)
                    {
                        first = target;
                    }
                    count++;
                }
            }
            if (first == null)
            {
                return Error("一条都没找到");
            }
            // 普通事件和装饰物的选中走两套原生入口。
            if (first.eventType == LevelEventType.AddDecoration
                || first.eventType == LevelEventType.AddText
                || first.eventType == LevelEventType.AddObject
                || first.eventType == LevelEventType.AddParticle)
            {
                scnEditor editor = scnEditor.instance;
                editor.SelectDecoration(first, jumpToDecoration: false, showPanel: false);
            }
            else
            {
                timeline.SelectEventFromAi(first);
            }
            return Ok("已选中 " + count + " 个事件");
        }

        private static string ClearSelection(EditorTimelineView timeline)
        {
            if (timeline == null)
            {
                return Error("时间轴不可用");
            }
            timeline.ClearSelection();
            return Ok("已清空选中");
        }

        private static string UndoRedo(bool undo)
        {
            string status;
            bool ok = undo
                ? EditorCommandHistory.TryUndo(out status)
                : EditorCommandHistory.TryRedo(out status);
            return ok ? Ok(status ?? "完成") : Error(status ?? "没有可撤销/重做的操作");
        }

        // ── 时间 / 查询 ────────────────────────────────────────────────

        private static string SeekTo(EditorStudioOverlay overlay, JObject args)
        {
            EditorTimelineView timeline = overlay == null ? null : overlay.Timeline;
            if (timeline == null)
            {
                return Error("时间轴不可用");
            }
            float seconds = Float(args, "seconds");
            if (seconds < 0f)
            {
                return Error("seconds 必须 >= 0");
            }
            timeline.SeekToTimeFromAi(seconds);
            return Ok("播放头已跳到 " + seconds.ToString("0.00") + "s");
        }

        private static string ListEvents(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null)
            {
                return Error("编辑器未就绪");
            }
            int from = Int(args, "fromFloor");
            int to = Int(args, "toFloor", from);
            int limit = Math.Min(Math.Max(1, Int(args, "limit", 30)), 60);
            string type = Str(args, "type");

            StringBuilder builder = new StringBuilder();
            int emitted = 0;
            int total = 0;
            for (int i = 0; i < editor.events.Count; i++)
            {
                LevelEvent item = editor.events[i];
                if (item == null || item.floor < from || item.floor > to)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(type)
                    && !string.Equals(item.eventType.ToString(), type, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                total++;
                if (emitted >= limit)
                {
                    continue;
                }
                AppendEvent(builder, item);
                emitted++;
            }
            if (total == 0)
            {
                return Ok("这个范围里没有事件");
            }
            if (total > emitted)
            {
                builder.Append("（共 ").Append(total).Append(" 条，只列了前 ")
                    .Append(emitted).Append(" 条）");
            }
            return Ok(builder.ToString());
        }

        private static string FindEvents(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.events == null)
            {
                return Error("编辑器未就绪");
            }
            string type = Str(args, "type");
            string key = Str(args, "key");
            string want = Str(args, "value");
            int limit = Math.Min(Math.Max(1, Int(args, "limit", 30)), 60);

            StringBuilder builder = new StringBuilder();
            int emitted = 0;
            int total = 0;
            for (int i = 0; i < editor.events.Count; i++)
            {
                LevelEvent item = editor.events[i];
                if (item == null)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(type)
                    && !string.Equals(item.eventType.ToString(), type, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                object actual;
                item.TryGet<object>(key, out actual);
                if (actual == null)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(want)
                    && !string.Equals(actual.ToString(), want, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                total++;
                if (emitted >= limit)
                {
                    continue;
                }
                AppendEvent(builder, item);
                emitted++;
            }
            if (total == 0)
            {
                return Ok("没找到匹配的事件");
            }
            if (total > emitted)
            {
                builder.Append("（共 ").Append(total).Append(" 条，只列了前 ")
                    .Append(emitted).Append(" 条）");
            }
            return Ok(builder.ToString());
        }

        private static void AppendEvent(StringBuilder builder, LevelEvent item)
        {
            builder.Append("- 格 ").Append(item.floor)
                .Append("  ").Append(item.eventType);
            Dictionary<string, object> data = item.GetData();
            if (data != null && data.Count > 0)
            {
                builder.Append(" { ");
                int n = 0;
                foreach (KeyValuePair<string, object> pair in data)
                {
                    if (n++ > 0)
                    {
                        builder.Append(", ");
                    }
                    string text = pair.Value == null ? "null" : pair.Value.ToString();
                    if (text != null && text.Length > 40)
                    {
                        text = text.Substring(0, 40) + "…";
                    }
                    builder.Append(pair.Key).Append("=").Append(text);
                    if (n >= 8)
                    {
                        builder.Append(", …");
                        break;
                    }
                }
                builder.Append(" }");
            }
            builder.AppendLine();
        }

        // ── 装饰物 ────────────────────────────────────────────────────

        private static string AddDecoration(EditorDecorationList decorations, JObject args)
        {
            if (decorations == null)
            {
                return Error("装饰物列表不可用");
            }
            string type = Str(args, "type");
            LevelEventType kind;
            if (!TryEnum(type, out kind))
            {
                return Error("不认识的装饰物类型：" + type);
            }
            if (kind != LevelEventType.AddDecoration && kind != LevelEventType.AddText
                && kind != LevelEventType.AddObject && kind != LevelEventType.AddParticle)
            {
                return Error("不是装饰物类型：" + type);
            }

            // **走列表自己那个新建入口。** 它内部会先把选中挪到播放头、
            // 再调 `editor.AddDecoration`（那条会建出场景里的可见对象），
            // 最后补撤销记录 —— 直接调 AddDecoration 会漏掉前两步。
            decorations.CreateDecorationFromImGui(kind);

            // 新条目永远是最后一个（AddDecoration 是追加）。
            EditorDecorationList.DecoEntry created = decorations.LastEntryFromAi();
            if (created == null)
            {
                return Error("新建后没找到条目（可能被只读模式拦下了）");
            }

            // 初始参数：新建完之后再写，走和 set_decoration_param 同一条路。
            JObject data = args["data"] as JObject;
            if (data != null)
            {
                foreach (KeyValuePair<string, JToken> pair in data)
                {
                    object value = ConvertValue(created.Source, pair.Key, pair.Value);
                    created.Source[pair.Key] = value;
                }
            }

            return Ok("已新增 " + type + "：" + (created.DisplayName ?? created.Tag ?? ""));
        }

        private static string SetDecorationParam(EditorDecorationList decorations, JObject args)
        {
            if (decorations == null)
            {
                return Error("装饰物列表不可用");
            }
            string name = Str(args, "name");
            string key = Str(args, "key");
            if (string.IsNullOrEmpty(key))
            {
                return Error("缺少 key");
            }

            EditorDecorationList.DecoEntry entry = decorations.FindEntryFromAi(name);
            if (entry == null)
            {
                return Error("找不到装饰物：" + name);
            }

            object value = ConvertValue(entry.Source, key, args["value"]);
            entry.Source[key] = value;
            return Ok("已写入 " + key + " = " + value);
        }

        private static string ListDecorations(EditorDecorationList decorations, JObject args)
        {
            if (decorations == null)
            {
                return Error("装饰物列表不可用");
            }
            int limit = Math.Min(Math.Max(1, Int(args, "limit", 40)), 80);
            return Ok(decorations.DescribeAllFromAi(limit));
        }

        // ── 批量 / 查询 ────────────────────────────────────────────────

        private static string DeleteEvents(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return Error("编辑器未就绪");
            }
            JArray targets = args["targets"] as JArray;
            if (targets == null || targets.Count == 0)
            {
                return Error("缺少 targets");
            }

            List<LevelEvent> found = new List<LevelEvent>();
            for (int i = 0; i < targets.Count; i++)
            {
                JObject item = targets[i] as JObject;
                if (item == null)
                {
                    continue;
                }
                LevelEvent target = Find(Int(item, "floor"), Str(item, "type"),
                    Int(item, "ordinal", 1));
                if (target != null)
                {
                    found.Add(target);
                }
            }
            if (found.Count == 0)
            {
                return Error("一条都没找到");
            }
            // `RemoveEvents` 内部按「删除前下标从大到小」删，只占一步撤销 ——
            // 这个顺序问题它自己已经处理过，别在这里重排。
            bool ok = EditorCommandHistory.RemoveEvents(editor, found);
            return ok ? Ok("已删除 " + found.Count + " 个事件")
                : Error("删除失败");
        }

        private static string GetSelection(EditorTimelineView timeline,
            EditorDecorationList decorations)
        {
            if (timeline == null)
            {
                return Error("时间轴不可用");
            }
            StringBuilder builder = new StringBuilder();

            List<LevelEvent> selection = timeline.PanelSelection();
            if (selection != null && selection.Count > 0)
            {
                builder.Append("选中 ").Append(selection.Count).Append(" 个事件：\n");
                for (int i = 0; i < selection.Count && i < 20; i++)
                {
                    LevelEvent item = selection[i];
                    builder.Append("- 格 ").Append(item.floor)
                        .Append("  ").Append(item.eventType).AppendLine();
                }
            }
            else
            {
                builder.Append("没有选中的事件。\n");
            }

            LevelEvent primary = timeline.SelectedEvent;
            if (primary != null)
            {
                builder.Append("主选中：格 ").Append(primary.floor)
                    .Append("  ").Append(primary.eventType).AppendLine();
            }
            return Ok(builder.ToString());
        }

        private static string SetEventActive(JObject args)
        {
            scnEditor editor = scnEditor.instance;
            LevelEvent target = Find(Int(args, "floor"), Str(args, "type"), Int(args, "ordinal", 1));
            if (target == null)
            {
                return Error("找不到事件");
            }
            if (editor == null)
            {
                return Error("编辑器未就绪");
            }
            bool active = Bool(args, "active");
            bool before = target.active;
            if (before == active)
            {
                return Ok("本来就是 " + active);
            }
            target.active = active;
            EditorCommandHistory.RecordEventActive(editor, target, before, active);
            return Ok("已" + (active ? "启用" : "禁用"));
        }


        private static string SetDecoration(EditorDecorationList decorations, JObject args)
        {
            if (decorations == null)
            {
                return Error("装饰物列表不可用");
            }
            string name = Str(args, "name");
            EditorDecorationList.DecoEntry entry = decorations.FindEntryFromAi(name);
            if (entry == null)
            {
                return Error("找不到装饰物：" + name);
            }
            bool changed = false;
            if (args["visible"] != null)
            {
                bool visible = Bool(args, "visible");
                if (entry.Visible != visible)
                {
                    decorations.ToggleVisibleEntry(entry);
                    changed = true;
                }
            }
            if (args["locked"] != null)
            {
                bool locked = Bool(args, "locked");
                if (entry.Locked != locked)
                {
                    decorations.ToggleLockedEntry(entry);
                    changed = true;
                }
            }
            return Ok(changed ? "已修改装饰物状态" : "状态没变");
        }

        private static string DeleteDecoration(EditorDecorationList decorations, JObject args)
        {
            if (decorations == null)
            {
                return Error("装饰物列表不可用");
            }
            string name = Str(args, "name");
            EditorDecorationList.DecoEntry entry = decorations.FindEntryFromAi(name);
            if (entry == null)
            {
                return Error("找不到装饰物：" + name);
            }
            decorations.DeleteEntry(entry);
            return Ok("已删除装饰物 " + name);
        }

        // ── 参数读取辅助 ──────────────────────────────────────────────

        private static int Int(JObject args, string key, int fallback = -1)
        {
            JToken token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }
            try
            {
                return (int)token;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static float Float(JObject args, string key, float fallback = -1f)
        {
            JToken token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }
            try
            {
                return (float)token;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string Str(JObject args, string key)
        {
            JToken token = args == null ? null : args[key];
            return token == null || token.Type == JTokenType.Null ? null : token.ToString();
        }

        private static bool Bool(JObject args, string key)
        {
            JToken token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return false;
            }
            try
            {
                return (bool)token;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryEnum(string text, out LevelEventType value)
        {
            value = LevelEventType.None;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            try
            {
                value = (LevelEventType)Enum.Parse(typeof(LevelEventType), text, true);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// JSON 值 → 这个参数真正要的类型。
        /// 直接塞 JToken 会在下游被静默忽略（「AI 说改了但没变」）。
        /// </summary>
        internal static object ConvertValue(LevelEvent target, string key, JToken value)
        {
            object current;
            target.TryGet<object>(key, out current);

            try
            {
                if (current is float) return (float)value;
                if (current is int) return (int)value;
                if (current is bool) return (bool)value;
                if (current is double) return (double)value;
                if (current is string) return value.ToString();
            }
            catch (Exception)
            {
                return null;
            }

            if (value == null)
            {
                return null;
            }
            switch (value.Type)
            {
                case JTokenType.Integer: return (int)value;
                case JTokenType.Float: return (float)value;
                case JTokenType.Boolean: return (bool)value;
                default: return value.ToString();
            }
        }
    }
}
