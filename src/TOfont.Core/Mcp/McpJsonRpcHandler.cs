using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.Core.Mcp;

/// <summary>
/// JSON-RPC 2.0 / MCP 协议处理器（与传输层解耦：CLI stdio 与 WinUI HTTP 共用）。
/// 支持 initialize、notifications/initialized（及其它通知）、ping、tools/list、tools/call，
/// 以及 JSON-RPC 批量请求。
/// </summary>
public sealed class McpJsonRpcHandler
{
    // JSON-RPC 2.0 标准错误码
    public const int ParseErrorCode = -32700;
    public const int InvalidRequestCode = -32600;
    public const int MethodNotFoundCode = -32601;
    public const int InvalidParamsCode = -32602;
    public const int InternalErrorCode = -32603;

    public const string ServerName = "tofont";

    /// <summary>服务端支持的最新 MCP 协议版本。</summary>
    public const string DefaultProtocolVersion = "2025-06-18";

    /// <summary>服务端兼容的 MCP 协议版本（按请求协商）。</summary>
    public static readonly IReadOnlyList<string> SupportedProtocolVersions =
        ["2024-11-05", "2025-03-26", "2025-06-18"];

    public static readonly string ServerInstructions =
        "TOfont 嵌入式工具箱 MCP 服务：提供字模/图片取模、CRC/校验和/数据变换、固件镜像处理、" +
        "CMSIS-SVD 解析与代码生成、串口收发等工具。字模/图像类工具返回 C 数组或 JSON；" +
        "涉及文件写入的工具必须显式给出 output 路径，默认不覆盖已有文件。";

    public McpToolRegistry Registry { get; }
    public string ServerVersion { get; }
    public string Instructions { get; }

    public McpJsonRpcHandler(McpToolRegistry? registry = null, string? serverVersion = null, string? instructions = null)
    {
        Registry = registry ?? McpToolRegistry.CreateDefault();
        ServerVersion = string.IsNullOrWhiteSpace(serverVersion) ? ResolveServerVersion() : serverVersion!;
        Instructions = string.IsNullOrWhiteSpace(instructions) ? ServerInstructions : instructions!;
    }

    private static string ResolveServerVersion()
    {
        var assembly = typeof(McpJsonRpcHandler).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }
        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    /// <summary>处理一条 JSON-RPC 文本消息（单条或数组批量），返回待发送的响应文本；通知返回 null。</summary>
    public async Task<string?> HandleJsonAsync(string json, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(json))
            return CreateParseErrorResponse();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return CreateParseErrorResponse();
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var length = root.GetArrayLength();
                if (length == 0)
                    return CreateErrorResponse(null, InvalidRequestCode, "无效请求：批量请求不能为空数组。");

