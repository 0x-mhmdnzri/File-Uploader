<#
.SYNOPSIS
  One command per scenario: publish the API, start it under container-like limits (1 core,
  192 MiB GC heap limit, workstation GC, SQLite, local disk), sweep open-loop load levels,
  capture dotnet-counters for each level's measured window, and append results to JSONL.

.EXAMPLE
  ./perf/benchmarks/run-load.ps1 -Scenario chunk -Rates 2,4,6,8 -Repeat 2
  ./perf/benchmarks/run-load.ps1 -Scenario complete -Rates 0.5,1,1.5 -ChunkMiB 32 -Chunks 2
  ./perf/benchmarks/run-load.ps1 -Scenario status-head -Rates 250,500,750,900

  Requires dotnet-counters on PATH or -CountersExe. Results: perf/results/<label>.jsonl
#>
param(
    [Parameter(Mandatory)] [string]$Scenario,
    [Parameter(Mandatory)] [double[]]$Rates,
    [int]$Duration = 30,
    [int]$Warmup = 5,
    [double]$ChunkMiB = 32,
    [int]$Chunks = 2,
    [int]$Repeat = 1,
    [string]$Label = "baseline",
    [long]$ServerAffinity = 0x1,          # 1 core, like docker-compose.yml cpus: "1.0"
    [long]$LoadGenAffinity = 0xFC,        # keep the generator off the server core
    [string]$HeapHardLimit = "0xC000000", # 192 MiB = 75% of the 256 MiB container limit
    [string]$CountersExe = "dotnet-counters",
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) "fu-perf"),
    [hashtable]$ExtraEnv = @{},
    [string]$AppDir = "",                 # prebuilt publish folder: skips publishing WebApi (A/B of two builds)
    [string]$CommitLabel = "",            # recorded as "commit" with -AppDir
    [string]$LoadGenArgs = ""             # extra LoadGen options, e.g. "--payload text"
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$resultsDir = Join-Path $repo 'perf\results'
New-Item -ItemType Directory -Force $resultsDir, $WorkDir | Out-Null
$out = Join-Path $resultsDir "$Label.jsonl"
$app = Join-Path $WorkDir 'app'
$loadgen = Join-Path $WorkDir 'loadgen'

if ($AppDir) { $app = (Resolve-Path $AppDir).Path } else { dotnet publish "$repo\WebApi\WebApi.csproj" -c Release -o $app -v q --nologo | Out-Null }
dotnet publish "$repo\perf\benchmarks\LoadGen\LoadGen.csproj" -c Release -o $loadgen -v q --nologo | Out-Null
$commit = if ($AppDir) { $CommitLabel } else { (git -C $repo rev-parse --short HEAD) + $(if (git -C $repo status --porcelain -- WebApi) { '+dirty' } else { '' }) }

