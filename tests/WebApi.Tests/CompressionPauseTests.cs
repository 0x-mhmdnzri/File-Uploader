using System.Diagnostics;
using System.Security.Cryptography;
using WebApi.Hashing;
using WebApi.Storages;
using Xunit;
using TestOptions = Microsoft.Extensions.Options.Options;

namespace WebApi.Tests;

/// <summary>Background compression yields to running completions without blocking them or stopping for good.</summary>
public sealed class CompressionPauseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploader-pause-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private FileSystemStorage Storage(int maxPauseSeconds) => new(TestOptions.Create(new StorageOptions
    {
        TempPath = Path.Combine(_root, "temp"),
        FinalPath = Path.Combine(_root, "final"),
        MaxConcurrentDiskIo = 1, // the completion and the compression compete for the only slot
        Compression = { MaxPauseSeconds = maxPauseSeconds }
    }), new Sha256FileHasher());

    private async Task<(string Name, byte[] Data, string Sha)> PlainFileAsync()
    {
        Directory.CreateDirectory(Path.Combine(_root, "final"));
        var data = new byte[3_500_000];
        new Random(3).NextBytes(data.AsSpan(0, 1_000_000));
        await File.WriteAllBytesAsync(Path.Combine(_root, "final", "a.bin"), data);
        return ("a.bin", data, Convert.ToHexStringLower(SHA256.HashData(data)));
    }

    [Fact]
    public async Task Compression_waits_for_a_completion_and_leaves_it_the_disk_slot()
    {
        using var storage = Storage(maxPauseSeconds: 60);
        var (name, data, sha) = await PlainFileAsync();
        var id = Guid.NewGuid();

        Task<string?> compression;
        using (storage.BeginCompletion())
        {
            compression = storage.CompressExistingFinalFileAsync(name, data.Length, sha);
            var pending = Path.Combine(_root, "final", name + ".cmpz.pending");
            for (var i = 0; i < 1000 && !File.Exists(pending); i++)
                await Task.Delay(10);
            Assert.True(File.Exists(pending), "compression did not start");

            // Needs the only disk slot while compression is paused.
            await storage.EnsureSessionDirectoriesAsync(id);
            await storage.SaveChunkAsync(id, 0, new MemoryStream(data)).WaitAsync(TimeSpan.FromSeconds(20));
            var signatures = await storage.ComputePartSignaturesAsync(id, 1).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(sha, signatures.Sha256);
            Assert.False(compression.IsCompleted);
        }

        var stored = await compression.WaitAsync(TimeSpan.FromSeconds(20));
        await using var content = await storage.OpenFinalFileAsync(stored!);
        var read = new byte[data.Length];
        await content!.ReadExactlyAsync(read);
        Assert.Equal(data, read);
    }

    [Fact]
    public async Task Compression_finishes_when_completions_never_stop()
    {
        using var storage = Storage(maxPauseSeconds: 1);
        var (name, data, sha) = await PlainFileAsync();

        using var busy = storage.BeginCompletion();
        var clock = Stopwatch.StartNew();
        var stored = await storage.CompressExistingFinalFileAsync(name, data.Length, sha).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("a.bin.cmpz", stored);
        Assert.True(clock.Elapsed > TimeSpan.FromSeconds(0.9), $"did not pause ({clock.Elapsed})");
    }

    [Fact]
    public async Task Cancelling_a_paused_compression_releases_everything()
    {
        using var storage = Storage(maxPauseSeconds: 60);
        var (name, data, sha) = await PlainFileAsync();
        using var cts = new CancellationTokenSource();

        using (storage.BeginCompletion())
        {
            var compression = storage.CompressExistingFinalFileAsync(name, data.Length, sha, cts.Token);
            await Task.Delay(200);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compression.WaitAsync(TimeSpan.FromSeconds(20)));
        }

        Assert.Equal("a.bin.cmpz", await storage.CompressExistingFinalFileAsync(name, data.Length, sha)
            .WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_root, "final")).Length); // plain + .cmpz, no .pending
    }
}
