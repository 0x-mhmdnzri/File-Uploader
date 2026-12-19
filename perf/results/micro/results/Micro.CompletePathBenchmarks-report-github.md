```

BenchmarkDotNet v0.15.2, Windows 11 (10.0.26100.3476/24H2/2024Update/HudsonValley) (VMware)
Unknown processor
.NET SDK 10.0.404
  [Host]     : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX
  Job-JQQZPE : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX

IterationCount=6  RunStrategy=Monitoring  WarmupCount=1  

```
| Method                              | Data   | Mean        | Error       | StdDev     | Gen0      | Allocated   |
|------------------------------------ |------- |------------:|------------:|-----------:|----------:|------------:|
| **&#39;1. signatures SHA-256 + XXH128&#39;**    | **random** |   **461.16 ms** |   **149.87 ms** |  **53.445 ms** |         **-** |        **1 KB** |
| &#39;2. CmpzWriter.Compress (auto, L6)&#39; | random |   114.99 ms |    55.12 ms |  19.656 ms |         - |     1.97 KB |
| &#39;3. verify: Decompress + SHA-256&#39;   | random |   496.47 ms |   149.41 ms |  53.279 ms |         - |     2.12 KB |
| &#39;3a. Decompress only&#39;               | random |    36.39 ms |    11.48 ms |   4.095 ms |         - |     1.73 KB |
| **&#39;1. signatures SHA-256 + XXH128&#39;**    | **text**   |   **407.24 ms** |    **32.45 ms** |  **11.573 ms** |         **-** |        **1 KB** |
| &#39;2. CmpzWriter.Compress (auto, L6)&#39; | text   | 8,250.66 ms | 1,169.42 ms | 417.027 ms | 4000.0000 | 90980.98 KB |
| &#39;3. verify: Decompress + SHA-256&#39;   | text   | 1,038.09 ms |   290.15 ms | 103.470 ms |         - | 30779.16 KB |
| &#39;3a. Decompress only&#39;               | text   |   670.56 ms |   279.16 ms |  99.552 ms |         - | 30766.73 KB |
