using System.Diagnostics;
using Microsoft.Extensions.Options;
using WebApi.Audit;
using WebApi.Domain;
using WebApi.Domain.Events;
using WebApi.Hashing;
using WebApi.Interfaces;
using WebApi.Metrics;
using WebApi.Services;
using WebApi.Storages;

namespace WebApi.Services;

public class UploadService : IUploadService
{
    private readonly IUploadRepository _repo;
    private readonly IFileStorage _storage;
    private readonly IUploadEventPublisher _events;
    private readonly ISessionCache _sessionCache;
    private readonly IAuditLogger _audit;
    private readonly StorageOptions _options;
    private readonly IUploadMetrics _metrics;
    private readonly ICompleteJobQueue _completeQueue;
    private readonly ILogger<UploadService> _logger;

    public UploadService(
        IUploadRepository repo,
        IFileStorage storage,
        IUploadEventPublisher events,
        ISessionCache sessionCache,
        IAuditLogger audit,
        IOptions<StorageOptions> options,
        IUploadMetrics metrics,
        ICompleteJobQueue completeQueue,
        ILogger<UploadService> logger)
    {
        _repo = repo;
        _storage = storage;
        _events = events;
        _sessionCache = sessionCache;
        _audit = audit;
        _options = options.Value;
        _metrics = metrics;
        _completeQueue = completeQueue;
        _logger = logger;
    }

    public async Task<InitiateResult> InitiateAsync(
        string fileName,
        long totalSize,
        int chunkSize,
        string? contentType = null,
        string? checksum = null,
        string? contentFingerprint = null,
        string? clientIp = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("fileName is required", nameof(fileName));

        if (totalSize <= 0)
            throw new ArgumentException("totalSize must be positive", nameof(totalSize));

        if (chunkSize <= 0)
            throw new ArgumentException("chunkSize must be positive", nameof(chunkSize));

        ValidateFileSize(totalSize);
        ValidateChunkSize(chunkSize);
        ValidateExtension(fileName);

        var normalizedChecksum = NormalizeChecksum(checksum);
        var normalizedFingerprint = ContentFingerprint.Normalize(contentFingerprint);

        if (_options.DeduplicateByContent)
        {
            UploadSession? existing = null;
            var hitKind = "";

            if (normalizedChecksum is not null)
            {
                existing = await _repo.FindCompletedByContentAsync(normalizedChecksum, totalSize, ct);
                hitKind = "checksum";
            }

            if (existing is null && normalizedFingerprint is not null)
            {
                existing = await _repo.FindCompletedByFingerprintAsync(normalizedFingerprint, totalSize, ct);
                hitKind = "fingerprint";
            }

            if (existing is not null && !string.IsNullOrWhiteSpace(existing.FinalFileName))
            {
                var finalName = existing.FinalFileName!;
                var stillThere = await _storage.FinalObjectExistsAsync(finalName, totalSize, ct);
                if (stillThere)
                {
                    _logger.LogInformation(
                        "Content dedupe hit ({Kind}): checksum={Checksum} fp={Fp} size={Size} → existing uploadId={UploadId} file={File}",
                        hitKind, normalizedChecksum ?? "-", normalizedFingerprint ?? "-", totalSize, existing.Id, finalName);

                    return new InitiateResult
                    {
                        Session = existing,
                        AlreadyExists = true,
                        ExistingPath = finalName
                    };
                }

                _logger.LogWarning(
                    "Dedupe metadata hit but final object missing for {UploadId} ({File}); creating new upload",
                    existing.Id, finalName);
            }
        }

        if (!string.IsNullOrWhiteSpace(clientIp) && _options.MaxPendingSessionsPerIp > 0)
        {
            var pendingCount = await _repo.CountActivePendingByIpAsync(clientIp, ct);
            if (pendingCount >= _options.MaxPendingSessionsPerIp)
            {
                throw new InvalidOperationException(
                    $"Too many pending uploads from this IP. Limit is {_options.MaxPendingSessionsPerIp}.");
            }
        }

        await EnforceQuotaAsync(totalSize, clientIp, ct);

        await _storage.EnsureDirectoriesAsync(ct);

        var session = new UploadSession
        {
            Id = Guid.NewGuid(),
            FileName = Path.GetFileName(fileName),
            TotalSize = totalSize,
            ChunkSize = chunkSize,
            TotalChunks = (int)Math.Ceiling((double)totalSize / chunkSize),
            Status = UploadStatus.Pending,
            Version = 0,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(_options.PendingTtlHours),
            ContentType = contentType,
            Checksum = normalizedChecksum,
            ContentFingerprint = normalizedFingerprint,
            ClientIp = clientIp
        };

        await _repo.AddAsync(session, ct);

        // Pre-create part directory so the first chunk PUT avoids mkdir on the hot path (perf 2.4)
        await _storage.EnsureSessionDirectoriesAsync(session.Id, ct);

        _sessionCache.Set(session);
        _metrics.RecordInitiated();

        _audit.UploadInitiated(session.Id, session.FileName, session.TotalSize, session.TotalChunks, clientIp);

        _logger.LogInformation(
            "Upload initiated {UploadId} for {FileName} ({TotalSize} bytes, {TotalChunks} chunks, ip={ClientIp})",
            session.Id, session.FileName, session.TotalSize, session.TotalChunks, clientIp ?? "-");

        return new InitiateResult
        {
            Session = session,
            AlreadyExists = false
        };
    }

