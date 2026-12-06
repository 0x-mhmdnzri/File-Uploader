using MongoDB.Bson;
using MongoDB.Driver;
using WebApi.Domain;
using WebApi.Interfaces;

namespace WebApi.Repositories;

public sealed class MongoUploadRepository(IMongoDatabase database) : IUploadRepository
{
    private static readonly FilterDefinitionBuilder<UploadSession> Filter = Builders<UploadSession>.Filter;
    private static readonly UpdateDefinitionBuilder<UploadSession> Update = Builders<UploadSession>.Update;
    private readonly IMongoCollection<UploadSession> _sessions = database.GetCollection<UploadSession>("uploadSessions");

    public async Task EnsureIndexesAsync(CancellationToken ct)
    {
        var key = Builders<UploadSession>.IndexKeys;
        await _sessions.Indexes.CreateManyAsync([
            new(key.Ascending(x => x.Status).Ascending(x => x.ExpiresAt)),
            new(key.Ascending(x => x.Status).Ascending(x => x.ClientIp).Ascending(x => x.ExpiresAt)),
            new(key.Ascending(x => x.Status).Ascending(x => x.Checksum).Ascending(x => x.TotalSize).Descending(x => x.CompletedAt)),
            new(key.Ascending(x => x.Status).Ascending(x => x.ContentFingerprint).Ascending(x => x.TotalSize).Descending(x => x.CompletedAt))
        ], ct);
    }

    public Task AddAsync(UploadSession session, CancellationToken ct = default)
    {
        session.Version = 0;
        return _sessions.InsertOneAsync(session, cancellationToken: ct);
    }

    public async Task<UploadSession?> GetAsync(Guid id, CancellationToken ct = default) =>
        await _sessions.Find(x => x.Id == id).FirstOrDefaultAsync(ct);

    public async Task UpdateAsync(UploadSession session, CancellationToken ct = default)
    {
        var version = session.Version;
        var update = Update
            .Set(x => x.FileName, session.FileName)
            .Set(x => x.FinalFileName, session.FinalFileName)
            .Set(x => x.TotalSize, session.TotalSize)
            .Set(x => x.ChunkSize, session.ChunkSize)
            .Set(x => x.TotalChunks, session.TotalChunks)
            .Set(x => x.Status, session.Status)
            .Set(x => x.CompletedAt, session.CompletedAt)
            .Set(x => x.ExpiresAt, session.ExpiresAt)
            .Set(x => x.Checksum, session.Checksum)
            .Set(x => x.ContentFingerprint, session.ContentFingerprint)
            .Set(x => x.ContentType, session.ContentType)
            .Set(x => x.ClientIp, session.ClientIp)
            .Set(x => x.ReceivedChunksCsv, session.ReceivedChunksCsv)
            .Inc(x => x.Version, 1);
        var result = await _sessions.UpdateOneAsync(x => x.Id == session.Id && x.Version == version,
            update, cancellationToken: ct);
        if (result.MatchedCount != 1)
            throw new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("Session missing or version conflict.");
        session.Version = version + 1;
    }

    public Task DeleteAsync(UploadSession session, CancellationToken ct = default) =>
        _sessions.DeleteOneAsync(x => x.Id == session.Id && x.Version == session.Version, ct);

    private static FilterDefinition<UploadSession> InProgress =>
        Filter.In(x => x.Status, [UploadStatus.Pending, UploadStatus.Completing]);

    private static FilterDefinition<UploadSession> Completed => Filter.Eq(x => x.Status, UploadStatus.Completed);

    public async Task<IReadOnlyList<UploadSession>> GetExpiredPendingAsync(CancellationToken ct = default) =>
        await _sessions.Find(InProgress & Filter.Lte(x => x.ExpiresAt, DateTime.UtcNow)).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetCompletingIdsAsync(CancellationToken ct = default) =>
        await _sessions.Find(Filter.Eq(x => x.Status, UploadStatus.Completing) & Filter.Gt(x => x.ExpiresAt, DateTime.UtcNow))
            .Project(x => x.Id).ToListAsync(ct);

    public Task<UploadSession?> FindCompletedByContentAsync(string checksumSha256Hex, long totalSize, CancellationToken ct = default)
    {
        var hash = checksumSha256Hex.Trim().ToLowerInvariant();
        if (hash.StartsWith("sha256:")) hash = hash[7..];
        return FindCompletedAsync(Filter.Eq(x => x.Checksum, hash), totalSize, ct);
    }

    public Task<UploadSession?> FindCompletedByFingerprintAsync(string contentFingerprintHex, long totalSize, CancellationToken ct = default)
    {
        var value = contentFingerprintHex.Trim().ToLowerInvariant();
        if (value.StartsWith("fp:")) value = value[3..];
        else if (value.StartsWith("sample:")) value = value[7..];
        return FindCompletedAsync(Filter.Eq(x => x.ContentFingerprint, value), totalSize, ct);
    }

    private async Task<UploadSession?> FindCompletedAsync(FilterDefinition<UploadSession> match, long size, CancellationToken ct) =>
        await _sessions.Find(Completed & match & Filter.Eq(x => x.TotalSize, size) & Filter.Ne(x => x.FinalFileName, null))
            .SortByDescending(x => x.CompletedAt).FirstOrDefaultAsync(ct);

