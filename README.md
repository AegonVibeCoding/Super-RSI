# Super RSI

ATAS **RSI Tide Sync** 指标的 C# 源码、构建脚本和说明文档。

RSI Tide Sync 根据 RSI 趋势的拟合斜率生成主图买卖与退出标记，并允许一个计算主图把同一品种信号同步到其他普通图表。

## 核心文档

- [源码算法说明](docs/ALGORITHM.md)：逐步解释 RSI、多项式拟合、斜率、信号线、误差过滤和四类信号。
- [指标判读指南](docs/INDICATOR-GUIDE.md)：说明图上标记、三种条件、参数影响和实际判读方法。
- [同步使用说明](docs/SYNC-GUIDE.md)：计算模式、跟随模式、品种匹配、跨周期和故障状态。
- [开发与构建](docs/DEVELOPMENT.md)

## 安装

退出 ATAS，把 `RsiTide.Sync.dll` 放入：

```text
%APPDATA%\ATAS\Indicators
```

或者运行：

```powershell
.\install-sync.ps1
```

预编译版本位于 [release/rsi-tide-sync/1.5.5](release/rsi-tide-sync/1.5.5/)。

## 快速使用

计算图表：

1. 添加 **RSI Tide Sync**。
2. 工作模式选择 **计算并同步**。
3. 配置 RSI、拟合、信号条件、显示范围和提醒。

跟随图表：

1. 添加 **RSI Tide Sync**。
2. 工作模式选择 **跟随显示**。
3. 设置本图显示开关和外观。

每个行情品种只保留一个计算主图。不同品种可以同时计算。

## 默认参数

| 参数 | 默认值 |
|---|---:|
| Polynomial Order | 2 |
| RSI Length | 14 |
| Length (> Order) | 10 |
| Signal Length | 5 |
| Buy | Signal Line Crossing |
| Sell | Signal Line Crossing |
| Exit | Direction Change |
| 显示最近 K 线 | 100 |

## 构建与测试

需要 Windows、.NET 10 SDK 和已安装的 ATAS：

```powershell
.\build-sync.ps1
```

也可以分别运行：

```powershell
dotnet run --project tests/RsiTide.Core.Tests -c Release
dotnet run --project tests/RsiTide.Sync.Tests -c Release
dotnet build Super-RSI.slnx -c Release
```

## 目录

```text
src/
  RsiTide.Core/       数学、RSI 与信号条件
  RsiTide.Sync/       ATAS 参数、绘图、同步和提醒
tests/                核心和 ATAS 集成测试
docs/                 算法、判读、同步和开发文档
release/              预编译 DLL 与 ZIP
```

## 许可证

派生源码按 [MPL-2.0](LICENSE) 发布，详见 [NOTICE.md](NOTICE.md)。