function Start-Api([string]$dataDir) {
    if (Test-Path $dataDir) { Remove-Item $dataDir -Recurse -Force }
    New-Item -ItemType Directory $dataDir | Out-Null
    $vars = @{
        ASPNETCORE_URLS = 'http://127.0.0.1:5099'; ASPNETCORE_ENVIRONMENT = 'Production'
        DOTNET_gcServer = '0'; DOTNET_PROCESSOR_COUNT = '1'; DOTNET_GCHeapHardLimit = $HeapHardLimit
        Database__Provider = 'Sqlite'; ConnectionStrings__Default = "Data Source=$dataDir\uploads.db"
        StorageOptions__TempPath = "$dataDir\temp"; StorageOptions__FinalPath = "$dataDir\final"
        StorageOptions__MaxPendingSessionsPerIp = '0'; StorageOptions__MaxTotalStoredBytes = '0'
        StorageOptions__MaxStoredBytesPerIp = '0'; StorageOptions__DeduplicateByContent = 'false'
        StorageOptions__MaxConcurrentDiskIo = '4'; StorageOptions__MergeParallelism = '2'
        Logging__FileSinks = 'false'; Serilog__MinimumLevel__Default = 'Warning'
    }
    foreach ($k in $ExtraEnv.Keys) { $vars[$k] = $ExtraEnv[$k] }
    $vars.GetEnumerator() | ForEach-Object { Set-Item "env:$($_.Key)" $_.Value }
    $p = Start-Process dotnet -ArgumentList "`"$app\WebApi.dll`"" -WorkingDirectory $dataDir -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput "$dataDir\stdout.log" -RedirectStandardError "$dataDir\stderr.log"
    $p.ProcessorAffinity = [IntPtr]$ServerAffinity
    $vars.Keys | ForEach-Object { Remove-Item "env:$_" -ErrorAction SilentlyContinue }
    for ($i = 0; $i -lt 100; $i++) {
        try { Invoke-WebRequest http://127.0.0.1:5099/health/live -UseBasicParsing -TimeoutSec 2 | Out-Null; return $p }
        catch { Start-Sleep -Milliseconds 300 }
    }
    throw "API did not start; see $dataDir\stdout.log"
}

for ($run = 1; $run -le $Repeat; $run++) {
    foreach ($rate in $Rates) {
        # Fresh process per level: no carry-over of heap, caches or disk state between levels.
        $dataDir = Join-Path $WorkDir "data"
        $api = Start-Api $dataDir
        $ctrCsv = Join-Path $WorkDir "counters-$Scenario-$rate-$run.csv"
        if (Test-Path $ctrCsv) { Remove-Item $ctrCsv }
        $ctr = Start-Process $CountersExe -ArgumentList "collect -p $($api.Id) --counters System.Runtime --format csv -o `"$ctrCsv`" --refresh-interval 1" `
            -PassThru -WindowStyle Hidden
        $tmp = Join-Path $WorkDir 'level.jsonl'
        if (Test-Path $tmp) { Remove-Item $tmp }
        $lg = Start-Process dotnet -ArgumentList "`"$loadgen\LoadGen.dll`" $Scenario --rate $rate --duration $Duration --warmup $Warmup --chunk-mib $ChunkMiB --chunks $Chunks --out `"$tmp`" --label $Label $LoadGenArgs" `
            -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $WorkDir 'loadgen.log')
        $lg.ProcessorAffinity = [IntPtr]$LoadGenAffinity
        $lg.WaitForExit()
        Start-Sleep 2
        # Compression backlog 2 s after the last request: stored files without a finished .cmpz.
        $plainLeft = @(Get-ChildItem "$dataDir\final" -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -notmatch '\.(cmpz|pending)$' -and -not (Test-Path -LiteralPath "$($_.FullName).cmpz") }).Count
        Stop-Process -Id $ctr.Id -Force -ErrorAction SilentlyContinue
        Stop-Process -Id $api.Id -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path $tmp)) { throw "loadgen produced no result; see $WorkDir\loadgen.log" }
        $lat = Get-Content $tmp -Raw | ConvertFrom-Json
        $res = python "$PSScriptRoot\summarize_counters.py" $ctrCsv $lat.windowStart $lat.windowEnd | ConvertFrom-Json
        $row = [ordered]@{ run = $run; commit = $commit; plainLeft = $plainLeft }
        $lat.PSObject.Properties | ForEach-Object { $row[$_.Name] = $_.Value }
        $res.PSObject.Properties | ForEach-Object { $row[$_.Name] = $_.Value }
        ($row | ConvertTo-Json -Compress) | Add-Content $out
        "{0,-12} run{1} {2,6}/s -> {3,6}/s  p50 {4,8} p95 {5,8} p99 {6,8} p99.9 {7,8} max {8,8} ms | err {9} | CPU {10}% WS {11} MiB heap {12} MiB alloc {13} MiB/s gen2 {14}/min GC {15}% tpq {16}" -f `
            $Scenario, $run, $rate, $lat.achievedRps, $lat.p50, $lat.p95, $lat.p99, $lat.p999, $lat.max, $lat.errors,
            $res.cpuPct, $res.workingSetMiBMax, $res.gcHeapMiBMax, $res.allocMiBps, $res.gen2PerMin, $res.gcTimePct, $res.threadPoolQueueMax
    }
}
Remove-Item (Join-Path $WorkDir 'data') -Recurse -Force -ErrorAction SilentlyContinue
