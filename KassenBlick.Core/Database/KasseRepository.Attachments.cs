using KassenBlick.Core.Models;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Xml.Linq;

namespace KassenBlick.Core.Database;

public partial class KasseRepository
{
    public void AddAttachment(ReceiptAttachment attachment, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ReceiptAttachments (
                Id, TransactionId, RelativeFilePath, OriginalFileName, DocumentType,
                FileSha256Hash, FileSizeBytes, ExtractedFullText, Status,
                ReplacedByAttachmentId, ReplacementReason, UploadedAt, UploadedBy, DocumentDate,
                PartnerName, InvoiceNumber, Purpose, Notes, Department, CategoryId, Amount, IsExpense, CustomerNumber
            ) VALUES (
                $Id, $TransactionId, $RelativeFilePath, $OriginalFileName, $DocumentType,
                $FileSha256Hash, $FileSizeBytes, $ExtractedFullText, $Status,
                $ReplacedByAttachmentId, $ReplacementReason, $UploadedAt, $UploadedBy, $DocumentDate,
                $PartnerName, $InvoiceNumber, $Purpose, $Notes, $Department, $CategoryId, $Amount, $IsExpense, $CustomerNumber
            );
            """;


        BindAttachmentParameters(cmd, attachment);
        cmd.ExecuteNonQuery();

        if (!string.IsNullOrWhiteSpace(attachment.TransactionId))
            RebuildSearchIndexForTransaction(conn, tx, attachment.TransactionId);

        AppendAuditEntry(conn, tx, actor, attachment.IsUnassigned ? "ATTACHMENT_PRECAPTURED" : "ATTACHMENT_ADDED", "ReceiptAttachment", attachment.Id, attachment);
        tx.Commit();
    }

    public void AssignAttachmentToTransaction(string attachmentId, string transactionId, string actor, string? updatedRelativePath = null)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = updatedRelativePath != null
            ? "UPDATE ReceiptAttachments SET TransactionId = $TxId, RelativeFilePath = $Path WHERE Id = $Id;"
            : "UPDATE ReceiptAttachments SET TransactionId = $TxId WHERE Id = $Id;";
        cmd.Parameters.AddWithValue("$TxId", transactionId);
        cmd.Parameters.AddWithValue("$Id", attachmentId);
        if (updatedRelativePath != null)
            cmd.Parameters.AddWithValue("$Path", updatedRelativePath);
        cmd.ExecuteNonQuery();

        RebuildSearchIndexForTransaction(conn, tx, transactionId);
        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_ASSIGNED", "ReceiptAttachment", attachmentId, new { AttachmentId = attachmentId, TransactionId = transactionId, MovedTo = updatedRelativePath });
        tx.Commit();
    }

    public void UnassignAttachmentFromTransaction(string attachmentId, string transactionId, string fileName, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE ReceiptAttachments SET TransactionId = NULL WHERE Id = $Id;";
        cmd.Parameters.AddWithValue("$Id", attachmentId);
        cmd.ExecuteNonQuery();

        RebuildSearchIndexForTransaction(conn, tx, transactionId);
        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_UNASSIGNED_TO_OPEN", "ReceiptAttachment", attachmentId, $"Beleg '{fileName}' von Buchung gelöst -> Offene Belege");
        tx.Commit();
    }

    public void DeleteAttachmentPermanently(string attachmentId, string? transactionId, string fileName, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM ReceiptAttachments WHERE Id = $Id;";
        del.Parameters.AddWithValue("$Id", attachmentId);
        del.ExecuteNonQuery();

        if (!string.IsNullOrWhiteSpace(transactionId))
            RebuildSearchIndexForTransaction(conn, tx, transactionId);

        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_DELETED", "ReceiptAttachment", attachmentId, $"Beleg '{fileName}' endgültig gelöscht");
        tx.Commit();
    }

    public List<ReceiptAttachment> GetUnassignedAttachments()
    {
        var list = new List<ReceiptAttachment>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ReceiptAttachments WHERE (TransactionId IS NULL OR TransactionId = '') AND Status = 0 ORDER BY DocumentDate DESC, UploadedAt DESC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(MapAttachment(reader));
        return list;
    }

    public void ReplaceAttachmentGoBD(string oldAttachmentId, ReceiptAttachment newAttachment, string reason, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using (var updateOld = conn.CreateCommand())
        {
            updateOld.Transaction = tx;
            updateOld.CommandText = """
                UPDATE ReceiptAttachments
                SET Status = 1, ReplacedByAttachmentId = $NewId, ReplacementReason = $Reason
                WHERE Id = $OldId;
                """;
            updateOld.Parameters.AddWithValue("$NewId", newAttachment.Id);
            updateOld.Parameters.AddWithValue("$Reason", reason);
            updateOld.Parameters.AddWithValue("$OldId", oldAttachmentId);
            updateOld.ExecuteNonQuery();
        }

        newAttachment.Status = AttachmentStatus.Active;
        using (var insertNew = conn.CreateCommand())
        {
            insertNew.Transaction = tx;
            insertNew.CommandText = """
            INSERT INTO ReceiptAttachments(
                Id, TransactionId, RelativeFilePath, OriginalFileName, DocumentType,
                FileSha256Hash, FileSizeBytes, ExtractedFullText, Status,
                ReplacedByAttachmentId, ReplacementReason, UploadedAt, UploadedBy, DocumentDate,
                PartnerName, InvoiceNumber, Purpose, Notes, Department, CategoryId, Amount, IsExpense, CustomerNumber
            ) VALUES(
                $Id, $TransactionId, $RelativeFilePath, $OriginalFileName, $DocumentType,
                $FileSha256Hash, $FileSizeBytes, $ExtractedFullText, $Status,
                $ReplacedByAttachmentId, $ReplacementReason, $UploadedAt, $UploadedBy, $DocumentDate,
                $PartnerName, $InvoiceNumber, $Purpose, $Notes, $Department, $CategoryId, $Amount, $IsExpense, $CustomerNumber
            );
            """;

            BindAttachmentParameters(insertNew, newAttachment);
            insertNew.ExecuteNonQuery();
        }

        if (!string.IsNullOrWhiteSpace(newAttachment.TransactionId))
            RebuildSearchIndexForTransaction(conn, tx, newAttachment.TransactionId);

        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_REPLACED_GOBD", "ReceiptAttachment", oldAttachmentId, new { OldId = oldAttachmentId, NewId = newAttachment.Id, Reason = reason });
        tx.Commit();
    }
    public List<ReceiptAttachment> GetAttachmentsForTransaction(string transactionId)
    {
        var list = new List<ReceiptAttachment>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ReceiptAttachments WHERE TransactionId = $TxId ORDER BY UploadedAt ASC;";
        cmd.Parameters.AddWithValue("$TxId", transactionId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(MapAttachment(reader));
        return list;
    }

    public void UpdateAttachmentMetadata(string attachmentId, string documentType, DateTime? documentDate, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE ReceiptAttachments SET DocumentType = $Type, DocumentDate = $Date WHERE Id = $Id;";
        cmd.Parameters.AddWithValue("$Type", documentType ?? "Beleg");
        cmd.Parameters.AddWithValue("$Date", documentDate?.ToString("yyyy-MM-dd") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$Id", attachmentId);
        cmd.ExecuteNonQuery();

        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_UPDATED", "ReceiptAttachment", attachmentId, new { DocumentType = documentType, DocumentDate = documentDate });
        tx.Commit();
    }
    public void UpdateUnassignedAttachmentDetails(ReceiptAttachment att, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE ReceiptAttachments
            SET DocumentType = $Type,
                DocumentDate = $Date,
                PartnerName = $Partner,
                InvoiceNumber = $InvNr,
                Purpose = $Purpose,
                Notes = $Notes,
                Department = $Dept,
                CategoryId = $CatId,
                Amount = $Amount,
                IsExpense = $IsExpense,
                CustomerNumber = $CustNr
            WHERE Id = $Id;
            """;
        cmd.Parameters.AddWithValue("$Type", att.DocumentType ?? "Rechnung");
        cmd.Parameters.AddWithValue("$Date", att.DocumentDate?.ToString("yyyy-MM-dd") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$Partner", att.PartnerName ?? "");
        cmd.Parameters.AddWithValue("$InvNr", att.InvoiceNumber ?? "");
        cmd.Parameters.AddWithValue("$Purpose", att.Purpose ?? "");
        cmd.Parameters.AddWithValue("$Notes", att.Notes ?? "");
        cmd.Parameters.AddWithValue("$Dept", att.Department ?? "");
        cmd.Parameters.AddWithValue("$CatId", att.CategoryId ?? "");
        cmd.Parameters.AddWithValue("$Amount", att.Amount.HasValue ? (double)att.Amount.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$IsExpense", att.IsExpense ? 1 : 0);
        cmd.Parameters.AddWithValue("$Id", att.Id);
        cmd.Parameters.AddWithValue("$CustNr", att.CustomerNumber ?? "");
        cmd.ExecuteNonQuery();

        AppendAuditEntry(conn, tx, actor, "ATTACHMENT_DETAILS_UPDATED", "ReceiptAttachment", att.Id, new
        {
            att.PartnerName,
            att.Amount,
            att.InvoiceNumber,
            att.DocumentDate,
            att.Department,
            att.CategoryId
        });
        tx.Commit();
    }

    // --- Shared transaction-mapping helpers (aus Queries.cs verlagert, um Duplicate-Code zu eliminieren) ---
    private static TransactionEntry MapTransaction(SqliteDataReader r) => new()
    {
        Id = SafeString(r, "Id"),
        BankAccountId = SafeString(r, "BankAccountId"),
        ExternalTransactionHash = SafeString(r, "ExternalTransactionHash"),
        BookingDate = SafeDate(r, "BookingDate") ?? DateTime.Today,
        ValueDate = SafeDate(r, "ValueDate") ?? DateTime.Today,
        Amount = Convert.ToDecimal(r.GetDouble(r.GetOrdinal("Amount"))),
        PartnerName = SafeString(r, "PartnerName"),
        PartnerIban = SafeString(r, "PartnerIban"),
        Purpose = SafeString(r, "Purpose"),
        CategoryId = SafeString(r, "CategoryId"),
        Sphere = SafeString(r, "Sphere"),
        CategoryName = SafeString(r, "CategoryName"),
        Department = string.IsNullOrWhiteSpace(SafeString(r, "Department")) ? "" : SafeString(r, "Department"),
        ApprovedBy = SafeString(r, "ApprovedBy"),
        InternalNotes = SafeString(r, "InternalNotes"),
        IsEigenbeleg = SafeInt(r, "IsEigenbeleg") == 1,
        Status = (BookingStatus)SafeInt(r, "Status"),
        LockedAt = SafeDate(r, "LockedAt"),
        LockedBy = SafeString(r, "LockedBy"),
        StornoOfTransactionId = SafeString(r, "StornoOfTransactionId"),
        CreatedAt = SafeDate(r, "CreatedAt") ?? DateTime.UtcNow,
        UpdatedAt = SafeDate(r, "UpdatedAt") ?? DateTime.UtcNow,
        PartnerBic = SafeString(r, "PartnerBic"),
        BookingText = SafeString(r, "BookingText"),
        EndToEndId = SafeString(r, "EndToEndId"),
        MandateId = SafeString(r, "MandateId"),
        CustomerRef = SafeString(r, "CustomerRef"),
        UltimatePartnerName = SafeString(r, "UltimatePartnerName"),
        IsStorno = SafeInt(r, "IsStorno") == 1,
        RawBankData = SafeString(r, "RawBankData"),
        HasActiveAttachment = SafeInt(r, "HasActiveAttachment") == 1,
        InvoiceNumber = SafeString(r, "InvoiceNumber"),
        InvoiceDate = SafeDate(r, "InvoiceDate"),
        DocumentType = SafeString(r, "DocumentType"),
        CustomerNumber = SafeString(r, "CustomerNumber"),
                ReportNumber = SafeInt(r, "ReportNumber")
            };

    private static DateTime? SafeDate(SqliteDataReader r, string col)
    {
        string raw = SafeString(r, col);
        return DateTime.TryParse(raw, null, DateTimeStyles.RoundtripKind, out var dt) ? dt : null;
    }

    private static string SafeString(SqliteDataReader r, string col) => Enumerable.Range(0, r.FieldCount).Any(i => r.GetName(i).Equals(col, StringComparison.OrdinalIgnoreCase)) && !r.IsDBNull(r.GetOrdinal(col))
        ? r.GetString(r.GetOrdinal(col))
        : "";

    private static int SafeInt(SqliteDataReader r, string col) => Enumerable.Range(0, r.FieldCount).Any(i => r.GetName(i).Equals(col, StringComparison.OrdinalIgnoreCase)) && !r.IsDBNull(r.GetOrdinal(col))
        ? r.GetInt32(r.GetOrdinal(col))
        : 0;

    // ------------------------------------------------------------
    private static ReceiptAttachment MapAttachment(SqliteDataReader reader) => new()
    {
        Id = SafeString(reader, "Id"),
        TransactionId = SafeString(reader, "TransactionId"),
        RelativeFilePath = SafeString(reader, "RelativeFilePath"),
        OriginalFileName = SafeString(reader, "OriginalFileName"),
        DocumentType = SafeString(reader, "DocumentType"),
        DocumentDate = SafeDate(reader, "DocumentDate"),
        PartnerName = SafeString(reader, "PartnerName"),
        InvoiceNumber = SafeString(reader, "InvoiceNumber"),
        CustomerNumber = SafeString(reader, "CustomerNumber"),
        Purpose = SafeString(reader, "Purpose"),
        Notes = SafeString(reader, "Notes"),
        Department = SafeString(reader, "Department"),
        CategoryId = SafeString(reader, "CategoryId"),
        Amount = Enumerable.Range(0, reader.FieldCount).Any(i => reader.GetName(i).Equals("Amount", StringComparison.OrdinalIgnoreCase)) && !reader.IsDBNull(reader.GetOrdinal("Amount"))
            ? Convert.ToDecimal(reader.GetDouble(reader.GetOrdinal("Amount")))
            : null,
        IsExpense = !Enumerable.Range(0, reader.FieldCount).Any(i => reader.GetName(i).Equals("IsExpense", StringComparison.OrdinalIgnoreCase)) || SafeInt(reader, "IsExpense") == 1,
        FileSha256Hash = SafeString(reader, "FileSha256Hash"),
        FileSizeBytes = reader.GetInt64(reader.GetOrdinal("FileSizeBytes")),
        ExtractedFullText = SafeString(reader, "ExtractedFullText"),
        Status = (AttachmentStatus)SafeInt(reader, "Status"),
        ReplacedByAttachmentId = SafeString(reader, "ReplacedByAttachmentId"),
        ReplacementReason = SafeString(reader, "ReplacementReason"),
        UploadedAt = SafeDate(reader, "UploadedAt") ?? DateTime.UtcNow,
        UploadedBy = SafeString(reader, "UploadedBy")
    };

    private static void BindAttachmentParameters(SqliteCommand cmd, ReceiptAttachment a)
    {
        cmd.Parameters.AddWithValue("$Id", a.Id);
        cmd.Parameters.AddWithValue("$TransactionId", string.IsNullOrWhiteSpace(a.TransactionId) ? DBNull.Value : a.TransactionId);
        cmd.Parameters.AddWithValue("$RelativeFilePath", a.RelativeFilePath);
        cmd.Parameters.AddWithValue("$OriginalFileName", a.OriginalFileName);
        cmd.Parameters.AddWithValue("$DocumentType", a.DocumentType);
        cmd.Parameters.AddWithValue("$DocumentDate", a.DocumentDate?.ToString("yyyy-MM-dd") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$PartnerName", a.PartnerName ?? "");
        cmd.Parameters.AddWithValue("$InvoiceNumber", a.InvoiceNumber ?? "");
        cmd.Parameters.AddWithValue("$CustomerNumber", a.CustomerNumber ?? "");
        cmd.Parameters.AddWithValue("$Purpose", a.Purpose ?? "");
        cmd.Parameters.AddWithValue("$Notes", a.Notes ?? "");
        cmd.Parameters.AddWithValue("$Department", a.Department ?? "");
        cmd.Parameters.AddWithValue("$CategoryId", a.CategoryId ?? "");
        cmd.Parameters.AddWithValue("$Amount", a.Amount.HasValue ? (double)a.Amount.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$IsExpense", a.IsExpense ? 1 : 0);
        cmd.Parameters.AddWithValue("$FileSha256Hash", a.FileSha256Hash);
        cmd.Parameters.AddWithValue("$FileSizeBytes", a.FileSizeBytes);
        cmd.Parameters.AddWithValue("$ExtractedFullText", a.ExtractedFullText);
        cmd.Parameters.AddWithValue("$Status", (int)a.Status);
        cmd.Parameters.AddWithValue("$ReplacedByAttachmentId", a.ReplacedByAttachmentId);
        cmd.Parameters.AddWithValue("$ReplacementReason", a.ReplacementReason);
        cmd.Parameters.AddWithValue("$UploadedAt", a.UploadedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$UploadedBy", a.UploadedBy);
    }
}