using System.Diagnostics;
using System.Text.Json;

namespace TOfont.WinUI.Services;

/// <summary>
/// 应用设置持久化 — 保存到 %LocalAppData%\TOfont\settings.json（临时文件 + 原子替换）。
/// 读取失败回退默认值；写入可防抖调用 <see cref="RequestSave"/>。
/// </summary>
public static class SettingsStore
{
    private const int CurrentSchemaVersion = 2;
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TOfont", "settings.json");

    private static Timer? _timer;
    private static bool _loaded;

    /// <summary>最近一次加载失败原因（成功时为 null）</summary>
    public static string? LastLoadError { get; private set; }

    /// <summary>最近一次保存失败原因（成功时为 null）</summary>
    public static string? LastSaveError { get; private set; }

    private sealed class SettingsDto
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public int ScanMode { get; set; }
        public bool MsbFirst { get; set; } = true;
        public bool LitIs1 { get; set; } = true;
        public bool UseHex { get; set; } = true;
        public bool ShellAutoScroll { get; set; } = true;
        public bool CliEnabled { get; set; }
        public int CliPort { get; set; } = 8765;
        public bool AdvancedUnlocked { get; set; }
        public bool McpEnabled { get; set; }
        public bool LogicAnalyzerEnabled { get; set; }
        public bool McpServerEnabled { get; set; }
        public int? McpServerPort { get; set; } = 8766;
    }

    /// <summary>从磁盘加载设置到 <see cref="AppSettings"/>（只执行一次，失败保留默认值）。</summary>
    public static void Load()
    {
        lock (Sync)
        {
            if (_loaded) return;
            _loaded = true;
            LastLoadError = null;
            try
            {
                if (!File.Exists(FilePath)) return;
                var json = File.ReadAllText(FilePath);
                var dto = JsonSerializer.Deserialize<SettingsDto>(json, JsonOptions);
                if (dto == null)
                {
                    LastLoadError = "设置文件内容为空或格式无效，已使用默认设置。";
                    return;
                }
                AppSettings.ScanMode = dto.ScanMode is >= 0 and <= 3 ? dto.ScanMode : 0;
                AppSettings.MsbFirst = dto.MsbFirst;
                AppSettings.LitIs1 = dto.LitIs1;
                AppSettings.UseHex = dto.UseHex;
                AppSettings.ShellAutoScroll = dto.ShellAutoScroll;
                AppSettings.CliEnabled = dto.CliEnabled;
                AppSettings.CliPort = dto.CliPort is >= 1024 and <= 65535 ? dto.CliPort : 8765;
                AppSettings.AdvancedUnlocked = dto.AdvancedUnlocked;
                AppSettings.McpEnabled = dto.McpEnabled;
                AppSettings.LogicAnalyzerEnabled = dto.LogicAnalyzerEnabled;
                // 旧版 settings.json 缺少新字段时使用默认值：默认关闭、端口 8766
                AppSettings.McpServerEnabled = dto.McpServerEnabled;
                AppSettings.McpServerPort = dto.McpServerPort is >= 1024 and <= 65535 ? dto.McpServerPort.Value : 8766;
                // 逻辑分析仪依赖 MCP 管理；启用任一高级功能视为已解锁
                if (AppSettings.LogicAnalyzerEnabled)
                    AppSettings.McpEnabled = true;
                if (AppSettings.McpEnabled || AppSettings.LogicAnalyzerEnabled || AppSettings.McpServerEnabled)
                    AppSettings.AdvancedUnlocked = true;
            }
            catch (Exception ex)
            {
                LastLoadError = $"读取设置失败，已使用默认设置：{ex.Message}";
                Debug.WriteLine($"[TOfont] {LastLoadError}");
            }
        }
    }

    /// <summary>防抖保存（约 300ms 内的连续调用只写一次）。</summary>
    public static void RequestSave()
    {
        lock (Sync)
        {
            _timer ??= new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(300, Timeout.Infinite);
        }
    }

    /// <summary>立即保存当前设置（原子写：先写临时文件再替换）。</summary>
    public static void Save()
    {
        lock (Sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath)!;
                Directory.CreateDirectory(dir);
                var dto = new SettingsDto
                {
                    SchemaVersion = CurrentSchemaVersion,
                    ScanMode = AppSettings.ScanMode,
                    MsbFirst = AppSettings.MsbFirst,
                    LitIs1 = AppSettings.LitIs1,
                    UseHex = AppSettings.UseHex,
                    ShellAutoScroll = AppSettings.ShellAutoScroll,
                    CliEnabled = AppSettings.CliEnabled,
                    CliPort = AppSettings.CliPort,
                    AdvancedUnlocked = AppSettings.AdvancedUnlocked,
                    McpEnabled = AppSettings.McpEnabled,
                    LogicAnalyzerEnabled = AppSettings.LogicAnalyzerEnabled,
                    McpServerEnabled = AppSettings.McpServerEnabled,
                    McpServerPort = AppSettings.McpServerPort
                };
                var json = JsonSerializer.Serialize(dto, JsonOptions);
                var tempPath = FilePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, FilePath, overwrite: true);
                LastSaveError = null;
            }
            catch (Exception ex)
            {
                LastSaveError = $"保存设置失败：{ex.Message}";
                Debug.WriteLine($"[TOfont] {LastSaveError}");
            }
        }
    }
}
