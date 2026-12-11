using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using static InspectionPhotoRepair.Core.JpegHeader;

namespace InspectionPhotoRepair.Core;

internal enum State { Normal, Embedded, Partial, Restored, Failed }

internal sealed class Result
{
    public State State { get; }
    public string Size { get; }
    public string SourceSize { get; }
    public string Detail { get; }
    public bool Repaired => State is State.Embedded or State.Partial or State.Restored;
    public string Status => State switch
    {
        State.Normal => "正常",
        State.Embedded => "相机预览",
        State.Partial => "局部恢复",
        State.Restored => "完整恢复",
        _ => "需重取"
    };
    internal Result(State state, string source, string size, string detail)
        => (State, SourceSize, Size, Detail) = (state, source, size, detail);
    internal static Result Failure(string reason, string size = "未知") => new(State.Failed, size, "无", reason);
}

internal static class PhotoRepair
{
    private static bool Expected(Exception ex) =>
        ex is IOException or InvalidDataException or FormatException or ArgumentException
              or NotSupportedException or InvalidOperationException or COMException or OverflowException;

    private static void VerifyPixels(byte[] b, JpegHeader h)
    {
        using var ms = new MemoryStream(b, false);
        var img = new JpegBitmapDecoder(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand).Frames[0];
        Require(img.PixelWidth == h.Width && img.PixelHeight == h.Height, "解码尺寸不一致");
        int stride = (img.PixelWidth * img.Format.BitsPerPixel + 7) / 8;
        var stripe = new byte[stride * Math.Min(h.Height, 64)];
        for (int y = 0; y < h.Height; y += 64)
            img.CopyPixels(new System.Windows.Int32Rect(0, y, h.Width, Math.Min(64, h.Height - y)), stripe, stride, 0);
    }

    internal static BitmapSource Display(byte[] bytes, int maxSize = 1800)
    {
        try
        {
            var h = Read(bytes);
            using var stream = new MemoryStream(bytes, false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (h.Width >= h.Height) image.DecodePixelWidth = Math.Min(h.Width, maxSize);
            else image.DecodePixelHeight = Math.Min(h.Height, maxSize);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (Expected(e)) { return null; }
    }

    private static JpegHeader Validate(byte[] data)
    {
        var h = Read(data);
        Require(h.End == data.Length && BaselineScan.Supports(data, h) && new BaselineScan(data, h).Complete,
            "恢复后校验失败");
        VerifyPixels(data, h);
        return h;
    }

    internal static (Result Info, byte[] Data) Analyze(byte[] bytes, bool keepRatio)
    {
        JpegHeader h = null;
        try
        {
            h = Read(bytes);
            BaselineScan scan = null;
            string problem;
            try
            {
                if (BaselineScan.Supports(bytes, h)) scan = new BaselineScan(bytes, h);
                if (h.End > 0 && (scan == null || scan.Complete))
                {
                    VerifyPixels(bytes, h);
                    return (new Result(State.Normal, h.Size, h.Size, scan == null ?
                        "JPEG 结构和系统解码通过。该编码未进行逐块校验。" : "逐块校验和解码通过，保留原文件。"), bytes);
                }
                if (scan?.Complete == true && h.End == 0)
                {
                    byte[] closed = new byte[bytes.Length + (bytes[bytes.Length - 1] == 255 ? 1 : 2)];
                    Buffer.BlockCopy(bytes, 0, closed, 0, bytes.Length);
                    closed[closed.Length - 2] = 255;
                    closed[closed.Length - 1] = 217;
                    Validate(closed);
                    return (new Result(State.Restored, h.Size, h.Size, "主图数据完整，仅补齐 JPEG 结束标记。"), closed);
                }
                problem = scan?.Problem ?? "JPEG 结束标记或编码异常";
            }
            catch (Exception e) when (Expected(e)) { problem = e.Message; }

            foreach (var entry in h.Previews)
            {
                try
                {
                    byte[] preview = new byte[entry.Size];
                    Buffer.BlockCopy(bytes, entry.Start, preview, 0, entry.Size);
                    var p = Validate(preview);
                    // Some Canon MPF previews wrap a complete standalone JPEG in
                    // an APP1 prefix. Keep the inner stream for legacy readers.
                    int inner = p.TablesStart - 2;
                    if (inner > 0 && Word(preview, inner) == 0xffd8 && inner < p.Frame && inner < p.Huffman[0])
                    {
                        byte[] plain = new byte[preview.Length - inner];
                        Buffer.BlockCopy(preview, inner, plain, 0, plain.Length);
                        p = Validate(plain);
                        preview = plain;
                    }
                    if (Math.Min(p.Width, p.Height) < 480 || Math.Max(p.Width, p.Height) < 800 ||
                        Math.Abs((double)p.Width * h.Height / (p.Height * h.Width) - 1) > 0.02) continue;
                    return (new Result(State.Embedded, h.Size, p.Size,
                        problem + "。已提取原片内的相机预览，分辨率低于原片。"), preview);
                }
                catch (Exception e) when (Expected(e)) { /* A damaged preview is not a valid fallback. */ }
            }
            if (scan != null && !scan.Complete && scan.CompleteHeight < h.Height &&
                scan.CompleteHeight >= Math.Max(480, h.Height * 0.6) && h.Width >= 640)
            {
                var cropped = scan.Extract(keepRatio, out int x, out int w, out int y);
                var size = Validate(cropped).Size;
                string removal = $"底部 {h.Height - y} 像素" + (w < h.Width ? $"，左侧 {x}、右侧 {h.Width - w - x} 像素" : "");
                return (new Result(State.Partial, h.Size, size,
                    $"{problem}。已裁去{removal}。请核对病害是否完整。"), cropped);
            }
            return (Result.Failure(problem + "。无可靠的完整预览或足够的有效区域。", h.Size), null);
        }
        catch (Exception e) when (Expected(e)) { return (Result.Failure(e.Message, h?.Size ?? "未知"), null); }
    }
}
