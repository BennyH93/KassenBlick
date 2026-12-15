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
}
