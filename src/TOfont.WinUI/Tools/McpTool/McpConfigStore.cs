using System.Text.Json;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP 配置存储 — 将 MCP server 列表持久化到本地 JSON 文件。
/// 位置：%LocalAppData%\TOfont\mcps.json
/// </summary>
public static class McpConfigStore
{
    private static readonly string ConfigPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TOfont", "mcps.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>当前已保存的所有 MCP 配置</summary>
    public static List<McpServerConfig> Servers { get; private set; } = new();

    static McpConfigStore()
    {
        Load();
    }

    private static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                Servers = JsonSerializer.Deserialize<List<McpServerConfig>>(json) ?? new List<McpServerConfig>();
            }
            else
            {
                // 首次运行：写入预设配置
                Servers = new List<McpServerConfig> { PresetDla16 };
                Save();
            }
        }
        catch
        {
            // 配置损坏时回退到空列表，不阻塞应用
            Servers = new List<McpServerConfig>();
        }
    }

    /// <summary>预设配置 — FNIRSI DLA-16 逻辑分析仪 MCP（见 wiki 对接文档）</summary>
    public static McpServerConfig PresetDla16 { get; } = new()
    {
        Name = "dla-16",
        Command = @"D:\python\3.11.9\python.exe",
        Args = new List<string> { "-m", "dla16_mcp.main" },
        WorkingDirectory = @"F:\dev\github\DLA-16MCP",
        EnvironmentVariables = new List<string>()
    };

    /// <summary>保存到磁盘</summary>
    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Servers, JsonOptions));
        }
        catch
        {
            // 写入失败不影响界面操作
        }
    }

    /// <summary>按名称查找配置，找不到返回 null</summary>
    public static McpServerConfig? Find(string name) =>
        Servers.FirstOrDefault(s => s.Name == name);

    /// <summary>新增或按名称替换配置并保存</summary>
    public static void Upsert(McpServerConfig config)
    {
        var existing = Find(config.Name);
        if (existing != null)
            Servers[Servers.IndexOf(existing)] = config;
        else
            Servers.Add(config);
        Save();
    }

    /// <summary>按名称删除配置并保存，返回是否删除成功</summary>
    public static bool Remove(string name)
    {
        var existing = Find(name);
        if (existing == null) return false;
        Servers.Remove(existing);
        Save();
        return true;
    }
}
