using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace WebApi.Services;

public sealed class ChannelCompleteJobQueue : ICompleteJobQueue
{
    private readonly Channel<CompleteJob> _channel = Channel.CreateUnbounded<CompleteJob>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

    private readonly ConcurrentDictionary<Guid, CompleteJob> _queued = new();

    public async ValueTask EnqueueAsync(CompleteJob job, CancellationToken ct = default)
    {
        _queued[job.UploadId] = job;
        try
        {
            await _channel.Writer.WriteAsync(job, ct).ConfigureAwait(false);
        }
        catch
        {
            _queued.TryRemove(job.UploadId, out _);
            throw;
        }
    }

    public async IAsyncEnumerable<CompleteJob> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var job in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                yield return job;
            }
            finally
            {
                // Runs when the reader asks for the next job, i.e. after it has processed this one.
                _queued.TryRemove(job.UploadId, out _);
            }
        }
    }

    public CompleteJob? FindQueued(Guid uploadId) => _queued.GetValueOrDefault(uploadId);
}
