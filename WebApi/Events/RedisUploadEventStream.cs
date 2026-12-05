using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using WebApi.Domain.Events;
using WebApi.Interfaces;
using WebApi.Options;

namespace WebApi.Events;

public sealed class RedisUploadEventStream(
    IConnectionMultiplexer connection,
    IOptions<RedisOptions> options,
    ILogger<RedisUploadEventStream> logger) : IUploadEventPublisher
{
    private const string Group = "upload-event-dispatch";
    private readonly IDatabase _db = connection.GetDatabase(options.Value.Database);
    private readonly RedisKey _key = $"{options.Value.KeyPrefix}upload-events:v1";
    private readonly string _consumer = Guid.NewGuid().ToString("N");

    public Task PublishCompletedAsync(UploadCompletedEvent @event, CancellationToken ct = default) =>
        PublishAsync(UploadEventKind.Completed, @event, ct);

    public Task PublishAbortedAsync(UploadAbortedEvent @event, CancellationToken ct = default) =>
        PublishAsync(UploadEventKind.Aborted, @event, ct);

    public Task PublishFailedAsync(UploadFailedEvent @event, CancellationToken ct = default) =>
        PublishAsync(UploadEventKind.Failed, @event, ct);

    private Task PublishAsync<T>(UploadEventKind kind, T payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return _db.StreamAddAsync(_key, [
            new("kind", (int)kind),
            new("payload", JsonSerializer.SerializeToUtf8Bytes(payload))
        ]);
    }

    public async IAsyncEnumerable<(RedisValue Id, UploadEventEnvelope Envelope)> ReadAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var initialized = false;
        RedisValue claimCursor = "0-0";
        var nextClaim = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            StreamEntry[] entries;
            try
            {
                if (!initialized)
                {
                    try { await _db.StreamCreateConsumerGroupAsync(_key, Group, "0-0", createStream: true); }
                    catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal)) { }
                    initialized = true;
                }

                entries = [];
                if (DateTimeOffset.UtcNow >= nextClaim)
                {
                    var claimed = await _db.StreamAutoClaimAsync(_key, Group, _consumer, 300_000, claimCursor, count: 1);
                    claimCursor = claimed.NextStartId;
                    entries = claimed.ClaimedEntries;
                    if (claimCursor == "0-0")
                        nextClaim = DateTimeOffset.UtcNow.AddSeconds(5);
                }

                if (entries.Length == 0)
                    entries = await _db.StreamReadGroupAsync(_key, Group, _consumer, ">", count: 1);
            }
            catch (RedisException ex)
            {
                initialized = false;
                logger.LogWarning(ex, "Cannot read Redis upload event stream");
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }

            foreach (var entry in entries)
            {
                UploadEventEnvelope? envelope;
                try { envelope = Decode(entry); }
                catch (JsonException) { envelope = null; }
                if (envelope is not null)
                    yield return (entry.Id, envelope);
                else
                {
                    logger.LogWarning("Discarding invalid Redis upload event {EntryId}", entry.Id);
                    await AcknowledgeAsync(entry.Id);
                }
            }

            if (entries.Length == 0)
                await Task.Delay(250, ct);
        }
    }

    public async Task AcknowledgeAsync(RedisValue id)
    {
        try
        {
            // Delete only if this consumer still owns the pending entry.
            await _db.ScriptEvaluateAsync("""
                local pending = redis.call('XPENDING', KEYS[1], ARGV[1], ARGV[2], ARGV[2], 1)
                if #pending == 1 and pending[1][2] == ARGV[3] then
                    redis.call('XACK', KEYS[1], ARGV[1], ARGV[2])
                    return redis.call('XDEL', KEYS[1], ARGV[2])
                end
                return 0
                """, [_key], [Group, id, _consumer]);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Cannot acknowledge Redis upload event {EntryId}", id);
        }
    }

    private static UploadEventEnvelope? Decode(StreamEntry entry)
    {
        if (!entry["kind"].TryParse(out int kind) || entry["payload"].IsNullOrEmpty)
            return null;

        var bytes = (byte[])entry["payload"]!;
        object? payload = ((UploadEventKind)kind) switch
        {
            UploadEventKind.Completed => JsonSerializer.Deserialize<UploadCompletedEvent>(bytes),
            UploadEventKind.Aborted => JsonSerializer.Deserialize<UploadAbortedEvent>(bytes),
            UploadEventKind.Failed => JsonSerializer.Deserialize<UploadFailedEvent>(bytes),
            _ => null
        };
        return payload is null ? null : new() { Kind = (UploadEventKind)kind, Payload = payload };
    }
}
