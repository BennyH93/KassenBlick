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
        Closed += (_, _) => System.Windows.Input.Mouse.OverrideCursor = null;
        Loaded += async (_, _) => await InitializeCatalogAsync();
    }

    private async Task InitializeCatalogAsync()
    {
        try
        {
            PbCatalogLoading.Visibility = Visibility.Visible;
            TxtStatus.Text = "Lade deutsches Bankenverzeichnis...";
            await AppSession.BankCatalog.EnsureLoadedAndUpToDateAsync(CatalogJsonPath);
            ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text);
            TxtStatus.Text = $"{AppSession.BankCatalog.AllEntries.Count} Banken bereit.";
            ApplyPreselectionIfRequested();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "Hinweis: Bankenliste konnte nicht geladen werden (" + ex.Message + ")";
        }
        finally
        {
            PbCatalogLoading.Visibility = Visibility.Collapsed;
        }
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
        TxtFinTsUrl.Text = match.FinTsUrl;
        TxtStatus.Text = $"Bank '{match.BankName}' vorausgewählt – bitte eigenen Online-Banking-Zugang eingeben.";
        TxtUserId.Focus();
    }

    private void TxtBankSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        ListBanks.ItemsSource = AppSession.BankCatalog.Search(TxtBankSearch.Text);
    }

    private void ListBanks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedBank = ListBanks.SelectedItem as BankCatalogEntry;
        if (_selectedBank != null)
            TxtFinTsUrl.Text = _selectedBank.FinTsUrl;
        else if (ListBanks.Items.Count == 1)
            ListBanks.SelectedIndex = 0;
    }

    private async void BtnFetchAccounts_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBank == null)
        {
            TxtStatus.Text = "Bitte zuerst oben eine Bank auswählen.";
            return;
        }

        string effectiveUrl = TxtFinTsUrl.Text.Trim();
        string userId = TxtUserId.Text.Trim();
        string pin = PwdBankPin.Password;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(pin))
        {
            TxtStatus.Text = "Bitte Anmeldename und PIN eingeben.";
            return;
        }

        BtnFetchAccounts.IsEnabled = false;
        PbCatalogLoading.Visibility = Visibility.Visible;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        var discovery = new FinTsAccountDiscoveryService(AppSession.Repo!);

        Task<string> PromptTan(string msg)
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
            MessageBox.Show(msg + "\n\nFalls App-Freigabe (z. B. DKB-App / SecureGo plus): Bitte jetzt am Handy bestätigen und danach OK klicken.",
                "TAN-Freigabe", MessageBoxButton.OK, MessageBoxImage.Information);
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            return Task.FromResult("");
        }

        try
        {
            if (string.IsNullOrWhiteSpace(effectiveUrl))
            {
                TxtStatus.Text = $"Ermittle aktuelle FinTS-Adresse für {_selectedBank.BankName}...";
                effectiveUrl = await AppSession.BankCatalog.DiscoverLiveFinTsUrlAsync(_selectedBank) ?? "";
                TxtFinTsUrl.Text = effectiveUrl;
            }

            TxtStatus.Text = "Verbinde mit Bank & lade Konten...";
            var effectiveBank = _selectedBank with { FinTsUrl = effectiveUrl };

            try
            {
                _discovered = await discovery.DiscoverAccountsAsync(effectiveBank, userId, pin, PromptTan);
            }
            catch (Exception firstEx) when (IsServerOrUrlError(firstEx))
            {
                TxtStatus.Text = "Hinterlegte Bank-Adresse veraltet – suche live nach neuer FinTS-URL...";
                string? discoveredUrl = await AppSession.BankCatalog.DiscoverLiveFinTsUrlAsync(_selectedBank, effectiveUrl);

                if (!string.IsNullOrWhiteSpace(discoveredUrl))
                {
                    effectiveUrl = discoveredUrl;
                    TxtFinTsUrl.Text = effectiveUrl;
                    effectiveBank = _selectedBank with { FinTsUrl = effectiveUrl };
                    TxtStatus.Text = $"Neue Adresse gefunden ({effectiveUrl}) – verbinde erneut...";
                    _discovered = await discovery.DiscoverAccountsAsync(effectiveBank, userId, pin, PromptTan);
                }
                else
                {
                    throw;
                }
            }

            // Funktionierende FinTS-URL automatisch & lautlos im lokalen Katalog speichern
            await AppSession.BankCatalog.SaveCustomFinTsUrlAsync(effectiveBank.Blz, effectiveUrl, CatalogJsonPath);
            AppSession.Vault.SaveLocalBankLogin(effectiveBank.Blz, userId, pin, ChkSavePin7Days.IsChecked == true);

            ListDiscoveredAccounts.ItemsSource = _discovered;
            BtnSaveSelection.IsEnabled = _discovered.Count > 0;
            TxtStatus.Text = $"{_discovered.Count} Konto/Konten gefunden. Bitte Auswahl prüfen.";
        }
        catch (Exception ex)
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
            string hint =
                "\n\nHinweis: Die aktuelle FinTS-Server-URL konnte nicht automatisch ermittelt werden. " +
                $"Bitte Google kurz nach \"{_selectedBank.BankName} FinTS URL\" und trage sie oben im Feld \"FinTS-Server\" ein.";

            MessageBox.Show($"Bank-Anmeldung fehlgeschlagen:\n\n{ex.Message}{hint}",
                "Bank-Anmeldung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtStatus.Text = "Anmeldung fehlgeschlagen – Zugangsdaten oder FinTS-Server prüfen.";
        }
        finally
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
            PbCatalogLoading.Visibility = Visibility.Collapsed;
            BtnFetchAccounts.IsEnabled = true;
        }
    }

    private static bool IsServerOrUrlError(Exception ex)
    {
        string msg = ex.ToString();
        return msg.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("(404)", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("(405)", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("(502)", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("(503)", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("NameResolutionFailure", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("ConnectFailure", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("keine FinTS-Server-URL", StringComparison.OrdinalIgnoreCase);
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
                    FinTsUserId = "",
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
                        MessageBox.Show(msg + "\n\nFalls App-Freigabe: Bitte jetzt am Handy bestätigen und danach OK klicken.",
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
        TxtFinTsUrl.Text = bank.FinTsUrl;
        TxtUserId.Focus();
    }
}
