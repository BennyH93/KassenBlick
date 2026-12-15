using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Banking;

public class CsvBankImporter
{
    private readonly KasseRepository _repo;

    public CsvBankImporter(KasseRepository repo)
    {
        _repo = repo;
    }

    public (int Imported, int Duplicates) ImportCsvFile(string csvFilePath, BankAccount account, string actor)
    {
        // Unterstützt UTF-8 sowie klassische Windows-1252-Bank-CSVs (Umlaute!)
        string content = File.ReadAllText(csvFilePath, Encoding.UTF8);
        if (content.Contains('\uFFFD'))
            content = File.ReadAllText(csvFilePath, Encoding.Latin1);

        var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        char delimiter = lines.FirstOrDefault()?.Count(c => c == ';') >= 3 ? ';' : ',';

        int headerIndex = FindHeaderRowIndex(lines, delimiter);
        if (headerIndex < 0)
            throw new InvalidOperationException("CSV-Kopfzeile (Datum, Betrag, Verwendungszweck) konnte nicht erkannt werden.");

        var headers = SplitCsvLine(lines[headerIndex], delimiter)
            .Select(h => h.Trim().ToLowerInvariant())
            .ToList();

        int colBooking = FindCol(headers, "buchungstag", "buchungsdatum", "datum");
        int colValue = FindCol(headers, "valuta", "wertstellung");
        int colAmount = FindCol(headers, "betrag", "umsatz");
        int colPartner = FindCol(headers, "begünstigter", "auftraggeber", "name", "empfänger", "zahlungspflichtiger");
        int colPurpose = FindCol(headers, "verwendungszweck", "buchungstext", "vorgang");
        int colIban = FindCol(headers, "iban", "kontonummer");

        if (colBooking < 0 || colAmount < 0)
            throw new InvalidOperationException("Pflichtspalten 'Buchungstag' oder 'Betrag' fehlen in der CSV-Datei.");

        string cleanAccountIban = account.Iban.Replace(" ", "").ToUpperInvariant();
        int imported = 0;
        int duplicates = 0;

        for (int i = headerIndex + 1; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i], delimiter);
            if (cols.Count <= Math.Max(colBooking, colAmount)) continue;

            if (!DateTime.TryParseExact(cols[colBooking].Trim(), new[] { "dd.MM.yyyy", "dd.MM.yy", "yyyy-MM-dd" },
                CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out DateTime bookingDate))
                continue;

            DateTime valueDate = bookingDate;
            if (colValue >= 0 && colValue < cols.Count)
                DateTime.TryParseExact(cols[colValue].Trim(), new[] { "dd.MM.yyyy", "dd.MM.yy", "yyyy-MM-dd" },
                    CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out valueDate);

            if (!TryParseGermanDecimal(cols[colAmount], out decimal amount))
                continue;

            string partner = colPartner >= 0 && colPartner < cols.Count ? cols[colPartner].Trim() : "";
            string purpose = colPurpose >= 0 && colPurpose < cols.Count ? cols[colPurpose].Trim() : "";
            string partnerIban = colIban >= 0 && colIban < cols.Count ? cols[colIban].Replace(" ", "").ToUpperInvariant() : "";

            string hash = FinTsImportService.BuildTransactionHash(cleanAccountIban, valueDate, amount, partner, purpose);
            if (_repo.TransactionExistsByExternalHash(hash))
            {
                duplicates++;
                continue;
            }

            _repo.SaveTransaction(new TransactionEntry
            {
                BankAccountId = account.Id,
                ExternalTransactionHash = hash,
                BookingDate = bookingDate,
                ValueDate = valueDate,
                Amount = amount,
                PartnerName = partner,
                PartnerIban = partnerIban,
                Purpose = purpose,
                Status = BookingStatus.Draft
            }, actor);

            imported++;
        }

        return (imported, duplicates);
    }

    private static int FindHeaderRowIndex(string[] lines, char delimiter)
    {
        for (int i = 0; i < Math.Min(lines.Length, 25); i++)
        {
            string lower = lines[i].ToLowerInvariant();
            if ((lower.Contains("buchungstag") || lower.Contains("datum")) && lower.Contains("betrag"))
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
