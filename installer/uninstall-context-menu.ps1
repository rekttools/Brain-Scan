# Removes per-user Windows Explorer right-click menu entries for Brain Scan.
# Manual use (no -InstallFolder): removes Brain Scan's own three HKCU keys.
# MSI uninstall (-InstallFolder <folder>): checks every loaded user hive, both
#   HKEY_USERS\<SID>\Software\Classes and HKEY_USERS\<SID>_Classes, plus HKCU\Software\Classes,
#   and removes only entries whose command literally contains <folder>\brainscan.exe
#   (case-insensitive substring match, never a wildcard). An empty -InstallFolder removes nothing.
# Running it again when the entries are already gone is safe.
# Usage:
#   powershell -ExecutionPolicy Bypass -File uninstall-context-menu.ps1 [-DryRun] [-InstallFolder <folder>]
param(
    [switch]$DryRun,
    [string]$InstallFolder
)
$ErrorActionPreference = "Stop"

if (-not $PSBoundParameters.ContainsKey('InstallFolder')) {
    $keys = @(
        "HKCU:\Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan",
        "HKCU:\Software\Classes\Directory\shell\BrainScan",
        "HKCU:\Software\Classes\Directory\Background\shell\BrainScan"
    )

    if ($DryRun) {
        Write-Output "Dry run: no registry keys were removed."
        foreach ($k in $keys) {
            Write-Output "Key: $k"
        }
        return
    }

    $removed = 0
    foreach ($k in $keys) {
        if (Test-Path -LiteralPath $k) {
            Remove-Item -LiteralPath $k -Recurse -Force
            $removed++
        }
    }

    Write-Host "Removed $removed Brain Scan Explorer context-menu entry(s) from HKCU."
    return
}

# MSI uninstall mode.
$raw = if ($null -eq $InstallFolder) { "" } else { $InstallFolder.Trim() }
# Tolerate a stray trailing quote (for example from a caller that passed "C:\Path\").
$raw = $raw.TrimEnd('"').Trim()
# An empty MSI property leaves only the trailing "." that keeps the closing quote safe.
if ($raw -eq '.') {
    Write-Output "No install folder was given; no registry keys were removed."
    exit 0
}
if ([string]::IsNullOrWhiteSpace($raw)) {
    Write-Output "No install folder was given; no registry keys were removed."
    exit 0
}
try {
    $resolved = [IO.Path]::GetFullPath($raw)
} catch {
    Write-Output "The install folder could not be resolved; no registry keys were removed."
    exit 0
}
$resolved = $resolved.TrimEnd('\')
if ($resolved.Length -eq 2 -and $resolved[1] -eq ':') { $resolved = $resolved + '\' }
$exe = Join-Path $resolved 'brainscan.exe'

$rels = @(
    'Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan',
    'Software\Classes\Directory\shell\BrainScan',
    'Software\Classes\Directory\Background\shell\BrainScan'
)
$classRels = @(
    'SystemFileAssociations\.gguf\shell\BrainScan',
    'Directory\shell\BrainScan',
    'Directory\Background\shell\BrainScan'
)

$keys = New-Object System.Collections.Generic.List[string]
foreach ($hive in @(Get-ChildItem -LiteralPath 'Registry::HKEY_USERS' -ErrorAction SilentlyContinue)) {
    $sid = $hive.PSChildName
    if ($sid.EndsWith('_Classes')) {
        foreach ($rel in $classRels) { $keys.Add('Registry::HKEY_USERS\' + $sid + '\' + $rel) }
    } else {
        foreach ($rel in $rels) { $keys.Add('Registry::HKEY_USERS\' + $sid + '\' + $rel) }
    }
}
foreach ($rel in $rels) { $keys.Add('Registry::HKEY_CURRENT_USER\' + $rel) }

$removed = 0
foreach ($k in $keys) {
    try {
        $val = (Get-ItemProperty -LiteralPath ($k + '\command') -Name '(default)' -ErrorAction SilentlyContinue).'(default)'
        if ($val -is [string] -and $val.IndexOf($exe, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            if ($DryRun) {
                Write-Output "Would remove: $k"
            } else {
                Remove-Item -LiteralPath $k -Recurse -Force -ErrorAction SilentlyContinue
                $removed++
            }
        }
    } catch { }
}

if ($DryRun) {
    Write-Output "Dry run: no registry keys were removed."
} else {
    Write-Output "Removed $removed Brain Scan Explorer context-menu entry(s) for $exe."
}
exit 0
