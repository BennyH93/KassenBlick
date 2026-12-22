using System.Windows;
using System.Windows.Controls;

namespace KassenBlick.UI;

public static class AdminPasswordDialog
{
    private const string AdminPassword = "admin";

    public static bool Prompt(Window owner)
    {
        var win = new Window
        {
            Title = "Admin- / Debug-Modus freischalten",
            Width = 360,
            Height = 165,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Bitte Admin-Passwort eingeben:", Margin = new Thickness(0, 0, 0, 8) });

        var pwdBox = new PasswordBox { Height = 28, Padding = new Thickness(6, 3, 6, 3) };
        panel.Children.Add(pwdBox);

        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnCancel = new Button { Content = "Abbrechen", Width = 86, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var btnOk = new Button { Content = "OK", Width = 76, Height = 30, IsDefault = true };
        btnOk.Click += (_, _) => win.DialogResult = true;
        btnBar.Children.Add(btnCancel);
        btnBar.Children.Add(btnOk);
        panel.Children.Add(btnBar);

        win.Content = panel;
        pwdBox.Focus();

        if (win.ShowDialog() != true) return false;
        if (pwdBox.Password == AdminPassword) return true;

        MessageBox.Show("Falsches Passwort.", "Zugriff verweigert", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
}
