namespace TOfont.WinUI;

public static class AppSettings
{
    public static int ScanMode { get; set; }
    public static bool MsbFirst { get; set; } = true;
    public static bool LitIs1 { get; set; } = true;
    public static bool UseHex { get; set; } = true;

    // 串口助手：Shell 终端收到数据自动滚动到底部
    public static bool ShellAutoScroll { get; set; } = true;

    // CLI 模式：通过本地 HTTP 端口暴露串口助手能力给 agent 工具
    public static bool CliEnabled { get; set; }
    public static int CliPort { get; set; } = 8765;

    // 高级功能：通过作弊码解锁后显示开关
    public static bool AdvancedUnlocked { get; set; }
    public static bool McpEnabled { get; set; }
    public static bool LogicAnalyzerEnabled { get; set; }

    // TOfont MCP 服务：把工具箱能力通过回环 HTTP MCP 端点暴露给外部 agent（默认关闭）
    public static bool McpServerEnabled { get; set; }
    public static int McpServerPort { get; set; } = 8766;
}
