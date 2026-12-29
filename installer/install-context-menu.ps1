# Registers per-user Windows Explorer right-click menu entries for Brain Scan (no admin required).
# Writes only under HKCU:\Software\Classes. The menu icon is Brain-Scan.ico beside brainscan.exe.
# Usage:
#   powershell -ExecutionPolicy Bypass -File install-context-menu.ps1 [-ExePath "C:\Tools\BrainScan\brainscan.exe"] [-DryRun]
param(
    [string]$ExePath = "",
    [switch]$DryRun
)
$ErrorActionPreference = "Stop"

function Test-RetiredPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    $retired = "C:\" + "Projects"
    $full = $Path
    try { $full = [System.IO.Path]::GetFullPath($Path) } catch { }
    foreach ($p in @($Path, $full)) {
        $trim = $p.TrimEnd('\', '/')
        if ($trim.Equals($retired, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
        if ($p.StartsWith($retired + "\", [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
        if ($p.StartsWith($retired + "/", [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function Test-UnsafeCommandPath([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return $false }
    return $Path.Contains('"') -or $Path.Contains('%') -or $Path.Contains("`n") -or $Path.Contains("`r")
}

function Get-PackageIcon([string]$Destination) {
    $parent = Split-Path -Parent $PSScriptRoot
    $candidates = @(
        (Join-Path $parent "terminal-profile\icon\Brain-Scan.ico"),
        (Join-Path $parent "assets\icon\Brain-Scan.ico")
    )
    foreach ($c in $candidates) {
        if (-not (Test-Path -LiteralPath $c -PathType Leaf)) { continue }
        $resolved = (Resolve-Path -LiteralPath $c).Path
        if ($resolved.Equals($Destination, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        if (Test-RetiredPath $resolved) { continue }
        return $resolved
    }
    return $null
}

if (-not [string]::IsNullOrWhiteSpace($ExePath)) {
    if (Test-UnsafeCommandPath $ExePath) {
        throw "The executable path contains a character that cannot be registered safely (a quote, a percent sign, or a line break)."
    }
    if (Test-RetiredPath $ExePath) {
        throw "Refusing an executable path under the retired projects folder."
    }
}

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidates = @(
        (Join-Path (Split-Path -Parent $PSScriptRoot) "brainscan.exe"),
        (Join-Path (Split-Path -Parent $PSScriptRoot) "win-x64\brainscan.exe"),
        "C:\Tools\BrainScan\brainscan.exe"
    )
    foreach ($c in $candidates) {
        if (Test-RetiredPath $c) { continue }
        if (Test-UnsafeCommandPath $c) { continue }
        if (Test-Path -LiteralPath $c -PathType Leaf) { $ExePath = (Resolve-Path -LiteralPath $c).Path; break }
    }
}

if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
    throw "Could not find brainscan.exe. Pass -ExePath <full path to brainscan.exe>."
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
if (Test-UnsafeCommandPath $ExePath) {
    throw "The executable path contains a character that cannot be registered safely (a quote, a percent sign, or a line break)."
}
if (Test-RetiredPath $ExePath) {
    throw "Refusing an executable path under the retired projects folder."
}

$iconDest = Join-Path (Split-Path -Parent $ExePath) "Brain-Scan.ico"
if (Test-Path -LiteralPath $iconDest -PathType Container) {
    throw "Brain-Scan.ico beside brainscan.exe is a folder, not a file: $iconDest"
}
$packageIcon = Get-PackageIcon $iconDest
$iconExists = Test-Path -LiteralPath $iconDest -PathType Leaf
if ($iconExists -and $packageIcon) {
    $destHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $iconDest).Hash
    $packageHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $packageIcon).Hash
    if ($destHash -ne $packageHash) {
        throw "Brain-Scan.ico beside brainscan.exe does not match the package icon. The existing file was not overwritten: $iconDest"
    }
}
$wouldCopy = $false
if (-not $iconExists) {
    if (-not $packageIcon) {
        throw "Brain-Scan.ico was not found beside brainscan.exe, and this package has no icon to copy there: $iconDest"
    }
    if ($DryRun) {
        $wouldCopy = $true
    }
    else {
        try {
            Copy-Item -LiteralPath $packageIcon -Destination $iconDest
        }
        catch {
            throw "Could not copy Brain-Scan.ico beside brainscan.exe ($iconDest). $($_.Exception.Message)"
        }
        if (-not (Test-Path -LiteralPath $iconDest -PathType Leaf)) {
            throw "Brain-Scan.ico was not created beside brainscan.exe: $iconDest"
        }
    }
}

# Invoke conhost.exe -> brainscan.exe directly (no cmd.exe wrapper, so filenames with &, |, ^, % cannot inject commands).
# conhost.exe is started by its full path so a stray conhost.exe in the current folder can never be picked up.
# Folders and folder backgrounds are passed as "%1\." / "%V\.": a drive root such as C:\ ends in a backslash, and
# "C:\" would escape the closing quote. "C:\." keeps the quotes intact and still names the same folder.
$conhost = Join-Path $env:SystemRoot "System32\conhost.exe"
if (Test-UnsafeCommandPath $conhost) {
    throw "The console host path contains a character that cannot be registered safely."
}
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

if ($DryRun) {
    Write-Output "Dry run: no files were copied and no registry keys were written."
    if ($wouldCopy) {
        Write-Output "Would copy icon:"
        Write-Output "  From: $packageIcon"
        Write-Output "  To:   $iconDest"
    }
    Write-Output "Executable: $ExePath"
    Write-Output "Icon: $iconDest"
    foreach ($e in $entries) {
        Write-Output "Key: $($e.Key)"
        Write-Output "  (default): $($e.Label)"
        Write-Output "  Icon: $iconDest"
        Write-Output "  command: $($e.Command)"
    }
    return
}

foreach ($e in $entries) {
    $cmdKey = Join-Path $e.Key "command"
    New-Item -Path $cmdKey -Force | Out-Null
    Set-ItemProperty -Path $e.Key -Name "(default)" -Value $e.Label
    Set-ItemProperty -Path $e.Key -Name "Icon" -Value $iconDest
    Set-ItemProperty -Path $cmdKey -Name "(default)" -Value $e.Command
}

Write-Host "Brain Scan Explorer context menu installed for current user (HKCU):"
Write-Host "  .gguf files       -> Scan with Brain Scan"
Write-Host "  Folders           -> Scan folder with Brain Scan"
Write-Host "  Folder background -> Scan folder with Brain Scan"
Write-Host "  Executable        -> $ExePath"
Write-Host "  Icon              -> $iconDest"
