using System.Text.Json;
using System.Text.Json.Nodes;
using TOfont.Core.DataTools;
using TOfont.Core.Firmware;

namespace TOfont.Core.Mcp;

/// <summary>固件镜像工具：信息、格式转换、合并、偏移/裁剪/填充/补齐、差异比较。</summary>
internal static class McpFirmwareTools
{
    private const int MaxInlineFirmwareBytes = 1024 * 1024;
    private const int MaxListedSegments = 64;

    private static readonly string[] InputFormatNames = ["auto", "bin", "hex", "s19"];
    private static readonly string[] OutputFormatNames = ["bin", "hex", "s19"];
    private static readonly string[] AddressSizeNames = ["auto", "s19", "s28", "s37"];
    private static readonly string[] OverlapNames = ["error", "overwrite", "keep-existing"];

    public static IEnumerable<McpTool> CreateTools()
    {
        yield return CreateInfoTool();
        yield return CreateConvertTool();
        yield return CreateMergeTool();
        yield return CreateTransformTool();
        yield return CreateDiffTool();
    }

    private static FirmwareFormat? ParseInputFormat(string value) => value switch
    {
        "auto" => null,
        "bin" => FirmwareFormat.Binary,
        "hex" => FirmwareFormat.IntelHex,
        "s19" => FirmwareFormat.SRecord,
        _ => throw new McpToolException($"未知输入格式: {value}（可选 auto / bin / hex / s19）。")
    };

    private static FirmwareFormat ParseOutputFormat(string value) => value switch
    {
        "bin" => FirmwareFormat.Binary,
        "hex" => FirmwareFormat.IntelHex,
        "s19" => FirmwareFormat.SRecord,
        _ => throw new McpToolException($"未知输出格式: {value}（可选 bin / hex / s19）。")
    };

    private static SRecordAddressSize ParseAddressSize(string value) => value switch
    {
        "auto" => SRecordAddressSize.Auto,
        "s19" => SRecordAddressSize.Bits16,
        "s28" => SRecordAddressSize.Bits24,
        "s37" => SRecordAddressSize.Bits32,
        _ => throw new McpToolException($"未知 S-record 地址宽度: {value}（可选 auto / s19 / s28 / s37）。")
    };

    private static OverlapPolicy ParseOverlap(string value) => value switch
    {
        "error" => OverlapPolicy.Error,
        "overwrite" => OverlapPolicy.Overwrite,
        _ => OverlapPolicy.KeepExisting
    };

    private static FirmwareImage LoadImage(string path, string formatName, ulong baseAddress, out string fullPath,
        out FirmwareFormat actualFormat, string label = "固件文件")
    {
        fullPath = McpToolHelpers.RequireExistingFile(path, McpToolHelpers.MaxFirmwareFileBytes, label);
        var bytes = File.ReadAllBytes(fullPath);
        var requested = ParseInputFormat(formatName);
        actualFormat = requested ?? FirmwareFile.DetectFormat(fullPath, bytes);
        return FirmwareFile.Parse(bytes, actualFormat, baseAddress);
    }

    private static FirmwareImage ParseInlineImage(byte[] bytes, string formatName, ulong baseAddress)
    {
        if (bytes.Length > MaxInlineFirmwareBytes)
            throw new McpToolException($"内联固件数据过大：{bytes.Length} 字节，上限 {MaxInlineFirmwareBytes} 字节（更大的数据请使用路径输入）。");
        var format = formatName == "auto" ? FirmwareFormat.Binary : ParseOutputFormat(formatName);
        return FirmwareFile.Parse(bytes, format, baseAddress);
    }

    private static void EnsureDenseLimit(ulong span, string operation)
    {
        if (span > (ulong)McpToolHelpers.MaxFirmwareFileBytes)
            throw new McpToolException(
                $"{operation} 输出跨度 {span} 字节，超过上限 {McpToolHelpers.MaxFirmwareFileBytes} 字节。");
    }

