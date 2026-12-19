// Open-loop (constant-arrival-rate) load generator for the upload API.
// Latency of request i = completion time - intended send time (start + i / rate), so a stalled
// server shows up as queueing latency instead of being hidden (no coordinated omission).
//
// Usage:
//   dotnet run -c Release -- <scenario> --rate <req/s> [--duration 30] [--warmup 5]
//        [--base http://127.0.0.1:5099] [--chunk-mib 32] [--chunks 2] [--out results.jsonl] [--label x]
//        [--content unique|same]
// --payload random (default, incompressible) | text (compressible)
// --content unique (default): every chunk of every file differs (16-byte header: run id, file, chunk),
//   so server-side dedup never matches. same: every file has identical bytes (the dedup-hit path).
// --upload-lead 0 (default): complete uploads every file during setup, so the parts may have left the
//   OS file cache by the time they are completed. N > 0: upload each file N seconds before its complete.
// Scenarios:
//   chunk         PUT a chunk of --chunk-mib into pre-created sessions (sessions are aborted when full)
//   complete      POST complete on pre-uploaded sessions of --chunks x --chunk-mib; latency ends when
//                 HEAD /status first reports Completed (polled every 50 ms; +0..50 ms quantization)
//   status-head   HEAD /status of a completed session (the client's poll during complete)
//   noop          GET /health/live (calibration: measurement floor without app work)
//   status-get    GET /status of a Pending session with --parts parts (resume path, full JSON)
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

var argv = args.ToList();
if (argv.Count == 0) { Console.Error.WriteLine("scenario required"); return 2; }
var scenario = argv[0];
string Opt(string name, string def) { var i = argv.IndexOf("--" + name); return i >= 0 && i + 1 < argv.Count ? argv[i + 1] : def; }
double rate = double.Parse(Opt("rate", "10"), CultureInfo.InvariantCulture);
var duration = TimeSpan.FromSeconds(double.Parse(Opt("duration", "30"), CultureInfo.InvariantCulture));
var warmup = TimeSpan.FromSeconds(double.Parse(Opt("warmup", "5"), CultureInfo.InvariantCulture));
var baseUrl = Opt("base", "http://127.0.0.1:5099");
var chunkBytes = (int)(double.Parse(Opt("chunk-mib", "32"), CultureInfo.InvariantCulture) * 1024 * 1024);
var chunksPerFile = int.Parse(Opt("chunks", "2"), CultureInfo.InvariantCulture);
var parts = int.Parse(Opt("parts", "1280"), CultureInfo.InvariantCulture);
var outPath = Opt("out", "results.jsonl");
var label = Opt("label", "");
var content = Opt("content", "unique");
if (content is not ("unique" or "same")) { Console.Error.WriteLine("--content must be unique or same"); return 2; }
var runId = Random.Shared.NextInt64();

var http = new HttpClient(new SocketsHttpHandler
{
    MaxConnectionsPerServer = 4096,
    PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
    AutomaticDecompression = DecompressionMethods.None,
    UseCookies = false
}) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(10) };

var payload = new byte[chunkBytes];
if (Opt("payload", "random") == "text")
{
    // Compressible JSON/log-like text, same generator as Micro/CompletePathBenchmarks.
    var rng = new Random(42);
    string[] words = ["\"id\":", "\"status\":", "\"Completed\"", "\"size\":", "\"name\":", "upload", "chunk", "{", "}", ",", " ", "\n"];
    for (var pos = 0; pos < payload.Length;)
    {
        var w = rng.Next(3) == 0 ? rng.Next(100000).ToString(CultureInfo.InvariantCulture) : words[rng.Next(words.Length)];
        foreach (var ch in w) if (pos < payload.Length) payload[pos++] = (byte)ch;
    }
}
else Random.Shared.NextBytes(payload);
var total = (long)Math.Ceiling(rate * (warmup + duration).TotalSeconds);

async Task<string> Initiate(long size, int chunk)
{
    var form = new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["fileName"] = $"load-{Guid.NewGuid():N}.bin",
        ["totalSize"] = size.ToString(CultureInfo.InvariantCulture),
        ["chunkSize"] = chunk.ToString(CultureInfo.InvariantCulture)
    });
    using var r = await http.PostAsync("/api/uploads/initiate", form);
    var body = await r.Content.ReadAsStringAsync();
    if (!r.IsSuccessStatusCode) throw new Exception($"initiate {r.StatusCode}: {body}");
    return JsonDocument.Parse(body).RootElement.GetProperty("uploadId").GetString()!;
}

