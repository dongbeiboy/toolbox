using System.Text.Json;
using System.Text.Json.Nodes;
using TOfont.Core.Svd;

namespace TOfont.Core.Mcp;

/// <summary>CMSIS-SVD 工具：信息、搜索、寄存器值解码、C 代码生成。</summary>
internal static class McpSvdTools
{
    private const int MaxXmlChars = 8 * 1024 * 1024;
    private const int MaxListedPeripheralRegisters = 64;

    private static readonly string[] SearchKindNames = ["all", "peripheral", "register", "field"];
    private static readonly string[] CodeKindNames = ["reset-macros", "value-macros", "init", "rmw"];

    public static IEnumerable<McpTool> CreateTools()
    {
        yield return CreateInfoTool();
        yield return CreateSearchTool();
        yield return CreateDecodeTool();
        yield return CreateCodegenTool();
    }

    private static (string, JsonObject) PathProp() =>
        ("path", McpSchema.String("SVD 文件路径（与 xml 二选一，最大 32 MiB）。", minLength: 1, maxLength: 4096));

    private static (string, JsonObject) XmlProp() =>
        ("xml", McpSchema.String("内联 SVD XML 文本（与 path 二选一，最长 8 MiB）。", minLength: 1, maxLength: MaxXmlChars));

    private static SvdDevice ResolveDevice(McpArguments args)
    {
        var hasPath = args.TryGet("path", out var pathValue) && pathValue.ValueKind != JsonValueKind.Null;
        var hasXml = args.TryGet("xml", out var xmlValue) && xmlValue.ValueKind != JsonValueKind.Null;
        if (hasPath && hasXml)
            throw new McpToolException("path 与 xml 不能同时使用。");
        if (!hasPath && !hasXml)
            throw new McpToolException("缺少 SVD 输入：需要 path（文件路径）或 xml（XML 文本）。");

        if (hasPath)
        {
            var path = args.RequireString("path", 1, 4096);
            var full = McpToolHelpers.RequireExistingFile(path, McpToolHelpers.MaxXmlFileBytes, "SVD 文件");
            return SvdParser.ParseFile(full);
        }
        var xml = args.RequireString("xml", 1, MaxXmlChars);
        return SvdParser.Parse(xml);
    }

