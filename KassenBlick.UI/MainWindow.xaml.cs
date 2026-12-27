using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class MainWindow : Window
{
    private readonly System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>> _columnFilters = new(StringComparer.Ordinal);
    private System.Collections.Generic.List<TransactionEntry> _currentYearTransactions = new();

    private BankAccount? _selectedAccount;
    private TransactionEntry? _selectedTransaction;
    private bool _isDetailsOpen = true;
    private double _savedDetailsWidth = 370;
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(60) };
    private bool _isSyncChecking;
    private DateTime _lastCounterRefreshUtc = DateTime.MinValue;


    public MainWindow()
    {
        InitializeComponent();
        MenuAnsicht.Visibility = AppSession.Config.ShowFinTsDebugLog ? Visibility.Visible : Visibility.Collapsed;
        WindowStateHelper.Attach(this, "MainWindow");
        TxtHeaderVerein.Text = $"KassenBlick – {AppSession.Config.VereinName}";
        UpdateSyncStatusBar();

        _syncTimer.Tick += async (_, _) => await BackgroundReconnectAndSyncAsync();
        _syncTimer.Start();

        ReloadAccounts();

        Loaded += async (_, _) =>
        {
            if (AppSession.RequireFolderSetupOnStartup)
            {
                AppSession.RequireFolderSetupOnStartup = false;
                OpenSettingsDialog(initialTabIndex: 1);
            }
            await RefreshReceiptCountersAsync();
        };

        Activated += async (_, _) =>
        {
            if ((DateTime.UtcNow - _lastCounterRefreshUtc).TotalSeconds >= 5)
            {
                _lastCounterRefreshUtc = DateTime.UtcNow;
                await RefreshReceiptCountersAsync();
            }
        };


    }

    public void UpdateSyncStatusBar()
    {
        if (!AppSession.IsRemoteConfigured)
        {
            TxtSyncStatus.Text = "LOCAL MODE";
            TxtSyncStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
            return;
        }

        if (AppSession.Sync != null && AppSession.Sync.IsOnline)
        {
            string timeText = AppSession.Sync.LastSuccessfulSyncLocal.HasValue
                ? AppSession.Sync.LastSuccessfulSyncLocal.Value.ToString("dd.MM.yyyy HH:mm")
                : "verbunden";
            TxtSyncStatus.Text = $"Letzter Server-Abgleich: {timeText}";
            TxtSyncStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"));
        }
        else
        {
            string pendingNote = AppSession.Sync?.HasPendingLocalChanges == true ? " (ungesendete Änderungen)" : "";
            TxtSyncStatus.Text = $"OFFLINE – Lokaler Arbeitsmodus{pendingNote}";
            TxtSyncStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));
        }
    }

    private async Task BackgroundReconnectAndSyncAsync()
    {
        if (_isSyncChecking || !AppSession.IsRemoteConfigured || AppSession.Sync == null) return;
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            await RefreshReceiptCountersAsync();
            UpdateSyncStatusBar();
            return;
        }

        _isSyncChecking = true;
        try
        {
            bool wasOfflineBefore = !AppSession.Sync.IsOnline || AppSession.WasOffline;
            bool tokenOk = await AppSession.RefreshStorageTokenIfNeededAsync(interactive: false);
            if (!tokenOk)
            {
                UpdateSyncStatusBar();
                return;
            }

            var res = await AppSession.Sync.PullBeforeOpenAsync();
            await AppSession.ExportInteractiveHtmlReportAsync(forceEvenIfUnchanged: true);

            if (res.HasConflict)
            {
                _syncTimer.Stop();
                await AppSession.HandleSyncConflictInteractiveAsync(res.StatusMessage);
                ReloadTransactions();
                _syncTimer.Start();
            }
            else if (!res.IsOffline && wasOfflineBefore)
            {
                AppSession.WasOffline = false;
                TxtStatusBar.Text = res.StatusMessage.Contains("synchronisiert", StringComparison.OrdinalIgnoreCase)
                    ? "Online wieder verfügbar – Änderungen synchronisiert."
                    : "Online wieder verfügbar.";
            }
            UpdateSyncStatusBar();
        }
        finally
        {
            _isSyncChecking = false;
        }
    }

    private int _activeSideTabIndex; // 0 = Schnell-Übersicht, 1 = Offene Belege
    private Point _dragStartPoint;

    private void SetDetailsPanelOpen(bool open)
    {
        if (!open)
        {
            if (ColDetails.ActualWidth >= 260)
                _savedDetailsWidth = ColDetails.ActualWidth;

            ColDetails.MinWidth = 0;
            ColDetails.Width = new GridLength(0);
            ColSplitter.Width = new GridLength(0);
            SplitterDetails.Visibility = Visibility.Collapsed;
            BorderDetails.Visibility = Visibility.Collapsed;
            BtnToggleDetails.Content = "◀ Details";
            _isDetailsOpen = false;
        }
        else
        {
            BorderDetails.Visibility = Visibility.Visible;
            SplitterDetails.Visibility = Visibility.Visible;
            ColSplitter.Width = new GridLength(10);
            ColDetails.MinWidth = 260;
            ColDetails.Width = new GridLength(_savedDetailsWidth, GridUnitType.Pixel);
            BtnToggleDetails.Content = "Details ▶";
            _isDetailsOpen = true;
        }
        UpdateSideTabVisuals();
    }

    private void SwitchSideTab(int tabIndex)
    {
        _activeSideTabIndex = tabIndex;
        ViewTabDetails.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewTabOpenReceipts.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!_isDetailsOpen)
            SetDetailsPanelOpen(true);
        else
            UpdateSideTabVisuals();
    }

    private void UpdateSideTabVisuals()
    {
        var activeBg = (Brush)(Application.Current.TryFindResource("ThemePrimaryBrush") ?? Brushes.Navy);
        var activeFg = (Brush)(Application.Current.TryFindResource("ThemePrimaryForegroundBrush") ?? Brushes.White);
        var inactiveBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0"));
        var inactiveFg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155"));

        bool tab0Active = _isDetailsOpen && _activeSideTabIndex == 0;
        bool tab1Active = _isDetailsOpen && _activeSideTabIndex == 1;

        TabLipDetails.Background = tab0Active ? activeBg : inactiveBg;
        TabLipDetails.Foreground = tab0Active ? activeFg : inactiveFg;

        TabLipOpenReceipts.Background = tab1Active ? activeBg : inactiveBg;
        TabLipOpenReceipts.Foreground = tab1Active ? activeFg : inactiveFg;
    }


    private void BtnToggleDetails_Click(object sender, RoutedEventArgs e) => SetDetailsPanelOpen(!_isDetailsOpen);
    private void TabLipDetails_Click(object sender, RoutedEventArgs e) => SwitchSideTab(0);
    private void TabLipOpenReceipts_Click(object sender, RoutedEventArgs e) => SwitchSideTab(1);



    private void ReloadAccounts()
    {
        // Vorher ausgewähltes Konto merken (Id ist ein string)
        string? previousId = _selectedAccount?.Id;

        var accounts = AppSession.Repo!.GetAllBankAccounts();
        CmbAccounts.ItemsSource = accounts;

        if (accounts.Count > 0)
        {
            var match = !string.IsNullOrEmpty(previousId)
                ? accounts.FirstOrDefault(a => a.Id == previousId)
                : null;

            CmbAccounts.SelectedItem = match ?? accounts[0];
        }
        else
        {
            TxtStatusBar.Text = "Noch kein Konto eingerichtet – öffne oben 'Datei → Einstellungen...' und lege ein Bankkonto oder eine Handkasse an.";
        }
    }

    private bool _suppressYearFilterEvents;

    private void RefreshYearDropdown(int? preferYear = null)
    {
        if (AppSession.Repo == null || CmbYears == null) return;
        _suppressYearFilterEvents = true;

        int currentSelection = preferYear ?? (CmbYears.SelectedItem is int y ? y : DateTime.Today.Year);
        var years = AppSession.Repo.SearchTransactions(null)
            .Select(t => t.BookingDate.Year)
            .Append(DateTime.Today.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        CmbYears.ItemsSource = years;
        CmbYears.SelectedItem = years.Contains(currentSelection) ? currentSelection : years[0];
        _suppressYearFilterEvents = false;
    }

    private void CmbYears_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressYearFilterEvents) ReloadTransactions();
    }

    private void ChkTransitionPeriod_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressYearFilterEvents) ReloadTransactions();
    }

    private void CmbAccounts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedAccount = CmbAccounts.SelectedItem as BankAccount;
        if (_selectedAccount == null)
        {
            BtnNewManualBooking.Visibility = Visibility.Collapsed;
            return;
        }

        BtnNewManualBooking.Visibility = !_selectedAccount.IsAutomaticSync
            ? Visibility.Visible
            : Visibility.Collapsed;

        TxtAccountBalance.Text = $"Saldo: {_selectedAccount.CurrentBalance:N2} EUR";
        RefreshYearDropdown();
        ReloadTransactions();
    }

    private void ReloadTransactions()
    {
        if (_selectedAccount == null) return;
        string? query = string.IsNullOrWhiteSpace(TxtSearch.Text) ? null : TxtSearch.Text;

        int autoMatched = KassenBlick.Core.Services.RecurringRuleMatcher.ApplyRulesToTransactions(
            AppSession.Repo!.SearchTransactions(_selectedAccount.Id, null),
            AppSession.Config,
            AppSession.Repo!,
            AppSession.CurrentActor);
        if (autoMatched > 0 && AppSession.Sync != null)
            _ = AppSession.Sync.PushAfterSaveAsync();

        bool reverseDay = _selectedAccount.ReverseSameDayOrder;

        // Datum immer absteigend (neueste Tage oben); nur innerhalb desselben Tages umschaltbar
        var rawAccountTx = AppSession.Repo!.SearchTransactions(_selectedAccount.Id, null);
        var allAccountTx = (reverseDay
                ? rawAccountTx
                    .OrderByDescending(t => t.BookingDate.Date)
                    .ThenBy(t => t.CreatedAt)
                    .ThenBy(t => t.Id, StringComparer.Ordinal)
                : rawAccountTx
                    .OrderByDescending(t => t.BookingDate.Date)
                    .ThenByDescending(t => t.CreatedAt)
                    .ThenByDescending(t => t.Id, StringComparer.Ordinal))
            .ToList();

        decimal running = _selectedAccount.CurrentBalance;
        foreach (var tx in allAccountTx)
        {
            tx.RunningBalance = running;
            running -= tx.Amount;
        }

        // Fortlaufende Nummer je Kalenderjahr chronologisch (älteste -> neueste) mit derselben Tagesregel
        foreach (var yearGroup in allAccountTx.GroupBy(t => t.BookingDate.Year))
        {
            var orderedAsc = (reverseDay
                    ? yearGroup
                        .OrderBy(t => t.BookingDate.Date)
                        .ThenByDescending(t => t.CreatedAt)
                        .ThenByDescending(t => t.Id, StringComparer.Ordinal)
                    : yearGroup
                        .OrderBy(t => t.BookingDate.Date)
                        .ThenBy(t => t.CreatedAt)
                        .ThenBy(t => t.Id, StringComparer.Ordinal))
                .ToList();

            for (int i = 0; i < orderedAsc.Count; i++)
                orderedAsc[i].ReportNumber = i + 1;
        }

        // Danach Such- und Jahresfilter anwenden (RunningBalance bleibt dabei exakt erhalten!)
        var list = string.IsNullOrWhiteSpace(query)
            ? allAccountTx
            : AppSession.Repo!.SearchTransactions(_selectedAccount.Id, query);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var balanceMap = allAccountTx.ToDictionary(t => t.Id, t => t.RunningBalance);
            foreach (var tx in list)
                if (balanceMap.TryGetValue(tx.Id, out decimal rb)) tx.RunningBalance = rb;
        }

        if (CmbYears.SelectedItem is int selectedYear)
        {
            bool includeTransition = ChkTransitionPeriod.IsChecked == true;
            DateTime fromDate = includeTransition ? new DateTime(selectedYear - 1, 12, 1) : new DateTime(selectedYear, 1, 1);
            DateTime toDate = includeTransition ? new DateTime(selectedYear + 1, 1, 31) : new DateTime(selectedYear, 12, 31);
            list = list.Where(t => t.BookingDate.Date >= fromDate && t.BookingDate.Date <= toDate).ToList();
        }

        //GridTransactions.ItemsSource = list;
        string rangeInfo = ChkTransitionPeriod.IsChecked == true ? " (inkl. Dez/Jan-Übergangszeit)" : "";
        //TxtStatusBar.Text = $"{list.Count} Buchung(en) für {CmbYears.SelectedItem}{rangeInfo} geladen.";
        _currentYearTransactions = list;
        ApplyGridColumnFilters();


    }
    private static string GetColumnFilterValue(TransactionEntry tx, string header) => header switch
    {
        "Nr." => tx.ReportNumberDisplay,
        "Datum" => tx.BookingDate.ToString("dd.MM.yyyy"),
        "Empfänger / Auftraggeber" => tx.PartnerName ?? "",
        "Zweck / Interne Verwendung" => tx.PrimaryPurposeDisplay ?? "",
        "Bereich" => tx.Department ?? "",
        "Kategorie" => tx.CategoryName ?? "",
        "Ausgaben" => tx.ExpenseDisplay ?? "",
        "Einnahmen" => tx.IncomeDisplay ?? "",
        "Saldo" => $"{tx.RunningBalance:N2} €",
        "Status" => tx.StatusTooltip ?? "",
        _ => ""
    };

    private void ApplyGridColumnFilters()
    {
        var filtered = _currentYearTransactions.Where(tx =>
            _columnFilters.All(kv => kv.Value.Contains(GetColumnFilterValue(tx, kv.Key)))).ToList();

        GridTransactions.ItemsSource = filtered;
        string rangeInfo = ChkTransitionPeriod.IsChecked == true ? " (inkl. Dez/Jan-Übergangszeit)" : "";
        string filterInfo = _columnFilters.Count > 0 ? $" • {_columnFilters.Count} Spaltenfilter aktiv" : "";
        TxtStatusBar.Text = $"{filtered.Count} von {_currentYearTransactions.Count} Buchung(en) für {CmbYears.SelectedItem}{rangeInfo}{filterInfo}.";
    }

    private void BtnColumnFilter_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: string header }) return;

        var distinctValues = _currentYearTransactions
            .Select(tx => GetColumnFilterValue(tx, header))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var activeSet = _columnFilters.TryGetValue(header, out var existing)
            ? new System.Collections.Generic.HashSet<string>(existing, StringComparer.Ordinal)
            : new System.Collections.Generic.HashSet<string>(distinctValues, StringComparer.Ordinal);

        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = (UIElement)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true
        };

        var root = new StackPanel { Width = 260 };
        var search = new TextBox { Height = 26, Margin = new Thickness(0, 0, 0, 6), ToolTip = "Werte durchsuchen..." };
        var checkBoxes = distinctValues.Select(v => new CheckBox
        {
            Content = string.IsNullOrEmpty(v) ? "(Leer)" : v,
            Tag = v,
            IsChecked = activeSet.Contains(v),
            Margin = new Thickness(2, 2, 2, 2)
        }).ToList();

        var listPanel = new StackPanel();
        foreach (var cb in checkBoxes) listPanel.Children.Add(cb);
        search.TextChanged += (_, _) =>
        {
            string q = search.Text.Trim();
            foreach (var cb in checkBoxes)
                cb.Visibility = string.IsNullOrEmpty(q) || cb.Content.ToString()!.Contains(q, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        };

        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var btnClear = new Button { Content = "Alle", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
        var btnApply = new Button { Content = "Übernehmen", Padding = new Thickness(10, 3, 10, 3), FontWeight = FontWeights.SemiBold };
        btnClear.Click += (_, _) =>
        {
            _columnFilters.Remove(header);
            ApplyGridColumnFilters();
            popup.IsOpen = false;
        };
        btnApply.Click += (_, _) =>
        {
            var chosen = checkBoxes.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToHashSet(StringComparer.Ordinal);
            if (chosen.Count == distinctValues.Count) _columnFilters.Remove(header);
            else _columnFilters[header] = chosen;
            ApplyGridColumnFilters();
            popup.IsOpen = false;
        };

        btnBar.Children.Add(btnClear);
        btnBar.Children.Add(btnApply);
        root.Children.Add(search);
        root.Children.Add(new ScrollViewer { Content = listPanel, MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(btnBar);

        popup.Child = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = root
        };
        popup.IsOpen = true;
    }

    private void CommandFind_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        TxtSearch.Focus();
        TxtSearch.SelectAll();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        BtnClearSearch.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (string.IsNullOrEmpty(TxtSearch.Text))
            ReloadTransactions();
    }

    private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
    {
        TxtSearch.Clear();
        TxtSearch.Focus();
    }

    private void BtnSearch_Click(object sender, RoutedEventArgs e) => ReloadTransactions();
    private void TxtSearch_KeyUp(object sender, KeyEventArgs e) { 
        if (e.Key == Key.Enter) ReloadTransactions();
        if (e.Key == Key.Escape) { TxtSearch.Clear(); return; }
    }

    private void GridTransactions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedTransaction = GridTransactions.SelectedItem as TransactionEntry;
        PanelDetails.IsEnabled = _selectedTransaction != null;
        if (_selectedTransaction == null) return;

        TxtQuickPartner.Text = string.IsNullOrWhiteSpace(_selectedTransaction.PartnerName) ? "(Ohne Empfänger)" : _selectedTransaction.PartnerName;
        var bank = !string.IsNullOrWhiteSpace(_selectedTransaction.PartnerIban) ? AppSession.BankCatalog.FindByIban(_selectedTransaction.PartnerIban) : null;
        string bankSuffix = bank != null ? $" ({bank.BankName}, {bank.City})" : "";
        TxtQuickIban.Text = string.IsNullOrWhiteSpace(_selectedTransaction.PartnerIban) ? "IBAN: nicht übermittelt" : $"IBAN: {_selectedTransaction.PartnerIban}{bankSuffix}";

        TxtQuickPurpose.Text = string.IsNullOrWhiteSpace(_selectedTransaction.Purpose) ? "(Kein Verwendungszweck)" : _selectedTransaction.Purpose;
        TxtQuickCategory.Text = string.IsNullOrWhiteSpace(_selectedTransaction.CategoryName)
            ? $"Bereich: {_selectedTransaction.Department}  •  Kategorie offen"
            : $"Bereich: {_selectedTransaction.Department}  •  {_selectedTransaction.Sphere} → {_selectedTransaction.CategoryName}";

        string invNo = !string.IsNullOrWhiteSpace(_selectedTransaction.InvoiceNumber)
            ? _selectedTransaction.InvoiceNumber
            : KassenBlick.Core.Documents.DocumentTextExtractor.DetectInvoiceNumber($"{_selectedTransaction.Purpose} {_selectedTransaction.CustomerRef} {_selectedTransaction.EndToEndId}");
        TxtQuickInvoiceNumber.Text = string.IsNullOrWhiteSpace(invNo) ? "–" : invNo;

        string approval = string.IsNullOrWhiteSpace(_selectedTransaction.ApprovedBy) ? "Offen" : _selectedTransaction.ApprovedBy;
        string notes = string.IsNullOrWhiteSpace(_selectedTransaction.InternalNotes) ? "Keine Notiz" : _selectedTransaction.InternalNotes;
        TxtQuickApprovalNotes.Text = $"Freigabe: {approval}\nNotiz: {notes}";

        ListAttachments.ItemsSource = AppSession.Repo!.GetAttachmentsForTransaction(_selectedTransaction.Id);
    }

    private void BtnOpenDetailDialog_Click(object sender, RoutedEventArgs e) => OpenDetailDialog();
    private void GridTransactions_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenDetailDialog();

    private void OpenDetailDialog()
    {
        if (_selectedTransaction == null) return;
        var detailWin = new TransactionDetailWindow(_selectedTransaction) { Owner = this };
        detailWin.ShowDialog();
        if (detailWin.HasChanges)
        {
            ReloadTransactions();
            _ = RefreshReceiptCountersAsync();
        }

    }

    private async void BtnAttachReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTransaction == null) return;
        var dlg = new OpenFileDialog { Filter = "Belege & E-Mails|*.pdf;*.eml;*.jpg;*.jpeg;*.png;*.xml|Alle Dateien|*.*" };
        if (dlg.ShowDialog() == true) await AttachFileAsync(dlg.FileName);
    }

    private async void DetailPanel_Drop(object sender, DragEventArgs e)
    {
        if (_selectedTransaction == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        foreach (string file in (string[])e.Data.GetData(DataFormats.FileDrop)) await AttachFileAsync(file);
    }

    private void ListSideOpenReceipts_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
    }

    private void ListSideOpenReceipts_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        Point pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        if (ListSideOpenReceipts.SelectedItem is ReceiptAttachment att)
        {
            var data = new DataObject(typeof(ReceiptAttachment), att);
            DragDrop.DoDragDrop(ListSideOpenReceipts, data, DragDropEffects.Move);
        }
    }

    private async void ListSideOpenReceipts_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListSideOpenReceipts.SelectedItem is ReceiptAttachment att)
            await EditOpenAttachmentAsync(att);
    }

    private static TransactionEntry? FindTransactionUnderMouse(DataGrid grid, DragEventArgs e)
    {
        DependencyObject? dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);
        return (dep as DataGridRow)?.Item as TransactionEntry;
    }

    private void GridTransactions_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(ReceiptAttachment)))
        {
            var rowTx = FindTransactionUnderMouse(GridTransactions, e);
            if (rowTx != null && rowTx.Status == BookingStatus.Draft)
            {
                GridTransactions.SelectedItem = rowTx;
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void BtnSideEditOpenReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (ListSideOpenReceipts.SelectedItem is ReceiptAttachment att)
            await EditOpenAttachmentAsync(att);
    }

    private async Task EditOpenAttachmentAsync(ReceiptAttachment att)
    {
        if (AppSession.Storage == null) return;
        await AppSession.RefreshStorageTokenIfNeededAsync();
        byte[] data = await AppSession.Storage.ReadFileBytesAsync(att.RelativeFilePath);
        string tmp = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(att.RelativeFilePath)}");
        try
        {
            await File.WriteAllBytesAsync(tmp, data);
            var dlg = new ReceiptCaptureWindow(tmp, fixedTransaction: null, inboxRelativePath: null, editingAttachment: att) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.WasArchived)
            {
                await RefreshReceiptCountersAsync();
                ReloadTransactions();
            }
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }


    private async void BtnSideAssignOpenReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (ListSideOpenReceipts.SelectedItem is not ReceiptAttachment att) return;
        if (_selectedTransaction == null)
        {
            MessageBox.Show("Bitte zuerst links eine Buchung anklicken.", "Keine Buchung ausgewählt");
            return;
        }
        await AssignAttachmentToTransactionInteractiveAsync(att, _selectedTransaction);
    }
    private async void BtnSideDeleteOpenReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (ListSideOpenReceipts.SelectedItem is not ReceiptAttachment att)
        {
            MessageBox.Show("Bitte zuerst einen offenen Beleg in der Liste auswählen.", "Hinweis");
            return;
        }
        if (MessageBox.Show($"Offenen Beleg '{att.DisplayTitle}' wirklich endgültig aus Archiv und Datenbank löschen?",
            "Endgültig löschen?", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try { if (AppSession.Storage != null) await AppSession.Storage.DeleteFileAsync(att.RelativeFilePath); } catch { }
        AppSession.Repo!.DeleteAttachmentPermanently(att.Id, null, att.StoredFileName, AppSession.CurrentActor);
        if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();

        await RefreshReceiptCountersAsync();
        TxtStatusBar.Text = $"🗑️ Offener Beleg '{att.StoredFileName}' gelöscht.";
    }

    private async Task AssignAttachmentToTransactionInteractiveAsync(ReceiptAttachment att, TransactionEntry targetTx)
    {
        if (targetTx.Status == BookingStatus.Locked)
        {
            MessageBox.Show("Diese Buchung ist bereits abgelegt und kann keinen neuen Beleg mehr erhalten.",
                "Buchung abgelegt", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Nur nachfragen, wenn am Beleg ein Betrag hinterlegt ist und dieser vom Buchungsbetrag abweicht
        if (att.Amount.HasValue && Math.Abs(Math.Abs(att.Amount.Value) - Math.Abs(targetTx.Amount)) > 0.01m)
        {
            var confirm = MessageBox.Show(
                $"Hinweis: Der erkannte Belegbetrag ({Math.Abs(att.Amount.Value):N2} €) weicht vom Buchungsbetrag ({Math.Abs(targetTx.Amount):N2} €) ab.\n\n" +
                $"Trotzdem der Buchung vom {targetTx.BookingDate:dd.MM.yyyy} ({targetTx.PartnerName}) zuordnen?",
                "Abweichender Betrag – trotzdem zuordnen?", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var previousCursor = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            TxtStatusBar.Text = $"⏳ Ordne Beleg '{att.StoredFileName}' zu und synchronisiere...";

            await AppSession.RefreshStorageTokenIfNeededAsync();
            string? warning = await AppSession.ReceiptStorage!.AssignAndRelocateIfNeededAsync(att, targetTx, AppSession.CurrentActor);
            if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();

            ReloadTransactions();
            await RefreshReceiptCountersAsync();
            TxtStatusBar.Text = $"✔ Beleg '{att.StoredFileName}' zugeordnet.";

            if (!string.IsNullOrWhiteSpace(warning))
                MessageBox.Show(warning, "Hinweis zum Beleg-Archiv", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Zuordnung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = previousCursor;
        }
    }


    private async void GridTransactions_Drop(object sender, DragEventArgs e)
    {
        // Fall 1: Offener Beleg aus der rechten Seitenleiste wurde auf eine Zeile gezogen
        if (e.Data.GetDataPresent(typeof(ReceiptAttachment)) &&
            e.Data.GetData(typeof(ReceiptAttachment)) is ReceiptAttachment att)
        {
            var targetTx = FindTransactionUnderMouse(GridTransactions, e) ?? _selectedTransaction;
            if (targetTx != null)
                await AssignAttachmentToTransactionInteractiveAsync(att, targetTx);
            return;
        }

        // Fall 2: Externe Datei (PDF/EML) vom Desktop/Explorer wurde hineingezogen
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        string file = ((string[])e.Data.GetData(DataFormats.FileDrop))[0];
        var droppedRowTx = FindTransactionUnderMouse(GridTransactions, e);
        if (droppedRowTx != null && droppedRowTx.Status == BookingStatus.Draft)
        {
            GridTransactions.SelectedItem = droppedRowTx;
            await AttachFileAsync(file);
            return;
        }

        var matches = AppSession.Matcher!.FindMatchingTransactions(file, _selectedAccount?.Id);
        if (matches.Count > 0)
        {
            GridTransactions.SelectedItem = matches[0].Transaction;
            await AttachFileAsync(file);
            TxtStatusBar.Text = $"Smart-Match ({matches[0].ConfidenceScore}%): {matches[0].MatchReason}";
        }
    }

    private void BtnOpenSettings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsDialog(initialTabIndex: 0);
        MenuAnsicht.Visibility = AppSession.Config.ShowFinTsDebugLog ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSettingsDialog(int initialTabIndex)
    {
        var win = new SettingsWindow(initialTabIndex) { Owner = this };
        if (win.ShowDialog() == true)
        {
            TxtHeaderVerein.Text = $"KassenBlick – {AppSession.Config.VereinName}";
            ReloadAccounts();
            _ = RefreshReceiptCountersAsync();
        }
        UpdateSideTabVisuals();
    }

    public async Task RefreshReceiptCountersAsync()
    {
        try
        {
            // 1. Offene (vorerfasste) Belege aus der Datenbank zählen & Seitenleiste füllen
            var openList = AppSession.Repo?.GetUnassignedAttachments() ?? new System.Collections.Generic.List<ReceiptAttachment>();
            TxtTabLipOpenReceipts.Text = $"Offene Belege ({openList.Count})";
            ListSideOpenReceipts.ItemsSource = openList;



            // 2. Überwachte Ablage prüfen (wenn leer = deaktiviert)
            string inboxFolder = AppSession.Config.InboxRelativeFolder?.Trim().Trim('/') ?? "";
            if (string.IsNullOrWhiteSpace(inboxFolder) || AppSession.Storage == null)
            {
                BtnInboxCounter.Visibility = Visibility.Collapsed;
                return;
            }

            BtnInboxCounter.Visibility = Visibility.Visible;
            await AppSession.RefreshStorageTokenIfNeededAsync(interactive: false);
            var files = await AppSession.Storage.ListFilesAsync(inboxFolder);
            BtnInboxCounter.Content = $"📥 Neue Belege ({files.Count})";
        }
        catch
        {
            BtnInboxCounter.Content = "📥 Neue Belege (?)";
        }
    }

    private async void BtnOpenReceiptInbox_Click(object sender, RoutedEventArgs e)
    {
        string inboxFolder = AppSession.Config.InboxRelativeFolder?.Trim().Trim('/') ?? "";
        if (string.IsNullOrWhiteSpace(inboxFolder) || AppSession.Storage == null)
        {
            MessageBox.Show("Die überwachte Beleg-Ablage ist deaktiviert. Du kannst sie unter 'Einstellungen → 2. Ordner & Beleg-Benennung' jederzeit aktivieren.", "Beleg-Ablage deaktiviert");
            return;
        }

        try
        {
            await AppSession.RefreshStorageTokenIfNeededAsync();
            var files = await AppSession.Storage.ListFilesAsync(inboxFolder);
            if (files.Count == 0)
            {
                MessageBox.Show($"Im Ablage-Ordner '{inboxFolder}' liegen aktuell keine neuen Belege.", "Beleg-Ablage leer", MessageBoxButton.OK, MessageBoxImage.Information);
                await RefreshReceiptCountersAsync();
                return;
            }

            var items = files.Select(f => new { RelativePath = f, FileName = Path.GetFileName(f) }).ToList();
            var picker = new Window
            {
                Title = $"Neue Belege in Ablage ({files.Count})",
                Width = 650,
                Height = 420,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
            };

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lbl = new TextBlock { Text = "Wähle einen Beleg aus der Ablage aus (oder arbeite alle nacheinander ab):", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            Grid.SetRow(lbl, 0);
            root.Children.Add(lbl);

            var lb = new ListBox { ItemsSource = items, DisplayMemberPath = "FileName", SelectedIndex = 0 };
            Grid.SetRow(lb, 1);
            root.Children.Add(lb);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnDeleteInbox = new Button
            {
                Content = "🗑️ Löschen",
                Height = 34,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEE2E2")),
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"))
            };
            var btnAll = new Button { Content = "Alle der Reihe nach", Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            var btnOne = new Button
            {
                Content = "Ausgewählten Beleg erfassen",
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOne.SetResourceReference(Control.BackgroundProperty, "ThemePrimaryBrush");
            btnOne.SetResourceReference(Control.ForegroundProperty, "ThemePrimaryForegroundBrush");

            btnDeleteInbox.Click += async (_, _) =>
            {
                if (lb.SelectedIndex < 0 || lb.SelectedIndex >= files.Count) return;
                string targetRel = files[lb.SelectedIndex];
                if (MessageBox.Show($"Datei '{Path.GetFileName(targetRel)}' wirklich endgültig aus der Beleg-Ablage löschen?",
                    "Aus Ablage löschen?", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                await AppSession.Storage!.DeleteFileAsync(targetRel);
                files.RemoveAt(lb.SelectedIndex);
                lb.ItemsSource = files.Select(f => new { RelativePath = f, FileName = Path.GetFileName(f) }).ToList();
                if (files.Count > 0) lb.SelectedIndex = 0;
                picker.Title = $"Neue Belege in Ablage ({files.Count})";
                await RefreshReceiptCountersAsync();
                if (files.Count == 0) picker.Close();
            };

            bool processAll = false;
            btnAll.Click += (_, _) => { processAll = true; picker.DialogResult = true; };
            btnOne.Click += (_, _) => { if (lb.SelectedItem != null) picker.DialogResult = true; };
            lb.MouseDoubleClick += (_, _) => { if (lb.SelectedItem != null) picker.DialogResult = true; };

            bar.Children.Add(btnDeleteInbox);
            bar.Children.Add(btnAll);
            bar.Children.Add(btnOne);
            Grid.SetRow(bar, 2);
            root.Children.Add(bar);

            picker.Content = root;
            if (picker.ShowDialog() == true)
            {
                if (processAll)
                {
                    foreach (string relPath in files)
                    {
                        bool cont = await ProcessSingleInboxFileAsync(relPath);
                        // Sofort nach jedem einzelnen Beleg die sichtbaren Zähler & Buchungs-Icons aktualisieren!
                        ReloadTransactions();
                        await RefreshReceiptCountersAsync();
                        if (!cont) break;
                    }
                }
                else if (lb.SelectedIndex >= 0 && lb.SelectedIndex < files.Count)
                {
                    await ProcessSingleInboxFileAsync(files[lb.SelectedIndex]);
                    ReloadTransactions();
                    await RefreshReceiptCountersAsync();
                }
            }


            ReloadTransactions();
            await RefreshReceiptCountersAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Fehler beim Laden der Beleg-Ablage: " + ex.Message, "Beleg-Ablage", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private enum EmlImportChoice { Cancel, AttachmentsOnly, EmailAndAttachments, EmailOnly }

    private EmlImportChoice AskEmlImportChoice(KassenBlick.Core.Documents.ExtractedDocumentInfo emlInfo, string fileName)
    {
        var primaryBg = (Brush)(Application.Current.TryFindResource("ThemePrimaryBrush") ?? Brushes.Navy);
        var primaryFg = (Brush)(Application.Current.TryFindResource("ThemePrimaryForegroundBrush") ?? Brushes.White);

        var win = new Window
        {
            Title = $"E-Mail-Freigabe prüfen – {fileName}",
            Width = 660,
            Height = 460,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lblHeader = new TextBlock
        {
            Text = $"Absender / Freigabe: {emlInfo.SuggestedSenderOrApprover}\nEnthaltene Anhänge ({emlInfo.EmbeddedAttachments.Count}): {string.Join(", ", emlInfo.EmbeddedAttachments.Select(a => a.FileName))}",
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(lblHeader, 0);
        root.Children.Add(lblHeader);

        var txtBody = new TextBox
        {
            Text = emlInfo.FullText,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1"))
        };
        Grid.SetRow(txtBody, 1);
        root.Children.Add(txtBody);

        var lblHint = new TextBlock
        {
            Text = "Wie möchtest du diese E-Mail verarbeiten?",
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
            Margin = new Thickness(0, 10, 0, 6)
        };
        Grid.SetRow(lblHint, 2);
        root.Children.Add(lblHint);

        EmlImportChoice choice = EmlImportChoice.Cancel;
        var btnBar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };

        Button MakeBtn(string text, EmlImportChoice c, bool primary = false)
        {
            var b = new Button
            {
                Content = text,
                Height = 34,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(6, 4, 0, 0),
                Background = primary ? primaryBg : Brushes.White,
                Foreground = primary ? primaryFg : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
                FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold,
                BorderThickness = primary ? new Thickness(0) : new Thickness(1)
            };
            b.Click += (_, _) => { choice = c; win.DialogResult = true; };
            return b;
        }

        btnBar.Children.Add(MakeBtn("Abbrechen", EmlImportChoice.Cancel));
        btnBar.Children.Add(MakeBtn("Nur E-Mail", EmlImportChoice.EmailOnly));
        btnBar.Children.Add(MakeBtn("E-Mail + Anhänge", EmlImportChoice.EmailAndAttachments));
        btnBar.Children.Add(MakeBtn("Nur Anhänge (Absender = Freigabe)", EmlImportChoice.AttachmentsOnly, primary: true));

        Grid.SetRow(btnBar, 3);
        root.Children.Add(btnBar);

        win.Content = root;
        win.ShowDialog();
        return choice;
    }

    private async Task AttachFileAsync(string filePath)
    {
        if (_selectedTransaction == null) return;
        await ProcessFileInteractiveAsync(filePath, fixedTransaction: _selectedTransaction, inboxRelativePath: null);
        UpdateSyncStatusBar();
        ReloadTransactions();
        await RefreshReceiptCountersAsync();
    }

    private async Task<bool> ProcessSingleInboxFileAsync(string relPath)
    {
        byte[] bytes = await AppSession.Storage!.ReadFileBytesAsync(relPath);
        string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(relPath)}");
        try
        {
            await File.WriteAllBytesAsync(tempFile, bytes);
            return await ProcessFileInteractiveAsync(tempFile, fixedTransaction: null, inboxRelativePath: relPath);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    private static readonly System.Collections.Generic.HashSet<string> SupportedReceiptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".xml", ".jpg", ".jpeg", ".png", ".bmp", ".txt", ".csv", ".eml"
    };

    private async Task<bool> ProcessFileInteractiveAsync(string filePath, TransactionEntry? fixedTransaction, string? inboxRelativePath)
    {
        bool isEml = Path.GetExtension(filePath).Equals(".eml", StringComparison.OrdinalIgnoreCase);
        if (isEml)
        {
            var emlInfo = KassenBlick.Core.Documents.DocumentTextExtractor.AnalyzeFile(
                filePath, AppSession.Config.VereinName, AppSession.Config.OwnOrganizationAliases);

            EmlImportChoice choice = emlInfo.EmbeddedAttachments.Count > 0
                ? AskEmlImportChoice(emlInfo, Path.GetFileName(filePath))
                : EmlImportChoice.EmailOnly;

            if (choice == EmlImportChoice.Cancel)
                return false;

            var unsupportedFiles = new System.Collections.Generic.List<string>();
            var archivedNamesForMailPdf = new System.Collections.Generic.List<string>();
            bool abortedByUser = false;

            if (choice is EmlImportChoice.AttachmentsOnly or EmlImportChoice.EmailAndAttachments)
            {
                foreach (var att in emlInfo.EmbeddedAttachments)
                {
                    string ext = Path.GetExtension(att.FileName);
                    if (string.IsNullOrWhiteSpace(ext) || !SupportedReceiptExtensions.Contains(ext))
                    {
                        unsupportedFiles.Add(att.FileName);
                        archivedNamesForMailPdf.Add($"{att.FileName} (nicht unterstützt)");
                        continue;
                    }

                    string tempAtt = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{att.FileName}");
                    string? convertedPdf = null;
                    try
                    {
                        await File.WriteAllBytesAsync(tempAtt, att.Content);
                        string fileForCapture = tempAtt;
                        if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp")
                        {
                            convertedPdf = ImageToCompactPdfConverter.ConvertImageToCompactPdf(tempAtt);
                            fileForCapture = convertedPdf;
                        }

                        var attDlg = new ReceiptCaptureWindow(fileForCapture, fixedTransaction, inboxRelativePath: null) { Owner = this };
                        attDlg.EnableDiscardMode();
                        attDlg.ShowDialog();

                        if (attDlg.WasArchived)
                        {
                            string finalName = string.IsNullOrWhiteSpace(attDlg.ArchivedStoredFileName)
                                ? Path.GetFileName(fileForCapture)
                                : attDlg.ArchivedStoredFileName;
                            archivedNamesForMailPdf.Add(finalName);
                        }
                        else if (attDlg.WasDiscarded)
                        {
                            archivedNamesForMailPdf.Add($"{att.FileName} (verworfen)");
                        }
                        else
                        {
                            abortedByUser = true;
                            break;
                        }
                    }
                    finally
                    {
                        if (File.Exists(tempAtt)) File.Delete(tempAtt);
                        if (!string.IsNullOrEmpty(convertedPdf) && File.Exists(convertedPdf)) File.Delete(convertedPdf);
                    }

                }
            }

            if (abortedByUser)
            {
                TxtStatusBar.Text = "Vorgang abgebrochen – E-Mail bleibt in der Ablage erhalten (bereits gespeicherte Anhänge wurden archiviert).";
                return false;
            }

            if (choice is EmlImportChoice.EmailAndAttachments or EmlImportChoice.EmailOnly)
            {
                string? tempMailPdf = null;
                try
                {
                    tempMailPdf = await EmailToPdfConverter.ConvertEmlToCleanPdfAsync(filePath, archivedNamesForMailPdf);
                    var emlDlg = new ReceiptCaptureWindow(tempMailPdf, fixedTransaction, inboxRelativePath: null) { Owner = this };
                    emlDlg.ShowDialog();
                    if (!emlDlg.WasArchived)
                    {
                        TxtStatusBar.Text = "E-Mail-Erfassung abgebrochen – E-Mail bleibt in der Ablage erhalten.";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Die E-Mail konnte nicht als PDF aufbereitet werden:\n\n{ex.Message}",
                        "Fehler bei E-Mail-PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempMailPdf) && File.Exists(tempMailPdf))
                        File.Delete(tempMailPdf);
                }
            }

            if (unsupportedFiles.Count > 0)
            {
                MessageBox.Show(
                    "Hinweis: Folgende Anhänge der E-Mail haben ein nicht unterstütztes Dateiformat und konnten nicht verwertet werden:\n\n• " +
                    string.Join("\n• ", unsupportedFiles) +
                    "\n\n(Unterstützt werden: PDF, XML/XRechnung, JPG, PNG, BMP, TXT, CSV)",
                    "Nicht verwertbare Anhänge übersprungen",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            if (!string.IsNullOrWhiteSpace(inboxRelativePath) && AppSession.Storage != null)
            {
                await AppSession.Storage.DeleteFileAsync(inboxRelativePath);
                AppSession.Repo?.AppendAuditEntry(AppSession.CurrentActor, "E-Mail aus Ablage verarbeitet", "Inbox", inboxRelativePath, Path.GetFileName(inboxRelativePath));
            }

            TxtStatusBar.Text = $"✔ E-Mail '{Path.GetFileName(filePath)}' vollständig verarbeitet.";
            return true;
        }

        var (looseFileForCapture, tempConvertedPdf) = ImageToCompactPdfConverter.PrepareForCapture(filePath);
        try
        {
            var dlg = new ReceiptCaptureWindow(looseFileForCapture, fixedTransaction, inboxRelativePath) { Owner = this };
            dlg.ShowDialog();
            if (dlg.WasArchived)
                TxtStatusBar.Text = $"✔ Beleg '{Path.GetFileName(filePath)}' geprüft & archiviert.";
            return dlg.WasArchived || dlg.WasSkipped;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempConvertedPdf) && File.Exists(tempConvertedPdf))
                File.Delete(tempConvertedPdf);
        }
    }

    private async void BtnOpenUnassignedReceipts_Click(object sender, RoutedEventArgs e)
    {
        var openList = AppSession.Repo!.GetUnassignedAttachments();
        if (openList.Count == 0)
        {
            MessageBox.Show("Aktuell gibt es keine vorerfassten / offenen Belege.", "Offene Belege", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var win = new Window
        {
            Title = $"Offene / vorerfasste Belege ({openList.Count})",
            Width = 780,
            Height = 460,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = "Diese Belege sind bereits geprüft & archiviert, warten aber noch auf die zugehörige Kontobewegung:",
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var lb = new ListBox { ItemsSource = openList };
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("DisplayTitle"));
        factory.SetValue(TextBlock.PaddingProperty, new Thickness(6, 6, 6, 6));
        lb.ItemTemplate = new DataTemplate { VisualTree = factory };
        Grid.SetRow(lb, 1);
        root.Children.Add(lb);

        lb.MouseDoubleClick += async (_, _) =>
        {
            if (lb.SelectedItem is not ReceiptAttachment att) return;
            await AppSession.RefreshStorageTokenIfNeededAsync();
            byte[] data = await AppSession.Storage!.ReadFileBytesAsync(att.RelativeFilePath);
            string tmp = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(att.RelativeFilePath)}");
            try
            {
                await File.WriteAllBytesAsync(tmp, data);
                var editDlg = new ReceiptCaptureWindow(tmp, fixedTransaction: null, inboxRelativePath: null, editingAttachment: att) { Owner = win };
                if (editDlg.ShowDialog() == true && editDlg.WasArchived)
                {
                    var refreshed = AppSession.Repo!.GetUnassignedAttachments();
                    lb.ItemsSource = refreshed;
                    win.Title = $"Offene / vorerfasste Belege ({refreshed.Count})";
                    await RefreshReceiptCountersAsync();
                    ReloadTransactions();
                }
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        };

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnDeleteOpen = new Button
        {
            Content = "🗑️ Endgültig löschen",
            Height = 34,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEE2E2")),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"))
        };
        var btnOpenPdf = new Button { Content = "Beleg öffnen", Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
        var btnAssign = new Button
        {
            Content = "🔗 Mit ausgewählter Hauptfenster-Buchung verknüpfen",
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F766E")),
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            BorderThickness = new Thickness(0)
        };

        btnDeleteOpen.Click += async (_, _) =>
        {
            if (lb.SelectedItem is not ReceiptAttachment att)
            {
                MessageBox.Show("Bitte zuerst einen offenen Beleg in der Liste auswählen.", "Hinweis");
                return;
            }
            if (MessageBox.Show($"Offenen Beleg '{att.DisplayTitle}' wirklich endgültig aus Archiv und Datenbank löschen?",
                "Endgültig löschen?", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            try { if (AppSession.Storage != null) await AppSession.Storage.DeleteFileAsync(att.RelativeFilePath); } catch { }
            AppSession.Repo!.DeleteAttachmentPermanently(att.Id, null, att.StoredFileName, AppSession.CurrentActor);
            if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();

            var refreshed = AppSession.Repo!.GetUnassignedAttachments();
            lb.ItemsSource = refreshed;
            win.Title = $"Offene / vorerfasste Belege ({refreshed.Count})";
            await RefreshReceiptCountersAsync();
        };

        btnOpenPdf.Click += async (_, _) =>
        {
            if (lb.SelectedItem is not ReceiptAttachment att) return;
            byte[] data = await AppSession.Storage!.ReadFileBytesAsync(att.RelativeFilePath);
            string tmp = Path.Combine(Path.GetTempPath(), Path.GetFileName(att.RelativeFilePath));
            await File.WriteAllBytesAsync(tmp, data);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tmp) { UseShellExecute = true });
        };

        btnAssign.Click += async (_, _) =>
        {
            if (lb.SelectedItem is not ReceiptAttachment att)
            {
                MessageBox.Show("Bitte zuerst einen offenen Beleg in der Liste auswählen.", "Hinweis");
                return;
            }
            if (_selectedTransaction == null)
            {
                MessageBox.Show("Bitte zuerst im Hauptfenster die Ziel-Buchung anklicken, mit der dieser Beleg verknüpft werden soll.", "Keine Buchung ausgewählt");
                return;
            }
            if (MessageBox.Show($"Beleg '{att.StoredFileName}' wirklich mit der Buchung vom {_selectedTransaction.BookingDate:dd.MM.yyyy} ({_selectedTransaction.PartnerName}, {_selectedTransaction.Amount:N2} €) verknüpfen?",
                "Zuordnung bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            await AppSession.ReceiptStorage!.AssignAndRelocateIfNeededAsync(att, _selectedTransaction, AppSession.CurrentActor);
            await AppSession.Sync!.PushAfterSaveAsync();
            win.DialogResult = true;
            win.Close();
        };

        btnPanel.Children.Add(btnDeleteOpen);
        btnPanel.Children.Add(btnOpenPdf);
        btnPanel.Children.Add(btnAssign);
        Grid.SetRow(btnPanel, 2);
        root.Children.Add(btnPanel);

        win.Content = root;
        if (win.ShowDialog() == true)
        {
            ReloadTransactions();
            await RefreshReceiptCountersAsync();
        }
    }

    private bool _isAutoSavingOnExit;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Lokales Rolling-Backup der Datenbank erstellen (behält die letzten 5 Stände)
        try
        {
            string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KassenBlick");
            string? dbFile = Directory.Exists(appDataDir)
                ? Directory.GetFiles(appDataDir, "*.db").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;

            if (!string.IsNullOrEmpty(dbFile) && File.Exists(dbFile))
            {
                string backupDir = Path.Combine(appDataDir, "Backups");
                Directory.CreateDirectory(backupDir);
                string todayPrefix = $"KassenBlick_Backup_{DateTime.Now:yyyy-MM-dd_HH-mm}";
                if (!Directory.GetFiles(backupDir, todayPrefix + "*").Any())
                {
                    File.Copy(dbFile, Path.Combine(backupDir, $"{todayPrefix}.db"), overwrite: true);
                    foreach (var old in new DirectoryInfo(backupDir).GetFiles("KassenBlick_Backup_*.db").OrderByDescending(f => f.CreationTimeUtc).Skip(5))
                        old.Delete();
                }
            }
        }
        catch { }

        string targetFolder = AppSession.Config.HtmlReportRelativeFolder?.Trim().Trim('/') ?? "";
        if (_isAutoSavingOnExit || string.IsNullOrWhiteSpace(targetFolder) || AppSession.Repo == null || AppSession.Storage == null)
        {
            base.OnClosing(e);
            return;
        }

        long latestSeq = AppSession.Repo.GetAllAuditLogs().LastOrDefault()?.SequenceNumber ?? 0;
        if (latestSeq == AppSession.Config.LastHtmlReportAuditSeq)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        _isAutoSavingOnExit = true;
        TxtStatusBar.Text = "Aktualisiere interaktiven Kassenbericht in der Vereinsablage...";

        try
        {
            await AppSession.ExportInteractiveHtmlReportAsync(forceEvenIfUnchanged: false);
        }
        catch { /* Offline beim Schließen darf das Beenden nie blockieren */ }
        finally
        {
            Close();
        }

    }

    private async void BtnOpenHtmlPreview_Click(object sender, RoutedEventArgs e)
    {
        string targetFolder = AppSession.Config.HtmlReportRelativeFolder?.Trim().Trim('/') ?? "";
        if (string.IsNullOrWhiteSpace(targetFolder) || AppSession.Storage == null)
        {
            MessageBox.Show(
                "Bitte zuerst in den Einstellungen einen Zielordner für die HTML-Finanzübersicht festlegen.",
                "HTML-Übersicht",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var previousCursor = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;

            // Zuerst die reguläre Export-Methode ausführen, damit die Datei im Zielordner aktuell ist
            bool exported = await AppSession.ExportInteractiveHtmlReportAsync(forceEvenIfUnchanged: true);
            if (!exported)
            {
                MessageBox.Show(
                    $"Die HTML-Übersicht konnte nicht im Ordner '{targetFolder}' gespeichert werden.",
                    "HTML-Übersicht",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var htmlFiles = (await AppSession.Storage.ListFilesAsync(targetFolder))
                .Where(f => f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (htmlFiles.Count == 0)
            {
                MessageBox.Show(
                    $"Im Ordner '{targetFolder}' wurde keine HTML-Datei gefunden.",
                    "HTML-Übersicht",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            int selectedYear = CmbYears.SelectedItem is int y ? y : DateTime.Today.Year;
            string relHtml = htmlFiles.FirstOrDefault(f => f.Contains(selectedYear.ToString(), StringComparison.Ordinal))
                             ?? htmlFiles[0];

            // Immer den frisch geschriebenen Inhalt aus dem Speicher laden, nie eine alte Browser-/Temp-Kopie
            byte[] freshBytes = await AppSession.Storage.ReadFileBytesAsync(relHtml);
            string openPath = Path.Combine(Path.GetTempPath(), Path.GetFileName(relHtml));
            await File.WriteAllBytesAsync(openPath, freshBytes);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(openPath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show("HTML-Übersicht konnte nicht geöffnet werden:\n\n" + ex.Message,
                "HTML-Übersicht", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = previousCursor;
        }
    }



}
