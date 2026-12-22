using System.Text.Json;
using System.Text.Json.Nodes;
using TOfont.Core.DataTools;

namespace TOfont.Core.Mcp;

/// <summary>数据工具：CRC、校验和、字节变换、进制转换、位域、HEX dump / C 数组。</summary>
internal static class McpDataTools
{
    public static IEnumerable<McpTool> CreateTools()
    {
        yield return CreateCrcPresetsTool();
        yield return CreateCrcTool();
        yield return CreateChecksumTool();
        yield return CreateTransformTool();
        yield return CreateRadixTool();
        yield return CreateBitFieldTool();
        yield return CreateHexFormatTool();
    }

    private static (string, JsonObject)[] WithData(params (string, JsonObject)[] extra)
    {
        var list = new List<(string, JsonObject)>
        {
            ("data", McpSchema.String(
                "数据字符串：dataFormat=hex 时为十六进制字节串（空格/逗号分隔均可，支持 0x 前缀）；dataFormat=text 时为文本。与 file 二选一。",
                maxLength: 2_000_000)),
            ("file", McpSchema.String("读取原始字节的文件路径（与 data 二选一；具体大小上限见各工具说明，过大文件会被拒绝）。", minLength: 1, maxLength: 4096)),
            ("dataFormat", McpSchema.String("data 的格式，默认 hex。", enumValues: ["hex", "text"])),
            ("encoding", McpSchema.String("dataFormat=text 时的文本编码，默认 utf-8。", enumValues: ["utf-8", "ascii", "utf-16le", "utf-16be"]))
        };
        list.AddRange(extra);
        return [.. list];
    }

    // ---------- CRC ----------

    private static McpTool CreateCrcPresetsTool()
    {
        var schema = McpSchema.Object([]);
        return McpTool.Sync("crc_presets",
            "列出全部内置 CRC 预设（id、名称、宽度、多项式、初值、结果异或、输入/输出反射、标准校验值 \"123456789\"）。",
            schema, (_, _) => BuildPresetsJson());
    }

    private static string BuildPresetsJson()
    {
        var presets = new JsonArray();
        foreach (var preset in CrcPresets.All)
        {
            var p = preset.Parameters;
            presets.Add(new JsonObject
            {
                ["id"] = preset.Id,
                ["name"] = preset.Name,
                ["width"] = p.Width,
                ["polynomial"] = CrcCalculator.FormatHex(p.Polynomial, p.Width),
                ["initial"] = CrcCalculator.FormatHex(p.InitialValue, p.Width),
                ["xorOut"] = CrcCalculator.FormatHex(p.XorOutput, p.Width),
                ["reflectIn"] = p.ReflectInput,
                ["reflectOut"] = p.ReflectOutput,
                ["check"] = preset.CheckHex,
                ["checkDecimal"] = preset.Check
            });
        }
        return McpJson.Serialize(new JsonObject { ["presets"] = presets });
    }

