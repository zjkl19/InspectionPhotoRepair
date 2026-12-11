using System;
using System.IO;
using static InspectionPhotoRepair.Core.JpegHeader;

namespace InspectionPhotoRepair.Core;

// WIC may quietly fill a bad JPEG with grey. Decode the Huffman symbols as
// well, so that recovery stops at the last complete row of coding units.
internal sealed class BaselineScan
{
    private sealed class Table
    {
        internal readonly int[] Codes = new int[256];
        internal readonly int[] Symbols = new int[65536];
        internal Table(byte[] b, ref int p, int stop)
        {
            Require(p + 16 <= stop);
            int v = p + 16, code = 0;
            for (int n = 1; n <= 16; n++)
            {
                code <<= 1;
                int count = b[p + n - 1];
                Require(v + count <= stop && code + count < (1 << n), "无效的 JPEG 编码表");
                for (int j = 0; j < count; j++, code++)
                {
                    int symbol = b[v++];
                    Codes[symbol] = (1 << n) + code;
                    int high = (code + 1) << (16 - n);
                    for (int k = code << (16 - n); k < high; k++) Symbols[k] = (n << 8) + symbol;
                }
            }
            p = v;
        }
    }

    private readonly byte[] source, raw;
    private readonly JpegHeader header;
    private readonly int bits, columns, unitW, unitH, start;
    private readonly (int id, int count, Table dc, Table ac, int limit)[] components;
    private int pos;
    internal int CompleteHeight { get; private set; }
    internal bool Complete { get; }
    internal string Problem { get; }

    internal static bool Supports(byte[] b, JpegHeader h) =>
        h.FrameType == 0xc0 && !h.Restart && b[h.Frame + 9] == b[h.Scan + 4] &&
        (b[h.Frame + 9] == 3 || b[h.Frame + 9] == 1);

    internal BaselineScan(byte[] b, JpegHeader h)
    {
        source = b;
        header = h;
        var tables = new Table[2, 4];
        Require(h.Huffman.Count <= 16);
        foreach (int t in h.Huffman)
        {
            int p = t + 4, stop = t + 2 + Word(b, t + 2);
            while (p < stop)
            {
                int id = b[p++];
                Require((id & 0xec) == 0 && tables[id >> 4, id & 3] == null);
                tables[id >> 4, id & 3] = new Table(b, ref p, stop);
            }
        }
        int[] q = new int[4];
        for (int p = h.TablesStart; p < h.Scan;)
        {
            while (p + 1 < h.Scan && b[p + 1] == 255) p++;
            Require(p + 3 < h.Scan && b[p] == 255);
            if (b[p + 1] == 0xd8) { p += 2; continue; }
            int end = p + 2 + Word(b, p + 2);
            Require(end <= h.Scan);
            if (b[p + 1] == 0xdb)
                for (int t = p + 4; t < end; t += 65)
                {
                    Require(t + 65 <= end && b[t] < 4 && b[t + 1] > 0);
                    q[b[t]] = b[t + 1];
                }
            p = end;
        }
        int nc = b[h.Frame + 9], total = 0, used = 0;
        components = new (int, int, Table, Table, int)[nc];
        for (int i = 0; i < nc; i++)
        {
            int j = 0;
            while (j < nc && b[h.Frame + 10 + j * 3] != b[h.Scan + 5 + 2 * i]) j++;
            Require(j < nc && (used & (1 << j)) == 0);
            used |= 1 << j;
            int sampling = b[h.Frame + 11 + j * 3], qt = b[h.Frame + 12 + j * 3], sel = b[h.Scan + 6 + 2 * i];
            int x = sampling >> 4, y = sampling & 15;
            Require(x >= 1 && y >= 1 && x <= 4 && y <= 4 && qt < 4 && q[qt] > 0 && (sel & 0xcc) == 0);
            if (nc == 1) x = y = 1;
            unitW = Math.Max(unitW, x * 8);
            unitH = Math.Max(unitH, y * 8);
            total += x * y;
            var dc = tables[0, sel >> 4];
            var ac = tables[1, sel & 15];
            Require(dc != null && ac != null && total <= 10);
            components[i] = (j, x * y, dc, ac, (1024 + q[qt] - 1) / q[qt]);
        }
        start = h.Scan + 2 + Word(b, h.Scan + 2);
        Require(b[start - 3] == 0 && b[start - 2] == 63 && b[start - 1] == 0);
        columns = (h.Width + unitW - 1) / unitW;
        raw = new byte[b.Length - start + 3];
        int n = 0;
        for (int i = start; i < b.Length; i++)
        {
            byte value = b[i];
            if (value == 255 && (++i >= b.Length || b[i] != 0)) break;
            raw[n++] = value;
        }
        bits = n * 8;
        try
        {
            Walk(h.Height, null, 0, 0);
            Require(bits - pos <= 7, "主图编码长度异常");
            Complete = true;
        }
        catch (InvalidDataException e)
        {
            Problem = $"第 {Math.Min(CompleteHeight + 1, h.Height)} 行附近：{e.Message}";
        }
    }

