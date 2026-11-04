# Super RSI

ATAS **RSI Tide Sync** 指标的 C# 源码、构建脚本和验证工具。

仓库只保留普通图表版本的 RSI Tide Sync。一个“计算并同步”主图可以发布信号，其他同品种图表使用“跟随显示”接收结果，无需手动填写同步编号。

## 功能

- 主图计算 RSI、D-RSI、信号线和拟合误差。
- 按行情品种自动连接同品种计算主图。
- 支持交叉交易：按图表行情匹配，不按下单品种匹配。
- 支持跨周期跟随：按 K 线时间映射，保留计算主图的信号价格。
- 支持盘中信号替换和撤回。
- 四类信号分别设置显示开关、大小、颜色和形状。
- 提醒只由计算主图发出。

## 安装

退出 ATAS，把 `RsiTide.Sync.dll` 放入：

```text
%APPDATA%\ATAS\Indicators
```

也可以运行：

```powershell
.\install-sync.ps1
```

预编译文件位于 [release/rsi-tide-sync/1.5.4](release/rsi-tide-sync/1.5.4/)。

## 使用

1. 在负责计算的图表添加 **RSI Tide Sync**。
2. 工作模式选择 **计算并同步**。
3. 在其他普通图表添加 **RSI Tide Sync**，工作模式选择 **跟随显示**。
4. 每个行情品种只保留一个计算主图，不同品种可以同时计算。

“显示最近K线数”限制计算主图的 K 线范围。跟随图可以进一步缩小范围，但不能超过主图的上限。

## 构建

需要 Windows、.NET 10 SDK 和已安装的 ATAS：

```powershell
.\build-sync.ps1
```

自定义 ATAS 安装路径：

```powershell
.\build-sync.ps1 -AtasDirectory 'D:\ATAS Platform'
```

构建产物写入 `artifacts/`：

- `RsiTide.Sync.dll`
- `RSI-Tide-Sync-ATAS.zip`

## 验证

```powershell
dotnet run --project tests/DeltaRsi.Tests -c Release
dotnet run --project tests/RsiTide.Sync.Tests -c Release
dotnet build Super-RSI.slnx -c Release
```

集成测试使用本机真实 ATAS SDK 和合成行情，覆盖自动计算/跟随模式、多品种同步、简称/月份合约匹配、交叉交易、跨周期映射、盘中撤回、重算、显示范围和跨程序集加载上下文通信。

## 目录

```text
src/
  DeltaRsi.Core/      数学与信号核心
  RsiTide.Sync/       ATAS 计算主图与普通图表跟随
tests/                核心和 ATAS 集成测试
docs/                 使用、架构和开发文档
release/              版本化 DLL 与 ZIP
```

详细说明：

- [RSI Tide Sync 使用文档](docs/RSI-Tide-Sync.md)
- [架构说明](docs/ARCHITECTURE.md)
- [开发与构建](docs/DEVELOPMENT.md)
- [版本变更](CHANGELOG.md)

## 许可证

派生源码按 [MPL-2.0](LICENSE) 发布，详见 [NOTICE.md](NOTICE.md)。