    private static McpTool CreateCrcTool()
    {
        var schema = McpSchema.Object([],
            WithData(
                ("action", McpSchema.String(
                    "操作：compute 计算 CRC（默认）；append 在数据末尾附加 CRC 并输出新数据 HEX；verify 校验数据末尾附带的 CRC。",
                    enumValues: ["compute", "append", "verify"])),
                ("preset", McpSchema.String(
                    "CRC 预设（id 或名称，如 crc16-modbus / CRC-16/MODBUS；可用 crc_presets 查看全部）。与自定义参数互斥。",
                    minLength: 1, maxLength: 128)),
                ("width", McpSchema.Integer(1, 64, "自定义 CRC 宽度（1~64 位），使用自定义参数时必填。")),
                ("polynomial", McpSchema.UInt64Like("自定义多项式（常规表示，如 0x1021）。")),
                ("initial", McpSchema.UInt64Like("自定义初值，默认 0。")),
                ("xorOut", McpSchema.UInt64Like("自定义结果异或值，默认 0。")),
                ("reflectIn", McpSchema.Boolean("自定义输入反射，默认 false。")),
                ("reflectOut", McpSchema.Boolean("自定义输出反射，默认 false。")),
                ("byteOrder", McpSchema.String("append/verify 时 CRC 字节序，默认 big（大端）。", enumValues: ["big", "little"])),
                ("output", McpSchema.String("可选：append 时把附加 CRC 后的完整数据写入该文件（结果过大时不会内联返回 HEX）。", minLength: 1, maxLength: 4096)),
                ("overwrite", McpSchema.Boolean("output 已存在时是否覆盖，默认 false。"))));

        return McpTool.Sync("crc_compute",
            "计算 / 附加 / 校验 CRC：支持全部内置预设或自定义参数（宽度 1~64 位、多项式、初值、结果异或、输入/输出反射）。数据来自 data（HEX/文本）或 file（原始字节文件）。",
            schema, (args, _) =>
            {
                var action = args.GetEnum("action", ["compute", "append", "verify"], "compute");
                var parameters = ResolveCrcParameters(args, out var algorithmName);
                var outputPath = args.GetOptionalString("output", 4096, 1);
                if (outputPath != null && action != "append")
                    throw new McpToolException("output 仅适用于 action=append。");

                var data = McpToolHelpers.ReadDataBytes(args, maxFileBytes: McpToolHelpers.MaxCrcFileBytes);
                var byteOrder = args.GetEnum("byteOrder", ["big", "little"], "big");
                var bigEndian = byteOrder == "big";

                var result = new JsonObject
                {
                    ["tool"] = "crc_compute",
                    ["action"] = action,
                    ["algorithm"] = algorithmName,
                    ["width"] = parameters.Width,
                    ["byteOrder"] = byteOrder
                };

                switch (action)
                {
                    case "append":
                    {
                        var crc = CrcCalculator.Compute(data, parameters);
                        var appended = CrcCalculator.Append(data, parameters, bigEndian);
                        const int maxInlineBytes = (McpToolRegistry.MaxResultChars - 4096) / 3;
                        string? outputFull = null;
                        if (outputPath != null)
                        {
                            var inputPath = args.GetOptionalString("file", 4096, 1);
                            outputFull = McpToolHelpers.RequireOutputPath(outputPath, args.GetBool("overwrite"), inputPath);
                        }
                        result["inputBytes"] = data.Length;
                        result["crc"] = crc;
                        result["hex"] = CrcCalculator.FormatHex(crc, parameters.Width);
                        result["appendedBytes"] = appended.Length - data.Length;
                        result["outputLength"] = appended.Length;
                        if (outputFull != null)
                        {
                            try
                            {
                                File.WriteAllBytes(outputFull, appended);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                throw new McpToolException($"写入输出文件失败: {ex.Message}");
                            }
                            result["output"] = outputFull;
                            result["outputBytes"] = appended.Length;
                        }
                        if (appended.Length <= maxInlineBytes)
                        {
                            result["outputHex"] = DataInput.FormatHex(appended);
                        }
                        else if (outputFull != null)
                        {
                            result["outputHexOmitted"] = $"结果过大（{appended.Length} 字节），已写入 output 文件。";
                        }
                        else
                        {
                            throw new McpToolException(
                                $"append 结果 {appended.Length} 字节，内联 HEX 超过上限（约 {maxInlineBytes} 字节数据）；请设置 output 参数写入文件。");
                        }
                        break;
                    }
                    case "verify":
                    {
                        bool valid;
                        ulong expected, computed;
                        try
                        {
                            valid = CrcCalculator.Verify(data, parameters, bigEndian, out expected, out computed);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new McpToolException(ex.Message);
                        }
                        var crcBytes = CrcCalculator.WidthBytes(parameters.Width);
                        result["valid"] = valid;
                        result["expected"] = CrcCalculator.FormatHex(expected, parameters.Width);
                        result["computed"] = CrcCalculator.FormatHex(computed, parameters.Width);
                        result["expectedValue"] = expected;
                        result["computedValue"] = computed;
                        result["payloadBytes"] = Math.Max(0, data.Length - crcBytes);
                        break;
                    }
                    default:
                    {
                        var crc = CrcCalculator.Compute(data, parameters);
                        var big = CrcCalculator.GetCrcBytes(crc, parameters.Width, bigEndian: true);
                        var little = CrcCalculator.GetCrcBytes(crc, parameters.Width, bigEndian: false);
                        result["inputBytes"] = data.Length;
                        result["crc"] = crc;
                        result["hex"] = CrcCalculator.FormatHex(crc, parameters.Width);
                        result["bytesBigEndian"] = DataInput.FormatHex(big);
                        result["bytesLittleEndian"] = DataInput.FormatHex(little);
                        break;
                    }
                }
                return McpJson.Serialize(result);
            });
    }

