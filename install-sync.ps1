param([string]$IndicatorsDirectory = "$env:APPDATA\ATAS\Indicators")
$ErrorActionPreference = 'Stop'
$taskName = 'RsiTide.Sync.dll'
$taskBuildDirectory = Join-Path $PSScriptRoot 'artifacts'
$taskReleaseDirectory = Join-Path $PSScriptRoot 'release\rsi-tide-sync\1.5.4'
$taskSourceDirectory = if (Test-Path -LiteralPath (Join-Path $taskBuildDirectory $taskName)) {
    $taskBuildDirectory
} else {
    $taskReleaseDirectory
}
if (-not (Test-Path -LiteralPath (Join-Path $taskSourceDirectory $taskName))) {
    throw 'Run build-sync.ps1 first or use a release package containing RsiTide.Sync.dll.'
}
New-Item -ItemType Directory -Path $IndicatorsDirectory -Force | Out-Null
$taskBackup = Join-Path $PSScriptRoot ('artifacts\backups\sync-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$taskDll = Join-Path $taskSourceDirectory $taskName
$taskTarget = Join-Path $IndicatorsDirectory $taskName
if (Test-Path -LiteralPath $taskTarget) {
    New-Item -ItemType Directory -Path $taskBackup -Force | Out-Null
    Copy-Item -LiteralPath $taskTarget -Destination $taskBackup
}
Copy-Item -LiteralPath $taskDll -Destination $taskTarget -Force
if ((Get-FileHash -LiteralPath $taskDll).Hash -ne (Get-FileHash -LiteralPath $taskTarget).Hash) {
    throw "Installed DLL checksum mismatch: $taskName"
}
Write-Host "Installed: $taskTarget"
Write-Host 'Reload indicators, then add RSI Tide Sync to the chart.'
