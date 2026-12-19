using System;

namespace KassenBlick.Core.Models;

public enum AttachmentStatus
{
    Active = 0,     // Aktueller, gültiger Beleg
    Replaced = 1    // archiviert (durch neueren Beleg ersetzt, bleibt im Prüfungsarchiv erhalten)
}

public class ReceiptAttachment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TransactionId { get; set; } = "";
    public bool IsReplaced => Status != AttachmentStatus.Active;
    public string TooltipInfo => IsReplaced ? $"Deaktiviert / Ersetzt – Grund: {ReplacementReason}" : $"{DocumentType} ({OriginalFileName}) – Doppelklick zum Öffnen";
    public string CustomerNumber { get; set; } = "";



    // Dateipfad relativ zum Kassen-Stammordner (z. B. "Belege/2026/2026-03-14_Musterfirma_376-04EUR.pdf")
    public string RelativeFilePath { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public string DocumentType { get; set; } = "Rechnung"; // Rechnung, E-Mail-Freigabe, Lieferschein, Eigenbeleg, ZUGFeRD
    public DateTime? DocumentDate { get; set; }
    // Metadaten für vorerfasste ("offene") Belege ohne Buchung
    public bool IsUnassigned => string.IsNullOrWhiteSpace(TransactionId);
    public string PartnerName { get; set; } = "";
    public string InvoiceNumber { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Department { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public decimal? Amount { get; set; }
    public bool IsExpense { get; set; } = true;

    public string StoredFileName => string.IsNullOrWhiteSpace(RelativeFilePath)
        ? OriginalFileName
        : System.IO.Path.GetFileName(RelativeFilePath);

    public string DisplayTitle
    {
        get
        {
            string fileName = StoredFileName;
            bool fileStartsWithDate = System.Text.RegularExpressions.Regex.IsMatch(
                fileName, @"^(\d{4}-\d{2}-\d{2}|\d{2}\.\d{2}\.\d{4})\b");

            string datePart = (!fileStartsWithDate && DocumentDate.HasValue)
                ? $" • {DocumentDate:dd.MM.yyyy}"
                : "";
            string replacedTag = IsReplaced ? " [ERSETZT]" : "";
            return $"[{DocumentType}{datePart}] {fileName}{replacedTag}";
        }
    }

    // Integritätsprüfung (SHA-256 der Datei)
    public string FileSha256Hash { get; set; } = "";
    public long FileSizeBytes { get; set; }

    // Ausgelesener Volltext (aus PDF, ZUGFeRD-XML oder E-Mail-Body für die sekundenschnelle FTS5-Suche!)
    public string ExtractedFullText { get; set; } = "";

    // Ersetzungs-Historie (kein hartes Löschen!)
    public AttachmentStatus Status { get; set; } = AttachmentStatus.Active;
    public string ReplacedByAttachmentId { get; set; } = "";
    public string ReplacementReason { get; set; } = "";

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public string UploadedBy { get; set; } = "";
}
