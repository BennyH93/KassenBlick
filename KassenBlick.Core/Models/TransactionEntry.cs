using System;

namespace KassenBlick.Core.Models;

public enum BookingStatus
{
    Draft = 0,      // Offen / in Bearbeitung (darf noch editiert werden)
    Locked = 1      // festgeschrieben (unveränderbar, Korrekturen nur via Storno/Gegenbuchung)
}

public class TransactionEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string BankAccountId { get; set; } = "";
    public decimal RunningBalance { get; set; }
    public string ExpenseDisplay => Amount < 0 ? $"{Math.Abs(Amount):N2} €" : "";
    public string IncomeDisplay => Amount > 0 ? $"{Amount:N2} €" : "";
    public string CustomerNumber { get; set; } = "";


    // Eindeutige Bank-Referenz (verhindert doppelte Imports bei FinTS & CSV)
    public string ExternalTransactionHash { get; set; } = "";

    public DateTime BookingDate { get; set; } = DateTime.Today;
    public DateTime ValueDate { get; set; } = DateTime.Today;
    public decimal Amount { get; set; } // Positiv = Einnahme, Negativ = Ausgabe
    public bool IsExpense => Amount < 0;


    public string PartnerName { get; set; } = "";
    public string PartnerIban { get; set; } = "";
    public string Purpose { get; set; } = ""; // Verwendungszweck

    // Vereins-Zuordnung
    public string CategoryId { get; set; } = "";
    public string Sphere { get; set; } = "";
    public string CategoryName { get; set; } = "";
    public string Department { get; set; } = "";
    public string InvoiceNumber { get; set; } = "";
    public DateTime? InvoiceDate { get; set; }
    public string DocumentType { get; set; } = "";

    // Freigabe-Workflow (aus weitergeleiteter E-Mail oder manuell)
    public string ApprovedBy { get; set; } = ""; // z. B. "Bereitschaftsleitung (bereitschaft@...)"
    public string InternalNotes { get; set; } = "";
    public bool IsEigenbeleg { get; set; } = false;

    // Festschreibung & Storno-Verknüpfung
    public BookingStatus Status { get; set; } = BookingStatus.Draft;
    public DateTime? LockedAt { get; set; }
    public string LockedBy { get; set; } = "";
    public string StornoOfTransactionId { get; set; } = ""; // Falls dies eine Storno-Gegenbuchung ist

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string PartnerBic { get; set; } = "";
    public string BookingText { get; set; } = "";
    public string EndToEndId { get; set; } = "";
    public string MandateId { get; set; } = "";
    public string CustomerRef { get; set; } = "";
    public string UltimatePartnerName { get; set; } = "";
    public bool IsStorno { get; set; }
    public string RawBankData { get; set; } = "";
    public bool HasActiveAttachment { get; set; }

    public bool IsFiled =>
    Status == BookingStatus.Locked &&
    (HasActiveAttachment || IsEigenbeleg) &&
    !string.IsNullOrWhiteSpace(Department) &&
    !string.IsNullOrWhiteSpace(CategoryId);

    /// <summary>Optional im Admin-/Debug-Modus manuell überschriebene Jahres-Laufnummer.</summary>
    public int? ManualReportNumber { get; set; }

    public int EffectiveReportNumber => ManualReportNumber is > 0 ? ManualReportNumber.Value : ReportNumber;

    public string EffectiveReportNumberDisplay => EffectiveReportNumber > 0 ? $"#{EffectiveReportNumber:000}" : "";

    /// <summary>Sortierreihenfolge für die kombinierte Status-Spalte: 0 = Beleg fehlt, 1 = Beleg da (Entwurf), 2 = Abgelegt &amp; festgeschrieben.</summary>
    public int StatusSortOrder =>
        IsFiled ? 2 :
        (HasActiveAttachment || IsEigenbeleg) ? 1 : 0;

    /// <summary>Fortlaufende Jahres-Laufnummer pro Konto (identisch zum HTML-Kassenbericht).</summary>
    public int ReportNumber { get; set; }

    public string ReportNumberDisplay => ReportNumber > 0 ? $"#{ReportNumber:000}" : "";


    /// <summary>Haupttext in der Tabelle: Interne Bemerkung (falls vorhanden), sonst Bank-Verwendungszweck.</summary>
    public string PrimaryPurposeDisplay =>
        !string.IsNullOrWhiteSpace(InternalNotes) ? InternalNotes.Trim() : Purpose;

    /// <summary>Zeigt den Bank-Zweck klein darunter an, wenn eine abweichende Interne Bemerkung gepflegt ist.</summary>
    public string SecondaryBankPurposeDisplay =>
        (!string.IsNullOrWhiteSpace(InternalNotes) && !string.IsNullOrWhiteSpace(Purpose) &&
         !string.Equals(InternalNotes.Trim(), Purpose.Trim(), StringComparison.OrdinalIgnoreCase))
            ? $"Bank: {Purpose.Trim()}"
            : "";

    public bool HasSecondaryBankPurpose => !string.IsNullOrEmpty(SecondaryBankPurposeDisplay);



    public string FiledCheckmark => IsFiled ? "✔" : "";

    public string FiledTooltip
    {
        get
        {
            if (IsFiled) return "Vollständig abgelegt & festgeschrieben (Beleg, Bereich & Kategorie vorhanden)";
            var missing = new System.Collections.Generic.List<string>();
            if (!HasActiveAttachment && !IsEigenbeleg) missing.Add("Beleg");
            if (string.IsNullOrWhiteSpace(Department)) missing.Add("Bereich");
            if (string.IsNullOrWhiteSpace(CategoryId)) missing.Add("Kategorie");
            if (Status != BookingStatus.Locked) missing.Add("Festschreibung");
            return "Noch offen – fehlt: " + string.Join(", ", missing);
        }
    }


    // Beleg-Symbol für die Status-Spalte (Dokument vorhanden, Eigenbeleg oder leer)
    public string ReceiptStatusIcon =>
        HasActiveAttachment ? "📄" : (IsEigenbeleg ? "📝" : "");

    // Kombinierter Tooltip für die Status-Spalte (Dokument | Abgelegt)
    public string StatusTooltip
    {
        get
        {
            string docPart = HasActiveAttachment
                ? "Dokument: Beleg angehängt"
                : (IsEigenbeleg ? "Dokument: Eigenbeleg hinterlegt" : "Dokument: Kein Beleg vorhanden");
            return $"{docPart}\nStatus: {FiledTooltip}";
        }
    }



}
