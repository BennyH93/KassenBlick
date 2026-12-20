using System;
using System.IO;
using System.Linq;
using KassenBlick.Core.Services;
using KassenBlick.Core.Database;
using KassenBlick.Core.Documents;
using KassenBlick.Core.Models;
using Xunit;

namespace KassenBlick.Tests;

public class KassenBlickCoreTests
{
    [Fact]
    public void Test1_BelegParser_ErkenntBetragDatumRechnungsNrUndKundenNr()
    {
        string sampleReceipt = """
            Execute IT Service GmbH
            Musterstraße 12, 74189 Weinsberg
            
            Empfänger: DRK-Ortsverein Löwenstein
            Rechnungs-Nr.: RE-2026-8841
            Kunden-Nr.: KD-90125
            Datum: 06.03.2026
            
            Gesamtbetrag brutto: 300,00 €
            """;

        var result = DocumentTextExtractor.AnalyzeText(
            sampleReceipt,
            ".pdf",
            ownVereinName: "DRK-Ortsverein Löwenstein",
            ownOrgAliases: "DRK Löwenstein");

        Assert.Equal("Execute IT Service GmbH", result.SuggestedSenderOrApprover);
        Assert.Equal(300.00m, result.DetectedAmount);
        Assert.Equal("RE-2026-8841", result.DetectedInvoiceNumber);
        Assert.Equal(new DateTime(2026, 3, 6), result.DetectedDate);
        Assert.Equal("KD-90125", DocumentTextExtractor.DetectCustomerNumber(sampleReceipt));
    }

    [Fact]
    public void Test2_Datenbank_SpeichertUndFindetKundennummerInVolltextsuche()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"kassenblick_test_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new KasseDbContext(tempDb, "TestPasswort123!");
            db.InitializeSchema();
            var repo = new KasseRepository(db);

            // 1. Test-Konto anlegen
            var account = new BankAccount { Id = "acc-1", DisplayName = "Girokonto Test" };
            repo.UpsertBankAccount(account, "Tester");

            // 2. Buchung mit Kundennummer speichern
            var entry = new TransactionEntry
            {
                Id = "tx-1",
                BankAccountId = "acc-1",
                ExternalTransactionHash = "hash-001",
                BookingDate = new DateTime(2026, 12, 15),
                ValueDate = new DateTime(2026, 12, 15),
                Amount = -89.50m,
                PartnerName = "Musterlieferant GmbH",
                Purpose = "Monatliche Wartung",
                CustomerNumber = "KD-774411",
                InvoiceNumber = "RE-2026-500"
            };
            repo.SaveTransaction(entry, "Tester");

            // 3. Über globale Suche gezielt nach der Kundennummer suchen
            var hits = repo.SearchTransactions("acc-1", "KD-774411");

