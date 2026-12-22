using TOfont.WinUI.Tools.DataToolsTool;
using TOfont.WinUI.Tools.FirmwareTool;
using TOfont.WinUI.Tools.FontAnimationTool;
using TOfont.WinUI.Tools.FontExtraction;
using TOfont.WinUI.Tools.McpTool;
using TOfont.WinUI.Tools.SerialPortTool;
using TOfont.WinUI.Tools.SvdTool;

namespace TOfont.WinUI.Framework;

/// <summary>
/// 工具注册表 — 工具箱中所有工具的单一登记处。
/// 新增工具：在此列表追加一行，导航与首页自动更新。
/// </summary>
public static class ToolCatalog
{
    public static IReadOnlyList<ToolDescriptor> Tools { get; } =
    [
        new()
        {
            Id = "font-extraction",
            Title = "字模提取",
            Glyph = "\uE943",
            PageType = typeof(FontExtractionPage)
        },
        new()
        {
            Id = "serial-port",
            Title = "串口助手",
            Glyph = "\uE950",
            PageType = typeof(SerialPortPage)
        },
        new()
        {
            Id = "mcp",
            Title = "MCP 管理",
            Glyph = "\uE8F1",
            PageType = typeof(McpPage),
            IsEnabled = () => AppSettings.McpEnabled
        },
        new()
        {
            Id = "dla16",
            Title = "逻辑分析仪",
            Glyph = "\uE9D9",
            PageType = typeof(Dla16Page),
            IsEnabled = () => AppSettings.LogicAnalyzerEnabled
        },
        new()
        {
            Id = "data-tools",
            Title = "数据与校验",
            Glyph = "\uE8EF",
            PageType = typeof(DataToolsPage)
        },
        new()
        {
            Id = "svd-browser",
            Title = "SVD 寄存器",
            Glyph = "\uE964",
            PageType = typeof(SvdBrowserPage)
        },
        new()
        {
            Id = "font-animation",
            Title = "字模动画",
            Glyph = "\uE714",
            PageType = typeof(FontAnimationPage)
        },
        new()
        {
            Id = "firmware-image",
            Title = "固件镜像",
            Glyph = "\uE90F",
            PageType = typeof(FirmwareImagePage)
        },
        // 未来新工具在此追加一行即可
    ];

    /// <summary>当前启用的工具（按功能开关过滤）</summary>
    public static IEnumerable<ToolDescriptor> VisibleTools =>
        Tools.Where(t => t.IsEnabled?.Invoke() != false);

    public static bool IsVisible(string id) =>
        FindById(id) is { } tool && tool.IsEnabled?.Invoke() != false;

    public static ToolDescriptor? FindById(string id) =>
        Tools.FirstOrDefault(t => t.Id == id);
}
