using System;
using System.Collections.Generic;
using System.IO;

namespace InspectionPhotoRepair.Core;

// Segment boundaries are used instead of searching Exif data for FF D8/FF D9.
internal sealed class JpegHeader
{
    internal const int MaxPixels = 64_000_000;
    internal int Width, Height, Frame, FrameType, Scan, End, TablesStart;
    internal bool Restart;
    internal readonly List<int> Huffman = new();
    internal readonly List<(int Start, int Size)> Previews = new();
    internal string Size => $"{Width} × {Height}";
    internal static int Word(byte[] b, int i) => b[i] * 256 + b[i + 1];
    internal static void Require(bool test, string reason = "JPEG 结构不完整")
    {
        if (!test) throw new InvalidDataException(reason);
    }

    internal static JpegHeader Read(byte[] data)
    {
        Require(data.Length >= 4 && Word(data, 0) == 0xffd8, "不是可识别的 JPEG 文件");
        var h = new JpegHeader();
        int p = 2;
        bool afterScan = false;
        int segments = 0;
        while (p + 1 < data.Length)
        {
            if (afterScan)
            {
                if (data[p++] != 255) continue;
                while (p < data.Length && data[p] == 255) p++;
                if (p >= data.Length) break;
                int code = data[p++];
                if (code == 0 || (code >= 0xd0 && code <= 0xd7)) continue;
                if (code == 0xd9) { h.End = p; break; }
                if (h.FrameType != 0xc2 || (code != 0xda && code != 0xc4 && code != 0xdd && code != 0xfe)) break;
                p -= 2;
            }
            Require(++segments <= 1024 && data[p] == 255);
            while (p + 1 < data.Length && data[p + 1] == 255) p++;
            Require(p + 3 < data.Length);
            int mark = data[p + 1];
            if (mark == 0xd8 && !afterScan) { p += 2; continue; }
            int len = Word(data, p + 2), next = p + len + 2;
            Require(len >= 2 && next <= data.Length);
            if (mark == 0xe2 && len >= 16 && Word(data, p + 4) == 0x4d50 && Word(data, p + 6) == 0x4600)
                h.ReadMpf(data, p + 8, next);
            if (mark == 0xdb && h.TablesStart == 0) h.TablesStart = p;
            if (mark == 0xc4 && !afterScan) h.Huffman.Add(p);
            if (mark == 0xdd) h.Restart = true;
            if (mark == 0xc0 || mark == 0xc1 || mark == 0xc2)
            {
                Require(h.Frame == 0 && len >= 11 && data[p + 4] == 8 && len == 8 + 3 * data[p + 9]);
                h.FrameType = mark;
                h.Frame = p;
                h.Width = Word(data, p + 7);
                h.Height = Word(data, p + 5);
                Require(h.Width > 0 && h.Height > 0 && (long)h.Height * h.Width <= MaxPixels, "照片尺寸无效或超过 6400 万像素限制");
            }
            if (mark == 0xda)
            {
                Require(h.Frame > 0 && len >= 8 && len == 6 + 2 * data[p + 4]);
                if (!afterScan) h.Scan = p;
                afterScan = true;
            }
            p = next;
        }
        Require(h.Scan != 0 && h.TablesStart != 0, "缺少可读取的 JPEG 主图");
        return h;
    }

    // An MPF index may also describe other views or exposures. Only an explicitly
    // labelled large thumbnail of the primary view can replace damaged evidence.
    private void ReadMpf(byte[] b, int start, int stop)
    {
        bool le = Word(b, start) == 0x4949;
        if (!le && Word(b, start) != 0x4d4d) return;
        int U16(int i) => le ? b[i] + 256 * b[i + 1] : Word(b, i);
        long U32(int i) => le ? U16(i) + 65536L * U16(i + 2) : U16(i) * 65536L + U16(i + 2);
        if (U16(start + 2) != 42) return;
        long dir = start + U32(start + 4);
        if (dir < start + 8 || dir + 2 > stop) return;
        int entries = U16((int)dir);
        if (dir + 2 + 12L * entries > stop) return;
        long count = 0, at = 0, bytes = 0;
        for (int i = 0; i < entries; i++)
        {
            int tag = (int)dir + 2 + 12 * i;
            if (U16(tag) == 0xb001 && U16(tag + 2) == 4 && U32(tag + 4) == 1) count = U32(tag + 8);
            if (U16(tag) == 0xb002 && U16(tag + 2) == 7) { at = start + U32(tag + 8); bytes = U32(tag + 4); }
        }
        if (count != 2 || bytes != 32 || at < dir + 2 + 12L * entries || at + bytes > stop) return;
        int m = (int)at;
        if ((U32(m) & 0xffffff) != 0x030000 || U32(m + 8) != 0) return;
        long type = U32(m + 16) & 0xffffff, offset = start + U32(m + 24), size = U32(m + 20);
        if ((type == 0x010001 || type == 0x010002) && size > 4 && offset >= stop &&
            offset >= U32(m + 4) && offset + size <= b.Length && Word(b, (int)offset) == 0xffd8 && Word(b, (int)(offset + size - 2)) == 0xffd9)
            Previews.Add(((int)offset, (int)size));
    }
}
