param([string]$IndicatorsDirectory = "$env:APPDATA\ATAS\Indicators")
$ErrorActionPreference = 'Stop'
$taskNames = @('RsiTide.Sync.dll', 'ATAS.Indicators.RsiTideAutoOverlay.dll')
$taskBuildDirectory = Join-Path $PSScriptRoot 'artifacts'
$taskReleaseDirectory = Join-Path $PSScriptRoot 'release\rsi-tide-sync\1.5.3'
$taskSourceDirectory = if (Test-Path -LiteralPath (Join-Path $taskBuildDirectory 'RsiTide.Sync.dll')) {
    $taskBuildDirectory
} else {
    $taskReleaseDirectory
}
foreach ($taskName in $taskNames) {
    if (-not (Test-Path -LiteralPath (Join-Path $taskSourceDirectory $taskName))) {
        throw 'Run build-sync.ps1 first or use a release package containing both Sync DLLs.'
    }
}
New-Item -ItemType Directory -Path $IndicatorsDirectory -Force | Out-Null
$taskBackup = Join-Path $PSScriptRoot ('artifacts\backups\sync-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
foreach ($taskName in $taskNames) {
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
}
# Retire the old receiver file after both new files have installed successfully.
# The running host may still retain its old registry entry; the new overlay ID
# deliberately differs and removes the old instance when added to that heatmap.
foreach ($taskLegacyName in @('ATAS.Indicators.RsiTideHeatmap.dll', 'ATAS.Indicators.RsiTideOverlay.dll')) {
    $taskLegacyTarget = Join-Path $IndicatorsDirectory $taskLegacyName
    if (Test-Path -LiteralPath $taskLegacyTarget) {
        New-Item -ItemType Directory -Path $taskBackup -Force | Out-Null
        Copy-Item -LiteralPath $taskLegacyTarget -Destination $taskBackup
        Remove-Item -LiteralPath $taskLegacyTarget
        Write-Host "Retired old receiver (backup saved): $taskLegacyName"
    }
}
Write-Host 'Reload indicators, then add RSI Tide Sync Auto (heatmap auto sync) in the new heatmap.'
Write-Host 'Chart: RSI Tide Sync. Heatmap: RSI Tide Sync Auto. Receiver settings show version 1.5.3.'
Write-Host 'If Auto was already loaded, restart ATAS when convenient: its heatmap catalog caches the registered type until exit.'
