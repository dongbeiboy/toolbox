using System.Text.Json.Nodes;

namespace TOfont.Core.Mcp;

/// <summary>
/// MCP 工具 JSON Schema 构造辅助。所有对象默认 additionalProperties=false，
/// 与工具的严格参数校验保持一致。
/// </summary>
public static class McpSchema
{
    public static JsonObject String(string? description = null, int? minLength = null, int? maxLength = null,
        IReadOnlyList<string>? enumValues = null)
    {
        var schema = new JsonObject { ["type"] = "string" };
        if (description != null) schema["description"] = description;
        if (minLength.HasValue) schema["minLength"] = minLength.Value;
        if (maxLength.HasValue) schema["maxLength"] = maxLength.Value;
        if (enumValues is { Count: > 0 })
        {
            var array = new JsonArray();
            foreach (var value in enumValues)
                array.Add(value);
            schema["enum"] = array;
        }
        return schema;
    }

    public static JsonObject Integer(long? minimum = null, long? maximum = null, string? description = null)
    {
        var schema = new JsonObject { ["type"] = "integer" };
        if (description != null) schema["description"] = description;
        if (minimum.HasValue) schema["minimum"] = minimum.Value;
        if (maximum.HasValue) schema["maximum"] = maximum.Value;
        return schema;
    }

    public static JsonObject Number(string? description = null)
    {
        var schema = new JsonObject { ["type"] = "number" };
        if (description != null) schema["description"] = description;
        return schema;
    }

    /// <summary>数字或十六进制等字符串形式的数值。</summary>
    public static JsonObject UInt64Like(string? description = null)
    {
        var schema = new JsonObject
        {
            ["description"] = description ?? "无符号 64 位整数：可传 JSON 数字，或字符串（十进制 / 0x 十六进制 / 0b 二进制 / 0o 八进制）"
        };
        var oneOf = new JsonArray
        {
            new JsonObject { ["type"] = "integer", ["minimum"] = 0 },
            new JsonObject { ["type"] = "string", ["minLength"] = 1 }
        };
        schema["oneOf"] = oneOf;
        return schema;
    }

    public static JsonObject SInt64Like(string? description = null)
    {
        var schema = new JsonObject
        {
            ["description"] = description ?? "有符号 64 位整数：可传 JSON 数字，或字符串（十进制 / 0x 十六进制，可带负号）"
        };
        var oneOf = new JsonArray
        {
            new JsonObject { ["type"] = "integer" },
            new JsonObject { ["type"] = "string", ["minLength"] = 1 }
        };
        schema["oneOf"] = oneOf;
        return schema;
    }

    public static JsonObject Boolean(string? description = null)
    {
        var schema = new JsonObject { ["type"] = "boolean" };
        if (description != null) schema["description"] = description;
        return schema;
    }

    public static JsonObject Array(JsonObject items, int? minItems = null, int? maxItems = null, string? description = null)
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = items };
        if (description != null) schema["description"] = description;
        if (minItems.HasValue) schema["minItems"] = minItems.Value;
        if (maxItems.HasValue) schema["maxItems"] = maxItems.Value;
        return schema;
    }

    public static JsonObject Object(IReadOnlyList<string>? required, params (string Name, JsonObject Schema)[] properties)
    {
        var props = new JsonObject();
        foreach (var (name, schema) in properties)
            props[name] = schema;
        var result = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["additionalProperties"] = false
        };
        if (required is { Count: > 0 })
        {
            var requiredArray = new JsonArray();
            foreach (var name in required)
                requiredArray.Add(name);
            result["required"] = requiredArray;
        }
        return result;
    }
}
