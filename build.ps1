param(
    [string]$AtasDirectory = 'C:\Program Files (x86)\ATAS Platform'
)
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
dotnet run --project (Join-Path $taskRoot 'tests\DeltaRsi.Tests\DeltaRsi.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Core verification failed.' }
dotnet build (Join-Path $taskRoot 'src\DeltaRsi.ATAS\DeltaRsi.ATAS.csproj') -c Release --nologo "-p:AtasDirectory=$AtasDirectory"
if ($LASTEXITCODE -ne 0) { throw 'ATAS build failed.' }
$taskPreviousAtasDirectory = $env:ATAS_DIRECTORY
try {
    $env:ATAS_DIRECTORY = $AtasDirectory
    dotnet run --project (Join-Path $taskRoot 'tests\DeltaRsi.ATAS.Tests\DeltaRsi.ATAS.Tests.csproj') -c Release "-p:AtasDirectory=$AtasDirectory"
    if ($LASTEXITCODE -ne 0) { throw 'ATAS integration verification failed.' }
}
finally { $env:ATAS_DIRECTORY = $taskPreviousAtasDirectory }
$taskOutput = Join-Path $taskRoot 'artifacts'
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $taskRoot 'src\DeltaRsi.ATAS\bin\Release\net10.0-windows\DeltaRsi.ATAS.dll') -Destination $taskOutput
$taskPackage = Join-Path $taskRoot ('.tools\classic-package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskPackage -Force | Out-Null
$taskFiles = @(
    'README.md', 'NOTICE.md', 'LICENSE', 'CHANGELOG.md', 'build.ps1', 'install.ps1',
    'verify-parity.ps1', 'docs\RSI-Tide.md', 'docs\DEVELOPMENT.md',
    'docs\ARCHITECTURE.md', 'docs\reference\Delta-RSI-Oscillator.pine',
    'src\DeltaRsi.Core\DeltaRsi.Core.csproj',
    'src\DeltaRsi.Core\DeltaRsiEngine.cs',
    'src\DeltaRsi.ATAS\DeltaRsi.ATAS.csproj',
    'src\DeltaRsi.ATAS\DeltaRsiIndicator.cs',
    'tests\DeltaRsi.Tests\DeltaRsi.Tests.csproj', 'tests\DeltaRsi.Tests\Program.cs',
    'tests\DeltaRsi.ATAS.Tests\DeltaRsi.ATAS.Tests.csproj', 'tests\DeltaRsi.ATAS.Tests\Program.cs',
    'tools\DeltaRsi.Parity\DeltaRsi.Parity.csproj', 'tools\DeltaRsi.Parity\Program.cs',
    'tools\make-parity-script.ps1', 'tools\TradingViewParity.pine'
)
foreach ($taskFile in $taskFiles) {
    $taskDestination = Join-Path $taskPackage $taskFile
    New-Item -ItemType Directory -Path (Split-Path -Parent $taskDestination) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $taskRoot $taskFile) -Destination $taskDestination -Force
}
New-Item -ItemType Directory -Path (Join-Path $taskPackage 'artifacts') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $taskOutput 'DeltaRsi.ATAS.dll') -Destination (Join-Path $taskPackage 'artifacts') -Force
Compress-Archive -Path (Join-Path $taskPackage '*') -DestinationPath (Join-Path $taskOutput 'RSI-Tide-ATAS.zip') -Force
Copy-Item -LiteralPath (Join-Path $taskOutput 'RSI-Tide-ATAS.zip') -Destination (Join-Path $taskOutput 'DeltaRsi-ATAS.zip') -Force
Write-Host "DLL: $(Join-Path $taskOutput 'DeltaRsi.ATAS.dll')"
Write-Host "Source package: $(Join-Path $taskOutput 'RSI-Tide-ATAS.zip')"