    public async Task<long> EnsureCanAcceptChunkAsync(Guid uploadId, int chunkIndex, CancellationToken ct = default)
    {
        var session = await GetSessionHotAsync(uploadId, ct)
                     ?? throw new InvalidOperationException($"Upload session {uploadId} not found");

        if (session.Status != UploadStatus.Pending)
            throw new InvalidOperationException($"Cannot accept chunks for session in status {session.Status}");

        if (session.IsExpired())
            throw new InvalidOperationException($"Upload session {uploadId} has expired");

        if (chunkIndex < 0 || chunkIndex >= session.TotalChunks)
            throw new InvalidOperationException($"Chunk index {chunkIndex} out of range [0, {session.TotalChunks}).");
        return Math.Min(session.ChunkSize, session.TotalSize - (long)chunkIndex * session.ChunkSize);
    }

    public Task MarkChunkReceivedAsync(Guid uploadId, int chunkIndex, CancellationToken ct = default)
    {
        _metrics.RecordChunkUploaded();
        return Task.CompletedTask;
    }

    public async Task<CompleteResult> CompleteAsync(Guid uploadId, string? checksum = null, CancellationToken ct = default)
    {
        _sessionCache.Remove(uploadId);

        var session = await _repo.GetAsync(uploadId, ct)
                     ?? throw new InvalidOperationException($"Upload session {uploadId} not found");

        if (session.Status == UploadStatus.Completed)
            return CompleteResult.Done(session.FinalFileName ?? session.FileName, session.DuplicateOfId);

        if (session.Status == UploadStatus.Completing)
        {
            // Already in progress — client should poll /status
            return CompleteResult.Background();
        }

        if (session.Status != UploadStatus.Pending)
            throw new InvalidOperationException($"Cannot complete session in status {session.Status}");

        if (session.IsExpired())
            throw new InvalidOperationException($"Upload session {uploadId} has expired");

        if (_storage is FileSystemStorage)
        {
            var parts = await _storage.GetExistingChunkIndexesAsync(uploadId, ct);
            if (parts.Count != session.TotalChunks)
            {
                var current = await _repo.GetAsync(uploadId, ct);
                if (current?.Status == UploadStatus.Completed)
                    return CompleteResult.Done(current.FinalFileName ?? current.FileName, current.DuplicateOfId);
                if (current?.Status == UploadStatus.Completing)
                    return CompleteResult.Background();
                throw new InvalidOperationException("Upload all chunks before completing the upload.");
            }
        }

        var won = await _repo.TryBeginCompleteAsync(uploadId, ct, NormalizeChecksum(checksum));
        if (!won)
        {
            session = await _repo.GetAsync(uploadId, ct)
                      ?? throw new InvalidOperationException($"Upload session {uploadId} not found");

            if (session.Status == UploadStatus.Completed)
                return CompleteResult.Done(session.FinalFileName ?? session.FileName, session.DuplicateOfId);

            // Another node (or this one) holds the Completing lease
            if (session.Status == UploadStatus.Completing)
                return CompleteResult.Background();

            throw new InvalidOperationException($"Cannot complete session in status {session.Status}");
        }

        // Small uploads: hash the parts now so a duplicate completes in this request (200 + existing id).
        PartSignatures? signatures = null;
        if (_options.DeduplicateOnComplete && _storage is FileSystemStorage fileSystem &&
            session.TotalSize <= _options.InlineDedupMaxBytes)
        {
            // The lock keeps the recovery loop from merging this upload while we hash it.
            using var lease = fileSystem.TryAcquireWriteLock(uploadId);
            using var busy = fileSystem.BeginCompletion();
            if (lease is not null)
            {
                try
                {
                    signatures = await fileSystem.ComputePartSignaturesAsync(uploadId, session.TotalChunks, ct);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    // The background job repeats the pass and owns the failure handling.
                    _logger.LogWarning(ex, "Inline signature pass failed for {UploadId}; deferring to background", uploadId);
                }
            }

            if (lease is not null && signatures is not null)
            {
                var expected = NormalizeChecksum(checksum) ?? session.Checksum;
                if (SignatureMatchesClaim(signatures.Value, expected) &&
                    await FindDuplicateAsync(signatures.Value, ct) is { } existing &&
                    await FinishAsDuplicateAsync(session, existing, signatures.Value, ct) is { } originalId)
                {
                    return CompleteResult.Done(existing.FinalFileName!, originalId);
                }
            }
        }

        // Fast path: CAS acquired → enqueue heavy work and return 202 immediately (perf 1.4)
        await _completeQueue.EnqueueAsync(
            new CompleteJob(uploadId, checksum, DateTimeOffset.UtcNow, signatures), CancellationToken.None).ConfigureAwait(false);

        _logger.LogDebug(
            "Complete job enqueued for {UploadId}; client should poll /status", uploadId);

        return CompleteResult.Background();
    }

