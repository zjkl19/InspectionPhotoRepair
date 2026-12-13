using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;

namespace InspectionPhotoRepair;

public partial class App : Application
{
    internal static string VersionLabel { get; } = "v" + typeof(App).Assembly.GetName().Version.ToString(3);
    internal static string Copyright { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>().Copyright;

    internal static void OpenReleasePage(Window owner, UpdateSettings updates)
    {
        try { Process.Start(new ProcessStartInfo(updates.ReleasePage) { UseShellExecute = true }); }
        catch (Win32Exception)
        {
            MessageBox.Show(owner, "无法启动浏览器，请访问：" + updates.ReleasePage, "查看正式版");
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        if (e.Args.Length > 0) window.Loaded += async (_, _) => await window.ImportAsync(e.Args);
        window.Show();
    }
}
