using KassenBlick.Core.Documents;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using UglyToad.PdfPig;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace KassenBlick.UI;

public partial class ReceiptCaptureWindow : Window
{
    private readonly string _localSourceFilePath;
    private readonly TransactionEntry? _fixedTransaction;
    private readonly string? _inboxRelativePath;
    private readonly ReceiptAttachment? _editingAttachment;
    private Windows.Data.Pdf.PdfDocument? _pdfDoc;
    private uint _currentPageIndex;

    public bool WasArchived { get; private set; }
    public bool WasSkipped { get; private set; }
    public bool WasDiscarded { get; private set; }
    public string ArchivedStoredFileName { get; private set; } = "";


    public ReceiptCaptureWindow(
        string localSourceFilePath,
        TransactionEntry? fixedTransaction = null,
        string? inboxRelativePath = null,
        ReceiptAttachment? editingAttachment = null)
    {
        InitializeComponent();
        LoadPartnerSuggestions();
        WindowStateHelper.Attach(this, "ReceiptCaptureWindow");
        _localSourceFilePath = localSourceFilePath;
        _fixedTransaction = fixedTransaction;
        _inboxRelativePath = inboxRelativePath;
        _editingAttachment = editingAttachment;

        CmbDocType.ItemsSource = AppSession.Config.DocumentTypes;
        CmbDocType.ItemsSource = AppSession.Config.DocumentTypes;

        var deptOptions = new System.Collections.Generic.List<string> { "" };
        deptOptions.AddRange(AppSession.Config.Departments);
        CmbDepartment.ItemsSource = deptOptions;

        var catOptions = new System.Collections.Generic.List<BookingCategory>
        {
            new() { Id = "", Name = "", Sphere = "" }
        };
        catOptions.AddRange(AppSession.Config.Categories.Where(c => c.IsActive));
        CmbCategory.ItemsSource = catOptions;
        CmbCategory.SelectedIndex = 0;

        Loaded += async (_, _) => await InitializePreviewAndFieldsAsync();
    }

