using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TOfont.Core.Serial;

public enum AutomationStepKind
{
    Send,
    Delay,
    Expect,
    Loop
}

/// <summary>
/// 自动化脚本步骤。JSON 字段（type）：
///   send   : { "type":"send", "mode":"hex"|"text", "data":"..." }
///   delay  : { "type":"delay", "ms":100 }
///   expect : { "type":"expect", "pattern":"正则", "timeoutMs":1000(可选), "ignoreCase":false(可选) }
///   loop   : { "type":"loop", "count":3, "steps":[ ... ] }
/// 可选 "name" 用于日志显示。
/// </summary>
public sealed class AutomationStep
{
    public AutomationStepKind Kind { get; set; }
    public string? Name { get; set; }
    public string? Mode { get; set; }
    public string? Data { get; set; }
    public int DelayMs { get; set; }
    public string? Pattern { get; set; }
    public int TimeoutMs { get; set; }
    public bool IgnoreCase { get; set; }
    public int Count { get; set; } = 1;
    public List<AutomationStep> Steps { get; set; } = [];
}

/// <summary>自动化测试脚本（JSON 格式，version=1）。</summary>
public sealed class AutomationScript
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string EncodingName { get; set; } = "utf-8";
    public int DefaultTimeoutMs { get; set; } = 1000;
    public int MaxTotalSteps { get; set; } = 100_000;
    public List<AutomationStep> Steps { get; set; } = [];
}

/// <summary>自动化脚本 JSON 编解码与校验。</summary>
public static class AutomationScriptCodec
{
    public const int CurrentVersion = 1;
    public const int MaxLoopCount = 10_000;
    public const int MaxNestingDepth = 8;
    public const int MaxParsedSteps = 20_000;
    public const int MaxTimeoutMs = 600_000;

    public const string SampleJson = """
{
  "version": 1,
  "name": "示例：请求并等待响应",
  "description": "发送 HEX 请求并等待文本响应；随后循环发送文本心跳 2 次",
  "encoding": "utf-8",
  "defaultTimeoutMs": 1000,
  "steps": [
    { "type": "delay", "ms": 100 },
    { "type": "send", "mode": "hex", "data": "01 03 00 00 00 0A C5 CD" },
    { "type": "expect", "pattern": "OK|READY", "timeoutMs": 1500, "ignoreCase": true },
    {
      "type": "loop",
      "count": 2,
      "steps": [
        { "type": "send", "mode": "text", "data": "PING\r\n" },
        { "type": "expect", "pattern": "PONG" }
      ]
    }
  ]
}
""";

    public static AutomationScript Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new FormatException("脚本内容为空");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            throw new FormatException($"JSON 解析失败: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("脚本根节点必须是 JSON 对象");

            if (!root.TryGetProperty("version", out var versionEl))
                throw new FormatException("缺少 version 字段（当前支持 version=1）");
            if (versionEl.ValueKind != JsonValueKind.Number || !versionEl.TryGetInt32(out var version) ||
                version != CurrentVersion)
                throw new FormatException($"不支持的脚本版本（当前支持 {CurrentVersion}）");

            var script = new AutomationScript
            {
                Name = GetOptionalString(root, "name", "name") ?? "",
                Description = GetOptionalString(root, "description", "description") ?? "",
                EncodingName = GetOptionalString(root, "encoding", "encoding") ?? "utf-8"
            };
            if (SerialTextCodec.Resolve(script.EncodingName) == null)
                throw new FormatException($"不支持的编码: {script.EncodingName}");

            script.DefaultTimeoutMs = GetOptionalInt(root, "defaultTimeoutMs", "defaultTimeoutMs",
                script.DefaultTimeoutMs, 1, MaxTimeoutMs);
            script.MaxTotalSteps = GetOptionalInt(root, "maxTotalSteps", "maxTotalSteps",
                script.MaxTotalSteps, 1, 1_000_000);

            if (!root.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
                throw new FormatException("缺少 steps 数组");
            var counter = 0;
            script.Steps = ParseSteps(stepsEl, "", 0, ref counter);
            if (script.Steps.Count == 0)
                throw new FormatException("steps 不能为空");
            return script;
        }
    }

