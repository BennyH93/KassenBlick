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
    private BankAccount? _selectedAccount;
    private TransactionEntry? _selectedTransaction;
    private bool _isDetailsOpen = true;
    private double _savedDetailsWidth = 370;
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(60) };
    private bool _isSyncChecking;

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

    private void BtnToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_isDetailsOpen)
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
    }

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

        // Alle Buchungen des Kontos chronologisch absteigend laden, um den laufenden Saldo exakt vom CurrentBalance rückwärts zu berechnen
        var allAccountTx = AppSession.Repo!.SearchTransactions(_selectedAccount.Id, null)
            .OrderByDescending(t => t.BookingDate)
            .ThenByDescending(t => t.CreatedAt)
            .ToList();

        decimal running = _selectedAccount.CurrentBalance;
        foreach (var tx in allAccountTx)
        {
            tx.RunningBalance = running;
            running -= tx.Amount;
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

        GridTransactions.ItemsSource = list;
        string rangeInfo = ChkTransitionPeriod.IsChecked == true ? " (inkl. Dez/Jan-Übergangszeit)" : "";
        TxtStatusBar.Text = $"{list.Count} Buchung(en) für {CmbYears.SelectedItem}{rangeInfo} geladen.";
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

    private async void GridTransactions_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        string file = ((string[])e.Data.GetData(DataFormats.FileDrop))[0];
        var matches = AppSession.Matcher!.FindMatchingTransactions(file, _selectedAccount?.Id);
        if (matches.Count > 0)
        {
            GridTransactions.SelectedItem = matches[0].Transaction;
            await AttachFileAsync(file);
            TxtStatusBar.Text = $"Smart-Match ({matches[0].ConfidenceScore}%): {matches[0].MatchReason}";
        }
    }

    private async Task AttachFileAsync(string filePath)
    {
        if (_selectedTransaction == null) return;
        var dlg = new ReceiptCaptureWindow(filePath, fixedTransaction: _selectedTransaction) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.WasArchived)
        {
            UpdateSyncStatusBar();
            ReloadTransactions();
            await RefreshReceiptCountersAsync();
            TxtStatusBar.Text = $"Beleg '{Path.GetFileName(filePath)}' geprüft & archiviert.";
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
    }
    public async Task RefreshReceiptCountersAsync()
    {
        try
        {
            // 1. Offene (vorerfasste) Belege aus der Datenbank zählen
            int openCount = AppSession.Repo?.GetUnassignedAttachments().Count ?? 0;
            BtnOpenReceiptsCounter.Content = $"⏳ Offene Belege ({openCount})";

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
            var btnOne = new Button { Content = "Ausgewählten Beleg erfassen", Height = 34, Padding = new Thickness(14, 0, 14, 0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F766E")), Foreground = Brushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true };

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
                        if (!cont) break;
                    }
                }
                else if (lb.SelectedIndex >= 0 && lb.SelectedIndex < files.Count)
                {
                    await ProcessSingleInboxFileAsync(files[lb.SelectedIndex]);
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

    private async Task<bool> ProcessSingleInboxFileAsync(string relPath)
    {
        byte[] bytes = await AppSession.Storage!.ReadFileBytesAsync(relPath);
        string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(relPath)}");
        try
        {
            await File.WriteAllBytesAsync(tempFile, bytes);
            var dlg = new ReceiptCaptureWindow(tempFile, fixedTransaction: null, inboxRelativePath: relPath) { Owner = this };
            dlg.ShowDialog();
            return dlg.WasArchived || dlg.WasSkipped;
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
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
            await AppSession.RefreshStorageTokenIfNeededAsync(interactive: false);
            int year = DateTime.Today.Year;
            var allTx = AppSession.Repo.SearchTransactions(null);
            var yearTx = allTx.Where(t => t.BookingDate.Year == year).ToList();

            int depth = string.IsNullOrEmpty(targetFolder) ? 0 : targetFolder.Split('/').Length;
            string upPrefix = string.Concat(Enumerable.Repeat("../", depth));

            var txLinks = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>();
            foreach (var tx in yearTx)
            {
                var active = AppSession.Repo.GetAttachmentsForTransaction(tx.Id)
                    .Where(a => a.Status == AttachmentStatus.Active)
                    .Select(a => upPrefix + a.RelativeFilePath.Replace('\\', '/').TrimStart('/'))
                    .ToList();
                if (active.Count > 0) txLinks[tx.Id] = active;
            }

            string html = KassenBlick.Core.Export.InteractiveHtmlReportBuilder.BuildReportHtml(
                AppSession.Config.VereinName, year, AppSession.Repo.GetAllBankAccountsIncludingInactive(), yearTx, allTx, txLinks);

            string relHtmlPath = string.IsNullOrEmpty(targetFolder)
                ? $"Kassenbericht_{year}_Interaktiv.html"
                : $"{targetFolder}/Kassenbericht_{year}_Interaktiv.html";

            var bom = System.Text.Encoding.UTF8.GetPreamble();
            var body = System.Text.Encoding.UTF8.GetBytes(html);
            byte[] payload = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, payload, 0, bom.Length);
            Buffer.BlockCopy(body, 0, payload, bom.Length, body.Length);

            await AppSession.Storage.WriteFileBytesAsync(relHtmlPath, payload);
            AppSession.Config.LastHtmlReportAuditSeq = latestSeq;
            AppSession.SaveConfig(AppSession.Config);
        }
        catch { /* Offline beim Schließen darf das Beenden nie blockieren */ }
        finally
        {
            Close();
        }
    }

}
