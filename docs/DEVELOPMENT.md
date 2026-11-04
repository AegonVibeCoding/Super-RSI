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

# Sync 完整构建与集成测试
.\build-sync.ps1
```

自定义 ATAS 路径：

```powershell
.\build-sync.ps1 -AtasDirectory 'D:\ATAS Platform'
```

## 输出

构建脚本写入 `artifacts/`：

- `RsiTide.Sync.dll`
- `RSI-Tide-Sync-ATAS.zip`

`artifacts/` 被 `.gitignore` 排除。准备发布时，把最终文件复制到 `release/rsi-tide-sync/<version>/`，并更新 `release/SHA256SUMS.txt`。

## 安装

```powershell
.\install-sync.ps1
```

脚本按以下顺序查找 DLL：

1. 构建输出 `artifacts/RsiTide.Sync.dll`。
2. 版本化预编译目录 `release/rsi-tide-sync/1.5.4/RsiTide.Sync.dll`。

覆盖已有文件前会备份到 `artifacts/backups/`。

## 代码约定

- C# 警告视为错误。
- 显示参数只影响发布或绘制，不修改核心计算。
- 新增品种匹配规则时，同时添加“允许”和“拒绝”测试，防止不同品种或月份串线。
- 同步测试必须覆盖同品种多主图歧义、断开清理、重算和跨周期映射。

## 发布前检查

```powershell
.\build-sync.ps1
dotnet build Super-RSI.slnx -c Release
git status --short
```

确认发布目录包含最新构建文件，并核对：

```powershell
Get-FileHash release/rsi-tide-sync/1.5.4/RsiTide.Sync.dll -Algorithm SHA256
```
