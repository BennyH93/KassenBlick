using System;
using System.Collections.Generic;
using System.Linq;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Banking;

public class SmartLearningService
{
    private readonly KasseRepository _repo;
    private readonly List<BookingCategory> _categories;

    public SmartLearningService(KasseRepository repo, List<BookingCategory> categories)
    {
        _repo = repo;
        _categories = categories;
    }

    /// <summary>
    /// Lernt aus historischen Buchungen (IBAN, Empfängername, Verwendungszweck) und
    /// schlägt für neue Buchungen automatisch die passende Vereins-Steuer-Sphäre & Kategorie vor.
    /// </summary>
    public void ApplyLearnedCategoryIfEmpty(TransactionEntry entry, List<TransactionEntry> historicalCategorized)
    {
        if (!string.IsNullOrWhiteSpace(entry.CategoryId) || historicalCategorized.Count == 0)
            return;

        // 1. Höchste Sicherheit: Gleiche Partner-IBAN (und gleiches Vorzeichen Einnahme/Ausgabe)
        if (!string.IsNullOrWhiteSpace(entry.PartnerIban))
        {
            var byIban = historicalCategorized
                .Where(h => h.PartnerIban.Equals(entry.PartnerIban, StringComparison.OrdinalIgnoreCase)
                            && (h.Amount < 0) == (entry.Amount < 0))
                .GroupBy(h => h.CategoryId)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            if (byIban != null && ApplyCategoryById(entry, byIban.Key))
                return;
        }

        // 2. Zweite Stufe: Gleicher Partnername (z. B. Tankstelle, Supermarkt, Kreisverband)
        if (!string.IsNullOrWhiteSpace(entry.PartnerName) && entry.PartnerName.Length >= 4)
        {
            var byPartner = historicalCategorized
                .Where(h => h.PartnerName.Equals(entry.PartnerName, StringComparison.OrdinalIgnoreCase)
                            && (h.Amount < 0) == (entry.Amount < 0))
                .GroupBy(h => h.CategoryId)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            if (byPartner != null && ApplyCategoryById(entry, byPartner.Key))
                return;
        }

        // 3. Dritte Stufe: Wiederkehrende Schlüsselwörter im Verwendungszweck (mind. 5 Zeichen)
        var words = (entry.Purpose ?? "")
            .Split(new[] { ' ', ',', '.', ';', '-', '/', ':', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 5 && !w.All(char.IsDigit))
            .Select(w => w.ToLowerInvariant())
            .Distinct()
            .ToList();

        if (words.Count == 0) return;

        var keywordMatch = historicalCategorized
            .Where(h => (h.Amount < 0) == (entry.Amount < 0)
                        && words.Any(w => (h.Purpose ?? "").Contains(w, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(h => h.CategoryId)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();

        if (keywordMatch != null && keywordMatch.Count() >= 2)
            ApplyCategoryById(entry, keywordMatch.Key);
    }

    private bool ApplyCategoryById(TransactionEntry entry, string categoryId)
    {
        var cat = _categories.FirstOrDefault(c => c.Id == categoryId);
        if (cat == null) return false;

        entry.CategoryId = cat.Id;
        entry.Sphere = cat.Sphere;
        entry.CategoryName = cat.Name;
        return true;
    }
}