    private static CrcParameters ResolveCrcParameters(McpArguments args, out string algorithmName)
    {
        var presetName = args.GetOptionalString("preset", 128, 1);
        var hasCustom = args.Has("width") || args.Has("polynomial") || args.Has("initial")
                        || args.Has("xorOut") || args.Has("reflectIn") || args.Has("reflectOut");

        if (presetName != null && hasCustom)
            throw new McpToolException("preset 与自定义参数（width/polynomial/initial/xorOut/reflectIn/reflectOut）不能同时使用。");

        if (presetName != null)
        {
            var preset = FindPreset(presetName)
                ?? throw new McpToolException(
                    $"未知 CRC 预设: {presetName}。可用: {string.Join(", ", CrcPresets.All.Select(p => p.Id))}（也可用 crc_presets 工具查看）。");
            algorithmName = preset.Name;
            return preset.Parameters;
        }

        if (!hasCustom)
            throw new McpToolException("需要 preset 预设，或自定义参数（至少提供 width 与 polynomial）。");

        var width = args.RequireInt("width", 1, 64);
        var polynomial = args.RequireUInt64("polynomial");
        var initial = args.GetUInt64("initial", 0);
        var xorOut = args.GetUInt64("xorOut", 0);
        var reflectIn = args.GetBool("reflectIn", false);
        var reflectOut = args.GetBool("reflectOut", false);
        var parameters = new CrcParameters(width, polynomial, initial, xorOut, reflectIn, reflectOut);
        try
        {
            parameters.Validate();
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new McpToolException(ex.Message);
        }
        algorithmName = "custom";
        return parameters;
    }

