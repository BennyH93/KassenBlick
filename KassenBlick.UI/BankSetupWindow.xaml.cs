using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KassenBlick.Core.Banking;
using KassenBlick.Core.Models;

namespace KassenBlick.UI;

public partial class BankSetupWindow : Window
{
    private BankCatalogEntry? _selectedBank;
    private List<DiscoveredBankAccount> _discovered = new();
    private readonly string? _preselectBlz;
    private bool _suppressSearch;

    private static string CatalogJsonPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick",
        "banks.json");

    public BankSetupWindow(string? preselectBlz = null)
    {
        InitializeComponent();
        _preselectBlz = preselectBlz?.Trim();
        AppSession.BankCatalog.LoadFromJsonFile(CatalogJsonPath);
        ListBanks.ItemsSource = AppSession.BankCatalog.Search("");

        if (AppSession.BankCatalog.AllEntries.Count == 0)
            _ = AutoLoadBanksAsync();
        else
            ApplyPreselectionIfRequested();
    }

    private void ApplyPreselectionIfRequested()
    {
        if (string.IsNullOrWhiteSpace(_preselectBlz)) return;
        var match = AppSession.BankCatalog.Search(_preselectBlz).FirstOrDefault(b => b.Blz == _preselectBlz);
        if (match == null) return;

        _suppressSearch = true;
        TxtBankSearch.Text = $"{match.BankName} – {match.City} (BLZ {match.Blz})";
        _suppressSearch = false;
        ListBanks.ItemsSource = new List<BankCatalogEntry> { match };
        ListBanks.SelectedIndex = 0;
        _selectedBank = match;
        TxtStatus.Text = $"Bank '{match.BankName}' vorausgewählt – bitte eigenen Online-Banking-Zugang eingeben.";
        TxtUserId.Focus();
    }

    private async Task AutoLoadBanksAsync()
    {
        TxtStatus.Text = "Lade deutsches Bankenverzeichnis im Hintergrund...";
        int count = await AppSession.BankCatalog.DownloadAndBuildFromBundesbankAsync(CatalogJsonPath);
        ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text);
        TxtStatus.Text = $"{count} deutsche Banken bereit.";
        ApplyPreselectionIfRequested();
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

            // Persönlichen Zugang ausschließlich im lokalen PC-Tresor speichern (nie in der DB!)
            AppSession.Vault.SaveLocalBankLogin(_selectedBank.Blz, userId, pin, ChkSavePin7Days.IsChecked == true);

            ListDiscoveredAccounts.ItemsSource = _discovered;
            BtnSaveSelection.IsEnabled = _discovered.Count > 0;
            TxtStatus.Text = $"{_discovered.Count} Konto/Konten gefunden. Bitte Auswahl prüfen.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Bank-Anmeldung fehlgeschlagen:\n\n{ex.Message}", "Bank-Anmeldung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtStatus.Text = "Anmeldung fehlgeschlagen – Zugangsdaten prüfen.";
        }
        finally
        {
            BtnFetchAccounts.IsEnabled = true;
        }
    }

    private async void BtnSaveSelection_Click(object sender, RoutedEventArgs e)
    {
        var savedAccounts = new List<BankAccount>();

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
                    FinTsUserId = "", // Persönliche Kennung niemals in der geteilten DB ablegen!
                    IsActive = true,
                    OfficialBankLabel = $"{item.BankName} – {item.Iban}",
                };
                AppSession.Repo!.UpsertBankAccount(account, AppSession.CurrentActor);
                savedAccounts.Add(account);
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

        // Direkt nach Einrichtung ersten Umsatz- & Saldoabruf durchführen, damit der Kontostand sofort aktuell ist
        string userId = TxtUserId.Text.Trim();
        string pin = PwdBankPin.Password;
        if (savedAccounts.Count > 0 && !string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(pin))
        {
            try
            {
                BtnSaveSelection.IsEnabled = false;
                BtnFetchAccounts.IsEnabled = false;
                TxtStatus.Text = $"Rufe aktuellen Kontostand & Umsätze ab ({savedAccounts.Count} Konto/Konten)...";

                var importer = new FinTsImportService(AppSession.Repo!);
                await importer.SyncAccountsForLoginAsync(
                    savedAccounts,
                    userId,
                    pin,
                    AppSession.Config.Categories,
                    msg => Dispatcher.InvokeAsync(() =>
                    {
                        MessageBox.Show(msg + "\n\nFalls SecureGo plus / App-Freigabe: Bitte jetzt am Handy bestätigen und danach OK klicken.",
                            "TAN-Freigabe", MessageBoxButton.OK, MessageBoxImage.Information);
                        return "";
                    }).Task,
                    AppSession.CurrentActor);

                AppSession.Vault.TouchLocalBankLogin(savedAccounts[0].Blz);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Die Konten wurden gespeichert, aber der erste automatische Saldoabruf konnte noch nicht abgeschlossen werden:\n\n" + ex.Message,
                    "Hinweis zum ersten Abruf",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (AppSession.Sync != null)
            await AppSession.Sync.PushAfterSaveAsync();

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

    private void ListBanks_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ListBanks.SelectedItem is not BankCatalogEntry bank) return;
        _suppressSearch = true;
        TxtBankSearch.Text = $"{bank.BankName} – {bank.City} (BLZ {bank.Blz})";
        _suppressSearch = false;
        TxtUserId.Focus();
    }
}
