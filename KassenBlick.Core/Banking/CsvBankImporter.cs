using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Banking;

public class CsvColumnMapping
{
    public int HeaderRowIndex { get; set; }
    public char Delimiter { get; set; } = ';';
    public int ColBookingDate { get; set; } = -1;
    public int ColValueDate { get; set; } = -1;
    public int ColPartner { get; set; } = -1;
    public int ColIban { get; set; } = -1;
    public int ColPurpose { get; set; } = -1;
    public int ColAmount { get; set; } = -1;
    public int ColDebitCreditFlag { get; set; } = -1; // Optional: "S" / "H" (Volksbank)
}

public class CsvPreviewRow
{
    public DateTime BookingDate { get; set; }
    public DateTime ValueDate { get; set; }
    public string PartnerName { get; set; } = "";
    public string PartnerIban { get; set; } = "";
    public string Purpose { get; set; } = "";
    public decimal Amount { get; set; }
    public bool IsDuplicate { get; set; }
    public string StatusLabel => IsDuplicate ? "Übersprungen (schon vorhanden)" : "Neu (wird importiert)";
    public string RawCsvLine { get; set; } = "";
    public string RawCsvHeader { get; set; } = "";
}

public class CsvInspectionResult
{
    public string[] Lines { get; set; } = Array.Empty<string>();
    public List<string> Headers { get; set; } = new();
    public List<string> FirstDataRow { get; set; } = new();
    public CsvColumnMapping SuggestedMapping { get; set; } = new();
}

public class CsvBankImporter
{
    private readonly KasseRepository _repo;

    public CsvBankImporter(KasseRepository repo) => _repo = repo;

    public CsvInspectionResult InspectCsvFile(string csvFilePath)
    {
        string content = File.ReadAllText(csvFilePath, Encoding.UTF8);
        if (content.Contains('\uFFFD'))
            content = File.ReadAllText(csvFilePath, Encoding.Latin1);

        var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        char delimiter = DetectDelimiter(lines);
        int headerIndex = FindHeaderRowIndex(lines, delimiter);
        if (headerIndex < 0) headerIndex = 0;

        var rawHeaders = lines.Length > headerIndex ? SplitCsvLine(lines[headerIndex], delimiter) : new List<string>();
        var firstData = lines.Length > headerIndex + 1 ? SplitCsvLine(lines[headerIndex + 1], delimiter) : new List<string>();
        var lowerHeaders = rawHeaders.Select(h => h.Trim().ToLowerInvariant()).ToList();

        var mapping = new CsvColumnMapping
        {
            HeaderRowIndex = headerIndex,
            Delimiter = delimiter,
            ColBookingDate = FindCol(lowerHeaders, "buchungstag", "buchungsdatum", "datum"),
            ColValueDate = FindCol(lowerHeaders, "valuta", "wertstellung"),
            ColPartner = FindCol(lowerHeaders, "begünstigter", "zahlungspflichtiger", "auftraggeber", "empfänger", "name"),
            ColIban = FindCol(lowerHeaders, "iban", "kontonummer"),
            ColPurpose = FindCol(lowerHeaders, "verwendungszweck", "buchungstext", "vorgang"),
            ColAmount = FindCol(lowerHeaders, "betrag", "umsatz"),
            ColDebitCreditFlag = FindCol(lowerHeaders, "soll/haben", "sh", "kennzeichen", "typ")
        };

        return new CsvInspectionResult
        {
            Lines = lines,
            Headers = rawHeaders,
            FirstDataRow = firstData,
            SuggestedMapping = mapping
        };
    }

