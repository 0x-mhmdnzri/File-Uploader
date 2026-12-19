using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WebApi.Audit;
using WebApi.BackgroundServices;
using WebApi.Data;
using WebApi.Domain;
using WebApi.Events;
using WebApi.Hashing;
using WebApi.Interfaces;
using WebApi.Metrics;
using WebApi.Repositories;
using WebApi.Services;
using WebApi.Storages;
using Xunit;
using TestOptions = Microsoft.Extensions.Options.Options;

namespace WebApi.Tests;

/// <summary>
/// End-to-end through <see cref="UploadService"/> with the real <see cref="FileSystemStorage"/>:
/// uploads are stored as .cmpz, read back (whole and by range) as the original bytes, and a repeat
/// of the same bytes completes as a pointer to the stored copy without writing anything.
/// </summary>
public sealed class DedupAndCompressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploader-dedup-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class ListQueue : ICompleteJobQueue
    {
        public ConcurrentQueue<CompleteJob> Jobs { get; } = new();

        public ValueTask EnqueueAsync(CompleteJob job, CancellationToken ct = default)
        {
            Jobs.Enqueue(job);
            return ValueTask.CompletedTask;
        }

        public CompleteJob? FindQueued(Guid uploadId) => Jobs.FirstOrDefault(j => j.UploadId == uploadId);

        public async IAsyncEnumerable<CompleteJob> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            while (Jobs.TryDequeue(out var job))
                yield return job;
        }
    }

    private sealed class Harness : IDisposable
    {
        public required FileSystemStorage Storage { get; init; }
        public required InMemoryUploadRepository Repo { get; init; }
        public required UploadService Service { get; init; }
        public required ListQueue Queue { get; init; }
        public required StorageOptions Options { get; init; }

        public void Dispose() => Storage.Dispose();

        /// <summary>The in-process compression worker, wired to this harness's repository and storage.</summary>
        public CompressionBackgroundService Worker()
        {
            var services = new ServiceCollection().AddSingleton<IUploadRepository>(Repo).BuildServiceProvider();
            return new CompressionBackgroundService(
                services.GetRequiredService<IServiceScopeFactory>(), Storage,
                TestOptions.Create(Options), NullLogger<CompressionBackgroundService>.Instance);
        }

        /// <summary>The complete-job worker (queue reader and recovery loop), wired to this harness.</summary>
        public CompleteBackgroundService CompleteWorker(ICompleteJobQueue queue)
        {
            var services = new ServiceCollection()
                .AddSingleton<IUploadRepository>(Repo)
                .AddSingleton<IUploadService>(Service)
                .BuildServiceProvider();
            return new CompleteBackgroundService(
                queue, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<CompleteBackgroundService>.Instance);
        }

        /// <summary>Initiate, send every chunk, complete; runs the background job if one was queued.</summary>
        public async Task<(Guid Id, CompleteResult Result)> UploadAsync(byte[] data, int chunkSize, string? checksum = null)
        {
            var init = await Service.InitiateAsync("data.txt", data.Length, chunkSize);
            var id = init.Session.Id;
            for (var i = 0; i < init.Session.TotalChunks; i++)
            {
                var part = data.AsMemory(i * chunkSize, Math.Min(chunkSize, data.Length - (i * chunkSize))).ToArray();
                Assert.True(await Storage.PublishChunkAsync(id, i, new MemoryStream(part), part.Length, () => { }, default));
            }

            var result = await Service.CompleteAsync(id, checksum);
            while (Queue.Jobs.TryDequeue(out var job))
                await Service.ProcessCompleteJobAsync(job);
            return (id, result);
        }

        public async Task<byte[]> ReadAllAsync(Guid id)
        {
            var session = await Repo.GetAsync(id);
            await using var stream = await Storage.OpenFinalFileAsync(session!.FinalFileName!);
            var ms = new MemoryStream();
            await stream!.CopyToAsync(ms);
            return ms.ToArray();
        }
    }

    private Harness Create(Action<StorageOptions>? configure = null)
    {
        var options = new StorageOptions
        {
            TempPath = Path.Combine(_root, "parts"),
            FinalPath = Path.Combine(_root, "final"),
            MaxPendingSessionsPerIp = 0,
        };
        configure?.Invoke(options);
        var storage = new FileSystemStorage(TestOptions.Create(options), new Sha256FileHasher());
        var repo = new InMemoryUploadRepository();
        var queue = new ListQueue();
        var service = new UploadService(
            repo, storage,
            new LoggingUploadEventPublisher(NullLogger<LoggingUploadEventPublisher>.Instance),
            new SessionCache(),
            new SerilogAuditLogger(NullLogger<SerilogAuditLogger>.Instance),
            TestOptions.Create(options),
            new UploadMetrics(),
            queue,
            NullLogger<UploadService>.Instance);
        return new Harness { Storage = storage, Repo = repo, Service = service, Queue = queue, Options = options };
    }

    private static byte[] Text(int size, int seed = 1)
    {
        var sb = new StringBuilder();
        var rng = new Random(seed);
        string[] words = ["upload", "chunk", "merge", "status", "content", "range", "block", "server", "file", "hash"];
        while (sb.Length < size)
            sb.Append(words[rng.Next(words.Length)]).Append(rng.Next(10) == 0 ? ".\n" : " ");
        return Encoding.ASCII.GetBytes(sb.ToString()[..size]);
    }

    /// <summary>An upload that was accepted by complete and whose job is still waiting in the queue.</summary>
    private static async Task<(Guid Id, CompleteJob Job)> AcceptedUploadAsync(Harness h, byte[] data)
    {
        var id = (await h.Service.InitiateAsync("data.txt", data.Length, data.Length)).Session.Id;
        Assert.True(await h.Storage.PublishChunkAsync(id, 0, new MemoryStream(data), data.Length, () => { }, default));
        Assert.True((await h.Service.CompleteAsync(id)).AcceptedForBackground);
        Assert.True(h.Queue.Jobs.TryDequeue(out var job));
        return (id, job);
    }

    [Fact]
    public async Task RecoveryUsesTheSignaturesOfAQueuedJob()
    {
        using var h = Create();
        var data = Text(50_000);
        var (id, job) = await AcceptedUploadAsync(h, data);
        Assert.NotNull(job.Signatures);

        // Marked signatures: if recovery hashed the parts again, the stored checksum would be the real one.
        var marked = job.Signatures.Value with { Sha256 = new string('a', 64) };
        var queue = new ChannelCompleteJobQueue();
        await queue.EnqueueAsync(job with { Signatures = marked });
        await h.CompleteWorker(queue).RecoverOnceAsync(default);

        var session = await h.Repo.GetAsync(id);
        Assert.Equal(UploadStatus.Completed, session!.Status);
        Assert.Equal(marked.Sha256, session.Checksum);
        Assert.Equal(data, await h.ReadAllAsync(id));
    }

    [Fact]
    public async Task RecoveryHashesAndCompletesAnUploadWhoseJobWasLostInACrash()
    {
        using var h = Create();
        var data = Text(50_000);
        var (id, job) = await AcceptedUploadAsync(h, data);

        await h.CompleteWorker(new ChannelCompleteJobQueue()).RecoverOnceAsync(default); // new process: empty queue

        var session = await h.Repo.GetAsync(id);
        Assert.Equal(UploadStatus.Completed, session!.Status);
        Assert.Equal(job.Signatures!.Value.Sha256, session.Checksum);
        Assert.Equal(data, await h.ReadAllAsync(id));
    }

    [Fact]
    public async Task QueueForgetsAJobOnlyAfterItWasProcessed()
    {
        var queue = new ChannelCompleteJobQueue();
        var job = new CompleteJob(Guid.NewGuid(), null, DateTimeOffset.UtcNow);
        await queue.EnqueueAsync(job);
        Assert.Same(job, queue.FindQueued(job.UploadId));

        await using (var reader = queue.ReadAllAsync(default).GetAsyncEnumerator())
        {
            Assert.True(await reader.MoveNextAsync());
            Assert.Same(job, queue.FindQueued(job.UploadId));
        }

        Assert.Null(queue.FindQueued(job.UploadId));
    }

    private string[] FinalFiles() =>
        Directory.Exists(Path.Combine(_root, "final"))
            ? Directory.GetFiles(Path.Combine(_root, "final"))
            : [];

    [Fact]
    public async Task UploadIsStoredCompressedAndReadsBackWholeAndByRange()
    {
        using var h = Create(o =>
        {
            o.InlineDedupMaxBytes = 0;
            o.Compression.Background = false; // compress inside the complete job
        });
        var data = Text(3_500_000);

        var (id, result) = await h.UploadAsync(data, chunkSize: 1_000_000);

        Assert.True(result.AcceptedForBackground);
        var session = await h.Repo.GetAsync(id);
        Assert.Equal(UploadStatus.Completed, session!.Status);
        Assert.EndsWith(FileSystemStorage.CompressedSuffix, session.FinalFileName);
        Assert.Null(session.DuplicateOfId);
        Assert.Equal(64, session.Checksum!.Length);
        Assert.Equal(32, session.ContentXxh128!.Length);

        var onDisk = new FileInfo(Assert.Single(FinalFiles())).Length;
        Assert.True(onDisk < data.Length / 2, $"stored {onDisk} bytes for {data.Length}");
        Assert.Equal(data, await h.ReadAllAsync(id));
        Assert.True(await h.Storage.FinalObjectExistsAsync(session.FinalFileName!, data.Length));
        Assert.False(await h.Storage.FinalObjectExistsAsync(session.FinalFileName!, data.Length + 1));

        // Range read across a block boundary (blocks are 1 MiB): seek, then read.
        await using var stream = await h.Storage.OpenFinalFileAsync(session.FinalFileName!);
        Assert.True(stream!.CanSeek);
        Assert.Equal(data.Length, stream.Length);
        const int offset = (1024 * 1024) - 100;
        stream.Position = offset;
        var slice = new byte[300];
        await stream.ReadExactlyAsync(slice);
        Assert.Equal(data.AsSpan(offset, 300).ToArray(), slice);
    }

    [Fact]
    public async Task UncompressedModeStillWorks()
    {
        using var h = Create(o => o.Compression.Enabled = false);
        var data = Text(100_000);
        var (id, _) = await h.UploadAsync(data, chunkSize: 40_000);
        var session = await h.Repo.GetAsync(id);
        Assert.False(FileSystemStorage.IsCompressedName(session!.FinalFileName!));
        Assert.Equal(data.Length, new FileInfo(Assert.Single(FinalFiles())).Length);
        Assert.Equal(data, await h.ReadAllAsync(id));
    }

    [Fact]
    public async Task SmallDuplicateCompletesImmediatelyWithTheExistingUploadId()
    {
        using var h = Create();
        var data = Text(250_000);

        var (first, _) = await h.UploadAsync(data, chunkSize: 100_000);
        var (second, result) = await h.UploadAsync(data, chunkSize: 64_000);

        // Inline: answered by the complete call itself, no background job.
        Assert.False(result.AcceptedForBackground);
        Assert.Equal("Completed", result.Status);
        Assert.Equal(first, result.ExistingUploadId);

        var a = await h.Repo.GetAsync(first);
        var b = await h.Repo.GetAsync(second);
        Assert.Equal(UploadStatus.Completed, b!.Status);
        Assert.Equal(first, b.DuplicateOfId);
        Assert.Equal(a!.FinalFileName, b.FinalFileName);
        Assert.Equal(a.Checksum, b.Checksum);
        Assert.Equal(a.ContentXxh128, b.ContentXxh128);

        Assert.Single(FinalFiles());                                       // nothing new stored
        Assert.False(Directory.Exists(await h.Storage.GetTempFolderAsync(second))); // parts removed
        Assert.Equal(data, await h.ReadAllAsync(second));
        Assert.Equal(data.Length, await h.Repo.SumCompletedBytesAsync());  // a duplicate uses no quota

        // Completing again is idempotent and still reports the original.
        var again = await h.Service.CompleteAsync(second);
        Assert.Equal(first, again.ExistingUploadId);
    }

    [Fact]
    public async Task LargeDuplicateIsDetectedByTheBackgroundJob()
    {
        using var h = Create(o => o.InlineDedupMaxBytes = 0);
        var data = Text(400_000, seed: 7);

        var (first, _) = await h.UploadAsync(data, chunkSize: 100_000);
        var (second, result) = await h.UploadAsync(data, chunkSize: 100_000);

        Assert.True(result.AcceptedForBackground);
        var b = await h.Repo.GetAsync(second);
        Assert.Equal(UploadStatus.Completed, b!.Status);
        Assert.Equal(first, b.DuplicateOfId);
        Assert.Single(FinalFiles());
    }

    [Fact]
    public async Task ADuplicateOfADuplicatePointsAtTheOriginal()
    {
        using var h = Create();
        var data = Text(50_000, seed: 3);
        var (first, _) = await h.UploadAsync(data, 20_000);
        await h.UploadAsync(data, 20_000);
        var (_, third) = await h.UploadAsync(data, 30_000);
        Assert.Equal(first, third.ExistingUploadId);
    }

    [Fact]
    public async Task SameSizeDifferentBytesIsStoredSeparately()
    {
        using var h = Create();
        var data = Text(80_000, seed: 11);
        var other = (byte[])data.Clone();
        other[40_000] ^= 1;

        await h.UploadAsync(data, 30_000);
        var (second, result) = await h.UploadAsync(other, 30_000);

        Assert.Null(result.ExistingUploadId);
        Assert.Null((await h.Repo.GetAsync(second))!.DuplicateOfId);
        Assert.Equal(2, FinalFiles().Length);
        Assert.Equal(other, await h.ReadAllAsync(second));
    }

    [Fact]
    public async Task WrongClientChecksumIsNeverCompletedAsADuplicate()
    {
        using var h = Create();
        var data = Text(60_000, seed: 5);
        await h.UploadAsync(data, 30_000);

        var (second, result) = await h.UploadAsync(data, 30_000, checksum: new string('a', 64));

        Assert.Null(result.ExistingUploadId);
        Assert.Equal(UploadStatus.Failed, (await h.Repo.GetAsync(second))!.Status);
    }

    [Fact]
    public async Task DuplicateWhoseStoredFileIsGoneIsStoredAgain()
    {
        using var h = Create();
        var data = Text(60_000, seed: 9);
        var (first, _) = await h.UploadAsync(data, 30_000);
        File.Delete(Assert.Single(FinalFiles()));

        var (second, result) = await h.UploadAsync(data, 30_000);

        Assert.Null(result.ExistingUploadId);
        Assert.NotEqual(first, second);
        Assert.Equal(data, await h.ReadAllAsync(second));
    }

    [Fact]
    public async Task BootstrapAddsNewColumnsToADatabaseFromAnOlderBuild()
    {
        Directory.CreateDirectory(_root);
        var cs = $"Data Source={Path.Combine(_root, "old.db")};Pooling=false";
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            var cmd = conn.CreateCommand();
            // Schema as EnsureCreated produced it before ContentXxh128 / DuplicateOfId existed.
            cmd.CommandText = """
                CREATE TABLE UploadSessions (
                  Id TEXT NOT NULL PRIMARY KEY, FileName TEXT NOT NULL, FinalFileName TEXT NULL,
                  TotalSize INTEGER NOT NULL, ChunkSize INTEGER NOT NULL, TotalChunks INTEGER NOT NULL,
                  Status INTEGER NOT NULL, Version INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT NOT NULL,
                  CompletedAt TEXT NULL, ExpiresAt TEXT NOT NULL, Checksum TEXT NULL, ContentFingerprint TEXT NULL,
                  ContentType TEXT NULL, ClientIp TEXT NULL, ReceivedChunksCsv TEXT NOT NULL DEFAULT '');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cs).Options;
        await using (var db = new AppDbContext(options))
        {
            await DatabaseBootstrap.EnsureSchemaAsync(db, NullLogger.Instance);
            await DatabaseBootstrap.EnsureSchemaAsync(db, NullLogger.Instance); // idempotent

            var repo = new EfUploadRepository(db);
            var s = new UploadSession
            {
                Id = Guid.NewGuid(), FileName = "x.txt", TotalSize = 3, ChunkSize = 3, TotalChunks = 1,
                ExpiresAt = DateTime.UtcNow.AddHours(1),
            };
            await repo.AddAsync(s);
            Assert.True(await repo.TryBeginCompleteAsync(s.Id));
            Assert.True(await repo.TryFinishCompleteAsync(s.Id, "f.cmpz", new string('b', 64), null,
                new string('c', 32), Guid.Empty));
            var hit = await repo.FindCompletedBySignaturesAsync(new string('b', 64), new string('c', 32), 3);
            Assert.Equal(s.Id, hit!.Id);
            Assert.Equal(Guid.Empty, hit.DuplicateOfId);
        }
    }

    [Fact]
    public async Task BackgroundWorkerCompressesStoredFilesAndRepointsDuplicates()
    {
        using var h = Create(o => o.Compression.SupersededGraceSeconds = 0);
        var data = Text(1_500_000, seed: 21);
        var (first, _) = await h.UploadAsync(data, 500_000);
        var (second, dup) = await h.UploadAsync(data, 500_000);
        Assert.Equal(first, dup.ExistingUploadId);

        // complete stored the plain file; nothing is compressed until the worker runs.
        var plain = (await h.Repo.GetAsync(first))!.FinalFileName!;
        Assert.False(FileSystemStorage.IsCompressedName(plain));

        var worker = h.Worker();
        Assert.Equal(1, await worker.RunOnceAsync(default));

        var a = await h.Repo.GetAsync(first);
        var b = await h.Repo.GetAsync(second);
        Assert.Equal(plain + FileSystemStorage.CompressedSuffix, a!.FinalFileName);
        Assert.Equal(a.FinalFileName, b!.FinalFileName);            // the duplicate follows the file
        var stored = Assert.Single(FinalFiles());                     // plain copy deleted (grace 0)
        Assert.EndsWith(FileSystemStorage.CompressedSuffix, stored);
        Assert.True(new FileInfo(stored).Length < data.Length / 2);
        Assert.Equal(data, await h.ReadAllAsync(first));
        Assert.Equal(data, await h.ReadAllAsync(second));

        Assert.Equal(0, await worker.RunOnceAsync(default));          // nothing left to do
    }

    [Fact]
    public async Task PlainFileIsKeptDuringTheGracePeriod()
    {
        using var h = Create(o => o.Compression.SupersededGraceSeconds = 3600);
        var data = Text(100_000, seed: 22);
        var (id, _) = await h.UploadAsync(data, 50_000);

        Assert.Equal(1, await h.Worker().RunOnceAsync(default));

        Assert.EndsWith(FileSystemStorage.CompressedSuffix, (await h.Repo.GetAsync(id))!.FinalFileName);
        Assert.Equal(2, FinalFiles().Length); // a download that read the old name can still open it
        Assert.Equal(data, await h.ReadAllAsync(id));
    }

    [Fact]
    public async Task WorkerNeverReplacesAFileWhoseBytesNoLongerMatchTheChecksum()
    {
        using var h = Create(o => o.Compression.SupersededGraceSeconds = 0);
        var data = Text(100_000, seed: 23);
        var (id, _) = await h.UploadAsync(data, 50_000);
        var path = Assert.Single(FinalFiles());
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[777] ^= 0x20;
        await File.WriteAllBytesAsync(path, bytes);

        var worker = h.Worker();
        Assert.Equal(0, await worker.RunOnceAsync(default));
        Assert.Equal(0, await worker.RunOnceAsync(default)); // remembered, not retried every pass

        Assert.False(FileSystemStorage.IsCompressedName((await h.Repo.GetAsync(id))!.FinalFileName!));
        Assert.Equal(path, Assert.Single(FinalFiles()));
    }

    [Fact]
    public async Task WorkerFinishesAfterACrashBetweenWritingAndRepointing()
    {
        using var h = Create(o => o.Compression.SupersededGraceSeconds = 0);
        var data = Text(100_000, seed: 24);
        var (id, _) = await h.UploadAsync(data, 50_000);
        var session = await h.Repo.GetAsync(id);

        // Simulate a crash: the .cmpz was written, the DB still names the plain file.
        await h.Storage.CompressExistingFinalFileAsync(session!.FinalFileName!, session.TotalSize, session.Checksum);
        Assert.Equal(2, FinalFiles().Length);

        Assert.Equal(1, await h.Worker().RunOnceAsync(default));
        Assert.EndsWith(FileSystemStorage.CompressedSuffix, Assert.Single(FinalFiles()));
        Assert.Equal(data, await h.ReadAllAsync(id));
    }
}
