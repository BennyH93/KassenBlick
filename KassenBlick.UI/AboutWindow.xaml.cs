using System.Reflection;
using System.Windows;

namespace KassenBlick.UI;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        TxtVersion.Text = ver != null ? $"Version {ver.Major}.{ver.Minor}.{ver.Build}" : "Version 1.0";
        TxtVereinInfo.Text = string.IsNullOrWhiteSpace(AppSession.Config.VereinName)
            ? ""
            : $"Lizenziert / eingerichtet für: {AppSession.Config.VereinName}";
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}