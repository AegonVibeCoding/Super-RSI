param(
    [string]$IndicatorsDirectory = "$env:APPDATA\ATAS\Indicators"
)
$ErrorActionPreference = 'Stop'
$taskDll = Join-Path $PSScriptRoot 'artifacts\DeltaRsi.ATAS.dll'
if (-not (Test-Path -LiteralPath $taskDll)) {
    $taskDll = Join-Path $PSScriptRoot 'release\rsi-tide\1.1.0\DeltaRsi.ATAS.dll'
}
if (-not (Test-Path -LiteralPath $taskDll)) {
    throw 'Run build.ps1 first or use a release package containing DeltaRsi.ATAS.dll.'
}
New-Item -ItemType Directory -Path $IndicatorsDirectory -Force | Out-Null
$taskTarget = Join-Path $IndicatorsDirectory 'DeltaRsi.ATAS.dll'
if (Test-Path -LiteralPath $taskTarget) {
    $taskBackup = Join-Path $PSScriptRoot ('artifacts\backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    New-Item -ItemType Directory -Path $taskBackup -Force | Out-Null
    Copy-Item -LiteralPath $taskTarget -Destination $taskBackup
}
Copy-Item -LiteralPath $taskDll -Destination $taskTarget -Force
Write-Host "Installed: $taskTarget"
Write-Host 'Restart ATAS, then add RSI Tide to a chart.'
