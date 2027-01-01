# TOfont（toolbox）

> ⚠️ **请注意：此项目由 AI 辅助开发，仅供学习使用，请不要用于生产用途** ⚠️

嵌入式开发工具箱，基于 .NET 9 + WinUI 3，采用工具注册驱动导航的架构，可持续扩展新工具。

## 工具

- **字模提取** — 文字 / 图片取模、字体库生成、字库导入，支持多种扫描模式与位序切换
- **字模动画** — 多帧 1-bit 点阵画板、撤销/重做、填充、洋葱皮、1:1 OLED 预览播放，支持工程 JSON 与 Raw/RLE C 头文件、PNG、动画 GIF 导出
- **串口助手 / 串口工作台** — 调试助手（HEX / 文本收发）+ Shell 终端；新增会话录制/回放（自动分卷）、可配置帧解析（含 Modbus RTU）、实时多通道绘图、自动化测试脚本，支持 CLI HTTP/SSE 服务
- **固件镜像** — Intel HEX / BIN / Motorola S19 互转、合并、偏移重定位、裁剪拆分、填充补齐、差异比较与 SHA-256/CRC32 摘要
- **数据与校验** — CRC-8/16/32 内置预设与自定义参数、校验和/XOR/LRC、字节序/位反转、进制转换、位域提取/写入、HEX dump/C 数组
- **SVD 寄存器** — 解析 CMSIS-SVD 文件，搜索外设/寄存器/位域，按寄存器值拆位域并生成 C 宏与读写代码
- **命令面板** — `Ctrl+K` 快速搜索并跳转工具/页面；支持工具固定与最近使用记录
- **MCP 管理**（可选高级功能） — 管理 stdio 类型 MCP Server 配置，启停会话并调用其工具
- **TOfont MCP 服务 / 完整 CLI**（可选高级功能） — 将字模、图片、CRC/数据、固件镜像、SVD、串口等能力通过本地回环 HTTP MCP（`/mcp`）或 `TOfont.Cli mcp` stdio 暴露给 agent；CLI 同时提供 `crc` / `data` / `firmware` / `svd` 完整命令
- **逻辑分析仪**（可选高级功能） — 通过 MCP 连接 FNIRSI DLA-16，单通道采集电平统计并导出 CSV / VCD

> 高级功能默认隐藏：设置 → 关于 → 输入作弊码 `TOFONT-PRO` 解锁，再到 设置 → 高级功能 分别开启（TOfont MCP 服务默认关闭，仅监听 `127.0.0.1`）。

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

## 许可证

本项目采用 [PolyForm Noncommercial License 1.0.0](LICENSE)（非商业源码可见许可，非 OSI 开源许可证）。

- **允许**：个人学习、研究、实验、测试、个人项目，以及许可证列明的教育机构、慈善组织、公共研究/安全/健康/环保组织和政府机构的非商业用途；允许按许可证修改和再分发。
- **禁止**：任何商业用途，包括把本项目或其衍生作品用于商业产品、商业服务、收费分发或商业项目。如需商业授权，请联系作者 [@dongbeiboy](https://github.com/dongbeiboy)。
- **再分发要求**：须附带本许可证文本及 `Required Notice`，并保留第三方依赖的版权声明与许可全文（见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [licenses/](licenses/)，发布产物根目录已随附）。

以上为摘要，具体以 [LICENSE](LICENSE) 原文为准。

## 文档

完整文档（功能说明、CLI 接口、重构方案等）见 [Wiki](https://github.com/dongbeiboy/toolbox/wiki)。

