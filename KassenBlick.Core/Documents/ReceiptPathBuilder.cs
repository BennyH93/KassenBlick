using System;
using System.IO;
using System.Text.RegularExpressions;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Documents;

public static class ReceiptPathBuilder
{
    public static string BuildRelativeReceiptPath(
    AppConfig cfg,
    TransactionEntry tx,
    string belegNr,
    string sourceFilePath,
    string documentType,
    string? detectedInvoiceNumber = null)
    {
        string folderTemplate = tx.Amount < 0 ? cfg.ExpensePathTemplate : cfg.IncomePathTemplate;
        if (string.IsNullOrWhiteSpace(folderTemplate))
            folderTemplate = tx.Amount < 0 ? "ausgang/{Jahr}" : "eingang/{Jahr}";

        string fileTemplate = string.IsNullOrWhiteSpace(cfg.ReceiptFileNameTemplate)
            ? "{BelegID} {Partner} {RechnungsNr} {Typ}"
            : cfg.ReceiptFileNameTemplate;

        string folder = ReplaceTokens(folderTemplate, tx, belegNr, documentType, detectedInvoiceNumber, isFolder: true);
        string baseName = ReplaceTokens(fileTemplate, tx, belegNr, documentType, detectedInvoiceNumber, isFolder: false);
        string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();

        baseName = Regex.Replace(baseName, @"\s{2,}", " ").Trim(' ', '-', '_');
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = $"{belegNr} Beleg";

        return $"{folder.Trim('/')}/{baseName}{ext}";
    }

    private static string ReplaceTokens(
        string template,
        TransactionEntry tx,
        string belegNr,
        string documentType,
        string? detectedInvoiceNumber,
        bool isFolder)
    {
        string partner = SanitizeSpaceFriendly(string.IsNullOrWhiteSpace(tx.PartnerName) ? "Beleg" : tx.PartnerName, isFolder ? 40 : 32);
        string reNr = !string.IsNullOrWhiteSpace(tx.InvoiceNumber)
            ? tx.InvoiceNumber
            : (!string.IsNullOrWhiteSpace(detectedInvoiceNumber)
            ? detectedInvoiceNumber
            : DocumentTextExtractor.DetectInvoiceNumber($"{tx.Purpose} {tx.CustomerRef}"));
        reNr = SanitizeSpaceFriendly(reNr, 24);

        string typ = SanitizeSpaceFriendly(string.IsNullOrWhiteSpace(documentType) ? "Beleg" : documentType, 22);
        string bereich = SanitizeSpaceFriendly(string.IsNullOrWhiteSpace(tx.Department) ? "Allgemein" : tx.Department, 24);
        string betrag = Math.Abs(tx.Amount).ToString("0.00").Replace(",", "-") + "EUR";
        string belegDatum = tx.BookingDate.ToString("yyyy-MM-dd");

        string result = template
            .Replace("{BelegDatum}", belegDatum)
            .Replace("{Datum}", belegDatum)
            .Replace("{Jahr}", tx.BookingDate.ToString("yyyy"))
            .Replace("{Monat}", tx.BookingDate.ToString("MM"))
            .Replace("{BelegID}", belegNr)
            .Replace("{BelegNr}", belegNr)
            .Replace("{Partner}", partner)
            .Replace("{RechnungsNr}", reNr)
            .Replace("{Typ}", typ)
            .Replace("{Bereich}", bereich)
            .Replace("{Betrag}", betrag);

        return result.Replace('\\', '/');
    }

    private static string SanitizeSpaceFriendly(string input, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        string clean = Regex.Replace(input, @"[<>:""/\\|?*\x00-\x1F_]", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim(' ', '.', '-');
        return clean.Length > maxLen ? clean[..maxLen].Trim() : clean;
    }
}
