using BenchmarkDotNet.Running;

// dotnet run -c Release --project bench/Compressor.Benchmarks -- --filter '*'
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
