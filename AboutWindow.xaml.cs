using System.Windows;

namespace InspectionPhotoRepair;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = App.VersionLabel;
        RightsText.Text = App.Copyright;
    }
}
