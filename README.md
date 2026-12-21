# TOfont（toolbox）

> ⚠️ **请注意：此项目由 AI 辅助开发，仅供学习使用，请不要用于生产用途** ⚠️

嵌入式开发工具箱，基于 .NET 9 + WinUI 3，采用工具注册驱动导航的架构，可持续扩展新工具。

## 工具

- **字模提取** — 文字 / 图片取模、字体库生成、字库导入，支持多种扫描模式与位序切换
- **串口助手** — 调试助手（HEX / 文本收发）+ Shell 终端（类 PuTTY），支持 CLI HTTP 服务
- **MCP 管理**（可选高级功能） — 管理 stdio 类型 MCP Server 配置，启停会话并调用其工具
- **逻辑分析仪**（可选高级功能） — 通过 MCP 连接 FNIRSI DLA-16，单通道采集电平统计并导出 CSV / VCD

> 高级功能默认隐藏：设置 → 关于 → 输入作弊码 `TOFONT-PRO` 解锁，再到 设置 → 高级功能 分别开启。

## 构建与测试

```bash
# 核心库与 CLI
dotnet build TOfont.sln

# WinUI 应用（Debug，x64）
dotnet build src/TOfont.WinUI/TOfont.WinUI.csproj -p:Platform=x64

# 单元测试
dotnet test tests/TOfont.Tests/TOfont.Tests.csproj
```

> 构建前若应用正在运行，需先结束进程，否则 exe 被占用会导致构建失败。

推送 `main` 或提交 PR 时 CI 会自动构建解决方案并运行测试；推送 `v*` tag 由发布工作流构建安装包。

## 文档

完整文档（功能说明、CLI 接口、重构方案等）见 [Wiki](https://github.com/dongbeiboy/toolbox/wiki)。

