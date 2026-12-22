using System.Diagnostics;
using System.Text.Json;

namespace TOfont.WinUI.Framework;

/// <summary>
/// 工具固定 / 最近使用记录 — 保存到 %LocalAppData%\TOfont\tool-usage.json。
/// 读写线程安全；使用临时文件 + 原子替换写入，文件缺失或损坏时安全回退为空记录。
/// 只记录工具 Id，不依赖具体页面；被禁用或未知的 Id 在排序/展示时自动忽略。
/// </summary>
public static class ToolUsageStore
{
    public const int MaxRecent = 8;
    private const int CurrentSchemaVersion = 1;

    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private static readonly List<string> Pinned = new();
    private static readonly List<string> Recent = new();
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TOfont", "tool-usage.json");
    private static bool _loaded;

    /// <summary>最近一次加载失败原因（成功或文件不存在时为 null）</summary>
    public static string? LastLoadError { get; private set; }

    /// <summary>最近一次保存失败原因（成功时为 null）</summary>
    public static string? LastSaveError { get; private set; }

    /// <summary>固定列表发生变化（在调用线程上触发，事件处理方负责切回 UI 线程）。</summary>
    public static event Action? PinnedChanged;

    /// <summary>最近使用列表发生变化（在调用线程上触发）。</summary>
    public static event Action? RecentChanged;

