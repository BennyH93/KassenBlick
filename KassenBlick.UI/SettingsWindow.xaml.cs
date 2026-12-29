using KassenBlick.Core.Models;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace KassenBlick.UI;

public partial class SettingsWindow : Window
{
    private readonly ObservableCollection<BookingCategory> _categories = new();
    private readonly ObservableCollection<DepartmentItem> _departments = new();
    private readonly ObservableCollection<BankAccount> _accounts = new();
    private bool _hasSavedChanges;
    private bool _isDirty;
    private bool _isInitializing = true;
    private readonly ObservableCollection<RecurringBookingRule> _recurringRules = new();


    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_isDirty)
        {
            var res = MessageBox.Show(
                "Es gibt noch ungespeicherte Änderungen.\n\nMöchtest du die Änderungen vor dem Schließen speichern?",
                "Ungespeicherte Änderungen",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (res == MessageBoxResult.Yes)
            {
                if (!SaveSettingsCore())
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        if (_hasSavedChanges && DialogResult == null)
            DialogResult = true;
        base.OnClosing(e);
    }

    public SettingsWindow(int initialTabIndex = 0)
    {
        InitializeComponent();
        WindowStateHelper.Attach(this, "SettingsWindow");
        LoadValues();
        WireDirtyTracking();
        GridCategories.CellEditEnding += GridCategories_CellEditEnding;
        GridDepartments.CellEditEnding += GridDepartments_CellEditEnding;
        _isInitializing = false;

        if (initialTabIndex >= 0 && initialTabIndex < MainTabControl.Items.Count)
            MainTabControl.SelectedIndex = initialTabIndex;

        if (initialTabIndex == 1)
        {
            TxtSaveHint.Text = "Bitte prüfe/wähle jetzt noch deine Beleg-Ordner (Ablage, Ausgang, Eingang) und klicke auf 'Speichern'.";
            TxtSaveHint.Foreground = System.Windows.Media.Brushes.DarkBlue;
        }
    }

    private void WireDirtyTracking()
    {
        foreach (var tb in new[] { TxtVereinName, TxtOwnOrgAliases, TxtUserName, TxtDbFolder, TxtInboxFolder, TxtExpenseTemplate, TxtIncomeTemplate, TxtHtmlReportFolder, TxtFileNameTemplate, TxtDocumentTypes })
            tb.TextChanged += (_, _) => { if (!_isInitializing) _isDirty = true; };

        // Admin-/Debug-Modus nur nach Passwortabfrage ("admin") aktivieren
        ChkShowFinTsDebugLog.Checked += (_, _) =>
        {
            if (_isInitializing) return;

            if (!AdminPasswordDialog.Prompt(this))
            {
                _isInitializing = true;
                ChkShowFinTsDebugLog.IsChecked = false;
                _isInitializing = false;
                return;
            }

            _isDirty = true;
        };
        ChkShowFinTsDebugLog.Unchecked += (_, _) => { if (!_isInitializing) _isDirty = true; };
        _categories.CollectionChanged += (_, _) => { if (!_isInitializing) _isDirty = true; };
        _departments.CollectionChanged += (_, _) => { if (!_isInitializing) _isDirty = true; };
        _accounts.CollectionChanged += (_, _) => { if (!_isInitializing) _isDirty = true; };
        GridCategories.CellEditEnding += (_, _) => { if (!_isInitializing) _isDirty = true; };
        GridDepartments.CellEditEnding += (_, _) => { if (!_isInitializing) _isDirty = true; };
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

        // Dokumenttypen als kommagetrennte Zeichenkette ins Textfeld laden
        TxtDocumentTypes.Text = string.Join(", ", cfg.DocumentTypes);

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
        CmbColorTheme.ItemsSource = ThemeManager.AvailableThemes;
        CmbColorTheme.SelectedItem = ThemeManager.FindTheme(cfg.ColorTheme);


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

        _recurringRules.Clear();
        foreach (var r in cfg.RecurringRules) _recurringRules.Add(r);
        ListRecurringRules.ItemsSource = _recurringRules;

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

        string file = (string.IsNullOrWhiteSpace(TxtFileNameTemplate.Text) ? "{BelegID} {Partner} {RechnungsNr} {Typ}" : TxtFileNameTemplate.Text)
            .Replace("{BelegDatum}", "2026-12-13")
            .Replace("{Datum}", "2026-12-13")
            .Replace("{Jahr}", "2026")
            .Replace("{Monat}", "12")
            .Replace("{BelegID}", "B0042")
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
        SortCategoriesBySphere();

        GridCategories.SelectedItem = cat;
        GridCategories.ScrollIntoView(cat);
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
    private void TxtNewCatName_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            BtnAddCategory_Click(sender, e);
        }
    }

    private void TxtNewDeptName_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            BtnAddDepartment_Click(sender, e);
        }
    }

    private void BtnAddDepartment_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtNewDeptName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        var dept = new DepartmentItem { Id = "", Name = name, IsActive = true };
        _departments.Add(dept);
        EnsureUniqueDepartmentId(dept, refreshGrid: false);

        GridDepartments.SelectedItem = dept;
        GridDepartments.ScrollIntoView(dept);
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
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (string.IsNullOrWhiteSpace(dept.Id))
                EnsureUniqueDepartmentId(dept, refreshGrid: true);
        }));
    }

    private void EnsureUniqueDepartmentId(DepartmentItem target, bool refreshGrid = true)
    {
        if (!string.IsNullOrWhiteSpace(target.Id) &&
            !_departments.Any(d => !ReferenceEquals(d, target) &&
                                   string.Equals(d.Id, target.Id.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        int maxNumber = 0;
        foreach (var existing in _departments)
        {
            if (ReferenceEquals(existing, target) || string.IsNullOrWhiteSpace(existing.Id))
                continue;

            string id = existing.Id.Trim().ToUpperInvariant();
            if (id.StartsWith("BER-", StringComparison.Ordinal) &&
                int.TryParse(id[4..], out int num) &&
                num > maxNumber)
            {
                maxNumber = num;
            }
        }

        int nextNumber = maxNumber + 1;
        string candidate = $"BER-{nextNumber:D2}";
        while (_departments.Any(d => !ReferenceEquals(d, target) &&
                                     string.Equals(d.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            nextNumber++;
            candidate = $"BER-{nextNumber:D2}";
        }

        target.Id = candidate;

        if (refreshGrid &&
            GridDepartments.Items is System.ComponentModel.IEditableCollectionView view &&
            !view.IsEditingItem && !view.IsAddingNew)
        {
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
        if (!_isInitializing) _isDirty = true;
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
        _isInitializing = true;
        LoadValues();
        _isInitializing = false;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveSettingsCore())
            return;

        if (AppSession.Sync != null)
            await AppSession.Sync.PushAfterSaveAsync();

        TxtSaveHint.Foreground = System.Windows.Media.Brushes.DarkGreen;
        TxtSaveHint.Text = $"✔ Einstellungen um {DateTime.Now:HH:mm:ss} Uhr gespeichert.";
    }

    private bool SaveSettingsCore()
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
                return false;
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
        cfg.RecurringRules = _recurringRules.ToList();

        if (CmbColorTheme.SelectedItem is ColorThemeDefinition selectedTheme)
            cfg.ColorTheme = selectedTheme.Id;


        for (int i = 0; i < _accounts.Count; i++)
        {
            var a = _accounts[i];
            if (string.IsNullOrWhiteSpace(a.DisplayName))
                a.DisplayName = string.IsNullOrWhiteSpace(a.Iban) ? "Barkasse" : a.Iban;

            a.Iban = a.Iban?.Trim() ?? "";
            a.SortOrder = i;
            AppSession.Repo!.UpsertBankAccount(a, AppSession.CurrentActor);
        }

        // Kommagetrennte Dokumenttypen bereinigen, Duplikate entfernen und übernehmen
        var parsedDocTypes = TxtDocumentTypes.Text
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (parsedDocTypes.Count > 0)
            cfg.DocumentTypes = parsedDocTypes;

        AppSession.Repo!.SaveSharedOrgSettings(cfg, AppSession.CurrentActor);
        AppSession.SaveConfig(cfg);

        _isDirty = false;
        _hasSavedChanges = true;
        return true;
    }

    private void GridCategories_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is not BookingCategory cat) return;
        string header = e.Column.Header?.ToString() ?? "";

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (GridCategories.Items is System.ComponentModel.IEditableCollectionView editableView &&
                (editableView.IsEditingItem || editableView.IsAddingNew))
            {
                GridCategories.CommitEdit(DataGridEditingUnit.Row, true);
            }

            if (string.IsNullOrWhiteSpace(cat.Id) || header.Contains("Sphäre", StringComparison.OrdinalIgnoreCase))
            {
                cat.Id = "";
                EnsureUniqueCategoryId(cat, refreshGrid: false);
                SortCategoriesBySphere();
                GridCategories.SelectedItem = cat;
                GridCategories.ScrollIntoView(cat);
            }
        }));
    }

    private void EnsureUniqueCategoryId(BookingCategory target, bool refreshGrid = true)
    {
        string prefix = GetSpherePrefix(target.Sphere);

        if (!string.IsNullOrWhiteSpace(target.Id) &&
            !_categories.Any(c => !ReferenceEquals(c, target) &&
                                   string.Equals(c.Id, target.Id.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        int maxNumber = 0;
        foreach (var existing in _categories)
        {
            if (ReferenceEquals(existing, target) || string.IsNullOrWhiteSpace(existing.Id))
                continue;

            string id = existing.Id.Trim().ToUpperInvariant();
            if (id.StartsWith(prefix + "-", StringComparison.Ordinal) &&
                int.TryParse(id[(prefix.Length + 1)..], out int num) &&
                num > maxNumber)
            {
                maxNumber = num;
            }
        }

        int nextNumber = maxNumber + 1;
        string candidate = $"{prefix}-{nextNumber:D2}";
        while (_categories.Any(c => !ReferenceEquals(c, target) &&
                                    string.Equals(c.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            nextNumber++;
            candidate = $"{prefix}-{nextNumber:D2}";
        }

        target.Id = candidate;

        if (refreshGrid &&
            GridCategories.Items is System.ComponentModel.IEditableCollectionView view &&
            !view.IsEditingItem && !view.IsAddingNew)
        {
            GridCategories.Items.Refresh();
        }
    }

    private static string GetSpherePrefix(string? sphere)
    {
        return (sphere ?? "").Trim().ToUpperInvariant() switch
        {
            string s when s.StartsWith("IDEE") => "ID",
            string s when s.StartsWith("ZWECK") => "ZB",
            string s when s.StartsWith("VERMOE") || s.StartsWith("VERMÖ") => "VV",
            string s when s.StartsWith("WIRT") => "WG",
            string s when s.StartsWith("GELD") || s.StartsWith("TRANS") => "TR",
            _ => "KAT"
        };
    }

    private void SortCategoriesBySphere()
    {
        static int GetSphereOrder(string? sphere) => (sphere ?? "").Trim().ToUpperInvariant() switch
        {
            string s when s.StartsWith("IDEE") => 1,
            string s when s.StartsWith("ZWECK") => 2,
            string s when s.StartsWith("VERMOE") || s.StartsWith("VERMÖ") => 3,
            string s when s.StartsWith("WIRT") => 4,
            string s when s.StartsWith("GELD") || s.StartsWith("TRANS") => 5,
            _ => 99
        };

        var sorted = _categories
            .OrderBy(c => GetSphereOrder(c.Sphere))
            .ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _categories.Clear();
        foreach (var item in sorted)
            _categories.Add(item);
    }
    private void CmbColorTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbColorTheme.SelectedItem is ColorThemeDefinition theme)
        {
            ThemeManager.ApplyTheme(theme.Id);
            if (!_isInitializing) _isDirty = true;
        }
    }
    private void BtnAddRecurringRule_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new RecurringRuleDialog() { Owner = this };
        if (dlg.ShowDialog() == true) { _recurringRules.Add(dlg.Rule); _isDirty = true; }
    }

    private void BtnEditRecurringRule_Click(object sender, RoutedEventArgs e)
    {
        // Doppeltes Auslösen bei ListBox.MouseDoubleClick abfangen
        if (e is System.Windows.Input.MouseButtonEventArgs mb)
        {
            if (mb.Handled) return;
            mb.Handled = true;
        }

        if (ListRecurringRules.SelectedItem is not RecurringBookingRule rule) return;
        var dlg = new RecurringRuleDialog(existingRule: rule) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            if (dlg.ReplacedOldRule != null) _recurringRules.Add(dlg.Rule);
            ListRecurringRules.Items.Refresh();
            _isDirty = true;
        }
    }


    private void BtnDeleteRecurringRule_Click(object sender, RoutedEventArgs e)
    {
        if (ListRecurringRules.SelectedItem is not RecurringBookingRule rule) return;
        if (MessageBox.Show($"Regel '{rule.Name}' wirklich löschen?", "Regel löschen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        { _recurringRules.Remove(rule); _isDirty = true; }
    }

    private async void BtnRunRecurringRulesNow_Click(object sender, RoutedEventArgs e)
    {
        AppSession.Config.RecurringRules = _recurringRules.ToList();
        int count = KassenBlick.Core.Documents.RecurringRuleMatcher.ApplyRulesToTransactions(
            AppSession.Repo!.SearchTransactions(null), AppSession.Config, AppSession.Repo!, AppSession.CurrentActor);
        if (count > 0 && AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();
        MessageBox.Show($"Regeln geprüft: {count} offene Buchung(en) wurden automatisch ergänzt.", "Daueraufträge angewendet", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private async void BtnExportHtmlNow_Click(object sender, RoutedEventArgs e)
    {
        AppSession.Config.HtmlReportRelativeFolder = TxtHtmlReportFolder.Text.Trim();
        AppSession.SaveConfig(AppSession.Config);
        bool ok = await AppSession.ExportInteractiveHtmlReportAsync(forceEvenIfUnchanged: true);
        MessageBox.Show(ok
            ? "Die interaktive HTML-Finanzübersicht wurde erfolgreich neu erzeugt und hochgeladen!"
            : "Bitte zuerst einen gültigen Zielordner für die HTML-Übersicht eintragen.",
            "HTML-Übersicht", MessageBoxButton.OK, MessageBoxImage.Information);
    }

}