    /// <summary>
    /// Runs verify → merge → hash → CAS finish off the request path.
    /// Called by <c>CompleteBackgroundService</c>.
    /// </summary>
    public async Task ProcessCompleteJobAsync(CompleteJob job, CancellationToken ct = default)
    {
        var uploadId = job.UploadId;
        using var lease = (_storage as FileSystemStorage)?.TryAcquireWriteLock(uploadId);
        if (_storage is FileSystemStorage && lease is null)
            return;
        using var busy = (_storage as FileSystemStorage)?.BeginCompletion();

        var checksum = job.ClientChecksum;
        var sw = Stopwatch.StartNew();

        _logger.LogDebug("Processing complete job for {UploadId}", uploadId);

        var session = await _repo.GetAsync(uploadId, ct);
        if (session is null)
        {
            _logger.LogWarning("Complete job for unknown session {UploadId}; skipping", uploadId);
            return;
        }

        if (session.Status == UploadStatus.Completed)
        {
            _logger.LogInformation("Session {UploadId} already Completed; skipping job", uploadId);
            return;
        }

        if (session.Status != UploadStatus.Completing)
        {
            _logger.LogWarning(
                "Session {UploadId} is in status {Status}, expected Completing; skipping job",
                uploadId, session.Status);
            return;
        }

        var (missing, bytesOnDisk) = await _storage.VerifyChunksParallelAsync(
            uploadId, session.TotalChunks, ct);

        if (missing.Count > 0)
        {
            await _repo.TryFailCompleteAsync(uploadId, session.Checksum, ct);
            _sessionCache.Remove(uploadId);
            _metrics.RecordFailed();
            var sample = missing.OrderBy(x => x).Take(20).ToArray();
            _logger.LogWarning(
                "Complete job {UploadId}: missing chunks (sample) [{Sample}]",
                uploadId, string.Join(", ", sample));
            _audit.UploadFailed(uploadId, session.FileName, "missing_chunks", session.ClientIp);
            await SafePublishFailedAsync(session, "missing_chunks", ct);
            return;
        }

        if (bytesOnDisk != session.TotalSize)
        {
            await _repo.TryFailCompleteAsync(uploadId, session.Checksum, ct);
            _sessionCache.Remove(uploadId);
            _metrics.RecordFailed();
            _logger.LogWarning(
                "Complete job {UploadId}: size mismatch expected={Expected} got={Got}",
                uploadId, session.TotalSize, bytesOnDisk);
            _audit.UploadFailed(uploadId, session.FileName, "size_mismatch", session.ClientIp);
            await SafePublishFailedAsync(session, "size_mismatch", ct);
            return;
        }

        var expectedChecksum = NormalizeChecksum(checksum) ?? session.Checksum;

        // Two-signature dedup: hash the parts before writing anything; a duplicate stores nothing.
        var signatures = job.Signatures;
        if (_options.DeduplicateOnComplete && _storage is FileSystemStorage fileSystem)
        {
            try
            {
                signatures ??= await fileSystem.ComputePartSignaturesAsync(uploadId, session.TotalChunks, ct);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Retrying signature pass for upload {UploadId} on recovery", uploadId);
                return;
            }

            if (SignatureMatchesClaim(signatures.Value, expectedChecksum) &&
                await FindDuplicateAsync(signatures.Value, ct) is { } existing)
            {
                if (await FinishAsDuplicateAsync(session, existing, signatures.Value, ct) is not null)
                    _metrics.RecordCompleteJobDuration(sw.Elapsed.TotalMilliseconds);
                return;
            }
        }

        // Already hashed by the signature pass: the merge only has to copy (and compress).
        var computeHash = signatures is null && (_options.AlwaysComputeFullChecksum || expectedChecksum is not null);

        string finalPath;
        string actualChecksum;
        bool signatureMatches;
        try
        {
            (finalPath, actualChecksum) = await _storage.MergeAsync(
                uploadId,
                session.FileName,
                session.TotalChunks,
                session.TotalSize,
                session.ChunkSize,
                computeHash,
                ct);
            if (signatures is { } known)
                actualChecksum = known.Sha256;
            signatureMatches = await HasExpectedSignatureAsync(session.FileName, finalPath, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (_storage is FileSystemStorage && ex is IOException)
        {
            // Parts survive transient storage errors so a later recovery pass can retry.
            _logger.LogWarning(ex, "Retrying merge for upload {UploadId} on recovery", uploadId);
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Merge failed for upload {UploadId}", uploadId);
            await _repo.TryFailCompleteAsync(uploadId, session.Checksum, ct);
            _sessionCache.Remove(uploadId);
            _metrics.RecordFailed();
            _audit.UploadFailed(uploadId, session.FileName, "merge_failed", session.ClientIp);
            await SafePublishFailedAsync(session, "merge_failed", ct);
            return;
        }

        var checksumMatches = expectedChecksum is null || string.IsNullOrEmpty(actualChecksum) ||
            string.Equals(actualChecksum, expectedChecksum, StringComparison.OrdinalIgnoreCase);
        if (!checksumMatches || !signatureMatches)
        {
            var reason = checksumMatches ? "signature_mismatch" : "checksum_mismatch";
            _logger.LogWarning("Final content rejected for upload {UploadId}: {Reason}", uploadId, reason);

            try { await _storage.DeleteFinalFileAsync(Path.GetFileName(finalPath), ct); }
            catch (Exception delEx) { _logger.LogWarning(delEx, "Failed to delete mismatched final for {UploadId}", uploadId); }

            await _repo.TryFailCompleteAsync(uploadId, actualChecksum, ct);
            _sessionCache.Remove(uploadId);
            _metrics.RecordFailed();
            _audit.UploadFailed(uploadId, session.FileName, reason, session.ClientIp);
            await SafePublishFailedAsync(session, reason, ct);
            return;
        }

        var finalName = Path.GetFileName(finalPath);
        var checksumToStore = !string.IsNullOrEmpty(actualChecksum)
            ? actualChecksum
            : expectedChecksum;

        string? fingerprintToStore = session.ContentFingerprint;
        try
        {
            var sampleBytes = _options.ContentSampleBytes > 0
                ? _options.ContentSampleBytes
                : ContentFingerprint.DefaultSampleBytes;
            // Through the storage so a compressed file is sampled from its original bytes.
            await using var content = await _storage.OpenFinalFileAsync(finalName, ct)
                ?? throw new FileNotFoundException("Final file missing", finalName);
            fingerprintToStore = await ContentFingerprint.ComputeFromStreamAsync(
                content, session.TotalSize, sampleBytes, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not compute content fingerprint for {UploadId}; keeping client value", uploadId);
        }

        var finished = await _repo.TryFinishCompleteAsync(
            uploadId, finalName, checksumToStore, fingerprintToStore, signatures?.Xxh128, ct: ct);
        if (!finished)
        {
            _logger.LogError(
                "CAS finish failed for {UploadId} after successful merge; manual check required. Path={Path}",
                uploadId, finalPath);
            return;
        }

        if (_storage is FileSystemStorage)
        {
            try { await _storage.DeleteTempFolderAsync(uploadId, CancellationToken.None); }
            catch (IOException ex) { _logger.LogWarning(ex, "Could not remove parts for {UploadId}", uploadId); }
        }

        _metrics.RecordCompleted(session.TotalSize);
        _sessionCache.Remove(uploadId);

        session.Status = UploadStatus.Completed;
        session.FinalFileName = finalName;
        session.Checksum = checksumToStore;
        session.ContentFingerprint = fingerprintToStore;
        session.ContentXxh128 = signatures?.Xxh128;
        session.CompletedAt = DateTime.UtcNow;

        _audit.UploadCompleted(
            session.Id, session.FileName, finalName, session.TotalSize, session.ClientIp);

        _logger.LogInformation(
            "Upload completed {UploadId} → {FinalFileName} (hash={HashMode}, clientExpected={HasExpected})",
            session.Id, finalName, computeHash ? "computed" : "skipped", expectedChecksum is not null);

        await SafePublishCompletedAsync(session, ct);
        _metrics.RecordCompleteJobDuration(sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>A client-declared SHA-256 (if any) must match before content is treated as known.</summary>
    private static bool SignatureMatchesClaim(PartSignatures signatures, string? expectedSha256) =>
        expectedSha256 is null || string.Equals(signatures.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A Completed upload with the same size, SHA-256 and XXH128 whose stored file still exists.
    /// Both digests are computed by this server from the received bytes; nothing the client claims is trusted.
    /// </summary>
    private async Task<UploadSession?> FindDuplicateAsync(PartSignatures signatures, CancellationToken ct)
    {
        var hit = await _repo.FindCompletedBySignaturesAsync(signatures.Sha256, signatures.Xxh128, signatures.Length, ct);
        if (hit?.FinalFileName is null)
            return null;
        if (await _storage.FinalObjectExistsAsync(hit.FinalFileName, hit.TotalSize, ct))
            return hit;

        _logger.LogWarning(
            "Duplicate match {ExistingId} has no stored file ({File}); storing this upload normally",
            hit.Id, hit.FinalFileName);
        return null;
    }

    /// <summary>
    /// Completes <paramref name="session"/> as a pointer to the stored file of <paramref name="existing"/>,
    /// deletes the received parts, and returns the id of the upload that owns the file
    /// (null if another node finished this session first).
    /// </summary>
    private async Task<Guid?> FinishAsDuplicateAsync(
        UploadSession session, UploadSession existing, PartSignatures signatures, CancellationToken ct)
    {
        var originalId = existing.DuplicateOfId ?? existing.Id;
        var finalName = existing.FinalFileName!;
        var finished = await _repo.TryFinishCompleteAsync(
            session.Id, finalName, signatures.Sha256, existing.ContentFingerprint,
            signatures.Xxh128, originalId, ct);
        if (!finished)
            return null;

        try { await _storage.DeleteTempFolderAsync(session.Id, CancellationToken.None); }
        catch (IOException ex) { _logger.LogWarning(ex, "Could not remove parts for {UploadId}", session.Id); }

        _sessionCache.Remove(session.Id);
        _metrics.RecordCompleted(session.TotalSize);

        session.Status = UploadStatus.Completed;
        session.FinalFileName = finalName;
        session.Checksum = signatures.Sha256;
        session.ContentXxh128 = signatures.Xxh128;
        session.ContentFingerprint = existing.ContentFingerprint;
        session.DuplicateOfId = originalId;
        session.CompletedAt = DateTime.UtcNow;

        _audit.UploadCompleted(session.Id, session.FileName, finalName, session.TotalSize, session.ClientIp);
        _logger.LogInformation(
            "Upload {UploadId} is a duplicate of {ExistingId} (size={Size}, sha256={Sha256}, xxh128={Xxh128}); nothing stored",
            session.Id, originalId, session.TotalSize, signatures.Sha256, signatures.Xxh128);

        await SafePublishCompletedAsync(session, ct);
        return originalId;
    }

    private async Task<bool> HasExpectedSignatureAsync(string fileName, string finalPath, CancellationToken ct)
    {
        var signature = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => new byte[] { 0x89, 0x50, 0x4E, 0x47 },
            ".jpg" or ".jpeg" => new byte[] { 0xFF, 0xD8, 0xFF },
            ".pdf" => "%PDF"u8.ToArray(),
            ".glb" => "glTF"u8.ToArray(),
            _ => null
        };
        if (signature is null)
            return true;

        await using var file = await _storage.OpenFinalFileAsync(Path.GetFileName(finalPath), ct);
        if (file is null)
            return false;

        var header = new byte[signature.Length];
        var read = await file.ReadAtLeastAsync(header, header.Length, false, ct);
        return read == header.Length && header.AsSpan().SequenceEqual(signature);
    }

    public async Task AbortAsync(Guid uploadId, CancellationToken ct = default)
    {
        _sessionCache.Remove(uploadId);

        var session = await _repo.GetAsync(uploadId, ct)
                     ?? throw new InvalidOperationException($"Upload session {uploadId} not found");

        if (session.Status is UploadStatus.Completed or UploadStatus.Aborted or UploadStatus.Expired)
            return;

        if (session.Status == UploadStatus.Completing)
            throw new InvalidOperationException("Cannot abort while complete/merge is in progress.");

        if (session.Status == UploadStatus.Failed)
            return;

        var won = await _repo.TryAbortAsync(uploadId, ct);
        if (!won)
        {
            session = await _repo.GetAsync(uploadId, ct);
            if (session is null || session.Status is UploadStatus.Aborted or UploadStatus.Completed
                or UploadStatus.Expired or UploadStatus.Failed)
                return;

            if (session.Status == UploadStatus.Completing)
                throw new InvalidOperationException("Cannot abort while complete/merge is in progress.");

            throw new InvalidOperationException($"Cannot abort session in status {session.Status}");
        }

        await _storage.DeleteTempFolderAsync(uploadId, ct);
        _sessionCache.Remove(uploadId);
        _metrics.RecordAborted();

        _audit.UploadAborted(uploadId, session.FileName, session.ClientIp);
        _logger.LogInformation("Upload aborted {UploadId}", uploadId);

        try
        {
            await _events.PublishAbortedAsync(new UploadAbortedEvent(
                session.Id,
                session.FileName,
                session.ClientIp,
                DateTime.UtcNow), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish UploadAborted for {UploadId}", uploadId);
        }
    }

    public async Task<UploadSession?> GetStatusAsync(Guid uploadId, CancellationToken ct = default)
    {
        var session = await _repo.GetAsync(uploadId, ct);
        if (session is not null)
            _sessionCache.Set(session);
        return session;
    }

    public Task<UploadSessionHead?> GetHeadAsync(Guid uploadId, CancellationToken ct = default) =>
        _repo.GetHeadAsync(uploadId, ct);

    private async Task EnforceQuotaAsync(long totalSize, string? clientIp, CancellationToken ct)
    {
        if (_options.MaxTotalStoredBytes > 0)
        {
            var completed = await _repo.SumCompletedBytesAsync(ct);
            var pending = await _repo.SumActivePendingBytesAsync(ct);
            var used = completed + pending;
            if (used + totalSize > _options.MaxTotalStoredBytes)
            {
                var reason =
                    $"Global storage quota exceeded. Used≈{used} bytes, limit={_options.MaxTotalStoredBytes}, requested={totalSize}.";
                _audit.QuotaRejected(clientIp, reason, totalSize);
                throw new InvalidOperationException(reason);
            }
        }

        if (_options.MaxStoredBytesPerIp > 0 && !string.IsNullOrWhiteSpace(clientIp))
        {
            var completedIp = await _repo.SumCompletedBytesByIpAsync(clientIp, ct);
            var pendingIp = await _repo.SumActivePendingBytesByIpAsync(clientIp, ct);
            var usedIp = completedIp + pendingIp;
            if (usedIp + totalSize > _options.MaxStoredBytesPerIp)
            {
                var reason =
                    $"Per-IP storage quota exceeded. Used≈{usedIp} bytes, limit={_options.MaxStoredBytesPerIp}, requested={totalSize}.";
                _audit.QuotaRejected(clientIp, reason, totalSize);
                throw new InvalidOperationException(reason);
            }
        }
    }

    private async Task<UploadSession?> GetSessionHotAsync(Guid uploadId, CancellationToken ct)
    {
        if (_sessionCache.TryGet(uploadId, out var cached) &&
            cached.Status == UploadStatus.Pending &&
            !cached.IsExpired())
        {
            return cached;
        }

        var session = await _repo.GetAsync(uploadId, ct);
        if (session is not null)
            _sessionCache.Set(session);

        return session;
    }

    private async Task SafePublishCompletedAsync(UploadSession session, CancellationToken ct)
    {
        try
        {
            await _events.PublishCompletedAsync(new UploadCompletedEvent(
                session.Id,
                session.FileName,
                session.FinalFileName ?? session.FileName,
                session.TotalSize,
                session.ContentType,
                session.Checksum,
                session.ClientIp,
                session.CompletedAt ?? DateTime.UtcNow), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish UploadCompleted for {UploadId}", session.Id);
        }
    }

    private async Task SafePublishFailedAsync(UploadSession session, string reason, CancellationToken ct)
    {
        try
        {
            await _events.PublishFailedAsync(new UploadFailedEvent(
                session.Id,
                session.FileName,
                reason,
                session.ClientIp,
                DateTime.UtcNow), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish UploadFailed for {UploadId}", session.Id);
        }
    }

    private void ValidateFileSize(long totalSize)
    {
        if (_options.MaxFileSizeBytes > 0 && totalSize > _options.MaxFileSizeBytes)
        {
            throw new ArgumentException(
                $"File size {totalSize} exceeds maximum allowed {_options.MaxFileSizeBytes} bytes.");
        }
    }

    private void ValidateChunkSize(int chunkSize)
    {
        if (_options.MaxChunkSizeBytes > 0 && chunkSize > _options.MaxChunkSizeBytes)
        {
            throw new ArgumentException(
                $"Chunk size {chunkSize} exceeds maximum allowed {_options.MaxChunkSizeBytes} bytes.");
        }
    }

    private void ValidateExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();

        if (string.IsNullOrEmpty(ext))
        {
            if (_options.AllowedExtensions is { Length: > 0 })
                throw new ArgumentException("Files without extension are not allowed.");
            return;
        }

        var blocked = _options.BlockedExtensions ?? [];
        if (blocked.Any(b => string.Equals(b.TrimStart('.'), ext, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"File extension '.{ext}' is blocked.");

        var allowed = _options.AllowedExtensions ?? [];
        if (allowed.Length > 0 &&
            !allowed.Any(a => string.Equals(a.TrimStart('.'), ext, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"File extension '.{ext}' is not in the allowed list.");
    }

    private static string? NormalizeChecksum(string? checksum)
    {
        if (string.IsNullOrWhiteSpace(checksum))
            return null;

        var normalized = checksum.Trim().ToLowerInvariant();

        if (normalized.StartsWith("sha256:"))
            normalized = normalized["sha256:".Length..];

        if (normalized.Length != 64 || !normalized.All(Uri.IsHexDigit))
            throw new ArgumentException("checksum must be a 64-character hex SHA-256 string", nameof(checksum));

        return normalized;
    }
}
