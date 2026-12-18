using System;

namespace KassenBlick.Core.Models;

public class RecurringBookingRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;

    // Erkennungs-Kriterien (IBAN normalisiert + optionales Wildcard-Muster * und ? im Verwendungszweck)
    public string MatchIban { get; set; } = "";
    public string PurposePattern { get; set; } = "";
    public decimal? ExactAmount { get; set; }

    // Vorbelegung für passende Buchungen
    public string Department { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public string ApprovedBy { get; set; } = "";
    public string DefaultNotes { get; set; } = "";

    // Optionaler Dauerbeleg (z. B. Mietvertrag / Jahresbescheid aus dem Archiv, der automatisch verknüpft wird)
    public string TemplateAttachmentId { get; set; } = "";
    public string TemplateAttachmentLabel { get; set; } = "";

    public string DisplaySummary =>
        $"{(IsActive ? "✔" : "⏸")} {Name}  •  IBAN: {MatchIban}" +
        (string.IsNullOrWhiteSpace(PurposePattern) ? "" : $"  •  Zweck: '{PurposePattern}'") +
        (ExactAmount.HasValue ? $"  •  Betrag: {ExactAmount.Value:N2} €" : "");
}
