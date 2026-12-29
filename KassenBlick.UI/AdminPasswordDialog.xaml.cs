using System.Windows;

namespace KassenBlick.UI;

public partial class AdminPasswordDialog : Window
{
    private const string AdminPassword = "admin";

    public AdminPasswordDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => PwdBox.Focus();
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    public static bool Prompt(Window owner)
    {
        var dlg = new AdminPasswordDialog { Owner = owner };
        if (dlg.ShowDialog() != true) return false;
        if (dlg.PwdBox.Password == AdminPassword) return true;

        MessageBox.Show("Falsches Passwort.", "Zugriff verweigert", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
}
