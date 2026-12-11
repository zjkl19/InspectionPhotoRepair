using InspectionPhotoRepair.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using static Regression;

internal static class EdgeCases
{
    internal static void Run(string folder, PhotoRow[] rows, PhotoRow[] good)
    {
        byte[] b = good[0].ReadVerified(default).Original;
        var end = PhotoRepair.Analyze(b.Take(b.Length - 2).ToArray(), true);
        Assert(end.Info.State == State.Restored && end.Data.SequenceEqual(b), "missing jpeg end");
        Assert(PhotoRepair.Analyze(b.Take(b.Length - 1).ToArray(), true).Data.SequenceEqual(b), "missing last byte");
        Assert(PhotoRepair.Analyze(b.Take(3000).ToArray(), true).Data == null, "early corruption");
        var cases = Directory.CreateDirectory(Path.Combine(folder, "cases")).FullName;
        string source = Path.Combine(cases, "复核.JPG");
        string output = Path.Combine(cases, "包.zip");
        File.WriteAllBytes(source, b);
        File.WriteAllBytes(Path.Combine(cases, "坏图.jpg"), new byte[] { 255, 216, 25 });
        var found = PhotoSource.Discover(new[] { cases }, new List<string>(), default).Select(f => PhotoRow.Scan(f, true, default)).ToArray();
        Assert(found.Length == 2 && found.Count(f => f.CanExport) == 1, "mixed input");
        var ok = found.Single(f => f.CanExport);
        foreach (var f in found) f.Selected = true;
        Assert(found.Count(f => f.Selected) == 1, "unrecoverable selected");
        PhotoBatch.Export(output, found, (_, _) => { }, default);
        using (var zip = ZipFile.OpenRead(output)) Assert(zip.Entries.Single().FullName == "复核.JPG", "bad file leaked");
        void MustFail(PhotoRow[] input, string path, CancellationToken token)
        {
            bool rejected = false;
            try { PhotoBatch.Export(path, input, (_, _) => { }, token); }
            catch (Exception e) when (e is IOException or OperationCanceledException) { rejected = true; }
            Assert(rejected && Directory.GetFiles(cases, "*.tmp").Length == 0, "partial archive");
        }
        good[0].Selected = true;
        MustFail(new[] { rows[0], good[0] }, Path.Combine(cases, "duplicate.zip"), default);
        MustFail(found, output, default);
        MustFail(found, Path.Combine(cases, "cancelled.zip"), new CancellationToken(true));
        File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
        MustFail(found, Path.Combine(cases, "changed.zip"), default);
        Assert(File.ReadAllBytes(source).Length == 3 && Directory.GetFiles(cases, "*.zip").Length == 1, "overwrite");
        using (var zip = ZipFile.Open(Path.Combine(cases, "unsafe.zip"), ZipArchiveMode.Create))
        {
            foreach (string n in new[] { "../escape.JPG", "/absolute.jpg", "C:/wrong.JPG", "a/x.JPG", "b/x.JPG" })
                zip.CreateEntry(n);
        }
        Assert(PhotoSource.Discover(new[] { Path.Combine(cases, "unsafe.zip") }, new List<string>(), default).Count == 2, "unsafe zip paths");
        Console.WriteLine("Edge cases passed");
    }
}
