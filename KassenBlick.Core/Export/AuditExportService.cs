using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using KassenBlick.Core.Storage;

namespace KassenBlick.Core.Export;

public class AuditExportService
{
    private readonly KasseRepository _repo;
    private readonly IStorageProvider _storage;

    public AuditExportService(KasseRepository repo, IStorageProvider storage)
    {
        _repo = repo;
        _storage = storage;
    }

    public async Task ExportKassenprueferZipAsync(string targetZipPath, string vereinName, int year, string? accountId = null)
    {
        var transactions = _repo.SearchTransactions(accountId)
            .Where(t => t.BookingDate.Year == year)
            .OrderBy(t => t.BookingDate)
            .ToList();

        var auditLogs = _repo.GetAllAuditLogs();
        var chainCheck = AuditChainService.VerifyChain(auditLogs);

        if (File.Exists(targetZipPath))
            File.Delete(targetZipPath);

        using var zip = ZipFile.Open(targetZipPath, ZipArchiveMode.Create);

        // 1. Kassenbuch-Journal als UTF-8-BOM CSV (direkt in Excel öffnungsfähig)
        var csv = new StringBuilder();
        csv.AppendLine("Datum;Valuta;Betrag_EUR;Partner;Verwendungszweck;Sphaere;Kategorie;Freigegeben_Durch;Status;Belege_Aktiv;Belege_Archiviert_GoBD");

        foreach (var tx in transactions)
        {
            var atts = _repo.GetAttachmentsForTransaction(tx.Id);
            string activeFiles = string.Join(" | ", atts.Where(a => a.Status == AttachmentStatus.Active).Select(a => Path.GetFileName(a.RelativeFilePath)));
            string archivedFiles = string.Join(" | ", atts.Where(a => a.Status == AttachmentStatus.Replaced).Select(a => $"{Path.GetFileName(a.RelativeFilePath)} (Ersetzt: {a.ReplacementReason})"));

            csv.AppendLine(string.Join(";",
                tx.BookingDate.ToString("dd.MM.yyyy"),
                tx.ValueDate.ToString("dd.MM.yyyy"),
                tx.Amount.ToString("0.00"),
                EscapeCsv(tx.PartnerName),
                EscapeCsv(tx.Purpose),
                EscapeCsv(tx.Sphere),
                EscapeCsv(tx.CategoryName),
                EscapeCsv(tx.ApprovedBy),
                tx.Status == BookingStatus.Locked ? "Festgeschrieben (GoBD)" : "Entwurf",
                EscapeCsv(activeFiles),
                EscapeCsv(archivedFiles)));

            // 2. Alle verknüpften Belegdateien ins ZIP-Archiv kopieren
            foreach (var att in atts)
            {
                if (await _storage.FileExistsAsync(att.RelativeFilePath))
                {
                    byte[] bytes = await _storage.ReadFileBytesAsync(att.RelativeFilePath);
                    string folderPrefix = att.Status == AttachmentStatus.Active ? "Belege_Aktiv" : "Belege_GoBD_Ersetzt";
                    var entry = zip.CreateEntry($"{folderPrefix}/{Path.GetFileName(att.RelativeFilePath)}");
                    using var entryStream = entry.Open();
                    await entryStream.WriteAsync(bytes);
                }
            }
        }

        await WriteTextEntryAsync(zip, $"Kassenbuch_{year}.csv", csv.ToString());

        // 3. GoBD-Integritäts- & Audit-Protokoll ins ZIP schreiben
        var report = new StringBuilder();
        report.AppendLine($"=== GoBD-PRÜFBERICHT & AUDIT-PROTOKOLL ({vereinName} - Jahr {year}) ===");
        report.AppendLine($"Erstellt am: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
        report.AppendLine($"Integritätsprüfung Hash-Kette: {(chainCheck.IsValid ? "BESTANDEN" : "FEHLER")} - {chainCheck.Message}");
        report.AppendLine(new string('-', 80));

        foreach (var log in auditLogs)
            report.AppendLine($"#{log.SequenceNumber:00000} | {log.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC | {log.Actor} | {log.Action} | {log.EntityType}:{log.EntityId} | Hash:{log.EntryHash[..16]}...");

        await WriteTextEntryAsync(zip, "GoBD_Pruefprotokoll.txt", report.ToString());
    }

    private static async Task WriteTextEntryAsync(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var stream = entry.Open();
        byte[] bom = Encoding.UTF8.GetPreamble();
        byte[] data = Encoding.UTF8.GetBytes(content);
        await stream.WriteAsync(bom);
        await stream.WriteAsync(data);
    }

    private static string EscapeCsv(string val)
        => $"\"{(val ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ")}\"";
}
