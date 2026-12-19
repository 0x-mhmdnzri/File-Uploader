```

BenchmarkDotNet v0.15.2, Windows 11 (10.0.26100.3476/24H2/2024Update/HudsonValley) (VMware)
Unknown processor
.NET SDK 10.0.404
  [Host]     : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX
  Job-KUPKIY : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX
  DefaultJob : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX


```
| Type               | Method                                          | Job        | IterationCount | RunStrategy | WarmupCount | Registration | Mean         | Error        | StdDev       | Median       | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|------------------- |------------------------------------------------ |----------- |--------------- |------------ |------------ |------------- |-------------:|-------------:|-------------:|-------------:|------:|--------:|-------:|----------:|------------:|
| **HashBenchmarks**     | **&#39;SHA-256 32 MiB&#39;**                                | **Job-KUPKIY** | **8**              | **Throughput**  | **2**           | **?**            | **254,245.1 μs** | **71,906.29 μs** | **37,608.38 μs** | **245,694.9 μs** |  **1.02** |    **0.20** |      **-** |      **80 B** |        **1.00** |
| HashBenchmarks     | &#39;CRC32 32 MiB (System.IO.Hashing)&#39;              | Job-KUPKIY | 8              | Throughput  | 2           | ?            |  22,198.7 μs |  7,837.38 μs |  4,099.10 μs |  22,745.3 μs |  0.09 |    0.02 |      - |         - |        0.00 |
| HashBenchmarks     | &#39;XxHash3 32 MiB (System.IO.Hashing)&#39;            | Job-KUPKIY | 8              | Throughput  | 2           | ?            |   5,821.8 μs |  1,001.77 μs |    523.95 μs |   5,703.6 μs |  0.02 |    0.00 |      - |         - |        0.00 |
|                    |                                                 |            |                |             |             |              |              |              |              |              |       |         |        |           |             |
| **DbAccessBenchmarks** | **&#39;scope + GetHeadAsync (HEAD/GET status)&#39;**        | **DefaultJob** | **Default**        | **Default**     | **Default**     | **Pool**         |     **281.0 μs** |     **18.14 μs** |     **52.35 μs** |     **270.6 μs** |     **?** |       **?** | **0.9766** |   **20384 B** |           **?** |
| DbAccessBenchmarks | &#39;scope + GetAsync (chunk / complete pre-check)&#39; | DefaultJob | Default        | Default     | Default     | Pool         |     302.2 μs |     23.88 μs |     68.90 μs |     281.8 μs |     ? |       ? | 0.9766 |   15640 B |           ? |
|                    |                                                 |            |                |             |             |              |              |              |              |              |       |         |        |           |             |
| **DbAccessBenchmarks** | **&#39;scope + GetHeadAsync (HEAD/GET status)&#39;**        | **DefaultJob** | **Default**        | **Default**     | **Default**     | **Scoped**       |     **676.9 μs** |     **55.96 μs** |    **159.66 μs** |     **658.8 μs** |     **?** |       **?** | **7.8125** |   **82948 B** |           **?** |
| DbAccessBenchmarks | &#39;scope + GetAsync (chunk / complete pre-check)&#39; | DefaultJob | Default        | Default     | Default     | Scoped       |     655.8 μs |     59.27 μs |    172.90 μs |     629.5 μs |     ? |       ? | 5.8594 |   77997 B |           ? |