long fileSeq = 0;
async Task Put(string id, int index, byte[] data, int len, long file = -1)
{
    using HttpContent c = content == "unique" && len >= 16
        ? new StampedContent(data, len, runId, file < 0 ? Interlocked.Increment(ref fileSeq) : file, index)
        : new ByteArrayContent(data, 0, len);
    c.Headers.ContentType = new("application/octet-stream");
    using var r = await http.PutAsync($"/api/uploads/{id}/chunk/{index}", c);
    if (!r.IsSuccessStatusCode) throw new Exception($"chunk {r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
}

async Task<string> HeadStatus(string id)
{
    using var r = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/api/uploads/{id}/status"));
    if (!r.IsSuccessStatusCode) throw new Exception($"head {r.StatusCode}");
    return r.Headers.TryGetValues("X-Upload-Status", out var v) ? v.First() : "";
}

Func<long, Task> op;
Func<Task>? cleanup = null;

switch (scenario)
{
    case "chunk":
    {
        const int perSession = 8;
        var sessions = new string[(total + perSession - 1) / perSession];
        var done = new int[sessions.Length];
        Console.WriteLine($"setup: {sessions.Length} sessions x {perSession} chunks of {chunkBytes >> 20} MiB");
        for (var s = 0; s < sessions.Length; s++)
            sessions[s] = await Initiate((long)perSession * chunkBytes, chunkBytes);
        op = async i =>
        {
            var s = (int)(i / perSession);
            await Put(sessions[s], (int)(i % perSession), payload, chunkBytes, s);
            if (Interlocked.Increment(ref done[s]) == perSession)
                _ = http.DeleteAsync($"/api/uploads/{sessions[s]}"); // keep disk use bounded
        };
        cleanup = async () => { foreach (var s in sessions) using (await http.DeleteAsync($"/api/uploads/{s}")) { } };
        break;
    }
    case "complete":
    {
        var ids = new string[total];
        Console.WriteLine($"setup: uploading {total} files of {chunksPerFile} x {chunkBytes >> 20} MiB");
        var lead = double.Parse(Opt("upload-lead", "0"), CultureInfo.InvariantCulture);
        var uploaded = new TaskCompletionSource[total];
        for (var s = 0; s < total; s++) uploaded[s] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Upload(long s)
        {
            try
            {
                ids[s] = await Initiate((long)chunksPerFile * chunkBytes, chunkBytes);
                for (var c = 0; c < chunksPerFile; c++)
                    await Put(ids[s], c, payload, chunkBytes, s);
                uploaded[s].SetResult();
            }
            catch (Exception ex) { uploaded[s].SetException(ex); }
        }
        var upfront = lead > 0 ? Math.Min(total, (long)Math.Ceiling(lead * rate) + 1) : total;
        await Parallel.ForAsync(0L, upfront, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (s, _) => await Upload(s));
        _ = Task.Run(async () =>
        {
            var clock = Stopwatch.StartNew(); // starts with the schedule below, within milliseconds
            for (var s = upfront; s < total; s++)
            {
                var wait = s / rate - lead - clock.Elapsed.TotalSeconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                await Upload(s);
            }
        });
        op = async i =>
        {
            await uploaded[i].Task;
            using (var r = await http.PostAsync($"/api/uploads/{ids[i]}/complete", new StringContent("")))
                if ((int)r.StatusCode >= 400) throw new Exception($"complete {r.StatusCode}");
            while (true)
            {
                var st = await HeadStatus(ids[i]);
                if (st == "Completed") return;
                if (st is "Failed" or "Aborted" or "Expired") throw new Exception("complete ended " + st);
                await Task.Delay(50);
            }
        };
        break;
    }
    case "noop":
    {
        // Calibration: the floor of generator + loopback + Kestrel + middleware on this machine.
        op = async _ => { using var r = await http.GetAsync("/health/live"); };
        break;
    }
    case "status-head":
    {
        var id = await Initiate(1024, 1024);
        await Put(id, 0, payload, 1024);
        using (await http.PostAsync($"/api/uploads/{id}/complete", new StringContent(""))) { }
        while (await HeadStatus(id) != "Completed") await Task.Delay(20);
        op = async _ => await HeadStatus(id);
        break;
    }
    case "status-get":
    {
        var id = await Initiate((long)parts * 1024, 1024);
        Console.WriteLine($"setup: pending session with {parts} parts");
        await Parallel.ForAsync(0, parts, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (p, _) => await Put(id, p, payload, 1024));
        op = async _ =>
        {
            using var r = await http.GetAsync($"/api/uploads/{id}/status");
            if (!r.IsSuccessStatusCode) throw new Exception($"status {r.StatusCode}");
            await r.Content.ReadAsByteArrayAsync();
        };
        cleanup = async () => { using (await http.DeleteAsync($"/api/uploads/{id}")) { } };
        break;
    }
    default:
        Console.Error.WriteLine("unknown scenario " + scenario);
        return 2;
}

// ---- open-loop schedule ------------------------------------------------------------------
var samples = new ConcurrentBag<double>();
var errors = 0;
var firstError = "";
var maxLateMs = 0.0;
var lateMs = new List<double>();
var inflight = new List<Task>((int)Math.Min(total, 1_000_000));
var warmupCount = (long)Math.Ceiling(rate * warmup.TotalSeconds);
var tick = Stopwatch.Frequency / rate;
var t0 = Stopwatch.GetTimestamp();
var windowStart = DateTime.Now + warmup; // local clock, to slice dotnet-counters CSV rows
Console.WriteLine($"run: {scenario} rate={rate}/s warmup={warmup.TotalSeconds}s duration={duration.TotalSeconds}s requests={total}");

for (long i = 0; i < total; i++)
{
    var intended = t0 + (long)(i * tick);
    while (Stopwatch.GetTimestamp() < intended)
    {
        var remainingMs = (intended - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
        // Thread.Sleep(1) can oversleep by a whole timer tick (15.6 ms on Windows) and that lateness
        // would be charged to the server: sleep only when far ahead, then yield/spin.
        if (remainingMs > 20) Thread.Sleep(1); else if (remainingMs > 1) Thread.Yield(); else Thread.SpinWait(20);
    }
    var n = i;
    var measured = n >= warmupCount;
    if (measured)
    {
        var late = (Stopwatch.GetTimestamp() - intended) * 1000.0 / Stopwatch.Frequency;
        maxLateMs = Math.Max(maxLateMs, late);
        lateMs.Add(late);
    }
    inflight.Add(Task.Run(async () =>
    {
        try
        {
            await op(n);
            if (measured) samples.Add(Stopwatch.GetElapsedTime(intended).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref errors) == 1) firstError = ex.Message;
        }
    }));
}
var sendEnd = Stopwatch.GetTimestamp();
var windowEnd = DateTime.Now;
await Task.WhenAll(inflight);
var wall = Stopwatch.GetElapsedTime(t0).TotalSeconds;
if (cleanup is not null) await cleanup();

var sorted = samples.ToArray();
Array.Sort(sorted);
double P(double p) => sorted.Length == 0 ? double.NaN : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
var measuredSeconds = duration.TotalSeconds;
var result = new
{
    label, scenario, targetRps = rate, achievedRps = Math.Round(sorted.Length / measuredSeconds, 2),
    count = sorted.Length, errors, firstError,
    p50 = Math.Round(P(0.50), 2), p95 = Math.Round(P(0.95), 2), p99 = Math.Round(P(0.99), 2),
    p999 = Math.Round(P(0.999), 2), max = Math.Round(sorted.Length > 0 ? sorted[^1] : double.NaN, 2),
    maxSendLagMs = Math.Round(maxLateMs, 2), // measured window only
    sendLagP99Ms = lateMs.Count == 0 ? double.NaN : Math.Round(lateMs.Order().ElementAt(Math.Max(0, (int)Math.Ceiling(0.99 * lateMs.Count) - 1)), 2),
    content, payload = Opt("payload", "random"), drainSeconds = Math.Round(wall - (sendEnd - t0) / (double)Stopwatch.Frequency, 2),
    chunkMiB = chunkBytes >> 20,
    windowStart = windowStart.ToString("yyyy-MM-ddTHH:mm:ss"), windowEnd = windowEnd.ToString("yyyy-MM-ddTHH:mm:ss")
};
var line = JsonSerializer.Serialize(result);
Console.WriteLine(line);
File.AppendAllText(outPath, line + Environment.NewLine);
return errors > 0 ? 1 : 0;


/// <summary>The shared random payload with a 16-byte header (run, file, chunk) so no two chunks are equal.</summary>
sealed class StampedContent(byte[] data, int length, long runId, long file, int chunk) : HttpContent
{
    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        var head = new byte[16];
        BitConverter.TryWriteBytes(head.AsSpan(0, 8), runId ^ (file << 20));
        BitConverter.TryWriteBytes(head.AsSpan(8, 8), ((long)chunk << 40) | file);
        await stream.WriteAsync(head);
        await stream.WriteAsync(data.AsMemory(16, length - 16));
    }

    protected override bool TryComputeLength(out long length2)
    {
        length2 = length;
        return true;
    }
}
