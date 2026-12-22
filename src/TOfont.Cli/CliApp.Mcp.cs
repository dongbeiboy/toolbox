using TOfont.Core.Mcp;

namespace TOfont.Cli;

public static partial class CliApp
{
    private const int MaxMcpLineChars = 8 * 1024 * 1024;

    private static readonly Dictionary<string, bool> McpSpec = new(StringComparer.Ordinal)
    {
        ["--verbose"] = false
    };

    private static int RunMcp(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin) =>
        RunMcpCoreAsync(args, stdout, stderr, stdin, CancellationToken.None).GetAwaiter().GetResult();

    private static Task<int> RunMcpAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin,
        CancellationToken ct) =>
        RunMcpCoreAsync(args, stdout, stderr, stdin, ct);

    /// <summary>
    /// stdio MCP Server：每行一条 JSON-RPC 2.0 消息（MCP stdio 传输），
    /// stdout 只输出协议 JSON，日志与错误仅写 stderr。
    /// </summary>
    private static async Task<int> RunMcpCoreAsync(string[] args, TextWriter stdout, TextWriter stderr,
        TextReader stdin, CancellationToken ct)
    {
        var opts = ParseCliOptions(args, McpSpec);
        var verbose = opts.Has("--verbose");

        using var session = new CliSerialSession();
        var registry = McpToolRegistry.CreateDefault(session);
        var handler = new McpJsonRpcHandler(registry);
        if (verbose)
        {
            stderr.WriteLine($"TOfont MCP stdio 服务已启动（{registry.Tools.Count} 个工具）");
            stderr.Flush();
        }

        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await stdin.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            string? response;
            if (line.Length > MaxMcpLineChars)
            {
                response = McpJsonRpcHandler.CreateErrorResponse(null, McpJsonRpcHandler.InvalidRequestCode,
                    $"请求行过长（{line.Length} 字符，上限 {MaxMcpLineChars}）。");
            }
            else
            {
                try
                {
                    response = await handler.HandleJsonAsync(line, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    stderr.WriteLine($"[mcp] 处理请求失败: {ex.Message}");
                    stderr.Flush();
                    response = McpJsonRpcHandler.CreateErrorResponse(null, McpJsonRpcHandler.InternalErrorCode,
                        "服务器内部错误。");
                }
            }

            if (response == null) continue;
            await stdout.WriteLineAsync(response).ConfigureAwait(false);
            await stdout.FlushAsync().ConfigureAwait(false);
        }
        return ExitCodes.Success;
    }
}
