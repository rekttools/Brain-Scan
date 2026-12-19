# Removes per-user Windows Explorer right-click menu entries for Brain Scan (HKCU only).
# Usage:
#   powershell -ExecutionPolicy Bypass -File uninstall-context-menu.ps1
$ErrorActionPreference = "Stop"

$keys = @(
    "HKCU:\Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan",
    "HKCU:\Software\Classes\Directory\shell\BrainScan",
    "HKCU:\Software\Classes\Directory\Background\shell\BrainScan"
)

$removed = 0
foreach ($k in $keys) {
    if (Test-Path -LiteralPath $k) {
        Remove-Item -LiteralPath $k -Recurse -Force
        $removed++
    }
}

Write-Host "Removed $removed Brain Scan Explorer context-menu entry(s) from HKCU."