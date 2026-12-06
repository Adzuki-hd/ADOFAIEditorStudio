using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 把「同格内按行号排」写回 `.adofai` —— 落盘的唯一入口。
    ///
    /// ## 为什么要单独一层
    ///
    /// `ChartActionText` 只管拼字符串（纯函数、有单测）。这一层管**危险的副作用**：
    /// 备份原文件、写临时文件、原子替换、失败回滚。把它和纯函数分开，
    /// 是为了让「拼得对不对」能被测试钉住，「写得稳不稳」能被审阅。
    ///
    /// ## 硬约束
    ///
    /// - **绝不 JSON 往返** —— 只搬 `actions` 数组里的事件行，见 `ChartActionText`。
    /// - **先备份再写**。备份是完整副本，不是 diff。
    /// - **失败保持原文件不变**：先写 `.tmp`，成功才替换；替换失败时删 `.tmp`。
    /// - **BOM / 换行原样保留**：读出什么就写回什么，不做规范化。
    ///
    /// ## 什么时候不该写
    ///
    /// 纯函数算出的是「恒等排列」（同格内已经按行号排好）时**不写** ——
    /// 一个字节都不动，也不留备份垃圾。绝大多数谱面第一次打开就是这种情况
    /// （游戏存盘用 `OrderBy(floor)` 稳定排序，同格顺序通常和初次装箱一致）。
    /// </summary>
    internal static class ChartActionWriter
    {
        /// <summary>写回结果，给调用方拼日志 / 弹提示用。</summary>
        internal struct Result
        {
            /// <summary>成功了吗。</summary>
            internal bool Success;

            /// <summary>没写的原因，或失败的异常信息。成功时为空。</summary>
            internal string Error;

            /// <summary>真的改了文件吗（恒等排列时为 false，但仍算成功）。</summary>
            internal bool Wrote;

            /// <summary>参与重排的事件总数。</summary>
            internal int EventCount;

            /// <summary>同格内顺序真的变了的格数。</summary>
            internal int AffectedFloors;

            /// <summary>备份文件的完整路径（没写时为空）。</summary>
            internal string BackupPath;

            /// <summary>
            /// 这次写回用的排列：`Permutation[i]` = 新第 `i` 位放原来的第几号。
            ///
            /// **调用方必须拿它去同步内存里的 `levelData.levelEvents`。**
            /// 只改文件不同步内存的话，游戏下一次存盘（`LevelData.Encode`
            /// 拿内存序列化）会把刚写好的顺序覆盖回去 —— 用户看到的就是
            /// 「写回成功了，退出再进又变回去」。
            ///
            /// 没写（恒等排列 / 失败）时为空。
            /// </summary>
            internal int[] Permutation;
        }

        /// <summary>
        /// 按给定的「下标 → 行号」关系重排 `actions` 并写回。
        ///
        /// `rowByIndex`：`actions` 数组下标 → 该事件在时间轴上排第几行。
        /// 缺项（下标不在字典里）表示这个事件没有对应的时间轴块 ——
        /// 那种事件**保持原位置**，不参与重排（它的行号当成它当前所在位置的信次）。
        /// </summary>
        internal static Result WriteBack(string chartPath, IDictionary<int, int> rowByIndex,
            bool makeBackup = true)
        {
            var result = new Result { Success = false };
            if (string.IsNullOrEmpty(chartPath))
            {
                result.Error = "谱面路径为空";
                return result;
            }
            if (!File.Exists(chartPath))
            {
                result.Error = "谱面文件不存在：" + chartPath;
                return result;
            }

            string original;
            bool hasBom;
            try
            {
                // **按字节读、手动解码**：`ReadAllText` 会吃掉 BOM，
                // 而后面的 `WriteAllText` 又要靠它决定写不写 BOM —— 得先记下来。
                byte[] raw = File.ReadAllBytes(chartPath);
                hasBom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                original = new UTF8Encoding(false).GetString(
                    raw, hasBom ? 3 : 0, raw.Length - (hasBom ? 3 : 0));
            }
            catch (Exception exception)
            {
                result.Error = "读谱面失败：" + exception.Message;
                return result;
            }

            ChartActionText.Layout layout;
            if (!ChartActionText.TryLocate(original, out layout))
            {
                result.Error = "谱面格式不符合可搬行的假设（actions 不是每行一条），已放弃写回";
                return result;
            }
            result.EventCount = layout.Count;
            if (layout.Count == 0)
            {
                result.Success = true;
                result.Wrote = false;
                return result;
            }

            // 把「下标 → 行号」摊成 TimelineActionOrder 要的形状。
            var entries = new List<TimelineActionOrder.Entry>(layout.Count);
            for (int i = 0; i < layout.Count; i++)
            {
                int row;
                if (!rowByIndex.TryGetValue(i, out row))
                {
                    // 没有对应块的事件：拿它当前所在的位置当作行号，
                    // 这样它不会因为别人重排而被挤走。
                    row = i;
                }
                entries.Add(new TimelineActionOrder.Entry
                {
                    Index = i,
                    Floor = layout.Floors[i],
                    Row = row,
                });
            }

            result.AffectedFloors = TimelineActionOrder.CountAffectedFloors(entries);
            if (result.AffectedFloors == 0)
            {
                // 同格内已经是行号序 —— 一个字节都不用动。
                result.Success = true;
                result.Wrote = false;
                return result;
            }

            int[] perm = TimelineActionOrder.ComputePermutation(entries);
            string updated = ChartActionText.ApplyPermutation(original, layout, perm);

            // **先备份再写。** 备份必须是完整副本 —— 用户拿它就能还原。
            if (makeBackup)
            {
                try
                {
                    result.BackupPath = chartPath + ".bak-" + TimestampSuffix();
                    File.Copy(chartPath, result.BackupPath, false);
                }
                catch (Exception exception)
                {
                    result.Error = "备份失败，已放弃写回：" + exception.Message;
                    return result;
                }
            }

            // **先写临时文件，成功才替换。** 中途失败时原文件一个字节都没动。
            string tempPath = chartPath + ".tmp-write";
            try
            {
                // BOM 按原文有没有决定写不写 —— 不规范化，原样保留。
                File.WriteAllText(tempPath, updated, new UTF8Encoding(hasBom));
                File.Replace(tempPath, chartPath, null);
            }
            catch (Exception exception)
            {
                result.Error = "写谱面失败：" + exception.Message;
                TryDelete(tempPath);
                // 备份留在磁盘上，别删 —— 用户至少还有一份能对照。
                return result;
            }

            result.Success = true;
            result.Wrote = true;
            // 把排列交出去 —— 调用方要用**同一个**排列同步内存，否则两边会分叉。
            result.Permutation = perm;
            // **日志由调用方打。** 这一层不碰 `Main.Logger` —— 那样它就能进
            // `tests/ProjectFileTests` 做端到端测试（真的读文件、真的写文件）。
            return result;
        }

        /// <summary>备份文件名的时间戳：`20261206-213045`。用本地时间，方便用户找。</summary>
        private static string TimestampSuffix()
        {
            DateTime now = DateTime.Now;
            return now.ToString("yyyyMMdd-HHmmss");
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // 删不掉就算了，别让清理失败盖掉真正的错误。
            }
        }
    }
}
