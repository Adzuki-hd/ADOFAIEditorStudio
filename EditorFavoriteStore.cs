using System;
using System.Collections.Generic;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 收藏的三种来源。
    ///
    /// 以前是 `bool filterKind`（true = 滤镜、false = 缓速），加第三份媒体收藏时
    /// 一位就装不下了 —— 加枚举，别再加第二个 bool。
    /// </summary>
    internal enum EditorFavoriteKind
    {
        /// <summary>参数栏「缓速」下拉里的缓速名。</summary>
        Eases = 0,

        /// <summary>参数栏「高级滤镜」下拉里的滤镜名。</summary>
        Filters = 1,

        /// <summary>
        /// 媒体页里的图片。**键是绝对路径**，不是相对路径 ——
        /// 媒体是"这张谱面目录里的文件"，相对路径在两张谱之间会撞车，
        /// 而收藏是全局偏好（存 `Main.Settings`，不写谱面）。
        /// </summary>
        Media = 2
    }

    /// <summary>
    /// 参数栏下拉的收藏列表。缓速、高级滤镜、媒体各一份。
    ///
    /// **这里唯一知道「收藏是怎么存的」** —— 存储格式（换行分隔的字符串）
    /// 只出现在这个文件里，将来换成 JSON 或者按谱面分开存，只改这一处。
    ///
    /// 存进 `Main.Settings` 而不是写谱面：收藏是使用者的个人偏好，
    /// 跟具体哪一张谱面无关，也不该被撤回 / 联机同步。
    /// </summary>
    internal static class EditorFavoriteStore
    {
        /// <summary>
        /// 分隔符用换行。滤镜类名和缓速名都不含换行，但都可能含逗号
        /// （`Gameplay.AdvancedFilter` 这类里加参数的情况），所以不能沿用
        /// 联机那几项用逗号的习惯。
        /// </summary>
        private static readonly char[] Separators = new[] { '\n' };

        /// <summary>读一份收藏。</summary>
        public static string[] Get(EditorFavoriteKind kind)
        {
            string raw = ReadRaw(kind);
            if (string.IsNullOrEmpty(raw))
            {
                return new string[0];
            }

            return raw.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        }

        public static bool Contains(EditorFavoriteKind kind, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            string[] all = Get(kind);
            for (int i = 0; i < all.Length; i++)
            {
                if (string.Equals(all[i], value, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 收藏 / 取消收藏。切完立刻写盘 —— 不写的话关游戏就丢了，
        /// 而这个 mod 通常是被 `taskkill` 硬杀的，没有优雅退出的机会。
        /// </summary>
        public static void Toggle(EditorFavoriteKind kind, string value)
        {
            if (string.IsNullOrEmpty(value) || Main.Settings == null)
            {
                return;
            }

            List<string> all = new List<string>(Get(kind));
            int found = -1;
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i], value, StringComparison.Ordinal))
                {
                    found = i;
                    break;
                }
            }

            if (found >= 0)
            {
                all.RemoveAt(found);
            }
            else
            {
                all.Add(value);
            }

            WriteRaw(kind, string.Join("\n", all.ToArray()));
            Main.SaveSettings();
        }

        private static string ReadRaw(EditorFavoriteKind kind)
        {
            if (Main.Settings == null)
            {
                return string.Empty;
            }

            switch (kind)
            {
                case EditorFavoriteKind.Filters:
                    return Main.Settings.FavoriteFilters;
                case EditorFavoriteKind.Media:
                    return Main.Settings.FavoriteMedia;
                default:
                    return Main.Settings.FavoriteEases;
            }
        }

        private static void WriteRaw(EditorFavoriteKind kind, string raw)
        {
            if (Main.Settings == null)
            {
                return;
            }

            switch (kind)
            {
                case EditorFavoriteKind.Filters:
                    Main.Settings.FavoriteFilters = raw;
                    break;
                case EditorFavoriteKind.Media:
                    Main.Settings.FavoriteMedia = raw;
                    break;
                default:
                    Main.Settings.FavoriteEases = raw;
                    break;
            }
        }
    }
}
