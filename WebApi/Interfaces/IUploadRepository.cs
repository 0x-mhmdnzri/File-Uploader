using WebApi.Domain;

namespace WebApi.Interfaces;

public interface IUploadRepository
{
    Task AddAsync(UploadSession session, CancellationToken ct = default);
    Task<UploadSession?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Only the columns HTTP headers need. Stores that cannot project fall back to the full row.</summary>
    async Task<UploadSessionHead?> GetHeadAsync(Guid id, CancellationToken ct = default) =>
        await GetAsync(id, ct) is { } session ? UploadSessionHead.From(session) : null;
    Task UpdateAsync(UploadSession session, CancellationToken ct = default);
    Task DeleteAsync(UploadSession session, CancellationToken ct = default);

    Task<IReadOnlyList<UploadSession>> GetExpiredPendingAsync(CancellationToken ct = default);

    Task<IReadOnlyList<Guid>> GetCompletingIdsAsync(CancellationToken ct = default);

    Task<UploadSession?> FindCompletedByContentAsync(
        string checksumSha256Hex,
        long totalSize,
        CancellationToken ct = default);

    Task<UploadSession?> FindCompletedByFingerprintAsync(
        string contentFingerprintHex,
        long totalSize,
        CancellationToken ct = default);

    Task<int> CountActivePendingByIpAsync(string clientIp, CancellationToken ct = default);

    Task<long> SumCompletedBytesAsync(CancellationToken ct = default);
    Task<long> SumCompletedBytesByIpAsync(string clientIp, CancellationToken ct = default);
    Task<long> SumActivePendingBytesAsync(CancellationToken ct = default);
    Task<long> SumActivePendingBytesByIpAsync(string clientIp, CancellationToken ct = default);

    Task<bool> TryBeginCompleteAsync(Guid id, CancellationToken ct = default, string? checksum = null);

    Task<bool> TryFinishCompleteAsync(
        Guid id,
        string finalFileName,
        string? checksum,
        string? contentFingerprint = null,
        CancellationToken ct = default);

    Task<bool> TryFailCompleteAsync(Guid id, string? checksum, CancellationToken ct = default);

    Task<bool> TryClaimExpiredAsync(Guid id, CancellationToken ct = default);

    Task<bool> TryAbortAsync(Guid id, CancellationToken ct = default);
}
