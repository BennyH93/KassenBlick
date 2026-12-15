using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KassenBlick.Core.Banking;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class BankSetupWindow : Window
{
    private BankCatalogEntry? _selectedBank;
    private List<DiscoveredBankAccount> _discovered = new();

    private static string CatalogJsonPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick",
        "banks.json");

    public BankSetupWindow()
    {
        InitializeComponent();
        AppSession.BankCatalog.LoadFromJsonFile(CatalogJsonPath);
        ListBanks.ItemsSource = AppSession.BankCatalog.Search("");

        if (AppSession.BankCatalog.AllEntries.Count == 0)
            _ = AutoLoadBanksAsync();
    }

    private async Task AutoLoadBanksAsync()
    {
        TxtStatus.Text = "Lade deutsches Bankenverzeichnis im Hintergrund...";
        int count = await AppSession.BankCatalog.DownloadAndBuildFromBundesbankAsync(CatalogJsonPath);
        ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text);
        TxtStatus.Text = $"{count} deutsche Banken bereit.";
    }

    private void TxtBankSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text); 
    }


    private void ListBanks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedBank = ListBanks.SelectedItem as BankCatalogEntry;
        if (ListBanks.Items.Count == 1) ListBanks.SelectedIndex = 0;
    }

    private async void BtnImportBlzFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtStatus.Text = "Lade aktuelle Bankliste von der Deutschen Bundesbank...";
            int count = await AppSession.BankCatalog.DownloadAndBuildFromBundesbankAsync(CatalogJsonPath);
            ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text);
            TxtStatus.Text = $"{count} deutsche Banken aktuell von der Bundesbank geladen!";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Online-Download fehlgeschlagen: " + ex.Message, "Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }


    private async void BtnFetchAccounts_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBank == null)
        {
            TxtStatus.Text = "Bitte zuerst oben eine Bank auswählen.";
            return;
        }

        string userId = TxtUserId.Text.Trim();
        string pin = PwdBankPin.Password;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(pin))
        {
            TxtStatus.Text = "Bitte Anmeldename und PIN eingeben.";
            return;
        }

        try
        {
            BtnFetchAccounts.IsEnabled = false;
            TxtStatus.Text = "Verbinde mit Bank & lade Konten...";

            var discovery = new FinTsAccountDiscoveryService(AppSession.Repo!);
            _discovered = await discovery.DiscoverAccountsAsync(_selectedBank, userId, pin, msg =>
            {
                MessageBox.Show(msg + "\n\nFalls SecureGo plus / App-Freigabe: Bitte jetzt am Handy bestätigen und danach OK klicken.",
                    "TAN-Freigabe", MessageBoxButton.OK, MessageBoxImage.Information);
                return Task.FromResult("");
            });

            if (ChkSavePin7Days.IsChecked == true)
                AppSession.Vault.SaveBankPinFor7Days($"{_selectedBank.Blz}_{userId}", pin);
            else
                AppSession.Vault.RemoveBankPin($"{_selectedBank.Blz}_{userId}");

            ListDiscoveredAccounts.ItemsSource = _discovered;
            BtnSaveSelection.IsEnabled = _discovered.Count > 0;
            TxtStatus.Text = $"{_discovered.Count} Konto/Konten gefunden. Bitte Auswahl prüfen.";
        }
        catch (Exception ex)
        {
            string details = ex.Message;
            if (details.Contains("9942") || details.Contains("9931") || details.Contains("9340"))
            {
                details =
                    "Die Bank hat die Anmeldung abgewiesen (Code 9942: Anmeldedaten ungültig).\n\n" +
                    "Bitte prüfe folgende 3 Punkte:\n" +
                    "• Anmeldename / VR-NetKey / Legitimations-ID: Hier muss der offizielle Online-Banking-Anmeldename bzw. VR-NetKey stehen (nicht die Kontonummer oder IBAN).\n" +
                    "• Online-Banking-PIN: Eine 5-stellige Erst-/Start-PIN funktioniert über FinTS nicht – sie muss vorher einmal im Browser-Banking geändert worden sein.\n" +
                    "• Mehrfach-Zugänge / Vollmacht: Prüfe im Online-Banking unter 'Zugangsdaten / FinTS', welche Kennung für HBCI/FinTS aktiv ist.\n\n" +
                    $"Originalmeldung der Bank:\n{ex.Message}";
            }

            MessageBox.Show(details, "Bank-Anmeldung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtStatus.Text = "Anmeldung fehlgeschlagen – Zugangsdaten prüfen.";
        }

    }

    private async void BtnSaveSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _discovered)
        {
            if (item.IsSelected)
            {
                var account = new BankAccount
                {
                    Id = item.ExistingDatabaseId ?? Guid.NewGuid().ToString("N"),
                    DisplayName = item.AccountLabel,
                    Type = AccountType.Girokonto,
                    Iban = item.Iban,
                    Bic = item.Bic,
                    Blz = item.Blz,
                    BankName = item.BankName,
                    FinTsUrl = item.FinTsUrl,
                    FinTsUserId = item.FinTsUserId,
                    IsActive = true,
                    OfficialBankLabel = $"{item.BankName} – {item.Iban}",
                };
                AppSession.Repo!.UpsertBankAccount(account, AppSession.CurrentActor);
            }
            else if (item.IsAlreadyInDatabase && item.ExistingDatabaseId != null)
            {
                var existing = AppSession.Repo!.GetAllBankAccounts().FirstOrDefault(a => a.Id == item.ExistingDatabaseId);
                if (existing != null)
                {
                    existing.IsActive = false;
                    AppSession.Repo!.UpsertBankAccount(existing, AppSession.CurrentActor);
                }
            }
        }

        await AppSession.Sync!.PushAfterSaveAsync();
        DialogResult = true;
        Close();
    }


    private async void BtnCreateCashBox_Click(object sender, RoutedEventArgs e)
    {
        var cashBox = new BankAccount
        {
            DisplayName = "Barkasse / Handkasse",
            Type = AccountType.Barkasse,
            IsActive = true,
            OfficialBankLabel = "Barkasse / Handkasse",
        };
        AppSession.Repo!.UpsertBankAccount(cashBox, AppSession.CurrentActor);
        await AppSession.Sync!.PushAfterSaveAsync();
        DialogResult = true;
        Close();
    }

    private bool _suppressSearch;

    private void ListBanks_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ListBanks.SelectedItem is not BankCatalogEntry bank) return;

        _suppressSearch = true;
        TxtBankSearch.Text = $"{bank.BankName} – {bank.City} (BLZ {bank.Blz})";
        _suppressSearch = false;

        TxtUserId.Focus();
    }

}
