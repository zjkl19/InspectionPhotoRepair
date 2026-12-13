using InspectionPhotoRepair.Core;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InspectionPhotoRepair;

public partial class MainWindow : Window
{
    private readonly List<PhotoRow> rows = new();
    private readonly List<string> paths = new();
    private CancellationTokenSource work, preview;
    private readonly SemaphoreSlim previewGate = new(1, 1);
    private string lastFolder;
    private bool bulk, ready, closing;
    private int preferredMode = 1;

    internal UpdateSettings Updates { get; }

    public MainWindow() : this(new UpdateSettings()) { }

    internal MainWindow(UpdateSettings updates)
    {
        InitializeComponent();
        Updates = updates;
        AutoCheck.DataContext = UpdateNotice.DataContext = updates;
        ContentRendered += OnFirstRender;
        Closed += (_, _) => Updates.Dispose();
        VersionLabel.Text = App.VersionLabel;
        CopyrightText.Text = App.Copyright;
        Title += " " + VersionLabel.Text;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 12);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        PreviewDragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        ready = true;
        UpdateList();
    }

    private async void OnFirstRender(object sender, EventArgs e)
    {
        ContentRendered -= OnFirstRender;
        await Updates.CheckAsync(onStartup: true);
    }

    private void DismissNotice(object sender, RoutedEventArgs e) => Updates.Dismiss();
    private void OpenRelease(object sender, RoutedEventArgs e) => App.OpenReleasePage(this, Updates);

    private static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void Message(string text) => MessageBox.Show(this, text, "巡检照片修复", MessageBoxButton.OK, MessageBoxImage.Information);
    private void OnDrag(object sender, DragEventArgs e)
    {
        bool accept = work == null && e.Data.GetDataPresent(DataFormats.FileDrop);
        DropOverlay.Visibility = ShowWhen(accept);
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] names) await ImportAsync(names);
    }
    private async void SelectFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "选择 JPEG 照片或压缩包",
            Filter = "照片和压缩包|*.jpg;*.jpeg;*.zip;*.rar|JPEG 照片|*.jpg;*.jpeg|压缩包|*.zip;*.rar"
        };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileNames);
    }
    private async void SelectFolder(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择照片目录（包含子文件夹）",
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) await ImportAsync(new[] { dialog.SelectedPath });
    }

    private async Task RunAsync(string label, Func<CancellationToken, IProgress<(int, int, string)>, Task> action)
    {
        if (work != null) return;
        using var cts = work = new CancellationTokenSource();
        Status.Text = label;
        Progress.IsIndeterminate = true;
        Progress.Visibility = CancelWork.Visibility = Visibility.Visible;
        OpenFolder.Visibility = Visibility.Collapsed;
        HeaderInputs.IsEnabled = EmptyTools.IsEnabled = ExportTools.IsEnabled = Workspace.IsEnabled = false;
        var report = new Progress<(int done, int total, string text)>(step =>
        {
            if (work != cts) return;
            Progress.IsIndeterminate = false;
            Progress.Maximum = step.total;
            Progress.Value = step.done;
            Status.Text = $"{label}    {step.done} / {step.total}    {step.text}";
        });
        try { await action(cts.Token, report); }
        catch (OperationCanceledException) { Status.Text = "已取消"; }
        catch (Exception ex)
        {
            Status.Text = "未完成：" + ex.Message;
            if (!closing) Message(Status.Text);
        }
        finally
        {
            work = null;
            Progress.Visibility = CancelWork.Visibility = Visibility.Collapsed;
            HeaderInputs.IsEnabled = EmptyTools.IsEnabled = ExportTools.IsEnabled = Workspace.IsEnabled = true;
            OpenFolder.Visibility = ShowWhen(lastFolder != null);
            if (closing) _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    internal async Task ImportAsync(string[] files, bool replace = false)
    {
        await RunAsync("正在检测", async (token, progress) =>
        {
            var issues = new List<string>();
            var existing = new HashSet<string>(rows.Select(r => r.Location), StringComparer.OrdinalIgnoreCase);
            var full = new HashSet<string>(rows.Where(r => !r.KeepRatio).Select(r => r.Location), StringComparer.OrdinalIgnoreCase);
            var found = await Task.Run(() =>
            {
                var sources = PhotoSource.Discover(files, issues, token).Where(s => replace || !existing.Contains(s.Location)).ToArray();
                var scanned = new List<PhotoRow>();
                for (int i = 0; i < sources.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var source = sources[i];
                    progress.Report((i + 1, sources.Length, source.Name));
                    scanned.Add(PhotoRow.Scan(source, !full.Contains(source.Location), token));
                }
                return scanned;
            }, token);
            token.ThrowIfCancellationRequested();
            if (replace) ResetRows();
            if (found.Count > 0)
            {
                foreach (var r in found) { rows.Add(r); r.PropertyChanged += OnChecked; }
                paths.AddRange(files.Where(f => !paths.Contains(f, StringComparer.OrdinalIgnoreCase)));
                Query.Clear();
                AllTab.IsChecked = true;
                UpdateList(found.FirstOrDefault(r => r.Info.State != State.Normal) ?? found[0]);
                Status.Text = $"检测 {rows.Count}，恢复 {rows.Count(r => r.Info.Repaired)}，需重取 {rows.Count(r => !r.CanExport)}";
            }
            else
            {
                UpdateList();
                Status.Text = "没有新的 JPG 或 JPEG 照片";
            }
            if (issues.Count != 0)
            {
                Status.Text += $"；{issues.Count} 个来源未读入";
                Message(string.Join(Environment.NewLine, issues.Take(6)));
            }
        });
    }

    private void ResetRows()
    {
        foreach (var row in rows) row.PropertyChanged -= OnChecked;
        rows.Clear();
        paths.Clear();
    }
    private void Clear(object sender, RoutedEventArgs e)
    {
        ResetRows();
        Query.Clear();
        AllTab.IsChecked = true;
        UpdateList();
        Status.Text = "就绪";
        OpenFolder.Visibility = Visibility.Collapsed;
        lastFolder = null;
    }
    private async void Rescan(object sender, RoutedEventArgs e) => await ImportAsync(paths.ToArray(), true);
    private void Stop(object sender, RoutedEventArgs e) => work?.Cancel();
    private void WindowClosing(object sender, CancelEventArgs e)
    {
        closing = true;
        preview?.Cancel();
        if (work != null) { e.Cancel = true; work.Cancel(); }
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (ready) UpdateList();
    }
    private void ResetQuery(object sender, RoutedEventArgs e) => Query.Clear();
    private void UpdateList(PhotoRow preferred = null)
    {
        preferred ??= List.SelectedItem as PhotoRow;
        bool any = rows.Count > 0;
        Empty.Visibility = AutoCheck.Visibility = ShowWhen(!any);
        Workspace.Visibility = HeaderInputs.Visibility = ExportTools.Visibility = ShowWhen(any);
        AllTab.Content = "全部 " + rows.Count;
        FixedTab.Content = "已恢复 " + rows.Count(r => r.Info.Repaired);
        OkTab.Content = "正常 " + rows.Count(r => r.Info.State == State.Normal);
        FailedTab.Content = "需重取 " + rows.Count(r => !r.CanExport);
        SearchHint.Visibility = ShowWhen(Query.Text.Length == 0);
        ResetSearch.Visibility = ShowWhen(Query.Text.Length != 0);
        var filtered = rows.Where(r =>
            (AllTab.IsChecked == true || (FixedTab.IsChecked == true && r.Info.Repaired) ||
            (OkTab.IsChecked == true && r.Info.State == State.Normal) || (FailedTab.IsChecked == true && !r.CanExport)) &&
            r.Name.IndexOf(Query.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        List.ItemsSource = filtered;
        NoResults.Visibility = ShowWhen(filtered.Count == 0);
        List.SelectedItem = filtered.Contains(preferred) ? preferred : filtered.FirstOrDefault();
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        UpdateCount();
    }
    private void UpdateCount()
    {
        int count = rows.Count(r => r.Selected);
        var available = List.Items.Cast<PhotoRow>().Where(r => r.CanExport).ToList();
        SelectVisible.IsEnabled = available.Count > 0;
        SelectVisible.IsChecked = available.Count > 0 && available.All(r => r.Selected);
        SelectedSummary.Text = rows.Count == 0 ? "" : $"已选 {count} 张";
        SelectedSummary.Margin = new Thickness(0, 0, rows.Count == 0 ? 0 : 14, 0);
        Package.Content = $"导出 ZIP ({count})";
        Package.IsEnabled = count > 0;
    }
    private void OnChecked(object sender, PropertyChangedEventArgs e) { if (!bulk) UpdateCount(); }
    private void ToggleVisible(object sender, RoutedEventArgs e)
    {
        bulk = true;
        foreach (PhotoRow row in List.Items) row.Selected = SelectVisible.IsChecked == true;
        bulk = false;
        UpdateCount();
    }
    private void SelectFixed(object sender, RoutedEventArgs e)
    {
        bulk = true;
        foreach (var row in rows) row.Selected = row.Info.Repaired;
        bulk = false;
        UpdateCount();
    }

    private async void ToggleWidth(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not PhotoRow current || current.Info.State != State.Partial) return;
        bool ratio = Wide.IsChecked != true;
        await RunAsync("正在核对可用区域", async (token, _) =>
        {
            var replacement = await Task.Run(() => PhotoRow.Scan(current.Source, ratio, token), token);
            token.ThrowIfCancellationRequested();
            if (current.OriginalHash != replacement.OriginalHash || replacement.Info.State != State.Partial)
                throw new IOException("来源变化或无法按所选比例恢复，请重新检测。");
            replacement.Selected = current.Selected;
            current.PropertyChanged -= OnChecked;
            replacement.PropertyChanged += OnChecked;
            rows[rows.IndexOf(current)] = replacement;
            UpdateList(replacement);
            Status.Text = ratio ? "已按原片比例提取" : "已保留有效区域全宽";
        });
        if (List.SelectedItem is PhotoRow row) Wide.IsChecked = !row.KeepRatio;
    }

    internal Task PreviewReady { get; private set; } = Task.CompletedTask;
    private void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        preview?.Cancel();
        BeforeImage.Source = AfterImage.Source = null;
        Detail.Visibility = Visibility.Collapsed;
        if (List.SelectedItem is not PhotoRow row) return;
        Detail.DataContext = row;
        Detail.Visibility = Visibility.Visible;
        Wide.Visibility = ShowWhen(row.Info.State == State.Partial);
        Wide.IsChecked = !row.KeepRatio;
        Dimensions.Text = row.Info.Repaired ? $"{row.Info.SourceSize}  →  {row.Info.Size}" : row.Info.SourceSize;
        AfterTab.IsEnabled = BothTab.IsEnabled = row.Info.Repaired;
        BeforeHint.Text = AfterHint.Text = "正在读取…";
        BeforeHint.Visibility = AfterHint.Visibility = Visibility.Visible;
        Enlarge.IsEnabled = false;
        ready = false;
        if (!row.Info.Repaired || preferredMode == 0) BeforeTab.IsChecked = true;
        else if (preferredMode == 2) BothTab.IsChecked = true;
        else AfterTab.IsChecked = true;
        ready = true;
        SetMode();
        PreviewReady = LoadPreview(row);
    }

    private async Task LoadPreview(PhotoRow row)
    {
        using var cts = preview = new CancellationTokenSource();
        var token = cts.Token;
        try
        {
            await previewGate.WaitAsync(token);
            try
            {
                var pair = await Task.Run(() =>
                {
                    var bytes = row.ReadVerified(token);
                    token.ThrowIfCancellationRequested();
                    var original = PhotoRepair.Display(bytes.Original);
                    token.ThrowIfCancellationRequested();
                    return (original, repaired: row.Info.Repaired ? PhotoRepair.Display(bytes.Output) : null);
                }, token);
                token.ThrowIfCancellationRequested();
                BeforeImage.Source = pair.original;
                AfterImage.Source = pair.repaired;
                BeforeHint.Text = "原片无法预览";
                AfterHint.Text = "修复结果无法预览";
                BeforeHint.Visibility = ShowWhen(pair.original == null);
                AfterHint.Visibility = ShowWhen(pair.repaired == null);
                SetMode();
            }
            finally { previewGate.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                BeforeHint.Text = AfterHint.Text = "无法预览";
                Status.Text = ex.Message;
            }
        }
        finally { if (preview == cts) preview = null; }
    }
    private void SwitchMode(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        preferredMode = sender == BeforeTab ? 0 : sender == AfterTab ? 1 : 2;
        SetMode();
    }
    private void SetMode()
    {
        bool before = AfterTab.IsChecked != true, after = BeforeTab.IsChecked != true;
        BeforeColumn.Width = new GridLength(before ? 1 : 0, GridUnitType.Star);
        AfterColumn.Width = new GridLength(after ? 1 : 0, GridUnitType.Star);
        BeforeHost.Visibility = ShowWhen(before);
        AfterHost.Visibility = ShowWhen(after);
        Enlarge.IsEnabled = before && BeforeImage.Source != null || after && AfterImage.Source != null;
    }

    private void OnPhotoClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Zoom(BeforeHost.IsMouseOver ? BeforeImage.Source : AfterImage.Source);
    }
    private void LargeView(object sender, RoutedEventArgs e) =>
        Zoom(BeforeTab.IsChecked == true ? BeforeImage.Source : AfterImage.Source ?? BeforeImage.Source);
    private void Zoom(ImageSource image)
    {
        if (image == null) return;
        var picture = new Image { Source = image, Stretch = Stretch.Uniform };
        var scroll = new ScrollViewer
        {
            Content = picture,
            Background = new SolidColorBrush(Color.FromRgb(32, 36, 38)),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var zoom = new Window
        {
            Owner = this,
            Title = Title + "   ·   " + ((PhotoRow)List.SelectedItem).Name +
            (image == BeforeImage.Source ? "   原片" : "   修复后"),
            Content = scroll,
            Width = SystemParameters.WorkArea.Width * 0.9,
            Height = SystemParameters.WorkArea.Height * 0.88,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        double factor = 1;
        void Resize()
        {
            picture.Width = Math.Max(1, scroll.ActualWidth - 20) * factor;
            picture.Height = Math.Max(1, scroll.ActualHeight - 20) * factor;
        }
        scroll.SizeChanged += (_, _) => Resize();
        scroll.PreviewMouseWheel += (_, e) =>
        {
            var point = e.GetPosition(scroll);
            double old = factor;
            factor = Math.Min(5, Math.Max(1, factor * (e.Delta > 0 ? 1.2 : 1 / 1.2)));
            Resize();
            scroll.ScrollToHorizontalOffset((scroll.HorizontalOffset + point.X) * factor / old - point.X);
            scroll.ScrollToVerticalOffset((scroll.VerticalOffset + point.Y) * factor / old - point.Y);
            e.Handled = true;
        };
        zoom.KeyDown += (_, e) => { if (e.Key == Key.Escape) zoom.Close(); };
        zoom.ShowDialog();
    }

    private string PickOutput(bool zip)
    {
        string stem = paths.Count == 1 ? Path.GetFileNameWithoutExtension(paths[0].TrimEnd('\\')) : "巡检";
        if (string.IsNullOrWhiteSpace(stem) || stem.Length > 80) stem = "巡检";
        string ext = zip ? ".zip" : ".csv";
        var dialog = new SaveFileDialog
        {
            Title = zip ? "另存照片包及同名检测清单" : "另存检测清单",
            FileName = stem + (zip ? "-修复照片" : "-检测清单") + ext,
            DefaultExt = ext,
            OverwritePrompt = false,
            Filter = zip ? "ZIP 压缩包|*.zip" : "CSV 检测清单|*.csv"
        };
        while (dialog.ShowDialog(this) == true)
        {
            string file = dialog.FileName;
            if (!file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { Message("文件扩展名应为 " + ext); continue; }
            if (!File.Exists(file) && (!zip || !File.Exists(file.Substring(0, file.Length - 4) + "-清单.csv"))) return file;
            Message("文件或同名清单已经存在，请换一个名称。");
        }
        return null;
    }
    private async void SavePackage(object sender, RoutedEventArgs e)
    {
        string conflict = PhotoBatch.Conflict(rows);
        if (conflict != null) { Message(conflict + " 来自多个位置，请按文件名搜索并只勾选一张。"); return; }
        var path = PickOutput(true);
        if (path == null) return;
        int count = rows.Count(r => r.Selected);
        await RunAsync("正在打包与校验", async (token, p) =>
        {
            var batch = rows.ToArray();
            await Task.Run(() => PhotoBatch.Export(path, batch, (i, name) => p.Report((i + 1, count * 2, (i < count ? "写入 " : "回读 ") + name)), token), token);
            lastFolder = Path.GetDirectoryName(path);
            Status.Text = $"已导出并回读 {count} 张照片，另存检测清单。" + path;
        });
    }
    private void SaveList(object sender, RoutedEventArgs e)
    {
        var file = PickOutput(false);
        if (file == null) return;
        try
        {
            PhotoBatch.WriteManifest(file, rows);
            lastFolder = Path.GetDirectoryName(file);
            OpenFolder.Visibility = Visibility.Visible;
            Status.Text = "清单已保存：" + file;
        }
        catch (Exception ex) { Message(ex.Message); }
    }
    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(lastFolder)) throw new DirectoryNotFoundException("目录不存在。");
            Process.Start(new ProcessStartInfo(lastFolder) { UseShellExecute = true });
        }
        catch (Exception ex) { Message(ex.Message); }
    }
    private void About(object sender, RoutedEventArgs e)
    {
        new AboutWindow(Updates) { Owner = this }.ShowDialog();
    }
}
