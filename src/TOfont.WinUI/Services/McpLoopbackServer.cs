using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using TOfont.Core.Mcp;

namespace TOfont.WinUI.Services;

/// <summary>
/// TOfont MCP 回环 HTTP 服务（最小 MCP Streamable HTTP 传输）。
/// 仅监听 127.0.0.1，TcpListener 手写极简 HTTP，不提供 CORS 头，校验 Host 仅允许本机名。
///
/// 端点：
///   POST /mcp    接收 JSON-RPC 2.0（单条或批量）；请求 -> 200 application/json，
///                仅通知 -> 202 空 body；无效 JSON -> 400 + JSON-RPC parse error(-32700)。
///   GET  /mcp    -> 405 + Allow: POST
///   GET  /health -> 200 状态 JSON
///   OPTIONS      -> 405（拒绝，不提供 CORS）
///   其他路径     -> 404
/// 限制：请求头 16 KiB -> 431，请求体 4 MiB -> 413，读超时 10 秒，并发连接上限 64。
/// 串口工具使用独立 SerialPortCliSession（复用 SerialPortCliService），不影响 GUI 与 CLI 8765 服务。
/// </summary>
public sealed class McpLoopbackServer : IDisposable
{
    public const int DefaultPort = 8766;
    public const int MaxHeaderBytes = 16 * 1024;
    public const int MaxBodyBytes = 4 * 1024 * 1024;
    public const int MaxConcurrentConnections = 64;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private const string JsonContentType = "application/json; charset=utf-8";

    private readonly SerialPortCliSession _serialSession = new();
    private readonly McpJsonRpcHandler _handler;
    private readonly object _clientsLock = new();
    private readonly HashSet<TcpClient> _clients = new();
    private readonly List<Task> _clientTasks = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _activeConnections;

    public int Port { get; }
    public bool IsRunning { get; private set; }
    public McpJsonRpcHandler Handler => _handler;

    public McpLoopbackServer(int port)
    {
        if (port is < 1024 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "端口必须在 1024~65535 之间。");
        Port = port;
        _handler = new McpJsonRpcHandler(McpToolRegistry.CreateDefault(_serialSession));
    }