                var responses = new JsonArray();
                foreach (var item in root.EnumerateArray())
                {
                    var response = await HandleMessageAsync(item, ct).ConfigureAwait(false);
                    if (response != null) responses.Add(response);
                }
                if (responses.Count == 0) return null;
                return responses.ToJsonString(McpJson.CompactOptions);
            }

            var single = await HandleMessageAsync(root, ct).ConfigureAwait(false);
            return single?.ToJsonString(McpJson.CompactOptions);
        }
    }

    private async Task<JsonObject?> HandleMessageAsync(JsonElement element, CancellationToken ct)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return CreateErrorNode(null, InvalidRequestCode, "无效请求：消息必须是 JSON 对象。");

        // id 解析（尽力而为，供错误响应回显）
        var hasId = false;
        var idValid = true;
        JsonNode? idNode = null;
        if (element.TryGetProperty("id", out var idElement))
        {
            hasId = true;
            switch (idElement.ValueKind)
            {
                case JsonValueKind.String:
                    idNode = JsonValue.Create(idElement.GetString());
                    break;
                case JsonValueKind.Number:
                    try { idNode = JsonNode.Parse(idElement.GetRawText()); }
                    catch (JsonException) { idValid = false; }
                    break;
                case JsonValueKind.Null:
                    idNode = null;
                    break;
                default:
                    idValid = false;
                    break;
            }
        }

        if (!idValid)
            return CreateErrorNode(null, InvalidRequestCode, "无效请求：id 必须是字符串、数字或 null。");

        // 重复字段检查
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return CreateErrorNode(idNode, InvalidRequestCode, $"无效请求：字段重复 {property.Name}。");
        }

        if (!element.TryGetProperty("jsonrpc", out var versionElement) ||
            versionElement.ValueKind != JsonValueKind.String ||
            versionElement.GetString() != "2.0")
        {
            return CreateErrorNode(idNode, InvalidRequestCode, "无效请求：jsonrpc 必须为 \"2.0\"。");
        }

        if (!element.TryGetProperty("method", out var methodElement) ||
            methodElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrEmpty(methodElement.GetString()))
        {
            return CreateErrorNode(idNode, InvalidRequestCode, "无效请求：缺少 method 字符串。");
        }

        var method = methodElement.GetString()!;

        JsonElement? paramsElement = null;
        if (element.TryGetProperty("params", out var paramsValue) && paramsValue.ValueKind != JsonValueKind.Null)
            paramsElement = paramsValue;

        // 通知（无 id）：按 JSON-RPC 规范不返回任何响应
        if (!hasId)
            return null;

        try
        {
            switch (method)
            {
                case "initialize":
                    return HandleInitialize(idNode, paramsElement);
                case "ping":
                    return CreateResultNode(idNode, new JsonObject());
                case "tools/list":
                {
                    if (paramsElement is { } p && p.ValueKind != JsonValueKind.Object)
                        return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：tools/list 的 params 必须是对象。");
                    var result = new JsonObject
                    {
                        ["tools"] = Registry.BuildListResult()
                    };
                    return CreateResultNode(idNode, result);
                }
                case "tools/call":
                    return await HandleToolsCallAsync(idNode, paramsElement, ct).ConfigureAwait(false);
                default:
                    return CreateErrorNode(idNode, MethodNotFoundCode, $"方法不存在: {method}");
            }
        }
        catch (OperationCanceledException)
        {
            return CreateErrorNode(idNode, InternalErrorCode, "请求已取消。");
        }
        catch (Exception ex)
        {
            return CreateErrorNode(idNode, InternalErrorCode, $"服务器内部错误：{ex.Message}");
        }
    }

    private JsonObject HandleInitialize(JsonNode? idNode, JsonElement? paramsElement)
    {
        var negotiated = DefaultProtocolVersion;
        if (paramsElement is { } p)
        {
            if (p.ValueKind != JsonValueKind.Object)
                return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：initialize 的 params 必须是对象。");
            if (p.TryGetProperty("protocolVersion", out var versionProp) && versionProp.ValueKind != JsonValueKind.Null)
            {
                if (versionProp.ValueKind != JsonValueKind.String)
                    return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：protocolVersion 必须是字符串。");
                var requested = versionProp.GetString() ?? "";
                if (SupportedProtocolVersions.Contains(requested, StringComparer.Ordinal))
                    negotiated = requested;
            }
        }

        var result = new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion
            },
            ["instructions"] = Instructions
        };
        return CreateResultNode(idNode, result);
    }

    private async Task<JsonObject> HandleToolsCallAsync(JsonNode? idNode, JsonElement? paramsElement, CancellationToken ct)
    {
        if (paramsElement is not { } p || p.ValueKind != JsonValueKind.Object)
            return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：tools/call 需要 params 对象。");

        if (!p.TryGetProperty("name", out var nameProp) ||
            nameProp.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(nameProp.GetString()))
        {
            return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：tools/call 缺少工具名称 name。");
        }

        var toolName = nameProp.GetString()!;
        var tool = Registry.Find(toolName);
        if (tool == null)
            return CreateErrorNode(idNode, InvalidParamsCode, $"参数错误：未知工具 \"{toolName}\"。");

        JsonElement arguments = default;
        if (p.TryGetProperty("arguments", out var argsProp) && argsProp.ValueKind != JsonValueKind.Null)
        {
            if (argsProp.ValueKind != JsonValueKind.Object)
                return CreateErrorNode(idNode, InvalidParamsCode, "参数错误：tools/call 的 arguments 必须是 JSON 对象。");
            arguments = argsProp;
        }

        var result = await Registry.InvokeAsync(tool, arguments, ct).ConfigureAwait(false);
        return CreateResultNode(idNode, result.ToJson());
    }

    private static JsonObject CreateResultNode(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result
    };

    private static JsonObject CreateErrorNode(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };

    /// <summary>序列化一条 JSON-RPC 错误响应（compact）。</summary>
    public static string CreateErrorResponse(JsonNode? id, int code, string message) =>
        CreateErrorNode(id, code, message).ToJsonString(McpJson.CompactOptions);

    /// <summary>JSON 解析错误响应（-32700，id 为 null）。</summary>
    public static string CreateParseErrorResponse() =>
        CreateErrorResponse(null, ParseErrorCode, "解析错误：无效的 JSON。");
}
