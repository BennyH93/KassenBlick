using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KassenBlick.Core.Models;
using Microsoft.Data.Sqlite;

namespace KassenBlick.Core.Database;

public partial class KasseRepository
{
    public TransactionEntry CreateStornoBooking(string originalTransactionId, string reason, string actor)
    {
        var original = GetTransactionById(originalTransactionId)
            ?? throw new InvalidOperationException("Ursprungsbuchung nicht gefunden.");

        var storno = new TransactionEntry
        {
            BankAccountId = original.BankAccountId,
            BookingDate = DateTime.Today,
            ValueDate = DateTime.Today,
            Amount = -original.Amount,
            PartnerName = original.PartnerName,
            PartnerIban = original.PartnerIban,
            Purpose = $"STORNO zu Buchung vom {original.BookingDate:dd.MM.yyyy}: {reason} ({original.Purpose})",
            CategoryId = original.CategoryId,
            Sphere = original.Sphere,
            CategoryName = original.CategoryName,
            ApprovedBy = actor,
            InternalNotes = $"Automatische GoBD-Gegenbuchung zu ID {original.Id}",
            StornoOfTransactionId = original.Id,
            Status = BookingStatus.Locked,
            LockedAt = DateTime.UtcNow,
            LockedBy = actor
        };

        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO Transactions (
                Id, BankAccountId, ExternalTransactionHash, BookingDate, ValueDate, Amount,
                PartnerName, PartnerIban, Purpose, CategoryId, Sphere, CategoryName,
                ApprovedBy, InternalNotes, IsEigenbeleg, Status, LockedAt, LockedBy,
                StornoOfTransactionId, CreatedAt, UpdatedAt
            ) VALUES (
                $Id, $BankAccountId, $ExternalTransactionHash, $BookingDate, $ValueDate, $Amount,
                $PartnerName, $PartnerIban, $Purpose, $CategoryId, $Sphere, $CategoryName,
                $ApprovedBy, $InternalNotes, $IsEigenbeleg, $Status, $LockedAt, $LockedBy,
                $StornoOfTransactionId, $CreatedAt, $UpdatedAt
            );
            """;
        BindTransactionParameters(cmd, storno);
        cmd.ExecuteNonQuery();

        RebuildSearchIndexForTransaction(conn, tx, storno.Id);
        AppendAuditEntry(conn, tx, actor, "TRANSACTION_STORNO_CREATED", "Transaction", storno.Id, new { OriginalId = original.Id, Reason = reason });
        tx.Commit();

        return storno;
    }

    public TransactionEntry? GetTransactionById(string id)
    {
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM Transactions WHERE Id = $Id;";
        cmd.Parameters.AddWithValue("$Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapTransaction(reader) : null;
    }

    public List<TransactionEntry> SearchTransactions(string? accountId = null, string? fullTextQuery = null)
    {
        var list = new List<TransactionEntry>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();

        if (!string.IsNullOrWhiteSpace(fullTextQuery))
        {
            string raw = fullTextQuery.Trim();
            var tokens = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(t => $"\"{t.Replace("\"", "\"\"")}\"*");
            string ftsQuery = string.Join(" ", tokens);

            bool isNumeric = decimal.TryParse(raw.Replace("€", "").Trim(), NumberStyles.Any, CultureInfo.GetCultureInfo("de-DE"), out decimal parsedAmount)
                          || decimal.TryParse(raw.Replace("€", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out parsedAmount);

            if (isNumeric)
            {
                cmd.CommandText = """
                    SELECT t.*,
                           EXISTS(SELECT 1 FROM ReceiptAttachments r WHERE r.TransactionId = t.Id AND r.Status = 0) AS HasActiveAttachment
                    FROM Transactions t
                    WHERE ($AccountId IS NULL OR t.BankAccountId = $AccountId)
                      AND (
                            t.Id IN (SELECT TransactionId FROM SearchIndex WHERE SearchIndex MATCH $Query)
                            OR ABS(ABS(t.Amount) - ABS($AmountVal)) < 0.005
                          )
                    ORDER BY t.BookingDate DESC;
                    """;
                cmd.Parameters.AddWithValue("$AmountVal", (double)parsedAmount);
            }
            else
            {
                cmd.CommandText = """
                    SELECT t.*,
                           EXISTS(SELECT 1 FROM ReceiptAttachments r WHERE r.TransactionId = t.Id AND r.Status = 0) AS HasActiveAttachment
                    FROM Transactions t
                    WHERE ($AccountId IS NULL OR t.BankAccountId = $AccountId)
                      AND t.Id IN (SELECT TransactionId FROM SearchIndex WHERE SearchIndex MATCH $Query)
                    ORDER BY t.BookingDate DESC;
                    """;
            }

            cmd.Parameters.AddWithValue("$Query", ftsQuery);
        }
        else
        {
            cmd.CommandText = """
                SELECT t.*,
                       EXISTS(SELECT 1 FROM ReceiptAttachments r WHERE r.TransactionId = t.Id AND r.Status = 0) AS HasActiveAttachment
                FROM Transactions t
                WHERE ($AccountId IS NULL OR t.BankAccountId = $AccountId)
                ORDER BY t.BookingDate DESC;
                """;
        }

        cmd.Parameters.AddWithValue("$AccountId", string.IsNullOrEmpty(accountId) ? DBNull.Value : accountId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(MapTransaction(reader));

        return list;
    }

    private static void BindTransactionParameters(SqliteCommand cmd, TransactionEntry entry)
    {
        cmd.Parameters.AddWithValue("$Id", entry.Id);
        cmd.Parameters.AddWithValue("$BankAccountId", entry.BankAccountId);
        cmd.Parameters.AddWithValue("$ExternalTransactionHash", entry.ExternalTransactionHash);
        cmd.Parameters.AddWithValue("$BookingDate", entry.BookingDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$ValueDate", entry.ValueDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$Amount", (double)entry.Amount);
        cmd.Parameters.AddWithValue("$PartnerName", entry.PartnerName);
        cmd.Parameters.AddWithValue("$PartnerIban", entry.PartnerIban);
        cmd.Parameters.AddWithValue("$Purpose", entry.Purpose);
        cmd.Parameters.AddWithValue("$CategoryId", entry.CategoryId);
        cmd.Parameters.AddWithValue("$Sphere", entry.Sphere);
        cmd.Parameters.AddWithValue("$CategoryName", entry.CategoryName);
        cmd.Parameters.AddWithValue("$ApprovedBy", entry.ApprovedBy);
        cmd.Parameters.AddWithValue("$InternalNotes", entry.InternalNotes);
        cmd.Parameters.AddWithValue("$IsEigenbeleg", entry.IsEigenbeleg ? 1 : 0);
        cmd.Parameters.AddWithValue("$Status", (int)entry.Status);
        cmd.Parameters.AddWithValue("$LockedAt", entry.LockedAt?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$LockedBy", entry.LockedBy);
        cmd.Parameters.AddWithValue("$StornoOfTransactionId", entry.StornoOfTransactionId);
        cmd.Parameters.AddWithValue("$CreatedAt", entry.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$UpdatedAt", entry.UpdatedAt.ToString("O"));
    }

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
        CustomerNumber = SafeString(r, "CustomerNumber")

    };

    private static DateTime? SafeDate(SqliteDataReader r, string col)
    {
        string raw = SafeString(r, col);
        return DateTime.TryParse(raw, null, DateTimeStyles.RoundtripKind, out var dt) ? dt : null;
    }

    private static string SafeString(SqliteDataReader r, string col) =>
        Enumerable.Range(0, r.FieldCount).Any(i => r.GetName(i).Equals(col, StringComparison.OrdinalIgnoreCase)) && !r.IsDBNull(r.GetOrdinal(col))
            ? r.GetString(r.GetOrdinal(col))
            : "";

    private static int SafeInt(SqliteDataReader r, string col) =>
        Enumerable.Range(0, r.FieldCount).Any(i => r.GetName(i).Equals(col, StringComparison.OrdinalIgnoreCase)) && !r.IsDBNull(r.GetOrdinal(col))
            ? r.GetInt32(r.GetOrdinal(col))
            : 0;
}
