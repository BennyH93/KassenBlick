using System;
using KassenBlick.Core.Models;
using Microsoft.Data.Sqlite;

namespace KassenBlick.Core.Database;

public partial class KasseRepository
{
    public bool TransactionExistsByExternalHash(string externalHash)
    {
        if (string.IsNullOrWhiteSpace(externalHash)) return false;
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM Transactions WHERE ExternalTransactionHash = $Hash;";
        cmd.Parameters.AddWithValue("$Hash", externalHash);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    public void SaveTransaction(TransactionEntry entry, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        bool isNew;
        int? oldReportNumber;
        using (var chkCmd = conn.CreateCommand())
        {
            chkCmd.Transaction = tx;
            chkCmd.CommandText = "SELECT ReportNumber FROM Transactions WHERE Id = $id;";
            chkCmd.Parameters.AddWithValue("$id", entry.Id);
            object? nr = chkCmd.ExecuteScalar();
            isNew = nr is null or DBNull;
            oldReportNumber = isNew ? null : Convert.ToInt32(nr);
        }

        if (entry.ReportNumber <= 0)
        {
            using var nrCmd = conn.CreateCommand();
            nrCmd.Transaction = tx;
            nrCmd.CommandText = "SELECT COALESCE(MAX(ReportNumber), 0) FROM Transactions WHERE BankAccountId = $a AND substr(BookingDate, 1, 4) = $y AND Id <> $id;";
            nrCmd.Parameters.AddWithValue("$a", entry.BankAccountId);
            nrCmd.Parameters.AddWithValue("$y", entry.BookingDate.ToString("yyyy"));
            nrCmd.Parameters.AddWithValue("$id", entry.Id);
            entry.ReportNumber = Convert.ToInt32(nrCmd.ExecuteScalar() ?? 0) + 1;
        }
        else if (!isNew && oldReportNumber != entry.ReportNumber)
        {
            ShiftNumberSeries(conn, tx, entry, oldReportNumber.Value, entry.ReportNumber);
        }

        using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT Status FROM Transactions WHERE Id = $Id;";
            checkCmd.Parameters.AddWithValue("$Id", entry.Id);
            var existingStatus = checkCmd.ExecuteScalar();
            if (existingStatus != null && existingStatus != DBNull.Value && Convert.ToInt32(existingStatus) == (int)BookingStatus.Locked)
            {
                using var updateLockedCmd = conn.CreateCommand();
                updateLockedCmd.Transaction = tx;
                updateLockedCmd.CommandText = """
                    UPDATE Transactions
                    SET Sphere = $Sphere,
                        CategoryId = $CategoryId,
                        CategoryName = $CategoryName,
                        ApprovedBy = $ApprovedBy,
                        InternalNotes = $InternalNotes,
                        PartnerName = $PartnerName,
                        PartnerIban = $PartnerIban,
                        Amount = $Amount,
                        Purpose = $Purpose,
                        Department = $Department,
                        InvoiceNumber = $InvoiceNumber,
                        InvoiceDate = $InvoiceDate,
                        DocumentType = $DocumentType,
                        CustomerNumber = $CustomerNumber,
                        ReportNumber = $ReportNumber,
                        UpdatedAt = $UpdatedAt
                    WHERE Id = $Id;
                    """;
                updateLockedCmd.Parameters.AddWithValue("$Sphere", entry.Sphere);
                updateLockedCmd.Parameters.AddWithValue("$CategoryId", entry.CategoryId);
                updateLockedCmd.Parameters.AddWithValue("$CategoryName", entry.CategoryName);
                updateLockedCmd.Parameters.AddWithValue("$ApprovedBy", entry.ApprovedBy);
                updateLockedCmd.Parameters.AddWithValue("$InternalNotes", entry.InternalNotes);
                updateLockedCmd.Parameters.AddWithValue("$PartnerName", entry.PartnerName);
                updateLockedCmd.Parameters.AddWithValue("$PartnerIban", entry.PartnerIban);
                updateLockedCmd.Parameters.AddWithValue("$Amount", (double)entry.Amount);
                updateLockedCmd.Parameters.AddWithValue("$Purpose", entry.Purpose);
                updateLockedCmd.Parameters.AddWithValue("$Department", string.IsNullOrWhiteSpace(entry.Department) ? "" : entry.Department);
                updateLockedCmd.Parameters.AddWithValue("$InvoiceNumber", entry.InvoiceNumber ?? "");
                updateLockedCmd.Parameters.AddWithValue("$InvoiceDate", entry.InvoiceDate?.ToString("yyyy-MM-dd") ?? (object)DBNull.Value);
                updateLockedCmd.Parameters.AddWithValue("$DocumentType", entry.DocumentType ?? "");
                updateLockedCmd.Parameters.AddWithValue("$CustomerNumber", entry.CustomerNumber ?? "");
                updateLockedCmd.Parameters.AddWithValue("$ReportNumber", entry.ReportNumber);
                updateLockedCmd.Parameters.AddWithValue("$UpdatedAt", DateTime.UtcNow.ToString("O"));
                updateLockedCmd.Parameters.AddWithValue("$Id", entry.Id);
                updateLockedCmd.ExecuteNonQuery();

                RebuildSearchIndexForTransaction(conn, tx, entry.Id);
                tx.Commit();
                return;
            }
        }

        entry.UpdatedAt = DateTime.UtcNow;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO Transactions (
                Id, BankAccountId, ExternalTransactionHash, BookingDate, ValueDate, Amount,
                PartnerName, PartnerIban, PartnerBic, BookingText, EndToEndId, MandateId,
                CustomerRef, UltimatePartnerName, IsStorno, RawBankData,
                Purpose, CategoryId, Sphere, CategoryName,
                ApprovedBy, InternalNotes, IsEigenbeleg, Status, LockedAt, LockedBy,
                StornoOfTransactionId, CreatedAt, UpdatedAt, Department,
                InvoiceNumber, InvoiceDate, DocumentType, CustomerNumber, ReportNumber
            ) VALUES (
                $Id, $BankAccountId, $ExternalTransactionHash, $BookingDate, $ValueDate, $Amount,
                $PartnerName, $PartnerIban, $PartnerBic, $BookingText, $EndToEndId, $MandateId,
                $CustomerRef, $UltimatePartnerName, $IsStorno, $RawBankData,
                $Purpose, $CategoryId, $Sphere, $CategoryName,
                $ApprovedBy, $InternalNotes, $IsEigenbeleg, $Status, $LockedAt, $LockedBy,
                $StornoOfTransactionId, $CreatedAt, $UpdatedAt, $Department,
                $InvoiceNumber, $InvoiceDate, $DocumentType, $CustomerNumber, $ReportNumber
            )
            ON CONFLICT(Id) DO UPDATE SET
                CategoryId = excluded.CategoryId,
                Sphere = excluded.Sphere,
                CategoryName = excluded.CategoryName,
                ApprovedBy = excluded.ApprovedBy,
                InternalNotes = excluded.InternalNotes,
                IsEigenbeleg = excluded.IsEigenbeleg,
                PartnerName = excluded.PartnerName,
                PartnerIban = excluded.PartnerIban,
                PartnerBic = excluded.PartnerBic,
                BookingText = excluded.BookingText,
                EndToEndId = excluded.EndToEndId,
                MandateId = excluded.MandateId,
                CustomerRef = excluded.CustomerRef,
                UltimatePartnerName = excluded.UltimatePartnerName,
                IsStorno = excluded.IsStorno,
                RawBankData = CASE WHEN excluded.RawBankData <> '' THEN excluded.RawBankData ELSE Transactions.RawBankData END,
                Purpose = excluded.Purpose,
                UpdatedAt = excluded.UpdatedAt,
                Department = excluded.Department,
                InvoiceNumber = excluded.InvoiceNumber,
                InvoiceDate = excluded.InvoiceDate,
                DocumentType = excluded.DocumentType,
                CustomerNumber = excluded.CustomerNumber,
                ReportNumber = excluded.ReportNumber;
            """;

        BindTransactionParameters(cmd, entry);
        cmd.Parameters.AddWithValue("$PartnerBic", entry.PartnerBic ?? "");
        cmd.Parameters.AddWithValue("$BookingText", entry.BookingText ?? "");
        cmd.Parameters.AddWithValue("$EndToEndId", entry.EndToEndId ?? "");
        cmd.Parameters.AddWithValue("$MandateId", entry.MandateId ?? "");
        cmd.Parameters.AddWithValue("$CustomerRef", entry.CustomerRef ?? "");
        cmd.Parameters.AddWithValue("$UltimatePartnerName", entry.UltimatePartnerName ?? "");
        cmd.Parameters.AddWithValue("$IsStorno", entry.IsStorno ? 1 : 0);
        cmd.Parameters.AddWithValue("$RawBankData", entry.RawBankData ?? "");
        cmd.Parameters.AddWithValue("$Department", string.IsNullOrWhiteSpace(entry.Department) ? "" : entry.Department);
        cmd.Parameters.AddWithValue("$InvoiceNumber", entry.InvoiceNumber ?? "");
        cmd.Parameters.AddWithValue("$InvoiceDate", entry.InvoiceDate?.ToString("yyyy-MM-dd") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$DocumentType", entry.DocumentType ?? "");
        cmd.Parameters.AddWithValue("$CustomerNumber", entry.CustomerNumber ?? "");
        cmd.Parameters.AddWithValue("$ReportNumber", entry.ReportNumber);

        cmd.ExecuteNonQuery();

        RebuildSearchIndexForTransaction(conn, tx, entry.Id);
        AppendAuditEntry(conn, tx, actor, "TRANSACTION_SAVED", "Transaction", entry.Id, entry);
        tx.Commit();
    }


    private void ShiftNumberSeries(SqliteConnection conn, SqliteTransaction tx, TransactionEntry entry, int oldNumber, int newNumber)
    {
        string sql = newNumber < oldNumber
            ? "UPDATE Transactions SET ReportNumber = ReportNumber + 1 WHERE BankAccountId = $a AND substr(BookingDate, 1, 4) = $y AND ReportNumber >= $n AND ReportNumber < $old AND Id <> $id;"
            : "UPDATE Transactions SET ReportNumber = ReportNumber - 1 WHERE BankAccountId = $a AND substr(BookingDate, 1, 4) = $y AND ReportNumber > $old AND ReportNumber <= $n AND Id <> $id;";
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$a", entry.BankAccountId);
        cmd.Parameters.AddWithValue("$y", entry.BookingDate.ToString("yyyy"));
        cmd.Parameters.AddWithValue("$n", newNumber);
        cmd.Parameters.AddWithValue("$old", oldNumber);
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.ExecuteNonQuery();
    }

    public void EnrichExistingTransactionByHash(string externalHash, TransactionEntry enriched)
    {
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Transactions
            SET PartnerIban = CASE WHEN PartnerIban = '' THEN $Iban ELSE PartnerIban END,
                PartnerBic = CASE WHEN PartnerBic = '' THEN $Bic ELSE PartnerBic END,
                BookingText = CASE WHEN BookingText = '' THEN $BookingText ELSE BookingText END,
                EndToEndId = CASE WHEN EndToEndId = '' THEN $EndToEndId ELSE EndToEndId END,
                MandateId = CASE WHEN MandateId = '' THEN $MandateId ELSE MandateId END,
                CustomerRef = CASE WHEN CustomerRef = '' THEN $CustomerRef ELSE CustomerRef END,
                UltimatePartnerName = CASE WHEN UltimatePartnerName = '' THEN $UltimatePartnerName ELSE UltimatePartnerName END,
                RawBankData = CASE WHEN RawBankData = '' THEN $RawBankData ELSE RawBankData END,
                BookingDate = $BookingDate,
                Department = CASE WHEN Department = '' OR Department = '' THEN $Department ELSE Department END
            WHERE ExternalTransactionHash = $Hash;
            """;
        cmd.Parameters.AddWithValue("$Iban", enriched.PartnerIban ?? "");
        cmd.Parameters.AddWithValue("$Bic", enriched.PartnerBic ?? "");
        cmd.Parameters.AddWithValue("$BookingText", enriched.BookingText ?? "");
        cmd.Parameters.AddWithValue("$EndToEndId", enriched.EndToEndId ?? "");
        cmd.Parameters.AddWithValue("$MandateId", enriched.MandateId ?? "");
        cmd.Parameters.AddWithValue("$CustomerRef", enriched.CustomerRef ?? "");
        cmd.Parameters.AddWithValue("$UltimatePartnerName", enriched.UltimatePartnerName ?? "");
        cmd.Parameters.AddWithValue("$RawBankData", enriched.RawBankData ?? "");
        cmd.Parameters.AddWithValue("$BookingDate", enriched.BookingDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$Department", string.IsNullOrWhiteSpace(enriched.Department) ? "" : enriched.Department);
        cmd.Parameters.AddWithValue("$Hash", externalHash);
        cmd.ExecuteNonQuery();
    }

    public void LockTransactionGoBD(string transactionId, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        string nowIso = DateTime.UtcNow.ToString("O");
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE Transactions
            SET Status = 1, LockedAt = $LockedAt, LockedBy = $LockedBy, UpdatedAt = $LockedAt
            WHERE Id = $Id AND Status = 0;
            """;
        cmd.Parameters.AddWithValue("$LockedAt", nowIso);
        cmd.Parameters.AddWithValue("$LockedBy", actor);
        cmd.Parameters.AddWithValue("$Id", transactionId);

        if (cmd.ExecuteNonQuery() == 0)
            // Hier wird bei einem Test angehalten... muss so!!
            throw new InvalidOperationException("Buchung nicht gefunden oder bereits festgeschrieben.");

        AppendAuditEntry(conn, tx, actor, "TRANSACTION_LOCKED_GOBD", "Transaction", transactionId, new { LockedAt = nowIso, LockedBy = actor });
        tx.Commit();
    }
}
