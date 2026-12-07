# Builds self-contained single-file binaries for Windows and Linux and writes SHA256SUMS.txt.
# Usage (from the repo root):  powershell -ExecutionPolicy Bypass -File installer\publish.ps1
# Output: releases\<version>\<rid>\gguf-health[.exe] and releases\<version>\SHA256SUMS.txt
param([string]$Version = "0.1.0")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$env:NUGET_PACKAGES = Join-Path $root "source\packages-cache"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$outRoot = Join-Path $root ("releases\" + $Version)
$sums = @()
foreach ($rid in @("win-x64", "linux-x64")) {
    $out = Join-Path $outRoot $rid
    dotnet publish (Join-Path $root "source\GgufHealthCheck.Cli\GgufHealthCheck.Cli.csproj") -c Release -r $rid `
        --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none `
        -p:Version=$Version -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }
    $exe = if ($rid -like "win-*") { "gguf-health.exe" } else { "gguf-health" }
    $hash = (Get-FileHash -Algorithm SHA256 (Join-Path $out $exe)).Hash.ToLowerInvariant()
    $sums += "$hash  $rid/$exe"
}
$sums | Set-Content -Encoding ascii (Join-Path $outRoot "SHA256SUMS.txt")
$sums
