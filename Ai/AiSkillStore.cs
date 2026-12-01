using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ADOFAIEditorStudio.Ai
{
    /// <summary>
    /// 一套 skill（技能）：**一段给 AI 看的领域知识**，按需追加到系统提示词里。
    ///
    /// 为什么要有这个：AI 不懂 ADOFAI 的事件语义。「`MoveTrack` 的
    /// `duration` 是拍还是秒」「`relativeTo` 该填什么」它一律靠猜。
    /// 把这些写进 skill，它才有据可依。
    ///
    /// **两类来源**：
    ///
    /// 1. **内置**：编在程序里的几条，覆盖最常用的概念（事件语义、时间换算）。
    ///    写在 `BuiltinSkills` 里，不依赖磁盘。
    /// 2. **用户**：`Mods/ADOFAIEditorStudio/Skills/*.md`。用户可以把自己
    ///    喜欢的特效事件整理成一份 skill 喂进来 —— 这正是用户提的那个需求。
    ///
    /// 文件格式：Markdown。**第一行 `# 标题` 就是技能名**，全文就是内容。
    /// 不做 YAML frontmatter —— 那个解析器不值得为几十份文件写一遍。
    /// </summary>
    internal static class AiSkillStore
    {
        /// <summary>一个技能。</summary>
        internal sealed class Skill
        {
            internal string Name;
            internal string Body;
            /// <summary>true = 内置，false = 从磁盘读来。</summary>
            internal bool Builtin;
        }

        private const int MaxSkillChars = 6000;

        private static List<Skill> cached;

        /// <summary>
        /// 全部技能（内置在前、用户在后）。**读一次缓存住** ——
        /// 磁盘上的文件不会在会话中间变，重读只会拖慢每次提问。
        /// 需要刷新时调 <see cref="Reload"/>。
        /// </summary>
        internal static List<Skill> All
        {
            get
            {
                if (cached == null)
                {
                    cached = Load();
                }
                return cached;
            }
        }

        internal static void Reload()
        {
            cached = null;
        }

        private static List<Skill> Load()
        {
            List<Skill> list = new List<Skill>();
            list.AddRange(BuiltinSkills());

            string directory = SkillDirectory();
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return list;
            }

            try
            {
                string[] files = Directory.GetFiles(directory, "*.md", SearchOption.TopDirectoryOnly);
                for (int i = 0; i < files.Length; i++)
                {
                    Skill skill = ReadSkillFile(files[i]);
                    if (skill != null)
                    {
                        list.Add(skill);
                    }
                }
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 读技能目录失败：" + exception.Message);
            }
            return list;
        }

        /// <summary>技能目录：`<mod>/Skills/`。拿不到 mod 路径时返回 null。</summary>
        internal static string SkillDirectory()
        {
            var mod = Main.Mod;
            if (mod == null || string.IsNullOrEmpty(mod.Path))
            {
                return null;
            }
            return Path.Combine(mod.Path, "Skills");
        }

        private static Skill ReadSkillFile(string path)
        {
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }
                if (text.Length > MaxSkillChars)
                {
                    // 太长就不收 —— 单条技能吃满上下文是最坏的一种设计。
                    Main.Logger.Log("[Ai] 技能过长跳过：" + Path.GetFileName(path)
                        + "（" + text.Length + " 字符）");
                    return null;
                }

                string name = Path.GetFileNameWithoutExtension(path);
                // 第一行若是 `# 标题`，用它当名字。
                string firstLine = text.Split('\n')[0].Trim();
                if (firstLine.StartsWith("#"))
                {
                    name = firstLine.TrimStart('#', ' ');
                }

                return new Skill
                {
                    Name = name,
                    Body = text.Trim(),
                    Builtin = false
                };
            }
            catch (Exception exception)
            {
                Main.Logger.Log("[Ai] 读技能失败 " + Path.GetFileName(path)
                    + "：" + exception.Message);
                return null;
            }
        }

        /// <summary>
        /// 拼成一段可直接塞进系统提示词的文字。
        ///
        /// `maxChars` 是硬上限：技能多了之后不能无限堆，超出就截断并注明。
        /// </summary>
        internal static string BuildPromptBlock(int maxChars)
        {
            List<Skill> all = All;
            if (all.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine();
            builder.AppendLine("## 技能库");
            builder.AppendLine("下面是与本工具相关的领域知识。回答问题时以此为准，不要自行编造参数名。");
            builder.AppendLine();

            int used = builder.Length;
            for (int i = 0; i < all.Count; i++)
            {
                Skill skill = all[i];
                string block = "### " + skill.Name + "\n" + skill.Body + "\n\n";
                if (used + block.Length > maxChars)
                {
                    builder.AppendLine("（技能库已截断，还有 " + (all.Count - i) + " 条未载入）");
                    break;
                }
                builder.Append(block);
                used += block.Length;
            }
            return builder.ToString();
        }

        /// <summary>
        /// 内置技能。**只写 AI 真会搞错的东西** —— 常识（比如「BPM 是什么」）
        /// 不占篇幅，把这些字留给真正值钱的坑。
        /// </summary>
        private static List<Skill> BuiltinSkills()
        {
            List<Skill> list = new List<Skill>();

            list.Add(new Skill
            {
                Name = "ADOFAI 时间与格的基本概念",
                Builtin = true,
                Body =
@"- **格（floor / tile）** 是谱面的最小单位，每一格的一颗星。BPM 决定一格的时长：
  一拍时长 = 60 / BPM 秒；基本一格的时长 = 该值（受 `speed`、`pitch` 影响）。
- **时间两套基准**：谱面时间 `entryTime`（按 BPM 走）与真实播放时间。
  BPM 不等于 100 时两者会分叉，是很多「预览和原版对不上」问题的根源。
- **格号 `floor`** 是整数序号；事件挂在哪一格就用它。
- 事件的 `duration` 字段单位是**拍数**，不是秒。"
            });

            list.Add(new Skill
            {
                Name = "常用事件类型",
                Builtin = true,
                Body =
@"- `MoveTrack`：整条轨道平移。`duration`（拍）、`positionOffset`、`ease`。
- `MoveDecorations`：只移动装饰物。`tag` 锁定目标装饰物的标签。
- `ColorTrack`：改轨道颜色，`color` 是 hex 或 `[r,g,b,a]`。
- `AnimateTrack`：通用动画，能改 `opacity` / `scale` / `rotation` 等成组属性。
- `SetSpeed`：改格速。`speed` 是倍数，不是 BPM。
- `Twirl`：旋转视角。`times` 是圈数（可小数）。
- `SetFilter`：整屏滤镜，`filter` 是类名（如 `Grayscale`、`Sepia`）。
- `ScreenScroll` / `ScreenTile`：屏幕滚动与平铺，只影响渲染平面，不改格位置。
- `Flash`：闪屏，`duration`、`plane`、`startColor`、`endColor`。"
            });

            list.Add(new Skill
            {
                Name = "本工具（AES）的约定",
                Builtin = true,
                Body =
@"- 参数栏是**唯一写入入口**：改任何事件参数都走同一条路，AI 提出的改动也走那里。
- 只读模式下所有写入会被挡掉 —— 如果 AI 提议改动而没生效，先确认模式。
- 批量选中时，一次改值会落到这一批全部事件上。
- 撤销是操作级的，一次批量改动 = 一个可撤销动作。"
            });

            return list;
        }
    }
}
