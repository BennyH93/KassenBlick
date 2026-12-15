using System;

namespace KassenBlick.Core.Models;

public class AuditLogEntry
{
    public long SequenceNumber { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";       // z. B. Windows-User / Kassierername
    public string Action { get; set; } = "";      // z. B. "BOOKING_LOCKED", "RECEIPT_REPLACED", "BANK_IMPORT"
    public string EntityType { get; set; } = "";  // "Transaction", "Attachment", "Account"
    public string EntityId { get; set; } = "";
    public string DetailsJson { get; set; } = ""; // Vorher-/Nachher-Werte

    // Kryptografische Verkettung (SHA-256 über SequenceNumber + Timestamp + Action + Details + PreviousHash)
    public string PreviousHash { get; set; } = "GENESIS";
    public string EntryHash { get; set; } = "";
}