    public static string Serialize(AutomationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteString("name", script.Name ?? "");
            writer.WriteString("description", script.Description ?? "");
            writer.WriteString("encoding", string.IsNullOrWhiteSpace(script.EncodingName) ? "utf-8" : script.EncodingName);
            writer.WriteNumber("defaultTimeoutMs", script.DefaultTimeoutMs);
            writer.WriteNumber("maxTotalSteps", script.MaxTotalSteps);
            writer.WritePropertyName("steps");
            WriteSteps(writer, script.Steps);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static AutomationScript Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("脚本路径为空", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("脚本文件不存在", path);
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    public static void Save(AutomationScript script, string path)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("脚本路径为空", nameof(path));
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, Serialize(script), new UTF8Encoding(false));
    }

    private static List<AutomationStep> ParseSteps(JsonElement array, string parentPath, int depth, ref int counter)
    {
        if (depth > MaxNestingDepth)
            throw new FormatException("loop 嵌套层级过深（最多 8 层）");
        if (array.ValueKind != JsonValueKind.Array)
            throw new FormatException($"{DisplayPath(parentPath)}steps 必须是数组");

        var list = new List<AutomationStep>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var ctx = $"{DisplayPath(parentPath)}steps[{index}]";
            index++;
            if (++counter > MaxParsedSteps)
                throw new FormatException($"脚本步骤总数超过上限 {MaxParsedSteps}");
            if (item.ValueKind != JsonValueKind.Object)
                throw new FormatException($"{ctx} 必须是 JSON 对象");

            var type = GetOptionalString(item, "type", $"{ctx}.type");
            if (string.IsNullOrWhiteSpace(type))
                throw new FormatException($"{ctx} 缺少 type 字段（支持 send/delay/expect/loop）");
            var typeKey = type.Trim().ToLowerInvariant();
            var step = new AutomationStep { Name = GetOptionalString(item, "name", $"{ctx}.name") };

            switch (typeKey)
            {
                case "send":
                {
                    step.Kind = AutomationStepKind.Send;
                    var mode = (GetOptionalString(item, "mode", $"{ctx}.mode") ?? "hex").Trim().ToLowerInvariant();
                    if (mode is not ("hex" or "text"))
                        throw new FormatException($"{ctx}.mode 只能是 \"hex\" 或 \"text\"");
                    var data = GetOptionalString(item, "data", $"{ctx}.data");
                    if (data == null)
                        throw new FormatException($"{ctx} 缺少 data 字段");
                    if (mode == "hex")
                    {
                        if (SerialHex.Parse(data).Length == 0)
                            throw new FormatException($"{ctx}.data HEX 内容为空或无效");
                    }
                    else if (data.Length == 0)
                    {
                        throw new FormatException($"{ctx}.data 文本不能为空");
                    }
                    step.Mode = mode;
                    step.Data = data;
                    break;
                }
                case "delay":
                {
                    step.Kind = AutomationStepKind.Delay;
                    if (!item.TryGetProperty("ms", out var msEl) || msEl.ValueKind != JsonValueKind.Number ||
                        !msEl.TryGetInt32(out var ms))
                        throw new FormatException($"{ctx} 缺少整数 ms 字段");
                    if (ms < 0 || ms > 3_600_000)
                        throw new FormatException($"{ctx}.ms 必须在 0 ~ 3600000 之间");
                    step.DelayMs = ms;
                    break;
                }
                case "expect":
                {
                    step.Kind = AutomationStepKind.Expect;
                    var pattern = GetOptionalString(item, "pattern", $"{ctx}.pattern");
                    if (string.IsNullOrEmpty(pattern))
                        throw new FormatException($"{ctx} 缺少 pattern 字段");
                    try
                    {
                        _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                    }
                    catch (ArgumentException ex)
                    {
                        throw new FormatException($"{ctx}.pattern 不是有效的正则表达式: {ex.Message}", ex);
                    }
                    step.Pattern = pattern;
                    step.TimeoutMs = GetOptionalInt(item, "timeoutMs", $"{ctx}.timeoutMs", 0, 1, MaxTimeoutMs);
                    if (item.TryGetProperty("ignoreCase", out var ignoreEl))
                    {
                        if (ignoreEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            throw new FormatException($"{ctx}.ignoreCase 必须是布尔值");
                        step.IgnoreCase = ignoreEl.GetBoolean();
                    }
                    break;
                }
                case "loop":
                {
                    step.Kind = AutomationStepKind.Loop;
                    if (!item.TryGetProperty("count", out var countEl) || countEl.ValueKind != JsonValueKind.Number ||
                        !countEl.TryGetInt32(out var count))
                        throw new FormatException($"{ctx} 缺少整数 count 字段");
                    if (count < 1 || count > MaxLoopCount)
                        throw new FormatException($"{ctx}.count 必须在 1 ~ {MaxLoopCount} 之间");
                    step.Count = count;
                    if (!item.TryGetProperty("steps", out var subEl))
                        throw new FormatException($"{ctx} 缺少 steps 数组");
                    var subCounter = counter;
                    var subList = ParseSteps(subEl, $"{ctx}.", depth + 1, ref subCounter);
                    counter = subCounter;
                    if (subList.Count == 0)
                        throw new FormatException($"{ctx}.steps 不能为空");
                    step.Steps = subList;
                    break;
                }
                default:
                    throw new FormatException($"{ctx} 未知步骤类型 '{type}'（支持 send/delay/expect/loop）");
            }
            list.Add(step);
        }
        return list;
    }

