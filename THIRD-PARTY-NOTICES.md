# Third-Party Notices

本项目（TOfont）采用 [PolyForm Noncommercial License 1.0.0](LICENSE)，但下列第三方组件仍适用其各自的许可证，本项目自身的许可不改变这些第三方组件的许可条款。

分发本项目或其衍生作品（包括源码、安装包、绿色版压缩包等二进制产物）时，请保留下列组件的版权与许可声明，并随附 [`licenses/`](licenses/) 目录中的许可全文。版权归各组件作者所有。

## 随应用分发的组件

下表按发布产物（`publish/`、`publish-fd/`）实际包含的 NuGet 包与运行时整理。

| 组件 | 版本 | 许可证 | 许可文本 |
|---|---|---|---|
| [SkiaSharp](https://github.com/mono/SkiaSharp) | 3.119.2 | MIT | `SkiaSharp-LICENSE.txt`；底层 Skia 等第三方组件见 `SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| SkiaSharp.NativeAssets.Win32 | 3.119.2 | MIT | 同上 |
| [System.Drawing.Common](https://www.nuget.org/packages/System.Drawing.Common) | 9.0.0 | MIT | `MIT.txt`；`System.Drawing.Common-THIRD-PARTY-NOTICES.txt` |
| [System.IO.Ports](https://www.nuget.org/packages/System.IO.Ports) | 9.0.0 | MIT | `MIT.txt`；`dotnet-THIRD-PARTY-NOTICES.txt` |
| [System.Text.Encoding.CodePages](https://www.nuget.org/packages/System.Text.Encoding.CodePages) | 9.0.0 | MIT | `MIT.txt`；`dotnet-THIRD-PARTY-NOTICES.txt` |
| Microsoft.Win32.SystemEvents | 9.0.0 | MIT | `MIT.txt` |
| System.Text.Json、System.Text.Encodings.Web、System.IO.Pipelines、System.Net.ServerSentEvents、System.Diagnostics.DiagnosticSource | 10.0.10 | MIT | `MIT.txt`；`System.Text.Json-THIRD-PARTY-NOTICES.txt` |
| Microsoft.Extensions.AI.Abstractions | 10.8.3 | MIT | `MIT.txt` |
| Microsoft.Extensions.Caching.Abstractions、Configuration.Abstractions、DependencyInjection.Abstractions、Diagnostics.Abstractions、FileProviders.Abstractions、Hosting.Abstractions、Logging.Abstractions、Options、Primitives | 10.0.10 | MIT | `MIT.txt` |
| [ModelContextProtocol](https://github.com/modelcontextprotocol/csharp-sdk)、ModelContextProtocol.Core | 2.1.0 | Apache-2.0 | `Apache-2.0.txt` |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2)（WinUI 依赖） | 1.0.3719.77 | Microsoft 许可（BSD-3 风格） | `WebView2-LICENSE.txt`；`WebView2-NOTICE.txt` |
| [Microsoft.WindowsAppSDK](https://github.com/microsoft/WindowsAppSDK) 组件包（Base、Foundation、InteractiveExperiences、WinUI、DWrite） | 2.7.2 | Microsoft Windows App SDK License Terms | `WindowsAppSDK-license.txt`；`WindowsAppSDK-NOTICE.txt`；`WindowsAppSDK-WinUI-NOTICE.txt` |
| Microsoft.Windows.SDK.NET.Ref（随附 `Microsoft.Windows.SDK.NET.dll`、`WinRT.Runtime.dll`） | 10.0.26100.57 | Microsoft Windows SDK License Terms | `WindowsSDK-license.txt`（`WinRT.Runtime.dll` 来自 CsWinRT，MIT，见 `MIT.txt`） |
| [.NET Runtime](https://github.com/dotnet/runtime)（Microsoft.NETCore.App、Microsoft.NETCore.App.Host，仅自包含版 `publish/` 附带） | 9.0.23 | MIT | `MIT.txt`；`dotnet-THIRD-PARTY-NOTICES.txt` |

> `publish-fd/`（不含 .NET 运行时）依赖用户系统中已安装的 .NET 9 运行时。`Microsoft.WindowsAppSDK` 在两种发布模式下均为自包含分发，故始终包含在内。

## 仅构建/测试时使用（不随产物分发）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Microsoft.Windows.SDK.BuildTools | 10.0.26100.4654 | Microsoft Windows SDK License Terms |
| Microsoft.Windows.SDK.BuildTools.MSIX | 1.7.251221100 | Microsoft Windows SDK License Terms |
| Microsoft.NET.Test.Sdk | 17.12.0 | MIT |
| xunit | 2.9.2 | Apache-2.0 |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 |

## 许可文本文件说明

`licenses/` 目录会随构建复制到输出目录，并随发布产物一并分发（安装包、绿色版压缩包根目录下的 `licenses/`）。

| 文件 | 来源 |
|---|---|
| `MIT.txt` | .NET Runtime 包内 `LICENSE.TXT`（Copyright (c) .NET Foundation and Contributors） |
| `Apache-2.0.txt` | Apache License 2.0 官方文本（https://www.apache.org/licenses/LICENSE-2.0.txt） |
| `SkiaSharp-LICENSE.txt` | SkiaSharp 包内 `LICENSE.txt` |
| `SkiaSharp-THIRD-PARTY-NOTICES.txt` | SkiaSharp.NativeAssets.Win32 包内 `THIRD-PARTY-NOTICES.txt` |
| `WebView2-LICENSE.txt`、`WebView2-NOTICE.txt` | Microsoft.Web.WebView2 包内同名文件 |
| `WindowsAppSDK-license.txt` | Microsoft.WindowsAppSDK 各组件包内 `license.txt`（五包内容一致） |
| `WindowsAppSDK-NOTICE.txt`、`WindowsAppSDK-WinUI-NOTICE.txt` | Microsoft.WindowsAppSDK.Base / Microsoft.WindowsAppSDK.WinUI 包内 `NOTICE.txt` |
| `WindowsSDK-license.txt` | Microsoft.Windows.SDK.BuildTools.MSIX 包内 `sdk_license.txt`（Windows SDK 许可条款） |
| `dotnet-THIRD-PARTY-NOTICES.txt` | .NET Runtime 包内 `THIRD-PARTY-NOTICES.TXT`（与 System.IO.Ports、System.Text.Encoding.CodePages 包内同名文件一致） |
| `System.Text.Json-THIRD-PARTY-NOTICES.txt` | System.Text.Json 包内 `THIRD-PARTY-NOTICES.TXT` |
| `System.Drawing.Common-THIRD-PARTY-NOTICES.txt` | System.Drawing.Common 包内 `THIRD-PARTY-NOTICES.TXT` |
