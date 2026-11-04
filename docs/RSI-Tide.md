# RSI Tide for ATAS

返回 [项目首页](../README.md)。

将用户提供的 tbiktag「Delta-RSI Oscillator Strategy」Pine Script v4 移植为 ATAS 自定义主图指标。

## 安装与使用

已编译文件：`release/rsi-tide/1.1.0/DeltaRsi.ATAS.dll`，或构建后的 `artifacts/DeltaRsi.ATAS.dll`。

将 DLL 放入 `%APPDATA%\ATAS\Indicators`，或在本目录运行：

```powershell
.\install.ps1
```

重启 ATAS，在图表的指标列表搜索 **RSI Tide** 并添加。

1.1 版已将显示名称与警报文本更新为 RSI Tide。DLL 名称及指标类型保留，方便已有图表继续加载；安装脚本会备份并更新原 DLL。如果旧图表手动设置过名称，可在指标设置中将自定义名称改为 RSI Tide，或重新添加指标。

## 信号外观

第 6～9 组分别控制买入、卖出、退出多头、退出空头，四组各有独立的大小、颜色和形状设置。修改外观会直接重绘。

- **大小**：2～100 像素；买卖默认 16，退出默认 6。叉号线宽随大小调整。
- **颜色**：使用 ATAS 原生颜色选择器，四类信号分别设置；相应警报背景跟随信号颜色。
- **形状**：标签、箭头、三角、圆点、方块、菱形、叉号。标签、箭头、三角在 K 线下方时朝上、上方时朝下。

默认外观保留原版绿/粉标签及退出叉号。设置仅影响外观，计算与信号条件保持原样。

目标为本机安装的 ATAS：`C:\Program Files (x86)\ATAS Platform`，运行时 .NET 10。较旧的 ATAS 需要按其运行时和 DLL 重新编译，不能保证直接加载本版本。

## 与原脚本对应

| 原 Pine 参数 | ATAS 参数 | 默认值 |
|---|---|---|
| Polynomial Order | Polynomial Order | 2 |
| RSI Length | RSI Length | 21 |
| Length (> Order) | Length (> Order) | 21 |
| Signal Length | Signal Length | 9 |
| Show Signals: Buy/Sell/Exit | 第 2 组的 Buy/Sell/Exit | 全部开启 |
| Buy/Sell/Exit Conditions | 第 3 组的 Buy/Sell/Exit | Zero-Crossing |
| usenrmse | 启用拟合误差过滤 | 关闭 |
| RSI fitting Error Threshold, % | 同名参数 | 10 |

三个条件选项为 `Zero-Crossing`、`Signal Line Crossing` 和 `Direction Change`。买、卖、退出分别选择，互不联动。

- 使用收盘价；RSI 用 Wilder RMA，首个种子为长度个收盘价变化的均值，未预热数据使用 NaN。
- 矩阵按原脚本的列优先顺序存储，使用相同的 modified Gram-Schmidt QR 与上三角求逆。
- 保留 `x=0..window-1` 的原始坐标，在 `window-1` 求导；没有改成中心拟合或一般 RSI 差分。
- D-RSI 的 EMA 用 `2/(length+1)` 平滑；当前实现采用首个有效 D-RSI 初始化。Pine v4 参考手册的替代示例采用 SMA 初始化，文档示例与实际运行的对应关系须通过下述 CSV 工具确认。
- RMSE 为 `sqrt(mean(residual²))/mean(RSI)`，过滤严格使用 `< threshold/100`，并同样作用于退出条件。
- Buy 为原色 `#2E7C13` 的上指标签，Sell 为 `#BF217C` 的下指标签；Exit Long/Short 为相应颜色的细叉号，绘制在主图上下方。
- 保留原脚本的无持仓状态退出提示、默认买入同时退出空头、默认卖出同时退出多头。
- Buy/Sell 开关还分别控制 Exit Long/Exit Short 的显示，Exit 开关控制两类退出标记。
- 显示开关不关闭警报条件，符合原 `alertcondition()` 的独立行为。
- 同一根 K 线更新时，根据上一根 K 线重新计算 RMA/EMA，避免重复累计盘中变化。
- 不添加收盘确认过滤；盘中标记可以出现、变化或消失，符合原脚本行为。
- 不绘制额外的振荡器或信号曲线，也不增加交易下单功能。

