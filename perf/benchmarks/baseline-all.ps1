<#
.SYNOPSIS
  Full baseline in one command: every scenario at ~25/50/75/90% of its warmed-up capacity,
  each level twice, fresh API process per level, 75 s warm-up discarded (JIT/tiered PGO
  settles after ~60 s at load; a 5 s warm-up measures the JIT, not the app).
  Every row records the commit (+dirty when WebApi has uncommitted edits): don't mix commits.

.EXAMPLE
  ./perf/benchmarks/baseline-all.ps1 -CountersExe C:\tools\dotnet-counters.exe -Label baseline-warm
  ./perf/benchmarks/baseline-all.ps1 -Scenarios chunk,complete -Label baseline-088b9ae
  Takes ~80 minutes. Content is unique per file (LoadGen --content unique), so dedup never hits. Results: perf/results/<Label>.jsonl
#>
param(
    [string]$Label = "baseline-warm",
    [string[]]$Scenarios = @('noop', 'status-head', 'chunk', 'complete'),
    [string]$CountersExe = "dotnet-counters",
    [int]$Warmup = 75,
    [int]$Duration = 30,
    [int]$Repeat = 2,
    [hashtable]$ExtraEnv = @{}
)
$ErrorActionPreference = 'Stop'
$run = Join-Path $PSScriptRoot 'run-load.ps1'
$common = @{ Duration = $Duration; Warmup = $Warmup; Repeat = $Repeat; Label = $Label; CountersExe = $CountersExe; ExtraEnv = $ExtraEnv }

if ('noop' -in $Scenarios)        { & $run -Scenario noop -Rates 140, 500 @common }
if ('status-head' -in $Scenarios) { & $run -Scenario status-head -Rates 140, 280, 420, 500 @common }
if ('chunk' -in $Scenarios)       { & $run -Scenario chunk -Rates 1.5, 3, 4.5, 5.4 -ChunkMiB 32 @common }
# Unique 64 MiB files saturate one core near 0.25/s: a longer window so each level has 9..33 samples
# (still too few for a real p99 - report n with every number).
$slow = $common.Clone(); $slow.Duration = [Math]::Max($Duration, 150)
if ('complete' -in $Scenarios)    { & $run -Scenario complete -Rates 0.06, 0.12, 0.18, 0.22 -ChunkMiB 32 -Chunks 2 @slow }
