using System.Buffers.Binary;
using System.Text;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Minimal pure-C# GIF87a/89a decoder for the experimental title banner. Every frame is composited onto a
/// full logical-screen RGBA32 canvas (global/local colour tables, transparency, interlace, disposal 0–3),
/// so the renderer can upload each frame directly with <c>IOverlayService.CreateOrUpdateTexture</c>.
/// Dependency-free: no GDI+, WIC or image packages are needed inside the LECE client process.
/// </summary>
internal static class GifDecoder
{
    internal const int MaxDimension = 4096;
    internal const int MaxFrames = 240;
    internal const long MaxRgbaBytes = 192L * 1024 * 1024;

    internal sealed class Frame
    {
        public int DelayMs;
        public byte[] Rgba = [];
    }

    internal sealed class Result
    {
        public int Width;
        public int Height;
        public List<Frame> Frames = [];
        public string Error = "";
        public bool Ok => Error.Length == 0 && Frames.Count > 0;
        public int TotalMs => Frames.Sum(f => f.DelayMs);
    }

    public static Result Decode(byte[] data)
    {
        var result = new Result();
        try
        {
            DecodeCore(data, result);
        }
        catch (Exception ex)
        {
            result.Error = "解码异常：" + ex.Message;
            result.Frames.Clear();
        }
        return result;
    }

