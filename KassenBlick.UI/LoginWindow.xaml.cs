using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace KassenBlick.UI;

public partial class LoginWindow : Window
{
    private bool _isOpening;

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

        TxtWelcomeUser.Text = $"Hallo {user}";
        TxtVereinSubtitle.Text = AppSession.Config.VereinName;

        if (AppSession.Vault.HasValidCachedSession())
        {
            PanelPinLogin.Visibility = Visibility.Visible;
            PanelMasterLogin.Visibility = Visibility.Collapsed;
            BtnUnlockPin.IsDefault = true;
            BtnUnlockMaster.IsDefault = false;
            PwdAppPin.Focus();
        }
        else
        {
            PanelPinLogin.Visibility = Visibility.Collapsed;
            PanelMasterLogin.Visibility = Visibility.Visible;
            BtnUnlockPin.IsDefault = false;
            BtnUnlockMaster.IsDefault = true;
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
        BtnUnlockPin.IsDefault = false;
        BtnUnlockMaster.IsDefault = true;
        PwdMaster.Focus();
    }

    private async void BtnUnlockPin_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpening) return;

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
        if (_isOpening) return;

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
        if (_isOpening) return;
        _isOpening = true;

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
            AppSession.Vault.RefreshOrUpdateMasterPassword(masterPassword);

            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        }
        catch (Exception ex)
        {
            _isOpening = false;
            TxtStatus.Foreground = Brushes.Crimson;
            TxtStatus.Text = "Fehler beim Öffnen (falsches Master-Passwort?): " + ex.Message;
        }
    }
}
