using System.Windows;

namespace InspectionPhotoRepair;

public partial class AboutWindow : Window
{
    private readonly UpdateSettings updates;

    internal AboutWindow(UpdateSettings settings)
    {
        InitializeComponent();
        updates = settings;
        Panel.DataContext = settings;
        VersionText.Text = App.VersionLabel;
        RightsText.Text = App.Copyright;
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e) => await updates.CheckAsync(onStartup: false);
    private void OpenRelease(object sender, RoutedEventArgs e) => App.OpenReleasePage(this, updates);
}