    public async Task<int> CountActivePendingByIpAsync(string clientIp, CancellationToken ct = default) =>
        checked((int)await _sessions.CountDocumentsAsync(
            Filter.Eq(x => x.ClientIp, clientIp) & Filter.Eq(x => x.Status, UploadStatus.Pending) &
            Filter.Gt(x => x.ExpiresAt, DateTime.UtcNow), cancellationToken: ct));

    public Task<long> SumCompletedBytesAsync(CancellationToken ct = default) => SumAsync(Completed, ct);
    public Task<long> SumCompletedBytesByIpAsync(string clientIp, CancellationToken ct = default) =>
        SumAsync(Completed & Filter.Eq(x => x.ClientIp, clientIp), ct);
    public Task<long> SumActivePendingBytesAsync(CancellationToken ct = default) =>
        SumAsync(InProgress & Filter.Gt(x => x.ExpiresAt, DateTime.UtcNow), ct);
    public Task<long> SumActivePendingBytesByIpAsync(string clientIp, CancellationToken ct = default) =>
        SumAsync(InProgress & Filter.Gt(x => x.ExpiresAt, DateTime.UtcNow) & Filter.Eq(x => x.ClientIp, clientIp), ct);

    private async Task<long> SumAsync(FilterDefinition<UploadSession> match, CancellationToken ct)
    {
        var result = await _sessions.Aggregate().Match(match)
            .Group(x => 1, group => new { Bytes = group.Sum(x => x.TotalSize) }).FirstOrDefaultAsync(ct);
        return result?.Bytes ?? 0;
    }

    public Task<bool> TryBeginCompleteAsync(Guid id, CancellationToken ct = default, string? checksum = null) =>
        TransitionAsync(id, Filter.Eq(x => x.Status, UploadStatus.Pending), UploadStatus.Completing, ct,
            checksum is null ? null : Update.Set(x => x.Checksum, checksum));

    public Task<bool> TryFinishCompleteAsync(Guid id, string finalFileName, string? checksum,
        string? contentFingerprint = null, CancellationToken ct = default) =>
        TransitionAsync(id, Filter.Eq(x => x.Status, UploadStatus.Completing), UploadStatus.Completed, ct,
            Update.Set(x => x.FinalFileName, finalFileName).Set(x => x.Checksum, checksum)
                .Set(x => x.ContentFingerprint, contentFingerprint).Set(x => x.CompletedAt, DateTime.UtcNow));

    public Task<bool> TryFailCompleteAsync(Guid id, string? checksum, CancellationToken ct = default) =>
        TransitionAsync(id, Filter.Eq(x => x.Status, UploadStatus.Completing), UploadStatus.Failed, ct,
            Update.Set(x => x.Checksum, checksum));

    public Task<bool> TryClaimExpiredAsync(Guid id, CancellationToken ct = default) =>
        TransitionAsync(id, InProgress & Filter.Lte(x => x.ExpiresAt, DateTime.UtcNow), UploadStatus.Expired, ct);

    public Task<bool> TryAbortAsync(Guid id, CancellationToken ct = default) =>
        TransitionAsync(id, Filter.Eq(x => x.Status, UploadStatus.Pending), UploadStatus.Aborted, ct);

    private async Task<bool> TransitionAsync(Guid id, FilterDefinition<UploadSession> condition, UploadStatus status,
        CancellationToken ct, UpdateDefinition<UploadSession>? fields = null)
    {
        var update = Update.Set(x => x.Status, status).Inc(x => x.Version, 1);
        if (fields is not null)
            update = Update.Combine(update, fields);
        var result = await _sessions.UpdateOneAsync(Filter.Eq(x => x.Id, id) & condition, update, cancellationToken: ct);
        return result.ModifiedCount == 1;
    }

    public async Task<int> ImportAsync(IAsyncEnumerable<UploadSession> sessions, CancellationToken ct)
    {
        var verified = 0;
        await foreach (var session in sessions.WithCancellation(ct))
        {
            // SQLite does not persist DateTime.Kind. Session timestamps are defined in UTC.
            session.CreatedAt = SqlTimestampToUtc(session.CreatedAt);
            session.ExpiresAt = SqlTimestampToUtc(session.ExpiresAt);
            if (session.CompletedAt is { } completedAt)
                session.CompletedAt = SqlTimestampToUtc(completedAt);

            // Insert only. Stop on a conflicting record instead of overwriting newer Mongo data.
            try
            {
                await _sessions.InsertOneAsync(session, cancellationToken: ct);
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                var current = await GetAsync(session.Id, ct);
                if (current is null || !current.ToBsonDocument().Equals(session.ToBsonDocument()))
                    throw new InvalidOperationException($"Mongo import conflict for session {session.Id}.", ex);
            }
            verified++;
        }
        return verified;
    }

    private static DateTime SqlTimestampToUtc(DateTime timestamp) =>
        timestamp.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)
            : timestamp.ToUniversalTime();
}
