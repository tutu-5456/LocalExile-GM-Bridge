using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Static title image decoders besides GIF: PNG (pure C#) and JPEG (Windows GDI+ through gdiplus.dll).
/// Both return the same one-frame <see cref="GifDecoder.Result"/> shape, so the title overlay's background
/// keying, visible-content bounds and normalization apply unchanged. Limits match <see cref="GifDecoder"/>:
/// 4096x4096 and 32 MB file / 192 MB RGBA.
/// </summary>
internal static class RasterImageDecoder
{
    internal const int MaxDimension = 4096;
    internal const long MaxRgbaBytes = 192L * 1024 * 1024;

    /// <summary>"GIF", "PNG", "JPEG" or "" from the file signature (not the extension).</summary>
    internal static string FormatOf(byte[]? data)
    {
        if (data is null) return "";
        if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8'
            && (data[4] == '7' || data[4] == '9') && data[5] == 'a') return "GIF";
        if (IsPng(data)) return "PNG";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "JPEG";
        return "";
    }

    internal static bool IsPng(byte[] data) =>
        data.Length >= 8 && data[0] == 137 && data[1] == 80 && data[2] == 78 && data[3] == 71
        && data[4] == 13 && data[5] == 10 && data[6] == 26 && data[7] == 10;

    internal static bool IsSupportedExtension(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Decodes a PNG or JPEG file into one RGBA frame (static). GIF must still go to <see cref="GifDecoder"/>.</summary>
    internal static GifDecoder.Result Decode(byte[] data, string path)
    {
        var result = new GifDecoder.Result();
        try
        {
            string format = FormatOf(data);
            if (format == "PNG") DecodePng(data, result);
            else if (format == "JPEG") DecodeJpeg(data, path, result);
            else result.Error = "不是 PNG 或 JPEG 文件";
        }
        catch (Exception ex)
        {
            result.Error = "图片解码异常：" + ex.Message;
            result.Frames.Clear();
        }
        return result;
    }

    // ────────────────────────────── PNG (pure C#) ──────────────────────────────

    static readonly int[] Adam7StartX = [0, 4, 0, 2, 0, 1, 0];
    static readonly int[] Adam7StartY = [0, 0, 4, 0, 2, 0, 1];
    static readonly int[] Adam7StepX = [8, 8, 4, 4, 2, 2, 1];
    static readonly int[] Adam7StepY = [8, 8, 8, 4, 4, 2, 2];

    static void DecodePng(byte[] data, GifDecoder.Result result)
    {
        if (!IsPng(data)) { result.Error = "不是 PNG 文件"; return; }
        int pos = 8;
        bool sawIhdr = false, sawIend = false;
        int w = 0, h = 0, bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();
        while (pos + 12 <= data.Length)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            if (chunkLen > int.MaxValue || pos + 12L + chunkLen > data.Length)
                throw new InvalidDataException("PNG 数据块越界");
            ReadOnlySpan<byte> type = data.AsSpan(pos + 4, 4);
            ReadOnlySpan<byte> payload = data.AsSpan(pos + 8, (int)chunkLen);
            pos += 12 + (int)chunkLen;
            if (type.SequenceEqual("IHDR"u8))
            {
                if (sawIhdr || chunkLen != 13) throw new InvalidDataException("PNG IHDR 无效");
                uint uw = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(0, 4));
                uint uh = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                if (uw == 0 || uh == 0 || uw > MaxDimension || uh > MaxDimension)
                {
                    result.Error = $"尺寸 {uw}×{uh} 超出限制（最大 {MaxDimension}×{MaxDimension}）";
                    return;
                }
                w = (int)uw;
                h = (int)uh;
                bitDepth = payload[8];
                colorType = payload[9];
                if (payload[10] != 0 || payload[11] != 0 || payload[12] > 1) throw new InvalidDataException("PNG 压缩/滤波/隔行参数不支持");
                interlace = payload[12];
                if (!PngColorDepthValid(colorType, bitDepth)) throw new InvalidDataException($"PNG 颜色类型 {colorType} / 位深 {bitDepth} 不支持");
                sawIhdr = true;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (!sawIhdr || chunkLen == 0 || chunkLen % 3 != 0 || chunkLen > 768) throw new InvalidDataException("PNG PLTE 无效");
                palette = payload.ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                if (!sawIhdr) throw new InvalidDataException("PNG tRNS 出现在 IHDR 之前");
                trns = payload.ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (!sawIhdr) throw new InvalidDataException("PNG IDAT 出现在 IHDR 之前");
                idat.Write(payload);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                sawIend = true;
                break;
            }
        }
        if (!sawIhdr || !sawIend || idat.Length == 0) throw new InvalidDataException("PNG 缺少 IHDR/IDAT/IEND");
        if (colorType == 3 && palette is null) throw new InvalidDataException("PNG 调色板缺失");

        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        int bitsPerPixel = channels * bitDepth;
        int filterBpp = Math.Max(1, (bitsPerPixel + 7) / 8);
        long expectedRaw = PngExpectedRawBytes(w, h, bitsPerPixel, interlace);
        if (expectedRaw <= 0 || expectedRaw > 256L * 1024 * 1024) throw new InvalidDataException("PNG 解压大小超出限制");
        byte[] raw = new byte[expectedRaw];
        idat.Position = 0;
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress, leaveOpen: true))
        {
            int total = 0;
            while (total < raw.Length)
            {
                int n = zlib.Read(raw, total, raw.Length - total);
                if (n == 0) break;
                total += n;
            }
            if (total < raw.Length) throw new InvalidDataException("PNG 数据不完整");
        }

        byte[] rgba = new byte[checked(w * h * 4)];
        int rawPos = 0;
        if (interlace == 0)
        {
            int rowBytes = (w * bitsPerPixel + 7) / 8;
            byte[] prev = new byte[rowBytes];
            byte[] cur = new byte[rowBytes];
            for (int y = 0; y < h; y++)
            {
                int ftype = raw[rawPos++];
                if (!PngUnfilter(ftype, raw.AsSpan(rawPos, rowBytes), prev, cur, filterBpp))
                    throw new InvalidDataException("PNG 行滤波类型无效");
                rawPos += rowBytes;
                PngRowToRgba(cur, w, colorType, bitDepth, channels, palette, trns, rgba, w, y, 0, 1);
                (prev, cur) = (cur, prev);
            }
        }
        else
        {
            for (int pass = 0; pass < 7; pass++)
            {
                int sx = Adam7StartX[pass], sy = Adam7StartY[pass];
                int dx = Adam7StepX[pass], dy = Adam7StepY[pass];
                int pw = (w - sx + dx - 1) / dx;
                int ph = (h - sy + dy - 1) / dy;
                if (pw <= 0 || ph <= 0) continue;
                int rowBytes = (pw * bitsPerPixel + 7) / 8;
                byte[] prev = new byte[rowBytes];
                byte[] cur = new byte[rowBytes];
                for (int py = 0; py < ph; py++)
                {
                    int ftype = raw[rawPos++];
                    if (!PngUnfilter(ftype, raw.AsSpan(rawPos, rowBytes), prev, cur, filterBpp))
                        throw new InvalidDataException("PNG 行滤波类型无效");
                    rawPos += rowBytes;
                    PngRowToRgba(cur, pw, colorType, bitDepth, channels, palette, trns, rgba, w, sy + py * dy, sx, dx);
                    (prev, cur) = (cur, prev);
                }
            }
        }
        result.Width = w;
        result.Height = h;
        result.Frames.Add(new GifDecoder.Frame { DelayMs = 0, Rgba = rgba });
    }

    static bool PngColorDepthValid(int colorType, int bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        4 => bitDepth is 8 or 16,
        6 => bitDepth is 8 or 16,
        _ => false,
    };

    static long PngExpectedRawBytes(int w, int h, int bitsPerPixel, int interlace)
    {
        if (interlace == 0)
            return (long)h * (1L + (w * bitsPerPixel + 7) / 8);
        long total = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = (w - Adam7StartX[pass] + Adam7StepX[pass] - 1) / Adam7StepX[pass];
            int ph = (h - Adam7StartY[pass] + Adam7StepY[pass] - 1) / Adam7StepY[pass];
            if (pw <= 0 || ph <= 0) continue;
            total += (long)ph * (1L + (pw * bitsPerPixel + 7) / 8);
        }
        return total;
    }

    static bool PngUnfilter(int type, ReadOnlySpan<byte> src, ReadOnlySpan<byte> prev, Span<byte> dst, int bpp)
    {
        int n = src.Length;
        if (dst.Length < n) return false;
        switch (type)
        {
            case 0:
                src.CopyTo(dst);
                return true;
            case 1:
                for (int i = 0; i < n; i++)
                    dst[i] = (byte)(src[i] + (i >= bpp ? dst[i - bpp] : 0));
                return true;
            case 2:
                for (int i = 0; i < n; i++)
                    dst[i] = (byte)(src[i] + prev[i]);
                return true;
            case 3:
                for (int i = 0; i < n; i++)
                {
                    int left = i >= bpp ? dst[i - bpp] : 0;
                    dst[i] = (byte)(src[i] + ((left + prev[i]) >> 1));
                }
                return true;
            case 4:
                for (int i = 0; i < n; i++)
                {
                    int a = i >= bpp ? dst[i - bpp] : 0;
                    int b = prev[i];
                    int c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c;
                    int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    int pr = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                    dst[i] = (byte)(src[i] + pr);
                }
                return true;
            default:
                return false;
        }
    }

    static void PngRowToRgba(byte[] row, int count, int colorType, int bitDepth, int channels,
        byte[]? palette, byte[]? trns, byte[] rgba, int outW, int y, int x0, int dx)
    {
        int maxValue = (1 << bitDepth) - 1;
        int BitsPerSample(int sampleIndex) => sampleIndex * bitDepth;
        int RawSample(int sampleIndex)
        {
            int bitPos = BitsPerSample(sampleIndex);
            int bytePos = bitPos >> 3;
            if (bitDepth == 16) return (row[bytePos] << 8) | row[bytePos + 1];
            if (bitDepth == 8) return row[bytePos];
            int shift = 8 - bitDepth - (bitPos & 7);
            return (row[bytePos] >> shift) & maxValue;
        }
        int ToByte(int v) => bitDepth == 8 ? v
            : bitDepth == 16 ? v >> 8
            : (v * 255) / maxValue;

        int trnsGray = trns is { Length: >= 2 } ? (trns[0] << 8) | trns[1] : -1;
        int trnsR = trns is { Length: >= 6 } ? (trns[0] << 8) | trns[1] : -1;
        int trnsG = trns is { Length: >= 6 } ? (trns[2] << 8) | trns[3] : -1;
        int trnsB = trns is { Length: >= 6 } ? (trns[4] << 8) | trns[5] : -1;

        for (int px = 0; px < count; px++)
        {
            int o = ((y * outW) + (x0 + px * dx)) * 4;
            int baseSample = px * channels;
            switch (colorType)
            {
                case 0:
                {
                    int g = RawSample(baseSample);
                    byte gb = (byte)ToByte(g);
                    rgba[o] = gb; rgba[o + 1] = gb; rgba[o + 2] = gb;
                    rgba[o + 3] = g == trnsGray ? (byte)0 : (byte)255;
                    break;
                }
                case 2:
                {
                    int r = RawSample(baseSample), g = RawSample(baseSample + 1), b = RawSample(baseSample + 2);
                    rgba[o] = (byte)ToByte(r); rgba[o + 1] = (byte)ToByte(g); rgba[o + 2] = (byte)ToByte(b);
                    rgba[o + 3] = (r == trnsR && g == trnsG && b == trnsB && trnsR >= 0) ? (byte)0 : (byte)255;
                    break;
                }
                case 3:
                {
                    int idx = RawSample(baseSample);
                    if (palette is null || idx * 3 + 2 >= palette.Length) throw new InvalidDataException("PNG 调色板索引越界");
                    rgba[o] = palette[idx * 3];
                    rgba[o + 1] = palette[idx * 3 + 1];
                    rgba[o + 2] = palette[idx * 3 + 2];
                    rgba[o + 3] = trns is not null && idx < trns.Length ? trns[idx] : (byte)255;
                    break;
                }
                case 4:
                {
                    byte gb = (byte)ToByte(RawSample(baseSample));
                    rgba[o] = gb; rgba[o + 1] = gb; rgba[o + 2] = gb;
                    rgba[o + 3] = (byte)ToByte(RawSample(baseSample + 1));
                    break;
                }
                case 6:
                {
                    rgba[o] = (byte)ToByte(RawSample(baseSample));
                    rgba[o + 1] = (byte)ToByte(RawSample(baseSample + 1));
                    rgba[o + 2] = (byte)ToByte(RawSample(baseSample + 2));
                    rgba[o + 3] = (byte)ToByte(RawSample(baseSample + 3));
                    break;
                }
            }
        }
    }

    // ────────────────────────────── JPEG (GDI+) ──────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GdiplusRect
    {
        public int X, Y, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GdiplusBitmapData
    {
        public int Width, Height, Stride, PixelFormat;
        public IntPtr Scan0;
        public IntPtr Reserved;
    }

    const int GdiplusOk = 0;
    const uint ImageLockModeRead = 1;
    const int PixelFormat32bppArgb = 0x0026200A;

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdiplusStartup(out UIntPtr token, ref GdiplusStartupInput input, IntPtr output);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GdipCreateBitmapFromFile(string filename, out IntPtr bitmap);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdipGetImageWidth(IntPtr image, out uint width);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdipGetImageHeight(IntPtr image, out uint height);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdipBitmapLockBits(IntPtr bitmap, ref GdiplusRect rect, uint flags, int format,
        out GdiplusBitmapData data);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdipBitmapUnlockBits(IntPtr bitmap, ref GdiplusBitmapData data);

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    static extern int GdipDisposeImage(IntPtr image);

    static readonly object GdiplusGate = new();
    static bool _gdiplusStarted;
    static UIntPtr _gdiplusToken;

    static bool EnsureGdiplus()
    {
        lock (GdiplusGate)
        {
            if (_gdiplusStarted) return true;
            var input = new GdiplusStartupInput { GdiplusVersion = 1 };
            int st = GdiplusStartup(out UIntPtr token, ref input, IntPtr.Zero);
            if (st != GdiplusOk) return false;
            _gdiplusToken = token;
            _gdiplusStarted = true;
            return true;
        }
    }

    static void DecodeJpeg(byte[] data, string path, GifDecoder.Result result)
    {
        _ = data;
        if (!EnsureGdiplus()) { result.Error = "JPEG 解码不可用（GDI+ 启动失败）"; return; }
        IntPtr bmp = IntPtr.Zero;
        GdiplusBitmapData locked = default;
        bool lockedOk = false;
        try
        {
            if (GdipCreateBitmapFromFile(path, out bmp) != GdiplusOk || bmp == IntPtr.Zero)
            {
                result.Error = "JPEG 解码失败（GDI+ 无法读取该文件）";
                return;
            }
            if (GdipGetImageWidth(bmp, out uint uw) != GdiplusOk || GdipGetImageHeight(bmp, out uint uh) != GdiplusOk)
            {
                result.Error = "JPEG 读取尺寸失败";
                return;
            }
            if (uw == 0 || uh == 0 || uw > MaxDimension || uh > MaxDimension)
            {
                result.Error = $"尺寸 {uw}×{uh} 超出限制（最大 {MaxDimension}×{MaxDimension}）";
                return;
            }
            int w = (int)uw, h = (int)uh;
            if ((long)w * h * 4 > MaxRgbaBytes) { result.Error = "图片内存超出限制"; return; }
            var rect = new GdiplusRect { X = 0, Y = 0, Width = w, Height = h };
            if (GdipBitmapLockBits(bmp, ref rect, ImageLockModeRead, PixelFormat32bppArgb, out locked) != GdiplusOk)
            {
                result.Error = "JPEG 像素读取失败";
                return;
            }
            lockedOk = true;
            byte[] rgba = new byte[w * h * 4];
            int stride = locked.Stride;
            if (stride == 0) { result.Error = "JPEG 行跨度无效"; return; }
            byte[] row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                IntPtr srcRow = stride > 0
                    ? IntPtr.Add(locked.Scan0, y * stride)
                    : IntPtr.Add(locked.Scan0, (h - 1 - y) * (-stride));
                Marshal.Copy(srcRow, row, 0, w * 4);
                int o = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int i = x * 4;
                    rgba[o + i] = row[i + 2];
                    rgba[o + i + 1] = row[i + 1];
                    rgba[o + i + 2] = row[i];
                    rgba[o + i + 3] = row[i + 3];
                }
            }
            result.Width = w;
            result.Height = h;
            result.Frames.Add(new GifDecoder.Frame { DelayMs = 0, Rgba = rgba });
        }
        finally
        {
            if (lockedOk) GdipBitmapUnlockBits(bmp, ref locked);
            if (bmp != IntPtr.Zero) GdipDisposeImage(bmp);
        }
    }
}