    static void DecodeCore(byte[] data, Result result)
    {
        if (data is null || data.Length < 13)
        {
            result.Error = "文件过短";
            return;
        }
        string sig = Encoding.ASCII.GetString(data, 0, 6);
        if (sig != "GIF87a" && sig != "GIF89a")
        {
            result.Error = "不是 GIF 文件（缺少 GIF87a/89a 头）";
            return;
        }
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8, 2));
        if (width <= 0 || height <= 0)
        {
            result.Error = "GIF 尺寸无效";
            return;
        }
        if (width > MaxDimension || height > MaxDimension)
        {
            result.Error = $"尺寸 {width}×{height} 超出限制（最大 {MaxDimension}×{MaxDimension}）";
            return;
        }
        result.Width = width;
        result.Height = height;

        int packed = data[10];
        int pos = 13;
        byte[]? gct = null;
        if ((packed & 0x80) != 0)
        {
            int gctCount = 2 << (packed & 7);
            if (pos + gctCount * 3 > data.Length)
            {
                result.Error = "全局颜色表不完整";
                return;
            }
            gct = data.AsSpan(pos, gctCount * 3).ToArray();
            pos += gctCount * 3;
        }

        var canvas = new byte[width * height * 4];
        int gceDisposal = 0, gceDelay = 0, gceTransparent = -1;

        while (pos < data.Length)
        {
            byte block = data[pos++];
            if (block == 0x3B) break;
            if (block == 0x21)
            {
                if (pos >= data.Length) break;
                byte label = data[pos++];
                if (label == 0xF9)
                {
                    if (pos >= data.Length) break;
                    int size = data[pos++];
                    if (size >= 4 && pos + 4 <= data.Length)
                    {
                        int flags = data[pos];
                        gceDisposal = (flags >> 2) & 7;
                        gceDelay = data[pos + 1] | (data[pos + 2] << 8);
                        gceTransparent = (flags & 1) != 0 ? data[pos + 3] : -1;
                    }
                    pos += size;
                    pos = SkipSubBlocks(data, pos);
                }
                else
                {
                    pos = SkipSubBlocks(data, pos);
                }
                continue;
            }
            if (block != 0x2C)
            {
                result.Error = $"GIF 结构异常：未知块 0x{block:X2}";
                return;
            }
            if (pos + 9 > data.Length)
            {
                result.Error = "图像描述符不完整";
                return;
            }
            int left = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
            int top = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 2, 2));
            int fw = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 4, 2));
            int fh = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 6, 2));
            int ipacked = data[pos + 8];
            pos += 9;
            if (fw <= 0 || fh <= 0)
            {
                result.Error = "图像块尺寸无效";
                return;
            }
            byte[]? lct = null;
            if ((ipacked & 0x80) != 0)
            {
                int lctCount = 2 << (ipacked & 7);
                if (pos + lctCount * 3 > data.Length)
                {
                    result.Error = "局部颜色表不完整";
                    return;
                }
                lct = data.AsSpan(pos, lctCount * 3).ToArray();
                pos += lctCount * 3;
            }
            bool interlace = (ipacked & 0x40) != 0;
            if (pos >= data.Length)
            {
                result.Error = "缺少 LZW 最小码长";
                return;
            }
            int minCodeSize = data[pos++];
            if (minCodeSize < 2 || minCodeSize > 8)
            {
                result.Error = $"LZW 最小码长无效（{minCodeSize}）";
                return;
            }
            byte[] compressed = ReadSubBlocks(data, ref pos);
            byte[]? palette = lct ?? gct;
            if (palette is null)
            {
                result.Error = "缺少颜色表";
                return;
            }
            int[]? indices = DecodeLzw(compressed, minCodeSize, fw * fh);
            if (indices is null)
            {
                result.Error = "LZW 数据损坏";
                return;
            }
            if ((long)(result.Frames.Count + 1) * canvas.Length > MaxRgbaBytes)
            {
                result.Error = $"帧数/尺寸过大（超过 {MaxRgbaBytes / (1024 * 1024)} MB 内存上限）";
                return;
            }
            if (result.Frames.Count >= MaxFrames)
            {
                result.Error = $"超过 {MaxFrames} 帧上限";
                return;
            }

            byte[]? before = gceDisposal == 3 ? (byte[])canvas.Clone() : null;
            int[]? rows = interlace ? BuildInterlacedRows(fh) : null;
            for (int y = 0; y < fh; y++)
            {
                int ty = top + (rows is null ? y : rows[y]);
                if (ty < 0 || ty >= height) continue;
                int srcRow = y * fw;
                for (int x = 0; x < fw; x++)
                {
                    int tx = left + x;
                    if (tx < 0 || tx >= width) continue;
                    int ci = indices[srcRow + x];
                    if (ci == gceTransparent) continue;
                    int pp = ci * 3;
                    if (pp + 2 >= palette.Length) continue;
                    int dst = (ty * width + tx) * 4;
                    canvas[dst] = palette[pp];
                    canvas[dst + 1] = palette[pp + 1];
                    canvas[dst + 2] = palette[pp + 2];
                    canvas[dst + 3] = 255;
                }
            }

            result.Frames.Add(new Frame
            {
                DelayMs = gceDelay <= 0 ? 100 : Math.Max(20, gceDelay * 10),
                Rgba = (byte[])canvas.Clone(),
            });

            if (gceDisposal == 2)
            {
                for (int y = Math.Max(0, top); y < Math.Min(height, top + fh); y++)
                for (int x = Math.Max(0, left); x < Math.Min(width, left + fw); x++)
                {
                    int dst = (y * width + x) * 4;
                    canvas[dst] = canvas[dst + 1] = canvas[dst + 2] = canvas[dst + 3] = 0;
                }
            }
            else if (gceDisposal == 3 && before is not null)
            {
                canvas = before;
            }
            gceDisposal = 0;
            gceDelay = 0;
            gceTransparent = -1;
        }

        if (result.Frames.Count == 0) result.Error = "GIF 里没有图像帧";
    }

    static int SkipSubBlocks(byte[] data, int pos)
    {
        while (pos < data.Length)
        {
            int n = data[pos++];
            if (n == 0) return pos;
            pos += n;
        }
        return pos;
    }

    static byte[] ReadSubBlocks(byte[] data, ref int pos)
    {
        using var ms = new MemoryStream();
        while (pos < data.Length)
        {
            int n = data[pos++];
            if (n == 0) break;
            int take = Math.Min(n, data.Length - pos);
            if (take <= 0) break;
            ms.Write(data, pos, take);
            pos += take;
            if (take < n) break;
        }
        return ms.ToArray();
    }

    static int[] BuildInterlacedRows(int height)
    {
        int[] rows = new int[height];
        int k = 0;
        foreach ((int start, int step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
            for (int r = start; r < height; r += step)
                rows[k++] = r;
        return rows;
    }

    static int ReadBits(byte[] data, int bitPos, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            int p = bitPos + i;
            int bit = (data[p >> 3] >> (p & 7)) & 1;
            value |= bit << i;
        }
        return value;
    }

    static int[]? DecodeLzw(byte[] data, int minCodeSize, int pixelCount)
    {
        int clear = 1 << minCodeSize;
        int eoi = clear + 1;
        int[] prefix = new int[4096];
        byte[] suffix = new byte[4096];
        byte[] stack = new byte[4096];
        int[] output = new int[pixelCount];
        for (int i = 0; i < clear; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
        }

        int outPos = 0;
        int codeSize = minCodeSize + 1;
        int next = eoi + 1;
        int prev = -1;
        int bitPos = 0;
        int totalBits = data.Length * 8;

        while (bitPos + codeSize <= totalBits && outPos < pixelCount)
        {
            int code = ReadBits(data, bitPos, codeSize);
            bitPos += codeSize;
            if (code == clear)
            {
                codeSize = minCodeSize + 1;
                next = eoi + 1;
                prev = -1;
                continue;
            }
            if (code == eoi) break;

            if (prev == -1)
            {
                if (code >= clear) return null;
                output[outPos++] = code;
                prev = code;
                continue;
            }
            if (code > next) return null;

            int sp = 0;
            int first;
            int c = code;
            if (code == next)
            {
                int t = prev;
                int guard = 0;
                while (prefix[t] != -1 && guard++ < 4096) t = prefix[t];
                first = suffix[t];
                stack[sp++] = (byte)first;
                c = prev;
            }
            int guard2 = 0;
            while (c != -1 && sp < 4096 && guard2++ < 4096)
            {
                stack[sp++] = suffix[c];
                c = prefix[c];
            }
            first = stack[sp - 1];
            while (sp > 0 && outPos < pixelCount) output[outPos++] = stack[--sp];

            if (next < 4096)
            {
                prefix[next] = prev;
                suffix[next] = (byte)first;
                next++;
                if (next == (1 << codeSize) && codeSize < 12) codeSize++;
            }
            prev = code;
        }
        return output;
    }
}