    private static long SaveImage(string outputFullPath, FirmwareImage image, FirmwareFormat format,
        int bytesPerRecord, byte holeFill, SRecordAddressSize addressSize, ulong? startAddress)
    {
        if (format == FirmwareFormat.Binary && image.SpanBytes > (ulong)McpToolHelpers.MaxFirmwareFileBytes)
            throw new McpToolException(
                $"BIN 输出需要展开跨度 {image.SpanBytes} 字节，超过上限 {McpToolHelpers.MaxFirmwareFileBytes} 字节。");
        if (image.DataBytes > (ulong)McpToolHelpers.MaxFirmwareFileBytes)
            throw new McpToolException(
                $"镜像数据 {image.DataBytes} 字节超过输出上限 {McpToolHelpers.MaxFirmwareFileBytes} 字节。");
        try
        {
            FirmwareFile.Save(outputFullPath, image, format, bytesPerRecord, holeFill, addressSize, startAddress);
        }
        catch (ArgumentException ex)
        {
            throw new McpToolException(ex.Message);
        }
        return new FileInfo(outputFullPath).Length;
    }

    private static JsonObject BuildSummary(string tool, FirmwareImage image, FirmwareFormat format,
        string outputPath, long outputBytes)
    {
        return new JsonObject
        {
            ["tool"] = tool,
            ["output"] = outputPath,
            ["outputFormat"] = FirmwareFile.GetFormatName(format),
            ["outputBytes"] = outputBytes,
            ["statistics"] = McpToolHelpers.BuildImageStats(image)
        };
    }

    private static McpTool CreateInfoTool()
    {
        var schema = McpSchema.Object(["input"],
            ("input", McpSchema.String("固件文件路径（BIN/HEX/S19，最大 64 MiB）。", minLength: 1, maxLength: 4096)),
            ("format", McpSchema.String("输入格式，默认 auto（按扩展名与内容识别）。", enumValues: InputFormatNames)),
            ("baseAddress", McpSchema.UInt64Like("BIN 的加载基地址，默认 0；HEX/S19 自带地址，忽略此参数。")));

        return McpTool.Sync("firmware_info",
            "解析固件镜像（BIN / Intel HEX / Motorola S19）并返回格式、段列表、地址范围、统计、入口地址与 SHA-256 / CRC32 摘要。",
            schema, (args, ctx) =>
            {
                var input = args.RequireString("input", 1, 4096);
                var formatName = args.GetEnum("format", InputFormatNames, "auto");
                var baseAddress = args.GetUInt64("baseAddress", 0);

                var image = LoadImage(input, formatName, baseAddress, out var fullPath, out var actualFormat);
                var root = new JsonObject
                {
                    ["tool"] = "firmware_info",
                    ["input"] = fullPath,
                    ["format"] = FirmwareFile.GetFormatName(actualFormat),
                    ["statistics"] = McpToolHelpers.BuildImageStats(image)
                };

                var segments = new JsonArray();
                var truncated = false;
                for (var i = 0; i < image.SegmentCount; i++)
                {
                    if (i >= MaxListedSegments)
                    {
                        truncated = true;
                        break;
                    }
                    var segment = image.Segments[i];
                    segments.Add(new JsonObject
                    {
                        ["address"] = McpJson.Hex(segment.Address),
                        ["length"] = segment.Length,
                        ["endAddress"] = McpJson.Hex(segment.EndAddress)
                    });
                }
                root["segments"] = segments;
                root["segmentsTruncated"] = truncated;

                if (image.SpanBytes <= (ulong)McpToolHelpers.MaxFirmwareFileBytes)
                {
                    root["sha256"] = FirmwareDigest.ComputeSha256(image, 0);
                    root["crc32"] = FirmwareDigest.FormatCrc32(FirmwareDigest.ComputeCrc32(image, 0));
                }
                else
                {
                    root["digestSkipped"] = $"镜像跨度 {image.SpanBytes} 字节超过 {McpToolHelpers.MaxFirmwareFileBytes} 字节，未计算摘要。";
                }
                return McpJson.Serialize(root);
            });
    }

