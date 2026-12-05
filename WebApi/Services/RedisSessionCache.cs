using System.Text.Json;
using StackExchange.Redis;
using WebApi.Domain;
using WebApi.Interfaces;
using WebApi.Options;
using Microsoft.Extensions.Options;

namespace WebApi.Services;

/// <summary>
/// Redis-backed session cache shared across API nodes (perf 4.4).
/// </summary>
public sealed class RedisSessionCache : ISessionCache
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IDatabase _db;
    private readonly string _prefix;
    private readonly TimeSpan _ttl;

    public RedisSessionCache(IConnectionMultiplexer mux, IOptions<RedisOptions> options)
    {
        var o = options.Value;
        _db = mux.GetDatabase(o.Database);
        _prefix = o.KeyPrefix ?? "fu:";
        _ttl = TimeSpan.FromSeconds(Math.Max(5, o.SessionTtlSeconds));
    }

    private string Key(Guid id) => $"{_prefix}session:{id:N}";

    public bool TryGet(Guid uploadId, out UploadSession session)
    {
        session = null!;
        try
        {
            var val = _db.StringGet(Key(uploadId));
            if (val.IsNullOrEmpty) return false;
            session = JsonSerializer.Deserialize<UploadSession>((string)val!, JsonOpts)!;
            return session is not null;
        }
        catch (Exception ex) when (ex is RedisException or JsonException)
        {
            return false;
        }
    }

    public void Set(UploadSession session)
    {
        var json = JsonSerializer.Serialize(session, JsonOpts);
        try { _db.StringSet(Key(session.Id), json, _ttl); }
        catch (RedisException) { }
    }

    public void Remove(Guid uploadId)
    {
        try { _db.KeyDelete(Key(uploadId)); }
        catch (RedisException) { }
    }
}
