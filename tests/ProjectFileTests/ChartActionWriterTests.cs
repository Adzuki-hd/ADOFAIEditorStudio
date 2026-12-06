using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ADOFAIEditorStudio.Tests
{
    /// <summary>
    /// `ChartActionWriter` 的端到端测试 —— 真的读文件、真的写文件。
    ///
    /// 这一层测的不是"拼得对不对"（那是 `ChartActionTextTests`），
    /// 而是**副作用稳不稳**：
    ///
    /// 1. 恒等排列 → 不写文件、不留备份（一个字节都不动）
    /// 2. 需要重排 → 写了、备份在、原文件内容正确
    /// 3. BOM 按原文保留
    /// 4. 格式不符（一条 event 跨多行）→ 拒绝，原文件不变
    ///
    /// 跑法：`dotnet run --project tests/ProjectFileTests -c Release`
    /// </summary>
    internal static class ChartActionWriterTests
    {
        internal static void Run()
        {
            WriterWritesToTempDirectory();
        }

        private static void WriterWritesToTempDirectory()
        {
            string directory = Path.Combine(Path.GetTempPath(),
                "AES_ActionWriter_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                TestIdentityDoesNotWrite(directory);
                TestReorderWritesAndBacksUp(directory);
                TestRejectsMalformed(directory);
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch
                {
                    // 清理失败不影响测试结论。
                }
            }
        }

        private const string SampleChart =
            "{\r\n"
            + "  \"settings\": {\"bpm\": 180},\r\n"
            + "  \"actions\": [\n"
            + "    {\"floor\":0,\"eventType\":\"MoveCamera\"},\n"
            + "    {\"floor\":0,\"eventType\":\"RecolorTrack\"},\n"
            + "    {\"floor\":1,\"eventType\":\"Twirl\"}\n"
            + "  ],\r\n"
            + "  \"decorations\": []\r\n"
            + "}";

        private static string WriteSample(string directory, string name, bool withBom)
        {
            string path = Path.Combine(directory, name);
            // 带 BOM 的写法：自己拼字节，别用带 BOM 的编码器（那个会加到流开头）。
            byte[] body = new UTF8Encoding(false).GetBytes(SampleChart);
            if (withBom)
            {
                byte[] withBomBytes = new byte[body.Length + 3];
                withBomBytes[0] = 0xEF;
                withBomBytes[1] = 0xBB;
                withBomBytes[2] = 0xBF;
                Array.Copy(body, 0, withBomBytes, 3, body.Length);
                body = withBomBytes;
            }
            File.WriteAllBytes(path, body);
            return path;
        }

        /// <summary>行号已经和文件顺序一致 —— 不许写、不许留备份。</summary>
        private static void TestIdentityDoesNotWrite(string directory)
        {
            string path = WriteSample(directory, "identity.adofai", false);
            string before = File.ReadAllText(path);

            // actions: 0(MoveCamera) 0(RecolorTrack) 1(Twirl)
            // 行号给成和文件序一致
            var rows = new Dictionary<int, int> { { 0, 5 }, { 1, 6 }, { 2, 7 } };
            ChartActionWriter.Result result = ChartActionWriter.WriteBack(path, rows, true);

            Program.Check(result.Success, "恒等排列也算成功");
            Program.Check(!result.Wrote, "恒等排列不写文件");
            Program.CheckEqual(3, result.EventCount, "恒等排列事件数正确");
            Program.CheckEqual("", result.BackupPath ?? "",
                "恒等排列不留备份");
            Program.Check(File.ReadAllText(path) == before, "恒等排列原文件一个字节没变");
        }

        /// <summary>同格内行号反了 —— 要写、要备份、内容要正确。</summary>
        private static void TestReorderWritesAndBacksUp(string directory)
        {
            string path = WriteSample(directory, "reorder.adofai", true);
            byte[] beforeBytes = File.ReadAllBytes(path);
            // **剥掉 BOM 再比。** `GetString` 不会吃掉 BOM，它是个 U+FEFF 字符，
            // 而写回时 BOM 是重新加到字节流开头的 —— 不剥的话两边差一个字符。
            string beforeText = new UTF8Encoding(false).GetString(beforeBytes).TrimStart('﻿');

            // floor 0 的两条：MoveCamera 给行号 9、RecolorTrack 给行号 2
            // ⇒ RecolorTrack 应排到前面
            var rows = new Dictionary<int, int> { { 0, 9 }, { 1, 2 }, { 2, 7 } };
            ChartActionWriter.Result result = ChartActionWriter.WriteBack(path, rows, true);

            Program.Check(result.Success, "重排写回成功");
            Program.Check(result.Wrote, "重排真的写了文件");
            Program.CheckEqual(1, result.AffectedFloors, "只有 1 个格顺序变了");
            Program.Check(result.BackupPath != null && File.Exists(result.BackupPath),
                "备份文件存在");
            if (result.BackupPath != null && File.Exists(result.BackupPath))
            {
                byte[] backupBytes = File.ReadAllBytes(result.BackupPath);
                Program.Check(backupBytes.Length == beforeBytes.Length,
                    "备份文件长度 = 写之前的原文件");
                bool identical = true;
                for (int i = 0; i < beforeBytes.Length; i++)
                {
                    if (backupBytes[i] != beforeBytes[i])
                    {
                        identical = false;
                        break;
                    }
                }
                Program.Check(identical, "备份文件逐字节 = 写之前的原文件");
            }

            string after = File.ReadAllText(path);
            Program.Check(after.Contains("\"eventType\":\"RecolorTrack\"},\n    {\"floor\":0,\"eventType\":\"MoveCamera\""),
                "写回后同格内按行号重排了");
            Program.Check(after.Contains("  ],\r\n  \"decorations\": []\r\n}"),
                "数组之后的 decorations 段原样保留");
            Program.CheckEqual(beforeText.Length, after.Length, "写回不改变总长度");
            Program.CheckEqual(1, CountLeadingBom(File.ReadAllBytes(path)), "BOM 保留");
        }

        private static int CountLeadingBom(byte[] bytes)
        {
            return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 1 : 0;
        }

        /// <summary>一条 event 跨多行 —— 必须拒绝，原文件一字节不动。</summary>
        private static void TestRejectsMalformed(string directory)
        {
            string path = Path.Combine(directory, "malformed.adofai");
            string text = "{\"actions\": [\n"
                + "    {\"floor\":0,\n     \"eventType\":\"A\"},\n"
                + "    {\"floor\":0,\"eventType\":\"B\"}\n"
                + "  ]}";
            File.WriteAllText(path, text, new UTF8Encoding(false));
            string before = File.ReadAllText(path);

            var rows = new Dictionary<int, int> { { 0, 9 }, { 1, 1 } };
            ChartActionWriter.Result result = ChartActionWriter.WriteBack(path, rows, true);

            Program.Check(!result.Success, "格式不符时返回失败");
            Program.Check(!result.Wrote, "格式不符时不写文件");
            Program.Check(File.ReadAllText(path) == before, "格式不符时原文件一字节不动");
            DirectoryInfo dir = new DirectoryInfo(directory);
            Program.CheckEqual(0, dir.GetFiles("malformed.adofai.bak-*").Length,
                "格式不符时不留备份");
        }
    }
}
