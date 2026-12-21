# TOfont 工具箱化重构方案（已归档）

> 目标：把 TOfont 从"单一字模提取应用"改造成"工具箱"，字模提取降级为其中一个工具。
> **状态：已完成。** 阶段 0~4 均已实施（含后续新增的串口助手、MCP 管理、逻辑分析仪工具），本文档作为历史记录归档。

---

## 当前目录结构

```
src/
├── TOfont.Core/                 # 纯逻辑库（net9.0）：取模 / 格式化 / 解析 / 渲染 / 串口编解码
│   ├── Extraction/              # FontExtractor / ImageExtractor / DotMatrixConverter
│   ├── Formatting/              # OutputFormatter / FontLibCodeGenerator
│   ├── Models/                  # DotMatrix / GlyphInfo / OutputFormat / ScanMode
│   ├── Parsing/                 # PtlReader / FontImporter
│   ├── Rendering/               # DotPreviewRenderer（预览像素渲染，带像素预算）
│   └── Serial/                  # SerialTextCodec / SerialHex / TerminalEmulator
├── TOfont.Cli/                  # 命令行工具（文字 / 图片 / 批量取模）
├── TOfont.WinUI/                # WinUI 3 宿主与工具页面
│   ├── Framework/               # ToolDescriptor / ToolCatalog（工具注册驱动导航）
│   ├── Services/                # CliServer / SerialPortCliService / SettingsStore / CrashLogger
│   ├── Pages/                   # HomePage / SettingsPage
│   ├── Tools/
│   │   ├── FontExtraction/      # FontExtractionPage + FontExtractionViewModel
│   │   ├── SerialPortTool/      # SerialPortPage
│   │   └── McpTool/             # McpPage / Dla16Page / McpSessionService / McpSessionHub / ...
│   ├── MainWindow.xaml(.cs)     # 从 ToolCatalog 动态生成导航，页面懒加载缓存
│   └── App.xaml.cs              # 单实例、设置加载、崩溃日志、CLI 自动启动
tests/
└── TOfont.Tests/                # xUnit 测试（Core 纯逻辑、CLI、串口核心、渲染与代码生成）
```

## 阶段完成情况

- [x] **阶段 0**：建立 git 历史基线与回归测试入口
- [x] **阶段 1**：工具框架与注册驱动导航（ToolCatalog + MainWindow 动态菜单 + HomePage 卡片）
- [x] **阶段 2**：字模提取迁移为独立工具页 `Tools/FontExtraction/FontExtractionPage`
- [x] **阶段 3**：业务逻辑从 code-behind 抽离为 `FontExtractionViewModel`；纯渲染抽到 Core `DotPreviewRenderer`，字库代码生成抽到 `FontLibCodeGenerator` 并补单元测试
- [x] **阶段 4**：删除旧 `ExtractionPage` / `MainViewModel`；新增测试工程与 CI 工作流；全量构建验证

## 关键设计决策（已落地）

| 决策点 | 选择 | 说明 |
|---|---|---|
| 工具注册方式 | 静态 `ToolCatalog` 列表 | 新增工具只需登记一条描述 |
| 页面创建 | 懒加载 + 字典缓存实例 | 页面 Unloaded 时自行清理设备/会话等资源 |
| 视图模型 | 每工具独立逻辑类，不用全局单例 | 字模提取已有 `FontExtractionViewModel` |
| 设置 | `AppSettings` 静态字段 + `SettingsStore` 持久化 | `%LocalAppData%\TOfont\settings.json` 原子写 |
| Core 层 | 纯逻辑集中到 Core 并补测试 | 供 WinUI / CLI / xUnit 共用 |

## 后续演进

- 工具页面生命周期统一约定：Unloaded 停止设备/会话并复位 UI，Loaded 刷新配置与预览
- 新增工具优先把可测纯逻辑放入 `TOfont.Core` 并补充 `tests/TOfont.Tests` 用例
