using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KassenBlick.Core.Documents;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class ManualBookingWindow : Window
{
    private readonly BankAccount _account;
    public bool WasSaved { get; private set; }

    public ManualBookingWindow(BankAccount account)
    {
        InitializeComponent();
        _account = account;

        TxtHeaderAccount.Text = $"{_account.DisplayNameWithIcon} – Neue Buchung";
        DpBookingDate.SelectedDate = DateTime.Today;
        CmbDepartment.ItemsSource = AppSession.Config.Departments;
        CmbCategory.ItemsSource = AppSession.Config.Categories.Where(c => c.IsActive).ToList();

        // Externe Rechnungs-/Quittungs-Nr. bleibt optional leer (Archiv-Nr. B0001... wird automatisch beim Archivieren vergeben)
        TxtInvoiceNumber.Text = "";
        // Freigabe bleibt bewusst leer (Vier-Augen-Prinzip: Kassierer bucht, Leitung gibt frei)
        TxtApprovedBy.Text = "";
    }


    private void CmbDirection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LblPartner == null) return;
        bool isExpense = CmbDirection.SelectedIndex == 0;
        LblPartner.Text = isExpense ? "Empfänger (gezahlt an):" : "Einzahler (erhalten von):";
    }

    private void ReceiptOption_Changed(object sender, RoutedEventArgs e)
    {
        if (ChkOpenGeneratedPdf == null || PanelExistingFile == null) return;
        ChkOpenGeneratedPdf.IsEnabled = RbCreateReceiptPdf.IsChecked == true;
        PanelExistingFile.Visibility = RbAttachExistingFile.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnBrowseReceipt_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Belege|*.pdf;*.jpg;*.jpeg;*.png;*.eml|Alle Dateien|*.*"
        };
        if (dlg.ShowDialog() == true)
            TxtAttachedFilePath.Text = dlg.FileName;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(TxtAmount.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out decimal rawAmount) || rawAmount <= 0)
        {
            MessageBox.Show("Bitte einen gültigen positiven Betrag eingeben (z. B. 25,50).", "Ungültiger Betrag", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string partner = TxtPartner.Text.Trim();
        string purpose = TxtPurpose.Text.Trim();
        if (string.IsNullOrWhiteSpace(partner) && string.IsNullOrWhiteSpace(purpose))
        {
            MessageBox.Show("Bitte mindestens Empfänger/Einzahler oder Verwendungszweck angeben.", "Angaben unvollständig", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (RbAttachExistingFile.IsChecked == true && !File.Exists(TxtAttachedFilePath.Text))
        {
            MessageBox.Show("Bitte wähle eine gültige Beleg-Datei aus oder nutze die automatische PDF-Quittung.", "Beleg fehlt", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool isExpense = CmbDirection.SelectedIndex == 0;
        decimal signedAmount = isExpense ? -Math.Abs(rawAmount) : Math.Abs(rawAmount);
        DateTime bookingDate = DpBookingDate.SelectedDate ?? DateTime.Today;
        string dept = CmbDepartment.SelectedItem as string ?? "";
        var cat = CmbCategory.SelectedItem as BookingCategory;
        string invNr = TxtInvoiceNumber.Text.Trim();
        string approvedBy = TxtApprovedBy.Text.Trim();
        string notes = TxtNotes.Text.Trim();

        var tx = new TransactionEntry
        {
            BankAccountId = _account.Id,
            // Eindeutige Referenz für SQLite UNIQUE-Constraint auf ExternalTransactionHash
            ExternalTransactionHash = $"MANUAL_{Guid.NewGuid():N}",
            BookingDate = bookingDate,
            ValueDate = bookingDate,
            Amount = signedAmount,
            PartnerName = partner,
            Purpose = purpose,
            Department = dept,
            CategoryId = cat?.Id ?? "",
            CategoryName = cat?.Name ?? "",
            Sphere = cat?.Sphere ?? "",
            InvoiceNumber = invNr,
            ApprovedBy = approvedBy,
            InternalNotes = notes,
            BookingText = isExpense ? "Bar- / Handkassenausgabe" : "Bar- / Handkasseneinnahme",
            IsEigenbeleg = RbCreateReceiptPdf.IsChecked == true
        };

        string? tempGeneratedPdf = null;

        try
        {
            // 1. Buchung speichern & Kontostand der Handkasse aktualisieren
            AppSession.Repo!.SaveTransaction(tx, AppSession.CurrentActor);
            _account.CurrentBalance += signedAmount;
            AppSession.Repo.UpsertBankAccount(_account, AppSession.CurrentActor);

            // 2. Beleg oder erzeugte PDF-Quittung archivieren
            if (RbCreateReceiptPdf.IsChecked == true)
            {
                string safeType = isExpense ? "Beleg_Ausgabe" : "Beleg_Einnahme";
                string nextReceiptNr = AppSession.Repo!.GetNextSequentialReceiptNumber();
                tempGeneratedPdf = Path.Combine(Path.GetTempPath(), $"{safeType}_{bookingDate:yyyyMMdd}_{nextReceiptNr}.pdf");

                ReceiptPdfGenerator.GenerateReceiptPdf(
                    tempGeneratedPdf,
                    AppSession.Config.VereinName,
                    _account,
                    tx,
                    nextReceiptNr,
                    AppSession.CurrentActor);

                await AppSession.RefreshStorageTokenIfNeededAsync();
                await AppSession.ReceiptStorage!.ArchiveReceiptWithMetadataAsync(
                    tempGeneratedPdf, tx, bookingDate, isExpense,
                    partner, invNr, isExpense ? "Eigenbeleg" : "Quittung",
                    purpose, notes, dept, cat?.Id ?? "", Math.Abs(signedAmount),
                    AppSession.CurrentActor, allowDuplicate: true);

                if (ChkOpenGeneratedPdf.IsChecked == true && File.Exists(tempGeneratedPdf))
                {
                    Process.Start(new ProcessStartInfo(tempGeneratedPdf) { UseShellExecute = true });
                }
            }
            else if (RbAttachExistingFile.IsChecked == true)
            {
                await AppSession.RefreshStorageTokenIfNeededAsync();
                await AppSession.ReceiptStorage!.ArchiveReceiptWithMetadataAsync(
                    TxtAttachedFilePath.Text, tx, bookingDate, isExpense,
                    partner, invNr, "Quittung",
                    purpose, notes, dept, cat?.Id ?? "", Math.Abs(signedAmount),
                    AppSession.CurrentActor, allowDuplicate: false);
            }

            if (AppSession.Sync != null)
                await AppSession.Sync.PushAfterSaveAsync();

            WasSaved = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Fehler beim Speichern der Buchung:\n\n" + ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}