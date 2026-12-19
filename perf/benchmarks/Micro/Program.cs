// Micro-benchmarks for the hot methods that Phase 3 may touch. Run:
//   dotnet run -c Release --project perf/benchmarks/Micro -- --filter *
// Results land in BenchmarkDotNet.Artifacts/ under the current directory.
using BenchmarkDotNet.Running;

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);

public partial class Program;
