# Builds self-contained single-file binaries for Windows and Linux and writes SHA256SUMS.txt.
# Usage (from the repo root):  powershell -ExecutionPolicy Bypass -File installer\publish.ps1
# Output: releases\<version>\<rid>\brainscan[.exe], releases\<version>\terminal-profile\ (VT323 Windows Terminal profile
#         with install.ps1 / uninstall.ps1), LICENSE, THIRD-PARTY-NOTICES.md and releases\<version>\SHA256SUMS.txt
param([string]$Version = "0.2.11")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$env:NUGET_PACKAGES = Join-Path $root "source\packages-cache"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$outRoot = Join-Path $root ("releases\" + $Version)
$sums = @()
foreach ($rid in @("win-x64", "linux-x64")) {
    $out = Join-Path $outRoot $rid
    dotnet publish (Join-Path $root "source\BrainScan.Cli\BrainScan.Cli.csproj") -c Release -r $rid `
        --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none `
        -p:Version=$Version -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }
    $exe = if ($rid -like "win-*") { "brainscan.exe" } else { "brainscan" }
    $hash = (Get-FileHash -Algorithm SHA256 (Join-Path $out $exe)).Hash.ToLowerInvariant()
    $sums += "$hash  $rid/$exe"
}
# Terminal profile package: scripts, fragment, VT323 font + OFL, and the one icon file.
$prof = Join-Path $outRoot "terminal-profile"
New-Item -ItemType Directory -Force -Path (Join-Path $prof "icon") | Out-Null
Copy-Item -Recurse -Force (Join-Path $root "terminal-profile\*") $prof
Copy-Item -Force (Join-Path $root "assets\icon\Brain-Scan.ico") (Join-Path $prof "icon\Brain-Scan.ico")
# Per-user Windows Explorer context-menu scripts.
$cm = Join-Path $outRoot "context-menu"
New-Item -ItemType Directory -Force -Path $cm | Out-Null
Copy-Item -Force (Join-Path $root "installer\install-context-menu.ps1"), (Join-Path $root "installer\uninstall-context-menu.ps1") $cm
Copy-Item -Force (Join-Path $root "LICENSE"), (Join-Path $root "THIRD-PARTY-NOTICES.md") $outRoot
foreach ($f in (Get-ChildItem -Recurse -File $prof) + (Get-ChildItem -Recurse -File $cm) + (Get-Item (Join-Path $outRoot "LICENSE"), (Join-Path $outRoot "THIRD-PARTY-NOTICES.md"))) {
    $rel = $f.FullName.Substring($outRoot.Length + 1).Replace("\", "/")
    $sums += ((Get-FileHash -Algorithm SHA256 $f.FullName).Hash.ToLowerInvariant() + "  " + $rel)
}
$sums | Set-Content -Encoding ascii (Join-Path $outRoot "SHA256SUMS.txt")
$sums
