param(
    [Parameter(Mandatory = $true)][string]$Csv,
    [double]$Tolerance = 1e-8
)
$ErrorActionPreference = 'Stop'
dotnet run --project (Join-Path $PSScriptRoot 'tools\DeltaRsi.Parity\DeltaRsi.Parity.csproj') -c Release -- $Csv ($Tolerance.ToString('R', [System.Globalization.CultureInfo]::InvariantCulture))
if ($LASTEXITCODE -ne 0) { throw 'TradingView parity verification failed.' }