    public List<CsvPreviewRow> BuildPreviewRows(CsvInspectionResult inspection, CsvColumnMapping map, BankAccount account)
    {
        var existingTx = _repo.SearchTransactions(account.Id);
        string cleanAccountIban = account.Iban.Replace(" ", "").ToUpperInvariant();
        var result = new List<CsvPreviewRow>();

        if (map.ColBookingDate < 0 || map.ColAmount < 0)
            return result;

        for (int i = map.HeaderRowIndex + 1; i < inspection.Lines.Length; i++)
        {
            var cols = SplitCsvLine(inspection.Lines[i], map.Delimiter);
            if (cols.Count <= Math.Max(map.ColBookingDate, map.ColAmount)) continue;

            if (!DateTime.TryParseExact(cols[map.ColBookingDate].Trim(), new[] { "dd.MM.yyyy", "dd.MM.yy", "yyyy-MM-dd" },
                CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out DateTime bookingDate))
                continue;

            DateTime valueDate = bookingDate;
            if (map.ColValueDate >= 0 && map.ColValueDate < cols.Count)
                DateTime.TryParseExact(cols[map.ColValueDate].Trim(), new[] { "dd.MM.yyyy", "dd.MM.yy", "yyyy-MM-dd" },
                    CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out valueDate);

            if (!TryParseGermanDecimal(cols[map.ColAmount], out decimal amount))
                continue;

            // Optional: Volksbank Soll/Haben-Spalte ("S" = Ausgabe, "H" = Einnahme) anwenden
            if (map.ColDebitCreditFlag >= 0 && map.ColDebitCreditFlag < cols.Count)
            {
                string flag = cols[map.ColDebitCreditFlag].Trim().ToUpperInvariant();
                if (flag is "S" or "SOLL" or "D" or "DEBIT") amount = -Math.Abs(amount);
                else if (flag is "H" or "HABEN" or "C" or "CREDIT") amount = Math.Abs(amount);
            }

            string partner = map.ColPartner >= 0 && map.ColPartner < cols.Count ? cols[map.ColPartner].Trim() : "";
            string purpose = map.ColPurpose >= 0 && map.ColPurpose < cols.Count ? cols[map.ColPurpose].Trim() : "";
            string partnerIban = map.ColIban >= 0 && map.ColIban < cols.Count ? cols[map.ColIban].Replace(" ", "").ToUpperInvariant() : "";

            string hash = FinTsImportService.BuildTransactionHash(cleanAccountIban, valueDate, amount, partner, purpose);
            bool isDup = _repo.TransactionExistsByExternalHash(hash) ||
                         existingTx.Any(t =>
                             t.Amount == amount &&
                             (Math.Abs((t.BookingDate.Date - bookingDate.Date).TotalDays) <= 1 ||
                              Math.Abs((t.ValueDate.Date - valueDate.Date).TotalDays) <= 1));

            result.Add(new CsvPreviewRow
            {
                BookingDate = bookingDate,
                ValueDate = valueDate,
                PartnerName = partner,
                PartnerIban = partnerIban,
                Purpose = purpose,
                Amount = amount,
                IsDuplicate = isDup,
                RawCsvHeader = inspection.Lines.Length > map.HeaderRowIndex ? inspection.Lines[map.HeaderRowIndex] : "",
                RawCsvLine = inspection.Lines[i]
            });
        }

        return result;
    }

    public (int Imported, int Duplicates) ImportMappedRows(IEnumerable<CsvPreviewRow> rows, BankAccount account, string actor, string sourceFileName = "")
    {
        string cleanAccountIban = account.Iban.Replace(" ", "").ToUpperInvariant();
        string headerLine = string.Join(";", rows.FirstOrDefault() != null ? Array.Empty<string>() : Array.Empty<string>());
        int imported = 0;
        int duplicates = 0;

        foreach (var r in rows)
        {
            if (r.IsDuplicate)
            {
                duplicates++;
                continue;
            }

            string rawBlock =
                $"Import-Verfahren: Bank-CSV-Import\n" +
                $"Quelldatei:       {(string.IsNullOrWhiteSpace(sourceFileName) ? "CSV-Datei" : sourceFileName)}\n" +
                $"Importiert am:    {DateTime.Now:dd.MM.yyyy HH:mm:ss} Uhr ({actor})\n" +
                $"------------------------------------------------------------\n" +
                $"CSV-Kopfzeile:\n{r.RawCsvHeader}\n\n" +
                $"CSV-Originalzeile:\n{r.RawCsvLine}";


            string hash = FinTsImportService.BuildTransactionHash(cleanAccountIban, r.ValueDate, r.Amount, r.PartnerName, r.Purpose);
            _repo.SaveTransaction(new TransactionEntry
            {
                BankAccountId = account.Id,
                ExternalTransactionHash = hash,
                BookingDate = r.BookingDate,
                ValueDate = r.ValueDate,
                Amount = r.Amount,
                PartnerName = r.PartnerName,
                PartnerIban = r.PartnerIban,
                Purpose = r.Purpose,
                RawBankData = rawBlock,
                Status = BookingStatus.Draft
            }, actor);

            imported++;
        }

        return (imported, duplicates);
    }

    private static char DetectDelimiter(string[] lines)
    {
        var sample = lines.Take(15).ToList();
        int semi = sample.Sum(l => l.Count(c => c == ';'));
        int comma = sample.Sum(l => l.Count(c => c == ','));
        int tab = sample.Sum(l => l.Count(c => c == '\t'));
        if (tab > semi && tab > comma) return '\t';
        return semi >= comma ? ';' : ',';
    }

    private static int FindHeaderRowIndex(string[] lines, char delimiter)
    {
        for (int i = 0; i < Math.Min(lines.Length, 25); i++)
        {
            string lower = lines[i].ToLowerInvariant();
            if ((lower.Contains("buchungstag") || lower.Contains("datum")) && (lower.Contains("betrag") || lower.Contains("umsatz")))
                return i;
        }
        return -1;
    }

    private static int FindCol(List<string> headers, params string[] keywords)
        => headers.FindIndex(h => keywords.Any(k => h.Contains(k)));

    private static bool TryParseGermanDecimal(string raw, out decimal value)
    {
        string cleaned = raw.Replace("EUR", "").Replace("€", "").Replace(" ", "").Trim();
        return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.GetCultureInfo("de-DE"), out value);
    }

    private static List<string> SplitCsvLine(string line, char delimiter)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char c in line)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (c == delimiter && !inQuotes) { result.Add(current.ToString()); current.Clear(); continue; }
            current.Append(c);
        }
        result.Add(current.ToString());
        return result;
    }
}
