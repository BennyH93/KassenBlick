using System;
using System.IO;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace KassenBlick.Core.Database;

public class KasseDbContext : IDisposable
{
    private string _connectionString;
    private static bool _batteriesInitialized;

    public string DatabasePath { get; }

    public KasseDbContext(string databasePath, string masterPassword)
    {
        if (!_batteriesInitialized)
        {
            Batteries_V2.Init();
            _batteriesInitialized = true;
        }

        DatabasePath = databasePath;
        string? dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Password = masterPassword,
            Pooling = true
        };
        _connectionString = builder.ToString();
    }

    public SqliteConnection CreateOpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public static void ReleaseFileHandles() => SqliteConnection.ClearAllPools();

    public void InitializeSchema()
    {
        ExecuteNonQuery("""
            CREATE TABLE IF NOT EXISTS BankAccounts (
                Id TEXT PRIMARY KEY,
                DisplayName TEXT NOT NULL,
                Type INTEGER NOT NULL,
                Iban TEXT NOT NULL DEFAULT '',
                Bic TEXT NOT NULL DEFAULT '',
                Blz TEXT NOT NULL DEFAULT '',
                BankName TEXT NOT NULL DEFAULT '',
                FinTsUrl TEXT NOT NULL DEFAULT '',
                FinTsUserId TEXT NOT NULL DEFAULT '',
                CurrentBalance REAL NOT NULL DEFAULT 0,
                LastSyncedAt TEXT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                OfficialBankLabel TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS Transactions (
                Id TEXT PRIMARY KEY,
                BankAccountId TEXT NOT NULL,
                ExternalTransactionHash TEXT NOT NULL UNIQUE,
                BookingDate TEXT NOT NULL,
                ValueDate TEXT NOT NULL,
                Amount REAL NOT NULL,
                PartnerName TEXT NOT NULL DEFAULT '',
                PartnerIban TEXT NOT NULL DEFAULT '',
                PartnerBic TEXT NOT NULL DEFAULT '',
                BookingText TEXT NOT NULL DEFAULT '',
                EndToEndId TEXT NOT NULL DEFAULT '',
                MandateId TEXT NOT NULL DEFAULT '',
                CustomerRef TEXT NOT NULL DEFAULT '',
                UltimatePartnerName TEXT NOT NULL DEFAULT '',
                IsStorno INTEGER NOT NULL DEFAULT 0,
                Purpose TEXT NOT NULL DEFAULT '',
                CategoryId TEXT NOT NULL DEFAULT '',
                Sphere TEXT NOT NULL DEFAULT 'Ideeller Bereich',
                CategoryName TEXT NOT NULL DEFAULT '',
                ApprovedBy TEXT NOT NULL DEFAULT '',
                InternalNotes TEXT NOT NULL DEFAULT '',
                IsEigenbeleg INTEGER NOT NULL DEFAULT 0,
                Status INTEGER NOT NULL DEFAULT 0,
                LockedAt TEXT NULL,
                LockedBy TEXT NOT NULL DEFAULT '',
                StornoOfTransactionId TEXT NOT NULL DEFAULT '',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                FOREIGN KEY(BankAccountId) REFERENCES BankAccounts(Id)
            );

                        CREATE TABLE IF NOT EXISTS ReceiptAttachments (
                Id TEXT PRIMARY KEY,
                TransactionId TEXT NULL,
                RelativeFilePath TEXT NOT NULL,
                OriginalFileName TEXT NOT NULL,
                DocumentType TEXT NOT NULL DEFAULT 'Rechnung',
                FileSha256Hash TEXT NOT NULL,
                FileSizeBytes INTEGER NOT NULL,
                ExtractedFullText TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0,
                ReplacedByAttachmentId TEXT NOT NULL DEFAULT '',
                ReplacementReason TEXT NOT NULL DEFAULT '',
                UploadedAt TEXT NOT NULL,
                UploadedBy TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AuditLog (
                SequenceNumber INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                Actor TEXT NOT NULL,
                Action TEXT NOT NULL,
                EntityType TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                DetailsJson TEXT NOT NULL DEFAULT '',
                PayloadJson TEXT NOT NULL DEFAULT '',
                PreviousHash TEXT NOT NULL,
                EntryHash TEXT NOT NULL
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS SearchIndex USING fts5(
                TransactionId UNINDEXED,
                PartnerName,
                Purpose,
                CategoryName,
                ApprovedBy,
                InternalNotes,
                ReceiptText
            );
            CREATE TABLE IF NOT EXISTS ReceiptAttachments (
                Id TEXT PRIMARY KEY,
                TransactionId TEXT NULL,
                RelativeFilePath TEXT NOT NULL,
                OriginalFileName TEXT NOT NULL,
                DocumentType TEXT NOT NULL DEFAULT 'Rechnung',
                FileSha256Hash TEXT NOT NULL,
                FileSizeBytes INTEGER NOT NULL,
                ExtractedFullText TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0,
                ReplacedByAttachmentId TEXT NOT NULL DEFAULT '',
                ReplacementReason TEXT NOT NULL DEFAULT '',
                UploadedAt TEXT NOT NULL,
                UploadedBy TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AuditLog (
                SequenceNumber INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                Actor TEXT NOT NULL,
                Action TEXT NOT NULL,
                EntityType TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                DetailsJson TEXT NOT NULL DEFAULT '',
                PayloadJson TEXT NOT NULL DEFAULT '',
                PreviousHash TEXT NOT NULL,
                EntryHash TEXT NOT NULL
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS SearchIndex USING fts5(
                TransactionId UNINDEXED,
                PartnerName,
                Purpose,
                CategoryName,
                ApprovedBy,
                InternalNotes,
                ReceiptText
            );

            CREATE TABLE IF NOT EXISTS ReceiptAttachments (
                Id TEXT PRIMARY KEY,
                TransactionId TEXT NOT NULL,
                RelativeFilePath TEXT NOT NULL,
                OriginalFileName TEXT NOT NULL,
                DocumentType TEXT NOT NULL DEFAULT 'Rechnung',
                FileSha256Hash TEXT NOT NULL,
                FileSizeBytes INTEGER NOT NULL,
                ExtractedFullText TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0,
                ReplacedByAttachmentId TEXT NOT NULL DEFAULT '',
                ReplacementReason TEXT NOT NULL DEFAULT '',
                UploadedAt TEXT NOT NULL,
                UploadedBy TEXT NOT NULL,
                FOREIGN KEY(TransactionId) REFERENCES Transactions(Id)
            );

            CREATE TABLE IF NOT EXISTS AuditLog (
                SequenceNumber INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                Actor TEXT NOT NULL,
                Action TEXT NOT NULL,
                EntityType TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                DetailsJson TEXT NOT NULL DEFAULT '',
                PayloadJson TEXT NOT NULL DEFAULT '',
                PreviousHash TEXT NOT NULL,
                EntryHash TEXT NOT NULL
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS SearchIndex USING fts5(
                TransactionId UNINDEXED,
                PartnerName,
                Purpose,
                CategoryName,
                ApprovedBy,
                InternalNotes,
                ReceiptText
            );

            CREATE TABLE IF NOT EXISTS AppSettings (
                Key TEXT PRIMARY KEY,
                JsonValue TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );


            """);

        // Sichere Nachrüstung für bestehende Datenbanken
        string[] migrations =
        {
            "ALTER TABLE BankAccounts ADD COLUMN SortOrder INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE BankAccounts ADD COLUMN OfficialBankLabel TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE AuditLog ADD COLUMN PayloadJson TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN InternalNotes TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN PartnerBic TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN BookingText TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN EndToEndId TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN MandateId TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN CustomerRef TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN UltimatePartnerName TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN IsStorno INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE Transactions ADD COLUMN RawBankData TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN Department TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN InvoiceNumber TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE Transactions ADD COLUMN InvoiceDate TEXT;",
            "ALTER TABLE Transactions ADD COLUMN DocumentType TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN DocumentDate TEXT;",
            "ALTER TABLE ReceiptAttachments ADD COLUMN PartnerName TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN InvoiceNumber TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN Purpose TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN Notes TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN Department TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN CategoryId TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ReceiptAttachments ADD COLUMN Amount REAL NULL;",
            "ALTER TABLE ReceiptAttachments ADD COLUMN IsExpense INTEGER NOT NULL DEFAULT 1;"
        };


        foreach (string sql in migrations)
        {
            try { ExecuteNonQuery(sql); } catch { }
        }
        // Falls ReceiptAttachments.TransactionId noch NOT NULL ist -> Tabelle einmalig für offene Belege umbauen
        bool txIdIsNotNull = false;
        using (var checkConn = CreateOpenConnection())
        using (var checkCmd = checkConn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA table_info(ReceiptAttachments);";
            using var r = checkCmd.ExecuteReader();
            while (r.Read())
            {
                if (r.GetString(1).Equals("TransactionId", StringComparison.OrdinalIgnoreCase) && r.GetInt32(3) == 1)
                    txIdIsNotNull = true;
            }
        }

        if (txIdIsNotNull)
        {
            ExecuteNonQuery("""
                PRAGMA foreign_keys = OFF;
                BEGIN TRANSACTION;
                ALTER TABLE ReceiptAttachments RENAME TO ReceiptAttachments_Old;
                CREATE TABLE ReceiptAttachments (
                    Id TEXT PRIMARY KEY,
                    TransactionId TEXT NULL,
                    RelativeFilePath TEXT NOT NULL,
                    OriginalFileName TEXT NOT NULL,
                    DocumentType TEXT NOT NULL DEFAULT 'Rechnung',
                    FileSha256Hash TEXT NOT NULL,
                    FileSizeBytes INTEGER NOT NULL,
                    ExtractedFullText TEXT NOT NULL DEFAULT '',
                    Status INTEGER NOT NULL DEFAULT 0,
                    ReplacedByAttachmentId TEXT NOT NULL DEFAULT '',
                    ReplacementReason TEXT NOT NULL DEFAULT '',
                    UploadedAt TEXT NOT NULL,
                    UploadedBy TEXT NOT NULL,
                    DocumentDate TEXT,
                    PartnerName TEXT NOT NULL DEFAULT '',
                    InvoiceNumber TEXT NOT NULL DEFAULT '',
                    Purpose TEXT NOT NULL DEFAULT '',
                    Notes TEXT NOT NULL DEFAULT '',
                    Department TEXT NOT NULL DEFAULT '',
                    CategoryId TEXT NOT NULL DEFAULT '',
                    Amount REAL NULL,
                    IsExpense INTEGER NOT NULL DEFAULT 1
                );
                INSERT INTO ReceiptAttachments SELECT
                    Id, TransactionId, RelativeFilePath, OriginalFileName, DocumentType,
                    FileSha256Hash, FileSizeBytes, ExtractedFullText, Status,
                    ReplacedByAttachmentId, ReplacementReason, UploadedAt, UploadedBy, DocumentDate,
                    PartnerName, InvoiceNumber, Purpose, Notes, Department, CategoryId, Amount, IsExpense
                FROM ReceiptAttachments_Old;
                DROP TABLE ReceiptAttachments_Old;
                COMMIT;
                PRAGMA foreign_keys = ON;
                """);
        }

    }

    public void ExecuteNonQuery(string sql)
    {
        using var conn = CreateOpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
    public void ChangeMasterPassword(string oldPassword, string newPassword)
    {
        var checkBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Password = oldPassword,
            Pooling = false
        };

        using (var conn = new SqliteConnection(checkBuilder.ToString()))
        {
            conn.Open();
            using var verifyCmd = conn.CreateCommand();
            verifyCmd.CommandText = "SELECT count(*) FROM sqlite_master;";
            verifyCmd.ExecuteScalar();

            using var rekeyCmd = conn.CreateCommand();
            rekeyCmd.CommandText = $"PRAGMA rekey = '{newPassword.Replace("'", "''")}';";
            rekeyCmd.ExecuteNonQuery();
        }

        ReleaseFileHandles();

        var updatedBuilder = new SqliteConnectionStringBuilder(_connectionString)
        {
            Password = newPassword
        };
        _connectionString = updatedBuilder.ToString();
    }
    public bool VerifyPassword(string password)
    {
        try
        {
            var b = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Password = password, Pooling = false };
            using var conn = new SqliteConnection(b.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM sqlite_master;";
            cmd.ExecuteScalar();
            return true;
        }
        catch { return false; }
    }

    public void Dispose() => ReleaseFileHandles();
}
