using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// Windows 原生的选图窗口。
    ///
    /// 游戏里只有 Unity 的 net48 运行时，不能为了一个按钮去引 WinForms；
    /// 所以直接调 comdlg32 的 Unicode 版 GetOpenFileNameW。窗口以当前前台窗口
    /// 为 owner，关掉后不会改变游戏进程的当前目录（OFN_NOCHANGEDIR）。
    /// </summary>
    internal static class NativeImagePicker
    {
        private const int OfnPathMustExist = 0x00000800;
        private const int OfnFileMustExist = 0x00001000;
        private const int OfnHideReadOnly = 0x00000004;
        private const int OfnNoChangeDir = 0x00000008;
        private const int OfnExplorer = 0x00080000;

        // 字段顺序与 winbase.h 的 OPENFILENAMEW 对齐；指针全用 IntPtr，避免字符串被封送器挪走。
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public IntPtr lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public IntPtr lpstrInitialDir;
            public IntPtr lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public IntPtr lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public IntPtr lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("comdlg32.dll")]
        private static extern int CommDlgExtendedError();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        /// <summary>
        /// 弹出选图窗口。<paramref name="picked"/> 为用户确认后的绝对路径；
        /// 返回 false 且 error 为空表示用户取消，error 非空表示对话框本身出错。
        /// </summary>
        internal static bool TryPickImage(string currentImagePath, out string picked, out string error)
        {
            picked = null;
            error = null;
            IntPtr fileBuffer = IntPtr.Zero;
            IntPtr filterPtr = IntPtr.Zero;
            IntPtr titlePtr = IntPtr.Zero;
            IntPtr extPtr = IntPtr.Zero;
            IntPtr dirPtr = IntPtr.Zero;
            try
            {
                const int maxChars = 4096;
                fileBuffer = Marshal.AllocHGlobal(maxChars * 2);
                // 先清空首字符，选定后系统把完整路径写进这块 Unicode 缓冲区。
                for (int i = 0; i < maxChars; i++)
                {
                    Marshal.WriteInt16(fileBuffer, i * 2, 0);
                }

                // 过滤器每段都以 NUL 结尾，整张表以额外一个 NUL 收尾。
                filterPtr = Marshal.StringToHGlobalUni(
                    "图片文件 (*.png;*.jpg;*.jpeg)\0*.png;*.jpg;*.jpeg\0所有文件 (*.*)\0*.*\0");
                titlePtr = Marshal.StringToHGlobalUni("选择悬浮球图片");
                extPtr = Marshal.StringToHGlobalUni("png");

                string initialDir = null;
                if (!string.IsNullOrEmpty(currentImagePath))
                {
                    try
                    {
                        if (File.Exists(currentImagePath))
                        {
                            initialDir = Path.GetDirectoryName(currentImagePath);
                        }
                        else if (Directory.Exists(currentImagePath))
                        {
                            initialDir = currentImagePath;
                        }
                    }
                    catch (Exception)
                    {
                        initialDir = null;
                    }
                }
                if (string.IsNullOrEmpty(initialDir))
                {
                    initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                }
                if (!string.IsNullOrEmpty(initialDir))
                {
                    dirPtr = Marshal.StringToHGlobalUni(initialDir);
                }

                OpenFileName dialog = new OpenFileName();
                dialog.lStructSize = Marshal.SizeOf(typeof(OpenFileName));
                dialog.hwndOwner = GetForegroundWindow();
                dialog.lpstrFilter = filterPtr;
                dialog.nFilterIndex = 1;
                dialog.lpstrFile = fileBuffer;
                dialog.nMaxFile = maxChars;
                dialog.lpstrInitialDir = dirPtr;
                dialog.lpstrTitle = titlePtr;
                dialog.Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir | OfnHideReadOnly;
                dialog.lpstrDefExt = extPtr;

                if (!GetOpenFileNameW(ref dialog))
                {
                    int code = CommDlgExtendedError();
                    if (code != 0)
                    {
                        error = "文件选择窗口出错（0x" + code.ToString("X") + "）";
                    }
                    return false;
                }

                string result = Marshal.PtrToStringUni(fileBuffer);
                if (string.IsNullOrEmpty(result))
                {
                    error = "没有取得所选图片的路径";
                    return false;
                }
                picked = result;
                return true;
            }
            catch (Exception exception)
            {
                error = "打开文件选择窗口失败：" + exception.Message;
                return false;
            }
            finally
            {
                if (fileBuffer != IntPtr.Zero) Marshal.FreeHGlobal(fileBuffer);
                if (filterPtr != IntPtr.Zero) Marshal.FreeHGlobal(filterPtr);
                if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
                if (extPtr != IntPtr.Zero) Marshal.FreeHGlobal(extPtr);
                if (dirPtr != IntPtr.Zero) Marshal.FreeHGlobal(dirPtr);
            }
        }
    }
}
