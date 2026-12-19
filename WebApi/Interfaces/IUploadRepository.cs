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

    /// <summary>
    /// A Completed upload with this size and both server-computed signatures, preferring an original
    /// (not itself a duplicate). Null when none.
    /// </summary>
    Task<UploadSession?> FindCompletedBySignaturesAsync(
        string sha256Hex,
        string xxh128Hex,
        long totalSize,
        CancellationToken ct = default);

    /// <summary>Completed uploads whose stored file is not compressed yet (oldest first).</summary>
    Task<IReadOnlyList<UploadSession>> GetUncompressedCompletedAsync(int limit, CancellationToken ct = default);

    /// <summary>Points every row that uses <paramref name="oldName"/> (originals and duplicates) at <paramref name="newName"/>.</summary>
    Task<int> ReplaceFinalFileNameAsync(string oldName, string newName, CancellationToken ct = default);

    /// <summary>True when any row still names this stored file.</summary>
    Task<bool> IsFinalFileReferencedAsync(string finalFileName, CancellationToken ct = default);

    Task<int> CountActivePendingByIpAsync(string clientIp, CancellationToken ct = default);

    /// <summary>Bytes of Completed uploads that own a stored file (duplicates store nothing).</summary>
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
        string? contentXxh128 = null,
        Guid? duplicateOfId = null,
        CancellationToken ct = default);

    Task<bool> TryFailCompleteAsync(Guid id, string? checksum, CancellationToken ct = default);

    Task<bool> TryClaimExpiredAsync(Guid id, CancellationToken ct = default);

    Task<bool> TryAbortAsync(Guid id, CancellationToken ct = default);
}
