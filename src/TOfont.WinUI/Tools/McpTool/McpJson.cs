using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP 工具 JSON 结果解析帮助器 — 统一 result 嵌套解包与类型安全取值，
/// 避免 JsonNode.GetValue&lt;T&gt; 在字段类型变化时抛异常丢掉整包数据。
/// </summary>
public static class McpJson
{
    /// <summary>
    /// 解包 MCP 框架的 {"result": "&lt;json&gt;"} 嵌套（最多 3 层）；
    /// 非嵌套或内层不是 JSON 时原样返回。
    /// </summary>
    public static JsonNode? Unwrap(JsonNode? node)
    {
        for (var depth = 0; depth < 3; depth++)
        {
            if (node is not JsonObject obj) break;
            if (!obj.TryGetPropertyValue("result", out var resultNode)) break;
            if (resultNode is not JsonValue value || !value.TryGetValue<string>(out var raw)) break;
            if (string.IsNullOrWhiteSpace(raw)) break;

            JsonNode? inner;
            try
            {
                inner = JsonNode.Parse(raw);
            }
            catch
            {
                break;
            }
            if (inner is not JsonObject and not JsonArray) break;
            node = inner;
        }
        return node;
    }

    /// <summary>解析字符串为 JSON 节点；失败返回 null</summary>
    public static JsonNode? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonNode.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>安全取字符串字段（数字/布尔转成文本；对象/数组返回 null）</summary>
    public static string? GetString(JsonNode? node, string name)
    {
        if (!TryGetValue(node, name, out var value)) return null;
        if (value!.TryGetValue<string>(out var s)) return s;
        if (value.TryGetValue<bool>(out var b)) return b ? "true" : "false";
        if (value.TryGetValue<long>(out var l)) return l.ToString(CultureInfo.InvariantCulture);
        if (value.TryGetValue<double>(out var d)) return d.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>安全取整数字段（兼容数字、数字字符串与浮点数；取不到或类型不符返回默认值）</summary>
    public static long GetLong(JsonNode? node, string name, long defaultValue = 0)
    {
        if (!TryGetValue(node, name, out var value)) return defaultValue;
        if (value!.TryGetValue<long>(out var l)) return l;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<double>(out var d)) return (long)d;
        if (value.TryGetValue<string>(out var s) &&
            long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return defaultValue;
    }

    /// <summary>安全取 int 字段（溢出时按 int 范围钳制）</summary>
    public static int GetInt(JsonNode? node, string name, int defaultValue = 0)
    {
        var value = GetLong(node, name, defaultValue);
        return value > int.MaxValue ? int.MaxValue : value < int.MinValue ? int.MinValue : (int)value;
    }

    /// <summary>安全取布尔字段</summary>
    public static bool GetBool(JsonNode? node, string name, bool defaultValue = false)
    {
        if (!TryGetValue(node, name, out var value)) return defaultValue;
        if (value!.TryGetValue<bool>(out var b)) return b;
        if (value.TryGetValue<long>(out var l)) return l != 0;
        if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed)) return parsed;
        return defaultValue;
    }

    /// <summary>按名称顺序取第一个非空字符串（如 error / err / message）</summary>
    public static string? GetFirstString(JsonNode? node, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetString(node, name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }

    /// <summary>检查结果是否为显式 ok=false；是则返回错误文本，否则返回 null</summary>
    public static string? GetExplicitError(JsonNode? node)
    {
        node = Unwrap(node);
        if (node is not JsonObject obj) return null;
        if (!obj.TryGetPropertyValue("ok", out var okNode) || okNode is not JsonValue okValue) return null;
        if (!okValue.TryGetValue<bool>(out var ok) || ok) return null;
        return GetFirstString(obj, "error", "err", "message") ?? "服务器返回 ok=false";
    }

    private static bool TryGetValue(JsonNode? node, string name, out JsonValue? value)
    {
        value = null;
        if (node is JsonObject obj && obj.TryGetPropertyValue(name, out var child) && child is JsonValue v)
        {
            value = v;
            return true;
        }
        return false;
    }
}