    private static CrcPreset? FindPreset(string name)
    {
        var trimmed = name.Trim();
        var normalized = NormalizePresetKey(trimmed);
        foreach (var preset in CrcPresets.All)
        {
            if (string.Equals(preset.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                NormalizePresetKey(preset.Id) == normalized ||
                NormalizePresetKey(preset.Name) == normalized)
            {
                return preset;
            }
        }
        return null;
    }

    private static string NormalizePresetKey(string value)
    {
        var chars = value.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    // ---------- 校验和 ----------

    private static McpTool CreateChecksumTool()
    {
        var schema = McpSchema.Object([],
            WithData(
                ("algorithm", McpSchema.String("校验算法：sum 累加和（默认）、xor 逐字节异或、lrc Modbus LRC。", enumValues: ["sum", "xor", "lrc"])),
                ("width", McpSchema.Integer(8, 32, "sum 的位宽：8 / 16 / 32，默认 8。"))));

        return McpTool.Sync("checksum_compute",
            "计算简单校验和：累加和（8/16/32 位截断）、逐字节 XOR、Modbus LRC（二补码取负）。",
            schema, (args, _) =>
            {
                var algorithm = args.GetEnum("algorithm", ["sum", "xor", "lrc"], "sum");
                var hasWidth = args.Has("width");
                var width = args.GetInt("width", 8, 8, 32);
                var data = McpToolHelpers.ReadDataBytes(args);

                ulong value;
                int effectiveWidth;
                if (algorithm == "sum")
                {
                    if (width is not (8 or 16 or 32))
                        throw new McpToolException($"sum 的 width 仅支持 8、16、32（收到 {width}）。");
                    value = ChecksumCalculator.Sum(data, width);
                    effectiveWidth = width;
                }
                else
                {
                    if (hasWidth && width != 8)
                        throw new McpToolException($"width 仅适用于 sum（xor/lrc 固定 8 位），收到 {width}。");
                    value = algorithm == "xor" ? ChecksumCalculator.Xor(data) : ChecksumCalculator.Lrc(data);
                    effectiveWidth = 8;
                }

                var result = new JsonObject
                {
                    ["tool"] = "checksum_compute",
                    ["algorithm"] = algorithm,
                    ["width"] = effectiveWidth,
                    ["inputBytes"] = data.Length,
                    ["value"] = value,
                    ["hex"] = McpJson.Hex(value, (effectiveWidth + 3) / 4)
                };
                return McpJson.Serialize(result);
            });
    }

    // ---------- 数据变换 ----------

    private static McpTool CreateTransformTool()
    {
        var schema = McpSchema.Object(["operation"],
            WithData(
                ("operation", McpSchema.String(
                    "变换操作：reverse-bytes 分组翻转字节序；reverse-bits 分组位反转（先逐字节位反转再翻转组内字节顺序）；bitwise-not 按位取反；negate 二补码取负。",
                    enumValues: ["reverse-bytes", "reverse-bits", "bitwise-not", "negate"])),
                ("groupSize", McpSchema.Integer(1, 64, "reverse-bytes / reverse-bits 的分组字节数，默认 1。")),
                ("byteOrder", McpSchema.String("negate 时输入数据的字节序，默认 big。", enumValues: ["big", "little"]))));

        return McpTool.Sync("data_transform",
            "对字节数据做变换：分组字节序翻转、分组位反转、按位取反、二补码取负。",
            schema, (args, _) =>
            {
                var operation = args.RequireEnum("operation", ["reverse-bytes", "reverse-bits", "bitwise-not", "negate"]);
                var groupSize = args.GetInt("groupSize", 1, 1, 64);
                var byteOrder = args.GetEnum("byteOrder", ["big", "little"], "big");
                var data = McpToolHelpers.ReadDataBytes(args, maxFileBytes: 256 * 1024, maxInlineBytes: 256 * 1024);

                byte[] output;
                try
                {
                    output = operation switch
                    {
                        "reverse-bytes" => DataTransforms.ReverseByteOrder(data, groupSize),
                        "reverse-bits" => DataTransforms.ReverseBitsPerGroup(data, groupSize),
                        "bitwise-not" => DataTransforms.BitwiseNot(data),
                        _ => DataTransforms.NegateTwosComplement(data, bigEndian: byteOrder == "big")
                    };
                }
                catch (ArgumentException ex)
                {
                    throw new McpToolException(ex.Message);
                }

                var result = new JsonObject
                {
                    ["tool"] = "data_transform",
                    ["operation"] = operation,
                    ["inputBytes"] = data.Length,
                    ["outputLength"] = output.Length,
                    ["outputHex"] = DataInput.FormatHex(output)
                };
                return McpJson.Serialize(result);
            });
    }

    // ---------- 进制转换 ----------

    private static McpTool CreateRadixTool()
    {
        var schema = McpSchema.Object(["value"],
            ("value", McpSchema.UInt64Like("要转换的无符号 64 位整数，支持 0x / 0b / 0o / 0d 前缀与下划线。")),
            ("bitWidth", McpSchema.Integer(1, 64, "可选：按该位宽校验范围并补零显示二进制。")),
            ("group", McpSchema.Integer(1, 64, "二进制每分组位数，默认 4。")));

        return McpTool.Sync("radix_convert",
            "无符号 64 位整数进制解析与转换（十进制 / 十六进制 / 八进制 / 二进制），支持位宽校验与二进制分组显示。",
            schema, (args, _) =>
            {
                var value = args.RequireUInt64("value");
                var bitWidth = args.GetOptionalInt("bitWidth", 1, 64);
                var group = args.GetInt("group", 4, 1, 64);
                if (bitWidth.HasValue && value > BitField.Mask(bitWidth.Value))
                    throw new McpToolException($"value 超出 {bitWidth.Value} 位无符号范围（最大 {McpJson.Hex(BitField.Mask(bitWidth.Value))}）。");

                var binary = RadixConverter.ToBinary(value, bitWidth ?? 1);
                var result = new JsonObject
                {
                    ["tool"] = "radix_convert",
                    ["value"] = value,
                    ["bitWidth"] = bitWidth,
                    ["decimal"] = value,
                    ["hexadecimal"] = "0x" + RadixConverter.Format(value, NumericBase.Hexadecimal),
                    ["octal"] = "0o" + RadixConverter.Format(value, NumericBase.Octal),
                    ["binary"] = "0b" + binary,
                    ["binaryGrouped"] = RadixConverter.GroupBinary(binary, group)
                };
                return McpJson.Serialize(result);
            });
    }

    // ---------- 位域 ----------

    private static McpTool CreateBitFieldTool()
    {
        var schema = McpSchema.Object(["action", "width"],
            ("action", McpSchema.String("操作：extract 提取位域（默认）；write 写入位域；mask 计算位域掩码。", enumValues: ["extract", "write", "mask"])),
            ("value", McpSchema.UInt64Like("源无符号 64 位值（extract / write 必填）。")),
            ("offset", McpSchema.Integer(0, 63, "位域起始偏移（0~63，extract / write 必填）。")),
            ("width", McpSchema.Integer(1, 64, "位域宽度（1~64）。")),
            ("fieldValue", McpSchema.UInt64Like("待写入位域的值（write 必填，不得超出 width 位）。")));

        return McpTool.Sync("bitfield_ops",
            "无符号 64 位值的位域提取、写入（保持其它位不变）与掩码计算。",
            schema, (args, _) =>
            {
                var action = args.GetEnum("action", ["extract", "write", "mask"], "extract");
                var width = args.RequireInt("width", 1, 64);

                if (action == "mask")
                {
                    var mask = BitField.Mask(width);
                    return McpJson.Serialize(new JsonObject
                    {
                        ["tool"] = "bitfield_ops",
                        ["action"] = "mask",
                        ["width"] = width,
                        ["mask"] = mask,
                        ["maskHex"] = McpJson.Hex(mask),
                        ["binary"] = BitField.FormatBinary(mask, width)
                    });
                }

                var value = args.RequireUInt64("value");
                var offset = args.RequireInt("offset", 0, 63);
                try
                {
                    if (action == "extract")
                    {
                        var extracted = BitField.Extract(value, offset, width);
                        return McpJson.Serialize(new JsonObject
                        {
                            ["tool"] = "bitfield_ops",
                            ["action"] = "extract",
                            ["value"] = value,
                            ["valueHex"] = McpJson.Hex(value),
                            ["offset"] = offset,
                            ["width"] = width,
                            ["extracted"] = extracted,
                            ["extractedHex"] = McpJson.Hex(extracted),
                            ["binary"] = BitField.FormatBinary(extracted, width)
                        });
                    }

                    var fieldValue = args.RequireUInt64("fieldValue");
                    var written = BitField.Write(value, offset, width, fieldValue);
                    return McpJson.Serialize(new JsonObject
                    {
                        ["tool"] = "bitfield_ops",
                        ["action"] = "write",
                        ["inputHex"] = McpJson.Hex(value),
                        ["fieldValue"] = fieldValue,
                        ["offset"] = offset,
                        ["width"] = width,
                        ["result"] = written,
                        ["resultHex"] = McpJson.Hex(written),
                        ["fieldBinary"] = BitField.FormatBinary(fieldValue, width)
                    });
                }
                catch (ArgumentOutOfRangeException ex)
                {
                    throw new McpToolException(ex.Message);
                }
            });
    }

    // ---------- HEX dump / C 数组 ----------

    private static McpTool CreateHexFormatTool()
    {
        var schema = McpSchema.Object([],
            WithData(
                ("format", McpSchema.String("输出格式：hexdump 经典 HEX dump 文本（默认）；c_array ANSI C 字节数组。", enumValues: ["hexdump", "c_array"])),
                ("bytesPerLine", McpSchema.Integer(1, 256, "每行字节数：hexdump 默认 16（1~256），c_array 默认 12（1~64）。")),
                ("startAddress", McpSchema.UInt64Like("hexdump 首行显示地址，默认 0。")),
                ("showAscii", McpSchema.Boolean("hexdump 是否显示 ASCII 列，默认 true。")),
                ("name", McpSchema.String("c_array 的 C 标识符名称，默认 data。", minLength: 1, maxLength: 128)),
                ("includeLength", McpSchema.Boolean("c_array 是否附带 _len 长度常量，默认 true。"))));

        return McpTool.Sync("hex_format",
            "把字节数据格式化为 HEX dump 文本或 ANSI C 字节数组（const unsigned char name[] = {...}）。",
            schema, (args, _) =>
            {
                var format = args.GetEnum("format", ["hexdump", "c_array"], "hexdump");
                var data = McpToolHelpers.ReadDataBytes(args, maxFileBytes: 256 * 1024, maxInlineBytes: 256 * 1024);
                if (format == "c_array")
                {
                    var bytesPerLine = args.GetInt("bytesPerLine", 12, 1, 64);
                    var name = args.GetString("name", "data", 128);
                    if (string.IsNullOrWhiteSpace(name))
                        throw new McpToolException("参数 name 不能为空。");
                    try
                    {
                        CArrayFormatter.ValidateIdentifier(name);
                    }
                    catch (ArgumentException ex)
                    {
                        throw new McpToolException(ex.Message);
                    }
                    var includeLength = args.GetBool("includeLength", true);
                    return CArrayFormatter.Format(data, name, bytesPerLine, includeLength);
                }
                else
                {
                    var bytesPerLine = args.GetInt("bytesPerLine", 16, 1, 256);
                    var startAddress = args.GetUInt64("startAddress", 0);
                    var showAscii = args.GetBool("showAscii", true);
                    return HexDumpFormatter.Format(data, bytesPerLine, startAddress, showAscii);
                }
            });
    }
}
