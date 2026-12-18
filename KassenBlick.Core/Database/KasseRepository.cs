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
    private readonly KasseDbContext _db;

    public KasseRepository(KasseDbContext db)
    {
        _db = db;
    }

    public void UpsertBankAccount(BankAccount account, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO BankAccounts (Id, DisplayName, Type, Iban, Bic, Blz, BankName, FinTsUrl, FinTsUserId, CurrentBalance, LastSyncedAt, IsActive, SortOrder, OfficialBankLabel)
            VALUES ($Id, $DisplayName, $Type, $Iban, $Bic, $Blz, $BankName, $FinTsUrl, $FinTsUserId, $CurrentBalance, $LastSyncedAt, $IsActive, $SortOrder, $OfficialBankLabel )
            ON CONFLICT(Id) DO UPDATE SET
                DisplayName = excluded.DisplayName,
                Type = excluded.Type,
                Iban = excluded.Iban,
                Bic = excluded.Bic,
                Blz = excluded.Blz,
                BankName = excluded.BankName,
                FinTsUrl = excluded.FinTsUrl,
                FinTsUserId = excluded.FinTsUserId,
                CurrentBalance = excluded.CurrentBalance,
                LastSyncedAt = excluded.LastSyncedAt,
                IsActive = excluded.IsActive,
                SortOrder = excluded.SortOrder,
                OfficialBankLabel = excluded.OfficialBankLabel
            """;

        cmd.Parameters.AddWithValue("$Id", account.Id);
        cmd.Parameters.AddWithValue("$DisplayName", account.DisplayName);
        cmd.Parameters.AddWithValue("$Type", (int)account.Type);
        cmd.Parameters.AddWithValue("$Iban", account.Iban);
        cmd.Parameters.AddWithValue("$Bic", account.Bic);
        cmd.Parameters.AddWithValue("$Blz", account.Blz);
        cmd.Parameters.AddWithValue("$BankName", account.BankName);
        cmd.Parameters.AddWithValue("$FinTsUrl", account.FinTsUrl);
        cmd.Parameters.AddWithValue("$FinTsUserId", account.FinTsUserId);
        cmd.Parameters.AddWithValue("$CurrentBalance", (double)account.CurrentBalance);
        cmd.Parameters.AddWithValue("$LastSyncedAt", account.LastSyncedAt?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$IsActive", account.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("$SortOrder", account.SortOrder);
        cmd.Parameters.AddWithValue("$OfficialBankLabel", account.OfficialBankLabel);
        cmd.ExecuteNonQuery();

        AppendAuditEntry(conn, tx, actor, "ACCOUNT_UPSERT", "BankAccount", account.Id, account);
        tx.Commit();
    }

    public List<BankAccount> GetAllBankAccounts()
    {
        var list = new List<BankAccount>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM BankAccounts WHERE IsActive = 1 ORDER BY SortOrder ASC, DisplayName ASC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new BankAccount
            {
                Id = reader.GetString(0),
                DisplayName = reader.GetString(1),
                Type = (AccountType)reader.GetInt32(2),
                Iban = reader.GetString(3),
                Bic = reader.GetString(4),
                Blz = reader.GetString(5),
                BankName = reader.GetString(6),
                FinTsUrl = reader.GetString(7),
                FinTsUserId = reader.GetString(8),
                CurrentBalance = Convert.ToDecimal(reader.GetDouble(9)),
                LastSyncedAt = reader.IsDBNull(10) ? null : DateTime.Parse(reader.GetString(10), null, DateTimeStyles.RoundtripKind),
                IsActive = reader.GetInt32(11) == 1,
                SortOrder = reader["SortOrder"] != DBNull.Value ? Convert.ToInt32(reader["SortOrder"]) : 0,
                OfficialBankLabel = string.IsNullOrWhiteSpace(reader["OfficialBankLabel"]?.ToString())
                    ? $"{reader["BankName"]} – {reader["Iban"]}"
                    : reader["OfficialBankLabel"]!.ToString()!,
            });
        }
        return list;
    }

    public List<string> GetHistoryForTransaction(string transactionId)
    {
        var list = new List<string>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT TimestampUtc, Actor, Action, PayloadJson
            FROM AuditLog
            WHERE EntityId = @id
            ORDER BY SequenceNumber DESC
            """;
        cmd.Parameters.AddWithValue("@id", transactionId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string utcRaw = reader["TimestampUtc"]?.ToString() ?? "";
            string timeText = DateTime.TryParse(utcRaw, out var dt)
                ? dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                : utcRaw;

            string actor = reader["Actor"]?.ToString() ?? "Unbekannt";
            string action = reader["Action"]?.ToString() ?? "";
            string payload = reader["PayloadJson"]?.ToString() ?? "";

            list.Add($"{timeText}  •  {actor}  •  {action}: {payload}");
        }
        return list;
    }

    public void AppendAuditEntry(string actor, string action, string entityType, string entityId, string payloadText)
    {
        using var conn = _db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();
        AppendAuditEntry(conn, tx, actor, action, entityType, entityId, payloadText);
        tx.Commit();
    }

    public void MarkAttachmentReplaced(string attachmentId, string transactionId, string? replacementAttachmentId, string reason, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ReceiptAttachments
            SET Status = 1,
                ReplacedByAttachmentId = @repId,
                ReplacementReason = @reason
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@repId", replacementAttachmentId ?? "");
        cmd.Parameters.AddWithValue("@reason", reason);
        cmd.Parameters.AddWithValue("@id", attachmentId);
        cmd.ExecuteNonQuery();

        AppendAuditEntry(actor, "Beleg ungültig/ersetzt", "Transaction", transactionId, $"Beleg-ID {attachmentId} deaktiviert – Grund: '{reason}'");
    }

    public List<BankAccount> GetAllBankAccountsIncludingInactive()
    {
        var list = new List<BankAccount>();
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM BankAccounts ORDER BY SortOrder ASC, DisplayName ASC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new BankAccount
            {
                Id = reader.GetString(0),
                DisplayName = reader.GetString(1),
                Type = (AccountType)reader.GetInt32(2),
                Iban = reader.GetString(3),
                Bic = reader.GetString(4),
                Blz = reader.GetString(5),
                BankName = reader.GetString(6),
                FinTsUrl = reader.GetString(7),
                FinTsUserId = reader.GetString(8),
                CurrentBalance = Convert.ToDecimal(reader.GetDouble(9)),
                LastSyncedAt = reader.IsDBNull(10) ? null : DateTime.Parse(reader.GetString(10), null, DateTimeStyles.RoundtripKind),
                IsActive = reader.GetInt32(11) == 1,
                SortOrder = reader["SortOrder"] != DBNull.Value ? Convert.ToInt32(reader["SortOrder"]) : 0,
                OfficialBankLabel = reader["OfficialBankLabel"]?.ToString() ?? ""
            });
        }
        return list;
    }

    public bool TryDeleteBankAccount(string accountId, string actor)
    {
        using var conn = _db.CreateOpenConnection();
        using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT COUNT(1) FROM Transactions WHERE BankAccountId = $id;";
            checkCmd.Parameters.AddWithValue("$id", accountId);
            if (Convert.ToInt64(checkCmd.ExecuteScalar()) > 0) return false;
        }

        using var delCmd = conn.CreateCommand();
        delCmd.CommandText = "DELETE FROM BankAccounts WHERE Id = $id;";
        delCmd.Parameters.AddWithValue("$id", accountId);
        delCmd.ExecuteNonQuery();
        AppendAuditEntry(actor, "ACCOUNT_DELETE", "BankAccount", accountId, "Leeres Konto gelöscht");
        return true;
    }
    public void SaveSharedOrgSettings(AppConfig cfg, string actor)
    {
        var shared = new
        {
            cfg.VereinName,
            cfg.OwnOrganizationAliases,
            cfg.DbRelativeFolder,
            cfg.InboxRelativeFolder,
            cfg.ExpensePathTemplate,
            cfg.IncomePathTemplate,
            cfg.HtmlReportRelativeFolder,
            cfg.ReceiptFileNameTemplate,
            cfg.DocumentTypes,
            cfg.Departments,
            cfg.DepartmentItems,
            cfg.Categories,
            cfg.RecurringRules
        };
        string json = System.Text.Json.JsonSerializer.Serialize(shared);

        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, JsonValue, UpdatedAtUtc)
            VALUES ('OrgSettings', @json, @now)
            ON CONFLICT(Key) DO UPDATE SET JsonValue = excluded.JsonValue, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("@json", json);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
        AppendAuditEntry(actor, "SETTINGS_UPDATE", "AppSettings", "OrgSettings", "Vereins- & Ordner-Einstellungen aktualisiert");
    }

    public bool LoadSharedOrgSettingsInto(AppConfig cfg)
    {
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT JsonValue FROM AppSettings WHERE Key = 'OrgSettings' LIMIT 1;";
        var raw = cmd.ExecuteScalar()?.ToString();
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(raw);
        if (loaded == null) return false;

        if (!string.IsNullOrWhiteSpace(loaded.VereinName)) cfg.VereinName = loaded.VereinName;
        cfg.OwnOrganizationAliases = loaded.OwnOrganizationAliases ?? "";
        cfg.DbRelativeFolder = loaded.DbRelativeFolder ?? "";
        cfg.InboxRelativeFolder = loaded.InboxRelativeFolder ?? "";
        cfg.HtmlReportRelativeFolder = loaded.HtmlReportRelativeFolder ?? "";
        if (!string.IsNullOrWhiteSpace(loaded.ExpensePathTemplate)) cfg.ExpensePathTemplate = loaded.ExpensePathTemplate;
        if (!string.IsNullOrWhiteSpace(loaded.IncomePathTemplate)) cfg.IncomePathTemplate = loaded.IncomePathTemplate;
        if (!string.IsNullOrWhiteSpace(loaded.ReceiptFileNameTemplate)) cfg.ReceiptFileNameTemplate = loaded.ReceiptFileNameTemplate;
        if (loaded.DocumentTypes?.Count > 0) cfg.DocumentTypes = loaded.DocumentTypes;
        if (loaded.Departments?.Count > 0) cfg.Departments = loaded.Departments;
        if (loaded.DepartmentItems?.Count > 0) cfg.DepartmentItems = loaded.DepartmentItems;
        if (loaded.Categories?.Count > 0) cfg.Categories = loaded.Categories;
        if (loaded.RecurringRules != null) cfg.RecurringRules = loaded.RecurringRules;
        return true;
    }


    public string GetNextSequentialReceiptNumber()
    {
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ReceiptAttachments;";
        long count = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);

        // Prüfen, falls durch Import/Lücken bereits höhere B-Nummern im Dateipfad existieren
        using var maxCmd = conn.CreateCommand();
        maxCmd.CommandText = "SELECT RelativeFilePath FROM ReceiptAttachments;";
        using var reader = maxCmd.ExecuteReader();
        long maxNumber = count;
        while (reader.Read())
        {
            string path = reader.IsDBNull(0) ? "" : reader.GetString(0);
            var m = System.Text.RegularExpressions.Regex.Match(path, @"\bB(\d{4,})\b");
            if (m.Success && long.TryParse(m.Groups[1].Value, out long num) && num > maxNumber)
                maxNumber = num;
        }

        return $"B{(maxNumber + 1):D4}";
    }

    public ReceiptAttachment? FindAttachmentBySha256(string sha256Hash)
    {
        if (string.IsNullOrWhiteSpace(sha256Hash)) return null;

        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, TransactionId, RelativeFilePath, OriginalFileName, DocumentType,
                   FileSha256Hash, FileSizeBytes, ExtractedFullText, Status,
                   ReplacedByAttachmentId, ReplacementReason, UploadedAt, UploadedBy
            FROM ReceiptAttachments
            WHERE FileSha256Hash = @hash AND Status = 0
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@hash", sha256Hash);

        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new ReceiptAttachment
        {
            Id = r.IsDBNull(0) ? "" : r.GetString(0),
            TransactionId = r.IsDBNull(1) ? "" : r.GetString(1),
            RelativeFilePath = r.IsDBNull(2) ? "" : r.GetString(2),
            OriginalFileName = r.IsDBNull(3) ? "" : r.GetString(3),
            DocumentType = r.IsDBNull(4) ? "" : r.GetString(4),
            FileSha256Hash = r.IsDBNull(5) ? "" : r.GetString(5),
            FileSizeBytes = r.IsDBNull(6) ? 0L : r.GetInt64(6),
            ExtractedFullText = r.IsDBNull(7) ? "" : r.GetString(7),
            Status = r.IsDBNull(8) ? AttachmentStatus.Active : (AttachmentStatus)r.GetInt32(8),
            ReplacedByAttachmentId = r.IsDBNull(9) ? "" : r.GetString(9),
            ReplacementReason = r.IsDBNull(10) ? "" : r.GetString(10),
            UploadedAt = r.IsDBNull(11) ? DateTime.UtcNow : DateTime.Parse(r.GetString(11)),
            UploadedBy = r.IsDBNull(12) ? "" : r.GetString(12)
        };
    }
    public ReceiptAttachment? FindAttachmentById(string attachmentId)
    {
        if (string.IsNullOrWhiteSpace(attachmentId)) return null;
        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ReceiptAttachments WHERE Id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", attachmentId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new ReceiptAttachment
        {
            Id = r["Id"]?.ToString() ?? "",
            TransactionId = r["TransactionId"]?.ToString() ?? "",
            RelativeFilePath = r["RelativeFilePath"]?.ToString() ?? "",
            OriginalFileName = r["OriginalFileName"]?.ToString() ?? "",
            DocumentType = r["DocumentType"]?.ToString() ?? "",
            FileSha256Hash = r["FileSha256Hash"]?.ToString() ?? "",
            FileSizeBytes = r["FileSizeBytes"] != DBNull.Value ? Convert.ToInt64(r["FileSizeBytes"]) : 0L,
            ExtractedFullText = r["ExtractedFullText"]?.ToString() ?? "",
            Status = r["Status"] != DBNull.Value ? (AttachmentStatus)Convert.ToInt32(r["Status"]) : AttachmentStatus.Active,
            UploadedBy = r["UploadedBy"]?.ToString() ?? ""
        };
    }

    /// <summary>Sucht den zuletzt archivierten Beleg anhand seines gespeicherten Dateinamens.</summary>
    public ReceiptAttachment? FindLatestAttachmentByStoredFileName(string storedFileName)
    {
        if (string.IsNullOrWhiteSpace(storedFileName)) return null;

        using var conn = _db.CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id FROM ReceiptAttachments WHERE RelativeFilePath LIKE @pattern ORDER BY UploadedAt DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("@pattern", $"%{storedFileName}");

        var id = cmd.ExecuteScalar()?.ToString();
        return string.IsNullOrWhiteSpace(id) ? null : FindAttachmentById(id);
    }
}