    private int Peek()
    {
        int p = pos >> 3;
        return ((raw[p] << 16 | raw[p + 1] << 8 | raw[p + 2]) >> (8 - (pos & 7))) & 65535;
    }

    private int Symbol(Table table)
    {
        int packed = table.Symbols[Peek()];
        pos += packed >> 8;
        if (packed == 0 || pos > bits) throw new InvalidDataException("码流中断");
        return packed & 255;
    }

    private void Walk(int height, Writer writer, int left, int right)
    {
        pos = 0;
        int[] dc = new int[3], previous = new int[3];
        for (int y = 0; y < height; y += unitH)
        {
            for (int x = 0; x < columns; x++)
            {
                foreach (var c in components) for (int block = 0; block < c.count; block++)
                {
                    int n = Symbol(c.dc);
                    if (n > 11 || pos + n > bits) throw new InvalidDataException("亮度编码损坏");
                    if (n != 0)
                    {
                        int diff = Peek() >> (16 - n);
                        pos += n;
                        if (diff < (1 << (n - 1))) diff -= (1 << n) - 1;
                        dc[c.id] += diff;
                        if (Math.Abs(dc[c.id]) > c.limit) throw new InvalidDataException("颜色分量越界");
                    }
                    int acStart = pos;
                    for (int k = 1; k < 64;)
                    {
                        int code = Symbol(c.ac);
                        if (code == 0) break;
                        k += 1 + (code >> 4);
                        int count = code & 15;
                        pos += count;
                        if (k > 64 || count > 10 || (count == 0 && code != 0xf0) || pos > bits)
                            throw new InvalidDataException("图像块损坏");
                    }
                    if (writer != null && x >= left && x < right)
                    {
                        writer.Delta(dc[c.id] - previous[c.id], c.dc);
                        previous[c.id] = dc[c.id];
                        for (int k = acStart; k < pos; k++) writer.Put(raw[k >> 3] >> (7 - (k & 7)), 1);
                    }
                }
            }
            if (writer == null) CompleteHeight = Math.Min(y + unitH, height);
        }
    }

    private sealed class Writer
    {
        private readonly Stream stream;
        private int count, value;
        internal Writer(Stream target) => stream = target;
        internal void Put(int code, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                value = (value << 1) | ((code >> i) & 1);
                if (++count != 8) continue;
                stream.WriteByte((byte)value);
                if (value == 255) stream.WriteByte(0);
                count = value = 0;
            }
        }
        internal void Delta(int d, Table table)
        {
            int n = 0;
            for (int i = Math.Abs(d); i > 0; i >>= 1) n++;
            int code = table.Codes[n], len = 0;
            Require(n <= 11 && code > 1, "缺少重排所需的编码表");
            for (int k = code; k > 1; k >>= 1) len++;
            Put(code, len);
            Put(d < 0 ? d - 1 : d, n);
        }
        internal void Flush() { if (count > 0) Put(255, 8 - count); }
    }

    // Only DC differences at new row boundaries need recoding. Transfer AC
    // bits unchanged; do not interpolate or synthesize any missing pixels.
    internal byte[] Extract(bool keepRatio, out int x, out int width, out int height)
    {
        int w = header.Width, h = header.Height;
        height = CompleteHeight / unitH * unitH;
        width = w;
        x = 0;
        Require(height >= 480 && height >= h * 0.60 && w >= 640 && height < h, "完整区域不足，需重取原片");
        if (keepRatio)
        {
            int originalHeight = height;
            while (height > 0 && (long)height * w % (h * unitW) != 0) height -= unitH;
            if (height >= originalHeight * 0.97) width = height * w / h;
            else
            {
                height = originalHeight;
                width = (int)Math.Round((double)height * w / (h * unitW)) * unitW;
            }
            Require(width >= 320 && width <= w);
            x = (w - width) / (2 * unitW) * unitW;
        }
        int first = Math.Min(header.TablesStart, Math.Min(header.Frame, header.Huffman[0]));
        using var s = new MemoryStream();
        s.WriteByte(255); s.WriteByte(216);
        s.Write(source, first, header.Frame + 5 - first);
        s.WriteByte((byte)(height >> 8)); s.WriteByte((byte)height);
        s.WriteByte((byte)(width >> 8)); s.WriteByte((byte)width);
        s.Write(source, header.Frame + 9, start - header.Frame - 9);
        var writer = new Writer(s);
        Walk(height, writer, x / unitW, (x + width + unitW - 1) / unitW);
        writer.Flush();
        s.WriteByte(255); s.WriteByte(217);
        return s.ToArray();
    }
}
