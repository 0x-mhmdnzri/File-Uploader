```

BenchmarkDotNet v0.15.2, Windows 11 (10.0.26100.3476/24H2/2024Update/HudsonValley) (VMware)
Unknown processor
.NET SDK 10.0.404
  [Host]     : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX
  Job-VIDOZG : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX

IterationCount=5  RunStrategy=Monitoring  WarmupCount=1  

```
| Method                   | Mean       | Error       | StdDev    | Ratio | RatioSD | Gen0      | Allocated  | Alloc Ratio |
|------------------------- |-----------:|------------:|----------:|------:|--------:|----------:|-----------:|------------:|
| &#39;cmpz level 6 (default)&#39; | 2,133.1 ms | 1,015.54 ms | 263.73 ms |  1.01 |    0.16 | 1000.0000 | 23278112 B |       1.000 |
| &#39;cmpz level 1&#39;           |   482.7 ms |   147.90 ms |  38.41 ms |  0.23 |    0.03 | 1000.0000 | 23106224 B |       0.993 |
| &#39;BCL ZLibStream Fastest&#39; |   158.1 ms |     9.90 ms |   2.57 ms |  0.08 |    0.01 |         - |      232 B |       0.000 |
| &#39;BCL ZLibStream Optimal&#39; |   668.2 ms |   193.20 ms |  50.17 ms |  0.32 |    0.04 |         - |      232 B |       0.000 |
