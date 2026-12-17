using KassenBlick.Core.Models;
using KassenBlick.Core.Storage;
using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KassenBlick.UI;

public partial class InitialSetupWindow : Window
{
    private record SharePointDriveOption(string DriveId, string DisplayName, string WebUrl);

    private bool _isExistingVault;
    private string? _ms365AccessToken;
    private string _resolvedDriveId = "";
    private string _resolvedDbSubFolder = "";

    public InitialSetupWindow()
    {
        InitializeComponent();

        string defaultAppDataVault = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KassenBlick", "VaultBackup");

        TxtFolderPath.Text = string.IsNullOrWhiteSpace(AppSession.Config.LocalBasePath)
            ? defaultAppDataVault
            : AppSession.Config.LocalBasePath;

        TxtVereinName.Text = string.IsNullOrWhiteSpace(AppSession.Config.VereinName) ? "Mein Verein" : AppSession.Config.VereinName;
        TxtUserName.Text = string.IsNullOrWhiteSpace(AppSession.Config.UserDisplayName) ? Environment.UserName : AppSession.Config.UserDisplayName;

        CmbStorageMode.SelectedIndex = AppSession.Config.StorageMode == StorageMode.LocalFolder && AppSession.Config.IsInitialSetupCompleted ? 1 : 0;
        UpdateStorageModeUi();
    }

