using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.Core.Mcp;

/// <summary>
/// 严格参数校验辅助：拒绝未知字段、重复字段、类型不符、超出范围与非法枚举值。
/// 校验失败统一抛出 <see cref="McpToolException"/>，由注册表转换为 isError 结果。
/// </summary>
public sealed class McpArguments
{
    private readonly JsonElement _root;
    private readonly HashSet<string> _allowed;
    private readonly bool _isEmpty;

    public McpArguments(JsonElement root, IEnumerable<string>? allowedProperties = null)
    {
        _allowed = allowedProperties != null
            ? new HashSet<string>(allowedProperties, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        if (root.ValueKind == JsonValueKind.Undefined)
        {
            _isEmpty = true;
            return;
        }
        if (root.ValueKind != JsonValueKind.Object)
            throw new McpToolException("arguments 必须是 JSON 对象。");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new McpToolException($"参数重复: {property.Name}");
            if (!_allowed.Contains(property.Name))
            {
                var supported = _allowed.Count == 0 ? "该工具不接受任何参数" : "支持: " + string.Join(", ", _allowed.OrderBy(n => n, StringComparer.Ordinal));
                throw new McpToolException($"未知参数: {property.Name}（{supported}）");
            }
        }
        _root = root;
    }

    public bool IsEmpty => _isEmpty;

    public bool Has(string name) =>
        !_isEmpty && _root.TryGetProperty(name, out var value) &&
        value.ValueKind != JsonValueKind.Null;

    public bool TryGet(string name, out JsonElement value)
    {
        if (!_isEmpty && _root.TryGetProperty(name, out value)) return true;
        value = default;
        return false;
    }

