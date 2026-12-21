using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// 一个 MCP 连接的会话状态
/// </summary>
public enum McpSessionState
{
    Stopped,    // 未启动
    Starting,   // 启动中
    Running,    // 已连接
    Failed      // 启动/连接失败
}

/// <summary>
/// 单个 MCP Server 会话管理 — 负责进程启动/停止、连接握手、工具列表、工具调用与日志捕获。
/// </summary>
public class McpSessionService : IAsyncDisposable
{
    private readonly McpServerConfig _config;
    private readonly object _lock = new();
    private StdioClientTransport? _transport;
    private McpClient? _client;
    private CancellationTokenSource? _cts;

    /// <summary>当前会话状态</summary>
    public McpSessionState State { get; private set; } = McpSessionState.Stopped;

    /// <summary>最近一次错误信息（Failed 状态时非空）</summary>
    public string? LastError { get; private set; }

    /// <summary>服务器信息（连接成功后填充）</summary>
    public string? ServerInfoText { get; private set; }

    /// <summary>配置</summary>
    public McpServerConfig Config => _config;

    /// <summary>状态变化事件（UI 订阅刷新）</summary>
    public event Action? StateChanged;

    /// <summary>进程 stderr 日志行事件</summary>
    public event Action<string>? LogLine;

    public McpSessionService(McpServerConfig config)
    {
        _config = config;
    }

    /// <summary>是否已连接</summary>
    public bool IsRunning => State == McpSessionState.Running;

    /// <summary>
    /// 启动进程并完成 MCP 握手连接。
    /// </summary>
    public async Task<bool> StartAsync()
    {
        lock (_lock)
        {
            if (State is McpSessionState.Starting or McpSessionState.Running)
                return false;
            State = McpSessionState.Starting;
            LastError = null;
            ServerInfoText = null;
            _cts = new CancellationTokenSource();
        }
        FireStateChanged();

        try
        {
            var options = new StdioClientTransportOptions
            {
                Name = _config.Name,
                Command = _config.Command,
                Arguments = _config.Args.ToArray(),
                WorkingDirectory = string.IsNullOrWhiteSpace(_config.WorkingDirectory)
                    ? null
                    : _config.WorkingDirectory,
                EnvironmentVariables = ParseEnvironment(_config.EnvironmentVariables),
                StandardErrorLines = line => LogLine?.Invoke(line)
            };

            _transport = new StdioClientTransport(options, NullLoggerFactory.Instance);
            _client = await McpClient.CreateAsync(_transport, new McpClientOptions
            {
                ClientInfo = new Implementation
                {
                    Name = "tofont",
                    Version = "1.0.0"
                }
            }, NullLoggerFactory.Instance, _cts.Token);

            var info = _client.ServerInfo;
            ServerInfoText = info != null
                ? $"{info.Name} v{info.Version}"
                : _config.Name;

            State = McpSessionState.Running;
            FireStateChanged();
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            State = McpSessionState.Failed;
            FireStateChanged();
            await DisposeClientAsync();
            return false;
        }
    }

    /// <summary>停止进程并释放连接</summary>
    public async Task StopAsync()
    {
        if (State is McpSessionState.Stopped)
            return;

        _cts?.Cancel();
        await DisposeClientAsync();
        State = McpSessionState.Stopped;
        ServerInfoText = null;
        FireStateChanged();
    }

    /// <summary>列出服务器暴露的工具</summary>
    public async Task<IList<McpClientTool>> ListToolsAsync(CancellationToken ct = default)
    {
        if (_client == null) return Array.Empty<McpClientTool>();
        return await _client.ListToolsAsync((RequestOptions?)null, ct);
    }

    /// <summary>
    /// 调用工具并返回结果。
    /// </summary>
    /// <param name="toolName">工具名</param>
    /// <param name="arguments">参数字典（可为 null）</param>
    /// <returns>工具返回的文本内容（多个 content block 拼接）</returns>
    public async Task<string> CallToolAsync(string toolName, IReadOnlyDictionary<string, object?>? arguments, CancellationToken ct = default)
    {
        if (_client == null)
            throw new InvalidOperationException("MCP 未连接，请先启动。");

        var result = await _client.CallToolAsync(toolName, arguments, null, null, ct);
        if (result.IsError == true)
            throw new McpToolException($"工具 {toolName} 返回错误", result);

        return FormatToolResult(result);
    }

