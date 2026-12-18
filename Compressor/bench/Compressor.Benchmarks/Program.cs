using BenchmarkDotNet.Running;
using Compressor.Benchmarks;

// dotnet run -c Release --project bench/Compressor.Benchmarks -- --filter '*'
// dotnet run -c Release --project bench/Compressor.Benchmarks -- table <file>...   (ratio/throughput table)
if (args.Length > 1 && args[0] == "table")
    return RatioTable.Run(args[1..]);

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
return 0;
