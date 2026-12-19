using System.Collections.Concurrent;
using WebApi.Domain;
using WebApi.Interfaces;

namespace WebApi.Services;

/// <summary>
/// ConcurrentDictionary-backed session cache with absolute TTL per entry.
/// </summary>
public sealed class SessionCache : ISessionCache
{
    private readonly ConcurrentDictionary<Guid, Entry> _map = new();
    private readonly TimeSpan _ttl;

    public SessionCache()
        : this(TimeSpan.FromSeconds(30))
    {
    }

    public SessionCache(TimeSpan ttl)
    {
        _ttl = ttl <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : ttl;
    }

    public bool TryGet(Guid uploadId, out UploadSession session)
    {
        session = null!;
        if (!_map.TryGetValue(uploadId, out var entry))
            return false;

        if (DateTime.UtcNow >= entry.ExpiresAt)
        {
            _map.TryRemove(uploadId, out _);
            return false;
        }

        session = entry.Session;
        return true;
    }

    public void Set(UploadSession session)
    {
        var now = DateTime.UtcNow;
        _map[session.Id] = new Entry(session, now.Add(_ttl));
        SweepIfDue(now);
    }

    public void Remove(Guid uploadId) => _map.TryRemove(uploadId, out _);

    internal int Count => _map.Count;

    // TryGet only evicts ids that are read again, so ids that are never read again
    // (finished uploads, one-off status polls) would stay forever. Sweep once per TTL.
    private void SweepIfDue(DateTime now)
    {
        var due = Interlocked.Read(ref _nextSweepTicks);
        if (now.Ticks < due ||
            Interlocked.CompareExchange(ref _nextSweepTicks, now.Add(_ttl).Ticks, due) != due)
            return;

        foreach (var kv in _map)
        {
            if (now >= kv.Value.ExpiresAt)
                _map.TryRemove(kv); // removes only if the entry was not refreshed meanwhile
        }
    }

    private long _nextSweepTicks;

    // Kept a class on purpose: a 16-byte struct value makes ConcurrentDictionary allocate
    // a new node on every overwrite (measured ~1.8x more bytes per Set on .NET 10).
    private sealed record Entry(UploadSession Session, DateTime ExpiresAt);
}