            Assert.Single(hits);
            Assert.Equal("KD-774411", hits[0].CustomerNumber);
            Assert.Equal("RE-2026-500", hits[0].InvoiceNumber);
        }
        finally
        {
            KasseDbContext.ReleaseFileHandles();
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    [Fact]
    public void Test3_GoBD_FestschreibenSperrtDoppeltesSperrenUndSchreibtPruefprotokoll()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"kassenblick_gobd_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new KasseDbContext(tempDb, "TestPasswort123!");
            db.InitializeSchema();
            var repo = new KasseRepository(db);

            repo.UpsertBankAccount(new BankAccount { Id = "acc-1", DisplayName = "Girokonto" }, "Tester");
            var entry = new TransactionEntry
            {
                Id = "tx-gobd",
                BankAccountId = "acc-1",
                ExternalTransactionHash = "hash-gobd",
                Amount = -50.00m,
                PartnerName = "Test-Empfänger"
            };
            repo.SaveTransaction(entry, "Tester");

            // Erstes Festschreiben muss klappen
            repo.LockTransactionGoBD("tx-gobd", "Kassier");
            var loaded = repo.GetTransactionById("tx-gobd");
            Assert.NotNull(loaded);
            Assert.Equal(BookingStatus.Locked, loaded!.Status);
            Assert.Equal("Kassier", loaded.LockedBy);

            // Zweites Festschreiben derselben Buchung muss blockiert werden
            Assert.Throws<InvalidOperationException>(() => repo.LockTransactionGoBD("tx-gobd", "Kassier"));

            // Prüfprotokoll muss den Vorgang festgehalten haben
            var logs = repo.GetAllAuditLogs();
            Assert.Contains(logs, l => l.Action == "TRANSACTION_LOCKED_GOBD" && l.EntityId == "tx-gobd");
        }
        finally
        {
            KasseDbContext.ReleaseFileHandles();
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }
    [Fact]
    public void Test4_SmartMatchingUndBelegZuordnung_FindetPassendeBuchungUndVerknuepftBeleg()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"kassenblick_match_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new KasseDbContext(tempDb, "TestPasswort123!");
            db.InitializeSchema();
            var repo = new KasseRepository(db);

            repo.UpsertBankAccount(new BankAccount { Id = "acc-1", DisplayName = "Vereinskonto" }, "Tester");

            // 1. Zwei Buchungen anlegen: eine falsche (anderer Betrag) und eine passende (mit abweichender Rechtsform)
            repo.SaveTransaction(new TransactionEntry
            {
                Id = "tx-wrong",
                BankAccountId = "acc-1",
                ExternalTransactionHash = "h-wrong",
                BookingDate = new DateTime(2026, 12, 10),
                ValueDate = new DateTime(2026, 12, 10),
                Amount = -49.90m,
                PartnerName = "Bürobedarf Müller OHG",
                Purpose = "Druckerpapier"
            }, "Tester");

            repo.SaveTransaction(new TransactionEntry
            {
                Id = "tx-match",
                BankAccountId = "acc-1",
                ExternalTransactionHash = "h-match",
                BookingDate = new DateTime(2026, 12, 14),
                ValueDate = new DateTime(2026, 12, 14),
                Amount = -245.80m,
                PartnerName = "Sanitätshaus Weber GmbH & Co. KG",
                Purpose = "Erste-Hilfe-Material RE-2026-912"
            }, "Tester");

            // 2. Smart-Matching mit Beleg-Metadaten (nur "Sanitätshaus Weber", 2 Tage vor Buchung) testen
            var matcher = new ReceiptMatcherService(repo);
            var ranked = matcher.RankTransactionsForMetadata(
                245.80m,
                true,
                new DateTime(2026, 12, 12),
                "Sanitätshaus Weber",
                "RE-2026-912",
                "acc-1");


            Assert.NotEmpty(ranked);
            Assert.Equal("tx-match", ranked[0].Transaction.Id);
            Assert.True(ranked[0].ConfidenceScore >= 60);

            // 3. Beleg anlegen, zuordnen und wieder lösen -> muss als "Offener Beleg" erhalten bleiben
            var att = new ReceiptAttachment
            {
                Id = "att-1",
                TransactionId = "tx-match",
                RelativeFilePath = "Belege/2026/2026-12-12_Weber_245-80EUR.pdf",
                OriginalFileName = "Rechnung_Weber.pdf",
                PartnerName = "Sanitätshaus Weber",
                CustomerNumber = "KD-5501",
                Amount = 245.80m
            };
            repo.AddAttachment(att, "Tester");
            Assert.Single(repo.GetAttachmentsForTransaction("tx-match"));

            repo.UnassignAttachmentFromTransaction("att-1", "tx-match", "2026-12-12_Weber_245-80EUR.pdf", "Tester");
            Assert.Empty(repo.GetAttachmentsForTransaction("tx-match"));
            Assert.Single(repo.GetUnassignedAttachments());
            Assert.Equal("KD-5501", repo.GetUnassignedAttachments()[0].CustomerNumber);
        }
        finally
        {
            KasseDbContext.ReleaseFileHandles();
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

}
