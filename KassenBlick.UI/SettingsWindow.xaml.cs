using KassenBlick.Core.Models;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static KassenBlick.Core.Models.BookingCategory;

namespace KassenBlick.UI;

public partial class SettingsWindow : Window
{
    private readonly ObservableCollection<BookingCategory> _categories = new();
    private readonly ObservableCollection<DepartmentItem> _departments = new();
    private readonly ObservableCollection<BankAccount> _accounts = new();

    public SettingsWindow(int initialTabIndex = 0)
    {
        InitializeComponent();
        WindowStateHelper.Attach(this, "SettingsWindow");
        LoadValues();
        GridCategories.CellEditEnding += GridCategories_CellEditEnding;
        GridDepartments.CellEditEnding += GridDepartments_CellEditEnding;

        if (initialTabIndex >= 0 && initialTabIndex < MainTabControl.Items.Count)
            MainTabControl.SelectedIndex = initialTabIndex;

        if (initialTabIndex == 1)
        {
            TxtSaveHint.Text = "Bitte prüfe/wähle jetzt noch deine Beleg-Ordner (Ablage, Ausgang, Eingang) und klicke auf 'Speichern & Schließen'.";
            TxtSaveHint.Foreground = System.Windows.Media.Brushes.DarkBlue;
        }
    }

    private void LoadValues()
    {
        var cfg = AppSession.Config;
        TxtVereinName.Text = string.IsNullOrWhiteSpace(cfg.VereinName) ? "Verein" : cfg.VereinName;
        TxtOwnOrgAliases.Text = AppSession.Config.OwnOrganizationAliases;
        TxtUserName.Text = !string.IsNullOrWhiteSpace(cfg.UserDisplayName) ? cfg.UserDisplayName
            : (!string.IsNullOrWhiteSpace(cfg.KassiererName) ? cfg.KassiererName : AppSession.CurrentActor);
        TxtStorageSummary.Text = cfg.StorageMode == StorageMode.SharePointGraph
            ? $"Microsoft 365 / SharePoint ({cfg.SharePointSubFolder}) – Konto: {cfg.Ms365UserEmail}"
            : $"Lokaler Ordner / NAS ({cfg.LocalBasePath})";
        TxtRootFolderInfo.Text = cfg.StorageMode == StorageMode.SharePointGraph
            ? $"SharePoint: {(string.IsNullOrWhiteSpace(cfg.SharePointSubFolder) ? "/ (Root)" : cfg.SharePointSubFolder)}"
            : $"Lokal: {cfg.LocalBasePath}";

        TxtDbFolder.Text = cfg.DbRelativeFolder;
        TxtInboxFolder.Text = cfg.InboxRelativeFolder;
        TxtHtmlReportFolder.Text = cfg.HtmlReportRelativeFolder;
        UpdateInboxVisualState();
        UpdateHtmlReportVisualState();
        TxtExpenseTemplate.Text = cfg.ExpensePathTemplate;
        TxtIncomeTemplate.Text = cfg.IncomePathTemplate;
        TxtFileNameTemplate.Text = cfg.ReceiptFileNameTemplate;
        TxtDocumentTypes.Text = string.Join(", ", cfg.DocumentTypes);
        ChkShowFinTsDebugLog.IsChecked = cfg.ShowFinTsDebugLog;

        _categories.Clear();
        foreach (var c in cfg.Categories)
            _categories.Add(c);
        GridCategories.ItemsSource = _categories;

        _departments.Clear();
        if (cfg.DepartmentItems?.Count > 0)
        {
            foreach (var d in cfg.DepartmentItems)
                _departments.Add(d);
        }
        else
        {
            int idx = 1;
            foreach (var name in cfg.Departments)
                _departments.Add(new DepartmentItem { Id = $"BER-{idx++:D2}", Name = name, IsActive = true });
        }
        GridDepartments.ItemsSource = _departments;

        _accounts.Clear();
        foreach (var a in AppSession.Repo!.GetAllBankAccountsIncludingInactive().OrderBy(x => x.SortOrder))
            _accounts.Add(a);
        GridAccounts.ItemsSource = _accounts;

        UpdatePathPreview(null, null);
    }

        private void TxtHtmlReportFolder_TextChanged(object sender, TextChangedEventArgs e) => UpdateHtmlReportVisualState();

