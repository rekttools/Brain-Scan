# Registers per-user Windows Explorer right-click menu entries for Brain Scan (no admin required).
# Writes only under HKCU:\Software\Classes\...
# Usage:
#   powershell -ExecutionPolicy Bypass -File install-context-menu.ps1 [-ExePath "C:\Tools\BrainScan\brainscan.exe"]
param([string]$ExePath = "")
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidates = @(
        (Join-Path (Split-Path -Parent $PSScriptRoot) "brainscan.exe"),
        (Join-Path (Split-Path -Parent $PSScriptRoot) "win-x64\brainscan.exe"),
        "C:\Tools\BrainScan\brainscan.exe"
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { $ExePath = (Resolve-Path -LiteralPath $c).Path; break }
    }
}
if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path -LiteralPath $ExePath)) {
    throw "Could not find brainscan.exe. Pass -ExePath <full path to brainscan.exe>."
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
$iconCandidates = @(
    (Join-Path (Split-Path -Parent $PSScriptRoot) "terminal-profile\icon\Brain-Scan.ico"),
    (Join-Path (Split-Path -Parent $ExePath) "Brain-Scan.ico"),
    $ExePath
)
$iconPath = $ExePath
foreach ($ic in $iconCandidates) {
    if (Test-Path -LiteralPath $ic) { $iconPath = (Resolve-Path -LiteralPath $ic).Path; break }
}

# Invoke conhost.exe -> brainscan.exe directly (no cmd.exe wrapper, so filenames with &, |, ^, % cannot inject commands).
# conhost.exe is started by its full path so a stray conhost.exe in the current folder can never be picked up.
# Folders and folder backgrounds are passed as "%1\." / "%V\.": a drive root such as C:\ ends in a backslash, and
# "C:\" would escape the closing quote. "C:\." keeps the quotes intact and still names the same folder.
$conhost = Join-Path $env:SystemRoot "System32\conhost.exe"
$entries = @(
    @{
        Key     = "HKCU:\Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan"
        Label   = "Scan with Brain Scan"
        Command = "`"$conhost`" `"$ExePath`" check `"%1`" --full --pause"
    },
    @{
        Key     = "HKCU:\Software\Classes\Directory\shell\BrainScan"
        Label   = "Scan folder with Brain Scan"
        Command = "`"$conhost`" `"$ExePath`" check `"%1\.`" --full --pause"
    },
    @{
        Key     = "HKCU:\Software\Classes\Directory\Background\shell\BrainScan"
        Label   = "Scan folder with Brain Scan"
        Command = "`"$conhost`" `"$ExePath`" check `"%V\.`" --full --pause"
    }
)

foreach ($e in $entries) {
    $cmdKey = Join-Path $e.Key "command"
    New-Item -Path $cmdKey -Force | Out-Null
    Set-ItemProperty -Path $e.Key -Name "(default)" -Value $e.Label
    Set-ItemProperty -Path $e.Key -Name "Icon" -Value $iconPath
    Set-ItemProperty -Path $cmdKey -Name "(default)" -Value $e.Command
}

Write-Host "Brain Scan Explorer context menu installed for current user (HKCU):"
Write-Host "  .gguf files       -> Scan with Brain Scan"
Write-Host "  Folders           -> Scan folder with Brain Scan"
Write-Host "  Folder background -> Scan folder with Brain Scan"
Write-Host "  Executable        -> $ExePath"