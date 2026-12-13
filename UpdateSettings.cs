using InspectionPhotoRepair.Core;
using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace InspectionPhotoRepair;

internal sealed class UpdateSettings : INotifyPropertyChanged, IDisposable
{
    private readonly string file;
    private readonly HttpClient client;
    private readonly Version current;
    private CancellationTokenSource active;
    private bool automatic, enabled, disposed;

    internal UpdateSettings(string settingsFolder = null, HttpMessageHandler handler = null)
    {
        current = new Version(typeof(App).Assembly.GetName().Version.ToString(3));
        client = ReleaseFeed.CreateClient(handler);
        file = Path.Combine(settingsFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InspectionPhotoRepair"), "auto-check.txt");
        try
        {
            if (!bool.TryParse(File.ReadAllText(file), out enabled))
                PreferenceError = "更新设置无效，已暂停自动检查。";
        }
        catch (FileNotFoundException) { enabled = true; }
        catch (DirectoryNotFoundException) { enabled = true; }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            PreferenceError = "无法读取更新设置，已暂停自动检查。";
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public bool AutoCheck
    {
        get => enabled;
        set
        {
            if (value == enabled) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, value.ToString());
                PreferenceError = "";
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                PreferenceError = "无法保存更新设置，本次选择仅在此窗口有效。";
            }
            enabled = value;
            if (!value && automatic) active?.Cancel();
            Refresh();
        }
    }

    public string PreferenceError { get; private set; } = "";
    public string Status { get; private set; } = "尚未检查更新";
    public bool CanCheck => active == null && !disposed;
    public Version NewVersion { get; private set; }
    public bool Available => NewVersion != null;
    public bool ShowNotice { get; private set; }
    internal string ReleasePage => ReleaseFeed.Releases + (Available ? "tag/v" + NewVersion : "latest");

    internal void Dismiss()
    {
        ShowNotice = false;
        Refresh();
    }

    internal async Task CheckAsync(bool onStartup)
    {
        if (!CanCheck || (onStartup && !AutoCheck)) return;
        using var request = new CancellationTokenSource();
        active = request;
        automatic = onStartup;
        Status = "正在检查 GitHub 正式版…";
        Refresh();
        try
        {
            // Keep proxy discovery, TLS and parsing off the WPF dispatcher too.
            var latest = await Task.Run(() => ReleaseFeed.LatestAsync(client, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            NewVersion = latest > current ? latest : null;
            ShowNotice = Available;
            Status = Available ? $"发现新版本 v{latest}" : "已是最新正式版";
        }
        catch (OperationCanceledException)
        {
            Status = request.IsCancellationRequested ? "已取消自动检查" : "检查超时，请稍后再试。";
        }
        catch (ReleaseFeed.RateLimitException)
        {
            Status = "GitHub 暂时限制了请求，请稍后再试。";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status = ex is InvalidDataException or System.Runtime.Serialization.SerializationException
                ? "发布信息格式异常，请前往 GitHub 核对。"
                : "检查失败，请检查网络或稍后再试。";
        }
        finally
        {
            active = null;
            automatic = false;
            if (!disposed) Refresh();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        active?.Cancel();
        client.Dispose();
    }
}
