using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>
/// Accepts an uploaded customer PO: validates it, stores the original PDF unchanged (write-once), records the
/// document with a pending processing job and audits the upload, all in one commit. Processing (OCR and extraction)
/// happens asynchronously in the Worker. A byte-identical earlier upload is reported, not rejected.
/// </summary>
public sealed partial class DocumentIntakeService
{
    private const int CopyBufferSizeBytes = 81_920;

    private readonly PdfUploadValidator _validator;
    private readonly IDocumentFileStore _files;
    private readonly IDocumentStore _documents;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DocumentIntakeService> _logger;

    public DocumentIntakeService(
        PdfUploadValidator validator,
        IDocumentFileStore files,
        IDocumentStore documents,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        ILogger<DocumentIntakeService> logger)
    {
        _validator = validator;
        _files = files;
        _documents = documents;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<DocumentUploadResult> UploadAsync(DocumentUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var fileName = _validator.ValidateMetadata(upload);
        var now = _timeProvider.GetUtcNow();
        var documentId = Guid.CreateVersion7();
        var storageKey = DocumentStorageConventions.OriginalPdfKey(documentId, now);

        string sha256 = string.Empty;
        long sizeBytes = 0;
        await _files.WriteNewAsync(
            storageKey,
            async (target, ct) => (sha256, sizeBytes) = await CopyValidatedAsync(upload.Content, target, ct),
            cancellationToken);

        try
        {
            var duplicates = await _documents.FindByOriginalSha256Async(sha256, cancellationToken);
            var file = new StoredDocumentFile(
                Guid.CreateVersion7(), DocumentFileKind.OriginalPdf, storageKey, sha256, sizeBytes, DocumentStorageConventions.PdfContentType, null, now);
            _documents.AddUploaded(new NewDocument(documentId, fileName, _currentUser.UserId, now, file));

            var actor = AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles);
            _audit.Add(new AuditEntry(
                "Document.Uploaded", "Document", documentId.ToString(), actor, now, _currentUser.CorrelationId,
                new { FileName = fileName, Sha256 = sha256, SizeBytes = sizeBytes, FileId = file.Id }, documentId));
            if (duplicates.Count > 0)
            {
                _audit.Add(new AuditEntry(
                    "Document.DuplicateDetected", "Document", documentId.ToString(), actor, now, _currentUser.CorrelationId,
                    new { Sha256 = sha256, DuplicateOfDocumentIds = duplicates }, documentId));
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            LogUploaded(sizeBytes, duplicates.Count);
            return new DocumentUploadResult(documentId, fileName, DocumentProcessingStatus.Queued, sha256, sizeBytes, duplicates);
        }
        catch
        {
            // The database does not know the file: remove it, so no orphan remains.
            await _files.DeleteUncommittedAsync(storageKey, CancellationToken.None);
            throw;
        }
    }

    public async Task<DocumentProcessingState> GetProcessingStateAsync(Guid documentId, CancellationToken cancellationToken) =>
        await _documents.GetProcessingStateAsync(documentId, cancellationToken)
        ?? throw new NotFoundException("The document does not exist.");

    /// <summary>Copies with the same checks as the extraction pipeline (signature, actual size) and hashes on the way.</summary>
    private async Task<(string Sha256, long SizeBytes)> CopyValidatedAsync(Stream source, Stream target, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(CopyBufferSizeBytes, PdfUploadValidator.SignatureSearchWindowBytes));
        try
        {
            var headerLength = await source.ReadAtLeastAsync(
                buffer.AsMemory(0, PdfUploadValidator.SignatureSearchWindowBytes),
                PdfUploadValidator.SignatureSearchWindowBytes,
                throwOnEndOfStream: false,
                cancellationToken);
            _validator.ValidateSignature(buffer.AsSpan(0, headerLength));
            hash.AppendData(buffer, 0, headerLength);
            await target.WriteAsync(buffer.AsMemory(0, headerLength), cancellationToken);

            long total = headerLength;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, CopyBufferSizeBytes), cancellationToken)) > 0)
            {
                total += read;
                _validator.EnsureWithinSizeLimit(total);
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            await target.FlushAsync(cancellationToken);
            return (Convert.ToHexStringLower(hash.GetHashAndReset()), total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Document uploaded and queued. Size: {SizeBytes} bytes, identical earlier uploads: {DuplicateCount}")]
    private partial void LogUploaded(long sizeBytes, int duplicateCount);
}
