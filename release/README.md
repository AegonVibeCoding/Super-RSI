# Prebuilt releases

本目录保存经过项目测试的 ATAS 指标文件。第三方 ATAS 程序集不在仓库中。

## RSI Tide 1.1.0

- `DeltaRsi.ATAS.dll`
- `RSI-Tide-ATAS.zip`

## RSI Tide Sync 1.5.3

- `RsiTide.Sync.dll`
- `ATAS.Indicators.RsiTideAutoOverlay.dll`
- `RSI-Tide-Sync-ATAS.zip`

Sync 版需要两个 DLL 同时安装。更新新版热图接收器后，如 ATAS 已加载过旧类型，请重启 ATAS。

安装前建议退出 ATAS，并把 DLL 放入：

```text
%APPDATA%\ATAS\Indicators
```

校验文件见 [SHA256SUMS.txt](SHA256SUMS.txt)。
