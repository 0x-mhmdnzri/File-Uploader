using StackExchange.Redis;
using WebApi.Options;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using WebApi.Audit;
using WebApi.Auth;
using WebApi.BackgroundServices;
using WebApi.Data;
using WebApi.Domain;
using WebApi.Events;
using WebApi.Events.Handlers;
using WebApi.Hashing;
using WebApi.Health;
using WebApi.Infrastructure;
using WebApi.Interfaces;
using WebApi.Metrics;
using WebApi.Repositories;
using WebApi.Services;
using WebApi.Storages;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    if (builder.Environment.IsDevelopment())
    {
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.AddCommandLine(args);
    }

    builder.Host.UseSerilog((context, services, configuration) =>
    {
        configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", "FileUploader.WebApi")
            // Async wrappers keep hot-path threads off disk IO (perf 5.3)
            .WriteTo.Async(a => a.Console());

        // Containers log to stdout only (Logging:FileSinks=false): no extra disk IO or buffers.
        if (context.Configuration.GetValue("Logging:FileSinks", true))
        {
            configuration
                .WriteTo.Async(a => a.File(
                    path: "logs/uploader-.log",
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 14,
                    shared: true))
                .WriteTo.Async(a => a.File(
                    path: "logs/audit-.log",
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30,
                    shared: true,
                    restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Information));
        }
    });

    builder.Services.AddControllers();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();

    builder.Services.Configure<StorageOptions>(
        builder.Configuration.GetSection(StorageOptions.SectionName));
    builder.Services.Configure<ObjectStorageOptions>(
        builder.Configuration.GetSection(ObjectStorageOptions.SectionName));
    builder.Services.Configure<WebhookOptions>(
        builder.Configuration.GetSection(WebhookOptions.SectionName));
    builder.Services.Configure<AuthOptions>(
        builder.Configuration.GetSection(AuthOptions.SectionName));
    builder.Services.Configure<RabbitMqOptions>(
        builder.Configuration.GetSection(RabbitMqOptions.SectionName));
    builder.Services.Configure<BlobNodeOptions>(
        builder.Configuration.GetSection(BlobNodeOptions.SectionName));
    builder.Services.Configure<RedisOptions>(
        builder.Configuration.GetSection(RedisOptions.SectionName));
    builder.Services.Configure<MultiInstanceOptions>(
        builder.Configuration.GetSection(MultiInstanceOptions.SectionName));

    var connectionString = builder.Configuration.GetConnectionString("Default")
                           ?? "Data Source=uploads.db";

    // SQLite is the only metadata store.
    const string dbProvider = "Sqlite";
    var configuredProvider = builder.Configuration["Database:Provider"];
    if (configuredProvider is { Length: > 0 } &&
        !string.Equals(configuredProvider, dbProvider, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException(
            $"Database:Provider={configuredProvider} is no longer supported. SQLite is the only metadata store.");

    builder.Services.AddScoped<IUploadRepository, EfUploadRepository>();
    connectionString = ResolveSqliteConnectionString(connectionString, builder.Environment.ContentRootPath);
    var migrationsAssembly = typeof(AppDbContext).Assembly.FullName;
    // Pooled: a status lookup with a new context allocated about 4x as much (83 vs 20 KB).
    // AppDbContext must therefore hold no per-request state.
    builder.Services.AddDbContextPool<AppDbContext>(options =>
    {
        // Reads dominate (status, CAS pre-checks); tracking only needed on explicit Update paths.
        options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(migrationsAssembly));
    });

    var hasherMode = builder.Configuration.GetSection(StorageOptions.SectionName)["Hasher"] ?? "Hardware";
    if (string.Equals(hasherMode, "Cpu", StringComparison.OrdinalIgnoreCase))
        builder.Services.AddSingleton<IFileHasher, Sha256FileHasher>();
    else
        builder.Services.AddSingleton<IFileHasher, HardwareSha256FileHasher>();

    var blobEnabled = builder.Configuration.GetSection(BlobNodeOptions.SectionName).GetValue<bool>("Enabled");
    var provider = builder.Configuration.GetSection(StorageOptions.SectionName)["Provider"] ?? "FileSystem";
    if (blobEnabled)
    {
        // Product plane = owned blob nodes (perf 4.1). Requires BlobNodes:Nodes non-empty
        // and IBlobNodeResolver registration below.
        builder.Services.AddSingleton<IFileStorage, BlobNodeFileStorage>();
    }
    else if (string.Equals(provider, "S3", StringComparison.OrdinalIgnoreCase))
        builder.Services.AddSingleton<IFileStorage, S3FileStorage>();
    else
        builder.Services.AddSingleton<IFileStorage, FileSystemStorage>();

    // Owned blob nodes scaffold (perf 4.1) — see docs/OWNED-BLOB-NODES.md
    // When Enabled, registers IBlobNodeResolver + HTTP clients. FileSystem remains default
    // product plane until BlobNodeFileStorage adapter is wired.
    {
        var blobOpts = builder.Configuration.GetSection(BlobNodeOptions.SectionName).Get<WebApi.Options.BlobNodeOptions>()
                       ?? new WebApi.Options.BlobNodeOptions();
        if (blobOpts.Enabled && blobOpts.Nodes.Count > 0)
        {
            foreach (var n in blobOpts.Nodes)
            {
                var captured = n;
                builder.Services.AddHttpClient(captured.Id, http =>
                {
                    http.BaseAddress = new Uri(captured.BaseUrl.TrimEnd('/') + "/");
                    http.Timeout = TimeSpan.FromMinutes(30);
                });
            }
            builder.Services.AddSingleton<WebApi.Storages.IBlobNodeResolver>(sp =>
            {
                var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebApi.Options.BlobNodeOptions>>().Value;
                var factory = sp.GetRequiredService<System.Net.Http.IHttpClientFactory>();
                var clients = opts.Nodes
                    .Select(n => (WebApi.Interfaces.IBlobNodeClient)new WebApi.Storages.HttpBlobNodeClient(
                        factory.CreateClient(n.Id), n.Id, opts.ServiceToken))
                    .ToList();
                return new WebApi.Storages.BlobNodeResolver(
                    clients,
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebApi.Options.BlobNodeOptions>>());
            });
        }
    }

    // Caches: Redis when Redis:ConnectionString is set (perf 4.4), else in-process
    var redisCs = builder.Configuration.GetSection(RedisOptions.SectionName)["ConnectionString"];
    if (!string.IsNullOrWhiteSpace(redisCs))
    {
        builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redisCs);
            options.AbortOnConnectFail = false;
            if (builder.Configuration["Redis:Password"] is { Length: > 0 } password)
                options.Password = password;
            return ConnectionMultiplexer.Connect(options);
        });
        builder.Services.AddSingleton<ISessionCache, RedisSessionCache>();
    }
    else
    {
        builder.Services.AddSingleton<ISessionCache>(sp =>
        {
            var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebApi.Storages.StorageOptions>>().Value;
            var ttl = TimeSpan.FromSeconds(Math.Max(5, opts.SessionCacheTtlSeconds));
            return new SessionCache(ttl);
        });
    }
    builder.Services.AddSingleton<IAuditLogger, SerilogAuditLogger>();
    builder.Services.AddScoped<IUploadService, UploadService>();
    builder.Services.AddSingleton<IUploadMetrics, UploadMetrics>();

    builder.Services.AddSingleton<ChannelUploadEventBus>();
    if (string.IsNullOrWhiteSpace(redisCs))
        builder.Services.AddSingleton<IUploadEventPublisher, ChannelUploadEventPublisher>();
    else
    {
        builder.Services.AddSingleton<RedisUploadEventStream>();
        builder.Services.AddSingleton<IUploadEventPublisher>(sp => sp.GetRequiredService<RedisUploadEventStream>());
    }
    builder.Services.AddHostedService(sp => new UploadEventDispatcherService(
        sp.GetRequiredService<ChannelUploadEventBus>(),
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<ILogger<UploadEventDispatcherService>>())
    {
        RedisStream = sp.GetService<RedisUploadEventStream>()
    });

    builder.Services.AddSingleton<IUploadEventHandler, LoggingUploadEventHandler>();
    builder.Services.AddHttpClient<WebhookUploadEventHandler>();
    builder.Services.AddSingleton<IUploadEventHandler>(sp =>
        sp.GetRequiredService<WebhookUploadEventHandler>());

    builder.Services.AddSingleton<RabbitMqUploadEventHandler>();
    builder.Services.AddSingleton<IUploadEventHandler>(sp =>
        sp.GetRequiredService<RabbitMqUploadEventHandler>());

    builder.Services.AddHostedService<OrphanCleanupService>();

    // Async complete pipeline (perf 1.4)
    builder.Services.AddSingleton<ICompleteJobQueue, ChannelCompleteJobQueue>();
    builder.Services.AddHostedService<CompleteBackgroundService>();
    // Compresses stored uploads into .cmpz after completion (and older plain files), in-process.
    builder.Services.AddHostedService<CompressionBackgroundService>();

    var healthChecks = builder.Services.AddHealthChecks()
        .AddCheck("self", () => HealthCheckResult.Healthy("process up"), tags: ["live"])
        .AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);

    healthChecks.AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

    // Dev: any localhost / 127.0.0.1 origin (Rider may use random ports).
    // Prod: tighten WithOrigins to real frontends only.
    // Validators and status headers must be readable by the browser client on another origin.
    string[] exposedHeaders = ["ETag", "X-Upload-Status", "X-Upload-Received-Count", "Accept-Ranges", "Content-Range", "Location"];
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowFrontend", policy =>
        {
            if (builder.Environment.IsDevelopment())
            {
                policy
                    .SetIsOriginAllowed(static origin =>
                    {
                        if (string.IsNullOrEmpty(origin)) return false;
                        try
                        {
                            var uri = new Uri(origin);
                            return uri.Host is "localhost" or "127.0.0.1";
                        }
                        catch
                        {
                            return false;
                        }
                    })
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders(exposedHeaders)
                    // Cache preflights so repeated status polls do not pay an extra OPTIONS round trip.
                    .SetPreflightMaxAge(TimeSpan.FromHours(1))
                    .AllowCredentials();
            }
            else
            {
                policy
                    .WithOrigins(
                        "http://localhost:5074",
                        "https://localhost:7097")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders(exposedHeaders)
                    // Cache preflights so repeated status polls do not pay an extra OPTIONS round trip.
                    .SetPreflightMaxAge(TimeSpan.FromHours(1))
                    .AllowCredentials();
            }
        });
    });

    var app = builder.Build();

    {
        var mi = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<MultiInstanceOptions>>().Value;
        var storage = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageOptions>>().Value;
        var guardLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MultiInstance");
        MultiInstanceStartupGuard.ValidateOrThrow(mi, storage, dbProvider, guardLogger);
        if (mi.Enabled && app.Services.GetRequiredService<IFileStorage>() is not FileSystemStorage)
            throw new InvalidOperationException("Multi-instance writes require FileSystem storage on a shared volume with file locks.");


        // Integrity policy (perf 1.5): warn loudly when full-file SHA is disabled
        if (!storage.AlwaysComputeFullChecksum)
        {
            guardLogger.LogWarning(
                "StorageOptions.AlwaysComputeFullChecksum=false — server will skip full-file SHA-256 " +
                "unless the client sends a checksum. Lab/benchmark only; do NOT use in production.");
        }

        // Fail at startup rather than on every merge when the compression settings are invalid.
        if (storage.Compression.Enabled)
        {
            var c = storage.Compression;
            foreach (var level in new[] { c.Level, c.LargeFileLevel })
                (Compressor.Abstractions.CompressionOptions.Default with
                {
                    Level = level,
                    BlockSize = c.BlockSizeBytes,
                    MaxDegreeOfParallelism = Math.Max(1, c.MaxDegreeOfParallelism),
                }).Validate();
            if (!string.Equals(c.Codec, "auto", StringComparison.OrdinalIgnoreCase) &&
                !Compressor.Codecs.CodecRegistry.TryGet(c.Codec, out _))
                throw new InvalidOperationException($"StorageOptions.Compression.Codec '{c.Codec}' is not a known codec.");
            guardLogger.LogInformation(
                "At-rest compression ({Where}): codec={Codec} level={Level} (>{Threshold} bytes: level {LargeLevel}) block={Block}",
                c.Background ? "background worker" : "during merge", c.Codec, c.Level, c.LargeFileThresholdBytes, c.LargeFileLevel, c.BlockSizeBytes);
        }
    }

    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrateLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Database");
        await DatabaseBootstrap.EnsureSchemaAsync(db, migrateLogger);
    }

    app.UseSerilogRequestLogging(opts =>
    {
        opts.MessageTemplate =
            "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
        // Demote noisy chunk PUT access logs to Debug (perf 5.3)
        opts.GetLevel = (httpContext, elapsed, ex) =>
        {
            if (ex is not null) return Serilog.Events.LogEventLevel.Error;
            var path = httpContext.Request.Path.Value ?? "";
            if (path.Contains("/chunk/", StringComparison.OrdinalIgnoreCase))
                return Serilog.Events.LogEventLevel.Debug;
            if (elapsed > 1000) return Serilog.Events.LogEventLevel.Warning;
            return Serilog.Events.LogEventLevel.Information;
        };
    });

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.UseRouting();
    app.UseCors("AllowFrontend");
    app.UseMiddleware<ApiKeyMiddleware>();
    app.MapControllers();

    app.MapHealthChecks("/health/live", new HealthCheckOptions
    {
        Predicate = r => r.Tags.Contains("live"),
        ResponseWriter = HealthCheckResponseWriter.WriteAsync,
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status200OK,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
        }
    });

    app.MapHealthChecks("/health/ready", new HealthCheckOptions
    {
        Predicate = r => r.Tags.Contains("ready"),
        ResponseWriter = HealthCheckResponseWriter.WriteAsync,
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
        }
    });

    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        ResponseWriter = HealthCheckResponseWriter.WriteAsync,
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status200OK,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
        }
    });

    app.MapGet("/api/metrics", (IUploadMetrics metrics) => Results.Ok(metrics.Snapshot()));

    Log.Information(
        "File Uploader API starting Db={DbProvider} Storage={Provider} Hasher={Hasher}",
        dbProvider, provider, hasherMode);
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}

static string ResolveSqliteConnectionString(string connectionString, string contentRoot)
{
    const string prefix = "Data Source=";
    var idx = connectionString.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
    if (idx < 0)
        return connectionString;

    var start = idx + prefix.Length;
    var end = connectionString.IndexOf(';', start);
    var path = end < 0 ? connectionString[start..] : connectionString[start..end];
    path = path.Trim().Trim('"');

    if (Path.IsPathRooted(path))
        return connectionString;

    var full = Path.GetFullPath(Path.Combine(contentRoot, path));
    var replaced = prefix + full;
    if (end >= 0)
        replaced += connectionString[end..];

    return replaced;
}
