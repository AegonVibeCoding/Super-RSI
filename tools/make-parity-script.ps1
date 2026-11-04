$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskSource = Get-Content -LiteralPath (Join-Path $taskRoot 'docs\reference\Delta-RSI-Oscillator.pine') -Raw
$taskSource = $taskSource.Replace('study(title="Delta-RSI Oscillator Strategy", shorttitle = "D-RSI", overlay = true)', 'study(title="D-RSI Parity Export", shorttitle = "D-RSI Parity", overlay = false, precision = 12)')
$taskPlots = @'

// ATAS parity audit only. Original calculations above are unchanged.
// Export all chart data including these plots, from bar_index=0.
parity_mode(_mode) =>
    _mode == "Zero-Crossing" ? 0 : _mode == "Signal Line Crossing" ? 1 : 2
plot(bar_index, title="Parity Bar Index")
plot(close, title="Parity Close")
plot(src, title="Parity RSI")
plot(drsi, title="Parity D-RSI")
plot(signalline, title="Parity Signal")
plot(nrmse, title="Parity NRMSE")
plot(golong ? 1 : 0, title="Parity Long")
plot(goshort ? 1 : 0, title="Parity Short")
plot(endlong ? 1 : 0, title="Parity Exit Long")
plot(endshort ? 1 : 0, title="Parity Exit Short")
plot(degree, title="Parity Order")
plot(rsi_l, title="Parity RSI Length")
plot(window, title="Parity Window")
plot(signalLength, title="Parity Signal Length")
plot(usenrmse ? 1 : 0, title="Parity Use RMSE")
plot(rmse_thrs * 100, title="Parity RMSE Threshold Percent")
plot(parity_mode(buycond), title="Parity Buy Mode")
plot(parity_mode(sellcond), title="Parity Sell Mode")
plot(parity_mode(endcond), title="Parity Exit Mode")
'@
Set-Content -LiteralPath (Join-Path $PSScriptRoot 'TradingViewParity.pine') -Value ($taskSource + $taskPlots) -Encoding utf8
