# Builds self-contained Brain Scan  packages: Windows exe, Linux binary, zip, tar.gz, MSI, and SHA256SUMS.txt.
# Usage (from the repo root):  powershell -NoProfile -ExecutionPolicy Bypass -File installer\publish.ps1 -Version 1.0.2
param([string]$Version = "1.0.2")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$env:NUGET_PACKAGES = Join-Path $root "source\packages-cache"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$outRoot = Join-Path $root ("releases\" + $Version)
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

$sha = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($sha)) { throw "git rev-parse HEAD failed" }
$infoVersion = $Version + "+" + $sha

$csproj = Join-Path $root "source\BrainScan.Cli\BrainScan.Cli.csproj"
foreach ($rid in @("win-x64", "linux-x64")) {
    $out = Join-Path $outRoot $rid
    & dotnet publish $csproj -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:PublishTrimmed=true `
        -p:DebugType=none -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false `
        -p:Version=$Version -p:SourceRevisionId=$sha -p:InformationalVersion=$infoVersion `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }
}

Copy-Item -Force (Join-Path $root "README.md"), (Join-Path $root "LICENSE"), (Join-Path $root "THIRD-PARTY-NOTICES.md") $outRoot
$prof = Join-Path $outRoot "terminal-profile"
New-Item -ItemType Directory -Force -Path (Join-Path $prof "icon") | Out-Null
Copy-Item -Recurse -Force (Join-Path $root "terminal-profile\*") $prof
Copy-Item -Force (Join-Path $root "assets\icon\Brain-Scan.ico") (Join-Path $prof "icon\Brain-Scan.ico")
Copy-Item -Force (Join-Path $root "assets\icon\Brain-Scan.ico") (Join-Path $outRoot "win-x64\Brain-Scan.ico")
$cm = Join-Path $outRoot "context-menu"
New-Item -ItemType Directory -Force -Path $cm | Out-Null
Copy-Item -Force (Join-Path $root "installer\install-context-menu.ps1"), (Join-Path $root "installer\uninstall-context-menu.ps1") $cm

$pdb = @(Get-ChildItem -LiteralPath $outRoot -Recurse -File | Where-Object { $_.Extension -eq ".pdb" -or $_.Extension -eq ".wixpdb" })
if ($pdb.Count -gt 0) { throw ("A debug file was published: " + ($pdb.FullName -join ", ")) }

$payload = Join-Path $root "dev-logs\msi-work\payload"
New-Item -ItemType Directory -Force -Path $payload, (Join-Path $payload "context-menu"), (Join-Path $payload "terminal-profile\icon") | Out-Null
Copy-Item -Force (Join-Path $outRoot "win-x64\brainscan.exe") (Join-Path $payload "brainscan.exe")
Copy-Item -Force (Join-Path $outRoot "win-x64\Brain-Scan.ico") (Join-Path $payload "Brain-Scan.ico")
Copy-Item -Force (Join-Path $outRoot "README.md"), (Join-Path $outRoot "LICENSE"), (Join-Path $outRoot "THIRD-PARTY-NOTICES.md") $payload
Copy-Item -Recurse -Force (Join-Path $outRoot "context-menu\*") (Join-Path $payload "context-menu")
Copy-Item -Recurse -Force (Join-Path $outRoot "terminal-profile\*") (Join-Path $payload "terminal-profile")
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "build-msi.ps1") `
    -Version $Version -PayloadDir $payload `
    -OutMsi (Join-Path $outRoot ("BrainScan-" + $Version + "-win-x64.msi")) `
    -SourceExe (Join-Path $outRoot "win-x64\brainscan.exe")
if ($LASTEXITCODE -ne 0) { throw "build-msi.ps1 failed" }

function Add-PackFile($list, [string]$rel, [string]$src) {
    $list.Add([pscustomobject]@{ Rel = $rel; Src = $src }) | Out-Null
}
function Write-Manifest([string]$path, [string]$kind, [string]$out, [string]$prefix, [string]$exec, $files) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("{")
    [void]$sb.AppendLine('  "kind": "' + $kind + '",')
    [void]$sb.AppendLine('  "out": "' + $out.Replace("\", "\\") + '",')
    [void]$sb.AppendLine('  "prefix": "' + $prefix + '",')
    [void]$sb.AppendLine('  "exec": "' + $exec + '",')
    [void]$sb.AppendLine('  "files": [')
    for ($i = 0; $i -lt $files.Count; $i++) {
        $comma = ""
        if ($i -lt ($files.Count - 1)) { $comma = "," }
        $src = $files[$i].Src.Replace("\", "\\")
        [void]$sb.AppendLine('    {"rel":"' + $files[$i].Rel + '","src":"' + $src + '"}' + $comma)
    }
    [void]$sb.AppendLine("  ]")
    [void]$sb.AppendLine("}")
    [System.IO.File]::WriteAllText($path, $sb.ToString(), (New-Object System.Text.UTF8Encoding $false))
}

$zipFiles = New-Object System.Collections.Generic.List[object]
Add-PackFile $zipFiles "brainscan.exe" (Join-Path $outRoot "win-x64\brainscan.exe")
Add-PackFile $zipFiles "Brain-Scan.ico" (Join-Path $outRoot "win-x64\Brain-Scan.ico")
Add-PackFile $zipFiles "README.md" (Join-Path $outRoot "README.md")
Add-PackFile $zipFiles "LICENSE" (Join-Path $outRoot "LICENSE")
Add-PackFile $zipFiles "THIRD-PARTY-NOTICES.md" (Join-Path $outRoot "THIRD-PARTY-NOTICES.md")
foreach ($f in (Get-ChildItem -LiteralPath $cm -Recurse -File | Sort-Object FullName)) {
    $rel = "context-menu/" + $f.FullName.Substring($cm.Length + 1).Replace("\", "/")
    Add-PackFile $zipFiles $rel $f.FullName
}
foreach ($f in (Get-ChildItem -LiteralPath $prof -Recurse -File | Sort-Object FullName)) {
    $rel = "terminal-profile/" + $f.FullName.Substring($prof.Length + 1).Replace("\", "/")
    Add-PackFile $zipFiles $rel $f.FullName
}
$tarFiles = New-Object System.Collections.Generic.List[object]
Add-PackFile $tarFiles "brainscan" (Join-Path $outRoot "linux-x64\brainscan")
Add-PackFile $tarFiles "README.md" (Join-Path $outRoot "README.md")
Add-PackFile $tarFiles "LICENSE" (Join-Path $outRoot "LICENSE")
Add-PackFile $tarFiles "THIRD-PARTY-NOTICES.md" (Join-Path $outRoot "THIRD-PARTY-NOTICES.md")

$work = Join-Path $root "dev-logs\pack-work"
New-Item -ItemType Directory -Force -Path $work | Out-Null
$zip = Join-Path $outRoot ("BrainScan-" + $Version + "-win-x64.zip")
$tar = Join-Path $outRoot ("BrainScan-" + $Version + "-linux-x64.tar.gz")
Write-Manifest (Join-Path $work "zip.json") "zip" $zip ("BrainScan-" + $Version + "-win-x64") "brainscan.exe" $zipFiles
Write-Manifest (Join-Path $work "tar.json") "tar" $tar ("BrainScan-" + $Version + "-linux-x64") "brainscan" $tarFiles
$pack = Join-Path $root "installer\pack\PackArchives.csproj"
& dotnet run --project $pack -c Release -- pack (Join-Path $work "zip.json")
if ($LASTEXITCODE -ne 0) { throw "zip pack failed" }
& dotnet run --project $pack -c Release --no-build -- pack (Join-Path $work "tar.json")
if ($LASTEXITCODE -ne 0) { throw "tar pack failed" }
& dotnet run --project $pack -c Release --no-build -- verify $zip $tar
if ($LASTEXITCODE -ne 0) { throw "archive verify failed" }

$packed = @(Get-ChildItem -LiteralPath $outRoot -Recurse -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" })
$lines = foreach ($f in $packed) {
    $rel = $f.FullName.Substring($outRoot.Length + 1).Replace("\", "/")
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $f.FullName).Hash.ToLowerInvariant()
    [pscustomobject]@{ Rel = $rel; Line = ($hash + "  " + $rel) }
}
$text = ((@($lines | Sort-Object Rel) | ForEach-Object { $_.Line }) -join "`n") + "`n"
[System.IO.File]::WriteAllText((Join-Path $outRoot "SHA256SUMS.txt"), $text, (New-Object System.Text.UTF8Encoding $false))
foreach ($row in ($lines)) {
    $full = Join-Path $outRoot ($row.Rel.Replace("/", "\"))
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $full).Hash.ToLowerInvariant()
    $listed = $row.Line.Split("  ")[0]
    if ($hash -ne $listed) { throw "outer checksum mismatch for $($row.Rel)" }
}
$again = @(Get-ChildItem -LiteralPath $outRoot -Recurse -File | Where-Object { $_.Extension -eq ".pdb" -or $_.Extension -eq ".wixpdb" })
if ($again.Count -gt 0) { throw "A debug file is in the release folder" }

$exe = Join-Path $outRoot "win-x64\brainscan.exe"
$product = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
if ($product -notlike ("*" + $sha + "*")) { throw "ProductVersion '$product' does not contain $sha" }
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exe
$psi.Arguments = "--help"
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.UseShellExecute = $false
$proc = [System.Diagnostics.Process]::Start($psi)
$help = $proc.StandardOutput.ReadToEnd()
$proc.WaitForExit()
if ($proc.ExitCode -ne 0) { throw "brainscan --help exited $($proc.ExitCode)" }
if (-not $help.EndsWith("`n")) { throw "brainscan --help does not end with a newline" }
Write-Host "PUBLISH OK $outRoot"
Write-Host $text