    private static McpTool CreateConvertTool()
    {
        var schema = McpSchema.Object(["input", "output", "to"],
            ("input", McpSchema.String("输入固件路径（最大 64 MiB）。", minLength: 1, maxLength: 4096)),
            ("output", McpSchema.String("输出文件路径（必须显式指定；默认不覆盖已有文件）。", minLength: 1, maxLength: 4096)),
            ("to", McpSchema.String("目标格式：bin / hex（Intel HEX）/ s19（Motorola S-record）。", enumValues: OutputFormatNames)),
            ("from", McpSchema.String("输入格式，默认 auto。", enumValues: InputFormatNames)),
            ("baseAddress", McpSchema.UInt64Like("BIN 输入基地址，默认 0。")),
            ("holeFill", McpSchema.UInt64Like("BIN 输出时空洞填充字节 0~255，默认 0。")),
            ("bytesPerRecord", McpSchema.Integer(1, 250, "HEX/S19 每条记录最大字节数，默认 16。")),
            ("addressSize", McpSchema.String("S19 地址宽度：auto（默认）/ s19(16 位) / s28(24 位) / s37(32 位)。", enumValues: AddressSizeNames)),
            ("startAddress", McpSchema.UInt64Like("可选：HEX/S19 写入的入口/起始地址。")),
            ("overwrite", McpSchema.Boolean("输出文件已存在时是否覆盖，默认 false。")));

        return McpTool.Sync("firmware_convert",
            "固件格式转换：BIN / Intel HEX / Motorola S19 互转，结果写入显式指定的输出文件并返回摘要。",
            schema, (args, ctx) =>
            {
                var input = args.RequireString("input", 1, 4096);
                var output = args.RequireString("output", 1, 4096);
                var toName = args.RequireEnum("to", OutputFormatNames);
                var fromName = args.GetEnum("from", InputFormatNames, "auto");
                var baseAddress = args.GetUInt64("baseAddress", 0);
                var overwrite = args.GetBool("overwrite");

                var image = LoadImage(input, fromName, baseAddress, out var inputFull, out _);
                var outputFull = McpToolHelpers.RequireOutputPath(output, overwrite, inputFull);
                var toFormat = ParseOutputFormat(toName);
                var holeFill = (byte)args.GetUInt64("holeFill", 0, 0, 255);
                var bytesPerRecord = args.GetInt("bytesPerRecord", 16, 1, 250);
                var addressSize = ParseAddressSize(args.GetEnum("addressSize", AddressSizeNames, "auto"));
                ulong? startAddress = args.Has("startAddress") ? args.RequireUInt64("startAddress") : null;

                var written = SaveImage(outputFull, image, toFormat, bytesPerRecord, holeFill, addressSize, startAddress);
                return McpJson.Serialize(BuildSummary("firmware_convert", image, toFormat, outputFull, written));
            });
    }

