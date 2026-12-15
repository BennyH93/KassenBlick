using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace KassenBlick.UI;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();

        bool hasSetup = AppSession.Config.IsInitialSetupCompleted;

        if (!hasSetup)
        {
            Loaded += (_, _) => OpenInitialSetup();
            return;
        }

        string user = string.IsNullOrWhiteSpace(AppSession.Config.UserDisplayName)
            ? AppSession.CurrentActor
            : AppSession.Config.UserDisplayName;

        TxtWelcomeUser.Text = $"Hallo {AppSession.CurrentActor}";
        TxtVereinSubtitle.Text = AppSession.Config.VereinName;


        PwdAppPin.KeyDown += (_, e) => { if (e.Key == Key.Enter) BtnUnlockPin_Click(this, new()); };
        PwdMaster.KeyDown += (_, e) => { if (e.Key == Key.Enter) BtnUnlockMaster_Click(this, new()); };

        if (AppSession.Vault.HasValidCachedSession())
        {
            PanelPinLogin.Visibility = Visibility.Visible;
            PanelMasterLogin.Visibility = Visibility.Collapsed;
            PwdAppPin.Focus();
        }
        else
        {
            PwdMaster.Focus();
        }
    }

    private void OpenInitialSetup()
    {
        var setup = new InitialSetupWindow();
        Application.Current.MainWindow = setup;
        setup.Show();
        Close();
    }

    private void BtnReconfigure_Click(object sender, RoutedEventArgs e) => OpenInitialSetup();

    private void BtnSwitchToMaster_Click(object sender, RoutedEventArgs e)
    {
        PanelPinLogin.Visibility = Visibility.Collapsed;
        PanelMasterLogin.Visibility = Visibility.Visible;
        PwdMaster.Focus();
    }

    private async void BtnUnlockPin_Click(object sender, RoutedEventArgs e)
    {
        string pin = PwdAppPin.Password.Trim();
        string? master = AppSession.Vault.UnlockWithPin(pin);

        if (string.IsNullOrEmpty(master))
        {
            TxtStatus.Text = "App-PIN falsch oder 7-Tage-Sitzung abgelaufen.";
            return;
        }

        await OpenMainWorkspaceAsync(master);
    }

    private async void BtnUnlockMaster_Click(object sender, RoutedEventArgs e)
    {
        string master = PwdMaster.Password;
        if (master.Length < 6)
        {
            TxtStatus.Text = "Bitte das Master-Passwort (mind. 6 Zeichen) eingeben.";
            return;
        }

        string newPin = PwdNewPin.Password.Trim();
        if (newPin.Length >= 4)
            AppSession.Vault.SaveSessionFor7Days(master, newPin);

        await OpenMainWorkspaceAsync(master);
    }

    private async Task OpenMainWorkspaceAsync(string masterPassword)
    {
        try
        {
            TxtStatus.Foreground = Brushes.DimGray;
            TxtStatus.Text = "Entschlüssele Datenbank und prüfe Sync...";

            string? spToken = null;
            if (AppSession.Config.StorageMode == KassenBlick.Core.Models.StorageMode.SharePointGraph &&
                System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            {
                try
                {
                    spToken = await AppSession.Ms365Auth.AcquireTokenSilentOrInteractiveAsync(
                        AppSession.Config.Ms365ClientId, AppSession.Config.Ms365TenantId, AppSession.Config.Ms365UserEmail);
                }
                catch { /* Offline-Modus übernimmt in InitializeWorkspaceAsync */ }
            }

            await AppSession.InitializeWorkspaceAsync(masterPassword, spToken);

            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        }
        catch (Exception ex)
        {
            TxtStatus.Foreground = Brushes.Crimson;
            TxtStatus.Text = "Fehler beim Öffnen (falsches Master-Passwort?): " + ex.Message;
        }
    }
}
