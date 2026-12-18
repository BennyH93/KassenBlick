using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
        var allAccounts = _repo.GetAllBankAccountsIncludingInactive();
        var accountsById = allAccounts.ToDictionary(a => a.Id, a => a.DisplayName);

        var allTx = _repo.SearchTransactions(null);
        var transactions = allTx
            .Where(t => t.BookingDate.Year == year)
            .OrderBy(t => t.BookingDate)
            .ThenBy(t => t.CreatedAt)
            .ToList();

        var auditLogs = _repo.GetAllAuditLogs();
        var chainCheck = AuditChainService.VerifyChain(auditLogs);

        if (File.Exists(targetZipPath))
            File.Delete(targetZipPath);

        using var zip = ZipFile.Open(targetZipPath, ZipArchiveMode.Create);

        // 1. Gesamt-Kassenbuch aller Konten als UTF-8-BOM CSV im Unterordner Pruefdaten_und_Logs/
        var csv = new StringBuilder();
        csv.AppendLine("Konto;Archiv_Beleg_Nr;Rechnungs_Nr;Datum;Valuta;Betrag_EUR;Partner;Verwendungszweck;Bereich;Sphaere;Kategorie;Freigegeben_Durch;Status;Belege_Aktiv;Belege_Archiviert_Ersetzt");

        int exportedActiveFiles = 0;
        int exportedReplacedFiles = 0;
        var missingFilesLog = new List<string>();
        var usedZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Verhindert doppelte Kopien identischer Dauerbelege im ZIP-Archiv
        var exportedZipPathBySourceKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var txZipLinks = new Dictionary<string, List<string>>();
        var belegMap = new Dictionary<string, string>();

        foreach (var tx in transactions)
        {
            string accountName = accountsById.TryGetValue(tx.BankAccountId, out var acc) ? acc : tx.BankAccountId;
            var atts = _repo.GetAttachmentsForTransaction(tx.Id);

            var activeAtts = atts.Where(a => a.Status == AttachmentStatus.Active).ToList();
            var distinctBelegNrs = activeAtts
                .Select(a => Regex.Match(Path.GetFileName(a.RelativeFilePath), @"\bB\d{4,}\b").Value)
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct()
                .ToList();

            belegMap[tx.Id] = string.Join(",", distinctBelegNrs);
            string archiveBelegNrs = string.Join(" | ", distinctBelegNrs);

            string activeFiles = string.Join(" | ", activeAtts.Select(a => Path.GetFileName(a.RelativeFilePath)));
            string archivedFiles = string.Join(" | ", atts.Where(a => a.Status == AttachmentStatus.Replaced)
                .Select(a => $"{Path.GetFileName(a.RelativeFilePath)} (Ersetzt: {a.ReplacementReason})"));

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

            // 2. Alle verknüpften Belegdateien zuverlässig ins ZIP-Archiv kopieren (Dauerbelege nur 1x pro ZIP)
            foreach (var att in atts)
            {
                string cleanRelPath = (att.RelativeFilePath ?? "").Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(cleanRelPath)) continue;

                string sourceKey = $"{att.Status}|{cleanRelPath}";
                if (exportedZipPathBySourceKey.TryGetValue(sourceKey, out string? alreadyExportedZipPath))
                {
                    if (att.Status == AttachmentStatus.Active)
                    {
                        if (!txZipLinks.ContainsKey(tx.Id)) txZipLinks[tx.Id] = new List<string>();
                        if (!txZipLinks[tx.Id].Contains(alreadyExportedZipPath, StringComparer.OrdinalIgnoreCase))
                            txZipLinks[tx.Id].Add(alreadyExportedZipPath);
                    }
                    continue;
                }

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

                        exportedZipPathBySourceKey[sourceKey] = zipEntryPath;

                        if (att.Status == AttachmentStatus.Active)
                        {
                            exportedActiveFiles++;
                            if (!txZipLinks.ContainsKey(tx.Id)) txZipLinks[tx.Id] = new List<string>();
                            txZipLinks[tx.Id].Add(zipEntryPath);
                        }
                        else
                        {
                            exportedReplacedFiles++;
                        }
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

        await WriteTextEntryAsync(zip, $"Pruefdaten_und_Logs/Kassenbuch_{year}_Alle_Konten.csv", csv.ToString());

        // 3. Kassenprüfer-Freundliches Änderungs- & Prüfprotokoll als CSV im Unterordner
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
        await WriteTextEntryAsync(zip, "Pruefdaten_und_Logs/Aenderungsprotokoll.csv", auditCsv.ToString());
        // 4a. Kompakte Übersicht für Kassenprüfer (Punkt 1 & 2 im Hauptverzeichnis des ZIPs)
        decimal einnahmen = transactions.Where(t => t.Amount > 0 && !t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
        decimal ausgaben = transactions.Where(t => t.Amount < 0 && !t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
        decimal umbuchungen = transactions.Where(t => t.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)).Sum(t => Math.Abs(t.Amount));

        var overviewReport = new StringBuilder();
        overviewReport.AppendLine($"==========================================================================");
        overviewReport.AppendLine($"  KASSENPRÜFBERICHT – {vereinName.ToUpperInvariant()} (JAHR {year})");
        overviewReport.AppendLine($"==========================================================================");
        overviewReport.AppendLine($"Erstellt am:            {DateTime.Now:dd.MM.yyyy HH:mm:ss} Uhr");
        overviewReport.AppendLine($"Daten-Integrität:       {(chainCheck.IsValid ? "BESTANDEN" : "AUFFÄLLIG")} ({chainCheck.Message})");
        overviewReport.AppendLine();
        overviewReport.AppendLine($"0. KONTENBESTÄNDE (START- & ENDSALDO {year})");
        decimal sumStart = 0m, sumEnd = 0m;
        foreach (var acc in allAccounts)
        {
            decimal after = allTx.Where(t => t.BankAccountId == acc.Id && t.BookingDate.Year > year).Sum(t => t.Amount);
            decimal delta = transactions.Where(t => t.BankAccountId == acc.Id).Sum(t => t.Amount);
            decimal endB = acc.CurrentBalance - after, startB = endB - delta;
            sumStart += startB; sumEnd += endB;
            overviewReport.AppendLine($"   {acc.DisplayName,-28} Start: {startB,11:N2} EUR  |  Ende: {endB,11:N2} EUR");
        }
        overviewReport.AppendLine($"   {"GESAMT ALLE KONTEN",-28} Start: {sumStart,11:N2} EUR  |  Ende: {sumEnd,11:N2} EUR");
        overviewReport.AppendLine();
        overviewReport.AppendLine($"1. FINANZ-ÜBERSICHT (ALLE KONTEN, JAHR {year})");
        overviewReport.AppendLine($"   Anzahl Buchungen:             {transactions.Count}");
        overviewReport.AppendLine($"   Einnahmen (ohne Umbuchung):   {einnahmen,12:N2} EUR");
        overviewReport.AppendLine($"   Ausgaben (ohne Umbuchung):    {ausgaben,12:N2} EUR");
        overviewReport.AppendLine($"   Jahres-Saldo:                 {(einnahmen + ausgaben),12:N2} EUR");
        overviewReport.AppendLine($"   Interne Umbuchungen (neutral):{umbuchungen,12:N2} EUR");
        overviewReport.AppendLine();
        overviewReport.AppendLine($"2. ENTHALTENE BELEGE & DATEIEN IM ARCHIV");
        overviewReport.AppendLine($"   Interaktiver Kassenbericht:   Kassenbericht_{year}_Interaktiv.html");
        overviewReport.AppendLine($"   Prüflisten pro Konto (PDF):   Pruefliste_<Konto>_{year}.pdf");
        overviewReport.AppendLine($"   Aktive Original-Belege:       {exportedActiveFiles} Datei(en) im Ordner 'Belege_Aktiv/'");
        overviewReport.AppendLine($"   Ersetzte Beleg-Versionen:     {exportedReplacedFiles} Datei(en) im Ordner 'Belege_Archiviert_Ersetzt/'");
        overviewReport.AppendLine($"   Prüfdaten & Protokolle:       Ordner 'Pruefdaten_und_Logs/' (CSV & Änderungslog)");

        if (missingFilesLog.Count > 0)
        {
            overviewReport.AppendLine();
            overviewReport.AppendLine($"   HINWEIS ZU NICHT GEFUNDENEN DATEIEN ({missingFilesLog.Count}):");
            foreach (var m in missingFilesLog)
                overviewReport.AppendLine($"   - {m}");
        }

        await WriteTextEntryAsync(zip, "Pruefbericht_Uebersicht.txt", overviewReport.ToString());

        // Hinweisdatei für den Kassenprüfer im Hauptverzeichnis des ZIP-Archivs ablegen
        var readmeEntry = zip.CreateEntry("ReadMeFirst.txt", CompressionLevel.Optimal);
        using (var readmeWriter = new StreamWriter(readmeEntry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
        {
            readmeWriter.WriteLine($"KASSENPRÜFUNGS-PAKET – {vereinName.ToUpperInvariant()} (JAHR {year})");
            readmeWriter.WriteLine("==========================================================================");
            readmeWriter.WriteLine();
            readmeWriter.WriteLine("WICHTIGER HINWEIS ZUR VERWENDUNG DIESES ARCHIVS:");
            readmeWriter.WriteLine();
            readmeWriter.WriteLine("1. Bitte entpacken Sie dieses ZIP-Archiv zuerst vollständig in einen Ordner");
            readmeWriter.WriteLine("   (Rechtsklick auf die ZIP-Datei -> 'Alle extrahieren...').");
            readmeWriter.WriteLine("   Wenn Sie die HTML-Datei direkt aus der ZIP-Vorschau öffnen, kann Ihr");
            readmeWriter.WriteLine("   Browser die verknüpften PDF-Belege nicht finden.");
            readmeWriter.WriteLine();
            readmeWriter.WriteLine("2. Bitte lassen Sie die Ordnerstruktur unverändert zusammen:");
            readmeWriter.WriteLine($"   - Kassenbericht_{year}_Interaktiv.html  (Interaktive Übersicht mit Beleg-Links)");
            readmeWriter.WriteLine("   - Belege_Aktiv/                       (Alle gültigen Original-Belege)");
            readmeWriter.WriteLine("   - Belege_Archiviert_Ersetzt/          (Stornierte / ersetzte Beleg-Versionen)");
            readmeWriter.WriteLine($"   - Pruefliste_<Konto>_{year}.pdf          (Druckbare Prüflisten zum Abhaken)");
            readmeWriter.WriteLine("   - Pruefdaten_und_Logs/                (CSV-Export & lückenloses Audit-Protokoll)");
            readmeWriter.WriteLine();
            readmeWriter.WriteLine("   Werden Dateien verschoben oder umbenannt, funktionieren die direkten");
            readmeWriter.WriteLine("   Beleg-Links (B0001, B0002, ...) im HTML-Kassenbericht nicht mehr.");
        }


        // 4b. Technisches Änderungsprotokoll (Punkt 3 im Unterordner Pruefdaten_und_Logs/)
        var logReport = new StringBuilder();
        logReport.AppendLine($"==========================================================================");
        logReport.AppendLine($"  CHRONOLOGISCHES ÄNDERUNGSPROTOKOLL – {vereinName.ToUpperInvariant()} ({auditLogs.Count} EINTRÄGE)");
        logReport.AppendLine($"==========================================================================");
        logReport.AppendLine($"Daten-Integrität: {(chainCheck.IsValid ? "BESTANDEN" : "AUFFÄLLIG")} ({chainCheck.Message})");
        logReport.AppendLine($"--------------------------------------------------------------------------");
        foreach (var log in auditLogs)
        {
            string localTime = log.TimestampUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
            string actionLabel = FormatActionLabel(log.Action);
            string cleanDetails = FormatCleanDetails(log.DetailsJson);
            logReport.AppendLine($"#{log.SequenceNumber:D4} | {localTime} | {log.Actor,-18} | {actionLabel,-26} | {cleanDetails}");
        }
        await WriteTextEntryAsync(zip, "Pruefdaten_und_Logs/Pruefbericht_log.txt", logReport.ToString());

        // 5. Interaktiver HTML-Kassenbericht im Hauptverzeichnis
        string htmlReport = InteractiveHtmlReportBuilder.BuildReportHtml(
            vereinName,
            year,
            allAccounts,
            transactions,
            allTx,
            txZipLinks);
        await WriteTextEntryAsync(zip, $"Kassenbericht_{year}_Interaktiv.html", htmlReport);

        // 6. Pro Konto eine A4-Prüf-PDF (Einnahmen, Ausgaben + Beleg OK & fortlaufende Liste) ins Hauptverzeichnis
        foreach (var acc in allAccounts)
        {
            var accYearTx = transactions.Where(t => t.BankAccountId == acc.Id).ToList();
            decimal afterDelta = allTx.Where(t => t.BankAccountId == acc.Id && t.BookingDate.Year > year).Sum(t => t.Amount);
            decimal yearDelta = accYearTx.Sum(t => t.Amount);
            decimal endBal = acc.CurrentBalance - afterDelta;
            decimal startBal = endBal - yearDelta;

            byte[] pdfBytes = AuditPdfBuilder.BuildAccountAuditPdf(vereinName, acc, year, startBal, endBal, accYearTx, belegMap);
            string safeAccName = string.Concat(acc.DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var pdfEntry = zip.CreateEntry($"Pruefliste_{safeAccName}_{year}.pdf");
            using var pdfStream = pdfEntry.Open();
            await pdfStream.WriteAsync(pdfBytes);
        }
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
