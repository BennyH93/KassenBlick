using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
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
        // Alle Konten laden, damit im Kassenbuch der Kontoname steht und kein Konto übersehen wird
        var accountsById = _repo.GetAllBankAccountsIncludingInactive()
            .ToDictionary(a => a.Id, a => a.DisplayName);

        // Immer ALLE Konten des Jahres exportieren (nicht nur das gerade angeklickte Konto)
        var transactions = _repo.SearchTransactions(null)
            .Where(t => t.BookingDate.Year == year)
            .OrderBy(t => t.BookingDate)
            .ThenBy(t => t.CreatedAt)
            .ToList();

        var auditLogs = _repo.GetAllAuditLogs();
        var chainCheck = AuditChainService.VerifyChain(auditLogs);

        if (File.Exists(targetZipPath))
            File.Delete(targetZipPath);

        using var zip = ZipFile.Open(targetZipPath, ZipArchiveMode.Create);

        // 1. Gesamt-Kassenbuch aller Konten als UTF-8-BOM CSV (direkt in Excel öffnungsfähig)
        var csv = new StringBuilder();
        csv.AppendLine("Konto;Archiv_Beleg_Nr;Rechnungs_Nr;Datum;Valuta;Betrag_EUR;Partner;Verwendungszweck;Bereich;Sphaere;Kategorie;Freigegeben_Durch;Status;Belege_Aktiv;Belege_Archiviert_Ersetzt");

        int exportedActiveFiles = 0;
        int exportedReplacedFiles = 0;
        var missingFilesLog = new List<string>();
        var usedZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var txZipLinks = new Dictionary<string, List<string>>();

        foreach (var tx in transactions)
        {
            string accountName = accountsById.TryGetValue(tx.BankAccountId, out var acc) ? acc : tx.BankAccountId;
            var atts = _repo.GetAttachmentsForTransaction(tx.Id);

            // Fortlaufende Archiv-Belegnummer (z.B. B0001) aus dem aktiven Dateinamen extrahieren
            var activeAtts = atts.Where(a => a.Status == AttachmentStatus.Active).ToList();
            string archiveBelegNrs = string.Join(" | ", activeAtts
                .Select(a => System.Text.RegularExpressions.Regex.Match(Path.GetFileName(a.RelativeFilePath), @"\bB\d{4,}\b").Value)
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct());

            string activeFiles = string.Join(" | ", activeAtts.Select(a => Path.GetFileName(a.RelativeFilePath)));
            string archivedFiles = string.Join(" | ", atts.Where(a => a.Status == AttachmentStatus.Replaced).Select(a => $"{Path.GetFileName(a.RelativeFilePath)} (Ersetzt: {a.ReplacementReason})"));

            csv.AppendLine(string.Join(";",
                EscapeCsv(accountName),
                EscapeCsv(archiveBelegNrs),
                EscapeCsv(tx.InvoiceNumber),
                tx.BookingDate.ToString("dd.MM.yyyy"),
                tx.ValueDate.ToString("dd.MM.yyyy"),
                tx.Amount.ToString("0.00"),
                EscapeCsv(tx.PartnerName),
                EscapeCsv(tx.Purpose),
                EscapeCsv(tx.Department),
                EscapeCsv(tx.Sphere),
                EscapeCsv(tx.CategoryName),
                EscapeCsv(tx.ApprovedBy),
                tx.Status == BookingStatus.Locked ? "Festgeschrieben" : "Entwurf",
                EscapeCsv(activeFiles),
                EscapeCsv(archivedFiles)));

            // 2. Alle verknüpften Belegdateien zuverlässig ins ZIP-Archiv kopieren
            foreach (var att in atts)
            {
                string cleanRelPath = (att.RelativeFilePath ?? "").Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(cleanRelPath)) continue;

                try
                {
                    byte[] bytes = await _storage.ReadFileBytesAsync(cleanRelPath);
                    if (bytes is { Length: > 0 })
                    {
                        string folderPrefix = att.Status == AttachmentStatus.Active ? "Belege_Aktiv" : "Belege_Archiviert_Ersetzt";
                        string fileName = Path.GetFileName(cleanRelPath);
                        string zipEntryPath = GetUniqueZipPath($"{folderPrefix}/{fileName}", usedZipPaths);

                        var entry = zip.CreateEntry(zipEntryPath);
                        using var entryStream = entry.Open();
                        await entryStream.WriteAsync(bytes);

                        if (att.Status == AttachmentStatus.Active) exportedActiveFiles++;
                        if (att.Status == AttachmentStatus.Active)
                        {
                            exportedActiveFiles++;
                            if (!txZipLinks.ContainsKey(tx.Id)) txZipLinks[tx.Id] = new List<string>();
                            txZipLinks[tx.Id].Add(zipEntryPath);
                        }
                        else exportedReplacedFiles++;
                    }
                    else
                    {
                        missingFilesLog.Add($"{cleanRelPath} (Datei leer)");
                    }
                }
                catch (Exception ex)
                {
                    missingFilesLog.Add($"{cleanRelPath} ({ex.Message})");
                }
            }
        }

        await WriteTextEntryAsync(zip, $"Kassenbuch_{year}_Alle_Konten.csv", csv.ToString());

        // 3. Kassenprüfer-Freundliches Änderungs- & Prüfprotokoll als CSV
        var auditCsv = new StringBuilder();
        auditCsv.AppendLine("Nr;Zeitpunkt;Benutzer;Vorgang;Beschreibung;Pruef_Hash");
        foreach (var log in auditLogs)
        {
            string localTime = log.TimestampUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
            string shortHash = log.EntryHash.Length > 10 ? log.EntryHash[..10] : log.EntryHash;
            auditCsv.AppendLine(string.Join(";",
                log.SequenceNumber,
                localTime,
                EscapeCsv(log.Actor),
                EscapeCsv(FormatActionLabel(log.Action)),
                EscapeCsv(FormatCleanDetails(log.DetailsJson)),
                shortHash));
        }
        await WriteTextEntryAsync(zip, "Aenderungsprotokoll.csv", auditCsv.ToString());

        // 4. Übersichts- & Prüfbericht für den Kassenprüfer (ohne technischen JSON-Ballast)
        decimal einnahmen = transactions.Where(t => t.Amount > 0 && !t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
        decimal ausgaben = transactions.Where(t => t.Amount < 0 && !t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
        decimal umbuchungen = transactions.Where(t => t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => Math.Abs(t.Amount));

        var report = new StringBuilder();
        report.AppendLine($"==========================================================================");
        report.AppendLine($"  KASSENPRÜFBERICHT – {vereinName.ToUpperInvariant()} (JAHR {year})");
        report.AppendLine($"==========================================================================");
        report.AppendLine($"Erstellt am:            {DateTime.Now:dd.MM.yyyy HH:mm:ss} Uhr");
        report.AppendLine($"Daten-Integrität:       {(chainCheck.IsValid ? "BESTANDEN" : "AUFFÄLLIG")} ({chainCheck.Message})");
        report.AppendLine();
        report.AppendLine($"1. FINANZ-ÜBERSICHT (ALLE KONTEN, JAHR {year})");
        report.AppendLine($"   Anzahl Buchungen:             {transactions.Count}");
        report.AppendLine($"   Einnahmen (ohne Umbuchung):   {einnahmen,12:N2} EUR");
        report.AppendLine($"   Ausgaben (ohne Umbuchung):    {ausgaben,12:N2} EUR");
        report.AppendLine($"   Jahres-Saldo:                 {(einnahmen + ausgaben),12:N2} EUR");
        report.AppendLine($"   Interne Umbuchungen (neutral):{umbuchungen,12:N2} EUR");
        report.AppendLine();
        report.AppendLine($"2. ENTHALTENE BELEGE & DATEIEN IM ARCHIV");
        report.AppendLine($"   Aktive Original-Belege:       {exportedActiveFiles} Datei(en) im Ordner 'Belege_Aktiv/'");
        report.AppendLine($"   Ersetzte Beleg-Versionen:     {exportedReplacedFiles} Datei(en) im Ordner 'Belege_Archiviert_Ersetzt/'");
        report.AppendLine($"   Gesamt-Kassenbuch (Excel):    Kassenbuch_{year}_Alle_Konten.csv");
        report.AppendLine($"   Änderungsprotokoll (Excel):   Aenderungsprotokoll.csv");

        if (missingFilesLog.Count > 0)
        {
            report.AppendLine();
            report.AppendLine($"   HINWEIS ZU NICHT GEFUNDENEN DATEIEN ({missingFilesLog.Count}):");
            foreach (var m in missingFilesLog)
                report.AppendLine($"   - {m}");
        }

        report.AppendLine();
        report.AppendLine($"3. CHRONOLOGISCHES ÄNDERUNGSPROTOKOLL ({auditLogs.Count} EINTRÄGE)");
        report.AppendLine($"--------------------------------------------------------------------------");
        foreach (var log in auditLogs)
        {
            string localTime = log.TimestampUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
            string actionLabel = FormatActionLabel(log.Action);
            string cleanDetails = FormatCleanDetails(log.DetailsJson);
            report.AppendLine($"#{log.SequenceNumber:D4} | {localTime} | {log.Actor,-18} | {actionLabel,-26} | {cleanDetails}");
        }
        string htmlReport = InteractiveHtmlReportBuilder.BuildReportHtml(
            vereinName,
            year,
            _repo.GetAllBankAccountsIncludingInactive(),
            transactions,
            _repo.SearchTransactions(null),
            txZipLinks);
        await WriteTextEntryAsync(zip, $"Kassenbericht_{year}_Interaktiv.html", htmlReport);

        await WriteTextEntryAsync(zip, "Pruefbericht_Uebersicht.txt", report.ToString());
    }

    private static string GetUniqueZipPath(string desiredPath, HashSet<string> usedPaths)
    {
        if (usedPaths.Add(desiredPath)) return desiredPath;
        string dir = Path.GetDirectoryName(desiredPath)?.Replace('\\', '/') ?? "";
        string name = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);
        int i = 2;
        while (true)
        {
            string candidate = string.IsNullOrEmpty(dir) ? $"{name}_{i}{ext}" : $"{dir}/{name}_{i}{ext}";
            if (usedPaths.Add(candidate)) return candidate;
            i++;
        }
    }

    private static string FormatActionLabel(string action) => action switch
    {
        "ACCOUNT_UPSERT" => "Konto angelegt/geändert",
        "ACCOUNT_DELETE" => "Konto gelöscht",
        "SETTINGS_UPDATE" => "Einstellungen geändert",
        "TRANSACTION_LOCKED_GOBD" => "Buchung festgeschrieben",
        "ATTACHMENT_REPLACED_GOBD" => "Beleg ersetzt (archiviert)",
        "TRANSACTION_CREATED" or "Created" => "Buchung erfasst",
        "TRANSACTION_UPDATED" or "Updated" => "Buchung bearbeitet",
        "ATTACHMENT_ADDED" => "Beleg angehängt",
        _ => action
    };

    private static string FormatCleanDetails(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "-";
        string trimmed = raw.Trim();
        if (!trimmed.StartsWith("{")) return trimmed;

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var parts = new List<string>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is "Id" or "BankAccountId" or "FinTsUrl" or "FinTsUserId" or "Password" or "RawBankData")
                    continue;
                string val = prop.Value.ToString();
                if (!string.IsNullOrWhiteSpace(val))
                    parts.Add($"{prop.Name}: {val}");
            }
            return parts.Count > 0 ? string.Join(", ", parts) : "Systemdatensatz aktualisiert";
        }
        catch
        {
            return trimmed;
        }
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
