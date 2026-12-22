using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.Core.Mcp;

/// <summary>工具注册表：按名称索引工具、生成 tools/list 结果、执行工具并统一处理错误。</summary>
public sealed class McpToolRegistry
{
    /// <summary>单个工具返回文本的字符上限，避免超大结果淹没 MCP 客户端。</summary>
    public const int MaxResultChars = 2_000_000;

    private readonly List<McpTool> _tools = [];
    private readonly Dictionary<string, McpTool> _byName = new(StringComparer.Ordinal);
    private readonly ISerialSession _serial;

    public IReadOnlyList<McpTool> Tools => _tools;
    public ISerialSession Serial => _serial;

    public McpToolRegistry(ISerialSession? serialSession = null)
    {
        _serial = serialSession ?? UnavailableSerialSession.Instance;
        RegisterBuiltInTools();
    }

    /// <summary>创建包含全部内置工具的注册表。</summary>
    public static McpToolRegistry CreateDefault(ISerialSession? serialSession = null) => new(serialSession);

    private void RegisterBuiltInTools()
    {
        foreach (var tool in McpDataTools.CreateTools()) Register(tool);
        foreach (var tool in McpExtractionTools.CreateTools()) Register(tool);
        foreach (var tool in McpFirmwareTools.CreateTools()) Register(tool);
        foreach (var tool in McpSvdTools.CreateTools()) Register(tool);
        foreach (var tool in McpSerialTools.CreateTools()) Register(tool);
        foreach (var tool in McpAnimationTools.CreateTools()) Register(tool);
    }

    public void Register(McpTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (!_byName.TryAdd(tool.Name, tool))
            throw new InvalidOperationException($"工具名称重复: {tool.Name}");
        _tools.Add(tool);
    }

    public McpTool? Find(string name) => _byName.TryGetValue(name, out var tool) ? tool : null;

    public JsonArray BuildListResult()
    {
        var array = new JsonArray();
        foreach (var tool in _tools)
        {
            array.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone()
            });
        }
        return array;
    }

    public async Task<McpToolResult> InvokeAsync(McpTool tool, JsonElement arguments, CancellationToken ct = default)
    {
        try
        {
            var context = new McpToolContext(_serial);
            var result = await tool.InvokeAsync(arguments, context, ct).ConfigureAwait(false);
            if (result.Text.Length > MaxResultChars)
            {
                return McpToolResult.Error(
                    $"工具输出过大（{result.Text.Length} 字符，上限 {MaxResultChars}），请减少输入范围或使用文件输出参数。");
            }
            return result;
        }
        catch (McpToolException ex)
        {
            return McpToolResult.Error(ex.Message);
        }
        catch (OperationCanceledException)
        {
            return McpToolResult.Error("操作已取消。");
        }
        catch (Exception ex) when (IsExpectedToolException(ex))
        {
            return McpToolResult.Error(ex.Message);
        }
        catch (Exception ex)
        {
            var root = ex is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
                ? aggregate.InnerExceptions[0]
                : ex;
            return McpToolResult.Error($"工具执行失败：{root.Message}");
        }
    }

    private static bool IsExpectedToolException(Exception ex) =>
        ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
            or FormatException or OverflowException or JsonException or InvalidDataException
            or NotSupportedException or System.Xml.XmlException or Svd.SvdParseException
            or Firmware.FirmwareFormatException or Firmware.FirmwareOverlapException
            or System.Security.SecurityException;
}
