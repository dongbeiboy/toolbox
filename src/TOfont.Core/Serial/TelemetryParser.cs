using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TOfont.Core.Serial;

/// <summary>解析出的单个通道数值样本。</summary>
public readonly record struct TelemetrySample(string Channel, double Value, DateTimeOffset Timestamp);

/// <summary>
/// 文本遥测行解析器：支持三种输入
///   1. key=value：如 "temp=23.5 hum=55"（空格/逗号/分号分隔，等号两侧可有空格）
///   2. CSV：如 "23.5,55,1.2"（逗号或分号分隔，通道名 ch1、ch2…；整行必须都是数值）
///   3. JSON：如 {"temp":23.5,"hum":55} 或 [1,2,3]（递归提取数值字段，嵌套用点号连接）
/// </summary>
public sealed class TelemetryParser
{
    private static readonly Regex KeyValueRegex = new(
        @"([A-Za-z_][A-Za-z0-9_.\-]*)\s*=\s*([-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public int MaxJsonDepth { get; set; } = 8;

    public bool TryParse(string? line, DateTimeOffset timestamp, out List<TelemetrySample> samples)
    {
        samples = Parse(line, timestamp);
        return samples.Count > 0;
    }

    public List<TelemetrySample> Parse(string? line, DateTimeOffset timestamp)
    {
        var result = new List<TelemetrySample>();
        if (string.IsNullOrWhiteSpace(line)) return result;

        var text = line.Trim();
        if (text.Length == 0 || text[0] == '#') return result;

        if (text[0] is '{' or '[')
        {
            ParseJson(text, timestamp, result);
            return result;
        }

        if (text.Contains('='))
        {
            ParseKeyValue(text, timestamp, result);
            return result;
        }

        ParseCsv(text, timestamp, result);
        return result;
    }

    private static void ParseKeyValue(string text, DateTimeOffset timestamp, List<TelemetrySample> result)
    {
        foreach (Match match in KeyValueRegex.Matches(text))
        {
            if (!match.Success) continue;
            var key = match.Groups[1].Value;
            if (double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value))
            {
                result.Add(new TelemetrySample(key, value, timestamp));
            }
        }
    }

    private static void ParseCsv(string text, DateTimeOffset timestamp, List<TelemetrySample> result)
    {
        var parts = text.Split(text.Contains(',') ? ',' : ';');
        if (parts.Length == 0) return;

        var values = new List<double>(parts.Length);
        foreach (var part in parts)
        {
            var token = part.Trim();
            if (token.Length == 0) return; // 含空字段视为非纯数值行
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
                !double.IsFinite(v))
                return;
            values.Add(v);
        }

        for (var i = 0; i < values.Count; i++)
            result.Add(new TelemetrySample($"ch{i + 1}", values[i], timestamp));
    }

    private void ParseJson(string text, DateTimeOffset timestamp, List<TelemetrySample> result)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = Math.Max(2, MaxJsonDepth + 2) });
            ExtractJson(doc.RootElement, "", timestamp, result, 0);
        }
        catch (JsonException)
        {
            // 不完整的 JSON 行直接忽略
        }
    }

    private void ExtractJson(JsonElement element, string prefix, DateTimeOffset timestamp,
        List<TelemetrySample> result, int depth)
    {
        if (depth > MaxJsonDepth) return;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                if (prefix.Length > 0 && element.TryGetDouble(out var number) && double.IsFinite(number))
                    result.Add(new TelemetrySample(prefix, number, timestamp));
                break;

            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPrefix = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";
                    ExtractJson(property.Value, childPrefix, timestamp, result, depth + 1);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var childPrefix = prefix.Length == 0 ? $"ch{index + 1}" : $"{prefix}[{index}]";
                    ExtractJson(item, childPrefix, timestamp, result, depth + 1);
                    index++;
                }
                break;
        }
    }
}

/// <summary>
/// 跨数据块的行拆分器：把解码后的文本按 \r / \n 拆成完整行，保留未完成尾部；
/// 超长行（无换行）会被丢弃直到下一个换行，避免缓冲区无限增长。
/// </summary>
public sealed class TelemetryLineBuffer
{
    private readonly StringBuilder _line = new();
    private bool _discarding;

    public int MaxLineLength { get; set; } = 4096;

    public int PendingLength => _line.Length;

    public List<string> Feed(string? text)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;

        foreach (var c in text)
        {
            if (c is '\r' or '\n')
            {
                CompleteLine(lines);
            }
            else if (_discarding)
            {
                // 丢弃超长行剩余部分
            }
            else if (_line.Length >= Math.Max(1, MaxLineLength))
            {
                _line.Clear();
                _discarding = true;
            }
            else
            {
                _line.Append(c);
            }
        }
        return lines;
    }

    public void Reset()
    {
        _line.Clear();
        _discarding = false;
    }

    private void CompleteLine(List<string> lines)
    {
        _discarding = false;
        if (_line.Length == 0) return;
        lines.Add(_line.ToString());
        _line.Clear();
    }
}