    private static McpTool CreateMergeTool()
    {
        var itemSchema = McpSchema.Object(["path"],
            ("path", McpSchema.String("输入固件路径。", minLength: 1, maxLength: 4096)),
            ("format", McpSchema.String("输入格式，默认 auto。", enumValues: InputFormatNames)),
            ("baseAddress", McpSchema.UInt64Like("BIN 输入基地址，默认 0。")),
            ("offset", McpSchema.SInt64Like("解析后整体平移偏移量（可负），默认 0。")));

        var schema = McpSchema.Object(["inputs", "output", "to"],
            ("inputs", McpSchema.Array(itemSchema, 1, 64, "待合并的固件列表（1~64 项），按顺序合并；后加入的重叠数据由 overlapPolicy 决定。")),
            ("output", McpSchema.String("输出文件路径（必须显式指定）。", minLength: 1, maxLength: 4096)),
            ("to", McpSchema.String("输出格式：bin / hex / s19。", enumValues: OutputFormatNames)),
            ("overlapPolicy", McpSchema.String("地址重叠策略：error 报错（默认）/ overwrite 后者覆盖 / keep-existing 保留已有。", enumValues: OverlapNames)),
            ("holeFill", McpSchema.UInt64Like("BIN 输出空洞填充字节 0~255，默认 0。")),
            ("bytesPerRecord", McpSchema.Integer(1, 250, "HEX/S19 每条记录最大字节数，默认 16。")),
            ("addressSize", McpSchema.String("S19 地址宽度：auto / s19 / s28 / s37。", enumValues: AddressSizeNames)),
            ("overwrite", McpSchema.Boolean("输出文件已存在时是否覆盖，默认 false。")));

        return McpTool.Sync("firmware_merge",
            "合并多个固件镜像（每项可指定 BIN 基地址与整体偏移），支持重叠报错/覆盖/保留策略，结果写入输出文件。",
            schema, (args, ctx) =>
            {
                var inputsElement = args.RequireArray("inputs", 1, 64);
                var items = new List<FirmwareMergeItem>();
                var inputPaths = new List<string>();
                var index = 0;
                foreach (var element in inputsElement.EnumerateArray())
                {
                    var itemLabel = $"inputs[{index}]";
                    var item = McpArguments.ForNested(element, itemLabel, "path", "format", "baseAddress", "offset");
                    var path = item.RequireString("path", 1, 4096);
                    var formatName = item.GetEnum("format", InputFormatNames, "auto");
                    var baseAddress = item.GetUInt64("baseAddress", 0);
                    var offset = item.GetInt64("offset", 0);
                    var image = LoadImage(path, formatName, baseAddress, out var fullPath, out _, $"{itemLabel} 固件文件");
                    inputPaths.Add(fullPath);
                    items.Add(new FirmwareMergeItem(image, offset));
                    index++;
                }

                var output = args.RequireString("output", 1, 4096);
                var toName = args.RequireEnum("to", OutputFormatNames);
                var overlap = ParseOverlap(args.GetEnum("overlapPolicy", OverlapNames, "error"));
                var overwrite = args.GetBool("overwrite");
                var holeFill = (byte)args.GetUInt64("holeFill", 0, 0, 255);
                var bytesPerRecord = args.GetInt("bytesPerRecord", 16, 1, 250);
                var addressSize = ParseAddressSize(args.GetEnum("addressSize", AddressSizeNames, "auto"));
                var outputFull = McpToolHelpers.RequireOutputPath(output, overwrite, [.. inputPaths]);

                FirmwareImage merged;
                try
                {
                    merged = FirmwareOperations.Merge(items, overlap);
                }
                catch (FirmwareOverlapException ex)
                {
                    throw new McpToolException(ex.Message);
                }
                var toFormat = ParseOutputFormat(toName);
                var written = SaveImage(outputFull, merged, toFormat, bytesPerRecord, holeFill, addressSize, null);
                var summary = BuildSummary("firmware_merge", merged, toFormat, outputFull, written);
                summary["mergedInputs"] = items.Count;
                return McpJson.Serialize(summary);
            });
    }

