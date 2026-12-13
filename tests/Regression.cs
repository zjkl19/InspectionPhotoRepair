using InspectionPhotoRepair.Core;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Threading;
using System.IO.Compression;

internal static class Regression
{
    internal static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    private static string Hash(byte[] bytes) => BitConverter.ToString(SHA256.Create().ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                Console.WriteLine("Options: --startup | --updates | --live vX.Y.Z | --ui <images> <output> | <five fixture paths>");
                return 2;
            }
            if (args[0] == "--updates")
            {
                UpdateChecks.Run().GetAwaiter().GetResult();
                return 0;
            }
            if (args[0] == "--live")
            {
                UpdateChecks.CheckLive(args[1]).GetAwaiter().GetResult();
                return 0;
            }
            if (args[0] == "--startup")
            {
                var app = new InspectionPhotoRepair.App();
                app.InitializeComponent();
                var win = new InspectionPhotoRepair.MainWindow();
                var about = new InspectionPhotoRepair.AboutWindow(win.Updates);
                var assembly = typeof(InspectionPhotoRepair.App).Assembly;
                var file = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location);
                string version = "v" + assembly.GetName().Version.ToString(3);
                Assert(win.Title.Contains(version) && win.Content != null && about.VersionText.Text == version, "startup resources");
                Assert(!string.IsNullOrWhiteSpace(file.CompanyName) && file.LegalCopyright.Contains(file.CompanyName)
                    && file.LegalCopyright.Contains("作者：林迪南")
                    && win.CopyrightText.Text == file.LegalCopyright && about.RightsText.Text == file.LegalCopyright,
                    "Copyright mismatch");
                Console.WriteLine(file.LegalCopyright);
                about.Close();
                Console.WriteLine("Initialized " + win.Title);
                win.Close();
                app.Shutdown();
                return 0;
            }
            if (args[0] == "--ui") return UiCheck.Run(args[1], args[2]);
            string[] files = Directory.GetFiles(args[0], "*.JPG").OrderBy(x => x).ToArray();
            string[] expected ={"52a2ca84a66f7d23f6b287b0e5de4b24793225c818662e0479a09b367c3a0099",
                "6cf14ec6f203ad04c52b39d65987a36056ce3606aabe00c7ae7d98a23ae8b920",
                "9214e7663af3928939027aaf7ae375846d23081e8b2eec22473b2efd04c28b25"};
            Assert(files.Length == 3, "Expected 3 originals");
            for (int i = 0; i < files.Length; i++)
            {
                var (info, output) = PhotoRepair.Analyze(File.ReadAllBytes(files[i]), true);
                Console.WriteLine($"{Path.GetFileName(files[i])}: {info.Status} {info.Size} {info.Detail}");
                Assert(output != null, info.Detail);
                Console.WriteLine(Hash(output));
                Assert(Hash(output) == expected[i], "Incorrect report image");
                Assert(PhotoRepair.Analyze(output, true).Info.State == State.Normal, "not idempotent");
            }
            var wide = PhotoRepair.Analyze(File.ReadAllBytes(files[1]), false);
            Assert(Hash(wide.Data) == "3f1fcb0728626f0ccc6340d4335d9777fc7b66fd6934abfb4c6dace716f6a05c", "wrong full width");
            var old = PhotoRepair.Analyze(File.ReadAllBytes(args[1]), true);
            Console.WriteLine("2773: " + old.Info.Detail);
            Assert(old.Info.State == State.Embedded, "Expected 2773 recovery");
            foreach (string path in args.Skip(2))
            {
                var issues = new List<string>();
                var sources = PhotoSource.Discover(new[] { path }, issues, default);
                Assert(issues.Count == 0, string.Join("; ", issues));
                var rows = sources.Select(f => PhotoRow.Scan(f, true, default)).ToArray();
                foreach (var row in rows.Where(r => r.Info.State != State.Normal))
                    Console.WriteLine(row.Name + " " + row.Info.Status + " " + row.Info.Detail);
                Console.WriteLine(Path.GetFileName(path) + ": " + string.Join(", ", rows.GroupBy(r => r.Info.State).Select(g => g.Key + " " + g.Count())));
                Assert(rows.All(r => r.CanExport && r.Thumbnail != null), "image unavailable");
                if (path == args[2])
                {
                    Assert(rows.Length == 3 && rows.All(r => r.Selected), "rar mismatch");
                    var folder = Directory.CreateDirectory(Path.Combine("artifacts", "test-" + Guid.NewGuid().ToString("N"))).FullName;
                    var zip = Path.Combine(folder, "repair.zip");
                    PhotoBatch.Export(zip, rows, (_, _) => { }, default);
                    Console.WriteLine("package: " + zip);
                    ZipFile.ExtractToDirectory(zip, Path.Combine(folder, "photos"));
                    var again = PhotoSource.Discover(new[] { zip }, issues, default).Select(f => PhotoRow.Scan(f, true, default)).ToArray();
                    Assert(again.Length == 3 && again.All(r => r.Info.State == State.Normal), "zip roundtrip");
                    Assert(again.Select(r => r.OriginalHash.ToLowerInvariant()).SequenceEqual(expected), "zip integrity");
                    EdgeCases.Run(folder, rows, again);
                }
                else if (path == args[3]) Assert(rows.Length == 45 && rows.Count(r => r.Selected) == 1 && rows.Single(r => r.Selected).Name == "2773.JPG", "45 original pictures");
                else Assert(rows.Length == 47 && rows.All(r => !r.Selected), "47 normal pictures");
            }
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
