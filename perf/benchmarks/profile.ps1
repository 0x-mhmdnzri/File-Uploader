<#
.SYNOPSIS
  Run one scenario at a fixed open-loop rate under the same limits as run-load.ps1 and capture an
  EventPipe trace (CPU samples + GC allocation ticks + JIT) in the steady-state middle of the run,
  then print the TraceReport summary.
.EXAMPLE
  ./perf/benchmarks/profile.ps1 -Scenario status-head -Rate 165
  ./perf/benchmarks/profile.ps1 -Scenario chunk -Rate 3
  Requires dotnet-trace on PATH or -TraceExe.
#>
param(
    [Parameter(Mandatory)] [string]$Scenario,
    [Parameter(Mandatory)] [double]$Rate,
    [int]$SettleSeconds = 80,   # tiered JIT/PGO keeps compiling for ~60 s under load (measured)
    [int]$TraceSeconds = 20,
    [int]$Chunks = 2,
    [string]$TraceExe = "dotnet-trace",
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) "fu-perf"),
    [hashtable]$ExtraEnv = @{}
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$app = Join-Path $WorkDir 'app'; $loadgen = Join-Path $WorkDir 'loadgen'
New-Item -ItemType Directory -Force $WorkDir, (Join-Path $repo 'perf\results\traces') | Out-Null
dotnet publish "$repo\WebApi\WebApi.csproj" -c Release -o $app -v q --nologo | Out-Null
dotnet publish "$repo\perf\benchmarks\LoadGen\LoadGen.csproj" -c Release -o $loadgen -v q --nologo | Out-Null

$data = Join-Path $WorkDir 'data-profile'
if (Test-Path $data) { Remove-Item $data -Recurse -Force }
New-Item -ItemType Directory $data | Out-Null
$vars = @{
    ASPNETCORE_URLS = 'http://127.0.0.1:5099'; ASPNETCORE_ENVIRONMENT = 'Production'
    DOTNET_gcServer = '0'; DOTNET_PROCESSOR_COUNT = '1'; DOTNET_GCHeapHardLimit = '0xC000000'
    Database__Provider = 'Sqlite'; ConnectionStrings__Default = "Data Source=$data\uploads.db"
    StorageOptions__TempPath = "$data\temp"; StorageOptions__FinalPath = "$data\final"
    StorageOptions__MaxPendingSessionsPerIp = '0'; StorageOptions__MaxTotalStoredBytes = '0'
    StorageOptions__MaxStoredBytesPerIp = '0'; StorageOptions__DeduplicateByContent = 'false'
    StorageOptions__MaxConcurrentDiskIo = '4'; StorageOptions__MergeParallelism = '2'
    Logging__FileSinks = 'false'; Serilog__MinimumLevel__Default = 'Warning'
}
foreach ($k in $ExtraEnv.Keys) { $vars[$k] = $ExtraEnv[$k] }
$vars.GetEnumerator() | ForEach-Object { Set-Item "env:$($_.Key)" $_.Value }
$api = Start-Process dotnet -ArgumentList "`"$app\WebApi.dll`"" -WorkingDirectory $data -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput "$data\stdout.log" -RedirectStandardError "$data\stderr.log"
$api.ProcessorAffinity = [IntPtr]0x1
$vars.Keys | ForEach-Object { Remove-Item "env:$_" -ErrorAction SilentlyContinue }
try {
    for ($i = 0; $i -lt 100; $i++) { try { Invoke-WebRequest http://127.0.0.1:5099/health/live -UseBasicParsing -TimeoutSec 2 | Out-Null; break } catch { Start-Sleep -Milliseconds 300 } }
    $total = $SettleSeconds + $TraceSeconds + 10
    $lg = Start-Process dotnet -ArgumentList "`"$loadgen\LoadGen.dll`" $Scenario --rate $Rate --duration $total --warmup 0 --chunks $Chunks --out `"$WorkDir\profile-level.jsonl`"" `
        -PassThru -WindowStyle Hidden -RedirectStandardOutput "$WorkDir\profile-loadgen.log"
    $lg.ProcessorAffinity = [IntPtr]0xFC
    # Wait for the generator to finish setup ("run:" line), then let JIT tiering settle.
    while (-not (Select-String -Path "$WorkDir\profile-loadgen.log" -Pattern '^run:' -Quiet -ErrorAction SilentlyContinue)) { Start-Sleep 1 }
    Start-Sleep $SettleSeconds
    $trace = Join-Path $repo "perf\results\traces\$Scenario-$Rate.nettrace"
    # SampleProfiler = CPU stacks; runtime keywords 0x1 GC (AllocationTick at verbose) | 0x10 JIT.
    & $TraceExe collect -p $api.Id -o $trace --duration ("00:00:{0:D2}" -f $TraceSeconds) `
        --providers "Microsoft-DotNETCore-SampleProfiler,Microsoft-Windows-DotNETRuntime:0x11:5" | Out-Null
    $lg.WaitForExit()
}
finally {
    Stop-Process -Id $api.Id -Force -ErrorAction SilentlyContinue
}
dotnet run -c Release --project "$PSScriptRoot\TraceReport\TraceReport.csproj" -- $trace 20