    private static McpTool CreateTransformTool()
    {
        var schema = McpSchema.Object(["input", "output", "to", "operation"],
            ("input", McpSchema.String("输入固件路径（最大 64 MiB）。", minLength: 1, maxLength: 4096)),
            ("output", McpSchema.String("输出文件路径（必须显式指定）。", minLength: 1, maxLength: 4096)),
            ("to", McpSchema.String("输出格式：bin / hex / s19。", enumValues: OutputFormatNames)),
            ("operation", McpSchema.String(
                "操作：shift 整体偏移；crop 按地址区间裁剪；fill_holes 填补空洞合并为连续段；pad 从最小地址补齐长度或结束地址。",
                enumValues: ["shift", "crop", "fill_holes", "pad"])),
            ("from", McpSchema.String("输入格式，默认 auto。", enumValues: InputFormatNames)),
            ("baseAddress", McpSchema.UInt64Like("BIN 输入基地址，默认 0。")),
            ("offset", McpSchema.SInt64Like("shift 的整体偏移量（有符号，不得使地址小于 0）。")),
            ("start", McpSchema.UInt64Like("crop 的起始地址（含）。")),
            ("end", McpSchema.UInt64Like("crop 的结束地址（不含，必须大于 start）。")),
            ("fill", McpSchema.UInt64Like("fill_holes / pad 的填充字节 0~255，默认 0。")),
            ("length", McpSchema.UInt64Like("pad 的目标总跨度长度（与 endAddress 二选一）。")),
            ("endAddress", McpSchema.UInt64Like("pad 的目标结束地址（不含，与 length 二选一）。")),
            ("holeFill", McpSchema.UInt64Like("BIN 输出时空洞填充字节 0~255，默认 0。")),
            ("bytesPerRecord", McpSchema.Integer(1, 250, "HEX/S19 每条记录最大字节数，默认 16。")),
            ("addressSize", McpSchema.String("S19 地址宽度：auto / s19 / s28 / s37。", enumValues: AddressSizeNames)),
            ("overwrite", McpSchema.Boolean("输出文件已存在时是否覆盖，默认 false。")));

        return McpTool.Sync("firmware_transform",
            "固件镜像运算：整体偏移、按地址裁剪、填补空洞（合并连续段）或补齐到指定长度/结束地址，结果写入输出文件。",
            schema, (args, ctx) =>
            {
                var input = args.RequireString("input", 1, 4096);
                var output = args.RequireString("output", 1, 4096);
                var toName = args.RequireEnum("to", OutputFormatNames);
                var operation = args.RequireEnum("operation", ["shift", "crop", "fill_holes", "pad"]);
                var fromName = args.GetEnum("from", InputFormatNames, "auto");
                var baseAddress = args.GetUInt64("baseAddress", 0);

                var image = LoadImage(input, fromName, baseAddress, out var inputFull, out _);
                FirmwareImage result;
                try
                {
                    result = operation switch
                    {
                        "shift" => FirmwareOperations.Relocate(image, args.RequireInt64("offset")),
                        "crop" => CropImage(image, args),
                        "fill_holes" => FillHolesImage(image, (byte)args.GetUInt64("fill", 0, 0, 255)),
                        _ => PadImage(image, args)
                    };
                }
                catch (McpToolException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
                {
                    throw new McpToolException(ex.Message);
                }

                var outputFull = McpToolHelpers.RequireOutputPath(output, args.GetBool("overwrite"), inputFull);
                var toFormat = ParseOutputFormat(toName);
                var holeFill = (byte)args.GetUInt64("holeFill", 0, 0, 255);
                var bytesPerRecord = args.GetInt("bytesPerRecord", 16, 1, 250);
                var addressSize = ParseAddressSize(args.GetEnum("addressSize", AddressSizeNames, "auto"));
                var written = SaveImage(outputFull, result, toFormat, bytesPerRecord, holeFill, addressSize, null);
                var summary = BuildSummary("firmware_transform", result, toFormat, outputFull, written);
                summary["operation"] = operation;
                return McpJson.Serialize(summary);
            });
    }

    private static FirmwareImage CropImage(FirmwareImage image, McpArguments args)
    {
        var start = args.RequireUInt64("start");
        var end = args.RequireUInt64("end");
        if (end <= start)
            throw new McpToolException($"crop 需要 end > start（收到 start=0x{start:X}, end=0x{end:X}）。");
        return image.Crop(start, end);
    }

    private static FirmwareImage FillHolesImage(FirmwareImage image, byte fill)
    {
        EnsureDenseLimit(image.SpanBytes, "fill_holes");
        return image.FillHoles(fill);
    }

    private static FirmwareImage PadImage(FirmwareImage image, McpArguments args)
    {
        var fill = (byte)args.GetUInt64("fill", 0, 0, 255);
        var hasLength = args.Has("length");
        var hasEnd = args.Has("endAddress");
        if (hasLength == hasEnd)
            throw new McpToolException("pad 需要且只能提供 length 或 endAddress 之一。");
        if (hasLength)
        {
            var length = args.RequireUInt64("length", 1);
            EnsureDenseLimit(length, "pad");
            return image.PadToLength(length, fill);
        }
        var endAddress = args.RequireUInt64("endAddress");
        if (endAddress > image.MinAddress)
            EnsureDenseLimit(endAddress - image.MinAddress, "pad");
        return image.PadToEndAddress(endAddress, fill);
    }

    private static McpTool CreateDiffTool()
    {
        var sideSchema = McpSchema.Object([],
            ("path", McpSchema.String("固件文件路径（与 hex/base64 三选一）。", minLength: 1, maxLength: 4096)),
            ("hex", McpSchema.String("内联十六进制字节串（与 path/base64 三选一，解码后最多 1 MiB）。", maxLength: 2_000_000)),
            ("base64", McpSchema.String("内联 Base64 字节串（与 path/hex 三选一，解码后最多 1 MiB）。", maxLength: 2_000_000)),
            ("format", McpSchema.String("输入格式，默认 auto；内联 hex/base64 的 auto 视为 bin（原始字节，按 baseAddress 加载）。", enumValues: InputFormatNames)),
            ("baseAddress", McpSchema.UInt64Like("BIN / 原始字节的加载基地址，默认 0。")));

        var schema = McpSchema.Object(["left", "right"],
            ("left", sideSchema),
            ("right", (JsonObject)sideSchema.DeepClone()),
            ("holeFill", McpSchema.UInt64Like("某一侧缺失数据（空洞）时的比较填充字节 0~255，默认 0。")),
            ("maxRanges", McpSchema.Integer(0, 10000, "最多记录的差异区间数，默认 100（0 表示仅统计）。")),
            ("maxRows", McpSchema.Integer(0, 512, "最多记录的十六进制对照行数，默认 64（0 表示不记录）。")),
            ("bytesPerRow", McpSchema.Integer(1, 256, "对照行每行字节数，默认 16。")),
            ("output", McpSchema.String("可选：把完整 JSON 报告写入该文件路径。", minLength: 1, maxLength: 4096)),
            ("overwrite", McpSchema.Boolean("output 已存在时是否覆盖，默认 false。")));

        return McpTool.Sync("firmware_diff",
            "按绝对地址比较两个固件镜像：返回差异字节数、首个差异地址、差异区间与十六进制对照行（受 maxRanges/maxRows 限制）。支持文件路径或 hex/base64 内联输入，可选把报告写入 output 文件。",
            schema, (args, ctx) =>
            {
                var left = LoadDiffSide(args.RequireObject("left"), "left");
                var right = LoadDiffSide(args.RequireObject("right"), "right");
                var options = new FirmwareDiffOptions
                {
                    HoleFill = (byte)args.GetUInt64("holeFill", 0, 0, 255),
                    MaxRanges = args.GetInt("maxRanges", 100, 0, 10000),
                    MaxRows = args.GetInt("maxRows", 64, 0, 512),
                    BytesPerRow = args.GetInt("bytesPerRow", 16, 1, 256)
                };

                var diff = FirmwareDiff.Compare(left.Image, right.Image, options);
                var ranges = new JsonArray();
                foreach (var range in diff.Ranges)
                {
                    ranges.Add(new JsonObject
                    {
                        ["address"] = McpJson.Hex(range.Address),
                        ["length"] = range.Length,
                        ["endAddress"] = McpJson.Hex(range.EndAddress)
                    });
                }
                var rows = new JsonArray();
                foreach (var row in diff.Rows)
                {
                    rows.Add(new JsonObject
                    {
                        ["address"] = McpJson.Hex(row.Address),
                        ["left"] = DataInput.FormatHex(row.Left),
                        ["right"] = DataInput.FormatHex(row.Right)
                    });
                }

                var root = new JsonObject
                {
                    ["tool"] = "firmware_diff",
                    ["identical"] = diff.Identical,
                    ["totalDifferentBytes"] = diff.TotalDifferentBytes,
                    ["firstDifferenceAddress"] = diff.FirstDifferenceAddress.HasValue ? McpJson.Hex(diff.FirstDifferenceAddress.Value) : null,
                    ["totalRangeCount"] = diff.TotalRangeCount,
                    ["rangesTruncated"] = diff.RangesTruncated,
                    ["ranges"] = ranges,
                    ["rowsTruncated"] = diff.RowsTruncated,
                    ["rows"] = rows,
                    ["holeFill"] = diff.HoleFill,
                    ["left"] = new JsonObject
                    {
                        ["source"] = left.Source,
                        ["statistics"] = McpToolHelpers.BuildImageStats(left.Image)
                    },
                    ["right"] = new JsonObject
                    {
                        ["source"] = right.Source,
                        ["statistics"] = McpToolHelpers.BuildImageStats(right.Image)
                    }
                };

                var output = args.GetOptionalString("output", 4096, 1);
                if (output != null)
                {
                    var outputFull = McpToolHelpers.RequireOutputPath(output, args.GetBool("overwrite"), left.Path, right.Path);
                    root["output"] = outputFull;
                    McpToolHelpers.WriteAllText(outputFull, McpJson.Serialize(root));
                }
                return McpJson.Serialize(root);
            });
    }

    private sealed record DiffSide(FirmwareImage Image, string Source, string? Path);

    private static DiffSide LoadDiffSide(JsonElement element, string label)
    {
        var side = McpArguments.ForNested(element, label, "path", "hex", "base64", "format", "baseAddress");
        var hasPath = side.TryGet("path", out var pathValue) && pathValue.ValueKind != JsonValueKind.Null;
        var hasHex = side.TryGet("hex", out var hexValue) && hexValue.ValueKind != JsonValueKind.Null;
        var hasBase64 = side.TryGet("base64", out var base64Value) && base64Value.ValueKind != JsonValueKind.Null;
        var count = (hasPath ? 1 : 0) + (hasHex ? 1 : 0) + (hasBase64 ? 1 : 0);
        if (count != 1)
            throw new McpToolException($"参数 {label} 必须且只能提供 path / hex / base64 之一。");

        var formatName = side.GetEnum("format", InputFormatNames, "auto");
        var baseAddress = side.GetUInt64("baseAddress", 0);

        if (hasPath)
        {
            var path = side.RequireString("path", 1, 4096);
            var full = McpToolHelpers.RequireExistingFile(path, McpToolHelpers.MaxFirmwareFileBytes, $"{label} 固件文件");
            var bytes = File.ReadAllBytes(full);
            var requested = ParseInputFormat(formatName);
            var actual = requested ?? FirmwareFile.DetectFormat(full, bytes);
            return new DiffSide(FirmwareFile.Parse(bytes, actual, baseAddress), full, full);
        }

        if (hasHex)
        {
            var hex = side.RequireString("hex", 0, 2_000_000);
            var bytes = DataInput.ParseHex(hex);
            return new DiffSide(ParseInlineImage(bytes, formatName, baseAddress), "inline:hex", null);
        }

        var base64 = side.RequireString("base64", 1, 2_000_000);
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new McpToolException($"参数 {label}.base64 不是有效的 Base64 字符串。");
        }
        return new DiffSide(ParseInlineImage(decoded, formatName, baseAddress), "inline:base64", null);
    }
}
