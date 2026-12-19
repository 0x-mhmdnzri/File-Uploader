using WebApi.Storages;

namespace WebApi.Services;

/// <summary>
/// Job enqueued after a node wins the Complete CAS lease.
/// Processed by <see cref="CompleteBackgroundService"/>.
/// </summary>
/// <param name="Signatures">
/// Part signatures already computed by the complete request (inline dedup check), so the job does not
/// hash the parts again. Null for recovered jobs.
/// </param>
public sealed record CompleteJob(
    Guid UploadId,
    string? ClientChecksum,
    DateTimeOffset EnqueuedAt,
    PartSignatures? Signatures = null);