    private static SvdPeripheral FindPeripheral(SvdDevice device, string name)
    {
        var trimmed = name.Trim();
        var found = device.Peripherals.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.Ordinal))
                    ?? device.Peripherals.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (found != null) return found;
        var names = string.Join(", ", device.Peripherals.Take(20).Select(p => p.Name));
        if (device.Peripherals.Count > 20) names += " …";
        throw new McpToolException($"未找到外设: {name}。可用: {(names.Length == 0 ? "(无)" : names)}");
    }

    private static SvdRegister FindRegister(SvdPeripheral peripheral, string name)
    {
        var trimmed = name.Trim();
        var found = peripheral.Registers.FirstOrDefault(r => string.Equals(r.Name, trimmed, StringComparison.Ordinal))
                    ?? peripheral.Registers.FirstOrDefault(r => string.Equals(r.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (found != null) return found;
        var names = string.Join(", ", peripheral.Registers.Take(20).Select(r => r.Name));
        if (peripheral.Registers.Count > 20) names += " …";
        throw new McpToolException($"外设 {peripheral.Name} 中未找到寄存器: {name}。可用: {(names.Length == 0 ? "(无)" : names)}");
    }

    private static string? ReadScalarText(McpArguments args, string name, bool required)
    {
        if (!args.TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            if (required) throw new McpToolException($"缺少必填参数: {name}");
            return null;
        }
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
        throw new McpToolException($"参数 {name} 需要字符串或数字。");
    }

    private static McpTool CreateInfoTool()
    {
        var schema = McpSchema.Object([], PathProp(), XmlProp());
        return McpTool.Sync("svd_info",
            "解析 CMSIS-SVD（文件路径或 XML 文本）并返回设备信息：名称、描述、位宽、外设/寄存器/位域数量及各外设基址与寄存器列表。",
            schema, (args, _) =>
            {
                var device = ResolveDevice(args);
                int registerCount = 0, fieldCount = 0;
                var peripherals = new JsonArray();
                foreach (var peripheral in device.Peripherals)
                {
                    var regNames = new JsonArray();
                    var truncated = false;
                    for (var i = 0; i < peripheral.Registers.Count; i++)
                    {
                        var reg = peripheral.Registers[i];
                        registerCount++;
                        fieldCount += reg.Fields.Count;
                        if (i < MaxListedPeripheralRegisters) regNames.Add(reg.Name);
                        else truncated = true;
                    }
                    var pObj = new JsonObject
                    {
                        ["name"] = peripheral.Name,
                        ["description"] = peripheral.Description,
                        ["baseAddress"] = McpJson.Hex(peripheral.BaseAddress),
                        ["registerCount"] = peripheral.Registers.Count,
                        ["registers"] = regNames
                    };
                    if (truncated) pObj["registersTruncated"] = true;
                    peripherals.Add(pObj);
                }

                var root = new JsonObject
                {
                    ["tool"] = "svd_info",
                    ["name"] = device.Name,
                    ["description"] = device.Description,
                    ["width"] = device.Width,
                    ["addressUnitBits"] = device.AddressUnitBits,
                    ["peripheralCount"] = device.Peripherals.Count,
                    ["registerCount"] = registerCount,
                    ["fieldCount"] = fieldCount,
                    ["peripherals"] = peripherals
                };
                return McpJson.Serialize(root);
            });
    }

    private static McpTool CreateSearchTool()
    {
        var schema = McpSchema.Object(["query"],
            PathProp(), XmlProp(),
            ("query", McpSchema.String("搜索关键字（不区分大小写，匹配名称、描述、外设基址与寄存器绝对地址）。", minLength: 1, maxLength: 256)),
            ("kind", McpSchema.String("结果类型过滤：all（默认）/ peripheral / register / field。", enumValues: SearchKindNames)),
            ("limit", McpSchema.Integer(1, 500, "最多返回的结果数量，默认 50（1~500）。")));

        return McpTool.Sync("svd_search",
            "在 SVD 中全局搜索外设 / 寄存器 / 位域（按名称、描述或地址），可按类型过滤并限制结果数量。",
            schema, (args, _) =>
            {
                var device = ResolveDevice(args);
                var query = args.RequireString("query", 1, 256);
                var kind = args.GetEnum("kind", SearchKindNames, "all");
                var limit = args.GetInt("limit", 50, 1, 500);

                // 先取全部命中再按类型过滤，保证 totalCount 与截断标记准确
                var response = SvdSearch.Search(device, query, int.MaxValue);
                var matched = response.Items.Where(item => kind == "all" || KindName(item.Kind) == kind).ToList();
                var items = new JsonArray();
                foreach (var item in matched.Take(limit))
                {
                    var obj = new JsonObject
                    {
                        ["kind"] = KindName(item.Kind),
                        ["peripheral"] = item.Peripheral.Name,
                        ["register"] = item.Register?.Name,
                        ["field"] = item.Field?.Name,
                        ["name"] = item.Name,
                        ["description"] = item.Description,
                        ["address"] = item.Address.HasValue ? McpJson.Hex(item.Address.Value) : null
                    };
                    if (item.Field != null)
                    {
                        obj["bitOffset"] = item.Field.BitOffset;
                        obj["bitWidth"] = item.Field.BitWidth;
                        obj["bitRange"] = item.Field.BitRangeText;
                    }
                    items.Add(obj);
                }

                var root = new JsonObject
                {
                    ["tool"] = "svd_search",
                    ["query"] = response.Query,
                    ["kind"] = kind,
                    ["limit"] = limit,
                    ["totalCount"] = matched.Count,
                    ["truncated"] = matched.Count > limit,
                    ["items"] = items
                };
                return McpJson.Serialize(root);
            });
    }

    private static string KindName(SvdSearchKind kind) => kind switch
    {
        SvdSearchKind.Peripheral => "peripheral",
        SvdSearchKind.Register => "register",
        _ => "field"
    };

    private static McpTool CreateDecodeTool()
    {
        var schema = McpSchema.Object(["peripheral", "register", "value"],
            PathProp(), XmlProp(),
            ("peripheral", McpSchema.String("外设名称（精确匹配，找不到时尝试不区分大小写）。", minLength: 1, maxLength: 128)),
            ("register", McpSchema.String("寄存器名称。", minLength: 1, maxLength: 128)),
            ("value", McpSchema.UInt64Like("寄存器值：0x 十六进制、0b 或 # 二进制、十进制，也可直接传 JSON 数字。")));

        return McpTool.Sync("svd_decode",
            "把寄存器值按 SVD 位域拆解：返回各字段原始值、二进制、匹配到的枚举名（含 isDefault 匹配）与寄存器地址/复位值等信息。",
            schema, (args, _) =>
            {
                var device = ResolveDevice(args);
                var peripheral = FindPeripheral(device, args.RequireString("peripheral", 1, 128));
                var register = FindRegister(peripheral, args.RequireString("register", 1, 128));
                var valueText = ReadScalarText(args, "value", required: true)!;

                var result = SvdValueDecoder.TryDecode(register, valueText, out var error);
                if (result == null)
                    throw new McpToolException(error);

                var fields = new JsonArray();
                foreach (var fieldDecode in result.Fields)
                {
                    var field = fieldDecode.Field;
                    var fieldObj = new JsonObject
                    {
                        ["name"] = field.Name,
                        ["description"] = field.Description,
                        ["bitOffset"] = field.BitOffset,
                        ["bitWidth"] = field.BitWidth,
                        ["bitRange"] = field.BitRangeText,
                        ["rawValue"] = fieldDecode.RawValue,
                        ["rawHex"] = SvdNumeric.ToHex(fieldDecode.RawValue, field.BitWidth),
                        ["binary"] = fieldDecode.Binary,
                        ["enum"] = fieldDecode.MatchedEnum?.Name,
                        ["enumDescription"] = fieldDecode.MatchedEnum?.Description,
                        ["matchedByDefault"] = fieldDecode.MatchedByDefault
                    };
                    fields.Add(fieldObj);
                }

                var root = new JsonObject
                {
                    ["tool"] = "svd_decode",
                    ["peripheral"] = peripheral.Name,
                    ["register"] = register.Name,
                    ["description"] = register.Description,
                    ["address"] = McpJson.Hex(register.AbsoluteAddress),
                    ["width"] = result.Width,
                    ["access"] = register.Access,
                    ["resetValue"] = register.ResetValue.HasValue ? SvdNumeric.ToHex(register.EffectiveResetValue, result.Width) : null,
                    ["value"] = SvdNumeric.ToHex(result.Value, result.Width),
                    ["valueDecimal"] = result.Value,
                    ["binary"] = result.Binary,
                    ["fields"] = fields
                };
                return McpJson.Serialize(root);
            });
    }

    private static McpTool CreateCodegenTool()
    {
        var schema = McpSchema.Object(["peripheral", "register"],
            PathProp(), XmlProp(),
            ("peripheral", McpSchema.String("外设名称。", minLength: 1, maxLength: 128)),
            ("register", McpSchema.String("寄存器名称。", minLength: 1, maxLength: 128)),
            ("kind", McpSchema.String(
                "生成类型：reset-macros 复位值宏定义（默认）；value-macros 当前值宏定义；init 整寄存器赋值；rmw 读改写位域代码。",
                enumValues: CodeKindNames)),
            ("value", McpSchema.UInt64Like("寄存器值（value-macros / init / rmw 使用；缺省为复位值）。")));

        return McpTool.Sync("svd_codegen",
            "根据 SVD 寄存器生成 C 代码片段：复位值/当前值宏（含位域位置、掩码与枚举）、初始化赋值或读改写（RMW）代码。",
            schema, (args, _) =>
            {
                var device = ResolveDevice(args);
                var peripheral = FindPeripheral(device, args.RequireString("peripheral", 1, 128));
                var register = FindRegister(peripheral, args.RequireString("register", 1, 128));
                var kindName = args.GetEnum("kind", CodeKindNames, "reset-macros");

                var value = register.EffectiveResetValue;
                var valueText = ReadScalarText(args, "value", required: false);
                if (valueText != null)
                {
                    if (!SvdValueDecoder.TryParseValue(valueText, register.Size, out value, out var error))
                        throw new McpToolException(error);
                }

                var kind = kindName switch
                {
                    "value-macros" => SvdCodeKind.ValueMacros,
                    "init" => SvdCodeKind.Initialize,
                    "rmw" => SvdCodeKind.ReadModifyWrite,
                    _ => SvdCodeKind.ResetValueMacros
                };
                return SvdCodeGenerator.Generate(peripheral, register, kind, value);
            });
    }
}
