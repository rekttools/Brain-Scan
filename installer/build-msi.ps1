# Builds the per-machine Brain Scan MSI with WiX 5 and checks an administrative extract.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-msi.ps1 -Version 1.0.2 -PayloadDir <dir> -OutMsi <msi> -SourceExe <brainscan.exe>
param(
    [string]$Version = "1.0.2",
    [string]$PayloadDir = "",
    [string]$OutMsi = "",
    [string]$WixPath = "",
    [string]$PdbPath = "",
    [string]$SourceExe = ""
)
$ErrorActionPreference = "Stop"

function Resolve-WixTool([string]$Explicit) {
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path -LiteralPath $Explicit -PathType Leaf)) { throw "WiX was not found at $Explicit" }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }
    $cmd = Get-Command -Name "wix" -CommandType Application -ErrorAction SilentlyContinue
    if ($cmd -and $cmd.Source -and (Test-Path -LiteralPath $cmd.Source -PathType Leaf)) {
        return (Resolve-Path -LiteralPath $cmd.Source).Path
    }
    $profile = [Environment]::GetFolderPath("UserProfile")
    if (-not [string]::IsNullOrWhiteSpace($profile)) {
        $tool = Join-Path $profile ".dotnet\tools\wix.exe"
        if (Test-Path -LiteralPath $tool -PathType Leaf) { return (Resolve-Path -LiteralPath $tool).Path }
    }
    throw "WiX was not found. Pass -WixPath, or use wix on PATH, or wix.exe in the current user's .dotnet\tools folder."
}

$root = Split-Path -Parent $PSScriptRoot
$WixPath = Resolve-WixTool $WixPath
if ([string]::IsNullOrWhiteSpace($PayloadDir)) { $PayloadDir = Join-Path $root "dev-logs\msi-work\payload" }
if ([string]::IsNullOrWhiteSpace($OutMsi)) { $OutMsi = Join-Path $root ("releases\" + $Version + "\BrainScan-" + $Version + "-win-x64.msi") }
if ([string]::IsNullOrWhiteSpace($PdbPath)) { $PdbPath = Join-Path $root "dev-logs\msi-work\BrainScan.wixpdb" }
if ([string]::IsNullOrWhiteSpace($SourceExe)) { $SourceExe = Join-Path $root ("releases\" + $Version + "\win-x64\brainscan.exe") }
if (-not (Test-Path -LiteralPath $SourceExe)) { throw "Source brainscan.exe was not found at $SourceExe" }

$parts = @($Version.Split('.'))
while ($parts.Count -lt 4) { $parts += "0" }
$msiVersion = ($parts[0..3] -join ".")
$wxs = Join-Path $PSScriptRoot "msi\BrainScan.wxs"
$work = Join-Path $root "dev-logs\msi-work"
$intermediate = Join-Path $work ("obj-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
$admin = Join-Path $work ("admin-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory -Force -Path $intermediate, (Split-Path -Parent $PdbPath), (Split-Path -Parent $OutMsi) | Out-Null

$wixArgs = @(
    "build", "-arch", "x64",
    "-d", ("PayloadDir=" + $PayloadDir),
    "-d", ("ProductVersion=" + $msiVersion),
    "-pdb", $PdbPath,
    "-intermediatefolder", $intermediate,
    "-out", $OutMsi,
    $wxs
)
$wixVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($WixPath).ProductVersion
if ($wixVersion -match '^(\d+)\.' -and [int]$Matches[1] -ge 7) {
    $wixArgs += @('--acceptEula', 'wix7')
}
& $WixPath @wixArgs
if ($LASTEXITCODE -ne 0) { throw "wix build failed with exit $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $OutMsi)) { throw "MSI was not written to $OutMsi" }
if (-not (Test-Path -LiteralPath $PdbPath)) { throw "WiX pdb was not written to $PdbPath" }

$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.OpenDatabase($OutMsi, 0)
$custom = @()
try {
    $view = $db.OpenView("SELECT Action FROM CustomAction")
    $view.Execute() | Out-Null
    while ($rec = $view.Fetch()) { $custom += $rec.StringData(1) }
}
catch {
    $custom = @()
}
$unexpected = @($custom | Where-Object { $_ -ne "RemoveBrainScanContextMenu" -and $_ -ne "SetRemoveBrainScanContextMenu" })
if ($unexpected.Count -gt 0) { throw ("MSI has unexpected custom actions: " + ($unexpected -join ", ")) }
if ($custom -notcontains "RemoveBrainScanContextMenu") { throw "MSI is missing the RemoveBrainScanContextMenu uninstall action" }
$seq = @{}
$view = $db.OpenView("SELECT Action, Sequence FROM InstallExecuteSequence")
$view.Execute() | Out-Null
while ($rec = $view.Fetch()) { $seq[$rec.StringData(1)] = [int]$rec.StringData(2) }
if (-not $seq.ContainsKey("RemoveBrainScanContextMenu") -or -not $seq.ContainsKey("RemoveFiles")) { throw "MSI uninstall sequence is missing RemoveBrainScanContextMenu or RemoveFiles" }
if ($seq["RemoveBrainScanContextMenu"] -ge $seq["RemoveFiles"]) { throw "RemoveBrainScanContextMenu must run before RemoveFiles" }

$argLine = "/a `"$OutMsi`" /qn TARGETDIR=`"$admin`""
$proc = Start-Process -FilePath (Join-Path $env:SystemRoot "System32\msiexec.exe") -ArgumentList $argLine -Wait -PassThru -NoNewWindow
if ($proc.ExitCode -ne 0) { throw "msiexec /a failed with exit $($proc.ExitCode)" }
$extracted = Get-ChildItem -LiteralPath $admin -Recurse -File -Filter brainscan.exe | Select-Object -First 1
if (-not $extracted) { throw "Administrative extract has no brainscan.exe" }
$pdb = @(Get-ChildItem -LiteralPath $admin -Recurse -File | Where-Object { $_.Extension -eq ".pdb" -or $_.Extension -eq ".wixpdb" })
if ($pdb.Count -gt 0) { throw "Administrative extract contains a pdb" }
$got = (Get-FileHash -Algorithm SHA256 -LiteralPath $extracted.FullName).Hash
$want = (Get-FileHash -Algorithm SHA256 -LiteralPath $SourceExe).Hash
if ($got -ne $want) { throw "Extracted brainscan.exe SHA-256 does not match $SourceExe" }
Write-Host "MSI OK $OutMsi"
