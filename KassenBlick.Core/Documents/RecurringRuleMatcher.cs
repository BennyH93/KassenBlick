using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Documents;

public static class RecurringRuleMatcher
{
    public static string NormalizeIban(string? iban)
        => string.IsNullOrWhiteSpace(iban) ? "" : iban.Replace(" ", "").Trim().ToUpperInvariant();

    /// <summary>
    /// Prüft einen Text gegen ein Wildcard-Muster (* = beliebig viele Zeichen, ? = genau 1 Zeichen).
    /// </summary>
    public static bool MatchesWildcard(string? inputText, string? wildcardPattern)
    {
        if (string.IsNullOrWhiteSpace(wildcardPattern))
            return true;

        string text = (inputText ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        string regexPattern = "^" + Regex.Escape(wildcardPattern.Trim())
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";

        return Regex.IsMatch(text, regexPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    public static RecurringBookingRule? FindMatchingRule(TransactionEntry tx, IEnumerable<RecurringBookingRule> rules)
    {
        string txIban = NormalizeIban(tx.PartnerIban);
        if (string.IsNullOrWhiteSpace(txIban))
            return null;

        foreach (var rule in rules.Where(r => r.IsActive))
        {
            string ruleIban = NormalizeIban(rule.MatchIban);
            if (string.IsNullOrWhiteSpace(ruleIban) || !string.Equals(txIban, ruleIban, StringComparison.Ordinal))
                continue;

            if (rule.ExactAmount.HasValue && Math.Abs(Math.Abs(tx.Amount) - Math.Abs(rule.ExactAmount.Value)) > 0.01m)
                continue;

            if (!MatchesWildcard(tx.Purpose, rule.PurposePattern))
                continue;

            return rule;
        }
        return null;
    }

    /// <summary>
    /// Wendet passende Dauerauftrags-Regeln auf eine Liste von Buchungen an (nur Entwürfe ohne bestehende Zuordnung).
    /// Gibt die Anzahl aktualisierter Buchungen zurück.
    /// </summary>
    public static int ApplyRulesToTransactions(
        IEnumerable<TransactionEntry> transactions,
        AppConfig config,
        KasseRepository repo,
        string actor)
    {
        if (config.RecurringRules == null || config.RecurringRules.Count == 0)
            return 0;

        int appliedCount = 0;
        foreach (var tx in transactions.Where(t => t.Status == BookingStatus.Draft))
        {
            var rule = FindMatchingRule(tx, config.RecurringRules);
            if (rule == null) continue;

            bool changed = false;

            if (string.IsNullOrWhiteSpace(tx.Department) && !string.IsNullOrWhiteSpace(rule.Department))
            {
                tx.Department = rule.Department;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(tx.CategoryId) && !string.IsNullOrWhiteSpace(rule.CategoryId))
            {
                var cat = config.Categories.FirstOrDefault(c => c.Id == rule.CategoryId);
                if (cat != null)
                {
                    tx.CategoryId = cat.Id;
                    tx.CategoryName = cat.Name;
                    tx.Sphere = cat.Sphere;
                    changed = true;
                }
            }

            if (string.IsNullOrWhiteSpace(tx.ApprovedBy) && !string.IsNullOrWhiteSpace(rule.ApprovedBy))
            {
                tx.ApprovedBy = rule.ApprovedBy;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(rule.DefaultNotes) && !tx.InternalNotes.Contains(rule.DefaultNotes, StringComparison.OrdinalIgnoreCase))
            {
                tx.InternalNotes = string.IsNullOrWhiteSpace(tx.InternalNotes)
                    ? rule.DefaultNotes
                    : $"{tx.InternalNotes} | {rule.DefaultNotes}";
                changed = true;
            }

            // Optionalen Dauerbeleg (z. B. Mietvertrag) mit dieser Buchung verknüpfen, falls noch nicht vorhanden
            if (!string.IsNullOrWhiteSpace(rule.TemplateAttachmentId))
            {
                var existingAtts = repo.GetAttachmentsForTransaction(tx.Id);
                var template = repo.FindAttachmentById(rule.TemplateAttachmentId);
                if (template != null && !existingAtts.Any(a => a.Status == AttachmentStatus.Active && a.RelativeFilePath == template.RelativeFilePath))
                {
                    var linkedCopy = new ReceiptAttachment
                    {
                        TransactionId = tx.Id,
                        RelativeFilePath = template.RelativeFilePath,
                        OriginalFileName = template.OriginalFileName,
                        DocumentType = template.DocumentType,
                        DocumentDate = template.DocumentDate,
                        PartnerName = template.PartnerName,
                        InvoiceNumber = template.InvoiceNumber,
                        Purpose = template.Purpose,
                        Notes = $"Dauerbeleg ({rule.Name})",
                        Department = tx.Department,
                        CategoryId = tx.CategoryId,
                        Amount = Math.Abs(tx.Amount),
                        IsExpense = tx.Amount < 0,
                        FileSha256Hash = template.FileSha256Hash,
                        FileSizeBytes = template.FileSizeBytes,
                        ExtractedFullText = template.ExtractedFullText,
                        UploadedBy = actor
                    };
                    repo.AddAttachment(linkedCopy, actor);
                    changed = true;
                }
            }

            if (changed)
            {
                repo.SaveTransaction(tx, actor);
                repo.AppendAuditEntry(actor, "Dauerauftrags-Regel angewendet", "Transaction", tx.Id, $"Regel '{rule.Name}' angewendet.");
                appliedCount++;
            }
        }

        return appliedCount;
    }
}
