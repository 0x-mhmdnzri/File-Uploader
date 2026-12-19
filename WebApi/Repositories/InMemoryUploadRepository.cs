using System.Collections.Concurrent;
using WebApi.Domain;
using WebApi.Interfaces;

namespace WebApi.Repositories;

public class InMemoryUploadRepository : IUploadRepository
{
    private readonly ConcurrentDictionary<Guid, UploadSession> _store = new();
    private readonly object _gate = new();

    public Task AddAsync(UploadSession session, CancellationToken cancellationToken = default)
    {
        session.Version = 0;
        _store[session.Id] = Clone(session);
        return Task.CompletedTask;
    }

    public Task<UploadSession?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!_store.TryGetValue(id, out var session))
            return Task.FromResult<UploadSession?>(null);

        return Task.FromResult<UploadSession?>(Clone(session));
    }

    public Task UpdateAsync(UploadSession session, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(session.Id, out var current))
                throw new InvalidOperationException($"Session {session.Id} not found");

            if (current.Version != session.Version)
                throw new InvalidOperationException("Session version conflict.");

            var next = Clone(session);
            next.Version = current.Version + 1;
            _store[session.Id] = next;
            session.Version = next.Version;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(UploadSession session, CancellationToken cancellationToken = default)
    {
        _store.TryRemove(session.Id, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UploadSession>> GetExpiredPendingAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var expired = _store.Values
            .Where(s => (s.Status == UploadStatus.Pending || s.Status == UploadStatus.Completing)
                        && s.ExpiresAt <= now)
            .Select(Clone)
            .ToList();

        return Task.FromResult<IReadOnlyList<UploadSession>>(expired);
    }

    public Task<IReadOnlyList<Guid>> GetCompletingIdsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>(_store.Values
            .Where(x => x.Status == UploadStatus.Completing && !x.IsExpired())
            .Select(x => x.Id).ToArray());

    public Task<UploadSession?> FindCompletedByContentAsync(
        string checksumSha256Hex,
        long totalSize,
        CancellationToken ct = default)
    {
        var hash = checksumSha256Hex.Trim().ToLowerInvariant();
        if (hash.StartsWith("sha256:"))
            hash = hash["sha256:".Length..];

        var hit = _store.Values
            .Where(s => s.Status == UploadStatus.Completed
                        && s.TotalSize == totalSize
                        && string.Equals(s.Checksum, hash, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(s.FinalFileName))
            .OrderByDescending(s => s.CompletedAt)
            .Select(Clone)
            .FirstOrDefault();

        return Task.FromResult(hit);
    }

    public Task<UploadSession?> FindCompletedByFingerprintAsync(
        string contentFingerprintHex,
        long totalSize,
        CancellationToken ct = default)
    {
        var fp = contentFingerprintHex.Trim().ToLowerInvariant();
        if (fp.StartsWith("fp:"))
            fp = fp[3..];
        else if (fp.StartsWith("sample:"))
            fp = fp[7..];

        var hit = _store.Values
            .Where(s => s.Status == UploadStatus.Completed
                        && s.TotalSize == totalSize
                        && string.Equals(s.ContentFingerprint, fp, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(s.FinalFileName))
            .OrderByDescending(s => s.CompletedAt)
            .Select(Clone)
            .FirstOrDefault();

        return Task.FromResult(hit);
    }

    public Task<int> CountActivePendingByIpAsync(string clientIp, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var count = _store.Values.Count(s =>
            s.Status == UploadStatus.Pending &&
            s.ExpiresAt > now &&
            string.Equals(s.ClientIp, clientIp, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(count);
    }

    public Task<UploadSession?> FindCompletedBySignaturesAsync(
        string sha256Hex,
        string xxh128Hex,
        long totalSize,
        CancellationToken ct = default)
    {
        var hit = _store.Values
            .Where(s => s.Status == UploadStatus.Completed
                        && s.TotalSize == totalSize
                        && s.Checksum == sha256Hex
                        && s.ContentXxh128 == xxh128Hex
                        && s.FinalFileName is not null)
            .OrderBy(s => s.DuplicateOfId is null ? 0 : 1)
            .ThenBy(s => s.CompletedAt)
            .FirstOrDefault();
        return Task.FromResult(hit is null ? null : Clone(hit));
    }

    public Task<IReadOnlyList<UploadSession>> GetUncompressedCompletedAsync(int limit, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<UploadSession>>(_store.Values
            .Where(s => s.Status == UploadStatus.Completed && s.FinalFileName is not null
                        && !s.FinalFileName.EndsWith(".cmpz", StringComparison.Ordinal))
            .OrderBy(s => s.CompletedAt)
            .Take(limit)
            .Select(Clone)
            .ToList());

    public Task<int> ReplaceFinalFileNameAsync(string oldName, string newName, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var count = 0;
            foreach (var s in _store.Values.Where(s => s.FinalFileName == oldName).ToList())
            {
                var next = Clone(s);
                next.FinalFileName = newName;
                next.Version = s.Version + 1;
                _store[s.Id] = next;
                count++;
            }

            return Task.FromResult(count);
        }
    }

    public Task<bool> IsFinalFileReferencedAsync(string finalFileName, CancellationToken ct = default) =>
        Task.FromResult(_store.Values.Any(s => s.FinalFileName == finalFileName));

    public Task<long> SumCompletedBytesAsync(CancellationToken cancellationToken = default)
    {
        var sum = _store.Values
            .Where(s => s.Status == UploadStatus.Completed && s.DuplicateOfId is null)
            .Sum(s => s.TotalSize);

        return Task.FromResult(sum);
    }

    public Task<long> SumCompletedBytesByIpAsync(string clientIp, CancellationToken cancellationToken = default)
    {
        var sum = _store.Values
            .Where(s => s.Status == UploadStatus.Completed && s.DuplicateOfId is null &&
                        string.Equals(s.ClientIp, clientIp, StringComparison.OrdinalIgnoreCase))
            .Sum(s => s.TotalSize);

        return Task.FromResult(sum);
    }

    public Task<long> SumActivePendingBytesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var sum = _store.Values
            .Where(s => (s.Status == UploadStatus.Pending || s.Status == UploadStatus.Completing)
                        && s.ExpiresAt > now)
            .Sum(s => s.TotalSize);

        return Task.FromResult(sum);
    }

    public Task<long> SumActivePendingBytesByIpAsync(string clientIp, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var sum = _store.Values
            .Where(s => (s.Status == UploadStatus.Pending || s.Status == UploadStatus.Completing)
                        && s.ExpiresAt > now &&
                        string.Equals(s.ClientIp, clientIp, StringComparison.OrdinalIgnoreCase))
            .Sum(s => s.TotalSize);

        return Task.FromResult(sum);
    }

    public Task<bool> TryBeginCompleteAsync(Guid id, CancellationToken cancellationToken = default, string? checksum = null)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(id, out var current))
                return Task.FromResult(false);

            if (current.Status != UploadStatus.Pending)
                return Task.FromResult(false);

            var next = Clone(current);
            next.Status = UploadStatus.Completing;
            next.Checksum = checksum ?? current.Checksum;
            next.Version = current.Version + 1;
            _store[id] = next;
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryFinishCompleteAsync(
        Guid id,
        string finalFileName,
        string? checksum,
        string? contentFingerprint = null,
        string? contentXxh128 = null,
        Guid? duplicateOfId = null,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(id, out var current))
                return Task.FromResult(false);

            if (current.Status != UploadStatus.Completing)
                return Task.FromResult(false);

            var next = Clone(current);
            next.Status = UploadStatus.Completed;
            next.FinalFileName = finalFileName;
            next.Checksum = checksum;
            next.ContentFingerprint = contentFingerprint ?? next.ContentFingerprint;
            next.ContentXxh128 = contentXxh128;
            next.DuplicateOfId = duplicateOfId;
            next.CompletedAt = DateTime.UtcNow;
            next.Version = current.Version + 1;
            _store[id] = next;
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryFailCompleteAsync(Guid id, string? checksum, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(id, out var current))
                return Task.FromResult(false);

            if (current.Status != UploadStatus.Completing)
                return Task.FromResult(false);

            var next = Clone(current);
            next.Status = UploadStatus.Failed;
            next.Checksum = checksum ?? next.Checksum;
            next.Version = current.Version + 1;
            _store[id] = next;
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryClaimExpiredAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(id, out var current))
                return Task.FromResult(false);

            var now = DateTime.UtcNow;
            if (current.Status is not (UploadStatus.Pending or UploadStatus.Completing))
                return Task.FromResult(false);

            if (current.ExpiresAt > now)
                return Task.FromResult(false);

            var next = Clone(current);
            next.Status = UploadStatus.Expired;
            next.Version = current.Version + 1;
            _store[id] = next;
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryAbortAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_store.TryGetValue(id, out var current))
                return Task.FromResult(false);

            if (current.Status != UploadStatus.Pending)
                return Task.FromResult(false);

            var next = Clone(current);
            next.Status = UploadStatus.Aborted;
            next.Version = current.Version + 1;
            _store[id] = next;
            return Task.FromResult(true);
        }
    }

    private static UploadSession Clone(UploadSession s) => new()
    {
        Id = s.Id,
        FileName = s.FileName,
        FinalFileName = s.FinalFileName,
        TotalSize = s.TotalSize,
        ChunkSize = s.ChunkSize,
        TotalChunks = s.TotalChunks,
        Status = s.Status,
        Version = s.Version,
        CreatedAt = s.CreatedAt,
        CompletedAt = s.CompletedAt,
        ExpiresAt = s.ExpiresAt,
        Checksum = s.Checksum,
        ContentFingerprint = s.ContentFingerprint,
        ContentXxh128 = s.ContentXxh128,
        DuplicateOfId = s.DuplicateOfId,
        ContentType = s.ContentType,
        ClientIp = s.ClientIp,
        ReceivedChunksCsv = s.ReceivedChunksCsv
    };
}
