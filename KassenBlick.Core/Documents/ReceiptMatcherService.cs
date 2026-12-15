using System;
using System.Collections.Generic;
using System.Linq;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Documents;

public record MatchSuggestion(TransactionEntry Transaction, int ConfidenceScore, string MatchReason);

public class ReceiptMatcherService
{
    private readonly KasseRepository _repo;

    public ReceiptMatcherService(KasseRepository repo)
    {
        _repo = repo;
    }

    public List<MatchSuggestion> FindMatchingTransactions(string filePath, string? accountId = null)
    {
        var extracted = DocumentTextExtractor.AnalyzeFile(filePath);
        var allTransactions = _repo.SearchTransactions(accountId);
        var results = new List<MatchSuggestion>();

        foreach (var tx in allTransactions)
        {
            int score = 0;
            var reasons = new List<string>();

            // 1. Exakter Betragsvergleich (höchstes Gewicht)
            if (extracted.DetectedAmount.HasValue && Math.Abs(tx.Amount) == extracted.DetectedAmount.Value)
            {
                score += 60;
                reasons.Add($"Exakter Betrag ({extracted.DetectedAmount.Value:0.00} EUR)");
            }

            // 2. Datumsnähe (Rechnungsdatum liegt meist 0 bis 21 Tage vor Buchungsdatum)
            if (extracted.DetectedDate.HasValue)
            {
                double dayDiff = Math.Abs((tx.BookingDate - extracted.DetectedDate.Value).TotalDays);
                if (dayDiff <= 3) { score += 25; reasons.Add("Datum nahezu identisch"); }
                else if (dayDiff <= 21) { score += 15; reasons.Add("Datum im Zahlungsfenster"); }
            }

            // 3. Partnername oder Rechnungsnummer taucht im Belegtext auf
            if (!string.IsNullOrWhiteSpace(tx.PartnerName) && tx.PartnerName.Length >= 4)
            {
                string firstWord = tx.PartnerName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                if (firstWord.Length >= 4 && extracted.FullText.Contains(firstWord, StringComparison.OrdinalIgnoreCase))
                {
                    score += 20;
                    reasons.Add($"Partner '{firstWord}' im Dokument gefunden");
                }
            }

            // 4. Bonus, falls die Buchung noch gar keinen aktiven Beleg hat
            bool hasActiveReceipt = _repo.GetAttachmentsForTransaction(tx.Id).Any(a => a.Status == AttachmentStatus.Active);
            if (!hasActiveReceipt && score > 0)
            {
                score += 10;
                reasons.Add("Buchung hat noch keinen Beleg");
            }

            if (score >= 40)
                results.Add(new MatchSuggestion(tx, Math.Min(score, 100), string.Join(" • ", reasons)));
        }

        return results.OrderByDescending(r => r.ConfidenceScore).ToList();
    }
}
