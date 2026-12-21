using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using TOfont.Core.Serial;

namespace TOfont.WinUI.Services;

/// <summary>
/// CLI 模式 HTTP 服务 — 通过 TcpListener 手写极简 HTTP 服务器，仅监听 127.0.0.1。
/// 让 agent 工具通过 REST API 远程使用串口助手。出于安全考虑不返回 CORS 头，
/// 校验 Host 仅允许 127.0.0.1 / localhost / ::1，并拒绝非 JSON 的 POST 请求体。
///
/// API：
///   GET  /api/health              → 服务健康检查
///   GET  /api/ports               → 串口列表
///   GET  /api/status              → 当前串口状态
///   POST /api/open                → 打开串口 {port, baud, dataBits, stopBits, parity}
///   POST /api/close               → 关闭串口
///   POST /api/send                → 发送 {data, mode:"hex"|"text", encoding:"gbk"|"utf-8"|...}
///   GET  /api/read?format=hex     → 读取并清空接收数据 {data, bytes, dropped, format}（拉模式）
///   GET  /api/stream?format=hex   → SSE 长连接实时推送接收数据（推模式，EventSource 可直接消费）
/// </summary>
public sealed class CliServer : IDisposable
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private static readonly Dictionary<string, string[]> AllowedMethods = new(StringComparer.Ordinal)
    {
        ["/api/health"] = ["GET"],
        ["/api/ports"] = ["GET"],
        ["/api/status"] = ["GET"],
        ["/api/open"] = ["POST"],
        ["/api/close"] = ["POST"],
        ["/api/send"] = ["POST"],
        ["/api/read"] = ["GET"],
        ["/api/stream"] = ["GET"]
    };

    private readonly SerialPortCliService _service = new();
    private readonly SemaphoreSlim _gate = new(1, 1); // 串口单客户端，请求串行处理
    private readonly object _clientsLock = new();
    private readonly HashSet<TcpClient> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public int Port { get; }
    public bool IsRunning { get; private set; }

    public CliServer(int port)
    {
        Port = port;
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
        lock (_clientsLock)
            clients = _clients.ToArray();
        foreach (var client in clients)
        {
            try { client.Close(); } catch { }
        }

        try { loop?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        try { _service.Close(); } catch { }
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

            lock (_clientsLock)
                _clients.Add(client);

            _ = Task.Run(async () =>
            {
                try { await HandleClientAsync(client, ct); }
                catch { }
                finally
                {
                    lock (_clientsLock)
                        _clients.Remove(client);
                    try { client.Dispose(); } catch { }
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverToken)
    {
        using var stream = client.GetStream();

        // 请求读取阶段整体限时 10 秒（WriteAsync/ReadAsync 不认 NetworkStream 的 ReadTimeout）
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        readCts.CancelAfter(ReadTimeout);

        // 读取请求头（直到空行），限制大小
        var headerBuf = new byte[8192];
        var total = 0;
        var headerEnd = -1;
        while (total < headerBuf.Length)
        {
            var previousTotal = total;
            var n = await stream.ReadAsync(headerBuf.AsMemory(total, headerBuf.Length - total), readCts.Token);
            if (n <= 0) return;
            total += n;
            // 查找 \r\n\r\n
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
            await WriteResponseAsync(stream, 431,
                Json(new { ok = false, error = "请求头超过 8 KiB 限制或未正确结束" }), "", serverToken);
            return;
        }

        var headerText = Encoding.ASCII.GetString(headerBuf, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 3 || !requestLine[2].StartsWith("HTTP/", StringComparison.Ordinal))
        {
            await WriteResponseAsync(stream, 400,
                Json(new { ok = false, error = "无效的请求行" }), "", serverToken);
            return;
        }
        var method = requestLine[0].ToUpperInvariant();
        var target = requestLine[1];

        // 解析 Content-Length / Host / Content-Type
        var contentLength = 0;
        var hasContentLength = false;
        string? host = null;
        string? contentType = null;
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
                    await WriteResponseAsync(stream, 400,
                        Json(new { ok = false, error = "重复的 Content-Length" }), "", serverToken);
                    return;
                }
                hasContentLength = true;
                if (!int.TryParse(value, out contentLength) || contentLength < 0)
                {
                    await WriteResponseAsync(stream, 400,
                        Json(new { ok = false, error = "无效的 Content-Length" }), "", serverToken);
                    return;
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
        }

        if (!IsAllowedHost(host))
        {
            await WriteResponseAsync(stream, 403,
                Json(new { ok = false, error = "Host 不被允许（仅限 127.0.0.1 / localhost）" }), "", serverToken);
            return;
        }

        if (contentLength > 1024 * 1024)
        {
            await WriteResponseAsync(stream, 413,
                Json(new { ok = false, error = "请求体不能超过 1 MiB" }), "", serverToken);
            return;
        }

        if (method == "POST" && contentLength > 0 && !IsJsonContentType(contentType))
        {
            await WriteResponseAsync(stream, 415,
                Json(new { ok = false, error = "Content-Type 必须是 application/json" }), "", serverToken);
            return;
        }

        // 读 body
        byte[]? body = null;
        if (contentLength > 0)
        {
            body = new byte[contentLength];
            var read = 0;
            // 可能部分 body 已在 headerBuf 中
            var leftover = total - headerEnd;
            if (leftover > 0)
            {
                var copy = Math.Min(leftover, contentLength);
                Array.Copy(headerBuf, headerEnd, body, 0, copy);
                read = copy;
            }
            while (read < contentLength)
            {
                var n = await stream.ReadAsync(body.AsMemory(read, contentLength - read), readCts.Token);
                if (n <= 0) break;
                read += n;
            }
            if (read != contentLength)
            {
                await WriteResponseAsync(stream, 400,
                    Json(new { ok = false, error = "请求体不完整" }), "", serverToken);
                return;
            }
        }

        var path = target.Split('?')[0];

        // 方法校验：已知路径只接受规定方法（含 OPTIONS 预检 → 405，不提供 CORS）
        if (AllowedMethods.TryGetValue(path, out var allowed) &&
            !allowed.Contains(method, StringComparer.Ordinal))
        {
            await WriteResponseAsync(stream, 405,
                Json(new { ok = false, error = $"方法不允许: {method} {path}" }),
                $"Allow: {string.Join(", ", allowed)}\r\n", serverToken);
            return;
        }

        // SSE 长连接：实时推送串口数据。不能占串行 gate，否则挂一个流会把其他请求全堵死
        if (path == "/api/stream")
        {
            await HandleSseAsync(stream, target, serverToken);
            return;
        }

        // 串行处理，避免并发操作同一串口
        await _gate.WaitAsync(serverToken);
        string payload;
        int statusCode;
        try
        {
            (statusCode, payload) = Route(method, target, body);
        }
        catch (Exception ex)
        {
            statusCode = 500;
            payload = Json(new { ok = false, error = ex.Message });
        }
        finally
        {
            _gate.Release();
        }

        await WriteResponseAsync(stream, statusCode, payload, "", serverToken);
    }

    /// <summary>仅接受 127.0.0.1 / localhost / ::1（带可选端口）；缺失 Host 的本地客户端放行</summary>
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

    /// <summary>
    /// SSE 端点：订阅串口接收事件，实时推送 text/event-stream。
    /// 文本模式下每个连接维护独立增量 Decoder，跨包的多字节字符自动合并；
    /// 客户端断开或服务停止时自动清理订阅。
    /// </summary>
    private async Task HandleSseAsync(NetworkStream stream, string target, CancellationToken ct)
    {
        var query = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";
        var format = GetQueryValue(query, "format");
        if (format is not ("hex" or "text")) format = "hex";
        var encodingName = GetQueryValue(query, "encoding");

        SerialTextCodec? decoder = null;
        if (format == "text")
        {
            var encoding = SerialTextCodec.Resolve(encodingName);
            if (encoding == null)
            {
                await WriteResponseAsync(stream, 400,
                    Json(new { ok = false, error = $"未知 encoding: {encodingName}" }), "", ct);
                return;
            }
            decoder = new SerialTextCodec(encoding);
        }

        // 响应头：text/event-stream，长连接，不写 Content-Length（客户端按帧解析）
        var header = new StringBuilder()
            .Append("HTTP/1.1 200 OK\r\n")
            .Append("Content-Type: text/event-stream; charset=utf-8\r\n")
            .Append("Cache-Control: no-cache\r\n")
            .Append("Connection: keep-alive\r\n")
            .Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), ct);
        await stream.FlushAsync(ct);

        // 数据管道：串口事件 → Channel → 推送；客户端断开时退订
        var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        void OnRx(byte[] chunk) => channel.Writer.TryWrite(chunk);
        _service.DataReceivedBlock += OnRx;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 等数据或心跳超时（15s），无数据时发注释帧保活
                bool hasData;
                using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    waitCts.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        hasData = await channel.Reader.WaitToReadAsync(waitCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        hasData = false; // 心跳超时
                    }
                }
                if (ct.IsCancellationRequested) break;

                if (hasData)
                {
                    while (channel.Reader.TryRead(out var chunk))
                    {
                        string data;
                        if (format == "text")
                        {
                            data = decoder!.Decode(chunk);
                            if (data.Length == 0) continue; // 字符还没凑齐，等后续字节
                        }
                        else
                        {
                            data = SerialHex.Format(chunk);
                        }
                        await WriteSseEventAsync(stream, "data",
                            Json(new { bytes = chunk.Length, format, data }), ct);
                    }
                }
                else
                {
                    await WriteSseCommentAsync(stream, "ping", ct);
                }
            }
        }
        catch (IOException) { /* 客户端断开 */ }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            _service.DataReceivedBlock -= OnRx;
        }
    }

    private static async Task WriteSseEventAsync(NetworkStream stream, string evt, string data, CancellationToken ct)
    {
        var frame = new StringBuilder()
            .Append("event: ").Append(evt).Append("\r\n")
            .Append("data: ").Append(data).Append("\r\n")
            .Append("\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(frame.ToString()), ct);
        await stream.FlushAsync(ct);
    }

    private static async Task WriteSseCommentAsync(NetworkStream stream, string comment, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(": " + comment + "\r\n\r\n"), ct);
        await stream.FlushAsync(ct);
    }

    private (int Code, string Payload) Route(string method, string target, byte[]? body)
    {
        var path = target.Split('?')[0];
        var query = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";

        switch (path)
        {
            case "/api/health":
                return (200, Json(new { status = "ok", port = Port }));

            case "/api/ports":
                return (200, Json(new { ports = SerialPortCliService.ListPorts() }));

            case "/api/status":
                return (200, Json(new
                {
                    open = _service.IsOpen,
                    port = _service.IsOpen ? _service.PortName : null,
                    baud = _service.IsOpen ? _service.BaudRate : 0,
                    dataBits = _service.IsOpen ? _service.DataBits : 0,
                    stopBits = _service.IsOpen ? _service.StopBits.ToString() : null,
                    parity = _service.IsOpen ? _service.Parity.ToString() : null
                }));

            case "/api/open" when method == "POST":
            {
                var d = ParseBody(body);
                var error = _service.Open(
                    GetString(d, "port") ?? "",
                    GetInt(d, "baud", 115200),
                    GetInt(d, "dataBits", 8),
                    GetString(d, "stopBits") ?? "1",
                    GetString(d, "parity") ?? "None");
                if (error.Length > 0)
                    return (400, Json(new { ok = false, error }));
                return (200, Json(new { ok = true }));
            }

            case "/api/close" when method == "POST":
            {
                var error = _service.Close();
                if (error.Length > 0)
                    return (400, Json(new { ok = false, error }));
                return (200, Json(new { ok = true }));
            }

            case "/api/send" when method == "POST":
            {
                var d = ParseBody(body);
                var data = GetString(d, "data") ?? "";
                var mode = (GetString(d, "mode") ?? "hex").ToLowerInvariant();
                var encodingName = GetString(d, "encoding");

                byte[] bytes;
                if (mode == "text")
                {
                    var encoding = SerialTextCodec.Resolve(encodingName);
                    if (encoding == null)
                        return (400, Json(new { ok = false, error = $"未知 encoding: {encodingName}" }));
                    bytes = new SerialTextCodec(encoding).Encode(data);
                }
                else
                {
                    bytes = SerialHex.Parse(data);
                }

                var error = _service.Send(bytes);
                if (error.Length > 0)
                    return (400, Json(new { ok = false, error }));
                return (200, Json(new { ok = true, bytes = bytes.Length }));
            }

            case "/api/read" when method == "GET":
            {
                var rx = _service.DrainReceived();
                var format = GetQueryValue(query, "format");
                if (format is not ("hex" or "text")) format = "hex";
                string data;
                if (format == "text")
                {
                    var encodingName = GetQueryValue(query, "encoding");
                    var encoding = SerialTextCodec.Resolve(encodingName);
                    if (encoding == null)
                        return (400, Json(new { ok = false, error = $"未知 encoding: {encodingName}" }));
                    data = encoding.GetString(rx.Data);
                }
                else
                {
                    data = SerialHex.Format(rx.Data);
                }
                return (200, Json(new
                {
                    bytes = rx.Data.Length,
                    dropped = rx.DroppedBytes,
                    format,
                    data
                }));
            }

            default:
                return (404, Json(new { ok = false, error = $"未找到: {method} {path}" }));
        }
    }

    private static JsonElement? ParseBody(byte[]? body)
    {
        if (body == null || body.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string? GetString(JsonElement? d, string name)
    {
        if (d is not { } e || !e.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
            return null;
        return p.GetString();
    }

    private static int GetInt(JsonElement? d, string name, int def)
    {
        if (d is not { } e || !e.TryGetProperty(name, out var p))
            return def;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v))
            return v;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var s))
            return s;
        return def;
    }

    private static string Json(object obj) => JsonSerializer.Serialize(obj);

    private static string GetQueryValue(string query, string name)
    {
        foreach (var part in query.Split('&'))
        {
            var separator = part.IndexOf('=');
            if (separator >= 0 && part[..separator].Equals(name, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(separator + 1)..].Replace('+', ' '));
        }
        return "";
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string body,
        string extraHeaders, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(StatusText(status)).Append("\r\n")
            .Append("Content-Type: application/json; charset=utf-8\r\n")
            .Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n")
            .Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(extraHeaders))
            header.Append(extraHeaders);
        header.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string StatusText(int code) => code switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Content Too Large",
        415 => "Unsupported Media Type",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        _ => "OK"
    };

    public void Dispose()
    {
        Stop();
        _service.Dispose();
        _gate.Dispose();
    }
}
