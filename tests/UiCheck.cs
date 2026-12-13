using InspectionPhotoRepair;
using InspectionPhotoRepair.Core;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static Regression;

internal static class UiCheck
{
    internal static int Run(string file, string export)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string fileName in new[] { "Icons", "Theme" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/InspectionPhotoRepair;component/Assets/" + fileName + ".xaml", UriKind.Relative)
            });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame = new DispatcherFrame();
        var task = Test(file, export);
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
        Console.WriteLine("WPF offscreen smoke passed");
        return 0;
    }

    private static async Task Test(string file, string export)
    {
        Directory.CreateDirectory(export);
        var feed = new UpdateChecks.Feed();
        var settings = new UpdateSettings(Path.Combine(export, Guid.NewGuid().ToString("N")), feed);
        var win = new MainWindow(settings);
        var root = (Grid)win.Content;
        win.Content = null;
        root.SetValue(TextElementFontFamily, win.FontFamily);
        root.SetValue(TextElementFontSize, win.FontSize);
        root.SetValue(TextElementForeground, win.Foreground);
        root.Background = Brushes.White;
        void Snapshot(string name, int w, int h, FrameworkElement content = null)
        {
            content ??= root;
            content.Measure(new Size(w, h));
            content.Arrange(new Rect(0, 0, w, h));
            content.UpdateLayout();
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(export, name + ".png"));
            png.Save(output);
        }
        var about = new AboutWindow(win.Updates);
        var panel = (StackPanel)about.Content;
        about.Content = null;
        panel.SetValue(TextElementFontFamily, about.FontFamily);
        panel.SetValue(TextElementFontSize, about.FontSize);
        panel.SetValue(TextElementForeground, about.Foreground);
        panel.Background = Brushes.White;
        int aboutWidth = (int)about.Width - 18;
        panel.Measure(new Size(aboutWidth, double.PositiveInfinity));
        Snapshot("about", aboutWidth, (int)Math.Ceiling(panel.DesiredSize.Height), panel);
        Assert(about.RightsText.ActualHeight <= 24, "copyright should fit on one line");
        Snapshot("empty", 1080, 629);
        Assert(win.AutoCheck.IsChecked == true && about.AutoCheck.IsChecked == true, "default checkbox");
        Assert(win.UpdateNotice.Visibility == Visibility.Collapsed, "unexpected startup banner");
        win.AutoCheck.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
        Assert(about.AutoCheck.IsChecked == false && !settings.AutoCheck, "shared opt-out");
        await settings.CheckAsync(true);
        Assert(feed.Calls == 0, "no startup request");
        about.CheckNow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && !settings.CanCheck; i++) await Task.Delay(20);
        Snapshot("update", 930, 530);
        Assert(feed.Calls == 1 && win.UpdateNotice.Visibility == Visibility.Visible &&
            about.CheckStatus.Text.Contains("v99.10.0"), "visible update notification");
        settings.Dismiss();
        Assert(win.UpdateNotice.Visibility == Visibility.Collapsed, "dismissible notice");
        about.Close();
        await win.ImportAsync(new[] { file });
        await win.PreviewReady;
        Assert(win.List.Items.Count == 3 && win.Package.IsEnabled && win.AfterImage.Source != null, "no selection or preview");
        Snapshot("main", 1180, 702);
        win.List.SelectedIndex = 1;
        await win.PreviewReady;
        win.BothTab.IsChecked = true;
        Snapshot("both", 930, 530);
        Assert(win.Status.ActualWidth > 150 && win.CopyrightText.ActualWidth > 300, "footer space");
        Assert(win.BeforeImage.Source != null && win.AfterImage.Source != null, "compare");
        win.Wide.IsChecked = true;
        win.Wide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 240 && !win.Workspace.IsEnabled; i++) await Task.Delay(50);
        await win.PreviewReady;
        Assert(((PhotoRow)win.List.SelectedItem).Info.Size == "5184 × 3280", "wide toggle");
        win.Query.Text = "2595";
        Assert(win.List.Items.Count == 1, "search");
        win.FailedTab.IsChecked = true;
        Assert(win.List.Items.Count == 0 && win.Detail.Visibility == Visibility.Collapsed, "filter");
        win.Query.Clear();
        win.AllTab.IsChecked = true;
        win.SelectVisible.IsChecked = false;
        win.SelectVisible.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(!win.Package.IsEnabled, "selection");
        win.OnlyFixed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(win.Package.IsEnabled, "automatic selection");
        await win.PreviewReady;
        win.Close();
    }
    private static readonly DependencyProperty TextElementFontFamily = System.Windows.Documents.TextElement.FontFamilyProperty;
    private static readonly DependencyProperty TextElementFontSize = System.Windows.Documents.TextElement.FontSizeProperty;
    private static readonly DependencyProperty TextElementForeground = System.Windows.Documents.TextElement.ForegroundProperty;
}
