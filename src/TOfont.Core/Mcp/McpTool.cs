using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.Core.Mcp;

/// <summary>面向用户的工具校验/执行错误，消息直接返回给 MCP 客户端（不包含堆栈）。</summary>
public sealed class McpToolException : Exception
{
    public McpToolException(string message) : base(message)
    {
    }
}

/// <summary>MCP tools/call 的返回结果（文本内容 + 可选 isError）。</summary>
public sealed class McpToolResult
{
    public string Text { get; }
    public bool IsError { get; }

    private McpToolResult(string text, bool isError)
    {
        Text = text;
        IsError = isError;
    }

    public static McpToolResult Ok(string text) => new(text, false);
    public static McpToolResult Error(string text) => new(text, true);

    public JsonObject ToJson()
    {
        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = Text
            }
        };
        var result = new JsonObject { ["content"] = content };
        if (IsError) result["isError"] = true;
        return result;
    }
}

/// <summary>工具执行时可见的宿主上下文（当前仅串口会话）。</summary>
public sealed class McpToolContext
{
    public ISerialSession Serial { get; }

    public McpToolContext(ISerialSession serial)
    {
        Serial = serial;
    }
}

/// <summary>已注册的 MCP 工具定义。参数白名单直接取自 InputSchema 的顶层 properties。</summary>
public sealed class McpTool
{
    private readonly HashSet<string> _allowedParameters;
    private readonly Func<McpArguments, McpToolContext, CancellationToken, Task<McpToolResult>> _handler;

    public string Name { get; }
    public string Description { get; }
    public JsonObject InputSchema { get; }

    public McpTool(string name, string description, JsonObject inputSchema,
        Func<McpArguments, McpToolContext, CancellationToken, Task<McpToolResult>> handler)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("工具名称不能为空", nameof(name));
        Name = name;
        Description = description ?? "";
        InputSchema = inputSchema ?? throw new ArgumentNullException(nameof(inputSchema));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _allowedParameters = ExtractPropertyNames(InputSchema);
    }

    private static HashSet<string> ExtractPropertyNames(JsonObject schema)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (schema["properties"] is JsonObject props)
        {
            foreach (var pair in props)
                names.Add(pair.Key);
        }
        return names;
    }

    public Task<McpToolResult> InvokeAsync(JsonElement arguments, McpToolContext context, CancellationToken ct)
    {
        var parsed = new McpArguments(arguments, _allowedParameters);
        return _handler(parsed, context, ct);
    }

    /// <summary>同步工具工厂：返回文本即成功结果，抛出异常由注册表转换为 isError 结果。</summary>
    public static McpTool Sync(string name, string description, JsonObject inputSchema,
        Func<McpArguments, McpToolContext, string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new McpTool(name, description, inputSchema, (args, ctx, _) =>
        {
            var text = handler(args, ctx);
            return Task.FromResult(McpToolResult.Ok(text));
        });
    }

    /// <summary>异步工具工厂（支持 CancellationToken）。</summary>
    public static McpTool Async(string name, string description, JsonObject inputSchema,
        Func<McpArguments, McpToolContext, CancellationToken, Task<string>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new McpTool(name, description, inputSchema, async (args, ctx, ct) =>
        {
            var text = await handler(args, ctx, ct).ConfigureAwait(false);
            return McpToolResult.Ok(text);
        });
    }
}

/// <summary>Core 内部 JSON 序列化辅助（紧凑输出，避免转义中文）。</summary>
public static class McpJson
{
    public static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(JsonNode node, bool pretty = true) =>
        node.ToJsonString(pretty ? PrettyOptions : CompactOptions);

    public static string SerializeObject(object? value, bool pretty = true) =>
        JsonSerializer.Serialize(value, pretty ? PrettyOptions : CompactOptions);

    public static string Hex(ulong value, int minDigits = 1) =>
        "0x" + value.ToString(minDigits <= 1 ? "X" : "X" + minDigits);
}
