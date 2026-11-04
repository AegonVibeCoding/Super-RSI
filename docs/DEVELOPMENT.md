# 开发与构建

## 环境

- Windows 10/11
- .NET SDK 10
- ATAS，当前验证版本 `8.0.15.303`
- Git

ATAS 平台程序集不提交到仓库。项目通过 `AtasDirectory` 属性定位 ATAS 安装目录，默认值为：

```text
C:\Program Files (x86)\ATAS Platform
```

## 项目结构

```text
src/RsiTide.Core/        RSI、拟合、斜率和信号条件
src/RsiTide.Sync/        ATAS 参数、绘图、同步和提醒
tests/RsiTide.Core.Tests/
tests/RsiTide.Sync.Tests/
```

## 常用命令

```powershell
# 核心测试
dotnet run --project tests/RsiTide.Core.Tests/RsiTide.Core.Tests.csproj -c Release

# 完整构建与集成测试
.\build-sync.ps1

# 解决方案构建
dotnet build Super-RSI.slnx -c Release
```

自定义 ATAS 路径：

```powershell
.\build-sync.ps1 -AtasDirectory 'D:\ATAS Platform'
```

## 输出

`build-sync.ps1` 生成：

- `artifacts/RsiTide.Sync.dll`
- `artifacts/RSI-Tide-Sync-ATAS.zip`

发布文件放在 `release/rsi-tide-sync/<version>/`，同时更新 `release/SHA256SUMS.txt`。

## 安装

```powershell
.\install-sync.ps1
```

脚本优先使用 `artifacts/`，其次使用当前发布目录。覆盖安装前会备份到 `artifacts/backups/`。

## 代码约束

- C# 警告视为错误。
- 显示参数不得改变核心计算。
- 实时 K 线回滚必须从上一根 committed 状态重新计算。
- 新增品种匹配规则时必须同时添加允许和拒绝测试。
- 同步测试必须覆盖同品种多主图、断开、重算、撤回和跨周期映射。
