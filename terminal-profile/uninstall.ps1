# Removes the Brain Scan terminal profile for the CURRENT user. Nothing is deleted: every file is MOVED to a
# backup folder under %LOCALAPPDATA%\BrainScan\TerminalProfile-backup\<time>\ so it can be put back.
# The HKCU font registration is written to font-registry.txt in the backup folder before it is unregistered.
# Brain Scan itself (the install folder) is never touched.
# Usage:  powershell -ExecutionPolicy Bypass -File uninstall.ps1 [-KeepFont]
param([switch]$KeepFont)
$ErrorActionPreference = 'Stop'

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $env:LOCALAPPDATA "BrainScan\TerminalProfile-backup\$stamp"
New-Item -ItemType Directory -Force -Path $backup | Out-Null
function Move-ToBackup([string]$path, [string]$what) {
    if (-not (Test-Path -LiteralPath $path)) { Write-Host "  not found, skipped: $what"; return }
    try {
        Move-Item -LiteralPath $path -Destination (Join-Path $backup ((Split-Path $path -Leaf) + '.' + [guid]::NewGuid().ToString('N').Substring(0, 6)))
        Write-Host "  moved to backup: $what"
    }
    catch { Write-Warning "Could not move $what ($path): $($_.Exception.Message)" }
}

Write-Host 'Terminal profile'
$fragDir = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\Fragments\BrainScan'
foreach ($n in @('brainscan.json', 'Brain-Scan.ico', 'BrainScan-start.ps1', 'VT323-OFL.txt')) { Move-ToBackup (Join-Path $fragDir $n) $n }

Write-Host 'Start menu shortcut'
Move-ToBackup (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Brain Scan (Terminal).lnk') 'Brain Scan (Terminal).lnk'

if (-not $KeepFont) {
    Write-Host 'Font: VT323'
    $fontKey = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts'
    $valueName = 'VT323 Regular (TrueType)'
    $item = Get-ItemProperty -Path $fontKey -Name $valueName -ErrorAction SilentlyContinue
    if ($item) {
        "$valueName = $($item.$valueName)" | Set-Content -Encoding ASCII (Join-Path $backup 'font-registry.txt')
        Remove-ItemProperty -Path $fontKey -Name $valueName
        Write-Host '  unregistered from HKCU Fonts (old value saved in font-registry.txt)'
    }
    else { Write-Host '  not registered, skipped' }
    Move-ToBackup (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts\VT323-Regular.ttf') 'VT323-Regular.ttf'
}
else { Write-Host 'Font kept (-KeepFont).' }

Write-Host ''
Write-Host "Done. Everything that was removed is in: $backup"
Write-Host 'Close and reopen Windows Terminal to see the profile go away.'
