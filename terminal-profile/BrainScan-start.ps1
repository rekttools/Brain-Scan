# Brain Scan terminal start-up. The "Brain Scan" Windows Terminal profile runs this.
# It puts Brain Scan on the PATH for this window, shows the banner, and prints a short quick start.
param([string]$InstallDir = 'C:\Tools\BrainScan')

$exe = Join-Path $InstallDir 'brainscan.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host ''
    Write-Host "Brain Scan was not found in $InstallDir."
    Write-Host 'Put brainscan.exe in that folder (or re-run install.ps1 with -InstallDir pointing at it).'
    Write-Host ''
    return
}
Set-Location -LiteralPath $InstallDir
$env:Path = "$InstallDir;$env:Path"

& $exe --version
Write-Host ''
Write-Host 'Quick start (type these here):'
Write-Host '  brainscan "C:\path\to\model.gguf"          scan one model file'
Write-Host '  brainscan -r "C:\path\to\folder"           scan a folder and its sub-folders'
Write-Host '  brainscan check --ollama qwen3.5:9b        full check of an Ollama model, by name'
Write-Host '  brainscan --help                           every option'
Write-Host ''
