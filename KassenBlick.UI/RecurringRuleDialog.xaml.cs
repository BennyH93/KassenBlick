using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using KassenBlick.Core.Documents;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class RecurringRuleDialog : Window
{
    public RecurringBookingRule Rule { get; private set; }
    public RecurringBookingRule? ReplacedOldRule { get; private set; }

    private bool _isReplacingExistingRule;
    private string _selectedTemplateAttachmentId = "";
    private string _selectedTemplateAttachmentLabel = "";
    private readonly string _samplePurposeForLiveTest;
    private readonly List<ReceiptAttachment> _seedAttachments;

    public RecurringRuleDialog(
        RecurringBookingRule? existingRule = null,
        TransactionEntry? seedTransaction = null,
        IEnumerable<ReceiptAttachment>? seedAttachments = null)
    {
        InitializeComponent();

        bool isEdit = existingRule != null;
        Title = isEdit ? "Dauerauftrags-Regel bearbeiten" : "Neue Dauerauftrags-Regel anlegen";
        TxtHeaderTitle.Text = Title;

        Rule = existingRule ?? new RecurringBookingRule();
        _samplePurposeForLiveTest = seedTransaction?.Purpose ?? "";
        _seedAttachments = seedAttachments?.Where(a => a.Status == AttachmentStatus.Active).ToList() ?? new List<ReceiptAttachment>();

        if (isEdit)
            BtnReplace.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(_samplePurposeForLiveTest))
            ExpPatternTest.Visibility = Visibility.Visible;

        if (_seedAttachments.Count > 0)
            BtnUseSeed.Visibility = Visibility.Visible;

        var depts = new List<string> { "" };
        depts.AddRange(AppSession.Config.Departments);
        CmbDepartment.ItemsSource = depts;

        var cats = new List<BookingCategory> { new() { Id = "", Name = "", Sphere = "" } };
        cats.AddRange(AppSession.Config.Categories.Where(c => c.IsActive));
        CmbCategory.ItemsSource = cats;

        if (existingRule != null)
        {
            TxtName.Text = existingRule.Name;
            ChkActive.IsChecked = existingRule.IsActive;
            TxtIban.Text = existingRule.MatchIban;
            TxtPattern.Text = existingRule.PurposePattern;
            TxtExactAmount.Text = existingRule.ExactAmount.HasValue ? existingRule.ExactAmount.Value.ToString("0.00", CultureInfo.CurrentCulture) : "";
            CmbDepartment.SelectedItem = existingRule.Department;
            CmbCategory.SelectedItem = cats.FirstOrDefault(c => c.Id == existingRule.CategoryId) ?? cats[0];
            TxtApprovedBy.Text = existingRule.ApprovedBy;
            TxtNotes.Text = existingRule.DefaultNotes;
            SetTemplateAttachment(existingRule.TemplateAttachmentId, existingRule.TemplateAttachmentLabel);
        }
        else if (seedTransaction != null)
        {
            TxtName.Text = string.IsNullOrWhiteSpace(seedTransaction.PartnerName) ? "Dauerauftrag" : seedTransaction.PartnerName;
            TxtIban.Text = RecurringRuleMatcher.NormalizeIban(seedTransaction.PartnerIban);

            string smartPattern = string.IsNullOrWhiteSpace(seedTransaction.Purpose)
                ? "*"
                : Regex.Replace(seedTransaction.Purpose.Trim(), @"\d[\d\.\-\/]*", "*");
            smartPattern = Regex.Replace(smartPattern, @"\*+", "*");
            TxtPattern.Text = $"*{smartPattern.Trim('*')}*";

            TxtExactAmount.Text = Math.Abs(seedTransaction.Amount).ToString("0.00", CultureInfo.CurrentCulture);
            CmbDepartment.SelectedItem = seedTransaction.Department;
            CmbCategory.SelectedItem = cats.FirstOrDefault(c => c.Id == seedTransaction.CategoryId) ?? cats[0];
            TxtApprovedBy.Text = seedTransaction.ApprovedBy;
            TxtNotes.Text = seedTransaction.InternalNotes;
            SetTemplateAttachment(_seedAttachments.Count > 0 ? _seedAttachments[0].Id : "", _seedAttachments.Count > 0 ? _seedAttachments[0].DisplayTitle : "");
        }
        else
        {
            CmbCategory.SelectedIndex = 0;
            SetTemplateAttachment("", "");
        }

        UpdatePatternLiveTest();
    }

    private void BtnReplace_Click(object sender, RoutedEventArgs e)
    {
        _isReplacingExistingRule = true;
        ChkActive.IsChecked = true;
        BtnReplace.IsEnabled = false;
        BtnReplace.Content = "✔ Wird als Nachfolge-Regel gespeichert";
    }

    private void TxtPattern_TextChanged(object sender, TextChangedEventArgs e) => UpdatePatternLiveTest();

    private void ChkWrapSamplePurpose_Changed(object sender, RoutedEventArgs e)
    {
        if (LblPatternTestBody != null)
            LblPatternTestBody.TextWrapping = ChkWrapSamplePurpose.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void DocBox_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DocBox_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            ProcessTemplateFile(files[0]);
    }

    private void BtnUseSeed_Click(object sender, RoutedEventArgs e)
    {
        if (_seedAttachments.Count > 0)
            SetTemplateAttachment(_seedAttachments[0].Id, _seedAttachments[0].DisplayTitle);
    }

    private void BtnUploadDoc_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Dauerbeleg / Vertrag auswählen",
            Filter = "Belege (*.pdf;*.jpg;*.jpeg;*.png;*.xml)|*.pdf;*.jpg;*.jpeg;*.png;*.xml|Alle Dateien (*.*)|*.*"
        };
        if (ofd.ShowDialog() == true)
            ProcessTemplateFile(ofd.FileName);
    }

    private void BtnClearDoc_Click(object sender, RoutedEventArgs e) => SetTemplateAttachment("", "");

    private void SetTemplateAttachment(string attachmentId, string label)
    {
        _selectedTemplateAttachmentId = attachmentId ?? "";
        _selectedTemplateAttachmentLabel = label ?? "";
        if (string.IsNullOrWhiteSpace(_selectedTemplateAttachmentId))
        {
            LblTemplateDocTitle.Text = "Kein Dauerbeleg hinterlegt";
            LblTemplateDocSub.Text = "Neue monatliche Rechnungen werden separat erfasst.";
        }
        else
        {
            LblTemplateDocTitle.Text = $"📄 {(string.IsNullOrWhiteSpace(_selectedTemplateAttachmentLabel) ? _selectedTemplateAttachmentId : _selectedTemplateAttachmentLabel)}";
            LblTemplateDocSub.Text = "Wird automatisch als Beleg mit jeder passenden Buchung verknüpft.";
        }
    }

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

    private void UpdatePatternLiveTest()
    {
        if (string.IsNullOrWhiteSpace(_samplePurposeForLiveTest)) return;
        bool ok = RecurringRuleMatcher.MatchesWildcard(_samplePurposeForLiveTest, TxtPattern.Text);

        LblPatternTestTitle.Text = ok
            ? "Meldung: ✔ Muster passt zum Verwendungszweck"
            : "Meldung: ⚠ Muster passt NICHT zum Verwendungszweck";
        LblPatternTestTitle.SetResourceReference(TextBlock.ForegroundProperty, ok ? "ThemeSuccessBrush" : "ThemeAccentTextBrush");
        LblPatternTestBody.Text = _samplePurposeForLiveTest;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtName.Text.Trim();
        string iban = RecurringRuleMatcher.NormalizeIban(TxtIban.Text);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(iban))
        {
            MessageBox.Show("Bitte mindestens eine Bezeichnung und die IBAN angeben.", "Pflichtfelder fehlen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        decimal? exactAmt = null;
        if (!string.IsNullOrWhiteSpace(TxtExactAmount.Text))
        {
            if (!decimal.TryParse(TxtExactAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal parsed))
            {
                MessageBox.Show("Bitte einen gültigen Betrag eingeben oder das Feld leer lassen.", "Ungültiger Betrag", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            exactAmt = Math.Abs(parsed);
        }

        if (_isReplacingExistingRule)
        {
            Rule.IsActive = false;
            ReplacedOldRule = Rule;
            Rule = new RecurringBookingRule();
        }

        Rule.Name = name;
        Rule.IsActive = ChkActive.IsChecked == true;
        Rule.MatchIban = iban;
        Rule.PurposePattern = TxtPattern.Text.Trim();
        Rule.ExactAmount = exactAmt;
        Rule.Department = CmbDepartment.SelectedItem as string ?? "";
        Rule.CategoryId = (CmbCategory.SelectedItem as BookingCategory)?.Id ?? "";
        Rule.ApprovedBy = TxtApprovedBy.Text.Trim();
        Rule.DefaultNotes = TxtNotes.Text.Trim();
        Rule.TemplateAttachmentId = _selectedTemplateAttachmentId;
        Rule.TemplateAttachmentLabel = _selectedTemplateAttachmentLabel;

        DialogResult = true;
        Close();
    }
}