    /// <summary>把 CallToolResult 的 content blocks 格式化为可读文本</summary>
    private static string FormatToolResult(CallToolResult result)
    {
        if (result.StructuredContent != null)
        {
            var structured = result.StructuredContent.ToString();
            if (!string.IsNullOrWhiteSpace(structured))
                return structured;
        }

        if (result.Content is { Count: > 0 })
        {
            var parts = new List<string>();
            foreach (var block in result.Content)
            {
                if (block is TextContentBlock text)
                    parts.Add(text.Text);
                else
                    parts.Add(block.ToString() ?? "");
            }
            return string.Join("\n", parts);
        }

        return "(无返回内容)";
    }

    /// <summary>
    /// 调用工具并返回结构化 JSON 结果（供 GUI 解析渲染）。
    /// 优先解析 content 文本（完整 JSON），StructuredContent 兜底并解包 result 嵌套。
    /// </summary>
    /// <param name="toolName">工具名</param>
    /// <param name="arguments">参数字典（可为 null）</param>
    /// <returns>解析后的 JSON 节点；无法解析时返回 null</returns>
    public async Task<JsonNode?> CallToolStructuredAsync(string toolName,
        IReadOnlyDictionary<string, object?>? arguments, CancellationToken ct = default)
    {
        if (_client == null)
            throw new InvalidOperationException("MCP 未连接，请先启动。");

        var result = await _client.CallToolAsync(toolName, arguments, null, null, ct);
        if (result.IsError == true)
            throw new McpToolException($"工具 {toolName} 返回错误", result);

        // content 文本通常是完整 JSON（服务器返回 json.dumps 字符串），优先解析。
        // FormatToolResult 会优先展示 StructuredContent，不能用于这里的优先级判断。
        var contentText = string.Join("\n", result.Content
            .OfType<TextContentBlock>()
            .Select(block => block.Text));
        if (TryParseJson(contentText, out var node))
            return node;

        // 2) StructuredContent 兜底：可能是 {"result": "<json字符串>"} 嵌套格式
        if (result.StructuredContent is { } sc && sc.ValueKind != JsonValueKind.Undefined)
        {
            if (TryParseJson(sc.GetRawText(), out var scNode))
            {
                // 解包 {"result": "..."} 嵌套：result 值是 JSON 字符串则继续解析
                if (scNode is JsonObject scObj && scObj["result"]?.GetValueKind() == JsonValueKind.String)
                {
                    var inner = scObj["result"]!.GetValue<string>();
                    if (TryParseJson(inner, out var innerNode))
                        return innerNode;
                }
                return scNode;
            }
        }

        return null;
    }

    /// <summary>尝试把字符串解析为 JSON 节点</summary>
    private static bool TryParseJson(string? text, out JsonNode? node)
    {
        node = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            node = JsonNode.Parse(text);
            return node != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>解析 KEY=VALUE 行列表为环境变量字典</summary>
    private static IDictionary<string, string?>? ParseEnvironment(List<string> lines)
    {
        if (lines == null || lines.Count == 0) return null;
        var dict = new Dictionary<string, string?>();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#")) continue;
            var idx = trimmed.IndexOf('=');
            if (idx <= 0) continue;
            dict[trimmed[..idx].Trim()] = trimmed[(idx + 1)..].Trim();
        }
        return dict.Count > 0 ? dict : null;
    }

    private async Task DisposeClientAsync()
    {
        try
        {
            if (_client != null)
            {
                await _client.DisposeAsync();
                _client = null;
            }
            _transport = null;
        }
        catch
        {
            // 释放失败忽略
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        GC.SuppressFinalize(this);
    }

    private void FireStateChanged() => StateChanged?.Invoke();
}

/// <summary>MCP 工具调用失败的异常（携带原始结果便于 UI 展示）</summary>
public class McpToolException : Exception
{
    public CallToolResult Result { get; }

    public McpToolException(string message, CallToolResult result) : base(message)
    {
        Result = result;
    }
}

/// <summary>空日志工厂 — 避免引入完整日志框架</summary>
internal sealed class NullLoggerFactory : ILoggerFactory
{
    public static readonly NullLoggerFactory Instance = new();
    public ILogger CreateLogger(string categoryName) => NullLogger.Instance;
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }
}

internal sealed class NullLogger : ILogger
{
    public static readonly NullLogger Instance = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => false;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) { }
}
