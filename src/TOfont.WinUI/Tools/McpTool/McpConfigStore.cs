using System.Text.Json;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP 配置存储 — 将 MCP server 列表持久化到本地 JSON 文件。
/// 位置：%LocalAppData%\TOfont\mcps.json（原子写入；损坏文件先备份为 mcps.json.bak）。
/// </summary>
public static class McpConfigStore
{
    private static readonly object Sync = new();
    private static readonly string ConfigPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TOfont", "mcps.json");
    private static readonly string BackupPath = ConfigPath + ".bak";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>当前已保存的所有 MCP 配置</summary>
    public static List<McpServerConfig> Servers { get; private set; } = new();

    /// <summary>最近一次加载失败的原因（成功时为 null）</summary>
    public static string? LastLoadError { get; private set; }

    static McpConfigStore()
    {
        Load();
    }

    /// <summary>
    /// 首次运行写入的预设配置 — 只放通用占位，不写死开发机绝对路径；
    /// 实际 Python 路径与 DLA-16MCP 目录请在「MCP 管理」中填写。
    /// </summary>
    public static McpServerConfig PresetDla16 { get; } = new()
    {
        Name = "dla-16",
        Command = "python",
        Args = new List<string> { "-m", "dla16_mcp.main" },
        WorkingDirectory = "",
        EnvironmentVariables = new List<string>()
    };

    private static void Load()
    {
        lock (Sync)
        {
            LastLoadError = null;
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    // 首次运行：写入预设配置（副本，避免编辑污染 PresetDla16）
                    Servers = new List<McpServerConfig> { PresetDla16.Clone() };
                    Save();
                    return;
                }

                var json = File.ReadAllText(ConfigPath);
                var loaded = JsonSerializer.Deserialize<List<McpServerConfig>>(json) ?? new List<McpServerConfig>();
                Servers = Normalize(loaded);
            }
            catch (Exception ex)
            {
                // 损坏文件先备份再回退空列表，避免下一次保存直接覆盖丢失
                try { File.Copy(ConfigPath, BackupPath, overwrite: true); } catch { }
                LastLoadError = $"读取 MCP 配置失败，已备份到 {BackupPath}：{ex.Message}";
                Servers = new List<McpServerConfig>();
            }
        }
    }

    /// <summary>过滤无效条目、补齐 null 集合、按名称去重（保留首个）</summary>
    private static List<McpServerConfig> Normalize(List<McpServerConfig> loaded)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<McpServerConfig>();
        foreach (var config in loaded)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.Name)) continue;
            config.Args ??= new List<string>();
            config.EnvironmentVariables ??= new List<string>();
            if (seen.Add(config.Name))
                result.Add(config);
        }
        return result;
    }

    /// <summary>保存到磁盘（临时文件 + 替换）。返回空串表示成功，否则为错误信息。</summary>
    public static string Save()
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
                var json = JsonSerializer.Serialize(Servers, JsonOptions);
                var tempPath = ConfigPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, ConfigPath, overwrite: true);
                return "";
            }
            catch (Exception ex)
            {
                return $"保存 MCP 配置失败：{ex.Message}";
            }
        }
    }

    /// <summary>按名称查找配置，找不到返回 null</summary>
    public static McpServerConfig? Find(string name)
    {
        lock (Sync)
            return Servers.FirstOrDefault(s => s.Name == name);
    }

    /// <summary>
    /// 确保指定名称的配置存在：不存在时以 preset 副本添加并保存，已存在则保持用户原配置不变。
    /// 返回空串表示成功或已存在，否则为保存错误信息。
    /// </summary>
    public static string EnsurePreset(McpServerConfig preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        lock (Sync)
        {
            if (Servers.Any(s => s.Name == preset.Name))
                return "";
            Servers.Add(preset.Clone());
        }
        return Save();
    }

    /// <summary>新增配置并立即保存，返回错误信息（空串表示成功）</summary>
    public static string Add(McpServerConfig config)
    {
        lock (Sync)
            Servers.Add(config);
        return Save();
    }

    /// <summary>新增或按名称替换配置并保存，返回错误信息（空串表示成功）</summary>
    public static string Upsert(McpServerConfig config)
    {
        lock (Sync)
        {
            var index = Servers.FindIndex(s => s.Name == config.Name);
            if (index >= 0)
                Servers[index] = config;
            else
                Servers.Add(config);
        }
        return Save();
    }

    /// <summary>按名称删除配置并保存，返回是否删除成功</summary>
    public static bool Remove(string name)
    {
        lock (Sync)
        {
            var existing = Servers.FirstOrDefault(s => s.Name == name);
            if (existing == null) return false;
            Servers.Remove(existing);
        }
        Save();
        return true;
    }
}