    private async Task InitializePreviewAndFieldsAsync()
    {
        var fi = new FileInfo(_localSourceFilePath);
        string cleanDisplayName = _editingAttachment != null
            ? Path.GetFileName(_editingAttachment.RelativeFilePath)
            : (!string.IsNullOrWhiteSpace(_inboxRelativePath)
                ? Path.GetFileName(_inboxRelativePath)
                : System.Text.RegularExpressions.Regex.Replace(fi.Name, @"^[0-9a-fA-F]{32}_", ""));

        TxtSourceTitle.Text = cleanDisplayName;
        TxtSourceSub.Text = _editingAttachment != null
            ? $"Quelle: Vorerfasster offener Beleg ({_editingAttachment.RelativeFilePath}) • {fi.Length / 1024.0:N1} KB"
            : (!string.IsNullOrWhiteSpace(_inboxRelativePath)
                ? $"Quelle: Überwachte Ablage ({_inboxRelativePath}) • {fi.Length / 1024.0:N1} KB"
                : $"Quelle: Lokale Datei • {fi.Length / 1024.0:N1} KB");

        if (_editingAttachment != null)
        {
            Title = "Offenen Beleg bearbeiten / zuordnen";
            PanelActionsFixedTx.Visibility = Visibility.Collapsed;
            PanelActionsInbox.Visibility = Visibility.Visible;
            BtnSkipInbox.Visibility = Visibility.Collapsed;

            TxtContextInfo.Text = "Offener Beleg bearbeiten: Ändere die Metadaten oder ordne den Beleg jetzt einer Buchung zu.";

            CmbDirection.SelectedIndex = _editingAttachment.IsExpense ? 0 : 1;
            DpDocumentDate.SelectedDate = _editingAttachment.DocumentDate ?? DateTime.Today;
            TxtPartner.Text = _editingAttachment.PartnerName;
            TxtInvoiceNumber.Text = _editingAttachment.InvoiceNumber;
            CmbDocType.Text = string.IsNullOrWhiteSpace(_editingAttachment.DocumentType) ? "Rechnung" : _editingAttachment.DocumentType;
            TxtAmount.Text = _editingAttachment.Amount.HasValue ? _editingAttachment.Amount.Value.ToString("0.00", CultureInfo.CurrentCulture) : "";
            TxtPurpose.Text = _editingAttachment.Purpose;
            TxtIban.Text = DetectFirstForeignIban(_editingAttachment.ExtractedFullText);
            TxtNotes.Text = _editingAttachment.Notes;
            TxtCustomerNumber.Text = _editingAttachment.CustomerNumber;
            if (!string.IsNullOrWhiteSpace(_editingAttachment.Department))
                CmbDepartment.SelectedItem = _editingAttachment.Department;
            if (!string.IsNullOrWhiteSpace(_editingAttachment.CategoryId))
                CmbCategory.SelectedItem = AppSession.Config.Categories.FirstOrDefault(c => c.Id == _editingAttachment.CategoryId);

            TxtTargetPathPreview.Text = _editingAttachment.RelativeFilePath;
            await LoadDocumentPreviewAsync(_editingAttachment.ExtractedFullText);
            return;
        }

        // 1. Duplikat-Prüfung per SHA-256
        string sha = VaultService.ComputeFileSha256(_localSourceFilePath);
        var dup = AppSession.Repo!.FindAttachmentBySha256(sha);
        if (dup != null)
        {
            BannerDuplicate.Visibility = Visibility.Visible;
            TxtDuplicateWarning.Text = $"⚠ Achtung Duplikat: Diese Datei liegt bereits im Archiv als '{dup.StoredFileName}' ({dup.RelativeFilePath}).";
        }

        // 2. Modus-Anzeige (Feste Buchung vs. Überwachte Ablage)
        if (_fixedTransaction != null)
        {
            PanelActionsFixedTx.Visibility = Visibility.Visible;
            PanelActionsInbox.Visibility = Visibility.Collapsed;
            TxtContextInfo.Text = $"Zuordnung zu Buchung vom {_fixedTransaction.BookingDate:dd.MM.yyyy}: {_fixedTransaction.PartnerName} ({_fixedTransaction.Amount:N2} €)";
        }
        else
        {
            PanelActionsFixedTx.Visibility = Visibility.Collapsed;
            PanelActionsInbox.Visibility = Visibility.Visible;
            BtnSkipInbox.Visibility = Visibility.Visible;
            TxtContextInfo.Text = "Neuer Beleg aus der Ablage: Prüfe die erkannten Daten und ordne ihn einer Buchung zu – oder erfasse ihn vorab als offenen Beleg.";
        }

        // 3. Felder intelligent vorausfüllen (Buchung + E-Rechnung/PDF + Windows-OCR bei Scans/Fotos)
        var extracted = DocumentTextExtractor.AnalyzeFile(
            _localSourceFilePath,
            AppSession.Config.VereinName,
            AppSession.Config.OwnOrganizationAliases);

        string extLower = Path.GetExtension(_localSourceFilePath).ToLowerInvariant();
        // Merken, ob das PDF keinen eigenen Text-Layer hat (reiner Scan)
        bool isScannedPdf = extLower == ".pdf" && (extracted.FullText?.Trim().Length ?? 0) < 40;

        if (isScannedPdf || extLower is ".jpg" or ".jpeg" or ".png" or ".bmp")
        {
            string ocrText = await WindowsOcrHelper.RecognizeTextAsync(_localSourceFilePath);
            if (!string.IsNullOrWhiteSpace(ocrText))
            {
                extracted = DocumentTextExtractor.AnalyzeText(
                    ocrText, extLower, AppSession.Config.VereinName, AppSession.Config.OwnOrganizationAliases);
            }
        }

        // Datum: 1. Aus Dokument/OCR, 2. Aus Dateinamen (YYYY-MM-DD), 3. Aus fester Buchung, 4. Heute
        DateTime? fileNameDate = DocumentTextExtractor.DetectDateFromFileName(cleanDisplayName)
                                 ?? DocumentTextExtractor.DetectDateFromFileName(Path.GetFileName(_localSourceFilePath));

        bool isExpense = _fixedTransaction != null
            ? _fixedTransaction.Amount < 0
            : (extracted.SuggestedIsExpense ?? !extracted.DetectedDocumentType.Equals("Spendenbescheinigung", StringComparison.OrdinalIgnoreCase));

        CmbDirection.SelectedIndex = isExpense ? 0 : 1;
        DpDocumentDate.SelectedDate = extracted.DetectedDate ?? fileNameDate ?? _fixedTransaction?.BookingDate ?? DateTime.Today;

        TxtPartner.Text = !string.IsNullOrWhiteSpace(_fixedTransaction?.PartnerName)
            ? _fixedTransaction.PartnerName
            : extracted.SuggestedSenderOrApprover;
        TxtInvoiceNumber.Text = !string.IsNullOrWhiteSpace(extracted.DetectedInvoiceNumber)
            ? extracted.DetectedInvoiceNumber
            : (_fixedTransaction?.InvoiceNumber ?? "");
        string detectedCustNo = DocumentTextExtractor.DetectCustomerNumber(extracted.FullText);
        TxtCustomerNumber.Text = !string.IsNullOrWhiteSpace(detectedCustNo)
            ? detectedCustNo
            : (_fixedTransaction?.CustomerNumber ?? "");

        CmbDocType.Text = extracted.DetectedDocumentType;

        decimal? amount = extracted.DetectedAmount ?? (_fixedTransaction != null ? Math.Abs(_fixedTransaction.Amount) : null);
        TxtAmount.Text = amount.HasValue ? amount.Value.ToString("0.00", CultureInfo.CurrentCulture) : "";
        TxtPurpose.Text = !string.IsNullOrWhiteSpace(_fixedTransaction?.Purpose)
            ? _fixedTransaction.Purpose
            : extracted.SuggestedPurpose;
        TxtNotes.Text = _fixedTransaction?.InternalNotes ?? "";
        TxtIban.Text = !string.IsNullOrWhiteSpace(_fixedTransaction?.PartnerIban)
            ? _fixedTransaction.PartnerIban
            : DetectFirstForeignIban(extracted.FullText);


        if (extracted.DetectedCandidates?.Count > 0)
        {
            PanelDetectedChips.Visibility = Visibility.Visible;
            TxtDetectedSummary.Text = string.Join("\n", extracted.DetectedCandidates);
        }

        if (!string.IsNullOrWhiteSpace(_fixedTransaction?.Department))
            CmbDepartment.SelectedItem = _fixedTransaction.Department;
        if (!string.IsNullOrWhiteSpace(_fixedTransaction?.CategoryId))
            CmbCategory.SelectedItem = AppSession.Config.Categories.FirstOrDefault(c => c.Id == _fixedTransaction.CategoryId);

        UpdateTargetPathPreview();

        // 4. Vorschau laden (normales PDF vs. Scan-PDF/Bild mit markierbarem OCR-Layer vs. Text)
        await LoadDocumentPreviewAsync(extracted.FullText, isScannedPdf);
    }


