using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 读 Windows 剪贴板里的图片，以及把位图编码成 PNG。
    ///
    /// ## 为什么是 P/Invoke 而不是 `System.Windows.Forms.Clipboard`
    ///
    /// 玩家的游戏运行时（`Data\Managed`）里**没有** `System.Windows.Forms.dll`，
    /// 只有 `System.Drawing.dll` —— 而 `Clipboard` 那个类型住在 WinForms 里。
    /// 走反射去调它，运行时找不到程序集就静默失败，表现为"这个功能偶尔不灵"。
    ///
    /// 所以直接问系统要数据：`CF_HDROP`（文件列表）和 `CF_DIB`（位图），
    /// 两个都是 Win32 的标准剪贴板格式，只依赖 `user32` / `kernel32`。
    ///
    /// ## 为什么自己写 PNG 编码
    ///
    /// 同一条理由：Unity 的 `ImageConversion.EncodeToPNG` 住在 `ImageConversion`
    /// 模块里，那个模块在打包裁剪过的运行时里不一定在（项目里连
    /// `Texture2D.LoadImage` 都刻意不用，就是这个原因）。自己写一个 PNG 编码器
    /// 只依赖 `System.IO.Compression.DeflateStream`（BCL 的一部分）。
    /// </summary>
    internal static class EditorClipboardImage
    {
        // ── 剪贴板格式 ────────────────────────────────────────────────
        private const uint CfBitmap = 2;
        private const uint CfDib = 8;
        private const uint CfHdrop = 15;
        private const uint CfDibV5 = 17;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr newOwner);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint format);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr memory);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr memory);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalSize(IntPtr memory);

        // ── CF_BITMAP 兜底 ────────────────────────────────────────────
        //
        // 有些程序只往剪贴板放 `CF_BITMAP`（GDI 位图句柄），不放 `CF_DIB`。
        // 那就得自己把它转成 DIB 再读像素。

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", EntryPoint = "GetObjectA")]
        private static extern int GetObject(IntPtr handle, int size, byte[] buffer);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines,
            byte[] bits, ref BITMAPINFO info, uint usage);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CopyImage(IntPtr image, int type, int x, int y, int flags);

        /// <summary>
        /// BITMAP 结构（Win32 的 `tagBITMAP`）的字段偏移。
        ///
        /// 用字节缓冲而不是 C# 结构体：`GetObject` 对 DIB 要求缓冲区至少
        /// `sizeof(BITMAP) + sizeof(BITMAPINFOHEADER)`，少一个字节就**返回 0**
        /// （"读不出剪贴板位图的信息"就是这么来的）。用 `byte[]` 就能放心给足。
        /// </summary>
        private const int BitmapTypeOffset = 0;
        private const int BitmapWidthOffset = 4;
        private const int BitmapHeightOffset = 8;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        /// <summary>剪贴板里现在装的是什么。</summary>
        internal enum ClipboardKind
        {
            /// <summary>没有图片。</summary>
            None = 0,
            /// <summary>文件列表（可能含图片文件，也可能全是别的文件）。</summary>
            Files = 1,
            /// <summary>位图（图片内容）。</summary>
            Bitmap = 2
        }

        /// <summary>
        /// 剪贴板里有没有图片。
        ///
        /// **只看格式在不在，不取数据** —— 这个每 0.5 秒轮一次，
        /// 取数据会真的把位图拷出来（几百 KB 到几 MB），没必要。
        /// </summary>
        internal static ClipboardKind Detect()
        {
            try
            {
                if (IsClipboardFormatAvailable(CfHdrop))
                {
                    // 文件列表：要确认里面**真的有图片**（只读路径，不拷数据）。
                    // 复制的是 .txt 之类时不该提示"可粘贴"。
                    string[] images;
                    return TryGetImageFiles(out images)
                        ? ClipboardKind.Files
                        : ClipboardKind.None;
                }
                if (IsClipboardFormatAvailable(CfDib) || IsClipboardFormatAvailable(CfDibV5)
                    || IsClipboardFormatAvailable(CfBitmap))
                {
                    return ClipboardKind.Bitmap;
                }
                return ClipboardKind.None;
            }
            catch (Exception)
            {
                // 别的程序正占着剪贴板时会抛 —— 那就是"这会儿读不到"。
                return ClipboardKind.None;
            }
        }

        /// <summary>
        /// 剪贴板里的文件列表（CF_HDROP）。
        ///
        /// 只返回**图片**文件 —— 剪贴板里也可能是一堆 .txt，粘进媒体库没有意义。
        /// </summary>
        internal static bool TryGetImageFiles(out string[] files)
        {
            files = new string[0];
            List<string> images = new List<string>();
            try
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    return false;
                }
                try
                {
                    IntPtr handle = GetClipboardData(CfHdrop);
                    if (handle == IntPtr.Zero)
                    {
                        return false;
                    }
                    IntPtr pointer = GlobalLock(handle);
                    if (pointer == IntPtr.Zero)
                    {
                        return false;
                    }
                    try
                    {
                        // DROPFILES 的布局：
                        //   0  DWORD pFiles   —— 文件列表相对本结构起点的字节偏移
                        //   4  POINT pt       —— 8 字节
                        //  12  BOOL  fNC      —— 4 字节
                        //  16  BOOL  fWide    —— 4 字节（1 = 文件名是宽字符）
                        // **fWide 在 16，不在 14** —— 读错的话会把宽字符文件名
                        // 当 ANSI 读，全是乱码，于是"复制了一个 png"永远检测不到。
                        uint offset = (uint)Marshal.ReadInt32(pointer, 0);
                        bool wide = Marshal.ReadInt32(pointer, 16) != 0;
                        int unit = wide ? 2 : 1;
                        IntPtr start = IntPtr.Add(pointer, (int)offset);
                        while (true)
                        {
                            string path = ReadZeroTerminated(start, unit);
                            if (string.IsNullOrEmpty(path))
                            {
                                break;
                            }
                            if (IsImagePath(path))
                            {
                                images.Add(path);
                            }
                            start = IntPtr.Add(start, path.Length * unit + unit);
                        }
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch (Exception)
            {
                return false;
            }

            if (images.Count == 0)
            {
                return false;
            }
            files = images.ToArray();
            return true;
        }

        /// <summary>这个扩展名算图片吗（和媒体库扫目录用的那套保持一致，再放宽一点）。</summary>
        internal static bool IsImagePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string extension = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
            return extension == ".png" || extension == ".jpg" || extension == ".jpeg"
                || extension == ".gif" || extension == ".bmp";
        }

        /// <summary>
        /// 剪贴板里的图片是多大 / 几个文件 —— 给状态栏那行提示用。
        ///
        /// **只读文件列表和 DIB 头**，不拷像素：提示每 0.5 秒刷一次，
        /// 一次几百 KB 的拷贝纯属浪费。
        /// </summary>
        internal static string Describe()
        {
            ClipboardKind kind = Detect();
            if (kind == ClipboardKind.Files)
            {
                string[] files;
                if (TryGetImageFiles(out files) && files.Length > 0)
                {
                    return files.Length + " 个图片文件";
                }
                return "图片文件";
            }
            if (kind == ClipboardKind.Bitmap)
            {
                int width;
                int height;
                if (TryGetBitmapSize(out width, out height))
                {
                    return width + "×" + height + " 图片";
                }
                return "图片";
            }
            return string.Empty;
        }

        /// <summary>
        /// 只读 DIB 头拿尺寸，不拷像素。
        /// </summary>
        internal static bool TryGetBitmapSize(out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    return false;
                }
                try
                {
                    IntPtr handle = GetClipboardData(CfDib);
                    if (handle == IntPtr.Zero)
                    {
                        handle = GetClipboardData(CfDibV5);
                    }
                    if (handle == IntPtr.Zero)
                    {
                        return false;
                    }
                    IntPtr pointer = GlobalLock(handle);
                    if (pointer == IntPtr.Zero)
                    {
                        return false;
                    }
                    try
                    {
                        width = Marshal.ReadInt32(pointer, 4);
                        int rawHeight = Marshal.ReadInt32(pointer, 8);
                        height = rawHeight < 0 ? -rawHeight : rawHeight;
                        return width > 0 && height > 0;
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 剪贴板内容的版本号。**变了就是有人重新复制过东西。**
        ///
        /// 用来做"新的压旧的"：作者在时间轴上复制了事件之后，又去浏览器里
        /// 复制了一张图，那系统剪贴板里的图才是最新的那一份 —— 这时把事件
        /// 那份清掉，Ctrl+V 粘的才是他刚复制的东西。
        /// </summary>
        internal static uint SequenceNumber
        {
            get
            {
                try
                {
                    return GetClipboardSequenceNumber();
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        /// <summary>
        /// 剪贴板里的位图 → RGBA 像素。
        ///
        /// 走 `CF_DIB`（一块 DIB：位图信息头 + 调色板 + 像素）。
        /// 只支持两种最常见的情况：**24 位 BGR** 和 **32 位 BGRA**，
        /// 且都是未压缩的 `BI_RGB`。别的（带调色板的 8 位、`RLE` 压缩、
        /// `BI_BITFIELDS` 特殊掩码）一律报"不支持"，不猜。
        /// </summary>
        internal static bool TryGetBitmap(out byte[] rgba, out int width, out int height,
            out string error)
        {
            rgba = null;
            width = 0;
            height = 0;
            error = null;

            // **重试几次。**
            //
            // 浏览器放进来的 DIB 常常是"延迟渲染"的：数据要等拥有者进程
            // 现场渲染。第一次 `GetClipboardData` 正好撞在它忙的时候就会返回 0，
            // 过几十毫秒再问通常就拿到了。粘贴是一次性动作，等一下没成本。
            const int attempts = 3;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                if (attempt > 0)
                {
                    System.Threading.Thread.Sleep(45);
                }
                if (TryGetBitmapOnce(out rgba, out width, out height, out error))
                {
                    return true;
                }
                // 剪贴板被占着 → 读别的格式也没意义，直接放弃。
                if (error != null && error.Contains("占着"))
                {
                    return false;
                }
            }
            if (string.IsNullOrEmpty(error))
            {
                error = "读不出剪贴板里的图片";
            }
            return false;
        }

        private static bool TryGetBitmapOnce(out byte[] rgba, out int width, out int height,
            out string error)
        {
            rgba = null;
            width = 0;
            height = 0;
            error = null;
            try
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    error = "剪贴板被别的程序占着";
                    return false;
                }
                try
                {
                    IntPtr handle = GetClipboardData(CfDib);
                    if (handle == IntPtr.Zero)
                    {
                        handle = GetClipboardData(CfDibV5);
                    }
                    if (handle == IntPtr.Zero)
                    {
                        // **没有 DIB 就退到 CF_BITMAP。**
                        // 有些程序（部分浏览器、截图工具）只放 GDI 位图句柄。
                        IntPtr bitmap = GetClipboardData(CfBitmap);
                        if (bitmap == IntPtr.Zero)
                        {
                            error = "剪贴板里没有位图";
                            return false;
                        }
                        return ReadGdiBitmap(bitmap, out rgba, out width, out height, out error);
                    }
                    IntPtr pointer = GlobalLock(handle);
                    if (pointer == IntPtr.Zero)
                    {
                        error = "读不到剪贴板数据";
                        return false;
                    }
                    try
                    {
                        int size = (int)GlobalSize(handle);
                        return ReadDib(pointer, size, out rgba, out width, out height, out error);
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        /// <summary>解析 DIB，转成上下颠倒已理好的 RGBA。</summary>
        private static bool ReadDib(IntPtr pointer, int size, out byte[] rgba,
            out int width, out int height, out string error)
        {
            rgba = null;
            width = 0;
            height = 0;
            error = null;

            if (size < 40)
            {
                error = "剪贴板数据不完整";
                return false;
            }

            uint headerSize = (uint)Marshal.ReadInt32(pointer, 0);
            int rawWidth = Marshal.ReadInt32(pointer, 4);
            int rawHeight = Marshal.ReadInt32(pointer, 8);
            ushort bitCount = (ushort)Marshal.ReadInt16(pointer, 14);
            uint compression = (uint)Marshal.ReadInt32(pointer, 16);

            if (headerSize < 40 || rawWidth <= 0 || rawHeight == 0)
            {
                error = "看不懂的位图格式";
                return false;
            }
            if (compression != 0 && compression != 3)
            {
                error = "暂不支持压缩过的剪贴板位图";
                return false;
            }
            if (bitCount != 24 && bitCount != 32)
            {
                error = "暂不支持 " + bitCount + " 位的剪贴板位图";
                return false;
            }

            bool topDown = rawHeight < 0;
            int absHeight = Math.Abs(rawHeight);
            int bytesPerPixel = bitCount / 8;
            int stride = ((rawWidth * bytesPerPixel) + 3) & ~3;

            // 调色板（≤8 位才有）在这里用不上，但算像素起点时必须跳过它。
            uint paletteBytes = 0;
            if (bitCount <= 8)
            {
                paletteBytes = (uint)(4 * (1 << bitCount));
            }
            long pixelStart = headerSize + paletteBytes;
            if (pixelStart + (long)stride * absHeight > size)
            {
                error = "剪贴板位图数据被截断了";
                return false;
            }

            var pixels = new byte[rawWidth * absHeight * 4];
            for (int row = 0; row < absHeight; row++)
            {
                // DIB 默认从下往上存；上下颠倒之后才是图片的正方向。
                int srcRow = topDown ? row : absHeight - 1 - row;
                IntPtr rowStart = IntPtr.Add(pointer, (int)(pixelStart + (long)stride * srcRow));
                int dstRow = row;
                for (int x = 0; x < rawWidth; x++)
                {
                    int src = x * bytesPerPixel;
                    int dst = (dstRow * rawWidth + x) * 4;
                    byte b = Marshal.ReadByte(rowStart, src);
                    byte g = Marshal.ReadByte(rowStart, src + 1);
                    byte r = Marshal.ReadByte(rowStart, src + 2);
                    byte a = bytesPerPixel == 4 ? Marshal.ReadByte(rowStart, src + 3) : (byte)255;
                    // 32 位 BGRA 的 alpha 通道很多程序填 0（"全透明"），
                    // 那会让整张图存成全透明 —— 这种情况下按不透明处理。
                    if (bytesPerPixel == 4 && a == 0)
                    {
                        a = 255;
                    }
                    pixels[dst] = r;
                    pixels[dst + 1] = g;
                    pixels[dst + 2] = b;
                    pixels[dst + 3] = a;
                }
            }

            rgba = pixels;
            width = rawWidth;
            height = absHeight;
            return true;
        }

        /// <summary>
        /// `CF_BITMAP`（GDI 位图句柄）→ RGBA 像素。
        ///
        /// 走 `GetDIBits`：把它画进一块内存 DC，用 32 位 BGRA、**自上而下**
        /// 的 DIB 取出来（自上而下省一次翻转）。
        /// </summary>
        private static bool ReadGdiBitmap(IntPtr bitmap, out byte[] rgba, out int width,
            out int height, out string error)
        {
            rgba = null;
            width = 0;
            height = 0;
            error = null;

            var objectInfo = new byte[256];
            if (GetObject(bitmap, objectInfo.Length, objectInfo) == 0)
            {
                error = "读不出剪贴板位图的信息";
                return false;
            }
            int sourceWidth = BitConverter.ToInt32(objectInfo, BitmapWidthOffset);
            int sourceHeight = BitConverter.ToInt32(objectInfo, BitmapHeightOffset);
            if (sourceWidth <= 0 || sourceHeight == 0)
            {
                error = "剪贴板位图尺寸不对";
                return false;
            }
            bool bottomUp = sourceHeight > 0;
            int absHeight = Math.Abs(sourceHeight);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                error = "拿不到屏幕 DC";
                return false;
            }
            IntPtr memoryDc = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            IntPtr copy = IntPtr.Zero;
            try
            {
                memoryDc = CreateCompatibleDC(screenDc);
                if (memoryDc == IntPtr.Zero)
                {
                    error = "建不了内存 DC";
                    return false;
                }
                copy = CopyImage(bitmap, 0, 0, 0, 0);
                if (copy == IntPtr.Zero)
                {
                    error = "复制不了剪贴板位图";
                    return false;
                }
                oldBitmap = SelectObject(memoryDc, copy);

                var header = new BITMAPINFO();
                header.biSize = Marshal.SizeOf(typeof(BITMAPINFO));
                header.biWidth = sourceWidth;
                // 负高度 = 自上而下，省一次上下翻转。
                header.biHeight = bottomUp ? -absHeight : absHeight;
                header.biPlanes = 1;
                header.biBitCount = 32;
                header.biCompression = 0;

                var buffer = new byte[sourceWidth * absHeight * 4];
                int lines = GetDIBits(memoryDc, copy, 0, (uint)absHeight, buffer, ref header, 0);
                if (lines <= 0)
                {
                    error = "取不出剪贴板位图的像素";
                    return false;
                }

                var pixels = new byte[sourceWidth * absHeight * 4];
                for (int row = 0; row < absHeight; row++)
                {
                    int srcRow = bottomUp ? absHeight - 1 - row : row;
                    Buffer.BlockCopy(buffer, srcRow * sourceWidth * 4,
                        pixels, row * sourceWidth * 4, sourceWidth * 4);
                }
                // BGRA → RGBA
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte blue = pixels[i];
                    pixels[i] = pixels[i + 2];
                    pixels[i + 2] = blue;
                    if (pixels[i + 3] == 0)
                    {
                        pixels[i + 3] = 255;
                    }
                }

                rgba = pixels;
                width = sourceWidth;
                height = absHeight;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
            finally
            {
                if (memoryDc != IntPtr.Zero)
                {
                    if (oldBitmap != IntPtr.Zero)
                    {
                        SelectObject(memoryDc, oldBitmap);
                    }
                    DeleteDC(memoryDc);
                }
                if (copy != IntPtr.Zero)
                {
                    DeleteObject(copy);
                }
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        /// <summary>从剪贴板句柄里读一个以零结尾的字符串。</summary>
        private static string ReadZeroTerminated(IntPtr start, int unit)
        {
            var builder = new StringBuilder();
            int offset = 0;
            while (true)
            {
                if (unit == 2)
                {
                    char c = (char)Marshal.ReadInt16(start, offset);
                    offset += 2;
                    if (c == 0)
                    {
                        break;
                    }
                    builder.Append(c);
                }
                else
                {
                    byte b = Marshal.ReadByte(start, offset);
                    offset += 1;
                    if (b == 0)
                    {
                        break;
                    }
                    builder.Append((char)b);
                }
                if (builder.Length > 1024)
                {
                    break;
                }
            }
            return builder.ToString();
        }

        // ── 落到谱面目录 ──────────────────────────────────────────────

        /// <summary>
        /// 把剪贴板里的图片落到谱面目录，返回**相对于该目录的路径**（谱面里引用的就是它）。
        ///
        /// 两条路：
        ///   · **剪贴板是文件** —— 已经在目录里就直接引用（不复制、不转码，
        ///     画质一点不损失）；在别处就复制进来。
        ///   · **剪贴板是位图** —— 编码成 PNG 存进来，名字是
        ///     `paste-时间戳.png`。
        /// </summary>
        internal static bool SaveToDirectory(string directory, out string relativeName,
            out string error)
        {
            relativeName = null;
            error = null;
            if (string.IsNullOrEmpty(directory))
            {
                error = "找不到谱面目录";
                return false;
            }

            try
            {
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
            }
            catch (Exception exception)
            {
                error = "建不了目录：" + exception.Message;
                return false;
            }

            string[] files;
            if (TryGetImageFiles(out files))
            {
                string source = files[0];
                string name = Path.GetFileName(source);
                if (!IsUnderDirectory(source, directory))
                {
                    name = UniqueFileName(directory, name);
                    try
                    {
                        File.Copy(source, Path.Combine(directory, name), true);
                    }
                    catch (Exception exception)
                    {
                        error = "复制文件失败：" + exception.Message;
                        return false;
                    }
                }
                relativeName = name;
                return true;
            }

            byte[] rgba;
            int width;
            int height;
            if (!TryGetBitmap(out rgba, out width, out height, out error))
            {
                return false;
            }
            byte[] png = EncodePng(rgba, width, height);
            if (png == null)
            {
                error = "PNG 编码失败";
                return false;
            }
            string fileName = "paste-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
            try
            {
                File.WriteAllBytes(Path.Combine(directory, fileName), png);
            }
            catch (Exception exception)
            {
                error = "写文件失败：" + exception.Message;
                return false;
            }
            relativeName = fileName;
            return true;
        }

        /// <summary>这个路径是不是在那个目录底下（在的话可以"直接引用"，不用复制）。</summary>
        private static bool IsUnderDirectory(string path, string directory)
        {
            try
            {
                string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
                string fullRoot = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
                return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>目标目录里已经有同名文件时，给它换个名字（-2、-3…）。</summary>
        private static string UniqueFileName(string directory, string name)
        {
            if (!File.Exists(Path.Combine(directory, name)))
            {
                return name;
            }
            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int index = 2; index < 1000; index++)
            {
                string candidate = stem + "-" + index + extension;
                if (!File.Exists(Path.Combine(directory, candidate)))
                {
                    return candidate;
                }
            }
            return stem + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + extension;
        }

        // ── PNG 编码 ──────────────────────────────────────────────────
        //
        // 只支持 8 位 RGBA（颜色类型 6）。一行像素前面加一个 0（过滤器 None），
        // 整幅用 DeflateStream 压一次，外面套 zlib 的两字节头和 Adler-32。
        // 块校验（CRC-32）自己算。

        /// <summary>把 RGBA 像素编成 PNG 字节。</summary>
        internal static byte[] EncodePng(byte[] rgba, int width, int height)
        {
            if (rgba == null || width <= 0 || height <= 0)
            {
                return null;
            }

            // 原始扫描线：每行前面一个过滤器字节 0。
            var raw = new byte[(width * 4 + 1) * height];
            int src = 0;
            int dst = 0;
            for (int y = 0; y < height; y++)
            {
                raw[dst++] = 0;
                Buffer.BlockCopy(rgba, src, raw, dst, width * 4);
                src += width * 4;
                dst += width * 4;
            }

            byte[] compressed = ZlibCompress(raw);

            using (var stream = new MemoryStream())
            {
                stream.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

                var ihdr = new byte[13];
                WriteBigEndian(ihdr, 0, width);
                WriteBigEndian(ihdr, 4, height);
                ihdr[8] = 8;   // 位深
                ihdr[9] = 6;   // 颜色类型：真彩 + alpha
                ihdr[10] = 0;  // 压缩方式
                ihdr[11] = 0;  // 过滤方式
                ihdr[12] = 0;  // 隔行扫描
                WriteChunk(stream, "IHDR", ihdr);
                WriteChunk(stream, "IDAT", compressed);
                WriteChunk(stream, "IEND", new byte[0]);
                return stream.ToArray();
            }
        }

        private static void WriteBigEndian(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)((value >> 24) & 0xFF);
            buffer[offset + 1] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 3] = (byte)(value & 0xFF);
        }

        /// <summary>zlib 包装：两字节头 + 原始 deflate + Adler-32。</summary>
        private static byte[] ZlibCompress(byte[] raw)
        {
            byte[] deflated;
            using (var memory = new MemoryStream())
            {
                using (var deflate = new System.IO.Compression.DeflateStream(
                    memory, System.IO.Compression.CompressionLevel.Optimal, true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }
                deflated = memory.ToArray();
            }

            uint adler = Adler32(raw);
            var result = new byte[deflated.Length + 6];
            result[0] = 0x78;  // CMF：deflate，32K 窗口
            result[1] = 0x01;  // FLG
            Buffer.BlockCopy(deflated, 0, result, 2, deflated.Length);
            result[result.Length - 4] = (byte)((adler >> 24) & 0xFF);
            result[result.Length - 3] = (byte)((adler >> 16) & 0xFF);
            result[result.Length - 2] = (byte)((adler >> 8) & 0xFF);
            result[result.Length - 1] = (byte)(adler & 0xFF);
            return result;
        }

        private static uint Adler32(byte[] data)
        {
            uint a = 1;
            uint b = 0;
            for (int i = 0; i < data.Length; i++)
            {
                a = (a + data[i]) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            var length = new byte[4];
            WriteBigEndian(length, 0, data.Length);
            stream.Write(length, 0, 4);

            var body = new byte[4 + data.Length];
            for (int i = 0; i < 4; i++)
            {
                body[i] = (byte)type[i];
            }
            Buffer.BlockCopy(data, 0, body, 4, data.Length);
            stream.Write(body, 0, body.Length);

            var crc = new byte[4];
            WriteBigEndian(crc, 0, unchecked((int)Crc32(body)));
            stream.Write(crc, 0, 4);
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }

        private static uint Crc32(byte[] data)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            }
            return c ^ 0xFFFFFFFFu;
        }
    }
}
