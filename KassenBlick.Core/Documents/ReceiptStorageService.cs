using System;
using System.IO;
using System.Threading.Tasks;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using KassenBlick.Core.Storage;

namespace KassenBlick.Core.Documents;

public class ReceiptStorageService
{
    private readonly KasseRepository _repo;
    private readonly IStorageProvider _storage;
    private readonly AppConfig _config;

    public ReceiptStorageService(KasseRepository repo, IStorageProvider storage, AppConfig config)
    {
        _repo = repo;
        _storage = storage;
        _config = config;
    }

    public async Task<ReceiptAttachment> AttachFileToTransactionAsync(
        TransactionEntry transaction,
        string sourceFilePath,
        string? explicitDocumentType,
        string actor,
        string? replaceExistingAttachmentId = null,
        string replacementReason = "",
        bool allowDuplicate = false)
    {
        string sha256 = VaultService.ComputeFileSha256(sourceFilePath);
        if (!allowDuplicate && string.IsNullOrEmpty(replaceExistingAttachmentId))
        {
            var existing = _repo.FindAttachmentBySha256(sha256);
            if (existing != null)
                throw new InvalidOperationException($"Duplikat erkannt: Diese Datei wurde bereits als '{existing.OriginalFileName}' ({existing.RelativeFilePath}) hochgeladen.");
        }

        var extracted = DocumentTextExtractor.AnalyzeFile(sourceFilePath);
        byte[] fileBytes = await File.ReadAllBytesAsync(sourceFilePath);

        string resolvedDocType = !string.IsNullOrWhiteSpace(explicitDocumentType) && explicitDocumentType != "Automatisch"
            ? explicitDocumentType
            : extracted.DetectedDocumentType;

        string belegNr = _repo.GetNextSequentialReceiptNumber();
        string relativePath = ReceiptPathBuilder.BuildRelativeReceiptPath(
            _config, transaction, belegNr, sourceFilePath, resolvedDocType, extracted.DetectedInvoiceNumber);

        await _storage.WriteFileBytesAsync(relativePath, fileBytes);

        var attachment = new ReceiptAttachment
        {
            TransactionId = transaction.Id,
            RelativeFilePath = relativePath,
            OriginalFileName = Path.GetFileName(sourceFilePath),
            DocumentType = resolvedDocType,
            DocumentDate = extracted.DetectedDate,
            FileSha256Hash = sha256,
            FileSizeBytes = fileBytes.LongLength,
            ExtractedFullText = extracted.FullText,
            UploadedBy = actor
        };

        if (!string.IsNullOrEmpty(replaceExistingAttachmentId))
            _repo.ReplaceAttachmentGoBD(replaceExistingAttachmentId, attachment, replacementReason, actor);
        else
            _repo.AddAttachment(attachment, actor);

        // Falls E-Mail (.eml) mit PDF-Anhängen: Anhänge automatisch als weitere Belege mit anhängen
        foreach (var embedded in extracted.EmbeddedAttachments)
        {
            string tempEmbedded = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{embedded.FileName}");
            try
            {
                await File.WriteAllBytesAsync(tempEmbedded, embedded.Content);
                await AttachFileToTransactionAsync(transaction, tempEmbedded, null, actor, allowDuplicate: true);
            }
            finally
            {
                if (File.Exists(tempEmbedded)) File.Delete(tempEmbedded);
            }
        }

        return attachment;
    }
    public async Task<ReceiptAttachment> ArchiveReceiptWithMetadataAsync(
    string sourceFilePath,
    TransactionEntry? transaction,
    DateTime documentDate,
    bool isExpense,
    string partnerName,
    string invoiceNumber,
    string documentType,
    string purpose,
    string notes,
    string department,
    string categoryId,
    decimal? amount,
    string actor,
    bool allowDuplicate = false)
    {
        string sha256 = VaultService.ComputeFileSha256(sourceFilePath);
        if (!allowDuplicate)
        {
            var existing = _repo.FindAttachmentBySha256(sha256);
            if (existing != null)
                throw new InvalidOperationException($"Duplikat erkannt: Diese Datei wurde bereits als '{existing.OriginalFileName}' ({existing.RelativeFilePath}) archiviert.");
        }

        var extracted = DocumentTextExtractor.AnalyzeFile(sourceFilePath);
        byte[] fileBytes = await File.ReadAllBytesAsync(sourceFilePath);

        // Virtuelle Hilfs-Buchung für Pfad- & Dateinamen-Bildung nutzen, falls noch keine echte Buchung existiert
        var pathTx = transaction ?? new TransactionEntry
        {
            BookingDate = documentDate,
            ValueDate = documentDate,
            Amount = isExpense ? -(amount ?? 0m) : (amount ?? 0m),
            PartnerName = partnerName,
            InvoiceNumber = invoiceNumber,
            Purpose = purpose
        };

        string belegNr = _repo.GetNextSequentialReceiptNumber();
        string relativePath = ReceiptPathBuilder.BuildRelativeReceiptPath(
            _config, pathTx, belegNr, sourceFilePath, documentType, invoiceNumber);

        await _storage.WriteFileBytesAsync(relativePath, fileBytes);

        var attachment = new ReceiptAttachment
        {
            TransactionId = transaction?.Id ?? "",
            RelativeFilePath = relativePath,
            OriginalFileName = Path.GetFileName(sourceFilePath),
            DocumentType = documentType,
            DocumentDate = documentDate,
            PartnerName = partnerName,
            InvoiceNumber = invoiceNumber,
            Purpose = purpose,
            Notes = notes,
            Department = department,
            CategoryId = categoryId,
            Amount = amount,
            IsExpense = isExpense,
            FileSha256Hash = sha256,
            FileSizeBytes = fileBytes.LongLength,
            ExtractedFullText = extracted.FullText,
            UploadedBy = actor
        };

        _repo.AddAttachment(attachment, actor);
        return attachment;
    }
    public async Task<string?> AssignAndRelocateIfNeededAsync(ReceiptAttachment att, TransactionEntry targetTx, string actor)
    {
        string currentRel = (att.RelativeFilePath ?? "").Replace('\\', '/').Trim('/');
        string? newRel = null;
        string? warningMessage = null;

        if (!string.IsNullOrWhiteSpace(currentRel))
        {
            // Prüfen, ob sich die Richtung (Ausgabe <-> Einnahme) geändert hat
            string expRoot = (_config.ExpensePathTemplate ?? "ausgang/{Jahr}").Split('{')[0].Trim('/');
            string incRoot = (_config.IncomePathTemplate ?? "eingang/{Jahr}").Split('{')[0].Trim('/');

            bool isCurrentlyInExpense = !string.IsNullOrEmpty(expRoot) && currentRel.StartsWith(expRoot + "/", StringComparison.OrdinalIgnoreCase);
            bool isCurrentlyInIncome = !string.IsNullOrEmpty(incRoot) && currentRel.StartsWith(incRoot + "/", StringComparison.OrdinalIgnoreCase);

            if ((targetTx.Amount >= 0 && isCurrentlyInExpense) || (targetTx.Amount < 0 && isCurrentlyInIncome))
            {
                string targetTpl = targetTx.Amount < 0 ? _config.ExpensePathTemplate : _config.IncomePathTemplate;
                string targetDir = (string.IsNullOrWhiteSpace(targetTpl) ? (targetTx.Amount < 0 ? "ausgang/{Jahr}" : "eingang/{Jahr}") : targetTpl)
                    .Replace("{Jahr}", targetTx.BookingDate.ToString("yyyy"))
                    .Replace("{Monat}", targetTx.BookingDate.ToString("MM"))
                    .Replace("{Bereich}", string.IsNullOrWhiteSpace(targetTx.Department) ? "Allgemein" : targetTx.Department)
                    .Trim('/');

                string candidatePath = string.IsNullOrEmpty(targetDir)
                    ? Path.GetFileName(currentRel)
                    : $"{targetDir}/{Path.GetFileName(currentRel)}";

                if (!string.Equals(currentRel, candidatePath, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        byte[] bytes = await _storage.ReadFileBytesAsync(currentRel);
                        await _storage.WriteFileBytesAsync(candidatePath, bytes);
                        await _storage.DeleteFileAsync(currentRel);
                        att.RelativeFilePath = candidatePath;
                        newRel = candidatePath;
                    }
                    catch (System.Net.Http.HttpRequestException httpEx) when (httpEx.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        warningMessage = $"Hinweis: Die Datei '{currentRel}' wurde im Archiv nicht gefunden (evtl. manuell auf SharePoint verschoben/gelöscht). Die Buchung wurde trotzdem verknüpft.";
                        _repo.AppendAuditEntry(actor, "Archiv-Datei nicht gefunden beim Verschieben", "ReceiptAttachment", att.Id,
                            $"Erwartet unter '{currentRel}', Ziel wäre '{candidatePath}' gewesen.");
                    }
                    catch (FileNotFoundException)
                    {
                        warningMessage = $"Hinweis: Die Datei '{currentRel}' wurde im lokalen Archiv nicht gefunden. Die Buchung wurde trotzdem verknüpft.";
                        _repo.AppendAuditEntry(actor, "Archiv-Datei nicht gefunden beim Verschieben", "ReceiptAttachment", att.Id,
                            $"Erwartet unter '{currentRel}', Ziel wäre '{candidatePath}' gewesen.");
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"Der Beleg konnte wegen eines Verbindungs- oder Speicherfehlers nicht von '{currentRel}' nach '{candidatePath}' verschoben werden:\n\n{ex.Message}", ex);
                    }
                }
            }
        }

        _repo.AssignAttachmentToTransaction(att.Id, targetTx.Id, actor, newRel);
        return warningMessage;
    }

}
