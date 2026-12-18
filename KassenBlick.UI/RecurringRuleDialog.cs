using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KassenBlick.Core.Models;
using KassenBlick.Core.Services;
using Microsoft.Win32;

namespace KassenBlick.UI;

public class RecurringRuleDialog : Window
{
    private readonly TextBox _txtName = new() { Height = 30, Padding = new Thickness(7, 4, 7, 4) };
    private readonly CheckBox _chkActive = new() { Content = "Regel ist aktiv", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _txtIban = new() { Height = 30, Padding = new Thickness(7, 4, 7, 4) };
    private readonly TextBox _txtPattern = new() { Height = 30, Padding = new Thickness(7, 4, 7, 4) };
    public RecurringBookingRule Rule { get; private set; }
    public RecurringBookingRule? ReplacedOldRule { get; private set; }
    private bool _isReplacingExistingRule = false;

    // Status-Überschrift und aufgeklappte Theme-Karte für den Live-Test des Verwendungszweck-Musters
    private readonly TextBlock _lblPatternTestTitle = new() { FontSize = 12, FontWeight = FontWeights.Bold };
    private readonly TextBlock _lblPatternTestBody = new() { FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Segoe UI") };
    private readonly CheckBox _chkWrapSamplePurpose = new() { Content = "Zeilenumbruch", IsChecked = true, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Expander _expPatternTest = new() { IsExpanded = true, Margin = new Thickness(0, 6, 0, 2), Padding = new Thickness(10, 8, 10, 8), BorderThickness = new Thickness(1) };

    private readonly TextBox _txtExactAmount = new() { Height = 30, Width = 140, Padding = new Thickness(7, 4, 7, 4) };
    private readonly ComboBox _cmbDepartment = new() { Height = 30 };
    // Zeigt den Kategorienamen aus BookingCategory.Name im Dropdown an
    private readonly ComboBox _cmbCategory = new() { Height = 30, DisplayMemberPath = "Name" };
    private readonly TextBox _txtApprovedBy = new() { Height = 30, Padding = new Thickness(7, 4, 7, 4) };
    private readonly TextBox _txtNotes = new() { Height = 30, Padding = new Thickness(7, 4, 7, 4) };

    private readonly TextBlock _lblTemplateDocTitle = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _lblTemplateDocSub = new() { FontSize = 11.5, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    private string _selectedTemplateAttachmentId = "";
    private string _selectedTemplateAttachmentLabel = "";

    private readonly string _samplePurposeForLiveTest;
    private readonly List<ReceiptAttachment> _seedAttachments;

    public RecurringRuleDialog(
        RecurringBookingRule? existingRule = null,
        TransactionEntry? seedTransaction = null,
        IEnumerable<ReceiptAttachment>? seedAttachments = null)
    {
        Title = existingRule == null ? "Neue Dauerauftrags-Regel anlegen" : "Dauerauftrags-Regel bearbeiten";
        Width = 740;
        Height = 690;
        MinWidth = 620;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"));
        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"));

        Rule = existingRule ?? new RecurringBookingRule();
        _samplePurposeForLiveTest = seedTransaction?.Purpose ?? "";
        _seedAttachments = seedAttachments?.Where(a => a.Status == AttachmentStatus.Active).ToList() ?? new List<ReceiptAttachment>();

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        var stack = new StackPanel();
        scroll.Content = stack;
        Grid.SetRow(scroll, 0);
        root.Children.Add(scroll);

        void AddRow(string label, UIElement control, string? hint = null)
        {
            stack.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
            stack.Children.Add(control);
            if (!string.IsNullOrWhiteSpace(hint))
                stack.Children.Add(new TextBlock { Text = hint, FontSize = 11, Opacity = 0.72, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        }

        // Zeile 1: Bezeichnung links, darüber optional "Ersetzen"-Button + "Regel ist aktiv" rechts
        var rightFlags = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (existingRule != null)
        {
            var btnReplace = new Button
            {
                Content = "🔄 Nachfolge-Regel anlegen",
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 0, 4),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                ToolTip = "Legt beim Speichern eine neue aktive Regel an (z. B. nach Preisänderung) und setzt diese alte Regel auf inaktiv."
            };
            btnReplace.SetResourceReference(BackgroundProperty, "ThemeSoftBgBrush");
            btnReplace.SetResourceReference(BorderBrushProperty, "ThemeSoftBorderBrush");
            btnReplace.SetResourceReference(ForegroundProperty, "ThemeAccentTextBrush");
            btnReplace.Click += (_, _) =>
            {
                _isReplacingExistingRule = true;
                _chkActive.IsChecked = true;
                btnReplace.IsEnabled = false;
                btnReplace.Content = "✔ Wird als Nachfolge-Regel gespeichert";
            };
            rightFlags.Children.Add(btnReplace);
        }
        rightFlags.Children.Add(_chkActive);

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_txtName, 0);
        Grid.SetColumn(rightFlags, 2);
        topRow.Children.Add(_txtName);
        topRow.Children.Add(rightFlags);
        AddRow("Bezeichnung der Regel *", topRow);

        AddRow("Empfänger- / Auftraggeber-IBAN *", _txtIban, "Wird automatisch ohne Leerzeichen verglichen (z. B. DE89370400440532013000).");
        AddRow("Verwendungszweck-Muster (Platzhalter: * = beliebig viele Zeichen, ? = 1 Zeichen)", _txtPattern,
            "Leer lassen = gilt für alle Abbuchungen dieser IBAN. Beispiel: *Miete*Halle* oder Kunden-Nr. 1234? *");

        if (!string.IsNullOrWhiteSpace(_samplePurposeForLiveTest))
        {
            // Immer aufgeklappte Meldungs-Karte im Theme-Look mit Umbruchs-Option
            _expPatternTest.SetResourceReference(BackgroundProperty, "ThemeSoftBgBrush");
            _expPatternTest.SetResourceReference(BorderBrushProperty, "ThemeSoftBorderBrush");

            var expBodyStack = new StackPanel();
            var optRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            DockPanel.SetDock(_chkWrapSamplePurpose, Dock.Right);
            optRow.Children.Add(_chkWrapSamplePurpose);
            optRow.Children.Add(new TextBlock { Text = "Vollständiger Verwendungszweck der Buchung:", FontSize = 11, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center });

            _chkWrapSamplePurpose.Checked += (_, _) => _lblPatternTestBody.TextWrapping = TextWrapping.Wrap;
            _chkWrapSamplePurpose.Unchecked += (_, _) => _lblPatternTestBody.TextWrapping = TextWrapping.NoWrap;

            expBodyStack.Children.Add(optRow);
            expBodyStack.Children.Add(_lblPatternTestBody);

            _expPatternTest.Header = _lblPatternTestTitle;
            _expPatternTest.Content = expBodyStack;
            stack.Children.Add(_expPatternTest);
            _txtPattern.TextChanged += (_, _) => UpdatePatternLiveTest();
        }

        var amtPanel = new StackPanel { Orientation = Orientation.Horizontal };
        amtPanel.Children.Add(_txtExactAmount);
        amtPanel.Children.Add(new TextBlock { Text = "  EUR  (leer lassen = variabler Betrag, z. B. Strom / Telefon)", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Opacity = 0.75 });
        AddRow("Fester Betrag (optional)", amtPanel);

        var gridMeta = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        gridMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gridMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        gridMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var pDept = new StackPanel();
        pDept.Children.Add(new TextBlock { Text = "Bereich vorbelegen", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        pDept.Children.Add(_cmbDepartment);
        Grid.SetColumn(pDept, 0);

        var pCat = new StackPanel();
        pCat.Children.Add(new TextBlock { Text = "Kategorie vorbelegen", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        pCat.Children.Add(_cmbCategory);
        Grid.SetColumn(pCat, 2);

        gridMeta.Children.Add(pDept);
        gridMeta.Children.Add(pCat);
        stack.Children.Add(gridMeta);

        AddRow("Freigegeben durch (z. B. Vorstandsbeschluss / Kassierer)", _txtApprovedBy);
        AddRow("Standard-Notiz (optional)", _txtNotes);
        // Dauerbeleg-Karte analog zum Buchungsdetail-Fenster aufbauen
        // Dauerbeleg-Karte mit Drag & Drop analog zum Buchungsdetail-Fenster aufbauen
        var docBox = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            AllowDrop = true
        };
        docBox.PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        docBox.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                ProcessTemplateFile(files[0]);
        };

        var docGrid = new Grid();
        docGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        docGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var docInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        docInfo.Children.Add(_lblTemplateDocTitle);
        docInfo.Children.Add(_lblTemplateDocSub);
        Grid.SetColumn(docInfo, 0);

        // Aktions-Buttons für den Dauerbeleg (aus Buchung übernehmen, Datei hochladen, entfernen)
        var docBtns = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        if (_seedAttachments.Count > 0)
        {
            var btnUseSeed = new Button { Content = "📎 Beleg aus Buchung", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 2, 6, 2) };
            btnUseSeed.Click += (_, _) => SetTemplateAttachment(_seedAttachments[0].Id, _seedAttachments[0].DisplayTitle);
            docBtns.Children.Add(btnUseSeed);
        }

        var btnUploadDoc = new Button { Content = "+ Datei / Vertrag wählen…", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 2, 6, 2) };
        btnUploadDoc.SetResourceReference(BackgroundProperty, "ThemeSoftBgBrush");
        btnUploadDoc.SetResourceReference(BorderBrushProperty, "ThemeSoftBorderBrush");
        btnUploadDoc.SetResourceReference(ForegroundProperty, "ThemeAccentTextBrush");
        btnUploadDoc.Click += (_, _) => OnUploadTemplateAttachment();
        docBtns.Children.Add(btnUploadDoc);

        var btnClearDoc = new Button { Content = "✖", Height = 28, Width = 28, Margin = new Thickness(0, 2, 0, 2), ToolTip = "Dauerbeleg entfernen" };
        btnClearDoc.Click += (_, _) => SetTemplateAttachment("", "");
        docBtns.Children.Add(btnClearDoc);

        Grid.SetColumn(docBtns, 1);
        docGrid.Children.Add(docInfo);
        docGrid.Children.Add(docBtns);
        docBox.Child = docGrid;

        AddRow("Dauerbeleg automatisch anhängen (optional, z. B. Mietvertrag / Jahresbescheid)", docBox,
            "Der hinterlegte Archiv-Beleg wird ohne Dateiduplikat automatisch mit jeder passenden Buchung verknüpft.");

        // Dropdowns für Bereiche und aktive Kategorien befüllen
        var depts = new List<string> { "" };
        depts.AddRange(AppSession.Config.Departments);
        _cmbDepartment.ItemsSource = depts;

        var cats = new List<BookingCategory> { new() { Id = "", Name = "", Sphere = "" } };
        cats.AddRange(AppSession.Config.Categories.Where(c => c.IsActive));
        _cmbCategory.ItemsSource = cats;

        // Formular entweder mit bestehender Regel oder mit Vorschlag aus aktueller Buchung vorbelegen
        if (existingRule != null)
        {
            _txtName.Text = existingRule.Name;
            _chkActive.IsChecked = existingRule.IsActive;
            _txtIban.Text = existingRule.MatchIban;
            _txtPattern.Text = existingRule.PurposePattern;
            _txtExactAmount.Text = existingRule.ExactAmount.HasValue ? existingRule.ExactAmount.Value.ToString("0.00", CultureInfo.CurrentCulture) : "";
            _cmbDepartment.SelectedItem = existingRule.Department;
            _cmbCategory.SelectedItem = cats.FirstOrDefault(c => c.Id == existingRule.CategoryId) ?? cats[0];
            _txtApprovedBy.Text = existingRule.ApprovedBy;
            _txtNotes.Text = existingRule.DefaultNotes;
            SetTemplateAttachment(existingRule.TemplateAttachmentId, existingRule.TemplateAttachmentLabel);
        }
        else if (seedTransaction != null)
        {
            _txtName.Text = string.IsNullOrWhiteSpace(seedTransaction.PartnerName) ? "Dauerauftrag" : seedTransaction.PartnerName;
            _txtIban.Text = RecurringRuleMatcher.NormalizeIban(seedTransaction.PartnerIban);

            // Ziffernfolgen (Rechnungsnummern, Daten) im Verwendungszweck automatisch durch * ersetzen
            string smartPattern = string.IsNullOrWhiteSpace(seedTransaction.Purpose)
                ? "*"
                : System.Text.RegularExpressions.Regex.Replace(seedTransaction.Purpose.Trim(), @"\d[\d\.\-\/]*", "*");
            smartPattern = System.Text.RegularExpressions.Regex.Replace(smartPattern, @"\*+", "*");
            _txtPattern.Text = $"*{smartPattern.Trim('*')}*";

            _txtExactAmount.Text = Math.Abs(seedTransaction.Amount).ToString("0.00", CultureInfo.CurrentCulture);
            _cmbDepartment.SelectedItem = seedTransaction.Department;
            _cmbCategory.SelectedItem = cats.FirstOrDefault(c => c.Id == seedTransaction.CategoryId) ?? cats[0];
            _txtApprovedBy.Text = seedTransaction.ApprovedBy;
            _txtNotes.Text = seedTransaction.InternalNotes;
            SetTemplateAttachment(_seedAttachments.Count > 0 ? _seedAttachments[0].Id : "", _seedAttachments.Count > 0 ? _seedAttachments[0].DisplayTitle : "");
        }
        else
        {
            _cmbCategory.SelectedIndex = 0;
            SetTemplateAttachment("", "");
        }

        UpdatePatternLiveTest();

        // Fußleiste mit Trennlinie und ausreichend Abstand zum unteren Fensterrand
        var footerBorder = new Border
        {
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 14, 0, 4),
            Margin = new Thickness(0, 10, 0, 0)
        };
        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnCancel = new Button { Content = "Abbrechen", Height = 36, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 10, 0) };
        var btnSave = new Button { Content = "✔ Regel speichern", Height = 36, Padding = new Thickness(18, 0, 18, 0), FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true };
        btnSave.SetResourceReference(Control.BackgroundProperty, "ThemePrimaryBrush");
        btnSave.SetResourceReference(Control.ForegroundProperty, "ThemePrimaryForegroundBrush");

        btnCancel.Click += (_, _) => Close();
        btnSave.Click += (_, _) => OnSave();

        btnBar.Children.Add(btnCancel);
        btnBar.Children.Add(btnSave);
        footerBorder.Child = btnBar;
        Grid.SetRow(footerBorder, 1);
        root.Children.Add(footerBorder);

        Content = root;
    }
    /// <summary>Aktualisiert die Anzeige des ausgewählten Dauerbelegs in der Beleg-Karte.</summary>
    private void SetTemplateAttachment(string attachmentId, string label)
    {
        _selectedTemplateAttachmentId = attachmentId ?? "";
        _selectedTemplateAttachmentLabel = label ?? "";
        if (string.IsNullOrWhiteSpace(_selectedTemplateAttachmentId))
        {
            _lblTemplateDocTitle.Text = "Kein Dauerbeleg hinterlegt";
            _lblTemplateDocSub.Text = "Neue monatliche Rechnungen werden separat erfasst.";
        }
        else
        {
            _lblTemplateDocTitle.Text = $"📄 {(string.IsNullOrWhiteSpace(_selectedTemplateAttachmentLabel) ? _selectedTemplateAttachmentId : _selectedTemplateAttachmentLabel)}";
            _lblTemplateDocSub.Text = "Wird automatisch als Beleg mit jeder passenden Buchung verknüpft.";
        }
    }

    /// <summary>Öffnet den Beleg-Erfassungsdialog, um einen Vertrag/Dauerbeleg neu zu archivieren.</summary>
    /// <summary>Öffnet den Dateidialog zum Auswählen eines neuen Dauerbelegs.</summary>
    private void OnUploadTemplateAttachment()
    {
        var ofd = new OpenFileDialog
        {
            Title = "Dauerbeleg / Vertrag auswählen",
            Filter = "Belege (*.pdf;*.jpg;*.jpeg;*.png;*.xml)|*.pdf;*.jpg;*.jpeg;*.png;*.xml|Alle Dateien (*.*)|*.*"
        };
        if (ofd.ShowDialog() == true)
            ProcessTemplateFile(ofd.FileName);
    }

    /// <summary>Übergibt die gewählte oder per Drag & Drop abgelegte Datei an den Beleg-Erfassungsdialog.</summary>
    private void ProcessTemplateFile(string filePath)
    {
        var cap = new ReceiptCaptureWindow(filePath, fixedTransaction: null, inboxRelativePath: null) { Owner = this };
        cap.ShowDialog();
        if (cap.WasArchived && !string.IsNullOrWhiteSpace(cap.ArchivedStoredFileName))
        {
            var latest = AppSession.Repo?.FindLatestAttachmentByStoredFileName(cap.ArchivedStoredFileName);
            if (latest != null)
                SetTemplateAttachment(latest.Id, latest.DisplayTitle);
        }
    }

    /// <summary>Prüft das Wildcard-Muster live gegen den Verwendungszweck der Beispiel-Buchung.</summary>
    private void UpdatePatternLiveTest()
    {
        if (string.IsNullOrWhiteSpace(_samplePurposeForLiveTest)) return;
        bool ok = RecurringRuleMatcher.MatchesWildcard(_samplePurposeForLiveTest, _txtPattern.Text);

        _lblPatternTestTitle.Text = ok
            ? "Meldung: ✔ Muster passt zum Verwendungszweck"
            : "Meldung: ⚠ Muster passt NICHT zum Verwendungszweck";
        _lblPatternTestTitle.SetResourceReference(TextBlock.ForegroundProperty, ok ? "ThemeSuccessBrush" : "ThemeAccentTextBrush");

        _lblPatternTestBody.Text = _samplePurposeForLiveTest;
    }


    /// <summary>Validiert die Pflichtfelder und übernimmt alle Eingaben in das Regel-Objekt.</summary>
    private void OnSave()
    {
        string name = _txtName.Text.Trim();
        string iban = RecurringRuleMatcher.NormalizeIban(_txtIban.Text);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(iban))
        {
            MessageBox.Show("Bitte mindestens eine Bezeichnung und die IBAN angeben.", "Pflichtfelder fehlen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        decimal? exactAmt = null;
        if (!string.IsNullOrWhiteSpace(_txtExactAmount.Text))
        {
            if (!decimal.TryParse(_txtExactAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal parsed))
            {
                MessageBox.Show("Bitte einen gültigen Betrag eingeben oder das Feld leer lassen.", "Ungültiger Betrag", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            exactAmt = Math.Abs(parsed);
        }

        // Falls "Nachfolge-Regel anlegen" geklickt wurde: alte Regel deaktivieren und neue Regel erzeugen
        if (_isReplacingExistingRule)
        {
            Rule.IsActive = false;
            ReplacedOldRule = Rule;
            Rule = new RecurringBookingRule();
        }

        Rule.Name = name;
        Rule.IsActive = _chkActive.IsChecked == true;
        Rule.MatchIban = iban;
        Rule.PurposePattern = _txtPattern.Text.Trim();
        Rule.ExactAmount = exactAmt;
        Rule.Department = _cmbDepartment.SelectedItem as string ?? "";
        Rule.CategoryId = (_cmbCategory.SelectedItem as BookingCategory)?.Id ?? "";
        Rule.ApprovedBy = _txtApprovedBy.Text.Trim();
        Rule.DefaultNotes = _txtNotes.Text.Trim();
        Rule.TemplateAttachmentId = _selectedTemplateAttachmentId;
        Rule.TemplateAttachmentLabel = _selectedTemplateAttachmentLabel;

        DialogResult = true;
        Close();
    }

    private static string Trunc(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";
}
