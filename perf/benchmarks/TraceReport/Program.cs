// Summarize a .nettrace captured by perf/benchmarks/profile.ps1:
//  - managed CPU samples: top exclusive / inclusive methods (EventPipe samples cannot see kernel time)
//  - allocation ticks (~every 100 KB): top types and the first application frame that allocated them
//  - JIT: methods compiled during the trace, grouped by namespace (steady-state JIT = generated code)
// Usage: dotnet run -c Release -- <trace.nettrace> [top=25]
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

var path = args[0];
var top = args.Length > 1 ? int.Parse(args[1]) : 25;
var etlx = Path.ChangeExtension(path, ".etlx");
if (!File.Exists(etlx) || File.GetLastWriteTimeUtc(etlx) < File.GetLastWriteTimeUtc(path))
    etlx = TraceLog.CreateFromEventPipeDataFile(path, etlx, new TraceLogOptions { ContinueOnError = true });
using var log = new TraceLog(etlx);

var exclusive = new Dictionary<string, int>();
var inclusive = new Dictionary<string, int>();
var allocByType = new Dictionary<string, double>();
var allocBySite = new Dictionary<string, double>();
var jitByNs = new Dictionary<string, int>();
var jitNames = new Dictionary<string, int>();
var jitByTier = new Dictionary<string, int>();
int managedSamples = 0, externalSamples = 0;
double allocTotal = 0;

static string Frame(TraceCallStack s) => s.CodeAddress.FullMethodName is { Length: > 0 } n ? n : s.CodeAddress.ModuleName + "!?";
static bool IsApp(string f) => f.StartsWith("WebApi.", StringComparison.Ordinal);

foreach (var ev in log.Events)
{
    if (ev.ProviderName == "Microsoft-DotNETCore-SampleProfiler" && ev.EventName.Contains("Sample"))
    {
        var stack = ev.CallStack();
        if (stack is null) continue;
        var leaf = Frame(stack);
        // External samples = thread outside managed code (blocked waits AND native CPU): not attributable.
        if (leaf.Contains("UNMANAGED_CODE_TIME") || (int)(ev.PayloadByName("Type") ?? 2) == 1) { externalSamples++; continue; }
        managedSamples++;
        exclusive[leaf] = exclusive.GetValueOrDefault(leaf) + 1;
        var seen = new HashSet<string>();
        for (var s = stack; s is not null; s = s.Caller)
        {
            var f = Frame(s);
            if (seen.Add(f)) inclusive[f] = inclusive.GetValueOrDefault(f) + 1;
        }
    }
    else if (ev is GCAllocationTickTraceData tick)
    {
        var amount = tick.AllocationAmount64 > 0 ? tick.AllocationAmount64 : tick.AllocationAmount;
        allocTotal += amount;
        allocByType[tick.TypeName] = allocByType.GetValueOrDefault(tick.TypeName) + amount;
        var site = "(no app frame)";
        string? firstFrame = null;
        for (var s = ev.CallStack(); s is not null; s = s.Caller)
        {
            var f = Frame(s);
            firstFrame ??= f;
            if (IsApp(f)) { site = f; break; }
        }
        if (site == "(no app frame)" && firstFrame is not null) site = "(framework) " + firstFrame;
        allocBySite[site] = allocBySite.GetValueOrDefault(site) + amount;
    }
    else if (ev is MethodJittingStartedTraceData jit)
    {
        var ns = jit.MethodNamespace;
        var key = ns.Length == 0 ? "(dynamic / lightweight codegen)" : string.Join('.', ns.Split('.').Take(3));
        jitByNs[key] = jitByNs.GetValueOrDefault(key) + 1;
        var name = $"{ns}::{jit.MethodName}";
        jitNames[name] = jitNames.GetValueOrDefault(name) + 1;
    }
    else if (ev is MethodLoadUnloadVerboseTraceData lv && ev.EventName.EndsWith("LoadVerbose", StringComparison.Ordinal))
    {
        var tier = lv.OptimizationTier.ToString();
        jitByTier[tier] = jitByTier.GetValueOrDefault(tier) + 1;
    }
}

void Print<T>(string title, Dictionary<string, T> d, Func<T, string> fmt) where T : IComparable<T>
{
    Console.WriteLine($"\n## {title}");
    foreach (var (k, v) in d.OrderByDescending(kv => kv.Value).Take(top))
        Console.WriteLine($"{fmt(v),12}  {k}");
}

var dur = log.SessionDuration.TotalSeconds;
Console.WriteLine($"# {Path.GetFileName(path)}  duration {dur:N1}s  managed samples {managedSamples}  external samples {externalSamples}");
Print("Managed CPU, exclusive (% of managed samples)", exclusive, v => $"{100.0 * v / Math.Max(1, managedSamples):N1}%");
Print("Managed CPU, inclusive (% of managed samples)", inclusive, v => $"{100.0 * v / Math.Max(1, managedSamples):N1}%");
Console.WriteLine($"\nAllocation ticks represent ~{allocTotal / 1048576 / dur:N1} MiB/s");
Print("Allocated bytes by type (sampled)", allocByType, v => $"{v / 1048576:N1} MiB");
Print("Allocated bytes by first WebApi frame (sampled)", allocBySite, v => $"{v / 1048576:N1} MiB");
Console.WriteLine($"\nJIT: {jitNames.Values.Sum()} methods compiled in {dur:N1}s ({jitNames.Values.Sum() / dur:N1}/s)");
Print("Method loads by optimization tier (tier-up/OSR vs first compile)", jitByTier, v => v.ToString());
Print("JIT by namespace", jitByNs, v => v.ToString());
Print("Most re-JIT-ed method names", jitNames, v => v.ToString());