警报需要在第 5 组手动开启，对应 TradingView 中手动创建警报；默认均关闭。支持“每根 K 线一次（盘中）”与“每根 K 线收盘一次”，提示文本以 `RSI Tide:` 开头。历史重算不会弹出警报。

原脚本未阻止 `Length <= Order`，本移植在这一无效组合下停止计算并显示参数错误，不输出失稳信号。常量矩阵被缓存，运算方法和有效参数下的结果不变。

## 编译与验证

需要 .NET 10 SDK 和已安装的 ATAS：

```powershell
.\build.ps1
# 自定义 ATAS 安装位置：
.\build.ps1 -AtasDirectory 'D:\ATAS Platform'
```

核心测试覆盖解析多项式导数、独立回归数值对比、RSI 预热、EMA 初始化、三种信号模式、严格阈值、NaN、同一根 K 线重复更新、全历史重算与历史后缀重算。

接口测试引用本机真实 ATAS DLL，模拟行情提供者，验证 Candle.Close 输入、主图位置、参数、信号价位、实时警报与显示开关、历史警报抑制及真实 ATAS GDI 绘图。图像为模拟行情上的实际绘图方法输出，不是用户当前图表截图。

```powershell
dotnet run --project tests/DeltaRsi.Tests -c Release
dotnet run --project tests/DeltaRsi.ATAS.Tests -c Release
```

## TradingView 逐根验收

源码规则复刻、独立数学测试和 ATAS 接口测试，不等于已与 TradingView 实际行情逐根核验。尚无原平台导出的参考数据，尤其 EMA 种子、零涨跌窗口和浮点边界应以原平台运行输出作为最终依据。

1. 将 `tools/TradingViewParity.pine` 粘贴到 TradingView Pine 编辑器并添加到图表。它保留原计算，只改为核对用的独立面板并增加导出数据列及精度。
2. 设置与 ATAS 相同的品种、K 线类型、周期、交易时段和输入参数。两边必须具有相同的收盘价及历史起点；递归 RSI/EMA 无法只靠对齐末段时间取得严格一致。
3. 导出图表数据，包含核对指标的所有 `Parity ...` 列。首行需从 `Parity Bar Index=0` 开始，不应裁掉预热历史。只比较已经收盘的数据。
4. 运行：

```powershell
.\verify-parity.ps1 -Csv 'D:\exports\drsi.csv'
```

工具读取 CSV 中的参数，对同一组收盘价重算 C# 核心，比较 RSI、D-RSI、EMA、归一化误差以及四种原始信号。默认数值绝对容差为 `1e-8`，信号要求完全相等；不一致时返回失败并报告差异。若发现 EMA 预热区间与原平台不一致，须依据 CSV 调整初始化后重新编译验收。

标签的自动间距、DPI 和抗锯齿由各平台绘图引擎决定。本移植复现形状、颜色与上下位置，未证明与 TradingView 像素完全相同。

## 文件

- `src/DeltaRsi.Core/DeltaRsiEngine.cs`：数学与信号核心。
- `src/DeltaRsi.ATAS/DeltaRsiIndicator.cs`：ATAS 参数、绘图与警报。
- `tools/TradingViewParity.pine`：原平台核对脚本。
- `verify-parity.ps1`：参考行情逐根比较。
- `install.ps1`：安装 DLL；覆盖已有同名文件前自动备份。

原作者 © tbiktag；许可证 MPL-2.0，见 LICENSE 与 NOTICE.md。

接口依据：
- https://github.com/AtasPlatform/Indicators/blob/Develop/Technical/Indicators.csproj
- https://docs.atas.net/en/interfaceATAS_1_1Indicators_1_1IChartContainer.html
- https://www.tradingview.com/pine-script-reference/v4/
