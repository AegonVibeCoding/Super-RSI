# 开发与构建

## 环境

- Windows 10/11
- .NET SDK 10
- ATAS，当前验证版本 `8.0.15.303`
- Git

ATAS 程序集不提交到仓库。项目通过 `AtasDirectory` 属性定位安装目录，默认值为：

```text
C:\Program Files (x86)\ATAS Platform
```

## 常用命令

```powershell
# 纯核心测试
dotnet run --project tests/DeltaRsi.Tests/DeltaRsi.Tests.csproj -c Release

# Classic 完整构建与集成测试
.\build.ps1

# Sync 完整构建与集成测试
.\build-sync.ps1
```

自定义 ATAS 路径：

```powershell
.\build.ps1 -AtasDirectory 'D:\ATAS Platform'
.\build-sync.ps1 -AtasDirectory 'D:\ATAS Platform'
```

## 输出

构建脚本写入 `artifacts/`：

- `DeltaRsi.ATAS.dll`
- `RsiTide.Sync.dll`
- `ATAS.Indicators.RsiTideAutoOverlay.dll`
- 安装包 ZIP

`artifacts/` 被 `.gitignore` 排除。准备发布时，把最终文件复制到 `release/<project>/<version>/`，并更新 `release/SHA256SUMS.txt`。

## 安装

```powershell
.\install.ps1
.\install-sync.ps1
```

脚本按以下顺序查找 DLL：

1. 构建输出 `artifacts/`。
2. 版本化预编译目录 `release/`。

覆盖已有文件前会备份到 `artifacts/backups/`。

## 代码约定

- C# 警告视为错误。
- 不修改 ATAS 核心计算去适配显示参数；显示窗口只影响发布或绘制。
- 保持 Classic 与 Sync 共用 `DeltaRsiEngine.cs`。
- 新增同步匹配规则时，同时添加“允许”和“拒绝”测试，防止不同品种或月份串线。
- 热图测试必须覆盖用户绘图保留、断开清理、同品种多主图歧义和切换合约。

## 发布前检查

```powershell
.\build.ps1
.\build-sync.ps1
dotnet build Super-RSI.slnx -c Release
git status --short
```

确认发布目录包含最新构建文件，并核对：

```powershell
Get-FileHash release/**/*.dll -Algorithm SHA256
```

## TradingView 对照

`tools/TradingViewParity.pine` 用于从 TradingView 导出逐根参数和结果。导出 CSV 后运行：

```powershell
.\verify-parity.ps1 -Csv 'D:\exports\drsi.csv'
```

该工具用于比较真实行情下的 RSI、D-RSI、信号线、RMSE 和四类信号。
