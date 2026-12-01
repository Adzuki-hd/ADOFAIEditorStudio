using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// 对话存档。**跟谱面走** —— 一张谱一组对话，换谱就换一组。
    ///
    /// 存哪：`Mods/ADOFAIEditorStudio/AiChats/&lt;谱面标识&gt;/*.json`。
    /// 放 mod 目录而不是谱面目录：谱面目录是玩家的东西，只读打开
    /// 一张谱也不该往里写文件（这条约定在别处已经踩过）。
    ///
    /// **谱面标识用 `pathData` 的哈希**，不用文件路径 —— 路径换台机器就变，
    /// 而 `pathData` 本身就是谱面的内容标识（游戏用它判断"这是哪张谱"）。
    /// 没有 `pathData` 时（新建还没存的谱）用 `_unsaved`。
    /// </summary>
    internal static class AiChatStore
    {
        /// <summary>一条消息。和 <see cref="AiClient.Message"/> 同构，但这里是可序列化的。</summary>
        internal sealed class Entry
        {
            public string Role;
            public string Content;
        }

        /// <summary>一个对话。</summary>
        internal sealed class Chat
        {
            public string Id;
            public string Title;
            public bool Archived;
            public string CreatedAt;
            public List<Entry> Messages = new List<Entry>();
        }

        /// <summary>存档根目录。拿不到 mod 路径返回 null。</summary>
        internal static string RootDirectory()
        {
            var mod = Main.Mod;
            if (mod == null || string.IsNullOrEmpty(mod.Path))
            {
                return null;
            }
            return Path.Combine(mod.Path, "AiChats");
        }

        /// <summary>
        /// 当前谱面的存档目录。**读不到谱面时返回 null**，
        /// 调用方据此关掉「新建 / 归档」（存不了就别让人点）。
        /// </summary>
        internal static string ChartDirectory()
        {
            string root = RootDirectory();
            if (root == null)
            {
                return null;
            }
            return Path.Combine(root, ChartKey());
        }

        private static string ChartKey()
        {
            try
            {
                scnEditor editor = scnEditor.instance;
                ADOFAI.LevelData data = editor == null ? null : editor.levelData;
                string pathData = data == null ? null : data.pathData;
                if (string.IsNullOrEmpty(pathData))
                {
                    return "_unsaved";
                }
                // FNV-1a：只要一个稳定的短标识，不要求抗碰撞强度。
                uint hash = 2166136261u;
                for (int i = 0; i < pathData.Length; i++)
                {
                    hash ^= pathData[i];
                    hash *= 16777619u;
                }
                return "chart-" + hash.ToString("x8");
            }
            catch (Exception)
            {
                return "_unsaved";
            }
        }

        /// <summary>
        /// 列出当前谱面的全部对话。读不出来返回空列表（**不返回 null**，
        /// 调用方少判一次空）。
        /// </summary>
        internal static List<Chat> List()
        {
            List<Chat> chats = new List<Chat>();
            string directory = ChartDirectory();
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return chats;
            }

            try
            {
                string[] files = Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly);
                for (int i = 0; i < files.Length; i++)
                {
                    Chat chat = Load(files[i]);
                    if (chat != null)
                    {
                        chats.Add(chat);
                    }
                }
                // 新的排前面。
                chats.Sort(delegate (Chat a, Chat b)
                {
                    return string.CompareOrdinal(b.CreatedAt, a.CreatedAt);
                });
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 列对话失败：" + exception.Message);
            }
            return chats;
        }

        internal static Chat Load(string path)
        {
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                JObject root = JObject.Parse(text);
                Chat chat = new Chat();
                chat.Id = root.Value<string>("id");
                chat.Title = root.Value<string>("title");
                chat.Archived = root.Value<bool>("archived");
                chat.CreatedAt = root.Value<string>("createdAt");

                JArray messages = root["messages"] as JArray;
                if (messages != null)
                {
                    for (int i = 0; i < messages.Count; i++)
                    {
                        JObject item = messages[i] as JObject;
                        if (item == null)
                        {
                            continue;
                        }
                        chat.Messages.Add(new Entry
                        {
                            Role = item.Value<string>("role"),
                            Content = item.Value<string>("content")
                        });
                    }
                }
                return chat;
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 读对话失败 " + Path.GetFileName(path)
                    + "：" + exception.Message);
                return null;
            }
        }

        /// <summary>写回一个对话。目录不存在时建出来。</summary>
        internal static bool Save(Chat chat)
        {
            if (chat == null || string.IsNullOrEmpty(chat.Id))
            {
                return false;
            }
            string directory = ChartDirectory();
            if (string.IsNullOrEmpty(directory))
            {
                return false;
            }

            try
            {
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                JObject root = new JObject();
                root["id"] = chat.Id;
                root["title"] = chat.Title;
                root["archived"] = chat.Archived;
                root["createdAt"] = chat.CreatedAt;

                JArray messages = new JArray();
                for (int i = 0; i < chat.Messages.Count; i++)
                {
                    JObject item = new JObject();
                    item["role"] = chat.Messages[i].Role;
                    item["content"] = chat.Messages[i].Content;
                    messages.Add(item);
                }
                root["messages"] = messages;

                string path = Path.Combine(directory, chat.Id + ".json");
                File.WriteAllText(path, root.ToString(Formatting.Indented), Encoding.UTF8);
                return true;
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 存对话失败：" + exception.Message);
                return false;
            }
        }

        internal static Chat Create()
        {
            Chat chat = new Chat();
            // id 用时间戳：同一毫秒连点两次也不会撞（加个随机后缀）。
            chat.Id = DateTime.Now.ToString("yyyyMMdd-HHmmss")
                + "-" + UnityEngine.Random.Range(0, 999).ToString("000");
            chat.Title = "新对话";
            chat.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            return chat;
        }

        /// <summary>
        /// **压缩上下文**：把前面的消息合并成一段摘要，只留最近几条。
        ///
        /// 不是真的让 AI 去总结 —— 那要再花一次请求，而且摘要质量不可控。
        /// 这里做的是**结构性压缩**：把较早的对话按固定模板并成一条
        /// 「之前聊过什么」，保留最近 N 轮原文。省 token 且不丢最近的上下文。
        /// </summary>
        internal static void Compress(Chat chat, int keepRecent)
        {
            if (chat == null || chat.Messages.Count <= keepRecent)
            {
                return;
            }

            int fold = chat.Messages.Count - keepRecent;
            StringBuilder summary = new StringBuilder();
            summary.Append("（以下是较早的对话，已压缩）\n");
            for (int i = 0; i < fold; i++)
            {
                Entry entry = chat.Messages[i];
                string who = entry.Role == "user" ? "用户" : "AI";
                string body = entry.Content ?? string.Empty;
                // 每条只留头 80 字，够认出"聊过什么"就行。
                if (body.Length > 80)
                {
                    body = body.Substring(0, 80) + "…";
                }
                body = body.Replace("\n", " ");
                summary.Append("- ").Append(who).Append("：").Append(body).Append("\n");
            }

            List<Entry> rebuilt = new List<Entry>();
            rebuilt.Add(new Entry { Role = "assistant", Content = summary.ToString() });
            for (int i = fold; i < chat.Messages.Count; i++)
            {
                rebuilt.Add(chat.Messages[i]);
            }
            chat.Messages.Clear();
            chat.Messages.AddRange(rebuilt);
        }
    }
}