    /// <summary>启动服务。返回空串表示成功，否则返回错误信息。</summary>
    public string Start()
    {
        lock (this)
        {
            if (IsRunning) return "";
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
                _listener = listener;
                _cts = new CancellationTokenSource();
                IsRunning = true;
                var token = _cts.Token;
                _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, token));
                return "";
            }
            catch (Exception ex)
            {
                try { listener?.Stop(); } catch { }
                _listener = null;
                _cts = null;
                _acceptLoop = null;
                IsRunning = false;
                return ex.Message;
            }
        }
    }

    public void Stop()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? loop;
        lock (this)
        {
            if (!IsRunning) return;
            IsRunning = false;
            listener = _listener;
            cts = _cts;
            loop = _acceptLoop;
            _listener = null;
            _cts = null;
            _acceptLoop = null;
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }

        TcpClient[] clients;
        Task[] tasks;
        lock (_clientsLock)
        {
            clients = _clients.ToArray();
            tasks = _clientTasks.ToArray();
        }
        foreach (var client in clients)
        {
            try { client.Close(); } catch { }
        }

        try
        {
            if (tasks.Length > 0)
                Task.WhenAll(tasks).Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 客户端任务被取消/异常均忽略
        }
        try { loop?.Wait(TimeSpan.FromSeconds(1)); } catch { }
        try { _serialSession.TryClose(TimeSpan.FromSeconds(1)); } catch { }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            catch { break; }

            if (Interlocked.Increment(ref _activeConnections) > MaxConcurrentConnections)
            {
                Interlocked.Decrement(ref _activeConnections);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (client)
                        using (var stream = client.GetStream())
                        {
                            await WriteResponseAsync(stream, 503, JsonError("服务繁忙：并发连接数超过上限"),
                                JsonContentType, "", CancellationToken.None);
                        }
                    }
                    catch { }
                }, CancellationToken.None);
                continue;
            }

            lock (_clientsLock)
            {
                _clients.Add(client);
                _clientTasks.RemoveAll(t => t.IsCompleted);
            }
            var task = Task.Run(() => HandleClientSafeAsync(client, ct), CancellationToken.None);
            lock (_clientsLock)
            {
                _clientTasks.RemoveAll(t => t.IsCompleted);
                _clientTasks.Add(task);
            }
        }
    }

    private async Task HandleClientSafeAsync(TcpClient client, CancellationToken serverToken)
    {
        try
        {
            await HandleClientAsync(client, serverToken);
        }
        catch
        {
            // 单连接异常不影响服务
        }
        finally
        {
            lock (_clientsLock)
                _clients.Remove(client);
            Interlocked.Decrement(ref _activeConnections);
            try { client.Dispose(); } catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverToken)
    {
        using var stream = client.GetStream();
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        readCts.CancelAfter(ReadTimeout);

        // 读取请求头（上限 16 KiB）
        var headerBuf = new byte[MaxHeaderBytes];
        var total = 0;
        var headerEnd = -1;
        while (total < headerBuf.Length)
        {
            var previousTotal = total;
            int n;
            try
            {
                n = await stream.ReadAsync(headerBuf.AsMemory(total, headerBuf.Length - total), readCts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { return; }
            if (n <= 0)
            {
                if (total == 0) return;
                break;
            }
            total += n;
            for (var i = Math.Max(0, previousTotal - 3); i <= total - 4; i++)
            {
                if (headerBuf[i] == 13 && headerBuf[i + 1] == 10 &&
                    headerBuf[i + 2] == 13 && headerBuf[i + 3] == 10)
                {
                    headerEnd = i + 4;
                    break;
                }
            }
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0)
        {
            if (total == 0) return;
            await WriteResponseAsync(stream, 431, JsonError("请求头超过 16 KiB 限制或未正确结束"),
                JsonContentType, "", serverToken);
            return;
        }

        var headerText = Encoding.ASCII.GetString(headerBuf, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 3 || !requestLine[2].StartsWith("HTTP/", StringComparison.Ordinal))
        {
            await WriteResponseAsync(stream, 400, JsonError("无效的请求行"), JsonContentType, "", serverToken);
            return;
        }
        var method = requestLine[0].ToUpperInvariant();
        var target = requestLine[1];
        var path = target.Split('?')[0];

        long contentLength = 0;
        var hasContentLength = false;
        var hasTransferEncoding = false;
        string? host = null;
        string? contentType = null;
        var headerError = "";
        foreach (var line in lines.Skip(1))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            var name = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (hasContentLength)
                {
                    headerError = "重复的 Content-Length";
                    break;
                }
                hasContentLength = true;
                if (!long.TryParse(value, out contentLength) || contentLength < 0)
                {
                    headerError = "无效的 Content-Length";
                    break;
                }
            }
            else if (name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                host = value;
            }
            else if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
            }
            else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                hasTransferEncoding = true;
            }
        }
        if (headerError.Length > 0)
        {
            await WriteResponseAsync(stream, 400, JsonError(headerError), JsonContentType, "", serverToken);
            return;
        }

        if (!IsAllowedHost(host))
        {
            await WriteResponseAsync(stream, 403, JsonError("Host 不被允许（仅限 127.0.0.1 / localhost / ::1）"),
                JsonContentType, "", serverToken);
            return;
        }

        // 拒绝 OPTIONS（不提供 CORS 预检）
        if (method == "OPTIONS")
        {
            await WriteResponseAsync(stream, 405, JsonError("不支持 OPTIONS（不提供 CORS）"),
                JsonContentType, path == "/mcp" ? "Allow: POST\r\n" : "", serverToken);
            return;
        }

        string[] allowedMethods;
        switch (path)
        {
            case "/mcp":
                allowedMethods = ["POST"];
                break;
            case "/health":
                allowedMethods = ["GET"];
                break;
            default:
                await WriteResponseAsync(stream, 404, JsonError($"未找到: {method} {path}"),
                    JsonContentType, "", serverToken);
                return;
        }

        if (!allowedMethods.Contains(method, StringComparer.Ordinal))
        {
            var extra = path == "/mcp" ? "Allow: POST\r\n" : "Allow: GET\r\n";
            await WriteResponseAsync(stream, 405, JsonError($"方法不允许: {method} {path}"),
                JsonContentType, extra, serverToken);
            return;
        }

        if (hasTransferEncoding)
        {
            await WriteResponseAsync(stream, 400, JsonError("不支持 Transfer-Encoding，请提供 Content-Length"),
                JsonContentType, "", serverToken);
            return;
        }

        if (contentLength > MaxBodyBytes)
        {
            await WriteResponseAsync(stream, 413, JsonError("请求体不能超过 4 MiB"), JsonContentType, "", serverToken);
            return;
        }

        if (path == "/health")
        {
            var health = JsonSerializer.Serialize(new
            {
                status = "ok",
                server = "tofont",
                transport = "streamable-http",
                port = Port,
                endpoint = "/mcp",
                tools = _handler.Registry.Tools.Count,
                serialOpen = _serialSession.IsOpen
            });
            await WriteResponseAsync(stream, 200, health, JsonContentType, "", serverToken);
            return;
        }

        // POST /mcp
        if (!IsJsonContentType(contentType))
        {
            await WriteResponseAsync(stream, 415, JsonError("Content-Type 必须是 application/json"),
                JsonContentType, "", serverToken);
            return;
        }

        byte[] body;
        if (contentLength == 0)
        {
            body = [];
        }
        else
        {
            body = new byte[contentLength];
            var read = 0;
            var leftover = total - headerEnd;
            if (leftover > 0)
            {
                var copy = (int)Math.Min(leftover, contentLength);
                Array.Copy(headerBuf, headerEnd, body, 0, copy);
                read = copy;
            }
            readCts.CancelAfter(ReadTimeout);
            try
            {
                while (read < contentLength)
                {
                    var n = await stream.ReadAsync(body.AsMemory(read, (int)(contentLength - read)), readCts.Token);
                    if (n <= 0) break;
                    read += n;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { return; }
            if (read != contentLength)
            {
                await WriteResponseAsync(stream, 400, JsonError("请求体不完整"), JsonContentType, "", serverToken);
                return;
            }
        }

        if (body.Length == 0)
        {
            await WriteResponseAsync(stream, 400, McpJsonRpcHandler.CreateParseErrorResponse(),
                JsonContentType, "", serverToken);
            return;
        }

        // 语法不合法直接返回 JSON-RPC parse error（-32700）
        try
        {
            using var document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            await WriteResponseAsync(stream, 400, McpJsonRpcHandler.CreateParseErrorResponse(),
                JsonContentType, "", serverToken);
            return;
        }

        string? responseJson;
        try
        {
            responseJson = await _handler.HandleJsonAsync(Encoding.UTF8.GetString(body), serverToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            await WriteResponseAsync(stream, 500,
                McpJsonRpcHandler.CreateErrorResponse(null, McpJsonRpcHandler.InternalErrorCode, "服务器内部错误。"),
                JsonContentType, "", serverToken);
            return;
        }

        if (responseJson == null)
        {
            // 仅包含通知：202 Accepted 空 body
            await WriteResponseAsync(stream, 202, null, "", "", serverToken);
            return;
        }

        await WriteResponseAsync(stream, 200, responseJson, JsonContentType, "", serverToken);
    }

    /// <summary>仅接受 127.0.0.1 / localhost / ::1（带可选端口）；缺失 Host 的本地客户端放行（与 CliServer 一致）。</summary>
    private static bool IsAllowedHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return true;
        var h = host.Trim();
        string hostOnly;
        if (h.StartsWith('['))
        {
            var end = h.IndexOf(']');
            if (end < 0) return false;
            hostOnly = h[1..end];
        }
        else
        {
            var colon = h.LastIndexOf(':');
            hostOnly = colon >= 0 ? h[..colon] : h;
        }
        return hostOnly.Equals("127.0.0.1", StringComparison.Ordinal) ||
               hostOnly.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               hostOnly.Equals("::1", StringComparison.Ordinal);
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType)) return false;
        var semi = contentType.IndexOf(';');
        var mediaType = (semi >= 0 ? contentType[..semi] : contentType).Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static string JsonError(string message) =>
        JsonSerializer.Serialize(new { ok = false, error = message });

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string? body,
        string contentType, string extraHeaders, CancellationToken ct)
    {
        var bodyBytes = body == null ? [] : Encoding.UTF8.GetBytes(body);
        var header = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(StatusText(status)).Append("\r\n");
        if (contentType.Length > 0)
            header.Append("Content-Type: ").Append(contentType).Append("\r\n");
        header.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n")
            .Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(extraHeaders))
            header.Append(extraHeaders);
        header.Append("\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), ct);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string StatusText(int code) => code switch
    {
        200 => "OK",
        202 => "Accepted",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Content Too Large",
        415 => "Unsupported Media Type",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "OK"
    };

    public void Dispose()
    {
        Stop();
        _serialSession.Dispose();
    }
}
