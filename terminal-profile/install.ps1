# Installs the Brain Scan terminal profile for the CURRENT user (nothing needs admin rights).
#   1. Copies the VT323 font to the per-user fonts folder and registers it under HKCU.
#   2. Copies the Windows Terminal fragment (profile "Brain Scan" + colour scheme) to
#      %LOCALAPPDATA%\Microsoft\Windows Terminal\Fragments\BrainScan\.
#   3. Makes a Start menu shortcut "Brain Scan (Terminal)" that runs:  wt -p "Brain Scan"
# Anything it would replace is MOVED to a backup folder first, never deleted.
# Usage:  powershell -ExecutionPolicy Bypass -File install.ps1 [-InstallDir C:\Tools\BrainScan] [-NoShortcut]
param(
    [string]$InstallDir = 'C:\Tools\BrainScan',
    [switch]$NoShortcut
)
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$fontSrc = Join-Path $here 'fonts\VT323-Regular.ttf'
$oflSrc = Join-Path $here 'fonts\OFL.txt'
$fragSrc = Join-Path $here 'BrainScan.fragment.json'
$startSrc = Join-Path $here 'BrainScan-start.ps1'
# The one icon file to replace when the icon changes: assets\icon\Brain-Scan.ico in the source,
# icon\Brain-Scan.ico in a release package.
$iconSrc = @((Join-Path $here 'icon\Brain-Scan.ico'), (Join-Path $here '..\assets\icon\Brain-Scan.ico')) |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
foreach ($f in @($fontSrc, $oflSrc, $fragSrc, $startSrc)) {
    if (-not (Test-Path -LiteralPath $f)) { throw "Missing package file: $f" }
}
if (-not $iconSrc) { throw 'Missing icon file Brain-Scan.ico (icon\ next to this script, or assets\icon\ in the source).' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $env:LOCALAPPDATA "BrainScan\TerminalProfile-backup\$stamp"
function Save-Backup([string]$path) {
    # Moves an existing file into the backup folder. Never deletes.
    if (Test-Path -LiteralPath $path) {
        New-Item -ItemType Directory -Force -Path $backup | Out-Null
        Move-Item -LiteralPath $path -Destination (Join-Path $backup ((Split-Path $path -Leaf) + '.' + [guid]::NewGuid().ToString('N').Substring(0, 6)))
        Write-Host "  backed up: $path"
    }
}
function JsonText([string]$s) { return $s.Replace('\', '\\').Replace('"', '\"') }

if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'brainscan.exe'))) {
    Write-Warning "brainscan.exe was not found in $InstallDir. The profile will still be added; its window will say how to fix that."
}
$wt = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\wt.exe'
if (-not (Test-Path -LiteralPath $wt)) {
    Write-Warning 'Windows Terminal (wt.exe) was not found for this user. Install Windows Terminal from the Microsoft Store, then run this again.'
}

# 1. Font
Write-Host 'Font: VT323'
$fontDir = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts'
New-Item -ItemType Directory -Force -Path $fontDir | Out-Null
$fontDst = Join-Path $fontDir 'VT323-Regular.ttf'
$same = (Test-Path -LiteralPath $fontDst) -and ((Get-FileHash -LiteralPath $fontDst -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $fontSrc -Algorithm SHA256).Hash)
if ($same) { Write-Host '  already installed' }
else {
    Save-Backup $fontDst
    Copy-Item -LiteralPath $fontSrc -Destination $fontDst
    Write-Host "  copied to $fontDst"
}
$fontKey = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts'
if (-not (Test-Path $fontKey)) { New-Item -Path $fontKey -Force | Out-Null }
New-ItemProperty -Path $fontKey -Name 'VT323 Regular (TrueType)' -Value $fontDst -PropertyType String -Force | Out-Null
Write-Host '  registered under HKCU Fonts'

# 2. Windows Terminal fragment
Write-Host 'Terminal profile: Brain Scan'
$fragDir = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\Fragments\BrainScan'
New-Item -ItemType Directory -Force -Path $fragDir | Out-Null
$iconDst = Join-Path $fragDir 'Brain-Scan.ico'
$startDst = Join-Path $fragDir 'BrainScan-start.ps1'
$oflDst = Join-Path $fragDir 'VT323-OFL.txt'
$jsonDst = Join-Path $fragDir 'brainscan.json'
foreach ($p in @($iconDst, $startDst, $oflDst, $jsonDst)) { Save-Backup $p }
Copy-Item -LiteralPath $iconSrc -Destination $iconDst
Copy-Item -LiteralPath $startSrc -Destination $startDst
Copy-Item -LiteralPath $oflSrc -Destination $oflDst
$json = (Get-Content -LiteralPath $fragSrc -Raw -Encoding UTF8).
    Replace('{{START}}', (JsonText $startDst)).Replace('{{DIR}}', (JsonText $InstallDir)).Replace('{{ICON}}', (JsonText $iconDst))
$check = $json | ConvertFrom-Json   # stops here if the result is not valid JSON
if ($check.profiles[0].font.face -ne 'VT323') { throw 'Fragment check failed: font is not VT323.' }
foreach ($tag in 'liga', 'calt', 'clig', 'dlig') {
    if ($check.profiles[0].font.features.$tag -ne 0) { throw "Fragment check failed: font.features.$tag must be 0 (turns the VT323 ligatures off)." }
}
[IO.File]::WriteAllText($jsonDst, $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "  fragment: $jsonDst"

# 3. Start menu shortcut
if (-not $NoShortcut) {
    Write-Host 'Start menu shortcut: Brain Scan (Terminal)'
    $lnk = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Brain Scan (Terminal).lnk'
    Save-Backup $lnk
    $sh = New-Object -ComObject WScript.Shell
    $s = $sh.CreateShortcut($lnk)
    $s.TargetPath = $wt
    $s.Arguments = '-p "Brain Scan"'
    $s.WorkingDirectory = $InstallDir
    $s.IconLocation = $iconDst + ',0'
    $s.Description = 'Brain Scan in Windows Terminal (VT323 font)'
    $s.Save()
    Write-Host "  shortcut: $lnk"
}

Write-Host ''
Write-Host 'Done. Close and reopen Windows Terminal so it finds the new font and profile, then pick "Brain Scan" from the tab menu or the Start menu shortcut.'
if (Test-Path -LiteralPath $backup) { Write-Host "Replaced files were moved to: $backup" }
