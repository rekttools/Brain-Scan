# Removes per-user Windows Explorer right-click menu entries for Brain Scan (HKCU only).
# Removes only Brain Scan's own three keys. Running it again when they are already gone is safe.
# Usage:
#   powershell -ExecutionPolicy Bypass -File uninstall-context-menu.ps1 [-DryRun]
param([switch]$DryRun)
$ErrorActionPreference = "Stop"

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
