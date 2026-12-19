using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WebApi.Data;
using WebApi.Domain;
using WebApi.Interfaces;
using WebApi.Repositories;

namespace Micro;

/// <summary>
/// One request's database work as the API does it: new DI scope, resolve the repository
/// (and with it an AppDbContext), run one query, dispose the scope.
/// Registration = how Program.cs registers the context; "Pool" is the candidate, "Scoped" is today.
/// </summary>
[MemoryDiagnoser]
public class DbAccessBenchmarks
{
    [Params("Scoped", "Pool")]
    public string Registration { get; set; } = "Scoped";

    private ServiceProvider _sp = null!;
    private string _dir = null!;
    private Guid _id;

    [GlobalSetup]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "fu-micro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        var cs = $"Data Source={Path.Combine(_dir, "bench.db")}";

        var services = new ServiceCollection();
        services.AddLogging();
        void Configure(DbContextOptionsBuilder o)
        {
            o.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            o.UseSqlite(cs);
        }
        if (Registration == "Pool") services.AddDbContextPool<AppDbContext>(Configure);
        else services.AddDbContext<AppDbContext>(Configure);
        services.AddScoped<IUploadRepository, EfUploadRepository>();
        _sp = services.BuildServiceProvider();

        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        _id = Guid.NewGuid();
        db.UploadSessions.Add(new UploadSession
        {
            Id = _id, FileName = "a.bin", FinalFileName = "a.bin", TotalSize = 64 << 20, ChunkSize = 32 << 20,
            TotalChunks = 2, Status = UploadStatus.Completed, Version = 3, CompletedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(1), Checksum = new string('a', 64),
        });
        db.SaveChanges();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _sp.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Benchmark(Description = "scope + GetHeadAsync (HEAD/GET status)")]
    public async Task<UploadSessionHead?> GetHead()
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IUploadRepository>().GetHeadAsync(_id);
    }

    [Benchmark(Description = "scope + GetAsync (chunk / complete pre-check)")]
    public async Task<UploadSession?> GetFull()
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IUploadRepository>().GetAsync(_id);
    }
}
