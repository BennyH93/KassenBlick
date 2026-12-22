using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class TransactionDetailWindow : Window
{
    private readonly TransactionEntry _tx;
    private bool _editModeUnlocked;
    private bool _coreDataUnlocked;
    public bool HasChanges { get; private set; }

    public TransactionDetailWindow(TransactionEntry tx)
    {
        InitializeComponent();
        WindowStateHelper.Attach(this, "TransactionDetailWindow");
        _tx = tx;
        LoadTransactionDisplay();
        UpdateLockState();
        RefreshAttachmentsAndHistory();
    }

    private void LoadTransactionDisplay()
    {
        TxtPartner.Text = string.IsNullOrWhiteSpace(_tx.PartnerName) ? "(Ohne Empfängername)" : _tx.PartnerName;
        var bankInfo = !string.IsNullOrWhiteSpace(_tx.PartnerIban) ? AppSession.BankCatalog.FindByIban(_tx.PartnerIban) : null;
        string bankSuffix = bankInfo != null ? $"  ({bankInfo.BankName}, {bankInfo.City})" : "";
        string bicSuffix = !string.IsNullOrWhiteSpace(_tx.PartnerBic) ? $"  •  BIC: {_tx.PartnerBic}" : "";

        TxtPartnerIban.Text = string.IsNullOrWhiteSpace(_tx.PartnerIban)
            ? "IBAN: nicht übermittelt"
            : $"IBAN: {_tx.PartnerIban}{bicSuffix}{bankSuffix}";

        string bookingType = !string.IsNullOrWhiteSpace(_tx.BookingText) ? $"  •  {_tx.BookingText}" : "";
        TxtDateInfo.Text = $"Buchung: {_tx.BookingDate:dd.MM.yyyy}  •  Wertstellung: {_tx.ValueDate:dd.MM.yyyy}{bookingType}";

        var refs = new List<string>();
        if (!string.IsNullOrWhiteSpace(_tx.EndToEndId)) refs.Add($"EREF: {_tx.EndToEndId}");
        if (!string.IsNullOrWhiteSpace(_tx.MandateId)) refs.Add($"MREF: {_tx.MandateId}");
        if (!string.IsNullOrWhiteSpace(_tx.CustomerRef)) refs.Add($"Ref: {_tx.CustomerRef}");
        string refLine = refs.Count > 0 ? $"\n\n[{string.Join("  |  ", refs)}]" : "";
        TxtPurpose.Text = (string.IsNullOrWhiteSpace(_tx.Purpose) ? "(Kein Verwendungszweck)" : _tx.Purpose) + refLine;

        TxtAmount.Text = $"{_tx.Amount:N2} €";
        TxtAmount.Foreground = _tx.Amount < 0
            ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"))
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669"));
        if (FindName("TxtRunningBalanceAfter") is TextBlock lblBalanceAfter)
            lblBalanceAfter.Text = $"Kontostand danach: {_tx.RunningBalance:N2} €";

        var deptList = new List<string> { "" };
        deptList.AddRange(AppSession.Config.Departments);
        CmbDepartments.ItemsSource = deptList;
        CmbDepartments.SelectedItem = string.IsNullOrWhiteSpace(_tx.Department) ? "" : _tx.Department;

        var catList = new List<BookingCategory>
        {
            new() { Id = "", Name = "", Sphere = "" }
        };
        catList.AddRange(AppSession.Config.Categories.Where(c => c.IsActive || c.Id == _tx.CategoryId));
        CmbCategories.ItemsSource = catList;
        CmbCategories.SelectedItem = string.IsNullOrWhiteSpace(_tx.CategoryId)
            ? catList[0]
            : catList.FirstOrDefault(c => c.Id == _tx.CategoryId) ?? catList[0];

        TxtApprovedBy.Text = _tx.ApprovedBy;

        string detectedBankInv = KassenBlick.Core.Documents.DocumentTextExtractor.DetectInvoiceNumber($"{_tx.Purpose} {_tx.CustomerRef} {_tx.EndToEndId}");
        TxtInvoiceNumber.Text = !string.IsNullOrWhiteSpace(_tx.InvoiceNumber) ? _tx.InvoiceNumber : detectedBankInv;
        string detectedCustNo = KassenBlick.Core.Documents.DocumentTextExtractor.DetectCustomerNumber($"{_tx.Purpose} {_tx.CustomerRef} {_tx.EndToEndId}");
        TxtCustomerNumber.Text = !string.IsNullOrWhiteSpace(_tx.CustomerNumber) ? _tx.CustomerNumber : detectedCustNo;


        TxtNotes.Text = _tx.InternalNotes;
        TxtReportNumber.Text = _tx.EffectiveReportNumber > 0
            ? _tx.EffectiveReportNumber.ToString(CultureInfo.InvariantCulture)
            : "";

    }

    private void UpdateLockState()
    {
        bool isDraft = _tx.Status == BookingStatus.Draft;
        bool canEdit = isDraft || _editModeUnlocked;

        CmbDepartments.IsEnabled = canEdit;
        CmbCategories.IsEnabled = canEdit;
        TxtApprovedBy.IsEnabled = canEdit;
        TxtInvoiceNumber.IsEnabled = canEdit;
        TxtCustomerNumber.IsEnabled = canEdit;

        TxtNotes.IsEnabled = canEdit;
        BtnSave.IsEnabled = canEdit;
        BtnAttach.IsEnabled = canEdit;
        BtnAttachFromInbox.IsEnabled = canEdit;
        BtnRemoveAttachment.Visibility = isDraft ? Visibility.Visible : Visibility.Collapsed;
        BtnReplaceAttachment.IsEnabled = canEdit;

        BtnLockBuchung.Visibility = isDraft ? Visibility.Visible : Visibility.Collapsed;
        BtnUnlockEdit.Visibility = (!isDraft && !_editModeUnlocked) ? Visibility.Visible : Visibility.Collapsed;
        BtnUnlockCoreData.Visibility = (canEdit && !_coreDataUnlocked) ? Visibility.Visible : Visibility.Collapsed;
        PanelCoreDataEdit.Visibility = _coreDataUnlocked ? Visibility.Visible : Visibility.Collapsed;

        TxtStatusBadge.Text = isDraft ? "Entwurf (bearbeitbar)"
                        : _editModeUnlocked ? "Buchung abgelegt – Korrekturmodus aktiv" : "Buchung abgelegt (geschützt)";

        if (!isDraft)
        {
            BadgeStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"));
            TxtStatusBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
        }
        bool isAdminDebug = AppSession.Config.ShowFinTsDebugLog;
        TxtReportNumber.IsReadOnly = !isAdminDebug;
        TxtReportNumber.Background = isAdminDebug
            ? Brushes.White
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F9"));

    }
    private void BtnUnlockEdit_Click(object sender, RoutedEventArgs e) { _editModeUnlocked = true; UpdateLockState(); }

    private void BtnUnlockCoreData_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Möchtest du wirklich die Bank-Grunddaten (Empfänger, IBAN, Betrag, Verwendungszweck) bearbeiten?\n\nDies sollte nur bei einem nachweislichen Einlesefehler der Bank erfolgen.",
            "1. Sicherheitsabfrage – Grunddaten", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (MessageBox.Show("Letzte Bestätigung: Jede Änderung an Grunddaten wird unveränderbar mit Alt- und Neuwert im Änderungs- & Prüfprotokoll festgehalten. Fortfahren?",
            "2. Bestätigung – Änderungsprotokollierung", MessageBoxButton.YesNo, MessageBoxImage.Stop) != MessageBoxResult.Yes)
            return;

        TxtEditPartner.Text = _tx.PartnerName;
        TxtEditIban.Text = _tx.PartnerIban;
        TxtEditAmount.Text = _tx.Amount.ToString("0.00", CultureInfo.CurrentCulture);
        TxtEditPurpose.Text = _tx.Purpose;
        _coreDataUnlocked = true;
        UpdateLockState();
    }

    private void BtnRawLog_Click(object sender, RoutedEventArgs e)
    {
        string raw = _tx.RawBankData?.Trim() ?? "";

        if (!raw.StartsWith("Import-Verfahren:", StringComparison.OrdinalIgnoreCase))
        {
            var acc = AppSession.Repo?.GetAllBankAccountsIncludingInactive().FirstOrDefault(a => a.Id == _tx.BankAccountId);
            string method = acc?.IsAutomaticSync == true ? "FinTS / HBCI Online-Banking" : "Manuelle Buchungserfassung";
            string accountLabel = acc != null ? acc.DisplayName : _tx.BankAccountId;
            string createdLocal = _tx.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");

            string header =
                $"Import-Verfahren: {method}\n" +
                $"Konto:            {accountLabel}\n" +
                $"Erfasst am:       {createdLocal} Uhr\n" +
                $"------------------------------------------------------------";

            raw = string.IsNullOrWhiteSpace(raw)
                ? $"{header}\nKeine weiteren Bank-Rohdaten vorhanden."
                : $"{header}\n{raw}";
        }

        var win = new Window { Title = "Bank-Rohdaten (Original-Import)", Width = 650, Height = 480, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var tb = new TextBox
        {
            Text = raw,
            IsReadOnly = true,
            Margin = new Thickness(12),
            Padding = new Thickness(10),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        win.Content = tb;
        win.ShowDialog();
    }

    private void RefreshAttachmentsAndHistory()
    {
        ListAttachments.ItemsSource = AppSession.Repo!.GetAttachmentsForTransaction(_tx.Id);
        ListHistory.ItemsSource = AppSession.Repo!.GetHistoryForTransaction(_tx.Id);
    }

    private async void BtnAttach_Click(object sender, RoutedEventArgs e)
    {
        if (!BtnAttach.IsEnabled) return;
        var dlg = new OpenFileDialog { Filter = "Belege & E-Mails|*.pdf;*.eml;*.jpg;*.jpeg;*.png;*.xml|Alle Dateien|*.*" };
        if (dlg.ShowDialog() == true) await AttachFileAsync(dlg.FileName);
    }

    private async void BtnAttachFromInbox_Click(object sender, RoutedEventArgs e)
    {
        if (!BtnAttachFromInbox.IsEnabled) return;

        try
        {
            await AppSession.RefreshStorageTokenIfNeededAsync();
            string inboxFolder = AppSession.Config.InboxRelativeFolder?.Trim().Trim('/') ?? "";
            var inboxFiles = (!string.IsNullOrWhiteSpace(inboxFolder) && AppSession.Storage != null)
                ? await AppSession.Storage.ListFilesAsync(inboxFolder)
                : new List<string>();

            var openAttachments = AppSession.Repo!.GetUnassignedAttachments();

            if (inboxFiles.Count == 0 && openAttachments.Count == 0)
            {
                MessageBox.Show("Es liegen aktuell weder neue Dateien in der Ablage noch vorerfasste offene Belege vor.", "Keine offenen Belege", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new Window
            {
                Title = "Beleg aus Ablage oder offenen Belegen wählen",
                Width = 680,
                Height = 440,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
            };

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tabs = new TabControl();

            var inboxItems = inboxFiles.Select(f => new { RelativePath = f, FileName = Path.GetFileName(f) }).ToList();
            var lbInbox = new ListBox { ItemsSource = inboxItems, DisplayMemberPath = "FileName", SelectedIndex = inboxItems.Count > 0 ? 0 : -1 };
            tabs.Items.Add(new TabItem { Header = $"📥 Neue Belege in Ablage ({inboxFiles.Count})", Content = lbInbox });

            var lbOpen = new ListBox { ItemsSource = openAttachments, DisplayMemberPath = "DisplayTitle", SelectedIndex = openAttachments.Count > 0 ? 0 : -1 };
            tabs.Items.Add(new TabItem { Header = $"⏳ Vorerfasste offene Belege ({openAttachments.Count})", Content = lbOpen });

            if (inboxFiles.Count == 0 && openAttachments.Count > 0) tabs.SelectedIndex = 1;

            Grid.SetRow(tabs, 0);
            root.Children.Add(tabs);
            var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnCancel = new Button { Content = "Abbrechen", Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            var btnOk = new Button { Content = "Auswählen & Zuordnen", Height = 34, Padding = new Thickness(16, 0, 16, 0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F766E")), Foreground = Brushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true };

            btnCancel.Click += (_, _) => picker.Close();
            btnOk.Click += (_, _) => picker.DialogResult = true;
            lbInbox.MouseDoubleClick += (_, _) => { if (lbInbox.SelectedIndex >= 0) picker.DialogResult = true; };
            lbOpen.MouseDoubleClick += (_, _) => { if (lbOpen.SelectedItem != null) picker.DialogResult = true; };

            btnBar.Children.Add(btnCancel);
            btnBar.Children.Add(btnOk);
            Grid.SetRow(btnBar, 1);
            root.Children.Add(btnBar);

            picker.Content = root;
            if (picker.ShowDialog() != true) return;

            if (tabs.SelectedIndex == 0 && lbInbox.SelectedIndex >= 0)
            {
                string relPath = inboxFiles[lbInbox.SelectedIndex];
                byte[] bytes = await AppSession.Storage!.ReadFileBytesAsync(relPath);
                string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(relPath)}");
                try
                {
                    await File.WriteAllBytesAsync(tempFile, bytes);
                    var capture = new ReceiptCaptureWindow(tempFile, fixedTransaction: _tx, inboxRelativePath: relPath) { Owner = this };
                    if (capture.ShowDialog() == true && capture.WasArchived)
                    {
                        LoadTransactionDisplay();
                        HasChanges = true;
                        RefreshAttachmentsAndHistory();
                    }
                }
                finally
                {
                    if (File.Exists(tempFile)) File.Delete(tempFile);
                }
            }
            else if (tabs.SelectedIndex == 1 && lbOpen.SelectedItem is ReceiptAttachment att)
            {
                await AppSession.ReceiptStorage!.AssignAndRelocateIfNeededAsync(att, _tx, AppSession.CurrentActor);
                await AppSession.Sync!.PushAfterSaveAsync();
                HasChanges = true;
                RefreshAttachmentsAndHistory();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Fehler beim Laden der Ablage: " + ex.Message, "Beleg-Ablage", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!BtnAttach.IsEnabled || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        foreach (string file in (string[])e.Data.GetData(DataFormats.FileDrop)) await AttachFileAsync(file);
    }

    private async Task AttachFileAsync(string filePath)
    {
        try
        {
            var dlg = new ReceiptCaptureWindow(filePath, fixedTransaction: _tx) { Owner = this };
            if (dlg.ShowDialog() != true || !dlg.WasArchived) return;

            var extracted = KassenBlick.Core.Documents.DocumentTextExtractor.AnalyzeFile(filePath);
            foreach (var embedded in extracted.EmbeddedAttachments)
            {
                string tempEmbedded = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{embedded.FileName}");
                try
                {
                    await File.WriteAllBytesAsync(tempEmbedded, embedded.Content);
                    var subDlg = new ReceiptCaptureWindow(tempEmbedded, fixedTransaction: _tx) { Owner = this };
                    subDlg.ShowDialog();
                }
                finally
                {
                    if (File.Exists(tempEmbedded)) File.Delete(tempEmbedded);
                }
            }

            LoadTransactionDisplay();
            HasChanges = true;
            RefreshAttachmentsAndHistory();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Hinweis beim Beleg-Anhängen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnRemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (_tx.Status != BookingStatus.Draft) return;
        if (ListAttachments.SelectedItem is not ReceiptAttachment selected)
        {
            MessageBox.Show("Bitte zuerst einen Beleg in der Liste auswählen.", "Hinweis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var choice = MessageBox.Show(
            $"Was soll mit dem Beleg '{selected.DisplayTitle}' passieren?\n\n" +
            "• JA = Zuordnung lösen & zurück in '⏳ Offene Belege' legen (empfohlen – Beleg geht nicht verloren)\n" +
            "• NEIN = Beleg endgültig aus Archiv & Datenbank löschen (nur bei Fehldatei)\n" +
            "• ABBRECHEN = Nichts ändern",
            "Beleg von Buchung entfernen",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (choice == MessageBoxResult.Cancel) return;

        if (choice == MessageBoxResult.Yes)
        {
            AppSession.Repo!.UnassignAttachmentFromTransaction(selected.Id, _tx.Id, selected.StoredFileName, AppSession.CurrentActor);
        }
        else
        {
            try
            {
                if (AppSession.Storage != null && !string.IsNullOrWhiteSpace(selected.RelativeFilePath))
                    await AppSession.Storage.DeleteFileAsync(selected.RelativeFilePath);
            }
            catch { }
            AppSession.Repo!.DeleteAttachmentPermanently(selected.Id, _tx.Id, selected.StoredFileName, AppSession.CurrentActor);
        }

        if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();
        HasChanges = true;
        RefreshAttachmentsAndHistory();
    }
    private async void BtnReplaceAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (ListAttachments.SelectedItem is not ReceiptAttachment selected || selected.IsReplaced)
        {
            MessageBox.Show("Bitte zuerst einen aktiven Beleg in der Liste auswählen.", "Hinweis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string reason = PromptReason($"Warum soll '{selected.OriginalFileName}' deaktiviert / ersetzt werden?");
        if (string.IsNullOrWhiteSpace(reason)) return;

        string? newAttId = null;
        if (MessageBox.Show("Möchtest du direkt eine neue Ersatz-Datei (PDF/Bild) auswählen?", "Ersatzbeleg hochladen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            var dlg = new OpenFileDialog { Filter = "Belege & E-Mails|*.pdf;*.eml;*.jpg;*.jpeg;*.png;*.xml|Alle Dateien|*.*" };
            if (dlg.ShowDialog() == true)
            {
                string docType = Path.GetExtension(dlg.FileName).Equals(".eml", StringComparison.OrdinalIgnoreCase) ? "E-Mail-Freigabe" : "Rechnung";
                var newAtt = await AppSession.ReceiptStorage!.AttachFileToTransactionAsync(_tx, dlg.FileName, docType, AppSession.CurrentActor);
                newAttId = newAtt.Id;
            }
        }
        AppSession.Repo!.MarkAttachmentReplaced(selected.Id, _tx.Id, newAttId, reason.Trim(), AppSession.CurrentActor);
        await AppSession.Sync!.PushAfterSaveAsync();
        HasChanges = true;
        RefreshAttachmentsAndHistory();
    }

    private async void ListAttachments_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListAttachments.SelectedItem is not ReceiptAttachment att) return;
        try
        {
            await AppSession.RefreshStorageTokenIfNeededAsync();
            byte[] data = await AppSession.Storage!.ReadFileBytesAsync(att.RelativeFilePath);
            string tempFile = Path.Combine(Path.GetTempPath(), Path.GetFileName(att.RelativeFilePath));
            await File.WriteAllBytesAsync(tempFile, data);
            Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Der Beleg konnte im Archiv nicht geladen werden:\n\nPfad: {att.RelativeFilePath}\nFehler: {ex.Message}",
                "Beleg konnte nicht geöffnet werden",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task<bool> SaveChangesCoreAsync()
    {
        var changes = new List<string>();
        string oldCat = _tx.CategoryName, oldApproved = _tx.ApprovedBy, oldNotes = _tx.InternalNotes, oldInv = _tx.InvoiceNumber;
        string oldCustNo = _tx.CustomerNumber;
        if (AppSession.Config.ShowFinTsDebugLog)
        {
            string rawNr = TxtReportNumber.Text.Trim().TrimStart('#');
            int? parsedNr = string.IsNullOrEmpty(rawNr)
                ? null
                : (int.TryParse(rawNr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int nrVal) && nrVal > 0 ? nrVal : _tx.ManualReportNumber);

            if (parsedNr != _tx.ManualReportNumber)
            {
                changes.Add($"Buchungs-Nr.: '{_tx.ManualReportNumber?.ToString() ?? "auto"}' -> '{parsedNr?.ToString() ?? "auto"}'");
                _tx.ManualReportNumber = parsedNr;
            }
        }

        _tx.CustomerNumber = TxtCustomerNumber.Text.Trim();
        if (oldCustNo != _tx.CustomerNumber) changes.Add($"Kunden-Nr.: '{oldCustNo}' -> '{_tx.CustomerNumber}'");

        if (CmbCategories.SelectedItem is BookingCategory cat && !string.IsNullOrWhiteSpace(cat.Id))
        {
            _tx.CategoryId = cat.Id;
            _tx.Sphere = cat.Sphere;
            _tx.CategoryName = cat.Name;
        }
        else
        {
            _tx.CategoryId = "";
            _tx.Sphere = "";
            _tx.CategoryName = "";
        }

        _tx.ApprovedBy = TxtApprovedBy.Text.Trim();
        _tx.InternalNotes = TxtNotes.Text.Trim();
        _tx.InvoiceNumber = TxtInvoiceNumber.Text.Trim();

        string oldDept = _tx.Department;
        if (CmbDepartments.SelectedItem is string dept) _tx.Department = dept;
        if (oldInv != _tx.InvoiceNumber) changes.Add($"Rechnungs-Nr.: '{oldInv}' -> '{_tx.InvoiceNumber}'");
        if (oldDept != _tx.Department) changes.Add($"Bereich: '{oldDept}' -> '{_tx.Department}'");
        if (oldCat != _tx.CategoryName) changes.Add($"Kategorie: '{oldCat}' -> '{_tx.CategoryName}'");
        if (oldApproved != _tx.ApprovedBy) changes.Add($"Freigabe: '{oldApproved}' -> '{_tx.ApprovedBy}'");
        if (oldNotes != _tx.InternalNotes) changes.Add($"Notiz: '{oldNotes}' -> '{_tx.InternalNotes}'");

        if (_coreDataUnlocked)
        {
            if (!decimal.TryParse(TxtEditAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal newAmt))
            {
                MessageBox.Show("Bitte einen gültigen Betrag eingeben (z. B. -12,50).", "Ungültiger Betrag", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            string newPartner = TxtEditPartner.Text.Trim();
            string newIban = TxtEditIban.Text.Trim().Replace(" ", "").ToUpperInvariant();
            string newPurpose = TxtEditPurpose.Text.Trim();

            if (_tx.PartnerName != newPartner) { changes.Add($"Grunddaten Empfänger: '{_tx.PartnerName}' -> '{newPartner}'"); _tx.PartnerName = newPartner; }
            if (_tx.PartnerIban != newIban) { changes.Add($"Grunddaten IBAN: '{_tx.PartnerIban}' -> '{newIban}'"); _tx.PartnerIban = newIban; }
            if (_tx.Amount != newAmt) { changes.Add($"Grunddaten Betrag: '{_tx.Amount:0.00}' -> '{newAmt:0.00}'"); _tx.Amount = newAmt; }
            if (_tx.Purpose != newPurpose) { changes.Add($"Grunddaten Verwendungszweck: '{_tx.Purpose}' -> '{newPurpose}'"); _tx.Purpose = newPurpose; }
        }

        if (changes.Count > 0)
            AppSession.Repo!.AppendAuditEntry(AppSession.CurrentActor, _editModeUnlocked ? "Grunddaten-Korrektur (abgelegt)" : (_tx.Status == BookingStatus.Locked ? "Nachträgliche Korrektur (abgelegt)" : "Bearbeitet"), "Transaction", _tx.Id, string.Join(" | ", changes));

        AppSession.Repo!.SaveTransaction(_tx, AppSession.CurrentActor);
        await AppSession.Sync!.PushAfterSaveAsync();
        HasChanges = true;
        return true;
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var previousCursor = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            IsEnabled = false;
            if (await SaveChangesCoreAsync())
                Close();
        }
        finally
        {
            IsEnabled = true;
            Mouse.OverrideCursor = previousCursor;
        }
    }

    private async void BtnLockBuchung_Click(object sender, RoutedEventArgs e)
    {
        var missing = new List<string>();
        var attachments = AppSession.Repo!.GetAttachmentsForTransaction(_tx.Id);
        if (!attachments.Any(a => !a.IsReplaced) && !_tx.IsEigenbeleg) missing.Add("• Kein aktiver Beleg / Eigenbeleg angehängt");
        if (CmbDepartments.SelectedItem == null || string.IsNullOrWhiteSpace(CmbDepartments.SelectedItem.ToString())) missing.Add("• 'Bereich' wurde noch nicht gewählt");
        if (CmbCategories.SelectedItem is not BookingCategory cat || string.IsNullOrWhiteSpace(cat.Id)) missing.Add("• 'Kategorie' wurde noch nicht gewählt");

        if (missing.Count > 0)
        {
            var warnRes = MessageBox.Show(
                "Hinweis: Folgende Angaben sind für diese Buchung noch nicht vollständig:\n\n" +
                string.Join("\n", missing) +
                "\n\nMöchtest du die Buchung trotzdem in diesem Stand festschreiben?",
                "Hinweis – Angaben unvollständig",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (warnRes != MessageBoxResult.Yes)
                return;
        }

        var confirmRes = MessageBox.Show(
            "Bist du sicher, dass du den aktuellen Stand dieser Buchung jetzt endgültig festschreiben möchtest?\n\n" +
            "Nach dem Festschreiben sind Änderungen nur noch über den protokollierten Korrekturmodus nachvollziehbar.",
            "Endgültig festschreiben bestätigen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirmRes != MessageBoxResult.Yes)
            return;

        var previousCursor = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            IsEnabled = false;

            if (!await SaveChangesCoreAsync()) return;
            AppSession.Repo.LockTransactionGoBD(_tx.Id, AppSession.CurrentActor);
            _tx.Status = BookingStatus.Locked;
            await AppSession.Sync!.PushAfterSaveAsync();
            HasChanges = true;
            UpdateLockState();
            RefreshAttachmentsAndHistory();
        }
        finally
        {
            IsEnabled = true;
            Mouse.OverrideCursor = previousCursor;
        }
    }



    private static string PromptReason(string label)
    {
        var win = new Window { Title = "Beleg ersetzen / deaktivieren", Width = 440, Height = 195, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var tb = new TextBox { Height = 30, Padding = new Thickness(6, 4, 6, 4) };
        sp.Children.Add(tb);
        var btn = new Button { Content = "Bestätigen", Width = 100, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), IsDefault = true };
        btn.Click += (_, _) => win.DialogResult = true;
        sp.Children.Add(btn);
        win.Content = sp;
        tb.Focus();
        return win.ShowDialog() == true ? tb.Text : "";
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    private async void BtnSaveAsRecurringRule_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_tx.PartnerIban))
        {
            MessageBox.Show("Diese Buchung enthält keine IBAN. Dauerauftrags-Regeln benötigen eine IBAN zur eindeutigen Erkennung.",
                "Keine IBAN vorhanden", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Aktuelle Formularwerte als Vorschau-Buchung aufbereiten
        var previewTx = new TransactionEntry
        {
            PartnerName = _tx.PartnerName,
            PartnerIban = _tx.PartnerIban,
            Purpose = _tx.Purpose,
            Amount = _tx.Amount,
            Department = CmbDepartments.SelectedItem as string ?? _tx.Department,
            CategoryId = (CmbCategories.SelectedItem as BookingCategory)?.Id ?? _tx.CategoryId,
            ApprovedBy = TxtApprovedBy.Text.Trim(),
            InternalNotes = TxtNotes.Text.Trim()
        };

        // Prüfen, ob bereits eine aktive Regel auf diese Buchung passt (oder zur IBAN existiert)
        var existingRule = KassenBlick.Core.Services.RecurringRuleMatcher.FindMatchingRule(previewTx, AppSession.Config.RecurringRules)
            ?? AppSession.Config.RecurringRules.FirstOrDefault(r => r.IsActive &&
                KassenBlick.Core.Services.RecurringRuleMatcher.NormalizeIban(r.MatchIban) ==
                KassenBlick.Core.Services.RecurringRuleMatcher.NormalizeIban(previewTx.PartnerIban));

        var currentAttachments = AppSession.Repo!.GetAttachmentsForTransaction(_tx.Id);
        var dlg = new RecurringRuleDialog(existingRule: existingRule, seedTransaction: previewTx, seedAttachments: currentAttachments) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        // Falls eine neue Regel angelegt oder eine bestehende Regel ersetzt wurde, zur Liste hinzufügen
        if (existingRule == null || dlg.ReplacedOldRule != null)
            AppSession.Config.RecurringRules.Add(dlg.Rule);

        AppSession.Repo.SaveSharedOrgSettings(AppSession.Config, AppSession.CurrentActor);
        AppSession.SaveConfig(AppSession.Config);

        int applied = KassenBlick.Core.Services.RecurringRuleMatcher.ApplyRulesToTransactions(
            AppSession.Repo.SearchTransactions(null), AppSession.Config, AppSession.Repo, AppSession.CurrentActor);

        if (AppSession.Sync != null) await AppSession.Sync.PushAfterSaveAsync();

        string actionInfo = dlg.ReplacedOldRule != null
            ? $"Die bisherige Regel '{dlg.ReplacedOldRule.Name}' wurde deaktiviert und durch '{dlg.Rule.Name}' ersetzt."
            : existingRule != null
                ? $"Die bestehende Regel '{dlg.Rule.Name}' wurde aktualisiert."
                : $"Die neue Dauerauftrags-Regel '{dlg.Rule.Name}' wurde gespeichert.";

        MessageBox.Show(
            $"{actionInfo}\n\n" +
            $"• Neue Umsätze beim Bankabruf werden automatisch erkannt.\n" +
            $"• Auf bestehende offene Buchungen angewendet: {applied} Treffer.",
            "Dauerauftrags-Regel gespeichert", MessageBoxButton.OK, MessageBoxImage.Information);

        if (applied > 0)
        {
            HasChanges = true;
            RefreshAttachmentsAndHistory();
        }
    }

}