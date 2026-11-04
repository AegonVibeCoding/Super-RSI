param([string]$AtasDirectory = 'C:\Program Files (x86)\ATAS Platform')
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
dotnet run --project (Join-Path $taskRoot 'tests\DeltaRsi.Tests\DeltaRsi.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Core verification failed.' }
$taskPreviousAtasDirectory = $env:ATAS_DIRECTORY
try {
    $env:ATAS_DIRECTORY = $AtasDirectory
    dotnet run --project (Join-Path $taskRoot 'tests\RsiTide.Sync.Tests\RsiTide.Sync.Tests.csproj') -c Release "-p:AtasDirectory=$AtasDirectory"
    if ($LASTEXITCODE -ne 0) { throw 'Sync integration verification failed.' }
}
finally { $env:ATAS_DIRECTORY = $taskPreviousAtasDirectory }
$taskOutput = Join-Path $taskRoot 'artifacts'
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $taskRoot 'src\RsiTide.Sync\bin\Release\net10.0-windows\RsiTide.Sync.dll') -Destination $taskOutput -Force
Copy-Item -LiteralPath (Join-Path $taskRoot 'src\RsiTide.Heatmap\bin\Release\net10.0-windows\ATAS.Indicators.RsiTideAutoOverlay.dll') -Destination $taskOutput -Force
# A new staging directory prevents old package contents from leaking into this version.
$taskPackage = Join-Path $taskRoot ('.tools\sync-package-' + [guid]::NewGuid().ToString('N'))
$taskFiles = @('README.md', 'NOTICE.md', 'LICENSE', 'CHANGELOG.md', 'build-sync.ps1', 'install-sync.ps1',
    'docs\RSI-Tide-Sync.md', 'docs\DEVELOPMENT.md', 'docs\ARCHITECTURE.md',
    'src\DeltaRsi.Core\DeltaRsiEngine.cs', 'src\DeltaRsi.Core\DeltaRsi.Core.csproj',
    'tests\DeltaRsi.Tests\Program.cs', 'tests\DeltaRsi.Tests\DeltaRsi.Tests.csproj',
    'src\RsiTide.Sync\RsiTide.Sync.csproj', 'src\RsiTide.Sync\SignalChannel.cs',
    'src\RsiTide.Sync\RsiTideSyncIndicator.cs', 'src\RsiTide.Sync\ChartSynchronization.cs',
    'src\RsiTide.Sync\RsiTideHeatmap.cs', 'src\RsiTide.Heatmap\RsiTide.Heatmap.csproj',
    'src\RsiTide.Heatmap\NativeHeatmapOverlay.cs', 'tests\RsiTide.Sync.Tests\Program.cs',
    'tests\RsiTide.Sync.Tests\RsiTide.Sync.Tests.csproj')
foreach ($taskFile in $taskFiles) {
    $taskDestination = Join-Path $taskPackage $taskFile
    New-Item -ItemType Directory -Path (Split-Path -Parent $taskDestination) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $taskRoot $taskFile) -Destination $taskDestination
}
New-Item -ItemType Directory -Path (Join-Path $taskPackage 'artifacts') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $taskOutput 'RsiTide.Sync.dll') -Destination (Join-Path $taskPackage 'artifacts')
Copy-Item -LiteralPath (Join-Path $taskOutput 'ATAS.Indicators.RsiTideAutoOverlay.dll') -Destination (Join-Path $taskPackage 'artifacts')
Compress-Archive -Path (Join-Path $taskPackage '*') -DestinationPath (Join-Path $taskOutput 'RSI-Tide-Sync-ATAS.zip') -Force
Write-Host "DLL: $(Join-Path $taskOutput 'RsiTide.Sync.dll')"
Write-Host "Package: $(Join-Path $taskOutput 'RSI-Tide-Sync-ATAS.zip')"
