using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// AI 请求层。**流式输出 + 思考过程分离**。
    ///
    /// DeepSeek 官方的流式格式（2026-11-29 核对过官方文档）：
    /// 每个 SSE 分片里的 `choices[0].delta` 有两个字段 ——
    ///   · `reasoning_content`：思维链
    ///   · `content`：最终回答
    /// 两者**交替到达**，思维链在前、正文在后。
    ///
    /// 传输层照抄 `VersionGate` 那套 `HttpWebRequest`：
    /// 那边注释里写明了为什么不用 `UnityWebRequest`（Unity 6 里它不读系统代理）。
    ///
    /// **同步阻塞，整趟跑在后台线程**，主线程靠 `<see cref="Poll"/>` 拉增量。
    /// 不用回调进 UI 是因为 UITK 的元素只能在主线程碰。
    /// </summary>
    internal sealed class AiClient
    {
        /// <summary>内置默认值。设置里留空时用这些。</summary>
        private const string DefaultBaseUrl = "https://api.deepseek.com/chat/completions";
        // **deepseek-chat 已下线。** 2026-11-29 实测 /models 只返回
        // deepseek-flash 和 deepseek-v4-pro。
        private const string DefaultModel = "deepseek-flash";
        /// <summary>
        /// 超时。**流式要放宽到两分钟** —— 长任务里思维链能生成很久，
        /// 按 60 秒掐掉会在最需要的场合断线。
        /// </summary>
        private const int TimeoutMs = 120000;

        /// <summary>
        /// 一条消息。role 取 `system` / `user` / `assistant` / `tool`。
        ///
        /// **工具调用要保留原始结构**：assistant 那一轮带着 `tool_calls`，
        /// 回给模型的 `tool` 角色消息必须带同一个 `tool_call_id` ——
        /// 只发文本的话模型对不上是哪次调用，会重复调用。
        /// </summary>
        internal struct Message
        {
            internal string Role;
            internal string Content;
            /// <summary>assistant 回合里的工具调用（原样回传）。null = 没有。</summary>
            internal JArray ToolCalls;
            /// <summary>role = tool 时，回应的是哪一次调用。</summary>
            internal string ToolCallId;
            /// <summary>
            /// assistant 那一轮的思维链。
            ///
            /// **带 tools 的请求必须回传它** —— 官方文档原话：
            /// 「若请求携带 tools 参数：历史轮次的 reasoning_content
            ///  均应回传给 API，并会被拼接进上下文。」
            /// 不回传会被服务端判 422。
            /// </summary>
            internal string ReasoningContent;

            internal Message(string role, string content)
            {
                Role = role;
                Content = content;
                ToolCalls = null;
                ToolCallId = null;
                ReasoningContent = null;
            }

            internal Message(string role, string content, string toolCallId)
            {
                Role = role;
                Content = content;
                ToolCalls = null;
                ToolCallId = toolCallId;
                ReasoningContent = null;
            }
        }

        /// <summary>一次请求的最终结果。</summary>
        internal struct Result
        {
            internal bool Ok;
            /// <summary>成功时是最终回答文本，失败时是错误说明。</summary>
            internal string Text;
            /// <summary>思维链全文（可能为空）。</summary>
            internal string Reasoning;
            /// <summary>这一轮要执行的工具调用。null / 空 = 只是聊天。</summary>
            internal JArray ToolCalls;
        }

        // ── 后台线程与主线程之间的交接 ──
        //
        // **volatile 是必须的**：后台线程写、主线程读。没有它 JIT 可能
        // 把读提到循环外面，于是界面永远看不到增量。
        private volatile bool pending;
        private volatile string streamReasoning = string.Empty;
        private volatile string streamContent = string.Empty;
        private volatile bool streamFinished;
        private volatile bool streamOk;
        private volatile string streamError;
        /// <summary>流里累积的工具调用（按 index 合并成完整的一条）。</summary>
        private JArray streamToolCalls;

        internal bool HasPending { get { return pending; } }

        /// <summary>当前累计的思维链。每帧读它就能拿到增量。</summary>
        internal string StreamReasoning { get { return streamReasoning ?? string.Empty; } }

        /// <summary>当前累计的正文。</summary>
        internal string StreamContent { get { return streamContent ?? string.Empty; } }

        /// <summary>这一轮收完了没（成功或失败都算完）。</summary>
        internal bool StreamFinished { get { return streamFinished; } }

        /// <summary>
        /// 发起一次请求。**不阻塞调用方** —— 起一个后台线程就返回。
        /// 已经有请求在跑时直接返回 false，不排队：AI 窗一次只该有一轮对话，
        /// 排队会让「我已经改了问题」和「AI 在答上一版」错位。
        /// </summary>
        internal bool Send(string baseUrl, string apiKey, string model,
            string effort, List<Message> messages, JArray tools)
        {
            if (pending)
            {
                return false;
            }
            if (string.IsNullOrEmpty(apiKey))
            {
                return false;
            }

            string url = string.IsNullOrEmpty(baseUrl) ? DefaultBaseUrl : baseUrl.Trim();
            string modelName = string.IsNullOrEmpty(model) ? DefaultModel : model.Trim();
            string payload = BuildPayload(modelName, effort, messages, tools);

            pending = true;
            streamFinished = false;
            streamOk = false;
            streamReasoning = string.Empty;
            streamContent = string.Empty;
            streamError = null;
            streamToolCalls = null;

            Thread thread = new Thread(delegate ()
            {
                try
                {
                    StreamSse(url, apiKey, payload);
                }
                catch (Exception exception)
                {
                    streamOk = false;
                    streamError = exception.Message;
                }
                finally
                {
                    // **顺序不能反。** 先置 finished、再清 pending，
                    // 否则主线程可能看到 pending=false 却拿不到结果。
                    streamFinished = true;
                    pending = false;
                }
            }) { IsBackground = true };
            thread.Start();
            return true;
        }

        /// <summary>
        /// 主线程每帧调一次。收完了就返回 true，调用方拿 <see cref="Result"/>。
        /// **还在流的时候返回 false** —— 那时调用方去读 <see cref="StreamReasoning"/>
        /// 和 <see cref="StreamContent"/> 拿增量。
        /// </summary>
        internal bool Poll(out Result result)
        {
            result = default(Result);
            if (pending || !streamFinished)
            {
                return false;
            }
            if (streamContent == null && streamError == null && streamReasoning == null)
            {
                return false;
            }

            result.Ok = streamOk;
            result.Reasoning = streamReasoning ?? string.Empty;
            result.ToolCalls = streamToolCalls;
            result.Text = streamOk
                ? (streamContent ?? string.Empty)
                : (streamError ?? "请求失败（详见日志）");

            // 交完就清干净 —— 下一次请求从这里重新开始。
            streamFinished = false;
            streamReasoning = null;
            streamContent = null;
            streamError = null;
            streamToolCalls = null;
            return true;
        }

        private static string BuildPayload(string model, string effort,
            List<Message> messages, JArray tools)
        {
            JObject root = new JObject();
            root["model"] = model;
            // **流式。** 长任务里等一整个回复出来再显示，期间界面什么都不动，
            // 用户会以为卡死了。
            root["stream"] = true;

            // **思考模式默认开**（官方文档：`thinking.type = enabled`）。
            JObject thinking = new JObject();
            thinking["type"] = "enabled";
            root["thinking"] = thinking;

            // 官方只有 low / high / max 三档。**空值不传**，用服务端默认。
            if (!string.IsNullOrEmpty(effort))
            {
                root["reasoning_effort"] = effort;
            }

            // **不传 temperature。** 官方文档原话：思考模式不支持
            // temperature / presence_penalty / frequency_penalty ——
            // 传了不报错，但也不会生效。

            // **工具定义随请求发**。不发的话模型只会聊天。
            if (tools != null && tools.Count > 0)
            {
                root["tools"] = tools;
                root["tool_choice"] = "auto";
            }

            JArray array = new JArray();
            for (int i = 0; i < messages.Count; i++)
            {
                Message source = messages[i];
                JObject item = new JObject();
                item["role"] = source.Role;
                item["content"] = source.Content ?? string.Empty;
                // assistant 那轮带着 tool_calls 要原样回传 ——
                // 少了它，下一轮模型对不上是哪一次调用。
                if (source.ToolCalls != null && source.ToolCalls.Count > 0)
                {
                    item["tool_calls"] = source.ToolCalls;
                }
                if (!string.IsNullOrEmpty(source.ToolCallId))
                {
                    item["tool_call_id"] = source.ToolCallId;
                }
                // 带 tools 的请求必须回传思维链，否则服务端 422。
                if (!string.IsNullOrEmpty(source.ReasoningContent))
                {
                    item["reasoning_content"] = source.ReasoningContent;
                }
                array.Add(item);
            }
            root["messages"] = array;
            return root.ToString(Formatting.None);
        }

        /// <summary>
        /// 逐行读 SSE，把 `delta.reasoning_content` 和 `delta.content`
        /// 分别累进两个字段。
        ///
        /// `ReadLine` 会阻塞到凑够一行 —— 这正是流式想要的行为：
        /// 分片一到就解一行，主线程下一帧就能读到新的累计值。
        /// </summary>
        private void StreamSse(string url, string apiKey, string payload)
        {
            EnsureTls();
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Accept = "text/event-stream";
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            request.UserAgent = "ADOFAIEditorStudio";
            request.Proxy = WebRequest.DefaultWebProxy;
            request.Headers["Authorization"] = "Bearer " + apiKey;
            // 关掉响应缓冲，才能真正一段段拿到。
            request.AllowReadStreamBuffering = false;

            byte[] body = Encoding.UTF8.GetBytes(payload);
            request.ContentLength = body.Length;
            using (Stream requestStream = request.GetRequestStream())
            {
                requestStream.Write(body, 0, body.Length);
            }

            StringBuilder reasoning = new StringBuilder();
            StringBuilder content = new StringBuilder();

            HttpWebResponse response = null;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException exception)
            {
                // **把服务端的错误正文读出来。** 只报状态码等于没说 ——
                // 422 的正文里会写明是哪一条消息不合法。
                string detail = exception.Status.ToString();
                HttpWebResponse errorResponse = exception.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    detail += " HTTP " + (int)errorResponse.StatusCode;
                    try
                    {
                        using (Stream stream = errorResponse.GetResponseStream())
                        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string text = reader.ReadToEnd();
                            if (!string.IsNullOrEmpty(text))
                            {
                                detail += "\n" + (text.Length > 900
                                    ? text.Substring(0, 900) + "…" : text);
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // 读不出来就算了，状态码已经在 detail 里。
                    }
                }
                Main.Logger.Log("[Ai] 请求被拒：" + detail);
                streamOk = false;
                streamError = "请求被拒（" + (int)(errorResponse == null
                    ? 0 : (int)errorResponse.StatusCode) + "）：" + detail;
                return;
            }

            using (response)
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        string data = line.Substring(5).Trim();
                        if (data == "[DONE]")
                        {
                            break;
                        }
                        AppendDelta(data, reasoning, content);
                    }
                    // `event:` / `id:` / `:` 注释行一律忽略 —— 我们只吃 data。
                }
            }

            streamReasoning = reasoning.ToString();
            streamContent = content.ToString();
            // **有工具调用但没正文也算成功** —— 模型这一轮就是在调工具，
            // 正文下一轮才出。
            bool hasTools = streamToolCalls != null && streamToolCalls.Count > 0;
            streamOk = streamContent.Length > 0 || hasTools;
            if (!streamOk)
            {
                streamError = "响应里既没有正文也没有工具调用";
            }
        }

        /// <summary>
        /// 解析一个分片。**解析失败不抛** —— 流式里偶尔会有空内容或
        /// 非 JSON 的心跳行，抛一次整轮就废了。
        /// </summary>
        private void AppendDelta(string json, StringBuilder reasoning, StringBuilder content)
        {
            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (Exception)
            {
                return;
            }

            JArray choices = root["choices"] as JArray;
            if (choices == null || choices.Count == 0)
            {
                // 有些服务在流尾发一个只有 usage 的分片，没有 choices。
                return;
            }
            JObject first = choices[0] as JObject;
            if (first == null)
            {
                return;
            }
            JObject delta = first["delta"] as JObject;
            if (delta == null)
            {
                return;
            }

            JToken reason = delta["reasoning_content"];
            if (reason != null)
            {
                string text = reason.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    reasoning.Append(text);
                    // 每片都推一次：主线程按这个字段有没有变来决定要不要重画。
                    streamReasoning = reasoning.ToString();
                }
            }

            JToken body = delta["content"];
            if (body != null)
            {
                string text = body.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    content.Append(text);
                    streamContent = content.ToString();
                }
            }

            // **工具调用是分片拼出来的。** 每个分片只带 `index` 和
            // `function.arguments` 的一小段字符串，按 index 累加才成一条完整调用。
            // 不合并的话拿到的一直是半截 JSON。
            JArray toolCalls = delta["tool_calls"] as JArray;
            if (toolCalls != null && toolCalls.Count > 0)
            {
                MergeToolCalls(toolCalls);
            }
        }

        /// <summary>
        /// 把分片合并成完整调用。按 `index` 定位槽位，
        /// `function.arguments` 逐片拼接（**是字符串累加，不是 JSON 合并**）。
        /// </summary>
        private void MergeToolCalls(JArray incoming)
        {
            if (streamToolCalls == null)
            {
                streamToolCalls = new JArray();
            }

            for (int i = 0; i < incoming.Count; i++)
            {
                JObject piece = incoming[i] as JObject;
                if (piece == null)
                {
                    continue;
                }

                int index = piece.Value<int?>("index") ?? streamToolCalls.Count;
                while (streamToolCalls.Count <= index)
                {
                    streamToolCalls.Add(new JObject());
                }

                JObject slot = streamToolCalls[index] as JObject;
                if (slot == null)
                {
                    slot = new JObject();
                    streamToolCalls[index] = slot;
                }

                JToken id = piece["id"];
                if (id != null && !string.IsNullOrEmpty(id.ToString()))
                {
                    slot["id"] = id.ToString();
                }
                JToken type = piece["type"];
                if (type != null)
                {
                    slot["type"] = type.ToString();
                }

                JObject function = piece["function"] as JObject;
                if (function == null)
                {
                    continue;
                }

                JObject targetFunction = slot["function"] as JObject;
                if (targetFunction == null)
                {
                    targetFunction = new JObject();
                    slot["function"] = targetFunction;
                }

                JToken name = function["name"];
                if (name != null && !string.IsNullOrEmpty(name.ToString()))
                {
                    targetFunction["name"] = name.ToString();
                }

                // **参数是逐片累加的字符串。**
                JToken args = function["arguments"];
                if (args != null)
                {
                    string text = args.ToString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        string existing = targetFunction.Value<string>("arguments");
                        targetFunction["arguments"] = (existing ?? string.Empty) + text;
                    }
                }
            }
        }

        private static bool tlsConfigured;

        private static void EnsureTls()
        {
            if (tlsConfigured)
            {
                return;
            }
            tlsConfigured = true;
            try
            {
                const SecurityProtocolType modern =
                    SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
                ServicePointManager.SecurityProtocol = modern;
            }
            catch (Exception)
            {
                try
                {
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                }
                catch (Exception)
                {
                    // 运行时两样都不认，用默认值。
                }
            }
        }

        // ── 模型列表（设置页用，不流式）──────────────────────────────

        /// <summary>
        /// 拉模型列表。返回模型名的数组，失败返回 null。
        /// 端点从 chat/completions 反推成 /models（OpenAI 协议的标准路径）。
        /// </summary>
        internal static string[] FetchModels(string baseUrl, string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                return null;
            }

            string url = ModelsUrl(baseUrl);
            EnsureTls();
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 20000;
                request.UserAgent = "ADOFAIEditorStudio";
                request.Proxy = WebRequest.DefaultWebProxy;
                request.Headers["Authorization"] = "Bearer " + apiKey;

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return ParseModels(reader.ReadToEnd());
                }
            }
            catch (WebException exception)
            {
                Main.Logger.Log("[Ai] 拉模型列表失败：" + exception.Status
                    + " / " + exception.Message);
                return null;
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 拉模型列表异常：" + exception.Message);
                return null;
            }
        }

        /// <summary>
        /// chat/completions 端点 → /models。两种常见写法都认：
        /// `<base>/chat/completions` 和 `<base>/v1/chat/completions`。
        /// </summary>
        private static string ModelsUrl(string baseUrl)
        {
            string url = string.IsNullOrEmpty(baseUrl) ? DefaultBaseUrl : baseUrl.Trim();
            const string tail = "/chat/completions";
            if (url.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
            {
                return url.Substring(0, url.Length - tail.Length) + "/models";
            }
            return url.TrimEnd('/') + "/models";
        }

        private static string[] ParseModels(string json)
        {
            try
            {
                JObject root = JObject.Parse(json);
                JArray data = root["data"] as JArray;
                if (data == null)
                {
                    return null;
                }
                List<string> names = new List<string>();
                for (int i = 0; i < data.Count; i++)
                {
                    JObject item = data[i] as JObject;
                    if (item == null)
                    {
                        continue;
                    }
                    JToken id = item["id"];
                    if (id != null && !string.IsNullOrEmpty(id.ToString()))
                    {
                        names.Add(id.ToString());
                    }
                }
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 解析模型列表失败：" + exception.Message);
                return null;
            }
        }
    }
}