    private static void WriteSteps(Utf8JsonWriter writer, IReadOnlyList<AutomationStep> steps)
    {
        writer.WriteStartArray();
        foreach (var step in steps) WriteStep(writer, step);
        writer.WriteEndArray();
    }

    private static void WriteStep(Utf8JsonWriter writer, AutomationStep step)
    {
        writer.WriteStartObject();
        switch (step.Kind)
        {
            case AutomationStepKind.Send:
                writer.WriteString("type", "send");
                if (!string.IsNullOrEmpty(step.Name)) writer.WriteString("name", step.Name);
                writer.WriteString("mode", string.IsNullOrWhiteSpace(step.Mode) ? "hex" : step.Mode);
                writer.WriteString("data", step.Data ?? "");
                break;
            case AutomationStepKind.Delay:
                writer.WriteString("type", "delay");
                if (!string.IsNullOrEmpty(step.Name)) writer.WriteString("name", step.Name);
                writer.WriteNumber("ms", step.DelayMs);
                break;
            case AutomationStepKind.Expect:
                writer.WriteString("type", "expect");
                if (!string.IsNullOrEmpty(step.Name)) writer.WriteString("name", step.Name);
                writer.WriteString("pattern", step.Pattern ?? "");
                if (step.TimeoutMs > 0) writer.WriteNumber("timeoutMs", step.TimeoutMs);
                if (step.IgnoreCase) writer.WriteBoolean("ignoreCase", true);
                break;
            case AutomationStepKind.Loop:
                writer.WriteString("type", "loop");
                if (!string.IsNullOrEmpty(step.Name)) writer.WriteString("name", step.Name);
                writer.WriteNumber("count", step.Count);
                writer.WritePropertyName("steps");
                WriteSteps(writer, step.Steps);
                break;
        }
        writer.WriteEndObject();
    }

    private static string? GetOptionalString(JsonElement obj, string name, string context)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind != JsonValueKind.String)
            throw new FormatException($"{context} 必须是字符串");
        return el.GetString();
    }

    private static int GetOptionalInt(JsonElement obj, string name, string context, int defaultValue, int min, int max)
    {
        if (!obj.TryGetProperty(name, out var el)) return defaultValue;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var value))
            throw new FormatException($"{context} 必须是整数");
        if (value < min || value > max)
            throw new FormatException($"{context} 必须在 {min} ~ {max} 之间");
        return value;
    }

    private static string DisplayPath(string path) => string.IsNullOrEmpty(path) ? "" : path;
}
