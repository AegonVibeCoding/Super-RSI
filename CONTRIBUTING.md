# Contributing

感谢提交问题和改进。

提交代码前请：

1. 使用 .NET 10 和受支持的 ATAS SDK 构建。
2. 运行 `build.ps1` 与 `build-sync.ps1`。
3. 为计算规则变更补充核心测试。
4. 为同步或品种匹配变更同时覆盖应匹配和不应匹配的案例。
5. 不提交 `bin/`、`obj/`、`.tools/`、`artifacts/`、个人图表截图或 ATAS 平台程序集。

提交信息应说明用户可见行为，例如：

```text
fix(heatmap): match root symbol to dated contract
```

涉及计算差异时，请提供参数、行情起点、周期和数据导出方式，以便复现。