    private void CmbStorageMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateStorageModeUi();
    }

    private void UpdateStorageModeUi()
    {
        bool isMs365 = CmbStorageMode.SelectedIndex == 0;
        PanelMs365Auth.Visibility = isMs365 ? Visibility.Visible : Visibility.Collapsed;
        PanelStep2Folder.Visibility = isMs365 ? Visibility.Visible : Visibility.Collapsed;
        PanelLocalFolder.Visibility = isMs365 ? Visibility.Collapsed : Visibility.Visible;

        if (isMs365)
        {
            PanelStep2Folder.IsEnabled = !string.IsNullOrWhiteSpace(_ms365AccessToken);
            PanelStep3Vault.IsEnabled = false;
            SetVaultBanner(false, "Schritt 1: Bitte zuerst mit Microsoft 365 anmelden.");
        }
        else
        {
            DetectExistingLocalVault();
            PanelStep3Vault.IsEnabled = true;
        }
    }

    private async void BtnMs365SignIn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtStatus.Foreground = Brushes.DimGray;
            TxtStatus.Text = "Öffne Microsoft 365 Anmeldung & lade SharePoint-Bibliotheken...";

            var (token, email) = await AppSession.Ms365Auth.SignInInteractiveAsync(null, null, null);
            _ms365AccessToken = token;
            TxtMs365User.Text = $"Verbunden als: {email}";
            string msDisplayName = await AppSession.Ms365Auth.GetUserDisplayNameAsync(token);
            if (!string.IsNullOrWhiteSpace(msDisplayName))
                TxtUserName.Text = msDisplayName;

            var drives = await AppSession.Ms365Auth.GetAvailableSharePointDrivesAsync(token);
            var options = drives.Select(d => new SharePointDriveOption(d.DriveId, d.DisplayName, d.WebUrl)).ToList();
            CmbSharePointDrives.ItemsSource = options;
            if (options.Count > 0) CmbSharePointDrives.SelectedIndex = 0;

            TxtStatus.Text = "";
            PanelStep2Folder.IsEnabled = true;
            SetVaultBanner(false, "Schritt 2 freigeschaltet: SharePoint-Bibliothek wählen und bestehende Datenbank verbinden oder neue anlegen.");

            // Sofort prüfen, falls "Neue Vereins-Datenbank anlegen" vorausgewählt ist
            if (RbExistingDb.IsChecked != true)
                PromptAndClearLocalCacheIfNeeded();
        }
        catch (Exception ex)
        {
            TxtStatus.Foreground = Brushes.Crimson;
            TxtStatus.Text = "Microsoft-Anmeldung fehlgeschlagen: " + ex.Message;
        }
    }

    private void CmbSharePointDrives_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbSharePointDrives.SelectedItem is SharePointDriveOption opt)
            _resolvedDriveId = opt.DriveId;
    }

    private void RbDbMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool isExisting = RbExistingDb.IsChecked == true;
        BtnSelectDbLocation.Content = isExisting ? "🗄️ Datenbank wählen..." : "📁 Speicherort wählen...";
        TxtDbRelativePath.Text = isExisting
            ? "(Bitte rechts bestehende .db-Datei auswählen)"
            : "(Optional: Unterordner wählen – leer = direkt im Bibliotheks-Stamm)";
        _resolvedDbSubFolder = "";
        PanelStep3Vault.IsEnabled = !isExisting;
        if (!isExisting)
        {
            SetVaultBanner(false, "Neuanlage bereit: Datenbank wird in der gewählten Bibliothek erstellt. Anschließend legst du noch die Beleg-Ordner fest.");
            PromptAndClearLocalCacheIfNeeded();
        }
    }
    private bool PromptAndClearLocalCacheIfNeeded()
    {
        string appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KassenBlick");

        string[] cacheDirs =
        {
            Path.Combine(appDataRoot, "WorkCache"),
            Path.Combine(appDataRoot, "VaultBackup")
        };

        // Alle vorhandenen .db-Dateien in WorkCache (inkl. Unterordner) und VaultBackup suchen
        var existingDbFiles = cacheDirs
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.GetFiles(dir, "*.db", SearchOption.AllDirectories))
            .ToList();

        if (existingDbFiles.Count == 0)
            return true;

        var result = MessageBox.Show(
            "Im lokalen Zwischenspeicher (WorkCache / VaultBackup) wurde noch eine bestehende Datenbank gefunden.\n\n" +
            "Möchtest du diese lokale Cache-Datenbank verwerfen, um eine neue Vereins-Datenbank sauber anzulegen?",
            "Lokalen Zwischenspeicher bereinigen?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            // Benutzer möchte Cache behalten -> auf "Bestehende Datenbank" wechseln
            RbExistingDb.IsChecked = true;
            TxtStatus.Foreground = Brushes.DimGray;
            TxtStatus.Text = "Lokaler Zwischenspeicher wurde beibehalten.";
            return false;
        }

        // Alle Cache-Ordner (WorkCache & VaultBackup) sauber leeren, damit auch WAL/SHM & Sync-Metadaten weg sind
        foreach (string dir in cacheDirs)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
            }
        }

        TxtStatus.Foreground = Brushes.DimGray;
        TxtStatus.Text = "Lokaler Zwischenspeicher (WorkCache) wurde bereinigt.";
        return true;
    }

    private void BtnSelectDbLocation_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_ms365AccessToken) || string.IsNullOrWhiteSpace(_resolvedDriveId)) return;

        bool isExisting = RbExistingDb.IsChecked == true;
        var rootStorage = new SharePointGraphStorage(_ms365AccessToken, "", _resolvedDriveId);
        var picker = new CloudFolderBrowserDialog(rootStorage, "", allowDatabaseSelection: isExisting)
        {
            Title = isExisting
                ? "Bestehende Vereins-Datenbank (.db) in der Bibliothek auswählen"
                : "Speicherort für neue Datenbank in der Bibliothek wählen",
            Owner = this
        };

        if (picker.ShowDialog() != true) return;

        if (isExisting)
        {
            if (string.IsNullOrWhiteSpace(picker.SelectedDatabaseRelativePath))
            {
                MessageBox.Show("Bitte im Browser direkt eine '.db'-Datei (z. B. kasse.db) anklicken und übernehmen.", "Keine Datenbank ausgewählt", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string relDb = picker.SelectedDatabaseRelativePath.Replace('\\', '/').Trim('/');
            int lastSlash = relDb.LastIndexOf('/');
            _resolvedDbSubFolder = lastSlash > 0 ? relDb[..lastSlash] : "";
            TxtDbRelativePath.Text = relDb;

            PanelStep3Vault.IsEnabled = true;
            SetVaultBanner(true, $"Bestehende Datenbank verbunden: '{relDb}'. Bitte vorhandenes Master-Passwort eingeben – alle Ordnerpfade werden automatisch geladen.");
            PwdMaster.Focus();
        }
        else
        {
            _resolvedDbSubFolder = picker.SelectedRelativePath.Replace('\\', '/').Trim('/');
            TxtDbRelativePath.Text = string.IsNullOrEmpty(_resolvedDbSubFolder)
                ? "/ (Direkt im Bibliotheks-Stamm)"
                : _resolvedDbSubFolder;

            PanelStep3Vault.IsEnabled = true;
            SetVaultBanner(false, $"Neuanlage bereit: Datenbank-Ordner '{TxtDbRelativePath.Text}'. Nach dem Öffnen legst du noch die Beleg-Ordner fest.");
            PwdMaster.Focus();
        }
    }

    private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Lokalen Kassenordner / NAS auswählen", InitialDirectory = TxtFolderPath.Text };
        if (dialog.ShowDialog() == true)
        {
            TxtFolderPath.Text = dialog.FolderName;
            DetectExistingLocalVault();
            PanelStep3Vault.IsEnabled = true;
        }
    }

    private void DetectExistingLocalVault()
    {
        string folder = TxtFolderPath.Text.Trim();
        bool dbExists = !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "kasse.db"));
        SetVaultBanner(dbExists, dbExists
            ? "Bestehende lokale Vereins-Datenbank erkannt! Bitte vorhandenes Master-Passwort eingeben."
            : "Neuer lokaler Ordner: Es wird eine neue AES-256-verschlüsselte Datenbank angelegt.");
    }

    private void SetVaultBanner(bool exists, string message)
    {
        _isExistingVault = exists;
        BannerMode.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(exists ? "#ECFDF5" : "#EFF6FF"));
        BannerMode.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(exists ? "#A7F3D0" : "#BFDBFE"));
        TxtModeInfo.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(exists ? "#065F46" : "#1E40AF"));
        TxtModeInfo.Text = message;
        PanelVereinName.Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
        PanelMasterConfirm.Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
        LblMasterPassword.Text = exists ? "Vorhandenes Master-Passwort eingeben:" : "Neues Master-Passwort vergeben (mind. 6 Zeichen):";
    }

    private async void BtnFinishSetup_Click(object sender, RoutedEventArgs e)
    {
        bool isMs365 = CmbStorageMode.SelectedIndex == 0;
        string userName = TxtUserName.Text.Trim();
        string master = PwdMaster.Password;

        if (string.IsNullOrWhiteSpace(userName) || master.Length < 6)
        {
            TxtStatus.Text = "Bitte deinen Namen eingeben und ein Master-Passwort mit mindestens 6 Zeichen wählen.";
            return;
        }
        // Sicherheitsnetz: Falls bei SharePoint-Neuanlage noch Cache-Dateien in WorkCache liegen
        if (isMs365 && !_isExistingVault && !PromptAndClearLocalCacheIfNeeded())
            return;

        try
        {
            string defaultAppDataVault = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KassenBlick", "VaultBackup");
            string targetLocalBase = isMs365 ? defaultAppDataVault : TxtFolderPath.Text.Trim();
            Directory.CreateDirectory(targetLocalBase);

            // Prüfen, ob bei einer SharePoint-Neuanlage noch eine alte Cache-DB lokal liegt
            if (isMs365 && !_isExistingVault)
            {
                string cachedDbPath = Path.Combine(targetLocalBase, "kasse.db");
                if (File.Exists(cachedDbPath))
                {
                    var result = MessageBox.Show(
                        "Im lokalen Zwischenspeicher (AppData\\Local\\KassenBlick\\VaultBackup) wurde noch eine bestehende Datenbank gefunden.\n\n" +
                        "Möchtest du diese lokale Cache-Datenbank verwerfen, um die neue Vereins-Datenbank sauber anzulegen?",
                        "Lokalen Zwischenspeicher bereinigen?",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (result != MessageBoxResult.Yes)
                    {
                        TxtStatus.Foreground = Brushes.DimGray;
                        TxtStatus.Text = "Einrichtung abgebrochen – vorhandener lokaler Cache wurde beibehalten.";
                        return;
                    }

                    // Datenbank und eventuelle SQLite-WAL/SHM-Dateien entfernen
                    foreach (string suffix in new[] { "", "-wal", "-shm" })
                    {
                        string fileToDelete = cachedDbPath + suffix;
                        if (File.Exists(fileToDelete))
                            File.Delete(fileToDelete);
                    }
                }
            }

            TxtStatus.Foreground = Brushes.DimGray;
            TxtStatus.Text = "Initialisiere AppData-Tresor & synchronisiere Datenbank...";

            var cfg = AppSession.Config;
            cfg.StorageMode = isMs365 ? StorageMode.SharePointGraph : StorageMode.LocalFolder;
            cfg.Ms365UserEmail = TxtMs365User.Text.Replace("Verbunden als:", "").Trim();
            cfg.SharePointDriveId = _resolvedDriveId;
            cfg.SharePointSubFolder = ""; // Die gewählte Bibliothek ist immer direkt die Basis!
            cfg.DbRelativeFolder = isMs365 ? _resolvedDbSubFolder : "";
            cfg.LocalBasePath = targetLocalBase;

            cfg.UserDisplayName = userName;
            cfg.KassiererName = userName;
            if (!_isExistingVault)
                cfg.VereinName = string.IsNullOrWhiteSpace(TxtVereinName.Text) ? "Mein Verein" : TxtVereinName.Text.Trim();

            if (PwdNewPin.Password.Trim().Length >= 4)
                AppSession.Vault.SaveSessionFor7Days(master, PwdNewPin.Password.Trim());

            await AppSession.InitializeWorkspaceAsync(master, _ms365AccessToken);

            // Bei Neuanlage: Benutzer nach dem Öffnen direkt in die Ordner-Einstellungen beamen
            AppSession.RequireFolderSetupOnStartup = !_isExistingVault;

            cfg.IsInitialSetupCompleted = true;
            AppSession.SaveConfig(cfg);

            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        }
        catch (Exception ex)
        {
            TxtStatus.Foreground = Brushes.Crimson;
            TxtStatus.Text = "Fehler beim Einrichten (falsches Master-Passwort?): " + ex.Message;
        }
    }

}
