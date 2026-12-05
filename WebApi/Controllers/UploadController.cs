using WebApi.Metrics;
using System.Diagnostics;
using System.IO.Pipelines;
using System.IO.Hashing;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using WebApi.Infrastructure;
using WebApi.Interfaces;
using WebApi.Storages;

namespace WebApi.Controllers;

[ApiController]
[Route("api/uploads")]
public class UploadController : ControllerBase
{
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
                    existingUploadId = session.Id,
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
            await _service.EnsureCanAcceptChunkAsync(uploadId, index, ct);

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

            if (needCrc || needSha)
            {
                Crc32? crc = needCrc ? new Crc32() : null;
                IncrementalHash? sha = needSha ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

                await using var tee = new TeeReadStream(decoded, mem =>
                {
                    if (crc is not null)
                        crc.Append(mem.Span);
                    if (sha is not null)
                        sha.AppendData(mem.Span);
                });

                await _storage.SaveChunkAsync(uploadId, index, tee, ct);

                if (crc is not null && !string.IsNullOrWhiteSpace(expectedCrc))
                {
                    var actualCrc = Convert.ToHexString(crc.GetCurrentHash()).ToLowerInvariant();
                    if (!ChunkCrc32.EqualsHex(expectedCrc, actualCrc))
                    {
                        await _storage.DeleteChunkAsync(uploadId, index, ct);
                        return BadRequest(new
                        {
                            error = $"Chunk CRC32 mismatch. Expected {expectedCrc}, got {actualCrc}."
                        });
                    }
                }

                if (sha is not null && !string.IsNullOrWhiteSpace(expectedSha))
                {
                    var actualSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    var exp = expectedSha.Trim().ToLowerInvariant();
                    if (exp.StartsWith("sha256:"))
                        exp = exp["sha256:".Length..];

                    if (!string.Equals(exp, actualSha, StringComparison.OrdinalIgnoreCase))
                    {
                        await _storage.DeleteChunkAsync(uploadId, index, ct);
                        return BadRequest(new
                        {
                            error = $"Chunk SHA-256 mismatch. Expected {exp}, got {actualSha}."
                        });
                    }
                }
            }
            else
            {
                // Fast path: no decompression / integrity tee required → use PipeReader (perf 2.1)
                // Note: when Content-Encoding is present we already went through the Stream path above.
                if (string.IsNullOrWhiteSpace(encoding))
                {
                    await _storage.SaveChunkAsync(uploadId, index, Request.BodyReader, ct);
                }
                else
                {
                    await _storage.SaveChunkAsync(uploadId, index, decoded, ct);
                }
            }

            await _service.MarkChunkReceivedAsync(uploadId, index, ct);
            _metrics?.RecordChunkPutDuration(sw.Elapsed.TotalMilliseconds);
            return Ok(new { idempotent = false, chunkIndex = index });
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
            return Ok(new { path = result.FinalPath, status = result.Status });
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

        var onDisk = await _storage.GetExistingChunkIndexesAsync(uploadId, ct);
        var received = onDisk.OrderBy(x => x).ToArray();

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
            session.CreatedAt,
            session.CompletedAt,
            session.ExpiresAt,
            isExpired = session.IsExpired()
        });
    }

    [HttpGet("{uploadId:guid}/content")]
    public async Task<IActionResult> Content([FromRoute] Guid uploadId, CancellationToken ct = default)
    {
        var session = await _service.GetStatusAsync(uploadId, ct);
        if (session?.Status != WebApi.Domain.UploadStatus.Completed || string.IsNullOrEmpty(session.FinalFileName))
            return NotFound();

        var stream = await _storage.OpenFinalFileAsync(session.FinalFileName, ct);
        if (stream is null)
            return NotFound();

        var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        types.TryGetContentType(session.FinalFileName, out var mediaType);
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "sandbox";
        Response.Headers.ContentLength = session.TotalSize;
        return File(stream, mediaType ?? "application/octet-stream");
    }

    private sealed class CompleteRequest
    {
        public string? Checksum { get; set; }
    }
}
