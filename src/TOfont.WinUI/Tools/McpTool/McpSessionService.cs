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
/// Start/Stop/Dispose 经 SemaphoreSlim 串行化；任何失败/取消路径都会释放已创建的 transport。
/// </summary>
public class McpSessionService : IAsyncDisposable
{
    private readonly McpServerConfig _config;
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private ITransport? _transport;
    private McpClient? _client;
    private CancellationTokenSource? _cts;
    private volatile McpSessionState _state = McpSessionState.Stopped;

    /// <summary>当前会话状态</summary>
    public McpSessionState State => _state;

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
    public bool IsRunning => _state == McpSessionState.Running;

    /// <summary>
    /// 启动进程并完成 MCP 握手连接。
    /// 取消（调用方 ct 或 StopAsync）时清理资源并抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct);
        try
        {
            if (_state is McpSessionState.Starting or McpSessionState.Running)
                return false;

            _state = McpSessionState.Starting;
            LastError = null;
            ServerInfoText = null;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _cts = linked;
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
                ValidateConfig(options.Command, options.WorkingDirectory);

                var stdioTransport = new StdioClientTransport(options, NullLoggerFactory.Instance);
                var trackingTransport = new TrackingTransport(stdioTransport, t => _transport = t);
                _client = await McpClient.CreateAsync(trackingTransport, new McpClientOptions
                {
                    ClientInfo = new Implementation
                    {
                        Name = "tofont",
                        Version = "1.0.0"
                    }
                }, NullLoggerFactory.Instance, linked.Token);

                if (linked.IsCancellationRequested)
                    throw new OperationCanceledException(linked.Token);

                var info = _client.ServerInfo;
                ServerInfoText = info != null
                    ? $"{info.Name} v{info.Version}"
                    : _config.Name;

                _state = McpSessionState.Running;
                FireStateChanged();
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || linked.IsCancellationRequested)
            {
                LastError = "启动已取消";
                _state = McpSessionState.Failed;
                FireStateChanged();
                await DisposeClientAsync();
                throw;
            }
            catch (Exception ex)
            {
                LastError = DescribeStartError(ex);
                _state = McpSessionState.Failed;
                FireStateChanged();
                await DisposeClientAsync();
                return false;
            }
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <summary>停止进程并释放连接（会取消进行中的启动）</summary>
    public async Task StopAsync()
    {
        // 先取消进行中的启动，再等启动路径释放 _opLock，避免互相等待
        try { _cts?.Cancel(); } catch { }

        await _opLock.WaitAsync();
        try
        {
            if (_state == McpSessionState.Stopped)
                return;

            await DisposeClientAsync();
            _state = McpSessionState.Stopped;
            ServerInfoText = null;
            FireStateChanged();
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <summary>列出服务器暴露的工具</summary>
    public async Task<IList<McpClientTool>> ListToolsAsync(CancellationToken ct = default)
    {
        var client = _client;
        if (client == null) return Array.Empty<McpClientTool>();
        return await client.ListToolsAsync((RequestOptions?)null, ct);
    }

    /// <summary>
    /// 调用工具并返回结果文本。
    /// </summary>
    public async Task<string> CallToolAsync(string toolName, IReadOnlyDictionary<string, object?>? arguments, CancellationToken ct = default)
    {
        var client = _client;
        if (client == null)
            throw new InvalidOperationException("MCP 未连接，请先启动。");

        var result = await client.CallToolAsync(toolName, arguments, null, null, ct);
        if (result.IsError == true)
            throw new McpToolException(BuildErrorDetail(toolName, result), result);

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
    /// 优先解析 content 文本（完整 JSON），StructuredContent 兜底；两者都会解包 {"result": "&lt;json&gt;"} 嵌套。
    /// </summary>
    public async Task<JsonNode?> CallToolStructuredAsync(string toolName,
        IReadOnlyDictionary<string, object?>? arguments, CancellationToken ct = default)
    {
        var client = _client;
        if (client == null)
            throw new InvalidOperationException("MCP 未连接，请先启动。");

        var result = await client.CallToolAsync(toolName, arguments, null, null, ct);
        if (result.IsError == true)
            throw new McpToolException(BuildErrorDetail(toolName, result), result);

        // content 文本通常是完整 JSON（服务器返回 json.dumps 字符串），优先解析。
        if (result.Content is { Count: > 0 })
        {
            var contentText = string.Join("\n",
                result.Content.OfType<TextContentBlock>().Select(block => block.Text));
            var parsed = McpJson.TryParse(contentText);
            if (parsed != null)
                return McpJson.Unwrap(parsed);
        }

        // 2) StructuredContent 兜底，同样统一解包 result 嵌套
        if (result.StructuredContent is { } sc && sc.ValueKind != JsonValueKind.Undefined)
        {
            var parsed = McpJson.TryParse(sc.GetRawText());
            if (parsed != null)
                return McpJson.Unwrap(parsed);
        }

        return null;
    }

    /// <summary>拼装工具错误详情（Content 文本优先，其次是 StructuredContent 的 error/err/message）</summary>
    private static string BuildErrorDetail(string toolName, CallToolResult result)
    {
        var detail = new List<string>();
        if (result.Content is { Count: > 0 })
        {
            foreach (var block in result.Content)
            {
                if (block is TextContentBlock text && !string.IsNullOrWhiteSpace(text.Text))
                    detail.Add(text.Text.Trim());
            }
        }

        if (detail.Count == 0 && result.StructuredContent is { ValueKind: JsonValueKind.Object } sc)
        {
            var node = McpJson.TryParse(sc.GetRawText());
            var error = McpJson.GetFirstString(node, "error", "err", "message");
            if (!string.IsNullOrWhiteSpace(error))
                detail.Add(error);
            else
                detail.Add(sc.ToString());
        }

        var message = string.Join(" | ", detail);
        if (message.Length > 500) message = message[..500] + "…";
        return message.Length > 0 ? $"工具 {toolName} 返回错误: {message}" : $"工具 {toolName} 返回错误";
    }

    /// <summary>启动前校验命令与工作目录，给出比进程启动失败更明确的错误提示</summary>
    private static void ValidateConfig(string command, string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("MCP 配置缺少启动命令（Command），请在「MCP 管理」中填写。");

        var isPathLike = command.Contains('\\') || command.Contains('/') ||
                         (command.Length >= 2 && command[1] == ':');
        if (isPathLike && !File.Exists(command))
            throw new InvalidOperationException($"找不到 MCP 启动命令：{command}（请在「MCP 管理」中修正配置）");
        if (!string.IsNullOrWhiteSpace(workingDirectory) && !Directory.Exists(workingDirectory))
            throw new InvalidOperationException($"MCP 工作目录不存在：{workingDirectory}（请在「MCP 管理」中修正配置）");
    }

    private string DescribeStartError(Exception ex)
    {
        if (ex is System.ComponentModel.Win32Exception)
            return $"无法启动 MCP 进程（命令：{_config.Command}）：{ex.Message}";
        return ex.Message;
    }

    /// <summary>解析 KEY=VALUE 行列表为环境变量字典</summary>
    private static IDictionary<string, string?>? ParseEnvironment(List<string> lines)
    {
        if (lines == null || lines.Count == 0) return null;
        var dict = new Dictionary<string, string?>();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
            var idx = trimmed.IndexOf('=');
            if (idx <= 0) continue;
            dict[trimmed[..idx].Trim()] = trimmed[(idx + 1)..].Trim();
        }
        return dict.Count > 0 ? dict : null;
    }

    private async Task DisposeClientAsync()
    {
        var client = _client;
        _client = null;
        var transport = _transport;
        _transport = null;
        try
        {
            if (client != null)
            {
                try { await client.DisposeAsync(); } catch { }
            }
            if (transport != null)
            {
                try { await transport.DisposeAsync(); } catch { }
            }
        }
        finally
        {
            var cts = _cts;
            _cts = null;
            try { cts?.Dispose(); } catch { }
        }
    }

    private sealed class TrackingTransport(IClientTransport inner, Action<ITransport> onConnected) : IClientTransport
    {
        public string Name => inner.Name;

        public async Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default)
        {
            var transport = await inner.ConnectAsync(cancellationToken);
            onConnected(transport);
            return transport;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        GC.SuppressFinalize(this);
    }

    private void FireStateChanged() => StateChanged?.Invoke();
}

/// <summary>MCP 工具调用失败的异常（Message 携带截断后的错误详情，Result 保留原始结果）</summary>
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