    private void UpdateHtmlReportVisualState()
    {
        if (TxtHtmlReportFolder == null || LblHtmlReportDisabledHint == null) return;
        bool isEmpty = string.IsNullOrWhiteSpace(TxtHtmlReportFolder.Text);
        TxtHtmlReportFolder.Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isEmpty ? "#F1F5F9" : "#FFFFFF"));
        LblHtmlReportDisabledHint.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TxtInboxFolder_TextChanged(object sender, TextChangedEventArgs e) => UpdateInboxVisualState();

    private void UpdateInboxVisualState()
    {
        if (TxtInboxFolder == null || LblInboxDisabledHint == null) return;
        bool isEmpty = string.IsNullOrWhiteSpace(TxtInboxFolder.Text);
        TxtInboxFolder.Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isEmpty ? "#F1F5F9" : "#FFFFFF"));
        LblInboxDisabledHint.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePathPreview(object? sender, TextChangedEventArgs? e)
    {
        if (TxtPreviewExample == null || TxtExpenseTemplate == null || TxtFileNameTemplate == null) return;

        string folder = (string.IsNullOrWhiteSpace(TxtExpenseTemplate.Text) ? "ausgang/{Jahr}" : TxtExpenseTemplate.Text)
            .Replace("{Jahr}", "2026")
            .Replace("{Monat}", "12")
            .Replace("{Bereich}", "Bereitschaft")
            .Trim('/');

        string file = (string.IsNullOrWhiteSpace(TxtFileNameTemplate.Text) ? "{Datum} {BelegNr} {Partner} {RechnungsNr} {Typ}" : TxtFileNameTemplate.Text)
            .Replace("{Datum}", "2026-12-13")
            .Replace("{Jahr}", "2026")
            .Replace("{Monat}", "12")
            .Replace("{BelegNr}", "B0042")
            .Replace("{Partner}", "Sanitaetshaus Mueller")
            .Replace("{RechnungsNr}", "RE-2026-15")
            .Replace("{Typ}", "Rechnung")
            .Replace("{Bereich}", "Bereitschaft")
            .Replace("{Betrag}", "45-00EUR")
            .Trim();

        TxtPreviewExample.Text = $"{folder}/{file}.pdf";
    }


    private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } || AppSession.Storage == null) return;

        try
        {
            string current = target switch
            {
                "DB" => TxtDbFolder.Text,
                "INBOX" => TxtInboxFolder.Text,
                "EXPENSE" => TxtExpenseTemplate.Text.Split('{')[0],
                "INCOME" => TxtIncomeTemplate.Text.Split('{')[0],
                _ => ""
            };

            var picker = new CloudFolderBrowserDialog(AppSession.Storage, "") { Owner = this };
            if (picker.ShowDialog() == true)
            {
                string picked = picker.SelectedRelativePath.Trim().Trim('/');
                switch (target)
                {
                    case "DB": TxtDbFolder.Text = picked; break;
                    case "INBOX":
                        TxtInboxFolder.Text = picked;
                        UpdateInboxVisualState();
                        break;
                    case "EXPENSE": TxtExpenseTemplate.Text = string.IsNullOrEmpty(picked) ? "{Jahr}" : $"{picked}/{{Jahr}}"; break;
                    case "INCOME": TxtIncomeTemplate.Text = string.IsNullOrEmpty(picked) ? "{Jahr}" : $"{picked}/{{Jahr}}"; break;
                    case "HTMLREPORT": 
                        TxtHtmlReportFolder.Text = picked; 
                        UpdateHtmlReportVisualState(); 
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Ordner-Auswahl konnte nicht geöffnet werden: " + ex.Message, "Hinweis");
        }
    }

    private void BtnAddCategory_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtNewCatName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        string sphere = (CmbNewCatSphere.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ideeller Bereich";
        var cat = new BookingCategory
        {
            Id = "",
            Name = name,
            Sphere = sphere,
            IsActive = true
        };
        _categories.Add(cat);
        EnsureUniqueCategoryId(cat);
        TxtNewCatName.Text = "";
    }

    private void BtnDeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BookingCategory cat }) return;
        if (MessageBox.Show(
            $"Kategorie '{cat.Name}' wirklich komplett löschen?\n\n" +
            "WARNUNG: Wenn diese Kategorie schon in älteren Buchungen verwendet wurde, stehen diese Buchungen danach ohne Kategorie da!\n" +
            "Nimm stattdessen lieber nur den Haken bei 'Aktiv' raus – dann bleibt sie in bestehenden Buchungen erhalten.",
            "Kategorie unwiderruflich löschen?", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            _categories.Remove(cat);
        }
    }
    private void BtnAddDepartment_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtNewDeptName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        var dept = new DepartmentItem { Id = "", Name = name, IsActive = true };
        _departments.Add(dept);
        EnsureUniqueDepartmentId(dept);
        TxtNewDeptName.Text = "";
    }

    private void BtnDeleteDepartment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DepartmentItem dept }) return;
        if (MessageBox.Show(
            $"Bereich '{dept.Name}' wirklich löschen?\n\nTipp: Nimm lieber nur den Haken bei 'Aktiv' raus, damit bestehende Buchungen ihre Zuordnung behalten.",
            "Bereich löschen?", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            _departments.Remove(dept);
        }
    }

    private void GridDepartments_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is not DepartmentItem dept) return;
        Dispatcher.BeginInvoke(new Action(() => EnsureUniqueDepartmentId(dept)));
    }

    private void EnsureUniqueDepartmentId(DepartmentItem target)
    {
        string slug = System.Text.RegularExpressions.Regex.Replace(
            (target.Name ?? "NEU").ToUpperInvariant()
                .Replace("Ä", "AE").Replace("Ö", "OE").Replace("Ü", "UE").Replace("ß", "SS"),
            @"[^A-Z0-9]+", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(slug)) slug = "NEU";

        string baseId = string.IsNullOrWhiteSpace(target.Id) ? $"BER_{slug}" : target.Id.Trim().ToUpperInvariant();
        string candidate = baseId;
        int counter = 2;

        while (_departments.Any(d => !ReferenceEquals(d, target) &&
                                     string.Equals(d.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseId}_{counter++}";
        }

        if (target.Id != candidate)
        {
            target.Id = candidate;
            GridDepartments.Items.Refresh();
        }
    }




    private void BtnAddAccount_Click(object sender, RoutedEventArgs e)
    {
        var setup = new BankSetupWindow { Owner = this };
        if (setup.ShowDialog() == true)
        {
            _accounts.Clear();
            foreach (var a in AppSession.Repo!.GetAllBankAccountsIncludingInactive().OrderBy(x => x.SortOrder))
                _accounts.Add(a);
        }
    }

    private void AccountCardField_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BankAccount acc })
            GridAccounts.SelectedItem = acc;
    }

    private void BtnMoveAccountUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = GridAccounts.SelectedIndex;
        if (idx <= 0) return;

        _accounts.Move(idx, idx - 1);
        GridAccounts.SelectedIndex = idx - 1;
    }

    private void BtnMoveAccountDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = GridAccounts.SelectedIndex;
        if (idx < 0 || idx >= _accounts.Count - 1) return;

        _accounts.Move(idx, idx + 1);
        GridAccounts.SelectedIndex = idx + 1;
    }

    private void BtnClearBankPins_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Alle im 7-Tage-Tresor gespeicherten Online-Banking-PINs jetzt löschen?",
            "Banking-Zugangsdaten löschen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            AppSession.Vault.ClearAllBankPins();
            MessageBox.Show("Alle gespeicherten Online-Banking-PINs wurden gelöscht. Beim nächsten Abruf wird die PIN wieder abgefragt.",
                "Gelöscht", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void BtnDeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BankAccount acc }) return;
        if (!AppSession.Repo!.TryDeleteBankAccount(acc.Id, AppSession.CurrentActor))
        {
            acc.IsActive = false;
            AppSession.Repo.UpsertBankAccount(acc, AppSession.CurrentActor);
            GridAccounts.Items.Refresh();
            MessageBox.Show("Konto enthält bereits Buchungen (lückenlose Historie) und wurde daher auf 'Inaktiv' gesetzt.", "Hinweis");
        }
        else
        {
            _accounts.Remove(acc);
        }
        if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();
    }

    private void BtnOpenSetup_Click(object sender, RoutedEventArgs e)
    {
        var setup = new InitialSetupWindow();
        setup.ShowDialog();
        LoadValues();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string expTpl = TxtExpenseTemplate.Text.Trim().Trim('/');
        string incTpl = TxtIncomeTemplate.Text.Trim().Trim('/');
        string htmlReportTpl = TxtHtmlReportFolder.Text.Trim().Trim('/');
        if (string.Equals(expTpl, "ausgang/{Jahr}", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(incTpl, "eingang/{Jahr}", StringComparison.OrdinalIgnoreCase))
        {
            if (MessageBox.Show(
                $"Es sind noch die Standard-Pfadvorlagen eingetragen:\n• Ausgaben: {expTpl}\n• Einnahmen: {incTpl}\n\nMöchtest du diese Standard-Pfade akzeptieren und verwenden?",
                "Standard-Pfade bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var cfg = AppSession.Config;
        cfg.VereinName = string.IsNullOrWhiteSpace(TxtVereinName.Text) ? "Verein" : TxtVereinName.Text.Trim();
        cfg.OwnOrganizationAliases = TxtOwnOrgAliases.Text.Trim();
        cfg.UserDisplayName = TxtUserName.Text.Trim();
        cfg.KassiererName = cfg.UserDisplayName;
        cfg.DbRelativeFolder = TxtDbFolder.Text.Trim().Trim('/');
        cfg.InboxRelativeFolder = TxtInboxFolder.Text.Trim().Trim('/');
        cfg.ExpensePathTemplate = expTpl;
        cfg.IncomePathTemplate = incTpl;
        cfg.HtmlReportRelativeFolder = htmlReportTpl;
        cfg.ReceiptFileNameTemplate = TxtFileNameTemplate.Text.Trim();
        cfg.DocumentTypes = TxtDocumentTypes.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToList();
        cfg.DepartmentItems = _departments.ToList();
        cfg.Departments = _departments
            .Where(d => d.IsActive && !string.IsNullOrWhiteSpace(d.Name))
            .Select(d => d.Name.Trim())
            .Distinct()
            .ToList();
        cfg.Categories = _categories.ToList();
        cfg.ShowFinTsDebugLog = ChkShowFinTsDebugLog.IsChecked == true;

        for (int i = 0; i < _accounts.Count; i++)
        {
            var a = _accounts[i];
            if (string.IsNullOrWhiteSpace(a.DisplayName))
                a.DisplayName = string.IsNullOrWhiteSpace(a.Iban) ? "Barkasse" : a.Iban;

            a.Iban = a.Iban?.Trim() ?? "";
            a.SortOrder = i;
            AppSession.Repo!.UpsertBankAccount(a, AppSession.CurrentActor);
        }

        AppSession.Repo!.SaveSharedOrgSettings(cfg, AppSession.CurrentActor);
        AppSession.SaveConfig(cfg);
        if (AppSession.Sync != null)
            await AppSession.Sync.PushAfterSaveAsync();

        DialogResult = true;
        Close();
    }

    private void GridCategories_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is not BookingCategory cat) return;
        Dispatcher.BeginInvoke(new Action(() => EnsureUniqueCategoryId(cat)));
    }

    private void EnsureUniqueCategoryId(BookingCategory target)
    {
        string prefix = (target.Sphere ?? "KAT").ToUpperInvariant() switch
        {
            string s when s.StartsWith("IDEE") => "IDEE",
            string s when s.StartsWith("ZWECK") => "ZWECK",
            string s when s.StartsWith("VERMOE") || s.StartsWith("VERMÖ") => "VERM",
            string s when s.StartsWith("WIRT") => "WIRT",
            string s when s.StartsWith("GELD") || s.StartsWith("TRANS") => "TR",
            _ => "KAT"
        };

        string slug = System.Text.RegularExpressions.Regex.Replace(
            (target.Name ?? "NEU").ToUpperInvariant()
                .Replace("Ä", "AE").Replace("Ö", "OE").Replace("Ü", "UE").Replace("ß", "SS"),
            @"[^A-Z0-9]+", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(slug)) slug = "NEU";

        string baseId = string.IsNullOrWhiteSpace(target.Id) ? $"{prefix}_{slug}" : target.Id.Trim().ToUpperInvariant();
        string candidate = baseId;
        int counter = 2;

        while (_categories.Any(c => !ReferenceEquals(c, target) &&
                                    string.Equals(c.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseId}_{counter++}";
        }

        if (target.Id != candidate)
        {
            target.Id = candidate;
            GridCategories.Items.Refresh();
        }
    }
}