    private sealed class ToolUsageDto
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public List<string>? Pinned { get; set; }
        public List<string>? Recent { get; set; }
    }

    /// <summary>从磁盘加载（只执行一次；失败时回退为空记录）。</summary>
    public static void Load()
    {
        lock (Sync)
        {
            if (_loaded) return;
            _loaded = true;
            LoadCoreLocked();
        }
    }

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        LoadCoreLocked();
    }

    private static void LoadCoreLocked()
    {
        LastLoadError = null;
        Pinned.Clear();
        Recent.Clear();
        try
        {
            if (!File.Exists(FilePath)) return;
            var json = File.ReadAllText(FilePath);
            var dto = JsonSerializer.Deserialize<ToolUsageDto>(json, JsonOptions);
            if (dto == null)
            {
                LastLoadError = "工具使用记录为空或格式无效，已重置。";
                return;
            }
            if (dto.Pinned != null)
            {
                foreach (var id in dto.Pinned)
                    AddDistinct(Pinned, id);
            }
            if (dto.Recent != null)
            {
                foreach (var id in dto.Recent)
                {
                    if (Recent.Count >= MaxRecent) break;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        var normalized = id.Trim();
                        if (!Recent.Contains(normalized, StringComparer.Ordinal))
                            Recent.Add(normalized);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LastLoadError = $"读取工具使用记录失败，已重置：{ex.Message}";
            Debug.WriteLine($"[TOfont] {LastLoadError}");
            Pinned.Clear();
            Recent.Clear();
        }
    }

    private static bool AddDistinct(List<string> list, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var normalized = id.Trim();
        if (list.Contains(normalized, StringComparer.Ordinal)) return false;
        list.Add(normalized);
        return true;
    }

    private static void SaveCoreLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var dto = new ToolUsageDto
            {
                SchemaVersion = CurrentSchemaVersion,
                Pinned = Pinned.ToList(),
                Recent = Recent.ToList()
            };
            var json = JsonSerializer.Serialize(dto, JsonOptions);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
            LastSaveError = null;
        }
        catch (Exception ex)
        {
            LastSaveError = $"保存工具使用记录失败：{ex.Message}";
            Debug.WriteLine($"[TOfont] {LastSaveError}");
            try
            {
                var tempPath = FilePath + ".tmp";
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch { }
        }
    }

    public static bool IsPinned(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (Sync)
        {
            EnsureLoadedLocked();
            return Pinned.Contains(id.Trim(), StringComparer.Ordinal);
        }
    }

    public static IReadOnlyList<string> GetPinnedIds()
    {
        lock (Sync)
        {
            EnsureLoadedLocked();
            return Pinned.ToArray();
        }
    }

    public static IReadOnlyList<string> GetRecentIds()
    {
        lock (Sync)
        {
            EnsureLoadedLocked();
            return Recent.ToArray();
        }
    }

    /// <summary>设置固定状态；返回是否发生了实际变化。</summary>
    public static bool SetPinned(string id, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var normalized = id.Trim();
        bool changed;
        lock (Sync)
        {
            EnsureLoadedLocked();
            changed = pinned ? AddDistinct(Pinned, normalized) : Pinned.Remove(normalized);
            if (changed) SaveCoreLocked();
        }
        if (changed) RaisePinnedChanged();
        return changed;
    }

    /// <summary>切换固定状态；返回切换后是否为已固定。</summary>
    public static bool TogglePinned(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var normalized = id.Trim();
        bool pinned;
        lock (Sync)
        {
            EnsureLoadedLocked();
            pinned = !Pinned.Contains(normalized, StringComparer.Ordinal);
            if (pinned) Pinned.Add(normalized);
            else Pinned.Remove(normalized);
            SaveCoreLocked();
        }
        RaisePinnedChanged();
        return pinned;
    }

    /// <summary>记录最近使用：去重、最新在前、上限 <see cref="MaxRecent"/> 条。</summary>
    public static void RecordRecent(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var normalized = id.Trim();
        lock (Sync)
        {
            EnsureLoadedLocked();
            var index = Recent.FindIndex(x => string.Equals(x, normalized, StringComparison.Ordinal));
            if (index == 0) return;
            if (index > 0) Recent.RemoveAt(index);
            Recent.Insert(0, normalized);
            while (Recent.Count > MaxRecent)
                Recent.RemoveAt(Recent.Count - 1);
            SaveCoreLocked();
        }
        RaiseRecentChanged();
    }

    /// <summary>按固定顺序返回可见工具：已固定的在前（保持固定顺序），其余按 catalog 顺序。</summary>
    public static IReadOnlyList<ToolDescriptor> OrderTools(IEnumerable<ToolDescriptor> visibleTools)
    {
        var source = visibleTools.ToList();
        var byId = BuildToolMap(source);
        var pinnedSnapshot = GetPinnedIds();

        var result = new List<ToolDescriptor>(source.Count);
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in pinnedSnapshot)
        {
            if (byId.TryGetValue(id, out var tool) && added.Add(tool.Id))
                result.Add(tool);
        }
        foreach (var tool in source)
        {
            if (added.Add(tool.Id))
                result.Add(tool);
        }
        return result;
    }

    /// <summary>返回仍可见的固定工具（按固定顺序）。</summary>
    public static IReadOnlyList<ToolDescriptor> GetPinnedTools(IEnumerable<ToolDescriptor> visibleTools)
    {
        var byId = BuildToolMap(visibleTools);
        var pinnedSnapshot = GetPinnedIds();
        var result = new List<ToolDescriptor>();
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in pinnedSnapshot)
        {
            if (byId.TryGetValue(id, out var tool) && added.Add(tool.Id))
                result.Add(tool);
        }
        return result;
    }

    /// <summary>返回仍可见的最近使用工具（最新在前，最多 max 条）。</summary>
    public static IReadOnlyList<ToolDescriptor> GetRecentTools(IEnumerable<ToolDescriptor> visibleTools, int max = MaxRecent)
    {
        if (max <= 0) return Array.Empty<ToolDescriptor>();
        var byId = BuildToolMap(visibleTools);
        var recentSnapshot = GetRecentIds();
        var result = new List<ToolDescriptor>();
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in recentSnapshot)
        {
            if (result.Count >= max) break;
            if (byId.TryGetValue(id, out var tool) && added.Add(tool.Id))
                result.Add(tool);
        }
        return result;
    }

    private static Dictionary<string, ToolDescriptor> BuildToolMap(IEnumerable<ToolDescriptor> tools)
    {
        var map = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (!string.IsNullOrWhiteSpace(tool.Id))
                map[tool.Id] = tool;
        }
        return map;
    }

    private static void RaisePinnedChanged()
    {
        var handlers = PinnedChanged;
        if (handlers == null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try { ((Action)handler)(); }
            catch (Exception ex) { Debug.WriteLine($"[TOfont] PinnedChanged 处理失败：{ex.Message}"); }
        }
    }

    private static void RaiseRecentChanged()
    {
        var handlers = RecentChanged;
        if (handlers == null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try { ((Action)handler)(); }
            catch (Exception ex) { Debug.WriteLine($"[TOfont] RecentChanged 处理失败：{ex.Message}"); }
        }
    }
}
