# CI-style gate: restore, format check, Release build (warnings are errors), tests.
# Usage: ./build.ps1 [-Slow]   (-Slow also runs [Trait("Category","Slow")] tests, e.g. >2 GB streams)
param([switch]$Slow)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Invoke-Step([string]$Name, [scriptblock]$Body) {
    Write-Host "==> $Name"
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)" }
}

Invoke-Step "restore" { dotnet restore Compressor.sln }
Invoke-Step "format"  { dotnet format Compressor.sln --verify-no-changes --no-restore }
Invoke-Step "build"   { dotnet build Compressor.sln -c Release --no-restore }
if ($Slow) {
    Invoke-Step "test" { dotnet test Compressor.sln -c Release --no-build }
} else {
    Invoke-Step "test" { dotnet test Compressor.sln -c Release --no-build --filter "Category!=Slow" }
}
