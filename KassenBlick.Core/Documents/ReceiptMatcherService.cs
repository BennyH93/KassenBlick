using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Documents;

public record MatchSuggestion(TransactionEntry Transaction, int ConfidenceScore, string MatchReason);

public class ReceiptMatcherService
{
    private readonly KasseRepository _repo;

    // Typische Rechtsformen und Zusätze, die beim Empfänger-Abgleich ignoriert werden
    private static readonly Regex LegalFormRegex = new(
        @"\b(gmbh\s*&\s*co\.?\s*kg|gmbh|co\.?\s*kg|mbh|ug|ag|e\.?\s*v\.?|gbr|ohg|kg|eg|ltd\.?|inc\.?|s\.?a\.?r\.?l\.?|se|co\.?|und|&)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public ReceiptMatcherService(KasseRepository repo)
    {
        _repo = repo;
    }

    /// <summary>Normalisiert einen Firmen-/Empfängernamen (entfernt Rechtsformen, Satzzeichen und doppelte Leerzeichen).</summary>
    public static string NormalizePartnerName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string cleaned = LegalFormRegex.Replace(name, " ");
        cleaned = Regex.Replace(cleaned, @"[^\p{L}\p{N}\s]", " ");
        return Regex.Replace(cleaned, @"\s+", " ").Trim().ToLowerInvariant();
    }

    /// <summary>Berechnet die Namensähnlichkeit (0.0 bis 1.0) unabhängig von GmbH / Co. KG / Schreibweise.</summary>
    public static double CalculatePartnerSimilarity(string? nameA, string? nameB)
    {
        string normA = NormalizePartnerName(nameA);
        string normB = NormalizePartnerName(nameB);
        if (string.IsNullOrWhiteSpace(normA) || string.IsNullOrWhiteSpace(normB)) return 0.0;

        if (normA == normB || normA.Contains(normB) || normB.Contains(normA))
            return 1.0;

        var tokensA = normA.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 3).Distinct().ToList();
        var tokensB = normB.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 3).Distinct().ToList();
        if (tokensA.Count == 0 || tokensB.Count == 0) return 0.0;

        int matches = tokensA.Count(a => tokensB.Any(b => b == a || (a.Length >= 4 && b.StartsWith(a)) || (b.Length >= 4 && a.StartsWith(b))));
        return (double)matches / Math.Min(tokensA.Count, tokensB.Count);
    }

    /// <summary>Bewertet alle Buchungen anhand von bereits erfassten Beleg-Metadaten (für die Ziel-Buchungsauswahl).</summary>
    public List<MatchSuggestion> RankTransactionsForMetadata(
        decimal? amount,
        bool? isExpense,
        DateTime? documentDate,
        string? partnerName,
        string? invoiceNumber,
        string? accountId = null)
    {
        var allTransactions = _repo.SearchTransactions(accountId);
        var results = new List<MatchSuggestion>();

        foreach (var tx in allTransactions)
        {
            int score = 0;
            var reasons = new List<string>();

            // 1. Exakter Betragsvergleich (höchstes Gewicht)
            if (amount.HasValue && Math.Abs(Math.Abs(tx.Amount) - Math.Abs(amount.Value)) <= 0.01m)
            {
                score += 50;
                reasons.Add("Exakter Betrag");

                if (isExpense.HasValue && (tx.Amount < 0) == isExpense.Value)
                    score += 5;
            }

            // 2. Rechnungsnummer im Verwendungszweck oder an der Buchung
            if (!string.IsNullOrWhiteSpace(invoiceNumber) && invoiceNumber.Trim().Length >= 3)
            {
                string inv = invoiceNumber.Trim();
                if ((!string.IsNullOrWhiteSpace(tx.InvoiceNumber) && tx.InvoiceNumber.Contains(inv, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(tx.Purpose) && tx.Purpose.Contains(inv, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 40;
                    reasons.Add($"Re-Nr. {inv}");
                }
            }

            // 3. Normalisierter Empfängername (ignoriert GmbH, e.V., & Co. KG usw.)
            double nameSim = CalculatePartnerSimilarity(partnerName, tx.PartnerName);
            if (nameSim >= 0.8)
            {
                score += 30;
                reasons.Add("Empfänger passt");
            }
            else if (nameSim >= 0.5)
            {
                score += 18;
                reasons.Add("Ähnlicher Empfänger");
            }

            // 4. Datumsnähe (Rechnungsdatum liegt meist 0 bis 21 Tage vor Buchungsdatum)
            if (documentDate.HasValue)
            {
                double dayDiff = Math.Abs((tx.BookingDate.Date - documentDate.Value.Date).TotalDays);
                if (dayDiff <= 4) { score += 15; reasons.Add("Datum nah"); }
                else if (dayDiff <= 21) { score += 8; reasons.Add("Im Zahlungsfenster"); }
            }

            // 5. Bonus, falls die Buchung ein offener Entwurf ohne Beleg ist
            if (score > 0 && tx.Status == BookingStatus.Draft)
            {
                bool hasActiveReceipt = _repo.GetAttachmentsForTransaction(tx.Id).Any(a => a.Status == AttachmentStatus.Active);
                if (!hasActiveReceipt)
                {
                    score += 10;
                    reasons.Add("Beleg fehlt noch");
                }
            }

            results.Add(new MatchSuggestion(tx, Math.Min(score, 100), string.Join(" • ", reasons)));
        }

        return results
            .OrderByDescending(r => r.ConfidenceScore >= 40 ? r.ConfidenceScore : 0)
            .ThenByDescending(r => r.Transaction.BookingDate)
            .ToList();
    }

    public List<MatchSuggestion> FindMatchingTransactions(string filePath, string? accountId = null)
    {
        var extracted = DocumentTextExtractor.AnalyzeFile(filePath);
        return RankTransactionsForMetadata(
            extracted.DetectedAmount,
            extracted.SuggestedIsExpense,
            extracted.DetectedDate,
            extracted.SuggestedSenderOrApprover,
            extracted.DetectedInvoiceNumber,
            accountId)
            .Where(r => r.ConfidenceScore >= 40)
            .ToList();
    }
}
