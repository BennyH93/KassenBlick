using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KassenBlick.Core.Banking;
using KassenBlick.Core.Models;

namespace KassenBlick.UI;

public partial class CsvImportMappingWindow : Window
{
    private readonly CsvBankImporter _importer;
    private readonly CsvInspectionResult _inspection;
    private readonly BankAccount _account;
    private readonly string _csvPath;
    private bool _isInitializing = true;

    public int ImportedCount { get; private set; }
    public int DuplicateCount { get; private set; }

    public CsvImportMappingWindow(CsvBankImporter importer, string csvPath, BankAccount account)
    {
        InitializeComponent();
        _importer = importer;
        _csvPath = csvPath;
        _account = account;
        _inspection = _importer.InspectCsvFile(csvPath);

        TxtHeaderInfo.Text = $"CSV-Import für Konto: {account.DisplayName}";
        if (account.IsAutomaticSync)
            TxtFinTsWarning.Visibility = Visibility.Visible;

        var options = new List<KeyValuePair<int, string>> { new(-1, "— Nicht zuordnen —") };
        for (int i = 0; i < _inspection.Headers.Count; i++)
        {
            string sample = i < _inspection.FirstDataRow.Count ? _inspection.FirstDataRow[i].Trim() : "";
            if (sample.Length > 28) sample = sample[..28] + "…";
            options.Add(new(i, $"[{i + 1}] {_inspection.Headers[i]} (z. B. \"{sample}\")"));
        }

        var map = _inspection.SuggestedMapping;
        BindCombo(CmbBookingDate, options, map.ColBookingDate);
        BindCombo(CmbValueDate, options, map.ColValueDate);
        BindCombo(CmbPartner, options, map.ColPartner);
        BindCombo(CmbIban, options, map.ColIban);
        BindCombo(CmbPurpose, options, map.ColPurpose);
        BindCombo(CmbAmount, options, map.ColAmount);
        BindCombo(CmbDebitCredit, options, map.ColDebitCreditFlag);

        _isInitializing = false;
        RefreshPreview();
    }

    private static void BindCombo(ComboBox cmb, List<KeyValuePair<int, string>> items, int selectedCol)
    {
        cmb.ItemsSource = items;
        cmb.DisplayMemberPath = "Value";
        cmb.SelectedValuePath = "Key";
        cmb.SelectedValue = selectedCol >= 0 ? selectedCol : -1;
    }

    private void Mapping_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing) RefreshPreview();
    }

    private CsvColumnMapping ReadCurrentMapping() => new()
    {
        HeaderRowIndex = _inspection.SuggestedMapping.HeaderRowIndex,
        Delimiter = _inspection.SuggestedMapping.Delimiter,
        ColBookingDate = (int)(CmbBookingDate.SelectedValue ?? -1),
        ColValueDate = (int)(CmbValueDate.SelectedValue ?? -1),
        ColPartner = (int)(CmbPartner.SelectedValue ?? -1),
        ColIban = (int)(CmbIban.SelectedValue ?? -1),
        ColPurpose = (int)(CmbPurpose.SelectedValue ?? -1),
        ColAmount = (int)(CmbAmount.SelectedValue ?? -1),
        ColDebitCreditFlag = (int)(CmbDebitCredit.SelectedValue ?? -1)
    };

    private void RefreshPreview()
    {
        var rows = _importer.BuildPreviewRows(_inspection, ReadCurrentMapping(), _account);
        GridPreview.ItemsSource = rows;
        int neu = rows.Count(r => !r.IsDuplicate);
        int dup = rows.Count(r => r.IsDuplicate);
        TxtPreviewSummary.Text = $"Vorschau: {neu} neue Buchung(en) werden importiert  •  {dup} bereits vorhandene Buchung(en) werden übersprungen";
        BtnImport.IsEnabled = neu > 0;
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var rows = _importer.BuildPreviewRows(_inspection, ReadCurrentMapping(), _account);
        (ImportedCount, DuplicateCount) = _importer.ImportMappedRows(rows, _account, AppSession.CurrentActor, System.IO.Path.GetFileName(_csvPath));
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
}
