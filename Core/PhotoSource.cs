using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace InspectionPhotoRepair.Core;

internal sealed class PhotoSource
{
    private const int MaxFile = 64 * 1024 * 1024;
    private const int MaxItems = 10000;
    private readonly int zipIndex;
    internal string PathOnDisk { get; }
    internal string Member { get; }
    internal string Location => Member == null ? PathOnDisk : PathOnDisk + "  /  " + Member;
    internal string Name => Path.GetFileName(Member ?? PathOnDisk);
    private PhotoSource(string path, string member = null, int index = -1)
        => (PathOnDisk, Member, zipIndex) = (path, member, index);

    private static bool IsPhoto(string path) =>
        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    internal static bool ValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 240 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
           name.EndsWith(".") || name.EndsWith(" ") || name.StartsWith("._")) return false;
        string stem = name.Split('.')[0].Trim().ToUpperInvariant();
        return stem.Length > 0 && stem != "NUL" && stem != "AUX" && stem != "PRN" && stem != "CON" &&
            !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
    }

    private static bool UsablePath(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        return parts.All(ValidName) && !parts.Contains("__MACOSX");
    }

    internal static List<PhotoSource> Discover(IEnumerable<string> paths, List<string> issues, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<PhotoSource>();
        void Add(PhotoSource source)
        {
            if (!seen.Add(source.Location)) return;
            if (list.Count >= MaxItems) throw new InvalidDataException("单批最多 10000 张照片");
            list.Add(source);
        }
        void Visit(string path, bool explicitSelection)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(path))
                {
                    if (!explicitSelection && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                    foreach (string f in Directory.EnumerateFileSystemEntries(path))
                    {
                        if (list.Count >= MaxItems) throw new InvalidDataException("单批最多 10000 张照片");
                        Visit(f, false);
                    }
                    return;
                }
                if (IsPhoto(path) && ValidName(Path.GetFileName(path))) { Add(new PhotoSource(path)); return; }
                if (!explicitSelection) return;
                var found = new List<PhotoSource>();
                if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var archive = ZipFile.OpenRead(path);
                    for (int i = 0; i < archive.Entries.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var e = archive.Entries[i];
                        if (IsPhoto(e.FullName) && UsablePath(e.FullName)) found.Add(new PhotoSource(path, e.FullName, i));
                        if (found.Count > MaxItems) throw new InvalidDataException("压缩包超过 10000 张照片，请分批处理");
                    }
                }
                else if (path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                {
                    var data = Tar(path, null, token);
                    string names;
                    try { names = new UTF8Encoding(false, true).GetString(data); }
                    catch (DecoderFallbackException) { names = Encoding.Default.GetString(data); }
                    foreach (var entry in names.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!IsPhoto(entry) || !UsablePath(entry) || entry.IndexOfAny(new[] { '[', ']' }) >= 0) continue;
                        found.Add(new PhotoSource(path, entry));
                    }
                }
                else throw new InvalidDataException("请选择 JPG、JPEG、ZIP 或 RAR 文件");
                if (found.Count == 0) throw new InvalidDataException("压缩包中没有可读取的 JPG 照片，请先解压再试");
                if (found.GroupBy(f => f.Member, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                    throw new InvalidDataException("压缩包内有重复路径，请先解压并核对");
                foreach (var f in found) Add(f);
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                issues.Add(Path.GetFileName(path) + "：" + e.Message);
            }
        }
        foreach (var p in paths) Visit(Path.GetFullPath(p), true);
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal byte[] Read(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Member == null)
        {
            using var file = File.OpenRead(PathOnDisk);
            return ReadBounded(file, file.Length, token);
        }
        if (zipIndex < 0) return Tar(PathOnDisk, Member, token);
        using var zip = ZipFile.OpenRead(PathOnDisk);
        if (zipIndex >= zip.Entries.Count || zip.Entries[zipIndex].FullName != Member)
            throw new IOException("压缩包已变化，请重新导入");
        var entry = zip.Entries[zipIndex];
        using var stream = entry.Open();
        return ReadBounded(stream, entry.Length, token);
    }

    private static byte[] ReadBounded(Stream stream, long length, CancellationToken token)
    {
        if (length > MaxFile) throw new InvalidDataException("单张照片不能超过 64 MB");
        using var ms = new MemoryStream((int)Math.Max(length, 0));
        byte[] buffer = new byte[81920];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (ms.Length + n > MaxFile) throw new InvalidDataException("数据超过 64 MB");
            ms.Write(buffer, 0, n);
        }
        if (length >= 0 && ms.Length != length) throw new InvalidDataException("文件数据不完整");
        return ms.ToArray();
    }

    // Use Windows' archive reader only as a pipe. Never extract archive paths
    // onto the user's disk or launch any file from the archive.
    private static byte[] Tar(string file, string entry, CancellationToken token)
    {
        string exe = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(exe)) throw new IOException("系统不支持直接读 RAR，请先解压后选择文件夹");
        if (file.Contains("\"") || entry?.Contains("\"") == true) throw new InvalidDataException("无效路径");
        string args = entry == null ? $"-tf \"{file}\"" : $"-xOf \"{file}\" -- \"{entry}\"";
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        process.Start();
        process.StandardInput.Close();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var cancel = token.Register(Stop);
        using var abort = timeout.Token.Register(Stop);
        try
        {
            byte[] data = ReadBounded(process.StandardOutput.BaseStream, -1, token);
            process.WaitForExit();
            errors.GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || data.Length == 0 || timeout.IsCancellationRequested)
                throw new IOException("无法读取 RAR，请先手动解压后选择文件夹");
            return data;
        }
        finally { Stop(); }
    }
}
