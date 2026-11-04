# Super RSI

[RSI Tide](docs/RSI-Tide.md) 与 [RSI Tide Sync](docs/RSI-Tide-Sync.md) 的 C# 源码、ATAS 构建脚本、验证工具和使用文档。

项目把 tbiktag 的 Delta-RSI Oscillator Pine Script 规则移植到 ATAS，并在此基础上提供可跨图表、跨周期和独立新版热图同步的版本。

## 两个版本

| 版本 | ATAS 显示名称 | 用途 |
|---|---|---|
| Classic | **RSI Tide** | 单个主图内计算和显示四类信号，保留原有参数与外观设置。 |
| Sync | **RSI Tide Sync** | 一个计算主图向普通跟随图和独立热图发布结果。按行情品种自动匹配，无需同步编号。 |

Sync 版包含两个 DLL：

- `RsiTide.Sync.dll`：计算主图和普通图表跟随模式。
- `ATAS.Indicators.RsiTideAutoOverlay.dll`：新版热图的价格区域叠加接收器。

## 快速安装

1. 退出 ATAS。
2. 把所需 DLL 放入 `%APPDATA%\ATAS\Indicators`。
3. 启动 ATAS，在指标列表中搜索对应名称。

当前预编译文件位于：

- [RSI Tide 1.1.0](release/rsi-tide/1.1.0/)
- [RSI Tide Sync 1.5.3](release/rsi-tide-sync/1.5.3/)

也可以运行仓库中的安装脚本：

```powershell
# RSI Tide
.\install.ps1

# RSI Tide Sync
.\install-sync.ps1
```

安装脚本有 `-IndicatorsDirectory` 参数，适用于自定义 ATAS 数据目录。

## RSI Tide Sync 用法

1. 在负责计算的图表加载 **RSI Tide Sync**，工作模式选择 **计算并同步**。
2. 在需要跟随的普通图表加载 **RSI Tide Sync**，保持 **跟随显示**。
3. 在 ATAS 新版热图中加载 **RSI Tide Sync Auto（热图自动同步）**。
4. 每个行情品种只保留一个计算主图。不同品种可以同时计算并独立同步。

主图的“显示最近K线数”是所有接收图的上限。跟随图和热图可以进一步缩小范围，但不能扩大。

支持以下现场差异：

- 交叉交易：按图表行情品种匹配，不按下单品种匹配。
- 简称与合约：`GC` 可以匹配 `GCZ6@COMEX`，但不会合并 GC/MGC 或不同月份合约。
- 跨周期：按 K 线时间映射，保留计算主图的信号价格。
- 盘中撤回：当前 K 线条件消失时，接收图同步移除标记。

详细说明见 [RSI Tide Sync 文档](docs/RSI-Tide-Sync.md)。

## 构建

需要：

- Windows
- .NET 10 SDK
- 已安装 ATAS，并包含编译所需的 `ATAS.Indicators.dll` 等程序集

```powershell
# 构建并验证 Classic
.\build.ps1

# 构建并验证 Sync
.\build-sync.ps1

# 指定 ATAS 安装目录
.\build.ps1 -AtasDirectory 'D:\ATAS Platform'
.\build-sync.ps1 -AtasDirectory 'D:\ATAS Platform'
```

构建输出写入 `artifacts/`，预编译发布包放在 `release/`。`.tools/`、`artifacts/`、`bin/` 和 `obj/` 不进入 Git。

## 验证

```powershell
dotnet run --project tests/DeltaRsi.Tests -c Release
dotnet run --project tests/DeltaRsi.ATAS.Tests -c Release
dotnet run --project tests/RsiTide.Sync.Tests -c Release
```

当前验证结果：

- 核心数学与信号规则：48,310 项断言。
- 同步、跨周期、品种匹配和热图：340 项集成断言。
- 使用本机真实 ATAS SDK 和 GDI/Heatmap 类型完成测试。

TradingView 实际行情逐根对照仍需通过 CSV 工具完成，见 [TradingView 对照说明](docs/RSI-Tide.md#tradingview-逐根验收)。

## 仓库结构

```text
src/
  DeltaRsi.Core/      数学与信号核心
  DeltaRsi.ATAS/      Classic ATAS 适配器
  RsiTide.Sync/       同步计算与普通图表接收
  RsiTide.Heatmap/    新版热图自动接收
tests/                核心与 ATAS 集成测试
tools/                TradingView 对照工具
docs/                 使用、架构和开发文档
release/              版本化预编译 DLL 与 ZIP
```

架构说明见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)，开发流程见 [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)，版本变更见 [CHANGELOG.md](CHANGELOG.md)。

## 兼容性与限制

- 当前构建目标为 Windows、ATAS v2 Heatmap 接口和 `.NET 10`。
- 本仓库验证的 ATAS SDK 版本为 `8.0.15.303`。
- 更旧的 ATAS 或不同运行时可能需要调整目标框架和引用后重新编译。
- 新版热图会缓存已注册类型；安装新版本后，如仍加载旧代码，需要重启 ATAS。
- 同步版依赖 ATAS 图表与热图窗口的公共接口。若显示“等待热图窗口”，关闭并重新打开对应热图窗口。

## 原始来源与许可证

原始策略：tbiktag，[Delta-RSI Oscillator](https://www.tradingview.com/script/OXQVFTQD-Delta-RSI-Oscillator/)。

用户提供的原始 Pine 源码保存在 [docs/reference/Delta-RSI-Oscillator.pine](docs/reference/Delta-RSI-Oscillator.pine)。派生 C# 源码与 Pine 对照工具按 [MPL-2.0](LICENSE) 发布。第三方平台程序集不随仓库分发，详见 [NOTICE.md](NOTICE.md)。
