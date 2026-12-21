namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP Server 连接配置 — 一个 stdio 类型的 MCP server 配置。
/// </summary>
public class McpServerConfig
{
    /// <summary>显示名称（唯一标识）</summary>
    public string Name { get; set; } = "";

    /// <summary>可执行文件路径（如 python.exe；裸命令名走 PATH 查找）</summary>
    public string Command { get; set; } = "";

    /// <summary>启动参数（如 -m dla16_mcp.main）</summary>
    public List<string> Args { get; set; } = new();

    /// <summary>工作目录</summary>
    public string WorkingDirectory { get; set; } = "";

    /// <summary>环境变量（可选，KEY=VALUE 行格式）</summary>
    public List<string> EnvironmentVariables { get; set; } = new();

    /// <summary>深拷贝快照 — 避免运行中会话与界面编辑共用同一对象</summary>
    public McpServerConfig Clone() => new()
    {
        Name = Name,
        Command = Command,
        Args = new List<string>(Args),
        WorkingDirectory = WorkingDirectory,
        EnvironmentVariables = new List<string>(EnvironmentVariables)
    };
}