    private async Task LoadDocumentPreviewAsync(string extractedText, bool isScannedPdf = false)
    {
        string ext = Path.GetExtension(_localSourceFilePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            // Immer den gewohnten Edge-PDF-Viewer nutzen (flüssiges Scrollen, Zoomen & Markieren)
            PdfWebView.Visibility = Visibility.Visible;
            ScrollImagePreview.Visibility = Visibility.Collapsed;
            TxtTextPreview.Visibility = Visibility.Collapsed;

            string userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KassenBlick", "WebView2Cache");
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await PdfWebView.EnsureCoreWebView2Async(env);
            PdfWebView.Source = new Uri(Path.GetFullPath(_localSourceFilePath));
        }
        else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
        {
            PdfWebView.Visibility = Visibility.Collapsed;
            ScrollImagePreview.Visibility = Visibility.Visible;
            TxtTextPreview.Visibility = Visibility.Collapsed;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_localSourceFilePath);
            bmp.EndInit();
            ImgPreview.Source = bmp;
        }
        else
        {
            PdfWebView.Visibility = Visibility.Collapsed;
            ScrollImagePreview.Visibility = Visibility.Collapsed;
            TxtTextPreview.Visibility = Visibility.Visible;
            TxtTextPreview.Text = string.IsNullOrWhiteSpace(extractedText) ? "(Keine Vorschau verfügbar)" : extractedText;
        }
    }

    private void MetaField_Changed(object? sender, EventArgs e)
    {
        UpdateDirectionHighlight();
        UpdateTargetPathPreview();
    }

    private void UpdateDirectionHighlight()
    {
        if (BorderDirection == null || CmbDirection == null) return;
        bool isExpense = CmbDirection.SelectedIndex == 0;
        BorderDirection.Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isExpense ? "#FEE2E2" : "#DCFCE7"));
        BorderDirection.BorderBrush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(isExpense ? "#FCA5A5" : "#86EFAC"));
    }


    private void UpdateTargetPathPreview()
    {
        if (!IsLoaded || TxtTargetPathPreview == null) return;
        DateTime date = DpDocumentDate.SelectedDate ?? DateTime.Today;
        bool isExpense = CmbDirection.SelectedIndex == 0;
        string partner = TxtPartner.Text.Trim();
        string invNr = TxtInvoiceNumber.Text.Trim();
        string custNr = TxtCustomerNumber.Text.Trim();
        string docType = string.IsNullOrWhiteSpace(CmbDocType.Text) ? "Rechnung" : CmbDocType.Text.Trim();

        var previewTx = new TransactionEntry
        {
            BookingDate = date,
            ValueDate = date,
            Amount = isExpense ? -1m : 1m,
            PartnerName = partner,
            InvoiceNumber = invNr
        };

        TxtTargetPathPreview.Text = ReceiptPathBuilder.BuildRelativeReceiptPath(
            AppSession.Config, previewTx, "BXXXX", _localSourceFilePath, docType, invNr);
    }

    private async void BtnSaveToFixedTx_Click(object sender, RoutedEventArgs e)
    {
        if (_fixedTransaction == null) return;
        await ArchiveAsync(_fixedTransaction);
    }

    private async void BtnAssignToTxFromInbox_Click(object sender, RoutedEventArgs e)
    {
        var selectedTx = PromptSelectTransaction();
        if (selectedTx == null) return;
        await ArchiveAsync(selectedTx);
    }

    private async void BtnPreCapture_Click(object sender, RoutedEventArgs e)
    {
        await ArchiveAsync(null);
    }

    private void BtnSkipInbox_Click(object sender, RoutedEventArgs e)
    {
        WasSkipped = true;
        DialogResult = false;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private async Task ArchiveAsync(TransactionEntry? targetTx)
    {
        var previousCursor = System.Windows.Input.Mouse.OverrideCursor;
        try
        {
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            IsEnabled = false;

            DateTime docDate = DpDocumentDate.SelectedDate ?? DateTime.Today;
            bool isExpense = CmbDirection.SelectedIndex == 0;
            string partner = TxtPartner.Text.Trim();
            string invNr = TxtInvoiceNumber.Text.Trim();
            string custNr = TxtCustomerNumber.Text.Trim();
            string docType = string.IsNullOrWhiteSpace(CmbDocType.Text) ? "Rechnung" : CmbDocType.Text.Trim();
            string purpose = TxtPurpose.Text.Trim();
            string notes = TxtNotes.Text.Trim();
            string dept = CmbDepartment.SelectedItem as string ?? "";
            var cat = CmbCategory.SelectedItem as BookingCategory;
            decimal? amount = decimal.TryParse(TxtAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal parsed)
                ? parsed
                : null;

            await AppSession.RefreshStorageTokenIfNeededAsync();

            if (_editingAttachment != null)
            {
                _editingAttachment.IsExpense = isExpense;
                _editingAttachment.DocumentDate = docDate;
                _editingAttachment.PartnerName = partner;
                _editingAttachment.InvoiceNumber = invNr;
                _editingAttachment.CustomerNumber = custNr;
                _editingAttachment.DocumentType = docType;
                _editingAttachment.Purpose = purpose;
                _editingAttachment.Notes = notes;
                _editingAttachment.Department = dept;
                _editingAttachment.CategoryId = cat?.Id ?? "";
                _editingAttachment.Amount = amount;

                AppSession.Repo!.UpdateUnassignedAttachmentDetails(_editingAttachment, AppSession.CurrentActor);

                if (targetTx != null)
                    AppSession.Repo!.AssignAttachmentToTransaction(_editingAttachment.Id, targetTx.Id, AppSession.CurrentActor);
            }
            else
            {
                var created = await AppSession.ReceiptStorage!.ArchiveReceiptWithMetadataAsync(
                    _localSourceFilePath, targetTx, docDate, isExpense,
                    partner, invNr, docType, purpose, notes, dept, cat?.Id ?? "", amount,
                    AppSession.CurrentActor, allowDuplicate: BannerDuplicate.Visibility == Visibility.Visible);
                ArchivedStoredFileName = created.StoredFileName;
                if (!string.IsNullOrWhiteSpace(custNr))
                {
                    created.CustomerNumber = custNr;
                    AppSession.Repo!.UpdateUnassignedAttachmentDetails(created, AppSession.CurrentActor);
                }
            }

            // Fehlende Metadaten auf Wunsch direkt in die Ziel-Buchung übernehmen
            if (targetTx != null)
            {
                bool txChanged = false;
                if (string.IsNullOrWhiteSpace(targetTx.InvoiceNumber) && !string.IsNullOrWhiteSpace(invNr)) { targetTx.InvoiceNumber = invNr; txChanged = true; }
                if (string.IsNullOrWhiteSpace(targetTx.CustomerNumber) && !string.IsNullOrWhiteSpace(custNr)) { targetTx.CustomerNumber = custNr; txChanged = true; }
                if (string.IsNullOrWhiteSpace(targetTx.Department) && !string.IsNullOrWhiteSpace(dept)) { targetTx.Department = dept; txChanged = true; }
                if (string.IsNullOrWhiteSpace(targetTx.CategoryId) && cat != null) { targetTx.CategoryId = cat.Id; targetTx.CategoryName = cat.Name; targetTx.Sphere = cat.Sphere; txChanged = true; }
                if (!string.IsNullOrWhiteSpace(notes) && !targetTx.InternalNotes.Contains(notes))
                {
                    targetTx.InternalNotes = string.IsNullOrWhiteSpace(targetTx.InternalNotes) ? notes : $"{targetTx.InternalNotes} | {notes}";
                    txChanged = true;
                }
                if (txChanged) AppSession.Repo!.SaveTransaction(targetTx, AppSession.CurrentActor);
            }

            // Wenn aus überwachter Ablage: Quelldatei nach erfolgreicher Archivierung aus Ablage entfernen
            if (!string.IsNullOrWhiteSpace(_inboxRelativePath))
                await AppSession.Storage!.DeleteFileAsync(_inboxRelativePath);

            await AppSession.Sync!.PushAfterSaveAsync();
            WasArchived = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Fehler beim Archivieren des Belegs", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
            System.Windows.Input.Mouse.OverrideCursor = previousCursor;
        }
    }


    /// <summary>Hilfsklasse für die Anzeigezeile in der Ziel-Buchungsauswahl inkl. Match-Badge.</summary>
    private sealed class SelectableTxItem
    {
        public TransactionEntry Tx { get; init; } = null!;
        public int Score { get; init; }
        public string MatchReason { get; init; } = "";
        public bool IsTopMatch => Score >= 45;
        public string BadgeText => IsTopMatch ? $"⭐ Vorschlag ({Score}%): {MatchReason}" : "";
        public Visibility BadgeVisibility => IsTopMatch ? Visibility.Visible : Visibility.Collapsed;
    }

    private TransactionEntry? PromptSelectTransaction()
    {
        decimal? targetAmt = decimal.TryParse(TxtAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal a) ? a : null;
        bool isExpense = CmbDirection.SelectedIndex == 0;
        DateTime? docDate = DpDocumentDate.SelectedDate;
        string partner = TxtPartner.Text.Trim();
        string invNr = TxtInvoiceNumber.Text.Trim();

        // Alle Buchungen intelligent bewerten (Betrag, Re-Nr., normalisierter Empfänger, Datum)
        var ranked = AppSession.Matcher!
            .RankTransactionsForMetadata(targetAmt, isExpense, docDate, partner, invNr)
            .Select(m => new SelectableTxItem { Tx = m.Transaction, Score = m.ConfidenceScore, MatchReason = m.MatchReason })
            .ToList();

        int topCount = ranked.Count(r => r.IsTopMatch);

        var picker = new Window
        {
            Title = topCount > 0
                ? $"Ziel-Buchung auswählen ({topCount} passende Vorschläge gefunden)"
                : "Ziel-Buchung auswählen",
            Width = 780,
            Height = 520,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var searchBox = new TextBox { Height = 30, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8), ToolTip = "Nach Empfänger, Betrag oder Zweck filtern..." };
        Grid.SetRow(searchBox, 0);
        root.Children.Add(searchBox);

        var list = new ListBox { ItemsSource = ranked, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (topCount > 0) list.SelectedIndex = 0; // Besten Vorschlag direkt vorselektieren
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        searchBox.TextChanged += (_, _) =>
        {
            string q = searchBox.Text.Trim();
            list.ItemsSource = string.IsNullOrEmpty(q)
                ? ranked
                : ranked.Where(item => item.Tx.PartnerName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                       item.Tx.Purpose.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                       item.Tx.Amount.ToString("N2").Contains(q)).ToList();
        };

        // Anzeigezeile mit optionaler Theme-Hervorhebung und ⭐-Vorschlags-Badge
        var cardBorder = new FrameworkElementFactory(typeof(Border));
        cardBorder.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        cardBorder.SetValue(Border.MarginProperty, new Thickness(0, 2, 0, 2));
        cardBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        cardBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        cardBorder.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("IsTopMatch") { Converter = new TopMatchBgConverter() });
        cardBorder.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("IsTopMatch") { Converter = new TopMatchBorderConverter() });

        var outerStack = new FrameworkElementFactory(typeof(StackPanel));

        var badgeBlock = new FrameworkElementFactory(typeof(TextBlock));
        badgeBlock.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("BadgeText"));
        badgeBlock.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("BadgeVisibility"));
        badgeBlock.SetValue(TextBlock.FontSizeProperty, 11.5);
        badgeBlock.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        badgeBlock.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 3));
        badgeBlock.SetResourceReference(TextBlock.ForegroundProperty, "ThemeAccentTextBrush");

        var rowPanel = new FrameworkElementFactory(typeof(StackPanel));
        rowPanel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var txtDate = new FrameworkElementFactory(typeof(TextBlock));
        txtDate.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Tx.BookingDate") { StringFormat = "{0:dd.MM.yyyy}  |  " });
        txtDate.SetValue(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Black);

        var txtAmount = new FrameworkElementFactory(typeof(TextBlock));
        txtAmount.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Tx.Amount") { StringFormat = "{0,10:N2} €", ConverterCulture = CultureInfo.CurrentCulture });
        txtAmount.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Tx.Amount") { Converter = new TxAmountColorConverter() });
        txtAmount.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        txtAmount.SetValue(TextBlock.MinWidthProperty, 85.0);
        txtAmount.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);

        var txtInfo = new FrameworkElementFactory(typeof(TextBlock));
        txtInfo.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Tx") { Converter = new TxDetailsOnlyConverter() });
        txtInfo.SetValue(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Black);

        rowPanel.AppendChild(txtDate);
        rowPanel.AppendChild(txtAmount);
        rowPanel.AppendChild(txtInfo);

        outerStack.AppendChild(badgeBlock);
        outerStack.AppendChild(rowPanel);
        cardBorder.AppendChild(outerStack);

        list.ItemTemplate = new DataTemplate { VisualTree = cardBorder };

        var btnOk = new Button { Content = "Auswählen & Zuordnen", Width = 185, Height = 34, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), IsDefault = true, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0) };
        btnOk.SetResourceReference(Control.BackgroundProperty, "ThemePrimaryBrush");
        btnOk.SetResourceReference(Control.ForegroundProperty, "ThemePrimaryForegroundBrush");
        btnOk.Click += (_, _) => { if (list.SelectedItem != null) picker.DialogResult = true; };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) picker.DialogResult = true; };
        Grid.SetRow(btnOk, 2);
        root.Children.Add(btnOk);

        picker.Content = root;
        return picker.ShowDialog() == true ? (list.SelectedItem as SelectableTxItem)?.Tx : null;
    }

    private sealed class TopMatchBgConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true
                ? (Application.Current.TryFindResource("ThemeSoftBgBrush") ?? System.Windows.Media.Brushes.AliceBlue)
                : System.Windows.Media.Brushes.Transparent;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    private sealed class TopMatchBorderConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true
                ? (Application.Current.TryFindResource("ThemeSoftBorderBrush") ?? System.Windows.Media.Brushes.LightSteelBlue)
                : System.Windows.Media.Brushes.Transparent;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }


    private sealed class TxDetailsOnlyConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is TransactionEntry t
                ? $"  |  {t.PartnerName} – {t.Purpose}"
                : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
    private sealed class TxAmountColorConverter : System.Windows.Data.IValueConverter
    {
        private static readonly System.Windows.Media.SolidColorBrush RedBrush =
            new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#DC2626"));
        private static readonly System.Windows.Media.SolidColorBrush GreenBrush =
            new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#059669"));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is decimal amt && amt < 0 ? RedBrush : GreenBrush;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
    public void EnableDiscardMode()
    {
        BtnDiscardFixed.Visibility = Visibility.Visible;
        BtnDiscardInbox.Visibility = Visibility.Visible;
    }

    private void BtnDiscard_Click(object sender, RoutedEventArgs e)
    {
        WasDiscarded = true;
        DialogResult = false;
        Close();
    }

    private void LoadPartnerSuggestions()
    {
        if (AppSession.Repo == null) return;

        // Alle bereits bekannten Partner aus Buchungen und offenen Belegen dedupliziert & sortiert laden
        var fromTransactions = AppSession.Repo.SearchTransactions(null)
            .Select(t => t.PartnerName?.Trim() ?? "");

        var fromOpenAttachments = AppSession.Repo.GetUnassignedAttachments()
            .Select(a => a.PartnerName?.Trim() ?? "");

        var suggestions = fromTransactions
            .Concat(fromOpenAttachments)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        TxtPartner.ItemsSource = suggestions;
    }

    private static string DetectFirstForeignIban(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var ownIbans = (AppSession.Repo?.GetAllBankAccountsIncludingInactive() ?? new())
            .Select(a => KassenBlick.Core.Export.SepaPaymentBuilder.NormalizeIban(a.Iban))
            .Where(i => i.Length >= 15)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var matches = System.Text.RegularExpressions.Regex.Matches(
            text,
            @"\b[A-Z]{2}\d{2}(?:\s?[A-Z0-9]){11,30}\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            string candidate = KassenBlick.Core.Export.SepaPaymentBuilder.NormalizeIban(m.Value);
            if (KassenBlick.Core.Export.SepaPaymentBuilder.HasPlausibleIban(candidate) && !ownIbans.Contains(candidate))
                return candidate;
        }
        return "";
    }

    private void TxtIban_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool valid = KassenBlick.Core.Export.SepaPaymentBuilder.HasPlausibleIban(TxtIban.Text);
        BtnToggleTransferPanel.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
        if (!valid)
        {
            PanelTransferPrep.Visibility = Visibility.Collapsed;
        }
        else if (PanelTransferPrep.Visibility == Visibility.Visible)
        {
            RefreshTransferPrepPanel();
        }
    }

    private void BtnToggleTransferPanel_Click(object sender, RoutedEventArgs e)
    {
        bool open = PanelTransferPrep.Visibility != Visibility.Visible;
        PanelTransferPrep.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) RefreshTransferPrepPanel();
    }

    private void RefreshTransferPrepPanel()
    {
        string recipient = TxtPartner.Text.Trim();
        string iban = KassenBlick.Core.Export.SepaPaymentBuilder.NormalizeIban(TxtIban.Text);
        decimal.TryParse(TxtAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal amount);
        amount = Math.Abs(amount);
        string reference = string.Join(" ", new[] { TxtInvoiceNumber.Text.Trim(), TxtCustomerNumber.Text.Trim(), TxtPurpose.Text.Trim() }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        TxtPayRecipient.Text = recipient;
        TxtPayIban.Text = iban;
        TxtPayAmount.Text = amount > 0 ? amount.ToString("0.00", CultureInfo.CurrentCulture) : "";
        TxtPayReference.Text = reference;

        string payload = KassenBlick.Core.Export.SepaPaymentBuilder.BuildEpcPayload(recipient, iban, amount, reference);
        ImgGiroCode.Source = RenderQrBitmap(payload, pixelsPerModule: 6);
    }

    private static BitmapImage RenderQrBitmap(string payload, int pixelsPerModule)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCoder.QRCodeGenerator.ECCLevel.M);
        var pngQr = new QRCoder.PngByteQRCode(data);
        byte[] bytes = pngQr.GetGraphic(pixelsPerModule);

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void QrPreview_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || ImgGiroCode.Source == null) return;

        // Lightbox-Overlay zum bequemen Scannen auf großen Monitoren
        var zoomWin = new Window
        {
            Title = "GiroCode – Überweisung scannen (Esc oder Klick zum Schließen)",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 15, 23, 42)),
            WindowState = WindowState.Maximized,
            Owner = this
        };
        var card = new Border
        {
            Background = System.Windows.Media.Brushes.White,
            Padding = new Thickness(20),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Image { Source = ImgGiroCode.Source, Width = 380, Height = 380 }
        };
        zoomWin.Content = card;
        zoomWin.MouseLeftButtonDown += (_, _) => zoomWin.Close();
        zoomWin.KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) zoomWin.Close(); };
        zoomWin.ShowDialog();
    }

    private void BtnCopyTransferField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        string text = tag switch
        {
            "RECIPIENT" => TxtPayRecipient.Text,
            "IBAN" => TxtPayIban.Text,
            "AMOUNT" => TxtPayAmount.Text,
            "REF" => TxtPayReference.Text,
            _ => ""
        };
        if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
    }

    private void BtnExportSepaXml_Click(object sender, RoutedEventArgs e)
    {
        var debtor = AppSession.Repo?.GetAllBankAccounts().FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Iban));
        if (debtor == null)
        {
            MessageBox.Show("Bitte zuerst ein aktives Vereinskonto mit IBAN in den Einstellungen hinterlegen.", "Auftraggeber-IBAN fehlt");
            return;
        }

        decimal.TryParse(TxtPayAmount.Text, NumberStyles.Any, CultureInfo.CurrentCulture, out decimal amount);
        if (amount <= 0)
        {
            MessageBox.Show("Bitte zuerst einen gültigen Betrag größer 0 eingeben.", "Betrag fehlt");
            return;
        }

        var saveDlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "SEPA-XML (*.xml)|*.xml",
            FileName = $"SEPA_{DateTime.Today:yyyy-MM-dd}_{TxtPayRecipient.Text}.xml"
        };
        if (saveDlg.ShowDialog() != true) return;

        string xml = KassenBlick.Core.Export.SepaPaymentBuilder.BuildSinglePain001Xml(
            AppSession.Config.VereinName, debtor.Iban, TxtPayRecipient.Text, TxtPayIban.Text, amount, TxtPayReference.Text);
        File.WriteAllText(saveDlg.FileName, xml, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
