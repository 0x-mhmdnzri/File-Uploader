using WebApi.Metrics;
using System.Diagnostics;
using System.IO.Pipelines;
using System.IO.Hashing;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using WebApi.Domain;
using WebApi.Infrastructure;
using WebApi.Interfaces;
using WebApi.Storages;

namespace WebApi.Controllers;

[ApiController]
[Route("api/uploads")]
public class UploadController : ControllerBase
{
    // Read-only after construction, so one instance is safe to share across requests.
    private static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider ContentTypes = new();

    private readonly IUploadService _service;
    private readonly IUploadMetrics? _metrics;
    private readonly IFileStorage _storage;
    private readonly StorageOptions _options;

    public UploadController(
        IUploadService service,
        IFileStorage storage,
        IOptions<StorageOptions> options,
        IUploadMetrics? metrics = null)
    {
        _service = service;
        _storage = storage;
        _options = options.Value;
        _metrics = metrics;
    }

    /// <summary>
    /// Start upload or return existing content when SHA-256 + size already Completed on shared store.
    /// </summary>
    [HttpPost("initiate")]
    public async Task<IActionResult> Initiate(
        [FromForm] string fileName,
        [FromForm] long totalSize,
        [FromForm] int chunkSize = 16_777_216,
        [FromForm] string? contentType = null,
        [FromForm] string? checksum = null,
        [FromForm] string? contentFingerprint = null,
        CancellationToken ct = default)
    {
        try
        {
            var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();

            var result = await _service.InitiateAsync(
                fileName, totalSize, chunkSize, contentType, checksum, contentFingerprint, clientIp, ct);

            var session = result.Session;

            if (result.AlreadyExists)
            {
                return Ok(new
                {
                    alreadyExists = true,
                    uploadId = session.Id,
                    existingUploadId = session.DuplicateOfId ?? session.Id,
                    path = result.ExistingPath ?? session.FinalFileName,
                    fileName = session.FileName,
                    finalFileName = session.FinalFileName,
                    totalSize = session.TotalSize,
                    checksum = session.Checksum,
                    contentFingerprint = session.ContentFingerprint,
                    status = session.Status.ToString(),
                    message = "Identical content already stored; no upload required."
                });
            }

            return Ok(new
            {
                alreadyExists = false,
                uploadId = session.Id,
                chunkSize = session.ChunkSize,
                totalChunks = session.TotalChunks,
                expiresAt = session.ExpiresAt,
                requireChunkCrc32 = _options.RequireChunkCrc32,
                requireChunkSha256 = _options.RequireChunkSha256
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    [HttpPut("{uploadId:guid}/chunk/{index:int}")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> UploadChunk(
        [FromRoute] Guid uploadId,
        [FromRoute] int index,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var expectedSize = await _service.EnsureCanAcceptChunkAsync(uploadId, index, ct);

            if (await _storage.ChunkExistsAsync(uploadId, index))
            {
                await _service.MarkChunkReceivedAsync(uploadId, index, ct);
                _metrics?.RecordChunkPutDuration(sw.Elapsed.TotalMilliseconds);
                return Ok(new { idempotent = true, chunkIndex = index });
            }

            var encoding = Request.Headers.ContentEncoding.ToString();
            await using var decoded = ChunkDecompression.Wrap(Request.Body, encoding);

            var expectedCrc = Request.Headers["X-Chunk-CRC32"].ToString();
            var expectedSha = Request.Headers["X-Chunk-SHA256"].ToString();

            if (_options.RequireChunkCrc32 && string.IsNullOrWhiteSpace(expectedCrc))
                return BadRequest(new { error = "X-Chunk-CRC32 header is required." });

            if (_options.RequireChunkSha256 && string.IsNullOrWhiteSpace(expectedSha))
                return BadRequest(new { error = "X-Chunk-SHA256 header is required." });

            var needCrc = !string.IsNullOrWhiteSpace(expectedCrc) || _options.RequireChunkCrc32;
            var needSha = !string.IsNullOrWhiteSpace(expectedSha) || _options.RequireChunkSha256;

            Crc32? crc = needCrc ? new Crc32() : null;
            using var sha = needSha ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

            // Digests stay on the stack; hex strings are built only for the mismatch message.
            void ValidateChecksum()
            {
                if (crc is not null)
                {
                    Span<byte> actual = stackalloc byte[4];
                    crc.GetCurrentHash(actual);
                    if (!ChunkCrc32.HexEquals(ChunkCrc32.TrimPrefix(expectedCrc, "0x"), actual))
                        throw new InvalidOperationException(
                            $"Chunk CRC32 mismatch. Expected {expectedCrc}, got {Convert.ToHexStringLower(actual)}.");
                }

                if (sha is not null)
                {
                    Span<byte> actual = stackalloc byte[32];
                    sha.GetHashAndReset(actual);
                    var expected = ChunkCrc32.TrimPrefix(expectedSha, "sha256:");
                    if (!ChunkCrc32.HexEquals(expected, actual))
                        throw new InvalidOperationException(
                            $"Chunk SHA-256 mismatch. Expected {expected.ToString().ToLowerInvariant()}, got {Convert.ToHexStringLower(actual)}.");
                }
            }

            await using var tee = needCrc || needSha ? new TeeReadStream(decoded, mem =>
            {
                crc?.Append(mem.Span);
                sha?.AppendData(mem.Span);
            }) : null;

            var wroteChunk = true;
            if (_storage is FileSystemStorage fileSystem)
            {
                // Checksums are validated before the part becomes visible to status or merge.
                wroteChunk = await fileSystem.PublishChunkAsync(uploadId, index, tee ?? decoded, expectedSize, ValidateChecksum, ct);
            }
            else if (tee is null && string.IsNullOrWhiteSpace(encoding))
            {
                // Fast path: no decompression / integrity tee required ? use PipeReader (perf 2.1)
                // Note: when Content-Encoding is present we already went through the Stream path above.
                await _storage.SaveChunkAsync(uploadId, index, Request.BodyReader, ct);
            }
            else
            {
                await _storage.SaveChunkAsync(uploadId, index, tee ?? decoded, ct);
                try
                {
                    ValidateChecksum();
                }
                catch (InvalidOperationException)
                {
                    await _storage.DeleteChunkAsync(uploadId, index, ct);
                    throw;
                }
            }

            await _service.MarkChunkReceivedAsync(uploadId, index, ct);
            _metrics?.RecordChunkPutDuration(sw.Elapsed.TotalMilliseconds);
            return Ok(new { idempotent = !wroteChunk, chunkIndex = index });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(new { error = $"Invalid compressed chunk: {ex.Message}" });
        }
    }

    [HttpPost("{uploadId:guid}/complete")]
    public async Task<IActionResult> Complete(
        [FromRoute] Guid uploadId,
        [FromForm] string? checksum = null,
        CancellationToken ct = default)
    {
        if (checksum is null && Request.HasJsonContentType())
        {
            try
            {
                var body = await Request.ReadFromJsonAsync<CompleteRequest>(cancellationToken: ct);
                checksum = body?.Checksum;
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            var result = await _service.CompleteAsync(uploadId, checksum, ct);
            if (result.AcceptedForBackground)
            {
                // 202 + Location so clients can poll /status while merge+hash runs (perf 1.4)
                return AcceptedAtAction(
                    nameof(Status),
                    new { uploadId },
                    new { status = result.Status, message = "Merge and integrity check accepted; poll status." });
            }
            if (result.ExistingUploadId is { } existingId)
            {
                // Identical bytes (same size, SHA-256 and XXH128) were already stored: nothing was written.
                return Ok(new
                {
                    uploadId,
                    status = result.Status,
                    duplicate = true,
                    existingUploadId = existingId,
                    path = result.FinalPath,
                    message = "Identical content already stored; completed without storing a new copy."
                });
            }

            return Ok(new { uploadId, path = result.FinalPath, status = result.Status, duplicate = false });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("{uploadId:guid}")]
    public async Task<IActionResult> Abort(
        [FromRoute] Guid uploadId,
        CancellationToken ct = default)
    {
        try
        {
            await _service.AbortAsync(uploadId, ct);
            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpGet("{uploadId:guid}/status")]
    public async Task<IActionResult> Status(
        [FromRoute] Guid uploadId,
        CancellationToken ct = default)
    {
        var session = await _service.GetStatusAsync(uploadId, ct);
        if (session is null)
            return NotFound();

        var head = UploadSessionHead.From(session);
        EntityTagHeaderValue etag;

        // Only Pending sessions gain parts, so other states validate without listing storage.
        if (head.Status != UploadStatus.Pending)
        {
            etag = StatusETag(head, receivedCount: null);
            SetStatusHeaders(head, etag, receivedCount: null);
            if (IsNotModified(etag, lastModified: null))
                return StatusCode(StatusCodes.Status304NotModified);
        }

        var onDisk = await _storage.GetExistingChunkIndexesAsync(uploadId, ct);
        var received = onDisk.ToArray();
        Array.Sort(received);

        if (head.Status == UploadStatus.Pending)
        {
            etag = StatusETag(head, received.Length);
            SetStatusHeaders(head, etag, received.Length);
            if (IsNotModified(etag, lastModified: null))
                return StatusCode(StatusCodes.Status304NotModified);
        }

        return Ok(new
        {
            session.Id,
            session.FileName,
            session.FinalFileName,
            session.TotalSize,
            session.ChunkSize,
            session.TotalChunks,
            status = session.Status.ToString(),
            received,
            receivedCount = received.Length,
            session.Checksum,
            signatures = session.Status == UploadStatus.Completed
                ? new { sha256 = session.Checksum, xxh128 = session.ContentXxh128 }
                : null,
            duplicateOf = session.DuplicateOfId,
            session.CreatedAt,
            session.CompletedAt,
            session.ExpiresAt,
            isExpired = session.IsExpired()
        });
    }

    /// <summary>
    /// Status headers only: one projected row read, no JSON body. Storage is listed only while
    /// Pending (for X-Upload-Received-Count and the ETag). Poll this while the server merges.
    /// </summary>
    [HttpHead("{uploadId:guid}/status")]
    public async Task<IActionResult> StatusHead(
        [FromRoute] Guid uploadId,
        CancellationToken ct = default)
    {
        var head = await _service.GetHeadAsync(uploadId, ct);
        if (head is null)
            return NotFound();

        int? receivedCount = head.Status == UploadStatus.Pending
            ? (await _storage.GetExistingChunkIndexesAsync(uploadId, ct)).Count
            : null;

        var etag = StatusETag(head, receivedCount);
        SetStatusHeaders(head, etag, receivedCount);
        return IsNotModified(etag, lastModified: null)
            ? StatusCode(StatusCodes.Status304NotModified)
            : Ok();
    }

    [HttpGet("{uploadId:guid}/content")]
    public Task<IActionResult> Content([FromRoute] Guid uploadId, CancellationToken ct = default) =>
        ServeContentAsync(uploadId, headOnly: false, ct);

    /// <summary>Size, type and validators of the final file without opening it.</summary>
    [HttpHead("{uploadId:guid}/content")]
    public Task<IActionResult> ContentHead([FromRoute] Guid uploadId, CancellationToken ct = default) =>
        ServeContentAsync(uploadId, headOnly: true, ct);

    private async Task<IActionResult> ServeContentAsync(Guid uploadId, bool headOnly, CancellationToken ct)
    {
        var head = await _service.GetHeadAsync(uploadId, ct);
        if (head?.Status != UploadStatus.Completed || string.IsNullOrEmpty(head.FinalFileName))
            return NotFound();

        // Completed content never changes, so its SHA-256 (or the upload id) is a strong validator.
        var etag = new EntityTagHeaderValue(
            $"\"{(string.IsNullOrEmpty(head.Checksum) ? uploadId.ToString("N") : head.Checksum)}\"");
        DateTimeOffset? lastModified = head.CompletedAt is { } completed
            ? new DateTimeOffset(DateTime.SpecifyKind(completed, DateTimeKind.Utc)) // SQLite returns Kind=Unspecified
            : null;
        ContentTypes.TryGetContentType(FileSystemStorage.OriginalName(head.FinalFileName), out var mediaType);
        mediaType ??= "application/octet-stream";

        Response.Headers.ETag = etag.ToString();
        if (lastModified is { } lm)
            Response.GetTypedHeaders().LastModified = lm;
        Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        Response.Headers.AcceptRanges = "bytes";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "sandbox";

        // Answer revalidation before touching storage.
        if (IsNotModified(etag, lastModified))
            return StatusCode(StatusCodes.Status304NotModified);

        if (headOnly)
        {
            Response.ContentType = mediaType;
            Response.ContentLength = head.TotalSize;
            return new EmptyResult();
        }

        var stream = await _storage.OpenFinalFileAsync(head.FinalFileName, ct);
        if (stream is null)
            return NotFound();

        // Range / If-Range give resumable downloads (206) instead of re-sending the whole file.
        return File(stream, mediaType, lastModified, etag, enableRangeProcessing: true);
    }

    private static EntityTagHeaderValue StatusETag(UploadSessionHead head, int? receivedCount)
    {
        // Every status transition bumps Version; while Pending the part count is what changes.
        var tag = receivedCount is int count ? $"p{head.Version}.{count}" : $"s{head.Version}";
        return new EntityTagHeaderValue($"\"{tag}.{(head.IsExpired() ? 1 : 0)}\"", isWeak: true);
    }

    private void SetStatusHeaders(UploadSessionHead head, EntityTagHeaderValue etag, int? receivedCount)
    {
        Response.Headers.ETag = etag.ToString();
        Response.Headers.CacheControl = "no-cache"; // store, but revalidate every time
        Response.Headers["X-Upload-Status"] = head.Status.ToString();
        if (receivedCount is int count)
            Response.Headers["X-Upload-Received-Count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private bool IsNotModified(EntityTagHeaderValue etag, DateTimeOffset? lastModified)
    {
        var request = Request.GetTypedHeaders();
        // If-None-Match wins over If-Modified-Since (RFC 9110 §13.1.3); GET/HEAD use weak comparison.
        if (request.IfNoneMatch is { Count: > 0 } candidates)
            return candidates.Any(c => c.Equals(EntityTagHeaderValue.Any) || c.Compare(etag, useStrongComparison: false));

        if (lastModified is { } lm && request.IfModifiedSince is { } since)
            return lm.AddTicks(-(lm.Ticks % TimeSpan.TicksPerSecond)) <= since;

        return false;
    }

    private sealed class CompleteRequest
    {
        public string? Checksum { get; set; }
    }
}
