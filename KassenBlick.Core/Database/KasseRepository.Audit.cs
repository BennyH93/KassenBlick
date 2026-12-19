using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using Microsoft.Data.Sqlite;

namespace KassenBlick.Core.Database;

public partial class KasseRepository
{
    public List<AuditLogEntry> GetAllAuditLogs()
    {
        var list = new List<AuditLogEntry>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SequenceNumber, TimestampUtc, Actor, Action, EntityType, EntityId,
                   COALESCE(NULLIF(DetailsJson, ''), PayloadJson, '') AS Details,
                   PreviousHash, EntryHash
            FROM AuditLog
            ORDER BY SequenceNumber ASC;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new AuditLogEntry
            {
                SequenceNumber = reader.GetInt64(0),
                TimestampUtc = DateTime.Parse(reader.GetString(1), null, DateTimeStyles.RoundtripKind),
                Actor = reader.GetString(2),
                Action = reader.GetString(3),
                EntityType = reader.GetString(4),
                EntityId = reader.GetString(5),
                DetailsJson = reader.GetString(6),
                PreviousHash = reader.GetString(7),
                EntryHash = reader.GetString(8)
            });
        }
        return list;
    }

    private static void AppendAuditEntry(SqliteConnection conn, SqliteTransaction tx, string actor, string action, string entityType, string entityId, object details)
    {
        string prevHash = "GENESIS";
        long nextSeq = 1;

        using (var lastCmd = conn.CreateCommand())
        {
            lastCmd.Transaction = tx;
            lastCmd.CommandText = "SELECT SequenceNumber, EntryHash FROM AuditLog ORDER BY SequenceNumber DESC LIMIT 1;";
            using var reader = lastCmd.ExecuteReader();
            if (reader.Read())
            {
                nextSeq = reader.GetInt64(0) + 1;
                prevHash = reader.GetString(1);
            }
        }

        string detailsStr = details is string s ? s : JsonSerializer.Serialize(details);

        var entry = new AuditLogEntry
        {
            SequenceNumber = nextSeq,
            TimestampUtc = DateTime.UtcNow,
            Actor = actor,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            DetailsJson = detailsStr,
            PreviousHash = prevHash
        };
        entry.EntryHash = AuditChainService.ComputeEntryHash(entry);

        using var insertCmd = conn.CreateCommand();
        insertCmd.Transaction = tx;
        insertCmd.CommandText = """
            INSERT INTO AuditLog (SequenceNumber, TimestampUtc, Actor, Action, EntityType, EntityId, DetailsJson, PayloadJson, PreviousHash, EntryHash)
            VALUES ($Seq, $Ts, $Actor, $Action, $EntityType, $EntityId, $Details, $Details, $PrevHash, $EntryHash);
            """;
        insertCmd.Parameters.AddWithValue("$Seq", entry.SequenceNumber);
        insertCmd.Parameters.AddWithValue("$Ts", entry.TimestampUtc.ToString("O"));
        insertCmd.Parameters.AddWithValue("$Actor", entry.Actor);
        insertCmd.Parameters.AddWithValue("$Action", entry.Action);
        insertCmd.Parameters.AddWithValue("$EntityType", entry.EntityType);
        insertCmd.Parameters.AddWithValue("$EntityId", entry.EntityId);
        insertCmd.Parameters.AddWithValue("$Details", entry.DetailsJson);
        insertCmd.Parameters.AddWithValue("$PrevHash", entry.PreviousHash);
        insertCmd.Parameters.AddWithValue("$EntryHash", entry.EntryHash);
        insertCmd.ExecuteNonQuery();
    }

    private static void RebuildSearchIndexForTransaction(SqliteConnection conn, SqliteTransaction tx, string transactionId)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM SearchIndex WHERE TransactionId = $Id;";
            del.Parameters.AddWithValue("$Id", transactionId);
            del.ExecuteNonQuery();
        }

        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO SearchIndex (TransactionId, PartnerName, Purpose, CategoryName, ApprovedBy, InternalNotes, ReceiptText)
            SELECT
                t.Id,
                t.PartnerName,
                t.Purpose,
                t.CategoryName,
                t.ApprovedBy,
                t.InternalNotes,
                TRIM(
                    COALESCE(t.InvoiceNumber, '') || ' ' ||
                    COALESCE(t.CustomerNumber, '') || ' ' ||
                    COALESCE((SELECT group_concat(COALESCE(InvoiceNumber, '') || ' ' || COALESCE(CustomerNumber, '') || ' ' || COALESCE(ExtractedFullText, ''), ' ') FROM ReceiptAttachments WHERE TransactionId = t.Id AND Status = 0), '')
                )
            FROM Transactions t
            WHERE t.Id = $Id;
            """;
        ins.Parameters.AddWithValue("$Id", transactionId);
        ins.ExecuteNonQuery();
    }

}
