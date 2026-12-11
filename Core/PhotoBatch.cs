using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace InspectionPhotoRepair.Core;

internal sealed class PhotoRow : INotifyPropertyChanged
{
    internal PhotoSource Source { get; }
    internal bool KeepRatio { get; }
    public string Name => Source.Name;
    public string Location => Source.Location;
    public Result Info { get; }
    public string OriginalHash { get; }
    public string OutputHash { get; }
    public BitmapSource Thumbnail { get; }
    public bool CanExport => Info.State != State.Failed;
    public string Resolution => CanExport ? Info.Size : "未生成副本";
    public string Color => Info.State switch
    {
        State.Normal => "#536880",
        State.Partial => "#A55509",
        State.Failed => "#B02232",
        _ => "#007364"
    };
    private bool selected;
    public bool Selected
    {
        get => selected;
        set
        {
            if (!CanExport || selected == value) return;
            selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }
    public event PropertyChangedEventHandler PropertyChanged;
    private PhotoRow(PhotoSource source, bool ratio, Result info, string original, string output, BitmapSource thumbnail)
    {
        Source = source;
        KeepRatio = ratio;
        Info = info;
        OriginalHash = original;
        OutputHash = output;
        Thumbnail = thumbnail;
        selected = info.Repaired;
    }
    internal static string Hash(byte[] data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }
    internal static PhotoRow Scan(PhotoSource source, bool keepRatio, CancellationToken token)
    {
        string hash = null;
        try
        {
            byte[] b = source.Read(token);
            hash = Hash(b);
            var (info, data) = PhotoRepair.Analyze(b, keepRatio);
            token.ThrowIfCancellationRequested();
            string output = data == null ? null : ReferenceEquals(data, b) ? hash : Hash(data);
            return new PhotoRow(source, keepRatio, info, hash, output, PhotoRepair.Display(data ?? b, 80));
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            return new PhotoRow(source, keepRatio, Result.Failure(e.Message), hash, null, null);
        }
    }
    internal (byte[] Original, byte[] Output) ReadVerified(CancellationToken token)
    {
        byte[] b = Source.Read(token);
        if (Hash(b) != OriginalHash) throw new IOException(Name + " 已修改，请重新检测。");
        if (!CanExport) return (b, null);
        if (!Info.Repaired) return (b, b);
        var output = PhotoRepair.Analyze(b, KeepRatio).Data;
        if (output == null || Hash(output) != OutputHash) throw new IOException(Name + " 修复结果不一致，请重新检测。");
        return (b, output);
    }
}

internal static class PhotoBatch
{
    public static string Conflict(IEnumerable<PhotoRow> rows) =>
        rows.Where(r => r.Selected).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1)?.Key;

    private static string Csv(string value)
    {
        string s = (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
        if ("=+@-".Contains(s.TrimStart().FirstOrDefault()) || s.StartsWith("\t")) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    internal static void WriteManifest(string path, IEnumerable<PhotoRow> rows)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.WriteLine("文件名,处理结果,原尺寸,输出尺寸,已勾选,情况说明,原始SHA256,副本SHA256,来源");
        foreach (var r in rows)
            writer.WriteLine(string.Join(",", new[]{r.Name,r.Info.Status,r.Info.SourceSize,r.Info.Size,
                r.Selected?"是":"否",r.Info.Detail,r.OriginalHash,r.OutputHash,r.Location}.Select(Csv)));
    }

    internal static void Export(string zipPath, PhotoRow[] rows, Action<int, string> progress, CancellationToken token)
    {
        var selected = rows.Where(r => r.Selected).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("尚未勾选照片");
        string conflict = Conflict(rows);
        if (conflict != null) throw new IOException(conflict + " 重名，请核对后只勾选一张。");
        string csv = Path.Combine(Path.GetDirectoryName(zipPath), Path.GetFileNameWithoutExtension(zipPath) + "-清单.csv");
        if (File.Exists(zipPath) || File.Exists(csv)) throw new IOException("目标文件或同名清单已存在，请更换文件名。");
        string tmp = Path.Combine(Path.GetDirectoryName(zipPath), Guid.NewGuid().ToString("N"));
        string tempZip = tmp + ".zip.tmp", tempCsv = tmp + ".csv.tmp";
        try
        {
            using (var file = new FileStream(tempZip, FileMode.CreateNew, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, false, Encoding.UTF8))
            {
                for (int i = 0; i < selected.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = selected[i];
                    progress(i, row.Name);
                    var data = row.ReadVerified(token).Output;
                    if (!PhotoSource.ValidName(row.Name) || data == null) throw new IOException("无法导出 " + row.Name);
                    var entry = zip.CreateEntry(row.Name, CompressionLevel.NoCompression);
                    using var target = entry.Open();
                    target.Write(data, 0, data.Length);
                }
            }
            using (var zip = ZipFile.OpenRead(tempZip))
            using (var sha = SHA256.Create())
            {
                if (zip.Entries.Count != selected.Length) throw new IOException("打包数量校验失败");
                for (int i = 0; i < selected.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = selected[i];
                    var entry = zip.Entries[i];
                    progress(selected.Length + i, row.Name);
                    using var stream = entry.Open();
                    if (entry.FullName != row.Name || BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != row.OutputHash)
                        throw new IOException(row.Name + " 打包回读校验失败");
                }
            }
            WriteManifest(tempCsv, rows);
            token.ThrowIfCancellationRequested();
            File.Move(tempCsv, csv);
            try { File.Move(tempZip, zipPath); }
            catch { File.Delete(csv); throw; }
        }
        finally
        {
            File.Delete(tempZip);
            File.Delete(tempCsv);
        }
    }
}
