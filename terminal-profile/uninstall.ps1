# Removes the Brain Scan terminal profile for the CURRENT user.
# Deletes Brain Scan's own fragment files, the empty Fragments\BrainScan folder, the Start menu shortcut,
# the HKCU font registration and VT323-Regular.ttf (unless -KeepFont), and any TerminalProfile-backup folder
# left by an older installer. Removes %LOCALAPPDATA%\BrainScan when that folder is empty afterwards.
# Brain Scan itself (the program install folder) is never touched.
# Usage:  powershell -ExecutionPolicy Bypass -File uninstall.ps1 [-KeepFont]
param([switch]$KeepFont)
$ErrorActionPreference = 'Stop'

function Remove-OwnFile([string]$path, [string]$what) {
    if (-not (Test-Path -LiteralPath $path)) { Write-Host "  not found, skipped: $what"; return }
    try {
        [System.IO.File]::Delete($path)
        Write-Host "  removed: $what"
    }
    catch { Write-Warning "Could not remove $what ($path): $($_.Exception.Message)" }
}

function Remove-OwnDir([string]$path, [string]$what, [bool]$tree) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    try {
        if ($tree) { [System.IO.Directory]::Delete($path, $true) }
        else { [System.IO.Directory]::Delete($path) }
        Write-Host "  removed folder: $what"
    }
    catch { Write-Warning "Could not remove $what ($path): $($_.Exception.Message)" }
}

Write-Host 'Terminal profile'
$fragDir = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\Fragments\BrainScan'
foreach ($n in @('brainscan.json', 'Brain-Scan.ico', 'BrainScan-start.ps1', 'VT323-OFL.txt')) {
    Remove-OwnFile (Join-Path $fragDir $n) $n
}
if (Test-Path -LiteralPath $fragDir) {
    $left = @(Get-ChildItem -LiteralPath $fragDir -Force -ErrorAction SilentlyContinue)
    if ($left.Count -eq 0) { Remove-OwnDir $fragDir 'Fragments\BrainScan' $false }
    else { Write-Host '  Fragments\BrainScan still has other files, left in place' }
}

Write-Host 'Start menu shortcut'
Remove-OwnFile (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Brain Scan (Terminal).lnk') 'Brain Scan (Terminal).lnk'

if (-not $KeepFont) {
    Write-Host 'Font: VT323'
    $fontKey = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts'
    $valueName = 'VT323 Regular (TrueType)'
    $item = Get-ItemProperty -Path $fontKey -Name $valueName -ErrorAction SilentlyContinue
    if ($item) {
        Remove-ItemProperty -Path $fontKey -Name $valueName
        Write-Host '  unregistered from HKCU Fonts'
    }
    else { Write-Host '  not registered, skipped' }
    Remove-OwnFile (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts\VT323-Regular.ttf') 'VT323-Regular.ttf'
}
else { Write-Host 'Font kept (-KeepFont).' }

$backup = Join-Path $env:LOCALAPPDATA 'BrainScan\TerminalProfile-backup'
if (Test-Path -LiteralPath $backup) { Remove-OwnDir $backup 'TerminalProfile-backup' $true }
$brain = Join-Path $env:LOCALAPPDATA 'BrainScan'
if (Test-Path -LiteralPath $brain) {
    $leftBrain = @(Get-ChildItem -LiteralPath $brain -Force -ErrorAction SilentlyContinue)
    if ($leftBrain.Count -eq 0) { Remove-OwnDir $brain 'BrainScan' $false }
}

Write-Host ''
Write-Host 'Done. Close and reopen Windows Terminal to see the profile go away.'
