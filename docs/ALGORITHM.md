# 源码算法说明

返回 [项目首页](../README.md)。

本文按 `RsiTideEngine.Calculate` 的实际执行顺序说明计算逻辑。代码位于 `src/RsiTide.Core/RsiTideEngine.cs`。

## 输出

每根 K 线计算以下结果：

| 字段 | 含义 |
|---|---|
| `Rsi` | Wilder RSI，范围 0～100 |
| `RsiSlope` | 对最近一段 RSI 做多项式拟合后，在最新端点求一阶导数 |
| `SignalLine` | `RsiSlope` 的 EMA |
| `NormalizedRmse` | 多项式拟合误差，除以该窗口 RSI 平均值 |
| `Signals` | 多、空、退出多、退出空四个条件 |

`RsiSlope` 的单位是“RSI 点/每根 K 线”，不是价格变化量。

## 1. 参数校验

计算开始前要求：

- `Polynomial Order >= 1`
- `Length > Polynomial Order`
- `RSI Length >= 1`
- `Signal Length >= 1`
- `RSI fitting Error Threshold >= 0`

`Length` 必须大于 `Polynomial Order`，否则多项式没有足够自由度拟合 RSI 窗口。参数无效时保留输出为不可用值，不生成信号。

## 2. Wilder RSI

先计算相邻收盘价变化：

```text
change = close[bar] - close[bar - 1]
gain   = max(change, 0)
loss   = max(-change, 0)
```

第 1 个 RSI 值需要 `RSI Length` 个涨跌变化。首次种子直接取这些变化的算术平均：

```text
avgGain = sum(gain) / RSI Length
avgLoss = sum(loss) / RSI Length
```

之后使用 Wilder 递推：

```text
alpha   = 1 / RSI Length
avgGain = alpha * gain + (1 - alpha) * previousAvgGain
avgLoss = alpha * loss + (1 - alpha) * previousAvgLoss
```

RSI 公式：

```text
RSI = 100 - 100 / (1 + avgGain / avgLoss)
```

边界值采用以下顺序：

- `avgLoss == 0`：RSI = 100
- `avgGain == 0`：RSI = 0
- 尚未完成预热：RSI 不可用

代码不会用 RSI=50 填充预热阶段，因为 50 会产生数据集里不存在的走势。

## 3. 多项式拟合

`Length` 表示参与拟合的 RSI 样本数。以当前 K 线为终点，取最近 `Length` 个 RSI：

```text
y = [RSI[t - Length + 1], ..., RSI[t]]
```

拟合窗口的自变量采用从 0 开始的原坐标：

```text
x = [0, 1, 2, ..., Length - 1]
```

代码构造 Vandermonde 矩阵：

```text
J[i, p] = x[i]^p
```

其中 `i` 是窗口位置，`p` 是阶数，范围从 0 到 `Polynomial Order`。

系数通过矩阵伪逆求解：

```text
beta = pinv(J) * y
fitted[i] = sum(beta[p] * x[i]^p)
```

矩阵分解使用 modified Gram-Schmidt QR。`J` 与 `pinv(J)` 只由窗口长度和阶数决定，因此会在引擎创建时预先计算并缓存。

## 4. 最新端点斜率

拟合曲线的导数：

```text
f'(x) = sum(p * beta[p] * x^(p-1))
```

代码只在窗口最后一个点求值：

```text
RsiSlope = f'(Length - 1)
```

因此该指标描述的是“最近一段 RSI 趋势在最新位置的斜率”。它不是两根 RSI 的直接差值，也不是对价格的斜率。

## 5. 拟合误差

拟合值减去原 RSI 后得到残差。代码计算均方根误差并归一化：

```text
rmse = sqrt(mean((y[i] - fitted[i])^2))
NormalizedRmse = rmse / mean(y)
```

比率越小，多项式越能解释这段 RSI；比率越大，窗口越不接近当前阶数的平滑曲线。

启用过滤时，严格采用：

```text
NormalizedRmse < ThresholdPercent / 100
```

等于阈值不会通过。过滤同时作用于入场和退出信号。

## 6. 信号线

`SignalLine` 是 `RsiSlope` 的 EMA：

```text
alpha = 2 / (Signal Length + 1)
SignalLine = alpha * RsiSlope + (1 - alpha) * previousSignalLine
```

首个可用斜率直接作为 EMA 种子。斜率不可用时沿用前一条信号线；信号线从未建立时保持不可用。

## 7. 四种信号条件

设当前斜率为 `s`，上一根为 `p`，再上一根为 `p2`，当前信号线为 `e`，上一根为 `e2`。

| 模式 | 多头/向上条件 | 空头/向下条件 |
|---|---|---|
| Zero Crossing | `s > 0 && p <= 0` | `s < 0 && p >= 0` |
| Signal Line Crossing | `s > e && p <= e2` | `s < e && p >= e2` |
| Direction Change | `s > p && p < p2 && p < 0` | `s < p && p > p2 && p > 0` |

Direction Change 识别的是三根 K 线的局部转折：

- 向下条件在负区间形成谷值，且当前斜率开始上升时，产生向上事件。
- 向上条件在正区间形成峰值，且当前斜率开始下降时，产生向下事件。

退出条件与入场条件使用同一套选项，但方向相反：

- Exit Long 使用所选退出条件的向下事件。
- Exit Short 使用所选退出条件的向上事件。

Buy、Sell、Exit Long、Exit Short 相互独立，没有持仓状态机。指标不判断“当前应该持有多仓还是空仓”，只报告条件。

## 8. 实时重算

引擎按 K 线顺序保存上一根 K 线的 committed 状态。

如果当前未收盘 K 线被再次计算：

1. 删除该 K 线及依赖它的后续结果。
2. 从上一根已提交 K 线重新计算。
3. 覆盖当前未收盘 K 线状态。

这样盘中多次更新不会把同一段涨跌重复累计到 RSI 或 EMA。

修改计算参数会创建新的引擎并重算历史。修改显示范围或外观点击不会重置计算。

## 9. 参数影响

| 参数 | 增大的效果 |
|---|---|
| RSI Length | RSI 更平滑，变化更慢 |
| Polynomial Order | 拟合更灵活，对噪声更敏感 |
| Length | 趋势窗口更长，结果更平滑、滞后更大 |
| Signal Length | 信号线更慢，交叉次数通常减少 |
| RMSE Threshold | 允许更多拟合较差的窗口通过 |

默认参数为 `RSI Length=14`、`Length=10`、`Polynomial Order=2`、`Signal Length=5`。

默认配置下：

- 第 0～13 根：RSI 预热。
- 第 14 根：首个 RSI。
- 第 23 根：首个 RSI 斜率。
- 第 23 根：信号线以首个斜率作为种子。

早期 K 线不会生成虚假交叉。

## 10. 代码入口

| 过程 | 代码 |
|---|---|
| RSI 与实时回滚 | `RsiTideEngine.Calculate` |
| 信号条件 | `RsiTideEngine.EvaluateSignals` |
| 多项式、QR、误差 | `PolynomialDifferentiator` |
| ATAS 参数与绘图 | `src/RsiTide.Sync/RsiTideSyncIndicator.cs` |
| 图表同步 | `src/RsiTide.Sync/ChartSynchronization.cs` |