    public string RequireString(string name, int minLength = 1, int maxLength = 1_000_000)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        return ReadString(name, value, minLength, maxLength);
    }

    public string GetString(string name, string defaultValue, int maxLength = 1_000_000)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return ReadString(name, value, 0, maxLength);
    }

    public string? GetOptionalString(string name, int maxLength = 1_000_000, int minLength = 0)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return ReadString(name, value, minLength, maxLength);
    }

    private static string ReadString(string name, JsonElement value, int minLength, int maxLength)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new McpToolException($"参数 {name} 需要字符串。");
        var text = value.GetString() ?? "";
        if (text.Length < minLength)
            throw new McpToolException(minLength <= 1 ? $"参数 {name} 不能为空。" : $"参数 {name} 长度不能少于 {minLength}。");
        if (text.Length > maxLength)
            throw new McpToolException($"参数 {name} 过长（{text.Length} 字符，上限 {maxLength}）。");
        return text;
    }

    public int RequireInt(string name, int min, int max)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        return ReadInt(name, value, min, max);
    }

    public int GetInt(string name, int defaultValue, int min, int max)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return ReadInt(name, value, min, max);
    }

    public int? GetOptionalInt(string name, int min, int max)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return ReadInt(name, value, min, max);
    }

    private static int ReadInt(string name, JsonElement value, int min, int max)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new McpToolException($"参数 {name} 需要整数。");
        if (number < min || number > max)
            throw new McpToolException($"参数 {name} 超出范围 {min}~{max}（收到 {number}）。");
        return number;
    }

    public bool GetBool(string name, bool defaultValue = false)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new McpToolException($"参数 {name} 需要布尔值（true/false）。");
        return value.GetBoolean();
    }

    public string RequireEnum(string name, IReadOnlyList<string> allowed)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        return ReadEnum(name, value, allowed);
    }

    public string GetEnum(string name, IReadOnlyList<string> allowed, string defaultValue)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return ReadEnum(name, value, allowed);
    }

    public string? GetOptionalEnum(string name, IReadOnlyList<string> allowed)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return ReadEnum(name, value, allowed);
    }

    private static string ReadEnum(string name, JsonElement value, IReadOnlyList<string> allowed)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new McpToolException($"参数 {name} 需要字符串，可选: {string.Join(" / ", allowed)}。");
        var text = (value.GetString() ?? "").Trim();
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        throw new McpToolException($"参数 {name} 的值 \"{text}\" 无效，可选: {string.Join(" / ", allowed)}。");
    }

    /// <summary>读取无符号 64 位整数：接受 JSON 数字不小于 0，或字符串（十进制/0x/0b/0o，允许下划线）。</summary>
    public ulong RequireUInt64(string name, ulong? min = null, ulong? max = null)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        return ReadUInt64(name, value, min, max);
    }

    public ulong GetUInt64(string name, ulong defaultValue, ulong? min = null, ulong? max = null)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return ReadUInt64(name, value, min, max);
    }

    private static ulong ReadUInt64(string name, JsonElement value, ulong? min, ulong? max)
    {
        ulong number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetUInt64(out number))
                throw new McpToolException($"参数 {name} 需要无符号 64 位整数。");
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";
            try
            {
                number = DataTools.RadixConverter.Parse(text);
            }
            catch (FormatException ex)
            {
                throw new McpToolException($"参数 {name} 无效：{ex.Message}");
            }
        }
        else
        {
            throw new McpToolException($"参数 {name} 需要整数或表示整数的字符串。");
        }

        if (min.HasValue && number < min.Value)
            throw new McpToolException($"参数 {name} 超出范围，最小值为 {min.Value}（0x{min.Value:X}）。");
        if (max.HasValue && number > max.Value)
            throw new McpToolException($"参数 {name} 超出范围，最大值为 {max.Value}（0x{max.Value:X}）。");
        return number;
    }

    /// <summary>读取有符号 64 位整数：接受 JSON 数字或字符串（十进制/0x 十六进制，可带负号）。</summary>
    public long RequireInt64(string name, long min = long.MinValue, long max = long.MaxValue)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        return ReadInt64(name, value, min, max);
    }

    public long GetInt64(string name, long defaultValue, long min = long.MinValue, long max = long.MaxValue)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return ReadInt64(name, value, min, max);
    }

    private static long ReadInt64(string name, JsonElement value, long min, long max)
    {
        long number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetInt64(out number))
                throw new McpToolException($"参数 {name} 需要 64 位整数。");
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            var text = (value.GetString() ?? "").Trim();
            var negative = false;
            if (text.StartsWith('-'))
            {
                negative = true;
                text = text[1..].TrimStart();
            }
            if (text.Length == 0)
                throw new McpToolException($"参数 {name} 无效：数值为空。");
            ulong magnitude;
            try
            {
                magnitude = DataTools.RadixConverter.Parse(text);
            }
            catch (FormatException ex)
            {
                throw new McpToolException($"参数 {name} 无效：{ex.Message}");
            }
            if (negative)
            {
                if (magnitude > (ulong)long.MaxValue + 1UL)
                    throw new McpToolException($"参数 {name} 超出有符号 64 位范围。");
                number = magnitude == (ulong)long.MaxValue + 1UL ? long.MinValue : -(long)magnitude;
            }
            else
            {
                if (magnitude > long.MaxValue)
                    throw new McpToolException($"参数 {name} 超出有符号 64 位范围。");
                number = (long)magnitude;
            }
        }
        else
        {
            throw new McpToolException($"参数 {name} 需要整数或表示整数的字符串。");
        }

        if (number < min || number > max)
            throw new McpToolException($"参数 {name} 超出范围 {min}~{max}（收到 {number}）。");
        return number;
    }

    public JsonElement RequireObject(string name)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        if (value.ValueKind != JsonValueKind.Object)
            throw new McpToolException($"参数 {name} 需要 JSON 对象。");
        return value;
    }

    public JsonElement? GetOptionalObject(string name)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new McpToolException($"参数 {name} 需要 JSON 对象。");
        return value;
    }

    public JsonElement RequireArray(string name, int minItems = 0, int maxItems = int.MaxValue)
    {
        if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new McpToolException($"缺少必填参数: {name}");
        if (value.ValueKind != JsonValueKind.Array)
            throw new McpToolException($"参数 {name} 需要 JSON 数组。");
        var count = value.GetArrayLength();
        if (count < minItems)
            throw new McpToolException($"参数 {name} 至少需要 {minItems} 项。");
        if (count > maxItems)
            throw new McpToolException($"参数 {name} 最多允许 {maxItems} 项（收到 {count}）。");
        return value;
    }

    /// <summary>为嵌套对象创建严格校验的包装器（未知字段同样报错）。</summary>
    public static McpArguments ForNested(JsonElement element, string label, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new McpToolException($"参数 {label} 需要 JSON 对象。");
        try
        {
            return new McpArguments(element, allowed);
        }
        catch (McpToolException ex)
        {
            throw new McpToolException($"参数 {label} 校验失败：{ex.Message}");
        }
    }
}
